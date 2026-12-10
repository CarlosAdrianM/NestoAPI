using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Infraestructure.Contadores;
using NestoAPI.Infraestructure.NotasEntrega;
using NestoAPI.Infraestructure.ExtractosProducto;
using NestoAPI.Models;
using NestoAPI.Tests.Helpers;
using System;
using System.Collections.Generic;
using System.Data.Entity;
using System.Data.Entity.Infrastructure;
using System.Data.SqlClient;
using System.Linq;
using System.Threading.Tasks;

namespace NestoAPI.Tests.Infrastructure
{
    [TestClass]
    public class ServicioNotasEntregaTests
    {
        private NVEntities db;
        private IServicioNotasEntrega servicio;
        // NestoAPI#313: DbSets falsos CON datos (los operadores de EF, incluidos los async como
        // FirstOrDefaultAsync/MinAsync, son métodos de extensión que FakeItEasy no intercepta).
        private List<ContadorGlobal> contadores;
        private List<ExtractoRuta> extractosRuta;
        private List<Ubicacion> ubicacionesBd;
        // prdExtrProducto no se puede lanzar sin BD: se registra la llamada.
        private List<(string Empresa, string Diario)> llamadasPrdExtrProducto;
        // El siguiente traspaso sale de BD (UPDATE…OUTPUT por db.Database, que no se puede falsear): numerador falso.
        private INumeradorTraspasos numerador;
        private int siguienteTraspaso;
        // NestoAPI#756: la nota de entrega también sale de BD (UPDATE…OUTPUT). El falso imita al contador: guarda el
        // último usado y devuelve el siguiente en cada llamada.
        private INumeradorNotasEntrega numeradorNotas;
        private int ultimaNotaEntrega;
        // Incidencia 1629
        private IServicioExtractoProducto extractos;
        private List<int> traspasosContabilizados;
        private IAmbitoTransaccionNota ambito;
        private IBdNotaEntrega bd;

        [TestInitialize]
        public void Setup()
        {
            db = A.Fake<NVEntities>();
            contadores = new List<ContadorGlobal> { new ContadorGlobal { NotaEntrega = 1000, TraspasoAlmacén = 5000 } };
            extractosRuta = new List<ExtractoRuta>();
            ubicacionesBd = new List<Ubicacion>();
            llamadasPrdExtrProducto = new List<(string, string)>();
            A.CallTo(() => db.ContadoresGlobales).Returns(DbSetCon(contadores));
            A.CallTo(() => db.ExtractoRutas).Returns(DbSetCon(extractosRuta));
            A.CallTo(() => db.Ubicaciones).Returns(DbSetCon(ubicacionesBd));
            // El servicio de extractos de verdad añade las líneas; solo el procedimiento se registra en vez de lanzarlo
            var extractos = A.Fake<IServicioExtractoProducto>();
            A.CallTo(() => extractos.CrearLineas(A<NVEntities>.Ignored, A<List<PreExtrProducto>>.Ignored))
                .ReturnsLazily((NVEntities d, List<PreExtrProducto> l) => new ServicioExtractoProducto().CrearLineas(d, l));
            A.CallTo(() => extractos.ContabilizarDiario(A<NVEntities>.Ignored, A<string>.Ignored, A<string>.Ignored, A<string>.Ignored))
                .ReturnsLazily((NVEntities d, string empresa, string diario, string u) =>
                {
                    llamadasPrdExtrProducto.Add((empresa, diario));
                    return Task.FromResult(1);
                });
            // Incidencia 1629: la baja de stock va SOLO con las líneas del traspaso de la nota (y también se registra)
            A.CallTo(() => extractos.ContabilizarDiarioDelTraspaso(A<NVEntities>.Ignored, A<string>.Ignored, A<string>.Ignored, A<int>.Ignored, A<string>.Ignored))
                .ReturnsLazily((NVEntities d, string empresa, string diario, int traspaso, string u) =>
                {
                    llamadasPrdExtrProducto.Add((empresa, diario));
                    traspasosContabilizados.Add(traspaso);
                    return Task.FromResult(1);
                });
            this.extractos = extractos;
            traspasosContabilizados = new List<int>();
            // Incidencia 1629: la transacción de la nota y el stock (sin BD); por defecto, transacción propia y almacén sin comprobar
            ambito = A.Fake<IAmbitoTransaccionNota>();
            A.CallTo(() => ambito.EsPropia).Returns(true);
            bd = A.Fake<IBdNotaEntrega>();
            A.CallTo(() => bd.Abrir(A<NVEntities>._)).Returns(ambito);
            A.CallTo(() => bd.LeerStockSiNoAdmiteNegativo(A<NVEntities>._, A<string>._, A<string>._, A<string>._)).Returns(Task.FromResult<int?>(null));
            siguienteTraspaso = 5001;
            numerador = A.Fake<INumeradorTraspasos>();
            A.CallTo(() => numerador.Siguiente(A<NVEntities>.Ignored)).ReturnsLazily(() => Task.FromResult(siguienteTraspaso));
            ultimaNotaEntrega = 1000;
            numeradorNotas = A.Fake<INumeradorNotasEntrega>();
            A.CallTo(() => numeradorNotas.Siguiente(A<NVEntities>.Ignored)).ReturnsLazily(() => Task.FromResult(++ultimaNotaEntrega));
            servicio = new ServicioNotasEntrega(db, extractos, numerador, numeradorNotas, bd);
        }

        private static DbSet<T> DbSetCon<T>(List<T> datos) where T : class
        {
            var fake = A.Fake<DbSet<T>>(o => o.Implements<IQueryable<T>>().Implements<IDbAsyncEnumerable<T>>());
            A.CallTo(() => ((IDbAsyncEnumerable<T>)fake).GetAsyncEnumerator())
                .ReturnsLazily(() => new TestDbAsyncEnumerator<T>(datos.GetEnumerator()));
            A.CallTo(() => ((IQueryable<T>)fake).Provider).ReturnsLazily(() => new TestDbAsyncQueryProvider<T>(datos.AsQueryable().Provider));
            A.CallTo(() => ((IQueryable<T>)fake).Expression).ReturnsLazily(() => datos.AsQueryable().Expression);
            A.CallTo(() => ((IQueryable<T>)fake).ElementType).Returns(typeof(T));
            A.CallTo(() => ((IQueryable<T>)fake).GetEnumerator()).ReturnsLazily(() => datos.GetEnumerator());
            return fake;
        }

        private void UsarContador(ContadorGlobal contador)
        {
            contadores.Clear();
            contadores.Add(contador);
        }

        #region Constructor Tests

        [TestMethod]
        public void Constructor_ConDbValido_CreaInstancia()
        {
            // Arrange, Act & Assert
            Assert.IsNotNull(servicio);
        }

        [TestMethod]
        [ExpectedException(typeof(ArgumentNullException))]
        public void Constructor_ConDbNull_LanzaArgumentNullException()
        {
            // Arrange, Act & Assert
            var _ = new ServicioNotasEntrega(null);
        }

        #endregion

        #region ProcesarNotaEntrega - Líneas NO Facturadas

        [TestMethod]
        public async Task ProcesarNotaEntrega_LineasNoFacturadas_SoloCambiaEstadoSinTocarStock()
        {
            // Arrange
            var pedido = new CabPedidoVta
            {
                Empresa = "1",
                Número = 12345,
                Nº_Cliente = "1001",
                Contacto = "0",
                NotaEntrega = true,
                LinPedidoVtas = new List<LinPedidoVta>
                {
                    new LinPedidoVta
                    {
                        Nº_Orden = 1,
                        Estado = Constantes.EstadosLineaVenta.EN_CURSO,
                        YaFacturado = false, // NO facturado → NO tocar stock
                        Base_Imponible = 100m,
                        Producto = "PROD001"
                    },
                    new LinPedidoVta
                    {
                        Nº_Orden = 2,
                        Estado = Constantes.EstadosLineaVenta.EN_CURSO,
                        YaFacturado = false,
                        Base_Imponible = 50m,
                        Producto = "PROD002"
                    }
                }
            };

            // Mock del cliente para obtener el nombre
            var fakeCliente = new Cliente { Nombre = "Cliente Test" };
            A.CallTo(() => db.Clientes.Find("1", "1001", "0")).Returns(fakeCliente);

            // Act
            var resultado = await servicio.ProcesarNotaEntrega(pedido, "testuser");

            // Assert
            Assert.IsNotNull(resultado);
            Assert.AreEqual("1", resultado.Empresa);
            Assert.AreEqual(12345, resultado.NumeroPedido);
            Assert.AreEqual("1001", resultado.Cliente);
            Assert.AreEqual("0", resultado.Contacto);
            Assert.AreEqual("Cliente Test", resultado.NombreCliente);
            Assert.AreEqual(2, resultado.NumeroLineas);
            Assert.IsFalse(resultado.TeniaLineasYaFacturadas, "No debe tener líneas ya facturadas");
            Assert.AreEqual(150m, resultado.BaseImponible);

            // Verificar que las líneas cambiaron de estado
            Assert.AreEqual(Constantes.EstadosLineaVenta.NOTA_ENTREGA, pedido.LinPedidoVtas.ElementAt(0).Estado);
            Assert.AreEqual(Constantes.EstadosLineaVenta.NOTA_ENTREGA, pedido.LinPedidoVtas.ElementAt(1).Estado);

            // IMPORTANTE: Verificar que NO se insertó nada en PreExtrProducto (porque YaFacturado=false)
            // Esto se verificará revisando que no se llamó a db.PreExtrProductoes.Add()
        }

        #endregion

        [TestMethod]
        public async Task ProcesarNotaEntrega_RutaPropiaConComentarioLargo_ElConceptoDelExtractoRutaCabeEn50()
        {
            // ELMAH 02/10/26 (Alfredo, facturar rutas): la nota de entrega automática (#542) nace con
            // «NOTA DE ENTREGA: pendiente de entregar del pedido ... (albarán ...)» en los comentarios
            // y ExtractoRuta.Concepto es char(50): EF no dejaba guardar y la nota 927285 (ruta 16) no salía.
            var pedido = new CabPedidoVta
            {
                Empresa = "1",
                Número = 927285,
                Nº_Cliente = "17765",
                Contacto = "0",
                NotaEntrega = true,
                Ruta = "16",
                Comentarios = "Cerrado de 14h a 16:30h\r\nNOTA DE ENTREGA: pendiente de entregar del pedido 927053 (albarán 730100)",
                LinPedidoVtas = new List<LinPedidoVta>
                {
                    new LinPedidoVta { Nº_Orden = 1, Estado = Constantes.EstadosLineaVenta.EN_CURSO, Base_Imponible = 10m, Producto = "PROD001" }
                }
            };
            A.CallTo(() => db.Clientes.Find("1", "17765", "0")).Returns(new Cliente { Nombre = "Cliente Test" });
            ExtractoRuta insertado = null;
            var extractos = db.ExtractoRutas;
            A.CallTo(() => extractos.Add(A<ExtractoRuta>._)).Invokes((ExtractoRuta e) => insertado = e);

            await servicio.ProcesarNotaEntrega(pedido, "testuser");

            Assert.IsNotNull(insertado, "La ruta 16 es propia: tiene que apuntarse en ExtractoRuta");
            Assert.IsTrue(insertado.Concepto.Length <= 50, $"Concepto de {insertado.Concepto.Length} caracteres");
            StringAssert.StartsWith(insertado.Concepto, "Cerrado de 14h a 16:30h");
        }

        // NestoAPI#855 (remate): la nota de una recogida del VENDEDOR se procesa al llegar a Algete, sin ExtractoRuta; la del reparto, igual que siempre
        private CabPedidoVta NotaRecogidaRuta16(int numero, DateTime fechaEntrega) => new CabPedidoVta
        {
            Empresa = "1",
            Número = numero,
            Nº_Cliente = "17765",
            Contacto = "0",
            NotaEntrega = true,
            Ruta = "16",
            Comentarios = "Recoger secador",
            LinPedidoVtas = new List<LinPedidoVta>
            {
                new LinPedidoVta { Nº_Orden = 11, Estado = Constantes.EstadosLineaVenta.EN_CURSO, Base_Imponible = 0m, Texto = "Recoger secador", Fecha_Entrega = fechaEntrega },
                new LinPedidoVta { Nº_Orden = 12, Estado = Constantes.EstadosLineaVenta.EN_CURSO, Base_Imponible = 0m, Texto = "averiado", Fecha_Entrega = fechaEntrega }
            }
        };

        [TestMethod]
        public async Task ProcesarNotaRecogidaDelVendedor_PasaANotaDeEntregaConFechaDeHoy_SinExtractoRuta()
        {
            CabPedidoVta pedido = NotaRecogidaRuta16(930500, CreadorNotaEntregaPendiente.FECHA_ENTREGA_SIN_DETERMINAR);
            A.CallTo(() => db.Clientes.Find("1", "17765", "0")).Returns(new Cliente { Nombre = "Cliente Test" });
            var extractos = db.ExtractoRutas;
            bool insertado = false;
            A.CallTo(() => extractos.Add(A<ExtractoRuta>._)).Invokes(() => insertado = true);

            var resultado = await ((ServicioNotasEntrega)servicio).ProcesarNotaRecogidaDelVendedor(pedido, "Alfredo", new DateTime(2026, 11, 13, 9, 30, 0));

            Assert.AreEqual(2, resultado.NumeroLineas);
            Assert.IsTrue(pedido.LinPedidoVtas.All(l => l.Estado == Constantes.EstadosLineaVenta.NOTA_ENTREGA));
            Assert.IsTrue(pedido.LinPedidoVtas.All(l => l.Fecha_Entrega == new DateTime(2026, 11, 13)), "Ya no se queda a 31/12/2099");
            Assert.IsFalse(insertado, "No va en ninguna ruta: sin ExtractoRuta aunque el cliente sea de ruta propia");
            Assert.AreEqual(0, llamadasPrdExtrProducto.Count, "Líneas de texto: no toca stock");
        }

        [TestMethod]
        public async Task ProcesarNotaEntrega_RecogidaDelReparto_SigueIgual_ConExtractoRuta_YSinTocarLaFecha()
        {
            DateTime fecha = new DateTime(2026, 11, 12);
            CabPedidoVta pedido = NotaRecogidaRuta16(930501, fecha);
            A.CallTo(() => db.Clientes.Find("1", "17765", "0")).Returns(new Cliente { Nombre = "Cliente Test" });
            var extractos = db.ExtractoRutas;
            bool insertado = false;
            A.CallTo(() => extractos.Add(A<ExtractoRuta>._)).Invokes(() => insertado = true);

            var resultado = await servicio.ProcesarNotaEntrega(pedido, "Alfredo");

            Assert.AreEqual(2, resultado.NumeroLineas);
            Assert.IsTrue(insertado, "La ruta 16 es propia: ExtractoRuta como siempre");
            Assert.IsTrue(pedido.LinPedidoVtas.All(l => l.Fecha_Entrega == fecha));
            Assert.IsTrue(pedido.LinPedidoVtas.All(l => l.Estado == Constantes.EstadosLineaVenta.NOTA_ENTREGA));
        }

        #region ProcesarNotaEntrega - Líneas YA Facturadas

        [TestMethod]
        public async Task ProcesarNotaEntrega_LineasYaFacturadas_CambiaEstadoYDaBajaStock()
        {
            // Arrange
            var pedido = new CabPedidoVta
            {
                Empresa = "1",
                Número = 12346,
                Nº_Cliente = "1002",
                Contacto = "0",
                NotaEntrega = true,
                LinPedidoVtas = new List<LinPedidoVta>
                {
                    new LinPedidoVta
                    {
                        Nº_Orden = 1,
                        Estado = Constantes.EstadosLineaVenta.EN_CURSO,
                        YaFacturado = true, // YA facturado → DAR DE BAJA stock
                        Base_Imponible = 200m,
                        Producto = "PROD003",
                        Cantidad = 5,
                        Grupo = "GRP001",
                        Almacén = Constantes.Almacenes.ALGETE,
                        Forma_Venta = "VAR",
                        Delegación = "ALG"
                    }
                }
            };

            // Mock del cliente
            var fakeCliente = new Cliente { Nombre = "Cliente Facturado" };
            A.CallTo(() => db.Clientes.Find("1", "1002", "0")).Returns(fakeCliente);

            // Mock del DbSet de PreExtrProducto
            var fakePreExtr = A.Fake<System.Data.Entity.DbSet<PreExtrProducto>>();
            A.CallTo(() => db.PreExtrProductos).Returns(fakePreExtr);

            // Act
            var resultado = await servicio.ProcesarNotaEntrega(pedido, "testuser");

            // Assert
            Assert.IsNotNull(resultado);
            Assert.AreEqual(1, resultado.NumeroLineas);
            Assert.IsTrue(resultado.TeniaLineasYaFacturadas, "Debe tener líneas ya facturadas");
            Assert.AreEqual(200m, resultado.BaseImponible);

            // Verificar que la línea cambió de estado
            Assert.AreEqual(Constantes.EstadosLineaVenta.NOTA_ENTREGA, pedido.LinPedidoVtas.ElementAt(0).Estado);

            // Verificar que se insertó en PreExtrProducto (para dar de baja stock)
            A.CallTo(() => fakePreExtr.Add(A<PreExtrProducto>.That.Matches(p =>
                p.Empresa == "1" &&
                p.Número == "PROD003" &&
                p.Nº_Cliente == "1002" &&
                p.ContactoCliente == "0" &&
                p.Cantidad == -5 && // en negativo: da de baja el stock (ServicioNotasEntrega.DarDeBajaStock)
                p.Importe == 200m &&
                p.Almacén == Constantes.Almacenes.ALGETE &&
                p.Diario == Constantes.DiariosProducto.ENTREGA_FACTURADA &&
                p.Asiento_Automático == true &&
                p.LinPedido == 1
            ))).MustHaveHappenedOnceExactly();

            // Verificar que se guardó en la BD
            A.CallTo(() => db.SaveChangesAsync()).MustHaveHappened();
        }

        #endregion

        #region ProcesarNotaEntrega - Mezcla de Facturadas y No Facturadas

        [TestMethod]
        public async Task ProcesarNotaEntrega_MezclaFacturadoYNoFacturado_ProcesaCorrectamente()
        {
            // Arrange
            var pedido = new CabPedidoVta
            {
                Empresa = "1",
                Número = 12347,
                Nº_Cliente = "1003",
                Contacto = "0",
                NotaEntrega = true,
                LinPedidoVtas = new List<LinPedidoVta>
                {
                    new LinPedidoVta
                    {
                        Nº_Orden = 1,
                        Estado = Constantes.EstadosLineaVenta.EN_CURSO,
                        YaFacturado = false, // NO facturado
                        Base_Imponible = 100m,
                        Producto = "PROD004"
                    },
                    new LinPedidoVta
                    {
                        Nº_Orden = 2,
                        Estado = Constantes.EstadosLineaVenta.EN_CURSO,
                        YaFacturado = true, // YA facturado
                        Base_Imponible = 150m,
                        Producto = "PROD005",
                        Cantidad = 3,
                        Grupo = "GRP002",
                        Almacén = Constantes.Almacenes.REINA,
                        Forma_Venta = "VAR",
                        Delegación = "REI"
                    },
                    new LinPedidoVta
                    {
                        Nº_Orden = 3,
                        Estado = Constantes.EstadosLineaVenta.EN_CURSO,
                        YaFacturado = false, // NO facturado
                        Base_Imponible = 75m,
                        Producto = "PROD006"
                    }
                }
            };

            // Mock del cliente
            var fakeCliente = new Cliente { Nombre = "Cliente Mixto" };
            A.CallTo(() => db.Clientes.Find("1", "1003", "0")).Returns(fakeCliente);

            var fakePreExtr = A.Fake<System.Data.Entity.DbSet<PreExtrProducto>>();
            A.CallTo(() => db.PreExtrProductos).Returns(fakePreExtr);

            // Act
            var resultado = await servicio.ProcesarNotaEntrega(pedido, "testuser");

            // Assert
            Assert.IsNotNull(resultado);
            Assert.AreEqual(3, resultado.NumeroLineas);
            Assert.IsTrue(resultado.TeniaLineasYaFacturadas, "Debe detectar al menos una línea ya facturada");
            Assert.AreEqual(325m, resultado.BaseImponible);

            // Verificar que TODAS las líneas cambiaron de estado
            Assert.AreEqual(Constantes.EstadosLineaVenta.NOTA_ENTREGA, pedido.LinPedidoVtas.ElementAt(0).Estado);
            Assert.AreEqual(Constantes.EstadosLineaVenta.NOTA_ENTREGA, pedido.LinPedidoVtas.ElementAt(1).Estado);
            Assert.AreEqual(Constantes.EstadosLineaVenta.NOTA_ENTREGA, pedido.LinPedidoVtas.ElementAt(2).Estado);

            // Verificar que solo se insertó UNA entrada en PreExtrProducto (solo la línea YaFacturado=true)
            A.CallTo(() => fakePreExtr.Add(A<PreExtrProducto>.That.Matches(p =>
                p.Número == "PROD005" && // Solo PROD005 está YaFacturado
                p.Cantidad == -3 && // en negativo: da de baja el stock
                p.Importe == 150m
            ))).MustHaveHappenedOnceExactly();
        }

        #endregion

        #region ProcesarNotaEntrega - Pedido sin líneas

        [TestMethod]
        public async Task ProcesarNotaEntrega_PedidoSinLineas_RetornaNotaConCeroLineas()
        {
            // Arrange
            var pedido = new CabPedidoVta
            {
                Empresa = "1",
                Número = 12348,
                Nº_Cliente = "1004",
                Contacto = "0",
                NotaEntrega = true,
                LinPedidoVtas = new List<LinPedidoVta>()
            };

            // Mock del cliente
            var fakeCliente = new Cliente { Nombre = "Cliente Sin Líneas" };
            A.CallTo(() => db.Clientes.Find("1", "1004", "0")).Returns(fakeCliente);

            // Act
            var resultado = await servicio.ProcesarNotaEntrega(pedido, "testuser");

            // Assert
            Assert.IsNotNull(resultado);
            Assert.AreEqual(0, resultado.NumeroLineas);
            Assert.IsFalse(resultado.TeniaLineasYaFacturadas);
            Assert.AreEqual(0m, resultado.BaseImponible);
        }

        #endregion

        #region ProcesarNotaEntrega - Validaciones

        [TestMethod]
        [ExpectedException(typeof(ArgumentNullException))]
        public async Task ProcesarNotaEntrega_PedidoNull_LanzaArgumentNullException()
        {
            // Arrange, Act & Assert
            await servicio.ProcesarNotaEntrega(null, "testuser");
        }

        [TestMethod]
        [ExpectedException(typeof(ArgumentException))]
        public async Task ProcesarNotaEntrega_UsuarioNullOVacio_LanzaArgumentException()
        {
            // Arrange
            var pedido = new CabPedidoVta { NotaEntrega = true };

            // Act & Assert
            await servicio.ProcesarNotaEntrega(pedido, null);
        }

        [TestMethod]
        public async Task ProcesarNotaEntrega_SoloLineasEnCurso_ProcesaSoloEsasLineas()
        {
            // Arrange
            var pedido = new CabPedidoVta
            {
                Empresa = "1",
                Número = 12349,
                Nº_Cliente = "1005",
                Contacto = "0",
                NotaEntrega = true,
                LinPedidoVtas = new List<LinPedidoVta>
                {
                    new LinPedidoVta
                    {
                        Nº_Orden = 1,
                        Estado = Constantes.EstadosLineaVenta.EN_CURSO, // Debe procesarse
                        YaFacturado = false,
                        Base_Imponible = 100m,
                        Producto = "PROD007"
                    },
                    new LinPedidoVta
                    {
                        Nº_Orden = 2,
                        Estado = Constantes.EstadosLineaVenta.PENDIENTE, // NO debe procesarse
                        YaFacturado = false,
                        Base_Imponible = 50m,
                        Producto = "PROD008"
                    },
                    new LinPedidoVta
                    {
                        Nº_Orden = 3,
                        Estado = Constantes.EstadosLineaVenta.ALBARAN, // NO debe procesarse (ya tiene albarán)
                        YaFacturado = false,
                        Base_Imponible = 75m,
                        Producto = "PROD009"
                    }
                }
            };

            // Mock del cliente
            var fakeCliente = new Cliente { Nombre = "Cliente Multi-Estado" };
            A.CallTo(() => db.Clientes.Find("1", "1005", "0")).Returns(fakeCliente);

            // Act
            var resultado = await servicio.ProcesarNotaEntrega(pedido, "testuser");

            // Assert
            Assert.IsNotNull(resultado);
            Assert.AreEqual(1, resultado.NumeroLineas, "Solo debe procesar la línea EN_CURSO");
            Assert.AreEqual(100m, resultado.BaseImponible, "Solo debe sumar la base de la línea EN_CURSO");

            // Verificar estados
            Assert.AreEqual(Constantes.EstadosLineaVenta.NOTA_ENTREGA, pedido.LinPedidoVtas.ElementAt(0).Estado, "Línea EN_CURSO debe cambiar a NOTA_ENTREGA");
            Assert.AreEqual(Constantes.EstadosLineaVenta.PENDIENTE, pedido.LinPedidoVtas.ElementAt(1).Estado, "Línea PENDIENTE NO debe cambiar");
            Assert.AreEqual(Constantes.EstadosLineaVenta.ALBARAN, pedido.LinPedidoVtas.ElementAt(2).Estado, "Línea ALBARAN NO debe cambiar");
        }

        #endregion

        #region ProcesarNotaEntrega - Campos NºPedido y NºTraspaso

        [TestMethod]
        public async Task ProcesarNotaEntrega_LineasYaFacturadas_RellenaCampoNumeroPedido()
        {
            // Arrange
            var pedido = new CabPedidoVta
            {
                Empresa = "1",
                Número = 99999, // Este número debe aparecer en PreExtrProducto.NºPedido
                Nº_Cliente = "1006",
                Contacto = "0",
                NotaEntrega = true,
                LinPedidoVtas = new List<LinPedidoVta>
                {
                    new LinPedidoVta
                    {
                        Nº_Orden = 1,
                        Estado = Constantes.EstadosLineaVenta.EN_CURSO,
                        YaFacturado = true,
                        Base_Imponible = 100m,
                        Producto = "PROD010",
                        Cantidad = 2,
                        Grupo = "GRP001",
                        Almacén = Constantes.Almacenes.ALGETE,
                        Forma_Venta = "VAR",
                        Delegación = "ALG"
                    }
                }
            };

            var fakeCliente = new Cliente { Nombre = "Cliente Test Pedido" };
            A.CallTo(() => db.Clientes.Find("1", "1006", "0")).Returns(fakeCliente);

            var fakeContador = new ContadorGlobal { NotaEntrega = 1000, TraspasoAlmacén = 5000 };
            UsarContador(fakeContador);

            var fakePreExtr = A.Fake<System.Data.Entity.DbSet<PreExtrProducto>>();
            A.CallTo(() => db.PreExtrProductos).Returns(fakePreExtr);

            // Act
            var resultado = await servicio.ProcesarNotaEntrega(pedido, "NUEVAVISION\\Carlos");

            // Assert
            Assert.IsTrue(resultado.TeniaLineasYaFacturadas);

            // Verificar que se insertó en PreExtrProducto con NºPedido correcto
            A.CallTo(() => fakePreExtr.Add(A<PreExtrProducto>.That.Matches(p =>
                p.NºPedido == 99999 && // Campo Pedido debe tener el número del pedido
                p.Empresa == "1" &&
                p.Número == "PROD010" &&
                p.Usuario == "NUEVAVISION\\Carlos" // Usuario con dominio
            ))).MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public async Task ProcesarNotaEntrega_LineasYaFacturadas_RellenaCampoTraspaso()
        {
            // Arrange
            var pedido = new CabPedidoVta
            {
                Empresa = "1",
                Número = 88888,
                Nº_Cliente = "1007",
                Contacto = "0",
                NotaEntrega = true,
                LinPedidoVtas = new List<LinPedidoVta>
                {
                    new LinPedidoVta
                    {
                        Nº_Orden = 1,
                        Estado = Constantes.EstadosLineaVenta.EN_CURSO,
                        YaFacturado = true,
                        Base_Imponible = 150m,
                        Producto = "PROD011",
                        Cantidad = 3,
                        Grupo = "GRP002",
                        Almacén = Constantes.Almacenes.REINA,
                        Forma_Venta = "VAR",
                        Delegación = "REI"
                    }
                }
            };

            var fakeCliente = new Cliente { Nombre = "Cliente Test Traspaso" };
            A.CallTo(() => db.Clientes.Find("1", "1007", "0")).Returns(fakeCliente);

            // ContadoresGlobales.TraspasoAlmacén guarda el ÚLTIMO usado (7777): la nota lleva el siguiente (7778)
            var fakeContador = new ContadorGlobal { NotaEntrega = 1000, TraspasoAlmacén = 7777 };
            UsarContador(fakeContador);
            siguienteTraspaso = 7778;

            var fakePreExtr = A.Fake<System.Data.Entity.DbSet<PreExtrProducto>>();
            A.CallTo(() => db.PreExtrProductos).Returns(fakePreExtr);

            // Act
            var resultado = await servicio.ProcesarNotaEntrega(pedido, "NUEVAVISION\\Carlos");

            // Assert
            Assert.IsTrue(resultado.TeniaLineasYaFacturadas);

            // Regresión (05/10/26): antes llevaba el 7777, el número del traspaso ANTERIOR (nota del 29/09 con el 80829
            // de una reposición). Tiene que llevar el siguiente, el que reserva el numerador.
            A.CallTo(() => fakePreExtr.Add(A<PreExtrProducto>.That.Matches(p =>
                p.NºTraspaso == 7778 &&
                p.NºPedido == 88888 &&
                p.Número == "PROD011"
            ))).MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public async Task ProcesarNotaEntrega_LineasYaFacturadas_IncrementaContadorTraspasoAlmacen()
        {
            // Arrange
            var pedido = new CabPedidoVta
            {
                Empresa = "1",
                Número = 77777,
                Nº_Cliente = "1008",
                Contacto = "0",
                NotaEntrega = true,
                LinPedidoVtas = new List<LinPedidoVta>
                {
                    new LinPedidoVta
                    {
                        Nº_Orden = 1,
                        Estado = Constantes.EstadosLineaVenta.EN_CURSO,
                        YaFacturado = true,
                        Base_Imponible = 200m,
                        Producto = "PROD012",
                        Cantidad = 4,
                        Grupo = "GRP003",
                        Almacén = Constantes.Almacenes.ALGETE,
                        Forma_Venta = "VAR",
                        Delegación = "ALG"
                    }
                }
            };

            var fakeCliente = new Cliente { Nombre = "Cliente Test Incremento" };
            A.CallTo(() => db.Clientes.Find("1", "1008", "0")).Returns(fakeCliente);

            var fakeContador = new ContadorGlobal { NotaEntrega = 1000, TraspasoAlmacén = 5000 };
            UsarContador(fakeContador);

            var fakePreExtr = A.Fake<System.Data.Entity.DbSet<PreExtrProducto>>();
            A.CallTo(() => db.PreExtrProductos).Returns(fakePreExtr);

            // Act
            await servicio.ProcesarNotaEntrega(pedido, "NUEVAVISION\\Carlos");

            // Assert
            // El traspaso se reserva en BD con el numerador (una sola vez); la entidad no se toca, para que el
            // SaveChanges no pise el valor que ha dejado el UPDATE…OUTPUT
            A.CallTo(() => numerador.Siguiente(db)).MustHaveHappenedOnceExactly();
            Assert.AreEqual(5000, fakeContador.TraspasoAlmacén, "El contador de traspasos no se toca en la entidad");
            Assert.AreEqual(1000, fakeContador.NotaEntrega, "NestoAPI#756: el contador de notas tampoco se toca en la entidad");
        }

        #region NestoAPI#756 - Numeración de las notas de entrega

        private static CabPedidoVta PedidoNotaNoFacturada(int numero, int nOrden)
        {
            return new CabPedidoVta
            {
                Empresa = "1",
                Número = numero,
                Nº_Cliente = "1020",
                Contacto = "0",
                NotaEntrega = true,
                LinPedidoVtas = new List<LinPedidoVta>
                {
                    new LinPedidoVta
                    {
                        Nº_Orden = nOrden,
                        Estado = Constantes.EstadosLineaVenta.EN_CURSO,
                        YaFacturado = false,
                        Base_Imponible = 10m,
                        Producto = "PROD756"
                    }
                }
            };
        }

        [TestMethod]
        public async Task ProcesarNotaEntrega_DosNotasSeguidas_NoRepitenNumero()
        {
            // Regresión NestoAPI#756: la 25791 salió en 929667 (Nesto viejo) y en 929637 (API), porque la API cogía el
            // contador tal cual (el último usado) y guardaba +1. Cada nota tiene que llevar el número que reserva el
            // numerador, y dos seguidas, números distintos y correlativos.
            var notasAnadidas = new List<NotaEntrega>();
            var notasEntrega = A.Fake<DbSet<NotaEntrega>>();
            A.CallTo(() => notasEntrega.Add(A<NotaEntrega>._)).Invokes((NotaEntrega n) => notasAnadidas.Add(n));
            A.CallTo(() => db.NotasEntregas).Returns(notasEntrega);
            A.CallTo(() => db.Clientes.Find(A<object[]>._)).Returns(new Cliente { Nombre = "Cliente 756" });
            ultimaNotaEntrega = 25791; // el contador guarda el último usado

            await servicio.ProcesarNotaEntrega(PedidoNotaNoFacturada(929700, 1), "testuser");
            await servicio.ProcesarNotaEntrega(PedidoNotaNoFacturada(929701, 2), "testuser");

            Assert.AreEqual(2, notasAnadidas.Count);
            Assert.AreEqual(25792, notasAnadidas.Single(n => n.NºOrden == 1).Numero, "La primera lleva el siguiente al último usado");
            Assert.AreEqual(25793, notasAnadidas.Single(n => n.NºOrden == 2).Numero, "La segunda, el siguiente: no repite");
            A.CallTo(() => numeradorNotas.Siguiente(db)).MustHaveHappenedTwiceExactly();
        }

        [TestMethod]
        public async Task ProcesarNotaEntrega_UsaElNumeradorYNoTocaContadoresGlobales()
        {
            // NestoAPI#756: si el servicio leyera o modificara la entidad ContadoresGlobales, el SaveChanges pisaría el
            // valor que deja el UPDATE…OUTPUT (y la numeración de Nesto viejo).
            A.CallTo(() => db.Clientes.Find(A<object[]>._)).Returns(new Cliente { Nombre = "Cliente 756" });
            var contador = new ContadorGlobal { NotaEntrega = 1000, TraspasoAlmacén = 5000 };
            UsarContador(contador);
            Fake.ClearRecordedCalls(db);

            await servicio.ProcesarNotaEntrega(PedidoNotaNoFacturada(929702, 3), "testuser");

            A.CallTo(() => numeradorNotas.Siguiente(db)).MustHaveHappenedOnceExactly();
            A.CallTo(() => db.ContadoresGlobales).MustNotHaveHappened();
            Assert.AreEqual(1000, contador.NotaEntrega);
        }

        [TestMethod]
        public void NumeradorNotasEntregaSql_SubeElContadorYDevuelveElValorNuevoEnUnaSolaSentencia()
        {
            // NestoAPI#756: misma semántica que Nesto viejo (el contador guarda el último usado; el siguiente es el
            // valor DESPUÉS de sumar 1) y una sola sentencia atómica, para que dos altas a la vez no se lleven el mismo
            StringAssert.Contains(NumeradorNotasEntregaSql.SQL_SIGUIENTE, "UPDATE ContadoresGlobales SET NotaEntrega = NotaEntrega + 1");
            StringAssert.Contains(NumeradorNotasEntregaSql.SQL_SIGUIENTE, "OUTPUT inserted.NotaEntrega");
        }

        [TestMethod]
        public void ServicioNotasEntrega_ConstructorDeProduccion_NoFalla()
        {
            // El constructor público (el del IoC) pone los numeradores de verdad
            Assert.IsNotNull(new ServicioNotasEntrega(A.Fake<NVEntities>()));
        }

        #endregion

        [TestMethod]
        public void NumeradorTraspasosSql_SubeElContadorYDevuelveElValorNuevoEnUnaSolaSentencia()
        {
            // El contador guarda el último usado: el siguiente es el valor DESPUÉS de sumar 1, y sube y se lee de una
            // vez (UPDATE…OUTPUT) para que dos operaciones a la vez no se lleven el mismo número
            StringAssert.Contains(NumeradorTraspasosSql.SQL_SIGUIENTE, "SET TraspasoAlmacén = TraspasoAlmacén + 1");
            StringAssert.Contains(NumeradorTraspasosSql.SQL_SIGUIENTE, "OUTPUT inserted.TraspasoAlmacén");
        }

        [TestMethod]
        public async Task ProcesarNotaEntrega_VariasLineasYaFacturadas_UsanMismoNumeroTraspaso()
        {
            // Arrange
            var pedido = new CabPedidoVta
            {
                Empresa = "1",
                Número = 66666,
                Nº_Cliente = "1009",
                Contacto = "0",
                NotaEntrega = true,
                LinPedidoVtas = new List<LinPedidoVta>
                {
                    new LinPedidoVta
                    {
                        Nº_Orden = 1,
                        Estado = Constantes.EstadosLineaVenta.EN_CURSO,
                        YaFacturado = true,
                        Base_Imponible = 100m,
                        Producto = "PROD013",
                        Cantidad = 1,
                        Grupo = "GRP001",
                        Almacén = Constantes.Almacenes.ALGETE,
                        Forma_Venta = "VAR",
                        Delegación = "ALG"
                    },
                    new LinPedidoVta
                    {
                        Nº_Orden = 2,
                        Estado = Constantes.EstadosLineaVenta.EN_CURSO,
                        YaFacturado = true,
                        Base_Imponible = 150m,
                        Producto = "PROD014",
                        Cantidad = 2,
                        Grupo = "GRP002",
                        Almacén = Constantes.Almacenes.ALGETE,
                        Forma_Venta = "VAR",
                        Delegación = "ALG"
                    },
                    new LinPedidoVta
                    {
                        Nº_Orden = 3,
                        Estado = Constantes.EstadosLineaVenta.EN_CURSO,
                        YaFacturado = true,
                        Base_Imponible = 200m,
                        Producto = "PROD015",
                        Cantidad = 3,
                        Grupo = "GRP003",
                        Almacén = Constantes.Almacenes.ALGETE,
                        Forma_Venta = "VAR",
                        Delegación = "ALG"
                    }
                }
            };

            var fakeCliente = new Cliente { Nombre = "Cliente Test Múltiples Líneas" };
            A.CallTo(() => db.Clientes.Find("1", "1009", "0")).Returns(fakeCliente);

            var fakeContador = new ContadorGlobal { NotaEntrega = 1000, TraspasoAlmacén = 9000 };
            UsarContador(fakeContador);
            siguienteTraspaso = 9001;

            var fakePreExtr = A.Fake<System.Data.Entity.DbSet<PreExtrProducto>>();
            A.CallTo(() => db.PreExtrProductos).Returns(fakePreExtr);

            // Act
            await servicio.ProcesarNotaEntrega(pedido, "NUEVAVISION\\Carlos");

            // Assert
            // Verificar que TODAS las líneas usaron el MISMO número de traspaso (el siguiente: 9001)
            A.CallTo(() => fakePreExtr.Add(A<PreExtrProducto>.That.Matches(p =>
                p.NºTraspaso == 9001 && p.Número == "PROD013"
            ))).MustHaveHappenedOnceExactly();

            A.CallTo(() => fakePreExtr.Add(A<PreExtrProducto>.That.Matches(p =>
                p.NºTraspaso == 9001 && p.Número == "PROD014"
            ))).MustHaveHappenedOnceExactly();

            A.CallTo(() => fakePreExtr.Add(A<PreExtrProducto>.That.Matches(p =>
                p.NºTraspaso == 9001 && p.Número == "PROD015"
            ))).MustHaveHappenedOnceExactly();

            // Un solo número por pedido, no uno por línea
            A.CallTo(() => numerador.Siguiente(A<NVEntities>.Ignored)).MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public async Task ProcesarNotaEntrega_LineasNoFacturadas_NoIncrementaContadorTraspaso()
        {
            // Arrange
            var pedido = new CabPedidoVta
            {
                Empresa = "1",
                Número = 55555,
                Nº_Cliente = "1010",
                Contacto = "0",
                NotaEntrega = true,
                LinPedidoVtas = new List<LinPedidoVta>
                {
                    new LinPedidoVta
                    {
                        Nº_Orden = 1,
                        Estado = Constantes.EstadosLineaVenta.EN_CURSO,
                        YaFacturado = false, // NO facturado
                        Base_Imponible = 100m,
                        Producto = "PROD016"
                    }
                }
            };

            var fakeCliente = new Cliente { Nombre = "Cliente Test Sin Traspaso" };
            A.CallTo(() => db.Clientes.Find("1", "1010", "0")).Returns(fakeCliente);

            var fakeContador = new ContadorGlobal { NotaEntrega = 1000, TraspasoAlmacén = 5000 };
            UsarContador(fakeContador);

            // Act
            await servicio.ProcesarNotaEntrega(pedido, "NUEVAVISION\\Carlos");

            // Assert
            // Verificar que el contador de TraspasoAlmacén NO se incrementó (porque YaFacturado=false)
            A.CallTo(() => numerador.Siguiente(A<NVEntities>.Ignored)).MustNotHaveHappened();
            Assert.AreEqual(5000, fakeContador.TraspasoAlmacén, "TraspasoAlmacén NO debe incrementarse si no hay líneas YaFacturado=true");
            // NestoAPI#756: el número de nota se reserva siempre, pero en BD con el numerador, no en la entidad
            A.CallTo(() => numeradorNotas.Siguiente(db)).MustHaveHappenedOnceExactly();
            Assert.AreEqual(1000, fakeContador.NotaEntrega, "NotaEntrega no se toca en la entidad (lo sube el UPDATE…OUTPUT)");
        }

        #endregion

        #region ProcesarNotaEntrega - Ejecución de prdExtrProducto

        [TestMethod]
        public async Task ProcesarNotaEntrega_LineasYaFacturadas_EjecutaPrdExtrProductoDespuesDeSaveChanges()
        {
            // Arrange
            var pedido = new CabPedidoVta
            {
                Empresa = "1",
                Número = 44444,
                Nº_Cliente = "1011",
                Contacto = "0",
                NotaEntrega = true,
                LinPedidoVtas = new List<LinPedidoVta>
                {
                    new LinPedidoVta
                    {
                        Nº_Orden = 1,
                        Estado = Constantes.EstadosLineaVenta.EN_CURSO,
                        YaFacturado = true,
                        Base_Imponible = 300m,
                        Producto = "PROD017",
                        Cantidad = 5,
                        Grupo = "GRP001",
                        Almacén = Constantes.Almacenes.ALGETE,
                        Forma_Venta = "VAR",
                        Delegación = "ALG"
                    }
                }
            };

            var fakeCliente = new Cliente { Nombre = "Cliente Test Procedimiento" };
            A.CallTo(() => db.Clientes.Find("1", "1011", "0")).Returns(fakeCliente);

            var fakeContador = new ContadorGlobal { NotaEntrega = 1000, TraspasoAlmacén = 5000 };
            UsarContador(fakeContador);

            var fakePreExtr = A.Fake<System.Data.Entity.DbSet<PreExtrProducto>>();
            A.CallTo(() => db.PreExtrProductos).Returns(fakePreExtr);

            // Act
            await servicio.ProcesarNotaEntrega(pedido, "NUEVAVISION\\Carlos");

            // Assert
            // Verificar que SaveChangesAsync se llamó
            A.CallTo(() => db.SaveChangesAsync()).MustHaveHappened();

            // Verificar que prdExtrProducto se ejecutó con los parámetros correctos
            Assert.AreEqual(1, llamadasPrdExtrProducto.Count, "prdExtrProducto una vez");
            Assert.AreEqual("1", llamadasPrdExtrProducto[0].Empresa.Trim());
            Assert.AreEqual(Constantes.DiariosProducto.ENTREGA_FACTURADA, llamadasPrdExtrProducto[0].Diario);
        }

        [TestMethod]
        public async Task ProcesarNotaEntrega_LineasNoFacturadas_NoEjecutaPrdExtrProducto()
        {
            // Arrange
            var pedido = new CabPedidoVta
            {
                Empresa = "1",
                Número = 33333,
                Nº_Cliente = "1012",
                Contacto = "0",
                NotaEntrega = true,
                LinPedidoVtas = new List<LinPedidoVta>
                {
                    new LinPedidoVta
                    {
                        Nº_Orden = 1,
                        Estado = Constantes.EstadosLineaVenta.EN_CURSO,
                        YaFacturado = false, // NO facturado
                        Base_Imponible = 100m,
                        Producto = "PROD018"
                    }
                }
            };

            var fakeCliente = new Cliente { Nombre = "Cliente Test Sin Procedimiento" };
            A.CallTo(() => db.Clientes.Find("1", "1012", "0")).Returns(fakeCliente);

            var fakeContador = new ContadorGlobal { NotaEntrega = 1000, TraspasoAlmacén = 5000 };
            UsarContador(fakeContador);

            // Act
            await servicio.ProcesarNotaEntrega(pedido, "NUEVAVISION\\Carlos");

            // Assert
            // Verificar que SaveChangesAsync se llamó
            A.CallTo(() => db.SaveChangesAsync()).MustHaveHappened();

            // Verificar que prdExtrProducto NO se ejecutó (porque no hay líneas YaFacturado=true)
            Assert.AreEqual(0, llamadasPrdExtrProducto.Count);
        }

        #endregion

        #region ProcesarNotaEntrega - Actualización de Ubicaciones

        [TestMethod]
        public async Task ProcesarNotaEntrega_ConLineasConUbicaciones_ActualizaEstadoUbicacionesAEntregado()
        {
            // Arrange
            var pedido = new CabPedidoVta
            {
                Empresa = "1",
                Número = 11111,
                Nº_Cliente = "1013",
                Contacto = "0",
                NotaEntrega = true,
                Ruta = "1",
                LinPedidoVtas = new List<LinPedidoVta>
                {
                    new LinPedidoVta
                    {
                        Número = 11111,
                        Nº_Orden = 1,
                        Estado = Constantes.EstadosLineaVenta.EN_CURSO,
                        YaFacturado = false,
                        Base_Imponible = 100m,
                        Producto = "PROD019",
                        Delegación = "ALG",
                        Forma_Venta = "VAR"
                    },
                    new LinPedidoVta
                    {
                        Número = 11111,
                        Nº_Orden = 2,
                        Estado = Constantes.EstadosLineaVenta.EN_CURSO,
                        YaFacturado = false,
                        Base_Imponible = 150m,
                        Producto = "PROD020",
                        Delegación = "ALG",
                        Forma_Venta = "VAR"
                    }
                }
            };

            // Mock del cliente
            var fakeCliente = new Cliente { Nombre = "Cliente Test Ubicaciones" };
            A.CallTo(() => db.Clientes.Find("1", "1013", "0")).Returns(fakeCliente);

            var fakeContador = new ContadorGlobal { NotaEntrega = 1000, TraspasoAlmacén = 5000 };
            UsarContador(fakeContador);

            // Crear ubicaciones para las líneas del pedido
            var ubicacion1 = new Ubicacion
            {
                Empresa = "1",
                NºOrden = 100,
                PedidoVta = 11111,
                NºOrdenVta = 1, // Corresponde a la primera línea
                Estado = Constantes.Ubicaciones.RESERVADO_PICKING, // Estado 3
                Número = "PROD019",
                Almacén = "ALG",
                Cantidad = 10
            };

            var ubicacion2 = new Ubicacion
            {
                Empresa = "1",
                NºOrden = 101,
                PedidoVta = 11111,
                NºOrdenVta = 2, // Corresponde a la segunda línea
                Estado = Constantes.Ubicaciones.RESERVADO_PICKING, // Estado 3
                Número = "PROD020",
                Almacén = "ALG",
                Cantidad = 5
            };

            // Ubicación que NO debe actualizarse (diferente pedido)
            var ubicacionOtroPedido = new Ubicacion
            {
                Empresa = "1",
                NºOrden = 102,
                PedidoVta = 99999, // Diferente pedido
                NºOrdenVta = 1,
                Estado = Constantes.Ubicaciones.RESERVADO_PICKING,
                Número = "PROD021",
                Almacén = "ALG",
                Cantidad = 3
            };

            var ubicaciones = new List<Ubicacion> { ubicacion1, ubicacion2, ubicacionOtroPedido };
            ubicacionesBd.AddRange(ubicaciones);

            var fakeNotasEntrega = A.Fake<System.Data.Entity.DbSet<NotaEntrega>>();
            A.CallTo(() => db.NotasEntregas).Returns(fakeNotasEntrega);


            // Act
            var resultado = await servicio.ProcesarNotaEntrega(pedido, "testuser");

            // Assert
            Assert.IsNotNull(resultado);
            Assert.AreEqual(2, resultado.NumeroLineas);

            // Verificar que las ubicaciones del pedido cambiaron a estado ENTREGADO_NOTA_ENTREGA (-3)
            Assert.AreEqual(Constantes.Ubicaciones.ENTREGADO_NOTA_ENTREGA, ubicacion1.Estado,
                "La ubicación de la línea 1 debe cambiar a estado ENTREGADO_NOTA_ENTREGA (-3)");
            Assert.AreEqual(Constantes.Ubicaciones.ENTREGADO_NOTA_ENTREGA, ubicacion2.Estado,
                "La ubicación de la línea 2 debe cambiar a estado ENTREGADO_NOTA_ENTREGA (-3)");

            // Verificar que la ubicación de otro pedido NO cambió
            Assert.AreEqual(Constantes.Ubicaciones.RESERVADO_PICKING, ubicacionOtroPedido.Estado,
                "Las ubicaciones de otros pedidos NO deben cambiar de estado");

            // Verificar que se guardó en la BD
            A.CallTo(() => db.SaveChangesAsync()).MustHaveHappened();
        }

        [TestMethod]
        public async Task ProcesarNotaEntrega_LineasSinUbicaciones_NoGeneraError()
        {
            // Arrange
            var pedido = new CabPedidoVta
            {
                Empresa = "1",
                Número = 22222,
                Nº_Cliente = "1014",
                Contacto = "0",
                NotaEntrega = true,
                Ruta = "1",
                LinPedidoVtas = new List<LinPedidoVta>
                {
                    new LinPedidoVta
                    {
                        Número = 22222,
                        Nº_Orden = 1,
                        Estado = Constantes.EstadosLineaVenta.EN_CURSO,
                        YaFacturado = false,
                        Base_Imponible = 100m,
                        Producto = "PROD022",
                        Delegación = "ALG",
                        Forma_Venta = "VAR"
                    }
                }
            };

            var fakeCliente = new Cliente { Nombre = "Cliente Test Sin Ubicaciones" };
            A.CallTo(() => db.Clientes.Find("1", "1014", "0")).Returns(fakeCliente);

            var fakeContador = new ContadorGlobal { NotaEntrega = 1000, TraspasoAlmacén = 5000 };
            UsarContador(fakeContador);

            // No hay ubicaciones para este pedido
            var ubicaciones = new List<Ubicacion>();
            ubicacionesBd.AddRange(ubicaciones);

            var fakeNotasEntrega = A.Fake<System.Data.Entity.DbSet<NotaEntrega>>();
            A.CallTo(() => db.NotasEntregas).Returns(fakeNotasEntrega);


            // Act
            var resultado = await servicio.ProcesarNotaEntrega(pedido, "testuser");

            // Assert
            Assert.IsNotNull(resultado);
            Assert.AreEqual(1, resultado.NumeroLineas);
            // No debe lanzar excepción aunque no haya ubicaciones
        }

        #endregion

        #region Incidencia 1629 - Todo o nada: la nota no se queda a medias

        // Caso real (10/12/26, datos inventados): nota de una tienda (ALC) con tres líneas ya facturadas, sin picking, que se da por
        // entregada mientras la reposición con esos productos está entrando: el stock de ALC de los tres es 0.
        private static CabPedidoVta NotaTiendaYaFacturada(string empresa = "1")
        {
            return new CabPedidoVta
            {
                Empresa = empresa,
                Número = 931999,
                Nº_Cliente = "15191",
                Contacto = "0",
                NotaEntrega = true,
                Ruta = "FW",
                LinPedidoVtas = new List<LinPedidoVta>
                {
                    new LinPedidoVta { Nº_Orden = 101, Estado = Constantes.EstadosLineaVenta.EN_CURSO, YaFacturado = true, Producto = "40001",
                        Texto = "CHAMPU PRUEBA", Cantidad = 1, Almacén = Constantes.Almacenes.ALCOBENDAS, Grupo = "COS", Base_Imponible = 10m },
                    new LinPedidoVta { Nº_Orden = 102, Estado = Constantes.EstadosLineaVenta.EN_CURSO, YaFacturado = true, Producto = "40002",
                        Texto = "MASCARILLA PRUEBA", Cantidad = 2, Almacén = Constantes.Almacenes.ALCOBENDAS, Grupo = "COS", Base_Imponible = 20m },
                    new LinPedidoVta { Nº_Orden = 103, Estado = Constantes.EstadosLineaVenta.EN_CURSO, YaFacturado = true, Producto = "40003",
                        Texto = "SERUM PRUEBA", Cantidad = 1, Almacén = Constantes.Almacenes.ALCOBENDAS, Grupo = "COS", Base_Imponible = 30m }
                }
            };
        }

        private void PrepararNotaTienda()
        {
            A.CallTo(() => db.Clientes.Find(A<object[]>._)).Returns(new Cliente { Nombre = "Cliente Tienda" });
            A.CallTo(() => db.PreExtrProductos).Returns(A.Fake<DbSet<PreExtrProducto>>());
        }

        [TestMethod]
        public async Task Incidencia1629_SinStockEnLaTienda_400ClaroAntesDeTocarNada()
        {
            PrepararNotaTienda();
            A.CallTo(() => bd.LeerStockSiNoAdmiteNegativo(A<NVEntities>._, "1", "ALC", A<string>._)).Returns(Task.FromResult<int?>(0));
            CabPedidoVta nota = NotaTiendaYaFacturada();

            var error = await Assert.ThrowsExceptionAsync<NestoAPI.Infraestructure.Exceptions.NestoBusinessException>(
                () => servicio.ProcesarNotaEntrega(nota, "testuser"));

            StringAssert.Contains(error.Message, "No se puede dar por entregada la nota 931999");
            StringAssert.Contains(error.Message, "en Alcobendas no hay stock de CHAMPU PRUEBA (40001)");
            StringAssert.Contains(error.Message, "hacen falta 2 unidades");
            StringAssert.Contains(error.Message, "Reciba antes la reposición");
            StringAssert.Contains(error.Message, "No se ha cambiado nada");
            Assert.IsTrue(error.IsWarning, "Esperado y sin tocar nada: aviso, no error de ELMAH");
            A.CallTo(() => numeradorNotas.Siguiente(A<NVEntities>._)).MustNotHaveHappened();
            A.CallTo(() => db.SaveChangesAsync()).MustNotHaveHappened();
            Assert.AreEqual(0, llamadasPrdExtrProducto.Count);
            A.CallTo(() => ambito.Deshacer()).MustHaveHappened();
            A.CallTo(() => ambito.Confirmar()).MustNotHaveHappened();
            A.CallTo(() => bd.OlvidarCambiosSinGuardar(db, nota)).MustHaveHappened();
        }

        [TestMethod]
        public async Task Incidencia1629_ElProcedimientoFallaDespuesDeGuardar_SeDeshaceTodo_NoQuedaAMedias()
        {
            // Regresión: antes se guardaban las líneas en −2 y el PreExtrProducto y el procedimiento iba DESPUÉS, fuera de la
            // transacción. Ahora el SaveChanges y prdExtrProducto van en la misma: si falla, se deshace y EF olvida lo guardado.
            PrepararNotaTienda();
            var pasos = new List<string>();
            A.CallTo(() => db.SaveChangesAsync()).Invokes(() => pasos.Add("guardar")).Returns(Task.FromResult(4));
            A.CallTo(() => extractos.ContabilizarDiarioDelTraspaso(A<NVEntities>._, A<string>._, A<string>._, A<int>._, A<string>._))
                .Invokes(() => pasos.Add("prdExtrProducto"))
                .Throws(new Exception("Error al contabilizar el diario: No se puede realizar la acción. Se quedaría un stock negativo."));
            A.CallTo(() => ambito.Deshacer()).Invokes(() => pasos.Add("deshacer"));
            A.CallTo(() => ambito.Confirmar()).Invokes(() => pasos.Add("confirmar"));
            CabPedidoVta nota = NotaTiendaYaFacturada();

            var error = await Assert.ThrowsExceptionAsync<Exception>(() => servicio.ProcesarNotaEntrega(nota, "testuser"));

            CollectionAssert.AreEqual(new[] { "guardar", "prdExtrProducto", "deshacer" }, pasos, "Guardar y la baja en la misma transacción, y deshacerla");
            StringAssert.Contains(error.Message, "No se puede dar por entregada la nota 931999: no hay stock suficiente para dar de baja");
            StringAssert.Contains(error.Message, "No se ha cambiado nada");
            Assert.IsNotNull(error.InnerException, "El error del procedimiento viaja dentro (para ELMAH)");
            A.CallTo(() => bd.OlvidarCambiosSinGuardar(db, nota)).MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public async Task Incidencia1629_ConStock_GuardaYDaDeBajaSoloSuTraspasoYConfirma()
        {
            PrepararNotaTienda();
            A.CallTo(() => bd.LeerStockSiNoAdmiteNegativo(A<NVEntities>._, "1", "ALC", A<string>._)).Returns(Task.FromResult<int?>(5));
            siguienteTraspaso = 81234;

            var resultado = await servicio.ProcesarNotaEntrega(NotaTiendaYaFacturada(), "testuser");

            Assert.AreEqual(3, resultado.NumeroLineas);
            CollectionAssert.AreEqual(new[] { 81234 }, traspasosContabilizados, "Solo las líneas del traspaso de esta nota");
            A.CallTo(() => extractos.ContabilizarDiario(A<NVEntities>._, A<string>._, A<string>._, A<string>._)).MustNotHaveHappened();
            A.CallTo(() => ambito.Confirmar()).MustHaveHappenedOnceExactly();
            A.CallTo(() => ambito.Deshacer()).MustNotHaveHappened();
            A.CallTo(() => bd.LeerStockSiNoAdmiteNegativo(A<NVEntities>._, "1", "ALC", A<string>._)).MustHaveHappened(3, Times.Exactly);
        }

        [TestMethod]
        public async Task Incidencia1629_ElProcedimientoNoContabiliza_SeDeshace()
        {
            PrepararNotaTienda();
            A.CallTo(() => extractos.ContabilizarDiarioDelTraspaso(A<NVEntities>._, A<string>._, A<string>._, A<int>._, A<string>._))
                .Returns(Task.FromResult(0));

            var error = await Assert.ThrowsExceptionAsync<Exception>(() => servicio.ProcesarNotaEntrega(NotaTiendaYaFacturada(), "testuser"));

            StringAssert.Contains(error.Message, "No se ha podido dar de baja el stock de la nota 931999");
            StringAssert.Contains(error.Message, "puede volver a intentarlo");
            A.CallTo(() => ambito.Confirmar()).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task Incidencia1629_EnLaTransaccionDelLlamante_NoConfirmaNiLimpiaElContexto()
        {
            // La recogida del vendedor (#855) ya abre la suya: la confirma o la deshace ella, y limpia su contexto
            PrepararNotaTienda();
            A.CallTo(() => ambito.EsPropia).Returns(false);
            A.CallTo(() => extractos.ContabilizarDiarioDelTraspaso(A<NVEntities>._, A<string>._, A<string>._, A<int>._, A<string>._))
                .Throws(new Exception("Fecha no permitida"));

            _ = await Assert.ThrowsExceptionAsync<Exception>(() => servicio.ProcesarNotaEntrega(NotaTiendaYaFacturada(), "testuser"));

            A.CallTo(() => bd.OlvidarCambiosSinGuardar(A<NVEntities>._, A<CabPedidoVta>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task Incidencia1629_OtraEmpresa_NoSeCompruebaAntes()
        {
            // En la empresa 3 su stock en ExtractoProducto puede ser negativo aunque haya físico: decide el procedimiento
            PrepararNotaTienda();

            _ = await servicio.ProcesarNotaEntrega(NotaTiendaYaFacturada("3"), "testuser");

            A.CallTo(() => bd.LeerStockSiNoAdmiteNegativo(A<NVEntities>._, A<string>._, A<string>._, A<string>._)).MustNotHaveHappened();
            Assert.AreEqual(1, llamadasPrdExtrProducto.Count);
        }

        [TestMethod]
        public async Task Incidencia1629_SinLineasYaFacturadas_NiStockNiProcedimiento()
        {
            A.CallTo(() => db.Clientes.Find(A<object[]>._)).Returns(new Cliente { Nombre = "Cliente" });

            _ = await servicio.ProcesarNotaEntrega(PedidoNotaNoFacturada(929800, 7), "testuser");

            A.CallTo(() => bd.LeerStockSiNoAdmiteNegativo(A<NVEntities>._, A<string>._, A<string>._, A<string>._)).MustNotHaveHappened();
            Assert.AreEqual(0, llamadasPrdExtrProducto.Count);
            A.CallTo(() => ambito.Confirmar()).MustHaveHappenedOnceExactly();
        }

        #endregion
    }
}
