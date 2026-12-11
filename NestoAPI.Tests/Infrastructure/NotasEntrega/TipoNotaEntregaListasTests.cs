using System.Collections.Generic;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Infraestructure.NotasEntrega;
using NestoAPI.Infraestructure.PedidosVenta;
using NestoAPI.Infraestructure.PreparacionAlmacen;
using NestoAPI.Models;
using NestoAPI.Models.PedidosVenta;

namespace NestoAPI.Tests.Infrastructure.NotasEntrega
{
    /// <summary>NestoAPI#925: si un pedido de las listas es nota de entrega y de qué tipo, con la regla del detalle.</summary>
    [TestClass]
    public class TipoNotaEntregaListasTests
    {
        [TestMethod]
        public void DeLaNota_NoEsNota_Null()
        {
            Assert.IsNull(TiposNotaEntrega.DeLaNota(false, "Recogida"));
            Assert.IsNull(TiposNotaEntrega.DeLaNota(false, null));
        }

        [TestMethod]
        public void DeLaNota_EsNota_ElTipoDeSuFilaYSinFilaEntrega()
        {
            Assert.AreEqual(TiposNotaEntrega.ENTREGA, TiposNotaEntrega.DeLaNota(true, null));
            Assert.AreEqual(TiposNotaEntrega.ENTREGA, TiposNotaEntrega.DeLaNota(true, "raro"));
            Assert.AreEqual(TiposNotaEntrega.RECOGIDA, TiposNotaEntrega.DeLaNota(true, "recogida  "));
            Assert.AreEqual(TiposNotaEntrega.COBRO, TiposNotaEntrega.DeLaNota(true, "Cobro"));
        }

        [TestMethod]
        public void RellenarCamposPedido_UsaLaMismaRegla()
        {
            var pedido = new PedidoVentaDTO { notaEntrega = true };
            ServicioNotasEntregaCabecera.RellenarCamposPedido(pedido, new FilaNotaEntregaCabecera { Tipo = "COBRO" });
            Assert.AreEqual(TiposNotaEntrega.COBRO, pedido.tipoNotaEntrega);
        }

        [TestMethod]
        public void Aplicar_UnaSolaLecturaSoloConLasNotas()
        {
            var lista = new List<ResumenPedidoVentaDTO>
            {
                new ResumenPedidoVentaDTO { empresa = "1  ", numero = 10, notaEntrega = true },
                new ResumenPedidoVentaDTO { empresa = "1", numero = 11, notaEntrega = false, tipoNotaEntrega = "basura" },
                new ResumenPedidoVentaDTO { empresa = "1", numero = 12, notaEntrega = true },
                new ResumenPedidoVentaDTO { empresa = "3", numero = 10, notaEntrega = true },
                new ResumenPedidoVentaDTO { empresa = "1", numero = 13, notaEntrega = true }
            };
            int lecturas = 0;
            List<(string Empresa, int Pedido)> preguntadas = null;

            TipoNotaEntregaListas.Aplicar(lista, r => r.empresa, r => r.numero, r => r.notaEntrega, (r, t) => r.tipoNotaEntrega = t, notas =>
            {
                lecturas++;
                preguntadas = notas.ToList();
                return new Dictionary<(string Empresa, int Pedido), string>
                {
                    [("1", 10)] = "Recogida",
                    [("1", 12)] = "Cobro",
                    [("3", 10)] = "Entrega"
                };
            });

            Assert.AreEqual(1, lecturas);
            CollectionAssert.AreEquivalent(new[] { ("1", 10), ("1", 12), ("3", 10), ("1", 13) }, preguntadas);
            Assert.AreEqual("Recogida", lista[0].tipoNotaEntrega);
            Assert.IsNull(lista[1].tipoNotaEntrega, "Un pedido que no es nota no lleva tipo");
            Assert.AreEqual("Cobro", lista[2].tipoNotaEntrega);
            Assert.AreEqual("Entrega", lista[3].tipoNotaEntrega, "Otra empresa con el mismo número, su propia fila");
            Assert.AreEqual("Entrega", lista[4].tipoNotaEntrega, "Nota sin fila: Entrega, como el detalle");
        }

        [TestMethod]
        public void Aplicar_SinNotas_NiSePregunta()
        {
            var lista = new List<PedidoPromesaRiesgoDTO> { new PedidoPromesaRiesgoDTO { Empresa = "1", Pedido = 5 } };
            bool leido = false;

            TipoNotaEntregaListas.Aplicar(lista, p => p.Empresa, p => p.Pedido, p => p.NotaEntrega, (p, t) => p.TipoNotaEntrega = t,
                _ => { leido = true; return null; });

            Assert.IsFalse(leido);
            Assert.IsNull(lista[0].TipoNotaEntrega);
        }

        [TestMethod]
        public void Rellenar_SinBaseDeDatos_LasNotasSalenComoEntrega()
        {
            var lista = new List<RetencionPorFaltaDTO> { new RetencionPorFaltaDTO { Empresa = "1", Pedido = 5, NotaEntrega = true } };

            TipoNotaEntregaListas.Rellenar(null, lista, r => r.Empresa, r => r.Pedido, r => r.NotaEntrega, (r, t) => r.TipoNotaEntrega = t);

            Assert.AreEqual(TiposNotaEntrega.ENTREGA, lista[0].TipoNotaEntrega);
        }

        [TestMethod]
        public void PromesaRiesgo_LaConsultaDelListadoTraeLaMarcaYElDtoLaCopia()
        {
            StringAssert.Contains(RepositorioPromesaRiesgo.SQL_LISTADO, "CAST(c.NotaEntrega AS bit) AS NotaEntrega");
            StringAssert.Contains(RepositorioPromesaRiesgo.SQL_LISTADO_RESUELTOS, "AS NotaEntrega");
            Assert.IsTrue(PedidoPromesaRiesgoDTO.De(new RiesgoPromesaListado { NotaEntrega = true }).NotaEntrega);
            Assert.IsFalse(PedidoPromesaRiesgoDTO.De(new RiesgoPromesaListado()).NotaEntrega);
        }

        [TestMethod]
        public void RetencionPorFalta_LaConsultaTraeLaMarca()
        {
            StringAssert.Contains(RepositorioRetencionesPorFaltaSql.SQL_PENDIENTES, "CAST(ISNULL(c.NotaEntrega, 0) AS bit) AS NotaEntrega");
            StringAssert.Contains(RepositorioRetencionesPorFaltaSql.SQL_PENDIENTE, "AS NotaEntrega");
        }

        [TestMethod]
        public void ParaPlantilla_CopiaNotaYTipoDelDetalle()
        {
            PedidoParaPlantillaDTO nota = ConvertidorPedidoAPlantilla.Convertir(new PedidoVentaDTO { notaEntrega = true, tipoNotaEntrega = "Recogida" });
            PedidoParaPlantillaDTO notaSinTipo = ConvertidorPedidoAPlantilla.Convertir(new PedidoVentaDTO { notaEntrega = true });
            PedidoParaPlantillaDTO normal = ConvertidorPedidoAPlantilla.Convertir(new PedidoVentaDTO { notaEntrega = false, tipoNotaEntrega = "Entrega" });

            Assert.IsTrue(nota.NotaEntrega);
            Assert.AreEqual(TiposNotaEntrega.RECOGIDA, nota.TipoNotaEntrega);
            Assert.AreEqual(TiposNotaEntrega.ENTREGA, notaSinTipo.TipoNotaEntrega);
            Assert.IsFalse(normal.NotaEntrega);
            Assert.IsNull(normal.TipoNotaEntrega);
        }
    }
}
