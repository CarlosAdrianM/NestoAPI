using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Infraestructure.Exceptions;
using NestoAPI.Infraestructure.Facturas;
using NestoAPI.Models;
using NestoAPI.Models.Facturas;
using System.Collections.Generic;

namespace NestoAPI.Tests.Infrastructure.Facturas
{
    /// <summary>
    /// NestoAPI#915 (01/12/26): al facturar un pedido en modo «Al completar el pedido» (MantenerJunto) con líneas sin albarán,
    /// prdCrearFacturaVta devuelve «[WARNING] No se puede facturar porque tiene marcado el servir junto y hay líneas que no
    /// tienen el albarán creado». «Servir junto» es el modo de servicio: lo que bloquea es el modo de facturación.
    /// </summary>
    [TestClass]
    public class ReglaBloqueoModoFacturacionTests
    {
        private const string MENSAJE_PROCEDIMIENTO =
            "[WARNING] No se puede facturar porque tiene marcado el servir junto y hay líneas que no tienen el albarán creado";

        [TestMethod]
        public void EsBloqueoAlCompletar_ElMensajeDelProcedimiento_SiTambienEnvuelto()
        {
            Assert.IsTrue(ReglaBloqueoModoFacturacion.EsBloqueoAlCompletar(MENSAJE_PROCEDIMIENTO));
            Assert.IsTrue(ReglaBloqueoModoFacturacion.EsBloqueoAlCompletar(
                "Error al ejecutar el procedimiento almacenado de facturación del pedido 931000 (empresa 1): " + MENSAJE_PROCEDIMIENTO));
        }

        [TestMethod]
        public void EsBloqueoAlCompletar_OtrosMensajes_No()
        {
            Assert.IsFalse(ReglaBloqueoModoFacturacion.EsBloqueoAlCompletar(null));
            Assert.IsFalse(ReglaBloqueoModoFacturacion.EsBloqueoAlCompletar(""));
            Assert.IsFalse(ReglaBloqueoModoFacturacion.EsBloqueoAlCompletar("Debe especificar un IVA"));
        }

        [TestMethod]
        public void Mensaje_ConLineas_DiceCuantasYLosModosConSuNombre()
        {
            Assert.AreEqual("No se puede facturar todavía: el pedido está en modo de facturación «Al completar el pedido» y le quedan 3 " +
                "líneas sin albarán. Para facturar solo lo servido, pídaselo a Facturación («Facturar lo servido»).",
                ReglaBloqueoModoFacturacion.Mensaje(3));
            StringAssert.Contains(ReglaBloqueoModoFacturacion.Mensaje(1), "y le queda 1 línea sin albarán.");
        }

        // Carlos 01/12/26: el camino real. Con plazos distintos de la ficha «Por entregas» no está permitido: no se recomienda.
        [TestMethod]
        public void Mensaje_ConPermisoFacturarLoServido_LeDiceQueLoUse()
        {
            Assert.IsTrue(ReglaBloqueoModoFacturacion.Mensaje(2, puedeFacturarLoServido: true)
                .EndsWith("Para facturar solo lo servido, puede usar «Facturar lo servido»."));
            Assert.IsTrue(ReglaBloqueoModoFacturacion.Mensaje(2, puedeFacturarLoServido: true, porEntregasPermitido: true)
                .EndsWith("puede usar «Facturar lo servido» o cambiar el modo de facturación a «Por entregas»."));
        }

        [TestMethod]
        public void Mensaje_SinPermiso_PidaseloAFacturacion_YPorEntregasSoloSiEstaPermitido()
        {
            Assert.IsFalse(ReglaBloqueoModoFacturacion.Mensaje(2).Contains("Por entregas"));
            Assert.IsTrue(ReglaBloqueoModoFacturacion.Mensaje(2, porEntregasPermitido: true)
                .EndsWith("cambie el modo de facturación a «Por entregas» o pídaselo a Facturación («Facturar lo servido»)."));
        }

        [TestMethod]
        public void PorEntregasPermitido_PlazosDeLaFichaOContado_Si_PlazosDistintos_No()
        {
            var pedido = new CabPedidoVta { PlazosPago = "60D", Periodo_Facturacion = "NRM" };
            Assert.IsTrue(ReglaBloqueoModoFacturacion.PorEntregasPermitido(pedido, plazosSonDeLaFicha: true));
            Assert.IsFalse(ReglaBloqueoModoFacturacion.PorEntregasPermitido(pedido, plazosSonDeLaFicha: false));
            Assert.IsFalse(ReglaBloqueoModoFacturacion.PorEntregasPermitido(pedido, plazosSonDeLaFicha: null), "si no se sabe, no se recomienda");
            Assert.IsTrue(ReglaBloqueoModoFacturacion.PorEntregasPermitido(new CabPedidoVta { PlazosPago = "CONTADO", Periodo_Facturacion = "NRM" }, null));
            Assert.IsFalse(ReglaBloqueoModoFacturacion.PorEntregasPermitido(new CabPedidoVta { PlazosPago = "CONTADO", NotaEntrega = true }, true));
        }

        [TestMethod]
        public void Mensaje_SinSaberCuantas_Generico()
        {
            StringAssert.Contains(ReglaBloqueoModoFacturacion.Mensaje(null), "y le quedan líneas sin albarán.");
            StringAssert.Contains(ReglaBloqueoModoFacturacion.Mensaje(0), "y le quedan líneas sin albarán.");
            Assert.IsFalse(ReglaBloqueoModoFacturacion.Mensaje(2).ToLowerInvariant().Contains("servir junto"));
        }

        [TestMethod]
        public void LineasSinAlbaran_CuentaLasDeEstadoMenorQueAlbaran()
        {
            var lineas = new List<LinPedidoVta>
            {
                new LinPedidoVta { Estado = Constantes.EstadosLineaVenta.PENDIENTE },
                new LinPedidoVta { Estado = Constantes.EstadosLineaVenta.EN_CURSO },
                new LinPedidoVta { Estado = Constantes.EstadosLineaVenta.ALBARAN },
                new LinPedidoVta { Estado = Constantes.EstadosLineaVenta.FACTURA },
                null
            };
            Assert.AreEqual(2, ReglaBloqueoModoFacturacion.LineasSinAlbaran(lineas));
            Assert.AreEqual(0, ReglaBloqueoModoFacturacion.LineasSinAlbaran(null));
        }

        // Facturar rutas: el mismo texto cuando lo detecta antes de llamar al procedimiento
        [TestMethod]
        public void MotivoFacturaPendiente_AlCompletarConLineasSinAlbaran_ElMismoTextoQueCrearFactura()
        {
            Assert.AreEqual(ReglaBloqueoModoFacturacion.Mensaje(2) + " Se ha creado el albarán 732939; la factura queda pendiente.",
                GestorFacturacionRutas.MotivoFacturaPendiente(true, 2, 732939));
            Assert.AreEqual(ReglaBloqueoModoFacturacion.Mensaje(2, puedeFacturarLoServido: true) + " Se ha creado el albarán 732939; la factura queda pendiente.",
                GestorFacturacionRutas.MotivoFacturaPendiente(true, 2, 732939, puedeFacturarLoServido: true));
        }

        [TestMethod]
        public void MotivoFacturaPendiente_SinAlCompletar_NoHablaDeMantenerJunto()
        {
            string motivo = GestorFacturacionRutas.MotivoFacturaPendiente(false, 0, 732939);
            Assert.IsFalse(motivo.Contains("MantenerJunto"));
            StringAssert.Contains(motivo, "P.O.");
            StringAssert.Contains(motivo, "albarán 732939");
        }

        [TestMethod]
        public void MotivoFacturaPendiente_EsperaElPOQueExigeElCliente_EseMotivo()
        {
            string motivo = GestorFacturacionRutas.MotivoFacturaPendiente(true, 2, 732939, "El pedido 931000 no se puede facturar: falta la P.O.");
            StringAssert.StartsWith(motivo, "El pedido 931000 no se puede facturar: falta la P.O.");
        }

        // Facturar rutas, por CrearFactura: el aviso traducido sale como Warning (como cuando lo detecta la propia ruta), no como Error
        [TestMethod]
        public void DetectarSeveridad_AvisoDeNegocioMarcadoComoWarning_Warning()
        {
            var ex = new FacturacionException(ReglaBloqueoModoFacturacion.Mensaje(2), ReglaBloqueoModoFacturacion.CODIGO, empresa: "1", pedido: 931000)
                .AsWarning();
            string mensaje = ex.Message;

            Assert.AreEqual(NivelSeveridad.Warning, GestorFacturacionRutas.DetectarSeveridad(ex, ref mensaje));
            Assert.AreEqual(ReglaBloqueoModoFacturacion.Mensaje(2), mensaje);
        }

        [TestMethod]
        public void DetectarSeveridad_FacturacionExceptionNormal_SigueSiendoError()
        {
            var ex = new FacturacionException("Error al ejecutar el procedimiento", "FACTURACION_STORED_PROCEDURE_ERROR");
            string mensaje = ex.Message;

            Assert.AreEqual(NivelSeveridad.Error, GestorFacturacionRutas.DetectarSeveridad(ex, ref mensaje));
        }
    }
}
