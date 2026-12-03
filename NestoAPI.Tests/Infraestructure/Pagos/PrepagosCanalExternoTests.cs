using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Security.Principal;
using System.Web.Http;
using System.Web.Http.Results;
using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Controllers;
using NestoAPI.Infraestructure.Pagos;
using NestoAPI.Infraestructure.Seguridad;
using NestoAPI.Models;

namespace NestoAPI.Tests.Infraestructure.Pagos
{
    /// <summary>
    /// Diferencia de cambio de Amazon (Carlos 03/12/26): POST api/Prepagos/CanalExterno/Buscar, el prepago en euros de cada AmazonOrderId
    /// (suma de los prepagos cuyo concepto lo contiene, con o sin «FBA »), solo lectura, una consulta para toda la lista.
    /// </summary>
    [TestClass]
    public class PrepagosCanalExternoTests
    {
        private static readonly DateTime HOY = new DateTime(2026, 12, 3);
        private const string ID_1 = "406-1234567-1234567";
        private const string ID_2 = "171-7654321-7654321";
        private const string ID_3 = "028-0000000-0000001";

        private static FilaPrepagoCanalExterno Fila(int id, string orderIdConsulta, string concepto, decimal importe, int pedido = 931000,
            string cuenta = "55500014  ", string factura = null) => new FilaPrepagoCanalExterno
            {
                OrderId = orderIdConsulta,
                Id = id,
                Pedido = pedido,
                Importe = importe,
                CuentaContable = cuenta,
                ConceptoAdicional = concepto,
                Factura = factura,
                FechaModificacion = HOY.AddDays(-10)
            };

        private static PeticionPrepagosCanalExternoDTO Peticion(params string[] ids)
            => new PeticionPrepagosCanalExternoDTO { Empresa = "1", AmazonOrderIds = ids.ToList() };

        // ---- La regla ----

        [TestMethod]
        public void Normalizar_QuitaFbaEspaciosYRepetidos_YRespetaElOrden()
        {
            string motivo = ReglaPrepagosCanalExterno.Normalizar(Peticion(" " + ID_2, "FBA " + ID_1, ID_2, "", null), out List<string> ids, out int meses);

            Assert.IsNull(motivo);
            CollectionAssert.AreEqual(new[] { ID_2, ID_1 }, ids);
            Assert.AreEqual(ReglaPrepagosCanalExterno.MESES_POR_DEFECTO, meses);
        }

        [TestMethod]
        public void Normalizar_SinEmpresaSinIdsOConMesesFueraDeRango_Motivo()
        {
            Assert.IsNotNull(ReglaPrepagosCanalExterno.Normalizar(null, out _, out _));
            Assert.IsNotNull(ReglaPrepagosCanalExterno.Normalizar(new PeticionPrepagosCanalExternoDTO { AmazonOrderIds = new List<string> { ID_1 } }, out _, out _));
            Assert.IsNotNull(ReglaPrepagosCanalExterno.Normalizar(Peticion(), out _, out _));
            var p = Peticion(ID_1);
            p.Meses = 0;
            Assert.IsNotNull(ReglaPrepagosCanalExterno.Normalizar(p, out _, out _));
            p.Meses = 37;
            Assert.IsNotNull(ReglaPrepagosCanalExterno.Normalizar(p, out _, out _));
            p.Meses = 3;
            Assert.IsNull(ReglaPrepagosCanalExterno.Normalizar(p, out _, out int meses));
            Assert.AreEqual(3, meses);
        }

        [TestMethod]
        public void Normalizar_CaracteresQueNoSonDeUnOrderId_SeRechazan()
        {
            // Nada de comodines del LIKE ni comillas
            string motivo = ReglaPrepagosCanalExterno.Normalizar(Peticion(ID_1, "406-%", "a'b"), out _, out _);

            StringAssert.Contains(motivo, "406-%");
            StringAssert.Contains(motivo, "a'b");
        }

        [TestMethod]
        public void Normalizar_MasDelTope_SeRechaza()
        {
            string[] ids = Enumerable.Range(0, ReglaPrepagosCanalExterno.MAXIMO_IDS + 1).Select(i => $"406-{i:0000000}-0000000").ToArray();

            StringAssert.Contains(ReglaPrepagosCanalExterno.Normalizar(Peticion(ids), out _, out _), "Como mucho 500");
            Assert.IsNull(ReglaPrepagosCanalExterno.Normalizar(Peticion(ids.Take(500).ToArray()), out _, out _));
        }

        [TestMethod]
        public void Agrupar_UnPrepago_ConFbaOSinEl()
        {
            var filas = new[]
            {
                Fila(1, ID_1, "Amazon.co.uk FBA " + ID_1, 55.11m, factura: "NV26/01234"),
                Fila(2, ID_2, "Amazon.de " + ID_2, 20m)
            };

            RespuestaPrepagosCanalExternoDTO r = ReglaPrepagosCanalExterno.Agrupar(new[] { ID_1, ID_2, ID_3 }, filas, HOY.AddMonths(-12));

            Assert.AreEqual(2, r.Prepagos.Count);
            PrepagoCanalExternoDTO uk = r.Prepagos[0];
            Assert.AreEqual(ID_1, uk.AmazonOrderId);
            Assert.AreEqual(55.11m, uk.Importe);
            Assert.AreEqual("55500014", uk.CuentaContable);
            Assert.AreEqual(931000, uk.Pedido);
            Assert.IsTrue(uk.Facturado);
            Assert.AreEqual(1, uk.NumeroPrepagos);
            Assert.IsFalse(r.Prepagos[1].Facturado);
            CollectionAssert.AreEqual(new[] { ID_3 }, r.NoEncontrados);
            Assert.AreEqual(0, r.ConVariosPrepagos.Count);
            Assert.AreEqual(HOY.AddMonths(-12), r.Desde);
        }

        [TestMethod]
        public void Agrupar_VariosPrepagos_SumaYDaElDetalle()
        {
            var filas = new[]
            {
                Fila(1, ID_1, "Amazon.es " + ID_1, 30m, pedido: 931000, factura: "NV26/1"),
                Fila(2, ID_1, "Amazon.es " + ID_1, -5m, pedido: 931050, cuenta: "57200020")
            };

            RespuestaPrepagosCanalExternoDTO r = ReglaPrepagosCanalExterno.Agrupar(new[] { ID_1 }, filas, HOY);

            PrepagoCanalExternoDTO p = r.Prepagos.Single();
            Assert.AreEqual(25m, p.Importe);
            Assert.IsNull(p.CuentaContable, "cuentas distintas");
            Assert.IsNull(p.Pedido, "pedidos distintos");
            Assert.IsFalse(p.Facturado, "uno sin facturar");
            Assert.AreEqual(2, p.NumeroPrepagos);
            Assert.AreEqual(2, p.Detalle.Count);
            Assert.AreEqual("NV26/1", p.Detalle[0].Factura);
            CollectionAssert.AreEqual(new[] { ID_1 }, r.ConVariosPrepagos);
        }

        [TestMethod]
        public void Agrupar_FilaRepetidaOQueNoContieneElId_NoCuenta()
        {
            var filas = new[]
            {
                Fila(1, ID_1, "Amazon.es " + ID_1, 30m),
                Fila(1, ID_1, "Amazon.es " + ID_1, 30m),
                Fila(9, ID_1, "Otro concepto", 99m)
            };

            PrepagoCanalExternoDTO p = ReglaPrepagosCanalExterno.Agrupar(new[] { ID_1 }, filas, HOY).Prepagos.Single();

            Assert.AreEqual(30m, p.Importe);
            Assert.AreEqual(1, p.NumeroPrepagos);
        }

        // ---- La consulta ----

        [TestMethod]
        public void Sql_UnaSolaConsulta_ConUnParametroPorId_AcotadaPorEmpresaYFecha()
        {
            string sql = LectorPrepagosCanalExternoSql.Sql(3);

            StringAssert.Contains(sql, "(VALUES (@id0), (@id1), (@id2)) AS i(OrderId)");
            StringAssert.Contains(sql, "p.ConceptoAdicional LIKE N'%' + i.OrderId + N'%'");
            StringAssert.Contains(sql, "WHERE p.Empresa = @empresa AND p.FechaModificacion >= @desde");
            Assert.IsFalse(sql.Contains("Origen"), "no se filtra por Origen: los de antes del 01/12/26 no lo llevan");
            var parametros = LectorPrepagosCanalExternoSql.Parametros("1 ", new[] { ID_1, ID_2, ID_3 }, HOY);
            Assert.AreEqual(5, parametros.Count);
            Assert.AreEqual("1", parametros.Single(x => x.ParameterName == "@empresa").Value);
            Assert.AreEqual(ID_3, parametros.Single(x => x.ParameterName == "@id2").Value);
        }

        [TestMethod]
        public void Consulta_LeeUnaVezConLaVentanaDeMeses()
        {
            var lector = A.Fake<ILectorPrepagosCanalExterno>();
            A.CallTo(() => lector.Leer(A<string>._, A<IList<string>>._, A<DateTime>._)).Returns(new List<FilaPrepagoCanalExterno>());
            var peticion = Peticion(ID_1, ID_2);
            peticion.Meses = 6;

            RespuestaPrepagosCanalExternoDTO r = new ConsultaPrepagosCanalExterno(lector).Buscar(peticion, HOY.AddHours(15), out string motivo);

            Assert.IsNull(motivo);
            Assert.AreEqual(new DateTime(2026, 6, 3), r.Desde);
            CollectionAssert.AreEqual(new[] { ID_1, ID_2 }, r.NoEncontrados);
            A.CallTo(() => lector.Leer("1", A<IList<string>>.That.Matches(l => l.Count == 2), new DateTime(2026, 6, 3))).MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public void Consulta_PeticionMala_NoLee()
        {
            var lector = A.Fake<ILectorPrepagosCanalExterno>();

            Assert.IsNull(new ConsultaPrepagosCanalExterno(lector).Buscar(Peticion(), HOY, out string motivo));
            Assert.IsNotNull(motivo);
            A.CallTo(() => lector.Leer(A<string>._, A<IList<string>>._, A<DateTime>._)).MustNotHaveHappened();
        }

        // ---- El controlador ----

        private static PrepagosController Controlador(string grupo, ILectorPrepagosCanalExterno lector) =>
            new PrepagosController(null, () => new ConsultaPrepagosCanalExterno(lector))
            {
                User = new GenericPrincipal(new GenericIdentity("Enrique", "Bearer"), grupo == null ? new string[0] : new[] { grupo })
            };

        [TestMethod]
        public void Controlador_Administracion_DevuelveLosPrepagos()
        {
            var lector = A.Fake<ILectorPrepagosCanalExterno>();
            A.CallTo(() => lector.Leer(A<string>._, A<IList<string>>._, A<DateTime>._))
                .Returns(new List<FilaPrepagoCanalExterno> { Fila(1, ID_1, "Amazon.co.uk " + ID_1, 55.11m) });

            var r = Controlador(Constantes.GruposSeguridad.ADMINISTRACION, lector).BuscarPrepagosCanalExterno(Peticion(ID_1, ID_2))
                as OkNegotiatedContentResult<RespuestaPrepagosCanalExternoDTO>;

            Assert.IsNotNull(r);
            Assert.AreEqual(55.11m, r.Content.Prepagos.Single().Importe);
            CollectionAssert.AreEqual(new[] { ID_2 }, r.Content.NoEncontrados);
        }

        [TestMethod]
        public void Controlador_SinPermiso_403SinLeer()
        {
            var lector = A.Fake<ILectorPrepagosCanalExterno>();

            var r = Controlador("Almacén", lector).BuscarPrepagosCanalExterno(Peticion(ID_1)) as NegotiatedContentResult<string>;

            Assert.AreEqual(HttpStatusCode.Forbidden, r.StatusCode);
            Assert.AreEqual(PrepagosController.MENSAJE_SIN_PERMISO_CANAL_EXTERNO, r.Content);
            A.CallTo(() => lector.Leer(A<string>._, A<IList<string>>._, A<DateTime>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public void Controlador_PeticionMala_400()
        {
            var r = Controlador(Constantes.GruposSeguridad.DIRECCION, A.Fake<ILectorPrepagosCanalExterno>())
                .BuscarPrepagosCanalExterno(Peticion()) as BadRequestErrorMessageResult;

            Assert.IsNotNull(r);
            StringAssert.Contains(r.Message, "AmazonOrderIds");
        }

        [TestMethod]
        public void Controlador_FallaLaLectura_500DeUsted()
        {
            var lector = A.Fake<ILectorPrepagosCanalExterno>();
            A.CallTo(() => lector.Leer(A<string>._, A<IList<string>>._, A<DateTime>._)).Throws(new InvalidOperationException("timeout"));

            var r = Controlador(Constantes.GruposSeguridad.INFORMATICA, lector).BuscarPrepagosCanalExterno(Peticion(ID_1)) as NegotiatedContentResult<string>;

            Assert.AreEqual(HttpStatusCode.InternalServerError, r.StatusCode);
            Assert.AreEqual(PrepagosController.MENSAJE_NO_SE_PUEDE_LEER_CANAL_EXTERNO, r.Content);
        }

        [TestMethod]
        public void Controlador_AutorizadoYCerradoAClientesDeLaTienda_YRutaPost()
        {
            Assert.IsNotNull(typeof(PrepagosController).GetCustomAttribute<AuthorizeAttribute>());
            Assert.IsNotNull(typeof(PrepagosController).GetCustomAttribute<CerradoAClientesTiendaAttribute>());
            MethodInfo accion = typeof(PrepagosController).GetMethod(nameof(PrepagosController.BuscarPrepagosCanalExterno));
            Assert.IsNotNull(accion.GetCustomAttribute<HttpPostAttribute>());
            Assert.AreEqual("api/Prepagos/CanalExterno/Buscar", accion.GetCustomAttribute<RouteAttribute>().Template);
        }
    }
}
