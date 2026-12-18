using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Controllers;
using NestoAPI.Infraestructure.Agencias.AvisosRetraso;
using NestoAPI.Models;
using NestoAPI.Models.Agencias;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Principal;
using System.Threading.Tasks;

namespace NestoAPI.Tests.Infrastructure.Agencias
{
    /// <summary>Avisos al cliente de envíos retrasados, en sombra (18/12/26).</summary>
    [TestClass]
    public class AvisosRetrasoEnvioTests
    {
        // 14/12/26 es lunes; 18/12/26, viernes.
        private static readonly DateTime LUNES = new DateTime(2026, 12, 14);
        private static readonly Func<DateTime, bool> SIN_FESTIVOS = d => false;

        private static EnvioRetrasadoDTO Envio(int numero = 1, DateTime? salida = null, string cliente = "1000", int agencia = 1,
            string email = "clienta@ejemplo.es", string cp = "28001", int pais = 34, string detalle = "EN REPARTO", int? pedido = 930000)
            => new EnvioRetrasadoDTO
            {
                Numero = numero,
                Empresa = "1",
                Pedido = pedido,
                Cliente = cliente,
                Contacto = "0",
                Nombre = "CLIENTA",
                Agencia = agencia,
                NombreAgencia = "GLS",
                CodigoBarras = "ABC123",
                Fecha = salida ?? LUNES,
                DetalleEstado = detalle,
                CodPostal = cp,
                Email = email,
                Vendedor = "JE",
                Pais = pais
            };

        private static ResultadoReglaAvisoRetraso Decidir(EnvioRetrasadoDTO envio, DateTime hoy, Func<DateTime, bool> festivo = null, bool ya = false)
            => ReglaAvisoRetrasoEnvio.Decidir(envio, Constantes.Agencias.ESTADO_TRAMITADO, hoy, festivo ?? SIN_FESTIVOS, ya);

        // ---------- La regla: cuándo ----------

        [TestMethod]
        public void SalidaElLunes_ElJuevesSeAvisa_YElMiercolesAunNo()
        {
            Assert.AreEqual(DecisionAvisoRetraso.AunNo, Decidir(Envio(), LUNES.AddDays(2)).Decision);
            ResultadoReglaAvisoRetraso jueves = Decidir(Envio(), LUNES.AddDays(3));
            Assert.AreEqual(DecisionAvisoRetraso.Avisar, jueves.Decision);
            Assert.AreEqual(3, jueves.DiasLaborables);
            Assert.AreEqual(3, jueves.Umbral);
        }

        [TestMethod]
        public void SalidaElViernes_ElFinDeSemanaNoCuenta()
        {
            DateTime viernes = LUNES.AddDays(-3);
            Assert.AreEqual(DecisionAvisoRetraso.AunNo, Decidir(Envio(salida: viernes), LUNES.AddDays(1)).Decision, "lunes y martes: 2");
            Assert.AreEqual(DecisionAvisoRetraso.Avisar, Decidir(Envio(salida: viernes), LUNES.AddDays(2)).Decision, "el miércoles, 3");
        }

        [TestMethod]
        public void UnFestivoNoCuenta()
        {
            Func<DateTime, bool> martesFestivo = d => d == LUNES.AddDays(1);
            Assert.AreEqual(DecisionAvisoRetraso.AunNo, Decidir(Envio(), LUNES.AddDays(3), martesFestivo).Decision);
            Assert.AreEqual(DecisionAvisoRetraso.Avisar, Decidir(Envio(), LUNES.AddDays(4), martesFestivo).Decision);
        }

        [TestMethod]
        public void BalearesYCanarias_DosDiasMas()
        {
            foreach (string cp in new[] { "07001", "35001", "38001" })
            {
                Assert.AreEqual(5, ReglaAvisoRetrasoEnvio.Umbral(cp), cp);
                Assert.AreEqual(DecisionAvisoRetraso.AunNo, Decidir(Envio(cp: cp), LUNES.AddDays(3)).Decision, cp);
                Assert.AreEqual(DecisionAvisoRetraso.Avisar, Decidir(Envio(cp: cp), LUNES.AddDays(7)).Decision, cp + ": el lunes siguiente, 5");
            }
            Assert.AreEqual(3, ReglaAvisoRetrasoEnvio.Umbral("51001"), "Ceuta, como la península");
        }

        [TestMethod]
        public void PasadoElPlazoDeRecuperar_YaNoEsUnPrimerAvisoUtil()
        {
            // Umbral 3 + 2 de recuperar: hasta el 5.º laborable se avisa; el 6.º, no.
            Assert.AreEqual(DecisionAvisoRetraso.Avisar, Decidir(Envio(), LUNES.AddDays(7)).Decision, "lunes siguiente: 5");
            ResultadoReglaAvisoRetraso tarde = Decidir(Envio(), LUNES.AddDays(8));
            Assert.AreEqual(DecisionAvisoRetraso.Fuera, tarde.Decision);
            Assert.AreEqual(MotivosFueraAvisoRetraso.FUERA_DE_PLAZO, tarde.Motivo);
        }

        // ---------- La regla: quién queda fuera ----------

        [TestMethod]
        public void Exclusiones_CadaUnaConSuMotivo()
        {
            DateTime jueves = LUNES.AddDays(3);
            var casos = new Dictionary<string, EnvioRetrasadoDTO>
            {
                [MotivosFueraAvisoRetraso.REPARTO_PROPIO] = Envio(agencia: Constantes.Agencias.AGENCIA_REPARTO_PROPIO),
                [MotivosFueraAvisoRetraso.EL_EDEN] = Envio(cliente: Constantes.ClientesEspeciales.EL_EDEN),
                [MotivosFueraAvisoRetraso.AMAZON] = Envio(cliente: Constantes.ClientesEspeciales.AMAZON),
                [MotivosFueraAvisoRetraso.CLIENTE_INTERNO] = Envio(cliente: Constantes.ClientesEspeciales.PUBLICO_FINAL),
                [MotivosFueraAvisoRetraso.SIN_CORREO] = Envio(email: "   "),
                [MotivosFueraAvisoRetraso.EXTRANJERO] = Envio(pais: 351),
                [MotivosFueraAvisoRetraso.ESPERA_RECOGIDA] = Envio(detalle: "DEPOSITADO EN PUNTO PENDIENTE DE RECOGER"),
                [MotivosFueraAvisoRetraso.SIN_PEDIDO] = Envio(pedido: null)
            };
            foreach (KeyValuePair<string, EnvioRetrasadoDTO> caso in casos)
            {
                ResultadoReglaAvisoRetraso r = Decidir(caso.Value, jueves);
                Assert.AreEqual(DecisionAvisoRetraso.Fuera, r.Decision, caso.Key);
                Assert.AreEqual(caso.Key, r.Motivo);
            }

            EnvioRetrasadoDTO perdido = Envio();
            perdido.Perdido = true;
            Assert.AreEqual(MotivosFueraAvisoRetraso.PERDIDO, Decidir(perdido, jueves).Motivo);
            Assert.AreEqual(MotivosFueraAvisoRetraso.YA_AVISADO, Decidir(Envio(), jueves, ya: true).Motivo, "una sola vez por envío");
            Assert.AreEqual(MotivosFueraAvisoRetraso.NO_TRAMITADO,
                ReglaAvisoRetrasoEnvio.Decidir(Envio(), Constantes.Agencias.ESTADO_ENTREGADO, jueves, SIN_FESTIVOS, false).Motivo);
        }

        [TestMethod]
        public void TiendaOnlineYPaisSinInformar_SiSeAvisan()
        {
            DateTime jueves = LUNES.AddDays(3);
            Assert.AreEqual(DecisionAvisoRetraso.Avisar, Decidir(Envio(cliente: Constantes.ClientesEspeciales.TIENDA_ONLINE), jueves).Decision);
            Assert.IsTrue(ReglaAvisoRetrasoEnvio.EsTiendaOnline(Constantes.ClientesEspeciales.TIENDA_ONLINE + "  "));
            Assert.AreEqual(DecisionAvisoRetraso.Avisar, Decidir(Envio(pais: 0), jueves).Decision, "0 = no informado: España");
        }

        [TestMethod]
        public void Correo_ElPrimeroValido()
        {
            Assert.AreEqual("a@b.es", ReglaAvisoRetrasoEnvio.Correo(" a@b.es; c@d.es"));
            Assert.IsNull(ReglaAvisoRetrasoEnvio.Correo("sin correo"));
            Assert.IsNull(ReglaAvisoRetrasoEnvio.Correo(null));
        }

        [TestMethod]
        public void Interruptor_SinFilaEsSombra_YEncendidoTampocoManda()
        {
            Assert.AreEqual(ModoAvisoRetraso.Sombra, ReglaAvisoRetrasoEnvio.Modo(null));
            Assert.AreEqual(ModoAvisoRetraso.Sombra, ReglaAvisoRetrasoEnvio.Modo("Sombra"));
            Assert.AreEqual(ModoAvisoRetraso.Sombra, ReglaAvisoRetrasoEnvio.Modo("cualquier cosa"));
            Assert.AreEqual(ModoAvisoRetraso.Apagado, ReglaAvisoRetrasoEnvio.Modo(" apagado "));
            Assert.AreEqual(ModoAvisoRetraso.EncendidoComoSombra, ReglaAvisoRetrasoEnvio.Modo("Encendido"));
            StringAssert.Contains(ReglaAvisoRetrasoEnvio.TextoModo(ModoAvisoRetraso.EncendidoComoSombra), "funciona como Sombra");
        }

        // ---------- El texto ----------

        [TestMethod]
        public void Texto_DeUsted_ConAgenciaEstadoYEnlace_SinPrometerFecha()
        {
            EnvioRetrasadoDTO envio = Envio(detalle: "EN REPARTO <b>");
            string html = PlantillaAvisoRetrasoEnvio.Html(envio, "https://gls.example/seguir?x=1&y=2", "<!--bloque-->");

            StringAssert.Contains(html, "Su pedido 930000 salió de nuestro almacén el lunes 14 de diciembre con GLS");
            StringAssert.Contains(html, "Sentimos el retraso.");
            StringAssert.Contains(html, "«EN REPARTO &lt;b&gt;»", "lo de la agencia, escapado");
            StringAssert.Contains(html, "href=\"https://gls.example/seguir?x=1&amp;y=2\"");
            StringAssert.Contains(html, "responda a este correo y le atenderá su comercial");
            StringAssert.Contains(html, "<!--bloque-->");
            Assert.IsFalse(html.Contains("llegará"), "no se promete una fecha");
            Assert.AreEqual("Su pedido 930000 va con retraso", PlantillaAvisoRetrasoEnvio.Asunto(930000));
        }

        [TestMethod]
        public void Texto_SinEnlaceNiEstado_NoSalenEsasLineas()
        {
            string html = PlantillaAvisoRetrasoEnvio.Html(Envio(detalle: null), null, string.Empty);
            Assert.IsFalse(html.Contains("Puede seguirlo"));
            Assert.IsFalse(html.Contains("Lo último que nos dice"));
        }

        // ---------- El servicio ----------

        private IDatosAvisosRetraso datos;
        private IRepositorioAvisosRetrasoSombra sombra;

        private ServicioAvisosRetrasoSombra Servicio(DateTime hoy, bool tabla = true, params EnvioRetrasadoDTO[] retrasados)
        {
            datos = A.Fake<IDatosAvisosRetraso>();
            sombra = A.Fake<IRepositorioAvisosRetrasoSombra>();
            A.CallTo(() => datos.LeerRetrasadosAsync(A<DateTime>._)).Returns(retrasados.ToList());
            A.CallTo(() => datos.CorreosVendedoresAsync(A<IEnumerable<string>>._))
                .Returns(new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["JE"] = "vendedora@nuevavision.es" });
            A.CallTo(() => datos.AgenciasAsync()).Returns(new Dictionary<int, AgenciaAvisoRetraso>());
            A.CallTo(() => sombra.TablaDisponible()).Returns(tabla);
            A.CallTo(() => sombra.YaAvisadosAsync(A<IEnumerable<int>>._)).Returns(new HashSet<int> { 3 });
            A.CallTo(() => sombra.ApuntarAsync(A<IEnumerable<AvisoRetrasoSombraDTO>>._))
                .ReturnsLazily((IEnumerable<AvisoRetrasoSombraDTO> a) => a.Count());
            return new ServicioAvisosRetrasoSombra(datos, sombra, SIN_FESTIVOS, () => hoy.AddHours(11))
            {
                Enlace = (e, a) => "https://seguimiento/" + e.Numero,
                BloqueApp = () => "<!--app-->"
            };
        }

        [TestMethod]
        public async Task Ensayo_DiceLoQueApuntaria_SinEscribir()
        {
            ServicioAvisosRetrasoSombra servicio = Servicio(LUNES.AddDays(3), true,
                Envio(1), Envio(2, salida: LUNES.AddDays(1)), Envio(3), Envio(4, cliente: Constantes.ClientesEspeciales.AMAZON));

            ResultadoCalculoAvisosRetrasoDTO r = await servicio.CalcularAsync(true, ModoAvisoRetraso.Sombra, "carlos");

            Assert.AreEqual(4, r.Retrasados);
            Assert.AreEqual(1, r.Avisos.Count);
            AvisoRetrasoSombraDTO aviso = r.Avisos.Single();
            Assert.AreEqual(1, aviso.Envio);
            Assert.AreEqual("clienta@ejemplo.es", aviso.Para);
            Assert.AreEqual("vendedora@nuevavision.es", aviso.ResponderA);
            Assert.AreEqual("https://seguimiento/1", aviso.Enlace);
            StringAssert.Contains(aviso.Html, "<!--app-->");
            Assert.AreEqual(1, r.AunNo);
            CollectionAssert.AreEquivalent(new[] { MotivosFueraAvisoRetraso.YA_AVISADO, MotivosFueraAvisoRetraso.AMAZON },
                r.Fuera.Select(f => f.Motivo).ToList());
            Assert.AreEqual(0, r.Apuntados);
            A.CallTo(() => sombra.ApuntarAsync(A<IEnumerable<AvisoRetrasoSombraDTO>>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task SinEnsayo_ApuntaSoloEnLaSombra()
        {
            ServicioAvisosRetrasoSombra servicio = Servicio(LUNES.AddDays(3), true, Envio(1), Envio(5));

            ResultadoCalculoAvisosRetrasoDTO r = await servicio.CalcularAsync(false, ModoAvisoRetraso.EncendidoComoSombra, null);

            Assert.AreEqual(2, r.Apuntados);
            Assert.IsTrue(r.Avisos.All(a => a.Usuario == ServicioAvisosRetrasoSombra.USUARIO_SISTEMA));
            A.CallTo(() => sombra.ApuntarAsync(A<IEnumerable<AvisoRetrasoSombraDTO>>._)).MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public async Task SinTabla_CalculaPeroNoApunta()
        {
            ServicioAvisosRetrasoSombra servicio = Servicio(LUNES.AddDays(3), false, Envio(1), Envio(3));

            ResultadoCalculoAvisosRetrasoDTO r = await servicio.CalcularAsync(false, ModoAvisoRetraso.Sombra, null);

            Assert.AreEqual(ServicioAvisosRetrasoSombra.MOTIVO_SIN_TABLA, r.Motivo);
            Assert.AreEqual(2, r.Avisos.Count, "sin tabla no se sabe quién está avisado");
            A.CallTo(() => sombra.YaAvisadosAsync(A<IEnumerable<int>>._)).MustNotHaveHappened();
            A.CallTo(() => sombra.ApuntarAsync(A<IEnumerable<AvisoRetrasoSombraDTO>>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task Apagado_SinEnsayoNoLeeNada()
        {
            ServicioAvisosRetrasoSombra servicio = Servicio(LUNES.AddDays(3), true, Envio(1));

            ResultadoCalculoAvisosRetrasoDTO r = await servicio.CalcularAsync(false, ModoAvisoRetraso.Apagado, null);

            Assert.AreEqual(ServicioAvisosRetrasoSombra.MOTIVO_APAGADO, r.Motivo);
            A.CallTo(() => datos.LeerRetrasadosAsync(A<DateTime>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task Job_SinTabla_UnaLineaEnElmah_YApagadoNada()
        {
            var registros = new List<Exception>();
            ServicioAvisosRetrasoSombra servicio = Servicio(LUNES.AddDays(3), false, Envio(1));
            await new AvisosRetrasoJobsService(servicio, () => ModoAvisoRetraso.Sombra, registros.Add).EjecutarAsync();
            Assert.AreEqual(1, registros.Count);
            StringAssert.Contains(registros[0].Message, "Falta el script");

            registros.Clear();
            servicio = Servicio(LUNES.AddDays(3), false, Envio(1));
            ResultadoCalculoAvisosRetrasoDTO apagado = await new AvisosRetrasoJobsService(servicio, () => ModoAvisoRetraso.Apagado, registros.Add).EjecutarAsync();
            Assert.AreEqual(0, registros.Count);
            Assert.AreEqual(ServicioAvisosRetrasoSombra.MOTIVO_APAGADO, apagado.Motivo);
            A.CallTo(() => datos.LeerRetrasadosAsync(A<DateTime>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public void Resumen_PorDiaYAgencia_ConLaTiendaOnlineAparte()
        {
            var avisos = new List<AvisoRetrasoSombraDTO>
            {
                new AvisoRetrasoSombraDTO { Envio = 1, Fecha = LUNES, Agencia = 1, NombreAgencia = "GLS" },
                new AvisoRetrasoSombraDTO { Envio = 2, Fecha = LUNES, Agencia = 1, NombreAgencia = "GLS", TiendaOnline = true },
                new AvisoRetrasoSombraDTO { Envio = 3, Fecha = LUNES, Agencia = 10, NombreAgencia = "CTT" },
                new AvisoRetrasoSombraDTO { Envio = 4, Fecha = LUNES.AddDays(1), Agencia = 1, NombreAgencia = "GLS" }
            };

            AvisosRetrasoSombraDTO r = ServicioAvisosRetrasoSombra.Resumir(avisos, LUNES, LUNES.AddDays(1), ModoAvisoRetraso.Sombra, true);

            Assert.AreEqual(4, r.Total);
            Assert.AreEqual(3, r.TotalSinTiendaOnline);
            Assert.AreEqual(3, r.Resumen.Count);
            ResumenAvisosRetrasoDiaDTO glsLunes = r.Resumen.Single(x => x.Fecha == LUNES && x.Agencia == 1);
            Assert.AreEqual(2, glsLunes.Avisos);
            Assert.AreEqual(1, glsLunes.TiendaOnline);
            Assert.AreEqual(LUNES.AddDays(1), r.Resumen.First().Fecha, "lo más reciente primero");
        }

        // ---------- Permisos ----------

        [TestMethod]
        public void Permisos_DireccionInformaticaYQuienAbona()
        {
            Func<string, IPrincipal> con = rol => new GenericPrincipal(new GenericIdentity("alguien"), rol == null ? new string[0] : new[] { rol });
            Assert.IsTrue(EnviosAgenciasController.PuedeVerAvisosRetraso(con(Constantes.GruposSeguridad.DIRECCION)));
            Assert.IsTrue(EnviosAgenciasController.PuedeVerAvisosRetraso(con(Constantes.GruposSeguridad.INFORMATICA)));
            Assert.IsTrue(EnviosAgenciasController.PuedeVerAvisosRetraso(con(Constantes.GruposSeguridad.ADMINISTRACION)));
            Assert.IsTrue(EnviosAgenciasController.PuedeVerAvisosRetraso(con(Constantes.GruposSeguridad.ALMACEN)));
            Assert.IsFalse(EnviosAgenciasController.PuedeVerAvisosRetraso(con(null)));
            Assert.IsFalse(EnviosAgenciasController.PuedeVerAvisosRetraso(null));
        }
    }
}
