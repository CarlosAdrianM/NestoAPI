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
    /// Carlos 01/12/26 (Ley 3/2004): en el fin de mes, las facturas que vencerían a más de 60 días de la entrega más antigua se
    /// enseñan en la vista previa, solo se facturan si el usuario lo acepta (flujo con GruposConfirmados) y se avisa a Administración
    /// con UN aviso resumen. Estrategia y motor reales contra DbSets falsos; se simulan IServicioFacturas y las lecturas de plazos.
    /// </summary>
    [TestClass]
    public class FinDeMesPlazoLegalTests
    {
        private static readonly DateTime CORTE = new DateTime(2026, 11, 30);
        private static readonly DateTime HOY = new DateTime(2026, 11, 30);
        private static readonly DateTime PRINCIPIO_MES = new DateTime(2026, 11, 3);
        private static readonly DateTime FINAL_MES = new DateTime(2026, 11, 25);

        private NVEntities db;
        private IServicioFacturas servicioFacturas;
        private ILectorPlazoLegalFinDeMes lector;
        private List<Modificacion> modificaciones;
        private List<int> facturados;
        private List<CabPedidoVta> pedidos;
        private List<AvisoPlazoLegalFinDeMes> avisos;

        [TestInitialize]
        public void Setup()
        {
            db = A.Fake<NVEntities>();
            servicioFacturas = A.Fake<IServicioFacturas>();
            modificaciones = new List<Modificacion>();
            pedidos = new List<CabPedidoVta>();
            avisos = new List<AvisoPlazoLegalFinDeMes>();
            ConfigurarDbSet(s => A.CallTo(() => db.PedidosEspeciales).Returns(s), new List<PedidosEspeciale>());
            ConfigurarDbSet(s => A.CallTo(() => db.Ubicaciones).Returns(s), new List<Ubicacion>());
            ConfigurarDbSet(s => A.CallTo(() => db.Modificaciones).Returns(s), modificaciones);
            ConfigurarDbSet(s => A.CallTo(() => db.CabPedidoVtas).Returns(s), pedidos);
            ConfigurarDbSet(s => A.CallTo(() => db.Clientes).Returns(s), new List<Cliente>
            {
                new Cliente { Empresa = "1", Nº_Cliente = "12345", Contacto = "0  ", ClientePrincipal = true, CIF_NIF = "B12345678", IVA = "G21", Nombre = "Peluquería Lejana" },
                new Cliente { Empresa = "1", Nº_Cliente = "22222", Contacto = "0  ", ClientePrincipal = true, CIF_NIF = "B12345678", IVA = "G21", Nombre = "Centro Cercano" },
                new Cliente { Empresa = "1", Nº_Cliente = "33333", Contacto = "0  ", ClientePrincipal = true, CIF_NIF = "B12345678", IVA = "G21", Nombre = "Otro Lejano" }
            });

            facturados = new List<int>();
            A.CallTo(() => servicioFacturas.CrearFactura(A<string>._, A<int>._, A<string>._, A<string>._, A<OpcionesPlazoLegalFactura>._))
                .ReturnsLazily((string e, int p, string u, string ua, OpcionesPlazoLegalFactura o) =>
                {
                    facturados.Add(p);
                    return Task.FromResult(new CrearFacturaResponseDTO { Empresa = e, NumeroPedido = p, NumeroFactura = "NV26" + p });
                });

            lector = A.Fake<ILectorPlazoLegalFinDeMes>();
            var datos = new DatosPlazoLegalFinDeMes();
            datos.Plazos.Add("60D", new DatosPlazosPago { Numero = "60D", NumeroPlazos = 1, DiasPrimerPlazo = 60 });
            datos.Plazos.Add("30D", new DatosPlazosPago { Numero = "30D", NumeroPlazos = 1, DiasPrimerPlazo = 30 });
            A.CallTo(() => lector.Leer(A<string>._, A<ICollection<string>>._, A<ICollection<int>>._)).Returns(datos);
        }

        /// <summary>12345: albarán del 03/11, 60 días desde el 30/11 → 29/01/2027 = 87 días (supera). 22222: albarán del 25/11, 30 días → 30/12 = 35 (no).</summary>
        private void DosClientes()
        {
            pedidos.Add(PedidoConPlazos(100, "12345", "60D", Albaran(1, PRINCIPIO_MES, 732380)));
            pedidos.Add(PedidoConPlazos(200, "22222", "30D", Albaran(2, FINAL_MES, 732500)));
        }

        [TestMethod]
        public void Previa_GrupoQueSupera_LlevaElBloqueYElResumen()
        {
            DosClientes();

            PreviaFinDeMes previa = Servicio().Previa(Opciones());

            GrupoPreviaFinDeMes lejano = previa.Grupos.Single(g => g.Cliente == "12345");
            Assert.IsTrue(lejano.PlazoLegal.Supera);
            Assert.AreEqual(87, lejano.PlazoLegal.Dias);
            Assert.AreEqual(27, lejano.PlazoLegal.DiasDeExceso);
            Assert.AreEqual(732380, lejano.PlazoLegal.AlbaranMasAntiguo);
            Assert.AreEqual(new DateTime(2027, 1, 29), lejano.PlazoLegal.UltimoVencimiento);
            StringAssert.Contains(lejano.PlazoLegal.Texto, "supera en 27 días");
            StringAssert.Contains(lejano.Aviso, "Ley 3/2004");
            GrupoPreviaFinDeMes cercano = previa.Grupos.Single(g => g.Cliente == "22222");
            Assert.IsFalse(cercano.PlazoLegal.Supera);
            Assert.AreEqual(35, cercano.PlazoLegal.Dias);
            Assert.AreEqual(1, previa.GruposQueSuperanPlazoLegal.Cantidad);
            CollectionAssert.AreEqual(new[] { lejano.Clave }, previa.GruposQueSuperanPlazoLegal.Claves.ToArray());
            A.CallTo(() => lector.Leer("1", A<ICollection<string>>._, A<ICollection<int>>._)).MustHaveHappenedOnceExactly();
        }

        /// <summary>Novedad 1810 (Carlos 30/12/26): solo informativo; antes iba a Saltados con PLAZO_LEGAL_SIN_ACEPTAR.</summary>
        [TestMethod]
        public async Task Facturar_ConfirmadoSinAceptarElPlazoLegal_SeFacturaIgualYEntraEnElAviso()
        {
            DosClientes();
            ServicioFacturarFinDeMes servicio = Servicio();
            PreviaFinDeMes previa = servicio.Previa(Opciones());
            StringAssert.Contains(previa.Grupos.Single(g => g.Cliente == "12345").Aviso, "solo informativo");

            ResultadoFacturacionFinDeMes resultado = await servicio.Facturar(Confirmando(previa), "NUEVAVISION\\Alfredo");

            CollectionAssert.AreEquivalent(new[] { 100, 200 }, facturados);
            Assert.AreEqual(0, resultado.Saltados.Count);
            Assert.IsTrue(resultado.Facturas.Single(f => f.Cliente == "12345").PlazoLegal.Supera);
            StringAssert.Contains(resultado.Avisos.Single(), "solo informativo");
            FilaAvisoPlazoLegal fila = avisos.Single().Facturas.Single();
            Assert.AreEqual("NV26100", fila.Factura);
            Assert.AreEqual("NUEVAVISION\\Alfredo", AvisadorPlazoLegalFinDeMes.FacturadoPor(fila));
        }

        [TestMethod]
        public async Task Facturar_PlazoLegalAceptado_SeIgnora_FacturaYUnSoloAvisoAAdministracion()
        {
            DosClientes();
            pedidos.Add(PedidoConPlazos(300, "33333", "60D", Albaran(3, PRINCIPIO_MES, 732390)));
            ServicioFacturarFinDeMes servicio = Servicio();
            PreviaFinDeMes previa = servicio.Previa(Opciones());
            OpcionesFinDeMes opciones = Confirmando(previa);
            opciones.PlazoLegalAceptado = previa.GruposQueSuperanPlazoLegal.Claves.ToList();

            ResultadoFacturacionFinDeMes resultado = await servicio.Facturar(opciones, "NUEVAVISION\\Alfredo");

            CollectionAssert.AreEquivalent(new[] { 100, 200, 300 }, facturados);
            Assert.AreEqual(0, resultado.Saltados.Count);
            Assert.AreEqual(2, resultado.Avisos.Count, "uno informativo por factura");
            Assert.IsTrue(resultado.Facturas.Single(f => f.Cliente == "12345").PlazoLegal.Supera);
            AvisoPlazoLegalFinDeMes aviso = avisos.Single();
            Assert.AreEqual(2, aviso.Facturas.Count);
            FilaAvisoPlazoLegal fila = aviso.Facturas.Single(f => f.Cliente == "12345");
            Assert.AreEqual("NV26100", fila.Factura);
            Assert.AreEqual("Peluquería Lejana", fila.Nombre);
            Assert.AreEqual(732380, fila.AlbaranMasAntiguo);
            Assert.AreEqual(87, fila.Dias);
            Assert.AreEqual(27, fila.DiasDeExceso);
            Assert.AreEqual("60D", fila.PlazosPago);
            Assert.IsFalse(fila.Confirmado);
            Assert.AreEqual("NUEVAVISION\\Alfredo", fila.AceptadoPor);
            StringAssert.Contains(modificaciones.Single(m => m.Nuevo.Contains("\"PedidoDestino\":100")).Nuevo, "Solo informativo");
            Assert.IsFalse(modificaciones.Single(m => m.Nuevo.Contains("\"PedidoDestino\":200")).Nuevo.Contains("Aceptado"));
        }

        [TestMethod]
        public async Task Facturar_SinGruposConfirmados_NestoAnterior_FacturaAvisaYLoDice()
        {
            DosClientes();

            ResultadoFacturacionFinDeMes resultado = await Servicio().Facturar(Opciones(), "NUEVAVISION\\Alfredo");

            CollectionAssert.AreEquivalent(new[] { 100, 200 }, facturados);
            string avisoResultado = resultado.Avisos.Single();
            StringAssert.Contains(avisoResultado, "NV26100");
            StringAssert.Contains(avisoResultado, "solo informativo");
            FilaAvisoPlazoLegal fila = avisos.Single().Facturas.Single();
            Assert.IsFalse(fila.Confirmado);
            StringAssert.Contains(modificaciones.Single(m => m.Nuevo.Contains("\"PedidoDestino\":100")).Nuevo, "Solo informativo");
        }

        [TestMethod]
        public async Task Facturar_SinNadaQueSupere_NoAvisa()
        {
            pedidos.Add(PedidoConPlazos(200, "22222", "30D", Albaran(2, FINAL_MES, 732500)));

            ResultadoFacturacionFinDeMes resultado = await Servicio().Facturar(Opciones(), "usuario");

            Assert.AreEqual(1, resultado.Facturas.Count);
            Assert.AreEqual(0, avisos.Count);
            Assert.AreEqual(0, resultado.Avisos.Count);
        }

        [TestMethod]
        public async Task Facturar_SiFallaLaLectura_FacturaSinComprobarYLoAvisa()
        {
            DosClientes();
            A.CallTo(() => lector.Leer(A<string>._, A<ICollection<string>>._, A<ICollection<int>>._)).Throws(new Exception("sin BD"));
            ServicioFacturarFinDeMes servicio = Servicio();
            OpcionesFinDeMes opciones = Confirmando(servicio.Previa(Opciones()));

            ResultadoFacturacionFinDeMes resultado = await servicio.Facturar(opciones, "usuario");

            CollectionAssert.AreEquivalent(new[] { 100, 200 }, facturados, "no calculable: no bloquea");
            Assert.AreEqual(ServicioFacturarFinDeMes.AVISO_PLAZO_LEGAL_NO_COMPROBADO, resultado.Avisos.Single());
            Assert.IsFalse(resultado.Facturas.Single(f => f.Cliente == "12345").PlazoLegal.Calculable);
            Assert.AreEqual(0, avisos.Count);
        }

        [TestMethod]
        public async Task Facturar_SiFallaElEncolado_NoRompeLaFacturacion()
        {
            DosClientes();
            ServicioFacturarFinDeMes servicio = Servicio();
            servicio.EncolarAvisoPlazoLegal = a => throw new InvalidOperationException("Hangfire caído");

            ResultadoFacturacionFinDeMes resultado = await servicio.Facturar(Opciones(), "usuario");

            Assert.AreEqual(2, resultado.Facturas.Count);
            Assert.AreEqual(0, resultado.Errores.Count);
        }

        // ----- El aviso -----

        [TestMethod]
        public async Task Avisador_UnCorreoAAdministracionYLaCampanaACadaMiembro()
        {
            IServicioCorreoElectronico correo = A.Fake<IServicioCorreoElectronico>();
            MailMessage enviado = null;
            A.CallTo(() => correo.EnviarCorreoSMTP(A<MailMessage>._)).ReturnsLazily((MailMessage m) =>
            {
                enviado = new MailMessage { Subject = m.Subject, Body = m.Body };
                enviado.To.Add(m.To[0]);
                return true;
            });
            IServicioNotificacionesPush push = A.Fake<IServicioNotificacionesPush>();
            var avisador = new AvisadorPlazoLegalFinDeMes(correo, push, () => new List<string> { "laura", "NUEVAVISION\\alfredo", "laura" });

            await avisador.Avisar(Aviso());

            A.CallTo(() => correo.EnviarCorreoSMTP(A<MailMessage>._)).MustHaveHappenedOnceExactly();
            Assert.AreEqual(Constantes.Correos.CORREO_ADMON, enviado.To[0].Address);
            Assert.AreEqual("Solo informativo, fin de mes: 2 facturas con el último cobro a más de 60 días de la entrega", enviado.Subject);
            StringAssert.Contains(enviado.Body, "NV26100");
            StringAssert.Contains(enviado.Body, "03/11/2026");
            StringAssert.Contains(enviado.Body, "29/01/2027");
            string cuerpo = System.Net.WebUtility.HtmlDecode(enviado.Body);
            StringAssert.Contains(cuerpo, AvisadorPlazoLegalFinDeMes.NO_HAY_QUE_HACER_NADA);
            StringAssert.Contains(cuerpo, "Facturado por");
            Assert.IsFalse(cuerpo.Contains("aceptó") || cuerpo.Contains("no se le preguntó"));
            A.CallTo(() => push.GuardarEnBuzonDeUsuario("NUEVAVISION\\laura", Constantes.Aplicaciones.NESTO,
                A<NotificacionPushDTO>.That.Matches(n => n.Tipo == AvisadorPlazoLegalFinDeMes.TIPO_NOTIFICACION && n.Cuerpo.Contains("2 facturas"))))
                .MustHaveHappenedOnceExactly();
            A.CallTo(() => push.GuardarEnBuzonDeUsuario("NUEVAVISION\\alfredo", Constantes.Aplicaciones.NESTO, A<NotificacionPushDTO>._))
                .MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public async Task Avisador_SiFallaElCorreo_AvisaIgualEnLaCampanaYNoLanza()
        {
            IServicioCorreoElectronico correo = A.Fake<IServicioCorreoElectronico>();
            A.CallTo(() => correo.EnviarCorreoSMTP(A<MailMessage>._)).Throws(new SmtpException("caído"));
            IServicioNotificacionesPush push = A.Fake<IServicioNotificacionesPush>();
            var avisador = new AvisadorPlazoLegalFinDeMes(correo, push, () => new List<string> { "laura" });

            await avisador.Avisar(Aviso());

            A.CallTo(() => push.GuardarEnBuzonDeUsuario("NUEVAVISION\\laura", Constantes.Aplicaciones.NESTO, A<NotificacionPushDTO>._))
                .MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public async Task Avisador_SinFacturas_NoHaceNada()
        {
            IServicioCorreoElectronico correo = A.Fake<IServicioCorreoElectronico>();
            IServicioNotificacionesPush push = A.Fake<IServicioNotificacionesPush>();

            await new AvisadorPlazoLegalFinDeMes(correo, push, () => new List<string> { "laura" }).Avisar(new AvisoPlazoLegalFinDeMes());

            A.CallTo(() => correo.EnviarCorreoSMTP(A<MailMessage>._)).MustNotHaveHappened();
            A.CallTo(push).MustNotHaveHappened();
        }

        // ----- helpers -----

        private static AvisoPlazoLegalFinDeMes Aviso() => new AvisoPlazoLegalFinDeMes
        {
            Empresa = "1",
            FechaCorte = CORTE,
            Usuario = "NUEVAVISION\\Alfredo",
            Facturas = new List<FilaAvisoPlazoLegal>
            {
                new FilaAvisoPlazoLegal { Empresa = "1", Cliente = "12345", Contacto = "0", Factura = "NV26100", AlbaranMasAntiguo = 732380,
                    FechaEntregaMasAntigua = PRINCIPIO_MES, UltimoVencimiento = new DateTime(2027, 1, 29), Dias = 87, DiasDeExceso = 27,
                    PlazosPago = "60D", Confirmado = true, AceptadoPor = "NUEVAVISION\\Alfredo", AceptadoEl = HOY },
                new FilaAvisoPlazoLegal { Empresa = "1", Cliente = "33333", Contacto = "0", Factura = "NV26300", AlbaranMasAntiguo = 732390,
                    FechaEntregaMasAntigua = PRINCIPIO_MES, UltimoVencimiento = new DateTime(2027, 1, 29), Dias = 87, DiasDeExceso = 27,
                    PlazosPago = "60D", Confirmado = false, AceptadoPor = "NUEVAVISION\\Alfredo", AceptadoEl = HOY }
            }
        };

        private ServicioFacturarFinDeMes Servicio()
        {
            return new ServicioFacturarFinDeMes(db, new EstrategiaAgrupacionFinDeMes(db, Preferencias()),
                new MotorAgrupacionPedidos(db, A.Fake<IPersistenciaMovimientoLineas>()), servicioFacturas)
            {
                ClienteExigeSuPedido = (e, c) => false,
                Hoy = () => HOY,
                LectorPlazoLegal = lector,
                Retenciones = RetencionesFinDeMesTests.Ninguna(),
                EncolarAvisoPlazoLegal = a => avisos.Add(a)
            };
        }

        private static OpcionesFinDeMes Opciones() => new OpcionesFinDeMes { Empresa = "1", FechaCorte = CORTE };

        private static OpcionesFinDeMes Confirmando(PreviaFinDeMes previa)
        {
            OpcionesFinDeMes opciones = Opciones();
            opciones.GruposConfirmados = previa.Grupos.Select(g => new GrupoConfirmadoFinDeMesDTO { Clave = g.Clave, Huella = g.Huella }).ToList();
            return opciones;
        }

        private static CabPedidoVta PedidoConPlazos(int numero, string cliente, string plazos, params LinPedidoVta[] lineas)
        {
            CabPedidoVta pedido = Pedido(numero, cliente, "0", lineas);
            pedido.PlazosPago = plazos;
            pedido.Forma_Pago = "RCB";
            return pedido;
        }

        private static LinPedidoVta Albaran(int orden, DateTime fecha, int albaran)
        {
            LinPedidoVta linea = Linea(orden, Constantes.EstadosLineaVenta.ALBARAN, fecha);
            linea.Nº_Albarán = albaran;
            linea.Base_Imponible = 100m;
            linea.Total = 121m;
            return linea;
        }
    }
}
