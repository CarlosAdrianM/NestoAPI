using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Controllers;
using NestoAPI.Infraestructure.Calidad.ResumenSemanal;
using NestoAPI.Infraestructure.Calidad.Tablero;
using System;
using System.Collections.Generic;
using System.Data;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Claims;
using System.Security.Principal;
using System.Threading.Tasks;
using System.Web.Http.Results;

namespace NestoAPI.Tests.Infrastructure.Calidad
{
    /// <summary>Envíos perdidos por la agencia (17/12/26): KPI EnviosRepuestos y CosteEnviosRepuestos, y GET api/Calidad/Agencias.</summary>
    [TestClass]
    public class KpisEnviosRepuestosTests
    {
        private static readonly DateTime LUNES = new DateTime(2026, 11, 2);

        private static LecturaEnviosAgenciasKpi Lectura() => new LecturaEnviosAgenciasKpi
        {
            Disponible = true,
            Agencias = new List<EnviosAgenciaKpi>
            {
                new EnviosAgenciaKpi { Agencia = 2, NombreAgencia = "OnTime", Envios = 200, Repuestos = 1, Coste = 30m },
                new EnviosAgenciaKpi { Agencia = 1, NombreAgencia = "GLS", Envios = 300, Repuestos = 3, Coste = 120.456m, Recuperados = 1 },
                new EnviosAgenciaKpi { Agencia = 8, NombreAgencia = "Sin envíos", Envios = 0 }
            }
        };

        [TestMethod]
        public void Porcentaje_PorAgenciaYEmpresa_ConNumeradorYDenominador()
        {
            List<ValorKpi> v = new KpiEnviosRepuestos().Calcular(new PeriodoKpi(LUNES), new FuentesKpiFalsas { EnviosDeAgencias = Lectura() });

            CollectionAssert.AreEqual(new[] { "1", "2", "1" }, v.Select(x => x.Dueno).ToList(), "Agencias por número, sin las de cero envíos, y la empresa al final");
            ValorKpi gls = v[0];
            Assert.AreEqual(TipoDuenoKpi.Agencia, gls.TipoDueno);
            Assert.AreEqual(1.0m, gls.Valor);
            Assert.AreEqual(3m, gls.Numerador);
            Assert.AreEqual(300m, gls.Denominador);
            StringAssert.Contains(gls.Detalle, "GLS");
            StringAssert.Contains(gls.Detalle, "volvieron al almacén");
            ValorKpi empresa = v[2];
            Assert.AreEqual(TipoDuenoKpi.Empresa, empresa.TipoDueno);
            Assert.AreEqual(0.8m, empresa.Valor);
            Assert.AreEqual(500m, empresa.Denominador);
            Assert.IsFalse(v.Any(x => x.Detalle.Contains("€")), "El % no lleva euros");
        }

        [TestMethod]
        public void Coste_EnEuros_SinLosRecuperados()
        {
            List<ValorKpi> v = new KpiCosteEnviosRepuestos().Calcular(new PeriodoKpi(LUNES), new FuentesKpiFalsas { EnviosDeAgencias = Lectura() });

            Assert.AreEqual(120.46m, v[0].Valor);
            Assert.AreEqual(150.46m, v[2].Valor);
            Assert.AreEqual(UnidadKpi.Euros, new KpiCosteEnviosRepuestos().Unidad);
        }

        [TestMethod]
        public void SinLaTabla_NadaQueGuardar()
        {
            Assert.AreEqual(0, new KpiEnviosRepuestos().Calcular(new PeriodoKpi(LUNES), new FuentesKpiFalsas { EnviosDeAgencias = new LecturaEnviosAgenciasKpi() }).Count);
        }

        [TestMethod]
        public void Catalogo_LosDos_PorFechaDelEnvio_MaduranYSinUmbrales()
        {
            IKpiTablero porcentaje = CatalogoKpiTablero.Buscar(KpiEnviosRepuestos.CLAVE);
            IKpiTablero coste = CatalogoKpiTablero.Buscar(KpiCosteEnviosRepuestos.CLAVE);

            Assert.IsNotNull(porcentaje);
            Assert.IsNotNull(coste);
            Assert.AreEqual(SentidoKpi.MenosEsMejor, porcentaje.Sentido);
            Assert.AreEqual(KpiEnviosRepuestosBase.DIAS_MADURACION, coste.DiasMaduracion);
            CollectionAssert.AreEqual(new[] { TipoDuenoKpi.Agencia, TipoDuenoKpi.Empresa }, porcentaje.TiposDueno.ToList());
            Assert.AreEqual(SemanaKpi.SEMANAS_RECALCULAR_POR_DEFECTO, coste.SemanasRecalcularSiempre);
        }

        [TestMethod]
        public void ReglaKpiCoste_SoloElDeEuros_YLaMismaReglaQueLosPerdidos()
        {
            IKpiTablero coste = CatalogoKpiTablero.Buscar(KpiCosteEnviosRepuestos.CLAVE);

            Assert.IsTrue(ReglaKpiCoste.SoloConPermiso(coste));
            Assert.IsFalse(ReglaKpiCoste.SoloConPermiso(CatalogoKpiTablero.Buscar(KpiEnviosRepuestos.CLAVE)));
            Assert.IsTrue(ReglaKpiCoste.PuedeVer(coste, Usuario(NestoAPI.Models.Constantes.GruposSeguridad.COMPRAS)));
            Assert.IsTrue(ReglaKpiCoste.PuedeVer(coste, Usuario(NestoAPI.Models.Constantes.GruposSeguridad.DIRECCION)));
            Assert.IsFalse(ReglaKpiCoste.PuedeVer(coste, Usuario(NestoAPI.Models.Constantes.GruposSeguridad.ALMACEN)));
            Assert.IsTrue(ReglaKpiCoste.PuedeVer(KpiEnviosRepuestos.CLAVE, Usuario(NestoAPI.Models.Constantes.GruposSeguridad.ALMACEN)));
            Assert.IsFalse(ReglaKpiCoste.SinCoste(CatalogoKpiTablero.Todos).Any(k => k.Clave == KpiCosteEnviosRepuestos.CLAVE));
        }

        [TestMethod]
        public void CorreoSemanal_SinElKpiDeCoste()
        {
            var t = new DatosTableroResumen();

            Assert.IsFalse(t.Catalogo.Any(ReglaKpiCoste.SoloConPermiso));
            Assert.IsTrue(t.Catalogo.Any(k => k.Clave == KpiEnviosRepuestos.CLAVE));
            Assert.AreEqual("Agencia 1", ReglaCorreoResumenSemanal.NombreDueno(TipoDuenoKpi.Agencia, "1"));
        }

        [TestMethod]
        public void TiposDueno_AgenciaNecesitaSuScript_YSoloSeQuitanLosSospechosos()
        {
            var filas = new List<ValorKpi>
            {
                new ValorKpi { TipoDueno = TipoDuenoKpi.Agencia, Dueno = "1" },
                new ValorKpi { TipoDueno = TipoDuenoKpi.Empresa, Dueno = "1" }
            };

            Assert.IsTrue(ReglaTiposDuenoGuardables.NecesitaScript(TipoDuenoKpi.Agencia));
            Assert.AreEqual(ReglaTiposDuenoGuardables.SCRIPT_AGENCIA, ReglaTiposDuenoGuardables.ScriptDe(TipoDuenoKpi.Agencia));
            CollectionAssert.AreEqual(new[] { TipoDuenoKpi.Agencia }, ReglaTiposDuenoGuardables.NuevosEn(filas));
            List<ValorKpi> quedan = ReglaTiposDuenoGuardables.Sin(filas, new HashSet<TipoDuenoKpi> { TipoDuenoKpi.Agencia }, out int fuera);
            Assert.AreEqual(1, fuera);
            Assert.AreEqual(TipoDuenoKpi.Empresa, quedan.Single().TipoDueno);
            StringAssert.Contains(ReglaTiposDuenoGuardables.MensajeFilasFuera("EnviosRepuestos", LUNES, 1, new[] { TipoDuenoKpi.Agencia }),
                ReglaTiposDuenoGuardables.SCRIPT_AGENCIA);
            StringAssert.Contains(ReglaTiposDuenoGuardables.MensajeUmbrales(TipoDuenoKpi.Agencia), ReglaTiposDuenoGuardables.SCRIPT_AGENCIA);
        }

        [TestMethod]
        public void Identidad_NadieEsDuenoDeUnaAgencia()
        {
            var quien = new IdentidadTablero { Usuario = "Carlos", EsDireccion = true };

            List<DuenoKpi> duenos = quien.Duenos(new KpiEnviosRepuestos());

            Assert.IsTrue(duenos.All(d => d.Tipo == TipoDuenoKpi.Empresa), "Dirección solo tiene el de la empresa");
        }

        [TestMethod]
        public void Lector_SinTabla_YConFilas()
        {
            var sin = new DataTable();
            _ = sin.Columns.Add("Disponible", typeof(bool));
            _ = sin.Rows.Add(false);
            Assert.IsFalse(FuentesKpiSql.LeerEnviosAgencias(sin.CreateDataReader()).Disponible);

            var si = new DataTable();
            _ = si.Columns.Add("Disponible", typeof(bool));
            _ = si.Rows.Add(true);
            var filas = new DataTable();
            foreach (string c in new[] { "Agencia", "Envios", "Repuestos", "Recuperados" })
            {
                _ = filas.Columns.Add(c, typeof(int));
            }
            _ = filas.Columns.Add("NombreAgencia", typeof(string));
            _ = filas.Columns.Add("Coste", typeof(decimal));
            _ = filas.Rows.Add(1, 300, 3, 0, "GLS", 99.5m);
            var ds = new DataSet();
            ds.Tables.Add(si);
            ds.Tables.Add(filas);

            LecturaEnviosAgenciasKpi l = FuentesKpiSql.LeerEnviosAgencias(ds.CreateDataReader());

            Assert.IsTrue(l.Disponible);
            Assert.AreEqual(99.5m, l.Agencias.Single().Coste);
            Assert.AreEqual("GLS", l.Agencias.Single().NombreAgencia);
        }

        [TestMethod]
        public void Sql_TramitadosPorFechaDelEnvio_SinRepartoPropioNiAnulados()
        {
            string sql = FuentesKpiSql.SQL_ENVIOS_AGENCIAS;

            StringAssert.Contains(sql, "e.Fecha >= @desde AND e.Fecha < @hasta AND e.Estado >= 1");
            StringAssert.Contains(sql, "e.Agencia <> 14");
            StringAssert.Contains(sql, "p.Estado <> 'Anulada'");
            StringAssert.Contains(sql, "ISNULL(p.Aparecido, '') <> 'HaVuelto'");
        }

        // ---------------------------------------------------------------- Controlador

        private static CalidadTableroController Controlador(LecturaEnviosAgenciasKpi lectura, IPrincipal usuario)
        {
            var repo = new RepositorioTableroEnMemoria();
            return new CalidadTableroController(() => repo, () => new FuentesKpiFalsas { EnviosDeAgencias = lectura }, A.Fake<IProgramadorTablero>(),
                () => new DateTime(2026, 12, 17, 10, 0, 0), u => Task.FromResult(new IdentidadTablero { Usuario = "X" }))
            {
                User = usuario,
                Request = new HttpRequestMessage()
            };
        }

        [TestMethod]
        public void Agencias_CosteSoloAComprasDireccionEInformatica()
        {
            var almacen = Controlador(Lectura(), Usuario(NestoAPI.Models.Constantes.GruposSeguridad.ALMACEN)).GetAgencias() as OkNegotiatedContentResult<List<CalidadAgenciaDTO>>;
            var compras = Controlador(Lectura(), Usuario(NestoAPI.Models.Constantes.GruposSeguridad.COMPRAS)).GetAgencias() as OkNegotiatedContentResult<List<CalidadAgenciaDTO>>;

            Assert.AreEqual(2, almacen.Content.Count, "Sin la de cero envíos");
            Assert.IsTrue(almacen.Content.All(a => a.Coste == null));
            CalidadAgenciaDTO gls = compras.Content.First(a => a.Agencia == 1);
            Assert.AreEqual(120.46m, gls.Coste);
            Assert.AreEqual(1.0m, gls.PorcentajeRepuestos);
            Assert.AreEqual("GLS", gls.NombreAgencia);
        }

        [TestMethod]
        public void Agencias_SinScript503_FechasAlReves400_ClienteTienda403()
        {
            var sin = Controlador(new LecturaEnviosAgenciasKpi(), Usuario(NestoAPI.Models.Constantes.GruposSeguridad.ALMACEN)).GetAgencias() as NegotiatedContentResult<string>;
            Assert.AreEqual(HttpStatusCode.ServiceUnavailable, sin.StatusCode);

            Assert.IsInstanceOfType(Controlador(Lectura(), Usuario(NestoAPI.Models.Constantes.GruposSeguridad.ALMACEN)).GetAgencias(new DateTime(2026, 12, 2), new DateTime(2026, 12, 1)),
                typeof(BadRequestErrorMessageResult));

            var identidad = new ClaimsIdentity(new[] { new Claim(ClaimTypes.Name, "tienda"), new Claim("cliente", "1000") }, "Bearer");
            var tienda = Controlador(Lectura(), new ClaimsPrincipal(identidad)).GetAgencias() as NegotiatedContentResult<string>;
            Assert.AreEqual(HttpStatusCode.Forbidden, tienda.StatusCode);
        }

        [TestMethod]
        public async Task Semanas_DelKpiDeCoste_403SinPermiso()
        {
            var r = await Controlador(Lectura(), Usuario(NestoAPI.Models.Constantes.GruposSeguridad.ALMACEN)).GetSemanas(KpiCosteEnviosRepuestos.CLAVE) as NegotiatedContentResult<string>;

            Assert.AreEqual(HttpStatusCode.Forbidden, r.StatusCode);
            Assert.AreEqual(CalidadTableroController.MENSAJE_SIN_PERMISO_COSTE, r.Content);
        }

        private static IPrincipal Usuario(params string[] roles) => new GenericPrincipal(new GenericIdentity(@"NUEVAVISION\Prueba", "Bearer"), roles);
    }
}
