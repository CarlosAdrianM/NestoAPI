using FakeItEasy;
using Microsoft.AspNet.SignalR;
using Microsoft.AspNet.SignalR.Hubs;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Controllers;
using NestoAPI.Infraestructure.Buscador.Asesor;
using NestoAPI.Infraestructure.PreparacionAlmacen;
using NestoAPI.Infraestructure.Productos;
using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.Data.SqlClient;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Principal;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Http;
using System.Web.Http.Results;

namespace NestoAPI.Tests.Infrastructure.Buscador.Asesor
{
    internal static class DatosJuegoAsesor
    {
        public static readonly List<string> OPCIONES = new List<string> { "1", "2", "3" };

        public static string Respuesta(params string[] opciones) => JsonConvert.SerializeObject(new
        {
            PreguntaClave = (string)null,
            Opciones = opciones.Select(o => new OpcionAsesorDTO { Producto = o, Nombre = "Producto " + o, PorQue = "porque sí" }).ToList(),
            Aviso = (string)null,
            Tipo = "recomendar"
        });

        public static MensajeJuegoAsesor Mensaje(int id, string usuario = "NUEVAVISION\\otra", string pregunta = "¿Qué crema recomendaría para la piel muy seca?",
            bool continuacion = false, string cliente = null, string detalle = "{\"Corte\":null}", params string[] opciones) => new MensajeJuegoAsesor
            {
                Id = id,
                Usuario = usuario,
                Pregunta = pregunta,
                EsContinuacion = continuacion,
                Cliente = cliente,
                Respuesta = Respuesta(opciones.Length == 0 ? OPCIONES.ToArray() : opciones),
                Detalle = detalle
            };

        public static JuicioOpcionAsesorDTO Juicio(string producto, string juicio, string motivo = null) =>
            new JuicioOpcionAsesorDTO { Producto = producto, Juicio = juicio, Motivo = motivo };

        public static SqlException SqlError(int numero)
        {
            // SqlException no tiene constructor público: se monta por reflexión como en las demás pruebas de «sin tablas»
            System.Reflection.ConstructorInfo ctorError = typeof(SqlError).GetConstructors(System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)
                .OrderByDescending(c => c.GetParameters().Length).First();
            object[] argumentos = ctorError.GetParameters().Select(p =>
                p.ParameterType == typeof(int) ? (object)numero
                : p.ParameterType == typeof(byte) ? (object)(byte)0
                : p.ParameterType == typeof(string) ? "x"
                : p.ParameterType == typeof(uint) ? (object)0u
                : p.ParameterType == typeof(Exception) ? null
                : p.ParameterType.IsValueType ? Activator.CreateInstance(p.ParameterType) : null).ToArray();
            SqlError error = (SqlError)ctorError.Invoke(argumentos);
            SqlErrorCollection coleccion = (SqlErrorCollection)typeof(SqlErrorCollection).GetConstructors(System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)[0].Invoke(null);
            typeof(SqlErrorCollection).GetMethod("Add", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).Invoke(coleccion, new object[] { error });
            System.Reflection.MethodInfo crear = typeof(SqlException).GetMethods(System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)
                .Where(m => m.Name == "CreateException")
                .OrderBy(m => m.GetParameters().Length)
                .First(m => m.GetParameters()[0].ParameterType == typeof(SqlErrorCollection));
            object[] args = crear.GetParameters().Select((p, i) => i == 0 ? coleccion : p.ParameterType == typeof(string) ? "7.0.0" : p.ParameterType.IsValueType ? Activator.CreateInstance(p.ParameterType) : null).ToArray();
            return (SqlException)crear.Invoke(null, args);
        }
    }

    [TestClass]
    public class ReglaPuntosAsesorTests
    {
        private static int Suma(IEnumerable<LineaLibroAsesor> lineas, string concepto = null) =>
            lineas.Where(l => concepto == null || l.Concepto == concepto).Sum(l => l.Puntos);

        [TestMethod]
        public void Juzgar_PuntuaIgual_DigaLoQueDiga()
        {
            ValoracionAsesorDTO a = new ValoracionAsesorDTO { Opciones = new List<JuicioOpcionAsesorDTO> { DatosJuegoAsesor.Juicio("1", "Recomendaria") } };
            ValoracionAsesorDTO b = new ValoracionAsesorDTO { Opciones = new List<JuicioOpcionAsesorDTO> { DatosJuegoAsesor.Juicio("1", "NoEncaja") } };
            Assert.AreEqual(ReglaPuntosAsesor.PUNTOS_JUZGAR, Suma(ReglaPuntosAsesor.Valoracion(5, "u", DatosJuegoAsesor.OPCIONES, a, false)));
            Assert.AreEqual(ReglaPuntosAsesor.PUNTOS_JUZGAR, Suma(ReglaPuntosAsesor.Valoracion(5, "u", DatosJuegoAsesor.OPCIONES, b, false)));
        }

        [TestMethod]
        public void Juzgar_SoloOpcionesDelMensaje_UnaPorProducto_JuicioValido()
        {
            ValoracionAsesorDTO v = new ValoracionAsesorDTO
            {
                Opciones = new List<JuicioOpcionAsesorDTO>
                {
                    DatosJuegoAsesor.Juicio("1", "recomendaria"), DatosJuegoAsesor.Juicio("1", "NoEncaja"), DatosJuegoAsesor.Juicio("99", "NoEncaja"),
                    DatosJuegoAsesor.Juicio("2", "Quizá"), DatosJuegoAsesor.Juicio(" 3 ", "No encaja")
                }
            };
            List<LineaLibroAsesor> l = ReglaPuntosAsesor.Valoracion(5, "u", DatosJuegoAsesor.OPCIONES, v, false);
            Assert.AreEqual(2, l.Count(x => x.Concepto == ConceptosPuntosAsesor.JUZGAR), "El 1 una vez, el 3; ni el 99 ni el juicio raro");
            CollectionAssert.AreEquivalent(new[] { "M5|Juzgar|1", "M5|Juzgar|3" }, l.Select(x => x.Clave).ToArray());
        }

        [TestMethod]
        public void Motivo_SoloDeNoEncaja_YConTextoDeVerdad()
        {
            ValoracionAsesorDTO v = new ValoracionAsesorDTO
            {
                Opciones = new List<JuicioOpcionAsesorDTO>
                {
                    DatosJuegoAsesor.Juicio("1", "NoEncaja", "Lleva perfume y es para piel sensible"),
                    DatosJuegoAsesor.Juicio("2", "NoEncaja", "aaaaaaaaaaaaaaaaaaaa"),
                    DatosJuegoAsesor.Juicio("3", "Recomendaria", "Es la que mejor va para esto")
                }
            };
            List<LineaLibroAsesor> l = ReglaPuntosAsesor.Valoracion(5, "u", DatosJuegoAsesor.OPCIONES, v, false);
            Assert.AreEqual(ReglaPuntosAsesor.PUNTOS_MOTIVO, Suma(l, ConceptosPuntosAsesor.MOTIVO));
        }

        [DataTestMethod]
        [DataRow("Lleva perfume, ojo", true)]
        [DataRow("corto", false)]
        [DataRow("...............", false)]
        [DataRow("aaaaaaaaaaaaaaaa", false)]
        [DataRow("1234567890 12345 ab", false)]
        [DataRow("   no va bien   ", false)]
        [DataRow("   no va bien aquí   ", true)]
        [DataRow("no va bien para pieles", true)]
        public void TieneTexto(string texto, bool vale) => Assert.AreEqual(vale, ReglaPuntosAsesor.TieneTexto(texto, 15));

        [TestMethod]
        public void Orden_SoloSiEsDistinto_YConAlMenosDos()
        {
            Assert.IsTrue(ReglaPuntosAsesor.OrdenDistinto(DatosJuegoAsesor.OPCIONES, new List<string> { "2", "1", "3" }));
            Assert.IsTrue(ReglaPuntosAsesor.OrdenDistinto(DatosJuegoAsesor.OPCIONES, new List<string> { "3", "1" }), "Dos de tres en otro orden");
            Assert.IsFalse(ReglaPuntosAsesor.OrdenDistinto(DatosJuegoAsesor.OPCIONES, new List<string> { "1", "2", "3" }));
            Assert.IsFalse(ReglaPuntosAsesor.OrdenDistinto(DatosJuegoAsesor.OPCIONES, new List<string> { "1", "3" }), "Dos en el mismo orden");
            Assert.IsFalse(ReglaPuntosAsesor.OrdenDistinto(DatosJuegoAsesor.OPCIONES, new List<string> { "3", "99" }), "Solo una del mensaje");
            Assert.IsFalse(ReglaPuntosAsesor.OrdenDistinto(DatosJuegoAsesor.OPCIONES, null));
            ValoracionAsesorDTO v = new ValoracionAsesorDTO { ProductosOrden = new List<string> { "3", "2", "1" } };
            Assert.AreEqual(ReglaPuntosAsesor.PUNTOS_ORDEN, Suma(ReglaPuntosAsesor.Valoracion(5, "u", DatosJuegoAsesor.OPCIONES, v, false)));
        }

        [TestMethod]
        public void EchaEnFalta_DosComoMucho_NoLasDelMensaje_YSusMotivos()
        {
            ValoracionAsesorDTO v = new ValoracionAsesorDTO
            {
                ProductosEchaEnFalta = new List<string> { "1", "40", "40", "41", "42" },
                MotivosEchaEnFalta = new Dictionary<string, string> { ["40"] = "Es la que mejor va a pieles atópicas", ["42"] = "Esta tampoco cuenta, es la tercera" }
            };
            List<LineaLibroAsesor> l = ReglaPuntosAsesor.Valoracion(5, "u", DatosJuegoAsesor.OPCIONES, v, false);
            CollectionAssert.AreEquivalent(new[] { "M5|EchaEnFalta|40", "M5|EchaEnFalta|41", "M5|MotivoFalta|40" }, l.Select(x => x.Clave).ToArray());
            Assert.AreEqual(2 * ReglaPuntosAsesor.PUNTOS_ECHA_EN_FALTA + ReglaPuntosAsesor.PUNTOS_MOTIVO_FALTA, Suma(l));
        }

        [TestMethod]
        public void FaltaPreguntar_Dano_YReto()
        {
            ValoracionAsesorDTO v = new ValoracionAsesorDTO
            {
                FaltaPreguntar = "Si tiene la piel sensible",
                Daño = true,
                Comentario = "Lleva ácidos y es para una embarazada",
                Opciones = new List<JuicioOpcionAsesorDTO> { DatosJuegoAsesor.Juicio("2", "NoEncaja") }
            };
            List<LineaLibroAsesor> l = ReglaPuntosAsesor.Valoracion(5, "NUEVAVISION\\Laura", DatosJuegoAsesor.OPCIONES, v, true);
            Assert.AreEqual(ReglaPuntosAsesor.PUNTOS_FALTA_PREGUNTAR, Suma(l, ConceptosPuntosAsesor.FALTA_PREGUNTAR));
            Assert.AreEqual(ReglaPuntosAsesor.PUNTOS_DANO, Suma(l, ConceptosPuntosAsesor.DANO));
            Assert.AreEqual(ReglaPuntosAsesor.PUNTOS_RETO, Suma(l, ConceptosPuntosAsesor.RETO));
            Assert.IsTrue(l.All(x => x.Usuario == "Laura" && x.Mensaje == 5));

            v.Daño = false;
            v.FaltaPreguntar = "corto";
            v.Opciones.Clear();
            List<LineaLibroAsesor> sin = ReglaPuntosAsesor.Valoracion(5, "u", DatosJuegoAsesor.OPCIONES, v, true);
            Assert.AreEqual(0, Suma(sin), "Sin juicio no hay extra del reto; daño sin marcar, nada");
        }

        [TestMethod]
        public void Confirmaciones_ACadaUno_UnaPorCoincidencia_NuncaConUnoMismo()
        {
            ValoracionAsesorDTO a = new ValoracionAsesorDTO
            {
                ProductosEchaEnFalta = new List<string> { "40" },
                Opciones = new List<JuicioOpcionAsesorDTO> { DatosJuegoAsesor.Juicio("2", "NoEncaja") }
            };
            ValoracionAsesorDTO b = new ValoracionAsesorDTO
            {
                ProductosEchaEnFalta = new List<string> { "40", "41" },
                Opciones = new List<JuicioOpcionAsesorDTO> { DatosJuegoAsesor.Juicio("2", "NoEncaja"), DatosJuegoAsesor.Juicio("3", "NoEncaja") }
            };
            ValoracionAsesorDTO c = new ValoracionAsesorDTO { ProductosEchaEnFalta = new List<string> { "40" } };
            Dictionary<string, List<LineaLibroAsesor>> r = ReglaPuntosAsesor.Confirmaciones(5, DatosJuegoAsesor.OPCIONES, new[]
            {
                new ValoracionLeidaAsesor { Usuario = "NUEVAVISION\\ana", Valoracion = a },
                new ValoracionLeidaAsesor { Usuario = "berta", Valoracion = b },
                new ValoracionLeidaAsesor { Usuario = "carla", Valoracion = c }
            });
            CollectionAssert.AreEquivalent(new[] { "M5|Confirmado|FALTA:40", "M5|Confirmado|NOENCAJA:2" }, r["ana"].Select(x => x.Clave).ToArray());
            CollectionAssert.AreEquivalent(new[] { "M5|Confirmado|FALTA:40", "M5|Confirmado|NOENCAJA:2" }, r["berta"].Select(x => x.Clave).ToArray(),
                "El 41 y el 3 solo los dice ella; el 40 lo confirman dos pero cuenta una vez");
            CollectionAssert.AreEquivalent(new[] { "M5|Confirmado|FALTA:40" }, r["carla"].Select(x => x.Clave).ToArray());

            Dictionary<string, List<LineaLibroAsesor>> solo = ReglaPuntosAsesor.Confirmaciones(5, DatosJuegoAsesor.OPCIONES, new[]
            {
                new ValoracionLeidaAsesor { Usuario = "NUEVAVISION\\ana", Valoracion = a },
                new ValoracionLeidaAsesor { Usuario = "ana", Valoracion = a }
            });
            Assert.AreEqual(0, solo["ana"].Count, "La misma persona con y sin dominio no se confirma a sí misma");
        }

        [TestMethod]
        public void Plan_RecalculaLoSuyo_YSoloLasCoincidenciasDeLosDemas()
        {
            ValoracionAsesorDTO mia = new ValoracionAsesorDTO
            {
                Opciones = new List<JuicioOpcionAsesorDTO> { DatosJuegoAsesor.Juicio("1", "Recomendaria") },
                ProductosEchaEnFalta = new List<string> { "40" }
            };
            List<ValoracionLeidaAsesor> otras = new List<ValoracionLeidaAsesor>
            {
                new ValoracionLeidaAsesor { Usuario = "NUEVAVISION\\berta", Valoracion = new ValoracionAsesorDTO { ProductosEchaEnFalta = new List<string> { "40" } } },
                new ValoracionLeidaAsesor { Usuario = "NUEVAVISION\\carla", Valoracion = new ValoracionAsesorDTO { ProductosEchaEnFalta = new List<string> { "50" } } },
                new ValoracionLeidaAsesor { Usuario = "NUEVAVISION\\Yo", Valoracion = new ValoracionAsesorDTO { ProductosEchaEnFalta = new List<string> { "50" } } }
            };
            PlanPuntosAsesor plan = ReglaPuntosAsesor.Plan(5, "NUEVAVISION\\yo", DatosJuegoAsesor.OPCIONES, mia, false, otras);

            CollectionAssert.AreEquivalent(new[] { "M5|Juzgar|1", "M5|EchaEnFalta|40", "M5|Confirmado|FALTA:40" }, plan.PorUsuario["yo"].Select(l => l.Clave).ToArray(),
                "Su valoración vieja (el 50) no cuenta: la sustituye la nueva");
            CollectionAssert.AreEqual(new[] { "M5|Confirmado|FALTA:40" }, plan.PorUsuario["berta"].Select(l => l.Clave).ToArray());
            Assert.AreEqual(0, plan.PorUsuario["carla"].Count, "Carla pierde su coincidencia con la valoración vieja: se le pone a 0");
            CollectionAssert.AreEqual(new[] { ConceptosPuntosAsesor.CONFIRMADO }, plan.Conceptos["carla"].ToArray());
            CollectionAssert.Contains(plan.Conceptos["yo"].ToList(), ConceptosPuntosAsesor.JUZGAR);
            Assert.IsFalse(plan.Conceptos["yo"].Contains(ConceptosPuntosAsesor.PREGUNTAR), "El punto de la pregunta no se toca al valorar");
            Assert.IsFalse(plan.Conceptos["yo"].Contains(ConceptosPuntosAsesor.CRITERIO));
        }

        [TestMethod]
        public void Repetir_LaMismaValoracion_DaLasMismasLineas()
        {
            ValoracionAsesorDTO v = new ValoracionAsesorDTO
            {
                Opciones = new List<JuicioOpcionAsesorDTO> { DatosJuegoAsesor.Juicio("1", "NoEncaja", "No es para pieles grasas, nada") },
                ProductosOrden = new List<string> { "2", "1" }
            };
            string a = JsonConvert.SerializeObject(ReglaPuntosAsesor.Plan(7, "u", DatosJuegoAsesor.OPCIONES, v, false, null).PorUsuario);
            string b = JsonConvert.SerializeObject(ReglaPuntosAsesor.Plan(7, "u", DatosJuegoAsesor.OPCIONES, v, false, null).PorUsuario);
            Assert.AreEqual(a, b);
        }

        [TestMethod]
        public void Desglose_PorConcepto_EnElOrdenDeLaTabla_SinCeros()
        {
            List<LineaPuntosAsesorDTO> d = ReglaPuntosAsesor.Desglose(new[]
            {
                new LineaLibroAsesor { Concepto = ConceptosPuntosAsesor.MOTIVO, Puntos = 3 },
                new LineaLibroAsesor { Concepto = ConceptosPuntosAsesor.JUZGAR, Puntos = 2 },
                new LineaLibroAsesor { Concepto = ConceptosPuntosAsesor.JUZGAR, Puntos = 2 },
                new LineaLibroAsesor { Concepto = ConceptosPuntosAsesor.ORDEN, Puntos = 0 },
                new LineaLibroAsesor { Concepto = ConceptosPuntosAsesor.PREGUNTAR, Puntos = 1 }
            });
            CollectionAssert.AreEqual(new[] { "Preguntar", "Juzgar", "Motivo" }, d.Select(x => x.Concepto).ToArray());
            Assert.AreEqual(4, d[1].Puntos);
            Assert.IsFalse(string.IsNullOrWhiteSpace(d[1].Texto));
        }

        [TestMethod]
        public void UsuarioLibro_SinDominio_YClaves()
        {
            Assert.AreEqual("Carlos", ReglaPuntosAsesor.UsuarioLibro(" NUEVAVISION\\Carlos "));
            Assert.AreEqual("carlos", ReglaPuntosAsesor.UsuarioLibro("carlos"));
            Assert.AreEqual("", ReglaPuntosAsesor.UsuarioLibro(null));
            Assert.IsTrue(ReglaPuntosAsesor.MismaPersona("NUEVAVISION\\Carlos", "carlos"));
            Assert.AreEqual("M12|Juzgar|AB1", ReglaPuntosAsesor.Clave(12, "Juzgar", " ab1 "));
            Assert.AreEqual("M12|Orden", ReglaPuntosAsesor.Clave(12, "Orden"));
            Assert.AreEqual(9, ReglaPuntosAsesor.PuntosPosiblesReto(3));
        }

        [TestMethod]
        public void Conceptos_TablaCompleta_ConLosValoresDelEncargo()
        {
            Dictionary<string, int> t = ReglaPuntosAsesor.CONCEPTOS.ToDictionary(c => c.Concepto, c => c.Puntos);
            Assert.AreEqual(1, t["Preguntar"]);
            Assert.AreEqual(2, t["Juzgar"]);
            Assert.AreEqual(3, t["Motivo"]);
            Assert.AreEqual(2, t["Orden"]);
            Assert.AreEqual(5, t["EchaEnFalta"]);
            Assert.AreEqual(3, t["MotivoFalta"]);
            Assert.AreEqual(4, t["FaltaPreguntar"]);
            Assert.AreEqual(5, t["Dano"]);
            Assert.AreEqual(3, t["Reto"]);
            Assert.AreEqual(5, t["Confirmado"]);
            Assert.AreEqual(50, t["Criterio"]);
            Assert.IsTrue(ReglaPuntosAsesor.CONCEPTOS.All(c => !string.IsNullOrWhiteSpace(c.Texto)));
        }

        [TestMethod]
        public void Juicios_Normalizar()
        {
            Assert.AreEqual(JuiciosAsesor.RECOMENDARIA, JuiciosAsesor.Normalizar(" recomendaría "));
            Assert.AreEqual(JuiciosAsesor.NO_ENCAJA, JuiciosAsesor.Normalizar("No encaja"));
            Assert.IsNull(JuiciosAsesor.Normalizar("Bien"));
            Assert.IsNull(JuiciosAsesor.Normalizar(null));
        }
    }

    [TestClass]
    public class ReglaNotaYValoracionAsesorTests
    {
        [TestMethod]
        public void Nota_Deducida()
        {
            List<string> o = DatosJuegoAsesor.OPCIONES;
            Assert.AreEqual("Bien", ReglaNotaAsesor.Deducir(new ValoracionAsesorDTO { Opciones = new List<JuicioOpcionAsesorDTO> { DatosJuegoAsesor.Juicio("1", "Recomendaria") } }, o));
            Assert.AreEqual("Bien", ReglaNotaAsesor.Deducir(new ValoracionAsesorDTO(), o));
            Assert.AreEqual("Regular", ReglaNotaAsesor.Deducir(new ValoracionAsesorDTO
            {
                Opciones = new List<JuicioOpcionAsesorDTO> { DatosJuegoAsesor.Juicio("1", "Recomendaria"), DatosJuegoAsesor.Juicio("2", "NoEncaja") }
            }, o));
            Assert.AreEqual("Regular", ReglaNotaAsesor.Deducir(new ValoracionAsesorDTO { ProductosEchaEnFalta = new List<string> { "40" } }, o));
            Assert.AreEqual("Regular", ReglaNotaAsesor.Deducir(new ValoracionAsesorDTO { FaltaPreguntar = "algo" }, o));
            Assert.AreEqual("Regular", ReglaNotaAsesor.Deducir(new ValoracionAsesorDTO { ProductosOrden = new List<string> { "2", "1" } }, o));
            Assert.AreEqual("Mal", ReglaNotaAsesor.Deducir(new ValoracionAsesorDTO { Opciones = new List<JuicioOpcionAsesorDTO> { DatosJuegoAsesor.Juicio("1", "NoEncaja") } }, o));
            Assert.AreEqual("Mal", ReglaNotaAsesor.Deducir(new ValoracionAsesorDTO { Daño = true }, o));
        }

        [TestMethod]
        public void Validar()
        {
            List<string> o = DatosJuegoAsesor.OPCIONES;
            Assert.IsNull(ReglaValoracionAsesor.Validar(new ValoracionAsesorDTO
            {
                Opciones = new List<JuicioOpcionAsesorDTO> { DatosJuegoAsesor.Juicio("1", "NoEncaja", "x") },
                ProductosEchaEnFalta = new List<string> { "40" },
                MotivosEchaEnFalta = new Dictionary<string, string> { ["40"] = "porque sí" }
            }, o));
            StringAssert.Contains(ReglaValoracionAsesor.Validar(new ValoracionAsesorDTO { Opciones = new List<JuicioOpcionAsesorDTO> { DatosJuegoAsesor.Juicio("99", "NoEncaja") } }, o), "99");
            StringAssert.Contains(ReglaValoracionAsesor.Validar(new ValoracionAsesorDTO { Opciones = new List<JuicioOpcionAsesorDTO> { DatosJuegoAsesor.Juicio("1", "Bien") } }, o), "Recomendaria");
            StringAssert.Contains(ReglaValoracionAsesor.Validar(new ValoracionAsesorDTO { Opciones = new List<JuicioOpcionAsesorDTO> { DatosJuegoAsesor.Juicio("1", "NoEncaja", new string('a', 501)) } }, o), "500");
            StringAssert.Contains(ReglaValoracionAsesor.Validar(new ValoracionAsesorDTO { MotivosEchaEnFalta = new Dictionary<string, string> { ["40"] = "x" } }, o), "40");
            StringAssert.Contains(ReglaValoracionAsesor.Validar(new ValoracionAsesorDTO { ProductosOrden = Enumerable.Range(0, 21).Select(i => i.ToString()).ToList() }, o), "20");
            Assert.IsNotNull(ReglaValoracionAsesor.Validar(null, o));
        }
    }

    [TestClass]
    public class ReglaRetoAsesorTests
    {
        [DataTestMethod]
        [DataRow("¿Qué crema recomendaría para una piel muy seca de 35 años?", null)]
        [DataRow("¿Qué le pongo a una clienta de 60 años con manchas?", null)]
        [DataRow("Un champú para cabello teñido de 500 ml", null)]
        [DataRow("corta", ReglaRetoAsesor.MOTIVO_CORTA)]
        [DataRow("Me escribe ana.lopez@gmail.com pidiendo una crema", ReglaRetoAsesor.MOTIVO_CORREO)]
        [DataRow("Me escribe ana (at) gmail.com pidiendo una crema", ReglaRetoAsesor.MOTIVO_CORREO)]
        [DataRow("Llamó la del 600 12 34 56 por una crema de manos", ReglaRetoAsesor.MOTIVO_TELEFONO)]
        [DataRow("Llamó la del +34 600-123-456 por una crema", ReglaRetoAsesor.MOTIVO_TELEFONO)]
        [DataRow("La de NIF 12345678Z quiere una crema de manos", ReglaRetoAsesor.MOTIVO_NIF)]
        [DataRow("La de NIE X1234567L quiere una crema de manos", ReglaRetoAsesor.MOTIVO_NIF)]
        [DataRow("El centro B12345674 quiere una crema de manos", ReglaRetoAsesor.MOTIVO_NIF)]
        [DataRow("Pedido 931728: ¿qué crema le pongo de regalo?", ReglaRetoAsesor.MOTIVO_CIFRAS)]
        [DataRow("El cliente 1234 quiere una crema para pieles grasas", ReglaRetoAsesor.MOTIVO_CLIENTE)]
        [DataRow("La clienta nº 15191 quiere una crema", ReglaRetoAsesor.MOTIVO_CIFRAS)]
        [DataRow("La CLIENTA Nº 42 quiere una crema para pieles grasas", ReglaRetoAsesor.MOTIVO_CLIENTE)]
        [DataRow("Cliente: 42, quiere una crema para pieles grasas", ReglaRetoAsesor.MOTIVO_CLIENTE)]
        public void EsApta(string texto, string motivo)
        {
            Assert.AreEqual(motivo, ReglaRetoAsesor.MotivoNoApta(texto));
            Assert.AreEqual(motivo == null, ReglaRetoAsesor.EsApta(texto));
        }

        [TestMethod]
        public void EsApta_Largos()
        {
            Assert.IsTrue(ReglaRetoAsesor.EsApta(new string('a', 300)));
            Assert.AreEqual(ReglaRetoAsesor.MOTIVO_LARGA, ReglaRetoAsesor.MotivoNoApta(new string('a', 301)));
            Assert.AreEqual(ReglaRetoAsesor.MOTIVO_CORTA, ReglaRetoAsesor.MotivoNoApta(null));
            Assert.AreEqual(ReglaRetoAsesor.MOTIVO_CORTA, ReglaRetoAsesor.MotivoNoApta("   abc          "));
        }

        [TestMethod]
        public void MotivoPorRegla()
        {
            Assert.IsNull(ReglaRetoAsesor.MotivoPorRegla(DatosJuegoAsesor.Mensaje(1)));
            Assert.AreEqual(ReglaRetoAsesor.MOTIVO_CONTINUACION, ReglaRetoAsesor.MotivoPorRegla(DatosJuegoAsesor.Mensaje(1, continuacion: true)));
            Assert.AreEqual(ReglaRetoAsesor.MOTIVO_TIENDA, ReglaRetoAsesor.MotivoPorRegla(DatosJuegoAsesor.Mensaje(1, cliente: "12345")));
            Assert.AreEqual(ReglaRetoAsesor.MOTIVO_OPCIONES, ReglaRetoAsesor.MotivoPorRegla(DatosJuegoAsesor.Mensaje(1, opciones: "1")));
            Assert.AreEqual(ReglaRetoAsesor.MOTIVO_CORTE, ReglaRetoAsesor.MotivoPorRegla(DatosJuegoAsesor.Mensaje(1, detalle: "{\"Corte\":\"Embarazo\"}")));
            Assert.AreEqual(ReglaRetoAsesor.MOTIVO_TELEFONO, ReglaRetoAsesor.MotivoPorRegla(DatosJuegoAsesor.Mensaje(1, pregunta: "Llamó la del 600 12 34 56 por una crema")));
            MensajeJuegoAsesor duda = DatosJuegoAsesor.Mensaje(1);
            duda.Respuesta = "{\"Tipo\":\"duda\",\"Respuesta\":\"Sí\",\"Opciones\":[]}";
            Assert.AreEqual(ReglaRetoAsesor.MOTIVO_TIPO, ReglaRetoAsesor.MotivoPorRegla(duda));
            MensajeJuegoAsesor viejo = DatosJuegoAsesor.Mensaje(1);
            viejo.Respuesta = "{\"Opciones\":[{\"Producto\":\"1\"},{\"Producto\":\"2\"}]}";
            Assert.IsNull(ReglaRetoAsesor.MotivoPorRegla(viejo), "Las respuestas de antes del corte 2 no llevan Tipo: son de recomendar");
        }

        [TestMethod]
        public void NoEsReto_SiEsSuyo_RetiradoOForzado()
        {
            Assert.AreEqual(ReglaRetoAsesor.MOTIVO_SUYO, ReglaRetoAsesor.MotivoNoEsReto(DatosJuegoAsesor.Mensaje(1, usuario: "NUEVAVISION\\Laura"), "laura"));
            Assert.IsNull(ReglaRetoAsesor.MotivoNoEsReto(DatosJuegoAsesor.Mensaje(1), "laura"));
            MensajeJuegoAsesor retirado = DatosJuegoAsesor.Mensaje(1);
            retirado.AptoForzado = false;
            Assert.AreEqual(ReglaRetoAsesor.MOTIVO_RETIRADO, ReglaRetoAsesor.MotivoNoEsReto(retirado, "laura"));
            MensajeJuegoAsesor forzado = DatosJuegoAsesor.Mensaje(1, pregunta: "corta", opciones: "1");
            forzado.AptoForzado = true;
            Assert.IsNull(ReglaRetoAsesor.MotivoNoEsReto(forzado, "laura"), "Forzado manda sobre la regla");
            MensajeJuegoAsesor forzadoTienda = DatosJuegoAsesor.Mensaje(1, cliente: "12345");
            forzadoTienda.AptoForzado = true;
            Assert.AreEqual(ReglaRetoAsesor.MOTIVO_TIENDA, ReglaRetoAsesor.MotivoNoEsReto(forzadoTienda, "laura"), "Nunca uno de un cliente de la tienda");
        }

        [TestMethod]
        public void Elegir_EstableDuranteElDia_PrimeroLosMenosValorados()
        {
            DateTime hoy = new DateTime(2026, 12, 18);
            List<MensajeJuegoAsesor> c = Enumerable.Range(1, 6).Select(i => DatosJuegoAsesor.Mensaje(i)).ToList();
            c[0].Valoraciones = 3;
            c[1].Valoraciones = 0;
            c[2].Valoraciones = 0;
            c[3].Valoraciones = 1;
            c[4].Valoraciones = 0;
            c[5].Valoraciones = 0;
            c[5].Usuario = "NUEVAVISION\\laura";

            MensajeJuegoAsesor primero = ReglaRetoAsesor.Elegir(c, "laura", hoy, false);
            Assert.AreEqual(0, primero.Valoraciones);
            Assert.AreNotEqual(6, primero.Id, "Nunca uno suyo");
            Assert.AreEqual(primero.Id, ReglaRetoAsesor.Elegir(c, "laura", hoy, false).Id, "Mismo día, mismo reto");

            // Lo ve (queda apuntado) y otro compañero valora otro: sigue siendo el mismo
            primero.VistoHoy = hoy.AddHours(9);
            c.First(m => m.Id != primero.Id && m.Valoraciones == 0 && m.Id != 6).Valoraciones = 5;
            Assert.AreEqual(primero.Id, ReglaRetoAsesor.Elegir(c, "laura", hoy, false).Id);

            // «Otro»: uno que no haya visto hoy
            MensajeJuegoAsesor otro = ReglaRetoAsesor.Elegir(c, "laura", hoy, true);
            Assert.AreNotEqual(primero.Id, otro.Id);
            Assert.IsFalse(otro.VistoHoy.HasValue);
            otro.VistoHoy = hoy.AddHours(10);
            Assert.AreEqual(otro.Id, ReglaRetoAsesor.Elegir(c, "laura", hoy, false).Id, "El último que vio hoy");

            // Sin más que no haya visto: nada
            foreach (MensajeJuegoAsesor m in c)
            {
                m.VistoHoy = m.VistoHoy ?? hoy.AddHours(8);
            }
            Assert.IsNull(ReglaRetoAsesor.Elegir(c, "laura", hoy, true));
            Assert.IsNull(ReglaRetoAsesor.Elegir(new List<MensajeJuegoAsesor>(), "laura", hoy, false));
        }

        [TestMethod]
        public void Elegir_DesempateDistintoSegunUsuarioYDia_PeroEstable()
        {
            DateTime hoy = new DateTime(2026, 12, 18);
            List<MensajeJuegoAsesor> c = Enumerable.Range(1, 40).Select(i => DatosJuegoAsesor.Mensaje(i)).ToList();
            HashSet<int> elegidos = new HashSet<int>();
            foreach (string u in new[] { "ana", "berta", "carla", "dora", "elena", "fani", "gema", "hilda" })
            {
                int a = ReglaRetoAsesor.Elegir(c, u, hoy, false).Id;
                Assert.AreEqual(a, ReglaRetoAsesor.Elegir(c, u, hoy, false).Id);
                elegidos.Add(a);
            }
            Assert.IsTrue(elegidos.Count > 1, "No todos los compañeros reciben el mismo reto");
            Assert.AreEqual(ReglaRetoAsesor.Hash("abc"), ReglaRetoAsesor.Hash("abc"));
            Assert.AreEqual(0x1A47E90Bu, ReglaRetoAsesor.Hash("abc"), "FNV-1a de 32 bits, igual en cualquier proceso");
        }

        [TestMethod]
        public void Barajar_EstablePorUsuarioYMensaje_YSinPerderNinguna()
        {
            List<string> o = new List<string> { "1", "2", "3", "4", "5" };
            List<string> a = ReglaRetoAsesor.Barajar(o, "laura", 7);
            CollectionAssert.AreEqual(a, ReglaRetoAsesor.Barajar(o, "NUEVAVISION\\Laura", 7), "La misma persona, el mismo orden");
            CollectionAssert.AreEquivalent(o, a);
            bool algunoDistinto = Enumerable.Range(1, 20).Any(m => !ReglaRetoAsesor.Barajar(o, "laura", m).SequenceEqual(o));
            Assert.IsTrue(algunoDistinto);
            Assert.AreEqual(0, ReglaRetoAsesor.Barajar<string>(null, "x", 1).Count);
        }
    }

    [TestClass]
    public class ReglaMarcadorAsesorTests
    {
        [TestMethod]
        public void Lunes()
        {
            Assert.AreEqual(new DateTime(2026, 12, 14), ReglaMarcadorAsesor.Lunes(new DateTime(2026, 12, 18, 13, 0, 0)));
            Assert.AreEqual(new DateTime(2026, 12, 14), ReglaMarcadorAsesor.Lunes(new DateTime(2026, 12, 14)));
            Assert.AreEqual(new DateTime(2026, 12, 14), ReglaMarcadorAsesor.Lunes(new DateTime(2026, 12, 20, 23, 59, 0)), "El domingo es de la misma semana");
        }

        [TestMethod]
        public void Montar_EmpatesFueraYYo()
        {
            List<FilaPuntosUsuarioAsesor> filas = new List<FilaPuntosUsuarioAsesor>
            {
                new FilaPuntosUsuarioAsesor { Usuario = "ana", Puntos = 50, PuntosSemana = 10, Hoy = 2, Aportadas = 4 },
                new FilaPuntosUsuarioAsesor { Usuario = "berta", Puntos = 50, PuntosSemana = 12 },
                new FilaPuntosUsuarioAsesor { Usuario = "carla", Puntos = 30, PuntosSemana = 12 },
                new FilaPuntosUsuarioAsesor { Usuario = "prueba", Puntos = 999, PuntosSemana = 999 },
                new FilaPuntosUsuarioAsesor { Usuario = "dora", Puntos = 0, PuntosSemana = 0 }
            };
            MarcadorAsesorDTO m = ReglaMarcadorAsesor.Montar(filas, "NUEVAVISION\\Ana", ReglaMarcadorAsesor.InterpretarFuera("NUEVAVISION\\prueba; otra"), new DateTime(2026, 12, 18));

            CollectionAssert.AreEqual(new[] { 1, 1, 3 }, m.Total.Select(f => f.Puesto).ToArray());
            CollectionAssert.AreEqual(new[] { "ana", "berta", "carla" }, m.Total.Select(f => f.Usuario).ToArray());
            CollectionAssert.AreEqual(new[] { 1, 1, 3 }, m.Semana.Select(f => f.Puesto).ToArray());
            CollectionAssert.AreEqual(new[] { "berta", "carla", "ana" }, m.Semana.Select(f => f.Usuario).ToArray());
            Assert.IsTrue(m.Total.Single(f => f.Usuario == "ana").EsYo);
            Assert.AreEqual(1, m.Yo.Puesto);
            Assert.AreEqual(3, m.Yo.PuestoSemana);
            Assert.AreEqual("Ana", m.Yo.Usuario);
            Assert.AreEqual(4, m.Yo.PreguntasAportadas);
            Assert.AreEqual(2, m.Yo.Hoy);
            Assert.AreEqual(new DateTime(2026, 12, 14), m.DesdeSemana);
            Assert.AreEqual(ReglaPuntosAsesor.CONCEPTOS.Count, m.Conceptos.Count);
            Assert.IsFalse(m.Total.Any(f => f.Usuario == "prueba" || f.Usuario == "dora"), "Ni cuentas de prueba ni quien no tiene puntos");
        }

        [TestMethod]
        public void Montar_SinPuntos_PuestoNull_YCuentaDePrueba_SinPuesto()
        {
            MarcadorAsesorDTO m = ReglaMarcadorAsesor.Montar(new List<FilaPuntosUsuarioAsesor>(), "nadie", null, new DateTime(2026, 12, 18));
            Assert.IsNull(m.Yo.Puesto);
            Assert.AreEqual(0, m.Yo.Puntos);
            MarcadorAsesorDTO p = ReglaMarcadorAsesor.Montar(new[] { new FilaPuntosUsuarioAsesor { Usuario = "prueba", Puntos = 5 } }, "prueba",
                ReglaMarcadorAsesor.InterpretarFuera("prueba"), new DateTime(2026, 12, 18));
            Assert.IsNull(p.Yo.Puesto);
            Assert.AreEqual(5, p.Yo.Puntos, "Ve sus puntos aunque no salga en la clasificación");
        }

        [TestMethod]
        public void Montar_LaMismaPersonaConYSinDominio_SumaUnaVez()
        {
            MarcadorAsesorDTO m = ReglaMarcadorAsesor.Montar(new[]
            {
                new FilaPuntosUsuarioAsesor { Usuario = "Carlos", Puntos = 5 },
                new FilaPuntosUsuarioAsesor { Usuario = "carlos", Puntos = 3 }
            }, "carlos", null, new DateTime(2026, 12, 18));
            Assert.AreEqual(1, m.Total.Count);
            Assert.AreEqual(8, m.Total[0].Puntos);
        }
    }

    [TestClass]
    public class RespuestaGuardadaYTarjetasAsesorTests
    {
        [TestMethod]
        public void Leer_YCorte()
        {
            RespuestaPreguntarAsesorDTO r = RespuestaGuardadaAsesor.Leer(DatosJuegoAsesor.Respuesta("1", "2"));
            CollectionAssert.AreEqual(new[] { "1", "2" }, r.Opciones.Select(o => o.Producto).ToArray());
            Assert.AreEqual(TiposPreguntaAsesor.RECOMENDAR, r.Tipo);
            Assert.AreEqual(0, RespuestaGuardadaAsesor.Leer("no es json").Opciones.Count);
            Assert.AreEqual(0, RespuestaGuardadaAsesor.Leer(null).Opciones.Count);
            Assert.AreEqual("Fuera", RespuestaGuardadaAsesor.Corte("{\"Corte\":\"Fuera\"}"));
            Assert.IsNull(RespuestaGuardadaAsesor.Corte("{\"Corte\":null}"));
            Assert.IsNull(RespuestaGuardadaAsesor.Corte("roto"));
        }

        [TestMethod]
        public async Task Tarjetas_PrecioFotoTamanoYDisponible_EnUnaLectura()
        {
            ProductoAsesor p = DatosPruebaAsesor.Producto("1", "Crema", pvp: 24.904);
            p.Tamano = 50;
            p.UnidadMedida = " ml ";
            ProductoAsesor sinPvp = DatosPruebaAsesor.Producto("2", "Otra", pvp: 0);
            CatalogoAsesor cat = DatosPruebaAsesor.Catalogo(p, sinPvp);
            ILectorDisponiblesProductos disponibles = A.Fake<ILectorDisponiblesProductos>();
            A.CallTo(() => disponibles.Leer(A<IReadOnlyList<string>>._, A<IReadOnlyList<string>>._))
                .Returns(new List<CantidadesStockAlmacen> { new CantidadesStockAlmacen { Producto = "1", Almacen = "ALG", Stock = 7 } });
            IFotosProductoAlmacen fotos = A.Fake<IFotosProductoAlmacen>();
            A.CallTo(() => fotos.Urls(A<IEnumerable<string>>._)).Returns(new Dictionary<string, string> { ["1"] = "https://foto/1.jpg", ["2"] = null });
            TarjetasAsesor t = new TarjetasAsesor(() => disponibles, fotos, null);
            OpcionAsesorDTO o1 = new OpcionAsesorDTO { Producto = "1" };
            SegunRespuestaAsesorDTO s1 = new SegunRespuestaAsesorDTO { Producto = "1" };
            NombradoAsesorDTO n2 = new NombradoAsesorDTO { Producto = "2" };
            OpcionAsesorDTO fuera = new OpcionAsesorDTO { Producto = "99" };

            await t.Completar(cat, new ITarjetaAsesor[] { o1, s1, n2, fuera }, true, true);

            Assert.AreEqual(24.90m, o1.Precio);
            Assert.AreEqual(50, o1.Tamano);
            Assert.AreEqual("ml", o1.UnidadMedida);
            Assert.AreEqual("https://foto/1.jpg", o1.UrlFoto);
            Assert.AreEqual(7, o1.Disponible);
            Assert.AreEqual(7, s1.Disponible);
            Assert.IsNull(n2.Precio, "PVP 0 = no se sabe");
            Assert.IsNull(n2.UrlFoto);
            Assert.IsNull(fuera.Precio, "Fuera del catálogo, sin precio");
            A.CallTo(() => disponibles.Leer(A<IReadOnlyList<string>>._, A<IReadOnlyList<string>>._)).MustHaveHappenedOnceExactly();
            A.CallTo(() => fotos.Urls(A<IEnumerable<string>>._)).MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public async Task Tarjetas_SinDatosDeTarjeta_NoPreguntaLaFoto_YSiFallaTodoSaleIgual()
        {
            IFotosProductoAlmacen fotos = A.Fake<IFotosProductoAlmacen>();
            ILectorDisponiblesProductos disponibles = A.Fake<ILectorDisponiblesProductos>();
            A.CallTo(() => disponibles.Leer(A<IReadOnlyList<string>>._, A<IReadOnlyList<string>>._)).Throws(new Exception("BD"));
            List<Exception> registrados = new List<Exception>();
            TarjetasAsesor t = new TarjetasAsesor(() => disponibles, fotos, registrados.Add);
            OpcionAsesorDTO o = new OpcionAsesorDTO { Producto = "1" };
            await t.Completar(DatosPruebaAsesor.Catalogo(DatosPruebaAsesor.Producto("1", "Crema")), new[] { o }, true, false);
            Assert.IsNull(o.Precio);
            Assert.IsNull(o.Disponible);
            Assert.AreEqual(1, registrados.Count);
            A.CallTo(() => fotos.Urls(A<IEnumerable<string>>._)).MustNotHaveHappened();

            A.CallTo(() => fotos.Urls(A<IEnumerable<string>>._)).Throws(new Exception("tienda"));
            await t.Completar(null, new[] { o }, false, true);
            Assert.IsNull(o.UrlFoto);
            Assert.AreEqual(2, registrados.Count);
        }

        [TestMethod]
        public void Precio_DosDecimales()
        {
            Assert.AreEqual(10.01m, TarjetasAsesor.Precio(10.005));
            Assert.IsNull(TarjetasAsesor.Precio(0));
            Assert.IsNull(TarjetasAsesor.Precio(-1));
            Assert.IsNull(TarjetasAsesor.Precio(double.NaN));
        }
    }

    [TestClass]
    public class PasosVivosAsesorTests
    {
        [TestMethod]
        public void Textos()
        {
            Assert.AreEqual("Buscando entre 2.453 productos…", PasosVivosAsesor.TextoBuscar(2453));
            Assert.AreEqual("Buscando entre 1 producto…", PasosVivosAsesor.TextoBuscar(1));
            Assert.AreEqual("abc", PasosVivosAsesor.IdValido(" abc "));
            Assert.IsNull(PasosVivosAsesor.IdValido(" "));
            Assert.IsNull(PasosVivosAsesor.IdValido(new string('a', 101)));
        }

        [TestMethod]
        public void Avisador_NuncaLanza_YVaAlGrupoDelUsuario()
        {
            List<Exception> registrados = new List<Exception>();
            new AvisadorPasosAsesor(() => throw new InvalidOperationException("sin hub"), registrados.Add)
                .Avisar("NUEVAVISION\\carlos", new PasoVivoAsesorDTO { IdPeticion = "x", Paso = "ENTENDER", Texto = "t" });
            Assert.AreEqual(1, registrados.Count);

            IHubContext hub = A.Fake<IHubContext>();
            IHubConnectionContext<dynamic> clientes = A.Fake<IHubConnectionContext<dynamic>>();
            A.CallTo(() => hub.Clients).Returns(clientes);
            new AvisadorPasosAsesor(() => hub, registrados.Add).Avisar("NUEVAVISION\\carlos", new PasoVivoAsesorDTO { IdPeticion = "x" });
            A.CallTo(() => clientes.Group("usuario:NUEVAVISION\\CARLOS", A<string[]>._)).MustHaveHappenedOnceExactly();
        }
    }

    [TestClass]
    public class RepositorioJuegoAsesorSqlTests
    {
        [TestMethod]
        public void SqlEscritura_UnaLineaPorPunto_YCerosSoloEnSusConceptos()
        {
            PlanPuntosAsesor plan = ReglaPuntosAsesor.Plan(5, "yo", DatosJuegoAsesor.OPCIONES,
                new ValoracionAsesorDTO { Opciones = new List<JuicioOpcionAsesorDTO> { DatosJuegoAsesor.Juicio("1", "NoEncaja") } }, false,
                new[] { new ValoracionLeidaAsesor { Usuario = "otra", Valoracion = new ValoracionAsesorDTO() } });
            string sql = RepositorioJuegoAsesorSql.SqlEscritura(plan, out Action<SqlCommand> parametros);
            SqlCommand c = new SqlCommand(sql);
            c.Parameters.Add("@mensaje", System.Data.SqlDbType.Int).Value = 5;
            parametros(c);

            StringAssert.Contains(sql, "UPDATE dbo.BuscadorAsesorValoraciones");
            Assert.AreEqual(1, sql.Split(new[] { "INSERT dbo.BuscadorAsesorPuntos" }, StringSplitOptions.None).Length - 1, "Una línea (juzgar el 1)");
            StringAssert.Contains(sql, "AND Clave NOT IN (@l0_k)");
            Assert.AreEqual(2, sql.Split(new[] { "SET Puntos = 0" }, StringSplitOptions.None).Length - 1, "Los ceros: los suyos y las coincidencias de la otra");
            Assert.IsFalse(sql.Contains("DELETE"), "Nunca se borra nada");
            Assert.AreEqual("M5|Juzgar|1", c.Parameters["@l0_k"].Value);
            Assert.AreEqual("otra", c.Parameters["@zu1"].Value);
            Assert.AreEqual(ConceptosPuntosAsesor.CONFIRMADO, c.Parameters["@zc1_0"].Value);
        }

        [TestMethod]
        public void SinTablasJuego_208Y207()
        {
            Assert.IsTrue(RepositorioJuegoAsesorSql.EsSinTablasJuego(DatosJuegoAsesor.SqlError(208)));
            Assert.IsTrue(RepositorioJuegoAsesorSql.EsSinTablasJuego(new Exception("x", DatosJuegoAsesor.SqlError(207))));
            Assert.IsFalse(RepositorioJuegoAsesorSql.EsSinTablasJuego(DatosJuegoAsesor.SqlError(1205)));
        }

        [TestMethod]
        public void Titulo_80Caracteres_EnUnaLinea()
        {
            Assert.AreEqual("crema para manos", RepositorioJuegoAsesorSql.Titulo("crema\r\npara   manos"));
            string t = RepositorioJuegoAsesorSql.Titulo(new string('a', 200));
            Assert.AreEqual(80, t.Length);
            Assert.IsTrue(t.EndsWith("…"));
            Assert.AreEqual("", RepositorioJuegoAsesorSql.Titulo(null));
        }

        [TestMethod]
        public void Consultas_SinBorrarNiTablasTemporalesRaras()
        {
            foreach (string sql in new[] { RepositorioJuegoAsesorSql.SQL_PREGUNTAR, RepositorioJuegoAsesorSql.SQL_CANDIDATOS_RETO, RepositorioJuegoAsesorSql.SQL_MARCADOR,
                RepositorioJuegoAsesorSql.SQL_CHARLAS, RepositorioJuegoAsesorSql.SQL_CHARLA_ENTERA, RepositorioJuegoAsesorSql.SQL_A_MANO, RepositorioJuegoAsesorSql.SQL_RETO_FORZADO })
            {
                Assert.IsFalse(sql.Contains("DELETE"));
                Assert.IsFalse(sql.Contains("JSON_VALUE"), "La BD está en compatibilidad 100: sin funciones JSON");
            }
        }
    }

    [TestClass]
    public class ServicioJuegoAsesorTests
    {
        private IRepositorioAsesor repo;
        private IRepositorioJuegoAsesor juego;
        private IParametrosAsesor parametros;
        private IProveedorCatalogoAsesor catalogo;
        private PlanPuntosAsesor planCalculado;
        private readonly DateTime ahora = new DateTime(2026, 12, 18, 10, 0, 0);

        [TestInitialize]
        public void Inicializar()
        {
            repo = A.Fake<IRepositorioAsesor>();
            juego = A.Fake<IRepositorioJuegoAsesor>();
            parametros = A.Fake<IParametrosAsesor>();
            catalogo = A.Fake<IProveedorCatalogoAsesor>();
            A.CallTo(() => catalogo.ObtenerAsync()).Returns(DatosPruebaAsesor.Catalogo(DatosPruebaAsesor.Producto("1", "Crema", pvp: 12)));
            A.CallTo(() => juego.ProductosValidosAsync(A<IReadOnlyCollection<string>>._))
                .ReturnsLazily((IReadOnlyCollection<string> r) => new HashSet<string>(r.Where(x => x != "666"), StringComparer.OrdinalIgnoreCase));
            A.CallTo(() => juego.GuardarValoracionConPuntosAsync(A<int>._, A<string>._, A<ValoracionAsesorDTO>._, A<Func<List<ValoracionLeidaAsesor>, PlanPuntosAsesor>>._))
                .ReturnsLazily((int m, string u, ValoracionAsesorDTO v, Func<List<ValoracionLeidaAsesor>, PlanPuntosAsesor> calcular) =>
                {
                    planCalculado = calcular(new List<ValoracionLeidaAsesor>());
                    return new ResultadoValoracionJuegoAsesor
                    {
                        Antes = 3,
                        Total = 40,
                        Lineas = planCalculado.PorUsuario[ReglaPuntosAsesor.UsuarioLibro(u)].Select(l => new LineaLibroAsesor { Concepto = l.Concepto, Puntos = l.Puntos }).ToList()
                    };
                });
        }

        private ServicioJuegoAsesor Servicio() =>
            new ServicioJuegoAsesor(repo, juego, catalogo, new TarjetasAsesor(null, null, null), parametros, () => ahora, _ => { });

        [TestMethod]
        public async Task Valorar_ElDueno_CalculaPuntosYDeduceLaNota()
        {
            A.CallTo(() => juego.LeerMensajeAsync(5)).Returns(DatosJuegoAsesor.Mensaje(5, usuario: "NUEVAVISION\\yo"));
            ValoracionAsesorDTO v = new ValoracionAsesorDTO
            {
                Opciones = new List<JuicioOpcionAsesorDTO> { DatosJuegoAsesor.Juicio("1", "NoEncaja", "Lleva perfume y es para piel sensible") },
                ProductosEchaEnFalta = new List<string> { " 40 " }
            };
            RespuestaValoracionAsesorDTO r = await Servicio().ValorarAsync(5, "NUEVAVISION\\yo", false, v);

            Assert.AreEqual("Mal", v.Nota, "Todas las juzgadas no encajan");
            Assert.AreEqual(5, r.Mensaje);
            Assert.AreEqual(3, r.Puntos.Antes);
            Assert.AreEqual(2 + 3 + 5 - 3, r.Puntos.Ganados);
            Assert.AreEqual(40, r.Puntos.Total);
            Assert.IsFalse(planCalculado.PorUsuario["yo"].Any(l => l.Concepto == ConceptosPuntosAsesor.RETO), "Su propia pregunta no es un reto");
            CollectionAssert.AreEqual(new[] { "40" }, v.ProductosEchaEnFalta, "Las referencias, limpias");
        }

        [TestMethod]
        public async Task Valorar_NuncaAnunciaNegativo()
        {
            A.CallTo(() => juego.LeerMensajeAsync(5)).Returns(DatosJuegoAsesor.Mensaje(5, usuario: "yo"));
            RespuestaValoracionAsesorDTO r = await Servicio().ValorarAsync(5, "yo", false, new ValoracionAsesorDTO { Nota = "Bien" });
            Assert.AreEqual(0, r.Puntos.Ganados);
            Assert.AreEqual(3, r.Puntos.Antes);
            Assert.AreEqual("Bien", r.Puntos.Desglose.Count == 0 ? "Bien" : "x");
        }

        [TestMethod]
        public async Task Valorar_UnReto_DeOtroCompanero_DaElExtra()
        {
            A.CallTo(() => juego.LeerMensajeAsync(5)).Returns(DatosJuegoAsesor.Mensaje(5));
            RespuestaValoracionAsesorDTO r = await Servicio().ValorarAsync(5, "NUEVAVISION\\laura", false, new ValoracionAsesorDTO
            {
                Opciones = new List<JuicioOpcionAsesorDTO> { DatosJuegoAsesor.Juicio("2", "Recomendaria") }
            });
            Assert.IsTrue(planCalculado.PorUsuario["laura"].Any(l => l.Concepto == ConceptosPuntosAsesor.RETO));
            Assert.AreEqual("Bien", r.Puntos.Desglose.Any() ? "Bien" : null);
        }

        [TestMethod]
        public async Task Valorar_DeOtroQueNoEsReto_404_SalvoGestion()
        {
            A.CallTo(() => juego.LeerMensajeAsync(5)).Returns(DatosJuegoAsesor.Mensaje(5, pregunta: "Llamó la del 600 12 34 56 por una crema"));
            await Assert.ThrowsExceptionAsync<AsesorNoEncontradoException>(() => Servicio().ValorarAsync(5, "laura", false, new ValoracionAsesorDTO()));
            RespuestaValoracionAsesorDTO g = await Servicio().ValorarAsync(5, "carlos", true, new ValoracionAsesorDTO());
            Assert.IsFalse(planCalculado.PorUsuario["carlos"].Any(l => l.Concepto == ConceptosPuntosAsesor.RETO), "Gestión valora, pero no es un reto");
            Assert.IsNotNull(g.Puntos);

            A.CallTo(() => juego.LeerMensajeAsync(6)).Returns((MensajeJuegoAsesor)null);
            await Assert.ThrowsExceptionAsync<AsesorNoEncontradoException>(() => Servicio().ValorarAsync(6, "carlos", true, new ValoracionAsesorDTO()));
        }

        [TestMethod]
        public async Task Valorar_RetoRetiradoPorGestion_404()
        {
            A.CallTo(() => juego.LeerMensajeAsync(5)).Returns(DatosJuegoAsesor.Mensaje(5));
            A.CallTo(() => juego.LeerRetoForzadoAsync(5)).Returns(false);
            await Assert.ThrowsExceptionAsync<AsesorNoEncontradoException>(() => Servicio().ValorarAsync(5, "laura", false, new ValoracionAsesorDTO()));
        }

        [TestMethod]
        public async Task Valorar_ReferenciaQueNoExiste_400_SinGuardar()
        {
            A.CallTo(() => juego.LeerMensajeAsync(5)).Returns(DatosJuegoAsesor.Mensaje(5, usuario: "yo"));
            AsesorPeticionInvalidaException ex = await Assert.ThrowsExceptionAsync<AsesorPeticionInvalidaException>(() =>
                Servicio().ValorarAsync(5, "yo", false, new ValoracionAsesorDTO { ProductosEchaEnFalta = new List<string> { "40", "666" } }));
            StringAssert.Contains(ex.Message, "666");
            await Assert.ThrowsExceptionAsync<AsesorPeticionInvalidaException>(() =>
                Servicio().ValorarAsync(5, "yo", false, new ValoracionAsesorDTO { Opciones = new List<JuicioOpcionAsesorDTO> { DatosJuegoAsesor.Juicio("99", "NoEncaja") } }));
            A.CallTo(() => juego.GuardarValoracionConPuntosAsync(A<int>._, A<string>._, A<ValoracionAsesorDTO>._, A<Func<List<ValoracionLeidaAsesor>, PlanPuntosAsesor>>._)).MustNotHaveHappened();
            A.CallTo(() => repo.GuardarValoracionAsync(A<int>._, A<string>._, A<ValoracionAsesorDTO>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task Valorar_SinTablasDelJuego_ComoSiempre_PuntosNull()
        {
            A.CallTo(() => juego.LeerMensajeAsync(5)).Returns(DatosJuegoAsesor.Mensaje(5, usuario: "yo"));
            A.CallTo(() => juego.GuardarValoracionConPuntosAsync(A<int>._, A<string>._, A<ValoracionAsesorDTO>._, A<Func<List<ValoracionLeidaAsesor>, PlanPuntosAsesor>>._))
                .Throws(new AsesorJuegoSinTablasException());
            RespuestaValoracionAsesorDTO r = await Servicio().ValorarAsync(5, "yo", false, new ValoracionAsesorDTO());
            Assert.IsNull(r.Puntos);
            A.CallTo(() => repo.GuardarValoracionAsync(5, "yo", A<ValoracionAsesorDTO>.That.Matches(v => v.Nota == "Bien"))).MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public async Task Valorar_SinTablasDelJuego_UnRetoNoSePuedeValorar()
        {
            A.CallTo(() => juego.LeerMensajeAsync(5)).Returns(DatosJuegoAsesor.Mensaje(5));
            A.CallTo(() => juego.LeerRetoForzadoAsync(5)).Throws(new AsesorJuegoSinTablasException());
            await Assert.ThrowsExceptionAsync<AsesorNoEncontradoException>(() => Servicio().ValorarAsync(5, "laura", false, new ValoracionAsesorDTO()));
        }

        [TestMethod]
        public async Task PuntuarPregunta_NuncaFalla()
        {
            RespuestaPreguntarAsesorDTO r = new RespuestaPreguntarAsesorDTO { Mensaje = 9, CuentaParaElJuego = true };
            A.CallTo(() => juego.PuntuarPreguntaAsync("yo", 9, true, ahora)).Returns(new PuntosPreguntaAsesorDTO { Ganados = 1, Total = 4 });
            PuntosPreguntaAsesorDTO p = await Servicio().PuntuarPreguntaAsync(r, "NUEVAVISION\\yo");
            Assert.AreEqual(1, p.Ganados);
            Assert.AreEqual(4, p.Total);

            A.CallTo(() => juego.PuntuarPreguntaAsync(A<string>._, A<int>._, A<bool>._, A<DateTime>._)).Throws(new AsesorJuegoSinTablasException());
            Assert.IsNull(await Servicio().PuntuarPreguntaAsync(r, "yo"));
            A.CallTo(() => juego.PuntuarPreguntaAsync(A<string>._, A<int>._, A<bool>._, A<DateTime>._)).Throws(new Exception("BD"));
            Assert.IsNull(await Servicio().PuntuarPreguntaAsync(r, "yo"));
            Assert.IsNull(await Servicio().PuntuarPreguntaAsync(new RespuestaPreguntarAsesorDTO { Mensaje = null }, "yo"), "Sin mensaje guardado, nada");
        }

        [TestMethod]
        public async Task Reto_ElDeHoy_SinQuienPregunto_BarajadoYApuntado()
        {
            MensajeJuegoAsesor m = DatosJuegoAsesor.Mensaje(5, opciones: new[] { "1", "2", "3" });
            m.Valoraciones = 2;
            A.CallTo(() => juego.LeerCandidatosRetoAsync("laura", ahora.Date)).Returns(new List<MensajeJuegoAsesor> { m });
            RetoAsesorDTO r = await Servicio().RetoAsync("laura", false);
            Assert.AreEqual(5, r.Mensaje);
            Assert.AreEqual(2, r.ValoradoPor);
            Assert.AreEqual(9, r.PuntosPosibles);
            CollectionAssert.AreEquivalent(new[] { "1", "2", "3" }, r.Opciones.Select(o => o.Producto).ToArray());
            Assert.AreEqual(12m, r.Opciones.Single(o => o.Producto == "1").Precio);
            A.CallTo(() => juego.MarcarRetoVistoAsync("laura", ahora.Date, 5)).MustHaveHappenedOnceExactly();
            string json = JsonConvert.SerializeObject(r);
            Assert.IsFalse(json.Contains("otra"), "Nunca dice quién preguntó");
            Assert.IsFalse(json.Contains("Detalle"));

            m.VistoHoy = ahora;
            await Servicio().RetoAsync("laura", false);
            A.CallTo(() => juego.MarcarRetoVistoAsync(A<string>._, A<DateTime>._, A<int>._)).MustHaveHappenedOnceExactly();
            Assert.IsNull(await Servicio().RetoAsync("laura", true), "Ya lo ha visto hoy y no hay más");
        }

        [TestMethod]
        public async Task Charla_SoloLaSuya_ConMiValoracion_YDetalleSoloGestion()
        {
            Guid id = Guid.NewGuid();
            CharlaLeidaAsesor c = new CharlaLeidaAsesor { Id = id, Usuario = "NUEVAVISION\\yo" };
            c.Mensajes.Add(new MensajeLeidoAsesor { Id = 3, Pregunta = "crema", Respuesta = DatosJuegoAsesor.Respuesta("1", "2"), Detalle = "{\"Corte\":null,\"Quitados\":2}", Pasos = "[{\"Paso\":\"ELEGIR\",\"Milisegundos\":5}]", Coste = 0.002m });
            c.Valoraciones[3] = new ValoracionAsesorDTO { Nota = "Bien" };
            A.CallTo(() => juego.LeerCharlaAsync(id, A<string>._)).Returns(c);

            CharlaAsesorDTO r = await Servicio().CharlaAsync(id, "NUEVAVISION\\yo", false);
            Assert.AreEqual(1, r.Mensajes.Count);
            Assert.AreEqual("Bien", r.Mensajes[0].MiValoracion.Nota);
            Assert.AreEqual(3, r.Mensajes[0].Respuesta.Mensaje);
            Assert.AreEqual(id, r.Mensajes[0].Respuesta.Charla);
            Assert.IsNull(r.Mensajes[0].Respuesta.Detalle);
            Assert.AreEqual(12m, r.Mensajes[0].Respuesta.Opciones[0].Precio);

            await Assert.ThrowsExceptionAsync<AsesorNoEncontradoException>(() => Servicio().CharlaAsync(id, "laura", false));
            CharlaAsesorDTO g = await Servicio().CharlaAsync(id, "carlos", true);
            Assert.AreEqual(2, g.Mensajes[0].Respuesta.Detalle.Quitados);
            Assert.AreEqual("ELEGIR", g.Mensajes[0].Respuesta.Detalle.Pasos.Single().Paso);
            Assert.AreEqual(0.002m, g.Mensajes[0].Respuesta.Detalle.Coste);
        }

        [TestMethod]
        public async Task Charlas_TamanoAcotado()
        {
            await Servicio().CharlasAsync("yo", 0, 5000);
            A.CallTo(() => juego.LeerCharlasAsync("yo", 1, ServicioJuegoAsesor.TAMANO_PAGINA_MAXIMO)).MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public async Task Marcador_ConLasCuentasDePrueba()
        {
            A.CallTo(() => parametros.FueraDelMarcador()).Returns("prueba");
            A.CallTo(() => juego.LeerPuntosUsuariosAsync(new DateTime(2026, 12, 14), ahora.Date)).Returns(new List<FilaPuntosUsuarioAsesor>
            {
                new FilaPuntosUsuarioAsesor { Usuario = "prueba", Puntos = 99 },
                new FilaPuntosUsuarioAsesor { Usuario = "yo", Puntos = 5 }
            });
            MarcadorAsesorDTO m = await Servicio().MarcadorAsync("NUEVAVISION\\yo");
            Assert.AreEqual(1, m.Yo.Puesto);
            Assert.AreEqual(1, m.Total.Count);
        }

        [TestMethod]
        public async Task PuntosAMano_EnsayoNoGuarda_YValidaciones()
        {
            A.CallTo(() => juego.TotalAsync("laura")).Returns(10);
            ResultadoPuntosAsesorDTO e = await Servicio().PuntosAManoAsync(new PeticionPuntosAsesorDTO { Usuario = "NUEVAVISION\\laura", Concepto = "criterio", Motivo = "Acabó en el criterio de pieles atópicas" }, "carlos");
            Assert.IsTrue(e.Ensayo);
            Assert.AreEqual(50, e.Puntos);
            Assert.AreEqual(60, e.TotalDespues);
            A.CallTo(() => juego.GuardarPuntosAManoAsync(A<LineaLibroAsesor>._, A<string>._, A<string>._)).MustNotHaveHappened();

            A.CallTo(() => juego.LeerMensajeAsync(5)).Returns(DatosJuegoAsesor.Mensaje(5));
            A.CallTo(() => juego.GuardarPuntosAManoAsync(A<LineaLibroAsesor>._, A<string>._, A<string>._)).Returns(60);
            ResultadoPuntosAsesorDTO g = await Servicio().PuntosAManoAsync(new PeticionPuntosAsesorDTO { Usuario = "laura", Concepto = "Criterio", Mensaje = 5, Motivo = "Criterio X", Ensayo = false }, "carlos");
            Assert.AreEqual(60, g.TotalDespues);
            A.CallTo(() => juego.GuardarPuntosAManoAsync(A<LineaLibroAsesor>.That.Matches(l => l.Clave == "M5|Criterio" && l.Usuario == "laura" && l.Puntos == 50), "Criterio X", "carlos"))
                .MustHaveHappenedOnceExactly();

            await Assert.ThrowsExceptionAsync<AsesorPeticionInvalidaException>(() => Servicio().PuntosAManoAsync(new PeticionPuntosAsesorDTO { Usuario = "laura", Concepto = "Ajuste", Motivo = "x" }, "carlos"));
            await Assert.ThrowsExceptionAsync<AsesorPeticionInvalidaException>(() => Servicio().PuntosAManoAsync(new PeticionPuntosAsesorDTO { Usuario = "laura", Concepto = "Regalo", Puntos = 5, Motivo = "x" }, "carlos"));
            await Assert.ThrowsExceptionAsync<AsesorPeticionInvalidaException>(() => Servicio().PuntosAManoAsync(new PeticionPuntosAsesorDTO { Usuario = "laura", Concepto = "Ajuste", Puntos = -5 }, "carlos"));
            await Assert.ThrowsExceptionAsync<AsesorPeticionInvalidaException>(() => Servicio().PuntosAManoAsync(new PeticionPuntosAsesorDTO { Usuario = " ", Concepto = "Ajuste", Puntos = 5, Motivo = "x" }, "carlos"));
            await Assert.ThrowsExceptionAsync<AsesorPeticionInvalidaException>(() => Servicio().PuntosAManoAsync(new PeticionPuntosAsesorDTO { Usuario = "laura", Concepto = "Criterio", Puntos = -5, Motivo = "x" }, "carlos"));
            ResultadoPuntosAsesorDTO ajuste = await Servicio().PuntosAManoAsync(new PeticionPuntosAsesorDTO { Usuario = "laura", Concepto = "Ajuste", Puntos = -5, Motivo = "Puntos de prueba" }, "carlos");
            Assert.AreEqual(5, ajuste.TotalDespues);
        }
    }

    [TestClass]
    public class BuscadorAsesorJuegoControllerTests
    {
        private IParametrosAsesor parametros;
        private IRepositorioAsesor repo;
        private IRepositorioJuegoAsesor juego;
        private IClienteIaAsesor ia;
        private IProveedorCatalogoAsesor catalogo;
        private IAvisadorPasosAsesor pasos;
        private ServicioAsesorBuscador servicio;

        [TestInitialize]
        public void Inicializar()
        {
            parametros = A.Fake<IParametrosAsesor>();
            repo = A.Fake<IRepositorioAsesor>();
            juego = A.Fake<IRepositorioJuegoAsesor>();
            ia = A.Fake<IClienteIaAsesor>();
            catalogo = A.Fake<IProveedorCatalogoAsesor>();
            pasos = A.Fake<IAvisadorPasosAsesor>();
            A.CallTo(() => parametros.PreguntasDia()).Returns(200);
            A.CallTo(() => parametros.GastoDiaUsd()).Returns(5m);
            A.CallTo(() => catalogo.ObtenerAsync()).Returns(DatosPruebaAsesor.Catalogo(DatosPruebaAsesor.Producto("1", "Crema", pvp: 9.5)));
            A.CallTo(() => repo.GuardarMensajeAsync(A<MensajeAsesorNuevo>._)).Returns(77);
            A.CallTo(() => ia.ChatJsonAsync(A<string>._, A<string>._, A<string>._, A<int>._))
                .Returns(new RespuestaChatIa { Contenido = "{\"busqueda\":\"crema\",\"opciones\":[{\"ref\":\"1\",\"por_que\":\"x\"}]}" });
            A.CallTo(() => ia.EmbeddingsAsync(A<string>._, A<IList<string>>._)).Returns(new RespuestaEmbeddingsIa { Vectores = new List<float[]> { new float[4], new float[4] } });
            A.CallTo(() => juego.PuntuarPreguntaAsync(A<string>._, A<int>._, A<bool>._, A<DateTime>._)).Returns(new PuntosPreguntaAsesorDTO { Ganados = 1, Total = 3 });
            servicio = new ServicioAsesorBuscador(repo, catalogo, ia, parametros, null, _ => { });
        }

        private BuscadorAsesorController Controlador(IPrincipal usuario, ModoAsesor modo)
        {
            A.CallTo(() => parametros.Modo()).Returns(modo);
            return new BuscadorAsesorController(() => servicio, parametros, null, catalogo, null, null, _ => { },
                () => new ServicioJuegoAsesor(repo, juego, catalogo, new TarjetasAsesor(null, null, null), parametros, null, _ => { }), pasos)
            {
                Request = new HttpRequestMessage(),
                Configuration = new HttpConfiguration(),
                User = usuario
            };
        }

        private static async Task<HttpResponseMessage> Ejecutar(Task<IHttpActionResult> r) => await (await r).ExecuteAsync(CancellationToken.None);

        [TestMethod]
        public async Task Preguntar_DevuelvePuntosYTarjeta_YAvisaDeLosPasos()
        {
            IPrincipal gestion = DatosPruebaAsesor.Empleado("Informática");
            IHttpActionResult r = await Controlador(gestion, ModoAsesor.Gestion).PostPreguntar(new PreguntarAsesorDTO { Pregunta = "crema para manos", IdPeticion = "p-1" });
            RespuestaPreguntarAsesorDTO dto = ((OkNegotiatedContentResult<RespuestaPreguntarAsesorDTO>)r).Content;
            Assert.AreEqual(1, dto.Puntos.Ganados);
            Assert.AreEqual(9.5m, dto.Opciones.Single().Precio);
            A.CallTo(() => juego.PuntuarPreguntaAsync("prueba", 77, true, A<DateTime>._)).MustHaveHappenedOnceExactly();
            A.CallTo(() => pasos.Avisar("NUEVAVISION\\prueba", A<PasoVivoAsesorDTO>.That.Matches(p => p.IdPeticion == "p-1" && p.Paso == PasosVivosAsesor.ENTENDER)))
                .MustHaveHappenedOnceExactly();
            A.CallTo(() => pasos.Avisar(A<string>._, A<PasoVivoAsesorDTO>.That.Matches(p => p.Paso == PasosVivosAsesor.BUSCAR && p.Texto == "Buscando entre 1 producto…")))
                .MustHaveHappenedOnceExactly();
            A.CallTo(() => pasos.Avisar(A<string>._, A<PasoVivoAsesorDTO>.That.Matches(p => p.Paso == PasosVivosAsesor.ELEGIR))).MustHaveHappenedOnceExactly();
            Assert.IsFalse(JsonConvert.SerializeObject(dto).Contains("CuentaParaElJuego"));
        }

        [TestMethod]
        public async Task Preguntar_SinIdPeticion_NoAvisa_YSiAvisarFallaLaPreguntaSigue()
        {
            IPrincipal gestion = DatosPruebaAsesor.Empleado("Informática");
            Assert.AreEqual(HttpStatusCode.OK, (await Ejecutar(Controlador(gestion, ModoAsesor.Gestion).PostPreguntar(new PreguntarAsesorDTO { Pregunta = "crema para manos" }))).StatusCode);
            A.CallTo(() => pasos.Avisar(A<string>._, A<PasoVivoAsesorDTO>._)).MustNotHaveHappened();

            A.CallTo(() => pasos.Avisar(A<string>._, A<PasoVivoAsesorDTO>._)).Throws(new Exception("SignalR"));
            Assert.AreEqual(HttpStatusCode.OK, (await Ejecutar(Controlador(gestion, ModoAsesor.Gestion).PostPreguntar(new PreguntarAsesorDTO { Pregunta = "crema para manos", IdPeticion = "p" }))).StatusCode);
        }

        [TestMethod]
        public async Task Preguntar_ClienteDeLaTienda_SinNadaNuevo()
        {
            A.CallTo(() => parametros.Clientes()).Returns(new ParametrosClientesAsesor { Abierto = true });
            IHttpActionResult r = await Controlador(DatosPruebaAsesor.ClienteTienda(), ModoAsesor.Gestion).PostPreguntar(new PreguntarAsesorDTO { Pregunta = "crema para manos", IdPeticion = "p" });
            RespuestaPreguntarAsesorDTO dto = ((OkNegotiatedContentResult<RespuestaPreguntarAsesorDTO>)r).Content;
            Assert.IsNull(dto.Puntos);
            Assert.IsNull(dto.Opciones.Single().Precio);
            Assert.IsFalse(dto.CuentaParaElJuego);
            A.CallTo(() => pasos.Avisar(A<string>._, A<PasoVivoAsesorDTO>._)).MustNotHaveHappened();
            A.CallTo(() => juego.PuntuarPreguntaAsync(A<string>._, A<int>._, A<bool>._, A<DateTime>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task Valorar_SinNota_ConElJuego_DevuelvePuntos_ConNotaRara400()
        {
            IPrincipal empleado = DatosPruebaAsesor.Empleado("Almacén");
            A.CallTo(() => juego.LeerMensajeAsync(5)).Returns(DatosJuegoAsesor.Mensaje(5, usuario: "NUEVAVISION\\prueba"));
            A.CallTo(() => juego.GuardarValoracionConPuntosAsync(5, A<string>._, A<ValoracionAsesorDTO>._, A<Func<List<ValoracionLeidaAsesor>, PlanPuntosAsesor>>._))
                .Returns(new ResultadoValoracionJuegoAsesor { Total = 2, Lineas = new List<LineaLibroAsesor> { new LineaLibroAsesor { Concepto = "Juzgar", Puntos = 2 } } });
            IHttpActionResult r = await Controlador(empleado, ModoAsesor.Empleados).PostValoracion(5, new ValoracionAsesorDTO
            {
                Opciones = new List<JuicioOpcionAsesorDTO> { DatosJuegoAsesor.Juicio("1", "Recomendaria") }
            });
            RespuestaValoracionAsesorDTO dto = ((OkNegotiatedContentResult<RespuestaValoracionAsesorDTO>)r).Content;
            Assert.AreEqual(2, dto.Puntos.Ganados);

            Assert.AreEqual(HttpStatusCode.BadRequest, (await Ejecutar(Controlador(empleado, ModoAsesor.Empleados).PostValoracion(5, new ValoracionAsesorDTO { Nota = "Fatal" }))).StatusCode);
            Assert.AreEqual(HttpStatusCode.BadRequest, (await Ejecutar(Controlador(empleado, ModoAsesor.Empleados).PostValoracion(5, null))).StatusCode);
            Assert.AreEqual(HttpStatusCode.BadRequest, (await Ejecutar(Controlador(empleado, ModoAsesor.Empleados).PostValoracion(5, new ValoracionAsesorDTO
            {
                Opciones = new List<JuicioOpcionAsesorDTO> { DatosJuegoAsesor.Juicio("99", "Recomendaria") }
            }))).StatusCode);
        }

        [TestMethod]
        public async Task JuegoYCharlas_403SiNoPuede_503SinTablas_204SinReto()
        {
            IPrincipal empleado = DatosPruebaAsesor.Empleado("Almacén");
            Assert.AreEqual(HttpStatusCode.Forbidden, (await Ejecutar(Controlador(empleado, ModoAsesor.Gestion).GetReto())).StatusCode);
            Assert.AreEqual(HttpStatusCode.Forbidden, (await Ejecutar(Controlador(empleado, ModoAsesor.Gestion).GetMarcador())).StatusCode);
            Assert.AreEqual(HttpStatusCode.Forbidden, (await Ejecutar(Controlador(empleado, ModoAsesor.Gestion).GetCharlas())).StatusCode);
            Assert.AreEqual(HttpStatusCode.Forbidden, (await Ejecutar(Controlador(empleado, ModoAsesor.Gestion).GetCharla(Guid.NewGuid()))).StatusCode);
            Assert.AreEqual(HttpStatusCode.Forbidden, (await Ejecutar(Controlador(empleado, ModoAsesor.Empleados).PostPuntos(new PeticionPuntosAsesorDTO()))).StatusCode);
            Assert.AreEqual(HttpStatusCode.Forbidden, (await Ejecutar(Controlador(empleado, ModoAsesor.Empleados).PostReto(5, new PeticionRetoAptoAsesorDTO { Apto = true }))).StatusCode);

            A.CallTo(() => juego.LeerCandidatosRetoAsync(A<string>._, A<DateTime>._)).Returns(new List<MensajeJuegoAsesor>());
            Assert.AreEqual(HttpStatusCode.NoContent, (await Ejecutar(Controlador(empleado, ModoAsesor.Empleados).GetReto())).StatusCode);

            A.CallTo(() => juego.LeerCandidatosRetoAsync(A<string>._, A<DateTime>._)).Throws(new AsesorJuegoSinTablasException());
            A.CallTo(() => juego.LeerPuntosUsuariosAsync(A<DateTime>._, A<DateTime>._)).Throws(new AsesorJuegoSinTablasException());
            HttpResponseMessage sinTablas = await Ejecutar(Controlador(empleado, ModoAsesor.Empleados).GetReto());
            Assert.AreEqual(HttpStatusCode.ServiceUnavailable, sinTablas.StatusCode);
            StringAssert.Contains(await sinTablas.Content.ReadAsStringAsync(), AsesorJuegoSinTablasException.CODIGO);
            Assert.AreEqual(HttpStatusCode.ServiceUnavailable, (await Ejecutar(Controlador(empleado, ModoAsesor.Empleados).GetMarcador())).StatusCode);

            A.CallTo(() => juego.LeerCharlaAsync(A<Guid>._, A<string>._)).Returns((CharlaLeidaAsesor)null);
            Assert.AreEqual(HttpStatusCode.NotFound, (await Ejecutar(Controlador(empleado, ModoAsesor.Empleados).GetCharla(Guid.NewGuid()))).StatusCode);
        }

        [TestMethod]
        public async Task Gestion_RetoYPuntos()
        {
            IPrincipal gestion = DatosPruebaAsesor.Empleado("Dirección");
            A.CallTo(() => juego.LeerMensajeAsync(5)).Returns(DatosJuegoAsesor.Mensaje(5, pregunta: "Llamó la del 600 12 34 56 por una crema"));
            IHttpActionResult r = await Controlador(gestion, ModoAsesor.Gestion).PostReto(5, new PeticionRetoAptoAsesorDTO { Apto = true });
            ResultadoRetoAptoAsesorDTO dto = ((OkNegotiatedContentResult<ResultadoRetoAptoAsesorDTO>)r).Content;
            Assert.AreEqual(true, dto.Apto);
            Assert.IsFalse(dto.AptoPorRegla);
            Assert.AreEqual(ReglaRetoAsesor.MOTIVO_TELEFONO, dto.Motivo);
            A.CallTo(() => juego.GuardarRetoForzadoAsync(5, true, "NUEVAVISION\\prueba")).MustHaveHappenedOnceExactly();

            Assert.AreEqual(HttpStatusCode.BadRequest, (await Ejecutar(Controlador(gestion, ModoAsesor.Gestion).PostPuntos(new PeticionPuntosAsesorDTO { Usuario = "x", Concepto = "Regalo", Motivo = "m" }))).StatusCode);
            Assert.AreEqual(HttpStatusCode.OK, (await Ejecutar(Controlador(gestion, ModoAsesor.Gestion).PostPuntos(new PeticionPuntosAsesorDTO { Usuario = "x", Concepto = "Criterio", Motivo = "m" }))).StatusCode);
        }

        [TestMethod]
        public void LoNuevo_CerradoAClientesDeLaTienda()
        {
            foreach (string metodo in new[] { "GetReto", "PostReto", "GetMarcador", "PostPuntos", "GetCharlas", "GetCharla" })
            {
                Assert.IsFalse(typeof(BuscadorAsesorController).GetMethod(metodo).GetCustomAttributes(typeof(NestoAPI.Infraestructure.Seguridad.AbiertoAClientesTiendaAttribute), true).Any(), metodo);
            }
        }
    }
}
