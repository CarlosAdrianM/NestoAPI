using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Infraestructure.Informes;
using NestoAPI.Models.Informes;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace NestoAPI.Tests.Infrastructure
{
    /// <summary>Carlos 02/12/26: el PDF de la cuenta de explotación por sedes (GET api/Informes/CuentaExplotacionSedes/Pdf).</summary>
    [TestClass]
    public class GeneradorPdfCuentaExplotacionSedesTests
    {
        private static FilaCuentaExplotacionSedesDTO Fila(string concepto, decimal? algete, decimal? reina, decimal? alcobendas, decimal? total) =>
            new FilaCuentaExplotacionSedesDTO
            {
                Concepto = concepto,
                EsTotal = ReglaFilaCuentaExplotacion.EsTotal(concepto),
                EsPorcentaje = ReglaFilaCuentaExplotacion.EsPorcentaje(concepto),
                Algete = algete,
                Reina = reina,
                Alcobendas = alcobendas,
                Total = total
            };

        /// <summary>Datos inventados, con los conceptos más largos del SQL.</summary>
        internal static CuentaExplotacionSedesDTO Informe(bool conAvisos = false, int filasDeMas = 0)
        {
            var informe = new CuentaExplotacionSedesDTO
            {
                FechaDesde = new DateTime(2026, 1, 1),
                FechaHasta = new DateTime(2026, 10, 31),
                SepararCursos = true,
                Sedes = new List<string> { "Algete", "Reina", "Alcobendas" },
                Filas = new List<FilaCuentaExplotacionSedesDTO>
                {
                    Fila("VENTA BRUTA", 2845120.33m, 412300.10m, 298455.72m, 3555876.15m),
                    Fila("VENTA NETA", 2610400.12m, 389012.55m, 280111.40m, 3279524.07m),
                    Fila("% s/ venta neta s/venta bruta", 0.9175m, 0.9435m, 0.9385m, 0.9223m),
                    Fila("MARGEN BRUTO", 1024560.00m, 171230.44m, 120540.18m, 1316330.62m),
                    Fila("% s/ ventas netas ajustadas", 0.3925m, 0.4402m, 0.4303m, 0.4014m),
                    Fila("Servicios de profesionales independientes", -45210.00m, 0m, -1200.50m, -46410.50m),
                    Fila("% margen neto s/ ventas netas ajustadas", -0.0123m, 0m, null, 0.0456m),
                    Fila("BENEFICIO(PERDIDA) EXPLOTACION", 182300.45m, -12450.80m, 8120.00m, 177969.65m),
                    Fila("I.A.E.", -1850.00m, -320.00m, -290.00m, -2460.00m),
                    Fila("BENEFICIO/(PERDIDA) d/i", 140210.12m, -15012.40m, 5340.11m, 130537.83m)
                },
                Cuadre = new CuadreCuentaExplotacionSedesDTO
                {
                    Cuadra = true,
                    ResultadoInforme = 130537.83m,
                    ResultadoContabilidad = 130537.83m,
                    Diferencia = 0m,
                    Texto = "CUADRA"
                }
            };
            for (int i = 0; i < filasDeMas; i++)
            {
                informe.Filas.Add(Fila($"Concepto de relleno número {i} con un texto bastante largo para que tenga que partirse en dos líneas dentro de la celda",
                    i * 1000.5m, -i * 10m, 0m, i * 990.5m));
            }
            if (conAvisos)
            {
                informe.Cuadre = new CuadreCuentaExplotacionSedesDTO
                {
                    Cuadra = false,
                    ResultadoInforme = 130537.83m,
                    ResultadoContabilidad = 131037.83m,
                    Diferencia = -500m,
                    Texto = "NO CUADRA: revisar cuentas sin clasificar"
                };
                informe.CuentasSinClasificar = new List<CuentaSinClasificarDTO>
                {
                    new CuentaSinClasificarDTO { Cuenta = "62900099", Nombre = "Otros servicios de prueba", Algete = -400m, Reina = -100m, Alcobendas = 0m, Total = -500m }
                };
                informe.CuentasRepetidas = new List<CuentaRepetidaDTO>
                {
                    new CuentaRepetidaDTO { Cuenta = "62800001", Nombre = "Electricidad", Veces = 2, Total = -9800m, Conceptos = "Electricidad + Gastos diversos" }
                };
                informe.Avisos = ServicioCuentaExplotacionSedes.Avisos(informe);
            }
            return informe;
        }

        private static async Task<byte[]> Bytes(CuentaExplotacionSedesDTO informe) =>
            await new GeneradorPdfCuentaExplotacionSedes().GenerarPdf(informe).ReadAsByteArrayAsync();

        private static void EsPdf(byte[] pdf)
        {
            Assert.IsTrue(pdf.Length > 1000, "El PDF debe tener contenido");
            Assert.AreEqual('%', (char)pdf[0]);
            Assert.AreEqual('P', (char)pdf[1]);
        }

        [TestMethod]
        public async Task GenerarPdf_DatosNormales_DevuelvePdfValido()
        {
            EsPdf(await Bytes(Informe()));
        }

        [TestMethod]
        public async Task GenerarPdf_ConAvisos_DevuelvePdfValido()
        {
            CuentaExplotacionSedesDTO informe = Informe(conAvisos: true);
            Assert.AreEqual(3, informe.Avisos.Count, "No cuadra, sin clasificar y repetida");

            EsPdf(await Bytes(informe));
        }

        [TestMethod]
        public async Task GenerarPdf_MuchasFilasYConceptosLargos_VariasPaginasSinFallar()
        {
            byte[] corto = await Bytes(Informe());
            byte[] largo = await Bytes(Informe(conAvisos: true, filasDeMas: 300));

            EsPdf(largo);
            Assert.IsTrue(largo.Length > corto.Length);
        }

        /// <summary>Carlos 03/12/26: «¿se podría meter en una sola página?». El SQL da 62 filas con los cursos separados.</summary>
        private static CuentaExplotacionSedesDTO InformeDeTamanoReal(bool conAvisos = false)
        {
            CuentaExplotacionSedesDTO informe = Informe(conAvisos);
            List<FilaCuentaExplotacionSedesDTO> molde = informe.Filas.ToList();
            while (informe.Filas.Count < 62)
            {
                FilaCuentaExplotacionSedesDTO otra = molde[informe.Filas.Count % molde.Count];
                informe.Filas.Add(Fila(otra.Concepto, otra.Algete, otra.Reina, otra.Alcobendas, otra.Total));
            }
            return informe;
        }

        private static int Paginas(CuentaExplotacionSedesDTO informe) =>
            QuestPDF.Fluent.GenerateExtensions.GenerateImages(GeneradorPdfCuentaExplotacionSedes.CrearDocumento(informe)).Count();

        [TestMethod]
        public void GenerarPdf_InformeDeTamanoReal_CabeEnUnaPagina()
        {
            Assert.AreEqual(1, Paginas(InformeDeTamanoReal()));
        }

        [TestMethod]
        public void GenerarPdf_TamanoRealConAvisos_ElInformeEnLaPrimeraYElDetalleAparte()
        {
            Assert.AreEqual(2, Paginas(InformeDeTamanoReal(conAvisos: true)));
        }

        [TestMethod]
        public void GenerarPdf_Desmesurado_FluyeEnVariasPaginas()
        {
            CuentaExplotacionSedesDTO informe = Informe(filasDeMas: 300);
            Assert.IsTrue(informe.Filas.Count > GeneradorPdfCuentaExplotacionSedes.MAXIMO_FILAS_EN_UNA_PAGINA);
            Assert.IsTrue(Paginas(informe) > 1);
        }

        [TestMethod]
        public async Task GenerarPdf_DatosVaciosONulos_NoFalla()
        {
            var informe = new CuentaExplotacionSedesDTO
            {
                Sedes = null,
                Filas = new List<FilaCuentaExplotacionSedesDTO> { null, new FilaCuentaExplotacionSedesDTO() },
                Avisos = null,
                CuentasSinClasificar = null,
                CuentasRepetidas = null,
                Cuadre = null
            };

            EsPdf(await Bytes(informe));
        }

        [TestMethod]
        public void FormatearValor_Importes_N2ConEuroYSigno_CerosDeDetalleEnBlanco()
        {
            FilaCuentaExplotacionSedesDTO detalle = Fila("Electricidad", 0, 0, 0, 0);
            FilaCuentaExplotacionSedesDTO total = Fila("MARGEN NETO", 0, 0, 0, 0);

            Assert.AreEqual("1.234.567,89 €", GeneradorPdfCuentaExplotacionSedes.FormatearValor(1234567.89m, detalle));
            Assert.AreEqual("-12.450,80 €", GeneradorPdfCuentaExplotacionSedes.FormatearValor(-12450.8m, detalle));
            Assert.AreEqual(string.Empty, GeneradorPdfCuentaExplotacionSedes.FormatearValor(0m, detalle), "Como el balance");
            Assert.AreEqual("0,00 €", GeneradorPdfCuentaExplotacionSedes.FormatearValor(0m, total));
            Assert.AreEqual(string.Empty, GeneradorPdfCuentaExplotacionSedes.FormatearValor(null, total), "Celda null, vacía");
        }

        [TestMethod]
        public void FormatearValor_Porcentajes_TantoPorUnoAUnDecimal()
        {
            FilaCuentaExplotacionSedesDTO porcentaje = Fila("% s/ ventas netas", null, null, null, null);
            Assert.IsTrue(porcentaje.EsPorcentaje);

            Assert.AreEqual("12,3 %", GeneradorPdfCuentaExplotacionSedes.FormatearValor(0.1234m, porcentaje));
            Assert.AreEqual("-1,2 %", GeneradorPdfCuentaExplotacionSedes.FormatearValor(-0.0123m, porcentaje));
            Assert.AreEqual("100,0 %", GeneradorPdfCuentaExplotacionSedes.FormatearValor(1m, porcentaje));
            Assert.AreEqual(string.Empty, GeneradorPdfCuentaExplotacionSedes.FormatearValor(null, porcentaje));
            Assert.AreEqual(string.Empty, GeneradorPdfCuentaExplotacionSedes.FormatearValor(0m, porcentaje), "Sede sin base");
        }

        [TestMethod]
        public void TextoCuadra_YPeriodo()
        {
            Assert.AreEqual("Cuadra con la contabilidad (resultado: 130.537,83 €).",
                GeneradorPdfCuentaExplotacionSedes.TextoCuadra(new CuadreCuentaExplotacionSedesDTO { Cuadra = true, ResultadoInforme = 130537.83m }));
            Assert.AreEqual("del 01/01/2026 al 31/10/2026",
                GeneradorPdfCuentaExplotacionSedes.Periodo(new DateTime(2026, 1, 1), new DateTime(2026, 10, 31)));
        }
    }
}
