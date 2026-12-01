using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Mail;
using System.Security.Claims;
using System.Security.Principal;
using System.Threading.Tasks;
using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Controllers;
using NestoAPI.Infraestructure;
using NestoAPI.Infraestructure.Notificaciones;
using NestoAPI.Infraestructure.Pagos;
using NestoAPI.Models;

namespace NestoAPI.Tests.Infraestructure.Pagos
{
    /// <summary>
    /// Medida 2 de los prepagos (Carlos 01/12/26): el vigilante diario de prepagos huérfanos (sin facturar, desde el 01/11/26, cuyo pedido no
    /// existe, no tiene líneas vivas o está facturado sin aplicarlos). Aviso a Administración una vez por prepago.
    /// </summary>
    [TestClass]
    public class PrepagosHuerfanosTests
    {
        private static readonly DateTime AHORA = new DateTime(2026, 12, 2, 7, 20, 0);

        private static FilaPrepagoVigilado Fila(int id, int vivas = 0, int facturadas = 0, int presupuesto = 0, bool existe = true,
            DateTime? modificado = null, DateTime? cobro = null, decimal importe = 100m) => new FilaPrepagoVigilado
            {
                Id = id,
                Empresa = "1  ",
                Pedido = 900000 + id,
                Importe = importe,
                CuentaContable = "57200013  ",
                ConceptoAdicional = "Enlace pago pedido " + (900000 + id),
                Usuario = "Carlos",
                FechaModificacion = modificado ?? new DateTime(2026, 11, 20),
                FechaCobro = cobro,
                Cliente = "15191     ",
                PedidoExiste = existe,
                LineasVivas = vivas,
                LineasFacturadas = facturadas,
                LineasPresupuesto = presupuesto,
                UltimaFactura = facturadas > 0 ? "NV26/1234 " : null
            };

        [TestMethod]
        public void Clasificar_LosTresCasos()
        {
            Assert.AreEqual(ReglaPrepagosHuerfanos.CASO_SIN_LINEAS, ReglaPrepagosHuerfanos.Clasificar(Fila(1), AHORA));
            Assert.AreEqual(ReglaPrepagosHuerfanos.CASO_PEDIDO_NO_EXISTE, ReglaPrepagosHuerfanos.Clasificar(Fila(2, existe: false), AHORA));
            Assert.AreEqual(ReglaPrepagosHuerfanos.CASO_PEDIDO_FACTURADO, ReglaPrepagosHuerfanos.Clasificar(Fila(3, facturadas: 2), AHORA));
        }

        [TestMethod]
        public void Clasificar_ConLineasVivasOSoloPresupuesto_NoEsHuerfano()
        {
            Assert.IsNull(ReglaPrepagosHuerfanos.Clasificar(Fila(1, vivas: 1), AHORA));
            Assert.IsNull(ReglaPrepagosHuerfanos.Clasificar(Fila(1, vivas: 1, facturadas: 3), AHORA), "En parte facturado y con lo demás vivo: se aplicará");
            Assert.IsNull(ReglaPrepagosHuerfanos.Clasificar(Fila(1, presupuesto: 2), AHORA));
        }

        [TestMethod]
        public void Clasificar_AnteriorAlUnoDeNoviembre_NoCuentaSalvoQueSeCobraraDespues()
        {
            Assert.IsNull(ReglaPrepagosHuerfanos.Clasificar(Fila(1, modificado: new DateTime(2026, 10, 31)), AHORA));
            Assert.AreEqual(ReglaPrepagosHuerfanos.CASO_SIN_LINEAS,
                ReglaPrepagosHuerfanos.Clasificar(Fila(1, modificado: new DateTime(2026, 10, 31), cobro: new DateTime(2026, 11, 2)), AHORA));
        }

        [TestMethod]
        public void Clasificar_RecienTocadoOImporteCero_NoCuenta()
        {
            Assert.IsNull(ReglaPrepagosHuerfanos.Clasificar(Fila(1, modificado: AHORA.AddMinutes(-30)), AHORA));
            Assert.IsNull(ReglaPrepagosHuerfanos.Clasificar(Fila(1, importe: 0m), AHORA));
        }

        [TestMethod]
        public void SqlLeer_ParteDeLosPrepagosYMiraLasLineasPorPedido()
        {
            string con = LectorPrepagosHuerfanosSql.SqlLeer(true);
            string sin = LectorPrepagosHuerfanosSql.SqlLeer(false);

            StringAssert.Contains(con, "FROM dbo.Prepagos p");
            StringAssert.Contains(con, "x.Empresa = p.Empresa AND x.Número = p.Pedido");
            StringAssert.Contains(con, "p.FechaCobro >= @desde");
            Assert.IsFalse(sin.Contains("p.FechaCobro"), "Sin la columna de #860 no se nombra");
        }

        private static ConsultaPrepagosHuerfanos Consulta(params FilaPrepagoVigilado[] filas)
        {
            var lector = A.Fake<ILectorPrepagosHuerfanos>();
            A.CallTo(() => lector.Leer(A<DateTime>._)).Returns(filas.ToList());
            A.CallTo(() => lector.PosiblesDestinos(A<string>._, A<string>._, A<int>._)).Returns(new List<int> { 930001 });
            return new ConsultaPrepagosHuerfanos(lector);
        }

        [TestMethod]
        public void Consulta_DevuelveSoloHuerfanos_ConDestinosSalvoFacturado()
        {
            List<PrepagoHuerfanoDTO> huerfanos = Consulta(Fila(1), Fila(2, vivas: 1), Fila(3, facturadas: 1)).Huerfanos(AHORA);

            Assert.AreEqual(2, huerfanos.Count);
            PrepagoHuerfanoDTO sinLineas = huerfanos.Single(h => h.Id == 1);
            CollectionAssert.AreEqual(new[] { 930001 }, sinLineas.PosiblesDestinos);
            Assert.AreEqual("1", sinLineas.Empresa);
            Assert.AreEqual("15191", sinLineas.Cliente);
            PrepagoHuerfanoDTO facturado = huerfanos.Single(h => h.Id == 3);
            Assert.AreEqual(0, facturado.PosiblesDestinos.Count);
            Assert.AreEqual("NV26/1234", facturado.FacturaDelPedido);
            StringAssert.Contains(facturado.QueHacer, "no se aplicó");
        }

        private static VigilantePrepagosHuerfanosJobsService Vigilante(ConsultaPrepagosHuerfanos consulta, HashSet<int> avisados,
            List<int> apuntados, IServicioCorreoElectronico correo, IServicioNotificacionesPush push, bool laborable = true)
        {
            return new VigilantePrepagosHuerfanosJobsService(consulta, _ => laborable, () => avisados,
                nuevos => apuntados.AddRange(nuevos.Select(n => n.Id)), correo, push, () => new List<string> { "Alfredo" });
        }

        [TestMethod]
        public async Task Vigilante_AvisaSoloLosNuevosYLosApunta()
        {
            var correo = A.Fake<IServicioCorreoElectronico>();
            A.CallTo(() => correo.EnviarCorreoSMTP(A<MailMessage>._)).Returns(true);
            var push = A.Fake<IServicioNotificacionesPush>();
            var apuntados = new List<int>();

            ResultadoVigilantePrepagos r = await Vigilante(Consulta(Fila(1), Fila(2)), new HashSet<int> { 1 }, apuntados, correo, push).AvisarAsync(AHORA);

            Assert.IsTrue(r.Avisado);
            CollectionAssert.AreEqual(new[] { 2 }, apuntados);
            CollectionAssert.AreEqual(new[] { Constantes.Correos.CORREO_ADMON }, r.CorreosA.ToList());
            CollectionAssert.AreEqual(new[] { "NUEVAVISION\\Alfredo" }, r.CampanaA.ToList());
        }

        [TestMethod]
        public async Task Vigilante_SinNuevosOFestivo_NoMandaNada()
        {
            var correo = A.Fake<IServicioCorreoElectronico>();
            var push = A.Fake<IServicioNotificacionesPush>();

            ResultadoVigilantePrepagos todosAvisados = await Vigilante(Consulta(Fila(1)), new HashSet<int> { 1 }, new List<int>(), correo, push).AvisarAsync(AHORA);
            ResultadoVigilantePrepagos festivo = await Vigilante(Consulta(Fila(1)), new HashSet<int>(), new List<int>(), correo, push, laborable: false).AvisarAsync(AHORA);

            Assert.IsFalse(todosAvisados.Avisado);
            Assert.IsFalse(festivo.Avisado);
            A.CallTo(() => correo.EnviarCorreoSMTP(A<MailMessage>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public void Correo_LlevaPedidoClienteImporteCuentaConceptoYQueHacer()
        {
            List<PrepagoHuerfanoDTO> huerfanos = Consulta(Fila(1), Fila(3, facturadas: 1)).Huerfanos(AHORA);

            string html = VigilantePrepagosHuerfanosJobsService.GenerarHtml(huerfanos);

            StringAssert.Contains(html, "900001");
            StringAssert.Contains(html, "15191");
            StringAssert.Contains(html, "100,00 €");
            StringAssert.Contains(html, "57200013");
            StringAssert.Contains(html, "Enlace pago pedido 900001");
            StringAssert.Contains(html, "Qué hacer");
            StringAssert.Contains(html, "Pedido facturado y prepago sin aplicar");
            StringAssert.Contains(VigilantePrepagosHuerfanosJobsService.Asunto(huerfanos), "2 prepagos (200,00 €)");
        }

        [TestMethod]
        public void ClaveDelRastro_IdaYVuelta()
        {
            Assert.AreEqual(42, VigilantePrepagosHuerfanosJobsService.IdDeClave(VigilantePrepagosHuerfanosJobsService.Clave(42)));
            Assert.IsNull(VigilantePrepagosHuerfanosJobsService.IdDeClave("2026-12-01"));
        }

        [TestMethod]
        public void Controlador_SoloAdministracionDireccionEInformatica()
        {
            Assert.IsFalse(PrepagosController.PuedeVer(new GenericPrincipal(new GenericIdentity("x"), new[] { "Almacén" })));
            Assert.IsTrue(PrepagosController.PuedeVer(new GenericPrincipal(new GenericIdentity("x"), new[] { Constantes.GruposSeguridad.ADMINISTRACION })));
            Assert.IsTrue(PrepagosController.PuedeVer(new GenericPrincipal(new GenericIdentity("x"), new[] { Constantes.GruposSeguridad.DIRECCION })));
            Assert.IsFalse(PrepagosController.PuedeVer(null));
        }
    }
}
