using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Controllers;
using NestoAPI.Infraestructure.Sincronizacion.OfertasTienda;
using NestoAPI.Models;
using NestoAPI.Models.Sincronizacion;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using System.Web.Http.Results;
using static NestoAPI.Tests.Infrastructure.Sincronizacion.DatosOfertasTienda;

namespace NestoAPI.Tests.Infrastructure.Sincronizacion
{
    internal class RepositorioOfertasTiendaEnviadasFalso : IRepositorioOfertasTiendaEnviadas
    {
        public bool Tabla { get; set; } = true;
        public List<OfertaTiendaEnviada> Enviadas { get; } = new List<OfertaTiendaEnviada>();

        public bool HayTabla() => Tabla;

        public Task<List<OfertaTiendaEnviada>> LeerTodas(string empresa) => Task.FromResult(Enviadas.Where(e => e.Empresa == empresa).ToList());

        public Task Guardar(OfertaSyncMessage mensaje, string huella, DateTime ahora)
        {
            _ = Enviadas.RemoveAll(e => e.Empresa == mensaje.Empresa && e.Tipo == mensaje.Tipo && e.Id == mensaje.Id);
            Enviadas.Add(new OfertaTiendaEnviada { Empresa = mensaje.Empresa, Tipo = mensaje.Tipo, Id = mensaje.Id, Estado = mensaje.Estado, Huella = huella, FechaEnvio = ahora });
            return Task.CompletedTask;
        }
    }

    /// <summary>
    /// Sincronización sin repetidos de las ofertas N+M (Carlos 09/12/26): la huella del mensaje «Ofertas», el punto único que apunta lo
    /// enviado y el repaso nocturno (solo lo que difiere y la retirada de lo que consta activo y ya no sale).
    /// </summary>
    [TestClass]
    public class OfertasTiendaEnviadasTests
    {
        private static readonly DateTime HOY = new DateTime(2026, 12, 9);
        private static readonly DateTime AHORA = new DateTime(2026, 12, 9, 1, 15, 0);

        private static OfertaSyncMessage Mensaje(int id, string estado = OfertaSyncMessage.ESTADO_ACTIVA, string usuario = "Manuel", DateTime? modificada = null, string[] productos = null)
            => new OfertaSyncMessage
            {
                Tabla = OfertaSyncMessage.TABLA,
                Source = "Nesto",
                Usuario = usuario,
                Empresa = "1",
                Tipo = OfertaSyncMessage.TIPO_NM,
                Id = id,
                Estado = estado,
                Audiencia = 1,
                N = 6,
                M = 1,
                Productos = (productos ?? new string[0]).ToList(),
                Nombre = "6+1",
                FechaModificacion = modificada ?? new DateTime(2026, 12, 1)
            };

        private static OfertaTiendaEnviada Enviada(OfertaSyncMessage m)
            => new OfertaTiendaEnviada { Empresa = m.Empresa, Tipo = m.Tipo, Id = m.Id, Estado = m.Estado, Huella = ReglaRepasoOfertasTienda.Huella(m), FechaEnvio = AHORA.AddDays(-1) };

        // ------------------------------------------------------------------
        // La huella
        // ------------------------------------------------------------------

        [TestMethod]
        public void Huella_SinUsuarioSourceNiFechaModificacion_YConLosProductosEnCualquierOrden()
        {
            string a = ReglaRepasoOfertasTienda.Huella(Mensaje(7, usuario: "Manuel", modificada: new DateTime(2026, 12, 1), productos: new[] { "B", "A" }));
            string b = ReglaRepasoOfertasTienda.Huella(Mensaje(7, usuario: "Repaso", modificada: new DateTime(2026, 12, 9, 1, 15, 0), productos: new[] { "A", "B" }));
            Assert.AreEqual(a, b);
        }

        [TestMethod]
        public void Huella_ElEstadoOLosProductosLaCambian()
        {
            string activa = ReglaRepasoOfertasTienda.Huella(Mensaje(7, productos: new[] { "A" }));
            Assert.AreNotEqual(activa, ReglaRepasoOfertasTienda.Huella(Mensaje(7, OfertaSyncMessage.ESTADO_RETIRADA)));
            Assert.AreNotEqual(activa, ReglaRepasoOfertasTienda.Huella(Mensaje(7, productos: new[] { "A", "C" })));
        }

        // ------------------------------------------------------------------
        // LA REGLA del repaso
        // ------------------------------------------------------------------

        [TestMethod]
        public void Repaso_LoIgualALoEnviadoNoSeManda_LoDistintoYLoNuevoSi()
        {
            OfertaSyncMessage igual = Mensaje(1, productos: new[] { "A" });
            OfertaSyncMessage cambiada = Mensaje(2, productos: new[] { "A", "B" });
            OfertaSyncMessage nueva = Mensaje(3, productos: new[] { "C" });
            List<OfertaTiendaEnviada> enviadas = new List<OfertaTiendaEnviada> { Enviada(Mensaje(1, usuario: "otro", productos: new[] { "A" })), Enviada(Mensaje(2, productos: new[] { "A" })) };

            List<MensajeRepasoOfertaTienda> mandar = ReglaRepasoOfertasTienda.QueMandar(new[] { igual, cambiada, nueva }, enviadas, _ => null, "1", "Repaso", AHORA);

            CollectionAssert.AreEqual(new[] { 2, 3 }, mandar.Select(m => m.Mensaje.Id).ToArray());
            Assert.AreEqual(MensajeRepasoOfertaTienda.MOTIVO_CAMBIO, mandar[0].Motivo);
            Assert.AreEqual(MensajeRepasoOfertaTienda.MOTIVO_NUEVA, mandar[1].Motivo);
        }

        [TestMethod]
        public void Repaso_LaQueConstaActivaYYaNoSale_SeRetira_ConSusDatosSiLaFilaSigue()
        {
            List<OfertaTiendaEnviada> enviadas = new List<OfertaTiendaEnviada>
            {
                Enviada(Mensaje(8, productos: new[] { "A" })),                                   // borrada fuera de la API
                Enviada(Mensaje(9, productos: new[] { "B" })),                                   // audiencia 0 desde Nesto viejo
                Enviada(Mensaje(10, OfertaSyncMessage.ESTADO_RETIRADA))                // ya retirada: no se repite
            };
            FilaOfertaTienda sinAudiencia = Oferta(9, "B", audiencia: 0);

            List<MensajeRepasoOfertaTienda> mandar = ReglaRepasoOfertasTienda.QueMandar(new OfertaSyncMessage[0], enviadas,
                id => id == 9 ? sinAudiencia : null, "1", "Repaso", AHORA);

            CollectionAssert.AreEqual(new[] { 8, 9 }, mandar.Select(m => m.Mensaje.Id).ToArray());
            Assert.IsTrue(mandar.All(m => m.Mensaje.Estado == OfertaSyncMessage.ESTADO_RETIRADA && m.Mensaje.Productos.Count == 0));
            Assert.IsTrue(mandar.All(m => m.Motivo == MensajeRepasoOfertaTienda.MOTIVO_YA_NO_ACTIVA));
            Assert.AreEqual(AHORA, mandar[0].Mensaje.FechaModificacion, "Borrada: la fecha es la de ahora");
            Assert.AreEqual(6, mandar[1].Mensaje.N, "Con la fila: sus datos");
        }

        // ------------------------------------------------------------------
        // El punto único
        // ------------------------------------------------------------------

        [TestMethod]
        public async Task Enviador_PublicaYDespuesApuntaLaHuella()
        {
            RepositorioOfertasTiendaEnviadasFalso repo = new RepositorioOfertasTiendaEnviadasFalso();
            List<OfertaSyncMessage> publicados = new List<OfertaSyncMessage>();
            EnviadorOfertasTienda enviador = new EnviadorOfertasTienda(m => { publicados.Add(m); return Task.CompletedTask; }, repo, () => AHORA);

            await enviador.Enviar(Mensaje(5, productos: new[] { "A" }));

            Assert.AreEqual(1, publicados.Count);
            OfertaTiendaEnviada apuntada = repo.Enviadas.Single();
            Assert.AreEqual(ReglaRepasoOfertasTienda.Huella(Mensaje(5, productos: new[] { "A" })), apuntada.Huella);
            Assert.AreEqual(OfertaSyncMessage.ESTADO_ACTIVA, apuntada.Estado);
        }

        [TestMethod]
        public async Task Enviador_SiPubSubFalla_NoApuntaNada()
        {
            RepositorioOfertasTiendaEnviadasFalso repo = new RepositorioOfertasTiendaEnviadasFalso();
            EnviadorOfertasTienda enviador = new EnviadorOfertasTienda(m => throw new TimeoutException("Pub/Sub"), repo, () => AHORA);

            _ = await Assert.ThrowsExceptionAsync<TimeoutException>(() => enviador.Enviar(Mensaje(5, productos: new[] { "A" })));
            Assert.AreEqual(0, repo.Enviadas.Count);
        }

        [TestMethod]
        public async Task Enviador_SinTabla_SoloPublica()
        {
            RepositorioOfertasTiendaEnviadasFalso repo = new RepositorioOfertasTiendaEnviadasFalso { Tabla = false };
            int publicados = 0;
            EnviadorOfertasTienda enviador = new EnviadorOfertasTienda(m => { publicados++; return Task.CompletedTask; }, repo, () => AHORA);

            await enviador.Enviar(Mensaje(5, productos: new[] { "A" }));

            Assert.AreEqual(1, publicados);
            Assert.AreEqual(0, repo.Enviadas.Count);
        }

        // ------------------------------------------------------------------
        // GET api/OfertasTienda/Repaso
        // ------------------------------------------------------------------

        private static ClaimsPrincipal Usuario()
            => new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim(ClaimTypes.Name, "prueba") }, "Test"));

        [TestMethod]
        public async Task GetRepaso_TrasElReenvio_NadaQueMandar_YSiCambiaUnaSoloEsa()
        {
            FuenteOfertasTiendaFalsa fuente = new FuenteOfertasTiendaFalsa();
            fuente.Ofertas.AddRange(new[] { Oferta(3, "44725", audiencia: 1), Oferta(4, "44726", audiencia: 1) });
            fuente.ProductosEnBD.AddRange(new[] { Producto("44725"), Producto("44726") });
            RepositorioOfertasTiendaEnviadasFalso repo = new RepositorioOfertasTiendaEnviadasFalso();
            // Lo que mandó el reenvío completo, apuntado por el punto único.
            VistaPreviaOfertasTiendaDTO vista = await new ConstructorOfertasTienda(fuente).VistaPrevia("1", HOY, "Carlos");
            EnviadorOfertasTienda enviador = new EnviadorOfertasTienda(m => Task.CompletedTask, repo, () => AHORA);
            foreach (OfertaTiendaPreviaDTO previa in vista.Mensajes)
            {
                await enviador.Enviar(previa.Mensaje);
            }
            OfertasTiendaController controller = new OfertasTiendaController(null, fuente, new RepositorioAudienciaOfertaFalso(),
                new ProgramadorOfertasTiendaFalso(), null, () => true, repo)
            { User = Usuario(), Hoy = () => HOY };

            RepasoOfertasTiendaDTO sinCambios = ((OkNegotiatedContentResult<RepasoOfertasTiendaDTO>)await controller.GetRepaso()).Content;
            Assert.AreEqual(2, sinCambios.Apuntadas);
            Assert.AreEqual(0, sinCambios.Mensajes.Count);

            fuente.Ofertas.First(o => o.NOrden == 4).CantidadRegalo = 2;
            RepasoOfertasTiendaDTO conCambio = ((OkNegotiatedContentResult<RepasoOfertasTiendaDTO>)await controller.GetRepaso()).Content;
            Assert.AreEqual(4, conCambio.Mensajes.Single().Mensaje.Id);
            Assert.AreEqual(2, repo.Enviadas.Count, "El GET no manda ni apunta nada");
        }

        [TestMethod]
        public async Task GetRepaso_SinTabla_AvisoYNada()
        {
            OfertasTiendaController controller = new OfertasTiendaController(null, new FuenteOfertasTiendaFalsa(), new RepositorioAudienciaOfertaFalso(),
                new ProgramadorOfertasTiendaFalso(), null, () => true, null)
            { User = Usuario(), Hoy = () => HOY };

            RepasoOfertasTiendaDTO r = ((OkNegotiatedContentResult<RepasoOfertasTiendaDTO>)await controller.GetRepaso()).Content;
            Assert.IsFalse(r.HayTabla);
            Assert.AreEqual(OfertasTiendaController.MENSAJE_SIN_TABLA_ENVIADAS, r.Aviso);
        }
    }
}
