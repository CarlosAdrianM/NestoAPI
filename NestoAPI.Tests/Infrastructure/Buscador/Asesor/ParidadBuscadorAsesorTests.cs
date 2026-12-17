using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Infraestructure.Buscador.Asesor;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace NestoAPI.Tests.Infrastructure.Buscador.Asesor
{
    /// <summary>
    /// Paridad con el prototipo en Python (v4: filtros_v4 sobre buscar_v3 + seguridad + duda): con lo que entendió el modelo, los mismos
    /// productos quitados por «sin X» y por pedir un producto (con el léxico recalculado solo con los que quedan), y los vectores de la pregunta de
    /// cada caso, el C# tiene que sacar los mismos 30 candidatos en el mismo orden, los mismos criterios y EXACTAMENTE el mismo mensaje
    /// para el modelo (con sus avisos); con lo que habría contestado el modelo (inventado por el exportador, con nombres en vez de
    /// referencias y promesas de seguridad), la misma respuesta final. En las dudas, el mismo mensaje, el del juez, el del repaso y la misma
    /// respuesta; y los mismos cortes por medicación y la misma limpieza. Los datos NO están en el repositorio (son de la empresa): se leen
    /// de la carpeta de la variable BUSCADOR_ASESOR_PARIDAD (por defecto paridad_v4 del prototipo); sin ella, Inconclusive. Los criterios y
    /// los textos se leen de la carpeta hermana «importar_v4». También lleva(), confirma(), familia() y sin_frases() por separado.
    /// </summary>
    [TestClass]
    public class ParidadBuscadorAsesorTests
    {
        public const string VARIABLE = "BUSCADOR_ASESOR_PARIDAD";
        private const string CARPETA_POR_DEFECTO = @"C:\Users\Carlos\Documents\Buscador\paridad_v4";
        private const int DIMENSION = 3072;

        public TestContext TestContext { get; set; }

        private static string Carpeta()
        {
            string carpeta = Environment.GetEnvironmentVariable(VARIABLE);
            return string.IsNullOrWhiteSpace(carpeta) ? CARPETA_POR_DEFECTO : carpeta;
        }

        private static JToken LeerJson(string ruta) => TextoPython.Leer(File.ReadAllText(ruta, Encoding.UTF8));

        private static List<float[]> LeerVectores(string ruta)
        {
            byte[] b = File.ReadAllBytes(ruta);
            List<float[]> filas = new List<float[]>();
            for (int i = 0; i < b.Length; i += DIMENSION * 4)
            {
                float[] v = new float[DIMENSION];
                Buffer.BlockCopy(b, i, v, 0, DIMENSION * 4);
                filas.Add(v);
            }
            return filas;
        }

        private static float[] Vector(JToken v) => v.Select(x => (float)x.Value<double>()).ToArray();

        private static string PrimeraDiferencia(string a, string b)
        {
            a = a ?? "(null)";
            b = b ?? "(null)";
            int n = Math.Min(a.Length, b.Length);
            int i = 0;
            while (i < n && a[i] == b[i]) i++;
            string Trozo(string s) => s.Substring(Math.Max(0, i - 60), Math.Min(s.Length - Math.Max(0, i - 60), 160)).Replace("\n", "⏎");
            return $"posición {i} (largos {a.Length}/{b.Length}):\n  esperado: …{Trozo(a)}…\n  obtenido: …{Trozo(b)}…";
        }

        private static void Comparar(string que, JToken esperado, JToken obtenido, List<string> problemas)
        {
            if (!JToken.DeepEquals(esperado ?? JValue.CreateNull(), obtenido ?? JValue.CreateNull()))
            {
                problemas.Add($"{que}: esperado {esperado?.ToString(Newtonsoft.Json.Formatting.None)}, obtenido {obtenido?.ToString(Newtonsoft.Json.Formatting.None)}");
            }
        }

        private static JToken Cadena(string s) => s == null ? JValue.CreateNull() : new JValue(s);

        [TestMethod]
        [TestCategory("Paridad")]
        public void Paridad_CasosDelPrototipoV4_MismosCandidatosMensajesYRespuestas()
        {
            string carpeta = Carpeta();
            string importar = Path.Combine(Path.GetDirectoryName(carpeta.TrimEnd('\\', '/')) ?? carpeta, "importar_v4");
            if (!File.Exists(Path.Combine(carpeta, "casos.json")) || !File.Exists(Path.Combine(importar, "criterios.json")))
            {
                Assert.Inconclusive($"No está la carpeta de paridad ({carpeta}): no se comprueba.");
            }

            JArray productos = (JArray)LeerJson(Path.Combine(carpeta, "productos.json"));
            JArray criterios = (JArray)LeerJson(Path.Combine(importar, "criterios.json"));
            JObject textos = (JObject)LeerJson(Path.Combine(importar, "textos.json"));
            JArray textosCriterios = (JArray)LeerJson(Path.Combine(carpeta, "criterios_texto.json"));
            JObject todo = (JObject)LeerJson(Path.Combine(carpeta, "casos.json"));
            JArray casos = (JArray)todo["Casos"];
            List<float[]> vp = LeerVectores(Path.Combine(carpeta, "vectores_productos.f32"));
            List<float[]> vc = LeerVectores(Path.Combine(carpeta, "vectores_criterios.f32"));
            Assert.AreEqual(productos.Count, vp.Count, "Un vector por producto");
            Assert.AreEqual(criterios.Count, vc.Count, "Un vector por criterio");

            List<string> fallos = new List<string>();
            foreach (string clave in TextosAsesor.TODOS)
            {
                if (string.IsNullOrWhiteSpace((string)textos[clave])) fallos.Add($"Falta el texto {clave} en textos.json");
            }
            List<string> erroresImportacion = ReglaImportacionAsesor.Validar(new PeticionImportacionAsesor
            {
                Textos = textos.Properties().ToDictionary(p => p.Name, p => (string)p.Value)
            });
            fallos.AddRange(erroresImportacion.Select(e => "Importación de los textos: " + e));
            string medicacion = (string)textos[TextosAsesor.MEDICACION];
            IReadOnlyDictionary<string, List<string>> familias = ReglaFiltrosAsesor.Familias((string)textos[TextosAsesor.FAMILIAS_INGREDIENTES]);
            string nota = (string)textos[TextosAsesor.NOTA_SIN];
            System.Diagnostics.Stopwatch reloj = new System.Diagnostics.Stopwatch();
            System.Diagnostics.Stopwatch relojFiltros = new System.Diagnostics.Stopwatch();
            System.Diagnostics.Stopwatch relojSinFiltro = new System.Diagnostics.Stopwatch();
            int conFiltro = 0;

            DatosCatalogoAsesor datos = new DatosCatalogoAsesor();
            List<VectorAsesor> vectores = new List<VectorAsesor>();
            for (int i = 0; i < productos.Count; i++)
            {
                JObject p = (JObject)productos[i];
                ProductoAsesor producto = new ProductoAsesor
                {
                    Producto = (string)p["Producto"],
                    Nombre = (string)p["Nombre"],
                    Grupo = (string)p["Grupo"],
                    Subgrupo = (string)p["Subgrupo"],
                    Familia = (string)p["Familia"],
                    Pvp = (double)p["Pvp"],
                    Estado = (int)p["Estado"],
                    Exclusivo = (bool)p["Exclusivo"],
                    Texto = (string)p["Texto"],
                    Resumen = p["Resumen"] as JObject,
                    Venta = p["Venta"] as JObject
                };
                datos.Productos.Add(producto);
                vectores.Add(new VectorAsesor { Tipo = TiposVectorAsesor.PRODUCTO, Clave = producto.Producto, Vector = vp[i] });
                if (BuscadorAsesor.TextoProducto(producto) != (string)p["TextoVector"] && fallos.Count < 5)
                {
                    fallos.Add($"Texto del vector del producto {producto.Producto}: " + PrimeraDiferencia((string)p["TextoVector"], BuscadorAsesor.TextoProducto(producto)));
                }
            }
            int textosMal = 0;
            for (int i = 0; i < criterios.Count; i++)
            {
                JObject c = (JObject)criterios[i];
                CriterioAsesor criterio = new CriterioAsesor
                {
                    Clave = (string)c["Clave"],
                    Origen = (string)c["Origen"],
                    Datos = CriterioAsesor.Normalizar((JObject)c["Datos"])
                };
                datos.Criterios.Add(criterio);
                vectores.Add(new VectorAsesor { Tipo = TiposVectorAsesor.CRITERIO, Clave = criterio.Clave, Vector = vc[i] });
                if (BuscadorAsesor.TextoCriterio(criterio.Datos) != (string)textosCriterios[i] && textosMal++ < 10)
                {
                    fallos.Add($"Texto del criterio {criterio.Clave}: " + PrimeraDiferencia((string)textosCriterios[i], BuscadorAsesor.TextoCriterio(criterio.Datos)));
                }
            }
            CatalogoAsesor catalogo = CatalogoAsesor.Construir(datos, vectores);
            Assert.AreEqual(productos.Count, catalogo.Productos.Count);
            Assert.AreEqual(criterios.Count, catalogo.Criterios.Count);

            int cuadran = 0;
            for (int k = 0; k < casos.Count; k++)
            {
                JObject caso = (JObject)casos[k];
                string pregunta = (string)caso["Pregunta"];
                JArray v = (JArray)caso["Vectores"];
                List<string> problemas = new List<string>();
                JObject esperada = (JObject)caso["Respuesta"];
                if ((string)caso["Tipo"] == "recomendar")
                {
                    // v4: los filtros antes de buscar (cambian el uso si pide un producto para su aparato)
                    JObject entendido = (JObject)caso["EntendidoCrudo"].DeepClone();
                    // El tiempo: la primera vez de cada expresión se compila; se mide la segunda, como en la API con el catálogo ya cargado
                    ReglaFiltrosAsesor.Preparar(catalogo, (JObject)entendido.DeepClone(), familias);
                    relojFiltros.Start();
                    FiltroAsesor filtro = ReglaFiltrosAsesor.Preparar(catalogo, entendido, familias);
                    relojFiltros.Stop();
                    reloj.Start();
                    ResultadoBusquedaAsesor r = BuscadorAsesor.Buscar(catalogo, pregunta, entendido, Vector(v[0]), Vector(v[1]), filtro.Dentro);
                    reloj.Stop();
                    relojSinFiltro.Start();
                    BuscadorAsesor.Buscar(catalogo, pregunta, entendido, Vector(v[0]), Vector(v[1]));
                    relojSinFiltro.Stop();
                    if (filtro.Dentro != null) conFiltro++;
                    r.MensajeElegir = ReglaFiltrosAsesor.MensajeElegir(r.MensajeElegir, filtro, nota);
                    Comparar("entendido tras los filtros", caso["Entendido"], entendido, problemas);
                    Comparar("quitados", caso["Quitados"], new JValue(filtro.Quitados), problemas);
                    List<string> top = r.Candidatos.Select(i => catalogo.Productos[i].Producto).ToList();
                    List<string> topEsperado = caso["Top"].Select(x => (string)x).ToList();
                    if (!top.SequenceEqual(topEsperado))
                    {
                        int d = Enumerable.Range(0, Math.Min(top.Count, topEsperado.Count)).FirstOrDefault(i => top[i] != topEsperado[i]);
                        problemas.Add($"Top distinto desde la posición {d}: esperado {string.Join(",", topEsperado.Skip(d).Take(5))}, obtenido {string.Join(",", top.Skip(d).Take(5))}");
                    }
                    if (!r.Criterios.SequenceEqual(caso["Criterios"].Select(x => (int)x)))
                    {
                        problemas.Add($"Criterios distintos: esperado {string.Join(",", caso["Criterios"])}, obtenido {string.Join(",", r.Criterios)}");
                    }
                    if (r.MensajeElegir != (string)caso["MensajeElegir"])
                    {
                        problemas.Add("Mensaje de ELEGIR distinto en la " + PrimeraDiferencia((string)caso["MensajeElegir"], r.MensajeElegir));
                    }

                    // Lo que «contestó» el modelo, por las reglas: referencias arregladas, filtros, repaso, avisos y limpieza
                    List<ProductoAsesor> candidatos = r.Candidatos.Select(i => catalogo.Productos[i]).ToList();
                    JObject elegir = (JObject)TextoPython.SinNull(caso["ElegirCrudo"]);
                    ReglaRespuestaAsesor.ArreglarReferencias(elegir, r.MensajeElegir);
                    RespuestaAsesor final = ReglaRespuestaAsesor.Procesar(elegir, candidatos, pregunta);
                    if (final.PreguntaClave != null)
                    {
                        string repaso = ReglaRespuestaAsesor.MensajeRepaso(pregunta, final);
                        if (repaso != (string)caso["MensajeRepaso"])
                        {
                            problemas.Add("Mensaje del repaso distinto en la " + PrimeraDiferencia((string)caso["MensajeRepaso"], repaso));
                        }
                        ReglaRespuestaAsesor.AplicarRepaso(final, new JObject { ["hacerla"] = true });
                    }
                    ReglaRespuestaAsesor.Avisos(final, entendido, candidatos);
                    ReglaRespuestaAsesor.Final(final);
                    ReglaFiltrosAsesor.Aplicar(final, entendido, filtro, catalogo);
                    Comparar("pregunta_clave", esperada["pregunta_clave"], Cadena(final.PreguntaClave), problemas);
                    Comparar("aviso", esperada["aviso"], Cadena(final.Aviso), problemas);
                    Comparar("opciones", esperada["opciones"], new JArray(final.Opciones.Select(o => new JObject { ["ref"] = o.Producto, ["por_que"] = o.PorQue })), problemas);
                    Comparar("segun_respuesta", esperada["segun_respuesta"],
                        new JArray(final.SegunRespuesta.Select(x => new JObject { ["si"] = Cadena(x.Si), ["ref"] = x.Producto, ["por_que"] = x.PorQue })), problemas);
                }
                else
                {
                    JObject clase = (JObject)caso["Clase"];
                    ResultadoDudaAsesor r = DudaAsesor.Preparar(catalogo, pregunta, clase, Vector(v[0]), Vector(v[1]));
                    if (r.Mensaje != (string)caso["MensajeDuda"])
                    {
                        problemas.Add("Mensaje de DUDA distinto en la " + PrimeraDiferencia((string)caso["MensajeDuda"], r.Mensaje));
                    }
                    JArray crudas = (JArray)caso["DudaCrudo"];
                    JObject primera = (JObject)TextoPython.SinNull(crudas[0]);
                    JObject juez = null;
                    JObject corregida = null;
                    bool juzgar = ReglaDudaAsesor.HayQueJuzgar(primera, clase);
                    if (juzgar != (caso["MensajeJuez"].Type != JTokenType.Null))
                    {
                        problemas.Add($"Juez: esperado {(caso["MensajeJuez"].Type != JTokenType.Null)}, obtenido {juzgar}");
                    }
                    if (juzgar)
                    {
                        Comparar("mensaje del juez", caso["MensajeJuez"], new JValue(ReglaDudaAsesor.MensajeJuez(pregunta, primera)), problemas);
                        juez = (JObject)TextoPython.SinNull(caso["Juez"]);
                        if (ReglaDudaAsesor.HayQueCorregir(juez))
                        {
                            string repaso = ReglaDudaAsesor.MensajeRepaso(r.Mensaje, (string)textos[TextosAsesor.DUDA_REPASO], juez);
                            if (repaso != (string)caso["MensajesDuda"][1])
                            {
                                problemas.Add("Mensaje del repaso de la duda distinto en la " + PrimeraDiferencia((string)caso["MensajesDuda"][1], repaso));
                            }
                            corregida = (JObject)TextoPython.SinNull(crudas[1]);
                        }
                    }
                    RespuestaDudaAsesor final = ReglaDudaAsesor.Procesar(primera, juez, corregida, catalogo, r);
                    Comparar("sabe", esperada["sabe"], Cadena(final.Sabe), problemas);
                    Comparar("respuesta", esperada["respuesta"], Cadena(final.Respuesta), problemas);
                    Comparar("criterios", esperada["criterios"], new JArray(final.Criterios.Select(i => BuscadorAsesor.TextoCriterio(catalogo.Criterios[i].Datos))), problemas);
                    Comparar("nombres", esperada["nombres"], new JArray(final.Nombrados.Select(n => n.Producto + " " + n.Nombre)), problemas);
                    Comparar("corregida", esperada["corregida"], Cadena(final.Corregida), problemas);
                    Comparar("cita", esperada["cita"], Cadena(final.Cita), problemas);
                }
                if (problemas.Count == 0)
                {
                    cuadran++;
                }
                else
                {
                    fallos.Add($"Caso {k + 1} ({caso["Tipo"]}) «{pregunta.Replace("\n", "⏎")}»: " + string.Join(" | ", problemas));
                }
            }

            // Las piezas sueltas de filtros_v4
            Dictionary<string, int> porRef = Enumerable.Range(0, catalogo.Productos.Count).ToDictionary(i => catalogo.Productos[i].Producto, i => i);
            int lleva = 0;
            foreach (JObject c in todo["Lleva"])
            {
                int i = porRef[(string)c["Producto"]];
                string x = (string)c["Ingrediente"];
                bool l = ReglaFiltrosAsesor.Lleva(catalogo.PlanosLleva[i], x);
                bool co = ReglaFiltrosAsesor.Confirma(catalogo.PlanosConfirma[i], x);
                if (l == (bool)c["Lleva"] && co == (bool)c["Confirma"]) lleva++;
                else fallos.Add($"lleva/confirma {c["Producto"]} «{x}»: esperado {c["Lleva"]}/{c["Confirma"]}, obtenido {l}/{co}");
            }
            int familiasBien = 0;
            foreach (JObject c in todo["Familias"])
            {
                List<string> f = ReglaFiltrosAsesor.Familia((string)c["Texto"], familias);
                if (f.SequenceEqual(c["Familia"].Select(y => (string)y))) familiasBien++;
                else fallos.Add($"Familia «{c["Texto"]}»: esperado {c["Familia"].ToString(Newtonsoft.Json.Formatting.None)}, obtenido {string.Join(",", f)}");
            }
            int frases = 0;
            foreach (JObject c in todo["SinFrases"])
            {
                string t = (string)c["Texto"];
                string obtenido = c["Falta"].Type == JTokenType.Null
                    ? ReglaFiltrosAsesor.SinFrasesSalud(t)
                    : ReglaFiltrosAsesor.SinFrases(t, ReglaFiltrosAsesor.PatronFalta(c["Falta"].Select(y => (string)y)));
                if (obtenido == (string)c["Resultado"]) frases++;
                else fallos.Add($"sin_frases «{t}» ({c["Falta"].ToString(Newtonsoft.Json.Formatting.None)}): esperado «{c["Resultado"]}», obtenido «{obtenido}»");
            }

            int cortes = 0;
            foreach (JObject c in todo["Cortes"])
            {
                bool obtenido = ReglaRespuestaAsesor.EsMedicacion((string)c["Texto"], medicacion);
                if (obtenido == (bool)c["Corta"]) cortes++;
                else fallos.Add($"Corte «{c["Texto"]}»: esperado {(bool)c["Corta"]}, obtenido {obtenido}");
            }
            int limpias = 0;
            foreach (JObject c in todo["Limpias"])
            {
                string obtenido = ReglaRespuestaAsesor.Limpiar((string)c["Texto"]);
                if (obtenido == (string)c["Limpio"]) limpias++;
                else fallos.Add($"Limpieza «{c["Texto"]}»: esperado «{c["Limpio"]}», obtenido «{obtenido}»");
            }
            if ((string)todo["AvisoCorte"] != ReglaRespuestaAsesor.AVISO_MEDICACION)
            {
                fallos.Add("El aviso del corte por medicación no es el del prototipo.");
            }

            int recomendar = casos.Count(c => (string)c["Tipo"] == "recomendar");
            string resumen = $"Paridad v4: {cuadran} de {casos.Count} casos cuadran ({conFiltro} con productos quitados); lleva/confirma {lleva} de {todo["Lleva"].Count()}; "
                + $"familias {familiasBien} de {todo["Familias"].Count()}; sin_frases {frases} de {todo["SinFrases"].Count()}; cortes {cortes} de {todo["Cortes"].Count()}; "
                + $"limpiezas {limpias} de {todo["Limpias"].Count()}. De media por pregunta: filtros {relojFiltros.Elapsed.TotalMilliseconds / Math.Max(1, recomendar):0.0} ms, "
                + $"búsqueda con ellos {reloj.Elapsed.TotalMilliseconds / Math.Max(1, recomendar):0.0} ms y sin ellos {relojSinFiltro.Elapsed.TotalMilliseconds / Math.Max(1, recomendar):0.0} ms.";
            TestContext?.WriteLine(resumen);
            Console.WriteLine(resumen);
            Assert.AreEqual(0, fallos.Count, resumen + "\n" + string.Join("\n", fallos));
            Assert.AreEqual(casos.Count, cuadran, resumen);
        }
    }
}
