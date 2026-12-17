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
            // Las líneas de cuenta van una a una, como prdCrearFacturaCmp (con su texto, departamento y centro de coste)
            CollectionAssert.AreEqual(new[] { 10M, 5M }, r.Asiento.Where(a => a.Cuenta == "62999999").Select(a => a.Debe).ToArray());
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

        // ===== Contraste con prdCrearFacturaCmp y asientos reales (17/12/26): IRPF, descuentos y lo que el procedimiento rechaza =====

        [TestMethod]
        public void Construir_ProfesionalConIrpf_ComoElAsientoReal()
        {
            // Real: base 2.625,00, IVA 0, IRPF 15 % = 393,75 → proveedor 2.231,25 al Haber, 393,75 al Haber del IRPF, 2.625,00 al Debe
            EntradaPrevisualizacionFacturaCompra e = Entrada(new LineaEntradaFacturaCompra
            {
                TipoLinea = "2", Producto = "62300000", Texto = "Servicios", Cantidad = 1, Bruto = 2625M, BaseImponible = 2625M, CodigoIva = "EX", PorcentajeIrpf = 0.15M
            });
            e.CuentasPlan.Add(new CuentaPlanCompra { Cuenta = "62300000", Nombre = "Servicios profesionales", Estado = 0 });
            e.CuentasEmpresa = new CuentasEmpresaCompra { ProveedorIrpf = "IRPF1", ContactoProveedorIrpf = "0" };

            PrevisualizacionFacturaCompraDTO r = ReglaPrevisualizacionFacturaCompra.Construir(e);

            Assert.AreEqual(2625M, r.TotalAntesIrpf);
            Assert.AreEqual(393.75M, r.ImporteIrpf);
            Assert.AreEqual(2231.25M, r.Total, "Lo que se debe al proveedor");
            Assert.AreEqual(2625M, r.Asiento.Single(a => a.Cuenta == "62300000").Debe);
            Assert.AreEqual(393.75M, r.Asiento.Single(a => a.Cuenta == "IRPF1").Haber);
            Assert.AreEqual(2231.25M, r.Asiento.Single(a => a.Cuenta == "1252").Haber);
            Assert.AreEqual(r.Asiento.Sum(a => a.Debe), r.Asiento.Sum(a => a.Haber));
            Assert.AreEqual(2231.25M, r.Vencimientos.Single().Importe, "El efecto, por lo que se debe");
            Assert.IsTrue(r.PuedeContabilizarse);
        }

        [TestMethod]
        public void Construir_ProfesionalConIrpf_ElTotalIndicadoValeElAPagarOElDeAntes()
        {
            EntradaPrevisualizacionFacturaCompra e = Entrada(new LineaEntradaFacturaCompra
            {
                TipoLinea = "2", Producto = "62900000", Cantidad = 1, Bruto = 2625M, BaseImponible = 2625M, CodigoIva = "EX", PorcentajeIrpf = 0.15M
            });
            e.CuentasEmpresa = new CuentasEmpresaCompra { ProveedorIrpf = "IRPF1", ContactoProveedorIrpf = "0" };

            e.TotalEsperado = 2625M;
            Assert.IsFalse(ReglaPrevisualizacionFacturaCompra.Construir(e).Avisos.Any(a => a.Codigo == ReglaPrevisualizacionFacturaCompra.TOTAL_DISTINTO));
            e.TotalEsperado = 2231.25M;
            Assert.IsFalse(ReglaPrevisualizacionFacturaCompra.Construir(e).Avisos.Any(a => a.Codigo == ReglaPrevisualizacionFacturaCompra.TOTAL_DISTINTO));
            e.TotalEsperado = 2000M;
            Assert.IsTrue(ReglaPrevisualizacionFacturaCompra.Construir(e).Avisos.Any(a => a.Codigo == ReglaPrevisualizacionFacturaCompra.TOTAL_DISTINTO));
        }

        [TestMethod]
        public void Construir_IrpfSinProveedorDeIrpfEnLaEmpresa_Bloquea()
        {
            EntradaPrevisualizacionFacturaCompra e = Entrada(new LineaEntradaFacturaCompra
            {
                TipoLinea = "2", Producto = "62900000", Cantidad = 1, Bruto = 1000M, BaseImponible = 1000M, CodigoIva = "EX", PorcentajeIrpf = 0.15M
            });
            e.CuentasEmpresa = new CuentasEmpresaCompra();

            PrevisualizacionFacturaCompraDTO r = ReglaPrevisualizacionFacturaCompra.Construir(e);

            Assert.IsTrue(r.Avisos.Single(a => a.Codigo == ReglaPrevisualizacionFacturaCompra.IRPF_SIN_PROVEEDOR).Bloquea);
            Assert.IsFalse(r.PuedeContabilizarse);
        }

        [TestMethod]
        public void Construir_DescuentoDeProductoYPortes_ComoElAsientoReal()
        {
            // Real: 850,80 al Debe en 60000000 (bruto), 531,75 al Haber en 60000100 (descuento de producto), portes 8,50 al Debe en 62400000,
            // IVA 68,79 y proveedor 396,34
            var producto = new LineaEntradaFacturaCompra
            {
                TipoLinea = "1", Producto = "12345", Grupo = "COS", Texto = "Crema", Cantidad = 10, Bruto = 850.80M, DescuentoProducto = 0.625M,
                BaseImponible = 850.80M - 531.75M, CodigoIva = "G21"
            };
            var portes = new LineaEntradaFacturaCompra { TipoLinea = "2", Producto = "62400000", Texto = "Portes", Cantidad = 1, Bruto = 8.50M, BaseImponible = 8.50M, CodigoIva = "G21" };
            EntradaPrevisualizacionFacturaCompra e = Entrada(producto, portes);
            e.CuentasPlan.Add(new CuentaPlanCompra { Cuenta = "60000100", Nombre = "Descuentos sobre compras", Estado = 0 });
            e.CuentasPlan.Add(new CuentaPlanCompra { Cuenta = "62400000", Nombre = "Transportes", Estado = 0 });
            e.CuentasGrupo = new Dictionary<string, CuentasGrupoCompra>(StringComparer.OrdinalIgnoreCase)
            {
                { "COS", new CuentasGrupoCompra { Grupo = "COS", CtaCompras = "60000000", CtaAbonosCmp = "60800000", CtaDescuentosCmp = "60000100" } }
            };

            PrevisualizacionFacturaCompraDTO r = ReglaPrevisualizacionFacturaCompra.Construir(e);

            Assert.AreEqual(850.80M, r.Asiento.Single(a => a.Cuenta == "60000000").Debe, "El bruto a compras");
            Assert.AreEqual(531.75M, r.Asiento.Single(a => a.Cuenta == "60000100").Haber, "El descuento de producto aparte");
            Assert.AreEqual(8.50M, r.Asiento.Single(a => a.Cuenta == "62400000").Debe);
            Assert.AreEqual(68.79M, r.Asiento.Single(a => a.Cuenta == "47200021").Debe);
            Assert.AreEqual(396.34M, r.Asiento.Single(a => a.Cuenta == "1252").Haber);
            Assert.AreEqual(396.34M, r.Total);
            Assert.AreEqual(r.Asiento.Sum(a => a.Debe), r.Asiento.Sum(a => a.Haber), "El asiento cuadra");
            Assert.IsTrue(r.PuedeContabilizarse, string.Join(" ", r.Avisos.Select(a => a.Mensaje)));
        }

        [TestMethod]
        public void Construir_ProntoPago_ApunteEnLaCuentaDeLaEmpresa()
        {
            // 100 de bruto con 2 % de pronto pago: base 98, descuento 2 al Haber en la cuenta de pronto pago de compras
            var producto = new LineaEntradaFacturaCompra { TipoLinea = "1", Producto = "1", Grupo = "COS", Cantidad = 1, Bruto = 100M, DescuentoPP = 0.02M, BaseImponible = 98M, CodigoIva = "G21" };
            EntradaPrevisualizacionFacturaCompra e = Entrada(producto);
            e.CuentasPlan.Add(new CuentaPlanCompra { Cuenta = "60600000", Nombre = "Pronto pago", Estado = 0 });
            e.CuentasEmpresa = new CuentasEmpresaCompra { CtaDtoPPCmp = "60600000" };

            PrevisualizacionFacturaCompraDTO r = ReglaPrevisualizacionFacturaCompra.Construir(e);

            Assert.AreEqual(100M, r.Asiento.Single(a => a.Cuenta == "60000000").Debe);
            Assert.AreEqual(2M, r.Asiento.Single(a => a.Cuenta == "60600000").Haber);
            Assert.AreEqual(118.58M, r.Total);
            Assert.AreEqual(r.Asiento.Sum(a => a.Debe), r.Asiento.Sum(a => a.Haber));
        }

        [TestMethod]
        public void Construir_DescuentoDeProveedor_AvisaSinBloquearYNoLoPrevé()
        {
            var producto = new LineaEntradaFacturaCompra { TipoLinea = "1", Producto = "1", Grupo = "COS", Cantidad = 1, Bruto = 100M, DescuentoProveedor = 0.10M, BaseImponible = 90M, CodigoIva = "G21" };

            PrevisualizacionFacturaCompraDTO r = ReglaPrevisualizacionFacturaCompra.Construir(Entrada(producto));

            AvisoFacturaCompraDTO aviso = r.Avisos.Single(a => a.Codigo == ReglaPrevisualizacionFacturaCompra.DESCUENTO_PROVEEDOR_SIN_PREVER);
            Assert.IsFalse(aviso.Bloquea);
            Assert.IsTrue(r.PuedeContabilizarse);
        }

        [TestMethod]
        public void Construir_InmovilizadoConDescuento_Bloquea()
        {
            var inmovilizado = new LineaEntradaFacturaCompra { TipoLinea = "3", Producto = "21300000", Texto = "Máquina", Cantidad = 1, Bruto = 1000M, DescuentoLinea = 0.05M, BaseImponible = 950M, CodigoIva = "G21" };

            PrevisualizacionFacturaCompraDTO r = ReglaPrevisualizacionFacturaCompra.Construir(Entrada(inmovilizado));

            Assert.IsTrue(r.Avisos.Single(a => a.Codigo == ReglaPrevisualizacionFacturaCompra.INMOVILIZADO_CON_DESCUENTOS).Bloquea);
            Assert.IsFalse(r.PuedeContabilizarse);
        }

        [TestMethod]
        public void Construir_IvaConRecargo_BloqueaPorqueNoSeAdmiteEnCompras()
        {
            EntradaPrevisualizacionFacturaCompra e = Entrada(Cuenta("62900000", 100M, iva: "R52"));
            e.ParametrosIva.Add(new ParametroIvaCompra { CodigoIva = "R52", PorcentajeIva = 0.21M, PorcentajeRecargo = 0.052M, CuentaSoportado = "47200021", CuentaRecargoSoportado = "47200052" });

            PrevisualizacionFacturaCompraDTO r = ReglaPrevisualizacionFacturaCompra.Construir(e);

            Assert.IsTrue(r.Avisos.Single(a => a.Codigo == ReglaPrevisualizacionFacturaCompra.RECARGO_EN_COMPRAS).Bloquea);
        }

        [TestMethod]
        public void Construir_IvaSinCuentaDeSoportado_Bloquea()
        {
            EntradaPrevisualizacionFacturaCompra e = Entrada(Cuenta("62900000", 100M, iva: "S4"));
            e.ParametrosIva.Add(new ParametroIvaCompra { CodigoIva = "S4", PorcentajeIva = 0.04M });

            PrevisualizacionFacturaCompraDTO r = ReglaPrevisualizacionFacturaCompra.Construir(e);

            Assert.IsTrue(r.Avisos.Single(a => a.Codigo == ReglaPrevisualizacionFacturaCompra.IVA_SIN_CUENTA).Bloquea);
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
