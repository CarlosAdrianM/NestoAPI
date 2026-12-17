using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Controllers;
using NestoAPI.Infraestructure.Buscador.Asesor;
using NestoAPI.Infraestructure.Club;
using NestoAPI.Infraestructure.Productos;
using NestoAPI.Infraestructure.Seguridad;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Claims;
using System.Security.Principal;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Http;

namespace NestoAPI.Tests.Infrastructure.Buscador.Asesor
{
    [TestClass]
    public class ReglaLimitesClientesAsesorTests
    {
        private static readonly DateTime AHORA = new DateTime(2027, 2, 10, 12, 0, 0);

        private static NivelVigenteClub Club(NivelClub nivel, bool sabido = true, bool suspendido = false) =>
            new NivelVigenteClub { Nivel = nivel, Sabido = sabido, Suspendido = suspendido };

        private static SituacionClienteAsesor Nueva(NivelVigenteClub club, int preguntasHoy = 0, decimal gasto = 0m) =>
            new SituacionClienteAsesor { Club = club, EsNueva = true, PreguntasNuevasHoy = preguntasHoy, Ahora = AHORA, GastoClientesHoy = gasto };

        private static SituacionClienteAsesor Seguida(NivelVigenteClub club, int mensajes, int diasDesdeUltimo) =>
            new SituacionClienteAsesor { Club = club, EsNueva = false, MensajesConversacion = mensajes, UltimaActividadConversacion = AHORA.AddDays(-diasDesdeUltimo), Ahora = AHORA };

        [TestMethod]
        public void TresNiveles_PreguntasDelDia_5_20_50()
        {
            ParametrosClientesAsesor p = new ParametrosClientesAsesor();
            DecisionLimitesAsesor resto = ReglaLimitesClientesAsesor.Decidir(p, Nueva(Club(NivelClub.Ninguno), 4));
            Assert.IsTrue(resto.Puede);
            Assert.AreEqual(5, resto.TopeDia);
            Assert.AreEqual(0, resto.PreguntasRestantes, "La quinta: no le queda ninguna más");
            Assert.AreEqual("", resto.NivelClub);
            Assert.IsFalse(ReglaLimitesClientesAsesor.Decidir(p, Nueva(Club(NivelClub.Ninguno), 5)).Puede);

            DecisionLimitesAsesor oro = ReglaLimitesClientesAsesor.Decidir(p, Nueva(Club(NivelClub.Oro), 5));
            Assert.IsTrue(oro.Puede);
            Assert.AreEqual(20, oro.TopeDia);
            Assert.AreEqual(14, oro.PreguntasRestantes);
            Assert.AreEqual("Oro", oro.NivelClub);
            Assert.IsFalse(ReglaLimitesClientesAsesor.Decidir(p, Nueva(Club(NivelClub.Oro), 20)).Puede);

            DecisionLimitesAsesor platino = ReglaLimitesClientesAsesor.Decidir(p, Nueva(Club(NivelClub.Platino), 49));
            Assert.IsTrue(platino.Puede);
            Assert.AreEqual(50, platino.TopeDia);
            Assert.AreEqual("Platino", platino.NivelClub);
            DecisionLimitesAsesor tope = ReglaLimitesClientesAsesor.Decidir(p, Nueva(Club(NivelClub.Platino), 50));
            Assert.IsFalse(tope.Puede);
            Assert.AreEqual(ReglaLimitesClientesAsesor.CODIGO_TOPE_DIA, tope.Codigo);
            Assert.AreEqual(429, tope.Estado);
        }

        [TestMethod]
        public void TresNiveles_MensajesSeguidos_6_15_SinTope()
        {
            ParametrosClientesAsesor p = new ParametrosClientesAsesor();
            Assert.IsTrue(ReglaLimitesClientesAsesor.Decidir(p, Seguida(Club(NivelClub.Ninguno), 5, 0)).Puede);
            DecisionLimitesAsesor resto = ReglaLimitesClientesAsesor.Decidir(p, Seguida(Club(NivelClub.Ninguno), 6, 0));
            Assert.IsFalse(resto.Puede);
            Assert.AreEqual(ReglaLimitesClientesAsesor.CODIGO_TOPE_CONVERSACION, resto.Codigo);
            Assert.IsTrue(ReglaLimitesClientesAsesor.Decidir(p, Seguida(Club(NivelClub.Oro), 14, 0)).Puede);
            Assert.IsFalse(ReglaLimitesClientesAsesor.Decidir(p, Seguida(Club(NivelClub.Oro), 15, 0)).Puede);
            Assert.IsTrue(ReglaLimitesClientesAsesor.Decidir(p, Seguida(Club(NivelClub.Platino), 500, 0)).Puede, "Platino: sin tope propio");
        }

        [TestMethod]
        public void TresNiveles_Retomar_7Dias_3Meses_UnAnio()
        {
            ParametrosClientesAsesor p = new ParametrosClientesAsesor();
            Assert.IsTrue(ReglaLimitesClientesAsesor.Decidir(p, Seguida(Club(NivelClub.Ninguno), 1, 7)).Puede);
            DecisionLimitesAsesor caducada = ReglaLimitesClientesAsesor.Decidir(p, Seguida(Club(NivelClub.Ninguno), 1, 8));
            Assert.IsFalse(caducada.Puede);
            Assert.AreEqual(ReglaLimitesClientesAsesor.CODIGO_CONVERSACION_CADUCADA, caducada.Codigo);
            Assert.AreEqual(409, caducada.Estado);
            StringAssert.Contains(caducada.Mensaje, "7 días");
            Assert.IsTrue(ReglaLimitesClientesAsesor.Decidir(p, Seguida(Club(NivelClub.Oro), 1, 90)).Puede);
            StringAssert.Contains(ReglaLimitesClientesAsesor.Decidir(p, Seguida(Club(NivelClub.Oro), 1, 91)).Mensaje, "3 meses");
            Assert.IsTrue(ReglaLimitesClientesAsesor.Decidir(p, Seguida(Club(NivelClub.Platino), 1, 365)).Puede);
            StringAssert.Contains(ReglaLimitesClientesAsesor.Decidir(p, Seguida(Club(NivelClub.Platino), 1, 366)).Mensaje, "un año");
        }

        [TestMethod]
        public void ClubApagado_Suspendida_SinSaberse_SonElResto()
        {
            ParametrosClientesAsesor p = new ParametrosClientesAsesor();
            Assert.AreEqual(NivelLimitesAsesor.Resto, ReglaLimitesClientesAsesor.Nivel(Club(NivelClub.Platino, sabido: false)), "Club apagado o antes de la fecha");
            Assert.AreEqual(NivelLimitesAsesor.Resto, ReglaLimitesClientesAsesor.Nivel(Club(NivelClub.Oro, suspendido: true)), "Suspendida");
            Assert.AreEqual(NivelLimitesAsesor.Resto, ReglaLimitesClientesAsesor.Nivel(null), "Sin saberse (fallo o más de 1,5 s)");
            Assert.AreEqual(5, ReglaLimitesClientesAsesor.Decidir(p, Nueva(null)).TopeDia);
            Assert.AreEqual("", ReglaLimitesClientesAsesor.Decidir(p, Nueva(Club(NivelClub.Oro, suspendido: true))).NivelClub);
        }

        [TestMethod]
        public void AlResto_SoloSeLeHablaDelClubSiEstaEnVigor()
        {
            ParametrosClientesAsesor p = new ParametrosClientesAsesor();
            StringAssert.Contains(ReglaLimitesClientesAsesor.Decidir(p, Nueva(Club(NivelClub.Ninguno), 5)).Mensaje, "Club Oro y Platino");
            Assert.IsFalse(ReglaLimitesClientesAsesor.Decidir(p, Nueva(Club(NivelClub.Ninguno, sabido: false), 5)).Mensaje.Contains("Club"), "Apagado: ni se menciona");
            Assert.IsFalse(ReglaLimitesClientesAsesor.Decidir(p, Nueva(null, 5)).Mensaje.Contains("Club"));
            Assert.IsFalse(ReglaLimitesClientesAsesor.Decidir(p, Nueva(Club(NivelClub.Oro, suspendido: true), 5)).Mensaje.Contains("Club"), "La suspendida ya lo conoce");
            Assert.IsFalse(ReglaLimitesClientesAsesor.Decidir(p, Nueva(Club(NivelClub.Oro), 20)).Mensaje.Contains("Club"));
            StringAssert.StartsWith(ReglaLimitesClientesAsesor.Decidir(p, Nueva(Club(NivelClub.Oro), 20)).Mensaje, "Ya ha hecho hoy sus 20 preguntas");
        }

        [TestMethod]
        public void GastoDeLosClientes_SeCortaPorOrden_Resto70_Oro90_Platino100()
        {
            ParametrosClientesAsesor p = new ParametrosClientesAsesor { GastoDiaUsd = 10m };
            bool Puede(NivelClub n, decimal gasto) => ReglaLimitesClientesAsesor.Decidir(p, Nueva(Club(n), 0, gasto)).Puede;

            Assert.IsTrue(Puede(NivelClub.Ninguno, 6.99m) && Puede(NivelClub.Oro, 6.99m) && Puede(NivelClub.Platino, 6.99m));
            Assert.IsFalse(Puede(NivelClub.Ninguno, 7m), "Al 70 %, el resto");
            Assert.IsTrue(Puede(NivelClub.Oro, 7m) && Puede(NivelClub.Platino, 7m));
            Assert.IsFalse(Puede(NivelClub.Oro, 9m), "Al 90 %, Oro");
            Assert.IsTrue(Puede(NivelClub.Platino, 9m));
            Assert.IsFalse(Puede(NivelClub.Platino, 10m), "Al 100 %, Platino");
            DecisionLimitesAsesor d = ReglaLimitesClientesAsesor.Decidir(p, Nueva(Club(NivelClub.Ninguno), 0, 7m));
            Assert.AreEqual(ReglaLimitesClientesAsesor.CODIGO_TOPE_GASTO, d.Codigo);
            Assert.AreEqual(429, d.Estado);
        }

        [TestMethod]
        public void Parametros_SinFilaLosAprobados()
        {
            Assert.IsFalse(ReglaLimitesClientesAsesor.InterpretarAbierto(null), "Sin fila = cerrado");
            Assert.IsTrue(ReglaLimitesClientesAsesor.InterpretarAbierto("Encendido"));
            Assert.IsNull(ReglaLimitesClientesAsesor.InterpretarMensajes(null, null));
            Assert.AreEqual(6, ReglaLimitesClientesAsesor.InterpretarMensajes(null, 6));
            Assert.IsNull(ReglaLimitesClientesAsesor.InterpretarMensajes("0", 6));
            Assert.AreEqual(0.7m, ReglaLimitesClientesAsesor.InterpretarUmbral("70", 0.5m));
            Assert.AreEqual(0.9m, ReglaLimitesClientesAsesor.InterpretarUmbral("0,9", 0.5m));
            Assert.AreEqual(0.5m, ReglaLimitesClientesAsesor.InterpretarUmbral("x", 0.5m));
            Assert.AreEqual(5m, new ParametrosClientesAsesor().GastoDiaUsd);
        }
    }

    [TestClass]
    public class ClientesTiendaAsesorTests
    {
        private IRepositorioAsesor repo;
        private IClienteIaAsesor ia;
        private IParametrosAsesor parametros;
        private IProveedorCatalogoAsesor catalogo;
        private MensajeAsesorNuevo guardado;
        private NivelVigenteClub club;
        private string clientePedido;
        private ParametrosClientesAsesor clientes;

        [TestInitialize]
        public void Inicializar()
        {
            repo = A.Fake<IRepositorioAsesor>();
            ia = A.Fake<IClienteIaAsesor>();
            parametros = A.Fake<IParametrosAsesor>();
            catalogo = A.Fake<IProveedorCatalogoAsesor>();
            clientes = new ParametrosClientesAsesor { Abierto = true };
            club = new NivelVigenteClub { Nivel = NivelClub.Oro, Sabido = true };
            A.CallTo(() => parametros.PreguntasDia()).Returns(200);
            A.CallTo(() => parametros.GastoDiaUsd()).Returns(5m);
            A.CallTo(() => parametros.Modelo()).Returns("gpt-4.1-mini");
            A.CallTo(() => parametros.Modo()).Returns(ModoAsesor.Gestion);
            A.CallTo(() => parametros.Clientes()).ReturnsLazily(() => clientes);
            A.CallTo(() => catalogo.ObtenerAsync()).Returns(DatosPruebaAsesor.Catalogo(DatosPruebaAsesor.Producto("1", "Crema Uno")));
            A.CallTo(() => repo.GuardarMensajeAsync(A<MensajeAsesorNuevo>._)).Invokes((MensajeAsesorNuevo m) => guardado = m).Returns(9);
            A.CallTo(() => repo.PreguntasNuevasHoyClienteAsync(A<string>._)).Returns(3);
            A.CallTo(() => ia.EmbeddingsAsync(A<string>._, A<IList<string>>._)).Returns(new RespuestaEmbeddingsIa { Vectores = new List<float[]> { new[] { 1f, 0f, 0f, 0f }, new[] { 1f, 0f, 0f, 0f } } });
            A.CallTo(() => ia.ChatJsonAsync(A<string>._, A<string>._, A<string>._, A<int>._)).Returns(new RespuestaChatIa { Contenido = "{\"opciones\":[{\"ref\":\"1\",\"por_que\":\"x\"}]}" });
            A.CallTo(() => ia.ChatJsonAsync(A<string>._, "instrucciones de prueba CLASE", A<string>._, A<int>._)).Returns(new RespuestaChatIa { Contenido = "{\"tipo\":\"recomendar\"}" });
        }

        private ServicioAsesorBuscador Servicio() => new ServicioAsesorBuscador(repo, catalogo, ia, parametros, null, _ => { },
            c => { clientePedido = c; return Task.FromResult(club); });

        private static IPrincipal Cliente(string cliente = "12345") =>
            new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim(ClaimTypes.Name, "clienta@correo.es"), new Claim("cliente", cliente) }, "prueba"));

        private BuscadorAsesorController Controlador(IPrincipal usuario) =>
            new BuscadorAsesorController(Servicio, parametros, null, catalogo, null, null, _ => { })
            {
                Request = new HttpRequestMessage(),
                Configuration = new HttpConfiguration(),
                User = usuario
            };

        private static async Task<HttpResponseMessage> Ejecutar(Task<IHttpActionResult> r) => await (await r).ExecuteAsync(CancellationToken.None);

        [TestMethod]
        public async Task InterruptorSinFila_Clientes403ComoAhora_AunqueSeaEmpleados()
        {
            clientes = new ParametrosClientesAsesor();
            A.CallTo(() => parametros.Modo()).Returns(ModoAsesor.Empleados);
            HttpResponseMessage r = await Ejecutar(Controlador(Cliente()).PostPreguntar(new PreguntarAsesorDTO { Pregunta = "crema" }));
            Assert.AreEqual(HttpStatusCode.Forbidden, r.StatusCode);
            StringAssert.Contains(await r.Content.ReadAsStringAsync(), "no está disponible para clientes de la tienda");
            Assert.AreEqual(HttpStatusCode.Forbidden, (await Controlador(Cliente()).GetPuede().ExecuteAsync(CancellationToken.None)).StatusCode);
            A.CallTo(() => ia.ChatJsonAsync(A<string>._, A<string>._, A<string>._, A<int>._)).MustNotHaveHappened();
            Assert.IsTrue(typeof(BuscadorAsesorController).GetMethod(nameof(BuscadorAsesorController.GetEstado))
                .GetCustomAttributes(typeof(AbiertoAClientesTiendaAttribute), true).Length == 0, "La gestión sigue cerrada siempre");
        }

        [TestMethod]
        public async Task Abierto_TokenDeLaTiendaSinCliente_403EnLasTres_SinLlamarAlServicio()
        {
            bool llamado = false;
            Func<ServicioAsesorBuscador> servicio = () => { llamado = true; return Servicio(); };
            IPrincipal[] tokens =
            {
                new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim(ClaimTypes.Name, "clienta@correo.es"), new Claim("nif", "00000000T"), new Claim("cliente", "") }, "prueba")),
                new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim(ClaimTypes.Name, "clienta@correo.es"), new Claim("nif", "00000000T"), new Claim("cliente", "   ") }, "prueba")),
                new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim(ClaimTypes.Name, "clienta@correo.es"), new Claim("nif", "00000000T") }, "prueba"))
            };
            foreach (IPrincipal token in tokens)
            {
                BuscadorAsesorController c() => new BuscadorAsesorController(servicio, parametros, null, catalogo, null, null, _ => { })
                {
                    Request = new HttpRequestMessage(),
                    Configuration = new HttpConfiguration(),
                    User = token
                };
                Assert.AreEqual(HttpStatusCode.Forbidden, (await Ejecutar(c().PostPreguntar(new PreguntarAsesorDTO { Pregunta = "crema" }))).StatusCode);
                Assert.AreEqual(HttpStatusCode.Forbidden, (await c().GetPuede().ExecuteAsync(CancellationToken.None)).StatusCode);
                Assert.AreEqual(HttpStatusCode.Forbidden, (await Ejecutar(c().PostValoracion(9, new ValoracionAsesorDTO { Nota = "Bien" }))).StatusCode);
            }
            Assert.IsFalse(llamado, "Ni se llega al servicio: si no, contaría como un empleado (su tope y su gasto)");
            A.CallTo(() => repo.PreguntasHoyAsync(A<string>._)).MustNotHaveHappened();
            A.CallTo(() => ia.ChatJsonAsync(A<string>._, A<string>._, A<string>._, A<int>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task Abierto_ElClienteEsElDelToken_YLaRespuestaTraeSuCuota()
        {
            HttpResponseMessage r = await Ejecutar(Controlador(Cliente("12345")).PostPreguntar(new PreguntarAsesorDTO { Pregunta = "crema" }));
            Assert.AreEqual(HttpStatusCode.OK, r.StatusCode);
            Assert.AreEqual("12345", clientePedido);
            Assert.AreEqual("12345", guardado.Cliente);
            RespuestaPreguntarAsesorDTO dto = await r.Content.ReadAsAsync<RespuestaPreguntarAsesorDTO>();
            Assert.AreEqual("Oro", dto.NivelClub);
            Assert.AreEqual(20, dto.TopeDia);
            Assert.AreEqual(16, dto.PreguntasRestantes, "20 - 3 de hoy - esta");
            Assert.IsNull(dto.Detalle, "Un cliente nunca ve el detalle");
            A.CallTo(() => repo.PreguntasHoyAsync(A<string>._)).MustNotHaveHappened();
            A.CallTo(() => repo.GastoHoyAsync()).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task Tope_429ConSuMensaje_SinGastar()
        {
            club = new NivelVigenteClub { Nivel = NivelClub.Ninguno, Sabido = true };
            A.CallTo(() => repo.PreguntasNuevasHoyClienteAsync("12345")).Returns(5);
            HttpResponseMessage r = await Ejecutar(Controlador(Cliente()).PostPreguntar(new PreguntarAsesorDTO { Pregunta = "crema" }));
            Assert.AreEqual((HttpStatusCode)429, r.StatusCode);
            string cuerpo = await r.Content.ReadAsStringAsync();
            StringAssert.Contains(cuerpo, ReglaLimitesClientesAsesor.CODIGO_TOPE_DIA);
            StringAssert.Contains(cuerpo, "Club Oro y Platino");
            A.CallTo(() => ia.ChatJsonAsync(A<string>._, A<string>._, A<string>._, A<int>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task ConversacionCaducada_409_YLaDeOtroCliente_404()
        {
            Guid charla = Guid.NewGuid();
            A.CallTo(() => repo.LeerCharlaAsync(charla)).Returns(new CharlaAsesor
            {
                Id = charla,
                Usuario = "clienta@correo.es",
                Cliente = "12345",
                Mensajes = 2,
                UltimaActividad = DateTime.Now.AddDays(-100)
            });
            HttpResponseMessage r = await Ejecutar(Controlador(Cliente("12345")).PostPreguntar(new PreguntarAsesorDTO { Charla = charla, Pregunta = "¿y para el día?" }));
            Assert.AreEqual(HttpStatusCode.Conflict, r.StatusCode, "Oro: 3 meses");
            StringAssert.Contains(await r.Content.ReadAsStringAsync(), ReglaLimitesClientesAsesor.CODIGO_CONVERSACION_CADUCADA);

            HttpResponseMessage otra = await Ejecutar(Controlador(Cliente("99999")).PostPreguntar(new PreguntarAsesorDTO { Charla = charla, Pregunta = "hola" }));
            Assert.AreEqual(HttpStatusCode.NotFound, otra.StatusCode);
        }

        [TestMethod]
        public async Task NivelQueFalla_CuentaComoElResto_YNuncaLanza()
        {
            ServicioAsesorBuscador s = new ServicioAsesorBuscador(repo, catalogo, ia, parametros, null, _ => { }, _ => throw new InvalidOperationException("BD"));
            RespuestaPreguntarAsesorDTO r = await s.PreguntarAsync(null, "crema", "clienta@correo.es", false, "12345");
            Assert.AreEqual("", r.NivelClub);
            Assert.AreEqual(5, r.TopeDia);
            Assert.AreEqual(1, r.PreguntasRestantes);
        }

        [TestMethod]
        public async Task Empleado_SuTopeDeSiempre_YSinNivel()
        {
            A.CallTo(() => repo.PreguntasHoyAsync("NUEVAVISION\\prueba")).Returns(10);
            RespuestaPreguntarAsesorDTO r = await Servicio().PreguntarAsync(null, "crema", "NUEVAVISION\\prueba", false);
            Assert.IsNull(r.NivelClub);
            Assert.AreEqual(200, r.TopeDia);
            Assert.AreEqual(189, r.PreguntasRestantes);
            Assert.IsNull(guardado.Cliente);
            Assert.IsNull(clientePedido, "A un empleado no se le busca el club");
            A.CallTo(() => repo.GastoHoyClientesAsync()).MustNotHaveHappened();
        }

        [TestMethod]
        public void MismoUsuario_ComparaComoSeGuarda()
        {
            string largo = new string('a', 60) + "@correo.es";
            Assert.IsTrue(ServicioAsesorBuscador.MismoUsuario(largo.Substring(0, 50), largo));
            Assert.IsFalse(ServicioAsesorBuscador.MismoUsuario("otra", largo));
        }
    }
}
