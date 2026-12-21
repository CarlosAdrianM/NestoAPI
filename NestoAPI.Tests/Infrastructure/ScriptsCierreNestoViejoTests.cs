using Microsoft.VisualStudio.TestTools.UnitTesting;
using System.IO;
using System.Text.RegularExpressions;

namespace NestoAPI.Tests.Infrastructure
{
    /// <summary>
    /// Pedido 933660 y factura CV2600877 (21/12/26): los cierres de Nesto viejo van en scripts de la BD que lanza Carlos. Se probaron en
    /// LocalDB; aquí se vigila sobre el FUENTE que no se pierdan las decisiones que los hacen seguros (empiezan en Sombra, solo bloquean a
    /// Nesto viejo, el disparador de LinPedidoVta sale al instante si no se mueve la línea y mira LO MISMO que el de los borrados).
    /// </summary>
    [TestClass]
    public class ScriptsCierreNestoViejoTests
    {
        private const string MOVER = "Pedido933660_LinPedidoVta_MoverLineasConCobro.sql";
        private const string BORRAR = "Novedad1658_LinPedidoVta_BorradoLineas.sql";
        private const string FACTURA = "FacturaCV2600877_CabFacturaVta_SinNombreFiscalNestoViejo.sql";

        [TestMethod]
        public void MoverLineas_EmpiezaEnSombraConSuPropiaClave()
        {
            string sql = Leer(MOVER);

            StringAssert.Contains(sql, "VALUES ('1', 'NestoViejo_MoverLineasConCobro_Modo', '(defecto)', 'Sombra'");
            StringAssert.Contains(sql, "dbo.fnNestoViejoModo('MoverLineasConCobro')");
            StringAssert.Contains(sql, "dbo.fnNestoViejoPermitido('MoverLineasConCobro')");
        }

        [TestMethod]
        public void MoverLineas_SaleAlInstanteSiNoCambiaElPedido()
        {
            string disparador = Disparador(Leer(MOVER), "trgLinPedidoVtaMovidas");

            StringAssert.Contains(disparador, "AFTER UPDATE");
            int salida = disparador.IndexOf("IF NOT UPDATE([Número]) AND NOT UPDATE(Empresa) RETURN;");
            Assert.IsTrue(salida > 0, "sale si la sentencia no toca Empresa ni Número");
            Assert.IsTrue(salida < disparador.IndexOf("DECLARE"), "antes de declarar ni leer nada");
            StringAssert.Contains(disparador, "WHERE d.Empresa <> i.Empresa OR d.Número <> i.Número");
        }

        [TestMethod]
        public void MoverLineas_SoloBloqueaANestoViejoYConLasMismasCondicionesQueLosBorrados()
        {
            string mover = Disparador(Leer(MOVER), "trgLinPedidoVtaMovidas");
            string borrar = Disparador(Leer(BORRAR), "trgLinPedidoVtaBorradas");

            StringAssert.Contains(mover, "IF @esNestoViejo = 1 AND @nivel = 1");
            StringAssert.Contains(mover, "SET @resultado = 'FueraDeAlcance';");
            // Las condiciones de «con cobro»: prepago sin factura o enlace Autorizado, como en los borrados
            StringAssert.Contains(borrar, "pp.Factura IS NULL");
            StringAssert.Contains(mover, "pp.Factura IS NULL");
            StringAssert.Contains(borrar, "t.Estado = 'Autorizado'");
            StringAssert.Contains(mover, "t.Estado = 'Autorizado'");
            StringAssert.Contains(mover, "SET XACT_ABORT OFF;");
        }

        [TestMethod]
        public void FacturaSinNombre_SoloNestoViejoYEmpiezaEnSombra()
        {
            string sql = Leer(FACTURA);
            string disparador = Disparador(sql, "trgCabFacturaVtaSinNombreFiscalNestoViejo");

            StringAssert.Contains(sql, "VALUES ('1', 'NestoViejo_FacturaSinNombreFiscal_Modo', '(defecto)', 'Sombra'");
            Assert.IsTrue(Regex.IsMatch(disparador, @"AS\s+BEGIN\s+--[^\n]*\n\s+IF dbo\.fnEsNestoViejo\(\) = 0 RETURN;"),
                "lo primero: fuera de Nesto viejo no hace nada");
            // Los clientes de facturas simplificadas no necesitan nombre (los mismos que Constantes.ClientesEspeciales)
            foreach (string cliente in NestoAPI.Models.Constantes.ClientesEspeciales.ClientesFacturaSimplificada)
            {
                StringAssert.Contains(disparador, "'" + cliente + "'");
            }
        }

        private static string Disparador(string sql, string nombre)
        {
            int inicio = sql.IndexOf("CREATE OR ALTER TRIGGER dbo." + nombre);
            Assert.IsTrue(inicio >= 0, $"No está el disparador {nombre}");
            int fin = sql.IndexOf("\nGO", inicio);
            return sql.Substring(inicio, fin - inicio).Replace("\r\n", "\n");
        }

        private static string Leer(string script)
        {
            string carpeta = System.AppDomain.CurrentDomain.BaseDirectory;
            while (!string.IsNullOrEmpty(carpeta))
            {
                string candidato = Path.Combine(carpeta, "Scripts", script);
                if (File.Exists(candidato))
                {
                    return File.ReadAllText(candidato);
                }
                carpeta = Path.GetDirectoryName(carpeta);
            }
            Assert.Inconclusive($"No se encuentra Scripts\\{script} desde la carpeta de los tests");
            return null;
        }
    }
}
