using System.Collections.Generic;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Infraestructure.Facturas.Agrupacion;
using NestoAPI.Infraestructure.PedidosVenta;
using NestoAPI.Models;
using NestoAPI.Models.PedidosVenta;

namespace NestoAPI.Tests.Infraestructure.PedidosVenta
{
    /// <summary>
    /// Medida 1 de los prepagos (Carlos 01/12/26): el prepago sigue a las líneas. Caso: 34 prepagos sin facturar en pedidos sin ninguna
    /// línea viva el 01/12/26 (las líneas se fueron a otro pedido al unir o agrupar y el prepago se quedó en una cabecera muerta).
    /// </summary>
    [TestClass]
    public class PrepagosSiguenLineasTests
    {
        private static PrepagoPendientePedido Prepago(int id, decimal importe, string factura = null) => new PrepagoPendientePedido
        {
            Id = id,
            Empresa = "1",
            Pedido = 100,
            Importe = importe,
            Factura = factura,
            CuentaContable = "57200013",
            ConceptoAdicional = "Enlace pago pedido 100 ABC"
        };

        [TestMethod]
        public void QueMover_OrigenSinLineasVivas_MueveLosPendientesEnteros()
        {
            var prepagos = new[] { Prepago(1, 50m), Prepago(2, 30.25m) };

            List<PrepagoPendientePedido> mover = ReglaPrepagosSiguenLineas.QueMover(0, prepagos, 100, 200);

            CollectionAssert.AreEqual(new[] { 1, 2 }, mover.Select(p => p.Id).ToList());
        }

        [TestMethod]
        public void QueMover_OrigenConservaLineasVivas_NoMueveNada()
        {
            List<PrepagoPendientePedido> mover = ReglaPrepagosSiguenLineas.QueMover(1, new[] { Prepago(1, 50m) }, 100, 200);

            Assert.AreEqual(0, mover.Count);
        }

        [TestMethod]
        public void QueMover_FacturadosOImporteCero_SeQuedan()
        {
            var prepagos = new[] { Prepago(1, 50m, "NV26/001"), Prepago(2, 0m), Prepago(3, -10m) };

            List<PrepagoPendientePedido> mover = ReglaPrepagosSiguenLineas.QueMover(0, prepagos, 100, 200);

            CollectionAssert.AreEqual(new[] { 3 }, mover.Select(p => p.Id).ToList(), "Un importe negativo (devolución) también es dinero: se mueve");
        }

        [TestMethod]
        public void QueMover_MismoPedidoOSinDestino_NoMueveNada()
        {
            Assert.AreEqual(0, ReglaPrepagosSiguenLineas.QueMover(0, new[] { Prepago(1, 50m) }, 100, 100).Count);
            Assert.AreEqual(0, ReglaPrepagosSiguenLineas.QueMover(0, new[] { Prepago(1, 50m) }, 100, 0).Count);
            Assert.AreEqual(0, ReglaPrepagosSiguenLineas.QueMover(0, null, 100, 200).Count);
        }

        [TestMethod]
        public void EsLineaViva_DeMenosUnoADos()
        {
            Assert.IsFalse(ReglaPrepagosSiguenLineas.EsLineaViva(-3), "presupuesto");
            Assert.IsTrue(ReglaPrepagosSiguenLineas.EsLineaViva(-1));
            Assert.IsTrue(ReglaPrepagosSiguenLineas.EsLineaViva(0));
            Assert.IsTrue(ReglaPrepagosSiguenLineas.EsLineaViva(1));
            Assert.IsTrue(ReglaPrepagosSiguenLineas.EsLineaViva(2));
            Assert.IsFalse(ReglaPrepagosSiguenLineas.EsLineaViva(4), "facturada");
        }

        [TestMethod]
        public void ElegirDestino_ElQueSeLlevaMasImporte_EmpateElDeNumeroMenor()
        {
            Assert.AreEqual(301, ReglaPrepagosSiguenLineas.ElegirDestino(new[]
            {
                new KeyValuePair<int, decimal>(300, 10m),
                new KeyValuePair<int, decimal>(301, 90m)
            }));
            Assert.AreEqual(300, ReglaPrepagosSiguenLineas.ElegirDestino(new[]
            {
                new KeyValuePair<int, decimal>(301, 50m),
                new KeyValuePair<int, decimal>(300, 50m)
            }));
            Assert.IsNull(ReglaPrepagosSiguenLineas.ElegirDestino(new KeyValuePair<int, decimal>[0]));
        }

        [TestMethod]
        public void Rastro_LlevaOrigenDestinoImporteYConcepto()
        {
            string anterior = ReglaPrepagosSiguenLineas.RastroAnterior(Prepago(7, 12.5m));
            string nuevo = ReglaPrepagosSiguenLineas.RastroNuevo(200, TrasladoPrepagos.MOTIVO_UNIR);

            StringAssert.Contains(anterior, "\"Pedido\":100");
            StringAssert.Contains(anterior, "12.5");
            StringAssert.Contains(anterior, "Enlace pago pedido 100 ABC");
            StringAssert.Contains(nuevo, "\"Pedido\":200");
            StringAssert.Contains(nuevo, "Unir pedidos");
        }

        [TestMethod]
        public void SqlMover_NoTocaElConceptoNiLosFacturados()
        {
            StringAssert.Contains(TrasladoPrepagos.SQL_MOVER, "SET Pedido = @destino");
            Assert.IsFalse(TrasladoPrepagos.SQL_MOVER.Contains("ConceptoAdicional"), "El concepto no se cambia: la idempotencia de los cobros busca por él");
            StringAssert.Contains(TrasladoPrepagos.SQL_MOVER, "Factura IS NULL");
            StringAssert.Contains(TrasladoPrepagos.SQL_LINEAS_VIVAS, "Estado BETWEEN -1 AND 2");
        }

        [TestMethod]
        public void TrasladarPrepagosAlUnir_AmpliacionNuevaOEmpresasDistintas_NoHaceNada()
        {
            var original = new PedidoVentaDTO { empresa = "1", numero = 200 };

            Assert.AreEqual(0, GestorPedidosVenta.TrasladarPrepagosAlUnir(new NVEntities(), original, new PedidoVentaDTO { empresa = "1", numero = 0 }).Count);
            Assert.AreEqual(0, GestorPedidosVenta.TrasladarPrepagosAlUnir(new NVEntities(), original, new PedidoVentaDTO { empresa = "3", numero = 100 }).Count);
            Assert.AreEqual(0, GestorPedidosVenta.TrasladarPrepagosAlUnir(null, original, new PedidoVentaDTO { empresa = "1", numero = 100 }).Count);
        }

        [TestMethod]
        public void MoverPrepagosAmpliacionNueva_PasanAlOriginalSinRepetirConcepto()
        {
            var original = new PedidoVentaDTO { empresa = "1", numero = 200, Prepagos = new List<PrepagoDTO> { new PrepagoDTO { ConceptoAdicional = "A", Importe = 10m } } };
            var ampliacion = new PedidoVentaDTO
            {
                empresa = "1",
                numero = 0,
                Prepagos = new List<PrepagoDTO>
                {
                    new PrepagoDTO { ConceptoAdicional = "A", Importe = 10m },
                    new PrepagoDTO { ConceptoAdicional = "B", Importe = 20m },
                    new PrepagoDTO { ConceptoAdicional = "C", Importe = 5m, Factura = "NV26/1" }
                }
            };

            GestorPedidosVenta.MoverPrepagosAmpliacionNueva(original, ampliacion);

            CollectionAssert.AreEqual(new[] { "A", "B" }, original.Prepagos.Select(p => p.ConceptoAdicional).ToList());
            Assert.AreEqual(200, original.Prepagos.Last().Pedido);
        }

        [TestMethod]
        public void MoverPrepagosAmpliacionNueva_AmpliacionQueYaExiste_NoTocaElDto()
        {
            var original = new PedidoVentaDTO { empresa = "1", numero = 200, Prepagos = new List<PrepagoDTO>() };
            var ampliacion = new PedidoVentaDTO { empresa = "1", numero = 100, Prepagos = new List<PrepagoDTO> { new PrepagoDTO { ConceptoAdicional = "B", Importe = 20m } } };

            GestorPedidosVenta.MoverPrepagosAmpliacionNueva(original, ampliacion);

            Assert.AreEqual(0, original.Prepagos.Count, "Los de un pedido que ya existe los mueve la BD tras guardar (TrasladarPrepagosAlUnir)");
        }

        [TestMethod]
        public void PedidosOrigen_SoloLosQueDanLineasYNuncaElDestino()
        {
            var destino = new CabPedidoVta { Número = 10, LinPedidoVtas = new List<LinPedidoVta> { new LinPedidoVta { Nº_Orden = 1 } } };
            var conLineas = new CabPedidoVta { Número = 11, LinPedidoVtas = new List<LinPedidoVta> { new LinPedidoVta { Nº_Orden = 2 } } };
            var sinMovidas = new CabPedidoVta { Número = 12, LinPedidoVtas = new List<LinPedidoVta> { new LinPedidoVta { Nº_Orden = 3 } } };

            List<int> origenes = PersistenciaMovimientoLineasSql.PedidosOrigen(10, new[] { 1, 2 }, new[] { destino, conLineas, sinMovidas });

            CollectionAssert.AreEqual(new[] { 11 }, origenes);
        }
    }
}
