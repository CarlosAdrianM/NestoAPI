using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Infraestructure.PedidosVenta.Permisos;
using NestoAPI.Models;
using System.Collections.Generic;
using System.Linq;

namespace NestoAPI.Tests.Infraestructure.PedidosVenta
{
    /// <summary>Permisos de los pedidos (Carlos 02/12/26), corte 3: las listas con los pedidos creados y la búsqueda con su alcance.</summary>
    [TestClass]
    public class ListasYBusquedaPedidosTests
    {
        // 1: de DV (David). 2: de LI (Lidia) y cogido por mjose. 3: de JE con DV de peluquería. 4: de JE.
        private static IQueryable<CabPedidoVta> Cabeceras() => new List<CabPedidoVta>
        {
            new CabPedidoVta { Empresa = "1", Número = 1, Vendedor = "DV", Nº_Cliente = "100" },
            new CabPedidoVta { Empresa = "1", Número = 2, Vendedor = "LI", Nº_Cliente = "100" },
            new CabPedidoVta { Empresa = "1", Número = 3, Vendedor = "JE", Nº_Cliente = "100" },
            new CabPedidoVta { Empresa = "1", Número = 4, Vendedor = "JE", Nº_Cliente = "100" }
        }.AsQueryable();

        private static IQueryable<VendedorPedidoGrupoProducto> Grupos() => new List<VendedorPedidoGrupoProducto>
        {
            new VendedorPedidoGrupoProducto { Empresa = "1", Pedido = 3, Vendedor = "DV" }
        }.AsQueryable();

        private static List<int> Numeros(IQueryable<CabPedidoVta> q) => q?.Select(c => c.Número).OrderBy(n => n).ToList() ?? new List<int>();

        [TestMethod]
        public void Lista_SinCreados_LosDeSusVendedoresComoAntes()
        {
            CollectionAssert.AreEqual(new[] { 1, 3 }, Numeros(FiltroPedidosDelUsuario.Aplicar(Cabeceras(), Grupos(), new List<string> { "DV" }, null)));
            CollectionAssert.AreEqual(new[] { 1, 3 }, Numeros(FiltroPedidosDelUsuario.Aplicar(Cabeceras(), Grupos(), new List<string> { "DV" }, new List<int>())));
        }

        [TestMethod]
        public void Lista_ConCreados_AnadeLosQueCreoAunqueElVendedorSeaOtro()
        {
            // María José (vendedora MJ, sin pedidos propios) cogió el 2 de Lidia
            CollectionAssert.AreEqual(new[] { 2 }, Numeros(FiltroPedidosDelUsuario.Aplicar(Cabeceras(), Grupos(), new List<string> { "MJ" }, new List<int> { 2 })));
            // y David ve los suyos más el que creó, sin repetir
            CollectionAssert.AreEqual(new[] { 1, 2, 3 }, Numeros(FiltroPedidosDelUsuario.Aplicar(Cabeceras(), Grupos(), new List<string> { "DV" }, new List<int> { 1, 2 })));
        }

        [TestMethod]
        public void ConsultasDeCreados_UsanElIndicePorUsuarioYTienenTope()
        {
            foreach (string sql in new[] { PedidosCreadosPorUsuario.SQL_PENDIENTES, PedidosCreadosPorUsuario.SQL_EN_ESTADO, PedidosCreadosPorUsuario.SQL_DE_CLIENTE })
            {
                StringAssert.StartsWith(sql, "SELECT TOP (500) p.Numero FROM dbo.PedidosVentaCreadores p");
                StringAssert.Contains(sql, "p.Usuario = @Usuario");
            }
            Assert.AreEqual(500, PedidosCreadosPorUsuario.MAXIMO);
        }

        [TestMethod]
        public void ConsultasDeCreados_SinUsuarioOSinBD_ListaVacia()
        {
            Assert.AreEqual(0, PedidosCreadosPorUsuario.Pendientes(null, "mjose").Count);
            Assert.AreEqual(0, PedidosCreadosPorUsuario.Pendientes(null, null).Count);
            Assert.AreEqual(0, PedidosCreadosPorUsuario.DeClientes(null, "mjose", "1", new List<string>()).Count);
        }

        // ---------- El texto de la búsqueda ----------

        [TestMethod]
        public void Buscar_NumeroCorto_EsElClienteExacto()
        {
            CriterioBusquedaPedidos criterio = ReglaBusquedaPedidos.Clasificar(" 15191 ");

            Assert.AreEqual(TipoBusquedaPedidos.Cliente, criterio.Tipo);
            Assert.AreEqual("15191", criterio.Valor);
        }

        [TestMethod]
        public void Buscar_Telefono_SinEspaciosNiPrefijo()
        {
            foreach (string escrito in new[] { "600 12 34 56", "+34 600 123 456", "0034600123456", "600-123-456", "(600) 123.456" })
            {
                CriterioBusquedaPedidos criterio = ReglaBusquedaPedidos.Clasificar(escrito);
                Assert.AreEqual(TipoBusquedaPedidos.Telefono, criterio.Tipo, escrito);
                Assert.AreEqual("600123456", criterio.Valor, escrito);
            }
        }

        [TestMethod]
        public void Buscar_Nombre_ConMinimoDeTresCaracteres()
        {
            Assert.AreEqual(TipoBusquedaPedidos.Nombre, ReglaBusquedaPedidos.Clasificar("salón").Tipo);
            CriterioBusquedaPedidos corto = ReglaBusquedaPedidos.Clasificar("sa");
            Assert.AreEqual(TipoBusquedaPedidos.NoValida, corto.Tipo);
            Assert.AreEqual(ReglaBusquedaPedidos.MOTIVO_VACIO, corto.Motivo);
            Assert.AreEqual(TipoBusquedaPedidos.NoValida, ReglaBusquedaPedidos.Clasificar("  ").Tipo);
        }

        [TestMethod]
        public void Buscar_Clientes_PorNumeroTelefonoYNombre()
        {
            IQueryable<Cliente> clientes = new List<Cliente>
            {
                new Cliente { Empresa = "1", Nº_Cliente = "100", Contacto = "0", Nombre = "SALON ANA", Teléfono = "916 234 567/600 12 34 56" },
                new Cliente { Empresa = "1", Nº_Cliente = "100", Contacto = "1", Nombre = "SALON ANA (2)", Teléfono = "" },
                new Cliente { Empresa = "1", Nº_Cliente = "200", Contacto = "0", Nombre = "ESTETICA LUZ", Teléfono = "600-999-888" },
                new Cliente { Empresa = "3", Nº_Cliente = "300", Contacto = "0", Nombre = "SALON OTRA EMPRESA", Teléfono = "600123456" }
            }.AsQueryable();

            CollectionAssert.AreEqual(new[] { "100" }, ReglaBusquedaPedidos.Clientes(clientes, "1", ReglaBusquedaPedidos.Clasificar("SALON")).ToList());
            CollectionAssert.AreEqual(new[] { "100" }, ReglaBusquedaPedidos.Clientes(clientes, "1", ReglaBusquedaPedidos.Clasificar("+34 600123456")).ToList());
            CollectionAssert.AreEqual(new[] { "200" }, ReglaBusquedaPedidos.Clientes(clientes, "1", ReglaBusquedaPedidos.Clasificar("600 999 888")).ToList());
            CollectionAssert.AreEqual(new[] { "200" }, ReglaBusquedaPedidos.Clientes(clientes, "1", ReglaBusquedaPedidos.Clasificar("200")).ToList());
            Assert.AreEqual(0, ReglaBusquedaPedidos.Clientes(clientes, "1", ReglaBusquedaPedidos.Clasificar("x")).Count());
        }

        // ---------- El alcance ----------

        [TestMethod]
        public void Alcance_Tiendas_Y_Oficina_CualquierPedido()
        {
            var tienda = new UsuarioAccesoPedido { Usuario = "paloma", Grupos = new List<string> { Constantes.GruposSeguridad.TIENDAS } };
            var almacen = new UsuarioAccesoPedido { Usuario = "pedro", Grupos = new List<string> { Constantes.GruposSeguridad.ALMACEN } };

            CollectionAssert.AreEqual(new[] { 1, 2, 3, 4 }, Numeros(ReglaBusquedaPedidos.Alcance(Cabeceras(), Grupos(), tienda, null)));
            CollectionAssert.AreEqual(new[] { 1, 2, 3, 4 }, Numeros(ReglaBusquedaPedidos.Alcance(Cabeceras(), Grupos(), almacen, null)));
        }

        [TestMethod]
        public void Alcance_Vendedor_SoloLosSuyosYLosQueCreo()
        {
            var david = new UsuarioAccesoPedido { Usuario = "david", Vendedor = "DV", Equipo = new List<string> { "DV" } };

            CollectionAssert.AreEqual(new[] { 1, 3 }, Numeros(ReglaBusquedaPedidos.Alcance(Cabeceras(), Grupos(), david, null)));
            CollectionAssert.AreEqual(new[] { 1, 3, 4 }, Numeros(ReglaBusquedaPedidos.Alcance(Cabeceras(), Grupos(), david, new List<int> { 4 })));
        }

        [TestMethod]
        public void Alcance_Centralita_SinVendedor_SoloLosQueCreo_YSinNadaNada()
        {
            var mariaJose = new UsuarioAccesoPedido { Usuario = "mjose", Grupos = new List<string> { Constantes.GruposSeguridad.VENDEDORES } };
            var compras = new UsuarioAccesoPedido { Usuario = "compras", Grupos = new List<string> { Constantes.GruposSeguridad.COMPRAS } };

            CollectionAssert.AreEqual(new[] { 2 }, Numeros(ReglaBusquedaPedidos.Alcance(Cabeceras(), Grupos(), mariaJose, new List<int> { 2 })));
            Assert.IsNull(ReglaBusquedaPedidos.Alcance(Cabeceras(), Grupos(), compras, new List<int>()));
            Assert.IsNull(ReglaBusquedaPedidos.Alcance(Cabeceras(), Grupos(), new UsuarioAccesoPedido(), null));
        }

        [TestMethod]
        public void Alcance_JefeDeEquipo_LosDeSuEquipo()
        {
            var jefe = new UsuarioAccesoPedido { Usuario = "jefe", Vendedor = "JF", Equipo = new List<string> { "JF", "LI", "JE" } };

            CollectionAssert.AreEqual(new[] { 2, 3, 4 }, Numeros(ReglaBusquedaPedidos.Alcance(Cabeceras(), Grupos(), jefe, null)));
        }
    }
}
