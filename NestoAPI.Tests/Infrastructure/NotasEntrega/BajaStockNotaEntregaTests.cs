using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Infraestructure.ExtractosProducto;
using NestoAPI.Infraestructure.Facturas;
using NestoAPI.Infraestructure.NotasEntrega;
using NestoAPI.Models;
using NestoAPI.Models.Facturas;
using System;
using System.Collections.Generic;
using System.Data.SqlClient;
using System.Linq;
using System.Reflection;

namespace NestoAPI.Tests.Infrastructure.NotasEntrega
{
    /// <summary>
    /// Incidencia 1629 (10/12/26): «Entregar ahora» de una nota de una tienda (ALC, tres líneas ya facturadas, sin picking) dejó la nota a
    /// medias (líneas en −2 y la baja `_EntregFac` pendiente en PreExtrProducto) y no llegó nada a ELMAH. Las reglas puras de la baja de
    /// stock y la severidad de los errores de SQL. Datos inventados.
    /// </summary>
    [TestClass]
    public class BajaStockNotaEntregaTests
    {
        private static LinPedidoVta Linea(string producto, short cantidad, bool yaFacturado = true, string almacen = "ALC", string texto = null)
            => new LinPedidoVta { Producto = producto, Cantidad = cantidad, YaFacturado = yaFacturado, Almacén = almacen, Texto = texto };

        [TestMethod]
        public void Salidas_SumaPorAlmacenYProducto_SoloLoYaFacturadoYQueSale()
        {
            List<SalidaStockNota> salidas = ReglaBajaStockNota.Salidas(new[]
            {
                Linea("40001 ", 1, texto: "CHAMPU PRUEBA "),
                Linea("40001", 2, almacen: "alc"),
                Linea("40002", 1, yaFacturado: false),
                Linea("40003", -1),
                Linea("40004", 1, almacen: "REI")
            });

            Assert.AreEqual(2, salidas.Count);
            SalidaStockNota champu = salidas.Single(s => s.Producto == "40001");
            Assert.AreEqual("ALC", champu.Almacen);
            Assert.AreEqual(3, champu.Unidades);
            Assert.AreEqual("CHAMPU PRUEBA", champu.Descripcion);
            Assert.AreEqual(1, salidas.Single(s => s.Producto == "40004").Unidades);
        }

        [TestMethod]
        public void SeComprueba_SoloEnLaEmpresaPorDefecto()
        {
            Assert.IsTrue(ReglaBajaStockNota.SeComprueba("1  "));
            Assert.IsFalse(ReglaBajaStockNota.SeComprueba("3"));
            Assert.IsFalse(ReglaBajaStockNota.SeComprueba(null));
        }

        [TestMethod]
        public void SinStock_SoloLasQueNoLlegan_YLasDeStockNullNoSeComprueban()
        {
            var salidas = new List<SalidaStockNota>
            {
                new SalidaStockNota { Producto = "1", Unidades = 1, Stock = 0 },
                new SalidaStockNota { Producto = "2", Unidades = 2, Stock = 2 },
                new SalidaStockNota { Producto = "3", Unidades = 3, Stock = 1 },
                new SalidaStockNota { Producto = "4", Unidades = 9, Stock = null }
            };

            CollectionAssert.AreEqual(new[] { "1", "3" }, ReglaBajaStockNota.SinStock(salidas).Select(s => s.Producto).ToList());
        }

        [TestMethod]
        public void MensajeSinStock_DeUsted_DiceQueProductoDondeYQueHacer()
        {
            string mensaje = ReglaBajaStockNota.MensajeSinStock(931999, new List<SalidaStockNota>
            {
                new SalidaStockNota { Almacen = "ALC", Producto = "40001", Descripcion = "CHAMPU PRUEBA", Unidades = 1, Stock = 0 },
                new SalidaStockNota { Almacen = "REI", Producto = "40002", Unidades = 3, Stock = 1 }
            });

            Assert.AreEqual("No se puede dar por entregada la nota 931999: en Alcobendas no hay stock de CHAMPU PRUEBA (40001) (hacen falta 1 unidad); " +
                "en Reina solo hay 1 unidad de 40002 y hacen falta 3 unidades. Reciba antes la reposición (o el producto) en el almacén y vuelva a intentarlo. " +
                "No se ha cambiado nada.", mensaje);
        }

        [TestMethod]
        public void MensajeFalloBaja_StockNegativoDelProcedimiento_LoMismoQueLaComprobacion()
        {
            var error = new Exception("Error al contabilizar el diario: No se puede realizar la acción. Se quedaría un stock negativo.");

            string mensaje = ReglaBajaStockNota.MensajeFalloBaja(931999, new Exception("envoltorio", error),
                new List<SalidaStockNota> { new SalidaStockNota { Almacen = "ALC", Producto = "40001", Descripcion = "CHAMPU PRUEBA", Unidades = 2 } });

            Assert.AreEqual("No se puede dar por entregada la nota 931999: no hay stock suficiente para dar de baja CHAMPU PRUEBA (40001) en Alcobendas " +
                "(2 unidades). Reciba antes la reposición (o el producto) en el almacén y vuelva a intentarlo. No se ha cambiado nada.", mensaje);
        }

        [TestMethod]
        public void MensajeFalloBaja_OtroError_ElDelProcedimientoYQueSePuedeReintentar()
        {
            string mensaje = ReglaBajaStockNota.MensajeFalloBaja(931999, new Exception("Error al contabilizar el diario: Fecha no permitida."), null);

            Assert.AreEqual("No se ha podido dar de baja el stock de la nota 931999: Error al contabilizar el diario: Fecha no permitida. " +
                "No se ha cambiado nada: puede volver a intentarlo.", mensaje);
        }

        [TestMethod]
        public void EsErrorStockNegativo_EnCualquierPuntoDeLaCadena()
        {
            Assert.IsTrue(ServicioExtractoProducto.EsErrorStockNegativo(new Exception("x", new Exception("Se quedaría un stock NEGATIVO"))));
            Assert.IsFalse(ServicioExtractoProducto.EsErrorStockNegativo(new Exception("Fecha no permitida")));
            Assert.IsFalse(ServicioExtractoProducto.EsErrorStockNegativo(null));
        }

        [TestMethod]
        public void SqlStock_EsElDeLaNovedad1619_ConBloqueoYNullSiAdmiteNegativo()
        {
            StringAssert.Contains(LectorStockAlmacenSql.SQL_STOCK_SI_NO_ADMITE_NEGATIVO, "PermitirNegativo");
            StringAssert.Contains(LectorStockAlmacenSql.SQL_STOCK_SI_NO_ADMITE_NEGATIVO, "WITH (UPDLOCK, HOLDLOCK)");
        }

        // ----- Por qué no llegó nada a ELMAH: la severidad de los errores de SQL -----

        private static GestorFacturacionRutas.ErrorSqlSeveridad E(int numero, byte estado, byte clase)
            => new GestorFacturacionRutas.ErrorSqlSeveridad(numero, estado, clase);

        [TestMethod]
        public void SeveridadSql_PrintDelProcedimientoMasRaiserror16_EsError()
        {
            // Regresión 1629: un PRINT (clase 0) delante del «Se quedaría un stock negativo» (16, estado 1) lo bajaba a Warning
            Assert.AreEqual(NivelSeveridad.Error, GestorFacturacionRutas.SeveridadSql(new[] { E(0, 1, 0), E(50000, 1, 16) }));
        }

        [TestMethod]
        public void SeveridadSql_Raiserror16ConEl266DeLaTransaccion_EsError()
        {
            // El 266 («Transaction count after EXECUTE…») es estado 2: no es la convención de aviso
            Assert.AreEqual(NivelSeveridad.Error, GestorFacturacionRutas.SeveridadSql(new[] { E(50000, 1, 16), E(266, 2, 16) }));
        }

        [TestMethod]
        public void SeveridadSql_LaConvencionDeEstadoSigueValiendo()
        {
            Assert.AreEqual(NivelSeveridad.Warning, GestorFacturacionRutas.SeveridadSql(new[] { E(0, 1, 0), E(50000, 2, 16) }));
            Assert.AreEqual(NivelSeveridad.Info, GestorFacturacionRutas.SeveridadSql(new[] { E(50000, 3, 16) }));
        }

        [TestMethod]
        public void SeveridadSql_SoloMensajesInformativos_EsWarningComoSiempre()
        {
            Assert.AreEqual(NivelSeveridad.Warning, GestorFacturacionRutas.SeveridadSql(new[] { E(0, 1, 0), E(50000, 1, 10) }));
        }

        [TestMethod]
        public void DetectarSeveridad_SqlExceptionDeVerdadConPrint_EsError()
        {
            var ex = new Exception("No se puede dar por entregada la nota 931999: …",
                CrearSqlException((0, 1, 0, "El producto 40001 se quedaría en negativo"), (50000, 1, 16, "No se puede realizar la acción. Se quedaría un stock negativo. ")));
            string mensaje = ex.Message;

            Assert.AreEqual(NivelSeveridad.Error, GestorFacturacionRutas.DetectarSeveridad(ex, ref mensaje));
        }

        // Mismo helper de reflexión que DiagnosticoBloqueosTests, con estado y clase
        private static SqlException CrearSqlException(params (int numero, byte estado, byte clase, string mensaje)[] errores)
        {
            ConstructorInfo ctorError = typeof(SqlError).GetConstructors(BindingFlags.NonPublic | BindingFlags.Instance)
                .OrderBy(c => c.GetParameters().Length)
                .First(c => c.GetParameters().Length >= 7 && c.GetParameters()[0].ParameterType == typeof(int));
            var collection = (SqlErrorCollection)Activator.CreateInstance(typeof(SqlErrorCollection), nonPublic: true);
            foreach (var e in errores)
            {
                int strings = 0;
                object[] args = ctorError.GetParameters().Select((p, i) =>
                {
                    if (i == 0) return (object)e.numero;
                    if (i == 1) return e.estado;
                    if (i == 2) return e.clase;
                    if (p.ParameterType == typeof(string)) return strings++ == 1 ? e.mensaje : "test";
                    if (p.ParameterType == typeof(byte)) return (byte)0;
                    if (p.ParameterType == typeof(int)) return 0;
                    if (p.ParameterType == typeof(uint)) return 0u;
                    return null;
                }).ToArray();
                _ = typeof(SqlErrorCollection).GetMethod("Add", BindingFlags.NonPublic | BindingFlags.Instance)
                    .Invoke(collection, new object[] { ctorError.Invoke(args) });
            }
            MethodInfo crear = typeof(SqlException).GetMethod("CreateException", BindingFlags.NonPublic | BindingFlags.Static, null,
                new[] { typeof(SqlErrorCollection), typeof(string) }, null);
            return (SqlException)crear.Invoke(null, new object[] { collection, "11.0.0" });
        }
    }
}
