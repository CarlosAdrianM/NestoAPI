using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Controllers;
using NestoAPI.Infraestructure.Facturas;
using NestoAPI.Infraestructure.NotasEntrega;
using NestoAPI.Infraestructure.Pedidos;
using NestoAPI.Models;
using NestoAPI.Models.Facturas;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Security.Claims;
using System.Threading.Tasks;
using System.Web.Http.Results;

namespace NestoAPI.Tests.Controllers
{
    /// <summary>
    /// Sugerencia 1608 (incidencia 1607, 04/12/26): POST api/PedidosVenta/{empresa}/{nota}/EntregarAhora. Caso real: NE931675 (nota
    /// automática del 931633 con lo ya facturado, ALC, línea en curso sin picking a 31/12/2099) que Paloma entrega en mano en la tienda.
    /// </summary>
    [TestClass]
    public class FacturacionRutasControllerEntregarAhoraTests
    {
        private static readonly DateTime HOY = new DateTime(2026, 12, 4);

        private NVEntities db;
        private IServicioPedidosParaFacturacion servicioPedidos;
        private IGuardiaNotaSinPacking guardia;
        private IGestorFacturacionRutas gestor;
        private FacturacionRutasController controller;

        [TestInitialize]
        public void Setup()
        {
            db = A.Fake<NVEntities>();
            servicioPedidos = A.Fake<IServicioPedidosParaFacturacion>();
            guardia = A.Fake<IGuardiaNotaSinPacking>();
            A.CallTo(() => guardia.MotivoNoEntregarAhora(A<string>._, A<int>._)).Returns(Task.FromResult<string>(null));
            gestor = A.Fake<IGestorFacturacionRutas>();
            controller = new FacturacionRutasController(db, servicioPedidos, null, () => gestor)
            {
                GuardiaNotas = guardia,
                Hoy = () => HOY
            };
            ConfigurarUsuario(Constantes.GruposSeguridad.TIENDAS);
        }

        private void ConfigurarUsuario(string rol)
        {
            var identity = new ClaimsIdentity("TestAuth");
            identity.AddClaim(new Claim(ClaimTypes.Role, rol));
            identity.AddClaim(new Claim(ClaimTypes.Name, "NUEVAVISION\\Paloma"));
            controller.User = new ClaimsPrincipal(identity);
        }

        private static CabPedidoVta Nota931675()
        {
            return new CabPedidoVta
            {
                Empresa = "1",
                Número = 931675,
                NotaEntrega = true,
                Ruta = "FW",
                Comentarios = "Recoge en tienda\r\n" + CreadorNotaEntregaPendiente.AVISO_SIN_FECHA,
                LinPedidoVtas = new List<LinPedidoVta>
                {
                    new LinPedidoVta { Empresa = "1", Número = 931675, Nº_Orden = 1, Estado = Constantes.EstadosLineaVenta.EN_CURSO,
                        YaFacturado = true, Picking = 0, Almacén = "ALC", Fecha_Entrega = CreadorNotaEntregaPendiente.FECHA_ENTREGA_SIN_DETERMINAR },
                    new LinPedidoVta { Empresa = "1", Número = 931675, Nº_Orden = 2, Estado = Constantes.EstadosLineaVenta.NOTA_ENTREGA,
                        Fecha_Entrega = new DateTime(2026, 11, 30) }
                }
            };
        }

        private static FacturarRutasResponseDTO RespuestaConNota(int nota, int lineas = 1)
        {
            var respuesta = new FacturarRutasResponseDTO();
            respuesta.NotasEntrega.Add(new NotaEntregaCreadaDTO { Empresa = "1", NumeroPedido = nota, NumeroLineas = lineas });
            return respuesta;
        }

        [TestMethod]
        public async Task EntregarAhora_NotaSinPicking_PoneHoyYLaProcesaComoFacturarRutas()
        {
            CabPedidoVta nota = Nota931675();
            A.CallTo(() => servicioPedidos.ObtenerNotaEntregaSinPicking("1", 931675, CreadorNotaEntregaPendiente.FECHA_ENTREGA_SIN_DETERMINAR))
                .Returns(nota);
            A.CallTo(() => gestor.FacturarRutas(A<List<CabPedidoVta>>._, A<string>._, A<DateTime>._)).Returns(RespuestaConNota(931675));

            var resultado = await controller.EntregarNotaAhora("1", 931675) as OkNegotiatedContentResult<FacturarRutasResponseDTO>;

            Assert.IsNotNull(resultado);
            LinPedidoVta enCurso = nota.LinPedidoVtas.Single(l => l.Nº_Orden == 1);
            Assert.AreEqual(HOY, enCurso.Fecha_Entrega, "La línea en curso se entrega hoy");
            Assert.AreEqual("NUEVAVISION\\Paloma", enCurso.Usuario);
            Assert.AreEqual(new DateTime(2026, 11, 30), nota.LinPedidoVtas.Single(l => l.Nº_Orden == 2).Fecha_Entrega, "Lo ya entregado no se toca");
            Assert.IsFalse(nota.Comentarios.Contains(CreadorNotaEntregaPendiente.AVISO_SIN_FECHA), "Fuera el aviso de «sin fecha», como al poner la fecha");
            StringAssert.Contains(nota.Comentarios, "Recoge en tienda");
            A.CallTo(() => gestor.FacturarRutas(A<List<CabPedidoVta>>.That.Matches(l => l.Single() == nota), "NUEVAVISION\\Paloma", HOY))
                .MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public async Task EntregarAhora_NoSePuede_400ConElMotivoSinTocarNada()
        {
            A.CallTo(() => guardia.MotivoNoEntregarAhora("1", 931675)).Returns("La nota 931675 ya tiene picking: se entrega por el picking y el packing.");

            var resultado = await controller.EntregarNotaAhora("1", 931675) as BadRequestErrorMessageResult;

            Assert.IsNotNull(resultado);
            StringAssert.Contains(resultado.Message, "ya tiene picking");
            A.CallTo(() => servicioPedidos.ObtenerNotaEntregaSinPicking(A<string>._, A<int>._, A<DateTime>._)).MustNotHaveHappened();
            A.CallTo(() => gestor.FacturarRutas(A<List<CabPedidoVta>>._, A<string>._, A<DateTime>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task EntregarAhora_ElProcesoFalla_400ConElError()
        {
            CabPedidoVta nota = Nota931675();
            A.CallTo(() => servicioPedidos.ObtenerNotaEntregaSinPicking(A<string>._, A<int>._, A<DateTime>._)).Returns(nota);
            var respuesta = new FacturarRutasResponseDTO();
            respuesta.PedidosConErrores.Add(new PedidoConErrorDTO { NumeroPedido = 931675, MensajeError = "El pedido tiene líneas sin visto bueno y no puede ser procesado" });
            A.CallTo(() => gestor.FacturarRutas(A<List<CabPedidoVta>>._, A<string>._, A<DateTime>._)).Returns(respuesta);

            var resultado = await controller.EntregarNotaAhora("1", 931675) as BadRequestErrorMessageResult;

            Assert.IsNotNull(resultado);
            StringAssert.Contains(resultado.Message, "No se ha podido dar por entregada la nota 931675");
            StringAssert.Contains(resultado.Message, "sin visto bueno");
        }

        [TestMethod]
        public async Task EntregarAhora_SinNadaEnCurso_400()
        {
            A.CallTo(() => servicioPedidos.ObtenerNotaEntregaSinPicking(A<string>._, A<int>._, A<DateTime>._)).Returns((CabPedidoVta)null);

            var resultado = await controller.EntregarNotaAhora("1", 931675) as BadRequestErrorMessageResult;

            StringAssert.Contains(resultado.Message, "no tiene nada en curso que entregar");
            A.CallTo(() => gestor.FacturarRutas(A<List<CabPedidoVta>>._, A<string>._, A<DateTime>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task EntregarAhora_SinPermisos_Forbidden()
        {
            ConfigurarUsuario("Comerciales");

            var resultado = await controller.EntregarNotaAhora("1", 931675);

            Assert.AreEqual(HttpStatusCode.Forbidden, (resultado as StatusCodeResult)?.StatusCode);
            A.CallTo(() => guardia.MotivoNoEntregarAhora(A<string>._, A<int>._)).MustNotHaveHappened();
        }

        [DataTestMethod]
        [DataRow("Tiendas")]
        [DataRow("Almacén")]
        [DataRow("Administración")]
        [DataRow("Dirección")]
        public async Task EntregarAhora_LosGruposDeFacturarPedido_Pueden(string grupo)
        {
            ConfigurarUsuario(grupo);
            A.CallTo(() => servicioPedidos.ObtenerNotaEntregaSinPicking(A<string>._, A<int>._, A<DateTime>._)).Returns(Nota931675());
            A.CallTo(() => gestor.FacturarRutas(A<List<CabPedidoVta>>._, A<string>._, A<DateTime>._)).Returns(RespuestaConNota(931675));

            var resultado = await controller.EntregarNotaAhora("1", 931675);

            Assert.IsInstanceOfType(resultado, typeof(OkNegotiatedContentResult<FacturarRutasResponseDTO>));
        }

        [TestMethod]
        public async Task FacturarPedido_NotaSinPickingConFechaFutura_SigueDiciendoSinLineasParaFacturar()
        {
            // Regresión: el camino viejo («Crear albarán» de una nota) no cambia su mensaje
            A.CallTo(() => guardia.Motivo(A<string>._, A<int>._)).Returns(Task.FromResult<string>(null));
            A.CallTo(() => servicioPedidos.ObtenerPedidoParaFacturar(A<string>._, A<int>._, A<DateTime>._)).Returns((CabPedidoVta)null);
            A.CallTo(() => servicioPedidos.ObtenerNotaEntregaSinPicking(A<string>._, A<int>._, A<DateTime>._)).Returns((CabPedidoVta)null);

            var resultado = await controller.FacturarPedido(new FacturarPedidoRequestDTO { Empresa = "1", Pedido = 931675, SaltarPacking = true })
                as OkNegotiatedContentResult<FacturarRutasResponseDTO>;

            Assert.AreEqual("Sin líneas para facturar", resultado.Content.PedidosConErrores.Single().TipoError);
            StringAssert.Contains(resultado.Content.PedidosConErrores.Single().MensajeError, "no tiene líneas para facturar");
        }

        // ----- Incidencia 1629 (10/12/26) -----

        [TestMethod]
        public async Task EntregarAhora_SinStockEnLaTienda_400ConElMensajeDeLaNotaSinTecnicismos()
        {
            CabPedidoVta nota = Nota931675();
            A.CallTo(() => servicioPedidos.ObtenerNotaEntregaSinPicking(A<string>._, A<int>._, A<DateTime>._)).Returns(nota);
            var respuesta = new FacturarRutasResponseDTO();
            respuesta.PedidosConErrores.Add(new PedidoConErrorDTO
            {
                NumeroPedido = 931675,
                MensajeError = "No se puede dar por entregada la nota 931675: no hay stock suficiente para dar de baja CHAMPU PRUEBA (40001) en " +
                    "Alcobendas (1 unidad). Reciba antes la reposición (o el producto) en el almacén y vuelva a intentarlo. No se ha cambiado nada." +
                    " | Inner: Error al contabilizar el diario: No se puede realizar la acción. Se quedaría un stock negativo."
            });
            A.CallTo(() => gestor.FacturarRutas(A<List<CabPedidoVta>>._, A<string>._, A<DateTime>._)).Returns(respuesta);

            var resultado = await controller.EntregarNotaAhora("1", 931675) as BadRequestErrorMessageResult;

            StringAssert.StartsWith(resultado.Message, "No se puede dar por entregada la nota 931675: no hay stock suficiente");
            Assert.IsFalse(resultado.Message.Contains("Inner"), resultado.Message);
            Assert.IsFalse(resultado.Message.Contains("No se ha podido dar por entregada"), "Sin repetir el principio");
        }

        [TestMethod]
        public async Task TerminarEntrega_PorDefectoEsEnsayo()
        {
            var terminar = A.Fake<IServicioTerminarNotaEntrega>();
            A.CallTo(() => terminar.Terminar(A<string>._, A<int>._, A<bool>._, A<string>._))
                .Returns(Task.FromResult(new TerminarNotaEntregaDTO { Nota = 931999, Ensayo = true }));
            controller.CrearTerminarNota = () => terminar;

            var resultado = await controller.TerminarEntregaNota("1", 931999) as OkNegotiatedContentResult<TerminarNotaEntregaDTO>;

            Assert.IsNotNull(resultado);
            A.CallTo(() => terminar.Terminar("1", 931999, true, "NUEVAVISION\\Paloma")).MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public async Task TerminarEntrega_Conflicto_409ConElMotivo()
        {
            var terminar = A.Fake<IServicioTerminarNotaEntrega>();
            A.CallTo(() => terminar.Terminar(A<string>._, A<int>._, A<bool>._, A<string>._))
                .Throws(new NestoAPI.Infraestructure.Exceptions.NestoBusinessException("otra baja la duplicaría") { StatusCode = HttpStatusCode.Conflict });
            controller.CrearTerminarNota = () => terminar;

            var resultado = await controller.TerminarEntregaNota("1", 931999, false) as NegotiatedContentResult<string>;

            Assert.AreEqual(HttpStatusCode.Conflict, resultado.StatusCode);
            Assert.AreEqual("otra baja la duplicaría", resultado.Content);
        }

        [TestMethod]
        public async Task TerminarEntrega_SinPermisos_Forbidden()
        {
            ConfigurarUsuario("Comerciales");
            var terminar = A.Fake<IServicioTerminarNotaEntrega>();
            controller.CrearTerminarNota = () => terminar;

            var resultado = await controller.TerminarEntregaNota("1", 931999, false);

            Assert.AreEqual(HttpStatusCode.Forbidden, (resultado as StatusCodeResult)?.StatusCode);
            A.CallTo(() => terminar.Terminar(A<string>._, A<int>._, A<bool>._, A<string>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public void TerminarEntrega_RutaYVerbo()
        {
            var metodo = typeof(FacturacionRutasController).GetMethod(nameof(FacturacionRutasController.TerminarEntregaNota));
            var ruta = (System.Web.Http.RouteAttribute)Attribute.GetCustomAttribute(metodo, typeof(System.Web.Http.RouteAttribute));
            Assert.AreEqual("~/api/PedidosVenta/{empresa}/{nota:int}/TerminarEntrega", ruta.Template);
            Assert.IsNotNull(Attribute.GetCustomAttribute(metodo, typeof(System.Web.Http.HttpPostAttribute)));
            Assert.IsTrue((bool)metodo.GetParameters().Single(p => p.Name == "ensayo").DefaultValue, "Ensayo por defecto");
        }
    }
}
