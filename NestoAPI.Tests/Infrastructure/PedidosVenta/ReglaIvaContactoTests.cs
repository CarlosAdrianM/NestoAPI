using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Infraestructure;
using NestoAPI.Infraestructure.PedidosVenta;
using NestoAPI.Models;
using NestoAPI.Models.PedidosVenta;
using NestoAPI.Models.PedidosBase;
using System.Collections.Generic;

namespace NestoAPI.Tests.Infrastructure.PedidosVenta
{
    /// <summary>Pedido 929498 (28/10/26): el IVA del pedido es el del contacto de la ficha.</summary>
    [TestClass]
    public class ReglaIvaContactoTests
    {
        private static PedidoVentaDTO Pedido(string iva) => new PedidoVentaDTO
        {
            cliente = "29382", contacto = "1", iva = iva, ParametrosIva = new List<ParametrosIvaBase> { new ParametrosIvaBase { CodigoIvaProducto = "G21", PorcentajeIvaProducto = 0.21m } }
        };

        [TestMethod]
        public void Ajustar_ContactoDeRecargo_SustituyeElIvaYVaciaLosParametros()
        {
            PedidoVentaDTO pedido = Pedido("G21");

            string venia = ReglaIvaContacto.Ajustar(pedido, "E52 ");

            Assert.AreEqual("G21", venia);
            Assert.AreEqual("E52", pedido.iva);
            Assert.IsNull(pedido.ParametrosIva, "se recargan para el IVA bueno");
            StringAssert.Contains(ReglaIvaContacto.MensajeElmah(pedido, venia), "29382/1 venía con IVA G21");
        }

        [TestMethod]
        public void Ajustar_MismoIva_NoTocaNada()
        {
            PedidoVentaDTO pedido = Pedido("E52");

            Assert.IsNull(ReglaIvaContacto.Ajustar(pedido, "E52"));
            Assert.AreEqual("E52", pedido.iva);
            Assert.IsNotNull(pedido.ParametrosIva);
        }

        [TestMethod]
        public void Ajustar_SinIvaEnElPedido_SeRespeta_YSinIvaEnLaFicha_Tampoco()
        {
            PedidoVentaDTO sinIva = Pedido(null);
            Assert.IsNull(ReglaIvaContacto.Ajustar(sinIva, "E52"), "sin IVA es una decisión explícita del usuario");
            Assert.IsNull(sinIva.iva);

            PedidoVentaDTO fichaSinIva = Pedido("G21");
            Assert.IsNull(ReglaIvaContacto.Ajustar(fichaSinIva, null));
            Assert.AreEqual("G21", fichaSinIva.iva);
        }

        // ---- Excepción de los canales externos (Carlos 03/12/26, caso 932434 de Nesto): «IM»/«EX» con prepago CANAL_EXTERNO ----

        private static PedidoVentaDTO PedidoAmazon(string iva, string origenPrepago = OrigenesPrepago.CANAL_EXTERNO, string ivaLineas = "EX")
        {
            PedidoVentaDTO pedido = Pedido(iva);
            pedido.empresa = "1";
            pedido.cliente = "40000";
            pedido.contacto = "0";
            pedido.Prepagos = new List<PrepagoDTO>
            {
                new PrepagoDTO { Importe = 55.11m, CuentaContable = "55500014", ConceptoAdicional = "Amazon.co.uk FBA 206-1234567-7654321", Origen = origenPrepago }
            };
            pedido.Lineas = new List<LineaPedidoVentaDTO>
            {
                new LineaPedidoVentaDTO { tipoLinea = Constantes.TiposLineaVenta.PRODUCTO, Producto = "17404", iva = ivaLineas, Cantidad = 1, PrecioUnitario = 55.11m },
                new LineaPedidoVentaDTO { tipoLinea = Constantes.TiposLineaVenta.TEXTO, texto = "El IVA ha sido recaudado..." }
            };
            return pedido;
        }

        private static List<ParametrosIvaBase> Parametros(string codigo, decimal iva, decimal re = 0m)
            => new List<ParametrosIvaBase> { new ParametrosIvaBase { CodigoIvaProducto = codigo, PorcentajeIvaProducto = iva, PorcentajeRecargoEquivalencia = re } };

        [TestMethod]
        public void Ajustar_AmazonReinoUnidoConIM_YPrepagoDeCanalExterno_SeRespetaElIva()
        {
            PedidoVentaDTO pedido = PedidoAmazon("IM");

            Assert.IsNull(ReglaIvaContacto.Ajustar(pedido, "G21", false), "no hay nada que avisar a ELMAH");
            Assert.AreEqual("IM", pedido.iva);
            Assert.IsNull(pedido.ParametrosIva, "los de la ficha (G21) no valen: el POST lee los de IM");
        }

        [TestMethod]
        public void Ajustar_AmazonSuizaConEX_EnMinusculasYConEspacios_SeRespetaYSeNormaliza()
        {
            PedidoVentaDTO pedido = PedidoAmazon(" ex ", origenPrepago: "canal_externo");

            Assert.IsNull(ReglaIvaContacto.Ajustar(pedido, "G21", false));
            Assert.AreEqual("EX", pedido.iva);
        }

        [TestMethod]
        public void Ajustar_IMSinPrepagoDeCanalExterno_ComoEl28deOctubre()
        {
            PedidoVentaDTO aMano = PedidoAmazon("IM", origenPrepago: null);
            Assert.AreEqual("IM", ReglaIvaContacto.Ajustar(aMano, "G21", false), "un prepago a mano no abre la excepción");
            Assert.AreEqual("G21", aMano.iva);

            PedidoVentaDTO deLaApp = PedidoAmazon("EX", origenPrepago: OrigenesPrepago.APP);
            Assert.AreEqual("EX", ReglaIvaContacto.Ajustar(deLaApp, "G21", false), "otro origen automático tampoco");
            Assert.AreEqual("G21", deLaApp.iva);

            PedidoVentaDTO sinPrepagos = PedidoAmazon("EX");
            sinPrepagos.Prepagos = null;
            Assert.AreEqual("EX", ReglaIvaContacto.Ajustar(sinPrepagos, "G21", false));
            Assert.AreEqual("G21", sinPrepagos.iva);
        }

        [TestMethod]
        public void Ajustar_OtroIvaConPrepagoDeCanalExterno_MandaLaFicha()
        {
            // Regresión del 929498: un IVA que no es IM ni EX se sustituye aunque el pedido venga de un canal externo
            PedidoVentaDTO pedido = PedidoAmazon("G21");

            Assert.AreEqual("G21", ReglaIvaContacto.Ajustar(pedido, "E52", false));
            Assert.AreEqual("E52", pedido.iva);
        }

        [TestMethod]
        public void Ajustar_ClienteDeLaTiendaConIMyPrepagoDeCanalExterno_NoAbreLaExcepcion()
        {
            PedidoVentaDTO pedido = PedidoAmazon("IM");

            Assert.AreEqual("IM", ReglaIvaContacto.Ajustar(pedido, "G21", true));
            Assert.AreEqual("G21", pedido.iva);
        }

        [TestMethod]
        public void MotivoIvaCanalExterno_LineasEXal0_EsValido()
        {
            Assert.IsNull(ReglaIvaContacto.MotivoIvaCanalExterno(PedidoAmazon("IM"), Parametros("EX", 0m), false));
            Assert.IsNull(ReglaIvaContacto.MotivoIvaCanalExterno(PedidoAmazon("EX"), Parametros("EX", 0m), false));
        }

        [TestMethod]
        public void MotivoIvaCanalExterno_FaltaLaCombinacionEnParametrosIVA_MensajeClaro()
        {
            string motivo = ReglaIvaContacto.MotivoIvaCanalExterno(PedidoAmazon("EX"), new List<ParametrosIvaBase>(), false);

            StringAssert.Contains(motivo, "la combinación EX + EX no está en los parámetros de IVA (ParametrosIVA) de la empresa 1");
            StringAssert.Contains(motivo, "Avise a Informática");
        }

        [TestMethod]
        public void MotivoIvaCanalExterno_CombinacionConPorcentaje_SeRechaza()
        {
            string motivo = ReglaIvaContacto.MotivoIvaCanalExterno(PedidoAmazon("IM", ivaLineas: "G21"), Parametros("G21", 0.21m), false);

            StringAssert.Contains(motivo, "saldría con IVA");
            StringAssert.Contains(motivo, "21 % de IVA");
        }

        [TestMethod]
        public void CalcularImportesLinea_CabeceraIMyLineaEXal0_LaLineaSaleSinIva()
        {
            // Los importes de la línea los calcula el gestor con el IVA de CABECERA que se respeta (IM) y el de la línea (EX)
            var servicio = A.Fake<IServicioPedidosVenta>();
            A.CallTo(() => servicio.LeerParametroIVA("1", "IM", "EX")).Returns(new ParametroIVA { C__IVA = 0, C__RE = 0 });
            var linea = new LinPedidoVta { Empresa = "1", IVA = "EX", Cantidad = 1, Precio = 55.11m, Aplicar_Dto = false };

            new GestorPedidosVenta(servicio).CalcularImportesLinea(linea, "IM");

            Assert.AreEqual(55.11m, linea.Base_Imponible);
            Assert.AreEqual(0m, linea.ImporteIVA);
            Assert.AreEqual(55.11m, linea.Total, "el total del pedido es lo que paga Amazon (= el prepago)");
        }

        [TestMethod]
        public void MotivoIvaCanalExterno_SinLaExcepcion_NoDiceNada()
        {
            // Un pedido normal lo valida ValidarIvaLineas, como siempre
            Assert.IsNull(ReglaIvaContacto.MotivoIvaCanalExterno(PedidoAmazon("G21"), new List<ParametrosIvaBase>(), false));
            Assert.IsNull(ReglaIvaContacto.MotivoIvaCanalExterno(PedidoAmazon("IM", origenPrepago: null), new List<ParametrosIvaBase>(), false));
        }
    }
}
