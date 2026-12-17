using NestoAPI.Infraestructure.Contadores;
using NestoAPI.Infraestructure.Exceptions;
using NestoAPI.Infraestructure.ExtractosProducto;
using NestoAPI.Models;
using NestoAPI.Models.Facturas;
using System;
using System.Collections.Generic;
using System.Data.Entity;
using System.Data.SqlClient;
using System.Data;
using System.Linq;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.NotasEntrega
{
    /// <summary>
    /// Servicio para procesar notas de entrega.
    /// Las notas de entrega documentan entregas de productos que pueden estar ya facturados o pendientes de facturación.
    /// </summary>
    public class ServicioNotasEntrega : IServicioNotasEntrega
    {
        private readonly NVEntities db;
        private readonly IServicioExtractoProducto extractos;
        private readonly INumeradorTraspasos numeradorTraspasos;
        private readonly INumeradorNotasEntrega numeradorNotasEntrega;

        public ServicioNotasEntrega(NVEntities db) : this(db, null)
        {
        }

        /// <summary>
        /// NestoAPI#313: prdExtrProducto se lanza por db.Database, que no es virtual y no se puede falsear; los tests
        /// pasan aquí su propio servicio de extractos (y el numerador de traspasos, que también va por db.Database).
        /// En producción (null), los de siempre (único punto de llamada). NestoAPI#756: lo mismo con el numerador de
        /// notas de entrega.
        /// </summary>
        internal ServicioNotasEntrega(NVEntities db, IServicioExtractoProducto extractos, INumeradorTraspasos numeradorTraspasos = null,
            INumeradorNotasEntrega numeradorNotasEntrega = null, IBdNotaEntrega bd = null)
        {
            this.db = db ?? throw new ArgumentNullException(nameof(db));
            this.extractos = extractos ?? new ServicioExtractoProducto();
            this.numeradorTraspasos = numeradorTraspasos ?? new NumeradorTraspasosSql();
            this.numeradorNotasEntrega = numeradorNotasEntrega ?? new NumeradorNotasEntregaSql();
            this.bd = bd ?? new BdNotaEntregaSql();
        }

        /// <summary>Incidencia 1629: la transacción de la nota y el stock antes de la baja (se sustituye en los tests).</summary>
        private readonly IBdNotaEntrega bd;

        /// <summary>
        /// Procesa un pedido como nota de entrega.
        ///
        /// Lógica:
        /// - Si líneas NO facturadas (YaFacturado=false): Solo cambia estado a NOTA_ENTREGA (-2), NO toca stock
        /// - Si líneas YA facturadas (YaFacturado=true): Cambia estado a NOTA_ENTREGA (-2) Y da de baja stock
        /// - Reserva el número de nota de entrega en ContadoresGlobales (numerador, UPDATE…OUTPUT)
        /// - Inserta registros en NotasEntrega por cada línea procesada
        /// - Inserta registro en ExtractoRuta con Nº_Orden negativo
        /// </summary>
        /// <param name="pedido">Pedido a procesar como nota de entrega</param>
        /// <param name="usuario">Usuario que realiza la operación</param>
        /// <returns>DTO con los datos de la nota de entrega creada</returns>
        public Task<NotaEntregaCreadaDTO> ProcesarNotaEntrega(CabPedidoVta pedido, string usuario)
        {
            return Procesar(pedido, usuario, conExtractoRuta: true);
        }

        /// <summary>
        /// NestoAPI#855 (remate): la nota de una recogida que hace el VENDEDOR nace con sus líneas a 31/12/2099 (no entra en el picking
        /// ni en Facturar rutas: no hay parada). Cuando llega a Algete (el abono de la recogida) se procesa como cualquier nota (líneas a
        /// NOTA_ENTREGA con su número de nota), con la fecha de entrega de hoy y SIN apunte en ExtractoRuta (no va en ninguna ruta).
        /// Las notas del reparto siguen por <see cref="ProcesarNotaEntrega"/>, sin ningún cambio.
        /// </summary>
        public Task<NotaEntregaCreadaDTO> ProcesarNotaRecogidaDelVendedor(CabPedidoVta pedido, string usuario, DateTime hoy)
        {
            foreach (LinPedidoVta linea in pedido?.LinPedidoVtas?.Where(l => l.Estado == Constantes.EstadosLineaVenta.EN_CURSO
                && l.Fecha_Entrega == CreadorNotaEntregaPendiente.FECHA_ENTREGA_SIN_DETERMINAR) ?? Enumerable.Empty<LinPedidoVta>())
            {
                linea.Fecha_Entrega = hoy.Date;
            }
            return Procesar(pedido, usuario, conExtractoRuta: false);
        }

        private async Task<NotaEntregaCreadaDTO> Procesar(CabPedidoVta pedido, string usuario, bool conExtractoRuta)
        {
            System.Diagnostics.Debug.WriteLine($"     [ServicioNotasEntrega] Iniciando procesamiento de nota de entrega para pedido {pedido?.Número}");

            // Validaciones
            if (pedido == null)
            {
                throw new ArgumentNullException(nameof(pedido));
            }

            if (string.IsNullOrWhiteSpace(usuario))
            {
                throw new ArgumentException("El usuario no puede ser null o vacío", nameof(usuario));
            }

            System.Diagnostics.Debug.WriteLine($"     [ServicioNotasEntrega] Buscando cliente {pedido.Nº_Cliente}/{pedido.Contacto}");
            // Obtener cliente para el nombre
            var cliente = db.Clientes.Find(pedido.Empresa, pedido.Nº_Cliente, pedido.Contacto);

            // Inicializar resultado
            var resultado = new NotaEntregaCreadaDTO
            {
                Empresa = pedido.Empresa,
                NumeroPedido = pedido.Número,
                Cliente = pedido.Nº_Cliente,
                Contacto = pedido.Contacto,
                NombreCliente = cliente?.Nombre?.Trim() ?? "Desconocido",
                NumeroLineas = 0,
                TeniaLineasYaFacturadas = false,
                BaseImponible = 0m
            };

            // Procesar solo líneas EN_CURSO (estado = 1)
            var lineasAProcesar = pedido.LinPedidoVtas?
                .Where(l => l.Estado == Constantes.EstadosLineaVenta.EN_CURSO)
                .ToList();

            System.Diagnostics.Debug.WriteLine($"     [ServicioNotasEntrega] Líneas a procesar: {lineasAProcesar?.Count ?? 0}");

            if (lineasAProcesar == null || !lineasAProcesar.Any())
            {
                // Sin líneas a procesar, retornar resultado vacío
                System.Diagnostics.Debug.WriteLine($"     [ServicioNotasEntrega] No hay líneas EN_CURSO, retornando resultado vacío");
                return resultado;
            }

            // 1. Detectar si hay líneas con YaFacturado=true
            bool hayLineasYaFacturadas = lineasAProcesar.Any(l => l.YaFacturado);
            resultado.TeniaLineasYaFacturadas = hayLineasYaFacturadas;
            List<SalidaStockNota> salidas = hayLineasYaFacturadas ? ReglaBajaStockNota.Salidas(lineasAProcesar) : new List<SalidaStockNota>();

            // Incidencia 1629 (10/12/26): TODO o nada, en una transacción (números, NotasEntrega, líneas a −2, ubicaciones,
            // ExtractoRuta, PreExtrProducto y prdExtrProducto). Antes se guardaba y DESPUÉS se llamaba al procedimiento, fuera de la
            // transacción: si fallaba (la tienda sin stock), la nota se quedaba con las líneas en −2 y la baja pendiente en
            // PreExtrProducto. La parada del reparto (CompletarNotaEnReparto, con su propia transacción) va después, ya confirmada
            // esta: no se anidan. Si el llamante ya tiene una transacción abierta (la recogida del vendedor), va en la suya.
            using (IAmbitoTransaccionNota transaccion = bd.Abrir(db))
            {
                try
                {
                    // 0. Antes de tocar nada, ¿llega el stock? Como la novedad 1619 en las diferencias de reposición: un 400 claro
                    // en vez del «Se quedaría un stock negativo» de prdComprobarStockNegativo. El stock queda bloqueado hasta el apunte.
                    if (salidas.Any() && ReglaBajaStockNota.SeComprueba(pedido.Empresa))
                    {
                        _ = await ReglaBajaStockNota.LeerStock(bd, db, pedido.Empresa, salidas).ConfigureAwait(false);
                        List<SalidaStockNota> sinStock = ReglaBajaStockNota.SinStock(salidas);
                        if (sinStock.Any())
                        {
                            // Esperado, claro y sin tocar nada: aviso (no es un fallo para ELMAH)
                            throw new NestoBusinessException(ReglaBajaStockNota.MensajeSinStock(pedido.Número, sinStock)) { IsWarning = true };
                        }
                    }

                    await ProcesarYGuardar(pedido, usuario, conExtractoRuta, cliente, lineasAProcesar, hayLineasYaFacturadas, resultado,
                        async numeroTraspaso =>
                        {
                            // 7. La baja de stock de lo ya facturado: SOLO las líneas de esta nota (su traspaso), dentro de la transacción
                            int resultadoProcedimiento;
                            try
                            {
                                resultadoProcedimiento = await extractos.ContabilizarDiarioDelTraspaso(db, pedido.Empresa,
                                    Constantes.DiariosProducto.ENTREGA_FACTURADA, numeroTraspaso, null).ConfigureAwait(false);
                            }
                            catch (Exception ex)
                            {
                                throw new Exception(ReglaBajaStockNota.MensajeFalloBaja(pedido.Número, ex, salidas), ex);
                            }
                            if (resultadoProcedimiento <= 0)
                            {
                                throw new Exception(ReglaBajaStockNota.MensajeFalloBaja(pedido.Número, new Exception(
                                    $"prdExtrProducto no ha contabilizado el diario {Constantes.DiariosProducto.ENTREGA_FACTURADA} (devuelve {resultadoProcedimiento})"), salidas));
                            }
                        }).ConfigureAwait(false);

                    transaccion.Confirmar();
                }
                catch
                {
                    transaccion.Deshacer();
                    if (transaccion.EsPropia)
                    {
                        // Lo que EF tiene en memoria (líneas en −2, NotasEntrega, PreExtrProducto…) ya no está en la BD: si se quedara,
                        // el siguiente SaveChanges del mismo contexto (la siguiente nota de Facturar rutas) lo guardaría.
                        bd.OlvidarCambiosSinGuardar(db, pedido);
                    }
                    throw;
                }
            }

            return resultado;
        }

        /// <summary>Los pasos de siempre de la nota (2 a 6) y, si hay algo ya facturado, la baja de stock, dentro de la transacción.</summary>
        private async Task ProcesarYGuardar(CabPedidoVta pedido, string usuario, bool conExtractoRuta, Cliente cliente,
            List<LinPedidoVta> lineasAProcesar, bool hayLineasYaFacturadas, NotaEntregaCreadaDTO resultado, Func<int, Task> darDeBaja)
        {
            // 2. Número de nota de entrega. NestoAPI#756: ContadoresGlobales.NotaEntrega guarda el ÚLTIMO usado (como en
            // Nesto viejo); antes se cogía tal cual y se guardaba +1 por EF, y cada nota detrás de una de Nesto viejo
            // repetía su número. Se reserva en BD con el numerador (UPDATE…OUTPUT); la entidad no se toca para que el
            // SaveChanges no lo pise.
            int numeroNotaEntrega = await numeradorNotasEntrega.Siguiente(db).ConfigureAwait(false);
            System.Diagnostics.Debug.WriteLine($"     [ServicioNotasEntrega] Número de nota de entrega asignado: {numeroNotaEntrega}");

            // Número de traspaso para PreExtrProducto (si hay líneas ya facturadas). ContadoresGlobales.TraspasoAlmacén
            // guarda el ÚLTIMO usado: antes se cogía tal cual y la nota repetía el traspaso anterior (05/10/26). Se
            // reserva en BD con el numerador común (UPDATE…OUTPUT); la entidad no se toca para que el SaveChanges no lo pise.
            // Incidencia 1629: es también lo que separa las líneas de esta nota en el diario _EntregFac.
            int numeroTraspaso = 0;
            if (hayLineasYaFacturadas)
            {
                numeroTraspaso = await numeradorTraspasos.Siguiente(db).ConfigureAwait(false);
                System.Diagnostics.Debug.WriteLine($"     [ServicioNotasEntrega] Número de traspaso asignado: {numeroTraspaso}");
            }

            // 3. Procesar cada línea
            foreach (var linea in lineasAProcesar)
            {
                // 3a. Insertar en NotasEntrega
                var notaEntregaLinea = new NotaEntrega
                {
                    NºOrden = linea.Nº_Orden,
                    Numero = numeroNotaEntrega,
                    Fecha = DateTime.Now
                };
                db.NotasEntregas.Add(notaEntregaLinea);

                // 3b. Cambiar estado de la línea a NOTA_ENTREGA
                linea.Estado = Constantes.EstadosLineaVenta.NOTA_ENTREGA;

                // 3b.1. Actualizar ubicaciones relacionadas con esta línea
                ActualizarUbicacionesLineaNotaEntrega(pedido, linea);

                // 3c. Si YaFacturado=true, dar de baja el stock
                if (linea.YaFacturado)
                {
                    await DarDeBajaStock(pedido, linea, usuario, numeroTraspaso);
                }

                // 3d. Acumular contadores
                resultado.NumeroLineas++;
                resultado.BaseImponible += linea.Base_Imponible;
            }

            // 3. Obtener siguiente Nº_Orden negativo para ExtractoRuta
            System.Diagnostics.Debug.WriteLine($"     [ServicioNotasEntrega] Obteniendo siguiente Nº_Orden negativo para ExtractoRuta");
            var minOrden = await db.ExtractoRutas
                .Where(e => e.Empresa == pedido.Empresa.Trim())
                .Select(e => (int?)e.Nº_Orden)
                .MinAsync() ?? 0;

            int nuevoOrdenNegativo = minOrden < 0 ? minOrden - 1 : -1;
            System.Diagnostics.Debug.WriteLine($"     [ServicioNotasEntrega] Nº_Orden negativo asignado: {nuevoOrdenNegativo}");

            // 4. Obtener datos de la primera línea para ExtractoRuta
            var primeraLinea = lineasAProcesar.First();

            // 5. Insertar en ExtractoRuta SOLO si el tipo de ruta lo requiere (Ruta Propia SÍ, Agencia NO)
            var tipoRuta = TipoRutaFactory.ObtenerPorNumeroRuta(pedido.Ruta);
            if (conExtractoRuta && tipoRuta?.DebeInsertarEnExtractoRuta() == true)
            {
                System.Diagnostics.Debug.WriteLine($"     [ServicioNotasEntrega] Insertando en ExtractoRuta (Ruta {pedido.Ruta} requiere inserción)");
                var extractoRuta = new ExtractoRuta
                {
                    Empresa = pedido.Empresa,
                    Nº_Orden = nuevoOrdenNegativo,
                    Número = pedido.Nº_Cliente,
                    Contacto = pedido.Contacto,
                    CodPostal = cliente?.CodPostal,
                    Fecha = DateTime.Now,
                    Nº_Documento = numeroNotaEntrega.ToString().PadLeft(10),
                    Efecto = null,
                    Concepto = ExtractosRuta.ServicioExtractoRuta.ConceptoDesdeComentarios(pedido.Comentarios),
                    Importe = 0,
                    ImportePdte = 0,
                    Delegación = primeraLinea.Delegación,
                    FormaVenta = primeraLinea.Forma_Venta,
                    Vendedor = pedido.Vendedor,
                    FechaVto = null,
                    FormaPago = pedido.Forma_Pago,
                    Ruta = pedido.Ruta,
                    Estado = 0,
                    TipoRuta = Constantes.ExtractoRuta.TIPO_RUTA_PEDIDO,
                    Usuario = usuario,
                    Fecha_Modificación = DateTime.Now
                };
                _ = db.ExtractoRutas.Add(extractoRuta);
            }
            else
            {
                System.Diagnostics.Debug.WriteLine($"     [ServicioNotasEntrega] NO se inserta en ExtractoRuta (Ruta {pedido.Ruta} no lo requiere)");
            }

            // 6. Guardar todos los cambios (dentro de la transacción de la nota)
            System.Diagnostics.Debug.WriteLine($"     [ServicioNotasEntrega] Guardando cambios en BD (SaveChangesAsync)...");
            _ = await db.SaveChangesAsync();

            // 7. Si había líneas ya facturadas, prdExtrProducto para reducir el stock (también dentro de la transacción)
            if (hayLineasYaFacturadas)
            {
                await darDeBaja(numeroTraspaso).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Da de baja el stock de una línea ya facturada insertando en PreExtrProducto.
        /// El procedimiento prdExtrProducto se ejecutará automáticamente después de guardar todos los cambios.
        /// </summary>
        private async Task DarDeBajaStock(CabPedidoVta pedido, LinPedidoVta linea, string usuario, int numeroTraspaso)
        {
            var preExtr = new PreExtrProducto
            {
                Empresa = pedido.Empresa,
                Número = linea.Producto,
                Fecha = DateTime.Now,
                Nº_Cliente = pedido.Nº_Cliente,
                ContactoCliente = pedido.Contacto,
                // Envíos perdidos (17/12/26): la nota de REPOSICIÓN lleva la agencia y el envío en el texto (el diario sigue siendo _EntregFac)
                Texto = Agencias.Perdidos.ReglasEnvioPerdido.TextoBajaStockNota(pedido.Comentarios) ?? $"Entrega de productos ya facturados pedido {pedido.Número}",
                Almacén = linea.Almacén,
                Grupo = linea.Grupo,
                Cantidad = (short)-linea.Cantidad.GetValueOrDefault(), // NEGATIVO para dar de baja stock
                Importe = linea.Base_Imponible,
                Delegación = linea.Delegación,
                Forma_Venta = linea.Forma_Venta,
                Asiento_Automático = true,
                LinPedido = linea.Nº_Orden,
                NºPedido = pedido.Número,        // Campo Pedido: número del pedido
                NºTraspaso = numeroTraspaso,     // Campo Traspaso: de ContadoresGlobales.TraspasoAlmacén
                Diario = Constantes.DiariosProducto.ENTREGA_FACTURADA,
                Usuario = usuario,
                Fecha_Modificación = DateTime.Now,
                Estado = 0 // Pendiente de procesar
            };

            _ = await extractos.CrearLineas(db, new List<PreExtrProducto> { preExtr });

            // Nota: prdExtrProducto se ejecutará automáticamente al finalizar el procesamiento de la nota de entrega
            // para procesar todos los registros de PreExtrProducto con diario _EntregFac y actualizar el stock.
            // El procedimiento usará LinPedido para buscar la ubicación reservada (Ubicaciones.NºOrdenVta)
            // y actualizará su estado automáticamente.
        }

        /// <summary>
        /// Actualiza el estado de las ubicaciones asociadas a una línea de pedido cuando se crea la nota de entrega.
        /// Busca todas las ubicaciones con estado RESERVADO_PICKING (3) que correspondan a la línea del pedido
        /// y las cambia a estado ENTREGADO_NOTA_ENTREGA (-3).
        /// </summary>
        /// <param name="pedido">Cabecera del pedido</param>
        /// <param name="linea">Línea del pedido procesada</param>
        private void ActualizarUbicacionesLineaNotaEntrega(CabPedidoVta pedido, LinPedidoVta linea)
        {
            System.Diagnostics.Debug.WriteLine($"     [ServicioNotasEntrega] Actualizando ubicaciones para línea {linea.Nº_Orden} del pedido {pedido.Número}");

            // Buscar todas las ubicaciones relacionadas con esta línea que estén en estado RESERVADO_PICKING
            var ubicacionesRelacionadas = db.Ubicaciones
                .Where(u => u.PedidoVta == pedido.Número
                         && u.NºOrdenVta == linea.Nº_Orden
                         && u.Estado == Constantes.Ubicaciones.RESERVADO_PICKING)
                .ToList();

            System.Diagnostics.Debug.WriteLine($"     [ServicioNotasEntrega] Encontradas {ubicacionesRelacionadas.Count} ubicaciones para actualizar");

            // Actualizar el estado de todas las ubicaciones encontradas
            foreach (var ubicacion in ubicacionesRelacionadas)
            {
                ubicacion.Estado = Constantes.Ubicaciones.ENTREGADO_NOTA_ENTREGA;
                System.Diagnostics.Debug.WriteLine($"     [ServicioNotasEntrega] Ubicación {ubicacion.NºOrden} actualizada a estado {Constantes.Ubicaciones.ENTREGADO_NOTA_ENTREGA}");
            }

            // Nota: Los cambios se guardarán junto con el resto de cambios en el SaveChangesAsync() del método ProcesarNotaEntrega
        }
    }
}
