using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Controllers;
using NestoAPI.Infraestructure.Buscador.Asesor;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Principal;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Http;

namespace NestoAPI.Tests.Infrastructure.Buscador.Asesor
{
    internal static class DatosDudas
    {
        public static readonly DateTime AHORA = new DateTime(2026, 12, 29, 10, 0, 0);

        public static ParametrosDudasAsesor Parametros(string formadoras = "Pilar,Eva,Marta", string decide = "Pilar", string directora = "Yolanda", string prueba = null) =>
            ParametrosDudasAsesor.Interpretar(k =>
                k == ParametrosDudasAsesor.CLAVE_FORMADORAS ? formadoras
                : k == ParametrosDudasAsesor.CLAVE_DECIDE ? decide
                : k == ReglaParametrosVotacionAsesor.CLAVE_DIRECTORA_TECNICA ? directora
                : k == ReglaMarcadorAsesor.CLAVE_FUERA_DEL_MARCADOR ? prueba : null);

        public static CriterioLeidoAsesor Juego(string clave, string que, string quien) => new CriterioLeidoAsesor
        {
            Clave = clave,
            Origen = "Juego",
            Activo = true,
            Datos = new JObject { ["quien"] = quien, ["que"] = que, ["sentido"] = "recomendar", ["necesidades"] = new JArray("manchas"), ["zonas"] = new JArray("rostro") }.ToString()
        };

        public static CriterioLeidoAsesor Video(string clave = "V-1", string que = "crema de prueba dos") => new CriterioLeidoAsesor
        {
            Clave = clave,
            Origen = "Protocolo",
            Activo = true,
            Datos = new JObject { ["video"] = 1957, ["minuto"] = 3, ["que"] = que, ["sentido"] = "evitar", ["cita"] = "cita de prueba", ["necesidades"] = new JArray("manchas", "acné") }.ToString()
        };

        public static EstadoDudaTecnica Estado(CriterioLeidoAsesor a = null, CriterioLeidoAsesor b = null, bool sinB = false)
        {
            a = a ?? Juego("J1", "la crema de prueba uno sirve para todo", "ana");
            b = sinB ? null : b ?? Video();
            return new EstadoDudaTecnica
            {
                Duda = new DudaTecnicaLeida { Id = 7, ClaveA = a.Clave, ClaveB = b?.Clave, A = a, B = b, Pregunta = "¿Cuál vale?", UsuarioAlta = "Carlos", FechaAlta = AHORA }
            };
        }

        public static PlanDudaTecnica Contesta(EstadoDudaTecnica e, string usuario, string respuesta, string explicacion = null, ParametrosDudasAsesor p = null) =>
            ReglaDudaTecnica.Planificar(e, usuario, new PeticionRespuestaDudaTecnicaDTO { Respuesta = respuesta, Explicacion = explicacion }, p ?? Parametros(), AHORA);

        /// <summary>Lo que hace el repositorio, en memoria: deja el estado como quedaría tras escribir el plan.</summary>
        public static EstadoDudaTecnica Escribir(EstadoDudaTecnica e, PlanDudaTecnica plan)
        {
            CriterioLeidoAsesor Tras(CriterioLeidoAsesor c)
            {
                CambioCriterioDudaTecnica k = c == null ? null : plan.Criterios.SingleOrDefault(x => x.Clave == c.Clave);
                return k == null ? c : new CriterioLeidoAsesor { Clave = c.Clave, Origen = c.Origen, Datos = k.Datos ?? c.Datos, Activo = k.Activo };
            }
            DudaTecnicaLeida d = plan.Duda;
            d.A = Tras(d.A);
            d.B = Tras(d.B);
            d.Respuestas = d.Respuestas.Where(r => !ReglaPuntosAsesor.MismaPersona(r.Usuario, plan.Usuario))
                .Concat(new[] { new RespuestaDadaDudaTecnicaDTO { Usuario = plan.Usuario, Respuesta = plan.Respuesta, Explicacion = plan.Explicacion } }).ToList();
            CambioCriterioDudaTecnica nuevo = plan.Criterios.SingleOrDefault(x => x.Datos != null);
            List<LineaDudaTecnica> lineas = e.Lineas.Where(l => !plan.Lineas.Any(n => n.Clave == l.Clave && ReglaPuntosAsesor.MismaPersona(n.Usuario, l.Usuario)))
                .Concat(plan.Lineas).ToList();
            return new EstadoDudaTecnica
            {
                Duda = d,
                Nuevo = nuevo != null ? new CriterioLeidoAsesor { Clave = nuevo.Clave, Origen = "Persona", Datos = nuevo.Datos, Activo = true } : Tras(e.Nuevo),
                Lineas = lineas,
                UsuariosConocidos = e.UsuariosConocidos,
                DescartadosPorOtra = e.DescartadosPorOtra
            };
        }

        public static int Puntos(EstadoDudaTecnica e, string usuario) => e.Lineas.Where(l => ReglaPuntosAsesor.MismaPersona(l.Usuario, usuario)).Sum(l => l.Puntos);
    }

    [TestClass]
    public class ReglaDudaTecnicaTests
    {
        private static T Lanza<T>(Action a) where T : Exception => Assert.ThrowsException<T>(a);

        [TestMethod]
        public void Parametros_SinFormadoras_Apagado_TambienParaQuienDecide()
        {
            ParametrosDudasAsesor p = DatosDudas.Parametros(formadoras: " ");
            Assert.IsFalse(p.Encendido);
            Assert.IsFalse(p.EsFormadora("Pilar") || p.EsDecisora("Pilar") || p.EsFormadora("Yolanda"));
            Assert.AreEqual(0, p.Todas().Count);
            Assert.AreEqual(20, p.PuntosResolver);
            Assert.AreEqual(2, p.PuntosCorreccion);
        }

        [TestMethod]
        public void Parametros_LaDirectoraTambienEsFormadora_YDecide_SinDominioNiMayusculas()
        {
            ParametrosDudasAsesor p = DatosDudas.Parametros();
            Assert.IsTrue(p.EsFormadora(@"NUEVAVISION\eva") && !p.EsDecisora("eva"));
            Assert.IsTrue(p.EsFormadora("yolanda") && p.EsDecisora(@"NUEVAVISION\YOLANDA"));
            Assert.IsFalse(p.EsFormadora("ana"));
            CollectionAssert.AreEqual(new[] { "Eva", "Marta", "Pilar", "Yolanda" }, p.Todas());
        }

        [TestMethod]
        public void Respuesta_InvalidaOSinExplicacion_400()
        {
            Lanza<AsesorPeticionInvalidaException>(() => DatosDudas.Contesta(DatosDudas.Estado(), "Eva", "NoLoSe"));
            Lanza<AsesorPeticionInvalidaException>(() => DatosDudas.Contesta(DatosDudas.Estado(), "Eva", "NingunaDeLasDos", "  "));
            Lanza<AsesorPeticionInvalidaException>(() => DatosDudas.Contesta(DatosDudas.Estado(), "Eva", "NoEsContradiccion"));
            Lanza<AsesorPeticionInvalidaException>(() => DatosDudas.Contesta(DatosDudas.Estado(sinB: true), "Eva", "ValeB"));
            Lanza<AsesorPeticionInvalidaException>(() => DatosDudas.Contesta(DatosDudas.Estado(), "Eva", "ValeA", new string('x', 2001)));
            Lanza<AsesorNoEncontradoException>(() => DatosDudas.Contesta(new EstadoDudaTecnica(), "Eva", "ValeA"));
        }

        [TestMethod]
        public void PrimeraFormadora_Decide_DesactivaElQuePierde_YResta2ASuAutor()
        {
            PlanDudaTecnica plan = DatosDudas.Contesta(DatosDudas.Estado(), "Eva", "valeb", "El vídeo es el bueno.");

            Assert.AreEqual(EstadosDudaTecnica.DECIDIDA, plan.Duda.Estado);
            Assert.IsFalse(plan.Duda.EsFinal);
            Assert.IsTrue(plan.Duda.DesactivadoA && !plan.Duda.DesactivadoB);
            CambioCriterioDudaTecnica c = plan.Criterios.Single();
            Assert.AreEqual("J1", c.Clave);
            Assert.IsFalse(c.Activo);
            Assert.AreEqual("Criterio J1: activo", c.RastroAnterior);
            Assert.AreEqual("Criterio J1: desactivado. Duda 7: lo decide Eva", c.RastroNuevo);
            Assert.AreEqual(20, plan.PuntosGanados);
            LineaDudaTecnica resta = plan.Lineas.Single(l => l.Puntos < 0);
            Assert.AreEqual("ana", resta.Usuario);
            Assert.AreEqual(-2, resta.Puntos);
            Assert.AreEqual("Una formadora (Eva) ha revisado su criterio «la crema de prueba uno sirve para todo» y ha decidido que lo correcto es "
                + "«evitar crema de prueba dos»: «El vídeo es el bueno.». Se le restan 2 puntos.", resta.Motivo);
            AvisoDudaTecnica aviso = plan.Avisos.Single();
            Assert.AreEqual("ana", aviso.Usuario);
            Assert.AreEqual(resta.Motivo, aviso.Cuerpo);
        }

        [TestMethod]
        public void PierdeUnVideo_NoSeRestaANadie()
        {
            PlanDudaTecnica plan = DatosDudas.Contesta(DatosDudas.Estado(), "Eva", "ValeA");
            Assert.AreEqual("V-1", plan.Criterios.Single().Clave);
            Assert.AreEqual(1, plan.Lineas.Count);
            Assert.AreEqual(0, plan.Avisos.Count);
        }

        [TestMethod]
        public void Ninguna_DesactivaLosDos_NoRestaALaPropiaFormadoraNiACuentasDePrueba()
        {
            EstadoDudaTecnica e = DatosDudas.Estado(DatosDudas.Juego("J1", "uno", "eva, prueba, ana"));
            PlanDudaTecnica plan = DatosDudas.Contesta(e, "Eva", "NingunaDeLasDos", "Ni uno ni otro", DatosDudas.Parametros(prueba: "prueba"));
            Assert.AreEqual(2, plan.Criterios.Count(c => !c.Activo));
            CollectionAssert.AreEqual(new[] { "ana" }, plan.Lineas.Where(l => l.Puntos < 0).Select(l => l.Usuario).ToArray());
            StringAssert.Contains(plan.Lineas.Single(l => l.Puntos < 0).Motivo, "ha decidido que no es correcto: «Ni uno ni otro».");
        }

        [TestMethod]
        public void CriterioDePersona_SoloSiEsUnUsuarioConocido()
        {
            CriterioLeidoAsesor persona = DatosDudas.Juego("P-1", "uno", "Lucas");
            persona.Origen = "Persona";
            Assert.IsFalse(DatosDudas.Contesta(DatosDudas.Estado(persona), "Eva", "ValeB").Lineas.Any(l => l.Puntos < 0));
            EstadoDudaTecnica e = DatosDudas.Estado(persona);
            e.UsuariosConocidos.Add("lucas");
            Assert.AreEqual("Lucas", DatosDudas.Contesta(e, "Eva", "ValeB").Lineas.Single(l => l.Puntos < 0).Usuario);
        }

        [TestMethod]
        public void CriterioYaDesactivado_NoSeTocaNiSeRestaASuAutor()
        {
            EstadoDudaTecnica e = DatosDudas.Estado();
            e.Duda.A.Activo = false;
            PlanDudaTecnica plan = DatosDudas.Contesta(e, "Eva", "ValeB");
            Assert.AreEqual(0, plan.Criterios.Count);
            Assert.IsFalse(plan.Duda.DesactivadoA);
            Assert.AreEqual(1, plan.Lineas.Count);
        }

        [TestMethod]
        public void NoEsContradiccion_NaceUnCriterioDePersona_ConLaExplicacionTalCual()
        {
            PlanDudaTecnica plan = DatosDudas.Contesta(DatosDudas.Estado(), "Eva", "NoEsContradiccion", "Una es de día y la otra de noche.");
            CambioCriterioDudaTecnica c = plan.Criterios.Single();
            Assert.AreEqual("D7", c.Clave);
            Assert.IsTrue(c.Activo);
            Assert.AreEqual("D7", plan.Duda.CriterioNuevo);
            JObject d = JObject.Parse(c.Datos);
            Assert.AreEqual("Una es de día y la otra de noche.", (string)d["que"]);
            Assert.AreEqual("Eva", (string)d["quien"]);
            CollectionAssert.AreEqual(new[] { "manchas", "acné" }, d["necesidades"].Select(x => (string)x).ToArray());
            Assert.IsNull(d["pregunta"], "«pregunta» la usa el asesor para otra cosa");
            Assert.AreEqual("¿Cuál vale?", (string)d["pregunta_duda"]);
            StringAssert.Contains((string)d["condiciones"], "no se contradicen");
            CollectionAssert.IsSubsetOf(new[] { "quien", "fecha", "necesidades", "perfil", "zonas", "sentido", "tipo", "que", "referencia", "marca", "activos", "formato",
                "uso", "porque", "condiciones", "seguridad", "cita", "confianza", "ficha", "referencia_estado" }, d.Properties().Select(p => p.Name).ToArray(), "La forma de uno de persona");
            Assert.IsTrue(ReglaTextoCriterioDuda.NacidoDeUnaDuda(c.Datos));
        }

        [TestMethod]
        public void SegundaFormadora_Igual_SoloSeRegistra()
        {
            EstadoDudaTecnica e = DatosDudas.Escribir(DatosDudas.Estado(), DatosDudas.Contesta(DatosDudas.Estado(), "Eva", "ValeB"));
            PlanDudaTecnica plan = DatosDudas.Contesta(e, "Marta", "ValeB");
            Assert.AreEqual(EstadosDudaTecnica.DECIDIDA, plan.Duda.Estado);
            Assert.AreEqual("Eva", plan.Duda.DecididaPor);
            Assert.AreEqual(0, plan.Criterios.Count + plan.Lineas.Count + plan.Avisos.Count + plan.PuntosGanados);
            Assert.IsTrue(plan.Aplicada);
        }

        [TestMethod]
        public void SegundaFormadora_Distinta_EnDesacuerdo_NoCambiaNada_YAvisaAQuienDecide()
        {
            EstadoDudaTecnica e = DatosDudas.Escribir(DatosDudas.Estado(), DatosDudas.Contesta(DatosDudas.Estado(), "Eva", "ValeB"));
            PlanDudaTecnica plan = DatosDudas.Contesta(e, "Marta", "ValeA");
            Assert.AreEqual(EstadosDudaTecnica.EN_DESACUERDO, plan.Duda.Estado);
            Assert.AreEqual("ValeB", plan.Duda.Decision);
            Assert.AreEqual(0, plan.Criterios.Count + plan.Lineas.Count);
            AvisoDudaTecnica a = plan.Avisos.Single();
            Assert.AreEqual("Pilar", a.Usuario);
            StringAssert.Contains(a.Cuerpo, "Eva ha contestado: «Es correcta la segunda».");
            StringAssert.Contains(a.Cuerpo, "Marta ha contestado: «Es correcta la primera».");
            StringAssert.Contains(a.Cuerpo, "Consúltelo con la directora técnica y dé la decisión final");
        }

        private static EstadoDudaTecnica EnDesacuerdo()
        {
            EstadoDudaTecnica e = DatosDudas.Escribir(DatosDudas.Estado(), DatosDudas.Contesta(DatosDudas.Estado(), "Eva", "ValeB"));
            return DatosDudas.Escribir(e, DatosDudas.Contesta(e, "Marta", "ValeA"));
        }

        [TestMethod]
        public void DecisionFinal_Distinta_DeshaceLoAnterior_CriteriosYPuntos()
        {
            EstadoDudaTecnica e = EnDesacuerdo();
            PlanDudaTecnica plan = DatosDudas.Contesta(e, "Pilar", "ValeA");
            EstadoDudaTecnica f = DatosDudas.Escribir(e, plan);

            Assert.AreEqual(EstadosDudaTecnica.DECIDIDA, f.Duda.Estado);
            Assert.IsTrue(f.Duda.EsFinal);
            Assert.IsTrue(f.Duda.A.Activo && !f.Duda.B.Activo);
            Assert.AreEqual(20, DatosDudas.Puntos(f, "Pilar"));
            Assert.AreEqual(0, DatosDudas.Puntos(f, "Eva"), "Los puntos de una decisión que ya no vale");
            Assert.AreEqual(0, DatosDudas.Puntos(f, "ana"), "Se le devuelven los 2");
            CollectionAssert.AreEquivalent(new[] { "Eva", "ana" }, plan.Avisos.Select(a => a.Usuario).ToArray());
        }

        [TestMethod]
        public void DecisionFinal_Igual_ConfirmaSinMoverNada_YLaPrimeraConservaSusPuntos()
        {
            EstadoDudaTecnica e = EnDesacuerdo();
            PlanDudaTecnica plan = DatosDudas.Contesta(e, "Pilar", "ValeB");
            EstadoDudaTecnica f = DatosDudas.Escribir(e, plan);
            Assert.AreEqual(0, plan.Criterios.Count);
            Assert.IsTrue(f.Duda.EsFinal);
            Assert.AreEqual("Pilar", f.Duda.DecididaPor);
            Assert.AreEqual(20, DatosDudas.Puntos(f, "Eva"));
            Assert.AreEqual(20, DatosDudas.Puntos(f, "Pilar"));
            Assert.AreEqual(-2, DatosDudas.Puntos(f, "ana"));
        }

        [TestMethod]
        public void DecisionFinal_DesdeNoEsContradiccion_DesactivaElCriterioNuevo()
        {
            EstadoDudaTecnica e = DatosDudas.Escribir(DatosDudas.Estado(), DatosDudas.Contesta(DatosDudas.Estado(), "Eva", "NoEsContradiccion", "Depende"));
            PlanDudaTecnica plan = DatosDudas.Contesta(e, "Yolanda", "ValeB");
            Assert.IsFalse(plan.Criterios.Single(c => c.Clave == "D7").Activo);
            Assert.IsFalse(plan.Criterios.Single(c => c.Clave == "J1").Activo);
        }

        [TestMethod]
        public void NoReactivaLoQueDescartaOtraDuda()
        {
            EstadoDudaTecnica e = EnDesacuerdo();
            e.DescartadosPorOtra.Add("J1");
            Assert.IsFalse(DatosDudas.Contesta(e, "Pilar", "ValeA").Criterios.Any(c => c.Clave == "J1"));
        }

        [TestMethod]
        public void SiLaPrimeraEsQuienDecide_UnaDistintaSoloSeRegistra_YSeLeAvisa()
        {
            EstadoDudaTecnica e = DatosDudas.Escribir(DatosDudas.Estado(), DatosDudas.Contesta(DatosDudas.Estado(), "Pilar", "ValeB"));
            Assert.IsTrue(e.Duda.EsFinal);
            PlanDudaTecnica plan = DatosDudas.Contesta(e, "Eva", "ValeA");
            Assert.AreEqual(EstadosDudaTecnica.DECIDIDA, plan.Duda.Estado);
            Assert.AreEqual("ValeB", plan.Duda.Decision);
            Assert.AreEqual(0, plan.Criterios.Count + plan.Lineas.Count);
            Assert.AreEqual("Pilar", plan.Avisos.Single().Usuario);
        }

        [TestMethod]
        public void ContestarDosVeces_409_SalvoQuienDecideEnDesacuerdo()
        {
            EstadoDudaTecnica e = DatosDudas.Escribir(DatosDudas.Estado(), DatosDudas.Contesta(DatosDudas.Estado(), "Eva", "ValeB"));
            Assert.AreEqual(ReglaDudaTecnica.CODIGO_YA_CONTESTADA, Lanza<AsesorConflictoException>(() => DatosDudas.Contesta(e, @"NUEVAVISION\EVA", "ValeA")).Codigo);
        }

        [TestMethod]
        public void LeToca_SegunElEstado()
        {
            ParametrosDudasAsesor p = DatosDudas.Parametros();
            Assert.IsTrue(ReglaDudaTecnica.LeToca(DatosDudas.Estado().Duda, "Eva", p));
            Assert.IsFalse(ReglaDudaTecnica.LeToca(DatosDudas.Estado().Duda, "ana", p));
            EstadoDudaTecnica e = EnDesacuerdo();
            Assert.IsTrue(ReglaDudaTecnica.LeToca(e.Duda, "Pilar", p));
            Assert.IsFalse(ReglaDudaTecnica.LeToca(e.Duda, "Eva", p));
            e.Duda.Estado = EstadosDudaTecnica.DECIDIDA;
            e.Duda.EsFinal = true;
            Assert.IsFalse(ReglaDudaTecnica.LeToca(e.Duda, "Yolanda", p));
        }

        [TestMethod]
        public void Motivo_ConTextosLargos_CabeEnteroEn500()
        {
            string largo = string.Join(" ", Enumerable.Repeat("palabra", 200));
            string motivo = DatosDudas.Contesta(DatosDudas.Estado(DatosDudas.Juego("J1", largo, "ana"), DatosDudas.Video(que: largo)), "Eva", "ValeB", largo)
                .Lineas.Single(l => l.Puntos < 0).Motivo;
            Assert.IsTrue(motivo.Length <= 500, motivo.Length.ToString());
            StringAssert.EndsWith(motivo, "Se le restan 2 puntos.");
        }

        [TestMethod]
        public void Leer_FuenteEnClaro()
        {
            CriterioDudaTecnicaDTO v = ReglaTextoCriterioDuda.Leer(DatosDudas.Video());
            Assert.AreEqual("Vídeo 1957, minuto 3", v.Fuente);
            Assert.AreEqual("evitar", v.Sentido);
            Assert.AreEqual("cita de prueba", v.Cita);
            Assert.AreEqual(0, v.Autores.Count);
            Assert.AreEqual("Curso o dosier d267", ReglaTextoCriterioDuda.Fuente(new CriterioLeidoAsesor { Clave = "A-1", Origen = "Curso", Datos = "{\"fuente\":\"d267\"}" }));
            Assert.AreEqual("Nuestro equipo: Lucas, 17/12/2026", ReglaTextoCriterioDuda.Fuente(
                new CriterioLeidoAsesor { Clave = "P-1", Origen = "Persona", Datos = "{\"quien\":\"Lucas\",\"fecha\":\"2026-12-17\"}" }));
        }

        [TestMethod]
        public void Importacion_NoTocaLosCriteriosDeUnaDuda()
        {
            string datos = ReglaTextoCriterioDuda.DatosNuevo(DatosDudas.Estado().Duda, "Eva", "Depende", DatosDudas.AHORA).ToString();
            PeticionImportacionAsesor p = new PeticionImportacionAsesor { DesactivarLasQueNoVengan = true, Criterios = new List<CriterioImportacionAsesor>() };
            PlanImportacionAsesor plan = ReglaImportacionAsesor.Comparar(p, new ExistentesImportacionAsesor
            {
                Criterios = new List<CriterioExistenteAsesor>
                {
                    new CriterioExistenteAsesor { Clave = "D7", Origen = "Persona", Datos = datos, Activo = true },
                    new CriterioExistenteAsesor { Clave = "P-1", Origen = "Persona", Datos = "{}", Activo = true }
                }
            });
            CollectionAssert.AreEqual(new[] { "P-1" }, plan.CriteriosDesactivar.ToArray());
        }

        [TestMethod]
        public void Marcador_ConTotalNegativo_TambienSale()
        {
            MarcadorAsesorDTO m = ReglaMarcadorAsesor.Montar(new[]
            {
                new FilaPuntosUsuarioAsesor { Usuario = "ana", Puntos = -2, PuntosSemana = -2 },
                new FilaPuntosUsuarioAsesor { Usuario = "berta", Puntos = 5, PuntosSemana = 0 }
            }, "ana", null, DatosDudas.AHORA);
            CollectionAssert.AreEqual(new[] { "berta", "ana" }, m.Total.Select(f => f.Usuario).ToArray());
            Assert.AreEqual(-2, m.Yo.Puntos);
            Assert.AreEqual(2, m.Yo.Puesto);
            CollectionAssert.AreEqual(new[] { "ana" }, m.Semana.Select(f => f.Usuario).ToArray());
        }

        [TestMethod]
        public void ConceptosDudas_SoloEncendido_YElDeResolverSoloAFormadoras()
        {
            Assert.AreEqual(0, ReglaPuntosAsesor.ConceptosDudas(DatosDudas.Parametros(formadoras: null), "Eva").Count());
            CollectionAssert.AreEqual(new[] { 20, -2 }, ReglaPuntosAsesor.ConceptosDudas(DatosDudas.Parametros(), "Eva").Select(c => c.Puntos).ToArray());
            CollectionAssert.AreEqual(new[] { -2 }, ReglaPuntosAsesor.ConceptosDudas(DatosDudas.Parametros(), "ana").Select(c => c.Puntos).ToArray());
        }

        [TestMethod]
        public void Sql_SinDeleteNiFuncionesJson()
        {
            foreach (System.Reflection.FieldInfo f in typeof(RepositorioDudasAsesorSql).GetFields(System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public)
                .Where(f => f.IsLiteral && f.FieldType == typeof(string) && f.Name.StartsWith("SQL_")))
            {
                string sql = ((string)f.GetRawConstantValue()).ToUpperInvariant();
                Assert.IsFalse(sql.Contains("DELETE ") || sql.Contains("JSON_") || sql.Contains("TRY_CONVERT") || sql.Contains("OPENJSON"), f.Name);
            }
        }
    }

    [TestClass]
    public class DudasTecnicasEndpointsTests
    {
        // DatosPruebaAsesor.Empleado entra como NUEVAVISION\prueba
        private static BuscadorAsesorController Controlador(IPrincipal usuario, IRepositorioDudasAsesor repo, string formadoras = "prueba", string decide = null,
            IRepositorioGestionAsesor gestion = null, IProgramadorDudasAsesor programador = null, Func<Task> tras = null)
        {
            IParametrosAsesor parametros = A.Fake<IParametrosAsesor>();
            A.CallTo(() => parametros.Modo()).Returns(ModoAsesor.Empleados);
            A.CallTo(() => parametros.Dudas()).Returns(DatosDudas.Parametros(formadoras, decide, null));
            return new BuscadorAsesorController(() => null, parametros, registrar: _ => { })
            {
                Request = new HttpRequestMessage(),
                Configuration = new HttpConfiguration(),
                User = usuario,
                Dudas = () => new ServicioDudasAsesor(repo, gestion ?? A.Fake<IRepositorioGestionAsesor>(), parametros, programador ?? A.Fake<IProgramadorDudasAsesor>(),
                    tras, () => DatosDudas.AHORA, _ => { })
            };
        }

        private static async Task<HttpResponseMessage> Ejecutar(Task<IHttpActionResult> r) => await (await r).ExecuteAsync(CancellationToken.None);

        private static IRepositorioDudasAsesor Repo(EstadoDudaTecnica e)
        {
            IRepositorioDudasAsesor repo = A.Fake<IRepositorioDudasAsesor>();
            A.CallTo(() => repo.ContestarAsync(A<int>._, A<string>._, A<Func<EstadoDudaTecnica, PlanDudaTecnica>>._))
                .ReturnsLazily((int id, string u, Func<EstadoDudaTecnica, PlanDudaTecnica> f) =>
                {
                    try
                    {
                        return Task.FromResult(new ResultadoEscrituraDudaTecnica { Plan = f(e), Total = 33 });
                    }
                    catch (Exception ex)
                    {
                        return Task.FromException<ResultadoEscrituraDudaTecnica>(ex);
                    }
                });
            A.CallTo(() => repo.LeerAsync(A<bool>._, A<string>._, A<int>._)).Returns(new List<DudaTecnicaLeida> { e.Duda });
            return repo;
        }

        private static IRepositorioGestionAsesor Gestion()
        {
            IRepositorioGestionAsesor g = A.Fake<IRepositorioGestionAsesor>();
            A.CallTo(() => g.LeerCriterioAsync(A<string>._)).Returns(Task.FromResult<CriterioLeidoAsesor>(null));
            A.CallTo(() => g.LeerCriterioAsync("J1")).Returns(DatosDudas.Juego("J1", "uno", "ana"));
            A.CallTo(() => g.LeerCriterioAsync("V-1")).Returns(DatosDudas.Video());
            CriterioLeidoAsesor apagado = DatosDudas.Video("V-2");
            apagado.Activo = false;
            A.CallTo(() => g.LeerCriterioAsync("V-2")).Returns(apagado);
            return g;
        }

        [TestMethod]
        public async Task CrearYListar_SoloDireccionEInformatica()
        {
            BuscadorAsesorController c = Controlador(DatosPruebaAsesor.Empleado("Almacén"), Repo(DatosDudas.Estado()));
            Assert.AreEqual(HttpStatusCode.Forbidden, (await Ejecutar(c.PostDuda(new PeticionCrearDudaTecnicaDTO()))).StatusCode, "Ser formadora no basta");
            Assert.AreEqual(HttpStatusCode.Forbidden, (await Ejecutar(c.GetDudas())).StatusCode);
        }

        [TestMethod]
        public async Task PendientesYContestar_SoloFormadoras_AunqueSeaDireccion()
        {
            foreach (string formadoras in new[] { null, "Eva" })
            {
                IRepositorioDudasAsesor repo = Repo(DatosDudas.Estado());
                BuscadorAsesorController c = Controlador(DatosPruebaAsesor.Empleado("Dirección"), repo, formadoras);
                Assert.AreEqual(HttpStatusCode.Forbidden, (await Ejecutar(c.GetDudasPendientes())).StatusCode);
                HttpResponseMessage r = await Ejecutar(c.PostDudaRespuesta(7, new PeticionRespuestaDudaTecnicaDTO { Respuesta = "ValeA" }));
                Assert.AreEqual(HttpStatusCode.Forbidden, r.StatusCode);
                StringAssert.Contains(await r.Content.ReadAsStringAsync(), "formadoras");
                HttpResponseMessage soy = await Ejecutar(c.GetSoyFormadora());
                Assert.AreEqual(HttpStatusCode.OK, soy.StatusCode);
                Assert.IsFalse((await soy.Content.ReadAsAsync<SoyFormadoraAsesorDTO>()).EsFormadora);
                A.CallTo(repo).MustNotHaveHappened();
            }
        }

        [TestMethod]
        public async Task SinElScript_503ConSuCodigo()
        {
            IRepositorioDudasAsesor repo = A.Fake<IRepositorioDudasAsesor>();
            A.CallTo(() => repo.LeerAsync(A<bool>._, A<string>._, A<int>._)).ThrowsAsync(new AsesorDudasSinTablasException());
            BuscadorAsesorController c = Controlador(DatosPruebaAsesor.Empleado("Dirección"), repo);
            foreach (HttpResponseMessage r in new[] { await Ejecutar(c.GetDudas()), await Ejecutar(c.GetDudasPendientes()), await Ejecutar(c.GetSoyFormadora()) })
            {
                Assert.AreEqual(HttpStatusCode.ServiceUnavailable, r.StatusCode);
                StringAssert.Contains(await r.Content.ReadAsStringAsync(), "BUSCADOR_ASESOR_DUDAS_SIN_TABLAS");
            }
        }

        [TestMethod]
        public async Task Crear_ValidaYAvisaACadaFormadora_AunqueElAvisoFalle()
        {
            IRepositorioDudasAsesor repo = A.Fake<IRepositorioDudasAsesor>();
            A.CallTo(() => repo.CrearAsync(A<DudaTecnicaNueva>._)).Returns(Task.FromResult<int?>(9));
            IProgramadorDudasAsesor programador = A.Fake<IProgramadorDudasAsesor>();
            A.CallTo(() => programador.EncolarAviso("Eva", A<string>._, A<string>._)).Throws(new InvalidOperationException("Hangfire parado"));
            BuscadorAsesorController c = Controlador(DatosPruebaAsesor.Empleado("Informática"), repo, "Eva,Pilar", "Pilar", Gestion(), programador);
            PeticionCrearDudaTecnicaDTO P(string a, string b, string q = "¿Cuál?") => new PeticionCrearDudaTecnicaDTO { CriterioA = a, CriterioB = b, Pregunta = q };

            Assert.AreEqual(HttpStatusCode.BadRequest, (await Ejecutar(c.PostDuda(null))).StatusCode);
            Assert.AreEqual(HttpStatusCode.BadRequest, (await Ejecutar(c.PostDuda(P("J1", "j1")))).StatusCode);
            Assert.AreEqual(HttpStatusCode.BadRequest, (await Ejecutar(c.PostDuda(P("J1", "V-1", " ")))).StatusCode);
            Assert.AreEqual(HttpStatusCode.BadRequest, (await Ejecutar(c.PostDuda(P("J1", "V-2")))).StatusCode, "Ya desactivado");
            Assert.AreEqual(HttpStatusCode.NotFound, (await Ejecutar(c.PostDuda(P("J1", "NADA")))).StatusCode);

            HttpResponseMessage r = await Ejecutar(c.PostDuda(P(" J1 ", "V-1")));
            Assert.AreEqual(HttpStatusCode.OK, r.StatusCode);
            Assert.AreEqual(9, (await r.Content.ReadAsAsync<ResultadoCrearDudaTecnicaDTO>()).Id);
            A.CallTo(() => repo.CrearAsync(A<DudaTecnicaNueva>.That.Matches(d => d.ClaveA == "J1" && d.AutorA == "ana" && d.FuenteB == "Vídeo 1957, minuto 3" && d.UsuarioAlta == "prueba")))
                .MustHaveHappenedOnceExactly();
            A.CallTo(() => programador.EncolarAviso("Pilar", "Hay una duda técnica del asesor que necesita su respuesta", A<string>._)).MustHaveHappenedOnceExactly();

            A.CallTo(() => repo.CrearAsync(A<DudaTecnicaNueva>._)).Returns(Task.FromResult<int?>(null));
            HttpResponseMessage dos = await Ejecutar(c.PostDuda(P("J1", "V-1")));
            Assert.AreEqual(HttpStatusCode.Conflict, dos.StatusCode);
            StringAssert.Contains(await dos.Content.ReadAsStringAsync(), ReglaDudaTecnica.CODIGO_YA_EXISTE);
        }

        [TestMethod]
        public async Task Pendientes_LasRespuestasAjenasSoloAQuienDecide()
        {
            EstadoDudaTecnica e = DatosDudas.Estado();
            e.Duda.Estado = EstadosDudaTecnica.DECIDIDA;
            e.Duda.Respuestas.Add(new RespuestaDadaDudaTecnicaDTO { Usuario = "Eva", Respuesta = "ValeA" });
            CartaDudaTecnicaDTO normal = (await (await Ejecutar(Controlador(DatosPruebaAsesor.Empleado("Formación"), Repo(e)).GetDudasPendientes()))
                .Content.ReadAsAsync<List<CartaDudaTecnicaDTO>>()).Single();
            Assert.AreEqual(0, normal.Respuestas.Count);
            Assert.AreEqual(EstadosDudaTecnica.PENDIENTE, normal.Estado);
            Assert.AreEqual("Vídeo 1957, minuto 3", normal.CriterioB.Fuente);
            CartaDudaTecnicaDTO decide = (await (await Ejecutar(Controlador(DatosPruebaAsesor.Empleado("Formación"), Repo(e), decide: "prueba").GetDudasPendientes()))
                .Content.ReadAsAsync<List<CartaDudaTecnicaDTO>>()).Single();
            Assert.IsTrue(decide.Decide);
            Assert.AreEqual(1, decide.Respuestas.Count);
        }

        [TestMethod]
        public async Task Contestar_Ok_RecargaElAsesor_YSiFallaNoImporta()
        {
            int recargas = 0;
            IProgramadorDudasAsesor programador = A.Fake<IProgramadorDudasAsesor>();
            BuscadorAsesorController c = Controlador(DatosPruebaAsesor.Empleado("Formación"), Repo(DatosDudas.Estado()), programador: programador,
                tras: () => { recargas++; throw new InvalidOperationException("sin vectores"); });
            HttpResponseMessage r = await Ejecutar(c.PostDudaRespuesta(7, new PeticionRespuestaDudaTecnicaDTO { Respuesta = "ValeB" }));
            Assert.AreEqual(HttpStatusCode.OK, r.StatusCode);
            ResultadoRespuestaDudaTecnicaDTO d = await r.Content.ReadAsAsync<ResultadoRespuestaDudaTecnicaDTO>();
            Assert.AreEqual(20, d.Puntos.Ganados);
            Assert.AreEqual(33, d.Puntos.Total);
            Assert.IsTrue(d.Aplicada);
            Assert.AreEqual(1, recargas);
            A.CallTo(() => programador.EncolarAviso("ana", A<string>._, A<string>.That.Contains("Se le restan 2 puntos"))).MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public async Task Contestar_400_404_409()
        {
            BuscadorAsesorController c = Controlador(DatosPruebaAsesor.Empleado("Formación"), Repo(DatosDudas.Estado()));
            HttpResponseMessage r = await Ejecutar(c.PostDudaRespuesta(7, new PeticionRespuestaDudaTecnicaDTO { Respuesta = "NingunaDeLasDos" }));
            Assert.AreEqual(HttpStatusCode.BadRequest, r.StatusCode);
            StringAssert.Contains(await r.Content.ReadAsStringAsync(), "Escriba la explicación");
            Assert.AreEqual(HttpStatusCode.BadRequest, (await Ejecutar(c.PostDudaRespuesta(7, null))).StatusCode);
            c = Controlador(DatosPruebaAsesor.Empleado("Formación"), Repo(DatosDudas.Estado()));
            EstadoDudaTecnica ya = DatosDudas.Estado();
            ya.Duda.Respuestas.Add(new RespuestaDadaDudaTecnicaDTO { Usuario = "prueba", Respuesta = "ValeA" });
            c = Controlador(DatosPruebaAsesor.Empleado("Formación"), Repo(ya));
            HttpResponseMessage dos = await Ejecutar(c.PostDudaRespuesta(7, new PeticionRespuestaDudaTecnicaDTO { Respuesta = "ValeA" }));
            Assert.AreEqual(HttpStatusCode.Conflict, dos.StatusCode);
            StringAssert.Contains(await dos.Content.ReadAsStringAsync(), ReglaDudaTecnica.CODIGO_YA_CONTESTADA);
        }

        [TestMethod]
        public async Task Lista_EstadoRaro_400()
        {
            BuscadorAsesorController c = Controlador(DatosPruebaAsesor.Empleado("Dirección"), Repo(DatosDudas.Estado()));
            Assert.AreEqual(HttpStatusCode.BadRequest, (await Ejecutar(c.GetDudas("Raro"))).StatusCode);
            Assert.AreEqual(1, (await (await Ejecutar(c.GetDudas("todas"))).Content.ReadAsAsync<List<DudaTecnicaSupervisionDTO>>()).Count);
        }

        [TestMethod]
        public async Task PuntosMios_ElMotivoSoloDeLasDudas()
        {
            IRepositorioJuegoAsesor juego = A.Fake<IRepositorioJuegoAsesor>();
            A.CallTo(() => juego.LeerApuntesAsync("Ana", A<int>._)).Returns(new List<ApuntePuntosAsesorDTO>
            {
                new ApuntePuntosAsesorDTO { Fecha = DatosDudas.AHORA.AddDays(-1), Concepto = "DudaCorreccion", Puntos = -2, Motivo = "Una formadora…" },
                new ApuntePuntosAsesorDTO { Fecha = DatosDudas.AHORA, Concepto = "Ajuste", Puntos = 3, Motivo = "Interno" }
            });
            List<ApuntePuntosAsesorDTO> r = await new ServicioJuegoAsesor(A.Fake<IRepositorioAsesor>(), juego, null, null, A.Fake<IParametrosAsesor>()).ApuntesAsync(@"NUEVAVISION\Ana");
            Assert.AreEqual("Ajuste", r[0].Concepto);
            Assert.IsNull(r[0].Motivo);
            Assert.AreEqual("Una formadora…", r[1].Motivo);
            Assert.AreEqual(-2, r[1].Puntos);
        }

        [TestMethod]
        public void Campana_ConElTipoDeNesto()
        {
            Assert.AreEqual(NotificacionesController.TIPO_AVISO_NESTO, DudasAsesorJobsService.Componer("t", "c").Tipo);
        }
    }
}
