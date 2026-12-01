using System;
using System.Collections.Generic;
using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Controllers;
using NestoAPI.Infraestructure.PedidosVenta;
using NestoAPI.Models;
using NestoAPI.Models.PedidosVenta;

namespace NestoAPI.Tests.Infraestructure.PedidosVenta
{
    /// <summary>
    /// Medida 3 de los prepagos (Carlos, Dirección, 01/12/26): un prepago AUTOMÁTICO (tarjeta de la app, enlace TPV, financiera, canal
    /// externo) no cambia de importe, cuenta ni fecha de cobro, ni se quita: es lo que hay en el banco y el cuadre es exacto.
    /// </summary>
    [TestClass]
    public class OrigenPrepagosTests
    {
        private static readonly DateTime COBRO = new DateTime(2026, 11, 28);

        private static PrepagoGuardado Guardado(string origen, decimal importe = 120m) => new PrepagoGuardado
        {
            Id = 7,
            Importe = importe,
            CuentaContable = "57200013  ",
            ConceptoAdicional = "Enlace pago pedido 932185 ABC123",
            FechaCobro = COBRO,
            Origen = origen
        };

        private static PrepagoDTO Dto(decimal importe = 120m, string cuenta = "57200013", DateTime? fecha = null) => new PrepagoDTO
        {
            ConceptoAdicional = "Enlace pago pedido 932185 ABC123",
            Importe = importe,
            CuentaContable = cuenta,
            FechaCobro = fecha
        };

        [TestMethod]
        public void Normalizar_SoloLosConocidos()
        {
            Assert.AreEqual(OrigenesPrepago.ENLACE_TPV, OrigenesPrepago.Normalizar(" enlace_tpv "));
            Assert.AreEqual(OrigenesPrepago.CANAL_EXTERNO, OrigenesPrepago.Normalizar("CANAL_EXTERNO"));
            Assert.IsNull(OrigenesPrepago.Normalizar("TRANSFERENCIA"));
            Assert.IsNull(OrigenesPrepago.Normalizar(null));
        }

        [TestMethod]
        public void Automatico_NoCambiaImporteCuentaNiFecha()
        {
            Assert.IsNotNull(ReglaPrepagoAutomatico.MotivoAlGuardarPedido(new[] { Guardado("ENLACE_TPV") }, new[] { Dto(importe: 100m) }, false));
            Assert.IsNotNull(ReglaPrepagoAutomatico.MotivoAlGuardarPedido(new[] { Guardado("ENLACE_TPV") }, new[] { Dto(cuenta: "57200001") }, false));
            Assert.IsNotNull(ReglaPrepagoAutomatico.MotivoAlGuardarPedido(new[] { Guardado("ENLACE_TPV") }, new[] { Dto(fecha: COBRO.AddDays(1)) }, false));
        }

        [TestMethod]
        public void Automatico_SinCambios_OCuentaConEspacios_OSinFecha_SePuedeGuardar()
        {
            Assert.IsNull(ReglaPrepagoAutomatico.MotivoAlGuardarPedido(new[] { Guardado("APP") }, new[] { Dto() }, true));
            Assert.IsNull(ReglaPrepagoAutomatico.MotivoAlGuardarPedido(new[] { Guardado("APP") }, new[] { Dto(cuenta: "57200013  ") }, true));
            Assert.IsNull(ReglaPrepagoAutomatico.MotivoAlGuardarPedido(new[] { Guardado("APP") }, new[] { Dto(fecha: COBRO.AddHours(15)) }, true), "Con hora, solo cuenta el día");
        }

        [TestMethod]
        public void AMano_SeModificaComoSiempre()
        {
            Assert.IsNull(ReglaPrepagoAutomatico.MotivoAlGuardarPedido(new[] { Guardado(null) }, new[] { Dto(importe: 1m, cuenta: "57000000") }, true));
            Assert.IsNull(ReglaPrepagoAutomatico.MotivoAlGuardarPedido(new[] { Guardado(null) }, new PrepagoDTO[0], true), "Uno a mano se quita con la versión comprobada");
        }

        [TestMethod]
        public void Automatico_NoSeQuitaConVersionComprobada_YSinVersionSeConserva()
        {
            string motivo = ReglaPrepagoAutomatico.MotivoAlGuardarPedido(new[] { Guardado("PAGO_PLAZOS") }, new PrepagoDTO[0], true);

            StringAssert.Contains(motivo, "pago a plazos");
            Assert.IsNull(ReglaPrepagoAutomatico.MotivoAlGuardarPedido(new[] { Guardado("PAGO_PLAZOS") }, null, false),
                "Sin versión el PUT no quita nada (#873): no hace falta rechazar");
        }

        [TestMethod]
        public void Mensaje_DeUsted_PorOrigen()
        {
            Assert.AreEqual("Este prepago viene de un cobro con tarjeta y no se puede modificar: es lo que hay en el banco. " +
                "Si hay que devolver el dinero, haga la devolución del cobro.", ReglaPrepagoAutomatico.Mensaje("ENLACE_TPV"));
            StringAssert.Contains(ReglaPrepagoAutomatico.Mensaje("CANAL_EXTERNO"), "canal externo");
        }

        [TestMethod]
        public void OrigenesAGuardar_SoloLosConocidosYConId()
        {
            var aGuardar = new OrigenesPrepagosAGuardar();
            var conId = new Prepago { Id = 5 };
            aGuardar.Apuntar(conId, "canal_externo");
            aGuardar.Apuntar(new Prepago { Id = 6 }, "a mano");
            aGuardar.Apuntar(new Prepago { Id = 0 }, "APP");

            Dictionary<int, string> porId = aGuardar.PorId();

            Assert.AreEqual(1, porId.Count);
            Assert.AreEqual(OrigenesPrepago.CANAL_EXTERNO, porId[5]);
        }

        [TestMethod]
        public void Sql_ElOrigenNuncaSeCambia_YElPermisoEsDeSesion()
        {
            StringAssert.Contains(RepositorioOrigenPrepagos.SQL_MARCAR, "Origen IS NULL");
            StringAssert.Contains(PermisoPrepagosAutomaticos.SQL_PERMITIR, "sp_set_session_context");
            StringAssert.Contains(PermisoPrepagosAutomaticos.SQL_PERMITIR, PermisoPrepagosAutomaticos.CLAVE);
        }

        [TestMethod]
        public void Controlador_PutConPrepagoAutomaticoCambiado_DaElMotivo()
        {
            var controller = new PedidosVentaController(A.Fake<NVEntities>());
            var origenes = A.Fake<IRepositorioOrigenPrepagos>();
            A.CallTo(() => origenes.Leer(A<string>._, A<int>._)).Returns(new Dictionary<int, string> { { 7, "APP" } });
            var fechas = A.Fake<IRepositorioFechaCobroPrepagos>();
            A.CallTo(() => fechas.Leer(A<string>._, A<int>._)).Returns(new Dictionary<int, DateTime>());
            controller.RepositorioOrigenPrepagos = origenes;
            controller.RepositorioFechaCobroPrepagos = fechas;
            var cabecera = new CabPedidoVta { Empresa = "1", Número = 932185 };
            cabecera.Prepagos.Add(new Prepago { Id = 7, Importe = 120m, CuentaContable = "57200013", ConceptoAdicional = "Tarjeta app pedido 932185 X" });
            var pedido = new PedidoVentaDTO { empresa = "1", numero = 932185 };
            pedido.Prepagos.Add(new PrepagoDTO { ConceptoAdicional = "Tarjeta app pedido 932185 X", Importe = 100m, CuentaContable = "57200013" });

            string motivo = controller.MotivoPrepagoAutomaticoAlModificar(cabecera, pedido, false);

            StringAssert.Contains(motivo, "cobro con tarjeta");
        }
    }
}
