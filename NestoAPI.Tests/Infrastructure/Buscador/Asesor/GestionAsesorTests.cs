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
    /// <summary>Propuestas por votos, trivial y supervisión del asesor (18/12/26): las reglas puras, EL núcleo de la decisión y los endpoints.</summary>
    [TestClass]
    public class GestionAsesorTests
    {
        private static VotoLeidoAsesor V(string u, string voto, int minuto = 0) =>
            new VotoLeidoAsesor { Usuario = u, Voto = voto, FechaModificacion = new DateTime(2026, 12, 18, 10, minuto, 0) };

        private static ParametrosVotacionAsesor P(params string[] directora)
        {
            ParametrosVotacionAsesor p = new ParametrosVotacionAsesor();
            foreach (string d in directora)
            {
                p.DirectoraTecnica.Add(d);
            }
            return p;
        }

        // ---------------------------------------------------------------- ReglaVotacionCriterio

        [TestMethod]
        public void Votacion_TresSiConVentajaDeDos_Acepta_LosAutoresCuentanComoSi()
        {
            DecisionVotacionAsesor d = ReglaVotacionCriterio.Decidir(2, new[] { V("a", "Si") }, false, P());
            Assert.AreEqual(EstadosPropuestaAsesor.ACEPTADA, d.Estado);
            Assert.AreEqual(3, d.Si);
            Assert.AreEqual("Votos", d.DecididaPor);
        }

        // Carlos 22/12/26: las propuestas 1, 2 y 4 se aceptaron con dos personas (Carlos, autor, y Lidia) porque la cuenta de pruebas
        // «Asesor» figuraba como autora y sumó el tercer «Sí».
        [TestMethod]
        public void Votacion_LaCuentaDePruebas_NoCuentaNiComoAutoraNiComoVotante()
        {
            ParametrosVotacionAsesor p = P();
            p.CuentasDePrueba.Add("Asesor");

            int autores = ReglaVotacionCriterio.AutoresQueCuentan(new[] { @"NUEVAVISION\Asesor", "Carlos", "carlos" }, p);
            Assert.AreEqual(1, autores);
            DecisionVotacionAsesor d = ReglaVotacionCriterio.Decidir(autores, new[] { V("Lidia", "Si"), V("Asesor", "Si") }, false, p);
            Assert.AreEqual(EstadosPropuestaAsesor.EN_VOTACION, d.Estado);
            Assert.AreEqual(2, d.Si);
            Assert.AreEqual(1, d.FaltanParaDecidir);

            Assert.AreEqual(2, ReglaVotacionCriterio.AutoresQueCuentan(new[] { "Asesor", "Carlos" }, P()), "Sin cuentas de prueba, como siempre");
        }

        [TestMethod]
        public void ParametrosVotacion_LasCuentasDePrueba_SonLasDeFueraDelMarcador()
        {
            ParametrosVotacionAsesor p = ReglaParametrosVotacionAsesor.Interpretar(c => c == ReglaMarcadorAsesor.CLAVE_FUERA_DEL_MARCADOR ? "Asesor; pruebas" : null);
            Assert.IsTrue(ReglaVotacionCriterio.EsCuentaDePrueba(p, @"NUEVAVISION\Asesor"));
            Assert.IsTrue(ReglaVotacionCriterio.EsCuentaDePrueba(p, "PRUEBAS"));
            Assert.IsFalse(ReglaVotacionCriterio.EsCuentaDePrueba(p, "Lidia"));
            Assert.IsFalse(ReglaVotacionCriterio.EsCuentaDePrueba(ReglaParametrosVotacionAsesor.Interpretar(null), "Asesor"));
        }

        [TestMethod]
        public void Votacion_SinVentajaDeDos_SigueEnVotacion_YDiceCuantosFaltan()
        {
            DecisionVotacionAsesor d = ReglaVotacionCriterio.Decidir(1, new[] { V("a", "Si"), V("b", "Si"), V("c", "No"), V("d", "No") }, false, P());
            Assert.AreEqual(EstadosPropuestaAsesor.EN_VOTACION, d.Estado);
            Assert.AreEqual(1, d.FaltanParaDecidir);
        }

        [TestMethod]
        public void Votacion_DosNoConVentaja_Rechaza_YNoSeNoCuenta()
        {
            DecisionVotacionAsesor d = ReglaVotacionCriterio.Decidir(0, new[] { V("a", "No"), V("b", "No"), V("c", "NoSe"), V("e", "NoSe") }, false, P());
            Assert.AreEqual(EstadosPropuestaAsesor.RECHAZADA, d.Estado);
            Assert.AreEqual(2, d.NoSe);
            Assert.AreEqual(EstadosPropuestaAsesor.EN_VOTACION, ReglaVotacionCriterio.Decidir(1, new[] { V("a", "No"), V("b", "No") }, false, P()).Estado,
                "1 Sí (el autor) y 2 No: ventaja de 1");
        }

        [TestMethod]
        public void Votacion_LaDirectoraDecideSola_YVaLeAunqueTodosDigan_LoContrario()
        {
            DecisionVotacionAsesor d = ReglaVotacionCriterio.Decidir(3, new[] { V("a", "Si"), V("b", "Si"), V("yoli", "No") }, false, P("yoli"));
            Assert.AreEqual(EstadosPropuestaAsesor.RECHAZADA, d.Estado);
            Assert.AreEqual("DirectoraTecnica:yoli", d.DecididaPor);
            Assert.AreEqual(EstadosPropuestaAsesor.ACEPTADA,
                ReglaVotacionCriterio.Decidir(0, new[] { V("NUEVAVISION\\yoli", "No", 1), V("yoli", "Si", 2) }, false, P("yoli")).Estado, "su último voto");
            Assert.AreEqual(EstadosPropuestaAsesor.EN_VOTACION, ReglaVotacionCriterio.Decidir(0, new[] { V("yoli", "NoSe") }, false, P("yoli")).Estado,
                "«No lo sé» de la directora no decide");
        }

        [TestMethod]
        public void Votacion_Seguridad_SoloLaDirectora_ConElParametroApagado_ComoLasDemas()
        {
            VotoLeidoAsesor[] cinco = { V("a", "Si"), V("b", "Si"), V("c", "Si"), V("d", "Si"), V("e", "Si") };
            DecisionVotacionAsesor d = ReglaVotacionCriterio.Decidir(1, cinco, true, P("yoli"));
            Assert.AreEqual(EstadosPropuestaAsesor.EN_VOTACION, d.Estado);
            Assert.IsTrue(d.SoloDirectoraTecnica);
            Assert.IsNull(ReglaVotacionCriterio.Faltan(6, 0, true, P()));
            ParametrosVotacionAsesor p = P();
            p.SeguridadSoloDirectoraTecnica = false;
            Assert.AreEqual(EstadosPropuestaAsesor.ACEPTADA, ReglaVotacionCriterio.Decidir(1, cinco, true, p).Estado);
        }

        [TestMethod]
        public void Votacion_LosVotosDeQuienNoEsFiable_NoCuentan_LaDirectoraSiempre()
        {
            Func<string, bool> cuenta = u => u != "malo1" && u != "malo2" && u != "yoli";
            DecisionVotacionAsesor d = ReglaVotacionCriterio.Decidir(1, new[] { V("malo1", "Si"), V("malo2", "Si") }, false, P(), cuenta);
            Assert.AreEqual(EstadosPropuestaAsesor.EN_VOTACION, d.Estado);
            Assert.AreEqual(1, d.Si);
            Assert.AreEqual(EstadosPropuestaAsesor.ACEPTADA, ReglaVotacionCriterio.Decidir(0, new[] { V("yoli", "Si") }, false, P("yoli"), cuenta).Estado);
        }

        // ---------------------------------------------------------------- Fiabilidad, trivial y parámetros

        [TestMethod]
        public void Fiabilidad_ConMenosDeCincoCuenta_ConMenosDel60PorCientoNo()
        {
            ParametrosVotacionAsesor p = P();
            Assert.IsTrue(ReglaFiabilidadVotante.Cuenta(null, p));
            Assert.IsTrue(ReglaFiabilidadVotante.Cuenta(new ControlVotanteAsesor { Contestadas = 4, Aciertos = 0 }, p));
            Assert.IsTrue(ReglaFiabilidadVotante.Cuenta(new ControlVotanteAsesor { Contestadas = 5, Aciertos = 3 }, p));
            Assert.IsFalse(ReglaFiabilidadVotante.Cuenta(new ControlVotanteAsesor { Contestadas = 5, Aciertos = 2 }, p));
            Assert.IsNull(ReglaFiabilidadVotante.Supervision(new ControlVotanteAsesor { Contestadas = 4, Aciertos = 4 }, p));
            Assert.IsFalse(ReglaFiabilidadVotante.Supervision(new ControlVotanteAsesor { Contestadas = 10, Aciertos = 5 }, p).Cuenta);
        }

        [TestMethod]
        public void Trivial_UnaDeCadaTres_MaximoCinco_ControlUnaDeSeis_ObligatorioTrasTresSaltadas()
        {
            ParametrosVotacionAsesor p = P();
            Assert.IsFalse(ReglaTrivialAsesor.Toca(new SituacionTrivialAsesor { MensajesHoy = 0 }, p));
            Assert.IsFalse(ReglaTrivialAsesor.Toca(new SituacionTrivialAsesor { MensajesHoy = 1 }, p));
            Assert.IsTrue(ReglaTrivialAsesor.Toca(new SituacionTrivialAsesor { MensajesHoy = 2 }, p));
            Assert.IsTrue(ReglaTrivialAsesor.Toca(new SituacionTrivialAsesor { MensajesHoy = 5 }, p));
            Assert.IsFalse(ReglaTrivialAsesor.Toca(new SituacionTrivialAsesor { MensajesHoy = 5, TrivialHoy = 5 }, p));
            Assert.IsTrue(ReglaTrivialAsesor.EsControl(new SituacionTrivialAsesor { TrivialTotal = 5 }, p));
            Assert.IsFalse(ReglaTrivialAsesor.EsControl(new SituacionTrivialAsesor { TrivialTotal = 4 }, p));
            Assert.IsFalse(ReglaTrivialAsesor.Obligatorio(new SituacionTrivialAsesor { SaltadasSeguidas = 2 }, p));
            Assert.IsTrue(ReglaTrivialAsesor.Obligatorio(new SituacionTrivialAsesor { SaltadasSeguidas = 3 }, p));
            StringAssert.StartsWith(ReglaTrivialAsesor.Afirmacion("crema", "Texto."), "Sobre «crema»");
        }

        [TestMethod]
        public void Parametros_SinFila_LosDeSiempre_YValoresRarosNoRompen()
        {
            ParametrosVotacionAsesor d = ReglaParametrosVotacionAsesor.Interpretar(_ => null);
            Assert.AreEqual(3, d.VotosParaAceptar);
            Assert.IsTrue(d.SeguridadSoloDirectoraTecnica);
            Assert.AreEqual(0, d.DirectoraTecnica.Count);
            Dictionary<string, string> filas = new Dictionary<string, string>
            {
                [ReglaParametrosVotacionAsesor.CLAVE_DIRECTORA_TECNICA] = " Yoli ; NUEVAVISION\\otra ",
                [ReglaParametrosVotacionAsesor.CLAVE_VOTOS_PARA_ACEPTAR] = "cinco",
                [ReglaParametrosVotacionAsesor.CLAVE_SEGURIDAD_SOLO_DIRECTORA] = "0"
            };
            ParametrosVotacionAsesor p = ReglaParametrosVotacionAsesor.Interpretar(k => filas.TryGetValue(k, out string v) ? v : null);
            Assert.IsTrue(ReglaVotacionCriterio.EsDirectora(p, "NUEVAVISION\\yoli"));
            Assert.IsTrue(ReglaVotacionCriterio.EsDirectora(p, "otra"));
            Assert.AreEqual(3, p.VotosParaAceptar);
            Assert.IsFalse(p.SeguridadSoloDirectoraTecnica);
        }

        // ---------------------------------------------------------------- Aportaciones y criterio

        [TestMethod]
        public void Aportaciones_DanoSiempre_EchaEnFaltaFueraDeLasOpciones_JuiciosConMotivo()
        {
            ValoracionAsesorDTO v = new ValoracionAsesorDTO
            {
                Daño = true,
                ProductosEchaEnFalta = new List<string> { "P1", "P9" },
                Opciones = new List<JuicioOpcionAsesorDTO>
                {
                    new JuicioOpcionAsesorDTO { Producto = "P1", Juicio = JuiciosAsesor.NO_ENCAJA, Motivo = "corto" },
                    new JuicioOpcionAsesorDTO { Producto = "P2", Juicio = JuiciosAsesor.NO_ENCAJA, Motivo = "no es para pieles sensibles" }
                },
                FaltaPreguntar = "x"
            };
            List<AportacionAsesor> a = ReglaAportacionesAsesor.De(5, "NUEVAVISION\\ana", v, new[] { "P1", "P2" }, DateTime.Today);
            CollectionAssert.AreEquivalent(new[] { "Dano|", "EchaEnFalta|P9", "NoEncaja|P2" }, a.Select(x => x.Grupo).ToList());
            Assert.IsTrue(a.All(x => x.Usuario == "ana"));
            Assert.AreEqual("M5|ana|NoEncaja|P2", a.Single(x => x.Tipo == "NoEncaja").Clave);
        }

        [TestMethod]
        public void Criterio_Datos_ConLaFormaDeUnoDePersona_SinPregunta_YConSeguridadSiLoEs()
        {
            CriterioPropuestoAsesorDTO c = new CriterioPropuestoAsesorDTO
            {
                Pregunta = "algo",
                Texto = "No usar en el embarazo.",
                Seguridad = true,
                Productos = new List<ProductoCriterioAsesorDTO> { new ProductoCriterioAsesorDTO { Producto = "P1", Nombre = "Uno", Sentido = "evitar" } }
            };
            JObject d = ReglaCriterioJuego.Datos(c, TiposAportacionAsesor.DANO, new[] { "ana", "bea" }, "Marca", 7, 9, "Votos", new DateTime(2026, 12, 18));
            Assert.AreEqual("ana, bea", (string)d["quien"]);
            Assert.IsNull(d["pregunta"], "«pregunta» es de los cursos: la del juego va aparte");
            Assert.AreEqual("algo", (string)d["pregunta_juego"]);
            Assert.AreEqual("No usar en el embarazo.", (string)d["seguridad"]);
            Assert.AreEqual("evitar", (string)d["sentido"]);
            Assert.AreEqual("P1", (string)d["referencia"]);
            Assert.IsNull((string)ReglaCriterioJuego.Datos(new CriterioPropuestoAsesorDTO { Texto = "x" }, TiposAportacionAsesor.FALTA_PREGUNTAR, new[] { "a" }, null, 1, 1, "Votos", DateTime.Today)["seguridad"]);
            Assert.IsTrue(ReglaCriterioJuego.EsSeguridad(TiposAportacionAsesor.NO_ENCAJA, new CriterioPropuestoAsesorDTO { Texto = "Para embarazadas no." }, "crema", null));
            Assert.IsFalse(ReglaCriterioJuego.EsSeguridad(TiposAportacionAsesor.NO_ENCAJA, new CriterioPropuestoAsesorDTO { Texto = "Mejor la otra." }, "crema", null));
        }

        [TestMethod]
        public void Criterio_Validar_ProductosQueNoExisten_400()
        {
            CriterioPropuestoAsesorDTO c = new CriterioPropuestoAsesorDTO
            {
                Texto = "algo",
                Productos = new List<ProductoCriterioAsesorDTO> { new ProductoCriterioAsesorDTO { Producto = "NOEXISTE", Sentido = "evitar" } }
            };
            Assert.ThrowsException<AsesorPeticionInvalidaException>(() => ReglaCriterioJuego.Validar(c, new Dictionary<string, ProductoLeidoAsesor>()));
            Assert.ThrowsException<AsesorPeticionInvalidaException>(() => ReglaCriterioJuego.Validar(new CriterioPropuestoAsesorDTO { Texto = " " }, new Dictionary<string, ProductoLeidoAsesor>()));
        }

        [TestMethod]
        public void Probar_DiceQueCambia_SoloSiCambianLasOpciones()
        {
            RespuestaPreguntarAsesorDTO a = new RespuestaPreguntarAsesorDTO { Tipo = "recomendar", Opciones = new List<OpcionAsesorDTO> { new OpcionAsesorDTO { Producto = "P1" } } };
            RespuestaPreguntarAsesorDTO b = new RespuestaPreguntarAsesorDTO { Tipo = "recomendar", Opciones = new List<OpcionAsesorDTO> { new OpcionAsesorDTO { Producto = "P1" } } };
            Assert.AreEqual(0, ReglaProbarAsesor.Diferencias(a, b).Count);
            b.Opciones.Add(new OpcionAsesorDTO { Producto = "P2" });
            Assert.IsTrue(ReglaProbarAsesor.Diferencias(a, b).Count > 0);
        }

        // ---------------------------------------------------------------- EL núcleo de la decisión

        private static EstadoDecisionAsesor Estado(string estado = EstadosPropuestaAsesor.EN_VOTACION, params VotoLeidoAsesor[] votos) => new EstadoDecisionAsesor
        {
            Propuesta = new PropuestaLeidaAsesor { Id = 7, Mensaje = 9, Tipo = TiposAportacionAsesor.NO_ENCAJA, Estado = estado, Texto = "No encaja.", Pregunta = "algo" },
            Autores = new List<string> { "ana", "bea" },
            Votos = votos.ToList()
        };

        private static PlanDecisionAsesor Votar(EstadoDecisionAsesor e, string u, string voto, string origen = "Validacion", ParametrosVotacionAsesor p = null) =>
            ReglaDecisionPropuestaAsesor.Planificar(e, new AccionPropuestaAsesor { Usuario = u, Voto = voto, Origen = origen, Ahora = new DateTime(2026, 12, 18, 11, 0, 0) },
                p ?? P(), (r, por) => "{\"quien\":\"ana, bea\"}");

        [TestMethod]
        public void Nucleo_AlAceptar_50PuntosACadaAutorSoloSiNoExisten_ValidarYAcierto_YCriterioNuevo()
        {
            PlanDecisionAsesor plan = Votar(Estado(), "dani", "Si");
            Assert.IsTrue(plan.Decide);
            Assert.AreEqual(EstadosPropuestaAsesor.ACEPTADA, plan.Estado);
            Assert.AreEqual(AccionCriterioAsesor.Crear, plan.AccionCriterio);
            Assert.AreEqual("J1", plan.CriterioClave);
            List<LineaPlanAsesor> criterio = plan.Lineas.Where(l => l.Concepto == ConceptosPuntosAsesor.CRITERIO).ToList();
            CollectionAssert.AreEquivalent(new[] { "ana", "bea" }, criterio.Select(l => l.Usuario).ToList());
            Assert.IsTrue(criterio.All(l => l.Puntos == 50 && l.SoloSiNoExiste && l.Clave == "P7|Criterio" && l.Mensaje == 9));
            Assert.AreEqual(2, plan.Lineas.Single(l => l.Clave == "V7|Validar").Puntos);
            Assert.AreEqual(3, plan.Lineas.Single(l => l.Clave == "V7|Acierto").Puntos);
        }

        [TestMethod]
        public void Nucleo_ElAutorNoVota_400_Decidida409_SinRedactar409()
        {
            Assert.ThrowsException<AsesorPeticionInvalidaException>(() => Votar(Estado(), "NUEVAVISION\\ana", "No"));
            Assert.AreEqual(AsesorConflictoException.PROPUESTA_DECIDIDA,
                Assert.ThrowsException<AsesorConflictoException>(() => Votar(Estado(EstadosPropuestaAsesor.ACEPTADA), "dani", "No")).Codigo);
            Assert.AreEqual(AsesorConflictoException.PROPUESTA_SIN_REDACTAR,
                Assert.ThrowsException<AsesorConflictoException>(() => Votar(Estado(EstadosPropuestaAsesor.SIN_REDACTAR), "dani", "Si")).Codigo);
            Assert.ThrowsException<AsesorPeticionInvalidaException>(() => Votar(Estado(), "dani", "Quizá"));
        }

        [TestMethod]
        public void Nucleo_LaDirectoraPuedeDarLaVueltaAUnaDecidida()
        {
            EstadoDecisionAsesor e = Estado(EstadosPropuestaAsesor.ACEPTADA);
            e.Propuesta.CriterioClave = "J4";
            e.CriterioActivo = true;
            PlanDecisionAsesor plan = Votar(e, "yoli", "No", p: P("yoli"));
            Assert.AreEqual(EstadosPropuestaAsesor.RECHAZADA, plan.Estado);
            Assert.AreEqual(AccionCriterioAsesor.Desactivar, plan.AccionCriterio);
            Assert.IsFalse(plan.Lineas.Any(l => l.Concepto == ConceptosPuntosAsesor.CRITERIO && l.Puntos < 50), "no se quitan los 50 puntos");
        }

        [TestMethod]
        public void Nucleo_ValidarConTopeDiario_YNoSeSinPuntos()
        {
            EstadoDecisionAsesor e = Estado();
            e.ValidarHoy = ReglaPuntosAsesor.TOPE_VALIDAR_DIA;
            Assert.IsFalse(Votar(e, "dani", "No").Lineas.Any(l => l.Clave == "V7|Validar" && l.Puntos > 0), "pasado el tope, sin puntos");
            Assert.IsFalse(Votar(Estado(), "dani", "NoSe").Lineas.Any(l => l.Clave == "V7|Validar" && l.Puntos > 0), "«No lo sé», sin puntos");
            e.ValidarEsta = 2;
            Assert.AreEqual(2, Votar(e, "dani", "No").Lineas.Single(l => l.Clave == "V7|Validar").Puntos, "cambiar el voto no quita lo que ya tenía");
            EstadoDecisionAsesor yaVotada = Estado();
            yaVotada.ValidarEsta = 2;
            Assert.AreEqual(0, Votar(yaVotada, "dani", "NoSe").Lineas.Single(l => l.Clave == "V7|Validar").Puntos, "pasar a «No lo sé» la deja a 0");
        }

        [TestMethod]
        public void Nucleo_TrivialDeControl_NoCambiaLaAfirmacion_NiDaAcierto()
        {
            EstadoDecisionAsesor e = Estado(EstadosPropuestaAsesor.ACEPTADA);
            e.Trivial = 3;
            e.TrivialEsControl = true;
            PlanDecisionAsesor plan = Votar(e, "dani", "Si", "Trivial");
            Assert.IsFalse(plan.Decide);
            Assert.IsNull(plan.Voto, "el voto de control no va a los votos");
            Assert.AreEqual("Si", plan.VotoTrivial);
            Assert.AreEqual(2, plan.Lineas.Single(l => l.Clave == "V7|Validar").Puntos);
            Assert.IsFalse(plan.Lineas.Any(l => l.Concepto == ConceptosPuntosAsesor.ACIERTO));
        }

        [TestMethod]
        public void Nucleo_ForzarLoMismo409_ForzarAceptarSinRedactarSinRedaccion409()
        {
            Func<EstadoDecisionAsesor, string, PlanDecisionAsesor> forzar = (e, d) => ReglaDecisionPropuestaAsesor.Planificar(e,
                new AccionPropuestaAsesor { Usuario = "carlos", Forzar = d, Motivo = "x", Ahora = DateTime.Now }, P(), (r, por) => "{}");
            Assert.AreEqual(AsesorConflictoException.PROPUESTA_YA_DECIDIDA_ASI,
                Assert.ThrowsException<AsesorConflictoException>(() => forzar(Estado(EstadosPropuestaAsesor.ACEPTADA), EstadosPropuestaAsesor.ACEPTADA)).Codigo);
            Assert.ThrowsException<AsesorConflictoException>(() => forzar(Estado(EstadosPropuestaAsesor.SIN_REDACTAR), EstadosPropuestaAsesor.ACEPTADA));
            PlanDecisionAsesor rechazo = forzar(Estado(), EstadosPropuestaAsesor.RECHAZADA);
            Assert.AreEqual("Gestion:carlos", rechazo.DecididaPor);
            Assert.IsNotNull(rechazo.RastroNuevo);
        }

        [TestMethod]
        public void Nucleo_SiguienteClave_ElMayorJMasUno()
        {
            Assert.AreEqual("J1", ReglaDecisionPropuestaAsesor.SiguienteClave(new string[0]));
            Assert.AreEqual("J11", ReglaDecisionPropuestaAsesor.SiguienteClave(new[] { "J2", "J10", "JX", "C99" }));
        }

        // ---------------------------------------------------------------- SQL

        [TestMethod]
        public void Sql_SinDeleteNiFuncionesJson()
        {
            foreach (System.Reflection.FieldInfo f in typeof(RepositorioGestionAsesorSql).GetFields(System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public)
                .Where(f => f.IsLiteral && f.FieldType == typeof(string) && f.Name.StartsWith("SQL_")))
            {
                string sql = ((string)f.GetRawConstantValue()).ToUpperInvariant();
                Assert.IsFalse(sql.Contains("DELETE "), f.Name);
                Assert.IsFalse(sql.Contains("JSON_") || sql.Contains("TRY_CONVERT") || sql.Contains("OPENJSON"), f.Name);
            }
        }

        // ---------------------------------------------------------------- Endpoints

        private static BuscadorAsesorController Controlador(IPrincipal usuario, ServicioGestionAsesor gestion = null)
        {
            IParametrosAsesor parametros = A.Fake<IParametrosAsesor>();
            A.CallTo(() => parametros.Modo()).Returns(ModoAsesor.Empleados);
            return new BuscadorAsesorController(() => null, parametros, registrar: _ => { })
            {
                Request = new HttpRequestMessage(),
                Configuration = new HttpConfiguration(),
                User = usuario,
                Gestion = () => gestion
            };
        }

        private static ServicioGestionAsesor Servicio(IRepositorioGestionAsesor repo) =>
            new ServicioGestionAsesor(A.Fake<IRepositorioAsesor>(), A.Fake<IRepositorioJuegoAsesor>(), repo, null, A.Fake<IClienteIaAsesor>(), null, registrar: _ => { });

        private static async Task<HttpResponseMessage> Ejecutar(Task<IHttpActionResult> r) => await (await r).ExecuteAsync(CancellationToken.None);

        // Carlos 28/12/26: los criterios que nombran un producto anulado se desactivan, sean del origen que sean
        [TestMethod]
        public async Task ActivoCriterio_DeOtroOrigen_SeDesactivaPeroNoSeCorrige()
        {
            IRepositorioGestionAsesor repo = A.Fake<IRepositorioGestionAsesor>();
            A.CallTo(() => repo.LeerCriterioAsync("V-L01-3")).Returns(new CriterioLeidoAsesor { Clave = "V-L01-3", Origen = "Protocolo", Datos = "{}", Activo = true });
            ServicioGestionAsesor s = Servicio(repo);

            ResultadoCriterioAsesorDTO r = await s.ActivoCriterioAsync("V-L01-3", "Carlos", new PeticionActivoCriterioAsesorDTO { Activo = false, Motivo = "Producto anulado" });

            Assert.IsFalse(r.Activo);
            A.CallTo(() => repo.CambiarCriterioAsync("V-L01-3", false, null, A<string>._, A<string>._, A<string>._)).MustHaveHappenedOnceExactly();
            await Assert.ThrowsExceptionAsync<AsesorPeticionInvalidaException>(() =>
                s.CorregirCriterioAsync("V-L01-3", "Carlos", new PeticionCorregirCriterioAsesorDTO { Motivo = "x", Texto = "y" }));
            Assert.IsTrue(RepositorioGestionAsesorSql.SQL_CAMBIAR_CRITERIO.Contains("Origen = 'Juego' OR @datos IS NULL"));
        }

        [TestMethod]
        public async Task Endpoints_Supervision_SoloDireccionEInformatica_403()
        {
            BuscadorAsesorController c = Controlador(DatosPruebaAsesor.Empleado("Almacén"), Servicio(A.Fake<IRepositorioGestionAsesor>()));
            Assert.AreEqual(HttpStatusCode.Forbidden, (await Ejecutar(c.GetPropuestas())).StatusCode);
            Assert.AreEqual(HttpStatusCode.Forbidden, (await Ejecutar(c.PostPropuestaForzar(1, new PeticionForzarAsesorDTO()))).StatusCode);
            Assert.AreEqual(HttpStatusCode.Forbidden, (await Ejecutar(c.PostPropuestaRedactar(1, null))).StatusCode);
            Assert.AreEqual(HttpStatusCode.Forbidden, (await Ejecutar(c.PutPropuestaCriterio(1, null))).StatusCode);
            Assert.AreEqual(HttpStatusCode.Forbidden, (await Ejecutar(c.GetVotantes())).StatusCode);
            Assert.AreEqual(HttpStatusCode.Forbidden, (await Ejecutar(c.GetCriterios("Juego"))).StatusCode);
            Assert.AreEqual(HttpStatusCode.Forbidden, (await Ejecutar(c.PostCriterioActivo("J1", null))).StatusCode);
            Assert.AreEqual(HttpStatusCode.Forbidden, (await Ejecutar(c.PutCriterio("J1", null))).StatusCode);
            Assert.AreEqual(HttpStatusCode.Forbidden, (await Ejecutar(c.PostProbar(null))).StatusCode);
            Assert.AreEqual(HttpStatusCode.Forbidden, (await Ejecutar(c.GetRetos())).StatusCode);
            Assert.AreEqual(HttpStatusCode.Forbidden, (await c.GetFueraDelMarcador().ExecuteAsync(CancellationToken.None)).StatusCode);
            Assert.AreEqual(HttpStatusCode.Forbidden, (await Ejecutar(c.PutFueraDelMarcador(null))).StatusCode);
            Assert.AreEqual(HttpStatusCode.Forbidden, (await Ejecutar(c.GetGestionResumen())).StatusCode);
        }

        [TestMethod]
        public async Task Endpoints_SinElScript_503ConSuCodigo_ElTrivialNoToca()
        {
            IRepositorioGestionAsesor repo = A.Fake<IRepositorioGestionAsesor>();
            A.CallTo(() => repo.LeerPropuestasAsync(A<FiltroPropuestasAsesor>._)).ThrowsAsync(new AsesorGestionSinTablasException());
            A.CallTo(() => repo.DecidirAsync(A<int>._, A<string>._, A<DateTime>._, A<Func<EstadoDecisionAsesor, PlanDecisionAsesor>>._, A<bool>._))
                .ThrowsAsync(new AsesorGestionSinTablasException());
            A.CallTo(() => repo.LeerSituacionTrivialAsync(A<string>._, A<string>._, A<DateTime>._)).ThrowsAsync(new AsesorGestionSinTablasException());
            BuscadorAsesorController c = Controlador(DatosPruebaAsesor.Empleado("Dirección"), Servicio(repo));
            HttpResponseMessage r = await Ejecutar(c.GetPropuestas());
            Assert.AreEqual(HttpStatusCode.ServiceUnavailable, r.StatusCode);
            StringAssert.Contains(await r.Content.ReadAsStringAsync(), AsesorGestionSinTablasException.CODIGO);
            Assert.AreEqual(HttpStatusCode.ServiceUnavailable, (await Ejecutar(c.PostValidacionVoto(1, new PeticionVotoAsesorDTO { Voto = "Si" }))).StatusCode);
            Assert.AreEqual(HttpStatusCode.NoContent, (await Ejecutar(c.GetTrivial("p-1"))).StatusCode);
        }

        [TestMethod]
        public async Task Endpoints_Validaciones_400Y409ConSuCodigo()
        {
            IRepositorioGestionAsesor repo = A.Fake<IRepositorioGestionAsesor>();
            A.CallTo(() => repo.DecidirAsync(A<int>._, A<string>._, A<DateTime>._, A<Func<EstadoDecisionAsesor, PlanDecisionAsesor>>._, A<bool>._))
                .ReturnsLazily((int id, string u, DateTime h, Func<EstadoDecisionAsesor, PlanDecisionAsesor> plan, bool ensayo) =>
                    Task.FromResult(new ResultadoDecisionAsesor { Plan = plan(Estado(EstadosPropuestaAsesor.RECHAZADA)) }));
            BuscadorAsesorController c = Controlador(DatosPruebaAsesor.Empleado("Dirección"), Servicio(repo));
            Assert.AreEqual(HttpStatusCode.BadRequest, (await Ejecutar(c.PostValidacionVoto(7, new PeticionVotoAsesorDTO { Voto = "Tal vez" }))).StatusCode);
            HttpResponseMessage r = await Ejecutar(c.PostValidacionVoto(7, new PeticionVotoAsesorDTO { Voto = "Si" }));
            Assert.AreEqual(HttpStatusCode.Conflict, r.StatusCode);
            StringAssert.Contains(await r.Content.ReadAsStringAsync(), AsesorConflictoException.PROPUESTA_DECIDIDA);
            Assert.AreEqual(HttpStatusCode.BadRequest, (await Ejecutar(c.GetPropuestas(estado: "Raro"))).StatusCode);
            Assert.AreEqual(HttpStatusCode.BadRequest, (await Ejecutar(c.GetPropuestas(tamano: 0))).StatusCode);
            Assert.AreEqual(HttpStatusCode.BadRequest, (await Ejecutar(c.PostPropuestaForzar(7, new PeticionForzarAsesorDTO { Decision = "Quizá", Motivo = "x" }))).StatusCode);
            Assert.AreEqual(HttpStatusCode.BadRequest, (await Ejecutar(c.PostPropuestaForzar(7, new PeticionForzarAsesorDTO { Decision = "Aceptar" }))).StatusCode, "sin motivo");
            Assert.AreEqual(HttpStatusCode.BadRequest, (await Ejecutar(c.GetCriterios("Persona"))).StatusCode);
            Assert.AreEqual(HttpStatusCode.BadRequest, (await Ejecutar(c.PostProbar(new PeticionProbarAsesorDTO()))).StatusCode);
        }

        [TestMethod]
        public async Task Endpoints_ForzarEnEnsayo_NoGuardaNiRecargaElCatalogo()
        {
            IRepositorioGestionAsesor repo = A.Fake<IRepositorioGestionAsesor>();
            bool? ensayoRecibido = null;
            A.CallTo(() => repo.DecidirAsync(A<int>._, A<string>._, A<DateTime>._, A<Func<EstadoDecisionAsesor, PlanDecisionAsesor>>._, A<bool>._))
                .ReturnsLazily((int id, string u, DateTime h, Func<EstadoDecisionAsesor, PlanDecisionAsesor> plan, bool ensayo) =>
                {
                    ensayoRecibido = ensayo;
                    return Task.FromResult(new ResultadoDecisionAsesor { Plan = plan(Estado()) });
                });
            IProveedorCatalogoAsesor catalogo = A.Fake<IProveedorCatalogoAsesor>();
            IProgramadorGestionAsesor programador = A.Fake<IProgramadorGestionAsesor>();
            ServicioGestionAsesor s = new ServicioGestionAsesor(A.Fake<IRepositorioAsesor>(), A.Fake<IRepositorioJuegoAsesor>(), repo, catalogo,
                A.Fake<IClienteIaAsesor>(), null, programador: programador, registrar: _ => { });
            BuscadorAsesorController c = Controlador(DatosPruebaAsesor.Empleado("Dirección"), s);
            HttpResponseMessage r = await Ejecutar(c.PostPropuestaForzar(7, new PeticionForzarAsesorDTO { Decision = "Aceptar", Motivo = "Revisado" }));
            Assert.AreEqual(HttpStatusCode.OK, r.StatusCode);
            Assert.AreEqual(true, ensayoRecibido, "ensayo por defecto");
            A.CallTo(() => catalogo.Invalidar()).MustNotHaveHappened();
            A.CallTo(() => programador.EncolarVectoresConReintento()).MustNotHaveHappened();

            await Ejecutar(c.PostPropuestaForzar(7, new PeticionForzarAsesorDTO { Decision = "Aceptar", Motivo = "Revisado", Ensayo = false }));
            Assert.AreEqual(false, ensayoRecibido);
            A.CallTo(() => catalogo.Invalidar()).MustHaveHappenedOnceExactly();
            A.CallTo(() => programador.EncolarVectoresConReintento()).MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public async Task Trivial_TraeLosProductosDeLaAfirmacion_SinPrecioNiControlNiAutores()
        {
            IRepositorioGestionAsesor repo = A.Fake<IRepositorioGestionAsesor>();
            A.CallTo(() => repo.LeerSituacionTrivialAsync(A<string>._, A<string>._, A<DateTime>._))
                .Returns(new SituacionTrivialAsesor { MensajesHoy = ParametrosVotacionAsesor.TRIVIAL_CADA_PREGUNTAS_POR_DEFECTO - 1 });
            A.CallTo(() => repo.LeerCandidatasAsync(A<string>._, A<DateTime>._, A<bool>._))
                .Returns(new List<CandidataValidacionAsesor> { new CandidataValidacionAsesor { Propuesta = 7, Fecha = new DateTime(2026, 12, 18) } });
            A.CallTo(() => repo.LeerPropuestaAsync(7)).Returns(new PropuestaConMensajeAsesor
            {
                Propuesta = new PropuestaLeidaAsesor
                {
                    Id = 7,
                    Texto = "Para piel grasa, mejor el gel que la crema.",
                    Productos = "[{\"Producto\":\"10001\",\"Nombre\":\"GEL DE PRUEBA\",\"Sentido\":\"recomendar\"},"
                        + "{\"Producto\":\"10002 \",\"Nombre\":\"CREMA DE PRUEBA\",\"Sentido\":\"evitar\"},"
                        + "{\"Producto\":\"10001\",\"Nombre\":\"GEL DE PRUEBA\",\"Sentido\":\"recomendar\"},{\"Producto\":\"\",\"Nombre\":\"SIN REFERENCIA\"}]"
                },
                Mensaje = new MensajeJuegoAsesor { Pregunta = "¿Qué le doy a una piel grasa?" }
            });
            ServicioGestionAsesor s = Servicio(repo);

            TrivialAsesorDTO t = await s.TrivialAsync("NUEVAVISION\\Prueba");

            Assert.IsNotNull(t);
            Assert.AreEqual(2, t.Productos.Count);
            Assert.AreEqual("10001", t.Productos[0].Producto);
            Assert.AreEqual("GEL DE PRUEBA", t.Productos[0].Nombre);
            Assert.AreEqual("recomendar", t.Productos[0].Sentido);
            Assert.AreEqual("10002", t.Productos[1].Producto);
            Assert.AreEqual("evitar", t.Productos[1].Sentido);
            string json = Newtonsoft.Json.JsonConvert.SerializeObject(t);
            Assert.IsFalse(json.Contains("Precio") || json.Contains("EsControl") || json.Contains("Autor") || json.Contains("Votos"), json);
            A.CallTo(() => repo.LeerProductosAsync(A<IReadOnlyCollection<string>>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public void Trivial_SinProductos_ListaVacia()
        {
            Assert.AreEqual(0, ServicioGestionAsesor.ProductosTrivial(new PropuestaLeidaAsesor { Texto = "Algo general." }).Count);
            Assert.AreEqual(0, ServicioGestionAsesor.ProductosTrivial(new PropuestaLeidaAsesor { Texto = "Algo.", Productos = "no es json" }).Count);
            Assert.AreEqual(0, ServicioGestionAsesor.ProductosTrivial(null).Count);
        }

        [TestMethod]
        public async Task Supervision_Antes_LoAnteriorDeLaCharla_SoloEnLasContinuaciones_DelMismoLote()
        {
            Guid charla = Guid.NewGuid();
            IRepositorioGestionAsesor repo = A.Fake<IRepositorioGestionAsesor>();
            PaginaPropuestasLeidaAsesor pagina = new PaginaPropuestasLeidaAsesor { Total = 2 };
            pagina.Filas.Add(new PropuestaConMensajeAsesor
            {
                Propuesta = new PropuestaLeidaAsesor { Id = 1, Mensaje = 12, Estado = EstadosPropuestaAsesor.EN_VOTACION },
                Mensaje = new MensajeJuegoAsesor { Id = 12, Charla = charla, EsContinuacion = true, Pregunta = "¿Y para el pelo?" }
            });
            pagina.Filas.Add(new PropuestaConMensajeAsesor
            {
                Propuesta = new PropuestaLeidaAsesor { Id = 2, Mensaje = 10, Estado = EstadosPropuestaAsesor.EN_VOTACION },
                Mensaje = new MensajeJuegoAsesor { Id = 10, Charla = charla, EsContinuacion = false, Pregunta = "¿Qué champú?" }
            });
            pagina.Historiales[charla] = new List<MensajeHistorialAsesor>
            {
                new MensajeHistorialAsesor { Id = 10, Pregunta = "¿Qué champú?" },
                new MensajeHistorialAsesor { Id = 12, EsContinuacion = true, Pregunta = "¿Y para el pelo?" },
                new MensajeHistorialAsesor { Id = 14, EsContinuacion = true, Pregunta = "Lo de después no sale" }
            };
            A.CallTo(() => repo.LeerPropuestasAsync(A<FiltroPropuestasAsesor>._)).Returns(pagina);
            IRepositorioAsesor repoAsesor = A.Fake<IRepositorioAsesor>();
            ServicioGestionAsesor s = new ServicioGestionAsesor(repoAsesor, A.Fake<IRepositorioJuegoAsesor>(), repo, null, A.Fake<IClienteIaAsesor>(), null, registrar: _ => { });

            PaginaPropuestasAsesorDTO r = await s.PropuestasAsync(new FiltroPropuestasAsesor { Desde = new DateTime(2026, 12, 1), HastaExclusive = new DateTime(2026, 12, 19) });

            Assert.IsNotNull(r.Filas[0].Antes);
            StringAssert.Contains(r.Filas[0].Antes, "¿Qué champú?");
            Assert.IsFalse(r.Filas[0].Antes.Contains("¿Y para el pelo?"), r.Filas[0].Antes);
            Assert.IsFalse(r.Filas[0].Antes.Contains("después"), r.Filas[0].Antes);
            Assert.IsNull(r.Filas[1].Antes, "sin continuación, sin «Antes»");
            A.CallTo(() => repoAsesor.LeerHistorialAsync(A<Guid>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public void Sql_Propuestas_LlevaElHistorialEnElMismoLote()
        {
            StringAssert.Contains(RepositorioGestionAsesorSql.SQL_PROPUESTAS, RepositorioGestionAsesorSql.SQL_HISTORIAL_PROPUESTAS);
            StringAssert.Contains(RepositorioGestionAsesorSql.SQL_HISTORIAL_PROPUESTAS, "m.EsContinuacion = 1");
        }

        [TestMethod]
        public async Task Endpoints_Puede_DiceSiEsGestor()
        {
            PuedeAsesorDTO gestor = (PuedeAsesorDTO)((System.Web.Http.Results.OkNegotiatedContentResult<PuedeAsesorDTO>)Controlador(DatosPruebaAsesor.Empleado("Dirección")).GetPuede()).Content;
            Assert.AreEqual(true, gestor.EsGestor);
            PuedeAsesorDTO empleado = ((System.Web.Http.Results.OkNegotiatedContentResult<PuedeAsesorDTO>)Controlador(DatosPruebaAsesor.Empleado("Almacén")).GetPuede()).Content;
            Assert.AreEqual(false, empleado.EsGestor);
            await Task.CompletedTask;
        }

        [TestMethod]
        public async Task Endpoints_TrasValorarConJuego_SeEncolanLasPropuestas_YSiFallaLaValoracionSigue()
        {
            IProgramadorGestionAsesor programador = A.Fake<IProgramadorGestionAsesor>();
            A.CallTo(() => programador.EncolarPropuestas(A<int>._)).Throws(new InvalidOperationException("Hangfire caído"));
            BuscadorAsesorController c = Controlador(DatosPruebaAsesor.Empleado("Dirección"));
            c.ProgramadorGestion = programador;
            // Solo comprobamos que el encolado nunca lanza (el camino de la valoración está probado en JuegoAsesorTests)
            typeof(BuscadorAsesorController).GetMethod("EncolarPropuestas", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)
                .Invoke(c, new object[] { 5 });
            A.CallTo(() => programador.EncolarPropuestas(5)).MustHaveHappenedOnceExactly();
            await Task.CompletedTask;
        }
    }
}
