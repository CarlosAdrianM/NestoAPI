using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Controllers;
using NestoAPI.Infraestructure.PedidosVenta;
using NestoAPI.Models;
using NestoAPI.Models.PedidosVenta;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Web.Http.Results;

namespace NestoAPI.Tests.Infrastructure.PedidosVenta
{
    /// <summary>
    /// Prepagos (Carlos 17/12/26): un prepago nuevo, o sin facturar al que le cambia la cuenta, no se guarda con una cuenta que no existe o
    /// anulada (PlanCuentas.Estado &lt; 0). Lo guardado que no cambia, como siempre; los cobros automáticos se guardan y se avisa por ELMAH.
    /// </summary>
    [TestClass]
    public class CuentaPrepagoTests
    {
        private static PrepagoDTO Dto(string cuenta, string concepto = "Transferencia", decimal importe = 100m, string origen = null, string factura = null)
            => new PrepagoDTO { CuentaContable = cuenta, ConceptoAdicional = concepto, Importe = importe, Origen = origen, Factura = factura };

        private static Prepago Guardado(string cuenta, string concepto = "Transferencia", string factura = null)
            => new Prepago { CuentaContable = cuenta, ConceptoAdicional = concepto, Importe = 100m, Factura = factura };

        private static readonly List<CuentaPlanPrepago> Plan = new List<CuentaPlanPrepago>
        {
            new CuentaPlanPrepago { Cuenta = "55500049       ", Nombre = "Amazon UK      ", Estado = -1 },
            new CuentaPlanPrepago { Cuenta = "57200013", Nombre = "Caixabank", Estado = 0 },
            new CuentaPlanPrepago { Cuenta = "57200014", Nombre = "Otra", Estado = 1 }
        };

        // ----- Qué se mira -----

        [TestMethod]
        public void AComprobar_ElNuevoYElQueCambiaDeCuenta_NoElQueNoCambiaNiElFacturadoNiSinCuenta()
        {
            var nuevo = Dto("55500049", "Nuevo");
            var igual = Dto("55500049 ", "Igual");
            var cambia = Dto("57200013", "Cambia");
            var facturado = Dto("55500049", "Facturado", factura: "NV26/1");
            var sinCuenta = Dto("  ", "SinCuenta");

            List<PrepagoDTO> r = ReglaCuentaPrepago.AComprobar(new[] { nuevo, igual, cambia, facturado, sinCuenta, null },
                new[] { Guardado("55500049       ", "Igual"), Guardado("55500049", "Cambia") });

            CollectionAssert.AreEqual(new[] { nuevo, cambia }, r);
        }

        [TestMethod]
        public void AComprobar_SinPrepagos_Nada()
        {
            Assert.AreEqual(0, ReglaCuentaPrepago.AComprobar(null, null).Count);
            Assert.AreEqual(0, ReglaCuentaPrepago.AComprobar(new List<PrepagoDTO>(), new[] { Guardado("55500049") }).Count);
        }

        [TestMethod]
        public void AComprobar_ElGuardadoYaFacturadoConElMismoConcepto_NoCuentaComoGuardado()
        {
            var nuevo = Dto("55500049");

            CollectionAssert.AreEqual(new[] { nuevo }, ReglaCuentaPrepago.AComprobar(new[] { nuevo }, new[] { Guardado("55500049", factura: "NV26/1") }));
        }

        // ----- Qué se decide -----

        [TestMethod]
        public void Decidir_Anulada_400ConLaCuentaYSuNombre()
        {
            ResultadoCuentasPrepago r = ReglaCuentaPrepago.Decidir(new[] { Dto("55500049") }, Plan, "1");

            Assert.AreEqual("La cuenta 55500049 (Amazon UK) del prepago «Transferencia» está anulada en el plan de cuentas: elija otra cuenta para el prepago.",
                r.Motivo);
            Assert.AreEqual(0, r.AvisosAutomaticos.Count);
        }

        [TestMethod]
        public void Decidir_NoExiste_400ConLaEmpresa_YSinConceptoElImporte()
        {
            ResultadoCuentasPrepago r = ReglaCuentaPrepago.Decidir(new[] { Dto("5720001", concepto: " ", importe: 1234.5m) }, Plan, "1 ");

            Assert.AreEqual("La cuenta 5720001 del prepago de 1.234,50 € no existe en el plan de cuentas de la empresa 1: elija otra cuenta para el prepago.",
                r.Motivo);
        }

        [TestMethod]
        public void Decidir_ActivaOConEstadoPositivo_SeGuarda()
        {
            ResultadoCuentasPrepago r = ReglaCuentaPrepago.Decidir(new[] { Dto("57200013"), Dto("57200014", "Otro") }, Plan, "1");

            Assert.IsNull(r.Motivo);
            Assert.AreEqual(0, r.AvisosAutomaticos.Count);
        }

        [TestMethod]
        public void Decidir_CobroAutomaticoConLaCuentaAnulada_SeGuardaYSeAvisa()
        {
            foreach (string origen in OrigenesPrepago.TODOS)
            {
                ResultadoCuentasPrepago r = ReglaCuentaPrepago.Decidir(new[] { Dto("55500049", origen: origen) }, Plan, "1");

                Assert.IsNull(r.Motivo, origen);
                Assert.AreEqual(1, r.AvisosAutomaticos.Count, origen);
            }
        }

        [TestMethod]
        public void Decidir_VariosMal_TodosEnElMensaje()
        {
            ResultadoCuentasPrepago r = ReglaCuentaPrepago.Decidir(new[] { Dto("55500049", "Uno"), Dto("99999999", "Dos") }, Plan, "1");

            StringAssert.Contains(r.Motivo, "«Uno»");
            StringAssert.Contains(r.Motivo, "«Dos»");
        }

        // ----- El servicio: una consulta, solo si hay qué mirar, y nunca bloquea por no poder leer -----

        [TestMethod]
        public void Servicio_SinNadaQueMirar_NiSeConsulta()
        {
            int lecturas = 0;
            var servicio = new ComprobacionCuentasPrepago((e, c) => { lecturas++; return Plan; });

            Assert.IsNull(servicio.Motivo("1", 900, null, null));
            Assert.IsNull(servicio.Motivo("1", 900, new[] { Dto("55500049 ") }, new[] { Guardado("55500049") }), "Lo guardado que no cambia no se toca");
            Assert.IsNull(servicio.Motivo("1", 900, new[] { Dto("55500049", factura: "NV26/1") }, null), "Los facturados no se miran");
            Assert.AreEqual(0, lecturas);
        }

        [TestMethod]
        public void Servicio_UnaConsultaConLasCuentasSinRepetir()
        {
            var leidas = new List<string>();
            int lecturas = 0;
            var servicio = new ComprobacionCuentasPrepago((e, c) => { lecturas++; leidas.AddRange(c); Assert.AreEqual("1", e); return Plan; });

            string motivo = servicio.Motivo(" 1 ", 900, new[] { Dto("57200013", "A"), Dto(" 57200013", "B"), Dto("55500049", "C") }, null);

            Assert.AreEqual(1, lecturas);
            CollectionAssert.AreEquivalent(new[] { "57200013", "55500049" }, leidas);
            StringAssert.StartsWith(motivo, "La cuenta 55500049 (Amazon UK) del prepago «C» está anulada");
        }

        [TestMethod]
        public void Servicio_SiNoSePuedeLeer_SeGuardaComoAntesYSeApunta()
        {
            var apuntes = new List<string>();
            var servicio = new ComprobacionCuentasPrepago((e, c) => throw new InvalidOperationException("sin conexión"), (m, ex) => apuntes.Add(m));

            Assert.IsNull(servicio.Motivo("1", 900, new[] { Dto("55500049") }, null));
            Assert.AreEqual(1, apuntes.Count);
            StringAssert.Contains(apuntes[0], "sin conexión");
        }

        [TestMethod]
        public void Servicio_CobroDeCanalExternoConLaCuentaAnulada_SeGuardaYVaAElmah()
        {
            var apuntes = new List<string>();
            var servicio = new ComprobacionCuentasPrepago((e, c) => Plan, (m, ex) => apuntes.Add(m));

            string motivo = servicio.Motivo("1", 933500, new[] { Dto("55500049", "Amazon 202-123", origen: "canal_externo") }, null);

            Assert.IsNull(motivo, "Un cobro automático nunca se pierde");
            Assert.AreEqual(1, apuntes.Count);
            StringAssert.StartsWith(apuntes[0], "[Prepago con cuenta anulada] Pedido 933500 (empresa 1), prepago automático (CANAL_EXTERNO): La cuenta 55500049 (Amazon UK)");
        }

        [TestMethod]
        public void Servicio_ElAutomaticoNoTapaAlPuestoAMano()
        {
            var apuntes = new List<string>();
            var servicio = new ComprobacionCuentasPrepago((e, c) => Plan, (m, ex) => apuntes.Add(m));

            string motivo = servicio.Motivo("1", 900, new[] { Dto("55500049", "Amazon", origen: OrigenesPrepago.CANAL_EXTERNO), Dto("55500049", "A mano") }, null);

            StringAssert.Contains(motivo, "«A mano»");
            Assert.IsFalse(motivo.Contains("«Amazon»"));
            Assert.AreEqual(1, apuntes.Count);
        }

        // ----- En el POST: antes de tocar nada -----

        [TestMethod]
        public async Task PostPedidoVenta_PrepagoConCuentaAnulada_400SinTocarNada()
        {
            NVEntities db = A.Fake<NVEntities>();
            var controller = new PedidosVentaController(db)
            {
                ComprobacionCuentasPrepago = new ComprobacionCuentasPrepago((e, c) => Plan)
            };
            var pedido = new PedidoVentaDTO { empresa = "1", numero = 0, Prepagos = new List<PrepagoDTO> { Dto("55500049") } };

            var resultado = await controller.PostPedidoVenta(pedido) as BadRequestErrorMessageResult;

            Assert.IsNotNull(resultado);
            StringAssert.StartsWith(resultado.Message, "La cuenta 55500049 (Amazon UK) del prepago «Transferencia» está anulada");
            A.CallTo(() => db.SaveChanges()).MustNotHaveHappened();
        }
    }
}
