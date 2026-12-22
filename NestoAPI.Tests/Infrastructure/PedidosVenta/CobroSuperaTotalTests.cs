using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Infraestructure.Exceptions;
using NestoAPI.Infraestructure.PedidosVenta;
using NestoAPI.Models;
using NestoAPI.Models.PedidosVenta;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Threading.Tasks;

namespace NestoAPI.Tests.Infrastructure.PedidosVenta
{
    /// <summary>
    /// Carlos 22/12/26 (pedido 933660): el PUT que baja el total y deja lo ya cobrado por encima → 409 COBRO_SUPERA_TOTAL confirmable, solo
    /// si el cliente manda AvisaCobroSuperaTotal = true; confirmado, rastro y campana a Administración. El Edén no pregunta; si ya sobraba y
    /// no empeora, tampoco.
    /// </summary>
    [TestClass]
    public class CobroSuperaTotalTests
    {
        private const int PEDIDO = 933660;

        private static PedidoVentaDTO Put(bool? avisa = true, bool? confirmar = null, string cliente = "41858") =>
            new PedidoVentaDTO { empresa = "1", numero = PEDIDO, cliente = cliente, contacto = "0", AvisaCobroSuperaTotal = avisa, ConfirmarCobroSuperaTotal = confirmar };

        private static LinPedidoVta Linea(decimal total, short estado = -1) => new LinPedidoVta { Total = total, Estado = estado };

        private static ServicioCobroSuperaTotal Servicio(decimal enlaces = 0, ILectorCobroPedido lector = null)
        {
            if (lector == null)
            {
                lector = A.Fake<ILectorCobroPedido>();
                A.CallTo(() => lector.EnlacesCobradosSinPrepago(A<string>._, A<int>._)).Returns(enlaces);
            }
            return new ServicioCobroSuperaTotal(lector, _ => { });
        }

        // ---------- La regla ----------

        [TestMethod]
        public void TotalSinFacturar_PendienteEnCursoYAlbaran_SinPresupuestosNotasNiFacturadas()
        {
            decimal total = ReglaCobroSuperaTotal.TotalSinFacturar(new[]
            {
                Linea(10M, Constantes.EstadosLineaVenta.PENDIENTE), Linea(5M, Constantes.EstadosLineaVenta.EN_CURSO), Linea(2.5M, Constantes.EstadosLineaVenta.ALBARAN),
                Linea(100M, Constantes.EstadosLineaVenta.PRESUPUESTO), Linea(100M, Constantes.EstadosLineaVenta.NOTA_ENTREGA), Linea(100M, Constantes.EstadosLineaVenta.FACTURA),
                null
            });
            Assert.AreEqual(17.5M, total);
        }

        [TestMethod]
        public void Caso933660_QuitarLosPortes_Sobran8_47()
        {
            ResultadoCobroSuperaTotal r = ReglaCobroSuperaTotal.Evaluar(ReglaCobroSuperaTotal.Cobrado(new[] { 48.34M }, 0), 48.34M, 39.87M);
            Assert.IsTrue(r.Empeora);
            Assert.AreEqual(8.47M, r.Sobra);
            Assert.AreEqual(0M, r.SobraAntes);
            Assert.AreEqual("Con este cambio sobran 8,47 € de lo que el cliente ya ha pagado. ¿Quiere guardar igualmente? Se avisará a Administración.",
                ReglaCobroSuperaTotal.Mensaje(r));
        }

        [TestMethod]
        public void YaSobrabaYNoEmpeora_NoPregunta_SiEmpeora_Si()
        {
            Assert.IsFalse(ReglaCobroSuperaTotal.Evaluar(60M, 70M, 65M).Empeora, "sigue sin sobrar");
            Assert.IsFalse(ReglaCobroSuperaTotal.Evaluar(60M, 50M, 50M).Empeora, "ya sobraba y no cambia");
            ResultadoCobroSuperaTotal r = ReglaCobroSuperaTotal.Evaluar(60M, 50M, 40M);
            Assert.IsTrue(r.Empeora, "ya sobraba y ahora sobra más");
            Assert.AreEqual(10M, r.SobraAntes);
            Assert.AreEqual(20M, r.Sobra);
        }

        [TestMethod]
        public void UnCentimoDeRedondeo_NoEsSobrar()
        {
            Assert.IsFalse(ReglaCobroSuperaTotal.Evaluar(48.344M, 50M, 48.34M).Empeora);
            Assert.IsTrue(ReglaCobroSuperaTotal.Evaluar(48.35M, 50M, 48.34M).Empeora);
        }

        [TestMethod]
        public void Cobrado_PrepagosMasEnlacesSinPrepago_NuncaNegativo()
        {
            Assert.AreEqual(30M, ReglaCobroSuperaTotal.Cobrado(new[] { 10M, 5M }, 15M));
            Assert.AreEqual(0M, ReglaCobroSuperaTotal.Cobrado(new[] { 10M, -50M }, 0));
            Assert.AreEqual(10M, ReglaCobroSuperaTotal.Cobrado(null, 10M));
        }

        [DataTestMethod]
        [DataRow(null, DisplayName = "sin el campo (NestoApp, TiendasNuevaVision, Nesto viejo)")]
        [DataRow(false, DisplayName = "AvisaCobroSuperaTotal = false")]
        public void SinAvisar_NoSeMira(bool? avisa)
        {
            Assert.IsFalse(ReglaCobroSuperaTotal.HayQueMirar(Put(avisa), 48.34M, 39.87M));
        }

        [TestMethod]
        public void ElEden_OElTotalNoBaja_NoSeMira()
        {
            Assert.IsFalse(ReglaCobroSuperaTotal.HayQueMirar(Put(cliente: Constantes.ClientesEspeciales.EL_EDEN + "  "), 48.34M, 39.87M));
            Assert.IsFalse(ReglaCobroSuperaTotal.HayQueMirar(Put(), 39.87M, 48.34M), "sube");
            Assert.IsFalse(ReglaCobroSuperaTotal.HayQueMirar(Put(), 39.87M, 39.87M), "igual");
            Assert.IsTrue(ReglaCobroSuperaTotal.HayQueMirar(Put(), 48.34M, 39.87M));
        }

        // ---------- El servicio ----------

        [TestMethod]
        public void Servicio_SinConfirmar_409ConLosDetalles()
        {
            var ex = Assert.ThrowsException<NestoBusinessException>(() => Servicio().Comprobar(Put(), 48.34M, 39.87M, new[] { 48.34M }));

            Assert.AreEqual(HttpStatusCode.Conflict, ex.StatusCode);
            Assert.AreEqual(ReglaCobroSuperaTotal.ERROR_CODE, ex.GetErrorCode());
            Assert.AreEqual("COBRO_SUPERA_TOTAL", ex.GetErrorCode());
            Assert.AreEqual(true, ex.Context.AdditionalData["puedeConfirmar"]);
            Assert.AreEqual(48.34M, ex.Context.AdditionalData["cobrado"]);
            Assert.AreEqual(48.34M, ex.Context.AdditionalData["totalAnterior"]);
            Assert.AreEqual(39.87M, ex.Context.AdditionalData["totalNuevo"]);
            Assert.AreEqual(8.47M, ex.Context.AdditionalData["sobra"]);
            Assert.AreEqual(0M, ex.Context.AdditionalData["sobraAntes"]);
            StringAssert.StartsWith(ex.Message, "Con este cambio sobran 8,47 €");
        }

        [TestMethod]
        public void Servicio_Confirmado_DevuelveElResultado()
        {
            ResultadoCobroSuperaTotal r = Servicio().Comprobar(Put(confirmar: true), 48.34M, 39.87M, new[] { 48.34M });
            Assert.IsNotNull(r);
            Assert.AreEqual(8.47M, r.Sobra);
        }

        [TestMethod]
        public void Servicio_EnlaceCobradoSinPrepago_Cuenta()
        {
            var ex = Assert.ThrowsException<NestoBusinessException>(() => Servicio(enlaces: 48.34M).Comprobar(Put(), 48.34M, 39.87M, new decimal[0]));
            Assert.AreEqual(8.47M, ex.Context.AdditionalData["sobra"]);
        }

        [TestMethod]
        public void Servicio_SinAvisar_NiSeLeenLosEnlaces()
        {
            ILectorCobroPedido lector = A.Fake<ILectorCobroPedido>();
            Assert.IsNull(Servicio(lector: lector).Comprobar(Put(avisa: null), 48.34M, 39.87M, new[] { 48.34M }));
            A.CallTo(lector).MustNotHaveHappened();
        }

        [TestMethod]
        public void Servicio_NoSobra_Null()
        {
            Assert.IsNull(Servicio().Comprobar(Put(), 100M, 60M, new[] { 50M }));
        }

        [TestMethod]
        public void Servicio_LosEnlacesNoSeLeen_CuentanSoloLosPrepagos()
        {
            ILectorCobroPedido lector = A.Fake<ILectorCobroPedido>();
            A.CallTo(() => lector.EnlacesCobradosSinPrepago(A<string>._, A<int>._)).Throws(new InvalidOperationException("sin BD"));
            var errores = new List<Exception>();
            var servicio = new ServicioCobroSuperaTotal(lector, errores.Add);

            Assert.IsNull(servicio.Comprobar(Put(), 48.34M, 39.87M, new decimal[0]), "sin prepagos ni enlaces legibles, nada que decir");
            Assert.AreEqual(1, errores.Count);
            var ex = Assert.ThrowsException<NestoBusinessException>(() => servicio.Comprobar(Put(), 48.34M, 39.87M, new[] { 48.34M }));
            Assert.AreEqual(8.47M, ex.Context.AdditionalData["sobra"]);
        }

        // ---------- El aviso a Administración y el rastro ----------

        private static ResultadoCobroSuperaTotal Caso() => ReglaCobroSuperaTotal.Evaluar(48.34M, 48.34M, 39.87M);

        [TestMethod]
        public void Notificacion_PedidoClienteYCuantoSobra()
        {
            var n = ReglaCobroSuperaTotal.Notificacion(ReglaCobroSuperaTotal.Aviso("1", PEDIDO, "41858 ", "0", "PELUQUERÍA ANA ", Caso(), "NUEVAVISION\\Paloma"));
            Assert.AreEqual("Cobro de más en el pedido 933660", n.Titulo);
            Assert.AreEqual("El pedido 933660 del cliente 41858 (PELUQUERÍA ANA) se queda en 39,87 € y ya ha pagado 48,34 €: sobran 8,47 €. " +
                "Devuélvalos o déjelos a cuenta. Paloma lo ha guardado sabiéndolo.", n.Cuerpo);
            Assert.AreEqual(ReglaCobroSuperaTotal.TIPO_AVISO, n.Tipo);
            Assert.AreEqual("933660", n.Datos["pedido"]);
        }

        [TestMethod]
        public async Task AvisarAdministracion_UnaCampanaPorPersona_ConDominio_YUnFalloNoParaALosDemas()
        {
            var avisados = new List<string>();
            int n = await ServicioCobroSuperaTotal.AvisarAdministracion(ReglaCobroSuperaTotal.Aviso("1", PEDIDO, "41858", "0", null, Caso(), "Paloma"),
                () => new List<string> { "Ana", "NUEVAVISION\\Luis", "ana", " ", "Roto" },
                (u, notificacion) =>
                {
                    if (u.EndsWith("Roto", StringComparison.Ordinal))
                    {
                        throw new InvalidOperationException("caído");
                    }
                    avisados.Add(u);
                    return Task.CompletedTask;
                });
            CollectionAssert.AreEqual(new List<string> { "NUEVAVISION\\Ana", "NUEVAVISION\\Luis" }, avisados);
            Assert.AreEqual(2, n);
        }

        [TestMethod]
        public void ProgramarAviso_PorElEncolador_YNuncaLanza()
        {
            AvisoCobroSuperaTotalDTO encolado = null;
            ServicioCobroSuperaTotal.ProgramarAviso(new AvisoCobroSuperaTotalDTO { Pedido = PEDIDO }, a => encolado = a);
            Assert.AreEqual(PEDIDO, encolado.Pedido);
            ServicioCobroSuperaTotal.ProgramarAviso(new AvisoCobroSuperaTotalDTO { Pedido = PEDIDO }, a => throw new InvalidOperationException("sin Hangfire"));
        }

        [TestMethod]
        public void Rastro_EnModificaciones()
        {
            Modificacion m = ReglaCobroSuperaTotal.Rastro("1  ", PEDIDO, "41858", Caso(), "NUEVAVISION\\Paloma");
            Assert.AreEqual("CobroSuperaTotal", m.Tabla);
            Assert.AreEqual("1/933660 cliente 41858: total 48.34, cobrado 48.34, sobraba 0.00", m.Anterior);
            Assert.AreEqual("Guardado con confirmación: total 39.87, sobran 8.47; aviso a Administración", m.Nuevo);
            Assert.AreEqual("NUEVAVISION\\Paloma", m.Usuario);
        }

        [TestMethod]
        public void Put_LaComprobacionVaDespuesDeCuponesEIvaYAntesDeLaAgenciaYDelGuardado()
        {
            string codigo = System.IO.File.ReadAllText(System.IO.Path.GetFullPath(System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory,
                @"..\..\..\NestoAPI\Controllers\PedidosVentaController.cs")));
            int put = codigo.IndexOf("public async Task<IHttpActionResult> PutPedidoVenta(", StringComparison.Ordinal);
            int totalAntes = codigo.IndexOf("decimal totalAnteriorCobro = ReglaCobroSuperaTotal.TotalSinFacturar(cabPedidoVta.LinPedidoVtas)", put, StringComparison.Ordinal);
            int bucleLineas = codigo.IndexOf("foreach (LinPedidoVta linea in cabPedidoVta.LinPedidoVtas.ToList())", put, StringComparison.Ordinal);
            int iva = codigo.IndexOf("AplicarIvaCabeceraAlGuardar(cabPedidoVta.IVA, lineasVivasTrasElPut.ToList()", put, StringComparison.Ordinal);
            int comprobar = codigo.IndexOf("ServicioDelCobroSuperaTotal().Comprobar(pedido, totalAnteriorCobro", put, StringComparison.Ordinal);
            int agencia = codigo.IndexOf("CambioFechaEnvio.CambiarFecha(envioACambiarEnAgencia", put, StringComparison.Ordinal);
            int guardar = codigo.IndexOf("await GuardarConChequeRegalo(planChequeRegalo, planCupon", put, StringComparison.Ordinal);
            int aviso = codigo.IndexOf("ServicioCobroSuperaTotal.ProgramarAviso(", put, StringComparison.Ordinal);
            Assert.IsTrue(totalAntes > put && totalAntes < bucleLineas, "el total de antes, antes de tocar las líneas");
            Assert.IsTrue(comprobar > iva && comprobar < agencia && agencia < guardar, "con las líneas definitivas y antes de la agencia y del guardado");
            Assert.IsTrue(aviso > guardar, "la campana, ya guardado");
        }
    }
}
