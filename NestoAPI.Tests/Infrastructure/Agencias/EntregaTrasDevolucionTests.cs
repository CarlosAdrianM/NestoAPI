using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Mail;
using System.Threading.Tasks;
using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Infraestructure;
using NestoAPI.Infraestructure.Agencias;
using NestoAPI.Infraestructure.Notificaciones;
using NestoAPI.Models;

namespace NestoAPI.Tests.Infrastructure.Agencias
{
    /// <summary>
    /// Circuito de devoluciones, punto 4 (Carlos 02/12/26): se apuntó «Abonar» (o se solicitó la devolución a origen) y la agencia acaba
    /// ENTREGANDO el paquete.
    /// </summary>
    [TestClass]
    public class EntregaTrasDevolucionTests
    {
        private const int ENVIO = 251300;
        private static readonly DateTime AHORA = new DateTime(2026, 12, 5, 11, 0, 0);

        private sealed class Montaje
        {
            public AbonosEnvioTests.RepoDecisionesFalso Decisiones { get; } = new AbonosEnvioTests.RepoDecisionesFalso();
            public AbonosEnvioTests.RepoAbonosFalso Abonos { get; } = new AbonosEnvioTests.RepoAbonosFalso();
            public EnviosVuelvenTests.RepoVuelvenFalso Marcas { get; } = new EnviosVuelvenTests.RepoVuelvenFalso();
            public IAvisosEntregaTrasDevolucion Avisos { get; } = A.Fake<IAvisosEntregaTrasDevolucion>();
            public IDatosReenviosEnvio Datos { get; } = A.Fake<IDatosReenviosEnvio>();
            public EnviosAgencia Origen { get; } = new EnviosAgencia { Numero = ENVIO, Empresa = "1", Pedido = 925137, Estado = Constantes.Agencias.ESTADO_ENTREGADO };

            public Montaje()
            {
                A.CallTo(() => Datos.Reenvios).Returns(Decisiones);
            }

            public ReenvioEntregadoPorLaAgencia Servicio(bool conAbonos = true)
                => new ReenvioEntregadoPorLaAgencia(Datos, null, conAbonos ? Abonos : null, Marcas, Avisos, () => AHORA);
        }

        [TestMethod]
        public async Task Abonar_SinAbono_PasaAEntregado_QuitaLaMarcaYAvisaAQuienDecidioYQuienMarco()
        {
            var m = new Montaje();
            m.Decisiones.Filas[ENVIO] = new RegistroReenvioEnvio { EnvioOrigen = ENVIO, Decision = DecisionesReenvio.ABONAR, Usuario = @"NUEVAVISION\Jesus" };
            m.Marcas.Filas[ENVIO] = new RegistroVuelve { Envio = ENVIO, Usuario = "Aida", Fecha = AHORA.AddDays(-3) };

            ResultadoReenvioEntregado r = await m.Servicio().ResolverAsync(m.Origen);

            Assert.AreEqual(ResultadoReenvioEntregado.NoHayQueAbonar, r);
            Assert.AreEqual(DecisionesReenvio.ENTREGADO_POR_LA_AGENCIA, m.Decisiones.Filas[ENVIO].Decision);
            StringAssert.Contains(m.Decisiones.Historia.Single().Observaciones, "estaba para abonar y ya no hay que abonarlo");
            Assert.IsFalse(m.Marcas.Filas.ContainsKey(ENVIO), "Se quita la marca «vuelve»");
            Assert.AreEqual(ReenvioEntregadoPorLaAgencia.USUARIO, m.Marcas.UsuarioDesmarca);
            A.CallTo(() => m.Avisos.AvisarPersonasAsync(
                A<IEnumerable<string>>.That.Matches(u => u.SequenceEqual(new[] { @"NUEVAVISION\Jesus", "Aida" })),
                A<NotificacionPushDTO>.That.Matches(n => n.Cuerpo == "El envío 251300 se dio por devuelto para abonar, pero la agencia lo ha ENTREGADO el 05/12: no hay que abonarlo.")))
                .MustHaveHappenedOnceExactly();
            A.CallTo(() => m.Avisos.AvisarAdministracionAsync(A<EnviosAgencia>._, A<NotificacionPushDTO>._, A<MailMessage>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task Abonar_YaAbonado_SeQuedaConSuAbono_YAvisoUrgenteAAdministracion()
        {
            var m = new Montaje();
            m.Decisiones.Filas[ENVIO] = new RegistroReenvioEnvio { EnvioOrigen = ENVIO, Decision = DecisionesReenvio.ABONAR, Usuario = "Jesus" };
            m.Abonos.Filas.Add(new RegistroAbonoEnvio { Envio = ENVIO, Tipo = TiposAbonoEnvio.CIRCUITO, FacturaAbono = "RV26/00012", PedidoAbono = 932100 });

            ResultadoReenvioEntregado r = await m.Servicio().ResolverAsync(m.Origen);

            Assert.AreEqual(ResultadoReenvioEntregado.AbonadoYEntregado, r);
            Assert.AreEqual(DecisionesReenvio.ABONAR, m.Decisiones.Filas[ENVIO].Decision);
            A.CallTo(() => m.Avisos.AvisarAdministracionAsync(m.Origen,
                A<NotificacionPushDTO>.That.Matches(n => n.Titulo.StartsWith("URGENTE") && n.Cuerpo.Contains("ya se había abonado con la factura RV26/00012")
                    && n.Cuerpo.Contains("ENTREGADO el 05/12: revise si hay que volver a facturarlo")),
                A<MailMessage>.That.Matches(c => c.Priority == MailPriority.High && c.To.Single().Address == Constantes.Correos.CORREO_ADMON)))
                .MustHaveHappenedOnceExactly();
            A.CallTo(() => m.Avisos.AvisarPersonasAsync(A<IEnumerable<string>>._, A<NotificacionPushDTO>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task SinDecidirConLaMarca_SeApuntaEntregado_YSeQuitaLaMarca()
        {
            var m = new Montaje();
            m.Marcas.Filas[ENVIO] = new RegistroVuelve { Envio = ENVIO, Usuario = "Aida", Fecha = AHORA };

            ResultadoReenvioEntregado r = await m.Servicio().ResolverAsync(m.Origen);

            Assert.AreEqual(ResultadoReenvioEntregado.NoHayQueAbonar, r);
            Assert.AreEqual(DecisionesReenvio.ENTREGADO_POR_LA_AGENCIA, m.Decisiones.Filas[ENVIO].Decision);
            Assert.IsFalse(m.Marcas.Filas.ContainsKey(ENVIO));
            A.CallTo(() => m.Avisos.AvisarPersonasAsync(A<IEnumerable<string>>.That.Matches(u => u.Single() == "Aida"),
                A<NotificacionPushDTO>.That.Matches(n => n.Cuerpo.Contains("ya no vuelve")))).MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public async Task SinDecidirNiMarca_NoHaceNada()
        {
            var m = new Montaje();
            Assert.AreEqual(ResultadoReenvioEntregado.SinReenvio, await m.Servicio().ResolverAsync(m.Origen));
            A.CallTo(() => m.Avisos.AvisarPersonasAsync(A<IEnumerable<string>>._, A<NotificacionPushDTO>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task SinElScript_NoTocaLaDecision_PeroQuitaLaMarcaYAvisa()
        {
            var m = new Montaje();
            m.Decisiones.Filas[ENVIO] = new RegistroReenvioEnvio { EnvioOrigen = ENVIO, Decision = DecisionesReenvio.ABONAR, Usuario = "Jesus" };
            m.Marcas.Filas[ENVIO] = new RegistroVuelve { Envio = ENVIO, Usuario = "Aida" };

            ResultadoReenvioEntregado r = await m.Servicio(conAbonos: false).ResolverAsync(m.Origen);

            Assert.AreEqual(ResultadoReenvioEntregado.NoHayQueAbonar, r);
            Assert.AreEqual(DecisionesReenvio.ABONAR, m.Decisiones.Filas[ENVIO].Decision, "Sin el CHECK nuevo, EntregadoPorLaAgencia sin reenvío anulado no cabe");
            Assert.IsFalse(m.Marcas.Filas.ContainsKey(ENVIO));
            A.CallTo(() => m.Avisos.AvisarPersonasAsync(A<IEnumerable<string>>._, A<NotificacionPushDTO>._)).MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public async Task UnaPersonaQueLoCierra_NoEsLaAgencia_NoHaceNada()
        {
            var m = new Montaje();
            m.Decisiones.Filas[ENVIO] = new RegistroReenvioEnvio { EnvioOrigen = ENVIO, Decision = DecisionesReenvio.ABONAR, Usuario = "Jesus" };

            Assert.AreEqual(ResultadoReenvioEntregado.SinReenvio, await m.Servicio().ResolverAsync(m.Origen, @"NUEVAVISION\Alfredo", "Se dio por cerrado"));
            m.Origen.Estado = Constantes.Agencias.ESTADO_CERRADO_A_MANO;
            Assert.AreEqual(ResultadoReenvioEntregado.SinReenvio, await m.Servicio().ResolverAsync(m.Origen));
            Assert.AreEqual(DecisionesReenvio.ABONAR, m.Decisiones.Filas[ENVIO].Decision);
        }

        [TestMethod]
        public async Task SiFallaUnPaso_SigueConLosDemas_YNuncaLanza()
        {
            var m = new Montaje();
            m.Decisiones.Filas[ENVIO] = new RegistroReenvioEnvio { EnvioOrigen = ENVIO, Decision = DecisionesReenvio.ABONAR, Usuario = "Jesus" };
            var abonosQueFallan = A.Fake<IRepositorioAbonosEnvio>();
            A.CallTo(() => abonosQueFallan.TablaDisponible()).Returns(true);
            A.CallTo(() => abonosQueFallan.LeerAsync(A<int>._)).Throws(new InvalidOperationException("sin BD"));
            var servicio = new ReenvioEntregadoPorLaAgencia(m.Datos, null, abonosQueFallan, m.Marcas, m.Avisos, () => AHORA);

            ResultadoReenvioEntregado r = await servicio.ResolverAsync(m.Origen);

            Assert.AreEqual(ResultadoReenvioEntregado.NoHayQueAbonar, r);
            A.CallTo(() => m.Avisos.AvisarPersonasAsync(A<IEnumerable<string>>._, A<NotificacionPushDTO>._)).MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public async Task ElReenviarDeSiempre_NoCambia()
        {
            var m = new Montaje();
            m.Decisiones.Filas[ENVIO] = new RegistroReenvioEnvio { EnvioOrigen = ENVIO, Decision = DecisionesReenvio.REENVIAR, EnvioNuevo = 300000, Usuario = "Jesus" };
            m.Decisiones.Envios[300000] = new EnviosAgencia { Numero = 300000, Estado = Constantes.Agencias.ESTADO_EN_CURSO };
            A.CallTo(() => m.Datos.LeerEnvioAsync(300000)).Returns(Task.FromResult(m.Decisiones.Envios[300000]));

            ResultadoReenvioEntregado r = await m.Servicio().ResolverAsync(m.Origen);

            Assert.AreEqual(ResultadoReenvioEntregado.ReenvioAnulado, r, "En curso (< tramitado) se sigue anulando al entregar, como siempre");
            Assert.AreEqual(DecisionesReenvio.ENTREGADO_POR_LA_AGENCIA, m.Decisiones.Filas[ENVIO].Decision);
            A.CallTo(() => m.Avisos.AvisarPersonasAsync(A<IEnumerable<string>>._, A<NotificacionPushDTO>._)).MustNotHaveHappened();
        }

        // ===== Los avisos =====

        [TestMethod]
        public async Task Avisos_CampanaYPushACadaPersonaSinRepetir_YAdministracion()
        {
            var push = A.Fake<IServicioNotificacionesPush>();
            var correo = A.Fake<IServicioCorreoElectronico>();
            var avisos = new AvisosEntregaTrasDevolucion(() => push, () => correo, grupo => new List<string> { "Laura", @"NUEVAVISION\Aida", "(nadie)" });
            var n = new NotificacionPushDTO { Titulo = "t", Cuerpo = "c" };

            await avisos.AvisarPersonasAsync(new[] { @"NUEVAVISION\Jesus", "jesus", "Aida", ReenvioEntregadoPorLaAgencia.USUARIO }, n);

            A.CallTo(() => push.GuardarEnBuzonDeUsuario(@"NUEVAVISION\Jesus", Constantes.Aplicaciones.NESTO, n)).MustHaveHappenedOnceExactly();
            A.CallTo(() => push.GuardarEnBuzonDeUsuario(@"NUEVAVISION\Aida", Constantes.Aplicaciones.NESTO, n)).MustHaveHappenedOnceExactly();
            A.CallTo(() => push.EnviarAUsuario("Jesus", Constantes.Aplicaciones.NESTO_APP, n)).MustHaveHappenedOnceExactly();
            A.CallTo(() => push.GuardarEnBuzonDeUsuario(A<string>._, A<string>._, A<NotificacionPushDTO>._)).MustHaveHappenedTwiceExactly();

            var mail = new MailMessage();
            await avisos.AvisarAdministracionAsync(new EnviosAgencia { Numero = ENVIO }, n, mail);
            A.CallTo(() => correo.EnviarCorreoSMTP(mail)).MustHaveHappenedOnceExactly();
            A.CallTo(() => push.GuardarEnBuzonDeUsuario(@"NUEVAVISION\Laura", Constantes.Aplicaciones.NESTO, n)).MustHaveHappenedOnceExactly();
        }
    }
}
