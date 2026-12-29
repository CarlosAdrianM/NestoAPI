using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Controllers;
using NestoAPI.Infraestructure.ExtractosProveedor;
using NestoAPI.Models;
using NestoAPI.Tests.Helpers;
using System;
using System.Collections.Generic;
using System.Data.Entity;
using System.Data.Entity.Infrastructure;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;
using System.Web.Http;
using System.Web.Http.Controllers;
using System.Web.Http.Results;
using System.Web.Http.Routing;

namespace NestoAPI.Tests.Controllers
{
    /// <summary>
    /// Nesto#340: GET api/ExtractoProveedores/BuscarPago sustituye la consulta EF directa de
    /// CanalesExternosPagosService (Nesto WPF), que buscaba el asiento del pago de Amazon en
    /// ExtractoProveedor por proveedor + fecha + importe exactos (TipoApunte 3).
    /// </summary>
    [TestClass]
    public class ExtractoProveedoresControllerTests
    {
        private NVEntities db;
        private DbSet<ExtractoProveedor> fakeExtractos;
        private ExtractoProveedoresController controller;

        [TestInitialize]
        public void Setup()
        {
            db = A.Fake<NVEntities>();
            fakeExtractos = A.Fake<DbSet<ExtractoProveedor>>(o =>
                o.Implements<IQueryable<ExtractoProveedor>>().Implements<IDbAsyncEnumerable<ExtractoProveedor>>());
            A.CallTo(() => db.ExtractosProveedor).Returns(fakeExtractos);
            controller = new ExtractoProveedoresController(db);
        }

        private void ConExtractos(params ExtractoProveedor[] extractos)
        {
            var data = extractos.AsQueryable();
            A.CallTo(() => ((IDbAsyncEnumerable<ExtractoProveedor>)fakeExtractos).GetAsyncEnumerator())
                .Returns(new TestDbAsyncEnumerator<ExtractoProveedor>(data.GetEnumerator()));
            A.CallTo(() => ((IQueryable<ExtractoProveedor>)fakeExtractos).Provider)
                .Returns(new TestDbAsyncQueryProvider<ExtractoProveedor>(data.Provider));
            A.CallTo(() => ((IQueryable<ExtractoProveedor>)fakeExtractos).Expression).Returns(data.Expression);
            A.CallTo(() => ((IQueryable<ExtractoProveedor>)fakeExtractos).ElementType).Returns(data.ElementType);
            A.CallTo(() => ((IQueryable<ExtractoProveedor>)fakeExtractos).GetEnumerator()).Returns(data.GetEnumerator());
        }

        private static ExtractoProveedor Apunte(string proveedor, DateTime fecha, decimal importe,
            string tipoApunte = "3", int asiento = 0)
        {
            return new ExtractoProveedor
            {
                Empresa = "1",
                Número = proveedor,
                Fecha = fecha,
                Importe = importe,
                TipoApunte = tipoApunte,
                Asiento = asiento
            };
        }

        [TestMethod]
        public async Task BuscarPago_ConApunteDePagoQueCasa_DevuelveSuAsiento()
        {
            var fecha = new DateTime(2026, 8, 10);
            ConExtractos(
                Apunte("450", fecha, 1234.56M, tipoApunte: "1", asiento: 11),   // factura: no es pago
                Apunte("450", fecha, 999.99M, asiento: 22),                     // otro importe
                Apunte("450", fecha, 1234.56M, asiento: 77));                   // el pago buscado

            var resultado = await controller.BuscarPago("450", fecha, 1234.56M) as OkNegotiatedContentResult<int>;

            Assert.IsNotNull(resultado);
            Assert.AreEqual(77, resultado.Content);
        }

        [TestMethod]
        public async Task BuscarPago_SinApunteQueCase_DevuelveCero()
        {
            // El cliente WPF ponía 0 cuando no había coincidencia (apunte?.Asiento ?? 0):
            // mismo contrato para no cambiar el comportamiento de la pantalla de pagos.
            ConExtractos(Apunte("450", new DateTime(2026, 8, 10), 999.99M, asiento: 22));

            var resultado = await controller.BuscarPago("450", new DateTime(2026, 8, 11), 1234.56M) as OkNegotiatedContentResult<int>;

            Assert.IsNotNull(resultado);
            Assert.AreEqual(0, resultado.Content);
        }

        // ---- Nesto#668: GET api/ExtractoProveedores/Pendientes ----

        [TestMethod]
        public async Task Pendientes_SinProveedor_400DeUstedYNoConsulta()
        {
            var lector = A.Fake<ILectorPendientesProveedor>();
            controller = new ExtractoProveedoresController(db, lector);

            foreach (string proveedor in new[] { null, "", "  " })
            {
                var resultado = await controller.GetPendientes(proveedor, "1") as BadRequestErrorMessageResult;

                Assert.IsNotNull(resultado);
                StringAssert.Contains(resultado.Message, "Indique el proveedor");
            }
            A.CallTo(lector).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task Pendientes_PideLosDelProveedorYLaEmpresaSoloSiViene()
        {
            var lector = A.Fake<ILectorPendientesProveedor>();
            var todas = new List<MovimientoPendienteProveedorDTO> { new MovimientoPendienteProveedorDTO { Id = 5 } };
            var ninguna = new List<MovimientoPendienteProveedorDTO>();
            A.CallTo(() => lector.Leer("999", null)).Returns(todas);
            A.CallTo(() => lector.Leer("999", "3")).Returns(ninguna);
            controller = new ExtractoProveedoresController(db, lector);

            Assert.AreSame(todas, ((OkNegotiatedContentResult<List<MovimientoPendienteProveedorDTO>>)await controller.GetPendientes(" 999 ", " ")).Content);
            Assert.AreSame(ninguna, ((OkNegotiatedContentResult<List<MovimientoPendienteProveedorDTO>>)await controller.GetPendientes("999", "3 ")).Content);
        }

        /// <summary>Con el enrutado de verdad: «Pendientes» no entra como {id} de otra acción, y las demás siguen donde estaban.</summary>
        [DataTestMethod]
        [DataRow("ExtractoProveedores/Pendientes?proveedor=999&empresa=1", "GetPendientes")]
        [DataRow("ExtractoProveedores/Pendientes?proveedor=999", "GetPendientes")]
        [DataRow("ExtractoProveedores/Pendientes", "GetPendientes")]
        [DataRow("ExtractoProveedores/BuscarPago?proveedor=999&fecha=2026-12-29&importe=1", "BuscarPago")]
        [DataRow("ExtractoProveedores?empresa=1&asiento=5", "GetExtractoProveedor")]
        [DataRow("ExtractoProveedores/5", "GetExtractoProveedor")]
        public void Enrutado_CadaUrlVaASuAccion(string url, string accion)
        {
            var config = new HttpConfiguration();
            config.MapHttpAttributeRoutes();
            _ = config.Routes.MapHttpRoute("DefaultApi", "api/{controller}/{id}", new { id = RouteParameter.Optional });
            config.EnsureInitialized();
            var request = new HttpRequestMessage(HttpMethod.Get, "http://localhost/api/" + url);
            IHttpRouteData ruta = config.Routes.GetRouteData(request);
            request.SetConfiguration(config);
            request.SetRouteData(ruta);
            HttpControllerDescriptor controlador = config.Services.GetHttpControllerSelector().SelectController(request);
            var contexto = new HttpControllerContext(config, ruta, request) { ControllerDescriptor = controlador };

            Assert.AreEqual(accion, config.Services.GetActionSelector().SelectAction(contexto).ActionName);
        }

        /// <summary>El contrato que lee Nesto (MovimientoExtractoProveedor): nombres exactos.</summary>
        [TestMethod]
        public void Pendientes_LosCamposQueEsperaNesto()
        {
            CollectionAssert.AreEquivalent(new[] { "Id", "Empresa", "Asiento", "Proveedor", "Contacto", "Fecha", "TipoApunte", "Documento", "DocumentoProveedor", "Efecto",
                "Concepto", "Importe", "ImportePendiente", "Vencimiento", "Estado", "FormaPago", "Delegacion", "FormaVenta" },
                typeof(MovimientoPendienteProveedorDTO).GetProperties().Select(p => p.Name).ToArray());
        }
    }
}
