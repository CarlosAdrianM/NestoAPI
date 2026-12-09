using NestoAPI.Models;
using NestoAPI.Models.PedidosCompra;
using System;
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

        public async Task<CrearFacturaCmpResponse> CrearUnaVez(CrearFacturaCmpRequest request, FechasFacturaCompra fechas,
            Func<NVEntities, Task> alEmpezar = null, Func<NVEntities, CabPedidoCmp, CrearFacturaCmpResponse, Task> antesDeConfirmar = null)
        {
            using (var db = new NVEntities())
            {
                // NestoAPI#384: guarda de idempotencia — si la factura del proveedor ya está
                // contabilizada (el reintento del usuario tras un error a mitad de lote), se
                // devuelve la existente y NO se crea nada. Así "volver a dar al botón" solo
                // crea las facturas que falten (caso real: 88130 duplicada como 88131).
                CrearFacturaCmpResponse existente = await servicio.BuscarFacturaExistente(
                    request.Pedido?.Proveedor, request.Pedido?.FacturaProveedor, db);
                if (existente != null)
                {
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
