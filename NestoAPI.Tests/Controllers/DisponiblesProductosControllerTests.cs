using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Controllers;
using NestoAPI.Infraestructure.Productos;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Security.Claims;
using System.Security.Principal;
using System.Web.Http.Results;

namespace NestoAPI.Tests.Controllers
{
    /// <summary>Sugerencia 1555 (Carlos, 02/12/26): disponible por almacén de varios productos, para la pestaña «Kit» de la ficha.</summary>
    [TestClass]
    public class DisponiblesProductosControllerTests
    {
        private static DisponiblesProductosController Controlador(ILectorDisponiblesProductos lector, IPrincipal usuario = null)
        {
            return new DisponiblesProductosController(() => lector)
            {
                User = usuario ?? new GenericPrincipal(new GenericIdentity("NUEVAVISION\\Carlos"), new string[0])
            };
        }

        [TestMethod]
        public void Regla_DisponiblePorAlmacen_EsLaDeLaFicha_StockMenosPendienteMasReposicionSinNegativos()
        {
            var filas = new List<CantidadesStockAlmacen>
            {
                new CantidadesStockAlmacen { Producto = "A", Almacen = "ALG", Stock = 10, PendienteEntregar = 3, PendienteReposicion = 2 },
                new CantidadesStockAlmacen { Producto = "A", Almacen = "REI", Stock = 1, PendienteEntregar = 4 }
            };

            DisponibleProductoDTO a = ReglaDisponiblesProductos.Montar(new[] { "A" }, new[] { "ALG", "REI", "ALC" }, filas).Single();

            Assert.AreEqual(9, a.Almacenes[0].CantidadDisponible, "10 − 3 + 2");
            Assert.AreEqual(0, a.Almacenes[1].CantidadDisponible, "1 − 4: nunca negativo");
            Assert.AreEqual(0, a.Almacenes[2].CantidadDisponible, "sin filas: todo a cero");
            Assert.AreEqual("ALC", a.Almacenes[2].Almacen);
            // El total es el de la empresa (CalcularCantidadDisponibleTotal): Σ stock − Σ pendiente = 11 − 7, sin reposición
            Assert.AreEqual(4, a.CantidadDisponibleTotal);
        }

        [TestMethod]
        public void Regla_ProductosSinFilasYRepetidos_UnoPorProductoEnSuOrden()
        {
            List<DisponibleProductoDTO> r = ReglaDisponiblesProductos.Montar(new[] { " B ", "A", "b", "" }, new[] { "ALG" },
                new[] { new CantidadesStockAlmacen { Producto = "A  ", Almacen = "ALG ", Stock = 5 } });

            CollectionAssert.AreEqual(new[] { "B", "A" }, r.Select(p => p.Producto).ToList());
            Assert.AreEqual(0, r[0].Almacenes.Single().CantidadDisponible);
            Assert.AreEqual(5, r[1].Almacenes.Single().CantidadDisponible, "el relleno de espacios de la BD no impide casar");
        }

        [TestMethod]
        public void Sql_UnParametroPorProductoYAlmacen_YSinTryConvert()
        {
            string sql = LectorDisponiblesProductosSql.ConstruirSql(3, 2);

            StringAssert.Contains(sql, "@p0, @p1, @p2");
            StringAssert.Contains(sql, "@a0, @a1");
            Assert.IsFalse(sql.Contains("{PRODUCTOS}") || sql.Contains("{ALMACENES}"));
            Assert.IsFalse(sql.Contains("TRY_CONVERT"));
        }

        [TestMethod]
        public void GetDisponibles_SinProductos_400()
        {
            Assert.IsInstanceOfType(Controlador(A.Fake<ILectorDisponiblesProductos>()).GetDisponibles(" , "), typeof(BadRequestErrorMessageResult));
        }

        [TestMethod]
        public void GetDisponibles_Demasiados_400SinLeer()
        {
            ILectorDisponiblesProductos lector = A.Fake<ILectorDisponiblesProductos>();
            string productos = string.Join(",", Enumerable.Range(1, ReglaDisponiblesProductos.MAXIMO_PRODUCTOS + 1));

            Assert.IsInstanceOfType(Controlador(lector).GetDisponibles(productos), typeof(BadRequestErrorMessageResult));
            A.CallTo(() => lector.Leer(A<IReadOnlyList<string>>._, A<IReadOnlyList<string>>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public void GetDisponibles_ClienteDeLaTienda_403()
        {
            var identidad = new ClaimsIdentity(new[] { new Claim("cliente", "15191") }, "JWT");
            var r = Controlador(A.Fake<ILectorDisponiblesProductos>(), new ClaimsPrincipal(identidad)).GetDisponibles("A");

            Assert.AreEqual(HttpStatusCode.Forbidden, (r as NegotiatedContentResult<string>)?.StatusCode);
        }

        [TestMethod]
        public void GetDisponibles_LeeUnaVezTodosLosProductosEnLosTresAlmacenes()
        {
            ILectorDisponiblesProductos lector = A.Fake<ILectorDisponiblesProductos>();
            A.CallTo(() => lector.Leer(A<IReadOnlyList<string>>._, A<IReadOnlyList<string>>._))
                .Returns(new List<CantidadesStockAlmacen> { new CantidadesStockAlmacen { Producto = "17404", Almacen = "REI", Stock = 2 } });

            var r = Controlador(lector).GetDisponibles("17404,30225") as OkNegotiatedContentResult<List<DisponibleProductoDTO>>;

            Assert.IsNotNull(r);
            Assert.AreEqual(2, r.Content.Count);
            CollectionAssert.AreEqual(new[] { "ALG", "REI", "ALC" }, r.Content[0].Almacenes.Select(a => a.Almacen).ToList());
            Assert.AreEqual(2, r.Content[0].Almacenes[1].CantidadDisponible);
            A.CallTo(() => lector.Leer(
                    A<IReadOnlyList<string>>.That.Matches(p => p.Count == 2 && p[0] == "17404" && p[1] == "30225"),
                    A<IReadOnlyList<string>>.That.Matches(a => a.Count == 3)))
                .MustHaveHappenedOnceExactly();
        }
    }
}
