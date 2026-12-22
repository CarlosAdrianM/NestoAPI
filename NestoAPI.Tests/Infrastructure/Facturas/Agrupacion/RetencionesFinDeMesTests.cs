using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Mail;
using System.Threading.Tasks;
using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Infraestructure;
using NestoAPI.Infraestructure.Facturas;
using NestoAPI.Infraestructure.Facturas.Agrupacion;
using NestoAPI.Infraestructure.Notificaciones;
using NestoAPI.Models;
using NestoAPI.Models.Facturas;
using static NestoAPI.Tests.Infrastructure.Facturas.Agrupacion.EstrategiaAgrupacionFinDeMesTests;

namespace NestoAPI.Tests.Infrastructure.Facturas.Agrupacion
{
    /// <summary>
    /// Carlos 01/12/26: clientes retenidos del fin de mes con tope el día 15 del mes siguiente (RD 1619/2012, art. 11) y el aviso de
    /// los albaranes del mes anterior sin facturar (laborables del 8 al 15).
    /// </summary>
    [TestClass]
    public class RetencionesFinDeMesTests
    {
        private static readonly DateTime NOVIEMBRE = new DateTime(2026, 11, 1);
        private static readonly DateTime CORTE = new DateTime(2026, 11, 30);

        /// <summary>Para los tests del fin de mes que no van de retenciones: la tabla está y no hay ninguna.</summary>
        internal static IRepositorioRetencionesFinDeMes Ninguna(params RetencionFinDeMes[] vivas)
        {
            IRepositorioRetencionesFinDeMes repositorio = A.Fake<IRepositorioRetencionesFinDeMes>();
            A.CallTo(() => repositorio.TablaExiste()).Returns(true);
            A.CallTo(() => repositorio.Vivas(A<string>._, A<DateTime>._, A<DateTime>._))
                .ReturnsLazily((string e, DateTime desde, DateTime hasta) => (IList<RetencionFinDeMes>)vivas
                    .Where(r => r.Empresa == e && r.Mes >= desde && r.Mes <= hasta && r.FechaFin == null).ToList());
            return repositorio;
        }

        private static RetencionFinDeMes Retencion(string cliente, DateTime mes, string usuario = "NUEVAVISION\\Manuel", string motivo = "Albarán a 0 €", string empresa = "1")
            => new RetencionFinDeMes { Empresa = empresa, Cliente = cliente, Mes = mes, Usuario = usuario, Motivo = motivo, Fecha = new DateTime(2026, 11, 28) };

        // ----- Reglas puras -----

        [TestMethod]
        public void Tope_Dia15DelMesSiguiente_YDiasQueQuedan()
        {
            Assert.AreEqual(new DateTime(2026, 12, 15), ReglaRetencionFinDeMes.FechaTope(new DateTime(2026, 11, 20)));
            Assert.AreEqual(new DateTime(2027, 1, 15), ReglaRetencionFinDeMes.FechaTope(new DateTime(2026, 12, 1)));
            Assert.AreEqual(7, ReglaRetencionFinDeMes.DiasHastaTope(new DateTime(2026, 12, 8), NOVIEMBRE));
            Assert.AreEqual(0, ReglaRetencionFinDeMes.DiasHastaTope(new DateTime(2026, 12, 15), NOVIEMBRE));
            Assert.AreEqual(-1, ReglaRetencionFinDeMes.DiasHastaTope(new DateTime(2026, 12, 16), NOVIEMBRE));
        }

        [TestMethod]
        public void TocaAvisar_SoloLaborablesDel8Al15()
        {
            Func<DateTime, bool> laborable = d => d != new DateTime(2026, 12, 8); // 8 de diciembre, festivo
            Assert.IsFalse(ReglaRetencionFinDeMes.TocaAvisar(new DateTime(2026, 12, 7), _ => true));
            Assert.IsFalse(ReglaRetencionFinDeMes.TocaAvisar(new DateTime(2026, 12, 8), laborable), "festivo");
            Assert.IsTrue(ReglaRetencionFinDeMes.TocaAvisar(new DateTime(2026, 12, 9), laborable));
            Assert.IsTrue(ReglaRetencionFinDeMes.TocaAvisar(new DateTime(2026, 12, 15), _ => true));
            Assert.IsFalse(ReglaRetencionFinDeMes.TocaAvisar(new DateTime(2026, 12, 16), _ => true));
        }

        [TestMethod]
        public void TextoPlazo_QuedanDias_UltimoDia_YPasado()
        {
            StringAssert.Contains(ReglaRetencionFinDeMes.TextoPlazo(new DateTime(2026, 12, 9), NOVIEMBRE), "Quedan 6 días");
            StringAssert.Contains(ReglaRetencionFinDeMes.TextoPlazo(new DateTime(2026, 12, 14), NOVIEMBRE), "Quedan 1 día ");
            StringAssert.Contains(ReglaRetencionFinDeMes.TextoPlazo(new DateTime(2026, 12, 15), NOVIEMBRE), "ÚLTIMO DÍA");
            StringAssert.Contains(ReglaRetencionFinDeMes.TextoPlazo(new DateTime(2026, 12, 16), NOVIEMBRE), "ya ha pasado");
            StringAssert.Contains(ReglaRetencionFinDeMes.TextoPlazo(new DateTime(2026, 12, 9), NOVIEMBRE), "noviembre de 2026");
        }

        [TestMethod]
        public void MesPorDefecto_HastaEl15ElAnterior()
        {
            Assert.AreEqual(NOVIEMBRE, ReglaRetencionFinDeMes.MesPorDefecto(new DateTime(2026, 12, 15)));
            Assert.AreEqual(new DateTime(2026, 12, 1), ReglaRetencionFinDeMes.MesPorDefecto(new DateTime(2026, 12, 16)));
            Assert.AreEqual(NOVIEMBRE, ReglaRetencionFinDeMes.MesPorDefecto(new DateTime(2026, 11, 28)));
        }

        [TestMethod]
        public void NoSePuedeRetener_SinMotivo_MesFuturo_OTopePasado()
        {
            Assert.IsNotNull(ReglaRetencionFinDeMes.MotivoNoSePuedeRetener(new DateTime(2026, 12, 1), NOVIEMBRE, " "));
            Assert.IsNotNull(ReglaRetencionFinDeMes.MotivoNoSePuedeRetener(new DateTime(2026, 11, 28), new DateTime(2026, 12, 1), "x"));
            StringAssert.Contains(ReglaRetencionFinDeMes.MotivoNoSePuedeRetener(new DateTime(2026, 12, 16), NOVIEMBRE, "x"), "15/12/2026");
            Assert.IsNull(ReglaRetencionFinDeMes.MotivoNoSePuedeRetener(new DateTime(2026, 12, 15), NOVIEMBRE, "x"), "el 15 todavía");
        }

        [TestMethod]
        public void PuedeRetener_OficinaVendedorOJefe()
        {
            Assert.IsTrue(ReglaRetencionFinDeMes.PuedeRetener(true, null, null, new[] { "JE" }));
            Assert.IsTrue(ReglaRetencionFinDeMes.PuedeRetener(false, "JE", null, new[] { "JE ", "NV" }), "su vendedor");
            Assert.IsTrue(ReglaRetencionFinDeMes.PuedeRetener(false, "MAN", new[] { "MAN", "JE" }, new[] { "JE" }), "su jefe de ventas");
            Assert.IsFalse(ReglaRetencionFinDeMes.PuedeRetener(false, "OTRO", new List<string>(), new[] { "JE" }));
            Assert.IsFalse(ReglaRetencionFinDeMes.PuedeRetener(false, null, null, new[] { "JE" }), "sin vendedor ni oficina");
        }

        [TestMethod]
        public void RetencionQueAplica_LaDelMesDeLosAlbaranes_NoLevantadas()
        {
            RetencionFinDeMes noviembre = Retencion("2341", NOVIEMBRE);
            RetencionFinDeMes levantada = Retencion("2341", new DateTime(2026, 10, 1));
            levantada.FechaFin = new DateTime(2026, 11, 2);
            var retenciones = new[] { noviembre, levantada, Retencion("9999", NOVIEMBRE) };

            Assert.AreSame(noviembre, ReglaRetencionFinDeMes.RetencionQueAplica("1", "2341 ", new[] { new DateTime(2026, 11, 3) }, retenciones));
            Assert.IsNull(ReglaRetencionFinDeMes.RetencionQueAplica("1", "2341", new[] { new DateTime(2026, 10, 3) }, retenciones), "la de octubre está levantada");
            Assert.IsNull(ReglaRetencionFinDeMes.RetencionQueAplica("3", "2341", new[] { new DateTime(2026, 11, 3) }, retenciones), "otra empresa");
            Assert.AreEqual("Retenido por Manuel hasta el 15/12: Albarán a 0 €", ReglaRetencionFinDeMes.MotivoSalto(noviembre));
        }

        // ----- En el fin de mes -----

        [TestMethod]
        public async Task FinDeMes_Retenido_NoSeFactura_EnLosDosFlujos_YSaleEnRetenidos()
        {
            NVEntities db = A.Fake<NVEntities>();
            var pedidos = new List<CabPedidoVta>();
            ConfigurarDbSet(s => A.CallTo(() => db.PedidosEspeciales).Returns(s), new List<PedidosEspeciale>());
            ConfigurarDbSet(s => A.CallTo(() => db.Ubicaciones).Returns(s), new List<Ubicacion>());
            ConfigurarDbSet(s => A.CallTo(() => db.Modificaciones).Returns(s), new List<Modificacion>());
            ConfigurarDbSet(s => A.CallTo(() => db.CabPedidoVtas).Returns(s), pedidos);
            ConfigurarDbSet(s => A.CallTo(() => db.Clientes).Returns(s), new List<Cliente>
            {
                new Cliente { Empresa = "1", Nº_Cliente = "40183", Contacto = "0", ClientePrincipal = true, CIF_NIF = "B12345678", IVA = "G21", Nombre = "Centro 40183" },
                new Cliente { Empresa = "1", Nº_Cliente = "50000", Contacto = "0", ClientePrincipal = true, CIF_NIF = "B12345678", Nombre = "Centro", IVA = "G21" }
            });
            LinPedidoVta lineaRetenida = Linea(1, Constantes.EstadosLineaVenta.ALBARAN, new DateTime(2026, 11, 3));
            lineaRetenida.Nº_Albarán = 7001;
            lineaRetenida.Base_Imponible = 0m;
            pedidos.Add(Pedido(100, "40183", "0", lineaRetenida));
            pedidos.Add(Pedido(200, "50000", "0", Linea(2, Constantes.EstadosLineaVenta.ALBARAN, new DateTime(2026, 11, 4))));
            IServicioFacturas facturas = A.Fake<IServicioFacturas>();
            var facturados = new List<int>();
            A.CallTo(() => facturas.CrearFactura(A<string>._, A<int>._, A<string>._, A<string>._, A<OpcionesPlazoLegalFactura>._))
                .ReturnsLazily((string e, int p, string u, string ua, OpcionesPlazoLegalFactura o) => { facturados.Add(p); return Task.FromResult(new CrearFacturaResponseDTO { Empresa = e, NumeroPedido = p, NumeroFactura = "NV" + p }); });
            IRepositorioClientesFinDeMes preferencias = A.Fake<IRepositorioClientesFinDeMes>();
            A.CallTo(() => preferencias.TablaExiste()).Returns(true);
            A.CallTo(() => preferencias.ClientesQueJuntanContactos(A<string>._)).Returns(new HashSet<string>());
            var servicio = new ServicioFacturarFinDeMes(db, new EstrategiaAgrupacionFinDeMes(db, preferencias),
                new MotorAgrupacionPedidos(db, A.Fake<IPersistenciaMovimientoLineas>()), facturas)
            {
                ClienteExigeSuPedido = (e, c) => false,
                LectorPlazoLegal = A.Fake<ILectorPlazoLegalFinDeMes>(),
                Retenciones = Ninguna(Retencion("40183", NOVIEMBRE))
            };
            var opciones = new OpcionesFinDeMes { Empresa = "1", FechaCorte = CORTE };

            PreviaFinDeMes previa = servicio.Previa(opciones);

            Assert.AreEqual(1, previa.Grupos.Count);
            Assert.AreEqual("50000", previa.Grupos.Single().Cliente);
            ClienteFinDeMesSaltado saltado = previa.Saltados.Single(s => s.Cliente == "40183");
            Assert.AreEqual(ServicioFacturarFinDeMes.CODIGO_RETENIDO, saltado.Codigo);
            Assert.AreEqual("Retenido por Manuel hasta el 15/12: Albarán a 0 €", saltado.Motivo);
            RetenidoFinDeMes retenido = previa.Retenidos.Single();
            Assert.AreEqual("40183", retenido.Cliente);
            Assert.AreEqual("Centro 40183", retenido.Nombre);
            Assert.AreEqual(new DateTime(2026, 12, 15), retenido.FechaTope);
            Assert.AreEqual(7001, retenido.Albaranes.Single().Numero);
            Assert.IsTrue(retenido.Albaranes.Single().BaseCero);

            // Nesto 1.10.70.0: sin GruposConfirmados también se salta.
            ResultadoFacturacionFinDeMes resultado = await servicio.Facturar(opciones, "usuario");

            CollectionAssert.AreEqual(new[] { 200 }, facturados);
            StringAssert.StartsWith(resultado.Saltados.Single(s => s.Cliente == "40183").Motivo, "Retenido por Manuel");
        }

        // ----- Informe -----

        [TestMethod]
        public void Informe_SeparaRetenidosYNoRetenidos_YLosDeCeroAparte()
        {
            var albaranes = new[]
            {
                new AlbaranSinFacturar { Empresa = "1", Cliente = "40183", Numero = 1, Fecha = new DateTime(2026, 11, 3), Pedido = 10, Base = 0m },
                new AlbaranSinFacturar { Empresa = "1", Cliente = "50000", Numero = 2, Fecha = new DateTime(2026, 11, 4), Pedido = 20, Base = 120m },
                new AlbaranSinFacturar { Empresa = "3", Cliente = "40183", Numero = 3, Fecha = new DateTime(2026, 11, 5), Pedido = 30, Base = 30m }
            };

            InformeAlbaranesSinFacturar informe = InformeAlbaranesSinFacturar.Construir(NOVIEMBRE, new DateTime(2026, 12, 9), albaranes,
                new[] { Retencion("40183", NOVIEMBRE) }, new Dictionary<string, string> { ["1|50000"] = "Cliente 50000" });

            Assert.AreEqual(3, informe.Albaranes);
            Assert.AreEqual(150m, informe.Base);
            Assert.AreEqual(6, informe.DiasHastaTope);
            ClienteAlbaranesSinFacturar retenido = informe.Retenidos.Single();
            Assert.AreEqual("1", retenido.Empresa);
            Assert.AreEqual("Albarán a 0 €", retenido.Motivo);
            Assert.AreEqual(2, informe.NoRetenidos.Count, "el 50000 y el 40183 de la empresa 3 (la retención es de la 1)");
            Assert.AreEqual("50000", informe.NoRetenidos[0].Cliente, "por base descendente");
            Assert.AreEqual("Cliente 50000", informe.NoRetenidos[0].Nombre);
            Assert.AreEqual(1, informe.AlbaranesBaseCero.Single().Numero);
        }

        [TestMethod]
        public void Lector_SoloAlbaranesDelMesSinNotasDeEntrega_AgrupadosPorAlbaran()
        {
            NVEntities db = A.Fake<NVEntities>();
            var normal = new CabPedidoVta { Empresa = "1", Número = 10, NotaEntrega = false };
            var nota = new CabPedidoVta { Empresa = "1", Número = 11, NotaEntrega = true };
            ConfigurarDbSet(s => A.CallTo(() => db.LinPedidoVtas).Returns(s), new List<LinPedidoVta>
            {
                L(normal, "40183", 7001, new DateTime(2026, 11, 3), 10m),
                L(normal, "40183", 7001, new DateTime(2026, 11, 3), 5m),
                L(normal, "40183", 7002, new DateTime(2026, 12, 1), 5m),     // otro mes
                L(nota, "40183", 7003, new DateTime(2026, 11, 3), 5m),       // nota de entrega
                L(normal, "40183", 7004, new DateTime(2026, 11, 3), 5m, Constantes.EstadosLineaVenta.FACTURA),
                L(normal, "50000", 7005, new DateTime(2026, 11, 30, 18, 0, 0), 0m)
            });

            IList<AlbaranSinFacturar> albaranes = new LectorAlbaranesSinFacturarEf(db).Leer("1", new DateTime(2026, 11, 17));

            Assert.AreEqual(2, albaranes.Count);
            Assert.AreEqual(15m, albaranes.Single(a => a.Numero == 7001).Base);
            Assert.AreEqual(10, albaranes.Single(a => a.Numero == 7001).Pedido);
            Assert.IsTrue(albaranes.Single(a => a.Numero == 7005).BaseCero);
        }

        private static LinPedidoVta L(CabPedidoVta cab, string cliente, int albaran, DateTime fecha, decimal baseImponible, int estado = Constantes.EstadosLineaVenta.ALBARAN)
            => new LinPedidoVta { Empresa = cab.Empresa, Número = cab.Número, CabPedidoVta = cab, Nº_Cliente = cliente, Nº_Albarán = albaran, Fecha_Albarán = fecha, Base_Imponible = baseImponible, Estado = (short)estado };

        // ----- Aviso diario -----

        [TestMethod]
        public async Task Aviso_FueraDeDias_NoHaceNada()
        {
            ILectorAlbaranesSinFacturar lector = A.Fake<ILectorAlbaranesSinFacturar>();
            IServicioCorreoElectronico correo = A.Fake<IServicioCorreoElectronico>();
            AvisoAlbaranesSinFacturarJobsService aviso = Aviso(lector, correo, A.Fake<IServicioNotificacionesPush>(), Ninguna(), null);

            ResultadoAvisoAlbaranesSinFacturar resultado = await aviso.AvisarAsync(new DateTime(2026, 12, 7));

            Assert.IsFalse(resultado.Avisado);
            A.CallTo(() => lector.Leer(A<string>._, A<DateTime>._)).MustNotHaveHappened();
            A.CallTo(() => correo.EnviarCorreoSMTP(A<MailMessage>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task Aviso_YaAvisadoHoy_NoRepite()
        {
            ILectorAlbaranesSinFacturar lector = A.Fake<ILectorAlbaranesSinFacturar>();
            var aviso = new AvisoAlbaranesSinFacturarJobsService(new ConsultaAlbaranesSinFacturar(lector, Ninguna()), _ => true, _ => true, null,
                A.Fake<IServicioCorreoElectronico>(), A.Fake<IServicioNotificacionesPush>(), () => new List<string>(), _ => null);

            ResultadoAvisoAlbaranesSinFacturar resultado = await aviso.AvisarAsync(new DateTime(2026, 12, 9));

            Assert.IsFalse(resultado.Avisado);
            Assert.AreEqual("Ya se ha avisado hoy.", resultado.Motivo);
            A.CallTo(() => lector.Leer(A<string>._, A<DateTime>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task Aviso_AFacturacionTodo_YACadaUnoLoSuyo_UnaVez()
        {
            ILectorAlbaranesSinFacturar lector = A.Fake<ILectorAlbaranesSinFacturar>();
            A.CallTo(() => lector.Leer("1", NOVIEMBRE)).Returns(new List<AlbaranSinFacturar>
            {
                new AlbaranSinFacturar { Empresa = "1", Cliente = "40183", Numero = 1, Fecha = new DateTime(2026, 11, 3), Pedido = 10, Base = 0m },
                new AlbaranSinFacturar { Empresa = "1", Cliente = "50000", Numero = 2, Fecha = new DateTime(2026, 11, 4), Pedido = 20, Base = 50m }
            });
            A.CallTo(() => lector.Leer("3", NOVIEMBRE)).Returns(new List<AlbaranSinFacturar>());
            A.CallTo(() => lector.Nombres(A<string>._, A<IEnumerable<string>>._)).Returns(new Dictionary<string, string>());
            IServicioCorreoElectronico correo = A.Fake<IServicioCorreoElectronico>();
            var correos = new List<MailMessage>();
            A.CallTo(() => correo.EnviarCorreoSMTP(A<MailMessage>._)).Invokes((MailMessage m) => correos.Add(m)).Returns(true);
            IServicioNotificacionesPush push = A.Fake<IServicioNotificacionesPush>();
            var apuntados = new List<DateTime>();
            var aviso = new AvisoAlbaranesSinFacturarJobsService(new ConsultaAlbaranesSinFacturar(lector, Ninguna(Retencion("40183", NOVIEMBRE))),
                _ => true, _ => false, (d, r) => apuntados.Add(d), correo, push, () => new List<string> { "Alfredo", "NUEVAVISION\\Laura" },
                u => u.EndsWith("Manuel") ? "manuel@nuevavision.es" : null);

            ResultadoAvisoAlbaranesSinFacturar resultado = await aviso.AvisarAsync(new DateTime(2026, 12, 15));

            Assert.IsTrue(resultado.Avisado);
            Assert.AreEqual(2, correos.Count);
            MailMessage aFacturacion = correos[0];
            Assert.AreEqual(Constantes.Correos.CORREO_ADMON, aFacturacion.To.Single().Address);
            Assert.AreEqual(Constantes.Correos.JEFE_ALMACEN, aFacturacion.CC.Single().Address);
            StringAssert.StartsWith(aFacturacion.Subject, "ÚLTIMO DÍA");
            StringAssert.Contains(aFacturacion.Body, "Retenidos (1)");
            StringAssert.Contains(aFacturacion.Body, "Sin retener (1)");
            StringAssert.Contains(aFacturacion.Body, "Albaranes a 0 € (1)");
            MailMessage aManuel = correos[1];
            Assert.AreEqual("manuel@nuevavision.es", aManuel.To.Single().Address);
            Assert.IsFalse(aManuel.Body.Contains("Sin retener"), "a quien retuvo, solo lo suyo");
            CollectionAssert.AreEquivalent(new[] { "NUEVAVISION\\Alfredo", "NUEVAVISION\\Laura", "NUEVAVISION\\Manuel" }, resultado.CampanaA.ToArray());
            CollectionAssert.AreEqual(new[] { new DateTime(2026, 12, 15) }, apuntados);
        }

        [TestMethod]
        public async Task Aviso_NadaPendiente_NoManda()
        {
            ILectorAlbaranesSinFacturar lector = A.Fake<ILectorAlbaranesSinFacturar>();
            A.CallTo(() => lector.Leer(A<string>._, A<DateTime>._)).Returns(new List<AlbaranSinFacturar>());
            IServicioCorreoElectronico correo = A.Fake<IServicioCorreoElectronico>();
            AvisoAlbaranesSinFacturarJobsService aviso = Aviso(lector, correo, A.Fake<IServicioNotificacionesPush>(), Ninguna(), null);

            ResultadoAvisoAlbaranesSinFacturar resultado = await aviso.AvisarAsync(new DateTime(2026, 12, 9));

            Assert.IsFalse(resultado.Avisado);
            A.CallTo(() => correo.EnviarCorreoSMTP(A<MailMessage>._)).MustNotHaveHappened();
        }

        private static AvisoAlbaranesSinFacturarJobsService Aviso(ILectorAlbaranesSinFacturar lector, IServicioCorreoElectronico correo,
            IServicioNotificacionesPush push, IRepositorioRetencionesFinDeMes retenciones, Func<string, string> correoDeUsuario)
            => new AvisoAlbaranesSinFacturarJobsService(new ConsultaAlbaranesSinFacturar(lector, retenciones), _ => true, _ => false, null,
                correo, push, () => new List<string>(), correoDeUsuario ?? (_ => null));
    }
}
