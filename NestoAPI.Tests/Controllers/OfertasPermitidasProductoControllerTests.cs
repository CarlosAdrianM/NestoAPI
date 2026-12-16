using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Controllers;
using NestoAPI.Infraestructure;
using NestoAPI.Infraestructure.Sincronizacion.OfertasTienda;
using NestoAPI.Tests.Infrastructure.Sincronizacion;
using NestoAPI.Infraestructure.ValidadoresPedido;
using NestoAPI.Models;
using NestoAPI.Models.OfertasCombinadas;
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

namespace NestoAPI.Tests.Controllers
{
    /// <summary>
    /// Mantenimiento de las ofertas "6+2" de un producto. Nace de la petición del 31/08/2026 de
    /// poner el 6+2 del 44724: hasta entonces solo se metían desde Nesto viejo, donde no se les
    /// puede poner fecha, así que apagar una oferta era borrar la fila y acordarse.
    /// </summary>
    [TestClass]
    public class OfertasPermitidasProductoControllerTests
    {
        private NVEntities db;
        private DbSet<OfertaPermitida> fakeOfertas;
        private DbSet<Producto> fakeProductos;
        private OfertasPermitidasProductoController controller;
        private RepositorioAcumulaPrecioEspecialFalso acumulables;
        private RepositorioAudienciaOfertaFalso audiencias;
        private ProgramadorOfertasTiendaFalso programador;
        private Func<HashSet<int>> lectorAnterior;
        private Func<DateTime> ahoraAnterior;

        [TestInitialize]
        public void Inicializar()
        {
            db = A.Fake<NVEntities>();
            fakeOfertas = A.Fake<DbSet<OfertaPermitida>>(o => o.Implements<IQueryable<OfertaPermitida>>().Implements<IDbAsyncEnumerable<OfertaPermitida>>());
            fakeProductos = A.Fake<DbSet<Producto>>(o => o.Implements<IQueryable<Producto>>().Implements<IDbAsyncEnumerable<Producto>>());
            A.CallTo(() => db.OfertasPermitidas).Returns(fakeOfertas);
            A.CallTo(() => db.Productos).Returns(fakeProductos);

            Configurar();
            ConfigurarFakeDbSet(fakeProductos, new List<Producto>
            {
                new Producto { Empresa = "1", Número = "44724", Nombre = "SERUM LEVEL LASH" }
            }.AsQueryable());

            acumulables = new RepositorioAcumulaPrecioEspecialFalso();
            // NestoAPI#877: la audiencia y la publicación en la tienda, sin base de datos ni Hangfire.
            audiencias = new RepositorioAudienciaOfertaFalso();
            programador = new ProgramadorOfertasTiendaFalso();
            controller = new OfertasPermitidasProductoController(db, acumulables, audiencias, programador);
            // Por defecto, alguien de Compras: los tests de la casilla de antes del 02/12/26 siguen siendo de quien puede.
            controller.User = Usuario(Constantes.GruposSeguridad.COMPRAS);
            lectorAnterior = OfertasQueAcumulanPrecioEspecial.Lector;
            ahoraAnterior = OfertasQueAcumulanPrecioEspecial.Ahora;
        }

        [TestCleanup]
        public void Limpiar()
        {
            ColumnasOpcionales.ForzarParaTests = null;
            OfertasQueAcumulanPrecioEspecial.Lector = lectorAnterior;
            OfertasQueAcumulanPrecioEspecial.Ahora = ahoraAnterior;
            OfertasQueAcumulanPrecioEspecial.Invalidar();
        }

        private void Configurar(params OfertaPermitida[] ofertas)
        {
            ConfigurarFakeDbSet(fakeOfertas, ofertas.ToList().AsQueryable());
        }

        private static OfertaPermitida Oferta(int orden, string producto, DateTime? desde = null, DateTime? hasta = null,
            string cliente = null, string filtro = null)
        {
            return new OfertaPermitida
            {
                Empresa = "1", NºOrden = orden, Número = producto,
                CantidadConPrecio = 6, CantidadRegalo = 2,
                FechaDesde = desde, FechaHasta = hasta, Cliente = cliente, FiltroProducto = filtro
            };
        }

        private static OfertaPermitidaProductoCreateDTO Nueva(DateTime? desde = null, DateTime? hasta = null)
        {
            return new OfertaPermitidaProductoCreateDTO
            {
                Producto = "44724", CantidadConPrecio = 6, CantidadRegalo = 2,
                FechaDesde = desde, FechaHasta = hasta
            };
        }

        private static List<OfertaPermitidaProductoDTO> Listado(System.Web.Http.IHttpActionResult r) =>
            (r as OkNegotiatedContentResult<List<OfertaPermitidaProductoDTO>>)?.Content;

        private static string MensajeDe(System.Web.Http.IHttpActionResult r) =>
            (r as BadRequestErrorMessageResult)?.Message;

        // ------------------------------------------------------------------
        // Qué se ve
        // ------------------------------------------------------------------

        [TestMethod]
        public async Task GetOfertas_TraeElNombreDelProducto()
        {
            Configurar(Oferta(792, "44724"));

            OfertaPermitidaProductoDTO oferta = Listado(await controller.GetOfertasPermitidasProducto()).Single();

            Assert.AreEqual("44724", oferta.Producto);
            Assert.AreEqual("SERUM LEVEL LASH", oferta.ProductoNombre);
            Assert.AreEqual(6, oferta.CantidadConPrecio);
            Assert.AreEqual(2, oferta.CantidadRegalo);
        }

        /// <summary>
        /// Las ofertas de un cliente concreto NO se tocan desde aquí: son otra cosa y su sitio es
        /// la ficha de ese cliente. Si salieran, se podría borrar desde una pantalla general un
        /// acuerdo con un cliente.
        /// </summary>
        [TestMethod]
        public async Task GetOfertas_NoSacaLasDeUnClienteConcreto()
        {
            Configurar(Oferta(792, "44724"), Oferta(793, "44724", cliente: "2414"));

            Assert.AreEqual(1, Listado(await controller.GetOfertasPermitidasProducto()).Count);
        }

        [TestMethod]
        public async Task GetOfertas_LasCaducadas_NoSalenSalvoQueSePidan()
        {
            Configurar(Oferta(792, "44724", hasta: DateTime.Today.AddDays(-1)));

            Assert.AreEqual(0, Listado(await controller.GetOfertasPermitidasProducto()).Count);
            Assert.AreEqual(1, Listado(await controller.GetOfertasPermitidasProducto(incluirCaducadas: true)).Count);
        }

        [TestMethod]
        public async Task GetOfertas_MarcaSiEstaVigenteHoy()
        {
            Configurar(
                Oferta(792, "44724", desde: DateTime.Today.AddDays(-1), hasta: DateTime.Today.AddDays(1)),
                Oferta(793, "44724", desde: DateTime.Today.AddDays(10)));

            List<OfertaPermitidaProductoDTO> ofertas = Listado(await controller.GetOfertasPermitidasProducto());

            Assert.IsTrue(ofertas.Single(o => o.NOrden == 792).Vigente);
            Assert.IsFalse(ofertas.Single(o => o.NOrden == 793).Vigente, "La que empieza dentro de 10 días no está vigente");
        }

        // ------------------------------------------------------------------
        // Validaciones
        // ------------------------------------------------------------------

        [TestMethod]
        public async Task Post_ProductoQueNoExiste_Rechaza()
        {
            OfertaPermitidaProductoCreateDTO dto = Nueva();
            dto.Producto = "99999";

            StringAssert.Contains(MensajeDe(await controller.PostOfertaPermitidaProducto(dto)), "no existe");
        }

        [TestMethod]
        public async Task Post_SinCantidades_Rechaza()
        {
            OfertaPermitidaProductoCreateDTO dto = Nueva();
            dto.CantidadRegalo = 0;

            StringAssert.Contains(MensajeDe(await controller.PostOfertaPermitidaProducto(dto)), "al menos 1");
        }

        [TestMethod]
        public async Task Post_FechasAlReves_Rechaza()
        {
            OfertaPermitidaProductoCreateDTO dto = Nueva(DateTime.Today.AddDays(10), DateTime.Today);

            StringAssert.Contains(MensajeDe(await controller.PostOfertaPermitidaProducto(dto)), "no puede ser posterior");
        }

        // Dos ofertas vigentes a la vez sobre el mismo producto dejan el pedido a merced de cuál
        // se lea primero.
        [TestMethod]
        public async Task Post_SolapaConOtraDelMismoProducto_Rechaza()
        {
            Configurar(Oferta(792, "44724", desde: DateTime.Today.AddDays(-5), hasta: DateTime.Today.AddDays(5)));

            StringAssert.Contains(MensajeDe(await controller.PostOfertaPermitidaProducto(Nueva())), "se solapan");
        }

        // Sin fechas por ninguna parte también se solapan: las dos valen siempre.
        [TestMethod]
        public async Task Post_SobreUnaOfertaSinFechas_Rechaza()
        {
            Configurar(Oferta(792, "44724"));

            StringAssert.Contains(MensajeDe(await controller.PostOfertaPermitidaProducto(Nueva())), "se solapan");
        }

        /// <summary>
        /// Lo que las fechas vienen a permitir: encadenar una campaña detrás de otra sin tener que
        /// borrar la anterior a mano ni acordarse de nada.
        /// </summary>
        [TestMethod]
        public async Task Post_EncadenadaConLaAnterior_SeAdmite()
        {
            Configurar(Oferta(792, "44724", desde: DateTime.Today.AddDays(-30), hasta: DateTime.Today.AddDays(-1)));

            System.Web.Http.IHttpActionResult resultado = await controller.PostOfertaPermitidaProducto(
                Nueva(DateTime.Today, DateTime.Today.AddDays(30)));

            Assert.IsNull(MensajeDe(resultado), "Una oferta que empieza cuando acaba la otra no se solapa");
        }

        /// <summary>
        /// Sugerencia 542 (Manuel): ofertas DISTINTAS del mismo producto conviven (en producción 44731
        /// tiene un 6+1 denegado y un 10+1; 45305, un 6+1 y un 6+2). Solo choca la misma oferta.
        /// </summary>
        [TestMethod]
        public async Task Post_OtraOfertaDistintaDelMismoProducto_NoEsDuplicada()
        {
            OfertaPermitida seisMasUno = Oferta(792, "44724");
            seisMasUno.CantidadRegalo = 1;
            OfertaPermitida diezMasUno = Oferta(793, "44724");
            diezMasUno.CantidadConPrecio = 10;
            diezMasUno.CantidadRegalo = 1;
            diezMasUno.Denegar = true;
            Configurar(seisMasUno, diezMasUno);

            Assert.IsNull(MensajeDe(await controller.PostOfertaPermitidaProducto(Nueva())),
                "Un 6+2 no es la misma oferta que un 6+1 ni que un 10+1");
        }

        /// <summary>La misma oferta, aunque una deniegue y la otra autorice, sí choca: se contradicen.</summary>
        [TestMethod]
        public async Task Post_MismaOfertaDenegadaYSolapada_Rechaza()
        {
            OfertaPermitida denegada = Oferta(792, "44724");
            denegada.Denegar = true;
            Configurar(denegada);

            StringAssert.Contains(MensajeDe(await controller.PostOfertaPermitidaProducto(Nueva())), "se solapan");
        }

        [TestMethod]
        public async Task Post_DistintoFiltroDeProducto_NoEsDuplicada()
        {
            Configurar(Oferta(792, "44724", filtro: "SERUM"));

            Assert.IsNull(MensajeDe(await controller.PostOfertaPermitidaProducto(Nueva())));
        }

        [TestMethod]
        public async Task Delete_DeUnClienteConcreto_NoLaEncuentra()
        {
            Configurar(Oferta(792, "44724", cliente: "2414"));

            Assert.IsInstanceOfType(await controller.DeleteOfertaPermitidaProducto(792), typeof(NotFoundResult));
        }

        [TestMethod]
        public async Task Put_DeUnaQueNoExiste_DevuelveNotFound()
        {
            Assert.IsInstanceOfType(await controller.PutOfertaPermitidaProducto(12345, Nueva()), typeof(NotFoundResult));
        }

        // ------------------------------------------------------------------
        // El solapamiento con extremos abiertos, aparte
        // ------------------------------------------------------------------

        [TestMethod]
        public void SeSolapan_DosSinFechas_SeSolapanSiempre()
        {
            Assert.IsTrue(OfertasPermitidasProductoController.SeSolapan(null, null, null, null));
        }

        [TestMethod]
        public void SeSolapan_Consecutivas_NoSeSolapan()
        {
            Assert.IsFalse(OfertasPermitidasProductoController.SeSolapan(
                new DateTime(2026, 9, 1), new DateTime(2026, 9, 30),
                new DateTime(2026, 10, 1), new DateTime(2026, 10, 31)));
        }

        [TestMethod]
        public void SeSolapan_CompartenUnSoloDia_SeSolapan()
        {
            Assert.IsTrue(OfertasPermitidasProductoController.SeSolapan(
                new DateTime(2026, 9, 1), new DateTime(2026, 10, 1),
                new DateTime(2026, 10, 1), new DateTime(2026, 10, 31)));
        }

        // ------------------------------------------------------------------
        // NestoAPI#589 corte 2 (01/12/26): la casilla «Acumulable con precio especial»
        // ------------------------------------------------------------------

        [TestMethod]
        public async Task GetOfertas_ConLaColumna_DevuelveLaMarcaDeCadaFilaEnUnaSolaLectura()
        {
            Configurar(Oferta(792, "44724"), Oferta(793, "44724", filtro: "SERUM"));
            _ = acumulables.Marcadas.Add(792);

            List<OfertaPermitidaProductoDTO> ofertas = Listado(await controller.GetOfertasPermitidasProducto());

            Assert.IsTrue(ofertas.Single(o => o.NOrden == 792).AcumulaPrecioEspecial);
            Assert.IsFalse(ofertas.Single(o => o.NOrden == 793).AcumulaPrecioEspecial);
            Assert.AreEqual(1, acumulables.Lecturas, "Una lectura para todas las filas, sin N+1");
        }

        [TestMethod]
        public async Task GetOfertas_SinLaColumna_TodoComoHoyYEnFalse()
        {
            ColumnasOpcionales.ForzarParaTests = false;
            controller = new OfertasPermitidasProductoController(db, new RepositorioAcumulaPrecioEspecial());
            Configurar(Oferta(792, "44724"));

            OfertaPermitidaProductoDTO oferta = Listado(await controller.GetOfertasPermitidasProducto()).Single();

            Assert.IsFalse(oferta.AcumulaPrecioEspecial);
            Assert.AreEqual("SERUM LEVEL LASH", oferta.ProductoNombre);
        }

        [TestMethod]
        public async Task Post_ConLaCasilla_LaGuardaJuntoConLaOferta()
        {
            OfertaPermitidaProductoCreateDTO dto = Nueva();
            dto.AcumulaPrecioEspecial = true;

            OfertaPermitidaProductoDTO creada = Creada(await controller.PostOfertaPermitidaProducto(dto));

            Assert.AreEqual(true, acumulables.UltimoValor);
            Assert.IsTrue(acumulables.GuardoLaOferta, "La marca va en el mismo guardado que la oferta");
            Assert.IsTrue(creada.AcumulaPrecioEspecial);
            A.CallTo(() => db.SaveChangesAsync()).MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public async Task Post_SinElCampo_QuedaEnFalse()
        {
            OfertaPermitidaProductoDTO creada = Creada(await controller.PostOfertaPermitidaProducto(Nueva()));

            Assert.AreEqual(false, acumulables.UltimoValor, "En el POST, null = false");
            Assert.IsFalse(creada.AcumulaPrecioEspecial);
        }

        [TestMethod]
        public async Task Post_DenegadaYAcumulable_Rechaza()
        {
            OfertaPermitidaProductoCreateDTO dto = Nueva();
            dto.Denegar = true;
            dto.AcumulaPrecioEspecial = true;

            StringAssert.Contains(MensajeDe(await controller.PostOfertaPermitidaProducto(dto)), "denegada");
            Assert.IsFalse(acumulables.GuardoLaOferta);
        }

        [TestMethod]
        public async Task Put_ConElCampo_LoGuarda()
        {
            Configurar(Oferta(792, "44724"));
            _ = acumulables.Marcadas.Add(792);
            OfertaPermitidaProductoCreateDTO dto = Nueva();
            dto.AcumulaPrecioEspecial = false;

            OfertaPermitidaProductoDTO guardada = Creada(await controller.PutOfertaPermitidaProducto(792, dto));

            Assert.AreEqual(false, acumulables.UltimoValor);
            Assert.AreEqual(792, acumulables.UltimoNOrden);
            Assert.IsFalse(guardada.AcumulaPrecioEspecial, "Apagarla a propósito sí vale");
        }

        /// <summary>Un cliente viejo (Nesto sin la casilla) no manda el campo: no puede apagar una casilla encendida.</summary>
        [TestMethod]
        public async Task Put_SinElCampo_NoTocaLaMarca()
        {
            Configurar(Oferta(792, "44724"));
            _ = acumulables.Marcadas.Add(792);

            OfertaPermitidaProductoDTO guardada = Creada(await controller.PutOfertaPermitidaProducto(792, Nueva()));

            Assert.IsTrue(acumulables.GuardoLaOferta);
            Assert.IsNull(acumulables.UltimoValor, "null = no tocar");
            Assert.IsTrue(guardada.AcumulaPrecioEspecial, "Devuelve la marca que sigue en la fila");
        }

        [TestMethod]
        public async Task Put_SinLaColumna_GuardaLaOfertaYDevuelveFalse()
        {
            ColumnasOpcionales.ForzarParaTests = false;
            controller = new OfertasPermitidasProductoController(db, new RepositorioAcumulaPrecioEspecial())
            {
                User = Usuario(Constantes.GruposSeguridad.COMPRAS)
            };
            Configurar(Oferta(792, "44724"));
            OfertaPermitidaProductoCreateDTO dto = Nueva();
            dto.AcumulaPrecioEspecial = true;

            OfertaPermitidaProductoDTO guardada = Creada(await controller.PutOfertaPermitidaProducto(792, dto));

            A.CallTo(() => db.SaveChangesAsync()).MustHaveHappenedOnceExactly();
            Assert.IsFalse(guardada.AcumulaPrecioEspecial);
        }

        /// <summary>La plantilla (OfertasQueAcumulanPrecioEspecial, caché de 5 min) ve el cambio sin esperar.</summary>
        [TestMethod]
        public async Task Guardar_InvalidaLaCacheDeLaPlantilla()
        {
            int lecturas = 0;
            DateTime ahora = new DateTime(2026, 12, 1, 10, 0, 0);
            OfertasQueAcumulanPrecioEspecial.Ahora = () => ahora;
            OfertasQueAcumulanPrecioEspecial.Lector = () => { lecturas++; return new HashSet<int>(); };
            OfertasQueAcumulanPrecioEspecial.Invalidar();
            _ = OfertasQueAcumulanPrecioEspecial.Marcadas();
            _ = OfertasQueAcumulanPrecioEspecial.Marcadas();
            Assert.AreEqual(1, lecturas, "Sin guardar, sale de la caché");

            Configurar(Oferta(792, "44724"));
            OfertaPermitidaProductoCreateDTO dto = Nueva();
            dto.AcumulaPrecioEspecial = true;
            _ = await controller.PutOfertaPermitidaProducto(792, dto);
            _ = OfertasQueAcumulanPrecioEspecial.Marcadas();

            Assert.AreEqual(2, lecturas, "Tras guardar se vuelve a leer");
        }

        // ------------------------------------------------------------------
        // Decisión de Carlos (02/12/26): la casilla solo la cambian Compras y Dirección
        // ------------------------------------------------------------------

        private static ClaimsPrincipal Usuario(string grupo)
        {
            ClaimsIdentity identidad = new ClaimsIdentity(new[] { new Claim(ClaimTypes.Name, "prueba") }, "Test");
            if (grupo != null)
            {
                identidad.AddClaim(new Claim(ClaimTypes.Role, "NUEVAVISION\\" + grupo));
            }
            return new ClaimsPrincipal(identidad);
        }

        private static string Prohibido(System.Web.Http.IHttpActionResult r) =>
            r is NegotiatedContentResult<string> n && n.StatusCode == HttpStatusCode.Forbidden ? n.Content : null;

        // Carlos 02/12/26 (después): no solo la casilla, TODO el guardado de ofertas es de Compras y Dirección (PermisoOfertas).
        // El 403 general va antes que el de la casilla, así que quien no puede ya no llega a MENSAJE_SIN_PERMISO_ACUMULABLE.

        [TestMethod]
        public async Task Post_SinPermisoYAcumulable_Devuelve403SinGuardar()
        {
            controller.User = Usuario("Vendedores");
            OfertaPermitidaProductoCreateDTO dto = Nueva();
            dto.AcumulaPrecioEspecial = true;

            System.Web.Http.IHttpActionResult r = await controller.PostOfertaPermitidaProducto(dto);

            Assert.AreEqual(PermisoOfertas.MENSAJE_SIN_PERMISO, Prohibido(r));
            Assert.IsFalse(acumulables.GuardoLaOferta);
            A.CallTo(() => db.SaveChangesAsync()).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task Post_SinPermisoAunqueNoToqueLaCasilla_Devuelve403SinGuardar()
        {
            controller.User = Usuario(null);
            OfertaPermitidaProductoCreateDTO dto = Nueva();
            dto.AcumulaPrecioEspecial = false;

            Assert.AreEqual(PermisoOfertas.MENSAJE_SIN_PERMISO, Prohibido(await controller.PostOfertaPermitidaProducto(dto)));
            Assert.AreEqual(PermisoOfertas.MENSAJE_SIN_PERMISO, Prohibido(await controller.PostOfertaPermitidaProducto(Nueva())));
            A.CallTo(() => db.SaveChangesAsync()).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task Put_SinPermiso_Devuelve403SinGuardarNiLeerLaMarca()
        {
            controller.User = Usuario("Vendedores");
            Configurar(Oferta(792, "44724"));
            _ = acumulables.Marcadas.Add(792);
            OfertaPermitidaProductoCreateDTO dto = Nueva();
            dto.FechaHasta = DateTime.Today.AddDays(10);
            dto.AcumulaPrecioEspecial = true;   // el mismo valor que ya tiene: antes del 02/12/26 se guardaba el resto

            Assert.AreEqual(PermisoOfertas.MENSAJE_SIN_PERMISO, Prohibido(await controller.PutOfertaPermitidaProducto(792, dto)));
            Assert.AreEqual(PermisoOfertas.MENSAJE_SIN_PERMISO, Prohibido(await controller.PutOfertaPermitidaProducto(792, Nueva())));
            Assert.IsFalse(acumulables.GuardoLaOferta);
            Assert.AreEqual(0, acumulables.Lecturas);
            Assert.IsTrue(acumulables.Marcadas.Contains(792), "La marca sigue encendida");
        }

        [TestMethod]
        public async Task Delete_SinPermiso_Devuelve403SinBorrar()
        {
            controller.User = Usuario("Vendedores");
            Configurar(Oferta(792, "44724"));

            Assert.AreEqual(PermisoOfertas.MENSAJE_SIN_PERMISO, Prohibido(await controller.DeleteOfertaPermitidaProducto(792)));
            A.CallTo(() => fakeOfertas.Remove(A<OfertaPermitida>._)).MustNotHaveHappened();
            A.CallTo(() => db.SaveChangesAsync()).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task Delete_Compras_Borra()
        {
            Configurar(Oferta(792, "44724"));

            Assert.IsInstanceOfType(await controller.DeleteOfertaPermitidaProducto(792), typeof(OkResult));
            A.CallTo(() => db.SaveChangesAsync()).MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public void GetPuedeGuardar_SoloComprasDireccionEInformatica()
        {
            bool Puede(string grupo)
            {
                controller.User = Usuario(grupo);
                return ((OkNegotiatedContentResult<bool>)controller.GetPuedeGuardar()).Content;
            }

            Assert.IsTrue(Puede(Constantes.GruposSeguridad.COMPRAS));
            Assert.IsTrue(Puede(Constantes.GruposSeguridad.DIRECCION));
            Assert.IsTrue(Puede(Constantes.GruposSeguridad.INFORMATICA));
            Assert.IsFalse(Puede("Vendedores"));
            Assert.IsFalse(Puede("Administración"));
            Assert.IsFalse(Puede(null));
            controller.User = null;
            Assert.IsFalse(((OkNegotiatedContentResult<bool>)controller.GetPuedeGuardar()).Content);
        }

        [TestMethod]
        public void PuedeMarcarAcumulable_EsLaMismaReglaQueGuardar()
        {
            foreach (string grupo in new[] { Constantes.GruposSeguridad.COMPRAS, Constantes.GruposSeguridad.DIRECCION, "Vendedores", null })
            {
                ClaimsPrincipal usuario = Usuario(grupo);
                Assert.AreEqual(PermisoOfertas.PuedeGuardar(usuario), OfertasPermitidasProductoController.PuedeMarcarAcumulable(usuario), grupo);
            }
        }

        [TestMethod]
        public async Task Put_DireccionPuedeCambiarla()
        {
            controller.User = Usuario(Constantes.GruposSeguridad.DIRECCION);
            Configurar(Oferta(792, "44724"));
            OfertaPermitidaProductoCreateDTO dto = Nueva();
            dto.AcumulaPrecioEspecial = true;

            Assert.IsTrue(Creada(await controller.PutOfertaPermitidaProducto(792, dto)).AcumulaPrecioEspecial);
        }

        [TestMethod]
        public void GetPuedeMarcarAcumulable_SoloComprasDireccionEInformatica()
        {
            bool Puede(string grupo)
            {
                controller.User = Usuario(grupo);
                return ((OkNegotiatedContentResult<bool>)controller.GetPuedeMarcarAcumulable()).Content;
            }

            Assert.IsTrue(Puede(Constantes.GruposSeguridad.COMPRAS));
            Assert.IsTrue(Puede(Constantes.GruposSeguridad.DIRECCION));
            Assert.IsTrue(Puede(Constantes.GruposSeguridad.INFORMATICA));
            Assert.IsFalse(Puede("Vendedores"));
            Assert.IsFalse(Puede(null));
        }

        // ------------------------------------------------------------------
        // NestoAPI#877: la audiencia (a quién se publica en la tienda) y la publicación
        // ------------------------------------------------------------------

        [TestMethod]
        public async Task GetOfertas_TraeLaAudiencia_ConUnaSolaLectura()
        {
            Configurar(Oferta(792, "44724"), Oferta(793, "44724", filtro: "SERUM"));
            audiencias.Audiencias[792] = 2;

            List<OfertaPermitidaProductoDTO> ofertas = Listado(await controller.GetOfertasPermitidasProducto());

            Assert.AreEqual(2, ofertas.Single(o => o.NOrden == 792).Audiencia);
            Assert.AreEqual(0, ofertas.Single(o => o.NOrden == 793).Audiencia);
            Assert.AreEqual(1, audiencias.LecturasTodas, "Una lectura para todas las filas, sin N+1");
        }

        [TestMethod]
        public async Task Post_ConAudiencia_LaGuardaYProgramaLaPublicacion()
        {
            OfertaPermitidaProductoCreateDTO dto = Nueva();
            dto.Audiencia = 1;

            OfertaPermitidaProductoDTO creada = Creada(await controller.PostOfertaPermitidaProducto(dto));

            Assert.AreEqual(1, creada.Audiencia);
            Assert.IsTrue(audiencias.GuardoLaOferta);
            Assert.AreEqual(1, programador.Programadas.Count);
            Assert.AreEqual(0, programador.Programadas.Single().Item3, "Nueva: no tenía audiencia antes");
            A.CallTo(() => db.SaveChangesAsync()).MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public async Task Post_SinAudiencia_QuedaEnCeroYNoSeProgramaNada()
        {
            OfertaPermitidaProductoDTO creada = Creada(await controller.PostOfertaPermitidaProducto(Nueva()));

            Assert.AreEqual((byte?)0, audiencias.UltimoValor, "En el POST, null = 0");
            Assert.AreEqual(0, creada.Audiencia);
            Assert.AreEqual(0, programador.Programadas.Count, "Una oferta que nunca va a la web no programa nada");
        }

        [TestMethod]
        public async Task Post_AudienciaNoValida_Rechaza()
        {
            OfertaPermitidaProductoCreateDTO dto = Nueva();
            dto.Audiencia = 3;

            Assert.AreEqual(AudienciasOferta.MENSAJE_NO_VALIDA, MensajeDe(await controller.PostOfertaPermitidaProducto(dto)));
            Assert.IsFalse(audiencias.GuardoLaOferta);
        }

        [TestMethod]
        public async Task Post_DenegadaConAudiencia_Rechaza()
        {
            OfertaPermitidaProductoCreateDTO dto = Nueva();
            dto.Denegar = true;
            dto.Audiencia = 1;

            Assert.AreEqual(AudienciasOferta.MENSAJE_DENEGADA, MensajeDe(await controller.PostOfertaPermitidaProducto(dto)));
            Assert.AreEqual(0, programador.Programadas.Count);
        }

        [TestMethod]
        public async Task Put_QuitarLaAudiencia_ProgramaLaRetiradaConLaDeAntes()
        {
            Configurar(Oferta(792, "44724"));
            audiencias.Audiencias[792] = 1;
            OfertaPermitidaProductoCreateDTO dto = Nueva();
            dto.Audiencia = 0;

            OfertaPermitidaProductoDTO guardada = Creada(await controller.PutOfertaPermitidaProducto(792, dto));

            Assert.AreEqual(0, guardada.Audiencia);
            Assert.AreEqual(792, programador.Programadas.Single().Item2);
            Assert.AreEqual(1, programador.Programadas.Single().Item3, "El job sabe que estuvo publicada y la retira");
        }

        /// <summary>Un Nesto que no manda el campo no puede quitar de la web una oferta publicada.</summary>
        [TestMethod]
        public async Task Put_SinElCampo_NoTocaLaAudiencia()
        {
            Configurar(Oferta(792, "44724"));
            audiencias.Audiencias[792] = 2;

            OfertaPermitidaProductoDTO guardada = Creada(await controller.PutOfertaPermitidaProducto(792, Nueva()));

            Assert.IsNull(audiencias.UltimoValor, "null = no tocar");
            Assert.AreEqual(2, guardada.Audiencia);
            Assert.AreEqual(1, programador.Programadas.Count, "Cambiar una oferta publicada la vuelve a publicar");
        }

        [TestMethod]
        public async Task Delete_ConAudiencia_ProgramaLaRetirada()
        {
            Configurar(Oferta(792, "44724"));
            audiencias.Audiencias[792] = 1;

            _ = await controller.DeleteOfertaPermitidaProducto(792);

            Assert.AreEqual(1, programador.Programadas.Single().Item3);
        }

        [TestMethod]
        public async Task Delete_SinAudiencia_NoProgramaNada()
        {
            Configurar(Oferta(792, "44724"));

            _ = await controller.DeleteOfertaPermitidaProducto(792);

            Assert.AreEqual(0, programador.Programadas.Count);
        }

        // ------------------------------------------------------------------
        // Ofertas para profesionales (Carlos 16/12/26): «Para quién» (Destinatarios) y «En la web»
        // ------------------------------------------------------------------

        [TestMethod]
        public async Task GetOfertas_TraeParaQuienYEnLaWeb()
        {
            Configurar(Oferta(792, "44724"), Oferta(793, "44724", filtro: "SERUM"), Oferta(794, "44724", filtro: "SER"));
            audiencias.Audiencias[792] = 1;
            audiencias.Destinatarios[792] = 1;
            audiencias.Destinatarios[793] = 2;

            List<OfertaPermitidaProductoDTO> ofertas = Listado(await controller.GetOfertasPermitidasProducto());

            OfertaPermitidaProductoDTO enWeb = ofertas.Single(o => o.NOrden == 792);
            OfertaPermitidaProductoDTO fuera = ofertas.Single(o => o.NOrden == 793);
            OfertaPermitidaProductoDTO sinElegir = ofertas.Single(o => o.NOrden == 794);
            Assert.IsTrue(enWeb.EnLaWeb);
            Assert.AreEqual((byte?)1, enWeb.Destinatarios);
            Assert.IsFalse(fuera.EnLaWeb);
            Assert.AreEqual((byte?)2, fuera.Destinatarios);
            Assert.AreEqual(0, fuera.Audiencia, "La audiencia sigue siendo lo que viaja a la web");
            Assert.IsNull(sinElegir.Destinatarios, "Las de hoy: sin elegir, valen para todos");
            Assert.AreEqual(1, audiencias.LecturasTodas, "Una lectura para todas las filas");
        }

        [TestMethod]
        public async Task Post_ParaQuienYEnLaWeb_GuardaLosDosYPublica()
        {
            OfertaPermitidaProductoCreateDTO dto = Nueva();
            dto.Destinatarios = 1;
            dto.EnLaWeb = true;

            OfertaPermitidaProductoDTO creada = Creada(await controller.PostOfertaPermitidaProducto(dto));

            Assert.AreEqual((byte?)1, creada.Destinatarios);
            Assert.IsTrue(creada.EnLaWeb);
            Assert.AreEqual(1, creada.Audiencia);
            Assert.AreEqual(1, programador.Programadas.Count);
            A.CallTo(() => db.SaveChangesAsync()).MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public async Task Post_SoloParaQuien_NoVaALaWebNiSePublica()
        {
            OfertaPermitidaProductoCreateDTO dto = Nueva();
            dto.Destinatarios = 1;

            OfertaPermitidaProductoDTO creada = Creada(await controller.PostOfertaPermitidaProducto(dto));

            Assert.AreEqual((byte?)1, creada.Destinatarios);
            Assert.IsFalse(creada.EnLaWeb);
            Assert.AreEqual(0, programador.Programadas.Count);
        }

        [TestMethod]
        public async Task Post_EnLaWebSinParaQuien_400SinGuardar()
        {
            OfertaPermitidaProductoCreateDTO dto = Nueva();
            dto.EnLaWeb = true;

            Assert.AreEqual(DestinatariosOferta.MENSAJE_WEB_SIN_DESTINATARIOS, MensajeDe(await controller.PostOfertaPermitidaProducto(dto)));
            Assert.IsFalse(audiencias.GuardoLaOferta);
        }

        [TestMethod]
        public async Task Post_DenegadaConParaQuien_400()
        {
            OfertaPermitidaProductoCreateDTO dto = Nueva();
            dto.Denegar = true;
            dto.Destinatarios = 1;

            Assert.AreEqual(DestinatariosOferta.MENSAJE_DENEGADA, MensajeDe(await controller.PostOfertaPermitidaProducto(dto)));
            Assert.IsFalse(audiencias.GuardoLaOferta);
        }

        [TestMethod]
        public async Task Post_ClienteQueSoloMandaLaAudiencia_PoneElParaQuien()
        {
            OfertaPermitidaProductoCreateDTO dto = Nueva();
            dto.Audiencia = 2;

            OfertaPermitidaProductoDTO creada = Creada(await controller.PostOfertaPermitidaProducto(dto));

            Assert.AreEqual((byte?)2, creada.Destinatarios);
            Assert.AreEqual(2, creada.Audiencia);
        }

        [TestMethod]
        public async Task Post_AudienciaQueContradiceElParaQuien_400()
        {
            OfertaPermitidaProductoCreateDTO dto = Nueva();
            dto.Destinatarios = 1;
            dto.Audiencia = 2;

            Assert.AreEqual(DestinatariosOferta.MENSAJE_AUDIENCIA_CONTRADICE, MensajeDe(await controller.PostOfertaPermitidaProducto(dto)));
        }

        [TestMethod]
        public async Task Put_CambiarParaQuienDeUnaQueEstaEnLaWeb_CambiaLaAudienciaYPublica()
        {
            Configurar(Oferta(792, "44724"));
            audiencias.Audiencias[792] = 1;
            audiencias.Destinatarios[792] = 1;
            OfertaPermitidaProductoCreateDTO dto = Nueva();
            dto.Destinatarios = 2;

            OfertaPermitidaProductoDTO guardada = Creada(await controller.PutOfertaPermitidaProducto(792, dto));

            Assert.AreEqual(2, guardada.Audiencia);
            Assert.AreEqual((byte?)2, guardada.Destinatarios);
            Assert.AreEqual(1, programador.Programadas.Single().Item3, "Se publica de nuevo, sabiendo la audiencia de antes");
        }

        [TestMethod]
        public async Task Put_ClienteViejoQueReenviaAudiencia0_NoBorraElParaQuien()
        {
            Configurar(Oferta(792, "44724"));
            audiencias.Destinatarios[792] = 1;
            OfertaPermitidaProductoCreateDTO dto = Nueva();
            dto.Audiencia = 0;

            OfertaPermitidaProductoDTO guardada = Creada(await controller.PutOfertaPermitidaProducto(792, dto));

            Assert.AreEqual((byte?)1, guardada.Destinatarios);
            Assert.IsFalse(guardada.EnLaWeb);
            Assert.AreEqual(0, programador.Programadas.Count);
        }

        [TestMethod]
        public async Task Put_SinNingunCampo_NoTocaElPublico()
        {
            Configurar(Oferta(792, "44724"));
            audiencias.Destinatarios[792] = 1;

            OfertaPermitidaProductoDTO guardada = Creada(await controller.PutOfertaPermitidaProducto(792, Nueva()));

            Assert.IsNull(audiencias.UltimoPublico, "null = no tocar");
            Assert.AreEqual((byte?)1, guardada.Destinatarios);
        }

        [TestMethod]
        public async Task Put_SinLaColumnaDestinatarios_ComoHoy()
        {
            Configurar(Oferta(792, "44724"));
            audiencias.ColumnaDestinatarios = false;
            OfertaPermitidaProductoCreateDTO dto = Nueva();
            dto.Audiencia = 1;

            OfertaPermitidaProductoDTO guardada = Creada(await controller.PutOfertaPermitidaProducto(792, dto));

            Assert.AreEqual(1, guardada.Audiencia, "La audiencia se guarda como siempre");
            Assert.AreEqual((byte?)1, guardada.Destinatarios, "Y el «Para quién» se deduce de ella");
            Assert.AreEqual(0, audiencias.Destinatarios.Count, "Sin la columna no se escribe");
        }

        [TestMethod]
        public async Task GuardarOferta_TiraLaCacheDeLasSoloParaProfesionales()
        {
            Func<HashSet<int>> anterior = OfertasSoloProfesionales.Lector;
            try
            {
                int lecturas = 0;
                OfertasSoloProfesionales.Lector = () => { lecturas++; return new HashSet<int>(); };
                OfertasSoloProfesionales.Invalidar();
                _ = OfertasSoloProfesionales.EsSoloProfesionales(1);
                OfertaPermitidaProductoCreateDTO dto = Nueva();
                dto.Destinatarios = 1;

                _ = await controller.PostOfertaPermitidaProducto(dto);
                _ = OfertasSoloProfesionales.EsSoloProfesionales(1);

                Assert.AreEqual(2, lecturas, "La oferta recién guardada cuenta al momento en la validación");
            }
            finally
            {
                OfertasSoloProfesionales.Lector = anterior;
                OfertasSoloProfesionales.Invalidar();
            }
        }

        private static OfertaPermitidaProductoDTO Creada(System.Web.Http.IHttpActionResult r) =>
            (r as OkNegotiatedContentResult<OfertaPermitidaProductoDTO>)?.Content;

        /// <summary>Hace lo que el de verdad con la columna, sin base de datos: llama al guardado y apunta la marca.</summary>
        private class RepositorioAcumulaPrecioEspecialFalso : IRepositorioAcumulaPrecioEspecial
        {
            public HashSet<int> Marcadas { get; } = new HashSet<int>();
            public int Lecturas { get; private set; }
            public bool GuardoLaOferta { get; private set; }
            public bool? UltimoValor { get; private set; }
            public int UltimoNOrden { get; private set; }

            public Task<HashSet<int>> MarcadasAsync(NVEntities db)
            {
                Lecturas++;
                return Task.FromResult(new HashSet<int>(Marcadas));
            }

            public async Task<bool> GuardarAsync(NVEntities db, Func<Task> guardarOferta, Func<int> nOrden, bool? acumula)
            {
                await guardarOferta();
                GuardoLaOferta = true;
                UltimoValor = acumula;
                UltimoNOrden = nOrden();
                if (acumula.HasValue)
                {
                    if (acumula.Value)
                    {
                        _ = Marcadas.Add(UltimoNOrden);
                    }
                    else
                    {
                        _ = Marcadas.Remove(UltimoNOrden);
                    }
                }
                return Marcadas.Contains(UltimoNOrden);
            }
        }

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
    }
}
