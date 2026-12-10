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
    /// <summary>Puro: el documento de proveedor de una factura de Meta (ámbito «Administracion», tipo Factura, anclado por proveedor + número entero).</summary>
    public static class DocumentoFacturaMeta
    {
        public static AdjuntoPedidoCompraNuevo Nuevo(string empresa, int pedido, string proveedor, string nombrePdf, PlanPedidoFacturaMetaDTO plan, byte[] pdf,
            string usuario, ContenidoDocumentoPreparado preparado, int? factura, int? asiento) => new AdjuntoPedidoCompraNuevo
            {
                Empresa = empresa,
                Pedido = pedido,
                Nombre = string.IsNullOrWhiteSpace(nombrePdf) ? plan.NumeroFacturaCompleto + ".pdf" : nombrePdf,
                TipoContenido = "application/pdf",
                Contenido = pdf,
                Origen = OrigenesAdjuntoPedidoCompra.FACTURA_META,
                NumeroFacturaProveedor = plan.NumeroFacturaCompleto,
                Usuario = usuario,
                Ambito = AmbitosDocumento.ADMINISTRACION,
                Proveedor = proveedor,
                NumeroDocumentoProv = plan.NumeroFacturaCompleto,
                Tipo = TiposDocumentoProveedor.FACTURA,
                FacturaCmp = factura?.ToString(CultureInfo.InvariantCulture),
                Asiento = asiento,
                Contenedor = preparado?.EnColumna == false ? preparado.Contenedor : null,
                RutaBlob = preparado?.EnColumna == false ? preparado.RutaBlob : null
            };
    }

    public class RepositorioFacturasMetaSql : IRepositorioFacturasMeta
    {
        internal const string SQL_BLOQUEO = "DECLARE @r int; EXEC @r = sp_getapplock @Resource = @recurso, @LockMode = 'Exclusive', " +
            "@LockOwner = 'Transaction', @LockTimeout = 15000; SELECT @r;";

        private readonly IAlmacenDocumentosProveedor almacen;

        public RepositorioFacturasMetaSql() : this(new AlmacenDocumentosProveedorAzure())
        {
        }

        public RepositorioFacturasMetaSql(IAlmacenDocumentosProveedor almacen)
        {
            this.almacen = almacen;
        }

        public async Task<string> MotivoSinAlmacenamiento()
        {
            EstadoTablaDocumentos estado;
            using (var db = new NVEntities())
            {
                estado = RepositorioAdjuntosPedidosCompraSql.Estado(db);
            }
            if (estado == EstadoTablaDocumentos.SinTabla)
            {
                return null; // de eso ya avisa ExisteTablaAdjuntos
            }
            ContenidoDocumentoPreparado comprobado = await PreparadorContenidoDocumento.Comprobar(estado, almacen).ConfigureAwait(false);
            return comprobado.Correcto ? null : comprobado.Mensaje;
        }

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
            FilaDocumentoProveedor adjunto = RepositorioAdjuntosPedidosCompraSql.BuscarFactura(db, numeroCompleto, huella);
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

            // Documentos de proveedor en el blob (10/12/26): el PDF se sube ANTES de la transacción (ruta por contenido: si la transacción falla,
            // el blob se queda sin fila y no estorba; al repetir se sube al mismo sitio). En la transacción solo van los metadatos.
            EstadoTablaDocumentos estado;
            using (var db = new NVEntities())
            {
                estado = RepositorioAdjuntosPedidosCompraSql.Estado(db);
            }
            ContenidoDocumentoPreparado preparado = await PreparadorContenidoDocumento.Preparar(estado, almacen, pedido.Empresa, plan.Fecha, pdf,
                "application/pdf", nombrePdf).ConfigureAwait(false);
            if (!preparado.Correcto)
            {
                throw new InvalidOperationException(preparado.Mensaje);
            }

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
                    FilaDocumentoProveedor guardado = RepositorioAdjuntosPedidosCompraSql.Insertar(db,
                        DocumentoFacturaMeta.Nuevo(cabecera.Empresa, cabecera.Número, pedido.Proveedor, nombrePdf, plan, pdf, usuario, preparado,
                            factura.Factura, factura.AsientoFactura));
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
