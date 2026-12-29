using NestoAPI.Infraestructure.Exceptions;
using NestoAPI.Infraestructure.PedidosVenta;
using NestoAPI.Infraestructure.PedidosVenta.Permisos;
using NestoAPI.Models;
using NestoAPI.Models.PedidosVenta;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Security.Principal;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.NotasEntrega
{
    /// <summary>
    /// Incidencia 1790: el cambio de entrega ya validado. La cabecera, sus líneas vivas y el DTO quedan IGUALES y con los valores nuevos: el resto del
    /// PUT lo ve como un cambio solo de cabecera. Lo que falta por hacer al guardar está aquí.
    /// </summary>
    public class CambioEntregaNotaPreparado
    {
        public EntregaNota Antes { get; set; }
        public EntregaNota Despues { get; set; }
        /// <summary>La casilla «servir en cuanto haya stock» (#688) que hay que guardar.</summary>
        public bool ServirPendienteAlHaberStock { get; set; }
        public AvisoPedidoDTO Aviso { get; set; }
        /// <summary>El pedido nuevo con solo los portes (con sus líneas), o null. Aún no está en el contexto.</summary>
        public CabPedidoVta PedidoPortes { get; set; }
        internal List<LinPedidoVta> LineasPortes { get; set; } = new List<LinPedidoVta>();
        internal Action AnadirAlContexto { get; set; } = () => { };
        internal Func<Task> Rastros { get; set; } = () => Task.CompletedTask;

        /// <summary>
        /// Justo antes del SaveChanges del PUT: mete en el contexto el pedido de los portes y devuelve el paso que deja la marca y el rastro en la
        /// MISMA transacción (detrás de <paramref name="previo"/>, si lo hay): o se guarda todo o nada.
        /// </summary>
        public PasoTrasGuardarPedido AlGuardar(int nota, PasoTrasGuardarPedido previo)
        {
            AnadirAlContexto();
            return new PasoTrasGuardarPedido
            {
                Operacion = $"Cambiar la entrega de la nota de entrega {nota}",
                Ejecutar = async () =>
                {
                    if (previo != null)
                    {
                        await previo.Ejecutar().ConfigureAwait(true);
                    }
                    await Rastros().ConfigureAwait(true);
                }
            };
        }
    }

    /// <summary>
    /// Incidencia 1790 (Carlos 29/12/26): lee lo que necesita <see cref="ReglaCambioEntregaNota"/> y prepara el cambio de entrega de una nota en el PUT del
    /// pedido. No guarda nada.
    /// </summary>
    public class ServicioCambioEntregaNota
    {
        private readonly NVEntities db;
        private readonly GestorPedidosVenta gestor;

        public ServicioCambioEntregaNota(NVEntities db, GestorPedidosVenta gestor)
        {
            this.db = db;
            this.gestor = gestor;
            LeerTipo = async (empresa, nota) => (await new RepositorioNotasEntregaCabecera(db).Leer(empresa, nota).ConfigureAwait(false))?.Tipo;
            LeerEnvios = (empresa, nota) => db.EnviosAgencias.Where(e => e.Empresa == empresa && e.Pedido == nota).ToList();
            RutaFicha = cab => RutaQueVale.Leer(db, cab.Empresa, cab.Nº_Cliente, cab.Contacto);
            LeerVendedoresGrupo = (empresa, nota) => db.VendedoresPedidosGruposProductos.Where(v => v.Empresa == empresa && v.Pedido == nota)
                .Select(v => v.Vendedor).ToList();
            FechaEntrega = (fecha, ruta, almacen, cp, cab) => gestor.FechaEntregaAjustada(fecha, ruta, almacen, cp, cab.Empresa, cab.Nº_Cliente, cab.Contacto);
            SiguienteNumeroPedido = () => db.TomarSiguienteNumeroPedido();
            PrimerVencimiento = PrimerVencimientoDeBD;
            CrearLinea = (linea, cab, vendedor) => gestor.CrearLineaVta(linea, cab.Empresa, cab, cab.IVA, vendedor);
            VendedorCuentaContable = pedido => gestor.CalcularVendedorCuentaContable(pedido);
            CrearVendedoresGrupo = (cab, usuario) => GestorComisiones.CrearVendedorPedidoGrupoProducto(db, cab, new PedidoVentaDTO { Usuario = usuario });
            GuardarRastro = (tabla, anterior, nuevo, usuario) => db.Database.ExecuteSqlCommandAsync(SQL_RASTRO, tabla, anterior, nuevo, usuario);
        }

        internal const string SQL_RASTRO = "INSERT INTO dbo.Modificaciones (Tabla, Anterior, Nuevo, Usuario) VALUES (@p0, @p1, @p2, @p3)";

        // Lo que sabe el controlador
        /// <summary>Quién es el usuario (sus grupos, su vendedor y su equipo).</summary>
        public Func<IPrincipal, Task<UsuarioAccesoPedido>> LeerUsuario { get; set; }
        /// <summary>(empresa, nota) → el picking en curso que la lleva, o null.</summary>
        public Func<string, int, Task<int?>> LeerPickingEnCurso { get; set; }
        /// <summary>Los almacenes que se pueden elegir en un pedido (GET api/PedidosVenta/Almacenes).</summary>
        public Func<string, Task<List<AlmacenDTO>>> LeerAlmacenes { get; set; }
        /// <summary>La base de los portes de las líneas vivas, con la regla de siempre (<see cref="ReglaBasePortes"/>: ni cupón ni cheque).</summary>
        public Func<CabPedidoVta, List<LinPedidoVta>, decimal> BasePortes { get; set; }
        /// <summary>La nota es de un canal externo, que no lleva portes nuestros.</summary>
        public Func<CabPedidoVta, bool> EsCanalExterno { get; set; } = cab => false;

        // Sustituibles en los tests
        /// <summary>(empresa, nota) → el tipo de su fila de NotasEntregaCabecera (null sin fila: «Entrega»).</summary>
        internal Func<string, int, Task<string>> LeerTipo { get; set; }
        internal Func<string, int, List<EnviosAgencia>> LeerEnvios { get; set; }
        internal Func<CabPedidoVta, string> RutaFicha { get; set; }
        internal Func<string, int, List<string>> LeerVendedoresGrupo { get; set; }
        internal Func<DateTime, string, string, string, CabPedidoVta, DateTime> FechaEntrega { get; set; }
        internal Func<string, string, Task<DateTime?>> ProximaLlegadaReposicion { get; set; } = LectorProximaReposicionTienda.Leer;
        internal Func<bool> ModoJuntoAdmitido { get; set; } = () => new RepositorioJuntoConPendiente().ModoAdmitido();
        internal Func<PedidoVentaDTO, string, LineaPedidoVentaDTO> CondonacionClub { get; set; } = Club.CondonacionPortesClub.AnadirEnPedidoNuevo;
        internal Func<int> SiguienteNumeroPedido { get; set; }
        internal Func<CabPedidoVta, DateTime, DateTime> PrimerVencimiento { get; set; }
        internal Func<LineaPedidoVentaDTO, CabPedidoVta, string, LinPedidoVta> CrearLinea { get; set; }
        internal Func<PedidoVentaDTO, string> VendedorCuentaContable { get; set; }
        internal Action<CabPedidoVta, string> CrearVendedoresGrupo { get; set; }
        internal Func<string, string, string, string, Task> GuardarRastro { get; set; }
        internal Func<DateTime> Hoy { get; set; } = () => DateTime.Today;

        /// <summary>
        /// Null si el PUT no cambia la entrega (no es una nota, o solo toca la cabecera). Si el cambio no puede ser, lanza la excepción con su mensaje
        /// (400, 403 o el 409 de los portes) y no ha tocado nada.
        /// </summary>
        /// <param name="usuario">Quien guarda, para la auditoría.</param>
        public async Task<CambioEntregaNotaPreparado> Preparar(CabPedidoVta nota, PedidoVentaDTO pedido, Cliente ficha, IPrincipal principal, string usuario)
        {
            if (nota == null || !nota.NotaEntrega || pedido?.Lineas == null)
            {
                return null;
            }
            bool esCambio = ReglaCambioEntregaNota.EsCambioDeEntrega(nota, pedido);
            if (esCambio)
            {
                // Una nota de recogida o de cobro no se envía al cliente: su cabecera se cambia como siempre, sin portes ni «todo junto»
                string tipo = await LeerTipo(nota.Empresa, nota.Número).ConfigureAwait(true);
                esCambio = TiposNotaEntrega.DeLaNota(true, tipo) == TiposNotaEntrega.ENTREGA;
                if (!esCambio && ReglaCambioEntregaNota.CambiaAlmacen(nota, pedido))
                {
                    throw Error(nota, ReglaCambioEntregaNota.Prefijo(nota.Número) + "es una nota de recogida o de cobro, y el almacén solo se cambia en las de entrega.");
                }
            }
            string noAdmitido = ReglaCambioEntregaNota.CambioNoAdmitido(nota, pedido, toleraEntrega: esCambio);
            if (noAdmitido != null)
            {
                throw Error(nota, ReglaCambioEntregaNota.MensajeCambioNoAdmitido(nota.Número, noAdmitido), "NOTA_ENTREGA_CAMBIO_NO_ADMITIDO");
            }
            if (!esCambio)
            {
                return null;
            }

            string prefijo = ReglaCambioEntregaNota.Prefijo(nota.Número);
            await ComprobarPermiso(nota, ficha, principal).ConfigureAwait(true);
            List<LinPedidoVta> vivas = nota.LinPedidoVtas.Where(ReglaCambioEntregaNota.EsViva).ToList();
            if (!vivas.Any())
            {
                throw Error(nota, prefijo + "ya no le queda nada por entregar.");
            }
            if (Constantes.Pedidos.ModosServicio.EsRetenido(nota.ModoServicio))
            {
                throw Error(nota, prefijo + "está retenida. Libérela antes.");
            }
            string bloqueo = CambioAlmacenPedido.Motivo(vivas, false, LeerEnvios(nota.Empresa, nota.Número),
                await LeerPickingEnCurso(nota.Empresa, nota.Número).ConfigureAwait(true), prefijo);
            if (bloqueo != null)
            {
                throw Error(nota, bloqueo);
            }
            EntregaNota antes = ReglaCambioEntregaNota.Actual(nota);
            EntregaNota despues = ReglaCambioEntregaNota.Pedida(nota, pedido, () => RutaFicha(nota), out string incoherente);
            if (incoherente != null)
            {
                throw Error(nota, prefijo + incoherente);
            }
            if (ReglaCambioEntregaNota.CambiaAlmacen(nota, pedido))
            {
                List<AlmacenDTO> almacenes = await LeerAlmacenes(nota.Empresa).ConfigureAwait(true);
                if (!almacenes.Any(a => !a.EsFicticio && string.Equals(a.Codigo?.Trim(), despues.Almacen, StringComparison.OrdinalIgnoreCase)))
                {
                    throw Error(nota, prefijo + $"el almacén {despues.Almacen} no existe o no se puede elegir en un pedido.");
                }
            }

            DateTime hoy = Hoy();
            string codigoPostal = ficha?.CodPostal?.Trim() ?? "";
            DateTime? elegida = ReglaCambioEntregaNota.FechaElegida(vivas, pedido.Lineas, hoy);
            bool enTienda = ValidadoresServirJunto.TextosServirJuntoTienda.EsTienda(despues.Almacen);
            DateTime? llegada = enTienda ? elegida ?? await ProximaLlegadaReposicion(Constantes.Almacenes.ALGETE, despues.Almacen).ConfigureAwait(true) : null;
            DateTime fecha = enTienda ? llegada ?? CreadorNotaEntregaPendiente.FECHA_ENTREGA_SIN_DETERMINAR
                : FechaEntrega(elegida ?? hoy, despues.Ruta, despues.Almacen, codigoPostal, nota);

            // Los portes: solo al pasar de recogerse a enviarse, y ANTES de tocar nada (puede ser un 409)
            ResultadoPortes portes = antes.SeRecoge && !despues.SeRecoge ? CalcularPortes(nota, pedido, vivas, despues, codigoPostal, hoy) : null;
            PedidoVentaDTO pedidoPortes = null;
            if (portes != null)
            {
                pedidoPortes = MontarPedidoPortes(nota, pedido, vivas, portes, despues, fecha, codigoPostal, hoy, usuario);
                if (pedidoPortes.Lineas.Sum(l => l.PrecioUnitario * l.Cantidad) <= 0)
                {
                    pedidoPortes = null; // el club se los condona enteros
                }
            }
            decimal importePortes = pedidoPortes?.Lineas.Sum(l => l.PrecioUnitario * l.Cantidad) ?? 0;
            if (pedidoPortes != null)
            {
                DecidirPortes(nota, pedido, portes, importePortes, despues);
            }

            // Todo validado: a partir de aquí se deja igual en la entidad y en el DTO
            string rastroAntes = ReglaCambioEntregaNota.RastroAntes(nota.Empresa, nota.Número, antes, vivas.Select(l => l.Fecha_Entrega));
            bool yaTeniaPedidoDePortes = ReglaCambioEntregaNota.TienePedidoDePortes(nota.Comentarios);
            bool portesContraReembolso = ReglaCambioEntregaNota.PortesContraReembolso(nota);
            Aplicar(nota, pedido, despues, fecha);
            var preparado = new CambioEntregaNotaPreparado { Antes = antes, Despues = despues, ServirPendienteAlHaberStock = !despues.SeRecoge };
            if (pedidoPortes != null)
            {
                CrearPedidoPortes(preparado, nota, pedido, pedidoPortes, fecha, hoy, usuario);
            }
            int? numeroPortes = preparado.PedidoPortes?.Número;
            nota.Comentarios = pedido.comentarios = ReglaCambioEntregaNota.Comentarios(pedido.comentarios, hoy, UsuarioSinDominio(usuario), antes, despues, llegada, numeroPortes);
            preparado.Aviso = new AvisoPedidoDTO
            {
                Tipo = ReglaCambioEntregaNota.TIPO_AVISO,
                Mensaje = ReglaCambioEntregaNota.Aviso(nota.Número, antes, despues, fecha, enTienda && llegada == null, numeroPortes, importePortes,
                    portesContraReembolso, yaTeniaPedidoDePortes),
                Datos = new { despues.Almacen, despues.Ruta, FechaEntrega = fecha.ToString("yyyy-MM-dd"), PedidoPortes = numeroPortes, Portes = importePortes }
            };
            string usuarioRastro = UsuarioAuditoriaHelper.ParaAuditoria(usuario);
            string rastroDespues = ReglaCambioEntregaNota.RastroDespues(despues, fecha, numeroPortes, importePortes);
            string marca = despues.SeRecoge ? null : ReglaNotaRutaTodoJunto.MarcaNueva(nota.PedidoOrigen ?? 0, nota.AlbaranOrigen ?? 0, antes.Almacen);
            string clave = ReglaNotaRutaTodoJunto.Clave(nota.Empresa, nota.Número);
            preparado.Rastros = async () =>
            {
                await GuardarRastro(ReglaCambioEntregaNota.TABLA_RASTRO, rastroAntes, rastroDespues, usuarioRastro).ConfigureAwait(true);
                if (marca != null)
                {
                    // Novedad 1711: con la marca, el PUT y «Servir lo que hay» ya no la pueden partir
                    await GuardarRastro(ReglaNotaRutaTodoJunto.TABLA_MARCA, clave, marca, usuarioRastro).ConfigureAwait(true);
                }
            };
            return preparado;
        }

        private static NestoBusinessException Error(CabPedidoVta nota, string mensaje, string codigo = "NOTA_CAMBIO_ENTREGA_NO_VALIDO")
            => new NestoBusinessException(mensaje, ReglaCambioEntregaNota.Contexto(codigo, nota.Empresa, nota.Número, nota.Nº_Cliente)) { IsWarning = true };

        /// <summary>Los de «Pagar todo y servir lo que falta», el vendedor del pedido o de la ficha del cliente y su jefe de equipo.</summary>
        private async Task ComprobarPermiso(CabPedidoVta nota, Cliente ficha, IPrincipal principal)
        {
            UsuarioAccesoPedido quien = await LeerUsuario(principal).ConfigureAwait(true);
            if (quien != null && !quien.EsClienteTienda)
            {
                if (quien.SinUsuario || ReglaRecogerTienda.PuedeUsar(principal))
                {
                    return;
                }
                var acceso = new PedidoAcceso
                {
                    Vendedor = nota.Vendedor,
                    VendedoresGrupo = (LeerVendedoresGrupo(nota.Empresa, nota.Número) ?? new List<string>()).Concat(new[] { ficha?.Vendedor }).ToList()
                };
                if (ReglaAccesoPedido.EquipoCompleto(quien).Intersect(acceso.Vendedores(), StringComparer.OrdinalIgnoreCase).Any())
                {
                    return;
                }
            }
            throw new NestoBusinessException(ReglaCambioEntregaNota.MensajeSinPermiso(nota.Número),
                ReglaCambioEntregaNota.Contexto(ReglaCambioEntregaNota.ERROR_PERMISO, nota.Empresa, nota.Número, nota.Nº_Cliente))
            { StatusCode = HttpStatusCode.Forbidden, IsWarning = true };
        }

        /// <summary>
        /// Los portes que llevaría como un pedido normal (GestorPortes, la misma cuenta que al guardarlo), o null si no le corresponden. Va todo junto:
        /// cuentan todas las líneas vivas. La casilla «Añadir portes» no se mira: sin portes solo si llega al mínimo o está exenta.
        /// </summary>
        private ResultadoPortes CalcularPortes(CabPedidoVta nota, PedidoVentaDTO pedido, List<LinPedidoVta> vivas, EntregaNota despues, string codigoPostal, DateTime hoy)
        {
            ResultadoPortes resultado = GestorPortes.CalcularPortes(new PedidoPortesInput
            {
                CodigoPostal = codigoPostal,
                Ruta = despues.Ruta,
                // Carlos 29/12/26: se calculan con la forma de pago que llevará el pedido de portes (ver CrearPedidoPortes): la de la nota si es
                // en efectivo contra reembolso (con su comisión), tarjeta y prepago en los demás casos
                FormaPago = ReglaCambioEntregaNota.PortesContraReembolso(nota) ? nota.Forma_Pago?.Trim() : ReglaCambioEntregaNota.FORMA_PAGO_PORTES,
                PlazosPago = ReglaCambioEntregaNota.PortesContraReembolso(nota) ? nota.PlazosPago?.Trim() : ReglaCambioEntregaNota.PLAZOS_PAGO_PORTES,
                CCC = null,
                PeriodoFacturacion = nota.Periodo_Facturacion?.Trim(),
                NotaEntrega = false,
                EsCanalExterno = EsCanalExterno(nota),
                Iva = nota.IVA?.Trim(),
                BaseImponibleProductos = BasePortes(nota, vivas),
                AnadirPortes = true,
                FechaPedido = hoy
            });
            return resultado.PortesGratis || resultado.ImportePortes <= 0 ? null : resultado;
        }

        private void DecidirPortes(CabPedidoVta nota, PedidoVentaDTO pedido, ResultadoPortes portes, decimal importe, EntregaNota despues)
        {
            decimal minimo = portes.ImporteMinimoPedidoSinPortes;
            decimal baseImponible = portes.ImporteActualPedido;
            string motivo = despues.Almacen != Constantes.Almacenes.ALGETE
                ? $"solo se puede si se envía desde Algete (ALG), que es de donde sale en el picking, y esta saldría de {despues.Almacen}."
                : !ModoJuntoAdmitido() ? "falta preparar la base de datos para el modo «Junto con lo pendiente del cliente»." : null;
            if (motivo != null)
            {
                throw ReglaCambioEntregaNota.PortesSinOpcion(nota.Empresa, nota.Número, nota.Nº_Cliente, baseImponible, minimo, importe, motivo);
            }
            if (string.Equals(pedido.PortesNota?.Trim(), ReglaCambioEntregaNota.FACTURA_SOLO_PORTES, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }
            throw pedido.AvisaPortesNota == true
                ? ReglaCambioEntregaNota.PreguntaPortes(nota.Empresa, nota.Número, nota.Nº_Cliente, baseImponible, minimo, importe)
                : ReglaCambioEntregaNota.PortesSinPreguntar(nota.Empresa, nota.Número, nota.Nº_Cliente, baseImponible, minimo, importe);
        }

        private static void Aplicar(CabPedidoVta nota, PedidoVentaDTO pedido, EntregaNota despues, DateTime fecha)
        {
            nota.Ruta = pedido.ruta = despues.Ruta;
            // La casilla de «servir en cuanto haya stock» la decide el cambio, no lo que venga
            pedido.servirPendienteAlHaberStock = null;
            if (!despues.SeRecoge)
            {
                // Lo pagado entero en la tienda y enviado sale TODO JUNTO, nunca por partes
                nota.ModoServicio = pedido.modoServicio = Constantes.Pedidos.ModosServicio.TODO_JUNTO;
                nota.ServirJunto = pedido.servirJunto = true;
            }
            foreach (LinPedidoVta linea in nota.LinPedidoVtas)
            {
                if (ReglaCambioEntregaNota.EsViva(linea))
                {
                    linea.Almacén = despues.Almacen;
                    linea.Fecha_Entrega = fecha;
                }
                LineaPedidoVentaDTO dto = pedido.Lineas.FirstOrDefault(l => l.id == linea.Nº_Orden);
                if (dto != null)
                {
                    // Las ya entregadas (−2) se quedan como están, aunque la pantalla las haya cambiado con las demás
                    dto.almacen = linea.Almacén?.Trim();
                    dto.fechaEntrega = linea.Fecha_Entrega;
                }
            }
        }

        /// <summary>El pedido de los portes como DTO: la línea de portes del guardado normal y, si toca, la condonación del club.</summary>
        private PedidoVentaDTO MontarPedidoPortes(CabPedidoVta nota, PedidoVentaDTO pedido, List<LinPedidoVta> vivas, ResultadoPortes portes, EntregaNota despues,
            DateTime fecha, string codigoPostal, DateTime hoy, string usuario)
        {
            List<LineaPedidoVentaDTO> dtosVivos = pedido.Lineas.Where(d => vivas.Any(l => l.Nº_Orden == d.id)).ToList();
            LineaPedidoVentaDTO linea = GestorPortes.CrearLineaPortesPut(portes, dtosVivos, vivas, nota.IVA)
                ?? throw Error(nota, ReglaCambioEntregaNota.Prefijo(nota.Número) + "sus líneas han cambiado desde que la abrió. Vuelva a cargarla e inténtelo de nuevo.");
            linea.almacen = despues.Almacen;
            linea.fechaEntrega = fecha;
            linea.usuario = usuario;
            var resultado = new PedidoVentaDTO
            {
                empresa = nota.Empresa,
                cliente = nota.Nº_Cliente,
                contacto = nota.Contacto,
                ruta = despues.Ruta,
                iva = nota.IVA,
                fecha = hoy
            };
            resultado.Lineas.Add(linea);
            _ = CondonacionClub(resultado, codigoPostal);
            if (portes.ComisionReembolso > 0 && !string.IsNullOrWhiteSpace(portes.CuentaReembolso)
                && resultado.Lineas.Sum(l => l.PrecioUnitario * l.Cantidad) > 0)
            {
                // Solo cuando la nota es en efectivo contra reembolso (CalcularPortes) y quedan portes que cobrar (si el club los condona todos no
                // se hace un pedido solo para la comisión): la comisión, como en cualquier pedido
                resultado.Lineas.Add(new LineaPedidoVentaDTO
                {
                    tipoLinea = linea.tipoLinea,
                    almacen = linea.almacen,
                    Producto = portes.CuentaReembolso,
                    Cantidad = 1,
                    delegacion = linea.delegacion,
                    formaVenta = linea.formaVenta,
                    estado = linea.estado,
                    texto = Constantes.Portes.TEXTO_COMISION_REEMBOLSO,
                    PrecioUnitario = portes.ComisionReembolso,
                    iva = linea.iva,
                    vistoBueno = true,
                    usuario = linea.usuario,
                    fechaEntrega = linea.fechaEntrega
                });
            }
            return resultado;
        }

        /// <summary>
        /// El pedido normal (no nota) con solo los portes. En modo 6, «Junto con lo pendiente del cliente»: el picking que saca la nota lo arrastra y él
        /// solo espera a la nota, así que van en el mismo envío y Almacén lo factura por el circuito de siempre.
        /// </summary>
        private void CrearPedidoPortes(CambioEntregaNotaPreparado preparado, CabPedidoVta nota, PedidoVentaDTO pedido, PedidoVentaDTO pedidoPortes, DateTime fecha,
            DateTime hoy, string usuario)
        {
            int numero = SiguienteNumeroPedido();
            CabPedidoVta cabecera = CreadorNotaEntregaPendiente.CabeceraNota(nota, numero, null, UsuarioAuditoriaHelper.ParaAuditoria(usuario), hoy,
                Constantes.Pedidos.ModosServicio.JUNTO_CON_LO_PENDIENTE, ReglaCambioEntregaNota.ComentarioPedidoPortes(nota.Número));
            cabecera.NotaEntrega = false;
            cabecera.PedidoOrigen = null; // solo lo llevan las notas de entrega
            cabecera.ComentarioPicking = null;
            // Carlos 29/12/26: si la nota es en efectivo contra reembolso, los portes también (el reembolso es el pedido, más los portes, más la
            // comisión). Si no, nunca la forma de pago de la nota: a plazos o financiada no tiene sentido para unos euros, y un reembolso de 3 o
            // 6 € le cuesta a la agencia más o menos lo que se factura: tarjeta y prepago, y el usuario acuerda con el cliente cómo los paga.
            if (!ReglaCambioEntregaNota.PortesContraReembolso(nota))
            {
                cabecera.Forma_Pago = ReglaCambioEntregaNota.FORMA_PAGO_PORTES;
                cabecera.PlazosPago = ReglaCambioEntregaNota.PLAZOS_PAGO_PORTES;
                cabecera.CCC = null;
            }
            cabecera.Primer_Vencimiento = PrimerVencimiento(cabecera, hoy);
            string vendedor = VendedorCuentaContable(pedido);
            foreach (LineaPedidoVentaDTO dto in pedidoPortes.Lineas)
            {
                LinPedidoVta linea = CrearLinea(dto, cabecera, vendedor);
                linea.Fecha_Entrega = fecha; // la misma que la nota
                preparado.LineasPortes.Add(linea);
            }
            preparado.PedidoPortes = cabecera;
            preparado.AnadirAlContexto = () =>
            {
                _ = db.CabPedidoVtas.Add(cabecera);
                CrearVendedoresGrupo(cabecera, usuario);
                foreach (LinPedidoVta linea in preparado.LineasPortes)
                {
                    _ = db.LinPedidoVtas.Add(linea);
                }
            };
        }

        /// <summary>El primer vencimiento como al crear un pedido: el plazo desde hoy, llevado a los días de pago del cliente.</summary>
        private DateTime PrimerVencimientoDeBD(CabPedidoVta cabecera, DateTime hoy)
        {
            PlazoPago plazo = db.PlazosPago.SingleOrDefault(p => p.Empresa == cabecera.Empresa && p.Número == cabecera.PlazosPago);
            if (plazo == null)
            {
                return hoy;
            }
            DateTime vencimiento = hoy.AddDays(plazo.DíasPrimerPlazo).AddMonths(plazo.MesesPrimerPlazo);
            var ajustado = new System.Data.Entity.Core.Objects.ObjectParameter("FechaOut", typeof(DateTime));
            _ = db.prdAjustarDíasPagoCliente(cabecera.Empresa, cabecera.Nº_Cliente, cabecera.Contacto, vencimiento, ajustado);
            return ajustado.Value is DateTime f ? f : vencimiento;
        }

        private static string UsuarioSinDominio(string usuario) => usuario == null ? "" : usuario.Substring(usuario.LastIndexOf('\\') + 1).Trim();
    }
}
