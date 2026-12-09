using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Infraestructure.Calidad.ResumenSemanal;
using NestoAPI.Infraestructure.Calidad.Tablero;
using NestoAPI.Infraestructure.Productos;
using System;
using System.Collections.Generic;
using System.Data;
using System.Globalization;
using System.Linq;

namespace NestoAPI.Tests.Infrastructure.Calidad
{
    /// <summary>NestoAPI#914, tablero: los KPI de códigos de barras por usuario de Ariadna (Carlos 09/12/26).</summary>
    [TestClass]
    public class KpisCodigosBarrasTests
    {
        private static readonly DateTime LUNES = new DateTime(2026, 12, 14);
        private static readonly PeriodoKpi SEMANA = new PeriodoKpi(LUNES);

        /// <summary>Un EAN-13 válido de fabricante a partir de sus 12 primeras cifras.</summary>
        private static string Ean(string doce) => doce + ValidadorGtin.DigitoControl(doce).ToString(CultureInfo.InvariantCulture);

        private static CodigoBarrasAnadidoKpi Codigo(string usuario, string codigo, bool activo = true, DateTime? fecha = null, int id = 0) =>
            new CodigoBarrasAnadidoKpi { Id = id, Producto = "17404", Codigo = codigo, Usuario = usuario, Activo = activo, Fecha = fecha ?? LUNES.AddDays(1) };

        private static ValorKpi De(List<ValorKpi> valores, TipoDuenoKpi tipo, string dueno) =>
            valores.Single(v => v.TipoDueno == tipo && v.Dueno == dueno);

        [DataTestMethod]
        [DataRow("NUEVAVISION\\Andre", "ANDRE")]
        [DataRow("DOMINIO\\pedro ", "PEDRO")]
        [DataRow("Santiago", "SANTIAGO")]
        [DataRow("NestoAPI#605", null)]
        [DataRow("sa", null)]
        [DataRow("NUEVAVISION\\RDS2016$", null)]
        [DataRow("Sync stocks nocturno", null)]
        [DataRow("", null)]
        [DataRow(null, null)]
        public void Persona_SinDominioEnMayusculasYSinLosDelSistema(string usuario, string persona)
        {
            Assert.AreEqual(persona, ReglaCodigosBarrasKpi.Persona(usuario));
        }

        [TestMethod]
        public void Estado_BajaInvalidoYBajasDeAntesDelCorte()
        {
            Assert.AreEqual(EstadoCodigoBarrasKpi.Bueno, ReglaCodigosBarrasKpi.Estado(Codigo("A", Ean("843701750333"))));
            Assert.AreEqual(EstadoCodigoBarrasKpi.DadoDeBaja, ReglaCodigosBarrasKpi.Estado(Codigo("A", Ean("843701750333"), activo: false)));
            Assert.AreEqual(EstadoCodigoBarrasKpi.NoValido, ReglaCodigosBarrasKpi.Estado(Codigo("A", "8437017503331")), "Dígito de control mal");
            Assert.AreEqual(EstadoCodigoBarrasKpi.NoValido, ReglaCodigosBarrasKpi.Estado(Codigo("A", "12345")), "Longitud imposible");
            // Antes del 09/12/26 la baja pisaba el usuario: no se sabe quién lo añadió
            Assert.AreEqual(EstadoCodigoBarrasKpi.SinSaberQuien,
                ReglaCodigosBarrasKpi.Estado(Codigo("A", Ean("843701750333"), activo: false, fecha: new DateTime(2026, 12, 1))));
            Assert.AreEqual(EstadoCodigoBarrasKpi.Bueno,
                ReglaCodigosBarrasKpi.Estado(Codigo("A", Ean("843701750333"), fecha: new DateTime(2026, 12, 1))), "Activo de antes, sin problema");
        }

        [TestMethod]
        public void Anadidos_FabricanteEInternosPorSeparado_SoloActivosYValidos()
        {
            var fuentes = new FuentesKpiFalsas
            {
                Codigos = new List<CodigoBarrasAnadidoKpi>
                {
                    Codigo("NUEVAVISION\\Andre", Ean("843701750333")),
                    Codigo("NUEVAVISION\\andre", Ean("843701750334")),
                    Codigo("NUEVAVISION\\Andre", CodigoBarrasInterno.DeReferencia("17404")),
                    Codigo("NUEVAVISION\\Andre", Ean("843701750335"), activo: false),   // dado de baja: no cuenta
                    Codigo("NUEVAVISION\\Andre", "8437017503331"),                       // no válido: no cuenta
                    Codigo("NUEVAVISION\\Pedro", CodigoBarrasInterno.DeReferencia("17405")),
                    Codigo("NestoAPI#605", Ean("843701750336")),                         // del sistema: para nadie
                    Codigo("NUEVAVISION\\Pedro", Ean("843701750337"), fecha: LUNES.AddDays(7)) // la semana siguiente
                }
            };

            List<ValorKpi> fabricante = new KpiCodigosBarrasFabricante().Calcular(SEMANA, fuentes);
            List<ValorKpi> internos = new KpiCodigosBarrasInternos().Calcular(SEMANA, fuentes);

            Assert.AreEqual(2m, De(fabricante, TipoDuenoKpi.Preparador, "ANDRE").Valor);
            Assert.AreEqual(0m, De(fabricante, TipoDuenoKpi.Preparador, "PEDRO").Valor);
            Assert.AreEqual(2m, De(fabricante, TipoDuenoKpi.Empresa, "1").Valor, "La empresa, sin los del sistema");
            Assert.AreEqual(1m, De(internos, TipoDuenoKpi.Preparador, "ANDRE").Valor);
            Assert.AreEqual(1m, De(internos, TipoDuenoKpi.Preparador, "PEDRO").Valor);
            Assert.AreEqual(2m, De(internos, TipoDuenoKpi.Empresa, "1").Valor);
            Assert.AreEqual("2 códigos de fabricante (leídos del envase) añadidos esta semana, activos y válidos; además, 1 internos. " +
                "Otros 2 ya no cuentan: se dieron de baja o no son válidos.", De(fabricante, TipoDuenoKpi.Preparador, "ANDRE").Detalle);
            Assert.IsFalse(fabricante.Any(v => v.Dueno == "NESTOAPI#605"));
        }

        [TestMethod]
        public void Anadidos_SemanaSinCodigos_SoloLaEmpresaACero()
        {
            List<ValorKpi> valores = new KpiCodigosBarrasFabricante().Calcular(SEMANA, new FuentesKpiFalsas());

            Assert.AreEqual(1, valores.Count);
            Assert.AreEqual(0m, valores[0].Valor);
        }

        [TestMethod]
        public void Problemas_PorcentajeDeBajasYNoValidosSobreLoAnadido()
        {
            var fuentes = new FuentesKpiFalsas
            {
                Codigos = new List<CodigoBarrasAnadidoKpi>
                {
                    Codigo("NUEVAVISION\\Andre", Ean("843701750333")),
                    Codigo("NUEVAVISION\\Andre", Ean("843701750334")),
                    Codigo("NUEVAVISION\\Andre", Ean("843701750335"), activo: false),
                    Codigo("NUEVAVISION\\Andre", "8437017503331"),
                    Codigo("NUEVAVISION\\Pedro", CodigoBarrasInterno.DeReferencia("17405")),
                    Codigo("sa", "1")
                }
            };

            List<ValorKpi> valores = new KpiCodigosBarrasProblemas().Calcular(SEMANA, fuentes);

            ValorKpi andre = De(valores, TipoDuenoKpi.Preparador, "ANDRE");
            Assert.AreEqual(50m, andre.Valor);
            Assert.AreEqual(2m, andre.Numerador);
            Assert.AreEqual(4m, andre.Denominador);
            Assert.AreEqual("2 de 4 códigos añadidos con problemas: 1 dados de baja o cambiados después y 1 no válidos.", andre.Detalle);
            Assert.AreEqual(0m, De(valores, TipoDuenoKpi.Preparador, "PEDRO").Valor);
            Assert.AreEqual(40m, De(valores, TipoDuenoKpi.Empresa, "1").Valor, "2 de 5: sin el del sistema");
        }

        [TestMethod]
        public void Problemas_LasBajasDeAntesDelCorteNoCuentanParaNadie()
        {
            var semanaVieja = new PeriodoKpi(new DateTime(2026, 11, 30));
            var fuentes = new FuentesKpiFalsas
            {
                Codigos = new List<CodigoBarrasAnadidoKpi>
                {
                    Codigo("NUEVAVISION\\Compras1", Ean("843701750333"), activo: false, fecha: new DateTime(2026, 12, 2)),
                    Codigo("NUEVAVISION\\Andre", Ean("843701750334"), fecha: new DateTime(2026, 12, 2))
                }
            };

            List<ValorKpi> valores = new KpiCodigosBarrasProblemas().Calcular(semanaVieja, fuentes);

            Assert.IsFalse(valores.Any(v => v.Dueno == "COMPRAS1"), "Quien la dio de baja no es quien la añadió");
            Assert.AreEqual(0m, De(valores, TipoDuenoKpi.Empresa, "1").Valor);
            Assert.AreEqual(1m, De(valores, TipoDuenoKpi.Empresa, "1").Denominador);
        }

        [TestMethod]
        public void Problemas_LecturaDeProductoEquivocado_SoloConfirmadaYUnaVez()
        {
            var fuentes = new FuentesKpiFalsas
            {
                Codigos = new List<CodigoBarrasAnadidoKpi>
                {
                    // Leído como el producto que no era y quitado: un problema (no dos)
                    new CodigoBarrasAnadidoKpi { Producto = "17404", Codigo = Ean("843701750333"), Usuario = "NUEVAVISION\\Andre", Fecha = LUNES.AddDays(1), Activo = false, LecturasEnOtroProducto = 3 },
                    // Leído como el producto que no era pero sigue activo: el mozo cogió otro producto; no cuenta
                    new CodigoBarrasAnadidoKpi { Producto = "17405", Codigo = Ean("843701750334"), Usuario = "NUEVAVISION\\Andre", Fecha = LUNES.AddDays(1), Activo = true, LecturasEnOtroProducto = 1 },
                    Codigo("NUEVAVISION\\Andre", Ean("843701750335"), activo: false),
                    Codigo("NUEVAVISION\\Andre", Ean("843701750336"))
                }
            };

            ValorKpi andre = De(new KpiCodigosBarrasProblemas().Calcular(SEMANA, fuentes), TipoDuenoKpi.Preparador, "ANDRE");

            Assert.AreEqual(2m, andre.Numerador, "La confirmada y la baja; la activa leída en otro producto no");
            Assert.AreEqual(4m, andre.Denominador);
            Assert.AreEqual(50m, andre.Valor);
            Assert.AreEqual("2 de 4 códigos añadidos con problemas: 1 leídos como el producto que no era y quitados, 1 dados de baja o cambiados " +
                "después y 0 no válidos. Otros 1 se han leído como el producto que no era pero siguen activos: no cuentan mientras no se confirme.",
                andre.Detalle);
        }

        [TestMethod]
        public void Estado_LeidoEnOtroProducto_SoloConBajaYConAutor()
        {
            var baja = new CodigoBarrasAnadidoKpi { Codigo = Ean("843701750333"), Usuario = "A", Fecha = LUNES, Activo = false, LecturasEnOtroProducto = 1 };
            var activo = new CodigoBarrasAnadidoKpi { Codigo = Ean("843701750333"), Usuario = "A", Fecha = LUNES, Activo = true, LecturasEnOtroProducto = 1 };
            var vieja = new CodigoBarrasAnadidoKpi { Codigo = Ean("843701750333"), Usuario = "A", Fecha = new DateTime(2026, 12, 1), Activo = false, LecturasEnOtroProducto = 1 };

            Assert.AreEqual(EstadoCodigoBarrasKpi.LeidoEnOtroProducto, ReglaCodigosBarrasKpi.Estado(baja));
            Assert.AreEqual(EstadoCodigoBarrasKpi.Bueno, ReglaCodigosBarrasKpi.Estado(activo), "Sin confirmar sigue siendo bueno");
            Assert.IsTrue(ReglaCodigosBarrasKpi.LeidoEnOtroProductoSinConfirmar(activo));
            Assert.IsFalse(ReglaCodigosBarrasKpi.LeidoEnOtroProductoSinConfirmar(baja));
            Assert.AreEqual(EstadoCodigoBarrasKpi.SinSaberQuien, ReglaCodigosBarrasKpi.Estado(vieja), "Antes del corte no se sabe quién lo añadió");
            Assert.IsTrue(ReglaCodigosBarrasKpi.EsProblema(EstadoCodigoBarrasKpi.LeidoEnOtroProducto));
            Assert.IsFalse(ReglaCodigosBarrasKpi.EsProblema(EstadoCodigoBarrasKpi.SinSaberQuien));
        }

        [TestMethod]
        public void Lector_LecturasEnOtroProductoYSinLaColumna()
        {
            var tabla = new DataTable();
            tabla.Columns.Add("Id", typeof(int));
            tabla.Columns.Add("Producto", typeof(string));
            tabla.Columns.Add("Codigo", typeof(string));
            tabla.Columns.Add("Usuario", typeof(string));
            tabla.Columns.Add("Fecha", typeof(DateTime));
            tabla.Columns.Add("Activo", typeof(bool));
            tabla.Columns.Add("LecturasEnOtroProducto", typeof(int));
            _ = tabla.Rows.Add(7, "17404 ", "2900000174047", "NUEVAVISION\\Andre", LUNES, false, 2);

            Assert.AreEqual(2, FuentesKpiSql.LeerCodigosBarras(tabla.CreateDataReader())[0].LecturasEnOtroProducto);
            tabla.Columns.Remove("LecturasEnOtroProducto");
            Assert.AreEqual(0, FuentesKpiSql.LeerCodigosBarras(tabla.CreateDataReader())[0].LecturasEnOtroProducto);
            string sql = FuentesKpiSql.SQL_CODIGOS_BARRAS_ANADIDOS;
            StringAssert.Contains(sql, "IF OBJECT_ID('dbo.LecturasNoCasadasAlmacen') IS NULL", "Tabla opcional");
            StringAssert.Contains(sql, "dbo.LecturasNoCasadasAlmacen n WITH (NOLOCK)");
            StringAssert.Contains(sql, "n.ProductoLeido = c.Producto");
            StringAssert.Contains(sql, "n.ProductoEsperado <> n.ProductoLeido");
        }

        [TestMethod]
        public void Catalogo_LosTresDeCodigosConSusTiposYSinNota()
        {
            IKpiTablero fabricante = CatalogoKpiTablero.Buscar("CodigosBarrasFabricante");
            IKpiTablero internos = CatalogoKpiTablero.Buscar("CodigosBarrasInternos");
            IKpiTablero problemas = CatalogoKpiTablero.Buscar("CodigosBarrasProblemas");

            foreach (IKpiTablero k in new[] { fabricante, internos, problemas })
            {
                Assert.IsNotNull(k);
                Assert.IsTrue(k.TieneFuente, "El job y el recálculo lo calculan");
                CollectionAssert.AreEquivalent(new[] { TipoDuenoKpi.Preparador, TipoDuenoKpi.Empresa }, k.TiposDueno.ToList());
            }
            Assert.AreEqual(SentidoKpi.MasEsMejor, fabricante.Sentido);
            Assert.AreEqual(UnidadKpi.Unidades, internos.Unidad);
            Assert.AreEqual(0, fabricante.DiasMaduracion, "Con valor en curso");
            Assert.AreEqual(SentidoKpi.MenosEsMejor, problemas.Sentido);
            Assert.AreEqual(UnidadKpi.Porcentaje, problemas.Unidad);
            Assert.AreEqual(28, problemas.DiasMaduracion);
        }

        [TestMethod]
        public void Identidad_ElUsuarioDeAriadnaVeLosSuyos()
        {
            var identidad = new IdentidadTablero { Usuario = "Andre", Preparador = "Andre" };

            List<DuenoKpi> duenos = identidad.Duenos(new KpiCodigosBarrasFabricante());

            Assert.AreEqual(1, duenos.Count);
            Assert.IsTrue(duenos[0].Es(TipoDuenoKpi.Preparador, "ANDRE"));
        }

        [TestMethod]
        public void Lector_LeeLasColumnas()
        {
            var tabla = new DataTable();
            tabla.Columns.Add("Id", typeof(int));
            tabla.Columns.Add("Producto", typeof(string));
            tabla.Columns.Add("Codigo", typeof(string));
            tabla.Columns.Add("Usuario", typeof(string));
            tabla.Columns.Add("Fecha", typeof(DateTime));
            tabla.Columns.Add("Activo", typeof(bool));
            _ = tabla.Rows.Add(7, "17404 ", "2900000174047", "NUEVAVISION\\Andre", LUNES, false);

            List<CodigoBarrasAnadidoKpi> filas = FuentesKpiSql.LeerCodigosBarras(tabla.CreateDataReader());

            Assert.AreEqual(1, filas.Count);
            Assert.AreEqual(7, filas[0].Id);
            Assert.AreEqual("17404", filas[0].Producto);
            Assert.AreEqual("NUEVAVISION\\Andre", filas[0].Usuario);
            Assert.IsFalse(filas[0].Activo);
            StringAssert.Contains(FuentesKpiSql.SQL_CODIGOS_BARRAS_ANADIDOS, "WITH (NOLOCK)");
            StringAssert.Contains(FuentesKpiSql.SQL_CODIGOS_BARRAS_ANADIDOS, "c.Origen = 'Almacen'");
        }

        [TestMethod]
        public void Correo_ElPreparadorConSuNombre()
        {
            Assert.AreEqual("Andre", ReglaCorreoResumenSemanal.NombreDueno(TipoDuenoKpi.Preparador, "ANDRE"));
            Assert.AreEqual("de Andre", ReglaCorreoResumenSemanal.EnDueno(TipoDuenoKpi.Preparador, "ANDRE"));
        }
    }
}
