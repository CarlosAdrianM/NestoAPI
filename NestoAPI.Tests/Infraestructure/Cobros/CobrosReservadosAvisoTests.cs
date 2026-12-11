using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Infraestructure.Cobros.EfectosLiquidados;
using NestoAPI.Infraestructure.Exceptions;
using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Mail;
using System.Threading.Tasks;
using System.Web.Http.Results;

namespace NestoAPI.Tests.Infraestructure.Cobros
{
    internal partial class RepositorioEfectosLiquidadosEnMemoria
    {
        public Task<List<CobroReservadoDTO>> LeerReservas(string estado)
            => Task.FromResult(Reservas.Where(r => estado == null || r.Estado == estado).ToList());

        public Task MarcarAvisadas(IEnumerable<int> ids)
        {
            foreach (CobroReservadoDTO r in Reservas.Where(r => ids.Contains(r.Id) && r.Estado == "Reservado"))
            {
                r.Estado = "Avisado";
            }
            return Task.CompletedTask;
        }

        public Task<bool> Liberar(int id, string usuario, string motivo)
        {
            CobroReservadoDTO r = Reservas.FirstOrDefault(x => x.Id == id && (x.Estado == "Reservado" || x.Estado == "Avisado"));
            if (r == null)
            {
                return Task.FromResult(false);
            }
            r.Estado = "Liberado";
            r.Detalle += $" liberada por {usuario}: {motivo}";
            return Task.FromResult(true);
        }
    }

    [TestClass]
    public class CobrosReservadosAvisoTests
    {
        private static readonly DateTime HOY = new DateTime(2026, 12, 16, 8, 40, 0); // miércoles

        private static CobroReservadoDTO Reserva(int id, string estado = "Reservado", string estrategia = "ReciboGirado", DateTime? limite = null)
            => new CobroReservadoDTO
            {
                Id = id,
                Empresa = "1",
                Cliente = "39346",
                Contacto = "0",
                Documento = "NV2619417",
                Efecto = "1",
                Estrategia = estrategia,
                Estado = estado,
                ImporteCobro = 124M,
                FechaCobro = new DateTime(2026, 12, 3),
                FechaGiro = new DateTime(2026, 12, 2),
                FechaLimiteAviso = limite ?? new DateTime(2026, 12, 16),
                Clave = Guid.NewGuid()
            };

        [TestMethod]
        public void ParaAvisar_SoloReciboGiradoReservadoConLaFechaLlegada()
        {
            var reservas = new[]
            {
                Reserva(1),
                Reserva(2, limite: new DateTime(2026, 12, 17)),
                Reserva(3, estado: "Avisado"),
                Reserva(4, estrategia: "Defecto"),
                Reserva(5, limite: new DateTime(2026, 12, 10)),
                Reserva(6, estado: "Liberado")
            };
            CollectionAssert.AreEqual(new[] { 5, 1 }, ReglaAvisoCobrosReservados.ParaAvisar(reservas, HOY).Select(r => r.Id).ToArray());
        }

        private sealed class Montaje
        {
            public RepositorioEfectosLiquidadosEnMemoria Repo { get; } = new RepositorioEfectosLiquidadosEnMemoria();
            public List<MailMessage> Correos { get; } = new List<MailMessage>();
            public List<string> Campana { get; } = new List<string>();
            public bool CorreoFunciona { get; set; } = true;
            public bool Laborable { get; set; } = true;

            public AvisoCobrosReservadosJobsService Servicio => new AvisoCobrosReservadosJobsService(Repo, _ => Laborable,
                m => { Correos.Add(m); return CorreoFunciona; },
                (u, n) => { Campana.Add(u); return Task.CompletedTask; },
                () => new List<string> { "Alfredo", "NUEVAVISION\\alfredo", "Lidia" },
                _ => { });
        }

        [TestMethod]
        public async Task Job_AvisaUnaVez_CorreoYCampana_YLaReservaPasaAAvisado()
        {
            var m = new Montaje();
            m.Repo.Reservas.Add(Reserva(1));
            ResultadoAvisoCobrosReservados r = await m.Servicio.EjecutarAsync(HOY);
            Assert.IsTrue(r.Avisado);
            Assert.AreEqual(1, m.Correos.Count);
            Assert.AreEqual("administracion@nuevavision.es", m.Correos[0].To.Single().Address);
            StringAssert.Contains(m.Correos[0].Subject, "Un cobro reservado de 124,00 €");
            CollectionAssert.AreEqual(new[] { "NUEVAVISION\\Alfredo", "NUEVAVISION\\Lidia" }, m.Campana);
            Assert.AreEqual("Avisado", m.Repo.Reservas[0].Estado);

            ResultadoAvisoCobrosReservados otraVez = await m.Servicio.EjecutarAsync(HOY.AddDays(1));
            Assert.IsFalse(otraVez.Avisado);
            Assert.AreEqual(1, m.Correos.Count);
        }

        [TestMethod]
        public async Task Job_SinCorreo_NoMarcaYMananaReintenta()
        {
            var m = new Montaje { CorreoFunciona = false };
            m.Repo.Reservas.Add(Reserva(1));
            ResultadoAvisoCobrosReservados r = await m.Servicio.EjecutarAsync(HOY);
            Assert.IsFalse(r.Avisado);
            Assert.AreEqual("Reservado", m.Repo.Reservas[0].Estado);
            Assert.AreEqual(0, m.Campana.Count);
        }

        [TestMethod]
        public async Task Job_FestivoOSinTabla_NoHaceNada()
        {
            var m = new Montaje { Laborable = false };
            m.Repo.Reservas.Add(Reserva(1));
            Assert.AreEqual("Hoy no es laborable.", (await m.Servicio.EjecutarAsync(HOY)).Motivo);
            m.Laborable = true;
            m.Repo.HayTabla = false;
            Assert.AreEqual("Falta dbo.CobrosReservados.", (await m.Servicio.EjecutarAsync(HOY)).Motivo);
            Assert.AreEqual(0, m.Correos.Count);
        }

        [TestMethod]
        public async Task Job_PrimeroLiquidaLoDevuelto()
        {
            var m = new Montaje();
            m.Repo.ConImpagado.Add(new ReservaConImpagado { Id = 7, PendienteCobro = -124M, NumOrdenImpagado = 1, PendienteImpagado = 121M, NumOrdenGastos = 2, PendienteGastos = 3M });
            ResultadoAvisoCobrosReservados r = await m.Servicio.EjecutarAsync(HOY);
            CollectionAssert.AreEqual(new[] { 7 }, m.Repo.Liquidadas);
            Assert.AreEqual("Liquidado", r.Liquidacion.Reservas.Single().Estado);
        }

        [TestMethod]
        public void Cron_LunesAViernesALas840()
        {
            Assert.AreEqual("cobros-reservados", AvisoCobrosReservadosJobsService.JOB_ID);
            Assert.AreEqual("40 8 * * 1-5", AvisoCobrosReservadosJobsService.CRON);
        }

        // ---------- Lista y liberar ----------

        private static ServicioCobroEfectoLiquidado Servicio(RepositorioEfectosLiquidadosEnMemoria repo)
            => new ServicioCobroEfectoLiquidado(repo, EfectosLiquidadosTests.Estrategias(), () => HOY);

        [TestMethod]
        public async Task Liberar_EnsayoNoCambia_DeVerdadPasaALiberado()
        {
            var repo = new RepositorioEfectosLiquidadosEnMemoria();
            repo.Reservas.Add(Reserva(1, estado: "Avisado"));
            CobroReservadoDTO ensayo = await Servicio(repo).Liberar(1, true, "Devuelto por transferencia", "NUEVAVISION\\Alfredo");
            Assert.AreEqual("Avisado", ensayo.Estado);
            Assert.AreEqual("Avisado", repo.Reservas[0].Estado);
            CobroReservadoDTO hecho = await Servicio(repo).Liberar(1, false, "Devuelto por transferencia", "NUEVAVISION\\Alfredo");
            Assert.AreEqual("Liberado", hecho.Estado);
            StringAssert.Contains(repo.Reservas[0].Detalle, "Devuelto por transferencia");
        }

        [TestMethod]
        public async Task Liberar_NoViva_409_YNoExiste_404()
        {
            var repo = new RepositorioEfectosLiquidadosEnMemoria();
            repo.Reservas.Add(Reserva(1, estado: "Liquidado"));
            NestoBusinessException ex = await Assert.ThrowsExceptionAsync<NestoBusinessException>(() => Servicio(repo).Liberar(1, false, null, "x"));
            Assert.AreEqual(HttpStatusCode.Conflict, ex.StatusCode);
            Assert.AreEqual("RESERVA_NO_VIVA", ex.GetErrorCode());
            ex = await Assert.ThrowsExceptionAsync<NestoBusinessException>(() => Servicio(repo).Liberar(99, false, null, "x"));
            Assert.AreEqual(HttpStatusCode.NotFound, ex.StatusCode);
        }

        [TestMethod]
        public async Task Reservas_EstadoQueNoExiste_400_YSinEstadoTodas()
        {
            var repo = new RepositorioEfectosLiquidadosEnMemoria();
            repo.Reservas.Add(Reserva(1));
            repo.Reservas.Add(Reserva(2, estado: "Liberado"));
            await Assert.ThrowsExceptionAsync<NestoBusinessException>(() => Servicio(repo).Reservas("Cobrado"));
            Assert.AreEqual(2, (await Servicio(repo).Reservas(null)).Count);
            Assert.AreEqual(1, (await Servicio(repo).Reservas("liberado")).Count);
        }

        [TestMethod]
        public async Task Controlador_ReservadosYLiberar_SoloAdministracion()
        {
            var repo = new RepositorioEfectosLiquidadosEnMemoria();
            var tienda = EfectosLiquidadosTests.Controlador("Tiendas", repo);
            Assert.AreEqual(HttpStatusCode.Forbidden, ((NegotiatedContentResult<string>)await tienda.GetReservados()).StatusCode);
            Assert.AreEqual(HttpStatusCode.Forbidden, ((NegotiatedContentResult<string>)await tienda.PostLiberar(1)).StatusCode);
            var admin = EfectosLiquidadosTests.Controlador(Constantes.GruposSeguridad.INFORMATICA, repo);
            Assert.IsInstanceOfType(await admin.GetReservados(), typeof(OkNegotiatedContentResult<List<CobroReservadoDTO>>));
        }
    }
}
