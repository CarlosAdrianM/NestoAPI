using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Controllers;
using NestoAPI.Infraestructure;
using NestoAPI.Infraestructure.Diagnostico.Invariantes;
using NestoAPI.Infraestructure.Eventos;
using NestoAPI.Infraestructure.Exceptions;
using NestoAPI.Infraestructure.ExtractosCliente;
using NestoAPI.Infraestructure.Facturas;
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
}
