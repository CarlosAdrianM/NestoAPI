using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Infraestructure.CanalesExternos.Amazon.StockAmazon;
using System;
using System.Collections.Generic;
using System.Data.SqlClient;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace NestoAPI.Tests.Infrastructure.CanalesExternos.Amazon
{
    /// <summary>NestoAPI#917 corte 3: el script y el repositorio del rastro contra un SQL Server DE VERDAD (LocalDB; sin ella, Inconclusive).</summary>
    [TestClass]
    public class SubidaStockAmazonLocalDbTests
    {
        private const string SERVIDOR = @"Data Source=(localdb)\MSSQLLocalDB;Integrated Security=True;Connect Timeout=30";
        private static string baseDatos;
        private static string motivoSinProbar;

        [ClassInitialize]
        public static void CrearBase(TestContext contexto)
        {
            string nueva = "NestoApiTest_SubidaAmazon_" + Guid.NewGuid().ToString("N").Substring(0, 8);
            try
            {
                Ejecutar("master", $"CREATE DATABASE [{nueva}] COLLATE Modern_Spanish_CI_AS");
            }
            catch (Exception ex)
            {
                motivoSinProbar = "Sin LocalDB ((localdb)\\MSSQLLocalDB) no se puede probar contra SQL de verdad: " + ex.Message;
                return;
            }
            baseDatos = nueva;
            Ejecutar(baseDatos, "CREATE TABLE dbo.ParametrosUsuario (Empresa char(3) NOT NULL, Clave char(50) NOT NULL, Usuario char(30) NOT NULL, Valor char(162) NULL, " +
                "Usuario2 char(50) NULL, [Fecha Modificación] datetime NOT NULL, PRIMARY KEY (Empresa, Clave, Usuario))");
        }

        [ClassCleanup]
        public static void BorrarBase()
        {
            if (baseDatos != null)
            {
                SqlConnection.ClearAllPools();
                Ejecutar("master", $"ALTER DATABASE [{baseDatos}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{baseDatos}]");
            }
        }

        [TestMethod]
        public void ElScriptDosVeces_ApagadoDeFabrica_YTodoElRecorridoDelRastro()
        {
            if (motivoSinProbar != null)
            {
                Assert.Inconclusive(motivoSinProbar);
            }
            var repositorio = new RepositorioSubidaStockAmazonSql(SERVIDOR + ";Initial Catalog=" + baseDatos);
            Assert.IsFalse(repositorio.TablaExiste(), "sin el script");
            Script();
            Ejecutar(baseDatos, "UPDATE ParametrosUsuario SET Valor = 'A,B' WHERE Clave = 'CanalesExternos.Amazon.StockSubida.Skus'");
            Script(); // idempotente: no pisa lo que ya haya
            Assert.IsTrue(repositorio.TablaExiste());
            Assert.AreEqual(6, Escalar("SELECT COUNT(*) FROM ParametrosUsuario"));
            Assert.AreEqual(1, Escalar("SELECT COUNT(*) FROM ParametrosUsuario WHERE Clave = 'CanalesExternos.Amazon.StockSubida' AND Valor = 'Apagado'"));
            Assert.AreEqual(1, Escalar("SELECT COUNT(*) FROM ParametrosUsuario WHERE Valor = 'A,B'"));

            var fecha = new DateTime(2027, 1, 5, 6, 45, 0);
            RastroSubidaStockAmazon Fila(string pasada, string modo, string sku, string resultado) => new RastroSubidaStockAmazon
            {
                Pasada = pasada, Fecha = fecha, Usuario = "Job", Modo = modo, Sku = sku, Producto = "41677", CantidadAntes = null, CantidadSubida = 7, Resultado = resultado,
                Motivo = new string('m', 900), Reactiva = sku == "41677/2"
            };
            int real = repositorio.Apuntar(Fila("20270105-064500000", "Real", "41677/2", "Error"));
            int ensayo = repositorio.Apuntar(Fila("20270105-064500001", "Ensayo", "B", "Aceptada"));
            int noSubida = repositorio.Apuntar(Fila("20270105-064500000", "Real", "C", "NoSubida"));
            Assert.AreEqual(0, repositorio.LeerPorVerificar(fecha.AddDays(-7)).Count, "todavía no consta aceptada");
            repositorio.Completar(real, "Aceptada", null, new string('r', 5000), "s-1");

            SubidaPorVerificarStockAmazon pendiente = repositorio.LeerPorVerificar(fecha.AddDays(-7)).Single();
            Assert.AreEqual(real, pendiente.Id, "ni ensayos ni lo que no se subió");
            Assert.AreEqual(7, pendiente.CantidadSubida);
            Assert.IsTrue(pendiente.Reactiva);
            Assert.AreEqual(0, repositorio.LeerPorVerificar(fecha.AddDays(1)).Count);
            repositorio.Verificar(real, "NoAplicada", "Mírelo", fecha.AddDays(1));
            Assert.AreEqual(0, repositorio.LeerPorVerificar(fecha.AddDays(-7)).Count);

            List<RastroSubidaStockAmazon> todas = repositorio.LeerUltimasPasadas(10);
            CollectionAssert.AreEqual(new[] { ensayo, real, noSubida }, todas.Select(f => f.Id).ToList());
            RastroSubidaStockAmazon r = todas[1];
            Assert.AreEqual("NoAplicada", r.Verificacion);
            Assert.AreEqual("Mírelo", r.MotivoVerificacion);
            Assert.IsTrue(r.Reactiva && !todas[0].Reactiva);
            Assert.AreEqual("s-1", r.SubmissionId);
            Assert.IsNull(r.Motivo);
            Assert.AreEqual(2000, r.Respuesta.Length);
            Assert.AreEqual(500, todas[2].Motivo.Length);
            Assert.AreEqual(2, repositorio.LeerUltimasPasadas(1).Count, "la última pasada es la de la última fila");
        }

        private static void Script()
        {
            string ruta = Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..", "..", "..", "Scripts", "Issue917_AmazonStockSubidas.sql"));
            string sql = File.ReadAllText(ruta).Replace("USE NV;", "");
            foreach (string lote in Regex.Split(sql, @"^\s*GO\s*$", RegexOptions.Multiline).Where(l => l.Trim().Length > 0 && !l.TrimStart().StartsWith("GRANT")))
            {
                Ejecutar(baseDatos, lote);
            }
        }

        private static void Ejecutar(string bd, string sql)
        {
            using (var conexion = new SqlConnection(SERVIDOR + ";Initial Catalog=" + bd))
            using (var comando = new SqlCommand(sql, conexion))
            {
                conexion.Open();
                comando.ExecuteNonQuery();
            }
        }

        private static int Escalar(string sql)
        {
            using (var conexion = new SqlConnection(SERVIDOR + ";Initial Catalog=" + baseDatos))
            using (var comando = new SqlCommand(sql, conexion))
            {
                conexion.Open();
                return (int)comando.ExecuteScalar();
            }
        }
    }
}
