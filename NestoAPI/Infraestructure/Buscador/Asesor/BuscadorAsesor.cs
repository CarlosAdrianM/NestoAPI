using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace NestoAPI.Infraestructure.Buscador.Asesor
{
    /// <summary>Lo que sale de buscar: los candidatos, los criterios y el mensaje que se manda al modelo para elegir.</summary>
    public class ResultadoBusquedaAsesor
    {
        /// <summary>Índices de los candidatos en <see cref="CatalogoAsesor.Productos"/>, de mejor a peor (como mucho 30).</summary>
        public List<int> Candidatos { get; set; } = new List<int>();
        /// <summary>Índices de los criterios de protocolos y cursos usados (como mucho 10).</summary>
        public List<int> Criterios { get; set; } = new List<int>();
        /// <summary>Índices de los criterios de personas usados (como mucho 5).</summary>
        public List<int> CriteriosPersonas { get; set; } = new List<int>();
        /// <summary>Índices de los avisos y contraindicaciones que se mandan (como mucho 14).</summary>
        public List<int> Avisos { get; set; } = new List<int>();
        public List<string> Preguntas { get; set; } = new List<string>();
        public string MensajeElegir { get; set; }
    }

    /// <summary>
    /// EL núcleo del asesor (puro: sin BD, red ni reloj). Puntúa los productos como el prototipo: la media de los dos productos escalares
    /// (pregunta y «búsqueda» entendida) + 0,12 · léxico BM25, y los ajustes por uso (casa o cabina), exclusivo de profesional, aparato,
    /// estado 4, necesidades, piel, fuerza y muestras; separa casa y cabina, se queda con 30 candidatos, 10 criterios + 5 de personas y
    /// hasta 8 preguntas de cursos, y monta el mensaje que se manda al modelo.
    /// <para>Los productos escalares se hacen en doble precisión y se redondean a float32, como el prototipo (numpy en float32): la paridad
    /// se comprueba contra sus casos.</para>
    /// </summary>
    public static class BuscadorAsesor
    {
        public const int CANDIDATOS = 30;
        public const int CRITERIOS = 10;
        public const int CRITERIOS_PERSONAS = 5;
        public const double UMBRAL_PERSONAS = .28;
        public const int PREGUNTAS_CURSOS = 8;
        public const int CRITERIOS_MIRADOS_PARA_PREGUNTAS = 80;
        public const int AVISOS = 14;

        /// <param name="dentro">Los productos que quedan tras los filtros v4 (<see cref="ReglaFiltrosAsesor.Preparar"/>); null = todos. Los
        /// de fuera no compiten y el léxico se calcula solo con los que quedan, como el prototipo.</param>
        public static ResultadoBusquedaAsesor Buscar(CatalogoAsesor catalogo, string pregunta, JObject entendido, float[] vectorPregunta, float[] vectorBusqueda, bool[] dentro = null)
        {
            if (catalogo == null) throw new ArgumentNullException(nameof(catalogo));
            if (vectorPregunta == null || vectorBusqueda == null) throw new ArgumentNullException(nameof(vectorPregunta));
            string q = pregunta ?? string.Empty;
            string busqueda = Busqueda(entendido, q);
            IReadOnlyList<ProductoAsesor> P = catalogo.Productos;
            int n = P.Count;

            // s = (VP@vq0 + VP@vq1)/2 en float32, + .12 * léxico en doble
            string consultaLexico = q + " " + busqueda + " " + string.Join(" ", TextoPython.Elementos(TextoPython.Get(entendido, "necesidades")).Select(TextoPython.Str));
            double[] lexico = catalogo.Lexico.Puntuar(consultaLexico, dentro);
            double[] s = new double[n];
            for (int i = 0; i < n; i++)
            {
                if (dentro != null && !dentro[i])
                {
                    continue;
                }
                float a = Escalar(catalogo.VectoresProductos[i], vectorPregunta);
                float b = Escalar(catalogo.VectoresProductos[i], vectorBusqueda);
                float media = (float)((float)(a + b) / 2f);
                s[i] = media + .12 * lexico[i];
            }

            string usoPedido = TextoPython.Cadena(TextoPython.Get(entendido, "uso"));
            HashSet<string> nec = new HashSet<string>(TextoPython.Elementos(TextoPython.Get(entendido, "necesidades")).Select(x => TextoPython.Str(x).ToLowerInvariant()), StringComparer.Ordinal);
            HashSet<string> piel = new HashSet<string>(TextoPython.Elementos(TextoPython.Get(entendido, "piel")).Select(x => TextoPython.Str(x).ToLowerInvariant()), StringComparer.Ordinal);
            for (int i = 0; i < n; i++)
            {
                ProductoAsesor p = P[i];
                JObject r = p.Resumen;
                string uso = Uso(p);
                if ((usoPedido == "casa" || usoPedido == "cabina") && (uso == "casa" || uso == "cabina") && uso != usoPedido) s[i] -= .06;
                if (usoPedido == "casa" && (p.Exclusivo || p.Grupo == "APA")) s[i] -= .05;
                if (p.Estado == 4) s[i] -= .04;
                if (TextoPython.Verdad(r))
                {
                    if (TextoPython.Cadena(TextoPython.Get(r, "para")) == "muestra") s[i] -= .2;
                    List<string> necR = TextoPython.Elementos(TextoPython.Get(r, "necesidades")).Select(TextoPython.Str).ToList();
                    if (necR.Any(nec.Contains)) s[i] += .05 + (nec.Contains(necR[0]) ? .02 : 0);
                    if (TextoPython.Elementos(TextoPython.Get(r, "piel")).Select(TextoPython.Str).Any(piel.Contains)) s[i] += .02;
                    s[i] += .01 * (Numero(TextoPython.Get(r, "fuerza")) - 1.5);
                }
            }

            // Para casa, lo de cabina no compite; y al revés
            string otro = usoPedido == "casa" ? "cabina" : usoPedido == "cabina" ? "casa" : null;
            List<int> candidatos = Enumerable.Range(0, n)
                .Where(i => dentro == null || dentro[i])
                .OrderByDescending(i => s[i])
                .Where(i => otro == null || Uso(P[i]) != otro)
                .Take(CANDIDATOS)
                .ToList();

            float[] sc = new float[catalogo.Criterios.Count];
            for (int i = 0; i < sc.Length; i++)
            {
                sc[i] = Escalar(catalogo.VectoresCriterios[i], vectorBusqueda);
            }
            List<int> ordenCriterios = Enumerable.Range(0, sc.Length).OrderByDescending(i => sc[i]).ToList();
            List<int> criterios = ordenCriterios.Where(i => !catalogo.Criterios[i].EsDePersona).Take(CRITERIOS).ToList();
            List<int> personas = ordenCriterios.Where(i => catalogo.Criterios[i].EsDePersona && sc[i] > UMBRAL_PERSONAS).Take(CRITERIOS_PERSONAS).ToList();
            List<string> preguntas = new List<string>();
            foreach (int i in ordenCriterios.Take(CRITERIOS_MIRADOS_PARA_PREGUNTAS))
            {
                string x = catalogo.Criterios[i].Pregunta;
                if (!string.IsNullOrEmpty(x) && !preguntas.Contains(x) && preguntas.Count < PREGUNTAS_CURSOS)
                {
                    preguntas.Add(x);
                }
            }

            // Los avisos que vienen al caso, por lo que se parecen a la pregunta (v3: van delante de todo lo demás)
            List<int> avisos = Avisos(catalogo, vectorPregunta, AVISOS);

            string mensaje = "PREGUNTA: " + q + "\nENTENDIDO: " + TextoPython.Dumps(entendido)
                + "\n\nAVISOS Y CONTRAINDICACIONES:\n"
                + string.Join("\n", avisos.Select(i => "- " + TextoCriterio(catalogo.Criterios[i].Datos)))
                + "\n\nCRITERIOS DE NUESTRO EQUIPO:\n"
                + string.Join("\n", personas.Select(i => "- " + TextoCriterio(catalogo.Criterios[i].Datos)))
                + "\n\nCRITERIOS DE PROTOCOLOS:\n"
                + string.Join("\n", criterios.Select(i => "- " + TextoCriterio(catalogo.Criterios[i].Datos)))
                + "\n\nPREGUNTAS DE NUESTROS CURSOS:\n"
                + string.Join("\n", preguntas.Select(x => "- " + x))
                + "\n\nPRODUCTOS:\n"
                + string.Join("\n", candidatos.Select(i => LineaProducto(P[i])));

            return new ResultadoBusquedaAsesor
            {
                Candidatos = candidatos,
                Criterios = criterios,
                CriteriosPersonas = personas,
                Avisos = avisos,
                Preguntas = preguntas,
                MensajeElegir = mensaje
            };
        }

        /// <summary>Lo que se busca según el modelo; si no lo dice, la propia pregunta.</summary>
        public static string Busqueda(JObject entendido, string pregunta)
        {
            JToken b = TextoPython.Get(entendido, "busqueda");
            return TextoPython.Verdad(b) ? TextoPython.Str(b) : pregunta ?? string.Empty;
        }

        /// <summary>El producto escalar en doble precisión, redondeado a float32 (como numpy en float32, salvo el último bit).</summary>
        public static float Escalar(float[] a, float[] b)
        {
            int n = Math.Min(a.Length, b.Length);
            double suma = 0;
            for (int k = 0; k < n; k++)
            {
                suma += (double)a[k] * b[k];
            }
            return (float)suma;
        }

        private static double Numero(JToken t)
        {
            if (!TextoPython.Verdad(t)) return 0;
            if (t.Type == JTokenType.Integer || t.Type == JTokenType.Float) return t.Value<double>();
            if (t.Type == JTokenType.Boolean) return t.Value<bool>() ? 1 : 0;
            return 0;
        }

        /// <summary>Para casa o para cabina: lo que dice el resumen; si no, por el subgrupo (mantenimiento = casa, profesional = cabina).</summary>
        public static string Uso(ProductoAsesor p)
        {
            JToken u = TextoPython.Get(p.Resumen, "uso");
            if (TextoPython.Verdad(u))
            {
                return TextoPython.Str(u);
            }
            string sub = p.Subgrupo ?? string.Empty;
            return sub.Contains("antenimiento") ? "casa" : sub.Contains("rofesional") ? "cabina" : null;
        }

        /// <summary>La gama de un aparato, por su PVP (no se manda el precio, solo la gama).</summary>
        public static string Gama(double pvp) => pvp >= 3000 ? "alta" : pvp >= 800 ? "media" : "básica";

        /// <summary>La línea de un candidato en el mensaje al modelo.</summary>
        public static string LineaProducto(ProductoAsesor p)
        {
            JObject r = p.Resumen;
            bool hayResumen = TextoPython.Verdad(r);
            StringBuilder sb = new StringBuilder();
            sb.Append('[').Append(p.Producto).Append("] ").Append(p.Nombre).Append(" (").Append(p.Familia).Append("; ").Append(p.Subgrupo);
            if (p.Estado == 4) sb.Append("; A EXTINGUIR");
            if (p.EsAparato) sb.Append("; aparato de gama ").Append(Gama(p.Pvp));
            sb.Append("): ");
            JToken resumen = TextoPython.Get(r, "resumen");
            sb.Append(TextoPython.Verdad(resumen) ? TextoPython.Str(resumen) : string.Empty).Append(' ');
            if (TextoPython.Verdad(p.Venta))
            {
                sb.Append(Venta(p.Venta)).Append(" FICHA: ").Append(TextoPython.Cortar(p.Texto, 300));
            }
            else
            {
                sb.Append(TextoPython.Cortar(p.Texto, p.EsAparato ? 1100 : 600));
            }
            if (hayResumen && TextoPython.Verdad(TextoPython.Get(r, "no_para")))
            {
                sb.Append(" NO PARA: ").Append(string.Join(", ", TextoPython.Elementos(TextoPython.Get(r, "no_para")).Select(TextoPython.Str)));
            }
            if (hayResumen && TextoPython.Verdad(TextoPython.Get(r, "seguridad")))
            {
                sb.Append(" SEGURIDAD: ").Append(TextoPython.Str(TextoPython.Get(r, "seguridad")));
            }
            return sb.ToString().Replace("\n", " ");
        }

        private static string Campo(JToken a, string clave) => TextoPython.Cadena(TextoPython.Get(a, clave)) ?? (TextoPython.EsNulo(TextoPython.Get(a, clave)) ? string.Empty : TextoPython.Str(TextoPython.Get(a, clave)));

        private static string Juntar(JObject x, string clave, int maximo = 4) =>
            string.Join("; ", TextoPython.Elementos(TextoPython.Get(x, clave)).Take(maximo).Select(TextoPython.Str));

        private static string OSeSabe(JObject x, string clave)
        {
            JToken v = TextoPython.Get(x, clave);
            return TextoPython.Verdad(v) ? TextoPython.Str(v) : "no se sabe";
        }

        /// <summary>La ficha de venta de un aparato en pocas palabras, para el modelo.</summary>
        public static string Venta(JObject x)
        {
            string sirve = string.Join("; ", TextoPython.Elementos(TextoPython.Get(x, "para_que")).Take(6)
                .Select(a => Campo(a, "necesidad") + " (" + string.Join(", ", TextoPython.Elementos(TextoPython.Get(a, "zonas")).Select(TextoPython.Str)) + ")"));
            string yaTiene = string.Join("; ", TextoPython.Elementos(TextoPython.Get(x, "si_ya_tiene")).Take(4)
                .Select(a => Campo(a, "aparato") + " → " + Campo(a, "entonces") + ", " + Campo(a, "porque")));
            string distinto = string.Join("; ", TextoPython.Elementos(TextoPython.Get(x, "distinto_de")).Take(3)
                .Select(a => Campo(a, "equipo") + ": " + Campo(a, "en_que")));
            return " SIRVE PARA: " + sirve + ". ENCAJA SI: " + Juntar(x, "encaja_si") + ". NO ENCAJA SI: " + Juntar(x, "no_encaja_si", 3)
                + ". UNA CABINA: " + OSeSabe(x, "una_cabina") + " EMPEZANDO: " + OSeSabe(x, "empezando")
                + " SI YA TIENE: " + yaTiene + ". DISTINTO DE: " + distinto + ". PUNTOS FUERTES: " + Juntar(x, "argumentos")
                + ". CONVIENE PREGUNTAR: " + Juntar(x, "pregunta_antes");
        }

        /// <summary>El texto del que se saca el vector de un producto.</summary>
        public static string TextoProducto(ProductoAsesor p)
        {
            string t = p.Nombre + ". " + p.Familia + ". " + p.Subgrupo + ". " + TextoPython.Cortar(p.Texto, 1500);
            if (TextoPython.Verdad(p.Venta))
            {
                JObject v = p.Venta;
                t += " Sirve para " + string.Join(", ", TextoPython.Elementos(TextoPython.Get(v, "para_que")).Select(a => Campo(a, "necesidad")))
                    + ". " + string.Join(", ", TextoPython.Elementos(TextoPython.Get(v, "tecnicas")).Select(TextoPython.Str))
                    + ". " + string.Join("; ", TextoPython.Elementos(TextoPython.Get(v, "encaja_si")).Select(TextoPython.Str));
            }
            return t;
        }

        /// <summary>El texto de un criterio (ya normalizado): para su vector y para el mensaje al modelo.</summary>
        public static string TextoCriterio(JObject c)
        {
            string Lista(JToken t) => string.Join(", ", TextoPython.Elementos(t).Select(TextoPython.Str));
            JToken perfil = TextoPython.Get(c, "perfil");
            JToken porque = TextoPython.Get(c, "porque");
            JToken condiciones = TextoPython.Get(c, "condiciones");
            string texto = Lista(TextoPython.Get(c, "necesidades")) + " (" + Lista(TextoPython.Get(perfil, "piel")) + "; " + Lista(TextoPython.Get(c, "zonas")) + "): "
                + TextoPython.Str(TextoPython.Get(c, "sentido")) + " " + TextoPython.Str(TextoPython.Get(c, "que")) + ". "
                + (TextoPython.Verdad(porque) ? TextoPython.Str(porque) : string.Empty) + " "
                + (TextoPython.Verdad(condiciones) ? TextoPython.Str(condiciones) : string.Empty);
            // v3: con qué marca o referencia, y su aviso de seguridad
            JToken marca = TextoPython.Get(c, "marca");
            JToken referencia = TextoPython.Get(c, "referencia");
            if (TextoPython.Verdad(marca) || TextoPython.Verdad(referencia))
            {
                texto += (" [con " + (TextoPython.Verdad(marca) ? TextoPython.Str(marca) : string.Empty) + " "
                    + (TextoPython.Verdad(referencia) ? TextoPython.Str(referencia) : string.Empty) + "]").Replace("  ", " ");
            }
            JToken seguridad = TextoPython.Get(c, "seguridad");
            if (TextoPython.Verdad(seguridad))
            {
                texto += " SEGURIDAD: " + TextoPython.Str(seguridad);
            }
            return texto;
        }

        /// <summary>
        /// Los avisos y contraindicaciones que vienen al caso: los <paramref name="maximo"/> criterios de aviso más parecidos al vector dado,
        /// de más a menos.
        /// </summary>
        public static List<int> Avisos(CatalogoAsesor catalogo, float[] vector, int maximo)
        {
            IReadOnlyList<int> indices = catalogo.IndicesAvisos ?? new List<int>();
            float[] s = new float[indices.Count];
            for (int j = 0; j < s.Length; j++)
            {
                s[j] = Escalar(catalogo.VectoresCriterios[indices[j]], vector);
            }
            return Enumerable.Range(0, s.Length).OrderByDescending(j => s[j]).Take(maximo).Select(j => indices[j]).ToList();
        }
    }
}
