using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Controllers;
using NestoAPI.Infraestructure.Campanas.OfertasParaTi;
using NestoAPI.Infraestructure.Clientes;
using NestoAPI.Infraestructure.CorreosPostCompra;
using NestoAPI.Infraestructure.Notificaciones;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Security.Claims;
using System.Security.Principal;
using System.Threading.Tasks;
using System.Web.Http;
using System.Web.Http.Controllers;
using System.Web.Http.Results;

namespace NestoAPI.Tests.Controllers
{
    [TestClass]
    public class OfertasParaTiControllersTests
    {
        private static readonly DateTime HOY = new DateTime(2026, 11, 26);

        private static OfertasClienteController Ofertas(IServicioOfertasCliente servicio, params Claim[] claims)
            => new OfertasClienteController(servicio)
            {
                RequestContext = new HttpRequestContext { Principal = new ClaimsPrincipal(new ClaimsIdentity(claims, "JWT")) },
                Hoy = () => HOY
            };

        [TestMethod]
        public async Task Ofertas_SinClaimCliente_401()
        {
            IServicioOfertasCliente servicio = A.Fake<IServicioOfertasCliente>();
            IHttpActionResult r = await Ofertas(servicio, new Claim("IsEmployee", "true")).GetOfertas();

            Assert.IsInstanceOfType(r, typeof(UnauthorizedResult));
            A.CallTo(() => servicio.Calcular(A<string>._, A<string>._, A<int?>._, A<PoliticaPreciosOcultos.NivelPrecios>._, A<DateTime>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task Ofertas_ElClienteSaleDelTokenYElNivelDePrecios()
        {
            IServicioOfertasCliente servicio = A.Fake<IServicioOfertasCliente>();
            var respuesta = new OfertasParaTiRespuestaDTO { HayOfertas = false, Campana = "Black Friday 2026" };
            A.CallTo(() => servicio.Calcular("15191", "Black Friday 2026", 4, PoliticaPreciosOcultos.NivelPrecios.SinDescuentos, HOY)).Returns(respuesta);

            IHttpActionResult r = await Ofertas(servicio, new Claim("cliente", " 15191 "),
                new Claim(PoliticaPreciosOcultos.CLAIM_NIVEL_PRECIOS, "SinDescuentos")).GetOfertas("Black Friday 2026", 4);

            Assert.AreSame(respuesta, ((OkNegotiatedContentResult<OfertasParaTiRespuestaDTO>)r).Content);
        }

        [TestMethod]
        public void Ofertas_Contrato_NombresDeCampo()
        {
            var dto = new OfertasParaTiRespuestaDTO
            {
                HayOfertas = true,
                Campana = "Black Friday 2026",
                Titulo = "Black Friday",
                FechaHasta = "2026-11-30",
                TextoHasta = "Hasta el lunes 30 de noviembre",
                Ofertas = new List<OfertaParaTiDTO>
                {
                    new OfertaParaTiDTO { Producto = "45929", Nombre = "Sicurezza BB Cream", Precio = 8.75m, PrecioAntes = 12.5m, Descuento = 0.3m,
                        CantidadSugerida = 2, Motivo = MotivosOfertaParaTi.TE_TOCA, Texto = "t" }
                }
            };
            JObject json = JObject.Parse(JsonConvert.SerializeObject(dto));
            foreach (string campo in new[] { "HayOfertas", "Campana", "Titulo", "FechaHasta", "TextoHasta", "PrecioOculto", "DescuentoOculto", "Total", "Mensaje", "HayMasOfertas", "Ofertas" })
            {
                Assert.IsNotNull(json[campo], campo);
            }
            JObject oferta = (JObject)json["Ofertas"][0];
            foreach (string campo in new[] { "Producto", "Nombre", "UrlFoto", "Familia", "Campana", "PrecioAntes", "Precio", "Descuento", "CantidadSugerida", "Motivo", "Texto" })
            {
                Assert.IsTrue(oferta.ContainsKey(campo), campo);
            }
            Assert.AreEqual("TeToca", (string)oferta["Motivo"]);
            Assert.AreEqual("2026-11-30", (string)json["FechaHasta"]);
        }

        // ---------------------------------------------------------------- push

        private static CampanasPushController Push(ServicioPushCampana servicio, params string[] roles)
            => new CampanasPushController(servicio)
            {
                RequestContext = new HttpRequestContext { Principal = new GenericPrincipal(new GenericIdentity(@"NUEVAVISION\Carlos", "Bearer"), roles) },
                Ahora = () => new DateTime(2026, 11, 26, 10, 0, 0)
            };

        [TestMethod]
        public async Task Push_SinPermiso_403DeUsted()
        {
            IHttpActionResult r = await Push(null, "Administración").PostPush(new PeticionCampanaPushDTO { Campana = "Black Friday 2026" });

            var contenido = (NegotiatedContentResult<string>)r;
            Assert.AreEqual(HttpStatusCode.Forbidden, contenido.StatusCode);
            Assert.AreEqual(ReglaPushCampana.MENSAJE_SIN_PERMISO, contenido.Content);
        }

        [TestMethod]
        public async Task Push_PeticionMal_400()
        {
            var nucleo = new ServicioOfertasParaTi(A.Fake<ILectorOfertasParaTi>(), A.Fake<IPuntuadorReposicion>());
            var servicio = new ServicioPushCampana(nucleo, A.Fake<IFuentePushCampana>(), A.Fake<IServicioNotificacionesPush>(), A.Fake<ICalculadorPreciosOferta>(),
                c => Task.FromResult("0"), p => Task.FromResult<string>(null));

            IHttpActionResult r = await Push(servicio, "Dirección").PostPush(new PeticionCampanaPushDTO());

            Assert.AreEqual(ReglaPushCampana.MENSAJE_SIN_CAMPANA, ((BadRequestErrorMessageResult)r).Message);
        }

        [TestMethod]
        public async Task Push_EnsayoPorDefecto_200SinEnviar()
        {
            ILectorOfertasParaTi lector = A.Fake<ILectorOfertasParaTi>();
            A.CallTo(() => lector.LeerFilasCampana(A<string>._, A<string>._, A<DateTime>._)).Returns(new List<FilaCampanaOferta>
            {
                new FilaCampanaOferta { Campana = "Black Friday 2026", Producto = "1", Descuento = 0.3m, AudienciaOferta = 1, Estado = 0, Nombre = "UNO",
                    FechaDesde = new DateTime(2026, 11, 25), FechaHasta = new DateTime(2026, 11, 30) }
            });
            A.CallTo(() => lector.LeerDisponibles(A<IReadOnlyCollection<string>>._)).Returns(new Dictionary<string, int> { { "1", 3 } });
            IPuntuadorReposicion puntuador = A.Fake<IPuntuadorReposicion>();
            A.CallTo(() => puntuador.ModeloDisponible()).Returns("m1-x");
            A.CallTo(() => puntuador.Puntuar(A<string>._, A<string>._, A<DateTime>._, A<IReadOnlyCollection<string>>._))
                .Returns(new Dictionary<string, float> { { "1", 0.4f } });
            ICalculadorPreciosOferta precios = A.Fake<ICalculadorPreciosOferta>();
            A.CallTo(() => precios.Calcular(A<string>._, A<string>._, A<string>._, A<string>._, A<string>._))
                .Returns(new PreciosOferta { Precio = 7, PrecioAntes = 10, Tarifa = 10 });
            IFuentePushCampana fuente = A.Fake<IFuentePushCampana>();
            A.CallTo(() => fuente.ClientesConConsejos()).Returns(new List<string> { "1000" });
            IServicioNotificacionesPush push = A.Fake<IServicioNotificacionesPush>();
            var servicio = new ServicioPushCampana(new ServicioOfertasParaTi(lector, puntuador), fuente, push, precios, c => Task.FromResult("0"),
                p => Task.FromResult<string>(null));

            IHttpActionResult r = await Push(servicio, "Informática").PostPush(new PeticionCampanaPushDTO { Campana = "Black Friday 2026" });

            RespuestaCampanaPushDTO respuesta = ((OkNegotiatedContentResult<RespuestaCampanaPushDTO>)r).Content;
            Assert.IsTrue(respuesta.Ensayo);
            Assert.AreEqual("Mira las ofertas del Black Friday que hemos elegido para ti.", respuesta.Mensajes.Single().Cuerpo);
            A.CallTo(() => push.EnviarConsejoACliente(A<string>._, A<string>._, A<NestoAPI.Models.NotificacionPushDTO>._)).MustNotHaveHappened();
            A.CallTo(() => fuente.Anotar(A<string>._, A<string>._)).MustNotHaveHappened();
            JObject json = JObject.Parse(JsonConvert.SerializeObject(respuesta));
            foreach (string campo in new[] { "Ensayo", "Campana", "Destinatarios", "ConOfertas", "SinOfertas", "Saltados", "Mensajes" })
            {
                Assert.IsNotNull(json[campo], campo);
            }
        }

        [TestMethod]
        public async Task Push_DeVerdad_202ConElTrabajoEncolado_YFueraDeHorario400SinEncolar()
        {
            var encolados = new List<string>();
            var nucleo = new ServicioOfertasParaTi(A.Fake<ILectorOfertasParaTi>(), A.Fake<IPuntuadorReposicion>());
            var servicio = new ServicioPushCampana(nucleo, A.Fake<IFuentePushCampana>(), A.Fake<IServicioNotificacionesPush>(), A.Fake<ICalculadorPreciosOferta>(),
                c => Task.FromResult("0"));
            CampanasPushController Controlador(DateTime ahora) => new CampanasPushController(servicio, (p, u) => { encolados.Add(p.Campana + "|" + u); return "42"; })
            {
                RequestContext = new HttpRequestContext { Principal = new GenericPrincipal(new GenericIdentity(@"NUEVAVISION\Carlos", "Bearer"), new[] { "Dirección" }) },
                Ahora = () => ahora
            };

            IHttpActionResult r = await Controlador(new DateTime(2026, 11, 26, 10, 0, 0)).PostPush(new PeticionCampanaPushDTO { Campana = " Black Friday 2026 " }, false);
            var aceptado = (NegotiatedContentResult<PushCampanaEncoladaDTO>)r;
            Assert.AreEqual(HttpStatusCode.Accepted, aceptado.StatusCode);
            Assert.AreEqual("42", aceptado.Content.JobId);
            Assert.AreEqual("Black Friday 2026", aceptado.Content.Campana);
            Assert.AreEqual(1, encolados.Count);

            IHttpActionResult tarde = await Controlador(new DateTime(2026, 11, 26, 22, 0, 0)).PostPush(new PeticionCampanaPushDTO { Campana = "Black Friday 2026" }, false);
            Assert.AreEqual(ReglaPushCampana.MENSAJE_FUERA_DE_HORARIO, ((BadRequestErrorMessageResult)tarde).Message);
            Assert.AreEqual(1, encolados.Count);
        }

        [TestMethod]
        public async Task Push_ConCuando_QuedaProgramadaParaEsaHora_SinEnviarAhora_YValidaContraEsaHora()
        {
            var encolados = new List<string>();
            var programados = new List<string>();
            var nucleo = new ServicioOfertasParaTi(A.Fake<ILectorOfertasParaTi>(), A.Fake<IPuntuadorReposicion>());
            var servicio = new ServicioPushCampana(nucleo, A.Fake<IFuentePushCampana>(), A.Fake<IServicioNotificacionesPush>(), A.Fake<ICalculadorPreciosOferta>(),
                c => Task.FromResult("0"));
            // Domingo 29/11 a las 22:30: ahora mismo estaría fuera de horario, pero se programa para el lunes a las 18:00
            var ahora = new DateTime(2026, 11, 29, 22, 30, 0);
            CampanasPushController Controlador() => new CampanasPushController(servicio,
                (p, u) => { encolados.Add(p.Campana); return "42"; },
                (p, u, c) => { programados.Add(p.Campana + "|" + u + "|" + c.ToString("yyyy-MM-dd HH:mm")); return "77"; })
            {
                RequestContext = new HttpRequestContext { Principal = new GenericPrincipal(new GenericIdentity(@"NUEVAVISION\Carlos", "Bearer"), new[] { "Dirección" }) },
                Ahora = () => ahora
            };
            var peticion = new PeticionCampanaPushDTO { Campana = " Black Friday 2026 " };

            IHttpActionResult r = await Controlador().PostPush(peticion, false, new DateTime(2026, 11, 30, 18, 0, 0));
            var aceptado = (NegotiatedContentResult<PushCampanaEncoladaDTO>)r;
            Assert.AreEqual(HttpStatusCode.Accepted, aceptado.StatusCode);
            Assert.AreEqual("77", aceptado.Content.JobId);
            Assert.AreEqual("2026-11-30 18:00", aceptado.Content.ProgramadaPara);
            StringAssert.Contains(aceptado.Content.Mensaje, "30/11/2026 a las 18:00");
            Assert.AreEqual(1, programados.Count);
            StringAssert.EndsWith(programados[0], "|2026-11-30 18:00");
            Assert.AreEqual(0, encolados.Count, "Con «cuando» no sale nada ahora");

            // La hora programada también tiene que estar en horario
            IHttpActionResult deNoche = await Controlador().PostPush(peticion, false, new DateTime(2026, 11, 30, 23, 0, 0));
            Assert.AreEqual(ReglaPushCampana.MENSAJE_FUERA_DE_HORARIO, ((BadRequestErrorMessageResult)deNoche).Message);

            // Una hora que ya ha pasado, o demasiado lejos: 400 (también en ensayo)
            IHttpActionResult pasada = await Controlador().PostPush(peticion, false, new DateTime(2026, 11, 29, 18, 0, 0));
            Assert.AreEqual(CampanasPushController.MENSAJE_CUANDO_PASADO, ((BadRequestErrorMessageResult)pasada).Message);
            IHttpActionResult pasadaEnsayo = await Controlador().PostPush(peticion, true, new DateTime(2026, 11, 29, 18, 0, 0));
            Assert.AreEqual(CampanasPushController.MENSAJE_CUANDO_PASADO, ((BadRequestErrorMessageResult)pasadaEnsayo).Message);
            IHttpActionResult lejos = await Controlador().PostPush(peticion, false, new DateTime(2026, 12, 20, 18, 0, 0));
            Assert.AreEqual(CampanasPushController.MENSAJE_CUANDO_LEJOS, ((BadRequestErrorMessageResult)lejos).Message);
            Assert.AreEqual(1, programados.Count);
            Assert.AreEqual(0, encolados.Count);
        }

        [TestMethod]
        public async Task Todas_ElClienteSaleDelToken_Y401SinEl()
        {
            IServicioOfertasCliente servicio = A.Fake<IServicioOfertasCliente>();
            var respuesta = new TodasOfertasParaTiRespuestaDTO { Campana = "Black Friday 2026", Desde = 20 };
            A.CallTo(() => servicio.Todas("15191", "Black Friday 2026", 20, 10, "Lisap", "champu", PoliticaPreciosOcultos.NivelPrecios.Completo, HOY)).Returns(respuesta);

            IHttpActionResult r = await Ofertas(servicio, new Claim("cliente", "15191")).GetTodas("Black Friday 2026", 20, 10, "Lisap", "champu");
            Assert.AreSame(respuesta, ((OkNegotiatedContentResult<TodasOfertasParaTiRespuestaDTO>)r).Content);

            IHttpActionResult sin = await Ofertas(servicio, new Claim("IsEmployee", "true")).GetTodas();
            Assert.IsInstanceOfType(sin, typeof(UnauthorizedResult));
        }

        [TestMethod]
        public void Todas_Contrato_NombresDeCampo()
        {
            var dto = new TodasOfertasParaTiRespuestaDTO { Campana = "Black Friday 2026", Familias = new List<FamiliaOfertasDTO> { new FamiliaOfertasDTO { Familia = "Lisap", Productos = 722 } } };
            JObject json = JObject.Parse(JsonConvert.SerializeObject(dto));
            foreach (string campo in new[] { "Campana", "Titulo", "FechaHasta", "TextoHasta", "PrecioOculto", "DescuentoOculto", "Desde", "Siguiente", "HayMas", "TotalCampana", "Familias", "Ofertas" })
            {
                Assert.IsTrue(json.ContainsKey(campo), campo);
            }
            Assert.AreEqual(722, (int)json["Familias"][0]["Productos"]);
        }
    }
}
