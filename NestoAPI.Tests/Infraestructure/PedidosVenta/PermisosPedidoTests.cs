using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Infraestructure;
using NestoAPI.Infraestructure.Exceptions;
using NestoAPI.Infraestructure.PedidosVenta.Permisos;
using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Security.Claims;
using System.Security.Principal;
using System.Threading.Tasks;

namespace NestoAPI.Tests.Infraestructure.PedidosVenta
{
    /// <summary>
    /// Permisos de los pedidos (Carlos 02/12/26), corte 2. El ejemplo de Carlos: un cliente de David (DV) llama, le atiende María José
    /// (centralita) y le coge un pedido. María José puede ampliarlo o modificarlo (lo creó), David también (es el vendedor); Lidia o
    /// Jesús (otros vendedores), no.
    /// </summary>
    [TestClass]
    public class PermisosPedidoTests
    {
        private const int PEDIDO = 932100;

        private static PedidoAcceso PedidoDeDavidCogidoPorMariaJose() => new PedidoAcceso
        {
            Empresa = "1",
            Numero = PEDIDO,
            Vendedor = "DV",
            VendedoresGrupo = new List<string>(),
            Creador = ReglaCreadorPedido.Resolver("mjose", null)
        };

        private static UsuarioAccesoPedido Usuario(string usuario, string vendedor = null, IEnumerable<string> equipo = null, params string[] grupos)
            => new UsuarioAccesoPedido
            {
                Usuario = usuario,
                Vendedor = vendedor,
                Equipo = (equipo ?? (vendedor == null ? new string[0] : new[] { vendedor })).ToList(),
                Grupos = grupos.ToList()
            };

        private static UsuarioAccesoPedido MariaJose() => Usuario("mjose", "MJ", null, Constantes.GruposSeguridad.VENDEDORES);
        private static UsuarioAccesoPedido David() => Usuario("david", "DV", null, Constantes.GruposSeguridad.VENDEDORES);
        private static UsuarioAccesoPedido Lidia() => Usuario("lidia", "LI", null, Constantes.GruposSeguridad.VENDEDORES);
        private static UsuarioAccesoPedido Jesus() => Usuario("jesus", "JE", null, Constantes.GruposSeguridad.VENDEDORES);

        [TestMethod]
        public void EjemploDeCarlos_MariaJoseLoCogio_PuedeModificarlo()
        {
            DecisionAccesoPedido decision = ReglaAccesoPedido.PuedeModificar(MariaJose(), PedidoDeDavidCogidoPorMariaJose());

            Assert.IsTrue(decision.Puede);
            Assert.AreEqual(ReglaAccesoPedido.RAZON_CREADOR, decision.Razon);
        }

        [TestMethod]
        public void EjemploDeCarlos_DavidEsElVendedor_PuedeModificarlo()
        {
            DecisionAccesoPedido decision = ReglaAccesoPedido.PuedeModificar(David(), PedidoDeDavidCogidoPorMariaJose());

            Assert.IsTrue(decision.Puede);
            Assert.AreEqual(ReglaAccesoPedido.RAZON_VENDEDOR, decision.Razon);
        }

        [TestMethod]
        public void EjemploDeCarlos_LidiaYJesus_NoPueden_ConElMotivoDeUsted()
        {
            foreach (UsuarioAccesoPedido otro in new[] { Lidia(), Jesus() })
            {
                DecisionAccesoPedido decision = ReglaAccesoPedido.PuedeModificar(otro, PedidoDeDavidCogidoPorMariaJose());

                Assert.IsFalse(decision.Puede, otro.Usuario);
                Assert.AreEqual("El pedido 932100 es de DV y lo creó mjose: solo ellos, su jefe de equipo, las tiendas, Almacén, Administración " +
                    "o Dirección pueden modificarlo.", decision.Motivo);
            }
        }

        [TestMethod]
        public void JefeDeEquipoDelVendedor_Puede()
        {
            UsuarioAccesoPedido jefe = Usuario("jefe", "JF", new[] { "JF", "DV", "LI" }, Constantes.GruposSeguridad.VENDEDORES);

            DecisionAccesoPedido decision = ReglaAccesoPedido.PuedeModificar(jefe, PedidoDeDavidCogidoPorMariaJose());

            Assert.IsTrue(decision.Puede);
            Assert.AreEqual(ReglaAccesoPedido.RAZON_JEFE_EQUIPO, decision.Razon);
        }

        [TestMethod]
        public void VendedorDeGrupo_DelPedido_Puede()
        {
            PedidoAcceso pedido = PedidoDeDavidCogidoPorMariaJose();
            pedido.VendedoresGrupo.Add("LI ");

            Assert.IsTrue(ReglaAccesoPedido.PuedeModificar(Lidia(), pedido).Puede);
        }

        [TestMethod]
        public void Tiendas_Puede_Siempre()
        {
            UsuarioAccesoPedido tienda = Usuario("paloma", null, null, Constantes.GruposSeguridad.TIENDAS);

            DecisionAccesoPedido decision = ReglaAccesoPedido.PuedeModificar(tienda, PedidoDeDavidCogidoPorMariaJose());

            Assert.IsTrue(decision.Puede);
            Assert.AreEqual(ReglaAccesoPedido.RAZON_TIENDAS, decision.Razon);
            Assert.IsTrue(ReglaAccesoPedido.PuedeConCualquierPedido(tienda));
        }

        [TestMethod]
        public void GruposDeOficina_Pueden_YComprasNo()
        {
            foreach (string grupo in new[] { Constantes.GruposSeguridad.ALMACEN, Constantes.GruposSeguridad.FACTURACION,
                Constantes.GruposSeguridad.ADMINISTRACION, Constantes.GruposSeguridad.DIRECCION, Constantes.GruposSeguridad.INFORMATICA })
            {
                Assert.IsTrue(ReglaAccesoPedido.PuedeModificar(Usuario("alguien", null, null, grupo), PedidoDeDavidCogidoPorMariaJose()).Puede, grupo);
            }
            UsuarioAccesoPedido compras = Usuario("compras", null, null, Constantes.GruposSeguridad.COMPRAS);
            Assert.IsFalse(ReglaAccesoPedido.PuedeModificar(compras, PedidoDeDavidCogidoPorMariaJose()).Puede);
            Assert.IsFalse(ReglaAccesoPedido.PuedeConCualquierPedido(compras));
        }

        [TestMethod]
        public void ClienteDeLaTienda_NoPuede_AunqueLleveUnGrupo()
        {
            UsuarioAccesoPedido cliente = Usuario("mjose", null, null, Constantes.GruposSeguridad.TIENDAS);
            cliente.EsClienteTienda = true;

            Assert.IsFalse(ReglaAccesoPedido.PuedeModificar(cliente, PedidoDeDavidCogidoPorMariaJose()).Puede);
        }

        [TestMethod]
        public void SinUsuario_ProcesoInterno_Puede()
        {
            Assert.IsTrue(ReglaAccesoPedido.PuedeModificar(new UsuarioAccesoPedido(), PedidoDeDavidCogidoPorMariaJose()).Puede);
        }

        [TestMethod]
        public void CreadorPorLaPrimeraLinea_ConDominio_TambienVale()
        {
            PedidoAcceso pedido = PedidoDeDavidCogidoPorMariaJose();
            pedido.Creador = ReglaCreadorPedido.Resolver(null, "NUEVAVISION\\MJose");

            Assert.IsTrue(ReglaAccesoPedido.PuedeModificar(MariaJose(), pedido).Puede);
        }

        [TestMethod]
        public void CreadorDesconocido_ElMotivoLoDice_YAlBorrarDiceBorrarlo()
        {
            PedidoAcceso pedido = PedidoDeDavidCogidoPorMariaJose();
            pedido.Creador = ReglaCreadorPedido.Resolver(null, null);

            DecisionAccesoPedido decision = ReglaAccesoPedido.PuedeModificar(Lidia(), pedido, AccionPedido.Borrar);

            Assert.AreEqual("El pedido 932100 es de DV: solo su vendedor, su jefe de equipo, quien lo creó, las tiendas, Almacén, Administración " +
                "o Dirección pueden borrarlo.", decision.Motivo);
        }

        [TestMethod]
        public void LineaDeSombra_LlevaUsuarioGruposVendedorCreadorYMotivo()
        {
            PedidoAcceso pedido = PedidoDeDavidCogidoPorMariaJose();
            DecisionAccesoPedido decision = ReglaAccesoPedido.PuedeModificar(Lidia(), pedido);

            string linea = ReglaAccesoPedido.LineaSombra(Lidia(), pedido, AccionPedido.Modificar, decision);

            StringAssert.StartsWith(linea, "[Permiso de pedido en sombra] lidia (Vendedores; vendedor LI) habría sido rechazado al MODIFICAR el pedido 932100 del vendedor DV, creado por mjose: El pedido 932100");
        }

        // ---------- El interruptor ----------

        [TestMethod]
        public void Interruptor_SinFilaOSombra_EsSombra_UnoBloquea_CeroApaga()
        {
            Assert.AreEqual(ModoPermisosPedido.Sombra, InterruptorPermisosPedido.Interpretar(null));
            Assert.AreEqual(ModoPermisosPedido.Sombra, InterruptorPermisosPedido.Interpretar(" sombra "));
            Assert.AreEqual(ModoPermisosPedido.Sombra, InterruptorPermisosPedido.Interpretar("lo que sea"));
            Assert.AreEqual(ModoPermisosPedido.Bloquea, InterruptorPermisosPedido.Interpretar("1"));
            Assert.AreEqual(ModoPermisosPedido.Apagado, InterruptorPermisosPedido.Interpretar("0"));
        }

        [TestMethod]
        public void Interruptor_LeeSoloLaFilaDeDefecto_SinCrearla()
        {
            var lector = new LectorFalso("1");
            try
            {
                InterruptorPermisosPedido.Olvidar();
                InterruptorPermisosPedido.Lector = lector;

                Assert.AreEqual(ModoPermisosPedido.Bloquea, InterruptorPermisosPedido.Modo());
                Assert.AreEqual("(defecto)|PedidoVenta.PermisosModificar", lector.Leido);
                Assert.IsFalse(lector.ConDefecto);
            }
            finally
            {
                InterruptorPermisosPedido.Olvidar();
            }
        }

        private class LectorFalso : ILectorParametrosUsuario
        {
            private readonly string valor;
            public LectorFalso(string valor) { this.valor = valor; }
            public string Leido { get; private set; }
            public bool ConDefecto { get; private set; }
            public string LeerParametro(string empresa, string usuario, string parametro) { ConDefecto = true; return valor; }
            public string LeerParametroSinDefecto(string empresa, string usuario, string parametro) { Leido = usuario + "|" + parametro; return valor; }
        }

        // ---------- El servicio: sombra, bloqueo y fallos ----------

        private static ServicioPermisosPedido Servicio(ModoPermisosPedido modo, UsuarioAccesoPedido usuario, List<string> sombras,
            Func<string, int, string, Task<PedidoAcceso>> leer = null)
            => new ServicioPermisosPedido(null, null)
            {
                Modo = () => modo,
                ResolverUsuario = p => Task.FromResult(usuario),
                LeerPedido = leer ?? ((e, n, v) => Task.FromResult(PedidoDeDavidCogidoPorMariaJose())),
                ApuntarSombra = sombras.Add,
                ApuntarFallo = (t, ex) => sombras.Add("FALLO " + t),
                Hoy = () => new DateTime(2026, 12, 2),
                Registro = new RegistroSombraPermisosPedido()
            };

        [TestMethod]
        public async Task Sombra_NoBloquea_YApuntaUnaVezPorUsuarioPedidoYDia()
        {
            var sombras = new List<string>();
            ServicioPermisosPedido servicio = Servicio(ModoPermisosPedido.Sombra, Lidia(), sombras);

            await servicio.Comprobar(null, "1", PEDIDO, AccionPedido.Modificar, "DV");
            await servicio.Comprobar(null, "1", PEDIDO, AccionPedido.Modificar, "DV");
            await servicio.Comprobar(null, "1", PEDIDO, AccionPedido.Borrar, "DV");

            Assert.AreEqual(2, sombras.Count, string.Join(" / ", sombras));
            StringAssert.StartsWith(sombras[0], ReglaAccesoPedido.PREFIJO_SOMBRA);
            StringAssert.Contains(sombras[1], "BORRAR");
        }

        [TestMethod]
        public async Task Sombra_QuienPuede_NoApuntaNada()
        {
            var sombras = new List<string>();

            await Servicio(ModoPermisosPedido.Sombra, MariaJose(), sombras).Comprobar(null, "1", PEDIDO, AccionPedido.Modificar, "DV");

            Assert.AreEqual(0, sombras.Count);
        }

        [TestMethod]
        public async Task ConUno_Bloquea_Con403PedidoAjeno()
        {
            var sombras = new List<string>();
            NestoBusinessException error = null;
            try
            {
                await Servicio(ModoPermisosPedido.Bloquea, Jesus(), sombras).Comprobar(null, "1", PEDIDO, AccionPedido.Modificar, "DV");
            }
            catch (NestoBusinessException ex)
            {
                error = ex;
            }

            Assert.IsNotNull(error);
            Assert.AreEqual(HttpStatusCode.Forbidden, error.StatusCode);
            Assert.AreEqual(ReglaAccesoPedido.CODIGO_PEDIDO_AJENO, error.Context.ErrorCode);
            Assert.AreEqual(PEDIDO, error.Context.Pedido);
            StringAssert.StartsWith(error.Message, "El pedido 932100 es de DV y lo creó mjose");
            Assert.AreEqual(0, sombras.Count);
        }

        [TestMethod]
        public async Task ConUno_QuienPuede_Pasa()
        {
            var sombras = new List<string>();

            await Servicio(ModoPermisosPedido.Bloquea, David(), sombras).Comprobar(null, "1", PEDIDO, AccionPedido.Borrar, "DV");

            Assert.AreEqual(0, sombras.Count);
        }

        [TestMethod]
        public async Task Apagado_NiCalculaNiApunta()
        {
            var sombras = new List<string>();
            bool leido = false;
            ServicioPermisosPedido servicio = Servicio(ModoPermisosPedido.Apagado, Jesus(), sombras, (e, n, v) => { leido = true; return Task.FromResult<PedidoAcceso>(null); });

            await servicio.Comprobar(null, "1", PEDIDO, AccionPedido.Modificar, "DV");

            Assert.IsFalse(leido);
            Assert.AreEqual(0, sombras.Count);
            Assert.IsNull(await servicio.Calcular(null, "1", PEDIDO, "DV"));
        }

        [TestMethod]
        public async Task ConUno_SiFallaLaLectura_DejaSeguirYLoApunta()
        {
            var sombras = new List<string>();
            ServicioPermisosPedido servicio = Servicio(ModoPermisosPedido.Bloquea, Jesus(), sombras,
                (e, n, v) => throw new InvalidOperationException("sin BD"));

            await servicio.Comprobar(null, "1", PEDIDO, AccionPedido.Modificar, "DV");

            Assert.AreEqual(1, sombras.Count);
            StringAssert.StartsWith(sombras[0], "FALLO [Permisos de pedidos]");
        }

        [TestMethod]
        public async Task ConUno_PedidoQueNoExiste_NoContesta403()
        {
            var sombras = new List<string>();

            await Servicio(ModoPermisosPedido.Bloquea, Jesus(), sombras, (e, n, v) => Task.FromResult<PedidoAcceso>(null))
                .Comprobar(null, "1", PEDIDO, AccionPedido.Modificar, null);

            Assert.AreEqual(0, sombras.Count);
        }

        [TestMethod]
        public async Task Calcular_EnSombraTambien_ParaElGet()
        {
            var sombras = new List<string>();

            DecisionAccesoPedido jesus = await Servicio(ModoPermisosPedido.Sombra, Jesus(), sombras).Calcular(null, "1", PEDIDO, "DV");
            DecisionAccesoPedido mariaJose = await Servicio(ModoPermisosPedido.Sombra, MariaJose(), sombras).Calcular(null, "1", PEDIDO, "DV");

            Assert.IsFalse(jesus.Puede);
            Assert.IsNotNull(jesus.Motivo);
            Assert.IsTrue(mariaJose.Puede);
            Assert.IsNull(mariaJose.Motivo);
            Assert.AreEqual(0, sombras.Count, "Calcular no apunta sombra");
        }

        [TestMethod]
        public void UsuarioDelToken_SinDominio_GruposSinDominio_YClienteDeLaTienda()
        {
            var identidad = new ClaimsIdentity(new[]
            {
                new Claim(ClaimTypes.Name, "NUEVAVISION\\mjose"),
                new Claim(ClaimTypes.Role, "NUEVAVISION\\Tiendas"),
                new Claim(ClaimTypes.Role, "Otro grupo")
            }, "Bearer");

            UsuarioAccesoPedido usuario = ServicioPermisosPedido.UsuarioDelToken(new ClaimsPrincipal(identidad));

            Assert.AreEqual("mjose", usuario.Usuario);
            CollectionAssert.AreEqual(new[] { Constantes.GruposSeguridad.TIENDAS }, usuario.Grupos);
            Assert.IsFalse(usuario.EsClienteTienda);

            var tnv = new ClaimsIdentity(new[] { new Claim(ClaimTypes.Name, "cliente@correo.es"), new Claim("cliente", "15191") }, "Bearer");
            Assert.IsTrue(ServicioPermisosPedido.UsuarioDelToken(new ClaimsPrincipal(tnv)).EsClienteTienda);
            Assert.IsTrue(ServicioPermisosPedido.UsuarioDelToken(new GenericPrincipal(new GenericIdentity(""), null)).SinUsuario);
        }
    }
}
