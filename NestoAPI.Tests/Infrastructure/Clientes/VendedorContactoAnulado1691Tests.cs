using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Controllers;
using NestoAPI.Infraestructure;
using NestoAPI.Infraestructure.Clientes;
using NestoAPI.Infraestructure.Vendedores;
using NestoAPI.Models;
using NestoAPI.Models.Clientes;
using NestoAPI.Tests.Helpers;
using System;
using System.Collections.Generic;
using System.Data.Entity;
using System.Data.Entity.Infrastructure;
using System.Linq;
using System.Net;
using System.Security.Claims;
using System.Threading.Tasks;
using System.Web.Http.Results;

namespace NestoAPI.Tests.Infrastructure.Clientes
{
    /// <summary>
    /// Sugerencia 1691 de Manuel (15/12/26): el contacto 17377/1 se anuló y se quedó a nombre de su vendedor, y en el buscador de la
    /// ficha no salía, así que no había forma de recuperarlo. (1) Al anular, el vendedor genérico NV por la API, venga lo que venga en el
    /// DTO y en todos los caminos que anulan; (2) GET api/Clientes?empresa=&amp;vendedor=&amp;filtro=&amp;incluirNulos=true devuelve también
    /// los anulados, al final; sin el parámetro, lo de siempre.
    /// </summary>
    [TestClass]
    public class VendedorContactoAnulado1691Tests
    {
        private const string EMPRESA = "1";

        [TestCleanup]
        public void Limpiar()
        {
            NombresEstadoCliente.Reiniciar();
        }

        // ---------- la regla ----------

        [TestMethod]
        public void Regla_SeAnula_SoloAlPasarANulo()
        {
            Assert.IsTrue(ReglaVendedorContactoAnulado.SeAnula(0, -1));
            Assert.IsTrue(ReglaVendedorContactoAnulado.SeAnula(9, -1));
            Assert.IsTrue(ReglaVendedorContactoAnulado.SeAnula(null, -1), "una ficha sin estado que se anula también");
            Assert.IsFalse(ReglaVendedorContactoAnulado.SeAnula(-1, -1), "ya era nulo y se guarda sin cambiar de estado");
            Assert.IsFalse(ReglaVendedorContactoAnulado.SeAnula(-1, 0), "recuperarlo no es anularlo");
            Assert.IsFalse(ReglaVendedorContactoAnulado.SeAnula(0, null), "sin estado en el DTO no se toca");
            Assert.IsFalse(ReglaVendedorContactoAnulado.SeAnula(0, 2));
            Assert.IsFalse(ReglaVendedorContactoAnulado.SeAnula(0, 9));
        }

        [TestMethod]
        public void Regla_VendedorQueQueda_ElGenericoAlAnularYSiNoElPedido()
        {
            Assert.AreEqual("NV", ReglaVendedorContactoAnulado.VendedorQueQueda(0, -1, "JE"));
            Assert.AreEqual("NV", ReglaVendedorContactoAnulado.VendedorQueQueda(0, -1, null), "también si el DTO no trae vendedor");
            Assert.AreEqual("JE", ReglaVendedorContactoAnulado.VendedorQueQueda(-1, -1, "JE"));
            Assert.AreEqual("JE", ReglaVendedorContactoAnulado.VendedorQueQueda(-1, 0, "JE"));
            Assert.IsNull(ReglaVendedorContactoAnulado.VendedorQueQueda(0, 9, null));
        }

        // ---------- AplicarCambiosClienteComercial (el PUT de ClienteComercial) ----------

        [TestMethod]
        public void Aplicar_AnularConSuVendedor_SeQuedaEnNV()
        {
            var clienteDB = new Cliente { Estado = 0, Vendedor = "JE ", Usuario = "viejo" };
            var dto = new ClienteDTO { estado = -1, vendedor = "JE", usuario = "manuel" };

            ClientesController.AplicarCambiosClienteComercial(clienteDB, dto);

            Assert.AreEqual((short)-1, clienteDB.Estado);
            Assert.AreEqual("NV", clienteDB.Vendedor);
            Assert.AreEqual("manuel", clienteDB.Usuario);
        }

        [TestMethod]
        public void Aplicar_AnularPidiendoOtroVendedor_MandaLaRegla()
        {
            var clienteDB = new Cliente { Estado = 0, Vendedor = "JE ", Usuario = "viejo" };
            var dto = new ClienteDTO { estado = -1, vendedor = "OT", usuario = "manuel" };

            ClientesController.AplicarCambiosClienteComercial(clienteDB, dto);

            Assert.AreEqual("NV", clienteDB.Vendedor);
        }

        [TestMethod]
        public void Aplicar_AnularUnaFichaSinVendedor_TambienNV()
        {
            var clienteDB = new Cliente { Estado = 0, Vendedor = null, Usuario = "viejo" };
            var dto = new ClienteDTO { estado = -1, usuario = "manuel" };

            ClientesController.AplicarCambiosClienteComercial(clienteDB, dto);

            Assert.AreEqual("NV", clienteDB.Vendedor);
        }

        [TestMethod]
        public void Aplicar_YaEraNulo_NoSeLeTocaElVendedor()
        {
            var clienteDB = new Cliente { Estado = -1, Vendedor = "JE ", Usuario = "viejo" };
            var dto = new ClienteDTO { estado = -1, vendedor = "JE", usuario = "manuel" };

            ClientesController.AplicarCambiosClienteComercial(clienteDB, dto);

            Assert.AreEqual("JE ", clienteDB.Vendedor);
            Assert.AreEqual("viejo", clienteDB.Usuario, "sin cambios no se toca la auditoría");
        }

        [TestMethod]
        public void Aplicar_Recuperarlo_MandaElVendedorQueEligeElUsuario()
        {
            var clienteDB = new Cliente { Estado = -1, Vendedor = "NV ", Usuario = "viejo" };
            var dto = new ClienteDTO { estado = 0, vendedor = "JE", usuario = "manuel" };

            ClientesController.AplicarCambiosClienteComercial(clienteDB, dto);

            Assert.AreEqual((short)0, clienteDB.Estado);
            Assert.AreEqual("JE", clienteDB.Vendedor);
        }

        // ---------- el PUT entero ----------

        /// <summary>Regresión del caso de Manuel: 17377/1 anulado desde la ficha comercial se quedaba con su vendedor.</summary>
        [TestMethod]
        public async Task Put_Caso17377Contacto1_AlAnularQuedaEnNV()
        {
            var clienteDB = Ficha("17377", "1", 0, "JE");
            NVEntities db = Db(new List<Cliente> { clienteDB });
            ClientesController controller = Controlador(db, Equipo("MR"));
            controller.User = Usuario("Manuel", "MR", "Dirección");

            var resultado = await controller.PutCliente(new ClienteDTO { empresa = EMPRESA, cliente = "17377", contacto = "1", estado = -1, vendedor = "JE" });

            Assert.IsInstanceOfType(resultado, typeof(StatusCodeResult));
            Assert.AreEqual((short)-1, clienteDB.Estado);
            Assert.AreEqual("NV", clienteDB.Vendedor);
            A.CallTo(() => db.SaveChangesAsync()).MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public async Task Put_VendedorRasoAnulaSuContacto_SinFallarPorElNV()
        {
            // El raso no tiene el NV en su conjunto: si el NV que pone la regla se validase como un cambio suyo, recibiría un 403.
            var clienteDB = Ficha("30000", "0", 0, "JE");
            NVEntities db = Db(new List<Cliente> { clienteDB });
            ClientesController controller = Controlador(db, Equipo("JE"));
            controller.User = Usuario("Pepe", "JE");

            var conSuVendedor = await controller.PutCliente(new ClienteDTO { empresa = EMPRESA, cliente = "30000", contacto = "0", estado = -1, vendedor = "JE" });

            Assert.IsInstanceOfType(conSuVendedor, typeof(StatusCodeResult));
            Assert.AreEqual("NV", clienteDB.Vendedor);
        }

        [TestMethod]
        public async Task Put_VendedorRasoAnulaMandandoNV_TampocoEs403()
        {
            var clienteDB = Ficha("30000", "0", 0, "JE");
            NVEntities db = Db(new List<Cliente> { clienteDB });
            ClientesController controller = Controlador(db, Equipo("JE"));
            controller.User = Usuario("Pepe", "JE");

            var resultado = await controller.PutCliente(new ClienteDTO { empresa = EMPRESA, cliente = "30000", contacto = "0", estado = -1, vendedor = "NV" });

            Assert.IsInstanceOfType(resultado, typeof(StatusCodeResult));
            Assert.AreEqual("NV", clienteDB.Vendedor);
        }

        [TestMethod]
        public async Task Put_VendedorRasoNoAnulaElContactoDeOtro()
        {
            var clienteDB = Ficha("30000", "0", 0, "OT");
            NVEntities db = Db(new List<Cliente> { clienteDB });
            ClientesController controller = Controlador(db, Equipo("JE"));
            controller.User = Usuario("Pepe", "JE");

            var resultado = await controller.PutCliente(new ClienteDTO { empresa = EMPRESA, cliente = "30000", contacto = "0", estado = -1, vendedor = "OT" });

            Assert.AreEqual(HttpStatusCode.Forbidden, ((NegotiatedContentResult<string>)resultado).StatusCode);
            Assert.AreEqual("OT", clienteDB.Vendedor);
            Assert.AreEqual((short)0, clienteDB.Estado);
        }

        [TestMethod]
        public async Task Put_JefeDeVentasRecuperaUnNuloEnNV_ConElVendedorQueElige()
        {
            var clienteDB = Ficha("17377", "1", -1, "NV");
            NVEntities db = Db(new List<Cliente> { clienteDB });
            ClientesController controller = Controlador(db, Equipo("JF", "JE"));
            controller.User = Usuario("Jefa", "JF");

            var resultado = await controller.PutCliente(new ClienteDTO { empresa = EMPRESA, cliente = "17377", contacto = "1", estado = 0, vendedor = "JE" });

            Assert.IsInstanceOfType(resultado, typeof(StatusCodeResult));
            Assert.AreEqual((short)0, clienteDB.Estado);
            Assert.AreEqual("JE", clienteDB.Vendedor);
        }

        [TestMethod]
        public async Task Put_AdministracionRecuperaUnNulo()
        {
            var clienteDB = Ficha("17377", "1", -1, "NV");
            NVEntities db = Db(new List<Cliente> { clienteDB });
            ClientesController controller = Controlador(db, Equipo("AD"));
            controller.User = Usuario("Aida", "AD", "Administración");

            var resultado = await controller.PutCliente(new ClienteDTO { empresa = EMPRESA, cliente = "17377", contacto = "1", estado = 9, vendedor = "TE" });

            Assert.IsInstanceOfType(resultado, typeof(StatusCodeResult));
            Assert.AreEqual((short)9, clienteDB.Estado);
            Assert.AreEqual("TE", clienteDB.Vendedor);
        }

        // ---------- las filas de peluquería (VendedoresClienteGrupoProducto), decidido el 15/12/26 ----------

        private static VendedorClienteGrupoProducto Grupo(string cliente, string contacto, string vendedor, short estado = 0)
            => new VendedorClienteGrupoProducto
            {
                Empresa = EMPRESA, Cliente = cliente, Contacto = contacto, GrupoProducto = "PEL", Vendedor = vendedor, Estado = estado, Usuario = "viejo"
            };

        [TestMethod]
        public void Regla_AplicarAGrupos_SoloAlAnularYSoloElVendedor()
        {
            var filas = new List<VendedorClienteGrupoProducto> { Grupo("1", "0", "JE", 9), Grupo("1", "0", "NV "), null };

            Assert.AreEqual(0, ReglaVendedorContactoAnulado.AplicarAGrupos(-1, -1, filas, "manuel"), "ya era nulo");
            Assert.AreEqual(0, ReglaVendedorContactoAnulado.AplicarAGrupos(0, 9, filas, "manuel"));
            Assert.AreEqual("JE", filas[0].Vendedor);
            Assert.AreEqual(1, ReglaVendedorContactoAnulado.AplicarAGrupos(0, -1, filas, "manuel"), "la que ya está en NV no cuenta");
            Assert.AreEqual("NV", filas[0].Vendedor);
            Assert.AreEqual((short)9, filas[0].Estado, "el estado de la fila no se toca");
            Assert.AreEqual("manuel", filas[0].Usuario);
            Assert.AreEqual("viejo", filas[1].Usuario);
            Assert.AreEqual(0, ReglaVendedorContactoAnulado.AplicarAGrupos(0, -1, null, "manuel"));
        }

        [TestMethod]
        public async Task Put_Anular_LaFilaDePeluqueriaTambienANV()
        {
            var clienteDB = Ficha("17377", "1", 0, "JE");
            VendedorClienteGrupoProducto fila = Grupo("17377", "1", "JE", 0);
            NVEntities db = Db(new List<Cliente> { clienteDB }, new List<VendedorClienteGrupoProducto> { fila });
            ClientesController controller = Controlador(db, Equipo("JE"));
            controller.User = Usuario("Pepe", "JE");

            var resultado = await controller.PutCliente(new ClienteDTO
            {
                empresa = EMPRESA, cliente = "17377", contacto = "1", estado = -1, vendedor = "JE",
                VendedoresGrupoProducto = new List<VendedorGrupoProductoDTO> { new VendedorGrupoProductoDTO { vendedor = "JE", estado = 0, grupoProducto = "PEL" } }
            });

            Assert.IsInstanceOfType(resultado, typeof(StatusCodeResult), "un raso que anula su contacto no recibe 403 por el NV de peluquería");
            Assert.AreEqual("NV", clienteDB.Vendedor);
            Assert.AreEqual("NV", fila.Vendedor);
            Assert.AreEqual((short)0, fila.Estado);
        }

        [TestMethod]
        public async Task Put_Anular_LaFilaDePeluqueriaLaLlevaUnoDeFuera_403ComoHoy()
        {
            var clienteDB = Ficha("17377", "1", 0, "JE");
            VendedorClienteGrupoProducto fila = Grupo("17377", "1", "OT", 0);
            NVEntities db = Db(new List<Cliente> { clienteDB }, new List<VendedorClienteGrupoProducto> { fila });
            ClientesController controller = Controlador(db, Equipo("JE"));
            controller.User = Usuario("Pepe", "JE");

            var resultado = await controller.PutCliente(new ClienteDTO { empresa = EMPRESA, cliente = "17377", contacto = "1", estado = -1, vendedor = "JE" });

            Assert.AreEqual(HttpStatusCode.Forbidden, ((NegotiatedContentResult<string>)resultado).StatusCode);
            Assert.AreEqual("OT", fila.Vendedor);
            Assert.AreEqual("JE", clienteDB.Vendedor);
        }

        [TestMethod]
        public async Task Put_Anular_SinFilaDePeluqueria_NoSeCreaNinguna()
        {
            var clienteDB = Ficha("17377", "1", 0, "JE");
            NVEntities db = Db(new List<Cliente> { clienteDB });
            ClientesController controller = Controlador(db, Equipo("JE"));
            controller.User = Usuario("Pepe", "JE");

            var resultado = await controller.PutCliente(new ClienteDTO
            {
                empresa = EMPRESA, cliente = "17377", contacto = "1", estado = -1, vendedor = "JE",
                VendedoresGrupoProducto = new List<VendedorGrupoProductoDTO> { new VendedorGrupoProductoDTO { vendedor = "JE", estado = 0, grupoProducto = "PEL" } }
            });

            Assert.IsInstanceOfType(resultado, typeof(StatusCodeResult));
            A.CallTo(() => grupos.Add(A<VendedorClienteGrupoProducto>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task Put_SinAnular_LaFilaDePeluqueriaComoSiempre()
        {
            var clienteDB = Ficha("17377", "1", 0, "JE");
            VendedorClienteGrupoProducto fila = Grupo("17377", "1", "JE", 0);
            NVEntities db = Db(new List<Cliente> { clienteDB }, new List<VendedorClienteGrupoProducto> { fila });
            ClientesController controller = Controlador(db, Equipo("AD"));
            controller.User = Usuario("Aida", "AD", "Administración");

            var resultado = await controller.PutCliente(new ClienteDTO
            {
                empresa = EMPRESA, cliente = "17377", contacto = "1", estado = 9, vendedor = "JE",
                VendedoresGrupoProducto = new List<VendedorGrupoProductoDTO> { new VendedorGrupoProductoDTO { vendedor = "OT", estado = 9, grupoProducto = "PEL" } }
            });

            Assert.IsInstanceOfType(resultado, typeof(StatusCodeResult));
            Assert.AreEqual("OT", fila.Vendedor);
            Assert.AreEqual((short)9, fila.Estado);
        }

        [TestMethod]
        public async Task DejarDeVisitar_PasarANulo_LaFilaDePeluqueriaTambienANV()
        {
            var servicio = A.Fake<IServicioGestorClientes>();
            VendedorClienteGrupoProducto fila = Grupo("30000", "0", "OT", 0);
            var clienteDB = new Cliente
            {
                Empresa = EMPRESA, Nº_Cliente = "30000", Contacto = "0", Estado = Constantes.Clientes.Estados.VISITA_TELEFONICA, Vendedor = "TE",
                VendedoresClienteGrupoProductoes = new List<VendedorClienteGrupoProducto> { fila }
            };
            A.CallTo(() => servicio.BuscarCliente(A<NVEntities>._, A<string>._, A<string>._, A<string>._)).Returns(clienteDB);
            A.CallTo(() => servicio.BuscarContactos(A<NVEntities>._, A<string>._, A<string>._, A<string>._)).Returns(new List<Cliente>());
            A.CallTo(() => servicio.VendedoresPresenciales()).Returns(new List<string> { "PR" });
            A.CallTo(() => servicio.BuscarSeguimiento(A<string>._, A<string>._, A<string>._))
                .Returns(new SeguimientoCliente { Comentarios = "Cerrado. Pasar a nulo" });
            var gestor = new GestorClientes(servicio, A.Fake<IServicioAgencias>(), null);

            List<Cliente> modificados = await gestor.DejarDeVisitar(Db(new List<Cliente> { clienteDB }), new ClienteCrear
            {
                Empresa = EMPRESA, Cliente = "30000", Contacto = "0", VendedorEstetica = Constantes.Vendedores.VENDEDOR_GENERAL, Usuario = "te"
            });

            Assert.AreEqual("NV", modificados[0].Vendedor);
            Assert.AreEqual("NV", fila.Vendedor, "antes se quedaba con OT (la rama solo la tocaba si era la del vendedor de estética)");
            Assert.AreEqual((short)0, fila.Estado);
        }

        // ---------- «Dejar de visitar» con «pasar a nulo» ----------

        [TestMethod]
        public async Task DejarDeVisitar_PasarANulo_QuedaEnNV()
        {
            var servicio = A.Fake<IServicioGestorClientes>();
            var clienteDB = new Cliente
            {
                Empresa = EMPRESA, Nº_Cliente = "30000", Contacto = "0", Estado = Constantes.Clientes.Estados.VISITA_TELEFONICA, Vendedor = "TE",
                VendedoresClienteGrupoProductoes = new List<VendedorClienteGrupoProducto>()
            };
            A.CallTo(() => servicio.BuscarCliente(A<NVEntities>._, A<string>._, A<string>._, A<string>._)).Returns(clienteDB);
            A.CallTo(() => servicio.BuscarContactos(A<NVEntities>._, A<string>._, A<string>._, A<string>._)).Returns(new List<Cliente>());
            A.CallTo(() => servicio.VendedoresPresenciales()).Returns(new List<string> { "PR" });
            A.CallTo(() => servicio.BuscarSeguimiento(A<string>._, A<string>._, A<string>._))
                .Returns(new SeguimientoCliente { Comentarios = "Cerrado. Pasar a nulo" });
            NVEntities db = Db(new List<Cliente> { clienteDB });
            var gestor = new GestorClientes(servicio, A.Fake<IServicioAgencias>(), null);

            List<Cliente> modificados = await gestor.DejarDeVisitar(db, new ClienteCrear
            {
                Empresa = EMPRESA, Cliente = "30000", Contacto = "0", VendedorEstetica = Constantes.Vendedores.VENDEDOR_GENERAL, Usuario = "te"
            });

            Assert.AreEqual(Constantes.Clientes.Estados.NULO, modificados[0].Estado);
            Assert.AreEqual("NV", modificados[0].Vendedor);
        }

        // ---------- la búsqueda con los nulos ----------

        [TestMethod]
        public async Task Buscar_SinIncluirNulos_LoDeSiempre()
        {
            ClientesController controller = ControladorBusqueda();

            List<ClienteDTO> resultado = (await controller.GetClientes(EMPRESA, null, "PELUQUERÍA ANA")).ToList();

            CollectionAssert.AreEquivalent(new[] { "1|0", "2|0" }, resultado.Select(Clave).ToList(), "los nulos no salen");
            List<ClienteDTO> conFalse = (await controller.GetClientes(EMPRESA, null, "PELUQUERÍA ANA", incluirNulos: false)).ToList();
            CollectionAssert.AreEqual(resultado.Select(Clave).ToList(), conFalse.Select(Clave).ToList());
        }

        [TestMethod]
        public async Task Buscar_ConIncluirNulos_LosNulosAlFinalConSuEstadoYNombre()
        {
            NombresEstadoCliente.Configurar(e => new List<NombresEstadoCliente.FilaEstadoCliente>
            {
                new NombresEstadoCliente.FilaEstadoCliente { Numero = -1, Descripcion = "Nulo" },
                new NombresEstadoCliente.FilaEstadoCliente { Numero = 0, Descripcion = "Visita de comercial" }
            });
            ClientesController controller = ControladorBusqueda();

            List<ClienteDTO> resultado = (await controller.GetClientes(EMPRESA, null, "PELUQUERÍA ANA", incluirNulos: true)).ToList();

            Assert.AreEqual(4, resultado.Count);
            Assert.IsTrue(resultado.Take(2).All(c => c.estado == 0), "los activos primero");
            Assert.IsTrue(resultado.Skip(2).All(c => c.estado == -1 && c.nombreEstado == "Nulo"), "los nulos al final, con estado y nombre");
            CollectionAssert.AreEquivalent(new[] { "3|0", "17377|1" }, resultado.Skip(2).Select(Clave).ToList());
        }

        [TestMethod]
        public async Task Buscar_ConIncluirNulos_ElNuloSeEncuentraPorSuNumero()
        {
            ClientesController controller = ControladorBusqueda();

            List<ClienteDTO> resultado = (await controller.GetClientes(EMPRESA, null, "17377", incluirNulos: true)).ToList();

            Assert.AreEqual("17377|1", Clave(resultado.Single()), "sin activos que coincidan, el anulado de Manuel se encuentra por su número");
        }

        [TestMethod]
        public async Task Buscar_ConIncluirNulosYVendedor_SoloLosNulosDeEseVendedor()
        {
            ClientesController controller = ControladorBusqueda();

            List<ClienteDTO> resultado = (await controller.GetClientes(EMPRESA, "NV", "PELUQUERÍA ANA", incluirNulos: true)).ToList();

            CollectionAssert.AreEqual(new[] { "1|0", "17377|1" }, resultado.Select(Clave).ToList(),
                "el nulo 3/0 sigue con su antiguo vendedor JE: con el filtro de NV no sale (es lo correcto)");
        }

        [TestMethod]
        public async Task Buscar_ClienteDeLaTienda_NoPuedeVerLosNulos()
        {
            ClientesController controller = ControladorBusqueda();
            controller.User = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim("cliente", "1") }, "Bearer"));

            List<ClienteDTO> resultado = (await controller.GetClientes(EMPRESA, null, "PELUQUERÍA ANA", incluirNulos: true)).ToList();

            Assert.IsTrue(resultado.All(c => c.estado >= 0), "con su token, incluirNulos se ignora");
            Assert.AreEqual(2, resultado.Count);
        }

        [TestMethod]
        public async Task Buscar_ConIncluirNulos_ComoMuchoElTope()
        {
            var clientes = new List<Cliente>();
            for (int i = 0; i < ClientesController.MAXIMO_NULOS_BUSQUEDA + 10; i++)
            {
                clientes.Add(Ficha((50000 + i).ToString(), "0", -1, "NV", "SALÓN REPETIDO"));
            }
            ClientesController controller = Controlador(Db(clientes), Equipo("NV"));

            List<ClienteDTO> resultado = (await controller.GetClientes(EMPRESA, null, "SALÓN REPETIDO", incluirNulos: true)).ToList();

            Assert.AreEqual(ClientesController.MAXIMO_NULOS_BUSQUEDA, resultado.Count);
        }

        [TestMethod]
        public void BuscaNulos_SoloSiSePidenYNoEsClienteDeLaTienda()
        {
            var empleado = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim(ClaimTypes.Name, "Carlos") }, "Bearer"));
            var tienda = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim("cliente", "15191") }, "Bearer"));

            Assert.IsTrue(ClientesController.BuscaNulos(true, empleado));
            Assert.IsTrue(ClientesController.BuscaNulos(true, null), "sin token, como el resto de la búsqueda (que no lleva [Authorize])");
            Assert.IsFalse(ClientesController.BuscaNulos(false, empleado));
            Assert.IsFalse(ClientesController.BuscaNulos(true, tienda));
        }

        [TestMethod]
        public void AnadirNulosAlFinal_SinRepetirLosQueYaEstan()
        {
            var activos = new List<ClienteDTO> { new ClienteDTO { empresa = "1", cliente = "40000", contacto = "0", estado = -1 } };
            var nulos = new List<ClienteDTO>
            {
                new ClienteDTO { empresa = "1", cliente = "40000", contacto = "0", estado = -1 },
                new ClienteDTO { empresa = "1", cliente = "40001", contacto = "0", estado = -1 }
            };

            List<ClienteDTO> resultado = ClientesController.AnadirNulosAlFinal(activos, nulos);

            CollectionAssert.AreEqual(new[] { "40000|0", "40001|0" }, resultado.Select(Clave).ToList());
        }

        [TestMethod]
        public async Task GetCliente_ConContacto_DevuelveElNulo()
        {
            ClientesController controller = ControladorBusqueda();
            controller.ClienteExigeSuPedido = (e, c) => false;

            var resultado = await controller.GetCliente(EMPRESA, "17377", "1") as OkNegotiatedContentResult<ClienteDTO>;

            Assert.IsNotNull(resultado, "la ficha de un contacto anulado se abre (no filtra por estado)");
            Assert.AreEqual((short)-1, resultado.Content.estado);
            Assert.AreEqual("NV", resultado.Content.vendedor.Trim());
        }

        // ---------- ayudas ----------

        private static string Clave(ClienteDTO c) => $"{c.cliente?.Trim()}|{c.contacto?.Trim()}";

        private ClientesController ControladorBusqueda()
        {
            return Controlador(Db(new List<Cliente>
            {
                Ficha("1", "0", 0, "NV", "PELUQUERÍA ANA"),
                Ficha("2", "0", 0, "JE", "PELUQUERÍA ANA BIS"),
                Ficha("3", "0", -1, "JE", "PELUQUERÍA ANA (ANTIGUA)"),
                Ficha("17377", "1", -1, "NV", "PELUQUERÍA ANA 17377"),
                Ficha("4", "0", -1, "NV", "OTRA COSA")
            }), Equipo("NV"));
        }

        private static IServicioVendedores Equipo(params string[] equipo)
        {
            var servicio = A.Fake<IServicioVendedores>();
            A.CallTo(() => servicio.VendedoresEquipoString(A<string>._, A<string>._)).Returns(Task.FromResult(equipo.ToList()));
            A.CallTo(() => servicio.VendedoresEquipo(A<string>._, A<string>._))
                .Returns(Task.FromResult(equipo.Select(v => new VendedorDTO { vendedor = v }).ToList()));
            return servicio;
        }

        private static ClaimsPrincipal Usuario(string nombre, string vendedor, string grupo = null)
        {
            var claims = new List<Claim> { new Claim(ClaimTypes.Name, @"NUEVAVISION\" + nombre), new Claim("Vendedor", vendedor) };
            if (grupo != null)
            {
                claims.Add(new Claim(ClaimTypes.Role, @"NUEVAVISION\" + grupo));
            }
            return new ClaimsPrincipal(new ClaimsIdentity(claims, "Bearer"));
        }

        private static ClientesController Controlador(NVEntities db, IServicioVendedores servicioVendedores)
        {
            return new ClientesController(A.Fake<IGestorClientes>(), servicioVendedores, A.Fake<IGestorSincronizacion>(), dbInyectada: db);
        }

        // La proyección a ClienteDTO hace Trim() de todo: en memoria, los strings no pueden ser null
        private static Cliente Ficha(string numero, string contacto, short estado, string vendedor, string nombre = "FICHA")
            => new Cliente
            {
                Empresa = EMPRESA, Nº_Cliente = numero, Contacto = contacto, Estado = estado, Vendedor = vendedor, Nombre = nombre,
                Usuario = "viejo", Cadena = "", CCC = "", CIF_NIF = "", CodPostal = "", ComentarioPicking = "", ComentarioRuta = "",
                Comentarios = "", Dirección = "", Grupo = "", IVA = "", PeriodoFacturación = "", Población = "", Provincia = "", Ruta = "",
                Teléfono = "", Web = "", Pais = "ES"
            };

        private DbSet<VendedorClienteGrupoProducto> grupos;

        private NVEntities Db(List<Cliente> clientes, List<VendedorClienteGrupoProducto> filasGrupo = null)
        {
            NVEntities db = A.Fake<NVEntities>();
            A.CallTo(() => db.Clientes).Returns(Set(clientes));
            grupos = Set(filasGrupo ?? new List<VendedorClienteGrupoProducto>());
            A.CallTo(() => db.VendedoresClientesGruposProductos).Returns(grupos);
            A.CallTo(() => db.LinPedidoVtas).Returns(Set(new List<LinPedidoVta>()));
            A.CallTo(() => db.ExtractosCliente).Returns(Set(new List<ExtractoCliente>()));
            A.CallTo(() => db.CabsFacturasVtas).Returns(Set(new List<CabFacturaVta>()));
            A.CallTo(() => db.SaveChangesAsync()).Returns(Task.FromResult(1));
            return db;
        }

        private static DbSet<T> Set<T>(List<T> lista) where T : class
        {
            DbSet<T> set = A.Fake<DbSet<T>>(o => o.Implements<IQueryable<T>>().Implements<IDbAsyncEnumerable<T>>());
            IQueryable<T> data = lista.AsQueryable();
            A.CallTo(() => ((IDbAsyncEnumerable<T>)set).GetAsyncEnumerator()).ReturnsLazily(() => new TestDbAsyncEnumerator<T>(data.GetEnumerator()));
            A.CallTo(() => ((IQueryable<T>)set).Provider).Returns(new TestDbAsyncQueryProvider<T>(data.Provider));
            A.CallTo(() => ((IQueryable<T>)set).Expression).Returns(data.Expression);
            A.CallTo(() => ((IQueryable<T>)set).ElementType).Returns(data.ElementType);
            A.CallTo(() => ((IQueryable<T>)set).GetEnumerator()).ReturnsLazily(() => data.GetEnumerator());
            return set;
        }
    }
}
