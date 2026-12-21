using System;
using System.Collections.Generic;
using System.Data.Entity;
using System.Data.Entity.Infrastructure;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Claims;
using System.Threading.Tasks;
using System.Web.Http.Results;
using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Controllers;
using NestoAPI.Infraestructure.Agencias;
using NestoAPI.Infraestructure.Agencias.CTT;
using NestoAPI.Models;
using Newtonsoft.Json.Linq;

namespace NestoAPI.Tests.Infrastructure.Agencias
{
    /// <summary>
    /// Novedad 1743 (21/12/26): el seguimiento de un envío dentro de Nesto. El historial de CTT se construye con los MISMOS campos que
    /// ya lee el seguimiento (type, code, description, event_date, detail.incident_type_name); NO se ha probado contra CTT real.
    /// </summary>
    [TestClass]
    public class SeguimientoEnvioEventosTests
    {
        private const string ALBARAN = "0082800082809800807576";

        private static JObject Evento(string tipo, string codigo, string descripcion, string fecha, string incidencia = null)
        {
            var detalle = new JObject { ["signee_name"] = "null" };
            if (incidencia != null)
            {
                detalle["incident_type_name"] = incidencia;
            }
            return new JObject
            {
                ["type"] = tipo,
                ["code"] = codigo,
                ["description"] = descripcion,
                ["event_date"] = fecha,
                ["detail"] = detalle
            };
        }

        private static string Historial(params JObject[] eventos)
            => new JObject
            {
                ["data"] = new JObject
                {
                    ["shipping_history"] = new JObject { ["item_code"] = ALBARAN + "001", ["events"] = new JArray(eventos.Cast<object>().ToArray()) },
                    ["shipping_code"] = ALBARAN
                },
                ["error"] = null
            }.ToString();

        private static ConfiguracionCTT Config() => new ConfiguracionCTT(
            "https://api-test.cttexpress.com/integrations/", "id", "secreto", "8090300001",
            new RemitenteCTT { Nombre = "NUEVA VISION S.A.", Telefono = "916281914", CodigoPostal = "28110", Poblacion = "ALGETE", Direccion = "C/ RIO TIETAR 11" });

        private static AgenciaRemotaCTT AgenciaQueResponde(int codigo, string cuerpo, out IClienteRestCTT cliente)
        {
            var falso = A.Fake<IClienteRestCTT>();
            A.CallTo(() => falso.EnviarAsync(A<HttpMethod>._, A<string>._, A<object>._, A<string>._))
                .Returns(Task.FromResult(new RespuestaCTT { Codigo = codigo, Cuerpo = cuerpo }));
            cliente = falso;
            return new AgenciaRemotaCTT(falso, Config());
        }

        // ---- El historial de CTT ----

        [TestMethod]
        public void CTT_LeerTodosLosEventos_TodosDelMasRecienteAlMasAntiguoConSuEstado()
        {
            // Como en ClienteRestCTT (DateParseHandling.None): las fechas llegan como texto ISO.
            JArray eventos = AgenciaRemotaCTT.EventosDeHistorial(new RespuestaCTT { Codigo = 200, Cuerpo = Historial(
                Evento("STATUS", "0000", "MANIFESTADO O GRABADO", "2026-09-17T09:25:52.546+00:00"),
                Evento("STATUS", "1600", "Failed Delivery", "2026-09-18T10:12:55.470+00:00", "Recipient Not Responding"),
                Evento("INFO", "X01", "Aviso al destinatario", "2026-09-18T11:00:00.000+00:00"),
                Evento("STATUS", "1500", "Out for Delivery", "2026-09-18T07:49:31.565+00:00")) });

            IReadOnlyList<EventoSeguimientoRemoto> resultado = AgenciaRemotaCTT.LeerTodosLosEventos(eventos);

            Assert.AreEqual(4, resultado.Count, "Todos, no solo los STATUS");
            CollectionAssert.AreEqual(new[] { "INFO X01", "1600", "1500", "0000" }, resultado.Select(e => e.Codigo).ToArray());
            Assert.AreEqual("Aviso al destinatario", resultado[0].Descripcion);
            Assert.IsNull(resultado[0].Estado, "Un evento que no es de estado no se traduce");
            Assert.AreEqual(EstadoEnvioSeguimiento.Incidentado, resultado[1].Estado);
            Assert.AreEqual("Recipient Not Responding", resultado[1].Detalle);
            Assert.AreEqual(EstadoEnvioSeguimiento.Tramitado, resultado[3].Estado);
            Assert.IsNull(resultado[3].Detalle);
            Assert.IsTrue(resultado.All(e => e.Lugar == null), "CTT no da el lugar en lo que leemos");
            Assert.AreEqual(new DateTime(2026, 9, 17, 9, 25, 52, 546, DateTimeKind.Utc).ToLocalTime(), resultado[3].Fecha);
        }

        [TestMethod]
        public void CTT_LeerTodosLosEventos_CodigoConocidoSinDescripcion_LaDeLaTablaYAnuladoSinEstado()
        {
            JArray eventos = new JArray(
                Evento("STATUS", "2400", "", "2026-09-24T08:00:00.000+00:00"),
                Evento("STATUS", "3000", "ENVÍO ANULADO", "2026-09-24T09:00:00.000+00:00"));

            IReadOnlyList<EventoSeguimientoRemoto> resultado = AgenciaRemotaCTT.LeerTodosLosEventos(eventos);

            Assert.AreEqual("3000", resultado[0].Codigo);
            Assert.IsNull(resultado[0].Estado, "Anulado no es un estado nuestro");
            Assert.AreEqual("NUEVO REPARTO", resultado[1].Descripcion);
        }

        [TestMethod]
        public void CTT_LeerTodosLosEventos_SinEventosONull_ListaVacia()
        {
            Assert.AreEqual(0, AgenciaRemotaCTT.LeerTodosLosEventos(null).Count);
            Assert.AreEqual(0, AgenciaRemotaCTT.LeerTodosLosEventos(new JArray()).Count);
        }

        [TestMethod]
        public async Task CTT_ConsultarEventos_MismaPeticionQueElSeguimiento()
        {
            AgenciaRemotaCTT agencia = AgenciaQueResponde(200, Historial(
                Evento("STATUS", "0000", "MANIFESTADO O GRABADO", "2026-09-17T09:25:52.546+00:00"),
                Evento("STATUS", "2100", "Delivered", "2026-09-19T10:20:34.173+00:00")), out IClienteRestCTT cliente);

            IReadOnlyList<EventoSeguimientoRemoto> eventos = await agencia.ConsultarEventosAsync(" " + ALBARAN + " ");

            Assert.AreEqual(2, eventos.Count);
            Assert.AreEqual(EstadoEnvioSeguimiento.Entregado, eventos[0].Estado);
            A.CallTo(() => cliente.EnviarAsync(HttpMethod.Get, AgenciaRemotaCTT.RUTA_SEGUIMIENTO + ALBARAN + "?view=APITRACK&showItems=false", null, "Seguimiento"))
                .MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public async Task CTT_ConsultarEventos_NoEncontrado_ListaVacia()
        {
            AgenciaRemotaCTT agencia = AgenciaQueResponde(404, "{}", out _);

            Assert.AreEqual(0, (await agencia.ConsultarEventosAsync(ALBARAN)).Count);
        }

        [TestMethod]
        public async Task CTT_ConsultarEventos_CupoAgotado_SubeLaExcepcionDeCupoSinIrAlListado()
        {
            AgenciaRemotaCTT agencia = AgenciaQueResponde(429, "Quota has been exceeded", out IClienteRestCTT cliente);

            await Assert.ThrowsExceptionAsync<CupoAgenciaAgotadoException>(() => agencia.ConsultarEventosAsync(ALBARAN));
            A.CallTo(() => cliente.EnviarAsync(A<HttpMethod>._, A<string>._, A<object>._, A<string>._)).MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public async Task CTT_ConsultarEventos_Error_AgenciaRemotaException()
        {
            AgenciaRemotaCTT agencia = AgenciaQueResponde(400, "{\"error\":\"mal\"}", out _);

            await Assert.ThrowsExceptionAsync<AgenciaRemotaException>(() => agencia.ConsultarEventosAsync(ALBARAN));
        }

        [TestMethod]
        public async Task CTT_ElDecoradorDeProduccionReenviaElHistorial()
        {
            AgenciaRemotaCTT interior = AgenciaQueResponde(200, Historial(
                Evento("STATUS", "0000", "MANIFESTADO O GRABADO", "2026-09-17T09:25:52.546+00:00")), out _);
            ISeguimientoAgenciaRemota decorada = new AgenciaRemotaCTTConReintentos(interior);

            var eventos = decorada as IEventosSeguimientoAgenciaRemota;

            Assert.IsNotNull(eventos, "Si el decorador no lo reenvía, en producción CTT no daría el historial");
            Assert.AreEqual(1, (await eventos.ConsultarEventosAsync(ALBARAN)).Count);
        }

        // ---- La regla de los mensajes ----

        [TestMethod]
        public void Regla_CadaResultadoSuMensaje()
        {
            Assert.AreEqual((true, true, (string)null), ReglaSeguimientoEnvio.Decidir(ResultadoEventosSeguimiento.ConEventos, "CTT"));
            Assert.AreEqual((false, false, "Esta agencia no da el detalle del seguimiento: se abre su página."),
                ReglaSeguimientoEnvio.Decidir(ResultadoEventosSeguimiento.AgenciaSinHistorial, "GLS"));
            Assert.AreEqual((false, false, "El envío todavía no tiene número de seguimiento."),
                ReglaSeguimientoEnvio.Decidir(ResultadoEventosSeguimiento.SinCodigo, "CTT"));
            Assert.AreEqual((false, true, "CTT no encuentra todavía este envío."),
                ReglaSeguimientoEnvio.Decidir(ResultadoEventosSeguimiento.NoEncontrado, " CTT "));
            Assert.AreEqual((false, true, "CTT no permite más consultas ahora mismo. Vuelva a intentarlo en unos minutos."),
                ReglaSeguimientoEnvio.Decidir(ResultadoEventosSeguimiento.CupoAgotado, "CTT"));
            Assert.AreEqual((false, true, "No se ha podido consultar a CTT: se cayó la conexión"),
                ReglaSeguimientoEnvio.Decidir(ResultadoEventosSeguimiento.Error, "CTT", "se cayó la conexión"));
            Assert.AreEqual((false, true, "La agencia no encuentra todavía este envío."),
                ReglaSeguimientoEnvio.Decidir(ResultadoEventosSeguimiento.NoEncontrado, null));
        }

        // ---- La consulta común ----

        private static SeguimientoEnvioDTO Envio(string codigo = ALBARAN)
            => new SeguimientoEnvioDTO { Numero = 252300, Agencia = 13, NombreAgencia = "CTT", CodigoSeguimiento = codigo, Estado = 1 };

        [TestMethod]
        public async Task Consulta_SinInterfaz_NoPreguntaYDiceQueSeAbreSuPagina()
        {
            SeguimientoEnvioDTO r = await ConsultaSeguimientoEnvio.ConsultarAsync(Envio(), null);

            Assert.IsFalse(r.TieneEventos);
            Assert.IsFalse(r.AgenciaConsultada);
            Assert.AreEqual(ReglaSeguimientoEnvio.MENSAJE_SIN_HISTORIAL, r.Mensaje);
            Assert.AreEqual(0, r.Eventos.Count);
        }

        [TestMethod]
        public async Task Consulta_SinCodigo_NoPreguntaALaAgencia()
        {
            var agencia = A.Fake<IEventosSeguimientoAgenciaRemota>();

            SeguimientoEnvioDTO r = await ConsultaSeguimientoEnvio.ConsultarAsync(Envio("  "), agencia);

            Assert.AreEqual(ReglaSeguimientoEnvio.MENSAJE_SIN_CODIGO, r.Mensaje);
            Assert.IsNull(r.CodigoSeguimiento);
            A.CallTo(() => agencia.ConsultarEventosAsync(A<string>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task Consulta_ConEventos_LosPasaConSuEstadoYSinMensaje()
        {
            var agencia = A.Fake<IEventosSeguimientoAgenciaRemota>();
            A.CallTo(() => agencia.ConsultarEventosAsync(ALBARAN)).Returns(Task.FromResult<IReadOnlyList<EventoSeguimientoRemoto>>(new List<EventoSeguimientoRemoto>
            {
                new EventoSeguimientoRemoto { Fecha = new DateTime(2026, 12, 19, 10, 0, 0), Codigo = "1600", Descripcion = "REPARTO FALLIDO", Detalle = "Ausente", Estado = EstadoEnvioSeguimiento.Incidentado },
                new EventoSeguimientoRemoto { Fecha = new DateTime(2026, 12, 18, 9, 0, 0), Codigo = "X", Descripcion = " " }
            }));

            SeguimientoEnvioDTO r = await ConsultaSeguimientoEnvio.ConsultarAsync(Envio(), agencia);

            Assert.IsTrue(r.TieneEventos);
            Assert.IsTrue(r.AgenciaConsultada);
            Assert.IsNull(r.Mensaje);
            Assert.AreEqual(2, r.Eventos.Count);
            Assert.AreEqual((short)3, r.Eventos[0].Estado);
            Assert.AreEqual("Ausente", r.Eventos[0].Detalle);
            Assert.AreEqual("X", r.Eventos[1].Descripcion, "Sin descripción, al menos el código");
            Assert.IsNull(r.Eventos[1].Estado);
        }

        [TestMethod]
        public async Task Consulta_ListaVacia_NoLoEncuentra()
        {
            var agencia = A.Fake<IEventosSeguimientoAgenciaRemota>();
            A.CallTo(() => agencia.ConsultarEventosAsync(ALBARAN)).Returns(Task.FromResult<IReadOnlyList<EventoSeguimientoRemoto>>(new List<EventoSeguimientoRemoto>()));

            SeguimientoEnvioDTO r = await ConsultaSeguimientoEnvio.ConsultarAsync(Envio(), agencia);

            Assert.IsFalse(r.TieneEventos);
            Assert.IsTrue(r.AgenciaConsultada);
            Assert.AreEqual("CTT no encuentra todavía este envío.", r.Mensaje);
        }

        [TestMethod]
        public async Task Consulta_CupoAgotado_MensajeYSinRegistrarError()
        {
            var agencia = A.Fake<IEventosSeguimientoAgenciaRemota>();
            A.CallTo(() => agencia.ConsultarEventosAsync(ALBARAN)).ThrowsAsync(new CupoAgenciaAgotadoException("429", TimeSpan.FromMinutes(2)));
            var errores = new List<Exception>();

            SeguimientoEnvioDTO r = await ConsultaSeguimientoEnvio.ConsultarAsync(Envio(), agencia, errores.Add);

            Assert.AreEqual("CTT no permite más consultas ahora mismo. Vuelva a intentarlo en unos minutos.", r.Mensaje);
            Assert.AreEqual(0, errores.Count, "El cupo es esperable: no va a ELMAH");
        }

        [TestMethod]
        public async Task Consulta_Error_MensajeYSeRegistra()
        {
            var agencia = A.Fake<IEventosSeguimientoAgenciaRemota>();
            A.CallTo(() => agencia.ConsultarEventosAsync(ALBARAN)).ThrowsAsync(new AgenciaRemotaException("CTT (Seguimiento): 500"));
            var errores = new List<Exception>();

            SeguimientoEnvioDTO r = await ConsultaSeguimientoEnvio.ConsultarAsync(Envio(), agencia, errores.Add);

            Assert.IsFalse(r.TieneEventos);
            Assert.AreEqual("No se ha podido consultar a CTT: CTT (Seguimiento): 500", r.Mensaje);
            Assert.AreEqual(1, errores.Count);
            StringAssert.Contains(errores[0].Message, "252300");
        }

        // ---- El endpoint ----

        private NVEntities db;
        private DbSet<EnviosAgencia> envios;
        private DbSet<AgenciaTransporte> agencias;
        private IFabricaAgenciasRemotas fabrica;
        private EnviosAgenciasController controller;

        private void PrepararControlador(EnviosAgencia envio, ISeguimientoAgenciaRemota agencia)
        {
            db = A.Fake<NVEntities>();
            envios = A.Fake<DbSet<EnviosAgencia>>(o => o.Implements<IQueryable<EnviosAgencia>>().Implements<IDbAsyncEnumerable<EnviosAgencia>>());
            agencias = A.Fake<DbSet<AgenciaTransporte>>(o => o.Implements<IQueryable<AgenciaTransporte>>().Implements<IDbAsyncEnumerable<AgenciaTransporte>>());
            A.CallTo(() => db.EnviosAgencias).Returns(envios);
            A.CallTo(() => db.AgenciasTransportes).Returns(agencias);
            A.CallTo(() => envios.FindAsync(A<object[]>._)).Returns(Task.FromResult<EnviosAgencia>(null));
            if (envio != null)
            {
                A.CallTo(() => envios.FindAsync(envio.Numero)).Returns(Task.FromResult(envio));
                A.CallTo(() => agencias.FindAsync(envio.Agencia)).Returns(Task.FromResult(new AgenciaTransporte { Numero = envio.Agencia, Nombre = "CTT  " }));
            }
            fabrica = A.Fake<IFabricaAgenciasRemotas>();
            if (envio != null)
            {
                A.CallTo(() => fabrica.CrearSeguimiento(envio.Agencia)).Returns(agencia);
            }
            controller = new EnviosAgenciasController(db, fabrica)
            {
                Request = new HttpRequestMessage { RequestUri = new Uri("http://localhost/api/EnviosAgencias/1/Seguimiento") }
            };
        }

        private static EnviosAgencia EnvioCtt() => new EnviosAgencia
        {
            Numero = 252300,
            Agencia = Constantes.Agencias.AGENCIA_CTT,
            Estado = Constantes.Agencias.ESTADO_TRAMITADO,
            CodigoBarras = ALBARAN + "  ",
            CodPostal = "28001",
            Pedido = 933000
        };

        [TestMethod]
        public async Task Endpoint_EnvioQueNoExiste_404()
        {
            PrepararControlador(null, null);

            Assert.IsInstanceOfType(await controller.GetSeguimientoEnvio(99), typeof(NotFoundResult));
        }

        [TestMethod]
        public async Task Endpoint_ClienteDeLaTienda_403()
        {
            PrepararControlador(EnvioCtt(), null);
            controller.User = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim("cliente", "15191") }, "Test"));

            var resultado = await controller.GetSeguimientoEnvio(252300);

            // SoloInterno() devuelve un NegotiatedContentResult de un tipo anónimo: el código, por reflexión.
            Assert.AreEqual(HttpStatusCode.Forbidden, resultado.GetType().GetProperty("StatusCode")?.GetValue(resultado));
            A.CallTo(() => envios.FindAsync(A<object[]>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task Endpoint_AgenciaConHistorial_200ConSusPasosYSinTocarElEnvio()
        {
            var agencia = A.Fake<ISeguimientoAgenciaRemota>(o => o.Implements<IEventosSeguimientoAgenciaRemota>());
            A.CallTo(() => ((IEventosSeguimientoAgenciaRemota)agencia).ConsultarEventosAsync(ALBARAN))
                .Returns(Task.FromResult<IReadOnlyList<EventoSeguimientoRemoto>>(new List<EventoSeguimientoRemoto>
                {
                    new EventoSeguimientoRemoto { Fecha = new DateTime(2026, 12, 19, 10, 0, 0), Codigo = "1500", Descripcion = "EN REPARTO", Estado = EstadoEnvioSeguimiento.Tramitado }
                }));
            EnviosAgencia envio = EnvioCtt();
            PrepararControlador(envio, agencia);

            var resultado = await controller.GetSeguimientoEnvio(envio.Numero) as OkNegotiatedContentResult<SeguimientoEnvioDTO>;

            Assert.IsNotNull(resultado);
            SeguimientoEnvioDTO r = resultado.Content;
            Assert.AreEqual(252300, r.Numero);
            Assert.AreEqual(Constantes.Agencias.AGENCIA_CTT, r.Agencia);
            Assert.AreEqual("CTT", r.NombreAgencia);
            Assert.AreEqual(ALBARAN, r.CodigoSeguimiento);
            Assert.IsTrue(r.TieneEventos);
            Assert.AreEqual("EN REPARTO", r.Eventos.Single().Descripcion);
            Assert.IsNull(r.Mensaje);
            Assert.AreEqual(Constantes.Agencias.ESTADO_TRAMITADO, envio.Estado, "Solo lectura: el estado no cambia");
            A.CallTo(() => agencia.ConsultarSeguimientoAsync(A<string>._)).MustNotHaveHappened();
            A.CallTo(() => db.SaveChangesAsync()).MustNotHaveHappened();
            A.CallTo(() => db.SaveChanges()).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task Endpoint_AgenciaSinHistorial_200ConElMensajeYElEnlace()
        {
            EnviosAgencia envio = EnvioCtt();
            PrepararControlador(envio, A.Fake<ISeguimientoAgenciaRemota>());

            SeguimientoEnvioDTO r = ((OkNegotiatedContentResult<SeguimientoEnvioDTO>)await controller.GetSeguimientoEnvio(envio.Numero)).Content;

            Assert.IsFalse(r.TieneEventos);
            Assert.IsFalse(r.AgenciaConsultada);
            Assert.AreEqual(ReglaSeguimientoEnvio.MENSAJE_SIN_HISTORIAL, r.Mensaje);
        }

        [TestMethod]
        public async Task Endpoint_CupoAgotado_200ConElMensajeNoUnError()
        {
            var agencia = A.Fake<ISeguimientoAgenciaRemota>(o => o.Implements<IEventosSeguimientoAgenciaRemota>());
            A.CallTo(() => ((IEventosSeguimientoAgenciaRemota)agencia).ConsultarEventosAsync(A<string>._))
                .ThrowsAsync(new CupoAgenciaAgotadoException("429", null));
            EnviosAgencia envio = EnvioCtt();
            PrepararControlador(envio, agencia);

            var resultado = await controller.GetSeguimientoEnvio(envio.Numero) as OkNegotiatedContentResult<SeguimientoEnvioDTO>;

            Assert.IsNotNull(resultado, "Un corte de la agencia no es un error de la API");
            Assert.IsTrue(resultado.Content.AgenciaConsultada);
            Assert.AreEqual("CTT no permite más consultas ahora mismo. Vuelva a intentarlo en unos minutos.", resultado.Content.Mensaje);
        }
    }
}
