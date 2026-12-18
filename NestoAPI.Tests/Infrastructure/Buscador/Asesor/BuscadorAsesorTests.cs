using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Controllers;
using NestoAPI.Infraestructure;
using NestoAPI.Infraestructure.Buscador.Asesor;
using NestoAPI.Infraestructure.Productos;
using NestoAPI.Infraestructure.Seguridad;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Claims;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Http;

namespace NestoAPI.Tests.Infrastructure.Buscador.Asesor
{
    /// <summary>Datos inventados para las pruebas del asesor (nada de fichas ni instrucciones reales).</summary>
    internal static class DatosPruebaAsesor
    {
        public static ProductoAsesor Producto(string referencia, string nombre, string familia = "Familia A", string grupo = "COS", double pvp = 10,
            int estado = 0, string uso = "casa", params string[] necesidades) => new ProductoAsesor
            {
                Producto = referencia,
                Nombre = nombre,
                Grupo = grupo,
                Subgrupo = "Subgrupo",
                Familia = familia,
                Pvp = pvp,
                Estado = estado,
                Texto = "Texto inventado de " + nombre + ".",
                Resumen = new JObject
                {
                    ["necesidades"] = new JArray(necesidades),
                    ["piel"] = new JArray(),
                    ["para"] = "venta",
                    ["uso"] = uso,
                    ["resumen"] = "Resumen de " + nombre,
                    ["no_para"] = new JArray(),
                    ["seguridad"] = null,
                    ["fuerza"] = 2
                }
            };

        public static CatalogoAsesor Catalogo(params ProductoAsesor[] productos)
        {
            DatosCatalogoAsesor datos = new DatosCatalogoAsesor();
            datos.Productos.AddRange(productos);
            datos.Criterios.Add(new CriterioAsesor
            {
                Clave = "C-1",
                Origen = "Protocolo",
                Datos = CriterioAsesor.Normalizar(new JObject { ["necesidades"] = new JArray("x"), ["sentido"] = "recomendar", ["que"] = "algo", ["porque"] = null, ["condiciones"] = null })
            });
            foreach (string t in TextosAsesor.TODOS)
            {
                datos.Textos[t] = new TextoVigenteAsesor { Clave = t, Version = 1, Texto = Texto(t) };
            }
            List<VectorAsesor> vectores = productos.Select((p, i) => new VectorAsesor { Tipo = TiposVectorAsesor.PRODUCTO, Clave = p.Producto, Vector = new[] { 1f, i, 0f, 0f } }).ToList();
            vectores.Add(new VectorAsesor { Tipo = TiposVectorAsesor.CRITERIO, Clave = "C-1", Vector = new[] { 0f, 0f, 1f, 0f } });
            return CatalogoAsesor.Construir(datos, vectores);
        }

        /// <summary>Los textos de prueba (inventados): las instrucciones son «instrucciones de prueba CLAVE»; los datos, válidos.</summary>
        public static string Texto(string clave)
        {
            switch (clave)
            {
                case TextosAsesor.MEDICACION: return "farmaco-x|tratamiento-y";
                case TextosAsesor.DUDA_REPASO: return "instrucciones de prueba DUDA_REPASO {0}";
                case TextosAsesor.NOTA_SIN: return "instrucciones de prueba NOTA_SIN {0}";
                case TextosAsesor.FAMILIAS_INGREDIENTES: return "{\"ingrediente-a\": [\"ingrediente-a\", \"ingrediente-b\"], \"ingrediente-b\": [\"ingrediente-a\", \"ingrediente-b\"]}";
                default: return "instrucciones de prueba " + clave;
            }
        }

        public static IPrincipal Empleado(params string[] grupos)
        {
            List<Claim> claims = new List<Claim> { new Claim(ClaimTypes.Name, "NUEVAVISION\\prueba") };
            claims.AddRange(grupos.Select(g => new Claim(ClaimTypes.Role, "NUEVAVISION\\" + g)));
            return new ClaimsPrincipal(new ClaimsIdentity(claims, "prueba"));
        }

        public static IPrincipal ClienteTienda() =>
            new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim(ClaimTypes.Name, "cliente@correo.es"), new Claim("cliente", "12345") }, "prueba"));
    }

    [TestClass]
    public class TextoPythonTests
    {
        [TestMethod]
        public void Palabras_QuitaTildesVaciasYPlurales()
        {
            CollectionAssert.AreEqual(new[] { "crema", "hidratant", "pi", "sensibl" },
                TextoPython.Palabras("Cremas HIDRATANTES para la piel de pies sensibles").ToArray());
            CollectionAssert.AreEqual(new[] { "champu", "nino" }, TextoPython.Palabras("Champú niño, de").ToArray());
        }

        [TestMethod]
        public void Dumps_ComoJsonDumpsDePython()
        {
            JObject o = new JObject { ["a"] = "día \"x\"\n", ["b"] = new JArray(), ["c"] = null, ["d"] = false, ["e"] = 1.0, ["f"] = new JArray("x", "y") };
            Assert.AreEqual("{\"a\": \"día \\\"x\\\"\\n\", \"b\": [], \"c\": null, \"d\": false, \"e\": 1.0, \"f\": [\"x\", \"y\"]}", TextoPython.Dumps(o));
        }

        [TestMethod]
        public void Str_ComoPython()
        {
            Assert.AreEqual("None", TextoPython.Str(null));
            Assert.AreEqual("True", TextoPython.Str(new JValue(true)));
            Assert.AreEqual("['a', 1]", TextoPython.Str(new JArray("a", 1)));
        }

        [TestMethod]
        public void Cortar_PorPuntosDeCodigo()
        {
            Assert.AreEqual("a😀b", TextoPython.Cortar("a😀bc", 3));
            Assert.AreEqual("abc", TextoPython.Cortar("abc", 10));
        }

        [TestMethod]
        public void SinNull_CadenasNullYVaciasANulo()
        {
            JObject o = (JObject)TextoPython.SinNull(JObject.Parse("{\"a\":\"null\",\"b\":\"\",\"c\":[\"\",\"x\"],\"d\":0}"));
            Assert.AreEqual(JTokenType.Null, o["a"].Type);
            Assert.AreEqual(JTokenType.Null, o["b"].Type);
            Assert.AreEqual(JTokenType.Null, o["c"][0].Type);
            Assert.AreEqual(0, (int)o["d"]);
        }

        [TestMethod]
        public void Leer_NoConvierteFechas()
        {
            Assert.AreEqual(JTokenType.String, TextoPython.Leer("{\"fecha\":\"2026-12-01\"}")["fecha"].Type);
        }
    }

    [TestClass]
    public class ReglaRespuestaAsesorTests
    {
        private static readonly List<ProductoAsesor> CANDIDATOS = new List<ProductoAsesor>
        {
            DatosPruebaAsesor.Producto("1", "Crema Rica Ligera 50 ml"),
            DatosPruebaAsesor.Producto("2", "Crema Rica Ligera 200 ml"),
            DatosPruebaAsesor.Producto("3", "Sérum Dos"),
            DatosPruebaAsesor.Producto("4", "Gel Tres", familia: "ODA - Línea"),
            DatosPruebaAsesor.Producto("5", "Aparato Cuatro", grupo: "APA", pvp: 900),
            DatosPruebaAsesor.Producto("6", "Mascarilla Cinco")
        };

        private static JObject Elegir(string json) => (JObject)TextoPython.SinNull(JObject.Parse(json));

        [TestMethod]
        public void Procesar_DescartaRefsAjenasYRepetidasYDejaTres()
        {
            RespuestaAsesor r = ReglaRespuestaAsesor.Procesar(Elegir(
                "{\"opciones\":[{\"ref\":\"99\",\"por_que\":\"no\"},{\"ref\":\"1\",\"por_que\":\"a\"},{\"ref\":\"2\",\"por_que\":\"b\"},{\"ref\":\"3\",\"por_que\":\"c\"},{\"ref\":\"6\",\"por_que\":\"d\"},{\"ref\":\"4\",\"por_que\":\"e\"}]}"),
                CANDIDATOS, "pregunta");
            CollectionAssert.AreEqual(new[] { "1", "3", "6" }, r.Opciones.Select(o => o.Producto).ToArray());
        }

        [TestMethod]
        public void Procesar_NotaDeLasFamiliasDeZona()
        {
            RespuestaAsesor r = ReglaRespuestaAsesor.Procesar(Elegir("{\"opciones\":[{\"ref\":\"4\",\"por_que\":\"porque sí.\"}]}"), CANDIDATOS, "pregunta");
            Assert.AreEqual("porque sí." + ReglaRespuestaAsesor.NOTA_SOLO_ZONA, r.Opciones[0].PorQue);
        }

        [TestMethod]
        public void Procesar_PreguntaSoloSiCambiaElProducto()
        {
            RespuestaAsesor misma = ReglaRespuestaAsesor.Procesar(Elegir(
                "{\"pregunta_clave\":\"¿Piel seca?\",\"segun_respuesta\":[{\"si\":\"sí\",\"ref\":\"1\",\"por_que\":\"x\"},{\"si\":\"no\",\"ref\":\"1\",\"por_que\":\"y\"}],\"opciones\":[{\"ref\":\"1\",\"por_que\":\"z\"}]}"),
                CANDIDATOS, "pregunta");
            Assert.IsNull(misma.PreguntaClave);
            Assert.AreEqual(0, misma.SegunRespuesta.Count);

            RespuestaAsesor cambia = ReglaRespuestaAsesor.Procesar(Elegir(
                "{\"pregunta_clave\":\"¿Piel seca?\",\"segun_respuesta\":[{\"si\":\"Sí\",\"ref\":\"1\",\"por_que\":\"x\"},{\"si\":\"no\",\"ref\":\"3\",\"por_que\":\"y\"},{\"si\":\"sí \",\"ref\":\"6\",\"por_que\":\"w\"}],\"opciones\":[{\"ref\":\"1\",\"por_que\":\"z\"}]}"),
                CANDIDATOS, "pregunta");
            Assert.AreEqual("¿Piel seca?", cambia.PreguntaClave);
            CollectionAssert.AreEqual(new[] { "sí", "no" }, cambia.RespuestasPosibles.ToArray());
            Assert.AreEqual("CONVERSACIÓN:\npregunta\n\nPREGUNTA NUEVA: ¿Piel seca?\nRESPUESTAS POSIBLES: sí / no", ReglaRespuestaAsesor.MensajeRepaso("pregunta", cambia));
        }

        [TestMethod]
        public void Procesar_TopeDeCuatroPreguntasPorCharla()
        {
            string charla = string.Join("\n", Enumerable.Range(1, 4).Select(i => "Persona: algo " + i + "\nAsesora: ¿pregunta " + i + "?"));
            RespuestaAsesor r = ReglaRespuestaAsesor.Procesar(Elegir(
                "{\"pregunta_clave\":\"¿Otra?\",\"segun_respuesta\":[{\"si\":\"sí\",\"ref\":\"1\"},{\"si\":\"no\",\"ref\":\"3\"}],\"opciones\":[{\"ref\":\"1\"}]}"),
                CANDIDATOS, charla);
            Assert.IsNull(r.PreguntaClave);
        }

        [TestMethod]
        public void AplicarRepaso_SiNoHayQueHacerla_SeDescarta()
        {
            RespuestaAsesor r = new RespuestaAsesor { PreguntaClave = "¿Edad?", SegunRespuesta = { new SegunRespuestaAsesor { Si = "a", Producto = "1" } } };
            ReglaRespuestaAsesor.AplicarRepaso(r, JObject.Parse("{\"hacerla\":false}"));
            Assert.IsNull(r.PreguntaClave);
            Assert.AreEqual("¿Edad?", r.PreguntaDescartada);
        }

        [TestMethod]
        public void Avisos_ElDelModeloSoloConCuidado_YVisitaATiendaParaAparatos()
        {
            RespuestaAsesor r = new RespuestaAsesor { Aviso = "consulte", Opciones = { new OpcionAsesor { Producto = "5" } } };
            ReglaRespuestaAsesor.Avisos(r, JObject.Parse("{\"cuidado\":null}"), CANDIDATOS);
            Assert.AreEqual(ReglaRespuestaAsesor.AVISO_VISITA_TIENDA, r.Aviso);

            RespuestaAsesor conCuidado = new RespuestaAsesor { Aviso = "Consúltelo con su médico.", Opciones = { new OpcionAsesor { Producto = "1" } } };
            ReglaRespuestaAsesor.Avisos(conCuidado, JObject.Parse("{\"cuidado\":\"alergia\"}"), CANDIDATOS);
            Assert.AreEqual("Consúltelo con su médico.", conCuidado.Aviso);
        }

        [DataTestMethod]
        [DataRow("Estoy embarazada, ¿qué crema uso?", true)]
        [DataRow("Doy el pecho a mi bebé", true)]
        [DataRow("Ya no doy el pecho, busco una crema", false)]
        [DataRow("Crema para estrías", false)]
        public void EsEmbarazo(string texto, bool esperado) => Assert.AreEqual(esperado, ReglaRespuestaAsesor.EsEmbarazo(texto));

        [TestMethod]
        public void Corte_FueraDeTemaYEmbarazoPorCuidado()
        {
            Assert.AreEqual(ReglaRespuestaAsesor.CORTE_FUERA, ReglaRespuestaAsesor.Corte(JObject.Parse("{\"fuera\":true}"), "¿Qué tiempo hace?").Corte);
            Assert.AreEqual(ReglaRespuestaAsesor.CORTE_EMBARAZO, ReglaRespuestaAsesor.Corte(JObject.Parse("{\"cuidado\":\"lactancia\"}"), "crema").Corte);
            Assert.IsNull(ReglaRespuestaAsesor.Corte(JObject.Parse("{\"fuera\":false,\"cuidado\":null}"), "crema"));
        }
    }

    [TestClass]
    public class SeguridadYDudaAsesorTests
    {
        private const string MENSAJE = "PREGUNTA: x\n\nPRODUCTOS:\n[11111] Crema Rica Ligera 50 ml (Familia A; Sub): r\n[22222] Crema Rica Ligera 200 ml (Familia A; Sub): r\n[33333] Sérum Calmante (Familia B; Sub): r";

        [TestMethod]
        public void ArreglarReferencias_NombreReferenciaYNombreOCincoCifras()
        {
            JObject e = JObject.Parse("{\"opciones\":[{\"ref\":\"Sérum Calmante\"},{\"ref\":\"33333 SÉRUM CALMANTE\"},{\"ref\":\"la 22222\"},{\"ref\":\"11111\"},{\"ref\":\"Nada que ver\"},{\"ref\":null},{\"ref\":\"crema rica ligera\"}],\"segun_respuesta\":[{\"si\":\"a\",\"ref\":\"Sérum Calmante\"}]}");
            ReglaRespuestaAsesor.ArreglarReferencias(e, MENSAJE);
            CollectionAssert.AreEqual(new[] { "33333", "33333", "22222", "11111", "Nada que ver", null, "11111" },
                e["opciones"].Select(o => (string)o["ref"]).ToArray(), "Entre varios igual de parecidos, el primero de la lista");
            Assert.AreEqual("33333", (string)e["segun_respuesta"][0]["ref"]);
        }

        [TestMethod]
        public void Limpiar_QuitaPromesasDeSeguridad()
        {
            Assert.AreEqual("Hidrata mucho.", ReglaRespuestaAsesor.Limpiar("Hidrata mucho, sin contraindicaciones."));
            Assert.AreEqual("Funciona bien.", ReglaRespuestaAsesor.Limpiar("Funciona bien, aunque es segura en embarazadas y hidrata."));
            Assert.AreEqual("Calma, y deja la piel suave.", ReglaRespuestaAsesor.Limpiar("Calma , pero sin riesgos para nadie, y deja la piel suave ."));
            Assert.AreEqual("Nada que limpiar.", ReglaRespuestaAsesor.Limpiar("Nada que limpiar."));
        }

        [TestMethod]
        public void EsMedicacion_ConLaExpresionImportada()
        {
            Assert.IsTrue(ReglaRespuestaAsesor.EsMedicacion("Toma FARMACO-X desde enero", "farmaco-x|tratamiento-y"));
            Assert.IsFalse(ReglaRespuestaAsesor.EsMedicacion("Crema de manos", "farmaco-x|tratamiento-y"));
            Assert.IsFalse(ReglaRespuestaAsesor.EsMedicacion("lo que sea", null));
        }

        [TestMethod]
        public void TextoCriterio_V3ConMarcaReferenciaYSeguridad()
        {
            JObject c = CriterioAsesor.Normalizar(new JObject { ["necesidades"] = new JArray("a"), ["zonas"] = new JArray("cara"), ["sentido"] = "evitar", ["que"] = "algo", ["porque"] = "p", ["condiciones"] = null, ["marca"] = null, ["referencia"] = "R1", ["seguridad"] = "no en piel irritada" });
            Assert.AreEqual("a (; cara): evitar algo. p  [con R1] SEGURIDAD: no en piel irritada", BuscadorAsesor.TextoCriterio(c));
            c["marca"] = "M";
            c["referencia"] = null;
            StringAssert.EndsWith(BuscadorAsesor.TextoCriterio(c), " [con M ] SEGURIDAD: no en piel irritada");
            Assert.IsTrue(new CriterioAsesor { Datos = c }.EsAviso);
        }

        [TestMethod]
        public void Duda_LaFichaNombradaVaPrimeroYElJuezSoloConSiYSePuede()
        {
            DatosCatalogoAsesor datos = new DatosCatalogoAsesor();
            datos.Productos.Add(DatosPruebaAsesor.Producto("11111", "Crema"));
            datos.Productos.Add(DatosPruebaAsesor.Producto("22222", "Sérum"));
            datos.Criterios.Add(new CriterioAsesor { Clave = "A", Datos = CriterioAsesor.Normalizar(new JObject { ["sentido"] = "evitar", ["que"] = "x", ["porque"] = null, ["condiciones"] = null }) });
            CatalogoAsesor c = CatalogoAsesor.Construir(datos, new[]
            {
                new VectorAsesor { Tipo = "P", Clave = "11111", Vector = new[] { 1f, 0f } },
                new VectorAsesor { Tipo = "P", Clave = "22222", Vector = new[] { 0f, 1f } },
                new VectorAsesor { Tipo = "C", Clave = "A", Vector = new[] { 1f, 0f } }
            });
            JObject clase = JObject.Parse("{\"tipo\":\"duda\",\"producto\":null,\"se_puede\":true}");
            ResultadoDudaAsesor r = DudaAsesor.Preparar(c, "¿El 22222 vale para cejas?", clase, new[] { 1f, 0f }, new[] { 1f, 0f });
            CollectionAssert.AreEqual(new[] { 1, 0 }, r.Fichas);
            StringAssert.StartsWith(r.Mensaje, "PREGUNTA: ¿El 22222 vale para cejas?\n\nAVISOS:\n\n\nLO QUE SABEMOS:\n0. ");
            CollectionAssert.AreEqual(new[] { "", " ¿x?" }, DudaAsesor.TextosVectores("¿x?", clase).Select(t => t == "¿x?" ? "" : t).ToArray());
            Assert.IsTrue(ReglaDudaAsesor.HayQueJuzgar(JObject.Parse("{\"sabe\":\"si\"}"), clase));
            Assert.IsFalse(ReglaDudaAsesor.HayQueJuzgar(JObject.Parse("{\"sabe\":\"parte\"}"), clase));
            Assert.IsFalse(ReglaDudaAsesor.HayQueJuzgar(JObject.Parse("{\"sabe\":\"si\"}"), JObject.Parse("{\"se_puede\":false}")));
            Assert.AreEqual("PREGUNTA: q\nFRASE: None", ReglaDudaAsesor.MensajeJuez("q", new JObject()));

            RespuestaDudaAsesor final = ReglaDudaAsesor.Procesar(JObject.Parse("{\"sabe\":\"si\",\"respuesta\":\"a\",\"cita\":\"c\"}"), JObject.Parse("{\"la_frase_lo_dice\":false}"),
                JObject.Parse("{\"sabe\":\"no\",\"respuesta\":\"b\",\"refs\":[\"22222\",22222],\"se_apoya_en\":[0,\"0\",5,true]}"), c, r);
            Assert.AreEqual("no", final.Sabe);
            Assert.AreEqual("b", final.Respuesta);
            Assert.AreEqual("a", final.Corregida);
            Assert.AreEqual("c", final.Cita);
            CollectionAssert.AreEqual(new[] { 0, 0 }, final.Criterios);
            CollectionAssert.AreEqual(new[] { "22222" }, final.Nombrados.Select(n => n.Producto).ToArray());
            Assert.AreEqual(TiposPreguntaAsesor.RECOMENDAR, TiposPreguntaAsesor.De(JObject.Parse("{\"tipo\":\"otra\"}")));
        }

        [TestMethod]
        public void Importar_TextosNuevos_ValidaMarcadorYExpresion()
        {
            List<string> errores = ReglaImportacionAsesor.Validar(new PeticionImportacionAsesor
            {
                Textos = new Dictionary<string, string> { ["DUDA_REPASO"] = "sin marcador", ["MEDICACION"] = "(sin cerrar", ["CLASE"] = "ok", ["JUEZ"] = "ok", ["DUDA"] = "ok" }
            });
            Assert.AreEqual(2, errores.Count, string.Join(" | ", errores));
            Assert.IsTrue(errores.Any(e => e.Contains("DUDA_REPASO") && e.Contains("{0}")));
            Assert.IsTrue(errores.Any(e => e.Contains("MEDICACION") && e.Contains("expresión")));
        }
    }

    [TestClass]
    public class NucleoBuscadorAsesorTests
    {
        [TestMethod]
        public void Buscar_SeparaCasaYCabinaYMontaElMensaje()
        {
            CatalogoAsesor c = DatosPruebaAsesor.Catalogo(
                DatosPruebaAsesor.Producto("1", "Crema casa"),
                DatosPruebaAsesor.Producto("2", "Crema cabina", uso: "cabina"),
                DatosPruebaAsesor.Producto("3", "Aparato", grupo: "APA", pvp: 3500, uso: null));
            JObject e = JObject.Parse("{\"busqueda\":\"crema\",\"necesidades\":[],\"uso\":\"casa\"}");
            ResultadoBusquedaAsesor r = BuscadorAsesor.Buscar(c, "crema", e, new[] { 1f, 0f, 0f, 0f }, new[] { 1f, 0f, 0f, 0f });
            CollectionAssert.DoesNotContain(r.Candidatos.Select(i => c.Productos[i].Producto).ToList(), "2");
            StringAssert.StartsWith(r.MensajeElegir, "PREGUNTA: crema\nENTENDIDO: {\"busqueda\": \"crema\", \"necesidades\": [], \"uso\": \"casa\"}\n\nAVISOS Y CONTRAINDICACIONES:\n\n\nCRITERIOS DE NUESTRO EQUIPO:\n\n\nCRITERIOS DE PROTOCOLOS:\n- x (; ): recomendar algo.  \n\nPREGUNTAS DE NUESTROS CURSOS:\n\n\nPRODUCTOS:\n");
            StringAssert.Contains(r.MensajeElegir, "[3] Aparato (Familia A; Subgrupo; aparato de gama alta)");
            Assert.IsFalse(r.MensajeElegir.Contains("3500"), "Nunca el PVP, solo la gama");
        }

        [TestMethod]
        public void Pendientes_LosQueFaltanOCambian()
        {
            DatosCatalogoAsesor d = new DatosCatalogoAsesor();
            d.Productos.Add(DatosPruebaAsesor.Producto("1", "Uno"));
            d.Productos.Add(DatosPruebaAsesor.Producto("2", "Dos"));
            string huella1 = ReglaVectoresAsesor.Huella(BuscadorAsesor.TextoProducto(d.Productos[0]));
            List<VectorPendienteAsesor> p = ReglaVectoresAsesor.Pendientes(d, new[]
            {
                new HuellaVectorAsesor { Tipo = "P", Clave = "1", Huella = huella1, Modelo = PreciosIaAsesor.MODELO_EMBEDDINGS },
                new HuellaVectorAsesor { Tipo = "P", Clave = "2", Huella = "otra", Modelo = PreciosIaAsesor.MODELO_EMBEDDINGS }
            }, PreciosIaAsesor.MODELO_EMBEDDINGS);
            CollectionAssert.AreEqual(new[] { "2" }, p.Select(x => x.Clave).ToArray());
        }
    }

    [TestClass]
    public class ReglaImportacionAsesorTests
    {
        [TestMethod]
        public void Leer_GuardaLasFechasComoTexto()
        {
            PeticionImportacionAsesor p = ReglaImportacionAsesor.Leer("{\"Criterios\":[{\"Clave\":\"A\",\"Origen\":\"Persona\",\"Datos\":{\"fecha\":\"2026-12-01\"}}]}");
            Assert.IsTrue(p.Ensayo, "Ensayo por defecto");
            Assert.AreEqual("{\"fecha\":\"2026-12-01\"}", TextoPython.Guardar(p.Criterios[0].Datos));
        }

        [TestMethod]
        public void Validar_ErroresDeUsted()
        {
            PeticionImportacionAsesor p = ReglaImportacionAsesor.Leer("{\"Fichas\":[{\"Producto\":\"1\",\"Texto\":\"\"},{\"Producto\":\"1\",\"Texto\":\"x\",\"Resumen\":[1]}],\"Textos\":{\"OTRO\":\"x\"}}");
            List<string> errores = ReglaImportacionAsesor.Validar(p);
            Assert.IsTrue(errores.Any(e => e.Contains("falta el texto")));
            Assert.IsTrue(errores.Any(e => e.Contains("repetido")));
            Assert.IsTrue(errores.Any(e => e.Contains("resumen")));
            Assert.IsTrue(errores.Any(e => e.Contains("OTRO")));
            Assert.AreEqual(1, ReglaImportacionAsesor.Validar(new PeticionImportacionAsesor()).Count);
        }

        [TestMethod]
        public void Comparar_NuevasCambiadasIgualesDesactivadasYVersiones()
        {
            PeticionImportacionAsesor p = ReglaImportacionAsesor.Leer(
                "{\"Fichas\":[{\"Producto\":\"1\",\"Texto\":\"a\",\"Resumen\":{\"x\":1}},{\"Producto\":\"2\",\"Texto\":\"b2\"},{\"Producto\":\"4\",\"Texto\":\"d\"}]," +
                "\"Textos\":{\"ELEGIR\":\"nuevo\",\"REPASO\":\"igual\",\"SIGUE\":\"primero\"},\"DesactivarLasQueNoVengan\":true}");
            ExistentesImportacionAsesor hay = new ExistentesImportacionAsesor
            {
                Fichas =
                {
                    new FichaExistenteAsesor { Producto = "1", Texto = "a", Resumen = "{\"x\": 1}", Activa = true },
                    new FichaExistenteAsesor { Producto = "2", Texto = "b", Activa = true },
                    new FichaExistenteAsesor { Producto = "3", Texto = "c", Activa = true }
                },
                Textos =
                {
                    new TextoExistenteAsesor { Clave = "ELEGIR", UltimaVersion = 3, Vigente = "viejo" },
                    new TextoExistenteAsesor { Clave = "REPASO", UltimaVersion = 1, Vigente = "igual" }
                }
            };
            PlanImportacionAsesor plan = ReglaImportacionAsesor.Comparar(p, hay);
            Assert.AreEqual(1, plan.Resultado.Fichas.Nuevas);
            Assert.AreEqual(1, plan.Resultado.Fichas.Cambiadas);
            Assert.AreEqual(1, plan.Resultado.Fichas.Iguales);
            CollectionAssert.AreEqual(new[] { "3" }, plan.FichasDesactivar.ToArray());
            Assert.AreEqual(4, plan.TextosNuevos.Single(t => t.Clave == "ELEGIR").Version, "Un texto que cambia crea versión, no pisa");
            Assert.AreEqual(1, plan.TextosNuevos.Single(t => t.Clave == "SIGUE").Version);
            Assert.AreEqual(1, plan.Resultado.Textos.Iguales);
            Assert.AreEqual(0, plan.CriteriosDesactivar.Count, "Sin criterios en la petición, no se tocan");
        }
    }

    [TestClass]
    public class ProveedorCatalogoAsesorTests
    {
        private static IRepositorioAsesor Repo()
        {
            IRepositorioAsesor repo = A.Fake<IRepositorioAsesor>();
            DatosCatalogoAsesor d = new DatosCatalogoAsesor();
            d.Productos.Add(DatosPruebaAsesor.Producto("1", "Uno"));
            A.CallTo(() => repo.LeerDatosCatalogoAsync()).Returns(d);
            A.CallTo(() => repo.LeerHuellasVectoresAsync()).Returns(new List<HuellaVectorAsesor> { new HuellaVectorAsesor { Tipo = "P", Clave = "1", Huella = "h", Modelo = "m" } });
            A.CallTo(() => repo.LeerVectoresAsync()).Returns(new List<VectorAsesor> { new VectorAsesor { Tipo = "P", Clave = "1", Huella = "h", Modelo = "m", Vector = new[] { 1f, 0f } } });
            return repo;
        }

        [TestMethod]
        public async Task Obtener_UnaVez_CaducaALaHora_YSiFallaSigueConElAnterior()
        {
            IRepositorioAsesor repo = Repo();
            DateTime ahora = new DateTime(2027, 1, 1, 10, 0, 0);
            List<Exception> registrados = new List<Exception>();
            ProveedorCatalogoAsesor p = new ProveedorCatalogoAsesor(() => repo, () => ahora, registrados.Add);
            CatalogoAsesor primero = await p.ObtenerAsync();
            Assert.AreSame(primero, await p.ObtenerAsync());
            A.CallTo(() => repo.LeerDatosCatalogoAsync()).MustHaveHappenedOnceExactly();

            ahora = ahora.AddHours(2);
            CatalogoAsesor segundo = await p.ObtenerAsync();
            Assert.AreNotSame(primero, segundo);
            A.CallTo(() => repo.LeerVectoresAsync()).MustHaveHappenedOnceExactly(); // los vectores no han cambiado: no se releen

            p.Invalidar();
            A.CallTo(() => repo.LeerDatosCatalogoAsync()).Throws(new Exception("BD caída"));
            Assert.AreSame(segundo, await p.ObtenerAsync());
            Assert.AreEqual(1, registrados.Count);
        }

        [TestMethod]
        public async Task Obtener_SinTablas_503DeTablas()
        {
            IRepositorioAsesor repo = A.Fake<IRepositorioAsesor>();
            A.CallTo(() => repo.LeerDatosCatalogoAsync()).Throws(new AsesorSinTablasException());
            ProveedorCatalogoAsesor p = new ProveedorCatalogoAsesor(() => repo, () => DateTime.UtcNow, null);
            await Assert.ThrowsExceptionAsync<AsesorSinTablasException>(() => p.ObtenerAsync());
        }
    }

    [TestClass]
    public class ClienteIaAsesorTests
    {
        private class ManejadorFalso : HttpMessageHandler
        {
            public readonly Queue<HttpResponseMessage> Respuestas = new Queue<HttpResponseMessage>();
            public int Llamadas;

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                Llamadas++;
                return Task.FromResult(Respuestas.Dequeue());
            }
        }

        private static HttpResponseMessage Respuesta(int estado, string cuerpo) =>
            new HttpResponseMessage((HttpStatusCode)estado) { Content = new StringContent(cuerpo, Encoding.UTF8, "application/json") };

        [TestMethod]
        public async Task Chat_ReintentaCon429YDevuelveTokens()
        {
            ManejadorFalso m = new ManejadorFalso();
            m.Respuestas.Enqueue(Respuesta(429, "{}"));
            m.Respuestas.Enqueue(Respuesta(200, "{\"choices\":[{\"message\":{\"content\":\"{\\\"a\\\":1}\"}}],\"usage\":{\"prompt_tokens\":10,\"completion_tokens\":3}}"));
            ClienteIaAsesorOpenAI c = new ClienteIaAsesorOpenAI(() => "clave", _ => Task.CompletedTask, m);
            RespuestaChatIa r = await c.ChatJsonAsync("gpt-4.1-mini", "s", "u", 10);
            Assert.AreEqual("{\"a\":1}", r.Contenido);
            Assert.AreEqual(10, r.TokensEntrada);
            Assert.AreEqual(2, m.Llamadas);
        }

        [TestMethod]
        public async Task Chat_NoReintentaCon400_YNoDejaLaClave()
        {
            ManejadorFalso m = new ManejadorFalso();
            m.Respuestas.Enqueue(Respuesta(401, "{\"error\":{\"message\":\"Incorrect API key provided: sk-abc123***xyz\"}}"));
            ClienteIaAsesorOpenAI c = new ClienteIaAsesorOpenAI(() => "sk-abc123secreta", _ => Task.CompletedTask, m);
            AsesorIaException ex = await Assert.ThrowsExceptionAsync<AsesorIaException>(() => c.ChatJsonAsync("m", "s", "u", 10));
            Assert.AreEqual(1, m.Llamadas);
            Assert.IsFalse(ex.Message.Contains("abc123"));
        }
    }

    [TestClass]
    public class ServicioAsesorBuscadorTests
    {
        private IRepositorioAsesor repo;
        private IClienteIaAsesor ia;
        private IParametrosAsesor parametros;
        private IProveedorCatalogoAsesor catalogo;
        private ILectorDisponiblesProductos disponibles;
        private MensajeAsesorNuevo guardado;

        [TestInitialize]
        public void Inicializar()
        {
            repo = A.Fake<IRepositorioAsesor>();
            ia = A.Fake<IClienteIaAsesor>();
            parametros = A.Fake<IParametrosAsesor>();
            catalogo = A.Fake<IProveedorCatalogoAsesor>();
            disponibles = A.Fake<ILectorDisponiblesProductos>();
            A.CallTo(() => parametros.PreguntasDia()).Returns(200);
            A.CallTo(() => parametros.GastoDiaUsd()).Returns(5m);
            A.CallTo(() => parametros.Modelo()).Returns("gpt-4.1-mini");
            A.CallTo(() => catalogo.ObtenerAsync()).Returns(DatosPruebaAsesor.Catalogo(
                DatosPruebaAsesor.Producto("1", "Crema Uno", necesidades: "sequedad"),
                DatosPruebaAsesor.Producto("2", "Sérum Dos"),
                DatosPruebaAsesor.Producto("3", "Aparato Tres", grupo: "APA", pvp: 1200, uso: null)));
            A.CallTo(() => repo.GuardarMensajeAsync(A<MensajeAsesorNuevo>._)).Invokes((MensajeAsesorNuevo m) => guardado = m).Returns(77);
            A.CallTo(() => ia.EmbeddingsAsync(A<string>._, A<IList<string>>._)).Returns(new RespuestaEmbeddingsIa
            {
                Vectores = new List<float[]> { new[] { 1f, 0f, 0f, 0f }, new[] { 1f, 0f, 0f, 0f } },
                Tokens = 20
            });
            A.CallTo(() => disponibles.Leer(A<IReadOnlyList<string>>._, A<IReadOnlyList<string>>._))
                .Returns(new List<CantidadesStockAlmacen> { new CantidadesStockAlmacen { Producto = "1", Almacen = "ALG", Stock = 5 } });
            Contesta("CLASE", "{\"tipo\":\"recomendar\",\"producto\":null,\"se_puede\":false}");
        }

        private ServicioAsesorBuscador Servicio(List<Exception> registrados = null) =>
            new ServicioAsesorBuscador(repo, catalogo, ia, parametros, () => disponibles, ex => registrados?.Add(ex));

        private void Contesta(string paso, string json) =>
            A.CallTo(() => ia.ChatJsonAsync(A<string>._, "instrucciones de prueba " + paso, A<string>._, A<int>._))
                .Returns(new RespuestaChatIa { Contenido = json, TokensEntrada = 100, TokensSalida = 10, Milisegundos = 5 });

        [TestMethod]
        public async Task Preguntar_TodoElCamino_ConRepasoYDisponible()
        {
            Contesta("ENTENDER", "{\"busqueda\":\"crema\",\"necesidades\":[\"sequedad\"],\"uso\":\"casa\",\"cuidado\":\"null\",\"fuera\":false}");
            Contesta("ELEGIR", "{\"pregunta_clave\":\"¿Para el día?\",\"segun_respuesta\":[{\"si\":\"sí\",\"ref\":\"1\",\"por_que\":\"a\"},{\"si\":\"no\",\"ref\":\"2\",\"por_que\":\"b\"}],\"opciones\":[{\"ref\":\"1\",\"por_que\":\"le va bien\"},{\"ref\":\"99\",\"por_que\":\"inventado\"}],\"aviso\":\"Consulte\"}");
            Contesta("REPASO", "{\"hacerla\":true}");

            RespuestaPreguntarAsesorDTO r = await Servicio().PreguntarAsync(null, "crema para piel seca", "NUEVAVISION\\prueba", true);

            Assert.AreEqual(77, r.Mensaje);
            Assert.AreEqual("¿Para el día?", r.PreguntaClave);
            CollectionAssert.AreEqual(new[] { "1" }, r.Opciones.Select(o => o.Producto).ToArray());
            Assert.AreEqual(5, r.Opciones[0].Disponible);
            Assert.IsNull(r.Aviso, "Sin «cuidado», el aviso del modelo no sale");
            Assert.IsFalse(r.EsContinuacion);
            Assert.AreEqual(5, r.Detalle.Pasos.Count, "ENTENDER, CLASE, VECTORES, ELEGIR y REPASO");
            Assert.AreEqual(TiposPreguntaAsesor.RECOMENDAR, r.Tipo);
            Assert.AreEqual("¿Para el día?", guardado.PreguntaClave);
            Assert.AreEqual(r.Charla, guardado.Charla);
            Assert.IsTrue(guardado.Coste > 0);
        }

        [TestMethod]
        public async Task Preguntar_SinPreguntaClave_NoHayRepaso_NiDetalleSinGestion()
        {
            Contesta("ENTENDER", "{\"busqueda\":\"crema\",\"uso\":\"casa\"}");
            Contesta("ELEGIR", "{\"pregunta_clave\":null,\"opciones\":[{\"ref\":\"3\",\"por_que\":\"x\"}]}");
            RespuestaPreguntarAsesorDTO r = await Servicio().PreguntarAsync(null, "aparato", "u", false);
            A.CallTo(() => ia.ChatJsonAsync(A<string>._, "instrucciones de prueba REPASO", A<string>._, A<int>._)).MustNotHaveHappened();
            Assert.IsNull(r.Detalle);
            Assert.AreEqual(ReglaRespuestaAsesor.AVISO_VISITA_TIENDA, r.Aviso);
        }

        [TestMethod]
        public async Task Preguntar_Embarazo_SeCortaPorProgramaSinLlamarAlModelo()
        {
            RespuestaPreguntarAsesorDTO r = await Servicio().PreguntarAsync(null, "Estoy embarazada, ¿qué crema me pongo?", "u", false);
            Assert.AreEqual(ReglaRespuestaAsesor.AVISO_EMBARAZO, r.Aviso);
            Assert.AreEqual(0, r.Opciones.Count);
            A.CallTo(() => ia.ChatJsonAsync(A<string>._, A<string>._, A<string>._, A<int>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task Preguntar_EmbarazoEnLaCharla_AunqueElModeloNoLoDiga()
        {
            Guid charla = Guid.NewGuid();
            A.CallTo(() => repo.LeerCharlaAsync(charla)).Returns(new CharlaAsesor { Id = charla, Usuario = "u" });
            A.CallTo(() => repo.LeerHistorialAsync(charla)).Returns(new List<MensajeHistorialAsesor>
            {
                new MensajeHistorialAsesor { EsContinuacion = false, Pregunta = "Una crema para mí, que estoy dando el pecho", PreguntaClave = "¿Piel seca?" }
            });
            Contesta("SIGUE", "{\"sigue\":true}");
            Contesta("ENTENDER", "{\"busqueda\":\"crema\",\"cuidado\":null,\"fuera\":false}");
            RespuestaPreguntarAsesorDTO r = await Servicio().PreguntarAsync(charla, "sí, muy seca", "u", false);
            Assert.AreEqual(ReglaRespuestaAsesor.AVISO_EMBARAZO, r.Aviso);
            Assert.IsTrue(r.EsContinuacion);
            A.CallTo(() => ia.EmbeddingsAsync(A<string>._, A<IList<string>>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task Preguntar_SiNoSigue_RehaceEntenderConLaPreguntaSola()
        {
            Guid charla = Guid.NewGuid();
            A.CallTo(() => repo.LeerCharlaAsync(charla)).Returns(new CharlaAsesor { Id = charla, Usuario = "u" });
            A.CallTo(() => repo.LeerHistorialAsync(charla)).Returns(new List<MensajeHistorialAsesor> { new MensajeHistorialAsesor { Pregunta = "champú" } });
            Contesta("SIGUE", "{\"sigue\":false}");
            Contesta("ENTENDER", "{\"busqueda\":\"crema\"}");
            Contesta("ELEGIR", "{\"opciones\":[]}");
            RespuestaPreguntarAsesorDTO r = await Servicio().PreguntarAsync(charla, "crema de manos", "u", false);
            Assert.IsFalse(r.EsContinuacion);
            A.CallTo(() => ia.ChatJsonAsync(A<string>._, "instrucciones de prueba ENTENDER", "crema de manos", A<int>._)).MustHaveHappenedOnceExactly();
            A.CallTo(() => ia.ChatJsonAsync(A<string>._, "instrucciones de prueba ENTENDER", "Persona: champú\nPersona: crema de manos", A<int>._)).MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public async Task Preguntar_CharlaAjena_NoEncontrada()
        {
            Guid charla = Guid.NewGuid();
            A.CallTo(() => repo.LeerCharlaAsync(charla)).Returns(new CharlaAsesor { Id = charla, Usuario = "otra" });
            await Assert.ThrowsExceptionAsync<AsesorNoEncontradoException>(() => Servicio().PreguntarAsync(charla, "crema", "u", false));
        }

        [TestMethod]
        public async Task Preguntar_Topes_AntesDeGastar()
        {
            A.CallTo(() => repo.PreguntasHoyAsync("u")).Returns(200);
            await Assert.ThrowsExceptionAsync<AsesorTopeException>(() => Servicio().PreguntarAsync(null, "crema", "u", false));
            A.CallTo(() => repo.PreguntasHoyAsync("u")).Returns(3);
            A.CallTo(() => repo.GastoHoyAsync()).Returns(5m);
            await Assert.ThrowsExceptionAsync<AsesorTopeException>(() => Servicio().PreguntarAsync(null, "crema", "u", false));
            A.CallTo(() => ia.ChatJsonAsync(A<string>._, A<string>._, A<string>._, A<int>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task Preguntar_JsonInvalido_ErrorDeIa()
        {
            Contesta("ENTENDER", "esto no es JSON");
            await Assert.ThrowsExceptionAsync<AsesorIaException>(() => Servicio().PreguntarAsync(null, "crema", "u", false));
            A.CallTo(() => repo.GuardarMensajeAsync(A<MensajeAsesorNuevo>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task Preguntar_SiFallaElDisponible_SaleIgual()
        {
            Contesta("ENTENDER", "{\"busqueda\":\"crema\"}");
            Contesta("ELEGIR", "{\"opciones\":[{\"ref\":\"1\",\"por_que\":\"x\"}]}");
            A.CallTo(() => disponibles.Leer(A<IReadOnlyList<string>>._, A<IReadOnlyList<string>>._)).Throws(new Exception("BD"));
            List<Exception> registrados = new List<Exception>();
            RespuestaPreguntarAsesorDTO r = await Servicio(registrados).PreguntarAsync(null, "crema", "u", false);
            Assert.IsNull(r.Opciones.Single().Disponible);
            Assert.AreEqual(1, registrados.Count);
        }

        [TestMethod]
        public async Task Preguntar_Medicacion_SeCortaPorProgramaSinLlamarAlModelo_TambienPorLaCharla()
        {
            // El texto MEDICACION de prueba es «farmaco-x|tratamiento-y»: lo menciona la charla, no el mensaje nuevo
            Guid charla = Guid.NewGuid();
            A.CallTo(() => repo.LeerCharlaAsync(charla)).Returns(new CharlaAsesor { Id = charla, Usuario = "u" });
            A.CallTo(() => repo.LeerHistorialAsync(charla)).Returns(new List<MensajeHistorialAsesor>
            {
                new MensajeHistorialAsesor { EsContinuacion = false, Pregunta = "Toma FARMACO-X y quiere una limpieza", PreguntaClave = "¿Con aparatos?" }
            });
            RespuestaPreguntarAsesorDTO r = await Servicio().PreguntarAsync(charla, "sí, con aparatos", "u", true);
            Assert.AreEqual(ReglaRespuestaAsesor.AVISO_MEDICACION, r.Aviso);
            Assert.AreEqual(ReglaRespuestaAsesor.CORTE_MEDICACION, r.Detalle.Corte);
            Assert.IsTrue(r.EsContinuacion);
            Assert.AreEqual(0, r.Opciones.Count);
            A.CallTo(() => ia.ChatJsonAsync(A<string>._, A<string>._, A<string>._, A<int>._)).MustNotHaveHappened();
            A.CallTo(() => ia.EmbeddingsAsync(A<string>._, A<IList<string>>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task Preguntar_ReferenciaConElNombre_SeArreglaYSeLimpiaLaPromesa()
        {
            Contesta("ENTENDER", "{\"busqueda\":\"crema\"}");
            Contesta("ELEGIR", "{\"opciones\":[{\"ref\":\"Sérum Dos\",\"por_que\":\"Le va bien, sin contraindicaciones.\"}]}");
            RespuestaPreguntarAsesorDTO r = await Servicio().PreguntarAsync(null, "sérum", "u", false);
            Assert.AreEqual("2", r.Opciones.Single().Producto);
            Assert.AreEqual("Le va bien.", r.Opciones.Single().PorQue);
        }

        [TestMethod]
        public async Task Preguntar_SinOpcionesNiAviso_DiceQueNoHaEncontrado()
        {
            Contesta("ENTENDER", "{\"busqueda\":\"crema\"}");
            Contesta("ELEGIR", "{\"opciones\":[{\"ref\":\"nada que ver\",\"por_que\":\"x\"}]}");
            RespuestaPreguntarAsesorDTO r = await Servicio().PreguntarAsync(null, "algo raro", "u", false);
            Assert.AreEqual(0, r.Opciones.Count);
            Assert.AreEqual(ReglaRespuestaAsesor.AVISO_NO_ENCONTRADO, r.Aviso);
        }

        [TestMethod]
        public async Task Preguntar_Duda_ConJuezQueCorrige_RespuestaDirecta()
        {
            Contesta("CLASE", "{\"tipo\":\"duda\",\"producto\":\"Sérum Dos\",\"se_puede\":true}");
            Contesta("ENTENDER", "{\"busqueda\":\"sérum\",\"fuera\":false}");
            int llamadas = 0;
            A.CallTo(() => ia.ChatJsonAsync(A<string>._, "instrucciones de prueba DUDA", A<string>._, A<int>._))
                .ReturnsLazily(() => new RespuestaChatIa
                {
                    Contenido = ++llamadas == 1
                        ? "{\"sabe\":\"si\",\"respuesta\":\"Sí, en cejas.\",\"refs\":[\"2\"],\"cita\":\"Para pestañas.\",\"se_apoya_en\":[0]}"
                        : "{\"sabe\":\"si\",\"respuesta\":\"En cejas no nos consta, y es apto para embarazadas.\",\"refs\":[\"2\"],\"cita\":\"otra\",\"se_apoya_en\":[]}",
                    TokensEntrada = 10,
                    TokensSalida = 5
                });
            Contesta("JUEZ", "{\"que_se_pregunta\":\"las cejas\",\"la_frase_lo_dice\":false}");

            RespuestaPreguntarAsesorDTO r = await Servicio().PreguntarAsync(null, "¿El Sérum Dos vale para las cejas?", "u", true);

            Assert.AreEqual(TiposPreguntaAsesor.DUDA, r.Tipo);
            Assert.AreEqual("parte", r.Sabe, "Si el juez corrige y no dice «no», es «parte»");
            Assert.AreEqual("En cejas no nos consta.", r.Respuesta);
            Assert.AreEqual("Sí, en cejas.", r.Detalle.Corregida);
            Assert.AreEqual("Para pestañas.", r.Detalle.Cita);
            CollectionAssert.AreEqual(new[] { "2" }, r.Nombrados.Select(n => n.Producto).ToArray());
            Assert.AreEqual(0, r.Opciones.Count);
            Assert.IsNull(r.Aviso);
            A.CallTo(() => ia.ChatJsonAsync(A<string>._, "instrucciones de prueba DUDA", A<string>.That.Contains("instrucciones de prueba DUDA_REPASO"), A<int>._))
                .MustHaveHappenedOnceExactly();
            A.CallTo(() => ia.ChatJsonAsync(A<string>._, "instrucciones de prueba ELEGIR", A<string>._, A<int>._)).MustNotHaveHappened();
            A.CallTo(() => ia.EmbeddingsAsync(A<string>._, A<IList<string>>.That.Matches(l => l.Count == 2 && l[1] == "Sérum Dos ¿El Sérum Dos vale para las cejas?")))
                .MustHaveHappenedOnceExactly();
            Assert.IsTrue(guardado.Respuesta.Contains("\"Tipo\":\"duda\""));
        }

        [TestMethod]
        public async Task Preguntar_DudaSinSePuede_NoHayJuez()
        {
            Contesta("CLASE", "{\"tipo\":\"duda\",\"producto\":null,\"se_puede\":false}");
            Contesta("ENTENDER", "{\"busqueda\":\"x\"}");
            Contesta("DUDA", "{\"sabe\":\"si\",\"respuesta\":\"Unos minutos.\",\"refs\":[]}");
            RespuestaPreguntarAsesorDTO r = await Servicio().PreguntarAsync(null, "¿Cuánto se deja la mascarilla?", "u", false);
            Assert.AreEqual("si", r.Sabe);
            Assert.AreEqual("Unos minutos.", r.Respuesta);
            A.CallTo(() => ia.ChatJsonAsync(A<string>._, "instrucciones de prueba JUEZ", A<string>._, A<int>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public void Historial_DesdeLaUltimaPreguntaNueva()
        {
            List<string> h = ServicioAsesorBuscador.Historial(new List<MensajeHistorialAsesor>
            {
                new MensajeHistorialAsesor { EsContinuacion = false, Pregunta = "a" },
                new MensajeHistorialAsesor { EsContinuacion = false, Pregunta = "b", PreguntaClave = "¿c?" },
                new MensajeHistorialAsesor { EsContinuacion = true, Pregunta = "d" }
            });
            CollectionAssert.AreEqual(new[] { "Persona: b", "Asesora: ¿c?", "Persona: d" }, h.ToArray());
        }
    }

    [TestClass]
    public class BuscadorAsesorControllerTests
    {
        private IParametrosAsesor parametros;
        private ServicioAsesorBuscador servicio;
        private IRepositorioAsesor repo;
        private IClienteIaAsesor ia;
        private IImportadorAsesor importador;
        private IProveedorCatalogoAsesor catalogo;

        [TestInitialize]
        public void Inicializar()
        {
            parametros = A.Fake<IParametrosAsesor>();
            repo = A.Fake<IRepositorioAsesor>();
            ia = A.Fake<IClienteIaAsesor>();
            catalogo = A.Fake<IProveedorCatalogoAsesor>();
            importador = A.Fake<IImportadorAsesor>();
            A.CallTo(() => parametros.PreguntasDia()).Returns(200);
            A.CallTo(() => parametros.GastoDiaUsd()).Returns(5m);
            A.CallTo(() => catalogo.ObtenerAsync()).Returns(DatosPruebaAsesor.Catalogo(DatosPruebaAsesor.Producto("1", "Crema")));
            A.CallTo(() => ia.ChatJsonAsync(A<string>._, A<string>._, A<string>._, A<int>._)).Returns(new RespuestaChatIa { Contenido = "{\"opciones\":[]}" });
            A.CallTo(() => ia.EmbeddingsAsync(A<string>._, A<IList<string>>._)).Returns(new RespuestaEmbeddingsIa { Vectores = new List<float[]> { new float[4], new float[4] } });
            A.CallTo(() => importador.LeerExistentesAsync()).Returns(new ExistentesImportacionAsesor());
            servicio = new ServicioAsesorBuscador(repo, catalogo, ia, parametros, null, _ => { });
        }

        private BuscadorAsesorController Controlador(IPrincipal usuario, ModoAsesor modo, string cuerpo = null)
        {
            A.CallTo(() => parametros.Modo()).Returns(modo);
            HttpRequestMessage peticion = new HttpRequestMessage();
            if (cuerpo != null)
            {
                peticion.Content = new StringContent(cuerpo, Encoding.UTF8, "application/json");
            }
            return new BuscadorAsesorController(() => servicio, parametros, () => importador, catalogo, null, null, _ => { })
            {
                Request = peticion,
                Configuration = new HttpConfiguration(),
                User = usuario
            };
        }

        private static async Task<HttpStatusCode> Codigo(Task<IHttpActionResult> r) => (await (await r).ExecuteAsync(CancellationToken.None)).StatusCode;

        private static PreguntarAsesorDTO Pregunta(string texto = "crema para manos") => new PreguntarAsesorDTO { Pregunta = texto };

        [TestMethod]
        public void Controlador_CerradoAClientesTienda()
        {
            Assert.IsTrue(typeof(BuscadorAsesorController).GetCustomAttributes(typeof(CerradoAClientesTiendaAttribute), true).Any());
            Assert.IsTrue(CerradoAClientesTiendaAttribute.SeCierra(DatosPruebaAsesor.ClienteTienda(), false));
        }

        [TestMethod]
        public async Task Preguntar_PermisosSegunElInterruptor()
        {
            IPrincipal empleado = DatosPruebaAsesor.Empleado("Almacén");
            IPrincipal gestion = DatosPruebaAsesor.Empleado("Informática");
            Assert.AreEqual(HttpStatusCode.Forbidden, await Codigo(Controlador(DatosPruebaAsesor.ClienteTienda(), ModoAsesor.Empleados).PostPreguntar(Pregunta())));
            Assert.AreEqual(HttpStatusCode.Forbidden, await Codigo(Controlador(empleado, ModoAsesor.Gestion).PostPreguntar(Pregunta())));
            Assert.AreEqual(HttpStatusCode.OK, await Codigo(Controlador(empleado, ModoAsesor.Empleados).PostPreguntar(Pregunta())));
            Assert.AreEqual(HttpStatusCode.OK, await Codigo(Controlador(gestion, ModoAsesor.Gestion).PostPreguntar(Pregunta())));
            Assert.AreEqual(HttpStatusCode.Forbidden, await Codigo(Controlador(gestion, ModoAsesor.Apagado).PostPreguntar(Pregunta())));
        }

        private static IPrincipal Usuario(string nombre, params string[] grupos)
        {
            List<Claim> claims = new List<Claim> { new Claim(ClaimTypes.Name, nombre) };
            claims.AddRange(grupos.Select(g => new Claim(ClaimTypes.Role, "NUEVAVISION\\" + g)));
            return new ClaimsPrincipal(new ClaimsIdentity(claims, "prueba"));
        }

        [TestMethod]
        public void ModoUsuarios_SeInterpreta()
        {
            Assert.AreEqual(ModoAsesor.Usuarios, ReglaPermisosAsesor.InterpretarModo("Usuarios"));
            Assert.AreEqual(ModoAsesor.Usuarios, ReglaPermisosAsesor.InterpretarModo(" usuarios "));
        }

        [TestMethod]
        public void ModoUsuarios_EnLaListaPuede_ConDominioMayusculasYEspacios()
        {
            const string lista = " Carlos ; NUEVAVISION\\Laura,  ";
            Assert.IsTrue(ReglaPermisosAsesor.Puede(ModoAsesor.Usuarios, Usuario("NUEVAVISION\\carlos"), false, lista).Puede);
            Assert.IsTrue(ReglaPermisosAsesor.Puede(ModoAsesor.Usuarios, Usuario("CARLOS"), false, lista).Puede);
            Assert.IsTrue(ReglaPermisosAsesor.Puede(ModoAsesor.Usuarios, Usuario("nuevavision\\LAURA"), false, lista).Puede);
            Assert.AreEqual(2, ReglaPermisosAsesor.InterpretarUsuarios(lista).Count);
        }

        [TestMethod]
        public void ModoUsuarios_FueraDeLaListaNoPuede_ConSuMotivo()
        {
            PuedeAsesorDTO r = ReglaPermisosAsesor.Puede(ModoAsesor.Usuarios, Usuario("NUEVAVISION\\pepe", "Almacén"), false, "carlos");
            Assert.IsFalse(r.Puede);
            Assert.AreEqual("El asesor se está abriendo poco a poco: todavía no está disponible para su usuario.", r.Motivo);
            // Un nombre que solo contiene al de la lista no vale
            Assert.IsFalse(ReglaPermisosAsesor.Puede(ModoAsesor.Usuarios, Usuario("NUEVAVISION\\carlosb"), false, "carlos").Puede);
        }

        [TestMethod]
        public void ModoUsuarios_ListaVaciaOSinFila_Nadie()
        {
            Assert.IsFalse(ReglaPermisosAsesor.Puede(ModoAsesor.Usuarios, Usuario("NUEVAVISION\\carlos", "Dirección"), false, null).Puede);
            Assert.IsFalse(ReglaPermisosAsesor.Puede(ModoAsesor.Usuarios, Usuario("NUEVAVISION\\carlos", "Informática"), false, " ; , ").Puede);
            Assert.IsFalse(ReglaPermisosAsesor.Puede(ModoAsesor.Usuarios, Usuario(""), false, "carlos").Puede);
            Assert.AreEqual(0, ReglaPermisosAsesor.InterpretarUsuarios(null).Count);
        }

        [TestMethod]
        public void ModoUsuarios_DireccionEInformaticaFueraDeLaLista_NoEntran()
        {
            Assert.IsFalse(ReglaPermisosAsesor.Puede(ModoAsesor.Usuarios, Usuario("NUEVAVISION\\manuel", "Dirección"), false, "carlos").Puede);
            Assert.IsFalse(ReglaPermisosAsesor.Puede(ModoAsesor.Usuarios, Usuario("NUEVAVISION\\otro", "Informática"), false, "carlos").Puede);
            Assert.IsTrue(ReglaPermisosAsesor.Puede(ModoAsesor.Usuarios, Usuario("NUEVAVISION\\carlos", "Informática"), false, "carlos").Puede);
        }

        [TestMethod]
        public void LosOtrosModos_NoMiranLaLista()
        {
            IPrincipal gestion = Usuario("NUEVAVISION\\manuel", "Dirección");
            IPrincipal empleado = Usuario("NUEVAVISION\\pepe", "Almacén");
            IPrincipal enLista = Usuario("NUEVAVISION\\carlos", "Almacén");
            Assert.IsTrue(ReglaPermisosAsesor.Puede(ModoAsesor.Gestion, gestion, false, "carlos").Puede);
            Assert.IsFalse(ReglaPermisosAsesor.Puede(ModoAsesor.Gestion, enLista, false, "carlos").Puede);
            Assert.IsTrue(ReglaPermisosAsesor.Puede(ModoAsesor.Empleados, empleado, false, "carlos").Puede);
            Assert.IsFalse(ReglaPermisosAsesor.Puede(ModoAsesor.Apagado, enLista, false, "carlos").Puede);
            // Los clientes de la tienda, como siempre: cerrados salvo su interruptor, aunque estuvieran en la lista
            Assert.IsFalse(ReglaPermisosAsesor.Puede(ModoAsesor.Usuarios, DatosPruebaAsesor.ClienteTienda(), false, "cliente@correo.es").Puede);
            Assert.IsTrue(ReglaPermisosAsesor.Puede(ModoAsesor.Usuarios, DatosPruebaAsesor.ClienteTienda(), true, null).Puede);
        }

        [TestMethod]
        public async Task ModoUsuarios_ElControladorPasaPorLaRegla()
        {
            A.CallTo(() => parametros.Usuarios()).Returns("prueba");
            IPrincipal enLista = DatosPruebaAsesor.Empleado("Almacén"); // NUEVAVISION\prueba
            IPrincipal fuera = Usuario("NUEVAVISION\\otro", "Dirección");
            Assert.AreEqual(HttpStatusCode.OK, await Codigo(Controlador(enLista, ModoAsesor.Usuarios).PostPreguntar(Pregunta())));
            Assert.AreEqual(HttpStatusCode.Forbidden, await Codigo(Controlador(fuera, ModoAsesor.Usuarios).PostPreguntar(Pregunta())));
            IHttpActionResult puede = Controlador(fuera, ModoAsesor.Usuarios).GetPuede();
            PuedeAsesorDTO dto = ((System.Web.Http.Results.OkNegotiatedContentResult<PuedeAsesorDTO>)puede).Content;
            Assert.IsFalse(dto.Puede);
            Assert.AreEqual(ReglaPermisosAsesor.MOTIVO_USUARIOS, dto.Motivo);
            Assert.AreEqual(true, dto.EsGestor);
            Assert.AreEqual(HttpStatusCode.Forbidden, await Codigo(Controlador(fuera, ModoAsesor.Usuarios).GetReto()));
        }

        [TestMethod]
        public void Interruptor_SinFilaEsGestion()
        {
            Assert.AreEqual(ModoAsesor.Gestion, ReglaPermisosAsesor.InterpretarModo(null));
            Assert.AreEqual(ModoAsesor.Empleados, ReglaPermisosAsesor.InterpretarModo("Empleados"));
            Assert.AreEqual(ModoAsesor.Apagado, ReglaPermisosAsesor.InterpretarModo("Apagado"));
            Assert.AreEqual(200, ReglaPermisosAsesor.InterpretarPreguntasDia(null));
            Assert.AreEqual(5m, ReglaPermisosAsesor.InterpretarGastoDia(null));
            Assert.AreEqual(2.5m, ReglaPermisosAsesor.InterpretarGastoDia("2,5"));
            Assert.AreEqual("gpt-4.1-mini", ReglaPermisosAsesor.InterpretarModelo(" "));
        }

        [TestMethod]
        public async Task Preguntar_VaciaOLarga_400()
        {
            IPrincipal gestion = DatosPruebaAsesor.Empleado("Dirección");
            Assert.AreEqual(HttpStatusCode.BadRequest, await Codigo(Controlador(gestion, ModoAsesor.Gestion).PostPreguntar(Pregunta(" "))));
            Assert.AreEqual(HttpStatusCode.BadRequest, await Codigo(Controlador(gestion, ModoAsesor.Gestion).PostPreguntar(Pregunta(new string('a', 1001)))));
        }

        [TestMethod]
        public async Task Preguntar_OpenAICaido_503_TopeA429_CharlaAjenaA404_SinTablas503()
        {
            IPrincipal gestion = DatosPruebaAsesor.Empleado("Dirección");
            A.CallTo(() => ia.ChatJsonAsync(A<string>._, A<string>._, A<string>._, A<int>._)).Throws(new AsesorIaException("OpenAI 500"));
            Assert.AreEqual(HttpStatusCode.ServiceUnavailable, await Codigo(Controlador(gestion, ModoAsesor.Gestion).PostPreguntar(Pregunta())));

            A.CallTo(() => repo.GastoHoyAsync()).Returns(10m);
            Assert.AreEqual((HttpStatusCode)429, await Codigo(Controlador(gestion, ModoAsesor.Gestion).PostPreguntar(Pregunta())));

            Guid charla = Guid.NewGuid();
            A.CallTo(() => repo.LeerCharlaAsync(charla)).Returns(new CharlaAsesor { Id = charla, Usuario = "otra" });
            Assert.AreEqual(HttpStatusCode.NotFound, await Codigo(Controlador(gestion, ModoAsesor.Gestion).PostPreguntar(new PreguntarAsesorDTO { Charla = charla, Pregunta = "x" })));

            A.CallTo(() => repo.PreguntasHoyAsync(A<string>._)).Throws(new AsesorSinTablasException());
            Assert.AreEqual(HttpStatusCode.ServiceUnavailable, await Codigo(Controlador(gestion, ModoAsesor.Gestion).PostPreguntar(Pregunta())));
        }

        [TestMethod]
        public async Task Gestion_SoloDireccionEInformatica()
        {
            IPrincipal empleado = DatosPruebaAsesor.Empleado("Almacén");
            Assert.AreEqual(HttpStatusCode.Forbidden, await Codigo(Controlador(empleado, ModoAsesor.Empleados, "{\"Textos\":{\"ELEGIR\":\"x\"}}").PostImportar()));
            Assert.AreEqual(HttpStatusCode.Forbidden, await Codigo(Controlador(empleado, ModoAsesor.Empleados).GetEstado()));
            Assert.AreEqual(HttpStatusCode.Forbidden, await Codigo(Controlador(empleado, ModoAsesor.Empleados).GetMensajes()));
            Assert.AreEqual(HttpStatusCode.Forbidden, await Codigo(Controlador(empleado, ModoAsesor.Empleados).PostRecalcularVectores(null)));
        }

        [TestMethod]
        public async Task Importar_EnsayoNoGuarda_YSinEnsayoGuardaEInvalida()
        {
            IPrincipal gestion = DatosPruebaAsesor.Empleado("Informática");
            Assert.AreEqual(HttpStatusCode.OK, await Codigo(Controlador(gestion, ModoAsesor.Gestion, "{\"Textos\":{\"ELEGIR\":\"x\"}}").PostImportar()));
            A.CallTo(() => importador.AplicarAsync(A<PlanImportacionAsesor>._, A<string>._)).MustNotHaveHappened();

            Assert.AreEqual(HttpStatusCode.OK, await Codigo(Controlador(gestion, ModoAsesor.Gestion, "{\"Ensayo\":false,\"Textos\":{\"ELEGIR\":\"x\"}}").PostImportar()));
            A.CallTo(() => importador.AplicarAsync(A<PlanImportacionAsesor>.That.Matches(p => p.TextosNuevos.Count == 1), A<string>._)).MustHaveHappenedOnceExactly();
            A.CallTo(() => catalogo.Invalidar()).MustHaveHappenedOnceExactly();

            Assert.AreEqual(HttpStatusCode.BadRequest, await Codigo(Controlador(gestion, ModoAsesor.Gestion, "esto no").PostImportar()));
            Assert.AreEqual(HttpStatusCode.BadRequest, await Codigo(Controlador(gestion, ModoAsesor.Gestion, "{\"Textos\":{\"OTRO\":\"x\"}}").PostImportar()));
        }

        [TestMethod]
        public async Task Valorar_SoloElDuenoOGestion()
        {
            IPrincipal empleado = DatosPruebaAsesor.Empleado("Almacén");
            A.CallTo(() => repo.LeerUsuarioMensajeAsync(5)).Returns("NUEVAVISION\\otra");
            ValoracionAsesorDTO v = new ValoracionAsesorDTO { Nota = "bien" };
            Assert.AreEqual(HttpStatusCode.NotFound, await Codigo(Controlador(empleado, ModoAsesor.Empleados).PostValoracion(5, v)));
            Assert.AreEqual(HttpStatusCode.BadRequest, await Codigo(Controlador(empleado, ModoAsesor.Empleados).PostValoracion(5, new ValoracionAsesorDTO { Nota = "Fatal" })));
            A.CallTo(() => repo.LeerUsuarioMensajeAsync(6)).Returns("NUEVAVISION\\prueba");
            Assert.AreEqual(HttpStatusCode.OK, await Codigo(Controlador(empleado, ModoAsesor.Empleados).PostValoracion(6, v)));
            A.CallTo(() => repo.GuardarValoracionAsync(6, "NUEVAVISION\\prueba", A<ValoracionAsesorDTO>.That.Matches(x => x.Nota == "Bien"))).MustHaveHappenedOnceExactly();
        }
    }
}
