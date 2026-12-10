using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Controllers;
using NestoAPI.Infraestructure.Club;
using NestoAPI.Infraestructure.Vendedores;
using NestoAPI.Models;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Claims;
using System.Security.Principal;
using System.Web.Http;
using System.Web.Http.Results;

namespace NestoAPI.Tests.Infrastructure.Club
{
    /// <summary>
    /// NestoAPI#918 (Carlos 10/12/26): «Mi club» de la app de clientes, GET api/Club/MiClub. Contrato con la app (MiClubModel de TNV),
    /// club apagado, sin nivel, cerca de Oro, suspendida, cada beneficio (importe 0 y fallo), total, equivalentes y seguridad.
    /// Datos inventados.
    /// </summary>
    [TestClass]
    public class MiClubTests
    {
        private static readonly DateTime HOY = new DateTime(2027, 2, 10, 9, 0, 0);

        [TestInitialize]
        public void Inicializar()
        {
            ServicioClub.Invalidar();
            ServicioMiClub.Invalidar();
        }

        [TestCleanup]
        public void Limpiar()
        {
            ServicioClub.Invalidar();
            ServicioMiClub.Invalidar();
        }

        // ------------------------------------------------------------------ ayudas

        private static ClientaMiClub Socia(NivelClub nivel = NivelClub.Oro, params string[] fichas) => new ClientaMiClub
        {
            Empresa = "1",
            Hoy = HOY.Date,
            Vigente = true,
            Sabido = true,
            Nivel = nivel,
            Titular = "37283",
            Fichas = fichas.Length == 0 ? new List<string> { "37283" } : fichas.ToList(),
            MiembroDesde = new DateTime(2026, 12, 18),
            Vendedor = "JGP",
            NombreVendedor = "LAURA PRUEBA"
        };

        private sealed class BeneficioFijo : ICalculoBeneficioClub
        {
            private readonly Func<ContextoBeneficiosClub, BeneficioMiClubDTO> calcular;
            public BeneficioFijo(string clave, Func<ContextoBeneficiosClub, BeneficioMiClubDTO> calcular) { Clave = clave; this.calcular = calcular; }
            public string Clave { get; }
            public int Llamadas;
            public ContextoBeneficiosClub Ultimo;
            public BeneficioMiClubDTO Calcular(ContextoBeneficiosClub contexto) { Llamadas++; Ultimo = contexto; return calcular(contexto); }
        }

        private static (ServicioMiClub Servicio, ILectorMiClub Lector, List<Exception> Errores) Servicio(ClientaMiClub clienta,
            params ICalculoBeneficioClub[] calculos)
        {
            IFuenteMiClub fuente = A.Fake<IFuenteMiClub>();
            A.CallTo(() => fuente.LeerClientaMiClub(A<string>._, A<string>._)).Returns(clienta);
            ILectorMiClub lector = A.Fake<ILectorMiClub>();
            A.CallTo(() => lector.LeerVendedor(A<string>._, A<string>._)).Returns(new VendedorMiClubDTO { Nombre = "Laura Prueba", Correo = "laura@ejemplo.es" });
            var errores = new List<Exception>();
            IEnumerable<ICalculoBeneficioClub> lista = calculos.Length == 0 ? ServicioMiClub.Beneficios(lector) : calculos;
            return (new ServicioMiClub(fuente, lector, lista, errores.Add), lector, errores);
        }

        private static IRepositorioClub Repo(bool activo = true, bool tablas = true, DateTime? impagado = null)
        {
            IRepositorioClub repo = A.Fake<IRepositorioClub>();
            A.CallTo(() => repo.ExistenTablas()).Returns(tablas);
            A.CallTo(() => repo.LeerParametros(A<string>._)).Returns(new Dictionary<string, string> { ["Club.Activo"] = activo ? "1" : "0" });
            A.CallTo(() => repo.LeerMiembros(A<string>._)).Returns(new List<MiembroClub>
            {
                new MiembroClub { Empresa = "1", Cliente = "37283", Nivel = NivelClub.Platino, Desde = new DateTime(2026, 12, 18) }
            });
            A.CallTo(() => repo.LeerUltimaFoto(A<string>._)).Returns(new FotoClub
            {
                Id = 1,
                Empresa = "1",
                Fecha = HOY.Date,
                Filas = new List<FotoClientaClub>
                {
                    new FotoClientaClub { Cliente = "37283", Fichas = new List<string> { "37283", "42178" }, Compras12Meses = 6000m, Vendedor = "JGP", NombreVendedor = "LAURA PRUEBA" },
                    new FotoClientaClub { Cliente = "50001", Fichas = new List<string> { "50001" }, Compras12Meses = 2100m, Vendedor = "TEL", NombreVendedor = "MARTA PRUEBA" },
                    new FotoClientaClub { Cliente = "50002", Fichas = new List<string> { "50002" }, Compras12Meses = 900m, Vendedor = "TEL" }
                }
            });
            A.CallTo(() => repo.LeerImpagadoSinLiquidar(A<string>._, A<IEnumerable<string>>._, A<DateTime>._)).Returns(impagado);
            return repo;
        }

        private static ServicioClub Club(IRepositorioClub repo, DateTime? ahora = null) =>
            new ServicioClub(() => repo, e => new Dictionary<string, string>(), () => ahora ?? HOY, ex => { });

        private static ServicioMiClub MiClubDe(ServicioClub club, ILectorMiClub lector) => new ServicioMiClub(club, lector, ServicioMiClub.Beneficios(lector), ex => { });

        // ------------------------------------------------------------------ contrato

        [TestMethod]
        public void Contrato_JsonConLosNombresYTiposQueLeeLaApp()
        {
            (ServicioMiClub servicio, ILectorMiClub lector, _) = Servicio(Socia());
            A.CallTo(() => lector.LeerPortesCondonados(A<string>._, A<IReadOnlyCollection<string>>._, A<DateTime>._, A<DateTime>._)).Returns((84m, 7));

            MiClubDTO dto = servicio.Leer("1", "37283");
            JObject json = JObject.Parse(JsonConvert.SerializeObject(dto, new JsonSerializerSettings { PreserveReferencesHandling = PreserveReferencesHandling.Objects }));

            CollectionAssert.IsSubsetOf(new[] { "EnVigor", "Nivel", "CercaDeOro", "Suspendido", "AvisoImpagado", "MiembroDesde", "Vendedor",
                "Beneficios", "TotalBeneficios", "Anio" }, json.Properties().Select(p => p.Name).ToList());
            Assert.AreEqual(JTokenType.Boolean, json["EnVigor"].Type);
            Assert.AreEqual("Oro", (string)json["Nivel"]);
            Assert.AreEqual("2027-01-01", (string)json["MiembroDesde"], "texto yyyy-MM-dd, nunca antes de la fecha de vigor");
            Assert.AreEqual(JTokenType.Float, json["TotalBeneficios"].Type);
            Assert.AreEqual(84m, (decimal)json["TotalBeneficios"]);
            Assert.AreEqual(2027, (int)json["Anio"]);
            CollectionAssert.IsSubsetOf(new[] { "Nombre", "Telefono", "Correo" }, ((JObject)json["Vendedor"]).Properties().Select(p => p.Name).ToList());
            JObject beneficio = (JObject)json["Beneficios"][0];
            CollectionAssert.IsSubsetOf(new[] { "Clave", "Texto", "Importe", "Detalle" }, beneficio.Properties().Select(p => p.Name).ToList());
            Assert.AreEqual("Portes", (string)beneficio["Clave"]);
            Assert.AreEqual("Se ha ahorrado ya 84,00 € en portes", (string)beneficio["Texto"]);
            Assert.AreEqual(84m, (decimal)beneficio["Importe"]);
            Assert.AreEqual("En 7 pedidos de la tienda online (importes sin IVA).", (string)beneficio["Detalle"]);
        }

        [TestMethod]
        public void Contrato_SinClub_EnVigorFalseYListaVacia()
        {
            MiClubDTO dto = ReglaMiClub.SinClub();
            JObject json = JObject.Parse(JsonConvert.SerializeObject(dto));

            Assert.IsFalse((bool)json["EnVigor"]);
            Assert.AreEqual(string.Empty, (string)json["Nivel"]);
            Assert.AreEqual(0, ((JArray)json["Beneficios"]).Count);
            Assert.AreEqual(0m, (decimal)json["TotalBeneficios"]);
            Assert.AreEqual(JTokenType.Null, json["Anio"].Type);
        }

        // ------------------------------------------------------------------ sin club

        [TestMethod]
        public void ClubApagado_SinClubYSinConsultas()
        {
            ILectorMiClub lector = A.Fake<ILectorMiClub>();

            MiClubDTO dto = MiClubDe(Club(Repo(activo: false)), lector).Leer("1", "37283");

            Assert.IsFalse(dto.EnVigor);
            Assert.AreEqual(string.Empty, dto.Nivel);
            Assert.AreEqual(0, dto.Beneficios.Count);
            A.CallTo(lector).MustNotHaveHappened();
        }

        [TestMethod]
        public void AntesDeLaFechaDeVigor_SinClub()
        {
            ILectorMiClub lector = A.Fake<ILectorMiClub>();

            MiClubDTO dto = MiClubDe(Club(Repo(), new DateTime(2026, 12, 31)), lector).Leer("1", "37283");

            Assert.IsFalse(dto.EnVigor);
            A.CallTo(lector).MustNotHaveHappened();
        }

        [TestMethod]
        public void SinTablas_SinClub()
        {
            MiClubDTO dto = MiClubDe(Club(Repo(tablas: false)), A.Fake<ILectorMiClub>()).Leer("1", "37283");

            Assert.IsFalse(dto.EnVigor);
        }

        [TestMethod]
        public void SiLaFuenteFalla_SinClubYAElmah()
        {
            IFuenteMiClub fuente = A.Fake<IFuenteMiClub>();
            A.CallTo(() => fuente.LeerClientaMiClub(A<string>._, A<string>._)).Throws(new InvalidOperationException("sin BD"));
            var errores = new List<Exception>();

            MiClubDTO dto = new ServicioMiClub(fuente, A.Fake<ILectorMiClub>(), new ICalculoBeneficioClub[0], errores.Add).Leer("1", "37283");

            Assert.IsFalse(dto.EnVigor);
            Assert.AreEqual(1, errores.Count);
            StringAssert.Contains(errores[0].Message, "sin BD");
        }

        // ------------------------------------------------------------------ sin nivel y cerca de Oro

        [TestMethod]
        public void SinNivel_EnVigorSinNadaMasYSinConsultas()
        {
            ILectorMiClub lector = A.Fake<ILectorMiClub>();

            MiClubDTO dto = MiClubDe(Club(Repo()), lector).Leer("1", "50002");

            Assert.IsTrue(dto.EnVigor);
            Assert.AreEqual(string.Empty, dto.Nivel);
            Assert.IsFalse(dto.CercaDeOro);
            Assert.IsNull(dto.Vendedor);
            Assert.AreEqual(0, dto.Beneficios.Count);
            Assert.IsNull(dto.Anio);
            A.CallTo(lector).MustNotHaveHappened();
        }

        [TestMethod]
        public void CercaDeOro_ConSuVendedorYSinBeneficios()
        {
            ILectorMiClub lector = A.Fake<ILectorMiClub>();
            A.CallTo(() => lector.LeerVendedor("1", "TEL")).Returns(new VendedorMiClubDTO { Nombre = "Marta Prueba", Correo = "marta@ejemplo.es" });

            MiClubDTO dto = MiClubDe(Club(Repo()), lector).Leer("1", "50001");

            Assert.IsTrue(dto.EnVigor);
            Assert.AreEqual(string.Empty, dto.Nivel);
            Assert.IsTrue(dto.CercaDeOro);
            Assert.AreEqual("marta@ejemplo.es", dto.Vendedor.Correo);
            Assert.AreEqual(0, dto.Beneficios.Count);
            A.CallTo(() => lector.LeerPortesCondonados(A<string>._, A<IReadOnlyCollection<string>>._, A<DateTime>._, A<DateTime>._)).MustNotHaveHappened();
        }

        // ------------------------------------------------------------------ socia, suspendida y avisos

        [TestMethod]
        public void Socia_PorUnaFichaEquivalente_SumaTodasSusFichasEnElAnio()
        {
            ILectorMiClub lector = A.Fake<ILectorMiClub>();
            A.CallTo(() => lector.LeerPortesCondonados(A<string>._, A<IReadOnlyCollection<string>>._, A<DateTime>._, A<DateTime>._)).Returns((12.5m, 2));
            A.CallTo(() => lector.LeerVendedor(A<string>._, A<string>._)).Returns(new VendedorMiClubDTO { Correo = "laura@ejemplo.es" });

            MiClubDTO dto = MiClubDe(Club(Repo()), lector).Leer("1", "42178");

            Assert.AreEqual("Platino", dto.Nivel);
            Assert.IsFalse(dto.Suspendido);
            Assert.IsNull(dto.AvisoImpagado);
            Assert.AreEqual("2027-01-01", dto.MiembroDesde);
            Assert.AreEqual("LAURA PRUEBA", dto.Vendedor.Nombre, "sin nombre en la tabla, el de la foto");
            Assert.IsNull(dto.Vendedor.Telefono);
            Assert.AreEqual(12.5m, dto.TotalBeneficios);
            Assert.AreEqual(2027, dto.Anio);
            A.CallTo(() => lector.LeerPortesCondonados("1",
                A<IReadOnlyCollection<string>>.That.Matches(f => f.Count == 2 && f.Contains("37283") && f.Contains("42178")),
                new DateTime(2027, 1, 1), new DateTime(2027, 2, 11))).MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public void Socia_Suspendida_NoPierdeElNivelYAvisoDeUsted()
        {
            MiClubDTO dto = MiClubDe(Club(Repo(impagado: new DateTime(2027, 1, 5))), A.Fake<ILectorMiClub>()).Leer("1", "37283");

            Assert.AreEqual("Platino", dto.Nivel);
            Assert.IsTrue(dto.Suspendido);
            StringAssert.Contains(dto.AvisoImpagado, "en pausa");
            StringAssert.Contains(dto.AvisoImpagado, "05/01/2027");
            StringAssert.Contains(dto.AvisoImpagado, "vendedor");
        }

        [TestMethod]
        public void Socia_ImpagadoAntesDeSuspender_AvisaConElDiaDeLaPausa()
        {
            MiClubDTO dto = MiClubDe(Club(Repo(impagado: new DateTime(2027, 1, 18))), A.Fake<ILectorMiClub>()).Leer("1", "37283");

            Assert.IsFalse(dto.Suspendido);
            Assert.AreEqual("Tiene un pago pendiente desde el 18/01/2027. Para continuar en el club es necesario resolverlo: si el 18/02/2027 " +
                "sigue sin resolverse, los beneficios del club quedarán en pausa hasta que se resuelva.", dto.AvisoImpagado);
        }

        // ------------------------------------------------------------------ aviso de impagados (regla de Carlos 10/12/26)

        private static ClientaMiClub ConImpagado(int diasSinLiquidar, int impagados, bool suspendido = false)
        {
            ClientaMiClub c = Socia();
            c.ImpagadoSinLiquidarDesde = HOY.Date.AddDays(-diasSinLiquidar);
            c.Impagados = impagados;
            c.Suspendido = suspendido;
            return c;
        }

        [TestMethod]
        public void AvisoImpagado_UnImpagadoVivo_DesdeElPrimerDia_AvisoGraveConElDiaDeLaPausa()
        {
            Assert.AreEqual("Tiene un pago pendiente desde el 10/02/2027. Para continuar en el club es necesario resolverlo: si el 13/03/2027 " +
                "sigue sin resolverse, los beneficios del club quedarán en pausa hasta que se resuelva.",
                ReglaMiClub.AvisoImpagado(ConImpagado(0, 1)), "el mismo día del impagado, no a los 20 días");
        }

        [TestMethod]
        public void AvisoImpagado_ImpagadoVivoDeHoyAunNoContadoEnLaFoto_CuentaComoUno()
        {
            string aviso = ReglaMiClub.AvisoImpagado(ConImpagado(0, 0));

            StringAssert.StartsWith(aviso, "Tiene un pago pendiente desde el 10/02/2027.");
            Assert.IsFalse(aviso.Contains("Ya lleva"));
        }

        [TestMethod]
        public void AvisoImpagado_EnPausa_LoDiceYNombraAlVendedor()
        {
            Assert.AreEqual("Tiene un pago pendiente desde el 01/01/2027 y sus beneficios del club están en pausa. Para continuar en el club es " +
                "necesario resolverlo; en cuanto quede resuelto, volverán a estar activos. Si tiene cualquier duda, póngase en contacto con su " +
                "vendedor o con Administración.", ReglaMiClub.AvisoImpagado(ConImpagado(40, 1, suspendido: true)));
        }

        [TestMethod]
        public void AvisoImpagado_VivoYMasDeUnoEnElPeriodo_CuantosYPermanenciaVinculada()
        {
            Assert.AreEqual("Tiene un pago pendiente desde el 31/01/2027. Para continuar en el club es necesario resolverlo: si el 03/03/2027 " +
                "sigue sin resolverse, los beneficios del club quedarán en pausa hasta que se resuelva. Ya lleva 2 impagados en los últimos " +
                "24 meses, y la permanencia en el club está vinculada a no tener impagados.", ReglaMiClub.AvisoImpagado(ConImpagado(10, 2)));

            StringAssert.Contains(ReglaMiClub.AvisoImpagado(ConImpagado(10, 4)), "Ya lleva 4 impagados en los últimos 24 meses, y la permanencia");
        }

        [TestMethod]
        public void AvisoImpagado_VivoYQuintoImpagado_AvisoSerio()
        {
            Assert.AreEqual("Tiene un pago pendiente desde el 31/01/2027. Para continuar en el club es necesario resolverlo: si el 03/03/2027 " +
                "sigue sin resolverse, los beneficios del club quedarán en pausa hasta que se resuelva. Ya lleva 5 impagados en los últimos " +
                "24 meses. La permanencia en el club está vinculada a no tener impagados: no puede haber ninguno más, o se revisará su " +
                "permanencia conforme a las normas del club.", ReglaMiClub.AvisoImpagado(ConImpagado(10, 5)));

            StringAssert.Contains(ReglaMiClub.AvisoImpagado(ConImpagado(10, 7)), "Ya lleva 7 impagados", "y más de 5, igual");
        }

        [TestMethod]
        public void AvisoImpagado_EnPausaYQuintoImpagado_SerioYLuegoElContacto()
        {
            Assert.AreEqual("Tiene un pago pendiente desde el 01/01/2027 y sus beneficios del club están en pausa. Para continuar en el club es " +
                "necesario resolverlo; en cuanto quede resuelto, volverán a estar activos. Ya lleva 5 impagados en los últimos 24 meses. " +
                "La permanencia en el club está vinculada a no tener impagados: no puede haber ninguno más, o se revisará su permanencia " +
                "conforme a las normas del club. Si tiene cualquier duda, póngase en contacto con su vendedor o con Administración.",
                ReglaMiClub.AvisoImpagado(ConImpagado(40, 5, suspendido: true)));
        }

        [TestMethod]
        public void AvisoImpagado_SinImpagadoVivo_SoloAvisaDesdeElQuinto()
        {
            ClientaMiClub cuatro = Socia();
            cuatro.Impagados = 4;
            Assert.IsNull(ReglaMiClub.AvisoImpagado(cuatro), "pagado: el aviso desaparece aunque haya tenido varios");

            ClientaMiClub uno = Socia();
            uno.Impagados = 1;
            Assert.IsNull(ReglaMiClub.AvisoImpagado(uno));

            ClientaMiClub cinco = Socia();
            cinco.Impagados = 5;
            Assert.AreEqual("En los últimos 24 meses ha tenido 5 impagados. La permanencia en el club está vinculada a no tener impagados: no " +
                "puede haber ninguno más, o se revisará su permanencia conforme a las normas del club.", ReglaMiClub.AvisoImpagado(cinco));

            Assert.IsNull(ReglaMiClub.AvisoImpagado(Socia()));
        }

        [TestMethod]
        public void AvisoImpagado_ElUmbralSerioSaleDelParametroDeSalida()
        {
            ClientaMiClub c = ConImpagado(3, 3);
            c.Parametros = new ParametrosClub { ImpagadosSalida = 4, MesesImpagados = 12 };

            StringAssert.Contains(ReglaMiClub.AvisoImpagado(c), "Ya lleva 3 impagados en los últimos 12 meses. La permanencia");
        }

        [TestMethod]
        public void AvisoImpagado_SinNivel_Nunca()
        {
            ClientaMiClub sinNivel = ConImpagado(40, 6, suspendido: true);
            sinNivel.Nivel = NivelClub.Ninguno;
            Assert.IsNull(ReglaMiClub.AvisoImpagado(sinNivel));
        }

        [TestMethod]
        public void DesdeBeneficios_AnioNaturalNuncaAntesDeLaFechaDeVigor()
        {
            var p = new ParametrosClub();
            Assert.AreEqual(new DateTime(2027, 1, 1), ReglaMiClub.DesdeBeneficios(new DateTime(2027, 2, 10), p));
            Assert.AreEqual(new DateTime(2028, 1, 1), ReglaMiClub.DesdeBeneficios(new DateTime(2028, 3, 1), p));
            p.FechaVigor = new DateTime(2027, 3, 1);
            Assert.AreEqual(new DateTime(2027, 3, 1), ReglaMiClub.DesdeBeneficios(new DateTime(2027, 5, 10), p));
        }

        // ------------------------------------------------------------------ beneficios

        [TestMethod]
        public void Portes_ImporteCero_NoSeDevuelveYElTotalEsCero()
        {
            (ServicioMiClub servicio, ILectorMiClub lector, _) = Servicio(Socia());
            A.CallTo(() => lector.LeerPortesCondonados(A<string>._, A<IReadOnlyCollection<string>>._, A<DateTime>._, A<DateTime>._)).Returns((0m, 0));

            MiClubDTO dto = servicio.Leer("1", "37283");

            Assert.IsTrue(dto.EnVigor);
            Assert.AreEqual(0, dto.Beneficios.Count);
            Assert.AreEqual(0m, dto.TotalBeneficios);
            Assert.AreEqual(2027, dto.Anio);
        }

        [TestMethod]
        public void Portes_UnPedido_YRectificativaQueDejaNegativo_NoSale()
        {
            ILectorMiClub lector = A.Fake<ILectorMiClub>();
            A.CallTo(() => lector.LeerPortesCondonados(A<string>._, A<IReadOnlyCollection<string>>._, A<DateTime>._, A<DateTime>._)).Returns((4.236m, 1));
            var contexto = new ContextoBeneficiosClub { Empresa = "1", Titular = "37283", Fichas = new List<string> { "37283" } };

            BeneficioMiClubDTO uno = new BeneficioPortesClub(lector).Calcular(contexto);
            Assert.AreEqual(4.24m, uno.Importe);
            Assert.AreEqual("Se ha ahorrado ya 4,24 € en portes", uno.Texto);
            Assert.AreEqual("En 1 pedido de la tienda online (importe sin IVA).", uno.Detalle);

            A.CallTo(() => lector.LeerPortesCondonados(A<string>._, A<IReadOnlyCollection<string>>._, A<DateTime>._, A<DateTime>._)).Returns((-4.24m, -1));
            Assert.IsNull(new BeneficioPortesClub(lector).Calcular(contexto));
            Assert.IsNull(new BeneficioPortesClub(lector).Calcular(new ContextoBeneficiosClub()), "sin fichas, ni se consulta");
        }

        [TestMethod]
        public void UnBeneficioQueFalla_NoTumbaLosDemas_YVaAElmah()
        {
            var bueno = new BeneficioFijo("Moodle", c => new BeneficioMiClubDTO { Clave = "Moodle", Texto = "Ha hecho sin coste cursos valorados en 60,00 €", Importe = 60m });
            var malo = new BeneficioFijo("Portes", c => throw new InvalidOperationException("timeout"));
            (ServicioMiClub servicio, _, List<Exception> errores) = Servicio(Socia(), malo, bueno);

            MiClubDTO dto = servicio.Leer("1", "37283");

            Assert.AreEqual(1, dto.Beneficios.Count);
            Assert.AreEqual("Moodle", dto.Beneficios[0].Clave);
            Assert.AreEqual(60m, dto.TotalBeneficios);
            Assert.AreEqual(1, errores.Count);
            StringAssert.Contains(errores[0].Message, "Portes");
        }

        [TestMethod]
        public void Total_SumaLosImportes_LoSinValorarSaleSinSumarYElCeroNoSale()
        {
            (ServicioMiClub servicio, _, _) = Servicio(Socia(),
                new BeneficioFijo("Portes", c => new BeneficioMiClubDTO { Clave = "Portes", Texto = "Portes", Importe = 84m }),
                new BeneficioFijo("DescuentoCursos", c => new BeneficioMiClubDTO { Clave = "DescuentoCursos", Texto = "Cursos", Importe = 15.6m }),
                new BeneficioFijo("Eventos", c => new BeneficioMiClubDTO { Clave = "Eventos", Texto = "Plaza reservada en 2 eventos", Importe = null }),
                new BeneficioFijo("Cero", c => new BeneficioMiClubDTO { Clave = "Cero", Texto = "Nada", Importe = 0m }),
                new BeneficioFijo("Nulo", c => null));

            MiClubDTO dto = servicio.Leer("1", "37283");

            CollectionAssert.AreEqual(new[] { "Portes", "DescuentoCursos", "Eventos" }, dto.Beneficios.Select(b => b.Clave).ToList());
            Assert.AreEqual(99.6m, dto.TotalBeneficios);
        }

        [TestMethod]
        public void Beneficios_EnCache_NoSeVuelvenACalcular()
        {
            var portes = new BeneficioFijo("Portes", c => new BeneficioMiClubDTO { Clave = "Portes", Texto = "Portes", Importe = 10m });
            (ServicioMiClub servicio, ILectorMiClub lector, _) = Servicio(Socia(), portes);

            _ = servicio.Leer("1", "37283");
            _ = servicio.Leer("1", "37283");

            Assert.AreEqual(1, portes.Llamadas);
            A.CallTo(() => lector.LeerVendedor(A<string>._, A<string>._)).MustHaveHappenedOnceExactly();
            Assert.AreEqual(new DateTime(2027, 1, 1), portes.Ultimo.Desde);
            Assert.AreEqual(new DateTime(2027, 2, 11), portes.Ultimo.Hasta);
        }

        [TestMethod]
        public void Sql_DePortes_AcotadoPorFichasYConElTextoDelClub()
        {
            string sql = LectorMiClubSql.SqlPortes(2);

            StringAssert.Contains(sql, "l.[Nº Cliente] IN (@f0, @f1)");
            StringAssert.Contains(sql, "l.Empresa IN (@empresa, @espejo)");
            StringAssert.Contains(sql, "l.TipoLinea = 2 AND l.Estado >= 2");
            StringAssert.Contains(sql, "l.Texto LIKE @texto");
            StringAssert.Contains(sql, "l.Bruto * l.Descuento");
            Assert.AreEqual("GASTOS DE TRANSPORTE - CLUB ", BeneficioPortesClub.PREFIJO_TEXTO, "el principio de ReglaOfertasYClubTienda.TextoPortes de Nesto");
        }

        // ------------------------------------------------------------------ controlador y seguridad

        private static IPrincipal Empleado(string nombre, params string[] grupos)
        {
            var claims = new List<Claim> { new Claim(ClaimTypes.Name, "NUEVAVISION\\" + nombre) };
            claims.AddRange(grupos.Select(g => new Claim(ClaimTypes.Role, "NUEVAVISION\\" + g)));
            return new ClaimsPrincipal(new ClaimsIdentity(claims, "prueba"));
        }

        private static IPrincipal ClienteTienda(string cliente) =>
            new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim(ClaimTypes.Name, "cliente@correo.es"), new Claim("cliente", cliente) }, "prueba"));

        private static (ClubController Controlador, IFuenteMiClub Fuente) Controlador(IPrincipal usuario)
        {
            IFuenteMiClub fuente = A.Fake<IFuenteMiClub>();
            A.CallTo(() => fuente.LeerClientaMiClub(A<string>._, A<string>._)).ReturnsLazily((string e, string c) =>
            {
                ClientaMiClub s = Socia();
                s.Titular = c;
                s.Fichas = new List<string> { c };
                return s;
            });
            var servicio = new ServicioMiClub(fuente, A.Fake<ILectorMiClub>(), new ICalculoBeneficioClub[0], ex => { });
            var controlador = new ClubController(Club(Repo()), A.Fake<IServicioVendedoresVisibles>(), A.Fake<IServicioVendedores>(), miClub: () => servicio)
            {
                Request = new HttpRequestMessage(),
                Configuration = new HttpConfiguration(),
                User = usuario
            };
            return (controlador, fuente);
        }

        [TestMethod]
        public void Controlador_ClienteDeLaTienda_ElSuyoDelToken()
        {
            var (controlador, fuente) = Controlador(ClienteTienda("42178"));

            var ok = controlador.GetMiClub() as OkNegotiatedContentResult<MiClubDTO>;

            Assert.IsNotNull(ok);
            Assert.IsTrue(ok.Content.EnVigor);
            A.CallTo(() => fuente.LeerClientaMiClub("1", "42178")).MustHaveHappenedOnceExactly();
            Assert.IsInstanceOfType(controlador.GetMiClub("42178"), typeof(OkNegotiatedContentResult<MiClubDTO>), "pedir el suyo explícitamente, también");
        }

        [TestMethod]
        public void Controlador_ClienteDeLaTienda_NuncaElDeOtro()
        {
            var (controlador, fuente) = Controlador(ClienteTienda("42178"));

            var r = controlador.GetMiClub("37283") as NegotiatedContentResult<string>;

            Assert.AreEqual(HttpStatusCode.Forbidden, r.StatusCode);
            A.CallTo(() => fuente.LeerClientaMiClub(A<string>._, A<string>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public void Controlador_Empleado_SoloDireccionEInformaticaYConCliente()
        {
            var (vendedor, fuente) = Controlador(Empleado("Vendedora", "Vendedores"));
            Assert.AreEqual(HttpStatusCode.Forbidden, ((NegotiatedContentResult<string>)vendedor.GetMiClub("37283")).StatusCode);
            A.CallTo(() => fuente.LeerClientaMiClub(A<string>._, A<string>._)).MustNotHaveHappened();

            var (informatica, fuenteInf) = Controlador(Empleado("Carlos", Constantes.GruposSeguridad.INFORMATICA));
            Assert.IsInstanceOfType(informatica.GetMiClub(), typeof(BadRequestErrorMessageResult));
            Assert.IsInstanceOfType(informatica.GetMiClub("37283"), typeof(OkNegotiatedContentResult<MiClubDTO>));
            A.CallTo(() => fuenteInf.LeerClientaMiClub("1", "37283")).MustHaveHappenedOnceExactly();
        }
    }
}
