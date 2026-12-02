using NestoAPI.Infraestructure.AlbaranesVenta;
using NestoAPI.Infraestructure.Facturas;
using NestoAPI.Infraestructure.PedidosVenta;
using NestoAPI.Models;
using NestoAPI.Models.Rectificativas;
using NestoAPI.Infraestructure.Exceptions;
using System;
using System.Collections.Generic;
using System.Data.Entity;
using System.Linq;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.Rectificativas
{
    /// <summary>
    /// Gestor para copiar facturas y crear rectificativas.
    /// Issue #85 - Preparado para integración con Issue #38 (LinFacturaVtaRectificacion)
    /// </summary>
    public class GestorCopiaPedidos : IGestorCopiaPedidos
    {
        private readonly NVEntities _db;
        private readonly IServicioPedidosVenta _servicioPedidos;
        private readonly IServicioAlbaranesVenta _servicioAlbaranes;
        private readonly IServicioFacturas _servicioFacturas;
        private readonly IAlmacenRectificativasPendientes _almacenRectificativasPendientes;
        private readonly IAlmacenAbonosDeshechos _almacenAbonosDeshechos;

        public GestorCopiaPedidos(
            NVEntities db,
            IServicioPedidosVenta servicioPedidos,
            IServicioAlbaranesVenta servicioAlbaranes,
            IServicioFacturas servicioFacturas,
            IAlmacenRectificativasPendientes almacenRectificativasPendientes = null,
            IAlmacenAbonosDeshechos almacenAbonosDeshechos = null)
        {
            _db = db ?? throw new ArgumentNullException(nameof(db));
            _servicioPedidos = servicioPedidos ?? throw new ArgumentNullException(nameof(servicioPedidos));
            _servicioAlbaranes = servicioAlbaranes ?? throw new ArgumentNullException(nameof(servicioAlbaranes));
            _servicioFacturas = servicioFacturas ?? throw new ArgumentNullException(nameof(servicioFacturas));
            // Issue #87: metadata de rectificación cuando la copia no factura automáticamente
            _almacenRectificativasPendientes = almacenRectificativasPendientes ?? new AlmacenRectificativasPendientes(_db);
            // NestoAPI#907: rastro de los abonos deshechos con pedido nuevo en serie normal
            _almacenAbonosDeshechos = almacenAbonosDeshechos ?? new AlmacenAbonosDeshechos(_db);
        }

        public async Task<CopiarFacturaResponse> CopiarFactura(CopiarFacturaRequest request, string usuario)
        {
            try
            {
                // Validar request
                ValidarRequest(request);

                // NestoAPI#699: abono + pedido nuevo para el mismo cliente (devuelto por la agencia)
                if (request.RehacerPedido)
                {
                    return await EjecutarAbonoYRehacerPedido(request, usuario);
                }

                // Si es operación AbonoYCargo, ejecutar flujo especial
                if (request.CrearAbonoYCargo)
                {
                    return await EjecutarAbonoYCargo(request, usuario);
                }

                // Si hay múltiples facturas, procesar según la opción de agrupar
                if (request.NumerosFactura != null && request.NumerosFactura.Count > 1)
                {
                    return await CopiarMultiplesFacturas(request, usuario);
                }

                // Ejecutar copia estándar (una sola factura)
                return await CopiarFacturaInterno(request, usuario);
            }
            catch (Exception ex)
            {
                // Registrar en ELMAH para diagnóstico
                // NestoAPI#182: puede ejecutarse dentro de la transacción de la copia/facturación
                // NestoAPI#400: salvo las denegaciones de negocio (le falta un dato a la petición),
                // que no son fallos del sistema. OJO: este Notificar es una llamada EXPLÍCITA y por
                // tanto NO pasa por GlobalExceptionFilter, así que el filtro de #361 no la cubría;
                // hay que aplicar aquí la misma regla, reutilizándola para no tener dos criterios.
                if (Filters.GlobalExceptionFilter.DebeRegistrarseEnElmah(ex))
                {
                    ElmahHelper.Notificar(ex);
                }

                return new CopiarFacturaResponse
                {
                    Exitoso = false,
                    // Una validación de negocio ya trae un mensaje claro para el usuario: no hace
                    // falta disfrazarla de error del sistema.
                    Mensaje = ex is NestoBusinessException ? ex.Message : $"Error al copiar factura: {ex.Message}"
                };
            }
        }

        /// <summary>
        /// Procesa múltiples facturas según la opción de agrupar.
        /// Issue #279 - SelectorFacturas
        /// </summary>
        private async Task<CopiarFacturaResponse> CopiarMultiplesFacturas(CopiarFacturaRequest request, string usuario)
        {
            if (request.AgruparEnUnaRectificativa)
            {
                // Agrupar todas las facturas en una sola rectificativa
                return await CopiarFacturasAgrupadas(request, usuario);
            }
            else
            {
                // Crear una rectificativa por cada factura
                return await CopiarFacturasSeparadas(request, usuario);
            }
        }

        /// <summary>
        /// Copia múltiples facturas agrupándolas en un solo pedido/rectificativa.
        /// </summary>
        private async Task<CopiarFacturaResponse> CopiarFacturasAgrupadas(CopiarFacturaRequest request, string usuario)
        {
            var response = new CopiarFacturaResponse();
            var todasLasLineas = new List<LinPedidoVta>();
            var facturasEncontradas = new List<string>();

            // Obtener líneas de todas las facturas
            foreach (var numeroFactura in request.NumerosFactura)
            {
                var (lineas, facturaReal, error) = await ObtenerLineasFacturaOPedido(request.Empresa, numeroFactura);
                if (!string.IsNullOrEmpty(error))
                {
                    response.Mensaje = $"Error en factura {numeroFactura}: {error}";
                    return response;
                }
                if (lineas.Any())
                {
                    todasLasLineas.AddRange(lineas);
                    facturasEncontradas.Add(facturaReal ?? numeroFactura);
                }
            }

            if (!todasLasLineas.Any())
            {
                response.Mensaje = "No se encontraron líneas en las facturas seleccionadas";
                return response;
            }

            // 16/11/26 (RV2600152/153): ni a quien no la compró, ni dos veces lo mismo. Antes de crear nada.
            string motivoNoAbonable = await MotivoNoSePuedeAbonar(request, todasLasLineas);
            if (motivoNoAbonable != null)
            {
                response.Mensaje = motivoNoAbonable;
                return response;
            }

            // Usar el request original pero con NumeroFactura como la primera factura
            // (para trazabilidad en comentarios)
            request.NumeroFactura = string.Join(", ", facturasEncontradas);

            // Crear pedido nuevo con todas las líneas
            var pedidoDestino = await CrearPedidoNuevo(request, todasLasLineas.First(), usuario);
            response.NumeroPedido = pedidoDestino.Número;

            // Copiar líneas de todas las facturas
            var lineasCopiadas = await CopiarLineasMultiples(request, todasLasLineas, pedidoDestino, usuario, facturasEncontradas);
            response.LineasCopiadas = lineasCopiadas;

            // Añadir comentarios
            string comentarioTrazabilidad = request.InvertirCantidades
                ? $"[Rectificativa de facturas: {string.Join(", ", facturasEncontradas)}]"
                : $"[Copia de facturas: {string.Join(", ", facturasEncontradas)}]";

            var partesComentario = new List<string>();
            if (!string.IsNullOrWhiteSpace(request.Comentarios))
            {
                partesComentario.Add(request.Comentarios.Trim());
            }
            partesComentario.Add(comentarioTrazabilidad);

            string comentarioFinal = string.Join(" ", partesComentario);
            pedidoDestino.Comentarios = string.IsNullOrEmpty(pedidoDestino.Comentarios)
                ? comentarioFinal
                : pedidoDestino.Comentarios + " " + comentarioFinal;

            await _db.SaveChangesAsync();

            // Crear albarán y factura si se solicitó
            string serieOrigen = request.InvertirCantidades ? await SerieDelPedido(request.Empresa, todasLasLineas.First().Número) : null;
            bool deshaceAbono = request.InvertirCantidades && EsDeshacerAbono(request, serieOrigen, pedidoDestino.Serie);
            // NestoAPI#892: invertir una RV hacia otra RV es la rectificativa de la rectificativa: se vinculan las líneas positivas
            bool rectificaRectificativa = ReglaRectificativaDeRectificativa.EsRectificarRectificativa(request, serieOrigen, pedidoDestino.Serie);
            if (deshaceAbono)
            {
                await AnotarAbonoDeshecho(request.Empresa, pedidoDestino.Número, lineasCopiadas, usuario);
            }
            if (request.CrearAlbaranYFactura)
            {
                await CrearAlbaranYFactura(request, response, pedidoDestino.Número, usuario, lineasCopiadas, deshaceAbono, rectificaRectificativa);
            }

            // Issues #36/#87: enviar a Verifactu (si se facturó) o guardar pendientes (si no)
            await RematarRectificativa(request, response, pedidoDestino.Número, lineasCopiadas, deshaceAbono, rectificaRectificativa);

            response.Exitoso = true;
            response.Mensaje = $"{(request.InvertirCantidades ? "Rectificativa" : "Copia")} creada: Pedido {response.NumeroPedido}" +
                (response.NumeroFactura != null ? $", Factura {response.NumeroFactura}" : "") +
                $". {lineasCopiadas.Count} líneas de {facturasEncontradas.Count} facturas.";

            return response;
        }

        // NestoAPI#39: una rectificativa (InvertirCantidades) va en su serie rectificativa
        // (NV→RV, CV→RC, EV/UL→RV; art. 6.1.a RD 1619/2012: las rectificativas exigen serie
        // específica). Con la serie RV/RC, el mapeador de Verifactu (#36) declara tipo R "por
        // diferencias" con las facturas rectificadas vinculadas, en vez del F1 en negativo de
        // antes. La copia normal (y las series sin rectificativa asociada, p. ej. GB) mantienen
        // la serie original. OJO: requiere las filas RV/RC en la tabla Series (contador de
        // numeración) — Scripts/Issue39_AltaSeriesRectificativas.sql antes de desplegar.
        /// <param name="serieFacturaRectificada">
        /// 11/11/26 (RV2600154/155): si lo que se copia es una rectificativa, la serie de la factura que rectificaba (de
        /// LinFacturaVtaRectificacion). Invertir una rectificativa es REHACER la factura: sale en positivo y va en esa serie (o en la
        /// normal de la rectificativa: RV→NV, RC→CV), nunca en RV/RC, que Verifactu no envía si no rectifica nada.
        /// </param>
        internal static string SerieParaPedidoNuevo(CopiarFacturaRequest request, CabPedidoVta pedidoOriginal, string serieFacturaRectificada = null)
        {
            string serieOriginal = pedidoOriginal?.Serie?.Trim();
            if (string.IsNullOrEmpty(serieOriginal))
            {
                serieOriginal = "NV";
            }
            if (Models.Facturas.RegistroSeriesVerifactu.EsSerieRectificativa(serieOriginal))
            {
                if (!request.InvertirCantidades)
                {
                    return serieOriginal; // la copia de un abono sigue siendo un abono (en negativo)
                }
                string rectificada = serieFacturaRectificada?.Trim();
                if (!string.IsNullOrEmpty(rectificada) && !Models.Facturas.RegistroSeriesVerifactu.EsSerieRectificativa(rectificada))
                {
                    return rectificada;
                }
                return SerieNormalDeRectificativa(serieOriginal);
            }
            if (!request.InvertirCantidades)
            {
                return serieOriginal;
            }
            string rectificativa = Models.Facturas.RegistroSeriesVerifactu.ObtenerSerieRectificativa(serieOriginal);
            return string.IsNullOrEmpty(rectificativa) ? serieOriginal : rectificativa;
        }

        /// <summary>11/11/26: la serie normal de una rectificativa (la primera serie que la tiene como rectificativa: RV→NV, RC→CV).</summary>
        internal static string SerieNormalDeRectificativa(string serieRectificativa)
        {
            string rectificativa = serieRectificativa?.Trim().ToUpperInvariant();
            foreach (string normal in new[] { "NV", "CV", "EV", "UL" })
            {
                if (string.Equals(Models.Facturas.RegistroSeriesVerifactu.ObtenerSerieRectificativa(normal)?.Trim(), rectificativa, StringComparison.OrdinalIgnoreCase))
                {
                    return normal;
                }
            }
            return "NV";
        }

        /// <summary>11/11/26: la serie de la factura que rectifica <paramref name="factura"/> (null si no es rectificativa o no se sabe).</summary>
        private async Task<string> SerieFacturaRectificada(string empresa, string factura)
        {
            string numero = factura?.Trim();
            if (string.IsNullOrEmpty(numero))
            {
                return null;
            }
            string original = await _db.LinFacturaVtaRectificaciones
                .Where(r => r.Empresa == empresa && r.NumeroFactura == numero)
                .Select(r => r.FacturaOriginalNumero)
                .FirstOrDefaultAsync();
            if (string.IsNullOrWhiteSpace(original))
            {
                return null;
            }
            string numeroOriginal = original.Trim();
            return (await _db.CabsFacturasVtas.Where(c => c.Empresa == empresa && c.Número == numeroOriginal).Select(c => c.Serie).FirstOrDefaultAsync())?.Trim();
        }

        /// <summary>
        /// Copia múltiples facturas creando una rectificativa separada por cada una.
        /// </summary>
        private async Task<CopiarFacturaResponse> CopiarFacturasSeparadas(CopiarFacturaRequest request, string usuario)
        {
            var response = new CopiarFacturaResponse
            {
                ResultadosIndividuales = new List<CopiarFacturaResponse>()
            };

            var exitosos = 0;
            var errores = 0;

            foreach (var numeroFactura in request.NumerosFactura)
            {
                // Crear un request individual para cada factura
                var requestIndividual = new CopiarFacturaRequest
                {
                    Empresa = request.Empresa,
                    Cliente = request.Cliente,
                    NumeroFactura = numeroFactura,
                    InvertirCantidades = request.InvertirCantidades,
                    AnadirAPedidoOriginal = false, // Siempre crear pedidos nuevos
                    MantenerCondicionesOriginales = request.MantenerCondicionesOriginales,
                    CrearAlbaranYFactura = request.CrearAlbaranYFactura,
                    ClienteDestino = request.ClienteDestino,
                    ContactoDestino = request.ContactoDestino,
                    Comentarios = request.Comentarios
                };

                var resultadoIndividual = await CopiarFacturaInterno(requestIndividual, usuario);
                response.ResultadosIndividuales.Add(resultadoIndividual);

                if (resultadoIndividual.Exitoso)
                {
                    exitosos++;
                }
                else
                {
                    errores++;
                }
            }

            // Rellenar campos principales con el primer resultado exitoso (para compatibilidad)
            var primerExitoso = response.ResultadosIndividuales.FirstOrDefault(r => r.Exitoso);
            if (primerExitoso != null)
            {
                response.NumeroPedido = primerExitoso.NumeroPedido;
                response.NumeroAlbaran = primerExitoso.NumeroAlbaran;
                response.NumeroFactura = primerExitoso.NumeroFactura;
                response.LineasCopiadas = primerExitoso.LineasCopiadas;
            }

            response.Exitoso = exitosos > 0;
            response.Mensaje = errores == 0
                ? $"{exitosos} rectificativa(s) creada(s) correctamente"
                : $"{exitosos} rectificativa(s) creada(s), {errores} error(es)";

            return response;
        }

        /// <summary>
        /// Copia líneas de múltiples facturas a un mismo pedido.
        /// </summary>
        private async Task<List<LineaCopiadaDTO>> CopiarLineasMultiples(
            CopiarFacturaRequest request,
            List<LinPedidoVta> todasLasLineas,
            CabPedidoVta pedidoDestino,
            string usuario,
            List<string> facturasOrigen)
        {
            var lineasCopiadas = new List<LineaCopiadaDTO>();
            int siguienteOrden = await _db.LinPedidoVtas
                .Where(l => l.Empresa == pedidoDestino.Empresa && l.Número == pedidoDestino.Número)
                .Select(l => l.Nº_Orden)
                .DefaultIfEmpty(0)
                .MaxAsync() + 1;

            foreach (var lineaOrigen in todasLasLineas)
            {
                short cantidadNueva = (short)(request.InvertirCantidades
                    ? -lineaOrigen.Cantidad
                    : lineaOrigen.Cantidad);

                var lineaNueva = new LinPedidoVta
                {
                    Empresa = pedidoDestino.Empresa,
                    Número = pedidoDestino.Número,
                    Nº_Orden = siguienteOrden++,
                    Estado = Constantes.EstadosLineaVenta.EN_CURSO,
                    TipoLinea = lineaOrigen.TipoLinea,
                    Producto = lineaOrigen.Producto,
                    Texto = lineaOrigen.Texto,
                    Cantidad = cantidadNueva,
                    Fecha_Entrega = DateTime.Today,
                    Almacén = lineaOrigen.Almacén,
                    IVA = lineaOrigen.IVA,
                    Grupo = lineaOrigen.Grupo,
                    SubGrupo = lineaOrigen.SubGrupo,
                    Familia = lineaOrigen.Familia,
                    Nº_Cliente = pedidoDestino.Nº_Cliente,
                    Contacto = pedidoDestino.Contacto,
                    Delegación = lineaOrigen.Delegación,
                    CentroCoste = lineaOrigen.CentroCoste,
                    Departamento = lineaOrigen.Departamento,
                    Forma_Venta = lineaOrigen.Forma_Venta,
                    TipoExclusiva = lineaOrigen.TipoExclusiva,
                    Picking = 0,
                    VtoBueno = true,
                    Usuario = usuario,
                    BlancoParaBorrar = "NestoAPI",
                    LineaParcial = lineaOrigen.LineaParcial,
                    Precio = lineaOrigen.Precio,
                    PrecioTarifa = lineaOrigen.PrecioTarifa,
                    Coste = lineaOrigen.Coste,
                    Descuento = lineaOrigen.Descuento,
                    DescuentoProducto = lineaOrigen.DescuentoProducto,
                    DescuentoCliente = lineaOrigen.DescuentoCliente,
                    DescuentoPP = lineaOrigen.DescuentoPP,
                    Aplicar_Dto = lineaOrigen.Aplicar_Dto,
                    NºOferta = lineaOrigen.NºOferta,
                    GeneraBonificación = lineaOrigen.GeneraBonificación,
                    Reponer = lineaOrigen.Reponer,
                    EstadoProducto = lineaOrigen.EstadoProducto,
                    NumSerie = lineaOrigen.NumSerie
                };

                // Calcular importes
                var gestorPedidos = new GestorPedidosVenta(_servicioPedidos);
                gestorPedidos.CalcularImportesLinea(lineaNueva, pedidoDestino.IVA);

                _db.LinPedidoVtas.Add(lineaNueva);

                lineasCopiadas.Add(new LineaCopiadaDTO
                {
                    NumeroLineaNueva = lineaNueva.Nº_Orden,
                    Producto = lineaNueva.Producto?.Trim(),
                    Descripcion = lineaNueva.Texto?.Trim(),
                    FacturaOrigen = lineaOrigen.Nº_Factura?.Trim(),
                    LineaOrigen = lineaOrigen.Nº_Orden,
                    CantidadOriginal = lineaOrigen.Cantidad ?? 0,
                    CantidadCopiada = cantidadNueva,
                    PrecioUnitario = lineaNueva.Precio ?? 0,
                    BaseImponible = lineaNueva.Base_Imponible
                });
            }

            await _db.SaveChangesAsync();
            return lineasCopiadas;
        }

        /// <summary>
        /// NestoAPI#400: estas validaciones son de NEGOCIO —le falta un dato a la peticion—, no
        /// fallos del servidor. Con ArgumentException salian como 500 y ademas ensuciaban ELMAH
        /// como si algo se hubiera roto; el usuario, al ver un error de sistema, lo reintentaba en
        /// vez de corregir el dato (caso real: Santiago, 20/08/26, dos intentos en un minuto).
        /// Con NestoBusinessException salen como 400 con su mensaje y quedan fuera del log (#361).
        /// </summary>
        private void ValidarRequest(CopiarFacturaRequest request)
        {
            if (string.IsNullOrWhiteSpace(request.Empresa))
                throw new NestoBusinessException("La empresa es requerida",
                    new ErrorContext { ErrorCode = "COPIA_FACTURA_SIN_EMPRESA" });

            if (string.IsNullOrWhiteSpace(request.Cliente))
                throw new NestoBusinessException("El cliente es requerido",
                    new ErrorContext { ErrorCode = "COPIA_FACTURA_SIN_CLIENTE", Empresa = request.Empresa?.Trim() });

            // Debe tener NumeroFactura O NumerosFactura con al menos un elemento
            bool tieneFacturaSimple = !string.IsNullOrWhiteSpace(request.NumeroFactura);
            bool tieneFacturasMultiples = request.NumerosFactura != null && request.NumerosFactura.Any();

            if (!tieneFacturaSimple && !tieneFacturasMultiples)
                throw new NestoBusinessException("El número de factura es requerido",
                    new ErrorContext { ErrorCode = "COPIA_FACTURA_SIN_FACTURA", Empresa = request.Empresa?.Trim(), Cliente = request.Cliente?.Trim() });

            // Si hay NumerosFactura con un solo elemento, usar NumeroFactura para simplificar
            if (tieneFacturasMultiples && request.NumerosFactura.Count == 1)
            {
                request.NumeroFactura = request.NumerosFactura[0];
            }

            // NestoAPI#899: los albaranes y los Nº Orden son de UNA factura
            string motivoSeleccion = ReglaSeleccionCopiaFactura.MotivoVariasFacturas(request);
            if (motivoSeleccion != null)
                throw new NestoBusinessException(motivoSeleccion,
                    new ErrorContext { ErrorCode = "COPIA_FACTURA_SELECCION_VARIAS_FACTURAS", Empresa = request.Empresa?.Trim(), Cliente = request.Cliente?.Trim() });

            if (request.EsCambioCliente && string.IsNullOrWhiteSpace(request.ContactoDestino))
                throw new NestoBusinessException("El contacto destino es requerido cuando se cambia de cliente",
                    new ErrorContext { ErrorCode = "COPIA_FACTURA_SIN_CONTACTO_DESTINO", Empresa = request.Empresa?.Trim(), Cliente = request.Cliente?.Trim(), Factura = request.NumeroFactura?.Trim() });
        }

        /// <summary>
        /// Obtiene las líneas de una factura. Si no encuentra la factura, intenta buscar por número de pedido.
        /// Si el pedido tiene más de una factura, devuelve error.
        /// </summary>
        /// <returns>Tupla con las líneas y el número de factura encontrado (puede ser diferente si se buscó por pedido)</returns>
        private async Task<(List<LinPedidoVta> Lineas, string NumeroFactura, string Error)> ObtenerLineasFacturaOPedido(string empresa, string numeroFacturaOPedido)
        {
            // Primero intentar buscar como factura
            var lineasFactura = await _db.LinPedidoVtas
                .Where(l => l.Empresa == empresa
                    && l.Nº_Factura.Trim() == numeroFacturaOPedido.Trim()
                    && l.Estado == Constantes.EstadosLineaVenta.FACTURA)
                .OrderBy(l => l.Nº_Orden)
                .ToListAsync();

            if (lineasFactura.Any())
            {
                var errorValidacion = ValidarLineasParaCopia(lineasFactura);
                if (!string.IsNullOrEmpty(errorValidacion))
                {
                    return (new List<LinPedidoVta>(), null, errorValidacion);
                }
                return (lineasFactura, numeroFacturaOPedido.Trim(), null);
            }

            // Si no encuentra como factura, intentar como número de pedido
            if (int.TryParse(numeroFacturaOPedido.Trim(), out int numeroPedido))
            {
                // Buscar líneas facturadas de ese pedido
                var lineasPedido = await _db.LinPedidoVtas
                    .Where(l => l.Empresa == empresa
                        && l.Número == numeroPedido
                        && l.Estado == Constantes.EstadosLineaVenta.FACTURA)
                    .ToListAsync();

                if (!lineasPedido.Any())
                {
                    return (new List<LinPedidoVta>(), null,
                        $"No se encontró la factura '{numeroFacturaOPedido}' ni el pedido {numeroPedido} con líneas facturadas");
                }

                // Verificar cuántas facturas distintas tiene el pedido
                var facturasDistintas = lineasPedido
                    .Select(l => l.Nº_Factura?.Trim())
                    .Where(f => !string.IsNullOrEmpty(f))
                    .Distinct()
                    .ToList();

                if (facturasDistintas.Count > 1)
                {
                    return (new List<LinPedidoVta>(), null,
                        $"El pedido {numeroPedido} tiene {facturasDistintas.Count} facturas: {string.Join(", ", facturasDistintas)}. " +
                        "Debe especificar el número de factura.");
                }

                // El pedido tiene una sola factura
                string facturaEncontrada = facturasDistintas.FirstOrDefault();
                var lineasOrdenadas = lineasPedido.OrderBy(l => l.Nº_Orden).ToList();
                var errorValidacion = ValidarLineasParaCopia(lineasOrdenadas);
                if (!string.IsNullOrEmpty(errorValidacion))
                {
                    return (new List<LinPedidoVta>(), null, errorValidacion);
                }
                return (lineasOrdenadas, facturaEncontrada, null);
            }

            // No es ni factura ni número de pedido válido
            return (new List<LinPedidoVta>(), null,
                $"No se encontró la factura '{numeroFacturaOPedido}'");
        }

        private string ValidarLineasParaCopia(List<LinPedidoVta> lineas)
        {
            var lineasYaFacturadas = lineas.Where(l => l.YaFacturado).ToList();
            if (lineasYaFacturadas.Any())
            {
                var productos = string.Join(", ", lineasYaFacturadas.Select(l => l.Producto?.Trim()));
                return $"No se puede copiar la factura porque contiene líneas ya facturadas previamente (YaFacturado=true): {productos}";
            }

            var lineasConRecoger = lineas.Where(l => l.Recoger != 0).ToList();
            if (lineasConRecoger.Any())
            {
                var productos = string.Join(", ", lineasConRecoger.Select(l => l.Producto?.Trim()));
                return $"No se puede copiar la factura porque contiene líneas con cantidad pendiente de recoger: {productos}";
            }

            return null;
        }

        private async Task<CabPedidoVta> CrearPedidoNuevo(
            CopiarFacturaRequest request,
            LinPedidoVta lineaReferencia,
            string usuario,
            OpcionesRehacerPedido rehacer = null)
        {
            // Determinar cliente destino
            string clienteDestino = request.EsCambioCliente ? request.ClienteDestino : request.Cliente;
            string contactoDestino = request.EsCambioCliente ? request.ContactoDestino : lineaReferencia.Contacto;

            // Obtener datos del cliente destino (con condiciones de pago)
            var clienteDb = await _db.Clientes
                .Include(c => c.CondPagoClientes)
                .FirstOrDefaultAsync(c => c.Empresa == request.Empresa
                    && c.Nº_Cliente == clienteDestino
                    && c.Contacto == contactoDestino);

            if (clienteDb == null)
            {
                throw new Exception($"No se encontró el cliente {clienteDestino}/{contactoDestino}");
            }

            // Obtener condiciones de pago del cliente (la de importe mínimo más bajo)
            var condPagoCliente = clienteDb.CondPagoClientes
                .OrderBy(c => c.ImporteMínimo)
                .FirstOrDefault();

            string formaPagoCliente = condPagoCliente?.FormaPago?.Trim() ?? "EFC";
            string plazosPagoCliente = condPagoCliente?.PlazosPago?.Trim() ?? "PRE";

            // Obtener pedido original para copiar datos de cabecera
            var pedidoOriginal = await _db.CabPedidoVtas
                .FirstOrDefaultAsync(p => p.Empresa == request.Empresa && p.Número == lineaReferencia.Número);

            // 11/11/26 (RV2600154/155): si se invierte una rectificativa, la factura nueva va en la serie de la factura que rectificaba.
            string serieFacturaRectificada = request.InvertirCantidades
                && Models.Facturas.RegistroSeriesVerifactu.EsSerieRectificativa(pedidoOriginal?.Serie)
                ? await SerieFacturaRectificada(request.Empresa, lineaReferencia.Nº_Factura)
                : null;

            // Obtener siguiente número de pedido (Issue #275: reserva atómica, mismo punto único
            // que PostPedidoVenta, para que dos peticiones concurrentes no cojan el mismo número)
            int numeroPedido = _db.TomarSiguienteNumeroPedido();

            // Calcular primer vencimiento. NestoAPI#699: el pedido rehecho lleva los plazos del pedido
            // original, así que el vencimiento se calcula con esos y no con los de la ficha.
            string plazosParaVencimiento = rehacer != null && !string.IsNullOrWhiteSpace(pedidoOriginal?.PlazosPago)
                ? pedidoOriginal.PlazosPago
                : plazosPagoCliente;
            var plazoPago = await _db.PlazosPago
                .FirstOrDefaultAsync(p => p.Empresa == request.Empresa && p.Número == plazosParaVencimiento);

            DateTime primerVencimiento = DateTime.Today;
            if (plazoPago != null)
            {
                primerVencimiento = DateTime.Today.AddDays(plazoPago.DíasPrimerPlazo).AddMonths(plazoPago.MesesPrimerPlazo);
            }

            // Rectificativas siempre con plazos CONTADO (requisito legal)
            bool esRectificativa = request.InvertirCantidades;
            string plazosPagoFinal = esRectificativa
                ? Constantes.PlazosPago.CONTADO
                : (request.MantenerCondicionesOriginales && !request.EsCambioCliente
                    ? pedidoOriginal?.PlazosPago ?? plazosPagoCliente
                    : plazosPagoCliente);

            // Si es rectificativa con CONTADO, el vencimiento es hoy
            DateTime vencimientoFinal = esRectificativa ? DateTime.Today : primerVencimiento;

            // Crear cabecera del pedido
            var pedidoNuevo = new CabPedidoVta
            {
                Empresa = request.Empresa,
                Número = numeroPedido,
                Nº_Cliente = clienteDestino,
                Contacto = contactoDestino,
                Fecha = DateTime.Today,
                Forma_Pago = request.MantenerCondicionesOriginales && !request.EsCambioCliente
                    ? pedidoOriginal?.Forma_Pago ?? formaPagoCliente
                    : formaPagoCliente,
                PlazosPago = plazosPagoFinal,
                Primer_Vencimiento = vencimientoFinal,
                IVA = clienteDb.IVA,
                Vendedor = request.UsarVendedorFacturaOriginal && pedidoOriginal != null
                    ? pedidoOriginal.Vendedor
                    : clienteDb.Vendedor,
                // Pasar el curso a cupón (02/12/26): sale al momento aunque la ficha sea de fin de mes (la ficha no se toca)
                Periodo_Facturacion = request.ForzarPeriodoNormal ? Constantes.Pedidos.PERIODO_FACTURACION_NORMAL : clienteDb.PeriodoFacturación,
                Ruta = clienteDb.Ruta,
                Serie = SerieParaPedidoNuevo(request, pedidoOriginal, serieFacturaRectificada),
                CCC = clienteDb.CCC,
                Origen = request.Empresa,
                ContactoCobro = clienteDb.ContactoCobro,
                NoComisiona = pedidoOriginal?.NoComisiona ?? 0,
                MantenerJunto = true, // Para que se facture todo junto
                ServirJunto = true,
                ModoServicio = Constantes.Pedidos.ModosServicio.TODO_JUNTO, // NestoAPI#482: explícito, no el por defecto
                SuPedido = pedidoOriginal?.SuPedido,
                Usuario = usuario
            };

            // NestoAPI#699: el pedido rehecho es el mismo envío otra vez: misma ruta, periodo de
            // facturación, CCC (va con la forma de pago) y comentario para el almacén que el original.
            // OJO: PedidoOrigen NO se rellena; en Nesto significa «nota de entrega del pedido X».
            if (rehacer != null && pedidoOriginal != null)
            {
                pedidoNuevo.Ruta = pedidoOriginal.Ruta ?? pedidoNuevo.Ruta;
                pedidoNuevo.Periodo_Facturacion = pedidoOriginal.Periodo_Facturacion ?? pedidoNuevo.Periodo_Facturacion;
                pedidoNuevo.CCC = pedidoOriginal.CCC;
                pedidoNuevo.ComentarioPicking = pedidoOriginal.ComentarioPicking;
            }

            // NestoAPI#538: aquí NO se guarda. La cabecera entra en el mismo SaveChanges que las
            // líneas (CopiarLineas / CopiarLineasMultiples), que EF hace en una sola transacción:
            // si falla la copia de líneas no queda en la BD una cabecera sin ninguna línea.
            _db.CabPedidoVtas.Add(pedidoNuevo);

            // NestoAPI#699: y los vendedores por grupo de producto (#249) del pedido original, para que
            // el pedido rehecho comisione igual. Mismo SaveChanges que la cabecera.
            if (rehacer != null && pedidoOriginal != null && request.UsarVendedorFacturaOriginal)
            {
                var vendedoresGrupo = await _db.VendedoresPedidosGruposProductos
                    .Where(v => v.Empresa == request.Empresa && v.Pedido == pedidoOriginal.Número)
                    .ToListAsync();
                foreach (var vendedorGrupo in vendedoresGrupo.Where(v => !string.IsNullOrWhiteSpace(v.Vendedor)))
                {
                    _db.VendedoresPedidosGruposProductos.Add(new VendedorPedidoGrupoProducto
                    {
                        Empresa = pedidoNuevo.Empresa,
                        Pedido = pedidoNuevo.Número,
                        GrupoProducto = vendedorGrupo.GrupoProducto,
                        Vendedor = vendedorGrupo.Vendedor,
                        Usuario = usuario
                    });
                }
            }

            return pedidoNuevo;
        }

        private async Task<List<LineaCopiadaDTO>> CopiarLineas(
            CopiarFacturaRequest request,
            List<LinPedidoVta> lineasOrigen,
            CabPedidoVta pedidoDestino,
            string usuario,
            OpcionesRehacerPedido rehacer = null,
            IDictionary<LinPedidoVta, short> cantidades = null)
        {
            var lineasCopiadas = new List<LineaCopiadaDTO>();
            // NestoAPI#899: copiar una parte es una copia FIEL de lo elegido (ni precios ni descuentos del destino)
            bool fiel = request.MantenerCondicionesOriginales || !request.EsCambioCliente || request.HaySeleccion;

            // Obtener siguiente número de orden
            int siguienteOrden = await _db.LinPedidoVtas
                .Where(l => l.Empresa == pedidoDestino.Empresa && l.Número == pedidoDestino.Número)
                .Select(l => l.Nº_Orden)
                .DefaultIfEmpty(0)
                .MaxAsync() + 1;

            // Obtener datos para recálculo si es necesario
            DescuentosCliente descuentoClienteDestino = null;
            PlazoPago plazoPagoDestino = null;
            if (!fiel)
            {
                descuentoClienteDestino = _servicioPedidos.LeerDescuentoCliente(
                    request.Empresa,
                    request.ClienteDestino,
                    request.ContactoDestino);

                plazoPagoDestino = await _db.PlazosPago
                    .FirstOrDefaultAsync(p => p.Empresa == request.Empresa && p.Número == pedidoDestino.PlazosPago);
            }

            foreach (var lineaOrigen in lineasOrigen)
            {
                // Calcular cantidad (NestoAPI#899/#863: la elegida si es una parte de la línea; la línea origen NO se toca)
                short cantidadOrigen = cantidades != null && cantidades.TryGetValue(lineaOrigen, out short elegida) ? elegida : (lineaOrigen.Cantidad ?? 0);
                short cantidadNueva = (short)(request.InvertirCantidades
                    ? -cantidadOrigen
                    : cantidadOrigen);

                // Crear nueva línea
                var lineaNueva = new LinPedidoVta
                {
                    Empresa = pedidoDestino.Empresa,
                    Número = pedidoDestino.Número,
                    Nº_Orden = siguienteOrden++,
                    Estado = Constantes.EstadosLineaVenta.EN_CURSO,
                    TipoLinea = lineaOrigen.TipoLinea,
                    Producto = lineaOrigen.Producto,
                    Texto = lineaOrigen.Texto,
                    Cantidad = cantidadNueva,
                    Fecha_Entrega = DateTime.Today,
                    Almacén = lineaOrigen.Almacén,
                    IVA = lineaOrigen.IVA,
                    Grupo = lineaOrigen.Grupo,
                    SubGrupo = lineaOrigen.SubGrupo,
                    Familia = lineaOrigen.Familia,
                    Nº_Cliente = pedidoDestino.Nº_Cliente,
                    Contacto = pedidoDestino.Contacto,
                    Delegación = lineaOrigen.Delegación,
                    CentroCoste = lineaOrigen.CentroCoste,
                    Departamento = lineaOrigen.Departamento,
                    Forma_Venta = lineaOrigen.Forma_Venta,
                    TipoExclusiva = lineaOrigen.TipoExclusiva,
                    Picking = 0,
                    VtoBueno = true,
                    Usuario = usuario,
                    BlancoParaBorrar = "NestoAPI",
                    LineaParcial = lineaOrigen.LineaParcial,
                    NºOferta = lineaOrigen.NºOferta,
                    GeneraBonificación = lineaOrigen.GeneraBonificación,
                    Reponer = lineaOrigen.Reponer,
                    EstadoProducto = lineaOrigen.EstadoProducto,
                    NumSerie = lineaOrigen.NumSerie
                };

                // Copiar o recalcular condiciones
                if (fiel)
                {
                    // Mantener condiciones originales
                    lineaNueva.Precio = lineaOrigen.Precio;
                    lineaNueva.PrecioTarifa = lineaOrigen.PrecioTarifa;
                    lineaNueva.Coste = lineaOrigen.Coste;
                    lineaNueva.Descuento = lineaOrigen.Descuento;
                    lineaNueva.DescuentoProducto = lineaOrigen.DescuentoProducto;
                    lineaNueva.DescuentoCliente = lineaOrigen.DescuentoCliente;
                    lineaNueva.DescuentoPP = lineaOrigen.DescuentoPP;
                    lineaNueva.Aplicar_Dto = lineaOrigen.Aplicar_Dto;
                }
                else
                {
                    // Recalcular para cliente destino
                    lineaNueva.Precio = lineaOrigen.Precio; // Precio base igual
                    lineaNueva.PrecioTarifa = lineaOrigen.PrecioTarifa;
                    lineaNueva.Coste = lineaOrigen.Coste;
                    lineaNueva.Descuento = lineaOrigen.Descuento; // Descuento de línea se mantiene
                    lineaNueva.DescuentoProducto = lineaOrigen.DescuentoProducto;
                    lineaNueva.DescuentoCliente = descuentoClienteDestino?.Descuento ?? 0;
                    lineaNueva.DescuentoPP = plazoPagoDestino?.DtoProntoPago ?? 0;
                    lineaNueva.Aplicar_Dto = lineaOrigen.Aplicar_Dto;
                }

                // NestoAPI#699: los portes del reenvío «nos los comemos». La línea va con un 100 % de
                // descuento (como se hace a mano) en vez de no copiarla: sin línea de portes, el picking
                // (PedidoPicking.hayQueSumarPortes) y el PUT del pedido los volverían a añadir, porque
                // la factura original no llegaba al mínimo. Precio y Bruto no cambian (CK_LinPedidoVta_5).
                if (rehacer != null && !rehacer.IncluirPortes && EsLineaGastosEnvio(lineaOrigen))
                {
                    lineaNueva.Descuento = 1M;
                }

                // Calcular importes
                var gestorPedidos = new GestorPedidosVenta(_servicioPedidos);
                gestorPedidos.CalcularImportesLinea(lineaNueva, pedidoDestino.IVA);

                _db.LinPedidoVtas.Add(lineaNueva);

                // Registrar línea copiada para trazabilidad (preparación para #38)
                lineasCopiadas.Add(new LineaCopiadaDTO
                {
                    NumeroLineaNueva = lineaNueva.Nº_Orden,
                    Producto = lineaNueva.Producto?.Trim(),
                    Descripcion = lineaNueva.Texto?.Trim(),
                    FacturaOrigen = request.NumeroFactura,
                    LineaOrigen = lineaOrigen.Nº_Orden,
                    CantidadOriginal = lineaOrigen.Cantidad ?? 0,
                    CantidadCopiada = cantidadNueva,
                    PrecioUnitario = lineaNueva.Precio ?? 0,
                    BaseImponible = lineaNueva.Base_Imponible
                });
            }

            await _db.SaveChangesAsync();
            return lineasCopiadas;
        }

        private async Task CrearAlbaranYFactura(
            CopiarFacturaRequest request,
            CopiarFacturaResponse response,
            int numeroPedido,
            string usuario,
            List<LineaCopiadaDTO> lineasCopiadas,
            bool deshaceAbono = false,
            bool rectificaRectificativa = false)
        {
            bool esMismoCliente = !request.EsCambioCliente;
            bool esRectificativa = request.InvertirCantidades;

            // Lógica especial: mismo cliente
            // - Rectificativa (negativo): albaranear y facturar
            // - Cargo (positivo): NO albaranear ni facturar (dejar para modificaciones del usuario)
            if (esMismoCliente && !esRectificativa)
            {
                response.Mensaje = "Líneas copiadas sin albaranear (mismo cliente, cantidades positivas). " +
                    "Puede modificarlas antes de albaranear.";
                return;
            }

            // Validar que no hay líneas pendientes en el pedido (evitar facturar líneas no deseadas)
            // Extraer IDs a lista de primitivos para que EF pueda traducirlo a SQL
            var idsLineasCopiadas = lineasCopiadas.Select(lc => lc.NumeroLineaNueva).ToList();
            var lineasPendientes = await _db.LinPedidoVtas
                .Where(l => l.Empresa == request.Empresa
                    && l.Número == numeroPedido
                    && l.Estado == Constantes.EstadosLineaVenta.PENDIENTE
                    && !idsLineasCopiadas.Contains(l.Nº_Orden))
                .AnyAsync();

            if (lineasPendientes && request.AnadirAPedidoOriginal)
            {
                response.Mensaje = "ADVERTENCIA: El pedido tiene otras líneas pendientes. " +
                    "Las líneas copiadas se han dejado sin albaranear para evitar facturar líneas no deseadas.";
                return;
            }

            // Crear albarán
            int numeroAlbaran = await _servicioAlbaranes.CrearAlbaran(request.Empresa, numeroPedido, usuario);
            response.NumeroAlbaran = numeroAlbaran;

            // Crear factura
            var resultadoFactura = await _servicioFacturas.CrearFactura(request.Empresa, numeroPedido, usuario);
            response.NumeroFactura = resultadoFactura.NumeroFactura;

            // Issue #38: Guardar vinculaciones en LinFacturaVtaRectificacion
            if (esRectificativa && !deshaceAbono && !string.IsNullOrEmpty(response.NumeroFactura))
            {
                await GuardarVinculacionesRectificativa(
                    request.Empresa,
                    response.NumeroFactura,
                    lineasCopiadas,
                    rectificaRectificativa);
                // Issue #36: el envío a Verifactu NO va aquí sino en RematarRectificativa, DESPUÉS
                // de CopiarDatosFiscalesDesdeFacturaOriginal: hay que declarar los datos fiscales
                // históricos de la factura original, no los de la ficha actual.
            }
        }

        /// <summary>
        /// Issues #36/#87: cierre común de una rectificativa tras la copia. Si se llegó a facturar,
        /// se envía a Verifactu (con las vinculaciones ya guardadas y los datos fiscales
        /// definitivos). Si NO se facturó (el usuario facturará a mano, o una rama de advertencia
        /// dejó el pedido sin facturar), la metadata de rectificación se guarda en
        /// RectificativaPendiente para que ServicioFacturas.CrearFactura la vincule al facturar.
        /// </summary>
        /// <summary>
        /// 11/11/26 (RV2600154/155): se invierte una rectificativa y el pedido nuevo ha quedado en una serie normal que tiene
        /// rectificativa propia (NV, CV…): es la factura rehecha, en positivo. No es una rectificativa: ni vinculaciones, ni datos
        /// fiscales de la original, ni envío como R; se declara como una factura normal (el job o la propia facturación).
        /// </summary>
        internal static bool EsDeshacerAbono(CopiarFacturaRequest request, string serieOrigen, string serieDestino)
        {
            return request != null && request.InvertirCantidades
                && Models.Facturas.RegistroSeriesVerifactu.EsSerieRectificativa(serieOrigen)
                && !Models.Facturas.RegistroSeriesVerifactu.EsSerieRectificativa(serieDestino)
                && !string.IsNullOrEmpty(Models.Facturas.RegistroSeriesVerifactu.ObtenerSerieRectificativa(serieDestino));
        }

        /// <summary>
        /// 16/11/26 (RV2600152/153): al invertir cantidades, (1) el abono va al cliente de la factura y (2) lo vendido no se abona
        /// dos veces (rectificativas ya emitidas en LinFacturaVtaRectificacion + copias sin facturar en RectificativaPendiente).
        /// Deshacer un abono (invertir una RV): sus líneas negativas no se deshacen dos veces (NestoAPI#892, las vinculaciones de las
        /// positivas que lo deshicieron dentro de un pedido RV). null = se puede.
        /// </summary>
        private async Task<string> MotivoNoSePuedeAbonar(CopiarFacturaRequest request, List<LinPedidoVta> lineasOrigen,
            IDictionary<LinPedidoVta, short> cantidades = null)
        {
            if (request == null || !request.InvertirCantidades || lineasOrigen == null || !lineasOrigen.Any())
            {
                return null;
            }

            string clienteDestino = request.AnadirAPedidoOriginal
                ? lineasOrigen.First().Nº_Cliente
                : (request.EsCambioCliente ? request.ClienteDestino : request.Cliente);
            string motivoCliente = ReglasAbonoCopiaFactura.MotivoClienteDistinto(
                lineasOrigen.Select(l => (l.Nº_Factura?.Trim(), l.Nº_Cliente?.Trim())).Distinct(), clienteDestino);
            if (motivoCliente != null)
            {
                return motivoCliente;
            }

            // Las positivas (lo vendido) y, NestoAPI#892, las negativas (lo abonado: deshacer una rectificativa ya corregida)
            List<ReglasAbonoCopiaFactura.LineaVendida> lineas = lineasOrigen
                .Where(l => (l.Cantidad ?? 0) != 0 && !string.IsNullOrWhiteSpace(l.Nº_Factura))
                .Select(l => new ReglasAbonoCopiaFactura.LineaVendida
                {
                    Factura = l.Nº_Factura.Trim(),
                    Linea = l.Nº_Orden,
                    Producto = l.Producto,
                    Cantidad = l.Cantidad ?? 0,
                    // NestoAPI#899/#863: con una parte de la línea, solo esas unidades
                    CantidadQueSeAbona = cantidades != null && cantidades.TryGetValue(l, out short parcial) && parcial != (l.Cantidad ?? 0)
                        ? Math.Abs((decimal)parcial)
                        : (decimal?)null
                })
                .ToList();
            if (!lineas.Any())
            {
                return null;
            }

            string empresa = request.Empresa?.Trim();
            List<string> facturas = lineas.Select(v => v.Factura).Distinct().ToList();
            List<ReglasAbonoCopiaFactura.AbonoAnterior> anteriores = await LeerAbonosAnteriores(empresa, facturas);

            // NestoAPI#907: lo deshecho con pedido nuevo en serie normal (no deja vinculaciones) también cuenta
            List<string> rectificativas = lineas.Where(l => l.Cantidad < 0).Select(l => l.Factura).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (rectificativas.Any())
            {
                anteriores.AddRange(await CorreccionesPorPedidoNuevo(empresa, rectificativas));
            }

            return ReglasAbonoCopiaFactura.MotivoYaAbonado(lineas.Where(l => l.Cantidad > 0).ToList(), anteriores)
                ?? ReglasAbonoCopiaFactura.MotivoYaCorregida(lineas, anteriores);
        }

        /// <summary>
        /// Lo ya abonado de esas facturas: rectificativas emitidas (LinFacturaVtaRectificacion) y copias sin facturar
        /// (RectificativaPendiente). NestoAPI#899: lo usan también las líneas para abonar (GET).
        /// </summary>
        private async Task<List<ReglasAbonoCopiaFactura.AbonoAnterior>> LeerAbonosAnteriores(string empresa, List<string> facturas)
        {
            var anteriores = (await _db.LinFacturaVtaRectificaciones
                    .Where(r => r.Empresa == empresa && facturas.Contains(r.FacturaOriginalNumero.Trim()))
                    .Select(r => new { r.FacturaOriginalNumero, r.FacturaOriginalLinea, r.CantidadRectificada, r.NumeroFactura })
                    .ToListAsync())
                .Select(r => new ReglasAbonoCopiaFactura.AbonoAnterior
                {
                    FacturaOriginal = r.FacturaOriginalNumero,
                    LineaOriginal = r.FacturaOriginalLinea,
                    Cantidad = r.CantidadRectificada,
                    Documento = r.NumeroFactura?.Trim()
                })
                .ToList();
            List<RectificativaPendienteDTO> pendientes = await _almacenRectificativasPendientes.LeerPorFacturasOriginales(empresa, facturas)
                ?? new List<RectificativaPendienteDTO>();
            anteriores.AddRange(pendientes.Select(p => new ReglasAbonoCopiaFactura.AbonoAnterior
            {
                FacturaOriginal = p.FacturaOriginalNumero,
                LineaOriginal = p.FacturaOriginalLinea,
                Cantidad = p.CantidadRectificada,
                Documento = $"el pedido {p.NumeroPedido} (sin facturar)",
                SinFacturar = true
            }));
            return anteriores;
        }

        /// <summary>
        /// NestoAPI#899/#863: las líneas de una factura (o del pedido de una sola factura) para elegir qué se copia o abona, con lo ya
        /// abonado de cada una (rectificativas emitidas y copias sin facturar; en una rectificativa, lo ya deshecho). Solo lectura.
        /// </summary>
        public async Task<LineasFacturaParaCopiarDTO> LineasParaCopiar(string empresa, string facturaOPedido)
        {
            if (string.IsNullOrWhiteSpace(empresa) || string.IsNullOrWhiteSpace(facturaOPedido))
            {
                throw new NestoBusinessException("Indique la empresa y la factura.",
                    new ErrorContext { ErrorCode = "COPIA_FACTURA_SIN_FACTURA", Empresa = empresa?.Trim() });
            }
            string empresaLimpia = empresa.Trim();
            var (lineas, factura, error) = await ObtenerLineasFacturaOPedido(empresaLimpia, facturaOPedido);
            if (!string.IsNullOrEmpty(error) || !lineas.Any())
            {
                return null;
            }
            string numeroFactura = factura ?? facturaOPedido.Trim();
            List<string> facturas = lineas.Select(l => l.Nº_Factura?.Trim()).Where(f => !string.IsNullOrEmpty(f)).Distinct().ToList();
            List<ReglasAbonoCopiaFactura.AbonoAnterior> anteriores = await LeerAbonosAnteriores(empresaLimpia, facturas);
            if (lineas.Any(l => (l.Cantidad ?? 0) < 0))
            {
                anteriores.AddRange(await CorreccionesPorPedidoNuevo(empresaLimpia, facturas));
            }
            return ReglaSeleccionCopiaFactura.LineasParaCopiar(empresaLimpia, numeroFactura, lineas, anteriores, EsLineaGastosEnvio);
        }

        /// <summary>
        /// NestoAPI#907: las correcciones de esas rectificativas hechas con pedido nuevo en serie normal (rastro en Modificaciones).
        /// Si no se puede leer, ELMAH y como antes (sin ellas): no se para un abono por no poder leer el rastro.
        /// </summary>
        private async Task<List<ReglasAbonoCopiaFactura.AbonoAnterior>> CorreccionesPorPedidoNuevo(string empresa, List<string> rectificativas)
        {
            try
            {
                List<RastroAbonoDeshecho> rastros = await _almacenAbonosDeshechos.Leer(empresa, rectificativas);
                return ReglaAbonoDeshecho.Correcciones(rastros);
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"[Copiar factura] No se ha podido leer el rastro de abonos deshechos de {string.Join(", ", rectificativas)}: {ex.Message}", ex),
                    "Sistema (copiar factura)");
                return new List<ReglasAbonoCopiaFactura.AbonoAnterior>();
            }
        }

        /// <summary>
        /// NestoAPI#907: deshacer un abono con pedido nuevo en serie normal deja su rastro (una fila por rectificativa) para que no se
        /// pueda deshacer otra vez. El pedido ya está creado: si el rastro no se puede guardar, ELMAH y sigue.
        /// </summary>
        private async Task AnotarAbonoDeshecho(string empresa, int pedido, List<LineaCopiadaDTO> lineasCopiadas, string usuario)
        {
            foreach (RastroAbonoDeshecho rastro in ReglaAbonoDeshecho.Construir(empresa, pedido, lineasCopiadas, usuario))
            {
                try
                {
                    await _almacenAbonosDeshechos.Anotar(rastro);
                }
                catch (Exception ex)
                {
                    ElmahHelper.Log(new Exception($"[Copiar factura] No se ha podido guardar el rastro del abono {rastro.Rectificativa} deshecho por el pedido {pedido}: {ex.Message}", ex),
                        "Sistema (copiar factura)");
                }
            }
        }

        private async Task<string> SerieDelPedido(string empresa, int pedido)
        {
            try
            {
                return (await _db.CabPedidoVtas.Where(p => p.Empresa == empresa && p.Número == pedido).Select(p => p.Serie).FirstOrDefaultAsync())?.Trim();
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"[Copiar factura] No se ha podido leer la serie del pedido {pedido}: {ex.Message}", ex), "Sistema (copiar factura)");
                return null;
            }
        }

        private async Task RematarRectificativa(CopiarFacturaRequest request, CopiarFacturaResponse response, int numeroPedido, List<LineaCopiadaDTO> lineasCopiadas,
            bool deshaceAbono = false, bool rectificaRectificativa = false)
        {
            if (!request.InvertirCantidades || deshaceAbono)
            {
                return;
            }

            if (!string.IsNullOrEmpty(response.NumeroFactura))
            {
                await _servicioFacturas.EnviarRectificativaAVerifactu(request.Empresa, response.NumeroFactura);
                return;
            }

            // NestoAPI#892: al rectificar una rectificativa, las líneas positivas esperan su vinculación a la RV de origen
            List<RectificativaPendienteDTO> pendientes = lineasCopiadas
                .Where(l => ReglaRectificativaDeRectificativa.SeVincula(l, rectificaRectificativa))
                .Select(l => new RectificativaPendienteDTO
                {
                    NumeroLinea = l.NumeroLineaNueva,
                    FacturaOriginalNumero = l.FacturaOrigen,
                    FacturaOriginalLinea = l.LineaOrigen,
                    CantidadRectificada = Math.Abs(l.CantidadCopiada)
                })
                .ToList();
            if (pendientes.Any())
            {
                await _almacenRectificativasPendientes.GuardarPendientes(request.Empresa, numeroPedido, pendientes);
            }
        }

        /// <summary>
        /// Guarda las vinculaciones entre la factura rectificativa y las facturas originales.
        /// Issue #38 - LinFacturaVtaRectificacion
        /// </summary>
        private async Task GuardarVinculacionesRectificativa(
            string empresa,
            string numeroFacturaRectificativa,
            List<LineaCopiadaDTO> lineasCopiadas,
            bool rectificaRectificativa = false)
        {
            // Verifactu #38: si la factura ya tiene vinculaciones no se duplican. Hoy las copias
            // facturan en serie NV y este caso no se da, pero cuando el flujo pase a serie RV
            // (#39) el fallback LIFO de ServicioFacturas.CrearFactura habrá corrido antes.
            string numeroLimpio = numeroFacturaRectificativa?.Trim();
            bool yaVinculada = await _db.LinFacturaVtaRectificaciones
                .AnyAsync(r => r.Empresa == empresa && r.NumeroFactura.Trim() == numeroLimpio);
            if (yaVinculada)
            {
                return;
            }

            // Obtener las líneas de la factura rectificativa recién creada
            var lineasFacturadas = await _db.LinPedidoVtas
                .Where(l => l.Empresa == empresa
                    && l.Nº_Factura.Trim() == numeroFacturaRectificativa.Trim())
                .ToListAsync();

            // NestoAPI#892: al rectificar una rectificativa (RV2600189) se vinculan las positivas contra las líneas de la RV de origen.
            // Cada línea facturada se usa una sola vez (con dos líneas del mismo producto y cantidad, la segunda iba a la primera).
            var lineasUsadas = new HashSet<int>();
            foreach (var lineaCopiada in lineasCopiadas.Where(l => ReglaRectificativaDeRectificativa.SeVincula(l, rectificaRectificativa)))
            {
                // Buscar la línea facturada correspondiente
                var lineaFacturada = lineasFacturadas
                    .FirstOrDefault(l => !lineasUsadas.Contains(l.Nº_Orden)
                        && l.Producto?.Trim() == lineaCopiada.Producto?.Trim()
                        && l.Cantidad == lineaCopiada.CantidadCopiada);

                if (lineaFacturada != null)
                {
                    _ = lineasUsadas.Add(lineaFacturada.Nº_Orden);
                    _db.LinFacturaVtaRectificaciones.Add(new LinFacturaVtaRectificacion
                    {
                        Empresa = empresa?.Trim(),
                        NumeroFactura = numeroLimpio,
                        NumeroLinea = lineaFacturada.Nº_Orden,
                        FacturaOriginalNumero = lineaCopiada.FacturaOrigen,
                        FacturaOriginalLinea = lineaCopiada.LineaOrigen,
                        CantidadRectificada = Math.Abs(lineaCopiada.CantidadCopiada)
                    });
                }
            }

            await _db.SaveChangesAsync();
        }

        private string GenerarMensajeExito(CopiarFacturaResponse response, CopiarFacturaRequest request)
        {
            var partes = new List<string>();

            partes.Add($"Pedido {response.NumeroPedido}");

            if (response.NumeroAlbaran.HasValue)
            {
                partes.Add($"Albarán {response.NumeroAlbaran}");
            }

            if (!string.IsNullOrEmpty(response.NumeroFactura))
            {
                partes.Add($"Factura {response.NumeroFactura}");
            }

            string accion = request.InvertirCantidades ? "Rectificativa creada" : "Copia creada";
            return $"{accion}: {string.Join(", ", partes)}. {response.LineasCopiadas.Count} líneas procesadas.";
        }

        /// <summary>
        /// Ejecuta la operación de Abono + Cargo en un solo paso:
        /// 1. Crea rectificativa (abono) al cliente ORIGEN de la factura
        /// 2. Crea factura nueva (cargo) al cliente DESTINO seleccionado
        ///
        /// Útil para:
        /// - Corregir errores de dirección: abono a dirección incorrecta + cargo a dirección correcta
        /// - Traspasar facturas entre clientes: abono al cliente erróneo + cargo al correcto
        /// </summary>
        private async Task<CopiarFacturaResponse> EjecutarAbonoYCargo(CopiarFacturaRequest request, string usuario)
        {
            var response = new CopiarFacturaResponse();

            try
            {
                // Validar que hay cliente destino (requerido para esta operación)
                if (string.IsNullOrWhiteSpace(request.ClienteDestino) || string.IsNullOrWhiteSpace(request.ContactoDestino))
                {
                    throw new NestoBusinessException("Para la operación Abono+Cargo debe especificar ClienteDestino y ContactoDestino",
                        new ErrorContext { ErrorCode = "ABONO_CARGO_SIN_DESTINO", Empresa = request.Empresa?.Trim(), Cliente = request.Cliente?.Trim(), Factura = request.NumeroFactura?.Trim() });
                }

                // Obtener datos del cliente origen desde la factura (o buscar por pedido)
                var (lineasOrigen, numeroFacturaReal, error) = await ObtenerLineasFacturaOPedido(request.Empresa, request.NumeroFactura);
                if (!string.IsNullOrEmpty(error))
                {
                    response.Mensaje = error;
                    return response;
                }
                if (!lineasOrigen.Any())
                {
                    response.Mensaje = $"No se encontraron líneas para '{request.NumeroFactura}'";
                    return response;
                }

                // Usar el número de factura real (puede ser diferente si se buscó por pedido)
                string facturaAUsar = numeroFacturaReal ?? request.NumeroFactura;

                var primeraLinea = lineasOrigen.First();
                string clienteOrigen = primeraLinea.Nº_Cliente?.Trim();
                string contactoOrigen = primeraLinea.Contacto?.Trim();

                // ========== PASO 1: Crear ABONO al cliente origen ==========
                var requestAbono = new CopiarFacturaRequest
                {
                    Empresa = request.Empresa,
                    Cliente = clienteOrigen,
                    NumeroFactura = facturaAUsar,
                    InvertirCantidades = true, // Abono = cantidades negativas
                    AnadirAPedidoOriginal = false, // Pedido nuevo
                    MantenerCondicionesOriginales = true, // Mismas condiciones que la factura original
                    CrearAlbaranYFactura = true, // Facturar automáticamente
                    // No cambiar de cliente para el abono
                    ClienteDestino = null,
                    ContactoDestino = null,
                    // NestoAPI#899/#863: lo mismo en el abono y en el cargo
                    Albaranes = request.Albaranes,
                    Lineas = request.Lineas,
                    LineasNoVendibles = request.LineasNoVendibles
                };

                var responseAbono = await CopiarFacturaInterno(requestAbono, usuario);
                if (!responseAbono.Exitoso)
                {
                    response.Mensaje = $"Error al crear abono: {responseAbono.Mensaje}";
                    return response;
                }

                response.Abono = new OperacionFacturaDTO
                {
                    Cliente = clienteOrigen,
                    Contacto = contactoOrigen,
                    NumeroPedido = responseAbono.NumeroPedido,
                    NumeroAlbaran = responseAbono.NumeroAlbaran,
                    NumeroFactura = responseAbono.NumeroFactura,
                    Lineas = responseAbono.LineasCopiadas
                };

                // ========== PASO 2: Crear CARGO al cliente destino ==========
                var requestCargo = new CopiarFacturaRequest
                {
                    Empresa = request.Empresa,
                    Cliente = clienteOrigen, // Cliente de la factura original
                    NumeroFactura = facturaAUsar,
                    InvertirCantidades = false, // Cargo = cantidades positivas
                    AnadirAPedidoOriginal = false, // Pedido nuevo
                    MantenerCondicionesOriginales = request.MantenerCondicionesOriginales,
                    CrearAlbaranYFactura = true, // Facturar automáticamente
                    ClienteDestino = request.ClienteDestino,
                    ContactoDestino = request.ContactoDestino,
                    Albaranes = request.Albaranes,
                    Lineas = request.Lineas
                };

                var responseCargo = await CopiarFacturaInterno(requestCargo, usuario);
                if (!responseCargo.Exitoso)
                {
                    response.Mensaje = $"ATENCIÓN: Abono creado ({response.Abono.NumeroFactura}) pero error al crear cargo: {responseCargo.Mensaje}";
                    response.Exitoso = false;
                    return response;
                }

                response.Cargo = new OperacionFacturaDTO
                {
                    Cliente = request.ClienteDestino,
                    Contacto = request.ContactoDestino,
                    NumeroPedido = responseCargo.NumeroPedido,
                    NumeroAlbaran = responseCargo.NumeroAlbaran,
                    NumeroFactura = responseCargo.NumeroFactura,
                    Lineas = responseCargo.LineasCopiadas
                };

                // Rellenar campos principales del response con datos del cargo (para compatibilidad)
                response.NumeroPedido = responseCargo.NumeroPedido;
                response.NumeroAlbaran = responseCargo.NumeroAlbaran;
                response.NumeroFactura = responseCargo.NumeroFactura;
                response.LineasCopiadas = responseCargo.LineasCopiadas;

                response.Exitoso = true;
                response.Mensaje = $"Abono+Cargo completado. " +
                    $"ABONO: Factura {response.Abono.NumeroFactura} (cliente {clienteOrigen}/{contactoOrigen}). " +
                    $"CARGO: Factura {response.Cargo.NumeroFactura} (cliente {request.ClienteDestino}/{request.ContactoDestino}). " +
                    $"{responseCargo.LineasCopiadas.Count} líneas procesadas.";
            }
            catch (Exception ex)
            {
                response.Exitoso = false;
                // NestoAPI#400: ver el catch de CopiarFactura.
                response.Mensaje = ex is NestoBusinessException ? ex.Message : $"Error en operación Abono+Cargo: {ex.Message}";
                // NestoAPI#182: puede ejecutarse dentro de la transacción de la copia/facturación
                if (Filters.GlobalExceptionFilter.DebeRegistrarseEnElmah(ex))
                {
                    ElmahHelper.Notificar(ex);
                }
            }

            return response;
        }

        /// <summary>
        /// NestoAPI#699: lo que cambia en la copia cuando se rehace el pedido de una factura devuelta.
        /// </summary>
        private sealed class OpcionesRehacerPedido
        {
            public bool IncluirPortes { get; set; }
            public string ComentarioTrazabilidad { get; set; }
        }

        /// <summary>
        /// NestoAPI#699: líneas de gastos de envío: portes (cuentas 624) y comisión contra reembolso
        /// (que también cuelga de una 624). Las dos se cobran por envío.
        /// </summary>
        internal static bool EsLineaGastosEnvio(LinPedidoVta linea)
        {
            return linea != null
                && linea.TipoLinea == Constantes.TiposLineaVenta.CUENTA_CONTABLE
                && linea.Producto != null
                && linea.Producto.Trim().StartsWith("624");
        }

        internal static string ComentarioPedidoRehecho(string factura, int pedidoOriginal)
            => $"[Rehecho de la factura {factura} (pedido {pedidoOriginal}), devuelto por la agencia]";

        /// <summary>
        /// NestoAPI#699: la agencia devuelve el pedido y el cliente lo sigue queriendo.
        /// 1. Abono de la factura al mismo cliente (como un abono normal: rectificativa con las
        ///    cantidades invertidas, con albarán y factura si se pidió).
        /// 2. Pedido nuevo para el mismo cliente y contacto con las mismas condiciones, PENDIENTE de
        ///    servir: sin albarán ni factura, para que salga por el picking normal.
        ///
        /// Es una opción aparte de CrearAbonoYCargo porque es otra operación: aquel factura al momento
        /// el cargo a OTRO cliente; aquí el pedido nuevo no se factura (tiene que volver a prepararse y
        /// a salir), es del mismo cliente y los portes no se cobran otra vez.
        /// </summary>
        private async Task<CopiarFacturaResponse> EjecutarAbonoYRehacerPedido(CopiarFacturaRequest request, string usuario)
        {
            var response = new CopiarFacturaResponse();

            if (request.CrearAbonoYCargo)
            {
                throw new NestoBusinessException("No se puede rehacer el pedido y hacer a la vez abono y cargo a otro cliente. Elija solo una de las dos opciones.",
                    new ErrorContext { ErrorCode = "REHACER_PEDIDO_CON_ABONO_Y_CARGO", Empresa = request.Empresa?.Trim(), Cliente = request.Cliente?.Trim(), Factura = request.NumeroFactura?.Trim() });
            }
            if (request.EsCambioCliente)
            {
                throw new NestoBusinessException("El pedido se rehace para el mismo cliente de la factura. Para pasarlo a otro cliente use «Crear abono y cargo».",
                    new ErrorContext { ErrorCode = "REHACER_PEDIDO_CON_CAMBIO_CLIENTE", Empresa = request.Empresa?.Trim(), Cliente = request.Cliente?.Trim(), Factura = request.NumeroFactura?.Trim() });
            }
            if (request.NumerosFactura != null && request.NumerosFactura.Count > 1)
            {
                throw new NestoBusinessException("Para rehacer el pedido seleccione una sola factura.",
                    new ErrorContext { ErrorCode = "REHACER_PEDIDO_VARIAS_FACTURAS", Empresa = request.Empresa?.Trim(), Cliente = request.Cliente?.Trim() });
            }

            var (lineasOrigen, numeroFacturaReal, error) = await ObtenerLineasFacturaOPedido(request.Empresa, request.NumeroFactura);
            if (!string.IsNullOrEmpty(error))
            {
                response.Mensaje = error;
                return response;
            }
            if (!lineasOrigen.Any())
            {
                response.Mensaje = $"No se encontraron líneas para '{request.NumeroFactura}'";
                return response;
            }

            string facturaAUsar = numeroFacturaReal ?? request.NumeroFactura?.Trim();
            var primeraLinea = lineasOrigen.First();
            int pedidoOriginal = primeraLinea.Número;
            string clienteOrigen = primeraLinea.Nº_Cliente?.Trim();
            string contactoOrigen = primeraLinea.Contacto?.Trim();

            // ========== PASO 1: ABONO ==========
            var requestAbono = new CopiarFacturaRequest
            {
                Empresa = request.Empresa,
                Cliente = clienteOrigen,
                NumeroFactura = facturaAUsar,
                InvertirCantidades = true,
                AnadirAPedidoOriginal = false,
                MantenerCondicionesOriginales = true,
                CrearAlbaranYFactura = request.CrearAlbaranYFactura,
                Comentarios = request.Comentarios,
                UsarVendedorFacturaOriginal = request.UsarVendedorFacturaOriginal,
                // NestoAPI#863: abonar y reenviar solo lo que ha vuelto
                Albaranes = request.Albaranes,
                Lineas = request.Lineas,
                LineasNoVendibles = request.LineasNoVendibles
            };
            var responseAbono = await CopiarFacturaInterno(requestAbono, usuario);
            if (!responseAbono.Exitoso)
            {
                response.Mensaje = $"No se pudo hacer el abono: {responseAbono.Mensaje}";
                return response;
            }
            response.Abono = new OperacionFacturaDTO
            {
                Cliente = clienteOrigen,
                Contacto = contactoOrigen,
                NumeroPedido = responseAbono.NumeroPedido,
                NumeroAlbaran = responseAbono.NumeroAlbaran,
                NumeroFactura = responseAbono.NumeroFactura,
                Lineas = responseAbono.LineasCopiadas
            };

            // ========== PASO 2: PEDIDO REHECHO (pendiente de servir) ==========
            var requestRehecho = new CopiarFacturaRequest
            {
                Empresa = request.Empresa,
                Cliente = clienteOrigen,
                NumeroFactura = facturaAUsar,
                InvertirCantidades = false,
                AnadirAPedidoOriginal = false,
                MantenerCondicionesOriginales = true,
                CrearAlbaranYFactura = false, // sale por el picking normal
                Comentarios = request.Comentarios,
                UsarVendedorFacturaOriginal = request.UsarVendedorFacturaOriginal,
                Albaranes = request.Albaranes,
                Lineas = LineasDelPedidoRehecho(request, lineasOrigen)
            };
            var opciones = new OpcionesRehacerPedido
            {
                IncluirPortes = request.IncluirPortes,
                ComentarioTrazabilidad = ComentarioPedidoRehecho(facturaAUsar, pedidoOriginal)
            };
            CopiarFacturaResponse responseRehecho;
            try
            {
                responseRehecho = await CopiarFacturaInterno(requestRehecho, usuario, opciones);
            }
            catch (Exception ex)
            {
                if (Filters.GlobalExceptionFilter.DebeRegistrarseEnElmah(ex))
                {
                    ElmahHelper.Notificar(ex);
                }
                responseRehecho = new CopiarFacturaResponse { Exitoso = false, Mensaje = ex.Message };
            }
            if (!responseRehecho.Exitoso)
            {
                // El abono ya está hecho: lo que falta se puede hacer con «Copiar factura» sin invertir.
                response.Exitoso = false;
                response.Mensaje = $"ATENCIÓN: el abono está hecho ({DescripcionAbono(response.Abono)}), pero no se pudo rehacer el pedido: {responseRehecho.Mensaje}. " +
                    $"Puede rehacerlo con «Copiar factura» de la factura {facturaAUsar} sin invertir cantidades.";
                return response;
            }

            response.PedidoRehecho = new OperacionFacturaDTO
            {
                Cliente = clienteOrigen,
                Contacto = contactoOrigen,
                NumeroPedido = responseRehecho.NumeroPedido,
                Lineas = responseRehecho.LineasCopiadas
            };
            // El que hay que abrir es el pedido nuevo
            response.NumeroPedido = responseRehecho.NumeroPedido;
            response.LineasCopiadas = responseRehecho.LineasCopiadas;
            response.Exitoso = true;
            response.Mensaje = $"Abono hecho ({DescripcionAbono(response.Abono)}). " +
                $"Pedido {responseRehecho.NumeroPedido} rehecho para el cliente {clienteOrigen}/{contactoOrigen}, pendiente de servir: saldrá por el picking normal. " +
                (request.IncluirPortes ? "Los portes se cobran otra vez." : "Los portes no se cobran otra vez.");
            return response;
        }

        /// <summary>
        /// NestoAPI#863: el pedido rehecho lleva lo mismo que el abono. Con selección y sin <see cref="CopiarFacturaRequest.IncluirPortes"/>,
        /// también los gastos de envío de la factura (a 0 €, como en #699) aunque no se hayan elegido: sin ellos el picking los volvería a
        /// cobrar. Sin selección, lo que venga (null = toda la factura, como siempre).
        /// </summary>
        internal static List<LineaACopiarDTO> LineasDelPedidoRehecho(CopiarFacturaRequest request, IEnumerable<LinPedidoVta> lineasFactura)
        {
            if (request == null || !request.HaySeleccion)
            {
                return request?.Lineas;
            }
            var lineas = (request.Lineas ?? new List<LineaACopiarDTO>()).ToList();
            if (!request.IncluirPortes)
            {
                foreach (LinPedidoVta gastos in (lineasFactura ?? Enumerable.Empty<LinPedidoVta>()).Where(EsLineaGastosEnvio))
                {
                    if (!lineas.Any(l => l.NumeroOrden == gastos.Nº_Orden && (!l.Pedido.HasValue || l.Pedido.Value == gastos.Número)))
                    {
                        lineas.Add(new LineaACopiarDTO { NumeroOrden = gastos.Nº_Orden, Pedido = gastos.Número });
                    }
                }
            }
            return lineas;
        }

        private static string DescripcionAbono(OperacionFacturaDTO abono)
        {
            if (abono == null)
            {
                return string.Empty;
            }
            return string.IsNullOrEmpty(abono.NumeroFactura)
                ? $"pedido {abono.NumeroPedido}, sin facturar"
                : $"factura {abono.NumeroFactura}, pedido {abono.NumeroPedido}";
        }

        /// <summary>
        /// Método interno que ejecuta la copia sin la validación de CrearAbonoYCargo
        /// (para evitar recursión infinita).
        /// </summary>
        private async Task<CopiarFacturaResponse> CopiarFacturaInterno(CopiarFacturaRequest request, string usuario, OpcionesRehacerPedido rehacer = null)
        {
            var response = new CopiarFacturaResponse();

            // Obtener líneas de la factura origen (o buscar por pedido si no encuentra factura)
            var (lineasOrigen, numeroFacturaReal, error) = await ObtenerLineasFacturaOPedido(request.Empresa, request.NumeroFactura);
            if (!string.IsNullOrEmpty(error))
            {
                response.Mensaje = error;
                return response;
            }
            if (!lineasOrigen.Any())
            {
                response.Mensaje = $"No se encontraron líneas para '{request.NumeroFactura}'";
                return response;
            }

            // Actualizar el número de factura en el request si se encontró por pedido
            if (numeroFacturaReal != request.NumeroFactura?.Trim())
            {
                request.NumeroFactura = numeroFacturaReal;
            }

            // NestoAPI#899/#863: solo los albaranes o las líneas elegidas (sin elegir nada, toda la factura, como siempre)
            ReglaSeleccionCopiaFactura.Resultado seleccion = ReglaSeleccionCopiaFactura.Elegir(lineasOrigen, request.NumeroFactura, request.Albaranes, request.Lineas);
            if (seleccion.Error != null)
            {
                response.Mensaje = seleccion.Error;
                return response;
            }
            lineasOrigen = seleccion.Lineas.Select(e => e.Linea).ToList();
            Dictionary<LinPedidoVta, short> cantidades = seleccion.Lineas.ToDictionary(e => e.Linea, e => e.Cantidad);

            // 16/11/26 (RV2600152/153): ni a quien no la compró, ni dos veces lo mismo. Antes de crear nada.
            string motivoNoAbonable = await MotivoNoSePuedeAbonar(request, lineasOrigen, cantidades);
            if (motivoNoAbonable != null)
            {
                response.Mensaje = motivoNoAbonable;
                return response;
            }

            // Obtener o crear el pedido destino
            int numeroPedido;
            CabPedidoVta pedidoDestino;

            if (request.AnadirAPedidoOriginal)
            {
                numeroPedido = lineasOrigen.First().Número;
                pedidoDestino = await _db.CabPedidoVtas
                    .FirstOrDefaultAsync(p => p.Empresa == request.Empresa && p.Número == numeroPedido);

                if (pedidoDestino == null)
                {
                    response.Mensaje = $"No se encontró el pedido original {numeroPedido}";
                    return response;
                }
            }
            else
            {
                pedidoDestino = await CrearPedidoNuevo(request, lineasOrigen.First(), usuario, rehacer);
                numeroPedido = pedidoDestino.Número;
            }

            response.NumeroPedido = numeroPedido;

            // Copiar las líneas
            var lineasCopiadas = await CopiarLineas(
                request,
                lineasOrigen,
                pedidoDestino,
                usuario,
                rehacer,
                cantidades);

            response.LineasCopiadas = lineasCopiadas;

            // Añadir comentario del usuario (si existe) + comentario de trazabilidad + comentarios originales
            string comentarioTrazabilidad = $"[Copia de factura {request.NumeroFactura}]";
            if (request.InvertirCantidades)
            {
                comentarioTrazabilidad = $"[Rectificativa de factura {request.NumeroFactura}]";
            }
            if (!string.IsNullOrEmpty(seleccion.Descripcion))
            {
                comentarioTrazabilidad = request.InvertirCantidades
                    ? $"[Rectificativa parcial de factura {request.NumeroFactura}: {seleccion.Descripcion}]"
                    : $"[Copia parcial de factura {request.NumeroFactura}: {seleccion.Descripcion}]";
            }
            if (rehacer != null)
            {
                comentarioTrazabilidad = rehacer.ComentarioTrazabilidad
                    + (string.IsNullOrEmpty(seleccion.Descripcion) ? string.Empty : $" [Solo: {seleccion.Descripcion}]");
            }
            if (request.EsCambioCliente)
            {
                comentarioTrazabilidad += $" [Cliente origen: {request.Cliente}]";
            }
            // NestoAPI#863 (corte 1): lo que vuelve estropeado queda escrito en el abono para regularizarlo a mano
            string comentarioNoVendibles = request.InvertirCantidades
                ? ReglaSeleccionCopiaFactura.ComentarioNoVendibles(request.LineasNoVendibles, seleccion.Lineas)
                : null;
            if (comentarioNoVendibles != null)
            {
                comentarioTrazabilidad += " " + comentarioNoVendibles;
            }

            // Construir comentario final: comentario usuario + trazabilidad + comentarios originales
            var partesComentario = new List<string>();
            if (!string.IsNullOrWhiteSpace(request.Comentarios))
            {
                partesComentario.Add(request.Comentarios.Trim());
            }
            partesComentario.Add(comentarioTrazabilidad);

            // Si mantiene condiciones originales, copiar también los comentarios del pedido original
            if (request.MantenerCondicionesOriginales)
            {
                int numeroPedidoOriginal = lineasOrigen.First().Número;
                var pedidoOriginal = await _db.CabPedidoVtas
                    .FirstOrDefaultAsync(p => p.Empresa == request.Empresa && p.Número == numeroPedidoOriginal);

                if (pedidoOriginal != null && !string.IsNullOrWhiteSpace(pedidoOriginal.Comentarios))
                {
                    partesComentario.Add(pedidoOriginal.Comentarios.Trim());
                }
            }

            string comentarioFinal = string.Join(" ", partesComentario);
            pedidoDestino.Comentarios = string.IsNullOrEmpty(pedidoDestino.Comentarios)
                ? comentarioFinal
                : pedidoDestino.Comentarios + " " + comentarioFinal;

            await _db.SaveChangesAsync();

            // 11/11/26 (RV2600154/155): invertir una rectificativa es rehacer la factura: no es otra rectificativa.
            string serieOrigen = request.InvertirCantidades ? await SerieDelPedido(request.Empresa, lineasOrigen.First().Número) : null;
            bool deshaceAbono = request.InvertirCantidades && EsDeshacerAbono(request, serieOrigen, pedidoDestino.Serie);
            // NestoAPI#892 (RV2600189): invertir una RV DENTRO de un pedido RV (el suyo) es la rectificativa de esa rectificativa.
            bool rectificaRectificativa = ReglaRectificativaDeRectificativa.EsRectificarRectificativa(request, serieOrigen, pedidoDestino.Serie);
            if (deshaceAbono)
            {
                await AnotarAbonoDeshecho(request.Empresa, numeroPedido, lineasCopiadas, usuario);
            }

            // Crear albarán y factura si se solicitó
            if (request.CrearAlbaranYFactura)
            {
                await CrearAlbaranYFactura(request, response, numeroPedido, usuario, lineasCopiadas, deshaceAbono, rectificaRectificativa);

                // NestoAPI#268: una rectificativa/abono es el espejo documental de la factura que anula,
                // por lo que debe mostrar los datos fiscales que constaban en la factura original
                // (dirección histórica), no los de la ficha actual del cliente. ServicioFacturas ya ha
                // persistido los de la ficha actual al crear la factura; aquí los sobrescribimos con los
                // de la CabFacturaVta rectificada. El CARGO (InvertirCantidades = false) NO se toca:
                // debe llevar los datos actuales correctos.
                if (request.InvertirCantidades && !deshaceAbono && !string.IsNullOrEmpty(response.NumeroFactura))
                {
                    await CopiarDatosFiscalesDesdeFacturaOriginal(
                        request.Empresa, request.NumeroFactura, response.NumeroFactura);
                }
            }

            // Issues #36/#87: enviar a Verifactu (si se facturó, con los datos fiscales ya
            // definitivos) o guardar pendientes para la facturación manual (si no)
            await RematarRectificativa(request, response, numeroPedido, lineasCopiadas, deshaceAbono, rectificaRectificativa);

            response.Exitoso = true;
            response.Mensaje = GenerarMensajeExito(response, request);

            return response;
        }

        /// <summary>
        /// Copia los datos fiscales persistidos (NombreFiscal, CIF/NIF y dirección fiscal) de la factura
        /// original a la rectificativa/abono, para que el abono sea el espejo exacto del documento que
        /// anula (NestoAPI#268). Si la factura original es anterior a Verifactu y no tiene datos fiscales
        /// persistidos, se conserva el snapshot que ya hizo ServicioFacturas desde la ficha actual.
        /// </summary>
        internal async Task CopiarDatosFiscalesDesdeFacturaOriginal(
            string empresa, string numeroFacturaOriginal, string numeroFacturaRectificativa)
        {
            if (string.IsNullOrWhiteSpace(numeroFacturaOriginal) || string.IsNullOrWhiteSpace(numeroFacturaRectificativa))
            {
                return;
            }

            var facturaOriginal = await _db.CabsFacturasVtas
                .FirstOrDefaultAsync(f => f.Empresa == empresa && f.Número == numeroFacturaOriginal.Trim());

            // Fallback pre-Verifactu: sin datos fiscales persistidos, dejar el snapshot de la ficha actual.
            if (facturaOriginal == null || string.IsNullOrWhiteSpace(facturaOriginal.NombreFiscal))
            {
                return;
            }

            var facturaRectificativa = await _db.CabsFacturasVtas
                .FirstOrDefaultAsync(f => f.Empresa == empresa && f.Número == numeroFacturaRectificativa.Trim());

            if (facturaRectificativa == null)
            {
                return;
            }

            facturaRectificativa.NombreFiscal = facturaOriginal.NombreFiscal;
            facturaRectificativa.CifNif = facturaOriginal.CifNif;
            facturaRectificativa.DireccionFiscal = facturaOriginal.DireccionFiscal;
            facturaRectificativa.CodPostalFiscal = facturaOriginal.CodPostalFiscal;
            facturaRectificativa.PoblacionFiscal = facturaOriginal.PoblacionFiscal;
            facturaRectificativa.ProvinciaFiscal = facturaOriginal.ProvinciaFiscal;

            await _db.SaveChangesAsync();
        }
    }
}
