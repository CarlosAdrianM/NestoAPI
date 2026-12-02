using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Controllers;
using NestoAPI.Infraestructure;
using NestoAPI.Infraestructure.Clientes;
using NestoAPI.Infraestructure.Sincronizacion;
using NestoAPI.Models;
using NestoAPI.Tests.Helpers;
using System.Collections.Generic;
using System.Data.Entity;
using System.Data.Entity.Infrastructure;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using System.Web.Http.Controllers;
using System.Web.Http.Results;

namespace NestoAPI.Tests.Infrastructure
{
    /// <summary>
    /// Caso del 01/12/26: a un vendedor le salió en NestoApp un 20 % en un producto de Cazcarra «que yo no le he puesto». Era el Outlet:
    /// estado 4, categoría secundaria COS/OUM (#643) y la fila «familia Cazcarra + COS/OUM, 20 %, Campana = Outlet». La API ahora dice
    /// de dónde sale (MotivoDescuento / OrigenDescuento) sin cambiar ningún precio ni descuento.
    /// </summary>
    [TestClass]
    public class MotivoDescuentoTests
    {
        private const string PRODUCTO = "41500";

        private NVEntities db;
        private DbSet<DescuentosProducto> fakeDescuentos;
        private DbSet<ProductoCategoriaSecundaria> fakeCategorias;

        [TestInitialize]
        public void Setup()
        {
            db = A.Fake<NVEntities>();
            fakeDescuentos = A.Fake<DbSet<DescuentosProducto>>(o => o.Implements<IQueryable<DescuentosProducto>>().Implements<IDbAsyncEnumerable<DescuentosProducto>>());
            fakeCategorias = A.Fake<DbSet<ProductoCategoriaSecundaria>>(o => o.Implements<IQueryable<ProductoCategoriaSecundaria>>().Implements<IDbAsyncEnumerable<ProductoCategoriaSecundaria>>());
            A.CallTo(() => db.DescuentosProductoes).Returns(fakeDescuentos);
            A.CallTo(() => db.ProductosCategoriasSecundarias).Returns(fakeCategorias);
            Configurar(fakeCategorias, new List<ProductoCategoriaSecundaria>
            {
                new ProductoCategoriaSecundaria { Empresa = "1", Número = PRODUCTO, Orden = 1, Grupo = "COS", SubGrupo = "OUM" }
            }.AsQueryable());
            Configurar(fakeDescuentos, new List<DescuentosProducto>().AsQueryable());
        }

        private static Producto Cazcarra() => new Producto
        {
            Empresa = "1",
            Número = PRODUCTO,
            Nombre = "ESMALTE CAZCARRA",
            PVP = 10m,
            Familia = "Cazcarra",
            Grupo = "COS",
            SubGrupo = "202",
            Estado = 4,
            Aplicar_Dto = true
        };

        private static DescuentosProducto FilaOutletCazcarra() => new DescuentosProducto
        {
            Empresa = "1", Familia = "Cazcarra", GrupoProducto = "COS", SubGrupoProducto = "OUM", CantidadMínima = 1, Descuento = 0.20m,
            Campana = "Outlet", Producto = new Producto { Número = "OTRO" }
        };

        private void Descuentos(params DescuentosProducto[] filas) => Configurar(fakeDescuentos, filas.ToList().AsQueryable());

        private PrecioDescuentoProducto Calcular(string cliente = "15191")
        {
            var datos = new PrecioDescuentoProducto { producto = Cazcarra(), cliente = cliente, contacto = "0", cantidad = 1, aplicarDescuento = true };
            GestorPrecios.calcularDescuentoProducto(datos, db);
            return datos;
        }

        // ---------- LA REGLA ----------

        [TestMethod]
        public void Regla_CategoriaOutletOCampanaOutlet_DescuentoPorOutlet()
        {
            foreach (MotivoDescuentoProducto m in new[]
            {
                ReglaMotivoDescuento.Decidir(null, "COS", "OUM", 0.2m),
                ReglaMotivoDescuento.Decidir(null, "cos ", "out", 0.2m),
                ReglaMotivoDescuento.Decidir(null, "PEL", "OUT", 0.2m),
                ReglaMotivoDescuento.Decidir(" outlet ", null, null, 0.2m)
            })
            {
                Assert.AreEqual("Descuento por Outlet", m.Texto);
                Assert.AreEqual("Outlet", m.Origen);
            }
        }

        [TestMethod]
        public void Regla_OtraCampana_DescuentoDeLaCampana()
        {
            MotivoDescuentoProducto m = ReglaMotivoDescuento.Decidir("Black Friday ", null, null, 0.1m);
            Assert.AreEqual("Descuento de la campaña Black Friday", m.Texto);
            Assert.AreEqual("Campana", m.Origen);
        }

        [TestMethod]
        public void Regla_SinCampanaNiOutletOSinDescuento_Nada()
        {
            Assert.IsNull(ReglaMotivoDescuento.Decidir(null, "COS", "202", 0.2m).Texto, "una categoría que no es del Outlet");
            Assert.IsNull(ReglaMotivoDescuento.Decidir("", null, null, 0.2m).Origen);
            Assert.IsNull(ReglaMotivoDescuento.Decidir("Outlet", "COS", "OUM", 0m).Texto, "sin descuento no hay motivo");
            Assert.IsNull(ReglaMotivoDescuento.Decidir((DescuentosProducto)null, 0.2m).Texto);
        }

        // ---------- el motor: la fila que ya ha leído ----------

        [TestMethod]
        public void CasoCazcarraCosOum_ElMotorDiceQueEsPorOutlet_YNoCambiaElDescuento()
        {
            Descuentos(FilaOutletCazcarra());
            PrecioDescuentoProducto datos = Calcular();
            Assert.AreEqual(0.20m, datos.descuentoCalculado, "el descuento es el de siempre");
            Assert.AreEqual(10m, datos.precioCalculado);
            MotivoDescuentoProducto m = ReglaMotivoDescuento.De(datos, datos.descuentoCalculado);
            Assert.AreEqual("Descuento por Outlet", m.Texto);
            Assert.AreEqual("Outlet", m.Origen);
        }

        [TestMethod]
        public void DescuentoDeFamiliaNormal_SinMotivo()
        {
            Descuentos(new DescuentosProducto { Empresa = "1", Familia = "Cazcarra", CantidadMínima = 1, Descuento = 0.10m, Producto = new Producto { Número = "OTRO" } });
            PrecioDescuentoProducto datos = Calcular();
            Assert.AreEqual(0.10m, datos.descuentoCalculado);
            Assert.IsNull(ReglaMotivoDescuento.De(datos, datos.descuentoCalculado).Origen);
        }

        [TestMethod]
        public void ElDelClientePisaAlOutlet_SinMotivo()
        {
            Descuentos(FilaOutletCazcarra(),
                new DescuentosProducto { Empresa = "1", Nº_Cliente = "15191", Familia = "Cazcarra", CantidadMínima = 1, Descuento = 0.25m, Producto = new Producto { Número = "OTRO" } });
            PrecioDescuentoProducto datos = Calcular();
            Assert.AreEqual(0.25m, datos.descuentoCalculado);
            Assert.IsNull(ReglaMotivoDescuento.De(datos, datos.descuentoCalculado).Texto, "el suyo es el normal del cliente");
        }

        [TestMethod]
        public void CampanaDelProductoQueGana_DescuentoDeLaCampana()
        {
            Descuentos(FilaOutletCazcarra(),
                new DescuentosProducto { Empresa = "1", Nº_Producto = PRODUCTO, CantidadMínima = 1, Descuento = 0.30m, Campana = "Black Friday", Producto = new Producto { Número = PRODUCTO } });
            PrecioDescuentoProducto datos = Calcular();
            Assert.AreEqual(0.30m, datos.descuentoCalculado);
            Assert.AreEqual("Descuento de la campaña Black Friday", ReglaMotivoDescuento.De(datos, datos.descuentoCalculado).Texto);
        }

        [TestMethod]
        public void PrecioEspecialQueGana_SinDescuentoNiMotivo()
        {
            Descuentos(FilaOutletCazcarra(),
                new DescuentosProducto { Empresa = "1", Nº_Cliente = "15191", Contacto = "0", Nº_Producto = PRODUCTO, CantidadMínima = 1, Precio = 5m, Producto = new Producto { Número = PRODUCTO } });
            PrecioDescuentoProducto datos = Calcular();
            Assert.AreEqual(0m, datos.descuentoCalculado);
            Assert.IsNull(datos.filaDescuento);
            Assert.IsNull(ReglaMotivoDescuento.De(datos, datos.descuentoCalculado).Texto);
        }

        // ---------- los campos viajan ----------

        [TestMethod]
        public async Task CargarPrecio_DevuelveMotivoYOrigen()
        {
            NVEntities dbControlador = A.Fake<NVEntities>();
            var empresas = A.Fake<DbSet<Empresa>>(o => o.Implements<IQueryable<Empresa>>().Implements<IDbAsyncEnumerable<Empresa>>());
            Configurar(empresas, new List<Empresa> { new Empresa { Número = "1", IVA_por_defecto = "G21" } }.AsQueryable());
            A.CallTo(() => dbControlador.Empresas).Returns(empresas);
            var productos = A.Fake<DbSet<Producto>>(o => o.Implements<IQueryable<Producto>>().Implements<IDbAsyncEnumerable<Producto>>());
            Configurar(productos, new List<Producto> { Cazcarra() }.AsQueryable());
            A.CallTo(() => dbControlador.Productos).Returns(productos);
            var controller = new PlantillaVentasController(A.Fake<IServicioPlantillaVenta>(), dbControlador)
            {
                CalcularDescuentoProducto = p => GestorPrecios.calcularDescuentoProducto(p, db)
            };
            Descuentos(FilaOutletCazcarra());

            var r = await controller.GetCargarPrecio("1", "15191", "0", PRODUCTO, 1, true) as OkNegotiatedContentResult<PrecioProductoDTO>;

            Assert.IsNotNull(r);
            Assert.AreEqual(0.20m, r.Content.descuento);
            Assert.AreEqual("Descuento por Outlet", r.Content.MotivoDescuento);
            Assert.AreEqual("Outlet", r.Content.OrigenDescuento);
        }

        [TestMethod]
        public async Task GetProducto_DevuelveMotivoYOrigen_YSiNoVeDescuentosNo()
        {
            foreach (string nivel in new[] { null, "SinDescuentos" })
            {
                ProductosController controller = ControllerProductos();
                var claims = new List<Claim> { new Claim(ClaimTypes.Name, "NUEVAVISION\\Vendedor") };
                if (nivel != null)
                {
                    claims.Add(new Claim(PoliticaPreciosOcultos.CLAIM_NIVEL_PRECIOS, nivel));
                }
                controller.RequestContext = new HttpRequestContext { Principal = new ClaimsPrincipal(new ClaimsIdentity(claims, "JWT")) };

                var r = await controller.GetProducto("1", PRODUCTO, "15191", "0", 1) as OkNegotiatedContentResult<ProductoPlantillaDTO>;

                Assert.IsNotNull(r);
                if (nivel == null)
                {
                    Assert.AreEqual(0.20m, r.Content.descuento);
                    Assert.AreEqual("Descuento por Outlet", r.Content.MotivoDescuento);
                    Assert.AreEqual("Outlet", r.Content.OrigenDescuento);
                }
                else
                {
                    Assert.AreEqual(0m, r.Content.descuento);
                    Assert.IsNull(r.Content.MotivoDescuento, "a quien no ve los descuentos no se le dice de dónde salen");
                    Assert.IsNull(r.Content.OrigenDescuento);
                }
            }
        }

        private ProductosController ControllerProductos()
        {
            NVEntities dbControlador = A.Fake<NVEntities>();
            var productos = A.Fake<DbSet<Producto>>(o => o.Implements<IQueryable<Producto>>().Implements<IDbAsyncEnumerable<Producto>>());
            Configurar(productos, new List<Producto> { Cazcarra() }.AsQueryable());
            A.CallTo(() => dbControlador.Productos).Returns(productos);
            Descuentos(FilaOutletCazcarra());
            return new ProductosController(dbControlador, A.Fake<IGestorSincronizacion>())
            {
                CalcularDescuentoProducto = p => GestorPrecios.calcularDescuentoProducto(p, db)
            };
        }

        private static void Configurar<T>(DbSet<T> fakeDbSet, IQueryable<T> data) where T : class
        {
            A.CallTo(() => ((IDbAsyncEnumerable<T>)fakeDbSet).GetAsyncEnumerator()).ReturnsLazily(() => new TestDbAsyncEnumerator<T>(data.GetEnumerator()));
            A.CallTo(() => ((IQueryable<T>)fakeDbSet).Provider).Returns(new TestDbAsyncQueryProvider<T>(data.Provider));
            A.CallTo(() => ((IQueryable<T>)fakeDbSet).Expression).Returns(data.Expression);
            A.CallTo(() => ((IQueryable<T>)fakeDbSet).ElementType).Returns(data.ElementType);
            A.CallTo(() => ((IQueryable<T>)fakeDbSet).GetEnumerator()).ReturnsLazily(() => data.GetEnumerator());
        }
    }
}
