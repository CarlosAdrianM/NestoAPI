using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Infraestructure;
using NestoAPI.Infraestructure.CanalesExternos.Amazon;
using NestoAPI.Infraestructure.CanalesExternos.Amazon.StockAmazon;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;

namespace NestoAPI.Tests.Infrastructure.CanalesExternos.Amazon
{
    /// <summary>NestoAPI#917 corte 3: reglas, servicio, job y bloque del correo de la subida de la cantidad (sin BD ni Amazon).</summary>
    [TestClass]
    public class SubidaStockAmazonTests
    {
        private static readonly DateTime Ahora = new DateTime(2027, 1, 5, 6, 45, 0, DateTimeKind.Local);

        private static DiferenciaStockAmazonDTO D(string sku, int? amazon, int? calculada, string tipo = "Base", string origen = "Algete",
            string estado = "Active", string motivo = null)
            => new DiferenciaStockAmazonDTO
            {
                Sku = sku, Producto = sku, Nombre = "Nombre " + sku, CantidadAmazon = amazon, CantidadCalculada = calculada, Tipo = tipo, Origen = origen,
                EstadoListado = estado, Motivo = motivo
            };

        private static ResultadoStockAmazonSombra Sombra(params DiferenciaStockAmazonDTO[] listados)
            => new ResultadoStockAmazonSombra { Calculado = Ahora, FechaInformeAmazonUtc = Ahora.ToUniversalTime().AddMinutes(-5), Todos = listados.ToList() };

        private static ParametrosSubidaStockAmazon P(params string[] skus)
            => new ParametrosSubidaStockAmazon { Modo = ModoSubidaStockAmazon.Encendido, Skus = skus.ToList() };

        private static PlanSubidaStockAmazon Plan(ResultadoStockAmazonSombra sombra, ParametrosSubidaStockAmazon p)
            => ReglaSubidaStockAmazon.Planificar(sombra, p, Ahora.ToUniversalTime());

        private static FilaSubidaStockAmazon Unica(DiferenciaStockAmazonDTO d) => Plan(Sombra(d), P(d.Sku)).Filas.Single();

        // --- Parámetros ---

        [TestMethod]
        public void Interruptor_SoloLasPalabrasExactas()
        {
            foreach (string apagado in new[] { null, "", "  ", "Apagado", "1", "2", "sí", "Encendida", "Encendido,Ensayo" })
            {
                Assert.AreEqual(ModoSubidaStockAmazon.Apagado, ParametrosSubidaStockAmazon.LeerModo(apagado), $"«{apagado}»");
            }
            Assert.AreEqual(ModoSubidaStockAmazon.Ensayo, ParametrosSubidaStockAmazon.LeerModo(" ensayo "));
            Assert.AreEqual(ModoSubidaStockAmazon.Encendido, ParametrosSubidaStockAmazon.LeerModo("Encendido      "));
        }

        [TestMethod]
        public void Parametros_ListaSinRepetir_YLosValoresQueNoValenSonLosDeDefecto()
        {
            ParametrosSubidaStockAmazon p = ParametrosSubidaStockAmazon.Leer(Lector("Encendido", " 41677/2, 32745;a ;; A", tope: "0", maximo: "-1", porcentaje: "x", horas: "99"));

            CollectionAssert.AreEqual(new[] { "41677/2", "32745", "a" }, p.Skus);
            Assert.AreEqual(999, p.TopePorSku, "un tope de 0 pondría todo a 0");
            Assert.AreEqual(25, p.MaximoPorPasada);
            Assert.AreEqual(50, p.PorcentajeACero);
            Assert.AreEqual(6, p.HorasInforme);
            Assert.AreEqual(0, ParametrosSubidaStockAmazon.Leer(Lector(null, null)).Skus.Count);
        }

        [TestMethod]
        public void Claves_CabenEnLaColumna()
        {
            foreach (string clave in new[] { ParametrosSubidaStockAmazon.CLAVE, ParametrosSubidaStockAmazon.CLAVE_SKUS, ParametrosSubidaStockAmazon.CLAVE_TOPE,
                ParametrosSubidaStockAmazon.CLAVE_MAXIMO, ParametrosSubidaStockAmazon.CLAVE_PORCENTAJE, ParametrosSubidaStockAmazon.CLAVE_HORAS })
            {
                Assert.IsTrue(clave.Length <= 50, clave);
            }
        }

        // --- Reglas duras ---

        [TestMethod]
        public void CasoReal_ProductoQueNoExiste_Con35EnAmazon_NoSeSubeUnCero()
        {
            FilaSubidaStockAmazon f = Unica(D("KM-K4GA-V3ZQ", 35, 0, origen: "ProductoNoExiste", motivo: "ProductoNoExiste"));

            Assert.IsFalse(f.Subir);
            Assert.AreEqual(ReglaSubidaStockAmazon.MOTIVO_NO_EXISTE, f.Motivo);
            Assert.AreEqual(35, f.CantidadAntes);
            Assert.IsNull(f.Cantidad);
        }

        [TestMethod]
        public async Task CasoReal_DePuntaAPuntaConElCalculoDeLaSombra()
        {
            var listados = A.Fake<ILectorListadosAmazon>();
            A.CallTo(() => listados.LeerAsync(A<bool>._)).Returns(new InformeListadosAmazon
            {
                FechaInformeUtc = Ahora.ToUniversalTime(),
                Listados = new List<ListadoAmazon>
                {
                    new ListadoAmazon { Sku = "KM-K4GA-V3ZQ", Cantidad = 35, CanalLogistica = "DEFAULT", Estado = "Active" },
                    new ListadoAmazon { Sku = "32745", CanalLogistica = "AMAZON_EU", Estado = "Active" }
                }
            });
            var datos = A.Fake<ILectorDatosStockAmazon>();
            A.CallTo(() => datos.LeerFichas(A<IReadOnlyList<string>>._)).Returns(new List<FichaProductoAmazon>());
            ResultadoStockAmazonSombra sombra = await new ServicioStockAmazonSombra(listados, datos, ahora: () => Ahora).CalcularAsync(true);

            PlanSubidaStockAmazon plan = Plan(sombra, P("km-k4ga-v3zq", "32745"));

            Assert.AreEqual(ReglaSubidaStockAmazon.MOTIVO_NO_EXISTE, plan.Filas[0].Motivo);
            Assert.AreEqual(ReglaSubidaStockAmazon.MOTIVO_FBA, plan.Filas[1].Motivo);
            Assert.IsFalse(plan.Filas.Any(f => f.Subir));
        }

        [TestMethod]
        public void LoQueNoSeSabeLeer_NoSeSube()
        {
            Assert.AreEqual(ReglaSubidaStockAmazon.MOTIVO_NO_RECONOCIDO, Unica(D("X", 5, null, tipo: "NoReconocido", origen: "SinStock", motivo: "SkuNoReconocido")).Motivo);
            Assert.AreEqual(ReglaSubidaStockAmazon.MOTIVO_NO_EXISTE, Unica(D("A+Z", 5, null, tipo: "NoReconocido", origen: "ProductoNoExiste")).Motivo, "un lote con un producto que no existe");
            Assert.AreEqual(ReglaSubidaStockAmazon.MOTIVO_NO_RECONOCIDO, Unica(D("X", 5, null)).Motivo, "sin cantidad");
            Assert.AreEqual(ReglaSubidaStockAmazon.MOTIVO_NO_RECONOCIDO, Unica(D("X", 5, 0, tipo: "TipoNuevo")).Motivo);
            Assert.AreEqual(ReglaSubidaStockAmazon.MOTIVO_NO_RECONOCIDO, Unica(D("X", 5, 0, origen: null)).Motivo);
        }

        [TestMethod]
        public void Fba_YNoActivo_NoSeSuben()
        {
            Assert.AreEqual(ReglaSubidaStockAmazon.MOTIVO_FBA, Unica(D("X", 5, 9, tipo: "Fba")).Motivo);
            Assert.AreEqual("El listado no está activo en Amazon (Incomplete).", Unica(D("X", 5, 9, estado: "Incomplete")).Motivo);
            Assert.AreEqual("El listado no está activo en Amazon (sin estado).", Unica(D("X", 5, 9, estado: null)).Motivo);
        }

        [TestMethod]
        public void Inactivo_A0EnAmazonYConStock_SeSubeParaReactivarlo()
        {
            FilaSubidaStockAmazon f = Unica(D("X", 0, 9, estado: "Inactive"));

            Assert.IsTrue(f.Subir);
            Assert.IsTrue(f.Reactiva);
            Assert.AreEqual(9, f.Cantidad);
            Assert.AreEqual(ReglaSubidaStockAmazon.NOTA_REACTIVAR, f.Motivo);
            Assert.IsFalse(Unica(D("X", 0, 9)).Reactiva, "uno activo a 0 se sube como siempre");
            Assert.AreEqual(ReglaSubidaStockAmazon.MOTIVO_FBA, Unica(D("X", 0, 9, tipo: "Fba", estado: "Inactive")).Motivo);
            Assert.AreEqual(ReglaSubidaStockAmazon.MOTIVO_NO_EXISTE, Unica(D("X", 0, 9, origen: "ProductoNoExiste", estado: "Inactive")).Motivo);
        }

        [TestMethod]
        public void Inactivo_ConCantidadEnAmazon_NoSeSube()
        {
            FilaSubidaStockAmazon f = Unica(D("X", 5, 9, estado: "Inactive"));

            Assert.IsFalse(f.Subir || f.Reactiva);
            StringAssert.Contains(f.Motivo, "allí tiene 5");
            Assert.IsFalse(Unica(D("X", null, 9, estado: "Inactive")).Subir, "sin un 0 que conste, no");
            Assert.IsFalse(Unica(D("X", 0, 9, estado: "Incomplete")).Subir, "incompleto no es inactivo por falta de unidades");
        }

        [TestMethod]
        public void Inactivo_Con0Calculado_NoSeSube()
        {
            FilaSubidaStockAmazon f = Unica(D("X", 0, 0, estado: "Inactive"));

            Assert.IsFalse(f.Subir || f.Reactiva);
            StringAssert.Contains(f.Motivo, "no hay unidades para vender");
        }

        [TestMethod]
        public void SoloLosDeLaLista_SinMirarMayusculas_YConElSkuComoLoEscribeAmazon()
        {
            PlanSubidaStockAmazon plan = Plan(Sombra(D("ABC", 1, 5), D("OTRO", 1, 5)), P("abc", "NOESTA"));

            Assert.AreEqual(2, plan.Filas.Count);
            Assert.IsTrue(plan.Filas[0].Subir);
            Assert.AreEqual("ABC", plan.Filas[0].Sku);
            Assert.AreEqual(5, plan.Filas[0].Cantidad);
            Assert.AreEqual(ReglaSubidaStockAmazon.MOTIVO_NO_ESTA, plan.Filas[1].Motivo);
        }

        [TestMethod]
        public void DosListadosQueSoloCambianEnMayusculas_SoloElExacto()
        {
            ResultadoStockAmazonSombra sombra = Sombra(D("ABC", 1, 5), D("abc", 1, 5));

            Assert.AreEqual("abc", Plan(sombra, P("abc")).Filas.Single(f => f.Subir).Sku);
            Assert.AreEqual(ReglaSubidaStockAmazon.MOTIVO_AMBIGUO, Plan(sombra, P("Abc")).Filas.Single().Motivo);
        }

        [TestMethod]
        public void Cantidad_NegativaACero_ConTope_YSoloSiDifiere()
        {
            Assert.AreEqual(0, Unica(D("X", 5, -3)).Cantidad);
            Assert.AreEqual(999, Unica(D("X", 5, 5000)).Cantidad);
            Assert.IsFalse(Unica(D("X", 999, 5000)).Subir, "con el tope aplicado ya coincide: no se sube cada día");
            Assert.IsFalse(Unica(D("X", 7, 7)).Subir);
            Assert.IsFalse(Unica(D("X", null, 0)).Subir, "sin cantidad en Amazon es 0");
            Assert.IsTrue(Unica(D("X", null, 2)).Subir);
        }

        [TestMethod]
        public void Freno_MaximoPorPasada()
        {
            ParametrosSubidaStockAmazon p = P("A", "B", "C");
            p.MaximoPorPasada = 2;

            PlanSubidaStockAmazon plan = Plan(Sombra(D("A", 1, 2), D("B", 1, 2), D("C", 1, 2)), p);

            CollectionAssert.AreEqual(new[] { true, true, false }, plan.Filas.Select(f => f.Subir).ToList());
            StringAssert.Contains(plan.Filas[2].Motivo, "máximo de 2 SKU");
            Assert.IsNull(plan.MotivoGeneral);
        }

        [TestMethod]
        public void Freno_MasDeLaMitadACero_NoSeSubeNada()
        {
            PlanSubidaStockAmazon plan = Plan(Sombra(D("A", 4, 0), D("B", 4, 0), D("C", 4, 0), D("D", 1, 2), D("E", 1, 2)), P("A", "B", "C", "D", "E"));

            Assert.IsFalse(plan.Filas.Any(f => f.Subir), "tampoco los que subían");
            StringAssert.Contains(plan.MotivoGeneral, "Bajarían a 0 de golpe 3 de 5 SKU");
            Assert.AreEqual(plan.MotivoGeneral, plan.Filas[3].Motivo);
            Assert.AreEqual(2, plan.Filas[3].Cantidad, "se sigue viendo lo que se habría subido");
        }

        [TestMethod]
        public void Freno_NoSaltaConDosNiConLaMitadJusta_YNoCuentaLosQueNuncaSeSuben()
        {
            Assert.IsNull(Plan(Sombra(D("A", 4, 0), D("B", 4, 0)), P("A", "B")).MotivoGeneral, "dos no bastan");
            Assert.IsNull(Plan(Sombra(D("A", 4, 0), D("B", 4, 0), D("C", 4, 0), D("D", 1, 1), D("E", 1, 1), D("F", 1, 1)), P("A", "B", "C", "D", "E", "F")).MotivoGeneral);
            Assert.IsNotNull(Plan(Sombra(D("A", 4, 0), D("B", 4, 0), D("C", 4, 0), D("D", 1, 1), D("F1", 1, 1, "Fba"), D("F2", 1, 1, "Fba")),
                P("A", "B", "C", "D", "F1", "F2")).MotivoGeneral, "3 de los 4 que se saben calcular");
            Assert.IsNull(Plan(Sombra(D("A", 0, 0), D("B", 0, 0), D("C", 0, 0)), P("A", "B", "C")).MotivoGeneral, "ya estaban a 0");
        }

        [TestMethod]
        public void InformeViejoOSinFecha_NoSeSubeNada()
        {
            ResultadoStockAmazonSombra sombra = Sombra(D("A", 1, 2));
            sombra.FechaInformeAmazonUtc = Ahora.ToUniversalTime().AddHours(-6.1);
            StringAssert.Contains(Plan(sombra, P("A")).MotivoGeneral, "más de 6 horas");
            Assert.IsFalse(Plan(sombra, P("A")).Filas.Single().Subir);

            sombra.FechaInformeAmazonUtc = Ahora.ToUniversalTime().AddHours(-5.9);
            Assert.IsTrue(Plan(sombra, P("A")).Filas.Single().Subir);
            sombra.FechaInformeAmazonUtc = Ahora.AddMinutes(-5); // Kind Local: el «+00:00» de Amazon leído por Json.NET
            Assert.IsTrue(Plan(sombra, P("A")).Filas.Single().Subir);
            sombra.FechaInformeAmazonUtc = null;
            Assert.IsFalse(Plan(sombra, P("A")).Filas.Single().Subir);
        }

        [TestMethod]
        public void SinCalculoOSinLista_NoSeSubeNada()
        {
            Assert.AreEqual(ReglaSubidaStockAmazon.MOTIVO_SIN_CALCULO, Plan(null, P("A")).MotivoGeneral);
            Assert.AreEqual(ReglaSubidaStockAmazon.MOTIVO_SIN_CALCULO, Plan(Sombra(), P("A")).Filas.Single().Motivo);
            Assert.AreEqual(ReglaSubidaStockAmazon.MOTIVO_LISTA_VACIA, Plan(Sombra(D("A", 1, 2)), P()).MotivoGeneral);
        }

        // --- Comprobación del día siguiente ---

        private static SubidaPorVerificarStockAmazon S(int id, string sku, int cantidad, DateTime? fecha = null)
            => new SubidaPorVerificarStockAmazon { Id = id, Sku = sku, CantidadSubida = cantidad, Fecha = DateTime.SpecifyKind(fecha ?? Ahora.AddDays(-1), DateTimeKind.Unspecified) };

        [TestMethod]
        public void Verificar_AplicadaNoAplicadaYSinComparar()
        {
            List<ComprobacionSubidaStockAmazon> r = ReglaSubidaStockAmazon.Verificar(
                new[] { S(1, "BIEN", 5), S(2, "MAL", 5), S(3, "CAMBIO", 5), S(4, "FUERA", 5), S(5, "MAL", 9, Ahora.AddDays(-2)), S(6, "TOPE", 999), S(7, "HOY", 5, Ahora) },
                Sombra(D("BIEN", 5, 5), D("MAL", 1, 5), D("CAMBIO", 1, 4), D("TOPE", 3, 5000), D("HOY", 1, 5)), 999);

            string De(int id) => r.SingleOrDefault(c => c.Subida.Id == id)?.Verificacion.ToString();
            Assert.AreEqual("Aplicada", De(1));
            Assert.AreEqual("NoAplicada", De(2));
            Assert.AreEqual("SinComparar", De(3), "nuestro cálculo ya no es el que se subió");
            Assert.AreEqual("SinComparar", De(4));
            Assert.AreEqual("SinComparar", De(5), "hay otra subida posterior del mismo SKU");
            Assert.AreEqual("NoAplicada", De(6), "el tope no es un cambio del cálculo");
            Assert.IsNull(De(7), "el informe es anterior a la subida: se queda por comprobar");
        }

        [TestMethod]
        public void Verificar_Reactivacion_SiSigueInactivoOA0_NoAplicadaConSuMotivo()
        {
            var subidas = new[] { S(1, "CERO", 5), S(2, "INACTIVO", 5), S(3, "BIEN", 5), S(4, "VENDIDO", 5), S(5, "CAMBIO", 5) };
            foreach (SubidaPorVerificarStockAmazon s in subidas)
            {
                s.Reactiva = true;
            }

            List<ComprobacionSubidaStockAmazon> r = ReglaSubidaStockAmazon.Verificar(subidas, Sombra(D("CERO", 0, 5, estado: "Inactive"),
                D("INACTIVO", 5, 5, estado: "Inactive"), D("BIEN", 5, 5), D("VENDIDO", 0, 0, estado: "Inactive"), D("CAMBIO", 0, 4, estado: "Inactive")), 999);

            CollectionAssert.AreEqual(new[] { "NoAplicada", "NoAplicada", "Aplicada", "SinComparar", "NoAplicada" }, r.Select(c => c.Verificacion.ToString()).ToList());
            StringAssert.Contains(r[0].Motivo, "inactivo por otra causa");
            StringAssert.Contains(r[1].Motivo, "Seller Central");
            Assert.IsTrue(r[2].Motivo == null && r[3].Motivo == null);
        }

        // --- Servicio ---

        private readonly IAmazonListadosGateway amazon = A.Fake<IAmazonListadosGateway>();
        private readonly IRepositorioSubidaStockAmazon repositorio = A.Fake<IRepositorioSubidaStockAmazon>();
        private readonly List<string> orden = new List<string>();
        private readonly List<RastroSubidaStockAmazon> apuntadas = new List<RastroSubidaStockAmazon>();

        [TestInitialize]
        public void Inicializar()
        {
            A.CallTo(() => repositorio.TablaExiste()).Returns(true);
            A.CallTo(() => repositorio.Apuntar(A<RastroSubidaStockAmazon>._)).ReturnsLazily((RastroSubidaStockAmazon f) =>
            {
                orden.Add("apuntar " + f.Sku);
                apuntadas.Add(f);
                return apuntadas.Count;
            });
            A.CallTo(() => repositorio.LeerPorVerificar(A<DateTime>._)).Returns(new List<SubidaPorVerificarStockAmazon>());
            A.CallTo(() => amazon.LeerAsync(A<string>._)).Returns(new FichaListadoAmazon { ProductType = "BEAUTY", Canales = { "DEFAULT" } });
            A.CallTo(() => amazon.CambiarCantidadAsync(A<string>._, A<string>._, A<int>._, A<bool>._)).ReturnsLazily((string sku, string tipo, int n, bool ensayo) =>
            {
                orden.Add("subir " + sku);
                return Task.FromResult(new RespuestaCambioListadoAmazon { Estado = ensayo ? "VALID" : "ACCEPTED", SubmissionId = "s-" + sku });
            });
        }

        private ServicioSubidaStockAmazon Servicio() => new ServicioSubidaStockAmazon(amazon, repositorio, () => Ahora, _ => Task.CompletedTask);

        private void NadaHaciaAmazon() => A.CallTo(amazon).MustNotHaveHappened();

        [TestMethod]
        public async Task Encendido_SubeSoloLoQueToca_LoApuntaAntes_YGuardaLaRespuesta()
        {
            InformeSubidaStockAmazon i = await Servicio().EjecutarAsync(Sombra(D("A", 1, 5), D("B", 3, 3), D("FUERA", 1, 9)), P("A", "B"), "Job", true);

            A.CallTo(() => amazon.CambiarCantidadAsync("A", "BEAUTY", 5, false)).MustHaveHappenedOnceExactly();
            A.CallTo(() => amazon.CambiarCantidadAsync(A<string>._, A<string>._, A<int>._, A<bool>._)).MustHaveHappenedOnceExactly();
            CollectionAssert.AreEqual(new[] { "apuntar A", "subir A", "apuntar B" }, orden);
            A.CallTo(() => repositorio.Completar(1, "Aceptada", null, A<string>._, "s-A")).MustHaveHappenedOnceExactly();
            Assert.AreEqual("Real", apuntadas[0].Modo);
            Assert.AreEqual("NoSubida", apuntadas[1].Resultado);
            Assert.IsFalse(i.EsEnsayo);
            Assert.AreEqual("A", i.Aceptadas.Single().Sku);
        }

        [TestMethod]
        public async Task Ensayo_SoloEnModoDeValidacion_YQuedaApuntadoComoEnsayo()
        {
            ParametrosSubidaStockAmazon p = P("A");
            p.Modo = ModoSubidaStockAmazon.Ensayo;

            InformeSubidaStockAmazon i = await Servicio().EjecutarAsync(Sombra(D("A", 1, 5)), p, "Job", true);

            A.CallTo(() => amazon.CambiarCantidadAsync("A", "BEAUTY", 5, true)).MustHaveHappenedOnceExactly();
            A.CallTo(() => amazon.CambiarCantidadAsync(A<string>._, A<string>._, A<int>._, false)).MustNotHaveHappened();
            Assert.AreEqual("Ensayo", apuntadas.Single().Modo);
            Assert.IsTrue(i.EsEnsayo);
            Assert.AreEqual(1, i.Aceptadas.Count());
        }

        [TestMethod]
        public async Task Apagado_NiAmazonNiBaseDeDatos()
        {
            ParametrosSubidaStockAmazon p = P("A");
            p.Modo = ModoSubidaStockAmazon.Apagado;

            Assert.IsNull(await Servicio().EjecutarAsync(Sombra(D("A", 1, 5)), p, "Job", true));
            NadaHaciaAmazon();
            A.CallTo(repositorio).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task SinTabla_NoSeSubeNada_YSeDice()
        {
            A.CallTo(() => repositorio.TablaExiste()).Returns(false);

            InformeSubidaStockAmazon i = await Servicio().EjecutarAsync(Sombra(D("A", 1, 5)), P("A"), "Job", true);

            Assert.AreEqual(ServicioSubidaStockAmazon.MOTIVO_SIN_TABLA, i.MotivoGeneral);
            Assert.AreEqual(ServicioSubidaStockAmazon.MOTIVO_SIN_TABLA, i.Filas.Single().Motivo);
            NadaHaciaAmazon();
        }

        [TestMethod]
        public async Task FrenoEInformeViejo_NoLlamanAAmazon_YQuedanApuntados()
        {
            InformeSubidaStockAmazon freno = await Servicio().EjecutarAsync(Sombra(D("A", 1, 0), D("B", 1, 0), D("C", 1, 0)), P("A", "B", "C"), "Job", true);
            ResultadoStockAmazonSombra viejo = Sombra(D("A", 1, 5));
            viejo.FechaInformeAmazonUtc = Ahora.ToUniversalTime().AddHours(-10);
            InformeSubidaStockAmazon informeViejo = await Servicio().EjecutarAsync(viejo, P("A"), "Job", true);

            NadaHaciaAmazon();
            Assert.IsNotNull(freno.MotivoGeneral);
            Assert.IsNotNull(informeViejo.MotivoGeneral);
            Assert.AreEqual(4, apuntadas.Count(f => f.Resultado == "NoSubida"));
        }

        [TestMethod]
        public async Task SinPoderApuntar_NoSeSube_YSePara()
        {
            A.CallTo(() => repositorio.Apuntar(A<RastroSubidaStockAmazon>._)).Throws(new InvalidOperationException("sin BD"));

            InformeSubidaStockAmazon i = await Servicio().EjecutarAsync(Sombra(D("A", 1, 5), D("B", 1, 5)), P("A", "B"), "Job", true);

            NadaHaciaAmazon();
            Assert.IsNotNull(i.MotivoGeneral);
            Assert.IsTrue(i.Filas.All(f => f.Resultado == "NoSubida" && f.Motivo != null));
        }

        [TestMethod]
        public async Task Un403_LoExplica_YNoSigueConLosDemas()
        {
            A.CallTo(() => amazon.CambiarCantidadAsync(A<string>._, A<string>._, A<int>._, A<bool>._)).Throws(new AmazonSpApiException(403, "{\"errors\":[]}", "Error"));

            InformeSubidaStockAmazon i = await Servicio().EjecutarAsync(Sombra(D("A", 1, 5), D("B", 1, 5)), P("A", "B"), "Job", true);

            A.CallTo(() => amazon.CambiarCantidadAsync(A<string>._, A<string>._, A<int>._, A<bool>._)).MustHaveHappenedOnceExactly();
            Assert.IsTrue(i.SinPermiso);
            Assert.AreEqual("Error", i.Filas[0].Resultado);
            Assert.AreEqual("NoSubida", i.Filas[1].Resultado);
            Assert.AreEqual(2, apuntadas.Count, "el que no se ha intentado también queda apuntado");
            StringAssert.Contains(SubidaStockAmazonJobsService.Resumen(i), "Product Listing");
            StringAssert.Contains(SubidaStockAmazonJobsService.Resumen(i), "Seller Central");
        }

        [TestMethod]
        public async Task Rechazada_ConLosAvisosDeAmazon_YSigueConLosDemas()
        {
            A.CallTo(() => amazon.CambiarCantidadAsync("A", A<string>._, A<int>._, A<bool>._))
                .Returns(new RespuestaCambioListadoAmazon { Estado = "INVALID", Avisos = "ERROR 9: Mal" });

            InformeSubidaStockAmazon i = await Servicio().EjecutarAsync(Sombra(D("A", 1, 5), D("B", 1, 5)), P("A", "B"), "Job", true);

            Assert.AreEqual("Rechazada", i.Filas[0].Resultado);
            StringAssert.Contains(i.Filas[0].Motivo, "ERROR 9: Mal");
            Assert.AreEqual("Aceptada", i.Filas[1].Resultado);
        }

        [TestMethod]
        public async Task FbaEnVivo_OSinTipoDeProducto_NoSeEscribe()
        {
            A.CallTo(() => amazon.LeerAsync("A")).Returns(new FichaListadoAmazon { ProductType = "BEAUTY", Canales = { "AMAZON_EU" } });
            A.CallTo(() => amazon.LeerAsync("B")).Returns(new FichaListadoAmazon { Canales = { "DEFAULT" } });

            InformeSubidaStockAmazon i = await Servicio().EjecutarAsync(Sombra(D("A", 1, 5), D("B", 1, 5)), P("A", "B"), "Job", true);

            A.CallTo(() => amazon.CambiarCantidadAsync(A<string>._, A<string>._, A<int>._, A<bool>._)).MustNotHaveHappened();
            Assert.AreEqual(ReglaSubidaStockAmazon.MOTIVO_FBA, i.Filas[0].Motivo);
            Assert.AreEqual("Error", i.Filas[1].Resultado);
        }

        [TestMethod]
        public async Task SinRespuesta_DiceQueNoConsta_YALosTresSeguidosSePara()
        {
            A.CallTo(() => amazon.CambiarCantidadAsync(A<string>._, A<string>._, A<int>._, A<bool>._)).Throws(new TaskCanceledException());

            InformeSubidaStockAmazon i = await Servicio().EjecutarAsync(Sombra(D("A", 1, 5), D("B", 1, 5), D("C", 1, 5), D("D", 1, 5)), P("A", "B", "C", "D"), "Job", true);

            Assert.AreEqual(ServicioSubidaStockAmazon.MOTIVO_SIN_RESPUESTA, i.Filas[0].Motivo);
            Assert.AreEqual("NoSubida", i.Filas[3].Resultado);
            StringAssert.Contains(i.MotivoGeneral, "3 veces seguidas");
        }

        [TestMethod]
        public async Task UnEnsayoContestadoComoSubidaReal_EsUnError()
        {
            A.CallTo(() => amazon.CambiarCantidadAsync("A", A<string>._, A<int>._, true)).Returns(new RespuestaCambioListadoAmazon { Estado = "ACCEPTED" });
            ParametrosSubidaStockAmazon p = P("A");
            p.Modo = ModoSubidaStockAmazon.Ensayo;

            Assert.AreEqual("Error", (await Servicio().EjecutarAsync(Sombra(D("A", 1, 5)), p, "Job", true)).Filas.Single().Resultado);
        }

        [TestMethod]
        public async Task LoQueNoSeAplico_SeMarca_YSeSubeUnaSolaVezMas()
        {
            A.CallTo(() => repositorio.LeerPorVerificar(A<DateTime>._)).Returns(new List<SubidaPorVerificarStockAmazon> { S(77, "A", 5) });

            InformeSubidaStockAmazon i = await Servicio().EjecutarAsync(Sombra(D("A", 1, 5)), P("A"), "Job", true);

            A.CallTo(() => repositorio.Verificar(77, "NoAplicada", null, Ahora)).MustHaveHappenedOnceExactly();
            Assert.AreEqual(77, i.NoAplicadas.Single().Subida.Id);
            A.CallTo(() => amazon.CambiarCantidadAsync("A", A<string>._, A<int>._, false)).MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public async Task Reactivacion_SeDistingueEnElRastroYEnElCorreo_YSeSubeUnaVez()
        {
            SubidaPorVerificarStockAmazon anterior = S(77, "A", 5);
            anterior.Reactiva = true;
            A.CallTo(() => repositorio.LeerPorVerificar(A<DateTime>._)).Returns(new List<SubidaPorVerificarStockAmazon> { anterior });

            InformeSubidaStockAmazon i = await Servicio().EjecutarAsync(Sombra(D("A", 0, 5, estado: "Inactive")), P("A"), "Job", true);

            A.CallTo(() => amazon.CambiarCantidadAsync(A<string>._, A<string>._, A<int>._, A<bool>._)).MustHaveHappenedOnceExactly();
            Assert.IsTrue(apuntadas.Single().Reactiva);
            A.CallTo(() => repositorio.Completar(1, "Aceptada", ReglaSubidaStockAmazon.NOTA_REACTIVAR, A<string>._, A<string>._)).MustHaveHappenedOnceExactly();
            A.CallTo(() => repositorio.Verificar(77, "NoAplicada", A<string>.That.Contains("por otra causa"), Ahora)).MustHaveHappenedOnceExactly();
            string html = Correo(i);
            StringAssert.Contains(html, System.Net.WebUtility.HtmlEncode(ReglaSubidaStockAmazon.NOTA_REACTIVAR));
            StringAssert.Contains(html, "no se han reactivado");
            Assert.IsFalse(html.Contains("Amazon aceptó estas subidas y no las tiene"));
            StringAssert.Contains(SubidaStockAmazonJobsService.Resumen(i), "por otra causa");
        }

        [TestMethod]
        public async Task Reactivacion_FbaEnVivo_NoSeEscribe_YSiLaPasadaSeParaQuedaSinSubir()
        {
            A.CallTo(() => amazon.LeerAsync("A")).Returns(new FichaListadoAmazon { ProductType = "BEAUTY", Canales = { "AMAZON_EU" } });
            A.CallTo(() => amazon.LeerAsync("B")).Throws(new AmazonSpApiException(403, "{}", "Error"));

            InformeSubidaStockAmazon i = await Servicio().EjecutarAsync(Sombra(D("A", 0, 5, estado: "Inactive"), D("B", 0, 5, estado: "Inactive"),
                D("C", 0, 5, estado: "Inactive")), P("A", "B", "C"), "Job", true);

            A.CallTo(() => amazon.CambiarCantidadAsync(A<string>._, A<string>._, A<int>._, A<bool>._)).MustNotHaveHappened();
            StringAssert.Contains(i.Filas[0].Motivo, ReglaSubidaStockAmazon.MOTIVO_FBA);
            Assert.AreEqual("Error", i.Filas[1].Resultado);
            Assert.IsFalse(i.Filas[2].Subir);
            Assert.AreEqual(ServicioSubidaStockAmazon.MOTIVO_SIN_PERMISO, i.Filas[2].Motivo);
        }

        // --- Job ---

        private static ILectorParametrosUsuario Lector(string modo, string skus, string tope = null, string maximo = null, string porcentaje = null, string horas = null)
        {
            var lector = A.Fake<ILectorParametrosUsuario>();
            void Vale(string clave, string valor) => A.CallTo(() => lector.LeerParametroSinDefecto("1", "(defecto)", clave)).Returns(valor);
            Vale(ParametrosSubidaStockAmazon.CLAVE, modo);
            Vale(ParametrosSubidaStockAmazon.CLAVE_SKUS, skus);
            Vale(ParametrosSubidaStockAmazon.CLAVE_TOPE, tope);
            Vale(ParametrosSubidaStockAmazon.CLAVE_MAXIMO, maximo);
            Vale(ParametrosSubidaStockAmazon.CLAVE_PORCENTAJE, porcentaje);
            Vale(ParametrosSubidaStockAmazon.CLAVE_HORAS, horas);
            return lector;
        }

        [TestMethod]
        public async Task Job_ApagadoNoRegistraNada_EncendidoUnaEntradaPorPasada_YUnFalloNoSaleFuera()
        {
            var elmah = new List<string>();
            Assert.IsNull(await SubidaStockAmazonJobsService.TrasLaSombra(Sombra(D("A", 1, 5)), Lector(null, "A"), Servicio, e => elmah.Add(e.Message)));
            Assert.AreEqual(0, elmah.Count);

            Assert.IsNotNull(await SubidaStockAmazonJobsService.TrasLaSombra(Sombra(D("A", 1, 5)), Lector("Encendido", "A"), Servicio, e => elmah.Add(e.Message)));
            StringAssert.StartsWith(elmah.Single(), "[Subida de stock a Amazon] SUBIDA REAL");
            StringAssert.Contains(elmah.Single(), "A: 1 → 5 Aceptada");

            elmah.Clear();
            InformeSubidaStockAmazon roto = await SubidaStockAmazonJobsService.TrasLaSombra(Sombra(), Lector("Encendido", "A"), () => throw new Exception("caída"), e => elmah.Add(e.Message));
            Assert.IsNotNull(roto.MotivoGeneral);
            StringAssert.Contains(elmah.Single(), "caída");
        }

        [TestMethod]
        public async Task EnsayoAMano_NuncaSubeDeVerdad_AunqueElInterruptorEsteEncendido_NiMarcaVerificaciones()
        {
            InformeSubidaStockAmazon i = await SubidaStockAmazonJobsService.Ensayar(Sombra(D("A", 1, 5)), Lector("Encendido", "A"), Servicio, "Carlos", _ => { });

            Assert.IsTrue(i.EsEnsayo);
            A.CallTo(() => amazon.CambiarCantidadAsync(A<string>._, A<string>._, A<int>._, false)).MustNotHaveHappened();
            A.CallTo(() => repositorio.LeerPorVerificar(A<DateTime>._)).MustNotHaveHappened();
            Assert.AreEqual("Carlos", apuntadas.Single().Usuario);
        }

        [TestMethod]
        public void SombraFallida_SoloSeDiceConLaSubidaEncendida()
        {
            var elmah = new List<string>();
            SubidaStockAmazonJobsService.SombraFallida(Lector("Apagado", "A"), e => elmah.Add(e.Message));
            Assert.AreEqual(0, elmah.Count);
            SubidaStockAmazonJobsService.SombraFallida(Lector("Encendido", "A"), e => elmah.Add(e.Message));
            StringAssert.Contains(elmah.Single(), "No se ha subido nada");
        }

        // --- Correo ---

        private static string Correo(InformeSubidaStockAmazon subida)
        {
            ResultadoStockAmazonSombra r = Sombra();
            r.Subida = subida;
            return ReglaCorreoStockAmazonSombra.Html(ReglaCorreoStockAmazonSombra.Modelo(r));
        }

        [TestMethod]
        public async Task Correo_Ensayo_LoDiceBienClaro_ConLasDosTablas_AlPrincipio()
        {
            ParametrosSubidaStockAmazon p = P("A", "KM");
            p.Modo = ModoSubidaStockAmazon.Ensayo;
            InformeSubidaStockAmazon i = await Servicio().EjecutarAsync(Sombra(D("A", 1, 5), D("KM", 35, 0, origen: "ProductoNoExiste")), p, "Job", true);

            string html = Correo(i);

            StringAssert.Contains(html, "ENSAYO: no se ha cambiado nada en Amazon");
            StringAssert.Contains(html, "2 SKU en la lista, 1 que Amazon aceptaría");
            StringAssert.Contains(html, "de 1 a 5");
            StringAssert.Contains(html, "Nombre A");
            StringAssert.Contains(html, System.Net.WebUtility.HtmlEncode(ReglaSubidaStockAmazon.MOTIVO_NO_EXISTE));
            Assert.IsTrue(html.IndexOf("Subida automática") < html.IndexOf("Calculado el"));
            Assert.IsFalse(html.Contains("€"), "sin precios ni márgenes");
        }

        [TestMethod]
        public async Task Correo_SubidaReal_YaNoDiceQueNoSubeNada_YSacaLasNoAplicadas()
        {
            A.CallTo(() => repositorio.LeerPorVerificar(A<DateTime>._)).Returns(new List<SubidaPorVerificarStockAmazon> { S(77, "A", 5) });
            string html = Correo(await Servicio().EjecutarAsync(Sombra(D("A", 1, 5)), P("A"), "Job", true));

            StringAssert.Contains(html, "Subida de verdad");
            StringAssert.Contains(html, "Amazon aceptó estas subidas y no las tiene");
            StringAssert.Contains(html, "04/01/2027");
            Assert.IsFalse(html.Contains("ENSAYO"));
            Assert.IsFalse(html.Contains("en sombra</strong> del stock"));
        }

        [TestMethod]
        public void Correo_Apagado_ElDeSiempre()
        {
            string html = Correo(null);
            Assert.IsFalse(html.Contains("Subida automática"));
            StringAssert.Contains(html, "no sube nada a Amazon");
        }
    }
}
