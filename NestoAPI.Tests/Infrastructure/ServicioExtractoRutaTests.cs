using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Infraestructure.ExtractosRuta;
using NestoAPI.Models;
using NestoAPI.Tests.Helpers;
using System;
using System.Collections.Generic;
using System.Data.Entity;
using System.Data.Entity.Infrastructure;
using System.Linq;
using System.Threading.Tasks;

namespace NestoAPI.Tests.Infrastructure
{
    [TestClass]
    public class ServicioExtractoRutaTests
    {
        private NVEntities _db;
        private ServicioExtractoRuta _servicio;

        [TestInitialize]
        public void Setup()
        {
            _db = A.Fake<NVEntities>();
            _servicio = new ServicioExtractoRuta(_db);
        }

        [TestMethod]
        public async Task InsertarDesdeFactura_ConEfectoValido_InsertaExtractoRutaConImportePendiente()
        {
            // Arrange
            var pedido = CrearPedidoPrueba();
            string numeroFactura = "FV123";
            string usuario = "testuser";
            var fechaVto = DateTime.Now.AddDays(30);

            // Creamos el efecto (TipoApunte = "2", Efecto = "1") que es el que debe usarse
            var extractoEfecto = new ExtractoCliente
            {
                Empresa = pedido.Empresa,
                Nº_Orden = 12345,
                Número = pedido.Nº_Cliente,
                Contacto = pedido.Contacto,
                Nº_Documento = numeroFactura,
                TipoApunte = "2", // Cartera (efecto)
                Efecto = "1",     // Primer efecto
                Fecha = DateTime.Now,
                Importe = 100m,
                ImportePdte = 0m, // En ExtractoCliente puede ser 0, pero en ExtractoRuta será igual a Importe
                Delegación = "ALG",
                FormaVenta = "TEL",
                Vendedor = "JE ",
                FechaVto = fechaVto,
                FormaPago = "EFC"
            };

            var mockExtractosCliente = A.Fake<DbSet<ExtractoCliente>>(opt => opt.Implements<IQueryable<ExtractoCliente>>().Implements<IDbAsyncEnumerable<ExtractoCliente>>());
            A.CallTo(() => _db.ExtractosCliente).Returns(mockExtractosCliente);
            ConfigurarDbSetFalso(mockExtractosCliente, new List<ExtractoCliente> { extractoEfecto });

            var mockExtractoRutas = A.Fake<DbSet<ExtractoRuta>>(opt => opt.Implements<IQueryable<ExtractoRuta>>().Implements<IDbAsyncEnumerable<ExtractoRuta>>());
            A.CallTo(() => _db.ExtractoRutas).Returns(mockExtractoRutas);

            // Act
            await _servicio.InsertarDesdeFactura(pedido, numeroFactura, usuario, autoSave: true);

            // Assert
            A.CallTo(() => mockExtractoRutas.Add(A<ExtractoRuta>.That.Matches(e =>
                e.Empresa == pedido.Empresa &&
                e.Número == pedido.Nº_Cliente &&
                e.Contacto == pedido.Contacto &&
                e.Nº_Documento == numeroFactura.PadRight(10) &&
                e.Efecto == "1" &&
                e.Concepto == pedido.Comentarios &&
                e.Importe == 100m &&
                e.ImportePdte == 100m && // ImportePdte = Importe del efecto
                e.FechaVto == fechaVto &&
                e.TipoRuta == "P"
            ))).MustHaveHappenedOnceExactly();

            A.CallTo(() => _db.SaveChangesAsync()).MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public async Task InsertarDesdeFactura_ComentarioLargo_ElConceptoCabeEn50()
        {
            // ExtractoRuta.Concepto es char(50) y los comentarios del pedido no tienen límite: EF no
            // dejaba guardar (visto en ELMAH el 02/10/26 con las notas de entrega de #542).
            var pedido = CrearPedidoPrueba();
            pedido.Comentarios = "Cerrado de 14h a 16:30h\r\nLlamar antes de ir, el timbre no funciona y hay que avisar al encargado";
            var mockExtractosCliente = A.Fake<DbSet<ExtractoCliente>>(opt => opt.Implements<IQueryable<ExtractoCliente>>().Implements<IDbAsyncEnumerable<ExtractoCliente>>());
            A.CallTo(() => _db.ExtractosCliente).Returns(mockExtractosCliente);
            ConfigurarDbSetFalso(mockExtractosCliente, new List<ExtractoCliente>
            {
                new ExtractoCliente { Empresa = pedido.Empresa, Nº_Orden = 1, Número = pedido.Nº_Cliente, Contacto = pedido.Contacto,
                    Nº_Documento = "FV123", TipoApunte = "2", Efecto = "1", Fecha = DateTime.Now, Importe = 100m, FormaPago = "EFC" }
            });
            var mockExtractoRutas = A.Fake<DbSet<ExtractoRuta>>(opt => opt.Implements<IQueryable<ExtractoRuta>>().Implements<IDbAsyncEnumerable<ExtractoRuta>>());
            A.CallTo(() => _db.ExtractoRutas).Returns(mockExtractoRutas);
            ExtractoRuta insertado = null;
            A.CallTo(() => mockExtractoRutas.Add(A<ExtractoRuta>._)).Invokes((ExtractoRuta e) => insertado = e);

            await _servicio.InsertarDesdeFactura(pedido, "FV123", "testuser", autoSave: true);

            Assert.IsNotNull(insertado);
            Assert.IsTrue(insertado.Concepto.Length <= 50, $"Concepto de {insertado.Concepto.Length} caracteres");
            StringAssert.StartsWith(insertado.Concepto, "Cerrado de 14h a 16:30h Llamar antes");
        }

        [TestMethod]
        public async Task InsertarDesdeFactura_ConAutoSaveFalse_NoGuardaCambios()
        {
            // Arrange
            var pedido = CrearPedidoPrueba();
            string numeroFactura = "FV123";
            string usuario = "testuser";

            var extractoEfecto = new ExtractoCliente
            {
                Empresa = pedido.Empresa,
                Nº_Orden = 12345,
                Número = pedido.Nº_Cliente,
                Contacto = pedido.Contacto,
                Nº_Documento = numeroFactura,
                TipoApunte = "2", // Cartera (efecto)
                Efecto = "1",     // Primer efecto
                Fecha = DateTime.Now,
                Importe = 50m
            };

            var mockExtractosCliente = A.Fake<DbSet<ExtractoCliente>>(opt => opt.Implements<IQueryable<ExtractoCliente>>().Implements<IDbAsyncEnumerable<ExtractoCliente>>());
            A.CallTo(() => _db.ExtractosCliente).Returns(mockExtractosCliente);
            ConfigurarDbSetFalso(mockExtractosCliente, new List<ExtractoCliente> { extractoEfecto });

            var mockExtractoRutas = A.Fake<DbSet<ExtractoRuta>>(opt => opt.Implements<IQueryable<ExtractoRuta>>().Implements<IDbAsyncEnumerable<ExtractoRuta>>());
            A.CallTo(() => _db.ExtractoRutas).Returns(mockExtractoRutas);

            // Act
            await _servicio.InsertarDesdeFactura(pedido, numeroFactura, usuario, autoSave: false);

            // Assert
            A.CallTo(() => mockExtractoRutas.Add(A<ExtractoRuta>._)).MustHaveHappenedOnceExactly();
            A.CallTo(() => _db.SaveChangesAsync()).MustNotHaveHappened();
        }

        [TestMethod]
        [ExpectedException(typeof(InvalidOperationException))]
        public async Task InsertarDesdeFactura_SinEfectoEnExtractoCliente_LanzaExcepcion()
        {
            // Arrange
            var pedido = CrearPedidoPrueba();
            string numeroFactura = "FV123";
            string usuario = "testuser";

            var mockExtractosCliente = A.Fake<DbSet<ExtractoCliente>>(opt => opt.Implements<IQueryable<ExtractoCliente>>().Implements<IDbAsyncEnumerable<ExtractoCliente>>());
            A.CallTo(() => _db.ExtractosCliente).Returns(mockExtractosCliente);
            ConfigurarDbSetFalso(mockExtractosCliente, new List<ExtractoCliente>()); // Sin datos

            // Act
            await _servicio.InsertarDesdeFactura(pedido, numeroFactura, usuario);

            // Assert - Excepción esperada
        }

        [TestMethod]
        [ExpectedException(typeof(InvalidOperationException))]
        public async Task InsertarDesdeFactura_ConSoloFacturaSinEfecto_LanzaExcepcion()
        {
            // Arrange - REGRESIÓN: Antes buscábamos TipoApunte="1" (factura), ahora debe buscar TipoApunte="2" (efecto)
            var pedido = CrearPedidoPrueba();
            string numeroFactura = "FV123";
            string usuario = "testuser";

            // Solo existe el registro de factura (TipoApunte = "1"), NO el efecto
            var extractoFactura = new ExtractoCliente
            {
                Empresa = pedido.Empresa,
                Nº_Orden = 12345,
                Número = pedido.Nº_Cliente,
                Contacto = pedido.Contacto,
                Nº_Documento = numeroFactura,
                TipoApunte = "1", // Factura, NO efecto
                Efecto = null,
                Fecha = DateTime.Now,
                Importe = 100m,
                ImportePdte = 0m
            };

            var mockExtractosCliente = A.Fake<DbSet<ExtractoCliente>>(opt => opt.Implements<IQueryable<ExtractoCliente>>().Implements<IDbAsyncEnumerable<ExtractoCliente>>());
            A.CallTo(() => _db.ExtractosCliente).Returns(mockExtractosCliente);
            ConfigurarDbSetFalso(mockExtractosCliente, new List<ExtractoCliente> { extractoFactura });

            // Act - Debe lanzar excepción porque no encuentra el efecto (TipoApunte="2")
            await _servicio.InsertarDesdeFactura(pedido, numeroFactura, usuario);

            // Assert - Excepción esperada
        }

        // Regresión ELMAH 01/10/26 (Alfredo, NV2616079): una factura de 0 € (muestras, regalos) no
        // genera efecto porque no hay nada que cobrar. Lanzar aquí hacía que la facturación de rutas
        // la diera por FALLIDA y no imprimiera la factura. Sin importe no hay cobro para el repartidor.
        [TestMethod]
        public async Task InsertarDesdeFactura_FacturaDeCeroEurosSinEfecto_NoLanzaNiInserta()
        {
            var pedido = CrearPedidoPrueba();
            var extractoFactura = new ExtractoCliente
            {
                Empresa = pedido.Empresa,
                Nº_Orden = 3053429,
                Número = pedido.Nº_Cliente,
                Contacto = pedido.Contacto,
                Nº_Documento = "NV2616079",
                TipoApunte = "1",
                Fecha = DateTime.Now,
                Importe = 0m,
                ImportePdte = 0m
            };
            var mockExtractosCliente = A.Fake<DbSet<ExtractoCliente>>(opt => opt.Implements<IQueryable<ExtractoCliente>>().Implements<IDbAsyncEnumerable<ExtractoCliente>>());
            A.CallTo(() => _db.ExtractosCliente).Returns(mockExtractosCliente);
            ConfigurarDbSetFalso(mockExtractosCliente, new List<ExtractoCliente> { extractoFactura });
            var mockExtractoRutas = A.Fake<DbSet<ExtractoRuta>>(opt => opt.Implements<IQueryable<ExtractoRuta>>().Implements<IDbAsyncEnumerable<ExtractoRuta>>());
            A.CallTo(() => _db.ExtractoRutas).Returns(mockExtractoRutas);

            await _servicio.InsertarDesdeFactura(pedido, "NV2616079", "Alfredo");

            A.CallTo(() => mockExtractoRutas.Add(A<ExtractoRuta>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task InsertarDesdeFactura_ConVariosEfectos_UsaPrimerEfecto()
        {
            // Arrange - Cuando hay varios efectos, debe usar el primero (Efecto = "1")
            var pedido = CrearPedidoPrueba();
            string numeroFactura = "FV123";
            string usuario = "testuser";
            var fechaVtoPrimerEfecto = new DateTime(2025, 12, 1);
            var fechaVtoSegundoEfecto = new DateTime(2025, 12, 31);

            var extractos = new List<ExtractoCliente>
            {
                // Primer efecto - este debe usarse
                new ExtractoCliente
                {
                    Empresa = pedido.Empresa,
                    Nº_Orden = 12345,
                    Número = pedido.Nº_Cliente,
                    Contacto = pedido.Contacto,
                    Nº_Documento = numeroFactura,
                    TipoApunte = "2",
                    Efecto = "1",
                    Fecha = DateTime.Now,
                    Importe = 50m,
                    FechaVto = fechaVtoPrimerEfecto
                },
                // Segundo efecto - NO debe usarse
                new ExtractoCliente
                {
                    Empresa = pedido.Empresa,
                    Nº_Orden = 12346,
                    Número = pedido.Nº_Cliente,
                    Contacto = pedido.Contacto,
                    Nº_Documento = numeroFactura,
                    TipoApunte = "2",
                    Efecto = "2",
                    Fecha = DateTime.Now,
                    Importe = 50m,
                    FechaVto = fechaVtoSegundoEfecto
                }
            };

            var mockExtractosCliente = A.Fake<DbSet<ExtractoCliente>>(opt => opt.Implements<IQueryable<ExtractoCliente>>().Implements<IDbAsyncEnumerable<ExtractoCliente>>());
            A.CallTo(() => _db.ExtractosCliente).Returns(mockExtractosCliente);
            ConfigurarDbSetFalso(mockExtractosCliente, extractos);

            var mockExtractoRutas = A.Fake<DbSet<ExtractoRuta>>(opt => opt.Implements<IQueryable<ExtractoRuta>>().Implements<IDbAsyncEnumerable<ExtractoRuta>>());
            A.CallTo(() => _db.ExtractoRutas).Returns(mockExtractoRutas);

            // Act
            await _servicio.InsertarDesdeFactura(pedido, numeroFactura, usuario, autoSave: true);

            // Assert - Debe usar el primer efecto con Importe=50 y FechaVto del primer efecto
            A.CallTo(() => mockExtractoRutas.Add(A<ExtractoRuta>.That.Matches(e =>
                e.Efecto == "1" &&
                e.Importe == 50m &&
                e.ImportePdte == 50m &&
                e.FechaVto == fechaVtoPrimerEfecto
            ))).MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public async Task InsertarDesdeFactura_ConEmpresaTraspasada_UsaEmpresaDelPedido()
        {
            // Arrange - REGRESIÓN: Después del traspaso, el pedido tiene Empresa="3"
            // y el ExtractoCliente también debe estar en Empresa="3"
            var pedido = CrearPedidoPrueba();
            pedido.Empresa = "3  "; // Empresa después del traspaso
            string numeroFactura = "GB2501944";
            string usuario = "testuser";

            var extractoEfecto = new ExtractoCliente
            {
                Empresa = "3  ", // Debe coincidir con la empresa del pedido
                Nº_Orden = 2963056,
                Número = pedido.Nº_Cliente,
                Contacto = pedido.Contacto,
                Nº_Documento = numeroFactura,
                TipoApunte = "2",
                Efecto = "1",
                Fecha = DateTime.Now,
                Importe = 50m,
                FechaVto = new DateTime(2025, 11, 25)
            };

            var mockExtractosCliente = A.Fake<DbSet<ExtractoCliente>>(opt => opt.Implements<IQueryable<ExtractoCliente>>().Implements<IDbAsyncEnumerable<ExtractoCliente>>());
            A.CallTo(() => _db.ExtractosCliente).Returns(mockExtractosCliente);
            ConfigurarDbSetFalso(mockExtractosCliente, new List<ExtractoCliente> { extractoEfecto });

            var mockExtractoRutas = A.Fake<DbSet<ExtractoRuta>>(opt => opt.Implements<IQueryable<ExtractoRuta>>().Implements<IDbAsyncEnumerable<ExtractoRuta>>());
            A.CallTo(() => _db.ExtractoRutas).Returns(mockExtractoRutas);

            // Act
            await _servicio.InsertarDesdeFactura(pedido, numeroFactura, usuario, autoSave: true);

            // Assert - El ExtractoRuta debe tener Empresa="3"
            A.CallTo(() => mockExtractoRutas.Add(A<ExtractoRuta>.That.Matches(e =>
                e.Empresa == "3  " &&
                e.Importe == 50m &&
                e.ImportePdte == 50m
            ))).MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public async Task InsertarDesdeFactura_ImportePdteEsIgualAImporte()
        {
            // Arrange - REGRESIÓN CRÍTICA: ImportePdte debe ser igual a Importe del efecto
            // Este era el bug original: ImportePdte se copiaba del ExtractoCliente donde era 0
            var pedido = CrearPedidoPrueba();
            string numeroFactura = "FV123";
            string usuario = "testuser";

            var extractoEfecto = new ExtractoCliente
            {
                Empresa = pedido.Empresa,
                Nº_Orden = 12345,
                Número = pedido.Nº_Cliente,
                Contacto = pedido.Contacto,
                Nº_Documento = numeroFactura,
                TipoApunte = "2",
                Efecto = "1",
                Fecha = DateTime.Now,
                Importe = 150.75m,
                ImportePdte = 0m, // En ExtractoCliente es 0, pero en ExtractoRuta debe ser = Importe
                FechaVto = DateTime.Now.AddDays(30)
            };

            var mockExtractosCliente = A.Fake<DbSet<ExtractoCliente>>(opt => opt.Implements<IQueryable<ExtractoCliente>>().Implements<IDbAsyncEnumerable<ExtractoCliente>>());
            A.CallTo(() => _db.ExtractosCliente).Returns(mockExtractosCliente);
            ConfigurarDbSetFalso(mockExtractosCliente, new List<ExtractoCliente> { extractoEfecto });

            var mockExtractoRutas = A.Fake<DbSet<ExtractoRuta>>(opt => opt.Implements<IQueryable<ExtractoRuta>>().Implements<IDbAsyncEnumerable<ExtractoRuta>>());
            A.CallTo(() => _db.ExtractoRutas).Returns(mockExtractoRutas);

            // Act
            await _servicio.InsertarDesdeFactura(pedido, numeroFactura, usuario, autoSave: true);

            // Assert - ImportePdte DEBE ser igual a Importe (150.75), NO 0
            A.CallTo(() => mockExtractoRutas.Add(A<ExtractoRuta>.That.Matches(e =>
                e.Importe == 150.75m &&
                e.ImportePdte == 150.75m // Este era el bug: antes era 0
            ))).MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public async Task InsertarDesdeFactura_EfectoSeCopiaCorrectamente()
        {
            // Arrange - REGRESIÓN: El campo Efecto debe copiarse del ExtractoCliente
            // Antes se copiaba de TipoApunte="1" donde Efecto=NULL
            var pedido = CrearPedidoPrueba();
            string numeroFactura = "FV123";
            string usuario = "testuser";

            var extractoEfecto = new ExtractoCliente
            {
                Empresa = pedido.Empresa,
                Nº_Orden = 12345,
                Número = pedido.Nº_Cliente,
                Contacto = pedido.Contacto,
                Nº_Documento = numeroFactura,
                TipoApunte = "2",
                Efecto = "1", // Este valor debe copiarse
                Fecha = DateTime.Now,
                Importe = 100m
            };

            var mockExtractosCliente = A.Fake<DbSet<ExtractoCliente>>(opt => opt.Implements<IQueryable<ExtractoCliente>>().Implements<IDbAsyncEnumerable<ExtractoCliente>>());
            A.CallTo(() => _db.ExtractosCliente).Returns(mockExtractosCliente);
            ConfigurarDbSetFalso(mockExtractosCliente, new List<ExtractoCliente> { extractoEfecto });

            var mockExtractoRutas = A.Fake<DbSet<ExtractoRuta>>(opt => opt.Implements<IQueryable<ExtractoRuta>>().Implements<IDbAsyncEnumerable<ExtractoRuta>>());
            A.CallTo(() => _db.ExtractoRutas).Returns(mockExtractoRutas);

            // Act
            await _servicio.InsertarDesdeFactura(pedido, numeroFactura, usuario, autoSave: true);

            // Assert - Efecto debe ser "1", NO null
            A.CallTo(() => mockExtractoRutas.Add(A<ExtractoRuta>.That.Matches(e =>
                e.Efecto == "1" // Este era el bug: antes era NULL
            ))).MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public async Task InsertarDesdeFactura_FechaVtoSeCopiaDelEfecto()
        {
            // Arrange - REGRESIÓN: FechaVto debe ser la del efecto, no la de la factura
            // La factura (TipoApunte="1") tiene FechaVto=2001-01-01 (incorrecta)
            // El efecto (TipoApunte="2") tiene la fecha correcta de vencimiento
            var pedido = CrearPedidoPrueba();
            string numeroFactura = "FV123";
            string usuario = "testuser";
            var fechaVtoCorrecta = new DateTime(2025, 12, 15);

            var extractoEfecto = new ExtractoCliente
            {
                Empresa = pedido.Empresa,
                Nº_Orden = 12345,
                Número = pedido.Nº_Cliente,
                Contacto = pedido.Contacto,
                Nº_Documento = numeroFactura,
                TipoApunte = "2",
                Efecto = "1",
                Fecha = DateTime.Now,
                Importe = 100m,
                FechaVto = fechaVtoCorrecta // Esta es la fecha correcta de vencimiento
            };

            var mockExtractosCliente = A.Fake<DbSet<ExtractoCliente>>(opt => opt.Implements<IQueryable<ExtractoCliente>>().Implements<IDbAsyncEnumerable<ExtractoCliente>>());
            A.CallTo(() => _db.ExtractosCliente).Returns(mockExtractosCliente);
            ConfigurarDbSetFalso(mockExtractosCliente, new List<ExtractoCliente> { extractoEfecto });

            var mockExtractoRutas = A.Fake<DbSet<ExtractoRuta>>(opt => opt.Implements<IQueryable<ExtractoRuta>>().Implements<IDbAsyncEnumerable<ExtractoRuta>>());
            A.CallTo(() => _db.ExtractoRutas).Returns(mockExtractoRutas);

            // Act
            await _servicio.InsertarDesdeFactura(pedido, numeroFactura, usuario, autoSave: true);

            // Assert - FechaVto debe ser 2025-12-15, NO 2001-01-01
            A.CallTo(() => mockExtractoRutas.Add(A<ExtractoRuta>.That.Matches(e =>
                e.FechaVto == fechaVtoCorrecta
            ))).MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public async Task InsertarDesdeAlbaran_ConAlbaranValido_InsertaExtractoRutaConOrdenNegativo()
        {
            // Arrange
            var pedido = CrearPedidoPrueba();
            pedido.LinPedidoVtas = new List<LinPedidoVta>
            {
                new LinPedidoVta
                {
                    Nº_Orden = 1,
                    Delegación = "ALG",
                    Forma_Venta = "TEL"
                }
            };

            int numeroAlbaran = 5001;
            string usuario = "testuser";

            var cliente = new Cliente
            {
                Empresa = pedido.Empresa,
                Nº_Cliente = pedido.Nº_Cliente,
                Contacto = pedido.Contacto,
                CodPostal = "28001"
            };

            A.CallTo(() => _db.Clientes.FindAsync(pedido.Empresa, pedido.Nº_Cliente, pedido.Contacto))
                .Returns(Task.FromResult(cliente));

            // ExtractoRuta existente con Nº_Orden mínimo = -100.
            // Issue #313: la Empresa va SIN espacios porque el servicio filtra por
            // `e.Empresa == pedido.Empresa.Trim()`. En SQL Server la comparación de char() ignora
            // los espacios finales y "1  " casaría igual, pero el doble de DbSet resuelve el LINQ
            // en memoria, donde la comparación es ordinal y "1  " != "1": con el valor rellenado
            // el Where no devolvía nada, MinAsync daba null y el orden salía -1 en vez de -101.
            var extractosRutaExistentes = new List<ExtractoRuta>
            {
                new ExtractoRuta { Empresa = pedido.Empresa.Trim(), Nº_Orden = -100 },
                new ExtractoRuta { Empresa = pedido.Empresa.Trim(), Nº_Orden = -50 }
            };

            var mockExtractoRutas = A.Fake<DbSet<ExtractoRuta>>(opt => opt.Implements<IQueryable<ExtractoRuta>>().Implements<IDbAsyncEnumerable<ExtractoRuta>>());
            A.CallTo(() => _db.ExtractoRutas).Returns(mockExtractoRutas);
            ConfigurarDbSetFalso(mockExtractoRutas, extractosRutaExistentes);

            // Act
            await _servicio.InsertarDesdeAlbaran(pedido, numeroAlbaran, usuario, autoSave: true);

            // Assert
            A.CallTo(() => mockExtractoRutas.Add(A<ExtractoRuta>.That.Matches(e =>
                e.Empresa == pedido.Empresa &&
                e.Nº_Orden == -101 && // MIN (-100) - 1
                e.Número == pedido.Nº_Cliente &&
                e.Contacto == pedido.Contacto &&
                e.Nº_Documento == numeroAlbaran.ToString().PadLeft(10) &&
                e.Importe == 0 &&
                e.ImportePdte == 0 &&
                e.TipoRuta == "P"
            ))).MustHaveHappenedOnceExactly();

            A.CallTo(() => _db.SaveChangesAsync()).MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public async Task InsertarDesdeAlbaran_SinExtractoRutasPrevios_UsaOrdenMenosUno()
        {
            // Arrange
            var pedido = CrearPedidoPrueba();
            pedido.LinPedidoVtas = new List<LinPedidoVta>
            {
                new LinPedidoVta { Nº_Orden = 1, Delegación = "ALG", Forma_Venta = "TEL" }
            };

            int numeroAlbaran = 5001;
            string usuario = "testuser";

            var cliente = new Cliente
            {
                Empresa = pedido.Empresa,
                Nº_Cliente = pedido.Nº_Cliente,
                Contacto = pedido.Contacto
            };

            A.CallTo(() => _db.Clientes.FindAsync(pedido.Empresa, pedido.Nº_Cliente, pedido.Contacto))
                .Returns(Task.FromResult(cliente));

            var mockExtractoRutas = A.Fake<DbSet<ExtractoRuta>>(opt => opt.Implements<IQueryable<ExtractoRuta>>().Implements<IDbAsyncEnumerable<ExtractoRuta>>());
            A.CallTo(() => _db.ExtractoRutas).Returns(mockExtractoRutas);
            ConfigurarDbSetFalso(mockExtractoRutas, new List<ExtractoRuta>()); // Sin datos

            // Act
            await _servicio.InsertarDesdeAlbaran(pedido, numeroAlbaran, usuario, autoSave: true);

            // Assert
            A.CallTo(() => mockExtractoRutas.Add(A<ExtractoRuta>.That.Matches(e =>
                e.Nº_Orden == -1 // Primera vez, usa -1
            ))).MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        [ExpectedException(typeof(InvalidOperationException))]
        public async Task InsertarDesdeAlbaran_SinLineasPedido_LanzaExcepcion()
        {
            // Arrange
            var pedido = CrearPedidoPrueba();
            pedido.LinPedidoVtas = new List<LinPedidoVta>(); // Sin líneas

            int numeroAlbaran = 5001;
            string usuario = "testuser";

            var cliente = new Cliente();
            A.CallTo(() => _db.Clientes.FindAsync(pedido.Empresa, pedido.Nº_Cliente, pedido.Contacto))
                .Returns(Task.FromResult(cliente));

            var mockExtractoRutas = A.Fake<DbSet<ExtractoRuta>>(opt => opt.Implements<IQueryable<ExtractoRuta>>().Implements<IDbAsyncEnumerable<ExtractoRuta>>());
            A.CallTo(() => _db.ExtractoRutas).Returns(mockExtractoRutas);
            ConfigurarDbSetFalso(mockExtractoRutas, new List<ExtractoRuta>());

            // Act
            await _servicio.InsertarDesdeAlbaran(pedido, numeroAlbaran, usuario);

            // Assert - Excepción esperada
        }

        private CabPedidoVta CrearPedidoPrueba()
        {
            return new CabPedidoVta
            {
                Empresa = "1  ",
                Número = 123456,
                Nº_Cliente = "1001      ",
                Contacto = "0  ",
                Comentarios = "Pedido de prueba",
                Vendedor = "JE ",
                Forma_Pago = "EFC",
                Ruta = "AT "
            };
        }

        // Issue #313: el servicio consulta con operadores ASÍNCRONOS de EF (FirstOrDefaultAsync…),
        // y para eso el doble de DbSet tiene que exponer un provider que implemente
        // IDbAsyncQueryProvider; con solo el provider de LINQ to Objects, EF lanza
        // "The provider for the source IQueryable doesn't implement IDbAsyncQueryProvider".
        // Se reutilizan los helpers de NestoAPI.Tests\Helpers (mismo patrón que ConfigurarFakeDbSet
        // en AgenciasTarifasControllerTests).
        private void ConfigurarDbSetFalso<T>(DbSet<T> mockSet, List<T> data) where T : class
        {
            var queryable = data.AsQueryable();
            A.CallTo(() => ((IDbAsyncEnumerable<T>)mockSet).GetAsyncEnumerator())
                .Returns(new TestDbAsyncEnumerator<T>(queryable.GetEnumerator()));
            A.CallTo(() => ((IQueryable<T>)mockSet).Provider).Returns(new TestDbAsyncQueryProvider<T>(queryable.Provider));
            A.CallTo(() => ((IQueryable<T>)mockSet).Expression).Returns(queryable.Expression);
            A.CallTo(() => ((IQueryable<T>)mockSet).ElementType).Returns(queryable.ElementType);
            A.CallTo(() => ((IQueryable<T>)mockSet).GetEnumerator()).Returns(queryable.GetEnumerator());
        }

        /// <summary>
        /// BUG #Error1: Cuando un pedido de empresa '1' se factura en empresa '3' (por traspaso),
        /// el método InsertarDesdeFactura busca el efecto en empresa '1' (del pedido) en lugar de
        /// empresa '3' (de la factura), y no lo encuentra.
        ///
        /// Caso real: Pedido 903336, cliente 2077, factura GB2502038
        /// - Pedido original: empresa '1'
        /// - Factura creada: empresa '3' (serie GB = empresa espejo)
        /// - El efecto en ExtractoCliente está en empresa '3'
        /// - El código busca en empresa '1' y no lo encuentra
        /// </summary>
        [TestMethod]
        public async Task InsertarDesdeFactura_CuandoPedidoEmpresa1YFacturaEnEmpresa3_DebeBuscarEnEmpresaDeLaFactura()
        {
            // Arrange
            // El pedido original es de empresa '1'
            var pedido = CrearPedidoPrueba();
            pedido.Empresa = "1  ";
            pedido.Nº_Cliente = "2077      ";
            pedido.Contacto = "0  ";

            // Pero la factura se creó en empresa '3' (serie GB = empresa espejo)
            string numeroFactura = "GB2502038";
            string empresaFactura = "3  "; // La empresa donde realmente se creó la factura
            string usuario = "testuser";

            // El efecto existe en empresa '3', NO en empresa '1'
            var extractoEfecto = new ExtractoCliente
            {
                Empresa = "3  ", // El efecto está en empresa 3
                Nº_Orden = 2966021,
                Número = pedido.Nº_Cliente,
                Contacto = pedido.Contacto,
                Nº_Documento = numeroFactura,
                TipoApunte = "2", // Cartera
                Efecto = "1",
                Fecha = DateTime.Now,
                Importe = 196.66m,
                FechaVto = DateTime.Now
            };

            var mockExtractosCliente = A.Fake<DbSet<ExtractoCliente>>(opt => opt.Implements<IQueryable<ExtractoCliente>>().Implements<IDbAsyncEnumerable<ExtractoCliente>>());
            A.CallTo(() => _db.ExtractosCliente).Returns(mockExtractosCliente);
            ConfigurarDbSetFalso(mockExtractosCliente, new List<ExtractoCliente> { extractoEfecto });

            var mockExtractoRutas = A.Fake<DbSet<ExtractoRuta>>(opt => opt.Implements<IQueryable<ExtractoRuta>>().Implements<IDbAsyncEnumerable<ExtractoRuta>>());
            A.CallTo(() => _db.ExtractoRutas).Returns(mockExtractoRutas);

            // Act - Con el parámetro empresaFactura, debe buscar en empresa '3' y encontrar el efecto
            await _servicio.InsertarDesdeFactura(pedido, numeroFactura, usuario, empresaFactura, autoSave: true);

            // Assert - Debe haber insertado el ExtractoRuta correctamente
            A.CallTo(() => mockExtractoRutas.Add(A<ExtractoRuta>.That.Matches(e =>
                e.Empresa == empresaFactura && // El ExtractoRuta debe ser de empresa '3'
                e.Número == pedido.Nº_Cliente &&
                e.Importe == 196.66m
            ))).MustHaveHappenedOnceExactly();
        }

        private static ExtractoCliente ApunteGB2601898(string contacto, string tipoApunte, string efecto, int orden, decimal importe)
            => new ExtractoCliente
            {
                Empresa = "3  ",
                Nº_Orden = orden,
                Número = "5825      ",
                Contacto = contacto,
                Nº_Documento = "GB2601898",
                TipoApunte = tipoApunte,
                Efecto = efecto,
                Fecha = new DateTime(2026, 11, 30),
                Importe = importe,
                FechaVto = new DateTime(2026, 11, 30),
                FormaPago = "EFC"
            };

        private static CabPedidoVta Pedido931932() => new CabPedidoVta
        {
            Empresa = "1  ",
            Número = 931932,
            Nº_Cliente = "5825      ",
            Contacto = "15 ",
            Comentarios = "",
            Ruta = "AT "
        };

        // ELMAH 30/11/26 (Facturar rutas): pedido 931932 del cliente 5825 contacto 15, factura GB2601898 traspasada a la empresa 3.
        // La factura (TipoApunte 1) y su apunte 0 estaban en el contacto 15, pero el EFECTO (TipoApunte 2, Efecto 1, 51,64 €) en el
        // contacto 0: «No se encontró el efecto en ExtractoCliente…», la factura quedó sin ExtractoRuta ni impresión.
        [TestMethod]
        public async Task InsertarDesdeFactura_Caso931932_EfectoEnOtroContacto_LoEncuentraYLaFilaLlevaElContactoDelPedido()
        {
            var pedido = Pedido931932();
            var mockExtractosCliente = A.Fake<DbSet<ExtractoCliente>>(opt => opt.Implements<IQueryable<ExtractoCliente>>().Implements<IDbAsyncEnumerable<ExtractoCliente>>());
            A.CallTo(() => _db.ExtractosCliente).Returns(mockExtractosCliente);
            ConfigurarDbSetFalso(mockExtractosCliente, new List<ExtractoCliente>
            {
                ApunteGB2601898("15 ", "0", null, 4100001, 0m),
                ApunteGB2601898("15 ", "1", null, 4100002, 51.64m),
                ApunteGB2601898("0  ", "2", "1", 4100003, 51.64m)
            });
            var mockExtractoRutas = A.Fake<DbSet<ExtractoRuta>>(opt => opt.Implements<IQueryable<ExtractoRuta>>().Implements<IDbAsyncEnumerable<ExtractoRuta>>());
            A.CallTo(() => _db.ExtractoRutas).Returns(mockExtractoRutas);
            ExtractoRuta insertado = null;
            A.CallTo(() => mockExtractoRutas.Add(A<ExtractoRuta>._)).Invokes((ExtractoRuta e) => insertado = e);

            await _servicio.InsertarDesdeFactura(pedido, "GB2601898", "Alfredo", "3  ", autoSave: true);

            Assert.IsNotNull(insertado, "Debe insertar la fila de ExtractoRuta");
            Assert.AreEqual("3  ", insertado.Empresa);
            Assert.AreEqual(4100003, insertado.Nº_Orden, "El Nº de orden del efecto");
            Assert.AreEqual("5825      ", insertado.Número);
            Assert.AreEqual("15 ", insertado.Contacto, "El contacto del pedido, no el del efecto");
            Assert.AreEqual(51.64m, insertado.Importe);
            Assert.AreEqual(51.64m, insertado.ImportePdte);
            A.CallTo(() => _db.SaveChangesAsync()).MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public async Task InsertarDesdeFactura_EfectoEnElContactoDelPedidoYEnOtro_ManaElDelPedido()
        {
            var pedido = Pedido931932();
            var mockExtractosCliente = A.Fake<DbSet<ExtractoCliente>>(opt => opt.Implements<IQueryable<ExtractoCliente>>().Implements<IDbAsyncEnumerable<ExtractoCliente>>());
            A.CallTo(() => _db.ExtractosCliente).Returns(mockExtractosCliente);
            ConfigurarDbSetFalso(mockExtractosCliente, new List<ExtractoCliente>
            {
                ApunteGB2601898("0  ", "2", "1", 4100001, 10m),
                ApunteGB2601898("15 ", "2", "1", 4100005, 51.64m)
            });
            var mockExtractoRutas = A.Fake<DbSet<ExtractoRuta>>(opt => opt.Implements<IQueryable<ExtractoRuta>>().Implements<IDbAsyncEnumerable<ExtractoRuta>>());
            A.CallTo(() => _db.ExtractoRutas).Returns(mockExtractoRutas);
            ExtractoRuta insertado = null;
            A.CallTo(() => mockExtractoRutas.Add(A<ExtractoRuta>._)).Invokes((ExtractoRuta e) => insertado = e);

            await _servicio.InsertarDesdeFactura(pedido, "GB2601898", "Alfredo", "3  ", autoSave: true);

            Assert.AreEqual(4100005, insertado.Nº_Orden);
            Assert.AreEqual(51.64m, insertado.Importe);
        }

        [TestMethod]
        public async Task InsertarDesdeFactura_FacturaDeCeroEurosEnOtroContactoSinEfecto_NoLanzaNiInserta()
        {
            var pedido = Pedido931932();
            var mockExtractosCliente = A.Fake<DbSet<ExtractoCliente>>(opt => opt.Implements<IQueryable<ExtractoCliente>>().Implements<IDbAsyncEnumerable<ExtractoCliente>>());
            A.CallTo(() => _db.ExtractosCliente).Returns(mockExtractosCliente);
            ConfigurarDbSetFalso(mockExtractosCliente, new List<ExtractoCliente> { ApunteGB2601898("0  ", "1", null, 4100002, 0m) });
            var mockExtractoRutas = A.Fake<DbSet<ExtractoRuta>>(opt => opt.Implements<IQueryable<ExtractoRuta>>().Implements<IDbAsyncEnumerable<ExtractoRuta>>());
            A.CallTo(() => _db.ExtractoRutas).Returns(mockExtractoRutas);

            await _servicio.InsertarDesdeFactura(pedido, "GB2601898", "Alfredo", "3  ");

            A.CallTo(() => mockExtractoRutas.Add(A<ExtractoRuta>._)).MustNotHaveHappened();
        }
    }
}
