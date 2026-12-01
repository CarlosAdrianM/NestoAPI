using NestoAPI.Infraestructure.ChequesRegalo;
using NestoAPI.Infraestructure.Vendedores;
using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Entity;
using System.Data.SqlClient;
using System.Linq;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.Cupones
{
    /// <summary>
    /// Sugerencia 1539 (01/12/26): un cupón con su dueño (el vendedor de estética de la ficha: Clientes.Vendedor del contacto del
    /// cupón o, sin él, del principal; la misma regla que el aviso de cupón adelantado sin asistir) y lo que hace falta para
    /// llamarle. Calca <see cref="ChequeRegaloVendedorFila"/>.
    /// </summary>
    public class CuponVendedorFila : CuponLeido
    {
        /// <summary>Eventos.Fecha (null en los manuales).</summary>
        public DateTime? FechaEvento { get; set; }
        /// <summary>El contacto de la ficha que se ha usado (el del cupón o el principal).</summary>
        public string ContactoFicha { get; set; }
        public string Vendedor { get; set; }
        public string NombreVendedor { get; set; }
        public string Nombre { get; set; }
        public string Direccion { get; set; }
        public string CodigoPostal { get; set; }
        public string Poblacion { get; set; }
        public string Provincia { get; set; }
        public string Telefono { get; set; }
        public string PersonaContacto { get; set; }
        /// <summary>Último rapport T/V/W en el que se habló con el cliente (Estado 0).</summary>
        public DateTime? UltimoContacto { get; set; }
        /// <summary>Último rapport T/V/W en el que no contestó (Estado 1).</summary>
        public DateTime? UltimoIntento { get; set; }
    }

    /// <summary>Sugerencia 1539: en qué casilla del resumen cae un cupón.</summary>
    public static class ClasesEstadisticaCupon
    {
        /// <summary>Emitido: el evento no ha llegado y todavía no se puede usar (cuenta en Pendientes y en AunNoValen).</summary>
        public const string AUN_NO_VALE = "AunNoVale";
        /// <summary>Activo: se puede usar ya y no caduca hasta su Caducidad.</summary>
        public const string PENDIENTE = "Pendiente";
        /// <summary>Usado en un pedido cuya línea del cupón aún no está en albarán ni factura.</summary>
        public const string EN_PEDIDO = "EnPedido";
        /// <summary>Usado y ya servido (línea en albarán/factura, con factura de uso, o gastado en la tienda PrestaShop).</summary>
        public const string SERVIDO = "Servido";
        public const string CADUCADO = "Caducado";
        public const string ANULADO = "Anulado";
    }

    /// <summary>Los cupones de un vendedor (o el total). Emitidos = Usados + Pendientes + Caducados (los anulados aparte).</summary>
    public class ResumenCuponesVendedorDTO
    {
        public string Vendedor { get; set; }
        public string Nombre { get; set; }
        public int Emitidos { get; set; }
        /// <summary>EnPedido + Servidos.</summary>
        public int Usados { get; set; }
        public int EnPedido { get; set; }
        public int Servidos { get; set; }
        /// <summary>Sin usar y sin caducar (incluye los que aún no se pueden usar, <see cref="AunNoValen"/>).</summary>
        public int Pendientes { get; set; }
        public int AunNoValen { get; set; }
        public int Caducados { get; set; }
        public int Anulados { get; set; }
        /// <summary>Suma del importe (IVA incluido) de los <see cref="Pendientes"/>.</summary>
        public decimal ImportePendiente { get; set; }
    }

    /// <summary>GET api/Cupones/Resumen.</summary>
    public class ResumenCuponesDTO
    {
        /// <summary>Los filtros con los que se ha hecho (null = sin filtro).</summary>
        public DateTime? Desde { get; set; }
        public string Origen { get; set; }
        public List<ResumenCuponesVendedorDTO> Vendedores { get; set; } = new List<ResumenCuponesVendedorDTO>();
        public ResumenCuponesVendedorDTO Total { get; set; }
    }

    /// <summary>GET api/Cupones/Pendientes: un cupón, con el cliente para llamarle.</summary>
    public class CuponPendienteDTO
    {
        public int Id { get; set; }
        public string Codigo { get; set; }
        public string Empresa { get; set; }
        public string Cliente { get; set; }
        public string Contacto { get; set; }
        public string Nombre { get; set; }
        public string PersonaContacto { get; set; }
        public string Direccion { get; set; }
        public string CodigoPostal { get; set; }
        public string Poblacion { get; set; }
        public string Provincia { get; set; }
        /// <summary>Tal cual la ficha: puede llevar varios separados por «/».</summary>
        public string Telefono { get; set; }
        public string Vendedor { get; set; }
        public string NombreVendedor { get; set; }
        /// <summary>Una de <see cref="ClasesEstadisticaCupon"/>: Pendiente, AunNoVale (y, con todos=true, EnPedido, Servido, Caducado, Anulado).</summary>
        public string Estado { get; set; }
        /// <summary>Se puede usar ya (Estado Pendiente).</summary>
        public bool SePuedeUsar { get; set; }
        /// <summary>Todavía no vale (el evento no ha pasado): vale desde <see cref="ValidoDesde"/>.</summary>
        public bool AunNoVale { get; set; }
        /// <summary>IVA incluido.</summary>
        public decimal Importe { get; set; }
        /// <summary>El de hoy (<see cref="ReglasCupon.PedidoMinimo(CuponLeido)"/>: nunca menos que el propio cupón).</summary>
        public decimal PedidoMinimo { get; set; }
        /// <summary>Evento o Manual.</summary>
        public string Origen { get; set; }
        public int? EventoId { get; set; }
        public string Evento { get; set; }
        public DateTime? FechaEvento { get; set; }
        public DateTime ValidoDesde { get; set; }
        public DateTime Caducidad { get; set; }
        /// <summary>Días que faltan para la caducidad (0 = hoy es el último día). 0 en los que no están pendientes.</summary>
        public int DiasParaCaducar { get; set; }
        /// <summary>De evento y vale desde antes del día del evento (POST api/Cupones/{codigo}/Adelantar).</summary>
        public bool Adelantado { get; set; }
        public DateTime FechaEmision { get; set; }
        public int? UsadoEnPedido { get; set; }
        public DateTime? FechaUltimoContacto { get; set; }
        public int? DiasDesdeUltimoContacto { get; set; }
        public DateTime? FechaUltimoIntento { get; set; }
    }

    public interface IRepositorioEstadisticaCupones
    {
        /// <param name="desde">Solo los emitidos desde ese día (null = todos).</param>
        /// <param name="origen">Evento o Manual (null = los dos).</param>
        Task<List<CuponVendedorFila>> LeerCupones(string empresa, DateTime? desde, string origen);
    }

    /// <summary>
    /// Sugerencia 1539: las reglas del resumen de cupones por vendedor, sin base de datos. El estado lo decide
    /// <see cref="ReglasCupon.EstadoEfectivo"/> (no se reescribe aquí); esto solo lo reparte en las casillas del resumen.
    /// </summary>
    public static class ReglasEstadisticaCupones
    {
        public const string SIN_VENDEDOR = ReglasEstadisticaChequesRegalo.SIN_VENDEDOR;

        public static string Vendedor(string vendedor) => ReglasEstadisticaChequesRegalo.Vendedor(vendedor);

        /// <summary>
        /// Emitido → AunNoVale; Activo → Pendiente; Usado → EnPedido si está en un pedido de Nesto con la línea sin servir y sin
        /// factura de uso, si no Servido (también el gastado en la tienda PrestaShop sin pedido de Nesto); Caducado; Anulado.
        /// </summary>
        public static string Clasificar(CuponLeido cupon, DateTime hoy)
        {
            switch (ReglasCupon.EstadoEfectivo(cupon, hoy))
            {
                case EstadosCupon.EMITIDO:
                    return ClasesEstadisticaCupon.AUN_NO_VALE;
                case EstadosCupon.ACTIVO:
                    return ClasesEstadisticaCupon.PENDIENTE;
                case EstadosCupon.USADO:
                    return cupon.UsadoEnPedido.HasValue && !cupon.LineaUsoServida && string.IsNullOrWhiteSpace(cupon.FacturaUso)
                        ? ClasesEstadisticaCupon.EN_PEDIDO
                        : ClasesEstadisticaCupon.SERVIDO;
                case EstadosCupon.CADUCADO:
                    return ClasesEstadisticaCupon.CADUCADO;
                default:
                    return ClasesEstadisticaCupon.ANULADO;
            }
        }

        public static bool EsPendiente(string clase) => clase == ClasesEstadisticaCupon.PENDIENTE || clase == ClasesEstadisticaCupon.AUN_NO_VALE;

        /// <summary>De evento y vale desde antes del día del evento: se adelantó por excepción (#885).</summary>
        public static bool Adelantado(CuponVendedorFila c) =>
            c != null && string.Equals(c.Origen?.Trim(), OrigenesCupon.EVENTO, StringComparison.OrdinalIgnoreCase)
            && c.FechaEvento.HasValue && c.ValidoDesde.Date < c.FechaEvento.Value.Date;

        /// <summary>
        /// Una fila por vendedor, como el de los cheques (<see cref="ReglasEstadisticaChequesRegalo.Resumir"/>): con
        /// <paramref name="visibles"/> solo cuentan los de esos vendedores y salen todos aunque no tengan ninguno; sin ellos
        /// (Dirección), los de todos, con «(sin vendedor)» si algún cliente no tiene. Ordenadas por nombre; el total suma las filas.
        /// </summary>
        public static ResumenCuponesDTO Resumir(IEnumerable<CuponVendedorFila> cupones, IList<VendedorVisibleDTO> visibles, DateTime hoy,
            DateTime? desde = null, string origen = null)
        {
            var filas = new Dictionary<string, ResumenCuponesVendedorDTO>(StringComparer.OrdinalIgnoreCase);
            ResumenCuponesVendedorDTO Fila(string vendedor, string nombre)
            {
                if (filas.TryGetValue(vendedor, out ResumenCuponesVendedorDTO fila))
                {
                    if (fila.Nombre == fila.Vendedor && !string.IsNullOrWhiteSpace(nombre))
                    {
                        fila.Nombre = nombre.Trim();
                    }
                }
                else
                {
                    fila = new ResumenCuponesVendedorDTO
                    {
                        Vendedor = vendedor,
                        Nombre = vendedor == SIN_VENDEDOR ? "(sin vendedor)" : string.IsNullOrWhiteSpace(nombre) ? vendedor : nombre.Trim()
                    };
                    filas[vendedor] = fila;
                }
                return fila;
            }

            HashSet<string> permitidos = null;
            if (visibles != null)
            {
                permitidos = new HashSet<string>(visibles.Select(v => Vendedor(v.Vendedor)), StringComparer.OrdinalIgnoreCase);
                foreach (VendedorVisibleDTO v in visibles)
                {
                    _ = Fila(Vendedor(v.Vendedor), v.Nombre);
                }
            }

            foreach (CuponVendedorFila cupon in cupones ?? Enumerable.Empty<CuponVendedorFila>())
            {
                string vendedor = Vendedor(cupon.Vendedor);
                if (permitidos != null && !permitidos.Contains(vendedor))
                {
                    continue;
                }
                Sumar(Fila(vendedor, cupon.NombreVendedor), Clasificar(cupon, hoy), cupon.Importe);
            }

            List<ResumenCuponesVendedorDTO> ordenadas = filas.Values
                .OrderBy(f => f.Vendedor == SIN_VENDEDOR ? 1 : 0)
                .ThenBy(f => f.Nombre, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(f => f.Vendedor, StringComparer.OrdinalIgnoreCase)
                .ToList();
            return new ResumenCuponesDTO
            {
                Desde = desde?.Date,
                Origen = string.IsNullOrWhiteSpace(origen) ? null : origen.Trim(),
                Vendedores = ordenadas,
                Total = new ResumenCuponesVendedorDTO
                {
                    Vendedor = null,
                    Nombre = "Total",
                    Emitidos = ordenadas.Sum(f => f.Emitidos),
                    Usados = ordenadas.Sum(f => f.Usados),
                    EnPedido = ordenadas.Sum(f => f.EnPedido),
                    Servidos = ordenadas.Sum(f => f.Servidos),
                    Pendientes = ordenadas.Sum(f => f.Pendientes),
                    AunNoValen = ordenadas.Sum(f => f.AunNoValen),
                    Caducados = ordenadas.Sum(f => f.Caducados),
                    Anulados = ordenadas.Sum(f => f.Anulados),
                    ImportePendiente = ordenadas.Sum(f => f.ImportePendiente)
                }
            };
        }

        private static void Sumar(ResumenCuponesVendedorDTO fila, string clase, decimal importe)
        {
            switch (clase)
            {
                case ClasesEstadisticaCupon.ANULADO:
                    fila.Anulados++;
                    return;
                case ClasesEstadisticaCupon.EN_PEDIDO:
                    fila.EnPedido++;
                    fila.Usados++;
                    break;
                case ClasesEstadisticaCupon.SERVIDO:
                    fila.Servidos++;
                    fila.Usados++;
                    break;
                case ClasesEstadisticaCupon.CADUCADO:
                    fila.Caducados++;
                    break;
                case ClasesEstadisticaCupon.AUN_NO_VALE:
                    fila.AunNoValen++;
                    fila.Pendientes++;
                    fila.ImportePendiente += importe;
                    break;
                default:
                    fila.Pendientes++;
                    fila.ImportePendiente += importe;
                    break;
            }
            fila.Emitidos++;
        }

        /// <summary>
        /// Los cupones sin usar (o todos, con <paramref name="todos"/>) de los vendedores permitidos (null = todos): el que caduca
        /// antes primero y, dentro, por vendedor y nombre del cliente. Los que aún no valen van con <see cref="CuponPendienteDTO.AunNoVale"/>.
        /// </summary>
        public static List<CuponPendienteDTO> Pendientes(IEnumerable<CuponVendedorFila> cupones, ISet<string> vendedores, bool todos, DateTime hoy)
        {
            return (cupones ?? Enumerable.Empty<CuponVendedorFila>())
                .Where(c => vendedores == null || vendedores.Contains(Vendedor(c.Vendedor)))
                .Select(c => new { Cupon = c, Clase = Clasificar(c, hoy) })
                .Where(x => todos || EsPendiente(x.Clase))
                .Select(x => ADTO(x.Cupon, x.Clase, hoy))
                .OrderBy(d => d.Caducidad)
                .ThenBy(d => d.NombreVendedor ?? d.Vendedor, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(d => d.Nombre, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(d => d.Codigo, StringComparer.Ordinal)
                .ToList();
        }

        internal static CuponPendienteDTO ADTO(CuponVendedorFila c, string clase, DateTime hoy) => new CuponPendienteDTO
        {
            Id = c.Id,
            Codigo = c.Codigo?.Trim(),
            Empresa = c.Empresa?.Trim(),
            Cliente = c.Cliente?.Trim(),
            Contacto = string.IsNullOrWhiteSpace(c.Contacto) ? c.ContactoFicha?.Trim() : c.Contacto.Trim(),
            Nombre = c.Nombre?.Trim(),
            PersonaContacto = c.PersonaContacto?.Trim(),
            Direccion = c.Direccion?.Trim(),
            CodigoPostal = c.CodigoPostal?.Trim(),
            Poblacion = c.Poblacion?.Trim(),
            Provincia = c.Provincia?.Trim(),
            Telefono = c.Telefono?.Trim(),
            Vendedor = c.Vendedor?.Trim(),
            NombreVendedor = c.NombreVendedor?.Trim(),
            Estado = clase,
            SePuedeUsar = clase == ClasesEstadisticaCupon.PENDIENTE,
            AunNoVale = clase == ClasesEstadisticaCupon.AUN_NO_VALE,
            Importe = c.Importe,
            PedidoMinimo = ReglasCupon.PedidoMinimo(c),
            Origen = c.Origen?.Trim(),
            EventoId = c.EventoId,
            Evento = c.Evento?.Trim(),
            FechaEvento = c.FechaEvento,
            ValidoDesde = c.ValidoDesde.Date,
            Caducidad = c.Caducidad.Date,
            DiasParaCaducar = EsPendiente(clase) ? ReglasEstadisticaChequesRegalo.DiasRestantes(c.Caducidad, hoy) : 0,
            Adelantado = Adelantado(c),
            FechaEmision = c.FechaEmision,
            UsadoEnPedido = clase == ClasesEstadisticaCupon.EN_PEDIDO || clase == ClasesEstadisticaCupon.SERVIDO ? c.UsadoEnPedido : null,
            FechaUltimoContacto = c.UltimoContacto,
            DiasDesdeUltimoContacto = c.UltimoContacto.HasValue ? (int?)(hoy.Date - c.UltimoContacto.Value.Date).Days : null,
            FechaUltimoIntento = c.UltimoIntento
        };
    }

    /// <summary>Sugerencia 1539: resumen por vendedor y lista de pendientes. Quién ve qué lo decide el controlador.</summary>
    public class ServicioEstadisticaCupones
    {
        private readonly IRepositorioEstadisticaCupones repositorio;

        public ServicioEstadisticaCupones(IRepositorioEstadisticaCupones repositorio)
        {
            this.repositorio = repositorio ?? throw new ArgumentNullException(nameof(repositorio));
        }

        /// <param name="visibles">Null = todos los vendedores (Dirección).</param>
        public async Task<ResumenCuponesDTO> LeerResumen(string empresa, IList<VendedorVisibleDTO> visibles, DateTime? desde, string origen, DateTime ahora)
        {
            List<CuponVendedorFila> cupones = await repositorio.LeerCupones(empresa, desde, origen).ConfigureAwait(false);
            return ReglasEstadisticaCupones.Resumir(cupones, visibles, ahora, desde, origen);
        }

        /// <param name="vendedores">Null = todos los vendedores (Dirección).</param>
        public async Task<List<CuponPendienteDTO>> LeerPendientes(string empresa, ISet<string> vendedores, bool todos, DateTime? desde, string origen,
            DateTime ahora)
        {
            List<CuponVendedorFila> cupones = await repositorio.LeerCupones(empresa, desde, origen).ConfigureAwait(false);
            return ReglasEstadisticaCupones.Pendientes(cupones, vendedores, todos, ahora);
        }
    }

    /// <summary>
    /// Sugerencia 1539: SQL directo (dbo.Cupones está fuera del EDMX), con las columnas de <see cref="RepositorioCupones.LISTA_COLUMNAS"/>
    /// (las mismas que lee el resto de cupones, tolerantes a PedidoMinimo y ReduceBasePortes) más la ficha del cliente, el vendedor y
    /// los rapports, como <see cref="RepositorioEstadisticaChequesRegalo.SQL_CHEQUES"/>. Una sola consulta; solo lectura. Sin la tabla, nada.
    /// </summary>
    public class RepositorioEstadisticaCupones : IRepositorioEstadisticaCupones
    {
        private readonly NVEntities db;

        public RepositorioEstadisticaCupones(NVEntities db)
        {
            this.db = db ?? throw new ArgumentNullException(nameof(db));
        }

        private const string COLUMNAS_EXTRA_VACIAS = @"CAST(NULL AS datetime) AS FechaEvento, CAST(NULL AS varchar(3)) AS ContactoFicha,
           CAST(NULL AS varchar(3)) AS Vendedor, CAST(NULL AS nvarchar(50)) AS NombreVendedor, CAST(NULL AS nvarchar(50)) AS Nombre,
           CAST(NULL AS nvarchar(50)) AS Direccion, CAST(NULL AS varchar(10)) AS CodigoPostal, CAST(NULL AS nvarchar(50)) AS Poblacion,
           CAST(NULL AS nvarchar(50)) AS Provincia, CAST(NULL AS nvarchar(50)) AS Telefono, CAST(NULL AS nvarchar(50)) AS PersonaContacto,
           CAST(NULL AS datetime) AS UltimoContacto, CAST(NULL AS datetime) AS UltimoIntento";

        // El dueño: Clientes.Vendedor (el de estética) del contacto del cupón o, sin él (o si ya no existe), del principal.
        // Los rapports, de cualquier contacto y desde 60 días antes de la emisión (como los cheques).
        internal const string SQL_CUPONES = @"
IF OBJECT_ID('dbo.Cupones') IS NULL
    SELECT v.*, " + COLUMNAS_EXTRA_VACIAS + @" FROM (" + RepositorioCupones.VACIO + @") v
ELSE
    SELECT " + RepositorioCupones.LISTA_COLUMNAS + @",
           CAST(e.Fecha AS datetime) AS FechaEvento,
           RTRIM(cl.Contacto) AS ContactoFicha, RTRIM(cl.Vendedor) AS Vendedor, RTRIM(vd.[Descripción]) AS NombreVendedor,
           RTRIM(cl.Nombre) AS Nombre, RTRIM(cl.[Dirección]) AS Direccion, RTRIM(cl.CodPostal) AS CodigoPostal,
           RTRIM(cl.[Población]) AS Poblacion, RTRIM(cl.Provincia) AS Provincia, RTRIM(cl.[Teléfono]) AS Telefono,
           (SELECT TOP 1 COALESCE(NULLIF(RTRIM(p.Saludo), ''), RTRIM(p.Nombre)) FROM dbo.PersonasContactoCliente p WITH (NOLOCK)
            WHERE p.Empresa = cl.Empresa AND p.[NºCliente] = cl.[Nº Cliente] AND p.Contacto = cl.Contacto AND p.Estado >= 0
                  AND (RTRIM(p.Saludo) <> '' OR RTRIM(p.Nombre) <> '') ORDER BY p.[Número]) AS PersonaContacto,
           s.UltimoContacto, s.UltimoIntento
    " + RepositorioCupones.ORIGEN + @"
         OUTER APPLY (SELECT TOP 1 x.Empresa, x.[Nº Cliente], x.Contacto, x.Vendedor, x.Nombre, x.[Dirección], x.CodPostal, x.[Población], x.Provincia, x.[Teléfono]
                      FROM dbo.Clientes x WITH (NOLOCK)
                      WHERE x.Empresa = c.Empresa AND x.[Nº Cliente] = c.Cliente
                      ORDER BY CASE WHEN x.Contacto = c.Contacto THEN 0 ELSE 1 END,
                               CASE WHEN x.ClientePrincipal = 1 THEN 0 ELSE 1 END, x.Contacto) cl
         LEFT JOIN dbo.Vendedores vd WITH (NOLOCK) ON vd.Empresa = c.Empresa AND vd.[Número] = cl.Vendedor
         OUTER APPLY (SELECT MAX(CASE WHEN sc.Estado = 0 THEN sc.Fecha END) AS UltimoContacto, MAX(CASE WHEN sc.Estado = 1 THEN sc.Fecha END) AS UltimoIntento
                      FROM dbo.SeguimientoCliente sc WITH (NOLOCK)
                      WHERE sc.[Número] = c.Cliente AND sc.Estado IN (0, 1) AND sc.Tipo IN ('T', 'V', 'W') AND sc.Fecha >= DATEADD(DAY, -60, c.FechaEmision)) s
    WHERE c.Empresa = @p0 AND (@desde IS NULL OR c.FechaEmision >= @desde) AND (@origen IS NULL OR c.Origen = @origen)";

        public async Task<List<CuponVendedorFila>> LeerCupones(string empresa, DateTime? desde, string origen)
            => await db.Database.SqlQuery<CuponVendedorFila>(SQL_CUPONES,
                new SqlParameter("@p0", string.IsNullOrWhiteSpace(empresa) ? Constantes.Empresas.EMPRESA_POR_DEFECTO : empresa.Trim()),
                new SqlParameter("@prod", ReglasCupon.ProductoCupon),
                new SqlParameter("@desde", SqlDbType.DateTime) { Value = desde.HasValue ? (object)desde.Value.Date : DBNull.Value },
                new SqlParameter("@origen", SqlDbType.VarChar, 10) { Value = string.IsNullOrWhiteSpace(origen) ? (object)DBNull.Value : origen.Trim() })
                .ToListAsync().ConfigureAwait(false);
    }
}
