using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Data.Entity;
using System.Linq;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.Sincronizacion.OfertasTienda
{
    /// <summary>NestoAPI#877: de dónde salen las ofertas y sus productos (sustituible en los tests).</summary>
    public interface IFuenteOfertasTienda
    {
        /// <summary>Todas las filas GENERALES (sin cliente) de OfertasPermitidas de la empresa, con Audiencia y AcumulaPrecioEspecial (0 sin columna).</summary>
        Task<List<FilaOfertaTienda>> LeerOfertas(string empresa);

        /// <summary>
        /// Los datos de la puerta de publicación de los productos de esas familias (sin nulos) y de esas referencias (con nulos, para
        /// poder decir por qué no entran), en UNA consulta.
        /// </summary>
        Task<List<ProductoOfertaTienda>> LeerProductos(string empresa, IReadOnlyCollection<string> familias, IReadOnlyCollection<string> referencias);
    }

    public class FuenteOfertasTiendaSql : IFuenteOfertasTienda
    {
        private readonly NVEntities db;

        public FuenteOfertasTiendaSql(NVEntities db)
        {
            this.db = db ?? throw new ArgumentNullException(nameof(db));
        }

        /// <summary>La consulta de las ofertas, con las dos marcas opcionales leídas solo si su columna existe.</summary>
        internal static string SqlOfertas(bool hayAudiencia, bool hayAcumula, bool hayDestinatarios = false) =>
            "SELECT RTRIM(Empresa) AS Empresa, NºOrden AS NOrden, RTRIM(Número) AS Numero, RTRIM(Familia) AS Familia, RTRIM(SubGrupo) AS SubGrupo, " +
            "RTRIM(FiltroProducto) AS FiltroProducto, CantidadConPrecio, CantidadRegalo, Denegar, " +
            "CAST(FechaDesde AS datetime) AS FechaDesde, CAST(FechaHasta AS datetime) AS FechaHasta, " +
            (hayAudiencia ? "Audiencia" : "CAST(0 AS tinyint)") + " AS Audiencia, " +
            // Ofertas para profesionales (16/12/26): el «Para quién» (NULL sin la columna). No viaja a la tienda: lo usa el marcado en bloque.
            (hayDestinatarios ? "Destinatarios" : "CAST(NULL AS tinyint)") + " AS Destinatarios, " +
            (hayAcumula ? "AcumulaPrecioEspecial" : "CAST(0 AS bit)") + " AS AcumulaPrecioEspecial, " +
            "FechaModificación AS FechaModificacion, RTRIM(Usuario) AS Usuario " +
            "FROM dbo.OfertasPermitidas WHERE Empresa = @p0 AND Cliente IS NULL AND (Número IS NOT NULL OR Familia IS NOT NULL)";

        public async Task<List<FilaOfertaTienda>> LeerOfertas(string empresa)
        {
            bool hayAudiencia = ColumnasOpcionales.Existen(db, RepositorioAudienciaOferta.TABLA, RepositorioAudienciaOferta.COLUMNA);
            bool hayAcumula = ColumnasOpcionales.Existen(db, ValidadoresPedido.OfertasQueAcumulanPrecioEspecial.TABLA,
                ValidadoresPedido.OfertasQueAcumulanPrecioEspecial.COLUMNA);
            bool hayDestinatarios = hayAudiencia && ColumnasOpcionales.Existen(db, RepositorioAudienciaOferta.TABLA, RepositorioAudienciaOferta.COLUMNA_DESTINATARIOS);
            return await db.Database.SqlQuery<FilaOfertaTienda>(SqlOfertas(hayAudiencia, hayAcumula, hayDestinatarios), empresa)
                .ToListAsync().ConfigureAwait(false);
        }

        public async Task<List<ProductoOfertaTienda>> LeerProductos(string empresa, IReadOnlyCollection<string> familias, IReadOnlyCollection<string> referencias)
        {
            List<string> fams = (familias ?? new List<string>()).Where(f => !string.IsNullOrWhiteSpace(f)).Select(f => f.Trim()).Distinct().ToList();
            List<string> refs = (referencias ?? new List<string>()).Where(r => !string.IsNullOrWhiteSpace(r)).Select(r => r.Trim()).Distinct().ToList();
            if (fams.Count == 0 && refs.Count == 0)
            {
                return new List<ProductoOfertaTienda>();
            }
            DateTime haceTresAnnos = DateTime.Today.AddYears(-3);

            // UNA consulta (EF la traduce a una sentencia con EXISTS por cada dato de la puerta, como PuertaPublicacionTienda.CargarDatos
            // hace producto a producto). El extracto solo se mira en los recambios de aparatología (APA/010).
            List<ProductoOfertaTienda> leidos = await db.Productos
                .Where(p => p.Empresa == empresa
                    && ((fams.Contains(p.Familia) && p.Estado >= 0) || refs.Contains(p.Número)))
                .Select(p => new ProductoOfertaTienda
                {
                    Numero = p.Número,
                    Nombre = p.Nombre,
                    Familia = p.Familia,
                    Grupo = p.Grupo,
                    SubGrupo = p.SubGrupo,
                    Estado = p.Estado,
                    Pvp = p.PVP,
                    Ficticio = p.Ficticio,
                    IvaRepercutido = p.IVA_Repercutido,
                    DescripcionFamilia = p.Familia1.Descripción,
                    DescripcionSubgrupo = p.SubGruposProducto.Descripción,
                    FamiliaSoloVentaPresencial = p.Familia1 != null && p.Familia1.SoloVentaPresencial,
                    TieneProveedorPrincipalValido = !db.ProveedoresProductoes.Any(r => r.Empresa == p.Empresa && r.Nº_Producto == p.Número)
                        || db.ProveedoresProductoes.Any(r => r.Empresa == p.Empresa && r.Nº_Producto == p.Número && r.Orden == 1),
                    EsParteDeKitActivo = db.Kits.Any(k => k.Empresa == p.Empresa && k.NúmeroAsociado == p.Número
                        && db.Productos.Any(t => t.Empresa == k.Empresa && t.Número == k.Número && t.Estado == 0)),
                    TieneMovimientoExtractoTresAnnos = p.Grupo == "APA" && p.SubGrupo == "010"
                        && db.ExtractosProducto.Any(e => e.Número == p.Número && (e.Empresa == "1" || e.Empresa == "3") && e.Fecha >= haceTresAnnos)
                })
                .ToListAsync().ConfigureAwait(false);

            // Los cursos (ficticios CUR) de la lista Tienda.CursosPublicables (#700): rarísimos en una oferta; su precio, como la puerta.
            foreach (ProductoOfertaTienda curso in leidos.Where(p => p.Ficticio && ListaCursosPublicablesTienda.EsCurso(p.Grupo)))
            {
                curso.EnListaCursosPublicables = ListaCursosPublicablesTienda.Contiene(curso.Numero);
                if (curso.EnListaCursosPublicables)
                {
                    string numero = curso.Numero;
                    PrestashopProducto ficha = await db.PrestashopProductos
                        .FirstOrDefaultAsync(pp => pp.Empresa == empresa && pp.Número == numero).ConfigureAwait(false);
                    curso.PrecioCurso = ReglaPrecioCursoTienda.Precio(ficha?.PVP_IVA_Incluido, ficha?.VistoBueno, curso.Pvp);
                }
            }
            return leidos;
        }
    }
}
