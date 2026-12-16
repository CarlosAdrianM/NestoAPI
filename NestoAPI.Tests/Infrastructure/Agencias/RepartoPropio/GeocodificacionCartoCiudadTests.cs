using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Infraestructure.Agencias.RepartoPropio;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;
using Nivel = NestoAPI.Infraestructure.Agencias.RepartoPropio.ReglaAceptacionGeocodificacion.Nivel;

namespace NestoAPI.Tests.Infrastructure.Agencias.RepartoPropio
{
    /// <summary>
    /// Incidencia 1699 (Miguel, repartidor): «C/ Marqués de la Valdavia, 3, HERA BEAUTY», 28012 Madrid, que Nominatim ponía en Collado
    /// Villalba. CartoCiudad primero, Nominatim detrás, el centro del CP al final; UNA regla de aceptación para los dos; los cortes de
    /// CartoCiudad; y la revisión, una sola vez, de las que puso Nominatim antes. Sin red: los buscadores son dobles.
    /// </summary>
    [TestClass]
    public class GeocodificacionCartoCiudadTests
    {
        private static readonly DateTime AHORA = new DateTime(2026, 12, 16, 3, 40, 0);

        // ================================================================ la regla

        private static CandidatoGeocodificacion Portal(string calle, int numero, string cp, params string[] municipios)
            => new CandidatoGeocodificacion
            {
                Latitud = 40.4m, Longitud = -3.7m, Calle = calle, Numero = numero, CodigoPostal = cp,
                Tipo = TipoCandidatoGeocodificacion.Portal, Municipios = municipios.ToList()
            };

        private static CandidatoGeocodificacion Via(string calle, string cp, params string[] municipios)
            => new CandidatoGeocodificacion
            {
                Latitud = 40.4m, Longitud = -3.7m, Calle = calle, CodigoPostal = cp, Tipo = TipoCandidatoGeocodificacion.Via, Municipios = municipios.ToList()
            };

        [TestMethod]
        public void Incidencia1699_AbreviaturasDeFichasReales_YCallesQueSeLlamanComoUnTipoDeVia()
        {
            Assert.AreEqual("Calle AMERICO CASTRO 16", DireccionParada.CalleParaBuscar("C/ AMERICO CASTRO Nº 16 LOCAL PELUQUERIA"));
            Assert.AreEqual("Plaza DE LA IGLESIA 16", DireccionParada.CalleParaBuscar("Plz. DE LA IGLESIA, 16 LOCAL"));
            Assert.AreEqual("Carretera DE LA BASE 5", DireccionParada.CalleParaBuscar("CARR. DE LA BASE, 5, LOCAL"));
            Assert.IsTrue(ReglaAceptacionGeocodificacion.MismaCalle("Calle DE LA VIA", "CALLE VIA"));
            Assert.IsFalse(ReglaAceptacionGeocodificacion.MismaCalle("Calle DE LA VIA", "CALLE PARQUE"));
            Assert.IsFalse(ReglaAceptacionGeocodificacion.MismaCalle("Calle DE LA VIA", "GRAN VIA"));
        }

        [TestMethod]
        public void Regla_Valdavia_SoloElPortalDeMadrid_NiColladoVillalbaNiAlcobendas()
        {
            DireccionBuscada buscada = DireccionBuscada.DesdeCalleParaBuscar(
                DireccionParada.CalleParaBuscar("C/ Marqués de la Valdavia, 3, HERA BEAUTY"), "28012", "MADRID");
            Assert.AreEqual("Calle Marqués de la Valdavia", buscada.Calle);
            Assert.AreEqual(3, buscada.Numero);

            CandidatoGeocodificacion villalba = Portal("Calle del Marqués de la Valdavia", 3, "28400", "Collado Villalba");
            CandidatoGeocodificacion alcobendas = Portal("CALLE MARQUES DE LA VALDAVIA 3, Alcobendas", 3, "28100", "Alcobendas");
            CandidatoGeocodificacion madrid = Portal("CALLE MARQUES DE VALDAVIA 3, Madrid", 3, "28012", "Madrid");

            Assert.IsNull(ReglaAceptacionGeocodificacion.Juzgar(buscada, villalba), "Otro CP y otro municipio");
            Assert.IsNull(ReglaAceptacionGeocodificacion.Juzgar(buscada, alcobendas), "Otro CP y otro municipio");
            Assert.AreEqual(Nivel.MismoCpPortalExacto, ReglaAceptacionGeocodificacion.Juzgar(buscada, madrid));
            Assert.AreSame(madrid, ReglaAceptacionGeocodificacion.Elegir(buscada, new[] { villalba, alcobendas, madrid }));
            Assert.IsNull(ReglaAceptacionGeocodificacion.Elegir(buscada, new[] { villalba, alcobendas }), "Lo de Nominatim de hoy: rechazado");
        }

        [TestMethod]
        public void Regla_HomonimosDeOtraProvincia_SeRechazanAunqueSeaElMismoPortal()
        {
            var buscada = new DireccionBuscada("Calle Mayor", 5, "28013", "MADRID");
            Assert.IsNull(ReglaAceptacionGeocodificacion.Juzgar(buscada, Portal("CALLE MAYOR 5, Valencia", 5, "46035", "Valencia")));
            Assert.IsNull(ReglaAceptacionGeocodificacion.Juzgar(buscada, Portal("CALLE MAYOR 5, Vitoria-Gasteiz", 5, "01002", "Vitoria-Gasteiz")));
            // Aunque el municipio se llame igual, otra provincia es otra cosa.
            Assert.IsNull(ReglaAceptacionGeocodificacion.Juzgar(buscada,
                new CandidatoGeocodificacion { Latitud = 1, Longitud = 1, Calle = "CALLE MAYOR", Numero = 5, CodigoPostal = "46035", CodigoProvincia = "46",
                    Tipo = TipoCandidatoGeocodificacion.Portal, Municipios = new List<string> { "Madrid" } }));
        }

        [TestMethod]
        public void Regla_Algete28110De_LaFicha_Y28119Oficial_SoloConElPortalExacto_OSinNumeroConLaCalle()
        {
            var buscada = new DireccionBuscada("Calle Río Tiétar", 11, "28110", "ALGETE");
            Assert.AreEqual(Nivel.MismoMunicipioPortalExacto,
                ReglaAceptacionGeocodificacion.Juzgar(buscada, Portal("CALLE RIO TIETAR (DEL) 11, El Nogal (Algete)", 11, "28119", "Algete", "El Nogal")));
            Assert.IsNull(ReglaAceptacionGeocodificacion.Juzgar(buscada, Portal("CALLE RIO TIETAR (DEL) 13", 13, "28119", "Algete")), "Otro CP: solo el portal exacto");
            Assert.IsNull(ReglaAceptacionGeocodificacion.Juzgar(buscada, Via("CALLE RIO TIETAR (DEL), El Nogal (Algete)", "28119", "Algete")), "Con número, la vía de otro CP no");

            var sinNumero = new DireccionBuscada("Calle Río Tiétar", null, "28110", "ALGETE");
            Assert.AreEqual(Nivel.MismoMunicipioViaSinNumero,
                ReglaAceptacionGeocodificacion.Juzgar(sinNumero, Via("CALLE RIO TIETAR (DEL), El Nogal (Algete)", "28119", "Algete", "El Nogal")));
        }

        [TestMethod]
        public void Regla_LasRozasYVillalba_MismoMunicipio_PeroMadridNoEsLasRozasDeMadrid()
        {
            var buscada = new DireccionBuscada("Calle Camilo José Cela", 2, "28231", "LAS ROZAS");
            Assert.AreEqual(Nivel.MismoMunicipioPortalExacto,
                ReglaAceptacionGeocodificacion.Juzgar(buscada, Portal("CALLE CAMILO JOSE CELA 2", 2, "28232", "Las Rozas de Madrid")));

            Assert.IsTrue(ReglaAceptacionGeocodificacion.MismoMunicipio("LAS ROZAS", "Las Rozas de Madrid"));
            Assert.IsTrue(ReglaAceptacionGeocodificacion.MismoMunicipio("VILLALBA", "Collado Villalba"));
            Assert.IsTrue(ReglaAceptacionGeocodificacion.MismoMunicipio("MÓSTOLES", "Móstoles"));
            Assert.IsFalse(ReglaAceptacionGeocodificacion.MismoMunicipio("MADRID", "Las Rozas de Madrid"));
            Assert.IsFalse(ReglaAceptacionGeocodificacion.MismoMunicipio("TORREJON DE ARDOZ", "Torrejón de la Calzada"));
            Assert.IsFalse(ReglaAceptacionGeocodificacion.MismoMunicipio("MADRID", "Collado Villalba"));
        }

        [TestMethod]
        public void Regla_SinNumero_YMismoCp_ElOrden_PortalExactoPortalVia()
        {
            var buscada = new DireccionBuscada("Calle Mayor", 5, "28013", "MADRID");
            CandidatoGeocodificacion via = Via("CALLE MAYOR, Madrid", "28013", "Madrid");
            CandidatoGeocodificacion otroPortal = Portal("CALLE MAYOR 7, Madrid", 7, "28013", "Madrid");
            CandidatoGeocodificacion exacto = Portal("CALLE MAYOR 5, Madrid", 5, "28013", "Madrid");
            CandidatoGeocodificacion otroCp = Portal("CALLE MAYOR 5, Madrid", 5, "28005", "Madrid");

            List<(CandidatoGeocodificacion Candidato, Nivel Nivel)> orden = ReglaAceptacionGeocodificacion.Ordenar(buscada, new[] { otroCp, via, otroPortal, exacto });
            CollectionAssert.AreEqual(new[] { Nivel.MismoCpPortalExacto, Nivel.MismoCpPortal, Nivel.MismoCpVia, Nivel.MismoMunicipioPortalExacto },
                orden.Select(o => o.Nivel).ToArray());

            var sinNumero = new DireccionBuscada("Calle Mayor", null, "28013", "MADRID");
            Assert.AreEqual(Nivel.MismoCpPortal, ReglaAceptacionGeocodificacion.Juzgar(sinNumero, exacto));
            Assert.AreEqual(Nivel.MismoCpVia, ReglaAceptacionGeocodificacion.Juzgar(sinNumero, via));
        }

        [TestMethod]
        public void Regla_NombreDeLaCalle_HomonimosParcialesNo_TratamientosSi()
        {
            Assert.IsFalse(ReglaAceptacionGeocodificacion.MismaCalle("Calle San José", "CALLE SAN JOSE DE CALASANZ 5, Madrid"));
            Assert.IsTrue(ReglaAceptacionGeocodificacion.MismaCalle("Calle Rubens", "CALLE PINTOR RUBENS 12, Móstoles"));
            Assert.IsTrue(ReglaAceptacionGeocodificacion.MismaCalle("Avenida de España", "AVENIDA ESPAÑA 5"));
            Assert.IsTrue(ReglaAceptacionGeocodificacion.MismaCalle("Calle Marqués de la Valdavia", "Calle del Marqués de la Valdavia"));
            Assert.IsFalse(ReglaAceptacionGeocodificacion.MismaCalle("Calle Mayor", "Calle Menor"));
            Assert.IsFalse(ReglaAceptacionGeocodificacion.MismaCalle("Calle Reina", "Calle Reina Victoria"));

            var buscada = new DireccionBuscada("Calle San José", 5, "28001", "MADRID");
            Assert.IsNull(ReglaAceptacionGeocodificacion.Juzgar(buscada, Portal("CALLE SAN JOSE DE CALASANZ 5", 5, "28001", "Madrid")), "Mismo CP y portal, otra calle");
        }

        [TestMethod]
        public void Regla_CentroComercialOUrbanizacionSinCalle_SeRechaza()
        {
            var buscada = DireccionBuscada.DesdeCalleParaBuscar(DireccionParada.CalleParaBuscar("C.C. Plaza Norte 2, local 15"), "28703", "SAN SEBASTIAN DE LOS REYES");
            var municipio = new CandidatoGeocodificacion { Latitud = 40.5m, Longitud = -3.6m, Calle = "San Sebastián de los Reyes", CodigoPostal = "28703",
                Tipo = TipoCandidatoGeocodificacion.Otro, Municipios = new List<string> { "San Sebastián de los Reyes" } };
            Assert.IsNull(ReglaAceptacionGeocodificacion.Juzgar(buscada, municipio), "Un municipio no es una dirección");
            Assert.IsNull(ReglaAceptacionGeocodificacion.Juzgar(buscada, Via("CALLE NORTE, San Sebastián de los Reyes", "28703", "San Sebastián de los Reyes")),
                "Otra calle con una palabra en común");
            Assert.IsNull(ReglaAceptacionGeocodificacion.Juzgar(new DireccionBuscada(null, null, "28703", "SAN SEBASTIAN DE LOS REYES"), municipio));
        }

        // ================================================================ CartoCiudad y Nominatim: lectura

        private const string JSON_VALDAVIA_CARTOCIUDAD = @"[
 {""id"":""1"",""provinceCode"":""28"",""muni"":""Madrid"",""type"":""portal"",""address"":""CALLE MARQUES DE VALDAVIA 3, Madrid"",""postalCode"":""28012"",
  ""poblacion"":""Madrid"",""lat"":40.406293,""lng"":-3.695782,""portalNumber"":3},
 {""id"":""2"",""provinceCode"":""28"",""muni"":""Alcobendas"",""type"":""portal"",""address"":""CALLE MARQUES DE LA VALDAVIA 3, Alcobendas"",""postalCode"":""28100"",
  ""poblacion"":""Alcobendas"",""lat"":40.53,""lng"":-3.64,""portalNumber"":3}]";

        [TestMethod]
        public async Task CartoCiudad_Valdavia_DaElPortalExactoDe28012_YLaUrlEsLaDelUnicoAcceso()
        {
            var urls = new List<string>();
            var carto = new GeocodificadorCartoCiudad(url => { urls.Add(url); return Task.FromResult(JSON_VALDAVIA_CARTOCIUDAD); });

            ResultadoGeocodificacion r = await carto.Buscar("Calle Marqués de la Valdavia 3", "28012", "MADRID");

            Assert.AreEqual(40.406293m, r.Latitud);
            Assert.AreEqual(-3.695782m, r.Longitud);
            Assert.AreEqual(1, urls.Count);
            Assert.AreEqual("https://www.cartociudad.es/geocoder/api/geocoder/candidates?q=Calle%20Marqu%C3%A9s%20de%20la%20Valdavia%203%2C%20MADRID&limit=10", urls[0]);
        }

        [TestMethod]
        public async Task CartoCiudad_LaViaVieneSinCoordenadas_SePideSuFicha_YSeTomaElPuntoCentral()
        {
            const string candidatos = @"[{""id"":""280090000171"",""provinceCode"":""28"",""muni"":""Algete"",""type"":""callejero"",
                ""address"":""CALLE RIO TIETAR (DEL), El Nogal (Algete)"",""postalCode"":""28119"",""poblacion"":""El Nogal"",""lat"":0.0,""lng"":0.0,""portalNumber"":null}]";
            const string ficha = @"{""id"":""280090000171"",""type"":""callejero"",""lat"":0.0,""lng"":0.0,
                ""geom"":""MULTILINESTRING((-3.5220 40.5986,-3.5216 40.5986),(-3.5213 40.5987,-3.5208 40.5987))""}";
            var urls = new List<string>();
            var carto = new GeocodificadorCartoCiudad(url => { urls.Add(url); return Task.FromResult(url.Contains("/find?") ? ficha : candidatos); });

            ResultadoGeocodificacion r = await carto.Buscar("Calle Río Tiétar", "28119", "Algete");

            Assert.AreEqual(2, urls.Count);
            StringAssert.Contains(urls[1], "find?id=280090000171&type=callejero");
            Assert.AreEqual(40.5987m, r.Latitud);
            Assert.AreEqual(-3.5213m, r.Longitud);
        }

        [TestMethod]
        public void CartoCiudad_LeerCandidatos_FormaComun()
        {
            List<CandidatoGeocodificacion> c = GeocodificadorCartoCiudad.LeerCandidatos(JSON_VALDAVIA_CARTOCIUDAD);
            Assert.AreEqual(2, c.Count);
            Assert.AreEqual(TipoCandidatoGeocodificacion.Portal, c[0].Tipo);
            Assert.AreEqual(3, c[0].Numero);
            Assert.AreEqual("28012", c[0].CodigoPostal);
            Assert.AreEqual("28", c[0].CodigoProvincia);
            Assert.IsTrue(c[0].TieneCoordenadas);
            Assert.AreEqual(0, GeocodificadorCartoCiudad.LeerCandidatos("[]").Count);
            Assert.AreEqual(0, GeocodificadorCartoCiudad.LeerCandidatos(null).Count, "204 sin cuerpo");
        }

        [TestMethod]
        public void Nominatim_ConAddressdetails_LaRegla_RechazaColladoVillalba()
        {
            const string json = @"[{""lat"":""40.631983"",""lon"":""-4.002992"",""address"":{""house_number"":""3"",""road"":""Calle del Marqués de la Valdavia"",
                ""town"":""Collado Villalba"",""postcode"":""28400"",""state"":""Comunidad de Madrid""}}]";
            List<CandidatoGeocodificacion> c = GeocodificadorNominatim.LeerCandidatos(json);
            Assert.AreEqual(TipoCandidatoGeocodificacion.Portal, c[0].Tipo);
            Assert.AreEqual(3, c[0].Numero);
            Assert.AreEqual("28400", c[0].CodigoPostal);
            CollectionAssert.Contains(c[0].Municipios, "Collado Villalba");
            Assert.IsNull(ReglaAceptacionGeocodificacion.Elegir(new DireccionBuscada("Calle Marqués de la Valdavia", 3, "28012", "MADRID"), c));
            Assert.IsNotNull(ReglaAceptacionGeocodificacion.Elegir(new DireccionBuscada("Calle Marqués de la Valdavia", 3, "28400", "COLLADO VILLALBA"), c));
        }

        // ================================================================ el orden de los buscadores y los cortes

        private static ServicioGeocodificacion Servicio(Repositorio repo, Buscador carto, Buscador nominatim)
            => new ServicioGeocodificacion(repo, nominatim, ahora: () => AHORA, primero: carto);

        [TestMethod]
        public async Task Orden_CartoCiudad_LuegoNominatim_LuegoElCentroDelCp_LuegoNoEncontrada()
        {
            var repo = new Repositorio();
            var carto = new Buscador("CartoCiudad");
            var nominatim = new Buscador("Nominatim");
            var deCarto = new DireccionParada("C/ Marqués de la Valdavia, 3, HERA BEAUTY", "28012", "MADRID");
            var deNominatim = new DireccionParada("Calle Solo OSM, 1", "28001", "Madrid");
            var soloCp = new DireccionParada("Calle Ninguna, 1", "28002", "Madrid");
            var nada = new DireccionParada("Calle Nada, 1", "99999", "Atlántida");
            carto.Respuestas[("Calle Marqués de la Valdavia 3", "28012")] = new ResultadoGeocodificacion { Latitud = 40.406293m, Longitud = -3.695782m };
            nominatim.Respuestas[("Calle Solo OSM 1", "28001")] = new ResultadoGeocodificacion { Latitud = 40.41m, Longitud = -3.70m };
            nominatim.Respuestas[(null, "28002")] = new ResultadoGeocodificacion { Latitud = 40.42m, Longitud = -3.71m };

            Assert.AreEqual(4, await Servicio(repo, carto, nominatim).Geocodificar(new[] { deCarto, deNominatim, soloCp, nada }, 10));

            Assert.AreEqual("CartoCiudad", repo.Filas[deCarto.Clave].Fuente);
            Assert.AreEqual(ResultadoGeocodificacion.PRECISION_DIRECCION, repo.Filas[deCarto.Clave].Precision);
            Assert.AreEqual(40.406293m, repo.Filas[deCarto.Clave].Latitud);
            Assert.IsFalse(nominatim.Peticiones.Any(p => p.Item2 == "28012"), "Si CartoCiudad la da, Nominatim ni se pregunta");
            Assert.AreEqual("NominatimDefinitiva", repo.Filas[deNominatim.Clave].Fuente);
            Assert.AreEqual(ResultadoGeocodificacion.PRECISION_DIRECCION, repo.Filas[deNominatim.Clave].Precision);
            Assert.AreEqual("NominatimDefinitiva", repo.Filas[soloCp.Clave].Fuente);
            Assert.AreEqual(ResultadoGeocodificacion.PRECISION_CODIGO_POSTAL, repo.Filas[soloCp.Clave].Precision);
            Assert.AreEqual(ResultadoGeocodificacion.PRECISION_NO_ENCONTRADA, repo.Filas[nada.Clave].Precision);
            Assert.IsNull(repo.Filas[nada.Clave].Latitud);
            Assert.IsFalse(carto.Peticiones.Any(p => p.Item1 == null), "CartoCiudad no busca el centro del CP");
        }

        [TestMethod]
        public async Task Corte_CartoCiudadNoResponde_NominatimEnEsaPasada_Provisional_UnaSolaLlamada_YNuncaNoEncontrada()
        {
            var repo = new Repositorio();
            var carto = new Buscador("CartoCiudad") { Fallar = true };
            var nominatim = new Buscador("Nominatim");
            var a = new DireccionParada("Calle A, 1", "28001", "Madrid");
            var b = new DireccionParada("Calle B, 2", "28002", "Madrid");
            var c = new DireccionParada("Calle C, 3", "28003", "Madrid");
            nominatim.Respuestas[("Calle A 1", "28001")] = new ResultadoGeocodificacion { Latitud = 40.41m, Longitud = -3.70m };
            nominatim.Respuestas[(null, "28002")] = new ResultadoGeocodificacion { Latitud = 40.42m, Longitud = -3.71m };

            Assert.AreEqual(2, await Servicio(repo, carto, nominatim).Geocodificar(new[] { a, b, c }, 10));

            Assert.AreEqual(1, carto.Llamadas, "Caído: no se le vuelve a llamar en la pasada");
            Assert.AreEqual("NominatimProvisional", repo.Filas[a.Clave].Fuente);
            Assert.AreEqual("NominatimProvisional", repo.Filas[b.Clave].Fuente);
            Assert.AreEqual(ResultadoGeocodificacion.PRECISION_CODIGO_POSTAL, repo.Filas[b.Clave].Precision, "Nunca sin coordenadas: el centro del CP");
            Assert.IsFalse(repo.Filas.ContainsKey(c.Clave), "Un corte no se apunta como «no encontrada»");
        }

        [TestMethod]
        public async Task Corte_NominatimNoResponde_ParaSinApuntar_ComoAntes()
        {
            var repo = new Repositorio();
            var carto = new Buscador("CartoCiudad");
            var nominatim = new Buscador("Nominatim") { Fallar = true };
            Assert.AreEqual(0, await Servicio(repo, carto, nominatim).Geocodificar(new[] { new DireccionParada("Calle A, 1", "28001", "Madrid") }, 10));
            Assert.AreEqual(0, repo.Filas.Count);
        }

        // ================================================================ la revisión de las antiguas

        private static CoordenadasEnCache Fila(DireccionParada d, string fuente, string precision = "Direccion", decimal? lat = 40.631983m, decimal? lon = -4.002992m, int diasAtras = 30)
            => new CoordenadasEnCache
            {
                Clave = d.Clave, Direccion = d.Direccion, CodigoPostal = d.CodigoPostal, Poblacion = d.Poblacion, Latitud = lat, Longitud = lon,
                Precision = precision, Fuente = fuente, Fecha = AHORA.AddDays(-diasAtras)
            };

        [TestMethod]
        public async Task Revision_LasAntiguasDeNominatimYLasProvisionales_UnaVez_SinBucle_YNuncaSinCoordenadas()
        {
            var repo = new Repositorio();
            var carto = new Buscador("CartoCiudad");
            var nominatim = new Buscador("Nominatim");
            var valdavia = new DireccionParada("C/ Marqués de la Valdavia, 3, HERA BEAUTY", "28012", "MADRID");
            var cpCentro = new DireccionParada("Calle Rara, 9", "28002", "Madrid");
            var nada = new DireccionParada("Calle Nada, 1", "99999", "Atlántida");
            var provisional = new DireccionParada("Calle Provisional, 4", "28004", "Madrid");
            var deCarto = new DireccionParada("Calle Buena, 1", "28005", "Madrid");
            var definitiva = new DireccionParada("Calle Hecha, 1", "28006", "Madrid");
            repo.Guardar(Fila(valdavia, "Nominatim", diasAtras: 40)).Wait();
            repo.Guardar(Fila(cpCentro, "Nominatim", diasAtras: 39)).Wait();
            repo.Guardar(Fila(nada, "Nominatim", diasAtras: 38)).Wait();
            repo.Guardar(Fila(provisional, "NominatimProvisional", diasAtras: 1)).Wait();
            repo.Guardar(Fila(deCarto, "CartoCiudad")).Wait();
            repo.Guardar(Fila(definitiva, "NominatimDefinitiva")).Wait();
            carto.Respuestas[("Calle Marqués de la Valdavia 3", "28012")] = new ResultadoGeocodificacion { Latitud = 40.406293m, Longitud = -3.695782m };
            carto.Respuestas[("Calle Provisional 4", "28004")] = new ResultadoGeocodificacion { Latitud = 40.44m, Longitud = -3.72m };
            nominatim.Respuestas[(null, "28002")] = new ResultadoGeocodificacion { Latitud = 40.42m, Longitud = -3.71m };
            ServicioGeocodificacion servicio = Servicio(repo, carto, nominatim);

            Assert.AreEqual(4, await servicio.Revisar(100));

            Assert.AreEqual("CartoCiudad", repo.Filas[valdavia.Clave].Fuente);
            Assert.AreEqual(40.406293m, repo.Filas[valdavia.Clave].Latitud, "Ya no en Collado Villalba");
            Assert.AreEqual("NominatimDefinitiva", repo.Filas[cpCentro.Clave].Fuente);
            Assert.AreEqual(ResultadoGeocodificacion.PRECISION_CODIGO_POSTAL, repo.Filas[cpCentro.Clave].Precision, "La vieja no pasa la regla: el centro del CP");
            Assert.AreEqual(40.42m, repo.Filas[cpCentro.Clave].Latitud);
            Assert.AreEqual(ResultadoGeocodificacion.PRECISION_CODIGO_POSTAL, repo.Filas[nada.Clave].Precision, "Ni calle ni CP: las de antes, como aproximadas");
            Assert.AreEqual(40.631983m, repo.Filas[nada.Clave].Latitud);
            Assert.AreEqual("NominatimDefinitiva", repo.Filas[nada.Clave].Fuente);
            Assert.AreEqual("CartoCiudad", repo.Filas[provisional.Clave].Fuente);
            Assert.AreEqual(AHORA.AddDays(-30), repo.Filas[deCarto.Clave].Fecha, "Las de CartoCiudad no se tocan");
            Assert.AreEqual(AHORA.AddDays(-30), repo.Filas[definitiva.Clave].Fecha, "Las definitivas no se tocan");

            int llamadas = carto.Llamadas;
            Assert.AreEqual(0, await servicio.Revisar(100), "Una sola vez cada una: no hay bucle");
            Assert.AreEqual(llamadas, carto.Llamadas);
        }

        [TestMethod]
        public async Task Revision_ConTope_LasMasAntiguasPrimero_YSiCartoCiudadSeCae_ParaSinTocarNada()
        {
            var repo = new Repositorio();
            var carto = new Buscador("CartoCiudad");
            var nominatim = new Buscador("Nominatim");
            List<DireccionParada> antiguas = Enumerable.Range(1, 5).Select(i => new DireccionParada($"Calle {i}, 1", "2800" + i, "Madrid")).ToList();
            for (int i = 0; i < antiguas.Count; i++)
            {
                repo.Guardar(Fila(antiguas[i], "Nominatim", diasAtras: 50 - i)).Wait();
            }
            ServicioGeocodificacion servicio = Servicio(repo, carto, nominatim);

            Assert.AreEqual(2, await servicio.Revisar(2));
            Assert.AreEqual("NominatimDefinitiva", repo.Filas[antiguas[0].Clave].Fuente);
            Assert.AreEqual("NominatimDefinitiva", repo.Filas[antiguas[1].Clave].Fuente);
            Assert.AreEqual("Nominatim", repo.Filas[antiguas[2].Clave].Fuente);

            carto.Fallar = true;
            Assert.AreEqual(0, await servicio.Revisar(10));
            Assert.AreEqual(1, carto.Llamadas - 2, "Una llamada fallida y para");
            Assert.AreEqual("Nominatim", repo.Filas[antiguas[2].Clave].Fuente, "Se queda como estaba");
            Assert.AreEqual(40.631983m, repo.Filas[antiguas[2].Clave].Latitud);
            Assert.AreEqual(4, nominatim.Peticiones.Count, "Ni se pregunta a Nominatim en la revisión con CartoCiudad caído");
        }

        [TestMethod]
        public async Task Revision_SinCartoCiudad_NoHaceNada()
        {
            var repo = new Repositorio();
            var d = new DireccionParada("Calle 1, 1", "28001", "Madrid");
            repo.Guardar(Fila(d, "Nominatim")).Wait();
            Assert.AreEqual(0, await new ServicioGeocodificacion(repo, new Buscador("Nominatim"), ahora: () => AHORA).Revisar(10));
            Assert.AreEqual("Nominatim", repo.Filas[d.Clave].Fuente);
        }

        // ================================================================ dobles

        private class Repositorio : IRepositorioCoordenadas
        {
            public readonly Dictionary<string, CoordenadasEnCache> Filas = new Dictionary<string, CoordenadasEnCache>();

            public bool ScriptAplicado() => true;

            public Task<List<CoordenadasEnCache>> Leer(IReadOnlyCollection<string> claves)
                => Task.FromResult(Filas.Values.Where(f => claves.Contains(f.Clave)).ToList());

            public Task Guardar(CoordenadasEnCache fila)
            {
                Filas[fila.Clave] = fila;
                return Task.CompletedTask;
            }

            public Task<List<CoordenadasEnCache>> LeerPorFuente(IReadOnlyCollection<string> fuentes, int maximo)
                => Task.FromResult(Filas.Values.Where(f => fuentes.Contains(f.Fuente)).OrderBy(f => f.Fecha).Take(maximo).ToList());
        }

        private class Buscador : IGeocodificador
        {
            public Buscador(string fuente)
            {
                Fuente = fuente;
            }

            public readonly Dictionary<(string, string), ResultadoGeocodificacion> Respuestas = new Dictionary<(string, string), ResultadoGeocodificacion>();
            public readonly List<(string, string)> Peticiones = new List<(string, string)>();
            public bool Fallar;
            public int Llamadas;

            public string Fuente { get; }

            public Task<ResultadoGeocodificacion> Buscar(string calle, string codigoPostal, string poblacion)
            {
                Llamadas++;
                if (Fallar)
                {
                    throw new HttpRequestException(Fuente + " caído");
                }
                Peticiones.Add((calle, codigoPostal));
                return Task.FromResult(Respuestas.TryGetValue((calle, codigoPostal), out ResultadoGeocodificacion r) ? r : null);
            }
        }
    }
}
