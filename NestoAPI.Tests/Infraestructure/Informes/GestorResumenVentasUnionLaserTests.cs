using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Infraestructure.Informes;
using NestoAPI.Models.Informes;
using System;
using System.Collections.Generic;
using System.Data.SqlClient;
using System.Linq;

namespace NestoAPI.Tests.Infraestructure.Informes
{
    /// <summary>
    /// Sugerencia 1533 (01/12/26): «Resumen de ventas» con Unión Láser aparte. La parte de UL se resta del oficial, así que
    /// (sin UL) + (UL) = oficial por construcción.
    /// </summary>
    [TestClass]
    public class GestorResumenVentasUnionLaserTests
    {
        private static ResumenVentasDTO Oficial(string vendedor, string grupo, decimal actual, decimal anterior) => new ResumenVentasDTO
        {
            Vendedor = vendedor, Grupo = grupo, NombreVendedor = "Nombre " + vendedor.Trim(),
            VtaNV = actual, VtaCV = anterior, VtaTotal = actual - anterior
        };

        private static VentaUnionLaserDTO Ul(string vendedor, string grupo, bool anterior, decimal venta) =>
            new VentaUnionLaserDTO { Vendedor = vendedor, Grupo = grupo, Anterior = anterior, Venta = venta };

        [TestMethod]
        public void Separar_SinUlMasUl_EsElOficialEnCadaFilaYColumna()
        {
            var oficial = new List<ResumenVentasDTO>
            {
                Oficial("AM ", "FAC", 10000.55m, 8000.10m),
                Oficial("JG ", "FAC", 3000m, 5000m),
                Oficial("AM ", "ALB", 1200m, 0m)
            };
            var ul = new List<VentaUnionLaserDTO>
            {
                Ul("AM", "FAC", false, 4000.25m), Ul("AM", "FAC", true, 2500m),
                Ul("JG", "FAC", true, 1000m),
                Ul("AM", "ALB", false, 200m)
            };

            List<ResumenVentasUnionLaserDTO> filas = GestorResumenVentasUnionLaser.Separar(oficial, ul);

            Assert.AreEqual(3, filas.Count);
            for (int i = 0; i < oficial.Count; i++)
            {
                ResumenVentasComparativaDTO o = GeneradorPdfResumenVentas.Comparar(oficial[i]);
                Assert.AreEqual(o.AnnoActual, filas[i].AnnoActual + filas[i].UnionLaserActual);
                Assert.AreEqual(o.AnnoAnterior, filas[i].AnnoAnterior + filas[i].UnionLaserAnterior);
                Assert.AreEqual(o.DiferenciaEuros, filas[i].DiferenciaEuros + filas[i].UnionLaserDiferencia);
                // Las columnas oficiales viajan sin tocar.
                Assert.AreEqual(oficial[i].VtaNV, filas[i].VtaNV);
                Assert.AreEqual(oficial[i].VtaCV, filas[i].VtaCV);
                Assert.AreEqual(oficial[i].VtaTotal, filas[i].VtaTotal);
            }
            Assert.AreEqual(6000.30m, filas[0].AnnoActual);
            Assert.AreEqual(5500.10m, filas[0].AnnoAnterior);
            Assert.AreEqual(1500.25m, filas[0].UnionLaserDiferencia);
            Assert.AreEqual(6000.30m / 5500.10m - 1m, filas[0].DiferenciaPorcentaje);
            Assert.AreEqual(oficial.Sum(f => f.VtaTotal), filas.Sum(f => f.DiferenciaEuros + f.UnionLaserDiferencia));
        }

        [TestMethod]
        public void Separar_VendedorQueSoloTieneUnionLaser_SinUlQuedaACeroYElPorcentajeEnCero()
        {
            var filas = GestorResumenVentasUnionLaser.Separar(
                new[] { Oficial("UL", "FAC", 9000m, 7000m) },
                new[] { Ul("UL", "FAC", false, 9000m), Ul("UL", "FAC", true, 7000m) });

            Assert.AreEqual(0m, filas[0].AnnoActual);
            Assert.AreEqual(0m, filas[0].AnnoAnterior);
            Assert.AreEqual(0m, filas[0].DiferenciaEuros);
            Assert.AreEqual(0m, filas[0].DiferenciaPorcentaje, "Sin nada que comparar, 0 % como hoy el informe");
            Assert.AreEqual(2000m, filas[0].UnionLaserDiferencia);
        }

        [TestMethod]
        public void Separar_VendedorSinUnionLaser_QuedaIgualQueElOficial()
        {
            ResumenVentasDTO o = Oficial("JG", "FAC", 1100m, 1000m);

            var fila = GestorResumenVentasUnionLaser.Separar(new[] { o }, new VentaUnionLaserDTO[0]).Single();
            ResumenVentasComparativaDTO c = GeneradorPdfResumenVentas.Comparar(o);

            Assert.AreEqual(c.AnnoActual, fila.AnnoActual);
            Assert.AreEqual(c.AnnoAnterior, fila.AnnoAnterior);
            Assert.AreEqual(c.DiferenciaEuros, fila.DiferenciaEuros);
            Assert.AreEqual(c.DiferenciaPorcentaje, fila.DiferenciaPorcentaje);
            Assert.AreEqual(0m, fila.UnionLaserActual);
            Assert.AreEqual(0m, fila.UnionLaserAnterior);
            Assert.AreEqual(0m, fila.UnionLaserDiferencia);
        }

        [TestMethod]
        public void Separar_AnnoAnteriorSinVentas_PorcentajeComoElOficial()
        {
            var filas = GestorResumenVentasUnionLaser.Separar(
                new[] { Oficial("AM", "FAC", 500m, 300m), Oficial("JG", "FAC", -50m, 0m) },
                new[] { Ul("AM", "FAC", true, 300m) });

            Assert.AreEqual(0m, filas[0].AnnoAnterior);
            Assert.AreEqual(1m, filas[0].DiferenciaPorcentaje, "+100 % si hay ventas este año y ninguna el anterior");
            Assert.AreEqual(-1m, filas[1].DiferenciaPorcentaje, "-100 % si son negativas");
        }

        [TestMethod]
        public void Separar_UnionLaserDeUnaFilaQueNoEstaEnElOficial_SeDescartaParaQueCuadre()
        {
            // El procedimiento no crea la fila del año anterior de FAC si el vendedor ya tiene otra (p. ej. solo ALB este año).
            var filas = GestorResumenVentasUnionLaser.Separar(
                new[] { Oficial("AM", "ALB", 100m, 0m) },
                new[] { Ul("AM", "FAC", true, 700m) });

            Assert.AreEqual(1, filas.Count);
            Assert.AreEqual(100m, filas[0].AnnoActual);
            Assert.AreEqual(0m, filas[0].UnionLaserAnterior);
        }

        [TestMethod]
        public void Separar_CasaElVendedorRellenoDeEspaciosYSinDistinguirMayusculas()
        {
            var filas = GestorResumenVentasUnionLaser.Separar(
                new[] { Oficial("am ", "FAC ", 100m, 0m) },
                new[] { Ul("AM", "FAC", false, 40m) });

            Assert.AreEqual(60m, filas[0].AnnoActual);
            Assert.AreEqual(40m, filas[0].UnionLaserActual);
        }

        [TestMethod]
        public void Separar_ListasNulas_DevuelveVacia()
        {
            Assert.AreEqual(0, GestorResumenVentasUnionLaser.Separar(null, null).Count);
        }

        [TestMethod]
        public void Periodos_DiaCompletoYElAnnoAnteriorComoElProcedimiento()
        {
            var p = GestorResumenVentasUnionLaser.Periodos(new DateTime(2024, 2, 1, 10, 30, 0), new DateTime(2024, 2, 29, 8, 0, 0));

            Assert.AreEqual(new DateTime(2024, 2, 1), p.Desde);
            Assert.AreEqual(new DateTime(2024, 2, 29, 23, 59, 59), p.Hasta);
            Assert.AreEqual(new DateTime(2023, 2, 1), p.DesdeAnterior);
            Assert.AreEqual(new DateTime(2023, 2, 28, 23, 59, 59), p.HastaAnterior, "DATEADD(yy, -1) de un 29/02 da 28/02");
        }

        [TestMethod]
        public void Parametros_LlevanLasCuatroFechasYSoloFacturas()
        {
            object[] parametros = GestorResumenVentasUnionLaser.Parametros(new DateTime(2026, 11, 1), new DateTime(2026, 11, 30), true);
            var porNombre = parametros.Cast<SqlParameter>().ToDictionary(p => p.ParameterName, p => p.Value);

            Assert.AreEqual(new DateTime(2026, 11, 1), porNombre["@Desde"]);
            Assert.AreEqual(new DateTime(2026, 11, 30, 23, 59, 59), porNombre["@Hasta"]);
            Assert.AreEqual(new DateTime(2025, 11, 1), porNombre["@DesdeAnterior"]);
            Assert.AreEqual(new DateTime(2025, 11, 30, 23, 59, 59), porNombre["@HastaAnterior"]);
            Assert.AreEqual(true, porNombre["@SoloFacturas"]);
            foreach (string nombre in porNombre.Keys)
            {
                StringAssert.Contains(GestorResumenVentasUnionLaser.SQL_UNION_LASER, nombre);
            }
        }

        [TestMethod]
        public void Sql_UsaElCriterioDeLasComisionesYNoElRenting()
        {
            string sql = GestorResumenVentasUnionLaser.SQL_UNION_LASER;
            StringAssert.Contains(sql, "vstLinPedidoVtaComisiones");
            StringAssert.Contains(sql, "N'unionlaser'");
            StringAssert.Contains(sql, "N'otros aparatos'");
            Assert.IsFalse(sql.Contains("Renting"), "Sin el renting al 75 % de las comisiones");
        }

        [TestMethod]
        public void GenerarPdfUnionLaserAparte_DevuelvePdfValido()
        {
            var filas = GestorResumenVentasUnionLaser.Separar(
                new[] { Oficial("AM", "FAC", 1000m, 900m), Oficial("AM", "ALB", 100m, 0m) },
                new[] { Ul("AM", "FAC", false, 300m) });

            byte[] bytes = new GeneradorPdfResumenVentas()
                .GenerarPdfUnionLaserAparte(filas, new DateTime(2026, 11, 1), new DateTime(2026, 11, 30), false)
                .ReadAsByteArrayAsync().Result;

            Assert.IsTrue(bytes.Length > 4);
            Assert.AreEqual("%PDF", System.Text.Encoding.ASCII.GetString(bytes, 0, 4));
        }
    }
}
