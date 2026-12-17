using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Controllers;
using NestoAPI.Infraestructure;
using NestoAPI.Infraestructure.Diagnostico.Invariantes;
using NestoAPI.Infraestructure.Eventos;
using NestoAPI.Infraestructure.Exceptions;
using NestoAPI.Infraestructure.ExtractosCliente;
using NestoAPI.Infraestructure.Facturas;
using NestoAPI.Infraestructure.PedidosVenta;
using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Web.Http.Results;
using static NestoAPI.Tests.Infrastructure.Facturas.Agrupacion.EstrategiaAgrupacionFinDeMesTests;

namespace NestoAPI.Tests.Infraestructure.Centimos
{
    /// <summary>
    /// Novedad 1659 (Carlos 11/12/26): el extracto del cliente genérico de la tienda online (31517) debe estar siempre a cero. El céntimo
    /// entre la factura y el prepago (#860) se regulariza como redondeo al facturar; lo que ya hay, con POST api/ExtractosCliente/RegularizarCentimos.
    /// </summary>
    [TestClass]
    public class RegularizacionCentimosTests
    {
        private static ApunteRedondeo Apunte(int numOrden, string tipo, decimal importe, decimal pendiente, string documento = "NV2619913") => new ApunteRedondeo
        {
            Empresa = "1",
            NumOrden = numOrden,
            Cliente = Constantes.ClientesEspeciales.TIENDA_ONLINE,
            Contacto = "0",
            Documento = documento,
            Efecto = "1",
            TipoApunte = tipo,
            Importe = importe,
            ImportePdte = pendiente,
            Delegacion = "ALG",
            FormaVenta = "WEB",
            FormaPago = "TAR",
            Vendedor = "NV",
            Fecha = new DateTime(2026, 11, 19),
            Concepto = "Prepago Tienda Online PayPal"
        };

        // ---------- La regla del prepago (pura) ----------

        [TestMethod]
        public void Prepago_FacturaUnCentimoMas_NV2619913_SeRegularizaElEfecto()
        {
            ApunteRedondeo efecto = Apunte(1, "2", 37.95m, 0.01m);
            var apuntes = new List<ApunteRedondeo> { efecto, Apunte(2, "3", -37.94m, 0m) };

            Assert.AreSame(efecto, ReglaCentimoPrepagoFactura.QueRegularizar(apuntes, 37.94m));
        }

        [TestMethod]
        public void Prepago_FacturaUnCentimoMenos_NV2619916_SeRegularizaElPago()
        {
            ApunteRedondeo pago = Apunte(2, "3", -47.32m, -0.01m, "NV2619916");
            var apuntes = new List<ApunteRedondeo> { Apunte(1, "2", 47.31m, 0m, "NV2619916"), pago };

            Assert.AreSame(pago, ReglaCentimoPrepagoFactura.QueRegularizar(apuntes, 47.32m));
        }

        [DataTestMethod]
        [DataRow(37.95, 0.0, 37.95, "cuadra: nada que hacer")]
        [DataRow(37.95, 0.02, 37.93, "dos céntimos: no se toca")]
        [DataRow(37.95, 17.95, 20.00, "pagada en parte")]
        [DataRow(37.95, 0.01, 0.0, "sin prepagos")]
        public void Prepago_FueraDelCentimo_NoSeToca(double importeEfecto, double pendienteEfecto, double prepagos, string caso)
        {
            var apuntes = new List<ApunteRedondeo>
            {
                Apunte(1, "2", (decimal)importeEfecto, (decimal)pendienteEfecto),
                Apunte(2, "3", -(decimal)prepagos, 0m)
            };

            Assert.IsNull(ReglaCentimoPrepagoFactura.QueRegularizar(apuntes, (decimal)prepagos), caso);
        }

        [TestMethod]
        public void Prepago_DosApuntesConPendiente_NoSeToca()
        {
            var apuntes = new List<ApunteRedondeo> { Apunte(1, "2", 37.95m, 0.01m), Apunte(2, "3", -37.94m, -0.01m) };

            Assert.IsNull(ReglaCentimoPrepagoFactura.QueRegularizar(apuntes, 37.94m));
        }

        [TestMethod]
        public void Prepago_PendienteQueNoEsLaDiferencia_NoSeToca()
        {
            // La diferencia es +0,01 (factura de más) pero lo que queda es −0,01 en el pago: algo raro, no se toca.
            var apuntes = new List<ApunteRedondeo> { Apunte(1, "2", 37.95m, 0m), Apunte(2, "3", -37.94m, -0.01m) };

            Assert.IsNull(ReglaCentimoPrepagoFactura.QueRegularizar(apuntes, 37.94m));
        }

        [TestMethod]
        public void Prepago_Abono_NoSeToca()
        {
            var apuntes = new List<ApunteRedondeo> { Apunte(1, "2", -37.95m, -0.01m) };

            Assert.IsNull(ReglaCentimoPrepagoFactura.QueRegularizar(apuntes, 37.94m));
        }

        // ---------- EL núcleo de las líneas ----------

        [TestMethod]
        public void Lineas_EfectoConUnCentimo_HaberAlClienteLiquidandoloYGasto65900004()
        {
            List<PreContabilidad> l = RegularizacionRedondeoExtracto.Lineas(Apunte(77, "2", 37.95m, 0.01m), "Redondeo prepago NV2619913",
                ReglaCentimoPrepagoFactura.DIARIO, "Carlos", new DateTime(2026, 12, 11), new DateTime(2026, 12, 11, 10, 0, 0));

            Assert.AreEqual(2, l.Count);
            Assert.AreEqual(0.01m, l[0].Haber);
            Assert.AreEqual(0m, l[0].Debe);
            Assert.AreEqual(77, l[0].Liquidado);
            Assert.AreEqual(Constantes.TiposExtractoCliente.PAGO, l[0].TipoApunte);
            Assert.AreEqual(Constantes.ClientesEspeciales.TIENDA_ONLINE, l[0].Nº_Cuenta);
            Assert.AreEqual("65900004", l[1].Nº_Cuenta);
            Assert.AreEqual(0.01m, l[1].Debe);
            Assert.IsTrue(l.All(x => x.Diario == "_FRAVTA" && x.Nº_Documento == "NV2619913" && x.Concepto == "Redondeo prepago NV2619913"));
            Assert.AreEqual(l.Sum(x => x.Debe), l.Sum(x => x.Haber), "el asiento cuadra");
        }

        [TestMethod]
        public void Lineas_PagoConUnCentimoAFavor_DebeAlClienteEIngreso75900004()
        {
            List<PreContabilidad> l = RegularizacionRedondeoExtracto.Lineas(Apunte(78, "3", -47.32m, -0.01m, "NV2619916"), "c", "_CobrosTPV", "u",
                DateTime.Today, DateTime.Now);

            Assert.AreEqual(0.01m, l[0].Debe);
            Assert.AreEqual(78, l[0].Liquidado);
            Assert.AreEqual("75900004", l[1].Nº_Cuenta);
            Assert.AreEqual(0.01m, l[1].Haber);
        }

        [TestMethod]
        public void CursoACupon_UsaElMismoNucleo()
        {
            var efecto = new EfectoPendienteCursoACupon { Empresa = "1", NumOrden = 5, Cliente = "123", Documento = "RC2600010", ImportePdte = -0.01m };
            List<PreContabilidad> l = ReglasCursoACupon.LineasRegularizacion(efecto, "Redondeo curso a cupón", "Aida", DateTime.Today, DateTime.Now);

            Assert.AreEqual(ReglasCursoACupon.DIARIO_REGULARIZACION, l[0].Diario);
            Assert.AreEqual("75900004", l[1].Nº_Cuenta);
            Assert.AreEqual(ReglasCursoACupon.CuentaRegularizacion(-0.01m), RegularizacionRedondeoExtracto.CuentaRegularizacion(-0.01m));
        }

        [TestMethod]
        public void Conceptos_HastaCincuentaCaracteres()
        {
            Assert.AreEqual("Redondeo prepago NV2619913", ReglaCentimoPrepagoFactura.Concepto("NV2619913 "));
            Assert.AreEqual("Redondeo céntimo NV2619913", ReglaCentimosExtracto.Concepto(Apunte(1, "2", 1m, 0.01m)));
            Assert.IsTrue(ReglaCentimoPrepagoFactura.Concepto(new string('X', 80)).Length <= 50);
        }

        // ---------- El servicio, con un repositorio falso ----------

        private class RepositorioFalso : IRepositorioRegularizacionCentimos
        {
            public decimal Prepagos;
            public List<ApunteRedondeo> Factura = new List<ApunteRedondeo>();
            public List<ApunteRedondeo> Centimos = new List<ApunteRedondeo>();
            public bool Transaccion;
            public Exception Falla;
            public bool YaNoQuedaNada;
            public int LecturasFactura;
            public List<(string Clave, List<ApunteRedondeo> Apuntes, string Concepto, string Diario, string Usuario, string Tabla)> Llamadas =
                new List<(string, List<ApunteRedondeo>, string, string, string, string)>();

            public Task<decimal> TotalPrepagosFactura(string empresa, string factura) => Falla != null ? throw Falla : Task.FromResult(Prepagos);

            public DatosToleranciaPrepago Datos;
            public Exception FallaDatos;
            public int LecturasDatos;

            public Task<DatosToleranciaPrepago> DatosToleranciaFactura(string empresa, string factura)
            {
                LecturasDatos++;
                return FallaDatos != null ? throw FallaDatos : Task.FromResult(Datos);
            }

            public Task<List<ApunteRedondeo>> ApuntesFactura(string empresa, string factura)
            {
                LecturasFactura++;
                return Task.FromResult(Factura);
            }

            public Task<List<ApunteRedondeo>> ApuntesCentimo(string empresa, string cliente, int maximo) => Task.FromResult(Centimos.Take(maximo).ToList());

            public bool HayTransaccionAbierta() => Transaccion;

            public Task<RegularizacionHecha> Regularizar(string clave, List<ApunteRedondeo> apuntes, Func<ApunteRedondeo, string> concepto, string diario,
                string usuario, string tablaRastro)
            {
                Llamadas.Add((clave, apuntes, concepto(apuntes[0]), diario, usuario, tablaRastro));
                return Task.FromResult(YaNoQuedaNada ? null : new RegularizacionHecha { Asiento = 4242, Apuntes = apuntes });
            }
        }

        private static (ServicioRegularizacionCentimos Servicio, List<Exception> Elmah) Servicio(RepositorioFalso repo)
        {
            var elmah = new List<Exception>();
            return (new ServicioRegularizacionCentimos(repo) { Registrar = elmah.Add }, elmah);
        }

        [TestMethod]
        public async Task AlFacturar_ElCentimo_SeRegularizaEnElDiarioDeLaFactura()
        {
            var repo = new RepositorioFalso { Prepagos = 37.94m, Factura = { Apunte(1, "2", 37.95m, 0.01m), Apunte(2, "3", -37.94m, 0m) } };
            var (servicio, elmah) = Servicio(repo);

            RegularizacionHecha r = await servicio.RegularizarCentimoPrepago("1", "NV2619913", "NUEVAVISION\\Tienda");

            Assert.AreEqual(4242, r.Asiento);
            var llamada = repo.Llamadas.Single();
            Assert.AreEqual(1, llamada.Apuntes.Single().NumOrden);
            Assert.AreEqual("_FRAVTA", llamada.Diario);
            Assert.AreEqual("Redondeo prepago NV2619913", llamada.Concepto);
            Assert.AreEqual(ReglaCentimoPrepagoFactura.TABLA_RASTRO, llamada.Tabla);
            Assert.AreEqual("Centimos:1:31517", llamada.Clave);
            Assert.AreEqual(0, elmah.Count);
        }

        [TestMethod]
        public async Task AlFacturar_SinPrepagos_NiSiquieraLeeLosApuntes()
        {
            var repo = new RepositorioFalso { Prepagos = 0m };

            Assert.IsNull(await Servicio(repo).Servicio.RegularizarCentimoPrepago("1", "NV2619913", "u"));
            Assert.AreEqual(0, repo.LecturasFactura);
            Assert.AreEqual(0, repo.Llamadas.Count);
        }

        [TestMethod]
        public async Task AlFacturar_ConUnaTransaccionAbierta_NoSeToca_YQuedaEnElmah()
        {
            var repo = new RepositorioFalso { Prepagos = 37.94m, Transaccion = true, Factura = { Apunte(1, "2", 37.95m, 0.01m), Apunte(2, "3", -37.94m, 0m) } };
            var (servicio, elmah) = Servicio(repo);

            Assert.IsNull(await servicio.RegularizarCentimoPrepago("1", "NV2619913", "u"));
            Assert.AreEqual(0, repo.Llamadas.Count);
            StringAssert.Contains(elmah.Single().Message, "[Céntimo del extracto]");
        }

        [TestMethod]
        public async Task AlFacturar_SiFalla_NoLanza_YQuedaEnElmah()
        {
            var repo = new RepositorioFalso { Falla = new InvalidOperationException("se cayó la conexión") };
            var (servicio, elmah) = Servicio(repo);

            Assert.IsNull(await servicio.RegularizarCentimoPrepago("1", "NV2619913", "u"));
            StringAssert.Contains(elmah.Single().Message, "la factura está bien hecha");
        }

        [TestMethod]
        public async Task Limpieza_Ensayo_ListaPositivosYNegativosConElNeto_SinEscribir()
        {
            var repo = new RepositorioFalso
            {
                Centimos = { Apunte(10, "2", 37.95m, 0.01m), Apunte(11, "3", -47.32m, -0.01m, "NV2619916"), Apunte(12, "2", 20m, 0.01m, "NV2619920") }
            };

            ResultadoRegularizarCentimosDTO r = await Servicio(repo).Servicio.RegularizarCentimos("1", "31517", true, "u");

            Assert.IsTrue(r.Ensayo);
            Assert.AreEqual(3, r.Apuntes.Count);
            Assert.AreEqual(0.01m, r.Neto);
            Assert.AreEqual("65900004", r.Apuntes[0].CuentaRegularizacion);
            Assert.AreEqual("75900004", r.Apuntes[1].CuentaRegularizacion);
            Assert.IsNull(r.Asiento);
            Assert.AreEqual(0, repo.Llamadas.Count);
            StringAssert.Contains(r.Mensaje, "No se ha escrito nada");
        }

        [TestMethod]
        public async Task Limpieza_DeVerdad_TodoEnUnaLlamada_DiarioDeLosRedondeos()
        {
            var repo = new RepositorioFalso { Centimos = { Apunte(10, "2", 37.95m, 0.01m), Apunte(11, "3", -47.32m, -0.01m, "NV2619916") } };

            ResultadoRegularizarCentimosDTO r = await Servicio(repo).Servicio.RegularizarCentimos("1", "31517", false, "NUEVAVISION\\Carlos");

            var llamada = repo.Llamadas.Single();
            Assert.AreEqual(2, llamada.Apuntes.Count);
            Assert.AreEqual("_CobrosTPV", llamada.Diario);
            Assert.AreEqual(ReglaCentimosExtracto.TABLA_RASTRO, llamada.Tabla);
            Assert.AreEqual(4242, r.Asiento);
            Assert.AreEqual(0m, r.Neto);
            StringAssert.Contains(r.Mensaje, "asiento 4242");
        }

        [TestMethod]
        public async Task Limpieza_ApuntesDeMasDeUnCentimo_NoSeTocan()
        {
            var repo = new RepositorioFalso { Centimos = { Apunte(10, "2", 37.95m, 0.02m), Apunte(11, "2", 37.95m, 0.01m) } };

            ResultadoRegularizarCentimosDTO r = await Servicio(repo).Servicio.RegularizarCentimos("1", "31517", false, "u");

            Assert.AreEqual(11, r.Apuntes.Single().NumOrden);
            Assert.AreEqual(11, repo.Llamadas.Single().Apuntes.Single().NumOrden);
        }

        [TestMethod]
        public async Task Limpieza_Idempotente_SinNadaQueHacer_NoEscribe()
        {
            var repo = new RepositorioFalso();

            ResultadoRegularizarCentimosDTO r = await Servicio(repo).Servicio.RegularizarCentimos("1", "31517", false, "u");

            Assert.AreEqual(0, r.Apuntes.Count);
            Assert.AreEqual(0, repo.Llamadas.Count);
            StringAssert.Contains(r.Mensaje, "no hay nada que regularizar");
        }

        [TestMethod]
        public async Task Limpieza_AlIrAHacerloYaNoQuedaba_NoHaceNada()
        {
            var repo = new RepositorioFalso { YaNoQuedaNada = true, Centimos = { Apunte(10, "2", 37.95m, 0.01m) } };

            ResultadoRegularizarCentimosDTO r = await Servicio(repo).Servicio.RegularizarCentimos("1", "31517", false, "u");

            Assert.AreEqual(0, r.Apuntes.Count);
            Assert.IsNull(r.Asiento);
            StringAssert.Contains(r.Mensaje, "ya no quedaba");
        }

        [TestMethod]
        public async Task Limpieza_MasDelMaximo_LoDiceYSoloHaceElMaximo()
        {
            var repo = new RepositorioFalso();
            repo.Centimos.AddRange(Enumerable.Range(1, ReglaCentimosExtracto.MAXIMO_APUNTES + 3).Select(i => Apunte(i, "2", 1m, 0.01m)));

            ResultadoRegularizarCentimosDTO r = await Servicio(repo).Servicio.RegularizarCentimos("1", "31517", true, "u");

            Assert.AreEqual(ReglaCentimosExtracto.MAXIMO_APUNTES, r.Apuntes.Count);
            Assert.IsTrue(r.QuedanMas);
            StringAssert.Contains(r.Mensaje, "vuelva a lanzarlo");
        }

        // ---------- El endpoint ----------

        private static ExtractosClienteController Controlador(RepositorioFalso repo, string grupo)
        {
            var controller = new ExtractosClienteController(A.Fake<IServicioCorreoElectronico>(), A.Fake<NVEntities>()) { RepositorioCentimos = repo };
            var identidad = new System.Security.Claims.ClaimsIdentity(new[]
            {
                new System.Security.Claims.Claim(System.Security.Claims.ClaimTypes.Name, @"NUEVAVISION\Alguien"),
                new System.Security.Claims.Claim(System.Security.Claims.ClaimTypes.Role, grupo)
            }, "Bearer");
            controller.RequestContext = new System.Web.Http.Controllers.HttpRequestContext { Principal = new System.Security.Claims.ClaimsPrincipal(identidad) };
            return controller;
        }

        [TestMethod]
        public async Task Endpoint_SinPermiso_403()
        {
            var repo = new RepositorioFalso { Centimos = { Apunte(10, "2", 37.95m, 0.01m) } };

            var r = await Controlador(repo, Constantes.GruposSeguridad.ALMACEN).RegularizarCentimos(new RegularizarCentimosRequest { Empresa = "1", Cliente = "31517", Ensayo = false });

            Assert.AreEqual(HttpStatusCode.Forbidden, ((NegotiatedContentResult<string>)r).StatusCode);
            Assert.AreEqual(0, repo.Llamadas.Count);
        }

        [TestMethod]
        public async Task Endpoint_SinCliente_400()
        {
            var r = await Controlador(new RepositorioFalso(), Constantes.GruposSeguridad.ADMINISTRACION).RegularizarCentimos(new RegularizarCentimosRequest { Empresa = "1" });

            Assert.IsInstanceOfType(r, typeof(BadRequestErrorMessageResult));
        }

        [TestMethod]
        public async Task Endpoint_PorDefectoEsEnsayo()
        {
            var repo = new RepositorioFalso { Centimos = { Apunte(10, "2", 37.95m, 0.01m) } };

            var r = await Controlador(repo, Constantes.GruposSeguridad.ADMINISTRACION).RegularizarCentimos(new RegularizarCentimosRequest { Empresa = "1", Cliente = "31517" });

            var ok = (OkNegotiatedContentResult<ResultadoRegularizarCentimosDTO>)r;
            Assert.IsTrue(ok.Content.Ensayo);
            Assert.AreEqual(0, repo.Llamadas.Count);
        }

        [TestMethod]
        public async Task Endpoint_DeVerdad_Informatica_Regulariza()
        {
            var repo = new RepositorioFalso { Centimos = { Apunte(10, "2", 37.95m, 0.01m) } };

            var r = await Controlador(repo, Constantes.GruposSeguridad.INFORMATICA).RegularizarCentimos(new RegularizarCentimosRequest { Empresa = "1", Cliente = "31517", Ensayo = false });

            Assert.AreEqual(4242, ((OkNegotiatedContentResult<ResultadoRegularizarCentimosDTO>)r).Content.Asiento);
            Assert.AreEqual(1, repo.Llamadas.Count);
        }

        // ---------- NestoAPI#928: la tolerancia de la tienda online ----------

        private const string TIENDA_PAYPAL = "Tienda Online PayPal";

        private static DatosToleranciaPrepago Datos(int unidades, params (string Origen, string Concepto)[] prepagos) => new DatosToleranciaPrepago
        {
            Unidades = unidades,
            Prepagos = prepagos.Select(p => new PrepagoOrigen { Origen = p.Origen, Concepto = p.Concepto }).ToList()
        };

        private static DatosToleranciaPrepago DatosTienda(int unidades) => Datos(unidades, (OrigenesPrepago.CANAL_EXTERNO, TIENDA_PAYPAL));

        [DataTestMethod]
        [DataRow(OrigenesPrepago.CANAL_EXTERNO, "Tienda Online PayPal", true)]
        [DataRow(OrigenesPrepago.CANAL_EXTERNO, "Tienda Online Card via Stripe", true)]
        [DataRow("canal_externo ", "Tienda Online Eva Visnú PayPal", true)]
        [DataRow(OrigenesPrepago.CANAL_EXTERNO, "Amazon.es 408-1234567-1234567", false)]
        [DataRow(OrigenesPrepago.ENLACE_TPV, "Tienda Online PayPal", false)]
        [DataRow(OrigenesPrepago.APP, "Tienda Online PayPal", false)]
        [DataRow(null, "Tienda Online PayPal", false)]
        [DataRow(OrigenesPrepago.CANAL_EXTERNO, null, false)]
        [DataRow(OrigenesPrepago.CANAL_EXTERNO, "Transferencia", false)]
        public void Tienda_EsPrepagoTiendaOnline(string origen, string concepto, bool esperado)
        {
            Assert.AreEqual(esperado, ReglaCentimoPrepagoFactura.EsPrepagoTiendaOnline(origen, concepto));
        }

        [DataTestMethod]
        [DataRow(1, 0.01)]
        [DataRow(3, 0.01)]   // 0,015 → hacia abajo
        [DataRow(5, 0.02)]   // 0,025 → 0,02
        [DataRow(14, 0.07)]
        [DataRow(20, 0.10)]
        [DataRow(30, 0.10)]  // 0,15 → tope
        [DataRow(100, 0.10)]
        [DataRow(0, 0.01)]
        public void Tienda_Tolerancia_PorUnidades(int unidades, double esperada)
        {
            Assert.AreEqual((decimal)esperada, ReglaCentimoPrepagoFactura.Tolerancia(DatosTienda(unidades)));
        }

        [TestMethod]
        public void Tienda_Tolerancia_OtrosOrigenesOMezcla_ElCentimo()
        {
            Assert.AreEqual(0.01m, ReglaCentimoPrepagoFactura.Tolerancia(null));
            Assert.AreEqual(0.01m, ReglaCentimoPrepagoFactura.Tolerancia(Datos(30)));
            Assert.AreEqual(0.01m, ReglaCentimoPrepagoFactura.Tolerancia(Datos(30, (OrigenesPrepago.CANAL_EXTERNO, "Amazon.es 408-1"))));
            Assert.AreEqual(0.01m, ReglaCentimoPrepagoFactura.Tolerancia(Datos(30, (OrigenesPrepago.ENLACE_TPV, "Enlace de pago"))));
            Assert.AreEqual(0.01m, ReglaCentimoPrepagoFactura.Tolerancia(Datos(30, (null, TIENDA_PAYPAL))));
            Assert.AreEqual(0.01m, ReglaCentimoPrepagoFactura.Tolerancia(Datos(30,
                (OrigenesPrepago.CANAL_EXTERNO, TIENDA_PAYPAL), (OrigenesPrepago.ENLACE_TPV, "Enlace de pago"))));
            Assert.AreEqual(0.10m, ReglaCentimoPrepagoFactura.Tolerancia(Datos(30,
                (OrigenesPrepago.CANAL_EXTERNO, TIENDA_PAYPAL), (OrigenesPrepago.CANAL_EXTERNO, "Tienda Online Card via Stripe"))));
        }

        /// <summary>La factura con su efecto y el pago del prepago, con la diferencia en el efecto (a cobrar) o en el pago (a favor).</summary>
        private static List<ApunteRedondeo> FacturaConDiferencia(decimal facturado, decimal cobrado)
        {
            decimal diferencia = facturado - cobrado;
            return new List<ApunteRedondeo>
            {
                Apunte(1, "2", facturado, diferencia > 0 ? diferencia : 0m),
                Apunte(2, "3", -cobrado, diferencia < 0 ? diferencia : 0m)
            };
        }

        [DataTestMethod]
        [DataRow(0.01, 1, true, "un céntimo con una unidad, como hoy")]
        [DataRow(0.07, 30, true, "siete céntimos con 30 unidades")]
        [DataRow(0.10, 20, true, "diez céntimos con 20 unidades")]
        [DataRow(0.11, 100, false, "once céntimos: por encima del tope")]
        [DataRow(0.07, 5, false, "siete céntimos con 5 unidades: tolerancia 0,02")]
        [DataRow(0.02, 5, true, "dos céntimos con 5 unidades")]
        public async Task Tienda_AlFacturar_EnLosDosSentidos(double centimos, int unidades, bool seRegulariza, string caso)
        {
            foreach (int signo in new[] { 1, -1 })
            {
                decimal cobrado = 99.15m;
                decimal facturado = cobrado + (signo * (decimal)centimos);
                var repo = new RepositorioFalso { Prepagos = cobrado, Datos = DatosTienda(unidades) };
                repo.Factura.AddRange(FacturaConDiferencia(facturado, cobrado));
                var (servicio, elmah) = Servicio(repo);

                RegularizacionHecha r = await servicio.RegularizarCentimoPrepago("1", "NV2619999", "u");

                string sentido = signo > 0 ? "a cobrar" : "a favor";
                if (seRegulariza)
                {
                    Assert.IsNotNull(r, $"{caso} ({sentido})");
                    ApunteRedondeo regularizado = repo.Llamadas.Single().Apuntes.Single();
                    Assert.AreEqual(signo > 0 ? 1 : 2, regularizado.NumOrden, $"{caso} ({sentido})");
                    Assert.AreEqual(signo * (decimal)centimos, regularizado.ImportePdte, $"{caso} ({sentido})");
                    Assert.AreEqual("_FRAVTA", repo.Llamadas.Single().Diario);
                }
                else
                {
                    Assert.IsNull(r, $"{caso} ({sentido})");
                    Assert.AreEqual(0, repo.Llamadas.Count, $"{caso} ({sentido})");
                }
                Assert.AreEqual(0, elmah.Count, $"{caso} ({sentido})");
                // Las unidades y los orígenes solo se leen con más de un céntimo y no más de 0,10
                Assert.AreEqual((decimal)centimos > 0.01m && (decimal)centimos <= 0.10m ? 1 : 0, repo.LecturasDatos, $"{caso} ({sentido})");
            }
        }

        [TestMethod]
        public async Task Tienda_CasoReal_99_15Cobrado_99_22Facturado_30Unidades()
        {
            var repo = new RepositorioFalso { Prepagos = 99.15m, Datos = DatosTienda(30) };
            repo.Factura.AddRange(FacturaConDiferencia(99.22m, 99.15m));

            RegularizacionHecha r = await Servicio(repo).Servicio.RegularizarCentimoPrepago("1", "NV2619999", "u");

            Assert.IsNotNull(r);
            Assert.AreEqual(0.07m, repo.Llamadas.Single().Apuntes.Single().ImportePdte);
            Assert.AreEqual("Redondeo prepago NV2619999", repo.Llamadas.Single().Concepto);
        }

        [TestMethod]
        public async Task Tienda_SieteCentimosCon30Unidades_PrepagoDeOtroOrigen_NoSeToca()
        {
            var casos = new Dictionary<string, DatosToleranciaPrepago>
            {
                ["Amazon"] = Datos(30, (OrigenesPrepago.CANAL_EXTERNO, "Amazon.es 408-1234567-1234567")),
                ["enlace de pago"] = Datos(30, (OrigenesPrepago.ENLACE_TPV, "Tienda Online PayPal")),
                ["mezcla"] = Datos(30, (OrigenesPrepago.CANAL_EXTERNO, TIENDA_PAYPAL), (OrigenesPrepago.ENLACE_TPV, "Enlace de pago")),
                ["Origen nulo"] = Datos(30, (null, TIENDA_PAYPAL))
            };
            foreach (KeyValuePair<string, DatosToleranciaPrepago> caso in casos)
            {
                foreach (int signo in new[] { 1, -1 })
                {
                    var repo = new RepositorioFalso { Prepagos = 99.15m, Datos = caso.Value };
                    repo.Factura.AddRange(FacturaConDiferencia(99.15m + (signo * 0.07m), 99.15m));

                    Assert.IsNull(await Servicio(repo).Servicio.RegularizarCentimoPrepago("1", "NV2619999", "u"), caso.Key);
                    Assert.AreEqual(0, repo.Llamadas.Count, caso.Key);
                }
            }
        }

        [TestMethod]
        public async Task Tienda_FallaLaLecturaNueva_ElCentimoSeRegulariza_SinLeerla()
        {
            var repo = new RepositorioFalso { Prepagos = 37.94m, FallaDatos = new InvalidOperationException("Invalid column name 'Origen'") };
            repo.Factura.AddRange(FacturaConDiferencia(37.95m, 37.94m));
            var (servicio, elmah) = Servicio(repo);

            Assert.IsNotNull(await servicio.RegularizarCentimoPrepago("1", "NV2619913", "u"));
            Assert.AreEqual(0, repo.LecturasDatos);
            Assert.AreEqual(0, elmah.Count);
        }

        [TestMethod]
        public async Task Tienda_FallaLaLecturaNueva_ConSieteCentimos_SigueConElCentimo_NoLanza_YQuedaEnElmah()
        {
            var repo = new RepositorioFalso { Prepagos = 99.15m, FallaDatos = new InvalidOperationException("Invalid column name 'Origen'") };
            repo.Factura.AddRange(FacturaConDiferencia(99.22m, 99.15m));
            var (servicio, elmah) = Servicio(repo);

            Assert.IsNull(await servicio.RegularizarCentimoPrepago("1", "NV2619999", "u"));
            Assert.AreEqual(1, repo.LecturasDatos);
            Assert.AreEqual(0, repo.Llamadas.Count);
            StringAssert.Contains(elmah.Single().Message, "tolerancia de un céntimo");
        }

        [TestMethod]
        public void Tienda_QueRegularizar_NuncaPasaDelTope_AunqueSeLePida()
        {
            Assert.IsNull(ReglaCentimoPrepagoFactura.QueRegularizar(FacturaConDiferencia(99.30m, 99.15m), 99.15m, 1m));
            Assert.IsNotNull(ReglaCentimoPrepagoFactura.QueRegularizar(FacturaConDiferencia(99.25m, 99.15m), 99.15m, 1m));
        }

        [TestMethod]
        public void Tienda_LaLimpiezaNoCambia_SigueConElCentimo()
        {
            Assert.AreEqual(0.01m, ReglaCentimosExtracto.TOPE);
            Assert.IsFalse(ReglaCentimosExtracto.EsCentimo(0.07m));
        }

        [TestMethod]
        public void Sql_DatosTolerancia_LineasDeProductoConImporteYPrepagosDeLaFactura()
        {
            string sql = RepositorioRegularizacionCentimosSql.SQL_DATOS_TOLERANCIA;
            StringAssert.Contains(sql, "l.TipoLinea = @tipoProducto");
            StringAssert.Contains(sql, "l.Total <> 0");
            StringAssert.Contains(sql, "ABS(");
            StringAssert.Contains(sql, "p.Factura = @factura");
            StringAssert.Contains(sql, "p.Origen");
        }

        // ---------- La consulta (forma) ----------

        [TestMethod]
        public void Sql_CentimosConTopePorApunteYLasDeLaFactura()
        {
            StringAssert.Contains(RepositorioRegularizacionCentimosSql.SQL_APUNTES_CENTIMO, "ABS(e.ImportePdte) <= 0.01");
            StringAssert.Contains(RepositorioRegularizacionCentimosSql.SQL_APUNTES_CENTIMO, "e.ImportePdte <> 0");
            StringAssert.Contains(RepositorioRegularizacionCentimosSql.SQL_APUNTES_FACTURA, "e.TipoApunte IN ('2', '3')");
            StringAssert.Contains(RepositorioRegularizacionCentimosSql.SQL_TOTAL_PREPAGOS, "Factura = @factura");
        }

        // ---------- Al facturar: se llama tras el procedimiento ----------

        [TestMethod]
        public async Task CrearFactura_TrasElProcedimiento_RegularizaElCentimoDeEsaFactura()
        {
            NVEntities db = A.Fake<NVEntities>();
            var pedidos = new List<CabPedidoVta>
            {
                new CabPedidoVta
                {
                    Empresa = "1", Número = 932001, Nº_Cliente = "31517", Contacto = "0", Vendedor = "NV", IVA = "G21",
                    Periodo_Facturacion = Constantes.Pedidos.PERIODO_FACTURACION_NORMAL, PlazosPago = "CONTADO", Forma_Pago = "TAR",
                    LinPedidoVtas = new List<LinPedidoVta>
                    {
                        new LinPedidoVta { Empresa = "1", Número = 932001, Nº_Orden = 1, Estado = Constantes.EstadosLineaVenta.ALBARAN, VtoBueno = true,
                            Base_Imponible = 31.36m, Total = 37.95m, Fecha_Albarán = DateTime.Today }
                    }
                }
            };
            ConfigurarDbSet(s =>
            {
                A.CallTo(() => s.Include(A<string>._)).Returns(s);
                A.CallTo(() => db.CabPedidoVtas).Returns(s);
            }, pedidos);
            var llamadas = new List<string>();
            var servicio = new ServicioFacturas(db)
            {
                ClienteExigeSuPedido = (e, c) => false,
                RecalculoPreventivoLineas = _ => Task.FromResult(false),
                ProcedimientoCrearFacturaVta = (e, p, u) => Task.FromResult("NV2619913"),
                RegularizacionCentimoPrepago = (e, f, u) => { llamadas.Add($"{e?.Trim()}|{f}|{u}"); return Task.CompletedTask; }
            };
            try
            {
                _ = await servicio.CrearFactura("1", 932001, "NUEVAVISION\\Tienda");
            }
            catch (Exception)
            {
                // Con el contexto falso, lo de después (datos fiscales, Verifactu…) puede fallar: lo que importa es la llamada.
            }

            Assert.AreEqual("1|NV2619913|NUEVAVISION\\Tienda", llamadas.Single());
        }

        // ---------- La invariante ----------

        [TestMethod]
        public void Invariante_ExtractoTiendaConPendiente_EnElCatalogo()
        {
            Invariante i = CatalogoInvariantes.Crear().Single(x => x.Clave == "extracto-tienda-con-pendiente");

            Assert.AreEqual(AreasInvariante.COBROS, i.Area);
            Assert.AreEqual(new DateTime(2026, 11, 13), i.Desde);
            StringAssert.Contains(i.Sql, "e.[Número] = '31517'");
            StringAssert.Contains(i.Sql, "e.ImportePdte <> 0");
            // Carlos 11/12/26: la deuda solo se mira en las empresas 1 y 3 (los apuntes de 2019-2020 del 31517 son de la empresa 4)
            StringAssert.Contains(i.Sql, "e.Empresa IN ('1', '3')");
            StringAssert.Contains(i.Sql, "DATEADD(day, -1, @Ahora)");
            StringAssert.Contains(i.QueHacer, "RegularizarCentimos");
            Assert.IsFalse(Regex.IsMatch(i.Sql, @"\b(INSERT|UPDATE|DELETE|MERGE|EXEC|DROP|ALTER|CREATE|TRUNCATE)\b", RegexOptions.IgnoreCase));
        }
    }

    /// <summary>
    /// NestoAPI#928: la consulta de la tolerancia de la tienda (<see cref="RepositorioRegularizacionCentimosSql.SQL_DATOS_TOLERANCIA"/>)
    /// contra un SQL Server DE VERDAD (LocalDB; sin ella, Inconclusive), con las tablas creadas desde el SSDL y la columna Origen de fuera del EDMX.
    /// </summary>
    [TestClass]
    public class RegularizacionCentimosLocalDbTests
    {
        private const string SERVIDOR = @"Data Source=(localdb)\MSSQLLocalDB;Integrated Security=True;Connect Timeout=30";
        private static string baseDatos;
        private static string motivoSinProbar;

        [ClassInitialize]
        public static void CrearBase(TestContext contexto)
        {
            try
            {
                baseDatos = "NestoApiTest_Centimos_" + Guid.NewGuid().ToString("N").Substring(0, 8);
                Ejecutar("master", $"CREATE DATABASE [{baseDatos}]");
                System.Xml.Linq.XDocument ssdl = EsquemaDesdeSsdl.Leer();
                foreach (string tabla in new[] { "LinPedidoVta", "Prepagos" })
                {
                    Ejecutar(baseDatos, EsquemaDesdeSsdl.CrearTabla(ssdl, tabla));
                }
                // Fuera del EDMX: Scripts/Prepagos_Origen.sql
                Ejecutar(baseDatos, "ALTER TABLE dbo.Prepagos ADD Origen varchar(20) NULL");
            }
            catch (Exception ex)
            {
                motivoSinProbar = "Sin LocalDB ((localdb)\\MSSQLLocalDB) no se puede probar la consulta contra SQL de verdad: " + ex.Message;
                baseDatos = null;
            }
        }

        [ClassCleanup]
        public static void BorrarBase()
        {
            if (baseDatos != null)
            {
                System.Data.SqlClient.SqlConnection.ClearAllPools();
                Ejecutar("master", $"ALTER DATABASE [{baseDatos}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{baseDatos}]");
            }
        }

        private static void Ejecutar(string catalogo, string sql)
        {
            using (var conexion = new System.Data.SqlClient.SqlConnection(SERVIDOR + ";Initial Catalog=" + catalogo))
            using (var comando = new System.Data.SqlClient.SqlCommand(sql, conexion))
            {
                conexion.Open();
                _ = comando.ExecuteNonQuery();
            }
        }

        private static List<(string Origen, string Concepto, int Unidades)> Leer(string factura)
        {
            var filas = new List<(string, string, int)>();
            using (var conexion = new System.Data.SqlClient.SqlConnection(SERVIDOR + ";Initial Catalog=" + baseDatos))
            using (var comando = new System.Data.SqlClient.SqlCommand(RepositorioRegularizacionCentimosSql.SQL_DATOS_TOLERANCIA, conexion))
            {
                _ = comando.Parameters.AddWithValue("@empresa", "1");
                _ = comando.Parameters.AddWithValue("@factura", factura);
                _ = comando.Parameters.AddWithValue("@tipoProducto", Constantes.TiposLineaVenta.PRODUCTO);
                conexion.Open();
                using (System.Data.SqlClient.SqlDataReader r = comando.ExecuteReader())
                {
                    while (r.Read())
                    {
                        filas.Add((r.IsDBNull(0) ? null : r.GetString(0), r.GetString(1), r.GetInt32(2)));
                    }
                }
            }
            return filas;
        }

        [TestMethod]
        public void DatosTolerancia_UnidadesDeProductoConImporte_YLosPrepagosDeEsaFactura()
        {
            if (motivoSinProbar != null)
            {
                Assert.Inconclusive(motivoSinProbar);
            }
            Ejecutar(baseDatos, @"
SET IDENTITY_INSERT dbo.LinPedidoVta ON;
INSERT INTO dbo.LinPedidoVta (Empresa, [Número], [Nº Orden], Estado, TipoLinea, Cantidad, Total, [Nº Factura]) VALUES
    ('1', 900, 1, 4, 1, 20, 88.00, 'NV2699001'),
    ('1', 900, 2, 4, 1, 10, 44.00, 'NV2699001'),
    ('1', 900, 3, 4, 1, -2, -8.80, 'NV2699001'),
    ('1', 900, 4, 4, 1, 3, 0, 'NV2699001'),
    ('1', 900, 5, 4, 2, 1, 4.95, 'NV2699001'),
    ('1', 900, 6, 4, 0, 0, 0, 'NV2699001'),
    ('1', 901, 1, 4, 1, 50, 10.00, 'NV2699002'),
    ('3', 902, 1, 4, 1, 70, 10.00, 'NV2699001');
SET IDENTITY_INSERT dbo.LinPedidoVta OFF;
INSERT INTO dbo.Prepagos (Empresa, Pedido, Importe, Factura, CuentaContable, ConceptoAdicional, Usuario, Origen) VALUES
    ('1', 900, 50.00, 'NV2699001', '57200013', 'Tienda Online PayPal', 'u', 'CANAL_EXTERNO'),
    ('1', 900, 49.15, 'NV2699001', '57200013', 'Tienda Online Card via Stripe', 'u', NULL),
    ('1', 901, 10.00, 'NV2699002', '57200013', 'Amazon.es 408-1', 'u', 'CANAL_EXTERNO'),
    ('1', 903, 10.00, NULL, '57200013', 'Tienda Online PayPal', 'u', 'CANAL_EXTERNO');");

            List<(string Origen, string Concepto, int Unidades)> filas = Leer("NV2699001");

            Assert.AreEqual(2, filas.Count);
            // 20 + 10 + |−2| de producto con importe; ni el regalo a 0, ni la cuenta contable, ni el texto, ni otra empresa
            Assert.IsTrue(filas.All(f => f.Unidades == 32));
            CollectionAssert.AreEquivalent(new[] { "Tienda Online PayPal", "Tienda Online Card via Stripe" }, filas.Select(f => f.Concepto).ToList());
            Assert.AreEqual("CANAL_EXTERNO", filas.Single(f => f.Concepto == "Tienda Online PayPal").Origen);
            Assert.IsNull(filas.Single(f => f.Concepto == "Tienda Online Card via Stripe").Origen);
            Assert.AreEqual(0, Leer("NV2699999").Count);
            Assert.AreEqual(50, Leer("NV2699002").Single().Unidades);
        }
    }
}
