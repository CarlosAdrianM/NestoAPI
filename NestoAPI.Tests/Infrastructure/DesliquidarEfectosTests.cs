using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Controllers;
using NestoAPI.Infraestructure;
using NestoAPI.Infraestructure.Exceptions;
using NestoAPI.Infraestructure.ExtractosCliente;
using NestoAPI.Infraestructure.Seguridad;
using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Security.Claims;
using System.Security.Principal;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Web.Http;
using System.Web.Http.Controllers;
using System.Web.Http.Results;

namespace NestoAPI.Tests.Infrastructure
{
    /// <summary>
    /// Sugerencia 1714 (17/12/26): «Desliquidar» del Extracto de Cliente. La regla pura (qué liquidación, si el procedimiento se puede
    /// equivocar, remesas, asiento, reservas, pendientes y postcondición), el servicio con un repositorio en memoria, el controlador
    /// (permisos y códigos) y que prdDesliquidar solo se lance desde su núcleo.
    /// </summary>
    [TestClass]
    public class DesliquidarEfectosTests
    {
        private static readonly DateTime HOY = new DateTime(2026, 12, 17);

        // ===================== Datos de prueba =====================

        private static MovimientoDesliquidar Mov(int numOrden, decimal importe, decimal pendiente, int? remesa = null, string documento = null) =>
            new MovimientoDesliquidar
            {
                NumOrden = numOrden,
                Cliente = "31517",
                Contacto = "0",
                Fecha = new DateTime(2026, 12, 10),
                TipoApunte = importe >= 0 ? "2" : "3",
                Documento = documento ?? "NV" + numOrden,
                Efecto = "1",
                Concepto = "Movimiento " + numOrden,
                Importe = importe,
                ImportePdte = pendiente,
                Remesa = remesa
            };

        /// <summary>Las dos filas que deja prdLiquidar: (a, b, x) y (b, a, −x).</summary>
        private static IEnumerable<FilaLiquidacionCliente> Liquidacion(int a, int b, decimal importeDeA, int? asiento = null)
        {
            yield return new FilaLiquidacionCliente { NumOrden = a, NumOrdenLiq = b, Fecha = new DateTime(2026, 12, 14), Importe = importeDeA, Asiento = asiento };
            yield return new FilaLiquidacionCliente { NumOrden = b, NumOrdenLiq = a, Fecha = new DateTime(2026, 12, 14), Importe = -importeDeA, Asiento = asiento };
        }

        private static DatosDesliquidar Datos(int movimiento, IEnumerable<MovimientoDesliquidar> movimientos, IEnumerable<FilaLiquidacionCliente> filas,
            IEnumerable<ApunteAsientoLiquidacion> apuntes = null, IEnumerable<ReservaCobroDesliquidar> reservas = null)
        {
            List<FilaLiquidacionCliente> lista = filas.ToList();
            return new DatosDesliquidar
            {
                Empresa = "1",
                Movimiento = movimiento,
                Movimientos = movimientos.ToDictionary(m => m.NumOrden),
                Filas = lista,
                FilasDeLosAsientos = lista.Where(f => f.Asiento.HasValue).ToList(),
                Apuntes = (apuntes ?? Enumerable.Empty<ApunteAsientoLiquidacion>()).ToList(),
                Reservas = (reservas ?? Enumerable.Empty<ReservaCobroDesliquidar>()).ToList(),
                Hoy = HOY
            };
        }

        private static IEnumerable<ApunteAsientoLiquidacion> AsientoLiq(int asiento, decimal importe, DateTime? fecha = null, string diario = "_LIQ")
        {
            DateTime f = fecha ?? new DateTime(2026, 12, 14);
            yield return new ApunteAsientoLiquidacion { Asiento = asiento, Diario = diario, Cuenta = "43000000", Debe = 0, Haber = importe, Fecha = f };
            yield return new ApunteAsientoLiquidacion { Asiento = asiento, Diario = diario, Cuenta = "43100000", Debe = importe, Haber = 0, Fecha = f };
        }

        // Factura 100 (pendiente 0) pagada entera con un cobro de −100 (pendiente 0): el caso de siempre.
        private static DatosDesliquidar FacturaYCobro(int pedido = 100, int? asiento = null, IEnumerable<ApunteAsientoLiquidacion> apuntes = null,
            int? remesaFactura = null, int? remesaCobro = null, IEnumerable<ReservaCobroDesliquidar> reservas = null) =>
            Datos(pedido, new[] { Mov(100, 100, 0, remesaFactura), Mov(200, -100, 0, remesaCobro) }, Liquidacion(100, 200, 100, asiento), apuntes, reservas);

        // ===================== LA REGLA: lo de siempre =====================

        [TestMethod]
        public void Analizar_FacturaPagadaConUnCobro_UnaLiquidacionQueSePuedeDeshacer()
        {
            List<LiquidacionDeshacerDTO> l = ReglaDesliquidar.Analizar(FacturaYCobro());

            Assert.AreEqual(1, l.Count);
            Assert.AreEqual(200, l[0].Con);
            Assert.AreEqual(100M, l[0].Importe);
            Assert.AreEqual(0M, l[0].PendienteMovimientoAntes);
            Assert.AreEqual(100M, l[0].PendienteMovimientoDespues);
            Assert.AreEqual(0M, l[0].PendienteConAntes);
            Assert.AreEqual(-100M, l[0].PendienteConDespues);
            Assert.IsTrue(l[0].SePuede, l[0].Motivo);
            Assert.AreEqual(100, l[0].LlamarPor);
            Assert.AreEqual("Se deshará la liquidación del 14/12/2026 entre el movimiento 100 (NV100) y el 200 (NV200): el 100 pasará de 0,00 € a " +
                "100,00 € pendientes y el 200 de 0,00 € a -100,00 €.", l[0].Resumen);
        }

        [TestMethod]
        public void Analizar_DesdeElCobro_ImporteConSuSigno()
        {
            LiquidacionDeshacerDTO l = ReglaDesliquidar.Analizar(FacturaYCobro(pedido: 200)).Single();

            Assert.AreEqual(100, l.Con);
            Assert.AreEqual(-100M, l.Importe);
            Assert.AreEqual(-100M, l.PendienteMovimientoDespues);
            Assert.AreEqual(100M, l.PendienteConDespues);
            Assert.AreEqual(200, l.LlamarPor);
        }

        [TestMethod]
        public void Analizar_LiquidacionParcial_ElMayorRecuperaSoloLoLiquidado()
        {
            // Factura de 150 con un cobro de −100: queda 50 en la factura. Filas (100, 200, 100) y (200, 100, −100).
            DatosDesliquidar d = Datos(100, new[] { Mov(100, 150, 50), Mov(200, -100, 0) }, Liquidacion(100, 200, 100));

            LiquidacionDeshacerDTO l = ReglaDesliquidar.Analizar(d).Single();

            Assert.AreEqual(150M, l.PendienteMovimientoDespues);
            Assert.AreEqual(-100M, l.PendienteConDespues);
            Assert.IsTrue(l.SePuede, l.Motivo);
        }

        [TestMethod]
        public void Analizar_SinLiquidaciones_ListaVacia()
        {
            Assert.AreEqual(0, ReglaDesliquidar.Analizar(Datos(100, new[] { Mov(100, 100, 100) }, new FilaLiquidacionCliente[0])).Count);
        }

        [TestMethod]
        public void Analizar_MovimientoQueNoEstaEnLosDatos_ListaVacia()
        {
            Assert.AreEqual(0, ReglaDesliquidar.Analizar(Datos(999, new[] { Mov(100, 100, 0) }, Liquidacion(100, 200, 100))).Count);
            Assert.AreEqual(0, ReglaDesliquidar.Analizar(null).Count);
        }

        [TestMethod]
        public void Analizar_SoloLaFilaDeVuelta_ComoLaHaceElProcedimiento()
        {
            // Dato antiguo con una sola fila (200, 100, −100): el procedimiento, llamado con el 100, la encuentra por [Nº Orden Liq].
            DatosDesliquidar d = Datos(100, new[] { Mov(100, 100, 0), Mov(200, -100, 0) }, Liquidacion(100, 200, 100).Skip(1));

            LiquidacionDeshacerDTO l = ReglaDesliquidar.Analizar(d).Single();

            Assert.AreEqual(100M, l.Importe);
            Assert.IsTrue(l.SePuede, l.Motivo);
            Assert.AreEqual(100, l.LlamarPor);
        }

        // ===================== Trampa 1: el procedimiento coge UNA cualquiera =====================

        [TestMethod]
        public void Analizar_FacturaPagadaConDosCobros_SeLlamaPorCadaCobroNoPorLaFactura()
        {
            // Factura 150 = cobro −100 + cobro −50. Por la factura, el procedimiento podría coger cualquiera de las dos.
            DatosDesliquidar d = Datos(100, new[] { Mov(100, 150, 0), Mov(200, -100, 0), Mov(300, -50, 0) },
                Liquidacion(100, 200, 100).Concat(Liquidacion(100, 300, 50)));

            List<LiquidacionDeshacerDTO> l = ReglaDesliquidar.Analizar(d);

            Assert.AreEqual(2, l.Count);
            Assert.AreEqual(200, l[0].LlamarPor, "Por el cobro 200, que solo tiene esa");
            Assert.AreEqual(300, l[1].LlamarPor);
            Assert.IsTrue(l.All(x => x.SePuede));
            Assert.AreEqual(100M, l[0].PendienteMovimientoDespues);
            Assert.AreEqual(50M, l[1].PendienteMovimientoDespues);
        }

        [TestMethod]
        public void Analizar_LosDosExtremosConMasLiquidaciones_NoSePuedeYDiceQuePodriaDeshacerOtra()
        {
            // 100 liquidada con 200 y 300; 200 también con 400: ni por el 100 ni por el 200 es seguro.
            DatosDesliquidar d = Datos(100, new[] { Mov(100, 150, 0), Mov(200, -150, 0), Mov(300, -50, 0), Mov(400, 50, 0) },
                Liquidacion(100, 200, 100).Concat(Liquidacion(100, 300, 50)).Concat(Liquidacion(200, 400, -50)));

            LiquidacionDeshacerDTO l = ReglaDesliquidar.Analizar(d).Single(x => x.Con == 200);

            Assert.IsFalse(l.SePuede);
            Assert.IsNull(l.LlamarPor);
            StringAssert.Contains(l.Motivo, "el 100 y el 200, tienen más liquidaciones");
            StringAssert.Contains(l.Motivo, "podría deshacer otra");
        }

        [TestMethod]
        public void PuedeLlamarsePor_BuscaPrimeroPorNumOrdenYLuegoPorNumOrdenLiq()
        {
            List<FilaLiquidacionCliente> filas = Liquidacion(100, 200, 100).Concat(Liquidacion(100, 300, 50)).ToList();

            Assert.IsFalse(ReglaDesliquidar.PuedeLlamarsePor(100, 200, filas), "El 100 tiene dos filas propias");
            Assert.IsTrue(ReglaDesliquidar.PuedeLlamarsePor(200, 100, filas));
            Assert.IsFalse(ReglaDesliquidar.PuedeLlamarsePor(200, 300, filas), "Resuelve otra pareja");

            // Sin fila propia: la de [Nº Orden Liq], si es una.
            List<FilaLiquidacionCliente> soloIda = new[] { new FilaLiquidacionCliente { NumOrden = 100, NumOrdenLiq = 200, Importe = 1 } }.ToList();
            Assert.IsTrue(ReglaDesliquidar.PuedeLlamarsePor(200, 100, soloIda));
            soloIda.Add(new FilaLiquidacionCliente { NumOrden = 300, NumOrdenLiq = 200, Importe = 1 });
            Assert.IsFalse(ReglaDesliquidar.PuedeLlamarsePor(200, 100, soloIda), "Dos por [Nº Orden Liq]: ambiguo");
            Assert.IsFalse(ReglaDesliquidar.PuedeLlamarsePor(200, 100, null));
        }

        [TestMethod]
        public void PuedeLlamarsePor_ConFilaPropiaDeOtraParejaNoMiraLaColumnaLiq()
        {
            // El 200 tiene su fila (200, 400) y la pareja con el 100 solo como (100, 200): el procedimiento cogería la del 400.
            var filas = new List<FilaLiquidacionCliente>
            {
                new FilaLiquidacionCliente { NumOrden = 100, NumOrdenLiq = 200, Importe = 10 },
                new FilaLiquidacionCliente { NumOrden = 200, NumOrdenLiq = 400, Importe = 5 }
            };
            Assert.IsFalse(ReglaDesliquidar.PuedeLlamarsePor(200, 100, filas));
            Assert.IsTrue(ReglaDesliquidar.PuedeLlamarsePor(100, 200, filas));
        }

        [TestMethod]
        public void Analizar_FilasRepetidasDeLaMismaPareja_NoSePuede()
        {
            List<FilaLiquidacionCliente> filas = Liquidacion(100, 200, 50).Concat(Liquidacion(100, 200, 50)).ToList();
            DatosDesliquidar d = Datos(100, new[] { Mov(100, 100, 0), Mov(200, -100, 0) }, filas);

            LiquidacionDeshacerDTO l = ReglaDesliquidar.Analizar(d).Single();

            Assert.IsFalse(l.SePuede);
            StringAssert.Contains(l.Motivo, "está apuntada más de una vez");
            Assert.IsNull(l.LlamarPor);
        }

        [TestMethod]
        public void Analizar_LasDosFilasNoCuadran_NoSePuede()
        {
            var filas = new List<FilaLiquidacionCliente>
            {
                new FilaLiquidacionCliente { NumOrden = 100, NumOrdenLiq = 200, Importe = 100 },
                new FilaLiquidacionCliente { NumOrden = 200, NumOrdenLiq = 100, Importe = -90 }
            };
            LiquidacionDeshacerDTO l = ReglaDesliquidar.Analizar(Datos(100, new[] { Mov(100, 100, 0), Mov(200, -100, 0) }, filas)).Single();

            Assert.IsFalse(l.SePuede);
            StringAssert.Contains(l.Motivo, "no cuadran entre sí");
        }

        [TestMethod]
        public void Analizar_ElOtroMovimientoYaNoExiste_NoSePuede()
        {
            LiquidacionDeshacerDTO l = ReglaDesliquidar.Analizar(Datos(100, new[] { Mov(100, 100, 0) }, Liquidacion(100, 200, 100))).Single();

            Assert.IsFalse(l.SePuede);
            StringAssert.Contains(l.Motivo, "El movimiento 200 ya no está en el extracto");
            Assert.IsNull(l.PendienteConDespues);
        }

        // ===================== Trampa 3: remesas, en los dos =====================

        [TestMethod]
        public void Analizar_RemesadoCualquieraDeLosDos_NoSePuedeYLoDiceDeUsted()
        {
            LiquidacionDeshacerDTO porLaFactura = ReglaDesliquidar.Analizar(FacturaYCobro(remesaFactura: 4567)).Single();
            LiquidacionDeshacerDTO porElCobro = ReglaDesliquidar.Analizar(FacturaYCobro(remesaCobro: 4567)).Single();

            Assert.IsFalse(porLaFactura.SePuede);
            Assert.AreEqual("El movimiento 100 está en la remesa 4567: no se puede desliquidar un efecto remesado.", porLaFactura.Motivo);
            Assert.IsFalse(porElCobro.SePuede, "El procedimiento solo mira el movimiento con el que se le llama");
            StringAssert.Contains(porElCobro.Motivo, "El movimiento 200 está en la remesa 4567");
        }

        // ===================== Trampa 2: el asiento que se borra entero =====================

        [TestMethod]
        public void Analizar_ConSuAsientoDeDosApuntes_SePuedeYDiceQueLoBorra()
        {
            LiquidacionDeshacerDTO l = ReglaDesliquidar.Analizar(FacturaYCobro(asiento: 777, apuntes: AsientoLiq(777, 100))).Single();

            Assert.IsTrue(l.SePuede, l.Motivo);
            Assert.AreEqual(777, l.Asiento);
            Assert.AreEqual(2, l.ApuntesAsiento);
            Assert.AreEqual(100M, l.ImporteAsiento);
            StringAssert.EndsWith(l.Resumen, " Se borrará el asiento 777 de Contabilidad (2 apuntes por 100,00 €).");
        }

        [TestMethod]
        public void Analizar_AsientoQueYaNoEsta_SePuedeYNoBorraNada()
        {
            LiquidacionDeshacerDTO l = ReglaDesliquidar.Analizar(FacturaYCobro(asiento: 777)).Single();

            Assert.IsTrue(l.SePuede, l.Motivo);
            StringAssert.EndsWith(l.Resumen, "El asiento 777 de la liquidación ya no está en Contabilidad: no se borra nada.");
        }

        [TestMethod]
        public void Analizar_AsientoConUnApunteDeOtroDiario_NoSePuede()
        {
            IEnumerable<ApunteAsientoLiquidacion> apuntes = AsientoLiq(777, 100).Concat(new[]
            {
                new ApunteAsientoLiquidacion { Asiento = 777, Diario = "_Caja", Debe = 100, Fecha = new DateTime(2026, 12, 14) }
            });
            LiquidacionDeshacerDTO l = ReglaDesliquidar.Analizar(FacturaYCobro(asiento: 777, apuntes: apuntes)).Single();

            Assert.IsFalse(l.SePuede);
            StringAssert.StartsWith(l.Motivo, "El asiento 777 tiene 3 apuntes y no todos son de esta liquidación");
        }

        [TestMethod]
        public void Analizar_AsientoConOtroImporte_NoSePuede()
        {
            LiquidacionDeshacerDTO l = ReglaDesliquidar.Analizar(FacturaYCobro(asiento: 777, apuntes: AsientoLiq(777, 90))).Single();

            Assert.IsFalse(l.SePuede);
            StringAssert.Contains(l.Motivo, "no todos son de esta liquidación (diario _LIQ por 100,00 €)");
        }

        [TestMethod]
        public void Analizar_AsientoDeOtroDiario_NoSePuede()
        {
            LiquidacionDeshacerDTO l = ReglaDesliquidar.Analizar(FacturaYCobro(asiento: 777, apuntes: AsientoLiq(777, 100, diario: "_FRAVTA"))).Single();

            Assert.IsFalse(l.SePuede);
        }

        [TestMethod]
        public void Analizar_AsientoCompartidoConOtraLiquidacion_NoSePuede()
        {
            DatosDesliquidar d = FacturaYCobro(asiento: 777, apuntes: AsientoLiq(777, 100));
            d.FilasDeLosAsientos.AddRange(Liquidacion(500, 600, 30, 777));

            LiquidacionDeshacerDTO l = ReglaDesliquidar.Analizar(d).Single();

            Assert.IsFalse(l.SePuede);
            StringAssert.StartsWith(l.Motivo, "El asiento 777 también es de otras liquidaciones (500-600)");
        }

        [TestMethod]
        public void Analizar_AsientoDeOtroEjercicio_NoSePuede()
        {
            LiquidacionDeshacerDTO l = ReglaDesliquidar.Analizar(FacturaYCobro(asiento: 777, apuntes: AsientoLiq(777, 100, new DateTime(2025, 12, 30)))).Single();

            Assert.IsFalse(l.SePuede);
            StringAssert.StartsWith(l.Motivo, "El asiento 777 es del ejercicio 2025, que ya está cerrado");
        }

        [TestMethod]
        public void MotivoAsiento_HaberNegativoComoLoDejaPrdLiquidar_Cuadra()
        {
            // PreContabilidad lleva Haber = importe y Haber = −importe; |Debe − Haber| es el importe en los dos.
            var apuntes = new List<ApunteAsientoLiquidacion>
            {
                new ApunteAsientoLiquidacion { Asiento = 1, Diario = "_LIQ  ", Haber = 100, Fecha = HOY },
                new ApunteAsientoLiquidacion { Asiento = 1, Diario = "_liq", Haber = -100, Fecha = HOY }
            };
            Assert.IsNull(ReglaDesliquidar.MotivoAsiento(1, apuntes, -100, 1, 2, null, HOY));
        }

        // ===================== Trampa 5: cobros reservados =====================

        [TestMethod]
        public void Analizar_EfectoConReservaViva_NoSePuede()
        {
            var reserva = new ReservaCobroDesliquidar { Id = 9, Estado = "Reservado", NumOrdenCobro = 900, NumOrdenEfecto = 100 };
            LiquidacionDeshacerDTO l = ReglaDesliquidar.Analizar(FacturaYCobro(reservas: new[] { reserva })).Single();

            Assert.IsFalse(l.SePuede);
            StringAssert.Contains(l.Motivo, "El movimiento 100 tiene un cobro reservado vivo (reserva 9, cobro 900 para el efecto 100)");
            StringAssert.Contains(l.Motivo, "Pida antes a Administración que la libere");
        }

        [TestMethod]
        public void MotivosReservas_AvisadaTambienEsViva_LiberadaNo()
        {
            var avisada = new ReservaCobroDesliquidar { Id = 9, Estado = "Avisado ", NumOrdenCobro = 200, NumOrdenEfecto = 50 };
            var liberada = new ReservaCobroDesliquidar { Id = 10, Estado = "Liberado", NumOrdenCobro = 200, NumOrdenEfecto = 100 };

            Assert.AreEqual(1, ReglaDesliquidar.MotivosReservas(new[] { avisada }, 100, 200).Count);
            Assert.AreEqual(0, ReglaDesliquidar.MotivosReservas(new[] { liberada }, 100, 200).Count);
            Assert.AreEqual(0, ReglaDesliquidar.MotivosReservas(null, 100, 200).Count);
        }

        [TestMethod]
        public void MotivosReservas_LaLiquidacionDelCobroConSuImpagado_NoSeDeshaceDesdeAqui()
        {
            var liquidada = new ReservaCobroDesliquidar { Id = 9, Estado = "Liquidado", NumOrdenCobro = 200, NumOrdenEfecto = 50, NumOrdenImpagado = 100 };
            var enParte = new ReservaCobroDesliquidar { Id = 8, Estado = "LiquidadoEnParte", NumOrdenCobro = 200, NumOrdenEfecto = 50, NumOrdenGastos = 100 };

            StringAssert.StartsWith(ReglaDesliquidar.MotivosReservas(new[] { liquidada }, 100, 200).Single(), "Esta liquidación cerró el cobro reservado 9");
            Assert.AreEqual(1, ReglaDesliquidar.MotivosReservas(new[] { enParte }, 200, 100).Count);
            Assert.AreEqual(0, ReglaDesliquidar.MotivosReservas(new[] { liquidada }, 100, 300).Count, "Otra liquidación del impagado sí");
        }

        // ===================== Pendientes imposibles =====================

        [TestMethod]
        public void PendienteImposible_MasQueSuImporteOSignoCambiado()
        {
            Assert.IsFalse(ReglaDesliquidar.PendienteImposible(0, 100));
            Assert.IsFalse(ReglaDesliquidar.PendienteImposible(100, 100));
            Assert.IsFalse(ReglaDesliquidar.PendienteImposible(-40, -100));
            Assert.IsTrue(ReglaDesliquidar.PendienteImposible(100.01M, 100));
            Assert.IsTrue(ReglaDesliquidar.PendienteImposible(-1, 100));
            Assert.IsTrue(ReglaDesliquidar.PendienteImposible(1, -100));
            Assert.IsTrue(ReglaDesliquidar.PendienteImposible(1, 0));
            Assert.IsFalse(ReglaDesliquidar.PendienteImposible(0, 0));
        }

        [TestMethod]
        public void Analizar_QuedariaConMasPendienteQueSuImporte_NoSePuede()
        {
            // La factura ya tiene 100 pendientes (alguien la tocó): al devolverle 100 quedaría con 200 de 100.
            DatosDesliquidar d = Datos(100, new[] { Mov(100, 100, 100), Mov(200, -100, 0) }, Liquidacion(100, 200, 100));

            LiquidacionDeshacerDTO l = ReglaDesliquidar.Analizar(d).Single();

            Assert.IsFalse(l.SePuede);
            StringAssert.Contains(l.Motivo, "El movimiento 100 quedaría con 200,00 € pendientes y su importe es 100,00 €");
        }

        // ===================== Elegir =====================

        [TestMethod]
        public void Elegir_SinCon_UnaSola_EsaYConVarias_HayQueElegir()
        {
            var una = new List<LiquidacionDeshacerDTO> { new LiquidacionDeshacerDTO { Con = 200 } };
            var dos = new List<LiquidacionDeshacerDTO> { new LiquidacionDeshacerDTO { Con = 200 }, new LiquidacionDeshacerDTO { Con = 300 } };

            Assert.AreEqual(200, ReglaDesliquidar.Elegir(100, una, null, out string c1, out _).Con);
            Assert.IsNull(c1);
            Assert.IsNull(ReglaDesliquidar.Elegir(100, dos, null, out string c2, out string m2));
            Assert.AreEqual(ReglaDesliquidar.CODIGO_HAY_QUE_ELEGIR, c2);
            Assert.AreEqual("El movimiento 100 está liquidado con 2 movimientos (200, 300): elija cuál quiere deshacer.", m2);
            Assert.AreEqual(300, ReglaDesliquidar.Elegir(100, dos, 300, out _, out _).Con);
        }

        [TestMethod]
        public void Elegir_ConQueNoEsta_YSinLiquidaciones()
        {
            var dos = new List<LiquidacionDeshacerDTO> { new LiquidacionDeshacerDTO { Con = 200 } };

            Assert.IsNull(ReglaDesliquidar.Elegir(100, dos, 999, out string c1, out string m1));
            Assert.AreEqual(ReglaDesliquidar.CODIGO_NO_LIQUIDADO_CON, c1);
            Assert.AreEqual("El movimiento 100 no está liquidado con el 999.", m1);
            Assert.IsNull(ReglaDesliquidar.Elegir(100, new List<LiquidacionDeshacerDTO>(), null, out string c2, out string m2));
            Assert.AreEqual(ReglaDesliquidar.CODIGO_SIN_LIQUIDACIONES, c2);
            Assert.AreEqual("El movimiento 100 no está liquidado con ningún otro: no hay nada que deshacer.", m2);
        }

        // ===================== Postcondición =====================

        private static LiquidacionDeshacerDTO Hecha() => ReglaDesliquidar.Analizar(FacturaYCobro()).Single();

        [TestMethod]
        public void Postcondicion_TodoCuadra_Null()
        {
            Assert.IsNull(ReglaDesliquidar.MotivoPostcondicion(Hecha(), 0, Mov(100, 100, 100), Mov(200, -100, -100)));
        }

        [TestMethod]
        public void Postcondicion_QuedaLaFilaOUnPendienteDistintoOMovimientoQueFalta_Motivo()
        {
            StringAssert.Contains(ReglaDesliquidar.MotivoPostcondicion(Hecha(), 1, Mov(100, 100, 100), Mov(200, -100, -100)), "sigue en LiquidacionesClientes");
            StringAssert.Contains(ReglaDesliquidar.MotivoPostcondicion(Hecha(), 0, Mov(100, 100, 50), Mov(200, -100, -100)),
                "el movimiento 100 ha quedado con 50,00 € pendientes en vez de 100,00 €");
            StringAssert.Contains(ReglaDesliquidar.MotivoPostcondicion(Hecha(), 0, Mov(100, 100, 100), Mov(200, -100, 0)), "el movimiento 200 ha quedado");
            StringAssert.Contains(ReglaDesliquidar.MotivoPostcondicion(Hecha(), 0, null, Mov(200, -100, -100)), "no se encuentra el movimiento 100");
        }

        [TestMethod]
        public void Postcondicion_PendienteQueSePasaDeSuImporte_Motivo()
        {
            // El importe del movimiento cambió entre medias (el pendiente es el esperado, pero ya no cabe).
            StringAssert.Contains(ReglaDesliquidar.MotivoPostcondicion(Hecha(), 0, Mov(100, 80, 100), Mov(200, -100, -100)),
                "quedaría con 100,00 € pendientes y su importe es 80,00 €");
            StringAssert.Contains(ReglaDesliquidar.MotivoPostcondicion(Hecha(), 0, Mov(100, 100, 100), Mov(200, 50, -100)), "el movimiento 200 quedaría");
        }

        [TestMethod]
        public void MismaLiquidacion_ComparaImportePendientesYAsiento()
        {
            LiquidacionDeshacerDTO a = Hecha();
            Assert.IsTrue(ReglaDesliquidar.MismaLiquidacion(a, Hecha()));
            LiquidacionDeshacerDTO b = Hecha();
            b.PendienteConAntes = -5;
            Assert.IsFalse(ReglaDesliquidar.MismaLiquidacion(a, b));
            Assert.IsFalse(ReglaDesliquidar.MismaLiquidacion(a, null));
        }

        // ===================== El servicio (repositorio en memoria) =====================

        /// <summary>Un repositorio en memoria que hace lo que prdDesliquidar con la fila que encuentra.</summary>
        private sealed class RepositorioEnMemoria : IRepositorioDesliquidar
        {
            public DatosDesliquidar Datos;
            public readonly List<int> LlamadasProcedimiento = new List<int>();
            public readonly List<string> Rastros = new List<string>();
            public readonly List<int> Bloqueados = new List<int>();
            public Exception FalloProcedimiento;
            public Action AntesDeVolverALeer;
            public bool Deshecho;
            private int lecturas;

            public Task<DatosDesliquidar> Leer(string empresa, int movimiento)
            {
                lecturas++;
                if (lecturas == 2)
                {
                    AntesDeVolverALeer?.Invoke();
                }
                if (Datos == null || !Datos.Movimientos.ContainsKey(movimiento))
                {
                    return Task.FromResult<DatosDesliquidar>(null);
                }
                var copia = new DatosDesliquidar
                {
                    Empresa = Datos.Empresa,
                    Movimiento = movimiento,
                    Movimientos = Datos.Movimientos.Values.Select(m => (MovimientoDesliquidar)MemberwiseCopia(m)).ToDictionary(m => m.NumOrden),
                    Filas = Datos.Filas.ToList(),
                    FilasDeLosAsientos = Datos.FilasDeLosAsientos.ToList(),
                    Apuntes = Datos.Apuntes.ToList(),
                    Reservas = Datos.Reservas.ToList(),
                    Hoy = HOY
                };
                return Task.FromResult(copia);
            }

            private static object MemberwiseCopia(MovimientoDesliquidar m) => new MovimientoDesliquidar
            {
                NumOrden = m.NumOrden, Cliente = m.Cliente, Contacto = m.Contacto, Fecha = m.Fecha, TipoApunte = m.TipoApunte,
                Documento = m.Documento, Efecto = m.Efecto, Concepto = m.Concepto, Importe = m.Importe, ImportePdte = m.ImportePdte, Remesa = m.Remesa
            };

            public async Task TodoONada(string operacion, Func<Task> cuerpo, Func<Task<string>> postcondicion)
            {
                await cuerpo();
                string motivo = await postcondicion();
                if (motivo != null)
                {
                    Deshecho = true;
                    throw new PostcondicionIncumplidaException(operacion, motivo);
                }
            }

            public Task Bloquear(string empresa, IEnumerable<int> numOrdenes)
            {
                Bloqueados.AddRange(numOrdenes);
                return Task.CompletedTask;
            }

            public Task Desliquidar(string empresa, int numOrden)
            {
                LlamadasProcedimiento.Add(numOrden);
                if (FalloProcedimiento != null)
                {
                    throw FalloProcedimiento;
                }
                // Lo que hace prdDesliquidar.
                FilaLiquidacionCliente fila = Datos.Filas.FirstOrDefault(f => f.NumOrden == numOrden);
                bool signo = fila == null;
                fila = fila ?? Datos.Filas.First(f => f.NumOrdenLiq == numOrden);
                int destino = signo ? fila.NumOrden : fila.NumOrdenLiq;
                decimal importe = signo ? -fila.Importe : fila.Importe;
                Datos.Movimientos[numOrden].ImportePdte += importe;
                Datos.Movimientos[destino].ImportePdte -= importe;
                Datos.Filas.RemoveAll(f => (f.NumOrden == numOrden && f.NumOrdenLiq == destino) || (f.NumOrden == destino && f.NumOrdenLiq == numOrden));
                return Task.CompletedTask;
            }

            public Task<int> FilasDeLaPareja(string empresa, int uno, int otro)
                => Task.FromResult(Datos.Filas.Count(f => (f.NumOrden == uno && f.NumOrdenLiq == otro) || (f.NumOrden == otro && f.NumOrdenLiq == uno)));

            public Task<MovimientoDesliquidar> LeerMovimiento(string empresa, int numOrden)
                => Task.FromResult(Datos.Movimientos.TryGetValue(numOrden, out MovimientoDesliquidar m) ? m : null);

            public Task ApuntarRastro(string anterior, string nuevo, string usuario)
            {
                Rastros.Add(usuario + "|" + anterior + "|" + nuevo);
                return Task.CompletedTask;
            }
        }

        private static async Task<NestoBusinessException> Lanza(Func<Task> accion)
        {
            try
            {
                await accion();
            }
            catch (NestoBusinessException ex)
            {
                return ex;
            }
            Assert.Fail("Se esperaba un NestoBusinessException");
            return null;
        }

        [TestMethod]
        public async Task Servicio_Ensayo_NoTocaNadaYDevuelveLasLiquidaciones()
        {
            var repo = new RepositorioEnMemoria { Datos = FacturaYCobro() };

            ResultadoDesliquidarDTO r = await new ServicioDesliquidarEfectos(repo).Desliquidar(new DesliquidarRequest { Empresa = "1", Movimiento = 100 }, "Laura");

            Assert.IsTrue(r.Ensayo);
            Assert.IsFalse(r.Hecho);
            Assert.AreEqual(200, r.Elegida);
            Assert.AreEqual(1, r.Liquidaciones.Count);
            StringAssert.StartsWith(r.Mensaje, "Se deshará la liquidación");
            Assert.AreEqual(0, repo.LlamadasProcedimiento.Count);
            Assert.AreEqual(0, repo.Rastros.Count);
        }

        [TestMethod]
        public async Task Servicio_EnsayoConVarias_HayQueElegirYNoHayElegida()
        {
            var repo = new RepositorioEnMemoria
            {
                Datos = Datos(100, new[] { Mov(100, 150, 0), Mov(200, -100, 0), Mov(300, -50, 0) }, Liquidacion(100, 200, 100).Concat(Liquidacion(100, 300, 50)))
            };

            ResultadoDesliquidarDTO r = await new ServicioDesliquidarEfectos(repo).Desliquidar(new DesliquidarRequest { Empresa = "1", Movimiento = 100 }, "Laura");

            Assert.IsTrue(r.HayQueElegir);
            Assert.IsNull(r.Elegida);
            Assert.AreEqual(2, r.Liquidaciones.Count);
            StringAssert.Contains(r.Mensaje, "elija cuál quiere deshacer");
        }

        [TestMethod]
        public async Task Servicio_EnsayoSinLiquidaciones_LoDice()
        {
            var repo = new RepositorioEnMemoria { Datos = Datos(100, new[] { Mov(100, 100, 100) }, new FilaLiquidacionCliente[0]) };

            ResultadoDesliquidarDTO r = await new ServicioDesliquidarEfectos(repo).Desliquidar(new DesliquidarRequest { Empresa = "1", Movimiento = 100 }, "Laura");

            Assert.AreEqual(0, r.Liquidaciones.Count);
            Assert.AreEqual("El movimiento 100 no está liquidado con ningún otro: no hay nada que deshacer.", r.Mensaje);
        }

        [TestMethod]
        public async Task Servicio_EnsayoDeUnaQueNoSePuede_DiceElMotivo()
        {
            var repo = new RepositorioEnMemoria { Datos = FacturaYCobro(remesaCobro: 12) };

            ResultadoDesliquidarDTO r = await new ServicioDesliquidarEfectos(repo).Desliquidar(new DesliquidarRequest { Empresa = "1", Movimiento = 100 }, "Laura");

            StringAssert.StartsWith(r.Mensaje, "No se puede deshacer la liquidación con el movimiento 200: El movimiento 200 está en la remesa 12");
        }

        [TestMethod]
        public async Task Servicio_MovimientoQueNoExiste_404()
        {
            var repo = new RepositorioEnMemoria { Datos = FacturaYCobro() };

            NestoBusinessException ex = await Lanza(() => new ServicioDesliquidarEfectos(repo).Desliquidar(new DesliquidarRequest { Empresa = "1", Movimiento = 5 }, "Laura"));

            Assert.AreEqual(HttpStatusCode.NotFound, ex.StatusCode);
            Assert.AreEqual("No existe el movimiento 5 en el extracto de la empresa 1.", ex.Message);
        }

        [TestMethod]
        public async Task Servicio_DeVerdad_DeshaceLaElegidaConRastroYBloqueo()
        {
            var repo = new RepositorioEnMemoria
            {
                Datos = Datos(100, new[] { Mov(100, 150, 0), Mov(200, -100, 0), Mov(300, -50, 0) }, Liquidacion(100, 200, 100).Concat(Liquidacion(100, 300, 50)))
            };

            ResultadoDesliquidarDTO r = await new ServicioDesliquidarEfectos(repo)
                .Desliquidar(new DesliquidarRequest { Empresa = "1", Movimiento = 100, Con = 300, Ensayo = false }, "NUEVAVISION\\Laura");

            Assert.IsTrue(r.Hecho);
            CollectionAssert.AreEqual(new[] { 300 }, repo.LlamadasProcedimiento, "Por el 300: por el 100 el procedimiento podría coger la del 200");
            CollectionAssert.AreEquivalent(new[] { 100, 300 }, repo.Bloqueados);
            Assert.AreEqual(50M, repo.Datos.Movimientos[100].ImportePdte);
            Assert.AreEqual(-50M, repo.Datos.Movimientos[300].ImportePdte);
            Assert.AreEqual(0M, repo.Datos.Movimientos[200].ImportePdte, "La otra liquidación no se toca");
            Assert.AreEqual(2, repo.Datos.Filas.Count);
            Assert.AreEqual(1, repo.Rastros.Count);
            StringAssert.StartsWith(repo.Rastros[0], "NUEVAVISION\\Laura|{\"Empresa\":\"1\",\"Movimiento\":100,\"Con\":300");
            Assert.AreEqual("Liquidación deshecha: el movimiento 100 queda con 50,00 € pendientes y el 300 con -50,00 €.", r.Mensaje);
        }

        [TestMethod]
        public async Task Servicio_DeVerdadConVariasSinCon_409HayQueElegir()
        {
            var repo = new RepositorioEnMemoria
            {
                Datos = Datos(100, new[] { Mov(100, 150, 0), Mov(200, -100, 0), Mov(300, -50, 0) }, Liquidacion(100, 200, 100).Concat(Liquidacion(100, 300, 50)))
            };

            NestoBusinessException ex = await Lanza(() => new ServicioDesliquidarEfectos(repo).Desliquidar(
                new DesliquidarRequest { Empresa = "1", Movimiento = 100, Ensayo = false }, "Laura"));

            Assert.AreEqual(HttpStatusCode.Conflict, ex.StatusCode);
            Assert.AreEqual(ReglaDesliquidar.CODIGO_HAY_QUE_ELEGIR, ex.Context.ErrorCode);
            Assert.AreEqual(0, repo.LlamadasProcedimiento.Count);
        }

        [TestMethod]
        public async Task Servicio_DeVerdadSinLiquidaciones_409()
        {
            var repo = new RepositorioEnMemoria { Datos = Datos(100, new[] { Mov(100, 100, 100) }, new FilaLiquidacionCliente[0]) };

            NestoBusinessException ex = await Lanza(() => new ServicioDesliquidarEfectos(repo).Desliquidar(
                new DesliquidarRequest { Empresa = "1", Movimiento = 100, Ensayo = false }, "Laura"));

            Assert.AreEqual(ReglaDesliquidar.CODIGO_SIN_LIQUIDACIONES, ex.Context.ErrorCode);
        }

        [TestMethod]
        public async Task Servicio_DeVerdadDeUnaQueNoSePuede_409SinLlamarAlProcedimiento()
        {
            var repo = new RepositorioEnMemoria { Datos = FacturaYCobro(remesaFactura: 4) };

            NestoBusinessException ex = await Lanza(() => new ServicioDesliquidarEfectos(repo).Desliquidar(
                new DesliquidarRequest { Empresa = "1", Movimiento = 100, Ensayo = false }, "Laura"));

            Assert.AreEqual(HttpStatusCode.Conflict, ex.StatusCode);
            Assert.AreEqual(ReglaDesliquidar.CODIGO_NO_SE_PUEDE, ex.Context.ErrorCode);
            StringAssert.StartsWith(ex.Message, "No se puede deshacer la liquidación del movimiento 100 con el 200: El movimiento 100 está en la remesa 4");
            Assert.AreEqual(0, repo.LlamadasProcedimiento.Count);
        }

        [TestMethod]
        public async Task Servicio_AlgoCambiaEntreElEnsayoYElBloqueo_409YNoSeLlama()
        {
            var repo = new RepositorioEnMemoria { Datos = FacturaYCobro() };
            // Otra persona cambia el cobro (sigue pudiéndose deshacer, pero ya no es lo que se enseñó).
            repo.AntesDeVolverALeer = () =>
            {
                repo.Datos.Movimientos[200].Importe = -200;
                repo.Datos.Movimientos[200].ImportePdte = -5;
            };

            NestoBusinessException ex = await Lanza(() => new ServicioDesliquidarEfectos(repo).Desliquidar(
                new DesliquidarRequest { Empresa = "1", Movimiento = 100, Ensayo = false }, "Laura"));

            Assert.AreEqual(ReglaDesliquidar.CODIGO_HA_CAMBIADO, ex.Context.ErrorCode);
            StringAssert.Contains(ex.Message, "ha cambiado mientras tanto");
            Assert.AreEqual(0, repo.LlamadasProcedimiento.Count);
        }

        [TestMethod]
        public async Task Servicio_LaRemesanEntreElEnsayoYElBloqueo_409ConElMotivo()
        {
            var repo = new RepositorioEnMemoria { Datos = FacturaYCobro() };
            repo.AntesDeVolverALeer = () => repo.Datos.Movimientos[100].Remesa = 77;

            NestoBusinessException ex = await Lanza(() => new ServicioDesliquidarEfectos(repo).Desliquidar(
                new DesliquidarRequest { Empresa = "1", Movimiento = 100, Ensayo = false }, "Laura"));

            StringAssert.Contains(ex.Message, "está en la remesa 77");
        }

        [TestMethod]
        public async Task Servicio_ElProcedimientoFalla_409SinRuidoDeTransacciones()
        {
            var repo = new RepositorioEnMemoria { Datos = FacturaYCobro(), FalloProcedimiento = SqlExceptionCon((50000, "No se pueden desliquidar efectos remesados"), (3902, "La solicitud COMMIT TRANSACTION no tiene la correspondiente BEGIN TRANSACTION.")) };

            NestoBusinessException ex = await Lanza(() => new ServicioDesliquidarEfectos(repo).Desliquidar(
                new DesliquidarRequest { Empresa = "1", Movimiento = 100, Ensayo = false }, "Laura"));

            Assert.AreEqual(HttpStatusCode.Conflict, ex.StatusCode);
            Assert.AreEqual("No se ha podido desliquidar: No se pueden desliquidar efectos remesados. No se ha cambiado nada.", ex.Message);
            Assert.AreEqual(0, repo.Rastros.Count);
        }

        [TestMethod]
        public async Task Servicio_ElProcedimientoNoDejaLoQueSeEsperaba_PostcondicionDeshace()
        {
            var repo = new RepositorioEnMemoria { Datos = FacturaYCobro() };
            // El procedimiento «olvida» devolver el pendiente del otro: la fila desaparece, pero el 200 sigue a 0.
            repo.FalloProcedimiento = null;
            var envoltorio = new RepositorioQueNoDevuelveElOtro(repo);

            await Assert.ThrowsExceptionAsync<PostcondicionIncumplidaException>(() => new ServicioDesliquidarEfectos(envoltorio).Desliquidar(
                new DesliquidarRequest { Empresa = "1", Movimiento = 100, Ensayo = false }, "Laura"));
            Assert.IsTrue(repo.Deshecho);
        }

        private sealed class RepositorioQueNoDevuelveElOtro : IRepositorioDesliquidar
        {
            private readonly RepositorioEnMemoria r;
            public RepositorioQueNoDevuelveElOtro(RepositorioEnMemoria r) { this.r = r; }
            public Task<DatosDesliquidar> Leer(string empresa, int movimiento) => r.Leer(empresa, movimiento);
            public Task TodoONada(string operacion, Func<Task> cuerpo, Func<Task<string>> postcondicion) => r.TodoONada(operacion, cuerpo, postcondicion);
            public Task Bloquear(string empresa, IEnumerable<int> numOrdenes) => r.Bloquear(empresa, numOrdenes);
            public async Task Desliquidar(string empresa, int numOrden)
            {
                await r.Desliquidar(empresa, numOrden);
                r.Datos.Movimientos[200].ImportePdte = 0;
            }
            public Task<int> FilasDeLaPareja(string empresa, int uno, int otro) => r.FilasDeLaPareja(empresa, uno, otro);
            public Task<MovimientoDesliquidar> LeerMovimiento(string empresa, int numOrden) => r.LeerMovimiento(empresa, numOrden);
            public Task ApuntarRastro(string anterior, string nuevo, string usuario) => r.ApuntarRastro(anterior, nuevo, usuario);
        }

        /// <summary>Un SqlException con esos errores (no tiene constructor público).</summary>
        internal static System.Data.SqlClient.SqlException SqlExceptionCon(params (int Numero, string Mensaje)[] errores)
        {
            // El mismo helper de reflexión que ErroresTriggerSqlTests.
            ConstructorInfo ctorError = typeof(System.Data.SqlClient.SqlError).GetConstructors(BindingFlags.NonPublic | BindingFlags.Instance)
                .OrderBy(c => c.GetParameters().Length)
                .First(c => c.GetParameters().Length >= 7 && c.GetParameters()[0].ParameterType == typeof(int));
            var coleccion = (System.Data.SqlClient.SqlErrorCollection)Activator.CreateInstance(typeof(System.Data.SqlClient.SqlErrorCollection), nonPublic: true);
            MethodInfo anadir = typeof(System.Data.SqlClient.SqlErrorCollection).GetMethod("Add", BindingFlags.NonPublic | BindingFlags.Instance);
            foreach ((int numero, string mensaje) in errores)
            {
                object[] args = ctorError.GetParameters().Select((p, i) =>
                {
                    if (i == 0) return (object)numero;
                    if (p.ParameterType == typeof(string)) return p.Name == "errorMessage" ? mensaje : "test";
                    if (p.ParameterType == typeof(byte)) return (byte)0;
                    if (p.ParameterType == typeof(int)) return 0;
                    if (p.ParameterType == typeof(uint)) return 0u;
                    return null;
                }).ToArray();
                _ = anadir.Invoke(coleccion, new object[] { ctorError.Invoke(args) });
            }
            MethodInfo crear = typeof(System.Data.SqlClient.SqlException).GetMethod("CreateException", BindingFlags.NonPublic | BindingFlags.Static, null,
                new[] { typeof(System.Data.SqlClient.SqlErrorCollection), typeof(string) }, null);
            return (System.Data.SqlClient.SqlException)crear.Invoke(null, new object[] { coleccion, "11.0.0" });
        }

        // ===================== El controlador =====================

        private static IPrincipal Empleado()
        {
            var identidad = new ClaimsIdentity("Bearer");
            identidad.AddClaim(new Claim(ClaimTypes.Name, "NUEVAVISION\\Laura"));
            identidad.AddClaim(new Claim("IsEmployee", "true"));
            return new ClaimsPrincipal(identidad);
        }

        private static IPrincipal ClienteTienda()
        {
            var identidad = new ClaimsIdentity("Bearer");
            identidad.AddClaim(new Claim(ClaimTypes.Name, "cliente@ejemplo.es"));
            identidad.AddClaim(new Claim("cliente", "15191"));
            return new ClaimsPrincipal(identidad);
        }

        private static ExtractosClienteController Controlador(IRepositorioDesliquidar repo)
        {
            var c = new ExtractosClienteController(A.Fake<IServicioCorreoElectronico>(), A.Fake<NVEntities>()) { RepositorioDesliquidar = repo };
            c.RequestContext = new HttpRequestContext { Principal = Empleado() };
            return c;
        }

        [TestMethod]
        public void Controlador_Desliquidar_ConAuthorizeYCerradoAClientesTienda()
        {
            MethodInfo accion = typeof(ExtractosClienteController).GetMethod(nameof(ExtractosClienteController.Desliquidar));

            Assert.IsTrue(accion.GetCustomAttributes(typeof(AuthorizeAttribute), true).Any());
            Assert.IsTrue(accion.GetCustomAttributes(typeof(CerradoAClientesTiendaAttribute), true).Any());
            Assert.IsFalse(accion.GetCustomAttributes(typeof(AbiertoAClientesTiendaAttribute), true).Any());
        }

        [TestMethod]
        public void Controlador_Desliquidar_TokenDeClienteDeLaTienda403YEmpleadoPasa()
        {
            MethodInfo accion = typeof(ExtractosClienteController).GetMethod(nameof(ExtractosClienteController.Desliquidar));

            HttpResponseMessage cliente = PasarPorElFiltro(accion, ClienteTienda());
            Assert.IsNotNull(cliente);
            Assert.AreEqual(HttpStatusCode.Forbidden, cliente.StatusCode);
            Assert.IsNull(PasarPorElFiltro(accion, Empleado()), "Cualquier empleado: los mismos permisos que Liquidar");
        }

        [TestMethod]
        public void Controlador_Liquidar_CerradoAClientesDeLaTienda_EmpleadoComoSiempre()
        {
            // Carlos 17/12/26: Liquidar también se cierra a los clientes de la tienda (antes, un token con claim «cliente» pasaba el
            // [Authorize]); a los empleados no les cambia nada. El filtro va en la acción, no en el controlador (los GET siguen abiertos).
            MethodInfo accion = typeof(ExtractosClienteController).GetMethod(nameof(ExtractosClienteController.Liquidar));

            Assert.IsTrue(accion.GetCustomAttributes(typeof(AuthorizeAttribute), true).Any());
            Assert.IsTrue(accion.GetCustomAttributes(typeof(CerradoAClientesTiendaAttribute), true).Any());
            Assert.IsFalse(typeof(ExtractosClienteController).GetCustomAttributes(typeof(CerradoAClientesTiendaAttribute), true).Any());
            HttpResponseMessage cliente = PasarPorElFiltro(accion, ClienteTienda());
            Assert.IsNotNull(cliente);
            Assert.AreEqual(HttpStatusCode.Forbidden, cliente.StatusCode);
            Assert.IsNull(PasarPorElFiltro(accion, Empleado()), "Un empleado pasa como antes");
        }

        private static HttpResponseMessage PasarPorElFiltro(MethodInfo accion, IPrincipal usuario)
        {
            var config = new HttpConfiguration();
            var request = new HttpRequestMessage(HttpMethod.Post, "https://api.nuevavision.es/api/ExtractosCliente/Desliquidar");
            request.SetConfiguration(config);
            var descriptor = new HttpControllerDescriptor(config, "ExtractosCliente", typeof(ExtractosClienteController));
            var contextoControlador = new HttpControllerContext
            {
                Configuration = config,
                Request = request,
                RequestContext = new HttpRequestContext { Principal = usuario, Configuration = config },
                ControllerDescriptor = descriptor
            };
            var contexto = new HttpActionContext(contextoControlador, new ReflectedHttpActionDescriptor(descriptor, accion));
            new CerradoAClientesTiendaAttribute().OnAuthorization(contexto);
            return contexto.Response;
        }

        [TestMethod]
        public async Task Controlador_SinEmpresaOMovimientoOConInvalido_400()
        {
            var repo = new RepositorioEnMemoria { Datos = FacturaYCobro() };

            Assert.IsInstanceOfType(await Controlador(repo).Desliquidar(null), typeof(BadRequestErrorMessageResult));
            Assert.IsInstanceOfType(await Controlador(repo).Desliquidar(new DesliquidarRequest { Movimiento = 100 }), typeof(BadRequestErrorMessageResult));
            Assert.IsInstanceOfType(await Controlador(repo).Desliquidar(new DesliquidarRequest { Empresa = "1" }), typeof(BadRequestErrorMessageResult));
            Assert.IsInstanceOfType(await Controlador(repo).Desliquidar(new DesliquidarRequest { Empresa = "1", Movimiento = 100, Con = 100 }),
                typeof(BadRequestErrorMessageResult));
        }

        [TestMethod]
        public async Task Controlador_EnsayoPorDefecto_200SinTocarNada()
        {
            var repo = new RepositorioEnMemoria { Datos = FacturaYCobro() };

            IHttpActionResult r = await Controlador(repo).Desliquidar(new DesliquidarRequest { Empresa = "1", Movimiento = 100 });

            var ok = r as OkNegotiatedContentResult<ResultadoDesliquidarDTO>;
            Assert.IsNotNull(ok);
            Assert.IsTrue(ok.Content.Ensayo);
            Assert.AreEqual(0, repo.LlamadasProcedimiento.Count);
        }

        [TestMethod]
        public async Task Controlador_404Y409ConMessageYCodigo()
        {
            var repo = new RepositorioEnMemoria { Datos = FacturaYCobro(remesaFactura: 3) };

            var noExiste = await Controlador(repo).Desliquidar(new DesliquidarRequest { Empresa = "1", Movimiento = 5 })
                as NegotiatedContentResult<ExtractosClienteController.ErrorDesliquidar>;
            var conflicto = await Controlador(repo).Desliquidar(new DesliquidarRequest { Empresa = "1", Movimiento = 100, Ensayo = false })
                as NegotiatedContentResult<ExtractosClienteController.ErrorDesliquidar>;

            Assert.AreEqual(HttpStatusCode.NotFound, noExiste.StatusCode);
            Assert.AreEqual(HttpStatusCode.Conflict, conflicto.StatusCode);
            Assert.AreEqual(ReglaDesliquidar.CODIGO_NO_SE_PUEDE, conflicto.Content.Codigo);
            StringAssert.Contains(conflicto.Content.Message, "remesa 3");
        }

        [TestMethod]
        public async Task Controlador_DeVerdad_200HechoConElUsuarioDelToken()
        {
            var repo = new RepositorioEnMemoria { Datos = FacturaYCobro() };

            var ok = await Controlador(repo).Desliquidar(new DesliquidarRequest { Empresa = "1", Movimiento = 100, Ensayo = false })
                as OkNegotiatedContentResult<ResultadoDesliquidarDTO>;

            Assert.IsTrue(ok.Content.Hecho);
            StringAssert.StartsWith(repo.Rastros.Single(), "NUEVAVISION\\Laura|");
        }

        [TestMethod]
        public async Task Controlador_PostcondicionIncumplida_500ConElMotivo()
        {
            var repo = new RepositorioEnMemoria { Datos = FacturaYCobro() };

            var r = await Controlador(new RepositorioQueNoDevuelveElOtro(repo)).Desliquidar(new DesliquidarRequest { Empresa = "1", Movimiento = 100, Ensayo = false })
                as NegotiatedContentResult<ExtractosClienteController.ErrorDesliquidar>;

            Assert.AreEqual(HttpStatusCode.InternalServerError, r.StatusCode);
            StringAssert.StartsWith(r.Content.Message, "No se ha desliquidado. ");
            StringAssert.Contains(r.Content.Message, "No se ha guardado nada.");
        }

        // ===================== Un solo call site =====================

        [TestMethod]
        public void SoloElNucleo_LanzaPrdDesliquidar()
        {
            string carpeta = null;
            for (DirectoryInfo d = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory); d != null; d = d.Parent)
            {
                if (File.Exists(Path.Combine(d.FullName, "NestoAPI.sln")))
                {
                    carpeta = Path.Combine(d.FullName, "NestoAPI");
                    break;
                }
            }
            if (carpeta == null)
            {
                Assert.Inconclusive("No se encuentra el código fuente de NestoAPI.");
            }
            var patron = new Regex(@"EXEC\s+(@\w+\s*=\s*)?prdDesliquidar", RegexOptions.IgnoreCase);
            string[] ficheros = Directory.GetFiles(carpeta, "*.cs", SearchOption.AllDirectories)
                .Where(f => !f.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar))
                .Where(f => patron.IsMatch(File.ReadAllText(f)))
                .Select(Path.GetFileName)
                .ToArray();

            CollectionAssert.AreEqual(new[] { "ProcedimientoDesliquidar.cs" }, ficheros, string.Join(", ", ficheros));
        }
    }
}
