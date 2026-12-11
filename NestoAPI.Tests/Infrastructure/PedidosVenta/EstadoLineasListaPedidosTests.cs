using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Infraestructure.PedidosVenta;
using NestoAPI.Models;
using System;
using System.Collections.Generic;

namespace NestoAPI.Tests.Infrastructure.PedidosVenta
{
    /// <summary>
    /// Sugerencia 1551 (Paloma, aprobada por Carlos 02/12/26): «Estado» y «Salió» de cada pedido en la pestaña «Pedidos» de la
    /// ficha del cliente, una sola línea por pedido.
    /// </summary>
    [TestClass]
    public class EstadoLineasListaPedidosTests
    {
        private static DiaSalidaPedidoDTO Dia(int anno, int mes, int dia, int lineas) => new DiaSalidaPedidoDTO { fecha = new DateTime(anno, mes, dia), lineas = lineas };

        [TestMethod]
        public void TextoEstado_TodasIgual_SoloElNombre()
        {
            Assert.AreEqual("Facturado", EstadoLineasListaPedidos.TextoEstado(new RecuentoEstadosLineasDTO { factura = 15 }));
            Assert.AreEqual("Albarán", EstadoLineasListaPedidos.TextoEstado(new RecuentoEstadosLineasDTO { albaran = 2 }));
            Assert.AreEqual("En curso", EstadoLineasListaPedidos.TextoEstado(new RecuentoEstadosLineasDTO { enCurso = 1 }));
            Assert.AreEqual("Pendiente", EstadoLineasListaPedidos.TextoEstado(new RecuentoEstadosLineasDTO { pendiente = 3 }));
            Assert.AreEqual("Presupuesto", EstadoLineasListaPedidos.TextoEstado(new RecuentoEstadosLineasDTO { presupuesto = 4 }));
            Assert.AreEqual("Nota de entrega", EstadoLineasListaPedidos.TextoEstado(new RecuentoEstadosLineasDTO { notaEntrega = 1 }));
        }

        [TestMethod]
        public void TextoEstado_Mezcla_DeMasAvanzadoAMenosConLasLineas()
        {
            var recuento = new RecuentoEstadosLineasDTO { pendiente = 1, enCurso = 1, factura = 15 };
            Assert.AreEqual("Facturado (15) · En curso (1) · Pendiente (1)", EstadoLineasListaPedidos.TextoEstado(recuento));
        }

        [TestMethod]
        public void TextoEstado_SinLineas_Vacio()
        {
            Assert.AreEqual(string.Empty, EstadoLineasListaPedidos.TextoEstado(new RecuentoEstadosLineasDTO()));
            Assert.AreEqual(string.Empty, EstadoLineasListaPedidos.TextoEstado(null));
        }

        [TestMethod]
        public void TextoSalio_UnDia_ConElAnno()
        {
            Assert.AreEqual("27/11/26", EstadoLineasListaPedidos.TextoSalio(new[] { Dia(2026, 11, 27, 15) }));
        }

        [TestMethod]
        public void TextoSalio_DosOTresDias_EnOrden()
        {
            Assert.AreEqual("27/11 y 01/12", EstadoLineasListaPedidos.TextoSalio(new[] { Dia(2026, 12, 1, 1), Dia(2026, 11, 27, 15) }));
            Assert.AreEqual("25/11, 27/11 y 01/12", EstadoLineasListaPedidos.TextoSalio(new[] { Dia(2026, 11, 27, 1), Dia(2026, 12, 1, 1), Dia(2026, 11, 25, 1) }));
        }

        [TestMethod]
        public void TextoSalio_MasDeTres_LosDosPrimerosPuntosSuspensivosYElUltimo()
        {
            var dias = new[] { Dia(2026, 11, 20, 1), Dia(2026, 11, 25, 1), Dia(2026, 11, 27, 1), Dia(2026, 12, 1, 1) };
            Assert.AreEqual("20/11, 25/11, … y 01/12", EstadoLineasListaPedidos.TextoSalio(dias));
        }

        [TestMethod]
        public void TextoSalio_NadaServido_Vacio()
        {
            Assert.AreEqual(string.Empty, EstadoLineasListaPedidos.TextoSalio(null));
            Assert.AreEqual(string.Empty, EstadoLineasListaPedidos.TextoSalio(new List<DiaSalidaPedidoDTO>()));
        }

        [TestMethod]
        public void DetalleSalio_PorDiaConSusLineas()
        {
            Assert.AreEqual("27/11/26: 15 líneas · 01/12/26: 1 línea",
                EstadoLineasListaPedidos.DetalleSalio(new[] { Dia(2026, 12, 1, 1), Dia(2026, 11, 27, 15) }));
        }

        [TestMethod]
        public void Ordenados_ElMismoDiaConDistintaHora_SeJunta()
        {
            var dias = new[]
            {
                new DiaSalidaPedidoDTO { fecha = new DateTime(2026, 11, 27, 9, 0, 0), lineas = 10 },
                new DiaSalidaPedidoDTO { fecha = new DateTime(2026, 11, 27, 17, 30, 0), lineas = 5 }
            };
            List<DiaSalidaPedidoDTO> ordenados = EstadoLineasListaPedidos.Ordenados(dias);
            Assert.AreEqual(1, ordenados.Count);
            Assert.AreEqual(15, ordenados[0].lineas);
            Assert.AreEqual("27/11/26", EstadoLineasListaPedidos.TextoSalio(dias));
        }

        // Sugerencia 1665 (Paloma, 11/12/26): una nota de entrega ya procesada «salió» el día en que se procesó la nota

        private static readonly DateTime ALBARAN = new DateTime(2026, 11, 27);
        private static readonly DateTime NOTA = new DateTime(2026, 12, 10, 10, 15, 0);

        [TestMethod]
        public void FechaSalida_AlbaranOFactura_LaFechaDeAlbaran()
        {
            Assert.AreEqual(ALBARAN, EstadoLineasListaPedidos.FechaSalida(Constantes.EstadosLineaVenta.ALBARAN, ALBARAN, null));
            Assert.AreEqual(ALBARAN, EstadoLineasListaPedidos.FechaSalida(Constantes.EstadosLineaVenta.FACTURA, ALBARAN, NOTA),
                "una línea facturada sigue con su albarán aunque viniera de una nota");
            Assert.IsNull(EstadoLineasListaPedidos.FechaSalida(Constantes.EstadosLineaVenta.FACTURA, null, null));
        }

        [TestMethod]
        public void FechaSalida_NotaDeEntregaProcesada_ElDiaDeLaNota()
        {
            Assert.AreEqual(NOTA, EstadoLineasListaPedidos.FechaSalida(Constantes.EstadosLineaVenta.NOTA_ENTREGA, null, NOTA));
        }

        [TestMethod]
        public void FechaSalida_NotaProcesadaSinFilaEnNotasEntrega_NoSeInventa()
        {
            Assert.IsNull(EstadoLineasListaPedidos.FechaSalida(Constantes.EstadosLineaVenta.NOTA_ENTREGA, null, null));
        }

        [TestMethod]
        public void FechaSalida_LoQueNoHaSalido_Null()
        {
            Assert.IsNull(EstadoLineasListaPedidos.FechaSalida(Constantes.EstadosLineaVenta.EN_CURSO, null, NOTA), "nota que aún no ha salido");
            Assert.IsNull(EstadoLineasListaPedidos.FechaSalida(Constantes.EstadosLineaVenta.PENDIENTE, null, null));
            Assert.IsNull(EstadoLineasListaPedidos.FechaSalida(Constantes.EstadosLineaVenta.PRESUPUESTO, null, null));
        }

        [TestMethod]
        public void Rellenar_PoneLosDatosCrudosYLosTextos()
        {
            var resumen = new ResumenPedidoVentaDTO();
            EstadoLineasListaPedidos.Rellenar(resumen, new RecuentoEstadosLineasDTO { factura = 2, pendiente = 1 }, new[] { Dia(2026, 11, 27, 2) });

            Assert.AreEqual(2, resumen.lineasPorEstado.factura);
            Assert.AreEqual(1, resumen.diasSalida.Count);
            Assert.AreEqual("Facturado (2) · Pendiente (1)", resumen.textoEstado);
            Assert.AreEqual("27/11/26", resumen.textoSalio);
            Assert.AreEqual("27/11/26: 2 líneas", resumen.detalleSalio);
        }
    }
}
