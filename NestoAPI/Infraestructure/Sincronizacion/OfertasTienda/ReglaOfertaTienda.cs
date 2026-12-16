using NestoAPI.Infraestructure.ValidadoresPedido;
using NestoAPI.Models;
using NestoAPI.Models.Sincronizacion;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace NestoAPI.Infraestructure.Sincronizacion.OfertasTienda
{
    /// <summary>NestoAPI#877: la marca OfertasPermitidas.Audiencia (fuera del EDMX, Scripts/Issue877_OfertasPermitidas_Audiencia.sql).</summary>
    public static class AudienciasOferta
    {
        /// <summary>No se publica en la web (por defecto).</summary>
        public const byte NINGUNA = 0;
        /// <summary>Solo profesionales.</summary>
        public const byte PROFESIONALES = 1;
        /// <summary>Profesionales y público.</summary>
        public const byte TODOS = 2;

        public const string MENSAJE_NO_VALIDA = "La audiencia de la oferta tiene que ser 0 (no se publica en la web), 1 (solo profesionales) o 2 (todos)";
        public const string MENSAJE_DENEGADA = "Una oferta denegada no se puede publicar en la web (audiencia 0)";

        public static bool EsValida(byte? audiencia) => !audiencia.HasValue || audiencia.Value <= TODOS;
    }

    /// <summary>Una fila general (sin cliente) de OfertasPermitidas con sus dos marcas de fuera del EDMX.</summary>
    public class FilaOfertaTienda
    {
        public string Empresa { get; set; }
        public int NOrden { get; set; }
        /// <summary>Producto (oferta de producto). Null en una de familia.</summary>
        public string Numero { get; set; }
        public string Familia { get; set; }
        public string SubGrupo { get; set; }
        public string FiltroProducto { get; set; }
        public short CantidadConPrecio { get; set; }
        public short CantidadRegalo { get; set; }
        public bool Denegar { get; set; }
        public DateTime? FechaDesde { get; set; }
        public DateTime? FechaHasta { get; set; }
        public byte Audiencia { get; set; }
        /// <summary>Ofertas para profesionales (16/12/26): el «Para quién» guardado (null sin elegir o sin la columna). No viaja a la tienda.</summary>
        public byte? Destinatarios { get; set; }
        public bool AcumulaPrecioEspecial { get; set; }
        public DateTime FechaModificacion { get; set; }
        public string Usuario { get; set; }

        public bool EsDeFamilia => string.IsNullOrWhiteSpace(Numero);

        /// <summary>Como entidad, para reutilizar las reglas de siempre (<see cref="ReglasOfertasPermitidas"/>).</summary>
        internal OfertaPermitida ComoOferta() => new OfertaPermitida
        {
            Empresa = Empresa,
            NºOrden = NOrden,
            Número = Numero,
            Familia = Familia,
            SubGrupo = SubGrupo,
            FiltroProducto = FiltroProducto,
            CantidadConPrecio = CantidadConPrecio,
            CantidadRegalo = CantidadRegalo,
            Denegar = Denegar,
            FechaDesde = FechaDesde,
            FechaHasta = FechaHasta
        };
    }

    /// <summary>
    /// Lo que hace falta de un producto para saber si entra en una oferta de la tienda: los datos de la puerta de publicación (#432)
    /// cargados en UNA consulta para todos (<see cref="FuenteOfertasTiendaSql.LeerProductos"/>).
    /// </summary>
    public class ProductoOfertaTienda
    {
        public string Numero { get; set; }
        public string Nombre { get; set; }
        public string Familia { get; set; }
        public string Grupo { get; set; }
        public string SubGrupo { get; set; }
        public short? Estado { get; set; }
        public decimal? Pvp { get; set; }
        public bool Ficticio { get; set; }
        public string IvaRepercutido { get; set; }
        public string DescripcionFamilia { get; set; }
        public string DescripcionSubgrupo { get; set; }
        public bool FamiliaSoloVentaPresencial { get; set; }
        public bool TieneProveedorPrincipalValido { get; set; }
        public bool EsParteDeKitActivo { get; set; }
        public bool TieneMovimientoExtractoTresAnnos { get; set; }
        /// <summary>Solo de los cursos (ficticios CUR): si están en Tienda.CursosPublicables y su precio (#700).</summary>
        public bool EnListaCursosPublicables { get; set; }
        public decimal? PrecioCurso { get; set; }

        internal Producto ComoProducto() => new Producto { Número = Numero, Nombre = Nombre, Familia = Familia, SubGrupo = SubGrupo, Estado = Estado };

        internal DatosPuertaPublicacion ComoDatosPuerta() => new DatosPuertaPublicacion
        {
            Numero = Numero?.Trim(),
            Grupo = Grupo?.Trim(),
            Subgrupo = SubGrupo?.Trim(),
            FamiliaCodigo = Familia?.Trim(),
            DescripcionFamilia = DescripcionFamilia?.Trim(),
            DescripcionSubgrupo = DescripcionSubgrupo?.Trim(),
            Ficticio = Ficticio,
            Estado = Estado ?? 0,
            FamiliaSoloVentaPresencial = FamiliaSoloVentaPresencial,
            Nombre = Nombre?.Trim(),
            IvaRepercutido = IvaRepercutido?.Trim(),
            TieneProveedorPrincipalValido = TieneProveedorPrincipalValido,
            EsParteDeKitActivo = EsParteDeKitActivo,
            TieneMovimientoExtractoTresAnnos = TieneMovimientoExtractoTresAnnos,
            EnListaCursosPublicables = EnListaCursosPublicables,
            PrecioCurso = PrecioCurso
        };
    }

    /// <summary>Un producto que no entra en la oferta y por qué (solo para la vista previa).</summary>
    public class ProductoFueraOfertaTienda
    {
        public string Producto { get; set; }
        public string Motivo { get; set; }
    }

    /// <summary>Los productos de una oferta: los que entran y los que se quedan fuera.</summary>
    public class ProductosOfertaTienda
    {
        public List<string> Incluidos { get; set; } = new List<string>();
        public List<ProductoFueraOfertaTienda> Fuera { get; set; } = new List<ProductoFueraOfertaTienda>();
    }

    /// <summary>Qué hacer con una oferta: nada, publicarla activa o publicarla retirada.</summary>
    public enum AccionOfertaTienda
    {
        Nada,
        Activa,
        Retirada
    }

    /// <summary>
    /// NestoAPI#877 (sugerencia 1618, Carlos 09/12/26): LA REGLA (pura) de qué ofertas N+M viajan a la tienda, en qué estado, con qué
    /// productos y con qué nombre. Sin base de datos: lo que lee está en <see cref="FilaOfertaTienda"/> y <see cref="ProductoOfertaTienda"/>.
    /// </summary>
    public static class ReglaOfertaTienda
    {
        public const string MOTIVO_AUDIENCIA_CERO = "audiencia 0: no se publica en la web";
        public const string MOTIVO_DENEGADA = "es una denegación, no una oferta";
        public const string MOTIVO_SIN_NM = "no tiene un N+M válido";
        public const string MOTIVO_SIN_PRODUCTOS = "ningún producto de la oferta se publica en la tienda";
        public const string MOTIVO_BORRADA = "la oferta se ha borrado";
        public const string MOTIVO_NO_EXISTE = "el producto no existe";
        public const string MOTIVO_NULO = "producto nulo (estado negativo)";
        public const string MOTIVO_FILTRO = "su nombre no empieza por el filtro de la oferta";

        private static readonly CultureInfo ES = new CultureInfo("es-ES");

        /// <summary>
        /// La etiqueta de un N+M: «6+1». Es la MISMA que enseña la plantilla de venta de Nesto («Puede ofrecer»: «En oferta (6+1)»,
        /// <c>CandidatoPotenciar.Detalle</c>; y las ofertas sugeridas: «… ({N}+{M})»). Un único punto para las dos.
        /// </summary>
        public static string Etiqueta(int cantidadConPrecio, int cantidadRegalo)
            => string.Format(CultureInfo.InvariantCulture, "{0}+{1}", cantidadConPrecio, cantidadRegalo);

        /// <summary>Caducada: su último día ya pasó.</summary>
        public static bool EstaCaducada(FilaOfertaTienda fila, DateTime hoy) => fila?.FechaHasta != null && fila.FechaHasta.Value.Date < hoy.Date;

        /// <summary>
        /// El porqué una oferta NO puede ir activa por sí misma (sin mirar sus productos), o null si puede: audiencia, denegación, N+M
        /// y caducidad. Lo que aún no ha empezado SÍ puede ir activa: viaja con su FechaDesde.
        /// </summary>
        public static string MotivoNoActivaPorLaFila(FilaOfertaTienda fila, DateTime hoy)
        {
            if (fila == null)
            {
                return MOTIVO_BORRADA;
            }
            if (fila.Denegar)
            {
                return MOTIVO_DENEGADA;
            }
            if (fila.Audiencia == AudienciasOferta.NINGUNA)
            {
                return MOTIVO_AUDIENCIA_CERO;
            }
            if (fila.CantidadConPrecio < 1 || fila.CantidadRegalo < 1)
            {
                return MOTIVO_SIN_NM;
            }
            if (EstaCaducada(fila, hoy))
            {
                return "caducada el " + fila.FechaHasta.Value.ToString("dd/MM/yyyy", ES);
            }
            return null;
        }

        /// <summary>
        /// Las referencias de la oferta. De producto: la suya. De familia: las de la familia (con el subgrupo de la regla, #564). En las dos,
        /// el filtro de nombre de siempre (<see cref="ReglasOfertasPermitidas.CumpleFiltro"/>) y fuera: los nulos (Estado &lt; 0, como
        /// <c>GestorSugerenciasOfertas.EsProductoNulo</c>), los que la tienda no publica (<see cref="PuertaPublicacionTienda.Evaluar"/>)
        /// y los que tienen ese N+M denegado por otra fila general vigente hoy (<see cref="ReglasOfertasPermitidas.AutorizacionesEfectivas"/>).
        /// </summary>
        /// <param name="productos">Los productos leídos (los de las familias, sin nulos, y los de las ofertas de producto, con nulos).</param>
        /// <param name="filas">TODAS las filas generales, para las denegaciones.</param>
        public static ProductosOfertaTienda Productos(FilaOfertaTienda fila, IEnumerable<ProductoOfertaTienda> productos,
            IEnumerable<FilaOfertaTienda> filas, DateTime hoy)
        {
            ProductosOfertaTienda resultado = new ProductosOfertaTienda();
            if (fila == null)
            {
                return resultado;
            }
            List<ProductoOfertaTienda> todos = (productos ?? Enumerable.Empty<ProductoOfertaTienda>()).Where(p => p?.Numero != null).ToList();
            OfertaPermitida oferta = fila.ComoOferta();
            List<OfertaPermitida> denegaciones = (filas ?? Enumerable.Empty<FilaOfertaTienda>())
                .Where(f => f != null && f.Denegar && Vigencia.EsVigente(f.FechaDesde, f.FechaHasta, hoy, 0))
                .Select(f => f.ComoOferta())
                .ToList();

            List<ProductoOfertaTienda> candidatos;
            if (fila.EsDeFamilia)
            {
                string subGrupo = fila.SubGrupo?.Trim();
                candidatos = todos
                    .Where(p => Igual(p.Familia, fila.Familia))
                    .Where(p => string.IsNullOrWhiteSpace(subGrupo) || Igual(p.SubGrupo, subGrupo))
                    .Where(p => ReglasOfertasPermitidas.CumpleFiltro(oferta, p.ComoProducto()))
                    .ToList();
            }
            else
            {
                ProductoOfertaTienda propio = todos.FirstOrDefault(p => Igual(p.Numero, fila.Numero));
                if (propio == null)
                {
                    resultado.Fuera.Add(new ProductoFueraOfertaTienda { Producto = fila.Numero?.Trim(), Motivo = MOTIVO_NO_EXISTE });
                    return resultado;
                }
                if (!ReglasOfertasPermitidas.CumpleFiltro(oferta, propio.ComoProducto()))
                {
                    resultado.Fuera.Add(new ProductoFueraOfertaTienda { Producto = propio.Numero.Trim(), Motivo = MOTIVO_FILTRO });
                    return resultado;
                }
                candidatos = new List<ProductoOfertaTienda> { propio };
            }

            foreach (ProductoOfertaTienda p in candidatos.OrderBy(c => c.Numero.Trim(), StringComparer.OrdinalIgnoreCase))
            {
                string motivo = MotivoProductoFuera(p, oferta, denegaciones);
                if (motivo == null)
                {
                    resultado.Incluidos.Add(p.Numero.Trim());
                }
                else
                {
                    resultado.Fuera.Add(new ProductoFueraOfertaTienda { Producto = p.Numero.Trim(), Motivo = motivo });
                }
            }
            return resultado;
        }

        private static string MotivoProductoFuera(ProductoOfertaTienda p, OfertaPermitida oferta, List<OfertaPermitida> denegaciones)
        {
            if (p.Estado < 0)
            {
                return MOTIVO_NULO;
            }
            if (!p.Pvp.HasValue || !p.Estado.HasValue)
            {
                // Como SincronizacionJobsService.TieneDatosMinimosParaSincronizar: una referencia reservada no viaja.
                return "la tienda no lo publica: sin PVP o sin Estado (referencia reservada)";
            }
            ResultadoPuertaPublicacion puerta = PuertaPublicacionTienda.Evaluar(p.ComoDatosPuerta());
            if (!puerta.Publicable)
            {
                return "la tienda no lo publica: " + puerta.Motivo;
            }
            Producto producto = p.ComoProducto();
            OfertaPermitida denegacion = denegaciones.FirstOrDefault(d => AplicaAlProducto(d, p)
                && ReglasOfertasPermitidas.CumpleFiltro(d, producto)
                && ReglasOfertasPermitidas.MismaProporcion(d, oferta));
            return denegacion == null
                ? null
                : $"el {Etiqueta(oferta.CantidadConPrecio, oferta.CantidadRegalo)} está denegado para este producto (oferta nº {denegacion.NºOrden})";
        }

        /// <summary>Una fila (de producto o de familia + subgrupo) aplica a este producto, como en ServicioPrecios.BuscarOfertasPermitidas.</summary>
        private static bool AplicaAlProducto(OfertaPermitida fila, ProductoOfertaTienda p)
        {
            if (!string.IsNullOrWhiteSpace(fila.Número))
            {
                return Igual(fila.Número, p.Numero);
            }
            return Igual(fila.Familia, p.Familia)
                && (string.IsNullOrWhiteSpace(fila.SubGrupo) || Igual(fila.SubGrupo, p.SubGrupo));
        }

        /// <summary>
        /// Qué se hace con la oferta tras guardarla, borrarla o cambiar su audiencia. Activa si puede ir activa (fila y productos);
        /// si no, retirada SOLO si pudo haberse publicado (tenía audiencia antes o la tiene ahora). Una oferta que nunca tuvo audiencia
        /// no se manda.
        /// </summary>
        /// <param name="fila">La fila como queda (null = borrada).</param>
        /// <param name="audienciaAnterior">La audiencia antes del cambio (0 en una oferta nueva).</param>
        /// <param name="motivoNoActiva">Null si puede ir activa; si no, el porqué (fila o productos).</param>
        public static AccionOfertaTienda Decidir(FilaOfertaTienda fila, byte audienciaAnterior, string motivoNoActiva)
        {
            if (fila != null && motivoNoActiva == null)
            {
                return AccionOfertaTienda.Activa;
            }
            bool pudoPublicarse = audienciaAnterior > AudienciasOferta.NINGUNA || (fila != null && fila.Audiencia > AudienciasOferta.NINGUNA);
            return pudoPublicarse ? AccionOfertaTienda.Retirada : AccionOfertaTienda.Nada;
        }

        /// <summary>
        /// Para el reenvío completo y la vista previa (sin «antes»): activa si puede; retirada si tiene audiencia y no puede ir activa
        /// (caducada, sin productos…); con audiencia 0 no se manda (no se sabe si alguna vez se publicó).
        /// </summary>
        public static AccionOfertaTienda DecidirReenvio(FilaOfertaTienda fila, string motivoNoActiva)
            => Decidir(fila, AudienciasOferta.NINGUNA, motivoNoActiva);

        /// <summary>
        /// ¿Hace falta mirar la tienda tras guardar? Solo si la oferta tenía o tiene audiencia: guardar una oferta que nunca ha ido a la
        /// web no programa nada.
        /// </summary>
        public static bool HayQueAvisar(byte audienciaAnterior, byte audienciaActual)
            => audienciaAnterior > AudienciasOferta.NINGUNA || audienciaActual > AudienciasOferta.NINGUNA;

        /// <summary>El mensaje de la tienda. En una retirada, sin productos. <paramref name="fila"/> null = borrada (solo la clave).</summary>
        public static OfertaSyncMessage Mensaje(string empresa, int id, FilaOfertaTienda fila, AccionOfertaTienda accion,
            IEnumerable<string> productos, string usuario, DateTime ahora)
        {
            bool activa = accion == AccionOfertaTienda.Activa;
            return new OfertaSyncMessage
            {
                Tabla = OfertaSyncMessage.TABLA,
                // «Nesto»: el propio API lo reconoce como eco y no lo procesa (SyncTableRouter.SOURCES_PROPIOS, #490).
                Source = "Nesto",
                Usuario = usuario,
                Empresa = (fila?.Empresa ?? empresa)?.Trim(),
                Tipo = OfertaSyncMessage.TIPO_NM,
                Id = id,
                Estado = activa ? OfertaSyncMessage.ESTADO_ACTIVA : OfertaSyncMessage.ESTADO_RETIRADA,
                FechaDesde = fila?.FechaDesde?.Date,
                FechaHasta = fila?.FechaHasta?.Date,
                Audiencia = fila?.Audiencia ?? AudienciasOferta.NINGUNA,
                N = fila?.CantidadConPrecio ?? 0,
                M = fila?.CantidadRegalo ?? 0,
                Productos = activa ? (productos ?? Enumerable.Empty<string>()).ToList() : new List<string>(),
                Mezclable = fila != null && fila.EsDeFamilia,
                AcumulaPrecioEspecial = fila != null && fila.AcumulaPrecioEspecial,
                Nombre = fila == null ? null : Etiqueta(fila.CantidadConPrecio, fila.CantidadRegalo),
                FechaModificacion = fila?.FechaModificacion ?? ahora
            };
        }

        /// <summary>
        /// Carga inicial autorizada por Manuel (09/12/26): las ofertas que se marcan en bloque = generales, no denegadas, vigentes hoy y
        /// cuya vigencia termina justo el día <paramref name="fechaHasta"/> (todas, también las que ya tienen esa audiencia: así el
        /// ensayo enseña la lista entera; las que ya la tienen no se tocan).
        /// </summary>
        public static List<FilaOfertaTienda> ParaMarcarEnBloque(IEnumerable<FilaOfertaTienda> filas, DateTime fechaHasta, DateTime hoy)
            => (filas ?? Enumerable.Empty<FilaOfertaTienda>())
                .Where(f => f != null && !f.Denegar && f.FechaHasta.HasValue && f.FechaHasta.Value.Date == fechaHasta.Date
                    && Vigencia.EsVigente(f.FechaDesde, f.FechaHasta, hoy, 0))
                .OrderBy(f => f.NOrden)
                .ToList();

        /// <summary>Los Id en trozos de <paramref name="tamano"/> (el reenvío completo: un job de Hangfire por trozo).</summary>
        public static List<List<int>> Trocear(IEnumerable<int> ids, int tamano)
        {
            int t = Math.Max(1, tamano);
            List<int> lista = (ids ?? Enumerable.Empty<int>()).ToList();
            List<List<int>> trozos = new List<List<int>>();
            for (int i = 0; i < lista.Count; i += t)
            {
                trozos.Add(lista.Skip(i).Take(t).ToList());
            }
            return trozos;
        }

        private static bool Igual(string a, string b)
            => string.Equals(a?.Trim(), b?.Trim(), StringComparison.OrdinalIgnoreCase);
    }
}
