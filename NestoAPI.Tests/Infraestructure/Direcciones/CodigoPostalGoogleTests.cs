using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Controllers;
using NestoAPI.Infraestructure;
using NestoAPI.Infraestructure.Direcciones;
using NestoAPI.Infraestructure.Sincronizacion;
using NestoAPI.Models;
using NestoAPI.Models.Clientes;
using NestoAPI.Models.Direcciones;
using NestoAPI.Models.Sincronizacion;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Web.Http.Results;
using CodigoPostal = NestoAPI.Models.CodigoPostal;

namespace NestoAPI.Tests.Infraestructure.Direcciones
{
    /// <summary>
    /// Incidencia 1540 (01/12/26): Google dio el 28949 (no existe) para la avenida de Montecarmelo de Madrid, que es la
    /// 28049, y el alta creó el CP inventado. Si el CP de Google no está en la tabla, se contrasta con CartoCiudad.
    /// </summary>
    [TestClass]
    public class CodigoPostalGoogleTests
    {
        private static readonly HashSet<string> TABLA = new HashSet<string> { "28049", "28001", "28110" };

        private static Func<string, Task<bool>> Tabla(params string[] cps)
        {
            HashSet<string> tabla = cps.Length == 0 ? TABLA : new HashSet<string>(cps);
            return cp => Task.FromResult(tabla.Contains(cp));
        }

        internal static (ResolvedorCodigoPostal resolvedor, IFuenteCodigoPostal fuente, List<string> rastro) Resolvedor(
            string porCoordenadas = null, string porDireccion = null, Func<string, Task<bool>> tabla = null, TimeSpan? tiempoMaximo = null)
        {
            IFuenteCodigoPostal fuente = A.Fake<IFuenteCodigoPostal>();
            A.CallTo(() => fuente.Nombre).Returns("CartoCiudad");
            A.CallTo(() => fuente.CodigoPostalPorCoordenadas(A<double>._, A<double>._)).Returns(Task.FromResult(porCoordenadas));
            A.CallTo(() => fuente.CodigoPostalPorDireccion(A<string>._, A<string>._, A<string>._)).Returns(Task.FromResult(porDireccion));
            var rastro = new List<string>();
            return (new ResolvedorCodigoPostal(fuente, tabla ?? Tabla(), rastro.Add, tiempoMaximo), fuente, rastro);
        }

        // ---- La regla ----

        [DataTestMethod]
        [DataRow("28949", "ES", false, true)]
        [DataRow("28949", null, false, true)]       // sin país = España
        [DataRow("28949", "", false, true)]
        [DataRow("28049", "ES", true, false)]       // existe: no se toca ni se pregunta
        [DataRow("4480-670", "PT", false, false)]   // fuera de España: como hoy
        [DataRow(null, "ES", false, false)]
        [DataRow("  ", "ES", false, false)]
        public void HayQueContrastar(string cp, string pais, bool existe, bool esperado)
        {
            Assert.AreEqual(esperado, ReglaCodigoPostalGoogle.HayQueContrastar(cp, pais, existe));
        }

        [DataTestMethod]
        [DataRow("28949", "28049", true, DecisionCodigoPostalGoogle.Corregido)]       // el caso de la incidencia 1540
        [DataRow("28949", "28949", false, DecisionCodigoPostalGoogle.ConfirmadoNuevo)] // CP nuevo de verdad: el de Google
        [DataRow("28949", "28048", false, DecisionCodigoPostalGoogle.SinContrastar)]   // da otro que tampoco tenemos
        [DataRow("28949", null, false, DecisionCodigoPostalGoogle.SinContrastar)]      // no contesta o no encuentra nada
        [DataRow("28949", "26001", true, DecisionCodigoPostalGoogle.SinContrastar)]    // de otra provincia: no se corrige solo
        [DataRow(null, "28049", true, DecisionCodigoPostalGoogle.SinCambios)]
        public void Decidir(string google, string segunda, bool segundaExiste, DecisionCodigoPostalGoogle esperada)
        {
            Assert.AreEqual(esperada, ReglaCodigoPostalGoogle.Decidir(google, segunda, segundaExiste));
        }

        [TestMethod]
        public void CodigoProvincia_LasDosPrimerasCifras()
        {
            Assert.AreEqual("28", ReglaCodigoPostalGoogle.CodigoProvincia("28949"));
            Assert.AreEqual("08", ReglaCodigoPostalGoogle.CodigoProvincia(" 08850 "));
            Assert.IsNull(ReglaCodigoPostalGoogle.CodigoProvincia("A1"));
            Assert.IsNull(ReglaCodigoPostalGoogle.CodigoProvincia(null));
        }

        // ---- El servicio (con la fuente simulada) ----

        [TestMethod]
        public async Task Resolver_Regresion1540_28949PorCoordenadas_SeCorrigeA28049YQuedaRastro()
        {
            var (resolvedor, fuente, rastro) = Resolvedor(porCoordenadas: "28049");

            ResultadoCodigoPostalGoogle r = await resolvedor.Resolver("28949", "ES", 40.507, -3.697, "Avenida de Montecarmelo, 1", "Madrid");

            Assert.AreEqual(DecisionCodigoPostalGoogle.Corregido, r.Decision);
            Assert.AreEqual("28049", r.CodigoPostal);
            Assert.AreEqual("28949", r.CodigoPostalGoogle);
            A.CallTo(() => fuente.CodigoPostalPorCoordenadas(40.507, -3.697)).MustHaveHappenedOnceExactly();
            A.CallTo(() => fuente.CodigoPostalPorDireccion(A<string>._, A<string>._, A<string>._)).MustNotHaveHappened();
            Assert.AreEqual(1, rastro.Count);
            StringAssert.StartsWith(rastro[0], "[CP de Google corregido] 28949 → 28049");
            StringAssert.Contains(rastro[0], "Avenida de Montecarmelo, 1, Madrid");
        }

        [TestMethod]
        public async Task Resolver_SinCoordenadas_PreguntaPorLaDireccionEnSuProvincia()
        {
            var (resolvedor, fuente, _) = Resolvedor(porDireccion: "28049");

            ResultadoCodigoPostalGoogle r = await resolvedor.Resolver("28949", null, null, null, "AV. DE MONTECARMELO, 1", "MADRID");

            Assert.AreEqual("28049", r.CodigoPostal);
            A.CallTo(() => fuente.CodigoPostalPorDireccion("AV. DE MONTECARMELO, 1", "MADRID", "28")).MustHaveHappenedOnceExactly();
            A.CallTo(() => fuente.CodigoPostalPorCoordenadas(A<double>._, A<double>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task Resolver_LasCoordenadasNoDanNada_PruebaConLaDireccion()
        {
            var (resolvedor, fuente, _) = Resolvedor(porCoordenadas: null, porDireccion: "28049");

            ResultadoCodigoPostalGoogle r = await resolvedor.Resolver("28949", "ES", 40.507, -3.697, "Avenida de Montecarmelo, 1", "Madrid");

            Assert.AreEqual("28049", r.CodigoPostal);
            A.CallTo(() => fuente.CodigoPostalPorDireccion(A<string>._, A<string>._, A<string>._)).MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public async Task Resolver_ElDeGoogleExiste_NoSeTocaNiSePreguntaANadie()
        {
            var (resolvedor, fuente, rastro) = Resolvedor(porCoordenadas: "28001");

            ResultadoCodigoPostalGoogle r = await resolvedor.Resolver("28049", "ES", 40.507, -3.697, "Avenida de Montecarmelo, 1", "Madrid");

            Assert.AreEqual(DecisionCodigoPostalGoogle.SinCambios, r.Decision);
            Assert.AreEqual("28049", r.CodigoPostal);
            A.CallTo(fuente).Where(c => c.Method.Name != "get_Nombre").MustNotHaveHappened();
            Assert.AreEqual(0, rastro.Count);
        }

        [TestMethod]
        public async Task Resolver_Extranjero_ComoHoySinPreguntar()
        {
            var (resolvedor, fuente, rastro) = Resolvedor(porCoordenadas: "28049");

            ResultadoCodigoPostalGoogle r = await resolvedor.Resolver("4480-670", "PT", 41.35, -8.74, "Rua da Praia 1", "Vila do Conde");

            Assert.AreEqual(DecisionCodigoPostalGoogle.SinCambios, r.Decision);
            Assert.AreEqual("4480-670", r.CodigoPostal);
            A.CallTo(fuente).Where(c => c.Method.Name != "get_Nombre").MustNotHaveHappened();
            Assert.AreEqual(0, rastro.Count);
        }

        [TestMethod]
        public async Task Resolver_LaSegundaFuenteConfirmaElDeGoogle_SeAceptaSinRastro()
        {
            var (resolvedor, _, rastro) = Resolvedor(porCoordenadas: "28949");

            ResultadoCodigoPostalGoogle r = await resolvedor.Resolver("28949", "ES", 40.507, -3.697, "Avenida de Montecarmelo, 1", "Madrid");

            Assert.AreEqual(DecisionCodigoPostalGoogle.ConfirmadoNuevo, r.Decision);
            Assert.AreEqual("28949", r.CodigoPostal);
            Assert.AreEqual(0, rastro.Count);
        }

        [TestMethod]
        public async Task Resolver_DaOtroQueTampocoTenemos_SeSigueConElDeGoogleYQuedaRastro()
        {
            var (resolvedor, _, rastro) = Resolvedor(porCoordenadas: "28048");

            ResultadoCodigoPostalGoogle r = await resolvedor.Resolver("28949", "ES", 40.507, -3.697, "Avenida de Montecarmelo, 1", "Madrid");

            Assert.AreEqual(DecisionCodigoPostalGoogle.SinContrastar, r.Decision);
            Assert.AreEqual("28949", r.CodigoPostal);
            StringAssert.StartsWith(rastro.Single(), "[CP de Google sin contrastar] 28949");
            StringAssert.Contains(rastro.Single(), "28048, que tampoco está en la tabla");
        }

        [TestMethod]
        public async Task Resolver_NoContesta_SeSigueConElDeGoogleYQuedaRastro()
        {
            IFuenteCodigoPostal fuente = A.Fake<IFuenteCodigoPostal>();
            A.CallTo(() => fuente.Nombre).Returns("CartoCiudad");
            A.CallTo(() => fuente.CodigoPostalPorCoordenadas(A<double>._, A<double>._)).ThrowsAsync(new System.Net.Http.HttpRequestException("503"));
            A.CallTo(() => fuente.CodigoPostalPorDireccion(A<string>._, A<string>._, A<string>._)).ThrowsAsync(new System.Net.Http.HttpRequestException("503"));
            var rastro = new List<string>();
            var resolvedor = new ResolvedorCodigoPostal(fuente, Tabla(), rastro.Add);

            ResultadoCodigoPostalGoogle r = await resolvedor.Resolver("28949", "ES", 40.507, -3.697, "Avenida de Montecarmelo, 1", "Madrid");

            Assert.AreEqual(DecisionCodigoPostalGoogle.SinContrastar, r.Decision);
            Assert.AreEqual("28949", r.CodigoPostal);
            StringAssert.StartsWith(rastro.Single(), "[CP de Google sin contrastar] 28949");
            StringAssert.Contains(rastro.Single(), "CartoCiudad no contesta (503)");
        }

        [TestMethod]
        public async Task Resolver_TiempoAgotado_NoEsperaMasYSeSigueConElDeGoogle()
        {
            IFuenteCodigoPostal fuente = A.Fake<IFuenteCodigoPostal>();
            A.CallTo(() => fuente.Nombre).Returns("CartoCiudad");
            A.CallTo(() => fuente.CodigoPostalPorCoordenadas(A<double>._, A<double>._)).Returns(new TaskCompletionSource<string>().Task); // nunca contesta
            var rastro = new List<string>();
            var resolvedor = new ResolvedorCodigoPostal(fuente, Tabla(), rastro.Add, TimeSpan.FromMilliseconds(50));

            var reloj = System.Diagnostics.Stopwatch.StartNew();
            ResultadoCodigoPostalGoogle r = await resolvedor.Resolver("28949", "ES", 40.507, -3.697, null, null);

            Assert.IsTrue(reloj.ElapsedMilliseconds < 3000);
            Assert.AreEqual(DecisionCodigoPostalGoogle.SinContrastar, r.Decision);
            Assert.AreEqual("28949", r.CodigoPostal);
            StringAssert.Contains(rastro.Single(), "tiempo agotado");
        }

        [TestMethod]
        public async Task Resolver_FallaLaTabla_NoLanzaYQuedaComoHoy()
        {
            var (resolvedor, fuente, _) = Resolvedor(porCoordenadas: "28049",
                tabla: cp => throw new InvalidOperationException("sin BD"));

            ResultadoCodigoPostalGoogle r = await resolvedor.Resolver("28949", "ES", 40.507, -3.697, null, null);

            Assert.AreEqual(DecisionCodigoPostalGoogle.SinCambios, r.Decision);
            Assert.AreEqual("28949", r.CodigoPostal);
            A.CallTo(() => fuente.CodigoPostalPorCoordenadas(A<double>._, A<double>._)).MustNotHaveHappened();
        }

        // ---- CartoCiudad: lo que devuelve (respuestas reales del 02/12/26, recortadas) ----

        [TestMethod]
        public void CartoCiudad_ParsearInversa_DevuelveElPostalCode()
        {
            const string json = @"{""id"":""13.PV.MUN_280790484802"",""province"":""Madrid"",""provinceCode"":""28"",""muni"":""Madrid"",""type"":""portal"",""address"":""MONASTERIO DE EL ESCORIAL"",""postalCode"":""28049"",""poblacion"":""Madrid"",""portalNumber"":73}";

            Assert.AreEqual("28049", FuenteCodigoPostalCartoCiudad.ParsearInversa(json));
            Assert.IsNull(FuenteCodigoPostalCartoCiudad.ParsearInversa(null), "204 sin cuerpo: nada");
            Assert.IsNull(FuenteCodigoPostalCartoCiudad.ParsearInversa(@"{""postalCode"":""""}"));
        }

        [TestMethod]
        public void CartoCiudad_ParsearCandidatos_ElPrimeroDeLaProvincia()
        {
            // «Calle Mayor 1, Algete»: también sale la calle Mayor de La Rioja.
            const string json = @"[{""province"":""La Rioja"",""provinceCode"":""26"",""type"":""portal"",""address"":""CALLE MAYOR 1, Algete"",""postalCode"":""26001""},
                                   {""province"":""Madrid"",""provinceCode"":""28"",""type"":""portal"",""address"":""CALLE MAYOR 1, Algete"",""postalCode"":""28110""}]";

            Assert.AreEqual("28110", FuenteCodigoPostalCartoCiudad.ParsearCandidatos(json, "28"));
            Assert.AreEqual("26001", FuenteCodigoPostalCartoCiudad.ParsearCandidatos(json, null));
            Assert.IsNull(FuenteCodigoPostalCartoCiudad.ParsearCandidatos("[]", "28"));
            Assert.IsNull(FuenteCodigoPostalCartoCiudad.ParsearCandidatos(json, "08"));
        }

        [TestMethod]
        public void CartoCiudad_TextoBusqueda_SinCodigoPostal()
        {
            Assert.AreEqual("Avenida de Montecarmelo, 1, Madrid", FuenteCodigoPostalCartoCiudad.TextoBusqueda(" Avenida de Montecarmelo, 1 ", "Madrid"));
            Assert.AreEqual("Avenida de Montecarmelo, 1", FuenteCodigoPostalCartoCiudad.TextoBusqueda("Avenida de Montecarmelo, 1", null));
            Assert.IsNull(FuenteCodigoPostalCartoCiudad.TextoBusqueda("  ", "Madrid"));
        }

        // ---- En el origen: GET api/Direcciones/Detalle y DesdeCoordenadas ----

        private static DireccionDetalleDTO DetalleMontecarmelo(string cp) => new DireccionDetalleDTO
        {
            Calle = "Avenida de Montecarmelo",
            Numero = "1",
            CodigoPostal = cp,
            Poblacion = "Madrid",
            Provincia = "Madrid",
            Pais = "España",
            PaisIso = "ES",
            DireccionCalleNumero = "Avenida de Montecarmelo, 1",
            DireccionFormateada = $"Av. de Montecarmelo, 1, {cp} Madrid, España",
            Latitud = 40.502,
            Longitud = -3.6976
        };

        [TestMethod]
        public async Task GetDetalle_Regresion1540_DevuelveEl28049YElDeGoogleAparte()
        {
            IServicioDireccionesGoogle google = A.Fake<IServicioDireccionesGoogle>();
            A.CallTo(() => google.LeerDetalle("ChIJmontecarmelo", "t")).Returns(DetalleMontecarmelo("28949"));
            var (resolvedor, fuente, _) = Resolvedor(porCoordenadas: "28049");
            var controller = new DireccionesController(google, resolvedor);

            var r = await controller.GetDetalle("ChIJmontecarmelo", "t") as OkNegotiatedContentResult<DireccionDetalleDTO>;

            Assert.AreEqual("28049", r.Content.CodigoPostal);
            Assert.AreEqual("28949", r.Content.CodigoPostalGoogle);
            Assert.AreEqual("Av. de Montecarmelo, 1, 28049 Madrid, España", r.Content.DireccionFormateada);
            A.CallTo(() => fuente.CodigoPostalPorCoordenadas(40.502, -3.6976)).MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public async Task GetDetalle_CpQueExiste_SinCodigoPostalGoogle()
        {
            IServicioDireccionesGoogle google = A.Fake<IServicioDireccionesGoogle>();
            A.CallTo(() => google.LeerDetalle("ChIJmontecarmelo", null)).Returns(DetalleMontecarmelo("28049"));
            var (resolvedor, _, _) = Resolvedor(porCoordenadas: "28001");
            var controller = new DireccionesController(google, resolvedor);

            var r = await controller.GetDetalle("ChIJmontecarmelo") as OkNegotiatedContentResult<DireccionDetalleDTO>;

            Assert.AreEqual("28049", r.Content.CodigoPostal);
            Assert.IsNull(r.Content.CodigoPostalGoogle);
        }

        [TestMethod]
        public async Task GetDesdeCoordenadas_ContrastaConLasCoordenadasDelMovil()
        {
            IServicioDireccionesGoogle google = A.Fake<IServicioDireccionesGoogle>();
            A.CallTo(() => google.LeerDesdeCoordenadas(40.507, -3.697)).Returns(DetalleMontecarmelo("28949"));
            var (resolvedor, fuente, _) = Resolvedor(porCoordenadas: "28049");
            var controller = new DireccionesController(google, resolvedor);

            var r = await controller.GetDesdeCoordenadas(40.507, -3.697) as OkNegotiatedContentResult<DireccionDetalleDTO>;

            Assert.AreEqual("28049", r.Content.CodigoPostal);
            Assert.AreEqual("28949", r.Content.CodigoPostalGoogle);
            A.CallTo(() => fuente.CodigoPostalPorCoordenadas(40.507, -3.697)).MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public void ParsearDetalle_LeeLasCoordenadasPeroNoSalenEnLaRespuesta()
        {
            string json = @"{ ""status"": ""OK"", ""result"": {
                ""formatted_address"": ""Av. de Montecarmelo, 1, 28049 Madrid, España"",
                ""geometry"": { ""location"": { ""lat"": 40.502, ""lng"": -3.6976 } },
                ""address_components"": [ { ""long_name"": ""28049"", ""types"": [""postal_code""] } ] } }";

            DireccionDetalleDTO detalle = ServicioDireccionesGoogle.ParsearDetalle(json);

            Assert.AreEqual(40.502, detalle.Latitud);
            Assert.AreEqual(-3.6976, detalle.Longitud);
            string serializado = Newtonsoft.Json.JsonConvert.SerializeObject(detalle);
            Assert.IsFalse(serializado.Contains("Latitud"));
        }

        // ---- La red: alta, modificación y ComprobarDatosGenerales ----

        internal static IServicioGestorClientes ServicioCon28049()
        {
            IServicioGestorClientes servicio = A.Fake<IServicioGestorClientes>();
            A.CallTo(() => servicio.BuscarCodigoPostal(A<string>._, A<string>._)).Returns(Task.FromResult<CodigoPostal>(null));
            A.CallTo(() => servicio.BuscarCodigoPostal(A<string>._, "28049"))
                .Returns(new CodigoPostal { Empresa = "1", Número = "28049", Descripción = "MADRID", Provincia = "MADRID", Ruta = "FW", Vendedor = "AL", Pais = "ES" });
            A.CallTo(() => servicio.CalcularSiguienteContacto(A<string>._, A<string>._)).Returns("0");
            A.CallTo(() => servicio.VendedoresTelefonicos()).Returns(new List<string>());
            return servicio;
        }

        internal static GestorClientes Gestor(IServicioGestorClientes servicio, IResolvedorCodigoPostal resolvedor)
            => new GestorClientes(servicio, A.Fake<IServicioAgencias>(), new SincronizacionEventWrapper(A.Fake<ISincronizacionEventPublisher>()))
            {
                ResolvedorCodigoPostal = resolvedor
            };

        [TestMethod]
        public async Task AsegurarCodigoPostal_Regresion1540_NoCreaEl28949YDevuelveEl28049()
        {
            IServicioGestorClientes servicio = ServicioCon28049();
            var (resolvedor, fuente, _) = Resolvedor(porDireccion: "28049");
            NVEntities db = A.Fake<NVEntities>();

            (CodigoPostal cp, bool esNuevo) = await Gestor(servicio, resolvedor).AsegurarCodigoPostal(db, "1", "28949", "Madrid", "Madrid", "ES", direccionVerificada: true, direccion: "AV. DE MONTECARMELO, 1");

            Assert.IsFalse(esNuevo);
            Assert.AreEqual("28049", cp.Número);
            A.CallTo(() => db.CodigosPostales.Add(A<CodigoPostal>._)).MustNotHaveHappened();
            A.CallTo(() => fuente.CodigoPostalPorDireccion("AV. DE MONTECARMELO, 1", "Madrid", "28")).MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public async Task AsegurarCodigoPostal_SinContrastar_SeCreaComoHoy()
        {
            IServicioGestorClientes servicio = ServicioCon28049();
            A.CallTo(() => servicio.RutaMasFrecuenteProvincia(A<string>._, A<string>._)).Returns("FW");
            var (resolvedor, _, rastro) = Resolvedor(porDireccion: null);
            NVEntities db = A.Fake<NVEntities>();

            (CodigoPostal cp, bool esNuevo) = await Gestor(servicio, resolvedor).AsegurarCodigoPostal(db, "1", "28949", "Madrid", "Madrid", "ES", direccionVerificada: true, direccion: "AV. DE MONTECARMELO, 1");

            Assert.IsTrue(esNuevo);
            Assert.AreEqual("28949", cp.Número);
            A.CallTo(() => db.CodigosPostales.Add(cp)).MustHaveHappenedOnceExactly();
            StringAssert.StartsWith(rastro.Single(), "[CP de Google sin contrastar] 28949");
        }

        [TestMethod]
        public async Task AltaCliente_Regresion1540_LaFichaNaceConEl28049()
        {
            IServicioGestorClientes servicio = ServicioCon28049();
            var (resolvedor, _, _) = Resolvedor(porDireccion: "28049");
            NVEntities db = A.Fake<NVEntities>();
            var alta = new ClienteCrear
            {
                Cliente = "41999",
                Nombre = "CLIENTE DE PRUEBA",
                Pais = "ES",
                Direccion = "AV. DE MONTECARMELO, 1",
                DireccionVerificada = true,
                CodigoPostal = "28949",
                Poblacion = "MADRID",
                Provincia = "MADRID",
                PersonasContacto = new List<PersonaContactoDTO>()
            };

            Cliente cliente = await Gestor(servicio, resolvedor).PrepararClienteCrear(alta, db);

            Assert.AreEqual("28049", cliente.CodPostal);
            Assert.IsNull(cliente.CódigosPostales, "El 28049 ya existe: no se cuelga ni se inserta");
            A.CallTo(() => db.CodigosPostales.Add(A<CodigoPostal>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task ModificarCliente_Regresion1540_LaFichaQuedaConEl28049YSusDatos()
        {
            IServicioGestorClientes servicio = ServicioCon28049();
            Cliente clienteDB = new Cliente
            {
                Empresa = "1", Nº_Cliente = "27120", Contacto = "3", Nombre = "CLIENTE DE PRUEBA", Pais = "ES", CodPostal = "28001",
                DiasEnServir = "11111", Vendedore = new Vendedor { Estado = 0 }, CCCs = new List<CCC>(), PersonasContactoClientes = new List<PersonaContactoCliente>()
            };
            A.CallTo(() => servicio.BuscarCliente(A<NVEntities>._, A<string>._, A<string>._, A<string>._)).Returns(clienteDB);
            var (resolvedor, _, _) = Resolvedor(porDireccion: "28049");
            NVEntities db = A.Fake<NVEntities>();
            var cambio = new ClienteCrear
            {
                Empresa = "1", Cliente = "27120", Contacto = "3", Nombre = "CLIENTE DE PRUEBA", Nif = "12345678Z", DiasEnServir = "11111",
                Direccion = "AV. DE MONTECARMELO, 1", DireccionVerificada = true, CodigoPostal = "28949", Poblacion = "MADRID", Provincia = "MADRID",
                PersonasContacto = new List<PersonaContactoDTO>()
            };

            Cliente resultado = await Gestor(servicio, resolvedor).PrepararClienteModificar(cambio, db);

            Assert.AreEqual("28049", resultado.CodPostal);
            Assert.AreEqual("MADRID", resultado.Población);
            A.CallTo(() => db.CodigosPostales.Add(A<CodigoPostal>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task ComprobarDatosGenerales_Regresion1540_DevuelveLosDatosDel28049()
        {
            IServicioGestorClientes servicio = ServicioCon28049();
            A.CallTo(() => servicio.CogerDatosCodigoPostal("28049"))
                .Returns(new RespuestaDatosGeneralesClientes { CodigoPostal = "28049", Poblacion = "MADRID", Provincia = "MADRID", Ruta = "FW", VendedorEstetica = "AL" });
            var (resolvedor, _, _) = Resolvedor(porDireccion: "28049");

            RespuestaDatosGeneralesClientes r = await Gestor(servicio, resolvedor).ComprobarDatosGenerales(
                "Avenida de Montecarmelo, 1", "28949", "912345678", direccionVerificada: true, pais: "ES", poblacion: "Madrid", provincia: "Madrid");

            Assert.AreEqual("28049", r.CodigoPostal);
            Assert.AreEqual("28949", r.CodigoPostalGoogle);
            Assert.AreEqual("FW", r.Ruta);
            Assert.AreEqual("AL", r.VendedorEstetica, "No el NV del CP inventado");
        }

        [TestMethod]
        public async Task ComprobarDatosGenerales_CpQueExiste_NoPreguntaANadie()
        {
            IServicioGestorClientes servicio = ServicioCon28049();
            A.CallTo(() => servicio.CogerDatosCodigoPostal("28049")).Returns(new RespuestaDatosGeneralesClientes { CodigoPostal = "28049" });
            IResolvedorCodigoPostal resolvedor = A.Fake<IResolvedorCodigoPostal>();

            RespuestaDatosGeneralesClientes r = await Gestor(servicio, resolvedor).ComprobarDatosGenerales(
                "Avenida de Montecarmelo, 1", "28049", "912345678", direccionVerificada: true, pais: "ES");

            Assert.IsNull(r.CodigoPostalGoogle);
            A.CallTo(resolvedor).MustNotHaveHappened();
        }
    }
}
