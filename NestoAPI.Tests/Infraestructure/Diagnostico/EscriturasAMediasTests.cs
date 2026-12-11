using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Infraestructure;
using NestoAPI.Infraestructure.Diagnostico.EscriturasAMedias;
using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Common;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Formatting;
using System.Threading;
using System.Threading.Tasks;
using System.Transactions;

namespace NestoAPI.Tests.Infraestructure.Diagnostico
{
    /// <summary>Incidencia 1629: detector «[Escritura a medias]», capa 1 de la red de seguridad (solo registra).</summary>
    [TestClass]
    public class EscriturasAMediasTests
    {
        private List<EntradaEscrituraAMedias> registradas;

        [TestInitialize]
        public void Preparar()
        {
            registradas = new List<EntradaEscrituraAMedias>();
            DetectorEscriturasAMedias.Soltar();
            InterruptorEscrituraAMedias.Olvidar();
            InterruptorEscrituraAMedias.Forzado = () => true;
            DetectorEscriturasAMedias.Registrador = e => registradas.Add(e);
        }

        [TestCleanup]
        public void Limpiar()
        {
            InterruptorEscrituraAMedias.Olvidar();
            DetectorEscriturasAMedias.Registrador = null;
            DetectorEscriturasAMedias.Soltar();
        }

        #region Clasificador

        private static ComandoClasificado C(string sql, CommandType tipo = CommandType.Text) => ClasificadorComandosSql.Clasificar(sql, tipo);

        private static void Es(string sql, TipoEscritura tipo, string objeto, CommandType tipoComando = CommandType.Text)
        {
            ComandoClasificado c = C(sql, tipoComando);
            Assert.AreEqual(tipo, c.Tipo, sql);
            Assert.AreEqual(objeto, c.Objeto, sql);
            Assert.IsTrue(c.EsEscritura, sql);
        }

        private static void NoEs(string sql, CommandType tipoComando = CommandType.Text)
        {
            Assert.IsFalse(C(sql, tipoComando).EsEscritura, sql);
        }

        [TestMethod]
        public void Clasificador_InsertDeEfConIdentity()
        {
            Es("INSERT [dbo].[Modificaciones]([Tabla], [Anterior], [Nuevo], [Usuario])\r\nVALUES (@0, @1, @2, @3)\r\nSELECT [Id]\r\nFROM [dbo].[Modificaciones]\r\n" +
               "WHERE @@ROWCOUNT > 0 AND [Id] = scope_identity()", TipoEscritura.Insert, "Modificaciones");
        }

        [TestMethod]
        public void Clasificador_InsertDeEfConDeclareDelante()
        {
            Es("DECLARE @generated_keys table([Id] uniqueidentifier)\r\nINSERT [dbo].[PedidosCompraAdjuntos]([Nombre])\r\nOUTPUT inserted.[Id] INTO @generated_keys\r\n" +
               "VALUES (@0)\r\nSELECT t.[Id]\r\nFROM @generated_keys AS g JOIN [dbo].[PedidosCompraAdjuntos] AS t ON g.[Id] = t.[Id]", TipoEscritura.Insert, "PedidosCompraAdjuntos");
        }

        [TestMethod]
        public void Clasificador_UpdateYDeleteDeEf()
        {
            Es("UPDATE [dbo].[LinPedidoVta]\r\nSET [Estado] = @0\r\nWHERE (([Empresa] = @1) AND ([Número] = @2))", TipoEscritura.Update, "LinPedidoVta");
            Es("DELETE [dbo].[PreExtrProducto]\r\nWHERE ([NºOrden] = @0)", TipoEscritura.Delete, "PreExtrProducto");
            Es("INSERT INTO dbo.PreExtrProducto (Empresa) VALUES (@e)", TipoEscritura.Insert, "PreExtrProducto");
            Es("DELETE FROM PreExtrProducto WHERE Empresa = @e", TipoEscritura.Delete, "PreExtrProducto");
            Es("UPDATE TOP (1) dbo.Clientes SET Estado = 1", TipoEscritura.Update, "Clientes");
            Es("TRUNCATE TABLE dbo.Temporal", TipoEscritura.Delete, "Temporal");
            Es("MERGE INTO dbo.ClubMiembros AS d USING (SELECT 1 AS x) AS o ON 1 = 0 WHEN NOT MATCHED THEN INSERT (x) VALUES (o.x);", TipoEscritura.Merge, "ClubMiembros");
        }

        [TestMethod]
        public void Clasificador_UpdateYDeleteConAliasBuscanLaTabla()
        {
            Es("UPDATE l SET l.Estado = 2 FROM LinPedidoVta l INNER JOIN CabPedidoVta c ON c.Número = l.Número WHERE c.Empresa = @e", TipoEscritura.Update, "LinPedidoVta");
            Es("DELETE m FROM dbo.Modificaciones AS m WHERE m.Id = @id", TipoEscritura.Delete, "Modificaciones");
            Es("UPDATE Clientes SET Estado = 1 WHERE Empresa = @e", TipoEscritura.Update, "Clientes");
        }

        [TestMethod]
        public void Clasificador_Exec()
        {
            Es("EXEC @Resultado = prdExtrProducto @Empresa, @Diario, @Usuario", TipoEscritura.Exec, "prdExtrProducto");
            Es("EXEC dbo.prdCrearAlbaránVta @Empresa, @Pedido", TipoEscritura.Exec, "prdCrearAlbaránVta");
            Es("EXECUTE [dbo].[prdContabilizar] @a", TipoEscritura.Exec, "prdContabilizar");
            Es("[dbo].[prdAjustarDíasPagoCliente]", TipoEscritura.Exec, "prdAjustarDíasPagoCliente", CommandType.StoredProcedure);
            Es("prdCrearPedidoCmpAuto @Empresa, @Usuario", TipoEscritura.Exec, "prdCrearPedidoCmpAuto");
            Es("EXEC (@sql)", TipoEscritura.Exec, "(dinámico)");
        }

        [TestMethod]
        public void Clasificador_SpExecutesqlMiraDentro()
        {
            Es("EXEC sp_executesql N'UPDATE dbo.Inmovilizados SET Producto = @p WHERE x = ''a''', N'@p char(15)', @p = @p", TipoEscritura.Update, "Inmovilizados");
            NoEs("EXEC sp_executesql N'SELECT Id FROM dbo.Novedades WHERE Privada = 1'");
            Es("IF COL_LENGTH('dbo.Inmovilizados', 'NumeroSerie') IS NOT NULL\r\n    EXEC sp_executesql N'UPDATE dbo.Inmovilizados SET Producto = @Producto'",
                TipoEscritura.Update, "Inmovilizados");
        }

        [TestMethod]
        public void Clasificador_SetNocountYComentariosDelante()
        {
            Es("SET NOCOUNT ON;\r\nINSERT INTO dbo.Cupones (Codigo) VALUES (@c)", TipoEscritura.Insert, "Cupones");
            Es("-- comentario\r\n/* otro\r\n UPDATE falso */\r\nSET XACT_ABORT ON\r\nDELETE FROM dbo.Festivos WHERE Id = 1", TipoEscritura.Delete, "Festivos");
            Es("IF NOT EXISTS (SELECT 1 FROM dbo.Festivos WHERE Fecha = @f) INSERT INTO dbo.Festivos (Fecha) VALUES (@f)", TipoEscritura.Insert, "Festivos");
        }

        [TestMethod]
        public void Clasificador_LoQueNoEsEscritura()
        {
            NoEs("SELECT [Extent1].[Empresa] FROM [dbo].[Clientes] AS [Extent1] WHERE 'UPDATE' = [Extent1].[Nombre]");
            NoEs("SET NOCOUNT ON; SELECT 1");
            NoEs("WITH x AS (SELECT 1 AS a) SELECT a FROM x");
            NoEs("INSERT INTO #temp (a) SELECT 1");
            NoEs("DECLARE @t TABLE (a int)\r\nINSERT INTO @t (a) VALUES (1)\r\nSELECT a FROM @t");
            NoEs("IF OBJECT_ID('dbo.X') IS NULL SELECT 0 ELSE SELECT 1 WHERE 'DELETE' = 'x'");
            NoEs("");
            NoEs(null);
            NoEs("Clientes", CommandType.TableDirect);
        }

        [TestMethod]
        public void Clasificador_TemporalPrimeroYDespuesTablaDeVerdad()
        {
            Es("INSERT INTO #t (a) SELECT 1;\r\nUPDATE dbo.Clientes SET Estado = 1", TipoEscritura.Update, "Clientes");
        }

        [TestMethod]
        public void Clasificador_TextoEnormeNoSeRecorreEntero()
        {
            string relleno = new string(' ', ClasificadorComandosSql.MAXIMO_RECORRIDO + 100);
            NoEs("IF 1 = 1" + relleno + "UPDATE dbo.Clientes SET Estado = 1");
        }

        #endregion

        #region Contexto y transacciones

        private static ComandoClasificado Insert(string tabla) => new ComandoClasificado { Tipo = TipoEscritura.Insert, Objeto = tabla };
        private static ComandoClasificado Update(string tabla) => new ComandoClasificado { Tipo = TipoEscritura.Update, Objeto = tabla };

        private static GrupoEscrituras G(ContextoEscrituras c, string tabla) => c.Resumen().Grupos.Single(g => g.Objeto == tabla);

        [TestMethod]
        public void Contexto_SinTransaccion_ConfirmadaAlMomento()
        {
            var c = new ContextoEscrituras();
            c.Escritura(Insert("PreExtrProducto"), null, null);
            Assert.AreEqual(1, G(c, "PreExtrProducto").Confirmadas);
            Assert.AreEqual(1, c.Resumen().ConfirmadasQueCuentan);
        }

        [TestMethod]
        public void Contexto_TransaccionDeEf_PendienteHastaElCommit()
        {
            var c = new ContextoEscrituras();
            var tx = new TransaccionFalsa();
            c.Escritura(Update("LinPedidoVta"), tx, null);
            c.Escritura(Update("LinPedidoVta"), tx, null);
            Assert.AreEqual(0, c.Resumen().ConfirmadasQueCuentan);
            Assert.AreEqual(2, c.Resumen().Pendientes);
            c.TransaccionConfirmada(tx);
            Assert.AreEqual(2, G(c, "LinPedidoVta").Confirmadas);
            Assert.AreEqual(0, c.Resumen().Pendientes);
        }

        [TestMethod]
        public void Contexto_TransaccionDeEf_RollbackODisposeSinCommit_Descartada()
        {
            var c = new ContextoEscrituras();
            var tx1 = new TransaccionFalsa();
            var tx2 = new TransaccionFalsa();
            c.Escritura(Update("LinPedidoVta"), tx1, null);
            c.Escritura(Insert("PreExtrProducto"), tx2, null);
            c.TransaccionDescartada(tx1);
            c.TransaccionDescartada(tx2);
            Assert.AreEqual(0, c.Resumen().ConfirmadasQueCuentan);
            Assert.AreEqual(1, G(c, "LinPedidoVta").Descartadas);
            Assert.AreEqual(1, G(c, "PreExtrProducto").Descartadas);
        }

        [TestMethod]
        public void Contexto_DosTransacciones_SoloSeConfirmaLaSuya()
        {
            var c = new ContextoEscrituras();
            var tx1 = new TransaccionFalsa();
            var tx2 = new TransaccionFalsa();
            c.Escritura(Update("LinPedidoVta"), tx1, null);
            c.Escritura(Insert("PreExtrProducto"), tx2, null);
            c.TransaccionConfirmada(tx1);
            c.TransaccionDescartada(tx2);
            Assert.AreEqual(1, G(c, "LinPedidoVta").Confirmadas);
            Assert.AreEqual(0, G(c, "PreExtrProducto").Confirmadas);
        }

        [TestMethod]
        public void Contexto_TransaccionAmbiente_CompleteConfirma()
        {
            var c = new ContextoEscrituras();
            using (var scope = new TransactionScope())
            {
                c.Escritura(Insert("Clientes"), null, Transaction.Current);
                // Un TransactionScope anidado (Required) comparte la transacción
                using (var anidado = new TransactionScope())
                {
                    c.Escritura(Update("Clientes"), null, Transaction.Current);
                    anidado.Complete();
                }
                Assert.AreEqual(0, c.Resumen().ConfirmadasQueCuentan);
                scope.Complete();
            }
            Assert.AreEqual(2, c.Resumen().ConfirmadasQueCuentan);
        }

        [TestMethod]
        public void Contexto_TransaccionAmbiente_SinComplete_Descartada()
        {
            var c = new ContextoEscrituras();
            using (new TransactionScope())
            {
                c.Escritura(Insert("Clientes"), null, Transaction.Current);
            }
            Assert.AreEqual(0, c.Resumen().ConfirmadasQueCuentan);
            Assert.AreEqual(1, G(c, "Clientes").Descartadas);
        }

        [TestMethod]
        public void Contexto_TransaccionDeEfDentroDeAmbiente_HacenFaltaLasDos()
        {
            var c = new ContextoEscrituras();
            var tx = new TransaccionFalsa();
            using (var scope = new TransactionScope())
            {
                c.Escritura(Insert("Clientes"), tx, Transaction.Current);
                c.TransaccionConfirmada(tx);
                Assert.AreEqual(0, c.Resumen().ConfirmadasQueCuentan);
                scope.Complete();
            }
            Assert.AreEqual(1, c.Resumen().ConfirmadasQueCuentan);
        }

        [TestMethod]
        public void Contexto_TablasDeRastro_NoCuentan()
        {
            var c = new ContextoEscrituras();
            c.Escritura(Insert("Modificaciones"), null, null);
            c.Escritura(Insert("modificaciones"), null, null);
            c.Escritura(Insert("CalidadEventos"), null, null);
            c.Escritura(new ComandoClasificado { Tipo = TipoEscritura.Exec, Objeto = "sp_getapplock" }, null, null);
            Assert.AreEqual(0, c.Resumen().ConfirmadasQueCuentan);
            Assert.IsTrue(ExclusionesEscrituraAMedias.NoCuenta("PedidosVentaCreadores"));
            Assert.IsTrue(ExclusionesEscrituraAMedias.NoCuenta("ContadoresGlobales"));
            Assert.IsTrue(ExclusionesEscrituraAMedias.NoCuenta("Nesto_sync"));
            Assert.IsTrue(ExclusionesEscrituraAMedias.NoCuenta("ELMAH_Error"));
            Assert.IsFalse(ExclusionesEscrituraAMedias.NoCuenta("LinPedidoVta"));
        }

        /// <summary>
        /// Regresión (10/12/26 17:16): POST api/PedidosVenta → 400 PEDIDO_VALIDACION_FALLO salía como «[Escritura a medias]» con
        /// «Ha quedado guardado (cuenta): EXEC prdAjustarDíasPagoCliente», que solo calcula la fecha (no escribe nada).
        /// </summary>
        [TestMethod]
        public void Contexto_PrdAjustarDiasPagoCliente_NoCuenta()
        {
            var c = new ContextoEscrituras();
            c.Escritura(C("[dbo].[prdAjustarDíasPagoCliente]", CommandType.StoredProcedure), null, null);
            c.Escritura(C("EXEC @r = prdAjustarDíasPagoCliente @Empresa, @Cliente, @Contacto, @Fecha, @FechaOut OUTPUT"), null, null);

            Assert.AreEqual(0, c.Resumen().ConfirmadasQueCuentan);
            Assert.IsTrue(ExclusionesEscrituraAMedias.NoCuenta("prdAjustarDíasPagoCliente"));
            Assert.IsTrue(ExclusionesEscrituraAMedias.NoCuenta("PRDAJUSTARDÍASPAGOCLIENTE"));
            Assert.IsFalse(ExclusionesEscrituraAMedias.NoCuenta("prdExtrProducto"), "Solo ese procedimiento, no los que escriben");
        }

        [TestMethod]
        public void Contexto_Cerrado_NoApuntaNada()
        {
            var c = new ContextoEscrituras();
            c.Cerrar();
            c.Escritura(Insert("Clientes"), null, null);
            c.Fallo(Insert("Clientes"), "x");
            Assert.AreEqual(0, c.Resumen().Grupos.Count);
        }

        [TestMethod]
        public void Contexto_Topes()
        {
            var c = new ContextoEscrituras();
            for (int k = 0; k < ContextoEscrituras.MAXIMO_GRUPOS + 10; k++)
            {
                c.Escritura(Insert("T" + k), null, null);
                c.Fallo(Insert("T" + k), new string('x', 5000));
            }
            ResumenEscrituras r = c.Resumen();
            Assert.AreEqual(ContextoEscrituras.MAXIMO_GRUPOS, r.Grupos.Count);
            Assert.IsTrue(r.Desbordado);
            Assert.AreEqual(ContextoEscrituras.MAXIMO_MENSAJES_FALLO, r.MensajesFallo.Count);
            Assert.IsTrue(r.MensajesFallo.All(m => m.Length < ContextoEscrituras.LONGITUD_MENSAJE_FALLO + 50));
        }

        #endregion

        #region Interceptor

        [TestMethod]
        public void Interceptor_SinContexto_NoHaceNada()
        {
            Assert.IsNull(DetectorEscriturasAMedias.Actual);
            var cmd = new ComandoFalso("UPDATE dbo.Clientes SET Estado = 1");
            InterceptorEscriturasAMedias.AlEmpezar(cmd);
            InterceptorEscriturasAMedias.AlTerminar(cmd, null);
            InterceptorEscriturasAMedias.AlEmpezar(null);
            InterceptorEscriturasAMedias.AlTerminar(null, new Exception("x"));
        }

        [TestMethod]
        public void Interceptor_ApuntaEscrituraConfirmadaPendienteYFallo()
        {
            ContextoEscrituras c = DetectorEscriturasAMedias.Abrir("POST api/x");
            var interceptor = new InterceptorEscriturasAMedias();
            var tx = new TransaccionFalsa();

            Ejecutar(new ComandoFalso("UPDATE [dbo].[LinPedidoVta]\r\nSET [Estado] = @0", tx), null);
            Ejecutar(new ComandoFalso("SELECT 1 FROM dbo.Clientes"), null);
            Assert.AreEqual(1, c.Resumen().Pendientes);
            interceptor.Committed(tx, null);
            Assert.AreEqual(1, G(c, "LinPedidoVta").Confirmadas);

            Ejecutar(new ComandoFalso("EXEC @Resultado = prdExtrProducto @Empresa, @Diario, @Usuario"),
                new Exception("Error al ejecutar el comando.", new Exception("Se quedaría un stock negativo")));
            GrupoEscrituras sp = G(c, "prdExtrProducto");
            Assert.AreEqual(1, sp.Fallidas);
            Assert.AreEqual(0, sp.Confirmadas);
            StringAssert.Contains(c.Resumen().MensajesFallo.Single(), "Se quedaría un stock negativo");
        }

        [TestMethod]
        public void Interceptor_RollbackYDisposed_Descartan()
        {
            ContextoEscrituras c = DetectorEscriturasAMedias.Abrir("POST api/x");
            var interceptor = new InterceptorEscriturasAMedias();
            var tx1 = new TransaccionFalsa();
            var tx2 = new TransaccionFalsa();
            Ejecutar(new ComandoFalso("INSERT [dbo].[Clientes]([a]) VALUES (@0)", tx1), null);
            Ejecutar(new ComandoFalso("INSERT [dbo].[Prepagos]([a]) VALUES (@0)", tx2), null);
            interceptor.RolledBack(tx1, null);
            interceptor.Disposed(tx2, null);
            Assert.AreEqual(0, c.Resumen().ConfirmadasQueCuentan);
            Assert.AreEqual(0, c.Resumen().Pendientes);
        }

        private static void Ejecutar(DbCommand cmd, Exception excepcion)
        {
            InterceptorEscriturasAMedias.AlEmpezar(cmd);
            InterceptorEscriturasAMedias.AlTerminar(cmd, excepcion);
        }

        #endregion

        #region Regla y texto

        private static ResumenEscrituras ResumenCon(params Action<ContextoEscrituras>[] pasos)
        {
            var c = new ContextoEscrituras();
            foreach (Action<ContextoEscrituras> paso in pasos)
            {
                paso(c);
            }
            return c.Resumen();
        }

        [TestMethod]
        public void Regla_200NoRegistraAunqueHayaEscrito()
        {
            Assert.IsFalse(ReglaEscrituraAMedias.DebeRegistrar(200, false, ResumenCon(c => c.Escritura(Insert("Clientes"), null, null))));
            Assert.IsFalse(ReglaEscrituraAMedias.DebeRegistrar(201, false, ResumenCon(c => c.Escritura(Insert("Clientes"), null, null))));
        }

        [TestMethod]
        public void Regla_400SinEscrituras_NoRegistra()
        {
            Assert.IsFalse(ReglaEscrituraAMedias.DebeRegistrar(400, false, ResumenCon()));
        }

        [TestMethod]
        public void Regla_400ConSoloRastro_NoRegistra()
        {
            Assert.IsFalse(ReglaEscrituraAMedias.DebeRegistrar(400, false, ResumenCon(c => c.Escritura(Insert("Modificaciones"), null, null))));
        }

        [TestMethod]
        public void Regla_400ConEscrituraConfirmada_Registra()
        {
            Assert.IsTrue(ReglaEscrituraAMedias.DebeRegistrar(400, false, ResumenCon(c => c.Escritura(Insert("Clientes"), null, null))));
            Assert.IsTrue(ReglaEscrituraAMedias.DebeRegistrar(500, false, ResumenCon(c => c.Escritura(Insert("Clientes"), null, null))));
        }

        [TestMethod]
        public void Regla_ExcepcionConEscritura_Registra()
        {
            Assert.IsTrue(ReglaEscrituraAMedias.DebeRegistrar(null, true, ResumenCon(c => c.Escritura(Insert("Clientes"), null, null))));
        }

        [TestMethod]
        public void Regla_RollbackNoRegistra()
        {
            var tx = new TransaccionFalsa();
            Assert.IsFalse(ReglaEscrituraAMedias.DebeRegistrar(400, false, ResumenCon(
                c => c.Escritura(Insert("Clientes"), tx, null), c => c.TransaccionDescartada(tx))));
        }

        [TestMethod]
        public void Regla_EsperadaNoRegistra()
        {
            Assert.IsFalse(ReglaEscrituraAMedias.DebeRegistrar(409, false, ResumenCon(
                c => c.Escritura(Insert("Clientes"), null, null), c => c.EscrituraParcialEsperada = true)));
        }

        [TestMethod]
        public void Texto_ComoElCasoReal()
        {
            ResumenEscrituras r = ResumenCon(
                c => { for (int k = 0; k < 3; k++) { c.Escritura(Update("LinPedidoVta"), null, null); } },
                c => { for (int k = 0; k < 3; k++) { c.Escritura(Insert("PreExtrProducto"), null, null); } },
                c => c.Escritura(Insert("Modificaciones"), null, null),
                c => c.Fallo(new ComandoClasificado { Tipo = TipoEscritura.Exec, Objeto = "prdExtrProducto" }, "Se quedaría un stock negativo"));
            EntradaEscrituraAMedias e = ReglaEscrituraAMedias.Texto("POST api/PedidosVenta/1/2/EntregarAhora", "400", "DOMINIO\\alguien", r,
                "{\"Message\":\"No se ha podido dar de baja el stock\"}", null, "api/PedidosVenta/{empresa}/{nota}/EntregarAhora");

            Assert.AreEqual("[Escritura a medias] POST api/PedidosVenta/1/2/EntregarAhora → 400: LinPedidoVta U×3, PreExtrProducto I×3, EXEC prdExtrProducto ✗", e.Mensaje);
            StringAssert.Contains(e.Detalle, "Usuario: DOMINIO\\alguien");
            StringAssert.Contains(e.Detalle, "Modificaciones I×1");
            StringAssert.Contains(e.Detalle, "Error SQL: EXEC prdExtrProducto ✗ — Se quedaría un stock negativo");
            StringAssert.Contains(e.Detalle, "No se ha podido dar de baja el stock");
            StringAssert.Contains(e.Detalle, "api/PedidosVenta/{empresa}/{nota}/EntregarAhora");
        }

        [TestMethod]
        public void Texto_Topes()
        {
            ResumenEscrituras r = ResumenCon(c =>
            {
                for (int k = 0; k < 40; k++)
                {
                    c.Escritura(Insert("TablaConUnNombreMuyLargoDeVerdad" + k), null, null);
                }
            });
            EntradaEscrituraAMedias e = ReglaEscrituraAMedias.Texto("POST api/x", "400", null, r, new string('r', 5000), new Exception(new string('e', 5000)));
            Assert.IsTrue(e.Mensaje.Length <= ReglaEscrituraAMedias.LONGITUD_MENSAJE);
            Assert.IsTrue(e.Detalle.Length <= ReglaEscrituraAMedias.LONGITUD_DETALLE + 1);
            StringAssert.Contains(e.Detalle, "(sin usuario)");
        }

        #endregion

        #region Interruptor

        private class LectorFalso : ILectorParametrosUsuario
        {
            public string Valor;
            public bool Falla;
            public int Lecturas;
            public string LeerParametro(string empresa, string usuario, string parametro) => throw new NotImplementedException();
            public string LeerParametroSinDefecto(string empresa, string usuario, string parametro)
            {
                Lecturas++;
                Assert.AreEqual(InterruptorEscrituraAMedias.CLAVE, parametro);
                Assert.AreEqual("(defecto)", usuario);
                if (Falla)
                {
                    throw new Exception("sin BD");
                }
                return Valor;
            }
        }

        [TestMethod]
        public void Interruptor_SinFilaEncendido_CeroApagado_FalloEncendido_ConCache()
        {
            InterruptorEscrituraAMedias.Olvidar();
            var lector = new LectorFalso { Valor = null };
            InterruptorEscrituraAMedias.Lector = lector;
            Assert.IsTrue(InterruptorEscrituraAMedias.Encendido());
            Assert.IsTrue(InterruptorEscrituraAMedias.Encendido());
            Assert.AreEqual(1, lector.Lecturas, "Con caché");

            InterruptorEscrituraAMedias.Olvidar();
            InterruptorEscrituraAMedias.Lector = new LectorFalso { Valor = " 0 " };
            Assert.IsFalse(InterruptorEscrituraAMedias.Encendido());

            InterruptorEscrituraAMedias.Olvidar();
            InterruptorEscrituraAMedias.Lector = new LectorFalso { Falla = true };
            Assert.IsTrue(InterruptorEscrituraAMedias.Encendido());

            Assert.IsTrue(InterruptorEscrituraAMedias.Interpretar("1"));
            Assert.IsTrue(InterruptorEscrituraAMedias.Interpretar(""));
        }

        [TestMethod]
        public void Apagado_NoAbreContexto()
        {
            InterruptorEscrituraAMedias.Forzado = () => false;
            Assert.IsNull(DetectorEscriturasAMedias.Abrir("GET api/x"));
            Assert.IsNull(DetectorEscriturasAMedias.Actual);
        }

        #endregion

        #region Nunca lanza

        [TestMethod]
        public void NuncaLanza()
        {
            Assert.IsNull(DetectorEscriturasAMedias.Cerrar(null, null, 400, null, null, null, null));
            // Interruptor roto = encendido (solo registra), sin lanzar
            InterruptorEscrituraAMedias.Forzado = () => throw new Exception("interruptor roto");
            Assert.IsNotNull(DetectorEscriturasAMedias.Abrir("GET api/x"));
            DetectorEscriturasAMedias.Soltar();

            InterruptorEscrituraAMedias.Forzado = () => true;
            DetectorEscriturasAMedias.Registrador = e => throw new Exception("ELMAH caído");
            ContextoEscrituras c = DetectorEscriturasAMedias.Abrir("POST api/x");
            c.Escritura(Insert("Clientes"), null, null);
            _ = DetectorEscriturasAMedias.Cerrar(c, "POST api/x", 400, "400", null, null, null);

            var interceptor = new InterceptorEscriturasAMedias();
            interceptor.Committed(null, null);
            interceptor.RolledBack(null, null);
            interceptor.Disposed(null, null);
            interceptor.NonQueryExecuting(new ComandoQueRevienta(), null);
            interceptor.NonQueryExecuted(new ComandoQueRevienta(), null);
            interceptor.ReaderExecuted(null, null);
            Assert.IsNotNull(ClasificadorComandosSql.Clasificar("UPDATE [dbo", CommandType.Text).ToString());
            Assert.IsNotNull(ClasificadorComandosSql.Clasificar("EXEC sp_executesql N'", CommandType.Text).ToString());
            Assert.IsNotNull(ClasificadorComandosSql.Clasificar("/* sin cerrar", CommandType.Text).ToString());
        }

        #endregion

        #region De extremo a extremo con el handler (fakes)

        /// <summary>
        /// El caso real de la incidencia 1629, con fakes: guarda (LinPedidoVta y PreExtrProducto confirmados por su transacción, y el rastro), el
        /// procedimiento de stock falla fuera de transacción y la acción devuelve 400 → queda registrado. La respuesta no cambia.
        /// </summary>
        [TestMethod]
        public async Task Handler_GuardarSpFalla400_QuedaRegistrado()
        {
            var interior = new HandlerFalso(_ =>
            {
                var interceptor = new InterceptorEscriturasAMedias();
                var tx = new TransaccionFalsa();
                for (int k = 0; k < 3; k++)
                {
                    Ejecutar(new ComandoFalso("UPDATE [dbo].[LinPedidoVta]\r\nSET [Estado] = @0\r\nWHERE ([Número] = @1)", tx), null);
                    Ejecutar(new ComandoFalso("INSERT [dbo].[PreExtrProducto]([Empresa]) VALUES (@0)\r\nSELECT [NºOrden] FROM [dbo].[PreExtrProducto] WHERE @@ROWCOUNT > 0", tx), null);
                }
                interceptor.Committed(tx, null);
                interceptor.Disposed(tx, null);
                Ejecutar(new ComandoFalso("EXEC @Resultado = prdExtrProducto @Empresa, @Diario, @Usuario"),
                    new Exception("Se quedaría un stock negativo"));
                return new HttpResponseMessage(HttpStatusCode.BadRequest)
                {
                    Content = new ObjectContent<object>(new { Message = "No se ha podido dar de baja el stock de la nota." }, new JsonMediaTypeFormatter())
                };
            });
            HttpResponseMessage respuesta = await Enviar(interior, HttpMethod.Post, "http://localhost/api/PedidosVenta/1/2/EntregarAhora?ensayo=false");

            Assert.AreEqual(HttpStatusCode.BadRequest, respuesta.StatusCode);
            EntradaEscrituraAMedias e = registradas.Single();
            Assert.AreEqual("[Escritura a medias] POST api/PedidosVenta/1/2/EntregarAhora → 400: LinPedidoVta U×3, PreExtrProducto I×3, EXEC prdExtrProducto ✗", e.Mensaje);
            StringAssert.Contains(e.Detalle, "No se ha podido dar de baja el stock de la nota.");
            StringAssert.Contains(e.Detalle, "Se quedaría un stock negativo");
            Assert.IsFalse(e.Mensaje.Contains("ensayo"), "Sin la query");
            Assert.IsNull(DetectorEscriturasAMedias.Actual);
        }

        [TestMethod]
        public async Task Handler_200_NoRegistra()
        {
            var interior = new HandlerFalso(_ =>
            {
                Ejecutar(new ComandoFalso("INSERT INTO dbo.Clientes (a) VALUES (1)"), null);
                return new HttpResponseMessage(HttpStatusCode.OK);
            });
            _ = await Enviar(interior, HttpMethod.Post, "http://localhost/api/Clientes");
            Assert.AreEqual(0, registradas.Count);
        }

        [TestMethod]
        public async Task Handler_RollbackY400_NoRegistra()
        {
            var interior = new HandlerFalso(_ =>
            {
                var tx = new TransaccionFalsa();
                Ejecutar(new ComandoFalso("INSERT INTO dbo.Clientes (a) VALUES (1)", tx), null);
                new InterceptorEscriturasAMedias().RolledBack(tx, null);
                return new HttpResponseMessage(HttpStatusCode.BadRequest);
            });
            _ = await Enviar(interior, HttpMethod.Post, "http://localhost/api/Clientes");
            Assert.AreEqual(0, registradas.Count);
        }

        [TestMethod]
        public async Task Handler_ExcepcionConEscritura_RegistraYLaExcepcionSigue()
        {
            var interior = new HandlerFalso(_ =>
            {
                Ejecutar(new ComandoFalso("INSERT INTO dbo.Clientes (a) VALUES (1)"), null);
                throw new InvalidOperationException("se rompió");
            });
            await Assert.ThrowsExceptionAsync<InvalidOperationException>(() => Enviar(interior, HttpMethod.Post, "http://localhost/api/Clientes"));
            EntradaEscrituraAMedias e = registradas.Single();
            StringAssert.StartsWith(e.Mensaje, "[Escritura a medias] POST api/Clientes → excepción: Clientes I×1");
            StringAssert.Contains(e.Detalle, "se rompió");
        }

        [TestMethod]
        public async Task Handler_Esperada_NoRegistra()
        {
            var interior = new HandlerFalso(_ =>
            {
                Ejecutar(new ComandoFalso("INSERT INTO dbo.Clientes (a) VALUES (1)"), null);
                new EscrituraParcialEsperadaAttribute("prueba").OnActionExecuting(null);
                return new HttpResponseMessage(HttpStatusCode.Conflict);
            });
            _ = await Enviar(interior, HttpMethod.Post, "http://localhost/api/Clientes");
            Assert.AreEqual(0, registradas.Count);
        }

        [TestMethod]
        public async Task Handler_Apagado_NoRegistraNiAbre()
        {
            InterruptorEscrituraAMedias.Forzado = () => false;
            ContextoEscrituras vista = null;
            var interior = new HandlerFalso(_ =>
            {
                vista = DetectorEscriturasAMedias.Actual;
                Ejecutar(new ComandoFalso("INSERT INTO dbo.Clientes (a) VALUES (1)"), null);
                return new HttpResponseMessage(HttpStatusCode.BadRequest);
            });
            _ = await Enviar(interior, HttpMethod.Post, "http://localhost/api/Clientes");
            Assert.IsNull(vista);
            Assert.AreEqual(0, registradas.Count);
        }

        [TestMethod]
        public void Hangfire_JobQueFallaConEscritura_Registra()
        {
            ContextoEscrituras c = DetectorEscriturasAMedias.Abrir("Hangfire Clase.Metodo (job 7)");
            Ejecutar(new ComandoFalso("UPDATE dbo.Clientes SET a = 1"), null);
            EntradaEscrituraAMedias e = FiltroEscrituraAMediasHangfire.CerrarJob(c, c.Origen, new Exception("falló el job"));
            Assert.IsNotNull(e);
            StringAssert.StartsWith(e.Mensaje, "[Escritura a medias] Hangfire Clase.Metodo (job 7) → falló: Clientes U×1");

            ContextoEscrituras bien = DetectorEscriturasAMedias.Abrir("Hangfire Clase.Metodo (job 8)");
            Ejecutar(new ComandoFalso("UPDATE dbo.Clientes SET a = 1"), null);
            Assert.IsNull(FiltroEscrituraAMediasHangfire.CerrarJob(bien, bien.Origen, null));
            Assert.AreEqual(1, registradas.Count);
        }

        private static async Task<HttpResponseMessage> Enviar(HttpMessageHandler interior, HttpMethod metodo, string url)
        {
            var handler = new EscrituraAMediasHandler { InnerHandler = interior };
            using (var invocador = new HttpMessageInvoker(handler))
            {
                return await invocador.SendAsync(new HttpRequestMessage(metodo, url), CancellationToken.None);
            }
        }

        private sealed class HandlerFalso : HttpMessageHandler
        {
            private readonly Func<HttpRequestMessage, HttpResponseMessage> responder;

            public HandlerFalso(Func<HttpRequestMessage, HttpResponseMessage> responder)
            {
                this.responder = responder;
            }

            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                await Task.Yield(); // como una acción de verdad: el resto, tras un await
                return responder(request);
            }
        }

        #endregion
    }

    #region Fakes de ADO.NET

    internal sealed class TransaccionFalsa : DbTransaction
    {
        public override System.Data.IsolationLevel IsolationLevel => System.Data.IsolationLevel.ReadCommitted;
        protected override DbConnection DbConnection => null;
        public override void Commit() { }
        public override void Rollback() { }
    }

    internal class ComandoFalso : DbCommand
    {
        public ComandoFalso(string texto = null, DbTransaction transaccion = null)
        {
            CommandText = texto;
            DbTransaction = transaccion;
        }

        public override string CommandText { get; set; }
        public override int CommandTimeout { get; set; }
        public override CommandType CommandType { get; set; } = CommandType.Text;
        public override bool DesignTimeVisible { get; set; }
        public override UpdateRowSource UpdatedRowSource { get; set; }
        protected override DbConnection DbConnection { get; set; }
        protected override DbParameterCollection DbParameterCollection => null;
        protected override DbTransaction DbTransaction { get; set; }
        public override void Cancel() { }
        public override int ExecuteNonQuery() => 0;
        public override object ExecuteScalar() => null;
        public override void Prepare() { }
        protected override DbParameter CreateDbParameter() => null;
        protected override DbDataReader ExecuteDbDataReader(CommandBehavior behavior) => null;
    }

    internal sealed class ComandoQueRevienta : ComandoFalso
    {
        public override string CommandText { get => throw new InvalidOperationException("revienta"); set { } }
    }

    #endregion
}
