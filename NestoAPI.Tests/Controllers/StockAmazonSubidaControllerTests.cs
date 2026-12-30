using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Controllers;
using NestoAPI.Infraestructure;
using NestoAPI.Infraestructure.CanalesExternos.Amazon.StockAmazon;
using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Security.Claims;
using System.Security.Principal;
using System.Threading.Tasks;
using System.Web.Http;
using System.Web.Http.Results;

namespace NestoAPI.Tests.Controllers
{
    /// <summary>NestoAPI#917 corte 3: GET api/CanalesExternos/Amazon/Stock/Subida y POST …/Ensayo.</summary>
    [TestClass]
    public class StockAmazonSubidaControllerTests
    {
        private static readonly DateTime AhoraUtc = new DateTime(2027, 1, 5, 6, 0, 0, DateTimeKind.Utc);
        private readonly ILectorParametrosUsuario parametros = A.Fake<ILectorParametrosUsuario>();
        private readonly IRepositorioSubidaStockAmazon repositorio = A.Fake<IRepositorioSubidaStockAmazon>();
        private readonly List<string> encolados = new List<string>();
        private Func<Task<ResultadoStockAmazonSombra>> sombra;

        [TestInitialize]
        public void Inicializar()
        {
            A.CallTo(() => parametros.LeerParametroSinDefecto(A<string>._, A<string>._, A<string>._)).Returns(null);
            Parametro(ParametrosSubidaStockAmazon.CLAVE_SKUS, "A,KM");
            A.CallTo(() => repositorio.TablaExiste()).Returns(true);
            A.CallTo(() => repositorio.LeerUltimasPasadas(A<int>._)).Returns(new List<RastroSubidaStockAmazon>
            {
                new RastroSubidaStockAmazon { Pasada = "2", Modo = "Real", Sku = "A" },
                new RastroSubidaStockAmazon { Pasada = "2", Modo = "Real", Sku = "KM" },
                new RastroSubidaStockAmazon { Pasada = "1", Modo = "Ensayo", Sku = "A" }
            });
            sombra = () => Task.FromResult(new ResultadoStockAmazonSombra
            {
                FechaInformeAmazonUtc = AhoraUtc.AddMinutes(-10),
                Todos =
                {
                    new DiferenciaStockAmazonDTO { Sku = "A", Producto = "A", Tipo = "Base", Origen = "Algete", EstadoListado = "Active", CantidadAmazon = 1, CantidadCalculada = 5 },
                    new DiferenciaStockAmazonDTO { Sku = "KM", Producto = "KM", Tipo = "Base", Origen = "ProductoNoExiste", EstadoListado = "Active", CantidadAmazon = 35, CantidadCalculada = 0 }
                }
            });
        }

        private void Parametro(string clave, string valor) => A.CallTo(() => parametros.LeerParametroSinDefecto("1", "(defecto)", clave)).Returns(valor);

        private StockAmazonSubidaController Controlador(string grupo = Constantes.GruposSeguridad.DIRECCION, bool sombraEncendida = true, IPrincipal usuario = null)
            => new StockAmazonSubidaController(_ => sombra(), () => sombraEncendida, parametros, () => repositorio, u => { encolados.Add(u); return "job-1"; }, () => AhoraUtc)
            {
                User = usuario ?? new GenericPrincipal(new GenericIdentity("NUEVAVISION\\Carlos"), new[] { grupo })
            };

        [TestMethod]
        public void LasRutas_ConAuthorize_YSinNingunaQueSubaDeVerdad()
        {
            var metodos = typeof(StockAmazonSubidaController).GetMethods().Where(m => m.GetCustomAttributes(typeof(RouteAttribute), true).Any()).ToList();

            CollectionAssert.AreEquivalent(new[] { "api/CanalesExternos/Amazon/Stock/Subida", "api/CanalesExternos/Amazon/Stock/Subida/Ensayo" },
                metodos.Select(m => ((RouteAttribute)m.GetCustomAttributes(typeof(RouteAttribute), true).Single()).Template).ToList());
            Assert.IsTrue(metodos.All(m => m.GetCustomAttributes(typeof(AuthorizeAttribute), true).Any()));
        }

        [TestMethod]
        public async Task Get_LoQueSubiriaCadaUno_OElMotivo_YLasPasadas()
        {
            var r = await Controlador(Constantes.GruposSeguridad.INFORMATICA).GetSubida() as OkNegotiatedContentResult<SubidaStockAmazonDTO>;

            Assert.AreEqual("Apagado", r.Content.Interruptor);
            Assert.IsNull(r.Content.MotivoGeneral);
            Assert.IsTrue(r.Content.Skus[0].Subir);
            Assert.AreEqual(5, r.Content.Skus[0].Cantidad);
            Assert.AreEqual(ReglaSubidaStockAmazon.MOTIVO_NO_EXISTE, r.Content.Skus[1].Motivo);
            CollectionAssert.AreEqual(new[] { "2", "1" }, r.Content.UltimasPasadas.Select(p => p.Pasada).ToList());
            Assert.AreEqual(2, r.Content.UltimasPasadas[0].Filas.Count);
            Assert.AreEqual(0, encolados.Count);
        }

        [TestMethod]
        public async Task Get_SinTabla_LoDice_YNoLaLee()
        {
            A.CallTo(() => repositorio.TablaExiste()).Returns(false);

            var r = await Controlador().GetSubida() as OkNegotiatedContentResult<SubidaStockAmazonDTO>;

            Assert.IsFalse(r.Content.TablaCreada);
            Assert.AreEqual(ServicioSubidaStockAmazon.MOTIVO_SIN_TABLA, r.Content.MotivoGeneral);
            A.CallTo(() => repositorio.LeerUltimasPasadas(A<int>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task Get_SiElCalculoFalla_SeSiguenViendoLasPasadas()
        {
            sombra = () => throw new TimeoutException("Amazon no contesta");

            var r = await Controlador().GetSubida() as OkNegotiatedContentResult<SubidaStockAmazonDTO>;

            Assert.AreEqual(ReglaSubidaStockAmazon.MOTIVO_SIN_CALCULO, r.Content.MotivoGeneral);
            Assert.AreEqual(2, r.Content.UltimasPasadas.Count);
        }

        [TestMethod]
        public void Ensayo_202_YSeEncolaConElUsuario()
        {
            var r = Controlador().PostEnsayo() as NegotiatedContentResult<EnsayoSubidaStockAmazonDTO>;

            Assert.AreEqual(HttpStatusCode.Accepted, r.StatusCode);
            Assert.AreEqual("job-1", r.Content.JobId);
            CollectionAssert.AreEqual(new[] { "NUEVAVISION\\Carlos" }, encolados);
        }

        [TestMethod]
        public void Ensayo_SinLista400_SinTablaOSinSombra503()
        {
            Assert.AreEqual(HttpStatusCode.ServiceUnavailable, (Controlador(sombraEncendida: false).PostEnsayo() as NegotiatedContentResult<string>).StatusCode);
            A.CallTo(() => repositorio.TablaExiste()).Returns(false);
            Assert.AreEqual(HttpStatusCode.ServiceUnavailable, (Controlador().PostEnsayo() as NegotiatedContentResult<string>).StatusCode);
            Parametro(ParametrosSubidaStockAmazon.CLAVE_SKUS, "");
            Assert.IsInstanceOfType(Controlador().PostEnsayo(), typeof(BadRequestErrorMessageResult));
            Assert.AreEqual(0, encolados.Count);
        }

        [TestMethod]
        public async Task LosDemas_403()
        {
            var cliente = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim("cliente", "15191") }, "Bearer"));
            foreach (StockAmazonSubidaController c in new[] { Controlador("Compras"), Controlador(usuario: cliente) })
            {
                Assert.AreEqual(HttpStatusCode.Forbidden, (await c.GetSubida() as NegotiatedContentResult<string>).StatusCode);
                Assert.AreEqual(HttpStatusCode.Forbidden, (c.PostEnsayo() as NegotiatedContentResult<string>).StatusCode);
            }
            Assert.AreEqual(0, encolados.Count);
        }
    }
}
