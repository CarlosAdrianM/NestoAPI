using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Controllers;
using NestoAPI.Infraestructure.Exceptions;
using NestoAPI.Infraestructure.Inventarios;
using NestoAPI.Infraestructure.Reposiciones;
using NestoAPI.Infraestructure.Ubicaciones;
using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Principal;
using System.Threading.Tasks;
using System.Web.Http;
using System.Web.Http.Results;

namespace NestoAPI.Tests.Infrastructure.Inventarios
{
    /// <summary>
    /// NestoAPI#883 (corte 2): el recordatorio de la víspera y la comprobación de la mañana del inventario. El caso es el inventario del sábado
    /// 21/11/26 en Algete (lo que se revisó a mano el 20/11 con Scripts/OneShot_20261120_Ubicaciones_ReservasHuerfanasAntesInventario.sql).
    /// </summary>
    [TestClass]
    public class DiaInventarioTests
    {
        private static readonly DateTime SABADO = new DateTime(2026, 11, 21);
        private static readonly DateTime SABADO_7 = new DateTime(2026, 11, 21, 7, 0, 0);
        private static readonly DateTime VIERNES_7 = new DateTime(2026, 11, 20, 7, 0, 0);
        private static readonly DateTime MIERCOLES_8_30 = new DateTime(2026, 11, 18, 8, 30, 0);

        private static bool SinFestivos(DateTime dia, string almacen) => false;

        private static UbicacionComprobacionInventario U(string producto, int estado, int cantidad = 1, bool lineaViva = false, bool reposicionViva = false,
            string pasillo = "001", string fila = "006", string columna = "015", int? pedido = null, int? traspaso = null)
            => new UbicacionComprobacionInventario
            {
                NumeroOrden = producto.GetHashCode() & 0xFFFF, Producto = producto + "  ", Estado = estado, Cantidad = cantidad, LineaViva = lineaViva,
                ReposicionViva = reposicionViva, Pasillo = pasillo, Fila = fila, Columna = columna, PedidoVta = pedido, NumeroTraspasoRepo = traspaso
            };

        // ---------- LA REGLA ----------

        [TestMethod]
        public void Construir_ClasificaComoElOneShotDel20DeNoviembre()
        {
            var ubicaciones = new[]
            {
                U("40212", 4, reposicionViva: false),                             // reposición de 2025 sin PreExtrProducto: huérfana
                U("33333", 4, 2, reposicionViva: true, traspaso: 81493),          // reposición viva
                U("25964", 3, 5, lineaViva: false, pedido: 924473),               // línea ya facturada: huérfana
                U("11111", 3, 1, lineaViva: true, pedido: 931000),                // picking vivo: no se enseña
                U("22222", 2, 3, pasillo: null, fila: null, columna: null, pedido: 931142)  // pendiente de ubicar
            };

            ComprobacionDiaInventarioDTO c = ReglasDiaInventario.Construir("1", "alg", SABADO, SABADO_7, true, ubicaciones, true, null, null, null);

            Assert.AreEqual("ALG", c.Almacen);
            Assert.AreEqual("33333", c.ReservasReposicionVivas.Single().Producto);
            Assert.AreEqual("001-006-015", c.ReservasReposicionVivas.Single().Hueco);
            CollectionAssert.AreEquivalent(new[] { "40212", "25964" }, c.ReservasHuerfanas.Select(u => u.Producto).ToArray());
            Assert.AreEqual(ReglasDiaInventario.SIN_HUECO, c.PendienteDeUbicar.Single().Hueco);
            Assert.IsFalse(c.TodoLimpio);
            StringAssert.Contains(c.Resumen, "1 reserva de reposición viva (2 unidades): 33333 ×2 en 001-006-015 (traspaso 81493)");
            StringAssert.Contains(c.Resumen, "1 fila pendiente de ubicar (3 unidades): 22222 ×3 (pedido 931142)");
            StringAssert.Contains(c.Resumen, "2 reservas huérfanas (6 unidades)");
            StringAssert.Contains(c.Resumen, "25964 ×5 en 001-006-015 (picking del pedido 924473)");
            StringAssert.Contains(c.Resumen, "40212 ×1 en 001-006-015 (reposición)");
            StringAssert.Contains(c.Resumen, "no corrige nada");
            Assert.IsFalse(c.Resumen.Contains("11111"), "la reserva de picking viva no se enseña");
        }

        [TestMethod]
        public void Construir_NadaEncontrado_TodoLimpio()
        {
            ComprobacionDiaInventarioDTO c = ReglasDiaInventario.Construir("1", "ALG", SABADO, SABADO_7, true,
                new[] { U("11111", 3, lineaViva: true) }, true, new[] { new CuadreUbicacionProducto { Producto = "1", Cuadra = true } }, null, null);

            Assert.IsTrue(c.TodoLimpio);
            Assert.AreEqual("Comprobación del inventario de Algete el sábado 21/11 (7:00): todo limpio.", c.Resumen);
            Assert.AreEqual("Inventario en Algete el sábado 21/11: todo limpio", ReglasDiaInventario.Titulo(c));
        }

        [TestMethod]
        public void Construir_TiendaSinUbicaciones_SoloFilasDeOtrosDias()
        {
            var filas = new[]
            {
                new FilasInventarioOtroDia { Dia = new DateTime(2026, 11, 18), Usuario = "Reina", Filas = 1 },
                new FilasInventarioOtroDia { Dia = new DateTime(2026, 11, 17), Usuario = "Reina", Filas = 2 },
                new FilasInventarioOtroDia { Dia = SABADO, Usuario = "Reina", Filas = 300 }   // las del propio día no son «de otros días»
            };

            ComprobacionDiaInventarioDTO c = ReglasDiaInventario.Construir("1", "REI", SABADO, SABADO_7, false, null, false, null, filas, null);

            Assert.AreEqual(2, c.FilasDeOtrosDias.Count);
            Assert.IsFalse(c.TodoLimpio);
            StringAssert.Contains(c.Resumen, "3 filas de inventario pendientes de otros días: 2 de Reina del 17/11; 1 de Reina del 18/11");
            Assert.AreEqual("Inventario en Reina el sábado 21/11: hay cosas que revisar antes de contar", ReglasDiaInventario.Titulo(c));

            ComprobacionDiaInventarioDTO limpia = ReglasDiaInventario.Construir("1", "REI", SABADO, SABADO_7, false, null, false, null, null, null);
            Assert.IsTrue(limpia.TodoLimpio);
            StringAssert.Contains(limpia.Resumen, "sin ubicaciones");
        }

        [TestMethod]
        public void Construir_DescuadresYLoQueNoSeHaPodidoLeer()
        {
            var cuadre = new[]
            {
                new CuadreUbicacionProducto { Producto = "41255", Stock = 0, Ubicaciones = 1, Cuadra = false },
                new CuadreUbicacionProducto { Producto = "12345", Stock = 3, Ubicaciones = 3, Cuadra = true }
            };

            ComprobacionDiaInventarioDTO c = ReglasDiaInventario.Construir("1", "ALG", SABADO, SABADO_7, true, null, true, cuadre, null,
                new[] { "las filas de inventario de otros días" });

            Assert.AreEqual("41255", c.Descuadres.Single().Producto);
            StringAssert.Contains(c.Resumen, "1 producto descuadrado (stock distinto de lo ubicado): 41255 (stock 0, ubicado 1)");
            StringAssert.Contains(c.Resumen, "No se ha podido comprobar: las filas de inventario de otros días.");
            Assert.IsFalse(ReglasDiaInventario.Construir("1", "ALG", SABADO, SABADO_7, true, null, true, null, null, new[] { "algo" }).TodoLimpio,
                "lo que no se ha podido leer no es «todo limpio»");
        }

        [TestMethod]
        public void Cuerpo_MasDeDiezPorApartado_YNMas()
        {
            IEnumerable<UbicacionComprobacionInventario> muchas = Enumerable.Range(1, 13).Select(i => U("P" + i.ToString("00"), 2, pasillo: null, fila: null, columna: null));

            ComprobacionDiaInventarioDTO c = ReglasDiaInventario.Construir("1", "ALG", SABADO, SABADO_7, true, muchas, true, null, null, null);

            StringAssert.Contains(c.Resumen, "13 filas pendientes de ubicar (13 unidades)");
            StringAssert.Contains(c.Resumen, "P10 ×1… y 3 más");
            Assert.IsFalse(c.Resumen.Contains("P11"));
        }

        [TestMethod]
        public void TocaRecordar_LaVisperaSiElAvisoYaSalioYQuedaAlgo()
        {
            var fecha = new FechaInventarioDTO { Almacen = "ALG", Fecha = SABADO, AvisoEnviado = MIERCOLES_8_30, Pendientes = 2 };
            Assert.IsTrue(ReglasDiaInventario.TocaRecordar(fecha, VIERNES_7, SinFestivos), "viernes 20, la víspera");
            Assert.IsFalse(ReglasDiaInventario.TocaRecordar(fecha, new DateTime(2026, 11, 19, 7, 0, 0), SinFestivos), "el jueves no");
            Assert.IsFalse(ReglasDiaInventario.TocaRecordar(fecha, SABADO_7, SinFestivos), "el propio día no");

            var lunes = new FechaInventarioDTO { Almacen = "ALG", Fecha = new DateTime(2026, 11, 23), AvisoEnviado = MIERCOLES_8_30, Pendientes = 1 };
            Assert.IsTrue(ReglasDiaInventario.TocaRecordar(lunes, VIERNES_7, SinFestivos), "inventario en lunes: el viernes, no el domingo");

            fecha.Pendientes = 0;
            Assert.IsFalse(ReglasDiaInventario.TocaRecordar(fecha, VIERNES_7, SinFestivos), "todo decidido");
            fecha.Pendientes = 2;
            fecha.AvisoEnviado = null;
            Assert.IsFalse(ReglasDiaInventario.TocaRecordar(fecha, VIERNES_7, SinFestivos), "sin aviso todavía: ya sale hoy el aviso");
            fecha.AvisoEnviado = new DateTime(2026, 11, 20, 8, 30, 0);
            Assert.IsFalse(ReglasDiaInventario.TocaRecordar(fecha, new DateTime(2026, 11, 20, 9, 0, 0), SinFestivos), "el aviso ha salido hoy");
        }

        [TestMethod]
        public void Claves_PorFechaYTipo()
        {
            var fecha = new FechaInventarioDTO { Id = 7, Almacen = "ALG", Fecha = SABADO };
            Assert.AreEqual("Recordatorio 7 2026-11-21", ReglasDiaInventario.ClaveRecordatorio(fecha));
            Assert.AreEqual("Comprobacion 7 2026-11-21", ReglasDiaInventario.ClaveComprobacion(fecha));
        }

        // ---------- la comprobación (lectura) ----------

        private IRepositorioComprobacionInventario repoComprobacion;
        private IServicioCuadreUbicaciones cuadre;

        [TestInitialize]
        public void Preparar()
        {
            repoComprobacion = A.Fake<IRepositorioComprobacionInventario>();
            cuadre = A.Fake<IServicioCuadreUbicaciones>();
            A.CallTo(() => repoComprobacion.TieneControlUbicaciones("1", "ALG")).Returns(Task.FromResult<bool?>(true));
            A.CallTo(() => repoComprobacion.TieneControlUbicaciones("1", "REI")).Returns(Task.FromResult<bool?>(false));
            A.CallTo(() => repoComprobacion.LeerUbicaciones(A<string>._, A<string>._, A<string>._))
                .Returns(Task.FromResult(new List<UbicacionComprobacionInventario>()));
            A.CallTo(() => repoComprobacion.LeerFilasDeOtrosDias(A<string>._, A<string>._, A<string>._, A<DateTime>._))
                .Returns(Task.FromResult(new List<FilasInventarioOtroDia>()));
            A.CallTo(() => cuadre.Cuadrar(A<string>._, A<string>._, A<string>._)).Returns(Task.FromResult(new List<CuadreUbicacionProducto>()));

            repositorio = A.Fake<IRepositorioFechasInventario>();
            avisador = A.Fake<IAvisadorFechasInventario>();
            registro = A.Fake<IRegistroAvisosInventario>();
            comprobacion = A.Fake<IServicioComprobacionInventario>();
            A.CallTo(() => repositorio.TablaCreada()).Returns(true);
            A.CallTo(() => repositorio.LeerCalendario(A<string>._)).ReturnsLazily(() => Task.FromResult(Calendario()));
            A.CallTo(() => repositorio.Leer(A<string>._, A<DateTime>._)).ReturnsLazily(() => Task.FromResult(new List<FechaInventarioDTO>
            {
                new FechaInventarioDTO { Id = 7, Empresa = "1", Almacen = "ALG", Fecha = SABADO, AvisoEnviado = MIERCOLES_8_30 }
            }));
            A.CallTo(() => repositorio.LeerDecisiones(A<IEnumerable<int>>._)).Returns(Task.FromResult(new List<DecisionViajeInventario>()));
            A.CallTo(() => registro.YaApuntado(A<string>._, A<DateTime>._)).Returns(Task.FromResult(false));
            A.CallTo(() => comprobacion.Comprobar(A<string>._, A<string>._, A<DateTime>._, A<bool>._)).ReturnsLazily(() => Task.FromResult(
                ReglasDiaInventario.Construir("1", "ALG", SABADO, SABADO_7, true, null, true, null, null, null)));
        }

        private ServicioComprobacionInventario Comprobador() => new ServicioComprobacionInventario(repoComprobacion, cuadre, () => SABADO_7);

        [TestMethod]
        public async Task Comprobar_Algete_LeeTodoYElCuadreDelAlmacenEntero()
        {
            ComprobacionDiaInventarioDTO c = await Comprobador().Comprobar("1", "alg", SABADO, conDescuadres: true);

            Assert.IsTrue(c.TodoLimpio);
            Assert.IsTrue(c.DescuadresComprobados);
            A.CallTo(() => repoComprobacion.LeerUbicaciones("1", "3", "ALG")).MustHaveHappenedOnceExactly();
            A.CallTo(() => cuadre.Cuadrar("1", "ALG", null)).MustHaveHappenedOnceExactly();
            A.CallTo(() => repoComprobacion.LeerFilasDeOtrosDias("1", "3", "ALG", SABADO)).MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public async Task Comprobar_SinDescuadres_NoHaceElCuadre()
        {
            ComprobacionDiaInventarioDTO c = await Comprobador().Comprobar("1", "ALG", SABADO, conDescuadres: false);

            Assert.IsFalse(c.DescuadresComprobados);
            A.CallTo(() => cuadre.Cuadrar(A<string>._, A<string>._, A<string>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task Comprobar_TiendaSinUbicaciones_SoloLasFilasDeInventario()
        {
            ComprobacionDiaInventarioDTO c = await Comprobador().Comprobar("1", "REI", SABADO, conDescuadres: true);

            Assert.AreEqual(false, c.ControlUbicaciones);
            A.CallTo(() => repoComprobacion.LeerUbicaciones(A<string>._, A<string>._, A<string>._)).MustNotHaveHappened();
            A.CallTo(() => cuadre.Cuadrar(A<string>._, A<string>._, A<string>._)).MustNotHaveHappened();
            A.CallTo(() => repoComprobacion.LeerFilasDeOtrosDias("1", "3", "REI", SABADO)).MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public async Task Comprobar_UnaLecturaFalla_ElRestoSaleIgual()
        {
            A.CallTo(() => repoComprobacion.LeerUbicaciones(A<string>._, A<string>._, A<string>._)).Throws(new InvalidOperationException("tiempo de espera"));
            A.CallTo(() => repoComprobacion.LeerFilasDeOtrosDias(A<string>._, A<string>._, A<string>._, A<DateTime>._)).Returns(Task.FromResult(
                new List<FilasInventarioOtroDia> { new FilasInventarioOtroDia { Dia = new DateTime(2026, 11, 17), Usuario = "Reina", Filas = 3 } }));

            ComprobacionDiaInventarioDTO c = await Comprobador().Comprobar("1", "ALG", SABADO, conDescuadres: true);

            CollectionAssert.AreEqual(new[] { "las reservas y lo pendiente de ubicar" }, c.NoComprobado);
            Assert.AreEqual(3, c.FilasDeOtrosDias.Single().Filas);
            Assert.IsFalse(c.TodoLimpio);
        }

        [TestMethod]
        public async Task Comprobar_AlmacenRaro_400()
        {
            try
            {
                _ = await Comprobador().Comprobar("1", "PRV", SABADO, true);
                Assert.Fail("Tenía que lanzar");
            }
            catch (NestoBusinessException ex)
            {
                Assert.AreEqual(HttpStatusCode.BadRequest, ex.StatusCode);
            }
        }

        // ---------- el job: recordatorio y comprobación ----------

        private IRepositorioFechasInventario repositorio;
        private IAvisadorFechasInventario avisador;
        private IRegistroAvisosInventario registro;
        private IServicioComprobacionInventario comprobacion;

        private static ReposicionCalendario Fila(string origen, string destino, byte dia, int horaCierre, byte antelacion)
            => new ReposicionCalendario
            {
                Empresa = "1", AlmacenOrigen = origen, AlmacenDestino = destino, DiaSemana = dia, Activo = true,
                HoraCierre = TimeSpan.FromHours(horaCierre), HoraLlegadaHabitual = TimeSpan.FromHours(13), LaborablesAntelacionCierre = antelacion
            };

        private static List<ReposicionCalendario> Calendario() => new List<ReposicionCalendario>
        {
            Fila("REI", "ALG", 5, 9, 0),
            Fila("ALC", "ALG", 5, 9, 0),
            Fila("ALG", "REI", 1, 12, 1)
        };

        private ServicioDiaInventario Dia(DateTime ahora)
        {
            var fechas = new ServicioFechasInventario(repositorio, null, avisador, SinFestivos, () => new List<ExcepcionCalendarioReposicionDTO>(), () => ahora);
            return new ServicioDiaInventario(repositorio, fechas, comprobacion, avisador, registro, SinFestivos, () => ahora);
        }

        [TestMethod]
        public async Task LaVispera_RecuerdaLasPendientesYLoApunta()
        {
            ResultadoDiaInventario r = await Dia(VIERNES_7).Ejecutar("1");

            Assert.AreEqual(1, r.Recordatorios);
            Assert.AreEqual(0, r.Comprobaciones, "la comprobación es el propio día");
            A.CallTo(() => avisador.Avisar("1", A<IEnumerable<string>>.That.Matches(a => a.Contains("REI") && a.Contains("ALC") && a.Contains("ALG")),
                    A<string>.That.StartsWith("Recordatorio: inventario en Algete el sábado 21/11"),
                    A<string>.That.StartsWith("Recordatorio. El sábado 21/11 hay inventario en Algete y siguen activas 3 reposiciones"), 7))
                .MustHaveHappenedOnceExactly()
                .Then(A.CallTo(() => registro.Apuntar("Recordatorio 7 2026-11-21", A<string>._)).MustHaveHappenedOnceExactly());
            A.CallTo(() => registro.YaApuntado("Recordatorio 7 2026-11-21", VIERNES_7.Date)).MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public async Task LaVispera_YaApuntado_NoRepite()
        {
            A.CallTo(() => registro.YaApuntado(A<string>._, A<DateTime>._)).Returns(Task.FromResult(true));

            ResultadoDiaInventario r = await Dia(VIERNES_7).Ejecutar("1");

            Assert.AreEqual(0, r.Recordatorios);
            A.CallTo(() => avisador.Avisar(A<string>._, A<IEnumerable<string>>._, A<string>._, A<string>._, A<int>._)).MustNotHaveHappened();
            A.CallTo(() => registro.Apuntar(A<string>._, A<string>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task LaVispera_TodoDecidido_NiAvisaNiApunta()
        {
            A.CallTo(() => repositorio.LeerCalendario(A<string>._)).Returns(Task.FromResult(new List<ReposicionCalendario>()));

            ResultadoDiaInventario r = await Dia(VIERNES_7).Ejecutar("1");

            Assert.AreEqual(0, r.Recordatorios);
            A.CallTo(() => avisador.Avisar(A<string>._, A<IEnumerable<string>>._, A<string>._, A<string>._, A<int>._)).MustNotHaveHappened();
            A.CallTo(() => registro.Apuntar(A<string>._, A<string>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task ElDiaDelInventario_ComprobacionConCuadrePorLaCampanaYApuntada()
        {
            ResultadoDiaInventario r = await Dia(SABADO_7).Ejecutar("1");

            Assert.AreEqual(1, r.Comprobaciones);
            Assert.AreEqual(0, r.Recordatorios);
            A.CallTo(() => comprobacion.Comprobar("1", "ALG", SABADO, true)).MustHaveHappenedOnceExactly();
            A.CallTo(() => avisador.AvisarConTipo("1", A<IEnumerable<string>>.That.Matches(a => a.Contains("ALG")),
                    "Inventario en Algete el sábado 21/11: todo limpio", A<string>.That.EndsWith("todo limpio."), 7,
                    ReglasDiaInventario.TIPO_NOTIFICACION_COMPROBACION))
                .MustHaveHappenedOnceExactly()
                .Then(A.CallTo(() => registro.Apuntar("Comprobacion 7 2026-11-21", A<string>._)).MustHaveHappenedOnceExactly());
        }

        [TestMethod]
        public async Task ElDiaDelInventario_YaApuntada_NoRepiteNiConsulta()
        {
            A.CallTo(() => registro.YaApuntado("Comprobacion 7 2026-11-21", A<DateTime>._)).Returns(Task.FromResult(true));

            ResultadoDiaInventario r = await Dia(SABADO_7).Ejecutar("1");

            Assert.AreEqual(0, r.Comprobaciones);
            A.CallTo(() => comprobacion.Comprobar(A<string>._, A<string>._, A<DateTime>._, A<bool>._)).MustNotHaveHappened();
            A.CallTo(() => avisador.AvisarConTipo(A<string>._, A<IEnumerable<string>>._, A<string>._, A<string>._, A<int>._, A<string>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task ElDiaDelInventario_FallaElAviso_NoSeApuntaYNoLanza()
        {
            A.CallTo(() => avisador.AvisarConTipo(A<string>._, A<IEnumerable<string>>._, A<string>._, A<string>._, A<int>._, A<string>._))
                .Throws(new InvalidOperationException("buzón caído"));

            ResultadoDiaInventario r = await Dia(SABADO_7).Ejecutar("1");

            Assert.AreEqual(0, r.Comprobaciones);
            A.CallTo(() => registro.Apuntar(A<string>._, A<string>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task OtroDia_Nada()
        {
            ResultadoDiaInventario r = await Dia(new DateTime(2026, 11, 19, 7, 0, 0)).Ejecutar("1");

            Assert.AreEqual(0, r.Recordatorios + r.Comprobaciones);
            A.CallTo(() => registro.YaApuntado(A<string>._, A<DateTime>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task SinTabla_NadaYNoLanza()
        {
            A.CallTo(() => repositorio.TablaCreada()).Returns(false);

            ResultadoDiaInventario r = await Dia(SABADO_7).Ejecutar("1");

            Assert.AreEqual(0, r.Recordatorios + r.Comprobaciones);
            A.CallTo(() => repositorio.Leer(A<string>._, A<DateTime>._)).MustNotHaveHappened();
        }

        // ---------- el endpoint ----------

        private InventariosFechasController Controlador(params string[] roles) => new InventariosFechasController(null, null, comprobacion)
        {
            User = new GenericPrincipal(new GenericIdentity("Andre", "Bearer"), roles),
            Request = new HttpRequestMessage(),
            Configuration = new HttpConfiguration()
        };

        private static HttpStatusCode Estado(IHttpActionResult r) => (HttpStatusCode)r.GetType().GetProperty("StatusCode").GetValue(r);

        [TestMethod]
        public async Task Endpoint_AlmacenDireccionEInformatica_SinCuadrePorDefecto()
        {
            foreach (string rol in new[] { Constantes.GruposSeguridad.ALMACEN, Constantes.GruposSeguridad.DIRECCION, Constantes.GruposSeguridad.INFORMATICA })
            {
                IHttpActionResult r = await Controlador(rol).GetComprobacion("ALG", SABADO);
                Assert.IsInstanceOfType(r, typeof(OkNegotiatedContentResult<ComprobacionDiaInventarioDTO>), rol);
            }
            A.CallTo(() => comprobacion.Comprobar("1", "ALG", SABADO, false)).MustHaveHappened(3, Times.Exactly);
        }

        [TestMethod]
        public async Task Endpoint_OtroGrupo_403YNoConsulta()
        {
            IHttpActionResult r = await Controlador("Tiendas").GetComprobacion("ALG", SABADO, true);

            Assert.AreEqual(HttpStatusCode.Forbidden, Estado(r));
            A.CallTo(() => comprobacion.Comprobar(A<string>._, A<string>._, A<DateTime>._, A<bool>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task Endpoint_AlmacenRaro_400()
        {
            IHttpActionResult r = await Controlador(Constantes.GruposSeguridad.ALMACEN).GetComprobacion("PRV");

            Assert.AreEqual(HttpStatusCode.BadRequest, Estado(r));
            A.CallTo(() => comprobacion.Comprobar(A<string>._, A<string>._, A<DateTime>._, A<bool>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public void Endpoint_RutaYVerbo()
        {
            System.Reflection.MethodInfo metodo = typeof(InventariosFechasController).GetMethod(nameof(InventariosFechasController.GetComprobacion));
            Assert.AreEqual("Comprobacion", ((RouteAttribute)metodo.GetCustomAttributes(typeof(RouteAttribute), false)[0]).Template);
            Assert.AreEqual(1, metodo.GetCustomAttributes(typeof(HttpGetAttribute), false).Length);
        }
    }
}
