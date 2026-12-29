using NestoAPI.Infraestructure.Exceptions;
using NestoAPI.Models;
using NestoAPI.Models.PedidosCompra;
using System;
using System.Linq;
using System.Net;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.PedidosCompra
{
    /// <summary>
    /// Un rechazo de negocio dentro de la transacción de <see cref="CreadorFacturaCompra"/> (lo lanza el llamante en sus ganchos): se deshace
    /// todo y viaja TAL CUAL, sin envolverlo en «No se ha podido crear la factura de compra».
    /// </summary>
    public class FacturaCompraRechazadaException : Exception
    {
        public FacturaCompraRechazadaException(string codigo, string mensaje) : base(mensaje)
        {
            Codigo = codigo;
        }

        public string Codigo { get; }
        /// <summary>El pedido donde ya está (FACTURA_YA_REGISTRADA), si se sabe.</summary>
        public int? Pedido { get; set; }
        public int? Factura { get; set; }
    }

    /// <summary>
    /// El camino de api/PedidosCompra/CrearAlbaranYFactura (NestoAPI#384/#668/#291), sacado del controlador para que lo use también el
    /// registro de las facturas de Meta (Carlos 09/12/26) sin duplicarlo. UN intento (el reintento por deadlock lo pone el llamante con
    /// ContabilidadService.ReintentarSiDeadlock): idempotencia por proveedor + nº de factura del proveedor, comprobación de las fechas de
    /// compras (409 con propuesta) y, en UNA transacción, el pedido (CrearPedido), el albarán y la factura (prdCrearAlbaránCmp y
    /// prdCrearFacturaCmp, con su único punto de llamada en <see cref="PedidosCompraService"/>) y, si se pide, el pago.
    /// Ganchos opcionales dentro de la transacción: <c>alEmpezar</c> (antes de crear nada: bloqueos y comprobaciones) y
    /// <c>antesDeConfirmar</c> (con la factura hecha: adjuntos, rastro). Sin ganchos, exactamente lo de siempre.
    /// </summary>
    internal class CreadorFacturaCompra
    {
        private readonly IPedidosCompraService servicio;
        private readonly ComprobadorFechaFacturaCompra comprobadorFechas;

        public CreadorFacturaCompra(IPedidosCompraService servicio, ComprobadorFechaFacturaCompra comprobadorFechas)
        {
            this.servicio = servicio;
            this.comprobadorFechas = comprobadorFechas;
        }

        /// <summary>El contexto de cada intento (sustituible en los tests).</summary>
        internal Func<NVEntities> CrearContexto { get; set; } = () => new NVEntities();

        /// <summary>NestoAPI#934: con la factura confirmada, enlaza sus documentos ya guardados. Nunca lanza.</summary>
        internal Action<NVEntities, FacturaCompraDocumento> EnlazarDocumentos { get; set; } = RepositorioDocumentosFacturaCompraSql.EnlazarTrasFacturar;

        /// <summary>
        /// NestoAPI#929: la factura de un pedido de compra que YA tiene albarán, dentro de la transacción de quien llama
        /// (ServicioFacturaPedidoCompra, con su «todo o nada»): prdCrearFacturaCmp por el mismo camino que <see cref="CrearUnaVez"/>. Lanza si el
        /// procedimiento no la crea.
        /// </summary>
        public async Task<CrearFacturaCmpResponse> FacturarPedidoExistente(NVEntities db, string empresa, int pedido, DateTime fecha, string usuario)
        {
            CrearFacturaCmpResponse respuesta = await servicio.CrearFactura(pedido, fecha, db, usuario, empresa).ConfigureAwait(false);
            if (respuesta == null || !respuesta.Exito)
            {
                throw new Exception($"No se ha podido crear la factura del pedido de compra {pedido}");
            }
            return respuesta;
        }

        /// <summary>
        /// NestoAPI#930: el ensayo de CrearAlbaranYFactura. Las MISMAS comprobaciones previas que <see cref="CrearUnaVez"/> (factura ya registrada,
        /// fecha de compras) y la previsión de la factura (<see cref="ReglaPrevisualizacionFacturaCompra"/>), sin escribir nada ni abrir transacción.
        /// </summary>
        public async Task<CrearFacturaCmpResponse> Ensayar(CrearFacturaCmpRequest request, FechasFacturaCompra fechas)
        {
            OpcionesPagoFacturaCompra pago = OpcionesPagoFacturaCompra.De(request);
            using (var db = CrearContexto())
            {
                PedidoCompraDTO pedido = request.Pedido ?? new PedidoCompraDTO();
                CrearFacturaCmpResponse existente = await servicio.BuscarFacturaExistente(pedido.Proveedor, pedido.FacturaProveedor, db).ConfigureAwait(false);
                ComprobacionFechaCompra comprobacion = await comprobadorFechas.Comprobar(
                    Constantes.Empresas.EMPRESA_POR_DEFECTO, fechas.FechaFactura, pedido.Usuario, db).ConfigureAwait(false);
                fechas.AplicarAlPedido(pedido);
                var lector = new LectorDatosFacturaCompraSql(db);
                PlazoPagoCompra plazo = await lector.LeerPlazo(Constantes.Empresas.EMPRESA_POR_DEFECTO, pedido.PlazosPago).ConfigureAwait(false);
                EntradaPrevisualizacionFacturaCompra entrada = EntradaDesdePedido(pedido, fechas.FechaFactura, plazo, request.TotalEsperado);
                entrada.YaRegistrada = existente;
                entrada.ComprobacionFecha = comprobacion;
                PrevisualizacionFacturaCompraDTO previsualizacion = await PrevisualizadorFacturaCompra
                    .Previsualizar(lector, entrada, pedido.CodigoIvaProveedor).ConfigureAwait(false);
                if (pago != null)
                {
                    await new ServicioPagoFacturaCompra(new RepositorioPagoFacturaCompraSql(db))
                        .Prever(Constantes.Empresas.EMPRESA_POR_DEFECTO, pago, previsualizacion).ConfigureAwait(false);
                }
                return new CrearFacturaCmpResponse
                {
                    Ensayo = true,
                    Exito = false,
                    YaExistia = existente != null,
                    Factura = existente?.Factura ?? 0,
                    AsientoFactura = existente?.AsientoFactura ?? 0,
                    Pedido = pedido.Id,
                    ImporteFactura = previsualizacion.Total,
                    Previsualizacion = previsualizacion
                };
            }
        }

        /// <summary>
        /// NestoAPI#930: la entrada de la previsión con el pedido que llega en la petición, como lo grabaría CrearPedido: sin las líneas de
        /// producto a cantidad 0 y con el pronto pago del plazo si el pedido no lo trae. PURA.
        /// </summary>
        internal static EntradaPrevisualizacionFacturaCompra EntradaDesdePedido(PedidoCompraDTO pedido, DateTime fecha, PlazoPagoCompra plazo, decimal? totalEsperado)
        {
            if (pedido.DescuentoPP == 0 && plazo != null && plazo.DtoProntoPago > 0)
            {
                pedido.DescuentoPP = plazo.DtoProntoPago;
            }
            return new EntradaPrevisualizacionFacturaCompra
            {
                Empresa = string.IsNullOrWhiteSpace(pedido.Empresa) ? Constantes.Empresas.EMPRESA_POR_DEFECTO : pedido.Empresa.Trim(),
                Pedido = pedido.Id == 0 ? (int?)null : pedido.Id,
                Proveedor = pedido.Proveedor,
                FacturaProveedor = pedido.FacturaProveedor,
                Fecha = fecha,
                FormaPago = pedido.FormaPago,
                Plazo = pedido.PlazosPago,
                PlazoPago = plazo,
                PrimerVencimiento = pedido.PrimerVencimiento == default(DateTime) ? (DateTime?)null : pedido.PrimerVencimiento,
                TotalEsperado = totalEsperado,
                Lineas = (pedido.Lineas ?? new System.Collections.Generic.List<LineaPedidoCompraDTO>())
                    .Where(l => l != null && !(l.Cantidad == 0 && l.TipoLinea == Constantes.TiposLineaCompra.PRODUCTO))
                    .Select(l => new LineaEntradaFacturaCompra
                    {
                        Id = l.Id > 0 ? l.Id : 0,
                        TipoLinea = l.TipoLinea,
                        Producto = l.Producto,
                        Grupo = l.Grupo,
                        Texto = l.Texto,
                        Cantidad = l.CantidadCobrada ?? l.Cantidad,
                        BaseImponible = l.BaseImponible,
                        CodigoIva = l.CodigoIvaProducto,
                        PorcentajeIva = l.PorcentajeIva,
                        Bruto = l.Bruto,
                        DescuentoProducto = l.DescuentoProducto,
                        DescuentoProveedor = l.DescuentoProveedor,
                        DescuentoLinea = l.DescuentoLinea,
                        DescuentoPP = l.DescuentoPP,
                        PorcentajeIrpf = l.PorcentajeIrpf,
                        Delegacion = l.Delegacion ?? Constantes.Empresas.DELEGACION_POR_DEFECTO,
                        FormaVenta = l.FormaVenta ?? Constantes.Empresas.FORMA_VENTA_POR_DEFECTO,
                        Departamento = l.Departamento,
                        CentroCoste = l.CentroCoste
                    }).ToList()
            };
        }

        public async Task<CrearFacturaCmpResponse> CrearUnaVez(CrearFacturaCmpRequest request, FechasFacturaCompra fechas,
            Func<NVEntities, Task> alEmpezar = null, Func<NVEntities, CabPedidoCmp, CrearFacturaCmpResponse, Task> antesDeConfirmar = null)
        {
            // NestoAPI#939: null = no se pide pago ni liquidación y todo va como siempre
            OpcionesPagoFacturaCompra pago = OpcionesPagoFacturaCompra.De(request);
            using (var db = CrearContexto())
            {
                // NestoAPI#384: guarda de idempotencia — si la factura del proveedor ya está
                // contabilizada (el reintento del usuario tras un error a mitad de lote), se
                // devuelve la existente y NO se crea nada. Así "volver a dar al botón" solo
                // crea las facturas que falten (caso real: 88130 duplicada como 88131).
                CrearFacturaCmpResponse existente = await servicio.BuscarFacturaExistente(
                    request.Pedido?.Proveedor, request.Pedido?.FacturaProveedor, db);
                if (existente != null)
                {
                    if (pago != null)
                    {
                        // Devolverla con Exito = true haría creer que se ha pagado
                        throw new NestoBusinessException($"La factura {request.Pedido?.FacturaProveedor?.Trim()} ya está registrada (factura {existente.Factura}): " +
                            "no se ha contabilizado ningún pago ni se ha liquidado nada. Compruebe en el extracto del proveedor si ya está pagada.",
                            new ErrorContext { ErrorCode = ReglaPrevisualizacionFacturaCompra.FACTURA_YA_REGISTRADA }) { StatusCode = HttpStatusCode.Conflict };
                    }
                    return existente;
                }

                // NestoAPI#668: antes de crear nada, ¿están abiertas las compras en la fecha de la factura?
                // Si no, y hay una primera fecha permitida, 409 para que el cliente la ofrezca. Sin
                // propuesta posible se sigue como siempre y el SP da su «Fecha no permitida».
                if (request.Pedido != null)
                {
                    ComprobacionFechaCompra comprobacion = await comprobadorFechas.Comprobar(
                        Constantes.Empresas.EMPRESA_POR_DEFECTO, fechas.FechaFactura, request.Pedido.Usuario, db);
                    if (!comprobacion.EsValida && comprobacion.FechaPropuesta.HasValue)
                    {
                        throw new FechaCompraNoPermitidaException(fechas.FechaFactura, comprobacion.FechaPropuesta.Value);
                    }
                    fechas.AplicarAlPedido(request.Pedido);
                }

                ServicioPagoFacturaCompra servicioPago = pago == null ? null : new ServicioPagoFacturaCompra(new RepositorioPagoFacturaCompraSql(db));
                if (pago != null)
                {
                    await servicioPago.ComprobarAntes(Constantes.Empresas.EMPRESA_POR_DEFECTO, request.Pedido?.Proveedor, pago).ConfigureAwait(false);
                }

                using (var transaction = db.Database.BeginTransaction())
                {
                    try
                    {
                        if (alEmpezar != null)
                        {
                            await alEmpezar(db).ConfigureAwait(false);
                        }
                        CabPedidoCmp pedido = await servicio.CrearPedido(request.Pedido, db);
                        var fechaFactura = (DateTime)pedido.Fecha;
                        CrearFacturaCmpResponse respuesta = await servicio.CrearAlbaranYFactura(pedido.Número, fechaFactura, db, pedido.Usuario, fechas.FechaAlbaran);
                        if (request.CrearPago)
                        {
                            respuesta.Exito = false;
                            respuesta.AsientoPago = await servicio.CrearPagoFactura(request, respuesta, db, fechas.FechaPago);
                            if (respuesta.AsientoPago > 0)
                            {
                                respuesta.Exito = true;
                            };
                        }

                        if (respuesta.Exito && pago != null)
                        {
                            // En la misma transacción: si falla el pago o la liquidación, lanza y tampoco quedan el pedido, el albarán ni la factura
                            respuesta.Pago = await servicioPago.Aplicar(Constantes.Empresas.EMPRESA_POR_DEFECTO, request.Pedido.Proveedor, respuesta, pago,
                                request.Pedido.Usuario).ConfigureAwait(false);
                            respuesta.AsientoPago = respuesta.Pago.AsientoPago ?? 0;
                        }

                        if (respuesta.Exito && antesDeConfirmar != null)
                        {
                            await antesDeConfirmar(db, pedido, respuesta).ConfigureAwait(false);
                        }

                        if (respuesta.Exito)
                        {
                            transaction.Commit();
                            // NestoAPI#547 (corte c): con la factura ya confirmada, se encola el recálculo del precio
                            // medio de sus productos (no se calcula aquí: no alarga la contabilización). No hace nada con
                            // PreciosMedios:EscribirIncremental apagado, y nunca lanza.
                            PreciosMedios.PreciosMediosIncrementalJobsService.EncolarTrasFacturarCompra(
                                pedido.Empresa, pedido.Número);
                            EnlazarDocumentos(db, RepositorioDocumentosFacturaCompraSql.De(Constantes.Empresas.EMPRESA_POR_DEFECTO,
                                request.Pedido?.Proveedor, request.Pedido?.FacturaProveedor, respuesta.Factura, respuesta.AsientoFactura, pedido.Número));
                        }
                        else
                        {
                            // #291: si el SP ya abortó por dentro, la transacción está zombi y
                            // el Rollback normal lanzaría, pisando la respuesta de negocio.
                            transaction.RollbackSeguro();
                        }

                        return respuesta;
                    }
                    catch (FacturaCompraRechazadaException)
                    {
                        transaction.RollbackSeguro();
                        throw;
                    }
                    catch (NestoBusinessException) when (pago != null)
                    {
                        // NestoAPI#939: el 409 del pago (movimiento que ya no vale…) viaja tal cual
                        transaction.RollbackSeguro();
                        throw;
                    }
                    catch (Exception ex)
                    {
                        // #291: rollback seguro para que viaje SIEMPRE la excepción original
                        // (el incidente de la #287 salió como 'failed on Rollback/connection
                        // null' y ocultó el 'Invalid object name' real).
                        transaction.RollbackSeguro();
                        // #384: los deadlock viajan tal cual para que ReintentarSiDeadlock los
                        // reconozca (1205 en la cadena de InnerException) y reintente.
                        throw new Exception("No se ha podido crear la factura de compra", ex);
                    }
                }
            }
        }
    }
}
