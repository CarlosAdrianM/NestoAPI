using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Controllers;
using NestoAPI.Infraestructure.Agencias;
using NestoAPI.Infraestructure.Agencias.RepartoPropio;
using NestoAPI.Models;
using NestoAPI.Tests.Helpers;
using System;
using System.Collections.Generic;
using System.Data.Entity;
using System.Data.Entity.Infrastructure;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Claims;
using System.Threading.Tasks;
using System.Web.Http;
using System.Web.Http.Results;

namespace NestoAPI.Tests.Controllers
{
    /// <summary>
    /// Novedades 1162 (Alfredo, 10/11/26, pedido 930294): el envío 250772 del reparto propio quedó Tramitado al imprimir la
    /// etiqueta con un reembolso de 53 € que no tocaba. No se podía ni modificar ni anular, y al crear otro (250782, registrando
    /// un pendiente nuevo) el repartidor vio dos paradas.
    /// <list type="bullet">
    /// <item>POST Anular: en la 14 también el Tramitado sin empezar a repartir → etiqueta pendiente, con su historia y aviso a las PDA.</item>
    /// <item>PUT que registra un pendiente de la 14: la regla de #847 (409 con el envío que ya tiene el pedido).</item>
    /// </list>
    /// </summary>
    [TestClass]
    public class AnularEnvioRepartoPropioTests
    {
        private static readonly DateTime HOY = new DateTime(2026, 11, 10);
        private const int PEDIDO = 930294;

        private NVEntities db;
        private readonly List<EnviosAgencia> envios = new List<EnviosAgencia>();
        private readonly List<EnvioHistoria> historia = new List<EnvioHistoria>();
        private IFabricaAgenciasRemotas fabrica;
        private IAgenciaRemota remotaInnovatrans;
        private IDatosAnulacionEnvioRepartoPropio datosAnulacion;
        private DatosAnulacionEnvioRepartoPropio datosLeidos;
        private List<string> avisosReparto;
        private ControladorSinEntry controller;

        /// <summary>db.Entry no es fakeable: se apunta qué envío marcaría el PUT como modificado.</summary>
        private class ControladorSinEntry : EnviosAgenciasController
        {
            public ControladorSinEntry(NVEntities db, IFabricaAgenciasRemotas fabrica) : base(db, fabrica) { }
            public List<EnviosAgencia> Marcados { get; } = new List<EnviosAgencia>();
            internal override void MarcarEnvioModificado(EnviosAgencia enviosAgencia) => Marcados.Add(enviosAgencia);
        }

        [TestInitialize]
        public void Setup()
        {
            envios.Clear();
            historia.Clear();
            db = A.Fake<NVEntities>();
            DbSet<EnviosAgencia> fakeEnvios = FakeDbSet(envios);
            A.CallTo(() => fakeEnvios.AsNoTracking()).Returns(fakeEnvios);
            A.CallTo(() => fakeEnvios.FindAsync(A<object[]>._))
                .ReturnsLazily((object[] claves) => Task.FromResult(envios.FirstOrDefault(e => e.Numero == (int)claves[0])));
            A.CallTo(() => db.EnviosAgencias).Returns(fakeEnvios);
            DbSet<EnvioHistoria> fakeHistoria = A.Fake<DbSet<EnvioHistoria>>();
            A.CallTo(() => fakeHistoria.Add(A<EnvioHistoria>.Ignored)).Invokes((EnvioHistoria h) => historia.Add(h)).ReturnsLazily((EnvioHistoria h) => h);
            A.CallTo(() => db.EnviosHistorias).Returns(fakeHistoria);
            A.CallTo(() => db.AgenciasLlamadasWeb).Returns(A.Fake<DbSet<AgenciaLlamadaWeb>>());
            A.CallTo(() => db.SaveChangesAsync()).Returns(Task.FromResult(1));

            remotaInnovatrans = A.Fake<IAgenciaRemota>();
            A.CallTo(() => remotaInnovatrans.Intercambios).Returns(new List<IntercambioRemoto>());
            A.CallTo(() => remotaInnovatrans.AnularAsync(A<string>._)).Returns(Task.FromResult(new ResultadoOperacionRemota { Exito = true }));
            fabrica = A.Fake<IFabricaAgenciasRemotas>();
            A.CallTo(() => fabrica.CrearAnulacion(Constantes.Agencias.AGENCIA_REPARTO_PROPIO))
                .Returns(new AgenciaRemotaRepartoPropio(n => Task.FromResult(envios.FirstOrDefault(e => e.Numero == n)), () => HOY));
            A.CallTo(() => fabrica.CrearAnulacion(Constantes.Agencias.AGENCIA_INNOVATRANS)).Returns(remotaInnovatrans);

            datosLeidos = new DatosAnulacionEnvioRepartoPropio();
            datosAnulacion = A.Fake<IDatosAnulacionEnvioRepartoPropio>();
            A.CallTo(() => datosAnulacion.Leer(A<EnviosAgencia>._)).ReturnsLazily(() => Task.FromResult(datosLeidos));
            avisosReparto = new List<string>();

            controller = new ControladorSinEntry(db, fabrica)
            {
                Request = new HttpRequestMessage { RequestUri = new Uri("http://localhost/api/EnviosAgencias/250772/Anular") },
                User = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim(ClaimTypes.Name, "NUEVAVISION\\Alfredo") }, "Test")),
                MotivoPedidoRetenido = (e, p, rp) => Task.FromResult<string>(null),
                HoyRepartoPropio = () => HOY,
                DatosAnulacionRepartoPropio = datosAnulacion,
                AvisarRepartoCambiado = usuario => avisosReparto.Add(usuario)
            };
            controller.Configuration = new HttpConfiguration();
        }

        private static DbSet<T> FakeDbSet<T>(List<T> datos) where T : class
        {
            DbSet<T> fakeSet = A.Fake<DbSet<T>>(o => o.Implements<IQueryable<T>>().Implements<IDbAsyncEnumerable<T>>());
            A.CallTo(() => ((IQueryable<T>)fakeSet).Provider).ReturnsLazily(() => new TestDbAsyncQueryProvider<T>(datos.AsQueryable().Provider));
            A.CallTo(() => ((IQueryable<T>)fakeSet).Expression).ReturnsLazily(() => datos.AsQueryable().Expression);
            A.CallTo(() => ((IQueryable<T>)fakeSet).ElementType).Returns(typeof(T));
            A.CallTo(() => ((IQueryable<T>)fakeSet).GetEnumerator()).ReturnsLazily(() => datos.GetEnumerator());
            A.CallTo(() => ((IDbAsyncEnumerable<T>)fakeSet).GetAsyncEnumerator()).ReturnsLazily(() => new TestDbAsyncEnumerator<T>(datos.GetEnumerator()));
            return fakeSet;
        }

        private static EnviosAgencia Envio(int numero, short estado, int agencia = Constantes.Agencias.AGENCIA_REPARTO_PROPIO,
            decimal reembolso = 53m, string codigoBarras = "") => new EnviosAgencia
            {
                Numero = numero,
                Empresa = "1  ",
                Cliente = "1179      ",
                Contacto = "0  ",
                Pedido = PEDIDO,
                Vendedor = "NV ",
                Agencia = agencia,
                Estado = estado,
                Fecha = HOY,
                FechaEntrega = HOY.AddDays(1),
                Servicio = 1,
                Horario = 0,
                Retorno = 0,
                Bultos = 1,
                Nombre = "CLIENTE",
                Direccion = "Calle Mayor 1",
                CodPostal = "28110",
                Poblacion = "ALGETE",
                Pais = 34,
                Reembolso = reembolso,
                FechaPagoReembolso = agencia == Constantes.Agencias.AGENCIA_REPARTO_PROPIO && reembolso != 0m ? HOY.AddDays(1) : (DateTime?)null,
                CodigoBarras = codigoBarras == "" ? (estado >= Constantes.Agencias.ESTADO_EN_CURSO ? "RP" + numero : null) : codigoBarras
            };

        private EnviosAgencia Con(EnviosAgencia envio)
        {
            envios.Add(envio);
            return envio;
        }

        // ---------------------------------------------------------------- Anular

        [TestMethod]
        public async Task Anular_RepartoPropioTramitadoSinRepartir_VuelveAPendienteConHistoriaYAvisaAlReparto()
        {
            EnviosAgencia envio = Con(Envio(250772, Constantes.Agencias.ESTADO_TRAMITADO));

            IHttpActionResult resultado = await controller.AnularEnvio(250772);

            Assert.IsInstanceOfType(resultado, typeof(OkNegotiatedContentResult<EnvioAgenciaDTO>));
            Assert.AreEqual((short)Constantes.Agencias.ESTADO_PENDIENTE, envio.Estado);
            Assert.AreEqual(string.Empty, envio.CodigoBarras, "sin albarán: al volver a imprimirlo se le da otra vez RP250772");
            Assert.AreEqual(53m, envio.Reembolso, "el reembolso no cambia: se corrige en Pendientes");
            Assert.IsNull(envio.FechaPagoReembolso, "se recalcula al registrarlo de nuevo (#778)");
            EnvioHistoria fila = historia.Single();
            Assert.AreEqual(250772, fila.NumeroEnvio);
            Assert.AreEqual("Estado", fila.Campo);
            Assert.AreEqual("1", fila.ValorAnterior);
            Assert.AreEqual(AnulacionEnvioRepartoPropio.OBSERVACIONES_HISTORIA, fila.Observaciones);
            Assert.AreEqual("NUEVAVISION\\Alfredo", fila.Usuario);
            A.CallTo(() => db.SaveChangesAsync()).MustHaveHappened();
            CollectionAssert.AreEqual(new[] { "NUEVAVISION\\Alfredo" }, avisosReparto);
        }

        [TestMethod]
        public async Task Anular_RepartoPropioTramitadoCargado_409ConElMotivoYNoToca()
        {
            EnviosAgencia envio = Con(Envio(250772, Constantes.Agencias.ESTADO_TRAMITADO));
            datosLeidos.Cargado = true;

            IHttpActionResult resultado = await controller.AnularEnvio(250772);

            var conflicto = resultado as NegotiatedContentResult<string>;
            Assert.IsNotNull(conflicto);
            Assert.AreEqual(HttpStatusCode.Conflict, conflicto.StatusCode);
            StringAssert.Contains(conflicto.Content, "El envío 250772 ya está cargado en la furgoneta: no se puede anular.");
            Assert.AreEqual(Constantes.Agencias.ESTADO_TRAMITADO, envio.Estado);
            Assert.AreEqual("RP250772", envio.CodigoBarras);
            Assert.AreEqual(0, historia.Count);
            Assert.AreEqual(0, avisosReparto.Count);
            A.CallTo(() => db.SaveChangesAsync()).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task Anular_RepartoPropioEntregado_409()
        {
            Con(Envio(250772, Constantes.Agencias.ESTADO_ENTREGADO));

            var conflicto = await controller.AnularEnvio(250772) as NegotiatedContentResult<string>;

            Assert.IsNotNull(conflicto);
            Assert.AreEqual(HttpStatusCode.Conflict, conflicto.StatusCode);
            StringAssert.Contains(conflicto.Content, "ya está entregado");
        }

        [TestMethod]
        public async Task Anular_RepartoPropioEnCurso_SigueFuncionandoSinAvisarAlReparto()
        {
            // El En curso (el Tramitar del cierre falló) no es parada todavía: se anula como antes.
            EnviosAgencia envio = Con(Envio(250772, (short)Constantes.Agencias.ESTADO_EN_CURSO));

            IHttpActionResult resultado = await controller.AnularEnvio(250772);

            Assert.IsInstanceOfType(resultado, typeof(OkNegotiatedContentResult<EnvioAgenciaDTO>));
            Assert.AreEqual((short)Constantes.Agencias.ESTADO_PENDIENTE, envio.Estado);
            Assert.AreEqual("0", historia.Single().ValorAnterior);
            Assert.AreEqual(0, avisosReparto.Count);
        }

        [TestMethod]
        public async Task Anular_RepartoPropioPendiente_400ComoSiempre()
        {
            Con(Envio(250772, (short)Constantes.Agencias.ESTADO_PENDIENTE));

            IHttpActionResult resultado = await controller.AnularEnvio(250772);

            Assert.IsInstanceOfType(resultado, typeof(BadRequestErrorMessageResult));
            A.CallTo(() => datosAnulacion.Leer(A<EnviosAgencia>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task Anular_OtraAgenciaTramitada_SigueExigiendoEnCurso()
        {
            EnviosAgencia envio = Con(Envio(250773, Constantes.Agencias.ESTADO_TRAMITADO, Constantes.Agencias.AGENCIA_INNOVATRANS,
                reembolso: 0m, codigoBarras: "6522393001"));

            IHttpActionResult resultado = await controller.AnularEnvio(250773);

            Assert.IsInstanceOfType(resultado, typeof(BadRequestErrorMessageResult));
            StringAssert.Contains(((BadRequestErrorMessageResult)resultado).Message, "Solo se puede anular un envío En curso");
            Assert.AreEqual(Constantes.Agencias.ESTADO_TRAMITADO, envio.Estado);
            A.CallTo(() => remotaInnovatrans.AnularAsync(A<string>._)).MustNotHaveHappened();
            A.CallTo(() => datosAnulacion.Leer(A<EnviosAgencia>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task Anular_OtraAgenciaEnCurso_ComoSiempreSinHistoriaNiAviso()
        {
            EnviosAgencia envio = Con(Envio(250774, (short)Constantes.Agencias.ESTADO_EN_CURSO, Constantes.Agencias.AGENCIA_INNOVATRANS,
                reembolso: 0m, codigoBarras: "6522393001"));

            IHttpActionResult resultado = await controller.AnularEnvio(250774);

            Assert.IsInstanceOfType(resultado, typeof(OkNegotiatedContentResult<EnvioAgenciaDTO>));
            Assert.AreEqual((short)Constantes.Agencias.ESTADO_PENDIENTE, envio.Estado);
            Assert.AreEqual(string.Empty, envio.CodigoBarras);
            Assert.AreEqual(0, historia.Count);
            Assert.AreEqual(0, avisosReparto.Count);
            A.CallTo(() => datosAnulacion.Leer(A<EnviosAgencia>._)).MustNotHaveHappened();
        }

        // ---------------------------------------------------------------- PUT que registra un pendiente (el hueco de #847)

        private static EnviosAgencia Registrando(EnviosAgencia pendiente)
        {
            // Lo que manda Nesto en «Insertar e Imprimir»: el pendiente con Estado En curso.
            EnviosAgencia enviado = Envio(pendiente.Numero, (short)Constantes.Agencias.ESTADO_EN_CURSO, pendiente.Agencia, pendiente.Reembolso, codigoBarras: null);
            enviado.FechaPagoReembolso = null;
            return enviado;
        }

        [TestMethod]
        public async Task Put_RegistrarPendienteConOtroEnvioDeHoyDelPedido_409ConEseEnvioYNoGuarda()
        {
            Con(Envio(250772, Constantes.Agencias.ESTADO_TRAMITADO));
            EnviosAgencia pendiente = Con(Envio(250782, (short)Constantes.Agencias.ESTADO_PENDIENTE, reembolso: 0m));
            pendiente.Reembolso = 10m; // con importe: no entra el recálculo de #785

            IHttpActionResult resultado = await controller.PutEnviosAgencia(250782, Registrando(pendiente));

            var conflicto = resultado as NegotiatedContentResult<EnvioRepartoPropioRepetidoDTO>;
            Assert.IsNotNull(conflicto, "el mismo 409 que el POST");
            Assert.AreEqual(HttpStatusCode.Conflict, conflicto.StatusCode);
            Assert.AreEqual(EnvioRepartoPropioRepetido.CODIGO, conflicto.Content.Codigo);
            Assert.AreEqual(250772, conflicto.Content.Envio);
            Assert.AreEqual("RP250772", conflicto.Content.CodigoBarras);
            Assert.AreEqual(0, controller.Marcados.Count);
            A.CallTo(() => db.SaveChangesAsync()).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task Put_RegistrarPendienteSinOtroEnvio_SeGuarda()
        {
            EnviosAgencia pendiente = Con(Envio(250782, (short)Constantes.Agencias.ESTADO_PENDIENTE, reembolso: 10m));

            IHttpActionResult resultado = await controller.PutEnviosAgencia(250782, Registrando(pendiente));

            Assert.IsNotInstanceOfType(resultado, typeof(NegotiatedContentResult<EnvioRepartoPropioRepetidoDTO>));
            Assert.AreEqual(250782, controller.Marcados.Single().Numero);
            Assert.AreEqual(0, avisosReparto.Count, "En curso todavía no es parada");
        }

        // ---------------------------------------------------------------- NestoAPI#881: el PUT de una parada avisa a las PDA

        [TestMethod]
        public async Task Put_TramitadoDelRepartoPropioQueCambiaDeDia_AvisaAlReparto()
        {
            Con(Envio(250772, Constantes.Agencias.ESTADO_TRAMITADO));
            EnviosAgencia enviado = Envio(250772, Constantes.Agencias.ESTADO_TRAMITADO);
            enviado.FechaEntrega = HOY.AddDays(3);

            _ = await controller.PutEnviosAgencia(250772, enviado);

            Assert.AreEqual(1, controller.Marcados.Count);
            CollectionAssert.AreEqual(new[] { "NUEVAVISION\\Alfredo" }, avisosReparto);
        }

        [TestMethod]
        public async Task Put_TramitadoDelRepartoPropioSinCambiarDiaReembolsoNiBultos_NoAvisa()
        {
            Con(Envio(250772, Constantes.Agencias.ESTADO_TRAMITADO));
            EnviosAgencia enviado = Envio(250772, Constantes.Agencias.ESTADO_TRAMITADO);

            _ = await controller.PutEnviosAgencia(250772, enviado);

            Assert.AreEqual(1, controller.Marcados.Count);
            Assert.AreEqual(0, avisosReparto.Count);
        }

        [TestMethod]
        public async Task Put_NiElPropioNiEntregadosNiOtraAgencia_CuentanComoOtro()
        {
            // El que se registra no es «otro»; un entregado o un envío de otra agencia del mismo pedido, tampoco.
            EnviosAgencia pendiente = Con(Envio(250782, (short)Constantes.Agencias.ESTADO_PENDIENTE, reembolso: 10m));
            Con(Envio(250790, Constantes.Agencias.ESTADO_ENTREGADO));
            Con(Envio(250791, Constantes.Agencias.ESTADO_TRAMITADO, Constantes.Agencias.AGENCIA_CTT));

            IHttpActionResult resultado = await controller.PutEnviosAgencia(250782, Registrando(pendiente));

            Assert.IsNotInstanceOfType(resultado, typeof(NegotiatedContentResult<EnvioRepartoPropioRepetidoDTO>));
            Assert.AreEqual(1, controller.Marcados.Count);
        }

        [TestMethod]
        public async Task Put_PendienteQueSigueSiendoPendiente_NoSeMira()
        {
            // Corregir el pendiente en Pendientes (sin registrarlo) no choca con nada.
            Con(Envio(250772, Constantes.Agencias.ESTADO_TRAMITADO));
            EnviosAgencia pendiente = Con(Envio(250782, (short)Constantes.Agencias.ESTADO_PENDIENTE, reembolso: 10m));
            EnviosAgencia enviado = Envio(250782, (short)Constantes.Agencias.ESTADO_PENDIENTE, reembolso: 0m, codigoBarras: null);

            IHttpActionResult resultado = await controller.PutEnviosAgencia(250782, enviado);

            Assert.IsNotInstanceOfType(resultado, typeof(NegotiatedContentResult<EnvioRepartoPropioRepetidoDTO>));
            Assert.AreEqual(1, controller.Marcados.Count);
            // Y deja la marca de «cambiado a mano» que el registro respeta (#785).
            Assert.IsTrue(ReembolsoEtiquetaPendiente.HayCambioManual(historia));
        }

        [TestMethod]
        public async Task Put_RegistrarPendienteDeOtraAgencia_NoSeMira()
        {
            Con(Envio(250772, Constantes.Agencias.ESTADO_TRAMITADO));
            EnviosAgencia pendiente = Con(Envio(250782, (short)Constantes.Agencias.ESTADO_PENDIENTE, Constantes.Agencias.AGENCIA_CTT, reembolso: 10m));
            EnviosAgencia enviado = Registrando(pendiente);
            enviado.Servicio = 48;

            IHttpActionResult resultado = await controller.PutEnviosAgencia(250782, enviado);

            Assert.IsNotInstanceOfType(resultado, typeof(NegotiatedContentResult<EnvioRepartoPropioRepetidoDTO>));
        }

        // ---------------------------------------------------------------- Incidencia 1689: el código de la agencia anterior

        private const int REENVIO_252192 = 252192;
        private const string CODIGO_GLS = "61197140252192";

        private EnviosAgencia CambiaDeAgencia(int numero, int de, int a, string codigo, short estado = Constantes.Agencias.ESTADO_EN_CURSO)
        {
            _ = Con(Envio(numero, estado, de, reembolso: 0m, codigoBarras: codigo));
            EnviosAgencia enviado = Envio(numero, estado, a, reembolso: 0m, codigoBarras: codigo);
            enviado.Servicio = a == Constantes.Agencias.AGENCIA_CTT ? (short)48 : enviado.Servicio;
            enviado.FechaPagoReembolso = null;
            return enviado;
        }

        [TestMethod]
        public async Task Incidencia1689_Put_DeGlsAlRepartoPropioSinGrabarEnGls_QuitaElCodigoYLoApunta()
        {
            controller.GrabacionAnteriorGls = e => Task.FromResult<System.Xml.Linq.XElement>(null);
            EnviosAgencia enviado = CambiaDeAgencia(REENVIO_252192, Constantes.Agencias.AGENCIA_GLS, Constantes.Agencias.AGENCIA_REPARTO_PROPIO, CODIGO_GLS);

            IHttpActionResult resultado = await controller.PutEnviosAgencia(REENVIO_252192, enviado);

            Assert.IsNotInstanceOfType(resultado, typeof(BadRequestErrorMessageResult));
            Assert.AreEqual(string.Empty, controller.Marcados.Single().CodigoBarras, "el código de GLS no vale en el reparto propio");
            EnvioHistoria fila = historia.Single(h => h.Campo == ReglaCodigoBarrasCambioAgencia.CAMPO_HISTORIA);
            Assert.AreEqual(CODIGO_GLS, fila.ValorAnterior);
            Assert.AreEqual(REENVIO_252192, fila.NumeroEnvio);
        }

        [TestMethod]
        public async Task Incidencia1689_Put_DeGlsYaGrabadoEnGls_ConservaElCodigo()
        {
            controller.GrabacionAnteriorGls = e => Task.FromResult(new System.Xml.Linq.XElement("Servicios"));
            EnviosAgencia enviado = CambiaDeAgencia(REENVIO_252192, Constantes.Agencias.AGENCIA_GLS, Constantes.Agencias.AGENCIA_REPARTO_PROPIO, CODIGO_GLS);

            _ = await controller.PutEnviosAgencia(REENVIO_252192, enviado);

            Assert.AreEqual(CODIGO_GLS, controller.Marcados.Single().CodigoBarras, "puede estar vivo en GLS: no se quita en silencio");
            Assert.IsFalse(historia.Any(h => h.Campo == ReglaCodigoBarrasCambioAgencia.CAMPO_HISTORIA));
        }

        [TestMethod]
        public async Task Incidencia1689_Put_DeGlsSinPoderSaberSiEstaGrabado_ConservaElCodigo()
        {
            controller.GrabacionAnteriorGls = e => throw new InvalidOperationException("sin BD");
            EnviosAgencia enviado = CambiaDeAgencia(REENVIO_252192, Constantes.Agencias.AGENCIA_GLS, Constantes.Agencias.AGENCIA_REPARTO_PROPIO, CODIGO_GLS);

            _ = await controller.PutEnviosAgencia(REENVIO_252192, enviado);

            Assert.AreEqual(CODIGO_GLS, controller.Marcados.Single().CodigoBarras);
        }

        [TestMethod]
        public async Task Incidencia1689_Put_DeCttConAlbaranReal_NoSeVacia()
        {
            EnviosAgencia enviado = CambiaDeAgencia(252193, Constantes.Agencias.AGENCIA_CTT, Constantes.Agencias.AGENCIA_REPARTO_PROPIO, "00123456789012");

            _ = await controller.PutEnviosAgencia(252193, enviado);

            Assert.AreEqual("00123456789012", controller.Marcados.Single().CodigoBarras, "el envío seguiría vivo en CTT: como antes");
            Assert.IsFalse(historia.Any(h => h.Campo == ReglaCodigoBarrasCambioAgencia.CAMPO_HISTORIA));
        }

        [TestMethod]
        public void Incidencia1689_Regla_Decidir()
        {
            EnviosAgencia E(int agencia, short estado, string codigo) => new EnviosAgencia { Numero = 252192, Agencia = agencia, Estado = estado, CodigoBarras = codigo };
            short enCurso = Constantes.Agencias.ESTADO_EN_CURSO;
            int gls = Constantes.Agencias.AGENCIA_GLS, rp = Constantes.Agencias.AGENCIA_REPARTO_PROPIO, ctt = Constantes.Agencias.AGENCIA_CTT;
            var D = ReglaCodigoBarrasCambioAgencia.Decision.Vaciar;
            Assert.AreEqual(D, ReglaCodigoBarrasCambioAgencia.Decidir(E(gls, enCurso, CODIGO_GLS), E(rp, enCurso, CODIGO_GLS + "  "), false, false));
            Assert.AreEqual(ReglaCodigoBarrasCambioAgencia.Decision.Conservar, ReglaCodigoBarrasCambioAgencia.Decidir(E(gls, enCurso, CODIGO_GLS), E(rp, enCurso, CODIGO_GLS), false, null));
            Assert.AreEqual(ReglaCodigoBarrasCambioAgencia.Decision.Conservar, ReglaCodigoBarrasCambioAgencia.Decidir(E(ctt, enCurso, "X1"), E(rp, enCurso, "X1"), true, null));
            Assert.AreEqual(D, ReglaCodigoBarrasCambioAgencia.Decidir(E(rp, enCurso, "RP252192"), E(gls, enCurso, "RP252192"), true, null), "el RP es nuestro: no vale en otra");
            Assert.AreEqual(ReglaCodigoBarrasCambioAgencia.Decision.NoAplica, ReglaCodigoBarrasCambioAgencia.Decidir(E(gls, enCurso, CODIGO_GLS), E(gls, enCurso, CODIGO_GLS), false, false), "misma agencia");
            Assert.AreEqual(ReglaCodigoBarrasCambioAgencia.Decision.NoAplica, ReglaCodigoBarrasCambioAgencia.Decidir(E(gls, Constantes.Agencias.ESTADO_TRAMITADO, CODIGO_GLS), E(rp, Constantes.Agencias.ESTADO_TRAMITADO, CODIGO_GLS), false, false), "tramitado");
            Assert.AreEqual(ReglaCodigoBarrasCambioAgencia.Decision.NoAplica, ReglaCodigoBarrasCambioAgencia.Decidir(E(gls, enCurso, CODIGO_GLS), E(rp, enCurso, "OTRO"), false, false), "el PUT trae otro: manda el usuario");
            Assert.AreEqual(ReglaCodigoBarrasCambioAgencia.Decision.NoAplica, ReglaCodigoBarrasCambioAgencia.Decidir(E(gls, enCurso, null), E(rp, enCurso, null), false, false));
        }

        [TestMethod]
        public void Incidencia1689_Regla_CodigoAjenoRepartoPropio()
        {
            Assert.IsTrue(ReglaCodigoBarrasCambioAgencia.EsCodigoAjenoRepartoPropio(new EnviosAgencia { Numero = REENVIO_252192, Agencia = Constantes.Agencias.AGENCIA_REPARTO_PROPIO, Estado = 0, CodigoBarras = CODIGO_GLS }));
            Assert.IsTrue(ReglaCodigoBarrasCambioAgencia.EsCodigoAjenoRepartoPropio(new EnviosAgencia { Numero = REENVIO_252192, Agencia = Constantes.Agencias.AGENCIA_REPARTO_PROPIO, Estado = -1, CodigoBarras = "RP1" }), "el RP de otro envío tampoco es suyo");
            Assert.IsFalse(ReglaCodigoBarrasCambioAgencia.EsCodigoAjenoRepartoPropio(new EnviosAgencia { Numero = REENVIO_252192, Agencia = Constantes.Agencias.AGENCIA_REPARTO_PROPIO, Estado = 0, CodigoBarras = "rp252192 " }));
            Assert.IsFalse(ReglaCodigoBarrasCambioAgencia.EsCodigoAjenoRepartoPropio(new EnviosAgencia { Numero = REENVIO_252192, Agencia = Constantes.Agencias.AGENCIA_REPARTO_PROPIO, Estado = 1, CodigoBarras = CODIGO_GLS }), "tramitado: no se toca");
            Assert.IsFalse(ReglaCodigoBarrasCambioAgencia.EsCodigoAjenoRepartoPropio(new EnviosAgencia { Numero = REENVIO_252192, Agencia = Constantes.Agencias.AGENCIA_GLS, Estado = 0, CodigoBarras = CODIGO_GLS }));
            Assert.IsFalse(ReglaCodigoBarrasCambioAgencia.EsCodigoAjenoRepartoPropio(new EnviosAgencia { Numero = REENVIO_252192, Agencia = Constantes.Agencias.AGENCIA_REPARTO_PROPIO, Estado = 0, CodigoBarras = " " }));
        }

        private ITramitacionEnviosService PrepararRegistroRepartoPropio(DateTime diaReparto)
        {
            A.CallTo(() => fabrica.Crear(Constantes.Agencias.AGENCIA_REPARTO_PROPIO))
                .Returns(new AgenciaRemotaRepartoPropio(n => Task.FromResult(envios.FirstOrDefault(e => e.Numero == n)), () => HOY));
            var tramitacion = A.Fake<ITramitacionEnviosService>();
            A.CallTo(() => tramitacion.TramitarAsync(A<int>._, A<string>._))
                .ReturnsLazily((int n, string u) => { envios.Single(e => e.Numero == n).Estado = Constantes.Agencias.ESTADO_TRAMITADO; return Task.FromResult(new ResultadoTramitacionEnvio { Numero = n }); });
            controller.TramitacionEnvios = tramitacion;
            controller.FechaRepartoPropioDe = e => Task.FromResult(diaReparto);
            controller.TipoNotaDelPedido = p => Task.FromResult<string>(null);
            return tramitacion;
        }

        [TestMethod]
        public async Task Incidencia1689_Tramitar_RepartoPropioConElCodigoDeGls_SeRegistraConSuRPYSuDiaDeReparto()
        {
            EnviosAgencia envio = Con(Envio(REENVIO_252192, Constantes.Agencias.ESTADO_EN_CURSO, reembolso: 0m, codigoBarras: CODIGO_GLS));
            envio.FechaEntrega = HOY.AddDays(-3); // la de GLS, ya pasada
            ITramitacionEnviosService tramitacion = PrepararRegistroRepartoPropio(HOY.AddDays(1));

            var resultado = await controller.TramitarEnvio(REENVIO_252192) as OkNegotiatedContentResult<TramitarEnvioResultadoDTO>;

            Assert.IsNotNull(resultado, "antes: 502 «No se pudo reimprimir la etiqueta» siempre");
            Assert.AreEqual("RP252192", envio.CodigoBarras);
            Assert.IsFalse(resultado.Content.Reimpresion);
            Assert.AreEqual(HOY.AddDays(1), envio.FechaEntrega, "su día de reparto, no la fecha pasada de GLS");
            Assert.AreEqual(Constantes.Agencias.ESTADO_TRAMITADO, envio.Estado, "se cierra como un alta normal");
            A.CallTo(() => tramitacion.TramitarAsync(REENVIO_252192, A<string>._)).MustHaveHappenedOnceExactly();
            EnvioHistoria fila = historia.Single(h => h.Campo == ReglaCodigoBarrasCambioAgencia.CAMPO_HISTORIA);
            Assert.AreEqual(CODIGO_GLS, fila.ValorAnterior);
        }

        [TestMethod]
        public async Task Incidencia1689_Tramitar_RepartoPropioConSuRP_SigueReimprimiendo()
        {
            EnviosAgencia envio = Con(Envio(REENVIO_252192, Constantes.Agencias.ESTADO_EN_CURSO, reembolso: 0m, codigoBarras: "RP252192"));
            PrepararRegistroRepartoPropio(HOY.AddDays(1));

            var resultado = await controller.TramitarEnvio(REENVIO_252192) as OkNegotiatedContentResult<TramitarEnvioResultadoDTO>;

            Assert.IsTrue(resultado.Content.Reimpresion);
            Assert.IsFalse(historia.Any(h => h.Campo == ReglaCodigoBarrasCambioAgencia.CAMPO_HISTORIA));
        }

        [TestMethod]
        public async Task Incidencia1689_ImprimirEtiqueta_RepartoPropioConElCodigoDeGls_LaRegistraYLaImprime()
        {
            EnviosAgencia envio = Con(Envio(REENVIO_252192, Constantes.Agencias.ESTADO_EN_CURSO, reembolso: 0m, codigoBarras: CODIGO_GLS));
            PrepararRegistroRepartoPropio(HOY.AddDays(1));
            var impresora = A.Fake<NestoAPI.Infraestructure.PreparacionAlmacen.IImpresoraEtiquetas>();
            controller.ImpresoraEtiquetas = impresora;

            var resultado = await controller.ImprimirEtiqueta(REENVIO_252192, new ImprimirEtiquetaEnvioDTO { Impresora = "ZEBRA" })
                as OkNegotiatedContentResult<ImprimirEtiquetaEnvioResultadoDTO>;

            Assert.IsNotNull(resultado, "antes: 502 «No se pudo reimprimir la etiqueta»");
            Assert.AreEqual("RP252192", resultado.Content.CodigoBarras);
            Assert.AreEqual("RP252192", envio.CodigoBarras);
            A.CallTo(() => impresora.Imprimir("ZEBRA", A<string>.That.Contains("RP252192"), A<string>._)).MustHaveHappenedOnceExactly();
        }

        private readonly List<(int Envio, string Json, string Usuario)> rastrosRutaAjena = new List<(int, string, string)>();
        private int lecturasRuta;

        private EnviosAgencia ConRuta(string ruta, string codigoBarras = "", short estado = Constantes.Agencias.ESTADO_EN_CURSO)
        {
            EnviosAgencia envio = Con(Envio(252439, estado, reembolso: 0m, codigoBarras: codigoBarras));
            envio.CodigoBarras = codigoBarras; // Envio() pone el RP si va vacío
            PrepararRegistroRepartoPropio(HOY);
            rastrosRutaAjena.Clear();
            lecturasRuta = 0;
            controller.RutaDelPedidoDelEnvio = e => { lecturasRuta++; return Task.FromResult(ruta); };
            controller.ApuntarRutaAjena = (envioId, json, usuario) => { rastrosRutaAjena.Add((envioId, json, usuario)); return Task.CompletedTask; };
            controller.ImpresoraEtiquetas = A.Fake<NestoAPI.Infraestructure.PreparacionAlmacen.IImpresoraEtiquetas>();
            return envio;
        }

        [TestMethod]
        public async Task Sugerencia1773_Tramitar_RutaAjenaConAvisa_409SinTocarNada()
        {
            EnviosAgencia envio = ConRuta("00");

            var resultado = await controller.TramitarEnvio(252439, avisaRutaAjena: true) as NegotiatedContentResult<Conflicto409ConCodigoDTO>;

            Assert.IsNotNull(resultado);
            Assert.AreEqual(HttpStatusCode.Conflict, resultado.StatusCode);
            Assert.AreEqual("REPARTO_PROPIO_RUTA_AJENA", resultado.Content.Codigo);
            Assert.AreEqual(string.Empty, envio.CodigoBarras);
            Assert.AreEqual((short)Constantes.Agencias.ESTADO_EN_CURSO, envio.Estado);
            Assert.AreEqual(0, rastrosRutaAjena.Count);
            A.CallTo(() => db.SaveChangesAsync()).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task Sugerencia1773_Tramitar_RutaAjenaConfirmada_TramitaYDejaRastro()
        {
            EnviosAgencia envio = ConRuta("00");

            IHttpActionResult resultado = await controller.TramitarEnvio(252439, avisaRutaAjena: true, confirmarRutaAjena: true);

            Assert.IsInstanceOfType(resultado, typeof(OkNegotiatedContentResult<TramitarEnvioResultadoDTO>));
            Assert.AreEqual((short)Constantes.Agencias.ESTADO_TRAMITADO, envio.Estado);
            var rastro = rastrosRutaAjena.Single();
            Assert.AreEqual(252439, rastro.Envio);
            Assert.AreEqual("{\"Pedido\":930294,\"Ruta\":\"00\"}", rastro.Json);
            StringAssert.Contains(rastro.Usuario, "Alfredo");
        }

        [TestMethod]
        public async Task Sugerencia1773_Tramitar_FallaElRastro_SeTramitaIgual()
        {
            EnviosAgencia envio = ConRuta("00");
            Exception enElmah = null;
            controller.RegistrarEnElmah = ex => enElmah = ex;
            controller.ApuntarRutaAjena = (e, json, usuario) => throw new InvalidOperationException("sin BD");

            IHttpActionResult resultado = await controller.TramitarEnvio(252439, avisaRutaAjena: true, confirmarRutaAjena: true);

            Assert.IsInstanceOfType(resultado, typeof(OkNegotiatedContentResult<TramitarEnvioResultadoDTO>));
            Assert.AreEqual((short)Constantes.Agencias.ESTADO_TRAMITADO, envio.Estado);
            StringAssert.Contains(enElmah.Message, "252439");
        }

        [TestMethod]
        public async Task Sugerencia1773_Tramitar_ClienteViejo_ComoSiempreYSinLeerLaRuta()
        {
            EnviosAgencia envio = ConRuta("00");

            IHttpActionResult resultado = await controller.TramitarEnvio(252439);

            Assert.IsInstanceOfType(resultado, typeof(OkNegotiatedContentResult<TramitarEnvioResultadoDTO>));
            Assert.AreEqual((short)Constantes.Agencias.ESTADO_TRAMITADO, envio.Estado);
            Assert.AreEqual(0, lecturasRuta);
            Assert.AreEqual(0, rastrosRutaAjena.Count);
        }

        [TestMethod]
        public async Task Sugerencia1773_Tramitar_RutaPropiaOSinRutaOIlegible_NoPregunta()
        {
            foreach (string ruta in new[] { "AT", null })
            {
                envios.Clear();
                _ = ConRuta(ruta);
                Assert.IsInstanceOfType(await controller.TramitarEnvio(252439, avisaRutaAjena: true), typeof(OkNegotiatedContentResult<TramitarEnvioResultadoDTO>));
                Assert.AreEqual(0, rastrosRutaAjena.Count);
            }
            envios.Clear();
            _ = ConRuta("00");
            controller.RegistrarEnElmah = _ => { };
            controller.RutaDelPedidoDelEnvio = e => throw new InvalidOperationException("sin BD");
            Assert.IsInstanceOfType(await controller.TramitarEnvio(252439, avisaRutaAjena: true), typeof(OkNegotiatedContentResult<TramitarEnvioResultadoDTO>));
        }

        [TestMethod]
        public async Task Sugerencia1773_ReimprimirUnTramitado_NoPregunta()
        {
            _ = ConRuta("00", "RP252439", Constantes.Agencias.ESTADO_TRAMITADO);

            IHttpActionResult tramitar = await controller.TramitarEnvio(252439, avisaRutaAjena: true);
            IHttpActionResult imprimir = await controller.ImprimirEtiqueta(252439, new ImprimirEtiquetaEnvioDTO { Impresora = "ZEBRA", AvisaRutaAjena = true });

            Assert.IsInstanceOfType(tramitar, typeof(OkNegotiatedContentResult<TramitarEnvioResultadoDTO>));
            Assert.IsInstanceOfType(imprimir, typeof(OkNegotiatedContentResult<ImprimirEtiquetaEnvioResultadoDTO>));
            Assert.AreEqual(0, lecturasRuta);
        }

        [TestMethod]
        public async Task Sugerencia1773_ImprimirEtiqueta_RutaAjena_PreguntaYConfirmadaImprimeConUnSoloRastro()
        {
            foreach (string codigo in new[] { "RP252439", CODIGO_GLS }) // el suyo (el cierre falló) y el de otra agencia (se registra antes)
            {
                envios.Clear();
                _ = ConRuta("00", codigo);

                var pregunta = await controller.ImprimirEtiqueta(252439, new ImprimirEtiquetaEnvioDTO { Impresora = "ZEBRA", AvisaRutaAjena = true })
                    as NegotiatedContentResult<Conflicto409ConCodigoDTO>;

                Assert.AreEqual("REPARTO_PROPIO_RUTA_AJENA", pregunta?.Content.Codigo, codigo);
                A.CallTo(() => controller.ImpresoraEtiquetas.Imprimir(A<string>._, A<string>._, A<string>._)).MustNotHaveHappened();

                IHttpActionResult confirmado = await controller.ImprimirEtiqueta(252439,
                    new ImprimirEtiquetaEnvioDTO { Impresora = "ZEBRA", AvisaRutaAjena = true, ConfirmarRutaAjena = true });

                Assert.IsInstanceOfType(confirmado, typeof(OkNegotiatedContentResult<ImprimirEtiquetaEnvioResultadoDTO>), codigo);
                Assert.AreEqual(1, rastrosRutaAjena.Count, codigo);
            }
        }

        [TestMethod]
        public async Task Sugerencia1773_ConfirmarTramitacion_RutaAjena_PreguntaYConfirmadaTramitaYDejaRastro()
        {
            EnviosAgencia envio = ConRuta("00", "RP252439");

            var pregunta = await controller.ConfirmarTramitacion(252439, avisaRutaAjena: true) as NegotiatedContentResult<Conflicto409ConCodigoDTO>;

            Assert.AreEqual(HttpStatusCode.Conflict, pregunta?.StatusCode);
            Assert.AreEqual("REPARTO_PROPIO_RUTA_AJENA", pregunta.Content.Codigo);
            Assert.AreEqual((short)Constantes.Agencias.ESTADO_EN_CURSO, envio.Estado);
            Assert.AreEqual(0, rastrosRutaAjena.Count);

            IHttpActionResult confirmado = await controller.ConfirmarTramitacion(252439, avisaRutaAjena: true, confirmarRutaAjena: true);

            Assert.IsInstanceOfType(confirmado, typeof(OkNegotiatedContentResult<ResultadoTramitacionEnvio>));
            Assert.AreEqual((short)Constantes.Agencias.ESTADO_TRAMITADO, envio.Estado);
            Assert.AreEqual("{\"Pedido\":930294,\"Ruta\":\"00\"}", rastrosRutaAjena.Single().Json);
        }

        [TestMethod]
        public async Task Sugerencia1773_ConfirmarTramitacion_ClienteViejo_OtraAgencia_RutaPropiaOYaTramitado_NoPregunta()
        {
            _ = ConRuta("00", "RP252439");
            Assert.IsInstanceOfType(await controller.ConfirmarTramitacion(252439), typeof(OkNegotiatedContentResult<ResultadoTramitacionEnvio>));
            Assert.AreEqual(0, lecturasRuta);

            // Ya tramitado (lo acaba de dejar así la llamada anterior)
            Assert.IsInstanceOfType(await controller.ConfirmarTramitacion(252439, avisaRutaAjena: true), typeof(OkNegotiatedContentResult<ResultadoTramitacionEnvio>));
            Assert.AreEqual(0, lecturasRuta);

            envios.Clear();
            ConRuta("00", "123").Agencia = Constantes.Agencias.AGENCIA_GLS;
            Assert.IsInstanceOfType(await controller.ConfirmarTramitacion(252439, avisaRutaAjena: true), typeof(OkNegotiatedContentResult<ResultadoTramitacionEnvio>));
            Assert.AreEqual(0, lecturasRuta);

            envios.Clear();
            _ = ConRuta("AT", "RP252439");
            Assert.IsInstanceOfType(await controller.ConfirmarTramitacion(252439, avisaRutaAjena: true, confirmarRutaAjena: true), typeof(OkNegotiatedContentResult<ResultadoTramitacionEnvio>));
            Assert.AreEqual(0, rastrosRutaAjena.Count);
        }

        [TestMethod]
        public async Task Sugerencia1773_LaRutaDelPedido_LaDeLaEmpresaDelEnvioYSiNoLaDeLaUno()
        {
            var cabeceras = new List<CabPedidoVta>
            {
                new CabPedidoVta { Empresa = "1", Número = PEDIDO, Ruta = "00 " },
                new CabPedidoVta { Empresa = "3", Número = PEDIDO, Ruta = "AT " },
                new CabPedidoVta { Empresa = "1", Número = PEDIDO + 1, Ruta = "FW " }
            };
            DbSet<CabPedidoVta> fakeCabeceras = FakeDbSet(cabeceras);
            A.CallTo(() => fakeCabeceras.AsNoTracking()).Returns(fakeCabeceras);
            A.CallTo(() => db.CabPedidoVtas).Returns(fakeCabeceras);

            Assert.AreEqual("AT", await FechaRepartoPropio.RutaDelPedidoAsync(db, new EnviosAgencia { Empresa = "3  ", Pedido = PEDIDO }));
            Assert.AreEqual("00", await FechaRepartoPropio.RutaDelPedidoAsync(db, new EnviosAgencia { Empresa = "1  ", Pedido = PEDIDO }));
            Assert.AreEqual("FW", await FechaRepartoPropio.RutaDelPedidoAsync(db, new EnviosAgencia { Empresa = "3  ", Pedido = PEDIDO + 1 }));
            Assert.IsNull(await FechaRepartoPropio.RutaDelPedidoAsync(db, new EnviosAgencia { Empresa = "1  ", Pedido = 5 }));
            Assert.IsNull(await FechaRepartoPropio.RutaDelPedidoAsync(db, new EnviosAgencia { Empresa = "1  " }));
        }

        [TestMethod]
        public async Task Incidencia1689_Anular_ElNuevoDeUnReenvio_VuelveAPendiente()
        {
            EnviosAgencia envio = Con(Envio(REENVIO_252192, Constantes.Agencias.ESTADO_EN_CURSO, reembolso: 0m, codigoBarras: CODIGO_GLS));
            datosLeidos.EsNuevoDeReenvio = true;

            IHttpActionResult resultado = await controller.AnularEnvio(REENVIO_252192);

            Assert.IsInstanceOfType(resultado, typeof(OkNegotiatedContentResult<EnvioAgenciaDTO>));
            Assert.AreEqual((short)Constantes.Agencias.ESTADO_PENDIENTE, envio.Estado);
            Assert.AreEqual(string.Empty, envio.CodigoBarras);
        }

        [TestMethod]
        public async Task Incidencia1689_Anular_ElOrigenDeUnReenvio_Sigue409()
        {
            _ = Con(Envio(251667, Constantes.Agencias.ESTADO_TRAMITADO));
            datosLeidos.Reenvio = true;

            IHttpActionResult resultado = await controller.AnularEnvio(251667);

            Assert.AreEqual(HttpStatusCode.Conflict, (resultado as NegotiatedContentResult<string>)?.StatusCode);
        }
    }
}
