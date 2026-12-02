using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Controllers;
using NestoAPI.Infraestructure;
using NestoAPI.Infraestructure.PedidosVenta.Autorizaciones;
using NestoAPI.Models;
using NestoAPI.Models.PedidosVenta;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Claims;
using System.Security.Principal;
using System.Threading.Tasks;
using System.Web.Http;
using System.Web.Http.Results;

namespace NestoAPI.Tests.Infraestructure.PedidosVenta
{
    // Incidencia 1556 (02/12/26): una petición de autorización pendiente que parece la misma que otra ya autorizada.
    [TestClass]
    public class AutorizacionDuplicadaTests
    {
        private static readonly DateTime ahora = new DateTime(2026, 12, 2, 10, 0, 0);
        private static readonly DateTime alas1249 = new DateTime(2026, 11, 27, 12, 49, 0);
        private static readonly DateTime alas1251 = new DateTime(2026, 11, 27, 12, 51, 0);

        private IRepositorioAutorizacionesPedido repositorio;
        private IDestinatariosAutorizacionPedido destinatarios;
        private IAvisosAutorizacionPedido avisos;

        private static IPrincipal Usuario(string nombre, params string[] grupos)
        {
            var claims = new List<Claim> { new Claim(ClaimTypes.Name, nombre) };
            claims.AddRange(grupos.Select(g => new Claim(ClaimTypes.Role, "NUEVAVISION\\" + g)));
            return new ClaimsPrincipal(new ClaimsIdentity(claims, "prueba"));
        }

        private ServicioAutorizacionesPedido Servicio() => new ServicioAutorizacionesPedido(repositorio, destinatarios, avisos,
            (p, u) => new RespuestaValidacion { ValidacionSuperada = false }, (e, u, c) => null, (p, fallback) => p?.Identity?.Name ?? fallback, () => ahora);

        /// <summary>Las 17 líneas del caso real (referencias y cantidades inventadas pero iguales en las dos peticiones).</summary>
        private static List<(string producto, int cantidad, decimal descuento)> LineasCaso(decimal descuentoCambiado = 0)
        {
            var lineas = new List<(string, int, decimal)>();
            for (int i = 0; i < 17; i++)
            {
                lineas.Add(((17000 + i).ToString(), 1 + (i % 3), i < 2 ? descuentoCambiado : 0));
            }
            return lineas;
        }

        private static string Json(IEnumerable<(string producto, int cantidad, decimal descuento)> lineas)
        {
            var p = new PedidoVentaDTO { empresa = "1", cliente = "32690", contacto = "0", vendedor = "DL", Usuario = "NUEVAVISION\\DLopez" };
            foreach (var l in lineas)
            {
                p.Lineas.Add(new LineaPedidoVentaDTO
                {
                    Producto = l.producto, Cantidad = l.cantidad, almacen = "ALG", PrecioUnitario = 10, DescuentoLinea = l.descuento, tipoLinea = 1
                });
            }
            return ServicioAutorizacionesPedido.SerializarPedido(p);
        }

        private static FilaAutorizacionPedido Fila(int id, string estado, DateTime fecha, IEnumerable<(string, int, decimal)> lineas,
            int? pedido = null, string solicitante = "NUEVAVISION\\DLopez", decimal importe = 256.28m) => new FilaAutorizacionPedido
            {
                Id = id,
                Empresa = "1",
                Cliente = "32690",
                Contacto = "0",
                Solicitante = solicitante,
                FechaSolicitud = fecha,
                Estado = estado,
                PedidoCreado = pedido,
                Importe = importe,
                NumeroLineas = 17,
                Almacenes = "ALG",
                PedidoJson = Json(lineas),
                Motivos = "{\"Motivos\":[\"No se encuentra autorizado el descuento\"]}"
            };

        /// <summary>El caso real: la 9 (pendiente, 12:49) y la 10 (autorizada a las 12:51, pedido 931878) con dos descuentos cambiados.</summary>
        private static List<FilaAutorizacionPedido> CasoReal() => new List<FilaAutorizacionPedido>
        {
            Fila(9, EstadosAutorizacionPedido.PENDIENTE, alas1249, LineasCaso(), importe: 256.28m),
            Fila(10, EstadosAutorizacionPedido.AUTORIZADA, alas1251, LineasCaso(descuentoCambiado: 5), pedido: 931878, importe: 253.41m)
        };

        private static SolicitudComparable S(int id, string estado, DateTime fecha, Dictionary<string, int> lineas, int? pedido = null,
            string solicitante = "NUEVAVISION\\DLopez", string cliente = "32690", string contacto = "0") => new SolicitudComparable
            {
                Id = id,
                Empresa = "1",
                Cliente = cliente,
                Contacto = contacto,
                Solicitante = solicitante,
                FechaSolicitud = fecha,
                Estado = estado,
                PedidoCreado = pedido,
                Lineas = lineas
            };

        private static Dictionary<string, int> Lineas(int cuantos, int desde = 0) => Enumerable.Range(desde, cuantos)
            .ToDictionary(i => "P" + i, i => 1);

        [TestInitialize]
        public void Inicializar()
        {
            repositorio = A.Fake<IRepositorioAutorizacionesPedido>();
            destinatarios = A.Fake<IDestinatariosAutorizacionPedido>();
            avisos = A.Fake<IAvisosAutorizacionPedido>();
            A.CallTo(() => repositorio.TablaExiste()).Returns(true);
            A.CallTo(() => repositorio.BloquearParaAutorizar(A<int>._)).Returns(A.Fake<IDisposable>());
            A.CallTo(() => repositorio.Resolver(A<int>._, A<string>._, A<string>._, A<DateTime>._, A<string>._, A<int?>._)).Returns(true);
            A.CallTo(() => repositorio.ParejasPosiblesDuplicadas(A<int?>._)).Returns(new List<FilaAutorizacionPedido>());
        }

        // ---------- LA REGLA ----------

        [TestMethod]
        public void Regla_MismasLineasConOtrosPreciosYDescuentos_EsDuplicada()
        {
            SolicitudComparable pendiente = S(9, EstadosAutorizacionPedido.PENDIENTE, alas1249, Lineas(17));
            SolicitudComparable autorizada = S(10, EstadosAutorizacionPedido.AUTORIZADA, alas1251, Lineas(17), 931878);
            Assert.AreSame(autorizada, ReglaAutorizacionDuplicada.DuplicadaDe(pendiente, new[] { pendiente, autorizada }));
        }

        [TestMethod]
        public void Regla_FueraDeLaVentanaDe24Horas_No()
        {
            SolicitudComparable pendiente = S(9, EstadosAutorizacionPedido.PENDIENTE, alas1249, Lineas(17));
            Assert.IsNull(ReglaAutorizacionDuplicada.DuplicadaDe(pendiente,
                new[] { S(10, EstadosAutorizacionPedido.AUTORIZADA, alas1249.AddHours(24).AddMinutes(1), Lineas(17), 931878) }));
            Assert.IsNull(ReglaAutorizacionDuplicada.DuplicadaDe(pendiente,
                new[] { S(10, EstadosAutorizacionPedido.AUTORIZADA, alas1249.AddHours(-25), Lineas(17), 931878) }));
            Assert.IsNotNull(ReglaAutorizacionDuplicada.DuplicadaDe(pendiente,
                new[] { S(10, EstadosAutorizacionPedido.AUTORIZADA, alas1249.AddHours(-23), Lineas(17), 931878) }), "también antes");
        }

        [TestMethod]
        public void Regla_OtroSolicitanteOtroClienteUOtroContacto_No()
        {
            SolicitudComparable pendiente = S(9, EstadosAutorizacionPedido.PENDIENTE, alas1249, Lineas(17));
            Assert.IsNull(ReglaAutorizacionDuplicada.DuplicadaDe(pendiente,
                new[] { S(10, EstadosAutorizacionPedido.AUTORIZADA, alas1251, Lineas(17), 931878, solicitante: "NUEVAVISION\\Ana") }));
            Assert.IsNull(ReglaAutorizacionDuplicada.DuplicadaDe(pendiente,
                new[] { S(10, EstadosAutorizacionPedido.AUTORIZADA, alas1251, Lineas(17), 931878, cliente: "15191") }));
            Assert.IsNull(ReglaAutorizacionDuplicada.DuplicadaDe(pendiente,
                new[] { S(10, EstadosAutorizacionPedido.AUTORIZADA, alas1251, Lineas(17), 931878, contacto: "1") }));
            Assert.IsNotNull(ReglaAutorizacionDuplicada.DuplicadaDe(pendiente,
                new[] { S(10, EstadosAutorizacionPedido.AUTORIZADA, alas1251, Lineas(17), 931878, solicitante: "dlopez") }), "con o sin dominio, el mismo");
        }

        [TestMethod]
        public void Regla_Coincidencia80SiY79No()
        {
            // 100 productos: 80 iguales → sí; 79 → no
            Dictionary<string, int> cien = Lineas(100);
            Dictionary<string, int> ochenta = Lineas(80).Concat(Lineas(20, 1000)).ToDictionary(kv => kv.Key, kv => kv.Value);
            Dictionary<string, int> setentaYNueve = Lineas(79).Concat(Lineas(21, 1000)).ToDictionary(kv => kv.Key, kv => kv.Value);
            Assert.AreEqual(0.80m, ReglaAutorizacionDuplicada.Coincidencia(cien, ochenta));
            Assert.AreEqual(0.79m, ReglaAutorizacionDuplicada.Coincidencia(cien, setentaYNueve));

            SolicitudComparable pendiente = S(9, EstadosAutorizacionPedido.PENDIENTE, alas1249, cien);
            Assert.IsNotNull(ReglaAutorizacionDuplicada.DuplicadaDe(pendiente, new[] { S(10, EstadosAutorizacionPedido.AUTORIZADA, alas1251, ochenta, 931878) }));
            Assert.IsNull(ReglaAutorizacionDuplicada.DuplicadaDe(pendiente, new[] { S(10, EstadosAutorizacionPedido.AUTORIZADA, alas1251, setentaYNueve, 931878) }));
        }

        [TestMethod]
        public void Regla_LaCantidadCuentaYLasLineasRepetidasSeSuman()
        {
            var a = new Dictionary<string, int> { ["P1"] = 2 };
            var b = new Dictionary<string, int> { ["P1"] = 3 };
            Assert.AreEqual(0m, ReglaAutorizacionDuplicada.Coincidencia(a, b));

            var pedido = new PedidoVentaDTO();
            pedido.Lineas.Add(new LineaPedidoVentaDTO { Producto = "17404 ", Cantidad = 1, tipoLinea = 1 });
            pedido.Lineas.Add(new LineaPedidoVentaDTO { Producto = "17404", Cantidad = 2, tipoLinea = 1 });
            pedido.Lineas.Add(new LineaPedidoVentaDTO { Producto = "62400003", Cantidad = 1, tipoLinea = 2 });
            Dictionary<string, int> lineas = ReglaAutorizacionDuplicada.LineasDe(pedido);
            Assert.AreEqual(1, lineas.Count, "las cuentas contables (portes) no cuentan");
            Assert.AreEqual(3, lineas["17404"]);
        }

        [TestMethod]
        public void Regla_VariasCandidatas_LaMasCercana()
        {
            SolicitudComparable pendiente = S(9, EstadosAutorizacionPedido.PENDIENTE, alas1249, Lineas(17));
            SolicitudComparable lejos = S(5, EstadosAutorizacionPedido.AUTORIZADA, alas1249.AddHours(-10), Lineas(17), 931000);
            SolicitudComparable cerca = S(10, EstadosAutorizacionPedido.AUTORIZADA, alas1251, Lineas(17), 931878);
            Assert.AreSame(cerca, ReglaAutorizacionDuplicada.DuplicadaDe(pendiente, new[] { lejos, cerca }));
        }

        [TestMethod]
        public void Regla_SinPedidoCreadoOtraPendienteODenegada_NoCuenta()
        {
            SolicitudComparable pendiente = S(9, EstadosAutorizacionPedido.PENDIENTE, alas1249, Lineas(17));
            Assert.IsNull(ReglaAutorizacionDuplicada.DuplicadaDe(pendiente, new[]
            {
                S(10, EstadosAutorizacionPedido.AUTORIZADA, alas1251, Lineas(17), null),
                S(11, EstadosAutorizacionPedido.PENDIENTE, alas1251, Lineas(17), null),
                S(12, EstadosAutorizacionPedido.DENEGADA, alas1251, Lineas(17), null)
            }));
            Assert.IsNull(ReglaAutorizacionDuplicada.DuplicadaDe(
                S(9, EstadosAutorizacionPedido.DENEGADA, alas1249, Lineas(17)),
                new[] { S(10, EstadosAutorizacionPedido.AUTORIZADA, alas1251, Lineas(17), 931878) }), "solo se mira en una Pendiente");
        }

        [TestMethod]
        public void Texto_MismoDiaYOtroDia()
        {
            var autorizada = new PosibleDuplicadaDTO { Id = 10, FechaSolicitud = alas1251, PedidoCreado = 931878, Importe = 253.41m };
            Assert.AreEqual("Parece la misma petición que la de las 12:51, que ya se autorizó y es el pedido 931878. Si la autoriza, saldrá el pedido dos veces.",
                ReglaAutorizacionDuplicada.Texto(alas1249, autorizada));
            Assert.AreEqual("Parece la misma petición que la del 27/11 a las 12:51, que ya se autorizó y es el pedido 931878. Si la autoriza, saldrá el pedido dos veces.",
                ReglaAutorizacionDuplicada.Texto(alas1249.AddDays(1), autorizada));
        }

        // ---------- regresión: el caso real ----------

        [TestMethod]
        public void CasoReal1556_LaPeticion9EsDuplicadaDeLa10()
        {
            Dictionary<int, SolicitudComparable> duplicadas = ReglaAutorizacionDuplicada.Duplicadas(CasoReal().Select(SolicitudComparable.De));
            Assert.AreEqual(1, duplicadas.Count);
            Assert.AreEqual(10, duplicadas[9].Id);
            Assert.AreEqual(931878, duplicadas[9].PedidoCreado);
        }

        // ---------- servicio ----------

        [TestMethod]
        public async Task Listado_MarcaLaPendienteDuplicada_ConUnaSolaConsultaMas()
        {
            List<FilaAutorizacionPedido> filas = CasoReal();
            filas.ForEach(f => f.PedidoJson = null); // el listado no lee el JSON
            A.CallTo(() => repositorio.Listado(A<DateTime>._, false)).Returns(filas);
            A.CallTo(() => repositorio.ParejasPosiblesDuplicadas(null)).Returns(CasoReal());

            List<AutorizacionPedidoDTO> lista = await Servicio().Listado(Usuario("NUEVAVISION\\DLopez"), false, true);

            AutorizacionPedidoDTO nueve = lista.Single(d => d.Id == 9);
            Assert.AreEqual(10, nueve.PosibleDuplicadaDe.Id);
            Assert.AreEqual(931878, nueve.PosibleDuplicadaDe.PedidoCreado);
            Assert.AreEqual(253.41m, nueve.PosibleDuplicadaDe.Importe);
            Assert.AreEqual(alas1251, nueve.PosibleDuplicadaDe.FechaSolicitud);
            StringAssert.StartsWith(nueve.TextoPosibleDuplicada, "Parece la misma petición que la de las 12:51");
            Assert.IsNull(lista.Single(d => d.Id == 10).PosibleDuplicadaDe, "la autorizada no se marca");
            A.CallTo(() => repositorio.ParejasPosiblesDuplicadas(A<int?>._)).MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public async Task Listado_SinPendientes_NoHaceLaConsultaMas()
        {
            A.CallTo(() => repositorio.Listado(A<DateTime>._, false)).Returns(new List<FilaAutorizacionPedido> { CasoReal()[1] });
            _ = await Servicio().Listado(Usuario("NUEVAVISION\\DLopez"), false, true);
            A.CallTo(() => repositorio.ParejasPosiblesDuplicadas(A<int?>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task Listado_SiLaConsultaMasFalla_SaleIgual()
        {
            A.CallTo(() => repositorio.Listado(A<DateTime>._, false)).Returns(CasoReal());
            A.CallTo(() => repositorio.ParejasPosiblesDuplicadas(A<int?>._)).Throws(new InvalidOperationException("sin BD"));
            List<AutorizacionPedidoDTO> lista = await Servicio().Listado(Usuario("NUEVAVISION\\DLopez"), false, true);
            Assert.AreEqual(2, lista.Count);
            Assert.IsTrue(lista.All(d => d.PosibleDuplicadaDe == null));
        }

        [TestMethod]
        public async Task Detalle_LlevaLaPosibleDuplicada()
        {
            A.CallTo(() => repositorio.Leer(9)).Returns(CasoReal()[0]);
            A.CallTo(() => repositorio.ParejasPosiblesDuplicadas(9)).Returns(CasoReal());
            ResultadoAutorizacionPedido r = await Servicio().Leer(Usuario("NUEVAVISION\\DLopez"), 9);
            var dto = (AutorizacionPedidoDTO)r.Cuerpo;
            Assert.AreEqual(10, dto.PosibleDuplicadaDe.Id);
            Assert.IsNotNull(dto.TextoPosibleDuplicada);
        }

        [TestMethod]
        public async Task Autorizar_DuplicadaSinConfirmar_409YNoCreaNada()
        {
            A.CallTo(() => repositorio.Leer(9)).Returns(CasoReal()[0]);
            A.CallTo(() => repositorio.ParejasPosiblesDuplicadas(9)).Returns(CasoReal());
            bool creado = false;
            ResultadoAutorizacionPedido r = await Servicio().Autorizar(Usuario("NUEVAVISION\\Carlos", "Dirección"), 9, new AutorizarPedidoRequest(),
                (p, u) => { creado = true; return Task.FromResult<IHttpActionResult>(null); });

            Assert.AreEqual(HttpStatusCode.Conflict, r.Codigo);
            Assert.AreEqual(10, r.PosibleDuplicadaDe.Id);
            Assert.AreEqual("Parece la misma petición que la de las 12:51, que ya se autorizó y es el pedido 931878. Si la autoriza, saldrá el pedido dos veces.", r.Mensaje);
            Assert.IsFalse(creado);
            A.CallTo(() => repositorio.Resolver(A<int>._, A<string>._, A<string>._, A<DateTime>._, A<string>._, A<int?>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task Autorizar_DuplicadaConfirmada_SeCreaComoSiempre()
        {
            A.CallTo(() => repositorio.Leer(9)).Returns(CasoReal()[0]);
            A.CallTo(() => repositorio.ParejasPosiblesDuplicadas(9)).Returns(CasoReal());
            ResultadoAutorizacionPedido r = await Servicio().Autorizar(Usuario("NUEVAVISION\\Carlos", "Dirección"), 9,
                new AutorizarPedidoRequest { ConfirmarDuplicada = true },
                (p, u) =>
                {
                    p.numero = 931999;
                    return Task.FromResult<IHttpActionResult>(new CreatedAtRouteNegotiatedContentResult<PedidoVentaDTO>("DefaultApi",
                        new Dictionary<string, object>(), p, new FakeController()));
                });
            Assert.AreEqual(HttpStatusCode.OK, r.Codigo);
            Assert.AreEqual(931999, ((ResolucionAutorizacionPedidoDTO)r.Cuerpo).Pedido);
            A.CallTo(() => repositorio.ParejasPosiblesDuplicadas(A<int?>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task Controlador_Duplicada_409ConCodigoMensajeYLaAutorizada()
        {
            A.CallTo(() => repositorio.Leer(9)).Returns(CasoReal()[0]);
            A.CallTo(() => repositorio.ParejasPosiblesDuplicadas(9)).Returns(CasoReal());
            var c = new PedidosVentaAutorizacionesController
            {
                CrearServicio = Servicio,
                Request = new HttpRequestMessage(),
                Configuration = new HttpConfiguration(),
                User = Usuario("NUEVAVISION\\Carlos", "Dirección"),
                CrearPedido = (p, u) => throw new AssertFailedException("no debe crear el pedido")
            };
            HttpResponseMessage m = await (await c.PostAutorizar(9, null)).ExecuteAsync(default);
            Assert.AreEqual(HttpStatusCode.Conflict, m.StatusCode);
            string cuerpo = await m.Content.ReadAsStringAsync();
            StringAssert.Contains(cuerpo, "\"Codigo\":\"AUTORIZACION_POSIBLE_DUPLICADA\"");
            StringAssert.Contains(cuerpo, "\"Message\":\"Parece la misma petición que la de las 12:51");
            StringAssert.Contains(cuerpo, "\"PosibleDuplicadaDe\":{\"Id\":10");
            StringAssert.Contains(cuerpo, "\"PedidoCreado\":931878");
        }

        private class FakeController : ApiController
        {
            public FakeController()
            {
                Request = new HttpRequestMessage();
                Configuration = new HttpConfiguration();
            }
        }
    }
}
