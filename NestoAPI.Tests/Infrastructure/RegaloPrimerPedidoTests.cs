using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Controllers;
using NestoAPI.Infraestructure;
using NestoAPI.Infraestructure.PedidosVenta;
using NestoAPI.Infraestructure.ValidadoresPedido;
using NestoAPI.Models;
using NestoAPI.Models.PedidosVenta;
using System.Collections.Generic;
using System.Linq;
using System.Web.Http.Results;

namespace NestoAPI.Tests.Infrastructure
{
    /// <summary>NestoAPI#912: el regalo de bienvenida (planning 39322) en el primer pedido de cada cliente.</summary>
    [TestClass]
    public class RegaloPrimerPedidoTests
    {
        private const string PLANNING = "39322";

        private class RepositorioFalso : IRepositorioRegaloPrimerPedido
        {
            public string Producto { get; set; } = PLANNING;
            public bool TieneLineas { get; set; }
            public int LlamadasLineas { get; private set; }
            public List<string> Equivalentes { get; set; }
            public IReadOnlyList<string> ClientesPreguntados { get; private set; }
            public int PedidoPreguntado { get; private set; }

            public string LeerProductoBienvenida() => Producto;

            public IReadOnlyList<string> ClientesEquivalentes(string empresa, string cliente)
                => Equivalentes ?? new List<string> { cliente };

            public bool TieneLineasAnteriores(string empresa, IReadOnlyList<string> clientes, int pedido)
            {
                LlamadasLineas++;
                ClientesPreguntados = clientes;
                PedidoPreguntado = pedido;
                return TieneLineas;
            }

            public int PendientesEnElPedido { get; set; }
            public int PedidoDeLasPendientes { get; private set; }

            public int UnidadesPendientesEnElPedido(string empresa, int pedido, string producto, string almacen)
            {
                PedidoDeLasPendientes = pedido;
                return PendientesEnElPedido;
            }
        }

        private IServicioPrecios servicioAnterior;
        private IRepositorioRegaloPrimerPedido repositorioAnterior;
        private RepositorioFalso repositorio;
        private IServicioPrecios servicio;

        [TestInitialize]
        public void Inicializar()
        {
            servicioAnterior = GestorPrecios.servicio;
            repositorioAnterior = RegaloPrimerPedido.Repositorio;
            repositorio = new RepositorioFalso();
            RegaloPrimerPedido.Repositorio = repositorio;
            RegaloPrimerPedido.Invalidar();

            servicio = A.Fake<IServicioPrecios>();
            GestorPrecios.servicio = servicio;
            _ = A.CallTo(() => servicio.BuscarProducto("AA11")).Returns(new Producto { Número = "AA11", PVP = 10, Grupo = "COS", SubGrupo = "001", Estado = 0 });
            _ = A.CallTo(() => servicio.BuscarProducto("MUESTRA")).Returns(new Producto { Número = "MUESTRA", PVP = 1, Grupo = "COS", SubGrupo = "MMP", Estado = 0 });
            _ = A.CallTo(() => servicio.BuscarProducto(PLANNING)).Returns(Planning());
            // Por defecto hay stock del regalo (sin stock no se propone: Carlos 03/12/26); las pruebas de «sin stock» lo cambian.
            _ = A.CallTo(() => servicio.BuscarStockDisponibleParaRegalar(A<string>._, A<string>._)).Returns(5);
        }

        [TestCleanup]
        public void Limpiar()
        {
            GestorPrecios.servicio = servicioAnterior;
            RegaloPrimerPedido.Repositorio = repositorioAnterior;
            RegaloPrimerPedido.Invalidar();
        }

        private static Producto Planning(short? estado = 0, string grupo = "COS")
            => new Producto { Número = PLANNING, Nombre = "PLANNING NV", PVP = 4, Grupo = grupo, SubGrupo = "MMP", Familia = "Genericos", IVA_Repercutido = "G21", Estado = estado };

        private static LineaPedidoVentaDTO Linea(string producto, int cantidad, decimal precio, bool regalo, string grupo = "COS", string subgrupo = null)
            => new LineaPedidoVentaDTO
            {
                tipoLinea = 1,
                Producto = producto,
                Cantidad = cantidad,
                PrecioUnitario = precio,
                AplicarDescuento = true,
                DescuentoLinea = regalo ? 1M : 0M,
                GrupoProducto = grupo,
                SubgrupoProducto = subgrupo
            };

        /// <summary>Pedido con <paramref name="unidadesCobradas"/> del AA11 a 10 €, una muestra de 1 € y <paramref name="planning"/> plannings de regalo.</summary>
        private PedidoVentaDTO Pedido(int unidadesCobradas, int planning, int numero = 0)
        {
            var pedido = new PedidoVentaDTO { empresa = "1", cliente = "5", contacto = "0", numero = numero };
            pedido.Lineas.Add(Linea("AA11", unidadesCobradas, 10, regalo: false));
            pedido.Lineas.Add(Linea("MUESTRA", 1, 1, regalo: true, subgrupo: "MMP"));
            if (planning > 0)
            {
                pedido.Lineas.Add(Linea(PLANNING, planning, 4, regalo: true, subgrupo: "MMP"));
            }
            _ = A.CallTo(() => servicio.CalcularImporteGrupo(pedido, "COS", "MMP")).Returns(1M + (4M * planning));
            return pedido;
        }

        // ---- LA REGLA (pura) ----

        [TestMethod]
        public void UnidadesExentas_UnaUnidadDeRegaloEnElPrimerPedido_EsUna()
        {
            Assert.AreEqual(1, ReglaRegaloPrimerPedido.UnidadesExentas(Pedido(2, 1), PLANNING, () => true));
        }

        [TestMethod]
        public void UnidadesExentas_DosUnidades_SoloUnaEsExenta()
        {
            Assert.AreEqual(1, ReglaRegaloPrimerPedido.UnidadesExentas(Pedido(2, 2), PLANNING, () => true));
        }

        [TestMethod]
        public void UnidadesExentas_NoEsElPrimerPedido_Ninguna()
        {
            Assert.AreEqual(0, ReglaRegaloPrimerPedido.UnidadesExentas(Pedido(2, 1), PLANNING, () => false));
        }

        [TestMethod]
        public void UnidadesExentas_SinElRegaloEnElPedido_NoPreguntaSiEsElPrimero()
        {
            bool preguntado = false;
            Assert.AreEqual(0, ReglaRegaloPrimerPedido.UnidadesExentas(Pedido(2, 0), PLANNING, () => preguntado = true));
            Assert.IsFalse(preguntado);
        }

        [TestMethod]
        public void UnidadesExentas_ElPlanningCobradoNoEsRegalo_Ninguna()
        {
            PedidoVentaDTO pedido = Pedido(2, 0);
            pedido.Lineas.Add(Linea(PLANNING, 1, 4, regalo: false));
            Assert.AreEqual(0, ReglaRegaloPrimerPedido.UnidadesExentas(pedido, PLANNING, () => true));
        }

        [TestMethod]
        public void UnidadesExentas_ElPlanningDeUnaOferta_NoEsElRegaloDeBienvenida()
        {
            PedidoVentaDTO pedido = Pedido(2, 1);
            pedido.Lineas.Single(l => l.Producto == PLANNING).oferta = 7;
            Assert.AreEqual(0, ReglaRegaloPrimerPedido.UnidadesExentas(pedido, PLANNING, () => true));
        }

        [TestMethod]
        public void ProductoConfigurado_VacioONulo_Apagado()
        {
            Assert.IsNull(ReglaRegaloPrimerPedido.ProductoConfigurado(null));
            Assert.IsNull(ReglaRegaloPrimerPedido.ProductoConfigurado("   "));
            Assert.AreEqual(PLANNING, ReglaRegaloPrimerPedido.ProductoConfigurado(" 39322 "));
        }

        [TestMethod]
        public void Proponer_ProductoNuloOSinEstado_NoSePropone()
        {
            Assert.IsNull(ReglaRegaloPrimerPedido.Proponer(PLANNING, Planning(estado: -1), true, 10, "ALG"));
            Assert.IsNull(ReglaRegaloPrimerPedido.Proponer(PLANNING, Planning(estado: null), true, 10, "ALG"));
            Assert.IsNull(ReglaRegaloPrimerPedido.Proponer(PLANNING, null, true, 10, "ALG"));
        }

        [TestMethod]
        public void Proponer_NoEsElPrimerPedido_NoSePropone()
        {
            Assert.IsNull(ReglaRegaloPrimerPedido.Proponer(PLANNING, Planning(), false, 10, "ALG"));
        }

        [TestMethod]
        public void Proponer_PrimerPedido_UnaUnidadAlCienPorCienConSuMotivo()
        {
            RegaloPrimerPedidoDTO regalo = ReglaRegaloPrimerPedido.Proponer(PLANNING, Planning(), true, 25, "ALG");

            Assert.AreEqual(PLANNING, regalo.Producto);
            Assert.AreEqual("PLANNING NV", regalo.Texto);
            Assert.AreEqual(1, regalo.Cantidad);
            Assert.AreEqual(1M, regalo.Descuento);
            Assert.AreEqual(4M, regalo.Precio);
            Assert.AreEqual("G21", regalo.Iva);
            Assert.AreEqual("MMP", regalo.Subgrupo);
            Assert.AreEqual("Regalo de bienvenida por su primer pedido", regalo.Motivo);
            Assert.AreEqual(25, regalo.Disponible);
        }

        [TestMethod]
        public void Proponer_SinStock_NoSePropone_ComoSiNoExistiera()
        {
            // Carlos 03/12/26: «Si no hay stock, no se tiene ni que ofrecer, directamente como si no existiera».
            Assert.IsNull(ReglaRegaloPrimerPedido.Proponer(PLANNING, Planning(), true, 0, "ALG"));
            Assert.IsNull(ReglaRegaloPrimerPedido.Proponer(PLANNING, Planning(), true, -3, null));
            Assert.IsNotNull(ReglaRegaloPrimerPedido.Proponer(PLANNING, Planning(), true, 1, "ALG"), "con una unidad, sí");
        }

        [TestMethod]
        public void Proponer_Ficticio_SinStockSePropone_ComoEnElValidadorDeRegalosSinStock()
        {
            Producto ficticio = Planning();
            ficticio.Ficticio = true;

            Assert.IsNotNull(ReglaRegaloPrimerPedido.Proponer(PLANNING, ficticio, true, 0, "ALG"));
        }

        [TestMethod]
        public void Sql_CortaEnLaPrimeraLineaSinBloqueosYSoloAnterioresAlPedido()
        {
            string conPedido = RepositorioRegaloPrimerPedidoSql.Sql(2, true);
            StringAssert.Contains(conPedido, "TOP (1)");
            StringAssert.Contains(conPedido, "WITH (NOLOCK)");
            StringAssert.Contains(conPedido, "[Nº Cliente] IN (@c0, @c1)");
            StringAssert.Contains(conPedido, "Empresa IN (@empresa, @espejo)");
            StringAssert.Contains(conPedido, "Estado >= @pendiente");
            StringAssert.Contains(conPedido, "[Número] < @pedido");
            Assert.IsFalse(RepositorioRegaloPrimerPedidoSql.Sql(1, false).Contains("@pedido"));
        }

        // ---- Validación: el 5 % de material promocional ----

        [TestMethod]
        public void Validacion_PrimerPedidoConPlanningYMuestrasJustoEnEl5PorCiento_Pasa()
        {
            // Base 20 € → 5 % = 1 €. Muestra 1 € + planning 4 €: sin la exención serían 5 € y no pasaría.
            PedidoVentaDTO pedido = Pedido(2, 1);

            Assert.IsTrue(GestorPrecios.ComprobarValidadoresDeAceptacion(pedido, "MUESTRA", servicio).ValidacionSuperada);
            Assert.IsTrue(GestorPrecios.ComprobarValidadoresDeAceptacion(pedido, PLANNING, servicio).ValidacionSuperada);
            Assert.AreEqual(1, repositorio.LlamadasLineas, "Una sola consulta en toda la validación (caché corta)");
        }

        [TestMethod]
        public void Validacion_PrimerPedidoConPlanningYMuestras_ElPedidoEnteroEsValido()
        {
            PedidoVentaDTO pedido = Pedido(2, 1);
            _ = A.CallTo(() => servicio.BuscarStockDisponibleParaRegalar(A<string>._, A<string>._)).Returns(100);

            RespuestaValidacion respuesta = GestorPrecios.EsPedidoValido(pedido, servicio);

            Assert.IsTrue(respuesta.ValidacionSuperada, string.Join(" | ", respuesta.Motivos ?? new List<string> { respuesta.Motivo }));
        }

        [TestMethod]
        public void Validacion_SegundoPedidoConPlanningYMuestras_ElPedidoEnteroNoEsValido()
        {
            repositorio.TieneLineas = true;
            PedidoVentaDTO pedido = Pedido(2, 1);
            _ = A.CallTo(() => servicio.BuscarStockDisponibleParaRegalar(A<string>._, A<string>._)).Returns(100);

            RespuestaValidacion respuesta = GestorPrecios.EsPedidoValido(pedido, servicio);

            Assert.IsFalse(respuesta.ValidacionSuperada);
        }

        [TestMethod]
        public void Validacion_SegundoPedidoConPlanning_CuentaComoSiempre()
        {
            repositorio.TieneLineas = true;
            PedidoVentaDTO pedido = Pedido(2, 1);

            RespuestaValidacion muestra = GestorPrecios.ComprobarValidadoresDeAceptacion(pedido, "MUESTRA", servicio);
            RespuestaValidacion planning = GestorPrecios.ComprobarValidadoresDeAceptacion(pedido, PLANNING, servicio);

            Assert.IsFalse(muestra.ValidacionSuperada);
            StringAssert.Contains(muestra.Motivo, "supera el 5 %");
            Assert.IsFalse(planning.ValidacionSuperada);
        }

        [TestMethod]
        public void Validacion_DosUnidadesDePlanning_LaSegundaCuenta_SiCabeEnEl5PorCientoPasa()
        {
            // Base 100 € → 5 €. Muestra 1 € + la segunda unidad 4 € = 5 €: cabe. La primera no cuenta.
            PedidoVentaDTO pedido = Pedido(10, 2);

            Assert.IsTrue(GestorPrecios.ComprobarValidadoresDeAceptacion(pedido, "MUESTRA", servicio).ValidacionSuperada);
            Assert.IsTrue(GestorPrecios.ComprobarValidadoresDeAceptacion(pedido, PLANNING, servicio).ValidacionSuperada);
        }

        [TestMethod]
        public void Validacion_DosUnidadesDePlanning_LaSegundaCuenta_SiNoCabeNoPasa()
        {
            // Base 80 € → 4 €. Muestra 1 € + la segunda unidad 4 € = 5 € > 4 €.
            PedidoVentaDTO pedido = Pedido(8, 2);

            Assert.IsFalse(new ValidadorRegaloPrimerPedido().EsPedidoValido(pedido, PLANNING, servicio).ValidacionSuperada);
            Assert.IsFalse(GestorPrecios.ComprobarValidadoresDeAceptacion(pedido, PLANNING, servicio).ValidacionSuperada);
            Assert.IsFalse(GestorPrecios.ComprobarValidadoresDeAceptacion(pedido, "MUESTRA", servicio).ValidacionSuperada);
        }

        [TestMethod]
        public void Validacion_FuncionApagada_ElPlanningCuentaComoSiempreYNoSeConsultaNada()
        {
            repositorio.Producto = null;
            PedidoVentaDTO pedido = Pedido(2, 1);

            Assert.IsFalse(GestorPrecios.ComprobarValidadoresDeAceptacion(pedido, "MUESTRA", servicio).ValidacionSuperada);
            Assert.AreEqual(0, repositorio.LlamadasLineas);
        }

        [TestMethod]
        public void Validacion_PlanningQueNoEsCosmetica_UnaUnidadEnElPrimerPedidoSeAcepta()
        {
            _ = A.CallTo(() => servicio.BuscarProducto(PLANNING)).Returns(Planning(grupo: "GEN"));
            PedidoVentaDTO pedido = Pedido(2, 1);
            _ = A.CallTo(() => servicio.CalcularImporteGrupo(pedido, "COS", "MMP")).Returns(1M); // la ficha no es COS: no entra en el importe

            Assert.IsTrue(GestorPrecios.ComprobarValidadoresDeAceptacion(pedido, PLANNING, servicio).ValidacionSuperada);
            Assert.IsTrue(GestorPrecios.ComprobarValidadoresDeAceptacion(pedido, "MUESTRA", servicio).ValidacionSuperada);
        }

        [TestMethod]
        public void Validacion_AlModificarUnPedidoGuardado_PreguntaPorLosAnterioresAEl()
        {
            PedidoVentaDTO pedido = Pedido(2, 1, numero: 931000);

            _ = GestorPrecios.ComprobarValidadoresDeAceptacion(pedido, PLANNING, servicio);

            Assert.AreEqual(931000, repositorio.PedidoPreguntado);
        }

        // ---- La propuesta (GET) ----

        [TestMethod]
        public void Consultar_PrimerPedidoConEquivalentes_PreguntaPorTodasLasFichas()
        {
            repositorio.Equivalentes = new List<string> { "5", "4" };
            _ = A.CallTo(() => servicio.BuscarStockDisponibleParaRegalar(PLANNING, "ALG")).Returns(3);

            RegaloPrimerPedidoDTO regalo = ServicioRegaloPrimerPedido.Consultar("1", "5", 0, "ALG", servicio);

            Assert.IsNotNull(regalo);
            Assert.AreEqual(3, regalo.Disponible);
            CollectionAssert.AreEquivalent(new[] { "5", "4" }, repositorio.ClientesPreguntados.ToArray());
        }

        [TestMethod]
        public void Consultar_ClienteQueYaHaComprado_NoSePropone()
        {
            repositorio.TieneLineas = true;
            Assert.IsNull(ServicioRegaloPrimerPedido.Consultar("1", "5", 0, "ALG", servicio));
        }

        [TestMethod]
        public void Consultar_ProductoDeBienvenidaNulo_NoSeProponeNiSeConsultaElCliente()
        {
            _ = A.CallTo(() => servicio.BuscarProducto(PLANNING)).Returns(Planning(estado: -1));
            Assert.IsNull(ServicioRegaloPrimerPedido.Consultar("1", "5", 0, "ALG", servicio));
            Assert.AreEqual(0, repositorio.LlamadasLineas);
        }

        [TestMethod]
        public void Consultar_SinStockEnElAlmacenDelPedido_Null_YConStockEnOtro_NoCuenta()
        {
            _ = A.CallTo(() => servicio.BuscarStockDisponibleParaRegalar(PLANNING, "ALG")).Returns(0);
            _ = A.CallTo(() => servicio.BuscarStockDisponibleParaRegalar(PLANNING, "REI")).Returns(8);

            Assert.IsNull(ServicioRegaloPrimerPedido.Consultar("1", "5", 0, "ALG", servicio));
            Assert.IsNotNull(ServicioRegaloPrimerPedido.Consultar("1", "5", 0, "REI", servicio));
        }

        [TestMethod]
        public void Consultar_UnoEnStockYUnoPendienteDeEntregar_NoSePropone()
        {
            // Carlos 03/12/26: «Si tengo 1 en stock y 1 pendiente de entregar, tampoco lo ofrecemos». BuscarStockDisponibleParaRegalar es
            // ya el disponible (stock − pendiente de entregar + reposición pendiente), el mismo que usa ValidadorRegaloSinStock.
            const int stock = 1, pendienteDeEntregar = 1;
            _ = A.CallTo(() => servicio.BuscarStockDisponibleParaRegalar(PLANNING, "ALG")).Returns(stock - pendienteDeEntregar);

            Assert.IsNull(ServicioRegaloPrimerPedido.Consultar("1", "5", 0, "ALG", servicio));
        }

        [TestMethod]
        public void Consultar_AlModificarSuPedido_SuPropiaLineaNoSeRestaASiMisma()
        {
            // El pedido 900 ya lleva la unidad de bienvenida pendiente: el disponible (0) ya la ha restado.
            _ = A.CallTo(() => servicio.BuscarStockDisponibleParaRegalar(PLANNING, "ALG")).Returns(0);
            repositorio.PendientesEnElPedido = 1;

            RegaloPrimerPedidoDTO enSuPedido = ServicioRegaloPrimerPedido.Consultar("1", "5", 900, "ALG", servicio);
            RegaloPrimerPedidoDTO nuevo = ServicioRegaloPrimerPedido.Consultar("1", "5", 0, "ALG", servicio);

            Assert.IsNotNull(enSuPedido);
            Assert.AreEqual(900, repositorio.PedidoDeLasPendientes);
            Assert.IsNull(nuevo, "en un pedido nuevo no hay nada propio que devolver");
        }

        [TestMethod]
        public void Sql_PendientesEnElPedido_LoMismoQueRestaElDisponible()
        {
            string sql = RepositorioRegaloPrimerPedidoSql.SqlPendientesEnElPedido(true);
            StringAssert.Contains(sql, "WITH (NOLOCK)");
            StringAssert.Contains(sql, "[Número] = @pedido");
            StringAssert.Contains(sql, "Estado IN (@pendiente, @enCurso)");
            StringAssert.Contains(sql, "[Almacén] = @almacen");
            StringAssert.Contains(RepositorioRegaloPrimerPedidoSql.SqlPendientesEnElPedido(false), "@s0");
        }

        [TestMethod]
        public void Consultar_SinAlmacen_MiraElStockDeTodasLasSedes()
        {
            _ = A.CallTo(() => servicio.BuscarStockDisponibleParaRegalar(PLANNING, null)).Returns(0);

            Assert.IsNull(ServicioRegaloPrimerPedido.Consultar("1", "5", 0, " ", servicio));
            A.CallTo(() => servicio.BuscarStockDisponibleParaRegalar(PLANNING, null)).MustHaveHappened();
        }

        [TestMethod]
        public void Consultar_NoUsaLaCacheDeLaValidacion()
        {
            Assert.IsNotNull(ServicioRegaloPrimerPedido.Consultar("1", "5", 0, null, servicio));
            repositorio.TieneLineas = true; // acaba de guardar su primer pedido
            Assert.IsNull(ServicioRegaloPrimerPedido.Consultar("1", "5", 0, null, servicio));
        }

        [TestMethod]
        public void Controlador_SinRegalo_204()
        {
            repositorio.Producto = null;
            var controlador = new PedidosVentaRegaloPrimerPedidoController(() => servicio);

            var resultado = controlador.GetRegaloPrimerPedido("1", "5", "0") as StatusCodeResult;

            Assert.IsNotNull(resultado);
            Assert.AreEqual(System.Net.HttpStatusCode.NoContent, resultado.StatusCode);
        }

        [TestMethod]
        public void Controlador_PrimerPedido_200ConLaLinea()
        {
            var controlador = new PedidosVentaRegaloPrimerPedidoController(() => servicio);

            var resultado = controlador.GetRegaloPrimerPedido("1", "5", "0", "ALG") as OkNegotiatedContentResult<RegaloPrimerPedidoDTO>;

            Assert.IsNotNull(resultado);
            Assert.AreEqual(PLANNING, resultado.Content.Producto);
        }

        [TestMethod]
        public void Controlador_SinStock_204_ConStock_200()
        {
            _ = A.CallTo(() => servicio.BuscarStockDisponibleParaRegalar(PLANNING, "ALC")).Returns(0);
            _ = A.CallTo(() => servicio.BuscarStockDisponibleParaRegalar(PLANNING, "ALG")).Returns(3);
            var controlador = new PedidosVentaRegaloPrimerPedidoController(() => servicio);

            var sinStock = controlador.GetRegaloPrimerPedido("1", "5", "0", "ALC") as StatusCodeResult;
            var conStock = controlador.GetRegaloPrimerPedido("1", "5", "0", "ALG") as OkNegotiatedContentResult<RegaloPrimerPedidoDTO>;

            Assert.AreEqual(System.Net.HttpStatusCode.NoContent, sinStock.StatusCode);
            Assert.AreEqual(PLANNING, conStock.Content.Producto);
            Assert.AreEqual(3, conStock.Content.Disponible);
        }

        [TestMethod]
        public void Controlador_SinCliente_400()
        {
            var controlador = new PedidosVentaRegaloPrimerPedidoController(() => servicio);
            Assert.IsInstanceOfType(controlador.GetRegaloPrimerPedido("1", " "), typeof(BadRequestErrorMessageResult));
        }
    }
}
