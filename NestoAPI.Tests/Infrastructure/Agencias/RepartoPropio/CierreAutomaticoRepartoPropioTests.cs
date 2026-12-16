using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Controllers;
using NestoAPI.Infraestructure.Agencias;
using NestoAPI.Infraestructure.Agencias.RepartoPropio;
using NestoAPI.Models;
using NestoAPI.Models.PedidosVenta;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Web.Http;
using System.Web.Http.Results;

namespace NestoAPI.Tests.Infrastructure.Agencias.RepartoPropio
{
    /// <summary>
    /// Sugerencia 1701, corte 2 (Carlos 16/12/26: «Mientras no se nos despiste ningún bulto, y tengamos todos localizados y con trazabilidad
    /// completa»): el incidentado de la 14 pasa a Devuelto solo al apuntar su abono o al tramitar el envío que lo sustituye, SIEMPRE con todos
    /// sus bultos de vuelta en el almacén; si falta alguno, no se cierra y se dice cuál; y se cierra al descargarse el último.
    /// </summary>
    [TestClass]
    public class CierreAutomaticoRepartoPropioTests
    {
        private static readonly DateTime HOY = new DateTime(2026, 12, 16);
        private const string MIGUEL = @"NUEVAVISION\Miguel";
        private const int VIEJO = 251500;
        private const int NUEVO = 252100;
        private const int PEDIDO = 931000;

        /// <summary>Los datos en memoria: el viejo, el nuevo, sus pickings y decisiones; cuenta bloqueos y guardados.</summary>
        public class DatosDePrueba : IDatosCierreAutomaticoReparto
        {
            public Dictionary<int, EnviosAgencia> Envios { get; } = new Dictionary<int, EnviosAgencia>();
            public Dictionary<int, List<int>> Pickings { get; } = new Dictionary<int, List<int>>();
            public Dictionary<int, RegistroReenvioEnvio> Reenvios { get; } = new Dictionary<int, RegistroReenvioEnvio>();
            public string Interruptor { get; set; }
            public bool InterruptorIlegible { get; set; }
            public string TipoNotaPedido { get; set; }
            public List<MovimientoBultoReparto> Historia { get; } = new List<MovimientoBultoReparto>();
            public List<CargaBultoReparto> Cargas { get; } = new List<CargaBultoReparto>();
            public bool Ilegible { get; set; }
            public bool SinBloqueo { get; set; }
            public DecisionDevueltoCierre Decision { get; set; }
            public int Bloqueos { get; private set; }
            public int Guardados { get; private set; }
            public List<EnvioHistoria> HistoriaGuardada { get; } = new List<EnvioHistoria>();
            public List<(int Viejo, int Nuevo)> Sustituciones { get; } = new List<(int, int)>();
            public List<int> HaVuelto { get; } = new List<int>();

            public async Task<T> EnBloqueo<T>(int envio, Func<Task<T>> trabajo)
            {
                if (SinBloqueo)
                {
                    throw new TimeoutException("bloqueo");
                }
                Bloqueos++;
                return await trabajo();
            }

            public Task<short?> LeerEstado(int envio) => Task.FromResult(Envios.TryGetValue(envio, out EnviosAgencia e) ? e.Estado : (short?)null);
            public Task<string> TipoNota(int pedido) => Task.FromResult(TipoNotaPedido);

            public Task<LecturaBultosCierre> LeerBultos(EnviosAgencia envio)
            {
                if (Ilegible)
                {
                    throw new InvalidOperationException("Tiempo de espera agotado");
                }
                return Task.FromResult(new LecturaBultosCierre { Historia = Historia.ToList(), Cargas = Cargas.ToList() });
            }

            public Task<DecisionDevueltoCierre> LeerDecision(int envio) => Task.FromResult(Decision);

            public Task Guardar(EnviosAgencia envio, IReadOnlyList<EnvioHistoria> historia)
            {
                Guardados++;
                HistoriaGuardada.AddRange(historia);
                return Task.CompletedTask;
            }

            public Task<string> LeerInterruptor()
                => InterruptorIlegible ? throw new InvalidOperationException("sin BD") : Task.FromResult(Interruptor);

            public Task<EnviosAgencia> LeerEnvio(int numero) => Task.FromResult(Envios.TryGetValue(numero, out EnviosAgencia e) ? e : null);

            public Task<List<EnviosAgencia>> IncidentadosAnteriores(string empresa, int pedido, int antesDe)
                => Task.FromResult(Envios.Values.Where(e => e.Pedido == pedido && e.Agencia == Constantes.Agencias.AGENCIA_REPARTO_PROPIO
                    && e.Estado == Constantes.Agencias.ESTADO_INCIDENTADO && e.Numero < antesDe).OrderBy(e => e.Numero).ToList());

            public Task<List<EnviosAgencia>> EnviosPosterioresSalidos(string empresa, int pedido, int despuesDe)
                => Task.FromResult(Envios.Values.Where(e => e.Pedido == pedido && e.Numero > despuesDe && e.Estado >= Constantes.Agencias.ESTADO_TRAMITADO
                    && e.Estado != Constantes.Agencias.ESTADO_DEVUELTO).OrderBy(e => e.Numero).ToList());

            public Task<RegistroReenvioEnvio> LeerReenvio(int envioOrigen) => Task.FromResult(Reenvios.TryGetValue(envioOrigen, out RegistroReenvioEnvio r) ? r : null);

            public Task<Dictionary<int, List<int>>> LeerPickings(IEnumerable<int> envios)
                => Task.FromResult(envios.Where(Pickings.ContainsKey).ToDictionary(e => e, e => Pickings[e]));

            public Task ApuntarSustitucion(int viejo, int nuevo, string usuario, string observaciones)
            {
                Sustituciones.Add((viejo, nuevo));
                return Task.CompletedTask;
            }

            public Task<bool> MarcarHaVuelto(int envio, string codigo, string usuario)
            {
                HaVuelto.Add(envio);
                return Task.FromResult(true);
            }
        }

        private static EnviosAgencia Envio(int numero, short estado, int agencia = Constantes.Agencias.AGENCIA_REPARTO_PROPIO, short bultos = 1)
            => new EnviosAgencia
            {
                Numero = numero, Empresa = "1  ", Pedido = PEDIDO, Agencia = agencia, Estado = estado, DetalleEstado = "Ausente", Bultos = bultos,
                Fecha = HOY.AddDays(-5)
            };

        private static int id;

        private static MovimientoBultoReparto Mov(int envio, int bulto, string tipo, DateTime cuando)
            => new MovimientoBultoReparto
            {
                Id = ++id, Codigo = CodigoBultoFurgoneta.CodigoRp(envio, bulto), TipoCodigo = CodigoBultoFurgoneta.RP, EnvioId = envio, Bulto = bulto,
                Tipo = tipo, Usuario = MIGUEL, FechaHora = cuando, FechaRegistro = cuando
            };

        private static IEnumerable<MovimientoBultoReparto> IdaYVuelta(int envio, int bulto)
            => new[] { Mov(envio, bulto, TiposMovimientoBulto.CARGADO, HOY.AddDays(-3).AddHours(9)), Mov(envio, bulto, TiposMovimientoBulto.DESCARGADO, HOY.AddDays(-3).AddHours(18)) };

        private static DecisionDevueltoCierre AbonoHecho() => new DecisionDevueltoCierre { Decision = DecisionesReenvio.ABONAR, ConstanciaAbonos = true, AbonoResuelto = true };

        /// <summary>El viejo incidentado de 2 bultos, los dos de vuelta, con el abono hecho.</summary>
        private static DatosDePrueba AbonadoConSusBultos()
        {
            var datos = new DatosDePrueba { Decision = AbonoHecho() };
            datos.Envios[VIEJO] = Envio(VIEJO, Constantes.Agencias.ESTADO_INCIDENTADO, bultos: 2);
            datos.Historia.AddRange(IdaYVuelta(VIEJO, 1));
            datos.Historia.AddRange(IdaYVuelta(VIEJO, 2));
            return datos;
        }

        /// <summary>El viejo incidentado con su bulto de vuelta y el nuevo del mismo pedido ya tramitado, los dos con el picking 100500.</summary>
        private static DatosDePrueba NuevoQueLoSustituye()
        {
            var datos = new DatosDePrueba();
            datos.Envios[VIEJO] = Envio(VIEJO, Constantes.Agencias.ESTADO_INCIDENTADO);
            datos.Envios[NUEVO] = Envio(NUEVO, Constantes.Agencias.ESTADO_TRAMITADO);
            datos.Pickings[VIEJO] = new List<int> { 100500 };
            datos.Pickings[NUEVO] = new List<int> { 100500 };
            datos.Historia.AddRange(IdaYVuelta(VIEJO, 1));
            return datos;
        }

        private static ServicioCierreAutomaticoRepartoPropio Servicio(DatosDePrueba datos, List<Exception> errores = null)
            => new ServicioCierreAutomaticoRepartoPropio(datos, ex => errores?.Add(ex), () => HOY.AddHours(12));

        // ================================================================ la regla

        [TestMethod]
        [DataRow(null, true)]
        [DataRow("", true)]
        [DataRow("1", true)]
        [DataRow("0", false)]
        [DataRow("Apagado", false)]
        public void Interruptor_SinFilaEncendido_CeroLoApaga(string valor, bool encendido)
        {
            Assert.AreEqual(encendido, ReglaCierreAutomaticoRepartoPropio.Encendido(valor));
        }

        [TestMethod]
        public void AplicaPorAbono_SoloConAbonarYElAbonoConstando()
        {
            Assert.IsTrue(ReglaCierreAutomaticoRepartoPropio.AplicaPorAbono(AbonoHecho()));
            Assert.IsFalse(ReglaCierreAutomaticoRepartoPropio.AplicaPorAbono(new DecisionDevueltoCierre { Decision = DecisionesReenvio.ABONAR, ConstanciaAbonos = true }));
            Assert.IsFalse(ReglaCierreAutomaticoRepartoPropio.AplicaPorAbono(new DecisionDevueltoCierre { Decision = DecisionesReenvio.REENVIAR, ConstanciaAbonos = true, AbonoResuelto = true }));
            Assert.IsFalse(ReglaCierreAutomaticoRepartoPropio.AplicaPorAbono(new DecisionDevueltoCierre { Decision = DecisionesReenvio.ABONAR, AbonoResuelto = true }));
            Assert.IsFalse(ReglaCierreAutomaticoRepartoPropio.AplicaPorAbono(null));
        }

        private static (SustitucionEnvio Tipo, string Motivo) Sustituye(RegistroReenvioEnvio decision, IEnumerable<int> pv, IEnumerable<int> pn,
            EnviosAgencia viejo = null, EnviosAgencia nuevo = null)
            => ReglaCierreAutomaticoRepartoPropio.Sustituye(viejo ?? Envio(VIEJO, Constantes.Agencias.ESTADO_INCIDENTADO),
                nuevo ?? Envio(NUEVO, Constantes.Agencias.ESTADO_TRAMITADO, agencia: 1), decision, pv, pn);

        [TestMethod]
        public void Sustituye_MismosPickings_Si()
        {
            Assert.AreEqual(SustitucionEnvio.Sustituye, Sustituye(null, new[] { 100500, 100501 }, new[] { 100501, 100500 }).Tipo);
        }

        [TestMethod]
        public void Sustituye_ElNuevoLlevaOtroPickingMas_NoSeSabe()
        {
            // Los pickings del envío nuevo son los de TODAS las líneas en albarán: con uno más, puede ser otra mercancía del pedido
            (SustitucionEnvio tipo, string motivo) = Sustituye(null, new[] { 100500 }, new[] { 100500, 100777 });
            Assert.AreEqual(SustitucionEnvio.NoSeSabe, tipo);
            StringAssert.Contains(motivo, "100777");
        }

        [TestMethod]
        public void Sustituye_ElNuevoSoloLlevaUnaParte_NoSeSabe()
        {
            Assert.AreEqual(SustitucionEnvio.NoSeSabe, Sustituye(null, new[] { 100500, 100501 }, new[] { 100500 }).Tipo);
        }

        [TestMethod]
        public void Sustituye_OtroPicking_NoSeSabe()
        {
            Assert.AreEqual(SustitucionEnvio.NoSeSabe, Sustituye(null, new[] { 100500 }, new[] { 100777 }).Tipo);
        }

        [TestMethod]
        public void Sustituye_SinDatoDePickings_NoSeSabe()
        {
            Assert.AreEqual(SustitucionEnvio.NoSeSabe, Sustituye(null, null, new[] { 100500 }).Tipo);
            Assert.AreEqual(SustitucionEnvio.NoSeSabe, Sustituye(null, new[] { 100500 }, new int[0]).Tipo);
            // El 0 (retorno sin mercancía) no es un picking
            Assert.AreEqual(SustitucionEnvio.NoSeSabe, Sustituye(null, new[] { ReglasPickingsEnvio.SIN_MERCANCIA }, new[] { ReglasPickingsEnvio.SIN_MERCANCIA }).Tipo);
        }

        [TestMethod]
        public void Sustituye_EsSuReenvio_SiSinMirarPickings()
        {
            var reenvio = new RegistroReenvioEnvio { EnvioOrigen = VIEJO, Decision = DecisionesReenvio.REENVIAR, EnvioNuevo = NUEVO };
            Assert.AreEqual(SustitucionEnvio.Sustituye, Sustituye(reenvio, null, null).Tipo);
        }

        [TestMethod]
        public void Sustituye_YaTieneOtroReenvio_NoAplica()
        {
            var reenvio = new RegistroReenvioEnvio { EnvioOrigen = VIEJO, Decision = DecisionesReenvio.REENVIAR, EnvioNuevo = 252000 };
            Assert.AreEqual(SustitucionEnvio.NoAplica, Sustituye(reenvio, new[] { 1 }, new[] { 1 }).Tipo);
        }

        [TestMethod]
        public void Sustituye_ConAbonar_LoCierraElAbono()
        {
            var abonar = new RegistroReenvioEnvio { EnvioOrigen = VIEJO, Decision = DecisionesReenvio.ABONAR };
            Assert.AreEqual(SustitucionEnvio.Abonar, Sustituye(abonar, new[] { 1 }, new[] { 1 }).Tipo);
        }

        [TestMethod]
        public void Sustituye_OtroPedidoOAnteriorOOtraAgencia_NoAplica()
        {
            EnviosAgencia otroPedido = Envio(NUEVO, Constantes.Agencias.ESTADO_TRAMITADO);
            otroPedido.Pedido = PEDIDO + 1;
            Assert.AreEqual(SustitucionEnvio.NoAplica, Sustituye(null, new[] { 1 }, new[] { 1 }, nuevo: otroPedido).Tipo);
            Assert.AreEqual(SustitucionEnvio.NoAplica, Sustituye(null, new[] { 1 }, new[] { 1 }, nuevo: Envio(VIEJO - 1, Constantes.Agencias.ESTADO_TRAMITADO)).Tipo);
            Assert.AreEqual(SustitucionEnvio.NoAplica, Sustituye(null, new[] { 1 }, new[] { 1 }, viejo: Envio(VIEJO, Constantes.Agencias.ESTADO_INCIDENTADO, agencia: 1)).Tipo);
            Assert.AreEqual(SustitucionEnvio.NoAplica, Sustituye(null, new[] { 1 }, new[] { 1 }, viejo: Envio(VIEJO, Constantes.Agencias.ESTADO_TRAMITADO)).Tipo);
        }

        [TestMethod]
        public void EnviosDeCodigos_SoloLosRp()
        {
            CollectionAssert.AreEqual(new List<int> { 251500, 251600 },
                ServicioCierreAutomaticoRepartoPropio.EnviosDeCodigos(new[] { "RP251600-1", "RP251500-2", "RP251500-1", "NR931000-1", "R1234-1", "basura", null }));
        }

        [TestMethod]
        public void AnadirAlMensaje_AlFinalYSinNulos()
        {
            Assert.AreEqual("Hecho. Otro.", ReglaCierreAutomaticoRepartoPropio.AnadirAlMensaje("Hecho.", new[] { null, new ResultadoCierreAutomaticoRepartoDTO { Mensaje = "Otro." } }));
            Assert.AreEqual("Hecho.", ReglaCierreAutomaticoRepartoPropio.AnadirAlMensaje("Hecho.", null));
        }

        // ================================================================ mejora 1: el abono

        [TestMethod]
        public async Task Abono_ConTodosLosBultosEnElAlmacen_PasaADevueltoConTrazabilidad()
        {
            DatosDePrueba datos = AbonadoConSusBultos();

            ResultadoCierreAutomaticoRepartoDTO r = await Servicio(datos).TrasAbono(VIEJO, "aida");

            Assert.IsTrue(r.Cerrado);
            Assert.AreEqual(Constantes.Agencias.ESTADO_DEVUELTO, r.Estado);
            Assert.AreEqual(MotivosCierreAutomatico.ABONO, r.Motivo);
            Assert.AreEqual(Constantes.Agencias.ESTADO_DEVUELTO, datos.Envios[VIEJO].Estado);
            Assert.AreEqual(ReglaCierreAutomaticoRepartoPropio.DETALLE_DEVUELTO, datos.Envios[VIEJO].DetalleEstado);
            Assert.AreEqual(1, datos.Guardados);
            StringAssert.Contains(r.Mensaje, "pasa a devuelto");
            EnvioHistoria bultos = datos.HistoriaGuardada.Single(h => h.Campo == ReglaCierreAManoRepartoPropio.CAMPO_HISTORIA);
            StringAssert.Contains(bultos.Observaciones, "RP251500-1: descargado en el almacén por Miguel");
            StringAssert.Contains(bultos.Observaciones, "RP251500-2");
            Assert.AreEqual("3", datos.HistoriaGuardada.Single(h => h.Campo == "Estado").ValorAnterior);
            Assert.AreEqual("Ausente", datos.HistoriaGuardada.Single(h => h.Campo == "DetalleEstado").ValorAnterior);
            Assert.IsTrue(datos.HistoriaGuardada.All(h => h.Usuario == "aida"));
            CollectionAssert.Contains(datos.HaVuelto, VIEJO);
            Assert.IsTrue(datos.HistoriaGuardada.Any(h => h.Campo == ReglasHaVuelto.CAMPO_HISTORIA));
        }

        [TestMethod]
        public async Task Abono_FaltaUnBulto_NoSeCierraYDiceCual()
        {
            var datos = new DatosDePrueba { Decision = AbonoHecho() };
            datos.Envios[VIEJO] = Envio(VIEJO, Constantes.Agencias.ESTADO_INCIDENTADO, bultos: 2);
            datos.Historia.AddRange(IdaYVuelta(VIEJO, 1));

            ResultadoCierreAutomaticoRepartoDTO r = await Servicio(datos).TrasAbono(VIEJO, "aida");

            Assert.IsFalse(r.Cerrado);
            Assert.AreEqual(ReglaCierreAManoRepartoPropio.CODIGO_BULTOS_SIN_LOCALIZAR, r.Codigo);
            Assert.AreEqual("RP251500-2", r.Bultos.Single().Codigo);
            StringAssert.Contains(r.Mensaje, "RP251500-2");
            StringAssert.Contains(r.Mensaje, "sigue incidentado");
            Assert.AreEqual(Constantes.Agencias.ESTADO_INCIDENTADO, datos.Envios[VIEJO].Estado);
            Assert.AreEqual(0, datos.Guardados);
        }

        [TestMethod]
        public async Task Abono_UnBultoEnLaFurgoneta_NoSeCierra()
        {
            var datos = new DatosDePrueba { Decision = AbonoHecho() };
            datos.Envios[VIEJO] = Envio(VIEJO, Constantes.Agencias.ESTADO_INCIDENTADO);
            datos.Historia.Add(Mov(VIEJO, 1, TiposMovimientoBulto.CARGADO, HOY.AddHours(9)));

            ResultadoCierreAutomaticoRepartoDTO r = await Servicio(datos).TrasAbono(VIEJO, "aida");

            Assert.IsFalse(r.Cerrado);
            Assert.AreEqual(CandadoFurgonetaEnvio.CODIGO_EN_FURGONETA, r.Codigo);
            StringAssert.Contains(r.Mensaje, "Miguel");
            Assert.AreEqual(0, datos.Guardados);
        }

        [TestMethod]
        public async Task Abono_NoSePuedenLeerLosBultos_NoSeCierra()
        {
            DatosDePrueba datos = AbonadoConSusBultos();
            datos.Ilegible = true;
            var errores = new List<Exception>();

            ResultadoCierreAutomaticoRepartoDTO r = await Servicio(datos, errores).TrasAbono(VIEJO, "aida");

            Assert.IsFalse(r.Cerrado);
            Assert.AreEqual(ReglaCierreAManoRepartoPropio.CODIGO_BULTOS_SIN_COMPROBAR, r.Codigo);
            Assert.AreEqual(0, datos.Guardados);
            Assert.AreEqual(1, errores.Count);
        }

        [TestMethod]
        public async Task Abono_SinAbonoHechoOSinAbonarOYaNoIncidentado_NoAplica()
        {
            DatosDePrueba datos = AbonadoConSusBultos();
            datos.Decision = new DecisionDevueltoCierre { Decision = DecisionesReenvio.ABONAR, ConstanciaAbonos = true };
            Assert.IsNull(await Servicio(datos).TrasAbono(VIEJO, "aida"));

            datos.Decision = new DecisionDevueltoCierre { Decision = DecisionesReenvio.REENVIAR, ConstanciaAbonos = true, AbonoResuelto = true };
            Assert.IsNull(await Servicio(datos).TrasAbono(VIEJO, "aida"));

            datos.Decision = AbonoHecho();
            datos.Envios[VIEJO].Estado = Constantes.Agencias.ESTADO_CERRADO_A_MANO;
            Assert.IsNull(await Servicio(datos).TrasAbono(VIEJO, "aida"));
            Assert.AreEqual(0, datos.Guardados);
        }

        [TestMethod]
        public async Task Abono_DeOtraAgencia_NoAplica()
        {
            DatosDePrueba datos = AbonadoConSusBultos();
            datos.Envios[VIEJO].Agencia = 1;

            Assert.IsNull(await Servicio(datos).TrasAbono(VIEJO, "aida"));
            Assert.AreEqual(0, datos.Guardados);
        }

        [TestMethod]
        public async Task Abono_NotaDeRecogida_NoAplica()
        {
            DatosDePrueba datos = AbonadoConSusBultos();
            datos.TipoNotaPedido = TiposNotaEntrega.RECOGIDA;

            Assert.IsNull(await Servicio(datos).TrasAbono(VIEJO, "aida"));
            Assert.AreEqual(0, datos.Guardados);
        }

        [TestMethod]
        public async Task Abono_Apagado_NiSeMira()
        {
            DatosDePrueba datos = AbonadoConSusBultos();
            datos.Interruptor = "0";

            Assert.IsNull(await Servicio(datos).TrasAbono(VIEJO, "aida"));
            Assert.AreEqual(0, datos.Bloqueos);
        }

        [TestMethod]
        public async Task Abono_InterruptorIlegible_NoSeCierraNada()
        {
            DatosDePrueba datos = AbonadoConSusBultos();
            datos.InterruptorIlegible = true;

            Assert.IsNull(await Servicio(datos).TrasAbono(VIEJO, "aida"));
            Assert.AreEqual(0, datos.Guardados);
        }

        [TestMethod]
        public async Task Abono_SinBloqueo_NoLanzaNiCierra()
        {
            DatosDePrueba datos = AbonadoConSusBultos();
            datos.SinBloqueo = true;
            var errores = new List<Exception>();

            Assert.IsNull(await Servicio(datos, errores).TrasAbono(VIEJO, "aida"));
            Assert.AreEqual(Constantes.Agencias.ESTADO_INCIDENTADO, datos.Envios[VIEJO].Estado);
            Assert.AreEqual(1, errores.Count);
        }

        // ================================================================ al revés: se cierra al descargar el último

        [TestMethod]
        public async Task Descarga_DelUltimoBultoDeUnAbonado_LoCierra()
        {
            var datos = new DatosDePrueba { Decision = AbonoHecho() };
            datos.Envios[VIEJO] = Envio(VIEJO, Constantes.Agencias.ESTADO_INCIDENTADO, bultos: 2);
            datos.Historia.AddRange(IdaYVuelta(VIEJO, 1));
            datos.Historia.Add(Mov(VIEJO, 2, TiposMovimientoBulto.CARGADO, HOY.AddHours(9)));
            Assert.IsFalse((await Servicio(datos).TrasAbono(VIEJO, "aida")).Cerrado);

            datos.Historia.Add(Mov(VIEJO, 2, TiposMovimientoBulto.DESCARGADO, HOY.AddHours(11)));
            ResultadoCierreAutomaticoRepartoDTO r = await Servicio(datos).TrasDescarga(VIEJO, MIGUEL);

            Assert.IsTrue(r.Cerrado);
            Assert.AreEqual(Constantes.Agencias.ESTADO_DEVUELTO, datos.Envios[VIEJO].Estado);
            Assert.AreEqual(MotivosCierreAutomatico.ABONO, r.Motivo);
        }

        [TestMethod]
        public async Task Descarga_SinAbonoPeroConUnEnvioNuevoQueLoSustituye_LoCierra()
        {
            DatosDePrueba datos = NuevoQueLoSustituye();

            ResultadoCierreAutomaticoRepartoDTO r = await Servicio(datos).TrasDescarga(VIEJO, MIGUEL);

            Assert.IsTrue(r.Cerrado);
            Assert.AreEqual(NUEVO, r.EnvioNuevo);
            CollectionAssert.Contains(datos.Sustituciones, (VIEJO, NUEVO));
        }

        [TestMethod]
        public async Task Descarga_SinAbonoNiEnvioNuevo_NoHaceNada()
        {
            var datos = new DatosDePrueba();
            datos.Envios[VIEJO] = Envio(VIEJO, Constantes.Agencias.ESTADO_INCIDENTADO);
            datos.Historia.AddRange(IdaYVuelta(VIEJO, 1));

            Assert.IsNull(await Servicio(datos).TrasDescarga(VIEJO, MIGUEL));
            Assert.AreEqual(0, datos.Guardados);
        }

        [TestMethod]
        public async Task Descarga_ConUnEnvioNuevoDudoso_NoCierraNiEscribe()
        {
            DatosDePrueba datos = NuevoQueLoSustituye();
            datos.Pickings[NUEVO] = new List<int> { 100500, 100777 };

            Assert.IsNull(await Servicio(datos).TrasDescarga(VIEJO, MIGUEL));
            Assert.AreEqual(0, datos.Guardados); // en cada descarga no se apunta otra vez el aviso
        }

        // ================================================================ mejora 2: el envío nuevo hecho a mano

        [TestMethod]
        public async Task EnvioNuevo_QueLoSustituye_ConSusBultosEnElAlmacen_LoCierraYLosEnlaza()
        {
            DatosDePrueba datos = NuevoQueLoSustituye();

            List<ResultadoCierreAutomaticoRepartoDTO> r = await Servicio(datos).TrasTramitar(NUEVO, "alfredo");

            Assert.AreEqual(1, r.Count);
            Assert.IsTrue(r[0].Cerrado);
            Assert.AreEqual(VIEJO, r[0].Envio);
            Assert.AreEqual(NUEVO, r[0].EnvioNuevo);
            Assert.AreEqual(Constantes.Agencias.ESTADO_DEVUELTO, datos.Envios[VIEJO].Estado);
            CollectionAssert.Contains(datos.Sustituciones, (VIEJO, NUEVO));
            CollectionAssert.Contains(datos.HaVuelto, VIEJO);
            EnvioHistoria enlace = datos.HistoriaGuardada.Single(h => h.Campo == ReglaCierreAutomaticoRepartoPropio.CAMPO_SUSTITUYE);
            Assert.AreEqual(NUEVO, enlace.NumeroEnvio);
            Assert.AreEqual(VIEJO.ToString(), enlace.ValorAnterior);
            StringAssert.Contains(datos.HistoriaGuardada.Single(h => h.Campo == ReglaCierreAManoRepartoPropio.CAMPO_HISTORIA).Observaciones, "252100");
            StringAssert.Contains(r[0].Mensaje, "queda enlazado con el envío 252100");
        }

        [TestMethod]
        public async Task EnvioNuevo_QueLoSustituye_PeroFaltaUnBulto_NoSeCierraYDiceCual()
        {
            DatosDePrueba datos = NuevoQueLoSustituye();
            datos.Envios[VIEJO].Bultos = 2;

            ResultadoCierreAutomaticoRepartoDTO r = (await Servicio(datos).TrasTramitar(NUEVO, "alfredo")).Single();

            Assert.IsFalse(r.Cerrado);
            Assert.AreEqual(ReglaCierreAManoRepartoPropio.CODIGO_BULTOS_SIN_LOCALIZAR, r.Codigo);
            StringAssert.Contains(r.Mensaje, "RP251500-2");
            Assert.AreEqual(Constantes.Agencias.ESTADO_INCIDENTADO, datos.Envios[VIEJO].Estado);
            Assert.AreEqual(0, datos.Sustituciones.Count);
            // Rastro en el viejo de por qué sigue ahí
            Assert.AreEqual(VIEJO, datos.HistoriaGuardada.Single().NumeroEnvio);
        }

        [TestMethod]
        public async Task EnvioNuevo_ConOtraMercancia_AvisaYNoCierra()
        {
            DatosDePrueba datos = NuevoQueLoSustituye();
            datos.Pickings[NUEVO] = new List<int> { 100500, 100777 };

            ResultadoCierreAutomaticoRepartoDTO r = (await Servicio(datos).TrasTramitar(NUEVO, "alfredo")).Single();

            Assert.IsFalse(r.Cerrado);
            Assert.AreEqual(ReglaCierreAutomaticoRepartoPropio.CODIGO_SUSTITUCION_DUDOSA, r.Codigo);
            StringAssert.Contains(r.Mensaje, "no se sabe si el envío 252100 lo sustituye");
            Assert.AreEqual(Constantes.Agencias.ESTADO_INCIDENTADO, datos.Envios[VIEJO].Estado);
            Assert.AreEqual(0, datos.Sustituciones.Count);
        }

        [TestMethod]
        public async Task EnvioNuevo_EsSuReenvio_LoCierra()
        {
            DatosDePrueba datos = NuevoQueLoSustituye();
            datos.Pickings.Clear();
            datos.Reenvios[VIEJO] = new RegistroReenvioEnvio { EnvioOrigen = VIEJO, Decision = DecisionesReenvio.REENVIAR, EnvioNuevo = NUEVO };

            ResultadoCierreAutomaticoRepartoDTO r = (await Servicio(datos).TrasTramitar(NUEVO, "alfredo")).Single();

            Assert.IsTrue(r.Cerrado);
        }

        [TestMethod]
        public async Task EnvioNuevo_ElViejoTieneAbonar_AvisaQueLoCierraElAbono()
        {
            DatosDePrueba datos = NuevoQueLoSustituye();
            datos.Reenvios[VIEJO] = new RegistroReenvioEnvio { EnvioOrigen = VIEJO, Decision = DecisionesReenvio.ABONAR };

            ResultadoCierreAutomaticoRepartoDTO r = (await Servicio(datos).TrasTramitar(NUEVO, "alfredo")).Single();

            Assert.IsFalse(r.Cerrado);
            Assert.AreEqual(ReglaCierreAutomaticoRepartoPropio.CODIGO_DECISION_ABONAR, r.Codigo);
            Assert.AreEqual(0, datos.Guardados);
        }

        [TestMethod]
        public async Task EnvioNuevo_SinIncidentadosOAunSinTramitar_NoHaceNada()
        {
            DatosDePrueba datos = NuevoQueLoSustituye();
            datos.Envios[NUEVO].Estado = (short)Constantes.Agencias.ESTADO_EN_CURSO;
            Assert.AreEqual(0, (await Servicio(datos).TrasTramitar(NUEVO, "alfredo")).Count);

            datos.Envios[NUEVO].Estado = Constantes.Agencias.ESTADO_TRAMITADO;
            datos.Envios[VIEJO].Estado = Constantes.Agencias.ESTADO_ENTREGADO;
            Assert.AreEqual(0, (await Servicio(datos).TrasTramitar(NUEVO, "alfredo")).Count);
            Assert.AreEqual(0, datos.Bloqueos);
        }

        [TestMethod]
        public async Task EnvioNuevo_Apagado_NoHaceNada()
        {
            DatosDePrueba datos = NuevoQueLoSustituye();
            datos.Interruptor = "0";

            Assert.AreEqual(0, (await Servicio(datos).TrasTramitar(NUEVO, "alfredo")).Count);
            Assert.AreEqual(Constantes.Agencias.ESTADO_INCIDENTADO, datos.Envios[VIEJO].Estado);
        }

        [TestMethod]
        public async Task EnvioNuevo_FallaElBloqueo_AvisaSinCerrarNiLanzar()
        {
            DatosDePrueba datos = NuevoQueLoSustituye();
            datos.SinBloqueo = true;

            ResultadoCierreAutomaticoRepartoDTO r = (await Servicio(datos, new List<Exception>()).TrasTramitar(NUEVO, "alfredo")).Single();

            Assert.IsFalse(r.Cerrado);
            Assert.AreEqual(ReglaCierreAManoRepartoPropio.CODIGO_BULTOS_SIN_COMPROBAR, r.Codigo);
            Assert.AreEqual(Constantes.Agencias.ESTADO_INCIDENTADO, datos.Envios[VIEJO].Estado);
        }

        // ================================================================ el controlador: aditivo y nunca tira el abono

        [TestMethod]
        public async Task Controlador_AbonoHecho_LlevaElCierreYSuMensaje()
        {
            var servicio = A.Fake<IServicioAbonosEnvio>();
            A.CallTo(() => servicio.AbonoHechoAsync(VIEJO, A<AbonoHechoEnvioDTO>._, A<string>._))
                .Returns(Task.FromResult(ResultadoCircuito<EstadoAbonoEnvioDTO>.Correcto(new EstadoAbonoEnvioDTO { Envio = VIEJO, AbonoHecho = true, Mensaje = "Abono apuntado." })));
            var cierre = new ResultadoCierreAutomaticoRepartoDTO { Envio = VIEJO, Cerrado = true, Mensaje = "El envío 251500 pasa a devuelto." };
            var controller = new EnviosAgenciasController(A.Fake<NVEntities>())
            {
                ServicioAbonos = servicio,
                CierreTrasAbono = (e, u) => Task.FromResult(cierre),
                User = AbonosEnvioTests.Usuario("Andre", Constantes.GruposSeguridad.ALMACEN)
            };

            IHttpActionResult r = await controller.AbonoHecho(VIEJO, new AbonoHechoEnvioDTO { Factura = "RV26/1" });

            EstadoAbonoEnvioDTO contenido = ((OkNegotiatedContentResult<EstadoAbonoEnvioDTO>)r).Content;
            Assert.AreSame(cierre, contenido.CierreRepartoPropio);
            Assert.AreEqual("Abono apuntado. El envío 251500 pasa a devuelto.", contenido.Mensaje);
        }

        [TestMethod]
        public async Task Controlador_NoProcede_SiElCierreFalla_ElAbonoSigueBien()
        {
            var servicio = A.Fake<IServicioAbonosEnvio>();
            A.CallTo(() => servicio.NoProcedeAbonarAsync(VIEJO, A<NoProcedeAbonarEnvioDTO>._, A<string>._))
                .Returns(Task.FromResult(ResultadoCircuito<EstadoAbonoEnvioDTO>.Correcto(new EstadoAbonoEnvioDTO { Envio = VIEJO, AbonoNoProcede = true, Mensaje = "Apuntado." })));
            var controller = new EnviosAgenciasController(A.Fake<NVEntities>())
            {
                ServicioAbonos = servicio,
                CierreTrasAbono = (e, u) => throw new InvalidOperationException("sin BD"),
                User = AbonosEnvioTests.Usuario("Aida", Constantes.GruposSeguridad.ADMINISTRACION)
            };

            IHttpActionResult r = await controller.NoProcedeAbonar(VIEJO, new NoProcedeAbonarEnvioDTO { Motivo = "Se lo queda" });

            EstadoAbonoEnvioDTO contenido = ((OkNegotiatedContentResult<EstadoAbonoEnvioDTO>)r).Content;
            Assert.IsNull(contenido.CierreRepartoPropio);
            Assert.AreEqual("Apuntado.", contenido.Mensaje);
        }

        [TestMethod]
        public async Task Controlador_AbonoConError_NoMiraElCierre()
        {
            var servicio = A.Fake<IServicioAbonosEnvio>();
            A.CallTo(() => servicio.AbonoHechoAsync(VIEJO, A<AbonoHechoEnvioDTO>._, A<string>._))
                .Returns(Task.FromResult(ResultadoCircuito<EstadoAbonoEnvioDTO>.Error(TipoResultadoCircuito.Conflicto, CodigosCircuitoDevoluciones.ABONO_HECHO, "x")));
            int llamadas = 0;
            var controller = new EnviosAgenciasController(A.Fake<NVEntities>())
            {
                ServicioAbonos = servicio,
                CierreTrasAbono = (e, u) => { llamadas++; return Task.FromResult<ResultadoCierreAutomaticoRepartoDTO>(null); },
                User = AbonosEnvioTests.Usuario("Andre", Constantes.GruposSeguridad.ALMACEN)
            };

            _ = await controller.AbonoHecho(VIEJO, new AbonoHechoEnvioDTO { Factura = "RV26/1" });

            Assert.AreEqual(0, llamadas);
        }
    }
}
