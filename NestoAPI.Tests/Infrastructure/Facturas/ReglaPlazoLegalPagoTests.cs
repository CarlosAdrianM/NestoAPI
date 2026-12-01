using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Infraestructure.Facturas;

namespace NestoAPI.Tests.Infrastructure.Facturas
{
    /// <summary>
    /// Carlos 01/12/26 (Ley 3/2004, art. 4): plazo legal de pago de 60 días desde la entrega. Criterio prudente: del albarán más
    /// antiguo de la factura al último vencimiento.
    /// </summary>
    [TestClass]
    public class ReglaPlazoLegalPagoTests
    {
        private static readonly DateTime FACTURA = new DateTime(2026, 11, 30);

        private static AlbaranEntregado Albaran(int numero, DateTime fecha) => new AlbaranEntregado { Albaran = numero, Fecha = fecha };

        [TestMethod]
        public void Evaluar_60DiasJustos_NoSupera()
        {
            PlazoLegalPago p = ReglaPlazoLegalPago.Evaluar("12345", "0", new[] { Albaran(1, new DateTime(2026, 11, 1)) },
                new[] { new DateTime(2026, 12, 31) }, FACTURA, "60D");

            Assert.IsTrue(p.Calculable);
            Assert.AreEqual(60, p.Dias);
            Assert.IsFalse(p.Supera);
            Assert.AreEqual(0, p.DiasDeExceso);
        }

        [TestMethod]
        public void Evaluar_61Dias_Supera()
        {
            PlazoLegalPago p = ReglaPlazoLegalPago.Evaluar("12345", "0", new[] { Albaran(1, new DateTime(2026, 11, 1)) },
                new[] { new DateTime(2027, 1, 1) }, FACTURA, "60D");

            Assert.AreEqual(61, p.Dias);
            Assert.IsTrue(p.Supera);
            Assert.AreEqual(1, p.DiasDeExceso);
            StringAssert.Contains(p.Texto, "supera en 1 día el máximo legal de 60 días");
        }

        [TestMethod]
        public void Evaluar_VariosAlbaranesYVencimientos_DelMasAntiguoAlUltimo_YElTexto()
        {
            PlazoLegalPago p = ReglaPlazoLegalPago.Evaluar("12345", "0",
                new[] { Albaran(732400, new DateTime(2026, 11, 20)), Albaran(732380, new DateTime(2026, 11, 3)), Albaran(732390, new DateTime(2026, 11, 10)) },
                new[] { new DateTime(2027, 1, 20), new DateTime(2026, 12, 20) }, FACTURA, "30/60", "RCB");

            Assert.AreEqual(732380, p.AlbaranMasAntiguo);
            Assert.AreEqual(new DateTime(2026, 11, 3), p.FechaEntregaMasAntigua);
            Assert.AreEqual(new DateTime(2027, 1, 20), p.UltimoVencimiento);
            Assert.AreEqual(78, p.Dias);
            Assert.AreEqual(18, p.DiasDeExceso);
            Assert.IsTrue(p.Supera);
            CollectionAssert.AreEqual(new[] { new DateTime(2026, 12, 20), new DateTime(2027, 1, 20) }, p.Vencimientos.ToArray());
            Assert.AreEqual("El cliente 12345/0 pagaría a 78 días de la entrega más antigua (albarán 732380 del 03/11/2026, último vencimiento 20/01/2027): " +
                "supera en 18 días el máximo legal de 60 días desde la entrega (Ley 3/2004).", p.Texto);
        }

        [DataTestMethod]
        [DataRow("CONTADO")]
        [DataRow("CR ")]
        [DataRow("PRE")]
        public void Evaluar_Contado_NuncaSupera(string plazos)
        {
            PlazoLegalPago p = ReglaPlazoLegalPago.Evaluar("12345", "0", new[] { Albaran(1, new DateTime(2026, 6, 1)) },
                new[] { new DateTime(2027, 1, 1) }, FACTURA, plazos);

            Assert.IsTrue(p.Calculable);
            Assert.IsFalse(p.Supera);
            StringAssert.Contains(p.Texto, "contado");
        }

        [TestMethod]
        public void Evaluar_VenceConLaFactura_NoSuperaAunqueElAlbaranSeaViejo()
        {
            PlazoLegalPago p = ReglaPlazoLegalPago.Evaluar("12345", "0", new[] { Albaran(1, new DateTime(2026, 8, 1)) },
                new[] { FACTURA }, FACTURA, "1D");

            Assert.IsTrue(p.Calculable);
            Assert.IsFalse(p.Supera);
        }

        [TestMethod]
        public void Evaluar_SinAlbaranes_NoCalculable_NoSupera()
        {
            PlazoLegalPago p = ReglaPlazoLegalPago.Evaluar("12345", "0", new AlbaranEntregado[0], new[] { new DateTime(2027, 6, 1) }, FACTURA, "90D");

            Assert.IsFalse(p.Calculable);
            Assert.IsFalse(p.Supera);
            StringAssert.Contains(p.Texto, "no hay albaranes");
        }

        [TestMethod]
        public void Evaluar_SinVencimientos_NoCalculable_NoSupera()
        {
            PlazoLegalPago p = ReglaPlazoLegalPago.Evaluar("12345", "0", new[] { Albaran(1, new DateTime(2026, 11, 1)) }, null, FACTURA, "XX");

            Assert.IsFalse(p.Calculable);
            Assert.IsFalse(p.Supera);
            StringAssert.Contains(p.Texto, "vencimientos");
        }

        // ----- Vencimientos previstos -----

        private static DatosPlazosPago Plazos(int plazos, int diasPrimero, int diasEntre = 0, int mesesPrimero = 0, int mesesEntre = 0, bool senal = false)
            => new DatosPlazosPago { Numero = "X", NumeroPlazos = plazos, DiasPrimerPlazo = diasPrimero, DiasEntrePlazos = diasEntre, MesesPrimerPlazo = mesesPrimero, MesesEntrePlazos = mesesEntre, Senal = senal };

        [TestMethod]
        public void Vencimientos_TresPlazos_DesdeLaFechaDeLaFactura()
        {
            List<DateTime> v = CalculadoraVencimientosPrevistos.Calcular("1", FACTURA, Plazos(3, 30, 30), false, new DateTime(2026, 10, 1), null);

            CollectionAssert.AreEqual(new[] { new DateTime(2026, 12, 30), new DateTime(2027, 1, 29), new DateTime(2027, 2, 28) }, v.ToArray());
        }

        [TestMethod]
        public void Vencimientos_PorMeses()
        {
            List<DateTime> v = CalculadoraVencimientosPrevistos.Calcular("1", FACTURA, Plazos(2, 0, 0, 1, 1), false, null, null);

            CollectionAssert.AreEqual(new[] { new DateTime(2026, 12, 30), new DateTime(2027, 1, 30) }, v.ToArray());
        }

        [TestMethod]
        public void Vencimientos_FijarPrimerVto_ElDelPedido()
        {
            List<DateTime> v = CalculadoraVencimientosPrevistos.Calcular("1", FACTURA, Plazos(2, 30, 30), true, new DateTime(2027, 2, 15), null);

            CollectionAssert.AreEqual(new[] { new DateTime(2027, 2, 15), new DateTime(2027, 3, 17) }, v.ToArray());
        }

        [TestMethod]
        public void Vencimientos_Empresa2_ElPrimeroDelPedido_SinPrimerVto_NoCalculables()
        {
            Assert.AreEqual(new DateTime(2027, 1, 5), CalculadoraVencimientosPrevistos.Calcular("2", FACTURA, Plazos(1, 30), false, new DateTime(2027, 1, 5), null).Single());
            Assert.AreEqual(0, CalculadoraVencimientosPrevistos.Calcular("2", FACTURA, Plazos(1, 30), false, null, null).Count);
        }

        [TestMethod]
        public void Vencimientos_Senal_ElSegundoEnLaFechaDelPrimero()
        {
            List<DateTime> v = CalculadoraVencimientosPrevistos.Calcular("1", FACTURA, Plazos(3, 0, 30, senal: true), false, null, null);

            CollectionAssert.AreEqual(new[] { FACTURA, FACTURA, FACTURA.AddDays(30) }, v.ToArray());
        }

        [TestMethod]
        public void Vencimientos_DiasDePago_CadaUnoAjustado()
        {
            // 30/11 + 30 = 30/12 → días de pago 5 y 20 → 05/01; el segundo: 05/01 + 30 = 04/02 → 05/02.
            List<DateTime> v = CalculadoraVencimientosPrevistos.Calcular("1", FACTURA, Plazos(2, 30, 30), false, null, new[] { 5, 20 });

            CollectionAssert.AreEqual(new[] { new DateTime(2027, 1, 5), new DateTime(2027, 2, 5) }, v.ToArray());
        }

        [TestMethod]
        public void Vencimientos_EfectosAMano_QueSumanElTotal_SusFechas()
        {
            var efectos = new[]
            {
                new EfectoPrevisto { Vencimiento = new DateTime(2027, 3, 1), Importe = 60m },
                new EfectoPrevisto { Vencimiento = new DateTime(2027, 2, 1), Importe = 40m }
            };

            CollectionAssert.AreEqual(new[] { new DateTime(2027, 2, 1), new DateTime(2027, 3, 1) },
                CalculadoraVencimientosPrevistos.Calcular("1", FACTURA, Plazos(1, 30), false, null, null, 100m, efectos).ToArray());
            Assert.AreEqual(new DateTime(2026, 12, 30),
                CalculadoraVencimientosPrevistos.Calcular("1", FACTURA, Plazos(1, 30), false, null, null, 150m, efectos).Single(),
                "si no suman el total, el procedimiento no los usa");
        }

        [TestMethod]
        public void Vencimientos_SinPlazos_Vacio()
        {
            Assert.AreEqual(0, CalculadoraVencimientosPrevistos.Calcular("1", FACTURA, null, false, null, null).Count);
        }

        [DataTestMethod]
        [DataRow(2026, 12, 3, 2026, 12, 5)]
        [DataRow(2026, 12, 5, 2026, 12, 5)]
        [DataRow(2026, 12, 21, 2027, 1, 5)]
        public void AjustarDiasPago_SiguienteDiaDePago(int a, int m, int d, int ea, int em, int ed)
        {
            Assert.AreEqual(new DateTime(ea, em, ed), CalculadoraVencimientosPrevistos.AjustarDiasPago(new DateTime(a, m, d), new[] { 20, 5 }));
        }

        [TestMethod]
        public void AjustarDiasPago_Dia31EnUnMesDe30_ElUltimo()
        {
            Assert.AreEqual(new DateTime(2026, 11, 30), CalculadoraVencimientosPrevistos.AjustarDiasPago(new DateTime(2026, 11, 20), new[] { 31 }));
            Assert.AreEqual(new DateTime(2026, 11, 20), CalculadoraVencimientosPrevistos.AjustarDiasPago(new DateTime(2026, 11, 20), null));
        }

        // ----- Contraste con los procedimientos reales (01/12/26) -----

        [TestMethod]
        public void PrimerVencimiento_PrimeroLosMesesYDespuesLosDias()
        {
            // prdCalcularFechaPrimerVto: 31/01 + 1 mes = 28/02, + 30 días = 30/03. Al revés (días y luego meses) saldría 02/04.
            DateTime primero = CalculadoraVencimientosPrevistos.PrimerVencimiento(new DateTime(2027, 1, 31), Plazos(1, 30, mesesPrimero: 1), null);

            Assert.AreEqual(new DateTime(2027, 3, 30), primero);
        }

        [TestMethod]
        public void Vencimientos_Senal_ElPrimeroEsLaFechaSinSumarNiAjustar()
        {
            // Con señal, prdCalcularFechaPrimerVto devuelve la fecha tal cual aunque el plazo tenga días y el cliente días de pago;
            // el segundo no suma nada y sí se ajusta (prdCrearFacturaVta llama a prdAjustarDíasPagoCliente).
            List<DateTime> v = CalculadoraVencimientosPrevistos.Calcular("1", FACTURA, Plazos(3, 30, 30, senal: true), false, null, new[] { 5 });

            CollectionAssert.AreEqual(new[] { FACTURA, new DateTime(2026, 12, 5), new DateTime(2027, 1, 5) }, v.ToArray());
        }

        [TestMethod]
        public void Vencimientos_PrimerVencimientoFijadoAnteriorALaFactura_LaFechaDeLaFactura()
        {
            List<DateTime> v = CalculadoraVencimientosPrevistos.Calcular("1", FACTURA, Plazos(2, 30, 30), true, new DateTime(2026, 10, 1), null);

            CollectionAssert.AreEqual(new[] { FACTURA, FACTURA.AddDays(30) }, v.ToArray());
        }

        [TestMethod]
        public void Vencimientos_ElPrimeroConLosDiasDePagoDeLaFicha_LosDemasConLosDelPedido()
        {
            // 30/11 + 30 = 30/12: ficha (cobro de la ficha) día 10 → 10/01; los siguientes, con el día 25 del contacto de cobro del pedido.
            List<DateTime> v = CalculadoraVencimientosPrevistos.Calcular("1", FACTURA, Plazos(2, 30, 30), false, null, new[] { 25 },
                diasPagoPrimerVencimiento: new[] { 10 });

            CollectionAssert.AreEqual(new[] { new DateTime(2027, 1, 10), new DateTime(2027, 2, 25) }, v.ToArray());
        }

        [TestMethod]
        public void AjustarDiasPago_SegundoDiaQueElMesNoTiene_PasaAlPrimerDiaDelMesSiguiente()
        {
            // Días 15 y 31, 20/11: el 31 no existe en noviembre (solo se recorta el PRIMER día de pago) → el 15 de diciembre, no el 30/11.
            Assert.AreEqual(new DateTime(2026, 12, 15), CalculadoraVencimientosPrevistos.AjustarDiasPago(new DateTime(2026, 11, 20), new[] { 15, 31 }));
            // Días 10 y 30 en febrero: el 15/02 → 10/03.
            Assert.AreEqual(new DateTime(2027, 3, 10), CalculadoraVencimientosPrevistos.AjustarDiasPago(new DateTime(2027, 2, 15), new[] { 10, 30 }));
        }

        [TestMethod]
        public void AjustarDiasPago_PrimerDiaQueElMesNoTiene_ElUltimoDelMes()
        {
            Assert.AreEqual(new DateTime(2027, 2, 28), CalculadoraVencimientosPrevistos.AjustarDiasPago(new DateTime(2027, 2, 15), new[] { 30 }));
            Assert.AreEqual(new DateTime(2028, 2, 29), CalculadoraVencimientosPrevistos.AjustarDiasPago(new DateTime(2028, 2, 15), new[] { 31 }));
        }

        [TestMethod]
        public void AjustarDiasPago_DespuesDelUltimoDia_ElPrimerDiaSinRecortar_SaltaFebrero()
        {
            // Día 30 y el 31/01: no cabe en enero; se avanza hasta un día 30 → febrero no lo tiene → 30/03 (así lo hace el procedimiento).
            Assert.AreEqual(new DateTime(2027, 3, 30), CalculadoraVencimientosPrevistos.AjustarDiasPago(new DateTime(2027, 1, 31), new[] { 30 }));
            // Y lo normal: días 5 y 20, el 25/01 → 05/02.
            Assert.AreEqual(new DateTime(2027, 2, 5), CalculadoraVencimientosPrevistos.AjustarDiasPago(new DateTime(2027, 1, 25), new[] { 5, 20 }));
        }
    }
}
