using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Threading.Tasks;
using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Controllers;
using NestoAPI.Infraestructure.Agencias;
using NestoAPI.Infraestructure.PedidosVenta;
using NestoAPI.Models;

namespace NestoAPI.Tests.Infrastructure.Agencias
{
    /// <summary>
    /// Circuito de devoluciones, punto 3 (Carlos 02/12/26): cambiar lo decidido mientras la caja no ha llegado y no hay abono hecho.
    /// </summary>
    [TestClass]
    public class CambioDecisionEnvioTests
    {
        private const int ENVIO = 251300;
        private const int NUEVO = 300000;
        private const string USUARIO = @"NUEVAVISION\Aida";

        // ===== Reglas =====

        [DataTestMethod]
        [DataRow("abonar", DecisionesReenvio.ABONAR)]
        [DataRow(" REENVIAR ", DecisionesReenvio.REENVIAR)]
        [DataRow("SinDecidir", DecisionesReenvio.SIN_DECIDIR)]
        [DataRow("EntregadoPorLaAgencia", null)]
        [DataRow(null, null)]
        public void Normalizar(string entrada, string esperada) => Assert.AreEqual(esperada, ReglasCambioDecision.Normalizar(entrada));

        [TestMethod]
        public void PuedeCambiar_LaRegla()
        {
            Assert.IsTrue(ReglasCambioDecision.PuedeCambiar(DecisionesReenvio.ABONAR, false, false, null));
            Assert.IsFalse(ReglasCambioDecision.PuedeCambiar(DecisionesReenvio.ABONAR, true, false, null), "La caja ha vuelto");
            Assert.IsFalse(ReglasCambioDecision.PuedeCambiar(DecisionesReenvio.ABONAR, false, true, null), "Ya abonado");
            Assert.IsTrue(ReglasCambioDecision.PuedeCambiar(DecisionesReenvio.REENVIAR, false, false, Constantes.Agencias.ESTADO_PENDIENTE));
            Assert.IsFalse(ReglasCambioDecision.PuedeCambiar(DecisionesReenvio.REENVIAR, false, false, Constantes.Agencias.ESTADO_EN_CURSO), "Con la etiqueta impresa");
            Assert.IsFalse(ReglasCambioDecision.PuedeCambiar(DecisionesReenvio.REENVIAR, false, false, Constantes.Agencias.ESTADO_TRAMITADO));
            Assert.IsFalse(ReglasCambioDecision.PuedeCambiar(DecisionesReenvio.SIN_DECIDIR, false, false, null), "Sin decidir se decide, no se cambia");
            Assert.IsFalse(ReglasCambioDecision.PuedeCambiar(DecisionesReenvio.ENTREGADO_POR_LA_AGENCIA, false, false, null));
        }

        [TestMethod]
        public void PuedeCambiar_EnLaFilaDeDevueltos_SoloConElScript()
        {
            var d = new EnvioDevueltoDTO { Decision = DecisionesReenvio.ABONAR };
            Assert.IsFalse(d.PuedeCambiarDecision, "Sin el script Issue1552b no se puede borrar la fila");
            d.ConstanciaAbonos = true;
            Assert.IsTrue(d.PuedeCambiarDecision);
            d.AbonoNoProcede = true;
            Assert.IsFalse(d.PuedeCambiarDecision);
        }

        [TestMethod]
        public void TextoHistoria()
        {
            Assert.AreEqual("Cambio de decisión: de volver a enviar a abonar (se anula el reenvío 300000, que no tenía etiqueta). Motivo: El cliente ya no lo quiere",
                ReglasCambioDecision.TextoHistoria(DecisionesReenvio.REENVIAR, DecisionesReenvio.ABONAR, " El cliente ya no lo quiere ", reenvioAnulado: NUEVO));
        }

        // ===== El servicio =====

        private sealed class RepoHaVueltoFalso : IRepositorioEnviosHaVuelto
        {
            public Dictionary<int, RegistroHaVuelto> Filas { get; } = new Dictionary<int, RegistroHaVuelto>();
            public bool TablaDisponible() => true;
            public Task<RegistroHaVuelto> LeerAsync(int envio) => Task.FromResult(Filas.TryGetValue(envio, out RegistroHaVuelto r) ? r : null);
            public Task<Dictionary<int, RegistroHaVuelto>> LeerAsync(IEnumerable<int> envios) => Task.FromResult(new Dictionary<int, RegistroHaVuelto>());
            public Task<bool> MarcarAsync(RegistroHaVuelto registro, string observacionesHistoria) => Task.FromResult(true);
        }

        private sealed class DatosFalsos : IDatosCambioDecision
        {
            public AbonosEnvioTests.RepoDecisionesFalso Decisiones { get; } = new AbonosEnvioTests.RepoDecisionesFalso();
            public AbonosEnvioTests.RepoAbonosFalso RepoAbonos { get; } = new AbonosEnvioTests.RepoAbonosFalso();
            public RepoHaVueltoFalso Vueltas { get; } = new RepoHaVueltoFalso();
            public Dictionary<int, EnviosAgencia> Envios => Decisiones.Envios;
            public List<string> Historia { get; } = new List<string>();

            public DatosFalsos()
            {
                Envios[ENVIO] = new EnviosAgencia { Numero = ENVIO, Pedido = 925137, Estado = Constantes.Agencias.ESTADO_INCIDENTADO };
            }

            public IRepositorioReenviosEnvio Reenvios => Decisiones;
            public IRepositorioEnviosHaVuelto HaVuelto => Vueltas;
            public IRepositorioAbonosEnvio Abonos => RepoAbonos;
            public Task<EnviosAgencia> LeerEnvioAsync(int numero) => Task.FromResult(Envios.TryGetValue(numero, out EnviosAgencia e) ? e : null);
            public Task<short?> LeerEstadoAsync(int envio) => Task.FromResult(Envios.TryGetValue(envio, out EnviosAgencia e) ? e.Estado : (short?)null);
            public Task AnotarHistoriaAsync(int envio, string campo, string valorAnterior, string observaciones, string usuario)
            {
                Historia.Add($"{campo}|{valorAnterior}|{observaciones}");
                return Task.CompletedTask;
            }
        }

        private static (ServicioCambioDecisionEnvio Servicio, DatosFalsos Datos, IServicioReenviosEnvio Reenvios) Montar(string decision = null, short estadoNuevo = -1)
        {
            var datos = new DatosFalsos();
            if (decision == DecisionesReenvio.REENVIAR)
            {
                datos.Decisiones.Filas[ENVIO] = new RegistroReenvioEnvio { EnvioOrigen = ENVIO, Decision = decision, EnvioNuevo = NUEVO, IncluirPortes = true, Usuario = "Jesus" };
                datos.Envios[NUEVO] = new EnviosAgencia { Numero = NUEVO, Estado = estadoNuevo };
            }
            else if (decision != null)
            {
                datos.Decisiones.Filas[ENVIO] = new RegistroReenvioEnvio { EnvioOrigen = ENVIO, Decision = decision, Usuario = "Jesus" };
            }
            var reenvios = A.Fake<IServicioReenviosEnvio>();
            A.CallTo(() => reenvios.ReenviarSustituyendoAsync(A<int>._, A<ReenviarEnvioDTO>._, A<string>._, A<string>._))
                .Returns(Task.FromResult(ResultadoReenvio.Correcto(new DecisionReenvioDTO { EnvioOrigen = ENVIO, Decision = DecisionesReenvio.REENVIAR, EnvioNuevo = 300001 })));
            A.CallTo(() => reenvios.ReenviarAsync(A<int>._, A<ReenviarEnvioDTO>._, A<string>._))
                .Returns(Task.FromResult(ResultadoReenvio.Correcto(new DecisionReenvioDTO { EnvioOrigen = ENVIO, Decision = DecisionesReenvio.REENVIAR, EnvioNuevo = 300002 })));
            A.CallTo(() => reenvios.AbonarAsync(A<int>._, A<string>._))
                .Returns(Task.FromResult(ResultadoReenvio.Correcto(new DecisionReenvioDTO { EnvioOrigen = ENVIO, Decision = DecisionesReenvio.ABONAR })));
            return (new ServicioCambioDecisionEnvio(datos, reenvios), datos, reenvios);
        }

        private static CambiarDecisionEnvioDTO Peticion(string decision, string motivo = "El cliente ha llamado") => new CambiarDecisionEnvioDTO { Decision = decision, Motivo = motivo };

        [TestMethod]
        public async Task SinMotivo_O_DecisionRara_400()
        {
            var (servicio, _, _) = Montar(DecisionesReenvio.ABONAR);
            Assert.AreEqual(TipoResultadoCircuito.Invalido, (await servicio.CambiarAsync(ENVIO, Peticion("Reenviar", " "), USUARIO)).Tipo);
            Assert.AreEqual(TipoResultadoCircuito.Invalido, (await servicio.CambiarAsync(ENVIO, Peticion("Tirar"), USUARIO)).Tipo);
            Assert.AreEqual(TipoResultadoCircuito.Invalido, (await servicio.CambiarAsync(ENVIO, null, USUARIO)).Tipo);
        }

        [TestMethod]
        public async Task SinScript_503()
        {
            var (servicio, datos, _) = Montar(DecisionesReenvio.ABONAR);
            datos.RepoAbonos.Tabla = false;
            ResultadoCircuito<CambioDecisionEnvioDTO> r = await servicio.CambiarAsync(ENVIO, Peticion("Reenviar"), USUARIO);
            Assert.AreEqual(TipoResultadoCircuito.SinScript, r.Tipo);
        }

        [TestMethod]
        public async Task DeReenviarAAbonar_AnulaElReenvioPendiente_YDejaRastro()
        {
            var (servicio, datos, _) = Montar(DecisionesReenvio.REENVIAR, Constantes.Agencias.ESTADO_PENDIENTE);

            ResultadoCircuito<CambioDecisionEnvioDTO> r = await servicio.CambiarAsync(ENVIO, Peticion("Abonar", "Ya no lo quiere"), USUARIO);

            Assert.AreEqual(TipoResultadoCircuito.Correcto, r.Tipo, r.Mensaje);
            Assert.AreEqual(DecisionesReenvio.REENVIAR, r.Contenido.DecisionAnterior);
            Assert.AreEqual(DecisionesReenvio.ABONAR, r.Contenido.Decision);
            Assert.AreEqual(NUEVO, r.Contenido.EnvioAnulado);
            Assert.IsNull(r.Contenido.EnvioNuevo);
            CollectionAssert.Contains(datos.Decisiones.EnviosBorrados, NUEVO);
            RegistroReenvioEnvio fila = datos.Decisiones.Filas[ENVIO];
            Assert.AreEqual(DecisionesReenvio.ABONAR, fila.Decision);
            Assert.AreEqual(NUEVO, fila.EnvioAnulado);
            Assert.AreEqual(USUARIO, fila.Usuario, "Quien decide ahora");
            StringAssert.Contains(datos.Decisiones.Historia.Single().Observaciones, "de volver a enviar a abonar (se anula el reenvío 300000");
            StringAssert.Contains(datos.Decisiones.Historia.Single().Observaciones, "Motivo: Ya no lo quiere (NUEVAVISION\\Aida)");
            Assert.IsTrue(r.Contenido.Avisos.Any(a => a.Contains("línea de portes")));
            StringAssert.Contains(r.Contenido.Mensaje, "Se ha anulado el reenvío 300000");
        }

        [TestMethod]
        public async Task DeReenviarASinDecidir_BorraLaFila()
        {
            var (servicio, datos, _) = Montar(DecisionesReenvio.REENVIAR, Constantes.Agencias.ESTADO_PENDIENTE);

            ResultadoCircuito<CambioDecisionEnvioDTO> r = await servicio.CambiarAsync(ENVIO, Peticion("SinDecidir"), USUARIO);

            Assert.AreEqual(TipoResultadoCircuito.Correcto, r.Tipo);
            Assert.IsFalse(datos.Decisiones.Filas.ContainsKey(ENVIO));
            CollectionAssert.Contains(datos.Decisiones.EnviosBorrados, NUEVO);
        }

        [DataTestMethod]
        [DataRow((short)0, DisplayName = "En curso: la etiqueta ya está impresa")]
        [DataRow((short)1, DisplayName = "Tramitado")]
        public async Task DeReenviar_ConEtiqueta_409SinTocarNada(short estado)
        {
            var (servicio, datos, _) = Montar(DecisionesReenvio.REENVIAR, estado);

            ResultadoCircuito<CambioDecisionEnvioDTO> r = await servicio.CambiarAsync(ENVIO, Peticion("Abonar"), USUARIO);

            Assert.AreEqual(TipoResultadoCircuito.Conflicto, r.Tipo);
            Assert.AreEqual(CodigosCircuitoDevoluciones.REENVIO_CON_ETIQUETA, r.Codigo);
            StringAssert.Contains(r.Mensaje, "Avise a Logística");
            Assert.AreEqual(DecisionesReenvio.REENVIAR, datos.Decisiones.Filas[ENVIO].Decision);
            Assert.AreEqual(0, datos.Decisiones.EnviosBorrados.Count);
        }

        [TestMethod]
        public async Task DeAbonarAReenviar_PorElReenviarDeSiempreSustituyendo()
        {
            var (servicio, datos, reenvios) = Montar(DecisionesReenvio.ABONAR);
            CambiarDecisionEnvioDTO peticion = Peticion("Reenviar");
            peticion.Direccion = "Calle Nueva 2";
            peticion.IncluirPortes = true;

            ResultadoCircuito<CambioDecisionEnvioDTO> r = await servicio.CambiarAsync(ENVIO, peticion, USUARIO);

            Assert.AreEqual(TipoResultadoCircuito.Correcto, r.Tipo);
            Assert.AreEqual(300001, r.Contenido.EnvioNuevo);
            A.CallTo(() => reenvios.ReenviarSustituyendoAsync(ENVIO, A<ReenviarEnvioDTO>.That.Matches(p => p.Direccion == "Calle Nueva 2" && p.IncluirPortes),
                USUARIO, DecisionesReenvio.ABONAR)).MustHaveHappenedOnceExactly();
            StringAssert.StartsWith(datos.Historia.Single(), "Decision|Abonar|Cambio de decisión: de abonar a volver a enviar (reenvío 300001 en Pendientes)");
        }

        [TestMethod]
        public async Task DeAbonarASinDecidir_QuitaLaFila()
        {
            var (servicio, datos, _) = Montar(DecisionesReenvio.ABONAR);

            ResultadoCircuito<CambioDecisionEnvioDTO> r = await servicio.CambiarAsync(ENVIO, Peticion("sindecidir"), USUARIO);

            Assert.AreEqual(TipoResultadoCircuito.Correcto, r.Tipo);
            Assert.IsFalse(datos.Decisiones.Filas.ContainsKey(ENVIO));
            Assert.AreEqual("Decision", datos.Decisiones.Historia.Single().Campo);
        }

        [TestMethod]
        public async Task CajaYaHaVuelto_409()
        {
            var (servicio, datos, reenvios) = Montar(DecisionesReenvio.ABONAR);
            datos.Vueltas.Filas[ENVIO] = new RegistroHaVuelto { Envio = ENVIO };

            ResultadoCircuito<CambioDecisionEnvioDTO> r = await servicio.CambiarAsync(ENVIO, Peticion("Reenviar"), USUARIO);

            Assert.AreEqual(CodigosCircuitoDevoluciones.CAJA_YA_HA_VUELTO, r.Codigo);
            A.CallTo(() => reenvios.ReenviarSustituyendoAsync(A<int>._, A<ReenviarEnvioDTO>._, A<string>._, A<string>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task AbonoHecho_409()
        {
            var (servicio, datos, _) = Montar(DecisionesReenvio.ABONAR);
            datos.RepoAbonos.Filas.Add(new RegistroAbonoEnvio { Envio = ENVIO, Tipo = TiposAbonoEnvio.MANUAL, FacturaAbono = "RV26/1" });

            ResultadoCircuito<CambioDecisionEnvioDTO> r = await servicio.CambiarAsync(ENVIO, Peticion("Reenviar"), USUARIO);

            Assert.AreEqual(CodigosCircuitoDevoluciones.ABONO_HECHO, r.Codigo);
        }

        [TestMethod]
        public async Task EntregadoPorLaAgencia_409_YLaMismaDecision_SinCambios()
        {
            var (servicio, _, _) = Montar(DecisionesReenvio.ENTREGADO_POR_LA_AGENCIA);
            Assert.AreEqual(CodigosCircuitoDevoluciones.DECISION_FINAL, (await servicio.CambiarAsync(ENVIO, Peticion("Abonar"), USUARIO)).Codigo);

            var (otro, _, reenvios) = Montar(DecisionesReenvio.ABONAR);
            ResultadoCircuito<CambioDecisionEnvioDTO> igual = await otro.CambiarAsync(ENVIO, Peticion("Abonar"), USUARIO);
            Assert.AreEqual(TipoResultadoCircuito.Correcto, igual.Tipo);
            Assert.IsTrue(igual.Contenido.SinCambios);
            A.CallTo(() => reenvios.AbonarAsync(A<int>._, A<string>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task SinDecidir_SeDecidePorLosCaminosDeSiempre_AunqueLaCajaHayaVuelto()
        {
            var (servicio, datos, reenvios) = Montar();
            datos.Vueltas.Filas[ENVIO] = new RegistroHaVuelto { Envio = ENVIO };

            ResultadoCircuito<CambioDecisionEnvioDTO> abonar = await servicio.CambiarAsync(ENVIO, Peticion("Abonar"), USUARIO);
            Assert.AreEqual(TipoResultadoCircuito.Correcto, abonar.Tipo);
            A.CallTo(() => reenvios.AbonarAsync(ENVIO, USUARIO)).MustHaveHappenedOnceExactly();
            StringAssert.StartsWith(datos.Historia.Single(), "Decision|SinDecidir|Cambio de decisión: de sin decidir a abonar");

            ResultadoCircuito<CambioDecisionEnvioDTO> reenviar = await servicio.CambiarAsync(ENVIO, Peticion("Reenviar"), USUARIO);
            Assert.AreEqual(300002, reenviar.Contenido.EnvioNuevo);
        }

        // ===== Controlador =====

        [TestMethod]
        public async Task Controlador_SinPermiso403_ConPermisoLlamaAlServicio()
        {
            var servicio = A.Fake<IServicioCambioDecisionEnvio>();
            A.CallTo(() => servicio.CambiarAsync(ENVIO, A<CambiarDecisionEnvioDTO>._, A<string>._))
                .Returns(Task.FromResult(ResultadoCircuito<CambioDecisionEnvioDTO>.Correcto(new CambioDecisionEnvioDTO { Envio = ENVIO })));
            Func<int, Task<ComercialesPedido>> comerciales = id => Task.FromResult(new ComercialesPedido { UsuarioPedido = "Pilar" });

            var ajeno = new EnviosAgenciasController(A.Fake<NVEntities>())
            {
                ServicioCambioDecision = servicio,
                ComercialesDelEnvio = comerciales,
                User = AbonosEnvioTests.Usuario("Otro", null)
            };
            Assert.AreEqual(HttpStatusCode.Forbidden, AbonosEnvioTests.Estado(await ajeno.CambiarDecision(ENVIO, Peticion("Abonar"))));

            var quienLoHizo = new EnviosAgenciasController(A.Fake<NVEntities>())
            {
                ServicioCambioDecision = servicio,
                ComercialesDelEnvio = comerciales,
                User = AbonosEnvioTests.Usuario(@"NUEVAVISION\Pilar", null)
            };
            Assert.AreEqual(HttpStatusCode.OK, AbonosEnvioTests.Estado(await quienLoHizo.CambiarDecision(ENVIO, Peticion("Abonar"))));
            A.CallTo(() => servicio.CambiarAsync(ENVIO, A<CambiarDecisionEnvioDTO>._, A<string>._)).MustHaveHappenedOnceExactly();
        }
    }
}
