using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Infraestructure.Calidad;
using NestoAPI.Infraestructure.PreparacionAlmacen;
using NestoAPI.Models.PreparacionAlmacen;
using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Security.Principal;
using System.Threading.Tasks;

namespace NestoAPI.Tests.Infrastructure.PreparacionAlmacen
{
    /// <summary>
    /// Novedades 1719 y 1720 (Andrey, reposición 81933 de Algete a Reina, 17/12/26): una PDA dio el 42952 por «No está» (salió de la reposición)
    /// y otra, con la lista ya cargada, leyó 3 unidades once minutos después. La lectura se guardaba sin avisar, «Terminar» respondía 409
    /// hablando de «picking» y de «pedido» y desde la PDA no había forma de quitarla.
    /// </summary>
    [TestClass]
    public class LecturaFueraDeReposicionTests
    {
        private const string EMPRESA = "1";
        private const int REPOSICION = 81933;
        private static readonly DateTime CUANDO = new DateTime(2026, 12, 17, 10, 41, 0);

        private Func<IEscritorEventosCalidad> escritorAntes;
        private Action<Action> segundoPlanoAntes;

        [TestInitialize]
        public void Preparar()
        {
            escritorAntes = RegistroCalidad.Escritor;
            segundoPlanoAntes = RegistroCalidad.EnSegundoPlano;
            RegistroCalidad.Escritor = () => A.Fake<IEscritorEventosCalidad>();
            RegistroCalidad.EnSegundoPlano = trabajo => trabajo();
        }

        [TestCleanup]
        public void Limpiar()
        {
            RegistroCalidad.Escritor = escritorAntes;
            RegistroCalidad.EnSegundoPlano = segundoPlanoAntes;
        }

        private static LineaPickingAlmacenDTO Parada(string producto, int cantidad) =>
            new LineaPickingAlmacenDTO { Orden = 1, Producto = producto, Descripcion = "CREMA " + producto, Cantidad = cantidad, Pasillo = "001", Fila = "002", Columna = "003" };

        private static EscaneoAlmacenDTO Lectura(string producto, int cantidad, string tipo = "REPO", int numero = REPOSICION, string hueco = "001/002/003") =>
            new EscaneoAlmacenDTO
            {
                IdCliente = Guid.NewGuid(),
                TipoOrigen = tipo,
                NumeroOrigen = numero,
                Producto = producto,
                Fase = "PICK",
                Cantidad = cantidad,
                Metodo = "SCAN",
                Dispositivo = "PDA-2",
                FechaEscaneo = CUANDO,
                Hueco = hueco
            };

        private static IPrincipal Almacen() =>
            new GenericPrincipal(new ClaimsIdentity(new[] { new Claim(ClaimTypes.Name, "NUEVAVISION\\Andrey") }, "prueba"), new[] { "Almacén" });

        // ============================================================ (a) el aviso al leer

        [TestMethod]
        public void Calcular_Reposicion81933_LecturaDeUnProductoDadoPorNoEsta_SeAvisaEnteraConElTexto()
        {
            // Regresión del caso: el 42952 ya no está (se dio por «No está»); otra PDA lee 3
            List<ExcesoEscaneoDTO> excesos = ReglaLecturaDeMas.Calcular("REPO", REPOSICION, new[] { Parada("A", 2) },
                new List<LecturaPickingAlmacen>(), new[] { Lectura("42952", 3) }, @"NUEVAVISION\Andrey");

            ExcesoEscaneoDTO exceso = excesos.Single();
            Assert.AreEqual(3, exceso.Unidades, "Sobra toda la lectura");
            Assert.AreEqual(true, exceso.FueraDeLaRecogida);
            Assert.AreEqual("42952", exceso.Producto);
            Assert.AreEqual("001/002/003", exceso.Hueco);
            Assert.AreEqual("REPO", exceso.TipoOrigen);
            Assert.AreEqual(
                "El producto 42952 ya no está en la reposición 81933 (se ha dado por «No está» o se ha quitado de ella): estas 3 unidades no salen. " +
                "Devuélvalas a su hueco 001/002/003 y pulse «Ya las he devuelto».", exceso.Aviso);
        }

        [TestMethod]
        public void Calcular_ProductoQueSigueConSuParadaACero_UsaSuNombreYSuHueco()
        {
            List<ExcesoEscaneoDTO> excesos = ReglaLecturaDeMas.Calcular("REPO", REPOSICION, new[] { Parada("A", 2), Parada("42952", 0) },
                new List<LecturaPickingAlmacen>(), new[] { Lectura("42952", 1, hueco: null) }, "Andrey");

            ExcesoEscaneoDTO exceso = excesos.Single();
            Assert.AreEqual("CREMA 42952", exceso.Descripcion);
            Assert.AreEqual("001/002/003", exceso.Hueco);
            StringAssert.StartsWith(exceso.Aviso, "CREMA 42952 (42952) ya no está en la reposición 81933");
            StringAssert.Contains(exceso.Aviso, "esta unidad no sale. Devuélvala a su hueco 001/002/003");
        }

        [TestMethod]
        public void Calcular_UnDeshacerDeLoLeidoFuera_NoAvisa()
        {
            List<ExcesoEscaneoDTO> excesos = ReglaLecturaDeMas.Calcular("REPO", REPOSICION, new[] { Parada("A", 2) },
                new[] { new LecturaPickingAlmacen { Producto = "42952", Unidades = 3, Usuario = "Andrey" } }, new[] { Lectura("42952", -3) }, "Andrey");

            Assert.AreEqual(0, excesos.Count);
        }

        [TestMethod]
        public void Calcular_EnUnPicking_LoQueYaNoEstaSigueSinJuzgarse()
        {
            // NestoAPI#590: en los pickings no cambia nada (lo de un pedido sacado del picking se aparta para ese pedido)
            List<ExcesoEscaneoDTO> excesos = ReglaLecturaDeMas.Calcular("PICK", 100200, new[] { Parada("A", 2) },
                new List<LecturaPickingAlmacen>(), new[] { Lectura("42952", 3, tipo: "PICK", numero: 100200) }, "Andrey");

            Assert.AreEqual(0, excesos.Count);
        }

        [TestMethod]
        public void ExcesoDeSiempre_NoLlevaLosCamposNuevos()
        {
            List<ExcesoEscaneoDTO> excesos = ReglaLecturaDeMas.Calcular("REPO", REPOSICION, new[] { Parada("A", 1) },
                new[] { new LecturaPickingAlmacen { Producto = "A", Unidades = 1, Usuario = "Pedro" } }, new[] { Lectura("A", 1) }, "Andrey");

            string json = JsonConvert.SerializeObject(excesos.Single());
            Assert.IsFalse(json.Contains("FueraDeLaRecogida"), json);
            Assert.IsFalse(json.Contains("\"Aviso\""), json);
        }

        [TestMethod]
        public async Task GuardarEscaneos_Reposicion_LaLecturaSeGuardaYVuelveEnExcesos()
        {
            IRepositorioPreparacionAlmacen repositorio = A.Fake<IRepositorioPreparacionAlmacen>();
            A.CallTo(() => repositorio.InsertarEscaneo(A<string>._, A<EscaneoAlmacenDTO>._, A<string>._)).Returns(true);
            A.CallTo(() => repositorio.LeerReposicionSalida(EMPRESA, REPOSICION)).Returns(new ReposicionSalida
            {
                Destino = "REI",
                Lineas = new List<LineaPickingAlmacenDTO> { Parada("A", 2) }
            });
            A.CallTo(() => repositorio.LeerLecturasDeSalida(EMPRESA, "REPO", REPOSICION)).Returns(new List<LecturaPickingAlmacen>());
            var servicio = new ServicioPreparacionAlmacen(repositorio, A.Fake<IAlmacenFotosBultos>());
            EscaneoAlmacenDTO lectura = Lectura("42952", 3);

            ResultadoEscaneosAlmacenDTO resultado = await servicio.GuardarEscaneos(EMPRESA, new[] { lectura }, "Andrey");

            Assert.AreEqual(1, resultado.Guardados, "No se rechaza: lo cogido ya está cogido y es la evidencia");
            Assert.AreEqual(lectura.IdCliente, resultado.Excesos.Single().IdCliente);
            Assert.AreEqual(true, resultado.Excesos.Single().FueraDeLaRecogida);
        }

        // ============================================================ (b) el 409 de Terminar habla de reposición

        private static (ServicioSalidas Servicio, IRepositorioPreparacionAlmacen Repositorio) Salidas(RepositorioCorreccionesFalso correcciones = null)
        {
            IRepositorioPreparacionAlmacen repositorio = A.Fake<IRepositorioPreparacionAlmacen>();
            var servicio = new ServicioSalidas(new IOrigenSalida[] { new OrigenSalidaPicking(repositorio), new OrigenSalidaReposicion(repositorio) },
                new RepositorioSalidasFalso(), correcciones: correcciones);
            return (servicio, repositorio);
        }

        private static void ReposicionCon(IRepositorioPreparacionAlmacen repositorio, List<LecturaPickingAlmacen> lecturas)
        {
            A.CallTo(() => repositorio.LeerReposicionSalida(EMPRESA, REPOSICION)).Returns(new ReposicionSalida
            {
                Destino = "REI",
                NombreDestino = "Reina",
                Lineas = new List<LineaPickingAlmacenDTO> { Parada("A", 2) }
            });
            A.CallTo(() => repositorio.LeerLecturasDeSalida(EMPRESA, "REPO", REPOSICION)).Returns(lecturas);
        }

        [TestMethod]
        public async Task Terminar_Reposicion81933ConLoLeidoDelProductoDadoPorNoEsta_HablaDeReposicionYDiceComoQuitarla()
        {
            (ServicioSalidas servicio, IRepositorioPreparacionAlmacen repositorio) = Salidas();
            ReposicionCon(repositorio, new List<LecturaPickingAlmacen>
            {
                new LecturaPickingAlmacen { Producto = "A", Unidades = 2 },
                new LecturaPickingAlmacen { Producto = "42952", Unidades = 3, Usuario = "Andrey" }
            });

            ResultadoTerminarSalida resultado = await servicio.Terminar(EMPRESA, "REPO", REPOSICION, Almacen());

            Assert.AreEqual(EstadoTerminarSalida.SinTerminar, resultado.Estado);
            StringAssert.Contains(resultado.Mensaje, "Ha leído 42952, que ya no está en esta reposición");
            StringAssert.Contains(resultado.Mensaje, "«Ya las he devuelto»");
            Assert.IsFalse(resultado.Mensaje.Contains("picking"), resultado.Mensaje);
            Assert.IsFalse(resultado.Mensaje.Contains("pedido"), resultado.Mensaje);
        }

        [TestMethod]
        public async Task LeerRecogida_Reposicion_DiceLoLeidoFueraYEnUnPickingNoViaja()
        {
            (ServicioSalidas servicio, IRepositorioPreparacionAlmacen repositorio) = Salidas();
            ReposicionCon(repositorio, new List<LecturaPickingAlmacen>
            {
                new LecturaPickingAlmacen { Producto = "42952", Unidades = 3, Usuario = @"NUEVAVISION\Andrey" }
            });
            A.CallTo(() => repositorio.LeerLineasPicking(EMPRESA, 100200)).Returns(new List<LineaPickingAlmacenDTO> { Parada("A", 2) });
            A.CallTo(() => repositorio.LeerLecturasDelPicking(EMPRESA, 100200)).Returns(new List<LecturaPickingAlmacen>
            {
                new LecturaPickingAlmacen { Producto = "42952", Unidades = 3 }
            });

            RecogidaAlmacenDTO repo = await servicio.LeerRecogida(EMPRESA, "REPO", REPOSICION);
            RecogidaAlmacenDTO pick = await servicio.LeerRecogida(EMPRESA, "PICK", 100200);

            LecturaFueraRecogidaDTO fuera = repo.FueraDeLaRecogida.Single();
            Assert.AreEqual("42952", fuera.Producto);
            Assert.AreEqual(3, fuera.Unidades);
            CollectionAssert.AreEqual(new[] { "Andrey" }, fuera.Lectores);
            StringAssert.Contains(fuera.Aviso, "ya no está en la reposición 81933");
            Assert.IsNull(pick.FueraDeLaRecogida);
            Assert.IsFalse(JsonConvert.SerializeObject(pick).Contains("FueraDeLaRecogida"));
        }

        // ============================================================ (c) quitar lo leído fuera desde la PDA

        private static CorregirEscaneoDTO QuitarLeido(int esperadoCogidas, int unidades, string tipo = "REPO", int numero = REPOSICION) => new CorregirEscaneoDTO
        {
            IdCliente = Guid.NewGuid(),
            TipoOrigen = tipo,
            NumeroOrigen = numero,
            Producto = "42952",
            Hueco = "001/002/003",
            Orden = 7,
            Tipo = "LECTURA",
            Unidades = unidades,
            EsperadoCogidas = esperadoCogidas,
            EsperadoFaltas = 0,
            Dispositivo = "PDA-2"
        };

        [TestMethod]
        public async Task Corregir_LoLeidoDeUnProductoQueYaNoEstaEnLaReposicion_SeQuitaEnNegativo()
        {
            var correcciones = new RepositorioCorreccionesFalso();
            (ServicioSalidas servicio, IRepositorioPreparacionAlmacen repositorio) = Salidas(correcciones);
            ReposicionCon(repositorio, new List<LecturaPickingAlmacen>());
            correcciones.Transaccion.Lecturas = new List<LecturaPickingAlmacen> { new LecturaPickingAlmacen { Producto = "42952", Unidades = 3, Usuario = "Andrey" } };

            ResultadoCorreccionLectura resultado = await servicio.CorregirLectura(EMPRESA, QuitarLeido(3, 3), Almacen());

            Assert.AreEqual(EstadoCorreccionLectura.Corregida, resultado.Estado, resultado.Respuesta.Mensaje);
            (EscaneoAlmacenDTO escaneo, string _) = correcciones.Transaccion.Insertados.Single();
            Assert.AreEqual(-3, escaneo.Cantidad);
            Assert.AreEqual("REPO", escaneo.TipoOrigen);
            Assert.AreEqual("001/002/003", escaneo.Hueco);
            Assert.AreEqual(true, resultado.Respuesta.FueraDeLaRecogida);
            Assert.AreEqual(0, resultado.Respuesta.Cogidas);
            Assert.IsNull(resultado.Respuesta.Linea);
            StringAssert.Contains(resultado.Respuesta.Mensaje, "que ya no está en la reposición 81933");
        }

        [TestMethod]
        public async Task Corregir_LoLeidoFueraHaCambiadoMientrasTanto_NoSeTocaNada()
        {
            var correcciones = new RepositorioCorreccionesFalso();
            (ServicioSalidas servicio, IRepositorioPreparacionAlmacen repositorio) = Salidas(correcciones);
            ReposicionCon(repositorio, new List<LecturaPickingAlmacen>());
            correcciones.Transaccion.Lecturas = new List<LecturaPickingAlmacen> { new LecturaPickingAlmacen { Producto = "42952", Unidades = 5 } };

            ResultadoCorreccionLectura resultado = await servicio.CorregirLectura(EMPRESA, QuitarLeido(3, 3), Almacen());

            Assert.AreEqual(EstadoCorreccionLectura.HaCambiado, resultado.Estado);
            Assert.AreEqual(5, resultado.Respuesta.Cogidas);
            Assert.AreEqual(0, correcciones.Transaccion.Insertados.Count);
        }

        [TestMethod]
        public async Task Corregir_EnUnPicking_LaParadaQueYaNoEstaSigueSinCorregirse()
        {
            var correcciones = new RepositorioCorreccionesFalso();
            (ServicioSalidas servicio, IRepositorioPreparacionAlmacen repositorio) = Salidas(correcciones);
            A.CallTo(() => repositorio.LeerLineasPicking(EMPRESA, 100200)).Returns(new List<LineaPickingAlmacenDTO> { Parada("A", 2) });
            correcciones.Transaccion.Lecturas = new List<LecturaPickingAlmacen> { new LecturaPickingAlmacen { Producto = "42952", Unidades = 3 } };

            ResultadoCorreccionLectura resultado = await servicio.CorregirLectura(EMPRESA, QuitarLeido(3, 3, "PICK", 100200), Almacen());

            Assert.AreEqual(EstadoCorreccionLectura.HaCambiado, resultado.Estado);
            Assert.AreEqual("Esa parada ya no está en la recogida: no se ha corregido nada.", resultado.Respuesta.Mensaje);
            Assert.AreEqual(0, correcciones.Transaccion.Insertados.Count);
        }
    }
}
