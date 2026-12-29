using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Controllers;
using NestoAPI.Infraestructure.Kits;
using NestoAPI.Models;
using NestoAPI.Models.Ganavisiones;
using NestoAPI.Models.PedidosVenta.ServirJunto;
using NestoAPI.Tests.Helpers;
using System;
using System.Collections.Generic;
using System.Data.Entity;
using System.Data.Entity.Infrastructure;
using System.Linq;
using System.Threading.Tasks;
using System.Web.Http.Results;

namespace NestoAPI.Tests.Controllers
{
    /// <summary>
    /// Tests para GanavisionesController.
    /// Issue #94: Sistema Ganavisiones - Backend
    /// </summary>
    [TestClass]
    public class GanavisionesControllerTests
    {
        private NVEntities db;
        private GanavisionesController controller;
        private IProductoService fakeProductoService;
        private DbSet<Ganavision> fakeGanavisiones;
        private DbSet<Producto> fakeProductos;
        private DbSet<ExtractoProducto> fakeExtractosProducto;
        private DbSet<LinPedidoVta> fakeLinPedidoVtas;

        [TestInitialize]
        public void Setup()
        {
            db = A.Fake<NVEntities>();
            fakeProductoService = A.Fake<IProductoService>();
            fakeGanavisiones = A.Fake<DbSet<Ganavision>>(o => o.Implements<IQueryable<Ganavision>>().Implements<IDbAsyncEnumerable<Ganavision>>());
            fakeProductos = A.Fake<DbSet<Producto>>(o => o.Implements<IQueryable<Producto>>().Implements<IDbAsyncEnumerable<Producto>>());
            fakeExtractosProducto = A.Fake<DbSet<ExtractoProducto>>(o => o.Implements<IQueryable<ExtractoProducto>>().Implements<IDbAsyncEnumerable<ExtractoProducto>>());
            fakeLinPedidoVtas = A.Fake<DbSet<LinPedidoVta>>(o => o.Implements<IQueryable<LinPedidoVta>>().Implements<IDbAsyncEnumerable<LinPedidoVta>>());

            A.CallTo(() => db.Ganavisiones).Returns(fakeGanavisiones);
            A.CallTo(() => db.Productos).Returns(fakeProductos);
            A.CallTo(() => db.ExtractosProducto).Returns(fakeExtractosProducto);
            A.CallTo(() => db.LinPedidoVtas).Returns(fakeLinPedidoVtas);

            // Include() debe devolver el mismo DbSet para que las queries LINQ funcionen
            A.CallTo(() => fakeGanavisiones.Include(A<string>.Ignored)).Returns(fakeGanavisiones);

            // Por defecto, todos los DbSets vacios
            ConfigurarFakeDbSet(fakeGanavisiones, new List<Ganavision>().AsQueryable());
            ConfigurarFakeDbSet(fakeProductos, new List<Producto>().AsQueryable());
            ConfigurarFakeDbSet(fakeExtractosProducto, new List<ExtractoProducto>().AsQueryable());
            ConfigurarFakeDbSet(fakeLinPedidoVtas, new List<LinPedidoVta>().AsQueryable());

            // Por defecto, CalcularStockProducto devuelve stock 0 para cualquier producto/almacen
            A.CallTo(() => fakeProductoService.CalcularStockProducto(A<string>._, A<string>._, A<int?>._))
                .Returns(Task.FromResult(new ProductoDTO.StockProducto()));

            controller = new GanavisionesController(db, fakeProductoService);
        }

        #region GET Tests

        [TestMethod]
        public async Task GetGanavisiones_SinFiltros_RetornaTodos()
        {
            // Arrange
            var ganavisiones = new List<Ganavision>
            {
                new Ganavision { Id = 1, Empresa = "1  ", ProductoId = "PROD1", Ganavisiones = 10, FechaDesde = DateTime.Today },
                new Ganavision { Id = 2, Empresa = "1  ", ProductoId = "PROD2", Ganavisiones = 20, FechaDesde = DateTime.Today }
            }.AsQueryable();
            ConfigurarFakeDbSet(fakeGanavisiones, ganavisiones);

            // Act
            var resultado = await controller.GetGanavisiones("1");

            // Assert
            Assert.IsInstanceOfType(resultado, typeof(OkNegotiatedContentResult<List<GanavisionDTO>>));
            var okResult = (OkNegotiatedContentResult<List<GanavisionDTO>>)resultado;
            Assert.AreEqual(2, okResult.Content.Count);
        }

        [TestMethod]
        public async Task GetGanavisiones_PorProducto_RetornaSoloEseProducto()
        {
            // Arrange
            var ganavisiones = new List<Ganavision>
            {
                new Ganavision { Id = 1, Empresa = "1  ", ProductoId = "PROD1", Ganavisiones = 10, FechaDesde = DateTime.Today },
                new Ganavision { Id = 2, Empresa = "1  ", ProductoId = "PROD2", Ganavisiones = 20, FechaDesde = DateTime.Today }
            }.AsQueryable();
            ConfigurarFakeDbSet(fakeGanavisiones, ganavisiones);

            // Act
            var resultado = await controller.GetGanavisiones("1", "PROD1");

            // Assert
            Assert.IsInstanceOfType(resultado, typeof(OkNegotiatedContentResult<List<GanavisionDTO>>));
            var okResult = (OkNegotiatedContentResult<List<GanavisionDTO>>)resultado;
            Assert.AreEqual(1, okResult.Content.Count);
            Assert.AreEqual("PROD1", okResult.Content[0].ProductoId.Trim());
        }

        [TestMethod]
        public async Task GetGanavisiones_SoloActivos_FiltraPorFechas()
        {
            // Arrange: Un registro activo y uno expirado
            var ganavisiones = new List<Ganavision>
            {
                new Ganavision { Id = 1, Empresa = "1  ", ProductoId = "PROD1", Ganavisiones = 10, FechaDesde = DateTime.Today.AddDays(-10), FechaHasta = null },
                new Ganavision { Id = 2, Empresa = "1  ", ProductoId = "PROD2", Ganavisiones = 20, FechaDesde = DateTime.Today.AddDays(-10), FechaHasta = DateTime.Today.AddDays(-1) }
            }.AsQueryable();
            ConfigurarFakeDbSet(fakeGanavisiones, ganavisiones);

            // Act
            var resultado = await controller.GetGanavisiones("1", soloActivos: true);

            // Assert
            Assert.IsInstanceOfType(resultado, typeof(OkNegotiatedContentResult<List<GanavisionDTO>>));
            var okResult = (OkNegotiatedContentResult<List<GanavisionDTO>>)resultado;
            Assert.AreEqual(1, okResult.Content.Count);
            Assert.AreEqual("PROD1", okResult.Content[0].ProductoId.Trim());
        }

        [TestMethod]
        public async Task GetGanavision_PorId_RetornaElRegistro()
        {
            // Arrange
            var ganavision = new Ganavision
            {
                Id = 1,
                Empresa = "1  ",
                ProductoId = "PROD1",
                Ganavisiones = 10,
                FechaDesde = DateTime.Today,
                Usuario = "TEST"
            };
            A.CallTo(() => db.Ganavisiones.FindAsync(1)).Returns(Task.FromResult(ganavision));

            // Act
            var resultado = await controller.GetGanavision(1);

            // Assert
            Assert.IsInstanceOfType(resultado, typeof(OkNegotiatedContentResult<GanavisionDTO>));
            var okResult = (OkNegotiatedContentResult<GanavisionDTO>)resultado;
            Assert.AreEqual(1, okResult.Content.Id);
            Assert.AreEqual(10, okResult.Content.Ganavisiones);
        }

        [TestMethod]
        public async Task GetGanavision_IdInexistente_RetornaNotFound()
        {
            // Arrange
            A.CallTo(() => db.Ganavisiones.FindAsync(999)).Returns(Task.FromResult<Ganavision>(null));

            // Act
            var resultado = await controller.GetGanavision(999);

            // Assert
            Assert.IsInstanceOfType(resultado, typeof(NotFoundResult));
        }

        #endregion

        #region POST Tests

        [TestMethod]
        public async Task PostGanavision_ConGanavisionesEspecificado_UsaValorEspecificado()
        {
            // Arrange
            var dto = new GanavisionCreateDTO
            {
                Empresa = "1",
                ProductoId = "PROD1",
                Ganavisiones = 15,
                FechaDesde = DateTime.Today
            };

            var producto = new Producto
            {
                Empresa = "1  ",
                Número = "PROD1",
                Nombre = "Producto Test",
                PVP = 12.50m
            };
            var productos = new List<Producto> { producto }.AsQueryable();
            ConfigurarFakeDbSet(fakeProductos, productos);

            Ganavision ganavisionCreado = null;
            A.CallTo(() => fakeGanavisiones.Add(A<Ganavision>._))
                .Invokes((Ganavision g) => ganavisionCreado = g)
                .Returns(new Ganavision { Id = 1 });
            A.CallTo(() => db.SaveChangesAsync()).Returns(Task.FromResult(1));

            // Act
            var resultado = await controller.PostGanavision(dto, "usuario_test");

            // Assert
            Assert.IsNotNull(ganavisionCreado);
            Assert.AreEqual(15, ganavisionCreado.Ganavisiones);
        }

        [TestMethod]
        public async Task PostGanavision_SinGanavisiones_CalculaPorDefectoPrecioAlAlza()
        {
            // Arrange: Producto con precio 12.30 => Ganavisiones = Ceiling(12.30) = 13
            var dto = new GanavisionCreateDTO
            {
                Empresa = "1",
                ProductoId = "PROD1",
                Ganavisiones = null, // No especificado
                FechaDesde = DateTime.Today
            };

            var producto = new Producto
            {
                Empresa = "1  ",
                Número = "PROD1",
                Nombre = "Producto Test",
                PVP = 12.30m
            };
            var productos = new List<Producto> { producto }.AsQueryable();
            ConfigurarFakeDbSet(fakeProductos, productos);

            Ganavision ganavisionCreado = null;
            A.CallTo(() => fakeGanavisiones.Add(A<Ganavision>._))
                .Invokes((Ganavision g) => ganavisionCreado = g)
                .Returns(new Ganavision { Id = 1 });
            A.CallTo(() => db.SaveChangesAsync()).Returns(Task.FromResult(1));

            // Act
            var resultado = await controller.PostGanavision(dto, "usuario_test");

            // Assert
            Assert.IsNotNull(ganavisionCreado);
            Assert.AreEqual(13, ganavisionCreado.Ganavisiones); // Ceiling(12.30) = 13
        }

        [TestMethod]
        public async Task PostGanavision_PrecioExacto_GanavisionesIgualAlPrecio()
        {
            // Arrange: Producto con precio exacto 15.00 => Ganavisiones = 15
            var dto = new GanavisionCreateDTO
            {
                Empresa = "1",
                ProductoId = "PROD1",
                Ganavisiones = null,
                FechaDesde = DateTime.Today
            };

            var producto = new Producto
            {
                Empresa = "1  ",
                Número = "PROD1",
                Nombre = "Producto Test",
                PVP = 15.00m
            };
            var productos = new List<Producto> { producto }.AsQueryable();
            ConfigurarFakeDbSet(fakeProductos, productos);

            Ganavision ganavisionCreado = null;
            A.CallTo(() => fakeGanavisiones.Add(A<Ganavision>._))
                .Invokes((Ganavision g) => ganavisionCreado = g)
                .Returns(new Ganavision { Id = 1 });
            A.CallTo(() => db.SaveChangesAsync()).Returns(Task.FromResult(1));

            // Act
            var resultado = await controller.PostGanavision(dto, "usuario_test");

            // Assert
            Assert.IsNotNull(ganavisionCreado);
            Assert.AreEqual(15, ganavisionCreado.Ganavisiones);
        }

        [TestMethod]
        public async Task PostGanavision_ProductoNoExiste_RetornaBadRequest()
        {
            // Arrange
            var dto = new GanavisionCreateDTO
            {
                Empresa = "1",
                ProductoId = "PROD_INEXISTENTE",
                Ganavisiones = 10,
                FechaDesde = DateTime.Today
            };

            var productos = new List<Producto>().AsQueryable();
            ConfigurarFakeDbSet(fakeProductos, productos);

            // Act
            var resultado = await controller.PostGanavision(dto, "usuario_test");

            // Assert
            Assert.IsInstanceOfType(resultado, typeof(BadRequestErrorMessageResult));
        }

        [TestMethod]
        public async Task PostGanavision_ProductoYaExiste_RetornaBadRequest()
        {
            // Arrange
            var dto = new GanavisionCreateDTO
            {
                Empresa = "1",
                ProductoId = "PROD1",
                Ganavisiones = 10,
                FechaDesde = DateTime.Today
            };

            var producto = new Producto
            {
                Empresa = "1  ",
                Número = "PROD1",
                Nombre = "Producto Test",
                PVP = 10m
            };
            var productos = new List<Producto> { producto }.AsQueryable();
            ConfigurarFakeDbSet(fakeProductos, productos);

            // Ya existe un Ganavision para este producto
            var ganavisionesExistentes = new List<Ganavision>
            {
                new Ganavision { Id = 1, Empresa = "1  ", ProductoId = "PROD1", Ganavisiones = 5, FechaDesde = DateTime.Today }
            }.AsQueryable();
            ConfigurarFakeDbSet(fakeGanavisiones, ganavisionesExistentes);

            // Act
            var resultado = await controller.PostGanavision(dto, "usuario_test");

            // Assert
            Assert.IsInstanceOfType(resultado, typeof(BadRequestErrorMessageResult));
            var badRequest = (BadRequestErrorMessageResult)resultado;
            Assert.IsTrue(badRequest.Message.Contains("Ya existe"));
        }

        [TestMethod]
        public async Task PostGanavision_RegistraUsuarioYFechas()
        {
            // Arrange
            var dto = new GanavisionCreateDTO
            {
                Empresa = "1",
                ProductoId = "PROD1",
                Ganavisiones = 10,
                FechaDesde = DateTime.Today
            };

            var producto = new Producto
            {
                Empresa = "1  ",
                Número = "PROD1",
                Nombre = "Producto Test",
                PVP = 10m
            };
            var productos = new List<Producto> { producto }.AsQueryable();
            ConfigurarFakeDbSet(fakeProductos, productos);

            Ganavision ganavisionCreado = null;
            A.CallTo(() => fakeGanavisiones.Add(A<Ganavision>._))
                .Invokes((Ganavision g) => ganavisionCreado = g)
                .Returns(new Ganavision { Id = 1 });
            A.CallTo(() => db.SaveChangesAsync()).Returns(Task.FromResult(1));

            // Act
            var resultado = await controller.PostGanavision(dto, "carlos");

            // Assert
            Assert.AreEqual("carlos", ganavisionCreado.Usuario);
            Assert.IsTrue((DateTime.Now - ganavisionCreado.FechaCreacion).TotalSeconds < 5);
            Assert.IsTrue((DateTime.Now - ganavisionCreado.FechaModificacion).TotalSeconds < 5);
        }

        #endregion

        #region PUT Tests

        [TestMethod]
        public async Task PutGanavision_ActualizaCorrectamente()
        {
            // Arrange
            var ganavisionExistente = new Ganavision
            {
                Id = 1,
                Empresa = "1  ",
                ProductoId = "PROD1",
                Ganavisiones = 10,
                FechaDesde = DateTime.Today.AddDays(-10),
                FechaCreacion = DateTime.Today.AddDays(-10),
                FechaModificacion = DateTime.Today.AddDays(-10),
                Usuario = "original"
            };
            A.CallTo(() => db.Ganavisiones.FindAsync(1)).Returns(Task.FromResult(ganavisionExistente));
            A.CallTo(() => db.SaveChangesAsync()).Returns(Task.FromResult(1));

            var dto = new GanavisionCreateDTO
            {
                Empresa = "1",
                ProductoId = "PROD1",
                Ganavisiones = 20,
                FechaDesde = DateTime.Today,
                FechaHasta = DateTime.Today.AddMonths(6)
            };

            // Act
            var resultado = await controller.PutGanavision(1, dto, "usuario_modificador");

            // Assert
            Assert.IsInstanceOfType(resultado, typeof(OkNegotiatedContentResult<GanavisionDTO>));
            Assert.AreEqual(20, ganavisionExistente.Ganavisiones);
            Assert.AreEqual("usuario_modificador", ganavisionExistente.Usuario);
        }

        [TestMethod]
        public async Task PutGanavision_IdInexistente_RetornaNotFound()
        {
            // Arrange
            A.CallTo(() => db.Ganavisiones.FindAsync(999)).Returns(Task.FromResult<Ganavision>(null));

            var dto = new GanavisionCreateDTO
            {
                Empresa = "1",
                ProductoId = "PROD1",
                Ganavisiones = 20,
                FechaDesde = DateTime.Today
            };

            // Act
            var resultado = await controller.PutGanavision(999, dto, "usuario");

            // Assert
            Assert.IsInstanceOfType(resultado, typeof(NotFoundResult));
        }

        #endregion

        #region DELETE Tests

        [TestMethod]
        public async Task DeleteGanavision_EliminaCorrectamente()
        {
            // Arrange
            var ganavision = new Ganavision
            {
                Id = 1,
                Empresa = "1  ",
                ProductoId = "PROD1",
                Ganavisiones = 10,
                FechaDesde = DateTime.Today
            };
            A.CallTo(() => db.Ganavisiones.FindAsync(1)).Returns(Task.FromResult(ganavision));
            A.CallTo(() => db.SaveChangesAsync()).Returns(Task.FromResult(1));

            // Act
            var resultado = await controller.DeleteGanavision(1);

            // Assert
            Assert.IsInstanceOfType(resultado, typeof(OkNegotiatedContentResult<GanavisionDTO>));
            A.CallTo(() => fakeGanavisiones.Remove(ganavision)).MustHaveHappened();
        }

        [TestMethod]
        public async Task DeleteGanavision_IdInexistente_RetornaNotFound()
        {
            // Arrange
            A.CallTo(() => db.Ganavisiones.FindAsync(999)).Returns(Task.FromResult<Ganavision>(null));

            // Act
            var resultado = await controller.DeleteGanavision(999);

            // Assert
            Assert.IsInstanceOfType(resultado, typeof(NotFoundResult));
        }

        #endregion

        #region Obtener Ganavisiones Activos por Producto Tests

        [TestMethod]
        public async Task GetGanavisionesActivoProducto_ProductoConGanavisionActivo_RetornaValor()
        {
            // Arrange
            var ganavisiones = new List<Ganavision>
            {
                new Ganavision
                {
                    Id = 1,
                    Empresa = "1  ",
                    ProductoId = "PROD1",
                    Ganavisiones = 15,
                    FechaDesde = DateTime.Today.AddDays(-5),
                    FechaHasta = null
                }
            }.AsQueryable();
            ConfigurarFakeDbSet(fakeGanavisiones, ganavisiones);

            // Act
            var resultado = await controller.GetGanavisionesActivoProducto("1", "PROD1");

            // Assert
            Assert.IsInstanceOfType(resultado, typeof(OkNegotiatedContentResult<int?>));
            var okResult = (OkNegotiatedContentResult<int?>)resultado;
            Assert.AreEqual(15, okResult.Content);
        }

        [TestMethod]
        public async Task GetGanavisionesActivoProducto_ProductoSinGanavision_RetornaNull()
        {
            // Arrange
            var ganavisiones = new List<Ganavision>().AsQueryable();
            ConfigurarFakeDbSet(fakeGanavisiones, ganavisiones);

            // Act
            var resultado = await controller.GetGanavisionesActivoProducto("1", "PROD_SIN");

            // Assert
            Assert.IsInstanceOfType(resultado, typeof(OkNegotiatedContentResult<int?>));
            var okResult = (OkNegotiatedContentResult<int?>)resultado;
            Assert.IsNull(okResult.Content);
        }

        [TestMethod]
        public async Task GetGanavisionesActivoProducto_GanavisionExpirado_RetornaNull()
        {
            // Arrange: Ganavision con FechaHasta en el pasado
            var ganavisiones = new List<Ganavision>
            {
                new Ganavision
                {
                    Id = 1,
                    Empresa = "1  ",
                    ProductoId = "PROD1",
                    Ganavisiones = 15,
                    FechaDesde = DateTime.Today.AddDays(-30),
                    FechaHasta = DateTime.Today.AddDays(-1) // Expirado ayer
                }
            }.AsQueryable();
            ConfigurarFakeDbSet(fakeGanavisiones, ganavisiones);

            // Act
            var resultado = await controller.GetGanavisionesActivoProducto("1", "PROD1");

            // Assert
            Assert.IsInstanceOfType(resultado, typeof(OkNegotiatedContentResult<int?>));
            var okResult = (OkNegotiatedContentResult<int?>)resultado;
            Assert.IsNull(okResult.Content);
        }

        [TestMethod]
        public async Task GetGanavisionesActivoProducto_GanavisionFuturo_RetornaNull()
        {
            // Arrange: Ganavision con FechaDesde en el futuro
            var ganavisiones = new List<Ganavision>
            {
                new Ganavision
                {
                    Id = 1,
                    Empresa = "1  ",
                    ProductoId = "PROD1",
                    Ganavisiones = 15,
                    FechaDesde = DateTime.Today.AddDays(1), // Empieza manana
                    FechaHasta = null
                }
            }.AsQueryable();
            ConfigurarFakeDbSet(fakeGanavisiones, ganavisiones);

            // Act
            var resultado = await controller.GetGanavisionesActivoProducto("1", "PROD1");

            // Assert
            Assert.IsInstanceOfType(resultado, typeof(OkNegotiatedContentResult<int?>));
            var okResult = (OkNegotiatedContentResult<int?>)resultado;
            Assert.IsNull(okResult.Content);
        }

        #endregion

        #region GetProductosBonificablesIds Tests

        [TestMethod]
        public async Task GetProductosBonificablesIds_RetornaSoloProductosActivos()
        {
            // Arrange: Un producto activo, uno expirado, uno futuro
            var ganavisiones = new List<Ganavision>
            {
                new Ganavision
                {
                    Id = 1,
                    Empresa = "1  ",
                    ProductoId = "PROD_ACTIVO",
                    Ganavisiones = 5,
                    FechaDesde = DateTime.Today.AddDays(-5),
                    FechaHasta = null
                },
                new Ganavision
                {
                    Id = 2,
                    Empresa = "1  ",
                    ProductoId = "PROD_EXPIRADO",
                    Ganavisiones = 5,
                    FechaDesde = DateTime.Today.AddDays(-30),
                    FechaHasta = DateTime.Today.AddDays(-1)
                },
                new Ganavision
                {
                    Id = 3,
                    Empresa = "1  ",
                    ProductoId = "PROD_FUTURO",
                    Ganavisiones = 5,
                    FechaDesde = DateTime.Today.AddDays(1),
                    FechaHasta = null
                }
            }.AsQueryable();
            ConfigurarFakeDbSet(fakeGanavisiones, ganavisiones);

            // Act
            var resultado = await controller.GetProductosBonificablesIds("1");

            // Assert
            Assert.IsInstanceOfType(resultado, typeof(OkNegotiatedContentResult<List<string>>));
            var okResult = (OkNegotiatedContentResult<List<string>>)resultado;
            Assert.AreEqual(1, okResult.Content.Count);
            Assert.AreEqual("PROD_ACTIVO", okResult.Content[0]);
        }

        [TestMethod]
        public async Task GetProductosBonificablesIds_SinProductos_RetornaListaVacia()
        {
            // Arrange
            var ganavisiones = new List<Ganavision>().AsQueryable();
            ConfigurarFakeDbSet(fakeGanavisiones, ganavisiones);

            // Act
            var resultado = await controller.GetProductosBonificablesIds("1");

            // Assert
            Assert.IsInstanceOfType(resultado, typeof(OkNegotiatedContentResult<List<string>>));
            var okResult = (OkNegotiatedContentResult<List<string>>)resultado;
            Assert.AreEqual(0, okResult.Content.Count);
        }

        [TestMethod]
        public async Task GetProductosBonificablesIds_ProductosDuplicados_RetornaDistinct()
        {
            // Arrange: Mismo producto con dos registros (uno expirado y uno activo)
            var ganavisiones = new List<Ganavision>
            {
                new Ganavision
                {
                    Id = 1,
                    Empresa = "1  ",
                    ProductoId = "PROD1",
                    Ganavisiones = 5,
                    FechaDesde = DateTime.Today.AddDays(-30),
                    FechaHasta = DateTime.Today.AddDays(-1) // Expirado
                },
                new Ganavision
                {
                    Id = 2,
                    Empresa = "1  ",
                    ProductoId = "PROD1",
                    Ganavisiones = 10,
                    FechaDesde = DateTime.Today.AddDays(-5),
                    FechaHasta = null // Activo
                }
            }.AsQueryable();
            ConfigurarFakeDbSet(fakeGanavisiones, ganavisiones);

            // Act
            var resultado = await controller.GetProductosBonificablesIds("1");

            // Assert: Solo debe aparecer una vez
            Assert.IsInstanceOfType(resultado, typeof(OkNegotiatedContentResult<List<string>>));
            var okResult = (OkNegotiatedContentResult<List<string>>)resultado;
            Assert.AreEqual(1, okResult.Content.Count);
            Assert.AreEqual("PROD1", okResult.Content[0]);
        }

        #endregion

        #region GetProductosBonificables Tests

        [TestMethod]
        public async Task GetProductosBonificables_BaseImponible100_Retorna10GanavisionesDisponibles()
        {
            // Arrange: 100 EUR / 10 = 10 Ganavisiones disponibles
            var ganavisiones = new List<Ganavision>
            {
                new Ganavision
                {
                    Id = 1,
                    Empresa = "1  ",
                    ProductoId = "PROD1",
                    Ganavisiones = 5, // Menor que 10, se puede bonificar
                    FechaDesde = DateTime.Today.AddDays(-5),
                    FechaHasta = null,
                    Producto = new Producto { Número = "PROD1", Nombre = "Producto Barato", PVP = 5m }
                },
                new Ganavision
                {
                    Id = 2,
                    Empresa = "1  ",
                    ProductoId = "PROD2",
                    Ganavisiones = 15, // Mayor que 10, NO se puede bonificar
                    FechaDesde = DateTime.Today.AddDays(-5),
                    FechaHasta = null,
                    Producto = new Producto { Número = "PROD2", Nombre = "Producto Caro", PVP = 15m }
                }
            }.AsQueryable();
            ConfigurarFakeDbSet(fakeGanavisiones, ganavisiones);
            MockStock("PROD1", "ALG", 10);

            // Act
            var resultado = await controller.GetProductosBonificables("1", 100m);

            // Assert
            Assert.IsInstanceOfType(resultado, typeof(OkNegotiatedContentResult<ProductosBonificablesResponse>));
            var okResult = (OkNegotiatedContentResult<ProductosBonificablesResponse>)resultado;
            Assert.AreEqual(10, okResult.Content.GanavisionesDisponibles);
            Assert.AreEqual(1, okResult.Content.Productos.Count);
            Assert.AreEqual("PROD1", okResult.Content.Productos[0].ProductoId.Trim());
        }

        [TestMethod]
        public async Task GetProductosBonificables_RellenaLaUrlDeLaFoto()
        {
            // Regresión TiendasNuevaVision: los regalos salían sin foto en el carrito de la
            // tienda porque este endpoint no mandaba UrlFoto.
            var ganavisiones = new List<Ganavision>
            {
                new Ganavision
                {
                    Id = 1,
                    Empresa = "1  ",
                    ProductoId = "PROD1",
                    Ganavisiones = 5,
                    FechaDesde = DateTime.Today.AddDays(-5),
                    FechaHasta = null,
                    Producto = new Producto { Número = "PROD1", Nombre = "Producto Barato", PVP = 5m }
                }
            }.AsQueryable();
            ConfigurarFakeDbSet(fakeGanavisiones, ganavisiones);
            MockStock("PROD1", "ALG", 10);
            A.CallTo(() => fakeProductoService.ObtenerRutaImagen("PROD1"))
                .Returns(Task.FromResult("https://tienda.example/foto.jpg"));

            // Act
            var resultado = await controller.GetProductosBonificables("1", 100m);

            // Assert
            var okResult = (OkNegotiatedContentResult<ProductosBonificablesResponse>)resultado;
            Assert.AreEqual(1, okResult.Content.Productos.Count);
            Assert.AreEqual("https://tienda.example/foto.jpg", okResult.Content.Productos[0].UrlFoto);
        }

        [TestMethod]
        public async Task GetProductosBonificables_IncluirBloqueadosTrue_DevuelveBloqueadosConImporteParaDesbloquear()
        {
            // Nesto#370: base 100 -> 10 Ganavisiones. PROD1 (5) canjeable; PROD2 (15) bloqueado.
            var ganavisiones = new List<Ganavision>
            {
                new Ganavision
                {
                    Id = 1, Empresa = "1  ", ProductoId = "PROD1", Ganavisiones = 5,
                    FechaDesde = DateTime.Today.AddDays(-5), FechaHasta = null,
                    Producto = new Producto { Número = "PROD1", Nombre = "Producto Barato", PVP = 5m }
                },
                new Ganavision
                {
                    Id = 2, Empresa = "1  ", ProductoId = "PROD2", Ganavisiones = 15,
                    FechaDesde = DateTime.Today.AddDays(-5), FechaHasta = null,
                    Producto = new Producto { Número = "PROD2", Nombre = "Producto Caro", PVP = 15m }
                }
            }.AsQueryable();
            ConfigurarFakeDbSet(fakeGanavisiones, ganavisiones);
            MockStock("PROD1", "ALG", 10);
            MockStock("PROD2", "ALG", 10);

            var resultado = await controller.GetProductosBonificables("1", 100m, incluirBloqueados: true);

            var okResult = (OkNegotiatedContentResult<ProductosBonificablesResponse>)resultado;
            Assert.AreEqual(2, okResult.Content.Productos.Count);
            // Seleccionable primero, bloqueado al final.
            var prod1 = okResult.Content.Productos[0];
            var prod2 = okResult.Content.Productos[1];
            Assert.AreEqual("PROD1", prod1.ProductoId.Trim());
            Assert.IsFalse(prod1.Bloqueado);
            Assert.AreEqual(0m, prod1.ImporteParaDesbloquear);
            Assert.AreEqual("PROD2", prod2.ProductoId.Trim());
            Assert.IsTrue(prod2.Bloqueado);
            // 15 Ganavisiones = 150 EUR necesarios; base 100 -> faltan 50.
            Assert.AreEqual(50m, prod2.ImporteParaDesbloquear);
        }

        [TestMethod]
        public async Task GetProductosBonificables_IncluirBloqueados_BloqueadoSinStock_NoSeMuestra()
        {
            // Nesto#370: no tiene sentido ofrecer un bloqueado que, aunque se desbloquee, no se podria
            // dar por falta de stock. El filtro de stock se aplica tambien a los bloqueados.
            // PROD_OK seleccionable con stock (sale); PROD_BLOQ bloqueado y SIN stock (NO sale).
            var ganavisiones = new List<Ganavision>
            {
                new Ganavision
                {
                    Id = 1, Empresa = "1  ", ProductoId = "PROD_OK", Ganavisiones = 5,
                    FechaDesde = DateTime.Today.AddDays(-5), FechaHasta = null,
                    Producto = new Producto { Número = "PROD_OK", Nombre = "Disponible", PVP = 5m }
                },
                new Ganavision
                {
                    Id = 2, Empresa = "1  ", ProductoId = "PROD_BLOQ", Ganavisiones = 15,
                    FechaDesde = DateTime.Today.AddDays(-5), FechaHasta = null,
                    Producto = new Producto { Número = "PROD_BLOQ", Nombre = "Bloqueado sin stock", PVP = 15m }
                }
            }.AsQueryable();
            ConfigurarFakeDbSet(fakeGanavisiones, ganavisiones);
            MockStock("PROD_OK", "ALG", 10);
            // PROD_BLOQ no tiene stock (no se llama a MockStock -> 0 por defecto).

            var resultado = await controller.GetProductosBonificables("1", 100m, incluirBloqueados: true);

            var okResult = (OkNegotiatedContentResult<ProductosBonificablesResponse>)resultado;
            Assert.AreEqual(1, okResult.Content.Productos.Count);
            Assert.AreEqual("PROD_OK", okResult.Content.Productos[0].ProductoId.Trim());
        }

        [TestMethod]
        public async Task GetProductosBonificables_IncluirBloqueadosFalse_NoDevuelveBloqueados()
        {
            // Por defecto (retrocompat) los bloqueados no se devuelven.
            var ganavisiones = new List<Ganavision>
            {
                new Ganavision
                {
                    Id = 2, Empresa = "1  ", ProductoId = "PROD2", Ganavisiones = 15,
                    FechaDesde = DateTime.Today.AddDays(-5), FechaHasta = null,
                    Producto = new Producto { Número = "PROD2", Nombre = "Producto Caro", PVP = 15m }
                }
            }.AsQueryable();
            ConfigurarFakeDbSet(fakeGanavisiones, ganavisiones);
            MockStock("PROD2", "ALG", 10);

            var resultado = await controller.GetProductosBonificables("1", 100m);

            var okResult = (OkNegotiatedContentResult<ProductosBonificablesResponse>)resultado;
            Assert.AreEqual(0, okResult.Content.Productos.Count);
        }

        [TestMethod]
        public async Task GetProductosBonificables_IncluirBloqueados_BloqueadoPorImporteMinimoPedido()
        {
            // Tiene puntos de sobra (5 <= 10) pero el ImporteMinimoPedido (200) no se alcanza con base 100.
            var ganavisiones = new List<Ganavision>
            {
                new Ganavision
                {
                    Id = 1, Empresa = "1  ", ProductoId = "PROD1", Ganavisiones = 5,
                    ImporteMinimoPedido = 200m,
                    FechaDesde = DateTime.Today.AddDays(-5), FechaHasta = null,
                    Producto = new Producto { Número = "PROD1", Nombre = "Producto Barato", PVP = 5m }
                }
            }.AsQueryable();
            ConfigurarFakeDbSet(fakeGanavisiones, ganavisiones);
            MockStock("PROD1", "ALG", 10);

            var resultado = await controller.GetProductosBonificables("1", 100m, incluirBloqueados: true);

            var okResult = (OkNegotiatedContentResult<ProductosBonificablesResponse>)resultado;
            Assert.AreEqual(1, okResult.Content.Productos.Count);
            var prod1 = okResult.Content.Productos[0];
            Assert.IsTrue(prod1.Bloqueado);
            // Necesita 200 EUR (ImporteMinimoPedido) y la base es 100 -> faltan 100.
            Assert.AreEqual(100m, prod1.ImporteParaDesbloquear);
        }

        [TestMethod]
        public async Task GetProductosBonificables_BaseImponible0_RetornaListaVacia()
        {
            // Arrange: 0 EUR = 0 Ganavisiones disponibles
            var ganavisiones = new List<Ganavision>
            {
                new Ganavision
                {
                    Id = 1,
                    Empresa = "1  ",
                    ProductoId = "PROD1",
                    Ganavisiones = 5,
                    FechaDesde = DateTime.Today.AddDays(-5),
                    FechaHasta = null,
                    Producto = new Producto { Número = "PROD1", Nombre = "Producto Test", PVP = 5m }
                }
            }.AsQueryable();
            ConfigurarFakeDbSet(fakeGanavisiones, ganavisiones);

            // Act
            var resultado = await controller.GetProductosBonificables("1", 0m);

            // Assert
            Assert.IsInstanceOfType(resultado, typeof(OkNegotiatedContentResult<ProductosBonificablesResponse>));
            var okResult = (OkNegotiatedContentResult<ProductosBonificablesResponse>)resultado;
            Assert.AreEqual(0, okResult.Content.Productos.Count);
            Assert.AreEqual(0, okResult.Content.GanavisionesDisponibles);
        }

        [TestMethod]
        public async Task GetProductosBonificables_BaseImponibleNegativa_RetornaBadRequest()
        {
            // Act
            var resultado = await controller.GetProductosBonificables("1", -50m);

            // Assert
            Assert.IsInstanceOfType(resultado, typeof(BadRequestErrorMessageResult));
        }

        [TestMethod]
        public async Task GetProductosBonificables_TruncaGanavisiones_NoRedondea()
        {
            // Arrange: 19.99 EUR / 10 = 1.999 truncado a 1 Ganavision disponible
            var ganavisiones = new List<Ganavision>
            {
                new Ganavision
                {
                    Id = 1,
                    Empresa = "1  ",
                    ProductoId = "PROD1",
                    Ganavisiones = 1, // Igual a 1, se puede bonificar
                    FechaDesde = DateTime.Today.AddDays(-5),
                    FechaHasta = null,
                    Producto = new Producto { Número = "PROD1", Nombre = "Producto 1", PVP = 1m }
                },
                new Ganavision
                {
                    Id = 2,
                    Empresa = "1  ",
                    ProductoId = "PROD2",
                    Ganavisiones = 2, // Mayor que 1, NO se puede bonificar
                    FechaDesde = DateTime.Today.AddDays(-5),
                    FechaHasta = null,
                    Producto = new Producto { Número = "PROD2", Nombre = "Producto 2", PVP = 2m }
                }
            }.AsQueryable();
            ConfigurarFakeDbSet(fakeGanavisiones, ganavisiones);
            MockStock("PROD1", "ALG", 10);

            // Act
            var resultado = await controller.GetProductosBonificables("1", 19.99m);

            // Assert
            Assert.IsInstanceOfType(resultado, typeof(OkNegotiatedContentResult<ProductosBonificablesResponse>));
            var okResult = (OkNegotiatedContentResult<ProductosBonificablesResponse>)resultado;
            Assert.AreEqual(1, okResult.Content.GanavisionesDisponibles, "19.99/10=1.999 debe truncarse a 1");
            Assert.AreEqual(1, okResult.Content.Productos.Count, "Solo PROD1 con 1 Ganavision debe estar disponible");
        }

        [TestMethod]
        public async Task GetProductosBonificables_FiltraPorFechasActivas()
        {
            // Arrange: Solo devuelve productos con Ganavisiones activos
            var ganavisiones = new List<Ganavision>
            {
                new Ganavision
                {
                    Id = 1,
                    Empresa = "1  ",
                    ProductoId = "PROD_ACTIVO",
                    Ganavisiones = 5,
                    FechaDesde = DateTime.Today.AddDays(-5),
                    FechaHasta = null, // Sin fecha fin, activo
                    Producto = new Producto { Número = "PROD_ACTIVO", Nombre = "Activo", PVP = 5m }
                },
                new Ganavision
                {
                    Id = 2,
                    Empresa = "1  ",
                    ProductoId = "PROD_EXPIRADO",
                    Ganavisiones = 5,
                    FechaDesde = DateTime.Today.AddDays(-30),
                    FechaHasta = DateTime.Today.AddDays(-1), // Expirado ayer
                    Producto = new Producto { Número = "PROD_EXPIRADO", Nombre = "Expirado", PVP = 5m }
                },
                new Ganavision
                {
                    Id = 3,
                    Empresa = "1  ",
                    ProductoId = "PROD_FUTURO",
                    Ganavisiones = 5,
                    FechaDesde = DateTime.Today.AddDays(1), // Empieza manana
                    FechaHasta = null,
                    Producto = new Producto { Número = "PROD_FUTURO", Nombre = "Futuro", PVP = 5m }
                }
            }.AsQueryable();
            ConfigurarFakeDbSet(fakeGanavisiones, ganavisiones);
            MockStock("PROD_ACTIVO", "ALG", 10);

            // Act
            var resultado = await controller.GetProductosBonificables("1", 100m);

            // Assert
            Assert.IsInstanceOfType(resultado, typeof(OkNegotiatedContentResult<ProductosBonificablesResponse>));
            var okResult = (OkNegotiatedContentResult<ProductosBonificablesResponse>)resultado;
            Assert.AreEqual(1, okResult.Content.Productos.Count, "Solo PROD_ACTIVO debe estar disponible");
            Assert.AreEqual("PROD_ACTIVO", okResult.Content.Productos[0].ProductoId.Trim());
        }

        [TestMethod]
        public async Task GetProductosBonificables_OrdenadoPorGanavisionesAscendente()
        {
            // Arrange: Varios productos, deben venir ordenados por Ganavisiones
            var ganavisiones = new List<Ganavision>
            {
                new Ganavision
                {
                    Id = 1,
                    Empresa = "1  ",
                    ProductoId = "PROD_CARO",
                    Ganavisiones = 8,
                    FechaDesde = DateTime.Today.AddDays(-5),
                    FechaHasta = null,
                    Producto = new Producto { Número = "PROD_CARO", Nombre = "Caro", PVP = 8m }
                },
                new Ganavision
                {
                    Id = 2,
                    Empresa = "1  ",
                    ProductoId = "PROD_BARATO",
                    Ganavisiones = 3,
                    FechaDesde = DateTime.Today.AddDays(-5),
                    FechaHasta = null,
                    Producto = new Producto { Número = "PROD_BARATO", Nombre = "Barato", PVP = 3m }
                },
                new Ganavision
                {
                    Id = 3,
                    Empresa = "1  ",
                    ProductoId = "PROD_MEDIO",
                    Ganavisiones = 5,
                    FechaDesde = DateTime.Today.AddDays(-5),
                    FechaHasta = null,
                    Producto = new Producto { Número = "PROD_MEDIO", Nombre = "Medio", PVP = 5m }
                }
            }.AsQueryable();
            ConfigurarFakeDbSet(fakeGanavisiones, ganavisiones);
            MockStock("PROD_CARO", "ALG", 10);
            MockStock("PROD_BARATO", "ALG", 10);
            MockStock("PROD_MEDIO", "ALG", 10);

            // Act
            var resultado = await controller.GetProductosBonificables("1", 100m);

            // Assert
            Assert.IsInstanceOfType(resultado, typeof(OkNegotiatedContentResult<ProductosBonificablesResponse>));
            var okResult = (OkNegotiatedContentResult<ProductosBonificablesResponse>)resultado;
            Assert.AreEqual(3, okResult.Content.Productos.Count);
            Assert.AreEqual(3, okResult.Content.Productos[0].Ganavisiones, "Primero el mas barato");
            Assert.AreEqual(5, okResult.Content.Productos[1].Ganavisiones, "Segundo el medio");
            Assert.AreEqual(8, okResult.Content.Productos[2].Ganavisiones, "Tercero el mas caro");
        }

        [TestMethod]
        public async Task GetProductosBonificables_ServirJuntoTrue_MuestraProductosConStockEnCualquierAlmacen()
        {
            // Arrange: Producto con stock solo en REI, servirJunto=true debe mostrarlo
            var ganavisiones = new List<Ganavision>
            {
                new Ganavision
                {
                    Id = 1,
                    Empresa = "1  ",
                    ProductoId = "PROD1",
                    Ganavisiones = 5,
                    FechaDesde = DateTime.Today.AddDays(-5),
                    FechaHasta = null,
                    Producto = new Producto { Número = "PROD1", Nombre = "Producto REI", PVP = 5m }
                }
            }.AsQueryable();
            ConfigurarFakeDbSet(fakeGanavisiones, ganavisiones);
            MockStock("PROD1", "REI", 10);

            // Act: servirJunto=true (default)
            var resultado = await controller.GetProductosBonificables("1", 100m, "ALG", servirJunto: true);

            // Assert: Debe mostrar el producto aunque no tenga disponibilidad en ALG
            Assert.IsInstanceOfType(resultado, typeof(OkNegotiatedContentResult<ProductosBonificablesResponse>));
            var okResult = (OkNegotiatedContentResult<ProductosBonificablesResponse>)resultado;
            Assert.AreEqual(1, okResult.Content.Productos.Count);
        }

        [TestMethod]
        public async Task GetProductosBonificables_ServirJuntoFalse_SoloMuestraProductosConStockEnAlmacen()
        {
            // Arrange: Producto con stock solo en REI, servirJunto=false y almacen=ALG no debe mostrarlo
            var ganavisiones = new List<Ganavision>
            {
                new Ganavision
                {
                    Id = 1,
                    Empresa = "1  ",
                    ProductoId = "PROD1",
                    Ganavisiones = 5,
                    FechaDesde = DateTime.Today.AddDays(-5),
                    FechaHasta = null,
                    Producto = new Producto { Número = "PROD1", Nombre = "Producto REI", PVP = 5m }
                }
            }.AsQueryable();
            ConfigurarFakeDbSet(fakeGanavisiones, ganavisiones);
            MockStock("PROD1", "REI", 10);

            // Act: servirJunto=false, almacen=ALG
            var resultado = await controller.GetProductosBonificables("1", 100m, "ALG", servirJunto: false);

            // Assert: No debe mostrar el producto porque no tiene disponibilidad en ALG
            Assert.IsInstanceOfType(resultado, typeof(OkNegotiatedContentResult<ProductosBonificablesResponse>));
            var okResult = (OkNegotiatedContentResult<ProductosBonificablesResponse>)resultado;
            Assert.AreEqual(0, okResult.Content.Productos.Count);
        }

        [TestMethod]
        public async Task GetProductosBonificables_ProductoSinStockEnNingunAlmacen_NoAparece()
        {
            // Arrange: Producto sin stock en ningun almacen
            var ganavisiones = new List<Ganavision>
            {
                new Ganavision
                {
                    Id = 1,
                    Empresa = "1  ",
                    ProductoId = "PROD1",
                    Ganavisiones = 5,
                    FechaDesde = DateTime.Today.AddDays(-5),
                    FechaHasta = null,
                    Producto = new Producto { Número = "PROD1", Nombre = "Sin Stock", PVP = 5m }
                }
            }.AsQueryable();
            ConfigurarFakeDbSet(fakeGanavisiones, ganavisiones);

            // Sin extractos = sin stock
            ConfigurarFakeDbSet(fakeExtractosProducto, new List<ExtractoProducto>().AsQueryable());

            // Act
            var resultado = await controller.GetProductosBonificables("1", 100m);

            // Assert: No debe mostrar productos sin stock
            Assert.IsInstanceOfType(resultado, typeof(OkNegotiatedContentResult<ProductosBonificablesResponse>));
            var okResult = (OkNegotiatedContentResult<ProductosBonificablesResponse>)resultado;
            Assert.AreEqual(0, okResult.Content.Productos.Count);
        }

        [TestMethod]
        public async Task GetProductosBonificables_IncluyeStocksPorAlmacen()
        {
            // Arrange
            var ganavisiones = new List<Ganavision>
            {
                new Ganavision
                {
                    Id = 1,
                    Empresa = "1  ",
                    ProductoId = "PROD1",
                    Ganavisiones = 5,
                    FechaDesde = DateTime.Today.AddDays(-5),
                    FechaHasta = null,
                    Producto = new Producto { Número = "PROD1", Nombre = "Producto", PVP = 5m }
                }
            }.AsQueryable();
            ConfigurarFakeDbSet(fakeGanavisiones, ganavisiones);
            MockStock("PROD1", "ALG", 5);
            MockStock("PROD1", "REI", 3);

            // Act
            var resultado = await controller.GetProductosBonificables("1", 100m);

            // Assert
            Assert.IsInstanceOfType(resultado, typeof(OkNegotiatedContentResult<ProductosBonificablesResponse>));
            var okResult = (OkNegotiatedContentResult<ProductosBonificablesResponse>)resultado;
            Assert.AreEqual(1, okResult.Content.Productos.Count);

            var producto = okResult.Content.Productos[0];
            Assert.IsNotNull(producto.Stocks);
            Assert.AreEqual(8, producto.StockTotal); // 5 + 3

            var stockALG = producto.Stocks.FirstOrDefault(s => s.almacen == "ALG");
            var stockREI = producto.Stocks.FirstOrDefault(s => s.almacen == "REI");
            Assert.IsNotNull(stockALG);
            Assert.IsNotNull(stockREI);
            Assert.AreEqual(5, stockALG.stock);
            Assert.AreEqual(3, stockREI.stock);
        }

        [TestMethod]
        public async Task GetProductosBonificables_ImporteMinimoMayorQueBase_ExcluyeProducto()
        {
            // Arrange: Producto con ImporteMinimoPedido=200, base=100 → no aparece
            var ganavisiones = new List<Ganavision>
            {
                new Ganavision
                {
                    Id = 1,
                    Empresa = "1  ",
                    ProductoId = "PROD1",
                    Ganavisiones = 5,
                    ImporteMinimoPedido = 200m,
                    FechaDesde = DateTime.Today.AddDays(-5),
                    FechaHasta = null,
                    Producto = new Producto { Número = "PROD1", Nombre = "Producto Caro", PVP = 5m }
                }
            }.AsQueryable();
            ConfigurarFakeDbSet(fakeGanavisiones, ganavisiones);
            MockStock("PROD1", "ALG", 10);

            // Act
            var resultado = await controller.GetProductosBonificables("1", 100m);

            // Assert: No debe aparecer porque ImporteMinimoPedido (200) > baseImponibleBonificable (100)
            Assert.IsInstanceOfType(resultado, typeof(OkNegotiatedContentResult<ProductosBonificablesResponse>));
            var okResult = (OkNegotiatedContentResult<ProductosBonificablesResponse>)resultado;
            Assert.AreEqual(0, okResult.Content.Productos.Count);
        }

        [TestMethod]
        public async Task GetProductosBonificables_ImporteMinimoIgualABase_IncluyeProducto()
        {
            // Arrange: Producto con ImporteMinimoPedido=100, base=100 → aparece
            var ganavisiones = new List<Ganavision>
            {
                new Ganavision
                {
                    Id = 1,
                    Empresa = "1  ",
                    ProductoId = "PROD1",
                    Ganavisiones = 5,
                    ImporteMinimoPedido = 100m,
                    FechaDesde = DateTime.Today.AddDays(-5),
                    FechaHasta = null,
                    Producto = new Producto { Número = "PROD1", Nombre = "Producto Exacto", PVP = 5m }
                }
            }.AsQueryable();
            ConfigurarFakeDbSet(fakeGanavisiones, ganavisiones);
            MockStock("PROD1", "ALG", 10);

            // Act
            var resultado = await controller.GetProductosBonificables("1", 100m);

            // Assert: Debe aparecer porque ImporteMinimoPedido (100) <= baseImponibleBonificable (100)
            Assert.IsInstanceOfType(resultado, typeof(OkNegotiatedContentResult<ProductosBonificablesResponse>));
            var okResult = (OkNegotiatedContentResult<ProductosBonificablesResponse>)resultado;
            Assert.AreEqual(1, okResult.Content.Productos.Count);
        }

        [TestMethod]
        public async Task GetProductosBonificables_ImporteMinimoCero_SiempreAparece()
        {
            // Arrange: Producto con ImporteMinimoPedido=0 → aparece siempre (retrocompatibilidad)
            var ganavisiones = new List<Ganavision>
            {
                new Ganavision
                {
                    Id = 1,
                    Empresa = "1  ",
                    ProductoId = "PROD1",
                    Ganavisiones = 5,
                    ImporteMinimoPedido = 0m,
                    FechaDesde = DateTime.Today.AddDays(-5),
                    FechaHasta = null,
                    Producto = new Producto { Número = "PROD1", Nombre = "Producto Sin Minimo", PVP = 5m }
                }
            }.AsQueryable();
            ConfigurarFakeDbSet(fakeGanavisiones, ganavisiones);
            MockStock("PROD1", "ALG", 10);

            // Act: base imponible suficiente para los Ganavisiones, ImporteMinimoPedido=0 no restringe
            var resultado = await controller.GetProductosBonificables("1", 100m);

            // Assert: Debe aparecer porque ImporteMinimoPedido=0 no impone restriccion
            Assert.IsInstanceOfType(resultado, typeof(OkNegotiatedContentResult<ProductosBonificablesResponse>));
            var okResult = (OkNegotiatedContentResult<ProductosBonificablesResponse>)resultado;
            Assert.AreEqual(1, okResult.Content.Productos.Count);
        }

        [TestMethod]
        public async Task GetProductosBonificables_ProductosMixtos_SoloMuestraLosQueCumplenMinimo()
        {
            // Arrange: 2 productos, uno con minimo=0 y otro con minimo=500, base=100
            var ganavisiones = new List<Ganavision>
            {
                new Ganavision
                {
                    Id = 1,
                    Empresa = "1  ",
                    ProductoId = "PROD1",
                    Ganavisiones = 3,
                    ImporteMinimoPedido = 0m,
                    FechaDesde = DateTime.Today.AddDays(-5),
                    FechaHasta = null,
                    Producto = new Producto { Número = "PROD1", Nombre = "Producto Barato", PVP = 3m }
                },
                new Ganavision
                {
                    Id = 2,
                    Empresa = "1  ",
                    ProductoId = "PROD2",
                    Ganavisiones = 5,
                    ImporteMinimoPedido = 500m,
                    FechaDesde = DateTime.Today.AddDays(-5),
                    FechaHasta = null,
                    Producto = new Producto { Número = "PROD2", Nombre = "Producto Premium", PVP = 5m }
                }
            }.AsQueryable();
            ConfigurarFakeDbSet(fakeGanavisiones, ganavisiones);
            MockStock("PROD1", "ALG", 10);
            MockStock("PROD2", "ALG", 10);

            // Act
            var resultado = await controller.GetProductosBonificables("1", 100m);

            // Assert: Solo PROD1 (minimo=0) debe aparecer, PROD2 (minimo=500) no
            Assert.IsInstanceOfType(resultado, typeof(OkNegotiatedContentResult<ProductosBonificablesResponse>));
            var okResult = (OkNegotiatedContentResult<ProductosBonificablesResponse>)resultado;
            Assert.AreEqual(1, okResult.Content.Productos.Count);
            Assert.AreEqual("PROD1", okResult.Content.Productos[0].ProductoId);
        }

        #endregion

        #region ValidarServirJunto Tests

        [TestMethod]
        public async Task ValidarServirJunto_SinProductosBonificados_PuedeDesmarcar()
        {
            // Arrange
            var request = new ValidarServirJuntoRequest
            {
                Almacen = "ALG",
                ProductosBonificados = new List<string>()
            };

            // Act
            var resultado = await controller.ValidarServirJunto(request);

            // Assert
            Assert.IsInstanceOfType(resultado, typeof(OkNegotiatedContentResult<ValidarServirJuntoResponse>));
            var okResult = (OkNegotiatedContentResult<ValidarServirJuntoResponse>)resultado;
            Assert.IsTrue(okResult.Content.PuedeDesmarcar);
            Assert.AreEqual(0, okResult.Content.ProductosProblematicos.Count);
        }

        [TestMethod]
        public async Task ValidarServirJunto_ProductosConStockEnAlmacen_PuedeDesmarcar()
        {
            // Arrange: Producto con disponibilidad en ALG
            MockStock("PROD1", "ALG", 10);

            var productos = new List<Producto>
            {
                new Producto { Empresa = "1  ", Número = "PROD1", Nombre = "Producto Test" }
            }.AsQueryable();
            ConfigurarFakeDbSet(fakeProductos, productos);

            var request = new ValidarServirJuntoRequest
            {
                Almacen = "ALG",
                ProductosBonificados = new List<string> { "PROD1" }
            };

            // Act
            var resultado = await controller.ValidarServirJunto(request);

            // Assert
            Assert.IsInstanceOfType(resultado, typeof(OkNegotiatedContentResult<ValidarServirJuntoResponse>));
            var okResult = (OkNegotiatedContentResult<ValidarServirJuntoResponse>)resultado;
            Assert.IsTrue(okResult.Content.PuedeDesmarcar);
        }

        [TestMethod]
        public async Task ValidarServirJunto_ProductoSinStockEnAlmacen_NoPuedeDesmarcar()
        {
            // Arrange: Producto con disponibilidad en REI pero no en ALG
            MockStock("PROD1", "REI", 10);

            var productos = new List<Producto>
            {
                new Producto { Empresa = Constantes.Empresas.EMPRESA_POR_DEFECTO, Número = "PROD1", Nombre = "Producto Test" }
            }.AsQueryable();
            ConfigurarFakeDbSet(fakeProductos, productos);

            var request = new ValidarServirJuntoRequest
            {
                Almacen = "ALG",
                ProductosBonificados = new List<string> { "PROD1" }
            };

            // Act
            var resultado = await controller.ValidarServirJunto(request);

            // Assert
            Assert.IsInstanceOfType(resultado, typeof(OkNegotiatedContentResult<ValidarServirJuntoResponse>));
            var okResult = (OkNegotiatedContentResult<ValidarServirJuntoResponse>)resultado;
            Assert.IsFalse(okResult.Content.PuedeDesmarcar);
            Assert.AreEqual(1, okResult.Content.ProductosProblematicos.Count);
            Assert.AreEqual("PROD1", okResult.Content.ProductosProblematicos[0].ProductoId.Trim());
            Assert.AreEqual("REI", okResult.Content.ProductosProblematicos[0].AlmacenConStock.Trim());
            Assert.IsTrue(okResult.Content.Mensaje.Contains("Producto Test"));
            Assert.IsTrue(okResult.Content.Mensaje.Contains("REI"));
        }

        [TestMethod]
        public async Task ValidarServirJunto_SinAlmacen_RetornaBadRequest()
        {
            // Arrange
            var request = new ValidarServirJuntoRequest
            {
                Almacen = null,
                ProductosBonificados = new List<string> { "PROD1" }
            };

            // Act
            var resultado = await controller.ValidarServirJunto(request);

            // Assert
            Assert.IsInstanceOfType(resultado, typeof(BadRequestErrorMessageResult));
        }

        [TestMethod]
        public async Task ValidarServirJunto_RequestNulo_RetornaBadRequest()
        {
            // Act
            var resultado = await controller.ValidarServirJunto(null);

            // Assert
            Assert.IsInstanceOfType(resultado, typeof(BadRequestErrorMessageResult));
        }

        [TestMethod]
        public async Task ValidarServirJunto_VariosProductos_AlgunosSinStock_RetornaProblematicos()
        {
            // Arrange: PROD1 con disponibilidad en ALG, PROD2 sin disponibilidad en ALG (solo REI)
            MockStock("PROD1", "ALG", 10);
            MockStock("PROD2", "REI", 5);

            var productos = new List<Producto>
            {
                new Producto { Empresa = "1  ", Número = "PROD1", Nombre = "Producto OK" },
                new Producto { Empresa = "1  ", Número = "PROD2", Nombre = "Producto Problematico" }
            }.AsQueryable();
            ConfigurarFakeDbSet(fakeProductos, productos);

            var request = new ValidarServirJuntoRequest
            {
                Almacen = "ALG",
                ProductosBonificados = new List<string> { "PROD1", "PROD2" }
            };

            // Act
            var resultado = await controller.ValidarServirJunto(request);

            // Assert
            Assert.IsInstanceOfType(resultado, typeof(OkNegotiatedContentResult<ValidarServirJuntoResponse>));
            var okResult = (OkNegotiatedContentResult<ValidarServirJuntoResponse>)resultado;
            Assert.IsFalse(okResult.Content.PuedeDesmarcar);
            Assert.AreEqual(1, okResult.Content.ProductosProblematicos.Count);
            Assert.AreEqual("PROD2", okResult.Content.ProductosProblematicos[0].ProductoId.Trim());
        }

        [TestMethod]
        public async Task ValidarServirJunto_ProductoSinStockEnNingunAlmacen_RetornaProblematico()
        {
            // Arrange: Producto sin disponibilidad en ningun sitio (default mock devuelve stock 0)

            var productos = new List<Producto>
            {
                new Producto { Empresa = "1  ", Número = "PROD1", Nombre = "Sin Stock" }
            }.AsQueryable();
            ConfigurarFakeDbSet(fakeProductos, productos);

            var request = new ValidarServirJuntoRequest
            {
                Almacen = "ALG",
                ProductosBonificados = new List<string> { "PROD1" }
            };

            // Act
            var resultado = await controller.ValidarServirJunto(request);

            // Assert
            Assert.IsInstanceOfType(resultado, typeof(OkNegotiatedContentResult<ValidarServirJuntoResponse>));
            var okResult = (OkNegotiatedContentResult<ValidarServirJuntoResponse>)resultado;
            Assert.IsFalse(okResult.Content.PuedeDesmarcar);
            Assert.AreEqual(1, okResult.Content.ProductosProblematicos.Count);
            Assert.IsNull(okResult.Content.ProductosProblematicos[0].AlmacenConStock);
        }

        [TestMethod]
        public async Task ValidarServirJunto_TodosProductosConStockEnAlmacen_PuedeDesmarcar()
        {
            // Arrange: Todos los productos con disponibilidad en ALG
            MockStock("PROD1", "ALG", 10);
            MockStock("PROD2", "ALG", 5);
            MockStock("PROD3", "ALG", 3);

            var productos = new List<Producto>
            {
                new Producto { Empresa = "1  ", Número = "PROD1", Nombre = "Producto 1" },
                new Producto { Empresa = "1  ", Número = "PROD2", Nombre = "Producto 2" },
                new Producto { Empresa = "1  ", Número = "PROD3", Nombre = "Producto 3" }
            }.AsQueryable();
            ConfigurarFakeDbSet(fakeProductos, productos);

            var request = new ValidarServirJuntoRequest
            {
                Almacen = "ALG",
                ProductosBonificados = new List<string> { "PROD1", "PROD2", "PROD3" }
            };

            // Act
            var resultado = await controller.ValidarServirJunto(request);

            // Assert
            Assert.IsInstanceOfType(resultado, typeof(OkNegotiatedContentResult<ValidarServirJuntoResponse>));
            var okResult = (OkNegotiatedContentResult<ValidarServirJuntoResponse>)resultado;
            Assert.IsTrue(okResult.Content.PuedeDesmarcar);
            Assert.AreEqual(0, okResult.Content.ProductosProblematicos.Count);
        }

        [TestMethod]
        public async Task ValidarServirJunto_GanavisionSinDisponibilidad_NoPuedeDesmarcar()
        {
            // Arrange: Issue #141 - Producto con cantidad=1 pero disponibilidad=0
            var productos = new List<Producto>
            {
                new Producto { Empresa = "1  ", Número = "PROD1", Nombre = "Regalo Sin Stock" }
            }.AsQueryable();
            ConfigurarFakeDbSet(fakeProductos, productos);

            var request = new ValidarServirJuntoRequest
            {
                Almacen = "ALG",
                ProductosBonificadosConCantidad = new List<ProductoBonificadoConCantidadRequest>
                {
                    new ProductoBonificadoConCantidadRequest { ProductoId = "PROD1", Cantidad = 1 }
                }
            };

            // Act
            var resultado = await controller.ValidarServirJunto(request);

            // Assert
            var okResult = (OkNegotiatedContentResult<ValidarServirJuntoResponse>)resultado;
            Assert.IsFalse(okResult.Content.PuedeDesmarcar);
            Assert.AreEqual(1, okResult.Content.ProductosProblematicos.Count);
        }

        [TestMethod]
        public async Task ValidarServirJunto_GanavisionCantidad5_Disponibilidad3_NoPuedeDesmarcar()
        {
            // Arrange: Issue #141 - Pide 5 unidades pero solo hay 3 disponibles
            MockStock("PROD1", "ALG", 3);

            var productos = new List<Producto>
            {
                new Producto { Empresa = "1  ", Número = "PROD1", Nombre = "Regalo Parcial" }
            }.AsQueryable();
            ConfigurarFakeDbSet(fakeProductos, productos);

            var request = new ValidarServirJuntoRequest
            {
                Almacen = "ALG",
                ProductosBonificadosConCantidad = new List<ProductoBonificadoConCantidadRequest>
                {
                    new ProductoBonificadoConCantidadRequest { ProductoId = "PROD1", Cantidad = 5 }
                }
            };

            // Act
            var resultado = await controller.ValidarServirJunto(request);

            // Assert
            var okResult = (OkNegotiatedContentResult<ValidarServirJuntoResponse>)resultado;
            Assert.IsFalse(okResult.Content.PuedeDesmarcar);
            Assert.AreEqual(1, okResult.Content.ProductosProblematicos.Count);
            Assert.AreEqual("PROD1", okResult.Content.ProductosProblematicos[0].ProductoId.Trim());
        }

        [TestMethod]
        public async Task ValidarServirJunto_GanavisionConDisponibilidadSuficiente_PuedeDesmarcar()
        {
            // Arrange: Issue #141 - Pide 3 unidades, hay 5 disponibles
            MockStock("PROD1", "ALG", 5);

            var productos = new List<Producto>
            {
                new Producto { Empresa = "1  ", Número = "PROD1", Nombre = "Regalo OK" }
            }.AsQueryable();
            ConfigurarFakeDbSet(fakeProductos, productos);

            var request = new ValidarServirJuntoRequest
            {
                Almacen = "ALG",
                ProductosBonificadosConCantidad = new List<ProductoBonificadoConCantidadRequest>
                {
                    new ProductoBonificadoConCantidadRequest { ProductoId = "PROD1", Cantidad = 3 }
                }
            };

            // Act
            var resultado = await controller.ValidarServirJunto(request);

            // Assert
            var okResult = (OkNegotiatedContentResult<ValidarServirJuntoResponse>)resultado;
            Assert.IsTrue(okResult.Content.PuedeDesmarcar);
        }

        [TestMethod]
        public async Task ValidarServirJunto_FormatoAntiguoStringList_FuncionaConCantidad1()
        {
            // Arrange: Issue #141 - Retrocompatibilidad NestoApp (formato antiguo string[])
            // Con formato antiguo, cada producto asume cantidad=1
            // Si disponibilidad >= 1, puede desmarcar
            MockStock("PROD1", "ALG", 1);

            var productos = new List<Producto>
            {
                new Producto { Empresa = "1  ", Número = "PROD1", Nombre = "Producto Antiguo" }
            }.AsQueryable();
            ConfigurarFakeDbSet(fakeProductos, productos);

            var request = new ValidarServirJuntoRequest
            {
                Almacen = "ALG",
                ProductosBonificados = new List<string> { "PROD1" }
                // ProductosBonificadosConCantidad = null (formato antiguo)
            };

            // Act
            var resultado = await controller.ValidarServirJunto(request);

            // Assert
            var okResult = (OkNegotiatedContentResult<ValidarServirJuntoResponse>)resultado;
            Assert.IsTrue(okResult.Content.PuedeDesmarcar,
                "El formato antiguo (string[]) debe funcionar asumiendo cantidad=1 por retrocompatibilidad con NestoApp");
        }

        [TestMethod]
        public async Task ValidarServirJunto_FormatoAntiguoSinStock_NoPuedeDesmarcar()
        {
            // Arrange: Issue #141 - Formato antiguo con disponibilidad=0 debe bloquear (cantidad implícita=1)
            var productos = new List<Producto>
            {
                new Producto { Empresa = "1  ", Número = "PROD1", Nombre = "Producto Sin Stock" }
            }.AsQueryable();
            ConfigurarFakeDbSet(fakeProductos, productos);

            var request = new ValidarServirJuntoRequest
            {
                Almacen = "ALG",
                ProductosBonificados = new List<string> { "PROD1" }
            };

            // Act
            var resultado = await controller.ValidarServirJunto(request);

            // Assert
            var okResult = (OkNegotiatedContentResult<ValidarServirJuntoResponse>)resultado;
            Assert.IsFalse(okResult.Content.PuedeDesmarcar,
                "Formato antiguo con disponibilidad=0 debe bloquear (cantidad implícita=1 > disponible=0)");
        }

        [TestMethod]
        public async Task ValidarServirJunto_CantidadExactaIgualADisponibilidad_PuedeDesmarcar()
        {
            // Arrange: Issue #141 - Frontera: pide exactamente lo que hay disponible
            MockStock("PROD1", "ALG", 3);

            var productos = new List<Producto>
            {
                new Producto { Empresa = "1  ", Número = "PROD1", Nombre = "Producto Exacto" }
            }.AsQueryable();
            ConfigurarFakeDbSet(fakeProductos, productos);

            var request = new ValidarServirJuntoRequest
            {
                Almacen = "ALG",
                ProductosBonificadosConCantidad = new List<ProductoBonificadoConCantidadRequest>
                {
                    new ProductoBonificadoConCantidadRequest { ProductoId = "PROD1", Cantidad = 3 }
                }
            };

            // Act
            var resultado = await controller.ValidarServirJunto(request);

            // Assert
            var okResult = (OkNegotiatedContentResult<ValidarServirJuntoResponse>)resultado;
            Assert.IsTrue(okResult.Content.PuedeDesmarcar,
                "Si la cantidad solicitada es exactamente igual a la disponibilidad, debe permitir desmarcar");
        }

        [TestMethod]
        public async Task ValidarServirJunto_AmbosFormatosPresentes_PriorizaNuevoFormato()
        {
            // Arrange: Issue #141 - Si vienen ambos campos, usar ProductosBonificadosConCantidad
            MockStock("PROD1", "ALG", 2);

            var productos = new List<Producto>
            {
                new Producto { Empresa = "1  ", Número = "PROD1", Nombre = "Producto Doble" }
            }.AsQueryable();
            ConfigurarFakeDbSet(fakeProductos, productos);

            var request = new ValidarServirJuntoRequest
            {
                Almacen = "ALG",
                ProductosBonificados = new List<string> { "PROD1" }, // formato antiguo: cantidad=1 → pasaría
                ProductosBonificadosConCantidad = new List<ProductoBonificadoConCantidadRequest>
                {
                    new ProductoBonificadoConCantidadRequest { ProductoId = "PROD1", Cantidad = 5 } // formato nuevo: cantidad=5 → bloquea
                }
            };

            // Act
            var resultado = await controller.ValidarServirJunto(request);

            // Assert
            var okResult = (OkNegotiatedContentResult<ValidarServirJuntoResponse>)resultado;
            Assert.IsFalse(okResult.Content.PuedeDesmarcar,
                "Si vienen ambos formatos, debe usar ProductosBonificadosConCantidad (cantidad=5 > disponible=2)");
        }

        [TestMethod]
        public async Task ValidarServirJunto_AmbosNulos_PuedeDesmarcar()
        {
            // Arrange: Issue #141 - Ni ProductosBonificados ni ProductosBonificadosConCantidad
            var request = new ValidarServirJuntoRequest
            {
                Almacen = "ALG",
                ProductosBonificados = null,
                ProductosBonificadosConCantidad = null
            };

            // Act
            var resultado = await controller.ValidarServirJunto(request);

            // Assert
            var okResult = (OkNegotiatedContentResult<ValidarServirJuntoResponse>)resultado;
            Assert.IsTrue(okResult.Content.PuedeDesmarcar,
                "Sin productos en ningún formato, debe permitir desmarcar");
        }

        [TestMethod]
        public async Task ValidarServirJunto_NuevoFormato_VariosProductos_AlgunosSinStockSuficiente()
        {
            // Arrange: Issue #141 - Varios productos con cantidades, uno sin stock suficiente
            MockStock("PROD1", "ALG", 10);
            MockStock("PROD2", "ALG", 2);

            var productos = new List<Producto>
            {
                new Producto { Empresa = "1  ", Número = "PROD1", Nombre = "Producto OK" },
                new Producto { Empresa = "1  ", Número = "PROD2", Nombre = "Producto Insuficiente" }
            }.AsQueryable();
            ConfigurarFakeDbSet(fakeProductos, productos);

            var request = new ValidarServirJuntoRequest
            {
                Almacen = "ALG",
                ProductosBonificadosConCantidad = new List<ProductoBonificadoConCantidadRequest>
                {
                    new ProductoBonificadoConCantidadRequest { ProductoId = "PROD1", Cantidad = 3 },
                    new ProductoBonificadoConCantidadRequest { ProductoId = "PROD2", Cantidad = 5 }
                }
            };

            // Act
            var resultado = await controller.ValidarServirJunto(request);

            // Assert
            var okResult = (OkNegotiatedContentResult<ValidarServirJuntoResponse>)resultado;
            Assert.IsFalse(okResult.Content.PuedeDesmarcar);
            Assert.AreEqual(1, okResult.Content.ProductosProblematicos.Count);
            Assert.AreEqual("PROD2", okResult.Content.ProductosProblematicos[0].ProductoId.Trim(),
                "Solo PROD2 es problemático (pide 5 pero solo hay 2 disponibles)");
        }

        [TestMethod]
        public async Task ValidarServirJunto_MensajeIndicaStockSuficiente()
        {
            // Arrange: Issue #141 - El mensaje debe decir "stock suficiente" (no solo "stock")
            var productos = new List<Producto>
            {
                new Producto { Empresa = "1  ", Número = "PROD1", Nombre = "Producto" }
            }.AsQueryable();
            ConfigurarFakeDbSet(fakeProductos, productos);

            var request = new ValidarServirJuntoRequest
            {
                Almacen = "ALG",
                ProductosBonificadosConCantidad = new List<ProductoBonificadoConCantidadRequest>
                {
                    new ProductoBonificadoConCantidadRequest { ProductoId = "PROD1", Cantidad = 1 }
                }
            };

            // Act
            var resultado = await controller.ValidarServirJunto(request);

            // Assert
            var okResult = (OkNegotiatedContentResult<ValidarServirJuntoResponse>)resultado;
            Assert.IsTrue(okResult.Content.Mensaje.Contains("stock suficiente"),
                "El mensaje debe indicar 'stock suficiente' para reflejar que se valida cantidad, no solo existencia");
        }

        [TestMethod]
        public async Task ValidarServirJunto_AlmacenAlternativo_DebeSerSuficienteParaCantidad()
        {
            // Arrange: Issue #141 - El almacén alternativo solo se muestra si tiene stock >= cantidad
            // PROD1: pide 5, ALG tiene 0, REI tiene 3 (insuficiente), ALC no se mockea (0)
            MockStock("PROD1", "REI", 3);

            var productos = new List<Producto>
            {
                new Producto { Empresa = "1  ", Número = "PROD1", Nombre = "Producto" }
            }.AsQueryable();
            ConfigurarFakeDbSet(fakeProductos, productos);

            var request = new ValidarServirJuntoRequest
            {
                Almacen = "ALG",
                ProductosBonificadosConCantidad = new List<ProductoBonificadoConCantidadRequest>
                {
                    new ProductoBonificadoConCantidadRequest { ProductoId = "PROD1", Cantidad = 5 }
                }
            };

            // Act
            var resultado = await controller.ValidarServirJunto(request);

            // Assert
            var okResult = (OkNegotiatedContentResult<ValidarServirJuntoResponse>)resultado;
            Assert.IsFalse(okResult.Content.PuedeDesmarcar);
            Assert.IsNull(okResult.Content.ProductosProblematicos[0].AlmacenConStock,
                "REI tiene 3 unidades pero se piden 5, así que no debe sugerirse como alternativa");
        }

        [TestMethod]
        public async Task ValidarServirJunto_AlmacenAlternativo_ConStockSuficiente_SeMuestra()
        {
            // Arrange: Issue #141 - Si otro almacén tiene cantidad suficiente, se muestra
            MockStock("PROD1", "REI", 5);

            var productos = new List<Producto>
            {
                new Producto { Empresa = "1  ", Número = "PROD1", Nombre = "Producto" }
            }.AsQueryable();
            ConfigurarFakeDbSet(fakeProductos, productos);

            var request = new ValidarServirJuntoRequest
            {
                Almacen = "ALG",
                ProductosBonificadosConCantidad = new List<ProductoBonificadoConCantidadRequest>
                {
                    new ProductoBonificadoConCantidadRequest { ProductoId = "PROD1", Cantidad = 5 }
                }
            };

            // Act
            var resultado = await controller.ValidarServirJunto(request);

            // Assert
            var okResult = (OkNegotiatedContentResult<ValidarServirJuntoResponse>)resultado;
            Assert.IsFalse(okResult.Content.PuedeDesmarcar);
            Assert.AreEqual("REI", okResult.Content.ProductosProblematicos[0].AlmacenConStock.Trim(),
                "REI tiene 5 unidades y se piden 5, debe sugerirse como alternativa");
        }

        #endregion

        #region Filtro por historial de compras del cliente Tests

        [TestMethod]
        public async Task GetProductosBonificables_ClienteNuncaCompro_MuestraTodosLosProductos()
        {
            // Arrange: Cliente sin historial de compras
            var ganavisiones = new List<Ganavision>
            {
                new Ganavision
                {
                    Id = 1,
                    Empresa = "1  ",
                    ProductoId = "PROD1",
                    Ganavisiones = 5,
                    FechaDesde = DateTime.Today.AddDays(-5),
                    FechaHasta = null,
                    Producto = new Producto { Número = "PROD1", Nombre = "Producto 1", PVP = 5m }
                },
                new Ganavision
                {
                    Id = 2,
                    Empresa = "1  ",
                    ProductoId = "PROD2",
                    Ganavisiones = 3,
                    FechaDesde = DateTime.Today.AddDays(-5),
                    FechaHasta = null,
                    Producto = new Producto { Número = "PROD2", Nombre = "Producto 2", PVP = 3m }
                }
            }.AsQueryable();
            ConfigurarFakeDbSet(fakeGanavisiones, ganavisiones);
            MockStock("PROD1", "ALG", 10);
            MockStock("PROD2", "ALG", 10);

            // Sin lineas de pedido para este cliente
            ConfigurarFakeDbSet(fakeLinPedidoVtas, new List<LinPedidoVta>().AsQueryable());

            // Act
            var resultado = await controller.GetProductosBonificables("1", 100m, cliente: "15000");

            // Assert: Debe mostrar ambos productos
            Assert.IsInstanceOfType(resultado, typeof(OkNegotiatedContentResult<ProductosBonificablesResponse>));
            var okResult = (OkNegotiatedContentResult<ProductosBonificablesResponse>)resultado;
            Assert.AreEqual(2, okResult.Content.Productos.Count);
        }

        [TestMethod]
        public async Task GetProductosBonificables_ClienteComproProducto_ExcluyeEseProducto()
        {
            // Arrange: Cliente compro PROD1 con BaseImponible > 0
            var ganavisiones = new List<Ganavision>
            {
                new Ganavision
                {
                    Id = 1,
                    Empresa = "1  ",
                    ProductoId = "PROD1",
                    Ganavisiones = 5,
                    FechaDesde = DateTime.Today.AddDays(-5),
                    FechaHasta = null,
                    Producto = new Producto { Número = "PROD1", Nombre = "Producto Comprado", PVP = 5m }
                },
                new Ganavision
                {
                    Id = 2,
                    Empresa = "1  ",
                    ProductoId = "PROD2",
                    Ganavisiones = 3,
                    FechaDesde = DateTime.Today.AddDays(-5),
                    FechaHasta = null,
                    Producto = new Producto { Número = "PROD2", Nombre = "Producto Nuevo", PVP = 3m }
                }
            }.AsQueryable();
            ConfigurarFakeDbSet(fakeGanavisiones, ganavisiones);
            MockStock("PROD1", "ALG", 10);
            MockStock("PROD2", "ALG", 10);

            // Cliente 15000 compro PROD1 con BaseImponible = 25
            var lineas = new List<LinPedidoVta>
            {
                new LinPedidoVta { Empresa = "1  ", Nº_Cliente = "15000", Producto = "PROD1", Base_Imponible = 25m }
            }.AsQueryable();
            ConfigurarFakeDbSet(fakeLinPedidoVtas, lineas);

            // Act
            var resultado = await controller.GetProductosBonificables("1", 100m, cliente: "15000");

            // Assert: Solo PROD2 debe aparecer
            Assert.IsInstanceOfType(resultado, typeof(OkNegotiatedContentResult<ProductosBonificablesResponse>));
            var okResult = (OkNegotiatedContentResult<ProductosBonificablesResponse>)resultado;
            Assert.AreEqual(1, okResult.Content.Productos.Count);
            Assert.AreEqual("PROD2", okResult.Content.Productos[0].ProductoId.Trim());
        }

        [TestMethod]
        public async Task GetProductosBonificables_ClienteRecibioComoBonificacion_SiMuestraProducto()
        {
            // Arrange: Cliente recibio PROD1 como bonificacion (BaseImponible = 0)
            var ganavisiones = new List<Ganavision>
            {
                new Ganavision
                {
                    Id = 1,
                    Empresa = "1  ",
                    ProductoId = "PROD1",
                    Ganavisiones = 5,
                    FechaDesde = DateTime.Today.AddDays(-5),
                    FechaHasta = null,
                    Producto = new Producto { Número = "PROD1", Nombre = "Producto Bonificado Antes", PVP = 5m }
                }
            }.AsQueryable();
            ConfigurarFakeDbSet(fakeGanavisiones, ganavisiones);
            MockStock("PROD1", "ALG", 10);

            // Cliente 15000 recibio PROD1 como bonificacion (BaseImponible = 0)
            var lineas = new List<LinPedidoVta>
            {
                new LinPedidoVta { Empresa = "1  ", Nº_Cliente = "15000", Producto = "PROD1", Base_Imponible = 0m }
            }.AsQueryable();
            ConfigurarFakeDbSet(fakeLinPedidoVtas, lineas);

            // Act
            var resultado = await controller.GetProductosBonificables("1", 100m, cliente: "15000");

            // Assert: PROD1 debe aparecer porque solo lo recibio como bonificacion
            Assert.IsInstanceOfType(resultado, typeof(OkNegotiatedContentResult<ProductosBonificablesResponse>));
            var okResult = (OkNegotiatedContentResult<ProductosBonificablesResponse>)resultado;
            Assert.AreEqual(1, okResult.Content.Productos.Count);
            Assert.AreEqual("PROD1", okResult.Content.Productos[0].ProductoId.Trim());
        }

        [TestMethod]
        public async Task GetProductosBonificables_ClienteComproYRecibioComoBonificacion_ExcluyeProducto()
        {
            // Arrange: Cliente compro PROD1 y tambien lo recibio como bonificacion
            var ganavisiones = new List<Ganavision>
            {
                new Ganavision
                {
                    Id = 1,
                    Empresa = "1  ",
                    ProductoId = "PROD1",
                    Ganavisiones = 5,
                    FechaDesde = DateTime.Today.AddDays(-5),
                    FechaHasta = null,
                    Producto = new Producto { Número = "PROD1", Nombre = "Producto Mixto", PVP = 5m }
                }
            }.AsQueryable();
            ConfigurarFakeDbSet(fakeGanavisiones, ganavisiones);
            MockStock("PROD1", "ALG", 10);

            // Cliente 15000: una vez lo compro, otra vez lo recibio gratis
            var lineas = new List<LinPedidoVta>
            {
                new LinPedidoVta { Empresa = "1  ", Nº_Cliente = "15000", Producto = "PROD1", Base_Imponible = 0m },
                new LinPedidoVta { Empresa = "1  ", Nº_Cliente = "15000", Producto = "PROD1", Base_Imponible = 15m }
            }.AsQueryable();
            ConfigurarFakeDbSet(fakeLinPedidoVtas, lineas);

            // Act
            var resultado = await controller.GetProductosBonificables("1", 100m, cliente: "15000");

            // Assert: PROD1 NO debe aparecer porque alguna vez lo compro
            Assert.IsInstanceOfType(resultado, typeof(OkNegotiatedContentResult<ProductosBonificablesResponse>));
            var okResult = (OkNegotiatedContentResult<ProductosBonificablesResponse>)resultado;
            Assert.AreEqual(0, okResult.Content.Productos.Count);
        }

        [TestMethod]
        public async Task GetProductosBonificables_SinCliente_NoFiltraPorHistorial()
        {
            // Arrange: Sin especificar cliente, no debe filtrar
            var ganavisiones = new List<Ganavision>
            {
                new Ganavision
                {
                    Id = 1,
                    Empresa = "1  ",
                    ProductoId = "PROD1",
                    Ganavisiones = 5,
                    FechaDesde = DateTime.Today.AddDays(-5),
                    FechaHasta = null,
                    Producto = new Producto { Número = "PROD1", Nombre = "Producto", PVP = 5m }
                }
            }.AsQueryable();
            ConfigurarFakeDbSet(fakeGanavisiones, ganavisiones);
            MockStock("PROD1", "ALG", 10);

            // Hay un cliente que compro, pero no especificamos cliente
            var lineas = new List<LinPedidoVta>
            {
                new LinPedidoVta { Empresa = "1  ", Nº_Cliente = "15000", Producto = "PROD1", Base_Imponible = 25m }
            }.AsQueryable();
            ConfigurarFakeDbSet(fakeLinPedidoVtas, lineas);

            // Act: Sin especificar cliente
            var resultado = await controller.GetProductosBonificables("1", 100m);

            // Assert: Debe mostrar el producto porque no se filtro por cliente
            Assert.IsInstanceOfType(resultado, typeof(OkNegotiatedContentResult<ProductosBonificablesResponse>));
            var okResult = (OkNegotiatedContentResult<ProductosBonificablesResponse>)resultado;
            Assert.AreEqual(1, okResult.Content.Productos.Count);
        }

        [TestMethod]
        public async Task GetProductosBonificables_OtroClienteCompro_NoAfectaAlClienteActual()
        {
            // Arrange: Otro cliente compro PROD1, pero el cliente actual no
            var ganavisiones = new List<Ganavision>
            {
                new Ganavision
                {
                    Id = 1,
                    Empresa = "1  ",
                    ProductoId = "PROD1",
                    Ganavisiones = 5,
                    FechaDesde = DateTime.Today.AddDays(-5),
                    FechaHasta = null,
                    Producto = new Producto { Número = "PROD1", Nombre = "Producto", PVP = 5m }
                }
            }.AsQueryable();
            ConfigurarFakeDbSet(fakeGanavisiones, ganavisiones);
            MockStock("PROD1", "ALG", 10);

            // Cliente 99999 compro, pero consultamos para cliente 15000
            var lineas = new List<LinPedidoVta>
            {
                new LinPedidoVta { Empresa = "1  ", Nº_Cliente = "99999", Producto = "PROD1", Base_Imponible = 25m }
            }.AsQueryable();
            ConfigurarFakeDbSet(fakeLinPedidoVtas, lineas);

            // Act: Consultamos para cliente 15000
            var resultado = await controller.GetProductosBonificables("1", 100m, cliente: "15000");

            // Assert: Debe mostrar el producto porque el cliente 15000 no lo compro
            Assert.IsInstanceOfType(resultado, typeof(OkNegotiatedContentResult<ProductosBonificablesResponse>));
            var okResult = (OkNegotiatedContentResult<ProductosBonificablesResponse>)resultado;
            Assert.AreEqual(1, okResult.Content.Productos.Count);
        }

        [TestMethod]
        public async Task GetProductosBonificables_RetornaIvaDelProducto()
        {
            // Arrange: Producto con IVA_Repercutido G21 (IVA general 21%)
            // Fix: Clientes con recargo de equivalencia (R52) fallaban porque
            // se usaba el IVA del cliente en lugar del IVA del producto
            var ganavisiones = new List<Ganavision>
            {
                new Ganavision
                {
                    Id = 1,
                    Empresa = "1  ",
                    ProductoId = "PROD1",
                    Ganavisiones = 5,
                    FechaDesde = DateTime.Today.AddDays(-5),
                    FechaHasta = null,
                    Producto = new Producto
                    {
                        Número = "PROD1",
                        Nombre = "Producto Con IVA",
                        PVP = 5m,
                        IVA_Repercutido = "G21"  // IVA del producto
                    }
                }
            }.AsQueryable();
            ConfigurarFakeDbSet(fakeGanavisiones, ganavisiones);
            MockStock("PROD1", "ALG", 10);

            // Act
            var resultado = await controller.GetProductosBonificables("1", 100m);

            // Assert
            Assert.IsInstanceOfType(resultado, typeof(OkNegotiatedContentResult<ProductosBonificablesResponse>));
            var okResult = (OkNegotiatedContentResult<ProductosBonificablesResponse>)resultado;
            Assert.AreEqual(1, okResult.Content.Productos.Count);
            Assert.AreEqual("G21", okResult.Content.Productos[0].Iva,
                "El DTO debe incluir el IVA del producto (IVA_Repercutido) para crear líneas de pedido correctamente");
        }

        [TestMethod]
        public async Task GetProductosBonificables_ProductoSinIva_RetornaIvaNulo()
        {
            // Arrange: Producto sin IVA_Repercutido definido
            var ganavisiones = new List<Ganavision>
            {
                new Ganavision
                {
                    Id = 1,
                    Empresa = "1  ",
                    ProductoId = "PROD1",
                    Ganavisiones = 5,
                    FechaDesde = DateTime.Today.AddDays(-5),
                    FechaHasta = null,
                    Producto = new Producto
                    {
                        Número = "PROD1",
                        Nombre = "Producto Sin IVA",
                        PVP = 5m,
                        IVA_Repercutido = null  // Sin IVA definido
                    }
                }
            }.AsQueryable();
            ConfigurarFakeDbSet(fakeGanavisiones, ganavisiones);
            MockStock("PROD1", "ALG", 10);

            // Act
            var resultado = await controller.GetProductosBonificables("1", 100m);

            // Assert
            Assert.IsInstanceOfType(resultado, typeof(OkNegotiatedContentResult<ProductosBonificablesResponse>));
            var okResult = (OkNegotiatedContentResult<ProductosBonificablesResponse>)resultado;
            Assert.AreEqual(1, okResult.Content.Productos.Count);
            Assert.IsNull(okResult.Content.Productos[0].Iva,
                "Si el producto no tiene IVA_Repercutido, el campo Iva debe ser null");
        }

        #endregion

        #region Disponibilidad (stock - pendientes entregar) Tests - Issue #117

        [TestMethod]
        public async Task GetProductosBonificables_ProductoConStockPeroSinDisponibilidad_NoAparece()
        {
            // Arrange: Producto con 3 en stock pero 3 pendientes de entregar = 0 disponible
            // Issue #117: Ganavisiones no debe ofrecer productos sin disponibilidad real
            var ganavisiones = new List<Ganavision>
            {
                new Ganavision
                {
                    Id = 1,
                    Empresa = "1  ",
                    ProductoId = "PROD1",
                    Ganavisiones = 5,
                    FechaDesde = DateTime.Today.AddDays(-5),
                    FechaHasta = null,
                    Producto = new Producto { Número = "PROD1", Nombre = "Producto Sin Disponible", PVP = 5m }
                }
            }.AsQueryable();
            ConfigurarFakeDbSet(fakeGanavisiones, ganavisiones);

            // Stock = 3, PendienteEntregar = 3 → CantidadDisponible = 0
            MockStock("PROD1", "ALG", stock: 3, pendienteEntregar: 3);

            // Act
            var resultado = await controller.GetProductosBonificables("1", 100m);

            // Assert: No debe aparecer porque disponible = stock(3) - pendientes(3) = 0
            Assert.IsInstanceOfType(resultado, typeof(OkNegotiatedContentResult<ProductosBonificablesResponse>));
            var okResult = (OkNegotiatedContentResult<ProductosBonificablesResponse>)resultado;
            Assert.AreEqual(0, okResult.Content.Productos.Count,
                "No debe ofrecer productos con disponibilidad 0 (stock 3 - pendientes entregar 3)");
        }

        [TestMethod]
        public async Task GetProductosBonificables_ProductoConStockYDisponibilidadParcial_SiAparece()
        {
            // Arrange: Producto con 5 en stock y 2 pendientes = 3 disponible
            var ganavisiones = new List<Ganavision>
            {
                new Ganavision
                {
                    Id = 1,
                    Empresa = "1  ",
                    ProductoId = "PROD1",
                    Ganavisiones = 5,
                    FechaDesde = DateTime.Today.AddDays(-5),
                    FechaHasta = null,
                    Producto = new Producto { Número = "PROD1", Nombre = "Producto Con Disponible", PVP = 5m }
                }
            }.AsQueryable();
            ConfigurarFakeDbSet(fakeGanavisiones, ganavisiones);

            // Stock = 5, PendienteEntregar = 2 → CantidadDisponible = 3
            MockStock("PROD1", "ALG", stock: 5, pendienteEntregar: 2);

            // Act
            var resultado = await controller.GetProductosBonificables("1", 100m);

            // Assert: Debe aparecer porque disponible = 5 - 2 = 3 > 0
            Assert.IsInstanceOfType(resultado, typeof(OkNegotiatedContentResult<ProductosBonificablesResponse>));
            var okResult = (OkNegotiatedContentResult<ProductosBonificablesResponse>)resultado;
            Assert.AreEqual(1, okResult.Content.Productos.Count,
                "Debe ofrecer producto con disponibilidad positiva (stock 5 - pendientes 2 = 3)");
        }

        [TestMethod]
        public async Task GetProductosBonificables_ServirJuntoFalse_ProductoSinDisponibilidadEnAlmacen_NoAparece()
        {
            // Arrange: Producto con stock en ALG pero todo pendiente de entregar
            var ganavisiones = new List<Ganavision>
            {
                new Ganavision
                {
                    Id = 1,
                    Empresa = "1  ",
                    ProductoId = "PROD1",
                    Ganavisiones = 5,
                    FechaDesde = DateTime.Today.AddDays(-5),
                    FechaHasta = null,
                    Producto = new Producto { Número = "PROD1", Nombre = "Producto", PVP = 5m }
                }
            }.AsQueryable();
            ConfigurarFakeDbSet(fakeGanavisiones, ganavisiones);

            // Stock = 10, PendienteEntregar = 10 → CantidadDisponible = 0 en ALG
            MockStock("PROD1", "ALG", stock: 10, pendienteEntregar: 10);

            // Act: servirJunto=false, almacen=ALG
            var resultado = await controller.GetProductosBonificables("1", 100m, "ALG", servirJunto: false);

            // Assert: No debe aparecer porque disponible en ALG = 10 - 10 = 0
            Assert.IsInstanceOfType(resultado, typeof(OkNegotiatedContentResult<ProductosBonificablesResponse>));
            var okResult = (OkNegotiatedContentResult<ProductosBonificablesResponse>)resultado;
            Assert.AreEqual(0, okResult.Content.Productos.Count,
                "No debe ofrecer productos sin disponibilidad en el almacen especificado");
        }

        // Novedades 1744/1746 (Sancho, pedido 933707, 21/12/26): el 43222 tenía UNA unidad en ALG y era la del propio pedido.
        // Al modificarlo con la plantilla salía sin disponible, se caía de la lista de regalos y la plantilla no dejaba guardar.
        [TestMethod]
        public async Task GetProductosBonificables_ConElPedidoQueSeModifica_SusUnidadesCuentanComoDisponibles()
        {
            ConfigurarFakeDbSet(fakeGanavisiones, new List<Ganavision> { CrearGanavision(1, "43222", 5) }.AsQueryable());
            // Sin excluir el pedido: stock 1 y 1 pendiente (la suya) → disponible 0
            A.CallTo(() => fakeProductoService.CalcularStockProducto("43222", "ALG", A<int?>.That.IsNull()))
                .Returns(Task.FromResult(new ProductoDTO.StockProducto { Almacen = "ALG", Stock = 1, PendienteEntregar = 1 }));
            // Excluyendo el 933707: su unidad no cuenta como pendiente → disponible 1
            A.CallTo(() => fakeProductoService.CalcularStockProducto("43222", "ALG", 933707))
                .Returns(Task.FromResult(new ProductoDTO.StockProducto { Almacen = "ALG", Stock = 1, PendienteEntregar = 0 }));

            var sinPedido = (OkNegotiatedContentResult<ProductosBonificablesResponse>)await controller.GetProductosBonificables("1", 100m);
            var conPedido = (OkNegotiatedContentResult<ProductosBonificablesResponse>)await controller.GetProductosBonificables("1", 100m, pedido: 933707);

            Assert.AreEqual(0, sinPedido.Content.Productos.Count, "Sin el pedido, como siempre: no hay disponible");
            Assert.AreEqual(1, conPedido.Content.Productos.Count, "La unidad que el pedido ya tiene es suya");
            Assert.AreEqual("43222", conPedido.Content.Productos[0].ProductoId);
        }

        // NestoAPI#938 (novedad 1734, 18/12/26): la lista decía «ALG:1» y la unidad venía de camino en la reposición de Alcobendas.
        // Se sigue ofreciendo, con el mismo disponible de siempre, pero dice cuántas están y cuántas vienen.
        [TestMethod]
        public async Task GetProductosBonificables_LaUnidadVieneEnUnaReposicion_SeOfreceYDiceQueVieneDeCamino()
        {
            ConfigurarFakeDbSet(fakeGanavisiones, new List<Ganavision> { CrearGanavision(1, "43222", 5) }.AsQueryable());
            A.CallTo(() => fakeProductoService.CalcularStockProducto("43222", "ALG", A<int?>._))
                .Returns(Task.FromResult(new ProductoDTO.StockProducto { Almacen = "ALG", Stock = 0, PendienteReposicion = 1 }));
            A.CallTo(() => fakeProductoService.CalcularStockProducto("43222", "REI", A<int?>._))
                .Returns(Task.FromResult(new ProductoDTO.StockProducto { Almacen = "REI", Stock = 2 }));

            var resultado = (OkNegotiatedContentResult<ProductosBonificablesResponse>)await controller.GetProductosBonificables(
                "1", 100m, "ALG", servirJunto: false);

            Assert.AreEqual(1, resultado.Content.Productos.Count, "Se sigue ofreciendo");
            StockAlmacenDTO algete = resultado.Content.Productos[0].Stocks.Single(s => s.almacen == "ALG");
            Assert.AreEqual(0, algete.stock);
            Assert.AreEqual(1, algete.cantidadDisponible, "El disponible no cambia de significado");
            Assert.AreEqual(0, algete.disponibleEnAlmacen);
            Assert.AreEqual(1, algete.disponibleDeCamino);
            StockAlmacenDTO reina = resultado.Content.Productos[0].Stocks.Single(s => s.almacen == "REI");
            Assert.AreEqual(2, reina.disponibleEnAlmacen);
            Assert.AreEqual(0, reina.disponibleDeCamino);
        }

        // NestoAPI#938: PonerStock de la plantilla usa el mismo DTO y no sabe qué viene de camino: su JSON no cambia.
        [TestMethod]
        public void StockAlmacenDTO_SinSaberQueVieneDeCamino_ElJsonEsElDeSiempre()
        {
            string json = Newtonsoft.Json.JsonConvert.SerializeObject(new StockAlmacenDTO { almacen = "ALG", stock = 3, cantidadDisponible = 2 });

            Assert.AreEqual("{\"almacen\":\"ALG\",\"stock\":3,\"cantidadDisponible\":2}", json);
        }

        [TestMethod]
        public async Task GetProductosBonificables_PendientesEntregarEstadoAlbaran_NoSeRestan()
        {
            // Arrange: Producto con 5 stock y 3 en estado ALBARAN (ya entregadas, no pendientes)
            // IProductoService.CalcularStockProducto solo cuenta PENDIENTE y EN_CURSO como pendientes,
            // por lo que ALBARAN no se resta de la disponibilidad
            var ganavisiones = new List<Ganavision>
            {
                new Ganavision
                {
                    Id = 1,
                    Empresa = "1  ",
                    ProductoId = "PROD1",
                    Ganavisiones = 5,
                    FechaDesde = DateTime.Today.AddDays(-5),
                    FechaHasta = null,
                    Producto = new Producto { Número = "PROD1", Nombre = "Producto", PVP = 5m }
                }
            }.AsQueryable();
            ConfigurarFakeDbSet(fakeGanavisiones, ganavisiones);

            // Stock = 5, PendienteEntregar = 0 (ALBARAN no cuenta) → CantidadDisponible = 5
            MockStock("PROD1", "ALG", stock: 5, pendienteEntregar: 0);

            // Act
            var resultado = await controller.GetProductosBonificables("1", 100m);

            // Assert: Debe aparecer porque ALBARAN no se resta (disponible = 5)
            Assert.IsInstanceOfType(resultado, typeof(OkNegotiatedContentResult<ProductosBonificablesResponse>));
            var okResult = (OkNegotiatedContentResult<ProductosBonificablesResponse>)resultado;
            Assert.AreEqual(1, okResult.Content.Productos.Count,
                "Las lineas en estado ALBARAN no deben restarse de la disponibilidad");
        }

        [TestMethod]
        public async Task GetProductosBonificables_ProductosExcluir_ExcluyeProductosDelPedidoActual()
        {
            // Arrange: Issue #122 - excluir productos que ya están en el pedido
            var ganavisiones = new List<Ganavision>
            {
                new Ganavision
                {
                    Id = 1, Empresa = "1  ", ProductoId = "PROD1          ",
                    Ganavisiones = 5, FechaDesde = DateTime.Today.AddDays(-5), FechaHasta = null,
                    Producto = new Producto { Número = "PROD1          ", Nombre = "Producto 1", PVP = 5m }
                },
                new Ganavision
                {
                    Id = 2, Empresa = "1  ", ProductoId = "PROD2          ",
                    Ganavisiones = 3, FechaDesde = DateTime.Today.AddDays(-5), FechaHasta = null,
                    Producto = new Producto { Número = "PROD2          ", Nombre = "Producto 2", PVP = 3m }
                }
            }.AsQueryable();
            ConfigurarFakeDbSet(fakeGanavisiones, ganavisiones);
            MockStock("PROD1          ", "ALG", 10);
            MockStock("PROD2          ", "ALG", 10);

            // Act: excluir PROD1
            var resultado = await controller.GetProductosBonificables("1", 100m, productosExcluir: "PROD1");

            // Assert: solo PROD2 aparece
            Assert.IsInstanceOfType(resultado, typeof(OkNegotiatedContentResult<ProductosBonificablesResponse>));
            var okResult = (OkNegotiatedContentResult<ProductosBonificablesResponse>)resultado;
            Assert.AreEqual(1, okResult.Content.Productos.Count);
            Assert.AreEqual("PROD2", okResult.Content.Productos[0].ProductoId.Trim());
        }

        [TestMethod]
        public async Task GetProductosBonificables_ProductosExcluirVarios_ExcluyeTodos()
        {
            // Arrange
            var ganavisiones = new List<Ganavision>
            {
                new Ganavision
                {
                    Id = 1, Empresa = "1  ", ProductoId = "PROD1          ",
                    Ganavisiones = 5, FechaDesde = DateTime.Today.AddDays(-5), FechaHasta = null,
                    Producto = new Producto { Número = "PROD1          ", Nombre = "Producto 1", PVP = 5m }
                },
                new Ganavision
                {
                    Id = 2, Empresa = "1  ", ProductoId = "PROD2          ",
                    Ganavisiones = 3, FechaDesde = DateTime.Today.AddDays(-5), FechaHasta = null,
                    Producto = new Producto { Número = "PROD2          ", Nombre = "Producto 2", PVP = 3m }
                },
                new Ganavision
                {
                    Id = 3, Empresa = "1  ", ProductoId = "PROD3          ",
                    Ganavisiones = 2, FechaDesde = DateTime.Today.AddDays(-5), FechaHasta = null,
                    Producto = new Producto { Número = "PROD3          ", Nombre = "Producto 3", PVP = 2m }
                }
            }.AsQueryable();
            ConfigurarFakeDbSet(fakeGanavisiones, ganavisiones);
            MockStock("PROD3          ", "ALG", 10);

            // Act: excluir PROD1 y PROD2
            var resultado = await controller.GetProductosBonificables("1", 100m, productosExcluir: "PROD1,PROD2");

            // Assert: solo PROD3 aparece
            Assert.IsInstanceOfType(resultado, typeof(OkNegotiatedContentResult<ProductosBonificablesResponse>));
            var okResult = (OkNegotiatedContentResult<ProductosBonificablesResponse>)resultado;
            Assert.AreEqual(1, okResult.Content.Productos.Count);
            Assert.AreEqual("PROD3", okResult.Content.Productos[0].ProductoId.Trim());
        }

        [TestMethod]
        public async Task GetProductosBonificables_ProductosExcluirNull_NoFiltra()
        {
            // Arrange
            var ganavisiones = new List<Ganavision>
            {
                new Ganavision
                {
                    Id = 1, Empresa = "1  ", ProductoId = "PROD1          ",
                    Ganavisiones = 5, FechaDesde = DateTime.Today.AddDays(-5), FechaHasta = null,
                    Producto = new Producto { Número = "PROD1          ", Nombre = "Producto 1", PVP = 5m }
                }
            }.AsQueryable();
            ConfigurarFakeDbSet(fakeGanavisiones, ganavisiones);
            MockStock("PROD1          ", "ALG", 10);

            // Act: sin excluir nada
            var resultado = await controller.GetProductosBonificables("1", 100m, productosExcluir: null);

            // Assert: PROD1 aparece
            Assert.IsInstanceOfType(resultado, typeof(OkNegotiatedContentResult<ProductosBonificablesResponse>));
            var okResult = (OkNegotiatedContentResult<ProductosBonificablesResponse>)resultado;
            Assert.AreEqual(1, okResult.Content.Productos.Count);
        }

        #endregion

        #region Stock y CantidadRegalada Tests

        [TestMethod]
        public async Task GetGanavisiones_IncluyeStockDelProducto()
        {
            // Arrange
            var ganavisiones = new List<Ganavision>
            {
                new Ganavision { Id = 1, Empresa = "1  ", ProductoId = "PROD1          ", Ganavisiones = 10, FechaDesde = DateTime.Today }
            }.AsQueryable();
            ConfigurarFakeDbSet(fakeGanavisiones, ganavisiones);

            var extractos = new List<ExtractoProducto>
            {
                new ExtractoProducto { Número = "PROD1          ", Almacén = "ALG", Cantidad = 5 },
                new ExtractoProducto { Número = "PROD1          ", Almacén = "REI", Cantidad = 3 }
            }.AsQueryable();
            ConfigurarFakeDbSet(fakeExtractosProducto, extractos);

            // Act
            var resultado = await controller.GetGanavisiones("1");

            // Assert
            var okResult = (OkNegotiatedContentResult<List<GanavisionDTO>>)resultado;
            Assert.AreEqual(8, okResult.Content[0].Stock, "Stock debe ser la suma de todos los almacenes (5+3=8)");
        }

        [TestMethod]
        public async Task GetGanavisiones_IncluyeCantidadRegalada()
        {
            // Arrange
            var fechaDesde = DateTime.Today.AddDays(-30);
            var ganavisiones = new List<Ganavision>
            {
                new Ganavision { Id = 1, Empresa = "1  ", ProductoId = "PROD1          ", Ganavisiones = 10, FechaDesde = fechaDesde, FechaHasta = null }
            }.AsQueryable();
            ConfigurarFakeDbSet(fakeGanavisiones, ganavisiones);

            var lineas = new List<LinPedidoVta>
            {
                new LinPedidoVta { Producto = "PROD1          ", Cantidad = 2, Base_Imponible = 0, Fecha_Albarán = DateTime.Today.AddDays(-10) },
                new LinPedidoVta { Producto = "PROD1          ", Cantidad = 1, Base_Imponible = 0, Fecha_Albarán = DateTime.Today.AddDays(-5) }
            }.AsQueryable();
            ConfigurarFakeDbSet(fakeLinPedidoVtas, lineas);

            // Act
            var resultado = await controller.GetGanavisiones("1");

            // Assert
            var okResult = (OkNegotiatedContentResult<List<GanavisionDTO>>)resultado;
            Assert.AreEqual(3, okResult.Content[0].CantidadRegalada, "CantidadRegalada debe sumar las líneas con BaseImponible=0 (2+1=3)");
        }

        [TestMethod]
        public async Task GetGanavisiones_CantidadRegalada_RespetaRangoFechas()
        {
            // Arrange
            var fechaDesde = DateTime.Today.AddDays(-10);
            var fechaHasta = DateTime.Today.AddDays(-1);
            var ganavisiones = new List<Ganavision>
            {
                new Ganavision { Id = 1, Empresa = "1  ", ProductoId = "PROD1          ", Ganavisiones = 10, FechaDesde = fechaDesde, FechaHasta = fechaHasta }
            }.AsQueryable();
            ConfigurarFakeDbSet(fakeGanavisiones, ganavisiones);

            var lineas = new List<LinPedidoVta>
            {
                // Dentro del rango
                new LinPedidoVta { Producto = "PROD1          ", Cantidad = 2, Base_Imponible = 0, Fecha_Albarán = DateTime.Today.AddDays(-5) },
                // Fuera del rango (antes de FechaDesde)
                new LinPedidoVta { Producto = "PROD1          ", Cantidad = 3, Base_Imponible = 0, Fecha_Albarán = DateTime.Today.AddDays(-20) },
                // Fuera del rango (después de FechaHasta)
                new LinPedidoVta { Producto = "PROD1          ", Cantidad = 4, Base_Imponible = 0, Fecha_Albarán = DateTime.Today }
            }.AsQueryable();
            ConfigurarFakeDbSet(fakeLinPedidoVtas, lineas);

            // Act
            var resultado = await controller.GetGanavisiones("1");

            // Assert
            var okResult = (OkNegotiatedContentResult<List<GanavisionDTO>>)resultado;
            Assert.AreEqual(2, okResult.Content[0].CantidadRegalada, "Solo debe sumar líneas dentro del rango de fechas");
        }

        [TestMethod]
        public async Task GetGanavisiones_CantidadRegalada_SinFechaHasta_SumaTodoDesdeFechaDesde()
        {
            // Arrange
            var fechaDesde = DateTime.Today.AddDays(-10);
            var ganavisiones = new List<Ganavision>
            {
                new Ganavision { Id = 1, Empresa = "1  ", ProductoId = "PROD1          ", Ganavisiones = 10, FechaDesde = fechaDesde, FechaHasta = null }
            }.AsQueryable();
            ConfigurarFakeDbSet(fakeGanavisiones, ganavisiones);

            var lineas = new List<LinPedidoVta>
            {
                // Dentro del rango (desde FechaDesde en adelante)
                new LinPedidoVta { Producto = "PROD1          ", Cantidad = 2, Base_Imponible = 0, Fecha_Albarán = DateTime.Today.AddDays(-5) },
                new LinPedidoVta { Producto = "PROD1          ", Cantidad = 1, Base_Imponible = 0, Fecha_Albarán = DateTime.Today },
                // Fuera del rango (antes de FechaDesde)
                new LinPedidoVta { Producto = "PROD1          ", Cantidad = 10, Base_Imponible = 0, Fecha_Albarán = DateTime.Today.AddDays(-20) }
            }.AsQueryable();
            ConfigurarFakeDbSet(fakeLinPedidoVtas, lineas);

            // Act
            var resultado = await controller.GetGanavisiones("1");

            // Assert
            var okResult = (OkNegotiatedContentResult<List<GanavisionDTO>>)resultado;
            Assert.AreEqual(3, okResult.Content[0].CantidadRegalada, "Sin FechaHasta debe sumar todo desde FechaDesde (2+1=3, no incluir el 10 anterior)");
        }

        #endregion

        #region Helper Methods

        private void ConfigurarFakeDbSet<T>(DbSet<T> fakeDbSet, IQueryable<T> data) where T : class
        {
            var asyncData = new TestDbAsyncEnumerable<T>(data);

            A.CallTo(() => ((IDbAsyncEnumerable<T>)fakeDbSet).GetAsyncEnumerator())
                .Returns(new TestDbAsyncEnumerator<T>(data.GetEnumerator()));
            A.CallTo(() => ((IQueryable<T>)fakeDbSet).Provider)
                .Returns(new TestDbAsyncQueryProvider<T>(data.Provider));
            A.CallTo(() => ((IQueryable<T>)fakeDbSet).Expression).Returns(data.Expression);
            A.CallTo(() => ((IQueryable<T>)fakeDbSet).ElementType).Returns(data.ElementType);
            A.CallTo(() => ((IQueryable<T>)fakeDbSet).GetEnumerator()).Returns(data.GetEnumerator());
        }

        /// <summary>
        /// Configura el mock de IProductoService.CalcularStockProducto para un producto y almacen.
        /// </summary>

        [TestMethod]
        public async Task GetProductosBonificables_MaximoBloqueados_SoloDevuelveLosMasCercanos()
        {
            // TNV#65: el carrito de la app pinta los siguientes regalos que se desbloquearian.
            // Solo quiere los mas cercanos: calcular el stock de todo el catalogo (x3 sedes) en
            // cada refresco del carrito sale caro y ademas satura la pantalla.
            var ganavisiones = new List<Ganavision>
            {
                CrearGanavision(1, "PROD_OK", 5),      // canjeable con base 100
                CrearGanavision(2, "PROD_BLOQ_15", 15), // faltan 50
                CrearGanavision(3, "PROD_BLOQ_20", 20), // faltan 100
                CrearGanavision(4, "PROD_BLOQ_30", 30)  // faltan 200
            }.AsQueryable();
            ConfigurarFakeDbSet(fakeGanavisiones, ganavisiones);
            MockStock("PROD_OK", "ALG", 10);
            MockStock("PROD_BLOQ_15", "ALG", 10);
            MockStock("PROD_BLOQ_20", "ALG", 10);
            MockStock("PROD_BLOQ_30", "ALG", 10);

            var resultado = await controller.GetProductosBonificables("1", 100m, incluirBloqueados: true, maximoBloqueados: 2);

            var okResult = (OkNegotiatedContentResult<ProductosBonificablesResponse>)resultado;
            // El canjeable siempre sale; de los bloqueados, los dos que menos falta les queda.
            CollectionAssert.AreEqual(
                new[] { "PROD_OK", "PROD_BLOQ_15", "PROD_BLOQ_20" },
                okResult.Content.Productos.Select(p => p.ProductoId.Trim()).ToArray());
        }

        [TestMethod]
        public async Task GetProductosBonificables_MaximoBloqueados_NoCuentaLosQueSeCaenPorStock()
        {
            // El limite es de regalos DEVUELTOS: si el mas cercano no tiene stock no sale, y su
            // hueco lo ocupa el siguiente. Si contara los descartados devolveriamos menos de los
            // pedidos (o ninguno) sin motivo visible para el cliente.
            var ganavisiones = new List<Ganavision>
            {
                CrearGanavision(1, "SIN_STOCK", 15),   // el mas cercano, pero sin stock
                CrearGanavision(2, "CON_STOCK", 20)
            }.AsQueryable();
            ConfigurarFakeDbSet(fakeGanavisiones, ganavisiones);
            MockStock("CON_STOCK", "ALG", 10);

            var resultado = await controller.GetProductosBonificables("1", 100m, incluirBloqueados: true, maximoBloqueados: 1);

            var okResult = (OkNegotiatedContentResult<ProductosBonificablesResponse>)resultado;
            Assert.AreEqual(1, okResult.Content.Productos.Count);
            Assert.AreEqual("CON_STOCK", okResult.Content.Productos[0].ProductoId.Trim());
        }

        [TestMethod]
        public async Task GetProductosBonificables_SinMaximoBloqueados_LosDevuelveTodos()
        {
            // Retrocompatibilidad: la plantilla de Nesto (Nesto#370) los quiere todos.
            var ganavisiones = new List<Ganavision>
            {
                CrearGanavision(1, "PROD_BLOQ_15", 15),
                CrearGanavision(2, "PROD_BLOQ_20", 20)
            }.AsQueryable();
            ConfigurarFakeDbSet(fakeGanavisiones, ganavisiones);
            MockStock("PROD_BLOQ_15", "ALG", 10);
            MockStock("PROD_BLOQ_20", "ALG", 10);

            var resultado = await controller.GetProductosBonificables("1", 100m, incluirBloqueados: true);

            var okResult = (OkNegotiatedContentResult<ProductosBonificablesResponse>)resultado;
            Assert.AreEqual(2, okResult.Content.Productos.Count);
        }

        [TestMethod]
        public async Task GetProductosBonificables_NoCalculaElStockDeLosBloqueadosQueNoCaben()
        {
            // El limite existe para AHORRAR trabajo: si igualmente calculasemos el stock de todo
            // el catalogo no habriamos arreglado nada (es lo caro, una consulta por sede).
            var ganavisiones = new List<Ganavision>
            {
                CrearGanavision(1, "PROD_BLOQ_15", 15),
                CrearGanavision(2, "PROD_BLOQ_99", 99)
            }.AsQueryable();
            ConfigurarFakeDbSet(fakeGanavisiones, ganavisiones);
            MockStock("PROD_BLOQ_15", "ALG", 10);
            MockStock("PROD_BLOQ_99", "ALG", 10);

            _ = await controller.GetProductosBonificables("1", 100m, incluirBloqueados: true, maximoBloqueados: 1);

            A.CallTo(() => fakeProductoService.CalcularStockProducto("PROD_BLOQ_99", A<string>._, A<int?>._))
                .MustNotHaveHappened();
        }

        [TestMethod]
        public async Task GetProductosBonificables_DevuelveElValorDelGanavisionEnEuros()
        {
            // TNV#65: los clientes no deben llevar el 10 a pelo. Si algun dia cambia, cambia aqui.
            var resultado = await controller.GetProductosBonificables("1", 100m);

            var okResult = (OkNegotiatedContentResult<ProductosBonificablesResponse>)resultado;
            Assert.AreEqual(Constantes.Productos.VALOR_GANAVISION_EN_EUROS, okResult.Content.ValorGanavisionEnEuros);
        }

        [TestMethod]
        public async Task GetProductosBonificables_DevuelveElImporteMinimoDePedidoDeCadaRegalo()
        {
            // TNV#65: para poder explicar POR QUE esta bloqueado. No es lo mismo "te faltan
            // puntos" que "este regalo pide un pedido minimo".
            var ganavisiones = new List<Ganavision>
            {
                new Ganavision
                {
                    Id = 1, Empresa = "1  ", ProductoId = "PROD1", Ganavisiones = 5,
                    ImporteMinimoPedido = 200m,
                    FechaDesde = DateTime.Today.AddDays(-5), FechaHasta = null,
                    Producto = new Producto { Número = "PROD1", Nombre = "Producto Barato", PVP = 5m }
                }
            }.AsQueryable();
            ConfigurarFakeDbSet(fakeGanavisiones, ganavisiones);
            MockStock("PROD1", "ALG", 10);

            var resultado = await controller.GetProductosBonificables("1", 100m, incluirBloqueados: true);

            var okResult = (OkNegotiatedContentResult<ProductosBonificablesResponse>)resultado;
            Assert.AreEqual(200m, okResult.Content.Productos[0].ImporteMinimoPedido);
        }

        [TestMethod]
        public async Task GetProductosBonificables_EnParalelo_ConservaElOrdenAunqueElStockLlegueDesordenado()
        {
            // El stock se calcula en paralelo para no tardar 1,6-1,9 s en cada refresco del
            // carrito. El orden de la respuesta NO puede depender de qué consulta acaba antes:
            // aquí el primero de cada grupo es el que más tarda.
            var ganavisiones = new List<Ganavision>
            {
                CrearGanavision(1, "SEL_1", 1),
                CrearGanavision(2, "SEL_2", 2),
                CrearGanavision(3, "SEL_3", 3),
                CrearGanavision(4, "SEL_4", 4),
                CrearGanavision(5, "SEL_5", 5),
                CrearGanavision(6, "SEL_6", 6),
                CrearGanavision(7, "BLOQ_15", 15),
                CrearGanavision(8, "BLOQ_16", 16),
                CrearGanavision(9, "BLOQ_17", 17),
                CrearGanavision(10, "BLOQ_18", 18),
                CrearGanavision(11, "BLOQ_19", 19),
                CrearGanavision(12, "BLOQ_20", 20)
            }.AsQueryable();
            ConfigurarFakeDbSet(fakeGanavisiones, ganavisiones);
            int retraso = 120;
            foreach (var g in ganavisiones)
            {
                MockStockConRetraso(g.ProductoId, "ALG", 10, retraso);
                retraso -= 10;
            }

            var resultado = await controller.GetProductosBonificables("1", 100m, incluirBloqueados: true);

            var okResult = (OkNegotiatedContentResult<ProductosBonificablesResponse>)resultado;
            CollectionAssert.AreEqual(
                ganavisiones.Select(g => g.ProductoId).ToArray(),
                okResult.Content.Productos.Select(p => p.ProductoId).ToArray());
        }

        [TestMethod]
        public async Task GetProductosBonificables_EnParalelo_MaximoBloqueadosSaltaLosSinStockComoEnSerie()
        {
            // Con maximoBloqueados = 2 deben salir los dos más cercanos CON stock, saltando los
            // que no tienen, y sin calcular el stock de los que ya no caben.
            var ganavisiones = new List<Ganavision>
            {
                CrearGanavision(1, "SEL", 5),
                CrearGanavision(2, "BLOQ_15_SIN", 15),
                CrearGanavision(3, "BLOQ_20", 20),
                CrearGanavision(4, "BLOQ_30_SIN", 30),
                CrearGanavision(5, "BLOQ_40", 40),
                CrearGanavision(6, "BLOQ_50", 50),
                CrearGanavision(7, "BLOQ_60", 60)
            }.AsQueryable();
            ConfigurarFakeDbSet(fakeGanavisiones, ganavisiones);
            MockStockConRetraso("SEL", "ALG", 10, 5);
            MockStockConRetraso("BLOQ_20", "ALG", 10, 40);
            MockStockConRetraso("BLOQ_40", "ALG", 10, 5);
            MockStockConRetraso("BLOQ_50", "ALG", 10, 1);
            MockStockConRetraso("BLOQ_60", "ALG", 10, 1);

            var resultado = await controller.GetProductosBonificables("1", 100m, incluirBloqueados: true, maximoBloqueados: 2);

            var okResult = (OkNegotiatedContentResult<ProductosBonificablesResponse>)resultado;
            CollectionAssert.AreEqual(
                new[] { "SEL", "BLOQ_20", "BLOQ_40" },
                okResult.Content.Productos.Select(p => p.ProductoId).ToArray());
            A.CallTo(() => fakeProductoService.CalcularStockProducto("BLOQ_50", A<string>._, A<int?>._))
                .MustNotHaveHappened();
            A.CallTo(() => fakeProductoService.CalcularStockProducto("BLOQ_60", A<string>._, A<int?>._))
                .MustNotHaveHappened();
        }

        [TestMethod]
        public async Task GetProductosBonificables_MaximoBloqueadosCero_NoCalculaElStockDeNingunBloqueado()
        {
            var ganavisiones = new List<Ganavision>
            {
                CrearGanavision(1, "SEL", 5),
                CrearGanavision(2, "BLOQ_15", 15),
                CrearGanavision(3, "BLOQ_20", 20)
            }.AsQueryable();
            ConfigurarFakeDbSet(fakeGanavisiones, ganavisiones);
            MockStock("SEL", "ALG", 10);
            MockStock("BLOQ_15", "ALG", 10);
            MockStock("BLOQ_20", "ALG", 10);

            var resultado = await controller.GetProductosBonificables("1", 100m, incluirBloqueados: true, maximoBloqueados: 0);

            var okResult = (OkNegotiatedContentResult<ProductosBonificablesResponse>)resultado;
            CollectionAssert.AreEqual(new[] { "SEL" }, okResult.Content.Productos.Select(p => p.ProductoId).ToArray());
            A.CallTo(() => fakeProductoService.CalcularStockProducto(
                A<string>.That.Matches(p => p.StartsWith("BLOQ")), A<string>._, A<int?>._))
                .MustNotHaveHappened();
        }

        [TestMethod]
        public async Task GetProductosBonificables_IncluirFotosFalse_NoPreguntaLaFotoYUrlFotoVaNull()
        {
            var ganavisiones = new List<Ganavision> { CrearGanavision(1, "PROD1", 5) }.AsQueryable();
            ConfigurarFakeDbSet(fakeGanavisiones, ganavisiones);
            MockStock("PROD1", "ALG", 10);
            A.CallTo(() => fakeProductoService.ObtenerRutaImagen("PROD1")).Returns(Task.FromResult("https://tienda/foto.jpg"));

            var resultado = await controller.GetProductosBonificables("1", 100m, incluirFotos: false);

            var okResult = (OkNegotiatedContentResult<ProductosBonificablesResponse>)resultado;
            Assert.AreEqual(1, okResult.Content.Productos.Count);
            Assert.IsNull(okResult.Content.Productos[0].UrlFoto);
            A.CallTo(() => fakeProductoService.ObtenerRutaImagen(A<string>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task GetProductosBonificables_SinDecirNadaDeFotos_LasSiguePidiendoComoSiempre()
        {
            var ganavisiones = new List<Ganavision> { CrearGanavision(1, "PROD1", 5) }.AsQueryable();
            ConfigurarFakeDbSet(fakeGanavisiones, ganavisiones);
            MockStock("PROD1", "ALG", 10);
            A.CallTo(() => fakeProductoService.ObtenerRutaImagen("PROD1")).Returns(Task.FromResult("https://tienda/foto.jpg"));

            var resultado = await controller.GetProductosBonificables("1", 100m);

            var okResult = (OkNegotiatedContentResult<ProductosBonificablesResponse>)resultado;
            Assert.AreEqual("https://tienda/foto.jpg", okResult.Content.Productos[0].UrlFoto);
        }

        [TestMethod]
        public async Task GetProductosBonificables_EnParalelo_StocksConservaElOrdenDeLasSedes()
        {
            // Las tres sedes se piden a la vez; la primera de la lista es la que más tarda.
            var ganavisiones = new List<Ganavision> { CrearGanavision(1, "PROD1", 5) }.AsQueryable();
            ConfigurarFakeDbSet(fakeGanavisiones, ganavisiones);
            int retraso = 60;
            foreach (var sede in Constantes.Sedes.ListaSedes)
            {
                MockStockConRetraso("PROD1", sede, 10, retraso);
                retraso -= 25;
            }

            var resultado = await controller.GetProductosBonificables("1", 100m);

            var okResult = (OkNegotiatedContentResult<ProductosBonificablesResponse>)resultado;
            CollectionAssert.AreEqual(
                Constantes.Sedes.ListaSedes.ToArray(),
                okResult.Content.Productos[0].Stocks.Select(s => s.almacen).ToArray());
        }

        [TestMethod]
        public async Task GetProductosBonificables_EnParalelo_NoPasaDeCuatroProductosALaVez()
        {
            // El servidor de BD tiene 2 núcleos: como mucho 4 regalos x 3 sedes a la vez.
            var ganavisiones = Enumerable.Range(1, 10)
                .Select(i => CrearGanavision(i, "SEL_" + i.ToString("00"), i % 9 + 1))
                .AsQueryable();
            ConfigurarFakeDbSet(fakeGanavisiones, ganavisiones);
            int enCurso = 0;
            int maximoEnCurso = 0;
            A.CallTo(() => fakeProductoService.CalcularStockProducto(A<string>._, A<string>._, A<int?>._))
                .ReturnsLazily(async () =>
                {
                    int ahora = System.Threading.Interlocked.Increment(ref enCurso);
                    int visto;
                    while ((visto = maximoEnCurso) < ahora &&
                           System.Threading.Interlocked.CompareExchange(ref maximoEnCurso, ahora, visto) != visto)
                    {
                    }
                    await Task.Delay(30).ConfigureAwait(false);
                    _ = System.Threading.Interlocked.Decrement(ref enCurso);
                    return new ProductoDTO.StockProducto { Stock = 1 };
                });

            var resultado = await controller.GetProductosBonificables("1", 100m);

            var okResult = (OkNegotiatedContentResult<ProductosBonificablesResponse>)resultado;
            Assert.AreEqual(10, okResult.Content.Productos.Count);
            int sedes = Constantes.Sedes.ListaSedes.Count;
            Assert.IsTrue(maximoEnCurso <= 4 * sedes, $"Como mucho {4 * sedes} consultas a la vez, hubo {maximoEnCurso}");
            Assert.IsTrue(maximoEnCurso > sedes, $"Debería calcular más de un regalo a la vez, hubo {maximoEnCurso}");
        }

        private void MockStockConRetraso(string productoId, string almacen, int stock, int milisegundos)
        {
            A.CallTo(() => fakeProductoService.CalcularStockProducto(productoId, almacen, A<int?>._))
                .ReturnsLazily(async () =>
                {
                    await Task.Delay(milisegundos).ConfigureAwait(false);
                    return new ProductoDTO.StockProducto { Almacen = almacen, Stock = stock };
                });
        }

        private static Ganavision CrearGanavision(int id, string productoId, int ganavisiones)
        {
            return new Ganavision
            {
                Id = id,
                Empresa = "1  ",
                ProductoId = productoId,
                Ganavisiones = ganavisiones,
                FechaDesde = DateTime.Today.AddDays(-5),
                FechaHasta = null,
                Producto = new Producto { Número = productoId, Nombre = productoId, PVP = 1m }
            };
        }

        private void MockStock(string productoId, string almacen, int stock, int pendienteEntregar = 0)
        {
            A.CallTo(() => fakeProductoService.CalcularStockProducto(productoId, almacen, A<int?>._))
                .Returns(Task.FromResult(new ProductoDTO.StockProducto
                {
                    Almacen = almacen,
                    Stock = stock,
                    PendienteEntregar = pendienteEntregar
                }));
        }

        #endregion
    }
}
