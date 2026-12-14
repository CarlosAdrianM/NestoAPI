using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
using System.Web.Http;
using System.Web.Http.Results;
using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Controllers;
using NestoAPI.Infraestructure.Agencias;
using NestoAPI.Models;
using NestoAPI.Models.Agencias;

namespace NestoAPI.Tests.Infrastructure.Agencias
{
    /// <summary>
    /// Circuito de devoluciones, punto 6 (Carlos 02/12/26): al leer la caja de un envío «para volver a enviar», la etiqueta del reenvío sale
    /// sola (POST …/HaVuelto con imprimirEtiqueta=true), por el mismo núcleo que la etiqueta del packing; y QueHacer en la respuesta.
    /// </summary>
    [TestClass]
    public class EtiquetaReenvioHaVueltoTests
    {
        private const int ORIGEN = 250875;
        private const int NUEVO = 250950;

        // ===== QueHacer y el mensaje =====

        [DataTestMethod]
        [DataRow(DecisionesReenvio.ABONAR, DecisionesReenvio.ABONAR)]
        [DataRow(DecisionesReenvio.REENVIAR, DecisionesReenvio.REENVIAR)]
        [DataRow(DecisionesReenvio.SIN_DECIDIR, DecisionesReenvio.SIN_DECIDIR)]
        [DataRow(DecisionesReenvio.ENTREGADO_POR_LA_AGENCIA, DecisionesReenvio.SIN_DECIDIR)]
        [DataRow(null, DecisionesReenvio.SIN_DECIDIR)]
        public void QueHacer(string decision, string esperado) => Assert.AreEqual(esperado, ReglasHaVuelto.QueHacer(decision));

        private static EnvioHaVueltoDTO Reenvio() => new EnvioHaVueltoDTO
        {
            Envio = ORIGEN,
            NombreAgencia = "CTT",
            Cliente = "15191",
            Contacto = "0",
            Decision = DecisionesReenvio.REENVIAR,
            QueHacer = DecisionesReenvio.REENVIAR,
            EnvioNuevo = NUEVO,
            EstadoEnvioNuevo = Constantes.Agencias.ESTADO_PENDIENTE,
            ReenvioEsperando = true,
            FechaHaVuelto = new DateTime(2026, 12, 2, 9, 0, 0)
        };

        [TestMethod]
        public void Mensaje_ConLaEtiquetaImpresa_SinElla_YAbonar()
        {
            EnvioHaVueltoDTO d = Reenvio();
            StringAssert.Contains(ReglasHaVuelto.Mensaje(d), "Ya se puede imprimir la etiqueta del envío 250950 (su reenvío).", "Como siempre si no se pide");

            d.EtiquetaImpresa = true;
            d.Impresora = "Zebra Algete";
            StringAssert.Contains(ReglasHaVuelto.Mensaje(d), "Etiqueta de su reenvío 250950 impresa en Zebra Algete: péguela en la caja.");

            d.EtiquetaImpresa = false;
            d.MotivoSinEtiqueta = "La etiqueta de GLS se imprime desde Nesto.";
            StringAssert.Contains(ReglasHaVuelto.Mensaje(d), "No ha salido sola: La etiqueta de GLS se imprime desde Nesto.");

            StringAssert.Contains(ReglasHaVuelto.Mensaje(new EnvioHaVueltoDTO { Envio = ORIGEN, Decision = DecisionesReenvio.ABONAR }),
                "abónelo escaneando lo que ha vuelto");
        }

        [TestMethod]
        public async Task Servicio_TraeQueHacer()
        {
            var datos = A.Fake<IDatosEnviosHaVuelto>();
            var haVuelto = A.Fake<IRepositorioEnviosHaVuelto>();
            var decisiones = new AbonosEnvioTests.RepoDecisionesFalso();
            decisiones.Filas[ORIGEN] = new RegistroReenvioEnvio { EnvioOrigen = ORIGEN, Decision = DecisionesReenvio.ABONAR };
            A.CallTo(() => datos.HaVuelto).Returns(haVuelto);
            A.CallTo(() => datos.Reenvios).Returns(decisiones);
            A.CallTo(() => haVuelto.TablaDisponible()).Returns(true);
            A.CallTo(() => haVuelto.LeerAsync(ORIGEN)).Returns(Task.FromResult(new RegistroHaVuelto { Envio = ORIGEN, Fecha = DateTime.Today }));
            A.CallTo(() => datos.LeerEnvioAsync(ORIGEN)).Returns(Task.FromResult(new EnviosAgencia { Numero = ORIGEN, Estado = Constantes.Agencias.ESTADO_DEVUELTO }));

            ResultadoHaVuelto r = await new ServicioEnviosHaVuelto(datos, null).MarcarAsync(ORIGEN, ComoHaVuelto.YA_ESTA_AQUI, null, "Andre");

            Assert.AreEqual(DecisionesReenvio.ABONAR, r.Envio.QueHacer);
        }

        // ===== El núcleo de la etiqueta (el del packing) =====

        [TestMethod]
        public async Task Nucleo_CttSinAlbaran_TramitaEImprime()
        {
            var pasos = A.Fake<IPasosEtiquetaPacking>();
            A.CallTo(() => pasos.Tramitar(NUEVO)).Returns(Task.FromResult(PasoEtiquetaAgencia.Bien("CTT123", 2)));
            A.CallTo(() => pasos.Imprimir(NUEVO, "Zebra")).Returns(Task.FromResult(PasoEtiquetaAgencia.Bien(null, 2, "Zebra")));
            var etiqueta = new EtiquetaPackingDTO { Envio = NUEVO, EnvioNuevo = true };

            PasosEtiquetaHechos hechos = await ServicioEtiquetaPacking.TramitarEImprimirAsync(pasos,
                new EnviosAgencia { Numero = NUEVO, Agencia = Constantes.Agencias.AGENCIA_CTT }, "Zebra", false, etiqueta);

            Assert.AreEqual(ResultadoPasosEtiqueta.Impresa, hechos.Resultado);
            Assert.AreEqual("CTT123", etiqueta.CodigoBarras);
            Assert.AreEqual(2, etiqueta.Bultos);
            Assert.IsTrue(etiqueta.Impresa);
            Assert.AreEqual("Zebra", etiqueta.Impresora);
        }

        [TestMethod]
        public async Task Nucleo_GlsSinElInterruptor_EnNesto_SinTocarNada()
        {
            var pasos = A.Fake<IPasosEtiquetaPacking>();
            var etiqueta = new EtiquetaPackingDTO { Envio = NUEVO };

            PasosEtiquetaHechos hechos = await ServicioEtiquetaPacking.TramitarEImprimirAsync(pasos,
                new EnviosAgencia { Numero = NUEVO, Agencia = Constantes.Agencias.AGENCIA_GLS }, null, false, etiqueta);

            Assert.AreEqual(ResultadoPasosEtiqueta.EnNesto, hechos.Resultado);
            Assert.IsTrue(etiqueta.EtiquetaEnNesto);
            A.CallTo(() => pasos.Tramitar(A<int>._)).MustNotHaveHappened();
            A.CallTo(() => pasos.Imprimir(A<int>._, A<string>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task Nucleo_FallaLaImpresora_ImprimirFallidoConSuMotivo()
        {
            var pasos = A.Fake<IPasosEtiquetaPacking>();
            A.CallTo(() => pasos.Tramitar(NUEVO)).Returns(Task.FromResult(PasoEtiquetaAgencia.Bien("CTT123", 1)));
            A.CallTo(() => pasos.Imprimir(NUEVO, null)).Returns(Task.FromResult(PasoEtiquetaAgencia.Mal(HttpStatusCode.BadGateway, "La impresora no responde")));

            PasosEtiquetaHechos hechos = await ServicioEtiquetaPacking.TramitarEImprimirAsync(pasos,
                new EnviosAgencia { Numero = NUEVO, Agencia = Constantes.Agencias.AGENCIA_CTT }, null, false, new EtiquetaPackingDTO { EnvioNuevo = true });

            Assert.AreEqual(ResultadoPasosEtiqueta.ImprimirFallido, hechos.Resultado);
            Assert.AreEqual("La impresora no responde.", ServicioEtiquetaPacking.Motivo(hechos.Fallo));
        }

        // ===== El controlador =====

        private static EnviosAgenciasController Controlador(EnvioHaVueltoDTO dto, int agencia, List<(int Envio, string Impresora)> impresas,
            Func<EnviosAgencia, string, Task<(ResultadoPasosEtiqueta, string, string)>> imprimir = null)
        {
            var servicio = A.Fake<IServicioEnviosHaVuelto>();
            A.CallTo(() => servicio.MarcarAsync(ORIGEN, A<string>._, A<string>._, A<string>._)).ReturnsLazily(() => Task.FromResult(ResultadoHaVuelto.Correcto(dto)));
            A.CallTo(() => servicio.MarcarPorLecturaAsync(A<string>._, A<string>._)).ReturnsLazily(() => Task.FromResult(ResultadoHaVuelto.Correcto(dto)));
            var controller = new EnviosAgenciasController(A.Fake<NVEntities>())
            {
                ServicioHaVuelto = servicio,
                User = AbonosEnvioTests.Usuario("Andre", Constantes.GruposSeguridad.ALMACEN),
                GlsTramitarPorApi = () => false,
                LeerEnvioReenvio = n => Task.FromResult(new EnviosAgencia { Numero = n, Agencia = agencia, Bultos = 2, Estado = Constantes.Agencias.ESTADO_PENDIENTE }),
                NombreAgenciaReenvio = e => Task.FromResult(e.Agencia == Constantes.Agencias.AGENCIA_GLS ? "GLS" : "CTT"),
                ImprimirEtiquetaReenvio = imprimir ?? ((e, impresora) =>
                {
                    impresas.Add((e.Numero, impresora));
                    return Task.FromResult((ResultadoPasosEtiqueta.Impresa, (string)null, impresora ?? "Zebra del usuario"));
                }),
                Request = new HttpRequestMessage(),
                Configuration = new HttpConfiguration()
            };
            return controller;
        }

        [TestMethod]
        public async Task HaVuelto_ConImprimirEtiqueta_LaImprimeYLoDice()
        {
            var impresas = new List<(int, string)>();
            EnvioHaVueltoDTO dto = Reenvio();

            IHttpActionResult r = await Controlador(dto, Constantes.Agencias.AGENCIA_CTT, impresas).HaVuelto(ORIGEN, imprimirEtiqueta: true, impresora: " Zebra 2 ");

            EnvioHaVueltoDTO respuesta = ((OkNegotiatedContentResult<EnvioHaVueltoDTO>)r).Content;
            CollectionAssert.AreEqual(new List<(int, string)> { (NUEVO, "Zebra 2") }, impresas);
            Assert.IsTrue(respuesta.EtiquetaImpresa);
            Assert.AreEqual("Zebra 2", respuesta.Impresora);
            Assert.IsNull(respuesta.MotivoSinEtiqueta);
            Assert.IsNull(respuesta.ReenvioPendienteDeEtiqueta, "Ya no espera etiqueta");
            Assert.AreEqual(DecisionesReenvio.REENVIAR, respuesta.QueHacer);
            StringAssert.Contains(respuesta.Mensaje, "Etiqueta de su reenvío 250950 impresa en Zebra 2");
        }

        // Incidencia 1680 (Alfredo, 14/12/26): con GLS no sale pegatina al volver la caja, aunque se pida y con el interruptor encendido.
        [TestMethod]
        public async Task Incidencia1680_HaVuelto_ReenvioDeGls_AunquePidaLaEtiqueta_NoLaImprime()
        {
            var impresas = new List<(int, string)>();
            EnviosAgenciasController controller = Controlador(Reenvio(), Constantes.Agencias.AGENCIA_GLS, impresas);
            controller.GlsTramitarPorApi = () => true;

            IHttpActionResult r = await controller.HaVuelto(ORIGEN, imprimirEtiqueta: true);

            EnvioHaVueltoDTO respuesta = ((OkNegotiatedContentResult<EnvioHaVueltoDTO>)r).Content;
            Assert.AreEqual(0, impresas.Count, "Con GLS no se imprime nada al volver la caja");
            Assert.IsFalse(respuesta.EtiquetaImpresa);
            Assert.AreEqual(EnviosAgenciasController.MOTIVO_GLS_SIN_ETIQUETA_AL_VOLVER, respuesta.MotivoSinEtiqueta);
            Assert.IsNotNull(respuesta.ReenvioPendienteDeEtiqueta, "El reenvío sigue esperando su etiqueta");
            Assert.AreEqual(NUEVO, respuesta.ReenvioPendienteDeEtiqueta.Envio);
            StringAssert.Contains(respuesta.Mensaje, "con GLS la etiqueta sale al tramitar el envío");
        }

        [TestMethod]
        public async Task HaVuelto_SinPedirla_NoImprime_PeroTraeLoQueHaceFalta()
        {
            var impresas = new List<(int, string)>();

            IHttpActionResult r = await Controlador(Reenvio(), Constantes.Agencias.AGENCIA_CTT, impresas).HaVuelto(ORIGEN);

            EnvioHaVueltoDTO respuesta = ((OkNegotiatedContentResult<EnvioHaVueltoDTO>)r).Content;
            Assert.AreEqual(0, impresas.Count);
            Assert.IsFalse(respuesta.EtiquetaImpresa);
            Assert.IsNull(respuesta.MotivoSinEtiqueta);
            ReenvioPendienteDeEtiquetaDTO pendiente = respuesta.ReenvioPendienteDeEtiqueta;
            Assert.AreEqual(NUEVO, pendiente.Envio);
            Assert.AreEqual(Constantes.Agencias.AGENCIA_CTT, pendiente.Agencia);
            Assert.AreEqual("CTT", pendiente.NombreAgencia);
            Assert.AreEqual((short)2, pendiente.Bultos);
            Assert.IsFalse(pendiente.EtiquetaEnNesto);
        }

        [TestMethod]
        public async Task HaVueltoPorLectura_GlsSinInterruptor_EnNesto_ConMotivoYSinDeshacerNada()
        {
            var impresas = new List<(int, string)>();
            Func<EnviosAgencia, string, Task<(ResultadoPasosEtiqueta, string, string)>> enNesto =
                (e, i) => Task.FromResult((ResultadoPasosEtiqueta.EnNesto, "La etiqueta de GLS se imprime desde Nesto (Agencias › Pendientes, envío 250950).", (string)null));

            IHttpActionResult r = await Controlador(Reenvio(), Constantes.Agencias.AGENCIA_GLS, impresas, enNesto)
                .HaVueltoPorLectura(new LecturaHaVueltoDTO { Codigo = "61083520250875001", ImprimirEtiqueta = true });

            EnvioHaVueltoDTO respuesta = ((OkNegotiatedContentResult<EnvioHaVueltoDTO>)r).Content;
            Assert.IsFalse(respuesta.EtiquetaImpresa);
            // Incidencia 1680 (14/12/26): con GLS ya no se llega al camino de impresión; el motivo es el de GLS, con o sin interruptor.
            Assert.AreEqual(EnviosAgenciasController.MOTIVO_GLS_SIN_ETIQUETA_AL_VOLVER, respuesta.MotivoSinEtiqueta);
            Assert.IsTrue(respuesta.ReenvioPendienteDeEtiqueta.EtiquetaEnNesto);
        }

        [TestMethod]
        public async Task HaVuelto_SiLaEtiquetaRevienta_200ConMotivoYElmah()
        {
            var registrados = new List<Exception>();
            EnviosAgenciasController controller = Controlador(Reenvio(), Constantes.Agencias.AGENCIA_CTT, new List<(int, string)>(),
                (e, i) => throw new InvalidOperationException("sin conexión con CTT"));
            controller.RegistrarEnElmah = registrados.Add;

            IHttpActionResult r = await controller.HaVuelto(ORIGEN, imprimirEtiqueta: true);

            EnvioHaVueltoDTO respuesta = ((OkNegotiatedContentResult<EnvioHaVueltoDTO>)r).Content;
            StringAssert.Contains(respuesta.MotivoSinEtiqueta, "sin conexión con CTT");
            Assert.AreEqual(1, registrados.Count);
        }

        [TestMethod]
        public async Task HaVuelto_SinReenvioEsperando_NiLeeNiImprime()
        {
            var impresas = new List<(int, string)>();
            var abonar = new EnvioHaVueltoDTO { Envio = ORIGEN, Decision = DecisionesReenvio.ABONAR, QueHacer = DecisionesReenvio.ABONAR, Mensaje = "m" };

            IHttpActionResult r = await Controlador(abonar, Constantes.Agencias.AGENCIA_CTT, impresas).HaVuelto(ORIGEN, imprimirEtiqueta: true);

            EnvioHaVueltoDTO respuesta = ((OkNegotiatedContentResult<EnvioHaVueltoDTO>)r).Content;
            Assert.AreEqual(0, impresas.Count);
            Assert.IsNull(respuesta.ReenvioPendienteDeEtiqueta);
            Assert.AreEqual("m", respuesta.Mensaje, "Sin reenvío esperando, el mensaje del servicio tal cual");
        }
    }
}
