using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Infraestructure.PedidosCompra;
using NestoAPI.Models;
using NestoAPI.Models.PedidosCompra;
using System;
using System.Collections.Generic;
using System.Linq;

namespace NestoAPI.Tests.Infrastructure.PedidosCompra
{
    /// <summary>NestoAPI#932: guardar los cambios de la cabecera y de las líneas de un pedido de compra (PUT …/{empresa}/{pedido}/Cambios).</summary>
    [TestClass]
    public class GuardarPedidoCompraTests
    {
        private static readonly DateTime AHORA = new DateTime(2026, 12, 17, 12, 0, 0);
        private static readonly DateTime FECHA = new DateTime(2026, 12, 10);

        private static CabPedidoCmp Cabecera(params LinPedidoCmp[] lineas)
        {
            var c = new CabPedidoCmp
            {
                Empresa = "1  ", Número = 221022, NºProveedor = "1234      ", Contacto = "0  ", Fecha = FECHA, FormaPago = "TRN", PlazosPago = "30D       ",
                PrimerVencimiento = FECHA.AddDays(30), NºDocumentoProv = null, Comentarios = "Hola", IVA = "G21"
            };
            foreach (LinPedidoCmp l in lineas)
            {
                c.LinPedidoCmps.Add(l);
            }
            return c;
        }

        private static LinPedidoCmp Guardada(int id, string cuenta, decimal precio, short estado = 1, string texto = "Gasto") => new LinPedidoCmp
        {
            Empresa = "1  ", Número = 221022, NºOrden = id, TipoLínea = "2", Producto = cuenta, Texto = texto, Cantidad = 1, Precio = precio, AplicarDto = true,
            IVA = "G21", FechaRecepción = FECHA, Delegación = "ALG", FormaVenta = "VAR", Departamento = "ADM", CentroCoste = "CA", Estado = estado,
            BaseImponible = precio, Total = precio * 1.21M
        };

        private static LineaPedidoCompraDTO Dto(int id, string cuenta, decimal precio, string texto = "Gasto", int cantidad = 1, string tipo = "2") => new LineaPedidoCompraDTO
        {
            Id = id, TipoLinea = tipo, Producto = cuenta, Texto = texto, Cantidad = cantidad, PrecioUnitario = precio, CodigoIvaProducto = "G21",
            FechaRecepcion = FECHA, Delegacion = "ALG", FormaVenta = "VAR", Departamento = "ADM", CentroCoste = "CA", Estado = 1, PorcentajeIva = 0.21M
        };

        private static PedidoCompraDTO Pedido(params LineaPedidoCompraDTO[] lineas) => new PedidoCompraDTO
        {
            Id = 221022, Empresa = "1", Proveedor = "1234", Fecha = FECHA, FormaPago = "TRN", PlazosPago = "30D", PrimerVencimiento = FECHA.AddDays(30),
            Comentarios = "Hola", Lineas = lineas.ToList()
        };

        [TestMethod]
        public void Aplicar_NadaCambia_NoTocaNada()
        {
            CabPedidoCmp c = Cabecera(Guardada(1, "62900000", 100M));

            PlanGuardarPedidoCompra plan = ReglaGuardarPedidoCompra.Aplicar(c, Pedido(Dto(1, "62900000", 100M)), "Carlos", AHORA);

            Assert.IsFalse(plan.CabeceraCambiada);
            Assert.AreEqual(0, plan.Nuevas.Count + plan.Cambiadas.Count + plan.Borrar.Count + plan.NoModificables.Count);
        }

        // NestoAPI#933: el [% IRPF] de una línea guardada no se pierde aunque el DTO no lo traiga (Nesto anterior), y el total lo resta
        // 29/12/26: el GET no daba delegación, forma de venta, departamento ni centro de coste, y guardar con lo que daba los borraba
        [TestMethod]
        public void Regresion_ImputacionQueNoViene_NoSeBorraAlGuardar()
        {
            LinPedidoCmp guardada = Guardada(1, "62900000", 100M);
            guardada.Delegación = "REI";
            guardada.FormaVenta = "DIR";
            CabPedidoCmp c = Cabecera(guardada);
            LineaPedidoCompraDTO sinImputacion = Dto(1, "62900000", 100M);
            sinImputacion.Delegacion = null;
            sinImputacion.FormaVenta = null;
            sinImputacion.Departamento = null;
            sinImputacion.CentroCoste = null;

            PlanGuardarPedidoCompra plan = ReglaGuardarPedidoCompra.Aplicar(c, Pedido(sinImputacion), "Carlos", AHORA);
            Assert.AreEqual(0, plan.Cambiadas.Count, "solo con lo que no viene, la línea no cambia");

            sinImputacion.Texto = "Otro texto";
            plan = ReglaGuardarPedidoCompra.Aplicar(c, Pedido(sinImputacion), "Carlos", AHORA);
            Assert.AreEqual(1, plan.Cambiadas.Count);
            Assert.AreEqual("REI", guardada.Delegación);
            Assert.AreEqual("DIR", guardada.FormaVenta);
            Assert.AreEqual("ADM", guardada.Departamento);
            Assert.AreEqual("CA", guardada.CentroCoste);
        }

        [TestMethod]
        public void ImputacionQueVieneVacia_SiSeQuita_YLaQueVieneSeGuarda()
        {
            LinPedidoCmp guardada = Guardada(1, "62900000", 100M);
            CabPedidoCmp c = Cabecera(guardada);
            LineaPedidoCompraDTO dto = Dto(1, "62900000", 100M);
            dto.Departamento = "ALM";
            dto.CentroCoste = "";

            PlanGuardarPedidoCompra plan = ReglaGuardarPedidoCompra.Aplicar(c, Pedido(dto), "Carlos", AHORA);

            Assert.AreEqual(1, plan.Cambiadas.Count);
            Assert.AreEqual("ALM", guardada.Departamento?.Trim());
            Assert.IsNull(guardada.CentroCoste, "A null, no a cadena vacía");
        }

        [TestMethod]
        public void Aplicar_LineaConIrpfQueCambia_ConservaElIrpfYElTotalLoResta()
        {
            LinPedidoCmp guardada = Guardada(1, "62300000", 2000M);
            guardada.C__IRPF = 0.15M;
            CabPedidoCmp c = Cabecera(guardada);
            LineaPedidoCompraDTO dto = Dto(1, "62300000", 2625M);
            dto.PorcentajeIva = 0M;

            PlanGuardarPedidoCompra plan = ReglaGuardarPedidoCompra.Aplicar(c, Pedido(dto), "Carlos", AHORA);

            Assert.AreEqual(1, plan.Cambiadas.Count);
            Assert.AreEqual(0.15M, guardada.C__IRPF);
            Assert.AreEqual(2231.25M, guardada.Total, "2.625 − 15 % de IRPF, como la BD");
        }

        [TestMethod]
        public void Aplicar_Cabecera_GuardaDocumentoFechaPlazosVencimientoYComentarios()
        {
            CabPedidoCmp c = Cabecera(Guardada(1, "62900000", 100M));
            PedidoCompraDTO p = Pedido(Dto(1, "62900000", 100M));
            p.FacturaProveedor = " F-77 ";
            p.Fecha = new DateTime(2026, 12, 15);
            p.FormaPago = "EFC";
            p.PlazosPago = "CONTADO";
            p.PrimerVencimiento = new DateTime(2027, 1, 15);
            p.Comentarios = "Factura anual";

            PlanGuardarPedidoCompra plan = ReglaGuardarPedidoCompra.Aplicar(c, p, "Carlos", AHORA);

            Assert.IsTrue(plan.CabeceraCambiada);
            Assert.AreEqual("F-77", c.NºDocumentoProv);
            Assert.AreEqual(new DateTime(2026, 12, 15), c.Fecha);
            Assert.AreEqual("EFC", c.FormaPago);
            Assert.AreEqual("CONTADO", c.PlazosPago);
            Assert.AreEqual(new DateTime(2027, 1, 15), c.PrimerVencimiento);
            Assert.AreEqual("Factura anual", c.Comentarios);
            Assert.AreEqual("Carlos", c.Usuario);
            Assert.AreEqual(AHORA, c.Fecha_Modificación);
        }

        [TestMethod]
        public void Aplicar_LineaCambiadaNuevaYBorrada()
        {
            CabPedidoCmp c = Cabecera(Guardada(1, "62900000", 100M), Guardada(2, "62300000", 50M));

            PlanGuardarPedidoCompra plan = ReglaGuardarPedidoCompra.Aplicar(c, Pedido(Dto(1, "62900000", 120M, "Otro texto"), Dto(0, "62800000", 30M)), "Carlos", AHORA);

            LinPedidoCmp cambiada = plan.Cambiadas.Single();
            Assert.AreEqual(1, cambiada.NºOrden);
            Assert.AreEqual(120M, cambiada.Precio);
            Assert.AreEqual("Otro texto", cambiada.Texto);
            Assert.AreEqual(120M, cambiada.BaseImponible);
            Assert.AreEqual("Carlos", cambiada.Usuario);
            LinPedidoCmp nueva = plan.Nuevas.Single();
            Assert.AreEqual("62800000", nueva.Producto);
            Assert.AreEqual(221022, nueva.Número);
            Assert.AreEqual("ADM", nueva.Departamento);
            Assert.AreEqual(2, plan.Borrar.Single().NºOrden);
        }

        [TestMethod]
        public void Aplicar_LineaConAlbaran_NoSeCambiaNiSeBorraYSeDicePorQue()
        {
            LinPedidoCmp conAlbaran = Guardada(1, "62900000", 100M, estado: 2);
            conAlbaran.NºAlbarán = 125900;
            LinPedidoCmp facturada = Guardada(2, "62300000", 50M, estado: 4);
            facturada.NºFactura = "900       ";
            CabPedidoCmp c = Cabecera(conAlbaran, facturada);

            PlanGuardarPedidoCompra plan = ReglaGuardarPedidoCompra.Aplicar(c, Pedido(Dto(1, "62900000", 999M)), "Carlos", AHORA);

            Assert.AreEqual(100M, conAlbaran.Precio, "No se toca");
            Assert.AreEqual(0, plan.Cambiadas.Count + plan.Borrar.Count);
            Assert.AreEqual(2, plan.NoModificables.Count);
            StringAssert.Contains(plan.NoModificables.Single(n => n.Id == 1).Motivo, "125900");
            StringAssert.Contains(plan.NoModificables.Single(n => n.Id == 2).Motivo, "facturada (900)");
        }

        [TestMethod]
        public void Aplicar_LineaConAlbaranQueNoCambia_NiSeAvisa()
        {
            CabPedidoCmp c = Cabecera(Guardada(1, "62900000", 100M, estado: 2));

            PlanGuardarPedidoCompra plan = ReglaGuardarPedidoCompra.Aplicar(c, Pedido(Dto(1, "62900000", 100M)), "Carlos", AHORA);

            Assert.AreEqual(0, plan.NoModificables.Count);
        }

        [TestMethod]
        public void Aplicar_ProductoACero_SeBorra()
        {
            LinPedidoCmp producto = Guardada(1, "12345", 10M);
            producto.TipoLínea = "1";
            CabPedidoCmp c = Cabecera(producto);

            PlanGuardarPedidoCompra plan = ReglaGuardarPedidoCompra.Aplicar(c, Pedido(Dto(1, "12345", 10M, cantidad: 0, tipo: "1")), "Carlos", AHORA);

            Assert.AreEqual(1, plan.Borrar.Single().NºOrden);
        }

        [TestMethod]
        public void Aplicar_LineaQueYaNoEsta_SeAvisa()
        {
            CabPedidoCmp c = Cabecera();

            PlanGuardarPedidoCompra plan = ReglaGuardarPedidoCompra.Aplicar(c, Pedido(Dto(7, "62900000", 10M)), "Carlos", AHORA);

            StringAssert.Contains(plan.NoModificables.Single().Motivo, "otra persona");
            Assert.AreEqual(0, plan.Nuevas.Count);
        }

        [TestMethod]
        public void Huella_CambiaConCualquierCambioYNoConLosEspacios()
        {
            CabPedidoCmp a = Cabecera(Guardada(1, "62900000", 100M));
            CabPedidoCmp b = Cabecera(Guardada(1, "62900000      ", 100M));
            CabPedidoCmp c = Cabecera(Guardada(1, "62900000", 100.01M));
            CabPedidoCmp d = Cabecera(Guardada(1, "62900000", 100M));
            d.Comentarios = "Otro";

            string ha = HuellaPedidoCompra.Calcular(a, a.LinPedidoCmps);
            Assert.AreEqual(ha, HuellaPedidoCompra.Calcular(b, b.LinPedidoCmps));
            Assert.AreNotEqual(ha, HuellaPedidoCompra.Calcular(c, c.LinPedidoCmps));
            Assert.AreNotEqual(ha, HuellaPedidoCompra.Calcular(d, d.LinPedidoCmps));
            Assert.IsNull(HuellaPedidoCompra.Calcular(null, null));
        }

        [TestMethod]
        public void Validar_SinVersion_400()
        {
            StringAssert.Contains(ReglaGuardarPedidoCompra.Validar(new PeticionGuardarPedidoCompraDTO { Pedido = Pedido() }, "1", 221022), "versión");
            StringAssert.Contains(ReglaGuardarPedidoCompra.Validar(new PeticionGuardarPedidoCompraDTO { Pedido = new PedidoCompraDTO { Id = 5 }, Version = "x" }, "1", 221022), "no es el");
            Assert.IsNull(ReglaGuardarPedidoCompra.Validar(new PeticionGuardarPedidoCompraDTO { Pedido = Pedido(), Version = "x" }, "1", 221022));
        }

        [TestMethod]
        public void PutPedidoCompra_DeSiempre_SigueSinGuardarLineas()
        {
            // El Nesto publicado usa el PUT de siempre con su DTO: el guardado nuevo es OTRO endpoint (aditivo)
            System.Reflection.MethodInfo nuevo = typeof(NestoAPI.Controllers.PedidosCompraController).GetMethod("PutCambiosPedidoCompra");
            Assert.AreEqual("api/PedidosCompra/{empresa}/{pedido:int}/Cambios",
                ((System.Web.Http.RouteAttribute)nuevo.GetCustomAttributes(typeof(System.Web.Http.RouteAttribute), true).Single()).Template);
            Assert.IsNotNull(typeof(NestoAPI.Controllers.PedidosCompraController).GetMethod("PutPedidoCompra"));
        }
    }
}
