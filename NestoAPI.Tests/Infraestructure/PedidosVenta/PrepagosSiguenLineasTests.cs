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

        // ---------- Carlos 14/12/26: el enlace PENDIENTE sigue a las líneas (caso 926042) ----------

        private static EnlacePendientePedido Enlace(int id, string estado = Constantes.EstadosPagoTPV.PENDIENTE, string tipo = Constantes.TiposPagoTPV.TPV_VIRTUAL) =>
            new EnlacePendientePedido
            {
                Id = id,
                Empresa = "1",
                Pedido = 926042,
                Importe = 95.59m,
                NumeroOrden = "A1B2C3D4E5F6",
                Tipo = tipo,
                Estado = estado,
                Descripcion = "PAGO PEDIDO 926042"
            };

        [TestMethod]
        public void Enlaces_OrigenSinLineasVivas_PasanLosPendientes()
        {
            var enlaces = new[] { Enlace(1), Enlace(2, Constantes.EstadosPagoTPV.AUTORIZADO), Enlace(3, "Denegado"), Enlace(4, tipo: Constantes.TiposPagoTPV.PEDIDO_APP) };

            List<EnlacePendientePedido> mover = ReglaEnlacesSiguenLineas.QueMover(0, enlaces, 926042, 926037);

            CollectionAssert.AreEqual(new[] { 1 }, mover.Select(e => e.Id).ToList(), "Solo los enlaces (TPV virtual) pendientes; el cobrado va por su prepago");
        }

        [TestMethod]
        public void Enlaces_OrigenConLineasVivasOMismoPedido_SeQuedan()
        {
            Assert.AreEqual(0, ReglaEnlacesSiguenLineas.QueMover(1, new[] { Enlace(1) }, 926042, 926037).Count);
            Assert.AreEqual(0, ReglaEnlacesSiguenLineas.QueMover(0, new[] { Enlace(1) }, 926042, 926042).Count);
            Assert.AreEqual(0, ReglaEnlacesSiguenLineas.QueMover(0, new[] { Enlace(1) }, 926042, 0).Count);
            Assert.AreEqual(0, ReglaEnlacesSiguenLineas.QueMover(0, null, 926042, 926037).Count);
        }

        [TestMethod]
        public void Enlaces_RastroEnPagosTPV_ConOrdenPedidoYDescripcion()
        {
            string anterior = ReglaEnlacesSiguenLineas.RastroAnterior(Enlace(7));
            string nuevo = ReglaEnlacesSiguenLineas.RastroNuevo(926037, TrasladoPrepagos.MOTIVO_UNIR);

            Assert.AreEqual("PagosTPV", ReglaEnlacesSiguenLineas.TABLA_RASTRO);
            StringAssert.Contains(anterior, "\"Pedido\":926042");
            StringAssert.Contains(anterior, "A1B2C3D4E5F6");
            StringAssert.Contains(anterior, "PAGO PEDIDO 926042");
            StringAssert.Contains(nuevo, "\"Pedido\":926037");
            StringAssert.Contains(nuevo, "Unir pedidos");
        }

        [TestMethod]
        public void Enlaces_SqlMover_SoloElPedido_NiDescripcionNiEmpresa_YSoloSiSiguePendiente()
        {
            StringAssert.Contains(TrasladoPrepagos.SQL_MOVER_ENLACE, "SET Pedido = @destino WHERE");
            Assert.IsFalse(TrasladoPrepagos.SQL_MOVER_ENLACE.Contains("Descripcion"), "La descripción del enlace no se toca");
            Assert.IsFalse(TrasladoPrepagos.SQL_MOVER_ENLACE.Contains("SET EmpresaPedido"));
            StringAssert.Contains(TrasladoPrepagos.SQL_MOVER_ENLACE, "Estado = 'Pendiente'");
            StringAssert.Contains(TrasladoPrepagos.SQL_ENLACES_PENDIENTES, "EmpresaPedido = @empresa AND Pedido = @pedido AND Estado = 'Pendiente' AND Tipo = 'TPVVirtual'");
        }

        /// <summary>
        /// Lo que pasa cuando el cliente paga DESPUÉS el enlace que ha seguido a las líneas: el pedido guardado ya es el destino, así que LA
        /// REGLA del cobro (#849) lo manda al prepago del destino, con el concepto del destino y la orden (la idempotencia por empresa +
        /// concepto sigue igual: la orden lo hace único).
        /// </summary>
        [TestMethod]
        public void Enlaces_ElCobroPosteriorVaAlPrepagoDelDestino()
        {
            var pago = new PagoTPV { Tipo = Constantes.TiposPagoTPV.TPV_VIRTUAL, Cliente = "40222", Importe = 95.59m, NumeroOrden = "A1B2C3D4E5F6" };
            var datosTrasMover = new NestoAPI.Infraestructure.Pagos.DatosPedidoCobroEnlace
            {
                Pedido = 926037, // lo que lee LectorPedidoCobroEnlace de PagosTPV.Pedido tras el traslado
                Empresa = "1",
                PedidoExiste = true,
                ClientePedido = "40222",
                EstadosLineas = new List<short> { Constantes.EstadosLineaVenta.PENDIENTE },
                TotalSinFacturar = 200m
            };

            NestoAPI.Infraestructure.Pagos.DecisionCobroEnlace decision = NestoAPI.Infraestructure.Pagos.ReglaCobroEnlaceAlPrepago.Decidir(pago, datosTrasMover);

            Assert.IsTrue(decision.AlPrepago);
            Assert.AreEqual(926037, decision.Pedido);
            Assert.AreEqual("Enlace pago pedido 926037 A1B2C3D4E5F6", NestoAPI.Infraestructure.Pagos.ReglaCobroEnlaceAlPrepago.ConceptoPrepago(decision.Pedido.Value, pago.NumeroOrden));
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
