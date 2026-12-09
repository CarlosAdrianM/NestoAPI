using NestoAPI.Infraestructure.Contabilidad;
using NestoAPI.Models;
using NestoAPI.Models.PedidosCompra;
using System;
using System.Data;
using System.Data.Entity;
using System.Data.SqlClient;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.PedidosCompra.FacturasMeta
{
    /// <summary>
    /// El acceso a la BD del registro de las facturas de Meta. Lo de verdad, por el camino de api/PedidosCompra/CrearAlbaranYFactura
    /// (<see cref="CreadorFacturaCompra"/>, con el reintento por deadlock de siempre) y sus ganchos dentro de la transacción.
    /// </summary>
    public class RepositorioFacturasMetaSql : IRepositorioFacturasMeta
    {
        internal const string SQL_BLOQUEO = "DECLARE @r int; EXEC @r = sp_getapplock @Resource = @recurso, @LockMode = 'Exclusive', " +
            "@LockOwner = 'Transaction', @LockTimeout = 15000; SELECT @r;";

        public bool ExisteTablaAdjuntos()
        {
            using (var db = new NVEntities())
            {
                return RepositorioAdjuntosPedidosCompraSql.ExisteTabla(db);
            }
        }

        public async Task<ProveedorFacturaMeta> LeerProveedor(string empresa, string proveedor)
        {
            using (var db = new NVEntities())
            {
                db.Configuration.LazyLoadingEnabled = false;
                db.Configuration.ProxyCreationEnabled = false;
                return await LeerProveedor(db, empresa, proveedor).ConfigureAwait(false);
            }
        }

        internal static async Task<ProveedorFacturaMeta> LeerProveedor(NVEntities db, string empresa, string proveedor)
        {
            Proveedor ficha = await db.Proveedores.AsNoTracking()
                .Where(p => p.Empresa == empresa && p.Número == proveedor)
                .OrderByDescending(p => p.ProveedorPrincipal).ThenBy(p => p.Contacto)
                .FirstOrDefaultAsync().ConfigureAwait(false);
            return ficha == null ? null : new ProveedorFacturaMeta
            {
                Numero = ficha.Número?.Trim(),
                Contacto = ficha.Contacto?.Trim(),
                Nombre = ficha.Nombre?.Trim(),
                Iva = ficha.IVA?.Trim(),
                PeriodoFacturacion = ficha.PeriodoFacturación?.Trim()
            };
        }

        public async Task<FacturaMetaYaRegistrada> BuscarRegistrada(string empresa, string proveedor, string numeroCompleto, string numeroEnCampo, string huella)
        {
            using (var db = new NVEntities())
            {
                return await BuscarRegistrada(db, empresa, proveedor, numeroCompleto, numeroEnCampo, huella).ConfigureAwait(false);
            }
        }

        /// <summary>Dentro de la transacción de <paramref name="db"/> si la hay. Adjuntos (número o huella), facturas y pedidos del proveedor.</summary>
        internal static async Task<FacturaMetaYaRegistrada> BuscarRegistrada(NVEntities db, string empresa, string proveedor, string numeroCompleto,
            string numeroEnCampo, string huella)
        {
            AdjuntoPedidoCompraDTO adjunto = RepositorioAdjuntosPedidosCompraSql.BuscarFactura(db, numeroCompleto, huella);
            if (adjunto != null)
            {
                return new FacturaMetaYaRegistrada { Pedido = adjunto.Pedido, DondeSeEncontro = "Adjunto" };
            }
            if (string.IsNullOrWhiteSpace(numeroEnCampo))
            {
                return null;
            }
            CabFacturaCmp factura = await db.CabFacturasCmp.AsNoTracking()
                .FirstOrDefaultAsync(f => f.Empresa == empresa && f.NºProveedor == proveedor && f.NºDocumentoProv == numeroEnCampo).ConfigureAwait(false);
            if (factura != null)
            {
                string numeroFactura = factura.Número;
                int? pedidoDeLaFactura = await db.LinPedidoCmps.AsNoTracking()
                    .Where(l => l.Empresa == empresa && l.NºFactura == numeroFactura)
                    .Select(l => (int?)l.Número).FirstOrDefaultAsync().ConfigureAwait(false);
                return new FacturaMetaYaRegistrada
                {
                    Pedido = pedidoDeLaFactura,
                    Factura = int.TryParse(numeroFactura?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) ? n : (int?)null,
                    DondeSeEncontro = "Factura"
                };
            }
            int? pedido = await db.CabPedidosCmp.AsNoTracking()
                .Where(c => c.Empresa == empresa && c.NºProveedor == proveedor && c.NºDocumentoProv == numeroEnCampo)
                .Select(c => (int?)c.Número).FirstOrDefaultAsync().ConfigureAwait(false);
            return pedido.HasValue ? new FacturaMetaYaRegistrada { Pedido = pedido, DondeSeEncontro = "Pedido" } : null;
        }

        public async Task<ResultadoRegistroFacturaMeta> Registrar(PedidoCompraDTO pedido, PlanPedidoFacturaMetaDTO plan, string nombrePdf, byte[] pdf, string usuario)
        {
            var request = new CrearFacturaCmpRequest { Pedido = pedido, CrearPago = false, Documento = plan.NumeroFacturaCompleto };
            var creador = new CreadorFacturaCompra(new PedidosCompraService(), new ComprobadorFechaFacturaCompra(new FechasPermitidasComprasSql()));
            int? adjunto = null;
            // NestoAPI#668: fechas fijadas UNA vez antes de los reintentos (la de la factura de Meta, sin FechaFactura aparte)
            FechasFacturaCompra fechas = FechasFacturaCompra.Calcular(pedido.Fecha, null);

            CrearFacturaCmpResponse respuesta = await ContabilidadService.ReintentarSiDeadlock(() => creador.CrearUnaVez(request, fechas,
                alEmpezar: async db =>
                {
                    // Dos subidas a la vez del mismo PDF no registran dos facturas
                    int r = await db.Database.SqlQuery<int>(SQL_BLOQUEO,
                        new SqlParameter("@recurso", SqlDbType.NVarChar, 255) { Value = "FacturaMeta:" + plan.NumeroFacturaCompleto })
                        .SingleAsync().ConfigureAwait(false);
                    if (r < 0)
                    {
                        throw new FacturaCompraRechazadaException("FACTURA_OCUPADA",
                            $"Otra persona está registrando la factura {plan.NumeroFacturaCompleto} ahora mismo: vuelva a intentarlo en un momento.");
                    }
                    FacturaMetaYaRegistrada ya = await BuscarRegistrada(db, pedido.Empresa, pedido.Proveedor, plan.NumeroFacturaCompleto,
                        plan.NumeroFacturaProveedor, HuellaAdjunto.Calcular(pdf)).ConfigureAwait(false);
                    if (ya != null)
                    {
                        throw new FacturaCompraRechazadaException(ServicioFacturasMeta.CODIGO_YA_REGISTRADA,
                            $"La factura {plan.NumeroFacturaCompleto} ya está registrada.") { Pedido = ya.Pedido, Factura = ya.Factura };
                    }
                },
                antesDeConfirmar: (db, cabecera, factura) =>
                {
                    AdjuntoPedidoCompraDTO guardado = RepositorioAdjuntosPedidosCompraSql.Insertar(db, new AdjuntoPedidoCompraNuevo
                    {
                        Empresa = cabecera.Empresa,
                        Pedido = cabecera.Número,
                        Nombre = string.IsNullOrWhiteSpace(nombrePdf) ? plan.NumeroFacturaCompleto + ".pdf" : nombrePdf,
                        TipoContenido = "application/pdf",
                        Contenido = pdf,
                        Origen = OrigenesAdjuntoPedidoCompra.FACTURA_META,
                        NumeroFacturaProveedor = plan.NumeroFacturaCompleto,
                        Usuario = usuario
                    });
                    adjunto = guardado.Id;
                    RepositorioAdjuntosPedidosCompraSql.ApuntarModificacion(db, ServicioFacturasMeta.TABLA_MODIFICACIONES,
                        $"Factura de Meta {plan.NumeroFacturaCompleto} ({plan.Importe:0.00} € del {plan.Fecha:dd/MM/yyyy})",
                        $"Registrada desde el PDF: pedido {cabecera.Número}, factura {factura.Factura}, asiento {factura.AsientoFactura}, " +
                        $"cartera pendiente nº orden {factura.ExtractoProveedorCarteraId}, adjunto {guardado.Id}, huella {guardado.Huella}",
                        usuario);
                    return Task.CompletedTask;
                })).ConfigureAwait(false);

            if (respuesta == null || !respuesta.Exito)
            {
                throw new Exception("prdCrearFacturaCmp no ha creado la factura (no se ha guardado nada).");
            }
            if (respuesta.YaExistia)
            {
                // La guarda de CrearAlbaranYFactura (proveedor + NºDocumentoProv) la ha encontrado antes que la nuestra
                throw new FacturaCompraRechazadaException(ServicioFacturasMeta.CODIGO_YA_REGISTRADA,
                    $"La factura {plan.NumeroFacturaCompleto} ya está registrada.") { Factura = respuesta.Factura };
            }
            return new ResultadoRegistroFacturaMeta
            {
                Pedido = respuesta.Pedido,
                Factura = respuesta.Factura,
                AsientoFactura = respuesta.AsientoFactura,
                ExtractoProveedorPendiente = respuesta.ExtractoProveedorCarteraId,
                Adjunto = adjunto
            };
        }
    }
}
