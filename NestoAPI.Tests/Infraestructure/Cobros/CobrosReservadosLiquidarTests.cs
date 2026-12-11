using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Controllers;
using NestoAPI.Infraestructure.Cobros.EfectosLiquidados;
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
    internal partial class RepositorioEfectosLiquidadosEnMemoria
    {
        public List<ReservaConImpagado> ConImpagado { get; } = new List<ReservaConImpagado>();
        public HashSet<int> FallanAlLiquidar { get; } = new HashSet<int>();
        public List<int> Liquidadas { get; } = new List<int>();

        public Task<List<ReservaConImpagado>> LeerReservasConImpagado() => Task.FromResult(ConImpagado.ToList());

        public Task<LiquidacionReservaDTO> Liquidar(ReservaConImpagado reserva, string usuario)
        {
            if (FallanAlLiquidar.Contains(reserva.Id))
            {
                throw new InvalidOperationException("prdLiquidar: estado que bloquea la liquidación");
            }
            Liquidadas.Add(reserva.Id);
            return Task.FromResult(ReglaLiquidacionReserva.Simular(reserva));
        }
    }

    [TestClass]
    public class CobrosReservadosLiquidarTests
    {
        private static ReservaConImpagado Reserva(int id, decimal cobro, decimal impagado, decimal? gastos)
            => new ReservaConImpagado
            {
                Id = id,
                Empresa = "1",
                Cliente = "39346",
                Documento = "NV2619417",
                Efecto = "1",
                NumOrdenCobro = 900,
                PendienteCobro = -cobro,
                NumOrdenImpagado = 950,
                PendienteImpagado = impagado,
                NumOrdenGastos = gastos.HasValue ? 951 : (int?)null,
                PendienteGastos = gastos
            };

        [TestMethod]
        public void Simular_Exacto_CobroImpagadoYGastos_Liquidado()
        {
            LiquidacionReservaDTO l = ReglaLiquidacionReserva.Simular(Reserva(1, 124M, 121M, 3M));
            Assert.AreEqual("Liquidado", l.Estado);
            Assert.AreEqual(0M, l.PendienteCobro);
            Assert.AreEqual(0M, l.PendienteImpagado);
            Assert.AreEqual(0M, l.PendienteGastos);
        }

        [TestMethod]
        public void Simular_SobraCobro_LiquidadoEnParteConElSaldoAFavor()
        {
            LiquidacionReservaDTO l = ReglaLiquidacionReserva.Simular(Reserva(1, 130M, 121M, 3M));
            Assert.AreEqual("LiquidadoEnParte", l.Estado);
            Assert.AreEqual(-6M, l.PendienteCobro);
        }

        [TestMethod]
        public void Simular_FaltanLosGastos_LiquidadoEnParte()
        {
            LiquidacionReservaDTO l = ReglaLiquidacionReserva.Simular(Reserva(1, 121M, 121M, 3M));
            Assert.AreEqual("LiquidadoEnParte", l.Estado);
            Assert.AreEqual(0M, l.PendienteCobro);
            Assert.AreEqual(3M, l.PendienteGastos);
        }

        [TestMethod]
        public void Simular_SinGastos_Liquidado()
        {
            ReservaConImpagado r = Reserva(1, 121M, 121M, null);
            Assert.AreEqual("Liquidado", ReglaLiquidacionReserva.Simular(r).Estado);
            Assert.IsFalse(ReglaLiquidacionReserva.HayQueLiquidarGastos(0M, r));
            Assert.IsFalse(ReglaLiquidacionReserva.HayQueLiquidarGastos(-3M, r), "Sin línea de gastos no hay segunda liquidación");
            Assert.IsTrue(ReglaLiquidacionReserva.HayQueLiquidarGastos(-3M, Reserva(1, 124M, 121M, 3M)));
        }

        [TestMethod]
        public async Task Liquidar_Ensayo_NoTocaNada()
        {
            var repo = new RepositorioEfectosLiquidadosEnMemoria();
            repo.ConImpagado.Add(Reserva(1, 124M, 121M, 3M));
            ResultadoLiquidarReservasDTO r = await new ServicioLiquidarCobrosReservados(repo).Liquidar(true, "x");
            Assert.IsTrue(r.Ensayo);
            Assert.AreEqual(1, r.Reservas.Count);
            Assert.AreEqual(0, repo.Liquidadas.Count);
            StringAssert.StartsWith(r.Mensaje, "Ensayo: 1 liquidados del todo");
        }

        [TestMethod]
        public async Task Liquidar_UnaFalla_LasDemasSiguenYVaAElmah()
        {
            var repo = new RepositorioEfectosLiquidadosEnMemoria();
            repo.ConImpagado.Add(Reserva(1, 124M, 121M, 3M));
            repo.ConImpagado.Add(Reserva(2, 121M, 121M, 3M));
            repo.FallanAlLiquidar.Add(1);
            var elmah = new List<Exception>();
            ResultadoLiquidarReservasDTO r = await new ServicioLiquidarCobrosReservados(repo, elmah.Add).Liquidar(false, null);

            CollectionAssert.AreEqual(new[] { 2 }, repo.Liquidadas);
            Assert.IsNull(r.Reservas.Single(x => x.ReservaId == 1).Estado);
            StringAssert.Contains(r.Reservas.Single(x => x.ReservaId == 1).Error, "bloquea");
            Assert.AreEqual("LiquidadoEnParte", r.Reservas.Single(x => x.ReservaId == 2).Estado);
            Assert.AreEqual(1, elmah.Count);
            StringAssert.StartsWith(elmah[0].Message, "[Cobros reservados]");
        }

        [TestMethod]
        public void Sql_ReservasConImpagado_SoloVivasDeReciboGiradoConImpagadoPendiente()
        {
            string sql = RepositorioEfectosLiquidadosSql.SQL_RESERVAS_CON_IMPAGADO;
            StringAssert.Contains(sql, "cr.Estado IN ('Reservado', 'Avisado') AND cr.Estrategia = 'ReciboGirado'");
            StringAssert.Contains(sql, "i.TipoApunte = '4' AND i.ImportePdte > 0 AND i.Concepto NOT LIKE 'Gastos Impagado %'");
            StringAssert.Contains(sql, "x.Concepto LIKE 'Gastos Impagado %'");
            StringAssert.Contains(RepositorioEfectosLiquidadosSql.SQL_ACTUALIZAR_LIQUIDADA, "WHERE Id = @id AND Estado IN ('Reservado', 'Avisado')");
        }

        [DataTestMethod]
        [DataRow("Tiendas")]
        [DataRow(null)]
        public async Task Controlador_Liquidar_SoloAdministracion_403(string grupo)
        {
            var c = EfectosLiquidadosTests.Controlador(grupo, new RepositorioEfectosLiquidadosEnMemoria());
            var r = await c.PostLiquidarReservados() as NegotiatedContentResult<string>;
            Assert.IsNotNull(r);
            Assert.AreEqual(HttpStatusCode.Forbidden, r.StatusCode);
            StringAssert.Contains(r.Content, "Solo Administración, Dirección o Informática");
        }

        [TestMethod]
        public async Task Controlador_Liquidar_AdministracionEnsayoPorDefecto()
        {
            var repo = new RepositorioEfectosLiquidadosEnMemoria();
            repo.ConImpagado.Add(Reserva(1, 124M, 121M, 3M));
            var r = await EfectosLiquidadosTests.Controlador(Constantes.GruposSeguridad.ADMINISTRACION, repo).PostLiquidarReservados()
                as OkNegotiatedContentResult<ResultadoLiquidarReservasDTO>;
            Assert.IsNotNull(r);
            Assert.IsTrue(r.Content.Ensayo);
            Assert.AreEqual(0, repo.Liquidadas.Count);
        }
    }
}
