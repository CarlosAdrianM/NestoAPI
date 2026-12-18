using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.Linq;

namespace NestoAPI.Infraestructure.Buscador.Asesor
{
    /// <summary>Las claves de los textos (instrucciones al modelo) que viven en dbo.BuscadorAsesorTextos.</summary>
    public static class TextosAsesor
    {
        public const string ENTENDER = "ENTENDER";
        public const string ELEGIR = "ELEGIR";
        public const string REPASO = "REPASO";
        public const string SIGUE = "SIGUE";
        /// <summary>Si la persona pide que le recomienden algo o tiene una duda (cómo se usa, si es compatible, si es normal…).</summary>
        public const string CLASE = "CLASE";
        /// <summary>La respuesta directa a una duda.</summary>
        public const string DUDA = "DUDA";
        /// <summary>Comprueba que la frase en la que se apoya un «sí» dice de verdad lo que se pregunta.</summary>
        public const string JUEZ = "JUEZ";
        /// <summary>Lo que se añade a la duda cuando el juez dice que no consta; «{0}» es lo que se pregunta.</summary>
        public const string DUDA_REPASO = "DUDA_REPASO";
        /// <summary>La expresión regular de la medicación o enfermedad con la que se corta sin preguntar al modelo (un dato, no una instrucción).</summary>
        public const string MEDICACION = "MEDICACION";
        /// <summary>Lo que se añade al mensaje de ELEGIR cuando la persona pide «sin X»; «{0}» son los ingredientes (v4).</summary>
        public const string NOTA_SIN = "NOTA_SIN";
        /// <summary>Las familias de ingredientes en JSON (ingrediente → los que hay que evitar con él), un dato, no una instrucción (v4).</summary>
        public const string FAMILIAS_INGREDIENTES = "FAMILIAS_INGREDIENTES";

        public const string MARCADOR_DUDA_REPASO = "{0}";
        public const string MARCADOR_NOTA_SIN = "{0}";

        public static readonly IReadOnlyList<string> TODOS = new[] { ENTENDER, ELEGIR, REPASO, SIGUE, CLASE, DUDA, JUEZ, DUDA_REPASO, MEDICACION, NOTA_SIN, FAMILIAS_INGREDIENTES };

        /// <summary>
        /// Las instrucciones para redactar una propuesta de criterio a partir de lo que dijeron los jugadores (18/12/26). NO es de las que
        /// necesita el asesor para contestar (no está en <see cref="TODOS"/>): sin ella las propuestas se quedan sin redactar y el asesor
        /// sigue igual.
        /// </summary>
        public const string CRITERIO = "CRITERIO";

        /// <summary>Las que se pueden importar: las del asesor y las opcionales.</summary>
        public static readonly IReadOnlyList<string> IMPORTABLES = TODOS.Concat(new[] { CRITERIO }).ToList();
    }

    /// <summary>Un producto del catálogo del asesor: la ficha importada y lo que se lee EN VIVO de la tabla de productos.</summary>
    public class ProductoAsesor
    {
        public string Producto { get; set; }
        public string Nombre { get; set; }
        public string Grupo { get; set; }
        public string Subgrupo { get; set; }
        public string Familia { get; set; }
        public double Pvp { get; set; }
        public int Estado { get; set; }
        public bool Exclusivo { get; set; }
        public int? Tamano { get; set; }
        /// <summary>Productos.UnidadMedida (para la tarjeta; no interviene en la búsqueda).</summary>
        public string UnidadMedida { get; set; }
        /// <summary>El texto de la ficha (limpio).</summary>
        public string Texto { get; set; }
        /// <summary>El resumen de la ficha (dict del prototipo, «r»), o null.</summary>
        public JObject Resumen { get; set; }
        /// <summary>La ficha de venta de un aparato, o null.</summary>
        public JObject Venta { get; set; }

        public bool EsAparato => Grupo == "APA" || Grupo == "ACP";
    }

    /// <summary>Un criterio (de protocolos, cursos o personas) ya normalizado como en el prototipo.</summary>
    public class CriterioAsesor
    {
        public string Clave { get; set; }
        public string Origen { get; set; }
        public JObject Datos { get; set; }
        /// <summary><c>c.get('quien')</c>: los criterios de personas de nuestro equipo.</summary>
        public bool EsDePersona => TextoPython.Verdad(TextoPython.Get(Datos, "quien"));
        public string Pregunta => TextoPython.Verdad(TextoPython.Get(Datos, "pregunta")) ? TextoPython.Str(TextoPython.Get(Datos, "pregunta")) : null;
        /// <summary>Un aviso o contraindicación: tiene «seguridad» o su sentido es «evitar».</summary>
        public bool EsAviso => TextoPython.Verdad(TextoPython.Get(Datos, "seguridad")) || TextoPython.Cadena(TextoPython.Get(Datos, "sentido")) == "evitar";

        /// <summary>
        /// La normalización que hace el prototipo al cargar: zonas (o zona, o una sola cadena) como lista, perfil y su piel, y las necesidades
        /// siempre como lista. Devuelve una copia.
        /// </summary>
        public static JObject Normalizar(JObject datos)
        {
            JObject c = (JObject)(datos ?? new JObject()).DeepClone();
            JToken z = TextoPython.GetO(c, "zonas", TextoPython.GetO(c, "zona", new JArray()));
            c["zonas"] = z.Type == JTokenType.String ? new JArray(z) : z;
            JToken perfil = TextoPython.GetO(c, "perfil", new JObject());
            if (!(perfil is JObject))
            {
                perfil = new JObject();
            }
            perfil["piel"] = TextoPython.GetO(perfil, "piel", new JArray());
            c["perfil"] = perfil;
            JToken nec = TextoPython.GetO(c, "necesidades", new JArray());
            c["necesidades"] = nec.Type == JTokenType.String ? new JArray(nec) : nec;
            return c;
        }
    }

    /// <summary>Lo que se lee de la BD para montar el catálogo (sin vectores).</summary>
    public class DatosCatalogoAsesor
    {
        public List<ProductoAsesor> Productos { get; set; } = new List<ProductoAsesor>();
        /// <summary>Fichas activas cuyo producto está anulado (estado &lt; 0) o no existe: fuera.</summary>
        public List<string> FichasFuera { get; set; } = new List<string>();
        public List<CriterioAsesor> Criterios { get; set; } = new List<CriterioAsesor>();
        /// <summary>Clave → (versión, texto) de los textos vigentes.</summary>
        public Dictionary<string, TextoVigenteAsesor> Textos { get; set; } = new Dictionary<string, TextoVigenteAsesor>(StringComparer.OrdinalIgnoreCase);
    }

    public class TextoVigenteAsesor
    {
        public string Clave { get; set; }
        public int Version { get; set; }
        public string Texto { get; set; }
    }

    /// <summary>Tipos de vector en dbo.BuscadorAsesorVectores.</summary>
    public static class TiposVectorAsesor
    {
        public const string PRODUCTO = "P";
        public const string CRITERIO = "C";
    }

    public class HuellaVectorAsesor
    {
        public string Tipo { get; set; }
        public string Clave { get; set; }
        public string Huella { get; set; }
        public string Modelo { get; set; }
    }

    public class VectorAsesor : HuellaVectorAsesor
    {
        public float[] Vector { get; set; }

        public static byte[] ABytes(float[] v)
        {
            byte[] b = new byte[v.Length * 4];
            Buffer.BlockCopy(v, 0, b, 0, b.Length);
            if (!BitConverter.IsLittleEndian)
            {
                throw new PlatformNotSupportedException("Se esperaba una máquina little-endian.");
            }
            return b;
        }

        public static float[] DeBytes(byte[] b)
        {
            if (b == null || b.Length % 4 != 0)
            {
                return null;
            }
            float[] v = new float[b.Length / 4];
            Buffer.BlockCopy(b, 0, v, 0, b.Length);
            return v;
        }
    }

    /// <summary>
    /// EL catálogo en memoria, inmutable: productos con su vector, criterios con el suyo, los textos vigentes y el léxico precalculado. Se
    /// monta una vez y se comparte entre peticiones.
    /// </summary>
    public class CatalogoAsesor
    {
        public IReadOnlyList<ProductoAsesor> Productos { get; private set; }
        public IReadOnlyList<float[]> VectoresProductos { get; private set; }
        public IReadOnlyList<CriterioAsesor> Criterios { get; private set; }
        public IReadOnlyList<float[]> VectoresCriterios { get; private set; }
        public IReadOnlyDictionary<string, TextoVigenteAsesor> Textos { get; private set; }
        public LexicoAsesor Lexico { get; private set; }
        /// <summary>Por producto, nombre + ficha + activos sin tildes y en minúsculas (lo que mira «lleva» de los filtros v4).</summary>
        public IReadOnlyList<string> PlanosLleva { get; private set; }
        /// <summary>Por producto, nombre + ficha sin tildes y en minúsculas (lo que mira «confirma» de los filtros v4).</summary>
        public IReadOnlyList<string> PlanosConfirma { get; private set; }
        /// <summary>Los índices de los criterios que son avisos o contraindicaciones (<see cref="CriterioAsesor.EsAviso"/>), en su orden.</summary>
        public IReadOnlyList<int> IndicesAvisos { get; private set; }
        public int Dimension { get; private set; }
        /// <summary>Productos y criterios activos que se han quedado fuera por no tener vector.</summary>
        public int ProductosSinVector { get; private set; }
        public int CriteriosSinVector { get; private set; }
        public int FichasFuera { get; private set; }
        /// <summary>Los vectores con los que se montó, por (tipo, clave), para reutilizarlos en la siguiente carga si no han cambiado.</summary>
        internal IReadOnlyDictionary<string, VectorAsesor> VectoresPorClave { get; private set; }
        public DateTime CargadoUtc { get; internal set; }

        public string Texto(string clave) => Textos.TryGetValue(clave, out TextoVigenteAsesor t) ? t.Texto : null;

        public string Versiones => string.Join(";", Textos.Values.Where(t => !string.Equals(t.Clave, TextosAsesor.CRITERIO, StringComparison.OrdinalIgnoreCase))
            .OrderBy(t => t.Clave, StringComparer.Ordinal).Select(t => t.Clave + ":" + t.Version));

        internal static string ClaveVector(string tipo, string clave) => tipo + "|" + clave;

        /// <summary>Monta el catálogo. Lo que no tiene vector (o lo tiene de otra dimensión) se queda fuera y se cuenta.</summary>
        public static CatalogoAsesor Construir(DatosCatalogoAsesor datos, IEnumerable<VectorAsesor> vectores)
        {
            Dictionary<string, VectorAsesor> porClave = new Dictionary<string, VectorAsesor>(StringComparer.Ordinal);
            foreach (VectorAsesor v in vectores ?? Enumerable.Empty<VectorAsesor>())
            {
                if (v?.Vector != null && v.Vector.Length > 0)
                {
                    porClave[ClaveVector(v.Tipo, v.Clave)] = v;
                }
            }
            int dimension = porClave.Values.GroupBy(v => v.Vector.Length).OrderByDescending(g => g.Count()).Select(g => g.Key).FirstOrDefault();

            List<ProductoAsesor> productos = new List<ProductoAsesor>();
            List<float[]> vp = new List<float[]>();
            int productosSinVector = 0;
            foreach (ProductoAsesor p in datos?.Productos ?? new List<ProductoAsesor>())
            {
                if (porClave.TryGetValue(ClaveVector(TiposVectorAsesor.PRODUCTO, p.Producto), out VectorAsesor v) && v.Vector.Length == dimension)
                {
                    productos.Add(p);
                    vp.Add(v.Vector);
                }
                else
                {
                    productosSinVector++;
                }
            }
            List<CriterioAsesor> criterios = new List<CriterioAsesor>();
            List<float[]> vc = new List<float[]>();
            int criteriosSinVector = 0;
            foreach (CriterioAsesor c in datos?.Criterios ?? new List<CriterioAsesor>())
            {
                if (porClave.TryGetValue(ClaveVector(TiposVectorAsesor.CRITERIO, c.Clave), out VectorAsesor v) && v.Vector.Length == dimension)
                {
                    criterios.Add(c);
                    vc.Add(v.Vector);
                }
                else
                {
                    criteriosSinVector++;
                }
            }
            return new CatalogoAsesor
            {
                Productos = productos,
                VectoresProductos = vp,
                Criterios = criterios,
                VectoresCriterios = vc,
                Textos = new Dictionary<string, TextoVigenteAsesor>(datos?.Textos ?? new Dictionary<string, TextoVigenteAsesor>(), StringComparer.OrdinalIgnoreCase),
                Lexico = new LexicoAsesor(productos),
                PlanosLleva = productos.Select(ReglaFiltrosAsesor.TextoLleva).ToList(),
                PlanosConfirma = productos.Select(ReglaFiltrosAsesor.TextoConfirma).ToList(),
                IndicesAvisos = Enumerable.Range(0, criterios.Count).Where(i => criterios[i].EsAviso).ToList(),
                Dimension = dimension,
                ProductosSinVector = productosSinVector,
                CriteriosSinVector = criteriosSinVector,
                FichasFuera = datos?.FichasFuera?.Count ?? 0,
                VectoresPorClave = porClave
            };
        }
    }

    /// <summary>
    /// BM25 sobre el nombre (tres veces) y los primeros 1.500 caracteres de la ficha, de 0 a 1, como <c>lexico()</c> del prototipo.
    /// Se precalcula una vez por catálogo (índice invertido: el resultado es el mismo que recorrer todos los documentos).
    /// </summary>
    public class LexicoAsesor
    {
        private readonly int n;
        private readonly double[] longitudRelativa;
        private readonly Dictionary<string, List<KeyValuePair<int, int>>> indice = new Dictionary<string, List<KeyValuePair<int, int>>>(StringComparer.Ordinal);

        public LexicoAsesor(IReadOnlyList<ProductoAsesor> productos)
        {
            n = productos.Count;
            long[] longitudes = new long[n];
            for (int i = 0; i < n; i++)
            {
                ProductoAsesor p = productos[i];
                string nombre = p.Nombre ?? string.Empty;
                List<string> palabras = TextoPython.Palabras(nombre + " " + nombre + " " + nombre + " " + TextoPython.Cortar(p.Texto ?? string.Empty, 1500));
                longitudes[i] = palabras.Count;
                Dictionary<string, int> cuenta = new Dictionary<string, int>(StringComparer.Ordinal);
                foreach (string w in palabras)
                {
                    cuenta.TryGetValue(w, out int c);
                    cuenta[w] = c + 1;
                }
                foreach (KeyValuePair<string, int> kv in cuenta)
                {
                    if (!indice.TryGetValue(kv.Key, out List<KeyValuePair<int, int>> lista))
                    {
                        lista = new List<KeyValuePair<int, int>>();
                        indice[kv.Key] = lista;
                    }
                    lista.Add(new KeyValuePair<int, int>(i, kv.Value));
                }
            }
            double media = n == 0 ? 1 : (double)longitudes.Sum() / n;
            longitudRelativa = longitudes.Select(l => l / media).ToArray();
            this.longitudes = longitudes;
        }

        private readonly long[] longitudes;

        private double[] PuntuarDentro(string consulta, bool[] dentro)
        {
            if (dentro.Length != n)
            {
                throw new ArgumentException("Hace falta un valor por producto.", nameof(dentro));
            }
            double[] s = new double[n];
            int m = 0;
            long suma = 0;
            for (int i = 0; i < n; i++)
            {
                if (dentro[i])
                {
                    m++;
                    suma += longitudes[i];
                }
            }
            if (m == 0)
            {
                return s;
            }
            double media = (double)suma / m;
            HashSet<string> vistas = new HashSet<string>(StringComparer.Ordinal);
            foreach (string w in TextoPython.Palabras(consulta))
            {
                if (!vistas.Add(w) || !indice.TryGetValue(w, out List<KeyValuePair<int, int>> docs))
                {
                    continue;
                }
                int df = docs.Count(d => dentro[d.Key]);
                if (df == 0)
                {
                    continue;
                }
                double idf = Math.Log(1 + (m - df + .5) / (df + .5));
                foreach (KeyValuePair<int, int> d in docs)
                {
                    if (!dentro[d.Key])
                    {
                        continue;
                    }
                    double tf = d.Value;
                    s[d.Key] += idf * tf * 2.2 / (tf + 1.2 * (.25 + .75 * (longitudes[d.Key] / media)));
                }
            }
            double maximo = s.Max();
            if (maximo > 0)
            {
                for (int i = 0; i < n; i++)
                {
                    s[i] /= maximo;
                }
            }
            return s;
        }

        /// <param name="dentro">Si no es null, el BM25 se calcula SOLO con los productos que quedan (los de true), como el prototipo v4 al
        /// recalcular el léxico tras los filtros: su número, su largo medio y en cuántos sale cada palabra. Los de fuera puntúan 0. Sale del
        /// índice precalculado, sin rehacerlo.</param>
        public double[] Puntuar(string consulta, bool[] dentro = null)
        {
            if (dentro != null)
            {
                return PuntuarDentro(consulta, dentro);
            }
            double[] s = new double[n];
            HashSet<string> vistas = new HashSet<string>(StringComparer.Ordinal);
            foreach (string w in TextoPython.Palabras(consulta))
            {
                if (!vistas.Add(w) || !indice.TryGetValue(w, out List<KeyValuePair<int, int>> docs))
                {
                    continue;
                }
                int df = docs.Count;
                double idf = Math.Log(1 + (n - df + .5) / (df + .5));
                foreach (KeyValuePair<int, int> d in docs)
                {
                    double tf = d.Value;
                    s[d.Key] += idf * tf * 2.2 / (tf + 1.2 * (.25 + .75 * longitudRelativa[d.Key]));
                }
            }
            double maximo = n == 0 ? 0 : s.Max();
            if (maximo > 0)
            {
                for (int i = 0; i < n; i++)
                {
                    s[i] /= maximo;
                }
            }
            return s;
        }
    }
}
