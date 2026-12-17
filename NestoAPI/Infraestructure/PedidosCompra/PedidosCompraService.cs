using NestoAPI.Models.PedidosCompra;
using NestoAPI.Models;
using System;
using System.Data.Entity.Infrastructure;
using System.Data.Entity.Validation;
using System.Linq;
using System.Threading.Tasks;
using System.Data.SqlClient;
using System.Data;
using System.Data.Entity;
using NestoAPI.Infraestructure.Contabilidad;

namespace NestoAPI.Infraestructure.PedidosCompra
{
    public class PedidosCompraService : IPedidosCompraService
    {
        public async Task<int> CrearAlbaran(int pedidoId, NVEntities db, string usuario = null, DateTime? fechaRecepcionAlbaran = null, string empresa = null)
        {
            empresa = string.IsNullOrWhiteSpace(empresa) ? Constantes.Empresas.EMPRESA_POR_DEFECTO : empresa.Trim();
            // NestoAPI#668: con FechaFactura el albarán va con ella; si no, ahora, como siempre
            DateTime fechaRecepcion = fechaRecepcionAlbaran ?? DateTime.Now;
            decimal importeMinimo = 0M;
            bool contabiliza = true;

            var empresaParametro = new SqlParameter("@Empresa", SqlDbType.Char, 3)
            {
                Value = empresa
            };

            var pedidoParametro = new SqlParameter("@Pedido", SqlDbType.Int)
            {
                Value = pedidoId
            };

            var fechaRecepcionParametro = new SqlParameter("@FechaRecepción", SqlDbType.DateTime)
            {
                Value = fechaRecepcion
            };

            var importeMinimoParametro = new SqlParameter("@ImporteMínimo", SqlDbType.Money)
            {
                Value = importeMinimo
            };

            var contabilizaParametro = new SqlParameter("@Contabiliza", SqlDbType.Bit)
            {
                Value = contabiliza
            };
            
            var usuarioParametro = new SqlParameter("@Usuario", SqlDbType.Char, 30)
            {
                Value = usuario
            };
            

            var resultadoParametro = new SqlParameter
            {
                ParameterName = "@Resultado",
                SqlDbType = SqlDbType.Int,
                Direction = ParameterDirection.Output // Configurar para capturar el valor de retorno
            };
            try
            {
                // Ejecutar el procedimiento almacenado y capturar el valor de retorno
                var resultadoDirecto = await db.Database.ExecuteSqlCommandAsync("EXEC @Resultado = prdCrearAlbaránCmp @Empresa, @Pedido, @FechaRecepción, @ImporteMínimo, @Contabiliza, @Usuario",
                    resultadoParametro, empresaParametro, pedidoParametro, fechaRecepcionParametro, importeMinimoParametro, contabilizaParametro, usuarioParametro);
                // Obtener el valor de retorno del parámetro
                var numeroAlbaran = (int)resultadoParametro.Value;
                return numeroAlbaran;
            }
            catch (Exception ex)
            {
                throw new Exception("Error al contabilizar el diario", ex);
            }
        }

        public async Task<CrearFacturaCmpResponse> CrearAlbaranYFactura(int pedidoId, DateTime fecha, NVEntities db, string usuario = null, DateTime? fechaAlbaran = null)
        {
            int albaran = await CrearAlbaran(pedidoId, db, usuario, fechaAlbaran);
            if (albaran == 0)
            {
                throw new Exception("No se ha podido crear el albarán");
            }

            CrearFacturaCmpResponse factura = await CrearFactura(pedidoId, fecha, db, usuario);

            return factura;
        }

        public async Task<CrearFacturaCmpResponse> CrearFactura(int pedidoId, DateTime fecha, NVEntities db, string usuario = null, string empresa = null)
        {
            // NestoAPI#929: la del pedido que se factura (null = la 1, como siempre)
            empresa = string.IsNullOrWhiteSpace(empresa) ? Constantes.Empresas.EMPRESA_POR_DEFECTO : empresa.Trim();
            string numFactura = string.Empty;
            bool contabiliza = true;

            var empresaParametro = new SqlParameter("@Empresa", SqlDbType.Char, 3)
            {
                Value = empresa
            };

            var pedidoParametro = new SqlParameter("@Pedido", SqlDbType.Int)
            {
                Value = pedidoId
            };

            var fechaParametro = new SqlParameter("@Fecha", SqlDbType.DateTime)
            {
                Value = fecha
            };

            var numFacturaParametro = new SqlParameter("@NumFactura", SqlDbType.Char, 10)
            {
                Value = numFactura
            };

            var usuarioParametro = new SqlParameter("@Usuario", SqlDbType.Char, 30)
            {
                Value = usuario
            };

            var resultadoParametro = new SqlParameter
            {
                ParameterName = "@Resultado",
                SqlDbType = SqlDbType.Int,
                Direction = ParameterDirection.Output // Configurar para capturar el valor de retorno
            };

            try
            {
                // Ejecutar el procedimiento almacenado y capturar el valor de retorno
                var resultadoDirecto = await db.Database.ExecuteSqlCommandAsync("EXEC @Resultado = prdCrearFacturaCmp @Empresa, @Pedido, @Fecha, @NumFactura, @Usuario",
                    resultadoParametro, empresaParametro, pedidoParametro, fechaParametro, numFacturaParametro, usuarioParametro);

                // Obtener el valor de retorno del parámetro
                var resultadoProcedimiento = (int)resultadoParametro.Value;
                
                CrearFacturaCmpResponse respuesta = new CrearFacturaCmpResponse();
                respuesta.Exito = resultadoProcedimiento >= 0;
                respuesta.Pedido = pedidoId;
                respuesta.Factura = resultadoProcedimiento;
                string numeroFactura = respuesta.Factura.ToString();
                var factura = await db.CabFacturasCmp.SingleAsync(f => f.Empresa == empresa && f.Número == numeroFactura);
                var extracto = await db.ExtractosProveedor
                    .SingleAsync(e => e.Empresa == empresa && e.Número == factura.NºProveedor && e.TipoApunte == Constantes.TiposExtractoCliente.FACTURA && e.NºDocumento == respuesta.Factura.ToString());
                respuesta.AsientoFactura = extracto.Asiento;
                respuesta.ImporteFactura = extracto.Importe;
                respuesta.ExtractoProveedorCarteraId = (await db.ExtractosProveedor
                    .FirstAsync(e => e.Empresa == empresa && e.ImportePdte != 0 && e.TipoApunte == Constantes.TiposExtractoCliente.CARTERA && e.NºDocumento == respuesta.Factura.ToString() && e.Asiento == respuesta.AsientoFactura))
                    .NºOrden;
                return respuesta;
            }
            catch (Exception ex)
            {
                throw new Exception("Error al contabilizar el diario", ex);
            }
        }

        /// <summary>
        /// NestoAPI#384: guarda de idempotencia. La contabilización de gastos desde conciliación
        /// hace UNA llamada por factura; si la segunda muere (deadlock) y el usuario reintenta,
        /// la regla vuelve a generar TODAS las líneas y la primera se duplicaba (caso real
        /// 88130/88131, 17/08/26). La clave natural es proveedor + nº de factura del proveedor
        /// (NºDocumentoProv, que el SP copia del pedido a la factura).
        /// </summary>
        public async Task<CrearFacturaCmpResponse> BuscarFacturaExistente(string proveedor, string facturaProveedor, NVEntities db, string empresa = null)
        {
            empresa = string.IsNullOrWhiteSpace(empresa) ? Constantes.Empresas.EMPRESA_POR_DEFECTO : empresa.Trim();
            proveedor = proveedor?.Trim();
            facturaProveedor = facturaProveedor?.Trim();
            if (string.IsNullOrEmpty(proveedor) || string.IsNullOrEmpty(facturaProveedor))
            {
                return null; // sin clave natural no se puede garantizar idempotencia: se crea como siempre
            }

            CabFacturaCmp factura = await db.CabFacturasCmp
                .FirstOrDefaultAsync(f => f.Empresa == empresa && f.NºProveedor == proveedor
                    && f.NºDocumentoProv == facturaProveedor).ConfigureAwait(false);
            if (factura == null)
            {
                return null;
            }

            _ = int.TryParse(factura.Número?.Trim(), out int numeroFactura);
            var respuesta = new CrearFacturaCmpResponse
            {
                Exito = true,
                YaExistia = true,
                Factura = numeroFactura
            };
            ExtractoProveedor extracto = await db.ExtractosProveedor
                .FirstOrDefaultAsync(e => e.Empresa == empresa && e.Número == factura.NºProveedor
                    && e.TipoApunte == Constantes.TiposExtractoCliente.FACTURA
                    && e.NºDocumento == factura.Número).ConfigureAwait(false);
            if (extracto != null)
            {
                respuesta.AsientoFactura = extracto.Asiento;
                respuesta.ImporteFactura = extracto.Importe;
            }
            return respuesta;
        }

        public async Task<int> CrearPagoFactura(CrearFacturaCmpRequest request, CrearFacturaCmpResponse respuesta, NVEntities db, DateTime? fechaPago = null)
        {
            try
            {
                string textoDocumento = string.IsNullOrEmpty(request.Documento) ? string.Empty : $"({request.Documento})";
                PreContabilidad preContabilidad = new PreContabilidad
                {
                    Empresa = Constantes.Empresas.EMPRESA_POR_DEFECTO,
                    Diario = Constantes.DiariosContables.COMISIONES_BANCO,
                    TipoApunte = Constantes.TiposExtractoCliente.PAGO,
                    TipoCuenta = Constantes.Contabilidad.TiposCuenta.PROVEEDOR,
                    Nº_Cuenta = request.Pedido.Proveedor,
                    Contacto = request.Pedido.Contacto,
                    Asiento = 1,
                    // NestoAPI#668: el pago va con la fecha del movimiento aunque la factura vaya más tarde
                    Fecha = fechaPago ?? request.Pedido.Fecha,
                    Debe = respuesta.ImporteFactura > 0 ? respuesta.ImporteFactura : 0,
                    Haber = respuesta.ImporteFactura < 0 ? -respuesta.ImporteFactura : 0,
                    Concepto = $"N/Pago S/Fra.{request.Pedido.FacturaProveedor} - {respuesta.Factura} {textoDocumento}",
                    NºDocumentoProv = request.Pedido.FacturaProveedor,
                    Nº_Documento = respuesta.Factura.ToString(),
                    Liquidado = respuesta.ExtractoProveedorCarteraId,
                    Contrapartida = request.ContraPartidaPago,
                    Delegación = request.Pedido.Lineas.First().Delegacion,
                    FormaVenta = Constantes.Empresas.FORMA_VENTA_POR_DEFECTO,
                    Usuario = request.Pedido.Usuario
                };
                ContabilidadService servicio = new ContabilidadService();
                int asiento = await servicio.CrearLineasYContabilizarDiario(new System.Collections.Generic.List<PreContabilidad> { preContabilidad }, db).ConfigureAwait(false);
                return asiento;
            }
            catch (Exception ex)
            {
                throw new Exception("No se ha podido crear el pago de la factura", ex);
            }
        }

        public async Task<CabPedidoCmp> CrearPedido(PedidoCompraDTO pedido, NVEntities db)
        {
            if (pedido.Id == 0)
            {
                // NestoAPI#359: numeración ATÓMICA del pedido de compra. Antes se leía la entidad
                // ContadorGlobal, se incrementaba en memoria y se guardaba con SaveChanges: dos
                // altas concurrentes cogían el MISMO número y la segunda reventaba con
                // PK_CabPedidoCmp duplicada. UPDATE...OUTPUT lo resuelve en una sola operación
                // (mismo patrón que CrearRemesaService). Si el alta va en transacción, el número
                // se revierte en el rollback; si no, un fallo posterior solo deja un hueco.
                pedido.Id = (await db.Database.SqlQuery<int>(
                    "UPDATE ContadoresGlobales SET PedidosCmp = PedidosCmp + 1 OUTPUT inserted.PedidosCmp")
                    .ToListAsync().ConfigureAwait(false)).Single();
            }

            // NestoAPI#510: el pronto pago lo decide el plazo de pago (PlazosPago.DtoProntoPago), como en
            // venta. Si el cliente no lo ha informado, se toma del plazo aquí, en el servidor, para que
            // Nesto nuevo, Odoo o quien cree el pedido graben lo mismo que Nesto viejo.
            if (pedido.DescuentoPP == 0 && !string.IsNullOrWhiteSpace(pedido.PlazosPago))
            {
                string empresaPlazo = pedido.Empresa ?? Constantes.Empresas.EMPRESA_POR_DEFECTO;
                string numeroPlazo = pedido.PlazosPago.Trim();
                PlazoPago plazo = await db.PlazosPago
                    .FirstOrDefaultAsync(p => p.Empresa == empresaPlazo && p.Número == numeroPlazo)
                    .ConfigureAwait(false);
                if (plazo != null && plazo.DtoProntoPago > 0)
                {
                    pedido.DescuentoPP = plazo.DtoProntoPago;
                }
            }

            CabPedidoCmp cabecera = pedido.ToCabPedidoCmp();

            db.CabPedidosCmp.Add(cabecera);

            try
            {
                await db.SaveChangesAsync();
                return cabecera;
            }
            catch (DbEntityValidationException ex)
            {
                // EF se traga los detalles concretos en EntityValidationErrors. Los desplegamos en
                // el mensaje para que el cliente sepa qué propiedad es la que falla la validación.
                string detalles = string.Join(" | ", ex.EntityValidationErrors
                    .SelectMany(e => e.ValidationErrors)
                    .Select(v => $"{v.PropertyName}: {v.ErrorMessage}"));
                throw new Exception($"Validación EF al crear el pedido: {detalles}", ex);
            }
            catch (DbUpdateException ex)
            {
                throw new DbUpdateException("Se ha producido un error de base de datos al crear el pedido", ex);
            }
            catch (Exception ex)
            {
                throw new Exception("Se ha producido un error al crear el pedido", ex);
            }
        }
    }
}