using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Controllers;
using NestoAPI.Infraestructure.Exceptions;
using NestoAPI.Infraestructure.PedidosVenta;
using NestoAPI.Models;
using NestoAPI.Models.PedidosVenta;
using NestoAPI.Tests.Helpers;
using System;
using System.Collections.Generic;
using System.Data.Entity;
using System.Data.Entity.Infrastructure;
using System.Linq;
using System.Net;
using System.Security.Claims;
using System.Security.Principal;
using System.Threading.Tasks;
using System.Web.Http.Results;

namespace NestoAPI.Tests.Infrastructure.PedidosVenta
{
    /// <summary>Novedad 1673: un pedido de un canal externo no se importa dos veces mientras el primero siga vivo.</summary>
    [TestClass]
    public class ReglaPedidoCanalYaImportadoTests
    {
        private static readonly DateTime HOY = new DateTime(2026, 12, 21);

        private static PedidoVentaDTO PedidoTienda(string comentarios = "OLQKFLPZS\r\nMARÍA LÓPEZ\r\nCalle Mayor 1", string empresa = "1")
        {
            var pedido = new PedidoVentaDTO { empresa = empresa, cliente = "15191", comentarios = comentarios };
            pedido.Lineas.Add(new LineaPedidoVentaDTO { Producto = "17404", Cantidad = 1, formaVenta = Constantes.FormasVenta.TIENDA_ONLINE });
            pedido.Lineas.Add(new LineaPedidoVentaDTO { Producto = "17405", Cantidad = 2, formaVenta = Constantes.FormasVenta.TIENDA_ONLINE });
            return pedido;
        }

        private static PedidoVentaDTO PedidoConPrepagoCanal(string comentarios)
        {
            var pedido = new PedidoVentaDTO { empresa = "1", cliente = "15191", comentarios = comentarios };
            pedido.Lineas.Add(new LineaPedidoVentaDTO { Producto = "17404", Cantidad = 1, formaVenta = "AMZ" });
            pedido.Prepagos = new List<PrepagoDTO> { new PrepagoDTO { Importe = 10, Origen = OrigenesPrepago.CANAL_EXTERNO } };
            return pedido;
        }

        // ----- La regla pura -----

        [TestMethod]
        public void ReferenciaCanal_ConPrepagoDeCanalExterno_DevuelveLaPrimeraLinea()
        {
            Assert.AreEqual("171-1234567-7654321", ReglaPedidoCanalYaImportado.ReferenciaCanal(PedidoConPrepagoCanal("  171-1234567-7654321 \r\nCliente de Amazon")));
        }

        [TestMethod]
        public void ReferenciaCanal_PrimeraLineaVaciaSeSalta()
        {
            Assert.AreEqual("OLQKFLPZS", ReglaPedidoCanalYaImportado.ReferenciaCanal(PedidoTienda("\r\n   \r\nOLQKFLPZS\r\nMARÍA")));
        }

        [TestMethod]
        public void ReferenciaCanal_TiendaOnlineConNueveMayusculas_DevuelveLaReferencia()
        {
            Assert.AreEqual("OLQKFLPZS", ReglaPedidoCanalYaImportado.ReferenciaCanal(PedidoTienda()));
        }

        [TestMethod]
        public void ReferenciaCanal_TiendaOnlineSinFormatoPrestashop_Null()
        {
            Assert.IsNull(ReglaPedidoCanalYaImportado.ReferenciaCanal(PedidoTienda("olqkflpzs\r\nMARÍA")));
            Assert.IsNull(ReglaPedidoCanalYaImportado.ReferenciaCanal(PedidoTienda("OLQKFLPZ1\r\nMARÍA")));
            Assert.IsNull(ReglaPedidoCanalYaImportado.ReferenciaCanal(PedidoTienda("OLQKFLPZSA\r\nMARÍA")));
        }

        [TestMethod]
        public void ReferenciaCanal_TiendaOnlineConAlgunaLineaDeOtraFormaDeVenta_Null()
        {
            PedidoVentaDTO pedido = PedidoTienda();
            pedido.Lineas.Last().formaVenta = "VAR";
            Assert.IsNull(ReglaPedidoCanalYaImportado.ReferenciaCanal(pedido));
        }

        [TestMethod]
        public void ReferenciaCanal_PrimeraLineaConEspacios_Null()
        {
            Assert.IsNull(ReglaPedidoCanalYaImportado.ReferenciaCanal(PedidoConPrepagoCanal("Llamar antes de ir\r\nOLQKFLPZS")));
            Assert.IsNull(ReglaPedidoCanalYaImportado.ReferenciaCanal(PedidoTienda("OLQKF LPZS")));
        }

        [TestMethod]
        public void ReferenciaCanal_PedidoTecleadoAMano_Null()
        {
            // Una palabra suelta en mayúsculas, pero ni prepago de canal externo ni líneas de la tienda online
            var pedido = new PedidoVentaDTO { empresa = "1", cliente = "15191", comentarios = "URGENTES\r\nDejar en portería" };
            pedido.Lineas.Add(new LineaPedidoVentaDTO { Producto = "17404", Cantidad = 1, formaVenta = "VAR" });
            pedido.Prepagos = new List<PrepagoDTO> { new PrepagoDTO { Importe = 10, Origen = null } };
            Assert.IsNull(ReglaPedidoCanalYaImportado.ReferenciaCanal(pedido));
        }

        [TestMethod]
        public void ReferenciaCanal_SinComentarios_Null()
        {
            Assert.IsNull(ReglaPedidoCanalYaImportado.ReferenciaCanal(PedidoConPrepagoCanal(null)));
            Assert.IsNull(ReglaPedidoCanalYaImportado.ReferenciaCanal(PedidoConPrepagoCanal("  \r\n ")));
            Assert.IsNull(ReglaPedidoCanalYaImportado.ReferenciaCanal(null));
        }

        [TestMethod]
        public void ReferenciaCanal_TokenCortoOLargo_Null()
        {
            Assert.IsNull(ReglaPedidoCanalYaImportado.ReferenciaCanal(PedidoConPrepagoCanal("ABC12\r\nCliente")));
            Assert.IsNull(ReglaPedidoCanalYaImportado.ReferenciaCanal(PedidoConPrepagoCanal(new string('A', 41))));
            Assert.AreEqual("ABC123", ReglaPedidoCanalYaImportado.ReferenciaCanal(PedidoConPrepagoCanal("ABC123\r\nCliente")));
        }

        [TestMethod]
        public void Error_409ConElPedidoQueYaExiste()
        {
            NestoBusinessException error = ReglaPedidoCanalYaImportado.Error("1", "OLQKFLPZS", 933080, "15191     ");

            Assert.AreEqual(HttpStatusCode.Conflict, error.StatusCode);
            Assert.AreEqual(ReglaPedidoCanalYaImportado.ERROR_CODE, error.Context.ErrorCode);
            Assert.AreEqual(933080, error.Context.Pedido);
            Assert.AreEqual("15191", error.Context.Cliente);
            Assert.AreEqual("OLQKFLPZS", error.Context.AdditionalData["referencia"]);
            Assert.AreEqual("El pedido OLQKFLPZS del canal externo ya está en Nesto: es el pedido 933080 (cliente 15191). No se ha creado otra vez. " +
                "Si aquel pedido está mal, corríjalo o bórrelo antes de volver a importarlo.", error.Message);
        }

        // ----- La comprobación (una consulta) -----

        private static IQueryable<CabPedidoVta> Cabeceras(params CabPedidoVta[] cabeceras) => new TestDbAsyncEnumerable<CabPedidoVta>(cabeceras.ToList());

        private static CabPedidoVta Cabecera(string empresa, int numero, string cliente, string comentarios, DateTime fecha) =>
            new CabPedidoVta { Empresa = empresa, Número = numero, Nº_Cliente = cliente, Comentarios = comentarios, Fecha = fecha };

        [TestMethod]
        public async Task Comprobar_YaEstaEnLaMismaEmpresa_409ConElMasReciente()
        {
            IQueryable<CabPedidoVta> cabeceras = Cabeceras(
                Cabecera("1", 933080, "40000", "OLQKFLPZS\r\nOTRO CLIENTE", HOY.AddDays(-7)),
                Cabecera("1", 933097, "15191", "OLQKFLPZS\r\nMARÍA", HOY.AddDays(-7)),
                Cabecera("1", 933100, "15191", "OTRAREFXX\r\nMARÍA", HOY.AddDays(-1)));

            NestoBusinessException error = await AssertLanza(() => ComprobacionPedidoCanalYaImportado.Comprobar(() => cabeceras, PedidoTienda(), null, HOY));

            Assert.AreEqual(ReglaPedidoCanalYaImportado.ERROR_CODE, error.Context.ErrorCode);
            Assert.AreEqual(933097, error.Context.Pedido);
            Assert.AreEqual("15191", error.Context.Cliente);
        }

        [TestMethod]
        public async Task Comprobar_SoloEnOtraEmpresa_NoLanza()
        {
            IQueryable<CabPedidoVta> cabeceras = Cabeceras(Cabecera("3", 933080, "15191", "OLQKFLPZS\r\nMARÍA", HOY.AddDays(-1)));

            await ComprobacionPedidoCanalYaImportado.Comprobar(() => cabeceras, PedidoTienda(), null, HOY);
        }

        [TestMethod]
        public async Task Comprobar_NoExisteOSeBorro_NoLanza()
        {
            IQueryable<CabPedidoVta> cabeceras = Cabeceras(Cabecera("1", 933100, "15191", "OTRAREFXX\r\nMARÍA", HOY.AddDays(-1)));

            await ComprobacionPedidoCanalYaImportado.Comprobar(() => cabeceras, PedidoTienda(), null, HOY);
        }

        [TestMethod]
        public async Task Comprobar_DeHaceMasDeDoceMeses_NoLanza()
        {
            IQueryable<CabPedidoVta> cabeceras = Cabeceras(Cabecera("1", 800000, "15191", "OLQKFLPZS\r\nMARÍA", HOY.AddMonths(-13)));

            await ComprobacionPedidoCanalYaImportado.Comprobar(() => cabeceras, PedidoTienda(), null, HOY);
        }

        [TestMethod]
        public async Task Comprobar_ClienteDeLaTienda_NoConsultaNada()
        {
            bool leido = false;
            IPrincipal clienteTienda = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim("cliente", "15191") }, "Bearer"));

            await ComprobacionPedidoCanalYaImportado.Comprobar(() => { leido = true; return Cabeceras(); }, PedidoTienda(), clienteTienda, HOY);

            Assert.IsFalse(leido);
        }

        [TestMethod]
        public async Task Comprobar_PedidoAMano_NoConsultaNada()
        {
            bool leido = false;
            var pedido = new PedidoVentaDTO { empresa = "1", cliente = "15191", comentarios = "OLQKFLPZS" };
            pedido.Lineas.Add(new LineaPedidoVentaDTO { Producto = "17404", Cantidad = 1, formaVenta = "VAR" });

            await ComprobacionPedidoCanalYaImportado.Comprobar(() => { leido = true; return Cabeceras(); }, pedido, null, HOY);

            Assert.IsFalse(leido);
        }

        private static async Task<NestoBusinessException> AssertLanza(Func<Task> accion)
        {
            try
            {
                await accion().ConfigureAwait(false);
            }
            catch (NestoBusinessException ex)
            {
                return ex;
            }
            Assert.Fail("Se esperaba el 409 PEDIDO_CANAL_YA_IMPORTADO");
            return null;
        }

        // ----- En el POST del controlador -----

        private static NVEntities DbConCabeceras(params CabPedidoVta[] cabeceras)
        {
            NVEntities db = A.Fake<NVEntities>();
            DbSet<CabPedidoVta> fakeCabs = A.Fake<DbSet<CabPedidoVta>>(o => o
                .Implements<IQueryable<CabPedidoVta>>()
                .Implements<IDbAsyncEnumerable<CabPedidoVta>>());
            IQueryable<CabPedidoVta> datos = cabeceras.ToList().AsQueryable();
            A.CallTo(() => ((IDbAsyncEnumerable<CabPedidoVta>)fakeCabs).GetAsyncEnumerator())
                .ReturnsLazily(() => new TestDbAsyncEnumerator<CabPedidoVta>(datos.GetEnumerator()));
            A.CallTo(() => ((IQueryable<CabPedidoVta>)fakeCabs).Provider).Returns(new TestDbAsyncQueryProvider<CabPedidoVta>(datos.Provider));
            A.CallTo(() => ((IQueryable<CabPedidoVta>)fakeCabs).Expression).Returns(datos.Expression);
            A.CallTo(() => ((IQueryable<CabPedidoVta>)fakeCabs).ElementType).Returns(datos.ElementType);
            A.CallTo(() => ((IQueryable<CabPedidoVta>)fakeCabs).GetEnumerator()).ReturnsLazily(() => datos.GetEnumerator());
            A.CallTo(() => db.CabPedidoVtas).Returns(fakeCabs);
            return db;
        }

        [TestMethod]
        public async Task PostPedidoVenta_YaImportadoEnLaMismaEmpresa_409SinGrabarNada()
        {
            NVEntities db = DbConCabeceras(Cabecera("1", 933080, "40000", "OLQKFLPZS\r\nMARÍA", DateTime.Today.AddDays(-7)));
            var controller = new PedidosVentaController(db);

            NestoBusinessException error = await AssertLanza(() => controller.PostPedidoVenta(PedidoTienda()));

            Assert.AreEqual(HttpStatusCode.Conflict, error.StatusCode);
            Assert.AreEqual(ReglaPedidoCanalYaImportado.ERROR_CODE, error.Context.ErrorCode);
            Assert.AreEqual(933080, error.Context.Pedido);
            Assert.AreEqual("40000", error.Context.Cliente);
            A.CallTo(() => db.SaveChanges()).MustNotHaveHappened();
        }

        // El pedido de prueba no trae usuario: pasada la regla, se para en los datos obligatorios (400) sin tocar nada más.
        [TestMethod]
        public async Task PostPedidoVenta_SoloEnOtraEmpresa_PasaLaRegla()
        {
            NVEntities db = DbConCabeceras(Cabecera("3", 933080, "40000", "OLQKFLPZS\r\nMARÍA", DateTime.Today.AddDays(-7)));
            var controller = new PedidosVentaController(db);

            var resultado = await controller.PostPedidoVenta(PedidoTienda()) as BadRequestErrorMessageResult;

            Assert.IsNotNull(resultado);
            StringAssert.Contains(resultado.Message, "usuario");
            A.CallTo(() => db.CabPedidoVtas).MustHaveHappened();
        }

        [TestMethod]
        public async Task PostPedidoVenta_NoExiste_PasaLaRegla()
        {
            NVEntities db = DbConCabeceras();
            var controller = new PedidosVentaController(db);

            var resultado = await controller.PostPedidoVenta(PedidoTienda()) as BadRequestErrorMessageResult;

            Assert.IsNotNull(resultado);
            StringAssert.Contains(resultado.Message, "usuario");
        }

        [TestMethod]
        public async Task PostPedidoVenta_ClienteDeLaTienda_NoPasaPorLaRegla()
        {
            NVEntities db = DbConCabeceras(Cabecera("1", 933080, "15191", "OLQKFLPZS\r\nMARÍA", DateTime.Today.AddDays(-7)));
            var controller = new PedidosVentaController(db)
            {
                User = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim("cliente", "15191") }, "Bearer"))
            };

            var resultado = await controller.PostPedidoVenta(PedidoTienda()) as BadRequestErrorMessageResult;

            Assert.IsNotNull(resultado);
            A.CallTo(() => db.CabPedidoVtas).MustNotHaveHappened();
        }

        // La guarda de 60 s envuelve a PostPedidoVenta, donde está la regla: el reintento de la misma petición nunca llega a ella.
        [TestMethod]
        public void PostPedidoVentaUnaVez_LaReglaVaDentroDeLaGuardaDeDuplicados()
        {
            string ruta = System.IO.Path.GetFullPath(System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory,
                @"..\..\..\NestoAPI\Controllers\PedidosVentaController.cs"));
            string codigo = System.IO.File.ReadAllText(ruta);

            int unaVez = codigo.IndexOf("public async Task<IHttpActionResult> PostPedidoVentaUnaVez(", StringComparison.Ordinal);
            int post = codigo.IndexOf("public async Task<IHttpActionResult> PostPedidoVenta(PedidoVentaDTO pedido)", StringComparison.Ordinal);
            int regla = codigo.IndexOf("ComprobacionPedidoCanalYaImportado.Comprobar(", StringComparison.Ordinal);
            int fechaCobro = codigo.IndexOf("ReglasFechaCobroPrepago.MotivoRechazo(pedido?.Prepagos", Math.Max(post, 0), StringComparison.Ordinal);
            Assert.IsTrue(unaVez >= 0 && post > unaVez && regla > post && fechaCobro > regla,
                "La regla va al principio de PostPedidoVenta (dentro de la guarda), antes de todo lo demás");
            Assert.AreEqual(1, System.Text.RegularExpressions.Regex.Matches(codigo, @"ComprobacionPedidoCanalYaImportado\.Comprobar\(").Count);
        }
    }
}
