using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Infraestructure.Calidad.Tablero;
using NestoAPI.Infraestructure.PedidosVenta.Permisos;
using NestoAPI.Infraestructure.Rapports;
using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Principal;
using System.Threading.Tasks;

namespace NestoAPI.Tests.Infraestructure.Rapports
{
    /// <summary>
    /// Sugerencia 1776 (Sancho; Carlos 23/12/26): la lista de fichas sin contactar por vendedor, que tiene que cuadrar con la cobertura de
    /// cartera del correo diario de rapports. La consulta contra SQL de verdad está en <see cref="CoberturaCarteraLocalDbTests"/>.
    /// </summary>
    [TestClass]
    public class FichasSinContactarTests
    {
        private static readonly DateTime D = new DateTime(2026, 12, 23);

        private static UsuarioAccesoPedido Usuario(string vendedor, params string[] equipo)
            => new UsuarioAccesoPedido { Usuario = "Alguien", Vendedor = vendedor, Equipo = equipo.ToList() };

        [TestMethod]
        public void Alcance_SuEquipo_UnVendedorSoloSiEsSuyo_YTodosSoloQuienPuede()
        {
            // Un jefe de ventas sin pedir vendedor: su equipo (y él)
            (List<string> equipo, string motivo) = ReglaFichasSinContactar.Alcance(Usuario("ASH", "JE", "MRM"), false, null);
            Assert.IsNull(motivo);
            CollectionAssert.AreEquivalent(new[] { "JE", "MRM", "ASH" }, equipo);

            // Pide uno de los suyos
            CollectionAssert.AreEqual(new[] { "JE" }, ReglaFichasSinContactar.Alcance(Usuario("ASH", "JE", "MRM"), false, " je ").Vendedores);
            // Pide uno ajeno: no
            Assert.AreEqual(ReglaFichasSinContactar.MOTIVO_SIN_PERMISO, ReglaFichasSinContactar.Alcance(Usuario("JE"), false, "MRM").Motivo);
            // Quien ve todos: null = todos, o el que pida
            (List<string> todos, string sinMotivo) = ReglaFichasSinContactar.Alcance(Usuario(null), true, null);
            Assert.IsNull(todos);
            Assert.IsNull(sinMotivo);
            CollectionAssert.AreEqual(new[] { "DV" }, ReglaFichasSinContactar.Alcance(Usuario(null), true, "dv").Vendedores);
            // Sin vendedor ni permiso
            Assert.AreEqual(ReglaFichasSinContactar.MOTIVO_SIN_VENDEDOR, ReglaFichasSinContactar.Alcance(Usuario(null), false, null).Motivo);
            // Un cliente de la tienda, nunca
            Assert.AreEqual(ReglaFichasSinContactar.MOTIVO_SIN_PERMISO,
                ReglaFichasSinContactar.Alcance(new UsuarioAccesoPedido { Usuario = "x", EsClienteTienda = true }, true, null).Motivo);
            Assert.AreEqual(ReglaFichasSinContactar.MOTIVO_SIN_PERMISO, ReglaFichasSinContactar.Alcance(null, true, null).Motivo);
        }

        private static LecturaCoberturaCartera Cobertura() => new LecturaCoberturaCartera
        {
            Dia = D,
            Vendedores =
            {
                new CoberturaCarteraVendedor { Vendedor = "JE", Cartera = 198, Contactadas = 138 },
                new CoberturaCarteraVendedor { Vendedor = "MRM", Cartera = 145, Contactadas = 128 },
                new CoberturaCarteraVendedor { Vendedor = "DV", Cartera = 274, Contactadas = 0 }
            }
        };

        [TestMethod]
        public void Resumen_LosMismosNumerosDelCorreoDeRapports_YCuantasSonLlamadasSinContactar()
        {
            var fichas = new List<FichaSinContactarDTO>
            {
                new FichaSinContactarDTO { Vendedor = "JE", Cliente = "1", IntentosSinContactar = 2 },
                new FichaSinContactarDTO { Vendedor = "JE", Cliente = "2", IntentosSinContactar = 0 },
                new FichaSinContactarDTO { Vendedor = "MRM", Cliente = "3", IntentosSinContactar = 1 }
            };

            List<ResumenSinContactarDTO> resumen = ReglaFichasSinContactar.Resumen(Cobertura(), fichas, new List<string> { "je", "MRM" });

            Assert.AreEqual(2, resumen.Count, "solo los del alcance");
            ResumenSinContactarDTO je = resumen.Single(r => r.Vendedor == "JE");
            Assert.AreEqual(198, je.Cartera);
            Assert.AreEqual(138, je.Contactadas);
            Assert.AreEqual(60, je.SinContactar);
            Assert.AreEqual(1, je.LlamadasSinContactar);
            Assert.AreEqual("138 de 198 (70 %)", je.Cobertura, "el mismo texto del correo");
            Assert.AreEqual(3, ReglaFichasSinContactar.Resumen(Cobertura(), fichas, null).Count, "null = todos");
        }

        [TestMethod]
        public void Sql_ComparteLaCarteraDeLaCobertura_YLosVendedoresVanPorParametro()
        {
            StringAssert.Contains(LectorCoberturaCarteraSql.SQL_COBERTURA_CARTERA, LectorCoberturaCarteraSql.SQL_CARTERA);
            StringAssert.Contains(LectorFichasSinContactarSql.SQL_FICHAS_SIN_CONTACTAR, LectorCoberturaCarteraSql.SQL_CARTERA);
            Assert.IsFalse(LectorFichasSinContactarSql.Sql(0).Contains("{0}"));
            Assert.IsFalse(LectorFichasSinContactarSql.Sql(0).Contains("@v0"));
            StringAssert.Contains(LectorFichasSinContactarSql.Sql(2), "AND a.Vendedor IN (@v0, @v1)");
        }

        [TestMethod]
        public async Task Servicio_LeeConElAlcanceDelToken_YSinPermisoNoLeeNada()
        {
            var lectorFichas = A.Fake<ILectorFichasSinContactar>();
            var lectorCobertura = A.Fake<ILectorCoberturaCartera>();
            A.CallTo(() => lectorCobertura.Leer("1", D)).Returns(Cobertura());
            A.CallTo(() => lectorFichas.Leer("1", D, A<List<string>>.That.Matches(l => l != null && l.Count == 1 && l[0] == "JE")))
                .Returns(new List<FichaSinContactarDTO> { new FichaSinContactarDTO { Vendedor = "JE", Cliente = "1" } });
            var servicio = new ServicioFichasSinContactar(p => Task.FromResult(Usuario("JE")), null, () => lectorFichas, () => lectorCobertura, () => D);

            (ListadoSinContactarDTO listado, string motivo) = await servicio.Leer(A.Fake<IPrincipal>(), null, null, null);

            Assert.IsNull(motivo);
            Assert.AreEqual(new DateTime(2026, 11, 24), listado.Desde, "la ventana del correo: el mes que acaba hoy");
            Assert.AreEqual(D, listado.Hasta);
            Assert.AreEqual(1, listado.Fichas.Count);
            Assert.AreEqual("JE", listado.Vendedores.Single().Vendedor);

            (ListadoSinContactarDTO nada, string prohibido) = await servicio.Leer(A.Fake<IPrincipal>(), "1", "MRM", null);
            Assert.IsNull(nada);
            Assert.AreEqual(ReglaFichasSinContactar.MOTIVO_SIN_PERMISO, prohibido);
            A.CallTo(() => lectorFichas.Leer(A<string>._, A<DateTime>._, A<List<string>>._)).MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public void Excel_SeGeneraConSuNombre()
        {
            var listado = new ListadoSinContactarDTO
            {
                Desde = new DateTime(2026, 11, 24),
                Hasta = D,
                Fichas =
                {
                    new FichaSinContactarDTO { Vendedor = "JE", Cliente = "101", Contacto = "0", Nombre = "B", Telefono = "600", IntentosSinContactar = 2,
                        UltimoContacto = new DateTime(2026, 10, 1), UltimoIntento = new DateTime(2026, 12, 4, 10, 0, 0) }
                },
                Vendedores = { new ResumenSinContactarDTO { Vendedor = "JE", Cartera = 198, Contactadas = 138, SinContactar = 60, LlamadasSinContactar = 1, Cobertura = "138 de 198 (70 %)" } }
            };

            byte[] bytes = new GeneradorExcelFichasSinContactar().GenerarBytes(listado);

            // Un .xlsx es un zip: empieza por «PK» (el proyecto de pruebas no tiene ClosedXML para abrirlo)
            Assert.IsTrue(bytes.Length > 1000);
            Assert.AreEqual((byte)'P', bytes[0]);
            Assert.AreEqual((byte)'K', bytes[1]);
            Assert.AreEqual(12, GeneradorExcelFichasSinContactar.COLUMNAS.Length);
            Assert.AreEqual(6, GeneradorExcelFichasSinContactar.COLUMNAS_RESUMEN.Length);
            StringAssert.Contains(new GeneradorExcelFichasSinContactar().GenerarExcel(listado).Headers.ContentDisposition.FileName, "FichasSinContactar_20261223");
        }

        [TestMethod]
        public void Correo_LlevaElExcelAdjunto_ElResumenEnElCuerpo_YVaSoloAlUsuario()
        {
            // 23/12/26 (Carlos): en el escritorio remoto Excel no tiene licencia; el Excel se manda al correo del usuario
            var listado = new ListadoSinContactarDTO
            {
                Desde = new DateTime(2026, 11, 24),
                Hasta = D,
                Vendedores = { new ResumenSinContactarDTO { Vendedor = "JE", Cartera = 198, Contactadas = 138, SinContactar = 60, LlamadasSinContactar = 7, Cobertura = "138 de 198 (70 %)" } }
            };

            using (System.Net.Mail.MailMessage correo = CorreoFichasSinContactar.Construir(listado, new byte[] { 1, 2, 3 }, "alguien@nuevavision.es"))
            {
                Assert.AreEqual("Fichas sin contactar del 24/11/2026 al 23/12/2026", correo.Subject);
                Assert.AreEqual("alguien@nuevavision.es", correo.To.Single().Address);
                Assert.AreEqual(0, correo.CC.Count + correo.Bcc.Count);
                Assert.AreEqual("FichasSinContactar_20261223.xlsx", correo.Attachments.Single().Name);
                StringAssert.Contains(correo.Body, "138 de 198 (70 %)");
                StringAssert.Contains(correo.Body, ">60<");
            }
        }

        // Carlos 23/12/26: «La cobertura no sale del color de los baremos, hay que ponerlo igual que en el otro correo» y la frase del
        // correo diario de rapports «a un vendedor como Jesús le sobra, porque él no recibe el correo diario de rapports».
        [TestMethod]
        public void Correo_LaCoberturaLlevaLaNotaYSuColor_YLaFraseDelCorreoDiarioSoloAQuienVeMasCarteras()
        {
            var umbrales = new UmbralesKpi
            {
                Kpi = KpiCoberturaCartera.CLAVE, TipoDueno = TipoDuenoKpi.Vendedor,
                CortePoorFair = 75m, CorteFairGood = 85m, CorteGoodFantastic = 95m, VigenteDesde = new DateTime(2026, 1, 5)
            };
            ListadoSinContactarDTO Listado(bool veMas) => new ListadoSinContactarDTO
            {
                Desde = new DateTime(2026, 11, 24),
                Hasta = D,
                VeMasQueSuCartera = veMas,
                Vendedores = { new ResumenSinContactarDTO { Vendedor = "JE", Cartera = 198, Contactadas = 138, SinContactar = 60, Cobertura = "138 de 198 (70 %)" } }
            };
            var suya = new CoberturaCarteraVendedor { Vendedor = "JE", Cartera = 198, Contactadas = 138 };
            NotaKpi? nota = ReglaCoberturaCartera.Nota(suya, umbrales);
            Assert.IsTrue(nota.HasValue);

            string vendedor = CorreoFichasSinContactar.Cuerpo(Listado(false), umbrales);
            StringAssert.Contains(vendedor, System.Net.WebUtility.HtmlEncode(ReglaCoberturaCartera.TextoConNota(suya, umbrales)));
            StringAssert.Contains(vendedor, ColoresNotaKpi.De(nota).Fondo);
            Assert.IsFalse(vendedor.Contains("correo diario de rapports"));

            StringAssert.Contains(CorreoFichasSinContactar.Cuerpo(Listado(true), umbrales), "correo diario de rapports");

            string sinUmbrales = CorreoFichasSinContactar.Cuerpo(Listado(false));
            StringAssert.Contains(sinUmbrales, "138 de 198 (70 %)");
            Assert.IsFalse(sinUmbrales.Contains("bgcolor"));
        }
    }
}
