using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Infraestructure.Informes;
using NestoAPI.Models.Informes;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace NestoAPI.Tests.Infraestructure.Informes
{
    /// <summary>Carlos 02/12/26: la cuenta de explotación por sedes en la API (el SQL es la fuente de verdad; aquí, sin BD).</summary>
    [TestClass]
    public class CuentaExplotacionSedesTests
    {
        // ---- La regla de cada fila

        [DataTestMethod]
        [DataRow("VENTA BRUTA", true)]
        [DataRow("MARGEN DE CONTRIBUCION", true)]
        [DataRow("RESULTADO CURSOS SUBVENCIONADOS", true)]
        [DataRow("BENEFICIO(PERDIDA) EXPLOTACION", true)]
        [DataRow("BENEFICIO/(PERDIDA) a/i", true)]
        [DataRow("BENEFICIO/(PERDIDA) d/i", true)]
        [DataRow("GASTOS FIJOS   ", true)]
        [DataRow("I.A.E.", false)]
        [DataRow("I.B.I. y tasas municipales", false)]
        [DataRow("% s/ ventas netas", false)]
        [DataRow("% margen neto s/ ventas netas ajustadas", false)]
        [DataRow("Umbral de rentabilidad (Ventas)", false)]
        [DataRow("Tpte. personal mensual", false)]
        [DataRow("Gratificacion Tienda/Alm/Rep.", false)]
        [DataRow("", false)]
        [DataRow(null, false)]
        public void EsTotal_PorElTexto(string concepto, bool esperado)
        {
            Assert.AreEqual(esperado, ReglaFilaCuentaExplotacion.EsTotal(concepto));
        }

        [DataTestMethod]
        [DataRow("% s/ venta neta s/venta bruta", true)]
        [DataRow("% margen neto s/ ventas netas ajustadas", true)]
        [DataRow("VENTA NETA", false)]
        [DataRow("Umbral de rentabilidad (Ventas)", false)]
        [DataRow(null, false)]
        public void EsPorcentaje_EmpiezaPorTantoPorCiento(string concepto, bool esperado)
        {
            Assert.AreEqual(esperado, ReglaFilaCuentaExplotacion.EsPorcentaje(concepto));
        }

        // ---- El preparador del SQL

        private const string SQL_MANUAL =
            "/* cabecera */\r\nSET NOCOUNT ON\r\n\r\n-- <parametros-manuales>\r\nDECLARE @FechaDesde datetime, @FechaHasta datetime, @SepararCursos bit, " +
            "@CuentaSubvencionCursos varchar(10)\r\nSET @FechaDesde = '01/1/26'\r\n-- </parametros-manuales>\r\nSET @FechaDesde = CAST(@FechaDesde AS date)\r\n" +
            "SELECT 'GOLONDRINA' AS Good\r\n";

        [TestMethod]
        public void Preparar_QuitaElBloqueManualYDejaElRestoIgual()
        {
            string preparado = CuentaExplotacionSedesSql.Preparar(SQL_MANUAL);

            Assert.AreEqual("/* cabecera */\r\nSET NOCOUNT ON\r\n\r\nSET @FechaDesde = CAST(@FechaDesde AS date)\r\nSELECT 'GOLONDRINA' AS Good\r\n", preparado);
        }

        [TestMethod]
        public void Preparar_ConSaltosDeLineaUnix()
        {
            string preparado = CuentaExplotacionSedesSql.Preparar(SQL_MANUAL.Replace("\r\n", "\n"));

            Assert.AreEqual("/* cabecera */\nSET NOCOUNT ON\n\nSET @FechaDesde = CAST(@FechaDesde AS date)\nSELECT 'GOLONDRINA' AS Good\n", preparado);
        }

        [TestMethod]
        public void Preparar_SinMarcas_Falla()
        {
            _ = Assert.ThrowsException<InvalidOperationException>(() => CuentaExplotacionSedesSql.Preparar("SELECT 1"));
        }

        [TestMethod]
        public void Preparar_MarcasAlReves_Falla()
        {
            _ = Assert.ThrowsException<InvalidOperationException>(() =>
                CuentaExplotacionSedesSql.Preparar("-- </parametros-manuales>\nSELECT 1\n-- <parametros-manuales>\n"));
        }

        [TestMethod]
        public void Preparar_ConGo_Falla()
        {
            _ = Assert.ThrowsException<InvalidOperationException>(() =>
                CuentaExplotacionSedesSql.Preparar(SQL_MANUAL + "GO\r\nSELECT 2\r\n"));
        }

        [TestMethod]
        public void Preparar_DeclareDeUnParametroFueraDelBloque_Falla()
        {
            _ = Assert.ThrowsException<InvalidOperationException>(() =>
                CuentaExplotacionSedesSql.Preparar(SQL_MANUAL + "DECLARE @SepararCursos bit\r\n"));
        }

        [TestMethod]
        public void Recurso_ExisteYTieneLasCuatroRejillasEnUnLote()
        {
            string texto = CuentaExplotacionSedesSql.TextoRecurso();
            string lote = CuentaExplotacionSedesSql.Lote();

            StringAssert.Contains(texto, CuentaExplotacionSedesSql.MARCA_INICIO);
            StringAssert.Contains(texto, "Nº Cuenta");   // la codificación se lee bien
            foreach (string rejilla in new[] { "REJILLA 1", "REJILLA 2", "REJILLA 3", "REJILLA 4" })
            {
                StringAssert.Contains(lote, rejilla);
            }
            StringAssert.Contains(lote, "CREATE TABLE #Regla");
            StringAssert.Contains(lote, "SET NOCOUNT ON");
            Assert.IsFalse(lote.Contains(CuentaExplotacionSedesSql.MARCA_INICIO));
            Assert.IsFalse(lote.Contains("'31/10/26'"));
            foreach (string parametro in CuentaExplotacionSedesSql.PARAMETROS)
            {
                StringAssert.Contains(lote, parametro);   // se usan: los pone la API
            }
            // Lo que queda es el fichero entero menos el bloque, carácter a carácter.
            int i = texto.IndexOf(CuentaExplotacionSedesSql.MARCA_INICIO, StringComparison.Ordinal);
            Assert.IsTrue(lote.StartsWith(texto.Substring(0, i), StringComparison.Ordinal));
            int f = texto.IndexOf(CuentaExplotacionSedesSql.MARCA_FIN, StringComparison.Ordinal);
            string resto = texto.Substring(texto.IndexOf('\n', f) + 1);
            Assert.IsTrue(lote.EndsWith(resto, StringComparison.Ordinal));
            Assert.AreEqual(i + resto.Length, lote.Length);
        }

        // ---- El mapeo de las cuatro rejillas

        internal static RejillaLeida Rejilla(string[] columnas, params object[][] filas) =>
            new RejillaLeida { Columnas = columnas.ToList(), Filas = filas.ToList() };

        internal static List<RejillaLeida> Rejillas(bool cuadra = true, bool sinClasificar = false, bool repetidas = false) => new List<RejillaLeida>
        {
            Rejilla(new[] { "Concepto", "Algete", "Reina", "Alcobendas", "Total" },
                new object[] { "VENTA BRUTA                              ", 1000m, 200m, 100m, 1300m },
                new object[] { "% s/ ventas netas                        ", 0.25m, 0.3m, 0.2m, 0.26m },
                new object[] { "Aprovisionamientos                       ", -10m, 0m, 0m, -10m },
                new object[] { "BENEFICIO/(PERDIDA) d/i                  ", 50m, -5m, 5m, 50m }),
            Rejilla(new[] { "Resultado contabilidad (6 y 7)", "BENEFICIO d/i del informe", "Diferencia", "Estado" },
                cuadra ? new object[] { 50m, 50m, 0m, "CUADRA" } : new object[] { 40m, 50m, 10m, "NO CUADRA: mirar las dos rejillas siguientes" }),
            sinClasificar
                ? Rejilla(new[] { "Cuenta", "Nombre", "Algete", "Reina", "Alcobendas", "Total", "Problema" },
                    new object[] { "62999999", "Gastos raros", 7.5m, 0m, 2.5m, 10m, "SIN CLASIFICAR" },
                    new object[] { "77999999", null, 1m, 0m, 0m, 1m, "SIN CLASIFICAR" })
                : Rejilla(new[] { "Cuenta", "Nombre", "Algete", "Reina", "Alcobendas", "Total", "Problema" }),
            repetidas
                ? Rejilla(new[] { "Cuenta", "Nombre", "Veces", "Total", "Conceptos" },
                    new object[] { "62100020", "Luz", 2, 300m, "Electricidad + Otros arrendamientos y canones" })
                : Rejilla(new[] { "Cuenta", "Nombre", "Veces", "Total", "Conceptos" })
        };

        [TestMethod]
        public void Construir_MapeaLasCuatroRejillas()
        {
            CuentaExplotacionSedesDTO r = ServicioCuentaExplotacionSedes.Construir(Rejillas(false, true, true),
                new DateTime(2026, 1, 1), new DateTime(2026, 10, 31), true);

            CollectionAssert.AreEqual(new[] { "Algete", "Reina", "Alcobendas" }, r.Sedes);
            Assert.AreEqual(4, r.Filas.Count);
            FilaCuentaExplotacionSedesDTO venta = r.Filas[0];
            Assert.AreEqual(1, venta.Orden);
            Assert.AreEqual("VENTA BRUTA", venta.Concepto);
            Assert.IsTrue(venta.EsTotal);
            Assert.IsFalse(venta.EsPorcentaje);
            Assert.AreEqual(1000m, venta.Algete);
            Assert.AreEqual(200m, venta.Reina);
            Assert.AreEqual(100m, venta.Alcobendas);
            Assert.AreEqual(1300m, venta.Total);
            Assert.IsTrue(r.Filas[1].EsPorcentaje);
            Assert.IsFalse(r.Filas[1].EsTotal);
            Assert.IsFalse(r.Filas[2].EsTotal);
            Assert.IsTrue(r.Filas[3].EsTotal);
            Assert.AreEqual(4, r.Filas[3].Orden);

            Assert.IsFalse(r.Cuadre.Cuadra);
            Assert.AreEqual(40m, r.Cuadre.ResultadoContabilidad);
            Assert.AreEqual(50m, r.Cuadre.ResultadoInforme);
            Assert.AreEqual(10m, r.Cuadre.Diferencia);
            StringAssert.StartsWith(r.Cuadre.Texto, "NO CUADRA");

            Assert.AreEqual(2, r.CuentasSinClasificar.Count);
            Assert.AreEqual("62999999", r.CuentasSinClasificar[0].Cuenta);
            Assert.AreEqual("Gastos raros", r.CuentasSinClasificar[0].Nombre);
            Assert.AreEqual(7.5m, r.CuentasSinClasificar[0].Algete);
            Assert.AreEqual(2.5m, r.CuentasSinClasificar[0].Alcobendas);
            Assert.AreEqual(10m, r.CuentasSinClasificar[0].Total);
            Assert.IsNull(r.CuentasSinClasificar[1].Nombre);

            Assert.AreEqual(1, r.CuentasRepetidas.Count);
            Assert.AreEqual(2, r.CuentasRepetidas[0].Veces);
            Assert.AreEqual(300m, r.CuentasRepetidas[0].Total);
            Assert.AreEqual("Electricidad + Otros arrendamientos y canones", r.CuentasRepetidas[0].Conceptos);

            Assert.AreEqual(3, r.Avisos.Count);
            Assert.AreEqual("El informe NO cuadra con la contabilidad: diferencia de 10,00 €.", r.Avisos[0]);
            Assert.AreEqual("Hay 2 cuentas con saldo sin clasificar: 62999999 Gastos raros (10,00 €), 77999999 (1,00 €). " +
                "Pida a Informática que las añada a la cuenta de explotación.", r.Avisos[1]);
            Assert.AreEqual("Hay 1 cuenta que entra en más de un concepto y cuenta dos veces: 62100020 (Electricidad + Otros arrendamientos y canones). " +
                "Pida a Informática que la corrija.", r.Avisos[2]);
        }

        [TestMethod]
        public void Construir_CuadraYSinCuentas_SinAvisos()
        {
            CuentaExplotacionSedesDTO r = ServicioCuentaExplotacionSedes.Construir(Rejillas(), new DateTime(2026, 1, 1), new DateTime(2026, 10, 31), false);

            Assert.IsTrue(r.Cuadre.Cuadra);
            Assert.IsFalse(r.SepararCursos);
            Assert.AreEqual(0, r.Avisos.Count);
        }

        [TestMethod]
        public void Construir_SinLasCuatroRejillas_Falla()
        {
            _ = Assert.ThrowsException<InvalidOperationException>(() =>
                ServicioCuentaExplotacionSedes.Construir(Rejillas().Take(3).ToList(), DateTime.Today, DateTime.Today, true));
        }

        [TestMethod]
        public void Construir_ColumnaQueNoEsta_FallaDiciendoCual()
        {
            List<RejillaLeida> rejillas = Rejillas();
            rejillas[0].Columnas[4] = "Totales";

            var ex = Assert.ThrowsException<InvalidOperationException>(() =>
                ServicioCuentaExplotacionSedes.Construir(rejillas, DateTime.Today, DateTime.Today, true));
            StringAssert.Contains(ex.Message, "«Total»");
        }

        [TestMethod]
        public void Avisos_MasDeDiezCuentas_DiceCuantasMas()
        {
            var informe = new CuentaExplotacionSedesDTO
            {
                Cuadre = new CuadreCuentaExplotacionSedesDTO { Cuadra = true },
                CuentasSinClasificar = Enumerable.Range(1, 12).Select(n => new CuentaSinClasificarDTO { Cuenta = $"6000{n:00}", Total = 1 }).ToList()
            };

            string aviso = ServicioCuentaExplotacionSedes.Avisos(informe).Single();

            StringAssert.StartsWith(aviso, "Hay 12 cuentas con saldo sin clasificar: 600001 (1,00 €),");
            StringAssert.Contains(aviso, "600010 (1,00 €) y 2 más.");
        }

        [TestMethod]
        public async Task Leer_PasaLasFechasSinHoraYLaCuentaDeLaSubvencion()
        {
            ILectorCuentaExplotacionSedes lector = A.Fake<ILectorCuentaExplotacionSedes>();
            A.CallTo(() => lector.Leer(A<DateTime>._, A<DateTime>._, A<bool>._, A<string>._)).Returns(Rejillas());

            CuentaExplotacionSedesDTO r = await new ServicioCuentaExplotacionSedes(lector)
                .Leer(new DateTime(2026, 1, 1, 10, 0, 0), new DateTime(2026, 10, 31, 18, 0, 0), true);

            A.CallTo(() => lector.Leer(new DateTime(2026, 1, 1), new DateTime(2026, 10, 31), true, "74000005")).MustHaveHappenedOnceExactly();
            Assert.AreEqual(new DateTime(2026, 10, 31), r.FechaHasta);
            Assert.IsTrue(r.MilisegundosConsulta >= 0);
        }

        // ---- Validación de las fechas

        [TestMethod]
        public void Validar()
        {
            Assert.IsNull(ServicioCuentaExplotacionSedes.Validar(new DateTime(2026, 1, 1), new DateTime(2026, 10, 31)));
            Assert.IsNull(ServicioCuentaExplotacionSedes.Validar(new DateTime(2026, 1, 1), new DateTime(2026, 1, 1)));
            Assert.IsNull(ServicioCuentaExplotacionSedes.Validar(new DateTime(2024, 1, 1), new DateTime(2027, 1, 1)));
            Assert.IsNotNull(ServicioCuentaExplotacionSedes.Validar(null, new DateTime(2026, 1, 1)));
            Assert.IsNotNull(ServicioCuentaExplotacionSedes.Validar(new DateTime(2026, 1, 1), null));
            Assert.IsNotNull(ServicioCuentaExplotacionSedes.Validar(new DateTime(2026, 2, 1), new DateTime(2026, 1, 31)));
            Assert.IsNotNull(ServicioCuentaExplotacionSedes.Validar(new DateTime(2024, 1, 1), new DateTime(2027, 1, 2)));
        }
    }
}
