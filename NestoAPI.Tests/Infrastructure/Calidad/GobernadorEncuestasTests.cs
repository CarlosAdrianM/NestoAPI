using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Infraestructure.Calidad.Encuestas;
using System;
using System.Collections.Generic;
using System.Linq;

namespace NestoAPI.Tests.Infrastructure.Calidad
{
    /// <summary>NestoAPI#914 (encuestas, E1): el gobernador (puro) y el intervalo entre encuestas.</summary>
    [TestClass]
    public class GobernadorEncuestasTests
    {
        private static readonly DateTime HOY = new DateTime(2026, 11, 27);

        private static CandidataEncuesta Candidata(TemaEncuesta tema, ClaseCandidataEncuesta clase = ClaseCandidataEncuesta.Otra, string vendedor = null,
            string canal = CanalesEncuesta.CORREO, string cliente = "1000", int? pedido = null, DateTime? evento = null) => new CandidataEncuesta
            {
                Empresa = "1",
                Cliente = cliente,
                Contacto = "0",
                Tema = tema,
                Clase = clase,
                Vendedor = vendedor,
                Canal = canal,
                Origen = tema.ToString(),
                Pedido = pedido,
                Dia = HOY,
                FechaEvento = evento ?? HOY.AddDays(-2)
            };

        /// <summary>Por defecto, contestada (para que los tests de tema y prioridad no dependan del intervalo sin respuesta).</summary>
        private static EncuestaHistorial Historial(int haceDias, TemaEncuesta tema, string vendedor = null, bool enviada = true, bool contestada = true,
            string cliente = "1000") => new EncuestaHistorial
            {
                Cliente = cliente,
                Dia = HOY.AddDays(-haceDias),
                Tema = tema,
                ClaveTema = CandidataEncuesta.ClaveDeTema(tema, vendedor),
                Enviada = enviada,
                Contestada = contestada
            };

        private static EncuestaHistorial SinContestar(int haceDias, TemaEncuesta tema = TemaEncuesta.PreparacionEntrega) =>
            Historial(haceDias, tema, enviada: true, contestada: false);

        private static EncuestaHistorial Sombra(int haceDias, TemaEncuesta tema = TemaEncuesta.PreparacionEntrega) =>
            Historial(haceDias, tema, enviada: false, contestada: false);

        private static DecisionEncuestaCliente Decidir(IEnumerable<EncuestaHistorial> historial, int diasEntre = 60,
            SituacionClienteEncuesta situacion = null, params CandidataEncuesta[] candidatas)
            => GobernadorEncuestas.Decidir(HOY, (historial ?? Enumerable.Empty<EncuestaHistorial>()).ToList(), situacion ?? new SituacionClienteEncuesta(),
                candidatas, diasEntre, 30);

        private static MotivoDescarteEncuesta MotivoDe(DecisionEncuestaCliente d) => d.Descartes.Single().Value;

        [TestMethod]
        public void SinHistorial_EligeLaCandidata()
        {
            DecisionEncuestaCliente d = Decidir(null, 60, null, Candidata(TemaEncuesta.PreparacionEntrega));

            Assert.IsNotNull(d.Elegida);
            Assert.AreEqual(0, d.Descartes.Count);
            Assert.AreEqual(60, d.IntervaloDias);
        }

        [TestMethod]
        public void UnaEncuestaHace59Dias_TopeEntreEncuestas()
        {
            DecisionEncuestaCliente d = Decidir(new[] { Historial(59, TemaEncuesta.Vendedor, "PA") }, 60, null, Candidata(TemaEncuesta.PreparacionEntrega));

            Assert.IsNull(d.Elegida);
            Assert.AreEqual(MotivoDescarteEncuesta.TopeEntreEncuestas, MotivoDe(d));
        }

        [TestMethod]
        public void UnaEncuestaHace60Dias_YaSePuede()
        {
            DecisionEncuestaCliente d = Decidir(new[] { Historial(60, TemaEncuesta.Vendedor, "PA") }, 60, null, Candidata(TemaEncuesta.PreparacionEntrega));

            Assert.IsNotNull(d.Elegida);
        }

        [TestMethod]
        public void Suelo_EsTreinta()
        {
            Assert.AreEqual(30, ParametrosEncuestas.DIAS_ENTRE_MINIMO);
            Assert.AreEqual(30, GobernadorEncuestas.ConSuelo(10));
            Assert.AreEqual(45, GobernadorEncuestas.ConSuelo(45));
        }

        [TestMethod]
        public void IntervaloPorDebajoDelSuelo_SeAplicaTreinta()
        {
            DecisionEncuestaCliente d = Decidir(new[] { Historial(29, TemaEncuesta.Vendedor, "PA") }, 10, null, Candidata(TemaEncuesta.PreparacionEntrega));

            Assert.AreEqual(30, d.IntervaloDias);
            Assert.AreEqual(MotivoDescarteEncuesta.TopeEntreEncuestas, MotivoDe(d));
        }

        [DataTestMethod]
        [DataRow(null, 60, false)]
        [DataRow("", 60, false)]
        [DataRow("45", 45, false)]
        [DataRow("30", 30, false)]
        [DataRow("29", 30, true)]
        [DataRow("10", 30, true)]
        [DataRow("181", 180, true)]
        [DataRow("mucho", 60, true)]
        public void DiasEntreDesdeParametro_SueloYTecho(string valor, int esperado, bool conAviso)
        {
            int dias = ParametrosEncuestas.DiasEntreDesdeParametro(valor, out string aviso);

            Assert.AreEqual(esperado, dias);
            Assert.AreEqual(conAviso, aviso != null);
        }

        [TestMethod]
        public void ParametroPorDebajoDelSuelo_ElAvisoLoDice()
        {
            _ = ParametrosEncuestas.DiasEntreDesdeParametro("15", out string aviso);

            StringAssert.Contains(aviso, "mínimo de 30");
        }

        // ------------------------------------------------------------ intervalo según si contestó (Carlos 04/12/26)

        [TestMethod]
        public void Intervalo_SinHistorial_ElDeContestada()
        {
            Assert.AreEqual(60, GobernadorEncuestas.Intervalo(null, 60, 30));
        }

        [TestMethod]
        public void Intervalo_UltimaContestada_60()
        {
            Assert.AreEqual(60, GobernadorEncuestas.Intervalo(new[] { Historial(70, TemaEncuesta.Vendedor) }, 60, 30));
        }

        [TestMethod]
        public void Intervalo_UltimaSinContestar_30()
        {
            Assert.AreEqual(30, GobernadorEncuestas.Intervalo(new[] { SinContestar(70) }, 60, 30));
        }

        [TestMethod]
        public void Intervalo_UltimaContestada_AunqueAntesNoContestase()
        {
            var historial = new[] { Historial(70, TemaEncuesta.Vendedor), SinContestar(140), SinContestar(210), SinContestar(280), SinContestar(350) };

            Assert.AreEqual(60, GobernadorEncuestas.Intervalo(historial, 60, 30));
        }

        [TestMethod]
        public void Intervalo_UltimaDeSombra_CuentaComoSinContestar()
        {
            Assert.AreEqual(30, GobernadorEncuestas.Intervalo(new[] { Sombra(40) }, 60, 30));
        }

        [TestMethod]
        public void Intervalo_TresSinContestar_SigueEn30()
        {
            Assert.AreEqual(30, GobernadorEncuestas.Intervalo(new[] { SinContestar(30), SinContestar(60), SinContestar(90) }, 60, 30));
        }

        [TestMethod]
        public void Intervalo_CuatroEnviadasSeguidasSinContestar_Freno90()
        {
            var historial = new[] { SinContestar(30), SinContestar(60), SinContestar(90), SinContestar(120) };

            Assert.AreEqual(GobernadorEncuestas.INTERVALO_FRENO_DIAS, GobernadorEncuestas.Intervalo(historial, 60, 30));
            Assert.AreEqual(90, GobernadorEncuestas.INTERVALO_FRENO_DIAS);
            Assert.AreEqual(4, GobernadorEncuestas.SIN_CONTESTAR_PARA_FRENO);
        }

        [TestMethod]
        public void Intervalo_LasDeSombraNoCuentanParaElFreno_NiCortanLaRacha()
        {
            var soloSombra = Enumerable.Range(1, 8).Select(i => Sombra(i * 30)).ToList();
            var mezcla = new[] { Sombra(30), SinContestar(60), Sombra(90), SinContestar(120), SinContestar(150), SinContestar(180) };
            var tresYSombra = new[] { Sombra(30), SinContestar(60), Sombra(90), SinContestar(120), SinContestar(150) };

            Assert.AreEqual(30, GobernadorEncuestas.Intervalo(soloSombra, 60, 30), "En sombra nunca hay freno: la simulación da el volumen máximo");
            Assert.AreEqual(90, GobernadorEncuestas.Intervalo(mezcla, 60, 30));
            Assert.AreEqual(30, GobernadorEncuestas.Intervalo(tresYSombra, 60, 30));
        }

        [TestMethod]
        public void Intervalo_UnaContestadaCortaLaRachaDelFreno()
        {
            var historial = new[] { SinContestar(30), SinContestar(60), SinContestar(90), Historial(120, TemaEncuesta.Vendedor), SinContestar(150) };

            Assert.AreEqual(30, GobernadorEncuestas.Intervalo(historial, 60, 30));
        }

        [TestMethod]
        public void Intervalo_FrenoNuncaPorDebajoDelDeContestada()
        {
            var historial = new[] { SinContestar(30), SinContestar(60), SinContestar(90), SinContestar(120) };

            Assert.AreEqual(120, GobernadorEncuestas.Intervalo(historial, 120, 30));
        }

        [DataTestMethod]
        [DataRow(30, 60, 30)]
        [DataRow(10, 60, 14)]
        [DataRow(90, 60, 60)]
        [DataRow(45, 20, 30)]
        public void SinRespuestaConLimites_SueloDe14YNuncaMasQueElDeContestada(int sinRespuesta, int contestada, int esperado)
        {
            Assert.AreEqual(esperado, GobernadorEncuestas.SinRespuestaConLimites(sinRespuesta, contestada));
        }

        [TestMethod]
        public void Decidir_SinContestarHace30Dias_YaSePuede_YElIntervaloAplicadoSeGuarda()
        {
            DecisionEncuestaCliente d = Decidir(new[] { SinContestar(30, TemaEncuesta.Vendedor) }, 60, null, Candidata(TemaEncuesta.AdministracionCobro));

            Assert.IsNotNull(d.Elegida);
            Assert.AreEqual(30, d.IntervaloDias);
        }

        [TestMethod]
        public void Decidir_SinContestarHace29Dias_TopeEntreEncuestas()
        {
            DecisionEncuestaCliente d = Decidir(new[] { SinContestar(29, TemaEncuesta.Vendedor) }, 60, null, Candidata(TemaEncuesta.AdministracionCobro));

            Assert.AreEqual(MotivoDescarteEncuesta.TopeEntreEncuestas, MotivoDe(d));
        }

        [DataTestMethod]
        [DataRow(null, 60, 30, false)]
        [DataRow("", 60, 30, false)]
        [DataRow("21", 60, 21, false)]
        [DataRow("14", 60, 14, false)]
        [DataRow("13", 60, 14, true)]
        [DataRow("90", 60, 60, true)]
        [DataRow("45", 30, 30, true)]
        [DataRow("pocos", 60, 30, true)]
        public void DiasEntreSinRespuestaDesdeParametro_Limites(string valor, int contestada, int esperado, bool conAviso)
        {
            int dias = ParametrosEncuestas.DiasEntreSinRespuestaDesdeParametro(valor, contestada, out string aviso);

            Assert.AreEqual(esperado, dias);
            Assert.AreEqual(conAviso, aviso != null);
        }

        [DataTestMethod]
        [DataRow(null, 150, false)]
        [DataRow("", 150, false)]
        [DataRow("70", 70, false)]
        [DataRow("200", 200, false)]
        [DataRow("69", 70, true)]
        [DataRow("muchas", 150, true)]
        public void TopeDiarioDesdeParametro_Limites(string valor, int esperado, bool conAviso)
        {
            int tope = ParametrosEncuestas.TopeDiarioDesdeParametro(valor, out string aviso);

            Assert.AreEqual(esperado, tope);
            Assert.AreEqual(conAviso, aviso != null);
        }

        [TestMethod]
        public void MismoTemaSeguido_TemaRepetido()
        {
            DecisionEncuestaCliente d = Decidir(new[] { Historial(400, TemaEncuesta.PreparacionEntrega) }, 60, null, Candidata(TemaEncuesta.PreparacionEntrega));

            Assert.AreEqual(MotivoDescarteEncuesta.TemaRepetido, MotivoDe(d));
        }

        [TestMethod]
        public void MismoTemaHaceMenosDe12Meses_TemaRepetido()
        {
            var historial = new[] { Historial(100, TemaEncuesta.AdministracionCobro), Historial(300, TemaEncuesta.PreparacionEntrega) };

            DecisionEncuestaCliente d = Decidir(historial, 60, null, Candidata(TemaEncuesta.PreparacionEntrega));

            Assert.AreEqual(MotivoDescarteEncuesta.TemaRepetido, MotivoDe(d));
        }

        [TestMethod]
        public void MismoTemaHaceMasDe12Meses_SiNoEsLaUltima_SeVuelveAPreguntar()
        {
            var historial = new[] { Historial(100, TemaEncuesta.AdministracionCobro), Historial(400, TemaEncuesta.PreparacionEntrega) };

            DecisionEncuestaCliente d = Decidir(historial, 60, null, Candidata(TemaEncuesta.PreparacionEntrega));

            Assert.IsNotNull(d.Elegida);
        }

        [TestMethod]
        public void Vendedor_MismoVendedor_TemaRepetido()
        {
            DecisionEncuestaCliente d = Decidir(new[] { Historial(90, TemaEncuesta.Vendedor, "PA") }, 60, null,
                Candidata(TemaEncuesta.Vendedor, ClaseCandidataEncuesta.PrimeraVez, "PA"));

            Assert.AreEqual(MotivoDescarteEncuesta.TemaRepetido, MotivoDe(d));
        }

        [TestMethod]
        public void Vendedor_OtroVendedor_SeLePreguntaPorElNuevo()
        {
            DecisionEncuestaCliente d = Decidir(new[] { Historial(90, TemaEncuesta.Vendedor, "PA") }, 60, null,
                Candidata(TemaEncuesta.Vendedor, ClaseCandidataEncuesta.Cambio, "MJ"));

            Assert.IsNotNull(d.Elegida);
            Assert.AreEqual("MJ", d.Elegida.Vendedor);
        }

        [TestMethod]
        public void Vendedor_OtroVendedor_ElTopeGeneralSigueMandando()
        {
            DecisionEncuestaCliente d = Decidir(new[] { Historial(20, TemaEncuesta.Vendedor, "PA") }, 60, null,
                Candidata(TemaEncuesta.Vendedor, ClaseCandidataEncuesta.Cambio, "MJ"));

            Assert.AreEqual(MotivoDescarteEncuesta.TopeEntreEncuestas, MotivoDe(d));
        }

        [TestMethod]
        public void Baja_FueraAntesQueNada()
        {
            DecisionEncuestaCliente d = Decidir(new[] { Historial(10, TemaEncuesta.Vendedor) }, 60, new SituacionClienteEncuesta { DeBaja = true, ImpagoEnGestion = true },
                Candidata(TemaEncuesta.PreparacionEntrega));

            Assert.AreEqual(MotivoDescarteEncuesta.Baja, MotivoDe(d));
        }

        [TestMethod]
        public void Impago_Fuera()
        {
            DecisionEncuestaCliente d = Decidir(null, 60, new SituacionClienteEncuesta { ImpagoEnGestion = true }, Candidata(TemaEncuesta.PreparacionEntrega));

            Assert.AreEqual(MotivoDescarteEncuesta.Impago, MotivoDe(d));
        }

        [TestMethod]
        public void SinCanal_Fuera()
        {
            DecisionEncuestaCliente d = Decidir(null, 60, null, Candidata(TemaEncuesta.PreparacionEntrega, canal: CanalesEncuesta.SIN_CANAL));

            Assert.AreEqual(MotivoDescarteEncuesta.SinCanal, MotivoDe(d));
        }

        [TestMethod]
        public void Prioridad_ProblemaResuelto_Cambio_PrimeraVez_Otra()
        {
            DecisionEncuestaCliente d = Decidir(null, 60, null,
                Candidata(TemaEncuesta.PreparacionEntrega, ClaseCandidataEncuesta.Otra),
                Candidata(TemaEncuesta.AdministracionCobro, ClaseCandidataEncuesta.PrimeraVez),
                Candidata(TemaEncuesta.Vendedor, ClaseCandidataEncuesta.Cambio, "MJ"),
                Candidata(TemaEncuesta.ProblemaResuelto, ClaseCandidataEncuesta.ProblemaResuelto));

            Assert.AreEqual(TemaEncuesta.ProblemaResuelto, d.Elegida.Tema);
            Assert.AreEqual(3, d.Descartes.Count);
            Assert.IsTrue(d.Descartes.All(x => x.Value == MotivoDescarteEncuesta.OtraCandidataElegida));
        }

        [TestMethod]
        public void Prioridad_CambioAntesQuePrimeraVez()
        {
            DecisionEncuestaCliente d = Decidir(null, 60, null,
                Candidata(TemaEncuesta.AdministracionCobro, ClaseCandidataEncuesta.PrimeraVez),
                Candidata(TemaEncuesta.Vendedor, ClaseCandidataEncuesta.Cambio, "MJ"));

            Assert.AreEqual(TemaEncuesta.Vendedor, d.Elegida.Tema);
        }

        [TestMethod]
        public void Prioridad_AIgualdad_ElTemaQueHaceMasQueNoSePregunta()
        {
            var historial = new[] { Historial(100, TemaEncuesta.InformacionTecnica), Historial(500, TemaEncuesta.PreparacionEntrega) };

            DecisionEncuestaCliente d = Decidir(historial, 60, null,
                Candidata(TemaEncuesta.InformacionTecnica, ClaseCandidataEncuesta.Otra, evento: HOY.AddDays(-20)),
                Candidata(TemaEncuesta.PreparacionEntrega, ClaseCandidataEncuesta.Otra));

            // Información técnica se preguntó hace 100 días (< 12 meses): repetido. Entre las que quedan, entrega.
            Assert.AreEqual(TemaEncuesta.PreparacionEntrega, d.Elegida.Tema);
        }

        [TestMethod]
        public void Prioridad_AIgualdad_NuncaPreguntadoGana()
        {
            var historial = new[] { Historial(400, TemaEncuesta.AdministracionCobro), Historial(450, TemaEncuesta.InformacionTecnica) };

            DecisionEncuestaCliente d = Decidir(historial, 60, null,
                Candidata(TemaEncuesta.InformacionTecnica, ClaseCandidataEncuesta.Otra),
                Candidata(TemaEncuesta.PreparacionEntrega, ClaseCandidataEncuesta.Otra));

            Assert.AreEqual(TemaEncuesta.PreparacionEntrega, d.Elegida.Tema);
        }

        [TestMethod]
        public void DosPedidosElMismoDia_SoloUna()
        {
            DecisionEncuestaCliente d = Decidir(null, 60, null,
                Candidata(TemaEncuesta.PreparacionEntrega, pedido: 2), Candidata(TemaEncuesta.PreparacionEntrega, pedido: 1));

            Assert.IsNotNull(d.Elegida);
            Assert.AreEqual(MotivoDescarteEncuesta.OtraCandidataElegida, MotivoDe(d));
        }

        [TestMethod]
        public void DecidirDia_CadaClienteConSuHistorial()
        {
            var historial = new Dictionary<string, List<EncuestaHistorial>>(StringComparer.OrdinalIgnoreCase)
            {
                ["1000"] = new List<EncuestaHistorial> { Historial(10, TemaEncuesta.Vendedor) }
            };

            List<DecisionEncuestaCliente> d = GobernadorEncuestas.DecidirDia(HOY,
                new[] { Candidata(TemaEncuesta.PreparacionEntrega, cliente: "1000"), Candidata(TemaEncuesta.PreparacionEntrega, cliente: "2000") },
                historial, _ => new SituacionClienteEncuesta(), 60, 30, 150);

            Assert.AreEqual(2, d.Count);
            Assert.AreEqual(1, d.Count(x => x.Elegida != null));
            Assert.AreEqual("2000", d.Single(x => x.Elegida != null).Elegida.Cliente);
        }

        // ------------------------------------------------------------ tope diario (Carlos 04/12/26)

        private static List<DecisionEncuestaCliente> DiaConClientes(int clientes, int tope, Func<int, CandidataEncuesta> candidata,
            IReadOnlyDictionary<string, List<EncuestaHistorial>> historial = null) =>
            GobernadorEncuestas.DecidirDia(HOY, Enumerable.Range(1, clientes).Select(candidata).ToList(), historial,
                _ => new SituacionClienteEncuesta(), 60, 30, tope);

        [TestMethod]
        public void TopeDiario_PorDebajo_NoQuitaNada()
        {
            List<DecisionEncuestaCliente> d = DiaConClientes(70, 70, i => Candidata(TemaEncuesta.PreparacionEntrega, cliente: (1000 + i).ToString()));

            Assert.AreEqual(70, d.Count(x => x.Elegida != null));
            Assert.IsFalse(d.SelectMany(x => x.Descartes).Any());
        }

        [TestMethod]
        public void TopeDiario_PorEncima_SeQuedanLasDeMasPrioridad_YLasDemasConSuMotivo()
        {
            // Los 5 primeros, problema resuelto; los 70 siguientes, primera vez; los 25 últimos, otra.
            List<DecisionEncuestaCliente> d = DiaConClientes(100, 72, i => Candidata(
                i <= 5 ? TemaEncuesta.ProblemaResuelto : i <= 75 ? TemaEncuesta.AdministracionCobro : TemaEncuesta.PreparacionEntrega,
                i <= 5 ? ClaseCandidataEncuesta.ProblemaResuelto : i <= 75 ? ClaseCandidataEncuesta.PrimeraVez : ClaseCandidataEncuesta.Otra,
                cliente: (1000 + i).ToString()));

            List<CandidataEncuesta> elegidas = d.Where(x => x.Elegida != null).Select(x => x.Elegida).ToList();
            List<KeyValuePair<CandidataEncuesta, MotivoDescarteEncuesta>> fuera = d.SelectMany(x => x.Descartes).ToList();
            Assert.AreEqual(72, elegidas.Count);
            Assert.AreEqual(5, elegidas.Count(e => e.Clase == ClaseCandidataEncuesta.ProblemaResuelto));
            Assert.AreEqual(0, elegidas.Count(e => e.Clase == ClaseCandidataEncuesta.Otra));
            Assert.AreEqual(28, fuera.Count);
            Assert.IsTrue(fuera.All(f => f.Value == MotivoDescarteEncuesta.TopeDiario));
            Assert.AreEqual(25, fuera.Count(f => f.Key.Clase == ClaseCandidataEncuesta.Otra));
        }

        [TestMethod]
        public void TopeDiario_AIgualdadDeClase_GanaQuienHaceMasQueNoSeLePreguntaPorEseTema()
        {
            var historial = new Dictionary<string, List<EncuestaHistorial>>(StringComparer.OrdinalIgnoreCase)
            {
                ["1001"] = new List<EncuestaHistorial>
                {
                    Historial(400, TemaEncuesta.Vendedor, "PA", cliente: "1001"), Historial(500, TemaEncuesta.PreparacionEntrega, cliente: "1001")
                },
                ["1002"] = new List<EncuestaHistorial> { Historial(500, TemaEncuesta.InformacionTecnica, cliente: "1002") }
            };

            // Tope 1 (por debajo del mínimo del parámetro, pero la regla es pura): el 1002 nunca ha tenido una de entrega; el 1001 hace 500 días.
            List<DecisionEncuestaCliente> d = DiaConClientes(2, 1, i => Candidata(TemaEncuesta.PreparacionEntrega, cliente: (1000 + i).ToString()), historial);

            Assert.AreEqual("1002", d.Single(x => x.Elegida != null).Elegida.Cliente);
            Assert.AreEqual("1001", d.Single(x => x.Elegida == null).Descartes.Single().Key.Cliente);
        }

        [TestMethod]
        public void TopeDiario_EsDeterminista()
        {
            Func<int, CandidataEncuesta> candidata = i => Candidata(TemaEncuesta.PreparacionEntrega, cliente: (1000 + i).ToString());

            string[] a = DiaConClientes(90, 70, candidata).Where(x => x.Elegida != null).Select(x => x.Elegida.Cliente).OrderBy(x => x).ToArray();
            string[] b = DiaConClientes(90, 70, candidata).Where(x => x.Elegida != null).Select(x => x.Elegida.Cliente).OrderBy(x => x).ToArray();

            CollectionAssert.AreEqual(a, b);
            Assert.AreEqual("1001", a.First());
        }

        [TestMethod]
        public void TopeDiario_Aplicar_DevuelveCuantasQuita()
        {
            var decisiones = Enumerable.Range(1, 5).Select(i => new DecisionEncuestaCliente
            {
                Elegida = Candidata(TemaEncuesta.PreparacionEntrega, cliente: i.ToString())
            }).ToList();

            Assert.AreEqual(2, ReglaTopeDiarioEncuestas.Aplicar(decisiones, 3));
            Assert.AreEqual(3, decisiones.Count(x => x.Elegida != null));
            Assert.AreEqual(0, ReglaTopeDiarioEncuestas.Aplicar(decisiones, 0), "Tope 0: sin tope");
        }
    }
}
