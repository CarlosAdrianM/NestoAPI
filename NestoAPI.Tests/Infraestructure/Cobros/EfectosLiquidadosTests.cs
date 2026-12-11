using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Controllers;
using NestoAPI.Infraestructure.Cobros.EfectosLiquidados;
using NestoAPI.Infraestructure.Exceptions;
using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Security.Principal;
using System.Threading.Tasks;
using System.Web.Http.Results;

namespace NestoAPI.Tests.Infraestructure.Cobros
{
    /// <summary>Doble en memoria del repositorio del pago de efectos liquidados.</summary>
    internal partial class RepositorioEfectosLiquidadosEnMemoria : IRepositorioEfectosLiquidados
    {
        public bool HayTabla { get; set; } = true;
        public List<EfectoLiquidadoLeido> Efectos { get; } = new List<EfectoLiquidadoLeido>();
        public DateTime? DesdeLeido { get; private set; }

        public Task<bool> ExisteTabla() => Task.FromResult(HayTabla);

        public Task<List<EfectoLiquidadoLeido>> LeerLiquidados(string cliente, DateTime desde)
        {
            DesdeLeido = desde;
            return Task.FromResult(Efectos.Where(e => e.Cliente == cliente && e.ImportePdte == 0 && e.Fecha >= desde).ToList());
        }
    }

    [TestClass]
    public partial class EfectosLiquidadosTests
    {
        internal static readonly DateTime HOY = new DateTime(2026, 12, 11, 10, 0, 0); // viernes

        internal static EfectoLiquidadoLeido Recibo(int id = 100, decimal importe = 121.00M, DateTime? giro = null, bool devuelto = false, bool reserva = false)
            => new EfectoLiquidadoLeido
            {
                Id = id,
                Empresa = "1",
                Cliente = "39346",
                Contacto = "0",
                TipoApunte = "2",
                Documento = "NV2619417",
                Efecto = "1",
                Importe = importe,
                ImportePdte = 0,
                Fecha = new DateTime(2026, 11, 2),
                Vencimiento = new DateTime(2026, 12, 2),
                FormaPago = "RCB",
                Remesa = 4321,
                FechaGiro = giro ?? new DateTime(2026, 12, 2),
                Delegacion = "ALG",
                FormaVenta = "VAR",
                YaDevuelto = devuelto,
                ReservaViva = reserva
            };

        internal static EfectoLiquidadoLeido Pagado(int id = 200)
        {
            EfectoLiquidadoLeido e = Recibo(id);
            e.TipoApunte = "1";
            e.FormaPago = "EFC";
            e.Remesa = null;
            e.FechaGiro = null;
            e.Documento = "NV2619500";
            return e;
        }

        internal static List<IEstrategiaEfectoLiquidado> Estrategias(int dias = 10, Func<DateTime, bool> festivo = null)
            => SelectorEstrategiaEfectoLiquidado.Crear(dias, festivo ?? (_ => false));

        // ---------- A1: estrategias y clasificación ----------

        [TestMethod]
        public void Estrategia_ReciboGiradoSinDevolver_EsReciboGiradoConGastosYFechaLimite()
        {
            EfectoLiquidadoDTO fila = SelectorEstrategiaEfectoLiquidado.Fila(Estrategias(), Recibo());
            Assert.AreEqual(ReglasEfectosLiquidados.ESTRATEGIA_RECIBO_GIRADO, fila.Estrategia);
            Assert.AreEqual(3.00M, fila.GastosPrevistos);
            // Giro el miércoles 02/12: 10 laborables (sin festivos) → miércoles 16/12
            Assert.AreEqual(new DateTime(2026, 12, 16), fila.FechaLimiteDevolucion);
        }

        [TestMethod]
        public void Estrategia_ReciboYaDevuelto_EsDefectoSinGastos()
        {
            EfectoLiquidadoDTO fila = SelectorEstrategiaEfectoLiquidado.Fila(Estrategias(), Recibo(devuelto: true));
            Assert.AreEqual(ReglasEfectosLiquidados.ESTRATEGIA_DEFECTO, fila.Estrategia);
            Assert.AreEqual(0M, fila.GastosPrevistos);
            Assert.IsNull(fila.FechaLimiteDevolucion);
            Assert.IsTrue(fila.YaDevuelto);
        }

        [TestMethod]
        public void Estrategia_FacturaPagadaEnEfectivo_EsDefecto()
        {
            Assert.AreEqual(ReglasEfectosLiquidados.ESTRATEGIA_DEFECTO, SelectorEstrategiaEfectoLiquidado.Fila(Estrategias(), Pagado()).Estrategia);
        }

        [TestMethod]
        public void Estrategia_CarteraRcbSinRemesa_EsDefecto()
        {
            EfectoLiquidadoLeido e = Recibo();
            e.Remesa = null;
            Assert.AreEqual(ReglasEfectosLiquidados.ESTRATEGIA_DEFECTO, SelectorEstrategiaEfectoLiquidado.Fila(Estrategias(), e).Estrategia);
        }

        [TestMethod]
        public void SumarLaborables_SaltaFinesDeSemanaYFestivos()
        {
            // Viernes 04/12 + 3 laborables: lunes 7, (martes 8 festivo), miércoles 9, jueves 10
            Assert.AreEqual(new DateTime(2026, 12, 10),
                ReglasEfectosLiquidados.SumarLaborables(new DateTime(2026, 12, 4), 3, d => d == new DateTime(2026, 12, 8)));
            // Si el calendario falla, el día cuenta
            Assert.AreEqual(new DateTime(2026, 12, 8),
                ReglasEfectosLiquidados.SumarLaborables(new DateTime(2026, 12, 4), 2, d => throw new InvalidOperationException()));
        }

        [DataTestMethod]
        [DataRow(null, 10)]
        [DataRow("", 10)]
        [DataRow("abc", 10)]
        [DataRow("0", 10)]
        [DataRow("15", 15)]
        [DataRow(" 7 ", 7)]
        [DataRow("61", 10)]
        public void DiasAviso_ParametroODiez(string valor, int esperado)
        {
            Assert.AreEqual(esperado, ReglasEfectosLiquidados.DiasAviso(valor));
        }

        [TestMethod]
        public void Meses_PorDefecto3YComoMucho24()
        {
            Assert.AreEqual(3, ReglasEfectosLiquidados.Meses(null));
            Assert.AreEqual(3, ReglasEfectosLiquidados.Meses(0));
            Assert.AreEqual(12, ReglasEfectosLiquidados.Meses(12));
            Assert.AreEqual(3, ReglasEfectosLiquidados.Meses(25));
        }

        [TestMethod]
        public async Task Liquidados_LeeDesdeLosMesesYDaLaEstrategiaDeCadaUno()
        {
            var repo = new RepositorioEfectosLiquidadosEnMemoria();
            repo.Efectos.Add(Recibo(1));
            repo.Efectos.Add(Pagado(2));
            var servicio = new ServicioCobroEfectoLiquidado(repo, Estrategias(), () => HOY);

            List<EfectoLiquidadoDTO> filas = await servicio.Liquidados(" 39346 ", null);

            Assert.AreEqual(new DateTime(2026, 9, 11), repo.DesdeLeido);
            Assert.AreEqual(2, filas.Count);
            Assert.AreEqual("ReciboGirado", filas.Single(f => f.Id == 1).Estrategia);
            Assert.AreEqual("Defecto", filas.Single(f => f.Id == 2).Estrategia);
        }

        [TestMethod]
        public async Task Liquidados_SinTabla_503Claro()
        {
            var repo = new RepositorioEfectosLiquidadosEnMemoria { HayTabla = false };
            var servicio = new ServicioCobroEfectoLiquidado(repo, Estrategias(), () => HOY);
            NestoBusinessException ex = await Assert.ThrowsExceptionAsync<NestoBusinessException>(() => servicio.Liquidados("39346", 3));
            Assert.AreEqual(HttpStatusCode.ServiceUnavailable, ex.StatusCode);
            Assert.AreEqual(ReglasEfectosLiquidados.CODIGO_SIN_TABLA, ex.GetErrorCode());
        }

        // ---------- Controlador: permisos y 503 ----------

        internal static CobrosEfectosLiquidadosController Controlador(string grupo, RepositorioEfectosLiquidadosEnMemoria repo)
            => new CobrosEfectosLiquidadosController
            {
                User = new GenericPrincipal(new GenericIdentity("NUEVAVISION\\Alfredo", "Bearer"), grupo == null ? new string[0] : new[] { grupo }),
                Servicio = () => new ServicioCobroEfectoLiquidado(repo, Estrategias(), () => HOY)
            };

        [DataTestMethod]
        [DataRow(Constantes.GruposSeguridad.ADMINISTRACION)]
        [DataRow(Constantes.GruposSeguridad.DIRECCION)]
        [DataRow("Tiendas")]
        [DataRow(null)]
        public async Task Controlador_Lista_CualquierEmpleado(string grupo)
        {
            var repo = new RepositorioEfectosLiquidadosEnMemoria();
            repo.Efectos.Add(Recibo(1));
            var r = await Controlador(grupo, repo).GetEfectosLiquidados("39346") as OkNegotiatedContentResult<List<EfectoLiquidadoDTO>>;
            Assert.IsNotNull(r);
            Assert.AreEqual(1, r.Content.Count);
        }

        [TestMethod]
        public async Task Controlador_SinAutenticar_403()
        {
            CobrosEfectosLiquidadosController c = Controlador(null, new RepositorioEfectosLiquidadosEnMemoria());
            c.User = new GenericPrincipal(new GenericIdentity(string.Empty), new string[0]);
            var r = await c.GetEfectosLiquidados("39346") as NegotiatedContentResult<string>;
            Assert.IsNotNull(r);
            Assert.AreEqual(HttpStatusCode.Forbidden, r.StatusCode);
        }

        [TestMethod]
        public async Task Controlador_SinTabla_503ConCodigo()
        {
            var r = await Controlador(Constantes.GruposSeguridad.ADMINISTRACION, new RepositorioEfectosLiquidadosEnMemoria { HayTabla = false })
                .GetEfectosLiquidados("39346") as NegotiatedContentResult<Dictionary<string, object>>;
            Assert.IsNotNull(r);
            Assert.AreEqual(HttpStatusCode.ServiceUnavailable, r.StatusCode);
            var error = (Dictionary<string, object>)r.Content["error"];
            Assert.AreEqual("COBROS_RESERVADOS_SIN_TABLA", error["code"]);
        }

        [TestMethod]
        public void Sql_Liquidados_UnaConsultaEmpresas1y3TiposYPendienteCero()
        {
            string sql = RepositorioEfectosLiquidadosSql.SQL_LIQUIDADOS;
            StringAssert.Contains(sql, "e.Empresa IN (@empresa, @espejo) AND e.TipoApunte IN ('1', '2')");
            StringAssert.Contains(sql, "e.ImportePdte = 0");
            StringAssert.Contains(sql, "cr.Estado IN ('Reservado', 'Avisado')");
            StringAssert.Contains(sql, "i.TipoApunte = '4'");
            StringAssert.Contains(sql, "i.Concepto NOT LIKE 'Gastos Impagado %'");
        }
    }
}
