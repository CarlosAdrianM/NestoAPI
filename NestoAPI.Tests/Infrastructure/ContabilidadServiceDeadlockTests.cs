using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Infraestructure.Contabilidad;
using System;
using System.Data.SqlClient;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;

namespace NestoAPI.Tests.Infrastructure
{
    /// <summary>
    /// Issue #273: deadlocks al insertar apuntes contables concurrentes (víctima 1205 en
    /// ContabilidadService.CrearLineas, ~10 casos entre el 29/06 y el 09/07). Un deadlock es
    /// transitorio (SQL Server revierte entera la transacción víctima y la otra continúa), así que
    /// la operación completa se reintenta con contexto/transacción nuevos, de forma acotada.
    /// </summary>
    [TestClass]
    public class ContabilidadServiceDeadlockTests
    {
        private const int SQL_DEADLOCK_VICTIM = 1205;

        [TestMethod]
        public void EsVictimaDeDeadlock_Sql1205AnidadoEnLaCadena_True()
        {
            // Los catch de ContabilidadService envuelven ("No se ha podido contabilizar el diario"),
            // así que el 1205 hay que buscarlo en la cadena de InnerException, no arriba.
            Exception ex = new Exception("No se ha podido contabilizar el diario",
                new Exception("intermedia", CrearSqlException(SQL_DEADLOCK_VICTIM)));

            Assert.IsTrue(ContabilidadService.EsVictimaDeDeadlock(ex));
        }

        [TestMethod]
        public void EsVictimaDeDeadlock_OtroErrorSql_False()
        {
            Exception ex = new Exception("wrap", CrearSqlException(2627)); // PK duplicada

            Assert.IsFalse(ContabilidadService.EsVictimaDeDeadlock(ex));
        }

        [TestMethod]
        public async Task ReintentarSiDeadlock_DeadlockTransitorio_ReintentaYDevuelve()
        {
            int intentos = 0;
            int resultado = await ContabilidadService.ReintentarSiDeadlock(() =>
            {
                intentos++;
                if (intentos < 3)
                {
                    throw new Exception("wrap", CrearSqlException(SQL_DEADLOCK_VICTIM));
                }
                return Task.FromResult(42);
            }, maxIntentos: 3, retrasoBaseMs: 0);

            Assert.AreEqual(42, resultado);
            Assert.AreEqual(3, intentos);
        }

        [TestMethod]
        public async Task ReintentarSiDeadlock_DeadlockPersistente_LanzaTrasAgotarIntentos()
        {
            int intentos = 0;
            try
            {
                _ = await ContabilidadService.ReintentarSiDeadlock<int>(() =>
                {
                    intentos++;
                    throw new Exception("wrap", CrearSqlException(SQL_DEADLOCK_VICTIM));
                }, maxIntentos: 3, retrasoBaseMs: 0);
                Assert.Fail("Debería haber lanzado tras agotar los intentos");
            }
            catch (Exception ex)
            {
                Assert.IsTrue(ContabilidadService.EsVictimaDeDeadlock(ex), "Debe propagar el deadlock original");
            }
            Assert.AreEqual(3, intentos);
        }

        [TestMethod]
        public async Task ReintentarSiDeadlock_ErrorQueNoEsDeadlock_NoReintenta()
        {
            int intentos = 0;
            _ = await Assert.ThrowsExceptionAsync<InvalidOperationException>(() =>
                ContabilidadService.ReintentarSiDeadlock<int>(() =>
                {
                    intentos++;
                    throw new InvalidOperationException("otro error");
                }, maxIntentos: 3, retrasoBaseMs: 0));

            Assert.AreEqual(1, intentos);
        }

        // ----- #288 punto 2: la variante SÍNCRONA de la policy común (GestorClientes.ObtenerClientes) -----

        [TestMethod]
        public void ReintentosSql_Sincrono_DeadlockTransitorio_ReintentaYDevuelve()
        {
            int intentos = 0;
            int resultado = NestoAPI.Infraestructure.ReintentosSql.ReintentarSiDeadlock(() =>
            {
                intentos++;
                if (intentos < 3)
                {
                    throw new Exception("wrap", CrearSqlException(SQL_DEADLOCK_VICTIM));
                }
                return 42;
            }, maxIntentos: 3, retrasoBaseMs: 0);

            Assert.AreEqual(42, resultado);
            Assert.AreEqual(3, intentos);
        }

        [TestMethod]
        public void ReintentosSql_Sincrono_ErrorQueNoEsDeadlock_NoReintenta()
        {
            int intentos = 0;
            _ = Assert.ThrowsException<InvalidOperationException>(() =>
                NestoAPI.Infraestructure.ReintentosSql.ReintentarSiDeadlock<int>(() =>
                {
                    intentos++;
                    throw new InvalidOperationException("otro error");
                }, maxIntentos: 3, retrasoBaseMs: 0));

            Assert.AreEqual(1, intentos);
        }

        // ----- #296: el error de negocio del SP no debe quedar enterrado en ruido de transacciones -----

        [TestMethod]
        public void ComponerMensajeSinRuidoDeTransacciones_FiltraElRecuentoYConservaElNegocio()
        {
            // Caso real (Reina, 14/07): prdLiquidar aborta con RAISERROR y el SqlException llega
            // con los errores 266 (recuento BEGIN/COMMIT) por medio, ocultando la causa.
            var errores = new System.Collections.Generic.List<System.Collections.Generic.KeyValuePair<int, string>>
            {
                new System.Collections.Generic.KeyValuePair<int, string>(50000, "No se ha podido liquidar el movimiento del extracto del cliente. Cliente 35615"),
                new System.Collections.Generic.KeyValuePair<int, string>(266, "El recuento de transacciones después de EXECUTE indica un número no coincidente de instrucciones BEGIN y COMMIT."),
                new System.Collections.Generic.KeyValuePair<int, string>(266, "El recuento de transacciones después de EXECUTE indica un número no coincidente de instrucciones BEGIN y COMMIT."),
                new System.Collections.Generic.KeyValuePair<int, string>(50000, "Importes con mismo signo o importe 0.Cliente 35615")
            };

            string mensaje = ContabilidadService.ComponerMensajeSinRuidoDeTransacciones(errores);

            StringAssert.Contains(mensaje, "No se ha podido liquidar");
            StringAssert.Contains(mensaje, "Importes con mismo signo");
            Assert.IsFalse(mensaje.Contains("recuento de transacciones"), "El ruido del desajuste de transacciones no debe llegar al usuario");
        }

        [TestMethod]
        public void ComponerMensajeSinRuidoDeTransacciones_SoloRuido_DevuelveElMensajeGenerico()
        {
            var errores = new System.Collections.Generic.List<System.Collections.Generic.KeyValuePair<int, string>>
            {
                new System.Collections.Generic.KeyValuePair<int, string>(266, "El recuento de transacciones...")
            };

            string mensaje = ContabilidadService.ComponerMensajeSinRuidoDeTransacciones(errores);

            Assert.AreEqual("Error al contabilizar el diario", mensaje);
        }

        // ----- ELMAH 30/11/26: 1205 en CrearLineas a las 16:36, sin usuario; el error no decía qué se contabilizaba -----

        [TestMethod]
        public async Task ReintentarSiDeadlockYDecirlo_Con1205SeReintenta_YSaleBienAlTercero()
        {
            int intentos = 0;
            int resultado = await ContabilidadService.ReintentarSiDeadlockYDecirlo(() =>
            {
                intentos++;
                if (intentos < 3)
                {
                    throw new Exception("No se ha podido contabilizar el diario", CrearSqlException(SQL_DEADLOCK_VICTIM));
                }
                return Task.FromResult(7);
            }, () => "diario _Reembolsos", retrasoBaseMs: 0);

            Assert.AreEqual(7, resultado);
            Assert.AreEqual(3, intentos);
        }

        [TestMethod]
        public async Task ReintentarSiDeadlockYDecirlo_OtroError_NoSeReintentaNiSeEnvuelve()
        {
            int intentos = 0;
            var original = new Exception("PK duplicada", CrearSqlException(2627));
            Exception lanzada = await Assert.ThrowsExceptionAsync<Exception>(() => ContabilidadService.ReintentarSiDeadlockYDecirlo<int>(() =>
            {
                intentos++;
                throw original;
            }, () => "diario _Reembolsos", retrasoBaseMs: 0));

            Assert.AreEqual(1, intentos);
            Assert.AreSame(original, lanzada);
        }

        [TestMethod]
        public async Task ReintentarSiDeadlockYDecirlo_SeRindeAlTercero_YDiceQueSeContabilizaba()
        {
            int intentos = 0;
            Exception lanzada = await Assert.ThrowsExceptionAsync<Exception>(() => ContabilidadService.ReintentarSiDeadlockYDecirlo<int>(() =>
            {
                intentos++;
                throw new Exception("No se ha podido contabilizar el diario", CrearSqlException(SQL_DEADLOCK_VICTIM));
            }, () => "diario _Reembolsos de la empresa 1", retrasoBaseMs: 0));

            Assert.AreEqual(ContabilidadService.INTENTOS_DEADLOCK, intentos);
            Assert.AreEqual(3, intentos);
            StringAssert.Contains(lanzada.Message, "3 veces seguidas (interbloqueo)");
            StringAssert.Contains(lanzada.Message, "diario _Reembolsos de la empresa 1");
            StringAssert.Contains(lanzada.Message, "Vuelva a intentarlo en un momento.");
            Assert.IsTrue(ContabilidadService.EsVictimaDeDeadlock(lanzada), "El 1205 sigue en la cadena (diagnóstico de GlobalExceptionFilter)");
        }

        [TestMethod]
        public async Task ReintentarSiDeadlockYDecirlo_SiDescribirFalla_NoTapaElError()
        {
            Exception lanzada = await Assert.ThrowsExceptionAsync<Exception>(() => ContabilidadService.ReintentarSiDeadlockYDecirlo<int>(
                () => throw new Exception("x", CrearSqlException(SQL_DEADLOCK_VICTIM)),
                () => throw new InvalidOperationException("al describir"), retrasoBaseMs: 0));

            Assert.IsTrue(ContabilidadService.EsVictimaDeDeadlock(lanzada));
            StringAssert.Contains(lanzada.Message, "(interbloqueo)");
        }

        [TestMethod]
        public void DescribirLineas_DiceDiarioEmpresaAsientoUsuarioFechaYCuenta()
        {
            var lineas = new System.Collections.Generic.List<NestoAPI.Models.PreContabilidad>
            {
                new NestoAPI.Models.PreContabilidad { Empresa = "1  ", Diario = "_Reembolsos", Usuario = "Carlos", Fecha = new DateTime(2026, 11, 30), Nº_Cuenta = "4300001   ", Asiento = 1 },
                new NestoAPI.Models.PreContabilidad { Empresa = "1", Diario = "_Reembolsos", Usuario = "Carlos", Fecha = new DateTime(2026, 11, 30), Nº_Cuenta = "57200001", Asiento = 2 }
            };

            Assert.AreEqual("diario _Reembolsos de la empresa 1 (2 líneas, asiento 1, 2, usuario Carlos, fecha 30/11/2026, primera cuenta 4300001)",
                ContabilidadService.DescribirLineas(lineas));
            Assert.AreEqual("diario (sin líneas)", ContabilidadService.DescribirLineas(null));
            StringAssert.Contains(ContabilidadService.DescribirLineas(new System.Collections.Generic.List<NestoAPI.Models.PreContabilidad>
                { new NestoAPI.Models.PreContabilidad { Fecha = new DateTime(2026, 11, 30) } }), "diario ? de la empresa ? (1 línea, asiento ?, usuario ?");
        }

        /// <summary>
        /// SqlException no tiene constructor público: se fabrica por reflection (SqlError interno +
        /// SqlErrorCollection interna + SqlException.CreateException), truco estándar para tests.
        /// </summary>
        private static SqlException CrearSqlException(int number)
        {
            ConstructorInfo ctorError = typeof(SqlError).GetConstructors(BindingFlags.NonPublic | BindingFlags.Instance)
                .OrderBy(c => c.GetParameters().Length)
                .First(c => c.GetParameters().Length >= 7 && c.GetParameters()[0].ParameterType == typeof(int));
            object[] argsError = ctorError.GetParameters().Select((p, i) =>
            {
                if (i == 0) return (object)number;
                if (p.ParameterType == typeof(string)) return "test";
                if (p.ParameterType == typeof(byte)) return (byte)0;
                if (p.ParameterType == typeof(int)) return 0;
                if (p.ParameterType == typeof(uint)) return 0u;
                return null;
            }).ToArray();
            var error = (SqlError)ctorError.Invoke(argsError);

            var collection = (SqlErrorCollection)Activator.CreateInstance(typeof(SqlErrorCollection), nonPublic: true);
            _ = typeof(SqlErrorCollection)
                .GetMethod("Add", BindingFlags.NonPublic | BindingFlags.Instance)
                .Invoke(collection, new object[] { error });

            MethodInfo crear = typeof(SqlException)
                .GetMethod("CreateException", BindingFlags.NonPublic | BindingFlags.Static, null,
                    new[] { typeof(SqlErrorCollection), typeof(string) }, null);
            return (SqlException)crear.Invoke(null, new object[] { collection, "11.0.0" });
        }
    }
}
