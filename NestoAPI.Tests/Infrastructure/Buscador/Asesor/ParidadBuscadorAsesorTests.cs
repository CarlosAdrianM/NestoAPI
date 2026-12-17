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
    /// Paridad con el prototipo en Python: con lo que entendió el modelo y los vectores de la pregunta de cada caso, el C# tiene que sacar
    /// los mismos 30 candidatos en el mismo orden, los mismos criterios y EXACTAMENTE el mismo mensaje para el modelo. Los datos NO están
    /// en el repositorio (son de la empresa): se leen de la carpeta de la variable BUSCADOR_ASESOR_PARIDAD (por defecto la del prototipo);
    /// sin ella, Inconclusive. Los criterios completos se leen de la carpeta hermana «importar».
    /// </summary>
    [TestClass]
    public class ParidadBuscadorAsesorTests
    {
        public const string VARIABLE = "BUSCADOR_ASESOR_PARIDAD";
        private const string CARPETA_POR_DEFECTO = @"C:\Users\Carlos\Documents\Buscador\paridad";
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

        private static string PrimeraDiferencia(string a, string b)
        {
            int n = Math.Min(a.Length, b.Length);
            int i = 0;
            while (i < n && a[i] == b[i]) i++;
            string Trozo(string s) => s.Substring(Math.Max(0, i - 60), Math.Min(s.Length - Math.Max(0, i - 60), 160)).Replace("\n", "⏎");
            return $"posición {i} (largos {a.Length}/{b.Length}):\n  esperado: …{Trozo(a)}…\n  obtenido: …{Trozo(b)}…";
        }

        [TestMethod]
        [TestCategory("Paridad")]
        public void Paridad_LosDoceCasosDelPrototipo_MismosCandidatosCriteriosYMensaje()
        {
            string carpeta = Carpeta();
            string importar = Path.Combine(Path.GetDirectoryName(carpeta.TrimEnd('\\', '/')) ?? carpeta, "importar");
            if (!File.Exists(Path.Combine(carpeta, "casos.json")) || !File.Exists(Path.Combine(importar, "criterios.json")))
            {
                Assert.Inconclusive($"No está la carpeta de paridad ({carpeta}): no se comprueba.");
            }

            JArray productos = (JArray)LeerJson(Path.Combine(carpeta, "productos.json"));
            JArray criterios = (JArray)LeerJson(Path.Combine(importar, "criterios.json"));
            JArray textosCriterios = (JArray)LeerJson(Path.Combine(carpeta, "criterios_texto.json"));
            JArray casos = (JArray)LeerJson(Path.Combine(carpeta, "casos.json"));
            List<float[]> vp = LeerVectores(Path.Combine(carpeta, "vectores_productos.f32"));
            List<float[]> vc = LeerVectores(Path.Combine(carpeta, "vectores_criterios.f32"));
            Assert.AreEqual(productos.Count, vp.Count, "Un vector por producto");
            Assert.AreEqual(criterios.Count, vc.Count, "Un vector por criterio");

            DatosCatalogoAsesor datos = new DatosCatalogoAsesor();
            List<VectorAsesor> vectores = new List<VectorAsesor>();
            List<string> fallos = new List<string>();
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
                if (BuscadorAsesor.TextoCriterio(criterio.Datos) != (string)textosCriterios[i] && fallos.Count < 10)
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
                float[] v0 = v[0].Select(x => (float)x.Value<double>()).ToArray();
                float[] v1 = v[1].Select(x => (float)x.Value<double>()).ToArray();
                ResultadoBusquedaAsesor r = BuscadorAsesor.Buscar(catalogo, pregunta, (JObject)caso["Entendido"], v0, v1);

                List<string> top = r.Candidatos.Select(i => catalogo.Productos[i].Producto).ToList();
                List<string> topEsperado = caso["Top"].Select(x => (string)x).ToList();
                List<int> criteriosEsperados = caso["Criterios"].Select(x => (int)x).ToList();
                List<string> problemas = new List<string>();
                if (!top.SequenceEqual(topEsperado))
                {
                    int d = Enumerable.Range(0, Math.Min(top.Count, topEsperado.Count)).FirstOrDefault(i => top[i] != topEsperado[i]);
                    problemas.Add($"Top distinto desde la posición {d}: esperado {string.Join(",", topEsperado.Skip(d).Take(5))}, obtenido {string.Join(",", top.Skip(d).Take(5))}");
                }
                if (!r.Criterios.SequenceEqual(criteriosEsperados))
                {
                    problemas.Add($"Criterios distintos: esperado {string.Join(",", criteriosEsperados)}, obtenido {string.Join(",", r.Criterios)}");
                }
                if (r.MensajeElegir != (string)caso["MensajeElegir"])
                {
                    problemas.Add("Mensaje distinto en la " + PrimeraDiferencia((string)caso["MensajeElegir"], r.MensajeElegir));
                }
                if (problemas.Count == 0)
                {
                    cuadran++;
                }
                else
                {
                    fallos.Add($"Caso {k + 1} «{pregunta}»: " + string.Join(" | ", problemas));
                }
            }
            string resumen = $"Paridad: {cuadran} de {casos.Count} casos cuadran.";
            TestContext?.WriteLine(resumen);
            Console.WriteLine(resumen);
            Assert.AreEqual(0, fallos.Count, resumen + "\n" + string.Join("\n", fallos));
            Assert.AreEqual(casos.Count, cuadran, resumen);
        }
    }
}
