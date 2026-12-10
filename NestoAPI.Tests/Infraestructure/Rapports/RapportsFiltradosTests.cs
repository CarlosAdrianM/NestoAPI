using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Infraestructure.PedidosVenta.Permisos;
using NestoAPI.Infraestructure.Rapports;
using NestoAPI.Infraestructure.Seguridad;
using NestoAPI.Models;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Security.Principal;
using System.Threading.Tasks;
using System.Web.Http;
using System.Web.Http.Controllers;
using System.Web.Http.Routing;

namespace NestoAPI.Tests.Infraestructure.Rapports
{
    /// <summary>
    /// Sugerencia 1628 (Carlos 10/12/26): la búsqueda de rapports por una palabra trae por defecto solo los de los clientes de quien busca
    /// (el vendedor de la ficha HOY, en cualquier contacto o por grupo de productos, con su equipo), y «todos» solo para quien ya podía
    /// ver los clientes de todos los vendedores. Sin el parámetro nuevo, la acción de siempre.
    /// </summary>
    [TestClass]
    public class RapportsFiltradosTests
    {
        // Clientes: 100 es de AA (contacto 0) y de BB (contacto 1); 200 es de CC con AA de peluquería; 300 es de CC; 400 de DD (equipo de AA).
        private static IQueryable<Cliente> Clientes() => new List<Cliente>
        {
            new Cliente { Empresa = "1", Nº_Cliente = "100", Contacto = "0", Vendedor = "AA ", Nombre = "UNO", Dirección = "C/ UNO" },
            new Cliente { Empresa = "1", Nº_Cliente = "100", Contacto = "1", Vendedor = "BB ", Nombre = "UNO BIS", Dirección = "C/ UNO BIS" },
            new Cliente { Empresa = "1", Nº_Cliente = "200", Contacto = "0", Vendedor = "CC ", Nombre = "DOS", Dirección = "C/ DOS" },
            new Cliente { Empresa = "1", Nº_Cliente = "300", Contacto = "0", Vendedor = "CC ", Nombre = "TRES", Dirección = "C/ TRES" },
            new Cliente { Empresa = "1", Nº_Cliente = "400", Contacto = "0", Vendedor = "DD ", Nombre = "CUATRO", Dirección = "C/ CUATRO" }
        }.AsQueryable();

        private static IQueryable<VendedorClienteGrupoProducto> Grupos() => new List<VendedorClienteGrupoProducto>
        {
            new VendedorClienteGrupoProducto { Empresa = "1", Cliente = "200", Contacto = "0", GrupoProducto = "PEL", Vendedor = "AA " }
        }.AsQueryable();

        private static SeguimientoCliente Rapport(int id, string cliente, string contacto, string vendedorQueLoEscribio, string comentarios)
        {
            Cliente ficha = Clientes().First(c => c.Nº_Cliente == cliente && c.Contacto == contacto);
            return new SeguimientoCliente
            {
                Empresa = "1", NºOrden = id, Número = cliente, Contacto = contacto, Vendedor = vendedorQueLoEscribio, Tipo = "V ",
                Comentarios = comentarios, Cliente = ficha
            };
        }

        // 1: de su cliente, lo escribió otro (el vendedor anterior). 2: el contacto 1 del 100 (de BB). 3: el 200, suyo por peluquería.
        // 4: de un cliente ajeno. 5: de su cliente, otra palabra. 6: del 400, de DD (su equipo si es jefe).
        private static IQueryable<SeguimientoCliente> Seguimientos() => new List<SeguimientoCliente>
        {
            Rapport(1, "100", "0", "ZZ", "Quiere la presoterapia nueva"),
            Rapport(2, "100", "1", "BB", "presoterapia en la otra tienda"),
            Rapport(3, "200", "0", "CC", "Preguntó por la presoterapia"),
            Rapport(4, "300", "0", "CC", "presoterapia a buen precio"),
            Rapport(5, "100", "0", "AA", "Cremas"),
            Rapport(6, "400", "0", "DD", "presoterapia de su equipo"),
            new SeguimientoCliente { Empresa = "1", NºOrden = 7, Número = "100", Contacto = "0", Tipo = "V", Comentarios = null }
        }.AsQueryable();

        private static int[] Ids(IEnumerable<SeguimientoClienteDTO> lista) => lista.Select(r => r.Id).OrderBy(i => i).ToArray();

        private static int[] Filtrar(List<string> vendedores, string filtro = "presoterapia")
            => ReglaRapportsFiltrados.Proyectar(ReglaRapportsFiltrados.Filtrar(Seguimientos(), Clientes(), Grupos(), filtro, vendedores))
                .Select(r => r.Id).OrderBy(i => i).ToArray();

        // ---------- La regla: qué rapports ----------

        [TestMethod]
        public void MisClientes_PorElVendedorDeLaFichaHoy_CualquierContactoYGrupo_AunqueLoEscribieraOtro()
        {
            CollectionAssert.AreEqual(new[] { 1, 2, 3 }, Filtrar(new List<string> { "AA" }),
                "1 lo escribió el vendedor anterior; 2 es otro contacto de su cliente; 3 es suyo por peluquería; 4 y 6 no son suyos");
        }

        [TestMethod]
        public void JefeDeEquipo_VeLosDeSuEquipo()
        {
            CollectionAssert.AreEqual(new[] { 1, 2, 3, 6 }, Filtrar(new List<string> { "AA", "DD" }));
        }

        [TestMethod]
        public void Todos_SinFiltrarPorVendedor_YSoloLaPalabra()
        {
            CollectionAssert.AreEqual(new[] { 1, 2, 3, 4, 6 }, Filtrar(null));
        }

        [TestMethod]
        public void LaProyeccion_EsLaDeSiempre_ConElNombreDeLaFicha_YDelMasNuevoAlMasViejo()
        {
            List<SeguimientoClienteDTO> lista = ReglaRapportsFiltrados.Proyectar(ReglaRapportsFiltrados.Filtrar(Seguimientos(), Clientes(), Grupos(),
                "presoterapia", new List<string> { "AA" })).ToList();

            CollectionAssert.AreEqual(new[] { 3, 2, 1 }, lista.Select(r => r.Id).ToArray());
            Assert.AreEqual("UNO", lista.Single(r => r.Id == 1).Nombre);
            Assert.AreEqual("ZZ", lista.Single(r => r.Id == 1).Vendedor, "El vendedor del rapport sigue siendo quien lo escribió");
            Assert.AreEqual("V", lista.Single(r => r.Id == 1).Tipo);
        }

        // ---------- La regla: quién puede pedir «todos» ----------

        private static UsuarioAccesoPedido Usuario(string vendedor = "AA", params string[] grupos)
            => new UsuarioAccesoPedido { Usuario = "usuario.prueba", Vendedor = vendedor, Equipo = vendedor == null ? new List<string>() : new List<string> { vendedor }, Grupos = grupos.ToList() };

        [DataTestMethod]
        [DataRow("Administración")]
        [DataRow("Dirección")]
        [DataRow("Informática")]
        public void PuedenVerTodos_LosGruposDeOficinaQueYaVeianTodosLosClientes_SinLeerParametros(string grupo)
        {
            int lecturas = 0;
            Assert.IsTrue(ReglaRapportsFiltrados.PuedeVerTodos(Usuario("AA", grupo), clave => { lecturas++; return null; }));
            Assert.AreEqual(0, lecturas);
        }

        [DataTestMethod]
        [DataRow("1", null, true)]
        [DataRow("true", null, true)]
        [DataRow(" TRUE ", null, true)]
        [DataRow(null, "1", true)]
        [DataRow("0", "0", false)]
        [DataRow(null, null, false)]
        [DataRow("sí", "true", false)]
        public void PuedenVerTodos_ConLosParametrosDeVerTodosLosClientes(string verClientesTodos, string verTodosLosPedidos, bool esperado)
        {
            var valores = new Dictionary<string, string>
            {
                { ReglaRapportsFiltrados.PARAMETRO_VER_CLIENTES_TODOS, verClientesTodos },
                { ClientesDelVendedor.PARAMETRO_VER_TODOS, verTodosLosPedidos }
            };
            Assert.AreEqual(esperado, ReglaRapportsFiltrados.PuedeVerTodos(Usuario("AA", "Tiendas", "Vendedores"), clave => valores[clave]));
        }

        [TestMethod]
        public void NoPuedenVerTodos_NiElClienteDeLaTienda_NiSinUsuario()
        {
            Assert.IsFalse(ReglaRapportsFiltrados.PuedeVerTodos(new UsuarioAccesoPedido { Usuario = "x", EsClienteTienda = true, Grupos = new List<string> { "Dirección" } }, c => "1"));
            Assert.IsFalse(ReglaRapportsFiltrados.PuedeVerTodos(new UsuarioAccesoPedido(), c => "1"));
            Assert.IsFalse(ReglaRapportsFiltrados.PuedeVerTodos(null, c => "1"));
        }

        // ---------- El servicio: el alcance con el usuario del token ----------

        private static ServicioRapportsFiltrados Servicio(UsuarioAccesoPedido usuario, Dictionary<string, string> parametros = null)
            => new ServicioRapportsFiltrados(p => Task.FromResult(usuario),
                (u, clave) => parametros != null && parametros.TryGetValue(clave, out string v) ? v : null);

        private static Task<ResultadoRapportsFiltrados> Buscar(ServicioRapportsFiltrados servicio, string filtro, bool todos)
            => servicio.Buscar(new GenericPrincipal(new GenericIdentity("usuario.prueba"), new string[0]), filtro, todos, Seguimientos(), Clientes(), Grupos());

        [TestMethod]
        public async Task Servicio_SoloMisClientes_ConElVendedorYElEquipoDelToken()
        {
            ResultadoRapportsFiltrados r = await Buscar(Servicio(Usuario("AA")), "presoterapia", false);

            Assert.IsFalse(r.SinPermiso);
            CollectionAssert.AreEqual(new[] { 1, 2, 3 }, Ids(r.Rapports));
        }

        [TestMethod]
        public async Task Servicio_Todos_SinPermiso_Es403_YNoBusca()
        {
            ResultadoRapportsFiltrados r = await Buscar(Servicio(Usuario("AA", "Tiendas")), "presoterapia", true);

            Assert.IsTrue(r.SinPermiso);
            Assert.AreEqual(ReglaRapportsFiltrados.MOTIVO_SIN_PERMISO, r.Motivo);
            Assert.AreEqual(0, r.Rapports.Count);
        }

        [TestMethod]
        public async Task Servicio_Todos_ConElParametro_TraeLosDeTodos()
        {
            var parametros = new Dictionary<string, string> { { ReglaRapportsFiltrados.PARAMETRO_VER_CLIENTES_TODOS, "1" } };

            ResultadoRapportsFiltrados r = await Buscar(Servicio(Usuario("AA", "Tiendas"), parametros), "presoterapia", true);

            CollectionAssert.AreEqual(new[] { 1, 2, 3, 4, 6 }, Ids(r.Rapports));
            Assert.IsTrue(await Servicio(Usuario("AA", "Tiendas"), parametros).PuedeVerTodos(null));
            Assert.IsFalse(await Servicio(Usuario("AA", "Tiendas")).PuedeVerTodos(null));
        }

        [TestMethod]
        public async Task Servicio_SinVendedor_YSinTodos_NadaQueBuscar()
        {
            ResultadoRapportsFiltrados r = await Buscar(Servicio(Usuario(null, "Almacén")), "presoterapia", false);

            Assert.IsFalse(r.SinPermiso);
            Assert.AreEqual(0, r.Rapports.Count);
        }

        [DataTestMethod]
        [DataRow("")]
        [DataRow("   ")]
        [DataRow(null)]
        public async Task Servicio_SinTexto_NoTraeNada(string filtro)
        {
            ResultadoRapportsFiltrados r = await Buscar(Servicio(Usuario("AA", "Dirección")), filtro, true);

            Assert.IsFalse(r.SinPermiso);
            Assert.AreEqual(0, r.Rapports.Count, "Antes un filtro vacío traía todos los rapports");
        }

        [TestMethod]
        public async Task Servicio_ClienteDeLaTienda_SinPermiso()
        {
            ResultadoRapportsFiltrados r = await Buscar(Servicio(new UsuarioAccesoPedido { Usuario = "x", EsClienteTienda = true }), "presoterapia", false);

            Assert.IsTrue(r.SinPermiso);
        }

        // ---------- Enrutado: NestoApp y el Nesto publicado siguen en la acción de siempre ----------

        private static HttpActionDescriptor AccionPara(string consulta)
        {
            var config = new HttpConfiguration();
            config.MapHttpAttributeRoutes();
            config.Routes.MapHttpRoute("DefaultApi", "api/{controller}/{id}", new { id = RouteParameter.Optional });
            config.EnsureInitialized();
            var request = new HttpRequestMessage(HttpMethod.Get, "http://localhost/api/SeguimientosClientes" + consulta);
            IHttpRouteData routeData = config.Routes.GetRouteData(request);
            request.SetConfiguration(config);
            request.SetRouteData(routeData);
            HttpControllerDescriptor descriptor = config.Services.GetHttpControllerSelector().SelectController(request);
            var contexto = new HttpControllerContext(config, routeData, request) { ControllerDescriptor = descriptor };
            return config.Services.GetActionSelector().SelectAction(contexto);
        }

        private static string Firma(HttpActionDescriptor accion)
            => accion.ActionName + "(" + string.Join(",", accion.GetParameters().Select(p => p.ParameterName)) + ")";

        [DataTestMethod]
        [DataRow("?vendedor=AA&filtro=presoterapia", "GetSeguimientosClientes(vendedor,filtro)")]
        [DataRow("?vendedor=&filtro=presoterapia", "GetSeguimientosClientes(vendedor,filtro)")]
        [DataRow("?vendedor=AA&fecha=2026-12-10T00:00:00", "GetSeguimientosClientes(vendedor,fecha)")]
        [DataRow("?empresa=1&cliente=100&contacto=0", "GetSeguimientosClientes(empresa,cliente,contacto,incluirEquivalentes)")]
        [DataRow("?filtro=presoterapia&todosLosVendedores=false", "GetSeguimientosClientes(filtro,todosLosVendedores)")]
        [DataRow("?filtro=presoterapia&todosLosVendedores=true", "GetSeguimientosClientes(filtro,todosLosVendedores)")]
        [DataRow("/PuedeVerTodosLosVendedores", "GetPuedeVerTodosLosVendedores()")]
        public void Enrutado_CadaConsultaVaASuAccion(string consulta, string firma)
        {
            Assert.AreEqual(firma, Firma(AccionPara(consulta)));
        }
    }
}
