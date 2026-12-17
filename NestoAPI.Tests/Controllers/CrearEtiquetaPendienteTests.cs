using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Controllers;
using NestoAPI.Models;
using NestoAPI.Tests.Helpers;
using System.Collections.Generic;
using System.Data.Entity;
using System.Data.Entity.Infrastructure;
using System.Linq;
using System.Threading.Tasks;
using System.Web.Http.Results;

namespace NestoAPI.Tests.Controllers
{
    [TestClass]
    public class CrearEtiquetaPendienteTests
    {
        private NVEntities db;
        private EnviosAgenciasController controller;
        private DbSet<CabPedidoVta> fakePedidos;
        private DbSet<EnviosAgencia> fakeEnvios;
        private DbSet<Cliente> fakeClientes;

        [TestInitialize]
        public void Setup()
        {
            db = A.Fake<NVEntities>();
            fakePedidos = A.Fake<DbSet<CabPedidoVta>>(o => o.Implements<IQueryable<CabPedidoVta>>().Implements<IDbAsyncEnumerable<CabPedidoVta>>());
            fakeEnvios = A.Fake<DbSet<EnviosAgencia>>(o => o.Implements<IQueryable<EnviosAgencia>>().Implements<IDbAsyncEnumerable<EnviosAgencia>>());
            fakeClientes = A.Fake<DbSet<Cliente>>(o => o.Implements<IQueryable<Cliente>>().Implements<IDbAsyncEnumerable<Cliente>>());

            A.CallTo(() => db.CabPedidoVtas).Returns(fakePedidos);
            A.CallTo(() => db.EnviosAgencias).Returns(fakeEnvios);
            A.CallTo(() => db.Clientes).Returns(fakeClientes);

            A.CallTo(() => fakePedidos.Include(A<string>.Ignored)).Returns(fakePedidos);
            A.CallTo(() => fakeClientes.Include(A<string>.Ignored)).Returns(fakeClientes);

            ConfigurarFakeDbSet(fakePedidos, new List<CabPedidoVta>().AsQueryable());
            ConfigurarFakeDbSet(fakeEnvios, new List<EnviosAgencia>().AsQueryable());
            ConfigurarFakeDbSet(fakeClientes, new List<Cliente>().AsQueryable());
            // La validación de cobertura (agencias del comparador) consulta AgenciasTransportes;
            // se fakea siempre para que cualquier test con GLS/Innovatrans pueda calcular cobertura.
            ConfigurarAgenciasComparador();
            // NestoAPI#493: el comparador de selección lee el freno por zonas de CTT (parámetro
            // CTTZonasActivas); sin filas = sin freno, como antes.
            var fakeParametros = A.Fake<DbSet<ParametroUsuario>>(o => o.Implements<IQueryable<ParametroUsuario>>().Implements<IDbAsyncEnumerable<ParametroUsuario>>());
            ConfigurarFakeDbSet(fakeParametros, new List<ParametroUsuario>().AsQueryable());
            A.CallTo(() => db.ParametrosUsuario).Returns(fakeParametros);

            controller = new EnviosAgenciasController(db);
            controller.MotivoPedidoRetenido = (e, p, rp) => Task.FromResult<string>(null); // NestoAPI#698: sin BD en los tests
            // NestoAPI#513: sin efectos manuales (el fake devuelve listas vacías): manda la forma de pago.
            controller.ServicioPedidosVenta = A.Fake<NestoAPI.Infraestructure.PedidosVenta.IServicioPedidosVenta>();
            controller.Request = new System.Net.Http.HttpRequestMessage
            {
                RequestUri = new System.Uri("http://localhost/api/EnviosAgencias/CrearEtiquetaPendiente")
            };
        }

        [TestMethod]
        public async Task CrearEtiquetaPendiente_DatosValidos_CreaConEstadoPendienteYDireccionContacto()
        {
            // Arrange
            var pedido = new CabPedidoVta
            {
                Empresa = "1  ",
                Número = 12345,
                Nº_Cliente = "10000",
                Contacto = "0  ",
                LinPedidoVtas = new List<LinPedidoVta>()
            };
            ConfigurarFakeDbSet(fakePedidos, new List<CabPedidoVta> { pedido }.AsQueryable());

            var direccion = new Cliente
            {
                Empresa = "1  ",
                Nº_Cliente = "10000",
                Contacto = "0  ",
                Nombre = "Cliente Test",
                Dirección = "Calle Mayor 1",
                CodPostal = "28001",
                Población = "Madrid",
                Provincia = "Madrid",
                Teléfono = "911234567/654987321",
                PersonasContactoClientes = new List<PersonaContactoCliente>
                {
                    new PersonaContactoCliente { Cargo = 26, CorreoElectrónico = "agencia@test.com" }
                }
            };
            ConfigurarFakeDbSet(fakeClientes, new List<Cliente> { direccion }.AsQueryable());

            ConfigurarFakeDbSet(fakeEnvios, new List<EnviosAgencia>().AsQueryable());

            EnviosAgencia envioCreado = null;
            A.CallTo(() => fakeEnvios.Add(A<EnviosAgencia>.Ignored))
                .Invokes((EnviosAgencia e) => envioCreado = e)
                .ReturnsLazily((EnviosAgencia e) => e);
            A.CallTo(() => db.SaveChangesAsync()).Returns(Task.FromResult(1));

            var request = new CrearEtiquetaPendienteDTO
            {
                Empresa = "1  ",
                Pedido = 12345,
                Agencia = 3,
                Retorno = 1
            };

            // Act
            var resultado = await controller.CrearEtiquetaPendiente(request);

            // Assert
            Assert.IsInstanceOfType(resultado, typeof(CreatedNegotiatedContentResult<EnvioAgenciaDTO>));
            Assert.IsNotNull(envioCreado);
            Assert.AreEqual((short)-1, envioCreado.Estado);
            Assert.AreEqual((short)1, envioCreado.Retorno);
            Assert.AreEqual(3, envioCreado.Agencia);
            Assert.AreEqual("10000", envioCreado.Cliente);
            Assert.AreEqual("Cliente Test", envioCreado.Nombre);
            Assert.AreEqual("Calle Mayor 1", envioCreado.Direccion);
            Assert.AreEqual("28001", envioCreado.CodPostal);
            Assert.AreEqual("Madrid", envioCreado.Poblacion);
            Assert.AreEqual("Madrid", envioCreado.Provincia);
            Assert.AreEqual("911234567", envioCreado.Telefono);
            Assert.AreEqual("654987321", envioCreado.Movil);
            Assert.AreEqual("agencia@test.com", envioCreado.Email);
            Assert.AreEqual("Cliente Test", envioCreado.Atencion);
            Assert.AreEqual(0, envioCreado.Reembolso);
            Assert.AreEqual((short)0, envioCreado.Bultos);
        }

        // Cobertura: GLS no cubre Extranjero (Reino Unido) -> no se puede crear su etiqueta a esa zona.
        [TestMethod]
        public async Task CrearEtiquetaPendiente_AgenciaGLS_DestinoExtranjero_SinTarifa_Retorna400()
        {
            // Arrange
            var pedido = new CabPedidoVta
            {
                Empresa = "1  ",
                Número = 12345,
                Nº_Cliente = "10000",
                Contacto = "0  ",
                LinPedidoVtas = new List<LinPedidoVta>()
            };
            ConfigurarFakeDbSet(fakePedidos, new List<CabPedidoVta> { pedido }.AsQueryable());

            var direccion = new Cliente
            {
                Empresa = "1  ",
                Nº_Cliente = "10000",
                Contacto = "0  ",
                Nombre = "Cliente UK",
                Dirección = "10 Downing St",
                CodPostal = "SW1A1AA",
                Población = "London",
                Provincia = "",
                Teléfono = "600000000",
                PersonasContactoClientes = new List<PersonaContactoCliente>()
            };
            ConfigurarFakeDbSet(fakeClientes, new List<Cliente> { direccion }.AsQueryable());
            ConfigurarAgenciasComparador();

            var request = new CrearEtiquetaPendienteDTO { Empresa = "1  ", Pedido = 12345, Agencia = 1, Retorno = 0 };

            // Act
            var resultado = await controller.CrearEtiquetaPendiente(request);

            // Assert
            Assert.IsInstanceOfType(resultado, typeof(BadRequestErrorMessageResult));
        }

        // Innovatrans SÍ tiene tarifa de Portugal -> su etiqueta a Portugal se crea con normalidad.
        [TestMethod]
        public async Task CrearEtiquetaPendiente_AgenciaInnovatrans_DestinoPortugal_ConTarifa_Crea()
        {
            // Arrange
            var pedido = new CabPedidoVta
            {
                Empresa = "1  ",
                Número = 12345,
                Nº_Cliente = "10000",
                Contacto = "0  ",
                LinPedidoVtas = new List<LinPedidoVta>()
            };
            ConfigurarFakeDbSet(fakePedidos, new List<CabPedidoVta> { pedido }.AsQueryable());

            var direccion = new Cliente
            {
                Empresa = "1  ",
                Nº_Cliente = "10000",
                Contacto = "0  ",
                Nombre = "Cliente Portugal",
                Dirección = "Rua das Flores 1",
                CodPostal = "4590-704",
                Población = "Paços de Ferreira",
                Provincia = "",
                Teléfono = "600000000",
                PersonasContactoClientes = new List<PersonaContactoCliente>()
            };
            ConfigurarFakeDbSet(fakeClientes, new List<Cliente> { direccion }.AsQueryable());
            ConfigurarAgenciasComparador();

            EnviosAgencia envioCreado = null;
            A.CallTo(() => fakeEnvios.Add(A<EnviosAgencia>.Ignored))
                .Invokes((EnviosAgencia e) => envioCreado = e)
                .ReturnsLazily((EnviosAgencia e) => e);
            A.CallTo(() => db.SaveChangesAsync()).Returns(Task.FromResult(1));

            var request = new CrearEtiquetaPendienteDTO { Empresa = "1  ", Pedido = 12345, Agencia = 12, Retorno = 0 };

            // Act
            var resultado = await controller.CrearEtiquetaPendiente(request);

            // Assert
            Assert.IsInstanceOfType(resultado, typeof(CreatedNegotiatedContentResult<EnvioAgenciaDTO>));
            Assert.IsNotNull(envioCreado);
            Assert.AreEqual(12, envioCreado.Agencia);
            Assert.AreEqual("4590-704", envioCreado.CodPostal);
        }

        // Da de alta GLS (1) e Innovatrans (12) en AgenciasTransporte con su fuel, para que el comparador
        // las incluya y pueda decidir cobertura por zona.
        private void ConfigurarAgenciasComparador()
        {
            var fakeAgencias = A.Fake<DbSet<AgenciaTransporte>>(o => o.Implements<IQueryable<AgenciaTransporte>>().Implements<IDbAsyncEnumerable<AgenciaTransporte>>());
            A.CallTo(() => db.AgenciasTransportes).Returns(fakeAgencias);
            ConfigurarFakeDbSet(fakeAgencias, new List<AgenciaTransporte>
            {
                new AgenciaTransporte { Numero = 1, Empresa = "1  ", Nombre = "ASM", EsSombra = false, RecargoCombustible = 0.1055m },
                new AgenciaTransporte { Numero = 12, Empresa = "1  ", Nombre = "Innovatrans", EsSombra = false, RecargoCombustible = 0.025m }
            }.AsQueryable());
        }

        [TestMethod]
        public async Task CrearEtiquetaPendiente_PedidoNoExiste_Retorna404()
        {
            // Arrange
            ConfigurarFakeDbSet(fakePedidos, new List<CabPedidoVta>().AsQueryable());

            var request = new CrearEtiquetaPendienteDTO
            {
                Empresa = "1  ",
                Pedido = 99999,
                Agencia = 3,
                Retorno = 1
            };

            // Act
            var resultado = await controller.CrearEtiquetaPendiente(request);

            // Assert
            Assert.IsInstanceOfType(resultado, typeof(NotFoundResult));
        }

        [TestMethod]
        public async Task CrearEtiquetaPendiente_YaExisteEtiquetaPendiente_Retorna409Conflict()
        {
            // Arrange
            var pedido = new CabPedidoVta
            {
                Empresa = "1  ",
                Número = 12345,
                Nº_Cliente = "10000",
                Contacto = "0  ",
                LinPedidoVtas = new List<LinPedidoVta>()
            };
            ConfigurarFakeDbSet(fakePedidos, new List<CabPedidoVta> { pedido }.AsQueryable());

            var envioExistente = new EnviosAgencia
            {
                Empresa = "1  ",
                Pedido = 12345,
                Estado = -1
            };
            ConfigurarFakeDbSet(fakeEnvios, new List<EnviosAgencia> { envioExistente }.AsQueryable());

            var request = new CrearEtiquetaPendienteDTO
            {
                Empresa = "1  ",
                Pedido = 12345,
                Agencia = 3,
                Retorno = 1
            };

            // Act
            var resultado = await controller.CrearEtiquetaPendiente(request);

            // Assert
            Assert.IsInstanceOfType(resultado, typeof(ConflictResult));
        }

        // Nesto#340 (Agencias, slice A2): el DELETE borra también EnviosHistoria por SQL crudo
        // (db.Database no es fakeable), así que se intercepta igual que en AnularModificarEnvioTests.
        private class ControllerSinHistoria : EnviosAgenciasController
        {
            public ControllerSinHistoria(NVEntities db) : base(db) { }
            internal override Task<int> BorrarHistoriaEnvio(int id)
            {
                return Task.FromResult(0);
            }
            public string Papel { get; set; }
            internal override Task<string> LeerPapelEnReenvio(int id)
            {
                return Task.FromResult(Papel);
            }
            public EnviosAgencia Original { get; set; }
            internal override Task<EnviosAgencia> LeerOrigenDelReenvio(int id) => Task.FromResult(Original);
            // Carlos 20/11/26: el borrado deja rastro en una transacción (db.Database no es fakeable)
            public List<string> Rastros { get; } = new List<string>();
            internal override Task EnTransaccionBorrado(System.Func<Task> trabajo) => trabajo();
            internal override Task<List<EnvioHistoria>> LeerHistoriaParaRastro(int id) => Task.FromResult(new List<EnvioHistoria>());
            internal override Task ApuntarRastroBorrado(string json, string usuario) { Rastros.Add(json); return Task.CompletedTask; }
        }

        // Novedad 1366 (250953 -> 251026): borrar el reenvío cuando el original ya está entregado o cerrado a mano lo anula en vez de dar 409.
        [TestMethod]
        public async Task DeleteEnviosAgencia_ReenvioQueSobraPorqueElOriginalEstaCerrado_LoAnula()
        {
            var envio = new EnviosAgencia { Numero = 251026, Estado = -1, Empresa = "1  " };
            A.CallTo(() => fakeEnvios.FindAsync(251026)).Returns(Task.FromResult(envio));
            var anulados = new List<int>();
            var sut = new ControllerSinHistoria(db)
            {
                Papel = EnviosAgenciasController.PAPEL_REENVIO_NUEVO,
                Original = new EnviosAgencia { Numero = 250953, Estado = Constantes.Agencias.ESTADO_CERRADO_A_MANO },
                ResolverReenvioSobrante = (o, u, m) => { anulados.Add(o.Numero); return Task.FromResult(NestoAPI.Infraestructure.Agencias.ResultadoReenvioEntregado.ReenvioAnulado); }
            };

            var resultado = await sut.DeleteEnviosAgencia(251026);

            Assert.IsInstanceOfType(resultado, typeof(System.Web.Http.Results.OkNegotiatedContentResult<EnviosAgencia>));
            CollectionAssert.AreEqual(new[] { 250953 }, anulados);
            A.CallTo(() => fakeEnvios.Remove(A<EnviosAgencia>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task DeleteEnviosAgencia_ReenvioConElOriginalVivo_Sigue409()
        {
            var envio = new EnviosAgencia { Numero = 251026, Estado = -1, Empresa = "1  " };
            A.CallTo(() => fakeEnvios.FindAsync(251026)).Returns(Task.FromResult(envio));
            var sut = new ControllerSinHistoria(db)
            {
                Papel = EnviosAgenciasController.PAPEL_REENVIO_NUEVO,
                Original = new EnviosAgencia { Numero = 250953, Estado = Constantes.Agencias.ESTADO_DEVUELTO },
                ResolverReenvioSobrante = (o, u, m) => throw new System.InvalidOperationException("no debe llamarse")
            };

            var resultado = await sut.DeleteEnviosAgencia(251026);

            Assert.AreEqual(System.Net.HttpStatusCode.Conflict, (System.Net.HttpStatusCode)resultado.GetType().GetProperty("StatusCode").GetValue(resultado));
        }

        // 17/12/26 (envío 251983): GET …/PuedeBorrarPendiente decide en el servidor (sin llamar a GLS en el test)
        [TestMethod]
        public async Task GetPuedeBorrarPendiente_GlsNoLoTiene_PuedeBorrar()
        {
            var envio = new EnviosAgencia { Numero = 251983, Agencia = Constantes.Agencias.AGENCIA_GLS, CodigoBarras = "6177", Estado = -1, Empresa = "1  " };
            A.CallTo(() => fakeEnvios.FindAsync(251983)).Returns(Task.FromResult(envio));
            var consulta = A.Fake<NestoAPI.Infraestructure.Agencias.Gls.IConsultaExpedicionGls>();
            A.CallTo(() => consulta.ConsultarAsync("6177")).Returns(NestoAPI.Infraestructure.Agencias.Gls.RespuestaExpedicionGls.SinExpedicion);
            A.CallTo(() => consulta.ConsultarAsync("CONTROL")).Returns(NestoAPI.Infraestructure.Agencias.Gls.RespuestaExpedicionGls.LaTiene);
            controller.ComprobacionBorradoGls = new NestoAPI.Infraestructure.Agencias.Gls.ComprobacionBorradoPendienteGls(
                e => Task.FromResult<System.Xml.Linq.XElement>(null), consulta, e => Task.FromResult("CONTROL"));

            var resultado = await controller.GetPuedeBorrarPendiente(251983)
                as OkNegotiatedContentResult<NestoAPI.Infraestructure.Agencias.Gls.PuedeBorrarPendienteDTO>;

            Assert.IsNotNull(resultado);
            Assert.IsTrue(resultado.Content.PuedeBorrar);
            Assert.AreEqual(251983, resultado.Content.Envio);
        }

        [TestMethod]
        public async Task GetPuedeBorrarPendiente_NoExiste_404()
        {
            A.CallTo(() => fakeEnvios.FindAsync(5)).Returns(Task.FromResult((EnviosAgencia)null));

            Assert.IsInstanceOfType(await controller.GetPuedeBorrarPendiente(5), typeof(NotFoundResult));
        }

        // 17/12/26: el reenvío de un original INCIDENTADO dice la salida de verdad (dar por cerrado el original), con su número.
        [TestMethod]
        public async Task DeleteEnviosAgencia_ReenvioConElOriginalIncidentado_DiceQueSeDePorCerradoElOriginal()
        {
            var envio = new EnviosAgencia { Numero = 251026, Estado = -1, Empresa = "1  " };
            A.CallTo(() => fakeEnvios.FindAsync(251026)).Returns(Task.FromResult(envio));
            var sut = new ControllerSinHistoria(db)
            {
                Papel = EnviosAgenciasController.PAPEL_REENVIO_NUEVO,
                Original = new EnviosAgencia { Numero = 250953, Pedido = 900001, Agencia = 1, Estado = Constantes.Agencias.ESTADO_INCIDENTADO },
                ResolverReenvioSobrante = (o, u, m) => throw new System.InvalidOperationException("no debe llamarse")
            };

            var resultado = await sut.DeleteEnviosAgencia(251026);

            Assert.AreEqual(System.Net.HttpStatusCode.Conflict, (System.Net.HttpStatusCode)resultado.GetType().GetProperty("StatusCode").GetValue(resultado));
            object contenido = resultado.GetType().GetProperty("Content").GetValue(resultado);
            string cuerpo = (string)contenido.GetType().GetProperty("Message").GetValue(contenido);
            StringAssert.Contains(cuerpo, "dé por cerrado el envío 250953");
            StringAssert.Contains(cuerpo, "pedido 900001");
            Assert.IsFalse(cuerpo.Contains("Informática"));
            // Sin la clave de la FK: Nesto la cambiaría por su texto fijo y se perdería el número
            Assert.IsFalse(cuerpo.Contains("FK_EnviosAgenciaReenvios"));
            A.CallTo(() => fakeEnvios.Remove(A<EnviosAgencia>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public void MensajeBorrarReenvioNuevo_OriginalDevueltoOEnRepartoPropio_ElDeSiempre()
        {
            Assert.AreEqual(EnviosAgenciasController.MENSAJE_BORRAR_REENVIO_NUEVO, EnviosAgenciasController.MensajeBorrarReenvioNuevo(null));
            Assert.AreEqual(EnviosAgenciasController.MENSAJE_BORRAR_REENVIO_NUEVO, EnviosAgenciasController.MensajeBorrarReenvioNuevo(
                new EnviosAgencia { Numero = 2, Agencia = 1, Estado = Constantes.Agencias.ESTADO_DEVUELTO }));
            // En el reparto propio el cierre a mano NO anula el reenvío (los bultos han vuelto): no se ofrece ese camino
            Assert.AreEqual(EnviosAgenciasController.MENSAJE_BORRAR_REENVIO_NUEVO, EnviosAgenciasController.MensajeBorrarReenvioNuevo(
                new EnviosAgencia { Numero = 2, Agencia = Constantes.Agencias.AGENCIA_REPARTO_PROPIO, Estado = Constantes.Agencias.ESTADO_INCIDENTADO }));
        }

        // Incidencia 1191: un envío de EnviosAgenciaReenvios no se puede borrar (FK); 409 con un mensaje claro en vez del genérico de EF.
        [TestMethod]
        public async Task DeleteEnviosAgencia_EnvioNuevoDeUnReenvio_409ConLaClaveQueReconoceNesto()
        {
            var envio = new EnviosAgencia { Numero = 1, Estado = -1, Empresa = "1  " };
            A.CallTo(() => fakeEnvios.FindAsync(1)).Returns(Task.FromResult(envio));
            var sut = new ControllerSinHistoria(db) { Papel = EnviosAgenciasController.PAPEL_REENVIO_NUEVO };

            var resultado = await sut.DeleteEnviosAgencia(1, permitirEnCurso: true);

            var estado = (System.Net.HttpStatusCode)resultado.GetType().GetProperty("StatusCode").GetValue(resultado);
            object contenido = resultado.GetType().GetProperty("Content").GetValue(resultado);
            Assert.AreEqual(System.Net.HttpStatusCode.Conflict, estado);
            string cuerpo = (string)contenido.GetType().GetProperty("Message").GetValue(contenido);
            StringAssert.Contains(cuerpo, "nació de la decisión de volver a enviar un envío devuelto");
            StringAssert.Contains(cuerpo, "FK_EnviosAgenciaReenvios");
            A.CallTo(() => fakeEnvios.Remove(A<EnviosAgencia>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task DeleteEnviosAgencia_EnvioOrigenDeUnReenvio_409SinLaClaveDelOtroCaso()
        {
            var envio = new EnviosAgencia { Numero = 1, Estado = 2, Empresa = "1  " };
            A.CallTo(() => fakeEnvios.FindAsync(1)).Returns(Task.FromResult(envio));
            var sut = new ControllerSinHistoria(db) { Papel = EnviosAgenciasController.PAPEL_REENVIO_ORIGEN };

            var resultado = await sut.DeleteEnviosAgencia(1, permitirEnCurso: true);

            var estado = (System.Net.HttpStatusCode)resultado.GetType().GetProperty("StatusCode").GetValue(resultado);
            object contenido = resultado.GetType().GetProperty("Content").GetValue(resultado);
            Assert.AreEqual(System.Net.HttpStatusCode.Conflict, estado);
            string cuerpo = (string)contenido.GetType().GetProperty("Message").GetValue(contenido);
            StringAssert.Contains(cuerpo, "es un envío devuelto sobre el que ya se ha decidido qué hacer");
            Assert.IsFalse(cuerpo.Contains("FK_EnviosAgenciaReenvios"));
            A.CallTo(() => fakeEnvios.Remove(A<EnviosAgencia>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task DeleteEnviosAgencia_EtiquetaPendiente_LaElimina()
        {
            // Arrange
            var envio = new EnviosAgencia
            {
                Numero = 1,
                Estado = -1,
                Empresa = "1  "
            };
            A.CallTo(() => fakeEnvios.FindAsync(1)).Returns(Task.FromResult(envio));
            A.CallTo(() => db.SaveChangesAsync()).Returns(Task.FromResult(1));
            var sut = new ControllerSinHistoria(db);

            // Act
            var resultado = await sut.DeleteEnviosAgencia(1);

            // Assert
            Assert.IsInstanceOfType(resultado, typeof(OkNegotiatedContentResult<EnviosAgencia>));
            A.CallTo(() => fakeEnvios.Remove(envio)).MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public async Task DeleteEnviosAgencia_EtiquetaEnCurso_RetornaBadRequest()
        {
            // Arrange
            var envio = new EnviosAgencia
            {
                Numero = 1,
                Estado = 0,
                Empresa = "1  "
            };
            A.CallTo(() => fakeEnvios.FindAsync(1)).Returns(Task.FromResult(envio));

            // Act
            var resultado = await controller.DeleteEnviosAgencia(1);

            // Assert
            Assert.IsInstanceOfType(resultado, typeof(BadRequestErrorMessageResult));
        }

        [TestMethod]
        public async Task DeleteEnviosAgencia_NoExiste_Retorna404()
        {
            // Arrange
            A.CallTo(() => fakeEnvios.FindAsync(1)).Returns(Task.FromResult((EnviosAgencia)null));

            // Act
            var resultado = await controller.DeleteEnviosAgencia(1);

            // Assert
            Assert.IsInstanceOfType(resultado, typeof(NotFoundResult));
        }

        [TestMethod]
        public async Task CrearEtiquetaPendiente_CobrarReembolsoFalse_UsaSentinelNegativo()
        {
            // Arrange
            var pedido = new CabPedidoVta
            {
                Empresa = "1  ",
                Número = 12345,
                Nº_Cliente = "10000",
                Contacto = "0  ",
                LinPedidoVtas = new List<LinPedidoVta>()
            };
            ConfigurarFakeDbSet(fakePedidos, new List<CabPedidoVta> { pedido }.AsQueryable());

            var direccion = new Cliente
            {
                Empresa = "1  ",
                Nº_Cliente = "10000",
                Contacto = "0  ",
                Nombre = "Test",
                PersonasContactoClientes = new List<PersonaContactoCliente>()
            };
            ConfigurarFakeDbSet(fakeClientes, new List<Cliente> { direccion }.AsQueryable());
            ConfigurarFakeDbSet(fakeEnvios, new List<EnviosAgencia>().AsQueryable());

            EnviosAgencia envioCreado = null;
            A.CallTo(() => fakeEnvios.Add(A<EnviosAgencia>.Ignored))
                .Invokes((EnviosAgencia e) => envioCreado = e)
                .ReturnsLazily((EnviosAgencia e) => e);
            A.CallTo(() => db.SaveChangesAsync()).Returns(Task.FromResult(1));

            var request = new CrearEtiquetaPendienteDTO
            {
                Empresa = "1  ",
                Pedido = 12345,
                Agencia = 3,
                Retorno = 1,
                CobrarReembolso = false
            };

            // Act
            await controller.CrearEtiquetaPendiente(request);

            // Assert
            Assert.IsNotNull(envioCreado);
            Assert.AreEqual(Constantes.Agencias.REEMBOLSO_NO_COBRAR, envioCreado.Reembolso);
        }

        [TestMethod]
        public async Task CrearEtiquetaPendiente_ImporteReembolsoFijado_UsaImporteFijado()
        {
            // Arrange
            var pedido = new CabPedidoVta
            {
                Empresa = "1  ",
                Número = 12345,
                Nº_Cliente = "10000",
                Contacto = "0  ",
                LinPedidoVtas = new List<LinPedidoVta>()
            };
            ConfigurarFakeDbSet(fakePedidos, new List<CabPedidoVta> { pedido }.AsQueryable());

            var direccion = new Cliente
            {
                Empresa = "1  ",
                Nº_Cliente = "10000",
                Contacto = "0  ",
                Nombre = "Test",
                PersonasContactoClientes = new List<PersonaContactoCliente>()
            };
            ConfigurarFakeDbSet(fakeClientes, new List<Cliente> { direccion }.AsQueryable());
            ConfigurarFakeDbSet(fakeEnvios, new List<EnviosAgencia>().AsQueryable());

            EnviosAgencia envioCreado = null;
            A.CallTo(() => fakeEnvios.Add(A<EnviosAgencia>.Ignored))
                .Invokes((EnviosAgencia e) => envioCreado = e)
                .ReturnsLazily((EnviosAgencia e) => e);
            A.CallTo(() => db.SaveChangesAsync()).Returns(Task.FromResult(1));

            var request = new CrearEtiquetaPendienteDTO
            {
                Empresa = "1  ",
                Pedido = 12345,
                Agencia = 3,
                Retorno = 1,
                CobrarReembolso = true,
                ImporteReembolso = 150.50M
            };

            // Act
            await controller.CrearEtiquetaPendiente(request);

            // Assert
            Assert.IsNotNull(envioCreado);
            Assert.AreEqual(150.50M, envioCreado.Reembolso);
        }

        // NestoAPI#365: sin importe fijado, el reembolso sale del pedido (mismo cálculo que Agencias)
        [TestMethod]
        public async Task CrearEtiquetaPendiente_PedidoEnEfectivoConPicking_CobraElTotalContraReembolso()
        {
            var pedido = PedidoConLinea(formaPago: Constantes.FormasPago.EFECTIVO, ccc: null, total: 121M);
            EnviosAgencia envioCreado = PrepararCreacion(pedido);

            await controller.CrearEtiquetaPendiente(new CrearEtiquetaPendienteDTO { Empresa = "1  ", Pedido = 12345, Agencia = 3, Retorno = 1 });

            envioCreado = _envioCreado;
            Assert.IsNotNull(envioCreado);
            Assert.AreEqual(121M, envioCreado.Reembolso, "pedido de 121 EUR en efectivo: la agencia tiene que cobrar 121, no 0");
        }

        [TestMethod]
        public async Task CrearEtiquetaPendiente_PedidoConTarjeta_NoCobraReembolso()
        {
            var pedido = PedidoConLinea(formaPago: Constantes.FormasPago.TARJETA, ccc: null, total: 121M);
            PrepararCreacion(pedido);

            await controller.CrearEtiquetaPendiente(new CrearEtiquetaPendienteDTO { Empresa = "1  ", Pedido = 12345, Agencia = 3, Retorno = 1 });

            Assert.IsNotNull(_envioCreado);
            Assert.AreEqual(0M, _envioCreado.Reembolso, "con tarjeta no hay contra reembolso");
        }

        private EnviosAgencia _envioCreado;

        private static CabPedidoVta PedidoConLinea(string formaPago, string ccc, decimal total)
        {
            return new CabPedidoVta
            {
                Empresa = "1  ",
                Número = 12345,
                Nº_Cliente = "10000",
                IVA = "G21", // NestoAPI#718: sin IVA se facturaría por Global
                Contacto = "0  ",
                Forma_Pago = formaPago,
                PlazosPago = "CONTADO",
                CCC = ccc,
                MantenerJunto = false,
                LinPedidoVtas = new List<LinPedidoVta>
                {
                    new LinPedidoVta { Estado = Constantes.EstadosLineaVenta.EN_CURSO, Picking = 1, Total = total }
                }
            };
        }

        private EnviosAgencia PrepararCreacion(CabPedidoVta pedido)
        {
            ConfigurarFakeDbSet(fakePedidos, new List<CabPedidoVta> { pedido }.AsQueryable());
            var direccion = new Cliente
            {
                Empresa = "1  ",
                Nº_Cliente = "10000",
                Contacto = "0  ",
                Nombre = "Test",
                CodPostal = "28001",
                PersonasContactoClientes = new List<PersonaContactoCliente>()
            };
            ConfigurarFakeDbSet(fakeClientes, new List<Cliente> { direccion }.AsQueryable());
            ConfigurarFakeDbSet(fakeEnvios, new List<EnviosAgencia>().AsQueryable());
            _envioCreado = null;
            A.CallTo(() => fakeEnvios.Add(A<EnviosAgencia>.Ignored))
                .Invokes((EnviosAgencia e) => _envioCreado = e)
                .ReturnsLazily((EnviosAgencia e) => e);
            A.CallTo(() => db.SaveChangesAsync()).Returns(Task.FromResult(1));
            return _envioCreado;
        }

        [TestMethod]
        public async Task CrearEtiquetaPendiente_SinEspecificarReembolso_DefaultAutoCalc()
        {
            // Arrange
            var pedido = new CabPedidoVta
            {
                Empresa = "1  ",
                Número = 12345,
                Nº_Cliente = "10000",
                Contacto = "0  ",
                LinPedidoVtas = new List<LinPedidoVta>()
            };
            ConfigurarFakeDbSet(fakePedidos, new List<CabPedidoVta> { pedido }.AsQueryable());

            var direccion = new Cliente
            {
                Empresa = "1  ",
                Nº_Cliente = "10000",
                Contacto = "0  ",
                Nombre = "Test",
                PersonasContactoClientes = new List<PersonaContactoCliente>()
            };
            ConfigurarFakeDbSet(fakeClientes, new List<Cliente> { direccion }.AsQueryable());
            ConfigurarFakeDbSet(fakeEnvios, new List<EnviosAgencia>().AsQueryable());

            EnviosAgencia envioCreado = null;
            A.CallTo(() => fakeEnvios.Add(A<EnviosAgencia>.Ignored))
                .Invokes((EnviosAgencia e) => envioCreado = e)
                .ReturnsLazily((EnviosAgencia e) => e);
            A.CallTo(() => db.SaveChangesAsync()).Returns(Task.FromResult(1));

            var request = new CrearEtiquetaPendienteDTO
            {
                Empresa = "1  ",
                Pedido = 12345,
                Agencia = 3,
                Retorno = 1
            };

            // Act
            await controller.CrearEtiquetaPendiente(request);

            // Assert
            Assert.IsNotNull(envioCreado);
            Assert.AreEqual(0M, envioCreado.Reembolso);
        }

        [TestMethod]
        public async Task ActualizarDireccionEtiqueta_EtiquetaPendiente_ActualizaDireccion()
        {
            // Arrange
            var envio = new EnviosAgencia
            {
                Numero = 1,
                Empresa = "1  ",
                Pedido = 12345,
                Estado = -1,
                Contacto = "0  ",
                Nombre = "Direccion Antigua",
                Direccion = "Calle Vieja 1"
            };
            A.CallTo(() => fakeEnvios.FindAsync(1)).Returns(Task.FromResult(envio));

            var nuevaDireccion = new Cliente
            {
                Empresa = "1  ",
                Nº_Cliente = "10000",
                Contacto = "1  ",
                Nombre = "Nueva Direccion",
                Dirección = "Calle Nueva 5",
                CodPostal = "28002",
                Población = "Barcelona",
                Provincia = "Barcelona",
                Teléfono = "934567890/612345678",
                PersonasContactoClientes = new List<PersonaContactoCliente>
                {
                    new PersonaContactoCliente { Cargo = 26, CorreoElectrónico = "nueva@test.com" }
                }
            };
            ConfigurarFakeDbSet(fakeClientes, new List<Cliente> { nuevaDireccion }.AsQueryable());

            A.CallTo(() => db.SaveChangesAsync()).Returns(Task.FromResult(1));

            var request = new ActualizarDireccionEtiquetaDTO
            {
                Empresa = "1  ",
                Cliente = "10000",
                Contacto = "1  "
            };

            // Act
            var resultado = await controller.ActualizarDireccionEtiqueta(1, request);

            // Assert
            Assert.IsInstanceOfType(resultado, typeof(OkNegotiatedContentResult<EnvioAgenciaDTO>));
            Assert.AreEqual("1  ", envio.Contacto);
            Assert.AreEqual("Nueva Direccion", envio.Nombre);
            Assert.AreEqual("Calle Nueva 5", envio.Direccion);
            Assert.AreEqual("28002", envio.CodPostal);
            Assert.AreEqual("Barcelona", envio.Poblacion);
            Assert.AreEqual("934567890", envio.Telefono);
            Assert.AreEqual("612345678", envio.Movil);
            Assert.AreEqual("nueva@test.com", envio.Email);
        }

        [TestMethod]
        public async Task ActualizarDireccionEtiqueta_EtiquetaEnCurso_RetornaBadRequest()
        {
            // Arrange
            var envio = new EnviosAgencia
            {
                Numero = 1,
                Empresa = "1  ",
                Estado = 0
            };
            A.CallTo(() => fakeEnvios.FindAsync(1)).Returns(Task.FromResult(envio));

            var request = new ActualizarDireccionEtiquetaDTO
            {
                Empresa = "1  ",
                Cliente = "10000",
                Contacto = "1  "
            };

            // Act
            var resultado = await controller.ActualizarDireccionEtiqueta(1, request);

            // Assert
            Assert.IsInstanceOfType(resultado, typeof(BadRequestErrorMessageResult));
        }

        [TestMethod]
        public async Task ActualizarDireccionEtiqueta_NoExiste_Retorna404()
        {
            // Arrange
            A.CallTo(() => fakeEnvios.FindAsync(1)).Returns(Task.FromResult((EnviosAgencia)null));

            var request = new ActualizarDireccionEtiquetaDTO
            {
                Empresa = "1  ",
                Cliente = "10000",
                Contacto = "1  "
            };

            // Act
            var resultado = await controller.ActualizarDireccionEtiqueta(1, request);

            // Assert
            Assert.IsInstanceOfType(resultado, typeof(NotFoundResult));
        }

        [TestMethod]
        public void GuardaReembolso_EstadoEnCursoConReembolsoNegativo_ConvierteACero()
        {
            // La guarda del PUT: si Estado >= EN_CURSO y Reembolso < 0, convierte a 0
            var envio = new EnviosAgencia { Estado = 0, Reembolso = Constantes.Agencias.REEMBOLSO_NO_COBRAR };

            // Act - simula la guarda del PUT
            if (envio.Estado >= Constantes.Agencias.ESTADO_EN_CURSO && envio.Reembolso < 0)
            {
                envio.Reembolso = 0;
            }

            // Assert
            Assert.AreEqual(0M, envio.Reembolso);
        }

        [TestMethod]
        public void GuardaReembolso_EstadoPendienteConReembolsoNegativo_MantieneNegativo()
        {
            var envio = new EnviosAgencia { Estado = -1, Reembolso = Constantes.Agencias.REEMBOLSO_NO_COBRAR };

            if (envio.Estado >= Constantes.Agencias.ESTADO_EN_CURSO && envio.Reembolso < 0)
            {
                envio.Reembolso = 0;
            }

            Assert.AreEqual(Constantes.Agencias.REEMBOLSO_NO_COBRAR, envio.Reembolso);
        }

        [TestMethod]
        public void GuardaReembolso_EstadoEnCursoConReembolsoPositivo_MantienePositivo()
        {
            var envio = new EnviosAgencia { Estado = 0, Reembolso = 150.50M };

            if (envio.Estado >= Constantes.Agencias.ESTADO_EN_CURSO && envio.Reembolso < 0)
            {
                envio.Reembolso = 0;
            }

            Assert.AreEqual(150.50M, envio.Reembolso);
        }

        [TestMethod]
        public void GuardaReembolso_EstadoEnCursoConReembolsoCero_MantieneCero()
        {
            // Reembolso = 0 (auto-calc) no debe convertirse
            var envio = new EnviosAgencia { Estado = 0, Reembolso = 0M };

            if (envio.Estado >= Constantes.Agencias.ESTADO_EN_CURSO && envio.Reembolso < 0)
            {
                envio.Reembolso = 0;
            }

            Assert.AreEqual(0M, envio.Reembolso);
        }

        [TestMethod]
        public async Task CrearEtiquetaPendiente_AgenciaGLS_DefaultsBusinessParcelEconomy()
        {
            // Arrange
            var envioCreado = await CrearEtiquetaConAgenciaYCodPostal(Constantes.Agencias.AGENCIA_GLS, "28001");

            // Assert
            Assert.AreEqual((short)96, envioCreado.Servicio); // BusinessParcel
            Assert.AreEqual((short)18, envioCreado.Horario);  // Economy
            Assert.AreEqual(34, envioCreado.Pais);             // España
        }

        [TestMethod]
        public async Task CrearEtiquetaPendiente_AgenciaSending_DefaultsExpressNormal()
        {
            // Arrange
            var envioCreado = await CrearEtiquetaConAgenciaYCodPostal(Constantes.Agencias.AGENCIA_SENDING, "28001");

            // Assert
            Assert.AreEqual((short)1, envioCreado.Servicio); // Send Express
            Assert.AreEqual((short)1, envioCreado.Horario);  // Normal
            Assert.AreEqual(34, envioCreado.Pais);
        }

        [TestMethod]
        public async Task CrearEtiquetaPendiente_FechaEntrega_UsaFechaPedido()
        {
            // Arrange
            var fechaPedido = new System.DateTime(2026, 3, 15);
            var pedido = new CabPedidoVta
            {
                Empresa = "1  ",
                Número = 12345,
                Nº_Cliente = "10000",
                Contacto = "0  ",
                Fecha = fechaPedido,
                LinPedidoVtas = new List<LinPedidoVta>()
            };
            ConfigurarFakeDbSet(fakePedidos, new List<CabPedidoVta> { pedido }.AsQueryable());

            var direccion = new Cliente
            {
                Empresa = "1  ",
                Nº_Cliente = "10000",
                Contacto = "0  ",
                Nombre = "Test",
                CodPostal = "28001",
                PersonasContactoClientes = new List<PersonaContactoCliente>()
            };
            ConfigurarFakeDbSet(fakeClientes, new List<Cliente> { direccion }.AsQueryable());
            ConfigurarFakeDbSet(fakeEnvios, new List<EnviosAgencia>().AsQueryable());

            EnviosAgencia envioCreado = null;
            A.CallTo(() => fakeEnvios.Add(A<EnviosAgencia>.Ignored))
                .Invokes((EnviosAgencia e) => envioCreado = e)
                .ReturnsLazily((EnviosAgencia e) => e);
            A.CallTo(() => db.SaveChangesAsync()).Returns(Task.FromResult(1));

            var request = new CrearEtiquetaPendienteDTO
            {
                Empresa = "1  ",
                Pedido = 12345,
                Agencia = 1,
                Retorno = 1
            };

            // Act
            await controller.CrearEtiquetaPendiente(request);

            // Assert
            Assert.IsNotNull(envioCreado);
            Assert.AreEqual(fechaPedido, envioCreado.FechaEntrega);
        }

        [TestMethod]
        public async Task CrearEtiquetaPendiente_Bultos_SiempreCero()
        {
            // Arrange
            var envioCreado = await CrearEtiquetaConAgenciaYCodPostal(Constantes.Agencias.AGENCIA_GLS, "28001");

            // Assert
            Assert.AreEqual((short)0, envioCreado.Bultos);
        }

        private async Task<EnviosAgencia> CrearEtiquetaConAgenciaYCodPostal(int agencia, string codPostal)
        {
            var pedido = new CabPedidoVta
            {
                Empresa = "1  ",
                Número = 12345,
                Nº_Cliente = "10000",
                Contacto = "0  ",
                LinPedidoVtas = new List<LinPedidoVta>()
            };
            ConfigurarFakeDbSet(fakePedidos, new List<CabPedidoVta> { pedido }.AsQueryable());

            var direccion = new Cliente
            {
                Empresa = "1  ",
                Nº_Cliente = "10000",
                Contacto = "0  ",
                Nombre = "Test",
                CodPostal = codPostal,
                PersonasContactoClientes = new List<PersonaContactoCliente>()
            };
            ConfigurarFakeDbSet(fakeClientes, new List<Cliente> { direccion }.AsQueryable());
            ConfigurarFakeDbSet(fakeEnvios, new List<EnviosAgencia>().AsQueryable());

            EnviosAgencia envioCreado = null;
            A.CallTo(() => fakeEnvios.Add(A<EnviosAgencia>.Ignored))
                .Invokes((EnviosAgencia e) => envioCreado = e)
                .ReturnsLazily((EnviosAgencia e) => e);
            A.CallTo(() => db.SaveChangesAsync()).Returns(Task.FromResult(1));

            var request = new CrearEtiquetaPendienteDTO
            {
                Empresa = "1  ",
                Pedido = 12345,
                Agencia = agencia,
                // NestoAPI#546: sin retorno, que CEX y Canteras no tienen (su catálogo solo admite el 0).
                Retorno = 0
            };

            await controller.CrearEtiquetaPendiente(request);
            Assert.IsNotNull(envioCreado, "No se creó el envío");
            return envioCreado;
        }

        #region NestoAPI#204 — Canarias / Canteras

        [TestMethod]
        public async Task CrearEtiquetaPendiente_AgenciaCEX_RetornaBadRequestPorqueYaNoSeUsa()
        {
            // NestoAPI#595 (20/10/26): Correos Express se quitó (antes #204 la rechazaba solo para Canarias).
            foreach (string codPostal in new[] { "28001", "35001" })
            {
                var resultado = await IntentarCrearEtiqueta(
                    agencia: Constantes.Agencias.AGENCIA_CORREOS_EXPRESS,
                    codPostal: codPostal,
                    lineas: ProductoDe(500m));

                var badRequest = resultado as BadRequestErrorMessageResult;
                Assert.IsNotNull(badRequest, $"CEX a {codPostal} debe devolver BadRequest");
                Assert.AreEqual(EnviosAgenciasController.MENSAJE_CORREOS_EXPRESS_RETIRADA, badRequest.Message);
            }
        }

        [TestMethod]
        public async Task CrearEtiquetaPendiente_AgenciaCanteras_CodigoPostalNoCanarias_RetornaBadRequest()
        {
            // Canteras solo opera en Canarias.
            var resultado = await IntentarCrearEtiqueta(
                agencia: Constantes.Agencias.AGENCIA_CANTERAS,
                codPostal: "28001",
                lineas: ProductoDe(500m));

            var badRequest = resultado as BadRequestErrorMessageResult;
            Assert.IsNotNull(badRequest);
            StringAssert.Contains(badRequest.Message, "Canarias",
                "El mensaje debe explicar que Canteras solo opera en Canarias.");
        }

        [TestMethod]
        public async Task CrearEtiquetaPendiente_AgenciaCanteras_ImporteBajoSinPortes_RetornaBadRequest()
        {
            // Canarias por Canteras exige importe ≥ IMPORTE_MINIMO_CANARIAS (400€) o portes ≥ Portes.CANARIAS (100€).
            var resultado = await IntentarCrearEtiqueta(
                agencia: Constantes.Agencias.AGENCIA_CANTERAS,
                codPostal: "35001",
                lineas: ProductoDe(50m));

            var badRequest = resultado as BadRequestErrorMessageResult;
            Assert.IsNotNull(badRequest);
            StringAssert.Contains(badRequest.Message, "400",
                "El mensaje debe explicar el mínimo (400€).");
        }

        [TestMethod]
        public async Task CrearEtiquetaPendiente_AgenciaCanteras_ImporteSuficiente_CreaEtiqueta()
        {
            // Importe del pedido ≥ 400€: Canteras OK.
            var resultado = await IntentarCrearEtiqueta(
                agencia: Constantes.Agencias.AGENCIA_CANTERAS,
                codPostal: "35001",
                lineas: ProductoDe(450m));

            Assert.IsInstanceOfType(resultado, typeof(CreatedNegotiatedContentResult<NestoAPI.Models.EnvioAgenciaDTO>),
                "Importe ≥ 400€ debe crear la etiqueta sin error.");
        }

        [TestMethod]
        public async Task CrearEtiquetaPendiente_AgenciaCanteras_ConLineaPortesCanarias_CreaEtiqueta()
        {
            // Importe bajo pero con línea de portes Canarias (100€): Canteras OK.
            var lineas = new List<LinPedidoVta>
            {
                LineaProducto(50m),
                LineaPortes(Constantes.Portes.CANARIAS)
            };
            var resultado = await IntentarCrearEtiqueta(
                agencia: Constantes.Agencias.AGENCIA_CANTERAS,
                codPostal: "35001",
                lineas: lineas);

            Assert.IsInstanceOfType(resultado, typeof(CreatedNegotiatedContentResult<NestoAPI.Models.EnvioAgenciaDTO>),
                "Con línea de portes Canarias (100€) debe crear la etiqueta aunque el importe sea bajo.");
        }

        [TestMethod]
        public async Task CrearEtiquetaPendiente_AgenciaCanteras_CobrarReembolsoTrue_RetornaBadRequest()
        {
            // Canteras no admite contra reembolso (operativa manual sin cobro).
            var resultado = await IntentarCrearEtiqueta(
                agencia: Constantes.Agencias.AGENCIA_CANTERAS,
                codPostal: "35001",
                lineas: ProductoDe(500m),
                cobrarReembolso: true,
                importeReembolso: 100m);

            var badRequest = resultado as BadRequestErrorMessageResult;
            Assert.IsNotNull(badRequest);
            StringAssert.Contains(badRequest.Message, "reembolso",
                "El mensaje debe explicar que Canteras no admite contra reembolso.");
        }

        private async Task<System.Web.Http.IHttpActionResult> IntentarCrearEtiqueta(
            int agencia, string codPostal, List<LinPedidoVta> lineas,
            bool cobrarReembolso = false, decimal? importeReembolso = null)
        {
            var pedido = new CabPedidoVta
            {
                Empresa = "1  ",
                Número = 12345,
                Nº_Cliente = "10000",
                Contacto = "0  ",
                LinPedidoVtas = lineas
            };
            ConfigurarFakeDbSet(fakePedidos, new List<CabPedidoVta> { pedido }.AsQueryable());

            var direccion = new Cliente
            {
                Empresa = "1  ",
                Nº_Cliente = "10000",
                Contacto = "0  ",
                Nombre = "Cliente Test",
                CodPostal = codPostal,
                PersonasContactoClientes = new List<PersonaContactoCliente>()
            };
            ConfigurarFakeDbSet(fakeClientes, new List<Cliente> { direccion }.AsQueryable());
            ConfigurarFakeDbSet(fakeEnvios, new List<EnviosAgencia>().AsQueryable());

            A.CallTo(() => fakeEnvios.Add(A<EnviosAgencia>.Ignored))
                .ReturnsLazily((EnviosAgencia e) => e);
            A.CallTo(() => db.SaveChangesAsync()).Returns(Task.FromResult(1));

            var request = new CrearEtiquetaPendienteDTO
            {
                Empresa = "1  ",
                Pedido = 12345,
                Agencia = agencia,
                // NestoAPI#546: sin retorno, que CEX y Canteras no tienen (su catálogo solo admite el 0).
                Retorno = 0,
                CobrarReembolso = cobrarReembolso,
                ImporteReembolso = importeReembolso
            };

            return await controller.CrearEtiquetaPendiente(request);
        }

        private static List<LinPedidoVta> ProductoDe(decimal baseImponible)
        {
            return new List<LinPedidoVta> { LineaProducto(baseImponible) };
        }

        private static LinPedidoVta LineaProducto(decimal baseImponible)
        {
            return new LinPedidoVta
            {
                TipoLinea = Constantes.TiposLineaVenta.PRODUCTO,
                Producto = "PROD1",
                Cantidad = 1,
                Precio = baseImponible,
                Base_Imponible = baseImponible,
                Estado = Constantes.EstadosLineaVenta.EN_CURSO
            };
        }

        private static LinPedidoVta LineaPortes(decimal importe)
        {
            return new LinPedidoVta
            {
                TipoLinea = Constantes.TiposLineaVenta.CUENTA_CONTABLE,
                Producto = Constantes.Cuentas.CUENTA_PORTES_CEX,
                Texto = "Portes",
                Cantidad = 1,
                Precio = importe,
                Base_Imponible = importe,
                Estado = Constantes.EstadosLineaVenta.EN_CURSO
            };
        }

        #endregion

        #region NestoAPI#310: aviso "Recoger producto" en comentarios de ruta

        private CabPedidoVta _pedidoRecogida;
        private EnviosAgencia _envioRecogida;

        private CrearEtiquetaPendienteDTO PrepararEscenarioRecogida(string comentariosPedido, short retorno)
        {
            _pedidoRecogida = new CabPedidoVta
            {
                Empresa = "1  ",
                Número = 12345,
                Nº_Cliente = "10000",
                Contacto = "0  ",
                Comentarios = comentariosPedido,
                LinPedidoVtas = new List<LinPedidoVta>()
            };
            ConfigurarFakeDbSet(fakePedidos, new List<CabPedidoVta> { _pedidoRecogida }.AsQueryable());

            var direccion = new Cliente
            {
                Empresa = "1  ",
                Nº_Cliente = "10000",
                Contacto = "0  ",
                Nombre = "Cliente Test",
                Dirección = "Calle Mayor 1",
                CodPostal = "28001",
                Población = "Madrid",
                Provincia = "Madrid",
                Teléfono = "911234567",
                PersonasContactoClientes = new List<PersonaContactoCliente>
                {
                    new PersonaContactoCliente { Cargo = 26, CorreoElectrónico = "agencia@test.com" }
                }
            };
            ConfigurarFakeDbSet(fakeClientes, new List<Cliente> { direccion }.AsQueryable());
            ConfigurarFakeDbSet(fakeEnvios, new List<EnviosAgencia>().AsQueryable());

            _envioRecogida = null;
            A.CallTo(() => fakeEnvios.Add(A<EnviosAgencia>.Ignored))
                .Invokes((EnviosAgencia e) => _envioRecogida = e)
                .ReturnsLazily((EnviosAgencia e) => e);
            A.CallTo(() => db.SaveChangesAsync()).Returns(Task.FromResult(1));

            return new CrearEtiquetaPendienteDTO
            {
                Empresa = "1  ",
                Pedido = 12345,
                Agencia = 3,
                Retorno = retorno
            };
        }

        [TestMethod]
        public async Task CrearEtiquetaPendiente_ConRetorno_AnadeRecogerProductoALosComentariosSinPisarlos()
        {
            var request = PrepararEscenarioRecogida("Dejar en portería", retorno: 1);

            _ = await controller.CrearEtiquetaPendiente(request);

            Assert.AreEqual("Dejar en portería. Recoger producto", _pedidoRecogida.Comentarios);
            StringAssert.Contains(_envioRecogida.Observaciones, "Recoger producto");
        }

        [TestMethod]
        public async Task CrearEtiquetaPendiente_ConRetorno_NoDuplicaElAvisoSiYaEstaba()
        {
            var request = PrepararEscenarioRecogida("Pasarán a RECOGER PRODUCTO usado", retorno: 1);

            _ = await controller.CrearEtiquetaPendiente(request);

            Assert.AreEqual("Pasarán a RECOGER PRODUCTO usado", _pedidoRecogida.Comentarios);
        }

        [TestMethod]
        public async Task CrearEtiquetaPendiente_SinRetorno_NoTocaLosComentarios()
        {
            var request = PrepararEscenarioRecogida("Dejar en portería", retorno: 0);

            _ = await controller.CrearEtiquetaPendiente(request);

            Assert.AreEqual("Dejar en portería", _pedidoRecogida.Comentarios);
        }

        [TestMethod]
        public async Task CrearEtiquetaPendiente_ConRetornoYComentariosVacios_QuedaSoloElAviso()
        {
            var request = PrepararEscenarioRecogida(null, retorno: 1);

            _ = await controller.CrearEtiquetaPendiente(request);

            Assert.AreEqual("Recoger producto", _pedidoRecogida.Comentarios);
        }

        [TestMethod]
        public async Task CrearEtiquetaPendiente_ComentariosLargos_ObservacionesSeTruncaA80()
        {
            // NestoAPI#309: Observaciones es varchar(80); sin truncar, SaveChanges petaba con
            // DbEntityValidationException cuando los comentarios del pedido eran más largos.
            string comentariosLargos = new string('X', 100);
            var request = PrepararEscenarioRecogida(comentariosLargos, retorno: 0);

            _ = await controller.CrearEtiquetaPendiente(request);

            Assert.AreEqual(80, _envioRecogida.Observaciones.Length);
        }

        #endregion

        // ---- NestoAPI#494 (28/09/26): «Recoger producto» con la agencia del comparador ----

        private EnviosAgencia CrearConCodigoPostal(string codPostal, int agencia, short retorno)
        {
            ConfigurarFakeDbSet(fakePedidos, new List<CabPedidoVta>
            {
                new CabPedidoVta { Empresa = "1  ", Número = 12345, Nº_Cliente = "10000", Contacto = "0  ", LinPedidoVtas = new List<LinPedidoVta>() }
            }.AsQueryable());
            ConfigurarFakeDbSet(fakeClientes, new List<Cliente>
            {
                new Cliente
                {
                    Empresa = "1  ", Nº_Cliente = "10000", Contacto = "0  ", Nombre = "Cliente Test", Dirección = "Calle Mayor 1",
                    CodPostal = codPostal, Población = "Pueblo", Provincia = "Provincia", Teléfono = "911234567",
                    PersonasContactoClientes = new List<PersonaContactoCliente>()
                }
            }.AsQueryable());
            EnviosAgencia creado = null;
            A.CallTo(() => fakeEnvios.Add(A<EnviosAgencia>.Ignored)).Invokes((EnviosAgencia e) => creado = e).ReturnsLazily((EnviosAgencia e) => e);
            A.CallTo(() => db.SaveChangesAsync()).Returns(Task.FromResult(1));
            _ = controller.CrearEtiquetaPendiente(new CrearEtiquetaPendienteDTO
            {
                Empresa = "1  ", Pedido = 12345, Agencia = agencia, Retorno = retorno, CobrarReembolso = false
            }).GetAwaiter().GetResult();
            return creado;
        }

        private void ComparadorConGLSYCTT()
        {
            var registro = A.Fake<NestoAPI.Infraestructure.Agencias.Tarifas.IRegistroTarifas>();
            A.CallTo(() => registro.Todas()).Returns(new NestoAPI.Infraestructure.Agencias.Tarifas.ITarifaAgencia[]
            {
                new NestoAPI.Infraestructure.Agencias.Tarifas.TarifaGLSBusinessParcel(),
                new NestoAPI.Infraestructure.Agencias.Tarifas.TarifaCTT48h()
            });
            var fuel = A.Fake<NestoAPI.Infraestructure.Agencias.Tarifas.IProveedorRecargoCombustible>();
            A.CallTo(() => fuel.RecargoCombustible(A<string>._, A<int>._)).Returns(0m);
            controller.ComparadorParaPendientes = () => new NestoAPI.Infraestructure.Agencias.Tarifas.ComparadorAgencias(registro, fuel);
        }

        [TestMethod]
        public void RecogerProducto_SinAgencia_LaEligeElComparadorEnModoEnvioYRetorno()
        {
            ComparadorConGLSYCTT();

            // En Madrid, envío + retorno: CTT (2 × 2,66) gana a GLS (2 × 3,10). (La creación completa con CTT no
            // se puede probar aquí: su perfil lee CTTZonasActivas directamente de la BD.)
            int elegida = controller.ElegirAgenciaPendiente(new CrearEtiquetaPendienteDTO { Empresa = "1  ", Pedido = 12345, Retorno = 1 }, "28001", 0m);

            Assert.AreEqual(13, elegida);
        }

        [TestMethod]
        public void RecogerProducto_SinAgenciaYNadieConPrecio_GLSComoSiempre()
        {
            var registro = A.Fake<NestoAPI.Infraestructure.Agencias.Tarifas.IRegistroTarifas>();
            A.CallTo(() => registro.Todas()).Returns(new NestoAPI.Infraestructure.Agencias.Tarifas.ITarifaAgencia[0]);
            controller.ComparadorParaPendientes = () => new NestoAPI.Infraestructure.Agencias.Tarifas.ComparadorAgencias(
                registro, A.Fake<NestoAPI.Infraestructure.Agencias.Tarifas.IProveedorRecargoCombustible>());

            EnviosAgencia creado = CrearConCodigoPostal("28001", 0, 2);

            Assert.IsNotNull(creado);
            Assert.AreEqual(1, creado.Agencia);
        }

        [TestMethod]
        public void RecogerProducto_ConAgenciaConcreta_NoPreguntaAlComparador()
        {
            bool preguntado = false;
            controller.ComparadorParaPendientes = () => { preguntado = true; return null; };

            EnviosAgencia creado = CrearConCodigoPostal("28001", 1, 1);

            Assert.AreEqual(1, creado.Agencia);
            Assert.IsFalse(preguntado);
        }

        [TestMethod]
        public void RecogerProducto_RetornoQueLaAgenciaNoTiene_NoCreaLaEtiqueta()
        {
            // NestoAPI#546: el retorno viene del cliente; GLS solo tiene 0, 1 y 2.
            EnviosAgencia creado = CrearConCodigoPostal("28001", 1, 3);

            Assert.IsNull(creado);
            A.CallTo(() => db.SaveChangesAsync()).MustNotHaveHappened();
        }

        [TestMethod]
        public void ModoSegunRetorno()
        {
            Assert.AreEqual(NestoAPI.Infraestructure.Agencias.Tarifas.ModoComparacionAgencia.EnvioYRetorno, EnviosAgenciasController.ModoSegunRetorno(1));
            Assert.AreEqual(NestoAPI.Infraestructure.Agencias.Tarifas.ModoComparacionAgencia.Retorno, EnviosAgenciasController.ModoSegunRetorno(2));
            Assert.AreEqual(NestoAPI.Infraestructure.Agencias.Tarifas.ModoComparacionAgencia.Envio, EnviosAgenciasController.ModoSegunRetorno(0));
        }

        #region Helpers

        private void ConfigurarFakeDbSet<T>(DbSet<T> fakeDbSet, IQueryable<T> data) where T : class
        {
            A.CallTo(() => ((IDbAsyncEnumerable<T>)fakeDbSet).GetAsyncEnumerator())
                .Returns(new TestDbAsyncEnumerator<T>(data.GetEnumerator()));
            A.CallTo(() => ((IQueryable<T>)fakeDbSet).Provider)
                .Returns(new TestDbAsyncQueryProvider<T>(data.Provider));
            A.CallTo(() => ((IQueryable<T>)fakeDbSet).Expression).Returns(data.Expression);
            A.CallTo(() => ((IQueryable<T>)fakeDbSet).ElementType).Returns(data.ElementType);
            A.CallTo(() => ((IQueryable<T>)fakeDbSet).GetEnumerator()).Returns(data.GetEnumerator());
        }

        #endregion
    }
}
