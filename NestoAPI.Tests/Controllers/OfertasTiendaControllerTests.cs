using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Controllers;
using NestoAPI.Infraestructure;
using NestoAPI.Infraestructure.Sincronizacion.OfertasTienda;
using NestoAPI.Models;
using NestoAPI.Tests.Infrastructure.Sincronizacion;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Security.Claims;
using System.Threading.Tasks;
using System.Web.Http;
using System.Web.Http.Results;
using static NestoAPI.Tests.Infrastructure.Sincronizacion.DatosOfertasTienda;

namespace NestoAPI.Tests.Controllers
{
    /// <summary>NestoAPI#877: vista previa, reenvío completo troceado y carga inicial de la audiencia de las ofertas de la tienda.</summary>
    [TestClass]
    public class OfertasTiendaControllerTests
    {
        private static readonly DateTime HOY = new DateTime(2026, 12, 9);
        private static readonly DateTime FIN_DE_ANNO = new DateTime(2026, 12, 31);

        private FuenteOfertasTiendaFalsa fuente;
        private RepositorioAudienciaOfertaFalso audiencias;
        private ProgramadorOfertasTiendaFalso programador;
        private List<List<int>> encolados;
        private bool encendida;
        private OfertasTiendaController controller;

        [TestInitialize]
        public void Inicializar()
        {
            fuente = new FuenteOfertasTiendaFalsa();
            fuente.Ofertas.AddRange(new[]
            {
                Oferta(1, "44724", hasta: FIN_DE_ANNO, audiencia: 0),
                Oferta(2, familia: "Lisap", hasta: FIN_DE_ANNO, audiencia: 0),
                Oferta(3, "44725", hasta: FIN_DE_ANNO, audiencia: 1),
                Oferta(4, "44726", hasta: FIN_DE_ANNO, audiencia: 0, denegar: true),
                Oferta(5, "44727", audiencia: 0)
            });
            fuente.ProductosEnBD.AddRange(new[] { Producto("44724"), Producto("44725"), Producto("40400"), Producto("40396") });
            audiencias = new RepositorioAudienciaOfertaFalso();
            audiencias.Audiencias[3] = 1;
            programador = new ProgramadorOfertasTiendaFalso();
            encolados = new List<List<int>>();
            encendida = true;
            controller = Crear(Constantes.GruposSeguridad.DIRECCION);
        }

        private OfertasTiendaController Crear(string grupo)
        {
            return new OfertasTiendaController(null, fuente, audiencias, programador,
                (empresa, ids, usuario) => { encolados.Add(ids); return "job" + encolados.Count; }, () => encendida)
            {
                User = Usuario(grupo),
                Hoy = () => HOY
            };
        }

        private static ClaimsPrincipal Usuario(string grupo)
        {
            ClaimsIdentity identidad = new ClaimsIdentity(new[] { new Claim(ClaimTypes.Name, "prueba") }, "Test");
            if (grupo != null)
            {
                identidad.AddClaim(new Claim(ClaimTypes.Role, "NUEVAVISION\\" + grupo));
            }
            return new ClaimsPrincipal(identidad);
        }

        private static T Contenido<T>(IHttpActionResult r) => ((OkNegotiatedContentResult<T>)r).Content;

        private static HttpStatusCode Estado(IHttpActionResult r) => ((NegotiatedContentResult<string>)r).StatusCode;

        // ------------------------------------------------------------------
        // Vista previa
        // ------------------------------------------------------------------

        [TestMethod]
        public async Task VistaPrevia_SoloLectura_FuncionaConLaPublicacionApagada()
        {
            encendida = false;
            controller = Crear("Vendedores");

            VistaPreviaOfertasTiendaDTO vista = Contenido<VistaPreviaOfertasTiendaDTO>(await controller.GetVistaPrevia());

            Assert.IsFalse(vista.PublicacionEncendida);
            Assert.IsTrue(vista.HayColumnaAudiencia);
            Assert.AreEqual(1, vista.Activas);
            Assert.AreEqual(3, vista.Mensajes.Single().Mensaje.Id);
            Assert.AreEqual(4, vista.NoSeMandan.Count);
            Assert.AreEqual(0, programador.Programadas.Count + encolados.Count, "La vista previa no publica nada");
        }

        // ------------------------------------------------------------------
        // Reenvío completo
        // ------------------------------------------------------------------

        [TestMethod]
        public async Task Reenviar_SinSerDireccionNiInformatica_403()
        {
            controller = Crear(Constantes.GruposSeguridad.COMPRAS);

            Assert.AreEqual(HttpStatusCode.Forbidden, Estado(await controller.PostReenviar(ensayo: true)));
        }

        [TestMethod]
        public async Task Reenviar_Ensayo_NoEncolaNada()
        {
            RespuestaReenvioOfertasTiendaDTO r = Contenido<RespuestaReenvioOfertasTiendaDTO>(await controller.PostReenviar());

            Assert.IsTrue(r.Ensayo);
            Assert.AreEqual(1, r.Total);
            Assert.AreEqual(1, r.Trozos.Count);
            Assert.AreEqual(0, encolados.Count);
        }

        [TestMethod]
        public async Task Reenviar_DeVerdadConLaPublicacionApagada_409YNadaEncolado()
        {
            encendida = false;
            controller = Crear(Constantes.GruposSeguridad.INFORMATICA);

            Assert.AreEqual(HttpStatusCode.Conflict, Estado(await controller.PostReenviar(ensayo: false)));
            Assert.AreEqual(0, encolados.Count);
        }

        [TestMethod]
        public async Task Reenviar_DeVerdad_UnJobPorTrozo()
        {
            audiencias.Audiencias[1] = 1;
            fuente.Ofertas.Single(o => o.NOrden == 1).Audiencia = 1;
            fuente.Ofertas.Single(o => o.NOrden == 2).Audiencia = 2;

            RespuestaReenvioOfertasTiendaDTO r = Contenido<RespuestaReenvioOfertasTiendaDTO>(await controller.PostReenviar(ensayo: false, tamanoTrozo: 2));

            Assert.AreEqual(3, r.Total);
            Assert.AreEqual(2, encolados.Count);
            CollectionAssert.AreEqual(new[] { 1, 2 }, encolados[0]);
            CollectionAssert.AreEqual(new[] { 3 }, encolados[1]);
            CollectionAssert.AreEqual(new[] { "job1", "job2" }, r.Jobs);
        }

        // ------------------------------------------------------------------
        // Carga inicial de la audiencia en bloque
        // ------------------------------------------------------------------

        [TestMethod]
        public async Task AudienciaBloque_SinPermisoDeOfertas_403()
        {
            controller = Crear("Vendedores");

            Assert.AreEqual(HttpStatusCode.Forbidden,
                Estado(await controller.PostAudienciaBloque(new PeticionAudienciaBloqueDTO { FechaHasta = FIN_DE_ANNO })));
        }

        [TestMethod]
        public async Task AudienciaBloque_SinFecha_400()
        {
            controller = Crear(Constantes.GruposSeguridad.COMPRAS);

            Assert.IsInstanceOfType(await controller.PostAudienciaBloque(new PeticionAudienciaBloqueDTO()), typeof(BadRequestErrorMessageResult));
        }

        [TestMethod]
        public async Task AudienciaBloque_AudienciaNoValida_400()
        {
            controller = Crear(Constantes.GruposSeguridad.COMPRAS);

            Assert.IsInstanceOfType(await controller.PostAudienciaBloque(new PeticionAudienciaBloqueDTO { FechaHasta = FIN_DE_ANNO, Audiencia = 3 }),
                typeof(BadRequestErrorMessageResult));
        }

        [TestMethod]
        public async Task AudienciaBloque_Ensayo_DiceCuantasYCualesSinTocarNada()
        {
            controller = Crear(Constantes.GruposSeguridad.COMPRAS);

            RespuestaAudienciaBloqueDTO r = Contenido<RespuestaAudienciaBloqueDTO>(
                await controller.PostAudienciaBloque(new PeticionAudienciaBloqueDTO { FechaHasta = FIN_DE_ANNO }));

            Assert.IsTrue(r.Ensayo);
            Assert.AreEqual(1, r.Audiencia, "Por defecto, solo profesionales");
            CollectionAssert.AreEqual(new[] { 1, 2, 3 }, r.Ofertas.Select(o => o.Id).ToList(), "Ni la denegada ni la permanente");
            Assert.AreEqual(2, r.Cambian, "La 3 ya tiene audiencia 1");
            Assert.AreEqual("Lisap", r.Ofertas.Single(o => o.Id == 2).Familia);
            Assert.AreEqual(0, audiencias.Marcadas.Count);
            Assert.AreEqual(0, programador.Programadas.Count);
        }

        [TestMethod]
        public async Task AudienciaBloque_DeVerdad_MarcaYProgramaLaPublicacion()
        {
            controller = Crear(Constantes.GruposSeguridad.COMPRAS);

            RespuestaAudienciaBloqueDTO r = Contenido<RespuestaAudienciaBloqueDTO>(
                await controller.PostAudienciaBloque(new PeticionAudienciaBloqueDTO { FechaHasta = FIN_DE_ANNO, Audiencia = 1 }, ensayo: false));

            CollectionAssert.AreEqual(new[] { 1, 2 }, audiencias.Marcadas, "Solo las que cambian");
            Assert.AreEqual(2, r.Cambiadas);
            CollectionAssert.AreEqual(new[] { 1, 2 }, programador.Programadas.Select(p => p.Item2).ToList());
            Assert.AreEqual(2, r.PublicacionesProgramadas);
        }

        [TestMethod]
        public async Task AudienciaBloque_DeVerdadSinLaColumna_503()
        {
            audiencias.Columna = false;
            controller = Crear(Constantes.GruposSeguridad.DIRECCION);

            Assert.AreEqual(HttpStatusCode.ServiceUnavailable,
                Estado(await controller.PostAudienciaBloque(new PeticionAudienciaBloqueDTO { FechaHasta = FIN_DE_ANNO }, ensayo: false)));
            Assert.AreEqual(0, audiencias.Marcadas.Count);
        }
    }
}
