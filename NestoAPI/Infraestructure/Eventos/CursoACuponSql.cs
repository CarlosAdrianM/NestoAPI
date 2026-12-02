using NestoAPI.Infraestructure.AlbaranesVenta;
using NestoAPI.Infraestructure.Contabilidad;
using NestoAPI.Infraestructure.Cupones;
using NestoAPI.Infraestructure.ExtractosCliente;
using NestoAPI.Infraestructure.Facturas;
using NestoAPI.Infraestructure.PedidosVenta;
using NestoAPI.Infraestructure.Rectificativas;
using NestoAPI.Models;
using NestoAPI.Models.PedidosVenta;
using NestoAPI.Models.Rectificativas;
using System;
using System.Collections.Generic;
using System.Data.Entity;
using System.Data.Entity.Infrastructure;
using System.Data.SqlClient;
using System.Linq;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.Eventos
{
    /// <summary>Pasar el curso a cupón (02/12/26): lo que se lee. dbo.EventosCursoACupon por SQL directo (sin EDMX).</summary>
    public class LectorCursoACupon : ILectorCursoACupon
    {
        internal const string SQL_HAY_TABLA = "SELECT CAST(CASE WHEN OBJECT_ID('dbo.EventosCursoACupon') IS NULL THEN 0 ELSE 1 END AS bit)";

        internal const string COLUMNAS = @"InscripcionId, RTRIM(Empresa) AS Empresa, RTRIM(FacturaCurso) AS FacturaCurso, RTRIM(Estado) AS Estado,
       RTRIM(EmpresaRectificativa) AS EmpresaRectificativa, PedidoRectificativa, RTRIM(FacturaRectificativa) AS FacturaRectificativa,
       RTRIM(EmpresaFacturaCupon) AS EmpresaFacturaCupon, PedidoCupon, RTRIM(FacturaCupon) AS FacturaCupon, BaseCupon, IvaCupon, RecargoCupon,
       TotalCupon, RTRIM(EstadoLiquidacion) AS EstadoLiquidacion, NumOrdenRectificativa, NumOrdenFacturaCupon, Mensaje, Intentos,
       RTRIM(Usuario) AS Usuario, FechaCreacion, FechaModificacion";

        // Sin la tabla, todas las columnas vacías (EF6 exige cada propiedad en el lector aunque no haya filas); la rama del ELSE no se
        // compila (resolución diferida de nombres)
        internal const string FILA_VACIA = @"SELECT CAST(0 AS int) AS InscripcionId, CAST(NULL AS varchar(3)) AS Empresa, CAST(NULL AS varchar(10)) AS FacturaCurso,
       CAST(NULL AS varchar(20)) AS Estado, CAST(NULL AS varchar(3)) AS EmpresaRectificativa, CAST(NULL AS int) AS PedidoRectificativa,
       CAST(NULL AS varchar(10)) AS FacturaRectificativa, CAST(NULL AS varchar(3)) AS EmpresaFacturaCupon, CAST(NULL AS int) AS PedidoCupon,
       CAST(NULL AS varchar(10)) AS FacturaCupon, CAST(NULL AS decimal(10, 2)) AS BaseCupon, CAST(NULL AS decimal(10, 2)) AS IvaCupon,
       CAST(NULL AS decimal(10, 2)) AS RecargoCupon, CAST(NULL AS decimal(10, 2)) AS TotalCupon, CAST(NULL AS varchar(20)) AS EstadoLiquidacion,
       CAST(NULL AS int) AS NumOrdenRectificativa, CAST(NULL AS int) AS NumOrdenFacturaCupon, CAST(NULL AS nvarchar(1000)) AS Mensaje,
       0 AS Intentos, CAST(NULL AS varchar(50)) AS Usuario, GETDATE() AS FechaCreacion, GETDATE() AS FechaModificacion WHERE 1 = 0";

        internal const string SQL_LEER_FILA = @"
IF OBJECT_ID('dbo.EventosCursoACupon') IS NULL
    " + FILA_VACIA + @"
ELSE
    SELECT " + COLUMNAS + " FROM dbo.EventosCursoACupon WHERE InscripcionId = @p0";

        /// <summary>
        /// La lista de inscripciones: la facturación del curso, lo hecho, si tiene cupón (en el estado que sea, Carlos 02/12/26) y si la factura
        /// del curso ya tiene alguna corrección (rectificativa emitida o pendiente). La lista de ids va en el texto (enteros).
        /// </summary>
        internal static string SqlMarcas(string ids) => @"
IF OBJECT_ID('dbo.EventosCursoACupon') IS NULL OR OBJECT_ID('dbo.EventosInscripcionesCurso') IS NULL OR OBJECT_ID('dbo.Cupones') IS NULL
    SELECT CAST(0 AS int) AS InscripcionId, CAST(NULL AS varchar(20)) AS EstadoFacturacion, CAST(NULL AS varchar(10)) AS FacturaCurso,
           CAST(NULL AS varchar(20)) AS Estado, CAST(NULL AS varchar(10)) AS FacturaRectificativa, CAST(NULL AS varchar(10)) AS FacturaCupon,
           CAST(0 AS bit) AS TieneCupon, CAST(0 AS bit) AS FacturaCorregida WHERE 1 = 0
ELSE
    SELECT f.InscripcionId, RTRIM(f.Estado) AS EstadoFacturacion, RTRIM(f.Factura) AS FacturaCurso, RTRIM(x.Estado) AS Estado,
           RTRIM(x.FacturaRectificativa) AS FacturaRectificativa, RTRIM(x.FacturaCupon) AS FacturaCupon,
           CAST(CASE WHEN EXISTS (SELECT 1 FROM dbo.Cupones c WHERE c.EventoInscripcionId = f.InscripcionId)
                THEN 1 ELSE 0 END AS bit) AS TieneCupon,
           CAST(CASE WHEN f.Factura IS NOT NULL
                      AND (EXISTS (SELECT 1 FROM dbo.LinFacturaVtaRectificacion r WHERE r.FacturaOriginalNumero = f.Factura)
                           OR EXISTS (SELECT 1 FROM dbo.RectificativaPendiente p WHERE p.FacturaOriginalNumero = f.Factura))
                THEN 1 ELSE 0 END AS bit) AS FacturaCorregida
    FROM dbo.EventosInscripcionesCurso f
    LEFT JOIN dbo.EventosCursoACupon x ON x.InscripcionId = f.InscripcionId
    WHERE f.InscripcionId IN (" + ids + ")";

        private readonly NVEntities db;

        public LectorCursoACupon(NVEntities db)
        {
            this.db = db;
        }

        public async Task<bool> HayTabla() =>
            (await db.Database.SqlQuery<bool>(SQL_HAY_TABLA).ToListAsync().ConfigureAwait(false)).FirstOrDefault();

        public async Task<Dictionary<int, MarcaCursoACupon>> LeerMarcas(IEnumerable<int> inscripciones)
        {
            List<int> ids = (inscripciones ?? Enumerable.Empty<int>()).Distinct().ToList();
            if (!ids.Any())
            {
                return new Dictionary<int, MarcaCursoACupon>();
            }
            List<MarcaCursoACupon> filas = await db.Database.SqlQuery<MarcaCursoACupon>(SqlMarcas(string.Join(",", ids))).ToListAsync().ConfigureAwait(false);
            return filas.GroupBy(m => m.InscripcionId).ToDictionary(g => g.Key, g => g.First());
        }

        public async Task<DatosCursoACupon> Leer(int inscripcionId)
        {
            EventoInscripcion inscripcion = await db.EventosInscripciones.SingleOrDefaultAsync(i => i.Id == inscripcionId).ConfigureAwait(false);
            if (inscripcion == null)
            {
                return null;
            }
            var evento = await db.Eventos.Where(e => e.Id == inscripcion.EventoId).Select(e => new { e.Titulo, e.Fecha }).FirstOrDefaultAsync().ConfigureAwait(false);
            var datos = new DatosCursoACupon
            {
                Inscripcion = inscripcion,
                Evento = evento?.Titulo?.Trim(),
                FechaEvento = evento?.Fecha,
                Facturacion = await new RepositorioFacturacionCursos(db).Leer(inscripcionId).ConfigureAwait(false),
                Fila = (await db.Database.SqlQuery<CursoACuponFila>(SQL_LEER_FILA, new SqlParameter("@p0", inscripcionId))
                    .ToListAsync().ConfigureAwait(false)).FirstOrDefault()
            };
            FacturacionCursoInscripcion f = datos.Facturacion;
            if (f == null || string.IsNullOrWhiteSpace(f.Factura))
            {
                return datos;
            }

            string empresa = (f.EmpresaFactura ?? inscripcion.Empresa)?.Trim() ?? Constantes.Empresas.EMPRESA_POR_DEFECTO;
            string numero = f.Factura.Trim();
            var cabecera = await db.CabsFacturasVtas.Where(c => c.Empresa == empresa && c.Número == numero)
                .Select(c => new { c.Fecha, c.Serie, c.Nº_Cliente, c.Contacto }).FirstOrDefaultAsync().ConfigureAwait(false);
            var lineas = await db.LinPedidoVtas.Where(l => l.Empresa == empresa && l.Nº_Factura == numero)
                .Select(l => new { l.Número, l.Nº_Orden, l.Total, l.Almacén, l.Delegación, l.Forma_Venta, l.Nº_Cliente, l.Contacto })
                .ToListAsync().ConfigureAwait(false);
            if (cabecera == null || !lineas.Any())
            {
                return datos;
            }
            // NestoAPI#691: si la factura lleva más cursos (pedido de cursos de la plantilla), solo la línea de esta inscripción
            bool soloSuLinea = f.LineaPedido.HasValue && f.Pedido.HasValue && lineas.Count > 1;
            var suyas = soloSuLinea ? lineas.Where(l => l.Número == f.Pedido.Value && l.Nº_Orden == f.LineaPedido.Value).ToList() : lineas;
            if (!suyas.Any())
            {
                return datos;
            }
            int pedido = suyas.First().Número;
            var cabPedido = await db.CabPedidoVtas.Where(p => p.Empresa == empresa && p.Número == pedido)
                .Select(p => new { p.Forma_Pago, p.SuPedido }).FirstOrDefaultAsync().ConfigureAwait(false);
            string cliente = cabecera.Nº_Cliente?.Trim() ?? suyas.First().Nº_Cliente?.Trim();
            string contacto = cabecera.Contacto?.Trim() ?? suyas.First().Contacto?.Trim();
            datos.FacturaCurso = new FacturaCursoLeida
            {
                Empresa = empresa,
                Numero = numero,
                Fecha = cabecera.Fecha,
                Serie = cabecera.Serie?.Trim(),
                Cliente = cliente,
                Contacto = contacto,
                Pedido = pedido,
                Importe = suyas.Sum(l => l.Total),
                LineaPedido = soloSuLinea ? f.LineaPedido : null,
                FormaPago = cabPedido?.Forma_Pago?.Trim(),
                SuPedido = cabPedido?.SuPedido?.Trim(),
                Almacen = suyas.First().Almacén?.Trim(),
                Delegacion = suyas.First().Delegación?.Trim(),
                FormaVenta = suyas.First().Forma_Venta?.Trim()
            };

            // Lo que ya la corrige (Verifactu #37/#38: LinFacturaVtaRectificacion.Empresa es char(1); se compara sin relleno)
            int? linea = datos.FacturaCurso.LineaPedido;
            datos.Correcciones = (await db.LinFacturaVtaRectificaciones
                    .Where(r => r.Empresa == empresa && r.FacturaOriginalNumero.Trim() == numero)
                    .Select(r => new { r.NumeroFactura, r.FacturaOriginalLinea }).ToListAsync().ConfigureAwait(false))
                .Where(r => linea == null || r.FacturaOriginalLinea == linea.Value)
                .Select(r => r.NumeroFactura?.Trim()).Where(r => !string.IsNullOrEmpty(r)).Distinct().ToList();
            List<RectificativaPendienteDTO> pendientes = await new AlmacenRectificativasPendientes(db)
                .LeerPorFacturasOriginales(empresa, new List<string> { numero }).ConfigureAwait(false) ?? new List<RectificativaPendienteDTO>();
            datos.Correcciones.AddRange(pendientes.Where(p => linea == null || p.FacturaOriginalLinea == linea.Value)
                .Select(p => $"el pedido {p.NumeroPedido} (sin facturar)").Distinct());

            Cliente ficha = (await db.Clientes.Where(c => c.Empresa == empresa && c.Nº_Cliente == cliente).ToListAsync().ConfigureAwait(false))
                .FirstOrDefault(c => c.Contacto?.Trim() == contacto);
            if (ficha != null)
            {
                datos.Ficha = new FichaCursoACupon
                {
                    Iva = ficha.IVA?.Trim(),
                    PeriodoFacturacion = ficha.PeriodoFacturación?.Trim(),
                    Vendedor = ficha.Vendedor,
                    Ruta = ficha.Ruta,
                    ContactoCobro = ficha.ContactoCobro
                };
            }
            return datos;
        }
    }

    /// <summary>
    /// Pasar el curso a cupón (02/12/26): los pasos que escriben, cada uno por el camino que ya existe. NINGUNO toca dbo.Cupones. Ninguno
    /// abre una transacción que envuelva a otro contexto: la rectificativa y la factura van con su propio contexto (como la facturación
    /// del curso, <see cref="FacturadorPedidoCurso"/>) y lo único transaccional de aquí (pedido del cupón + su número en la fila, y el final
    /// con su rastro) va en el contexto de la petición.
    /// </summary>
    public class PasosCursoACupon : IPasosCursoACupon
    {
        internal const int MINUTOS_RECLAMO = 15;

        internal const string SQL_RECLAMAR = @"
SET NOCOUNT ON;
IF NOT EXISTS (SELECT 1 FROM dbo.EventosCursoACupon WHERE InscripcionId = @p0)
BEGIN TRY
    INSERT INTO dbo.EventosCursoACupon (InscripcionId, Empresa, FacturaCurso, Estado, Intentos, Usuario, FechaCreacion, FechaModificacion)
    VALUES (@p0, @p1, @p2, 'EnCurso', 0, @p3, GETDATE(), GETDATE());
END TRY
BEGIN CATCH
    IF ERROR_NUMBER() NOT IN (2601, 2627) THROW;
END CATCH;
UPDATE dbo.EventosCursoACupon
SET ProcesandoDesde = GETDATE()
WHERE InscripcionId = @p0 AND Estado <> 'Hecho' AND (ProcesandoDesde IS NULL OR ProcesandoDesde < DATEADD(minute, -15, GETDATE()));
SELECT @@ROWCOUNT;";

        internal const string SQL_SOLTAR = "UPDATE dbo.EventosCursoACupon SET ProcesandoDesde = NULL WHERE InscripcionId = @p0";

        internal const string SQL_GUARDAR = @"
UPDATE dbo.EventosCursoACupon
SET Estado = @p1, EmpresaRectificativa = @p2, PedidoRectificativa = @p3, FacturaRectificativa = @p4, EmpresaFacturaCupon = @p5,
    FacturaCupon = @p6, BaseCupon = @p7, IvaCupon = @p8, RecargoCupon = @p9, TotalCupon = @p10, EstadoLiquidacion = @p11,
    NumOrdenRectificativa = @p12, NumOrdenFacturaCupon = @p13, Mensaje = @p14, Intentos = @p15, Usuario = @p16, FechaModificacion = GETDATE()
WHERE InscripcionId = @p0";

        // El pedido del cupón y su número en la fila, en la misma transacción (dos procesos a la vez: solo uno lo apunta)
        internal const string SQL_APUNTAR_PEDIDO = @"
UPDATE dbo.EventosCursoACupon SET PedidoCupon = @p1, EmpresaFacturaCupon = @p2, FechaModificacion = GETDATE()
WHERE InscripcionId = @p0 AND PedidoCupon IS NULL";

        // Hecho y el rastro, juntos
        internal const string SQL_TERMINAR = @"
SET NOCOUNT ON;
SET XACT_ABORT ON;
BEGIN TRANSACTION;
UPDATE dbo.EventosCursoACupon
SET Estado = 'Hecho', EstadoLiquidacion = @p1, NumOrdenRectificativa = @p2, NumOrdenFacturaCupon = @p3, Mensaje = @p4, Usuario = @p5,
    FechaModificacion = GETDATE()
WHERE InscripcionId = @p0;
INSERT INTO dbo.Modificaciones (Tabla, Anterior, Nuevo, Usuario) VALUES (@p6, @p7, @p8, @p5);
COMMIT TRANSACTION;";

        private readonly NVEntities db;
        private readonly Func<NVEntities> nuevoContexto;
        private readonly IFacturadorPedidoCurso facturador;
        private readonly Func<IServicioPedidosVenta> servicioPedidos;
        private readonly IContabilidadService contabilidad;

        public PasosCursoACupon(NVEntities db, Func<NVEntities> nuevoContexto = null, IFacturadorPedidoCurso facturador = null,
            Func<IServicioPedidosVenta> servicioPedidos = null, IContabilidadService contabilidad = null)
        {
            this.db = db;
            this.nuevoContexto = nuevoContexto ?? (() => new NVEntities());
            this.facturador = facturador ?? new FacturadorPedidoCurso();
            this.servicioPedidos = servicioPedidos ?? (() => new ServicioPedidosVenta());
            this.contabilidad = contabilidad ?? new ContabilidadService();
        }

        public async Task<bool> Reclamar(int inscripcionId, string empresa, string facturaCurso, string usuario) =>
            (await db.Database.SqlQuery<int>(SQL_RECLAMAR,
                new SqlParameter("@p0", inscripcionId),
                new SqlParameter("@p1", empresa ?? Constantes.Empresas.EMPRESA_POR_DEFECTO),
                new SqlParameter("@p2", (object)facturaCurso ?? DBNull.Value),
                new SqlParameter("@p3", RepositorioFacturacionCursos.Usuario(usuario))).ToListAsync().ConfigureAwait(false)).FirstOrDefault() > 0;

        public async Task Soltar(int inscripcionId) =>
            _ = await db.Database.ExecuteSqlCommandAsync(SQL_SOLTAR, new SqlParameter("@p0", inscripcionId)).ConfigureAwait(false);

        public async Task Guardar(CursoACuponFila fila) =>
            _ = await db.Database.ExecuteSqlCommandAsync(SQL_GUARDAR,
                new SqlParameter("@p0", fila.InscripcionId),
                new SqlParameter("@p1", fila.Estado ?? EstadosCursoACupon.EN_CURSO),
                Nulable("@p2", fila.EmpresaRectificativa),
                Nulable("@p3", fila.PedidoRectificativa),
                Nulable("@p4", fila.FacturaRectificativa),
                Nulable("@p5", fila.EmpresaFacturaCupon),
                Nulable("@p6", fila.FacturaCupon),
                Nulable("@p7", fila.BaseCupon),
                Nulable("@p8", fila.IvaCupon),
                Nulable("@p9", fila.RecargoCupon),
                Nulable("@p10", fila.TotalCupon),
                Nulable("@p11", fila.EstadoLiquidacion),
                Nulable("@p12", fila.NumOrdenRectificativa),
                Nulable("@p13", fila.NumOrdenFacturaCupon),
                Nulable("@p14", fila.Mensaje),
                new SqlParameter("@p15", fila.Intentos),
                new SqlParameter("@p16", RepositorioFacturacionCursos.Usuario(fila.Usuario))).ConfigureAwait(false);

        public async Task<RectificativaCursoACupon> RectificativaYaHecha(DatosCursoACupon d)
        {
            string empresa = d.FacturaCurso.Empresa;
            string numero = d.FacturaCurso.Numero;
            int? linea = d.FacturaCurso.LineaPedido;
            string rectificativa = (await db.LinFacturaVtaRectificaciones
                    .Where(r => r.Empresa == empresa && r.FacturaOriginalNumero.Trim() == numero)
                    .Select(r => new { r.NumeroFactura, r.FacturaOriginalLinea }).ToListAsync().ConfigureAwait(false))
                .Where(r => linea == null || r.FacturaOriginalLinea == linea.Value)
                .Select(r => r.NumeroFactura?.Trim()).FirstOrDefault(r => !string.IsNullOrEmpty(r));
            if (rectificativa == null)
            {
                return null;
            }
            int? pedido = await db.LinPedidoVtas.Where(l => l.Empresa == empresa && l.Nº_Factura == rectificativa)
                .Select(l => (int?)l.Número).FirstOrDefaultAsync().ConfigureAwait(false);
            return new RectificativaCursoACupon { Empresa = empresa, Pedido = pedido, Factura = rectificativa };
        }

        public async Task<int?> PedidoRectificativaAMedias(DatosCursoACupon d)
        {
            string empresa = d.FacturaCurso.Empresa;
            string cliente = d.FacturaCurso.Cliente;
            string marca = ReglasCursoACupon.MarcaPedido(d.Inscripcion.Id);
            List<int> pedidos = await db.CabPedidoVtas
                .Where(p => p.Empresa == empresa && p.Nº_Cliente == cliente && p.Comentarios.Contains(marca))
                .Select(p => p.Número).ToListAsync().ConfigureAwait(false);
            if (!pedidos.Any())
            {
                return null;
            }
            // Solo el de la rectificativa: cantidades en negativo y sin facturar
            return await db.LinPedidoVtas
                .Where(l => l.Empresa == empresa && pedidos.Contains(l.Número) && l.Cantidad < 0 && l.Estado < Constantes.EstadosLineaVenta.FACTURA)
                .Select(l => (int?)l.Número).FirstOrDefaultAsync().ConfigureAwait(false);
        }

        public async Task<RectificativaCursoACupon> HacerRectificativa(DatosCursoACupon d, string usuario)
        {
            FacturaCursoLeida f = d.FacturaCurso;
            var request = new CopiarFacturaRequest
            {
                Empresa = f.Empresa,
                Cliente = f.Cliente,
                NumeroFactura = f.Numero,
                InvertirCantidades = true,
                CrearAlbaranYFactura = true,
                // Carlos 02/12/26: aunque el cliente sea de fin de mes, la rectificativa sale hoy (como la factura del cupón); la ficha no se toca
                ForzarPeriodoNormal = true,
                MantenerCondicionesOriginales = true,
                UsarVendedorFacturaOriginal = true,
                Comentarios = ReglasCursoACupon.MarcaPedido(d.Inscripcion.Id) +
                    " Se abona el curso porque la clienta pasa a tener el cupón facturado con IVA (factura en NV).",
                Lineas = f.LineaPedido.HasValue
                    ? new List<LineaACopiarDTO> { new LineaACopiarDTO { NumeroOrden = f.LineaPedido.Value, Pedido = f.Pedido } }
                    : null
            };
            using (NVEntities contexto = nuevoContexto())
            {
                contexto.Configuration.LazyLoadingEnabled = false;
                contexto.Configuration.ProxyCreationEnabled = false;
                // Como POST api/PedidosVenta/CopiarFactura: el mismo gestor, con los servicios sobre su contexto
                var gestor = new GestorCopiaPedidos(contexto, servicioPedidos(), new ServicioAlbaranesVenta(contexto), new ServicioFacturas(contexto));
                CopiarFacturaResponse respuesta = await gestor.CopiarFactura(request, usuario).ConfigureAwait(false);
                if (respuesta == null || !respuesta.Exitoso)
                {
                    throw new InvalidOperationException($"La rectificativa de {f.Numero} no se ha hecho: {respuesta?.Mensaje}");
                }
                string factura = respuesta.NumeroFactura?.Trim();
                if (string.IsNullOrEmpty(factura) || factura == Constantes.Pedidos.PERIODO_FACTURACION_FIN_DE_MES)
                {
                    throw new InvalidOperationException($"La rectificativa de {f.Numero} (pedido {respuesta.NumeroPedido}) no se ha facturado: {respuesta.Mensaje}");
                }
                return new RectificativaCursoACupon { Empresa = f.Empresa, Pedido = respuesta.NumeroPedido, Factura = factura };
            }
        }

        public async Task<int> CrearPedidoCupon(DatosCursoACupon d, CuponLeido cupon, CalculoFacturaCupon calculo, string usuario)
        {
            FacturaCursoLeida f = d.FacturaCurso;
            string empresa = f.Empresa;
            Cliente ficha = (await db.Clientes.Where(c => c.Empresa == empresa && c.Nº_Cliente == f.Cliente).ToListAsync().ConfigureAwait(false))
                .FirstOrDefault(c => c.Contacto?.Trim() == f.Contacto)
                ?? throw new InvalidOperationException($"No existe el cliente {f.Cliente}/{f.Contacto}.");
            IServicioPedidosVenta servicio = servicioPedidos();
            PlazoPago plazo = servicio.LeerPlazosPago(empresa, Constantes.PlazosPago.CONTADO)
                ?? throw new InvalidOperationException($"No existen los plazos de pago {Constantes.PlazosPago.CONTADO}.");
            DateTime hoy = DateTime.Today;
            string usuarioPedido = Truncar(usuario, 30);
            string almacen = string.IsNullOrWhiteSpace(f.Almacen) ? Constantes.Almacenes.ALGETE : f.Almacen;
            int numero = db.TomarSiguienteNumeroPedido();

            var cabecera = new CabPedidoVta
            {
                Empresa = empresa,
                Número = numero,
                Nº_Cliente = ficha.Nº_Cliente,
                Contacto = ficha.Contacto,
                Fecha = hoy,
                // Contado y la forma de pago del curso (transferencia, tarjeta o efectivo): un efecto que se liquida al momento
                Forma_Pago = string.IsNullOrWhiteSpace(f.FormaPago) ? Constantes.FormasPago.TRANSFERENCIA : f.FormaPago,
                PlazosPago = Constantes.PlazosPago.CONTADO,
                Primer_Vencimiento = hoy,
                IVA = ficha.IVA,
                Vendedor = ficha.Vendedor,
                // Aunque el cliente sea de fin de mes, esta factura sale ya
                Periodo_Facturacion = Constantes.Pedidos.PERIODO_FACTURACION_NORMAL,
                Ruta = ficha.Ruta,
                // NV a mano: nunca CV (SerieSegunLineas no se llama: el producto del cupón no es un curso)
                Serie = Constantes.Series.SERIE_POR_DEFECTO,
                CCC = null,
                Origen = empresa,
                ContactoCobro = ficha.ContactoCobro,
                MantenerJunto = true,
                ServirJunto = true,
                ModoServicio = Constantes.Pedidos.ModosServicio.TODO_JUNTO,
                SuPedido = f.SuPedido,
                Comentarios = ReglasCursoACupon.ComentarioPedidoCupon(d.Evento, cupon?.Codigo, f.Numero, d.Inscripcion.Id),
                Usuario = usuarioPedido
            };

            // VÍA ACOTADA: el pedido se crea aquí directamente (como el del curso, CreadorPedidoCurso), NO por POST/PUT de PedidosVenta, así
            // que la línea positiva del producto del cupón no pasa por ServicioCanjeCupones (uno por pedido, mínimo, reservar): no es un
            // canje, es la venta del cupón. Se factura al momento: nunca llega al picking ni a un PUT.
            var gestor = new GestorPedidosVenta(servicio);
            LinPedidoVta linea = gestor.CrearLineaVta(new LineaPedidoVentaDTO
            {
                tipoLinea = Constantes.TiposLineaVenta.PRODUCTO,
                Producto = ReglasCupon.ProductoCupon,
                Cantidad = 1,
                PrecioUnitario = calculo.Base,
                AplicarDescuento = false,
                DescuentoLinea = 0,
                DescuentoProducto = 0,
                texto = ReglasCursoACupon.TextoLinea(cupon?.Codigo, f.Numero),
                estado = Constantes.EstadosLineaVenta.EN_CURSO,
                fechaEntrega = hoy,
                almacen = almacen,
                delegacion = string.IsNullOrWhiteSpace(f.Delegacion) ? almacen : f.Delegacion,
                formaVenta = string.IsNullOrWhiteSpace(f.FormaVenta) ? InterruptoresEventos.FormaVentaCurso : f.FormaVenta,
                usuario = usuarioPedido,
                vistoBueno = true
            }, numero, empresa, cabecera.IVA, plazo, ficha.Nº_Cliente, ficha.Contacto, ficha.Ruta, ficha.Vendedor, null);
            // Lo que vale el cupón, sin descuentos ni pronto pago (la factura tiene que cuadrar con la rectificativa)
            linea.DescuentoCliente = 0;
            linea.DescuentoPP = 0;
            linea.Descuento = 0;
            linea.Aplicar_Dto = false;
            linea.Fecha_Entrega = hoy;
            linea.Texto = ReglasCursoACupon.TextoLinea(cupon?.Codigo, f.Numero);
            gestor.CalcularImportesLinea(linea, cabecera.IVA);

            using (DbContextTransaction transaccion = db.Database.BeginTransaction())
            {
                try
                {
                    int apuntado = await db.Database.ExecuteSqlCommandAsync(SQL_APUNTAR_PEDIDO,
                        new SqlParameter("@p0", d.Inscripcion.Id), new SqlParameter("@p1", numero), new SqlParameter("@p2", empresa)).ConfigureAwait(false);
                    if (apuntado == 0)
                    {
                        throw new InvalidOperationException($"La inscripción {d.Inscripcion.Id} ya tiene pedido del cupón (lo ha creado otro proceso).");
                    }
                    _ = db.CabPedidoVtas.Add(cabecera);
                    _ = db.LinPedidoVtas.Add(linea);
                    _ = await db.SaveChangesAsync().ConfigureAwait(false);
                    transaccion.Commit();
                }
                catch
                {
                    transaccion.Rollback();
                    foreach (DbEntityEntry entrada in db.ChangeTracker.Entries().Where(e => e.Entity == cabecera || e.Entity == linea).ToList())
                    {
                        entrada.State = EntityState.Detached;
                    }
                    _ = Controllers.PedidosVentaController.DevolverNumeroPedidoNoGuardado(db, numero, true);
                    throw;
                }
            }
            return numero;
        }

        public Task<FacturaCursoCreada> Facturar(string empresa, int pedido, string usuario) => facturador.Facturar(empresa, pedido, usuario);

        public async Task<LiquidacionCursoACuponResultado> Liquidar(DatosCursoACupon d, CursoACuponFila fila, string usuario)
        {
            string cliente = d.FacturaCurso.Cliente;
            string empresaRect = fila.EmpresaRectificativa?.Trim();
            string empresaCupon = fila.EmpresaFacturaCupon?.Trim();
            if (!string.Equals(empresaRect, empresaCupon, StringComparison.OrdinalIgnoreCase))
            {
                return new LiquidacionCursoACuponResultado
                {
                    Estado = LiquidacionCursoACupon.SIN_LIQUIDAR,
                    Mensaje = $"La rectificativa {fila.FacturaRectificativa} es de la empresa {empresaRect} y la factura del cupón {fila.FacturaCupon} de " +
                        $"la {empresaCupon}: no se pueden liquidar entre sí. Hágalo a mano."
                };
            }
            string rect = fila.FacturaRectificativa?.Trim();
            string nv = fila.FacturaCupon?.Trim();
            int? efectoRect = await db.ExtractosCliente
                .Where(e => e.Empresa == empresaRect && e.Número == cliente && e.Nº_Documento == rect
                    && e.TipoApunte == Constantes.TiposExtractoCliente.CARTERA && e.ImportePdte < 0)
                .OrderBy(e => e.Nº_Orden).Select(e => (int?)e.Nº_Orden).FirstOrDefaultAsync().ConfigureAwait(false);
            int? efectoNv = await db.ExtractosCliente
                .Where(e => e.Empresa == empresaCupon && e.Número == cliente && e.Nº_Documento == nv
                    && e.TipoApunte == Constantes.TiposExtractoCliente.CARTERA && e.ImportePdte > 0)
                .OrderBy(e => e.Nº_Orden).Select(e => (int?)e.Nº_Orden).FirstOrDefaultAsync().ConfigureAwait(false);
            if (efectoRect == null || efectoNv == null)
            {
                return new LiquidacionCursoACuponResultado
                {
                    Estado = LiquidacionCursoACupon.SIN_LIQUIDAR,
                    NumOrdenRectificativa = efectoRect,
                    NumOrdenFacturaCupon = efectoNv,
                    Mensaje = $"No se encuentra en el extracto {(efectoRect == null ? $"el efecto pendiente de la rectificativa {rect}" : "")}" +
                        $"{(efectoRect == null && efectoNv == null ? " ni " : "")}{(efectoNv == null ? $"el efecto pendiente de la factura {nv}" : "")}: " +
                        "liquide a mano la una contra la otra."
                };
            }
            // Origen el de la rectificativa (a favor de la clienta), destino el de la factura del cupón, como la señal contra el curso
            ResultadoLiquidacionEfectos resultado = await new ServicioLiquidarEfectos(db)
                .Liquidar(empresaRect, efectoRect.Value, efectoNv.Value, Truncar(usuario, 30)).ConfigureAwait(false);
            if (!resultado.Exito)
            {
                // Se reintenta al volver a pulsar (las dos facturas ya están apuntadas)
                throw new InvalidOperationException($"No se ha podido liquidar la rectificativa {rect} contra la factura {nv}: " +
                    string.Join(" ", resultado.Errores));
            }
            return new LiquidacionCursoACuponResultado
            {
                Estado = LiquidacionCursoACupon.LIQUIDADA,
                NumOrdenRectificativa = efectoRect,
                NumOrdenFacturaCupon = efectoNv,
                Mensaje = resultado.ImportePdteOrigen != 0 || resultado.ImportePdteDestino != 0
                    ? $"Liquidadas; queda pendiente {ReglasCursoACupon.Euros(resultado.ImportePdteOrigen + resultado.ImportePdteDestino)} € (céntimo del IVA)."
                    : null
            };
        }

        /// <summary>
        /// Carlos 02/12/26: el céntimo, como redondeo (<see cref="ReglasCursoACupon.LineasRegularizacion"/>). Lee el efecto que lo tiene
        /// (el de la rectificativa si queda a favor de la clienta, el de la factura del cupón si quedaría a cobrarle) y contabiliza las
        /// dos líneas con <see cref="IContabilidadService.CrearLineasYContabilizarDiario(List{PreContabilidad})"/>, que abre SU contexto
        /// y SU transacción: aquí no hay ninguna abierta.
        /// </summary>
        public async Task<RegularizacionCursoACupon> Regularizar(DatosCursoACupon d, CursoACuponFila fila, decimal diferencia, string usuario)
        {
            bool enLaRectificativa = diferencia < 0;
            int? numOrden = enLaRectificativa ? fila.NumOrdenRectificativa : fila.NumOrdenFacturaCupon;
            string empresa = (enLaRectificativa ? fila.EmpresaRectificativa : fila.EmpresaFacturaCupon)?.Trim();
            EfectoPendienteCursoACupon efecto = null;
            if (numOrden.HasValue)
            {
                int orden = numOrden.Value;
                efecto = await db.ExtractosCliente.Where(e => e.Empresa == empresa && e.Nº_Orden == orden)
                    .Select(e => new EfectoPendienteCursoACupon
                    {
                        Empresa = e.Empresa,
                        NumOrden = e.Nº_Orden,
                        Cliente = e.Número,
                        Contacto = e.Contacto,
                        Documento = e.Nº_Documento,
                        Efecto = e.Efecto,
                        ImportePdte = e.ImportePdte,
                        Delegacion = e.Delegación,
                        FormaVenta = e.FormaVenta,
                        FormaPago = e.FormaPago,
                        Vendedor = e.Vendedor,
                        Ruta = e.Ruta
                    }).FirstOrDefaultAsync().ConfigureAwait(false);
            }
            RegularizacionCursoACupon antes = ReglasCursoACupon.AntesDeRegularizar(efecto, diferencia);
            if (antes != null)
            {
                return antes;
            }
            string concepto = ReglasCursoACupon.ConceptoRegularizacion(fila.FacturaRectificativa, fila.FacturaCupon);
            List<PreContabilidad> lineas = ReglasCursoACupon.LineasRegularizacion(efecto, concepto, Truncar(usuario, 30), DateTime.Today, DateTime.Now);
            int asiento = await contabilidad.CrearLineasYContabilizarDiario(lineas).ConfigureAwait(false);
            if (asiento <= 0)
            {
                throw new InvalidOperationException($"prdContabilizar no ha dado asiento para el redondeo de {fila.FacturaRectificativa} / {fila.FacturaCupon}.");
            }
            string cuenta = ReglasCursoACupon.CuentaRegularizacion(diferencia);
            return new RegularizacionCursoACupon
            {
                Hecha = true,
                Importe = Math.Abs(diferencia),
                Cuenta = cuenta,
                Asiento = asiento,
                Mensaje = ReglasCursoACupon.MensajeRegularizado(diferencia, cuenta, asiento)
            };
        }

        public async Task Terminar(CursoACuponFila fila, string rastroAnterior, string rastroNuevo, string usuario) =>
            _ = await db.Database.ExecuteSqlCommandAsync(SQL_TERMINAR,
                new SqlParameter("@p0", fila.InscripcionId),
                Nulable("@p1", fila.EstadoLiquidacion),
                Nulable("@p2", fila.NumOrdenRectificativa),
                Nulable("@p3", fila.NumOrdenFacturaCupon),
                Nulable("@p4", fila.Mensaje),
                new SqlParameter("@p5", RepositorioFacturacionCursos.Usuario(usuario)),
                new SqlParameter("@p6", ReglasCursoACupon.TABLA_RASTRO),
                Nulable("@p7", rastroAnterior),
                Nulable("@p8", rastroNuevo)).ConfigureAwait(false);

        private static SqlParameter Nulable(string nombre, object valor) => new SqlParameter(nombre, valor ?? DBNull.Value);

        private static string Truncar(string texto, int max) =>
            string.IsNullOrEmpty(texto) ? texto : texto.Length > max ? texto.Substring(0, max) : texto;
    }
}
