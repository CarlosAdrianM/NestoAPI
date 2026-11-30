using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Controllers;
using NestoAPI.Infraestructure;
using NestoAPI.Infraestructure.Clientes;
using NestoAPI.Infraestructure.Vendedores;
using NestoAPI.Models;
using NestoAPI.Tests.Helpers;
using System;
using System.Collections.Generic;
using System.Data.Entity;
using System.Data.Entity.Infrastructure;
using System.Linq;
using System.Threading.Tasks;

namespace NestoAPI.Tests.Controllers
{
    /// <summary>
    /// Nesto#656 / NestoApp#303 (sugerencia 1516 de Paloma, Carlos 30/11/26): la búsqueda de clientes devuelve, además del número
    /// del estado, su nombre (<c>nombreEstado</c>) en todos sus caminos. Sin nombre o si la tabla falla, null y la búsqueda sale igual.
    /// </summary>
    [TestClass]
    public class ClientesControllerNombreEstadoTests
    {
        private const string FILTRO = "PELUQUERÍA";
        private NVEntities db;
        private ClientesController controller;
        private List<Exception> errores;

        private static readonly List<NombresEstadoCliente.FilaEstadoCliente> FILAS = new List<NombresEstadoCliente.FilaEstadoCliente>
        {
            new NombresEstadoCliente.FilaEstadoCliente { Numero = 0, Descripcion = "Visita de comercial                               " },
            new NombresEstadoCliente.FilaEstadoCliente { Numero = 4, Descripcion = "Escuela                                           " }
        };

        [TestInitialize]
        public void Setup()
        {
            db = A.Fake<NVEntities>();
            DbSet<Cliente> clientes = Crear<Cliente>();
            DbSet<CabFacturaVta> facturas = Crear<CabFacturaVta>();
            DbSet<VendedorClienteGrupoProducto> vendedoresGrupos = Crear<VendedorClienteGrupoProducto>();
            DbSet<Vendedor> vendedores = Crear<Vendedor>();
            A.CallTo(() => db.Clientes).Returns(clientes);
            A.CallTo(() => db.CabsFacturasVtas).Returns(facturas);
            A.CallTo(() => db.VendedoresClientesGruposProductos).Returns(vendedoresGrupos);
            A.CallTo(() => db.Vendedores).Returns(vendedores);
            ConfigurarFakeDbSet(clientes, new List<Cliente>
            {
                Cliente("27120", "0", "PELUQUERÍA ANA", estado: 0),
                Cliente("27120", "1", "PELUQUERÍA ANA (ESCUELA)", estado: 4),
                // Estado 9 sin fila en la tabla de nombres
                Cliente("30676", "0", "PELUQUERÍA LUZ", estado: 9)
            });
            ConfigurarFakeDbSet(facturas, new List<CabFacturaVta>());
            ConfigurarFakeDbSet(vendedoresGrupos, new List<VendedorClienteGrupoProducto>());
            ConfigurarFakeDbSet(vendedores, new List<Vendedor> { new Vendedor { Empresa = "1", Número = "PA", Estado = 0 } });
            IServicioVendedores servicioVendedores = A.Fake<IServicioVendedores>();
            A.CallTo(() => servicioVendedores.VendedoresEquipo("1", "PA"))
                .Returns(Task.FromResult(new List<VendedorDTO> { new VendedorDTO { vendedor = "PA" } }));
            controller = new ClientesController(A.Fake<IGestorClientes>(), servicioVendedores, A.Fake<IGestorSincronizacion>(), dbInyectada: db);

            errores = new List<Exception>();
            NombresEstadoCliente.Configurar(_ => FILAS, errores.Add);
        }

        [TestCleanup]
        public void Limpiar() => NombresEstadoCliente.Reiniciar();

        private static DbSet<T> Crear<T>() where T : class
            => A.Fake<DbSet<T>>(o => o.Implements<IQueryable<T>>().Implements<IDbAsyncEnumerable<T>>());

        private static void ConfigurarFakeDbSet<T>(DbSet<T> fakeDbSet, List<T> lista) where T : class
        {
            IQueryable<T> data = lista.AsQueryable();
            A.CallTo(() => ((IDbAsyncEnumerable<T>)fakeDbSet).GetAsyncEnumerator())
                .ReturnsLazily(() => new TestDbAsyncEnumerator<T>(data.GetEnumerator()));
            A.CallTo(() => ((IQueryable<T>)fakeDbSet).Provider)
                .Returns(new TestDbAsyncQueryProvider<T>(data.Provider));
            A.CallTo(() => ((IQueryable<T>)fakeDbSet).Expression).Returns(data.Expression);
            A.CallTo(() => ((IQueryable<T>)fakeDbSet).ElementType).Returns(data.ElementType);
            A.CallTo(() => ((IQueryable<T>)fakeDbSet).GetEnumerator()).ReturnsLazily(() => data.GetEnumerator());
        }

        private static Cliente Cliente(string numero, string contacto, string nombre, short estado)
            => new Cliente
            {
                Empresa = "1",
                Nº_Cliente = numero,
                Contacto = contacto,
                Nombre = nombre,
                Vendedor = "PA",
                Estado = estado,
                Cadena = "",
                CCC = "",
                CIF_NIF = "",
                CodPostal = "",
                ComentarioPicking = "",
                ComentarioRuta = "",
                Comentarios = "",
                Dirección = "",
                Grupo = "",
                IVA = "",
                PeriodoFacturación = "",
                Población = "",
                Provincia = "",
                Ruta = "",
                Teléfono = "",
                Web = ""
            };

        private static List<string> Nombres(IEnumerable<ClienteDTO> lista)
            => lista.Select(c => $"{c.cliente}/{c.contacto}={c.nombreEstado ?? "null"}").ToList();

        private static readonly List<string> ESPERADO = new List<string>
        {
            "27120/0=Visita de comercial",
            "27120/1=Escuela",
            "30676/0=null"
        };

        [TestMethod]
        public async Task GetClientes_ConVendedor_LlevaElNombreDelEstadoYNullSiNoTieneNombre()
        {
            List<ClienteDTO> lista = (await controller.GetClientes("1", "PA", FILTRO)).ToList();

            CollectionAssert.AreEqual(ESPERADO, Nombres(lista));
            Assert.AreEqual((short)4, lista[1].estado, "El número del estado sigue llegando igual");
        }

        [TestMethod]
        public async Task GetClientes_SinVendedorYConVendedorTelefonico_LlevaElNombreDelEstado()
        {
            CollectionAssert.AreEqual(ESPERADO, Nombres(await controller.GetClientes("1", "", FILTRO)));
            CollectionAssert.AreEqual(ESPERADO, Nombres(await controller.GetClientes("1", "", FILTRO, contactoTelefonicoPrimero: true, vendedorTelefonico: "PA")));
        }

        [TestMethod]
        public void GetClientes_PorEmpresaYFiltro_LlevaElNombreDelEstado()
        {
            // NestoApp (selector de clientes con PermitirVerClientesTodosLosVendedores) y Nesto sin vendedor
            CollectionAssert.AreEqual(ESPERADO, Nombres(controller.GetClientes("1", FILTRO)));
        }

        [TestMethod]
        public void GetClientes_SoloFiltro_LlevaElNombreDelEstado()
        {
            CollectionAssert.AreEqual(ESPERADO, Nombres(controller.GetClientes(FILTRO)));
        }

        [TestMethod]
        public async Task GetClientes_SiLaTablaDeEstadosFalla_NullYLaBusquedaSaleIgual()
        {
            NombresEstadoCliente.Reiniciar();
            List<ClienteDTO> sinNombres = (await controller.GetClientes("1", "PA", FILTRO)).ToList();

            NombresEstadoCliente.Configurar(_ => throw new InvalidOperationException("El nombre de objeto 'EstadosCliente' no es válido."), errores.Add);
            List<ClienteDTO> conFallo = (await controller.GetClientes("1", "PA", FILTRO)).ToList();
            List<ClienteDTO> conFalloOtraVez = controller.GetClientes("1", FILTRO).ToList();

            CollectionAssert.AreEqual(sinNombres.Select(c => c.cliente + "/" + c.contacto + "/" + c.estado).ToList(),
                conFallo.Select(c => c.cliente + "/" + c.contacto + "/" + c.estado).ToList(), "La misma búsqueda, en el mismo orden");
            Assert.IsTrue(conFallo.Concat(conFalloOtraVez).All(c => c.nombreEstado == null));
            Assert.AreEqual(1, errores.Count, "ELMAH una vez, no en cada búsqueda");
        }
    }
}
