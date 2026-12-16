using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Controllers;
using NestoAPI.Infraestructure.Calidad.Tablero;
using NestoAPI.Infraestructure.Rapports;
using NestoAPI.Tests.Infrastructure.Calidad;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.Caching;

namespace NestoAPI.Tests.Infraestructure.Rapports
{
    /// <summary>
    /// Cobertura de cartera (Carlos 16/12/26): LA REGLA (ventana, porcentaje y textos), su columna en el correo diario de rapports y el KPI
    /// CoberturaCartera del tablero (D, numerador y denominador, y que solo rehace las 2 últimas semanas). La consulta, en CoberturaCarteraLocalDbTests.
    /// </summary>
    [TestClass]
    public class CoberturaCarteraTests
    {
        private static readonly DateTime D = new DateTime(2026, 12, 15);

        // Los valores reales del 16/11 al 15/12/26 que dio Carlos
        private static LecturaCoberturaCartera Lectura(DateTime? leidaEl = null) => new LecturaCoberturaCartera
        {
            Dia = D,
            LeidaEl = leidaEl ?? new DateTime(2026, 12, 16, 10, 0, 0),
            Vendedores = new List<CoberturaCarteraVendedor>
            {
                new CoberturaCarteraVendedor { Vendedor = "DV", Cartera = 274, Contactadas = 0 },
                new CoberturaCarteraVendedor { Vendedor = "JE", Cartera = 196, Contactadas = 158 },
                new CoberturaCarteraVendedor { Vendedor = "LHY", Cartera = 780, Contactadas = 187 },
                new CoberturaCarteraVendedor { Vendedor = "MRM", Cartera = 145, Contactadas = 125 },
                new CoberturaCarteraVendedor { Vendedor = "PA", Cartera = 334, Contactadas = 71 }
            }
        };

        private static IDictionary<string, ResumenRapportsDia.FichaVendedor> Fichas() => ResumenRapportsDia.IndexarFichas(new[]
        {
            new ResumenRapportsDia.FichaVendedor { Numero = "JE", Nombre = "Jesús", Estado = 0 },
            new ResumenRapportsDia.FichaVendedor { Numero = "DV", Nombre = "David", Estado = 0 },
            new ResumenRapportsDia.FichaVendedor { Numero = "XX", Nombre = "Sin cartera", Estado = 0 }
        });

        private static List<ResumenRapportsDia.Rapport> Rapports() => new List<ResumenRapportsDia.Rapport>
        {
            new ResumenRapportsDia.Rapport { Vendedor = "JE", Cliente = "1", Contacto = "0", Tipo = "V", Estado = 0, Comentarios = "Comentario largo de verdad" },
            new ResumenRapportsDia.Rapport { Vendedor = null, Usuario = @"NUEVAVISION\oficina", Cliente = "2", Contacto = "0", Tipo = "T", Estado = 0 }
        };

        // ---------------------------------------------------------------- La regla

        [TestMethod]
        public void Ventana_UnMesNaturalQueAcabaEnDIncluido()
        {
            Assert.AreEqual(new DateTime(2026, 11, 16), ReglaCoberturaCartera.Desde(D));
            Assert.AreEqual(new DateTime(2026, 12, 16), ReglaCoberturaCartera.Hasta(D));
            Assert.AreEqual(new DateTime(2026, 11, 16), ReglaCoberturaCartera.Desde(D.AddHours(18)), "La hora no cuenta");
        }

        [TestMethod]
        public void Ventana_FinDeMes_31DeMarzoEmpiezaEl1DeMarzo()
        {
            // 31/03 → AddMonths(-1) = 28/02 → +1 día = 01/03
            Assert.AreEqual(new DateTime(2027, 3, 1), ReglaCoberturaCartera.Desde(new DateTime(2027, 3, 31)));
            Assert.AreEqual(new DateTime(2027, 4, 1), ReglaCoberturaCartera.Hasta(new DateTime(2027, 3, 31)));
            // Y año bisiesto: 31/03/2028 → 29/02 → 01/03
            Assert.AreEqual(new DateTime(2028, 3, 1), ReglaCoberturaCartera.Desde(new DateTime(2028, 3, 31)));
            // Cruce de año
            Assert.AreEqual(new DateTime(2026, 12, 6), ReglaCoberturaCartera.Desde(new DateTime(2027, 1, 5)));
        }

        [TestMethod]
        public void Texto_PorcentajeEnteroAwayFromZero_ySinCarteraSinDato()
        {
            Assert.AreEqual("158 de 196 (81 %)", ReglaCoberturaCartera.Texto(158, 196));
            Assert.AreEqual("125 de 145 (86 %)", ReglaCoberturaCartera.Texto(125, 145));
            Assert.AreEqual("0 de 274 (0 %)", ReglaCoberturaCartera.Texto(0, 274));
            Assert.AreEqual("71 de 334 (21 %)", ReglaCoberturaCartera.Texto(71, 334));
            Assert.AreEqual("187 de 780 (24 %)", ReglaCoberturaCartera.Texto(187, 780));
            Assert.AreEqual(3, ReglaCoberturaCartera.Porcentaje(1, 40), "2,5 % → 3 (AwayFromZero, no al par)");
            Assert.IsNull(ReglaCoberturaCartera.Texto(0, 0));
            Assert.IsNull(ReglaCoberturaCartera.Porcentaje(3, 0));
        }

        [TestMethod]
        public void Leyenda_DiceLaVentana()
        {
            Assert.AreEqual("Cobertura de cartera: clientes suyos distintos con los que ha hablado en el último mes (del 16/11 al 15/12), de los que lleva.",
                ReglaCoberturaCartera.Leyenda(D));
        }

        [TestMethod]
        public void Lectura_De_SinDistinguirMayusculasNiEspacios_ySinCarteraNull()
        {
            LecturaCoberturaCartera lectura = Lectura();
            lectura.Vendedores.Add(new CoberturaCarteraVendedor { Vendedor = "ZZ", Cartera = 0 });

            Assert.AreEqual(158, lectura.De(" je ").Contactadas);
            Assert.IsNull(lectura.De("ZZ"));
            Assert.IsNull(lectura.De(null));
            Assert.IsNull(lectura.De("NO"));
        }

        // ---------------------------------------------------------------- El correo diario de rapports

        [TestMethod]
        public void Correo_ColumnaAlFinal_VaciaSinVendedor_yLeyendaDebajo()
        {
            string html = ResumenRapportsDia.CabeceraHtml(D, Rapports(), Fichas(), new[] { "JE" }, Lectura());

            int sinComentario = html.IndexOf(">Sin comentario</th>", StringComparison.Ordinal);
            int cobertura = html.IndexOf(">Cobertura de cartera</th>", StringComparison.Ordinal);
            Assert.IsTrue(sinComentario > 0 && cobertura > sinComentario, "La última columna");
            StringAssert.Contains(html, ">158 de 196 (81 %)</td>");
            // La fila de oficina (sin vendedor) acaba con la celda vacía
            int filaOficina = html.IndexOf("oficina (sin vendedor)", StringComparison.Ordinal);
            string resto = html.Substring(filaOficina, html.IndexOf("</tr>", filaOficina, StringComparison.Ordinal) - filaOficina);
            StringAssert.EndsWith(resto, "text-align:right;\"></td>");
            StringAssert.Contains(html, "Cobertura de cartera: clientes suyos distintos con los que ha hablado en el último mes (del 16/11 al 15/12), de los que lleva.");
            Assert.IsTrue(html.IndexOf("Cobertura de cartera: clientes", StringComparison.Ordinal) > html.IndexOf("</table>", StringComparison.Ordinal));
        }

        [TestMethod]
        public void Correo_VendedorSinRapports_ConSuCoberturaEntreLoQueSeDice()
        {
            string html = ResumenRapportsDia.CabeceraHtml(D, Rapports(), Fichas(), new[] { "JE", "DV", "XX" }, Lectura());

            StringAssert.Contains(html, "<strong>Sin ningún rapport este día:</strong> David (DV): 0 de 274 (0 %), Sin cartera (XX).");
        }

        [TestMethod]
        public void Correo_SinLectura_SaleComoAntes()
        {
            string antes = ResumenRapportsDia.CabeceraHtml(D, Rapports(), Fichas(), new[] { "JE", "DV" });
            string sinLectura = ResumenRapportsDia.CabeceraHtml(D, Rapports(), Fichas(), new[] { "JE", "DV" }, null);

            Assert.AreEqual(antes, sinLectura);
            Assert.IsFalse(antes.Contains("Cobertura de cartera"));
            StringAssert.Contains(antes, "Sin ningún rapport este día:</strong> David (DV).");
        }

        [TestMethod]
        public void Correo_LaIANoRecibeLaCobertura()
        {
            string paraLaIA = ResumenRapportsDia.TextoParaIA(D, Rapports(), Fichas());

            Assert.IsFalse(paraLaIA.Contains("Cobertura") || paraLaIA.Contains("de 196"));
        }

        [TestMethod]
        public void Correo_SiLaLecturaFalla_NullYAElmah()
        {
            var registrados = new List<Exception>();
            ILectorCoberturaCartera lector = A.Fake<ILectorCoberturaCartera>();
            _ = A.CallTo(() => lector.Leer(A<string>._, A<DateTime>._)).Throws(new Exception("sin BD"));

            LecturaCoberturaCartera lectura = SeguimientosClientesController.LeerCoberturaParaCorreo(() => lector, "1", D, registrados.Add);

            Assert.IsNull(lectura);
            Assert.AreEqual(1, registrados.Count);
            StringAssert.Contains(registrados[0].Message, "[Cobertura de cartera]");
            StringAssert.Contains(registrados[0].Message, "sin BD");
        }

        [TestMethod]
        public void Correo_LeeConElDiaDelResumen()
        {
            ILectorCoberturaCartera lector = A.Fake<ILectorCoberturaCartera>();
            _ = A.CallTo(() => lector.Leer("1", D)).Returns(Lectura());

            LecturaCoberturaCartera lectura = SeguimientosClientesController.LeerCoberturaParaCorreo(() => lector, "1", D.AddHours(9), _ => Assert.Fail());

            Assert.AreEqual(5, lectura.Vendedores.Count);
            _ = A.CallTo(() => lector.Leer("1", D)).MustHaveHappenedOnceExactly();
        }

        // ---------------------------------------------------------------- El KPI del tablero

        [TestMethod]
        public void Kpi_EnElCatalogo_SoloVendedorPorcentajeMasEsMejorSinMaduracion_y2Semanas()
        {
            IKpiTablero kpi = CatalogoKpiTablero.Buscar("CoberturaCartera");

            Assert.IsInstanceOfType(kpi, typeof(KpiCoberturaCartera));
            Assert.AreEqual("Cobertura de cartera", kpi.Nombre);
            CollectionAssert.AreEqual(new[] { TipoDuenoKpi.Vendedor }, kpi.TiposDueno.ToList());
            Assert.AreEqual(UnidadKpi.Porcentaje, kpi.Unidad);
            Assert.AreEqual(SentidoKpi.MasEsMejor, kpi.Sentido);
            Assert.AreEqual(0, kpi.DiasMaduracion);
            Assert.AreEqual(2, kpi.SemanasRecalcularSiempre);
            Assert.IsTrue(CatalogoKpiTablero.Todos.Where(k => k.Clave != KpiCoberturaCartera.CLAVE)
                .All(k => k.SemanasRecalcularSiempre == SemanaKpi.SEMANAS_RECALCULAR_POR_DEFECTO), "El resto, 8 como siempre");
        }

        [TestMethod]
        public void Kpi_SemanaEntera_DEsElDomingo_yNumeradorYDenominador()
        {
            var fuentes = new FuentesKpiFalsas { Cobertura = Lectura(new DateTime(2026, 12, 21, 4, 20, 0)) };
            fuentes.Cobertura.Vendedores.Add(new CoberturaCarteraVendedor { Vendedor = "ZZ", Cartera = 0, Contactadas = 0 });

            List<ValorKpi> valores = new KpiCoberturaCartera().Calcular(new PeriodoKpi(new DateTime(2026, 12, 14)), fuentes);

            CollectionAssert.AreEqual(new[] { "cobertura 20/12" }, fuentes.Llamadas, "D = el domingo de la semana");
            CollectionAssert.AreEqual(new[] { "DV", "JE", "LHY", "MRM", "PA" }, valores.Select(v => v.Dueno).ToList(), "Sin los que no tienen cartera");
            ValorKpi je = valores.Single(v => v.Dueno == "JE");
            Assert.AreEqual(TipoDuenoKpi.Vendedor, je.TipoDueno);
            Assert.AreEqual(80.6m, je.Valor);
            Assert.AreEqual(158m, je.Numerador);
            Assert.AreEqual(196m, je.Denominador);
            Assert.AreEqual("158 de 196 (81 %): clientes suyos distintos con los que ha hablado del 21/11 al 20/12.", je.Detalle);
            Assert.AreEqual(0m, valores.Single(v => v.Dueno == "DV").Valor, "Los de 0 contactadas también salen");
        }

        [TestMethod]
        public void Kpi_EnCurso_DEsElUltimoDiaIncluido()
        {
            var fuentes = new FuentesKpiFalsas { Cobertura = Lectura() };

            _ = new KpiCoberturaCartera().Calcular(new PeriodoKpi(new DateTime(2026, 12, 14), new DateTime(2026, 12, 17)), fuentes);

            CollectionAssert.AreEqual(new[] { "cobertura 16/12" }, fuentes.Llamadas);
        }

        [TestMethod]
        public void Kpi_CalculadaConRetraso_DiceConQueCartera()
        {
            // La semana del 09/11 (D = 15/11) calculada el 16/12: 31 días después
            var fuentes = new FuentesKpiFalsas { Cobertura = Lectura(new DateTime(2026, 12, 16, 4, 20, 0)) };

            ValorKpi je = new KpiCoberturaCartera().Calcular(new PeriodoKpi(new DateTime(2026, 11, 9)), fuentes).Single(v => v.Dueno == "JE");

            StringAssert.EndsWith(je.Detalle, "del 16/10 al 15/11, con la cartera del 16/12.");

            // Con 14 días justos, no
            var aTiempo = new FuentesKpiFalsas { Cobertura = Lectura(new DateTime(2026, 11, 29, 4, 20, 0)) };
            ValorKpi jeATiempo = new KpiCoberturaCartera().Calcular(new PeriodoKpi(new DateTime(2026, 11, 9)), aTiempo).Single(v => v.Dueno == "JE");
            Assert.IsFalse(jeATiempo.Detalle.Contains("con la cartera"));
        }

        [TestMethod]
        public void SemanasARecalcular_2AquiY8OLasPedidasElResto()
        {
            var cobertura = new KpiCoberturaCartera();
            var otro = new KpiDePrueba("A", 0);

            Assert.AreEqual(2, SemanaKpi.SemanasARecalcular(cobertura, ServicioTablero.SEMANAS_RECALCULAR_JOB));
            Assert.AreEqual(2, SemanaKpi.SemanasARecalcular(cobertura, 26), "El recalcular a mano tampoco pisa las viejas");
            Assert.AreEqual(1, SemanaKpi.SemanasARecalcular(cobertura, 1));
            Assert.AreEqual(8, SemanaKpi.SemanasARecalcular(otro, ServicioTablero.SEMANAS_RECALCULAR_JOB));
            Assert.AreEqual(26, SemanaKpi.SemanasARecalcular(otro, 26));
        }

        [TestMethod]
        public void Job_SoloRehaceLas2Ultimas_yLasQueFaltanUnaVez()
        {
            // Hoy viernes 27/11: la última cerrada (maduración 0) es la del 16/11
            var repo = new RepositorioTableroEnMemoria();
            var kpi = new KpiDePrueba("C", 0, TipoDuenoKpi.Vendedor) { SemanasRecalcularSiempre = 2 };
            foreach (int dias in new[] { 0, 7, 14, 21 })
            {
                repo.Guardar("C", TipoDuenoKpi.Vendedor, "JE", new DateTime(2026, 11, 16).AddDays(-dias), 1);
            }
            var servicio = new ServicioTablero(repo, () => new FuentesKpiFalsas(), () => new DateTime(2026, 11, 27, 10, 0, 0),
                new MemoryCache("cobertura" + Guid.NewGuid()), new[] { kpi }, _ => { });

            _ = servicio.CalcularSemanas(semanasBuscar: 6, semanasRecalcular: ServicioTablero.SEMANAS_RECALCULAR_JOB);

            // Guardadas: 26/10, 02/11, 09/11 y 16/11. Faltan 12/10 y 19/10 (una vez); se rehacen solo 09/11 y 16/11.
            CollectionAssert.AreEqual(new[] { "C 12/10", "C 19/10", "C 09/11", "C 16/11" }, repo.Guardadas);

            repo.Guardadas.Clear();
            _ = servicio.CalcularSemanas(26, 26);

            // Las 26 semanas van del 25/05 al 16/11: se calculan las que faltan (hasta el 05/10) y se rehacen solo las 2 últimas
            CollectionAssert.AreEqual(new[] { "C 25/05", "C 01/06", "C 08/06", "C 15/06", "C 22/06", "C 29/06", "C 06/07", "C 13/07", "C 20/07",
                "C 27/07", "C 03/08", "C 10/08", "C 17/08", "C 24/08", "C 31/08", "C 07/09", "C 14/09", "C 21/09", "C 28/09", "C 05/10",
                "C 09/11", "C 16/11" },
                repo.Guardadas.ToArray(), "A mano, las viejas ya guardadas no se pisan");
        }
    }
}
