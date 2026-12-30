using NestoAPI.Infraestructure.Aparatos;
using NestoAPI.Infraestructure.Contabilidad.Diario;
using NestoAPI.Infraestructure.ExtractosCliente;
using NestoAPI.Infraestructure.ExtractosProveedor;
using NestoAPI.Infraestructure.Maestros;
using NestoAPI.Infraestructure.PedidosCompra;
using NestoAPI.Infraestructure.PedidosCompra.PlazoLegalPago;
using NestoAPI.Infraestructure.PedidosVenta;
using NestoAPI.Infraestructure.Picking.Tandas;
using NestoAPI.Infraestructure.Rapports;
using NestoAPI.Infraestructure.Remesas;
using NestoAPI.Models;
using NestoAPI.Models.Picking;
using NestoAPI.Models.Rapports;
using System;
using System.Collections.Generic;
using System.Data;
using System.Data.SqlClient;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.Diagnostico
{
    /// <summary>
    /// Los datos con los que se miden las consultas: el cliente, el proveedor… con MÁS movimiento de cada cosa, buscados en el momento (nada fijo:
    /// lo que hoy existe mañana puede no estar). Null = no hay, y las consultas que lo necesitan lo dicen y no se miden.
    /// </summary>
    internal class MuestraMedicion
    {
        /// <summary>El que más apuntes pendientes tiene con algo vencido, sin los genéricos.</summary>
        public string Cliente { get; set; }
        public string Vendedor { get; set; }
        public string ProductoAparato { get; set; }
        public string ClienteAparatos { get; set; }
        public string Proveedor { get; set; }
        public string Diario { get; set; }
        public EnvioMuestra Envio { get; set; }
        public MovimientoMuestra Movimiento { get; set; }

        internal class EnvioMuestra
        {
            public string Empresa { get; set; }
            public int Pedido { get; set; }
            public string Cliente { get; set; }
            public string Contacto { get; set; }
        }

        internal class MovimientoMuestra
        {
            public int Orden { get; set; }
            public string Documento { get; set; }
            public int Asiento { get; set; }
        }

        internal const string SQL_CLIENTE = @"
SELECT TOP 1 RTRIM(e.[Número]) FROM dbo.ExtractoCliente e WITH (NOLOCK)
WHERE e.ImportePdte <> 0 AND e.Empresa IN (" + EmpresasDeLaDeuda.SQL_LISTA + @") AND CHARINDEX(',' + RTRIM(e.[Número]) + ',', @genericos) = 0
GROUP BY e.[Número] HAVING SUM(CASE WHEN e.FechaVto < @hoy AND e.ImportePdte > 0 THEN 1 ELSE 0 END) > 0 ORDER BY COUNT(*) DESC";

        internal const string SQL_VENDEDOR = @"
SELECT TOP 1 RTRIM(c.Vendedor) FROM dbo.Clientes c WITH (NOLOCK)
WHERE c.Empresa = '1' AND c.Estado >= 0 AND c.Vendedor <> '" + Constantes.Vendedores.VENDEDOR_GENERAL + @"' GROUP BY c.Vendedor ORDER BY COUNT(*) DESC";

        internal const string SQL_PRODUCTO_APARATO = "SELECT TOP 1 RTRIM(a.Producto) FROM dbo.CabAlquileres a WITH (NOLOCK) WHERE a.Producto IS NOT NULL GROUP BY a.Producto ORDER BY COUNT(*) DESC";
        internal const string SQL_CLIENTE_APARATOS = "SELECT TOP 1 RTRIM(a.Cliente) FROM dbo.CabAlquileres a WITH (NOLOCK) WHERE a.Cliente IS NOT NULL GROUP BY a.Cliente ORDER BY COUNT(*) DESC";
        internal const string SQL_PROVEEDOR = "SELECT TOP 1 RTRIM(e.[Número]) FROM dbo.ExtractoProveedor e WITH (NOLOCK) WHERE e.Empresa = '1' AND e.ImportePdte <> 0 GROUP BY e.[Número] ORDER BY COUNT(*) DESC";
        internal const string SQL_DIARIO = "SELECT TOP 1 RTRIM(p.Diario) FROM dbo.PreContabilidad p WITH (NOLOCK) WHERE p.Empresa = '1' GROUP BY p.Diario ORDER BY COUNT(*) DESC";

        internal const string SQL_ENVIO = @"
SELECT TOP 1 RTRIM(c.Empresa) AS Empresa, e.Pedido, RTRIM(e.Cliente) AS Cliente, RTRIM(e.Contacto) AS Contacto
FROM dbo.EnviosAgencia e WITH (NOLOCK) INNER JOIN dbo.CabPedidoVta c WITH (NOLOCK) ON c.Empresa = e.Empresa AND c.[Número] = e.Pedido
WHERE e.Cliente IS NOT NULL AND e.Contacto IS NOT NULL ORDER BY e.[Numero] DESC";

        /// <summary>Una factura de compra en cartera, sin remesa: su documento y su asiento valen para las tres lecturas del pago.</summary>
        internal const string SQL_MOVIMIENTO = @"
SELECT TOP 1 e.[NºOrden] AS Orden, RTRIM(e.[NºDocumento]) AS Documento, e.Asiento FROM dbo.ExtractoProveedor e WITH (NOLOCK)
WHERE e.Empresa = '1' AND e.[Número] = @proveedor AND e.ImportePdte <> 0 AND e.TipoApunte = '2' ORDER BY e.[NºOrden] DESC";

        internal static MuestraMedicion Leer(NVEntities db, DateTime hoy)
        {
            string genericos = "," + string.Join(",", Constantes.ClientesEspeciales.ClientesFacturaSimplificada) + ",";
            string Texto(string sql, params object[] parametros) => db.Database.SqlQuery<string>(sql, parametros).FirstOrDefault();
            var muestra = new MuestraMedicion
            {
                Cliente = Texto(SQL_CLIENTE, new SqlParameter("@genericos", SqlDbType.VarChar, 200) { Value = genericos }, new SqlParameter("@hoy", SqlDbType.DateTime) { Value = hoy.Date }),
                Vendedor = Texto(SQL_VENDEDOR),
                ProductoAparato = Texto(SQL_PRODUCTO_APARATO),
                ClienteAparatos = Texto(SQL_CLIENTE_APARATOS),
                Proveedor = Texto(SQL_PROVEEDOR),
                Diario = Texto(SQL_DIARIO),
                Envio = db.Database.SqlQuery<EnvioMuestra>(SQL_ENVIO).FirstOrDefault()
            };
            if (muestra.Proveedor != null)
            {
                muestra.Movimiento = db.Database.SqlQuery<MovimientoMuestra>(SQL_MOVIMIENTO, new SqlParameter("@proveedor", SqlDbType.Char, 10) { Value = muestra.Proveedor }).FirstOrDefault();
            }
            return muestra;
        }
    }

    /// <summary>
    /// Las consultas de diciembre de 2026 que estaban SIN MEDIR (Carlos 30/12/26: «hazlo, pero de madrugada»). Una consulta nueva sin medir se añade
    /// AQUÍ en el mismo commit que la crea: por su camino real, solo lectura y con la muestra, nunca con un cliente o un pedido fijo.
    /// </summary>
    public static partial class CatalogoMedicionConsultas
    {
        /// <summary>Para los tests contra SQL de verdad.</summary>
        internal static Func<NVEntities> CrearContexto { get; set; } = () => new NVEntities();

        private const string UNA = Constantes.Empresas.EMPRESA_POR_DEFECTO;
        /// <summary>Lo que cabe en una pantalla de Rapports o en una remesa corriente.</summary>
        private const int MAXIMO_DE_LA_LISTA = 100;

        internal static void AgregarRecientes(List<ConsultaAMedir> lista, DateTime ahora)
        {
            DateTime hoy = ahora.Date;
            var m = new MuestraMedicion();

            void Medir(string nombre, string camino, Func<Task<MedidaConsulta>> ejecutar, Func<bool> hayMuestra = null) => lista.Add(new ConsultaAMedir
            {
                Nombre = nombre,
                Camino = camino,
                Ejecutar = () => hayMuestra == null || hayMuestra() ? ejecutar() : Task.FromResult(new MedidaConsulta { Detalle = "No hay ningún dato con el que medirla: no se ha medido." })
            });
            async Task<MedidaConsulta> Con(Func<NVEntities, Task<MedidaConsulta>> ejecutar)
            {
                using (NVEntities db = Contexto())
                {
                    return await ejecutar(db).ConfigureAwait(false);
                }
            }
            Task<MedidaConsulta> Filas(int filas, string detalle = null) => Task.FromResult(new MedidaConsulta { Filas = filas, Detalle = detalle });

            Medir("aa. Muestra: el cliente, el proveedor, el aparato… con más movimiento, para medir las siguientes", "MuestraMedicion.Leer (solo de la medición)", () => Con(db =>
            {
                m = MuestraMedicion.Leer(db, hoy);
                return Task.FromResult(new MedidaConsulta
                {
                    Detalle = $"Cliente {m.Cliente}, vendedor {m.Vendedor}, aparato {m.ProductoAparato}, proveedor {m.Proveedor}, diario {m.Diario}, pedido {m.Envio?.Pedido}."
                });
            }));

            // Lo que corre en el picking y al guardar cada pedido
            Medir("ab. Picking: lo pendiente del cliente de un pedido de prepago", "RellenadorPrepagosService.LeerPendientes (SQL_PENDIENTES)", () => Con(db =>
            {
                List<ExtractoClienteDTO> filas = RellenadorPrepagosService.LeerPendientes(db, m.Cliente, CondicionesRetencionRemesa.Leer(db), hoy);
                return Filas(filas.Count, $"{filas.Count(f => f.retenidoPorEntrega != null)} retenidos por la entrega.");
            }), () => m.Cliente != null);
            Medir("ac. Alta de pedido: ¿el cliente ya tiene hoy un envío?", "AvisoEnvioTramitadoHoy.LeerPedidoConEnvio (SQL)", () => Con(async db =>
            {
                int? pedido = await AvisoEnvioTramitadoHoy.LeerPedidoConEnvio(db, m.Envio.Cliente, m.Envio.Contacto, 0, hoy).ConfigureAwait(false);
                return new MedidaConsulta { Filas = pedido.HasValue ? 1 : 0 };
            }), () => m.Envio != null);
            Medir("ad. Picking por tandas: la lista del día", "RepositorioPickingListaDia.Leer (SQL_LEER)", () =>
            {
                var repositorio = new RepositorioPickingListaDia(Contexto);
                return repositorio.TablaExiste() ? Filas(repositorio.Leer(hoy.AddDays(-1)).Count, "La de ayer.")
                    : Task.FromResult(new MedidaConsulta { Detalle = "Sin dbo.PickingListaDia (falta el script): no se ha medido." });
            });
            Medir("ae. Picking por tandas: un pedido para «Sale hoy» y el envío de hoy de su cliente", "RepositorioPickingListaDia.LeerPedido y .EnvioDeHoyDelCliente", () =>
            {
                var repositorio = new RepositorioPickingListaDia(Contexto);
                bool hay = repositorio.LeerPedido(m.Envio.Empresa, m.Envio.Pedido, hoy) != null;
                return Filas(hay ? 1 : 0, $"Envío de hoy: {repositorio.EnvioDeHoyDelCliente(m.Envio.Empresa, m.Envio.Pedido, hoy)?.ToString() ?? "ninguno"}.");
            }, () => m.Envio != null);
            Medir("af. Anomalías de pedidos: deuda y forma de pago del cliente", "RepositorioAnomaliasPedidoSql.LeerContexto (SQL_DEUDA)", () =>
            {
                PedidosVenta.Anomalias.ContextoGrabacion contexto = PedidosVenta.Anomalias.RepositorioAnomaliasPedidoSql.DesdeConfiguracion().LeerContexto(UNA, m.Cliente, "0", null, hoy);
                return Filas(1, $"Deuda {contexto.DeudaTotal:N2} €, vencida {contexto.DeudaVencida:N2} €.");
            }, () => m.Cliente != null);

            // El recibo que la remesa retiene por la entrega: plazos de pago, extracto y Rapports
            List<string> facturas = null;
            Medir("ag. Recibos retenidos: los envíos sin entregar de las facturas vencidas", "GatingEntregaFacturas.PeorEstadoSinEntregarPorFactura", () => Con(async db =>
            {
                facturas = Vencidos(db, hoy).Select(e => e.Nº_Documento).ToList().Select(d => d?.Trim()).Distinct().Take(MAXIMO_DE_LA_LISTA).ToList();
                Stopwatch reloj = Stopwatch.StartNew();
                int retenidas = (await new GatingEntregaFacturas(db).PeorEstadoSinEntregarPorFactura(UNA, facturas).ConfigureAwait(false)).Count;
                return new MedidaConsulta { Filas = retenidas, Detalle = $"De {facturas.Count} facturas; el gating solo, {reloj.ElapsedMilliseconds} ms." };
            }));
            Medir("ah. Recibos retenidos: los retornos de esas facturas", "GatingRetornoFacturas.RetornosPorFactura", () => Con(async db =>
                new MedidaConsulta { Filas = (await new GatingRetornoFacturas(db).RetornosPorFactura(UNA, facturas).ConfigureAwait(false)).Count, Detalle = $"De {facturas.Count} facturas." }),
                () => facturas?.Count > 0);
            Medir("ai. Rapports: la deuda vencida de una lista de clientes sin los recibos retenidos", "ServicioRapports.QuitarVencidaSiSoloEsReciboRetenido", () => Con(db =>
            {
                List<ClienteSeguimientoLookup> clientes = Vencidos(db, hoy).Select(e => new { e.Número, e.Contacto }).ToList().Distinct().Take(MAXIMO_DE_LA_LISTA)
                    .Select(c => new ClienteSeguimientoLookup { Empresa = UNA, Cliente = c.Número, Contacto = c.Contacto, NivelRiesgoPagos = Constantes.NivelRiesgoPagos.TIENE_DEUDA_VENCIDA }).ToList();
                Stopwatch reloj = Stopwatch.StartNew();
                ServicioRapports.QuitarVencidaSiSoloEsReciboRetenido(clientes, db.ExtractosCliente, new RecibosRetenidosPorEntrega(db), hoy);
                return Filas(clientes.Count, $"{clientes.Count(c => c.NivelRiesgoPagos != Constantes.NivelRiesgoPagos.TIENE_DEUDA_VENCIDA)} dejan de tener deuda vencida; ella sola, {reloj.ElapsedMilliseconds} ms.");
            }));
            Medir("aj. Riesgo de abandono: la cartera de un vendedor", "RepositorioRiesgoAbandonoSql.LeerCartera (SQL_CARTERA y SQL_IMPAGOS_Y_VENCIDO)", () =>
                Filas(new Abandono.RepositorioRiesgoAbandonoSql().LeerCartera(m.Vendedor, hoy.AddDays(-1)).Count, $"Vendedor {m.Vendedor}."), () => m.Vendedor != null);

            // Clientes y rapports
            Medir("ak. Informe completo de clientes de un vendedor, lo que va de año", "LectorInformeClientesSql.Leer (ocho lecturas)", () =>
            {
                DatosInformeClientes datos = LectorInformeClientesSql.DesdeConfiguracion().Leer(new List<string> { m.Vendedor }, new DateTime(hoy.Year, 1, 1), hoy, hoy);
                return Filas(datos.Fichas.Count, $"Vendedor {m.Vendedor}.");
            }, () => m.Vendedor != null);
            Medir("al. Fichas sin contactar, de todos los vendedores", "LectorFichasSinContactarSql.Leer", () =>
                Filas(LectorFichasSinContactarSql.DesdeConfiguracion().Leer(UNA, hoy.AddDays(-1), null).Count));

            // Compras y proveedores
            Medir("am. Plazo de pago a proveedores, lo que va de año con detalle", "ServicioPlazoPagoProveedores.Calcular (LectorPlazoPagoProveedoresSql)", async () =>
            {
                (PlazoPagoProveedoresDTO resultado, string error) = await new ServicioPlazoPagoProveedores(LectorPlazoPagoProveedoresSql.DesdeConfiguracion(), () => hoy)
                    .Calcular(UNA, null, null, true, null).ConfigureAwait(false);
                return error == null ? new MedidaConsulta { Filas = resultado.Facturas?.Count } : throw new InvalidOperationException(error);
            });
            Medir("an. Factura de proveedor: sus facturas anteriores y sus pedidos sin facturar", "RepositorioFacturasAnterioresProveedorSql.LeerFacturas y .LeerPedidosSinFacturar", () => Con(async db =>
            {
                var repositorio = new RepositorioFacturasAnterioresProveedorSql(db);
                int anteriores = (await repositorio.LeerFacturas(UNA, m.Proveedor, ReglaPropuestaFacturaProveedor.MAXIMO).ConfigureAwait(false)).Count;
                int pedidos = (await repositorio.LeerPedidosSinFacturar(UNA, m.Proveedor, ReglaPropuestaFacturaProveedor.MAXIMO).ConfigureAwait(false)).Count;
                return new MedidaConsulta { Filas = anteriores + pedidos, Detalle = $"Proveedor {m.Proveedor}: {anteriores} facturas y {pedidos} pedidos." };
            }), () => m.Proveedor != null);
            Medir("ao. Extracto de proveedor: los movimientos pendientes, empresas 1 y 3", "LectorPendientesProveedorSql.Leer", () => Con(async db =>
                new MedidaConsulta { Filas = (await new LectorPendientesProveedorSql(db).Leer(m.Proveedor, null).ConfigureAwait(false)).Count, Detalle = $"Proveedor {m.Proveedor}." }),
                () => m.Proveedor != null);
            Medir("ap. Pago de una factura de compra: el banco, el movimiento y los vencimientos", "RepositorioPagoFacturaCompraSql.LeerBanco, .LeerMovimiento (sin bloquear) y .LeerVencimientos", () => Con(async db =>
            {
                var repositorio = new RepositorioPagoFacturaCompraSql(db);
                string banco = db.Database.SqlQuery<string>("SELECT TOP 1 RTRIM([Número]) FROM dbo.Bancos WITH (NOLOCK) WHERE Empresa = '1'").FirstOrDefault();
                _ = await repositorio.LeerBanco(UNA, banco ?? string.Empty).ConfigureAwait(false);
                _ = await repositorio.LeerMovimiento(UNA, m.Movimiento.Orden, false).ConfigureAwait(false);
                int vencimientos = int.TryParse(m.Movimiento.Documento, out int factura)
                    ? (await repositorio.LeerVencimientos(UNA, m.Proveedor, factura, m.Movimiento.Asiento).ConfigureAwait(false)).Count : 0;
                return new MedidaConsulta { Filas = vencimientos, Detalle = $"Movimiento {m.Movimiento.Orden}." };
            }), () => m.Movimiento != null);
            Medir("aq. Documentos de una factura de compra: por factura, por asiento y por huella", "RepositorioDocumentosFacturaCompraSql.LeerFactura, .ListarPorFactura, .ListarPorAsiento y SQL_POR_HUELLA", () => Con(db =>
            {
                var repositorio = new RepositorioDocumentosFacturaCompraSql(Contexto);
                if (!EstadosTablaDocumentos.ConColumnasNuevas(repositorio.Estado()))
                {
                    return Task.FromResult(new MedidaConsulta { Detalle = "Sin las columnas de los documentos (falta el script): no se ha medido." });
                }
                _ = repositorio.LeerFactura(UNA, m.Movimiento.Documento);
                int filas = repositorio.ListarPorFactura(UNA, m.Movimiento.Documento).Count + repositorio.ListarPorAsiento(UNA, m.Movimiento.Asiento).Count;
                _ = db.Database.SqlQuery<FilaDocumentoProveedor>(RepositorioDocumentosFacturaCompraSql.SQL_POR_HUELLA, new SqlParameter("@huella", SqlDbType.Char, 64) { Value = new string('0', 64) }).ToList();
                return Filas(filas);
            }), () => m.Movimiento != null);

            // Aparatos
            Medir("ar. Aparatos: lo que hace falta para pasar uno a inmovilizado", "LectorAltaInmovilizadoSql.Leer", () => Con(async db =>
            {
                DatosAltaInmovilizado datos = await new LectorAltaInmovilizadoSql(db).Leer(m.ProductoAparato).ConfigureAwait(false);
                return new MedidaConsulta { Filas = datos.Stock.Count + datos.Huecos.Count, Detalle = $"Producto {m.ProductoAparato}." };
            }), () => m.ProductoAparato != null);
            Medir("as. Aparatos: avisos de los registros de un producto", "LectorAparatosSql.Leer (GET api/Aparatos/Avisos?producto=)", () => Con(async db =>
                Aparatos(await new LectorAparatosSql(db).Leer(new FiltroAparatos { Producto = m.ProductoAparato }).ConfigureAwait(false))), () => m.ProductoAparato != null);
            Medir("at. Aparatos: avisos de los registros de un cliente", "LectorAparatosSql.Leer (GET api/Aparatos/Avisos?cliente=, ALCANCE_CLIENTE)", () => Con(async db =>
                Aparatos(await new LectorAparatosSql(db).Leer(new FiltroAparatos { Cliente = m.ClienteAparatos }).ConfigureAwait(false))), () => m.ClienteAparatos != null);

            // Contabilidad, maestros y Amazon
            Medir("au. Códigos de las tablas maestras, los doce campos", "LectorCodigosMaestrosSql.Leer", async () =>
            {
                var lector = new LectorCodigosMaestrosSql { CrearContexto = Contexto };
                int filas = 0;
                foreach (string campo in ReglaCodigosMaestros.CAMPOS)
                {
                    filas += (await lector.Leer(UNA, campo).ConfigureAwait(false)).Count;
                }
                return new MedidaConsulta { Filas = filas };
            });
            Medir("av. Diario contable: los diarios y las líneas del que más tiene, con sus cuentas", "ServicioDiarioContable.LeerDiarios y .LeerLineas", async () =>
            {
                var servicio = new ServicioDiarioContable { CrearContexto = Contexto };
                int diarios = (await servicio.LeerDiarios(UNA).ConfigureAwait(false)).Count;
                int lineas = m.Diario == null ? 0 : (await servicio.LeerLineas(UNA, m.Diario).ConfigureAwait(false)).Count;
                return new MedidaConsulta { Filas = lineas, Detalle = $"{diarios} diarios; el {m.Diario}." };
            });
            Medir("aw. Stock de Amazon: los kits que llevan cada producto", "LectorDatosStockAmazonSql.LeerKitsQueContienen (SQL_KITS_QUE_CONTIENEN)", () => Con(db =>
            {
                List<string> componentes = db.Database.SqlQuery<string>("SELECT DISTINCT TOP 1000 RTRIM(k.[NúmeroAsociado]) FROM dbo.Kits k WITH (NOLOCK) WHERE k.Empresa = '1'").ToList();
                return Filas(CanalesExternos.Amazon.StockAmazon.LectorDatosStockAmazonSql.DesdeConfiguracion().LeerKitsQueContienen(componentes).Count, $"{componentes.Count} componentes.");
            }));
            Medir("ax. Asesor: el producto de una referencia y las preguntas de ejemplo", "RepositorioAsesorSql.LeerProductoAsync y RepositorioJuegoAsesorSql.LeerCandidatosEjemplosAsync", async () =>
            {
                Buscador.Asesor.ProductoLeidoAsesor producto = await Buscador.Asesor.RepositorioAsesorSql.DesdeConfiguracion().LeerProductoAsync("24344").ConfigureAwait(false);
                int candidatas = (await Buscador.Asesor.RepositorioJuegoAsesorSql.DesdeConfiguracion().LeerCandidatosEjemplosAsync().ConfigureAwait(false)).Count;
                return new MedidaConsulta { Filas = candidatas, Detalle = producto == null ? "Sin el producto 24344." : "Con el producto 24344." };
            });
            Medir("ay. Asesor: las dudas por verificar, las cartas de hoy, los estados y las que están en revisión", "RepositorioVerificacionesAsesorSql.LeerCandidatasAsync, .CartasDeHoyAsync, .ContarAsync y .LeerAsync", async () =>
            {
                Buscador.Asesor.RepositorioVerificacionesAsesorSql repositorio = Buscador.Asesor.RepositorioVerificacionesAsesorSql.DesdeConfiguracion();
                int candidatas = (await repositorio.LeerCandidatasAsync(string.Empty, true).ConfigureAwait(false)).Count;
                _ = await repositorio.CartasDeHoyAsync("Carlos", DateTime.Today).ConfigureAwait(false);
                int estados = (await repositorio.ContarAsync().ConfigureAwait(false)).Values.Sum();
                int revision = (await repositorio.LeerAsync("EnRevision", 200).ConfigureAwait(false)).Count;
                return new MedidaConsulta { Filas = candidatas, Detalle = $"{estados} votadas; {revision} en revisión." };
            });
            Medir("az. Subida de stock a Amazon: lo que falta por comprobar y las últimas pasadas", "RepositorioSubidaStockAmazonSql.LeerPorVerificar y .LeerUltimasPasadas", () =>
            {
                var repositorio = CanalesExternos.Amazon.StockAmazon.RepositorioSubidaStockAmazonSql.DesdeConfiguracion();
                if (!repositorio.TablaExiste())
                {
                    return Task.FromResult(new MedidaConsulta { Detalle = "Sin dbo.AmazonStockSubidas (falta el script): no se ha medido." });
                }
                int porVerificar = repositorio.LeerPorVerificar(hoy.AddDays(-CanalesExternos.Amazon.StockAmazon.ServicioSubidaStockAmazon.DIAS_VERIFICACION)).Count;
                return Filas(repositorio.LeerUltimasPasadas(Controllers.StockAmazonSubidaController.PASADAS).Count, $"{porVerificar} por comprobar.");
            });
            Medir("ba. Fin de mes: los pedidos «Al completar» sin completar y sus validaciones", "ServicioAlCompletarFinDeMes.LeerSinCompletar y RepositorioAlCompletarFinDeMesSql.Leer", () => Con(db =>
            {
                DateTime cierre = Facturas.Agrupacion.ReglaRetencionFinDeMes.MesAnterior(hoy);
                int filas = Facturas.Agrupacion.ServicioAlCompletarFinDeMes.LeerSinCompletar(db, UNA, cierre).Count
                    + Facturas.Agrupacion.ServicioAlCompletarFinDeMes.LeerSinCompletar(db, Constantes.Empresas.EMPRESA_ESPEJO_POR_DEFECTO, cierre).Count;
                var repositorio = new Facturas.Agrupacion.RepositorioAlCompletarFinDeMesSql(Contexto);
                return Filas(filas, repositorio.TablaExiste()
                    ? $"{repositorio.Leer(UNA, cierre).Count} validadas."
                    : "Sin dbo.FinDeMesAlCompletarValidaciones (falta el script): las validaciones no se han medido.");
            }));
        }

        /// <summary>Los últimos mil apuntes vencidos: de ahí salen las cien facturas y los cien clientes.</summary>
        private static IQueryable<ExtractoCliente> Vencidos(NVEntities db, DateTime hoy)
            => db.ExtractosCliente.Where(e => e.Empresa == UNA && e.ImportePdte > 0 && e.FechaVto < hoy).OrderByDescending(e => e.Nº_Orden).Take(1000);

        private static MedidaConsulta Aparatos(DatosAparatos datos) => new MedidaConsulta
        {
            Filas = datos.Registros.Count,
            Detalle = $"{datos.Ventas.Count} ventas, {datos.Compras.Count} compras y {datos.Inmovilizados.Count} inmovilizados."
        };
    }
}
