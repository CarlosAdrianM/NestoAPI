using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Controllers;
using NestoAPI.Infraestructure.Agencias;
using NestoAPI.Infraestructure.Contabilidad;
using NestoAPI.Models;
using NestoAPI.Tests.Helpers;
using Newtonsoft.Json.Linq;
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
    /// PUT api/EnviosAgencias/{id} sobre un envío ya registrado en la agencia.
    /// <list type="bullet">
    /// <item>NestoAPI#512 (22/09/26, envío 248984 de CTT): el botón «Modificar Envío» de En curso cambiaba el reembolso solo
    /// en nuestra BD (sin historial, sin contabilidad) mientras CTT seguía con los 500 € del manifiesto.</item>
    /// <item>Envío 249990 (Aida, 28/10/26): lo mismo con el retorno; CTT no recogió el bulto.</item>
    /// <item>NestoAPI#725 (Carlos, 28/10/26): nunca una cosa en nuestra BD y otra en la de la agencia. Si cambia un dato que
    /// viajó, 409 CAMBIO_SIN_AGENCIA; solo con la confirmación de la agencia (y con quién se habló) se guarda, marcado en
    /// Modificaciones y en la historia, y el reembolso se contabiliza como en «Modificar datos».</item>
    /// </list>
    /// </summary>
    [TestClass]
    public class PutEnviosAgenciaReembolsoTests
    {
        private const string ALBARAN_CTT = "0082800082809772552452";
        private const string CONFIRMACION = "Marta de CTT Alcobendas, 28/10 a las 12:30";
        private static readonly DateTime HOY = new DateTime(2026, 10, 28);

        private NVEntities db;
        private DbSet<EnviosAgencia> fakeEnvios;
        private readonly List<EnviosAgencia> envios = new List<EnviosAgencia>();
        private readonly List<EnvioHistoria> historia = new List<EnvioHistoria>();
        private readonly List<Modificacion> modificaciones = new List<Modificacion>();
        private IContabilidadService contabilidad;
        private List<PreContabilidad> apuntes;
        private ControladorSinEntry controller;

        /// <summary>db.Entry no es fakeable: se cuenta cuántas veces se marcaría el envío como modificado.</summary>
        private class ControladorSinEntry : EnviosAgenciasController
        {
            public ControladorSinEntry(NVEntities db, ITramitacionEnviosService servicio) : base(db, servicio) { }
            public List<EnviosAgencia> Marcados { get; } = new List<EnviosAgencia>();
            internal override void MarcarEnvioModificado(EnviosAgencia enviosAgencia) => Marcados.Add(enviosAgencia);
        }

        private class TransaccionDirecta : IAmbitoTransaccion
        {
            public Task<T> EjecutarAsync<T>(NVEntities db, Func<Task<T>> cuerpo) => cuerpo();
        }

        [TestInitialize]
        public void Setup()
        {
            envios.Clear();
            historia.Clear();
            modificaciones.Clear();
            apuntes = null;

            db = A.Fake<NVEntities>();
            fakeEnvios = FakeDbSet(envios);
            A.CallTo(() => fakeEnvios.AsNoTracking()).Returns(fakeEnvios);
            A.CallTo(() => fakeEnvios.Include(A<string>.Ignored)).Returns(fakeEnvios);
            A.CallTo(() => db.EnviosAgencias).Returns(fakeEnvios);
            A.CallTo(() => db.ExtractosCliente).Returns(FakeDbSet(new List<ExtractoCliente>()));
            DbSet<EnvioHistoria> fakeHistoria = A.Fake<DbSet<EnvioHistoria>>();
            A.CallTo(() => fakeHistoria.Add(A<EnvioHistoria>.Ignored)).Invokes((EnvioHistoria h) => historia.Add(h)).ReturnsLazily((EnvioHistoria h) => h);
            A.CallTo(() => db.EnviosHistorias).Returns(fakeHistoria);
            DbSet<Modificacion> fakeModificaciones = A.Fake<DbSet<Modificacion>>();
            A.CallTo(() => fakeModificaciones.Add(A<Modificacion>.Ignored)).Invokes((Modificacion m) => modificaciones.Add(m)).ReturnsLazily((Modificacion m) => m);
            A.CallTo(() => db.Modificaciones).Returns(fakeModificaciones);
            A.CallTo(() => db.SaveChangesAsync()).Returns(Task.FromResult(1));

            contabilidad = A.Fake<IContabilidadService>();
            A.CallTo(() => contabilidad.CrearLineas(db, A<List<PreContabilidad>>.Ignored))
                .Invokes((NVEntities d, List<PreContabilidad> l) => apuntes = l).Returns(Task.FromResult(2));
            A.CallTo(() => contabilidad.ContabilizarDiario(db, "1", "_Reembolso", A<string>.Ignored)).Returns(Task.FromResult(88140));

            var servicio = new TramitacionEnviosService(db, contabilidad, () => HOY, A.Fake<IProcedimientosExtractoCliente>(), new TransaccionDirecta());
            controller = new ControladorSinEntry(db, servicio)
            {
                Request = new HttpRequestMessage { RequestUri = new Uri("http://localhost/api/EnviosAgencias/249990") },
                User = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim(ClaimTypes.Name, "NUEVAVISION\\Alfredo") }, "Test"))
            };
            controller.Configuration = new HttpConfiguration();
        }

        private static DbSet<T> FakeDbSet<T>(List<T> datos) where T : class
        {
            IQueryable<T> data = datos.AsQueryable();
            DbSet<T> fakeSet = A.Fake<DbSet<T>>(o => o.Implements<IQueryable<T>>().Implements<IDbAsyncEnumerable<T>>());
            A.CallTo(() => ((IQueryable<T>)fakeSet).Provider).Returns(new TestDbAsyncQueryProvider<T>(data.Provider));
            A.CallTo(() => ((IQueryable<T>)fakeSet).Expression).Returns(data.Expression);
            A.CallTo(() => ((IQueryable<T>)fakeSet).ElementType).Returns(data.ElementType);
            A.CallTo(() => ((IQueryable<T>)fakeSet).GetEnumerator()).ReturnsLazily(() => data.GetEnumerator());
            A.CallTo(() => ((IDbAsyncEnumerable<T>)fakeSet).GetAsyncEnumerator()).ReturnsLazily(() => new TestDbAsyncEnumerator<T>(data.GetEnumerator()));
            return fakeSet;
        }

        private static EnviosAgencia Envio(int agencia = Constantes.Agencias.AGENCIA_CTT, string codigoBarras = ALBARAN_CTT,
            short estado = (short)Constantes.Agencias.ESTADO_EN_CURSO, decimal reembolso = 500M, short retorno = 0) => new EnviosAgencia
            {
                Numero = 249990,
                Empresa = "1  ",
                Cliente = "15191     ",
                Contacto = "0  ",
                Pedido = 929000,
                Vendedor = "NV ",
                Fecha = new DateTime(2026, 10, 27),
                Agencia = agencia,
                Estado = estado,
                CodigoBarras = codigoBarras,
                Servicio = agencia == Constantes.Agencias.AGENCIA_CTT ? (short)48 : (short)96,
                Horario = agencia == Constantes.Agencias.AGENCIA_CTT ? (short)0 : (short)18,
                Retorno = retorno,
                Reembolso = reembolso,
                Nombre = "AIDA ESTETICA",
                Direccion = "Calle Mayor 1",
                CodPostal = "28001",
                Poblacion = "MADRID",
                Pais = 34,
                Bultos = 1,
                Peso = 2M,
                Observaciones = "Entregar por la mañana",
                Empresa1 = new Empresa { Número = "1  ", FormaPagoEfectivo = "EFC", DelegaciónVarios = "ALG", FormaVentaVarios = "DIR" },
                AgenciasTransporte = new AgenciaTransporte { Numero = (short)agencia, Nombre = "CTT", CuentaReembolsos = "5720000013 " }
            };

        private EnviosAgencia Registrado(int agencia = Constantes.Agencias.AGENCIA_CTT, string codigoBarras = ALBARAN_CTT,
            short estado = (short)Constantes.Agencias.ESTADO_EN_CURSO, decimal reembolso = 500M, short retorno = 0)
        {
            EnviosAgencia envio = Envio(agencia, codigoBarras, estado, reembolso, retorno);
            envios.Add(envio);
            return envio;
        }

        private static async Task<HttpResponseMessage> Respuesta(IHttpActionResult resultado)
            => await resultado.ExecuteAsync(System.Threading.CancellationToken.None);

        // ---- Sin confirmación: 409 y nada guardado ----

        [TestMethod]
        public async Task RegistradoEnCTT_CambiarReembolsoSinConfirmacion_409YNoGuarda()
        {
            _ = Registrado(reembolso: 500M);
            EnviosAgencia enviado = Envio(reembolso: 0M);

            IHttpActionResult resultado = await controller.PutEnviosAgencia(249990, enviado);

            HttpResponseMessage respuesta = await Respuesta(resultado);
            Assert.AreEqual(HttpStatusCode.Conflict, respuesta.StatusCode);
            JObject error = JObject.Parse(await respuesta.Content.ReadAsStringAsync());
            Assert.AreEqual(EnviosAgenciasController.CODIGO_CAMBIO_SIN_AGENCIA, (string)error["Codigo"]);
            StringAssert.Contains(error["Campos"].ToString(), "Reembolso");
            StringAssert.Contains((string)error["Mensaje"], "NO en el de la agencia");
            Assert.AreEqual(0, controller.Marcados.Count);
            A.CallTo(() => db.SaveChangesAsync()).MustNotHaveHappened();
            Assert.AreEqual(0, historia.Count);
            Assert.AreEqual(0, modificaciones.Count);
        }

        [TestMethod]
        public async Task RegistradoEnCTT_CambiarRetornoSinConfirmacion_409()
        {
            // El envío 249990: registrado sin retorno y marcado «Con retorno» por el PUT.
            _ = Registrado(retorno: 0, reembolso: 0M);

            IHttpActionResult resultado = await controller.PutEnviosAgencia(249990, Envio(retorno: 1, reembolso: 0M));

            Assert.AreEqual(HttpStatusCode.Conflict, (await Respuesta(resultado)).StatusCode);
            A.CallTo(() => db.SaveChangesAsync()).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task RegistradoEnInnovatrans_CambiarDireccionSinConfirmacion_409()
        {
            _ = Registrado(agencia: Constantes.Agencias.AGENCIA_INNOVATRANS, reembolso: 0M);
            EnviosAgencia enviado = Envio(agencia: Constantes.Agencias.AGENCIA_INNOVATRANS, reembolso: 0M);
            enviado.Direccion = "Calle Menor 2";

            IHttpActionResult resultado = await controller.PutEnviosAgencia(249990, enviado);

            HttpResponseMessage respuesta = await Respuesta(resultado);
            Assert.AreEqual(HttpStatusCode.Conflict, respuesta.StatusCode);
            StringAssert.Contains(JObject.Parse(await respuesta.Content.ReadAsStringAsync())["Campos"].ToString(), "Dirección");
        }

        // ---- NestoAPI#778: el reembolso del reparto propio nace pagado ----

        [TestMethod]
        public async Task Pendiente_DeCttARepartoPropio_ConReembolso_FechaPagoReembolsoIgualALaFecha()
        {
            _ = Registrado(codigoBarras: null, estado: (short)Constantes.Agencias.ESTADO_PENDIENTE);
            EnviosAgencia enviado = Envio(agencia: Constantes.Agencias.AGENCIA_REPARTO_PROPIO, codigoBarras: null,
                estado: (short)Constantes.Agencias.ESTADO_PENDIENTE, reembolso: 500M);

            IHttpActionResult resultado = await controller.PutEnviosAgencia(249990, enviado);

            Assert.IsNotInstanceOfType(resultado, typeof(BadRequestErrorMessageResult));
            Assert.AreEqual(1, controller.Marcados.Count);
            Assert.AreEqual(new DateTime(2026, 10, 27), controller.Marcados.Single().FechaPagoReembolso);
            Assert.AreEqual(500M, controller.Marcados.Single().Reembolso);
        }

        [TestMethod]
        public async Task Pendiente_DeRepartoPropioACtt_FechaPagoReembolsoVuelveANull()
        {
            EnviosAgencia registrado = Registrado(agencia: Constantes.Agencias.AGENCIA_REPARTO_PROPIO, codigoBarras: null,
                estado: (short)Constantes.Agencias.ESTADO_PENDIENTE, reembolso: 500M);
            registrado.FechaPagoReembolso = new DateTime(2026, 10, 27);
            EnviosAgencia enviado = Envio(codigoBarras: null, estado: (short)Constantes.Agencias.ESTADO_PENDIENTE, reembolso: 500M);
            enviado.FechaPagoReembolso = new DateTime(2026, 10, 27); // Nesto manda lo que cargó

            IHttpActionResult resultado = await controller.PutEnviosAgencia(249990, enviado);

            Assert.IsNotInstanceOfType(resultado, typeof(BadRequestErrorMessageResult));
            Assert.AreEqual(1, controller.Marcados.Count);
            Assert.IsNull(controller.Marcados.Single().FechaPagoReembolso, "vuelve a estar pendiente de que CTT lo pague");
        }

        [TestMethod]
        public async Task Pendiente_DeCttAGls_ConReembolsoYaPagado_NoSeToca()
        {
            _ = Registrado(codigoBarras: null, estado: (short)Constantes.Agencias.ESTADO_PENDIENTE);
            EnviosAgencia enviado = Envio(agencia: Constantes.Agencias.AGENCIA_GLS, codigoBarras: null,
                estado: (short)Constantes.Agencias.ESTADO_PENDIENTE, reembolso: 500M);
            enviado.FechaPagoReembolso = new DateTime(2026, 10, 20);

            _ = await controller.PutEnviosAgencia(249990, enviado);

            Assert.AreEqual(new DateTime(2026, 10, 20), enviado.FechaPagoReembolso, "entre agencias de fuera la fecha es suya");
        }

        // ---- Sin cambios en lo que viajó, pendientes y GLS: como siempre ----

        [TestMethod]
        public async Task RegistradoEnCTT_CambiarSoloLoNuestro_GuardaSinPreguntar()
        {
            // Sin reembolso: desde el 04/12/26 pasar a tramitado a mano con reembolso es un 400 (TramitarAMano_*, más abajo).
            _ = Registrado(reembolso: 0M);
            EnviosAgencia enviado = Envio(reembolso: 0M);
            enviado.Atencion = "Aida";
            enviado.Estado = Constantes.Agencias.ESTADO_TRAMITADO;

            IHttpActionResult resultado = await controller.PutEnviosAgencia(249990, enviado);

            Assert.IsNotInstanceOfType(resultado, typeof(ResponseMessageResult));
            Assert.AreEqual(1, controller.Marcados.Count);
            A.CallTo(() => db.SaveChangesAsync()).MustHaveHappenedOnceExactly();
            Assert.AreEqual(0, historia.Count);
            Assert.AreEqual(0, modificaciones.Count);
        }

        [TestMethod]
        public async Task PendienteSinAlbaran_CambiarReembolso_GuardaSinPreguntar()
        {
            // Antes de registrar en la agencia el reembolso se puede corregir libremente.
            _ = Registrado(codigoBarras: null, estado: (short)Constantes.Agencias.ESTADO_PENDIENTE);

            IHttpActionResult resultado = await controller.PutEnviosAgencia(249990, Envio(codigoBarras: null, estado: (short)Constantes.Agencias.ESTADO_PENDIENTE, reembolso: 0M));

            Assert.IsNotInstanceOfType(resultado, typeof(ResponseMessageResult));
            A.CallTo(() => db.SaveChangesAsync()).MustHaveHappenedOnceExactly();
            Assert.IsNull(apuntes, "un pendiente no ha contabilizado nada");
        }

        [TestMethod]
        public async Task Gls_CambiarReembolsoYRetorno_GuardaSinPreguntar()
        {
            // GLS manda los datos al cierre del día: cambiarlos antes es lo normal.
            _ = Registrado(agencia: Constantes.Agencias.AGENCIA_GLS, codigoBarras: "61197140248079", reembolso: 500M, retorno: 0);

            IHttpActionResult resultado = await controller.PutEnviosAgencia(249990,
                Envio(agencia: Constantes.Agencias.AGENCIA_GLS, codigoBarras: "61197140248079", reembolso: 0M, retorno: 1));

            Assert.IsNotInstanceOfType(resultado, typeof(ResponseMessageResult));
            Assert.IsNotInstanceOfType(resultado, typeof(BadRequestErrorMessageResult));
            A.CallTo(() => db.SaveChangesAsync()).MustHaveHappenedOnceExactly();
            Assert.AreEqual(0, modificaciones.Count);
        }

        // ---- Con confirmación ----

        [TestMethod]
        public async Task Confirmado_TextoCorto_400YNoGuarda()
        {
            _ = Registrado(reembolso: 0M);

            IHttpActionResult resultado = await controller.PutEnviosAgencia(249990, Envio(reembolso: 0M, retorno: 1),
                confirmadoConLaAgencia: true, confirmacionAgencia: " CTT ");

            Assert.IsInstanceOfType(resultado, typeof(BadRequestErrorMessageResult));
            StringAssert.Contains(((BadRequestErrorMessageResult)resultado).Message, "con quién ha hablado");
            A.CallTo(() => db.SaveChangesAsync()).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task Confirmado_SinTexto_400()
        {
            _ = Registrado(reembolso: 0M);

            IHttpActionResult resultado = await controller.PutEnviosAgencia(249990, Envio(reembolso: 0M, retorno: 1),
                confirmadoConLaAgencia: true, confirmacionAgencia: null);

            Assert.IsInstanceOfType(resultado, typeof(BadRequestErrorMessageResult));
        }

        [TestMethod]
        public async Task Confirmado_CambioDeRetorno_GuardaYQuedaMarcadoEnHistoriaYModificaciones()
        {
            _ = Registrado(retorno: 0, reembolso: 0M);

            IHttpActionResult resultado = await controller.PutEnviosAgencia(249990, Envio(retorno: 1, reembolso: 0M),
                confirmadoConLaAgencia: true, confirmacionAgencia: CONFIRMACION);

            Assert.IsNotInstanceOfType(resultado, typeof(ResponseMessageResult));
            Assert.IsNotInstanceOfType(resultado, typeof(BadRequestErrorMessageResult));
            Assert.AreEqual(1, controller.Marcados.Count);
            A.CallTo(() => db.SaveChangesAsync()).MustHaveHappenedOnceExactly();

            EnvioHistoria fila = historia.Single();
            Assert.AreEqual(249990, fila.NumeroEnvio);
            Assert.AreEqual("Retorno", fila.Campo);
            Assert.AreEqual("0", fila.ValorAnterior);
            StringAssert.Contains(fila.Observaciones, TramitacionEnviosService.PREFIJO_CAMBIO_CONFIRMADO_AGENCIA + CONFIRMACION);
            StringAssert.Contains(fila.Usuario, "Alfredo");

            Modificacion modificacion = modificaciones.Single();
            Assert.AreEqual("EnviosAgencia", modificacion.Tabla);
            StringAssert.Contains(modificacion.Anterior, "Retorno=0");
            StringAssert.Contains(modificacion.Nuevo, "Retorno=1");
            StringAssert.Contains(modificacion.Nuevo, "confirmado por la agencia por teléfono");
            StringAssert.Contains(modificacion.Nuevo, CONFIRMACION);
            StringAssert.Contains(modificacion.Nuevo, "Alfredo");

            Assert.IsNull(apuntes, "sin cambio de reembolso no se contabiliza nada");
        }

        [TestMethod]
        public async Task Confirmado_CambioDeReembolsoDeUnTramitadoSinFilaDiferida_ContabilizaComoModificarDatos()
        {
            // Tramitado sin fila de #742: su reembolso se contabilizó al tramitar, así que se deshace y se rehace.
            _ = Registrado(reembolso: 500M, estado: Constantes.Agencias.ESTADO_TRAMITADO);

            IHttpActionResult resultado = await controller.PutEnviosAgencia(249990, Envio(reembolso: 0M, estado: Constantes.Agencias.ESTADO_TRAMITADO),
                confirmadoConLaAgencia: true, confirmacionAgencia: CONFIRMACION);

            Assert.IsNotInstanceOfType(resultado, typeof(ResponseMessageResult));
            Assert.AreEqual("Reembolso", historia.Single().Campo);
            StringAssert.StartsWith(historia.Single().ValorAnterior, "500,00");
            // Deshago de los 500 € en _Reembolso (el nuevo es 0: no hay rehago), como «Modificar datos».
            Assert.IsNotNull(apuntes);
            Assert.AreEqual(1, apuntes.Count);
            Assert.AreEqual(500M, apuntes[0].Debe);
            Assert.AreEqual("_Reembolso", apuntes[0].Diario);
            A.CallTo(() => contabilidad.ContabilizarDiario(db, "1", "_Reembolso", A<string>.Ignored)).MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public async Task Confirmado_CambioDeReembolsoDeUnEnCursoConEtiquetaViva_GuardaYMarcaSinContabilizar()
        {
            // Regresión 04/12/26 (envío 251932 de CTT, pedido 932456): en curso con la etiqueta registrada en CTT y sin tramitar,
            // Alfredo lo pasa de 645,06 a 0 con la confirmación de la agencia. Sin tramitar no había nada contabilizado: se apuntó un
            // «Deshago» de 645,06 que descuadró la 55500092. Se guarda y queda marcado igual, pero sin un solo apunte.
            _ = Registrado(reembolso: 645.06M);

            IHttpActionResult resultado = await controller.PutEnviosAgencia(249990, Envio(reembolso: 0M),
                confirmadoConLaAgencia: true, confirmacionAgencia: CONFIRMACION);

            Assert.IsNotInstanceOfType(resultado, typeof(ResponseMessageResult));
            Assert.IsNotInstanceOfType(resultado, typeof(BadRequestErrorMessageResult));
            Assert.AreEqual(0M, controller.Marcados.Single().Reembolso, "el reembolso se guarda");
            Assert.AreEqual("Reembolso", historia.Single().Campo);
            StringAssert.StartsWith(historia.Single().ValorAnterior, "645,06");
            StringAssert.Contains(modificaciones.Single().Nuevo, CONFIRMACION);
            Assert.IsNull(apuntes, "sin tramitar no hay nada que deshacer");
            A.CallTo(() => contabilidad.CrearLineas(A<NVEntities>._, A<List<PreContabilidad>>._)).MustNotHaveHappened();
            A.CallTo(() => contabilidad.ContabilizarDiario(A<NVEntities>._, A<string>._, A<string>._, A<string>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task Confirmado_ReembolsoYaCobrado_400()
        {
            EnviosAgencia registrado = Registrado(reembolso: 500M);
            registrado.FechaPagoReembolso = new DateTime(2026, 10, 20);

            IHttpActionResult resultado = await controller.PutEnviosAgencia(249990, Envio(reembolso: 0M),
                confirmadoConLaAgencia: true, confirmacionAgencia: CONFIRMACION);

            Assert.IsInstanceOfType(resultado, typeof(BadRequestErrorMessageResult));
            A.CallTo(() => db.SaveChangesAsync()).MustNotHaveHappened();
        }

        // ---- Sugerencia 906 (30/10/26): el retorno de un pendiente «Recoger producto» solo lo quita el usuario ----

        private EnviosAgencia PendienteRecogerProducto()
            => Registrado(codigoBarras: null, estado: (short)Constantes.Agencias.ESTADO_PENDIENTE, reembolso: 0M, retorno: 1);

        private static EnviosAgencia ImpresoSinRetorno()
            => Envio(codigoBarras: "", estado: (short)Constantes.Agencias.ESTADO_EN_CURSO, reembolso: 0M, retorno: 0);

        [TestMethod]
        public async Task Pendiente_ConRetorno_PutSinRetornoYSinQuitarRetorno_ConservaElRetornoConHistoriaYElmah()
        {
            // Envío 250390: Nesto lo imprimía con Retorno = 0 sin que Andre tocara el combo.
            _ = PendienteRecogerProducto();
            var elmah = new List<Exception>();
            controller.RegistrarEnElmah = ex => elmah.Add(ex);
            EnviosAgencia enviado = ImpresoSinRetorno();

            IHttpActionResult resultado = await controller.PutEnviosAgencia(249990, enviado);

            Assert.IsNotInstanceOfType(resultado, typeof(BadRequestErrorMessageResult));
            Assert.AreEqual((short)1, enviado.Retorno, "Se graba con el retorno del pendiente");
            Assert.AreEqual((short)1, controller.Marcados.Single().Retorno);
            Assert.AreEqual("Retorno", historia.Single().Campo);
            Assert.AreEqual("1", historia.Single().ValorAnterior);
            StringAssert.Contains(historia.Single().Observaciones, "906");
            Assert.AreEqual(@"NUEVAVISION\Alfredo", historia.Single().Usuario);
            Assert.IsTrue(elmah.Any(e => e.Message.Contains("[Retorno pendiente 906]") && e.Message.Contains("249990")));
        }

        [TestMethod]
        public async Task Pendiente_ConRetorno_ElUsuarioLoQuitaAMano_SeGrabaSinRetorno()
        {
            _ = PendienteRecogerProducto();
            controller.RegistrarEnElmah = ex => { };
            EnviosAgencia enviado = ImpresoSinRetorno();

            _ = await controller.PutEnviosAgencia(249990, enviado, quitarRetorno: true);

            Assert.AreEqual((short)0, enviado.Retorno);
            Assert.AreEqual(0, historia.Count);
        }

        [TestMethod]
        public void QuitaElRetornoDelPendienteSinPedirlo_SoloPendienteConRetornoAMismaAgencia()
        {
            EnviosAgencia pendiente = Envio(codigoBarras: null, estado: -1, retorno: 1);
            Assert.IsTrue(EnviosAgenciasController.QuitaElRetornoDelPendienteSinPedirlo(pendiente, Envio(estado: 0, retorno: 0), false));
            Assert.IsFalse(EnviosAgenciasController.QuitaElRetornoDelPendienteSinPedirlo(pendiente, Envio(estado: 0, retorno: 0), true), "Lo pide el usuario");
            Assert.IsFalse(EnviosAgenciasController.QuitaElRetornoDelPendienteSinPedirlo(pendiente, Envio(estado: 0, retorno: 2), false), "No lo quita");
            Assert.IsFalse(EnviosAgenciasController.QuitaElRetornoDelPendienteSinPedirlo(pendiente,
                Envio(agencia: Constantes.Agencias.AGENCIA_INNOVATRANS, estado: -1, retorno: 0), false), "Cambia de agencia");
            Assert.IsFalse(EnviosAgenciasController.QuitaElRetornoDelPendienteSinPedirlo(Envio(estado: 0, retorno: 1), Envio(estado: 0, retorno: 0), false),
                "En curso: no es un pendiente");
            Assert.IsFalse(EnviosAgenciasController.QuitaElRetornoDelPendienteSinPedirlo(null, Envio(retorno: 0), false));
        }

        // ---- NestoAPI#785 (929609 / 250432): la etiqueta pendiente creada a 0 antes del picking ----

        private IDatosReembolsoEtiquetaPendiente datosReembolso;
        private readonly List<Exception> elmah785 = new List<Exception>();

        /// <summary>El pendiente de GLS a 0 (Andre, 30/10) y el PUT de Agencias de Nesto que lo registra (InsertarRegistro).</summary>
        private EnviosAgencia RegistrarPendienteACero(decimal calculado, bool aMano = false, decimal facturado = 0m, decimal reembolsoPendiente = 0m)
        {
            _ = Registrado(agencia: Constantes.Agencias.AGENCIA_GLS, codigoBarras: null, estado: (short)Constantes.Agencias.ESTADO_PENDIENTE, reembolso: reembolsoPendiente);
            datosReembolso = A.Fake<IDatosReembolsoEtiquetaPendiente>();
            A.CallTo(() => datosReembolso.ReembolsoCalculado("1", 929000)).Returns(calculado);
            A.CallTo(() => datosReembolso.ReembolsoCambiadoAMano(249990)).Returns(aMano);
            A.CallTo(() => datosReembolso.FacturadoContraReembolsoSinCobrar("1", 929000)).Returns(facturado);
            controller.DatosReembolsoPendiente = datosReembolso;
            controller.RegistrarEnElmah = ex => elmah785.Add(ex);
            return Envio(agencia: Constantes.Agencias.AGENCIA_GLS, codigoBarras: "61197140249990",
                estado: (short)Constantes.Agencias.ESTADO_EN_CURSO, reembolso: reembolsoPendiente);
        }

        [TestMethod]
        public async Task Pendiente785_ACeroYYaConPicking_AlRegistrarSeRecalculaConHistoriaYAviso()
        {
            EnviosAgencia enviado = RegistrarPendienteACero(calculado: 134.16m);

            HttpResponseMessage respuesta = await Respuesta(await controller.PutEnviosAgencia(249990, enviado));

            Assert.AreEqual(HttpStatusCode.OK, respuesta.StatusCode);
            Assert.AreEqual(134.16m, enviado.Reembolso);
            EnvioHistoria fila = historia.Single();
            Assert.AreEqual(249990, fila.NumeroEnvio);
            Assert.AreEqual("Reembolso", fila.Campo);
            Assert.AreEqual("0.00", fila.ValorAnterior);
            Assert.AreEqual(ReembolsoEtiquetaPendiente.OBSERVACIONES_RECALCULADO, fila.Observaciones);
            Assert.AreEqual("NUEVAVISION\\Alfredo", fila.Usuario);
            JObject cuerpo = JObject.Parse(await respuesta.Content.ReadAsStringAsync());
            Assert.AreEqual(134.16m, (decimal)cuerpo["Reembolso"]);
            StringAssert.Contains(cuerpo["Avisos"][0].ToString(), "134,16");
            Assert.IsTrue(elmah785.Any(e => e.Message.Contains("#785")));
        }

        [TestMethod]
        public async Task Pendiente785_CambiadoAMano_SeRespetaYSoloAvisa()
        {
            EnviosAgencia enviado = RegistrarPendienteACero(calculado: 134.16m, aMano: true);

            HttpResponseMessage respuesta = await Respuesta(await controller.PutEnviosAgencia(249990, enviado));

            Assert.AreEqual(HttpStatusCode.OK, respuesta.StatusCode);
            Assert.AreEqual(0m, enviado.Reembolso);
            Assert.AreEqual(0, historia.Count);
            StringAssert.Contains(JObject.Parse(await respuesta.Content.ReadAsStringAsync())["Avisos"][0].ToString(), "cambió a mano");
        }

        [TestMethod]
        public async Task Pendiente785_NoContraReembolso_SigueACeroSinAviso()
        {
            EnviosAgencia enviado = RegistrarPendienteACero(calculado: 0m, facturado: 0m);

            HttpResponseMessage respuesta = await Respuesta(await controller.PutEnviosAgencia(249990, enviado));

            Assert.AreEqual(HttpStatusCode.OK, respuesta.StatusCode);
            Assert.AreEqual(0m, enviado.Reembolso);
            Assert.AreEqual(0, historia.Count);
            Assert.AreEqual(0, JObject.Parse(await respuesta.Content.ReadAsStringAsync())["Avisos"].Count());
            Assert.IsFalse(elmah785.Any(e => e.Message.Contains("#785")));
        }

        [TestMethod]
        public async Task Pendiente785_ConImporte_NoSeToca()
        {
            EnviosAgencia enviado = RegistrarPendienteACero(calculado: 134.16m, reembolsoPendiente: 80m);

            HttpResponseMessage respuesta = await Respuesta(await controller.PutEnviosAgencia(249990, enviado));

            Assert.AreEqual(HttpStatusCode.OK, respuesta.StatusCode);
            Assert.AreEqual(80m, enviado.Reembolso);
            Assert.AreEqual(0, historia.Count);
            A.CallTo(datosReembolso).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task Pendiente785_LaPantallaTraeImporte_MandaElDeLaPantalla()
        {
            EnviosAgencia enviado = RegistrarPendienteACero(calculado: 134.16m);
            enviado.Reembolso = 120m;

            _ = await controller.PutEnviosAgencia(249990, enviado);

            Assert.AreEqual(120m, enviado.Reembolso);
            A.CallTo(datosReembolso).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task Pendiente785_ContraReembolsoYaFacturadoACero_409YNoGuarda()
        {
            // La etiqueta se registra cuando el pedido ya está facturado (929609: factura 13:21, etiqueta 13:57).
            EnviosAgencia enviado = RegistrarPendienteACero(calculado: 0m, facturado: 134.16m);

            HttpResponseMessage respuesta = await Respuesta(await controller.PutEnviosAgencia(249990, enviado));

            Assert.AreEqual(HttpStatusCode.Conflict, respuesta.StatusCode);
            JObject error = JObject.Parse(await respuesta.Content.ReadAsStringAsync());
            Assert.AreEqual(ReembolsoEtiquetaPendiente.CODIGO_REEMBOLSO_CERO, (string)error["Codigo"]);
            StringAssert.StartsWith((string)error["Message"], "El pedido es contra reembolso y la etiqueta lleva 0 €");
            A.CallTo(() => db.SaveChangesAsync()).MustNotHaveHappened();
            Assert.AreEqual(0, controller.Marcados.Count);
        }

        [TestMethod]
        public async Task Pendiente785_CambiarElReembolsoDelPendiente_DejaLaMarcaDeCambioManual()
        {
            _ = Registrado(agencia: Constantes.Agencias.AGENCIA_GLS, codigoBarras: null, estado: (short)Constantes.Agencias.ESTADO_PENDIENTE, reembolso: 134.16m);
            EnviosAgencia enviado = Envio(agencia: Constantes.Agencias.AGENCIA_GLS, codigoBarras: null,
                estado: (short)Constantes.Agencias.ESTADO_PENDIENTE, reembolso: 0m);

            _ = await controller.PutEnviosAgencia(249990, enviado);

            EnvioHistoria fila = historia.Single();
            Assert.AreEqual("134.16", fila.ValorAnterior);
            StringAssert.StartsWith(fila.Observaciones, ReembolsoEtiquetaPendiente.OBSERVACIONES_CAMBIO_MANUAL);
            Assert.IsTrue(ReembolsoEtiquetaPendiente.HayCambioManual(historia));
        }

        // ---- Carlos 04/12/26: pasar a tramitado a mano un envío con reembolso, no (no se contabilizaría nunca) ----

        [TestMethod]
        public async Task TramitarAMano_EnCursoATramitadoConReembolso_400YNoGuarda()
        {
            _ = Registrado(agencia: Constantes.Agencias.AGENCIA_GLS, codigoBarras: "61771001234567", reembolso: 645.06M);
            EnviosAgencia enviado = Envio(agencia: Constantes.Agencias.AGENCIA_GLS, codigoBarras: "61771001234567",
                estado: Constantes.Agencias.ESTADO_TRAMITADO, reembolso: 645.06M);

            IHttpActionResult resultado = await controller.PutEnviosAgencia(249990, enviado);

            BadRequestErrorMessageResult error = resultado as BadRequestErrorMessageResult;
            Assert.IsNotNull(error, "400 con el motivo");
            StringAssert.Contains(error.Message, "Tramítelo por el camino normal");
            Assert.AreEqual(0, controller.Marcados.Count);
            A.CallTo(() => db.SaveChangesAsync()).MustNotHaveHappened();
            Assert.AreEqual(0, historia.Count);
        }

        [TestMethod]
        public async Task TramitarAMano_ConReembolsoYConfirmadoConLaAgencia_TambienBloquea()
        {
            // Ni con la confirmación de la agencia (#725): el problema no es la agencia sino la contabilidad.
            _ = Registrado(reembolso: 500M);

            IHttpActionResult resultado = await controller.PutEnviosAgencia(249990, Envio(estado: Constantes.Agencias.ESTADO_TRAMITADO, reembolso: 300M),
                confirmadoConLaAgencia: true, confirmacionAgencia: CONFIRMACION);

            Assert.IsInstanceOfType(resultado, typeof(BadRequestErrorMessageResult));
            A.CallTo(() => db.SaveChangesAsync()).MustNotHaveHappened();
            A.CallTo(() => contabilidad.CrearLineas(A<NVEntities>._, A<List<PreContabilidad>>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task TramitarAMano_SinReembolso_SeGuardaComoSiempre()
        {
            _ = Registrado(agencia: Constantes.Agencias.AGENCIA_GLS, codigoBarras: "61771001234567", reembolso: 0M);
            EnviosAgencia enviado = Envio(agencia: Constantes.Agencias.AGENCIA_GLS, codigoBarras: "61771001234567",
                estado: Constantes.Agencias.ESTADO_TRAMITADO, reembolso: 0M);

            IHttpActionResult resultado = await controller.PutEnviosAgencia(249990, enviado);

            Assert.IsNotInstanceOfType(resultado, typeof(BadRequestErrorMessageResult));
            Assert.AreEqual(Constantes.Agencias.ESTADO_TRAMITADO, controller.Marcados.Single().Estado);
        }

        [TestMethod]
        public async Task TramitarAMano_YaTramitadoConReembolso_SeGuardaComoSiempre()
        {
            _ = Registrado(agencia: Constantes.Agencias.AGENCIA_GLS, codigoBarras: "61771001234567",
                estado: Constantes.Agencias.ESTADO_TRAMITADO, reembolso: 645.06M);
            EnviosAgencia enviado = Envio(agencia: Constantes.Agencias.AGENCIA_GLS, codigoBarras: "61771001234567",
                estado: Constantes.Agencias.ESTADO_TRAMITADO, reembolso: 645.06M);
            enviado.Observaciones = "Llamar antes";

            IHttpActionResult resultado = await controller.PutEnviosAgencia(249990, enviado);

            Assert.IsNotInstanceOfType(resultado, typeof(BadRequestErrorMessageResult));
            Assert.AreEqual(1, controller.Marcados.Count);
        }
    }
}
