using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Controllers;
using NestoAPI.Infraestructure.Cupones;
using NestoAPI.Infraestructure.Vendedores;
using NestoAPI.Models;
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

namespace NestoAPI.Tests.Infrastructure.Cupones
{
    /// <summary>
    /// Sugerencia 1539 (01/12/26): la pestaña «Cupones» de Rapports, calcando la de cheques regalo. Clasificación (con los
    /// límites de fechas), resumen por vendedor, pendientes y permisos.
    /// </summary>
    [TestClass]
    public class EstadisticaCuponesTests
    {
        private static readonly DateTime HOY = new DateTime(2026, 12, 1, 10, 0, 0);

        private static CuponVendedorFila Cupon(int id, string cliente, string vendedor, string estado = EstadosCupon.ACTIVO,
            DateTime? validoDesde = null, DateTime? caducidad = null, int? pedido = null, bool tieneLinea = false, bool servida = false,
            decimal importe = 50m, DateTime? fechaEvento = null, string origen = OrigenesCupon.EVENTO) => new CuponVendedorFila
        {
            Id = id,
            Codigo = "EV-2611-" + id.ToString("0000"),
            Empresa = "1",
            Cliente = cliente,
            Contacto = "0",
            Importe = importe,
            Origen = origen,
            EventoId = 7,
            Evento = "Masterclass Rosácea",
            FechaEvento = fechaEvento ?? new DateTime(2026, 11, 24),
            FechaEmision = new DateTime(2026, 11, 20),
            ValidoDesde = validoDesde ?? new DateTime(2026, 11, 24),
            Caducidad = caducidad ?? new DateTime(2027, 5, 24),
            Estado = estado,
            UsadoEnPedido = pedido,
            PedidoUsoTieneLaLinea = tieneLinea,
            LineaUsoServida = servida,
            PedidoMinimo = 0,
            Vendedor = vendedor,
            NombreVendedor = vendedor == null ? null : "Nombre " + vendedor,
            Nombre = "Centro " + cliente,
            Telefono = "911111111/666666666"
        };

        private static List<CuponVendedorFila> Cupones() => new List<CuponVendedorFila>
        {
            Cupon(1, "1001", "JGP", caducidad: new DateTime(2027, 5, 24)),                          // Pendiente
            Cupon(2, "1002", "JGP", EstadosCupon.EMITIDO, validoDesde: new DateTime(2026, 12, 10),
                caducidad: new DateTime(2027, 6, 10), fechaEvento: new DateTime(2026, 12, 10)),      // AunNoVale
            Cupon(3, "1003", "JGP", EstadosCupon.USADO, pedido: 932001, tieneLinea: true),           // EnPedido
            Cupon(4, "1004", "IM", EstadosCupon.USADO, pedido: 932002, tieneLinea: true, servida: true), // Servido
            Cupon(5, "1005", "IM", EstadosCupon.CADUCADO),                                           // Caducado
            Cupon(6, "1006", "IM", EstadosCupon.ANULADO),                                            // Anulado
            Cupon(7, "1007", "IM", EstadosCupon.USADO, pedido: 932003, tieneLinea: false,
                caducidad: new DateTime(2027, 1, 15), importe: 100m),                                 // Usado sin la línea: libre
            Cupon(8, "1008", null)                                                                   // sin vendedor
        };

        // ---------------- Clasificación ----------------

        [TestMethod]
        public void Clasificar_ElDiaDelEvento_YaEsPendiente()
        {
            var c = Cupon(1, "1001", "JGP", EstadosCupon.EMITIDO, validoDesde: HOY.Date);
            Assert.AreEqual(ClasesEstadisticaCupon.PENDIENTE, ReglasEstadisticaCupones.Clasificar(c, HOY));
        }

        [TestMethod]
        public void Clasificar_LaVisperaDelEvento_AunNoVale()
        {
            var c = Cupon(1, "1001", "JGP", EstadosCupon.EMITIDO, validoDesde: HOY.Date.AddDays(1));
            Assert.AreEqual(ClasesEstadisticaCupon.AUN_NO_VALE, ReglasEstadisticaCupones.Clasificar(c, HOY));
        }

        [TestMethod]
        public void Clasificar_ElUltimoDia_SigueSiendoPendiente_YAlDiaSiguienteCaduca()
        {
            var c = Cupon(1, "1001", "JGP", caducidad: HOY.Date);
            Assert.AreEqual(ClasesEstadisticaCupon.PENDIENTE, ReglasEstadisticaCupones.Clasificar(c, HOY));
            Assert.AreEqual(ClasesEstadisticaCupon.CADUCADO, ReglasEstadisticaCupones.Clasificar(c, HOY.AddDays(1)));
        }

        [TestMethod]
        public void Clasificar_Usados_EnPedidoServidoOTienda()
        {
            Assert.AreEqual(ClasesEstadisticaCupon.EN_PEDIDO,
                ReglasEstadisticaCupones.Clasificar(Cupon(1, "1", "A", EstadosCupon.USADO, pedido: 1, tieneLinea: true), HOY));
            Assert.AreEqual(ClasesEstadisticaCupon.SERVIDO,
                ReglasEstadisticaCupones.Clasificar(Cupon(1, "1", "A", EstadosCupon.USADO, pedido: 1, tieneLinea: true, servida: true), HOY));
            var conFactura = Cupon(1, "1", "A", EstadosCupon.USADO, pedido: 1, tieneLinea: true);
            conFactura.FacturaUso = "NV2612345";
            Assert.AreEqual(ClasesEstadisticaCupon.SERVIDO, ReglasEstadisticaCupones.Clasificar(conFactura, HOY));
            // gastado en la tienda PrestaShop sin pedido de Nesto todavía
            Assert.AreEqual(ClasesEstadisticaCupon.SERVIDO,
                ReglasEstadisticaCupones.Clasificar(Cupon(1, "1", "A", EstadosCupon.USADO), HOY));
            // su pedido ya no tiene la línea: libre
            Assert.AreEqual(ClasesEstadisticaCupon.PENDIENTE,
                ReglasEstadisticaCupones.Clasificar(Cupon(1, "1", "A", EstadosCupon.USADO, pedido: 1, tieneLinea: false), HOY));
        }

        [TestMethod]
        public void Clasificar_AnuladoYCaducadoGuardados_SeRespetan()
        {
            Assert.AreEqual(ClasesEstadisticaCupon.ANULADO, ReglasEstadisticaCupones.Clasificar(Cupon(1, "1", "A", EstadosCupon.ANULADO), HOY));
            Assert.AreEqual(ClasesEstadisticaCupon.CADUCADO, ReglasEstadisticaCupones.Clasificar(Cupon(1, "1", "A", EstadosCupon.CADUCADO), HOY));
        }

        // ---------------- Resumen ----------------

        [TestMethod]
        public void Resumir_Direccion_UnaFilaPorVendedorYElTotal()
        {
            ResumenCuponesDTO r = ReglasEstadisticaCupones.Resumir(Cupones(), null, HOY);

            CollectionAssert.AreEqual(new[] { "IM", "JGP", "" }, r.Vendedores.Select(v => v.Vendedor).ToArray());
            ResumenCuponesVendedorDTO jgp = r.Vendedores.Single(v => v.Vendedor == "JGP");
            Assert.AreEqual(3, jgp.Emitidos);
            Assert.AreEqual(2, jgp.Pendientes);
            Assert.AreEqual(1, jgp.AunNoValen);
            Assert.AreEqual(1, jgp.EnPedido);
            Assert.AreEqual(1, jgp.Usados);
            Assert.AreEqual(100m, jgp.ImportePendiente);
            ResumenCuponesVendedorDTO im = r.Vendedores.Single(v => v.Vendedor == "IM");
            Assert.AreEqual(3, im.Emitidos, "el anulado no cuenta como emitido");
            Assert.AreEqual(1, im.Anulados);
            Assert.AreEqual(1, im.Servidos);
            Assert.AreEqual(1, im.Caducados);
            Assert.AreEqual(1, im.Pendientes);
            Assert.AreEqual(100m, im.ImportePendiente);
            Assert.AreEqual("(sin vendedor)", r.Vendedores.Last().Nombre);
            Assert.AreEqual(7, r.Total.Emitidos);
            Assert.AreEqual(4, r.Total.Pendientes);
            Assert.AreEqual(250m, r.Total.ImportePendiente);
        }

        [TestMethod]
        public void Resumir_ConVisibles_SoloLosSuyos_YSalenAunqueNoTenganNinguno()
        {
            var visibles = new List<VendedorVisibleDTO>
            {
                new VendedorVisibleDTO { Vendedor = "ASH", Nombre = "Alberto" },
                new VendedorVisibleDTO { Vendedor = "jgp", Nombre = "Javier" }
            };

            ResumenCuponesDTO r = ReglasEstadisticaCupones.Resumir(Cupones(), visibles, HOY);

            CollectionAssert.AreEqual(new[] { "ASH", "JGP" }, r.Vendedores.Select(v => v.Vendedor).ToArray());
            Assert.AreEqual(0, r.Vendedores[0].Emitidos);
            Assert.AreEqual(3, r.Total.Emitidos);
        }

        // ---------------- Pendientes ----------------

        [TestMethod]
        public void Pendientes_SinUsar_ElQueCaducaAntesPrimero_ConLosQueAunNoValen()
        {
            List<CuponPendienteDTO> p = ReglasEstadisticaCupones.Pendientes(Cupones(), null, false, HOY);

            CollectionAssert.AreEqual(new[] { "1007", "1008", "1001", "1002" }, p.Select(x => x.Cliente).ToArray());
            CuponPendienteDTO aunNo = p.Single(x => x.Cliente == "1002");
            Assert.IsTrue(aunNo.AunNoVale);
            Assert.IsFalse(aunNo.SePuedeUsar);
            Assert.AreEqual(new DateTime(2026, 12, 10), aunNo.ValidoDesde);
            CuponPendienteDTO primero = p[0];
            Assert.AreEqual(45, primero.DiasParaCaducar);
            Assert.AreEqual(100m, primero.PedidoMinimo, "nunca menos que el propio cupón");
            Assert.AreEqual("Masterclass Rosácea", primero.Evento);
            Assert.AreEqual(new DateTime(2026, 11, 24), primero.FechaEvento);
            Assert.IsNull(primero.UsadoEnPedido);
        }

        [TestMethod]
        public void Pendientes_Adelantado_SiValeDesdeAntesDelEvento()
        {
            var adelantado = Cupon(1, "1001", "JGP", validoDesde: HOY.Date, fechaEvento: HOY.Date.AddDays(5));
            var normal = Cupon(2, "1002", "JGP");

            List<CuponPendienteDTO> p = ReglasEstadisticaCupones.Pendientes(new[] { adelantado, normal }, null, false, HOY);

            Assert.IsTrue(p.Single(x => x.Id == 1).Adelantado);
            Assert.IsFalse(p.Single(x => x.Id == 2).Adelantado);
        }

        [TestMethod]
        public void Pendientes_Todos_TraeCadaUnoConSuEstado()
        {
            List<CuponPendienteDTO> p = ReglasEstadisticaCupones.Pendientes(Cupones(), new HashSet<string> { "IM" }, true, HOY);

            CollectionAssert.AreEquivalent(new[] { "1004", "1005", "1006", "1007" }, p.Select(x => x.Cliente).ToArray());
            Assert.AreEqual(ClasesEstadisticaCupon.SERVIDO, p.Single(x => x.Cliente == "1004").Estado);
            Assert.AreEqual(0, p.Single(x => x.Cliente == "1005").DiasParaCaducar);
        }

        // ---------------- Controlador ----------------

        private IRepositorioEstadisticaCupones repositorio;
        private IServicioVendedoresVisibles visibles;

        [TestInitialize]
        public void Preparar()
        {
            repositorio = A.Fake<IRepositorioEstadisticaCupones>();
            A.CallTo(() => repositorio.LeerCupones(A<string>._, A<DateTime?>._, A<string>._)).Returns(Task.FromResult(Cupones()));
            visibles = A.Fake<IServicioVendedoresVisibles>();
        }

        private static IPrincipal Usuario(string nombre, params string[] grupos)
        {
            var claims = new List<Claim> { new Claim(ClaimTypes.Name, "NUEVAVISION\\" + nombre) };
            claims.AddRange(grupos.Select(g => new Claim(ClaimTypes.Role, "NUEVAVISION\\" + g)));
            return new ClaimsPrincipal(new ClaimsIdentity(claims, "prueba"));
        }

        private CuponesController Controlador(IPrincipal usuario) => new CuponesController(A.Fake<NVEntities>(), A.Fake<IServicioCupones>())
        {
            Request = new HttpRequestMessage(),
            Configuration = new HttpConfiguration(),
            User = usuario,
            Ahora = () => HOY,
            ServicioEstadistica = new ServicioEstadisticaCupones(repositorio),
            VendedoresVisibles = visibles
        };

        [TestMethod]
        public async Task GetResumen_Direccion_VeTodosLosVendedores()
        {
            var ok = await Controlador(Usuario("Carlos", "Dirección")).GetResumen() as OkNegotiatedContentResult<ResumenCuponesDTO>;

            Assert.IsNotNull(ok);
            Assert.AreEqual(3, ok.Content.Vendedores.Count);
            A.CallTo(() => visibles.LeerVisibles(A<IPrincipal>._, A<string>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task GetResumen_JefeDeVentas_SoloSuEquipo()
        {
            IPrincipal alberto = Usuario("Alberto");
            A.CallTo(() => visibles.LeerVisibles(alberto, "1")).Returns(Task.FromResult(new List<VendedorVisibleDTO>
            {
                new VendedorVisibleDTO { Vendedor = "ASH", Nombre = "Alberto" },
                new VendedorVisibleDTO { Vendedor = "JGP", Nombre = "Javier" }
            }));

            var ok = await Controlador(alberto).GetResumen() as OkNegotiatedContentResult<ResumenCuponesDTO>;

            CollectionAssert.AreEqual(new[] { "ASH", "JGP" }, ok.Content.Vendedores.Select(v => v.Vendedor).ToArray());
            Assert.AreEqual(3, ok.Content.Total.Emitidos);
        }

        [TestMethod]
        public async Task GetPendientes_VendedorQueNoPuedeVer_Devuelve403SinLeer()
        {
            IPrincipal javier = Usuario("Javier");
            A.CallTo(() => visibles.PuedeVer(javier, "1", "IM")).Returns(Task.FromResult(false));

            var respuesta = await Controlador(javier).GetPendientes(vendedor: "IM") as ResponseMessageResult;

            Assert.IsNotNull(respuesta);
            Assert.AreEqual(HttpStatusCode.Forbidden, respuesta.Response.StatusCode);
            A.CallTo(() => repositorio.LeerCupones(A<string>._, A<DateTime?>._, A<string>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task GetPendientes_SuVendedor_SoloLosSuyosSinUsar()
        {
            IPrincipal javier = Usuario("Javier");
            A.CallTo(() => visibles.PuedeVer(javier, "1", "jgp")).Returns(Task.FromResult(true));

            var ok = await Controlador(javier).GetPendientes(vendedor: "jgp") as OkNegotiatedContentResult<List<CuponPendienteDTO>>;

            CollectionAssert.AreEqual(new[] { "1001", "1002" }, ok.Content.Select(p => p.Cliente).ToArray());
        }

        [TestMethod]
        public async Task GetResumen_ClienteDeLaTienda_Devuelve403()
        {
            var tienda = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim(ClaimTypes.Name, "clienta@correo.es"), new Claim("cliente", "1001") }, "jwt"));

            var respuesta = await Controlador(tienda).GetResumen() as ResponseMessageResult;

            Assert.AreEqual(HttpStatusCode.Forbidden, respuesta.Response.StatusCode);
            A.CallTo(() => repositorio.LeerCupones(A<string>._, A<DateTime?>._, A<string>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public void SqlCupones_UnaSolaConsulta_ConLasColumnasDeLosCupones()
        {
            StringAssert.Contains(RepositorioEstadisticaCupones.SQL_CUPONES, RepositorioCupones.LISTA_COLUMNAS);
            StringAssert.Contains(RepositorioEstadisticaCupones.SQL_CUPONES, "IF OBJECT_ID('dbo.Cupones') IS NULL");
        }
    }
}
