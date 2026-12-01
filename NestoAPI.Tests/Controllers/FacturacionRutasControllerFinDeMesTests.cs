using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Security.Claims;
using System.Threading.Tasks;
using System.Web.Http.Results;
using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Controllers;
using NestoAPI.Infraestructure.Facturas.Agrupacion;
using NestoAPI.Infraestructure.Pedidos;
using NestoAPI.Models;
using NestoAPI.Models.Facturas;
using static NestoAPI.Tests.Infrastructure.Facturas.Agrupacion.EstrategiaAgrupacionFinDeMesTests;

namespace NestoAPI.Tests.Controllers
{
    /// <summary>
    /// NestoAPI#727: tests del endpoint POST api/FacturacionRutas/FinDeMes (permisos, interruptor y parámetros). Sugerencia 1522:
    /// excluidos, vista previa (FinDeMes/Previa), grupos confirmados y la preferencia por cliente (FinDeMes/Clientes).
    /// </summary>
    [TestClass]
    public class FacturacionRutasControllerFinDeMesTests
    {
        private NVEntities db;
        private IServicioFacturarFinDeMes servicioFinDeMes;
        private IRepositorioClientesFinDeMes preferencias;

        [TestInitialize]
        public void Setup()
        {
            db = A.Fake<NVEntities>();
            ConfigurarDbSet(s => A.CallTo(() => db.Clientes).Returns(s), new List<Cliente>
            {
                new Cliente { Empresa = "1", Nº_Cliente = "40183", Contacto = "0  ", ClientePrincipal = true },
                new Cliente { Empresa = "1", Nº_Cliente = "40186", Contacto = "0", ClientePrincipal = true },
                new Cliente { Empresa = "1", Nº_Cliente = "2341", Contacto = "0", ClientePrincipal = true },
                new Cliente { Empresa = "1", Nº_Cliente = "2341", Contacto = "2", ClientePrincipal = false }
            });
            servicioFinDeMes = A.Fake<IServicioFacturarFinDeMes>();
            A.CallTo(() => servicioFinDeMes.Facturar(A<OpcionesFinDeMes>._, A<string>._))
                .Returns(Task.FromResult(new ResultadoFacturacionFinDeMes()));
            A.CallTo(() => servicioFinDeMes.Previa(A<OpcionesFinDeMes>._)).Returns(new PreviaFinDeMes());
            preferencias = A.Fake<IRepositorioClientesFinDeMes>();
            A.CallTo(() => preferencias.Leer(A<string>._, A<string>._))
                .ReturnsLazily((string e, string c) => Task.FromResult(new PreferenciaClienteFinDeMes { Empresa = e, Cliente = c, PorDefecto = true }));
        }

        [TestMethod]
        public void InterruptorFinDeMes_SoloTrueEnciende()
        {
            Assert.IsTrue(InterruptorFinDeMesPorApi.EstaActivo("true"));
            Assert.IsTrue(InterruptorFinDeMesPorApi.EstaActivo(" TRUE "));
            Assert.IsFalse(InterruptorFinDeMesPorApi.EstaActivo("false"));
            Assert.IsFalse(InterruptorFinDeMesPorApi.EstaActivo(null));
        }

        [TestMethod]
        public async Task FinDeMes_Almacen_Retorna403()
        {
            FacturacionRutasController controller = Controlador(Constantes.GruposSeguridad.ALMACEN);

            var resultado = await controller.FacturarFinDeMes(new FacturarFinDeMesRequestDTO());

            Assert.IsInstanceOfType(resultado, typeof(StatusCodeResult));
            Assert.AreEqual(HttpStatusCode.Forbidden, ((StatusCodeResult)resultado).StatusCode);
            A.CallTo(() => servicioFinDeMes.Facturar(A<OpcionesFinDeMes>._, A<string>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task FinDeMes_InterruptorApagado_Retorna400ConMensaje()
        {
            FacturacionRutasController controller = Controlador(Constantes.GruposSeguridad.ADMINISTRACION);
            controller.FinDeMesPorApi = () => false;

            var resultado = await controller.FacturarFinDeMes(new FacturarFinDeMesRequestDTO());

            Assert.IsInstanceOfType(resultado, typeof(BadRequestErrorMessageResult));
            Assert.AreEqual(InterruptorFinDeMesPorApi.MOTIVO_APAGADO, ((BadRequestErrorMessageResult)resultado).Message);
            A.CallTo(() => servicioFinDeMes.Facturar(A<OpcionesFinDeMes>._, A<string>._)).MustNotHaveHappened();
        }

        [DataTestMethod]
        [DataRow(Constantes.GruposSeguridad.ADMINISTRACION)]
        [DataRow(Constantes.GruposSeguridad.FACTURACION)]
        [DataRow(Constantes.GruposSeguridad.DIRECCION)]
        [DataRow(Constantes.GruposSeguridad.INFORMATICA)]
        public async Task FinDeMes_SinFecha_CortaHoy_EntranTodosLosAlbaranes(string grupo)
        {
            // Carlos 30/10/26: sin fecha de corte entran todos los albaranes (hasta hoy); antes era el último día del mes anterior
            FacturacionRutasController controller = Controlador(grupo);

            var resultado = await controller.FacturarFinDeMes(new FacturarFinDeMesRequestDTO());

            Assert.IsInstanceOfType(resultado, typeof(OkNegotiatedContentResult<ResultadoFacturacionFinDeMes>));
            A.CallTo(() => servicioFinDeMes.Facturar(
                    A<OpcionesFinDeMes>.That.Matches(o => o.Empresa == Constantes.Empresas.EMPRESA_POR_DEFECTO
                        && o.FechaCorte == new DateTime(2026, 11, 3) && o.Cliente == null && o.Contacto == null
                        && o.ClientesExcluidos.Count == 0 && o.GruposConfirmados == null),
                    "NUEVAVISION\\Test"))
                .MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public async Task FinDeMes_ConFechaClienteYContacto_LosPasaAlServicio()
        {
            FacturacionRutasController controller = Controlador(Constantes.GruposSeguridad.ADMINISTRACION);

            _ = await controller.FacturarFinDeMes(new FacturarFinDeMesRequestDTO
            {
                Empresa = "3",
                FechaCorte = "2026-09-30",
                Cliente = " 27593 ",
                Contacto = "0"
            });

            A.CallTo(() => servicioFinDeMes.Facturar(
                    A<OpcionesFinDeMes>.That.Matches(o => o.Empresa == "3" && o.FechaCorte == new DateTime(2026, 9, 30)
                        && o.Cliente == "27593" && o.Contacto == "0"),
                    "NUEVAVISION\\Test"))
                .MustHaveHappenedOnceExactly();
        }

        [DataTestMethod]
        [DataRow("31/10/2026", null, null)]
        [DataRow("2026-11-15", null, null)]
        [DataRow(null, null, "0")]
        public async Task FinDeMes_ParametrosNoValidos_Retorna400(string fecha, string cliente, string contacto)
        {
            FacturacionRutasController controller = Controlador(Constantes.GruposSeguridad.ADMINISTRACION);

            var resultado = await controller.FacturarFinDeMes(new FacturarFinDeMesRequestDTO { FechaCorte = fecha, Cliente = cliente, Contacto = contacto });

            Assert.IsInstanceOfType(resultado, typeof(BadRequestErrorMessageResult));
            A.CallTo(() => servicioFinDeMes.Facturar(A<OpcionesFinDeMes>._, A<string>._)).MustNotHaveHappened();
        }

        // ----- Sugerencia 1522 -----

        [TestMethod]
        public async Task FinDeMes_ClientesExcluidos_LosPasaRecortadosYSinRepetir()
        {
            FacturacionRutasController controller = Controlador(Constantes.GruposSeguridad.FACTURACION);

            var resultado = await controller.FacturarFinDeMes(new FacturarFinDeMesRequestDTO
            {
                ClientesExcluidos = new List<string> { " 40183", "40186", "40183 ", "" }
            });

            Assert.IsInstanceOfType(resultado, typeof(OkNegotiatedContentResult<ResultadoFacturacionFinDeMes>));
            A.CallTo(() => servicioFinDeMes.Facturar(
                    A<OpcionesFinDeMes>.That.Matches(o => o.ClientesExcluidos.Count == 2
                        && o.ClientesExcluidos.Contains("40183") && o.ClientesExcluidos.Contains("40186")),
                    A<string>._))
                .MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public async Task FinDeMes_ExcluidosQueNoExisten_400ConTodosEnUnaRespuesta()
        {
            FacturacionRutasController controller = Controlador(Constantes.GruposSeguridad.ADMINISTRACION);

            var resultado = await controller.FacturarFinDeMes(new FacturarFinDeMesRequestDTO
            {
                ClientesExcluidos = new List<string> { "40183", "40199", "40211" }
            });

            Assert.IsInstanceOfType(resultado, typeof(BadRequestErrorMessageResult));
            string mensaje = ((BadRequestErrorMessageResult)resultado).Message;
            StringAssert.Contains(mensaje, "40199");
            StringAssert.Contains(mensaje, "40211");
            Assert.IsFalse(mensaje.Contains("40183"), "el que existe no se nombra");
            A.CallTo(() => servicioFinDeMes.Facturar(A<OpcionesFinDeMes>._, A<string>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task FinDeMes_GruposConfirmadosVacio_Retorna400()
        {
            FacturacionRutasController controller = Controlador(Constantes.GruposSeguridad.ADMINISTRACION);

            var resultado = await controller.FacturarFinDeMes(new FacturarFinDeMesRequestDTO { GruposConfirmados = new List<GrupoConfirmadoFinDeMesDTO>() });

            Assert.IsInstanceOfType(resultado, typeof(BadRequestErrorMessageResult));
            A.CallTo(() => servicioFinDeMes.Facturar(A<OpcionesFinDeMes>._, A<string>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task FinDeMes_GruposConfirmados_LosPasaAlServicio()
        {
            FacturacionRutasController controller = Controlador(Constantes.GruposSeguridad.ADMINISTRACION);

            _ = await controller.FacturarFinDeMes(new FacturarFinDeMesRequestDTO
            {
                GruposConfirmados = new List<GrupoConfirmadoFinDeMesDTO> { new GrupoConfirmadoFinDeMesDTO { Clave = "1|2341|0|G21", Huella = "abc" } }
            });

            A.CallTo(() => servicioFinDeMes.Facturar(A<OpcionesFinDeMes>.That.Matches(o => o.GruposConfirmados.Count == 1), A<string>._))
                .MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public async Task FinDeMes_PlazoLegalAceptado_LoPasaAlServicio()
        {
            FacturacionRutasController controller = Controlador(Constantes.GruposSeguridad.ADMINISTRACION);

            _ = await controller.FacturarFinDeMes(new FacturarFinDeMesRequestDTO
            {
                GruposConfirmados = new List<GrupoConfirmadoFinDeMesDTO> { new GrupoConfirmadoFinDeMesDTO { Clave = "1|2341|0|G21", Huella = "abc" } },
                PlazoLegalAceptado = new List<string> { "1|2341|0|G21" }
            });

            A.CallTo(() => servicioFinDeMes.Facturar(A<OpcionesFinDeMes>.That.Matches(o => o.PlazoLegalAceptado.Single() == "1|2341|0|G21"), A<string>._))
                .MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public void Previa_Almacen_Retorna403()
        {
            FacturacionRutasController controller = Controlador(Constantes.GruposSeguridad.ALMACEN);

            var resultado = controller.PreviaFinDeMes(new FacturarFinDeMesRequestDTO());

            Assert.AreEqual(HttpStatusCode.Forbidden, ((StatusCodeResult)resultado).StatusCode);
            A.CallTo(() => servicioFinDeMes.Previa(A<OpcionesFinDeMes>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public void Previa_MismosParametrosQueFacturar_SinGruposConfirmados()
        {
            FacturacionRutasController controller = Controlador(Constantes.GruposSeguridad.FACTURACION);

            var resultado = controller.PreviaFinDeMes(new FacturarFinDeMesRequestDTO
            {
                FechaCorte = "2026-10-31",
                Cliente = "2341",
                ClientesExcluidos = new List<string> { "40183" },
                GruposConfirmados = new List<GrupoConfirmadoFinDeMesDTO> { new GrupoConfirmadoFinDeMesDTO { Clave = "x" } }
            });

            Assert.IsInstanceOfType(resultado, typeof(OkNegotiatedContentResult<PreviaFinDeMes>));
            A.CallTo(() => servicioFinDeMes.Previa(A<OpcionesFinDeMes>.That.Matches(o => o.FechaCorte == new DateTime(2026, 10, 31)
                    && o.Cliente == "2341" && o.ClientesExcluidos.Count == 1 && o.GruposConfirmados == null)))
                .MustHaveHappenedOnceExactly();
            A.CallTo(() => servicioFinDeMes.Facturar(A<OpcionesFinDeMes>._, A<string>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public void Previa_ExcluidoQueNoExiste_Retorna400()
        {
            FacturacionRutasController controller = Controlador(Constantes.GruposSeguridad.ADMINISTRACION);

            var resultado = controller.PreviaFinDeMes(new FacturarFinDeMesRequestDTO { ClientesExcluidos = new List<string> { "99999" } });

            Assert.IsInstanceOfType(resultado, typeof(BadRequestErrorMessageResult));
            StringAssert.Contains(((BadRequestErrorMessageResult)resultado).Message, "99999");
        }

        [TestMethod]
        public async Task PutClienteFinDeMes_Almacen_Retorna403()
        {
            FacturacionRutasController controller = Controlador(Constantes.GruposSeguridad.ALMACEN);

            var resultado = await controller.PutClienteFinDeMes("2341", new ClienteFinDeMesRequestDTO { JuntarContactos = true });

            Assert.AreEqual(HttpStatusCode.Forbidden, ((StatusCodeResult)resultado).StatusCode);
            A.CallTo(() => preferencias.Guardar(A<string>._, A<string>._, A<bool>._, A<string>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task PutClienteFinDeMes_Guarda_ConElUsuario()
        {
            FacturacionRutasController controller = Controlador(Constantes.GruposSeguridad.DIRECCION);

            var resultado = await controller.PutClienteFinDeMes(" 2341 ", new ClienteFinDeMesRequestDTO { JuntarContactos = true });

            Assert.IsInstanceOfType(resultado, typeof(OkNegotiatedContentResult<PreferenciaClienteFinDeMes>));
            A.CallTo(() => preferencias.Guardar("1", "2341", true, "NUEVAVISION\\Test")).MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public async Task PutClienteFinDeMes_ClienteQueNoExiste_404()
        {
            FacturacionRutasController controller = Controlador(Constantes.GruposSeguridad.ADMINISTRACION);

            var resultado = await controller.PutClienteFinDeMes("99999", new ClienteFinDeMesRequestDTO { JuntarContactos = true });

            Assert.IsInstanceOfType(resultado, typeof(NegotiatedContentResult<string>));
            Assert.AreEqual(HttpStatusCode.NotFound, ((NegotiatedContentResult<string>)resultado).StatusCode);
            A.CallTo(() => preferencias.Guardar(A<string>._, A<string>._, A<bool>._, A<string>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task PutClienteFinDeMes_FaltaLaTabla_400()
        {
            FacturacionRutasController controller = Controlador(Constantes.GruposSeguridad.ADMINISTRACION);
            A.CallTo(() => preferencias.Guardar(A<string>._, A<string>._, A<bool>._, A<string>._))
                .Throws(new NestoAPI.Infraestructure.Exceptions.NestoBusinessException(RepositorioClientesFinDeMesSql.MOTIVO_SIN_TABLA));

            var resultado = await controller.PutClienteFinDeMes("2341", new ClienteFinDeMesRequestDTO { JuntarContactos = true });

            Assert.IsInstanceOfType(resultado, typeof(BadRequestErrorMessageResult));
        }

        [TestMethod]
        public async Task GetClienteFinDeMes_SinFila_PorDefectoUnaFacturaPorContacto()
        {
            FacturacionRutasController controller = Controlador(Constantes.GruposSeguridad.ADMINISTRACION);

            var resultado = await controller.GetClienteFinDeMes("2341");

            var ok = (OkNegotiatedContentResult<PreferenciaClienteFinDeMes>)resultado;
            Assert.IsFalse(ok.Content.JuntarContactos);
            Assert.IsTrue(ok.Content.PorDefecto);
        }

        [TestMethod]
        public async Task GetClienteFinDeMes_Almacen_Retorna403()
        {
            FacturacionRutasController controller = Controlador(Constantes.GruposSeguridad.ALMACEN);

            var resultado = await controller.GetClienteFinDeMes("2341");

            Assert.AreEqual(HttpStatusCode.Forbidden, ((StatusCodeResult)resultado).StatusCode);
        }

        // ----- Carlos 01/12/26: PUT FinDeMes/Grupos/Plazos -----

        [TestMethod]
        public void PutPlazosGrupo_Almacen_Retorna403()
        {
            var resultado = Controlador(Constantes.GruposSeguridad.ALMACEN).PutPlazosGrupoFinDeMes(new CambiarPlazosGrupoFinDeMesRequestDTO { Clave = "1|2341|0|G21", PlazosPago = "60D" });

            Assert.AreEqual(HttpStatusCode.Forbidden, ((StatusCodeResult)resultado).StatusCode);
            A.CallTo(() => servicioFinDeMes.CambiarPlazosGrupo(A<OpcionesCambioPlazosFinDeMes>._, A<string>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public void PutPlazosGrupo_PasaLosParametrosConLaFechaDeCorteDeHoy()
        {
            A.CallTo(() => servicioFinDeMes.CambiarPlazosGrupo(A<OpcionesCambioPlazosFinDeMes>._, A<string>._)).Returns(new CambioPlazosGrupoFinDeMes());

            var resultado = Controlador(Constantes.GruposSeguridad.FACTURACION).PutPlazosGrupoFinDeMes(new CambiarPlazosGrupoFinDeMesRequestDTO
            {
                Clave = " 1|2341|0|G21 ",
                Huella = "abc",
                FormaPago = " ",
                PlazosPago = " 60D ",
                Ensayo = true
            });

            Assert.IsInstanceOfType(resultado, typeof(OkNegotiatedContentResult<CambioPlazosGrupoFinDeMes>));
            A.CallTo(() => servicioFinDeMes.CambiarPlazosGrupo(A<OpcionesCambioPlazosFinDeMes>.That.Matches(o =>
                    o.Empresa == "1" && o.FechaCorte == new DateTime(2026, 11, 3) && o.Clave == "1|2341|0|G21" && o.Huella == "abc"
                    && o.FormaPago == null && o.PlazosPago == "60D" && o.Ensayo), "NUEVAVISION\\Test"))
                .MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public void PutPlazosGrupo_GrupoCambiado_409ConElMensaje()
        {
            A.CallTo(() => servicioFinDeMes.CambiarPlazosGrupo(A<OpcionesCambioPlazosFinDeMes>._, A<string>._))
                .Throws(new NestoAPI.Infraestructure.Exceptions.NestoBusinessException("cambiado") { StatusCode = HttpStatusCode.Conflict });

            var resultado = Controlador(Constantes.GruposSeguridad.FACTURACION).PutPlazosGrupoFinDeMes(new CambiarPlazosGrupoFinDeMesRequestDTO { Clave = "1|2341|0|G21", PlazosPago = "60D" });

            var contenido = (NegotiatedContentResult<string>)resultado;
            Assert.AreEqual(HttpStatusCode.Conflict, contenido.StatusCode);
            Assert.AreEqual("cambiado", contenido.Content);
        }

        [TestMethod]
        public void PutPlazosGrupo_SinPlazos_400()
        {
            var resultado = Controlador(Constantes.GruposSeguridad.FACTURACION).PutPlazosGrupoFinDeMes(new CambiarPlazosGrupoFinDeMesRequestDTO { Clave = "1|2341|0|G21" });

            Assert.IsInstanceOfType(resultado, typeof(BadRequestErrorMessageResult));
        }

        // ----- Carlos 01/12/26: retenciones del fin de mes -----

        private IRepositorioRetencionesFinDeMes RetencionesFalsas(FacturacionRutasController controller)
        {
            IRepositorioRetencionesFinDeMes repositorio = A.Fake<IRepositorioRetencionesFinDeMes>();
            A.CallTo(() => repositorio.Vivas(A<string>._, A<DateTime>._, A<DateTime>._)).Returns(new List<RetencionFinDeMes>());
            controller.RetencionesFinDeMes = repositorio;
            ILectorAlbaranesSinFacturar lector = A.Fake<ILectorAlbaranesSinFacturar>();
            A.CallTo(() => lector.Leer(A<string>._, A<DateTime>._)).Returns(new List<AlbaranSinFacturar>());
            controller.LectorAlbaranesSinFacturar = lector;
            return repositorio;
        }

        private void ConVendedores()
        {
            ConfigurarDbSet(s => A.CallTo(() => db.Clientes).Returns(s), new List<Cliente>
            {
                new Cliente { Empresa = "1", Nº_Cliente = "40183", Contacto = "0", ClientePrincipal = true, Vendedor = "JE " },
                new Cliente { Empresa = "1", Nº_Cliente = "40183", Contacto = "1", ClientePrincipal = false, Vendedor = "PEL" }
            });
        }

        [TestMethod]
        public async Task PutRetencion_Facturacion_LaGuardaConElMesPorDefectoYSuUsuario()
        {
            ConVendedores();
            FacturacionRutasController controller = Controlador(Constantes.GruposSeguridad.FACTURACION);
            controller.Hoy = () => new DateTime(2026, 12, 3);
            IRepositorioRetencionesFinDeMes repositorio = RetencionesFalsas(controller);

            var resultado = await controller.PutRetencionFinDeMes(" 40183 ", new RetencionFinDeMesRequestDTO { Motivo = " Albarán a 0 € " });

            Assert.IsInstanceOfType(resultado, typeof(OkNegotiatedContentResult<RetencionFinDeMesDTO>));
            A.CallTo(() => repositorio.Guardar("1", "40183", new DateTime(2026, 11, 1), "Albarán a 0 €", "NUEVAVISION\\Test")).MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public async Task PutRetencion_SuVendedor_Puede_UnoAjeno_No()
        {
            ConVendedores();
            FacturacionRutasController controller = Controlador(Constantes.GruposSeguridad.ALMACEN);
            IRepositorioRetencionesFinDeMes repositorio = RetencionesFalsas(controller);
            controller.EquipoDelVendedor = (e, v) => Task.FromResult(new List<string>());
            controller.VendedorDelUsuario = () => "PEL";

            var suyo = await controller.PutRetencionFinDeMes("40183", new RetencionFinDeMesRequestDTO { Mes = "2026-11", Motivo = "Espera al siguiente pedido" });
            controller.VendedorDelUsuario = () => "OTRO";
            var ajeno = await controller.PutRetencionFinDeMes("40183", new RetencionFinDeMesRequestDTO { Mes = "2026-11", Motivo = "x" });

            Assert.IsInstanceOfType(suyo, typeof(OkNegotiatedContentResult<RetencionFinDeMesDTO>));
            Assert.AreEqual(HttpStatusCode.Forbidden, ((NegotiatedContentResult<string>)ajeno).StatusCode);
            A.CallTo(() => repositorio.Guardar(A<string>._, A<string>._, A<DateTime>._, A<string>._, A<string>._)).MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public async Task PutRetencion_SuJefeDeVentas_Puede()
        {
            ConVendedores();
            FacturacionRutasController controller = Controlador(Constantes.GruposSeguridad.ALMACEN);
            RetencionesFalsas(controller);
            controller.VendedorDelUsuario = () => "MAN";
            controller.EquipoDelVendedor = (e, v) => Task.FromResult(new List<string> { "MAN", "JE" });

            var resultado = await controller.PutRetencionFinDeMes("40183", new RetencionFinDeMesRequestDTO { Mes = "2026-11", Motivo = "Resto pequeño" });

            Assert.IsInstanceOfType(resultado, typeof(OkNegotiatedContentResult<RetencionFinDeMesDTO>));
        }

        [TestMethod]
        public async Task PutRetencion_TopePasado_400_ClienteQueNoExiste_404()
        {
            ConVendedores();
            FacturacionRutasController controller = Controlador(Constantes.GruposSeguridad.FACTURACION);
            controller.Hoy = () => new DateTime(2026, 12, 16);
            IRepositorioRetencionesFinDeMes repositorio = RetencionesFalsas(controller);

            var tarde = await controller.PutRetencionFinDeMes("40183", new RetencionFinDeMesRequestDTO { Mes = "2026-11", Motivo = "x" });
            var noExiste = await controller.PutRetencionFinDeMes("99999", new RetencionFinDeMesRequestDTO { Mes = "2026-12", Motivo = "x" });

            StringAssert.Contains(((BadRequestErrorMessageResult)tarde).Message, "15/12/2026");
            Assert.AreEqual(HttpStatusCode.NotFound, ((NegotiatedContentResult<string>)noExiste).StatusCode);
            A.CallTo(() => repositorio.Guardar(A<string>._, A<string>._, A<DateTime>._, A<string>._, A<string>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task DeleteRetencion_SinNingunaViva_404()
        {
            ConVendedores();
            FacturacionRutasController controller = Controlador(Constantes.GruposSeguridad.ADMINISTRACION);
            IRepositorioRetencionesFinDeMes repositorio = RetencionesFalsas(controller);
            A.CallTo(() => repositorio.Levantar(A<string>._, A<string>._, A<DateTime>._, A<string>._)).Returns(Task.FromResult(false));

            var resultado = await controller.DeleteRetencionFinDeMes("40183", null, "2026-11");

            Assert.AreEqual(HttpStatusCode.NotFound, ((NegotiatedContentResult<string>)resultado).StatusCode);
        }

        [TestMethod]
        public void AlbaranesMesAnterior_PorDefectoLasDosEmpresasYElMesAnterior()
        {
            FacturacionRutasController controller = Controlador(Constantes.GruposSeguridad.FACTURACION);
            controller.Hoy = () => new DateTime(2026, 12, 9);
            RetencionesFalsas(controller);

            var resultado = controller.GetAlbaranesMesAnteriorSinFacturar();

            var informe = ((OkNegotiatedContentResult<InformeAlbaranesSinFacturar>)resultado).Content;
            Assert.AreEqual(new DateTime(2026, 11, 1), informe.Mes);
            Assert.AreEqual(6, informe.DiasHastaTope);
            A.CallTo(() => controller.LectorAlbaranesSinFacturar.Leer("1", new DateTime(2026, 11, 1))).MustHaveHappenedOnceExactly();
            A.CallTo(() => controller.LectorAlbaranesSinFacturar.Leer("3", new DateTime(2026, 11, 1))).MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public void AlbaranesMesAnterior_Almacen_403()
        {
            var resultado = Controlador(Constantes.GruposSeguridad.ALMACEN).GetAlbaranesMesAnteriorSinFacturar();

            Assert.AreEqual(HttpStatusCode.Forbidden, ((StatusCodeResult)resultado).StatusCode);
        }

        private FacturacionRutasController Controlador(string grupo)
        {
            var controller = new FacturacionRutasController(db, A.Fake<IServicioPedidosParaFacturacion>(), A.Fake<IServicioAgruparPorPO>(),
                null, servicioFinDeMes)
            {
                FinDeMesPorApi = () => true,
                Hoy = () => new DateTime(2026, 11, 3),
                PreferenciasFinDeMes = preferencias
            };
            var identity = new ClaimsIdentity("TestAuth");
            identity.AddClaim(new Claim(ClaimTypes.Role, grupo));
            identity.AddClaim(new Claim(ClaimTypes.Name, "NUEVAVISION\\Test"));
            controller.User = new ClaimsPrincipal(identity);
            return controller;
        }
    }
}
