using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Infraestructure.PedidosCompra;
using NestoAPI.Models;
using NestoAPI.Models.PedidosCompra;
using System;
using System.Collections.Generic;
using System.Linq;

namespace NestoAPI.Tests.Infrastructure.PedidosCompra
{
    /// <summary>Épica Nesto#660: la previsión de una factura de compra (NestoAPI#930 y #929).</summary>
    [TestClass]
    public class PrevisualizacionFacturaCompraTests
    {
        private static readonly DateTime FECHA = new DateTime(2026, 12, 17);

        private static EntradaPrevisualizacionFacturaCompra Entrada(params LineaEntradaFacturaCompra[] lineas) => new EntradaPrevisualizacionFacturaCompra
        {
            Empresa = "1",
            Proveedor = "1252",
            FacturaProveedor = "F-1",
            Fecha = FECHA,
            FormaPago = "TRN",
            Plazo = "30D",
            PlazoPago = new PlazoPagoCompra { Plazo = "30D", NumeroPlazos = 1, DiasPrimerPlazo = 30 },
            Lineas = lineas.ToList(),
            CuentasPlan = new List<CuentaPlanCompra>
            {
                new CuentaPlanCompra { Cuenta = "62900000", Nombre = "Otros servicios", Estado = 0 },
                new CuentaPlanCompra { Cuenta = "60000000", Nombre = "Compras", Estado = 0 },
                new CuentaPlanCompra { Cuenta = "47200021", Nombre = "IVA soportado 21", Estado = 0 },
                new CuentaPlanCompra { Cuenta = "47200010", Nombre = "IVA soportado 10", Estado = 0 }
            },
            CuentasComprasGrupo = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { { "COS", "60000000" } },
            ParametrosIva = new List<ParametroIvaCompra>
            {
                new ParametroIvaCompra { CodigoIva = "G21", PorcentajeIva = 0.21M, CuentaSoportado = "47200021" },
                new ParametroIvaCompra { CodigoIva = "R10", PorcentajeIva = 0.10M, CuentaSoportado = "47200010" },
                new ParametroIvaCompra { CodigoIva = "EX", PorcentajeIva = 0M }
            }
        };

        private static LineaEntradaFacturaCompra Cuenta(string cuenta, decimal importe, string iva = "G21")
            => new LineaEntradaFacturaCompra { TipoLinea = "2", Producto = cuenta, Texto = "Gasto", Cantidad = 1, BaseImponible = importe, CodigoIva = iva, Departamento = "ADM" };

        [TestMethod]
        public void Construir_LineaDeCuentaYDeProducto_CuentasYAsientoCuadrado()
        {
            var producto = new LineaEntradaFacturaCompra { TipoLinea = "1", Producto = "12345", Grupo = "COS", Texto = "Crema", Cantidad = 2, BaseImponible = 5.04M, CodigoIva = "R10" };
            PrevisualizacionFacturaCompraDTO r = ReglaPrevisualizacionFacturaCompra.Construir(Entrada(Cuenta("62900000", 10.02M), producto));

            Assert.AreEqual("62900000", r.Lineas[0].Cuenta);
            Assert.AreEqual("Otros servicios", r.Lineas[0].NombreCuenta);
            Assert.AreEqual("60000000", r.Lineas[1].Cuenta, "Producto: la cuenta de compras de su grupo");
            Assert.AreEqual(17.66M, r.Total, "IVA redondeado por tipo (#933)");
            Assert.AreEqual(2, r.ImportesPorTipoIva.Count);
            Assert.AreEqual(r.Asiento.Sum(a => a.Debe), r.Asiento.Sum(a => a.Haber), "El asiento cuadra");
            ApunteAsientoPrevisualizacionDTO proveedor = r.Asiento.Single(a => a.TipoCuenta == ReglaPrevisualizacionFacturaCompra.TIPO_CUENTA_PROVEEDOR);
            Assert.AreEqual("1252", proveedor.Cuenta);
            Assert.AreEqual(17.66M, proveedor.Haber);
            Assert.AreEqual(2.10M, r.Asiento.Single(a => a.Cuenta == "47200021").Debe);
            Assert.IsTrue(r.PuedeContabilizarse);
            Assert.IsFalse(r.Avisos.Any());
        }

        [TestMethod]
        public void Construir_LineaDeTexto_NoCuenta()
        {
            var texto = new LineaEntradaFacturaCompra { TipoLinea = "0", Texto = "Nota" };
            PrevisualizacionFacturaCompraDTO r = ReglaPrevisualizacionFacturaCompra.Construir(Entrada(Cuenta("62900000", 100M), texto));

            Assert.AreEqual(1, r.Lineas.Count);
            Assert.AreEqual(121M, r.Total);
        }

        [TestMethod]
        public void Construir_CuentaQueNoExisteYCuentaAnulada_AvisanYBloquean()
        {
            EntradaPrevisualizacionFacturaCompra e = Entrada(Cuenta("62999999", 10M), Cuenta("62300000", 10M));
            e.CuentasPlan.Add(new CuentaPlanCompra { Cuenta = "62300000", Nombre = "Vieja", Estado = -1 });

            PrevisualizacionFacturaCompraDTO r = ReglaPrevisualizacionFacturaCompra.Construir(e);

            Assert.IsTrue(r.Avisos.Any(a => a.Codigo == ReglaPrevisualizacionFacturaCompra.CUENTA_NO_EXISTE && a.Mensaje.Contains("62999999")));
            Assert.IsTrue(r.Avisos.Any(a => a.Codigo == ReglaPrevisualizacionFacturaCompra.CUENTA_ANULADA && a.Mensaje.Contains("62300000 (Vieja)")));
            Assert.IsFalse(r.PuedeContabilizarse);
        }

        [TestMethod]
        public void Construir_LaMismaCuentaEnDosLineas_UnSoloAviso()
        {
            PrevisualizacionFacturaCompraDTO r = ReglaPrevisualizacionFacturaCompra.Construir(Entrada(Cuenta("62999999", 10M), Cuenta("62999999", 5M)));

            Assert.AreEqual(1, r.Avisos.Count(a => a.Codigo == ReglaPrevisualizacionFacturaCompra.CUENTA_NO_EXISTE));
            Assert.AreEqual(15M, r.Asiento.Single(a => a.Cuenta == "62999999").Debe, "Una línea del asiento por cuenta");
        }

        [TestMethod]
        public void Construir_ProductoDeGrupoSinCuenta_AvisaSinBloquear()
        {
            var producto = new LineaEntradaFacturaCompra { TipoLinea = "1", Producto = "1", Grupo = "APA", BaseImponible = 10M, CodigoIva = "G21" };
            PrevisualizacionFacturaCompraDTO r = ReglaPrevisualizacionFacturaCompra.Construir(Entrada(producto));

            AvisoFacturaCompraDTO aviso = r.Avisos.Single();
            Assert.AreEqual(ReglaPrevisualizacionFacturaCompra.SIN_CUENTA, aviso.Codigo);
            Assert.IsFalse(aviso.Bloquea);
            Assert.IsTrue(r.PuedeContabilizarse);
        }

        [TestMethod]
        public void Construir_TotalDistintoDelIndicado_AvisaSinBloquear()
        {
            EntradaPrevisualizacionFacturaCompra e = Entrada(Cuenta("62900000", 100M));
            e.TotalEsperado = 121.01M;

            PrevisualizacionFacturaCompraDTO r = ReglaPrevisualizacionFacturaCompra.Construir(e);

            AvisoFacturaCompraDTO aviso = r.Avisos.Single();
            Assert.AreEqual(ReglaPrevisualizacionFacturaCompra.TOTAL_DISTINTO, aviso.Codigo);
            StringAssert.Contains(aviso.Mensaje, "121,00 €");
            StringAssert.Contains(aviso.Mensaje, "121,01 €");
            Assert.IsTrue(r.PuedeContabilizarse);
        }

        [TestMethod]
        public void Construir_TotalIgualAlIndicado_SinAviso()
        {
            EntradaPrevisualizacionFacturaCompra e = Entrada(Cuenta("62900000", 100M));
            e.TotalEsperado = 121M;

            Assert.IsFalse(ReglaPrevisualizacionFacturaCompra.Construir(e).Avisos.Any());
        }

        [TestMethod]
        public void Construir_FacturaYaRegistrada_Bloquea()
        {
            EntradaPrevisualizacionFacturaCompra e = Entrada(Cuenta("62900000", 100M));
            e.YaRegistrada = new CrearFacturaCmpResponse { Factura = 88130, AsientoFactura = 5 };

            PrevisualizacionFacturaCompraDTO r = ReglaPrevisualizacionFacturaCompra.Construir(e);

            AvisoFacturaCompraDTO aviso = r.Avisos.Single(a => a.Codigo == ReglaPrevisualizacionFacturaCompra.FACTURA_YA_REGISTRADA);
            StringAssert.Contains(aviso.Mensaje, "88130");
            Assert.IsFalse(r.PuedeContabilizarse);
        }

        [TestMethod]
        public void Construir_FechaDeComprasCerrada_DaLaPropuesta()
        {
            EntradaPrevisualizacionFacturaCompra e = Entrada(Cuenta("62900000", 100M));
            e.ComprobacionFecha = new ComprobacionFechaCompra { EsValida = false, FechaPropuesta = new DateTime(2027, 1, 1) };

            PrevisualizacionFacturaCompraDTO r = ReglaPrevisualizacionFacturaCompra.Construir(e);

            Assert.AreEqual(new DateTime(2027, 1, 1), r.FechaPropuesta);
            Assert.IsTrue(r.Avisos.Any(a => a.Codigo == ReglaPrevisualizacionFacturaCompra.FECHA_COMPRAS_CERRADA && a.Bloquea));
        }

        [TestMethod]
        public void Construir_DosPlazos_RepartoComoLaFacturaYPrimerVencimientoPorElPlazo()
        {
            EntradaPrevisualizacionFacturaCompra e = Entrada(Cuenta("62900000", 100M));
            e.PlazoPago = new PlazoPagoCompra { NumeroPlazos = 2, DiasPrimerPlazo = 30, DiasEntrePlazos = 30 };
            e.Lineas[0].BaseImponible = 100.01M; // 121,01 → 60,51 + 60,50

            PrevisualizacionFacturaCompraDTO r = ReglaPrevisualizacionFacturaCompra.Construir(e);

            Assert.AreEqual(2, r.Vencimientos.Count);
            Assert.AreEqual(FECHA.AddDays(30), r.Vencimientos[0].Fecha);
            Assert.AreEqual(FECHA.AddDays(60), r.Vencimientos[1].Fecha);
            Assert.AreEqual(r.Total, r.Vencimientos.Sum(v => v.Importe));
            Assert.AreEqual("TRN", r.Vencimientos[0].FormaPago);
        }

        [TestMethod]
        public void Construir_PrimerVencimientoDeLaCabecera_SeRespetaSiNoEsAnterior()
        {
            EntradaPrevisualizacionFacturaCompra e = Entrada(Cuenta("62900000", 100M));
            e.PrimerVencimiento = new DateTime(2027, 2, 5);

            Assert.AreEqual(new DateTime(2027, 2, 5), ReglaPrevisualizacionFacturaCompra.Construir(e).Vencimientos.Single().Fecha);
        }

        [TestMethod]
        public void Construir_PlazoQueNoExiste_UnVencimientoYAviso()
        {
            EntradaPrevisualizacionFacturaCompra e = Entrada(Cuenta("62900000", 100M));
            e.PlazoPago = null;

            PrevisualizacionFacturaCompraDTO r = ReglaPrevisualizacionFacturaCompra.Construir(e);

            Assert.AreEqual(121M, r.Vencimientos.Single().Importe);
            Assert.IsTrue(r.Avisos.Any(a => a.Codigo == ReglaPrevisualizacionFacturaCompra.PLAZO_NO_EXISTE && !a.Bloquea));
        }

        [TestMethod]
        public void Construir_Abono_ElAsientoVaAlReves()
        {
            PrevisualizacionFacturaCompraDTO r = ReglaPrevisualizacionFacturaCompra.Construir(Entrada(Cuenta("62900000", -100M)));

            Assert.AreEqual(-121M, r.Total);
            Assert.AreEqual(100M, r.Asiento.Single(a => a.Cuenta == "62900000").Haber);
            Assert.AreEqual(121M, r.Asiento.Single(a => a.TipoCuenta == ReglaPrevisualizacionFacturaCompra.TIPO_CUENTA_PROVEEDOR).Debe);
        }

        [TestMethod]
        public void Construir_SinLineasConImporte_Bloquea()
        {
            PrevisualizacionFacturaCompraDTO r = ReglaPrevisualizacionFacturaCompra.Construir(Entrada());

            Assert.IsTrue(r.Avisos.Any(a => a.Codigo == ReglaPrevisualizacionFacturaCompra.SIN_LINEAS));
            Assert.IsFalse(r.PuedeContabilizarse);
        }

        [TestMethod]
        public void EntradaDesdePedido_QuitaProductosACeroYPoneElProntoPagoDelPlazo()
        {
            var pedido = new PedidoCompraDTO
            {
                Proveedor = "1252",
                Lineas = new List<LineaPedidoCompraDTO>
                {
                    new LineaPedidoCompraDTO { TipoLinea = Constantes.TiposLineaCompra.PRODUCTO, Producto = "1", Cantidad = 0, PrecioUnitario = 10M },
                    new LineaPedidoCompraDTO { TipoLinea = Constantes.TiposLineaCompra.CUENTA_CONTABLE, Producto = "62900000", Cantidad = 1, PrecioUnitario = 100M }
                }
            };

            EntradaPrevisualizacionFacturaCompra e = CreadorFacturaCompra.EntradaDesdePedido(pedido, FECHA, new PlazoPagoCompra { DtoProntoPago = 0.02M, NumeroPlazos = 1 }, 98M);

            Assert.AreEqual(1, e.Lineas.Count);
            Assert.AreEqual(98M, e.Lineas[0].BaseImponible, "Con el 2 % de pronto pago del plazo");
            Assert.AreEqual(98M, e.TotalEsperado);
            Assert.AreEqual("1", e.Empresa);
            Assert.IsNull(e.Pedido);
        }

        [TestMethod]
        public void CrearFacturaCmpRequest_SinEnsayo_EsFalse()
        {
            // NestoAPI#930: la conciliación del banco, Amazon y Meta no lo mandan y deben seguir contabilizando
            var request = Newtonsoft.Json.JsonConvert.DeserializeObject<CrearFacturaCmpRequest>("{\"CrearPago\": true}");

            Assert.IsFalse(request.Ensayo);
            Assert.IsNull(request.TotalEsperado);
        }
    }
}
