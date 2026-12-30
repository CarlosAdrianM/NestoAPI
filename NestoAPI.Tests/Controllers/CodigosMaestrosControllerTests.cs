using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Controllers;
using NestoAPI.Infraestructure.Maestros;
using NestoAPI.Infraestructure.Seguridad;
using Newtonsoft.Json;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.Caching;
using System.Threading.Tasks;
using System.Web.Http;
using System.Web.Http.Results;

namespace NestoAPI.Tests.Controllers
{
    /// <summary>Nesto#669: GET api/CodigosMaestros, su regla y su caché.</summary>
    [TestClass]
    public class CodigosMaestrosControllerTests
    {
        private ILectorCodigosMaestros lector;
        private CodigosMaestrosController controlador;

        [TestInitialize]
        public void Preparar()
        {
            lector = A.Fake<ILectorCodigosMaestros>();
            A.CallTo(() => lector.Leer(A<string>._, A<string>._)).Returns(new List<CodigoMaestroDTO>());
            controlador = new CodigosMaestrosController(new ServicioCodigosMaestros(lector, new MemoryCache("CodigosMaestrosTests")));
        }

        private async Task<CodigosMaestrosDTO> Pedir(string empresa, string campos)
            => (await controlador.GetCodigosMaestros(empresa, campos) as OkNegotiatedContentResult<CodigosMaestrosDTO>)?.Content;

        [TestMethod]
        public void Separar_SinMayusculas_EnElOrdenPedido_SinRepetirYConLosNoConocidosAparte()
        {
            ReglaCodigosMaestros.Separar(" delegacion ,CENTROCOSTE,,LoQueSea,Delegacion,loquesea, Clientes; DROP", out List<string> conocidos, out List<string> noConocidos);

            CollectionAssert.AreEqual(new[] { "Delegacion", "CentroCoste" }, conocidos);
            CollectionAssert.AreEqual(new[] { "LoQueSea", "Clientes; DROP" }, noConocidos);
        }

        [TestMethod]
        public void ElCatalogo_TieneUnaLecturaPorCampo()
        {
            CollectionAssert.AreEquivalent(ReglaCodigosMaestros.CAMPOS.ToArray(), LectorCodigosMaestrosSql.CamposConLectura.ToArray());
        }

        [TestMethod]
        public void Preparar_SinRellenoPorCodigoSinBlancosNiRepetidos()
        {
            List<CodigoMaestroDTO> r = ReglaCodigosMaestros.Preparar(new[]
            {
                new CodigoMaestroDTO { Codigo = "VTA", Descripcion = "Ventas  ", DependeDe = new Dictionary<string, string> { { "Delegacion", "REI" } } },
                new CodigoMaestroDTO { Codigo = "VTA ", Descripcion = "Ventas", DependeDe = new Dictionary<string, string> { { "Delegacion", "ALG " } } },
                new CodigoMaestroDTO { Codigo = "adm", Rellena = new Dictionary<string, string> { { "Delegacion", "ALG " }, { "Departamento", "   " } } },
                new CodigoMaestroDTO { Codigo = "adm " },
                new CodigoMaestroDTO { Codigo = "   " },
                new CodigoMaestroDTO { Codigo = "B1", Rellena = new Dictionary<string, string> { { "Delegacion", null } } }
            });

            CollectionAssert.AreEqual(new[] { "adm", "B1", "VTA", "VTA" }, r.Select(c => c.Codigo).ToArray(), "Las mayúsculas, las de la tabla");
            Assert.AreEqual("ALG", r[0].Rellena.Single().Value, "Solo las claves con valor, sin relleno");
            Assert.AreEqual(string.Empty, r[0].Descripcion);
            Assert.IsNull(r[1].Rellena);
            CollectionAssert.AreEqual(new[] { "ALG", "REI" }, r.Skip(2).Select(c => c.DependeDe["Delegacion"]).ToArray());
        }

        [TestMethod]
        public async Task Get_ElJsonEsElDelContrato()
        {
            A.CallTo(() => lector.Leer("1", "CentroCoste")).Returns(new List<CodigoMaestroDTO>
            {
                new CodigoMaestroDTO { Codigo = "CA ", Descripcion = "Carlos", Rellena = new Dictionary<string, string> { { "Delegacion", "ALG" }, { "Departamento", "ADM" } } }
            });

            CodigosMaestrosDTO r = await Pedir("1  ", "centrocoste,LoQueSea");

            Assert.AreEqual("{\"Empresa\":\"1\",\"Campos\":[{\"Campo\":\"CentroCoste\",\"Codigos\":[{\"Codigo\":\"CA\",\"Descripcion\":\"Carlos\",\"Anulado\":false," +
                "\"Rellena\":{\"Delegacion\":\"ALG\",\"Departamento\":\"ADM\"},\"DependeDe\":null}]}],\"NoConocidos\":[\"LoQueSea\"]}", JsonConvert.SerializeObject(r));
        }

        [TestMethod]
        public async Task Get_SegundaVez_DeLaCachePorEmpresaYCampo()
        {
            _ = await Pedir("1", "Ruta");
            _ = await Pedir("1", "ruta,Vendedor");
            _ = await Pedir("3", "Ruta");

            A.CallTo(() => lector.Leer("1", "Ruta")).MustHaveHappenedOnceExactly();
            A.CallTo(() => lector.Leer("1", "Vendedor")).MustHaveHappenedOnceExactly();
            A.CallTo(() => lector.Leer("3", "Ruta")).MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public async Task Get_SinEmpresaOSinCampos_400DeUsted()
        {
            foreach (string[] caso in new[] { new[] { null, "Ruta" }, new[] { " ", "Ruta" }, new[] { "1234", "Ruta" }, new[] { "1", null }, new[] { "1", " , " } })
            {
                var r = await controlador.GetCodigosMaestros(caso[0], caso[1]) as BadRequestErrorMessageResult;
                StringAssert.StartsWith(r?.Message, "Indique");
            }
            Assert.AreEqual(0, (await Pedir("1", "LoQueSea")).Campos.Count, "Solo desconocidos: 200");
            A.CallTo(lector).MustNotHaveHappened();
        }

        [TestMethod]
        public void PideIdentificarse_YCerradoAClientesDeLaTienda()
        {
            Assert.AreEqual(1, typeof(CodigosMaestrosController).GetCustomAttributes(typeof(AuthorizeAttribute), false).Length);
            Assert.AreEqual(1, typeof(CodigosMaestrosController).GetCustomAttributes(typeof(CerradoAClientesTiendaAttribute), false).Length);
        }
    }
}
