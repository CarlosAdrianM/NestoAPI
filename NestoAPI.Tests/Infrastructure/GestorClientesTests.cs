using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Infraestructure;
using NestoAPI.Infraestructure.Sincronizacion;
using NestoAPI.Models;
using NestoAPI.Models.Clientes;
using NestoAPI.Models.Sincronizacion;
using NestoAPI.Tests.Helpers;
using System;
using System.Collections.Generic;
using System.Data.Entity;
using System.Data.Entity.Infrastructure;
using System.Linq;
using System.Numerics;
using System.Text;
using System.Threading.Tasks;
using static NestoAPI.Models.Clientes.RespuestaDatosGeneralesClientes;

namespace NestoAPI.Tests.Infrastructure
{
    [TestClass]
    public class GestorClientesTests
    {
        IServicioAgencias servicioAgencia;
        NVEntities db;
        public GestorClientesTests()
        {
            servicioAgencia = A.Fake<IServicioAgencias>();
            db = A.Fake<NVEntities>();

            var respuestaAgencia = new RespuestaAgencia
            {
                DireccionFormateada = "Calle de la Reina, 5, 28110, Madrid"
            };
            A.CallTo(() => servicioAgencia.LeerDireccionGoogleMaps(A<string>.Ignored, A<string>.Ignored)).Returns(respuestaAgencia);
        }

        private GestorClientes CrearGestorClientes(IServicioGestorClientes servicio, IServicioAgencias servicioAgencias)
        {            
            ISincronizacionEventPublisher _publisher = A.Fake<ISincronizacionEventPublisher>();
            SincronizacionEventWrapper _sincronizacionEventWrapper = new SincronizacionEventWrapper(_publisher);

            return new GestorClientes(servicio, servicioAgencias, _sincronizacionEventWrapper)
            {
                ResolvedorCodigoPostal = global::NestoAPI.Infraestructure.Direcciones.ResolvedorCodigoPostal.Ninguno // incidencia 1540: sin CartoCiudad real
            };
        }

        private GestorClientes CrearGestorClientes(IServicioGestorClientes servicio)
        {
            IServicioAgencias _servicioAgencias = A.Fake<IServicioAgencias>();
            return CrearGestorClientes(servicio, _servicioAgencias);
        }

        private GestorClientes CrearGestorClientes()
        {
            IServicioGestorClientes _servicio = A.Fake<IServicioGestorClientes>();
            return CrearGestorClientes(_servicio);
        }


        [TestMethod]
        public async Task ComprobarDatosGenerales_DireccionVerificada_NoLlamaAGoogleYNormalizaParaLaBD()
        {
            // NestoAPI#306: dirección y CP vienen del combo de Places (ya consistentes) → sin
            // geocoding ni cirugía de strings; solo la normalización de BD (mayúsculas + C/, Av.)
            IServicioGestorClientes servicio = A.Fake<IServicioGestorClientes>();
            IServicioAgencias servicioAgencias = A.Fake<IServicioAgencias>();
            _ = A.CallTo(() => servicio.CogerDatosCodigoPostal("28830"))
                .Returns(new NestoAPI.Models.Clientes.RespuestaDatosGeneralesClientes());
            GestorClientes gestor = CrearGestorClientes(servicio, servicioAgencias);

            var respuesta = await gestor.ComprobarDatosGenerales("Avenida de Castilla, 3", "28830", "916773415", direccionVerificada: true);

            Assert.AreEqual("Av. CASTILLA, 3", respuesta.DireccionFormateada);
            A.CallTo(() => servicioAgencias.LeerDireccionGoogleMaps(A<string>.Ignored, A<string>.Ignored))
                .MustNotHaveHappened();
        }

        [TestMethod]
        public async Task ComprobarDatosGenerales_DireccionVerificadaSinComa_LaPoneAntesDelNumero()
        {
            // 28/09/26 (cliente 41966): NestoApp manda «Paseo de la Chopera 204» (calle y número con espacio)
            // y quedaba «PºCHOPERA 204»; el formato de la BD (el de Nesto) lleva coma.
            IServicioGestorClientes servicio = A.Fake<IServicioGestorClientes>();
            IServicioAgencias servicioAgencias = A.Fake<IServicioAgencias>();
            _ = A.CallTo(() => servicio.CogerDatosCodigoPostal("28100"))
                .Returns(new NestoAPI.Models.Clientes.RespuestaDatosGeneralesClientes());
            GestorClientes gestor = CrearGestorClientes(servicio, servicioAgencias);

            var respuesta = await gestor.ComprobarDatosGenerales("Paseo de la Chopera 204", "28100", "916773415", direccionVerificada: true);

            Assert.AreEqual("PºCHOPERA, 204", respuesta.DireccionFormateada);
        }

        [TestMethod]
        public void ComaAntesDelNumero_SoloCuandoTerminaEnNumeroYNoHayComa()
        {
            Assert.AreEqual("C/ AZUCENA, 7", GestorClientes.ComaAntesDelNumero("C/ AZUCENA 7"));
            Assert.AreEqual("VIA DANTE ALIGHIERI, 147B", GestorClientes.ComaAntesDelNumero("VIA DANTE ALIGHIERI 147B"));
            Assert.AreEqual("Av. CASTILLA, 3", GestorClientes.ComaAntesDelNumero("Av. CASTILLA, 3"), "ya la lleva");
            Assert.AreEqual("C/ MAYOR", GestorClientes.ComaAntesDelNumero("C/ MAYOR"), "sin número");
            Assert.AreEqual("C/ 13 ROSAS", GestorClientes.ComaAntesDelNumero("C/ 13 ROSAS"), "el número no está al final");
        }

        [TestMethod]
        public async Task ComprobarDatosGenerales_PaisExtranjero_NoConsultaLaTablaDeCPsNiGoogleYAsignaRuta00()
        {
            // Nesto#436: una dirección de Italia no está en nuestra tabla de CPs (lanzaría "No
            // existe el código postal...") ni debe pasar por el geocoding restringido a España
            // (colaba ", España" o "El código postal X es incorrecto"). Ruta 00 = Fuera de Madrid,
            // la que llevan los clientes extranjeros.
            IServicioGestorClientes servicio = A.Fake<IServicioGestorClientes>();
            IServicioAgencias servicioAgencias = A.Fake<IServicioAgencias>();
            GestorClientes gestor = CrearGestorClientes(servicio, servicioAgencias);

            var respuesta = await gestor.ComprobarDatosGenerales("Via Roma, 1", "20121", "+390212345678", direccionVerificada: true, pais: "IT");

            Assert.AreEqual(Constantes.Clientes.RUTA_CLIENTES_EXTRANJEROS, respuesta.Ruta);
            Assert.AreEqual("20121", respuesta.CodigoPostal);
            Assert.AreEqual("VIA ROMA, 1", respuesta.DireccionFormateada);
            A.CallTo(() => servicio.CogerDatosCodigoPostal(A<string>.Ignored)).MustNotHaveHappened();
            A.CallTo(() => servicioAgencias.LeerDireccionGoogleMaps(A<string>.Ignored, A<string>.Ignored)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task ComprobarDatosGenerales_PaisExtranjeroSinVerificar_TampocoPasaPorElGeocodingDeEspana()
        {
            // Aunque la dirección se teclee a mano, si el país no es ES no hay geocoding: solo
            // normalización de mayúsculas y abreviaturas.
            IServicioGestorClientes servicio = A.Fake<IServicioGestorClientes>();
            IServicioAgencias servicioAgencias = A.Fake<IServicioAgencias>();
            GestorClientes gestor = CrearGestorClientes(servicio, servicioAgencias);

            var respuesta = await gestor.ComprobarDatosGenerales("Avenue des Champs-Élysées, 10", "75008", "+33123456789", direccionVerificada: false, pais: "FR");

            // Las abreviaturas son de vías españolas (CALLE→C/, AVENIDA→Av.); un prefijo
            // extranjero queda tal cual, solo en mayúsculas.
            Assert.AreEqual("AVENUE DES CHAMPS-ÉLYSÉES, 10", respuesta.DireccionFormateada);
            A.CallTo(() => servicioAgencias.LeerDireccionGoogleMaps(A<string>.Ignored, A<string>.Ignored)).MustNotHaveHappened();
        }

        // NestoAPI#826 (sugerencia 1058, Enrique): fuera de España la dirección no se pasa al formato
        // español (coma antes del número, abreviaturas C/, Av.…): solo recorte y mayúsculas.
        [DataTestMethod]
        [DataRow("12 Rue de la Paix", "FR", true, "12 RUE DE LA PAIX")]
        [DataRow("  12 Rue de la Paix  ", "FR", false, "12 RUE DE LA PAIX")]
        [DataRow("Rue de la Paix 12", "fr", true, "RUE DE LA PAIX 12")]
        [DataRow("Avenida da Liberdade 110", "PT", true, "AVENIDA DA LIBERDADE 110")]
        [DataRow("Rua do Carmo 21", "PT", false, "RUA DO CARMO 21")]
        [DataRow("Bahnhofstrasse 5", "DE", true, "BAHNHOFSTRASSE 5")]
        [DataRow("Via Colonia 3", "IT", true, "VIA COLONIA 3")]
        public async Task ComprobarDatosGenerales_PaisExtranjero_NoReordenaNiAbreviaAlFormatoEspanol(string direccion, string pais, bool verificada, string esperada)
        {
            IServicioGestorClientes servicio = A.Fake<IServicioGestorClientes>();
            IServicioAgencias servicioAgencias = A.Fake<IServicioAgencias>();
            GestorClientes gestor = CrearGestorClientes(servicio, servicioAgencias);

            var respuesta = await gestor.ComprobarDatosGenerales(direccion, "75002", "+33123456789", direccionVerificada: verificada, pais: pais);

            Assert.AreEqual(esperada, respuesta.DireccionFormateada);
            A.CallTo(() => servicioAgencias.LeerDireccionGoogleMaps(A<string>.Ignored, A<string>.Ignored)).MustNotHaveHappened();
        }

        // NestoAPI#826: en España (país vacío, nulo o ES) se sigue normalizando como hasta ahora.
        [DataTestMethod]
        [DataRow(null)]
        [DataRow("")]
        [DataRow("ES")]
        [DataRow(" es ")]
        public async Task ComprobarDatosGenerales_Espana_SigueConElFormatoEspanol(string pais)
        {
            IServicioGestorClientes servicio = A.Fake<IServicioGestorClientes>();
            IServicioAgencias servicioAgencias = A.Fake<IServicioAgencias>();
            _ = A.CallTo(() => servicio.CogerDatosCodigoPostal("28013"))
                .Returns(new NestoAPI.Models.Clientes.RespuestaDatosGeneralesClientes());
            GestorClientes gestor = CrearGestorClientes(servicio, servicioAgencias);

            var respuesta = await gestor.ComprobarDatosGenerales("Calle Mayor 12", "28013", "915311923", direccionVerificada: true, pais: pais);

            Assert.AreEqual("C/ MAYOR, 12", respuesta.DireccionFormateada);
        }

        [TestMethod]
        public void EsPaisExtranjero_EspanaVacioONuloNoLoSon()
        {
            Assert.IsFalse(GestorClientes.EsPaisExtranjero(null));
            Assert.IsFalse(GestorClientes.EsPaisExtranjero(" "));
            Assert.IsFalse(GestorClientes.EsPaisExtranjero("ES"));
            Assert.IsFalse(GestorClientes.EsPaisExtranjero("es "));
            Assert.IsTrue(GestorClientes.EsPaisExtranjero("IT"));
            Assert.IsTrue(GestorClientes.EsPaisExtranjero("DE"));
        }

        [TestMethod]
        [ExpectedException(typeof(ArgumentException))]
        public async Task GestorClientes_ComprobarNifNombre_SiElNombreEstaVacioDaError()
        {
            GestorClientes gestor = CrearGestorClientes();

            _ = await gestor.ComprobarNifNombre("", "");
        }

        [TestMethod]
        public void GestorClientes_ComprobarNifNombre_SiElNifEstaVacioElEstadoEsCinco()
        {
            GestorClientes gestor = CrearGestorClientes();

            RespuestaNifNombreCliente respuesta = gestor.ComprobarNifNombre("", "Cliente Nuevo").Result;

            Assert.AreEqual(Constantes.Clientes.Estados.PRIMERA_VISITA, respuesta.EstadoCliente);
        }

        [TestMethod]
        public void GestorClientes_ComprobarNifNombre_SiElClienteExisteDevuelveLosDatos()
        {            
            IServicioGestorClientes servicio = A.Fake<IServicioGestorClientes>();
            ClienteDTO cliente = new ClienteDTO
            {
                cliente = "1234",
                nombre = "CLIENTE 1234",
                cifNif = "12345678A"
            };
            A.CallTo(() => servicio.BuscarClientePorNif("12345678A")).Returns(cliente);
            GestorClientes gestor = CrearGestorClientes(servicio);

            RespuestaNifNombreCliente respuesta = gestor.ComprobarNifNombre("12345678A", "Cliente Nuevo").Result;

            Assert.IsTrue(respuesta.ExisteElCliente);
            Assert.AreEqual(Constantes.Clientes.Estados.VISITA_PRESENCIAL, respuesta.EstadoCliente);
            Assert.AreEqual("CLIENTE 1234", respuesta.NombreFormateado);
            Assert.AreEqual("12345678A", respuesta.NifFormateado);
            Assert.IsTrue(respuesta.NifValidado); // si ya existe lo damos por bueno
        }

        [TestMethod]
        public void GestorClientes_ComprobarNifNombre_SiElClienteNoExisteDevuelveLosDatosComprobados()
        {
            IServicioGestorClientes servicio = A.Fake<IServicioGestorClientes>();
            ClienteDTO cliente = null;
            A.CallTo(() => servicio.BuscarClientePorNif("12345678A")).Returns(cliente);
            RespuestaNifNombreCliente respuestaAEAT = new RespuestaNifNombreCliente
            {
                NombreFormateado = "NOMBRE CLIENTE AEAT",
                NifFormateado = "12345678A",
                NifValidado = true
            };
            A.CallTo(() => servicio.ComprobarNifNombre("12345678A", "Cliente Nuevo")).Returns(respuestaAEAT);
            GestorClientes gestor = CrearGestorClientes(servicio);

            RespuestaNifNombreCliente respuesta = gestor.ComprobarNifNombre("12345678-A", "Cliente Nuevo").Result;

            Assert.IsFalse(respuesta.ExisteElCliente);
            Assert.AreEqual(Constantes.Clientes.Estados.VISITA_PRESENCIAL, respuesta.EstadoCliente);
            Assert.AreEqual("NOMBRE CLIENTE AEAT", respuesta.NombreFormateado);
            Assert.AreEqual("12345678A", respuesta.NifFormateado);
            Assert.IsTrue(respuesta.NifValidado);
        }

        [TestMethod]
        [ExpectedException(typeof(ArgumentException))]
        public async Task GestorClientes_ComprobarDatosGenerales_SiLaDireccionEstaVaciaDaError()
        {
            GestorClientes gestor = CrearGestorClientes();

            _ = await gestor.ComprobarDatosGenerales("", "28004", "915311923");
        }

        [TestMethod]
        [ExpectedException(typeof(ArgumentException))]
        public async Task GestorClientes_ComprobarDatosGenerales_SiElCodigoPostalEstaVacioDaError()
        {
            GestorClientes gestor = CrearGestorClientes();

            _ = await gestor.ComprobarDatosGenerales("RUE DEL PERCEBE, 13", "", "915311923");
        }

        [TestMethod]
        public async Task GestorClientes_ComprobarDatosGenerales_CogeLosVendedoresDelCodigoPostal()
        {
            IServicioGestorClientes servicio = A.Fake<IServicioGestorClientes>();
            var respuestaFake = new RespuestaDatosGeneralesClientes
            {
                Poblacion = "Algete",
                Provincia = "Madrid",
                VendedorEstetica = "David",
                VendedorPeluqueria = "Israel"
            };
            A.CallTo(() => servicio.CogerDatosCodigoPostal("28110")).Returns(respuestaFake);
            
            GestorClientes gestor = CrearGestorClientes(servicio, servicioAgencia);

            var respuesta = await gestor.ComprobarDatosGenerales("C/ REINA, 5", "28110", "915311923");

            Assert.AreEqual("Algete", respuesta.Poblacion);
            Assert.AreEqual("Madrid", respuesta.Provincia);
            Assert.AreEqual("David", respuesta.VendedorEstetica);
            Assert.AreEqual("Israel", respuesta.VendedorPeluqueria);
            Assert.AreEqual("C/ REINA, 5", respuesta.DireccionFormateada);
            Assert.AreEqual("915311923", respuesta.TelefonoFormateado);
        }

        [TestMethod]
        public async Task GestorClientes_ComprobarDatosGenerales_LaDireccionVaEnMayusculas()
        {
            IServicioGestorClientes servicio = A.Fake<IServicioGestorClientes>();
            var respuestaFake = new RespuestaDatosGeneralesClientes();
            A.CallTo(() => servicio.CogerDatosCodigoPostal("28110")).Returns(respuestaFake);
            GestorClientes gestor = CrearGestorClientes(servicio, servicioAgencia);

            var respuesta = await gestor.ComprobarDatosGenerales(" C/ reina, 5", "28110", "915311923");

            Assert.AreEqual("C/ REINA, 5", respuesta.DireccionFormateada);
        }

        [TestMethod]
        public async Task GestorClientes_ComprobarDatosGenerales_SiNoPoneCalleAbreviadoLoCorregimos()
        {
            IServicioGestorClientes servicio = A.Fake<IServicioGestorClientes>();
            var respuestaFake = new RespuestaDatosGeneralesClientes();
            A.CallTo(() => servicio.CogerDatosCodigoPostal("28110")).Returns(respuestaFake);
            GestorClientes gestor = CrearGestorClientes(servicio, servicioAgencia);

            var respuesta = await gestor.ComprobarDatosGenerales(" CALLE reina, 5", "28110", "915311923");

            Assert.AreEqual("C/ REINA, 5", respuesta.DireccionFormateada);
        }

        [TestMethod]
        public async Task GestorClientes_ComprobarDatosGenerales_SiPoneCalleDeLaLoAbreviamos()
        {
            IServicioGestorClientes servicio = A.Fake<IServicioGestorClientes>();
            var respuestaFake = new RespuestaDatosGeneralesClientes();
            A.CallTo(() => servicio.CogerDatosCodigoPostal("28110")).Returns(respuestaFake);
            GestorClientes gestor = CrearGestorClientes(servicio, servicioAgencia);

            var respuesta = await gestor.ComprobarDatosGenerales(" CALLE de la reina, 5", "28110", "915311923");

            Assert.AreEqual("C/ REINA, 5", respuesta.DireccionFormateada);
        }

        [TestMethod]
        public async Task GestorClientes_ComprobarDatosGenerales_SiElEspacioDeLaCalleEstaMalLoCorregimos()
        {
            IServicioGestorClientes servicio = A.Fake<IServicioGestorClientes>();
            var respuestaFake = new RespuestaDatosGeneralesClientes();
            A.CallTo(() => servicio.CogerDatosCodigoPostal("28110")).Returns(respuestaFake);
            GestorClientes gestor = CrearGestorClientes(servicio, servicioAgencia);

            var respuesta = await gestor.ComprobarDatosGenerales(" C / reina, 5", "28110", "915311923");

            Assert.AreEqual("C/ REINA, 5", respuesta.DireccionFormateada);
        }

        [TestMethod]
        public async Task GestorClientes_ComprobarDatosGenerales_SiNoHayEspacioEntreLaBarraYLaCalleLoPonemos()
        {
            IServicioGestorClientes servicio = A.Fake<IServicioGestorClientes>();
            var respuestaFake = new RespuestaDatosGeneralesClientes();
            A.CallTo(() => servicio.CogerDatosCodigoPostal("28110")).Returns(respuestaFake);
            GestorClientes gestor = CrearGestorClientes(servicio, servicioAgencia);

            var respuesta = await gestor.ComprobarDatosGenerales(" C /reina, 5", "28110", "915311923");

            Assert.AreEqual("C/ REINA, 5", respuesta.DireccionFormateada);
        }

        [TestMethod]
        public async Task GestorClientes_ComprobarDatosGenerales_SiNoHayEspacioEntreLaComaYElNumeroLoPonemos()
        {
            IServicioGestorClientes servicio = A.Fake<IServicioGestorClientes>();
            var respuestaFake = new RespuestaDatosGeneralesClientes();
            A.CallTo(() => servicio.CogerDatosCodigoPostal("28110")).Returns(respuestaFake);
            GestorClientes gestor = CrearGestorClientes(servicio, servicioAgencia);

            var respuesta = await gestor.ComprobarDatosGenerales(" C /reina,5", "28110", "915311923");

            Assert.AreEqual("C/ REINA, 5", respuesta.DireccionFormateada);
        }

        [TestMethod]
        public async Task GestorClientes_ComprobarDatosGenerales_SiNoHayComaAntesDelNumeroLaPonemos()
        {
            IServicioGestorClientes servicio = A.Fake<IServicioGestorClientes>();
            var respuestaFake = new RespuestaDatosGeneralesClientes();
            A.CallTo(() => servicio.CogerDatosCodigoPostal("28110")).Returns(respuestaFake);
            GestorClientes gestor = CrearGestorClientes(servicio, servicioAgencia);

            var respuesta = await gestor.ComprobarDatosGenerales(" C /reina 5", "28110", "915311923");

            Assert.AreEqual("C/ REINA, 5", respuesta.DireccionFormateada);
        }

        [TestMethod]
        public async Task GestorClientes_ComprobarDatosGenerales_SiHayDatosDespuesDelNumeroLosPonemos()
        {
            IServicioGestorClientes servicio = A.Fake<IServicioGestorClientes>();
            var respuestaFake = new RespuestaDatosGeneralesClientes();
            A.CallTo(() => servicio.CogerDatosCodigoPostal("28110")).Returns(respuestaFake);
            GestorClientes gestor = CrearGestorClientes(servicio, servicioAgencia);

            var respuesta = await gestor.ComprobarDatosGenerales(" C /reina 5 - 1º2", "28110", "915311923");

            Assert.AreEqual("C/ REINA, 5 - 1º2", respuesta.DireccionFormateada);
        }

        [TestMethod]
        public async Task GestorClientes_ComprobarDatosGenerales_SiHayOtroClienteConElMismoTelefonoLoDevuelve()
        {
            IServicioGestorClientes servicio = A.Fake<IServicioGestorClientes>();
            var respuestaFake = new RespuestaDatosGeneralesClientes();
            A.CallTo(() => servicio.CogerDatosCodigoPostal("28110")).Returns(respuestaFake);
            ClienteTelefonoLookup clienteFake = new ClienteTelefonoLookup
            {
                Empresa = "1",
                Cliente = "12345",
                Contacto = "0",
                Nombre = "Prueba"
            };
            A.CallTo(() => servicio.ClientesMismoTelefono("915311923")).Returns(new List<ClienteTelefonoLookup> { clienteFake });
            GestorClientes gestor = CrearGestorClientes(servicio, servicioAgencia);

            var respuesta = await gestor.ComprobarDatosGenerales(" C /reina 5 - 1º2", "28110", "915311923");

            Assert.AreEqual(1, respuesta.ClientesMismoTelefono?.Count);
            Assert.AreEqual(clienteFake, respuesta.ClientesMismoTelefono.First());
        }

        [TestMethod]
        public async Task GestorClientes_ComprobarDatosGenerales_SiHayUnClienteConAlgunTelefonoIgualLoDevuelve()
        {
            IServicioGestorClientes servicio = A.Fake<IServicioGestorClientes>();
            var respuestaFake = new RespuestaDatosGeneralesClientes();
            A.CallTo(() => servicio.CogerDatosCodigoPostal("28110")).Returns(respuestaFake);
            ClienteTelefonoLookup clienteFake = new ClienteTelefonoLookup
            {
                Empresa = "1",
                Cliente = "12345",
                Contacto = "0",
                Nombre = "Prueba"
            };
            A.CallTo(() => servicio.ClientesMismoTelefono("915311923")).Returns(new List<ClienteTelefonoLookup> { clienteFake });
            GestorClientes gestor = CrearGestorClientes(servicio, servicioAgencia);

            var respuesta = await gestor.ComprobarDatosGenerales(" C /reina 5 - 1º2", "28110", "916281914/915311923");

            Assert.AreEqual(1, respuesta.ClientesMismoTelefono?.Count);
            Assert.AreEqual(clienteFake, respuesta.ClientesMismoTelefono.First());
        }

        [TestMethod]
        public async Task GestorClientes_ComprobarDatosGenerales_SiHayMasDeUnClienteConAlgunTelefonoIgualLosDevuelveTodos()
        {
            IServicioGestorClientes servicio = A.Fake<IServicioGestorClientes>();
            var respuestaFake = new RespuestaDatosGeneralesClientes();
            A.CallTo(() => servicio.CogerDatosCodigoPostal("28110")).Returns(respuestaFake);
            ClienteTelefonoLookup clienteFake = new ClienteTelefonoLookup
            {
                Empresa = "1",
                Cliente = "12345",
                Contacto = "0",
                Nombre = "Prueba"
            };
            A.CallTo(() => servicio.ClientesMismoTelefono("915311923")).Returns(new List<ClienteTelefonoLookup> { clienteFake });
            ClienteTelefonoLookup clienteFake2 = new ClienteTelefonoLookup
            {
                Empresa = "1",
                Cliente = "54321",
                Contacto = "0",
                Nombre = "Otra Prueba"
            };
            A.CallTo(() => servicio.ClientesMismoTelefono("916281914")).Returns(new List<ClienteTelefonoLookup> { clienteFake2 });

            GestorClientes gestor = CrearGestorClientes(servicio, servicioAgencia);

            var respuesta = await gestor.ComprobarDatosGenerales(" C /reina 5 - 1º2", "28110", "916281914/915311923");

            Assert.AreEqual(2, respuesta.ClientesMismoTelefono?.Count);
            Assert.AreEqual(clienteFake2, respuesta.ClientesMismoTelefono.First());
            Assert.AreEqual(clienteFake, respuesta.ClientesMismoTelefono.Last());

        }

        [TestMethod]
        public async Task GestorClientes_ComprobarDatosGenerales_SiHayUnClienteRepetidoConAlgunTelefonoIgualLoDevuelveUnaVez()
        {
            IServicioGestorClientes servicio = A.Fake<IServicioGestorClientes>();
            var respuestaFake = new RespuestaDatosGeneralesClientes();
            A.CallTo(() => servicio.CogerDatosCodigoPostal("28110")).Returns(respuestaFake);
            ClienteTelefonoLookup clienteFake = new ClienteTelefonoLookup
            {
                Empresa = "1",
                Cliente = "12345",
                Contacto = "0",
                Nombre = "Prueba"
            };
            A.CallTo(() => servicio.ClientesMismoTelefono("915311923")).Returns(new List<ClienteTelefonoLookup> { clienteFake });
            GestorClientes gestor = CrearGestorClientes(servicio, servicioAgencia);

            var respuesta = await gestor.ComprobarDatosGenerales(" C /reina 5 - 1º2", "28110", "915311923/915311923");

            Assert.AreEqual(1, respuesta.ClientesMismoTelefono?.Count);
            Assert.AreEqual(clienteFake, respuesta.ClientesMismoTelefono.First());
        }

        [TestMethod]
        public async Task GestorClientes_ComprobarDatosGenerales_SiElTelefonoNoEstaBienFormateadoLoDevuelveIgualmente()
        {
            IServicioGestorClientes servicio = A.Fake<IServicioGestorClientes>();
            var respuestaFake = new RespuestaDatosGeneralesClientes();
            A.CallTo(() => servicio.CogerDatosCodigoPostal("28110")).Returns(respuestaFake);
            ClienteTelefonoLookup clienteFake = new ClienteTelefonoLookup
            {
                Empresa = "1",
                Cliente = "12345",
                Contacto = "0",
                Nombre = "Prueba"
            };
            A.CallTo(() => servicio.ClientesMismoTelefono("915311923")).Returns(new List<ClienteTelefonoLookup> { clienteFake });
            GestorClientes gestor = CrearGestorClientes(servicio, servicioAgencia);

            var respuesta = await gestor.ComprobarDatosGenerales(" C /reina 5 - 1º2", "28110", "(91)628.1914915(31) 19-23");

            Assert.AreEqual(1, respuesta.ClientesMismoTelefono?.Count);
            Assert.AreEqual(clienteFake, respuesta.ClientesMismoTelefono.First());
        }

        [TestMethod]
        public void GestorClientes_ComprobarDatosBancoGenerales_SiElIbanNoEsNuloPeroTieneElValorNullLoTratamosComoNulo()
        {
            var gestor = CrearGestorClientes();
            var respuestaFake = new RespuestaDatosBancoCliente();

            var respuesta = gestor.ComprobarDatosBanco("EFC", "CONTADO", "NULL");

            Assert.AreEqual(String.Empty, respuesta.Iban);
            Assert.AreEqual(String.Empty, respuesta.IbanFormateado);
            Assert.IsTrue(respuesta.IbanValido);
        }

        [TestMethod]
        public void GestorClientes_LimpiarDireccion_SiNoHayComaBuscamosElPrimerNumero()
        {   
            GestorClientes gestor = CrearGestorClientes();

            string respuesta = gestor.LimpiarDireccion(
                "alameda, 18 - 1º2", 
                "Avenida de la alameda 18 local 8, 28140 Fuente el Saz de Jarama, Madrid, Spain",
                "28140");

            Assert.AreEqual("Av. ALAMEDA, 18 - 1º2", respuesta);
        }

        [TestMethod]
        public void GestorClientes_LimpiarDireccion_SiHayEspacioDetrasDelSimboloDePrimeroLoQuitamos()
        {
            GestorClientes gestor = CrearGestorClientes();

            string respuesta = gestor.LimpiarDireccion(
                "C/ DE LA FLORIDA, 18 - PORTAL C, 2º 1",
                "C/ DE LA FLORIDA, 18, 28140",
                "28140");

            Assert.AreEqual("C/ FLORIDA, 18 - PORTAL C, 2º1", respuesta);
        }
        
        [TestMethod]
        public void GestorClientes_LimpiarDireccion_SiPoneSBarraNLoTratamosComoSinNumero()
        {
            GestorClientes gestor = CrearGestorClientes();

            string respuesta = gestor.LimpiarDireccion(
                "PL. ARATOCA, S/N",
                "Plaza Aratoca, 28033 Madrid, Spain",
                "28033");

            Assert.AreEqual("Pl. ARATOCA, S/N", respuesta);
        }

        [TestMethod]
        public void GestorClientes_LimpiarDireccion_SustituyeAbreviaturaEnMitad()
        {
            GestorClientes gestor = CrearGestorClientes();

            string respuesta = gestor.LimpiarDireccion(
                "alameda, 18 - Urbanización Nuestra Señora del Pilar",
                "Avenida de la alameda 18 local 8, 28140 Fuente el Saz de Jarama, Madrid, Spain",
                "28140");

            Assert.AreEqual("Av. ALAMEDA, 18 - Urb.Ntra.Sra.DEL PILAR", respuesta);
        }

        [TestMethod]
        public void GestorClientes_LimpiarDireccion_SustituyeAbreviaturaAlFinal()
        {
            GestorClientes gestor = CrearGestorClientes();

            string respuesta = gestor.LimpiarDireccion(
                "alameda, 18 - duplicado",
                "Avenida de la alameda 18 local 8, 28140 Fuente el Saz de Jarama, Madrid, Spain",
                "28140");

            Assert.AreEqual("Av. ALAMEDA, 18 - dup.", respuesta);
        }

        [TestMethod]
        public void GestorClientes_LimpiarDireccion_QuitaElDelAntesDeLaCalle()
        {
            GestorClientes gestor = CrearGestorClientes();

            string respuesta = gestor.LimpiarDireccion(
                "capitan fco. sanchez 1",
                "Calle del Capitán Francisco Sánchez, 1, 28100 Alcobendas, Madrid, España",
                "28100");

            Assert.AreEqual("C/ CAPITÁN FRANCISCO SÁNCHEZ, 1", respuesta);
        }

        //"15969 BRETAL, LA CORUÑA, ESPAÑA"

        [TestMethod]
        public void GestorClientes_LimpiarDireccion_SiGoogleDevuelveElCodigoPostalLoPonemosDeDireccion()
        {
            GestorClientes gestor = CrearGestorClientes();

            string respuesta = gestor.LimpiarDireccion(
                "C/ BRETAL, 195",
                "15969 BRETAL, LA CORUÑA, ESPAÑA",
                "15969");

            Assert.AreEqual("C/ BRETAL, 195", respuesta);
        }

        [TestMethod]
        public void GestorClientes_LimpiarDireccion_SiNoHayEspacioLoPonemos()
        {
            GestorClientes gestor = CrearGestorClientes();

            string respuesta = gestor.LimpiarDireccion(
                "reina5",
                "Calle de la Reina, 28004 Madrid, España",
                "28004");

            Assert.AreEqual("C/ REINA, 5", respuesta);
        }

        [TestMethod]
        public void GestorClientes_LimpiarTelefono_SeQuitanEspaciosEnBlanco()
        {
            GestorClientes gestor = CrearGestorClientes();

            string respuesta = gestor.LimpiarTelefono("925 337 754    618538006 AA+///12345-678. 9");

            Assert.AreEqual("925337754/618538006/123456789", respuesta);
        }

        [TestMethod]
        public void GestorClientes_ConstruirClienteCrear_LosDatosBasicosCoincidenConElCliente()
        {
            IServicioGestorClientes servicio = A.Fake<IServicioGestorClientes>();
            IServicioAgencias servicioAgencias = A.Fake<IServicioAgencias>();
            GestorClientes gestor = CrearGestorClientes(servicio, servicioAgencia);
            Cliente clienteDevuelto = new Cliente
            {
                Empresa = "1  ",
                Nº_Cliente = "1234    ",
                Contacto = "  0",
                CodPostal = "28001",
                Dirección = "Rue del percebe, 13      ",
                Estado = 54,
                CIF_NIF = "A78368255",
                Pais = "IT  ",
                Nombre = "ACME, S.A.      ",
                Población = "ALGETE    ",
                Provincia = "MADRID    ",
                Ruta = "AT ",
                Teléfono = "915311923/916281914     ",
                Vendedor = "CA ",
                ClientePrincipal = false
            };
            A.CallTo(() => servicio.BuscarCliente("1", "1234", "0")).Returns(clienteDevuelto);

            var clienteCrear = gestor.ConstruirClienteCrear("1", "1234", "0").Result;

            Assert.AreEqual(clienteCrear.Empresa, "1");
            Assert.AreEqual(clienteCrear.Cliente, "1234");
            Assert.AreEqual(clienteCrear.Contacto, "0");
            Assert.AreEqual(clienteCrear.CodigoPostal, "28001");
            Assert.AreEqual(clienteCrear.Direccion, "Rue del percebe, 13");
            Assert.AreEqual(clienteCrear.Estado, (short)54);
            Assert.AreEqual(clienteCrear.Nif, "A78368255");
            Assert.AreEqual("IT", clienteCrear.Pais, "NestoAPI#355: el país se mapea sin padding");
            Assert.AreEqual(clienteCrear.Nombre, "ACME, S.A.");
            Assert.AreEqual(clienteCrear.Poblacion, "ALGETE");
            Assert.AreEqual(clienteCrear.Provincia, "MADRID");
            Assert.AreEqual(clienteCrear.Ruta, "AT");
            Assert.AreEqual(clienteCrear.Telefono, "915311923/916281914");
            Assert.AreEqual(clienteCrear.VendedorEstetica, "CA");
            Assert.AreEqual(clienteCrear.EsContacto, true);
        }

        [TestMethod]
        public void GestorClientes_ConstruirClienteCrear_LosDatosDeLosVendedoresCuadran()
        {
            IServicioGestorClientes servicio = A.Fake<IServicioGestorClientes>();
            IServicioAgencias servicioAgencias = A.Fake<IServicioAgencias>();
            GestorClientes gestor = CrearGestorClientes(servicio, servicioAgencia);
            Cliente clienteDevuelto = new Cliente
            {
                Empresa = "1  ",
                Nº_Cliente = "1234    ",
                Contacto = "  0",
                Vendedor = "CA "
            };
            A.CallTo(() => servicio.BuscarCliente("1", "1234", "0")).Returns(clienteDevuelto);
            VendedorClienteGrupoProducto vendedorGrupo = new VendedorClienteGrupoProducto
            {
                Empresa = "1",
                Cliente = "1234",
                Contacto = "0",
                GrupoProducto = "PEL",
                Vendedor="NV"
            };
            A.CallTo(() => servicio.BuscarVendedorGrupo("1", "1234", "0", "PEL")).Returns(vendedorGrupo);

            var clienteCrear = gestor.ConstruirClienteCrear("1", "1234", "0").Result;

            Assert.AreEqual("CA", clienteCrear.VendedorEstetica);
            Assert.AreEqual("NV", clienteCrear.VendedorPeluqueria);
            Assert.IsTrue(clienteCrear.Estetica);
            Assert.IsFalse(clienteCrear.Peluqueria);
        }

        [TestMethod]
        public void GestorClientes_ConstruirClienteCrear_LosDatosDePagoCuadran()
        {
            IServicioGestorClientes servicio = A.Fake<IServicioGestorClientes>();
            IServicioAgencias servicioAgencias = A.Fake<IServicioAgencias>();
            GestorClientes gestor = CrearGestorClientes(servicio, servicioAgencia);
            Cliente clienteDevuelto = new Cliente
            {
                Empresa = "1  ",
                Nº_Cliente = "1234    ",
                Contacto = "  0",
                CCC = "1  "
            };
            A.CallTo(() => servicio.BuscarCliente("1", "1234", "0")).Returns(clienteDevuelto);

            CondPagoCliente condPagoCliente = new CondPagoCliente
            {
                Empresa = "1",
                Nº_Cliente = "1234",
                Contacto = "0",
                FormaPago = "RCB   ",
                PlazosPago = "1/30   "
            };
            A.CallTo(() => servicio.BuscarCondicionesPago("1", "1234", "0")).Returns(condPagoCliente);

            var clienteCrear = gestor.ConstruirClienteCrear("1", "1234", "0").Result;

            Assert.AreEqual("RCB", clienteCrear.FormaPago);
            Assert.AreEqual("1/30", clienteCrear.PlazosPago);
        }

        [TestMethod]
        public void GestorClientes_ConstruirClienteCrear_SinCondicionesDePago_NoFallaYLasDejaVacias()
        {
            // 28/09/26: el contacto 1668/1 no tiene fila en CondPagoClientes y la ficha daba un 500 (NRE).
            IServicioGestorClientes servicio = A.Fake<IServicioGestorClientes>();
            GestorClientes gestor = CrearGestorClientes(servicio, servicioAgencia);
            A.CallTo(() => servicio.BuscarCliente("1", "1668", "1")).Returns(new Cliente { Empresa = "1  ", Nº_Cliente = "1668", Contacto = "1  " });
            A.CallTo(() => servicio.BuscarCondicionesPago("1", "1668", "1")).Returns((CondPagoCliente)null);

            var clienteCrear = gestor.ConstruirClienteCrear("1", "1668", "1").Result;

            Assert.IsNull(clienteCrear.FormaPago);
            Assert.IsNull(clienteCrear.PlazosPago);
        }

        [TestMethod]
        public void GestorClientes_ConstruirClienteCrear_ElIbanCuadra()
        {
            IServicioGestorClientes servicio = A.Fake<IServicioGestorClientes>();
            IServicioAgencias servicioAgencias = A.Fake<IServicioAgencias>();
            GestorClientes gestor = CrearGestorClientes(servicio, servicioAgencia);
            Cliente clienteDevuelto = new Cliente
            {
                Empresa = "1  ",
                Nº_Cliente = "1234    ",
                Contacto = "  0",
                CCC = "1  "
            };
            A.CallTo(() => servicio.BuscarCliente("1", "1234", "0")).Returns(clienteDevuelto);

            CCC cccCliente = new CCC
            {
                Empresa = "1",
                Cliente = "1234",
                Contacto = "0",
                Número = "1  ",
                Pais = "ES",
                DC_IBAN = "12",
                Entidad = "3456",
                Oficina = "7890",
                DC = "**",
                Nº_Cuenta = "0123456789"
            };
            A.CallTo(() => servicio.BuscarCCC("1", "1234", "0", "1  ")).Returns(cccCliente);

            var clienteCrear = gestor.ConstruirClienteCrear("1", "1234", "0").Result;

            Assert.AreEqual("ES1234567890**0123456789", clienteCrear.Iban);
        }

        [TestMethod]
        public void GestorClientes_ConstruirClienteCrear_LasPersonasDeContactoSeCrean()
        {
            IServicioGestorClientes servicio = A.Fake<IServicioGestorClientes>();
            IServicioAgencias servicioAgencias = A.Fake<IServicioAgencias>();
            GestorClientes gestor = CrearGestorClientes(servicio, servicioAgencia);
            Cliente clienteDevuelto = new Cliente
            {
                Empresa = "1  ",
                Nº_Cliente = "1234    ",
                Contacto = "  0",
                CCC = "1  "
            };
            A.CallTo(() => servicio.BuscarCliente("1", "1234", "0")).Returns(clienteDevuelto);

            List<PersonaContactoCliente> personas = new List<PersonaContactoCliente>
            {
                new PersonaContactoCliente
                {
                    Nombre = "Carlos     ",
                    CorreoElectrónico = "carlos@yo.com     "
                },
                new PersonaContactoCliente
                {
                    Nombre = "Adrián          ",
                    CorreoElectrónico = "adrian@yo.com         "
                }
            };
            A.CallTo(() => servicio.BuscarPersonasContacto("1", "1234", "0")).Returns(personas);

            var clienteCrear = gestor.ConstruirClienteCrear("1", "1234", "0").Result;

            Assert.AreEqual("Carlos", clienteCrear.PersonasContacto.First().Nombre);
            Assert.AreEqual("carlos@yo.com", clienteCrear.PersonasContacto.First().CorreoElectronico);
            Assert.AreEqual("Adrián", clienteCrear.PersonasContacto.Last().Nombre);
            Assert.AreEqual("adrian@yo.com", clienteCrear.PersonasContacto.Last().CorreoElectronico);
        }

        // Nesto#340 (1C.8, slice 4): el DTO lleva Cargo (para CorreoCliente: 26 = agencia) y los
        // campos que pinta el grid de la ficha comercial (descripción del cargo, boletín, saludo,
        // estado, comentarios).
        [TestMethod]
        public void GestorClientes_LeerPersonasContacto_MapeaCargoYDescripcion()
        {
            IServicioGestorClientes servicio = A.Fake<IServicioGestorClientes>();
            GestorClientes gestor = CrearGestorClientes(servicio);
            List<PersonaContactoCliente> personas = new List<PersonaContactoCliente>
            {
                new PersonaContactoCliente
                {
                    Número = "2",
                    Nombre = "Carlos     ",
                    CorreoElectrónico = "carlos@yo.com     ",
                    Cargo = 26,
                    Comentarios = "Avisar antes  ",
                    EnviarBoletin = true,
                    Saludo = "Sr.  ",
                    Estado = 1
                },
                new PersonaContactoCliente
                {
                    Número = "3",
                    Nombre = "Adrián",
                    CorreoElectrónico = "adrian@yo.com",
                    Cargo = 22
                }
            };
            A.CallTo(() => servicio.BuscarPersonasContacto("1", "1234", "0")).Returns(personas);
            A.CallTo(() => servicio.LeerDescripcionesCargos()).Returns(new Dictionary<short, string>
            {
                { 26, "Agencia" },
                { 22, "Factura por correo" }
            });

            var resultado = gestor.LeerPersonasContacto("1", "1234", "0").Result;

            var primera = resultado.First();
            Assert.AreEqual(2, primera.Numero);
            Assert.AreEqual((short)26, primera.Cargo);
            Assert.AreEqual("Agencia", primera.CargoDescripcion);
            Assert.AreEqual("Avisar antes", primera.Comentarios);
            Assert.IsTrue(primera.EnviarBoletin);
            Assert.AreEqual("Sr.", primera.Saludo);
            Assert.AreEqual((short)1, primera.Estado);
            Assert.IsFalse(primera.FacturacionElectronica);
            var segunda = resultado.Last();
            Assert.AreEqual((short)22, segunda.Cargo);
            Assert.AreEqual("Factura por correo", segunda.CargoDescripcion);
            Assert.IsTrue(segunda.FacturacionElectronica);
        }

        [TestMethod]
        public void GestorClientes_LeerPersonasContacto_SinPersonasNoLeeLosCargos()
        {
            IServicioGestorClientes servicio = A.Fake<IServicioGestorClientes>();
            GestorClientes gestor = CrearGestorClientes(servicio);
            A.CallTo(() => servicio.BuscarPersonasContacto("1", "1234", "0")).Returns(new List<PersonaContactoCliente>());

            var resultado = gestor.LeerPersonasContacto("1", "1234", "0").Result;

            Assert.AreEqual(0, resultado.Count);
            A.CallTo(() => servicio.LeerDescripcionesCargos()).MustNotHaveHappened();
        }

        [TestMethod]
        public void GestorClientes_PrepararClienteModificar_SiHayUnaPersonaDeContactoNuevaSeCrea() 
        {
            IServicioGestorClientes servicio = A.Fake<IServicioGestorClientes>();
            IServicioAgencias servicioAgencias = A.Fake<IServicioAgencias>();
            GestorClientes gestor = CrearGestorClientes(servicio, servicioAgencia);
            ICollection<PersonaContactoDTO> personasContactoNuevas = new List<PersonaContactoDTO>
            {
                new PersonaContactoDTO
                {
                    Numero = 2,
                    Nombre = "Carlos",
                    CorreoElectronico = ""
                },
                new PersonaContactoDTO
                {
                    Nombre = "Adrián",
                    CorreoElectronico = ""
                }
            };
            ClienteCrear clienteCrear = A.Fake<ClienteCrear>();
            clienteCrear.PersonasContacto = personasContactoNuevas;
            Cliente clienteExistente = A.Fake<Cliente>();
            clienteExistente.Nombre = "Cliente existente";
            clienteExistente.PersonasContactoClientes = new List<PersonaContactoCliente>
            {
                new PersonaContactoCliente
                {
                    Número = "2  ",
                    Nombre = "Carlos",
                    CorreoElectrónico = ""
                }
            };
            A.CallTo(() => servicio.BuscarCliente(A<NVEntities>.Ignored, A<string>.Ignored, A<string>.Ignored, A<string>.Ignored)).Returns(clienteExistente);
            NVEntities db = A.Fake<NVEntities>();

            Cliente clienteNuevo = gestor.PrepararClienteModificar(clienteCrear, db).Result;

            Assert.AreEqual(2, clienteNuevo.PersonasContactoClientes.Count);
        }

        [TestMethod]
        public async Task GestorClientes_PrepararClienteModificar_FichaPrincipalSinNombre_400_CasoCV2600877()
        {
            // Factura CV2600877 (21/12/26): la ficha principal da el nombre fiscal de las facturas; no se deja guardar vacía.
            IServicioGestorClientes servicio = A.Fake<IServicioGestorClientes>();
            GestorClientes gestor = CrearGestorClientes(servicio, servicioAgencia);
            ClienteCrear clienteCrear = new ClienteCrear { Empresa = "1", Cliente = "17159", Contacto = "0", Nombre = "  ", Nif = "44148510X" };
            Cliente clienteExistente = new Cliente { Empresa = "1", Nº_Cliente = "17159", Contacto = "0  ", ClientePrincipal = true, Nombre = "CENTRO" };
            A.CallTo(() => servicio.BuscarCliente(A<NVEntities>.Ignored, A<string>.Ignored, A<string>.Ignored, A<string>.Ignored)).Returns(clienteExistente);

            var ex = await Assert.ThrowsExceptionAsync<System.ComponentModel.DataAnnotations.ValidationException>(
                () => gestor.PrepararClienteModificar(clienteCrear, A.Fake<NVEntities>()));

            StringAssert.Contains(ex.Message, "ficha principal del cliente 17159");
            Assert.AreEqual("CENTRO", clienteExistente.Nombre, "no se toca la ficha");
        }

        [TestMethod]
        public void GestorClientes_PrepararClienteModificar_SiCambiaUnaPersonaDeContactoSeModificaEnElCliente()
        {
            IServicioGestorClientes servicio = A.Fake<IServicioGestorClientes>();
            IServicioAgencias servicioAgencias = A.Fake<IServicioAgencias>();
            GestorClientes gestor = CrearGestorClientes(servicio, servicioAgencia);
            ICollection<PersonaContactoDTO> personasContactoNuevas = new List<PersonaContactoDTO>
            {
                new PersonaContactoDTO
                {
                    Numero = 2,
                    Nombre = "Carlos",
                    CorreoElectronico = "carlosadrian@nuevavision.es"
                },
                new PersonaContactoDTO
                {
                    Numero = 3,
                    Nombre = "Adrián",
                    CorreoElectronico = ""
                }
            };
            ClienteCrear clienteCrear = A.Fake<ClienteCrear>();
            clienteCrear.PersonasContacto = personasContactoNuevas;
            Cliente clienteExistente = A.Fake<Cliente>();
            clienteExistente.Nombre = "Cliente existente";
            clienteExistente.CodPostal = "28119";
            clienteExistente.PersonasContactoClientes = new List<PersonaContactoCliente>
            {
                new PersonaContactoCliente
                {
                    Número = "2  ",
                    Nombre = "Carlos",
                    CorreoElectrónico = ""
                },
                new PersonaContactoCliente
                {
                    Número = "3  ",
                    Nombre = "Martínez",
                    CorreoElectrónico = ""
                },
            };
            A.CallTo(() => servicio.BuscarCliente(A<NVEntities>.Ignored, A<string>.Ignored, A<string>.Ignored, A<string>.Ignored)).Returns(clienteExistente);
            NVEntities db = A.Fake<NVEntities>();

            Cliente clienteNuevo = gestor.PrepararClienteModificar(clienteCrear, db).Result;

            Assert.AreEqual(2, clienteNuevo.PersonasContactoClientes.Count);
            Assert.AreEqual("Carlos", clienteNuevo.PersonasContactoClientes.Single(p=>p.Número.Trim() == "2").Nombre);
            Assert.AreEqual("carlosadrian@nuevavision.es", clienteNuevo.PersonasContactoClientes.Single(p => p.Número.Trim() == "2").CorreoElectrónico);
            Assert.AreEqual("Adrián", clienteNuevo.PersonasContactoClientes.Single(p => p.Número.Trim() == "3").Nombre);
            Assert.AreEqual("", clienteNuevo.PersonasContactoClientes.Single(p => p.Número.Trim() == "3").CorreoElectrónico);
        }

        [TestMethod]
        public void GestorClientes_PrepararClienteModificar_SiSeBorraUnaPersonaDeContactoSeQuitaDelCliente()
        {
            IServicioGestorClientes servicio = A.Fake<IServicioGestorClientes>();
            IServicioAgencias servicioAgencias = A.Fake<IServicioAgencias>();
            GestorClientes gestor = CrearGestorClientes(servicio, servicioAgencia);
            ICollection<PersonaContactoDTO> personasContactoNuevas = new List<PersonaContactoDTO>
            {
                new PersonaContactoDTO
                {
                    Numero = 2,
                    Nombre = "Carlos",
                    CorreoElectronico = "carlosadrian@nuevavision.es"
                }
            };
            ClienteCrear clienteCrear = A.Fake<ClienteCrear>();
            clienteCrear.PersonasContacto = personasContactoNuevas;
            Cliente clienteExistente = A.Fake<Cliente>();
            clienteExistente.Nombre = "Cliente existente";
            clienteExistente.PersonasContactoClientes = new List<PersonaContactoCliente>
            {
                new PersonaContactoCliente
                {
                    Número = "2  ",
                    Nombre = "Carlos",
                    CorreoElectrónico = ""
                },
                new PersonaContactoCliente
                {
                    Número = "3  ",
                    Nombre = "Martínez",
                    CorreoElectrónico = ""
                },
            };
            A.CallTo(() => servicio.BuscarCliente(A<NVEntities>.Ignored, A<string>.Ignored, A<string>.Ignored, A<string>.Ignored)).Returns(clienteExistente);
            NVEntities db = A.Fake<NVEntities>();

            Cliente clienteNuevo = gestor.PrepararClienteModificar(clienteCrear, db).Result;

            Assert.AreEqual(1, clienteNuevo.PersonasContactoClientes.Count);
            Assert.AreEqual("Carlos", clienteNuevo.PersonasContactoClientes.Single(p => p.Número.Trim() == "2").Nombre);
            Assert.AreEqual("carlosadrian@nuevavision.es", clienteNuevo.PersonasContactoClientes.Single(p => p.Número.Trim() == "2").CorreoElectrónico);
        }

        [TestMethod]
        public void GestorClientes_PrepararClienteModificar_SiElClienteEsEstado5PeroTieneNifSePasaAEstado0()
        {
            IServicioGestorClientes servicio = A.Fake<IServicioGestorClientes>();
            IServicioAgencias servicioAgencias = A.Fake<IServicioAgencias>();
            GestorClientes gestor = CrearGestorClientes(servicio, servicioAgencia);
            ClienteCrear clienteCrear = A.Fake<ClienteCrear>();
            clienteCrear.Nif = "1234A";
            Cliente clienteExistente = A.Fake<Cliente>();
            clienteExistente.Nombre = "Cliente existente";
            clienteExistente.Estado = Constantes.Clientes.Estados.PRIMERA_VISITA;
            clienteExistente.CIF_NIF = "1234A"; // no debería ser estado 5, pero en la práctica ocurre
            A.CallTo(() => servicio.BuscarCliente(A<NVEntities>.Ignored, A<string>.Ignored, A<string>.Ignored, A<string>.Ignored)).Returns(clienteExistente);
            NVEntities db = A.Fake<NVEntities>();

            Cliente clienteNuevo = gestor.PrepararClienteModificar(clienteCrear, db).Result;

            Assert.AreEqual(Constantes.Clientes.Estados.VISITA_PRESENCIAL, clienteNuevo.Estado);
        }

        // NestoAPI#355: país en el alta y la modificación de cliente

        [TestMethod]
        public void GestorClientes_PrepararClienteCrear_SinPais_PorDefectoES()
        {
            IServicioGestorClientes servicio = A.Fake<IServicioGestorClientes>();
            A.CallTo(() => servicio.CalcularSiguienteContacto(A<string>.Ignored, A<string>.Ignored)).Returns("0");
            A.CallTo(() => servicio.VendedoresTelefonicos()).Returns(new List<string>());
            GestorClientes gestor = CrearGestorClientes(servicio, servicioAgencia);
            ClienteCrear clienteCrear = new ClienteCrear
            {
                Cliente = "1234",
                Nif = "A78368255",
                Nombre = "ACME",
                PersonasContacto = new List<PersonaContactoDTO>()
            };
            NVEntities db = A.Fake<NVEntities>();

            Cliente clienteNuevo = gestor.PrepararClienteCrear(clienteCrear, db).Result;

            Assert.AreEqual("ES", clienteNuevo.Pais, "Sin país indicado, el cliente nace como ES");
        }

        [TestMethod]
        public void GestorClientes_PrepararClienteCrear_ConPais_LoGuardaEnMayusculas()
        {
            IServicioGestorClientes servicio = A.Fake<IServicioGestorClientes>();
            A.CallTo(() => servicio.CalcularSiguienteContacto(A<string>.Ignored, A<string>.Ignored)).Returns("0");
            A.CallTo(() => servicio.VendedoresTelefonicos()).Returns(new List<string>());
            GestorClientes gestor = CrearGestorClientes(servicio, servicioAgencia);
            ClienteCrear clienteCrear = new ClienteCrear
            {
                Cliente = "1234",
                Nif = "IT0280027",
                Pais = "it",
                Nombre = "RPF SRL",
                PersonasContacto = new List<PersonaContactoDTO>()
            };
            NVEntities db = A.Fake<NVEntities>();

            Cliente clienteNuevo = gestor.PrepararClienteCrear(clienteCrear, db).Result;

            Assert.AreEqual("IT", clienteNuevo.Pais);
        }

        [TestMethod]
        public void GestorClientes_PrepararClienteModificar_SinPais_NoPisaElPaisExistente()
        {
            IServicioGestorClientes servicio = A.Fake<IServicioGestorClientes>();
            GestorClientes gestor = CrearGestorClientes(servicio, servicioAgencia);
            ClienteCrear clienteCrear = A.Fake<ClienteCrear>();
            clienteCrear.Pais = null; // el llamante (ficha comercial) aún no envía país
            Cliente clienteExistente = A.Fake<Cliente>();
            clienteExistente.Pais = "PT";
            A.CallTo(() => servicio.BuscarCliente(A<NVEntities>.Ignored, A<string>.Ignored, A<string>.Ignored, A<string>.Ignored)).Returns(clienteExistente);
            NVEntities db = A.Fake<NVEntities>();

            Cliente clienteNuevo = gestor.PrepararClienteModificar(clienteCrear, db).Result;

            Assert.AreEqual("PT", clienteNuevo.Pais, "Sin país en el DTO no se blanquea el que ya tiene el cliente");
        }

        [TestMethod]
        public void GestorClientes_PrepararClienteModificar_ConPais_LoActualiza()
        {
            IServicioGestorClientes servicio = A.Fake<IServicioGestorClientes>();
            GestorClientes gestor = CrearGestorClientes(servicio, servicioAgencia);
            ClienteCrear clienteCrear = A.Fake<ClienteCrear>();
            clienteCrear.Pais = "fr";
            Cliente clienteExistente = A.Fake<Cliente>();
            clienteExistente.Pais = "ES";
            A.CallTo(() => servicio.BuscarCliente(A<NVEntities>.Ignored, A<string>.Ignored, A<string>.Ignored, A<string>.Ignored)).Returns(clienteExistente);
            NVEntities db = A.Fake<NVEntities>();

            Cliente clienteNuevo = gestor.PrepararClienteModificar(clienteCrear, db).Result;

            Assert.AreEqual("FR", clienteNuevo.Pais);
        }

        // NestoAPI#376: el CP de un cliente extranjero no está en CódigosPostales y el INSERT
        // de Clientes rompía con FK_Clientes_CódigosPostales

        [TestMethod]
        public void GestorClientes_PrepararClienteCrear_PaisExtranjeroConCpNuevo_DaDeAltaElCodigoPostal()
        {
            IServicioGestorClientes servicio = A.Fake<IServicioGestorClientes>();
            A.CallTo(() => servicio.CalcularSiguienteContacto(A<string>.Ignored, A<string>.Ignored)).Returns("0");
            A.CallTo(() => servicio.VendedoresTelefonicos()).Returns(new List<string>());
            A.CallTo(() => servicio.BuscarCodigoPostal(A<string>.Ignored, A<string>.Ignored)).Returns(Task.FromResult<CodigoPostal>(null));
            GestorClientes gestor = CrearGestorClientes(servicio, servicioAgencia);
            ClienteCrear clienteCrear = new ClienteCrear
            {
                Cliente = "38950",
                Nif = "516169467",
                Nombre = "COSMAKE, LDA",
                Pais = "PT",
                CodigoPostal = "4445-294",
                Poblacion = "ERMESINDE",
                PersonasContacto = new List<PersonaContactoDTO>()
            };
            NVEntities db = A.Fake<NVEntities>();

            Cliente clienteNuevo = gestor.PrepararClienteCrear(clienteCrear, db).Result;

            Assert.IsNotNull(clienteNuevo.CódigosPostales, "El CP extranjero debe darse de alta al vuelo para que no rompa la FK");
            Assert.AreEqual("4445-294", clienteNuevo.CódigosPostales.Número);
            Assert.AreEqual("ERMESINDE", clienteNuevo.CódigosPostales.Descripción);
            Assert.AreEqual(Constantes.Clientes.RUTA_CLIENTES_EXTRANJEROS, clienteNuevo.CódigosPostales.Ruta);
            Assert.AreEqual("PT", clienteNuevo.CódigosPostales.Pais, "#378: el CP extranjero nace con su país");
            A.CallTo(() => db.CodigosPostales.Add(A<CodigoPostal>.That.Matches(c => c.Número == "4445-294"))).MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public void GestorClientes_PrepararClienteCrear_CpExtranjeroSinPoblacion_NoRellenaConElCodigoDePais()
        {
            // NestoAPI#409 (caso real 26/08/26): un alta italiana sin poblacion creaba el CP 18038
            // con Descripcion="IT" y Provincia="IT". Ese placeholder parecia un dato bueno en el
            // informe de CPs nuevos y podia acabar como Poblacion de la ficha del cliente.
            IServicioGestorClientes servicio = A.Fake<IServicioGestorClientes>();
            A.CallTo(() => servicio.CalcularSiguienteContacto(A<string>.Ignored, A<string>.Ignored)).Returns("0");
            A.CallTo(() => servicio.VendedoresTelefonicos()).Returns(new List<string>());
            A.CallTo(() => servicio.BuscarCodigoPostal(A<string>.Ignored, A<string>.Ignored)).Returns(Task.FromResult<CodigoPostal>(null));
            GestorClientes gestor = CrearGestorClientes(servicio, servicioAgencia);
            ClienteCrear clienteCrear = new ClienteCrear
            {
                Cliente = "41866",
                Nombre = "VENZON DANIA",
                Pais = "IT",
                CodigoPostal = "18038",
                PersonasContacto = new List<PersonaContactoDTO>()
            };
            NVEntities db = A.Fake<NVEntities>();

            Cliente clienteNuevo = gestor.PrepararClienteCrear(clienteCrear, db).Result;

            Assert.IsNull(clienteNuevo.CódigosPostales.Descripción, "Sin poblacion, la descripcion queda en blanco (pendiente de completar), no el pais");
            Assert.AreEqual(string.Empty, clienteNuevo.CódigosPostales.Provincia, "Sin provincia, en blanco: nunca el codigo de pais");
            Assert.AreEqual("IT", clienteNuevo.CódigosPostales.Pais, "El pais va en SU columna");
        }

        [TestMethod]
        public void GestorClientes_PrepararClienteCrear_CpExtranjeroConPlaceholderAntiguo_LoCompletaConLaPoblacionDelAlta()
        {
            // NestoAPI#409: los CPs creados por altas antiguas con el placeholder ("IT"/"IT") se
            // autocompletan en cuanto llega una direccion que si trae los datos.
            IServicioGestorClientes servicio = A.Fake<IServicioGestorClientes>();
            A.CallTo(() => servicio.CalcularSiguienteContacto(A<string>.Ignored, A<string>.Ignored)).Returns("0");
            A.CallTo(() => servicio.VendedoresTelefonicos()).Returns(new List<string>());
            CodigoPostal cpExistente = new CodigoPostal { Empresa = "1", Número = "18038", Descripción = "IT", Provincia = "IT", Ruta = "00", Pais = "IT" };
            A.CallTo(() => servicio.BuscarCodigoPostal(A<string>.Ignored, "18038")).Returns(cpExistente);
            GestorClientes gestor = CrearGestorClientes(servicio, servicioAgencia);
            ClienteCrear clienteCrear = new ClienteCrear
            {
                Cliente = "41866",
                Nombre = "VENZON DANIA",
                Pais = "IT",
                CodigoPostal = "18038",
                Poblacion = "Sanremo",
                Provincia = "Imperia",
                PersonasContacto = new List<PersonaContactoDTO>()
            };
            NVEntities db = A.Fake<NVEntities>();

            _ = gestor.PrepararClienteCrear(clienteCrear, db).Result;

            Assert.AreEqual("SANREMO", cpExistente.Descripción);
            Assert.AreEqual("IMPERIA", cpExistente.Provincia);
        }

        [TestMethod]
        public void GestorClientes_PrepararClienteCrear_CpEspanolEnColisionSinDescripcion_NoLeEscribePoblacionExtranjera()
        {
            // NestoAPI#409 + #378: en una colision Empresa+Numero (CP frances contra CP espanol,
            // como el 13210), la fila espanola no debe recibir la poblacion extranjera aunque
            // tenga los textos vacios.
            IServicioGestorClientes servicio = A.Fake<IServicioGestorClientes>();
            A.CallTo(() => servicio.CalcularSiguienteContacto(A<string>.Ignored, A<string>.Ignored)).Returns("0");
            A.CallTo(() => servicio.VendedoresTelefonicos()).Returns(new List<string>());
            CodigoPostal cpExistente = new CodigoPostal { Empresa = "1", Número = "13210", Descripción = null, Provincia = "", Ruta = "20", Pais = "ES" };
            A.CallTo(() => servicio.BuscarCodigoPostal(A<string>.Ignored, "13210")).Returns(cpExistente);
            GestorClientes gestor = CrearGestorClientes(servicio, servicioAgencia);
            ClienteCrear clienteCrear = new ClienteCrear
            {
                Cliente = "1234",
                Nombre = "CLIENTE FRANCES",
                Pais = "FR",
                CodigoPostal = "13210",
                Poblacion = "Saint-Rémy-de-Provence",
                PersonasContacto = new List<PersonaContactoDTO>()
            };
            NVEntities db = A.Fake<NVEntities>();

            _ = gestor.PrepararClienteCrear(clienteCrear, db).Result;

            Assert.IsNull(cpExistente.Descripción, "La fila es del CP espanol: no se le escribe la poblacion francesa");
        }

        [TestMethod]
        public void GestorClientes_PrepararClienteModificar_CpExtranjeroNuevoSinTextos_ElClienteConservaLaPoblacionDelDto()
        {
            // NestoAPI#409: al cambiar el CP de un cliente extranjero, el cliente heredaba los
            // textos del CP (antes, el placeholder "IT"; en una colision con un CP espanol de
            // textos vacios, un blanco) perdiendo lo tecleado. Manda la poblacion del DTO.
            IServicioGestorClientes servicio = A.Fake<IServicioGestorClientes>();
            CodigoPostal cpColision = new CodigoPostal { Empresa = "1", Número = "18038", Descripción = null, Provincia = "", Ruta = "20", Pais = "ES" };
            A.CallTo(() => servicio.BuscarCodigoPostal(A<string>.Ignored, "18038")).Returns(cpColision);
            Cliente clienteExistente = A.Fake<Cliente>();
            clienteExistente.Pais = "IT";
            clienteExistente.CodPostal = "00000";
            clienteExistente.Vendedore = A.Fake<Vendedor>();
            A.CallTo(() => servicio.BuscarCliente(A<NVEntities>.Ignored, A<string>.Ignored, A<string>.Ignored, A<string>.Ignored)).Returns(clienteExistente);
            GestorClientes gestor = CrearGestorClientes(servicio, servicioAgencia);
            ClienteCrear clienteModificar = new ClienteCrear
            {
                Cliente = "41866",
                Nombre = "VENZON DANIA",
                Pais = "IT",
                CodigoPostal = "18038",
                Poblacion = "Sanremo",
                Provincia = "Imperia",
                PlazosPago = "CONTADO",
                FormaPago = "EFC",
                PersonasContacto = new List<PersonaContactoDTO>()
            };
            NVEntities db = A.Fake<NVEntities>();

            Cliente clienteNuevo = gestor.PrepararClienteModificar(clienteModificar, db).Result;

            Assert.AreEqual("SANREMO", clienteNuevo.Población, "Manda la poblacion del DTO, no el blanco del CP recien creado");
            Assert.AreEqual("IMPERIA", clienteNuevo.Provincia);
        }

        [TestMethod]
        public void GestorClientes_PrepararClienteCrear_PaisExtranjeroConCpYaExistente_NoLoDuplica()
        {
            IServicioGestorClientes servicio = A.Fake<IServicioGestorClientes>();
            A.CallTo(() => servicio.CalcularSiguienteContacto(A<string>.Ignored, A<string>.Ignored)).Returns("0");
            A.CallTo(() => servicio.VendedoresTelefonicos()).Returns(new List<string>());
            CodigoPostal cpExistente = new CodigoPostal { Empresa = "1", Número = "1000-103", Descripción = "LISBOA", Ruta = "00" };
            A.CallTo(() => servicio.BuscarCodigoPostal(A<string>.Ignored, "1000-103")).Returns(cpExistente);
            GestorClientes gestor = CrearGestorClientes(servicio, servicioAgencia);
            ClienteCrear clienteCrear = new ClienteCrear
            {
                Cliente = "1234",
                Nombre = "LISBOA LDA",
                Pais = "PT",
                CodigoPostal = "1000-103",
                PersonasContacto = new List<PersonaContactoDTO>()
            };
            NVEntities db = A.Fake<NVEntities>();

            Cliente clienteNuevo = gestor.PrepararClienteCrear(clienteCrear, db).Result;

            // NestoAPI#403: un CP que YA existe no se cuelga de la navegacion (basta el FK escalar);
            // colgarlo hacia que EF propagase su Empresa con padding y rompiese el fixup posterior.
            Assert.IsNull(clienteNuevo.CódigosPostales, "El CP existente no se cuelga de la navegacion");
            Assert.AreEqual("1000-103", clienteNuevo.CodPostal, "El FK escalar es lo que enlaza");
            A.CallTo(() => db.CodigosPostales.Add(A<CodigoPostal>.Ignored)).MustNotHaveHappened();
        }

        [TestMethod]
        public void GestorClientes_PrepararClienteCrear_CpConBlancoInicial_EncuentraElExistenteYNoLoDuplica()
        {
            // ELMAH 10/08/26: un alta extranjera con el CP precedido de un blanco invisible
            // (NBSP de un autocompletado) no encontraba el CP existente (SQL ignora blancos
            // finales pero no iniciales) y el INSERT, que sí hacía Trim, reventaba con
            // PK_CódigosPostales duplicada (CAP 16145 de Génova vs CP 16145 de Cuenca).
            IServicioGestorClientes servicio = A.Fake<IServicioGestorClientes>();
            A.CallTo(() => servicio.CalcularSiguienteContacto(A<string>.Ignored, A<string>.Ignored)).Returns("0");
            A.CallTo(() => servicio.VendedoresTelefonicos()).Returns(new List<string>());
            CodigoPostal cpExistente = new CodigoPostal { Empresa = "1", Número = "16145", Descripción = "PAJARES", Ruta = "00", Pais = "ES" };
            A.CallTo(() => servicio.BuscarCodigoPostal(A<string>.Ignored, A<string>.Ignored)).Returns(Task.FromResult<CodigoPostal>(null));
            A.CallTo(() => servicio.BuscarCodigoPostal(A<string>.Ignored, "16145")).Returns(cpExistente);
            GestorClientes gestor = CrearGestorClientes(servicio, servicioAgencia);
            ClienteCrear clienteCrear = new ClienteCrear
            {
                Cliente = "1234",
                Nombre = "GENOVA SRL",
                Pais = "IT",
                CodigoPostal = " 16145",
                PersonasContacto = new List<PersonaContactoDTO>()
            };
            NVEntities db = A.Fake<NVEntities>();

            Cliente clienteNuevo = gestor.PrepararClienteCrear(clienteCrear, db).Result;

            Assert.IsNull(clienteNuevo.CódigosPostales, "#403: el CP existente no se cuelga de la navegacion");
            Assert.AreEqual("16145", clienteNuevo.CodPostal, "La busqueda debe hacerse con el CP normalizado y guardarse sin blancos");
            A.CallTo(() => db.CodigosPostales.Add(A<CodigoPostal>.Ignored)).MustNotHaveHappened();
        }

        [TestMethod]
        public void GestorClientes_PrepararClienteCrear_CpExistente_LoAdjuntaAlContextoParaQueEfNoLoInserte()
        {
            // NestoAPI#403 (caso real: Enrique, 24/08/26, cliente frances con CP 13210, que ya
            // existe como Villarta de San Juan, Ciudad Real).
            //
            // BuscarCodigoPostal abre su PROPIO DbContext y lo cierra, asi que el CP que devuelve
            // viene DESCONECTADO. Al colgarlo de cliente.CodigosPostales y hacer
            // db.Clientes.Add(cliente), EF trae al contexto todo el grafo alcanzable que no este
            // ya siendo seguido y lo marca como Added -> INSERT -> PK_CodigosPostales duplicada.
            //
            // OJO con el test anterior a este fix: comprobaba que NO se llamara a
            // db.CodigosPostales.Add, y era cierto. El INSERT no lo pedia Add, lo decidia EF al
            // recorrer el grafo. Por eso hace falta comprobar explicitamente el Attach.
            IServicioGestorClientes servicio = A.Fake<IServicioGestorClientes>();
            A.CallTo(() => servicio.CalcularSiguienteContacto(A<string>.Ignored, A<string>.Ignored)).Returns("0");
            A.CallTo(() => servicio.VendedoresTelefonicos()).Returns(new List<string>());
            CodigoPostal cpExistente = new CodigoPostal
            {
                Empresa = "1",
                Número = "13210",
                Descripción = "VILLARTA DE SAN JUAN",
                Provincia = "CIUDAD REAL",
                Ruta = "00",
                Pais = "ES"
            };
            A.CallTo(() => servicio.BuscarCodigoPostal(A<string>.Ignored, "13210")).Returns(cpExistente);
            GestorClientes gestor = CrearGestorClientes(servicio, servicioAgencia);
            ClienteCrear clienteCrear = new ClienteCrear
            {
                Cliente = "1234",
                Nombre = "CLIENTE FRANCES",
                Pais = "FR",
                CodigoPostal = "13210",
                Poblacion = "MARSELLA",
                PersonasContacto = new List<PersonaContactoDTO>()
            };
            NVEntities db = A.Fake<NVEntities>();

            Cliente clienteNuevo = gestor.PrepararClienteCrear(clienteCrear, db).Result;

            A.CallTo(() => db.CodigosPostales.Attach(cpExistente)).MustHaveHappenedOnceExactly();
            A.CallTo(() => db.CodigosPostales.Add(A<CodigoPostal>.Ignored)).MustNotHaveHappened();
            Assert.AreEqual("MARSELLA", clienteNuevo.Población,
                "La poblacion del cliente es la SUYA, no la del CP compartido");
            // NestoAPI#403 (segunda parte): tampoco se cuelga de la navegacion. Ver el test
            // ...ElCpExistenteNoSeCuelgaDeLaNavegacion para el porque.
            Assert.IsNull(clienteNuevo.CódigosPostales);
        }

        [TestMethod]
        public void GestorClientes_PrepararClienteCrear_CpExistente_ElClienteYSusHijosCompartenLaMismaEmpresa()
        {
            // NestoAPI#403 (segundo fallo, 24/08/26 tras desplegar el primero): al colgar de la
            // navegacion un CP traido de OTRO contexto, EF propaga los valores de clave del
            // principal al dependiente. Ese CP viene de la BD con el padding de char(3) ("1  "),
            // asi que cliente.Empresa pasaba de "1" a "1  " DESPUES de que CondPagoCliente hubiera
            // copiado el "1". La fila entraba bien en la BD pero el fixup posterior de EF fallaba
            // con "A referential integrity constraint violation occurred", y Enrique veia un error
            // en un alta que SI se habia hecho (cliente 41864).
            IServicioGestorClientes servicio = A.Fake<IServicioGestorClientes>();
            A.CallTo(() => servicio.CalcularSiguienteContacto(A<string>.Ignored, A<string>.Ignored)).Returns("0");
            A.CallTo(() => servicio.VendedoresTelefonicos()).Returns(new List<string>());
            // El CP viene de la BD CON el padding de char(3), como en produccion.
            CodigoPostal cpExistente = new CodigoPostal
            {
                Empresa = "1  ",
                Número = "13210          ",
                Descripción = "VILLARTA DE SAN JUAN",
                Ruta = "00",
                Pais = "ES"
            };
            A.CallTo(() => servicio.BuscarCodigoPostal(A<string>.Ignored, "13210")).Returns(cpExistente);
            GestorClientes gestor = CrearGestorClientes(servicio, servicioAgencia);
            ClienteCrear clienteCrear = new ClienteCrear
            {
                Cliente = "41864",
                Empresa = "1",
                Nombre = "DOCTEUR GHALI OTHMAN",
                Pais = "FR",
                CodigoPostal = "13210",
                Poblacion = "SAINT-REMY-DE-PROVENCE",
                PersonasContacto = new List<PersonaContactoDTO>()
            };
            NVEntities db = A.Fake<NVEntities>();

            Cliente clienteNuevo = gestor.PrepararClienteCrear(clienteCrear, db).Result;

            CondPagoCliente condPago = clienteNuevo.CondPagoClientes.Single();
            Assert.AreEqual(clienteNuevo.Empresa, condPago.Empresa,
                "Si el cliente y sus hijos no comparten Empresa, EF lanza al hacer el fixup DESPUES de guardar");
            Assert.AreEqual("1", clienteNuevo.Empresa, "No debe heredar el padding de la fila de CodigosPostales");
        }

        [TestMethod]
        public void GestorClientes_AdjuntarCodigoPostalExistente_SiElContextoYaLoSigue_NoLanza()
        {
            // Attach lanza InvalidOperationException si el contexto ya sigue otra instancia con la
            // misma clave. Ese caso no es un problema (lo que importa, que EF no lo inserte, ya se
            // cumple), asi que no puede tumbar el alta del cliente.
            NVEntities db = A.Fake<NVEntities>();
            CodigoPostal cp = new CodigoPostal { Empresa = "1", Número = "13210" };
            A.CallTo(() => db.CodigosPostales.Attach(cp)).Throws(new InvalidOperationException("ya seguido"));

            GestorClientes.AdjuntarCodigoPostalExistente(db, cp);
        }

        [TestMethod]
        public void GestorClientes_PrepararClienteCrear_CpExistenteSinPais_LeRellenaElPais()
        {
            IServicioGestorClientes servicio = A.Fake<IServicioGestorClientes>();
            A.CallTo(() => servicio.CalcularSiguienteContacto(A<string>.Ignored, A<string>.Ignored)).Returns("0");
            A.CallTo(() => servicio.VendedoresTelefonicos()).Returns(new List<string>());
            // CP creado por Nesto viejo (o antes de la columna Pais): existe pero sin país
            CodigoPostal cpExistente = new CodigoPostal { Empresa = "1", Número = "1000-103", Descripción = "LISBOA", Ruta = "00", Pais = null };
            A.CallTo(() => servicio.BuscarCodigoPostal(A<string>.Ignored, "1000-103")).Returns(cpExistente);
            GestorClientes gestor = CrearGestorClientes(servicio, servicioAgencia);
            ClienteCrear clienteCrear = new ClienteCrear
            {
                Cliente = "1234",
                Nombre = "LISBOA LDA",
                Pais = "pt",
                CodigoPostal = "1000-103",
                PersonasContacto = new List<PersonaContactoDTO>()
            };
            NVEntities db = A.Fake<NVEntities>();

            Cliente clienteNuevo = gestor.PrepararClienteCrear(clienteCrear, db).Result;

            Assert.AreEqual("PT", cpExistente.Pais, "#378: el CP huérfano de país se autocompleta con el de la dirección");
        }

        [TestMethod]
        public void GestorClientes_PrepararClienteCrear_CpExistenteConPais_NoLoPisa()
        {
            IServicioGestorClientes servicio = A.Fake<IServicioGestorClientes>();
            A.CallTo(() => servicio.CalcularSiguienteContacto(A<string>.Ignored, A<string>.Ignored)).Returns("0");
            A.CallTo(() => servicio.VendedoresTelefonicos()).Returns(new List<string>());
            // Colisión Empresa+Número: el CP 12345 ya existe como español y un cliente italiano lo usa
            CodigoPostal cpExistente = new CodigoPostal { Empresa = "1", Número = "12345", Descripción = "MADRID", Ruta = "16", Pais = "ES" };
            A.CallTo(() => servicio.BuscarCodigoPostal(A<string>.Ignored, "12345")).Returns(cpExistente);
            GestorClientes gestor = CrearGestorClientes(servicio, servicioAgencia);
            ClienteCrear clienteCrear = new ClienteCrear
            {
                Cliente = "1234",
                Nombre = "RPF SRL",
                Pais = "IT",
                CodigoPostal = "12345",
                PersonasContacto = new List<PersonaContactoDTO>()
            };
            NVEntities db = A.Fake<NVEntities>();

            Cliente clienteNuevo = gestor.PrepararClienteCrear(clienteCrear, db).Result;

            Assert.AreEqual("ES", cpExistente.Pais, "El país de un CP ya clasificado no se pisa (limitación PK sin país, #148)");
            Assert.AreEqual("IT", clienteNuevo.Pais, "El país del CLIENTE sí es el suyo: vive en su ficha, no en el CP");
        }

        [TestMethod]
        public void GestorClientes_PrepararClienteCrear_PaisEspanna_NoTocaCodigosPostales()
        {
            IServicioGestorClientes servicio = A.Fake<IServicioGestorClientes>();
            A.CallTo(() => servicio.CalcularSiguienteContacto(A<string>.Ignored, A<string>.Ignored)).Returns("0");
            A.CallTo(() => servicio.VendedoresTelefonicos()).Returns(new List<string>());
            GestorClientes gestor = CrearGestorClientes(servicio, servicioAgencia);
            ClienteCrear clienteCrear = new ClienteCrear
            {
                Cliente = "1234",
                Nombre = "ACME",
                CodigoPostal = "28004",
                PersonasContacto = new List<PersonaContactoDTO>()
            };
            NVEntities db = A.Fake<NVEntities>();

            Cliente clienteNuevo = gestor.PrepararClienteCrear(clienteCrear, db).Result;

            // NestoAPI#821: ahora se mira si el CP español existe (para darlo de alta con la dirección
            // de Google), pero un CP existente no se crea, no se adjunta ni se cuelga del cliente.
            A.CallTo(() => db.CodigosPostales.Add(A<CodigoPostal>.Ignored)).MustNotHaveHappened();
            A.CallTo(() => db.CodigosPostales.Attach(A<CodigoPostal>.Ignored)).MustNotHaveHappened();
            Assert.IsNull(clienteNuevo.CódigosPostales);
        }

        // ELMAH 03/08/26: ArgumentNullException "str" si la persona de contacto trae correo pero no
        // nombre (pasa el filtro del Where y ToTitleCase(null) revienta)

        [TestMethod]
        public void GestorClientes_PrepararClienteCrear_ContactoSoloConCorreo_NoRevientaPorSaludo()
        {
            IServicioGestorClientes servicio = A.Fake<IServicioGestorClientes>();
            A.CallTo(() => servicio.CalcularSiguienteContacto(A<string>.Ignored, A<string>.Ignored)).Returns("0");
            A.CallTo(() => servicio.VendedoresTelefonicos()).Returns(new List<string>());
            GestorClientes gestor = CrearGestorClientes(servicio, servicioAgencia);
            ClienteCrear clienteCrear = new ClienteCrear
            {
                Cliente = "1234",
                Nombre = "ACME",
                PersonasContacto = new List<PersonaContactoDTO>
                {
                    new PersonaContactoDTO { CorreoElectronico = "facturas@acme.com" }
                }
            };
            NVEntities db = A.Fake<NVEntities>();

            Cliente clienteNuevo = gestor.PrepararClienteCrear(clienteCrear, db).Result;

            PersonaContactoCliente persona = clienteNuevo.PersonasContactoClientes.Single();
            Assert.AreEqual("facturas@acme.com", persona.CorreoElectrónico);
            Assert.IsNull(persona.Saludo, "Sin nombre no hay saludo, pero el alta no puede reventar");
        }

        [TestMethod]
        public void GestorClientes_PrepararClienteModificar_PaisExtranjeroConCpNuevo_DaDeAltaElCodigoPostal()
        {
            IServicioGestorClientes servicio = A.Fake<IServicioGestorClientes>();
            A.CallTo(() => servicio.BuscarCodigoPostal(A<string>.Ignored, A<string>.Ignored)).Returns(Task.FromResult<CodigoPostal>(null));
            GestorClientes gestor = CrearGestorClientes(servicio, servicioAgencia);
            ClienteCrear clienteCrear = A.Fake<ClienteCrear>();
            clienteCrear.CodigoPostal = "4445-294";
            clienteCrear.Poblacion = "ERMESINDE";
            Cliente clienteExistente = A.Fake<Cliente>();
            clienteExistente.Pais = "PT";
            clienteExistente.CodPostal = "1000-103";
            A.CallTo(() => servicio.BuscarCliente(A<NVEntities>.Ignored, A<string>.Ignored, A<string>.Ignored, A<string>.Ignored)).Returns(clienteExistente);
            NVEntities db = A.Fake<NVEntities>();

            Cliente clienteNuevo = gestor.PrepararClienteModificar(clienteCrear, db).Result;

            Assert.AreEqual("4445-294", clienteNuevo.CodPostal);
            Assert.AreEqual("ERMESINDE", clienteNuevo.Población);
            A.CallTo(() => db.CodigosPostales.Add(A<CodigoPostal>.That.Matches(c => c.Número == "4445-294" && c.Ruta == Constantes.Clientes.RUTA_CLIENTES_EXTRANJEROS))).MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public void GestorClientes_PrepararClienteModificar_CpInexistenteEnEspanna_ErrorClaroEnVezDeNre()
        {
            IServicioGestorClientes servicio = A.Fake<IServicioGestorClientes>();
            A.CallTo(() => servicio.BuscarCodigoPostal(A<string>.Ignored, A<string>.Ignored)).Returns(Task.FromResult<CodigoPostal>(null));
            GestorClientes gestor = CrearGestorClientes(servicio, servicioAgencia);
            ClienteCrear clienteCrear = A.Fake<ClienteCrear>();
            clienteCrear.CodigoPostal = "99999";
            Cliente clienteExistente = A.Fake<Cliente>();
            clienteExistente.Pais = "ES";
            clienteExistente.CodPostal = "28004";
            A.CallTo(() => servicio.BuscarCliente(A<NVEntities>.Ignored, A<string>.Ignored, A<string>.Ignored, A<string>.Ignored)).Returns(clienteExistente);
            NVEntities db = A.Fake<NVEntities>();

            AggregateException ex = Assert.ThrowsException<AggregateException>(() => _ = gestor.PrepararClienteModificar(clienteCrear, db).Result);

            Assert.IsInstanceOfType(ex.InnerException, typeof(ArgumentException));
            StringAssert.Contains(ex.InnerException.Message, "99999");
        }

        // Nesto#340: endpoint api/Clientes/PorTelefono para que CanalExternoPedidosAmazon
        // no necesite EF en el cliente de escritorio

        [TestMethod]
        public void GestorClientes_BuscarClientesPorTelefono_TelefonoCorto_DevuelveVacioSinConsultar()
        {
            IServicioGestorClientes servicio = A.Fake<IServicioGestorClientes>();
            GestorClientes gestor = CrearGestorClientes(servicio, servicioAgencia);

            List<ClienteDTO> resultado = gestor.BuscarClientesPorTelefono("916 90").Result;

            Assert.AreEqual(0, resultado.Count);
            A.CallTo(() => servicio.BuscarClientesPorTelefono(A<string>.Ignored)).MustNotHaveHappened();
        }

        [TestMethod]
        public void GestorClientes_BuscarClientesPorTelefono_TelefonoValido_DelegaEnElServicio()
        {
            IServicioGestorClientes servicio = A.Fake<IServicioGestorClientes>();
            List<ClienteDTO> esperado = new List<ClienteDTO> { new ClienteDTO { cliente = "32624", contacto = "0" } };
            A.CallTo(() => servicio.BuscarClientesPorTelefono("916903001")).Returns(esperado);
            GestorClientes gestor = CrearGestorClientes(servicio, servicioAgencia);

            List<ClienteDTO> resultado = gestor.BuscarClientesPorTelefono(" 916903001 ").Result;

            Assert.AreSame(esperado, resultado, "Debe recortar espacios y delegar en el servicio");
        }

        // Nesto#340: endpoint api/Clientes/PorNif para que CanalExternoPedidosPrestashopNuevaVision
        // no necesite EF en el cliente de escritorio

        [TestMethod]
        public void GestorClientes_BuscarClientesPorNif_NifCorto_DevuelveVacioSinConsultar()
        {
            // El cliente limpia el DNI (quita separadores y ceros iniciales): un resto corto
            // barrería el fichero entero con el Contains del fallback
            IServicioGestorClientes servicio = A.Fake<IServicioGestorClientes>();
            GestorClientes gestor = CrearGestorClientes(servicio, servicioAgencia);

            List<ClienteDTO> resultado = gestor.BuscarClientesPorNif("123").Result;

            Assert.AreEqual(0, resultado.Count);
            A.CallTo(() => servicio.BuscarClientesPorNif(A<string>.Ignored)).MustNotHaveHappened();
        }

        [TestMethod]
        public void GestorClientes_BuscarClientesPorNif_NifValido_DelegaEnElServicio()
        {
            IServicioGestorClientes servicio = A.Fake<IServicioGestorClientes>();
            List<ClienteDTO> esperado = new List<ClienteDTO> { new ClienteDTO { cliente = "15191", contactoDefecto = "1" } };
            A.CallTo(() => servicio.BuscarClientesPorNif("12345678Z")).Returns(esperado);
            GestorClientes gestor = CrearGestorClientes(servicio, servicioAgencia);

            List<ClienteDTO> resultado = gestor.BuscarClientesPorNif(" 12345678Z ").Result;

            Assert.AreSame(esperado, resultado, "Debe recortar espacios y delegar en el servicio");
        }

        [TestMethod]
        public void GestorClientes_PrepararClienteModificar_SiLaFormaDePagoEsEfectivoNoLeeElCCC()
        {
            IServicioGestorClientes servicio = A.Fake<IServicioGestorClientes>();
            IServicioAgencias servicioAgencias = A.Fake<IServicioAgencias>();
            GestorClientes gestor = CrearGestorClientes(servicio, servicioAgencia);
            ClienteCrear clienteCrear = A.Fake<ClienteCrear>();
            clienteCrear.FormaPago = "EFC";
            clienteCrear.Iban = "NULL XXXX 7890 1234 5678 9012";
            NVEntities db = A.Fake<NVEntities>();

            Cliente clienteNuevo = gestor.PrepararClienteModificar(clienteCrear, db).Result;

            // no lanza error como en el test anterior
            Assert.AreEqual(0, clienteNuevo.CCCs.Count);
        }


        [TestMethod]
        public void GestorClientes_PrepararClienteModificar_SiElCCCYaExistePeroNoEstaEnFichaLoPonemos()
        {
            IServicioGestorClientes servicio = A.Fake<IServicioGestorClientes>();
            IServicioAgencias servicioAgencias = A.Fake<IServicioAgencias>();
            GestorClientes gestor = CrearGestorClientes(servicio, servicioAgencia);
            ClienteCrear clienteCrear = A.Fake<ClienteCrear>();
            clienteCrear.Contacto = "0";
            clienteCrear.FormaPago = "RCB";
            clienteCrear.Iban = "ES62 2100 6273 9802 0007 6607";
            NVEntities db = A.Fake<NVEntities>();
            A.CallTo(() => servicio.BuscarCliente(A<string>.Ignored, A<string>.Ignored, A<string>.Ignored)).
                Returns(new Cliente {
                    CCC = null
                });

            A.CallTo(() => servicio.BuscarIban(A<NVEntities>.Ignored, A<string>.Ignored, A<string>.Ignored, A<string>.Ignored, A<Iban>.Ignored)).
                Returns(new CCC
                {
                    Contacto = "0",
                    Número = "3"
                });

            Cliente clienteNuevo = gestor.PrepararClienteModificar(clienteCrear, db).Result;

            Assert.AreEqual("3", clienteNuevo.CCC);
        }

        [TestMethod]
        public void GestorClientes_PrepararClienteModificar_SiElCCCYaExistePeroEstaEnOtroContactoLoCreamos()
        {
            IServicioGestorClientes servicio = A.Fake<IServicioGestorClientes>();
            IServicioAgencias servicioAgencias = A.Fake<IServicioAgencias>();
            GestorClientes gestor = CrearGestorClientes(servicio, servicioAgencia);
            ClienteCrear clienteCrear = A.Fake<ClienteCrear>();
            clienteCrear.Contacto = "0";
            clienteCrear.FormaPago = "RCB";
            clienteCrear.Iban = "ES62 2100 6273 9802 0007 6607";
            NVEntities db = A.Fake<NVEntities>();
            A.CallTo(() => servicio.BuscarCliente(A<string>.Ignored, A<string>.Ignored, A<string>.Ignored)).
                Returns(new Cliente
                {
                    CCC = null
                });

            CCC cccNulo = null;
            A.CallTo(() => servicio.BuscarIban(A<NVEntities>.Ignored, A<string>.Ignored, A<string>.Ignored, A<string>.Ignored, A<Iban>.Ignored)).
                Returns(cccNulo);
            A.CallTo(() => servicio.BuscarIban(A<NVEntities>.Ignored, A<string>.Ignored, A<string>.Ignored, A<Iban>.Ignored)).
                Returns(new CCC
                {
                    Contacto = "1",
                    Número = "3"
                });
            A.CallTo(() => servicio.CrearCCC(A<CCC>.Ignored)).Returns(true);

            Cliente clienteNuevo = gestor.PrepararClienteModificar(clienteCrear, db).Result;

            Assert.AreEqual("3", clienteNuevo.CCC);
        }

        [TestMethod]
        public void GestorClientes_PrepararClienteModificar_SiTieneDiferentesCondicionesDePagoPorImporteCogemosSoloLaPrimera()
        {
            IServicioGestorClientes _servicio = A.Fake<IServicioGestorClientes>();            
            ClienteCrear _clienteCrear = new ClienteCrear
            {
                FormaPago = "EFC",
                PlazosPago = "CONTADO",
                PersonasContacto = new List<PersonaContactoDTO>()
            };
            NVEntities db = A.Fake<NVEntities>();
            A.CallTo(() => _servicio.BuscarCliente(A<NVEntities>.Ignored, A<string>.Ignored, A<string>.Ignored, A<string>.Ignored)).
                Returns(new Cliente
                {
                    CondPagoClientes = new HashSet<CondPagoCliente>
                    {
                        new CondPagoCliente // Daba error cuando se creaba primero la del importe mínimo más alto
                        {
                            FormaPago = "RCB",
                            PlazosPago = "1/30",
                            ImporteMínimo = 100
                        },
                        new CondPagoCliente
                        {
                            FormaPago = "EFC",
                            PlazosPago = "CONTADO",
                            ImporteMínimo = 0
                        }
                    }
                });
            GestorClientes _gestor = CrearGestorClientes(_servicio);

            Cliente clienteNuevo = _gestor.PrepararClienteModificar(_clienteCrear, db).Result;

            Assert.AreEqual(2, clienteNuevo.CondPagoClientes.Count());
            Assert.AreEqual("EFC", clienteNuevo.CondPagoClientes.OrderBy(c => c.ImporteMínimo).First().FormaPago);
            Assert.AreEqual("RCB", clienteNuevo.CondPagoClientes.OrderBy(c => c.ImporteMínimo).Last().FormaPago);
        }

            //[TestMethod]
            //[ExpectedException(typeof(AggregateException),
            //"El IBAN no se puede modificar. Debe hacerlo administración cuando tenga el mandato firmado en su poder.")]
            //public void GestorClientes_PrepararClienteModificar_SiLaFormaDePagoEsReciboDaError()
            //{
            //    IServicioGestorClientes servicio = A.Fake<IServicioGestorClientes>();
            //    IServicioAgencias servicioAgencias = A.Fake<IServicioAgencias>();
            //    GestorClientes gestor = new GestorClientes(servicio, servicioAgencia);
            //    ClienteCrear clienteCrear = A.Fake<ClienteCrear>();
            //    clienteCrear.FormaPago = "RCB";
            //    clienteCrear.Iban = "NULL XXXX 7890 1234 5678 9012";
            //    NVEntities db = A.Fake<NVEntities>();

            //    Cliente clienteNuevo = gestor.PrepararClienteModificar(clienteCrear, db).Result;
            //}

            [TestMethod]
        public void GestorClientes_PrepararClienteCrear_SiNoTieneEsteticaYHayVendedorDePeluqueriaCreaElVendedorDePeluqueria()
        {
            IServicioGestorClientes servicio = A.Fake<IServicioGestorClientes>();
            IServicioAgencias servicioAgencias = A.Fake<IServicioAgencias>();
            GestorClientes gestor = CrearGestorClientes(servicio, servicioAgencia);
            ClienteCrear clienteCrear = A.Fake<ClienteCrear>();
            clienteCrear.Nombre = "CLIENTE DE PRUEBA"; // NestoAPI#388: crear exige nombre fiscal
            clienteCrear.VendedorEstetica = "JE";
            clienteCrear.VendedorPeluqueria = "AH";
            clienteCrear.Estetica = false;
            clienteCrear.Peluqueria = true;
            NVEntities db = A.Fake<NVEntities>();

            Cliente clienteNuevo = gestor.PrepararClienteCrear(clienteCrear, db).Result;

            Assert.AreEqual("NV", clienteNuevo.Vendedor);
            Assert.AreEqual(1, clienteNuevo.VendedoresClienteGrupoProductoes.Count);
            Assert.AreEqual("AH", clienteNuevo.VendedoresClienteGrupoProductoes.First().Vendedor);
        }

        [TestMethod]
        public void GestorClientes_PrepararClienteCrear_SiNoTieneEsteticaYNoHayVendedorDePeluqueriaCreaElVendedorDePeluqueria()
        {
            IServicioGestorClientes servicio = A.Fake<IServicioGestorClientes>();
            IServicioAgencias servicioAgencias = A.Fake<IServicioAgencias>();
            GestorClientes gestor = CrearGestorClientes(servicio, servicioAgencia);
            ClienteCrear clienteCrear = A.Fake<ClienteCrear>();
            clienteCrear.Nombre = "CLIENTE DE PRUEBA"; // NestoAPI#388: crear exige nombre fiscal
            clienteCrear.VendedorEstetica = "JE";
            clienteCrear.VendedorPeluqueria = null;
            clienteCrear.Estetica = false;
            clienteCrear.Peluqueria = true;
            NVEntities db = A.Fake<NVEntities>();

            Cliente clienteNuevo = gestor.PrepararClienteCrear(clienteCrear, db).Result;

            Assert.AreEqual("NV", clienteNuevo.Vendedor);
            Assert.AreEqual(1, clienteNuevo.VendedoresClienteGrupoProductoes.Count);
            Assert.AreEqual("JE", clienteNuevo.VendedoresClienteGrupoProductoes.First().Vendedor);
        }

        [TestMethod]
        public void GestorClientes_PrepararClienteCrear_SiLaFormaDePagoEsEfectivoNoCreaCCC()
        {
            IServicioGestorClientes servicio = A.Fake<IServicioGestorClientes>();
            IServicioAgencias servicioAgencias = A.Fake<IServicioAgencias>();
            GestorClientes gestor = CrearGestorClientes(servicio, servicioAgencia);
            ClienteCrear clienteCrear = A.Fake<ClienteCrear>();
            clienteCrear.Nombre = "CLIENTE DE PRUEBA"; // NestoAPI#388: crear exige nombre fiscal
            clienteCrear.FormaPago = "EFC";
            clienteCrear.Iban = "NULL XXXX 7890 1234 5678 9012";
            NVEntities db = A.Fake<NVEntities>();

            Cliente clienteNuevo = gestor.PrepararClienteCrear(clienteCrear, db).Result;

            Assert.AreEqual("EFC", clienteNuevo.CondPagoClientes.First().FormaPago);
            Assert.AreEqual(0, clienteNuevo.CCCs.Count);
        }

        [TestMethod]
        public void GestorClientes_PrepararClienteCrear_SiLaFormaDePagoEsReciboSiCreaCCC()
        {
            IServicioGestorClientes servicio = A.Fake<IServicioGestorClientes>();
            IServicioAgencias servicioAgencias = A.Fake<IServicioAgencias>();
            GestorClientes gestor = CrearGestorClientes(servicio, servicioAgencia);
            ClienteCrear clienteCrear = A.Fake<ClienteCrear>();
            clienteCrear.Nombre = "CLIENTE DE PRUEBA"; // NestoAPI#388: crear exige nombre fiscal
            clienteCrear.FormaPago = "RCB";
            clienteCrear.Iban = "XX12 3456 7890 1234 5678 9012";
            NVEntities db = A.Fake<NVEntities>();

            Cliente clienteNuevo = gestor.PrepararClienteCrear(clienteCrear, db).Result;

            Assert.AreEqual("RCB", clienteNuevo.CondPagoClientes.First().FormaPago);
            Assert.AreEqual(1, clienteNuevo.CCCs.Count);
        }

        [TestMethod]
        public void GestorClientes_PrepararClienteCrear_SiElNifEsCadenaVaciaLoPonemosNulo()
        {
            IServicioGestorClientes servicio = A.Fake<IServicioGestorClientes>();
            IServicioAgencias servicioAgencias = A.Fake<IServicioAgencias>();
            GestorClientes gestor = CrearGestorClientes(servicio, servicioAgencia);
            ClienteCrear clienteCrear = A.Fake<ClienteCrear>();
            clienteCrear.Nombre = "CLIENTE DE PRUEBA"; // NestoAPI#388: crear exige nombre fiscal
            clienteCrear.Nif = "";
            NVEntities db = A.Fake<NVEntities>();

            Cliente clienteNuevo = gestor.PrepararClienteCrear(clienteCrear, db).Result;

            Assert.IsNull(clienteNuevo.CIF_NIF);
        }

        // SiHayGrupo -> se lo quita el de peluquería
        // SiNoHayGrupo -> se lo quita el de estética

        [TestMethod]
        public async Task GestorClientes_DejarDeVisitar_ClienteInexistente_LanzaNotFoundConMensajeClaro()
        {
            // Regresión #283: si el cliente/contacto no existe, BuscarCliente (SingleAsync)
            // devolvía 'Sequence contains no elements' y el usuario veía un 500 críptico.
            // El contrato pasa a ser: BuscarCliente devuelve null y el gestor lanza
            // NotFoundException con un mensaje que identifica al cliente.
            IServicioGestorClientes servicio = A.Fake<IServicioGestorClientes>();
            A.CallTo(() => servicio.BuscarCliente(A<NVEntities>.Ignored, A<string>.Ignored, A<string>.Ignored, A<string>.Ignored))
                .Returns(Task.FromResult<Cliente>(null));
            GestorClientes gestor = CrearGestorClientes(servicio);
            ClienteCrear cliente = new ClienteCrear { Empresa = "1", Cliente = "99999", Contacto = "9" };

            try
            {
                _ = await gestor.DejarDeVisitar(db, cliente);
                Assert.Fail("Debe lanzar NotFoundException");
            }
            catch (NotFoundException ex)
            {
                StringAssert.Contains(ex.Message, "99999", "El mensaje debe identificar al cliente que no existe");
            }
        }

        [TestMethod]
        public void GestorClientes_DejarDeVisitar_DevuelveElVendedorYEstadoCambiados()
        {
            IServicioGestorClientes servicio = A.Fake<IServicioGestorClientes>();
            IServicioAgencias servicioAgencias = A.Fake<IServicioAgencias>();
            A.CallTo(() => servicio.Hoy()).Returns(new DateTime());
            A.CallTo(() => servicio.VendedoresQueRecibenClientes()).Returns(
                new List<string>
                {
                    "YO"
                });
            IGestorClientes gestor = CrearGestorClientes(servicio, servicioAgencias);
            ClienteCrear cliente = new ClienteCrear {
                Empresa = "1",
                Cliente = "1000",
                Contacto = "0",
                VendedorEstetica = Constantes.Vendedores.VENDEDOR_GENERAL,
                Estado = Constantes.Clientes.Estados.VISITA_PRESENCIAL,
                Usuario = "cestmoi"
            };

            Cliente clienteDB = gestor.DejarDeVisitar(db, cliente).Result[0];

            Assert.AreEqual("YO", clienteDB.Vendedor);
            Assert.AreEqual("cestmoi", clienteDB.Usuario);
            Assert.AreEqual(Constantes.Clientes.Estados.VISITA_TELEFONICA, clienteDB.Estado);
        }

        [TestMethod]
        public void GestorClientes_DejarDeVisitar_SiNoHayGrupoYNoTieneVendedorPeluqueriaAsignoElNuevoAAmbos()
        {
            IServicioGestorClientes servicio = A.Fake<IServicioGestorClientes>();
            IServicioAgencias servicioAgencias = A.Fake<IServicioAgencias>();
            A.CallTo(() => servicio.Hoy()).Returns(new DateTime(2017, 12, 31, 23, 2, 0)); //2 minutos -> "YO"
            A.CallTo(() => servicio.VendedoresQueRecibenClientes()).Returns(new List<string> { "YO", "TU" });
            A.CallTo(() => servicio.VendedoresPresenciales()).Returns(new List<string> { "EL", "ELLA" });
            A.CallTo(() => servicio.BuscarCliente(A<NVEntities>.Ignored, A<string>.Ignored, A<string>.Ignored, A<string>.Ignored)).Returns(
                new Cliente
                {
                    Vendedor = "EL",
                    Estado = Constantes.Clientes.Estados.VISITA_PRESENCIAL,
                    Usuario = "erastu",
                    VendedoresClienteGrupoProductoes = new List<VendedorClienteGrupoProducto> {
                        new VendedorClienteGrupoProducto
                        {
                            GrupoProducto = Constantes.Productos.GRUPO_PELUQUERIA,
                            Vendedor = "NV    "
                        }
                    }
                }
            );
            IGestorClientes gestor = CrearGestorClientes(servicio, servicioAgencias);
            ClienteCrear cliente = new ClienteCrear
            {
                Empresa = "1",
                Cliente = "1000",
                Contacto = "0",
                Usuario = "cestmoi",
                VendedorEstetica = Constantes.Vendedores.VENDEDOR_GENERAL
            };

            Cliente clienteDB = gestor.DejarDeVisitar(db, cliente).Result[0];

            Assert.AreEqual("YO", clienteDB.Vendedor);
            Assert.AreEqual("cestmoi", clienteDB.Usuario);
            Assert.AreEqual(Constantes.Clientes.Estados.VISITA_TELEFONICA, clienteDB.Estado);
            Assert.AreEqual(1, clienteDB.VendedoresClienteGrupoProductoes.Count);
            Assert.AreEqual("YO", clienteDB.VendedoresClienteGrupoProductoes.ElementAt(0).Vendedor);
        }
        
        [TestMethod]
        public void GestorClientes_DejarDeVisitar_SiHayGrupoCambiaSoloElVendedorDelGrupoYNoElEstado()
        {
            IServicioGestorClientes servicio = A.Fake<IServicioGestorClientes>();
            IServicioAgencias servicioAgencias = A.Fake<IServicioAgencias>();
            A.CallTo(() => servicio.Hoy()).Returns(new DateTime(2017, 12, 31, 23, 2, 0)); //2 minutos -> "YO"
            A.CallTo(() => servicio.VendedoresQueRecibenClientes()).Returns(new List<string>{"YO","TU"});
            A.CallTo(() => servicio.VendedoresPresenciales()).Returns(new List<string> { "EL", "ELLA" });
            A.CallTo(() => servicio.BuscarCliente(A<NVEntities>.Ignored, A<string>.Ignored, A<string>.Ignored, A<string>.Ignored)).Returns(
                new Cliente
                {
                    Vendedor = "nosotros",
                    Estado = Constantes.Clientes.Estados.VISITA_PRESENCIAL,
                    Usuario = "erastu",
                    VendedoresClienteGrupoProductoes = new List<VendedorClienteGrupoProducto> {
                        new VendedorClienteGrupoProducto
                        {
                            GrupoProducto = Constantes.Productos.GRUPO_PELUQUERIA,
                            Vendedor = "vosotros"
                        }
                    }
                }
            );
            IGestorClientes gestor = CrearGestorClientes(servicio, servicioAgencias);
            ClienteCrear cliente = new ClienteCrear
            {
                Empresa = "1",
                Cliente = "1000",
                Contacto = "0",
                Usuario = "cestmoi",
                VendedorPeluqueria = Constantes.Vendedores.VENDEDOR_GENERAL
            };

            Cliente clienteDB = gestor.DejarDeVisitar(db, cliente).Result[0];

            Assert.AreEqual("nosotros", clienteDB.Vendedor);
            Assert.AreEqual("cestmoi", clienteDB.Usuario);
            Assert.AreEqual(Constantes.Clientes.Estados.VISITA_PRESENCIAL, clienteDB.Estado);
            Assert.AreEqual(1, clienteDB.VendedoresClienteGrupoProductoes.Count);
            Assert.AreEqual("YO", clienteDB.VendedoresClienteGrupoProductoes.ElementAt(0).Vendedor);
        }

        [TestMethod]
        public void GestorClientes_DejarDeVisitar_SiHayGrupoYTieneVendedorPresencialSeAsignaAlGeneral()
        {
            IServicioGestorClientes servicio = A.Fake<IServicioGestorClientes>();
            IServicioAgencias servicioAgencias = A.Fake<IServicioAgencias>();
            A.CallTo(() => servicio.Hoy()).Returns(new DateTime(2017, 12, 31, 23, 2, 0)); //2 minutos -> "YO"
            A.CallTo(() => servicio.VendedoresQueRecibenClientes()).Returns(new List<string> { "YO", "TU" });
            A.CallTo(() => servicio.VendedoresPresenciales()).Returns(new List<string> { "EL", "ELLA" });
            A.CallTo(() => servicio.BuscarCliente(A<NVEntities>.Ignored, A<string>.Ignored, A<string>.Ignored, A<string>.Ignored)).Returns(
                new Cliente
                {
                    Vendedor = "EL",
                    Estado = Constantes.Clientes.Estados.VISITA_PRESENCIAL,
                    Usuario = "erastu",
                    VendedoresClienteGrupoProductoes = new List<VendedorClienteGrupoProducto> {
                        new VendedorClienteGrupoProducto
                        {
                            GrupoProducto = Constantes.Productos.GRUPO_PELUQUERIA,
                            Vendedor = "TU"
                        }
                    }
                }
            );
            IGestorClientes gestor = CrearGestorClientes(servicio, servicioAgencias);
            ClienteCrear cliente = new ClienteCrear
            {
                Empresa = "1",
                Cliente = "1000",
                Contacto = "0",
                Usuario = "cestmoi",
                VendedorPeluqueria = Constantes.Vendedores.VENDEDOR_GENERAL
            };

            Cliente clienteDB = gestor.DejarDeVisitar(db, cliente).Result[0];

            Assert.AreEqual("EL", clienteDB.Vendedor);
            Assert.AreEqual("cestmoi", clienteDB.Usuario);
            Assert.AreEqual(Constantes.Clientes.Estados.VISITA_PRESENCIAL, clienteDB.Estado);
            Assert.AreEqual(1, clienteDB.VendedoresClienteGrupoProductoes.Count);
            Assert.AreEqual(Constantes.Vendedores.VENDEDOR_GENERAL, clienteDB.VendedoresClienteGrupoProductoes.ElementAt(0).Vendedor);
        }
        
        [TestMethod]
        public void GestorClientes_DejarDeVisitar_SiHayGrupoYNoTieneVendedorPresencialSeAsignaTambienEnEstetica()
        {
            IServicioGestorClientes servicio = A.Fake<IServicioGestorClientes>();
            IServicioAgencias servicioAgencias = A.Fake<IServicioAgencias>();
            A.CallTo(() => servicio.Hoy()).Returns(new DateTime(2017, 12, 31, 23, 2, 0)); //2 minutos -> "YO"
            A.CallTo(() => servicio.VendedoresQueRecibenClientes()).Returns(new List<string> { "YO", "TU" });
            A.CallTo(() => servicio.VendedoresPresenciales()).Returns(new List<string> { "EL", "ELLA" });
            A.CallTo(() => servicio.BuscarCliente(A<NVEntities>.Ignored, A<string>.Ignored, A<string>.Ignored, A<string>.Ignored)).Returns(
                new Cliente
                {
                    Vendedor = "NV",
                    Estado = Constantes.Clientes.Estados.VISITA_PRESENCIAL,
                    Usuario = "erastu",
                    VendedoresClienteGrupoProductoes = new List<VendedorClienteGrupoProducto> {
                        new VendedorClienteGrupoProducto
                        {
                            GrupoProducto = Constantes.Productos.GRUPO_PELUQUERIA,
                            Vendedor = "EL"
                        }
                    }
                }
            );
            IGestorClientes gestor = CrearGestorClientes(servicio, servicioAgencias);
            ClienteCrear cliente = new ClienteCrear
            {
                Empresa = "1",
                Cliente = "1000",
                Contacto = "0",
                Usuario = "cestmoi",
                VendedorPeluqueria = Constantes.Vendedores.VENDEDOR_GENERAL
            };

            Cliente clienteDB = gestor.DejarDeVisitar(db, cliente).Result[0];

            Assert.AreEqual("YO", clienteDB.Vendedor);
            Assert.AreEqual("cestmoi", clienteDB.Usuario);
            Assert.AreEqual(Constantes.Clientes.Estados.VISITA_TELEFONICA, clienteDB.Estado);
            Assert.AreEqual(1, clienteDB.VendedoresClienteGrupoProductoes.Count);
            Assert.AreEqual("YO", clienteDB.VendedoresClienteGrupoProductoes.ElementAt(0).Vendedor);
        }
        
        [TestMethod]
        public void GestorClientes_DejarDeVisitar_SiHayGrupoYNoTieneVendedorPresencialSeAsignaLaPeluqueriaAlVendedorActual()
        {
            IServicioGestorClientes servicio = A.Fake<IServicioGestorClientes>();
            IServicioAgencias servicioAgencias = A.Fake<IServicioAgencias>();
            A.CallTo(() => servicio.Hoy()).Returns(new DateTime(2017, 12, 31, 23, 2, 0)); //2 minutos -> "YO"
            A.CallTo(() => servicio.VendedoresQueRecibenClientes()).Returns(new List<string> { "YO", "TU" });
            A.CallTo(() => servicio.VendedoresPresenciales()).Returns(new List<string> { "EL", "ELLA" });
            A.CallTo(() => servicio.BuscarCliente(A<NVEntities>.Ignored, A<string>.Ignored, A<string>.Ignored, A<string>.Ignored)).Returns(
                new Cliente
                {
                    Vendedor = "TU",
                    Estado = Constantes.Clientes.Estados.VISITA_PRESENCIAL,
                    Usuario = "erastu",
                    VendedoresClienteGrupoProductoes = new List<VendedorClienteGrupoProducto> {
                        new VendedorClienteGrupoProducto
                        {
                            GrupoProducto = Constantes.Productos.GRUPO_PELUQUERIA,
                            Vendedor = "EL"
                        }
                    }
                }
            );
            IGestorClientes gestor = CrearGestorClientes(servicio, servicioAgencias);
            ClienteCrear cliente = new ClienteCrear
            {
                Empresa = "1",
                Cliente = "1000",
                Contacto = "0",
                Usuario = "cestmoi",
                VendedorPeluqueria = Constantes.Vendedores.VENDEDOR_GENERAL
            };

            Cliente clienteDB = gestor.DejarDeVisitar(db, cliente).Result[0];

            Assert.AreEqual("TU", clienteDB.Vendedor);
            Assert.AreEqual("cestmoi", clienteDB.Usuario);
            Assert.AreEqual(Constantes.Clientes.Estados.VISITA_PRESENCIAL, clienteDB.Estado);
            Assert.AreEqual(1, clienteDB.VendedoresClienteGrupoProductoes.Count);
            Assert.AreEqual("TU", clienteDB.VendedoresClienteGrupoProductoes.ElementAt(0).Vendedor);
        }
        
        [TestMethod]
        public void GestorClientes_DejarDeVisitar_SiHayGrupoYAlgunContactoYaTieneVendedorTelefonicoSeLeAsignaAEseVendedor()
        {
            IServicioGestorClientes servicio = A.Fake<IServicioGestorClientes>();
            IServicioAgencias servicioAgencias = A.Fake<IServicioAgencias>();
            A.CallTo(() => servicio.Hoy()).Returns(new DateTime(2017, 12, 31, 23, 2, 0)); //2 minutos -> "YO"
            A.CallTo(() => servicio.VendedoresQueRecibenClientes()).Returns(new List<string> { "YO", "TU" });
            A.CallTo(() => servicio.VendedoresPresenciales()).Returns(new List<string> { "EL", "ELLA" });
            //A.CallTo(() => servicio.VendedoresContactosCliente(A<string>.Ignored, A<string>.Ignored, A<string>.Ignored)).Returns(new List<string> { "TU", "NOSOTROS" });
            A.CallTo(() => servicio.BuscarCliente(A<NVEntities>.Ignored, A<string>.Ignored, A<string>.Ignored, A<string>.Ignored)).Returns(
                new Cliente
                {
                    Vendedor = "NV",
                    Estado = Constantes.Clientes.Estados.VISITA_PRESENCIAL,
                    Usuario = "erastu",
                    VendedoresClienteGrupoProductoes = new List<VendedorClienteGrupoProducto> {
                        new VendedorClienteGrupoProducto
                        {
                            GrupoProducto = Constantes.Productos.GRUPO_PELUQUERIA,
                            Vendedor = "EL"
                        }
                    }
                }
            );
            A.CallTo(() => servicio.BuscarContactos(A<NVEntities>.Ignored, A<string>.Ignored, A<string>.Ignored, A<string>.Ignored)).Returns(
                new List<Cliente> {
                    new Cliente
                    {
                        Vendedor = "TU",
                        Estado = Constantes.Clientes.Estados.COMISIONA_SIN_VISITA,
                        Usuario = "fueel",
                        VendedoresClienteGrupoProductoes = new List<VendedorClienteGrupoProducto>
                        {
                            new VendedorClienteGrupoProducto
                            {
                                GrupoProducto = "PEL",
                                Vendedor = "NV",
                                Usuario = "fuiyo"
                            }
                        }
                    },
                    new Cliente
                    {
                        Vendedor = "NOSOTROS", 
                        Estado = Constantes.Clientes.Estados.COMISIONA_SIN_VISITA,
                        Usuario = "fuistetu",
                        VendedoresClienteGrupoProductoes = new List<VendedorClienteGrupoProducto>
                        {
                            new VendedorClienteGrupoProducto
                            {
                                GrupoProducto = "PEL",
                                Vendedor = "NV",
                                Usuario = "eraella"
                            }
                        }
                    }
                }
            );
            IGestorClientes gestor = CrearGestorClientes(servicio, servicioAgencias);
            ClienteCrear cliente = new ClienteCrear
            {
                Empresa = "1",
                Cliente = "1000",
                Contacto = "0",
                Usuario = "cestmoi",
                VendedorPeluqueria = Constantes.Vendedores.VENDEDOR_GENERAL
            };

            Cliente clienteDB = gestor.DejarDeVisitar(db, cliente).Result[0];

            Assert.AreEqual("TU", clienteDB.Vendedor);
            Assert.AreEqual("cestmoi", clienteDB.Usuario);
            Assert.AreEqual(Constantes.Clientes.Estados.VISITA_TELEFONICA, clienteDB.Estado);
            Assert.AreEqual(1, clienteDB.VendedoresClienteGrupoProductoes.Count);
            Assert.AreEqual("TU", clienteDB.VendedoresClienteGrupoProductoes.ElementAt(0).Vendedor);
        }

        [TestMethod]
        public void GestorClientes_DejarDeVisitar_SiNoHayGrupoYTieneContactosEnEstado7LosCambiamosTambienDeVendedor()
        {
            IServicioGestorClientes servicio = A.Fake<IServicioGestorClientes>();
            IServicioAgencias servicioAgencias = A.Fake<IServicioAgencias>();
            A.CallTo(() => servicio.Hoy()).Returns(new DateTime(2017, 12, 31, 23, 2, 0)); //2 minutos -> "YO"
            A.CallTo(() => servicio.VendedoresQueRecibenClientes()).Returns(new List<string> { "YO", "TU" });
            A.CallTo(() => servicio.VendedoresPresenciales()).Returns(new List<string> { "EL", "ELLA" });
            //A.CallTo(() => servicio.VendedoresContactosCliente(A<string>.Ignored, A<string>.Ignored, A<string>.Ignored)).Returns(new List<string> { "TU", "ELLA" });
            A.CallTo(() => servicio.BuscarCliente(A<NVEntities>.Ignored, A<string>.Ignored, A<string>.Ignored, A<string>.Ignored)).Returns(
                new Cliente
                {
                    Vendedor = "EL",
                    Estado = Constantes.Clientes.Estados.VISITA_PRESENCIAL,
                    Usuario = "erastu",
                    VendedoresClienteGrupoProductoes = new List<VendedorClienteGrupoProducto>()
                }
            );
            A.CallTo(() => servicio.BuscarContactos(A<NVEntities>.Ignored, A<string>.Ignored, A<string>.Ignored, A<string>.Ignored)).Returns(
                new List<Cliente> {
                    new Cliente
                    {
                        Vendedor = "TU",
                        Estado = Constantes.Clientes.Estados.COMISIONA_SIN_VISITA,
                        Usuario = "fueel",
                        VendedoresClienteGrupoProductoes = new List<VendedorClienteGrupoProducto>()
                    },
                    new Cliente
                    {
                        Vendedor = "ELLA",
                        Estado = Constantes.Clientes.Estados.COMISIONA_SIN_VISITA,
                        Usuario = "fueel",
                        VendedoresClienteGrupoProductoes = new List<VendedorClienteGrupoProducto>()
                    }
                }
            );
            IGestorClientes gestor = CrearGestorClientes(servicio, servicioAgencias);
            ClienteCrear cliente = new ClienteCrear
            {
                Empresa = "1",
                Cliente = "1000",
                Contacto = "0",
                Usuario = "cestmoi",
                VendedorEstetica = Constantes.Vendedores.VENDEDOR_GENERAL
            };

            
            List<Cliente> clientesDB = gestor.DejarDeVisitar(db, cliente).Result;
            Cliente clienteDB = clientesDB[1];
            Cliente contactoDB = clientesDB[0];
            

            Assert.AreEqual("TU", clienteDB.Vendedor);
            Assert.AreEqual("cestmoi", clienteDB.Usuario);
            Assert.AreEqual(Constantes.Clientes.Estados.VISITA_TELEFONICA, clienteDB.Estado);

            Assert.AreEqual("TU", contactoDB.Vendedor);
            Assert.AreEqual("cestmoi", contactoDB.Usuario);
            Assert.AreEqual(Constantes.Clientes.Estados.COMISIONA_SIN_VISITA, contactoDB.Estado);

            // el contacto con vendedor "ELLA" no lo tocamos, porque es de otro vendedor presencial
        }

        [TestMethod]
        public void GestorClientes_DejarDeVisitar_SiHayGrupoYTieneContactosConVendedorPresencialDeEsteticaPonemosVendedorGeneralDePeluqueria()
        {
            /*
             * AL quitar un vendedor de peluquería miramos todos los contactos. Si uno solo de ellos tiene vendedor presencial de estética,
             * ponemos todos a NV.
             *
             * Y un tercer test donde si está mezclado (pero no hay ninguno presencial de estética), asignamos el de peluquería al mismo de estética
             * */
            IServicioGestorClientes servicio = A.Fake<IServicioGestorClientes>();
            IServicioAgencias servicioAgencias = A.Fake<IServicioAgencias>();
            A.CallTo(() => servicio.Hoy()).Returns(new DateTime(2017, 12, 31, 23, 2, 0)); //2 minutos -> "YO"
            A.CallTo(() => servicio.VendedoresQueRecibenClientes()).Returns(new List<string> { "YO", "TU" });
            A.CallTo(() => servicio.VendedoresPresenciales()).Returns(new List<string> { "EL", "ELLA" });
            //A.CallTo(() => servicio.VendedoresContactosCliente(A<string>.Ignored, A<string>.Ignored, A<string>.Ignored)).Returns(new List<string> { "NV", "EL" });
            A.CallTo(() => servicio.BuscarCliente(A<NVEntities>.Ignored, A<string>.Ignored, A<string>.Ignored, A<string>.Ignored)).Returns(
                new Cliente
                {
                    Vendedor = "NV",
                    Estado = Constantes.Clientes.Estados.VISITA_PRESENCIAL,
                    Usuario = "erastu",
                    VendedoresClienteGrupoProductoes = new List<VendedorClienteGrupoProducto>
                    {
                        new VendedorClienteGrupoProducto
                        {
                            GrupoProducto = "PEL",
                            Vendedor = "ELLA",
                            Usuario = "eraella"
                        }
                    }
                }
            );
            A.CallTo(() => servicio.BuscarContactos(A<NVEntities>.Ignored, A<string>.Ignored, A<string>.Ignored, A<string>.Ignored)).Returns(
                new List<Cliente> {
                    new Cliente
                    {
                        Vendedor = "NV",
                        Estado = Constantes.Clientes.Estados.COMISIONA_SIN_VISITA,
                        Usuario = "fueel",
                        VendedoresClienteGrupoProductoes = new List<VendedorClienteGrupoProducto>
                        {
                            new VendedorClienteGrupoProducto
                            {
                                GrupoProducto = "PEL",
                                Vendedor = "NV",
                                Usuario = "fuiyo"
                            }
                        }
                    },
                    new Cliente
                    {
                        Vendedor = "EL", // <-- esta es la clave, vendedor presencial
                        Estado = Constantes.Clientes.Estados.COMISIONA_SIN_VISITA,
                        Usuario = "fuistetu",
                        VendedoresClienteGrupoProductoes = new List<VendedorClienteGrupoProducto>
                        {
                            new VendedorClienteGrupoProducto
                            {
                                GrupoProducto = "PEL",
                                Vendedor = "NV",
                                Usuario = "eraella"
                            }
                        }
                    }
                }
            );
            IGestorClientes gestor = CrearGestorClientes(servicio, servicioAgencias);
            ClienteCrear cliente = new ClienteCrear
            {
                Empresa = "1",
                Cliente = "1000",
                Contacto = "0",
                Usuario = "cestmoi",
                VendedorPeluqueria = Constantes.Vendedores.VENDEDOR_GENERAL
            };


            List<Cliente> clientesDB = gestor.DejarDeVisitar(db, cliente).Result;
            Cliente clienteDB = clientesDB[2];
            Cliente contactoDB = clientesDB[0];
            Cliente contacto2DB = clientesDB[1];


            Assert.AreEqual("NV", clienteDB.Vendedor);
            Assert.AreEqual("cestmoi", clienteDB.Usuario);
            Assert.AreEqual(Constantes.Clientes.Estados.VISITA_PRESENCIAL, clienteDB.Estado);
            Assert.AreEqual(1, clienteDB.VendedoresClienteGrupoProductoes.Count);
            Assert.AreEqual("NV", clienteDB.VendedoresClienteGrupoProductoes.ElementAt(0).Vendedor);

            Assert.AreEqual("NV", contactoDB.Vendedor);
            Assert.AreEqual("cestmoi", contactoDB.Usuario);
            Assert.AreEqual(Constantes.Clientes.Estados.COMISIONA_SIN_VISITA, contactoDB.Estado);
            Assert.AreEqual(1, clienteDB.VendedoresClienteGrupoProductoes.Count);
            Assert.AreEqual("NV", clienteDB.VendedoresClienteGrupoProductoes.ElementAt(0).Vendedor);

            Assert.AreEqual("EL", contacto2DB.Vendedor);
            Assert.AreEqual("cestmoi", contacto2DB.Usuario);
            Assert.AreEqual(Constantes.Clientes.Estados.COMISIONA_SIN_VISITA, contacto2DB.Estado);
            Assert.AreEqual(1, contacto2DB.VendedoresClienteGrupoProductoes.Count);
            Assert.AreEqual("NV", contacto2DB.VendedoresClienteGrupoProductoes.ElementAt(0).Vendedor);
        }

        [TestMethod]
        public void GestorClientes_DejarDeVisitar_SiHayGrupoYTieneContactosPeroTodosSonDeNVPonemosElNuevoVendedorParaPeluqueria()
        {
            /*
             * Al quitar un vendedor de peluquería miramos todos los contactos. Si todos son NV, los ponemos al nuevo vendedor
             * */
            IServicioGestorClientes servicio = A.Fake<IServicioGestorClientes>();
            IServicioAgencias servicioAgencias = A.Fake<IServicioAgencias>();
            A.CallTo(() => servicio.Hoy()).Returns(new DateTime(2017, 12, 31, 23, 2, 0)); //2 minutos -> "YO"
            A.CallTo(() => servicio.VendedoresQueRecibenClientes()).Returns(new List<string> { "YO", "TU" });
            A.CallTo(() => servicio.VendedoresPresenciales()).Returns(new List<string> { "EL", "ELLA" });
            //A.CallTo(() => servicio.VendedoresContactosCliente(A<string>.Ignored, A<string>.Ignored, A<string>.Ignored)).Returns(new List<string> { "NV", "ELLA" });
            A.CallTo(() => servicio.BuscarCliente(A<NVEntities>.Ignored, A<string>.Ignored, A<string>.Ignored, A<string>.Ignored)).Returns(
                new Cliente
                {
                    Vendedor = "NV",
                    Estado = Constantes.Clientes.Estados.VISITA_PRESENCIAL,
                    Usuario = "erastu",
                    VendedoresClienteGrupoProductoes = new List<VendedorClienteGrupoProducto>
                    {
                        new VendedorClienteGrupoProducto
                        {
                            GrupoProducto = "PEL",
                            Vendedor = "ELLA",
                            Usuario = "eraella"
                        }
                    }
                }
            );
            A.CallTo(() => servicio.BuscarContactos(A<NVEntities>.Ignored, A<string>.Ignored, A<string>.Ignored, A<string>.Ignored)).Returns(
                new List<Cliente> {
                    new Cliente
                    {
                        Vendedor = "NV",
                        Estado = Constantes.Clientes.Estados.COMISIONA_SIN_VISITA,
                        Usuario = "fueel",
                        VendedoresClienteGrupoProductoes = new List<VendedorClienteGrupoProducto>
                        {
                            new VendedorClienteGrupoProducto
                            {
                                GrupoProducto = "PEL",
                                Vendedor = "NV",
                                Usuario = "fuiyo"
                            }
                        }
                    },
                    new Cliente
                    {
                        Vendedor = "NV", 
                        Estado = Constantes.Clientes.Estados.COMISIONA_SIN_VISITA,
                        Usuario = "fuistetu",
                        VendedoresClienteGrupoProductoes = new List<VendedorClienteGrupoProducto>
                        {
                            new VendedorClienteGrupoProducto
                            {
                                GrupoProducto = "PEL",
                                Vendedor = "ELLA",
                                Usuario = "eraella"
                            }
                        }
                    }
                }
            );
            IGestorClientes gestor = CrearGestorClientes(servicio, servicioAgencias);
            ClienteCrear cliente = new ClienteCrear
            {
                Empresa = "1",
                Cliente = "1000",
                Contacto = "0",
                Usuario = "cestmoi",
                VendedorPeluqueria = Constantes.Vendedores.VENDEDOR_GENERAL
            };


            List<Cliente> clientesDB = gestor.DejarDeVisitar(db, cliente).Result;
            Cliente clienteDB = clientesDB[2];
            Cliente contactoDB = clientesDB[0];
            Cliente contacto2DB = clientesDB[1];


            Assert.AreEqual("YO", clienteDB.Vendedor);
            Assert.AreEqual("cestmoi", clienteDB.Usuario);
            Assert.AreEqual(Constantes.Clientes.Estados.VISITA_TELEFONICA, clienteDB.Estado);
            Assert.AreEqual(1, clienteDB.VendedoresClienteGrupoProductoes.Count);
            Assert.AreEqual("YO", clienteDB.VendedoresClienteGrupoProductoes.ElementAt(0).Vendedor);

            Assert.AreEqual("YO", contactoDB.Vendedor);
            Assert.AreEqual("cestmoi", contactoDB.Usuario);
            Assert.AreEqual(Constantes.Clientes.Estados.COMISIONA_SIN_VISITA, contactoDB.Estado);
            Assert.AreEqual(1, clienteDB.VendedoresClienteGrupoProductoes.Count);
            Assert.AreEqual("YO", clienteDB.VendedoresClienteGrupoProductoes.ElementAt(0).Vendedor);

            Assert.AreEqual("YO", contacto2DB.Vendedor);
            Assert.AreEqual("cestmoi", contacto2DB.Usuario);
            Assert.AreEqual(Constantes.Clientes.Estados.COMISIONA_SIN_VISITA, contacto2DB.Estado);
            Assert.AreEqual(1, contacto2DB.VendedoresClienteGrupoProductoes.Count);
            Assert.AreEqual("YO", contacto2DB.VendedoresClienteGrupoProductoes.ElementAt(0).Vendedor);
        }

        [TestMethod]
        public void GestorClientes_DejarDeVisitar_SiHayGrupoYTieneContactosConVendedorTelefonicoEnEsteticaPonemosDeVendedorAlMismoTelefonico()
        {
            /*
             * Y un tercer test donde si está mezclado (pero no hay ninguno presencial de estética), asignamos el de peluquería al mismo de estética
             * */
            IServicioGestorClientes servicio = A.Fake<IServicioGestorClientes>();
            IServicioAgencias servicioAgencias = A.Fake<IServicioAgencias>();
            A.CallTo(() => servicio.Hoy()).Returns(new DateTime(2017, 12, 31, 23, 2, 0)); //2 minutos -> "YO"
            A.CallTo(() => servicio.VendedoresQueRecibenClientes()).Returns(new List<string> { "YO", "TU" });
            A.CallTo(() => servicio.VendedoresPresenciales()).Returns(new List<string> { "EL", "ELLA" });
            A.CallTo(() => servicio.BuscarCliente(A<NVEntities>.Ignored, A<string>.Ignored, A<string>.Ignored, A<string>.Ignored)).Returns(
                new Cliente
                {
                    Vendedor = "NV",
                    Estado = Constantes.Clientes.Estados.VISITA_PRESENCIAL,
                    Usuario = "erastu",
                    VendedoresClienteGrupoProductoes = new List<VendedorClienteGrupoProducto>
                    {
                        new VendedorClienteGrupoProducto
                        {
                            GrupoProducto = "PEL",
                            Vendedor = "ELLA",
                            Usuario = "eraella"
                        }
                    }
                }
            );
            A.CallTo(() => servicio.BuscarContactos(A<NVEntities>.Ignored, A<string>.Ignored, A<string>.Ignored, A<string>.Ignored)).Returns(
                new List<Cliente> {
                    new Cliente
                    {
                        Vendedor = "TU",
                        Estado = Constantes.Clientes.Estados.COMISIONA_SIN_VISITA,
                        Usuario = "fueel",
                        VendedoresClienteGrupoProductoes = new List<VendedorClienteGrupoProducto>
                        {
                            new VendedorClienteGrupoProducto
                            {
                                GrupoProducto = "PEL",
                                Vendedor = "NV",
                                Usuario = "fuiyo"
                            }
                        }
                    },
                    new Cliente
                    {
                        Vendedor = "NV", // <-- esta es la clave, vendedor presencial
                        Estado = Constantes.Clientes.Estados.COMISIONA_SIN_VISITA,
                        Usuario = "fuistetu",
                        VendedoresClienteGrupoProductoes = new List<VendedorClienteGrupoProducto>
                        {
                            new VendedorClienteGrupoProducto
                            {
                                GrupoProducto = "PEL",
                                Vendedor = "NV",
                                Usuario = "eraella"
                            }
                        }
                    }
                }
            );
            IGestorClientes gestor = CrearGestorClientes(servicio, servicioAgencias);
            ClienteCrear cliente = new ClienteCrear
            {
                Empresa = "1",
                Cliente = "1000",
                Contacto = "0",
                Usuario = "cestmoi",
                VendedorPeluqueria = Constantes.Vendedores.VENDEDOR_GENERAL
            };


            List<Cliente> clientesDB = gestor.DejarDeVisitar(db, cliente).Result;
            Cliente clienteDB = clientesDB[2];
            Cliente contactoDB = clientesDB[0];
            Cliente contacto2DB = clientesDB[1];


            Assert.AreEqual("TU", clienteDB.Vendedor);
            Assert.AreEqual("cestmoi", clienteDB.Usuario);
            Assert.AreEqual(Constantes.Clientes.Estados.VISITA_TELEFONICA, clienteDB.Estado);
            Assert.AreEqual(1, clienteDB.VendedoresClienteGrupoProductoes.Count);
            Assert.AreEqual("TU", clienteDB.VendedoresClienteGrupoProductoes.ElementAt(0).Vendedor);

            Assert.AreEqual("TU", contactoDB.Vendedor);
            Assert.AreEqual("cestmoi", contactoDB.Usuario);
            Assert.AreEqual(Constantes.Clientes.Estados.COMISIONA_SIN_VISITA, contactoDB.Estado);
            Assert.AreEqual(1, clienteDB.VendedoresClienteGrupoProductoes.Count);
            Assert.AreEqual("TU", clienteDB.VendedoresClienteGrupoProductoes.ElementAt(0).Vendedor);

            Assert.AreEqual("TU", contacto2DB.Vendedor);
            Assert.AreEqual("cestmoi", contacto2DB.Usuario);
            Assert.AreEqual(Constantes.Clientes.Estados.COMISIONA_SIN_VISITA, contacto2DB.Estado);
            Assert.AreEqual(1, contacto2DB.VendedoresClienteGrupoProductoes.Count);
            Assert.AreEqual("TU", contacto2DB.VendedoresClienteGrupoProductoes.ElementAt(0).Vendedor);
        }

        [TestMethod]
        public void GestorClientes_DejarDeVisitar_SiEsUnVendedorTelefonicoTambienDevuelveElVendedorYEstadoCambiados()
        {
            IServicioGestorClientes servicio = A.Fake<IServicioGestorClientes>();
            IServicioAgencias servicioAgencias = A.Fake<IServicioAgencias>();
            A.CallTo(() => servicio.Hoy()).Returns(new DateTime());
            A.CallTo(() => servicio.VendedoresQueRecibenClientes()).Returns(
                new List<string>
                {
                    "YO"
                });
            A.CallTo(() => servicio.BuscarCliente(A<NVEntities>.Ignored, A<string>.Ignored, A<string>.Ignored, A<string>.Ignored)).Returns(
                new Cliente
                {
                    Vendedor = "YO",
                    Estado = Constantes.Clientes.Estados.VISITA_TELEFONICA,
                    Usuario = "erastu"
                }
            );
            A.CallTo(() => servicio.BuscarSeguimiento(A<string>.Ignored, A<string>.Ignored, A<string>.Ignored)).Returns(
                new SeguimientoCliente
                {
                    Comentarios = "solo estética"
                }
            );
            IGestorClientes gestor = CrearGestorClientes(servicio, servicioAgencias);
            ClienteCrear cliente = new ClienteCrear
            {
                Empresa = "1",
                Cliente = "1000",
                Contacto = "0",
                VendedorEstetica = Constantes.Vendedores.VENDEDOR_GENERAL,
                Estado = Constantes.Clientes.Estados.VISITA_TELEFONICA,
                Usuario = "cestmoi"
            };

            Cliente clienteDB = gestor.DejarDeVisitar(db, cliente).Result[0];

            Assert.AreEqual("NV", clienteDB.Vendedor);
            Assert.AreEqual("cestmoi", clienteDB.Usuario);
            Assert.AreEqual(Constantes.Clientes.Estados.SIN_ACCION_COMERCIAL_SOLO_ESTETICA, clienteDB.Estado);
        }

        [TestMethod]
        public void GestorClientes_DejarDeVisitar_SiHayGrupoYSeLoQuitaElVendedorTelefonicoSeQuitaTambienElVendedorDelGrupo()
        {
            IServicioGestorClientes servicio = A.Fake<IServicioGestorClientes>();
            IServicioAgencias servicioAgencias = A.Fake<IServicioAgencias>();
            A.CallTo(() => servicio.Hoy()).Returns(new DateTime(2017, 12, 31, 23, 2, 0)); //2 minutos -> "YO"
            A.CallTo(() => servicio.VendedoresQueRecibenClientes()).Returns(new List<string> { "YO", "TU" });
            A.CallTo(() => servicio.VendedoresPresenciales()).Returns(new List<string> { "EL", "ELLA" });
            A.CallTo(() => servicio.BuscarCliente(A<NVEntities>.Ignored, A<string>.Ignored, A<string>.Ignored, A<string>.Ignored)).Returns(
                new Cliente
                {
                    Vendedor = "nosotros",
                    Estado = Constantes.Clientes.Estados.VISITA_TELEFONICA,
                    Usuario = "erastu",
                    VendedoresClienteGrupoProductoes = new List<VendedorClienteGrupoProducto> {
                        new VendedorClienteGrupoProducto
                        {
                            GrupoProducto = Constantes.Productos.GRUPO_PELUQUERIA,
                            Vendedor = "nosotros"
                        }
                    }
                }
            );
            A.CallTo(() => servicio.BuscarSeguimiento(A<string>.Ignored, A<string>.Ignored, A<string>.Ignored)).Returns(
                new SeguimientoCliente
                {
                    Comentarios = "Sólo estética"
                }
            );
            IGestorClientes gestor = CrearGestorClientes(servicio, servicioAgencias);
            ClienteCrear cliente = new ClienteCrear
            {
                Empresa = "1",
                Cliente = "1000",
                Contacto = "0",
                Usuario = "cestmoi",
                VendedorEstetica = Constantes.Vendedores.VENDEDOR_GENERAL
            };

            Cliente clienteDB = gestor.DejarDeVisitar(db, cliente).Result[0];

            Assert.AreEqual(Constantes.Vendedores.VENDEDOR_GENERAL, clienteDB.Vendedor);
            Assert.AreEqual("cestmoi", clienteDB.Usuario);
            Assert.AreEqual(Constantes.Clientes.Estados.SIN_ACCION_COMERCIAL_SOLO_ESTETICA, clienteDB.Estado);
            Assert.AreEqual(1, clienteDB.VendedoresClienteGrupoProductoes.Count);
            Assert.AreEqual(Constantes.Vendedores.VENDEDOR_GENERAL, clienteDB.VendedoresClienteGrupoProductoes.ElementAt(0).Vendedor);
            Assert.AreEqual(Constantes.Clientes.Estados.SIN_ACCION_COMERCIAL_SOLO_ESTETICA, clienteDB.VendedoresClienteGrupoProductoes.ElementAt(0).Estado);
        }


        [TestMethod]
        public void GestorClientes_DejarDeVisitar_SiEsUnVendedorTelefonicoYEnElUltimoRapportPoneSoloPeluqueriaSePasaAEstadoDeSoloPeluqueria()
        {
            IServicioGestorClientes servicio = A.Fake<IServicioGestorClientes>();
            IServicioAgencias servicioAgencias = A.Fake<IServicioAgencias>();
            A.CallTo(() => servicio.Hoy()).Returns(new DateTime());
            A.CallTo(() => servicio.VendedoresQueRecibenClientes()).Returns(
                new List<string>
                {
                    "YO"
                });
            A.CallTo(() => servicio.BuscarCliente(A<NVEntities>.Ignored, A<string>.Ignored, A<string>.Ignored, A<string>.Ignored)).Returns(
                new Cliente
                {
                    Vendedor = "YO",
                    Estado = Constantes.Clientes.Estados.VISITA_TELEFONICA,
                    Usuario = "erastu"
                }
            );
            A.CallTo(() => servicio.BuscarSeguimiento(A<string>.Ignored, A<string>.Ignored, A<string>.Ignored)).Returns(
                new SeguimientoCliente
                {
                    Comentarios = "Es solo peluqueria"
                }
            );
            IGestorClientes gestor = CrearGestorClientes(servicio, servicioAgencias);
            ClienteCrear cliente = new ClienteCrear
            {
                Empresa = "1",
                Cliente = "1000",
                Contacto = "0",
                VendedorEstetica = Constantes.Vendedores.VENDEDOR_GENERAL,
                Estado = Constantes.Clientes.Estados.VISITA_TELEFONICA,
                Usuario = "cestmoi"
            };

            Cliente clienteDB = gestor.DejarDeVisitar(db, cliente).Result[0];

            Assert.AreEqual("NV", clienteDB.Vendedor);
            Assert.AreEqual("cestmoi", clienteDB.Usuario);
            Assert.AreEqual(Constantes.Clientes.Estados.SIN_ACCION_COMERCIAL_SOLO_PELUQUERIA, clienteDB.Estado);
        }

        #region Issue #223: saltar números de cliente ya ocupados al crear cliente nuevo

        [TestMethod]
        public void CalcularNumeroClienteLibre_NumeroLibre_LoUsaYAvanzaElContador()
        {
            // El número del contador no existe -> se usa tal cual (comportamiento de siempre)
            var (numero, nuevoContador) = GestorClientes.CalcularNumeroClienteLibre(1000, _ => false);

            Assert.AreEqual("1000", numero);
            Assert.AreEqual(1001, nuevoContador);
        }

        [TestMethod]
        public void CalcularNumeroClienteLibre_NumeroOcupado_SaltaAlSiguienteLibre()
        {
            // "1000" ya existe (p.ej. creado por "Nesto viejo") -> se salta y se usa "1001"
            var ocupados = new HashSet<string> { "1000" };
            var (numero, nuevoContador) = GestorClientes.CalcularNumeroClienteLibre(1000, ocupados.Contains);

            Assert.AreEqual("1001", numero);
            Assert.AreEqual(1002, nuevoContador);
        }

        [TestMethod]
        public void CalcularNumeroClienteLibre_VariosOcupadosConsecutivos_SaltaTodos()
        {
            var ocupados = new HashSet<string> { "1000", "1001", "1002" };
            var (numero, nuevoContador) = GestorClientes.CalcularNumeroClienteLibre(1000, ocupados.Contains);

            Assert.AreEqual("1003", numero);
            Assert.AreEqual(1004, nuevoContador);
        }

        #endregion

        #region Issue #223: un contacto adicional debe compartir el NIF del cliente

        [TestMethod]
        public void NifContactoEsIncompatible_NifsDistintos_EsIncompatible()
        {
            Assert.IsTrue(GestorClientes.NifContactoEsIncompatible("22222222J", "11111111H"));
        }

        [TestMethod]
        public void NifContactoEsIncompatible_MismoNif_NoEsIncompatible()
        {
            Assert.IsFalse(GestorClientes.NifContactoEsIncompatible("11111111H", "11111111H"));
        }

        [TestMethod]
        public void NifContactoEsIncompatible_MismoNifDistintoCaseYEspacios_NoEsIncompatible()
        {
            // Comparación case-insensitive y tolerante a padding (strings de BD legacy)
            Assert.IsFalse(GestorClientes.NifContactoEsIncompatible("11111111h", " 11111111H "));
        }

        [TestMethod]
        public void NifContactoEsIncompatible_ContactoSinNif_NoEsIncompatible()
        {
            // Si el contacto no trae NIF, no se valida (no se cambia la identidad fiscal)
            Assert.IsFalse(GestorClientes.NifContactoEsIncompatible(null, "11111111H"));
            Assert.IsFalse(GestorClientes.NifContactoEsIncompatible("   ", "11111111H"));
        }

        [TestMethod]
        public void NifContactoEsIncompatible_ClienteSinNif_NoEsIncompatible()
        {
            // Si el cliente existente no tiene NIF registrado, no se puede comparar -> no incompatible
            Assert.IsFalse(GestorClientes.NifContactoEsIncompatible("22222222J", null));
        }

        #endregion

        #region Issue #263: coherencia de NIF universal (también en la rama de cliente nuevo)

        private static NVEntities CrearDbConClientes(params Cliente[] clientes)
        {
            NVEntities dbFake = A.Fake<NVEntities>();
            A.CallTo(() => dbFake.Clientes).Returns(CrearFakeDbSet(clientes.ToList()));
            return dbFake;
        }

        [TestMethod]
        public void ValidarNifContactoCoincideConCliente_NumeroOcupadoPorOtroNif_Rechaza()
        {
            // #263 (casos reales 41094/41639): dos altas casi simultáneas asignaban el mismo
            // número; la segunda entraba por la rama de cliente nuevo SIN validar el NIF y
            // acababa como contacto de otra entidad fiscal. Ahora la validación es universal
            // y el alta sobre un número ya ocupado con otro NIF se rechaza limpiamente.
            NVEntities dbFake = CrearDbConClientes(new Cliente { Nº_Cliente = "41094", CIF_NIF = "11111111H" });
            GestorClientes gestor = CrearGestorClientes();
            ClienteCrear clienteCrear = new ClienteCrear { Cliente = "41094", Nif = "22222222J" };

            _ = Assert.ThrowsException<System.ComponentModel.DataAnnotations.ValidationException>(
                () => gestor.ValidarNifContactoCoincideConCliente(dbFake, clienteCrear));
        }

        [TestMethod]
        public void ValidarNifContactoCoincideConCliente_MismoNif_NoLanza()
        {
            NVEntities dbFake = CrearDbConClientes(new Cliente { Nº_Cliente = "41094", CIF_NIF = "11111111H" });
            GestorClientes gestor = CrearGestorClientes();
            ClienteCrear clienteCrear = new ClienteCrear { Cliente = "41094", Nif = "11111111h" };

            gestor.ValidarNifContactoCoincideConCliente(dbFake, clienteCrear); // no debe lanzar
        }

        [TestMethod]
        public void ValidarNifContactoCoincideConCliente_NumeroNuevoSinOcupantes_NoLanza()
        {
            // El caso normal de cliente nuevo: el número recién asignado no tiene ningún
            // cliente -> no hay NIF con el que chocar y el alta sigue sin coste.
            NVEntities dbFake = CrearDbConClientes();
            GestorClientes gestor = CrearGestorClientes();
            ClienteCrear clienteCrear = new ClienteCrear { Cliente = "50000", Nif = "22222222J" };

            gestor.ValidarNifContactoCoincideConCliente(dbFake, clienteCrear); // no debe lanzar
        }

        #endregion

        #region 1C.8 slice 5: CRUD de CCCs de la ficha de clientes

        private static void ConfigurarFakeDbSet<T>(DbSet<T> fakeDbSet, IQueryable<T> data) where T : class
        {
            A.CallTo(() => ((IDbAsyncEnumerable<T>)fakeDbSet).GetAsyncEnumerator())
                .Returns(new TestDbAsyncEnumerator<T>(data.GetEnumerator()));
            A.CallTo(() => ((IQueryable<T>)fakeDbSet).Provider)
                .Returns(new TestDbAsyncQueryProvider<T>(data.Provider));
            A.CallTo(() => ((IQueryable<T>)fakeDbSet).Expression).Returns(data.Expression);
            A.CallTo(() => ((IQueryable<T>)fakeDbSet).ElementType).Returns(data.ElementType);
            A.CallTo(() => ((IQueryable<T>)fakeDbSet).GetEnumerator()).Returns(data.GetEnumerator());
        }

        private static DbSet<T> CrearFakeDbSet<T>(List<T> datos) where T : class
        {
            DbSet<T> fakeDbSet = A.Fake<DbSet<T>>(o => o.Implements<IQueryable<T>>().Implements<IDbAsyncEnumerable<T>>());
            ConfigurarFakeDbSet(fakeDbSet, datos.AsQueryable());
            return fakeDbSet;
        }

        private static NVEntities CrearDbParaCCCs(List<CCC> cccs, List<ExtractoCliente> extractos = null,
            List<CabPedidoVta> cabeceras = null, List<LinPedidoVta> lineas = null)
        {
            NVEntities dbFake = A.Fake<NVEntities>();
            A.CallTo(() => dbFake.CCCs).Returns(CrearFakeDbSet(cccs));
            A.CallTo(() => dbFake.ExtractosCliente).Returns(CrearFakeDbSet(extractos ?? new List<ExtractoCliente>()));
            A.CallTo(() => dbFake.CabPedidoVtas).Returns(CrearFakeDbSet(cabeceras ?? new List<CabPedidoVta>()));
            A.CallTo(() => dbFake.LinPedidoVtas).Returns(CrearFakeDbSet(lineas ?? new List<LinPedidoVta>()));
            return dbFake;
        }

        private static GuardarCCCsRequest CrearRequestCCC(string cccActivo = null, params CCCDTO[] cccs)
        {
            return new GuardarCCCsRequest
            {
                empresa = "1",
                cliente = "1000",
                contacto = "0",
                cccActivo = cccActivo,
                cccs = cccs.ToList()
            };
        }

        // Una cuenta con todo lo obligatorio (NOT NULL en la tabla CCC), para los tests que miran otra cosa.
        private static CCCDTO CuentaCompleta(string numero) => new CCCDTO
        {
            numero = numero,
            entidad = "2100",
            oficina = "1234",
            dc = "56",
            numeroCuenta = "1234567890",
            secuencia = "FRST"
        };

        [TestMethod]
        public void GuardarCCCs_CCCNuevo_LoAnadeConLosDatosYElUsuario()
        {
            NVEntities dbFake = CrearDbParaCCCs(new List<CCC>());
            CCC anadido = null;
            _ = A.CallTo(() => dbFake.CCCs.Add(A<CCC>.Ignored)).Invokes((CCC c) => anadido = c);
            GestorClientes gestor = CrearGestorClientes();
            GuardarCCCsRequest peticion = CrearRequestCCC("1", new CCCDTO
            {
                numero = "1",
                pais = "ES",
                dcIban = "21",
                entidad = "2100",
                oficina = "1234",
                dc = "56",
                numeroCuenta = "1234567890",
                bic = "CAIXESBBXXX",
                estado = 0,
                secuencia = "FRST"
            });

            _ = gestor.GuardarCCCs(dbFake, peticion, @"NUEVAVISION\Carlos").Result;

            Assert.IsNotNull(anadido);
            Assert.AreEqual("1", anadido.Empresa);
            Assert.AreEqual("1000", anadido.Cliente);
            Assert.AreEqual("0", anadido.Contacto);
            Assert.AreEqual("1", anadido.Número);
            Assert.AreEqual("2100", anadido.Entidad);
            Assert.AreEqual("1234567890", anadido.Nº_Cuenta);
            Assert.AreEqual("FRST", anadido.Secuencia);
            Assert.AreEqual((short)0, anadido.Estado);
            Assert.AreEqual(@"NUEVAVISION\Carlos", anadido.Usuario);
        }

        [TestMethod]
        public void GuardarCCCs_CCCExistente_ActualizaLosCamposEditablesSinAnadir()
        {
            CCC existente = new CCC
            {
                Empresa = "1",
                Cliente = "1000",
                Contacto = "0",
                Número = "1",
                Estado = 0,
                Secuencia = "FRST",
                Usuario = "otro"
            };
            NVEntities dbFake = CrearDbParaCCCs(new List<CCC> { existente });
            GestorClientes gestor = CrearGestorClientes();
            GuardarCCCsRequest peticion = CrearRequestCCC("1", new CCCDTO
            {
                numero = "1",
                entidad = "2100",
                oficina = "1234",
                dc = "56",
                numeroCuenta = "1234567890",
                estado = 1,
                tipoMandato = 2,
                fechaMandato = new DateTime(2026, 7, 16),
                secuencia = "RCUR"
            });

            _ = gestor.GuardarCCCs(dbFake, peticion, @"NUEVAVISION\Carlos").Result;

            A.CallTo(() => dbFake.CCCs.Add(A<CCC>.Ignored)).MustNotHaveHappened();
            Assert.AreEqual((short)1, existente.Estado);
            Assert.AreEqual((short)2, existente.TipoMandato);
            Assert.AreEqual(new DateTime(2026, 7, 16), existente.FechaMandato);
            Assert.AreEqual("RCUR", existente.Secuencia);
            Assert.AreEqual(@"NUEVAVISION\Carlos", existente.Usuario);
        }

        [TestMethod]
        public void GuardarCCCs_DevuelveLosEfectosPendientesQueApuntanAOtroCCC()
        {
            List<ExtractoCliente> extractos = new List<ExtractoCliente>
            {
                // Pendiente y de otro CCC -> aparece en el aviso
                new ExtractoCliente { Empresa = "1", Número = "1000", Contacto = "0", ImportePdte = 100, CCC = "2", Concepto = "Efecto viejo", FechaVto = new DateTime(2026, 8, 1) },
                // Del CCC activo -> no aparece
                new ExtractoCliente { Empresa = "1", Número = "1000", Contacto = "0", ImportePdte = 50, CCC = "1", Concepto = "Efecto activo" },
                // Ya pagado -> no aparece
                new ExtractoCliente { Empresa = "1", Número = "1000", Contacto = "0", ImportePdte = 0, CCC = "2", Concepto = "Pagado" },
                // Otro cliente -> no aparece
                new ExtractoCliente { Empresa = "1", Número = "2000", Contacto = "0", ImportePdte = 75, CCC = "2", Concepto = "De otro" }
            };
            NVEntities dbFake = CrearDbParaCCCs(new List<CCC>(), extractos);
            GestorClientes gestor = CrearGestorClientes();
            GuardarCCCsRequest peticion = CrearRequestCCC("1", CuentaCompleta("1"));

            GuardarCCCsRespuesta respuesta = gestor.GuardarCCCs(dbFake, peticion, "usuario").Result;

            Assert.AreEqual(1, respuesta.extractoOtroCCC.Count);
            Assert.AreEqual("Efecto viejo", respuesta.extractoOtroCCC.Single().concepto);
            Assert.AreEqual("2", respuesta.extractoOtroCCC.Single().ccc);
            Assert.AreEqual(100, respuesta.extractoOtroCCC.Single().importePendiente);
        }

        [TestMethod]
        public void GuardarCCCs_DevuelveLosPedidosAbiertosConOtroCCCONulo()
        {
            List<CabPedidoVta> cabeceras = new List<CabPedidoVta>
            {
                // CCC nulo y línea pendiente -> aparece
                new CabPedidoVta { Empresa = "1", Número = 900001, Nº_Cliente = "1000", CCC = null, Fecha = new DateTime(2026, 7, 1) },
                // CCC activo -> no aparece
                new CabPedidoVta { Empresa = "1", Número = 900002, Nº_Cliente = "1000", CCC = "1", Fecha = new DateTime(2026, 7, 2) },
                // Otro CCC pero la línea ya está en albarán -> no aparece
                new CabPedidoVta { Empresa = "1", Número = 900003, Nº_Cliente = "1000", CCC = "2", Fecha = new DateTime(2026, 7, 3) }
            };
            List<LinPedidoVta> lineas = new List<LinPedidoVta>
            {
                new LinPedidoVta { Empresa = "1", Número = 900001, Estado = Constantes.EstadosLineaVenta.PENDIENTE },
                new LinPedidoVta { Empresa = "1", Número = 900002, Estado = Constantes.EstadosLineaVenta.PENDIENTE },
                new LinPedidoVta { Empresa = "1", Número = 900003, Estado = Constantes.EstadosLineaVenta.ALBARAN }
            };
            NVEntities dbFake = CrearDbParaCCCs(new List<CCC>(), null, cabeceras, lineas);
            GestorClientes gestor = CrearGestorClientes();
            GuardarCCCsRequest peticion = CrearRequestCCC("1", CuentaCompleta("1"));

            GuardarCCCsRespuesta respuesta = gestor.GuardarCCCs(dbFake, peticion, "usuario").Result;

            Assert.AreEqual(1, respuesta.pedidosOtroCCC.Count);
            Assert.AreEqual(900001, respuesta.pedidosOtroCCC.Single().numero);
            Assert.IsNull(respuesta.pedidosOtroCCC.Single().ccc);
        }

        [TestMethod]
        public void GuardarCCCs_SinCCCActivo_NoCalculaAvisos()
        {
            List<ExtractoCliente> extractos = new List<ExtractoCliente>
            {
                new ExtractoCliente { Empresa = "1", Número = "1000", Contacto = "0", ImportePdte = 100, CCC = "2" }
            };
            NVEntities dbFake = CrearDbParaCCCs(new List<CCC>(), extractos);
            GestorClientes gestor = CrearGestorClientes();
            GuardarCCCsRequest peticion = CrearRequestCCC(null, CuentaCompleta("1"));

            GuardarCCCsRespuesta respuesta = gestor.GuardarCCCs(dbFake, peticion, "usuario").Result;

            Assert.AreEqual(0, respuesta.extractoOtroCCC.Count);
            Assert.AreEqual(0, respuesta.pedidosOtroCCC.Count);
        }

        // Incidente 13/10/26 (Laura Magán): una cuenta nueva sin entidad, oficina, DC ni número de cuenta
        // llegaba a SaveChanges y EF lanzaba DbEntityValidationException (500 sin explicación). Ahora es
        // un ArgumentException (400 en el controller) que dice qué falta y en qué cuenta.
        [TestMethod]
        public void GuardarCCCs_CuentaSinDatosObligatorios_LanzaArgumentExceptionConLoQueFalta()
        {
            NVEntities dbFake = CrearDbParaCCCs(new List<CCC>());
            GestorClientes gestor = CrearGestorClientes();
            GuardarCCCsRequest peticion = CrearRequestCCC("2", CuentaCompleta("1"),
                new CCCDTO { numero = "2  ", estado = 0, secuencia = "FRST" });

            AggregateException ex = Assert.ThrowsException<AggregateException>(
                () => gestor.GuardarCCCs(dbFake, peticion, "usuario").Result);

            Assert.IsInstanceOfType(ex.InnerException, typeof(ArgumentException));
            Assert.AreEqual("La cuenta 2 no se puede guardar: falta la entidad, la oficina, el DC y el número de cuenta.",
                ex.InnerException.Message);
            A.CallTo(() => dbFake.CCCs.Add(A<CCC>.Ignored)).MustNotHaveHappened();
        }

        [TestMethod]
        public void GuardarCCCs_CampoMasLargoQueLaColumna_LanzaArgumentExceptionConElMaximo()
        {
            NVEntities dbFake = CrearDbParaCCCs(new List<CCC>());
            GestorClientes gestor = CrearGestorClientes();
            CCCDTO cuenta = CuentaCompleta("1");
            cuenta.entidad = "21001";
            cuenta.bic = "CAIXESBBXXXX";
            GuardarCCCsRequest peticion = CrearRequestCCC("1", cuenta);

            AggregateException ex = Assert.ThrowsException<AggregateException>(
                () => gestor.GuardarCCCs(dbFake, peticion, "usuario").Result);

            Assert.AreEqual("La cuenta 1 no se puede guardar: la entidad no puede tener más de 4 caracteres; el BIC no puede tener más de 11 caracteres.",
                ex.InnerException.Message);
        }

        [TestMethod]
        public void GuardarCCCs_SinSecuenciaNiNumero_LoDiceSinNumeroDeCuenta()
        {
            CCCDTO cuenta = CuentaCompleta(null);
            cuenta.secuencia = null;

            string errores = GestorClientes.ValidarCCCs(new List<CCCDTO> { cuenta });

            Assert.AreEqual("Una de las cuentas no se puede guardar: falta el número de la cuenta y la secuencia.", errores);
        }

        [TestMethod]
        public void GuardarCCCs_SinCCCs_LanzaArgumentException()
        {
            NVEntities dbFake = CrearDbParaCCCs(new List<CCC>());
            GestorClientes gestor = CrearGestorClientes();
            GuardarCCCsRequest peticion = CrearRequestCCC("1");

            AggregateException ex = Assert.ThrowsException<AggregateException>(
                () => gestor.GuardarCCCs(dbFake, peticion, "usuario").Result);
            Assert.IsInstanceOfType(ex.InnerException, typeof(ArgumentException));
        }

        // Carlos 17/11/26 (cliente 37480/2): elegir otra cuenta en la ficha y guardar no cambiaba Clientes.CCC.
        // Ahora hay una orden explícita: establecerComoCuentaDelCliente.

        private static (NVEntities db, Cliente cliente, List<Modificacion> modificaciones) CrearDbParaCuentaDelCliente(
            string cccCliente, params CCC[] cuentas)
        {
            NVEntities dbFake = CrearDbParaCCCs(cuentas.ToList());
            Cliente cliente = new Cliente { Empresa = "1", Nº_Cliente = "1000", Contacto = "0", CCC = cccCliente, Usuario = "otro" };
            A.CallTo(() => dbFake.Clientes).Returns(CrearFakeDbSet(new List<Cliente> { cliente }));
            List<Modificacion> modificaciones = new List<Modificacion>();
            DbSet<Modificacion> modificacionesFake = CrearFakeDbSet(new List<Modificacion>());
            A.CallTo(() => modificacionesFake.Add(A<Modificacion>.Ignored))
                .ReturnsLazily((Modificacion m) => { modificaciones.Add(m); return m; });
            A.CallTo(() => dbFake.Modificaciones).Returns(modificacionesFake);
            return (dbFake, cliente, modificaciones);
        }

        private static CCC CuentaEnBD(string numero, short estado) => new CCC
        {
            Empresa = "1",
            Cliente = "1000",
            Contacto = "0",
            Número = numero,
            Estado = estado,
            Secuencia = "FRST"
        };

        private static GuardarCCCsRequest PeticionEstablecer(string cccActivo, params CCCDTO[] cccs)
        {
            GuardarCCCsRequest peticion = CrearRequestCCC(cccActivo, cccs);
            peticion.establecerComoCuentaDelCliente = true;
            return peticion;
        }

        [TestMethod]
        public void GuardarCCCs_EstablecerSinCuentasModificadas_PoneLaCuentaEnLaFichaYDejaRastro()
        {
            var (dbFake, cliente, modificaciones) = CrearDbParaCuentaDelCliente(null,
                CuentaEnBD("1  ", Constantes.Clientes.Estados.NULO), CuentaEnBD("2", 0));
            GestorClientes gestor = CrearGestorClientes();

            GuardarCCCsRespuesta respuesta = gestor.GuardarCCCs(dbFake, PeticionEstablecer("2"), @"NUEVAVISION\Carlos").Result;

            Assert.AreEqual("2", cliente.CCC);
            Assert.AreEqual("2", respuesta.cccCliente);
            Assert.AreEqual(@"NUEVAVISION\Carlos", cliente.Usuario);
            Assert.AreEqual(1, modificaciones.Count);
            Assert.AreEqual(GestorClientes.TABLA_MODIFICACIONES_CUENTA_CLIENTE, modificaciones[0].Tabla);
            Assert.AreEqual("1000/0: (sin cuenta)", modificaciones[0].Anterior);
            Assert.AreEqual("1000/0: 2", modificaciones[0].Nuevo);
            A.CallTo(() => dbFake.CCCs.Add(A<CCC>.Ignored)).MustNotHaveHappened();
        }

        [TestMethod]
        public void GuardarCCCs_EstablecerConLaCuentaEnLaMismaPeticion_GuardaLaCuentaYLaPoneEnLaFicha()
        {
            var (dbFake, cliente, _) = CrearDbParaCuentaDelCliente("1", CuentaEnBD("1", 0));
            CCC anadida = null;
            _ = A.CallTo(() => dbFake.CCCs.Add(A<CCC>.Ignored)).Invokes((CCC c) => anadida = c);
            GestorClientes gestor = CrearGestorClientes();

            GuardarCCCsRespuesta respuesta = gestor.GuardarCCCs(dbFake, PeticionEstablecer("3", CuentaCompleta("3")), "usuario").Result;

            Assert.IsNotNull(anadida);
            Assert.AreEqual("3", cliente.CCC);
            Assert.AreEqual("3", respuesta.cccCliente);
        }

        [TestMethod]
        public void GuardarCCCs_EstablecerUnaCuentaQueNoExiste_LanzaArgumentExceptionYNoTocaLaFicha()
        {
            var (dbFake, cliente, modificaciones) = CrearDbParaCuentaDelCliente("1", CuentaEnBD("1", 0));
            GestorClientes gestor = CrearGestorClientes();

            AggregateException ex = Assert.ThrowsException<AggregateException>(
                () => gestor.GuardarCCCs(dbFake, PeticionEstablecer("7"), "usuario").Result);

            Assert.IsInstanceOfType(ex.InnerException, typeof(ArgumentException));
            Assert.AreEqual("La cuenta 7 no existe en el cliente 1000/0: no se puede usar para los recibos. Guárdela antes o elija otra.",
                ex.InnerException.Message);
            Assert.AreEqual("1", cliente.CCC);
            Assert.AreEqual(0, modificaciones.Count);
        }

        [TestMethod]
        public void GuardarCCCs_EstablecerUnaCuentaAnulada_LanzaArgumentExceptionYNoTocaLaFicha()
        {
            var (dbFake, cliente, modificaciones) = CrearDbParaCuentaDelCliente(null,
                CuentaEnBD("1", Constantes.Clientes.Estados.NULO), CuentaEnBD("2", 0));
            GestorClientes gestor = CrearGestorClientes();

            AggregateException ex = Assert.ThrowsException<AggregateException>(
                () => gestor.GuardarCCCs(dbFake, PeticionEstablecer("1"), "usuario").Result);

            Assert.IsInstanceOfType(ex.InnerException, typeof(ArgumentException));
            Assert.AreEqual("La cuenta 1 está anulada: no se puede usar para los recibos del cliente 1000/0. Cambie antes su estado o elija otra.",
                ex.InnerException.Message);
            Assert.IsNull(cliente.CCC);
            Assert.AreEqual(0, modificaciones.Count);
        }

        [TestMethod]
        public void GuardarCCCs_EstablecerUnaCuentaAnuladaQueLaPeticionRecupera_LaPoneEnLaFicha()
        {
            var (dbFake, cliente, _) = CrearDbParaCuentaDelCliente(null, CuentaEnBD("1", Constantes.Clientes.Estados.NULO));
            GestorClientes gestor = CrearGestorClientes();
            CCCDTO recuperada = CuentaCompleta("1");
            recuperada.estado = 0;

            GuardarCCCsRespuesta respuesta = gestor.GuardarCCCs(dbFake, PeticionEstablecer("1", recuperada), "usuario").Result;

            Assert.AreEqual("1", cliente.CCC);
            Assert.AreEqual("1", respuesta.cccCliente);
        }

        [TestMethod]
        public void GuardarCCCs_EstablecerSinCuentaElegida_LanzaArgumentException()
        {
            var (dbFake, cliente, _) = CrearDbParaCuentaDelCliente("1", CuentaEnBD("1", 0));
            GestorClientes gestor = CrearGestorClientes();

            AggregateException ex = Assert.ThrowsException<AggregateException>(
                () => gestor.GuardarCCCs(dbFake, PeticionEstablecer(null), "usuario").Result);

            Assert.AreEqual("Indique qué cuenta quiere usar para los recibos del cliente.", ex.InnerException.Message);
            Assert.AreEqual("1", cliente.CCC);
        }

        [TestMethod]
        public void GuardarCCCs_EstablecerLaQueYaTiene_NoDejaRastroNiTocaElUsuario()
        {
            var (dbFake, cliente, modificaciones) = CrearDbParaCuentaDelCliente("2  ", CuentaEnBD("2  ", 0));
            GestorClientes gestor = CrearGestorClientes();

            GuardarCCCsRespuesta respuesta = gestor.GuardarCCCs(dbFake, PeticionEstablecer("2  "), "usuario").Result;

            Assert.AreEqual("2", respuesta.cccCliente);
            Assert.AreEqual("otro", cliente.Usuario);
            Assert.AreEqual(0, modificaciones.Count);
        }

        [TestMethod]
        public void GuardarCCCs_SinEstablecer_NoTocaLaFichaComoSiempre()
        {
            var (dbFake, cliente, modificaciones) = CrearDbParaCuentaDelCliente(null, CuentaEnBD("2", 0));
            GestorClientes gestor = CrearGestorClientes();

            GuardarCCCsRespuesta respuesta = gestor.GuardarCCCs(dbFake, CrearRequestCCC("2", CuentaCompleta("2")), "usuario").Result;

            Assert.IsNull(cliente.CCC);
            Assert.IsNull(respuesta.cccCliente);
            Assert.AreEqual("otro", cliente.Usuario);
            Assert.AreEqual(0, modificaciones.Count);
            A.CallTo(() => dbFake.Clientes).MustNotHaveHappened();
        }

        [TestMethod]
        public void LeerEstadosCCC_SinEmpresa_LanzaArgumentException()
        {
            GestorClientes gestor = CrearGestorClientes();

            AggregateException ex = Assert.ThrowsException<AggregateException>(
                () => gestor.LeerEstadosCCC("").Result);
            Assert.IsInstanceOfType(ex.InnerException, typeof(ArgumentException));
        }

        [TestMethod]
        public void LeerEstadosCCC_DelegaEnElServicio()
        {
            IServicioGestorClientes servicio = A.Fake<IServicioGestorClientes>();
            List<EstadoCCCDTO> estados = new List<EstadoCCCDTO>
            {
                new EstadoCCCDTO { numero = 0, descripcion = "Sin mandato" }
            };
            _ = A.CallTo(() => servicio.LeerEstadosCCC("1")).Returns(estados);
            GestorClientes gestor = CrearGestorClientes(servicio);

            List<EstadoCCCDTO> resultado = gestor.LeerEstadosCCC("1").Result;

            Assert.AreEqual(1, resultado.Count);
            Assert.AreEqual("Sin mandato", resultado.Single().descripcion);
        }

                #region NestoAPI#388 - nombre fiscal de relleno con el certificado de la AEAT caducado

        // Cuando el NIF es de persona JURIDICA, el wizard bloquea el campo del nombre y manda
        // el relleno "UNDEFINED" esperando la razon social del censo. Con el certificado
        // caducado no hay censo: el relleno NO puede acabar siendo el nombre del cliente.
        [TestMethod]
        [ExpectedException(typeof(System.ComponentModel.DataAnnotations.ValidationException))]
        public void PrepararClienteCrear_NombreEsElRellenoDelCenso_NoDaDeAltaElCliente()
        {
            IServicioGestorClientes servicio = A.Fake<IServicioGestorClientes>();
            GestorClientes gestor = CrearGestorClientes(servicio);
            ClienteCrear cliente = new ClienteCrear { Empresa = "1", Nombre = "UNDEFINED", Nif = "B12345674" };

            _ = gestor.PrepararClienteCrear(cliente, db).GetAwaiter().GetResult();
        }

        // NestoApp manda el relleno en minusculas (this.cliente.nombre = undefined).
        [TestMethod]
        [ExpectedException(typeof(System.ComponentModel.DataAnnotations.ValidationException))]
        public void PrepararClienteCrear_NombreEsElRellenoEnMinusculas_NoDaDeAltaElCliente()
        {
            IServicioGestorClientes servicio = A.Fake<IServicioGestorClientes>();
            GestorClientes gestor = CrearGestorClientes(servicio);
            ClienteCrear cliente = new ClienteCrear { Empresa = "1", Nombre = "undefined", Nif = "B12345674" };

            _ = gestor.PrepararClienteCrear(cliente, db).GetAwaiter().GetResult();
        }

        // Si el cliente viejo avanza con el nombre vacio (la API ya no le devuelve el relleno),
        // tampoco se puede dar de alta una ficha sin nombre fiscal.
        [TestMethod]
        [ExpectedException(typeof(System.ComponentModel.DataAnnotations.ValidationException))]
        public void PrepararClienteCrear_NombreEnBlanco_NoDaDeAltaElCliente()
        {
            IServicioGestorClientes servicio = A.Fake<IServicioGestorClientes>();
            GestorClientes gestor = CrearGestorClientes(servicio);
            ClienteCrear cliente = new ClienteCrear { Empresa = "1", Nombre = "   ", Nif = "B12345674" };

            _ = gestor.PrepararClienteCrear(cliente, db).GetAwaiter().GetResult();
        }

        [TestMethod]
        public void ValidarNombreFiscal_NombreDeVerdad_NoProtesta()
        {
            GestorClientes.ValidarNombreFiscal("NUEVA VISION SL");
        }

        // Al MODIFICAR no se exige nombre (hay otros llamantes del PUT), pero el relleno
        // tampoco puede colarse.
        [TestMethod]
        public void ValidarNombreFiscal_AlModificarConNombreVacio_NoProtesta()
        {
            GestorClientes.ValidarNombreFiscal(null, exigirNombre: false);
        }

        [TestMethod]
        [ExpectedException(typeof(System.ComponentModel.DataAnnotations.ValidationException))]
        public void ValidarNombreFiscal_AlModificarConElRelleno_Protesta()
        {
            GestorClientes.ValidarNombreFiscal("UNDEFINED", exigirNombre: false);
        }

        #endregion

        #endregion

        // Nesto#555 (sugerencia 770): alumna y público final desde el asistente de alta

        private static ClienteCrear ClienteCrearDeAsistente(bool alumna = false, bool publico = false)
            => new ClienteCrear
            {
                Cliente = "1234",
                Nif = "A78368255",
                Nombre = "ACME",
                Estado = Constantes.Clientes.Estados.PRIMERA_VISITA, // lo que manda Nesto cuando no hay NIF validado
                Estetica = true,
                Peluqueria = true,
                VendedorEstetica = "JE",
                VendedorPeluqueria = "DV",
                Alumna = alumna,
                Publico = publico,
                PersonasContacto = new List<PersonaContactoDTO>()
            };

        private GestorClientes GestorParaAltas()
        {
            IServicioGestorClientes servicio = A.Fake<IServicioGestorClientes>();
            A.CallTo(() => servicio.CalcularSiguienteContacto(A<string>.Ignored, A<string>.Ignored)).Returns("0");
            A.CallTo(() => servicio.VendedoresTelefonicos()).Returns(new List<string> { "NV" }); // NV también es «telefónico»: no debe pasar a estado 9
            return CrearGestorClientes(servicio, servicioAgencia);
        }

        [TestMethod]
        public void GestorClientes_PrepararClienteCrear_Alumna_Estado10YVendedorNV()
        {
            Cliente clienteNuevo = GestorParaAltas().PrepararClienteCrear(ClienteCrearDeAsistente(alumna: true), A.Fake<NVEntities>()).Result;

            Assert.AreEqual(Constantes.Clientes.Estados.ALUMNA, clienteNuevo.Estado);
            Assert.AreEqual(Constantes.Vendedores.VENDEDOR_GENERAL, clienteNuevo.Vendedor);
            Assert.AreEqual(0, clienteNuevo.VendedoresClienteGrupoProductoes.Count, "sin vendedor de peluquería: no es cartera de nadie");
        }

        [TestMethod]
        public void GestorClientes_PrepararClienteCrear_Publico_Estado8YVendedorNV()
        {
            Cliente clienteNuevo = GestorParaAltas().PrepararClienteCrear(ClienteCrearDeAsistente(publico: true), A.Fake<NVEntities>()).Result;

            Assert.AreEqual(Constantes.Clientes.Estados.PUBLICO_FINAL, clienteNuevo.Estado);
            Assert.AreEqual(Constantes.Vendedores.VENDEDOR_GENERAL, clienteNuevo.Vendedor);
            Assert.AreEqual(0, clienteNuevo.VendedoresClienteGrupoProductoes.Count);
        }

        [TestMethod]
        public void GestorClientes_PrepararClienteCrear_SinMarcaEspecial_RespetaLoQueViene()
        {
            Cliente clienteNuevo = GestorParaAltas().PrepararClienteCrear(ClienteCrearDeAsistente(), A.Fake<NVEntities>()).Result;

            Assert.AreEqual(Constantes.Clientes.Estados.PRIMERA_VISITA, clienteNuevo.Estado);
            Assert.AreEqual("JE", clienteNuevo.Vendedor);
            Assert.AreEqual("DV", clienteNuevo.VendedoresClienteGrupoProductoes.Single().Vendedor);
        }

        [TestMethod]
        public void GestorClientes_PrepararClienteCrear_AlumnaYPublico_SeRechaza()
        {
            var ex = Assert.ThrowsException<AggregateException>(() => GestorParaAltas().PrepararClienteCrear(ClienteCrearDeAsistente(alumna: true, publico: true), A.Fake<NVEntities>()).Result);

            Assert.IsInstanceOfType(ex.InnerException, typeof(ArgumentException));
            Assert.AreEqual(NestoAPI.Infraestructure.Clientes.AltaClienteEspecial.MOTIVO_EXCLUYENTES, ex.InnerException.Message);
        }

    
        [TestMethod]
        public async Task GestorClientes_LeerMandato_SinLaCuenta_NotFoundConMensajeClaro()
        {
            // 03/11/26 (ELMAH 12:22): pedir el mandato de una cuenta que el cliente no tiene daba NullReference
            IServicioGestorClientes servicio = A.Fake<IServicioGestorClientes>();
            A.CallTo(() => servicio.BuscarCliente("1", "1234", "0")).Returns(new Cliente { Nombre = "Cliente", CIF_NIF = "12345678A" });
            A.CallTo(() => servicio.BuscarCCC("1", "1234", "0", "9")).Returns((CCC)null);
            GestorClientes gestor = CrearGestorClientes(servicio);

            NotFoundException ex = await Assert.ThrowsExceptionAsync<NotFoundException>(() => gestor.LeerMandato("1", "1234", "0", "9"));

            StringAssert.Contains(ex.Message, "no tiene la cuenta bancaria");
        }

        [TestMethod]
        public async Task GestorClientes_LeerMandato_ClienteConCamposNulos_NoRevienta()
        {
            IServicioGestorClientes servicio = A.Fake<IServicioGestorClientes>();
            A.CallTo(() => servicio.BuscarCliente("1", "1234", "0")).Returns(new Cliente { Nombre = "Cliente", CIF_NIF = null, Dirección = null });
            A.CallTo(() => servicio.BuscarCCC("1", "1234", "0", "1")).Returns(new CCC { Pais = "ES", DC_IBAN = "91", Entidad = "2100", Oficina = "0418", DC = "45", Nº_Cuenta = "0200051332" });
            GestorClientes gestor = CrearGestorClientes(servicio);

            Mandato mandato = await gestor.LeerMandato("1", "1234", "0", "1");

            Assert.AreEqual(string.Empty, mandato.PersonaFirmante);
            Assert.AreEqual(string.Empty, mandato.DireccionDeudor);
        }

        [TestMethod]
        public async Task GestorClientes_LeerMandato_DireccionDelDeudorConDireccion2()
        {
            // NestoAPI#874 (bloque 4a): la fiscal con la Dirección 2 si cabe entera
            IServicioGestorClientes servicio = A.Fake<IServicioGestorClientes>();
            A.CallTo(() => servicio.BuscarCliente("1", "1234", "0")).Returns(new Cliente { Empresa = "1", Nº_Cliente = "1234", Contacto = "0", Nombre = "Cliente", Dirección = "CALLE MAYOR, 3" });
            A.CallTo(() => servicio.BuscarCCC("1", "1234", "0", "1")).Returns(new CCC { Pais = "ES", DC_IBAN = "91", Entidad = "2100", Oficina = "0418", DC = "45", Nº_Cuenta = "0200051332" });
            A.CallTo(() => servicio.LeerDireccion2Clientes("1", A<IEnumerable<string>>._)).Returns(new Dictionary<string, NestoAPI.Infraestructure.Clientes.Direccion2Contacto>
            {
                ["1234|0"] = new NestoAPI.Infraestructure.Clientes.Direccion2Contacto { Cliente = "1234", Contacto = "0", Direccion2 = "NAVE 4" }
            });

            Mandato mandato = await CrearGestorClientes(servicio).LeerMandato("1", "1234", "0", "1");

            Assert.AreEqual("CALLE MAYOR, 3, NAVE 4", mandato.DireccionDeudor);
        }

    }
}
