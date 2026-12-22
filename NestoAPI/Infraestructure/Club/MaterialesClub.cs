using NestoAPI.Models;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.Club
{
    // NestoAPI#918 (Carlos 22/12/26): materiales de difusión para redes sociales de las clientas Oro y Platino. Dirección Comercial (Alberto)
    // los deja en SharePoint (sitio comitecoordinacion, biblioteca Documentos, carpeta «RRSS Clientas» / {mes} / {marca} / ficheros) y la app
    // de clientes (TNV) los lista y los descarga POR LA API (nunca un enlace directo a SharePoint). APAGADO con Club.MaterialesDifusion.
    // La carpeta de la marca se llama EXACTAMENTE como la descripción de la familia en Nesto (sin distinguir mayúsculas, tildes ni espacios
    // de más); «Todas las marcas» se ofrece a todas. Lo que no casa no se ofrece y sale en el diagnóstico para que se renombre la carpeta.

    // ------------------------------------------------------------------ lo que lee el lector (Graph) y lo que monta la regla

    /// <summary>Un elemento de la carpeta raíz hacia abajo (como mucho tres niveles: mes / marca / fichero). Ruta relativa a la raíz con «/».</summary>
    public class ElementoMaterialClub
    {
        public string Id { get; set; }
        public string Ruta { get; set; }
        public string Nombre { get; set; }
        public bool EsCarpeta { get; set; }
        public long Tamano { get; set; }
        public DateTime? Modificado { get; set; }
    }

    public enum EstadoLecturaMaterialesClub
    {
        Ok,
        /// <summary>Faltan las credenciales de la aplicación de Graph en secretos.config.</summary>
        SinConfiguracion,
        /// <summary>Graph contesta 401/403: la aplicación no tiene (todavía) permiso de lectura sobre el sitio.</summary>
        SinPermiso,
        /// <summary>No existe el sitio, la biblioteca o la carpeta raíz.</summary>
        NoEncontrado,
        Error
    }

    public class LecturaMaterialesClub
    {
        public EstadoLecturaMaterialesClub Estado { get; set; }
        /// <summary>Qué ha pasado (para Dirección e Informática, no para la clienta). Null si ha ido bien.</summary>
        public string Motivo { get; set; }
        public int? Http { get; set; }
        /// <summary>La biblioteca (drive) de Graph: la descarga va por ella y el id del fichero.</summary>
        public string DriveId { get; set; }
        public List<ElementoMaterialClub> Elementos { get; set; } = new List<ElementoMaterialClub>();
        public DateTime LeidoUtc { get; set; }

        public static LecturaMaterialesClub Fallo(EstadoLecturaMaterialesClub estado, string motivo, int? http = null) =>
            new LecturaMaterialesClub { Estado = estado, Motivo = motivo, Http = http, LeidoUtc = DateTime.UtcNow };
    }

    /// <summary>Dónde están los materiales (ParametrosUsuario «(defecto)» Club.MaterialesSitio / Biblioteca / Carpeta).</summary>
    public class UbicacionMaterialesClub
    {
        public string Sitio { get; set; }
        /// <summary>Null = la biblioteca de documentos por defecto del sitio.</summary>
        public string Biblioteca { get; set; }
        public string Carpeta { get; set; }

        public string Clave => $"{Sitio?.Trim()}|{Biblioteca?.Trim()}|{Carpeta?.Trim()}".ToUpperInvariant();

        public static UbicacionMaterialesClub Desde(ParametrosClub p) => new UbicacionMaterialesClub
        {
            Sitio = p?.MaterialesSitio ?? ParametrosClub.MATERIALES_SITIO_POR_DEFECTO,
            Biblioteca = string.IsNullOrWhiteSpace(p?.MaterialesBiblioteca) ? null : p.MaterialesBiblioteca.Trim(),
            Carpeta = string.IsNullOrWhiteSpace(p?.MaterialesCarpeta) ? ParametrosClub.MATERIALES_CARPETA_POR_DEFECTO : p.MaterialesCarpeta.Trim('/', ' ')
        };
    }

    /// <summary>Un fichero que se descarga: el contenido es un flujo que hay que liberar (Dispose) cuando se ha mandado.</summary>
    public class DescargaMaterialClub : IDisposable
    {
        public EstadoLecturaMaterialesClub Estado { get; set; }
        public string Motivo { get; set; }
        public int? Http { get; set; }
        public Stream Contenido { get; set; }
        public long? Tamano { get; set; }
        public string Mime { get; set; }
        /// <summary>Lo que hay que cerrar con el flujo (la respuesta de Graph).</summary>
        public IDisposable Recurso { get; set; }

        public void Dispose()
        {
            try
            {
                Contenido?.Dispose();
                Recurso?.Dispose();
            }
            catch
            {
                // nunca romper al cerrar
            }
        }
    }

    /// <summary>Solo lectura de SharePoint (hoy, por Graph). Nunca lanza: los fallos van en el estado.</summary>
    public interface ILectorMaterialesClub
    {
        /// <summary>Qué aplicación lee (para el diagnóstico; sin secretos).</summary>
        string Descripcion { get; }

        /// <summary>
        /// La carpeta raíz: sus hijos y, de las carpetas de mes para las que <paramref name="leerMes"/> dice que sí (por el nombre), sus
        /// marcas y lo que hay dentro de cada marca (sin bajar más).
        /// </summary>
        Task<LecturaMaterialesClub> Leer(UbicacionMaterialesClub ubicacion, Func<string, bool> leerMes);

        Task<DescargaMaterialClub> Descargar(string driveId, string id);
    }

    public class FamiliaMaterialesClub
    {
        public string Numero { get; set; }
        public string Descripcion { get; set; }
    }

    /// <summary>Las familias de Nesto (número y descripción), para casarlas con las carpetas.</summary>
    public interface ILectorFamiliasMaterialesClub
    {
        List<FamiliaMaterialesClub> Leer(string empresa);
    }

    public class LectorFamiliasMaterialesClubEf : ILectorFamiliasMaterialesClub
    {
        public List<FamiliaMaterialesClub> Leer(string empresa)
        {
            using (var db = new NVEntities())
            {
                db.Configuration.LazyLoadingEnabled = false;
                db.Configuration.ProxyCreationEnabled = false;
                return db.Familias.AsNoTracking().Where(f => f.Empresa == empresa)
                    .Select(f => new { f.Número, f.Descripción }).ToList()
                    .Select(f => new FamiliaMaterialesClub { Numero = f.Número?.Trim(), Descripcion = f.Descripción?.Trim() })
                    .ToList();
            }
        }
    }

    public class FicheroMaterialClub
    {
        public string Id { get; set; }
        public string Ruta { get; set; }
        public string Nombre { get; set; }
        /// <summary>Imagen, Video o Pdf.</summary>
        public string Tipo { get; set; }
        public string Mime { get; set; }
        public long Tamano { get; set; }
        public DateTime? Modificado { get; set; }
    }

    public class MarcaMaterialesClub
    {
        public string Carpeta { get; set; }
        public bool TodasLasMarcas { get; set; }
        /// <summary>Null en «Todas las marcas».</summary>
        public string FamiliaNumero { get; set; }
        public string FamiliaDescripcion { get; set; }
        public List<FicheroMaterialClub> Ficheros { get; set; } = new List<FicheroMaterialClub>();
    }

    public class MesMaterialesClub
    {
        public string Carpeta { get; set; }
        public DateTime Mes { get; set; }
        /// <summary>El mes en curso o uno de los anteriores dentro de la ventana (Club.MaterialesMeses): se enseña a las clientas.</summary>
        public bool Visible { get; set; }
        /// <summary>Solo las marcas que casan (o «Todas las marcas").</summary>
        public List<MarcaMaterialesClub> Marcas { get; set; } = new List<MarcaMaterialesClub>();
    }

    /// <summary>Una carpeta del primer nivel (debería ser un mes «yyyy-MM Nombre»).</summary>
    public class CarpetaMesMaterialesClub
    {
        public string Carpeta { get; set; }
        /// <summary>«yyyy-MM» o null si el nombre no empieza por un mes.</summary>
        public string Mes { get; set; }
        /// <summary>Visible, Futuro (no se enseña hasta su mes), Anterior (fuera de la ventana) o NoEsMes.</summary>
        public string Estado { get; set; }
        /// <summary>Se ha leído algo dentro (marcas o ficheros); false si no se ha leído (mes fuera de lo que se lee) o está vacía.</summary>
        public bool Leida { get; set; }
    }

    public class CarpetaSinFamiliaMaterialesClub
    {
        public string Mes { get; set; }
        public string Carpeta { get; set; }
        public int Ficheros { get; set; }
        /// <summary>Familias cuyo nombre se parece (contiene o está contenido), para ayudar a renombrar.</summary>
        public List<string> Parecidas { get; set; } = new List<string>();
    }

    public class IgnoradoMaterialClub
    {
        public string Ruta { get; set; }
        public string Motivo { get; set; }
    }

    public class CatalogoMaterialesClub
    {
        public List<MesMaterialesClub> Meses { get; set; } = new List<MesMaterialesClub>();
        public List<CarpetaMesMaterialesClub> CarpetasMes { get; set; } = new List<CarpetaMesMaterialesClub>();
        public List<CarpetaSinFamiliaMaterialesClub> CarpetasSinFamilia { get; set; } = new List<CarpetaSinFamiliaMaterialesClub>();
        public List<IgnoradoMaterialClub> Ignorados { get; set; } = new List<IgnoradoMaterialClub>();
    }

    // ------------------------------------------------------------------ LA regla (pura)

    /// <summary>
    /// LA REGLA de los materiales (pura): del listado plano de SharePoint saca meses → marcas → ficheros. Decisiones:
    /// <list type="bullet">
    /// <item>Mes = carpeta del primer nivel cuyo nombre empieza por «yyyy-MM» (lo de detrás, «Febrero», es libre). Se enseña el mes en curso y
    /// los anteriores hasta completar Club.MaterialesMeses (3 por defecto: el en curso y los dos anteriores); NUNCA un mes futuro (Alberto los
    /// prepara antes de tiempo: salen en el diagnóstico, no en la app). Lo demás del primer nivel (LEEME.txt) se ignora.</item>
    /// <item>Marca = carpeta del segundo nivel: casa con la familia cuya descripción es la misma tras <see cref="Normalizar"/>; «Todas las
    /// marcas» es para todas. Sin familia: no se ofrece y sale en <see cref="CatalogoMaterialesClub.CarpetasSinFamilia"/>.</item>
    /// <item>Fichero = lo que está directamente dentro de una marca y es imagen, vídeo o PDF (<see cref="TipoAdmitido"/>). Subcarpetas dentro
    /// de una marca, ficheros sueltos en la carpeta del mes y tipos no admitidos: ignorados, con su motivo para el diagnóstico.</item>
    /// </list>
    /// </summary>
    public static class ReglaMaterialesClub
    {
        public const string TODAS_LAS_MARCAS = "Todas las marcas";
        public const string ESTADO_VISIBLE = "Visible";
        public const string ESTADO_FUTURO = "Futuro";
        public const string ESTADO_ANTERIOR = "Anterior";
        public const string ESTADO_NO_ES_MES = "NoEsMes";
        public const string TIPO_IMAGEN = "Imagen";
        public const string TIPO_VIDEO = "Video";
        public const string TIPO_PDF = "Pdf";
        public const string MOTIVO_TIPO_NO_ADMITIDO = "Tipo de fichero no admitido (solo imágenes, vídeos y PDF).";
        public const string MOTIVO_SUBCARPETA = "Subcarpeta dentro de una marca: su contenido no se ofrece (deje los ficheros directamente en la carpeta de la marca).";
        public const string MOTIVO_SUELTO_EN_MES = "Fichero suelto en la carpeta del mes: tiene que ir dentro de la carpeta de una marca.";

        private static readonly Regex MES = new Regex(@"^\s*(\d{4})-(\d{2})(?!\d)", RegexOptions.Compiled);

        private static readonly Dictionary<string, (string Tipo, string Mime)> TIPOS =
            new Dictionary<string, (string, string)>(StringComparer.OrdinalIgnoreCase)
            {
                [".jpg"] = (TIPO_IMAGEN, "image/jpeg"),
                [".jpeg"] = (TIPO_IMAGEN, "image/jpeg"),
                [".png"] = (TIPO_IMAGEN, "image/png"),
                [".gif"] = (TIPO_IMAGEN, "image/gif"),
                [".webp"] = (TIPO_IMAGEN, "image/webp"),
                [".heic"] = (TIPO_IMAGEN, "image/heic"),
                [".mp4"] = (TIPO_VIDEO, "video/mp4"),
                [".m4v"] = (TIPO_VIDEO, "video/x-m4v"),
                [".mov"] = (TIPO_VIDEO, "video/quicktime"),
                [".webm"] = (TIPO_VIDEO, "video/webm"),
                [".pdf"] = (TIPO_PDF, "application/pdf")
            };

        /// <summary>Para comparar carpeta y familia: sin espacios de más (las cadenas de la BD vienen rellenas), sin tildes y en mayúsculas.</summary>
        public static string Normalizar(string texto)
        {
            if (string.IsNullOrWhiteSpace(texto))
            {
                return string.Empty;
            }
            return QuitarTildes(Regex.Replace(texto.Trim(), @"\s+", " ")).ToUpperInvariant();
        }

        public static bool EsTodasLasMarcas(string carpeta) => Normalizar(carpeta) == Normalizar(TODAS_LAS_MARCAS);

        /// <summary>El primer día del mes de una carpeta «yyyy-MM …»; null si no empieza así.</summary>
        public static DateTime? MesDeCarpeta(string nombre)
        {
            Match m = MES.Match(nombre ?? string.Empty);
            if (!m.Success)
            {
                return null;
            }
            int anio = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
            int mes = int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
            return anio < 2000 || anio > 2999 || mes < 1 || mes > 12 ? (DateTime?)null : new DateTime(anio, mes, 1);
        }

        public static DateTime MesEnCurso(DateTime hoy) => new DateTime(hoy.Year, hoy.Month, 1);

        /// <summary>El primer mes que se enseña: <paramref name="meses"/> meses contando el en curso.</summary>
        public static DateTime PrimerMesVisible(DateTime hoy, int meses) => MesEnCurso(hoy).AddMonths(-(Math.Max(1, meses) - 1));

        public static string EstadoMes(DateTime mes, DateTime hoy, int meses) =>
            mes > MesEnCurso(hoy) ? ESTADO_FUTURO : mes < PrimerMesVisible(hoy, meses) ? ESTADO_ANTERIOR : ESTADO_VISIBLE;

        /// <summary>Para la app: solo los meses visibles.</summary>
        public static bool LeerParaClientas(string carpeta, DateTime hoy, int meses)
        {
            DateTime? mes = MesDeCarpeta(carpeta);
            return mes.HasValue && EstadoMes(mes.Value, hoy, meses) == ESTADO_VISIBLE;
        }

        /// <summary>Para el diagnóstico: los visibles y los futuros (los que se están preparando); los anteriores a la ventana, no.</summary>
        public static bool LeerParaDiagnostico(string carpeta, DateTime hoy, int meses)
        {
            DateTime? mes = MesDeCarpeta(carpeta);
            return mes.HasValue && mes.Value >= PrimerMesVisible(hoy, meses);
        }

        /// <summary>Imagen, Video o Pdf con su MIME por la extensión; null si no se admite.</summary>
        public static (string Tipo, string Mime)? TipoAdmitido(string nombre)
        {
            string extension = string.IsNullOrWhiteSpace(nombre) ? null : Path.GetExtension(nombre.Trim());
            return !string.IsNullOrEmpty(extension) && TIPOS.TryGetValue(extension, out var tipo) ? tipo : ((string, string)?)null;
        }

        /// <summary>El nombre del fichero para la cabecera filename= (sin tildes ni comillas; el bueno va en filename*).</summary>
        public static string NombreAscii(string nombre)
        {
            if (string.IsNullOrWhiteSpace(nombre))
            {
                return "material";
            }
            var sb = new StringBuilder(nombre.Length);
            foreach (char c in QuitarTildes(nombre.Trim()))
            {
                sb.Append(c >= 32 && c < 127 && c != '"' && c != '\\' ? c : '_');
            }
            return sb.ToString();
        }

        private static string QuitarTildes(string texto)
        {
            string descompuesto = texto.Normalize(NormalizationForm.FormD);
            var sb = new StringBuilder(descompuesto.Length);
            foreach (char c in descompuesto)
            {
                if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
                {
                    sb.Append(c);
                }
            }
            return sb.ToString().Normalize(NormalizationForm.FormC);
        }

        /// <summary>«Febrero 2027».</summary>
        public static string NombreMes(DateTime mes)
        {
            string nombre = CultureInfo.GetCultureInfo("es-ES").DateTimeFormat.GetMonthName(mes.Month);
            return char.ToUpper(nombre[0], CultureInfo.GetCultureInfo("es-ES")) + nombre.Substring(1) + " " + mes.Year.ToString(CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// La ruta que pide la app para descargar: exactamente «mes/marca/fichero», sin «..», barras invertidas, «:» ni caracteres de
        /// control, sin barra al principio ni segmentos vacíos. Devuelve el motivo del 400 o null si la forma vale (que exista y que la
        /// clienta la pueda ver se mira después contra el catálogo: nunca se pide a SharePoint una ruta que no salga de él).
        /// </summary>
        public static string ValidarRuta(string ruta)
        {
            const string MAL = "La ruta del material no es válida.";
            if (string.IsNullOrWhiteSpace(ruta) || ruta.Length > 400)
            {
                return "Indique el material que quiere descargar.";
            }
            if (ruta.Contains("\\") || ruta.Contains(":") || ruta.Any(char.IsControl) || ruta.StartsWith("/") || ruta.EndsWith("/")
                || ruta.Contains("%") || ruta.Contains("~"))
            {
                return MAL;
            }
            string[] partes = ruta.Split('/');
            if (partes.Length != 3 || partes.Any(p => string.IsNullOrWhiteSpace(p) || p.Trim() == "." || p.Trim() == ".." || p != p.Trim()))
            {
                return MAL;
            }
            return null;
        }

        /// <summary>Monta el catálogo del listado plano. Las familias: número y descripción (la de Nesto).</summary>
        public static CatalogoMaterialesClub Construir(IEnumerable<ElementoMaterialClub> elementos, IEnumerable<FamiliaMaterialesClub> familias,
            DateTime hoy, int meses)
        {
            var catalogo = new CatalogoMaterialesClub();
            List<ElementoMaterialClub> todos = (elementos ?? Enumerable.Empty<ElementoMaterialClub>())
                .Where(e => e != null && !string.IsNullOrWhiteSpace(e.Ruta)).ToList();
            List<FamiliaMaterialesClub> listaFamilias = (familias ?? Enumerable.Empty<FamiliaMaterialesClub>())
                .Where(f => f != null && !string.IsNullOrWhiteSpace(f.Descripcion)).ToList();
            Dictionary<string, FamiliaMaterialesClub> porNombre = listaFamilias
                .GroupBy(f => Normalizar(f.Descripcion))
                .ToDictionary(g => g.Key, g => g.OrderBy(f => f.Numero, StringComparer.OrdinalIgnoreCase).First());

            List<(ElementoMaterialClub Elemento, string[] Partes)> conPartes = todos.Select(e => (e, e.Ruta.Split('/'))).ToList();
            HashSet<string> leidas = new HashSet<string>(conPartes.Where(x => x.Partes.Length >= 2).Select(x => x.Partes[0]), StringComparer.OrdinalIgnoreCase);

            foreach (var (carpetaMes, _) in conPartes.Where(x => x.Partes.Length == 1 && x.Elemento.EsCarpeta))
            {
                DateTime? mes = MesDeCarpeta(carpetaMes.Nombre);
                catalogo.CarpetasMes.Add(new CarpetaMesMaterialesClub
                {
                    Carpeta = carpetaMes.Nombre,
                    Mes = mes?.ToString("yyyy-MM", CultureInfo.InvariantCulture),
                    Estado = mes.HasValue ? EstadoMes(mes.Value, hoy, meses) : ESTADO_NO_ES_MES,
                    Leida = leidas.Contains(carpetaMes.Ruta)
                });
                if (!mes.HasValue)
                {
                    continue;
                }
                var mesCatalogo = new MesMaterialesClub
                {
                    Carpeta = carpetaMes.Nombre,
                    Mes = mes.Value,
                    Visible = EstadoMes(mes.Value, hoy, meses) == ESTADO_VISIBLE
                };
                foreach (var (hijo, partesHijo) in conPartes.Where(x => x.Partes.Length == 2
                    && string.Equals(x.Partes[0], carpetaMes.Ruta, StringComparison.OrdinalIgnoreCase)))
                {
                    if (!hijo.EsCarpeta)
                    {
                        catalogo.Ignorados.Add(new IgnoradoMaterialClub { Ruta = hijo.Ruta, Motivo = MOTIVO_SUELTO_EN_MES });
                        continue;
                    }
                    List<(ElementoMaterialClub Elemento, string[] Partes)> dentro = conPartes.Where(x => x.Partes.Length == 3
                        && string.Equals(x.Partes[0], partesHijo[0], StringComparison.OrdinalIgnoreCase)
                        && string.Equals(x.Partes[1], partesHijo[1], StringComparison.OrdinalIgnoreCase)).ToList();
                    var ficheros = new List<FicheroMaterialClub>();
                    foreach (var (f, _) in dentro)
                    {
                        if (f.EsCarpeta)
                        {
                            catalogo.Ignorados.Add(new IgnoradoMaterialClub { Ruta = f.Ruta, Motivo = MOTIVO_SUBCARPETA });
                            continue;
                        }
                        var tipo = TipoAdmitido(f.Nombre);
                        if (tipo == null)
                        {
                            catalogo.Ignorados.Add(new IgnoradoMaterialClub { Ruta = f.Ruta, Motivo = MOTIVO_TIPO_NO_ADMITIDO });
                            continue;
                        }
                        ficheros.Add(new FicheroMaterialClub
                        {
                            Id = f.Id,
                            Ruta = f.Ruta,
                            Nombre = f.Nombre,
                            Tipo = tipo.Value.Tipo,
                            Mime = tipo.Value.Mime,
                            Tamano = f.Tamano,
                            Modificado = f.Modificado
                        });
                    }
                    ficheros = ficheros.OrderBy(f => f.Nombre, StringComparer.Create(CultureInfo.GetCultureInfo("es-ES"), true)).ToList();

                    if (EsTodasLasMarcas(hijo.Nombre))
                    {
                        mesCatalogo.Marcas.Add(new MarcaMaterialesClub { Carpeta = hijo.Nombre, TodasLasMarcas = true, Ficheros = ficheros });
                    }
                    else if (porNombre.TryGetValue(Normalizar(hijo.Nombre), out FamiliaMaterialesClub familia))
                    {
                        mesCatalogo.Marcas.Add(new MarcaMaterialesClub
                        {
                            Carpeta = hijo.Nombre,
                            FamiliaNumero = familia.Numero,
                            FamiliaDescripcion = familia.Descripcion,
                            Ficheros = ficheros
                        });
                    }
                    else
                    {
                        catalogo.CarpetasSinFamilia.Add(new CarpetaSinFamiliaMaterialesClub
                        {
                            Mes = carpetaMes.Nombre,
                            Carpeta = hijo.Nombre,
                            Ficheros = ficheros.Count,
                            Parecidas = Parecidas(hijo.Nombre, listaFamilias)
                        });
                    }
                }
                mesCatalogo.Marcas = mesCatalogo.Marcas
                    .OrderBy(m => m.TodasLasMarcas ? 0 : 1)
                    .ThenBy(m => m.Carpeta, StringComparer.Create(CultureInfo.GetCultureInfo("es-ES"), true)).ToList();
                catalogo.Meses.Add(mesCatalogo);
            }
            catalogo.Meses = catalogo.Meses.OrderByDescending(m => m.Mes).ToList();
            catalogo.CarpetasMes = catalogo.CarpetasMes.OrderByDescending(c => c.Mes ?? string.Empty).ThenBy(c => c.Carpeta).ToList();
            return catalogo;
        }

        /// <summary>Hasta 3 familias cuyo nombre normalizado contiene el de la carpeta o al revés (solo para ayudar a renombrar).</summary>
        internal static List<string> Parecidas(string carpeta, IEnumerable<FamiliaMaterialesClub> familias)
        {
            string c = Normalizar(carpeta);
            if (c.Length < 3)
            {
                return new List<string>();
            }
            return familias
                .Select(f => f.Descripcion?.Trim())
                .Where(d => !string.IsNullOrEmpty(d))
                .Where(d =>
                {
                    string n = Normalizar(d);
                    return n.Length >= 3 && (n.Contains(c) || c.Contains(n));
                })
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(d => d, StringComparer.OrdinalIgnoreCase)
                .Take(3)
                .ToList();
        }
    }

    // ------------------------------------------------------------------ qué familias ve cada clienta (SIN DECIDIR)

    public class ClientaMaterialesClub
    {
        public string Empresa { get; set; }
        public string Cliente { get; set; }
        public string Titular { get; set; }
        public NivelClub Nivel { get; set; }
    }

    /// <summary>
    /// Qué marcas ve cada clienta. NO ESTÁ DECIDIDO (22/12/26, pregunta abierta para Carlos): hoy, TODAS las del mes (y «Todas las marcas»).
    /// Aislado aquí para cambiarlo sin tocar nada más (por ejemplo, «solo las familias que ha comprado en 12 meses», que necesitaría una
    /// lectura de sus compras por familia y entrar en el contexto de la clienta). La descarga pasa por la misma regla.
    /// </summary>
    public static class ReglaFamiliasVisiblesClub
    {
        public static bool Ve(MarcaMaterialesClub marca, ClientaMaterialesClub clienta) => marca != null;
    }

    // ------------------------------------------------------------------ lo que recibe la app

    /// <summary>GET api/Club/Materiales: CONTRATO con la app de clientes (no renombrar).</summary>
    public class MaterialesClubDTO
    {
        /// <summary>Ok, Apagado, SinNivel, Suspendida o NoDisponible (SharePoint no contesta o no hay permiso).</summary>
        public string Estado { get; set; }
        public bool Disponible { get; set; }
        /// <summary>De usted, para enseñárselo a la clienta. Null con Estado Ok y materiales.</summary>
        public string Motivo { get; set; }
        /// <summary>"" | "Oro" | "Platino".</summary>
        public string Nivel { get; set; } = string.Empty;
        public List<MesMaterialesClubDTO> Meses { get; set; } = new List<MesMaterialesClubDTO>();
    }

    public class MesMaterialesClubDTO
    {
        /// <summary>«yyyy-MM».</summary>
        public string Mes { get; set; }
        /// <summary>«Febrero 2027».</summary>
        public string Nombre { get; set; }
        public List<FamiliaMaterialesClubDTO> Familias { get; set; } = new List<FamiliaMaterialesClubDTO>();
    }

    public class FamiliaMaterialesClubDTO
    {
        /// <summary>El número de la familia en Nesto; null en «Todas las marcas».</summary>
        public string Familia { get; set; }
        /// <summary>El nombre de la carpeta (= la descripción de la familia).</summary>
        public string Nombre { get; set; }
        public bool TodasLasMarcas { get; set; }
        public List<FicheroMaterialClubDTO> Ficheros { get; set; } = new List<FicheroMaterialClubDTO>();
    }

    public class FicheroMaterialClubDTO
    {
        /// <summary>«mes/marca/fichero»: lo que se pasa en ?ruta= para descargarlo.</summary>
        public string Ruta { get; set; }
        public string Nombre { get; set; }
        /// <summary>Imagen, Video o Pdf.</summary>
        public string Tipo { get; set; }
        public long Tamano { get; set; }
        public DateTime? Modificado { get; set; }
        /// <summary>La dirección relativa para descargarlo: «api/Club/Materiales/Descargar?ruta=…» (con el token, como todo).</summary>
        public string Descargar { get; set; }
    }

    public class ResultadoDescargaMaterialClub
    {
        public int Http { get; set; }
        public string Mensaje { get; set; }
        public string Nombre { get; set; }
        /// <summary>Solo con Http 200; quien lo manda lo libera.</summary>
        public DescargaMaterialClub Descarga { get; set; }
    }

    /// <summary>GET api/Club/Materiales/Diagnostico (Dirección e Informática).</summary>
    public class DiagnosticoMaterialesClubDTO
    {
        public bool Interruptor { get; set; }
        public bool ClubActivo { get; set; }
        public DateTime FechaVigor { get; set; }
        public string Sitio { get; set; }
        public string Biblioteca { get; set; }
        public string Carpeta { get; set; }
        public int Meses { get; set; }
        public string MesEnCurso { get; set; }
        /// <summary>Qué aplicación de Graph lee (sin secretos); null si faltan las credenciales.</summary>
        public string Aplicacion { get; set; }
        /// <summary>Ok, SinConfiguracion, SinPermiso, NoEncontrado o Error.</summary>
        public string Estado { get; set; }
        public string Motivo { get; set; }
        public int? Http { get; set; }
        public DateTime? LeidoEl { get; set; }
        public string PermisoNecesario { get; set; } = ServicioMaterialesClub.PERMISO_NECESARIO;
        public List<CarpetaMesMaterialesClub> MesesEncontrados { get; set; } = new List<CarpetaMesMaterialesClub>();
        public List<CarpetaSinFamiliaMaterialesClub> CarpetasSinFamilia { get; set; } = new List<CarpetaSinFamiliaMaterialesClub>();
        /// <summary>Por mes leído: las marcas que casan y cuántos ficheros tiene cada una.</summary>
        public List<string> MarcasCasadas { get; set; } = new List<string>();
        public int Ficheros { get; set; }
        public List<IgnoradoMaterialClub> Ignorados { get; set; } = new List<IgnoradoMaterialClub>();
    }

    // ------------------------------------------------------------------ el servicio

    /// <summary>Caché de los materiales (una para producción; los tests usan la suya).</summary>
    public class CacheMaterialesClub
    {
        public static readonly CacheMaterialesClub Global = new CacheMaterialesClub();

        internal readonly ConcurrentDictionary<string, (LecturaMaterialesClub Lectura, DateTime CaducaUtc)> Lecturas =
            new ConcurrentDictionary<string, (LecturaMaterialesClub, DateTime)>(StringComparer.OrdinalIgnoreCase);
        internal readonly ConcurrentDictionary<string, (List<FamiliaMaterialesClub> Familias, DateTime CaducaUtc)> Familias =
            new ConcurrentDictionary<string, (List<FamiliaMaterialesClub>, DateTime)>(StringComparer.OrdinalIgnoreCase);
        internal readonly SemaphoreSlim Cerrojo = new SemaphoreSlim(1, 1);
        internal string UltimoProblemaRegistrado;

        public void Vaciar()
        {
            Lecturas.Clear();
            Familias.Clear();
        }
    }

    /// <summary>
    /// Los materiales de difusión (22/12/26): interruptor Club.MaterialesDifusion → EL punto de consulta del nivel
    /// (<see cref="IServicioClub.NivelVigente"/>, socia con beneficios) → SharePoint por <see cref="ILectorMaterialesClub"/> con caché de 15
    /// minutos (2 si ha fallado) → LA regla. Nunca lanza: un fallo de SharePoint es «no disponible» para la clienta y UNA línea en ELMAH
    /// cada vez que el problema cambia (no en cada petición).
    /// </summary>
    public class ServicioMaterialesClub
    {
        public const string PREFIJO = ServicioClub.PREFIJO + " [Materiales de difusión]";
        public static readonly TimeSpan DURACION_CACHE = TimeSpan.FromMinutes(15);
        public static readonly TimeSpan DURACION_CACHE_FALLO = TimeSpan.FromMinutes(2);
        public static readonly TimeSpan DURACION_CACHE_FAMILIAS = TimeSpan.FromHours(1);

        public const string ESTADO_OK = "Ok";
        public const string ESTADO_APAGADO = "Apagado";
        public const string ESTADO_SIN_NIVEL = "SinNivel";
        public const string ESTADO_SUSPENDIDA = "Suspendida";
        public const string ESTADO_NO_DISPONIBLE = "NoDisponible";

        public const string MENSAJE_APAGADO = "Los materiales para redes sociales del club todavía no están disponibles.";
        public const string MENSAJE_SIN_NIVEL = "Los materiales para redes sociales son un beneficio de las clientas Oro y Platino del club.";
        public const string MENSAJE_SUSPENDIDA = "Sus beneficios del club están en pausa por un pago pendiente. En cuanto quede resuelto, podrá descargar los materiales.";
        public const string MENSAJE_NO_DISPONIBLE = "Ahora mismo no podemos mostrarle los materiales. Inténtelo de nuevo más tarde.";
        public const string MENSAJE_SIN_MATERIALES = "Todavía no hay materiales este mes. Vuelva a mirarlo más adelante.";
        public const string MENSAJE_NO_ENCONTRADO = "Ese material ya no está disponible.";
        public const string MENSAJE_DESCARGA_FALLA = "Ahora mismo no podemos descargar el material. Inténtelo de nuevo más tarde.";

        public const string PERMISO_NECESARIO = "Permiso de APLICACIÓN «Sites.Selected» de Microsoft Graph (con consentimiento de administrador) en la " +
            "aplicación de Entra que lee (la del buzón de Compras salvo que se pongan las claves ClubMateriales*), y después la concesión «read» de esa " +
            "aplicación sobre el sitio comitecoordinacion: POST https://graph.microsoft.com/v1.0/sites/{id del sitio}/permissions con " +
            "{\"roles\":[\"read\"],\"grantedToIdentities\":[{\"application\":{\"id\":\"{ClientId}\",\"displayName\":\"NestoAPI\"}}]} " +
            "hecho por un administrador (Graph Explorer con Sites.FullControl.All).";

        private readonly Func<string, ParametrosClub> parametros;
        private readonly IServicioClub club;
        private readonly ILectorMaterialesClub lector;
        private readonly ILectorFamiliasMaterialesClub familias;
        private readonly Func<DateTime> ahoraMadrid;
        private readonly Action<Exception> registrarError;
        private readonly CacheMaterialesClub cache;
        private readonly string motivoSinLector;

        public ServicioMaterialesClub(Func<string, ParametrosClub> parametros, IServicioClub club, ILectorMaterialesClub lector,
            ILectorFamiliasMaterialesClub familias, Func<DateTime> ahoraMadrid = null, Action<Exception> registrarError = null,
            CacheMaterialesClub cache = null, string motivoSinLector = null)
        {
            this.parametros = parametros ?? (e => new ParametrosClub());
            this.club = club;
            this.lector = lector;
            this.familias = familias;
            this.ahoraMadrid = ahoraMadrid ?? ServicioClub.AhoraMadrid;
            this.registrarError = registrarError ?? (ex => ElmahHelper.Log(ex));
            this.cache = cache ?? new CacheMaterialesClub();
            this.motivoSinLector = motivoSinLector ?? "Faltan las credenciales de la aplicación de Graph en secretos.config.";
        }

        public static ServicioMaterialesClub Produccion(ServicioClub servicioClub)
        {
            ILectorMaterialesClub lector = LectorMaterialesClubGraph.DesdeConfiguracion(clave => System.Configuration.ConfigurationManager.AppSettings[clave]);
            return new ServicioMaterialesClub(e => servicioClub.Parametros(e), servicioClub, lector, new LectorFamiliasMaterialesClubEf(),
                cache: CacheMaterialesClub.Global, motivoSinLector: LectorMaterialesClubGraph.MOTIVO_SIN_CREDENCIALES)
            {
                ApuntarBeneficio = a => RegistroBeneficiosClub.Apuntar(a)
            };
        }

        /// <summary>
        /// Carlos 22/12/26: descargar los materiales cuenta como beneficio disfrutado (clave ContenidoRedes en «Mi club»). UN apunte por
        /// clienta, mes y marca (la referencia lo hace idempotente: bajarse las veinte fotos de una marca es un beneficio, no veinte). Sin
        /// asignar (los tests) no se apunta. El registro nunca lanza y, si lanzara, la descarga sale igual.
        /// </summary>
        public Action<ApunteBeneficioClub> ApuntarBeneficio { get; set; }

        internal static ApunteBeneficioClub ApunteDescarga(ClientaMaterialesClub clienta, MesMaterialesClub mes, MarcaMaterialesClub marca, DateTime ahora)
        {
            return new ApunteBeneficioClub
            {
                Empresa = clienta.Empresa,
                Cliente = clienta.Cliente,
                Titular = string.IsNullOrWhiteSpace(clienta.Titular) ? clienta.Cliente : clienta.Titular,
                Nivel = ReglaNivelClubTienda.Texto(clienta.Nivel),
                Clave = ClavesBeneficioClub.CONTENIDO_REDES,
                Fecha = ahora,
                Detalle = $"Materiales para redes de {ReglaMaterialesClub.NombreMes(mes.Mes)}: {marca.Carpeta?.Trim()}",
                Origen = OrigenesBeneficioClub.AUTOMATICO,
                Referencia = $"Materiales {mes.Mes.ToString("yyyy-MM", CultureInfo.InvariantCulture)} {marca.Carpeta?.Trim()}",
                Usuario = "App"
            };
        }

        private void ApuntarDescarga(ClientaMaterialesClub clienta, List<MesMaterialesClub> visibles, FicheroMaterialClub fichero)
        {
            if (ApuntarBeneficio == null)
            {
                return;
            }
            try
            {
                foreach (MesMaterialesClub mes in visibles)
                {
                    MarcaMaterialesClub marca = mes.Marcas.FirstOrDefault(x => x.Ficheros.Contains(fichero));
                    if (marca != null)
                    {
                        ApuntarBeneficio(ApunteDescarga(clienta, mes, marca, ahoraMadrid()));
                        return;
                    }
                }
            }
            catch (Exception ex)
            {
                Registrar($"no se ha podido apuntar el beneficio de la descarga del cliente {clienta?.Cliente}", ex);
            }
        }

        private ParametrosClub Parametros(string empresa)
        {
            try
            {
                return parametros(empresa) ?? new ParametrosClub();
            }
            catch (Exception ex)
            {
                Registrar("no se han podido leer los parámetros del club (se da por apagado)", ex);
                return new ParametrosClub();
            }
        }

        private static MaterialesClubDTO Sin(string estado, string motivo, string nivel = "") =>
            new MaterialesClubDTO { Estado = estado, Disponible = false, Motivo = motivo, Nivel = nivel ?? string.Empty };

        /// <summary>
        /// Lo que puede ver la clienta: null en <c>catalogo</c> si no hay nada que enseñar, con el DTO que lo explica. Común al listado y a la
        /// descarga (la descarga no puede pedir nada que el listado no enseñe).
        /// </summary>
        private async Task<(MaterialesClubDTO Sin, CatalogoMaterialesClub Catalogo, ClientaMaterialesClub Clienta, LecturaMaterialesClub Lectura)>
            LoQueVe(string empresa, string cliente)
        {
            ParametrosClub p = Parametros(empresa);
            if (!p.MaterialesDifusion)
            {
                return (Sin(ESTADO_APAGADO, MENSAJE_APAGADO), null, null, null);
            }
            NivelVigenteClub nivel;
            try
            {
                nivel = club?.NivelVigente(empresa, cliente) ?? NivelVigenteClub.Sin(null);
            }
            catch (Exception ex)
            {
                Registrar($"no se ha podido saber el nivel del cliente {cliente}", ex);
                nivel = NivelVigenteClub.Sin(null);
            }
            string textoNivel = ReglaNivelClubTienda.Texto(nivel.Nivel) ?? string.Empty;
            if (!nivel.Sabido || nivel.Nivel == NivelClub.Ninguno)
            {
                return (Sin(ESTADO_SIN_NIVEL, MENSAJE_SIN_NIVEL), null, null, null);
            }
            if (nivel.Suspendido)
            {
                return (Sin(ESTADO_SUSPENDIDA, MENSAJE_SUSPENDIDA, textoNivel), null, null, null);
            }
            DateTime hoy = ahoraMadrid();
            (LecturaMaterialesClub lectura, CatalogoMaterialesClub catalogo) = await Catalogo(empresa, p, hoy, diagnostico: false, refrescar: false)
                .ConfigureAwait(false);
            if (catalogo == null)
            {
                return (Sin(ESTADO_NO_DISPONIBLE, MENSAJE_NO_DISPONIBLE, textoNivel), null, null, lectura);
            }
            var clienta = new ClientaMaterialesClub { Empresa = empresa, Cliente = cliente, Titular = nivel.Titular, Nivel = nivel.Nivel };
            return (null, catalogo, clienta, lectura);
        }

        /// <summary>Los meses visibles con sus marcas visibles para la clienta y al menos un fichero.</summary>
        private static List<MesMaterialesClub> Visibles(CatalogoMaterialesClub catalogo, ClientaMaterialesClub clienta) =>
            catalogo.Meses.Where(m => m.Visible)
                .Select(m => new MesMaterialesClub
                {
                    Carpeta = m.Carpeta,
                    Mes = m.Mes,
                    Visible = true,
                    Marcas = m.Marcas.Where(x => x.Ficheros.Count > 0 && ReglaFamiliasVisiblesClub.Ve(x, clienta)).ToList()
                })
                .Where(m => m.Marcas.Count > 0)
                .ToList();

        public async Task<MaterialesClubDTO> Leer(string empresa, string cliente)
        {
            try
            {
                var (sin, catalogo, clienta, _) = await LoQueVe(empresa, cliente).ConfigureAwait(false);
                if (sin != null)
                {
                    return sin;
                }
                List<MesMaterialesClub> meses = Visibles(catalogo, clienta);
                return new MaterialesClubDTO
                {
                    Estado = ESTADO_OK,
                    Disponible = true,
                    Nivel = ReglaNivelClubTienda.Texto(clienta.Nivel) ?? string.Empty,
                    Motivo = meses.Count == 0 ? MENSAJE_SIN_MATERIALES : null,
                    Meses = meses.Select(m => new MesMaterialesClubDTO
                    {
                        Mes = m.Mes.ToString("yyyy-MM", CultureInfo.InvariantCulture),
                        Nombre = ReglaMaterialesClub.NombreMes(m.Mes),
                        Familias = m.Marcas.Select(x => new FamiliaMaterialesClubDTO
                        {
                            Familia = x.FamiliaNumero,
                            Nombre = x.Carpeta,
                            TodasLasMarcas = x.TodasLasMarcas,
                            Ficheros = x.Ficheros.Select(f => new FicheroMaterialClubDTO
                            {
                                Ruta = f.Ruta,
                                Nombre = f.Nombre,
                                Tipo = f.Tipo,
                                Tamano = f.Tamano,
                                Modificado = f.Modificado,
                                Descargar = "api/Club/Materiales/Descargar?ruta=" + Uri.EscapeDataString(f.Ruta)
                            }).ToList()
                        }).ToList()
                    }).ToList()
                };
            }
            catch (Exception ex)
            {
                Registrar($"no se han podido montar los materiales del cliente {cliente}", ex);
                return Sin(ESTADO_NO_DISPONIBLE, MENSAJE_NO_DISPONIBLE);
            }
        }

        public async Task<ResultadoDescargaMaterialClub> Descargar(string empresa, string cliente, string ruta)
        {
            string mal = ReglaMaterialesClub.ValidarRuta(ruta);
            if (mal != null)
            {
                return new ResultadoDescargaMaterialClub { Http = 400, Mensaje = mal };
            }
            try
            {
                var (sin, catalogo, clienta, lectura) = await LoQueVe(empresa, cliente).ConfigureAwait(false);
                if (sin != null)
                {
                    return new ResultadoDescargaMaterialClub { Http = sin.Estado == ESTADO_NO_DISPONIBLE ? 503 : 403, Mensaje = sin.Motivo };
                }
                List<MesMaterialesClub> visibles = Visibles(catalogo, clienta);
                FicheroMaterialClub fichero = visibles
                    .SelectMany(m => m.Marcas).SelectMany(x => x.Ficheros)
                    .FirstOrDefault(f => string.Equals(f.Ruta, ruta, StringComparison.OrdinalIgnoreCase));
                if (fichero == null || string.IsNullOrEmpty(fichero.Id))
                {
                    return new ResultadoDescargaMaterialClub { Http = 404, Mensaje = MENSAJE_NO_ENCONTRADO };
                }
                DescargaMaterialClub descarga = await lector.Descargar(lectura.DriveId, fichero.Id).ConfigureAwait(false);
                if (descarga == null || descarga.Estado != EstadoLecturaMaterialesClub.Ok || descarga.Contenido == null)
                {
                    descarga?.Dispose();
                    if (descarga?.Estado == EstadoLecturaMaterialesClub.NoEncontrado)
                    {
                        // Lo han quitado de SharePoint después de leerlo: la próxima vez se lee de nuevo
                        cache.Lecturas.Clear();
                        return new ResultadoDescargaMaterialClub { Http = 404, Mensaje = MENSAJE_NO_ENCONTRADO };
                    }
                    RegistrarProblema("Descarga", descarga?.Estado ?? EstadoLecturaMaterialesClub.Error, descarga?.Http,
                        $"no se ha podido descargar «{ruta}»: {descarga?.Motivo}");
                    return new ResultadoDescargaMaterialClub { Http = 503, Mensaje = MENSAJE_DESCARGA_FALLA };
                }
                descarga.Mime = string.IsNullOrWhiteSpace(descarga.Mime) || descarga.Mime.StartsWith("application/octet-stream", StringComparison.OrdinalIgnoreCase)
                    ? fichero.Mime
                    : descarga.Mime;
                ApuntarDescarga(clienta, visibles, fichero);
                return new ResultadoDescargaMaterialClub { Http = 200, Nombre = fichero.Nombre, Descarga = descarga };
            }
            catch (Exception ex)
            {
                Registrar($"no se ha podido descargar «{ruta}» para el cliente {cliente}", ex);
                return new ResultadoDescargaMaterialClub { Http = 503, Mensaje = MENSAJE_DESCARGA_FALLA };
            }
        }

        public async Task<DiagnosticoMaterialesClubDTO> Diagnostico(string empresa, bool refrescar)
        {
            ParametrosClub p = Parametros(empresa);
            UbicacionMaterialesClub ubicacion = UbicacionMaterialesClub.Desde(p);
            DateTime hoy = ahoraMadrid();
            var dto = new DiagnosticoMaterialesClubDTO
            {
                Interruptor = p.MaterialesDifusion,
                ClubActivo = p.Activo,
                FechaVigor = p.FechaVigor,
                Sitio = ubicacion.Sitio,
                Biblioteca = ubicacion.Biblioteca ?? "(la de documentos por defecto del sitio)",
                Carpeta = ubicacion.Carpeta,
                Meses = p.MaterialesMeses,
                MesEnCurso = ReglaMaterialesClub.MesEnCurso(hoy).ToString("yyyy-MM", CultureInfo.InvariantCulture),
                Aplicacion = lector?.Descripcion
            };
            try
            {
                (LecturaMaterialesClub lectura, CatalogoMaterialesClub catalogo) = await Catalogo(empresa, p, hoy, diagnostico: true, refrescar: refrescar)
                    .ConfigureAwait(false);
                dto.Estado = lectura?.Estado.ToString() ?? EstadoLecturaMaterialesClub.Error.ToString();
                dto.Motivo = lectura?.Motivo;
                dto.Http = lectura?.Http;
                dto.LeidoEl = lectura == null ? (DateTime?)null : lectura.LeidoUtc.ToLocalTime();
                if (catalogo != null)
                {
                    dto.MesesEncontrados = catalogo.CarpetasMes;
                    dto.CarpetasSinFamilia = catalogo.CarpetasSinFamilia;
                    dto.Ignorados = catalogo.Ignorados;
                    dto.MarcasCasadas = catalogo.Meses.SelectMany(m => m.Marcas.Select(x =>
                        $"{m.Carpeta} / {x.Carpeta} → {(x.TodasLasMarcas ? "todas las clientas" : "familia " + x.FamiliaNumero)} ({x.Ficheros.Count} ficheros)")).ToList();
                    dto.Ficheros = catalogo.Meses.Sum(m => m.Marcas.Sum(x => x.Ficheros.Count));
                }
            }
            catch (Exception ex)
            {
                Registrar("no se ha podido hacer el diagnóstico", ex);
                dto.Estado = EstadoLecturaMaterialesClub.Error.ToString();
                dto.Motivo = ex.Message;
            }
            return dto;
        }

        /// <summary>
        /// La lectura (de la caché o de SharePoint) y el catálogo montado con las familias. Catálogo null si la lectura o las familias han
        /// fallado (eso ya está en ELMAH, una vez).
        /// </summary>
        private async Task<(LecturaMaterialesClub Lectura, CatalogoMaterialesClub Catalogo)> Catalogo(string empresa, ParametrosClub p, DateTime hoy,
            bool diagnostico, bool refrescar)
        {
            UbicacionMaterialesClub ubicacion = UbicacionMaterialesClub.Desde(p);
            int meses = p.MaterialesMeses;
            LecturaMaterialesClub lectura = await Lectura(ubicacion, hoy, meses, diagnostico, refrescar).ConfigureAwait(false);
            if (lectura.Estado != EstadoLecturaMaterialesClub.Ok)
            {
                return (lectura, null);
            }
            List<FamiliaMaterialesClub> lista = Familias(empresa);
            if (lista == null)
            {
                return (LecturaMaterialesClub.Fallo(EstadoLecturaMaterialesClub.Error, "No se han podido leer las familias de Nesto."), null);
            }
            return (lectura, ReglaMaterialesClub.Construir(lectura.Elementos, lista, hoy, meses));
        }

        private async Task<LecturaMaterialesClub> Lectura(UbicacionMaterialesClub ubicacion, DateTime hoy, int meses, bool diagnostico, bool refrescar)
        {
            if (lector == null)
            {
                var sinLector = LecturaMaterialesClub.Fallo(EstadoLecturaMaterialesClub.SinConfiguracion, motivoSinLector);
                RegistrarProblema("Lectura", sinLector.Estado, null, sinLector.Motivo);
                return sinLector;
            }
            string clave = $"{(diagnostico ? "D" : "A")}|{ubicacion.Clave}|{ReglaMaterialesClub.MesEnCurso(hoy):yyyy-MM}|{meses}";
            if (!refrescar && cache.Lecturas.TryGetValue(clave, out var guardada) && DateTime.UtcNow < guardada.CaducaUtc)
            {
                return guardada.Lectura;
            }
            await cache.Cerrojo.WaitAsync().ConfigureAwait(false);
            try
            {
                if (!refrescar && cache.Lecturas.TryGetValue(clave, out guardada) && DateTime.UtcNow < guardada.CaducaUtc)
                {
                    return guardada.Lectura;
                }
                Func<string, bool> leerMes = diagnostico
                    ? (Func<string, bool>)(c => ReglaMaterialesClub.LeerParaDiagnostico(c, hoy, meses))
                    : (c => ReglaMaterialesClub.LeerParaClientas(c, hoy, meses));
                LecturaMaterialesClub lectura;
                try
                {
                    lectura = await lector.Leer(ubicacion, leerMes).ConfigureAwait(false)
                        ?? LecturaMaterialesClub.Fallo(EstadoLecturaMaterialesClub.Error, "El lector no ha devuelto nada.");
                }
                catch (Exception ex)
                {
                    lectura = LecturaMaterialesClub.Fallo(EstadoLecturaMaterialesClub.Error, ex.Message);
                }
                if (lectura.LeidoUtc == default(DateTime))
                {
                    lectura.LeidoUtc = DateTime.UtcNow;
                }
                if (lectura.Estado == EstadoLecturaMaterialesClub.Ok)
                {
                    cache.UltimoProblemaRegistrado = null;
                }
                else
                {
                    RegistrarProblema("Lectura", lectura.Estado, lectura.Http, lectura.Motivo);
                }
                cache.Lecturas[clave] = (lectura, DateTime.UtcNow + (lectura.Estado == EstadoLecturaMaterialesClub.Ok ? DURACION_CACHE : DURACION_CACHE_FALLO));
                return lectura;
            }
            finally
            {
                cache.Cerrojo.Release();
            }
        }

        private List<FamiliaMaterialesClub> Familias(string empresa)
        {
            if (cache.Familias.TryGetValue(empresa ?? string.Empty, out var guardadas) && DateTime.UtcNow < guardadas.CaducaUtc)
            {
                return guardadas.Familias;
            }
            try
            {
                List<FamiliaMaterialesClub> lista = familias?.Leer(empresa) ?? new List<FamiliaMaterialesClub>();
                cache.Familias[empresa ?? string.Empty] = (lista, DateTime.UtcNow + DURACION_CACHE_FAMILIAS);
                return lista;
            }
            catch (Exception ex)
            {
                RegistrarProblema("Familias", EstadoLecturaMaterialesClub.Error, null, "no se han podido leer las familias: " + ex.Message);
                return null;
            }
        }

        /// <summary>A ELMAH solo cuando el problema cambia (no en cada petición mientras siga igual).</summary>
        private void RegistrarProblema(string donde, EstadoLecturaMaterialesClub estado, int? http, string motivo)
        {
            string clave = $"{donde}|{estado}|{http}";
            if (string.Equals(cache.UltimoProblemaRegistrado, clave, StringComparison.Ordinal))
            {
                return;
            }
            cache.UltimoProblemaRegistrado = clave;
            try
            {
                registrarError(new Exception($"{PREFIJO} {donde}: {estado}{(http.HasValue ? " (HTTP " + http + ")" : string.Empty)}. {motivo} " +
                    "(no se vuelve a apuntar mientras siga igual; GET api/Club/Materiales/Diagnostico)"));
            }
            catch
            {
                // nunca romper
            }
        }

        private void Registrar(string que, Exception ex)
        {
            try
            {
                registrarError(new Exception($"{PREFIJO} {que}: {ex?.Message}", ex));
            }
            catch
            {
                // nunca romper
            }
        }
    }
}
