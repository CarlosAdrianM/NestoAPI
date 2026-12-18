using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace NestoAPI.Infraestructure.Buscador.Asesor
{
    /// <summary>
    /// Lo último de un «por qué» (18/12/26), SOLO si algo le quitó texto (<see cref="ReglaRespuestaAsesor.Final"/> o
    /// <see cref="ReglaFiltrosAsesor.Aplicar"/>): lo que deja cojo el recorte. Va aparte de esas dos reglas, que son las del prototipo y
    /// tienen su paridad; un porqué al que no se le ha quitado nada no se toca.
    /// <list type="bullet">
    /// <item>la frase que empieza por «Además,», «También,»… cuando ya no hay frase delante;</item>
    /// <item>el final «…, por lo que si su cabello está dañado.» que se queda sin lo que seguía;</item>
    /// <item>«no se especifica si contiene fucus» delante del aviso «Su ficha no confirma que no lleve fucus», que dice lo mismo.</item>
    /// </list>
    /// </summary>
    public static class ReglaPulidoAsesor
    {
        private const string INICIO_AVISO = " (Su ficha no confirma";
        private static readonly Regex CONECTOR_INICIAL = new Regex(
            @"^(además|también|asimismo|igualmente|por otro lado|por otra parte|y|pero)\b\s*,?\s+",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex FRASES = new Regex(@"(?<=[.;])\s+", RegexOptions.CultureInvariant);
        private static readonly Regex FINAL_COLGADO = new Regex(
            @",\s*(por lo que|así que|de modo que|de manera que|de forma que)\s+(si|cuando|aunque)\b[^,.;]*(?=[.;]?$)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        public static string Pulir(string antes, string despues, IEnumerable<string> sin = null)
        {
            if (string.IsNullOrEmpty(despues) || string.Equals(antes ?? string.Empty, despues, StringComparison.Ordinal)
                || despues == ReglaFiltrosAsesor.POR_QUE_NEUTRO)
            {
                return despues;
            }
            int k = despues.IndexOf(INICIO_AVISO, StringComparison.Ordinal);
            string cuerpo = k < 0 ? despues : despues.Substring(0, k);
            string aviso = k < 0 ? string.Empty : despues.Substring(k);

            List<string> raices = (sin ?? Enumerable.Empty<string>()).Where(x => !string.IsNullOrWhiteSpace(x))
                .Select(x => Regex.Escape(ReglaFiltrosAsesor.Raiz(ReglaFiltrosAsesor.Plano(x).Trim()))).ToList();
            if (aviso.Length > 0 && raices.Count > 0)
            {
                var noSeSabe = new Regex(@"\b(no se (especifica|indica|sabe|menciona|detalla)|no (consta|especifica|indica|menciona|detalla)|se desconoce)\b[^.]*\b("
                    + string.Join("|", raices) + ")", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
                cuerpo = ReglaFiltrosAsesor.SinFrases(cuerpo, noSeSabe);
            }

            List<string> frases = new List<string>();
            foreach (string f in FRASES.Split(cuerpo.Trim()))
            {
                string fr = FINAL_COLGADO.Replace(f, string.Empty).Trim();
                if (fr.Length == 0)
                {
                    continue;
                }
                if (!fr.EndsWith(".", StringComparison.Ordinal) && !fr.EndsWith(";", StringComparison.Ordinal)
                    && (f.TrimEnd().EndsWith(".", StringComparison.Ordinal) || fr != f.Trim()))
                {
                    fr += ".";
                }
                frases.Add(fr);
            }
            if (frases.Count > 0)
            {
                string primera = CONECTOR_INICIAL.Replace(frases[0], string.Empty);
                if (primera.Length > 0)
                {
                    frases[0] = char.ToUpperInvariant(primera[0]) + primera.Substring(1);
                }
            }
            cuerpo = frases.Count > 0 ? string.Join(" ", frases) : ReglaFiltrosAsesor.POR_QUE_NEUTRO;
            return cuerpo + aviso;
        }

        /// <summary>Los «por qué» de la respuesta, por su sitio, para compararlos después de las reglas que recortan.</summary>
        public static List<string> Foto(RespuestaAsesor r) =>
            r.Opciones.Select(o => o.PorQue).Concat(r.SegunRespuesta.Select(x => x.PorQue)).ToList();

        public static void Aplicar(RespuestaAsesor r, List<string> antes, IEnumerable<string> sin)
        {
            if (antes == null || antes.Count != r.Opciones.Count + r.SegunRespuesta.Count)
            {
                return;   // cambió el número de opciones: no se sabe cuál es cuál, no se toca
            }
            int i = 0;
            foreach (OpcionAsesor o in r.Opciones) o.PorQue = Pulir(antes[i++], o.PorQue, sin);
            foreach (SegunRespuestaAsesor x in r.SegunRespuesta) x.PorQue = Pulir(antes[i++], x.PorQue, sin);
        }
    }
}
