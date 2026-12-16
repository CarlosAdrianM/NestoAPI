using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Infraestructure.Agencias;
using NestoAPI.Infraestructure.Agencias.RepartoPropio;
using NestoAPI.Infraestructure.PedidosVenta.Retencion;
using NestoAPI.Models;
using NestoAPI.Models.PedidosVenta;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace NestoAPI.Tests.Infrastructure.Agencias.RepartoPropio
{
    /// <summary>
    /// Sugerencia 1701 (Aida, Carlos 16/12/26): «Dar por cerrado» un incidentado del reparto propio solo con TODOS sus bultos localizados
    /// de vuelta en el almacén y con trazabilidad completa. Los cuatro casos reales (uno reenviado y cobrado con otro envío, tres abonados;
    /// todos con sus RP «Descargado»), bultos sin leer, en furgoneta, tabla ilegible, decisiones pendientes y cargar después de cerrar.
    /// </summary>
    [TestClass]
    public class CierreAManoRepartoPropioTests
    {
        private static readonly DateTime HOY = new DateTime(2026, 12, 16);
        private const string MIGUEL = @"NUEVAVISION\Miguel";
        private const string ANDRE = @"NUEVAVISION\Andre";

        /// <summary>Los datos del cierre en memoria: cuenta bloqueos y guardados.</summary>
        public class DatosDePrueba : IDatosCierreAManoReparto
        {
            public short? Estado { get; set; } = Constantes.Agencias.ESTADO_INCIDENTADO;
            public string TipoNotaPedido { get; set; }
            public List<MovimientoBultoReparto> Historia { get; } = new List<MovimientoBultoReparto>();
            public List<CargaBultoReparto> Cargas { get; } = new List<CargaBultoReparto>();
            public bool SinScript { get; set; }
            public bool Ilegible { get; set; }
            public bool SinBloqueo { get; set; }
            public DecisionDevueltoCierre Decision { get; set; }
            public int Bloqueos { get; private set; }
            public int Guardados { get; private set; }
            public List<EnvioHistoria> HistoriaGuardada { get; } = new List<EnvioHistoria>();

            public async Task<T> EnBloqueo<T>(int envio, Func<Task<T>> trabajo)
            {
                if (SinBloqueo)
                {
                    throw new TimeoutException("bloqueo");
                }
                Bloqueos++;
                return await trabajo();
            }

            public Task<short?> LeerEstado(int envio) => Task.FromResult(Estado);
            public Task<string> TipoNota(int pedido) => Task.FromResult(TipoNotaPedido);

            public Task<LecturaBultosCierre> LeerBultos(EnviosAgencia envio)
            {
                if (Ilegible)
                {
                    throw new InvalidOperationException("Tiempo de espera agotado");
                }
                return Task.FromResult(SinScript ? null : new LecturaBultosCierre { Historia = Historia.ToList(), Cargas = Cargas.ToList() });
            }

            public Task<DecisionDevueltoCierre> LeerDecision(int envio) => Task.FromResult(Decision);

            public Task Guardar(EnviosAgencia envio, IReadOnlyList<EnvioHistoria> historia)
            {
                Guardados++;
                HistoriaGuardada.AddRange(historia);
                return Task.CompletedTask;
            }
        }

        private static EnviosAgencia Incidentado(int numero, short bultos = 1, decimal reembolso = 0)
            => new EnviosAgencia
            {
                Numero = numero, Empresa = "1", Pedido = 931000, Agencia = Constantes.Agencias.AGENCIA_REPARTO_PROPIO,
                Estado = Constantes.Agencias.ESTADO_INCIDENTADO, DetalleEstado = "Ausente", Bultos = bultos, Reembolso = reembolso, Fecha = HOY.AddDays(-20)
            };

        private static int id;

        private static MovimientoBultoReparto Mov(int envio, int bulto, string tipo, DateTime cuando, string usuario = MIGUEL)
            => new MovimientoBultoReparto
            {
                Id = ++id, Codigo = CodigoBultoFurgoneta.CodigoRp(envio, bulto), TipoCodigo = CodigoBultoFurgoneta.RP, EnvioId = envio, Bulto = bulto,
                Tipo = tipo, Usuario = usuario, FechaHora = cuando, FechaRegistro = cuando
            };

        /// <summary>Cargado por la mañana, Descargado por la tarde: de vuelta en el almacén.</summary>
        private static IEnumerable<MovimientoBultoReparto> IdaYVuelta(int envio, int bulto, DateTime dia)
            => new[] { Mov(envio, bulto, TiposMovimientoBulto.CARGADO, dia.AddHours(9)), Mov(envio, bulto, TiposMovimientoBulto.DESCARGADO, dia.AddHours(18).AddMinutes(5)) };

        private static Task<ResultadoCierreAManoReparto> Cerrar(DatosDePrueba datos, EnviosAgencia envio, string motivo = "Abonado")
            => new ServicioCierreAManoRepartoPropio(datos).Cerrar(envio, motivo, "aida", HOY.AddHours(12));

        private static JObject Cuerpo(ResultadoCierreAManoReparto r) => JObject.FromObject(r.Cuerpo409);

        // ================================================================ los cuatro casos reales

        [TestMethod]
        public async Task CasoReal_ReenviadoYCobradoConOtroEnvio_SeCierra()
        {
            EnviosAgencia envio = Incidentado(251500, bultos: 2, reembolso: 85.40M);
            var datos = new DatosDePrueba { Decision = new DecisionDevueltoCierre { Decision = DecisionesReenvio.REENVIAR, ConstanciaAbonos = true } };
            datos.Historia.AddRange(IdaYVuelta(251500, 1, HOY.AddDays(-15)));
            datos.Historia.AddRange(IdaYVuelta(251500, 2, HOY.AddDays(-15)));

            ResultadoCierreAManoReparto r = await Cerrar(datos, envio, "Se volvió a mandar con el 251620 y se cobró");

            Assert.IsTrue(r.Cerrado);
            Assert.AreEqual(Constantes.Agencias.ESTADO_CERRADO_A_MANO, envio.Estado);
            Assert.AreEqual(CierreManualEnvio.DETALLE_CERRADO_A_MANO, envio.DetalleEstado);
            Assert.AreEqual(85.40M, envio.Reembolso, "El reembolso no se toca (ni se contabiliza)");
            Assert.AreEqual(1, datos.Guardados);
            Assert.AreEqual(1, datos.Bloqueos);
        }

        [DataTestMethod]
        [DataRow(251501, (short)1)]
        [DataRow(251502, (short)2)]
        [DataRow(251503, (short)3)]
        public async Task CasoReal_Abonado_ConTodosSusBultosDescargados_SeCierraConLaLineaDeTrazabilidad(int numero, short bultos)
        {
            EnviosAgencia envio = Incidentado(numero, bultos);
            var datos = new DatosDePrueba { Decision = new DecisionDevueltoCierre { Decision = DecisionesReenvio.ABONAR, ConstanciaAbonos = true, AbonoResuelto = true } };
            for (int n = 1; n <= bultos; n++)
            {
                datos.Historia.AddRange(IdaYVuelta(numero, n, HOY.AddDays(-10)));
            }

            ResultadoCierreAManoReparto r = await Cerrar(datos, envio, "Abonado");

            Assert.IsTrue(r.Cerrado);
            Assert.AreEqual(3, datos.HistoriaGuardada.Count);
            EnvioHistoria linea = datos.HistoriaGuardada.Single(h => h.Campo == ReglaCierreAManoRepartoPropio.CAMPO_HISTORIA);
            Assert.AreEqual(bultos.ToString(), linea.ValorAnterior);
            for (int n = 1; n <= bultos; n++)
            {
                StringAssert.Contains(linea.Observaciones, $"RP{numero}-{n}: descargado en el almacén por Miguel el 06/12/26 a las 18:05");
            }
            StringAssert.StartsWith(linea.Observaciones, "Reparto propio: dado por cerrado con");
            Assert.AreEqual("aida", linea.Usuario);
            Assert.AreEqual("Dado por cerrado a mano: Abonado", datos.HistoriaGuardada.First(h => h.Campo == "Estado").Observaciones);
        }

        // ================================================================ lo que no deja cerrar

        [TestMethod]
        public async Task DosBultos_UnoSinLeer_SinLocalizarConCualYQueHacer()
        {
            EnviosAgencia envio = Incidentado(251510, bultos: 2);
            var datos = new DatosDePrueba();
            datos.Historia.AddRange(IdaYVuelta(251510, 1, HOY.AddDays(-3)));

            ResultadoCierreAManoReparto r = await Cerrar(datos, envio);

            Assert.IsFalse(r.Cerrado);
            Assert.AreEqual(ReglaCierreAManoRepartoPropio.CODIGO_BULTOS_SIN_LOCALIZAR, r.Codigo);
            JObject cuerpo = Cuerpo(r);
            string mensaje = (string)cuerpo["Message"];
            StringAssert.StartsWith(mensaje, "No se puede dar por cerrado el envío 251510: falta por localizar el bulto RP251510-2 (no tiene ninguna lectura");
            StringAssert.Contains(mensaje, "«Cargar furgoneta» y después «Descargar»");
            StringAssert.Contains(mensaje, "Si no aparece, no lo cierre: avise a Almacén.");
            Assert.AreEqual(1, cuerpo["Bultos"].Count());
            Assert.AreEqual("RP251510-2", (string)cuerpo["Bultos"][0]["Codigo"]);
            Assert.AreEqual(SituacionesBultoCierre.SIN_LECTURAS, (string)cuerpo["error"]["details"]["Bultos"][0]["Situacion"]);
            Assert.AreEqual(Constantes.Agencias.ESTADO_INCIDENTADO, envio.Estado);
            Assert.AreEqual(0, datos.Guardados);
        }

        [TestMethod]
        public async Task SinNingunaLectura_NoSeCierra()
        {
            var datos = new DatosDePrueba();

            ResultadoCierreAManoReparto r = await Cerrar(datos, Incidentado(251511, bultos: 2));

            Assert.AreEqual(ReglaCierreAManoRepartoPropio.CODIGO_BULTOS_SIN_LOCALIZAR, r.Codigo);
            StringAssert.Contains((string)Cuerpo(r)["Message"], "faltan por localizar los bultos RP251511-1");
        }

        [TestMethod]
        public async Task UnoEnFurgoneta_EnFurgonetaDeSiempre()
        {
            EnviosAgencia envio = Incidentado(251512, bultos: 2);
            var datos = new DatosDePrueba();
            datos.Historia.AddRange(IdaYVuelta(251512, 1, HOY.AddDays(-1)));
            datos.Historia.Add(Mov(251512, 2, TiposMovimientoBulto.CARGADO, HOY.AddHours(9).AddMinutes(42), ANDRE));

            ResultadoCierreAManoReparto r = await Cerrar(datos, envio);

            Assert.AreEqual(CandadoFurgonetaEnvio.CODIGO_EN_FURGONETA, r.Codigo);
            JObject cuerpo = Cuerpo(r);
            Assert.AreEqual("Andre", (string)cuerpo["Repartidor"]);
            Assert.AreEqual("No se puede: el envío 251512 lo lleva Andre en la furgoneta desde las 9:42. Que lo descargue o lo entregue primero.", (string)cuerpo["Message"]);
            Assert.AreEqual(0, datos.Guardados);
        }

        [TestMethod]
        public async Task CargaPosteriorAlDescargadoSinSuMovimiento_CuentaComoEnFurgoneta()
        {
            // La carga se apunta antes que su «Cargado» (AnotarCarga): la que gana la carrera al cierre se ve por su fila de carga
            EnviosAgencia envio = Incidentado(251513);
            var datos = new DatosDePrueba();
            datos.Historia.AddRange(IdaYVuelta(251513, 1, HOY.AddDays(-1)));
            datos.Cargas.Add(new CargaBultoReparto { Id = 1, EnvioId = 251513, Bulto = 1, Usuario = ANDRE, FechaHora = HOY.AddHours(11), FechaRegistro = HOY.AddHours(11) });

            ResultadoCierreAManoReparto r = await Cerrar(datos, envio);

            Assert.AreEqual(CandadoFurgonetaEnvio.CODIGO_EN_FURGONETA, r.Codigo);
        }

        [TestMethod]
        public void CargaAnteriorAlDescargado_NoCuenta()
        {
            var historia = IdaYVuelta(251514, 1, HOY).ToList();
            var cargas = new[] { new CargaBultoReparto { Id = 1, EnvioId = 251514, Bulto = 1, Usuario = MIGUEL, FechaHora = HOY.AddHours(9), FechaRegistro = HOY.AddHours(9) } };

            List<BultoCierreReparto> bultos = ReglaCierreAManoRepartoPropio.Bultos(251514, 1, historia, cargas);

            Assert.AreEqual(SituacionesBultoCierre.EN_ALMACEN, bultos.Single().Situacion);
        }

        [TestMethod]
        public async Task EntregadoSuelto_SinLocalizar()
        {
            EnviosAgencia envio = Incidentado(251515, bultos: 2);
            var datos = new DatosDePrueba();
            datos.Historia.AddRange(IdaYVuelta(251515, 1, HOY.AddDays(-2)));
            datos.Historia.Add(Mov(251515, 2, TiposMovimientoBulto.CARGADO, HOY.AddDays(-2).AddHours(9)));
            datos.Historia.Add(Mov(251515, 2, TiposMovimientoBulto.ENTREGADO, HOY.AddDays(-2).AddHours(11)));

            ResultadoCierreAManoReparto r = await Cerrar(datos, envio);

            Assert.AreEqual(ReglaCierreAManoRepartoPropio.CODIGO_BULTOS_SIN_LOCALIZAR, r.Codigo);
            StringAssert.Contains((string)Cuerpo(r)["Message"], "RP251515-2 (consta entregado al cliente (Miguel, el 14/12/26 a las 11:00))");
        }

        [TestMethod]
        public async Task TablaIlegible_NoSeCierra()
        {
            var registrados = new List<Exception>();
            var datos = new DatosDePrueba { Ilegible = true };
            EnviosAgencia envio = Incidentado(251516);

            ResultadoCierreAManoReparto r = await new ServicioCierreAManoRepartoPropio(datos, registrados.Add).Cerrar(envio, "x", "aida", HOY);

            Assert.IsFalse(r.Cerrado);
            Assert.AreEqual(ReglaCierreAManoRepartoPropio.CODIGO_BULTOS_SIN_COMPROBAR, r.Codigo);
            StringAssert.StartsWith((string)Cuerpo(r)["Message"], "No se ha podido comprobar dónde están los bultos del envío 251516");
            Assert.AreEqual(1, registrados.Count, "A ELMAH");
            Assert.AreEqual(0, datos.Guardados);
            Assert.AreEqual(Constantes.Agencias.ESTADO_INCIDENTADO, envio.Estado);
        }

        [TestMethod]
        public async Task SinElScriptDeLaFurgoneta_NoSeCierra()
        {
            var datos = new DatosDePrueba { SinScript = true };

            ResultadoCierreAManoReparto r = await Cerrar(datos, Incidentado(251517));

            Assert.AreEqual(ReglaCierreAManoRepartoPropio.CODIGO_BULTOS_SIN_COMPROBAR, r.Codigo);
            Assert.AreEqual(0, datos.Guardados);
        }

        [TestMethod]
        public async Task SinBloqueoATiempo_409YNoSeCierra()
        {
            var datos = new DatosDePrueba { SinBloqueo = true };
            EnviosAgencia envio = Incidentado(251518);

            ResultadoCierreAManoReparto r = await Cerrar(datos, envio);

            Assert.AreEqual(ReglaCierreAManoRepartoPropio.CODIGO_BULTOS_SIN_COMPROBAR, r.Codigo);
            StringAssert.Contains((string)Cuerpo(r)["Message"], "se está leyendo un bulto del envío 251518");
            Assert.AreEqual(Constantes.Agencias.ESTADO_INCIDENTADO, envio.Estado);
        }

        [TestMethod]
        public async Task ElEstadoCambioMientras_400ComoSiempre()
        {
            var datos = new DatosDePrueba { Estado = Constantes.Agencias.ESTADO_ENTREGADO };
            datos.Historia.AddRange(IdaYVuelta(251519, 1, HOY));

            ResultadoCierreAManoReparto r = await Cerrar(datos, Incidentado(251519));

            StringAssert.StartsWith(r.MensajeInvalido, "Solo se puede dar por cerrado un envío incidentado.");
            Assert.AreEqual(0, datos.Guardados);
        }

        [DataTestMethod]
        [DataRow(TiposNotaEntrega.RECOGIDA, "nota de recogida")]
        [DataRow(TiposNotaEntrega.COBRO, "nota de cobro")]
        public async Task NotaDeRecogidaODeCobro_SiguenSuCamino(string tipo, string texto)
        {
            var datos = new DatosDePrueba { TipoNotaPedido = tipo };
            datos.Historia.AddRange(IdaYVuelta(251520, 1, HOY));

            ResultadoCierreAManoReparto r = await Cerrar(datos, Incidentado(251520));

            Assert.AreEqual(CandadoFurgonetaEnvio.CODIGO_CIERRE_NO_PERMITIDO, r.Codigo);
            StringAssert.Contains((string)Cuerpo(r)["Message"], texto);
            Assert.IsFalse(((string)Cuerpo(r)["Message"]).Contains("se anula con sus bultos"), "Anular no admite incidentados");
        }

        [TestMethod]
        public async Task AbonarSinElAbonoApuntado_DecisionPendiente()
        {
            var datos = new DatosDePrueba { Decision = new DecisionDevueltoCierre { Decision = DecisionesReenvio.ABONAR, ConstanciaAbonos = true, AbonoResuelto = false } };
            datos.Historia.AddRange(IdaYVuelta(251521, 1, HOY));

            ResultadoCierreAManoReparto r = await Cerrar(datos, Incidentado(251521));

            Assert.AreEqual(ReglaCierreAManoRepartoPropio.CODIGO_DECISION_PENDIENTE, r.Codigo);
            StringAssert.Contains((string)Cuerpo(r)["Message"], "aún no consta el abono");
            Assert.AreEqual(0, datos.Guardados);
        }

        [TestMethod]
        public async Task DevolucionSolicitadaSinDecidir_DecisionPendiente()
        {
            var datos = new DatosDePrueba { Decision = new DecisionDevueltoCierre { Vuelve = true } };
            datos.Historia.AddRange(IdaYVuelta(251522, 1, HOY));

            ResultadoCierreAManoReparto r = await Cerrar(datos, Incidentado(251522));

            Assert.AreEqual(ReglaCierreAManoRepartoPropio.CODIGO_DECISION_PENDIENTE, r.Codigo);
        }

        [TestMethod]
        public void SinLaTablaDeAbonos_AbonarNoFrena()
            => Assert.IsNull(ReglaCierreAManoRepartoPropio.MotivoDecisionPendiente(1, new DecisionDevueltoCierre { Decision = DecisionesReenvio.ABONAR }));

        // ================================================================ después de cerrar

        [TestMethod]
        public void CerradoAMano_LaAgenciaNoLoTieneAlAplazar()
        {
            var cerrado = new EnvioDelPedido { Numero = 251500, Agencia = Constantes.Agencias.AGENCIA_REPARTO_PROPIO, Estado = Constantes.Agencias.ESTADO_CERRADO_A_MANO, Pickings = new List<int> { 7 } };
            var otraAgencia = new EnvioDelPedido { Numero = 251501, Agencia = 1, Estado = Constantes.Agencias.ESTADO_CERRADO_A_MANO, Pickings = new List<int> { 7 } };

            Assert.IsFalse(AplazamientoPedidoConPicking.YaLoTieneLaAgencia(new[] { cerrado }, new[] { 7 }, out _), "Sus bultos están en el almacén");
            Assert.IsTrue(AplazamientoPedidoConPicking.YaLoTieneLaAgencia(new[] { otraAgencia }, new[] { 7 }, out _), "En otra agencia, como siempre");
        }
    }
}
