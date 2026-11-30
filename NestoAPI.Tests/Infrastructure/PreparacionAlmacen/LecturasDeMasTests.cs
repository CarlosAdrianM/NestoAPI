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
    /// NestoAPI#914 (Carlos 30/11/26): dos PDA en la misma recogida leen las mismas unidades; la que sube tarde ya no lo pierde en silencio:
    /// la API lo guarda igual, lo devuelve en Excesos, lo apunta como señal de calidad y lo enseña en el GET y al terminar.
    /// </summary>
    [TestClass]
    public class LecturasDeMasTests
    {
        private const string EMPRESA = "1";
        private const int PICKING = 100200;
        private static readonly DateTime CUANDO = new DateTime(2026, 11, 30, 10, 15, 0);

        private IRepositorioPreparacionAlmacen repositorio;
        private ServicioPreparacionAlmacen servicio;
        private List<EventoCalidad> eventos;
        private Func<IEscritorEventosCalidad> escritorAntes;
        private Action<Action> segundoPlanoAntes;

        [TestInitialize]
        public void Preparar()
        {
            repositorio = A.Fake<IRepositorioPreparacionAlmacen>();
            A.CallTo(() => repositorio.InsertarEscaneo(A<string>._, A<EscaneoAlmacenDTO>._, A<string>._)).Returns(true);
            servicio = new ServicioPreparacionAlmacen(repositorio, A.Fake<IAlmacenFotosBultos>());
            eventos = new List<EventoCalidad>();
            escritorAntes = RegistroCalidad.Escritor;
            segundoPlanoAntes = RegistroCalidad.EnSegundoPlano;
            IEscritorEventosCalidad escritor = A.Fake<IEscritorEventosCalidad>();
            A.CallTo(() => escritor.Escribir(A<EventoCalidad>._)).Invokes((EventoCalidad e) => eventos.Add(e));
            RegistroCalidad.Escritor = () => escritor;
            RegistroCalidad.EnSegundoPlano = trabajo => trabajo();
        }

        [TestCleanup]
        public void Limpiar()
        {
            RegistroCalidad.Escritor = escritorAntes;
            RegistroCalidad.EnSegundoPlano = segundoPlanoAntes;
        }

        private static LineaPickingAlmacenDTO Parada(string producto, int cantidad, string pasillo = "004", int orden = 1) =>
            new LineaPickingAlmacenDTO { Orden = orden, Producto = producto, Descripcion = "VIALES " + producto, Cantidad = cantidad, Pasillo = pasillo, Fila = "002", Columna = "001" };

        private static LecturaPickingAlmacen Leido(string producto, int unidades, string usuario, int faltas = 0) =>
            new LecturaPickingAlmacen { Producto = producto, Unidades = unidades, Usuario = usuario, Faltas = faltas };

        private static EscaneoAlmacenDTO Lectura(string producto, int cantidad, string metodo = "SCAN", string hueco = null, string tipo = "PICK", int numero = PICKING) =>
            new EscaneoAlmacenDTO
            {
                IdCliente = Guid.NewGuid(),
                TipoOrigen = tipo,
                NumeroOrigen = numero,
                Producto = producto,
                Fase = "PICK",
                Cantidad = cantidad,
                Metodo = metodo,
                Dispositivo = "PDA-2",
                FechaEscaneo = CUANDO,
                Hueco = hueco
            };

        private void PickingCon(List<LineaPickingAlmacenDTO> paradas, List<LecturaPickingAlmacen> antes)
        {
            A.CallTo(() => repositorio.LeerLineasPicking(EMPRESA, PICKING)).Returns(paradas);
            A.CallTo(() => repositorio.LeerLecturasDelPicking(EMPRESA, PICKING)).Returns(antes);
        }

        // ============================================================ LA REGLA (pura)

        [TestMethod]
        public void Calcular_PedroYaLasHabiaCogido_LasDeAndreSobran()
        {
            List<ExcesoEscaneoDTO> excesos = ReglaLecturaDeMas.Calcular("PICK", PICKING, new[] { Parada("41262", 2) },
                new[] { Leido("41262", 2, "Pedro") }, new[] { Lectura("41262", 2, hueco: "004/002/001") }, @"NUEVAVISION\Andre");

            Assert.AreEqual(1, excesos.Count);
            Assert.AreEqual(2, excesos[0].Unidades);
            Assert.AreEqual("Pedro", excesos[0].LoHabiaCogido);
            Assert.AreEqual("004/002/001", excesos[0].Hueco);
            Assert.AreEqual("VIALES 41262", excesos[0].Descripcion);
            Assert.AreEqual(CUANDO, excesos[0].Cuando);
            Assert.AreEqual("PICK", excesos[0].TipoOrigen);
        }

        [TestMethod]
        public void Calcular_SoloSobraLoQuePasa_NoTodaLaLectura()
        {
            List<ExcesoEscaneoDTO> excesos = ReglaLecturaDeMas.Calcular("PICK", PICKING, new[] { Parada("A", 3) },
                new[] { Leido("A", 2, "Pedro") }, new[] { Lectura("A", 2) }, "Andre");

            Assert.AreEqual(1, excesos.Single().Unidades);
        }

        [TestMethod]
        public void Calcular_SinHuecoEnLaLectura_ElDeLaParada()
        {
            List<ExcesoEscaneoDTO> excesos = ReglaLecturaDeMas.Calcular("PICK", PICKING, new[] { Parada("A", 1, "007") },
                new[] { Leido("A", 1, "Pedro") }, new[] { Lectura("A", 1) }, "Andre");

            Assert.AreEqual("007/002/001", excesos.Single().Hueco);
        }

        [TestMethod]
        public void Calcular_ConLoQueQuedaba_NoHayExceso()
        {
            List<ExcesoEscaneoDTO> excesos = ReglaLecturaDeMas.Calcular("PICK", PICKING, new[] { Parada("A", 4) },
                new[] { Leido("A", 2, "Pedro") }, new[] { Lectura("A", 2) }, "Andre");

            Assert.AreEqual(0, excesos.Count);
        }

        [TestMethod]
        public void Calcular_UnDeshacerEnElMismoLote_BajaLaCuenta()
        {
            // Andre lee 1, lo deshace (−1) y lo vuelve a leer: la cuenta va 2, 1, 2 y nunca pasa de lo esperado
            List<ExcesoEscaneoDTO> excesos = ReglaLecturaDeMas.Calcular("PICK", PICKING, new[] { Parada("A", 2) },
                new[] { Leido("A", 1, "Pedro") }, new[] { Lectura("A", 1), Lectura("A", -1), Lectura("A", 1) }, "Andre");

            Assert.AreEqual(0, excesos.Count, "1 de Pedro + 1 de Andre = 2: lo esperado");
        }

        [TestMethod]
        public void Calcular_LasFaltasNoSonMercanciaCogida()
        {
            // Pedro dio 2 por falta; Andre las encuentra: no es de más (la falta se deshará)
            List<ExcesoEscaneoDTO> excesos = ReglaLecturaDeMas.Calcular("PICK", PICKING, new[] { Parada("A", 2) },
                new[] { Leido("A", 0, "Pedro", faltas: 2) }, new[] { Lectura("A", 2), Lectura("A", 1, metodo: "FALTA") }, "Andre");

            Assert.AreEqual(0, excesos.Count);
        }

        [TestMethod]
        public void Calcular_ProductoQueYaNoEstaEnLaRecogida_NoSeJuzga()
        {
            List<ExcesoEscaneoDTO> excesos = ReglaLecturaDeMas.Calcular("PICK", PICKING, new[] { Parada("A", 1) },
                new[] { Leido("B", 3, "Pedro") }, new[] { Lectura("B", 1) }, "Andre");

            Assert.AreEqual(0, excesos.Count);
        }

        [TestMethod]
        public void Calcular_SoloLoHabiaLeidoElMismo_SinNombre()
        {
            List<ExcesoEscaneoDTO> excesos = ReglaLecturaDeMas.Calcular("PICK", PICKING, new[] { Parada("A", 1) },
                new[] { Leido("A", 1, @"NUEVAVISION\Andre") }, new[] { Lectura("A", 1) }, "Andre");

            Assert.AreEqual(1, excesos.Single().Unidades);
            Assert.IsNull(excesos.Single().LoHabiaCogido);
        }

        [TestMethod]
        public void Calcular_VariasPersonasAntes_LosNombres()
        {
            List<ExcesoEscaneoDTO> excesos = ReglaLecturaDeMas.Calcular("PICK", PICKING, new[] { Parada("A", 2) },
                new[] { Leido("A", 1, "Pedro"), Leido("A", 1, "Alfredo") }, new[] { Lectura("A", 1) }, "Andre");

            Assert.AreEqual("Alfredo y Pedro", excesos.Single().LoHabiaCogido);
        }

        [TestMethod]
        public void DeMas_UnaLecturaNegativaPosterior_LoDejaACero()
        {
            var paradas = new[] { Parada("A", 2) };
            Assert.AreEqual(2, ReglaLecturaDeMas.DeMas(paradas, new[] { Leido("A", 2, "Pedro"), Leido("A", 2, "Andre") }).Single().Unidades);

            // «Ya las he devuelto»: Andre manda -2 (el mismo mecanismo que Deshacer), así que lo suyo queda en 0
            Assert.AreEqual(0, ReglaLecturaDeMas.DeMas(paradas, new[] { Leido("A", 2, "Pedro"), Leido("A", 0, "Andre") }).Count);
        }

        [TestMethod]
        public void Aviso_DosPersonas_LaFraseDeUsted()
        {
            var deMas = ReglaLecturaDeMas.DeMas(new[] { Parada("A", 2) }, new[] { Leido("A", 2, "Pedro"), Leido("A", 2, "Andre") });

            Assert.AreEqual("Hay 2 unidades de más de VIALES A (A) leídas por dos personas (Andre y Pedro): compruebe que se han devuelto a su hueco.",
                ReglaLecturaDeMas.Aviso(deMas));
        }

        [TestMethod]
        public void Aviso_UnaUnidadDeUnaPersona_EnSingular()
        {
            var deMas = ReglaLecturaDeMas.DeMas(new[] { Parada("A", 1) }, new[] { Leido("A", 2, "Pedro") });

            Assert.AreEqual("Hay 1 unidad de más de VIALES A (A) leída por Pedro: compruebe que se ha devuelto a su hueco.", ReglaLecturaDeMas.Aviso(deMas));
            Assert.IsNull(ReglaLecturaDeMas.Aviso(new List<DeMasRecogidaDTO>()));
        }

        // ============================================================ POST api/Almacen/Escaneos

        [TestMethod]
        public async Task GuardarEscaneos_ConExceso_SeGuardaIgualYVuelveEnExcesos()
        {
            PickingCon(new List<LineaPickingAlmacenDTO> { Parada("41262", 2) }, new List<LecturaPickingAlmacen> { Leido("41262", 2, "Pedro") });
            EscaneoAlmacenDTO lectura = Lectura("41262", 2, hueco: "004/002/001");

            ResultadoEscaneosAlmacenDTO resultado = await servicio.GuardarEscaneos(EMPRESA, new[] { lectura }, @"NUEVAVISION\Andre");

            Assert.AreEqual(1, resultado.Guardados, "Se guarda igual: es la evidencia");
            A.CallTo(() => repositorio.InsertarEscaneo(EMPRESA, lectura, A<string>._)).MustHaveHappenedOnceExactly();
            ExcesoEscaneoDTO exceso = resultado.Excesos.Single();
            Assert.AreEqual(lectura.IdCliente, exceso.IdCliente);
            Assert.AreEqual(2, exceso.Unidades);
            Assert.AreEqual("Pedro", exceso.LoHabiaCogido);
        }

        [TestMethod]
        public async Task GuardarEscaneos_ConExceso_ApuntaLaSenalDeCalidadInformativa()
        {
            PickingCon(new List<LineaPickingAlmacenDTO> { Parada("41262", 2) }, new List<LecturaPickingAlmacen> { Leido("41262", 2, "Pedro") });

            _ = await servicio.GuardarEscaneos(EMPRESA, new[] { Lectura("41262", 1) }, @"NUEVAVISION\Andre");

            EventoCalidad evento = eventos.Single();
            Assert.AreEqual(TiposEventoCalidad.LECTURA_DE_MAS, evento.Tipo);
            Assert.AreEqual("Andre", evento.Usuario, "Quien subió tarde");
            Assert.IsNull(evento.Imputado, "Informativo: no se imputa a nadie");
            Assert.AreEqual("Picking " + PICKING, evento.Documento);
            StringAssert.Contains(evento.Detalle, "\"LoHabiaCogido\":\"Pedro\"");
            StringAssert.Contains(evento.Detalle, "\"Unidades\":1");
        }

        [TestMethod]
        public async Task GuardarEscaneos_Reenvio_NoGeneraOtroExcesoNiOtraSenal()
        {
            PickingCon(new List<LineaPickingAlmacenDTO> { Parada("A", 2) }, new List<LecturaPickingAlmacen> { Leido("A", 2, "Pedro"), Leido("A", 1, "Andre") });
            A.CallTo(() => repositorio.InsertarEscaneo(A<string>._, A<EscaneoAlmacenDTO>._, A<string>._)).Returns(false);

            ResultadoEscaneosAlmacenDTO resultado = await servicio.GuardarEscaneos(EMPRESA, new[] { Lectura("A", 1) }, "Andre");

            Assert.AreEqual(1, resultado.Repetidos);
            Assert.IsNull(resultado.Excesos);
            Assert.AreEqual(0, eventos.Count);
        }

        [TestMethod]
        public async Task GuardarEscaneos_SinExceso_ElCampoNiSiquieraViajaEnElJson()
        {
            PickingCon(new List<LineaPickingAlmacenDTO> { Parada("A", 5) }, new List<LecturaPickingAlmacen> { Leido("A", 2, "Pedro") });

            ResultadoEscaneosAlmacenDTO resultado = await servicio.GuardarEscaneos(EMPRESA, new[] { Lectura("A", 1) }, "Andre");

            Assert.IsNull(resultado.Excesos);
            Assert.IsFalse(JsonConvert.SerializeObject(resultado).Contains("Excesos"));
            Assert.AreEqual(1, resultado.Guardados);
        }

        [TestMethod]
        public async Task GuardarEscaneos_Reposicion_TambienMira()
        {
            A.CallTo(() => repositorio.LeerReposicionSalida(EMPRESA, 81200)).Returns(new ReposicionSalida
            {
                Destino = "REI",
                Lineas = new List<LineaPickingAlmacenDTO> { Parada("B", 3) }
            });
            A.CallTo(() => repositorio.LeerLecturasDeSalida(EMPRESA, "REPO", 81200)).Returns(new List<LecturaPickingAlmacen> { Leido("B", 3, "Pedro") });

            ResultadoEscaneosAlmacenDTO resultado = await servicio.GuardarEscaneos(EMPRESA, new[] { Lectura("B", 1, tipo: "REPO", numero: 81200) }, "Andre");

            Assert.AreEqual(1, resultado.Excesos.Single().Unidades);
            Assert.AreEqual("REPO", resultado.Excesos.Single().TipoOrigen);
            Assert.AreEqual("Traspaso 81200", eventos.Single().Documento);
        }

        [TestMethod]
        public async Task GuardarEscaneos_ElPackingYLasFaltasSolas_NoSeMiran()
        {
            var packing = Lectura("A", 1);
            packing.Fase = "PACK";
            packing.Pedido = 926940;

            ResultadoEscaneosAlmacenDTO resultado = await servicio.GuardarEscaneos(EMPRESA, new[] { packing, Lectura("A", 1, metodo: "FALTA") }, "Andre");

            Assert.AreEqual(2, resultado.Guardados);
            A.CallTo(() => repositorio.LeerLineasPicking(A<string>._, A<int>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task GuardarEscaneos_ConCerrojo_TodoDentroYLaRecogidaCorrecta()
        {
            var cerrojo = new CerrojoFalso();
            servicio = new ServicioPreparacionAlmacen(repositorio, A.Fake<IAlmacenFotosBultos>(), cerrojoRecogidas: cerrojo);
            PickingCon(new List<LineaPickingAlmacenDTO> { Parada("A", 1) }, new List<LecturaPickingAlmacen> { Leido("A", 1, "Pedro") });

            ResultadoEscaneosAlmacenDTO resultado = await servicio.GuardarEscaneos(EMPRESA, new[] { Lectura("A", 1) }, "Andre");

            Assert.AreEqual("1|PICK|" + PICKING, cerrojo.Pedidos.Single());
            Assert.AreEqual(1, resultado.Excesos.Single().Unidades);
        }

        [TestMethod]
        public async Task GuardarEscaneos_SinCerrojo_SeGuardaComoSiempreSinMirar()
        {
            var cerrojo = new CerrojoFalso { Falla = true };
            servicio = new ServicioPreparacionAlmacen(repositorio, A.Fake<IAlmacenFotosBultos>(), cerrojoRecogidas: cerrojo);
            PickingCon(new List<LineaPickingAlmacenDTO> { Parada("A", 1) }, new List<LecturaPickingAlmacen> { Leido("A", 1, "Pedro") });
            EscaneoAlmacenDTO lectura = Lectura("A", 1);

            ResultadoEscaneosAlmacenDTO resultado = await servicio.GuardarEscaneos(EMPRESA, new[] { lectura }, "Andre");

            Assert.AreEqual(1, resultado.Guardados, "Nunca se rechaza: lo cogido ya está cogido");
            Assert.IsNull(resultado.Excesos);
            A.CallTo(() => repositorio.InsertarEscaneo(EMPRESA, lectura, A<string>._)).MustHaveHappenedOnceExactly();
        }

        private class CerrojoFalso : ICerrojoRecogidas
        {
            public bool Falla { get; set; }
            public List<string> Pedidos { get; } = new List<string>();

            public async Task<T> EnCerrojo<T>(string empresa, string tipo, int numero, Func<Task<T>> trabajo)
            {
                Pedidos.Add($"{empresa}|{tipo}|{numero}");
                if (Falla)
                {
                    throw new TimeoutException("sin cerrojo");
                }
                return await trabajo();
            }
        }

        // ============================================================ GET de la recogida y Terminar

        [TestMethod]
        public void MontarRecogida_ConLoLeidoDeMas_DeMasEnLaUltimaParadaYEnLaLista()
        {
            var paradas = new List<LineaPickingAlmacenDTO> { Parada("A", 1, "001", 1), Parada("A", 1, "009", 2), Parada("B", 1, "003", 3) };
            var lecturas = new List<LecturaPickingAlmacen> { Leido("A", 2, "Pedro"), Leido("A", 1, "Andre"), Leido("B", 1, "Pedro") };

            RecogidaAlmacenDTO recogida = ServicioPreparacionAlmacen.MontarRecogida(EMPRESA, "PICK", PICKING, "Mesa de packing", paradas, lecturas);

            DeMasRecogidaDTO deMas = recogida.DeMas.Single();
            Assert.AreEqual("A", deMas.Producto);
            Assert.AreEqual(1, deMas.Unidades);
            CollectionAssert.AreEqual(new[] { "Andre", "Pedro" }, deMas.Lectores);
            Assert.AreEqual(0, recogida.Lineas.Single(l => l.Orden == 1).DeMas);
            Assert.AreEqual(1, recogida.Lineas.Single(l => l.Orden == 2).DeMas);
            Assert.AreEqual(0, recogida.Lineas.Single(l => l.Producto == "B").DeMas);
        }

        [TestMethod]
        public void MontarRecogida_SinNadaDeMas_ListaVacia()
        {
            RecogidaAlmacenDTO recogida = ServicioPreparacionAlmacen.MontarRecogida(EMPRESA, "PICK", PICKING, "Mesa de packing",
                new List<LineaPickingAlmacenDTO> { Parada("A", 2) }, new List<LecturaPickingAlmacen> { Leido("A", 2, "Pedro") });

            Assert.AreEqual(0, recogida.DeMas.Count);
        }

        [TestMethod]
        public async Task Terminar_ConLoLeidoDeMas_TerminaYAvisaSinBloquear()
        {
            A.CallTo(() => repositorio.LeerLineasPicking(EMPRESA, PICKING)).Returns(new List<LineaPickingAlmacenDTO> { Parada("A", 2) });
            A.CallTo(() => repositorio.LeerLecturasDelPicking(EMPRESA, PICKING))
                .Returns(new List<LecturaPickingAlmacen> { Leido("A", 2, "Pedro"), Leido("A", 2, "Andre") });
            var salidas = new ServicioSalidas(new IOrigenSalida[] { new OrigenSalidaPicking(repositorio) }, new RepositorioSalidasFalso());
            IPrincipal almacen = new GenericPrincipal(new ClaimsIdentity(new[] { new Claim(ClaimTypes.Name, @"NUEVAVISION\Andre") }, "prueba"),
                new[] { "Almacén" });

            ResultadoTerminarSalida resultado = await salidas.Terminar(EMPRESA, "PICK", PICKING, almacen);

            Assert.AreEqual(EstadoTerminarSalida.Terminada, resultado.Estado, resultado.Mensaje);
            Assert.AreEqual("Hay 2 unidades de más de VIALES A (A) leídas por dos personas (Andre y Pedro): compruebe que se han devuelto a su hueco.",
                resultado.Salida.AvisoDeMas);
            StringAssert.EndsWith(resultado.Salida.Mensaje, resultado.Salida.AvisoDeMas);
            Assert.AreEqual(2, resultado.Salida.DeMas.Single().Unidades);
        }

        [TestMethod]
        public void ConAvisoDeMas_SinNadaDeMas_NoTocaElMensaje()
        {
            var salida = new ResultadoTerminarSalidaDTO { Mensaje = "Picking terminado." };

            ServicioSalidas.ConAvisoDeMas(salida, new List<DeMasRecogidaDTO>());

            Assert.AreEqual("Picking terminado.", salida.Mensaje);
            Assert.IsNull(salida.AvisoDeMas);
        }
    }
}
