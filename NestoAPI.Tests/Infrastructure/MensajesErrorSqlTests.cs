using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Controllers;
using NestoAPI.Infraestructure.AlbaranesVenta;
using NestoAPI.Infraestructure.Contabilidad;
using NestoAPI.Infraestructure.Exceptions;
using NestoAPI.Infraestructure.PedidosVenta;
using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Dynamic;
using System.Linq;
using System.Threading.Tasks;
using System.Web.Http.Results;

namespace NestoAPI.Tests.Infrastructure
{
    /// <summary>Novedad 1678 (14/12/26): el mensaje al usuario sin el ruido de los procedimientos almacenados.</summary>
    [TestClass]
    public class MensajesErrorSqlTests
    {
        // El SqlException de prdCrearAlbaránVta tal cual (pedido 1/933144, tienda, 14/12/26).
        private const string MENSAJE_SQL_933144 =
            "Error al crear el albarán\r\n" +
            "El producto 45655            se quedaría en stock negativo.\r\n" +
            "No se puede realizar la acción. Se quedaría un stock negativo.\r\n" +
            "No se han podido crear las líneas del extracto del producto\r\n" +
            "El recuento de transacciones después de EXECUTE indica un número no coincidente de instrucciones BEGIN y COMMIT. Recuento anterior = 1, recuento actual = 0.\r\n" +
            "El recuento de transacciones después de EXECUTE indica un número no coincidente de instrucciones BEGIN y COMMIT. Recuento anterior = 1, recuento actual = 0.\r\n" +
            "Correo (Id.: 501888) en cola.\r\n" +
            "El producto 45655 (CALENTADOR PISTOLAS DOBLE CON REGULADOR) se quedaria en stock negativo";

        private static Exception CadenaDel933144()
        {
            // GestorAlbaranesVenta → ServicioAlbaranesVenta → el SqlException (aquí, su texto)
            return new Exception("Error al crear el albarán del pedido 1/933144",
                new Exception("Error al crear el albarán", new Exception(MENSAJE_SQL_933144)));
        }

        [TestMethod]
        public void Limpiar_QuitaElRecuentoDeTransaccionesElCorreoEnColaYLasRepetidas()
        {
            string texto = MensajesErrorSql.TextoDeLaCadena(CadenaDel933144());

            string limpio = MensajesErrorSql.Limpiar(texto);

            Assert.IsFalse(limpio.Contains("recuento de transacciones"), limpio);
            Assert.IsFalse(limpio.Contains("en cola"), limpio);
            Assert.IsFalse(limpio.Contains("501888"), limpio);
            List<string> lineas = MensajesErrorSql.LineasUtiles(texto);
            CollectionAssert.AreEqual(new[]
            {
                "Error al crear el albarán del pedido 1/933144",
                "Error al crear el albarán",
                "El producto 45655            se quedaría en stock negativo.",
                "No se puede realizar la acción. Se quedaría un stock negativo.",
                "No se han podido crear las líneas del extracto del producto",
                "El producto 45655 (CALENTADOR PISTOLAS DOBLE CON REGULADOR) se quedaria en stock negativo"
            }, lineas);
        }

        [TestMethod]
        public void Limpiar_RepetidasConDistintosEspaciosOMayusculas_SeQuedaLaPrimera()
        {
            string limpio = MensajesErrorSql.Limpiar("Falta el vendedor\n  FALTA   el vendedor  \nOtra cosa");

            Assert.AreEqual("Falta el vendedor" + Environment.NewLine + "Otra cosa", limpio);
        }

        [TestMethod]
        public void Limpiar_EnInglesYSinTexto()
        {
            Assert.AreEqual("", MensajesErrorSql.Limpiar(null));
            Assert.AreEqual("Algo", MensajesErrorSql.Limpiar(
                "Transaction count after EXECUTE indicates a mismatching number of BEGIN and COMMIT statements.\nMail (Id: 12) queued.\nAlgo"));
        }

        [TestMethod]
        public void EsRuido_PorNumeroOPorTexto()
        {
            Assert.IsTrue(MensajesErrorSql.EsRuido(266, "cualquier cosa"));
            Assert.IsTrue(MensajesErrorSql.EsRuido(3902, "x"));
            Assert.IsTrue(MensajesErrorSql.EsRuido(50000, "Correo (Id.: 501888) en cola."));
            Assert.IsFalse(MensajesErrorSql.EsRuido(50000, "Se quedaría un stock negativo."));
            Assert.IsFalse(MensajesErrorSql.EsRuido(null, "Un correo en cola para revisar mañana"), "solo la línea de sp_send_dbmail entera");
        }

        [TestMethod]
        public void ProductosEnStockNegativo_UnoSinRepetirYConSuDescripcion()
        {
            List<MensajesErrorSql.ProductoStockNegativo> productos = MensajesErrorSql.ProductosEnStockNegativo(MENSAJE_SQL_933144);

            Assert.AreEqual(1, productos.Count);
            Assert.AreEqual("45655", productos[0].Producto);
            Assert.AreEqual("CALENTADOR PISTOLAS DOBLE CON REGULADOR", productos[0].Descripcion);
        }

        [TestMethod]
        public void MensajeAlbaranVenta_Caso933144_UnaFraseDeUsted()
        {
            string mensaje = MensajesErrorSql.MensajeAlbaranVenta(933144, CadenaDel933144());

            Assert.AreEqual("No se puede crear el albarán del pedido 933144: el producto 45655 (CALENTADOR PISTOLAS DOBLE CON REGULADOR) " +
                "se quedaría en stock negativo.", mensaje);
        }

        [TestMethod]
        public void MensajeAlbaranVenta_VariosProductos_SeListan()
        {
            Exception ex = new Exception("Error al crear el albarán",
                new Exception("El producto 111 (UNO) se quedaría en stock negativo.\nEl producto 222 se quedaría en stock negativo.\n" +
                    "El producto 333 (TRES (PACK)) se quedaria en stock negativo"));

            string mensaje = MensajesErrorSql.MensajeAlbaranVenta(5, ex);

            Assert.AreEqual("No se puede crear el albarán del pedido 5: los productos 111 (UNO), 222 y 333 (TRES (PACK)) se quedarían en stock negativo.", mensaje);
        }

        [TestMethod]
        public void MensajeAlbaranVenta_OtroError_ElTextoSinRuido()
        {
            Exception ex = new Exception("Error al crear el albarán del pedido 1/7",
                new Exception("No se puede insertar el valor NULL en la columna 'Vendedor'\r\n" +
                    "El recuento de transacciones después de EXECUTE indica un número no coincidente de instrucciones BEGIN y COMMIT. Recuento anterior = 1, recuento actual = 0."));

            string mensaje = MensajesErrorSql.MensajeAlbaranVenta(7, ex);

            Assert.AreEqual("Error al crear el albarán del pedido 1/7" + Environment.NewLine +
                "No se puede insertar el valor NULL en la columna 'Vendedor'", mensaje);
        }

        [TestMethod]
        public void ComponerMensajeSinRuidoDeTransacciones_TambienSinElCorreoEnCola()
        {
            var errores = new List<KeyValuePair<int, string>>
            {
                new KeyValuePair<int, string>(50000, "Importes con mismo signo"),
                new KeyValuePair<int, string>(0, "Correo (Id.: 501888) en cola."),
                new KeyValuePair<int, string>(266, "El recuento de transacciones…")
            };

            Assert.AreEqual("Error al contabilizar el diario: Importes con mismo signo",
                ContabilidadService.ComponerMensajeSinRuidoDeTransacciones(errores));
        }

        [TestMethod]
        public async Task Controller_CrearAlbaranConStockNegativo_Mismo500ConElMensajeLimpioYSinInnerException()
        {
            IGestorAlbaranesVenta gestor = A.Fake<IGestorAlbaranesVenta>();
            A.CallTo(() => gestor.CrearAlbaran("1", 933144, "usuario")).ThrowsAsync(CadenaDel933144());
            AlbaranesVentaController controller = new AlbaranesVentaController(gestor, A.Fake<IServicioAlbaranesVenta>())
            {
                LeerPedido = (e, p) => Task.FromResult<PedidoRecogerTienda>(null)
            };
            dynamic parametros = new ExpandoObject();
            parametros.Empresa = "1";
            parametros.Pedido = 933144;
            parametros.Usuario = "usuario";

            object resultado = await controller.CrearAlbaran(parametros);

            ExceptionResult error = resultado as ExceptionResult;
            Assert.IsNotNull(error, "sigue siendo InternalServerError(ex): mismo código y misma forma del JSON");
            Assert.AreEqual("No se puede crear el albarán del pedido 933144: el producto 45655 (CALENTADOR PISTOLAS DOBLE CON REGULADOR) " +
                "se quedaría en stock negativo.", error.Exception.Message);
            Assert.IsNull(error.Exception.InnerException, "Nesto pegaría cada InnerException en una línea más");
        }

        // ------------------------------------------------- Pedido 933820 (23/12/26): sin stock en una tienda con «Todo ahora»

        private static PedidoRecogerTienda PedidoDeTienda(byte? modo = Constantes.Pedidos.ModosFacturacion.TODO_AHORA_Y_LO_PENDIENTE_DESPUES,
            bool nota = false, params string[] almacenes) => new PedidoRecogerTienda
        {
            Empresa = "1", Numero = 933820, ModoFacturacion = modo, NotaEntrega = nota,
            Lineas = (almacenes.Length == 0 ? new[] { "ALC" } : almacenes).Select((a, i) => new LineaRecogerTienda
            {
                NumeroOrden = i + 1, TipoLinea = Constantes.TiposLineaVenta.PRODUCTO, Producto = "45655", Cantidad = 1,
                Estado = Constantes.EstadosLineaVenta.EN_CURSO, Almacen = a
            }).ToList()
        };

        private static async Task<string> MensajeDelController(Func<string, int, Task<PedidoRecogerTienda>> leer, Exception error)
        {
            IGestorAlbaranesVenta gestor = A.Fake<IGestorAlbaranesVenta>();
            A.CallTo(() => gestor.CrearAlbaran("1", 933820, "Paloma")).ThrowsAsync(error);
            var controller = new AlbaranesVentaController(gestor, A.Fake<IServicioAlbaranesVenta>()) { LeerPedido = leer };
            dynamic parametros = new ExpandoObject();
            parametros.Empresa = "1";
            parametros.Pedido = 933820;
            parametros.Usuario = "Paloma";
            object resultado = await controller.CrearAlbaran(parametros);
            Assert.IsNull(((ExceptionResult)resultado).Exception.InnerException, "Mismo 500 y misma forma del JSON");
            return ((ExceptionResult)resultado).Exception.Message;
        }

        [TestMethod]
        public async Task Pedido933820_TiendaConTodoAhoraSinStock_ElMensajeDiceQueHacer()
        {
            string mensaje = await MensajeDelController((e, p) => Task.FromResult(PedidoDeTienda()), CadenaDel933144());

            Assert.AreEqual("No se puede crear el albarán del pedido 933820: el producto 45655 (CALENTADOR PISTOLAS DOBLE CON REGULADOR) se quedaría en " +
                "stock negativo. En la tienda de Alcobendas, el modo «Todo ahora, lo pendiente se entrega después» no factura lo que no hay. Use «Pagar " +
                "todo y servir lo que falta» en el pedido y vuelva a crear el albarán: así se cobra y se factura todo, y lo que falta queda en una nota " +
                "de entrega.", mensaje);
        }

        [TestMethod]
        public void GuiaSinStock_SoloTiendaConTodoAhora()
        {
            Assert.IsNotNull(ReglaAlbaranSinStockTienda.Guia(PedidoDeTienda(almacenes: "REI ")));
            Assert.IsNull(ReglaAlbaranSinStockTienda.Guia(PedidoDeTienda(almacenes: "ALG")), "En Algete lo resuelve el picking");
            Assert.IsNull(ReglaAlbaranSinStockTienda.Guia(PedidoDeTienda(almacenes: new[] { "ALC", "ALG" })), "«Pagar todo…» pide un solo almacén");
            Assert.IsNull(ReglaAlbaranSinStockTienda.Guia(PedidoDeTienda(Constantes.Pedidos.ModosFacturacion.POR_ENTREGAS)));
            Assert.IsNull(ReglaAlbaranSinStockTienda.Guia(PedidoDeTienda(null)));
            Assert.IsNull(ReglaAlbaranSinStockTienda.Guia(PedidoDeTienda(nota: true)), "Una nota de entrega no se factura");
            Assert.IsNull(ReglaAlbaranSinStockTienda.Guia(null));
        }

        [TestMethod]
        public async Task GuiaSinStock_OtroErrorNiSeLee_YSiLaLecturaFallaElMensajeDeSiempre()
        {
            bool leido = false;
            string otro = await MensajeDelController((e, p) => { leido = true; return Task.FromResult(PedidoDeTienda()); }, new Exception("Otra cosa"));
            Assert.AreEqual("Otra cosa", otro);
            Assert.IsFalse(leido, "La lectura, solo si es stock negativo");

            string sinLectura = await MensajeDelController((e, p) => throw new Exception("sin conexión"), CadenaDel933144());
            StringAssert.EndsWith(sinLectura, "se quedaría en stock negativo.");
        }

        [TestMethod]
        public async Task Controller_ErrorDeNegocio_SigueSaliendoTalCual()
        {
            IGestorAlbaranesVenta gestor = A.Fake<IGestorAlbaranesVenta>();
            A.CallTo(() => gestor.CrearAlbaran("1", 9, "u")).ThrowsAsync(new NestoBusinessException("Retenido"));
            AlbaranesVentaController controller = new AlbaranesVentaController(gestor, A.Fake<IServicioAlbaranesVenta>());
            dynamic parametros = new ExpandoObject();
            parametros.Empresa = "1";
            parametros.Pedido = 9;
            parametros.Usuario = "u";

            await Assert.ThrowsExceptionAsync<NestoBusinessException>(async () => { await controller.CrearAlbaran(parametros); });
        }
    }
}
