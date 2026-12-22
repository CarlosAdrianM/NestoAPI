using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Infraestructure.Exceptions;
using NestoAPI.Infraestructure.PedidosVenta;
using System.Collections.Generic;
using System.Net;

namespace NestoAPI.Tests.Infrastructure.PedidosVenta
{
    /// <summary>Novedades 1283 (Carlos 20/11/26): «nada puede desaparecer mientras haya mercancía o dinero en marcha».</summary>
    [TestClass]
    public class ReglaBorrarPedidoVentaTests
    {
        private const int PEDIDO = 931007;

        private static string Motivo(DatosBorrarPedidoVenta datos) => ReglaBorrarPedidoVenta.MotivoNoSePuedeBorrar(PEDIDO, datos);

        [TestMethod]
        public void PedidoLimpio_SePuedeBorrar()
        {
            Assert.IsNull(Motivo(new DatosBorrarPedidoVenta()));
            Assert.IsNull(ReglaBorrarPedidoVenta.Error("1", PEDIDO, new DatosBorrarPedidoVenta()));
        }

        [TestMethod]
        public void Picking()
        {
            Assert.AreEqual("El pedido 931007 no se puede borrar: tiene líneas en el picking 100139. Anule antes el picking.",
                Motivo(new DatosBorrarPedidoVenta { Pickings = new List<int> { 100139, 100139 } }));
            StringAssert.Contains(Motivo(new DatosBorrarPedidoVenta { Pickings = new List<int> { 100140, 100139 } }), "los pickings 100139 y 100140");
        }

        [TestMethod]
        public void AlbaranFacturaYNotaProcesada()
        {
            Assert.AreEqual("El pedido 931007 no se puede borrar: tiene líneas en el albarán 733001. Lo que ya ha salido no se borra: si hace falta, haga un abono.",
                Motivo(new DatosBorrarPedidoVenta { Albaranes = new List<int> { 733001 } }));
            StringAssert.Contains(Motivo(new DatosBorrarPedidoVenta { Facturas = new List<string> { "NV26/012345 " } }), "tiene líneas en la factura NV26/012345");
            StringAssert.Contains(Motivo(new DatosBorrarPedidoVenta { Facturas = new List<string> { null } }), "tiene líneas facturadas");
            StringAssert.Contains(Motivo(new DatosBorrarPedidoVenta { Albaranes = new List<int> { 0 } }), "tiene líneas en albarán");
            StringAssert.Contains(Motivo(new DatosBorrarPedidoVenta { LineasNotaProcesada = 2 }), "ya está procesado como nota de entrega");
        }

        [TestMethod]
        public void Envio_EnCursoOMas_YLasEtiquetasPendientesNoImpiden()
        {
            Assert.AreEqual("El pedido 931007 no se puede borrar: tiene el envío 251237 tramitado. Anule antes el envío (o pídaselo a Almacén).",
                Motivo(new DatosBorrarPedidoVenta { Envios = new List<EnvioBorrarPedidoVenta> { new EnvioBorrarPedidoVenta { Numero = 251237, Estado = 1 } } }));
            StringAssert.Contains(Motivo(new DatosBorrarPedidoVenta { Envios = new List<EnvioBorrarPedidoVenta> { new EnvioBorrarPedidoVenta { Numero = 1, Estado = 0 } } }), "en curso");
            Assert.IsNull(Motivo(new DatosBorrarPedidoVenta { Envios = new List<EnvioBorrarPedidoVenta> { new EnvioBorrarPedidoVenta { Numero = 251237, Estado = -1 } } }),
                "una etiqueta pendiente se borra con el pedido, como siempre");
        }

        [TestMethod]
        public void PrepagoYEnlaceCobrado()
        {
            Assert.AreEqual("El pedido 931007 no se puede borrar: tiene un prepago de 84,80 €. Devuélvalo o páselo a otro pedido antes.",
                Motivo(new DatosBorrarPedidoVenta { NumeroPrepagos = 1, ImportePrepagos = 84.80M }));
            Assert.AreEqual("El pedido 931007 no se puede borrar: tiene un cobro por enlace de pago de 50,00 €. Devuélvalo o páselo a otro pedido antes.",
                Motivo(new DatosBorrarPedidoVenta { CobradoPorEnlaces = 50 }));
            Assert.AreEqual("El pedido 931007 no se puede borrar: tiene 3 cobros apuntados (prepagos) que suman 30,00 €. Devuélvalo o páselo a otro pedido antes.",
                Motivo(new DatosBorrarPedidoVenta { NumeroPrepagos = 3, ImportePrepagos = 30M }));
        }

        /// <summary>
        /// Regresión (decisión de Carlos 02/12/26): con +50 y −50 la suma es 0 y el pedido se borraba, perdiendo las dos filas de Prepagos (la
        /// constancia de lo cobrado y lo devuelto). Ahora cualquier fila de prepago impide borrarlo: 409 con cuántos y cuánto suman.
        /// </summary>
        [TestMethod]
        public void PrepagosQueSumanCero_NoSePuedeBorrar()
        {
            var datos = new DatosBorrarPedidoVenta { NumeroPrepagos = 2, ImportePrepagos = 0 };

            Assert.AreEqual("El pedido 931007 no se puede borrar: tiene 2 cobros apuntados (prepagos) que suman 0,00 €. " +
                "Aunque se compensen, son la constancia de lo cobrado y lo devuelto y no se borran con el pedido.", Motivo(datos));
            NestoBusinessException error = ReglaBorrarPedidoVenta.Error("1", PEDIDO, datos);
            Assert.AreEqual(HttpStatusCode.Conflict, error.StatusCode);
            Assert.AreEqual(ReglaBorrarPedidoVenta.ERROR_CODE, error.GetErrorCode());
            StringAssert.Contains(Motivo(new DatosBorrarPedidoVenta { NumeroPrepagos = 1, ImportePrepagos = 0 }), "tiene 1 cobro apuntado (prepago) que suma 0,00 €");
        }

        /// <summary>
        /// Carlos 14/12/26 (cobro de un enlace en un pedido vacío): un enlace PENDIENTE también impide borrar el pedido (y, por la misma regla,
        /// dejarlo sin líneas con el PUT): si el cliente lo paga después, el cobro se queda colgado de un pedido que ya no está.
        /// </summary>
        [TestMethod]
        public void EnlacePendiente_NoSePuedeBorrar_AnuleloAntes()
        {
            Assert.AreEqual("El pedido 931007 no se puede borrar: tiene un enlace de pago pendiente de 95,59 €. Anúlelo antes.",
                Motivo(new DatosBorrarPedidoVenta { EnlacesPendientes = 1, ImporteEnlacesPendientes = 95.59M }));
            Assert.AreEqual("El pedido 931007 no se puede borrar: tiene 2 enlaces de pago pendientes que suman 100,00 €. Anúlelos antes.",
                Motivo(new DatosBorrarPedidoVenta { EnlacesPendientes = 2, ImporteEnlacesPendientes = 100M }));
            Assert.AreEqual("tiene un enlace de pago pendiente de 95,59 €. Anúlelo antes.",
                ReglaBorrarPedidoVenta.CausasYQueHacer(new DatosBorrarPedidoVenta { EnlacesPendientes = 1, ImporteEnlacesPendientes = 95.59M }),
                "el 409 PEDIDO_SIN_LINEAS del PUT lo dice con la misma frase");
        }

        [TestMethod]
        public void EnlaceCobradoYPendiente_DosMotivosDistintos()
        {
            var datos = new DatosBorrarPedidoVenta { CobradoPorEnlaces = 95.59M, EnlacesPendientes = 1, ImporteEnlacesPendientes = 20M };

            Assert.AreEqual("El pedido 931007 no se puede borrar: tiene un cobro por enlace de pago de 95,59 € y tiene un enlace de pago pendiente de 20,00 €. " +
                "Devuélvalo o páselo a otro pedido antes. Anúlelo antes.", Motivo(datos));
            NestoBusinessException error = ReglaBorrarPedidoVenta.Error("1", PEDIDO, datos);
            Assert.AreEqual(ReglaBorrarPedidoVenta.ERROR_CODE, error.GetErrorCode());
        }

        [TestMethod]
        public void Lector_CobradosYPendientesDeLaMismaLecturaDeEnlaces()
        {
            string ruta = System.IO.Path.Combine(BuscarRaiz(), "NestoAPI", "Infraestructure", "PedidosVenta", "ReglaBorrarPedidoVenta.cs");
            string fuente = System.IO.File.ReadAllText(ruta);

            Assert.AreEqual(1, System.Text.RegularExpressions.Regex.Matches(fuente, @"LectorEnlacesPagoPedido\.Leer\(").Count, "una sola lectura de enlaces");
            StringAssert.Contains(fuente, "EnlacesPendientes = pendientes.Count");
        }

        private static string BuscarRaiz()
        {
            string carpeta = System.AppDomain.CurrentDomain.BaseDirectory;
            while (!string.IsNullOrEmpty(carpeta))
            {
                if (System.IO.File.Exists(System.IO.Path.Combine(carpeta, "NestoAPI", "Infraestructure", "PedidosVenta", "ReglaBorrarPedidoVenta.cs")))
                {
                    return carpeta;
                }
                carpeta = System.IO.Path.GetDirectoryName(carpeta);
            }
            Assert.Inconclusive("No se encuentra el código fuente desde la carpeta de los tests");
            return null;
        }

        [TestMethod]
        public void VariosMotivos_TodosEnUnaFrase()
        {
            var datos = new DatosBorrarPedidoVenta
            {
                Pickings = new List<int> { 100139 },
                Envios = new List<EnvioBorrarPedidoVenta> { new EnvioBorrarPedidoVenta { Numero = 251237, Estado = 1 } },
                NumeroPrepagos = 1, ImportePrepagos = 84.80M, CobradoPorEnlaces = 10
            };

            Assert.AreEqual("El pedido 931007 no se puede borrar: tiene líneas en el picking 100139, tiene el envío 251237 tramitado, tiene un prepago de 84,80 € " +
                "y tiene un cobro por enlace de pago de 10,00 €. Anule antes el picking. Anule antes el envío (o pídaselo a Almacén). Devuélvalo o páselo a otro pedido antes.",
                Motivo(datos));
            NestoBusinessException error = ReglaBorrarPedidoVenta.Error("1", PEDIDO, datos);
            Assert.AreEqual(HttpStatusCode.Conflict, error.StatusCode);
            Assert.AreEqual(ReglaBorrarPedidoVenta.ERROR_CODE, error.GetErrorCode());
            Assert.AreEqual(PEDIDO, error.Context.Pedido);
        }

        // Incidencia 1748 (María José, 22/12/26): presupuesto 933023 con un enlace cobrado de 225 € que ya estaba contabilizado en el
        // extracto y liquidado con la factura de otro pedido (933767). No dejaba borrarlo: «tiene un cobro por enlace de pago».
        [TestMethod]
        public void EnlaceCobradoYaContabilizadoYLiquidado_NoImpideBorrar()
        {
            var enlaces = new List<NestoAPI.Models.Pagos.EnlacePagoPedido>
            {
                new NestoAPI.Models.Pagos.EnlacePagoPedido { Id = 1233, Importe = 225M, Estado = NestoAPI.Models.Constantes.EstadosPagoTPV.AUTORIZADO }
            };

            decimal enMarcha = LectorBorrarPedidoVentaSql.CobradoEnMarcha(enlaces, new HashSet<int> { 1233 });

            Assert.AreEqual(0M, enMarcha);
            Assert.IsNull(Motivo(new DatosBorrarPedidoVenta { CobradoPorEnlaces = enMarcha, CobradoPorEnlacesYaAplicado = 225M }));
        }

        [TestMethod]
        public void EnlaceCobradoSinLiquidar_SigueImpidiendoBorrar_YSoloCuentaElQueNoEstaAplicado()
        {
            var enlaces = new List<NestoAPI.Models.Pagos.EnlacePagoPedido>
            {
                new NestoAPI.Models.Pagos.EnlacePagoPedido { Id = 1, Importe = 225M, Estado = NestoAPI.Models.Constantes.EstadosPagoTPV.AUTORIZADO },
                new NestoAPI.Models.Pagos.EnlacePagoPedido { Id = 2, Importe = 40M, Estado = NestoAPI.Models.Constantes.EstadosPagoTPV.AUTORIZADO }
            };

            Assert.AreEqual(265M, LectorBorrarPedidoVentaSql.CobradoEnMarcha(enlaces, new HashSet<int>()), "Sin contabilizar o a cuenta: todo cuenta");
            Assert.AreEqual(265M, LectorBorrarPedidoVentaSql.CobradoEnMarcha(enlaces, null), "Si la lectura falla, todo cuenta");
            decimal enMarcha = LectorBorrarPedidoVentaSql.CobradoEnMarcha(enlaces, new HashSet<int> { 1 });
            Assert.AreEqual(40M, enMarcha);
            StringAssert.Contains(Motivo(new DatosBorrarPedidoVenta { CobradoPorEnlaces = enMarcha }), "tiene un cobro por enlace de pago de 40,00 €");
        }

        [TestMethod]
        public void SqlDeEnlacesYaAplicados_SoloLee_YExigeApunteSinPendiente()
        {
            string sql = LectorBorrarPedidoVentaSql.SQL_ENLACES_YA_APLICADOS;
            StringAssert.Contains(sql, "TipoApunte = '3'");
            StringAssert.Contains(sql, "RIGHT(RTRIM(t.NumeroOrden), 10)");
            StringAssert.Contains(sql, "ImportePdte <> 0");
            Assert.IsFalse(sql.ToUpperInvariant().Contains("UPDATE") || sql.ToUpperInvariant().Contains("DELETE") || sql.ToUpperInvariant().Contains("INSERT"));
        }
    }
}
