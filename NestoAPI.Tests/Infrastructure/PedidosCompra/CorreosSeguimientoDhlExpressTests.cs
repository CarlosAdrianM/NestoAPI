using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Infraestructure.PedidosCompra.CorreosSeguimiento;
using System;
using System.Collections.Generic;
using System.Linq;

namespace NestoAPI.Tests.Infrastructure.PedidosCompra
{
    /// <summary>
    /// 16/12/26. Caso real (correo 82): DHL Express 1100332225 recogido en Turín, de FABY LINE, S.R.L. (839), con un solo pedido en el aire, el
    /// 221194, y quedó por asignar: «S.R.L.» se quitaba mal del nombre, «AWB Number:» no se leía y, sin fecha, habría llegado «mañana».
    /// </summary>
    [TestClass]
    public class CorreosSeguimientoDhlExpressTests
    {
        private static readonly DateTime RECIBIDO = new DateTime(2026, 12, 16, 14, 46, 0); // miércoles

        private static CorreoCompras Correo(string grupo = "Picked up", string pais = "IT") => new CorreoCompras
        {
            Id = "x", MensajeId = "<x@ejemplo.test>", Recibido = RECIBIDO, RemitenteDireccion = "support@dhl.com", CuerpoEsHtml = false,
            Asunto = "DHL Shipment Notification : 1100332225",
            Cuerpo = "Notification for shipment event group \"" + grupo + "\" for 16 Dec 26.\nAWB Number: 1100332225\nPickup Date: 2026-12-16 10:42:59\nService: W\n" +
                "Pieces: 3\nCust. Ref: 1100332225" + pais + "20261216094302880\nDescription: Faby Line products\nShip From: Ship To:\nFABY LINE\nVia Szego 9\nVercelli\n" +
                "VERCELLI, PROVINCIA DI VERCELLI 13100\nIT NUEVA VISION\nCalle Rio Tietar 11\nALGETE, 28110\nES\nEVENT CATEGORY\n" +
                "16 Dec 26 2:45 PM - Shipment picked up - TURIN,ITALY\n" +
                "Shipment status may also be obtained from our Internet site in USA under http://dhl-usa.com/track or Globally under http://www.dhl.com/track"
        };

        private static AnalisisCorreoSeguimiento Analizar(CorreoCompras correo) =>
            AnalizadorCorreoSeguimiento.Analizar(correo, AgenciasEntradaRegistradas.Todas, new List<RemitenteMarcado>());

        [TestMethod]
        public void NombreSinSociedad_LetrasSueltasDeTresOMas()
        {
            Assert.AreEqual("FABY LINE", AsignadorPedidosCompra.NombreSinSociedad("FABY LINE, S.R.L."));
            Assert.AreEqual("PRUEBA", AsignadorPedidosCompra.NombreSinSociedad("PRUEBA S.P.A."));
            Assert.AreEqual("PRUEBA", AsignadorPedidosCompra.NombreSinSociedad("PRUEBA, S.A.R.L."));
            Assert.AreEqual("PRUEBA", AsignadorPedidosCompra.NombreSinSociedad("PRUEBA S.L.U."));
            Assert.AreEqual("PRUEBA", AsignadorPedidosCompra.NombreSinSociedad("PRUEBA C.B."));
            Assert.AreEqual("PRUEBA", AsignadorPedidosCompra.NombreSinSociedad("PRUEBA S.L."));
        }

        [TestMethod]
        public void Faby_UnSoloPedidoEnElAire_SeAsignaSolo()
        {
            CorreoCompras correo = Correo();
            var enAire = new List<PedidoCompraEnAire>
            {
                new PedidoCompraEnAire { Empresa = "1", Pedido = 221194, Proveedor = "839", NombreProveedor = "FABY LINE, S.R.L.", FechaEnvio = RECIBIDO.AddDays(-2) },
                new PedidoCompraEnAire { Empresa = "1", Pedido = 221177, Proveedor = "9002", NombreProveedor = "LABORATORIOS DE PRUEBA SA", FechaEnvio = RECIBIDO.AddDays(-5) }
            };

            AsignacionPedidoCompra asignacion = AsignadorPedidosCompra.Asignar(correo, TextoCorreo.RemitentesOriginales(correo.Texto), enAire);

            Assert.AreEqual(221194, asignacion.Candidatos.Single().Pedido);
            Assert.AreEqual("839", asignacion.ProveedorPropuesto);
        }

        [TestMethod]
        public void AwbNumber_EsElCodigo_YLosBultos()
        {
            AnalisisCorreoSeguimiento analisis = Analizar(Correo());

            Assert.AreEqual("DHL", analisis.Agencia);
            Assert.AreEqual("1100332225", analisis.Seguimientos.First().Codigo);
            Assert.AreEqual(3, new AgenciaEntradaDhl().LeerBultosKilos(Correo().Texto).Bultos);
        }

        [TestMethod]
        public void RecogidoEnElExtranjero_CuatroLaborables_CalculadaYNoAnunciada()
        {
            AnalisisCorreoSeguimiento analisis = Analizar(Correo());

            Assert.AreEqual(EstadoEnvioAgencia.EnCamino, analisis.EstadoEnvio);
            Assert.AreEqual(new DateTime(2026, 12, 22), analisis.EntregaEstimada.Dia);
            Assert.AreEqual(OrigenEntregaCorreo.CALCULADA, analisis.OrigenEntrega);
            Assert.AreEqual(0, OrigenEntregaCorreo.Prioridad(OrigenEntregaCorreo.CALCULADA), "Cualquier fecha de verdad le gana");
            StringAssert.Contains(TextosReenvioCorreoSeguimiento.DeQuien(analisis.OrigenEntrega), "calculada por Nesto");
        }

        [TestMethod]
        public void RecogidoEnEspana_SinFecha_ComoSiempre()
        {
            AnalisisCorreoSeguimiento analisis = Analizar(Correo(pais: "ES"));

            Assert.AreEqual(EstadoEnvioAgencia.EnCamino, analisis.EstadoEnvio);
            Assert.IsNull(analisis.EntregaEstimada);
        }

        [TestMethod]
        public void LosDemasEventos_RepartoYEntregado()
        {
            AnalisisCorreoSeguimiento reparto = Analizar(Correo("Out for delivery"));
            Assert.AreEqual(EstadoEnvioAgencia.EnReparto, reparto.EstadoEnvio);
            Assert.AreEqual(RECIBIDO.Date, reparto.EntregaEstimada.Dia);
            Assert.AreEqual(OrigenEntregaCorreo.AGENCIA, reparto.OrigenEntrega);

            AnalisisCorreoSeguimiento entregado = Analizar(Correo("Delivered"));
            Assert.AreEqual(EstadoEnvioAgencia.Entregado, entregado.EstadoEnvio);
            Assert.IsNull(entregado.EntregaEstimada);
        }
    }
}
