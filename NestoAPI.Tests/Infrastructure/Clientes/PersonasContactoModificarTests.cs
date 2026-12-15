using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Infraestructure;
using NestoAPI.Infraestructure.Clientes;
using NestoAPI.Models;
using NestoAPI.Models.Clientes;
using NestoAPI.Tests.Infraestructure.Direcciones;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace NestoAPI.Tests.Infrastructure.Clientes
{
    /// <summary>
    /// Sugerencia 1687 (Carlos 15/12/26): las personas de contacto al modificar la ficha (GestorClientes.PrepararClienteModificar).
    /// Número de la nueva por el máximo NUMÉRICO (no texto), borrado sin saltarse ninguna y sin filas en blanco.
    /// </summary>
    [TestClass]
    public class PersonasContactoModificarTests
    {
        private static PersonaContactoCliente Persona(string numero, string nombre = null) => new PersonaContactoCliente
        {
            Empresa = "1", NºCliente = "27120", Contacto = "3", Número = numero, Nombre = nombre ?? "PERSONA " + numero.Trim(), Cargo = 14
        };

        private static PersonaContactoDTO Dto(int numero, string nombre = null, string correo = null)
            => new PersonaContactoDTO { Numero = numero, Nombre = nombre ?? "PERSONA " + numero, CorreoElectronico = correo };

        private static async Task<Cliente> Modificar(List<PersonaContactoCliente> existentes, List<PersonaContactoDTO> peticion)
        {
            IServicioGestorClientes servicio = CodigoPostalGoogleTests.ServicioCon28049();
            Cliente clienteDB = new Cliente
            {
                Empresa = "1", Nº_Cliente = "27120", Contacto = "3", Nombre = "CLIENTE DE PRUEBA", Pais = "ES", CodPostal = "28001",
                DiasEnServir = "11111", Vendedore = new Vendedor { Estado = 0 }, CCCs = new List<CCC>(), PersonasContactoClientes = existentes
            };
            A.CallTo(() => servicio.BuscarCliente(A<NVEntities>._, A<string>._, A<string>._, A<string>._)).Returns(clienteDB);
            var (resolvedor, _, _) = CodigoPostalGoogleTests.Resolvedor(porDireccion: "28049");
            var cambio = new ClienteCrear
            {
                Empresa = "1", Cliente = "27120", Contacto = "3", Nombre = "CLIENTE DE PRUEBA", Nif = "12345678Z", DiasEnServir = "11111",
                Direccion = "AV. DE MONTECARMELO, 1", DireccionVerificada = true, CodigoPostal = "28949", Poblacion = "MADRID", Provincia = "MADRID",
                PersonasContacto = peticion
            };
            return await CodigoPostalGoogleTests.Gestor(servicio, resolvedor).PrepararClienteModificar(cambio, A.Fake<NVEntities>());
        }

        private static List<PersonaContactoCliente> DelUnoAlDiez() => Enumerable.Range(1, 10).Select(n => Persona(n.ToString())).ToList();

        [TestMethod]
        public async Task Sugerencia1687_ConDiezPersonas_LaNuevaEsLa11YNoRepiteNumero()
        {
            List<PersonaContactoCliente> existentes = DelUnoAlDiez();
            List<PersonaContactoDTO> peticion = Enumerable.Range(1, 10).Select(n => Dto(n)).ToList();
            peticion.Add(Dto(0, "NUEVA", "nueva@example.com"));

            Cliente cliente = await Modificar(existentes, peticion);

            Assert.AreEqual(11, cliente.PersonasContactoClientes.Count);
            Assert.AreEqual("NUEVA", cliente.PersonasContactoClientes.Single(p => p.Número == "11").Nombre, "antes, «9» ganaba a «10» como texto: salía la 10 repetida");
            Assert.AreEqual(11, cliente.PersonasContactoClientes.Select(p => p.Número.Trim()).Distinct().Count());
        }

        [TestMethod]
        public async Task Sugerencia1687_DosNuevasEnElMismoGuardado_NumerosSeguidos()
        {
            Cliente cliente = await Modificar(new List<PersonaContactoCliente> { Persona("1"), Persona("2") },
                new List<PersonaContactoDTO> { Dto(1), Dto(2), Dto(0, "A"), Dto(0, null, "b@example.com") });

            CollectionAssert.AreEquivalent(new[] { "1", "2", "3", "4" }, cliente.PersonasContactoClientes.Select(p => p.Número.Trim()).ToList());
        }

        [TestMethod]
        public async Task Sugerencia1687_SeQuitanDosSeguidas_SeBorranLasDos()
        {
            List<PersonaContactoCliente> existentes = new List<PersonaContactoCliente> { Persona("1"), Persona("2"), Persona("3"), Persona("4") };

            Cliente cliente = await Modificar(existentes, new List<PersonaContactoDTO> { Dto(1), Dto(4) });

            CollectionAssert.AreEquivalent(new[] { "1", "4" }, cliente.PersonasContactoClientes.Select(p => p.Número.Trim()).ToList(),
                "antes, al quitar la 2 recorriendo por índice se saltaba la 3");
        }

        [TestMethod]
        public async Task Sugerencia1687_NoSeReutilizaElNumeroDeUnaQueSeBorraEnLaMismaPeticion()
        {
            Cliente cliente = await Modificar(new List<PersonaContactoCliente> { Persona("1"), Persona("2") },
                new List<PersonaContactoDTO> { Dto(1), Dto(0, "NUEVA") });

            CollectionAssert.AreEquivalent(new[] { "1", "3" }, cliente.PersonasContactoClientes.Select(p => p.Número.Trim()).ToList(),
                "la 2 se borra en este guardado: la nueva no puede ser la 2 (choque de clave)");
        }

        [TestMethod]
        public async Task Sugerencia1687_FilaEnBlanco_NoSeCrea()
        {
            Cliente cliente = await Modificar(new List<PersonaContactoCliente> { Persona("1") },
                new List<PersonaContactoDTO> { Dto(1), new PersonaContactoDTO { Numero = 0, Nombre = " ", CorreoElectronico = "" } });

            Assert.AreEqual(1, cliente.PersonasContactoClientes.Count);
        }

        [TestMethod]
        public async Task Sugerencia1687_SinNingunaPersona_LaNuevaEsLa1ComoEnElAlta()
        {
            Cliente cliente = await Modificar(new List<PersonaContactoCliente>(), new List<PersonaContactoDTO> { Dto(0, "NUEVA") });

            Assert.AreEqual("1", cliente.PersonasContactoClientes.Single().Número);
        }

        [TestMethod]
        public async Task Sugerencia1687_UnaConNumeroQueNoEsNumero_NoSeBorra()
        {
            Cliente cliente = await Modificar(new List<PersonaContactoCliente> { Persona("1"), Persona("A") },
                new List<PersonaContactoDTO> { Dto(1) });

            Assert.AreEqual(2, cliente.PersonasContactoClientes.Count, "la ventana la recibe como «1»: no puede volver con su número");
        }

        [TestMethod]
        public void Sugerencia1687_Regla_SiguienteNumero()
        {
            Assert.AreEqual(11, ReglaPersonasContactoModificar.SiguienteNumero(new[] { "9", "10", "1" }));
            Assert.AreEqual(11, ReglaPersonasContactoModificar.SiguienteNumero(new[] { "9 ", "10  ", "X" }));
            Assert.AreEqual(1, ReglaPersonasContactoModificar.SiguienteNumero(new string[0]));
            Assert.AreEqual(1, ReglaPersonasContactoModificar.SiguienteNumero(new[] { "X", null, "" }));
            Assert.AreEqual(1, ReglaPersonasContactoModificar.SiguienteNumero(null));
        }
    }
}
