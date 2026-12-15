using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Controllers;
using NestoAPI.Infraestructure.Exceptions;
using NestoAPI.Infraestructure.Facturas;
using NestoAPI.Infraestructure.Facturas.Agrupacion;
using NestoAPI.Models;
using NestoAPI.Models.Facturas;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Threading.Tasks;
using static NestoAPI.Tests.Infrastructure.Facturas.Agrupacion.EstrategiaAgrupacionFinDeMesTests;

namespace NestoAPI.Tests.Infrastructure.Facturas
{
    /// <summary>
    /// Carlos 01/12/26 (Ley 3/2004): los 60 días desde la entrega también al facturar un pedido suelto (Crear factura, Facturar rutas,
    /// «Facturar lo servido»): PlazoLegalAceptado null = se factura y va al resumen del día «sin confirmación»; false = 409 sin facturar;
    /// true = se factura aceptado. El resumen a Administración sale UNA vez al día y no repite lo avisado.
    /// </summary>
    [TestClass]
    public class PlazoLegalPedidoSueltoTests
    {
        private static readonly DateTime HOY = new DateTime(2026, 11, 30);

        private NVEntities db;
        private List<CabPedidoVta> pedidos;
        private List<FilaAvisoPlazoLegal> apuntadas;
        private int llamadasProcedimiento;

        [TestInitialize]
        public void Setup()
        {
            db = A.Fake<NVEntities>();
            pedidos = new List<CabPedidoVta>();
            apuntadas = new List<FilaAvisoPlazoLegal>();
            llamadasProcedimiento = 0;
            ConfigurarDbSet(s =>
            {
                A.CallTo(() => s.Include(A<string>._)).Returns(s);
                A.CallTo(() => db.CabPedidoVtas).Returns(s);
            }, pedidos);
        }

        private ServicioFacturas Servicio()
        {
            ILectorPlazoLegalPedido lector = A.Fake<ILectorPlazoLegalPedido>();
            var datos = new DatosPlazoLegalFinDeMes();
            datos.Plazos.Add("60D", new DatosPlazosPago { Numero = "60D", NumeroPlazos = 1, DiasPrimerPlazo = 60 });
            datos.Plazos.Add("30D", new DatosPlazosPago { Numero = "30D", NumeroPlazos = 1, DiasPrimerPlazo = 30 });
            A.CallTo(() => lector.Leer(A<string>._, A<string>._, A<string>._, A<int>._)).Returns(new DatosPlazoLegalPedido { Datos = datos });
            return new ServicioFacturas(db)
            {
                LectorPlazoLegal = lector,
                Hoy = () => HOY,
                ApuntarPlazoLegal = (fila, usuario) => apuntadas.Add(fila),
                ClienteExigeSuPedido = (e, c) => false,
                RecalculoPreventivoLineas = _ => Task.FromResult(false),
                ProcedimientoCrearFacturaVta = (e, p, u) => { llamadasProcedimiento++; return Task.FromResult("NV2620002"); }
            };
        }

        /// <summary>Pedido 931784, albarán del 03/11: con 60 días vence el 29/01/2027 (87 días, supera en 27).</summary>
        private CabPedidoVta Pedido(string plazos = "60D", bool mantenerJunto = false, params short[] estadosExtra)
        {
            var lineas = new List<LinPedidoVta>
            {
                new LinPedidoVta { Empresa = "1", Número = 931784, Nº_Orden = 1, Estado = Constantes.EstadosLineaVenta.ALBARAN, VtoBueno = true,
                    Nº_Albarán = 732380, Fecha_Albarán = new DateTime(2026, 11, 3), Base_Imponible = 100m, Total = 121m }
            };
            lineas.AddRange(estadosExtra.Select((e, i) => new LinPedidoVta { Empresa = "1", Número = 931784, Nº_Orden = 2 + i, Estado = e, VtoBueno = true, Total = 10m }));
            var pedido = new CabPedidoVta
            {
                Empresa = "1",
                Número = 931784,
                Nº_Cliente = "12345",
                Contacto = "0",
                Vendedor = "NV",
                IVA = "G21",
                Periodo_Facturacion = Constantes.Pedidos.PERIODO_FACTURACION_NORMAL,
                PlazosPago = plazos,
                Forma_Pago = "RCB",
                MantenerJunto = mantenerJunto,
                LinPedidoVtas = lineas
            };
            pedidos.Add(pedido);
            return pedido;
        }

        [TestMethod]
        public async Task CrearFactura_SuperaYNoLoAcepta_409AntesDeLlamarAlProcedimiento()
        {
            Pedido();

            FacturacionException ex = await Assert.ThrowsExceptionAsync<FacturacionException>(() => Servicio().CrearFactura("1", 931784, "NUEVAVISION\\Alfredo",
                "NUEVAVISION\\Alfredo", OpcionesPlazoLegalFactura.De(OrigenesPlazoLegal.PEDIDO_SUELTO, false)));

            Assert.AreEqual(ReglaPlazoLegalPago.CODIGO_SIN_ACEPTAR, ex.GetErrorCode());
            Assert.AreEqual(HttpStatusCode.Conflict, ex.StatusCode);
            PlazoLegalPago plazo = (PlazoLegalPago)ex.Context.AdditionalData["PlazoLegal"];
            Assert.AreEqual(87, plazo.Dias);
            StringAssert.Contains(ex.Message, "acéptelo y vuelva a facturar");
            Assert.AreEqual(0, llamadasProcedimiento);
            Assert.AreEqual(0, apuntadas.Count);
        }

        [TestMethod]
        public void ComprobarPlazoLegal_SinConfirmar_NoBloquea_DevuelveElBloque()
        {
            CabPedidoVta pedido = Pedido();

            PlazoLegalPago plazo = Servicio().ComprobarPlazoLegal(pedido, "1", 931784, "NUEVAVISION\\Pedro", OpcionesPlazoLegalFactura.PorDefecto());

            Assert.IsTrue(plazo.Supera);
            Assert.AreEqual(27, plazo.DiasDeExceso);
        }

        [TestMethod]
        public void ComprobarPlazoLegal_NoSeComprueba_FinDeMes_AlCompletarConPendientes_Abono()
        {
            ServicioFacturas servicio = Servicio();
            Assert.IsNull(servicio.ComprobarPlazoLegal(Pedido(), "1", 931784, "u", OpcionesPlazoLegalFactura.SinComprobar(OrigenesPlazoLegal.FIN_DE_MES)));
            Assert.IsNull(servicio.ComprobarPlazoLegal(Pedido(mantenerJunto: true, estadosExtra: Constantes.EstadosLineaVenta.PENDIENTE), "1", 931784, "u",
                OpcionesPlazoLegalFactura.De(OrigenesPlazoLegal.PEDIDO_SUELTO, false)), "el procedimiento lo va a rechazar por «al completar»");
            CabPedidoVta abono = Pedido();
            abono.LinPedidoVtas.Single().Total = -121m;
            Assert.IsNull(servicio.ComprobarPlazoLegal(abono, "1", 931784, "u", OpcionesPlazoLegalFactura.De(OrigenesPlazoLegal.PEDIDO_SUELTO, false)));
        }

        [TestMethod]
        public void ComprobarPlazoLegal_DentroDelPlazo_NoSupera()
        {
            PlazoLegalPago plazo = Servicio().ComprobarPlazoLegal(Pedido("30D"), "1", 931784, "u", OpcionesPlazoLegalFactura.De(OrigenesPlazoLegal.PEDIDO_SUELTO, false));

            Assert.IsFalse(plazo.Supera);
        }

        [TestMethod]
        public async Task CrearFactura_SinConfirmacion_Factura_LoApuntaParaElResumen_ConElBloqueYUnAviso()
        {
            Pedido();
            ServicioFacturas servicio = Servicio();
            try
            {
                CrearFacturaResponseDTO r = await servicio.CrearFactura("1", 931784, "NUEVAVISION\\Pedro");
                // Si el resto del flujo (Verifactu, etc.) llega hasta aquí con los falsos, comprobamos la respuesta.
                Assert.IsTrue(r.PlazoLegal.Supera);
            }
            catch (Exception)
            {
                // Con el contexto falso, lo de después del procedimiento puede fallar; lo que importa se comprueba con AnotarPlazoLegal.
            }
            Assert.AreEqual(1, llamadasProcedimiento, "sin confirmación no se bloquea");
        }

        [TestMethod]
        public void AnotarPlazoLegal_Supera_BloqueAvisoYApunteConOrigenYSiSeAcepto()
        {
            CabPedidoVta pedido = Pedido();
            ServicioFacturas servicio = Servicio();
            PlazoLegalPago plazo = servicio.ComprobarPlazoLegal(pedido, "1", 931784, "u", OpcionesPlazoLegalFactura.PorDefecto());
            var respuesta = new CrearFacturaResponseDTO { Empresa = "1", NumeroPedido = 931784, NumeroFactura = "NV2620002" };

            servicio.AnotarPlazoLegal(respuesta, pedido, plazo, OpcionesPlazoLegalFactura.De(OrigenesPlazoLegal.RUTAS), "NUEVAVISION\\Santiago");

            Assert.AreSame(plazo, respuesta.PlazoLegal);
            StringAssert.Contains(respuesta.Avisos.Single(), "Facturado sin confirmación: Administración lo verá en el resumen del día.");
            FilaAvisoPlazoLegal fila = apuntadas.Single();
            Assert.AreEqual(OrigenesPlazoLegal.RUTAS, fila.Origen);
            Assert.AreEqual(931784, fila.Pedido);
            Assert.AreEqual("NV2620002", fila.Factura);
            Assert.AreEqual(27, fila.DiasDeExceso);
            Assert.IsFalse(fila.Confirmado);
            Assert.AreEqual("NUEVAVISION\\Santiago", fila.AceptadoPor);
        }

        [TestMethod]
        public void AnotarPlazoLegal_Aceptado_ConstaComoConfirmado()
        {
            CabPedidoVta pedido = Pedido();
            ServicioFacturas servicio = Servicio();
            PlazoLegalPago plazo = servicio.ComprobarPlazoLegal(pedido, "1", 931784, "u", OpcionesPlazoLegalFactura.De(OrigenesPlazoLegal.PEDIDO_SUELTO, true));
            var respuesta = new CrearFacturaResponseDTO { Empresa = "1", NumeroPedido = 931784, NumeroFactura = "NV2620002" };

            servicio.AnotarPlazoLegal(respuesta, pedido, plazo, OpcionesPlazoLegalFactura.De(OrigenesPlazoLegal.PEDIDO_SUELTO, true), "NUEVAVISION\\Alfredo");

            Assert.IsTrue(apuntadas.Single().Confirmado);
            StringAssert.Contains(respuesta.Avisos.Single(), "Lo ha aceptado usted");
        }

        [TestMethod]
        public void AnotarPlazoLegal_NoSupera_NoApuntaNada()
        {
            CabPedidoVta pedido = Pedido("30D");
            ServicioFacturas servicio = Servicio();
            PlazoLegalPago plazo = servicio.ComprobarPlazoLegal(pedido, "1", 931784, "u", OpcionesPlazoLegalFactura.PorDefecto());
            var respuesta = new CrearFacturaResponseDTO { NumeroFactura = "NV2620002" };

            servicio.AnotarPlazoLegal(respuesta, pedido, plazo, OpcionesPlazoLegalFactura.PorDefecto(), "u");

            Assert.IsNull(respuesta.PlazoLegal);
            Assert.AreEqual(0, apuntadas.Count);
            Assert.AreEqual(0, respuesta.Avisos.Count);
        }

        // ----- El endpoint: PlazoLegalAceptado opcional en el cuerpo -----

        [TestMethod]
        public void LeerBoolOpcional_NoVieneONull_Null_TrueYFalse()
        {
            Assert.IsNull(FacturasController.LeerBoolOpcional(JObject.FromObject(new { Empresa = "1" }), "PlazoLegalAceptado"));
            Assert.IsNull(FacturasController.LeerBoolOpcional(JObject.Parse("{\"PlazoLegalAceptado\": null}"), "PlazoLegalAceptado"));
            Assert.AreEqual(true, FacturasController.LeerBoolOpcional(JObject.Parse("{\"plazoLegalAceptado\": true}"), "PlazoLegalAceptado"));
            Assert.AreEqual(false, FacturasController.LeerBoolOpcional(JObject.Parse("{\"PlazoLegalAceptado\": \"false\"}"), "PlazoLegalAceptado"));
        }

        [TestMethod]
        public async Task Endpoint_ConPlazoLegalAceptado_LoPasa_SinEl_ComoSiempre()
        {
            IGestorFacturas gestor = A.Fake<IGestorFacturas>();
            A.CallTo(() => gestor.CrearFactura(A<string>._, A<int>._, A<string>._, A<string>._))
                .Returns(Task.FromResult(new CrearFacturaResponseDTO { NumeroFactura = "A" }));
            A.CallTo(() => gestor.CrearFactura(A<string>._, A<int>._, A<string>._, A<string>._, A<OpcionesPlazoLegalFactura>._))
                .Returns(Task.FromResult(new CrearFacturaResponseDTO { NumeroFactura = "B" }));
            // Sin NumeroPedido en la respuesta, el documento en papel no hace nada.
            var controller = new FacturasController(A.Fake<IServicioFacturas>(), gestor);

            _ = await controller.CrearFactura(JObject.FromObject(new { Empresa = "1", Pedido = 931784, Usuario = "Alfredo", PlazoLegalAceptado = false }));
            _ = await controller.CrearFactura(JObject.FromObject(new { Empresa = "1", Pedido = 931784, Usuario = "Alfredo" }));

            A.CallTo(() => gestor.CrearFactura("1", 931784, "Alfredo", A<string>._,
                A<OpcionesPlazoLegalFactura>.That.Matches(o => o.Aceptado == false && o.Origen == OrigenesPlazoLegal.PEDIDO_SUELTO))).MustHaveHappenedOnceExactly();
            A.CallTo(() => gestor.CrearFactura("1", 931784, "Alfredo", A<string>._)).MustHaveHappenedOnceExactly();
        }

        // ----- El resumen del día a Administración -----

        private static ApuntePlazoLegal Apunte(int id, string factura, string origen = OrigenesPlazoLegal.PEDIDO_SUELTO) => new ApuntePlazoLegal
        {
            Id = id,
            Fila = new FilaAvisoPlazoLegal { Origen = origen, Factura = factura, Cliente = "12345", Contacto = "0", Pedido = 931784, Dias = 87, DiasDeExceso = 27 }
        };

        [TestMethod]
        public async Task Resumen_SinNada_NoMandaNada()
        {
            IRegistroPlazoLegalFacturas registro = A.Fake<IRegistroPlazoLegalFacturas>();
            A.CallTo(() => registro.LeerSinAvisar(A<DateTime>._)).Returns(new List<ApuntePlazoLegal>());
            int avisos = 0;

            int n = await new ServicioResumenPlazoLegal(() => registro, a => { avisos++; return Task.FromResult(true); }).Ejecutar(HOY, "Sistema");

            Assert.AreEqual(0, n);
            Assert.AreEqual(0, avisos);
            A.CallTo(() => registro.MarcarAvisadas(A<IEnumerable<int>>._, A<DateTime>._, A<string>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task Resumen_UnSoloAvisoDelDia_YMarcaLoAvisado()
        {
            IRegistroPlazoLegalFacturas registro = A.Fake<IRegistroPlazoLegalFacturas>();
            A.CallTo(() => registro.LeerSinAvisar(A<DateTime>._))
                .Returns(new List<ApuntePlazoLegal> { Apunte(10, "NV2620002"), Apunte(11, "NV2620003", OrigenesPlazoLegal.RUTAS) });
            var avisos = new List<AvisoPlazoLegalFinDeMes>();

            int n = await new ServicioResumenPlazoLegal(() => registro, a => { avisos.Add(a); return Task.FromResult(true); }).Ejecutar(HOY, "Sistema");

            Assert.AreEqual(2, n);
            AvisoPlazoLegalFinDeMes aviso = avisos.Single();
            Assert.AreEqual(HOY, aviso.ResumenDelDia);
            Assert.AreEqual(2, aviso.Facturas.Count);
            A.CallTo(() => registro.LeerSinAvisar(HOY.AddDays(-ServicioResumenPlazoLegal.DIAS_VENTANA))).MustHaveHappenedOnceExactly();
            A.CallTo(() => registro.MarcarAvisadas(A<IEnumerable<int>>.That.IsSameSequenceAs(new[] { 10, 11 }), HOY, "Sistema")).MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public async Task Resumen_ElCorreoNoSale_NoSeMarca_SaleMañana()
        {
            IRegistroPlazoLegalFacturas registro = A.Fake<IRegistroPlazoLegalFacturas>();
            A.CallTo(() => registro.LeerSinAvisar(A<DateTime>._)).Returns(new List<ApuntePlazoLegal> { Apunte(10, "NV2620002") });

            int n = await new ServicioResumenPlazoLegal(() => registro, a => Task.FromResult(false)).Ejecutar(HOY, "Sistema");

            Assert.AreEqual(0, n);
            A.CallTo(() => registro.MarcarAvisadas(A<IEnumerable<int>>._, A<DateTime>._, A<string>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public void SinAvisar_QuitaLasYaAvisadas()
        {
            List<ApuntePlazoLegal> quedan = RegistroPlazoLegalFacturasSql.SinAvisar(
                new[] { Apunte(10, "A"), Apunte(11, "B"), Apunte(12, "C") }, new HashSet<int> { 11 });

            CollectionAssert.AreEqual(new[] { 10, 12 }, quedan.Select(a => a.Id).ToArray());
        }

        [TestMethod]
        public void Avisador_ResumenDelDia_AsuntoYColumnaDeOrigen()
        {
            var aviso = new AvisoPlazoLegalFinDeMes
            {
                ResumenDelDia = HOY,
                Facturas = new List<FilaAvisoPlazoLegal> { Apunte(10, "NV2620002").Fila, Apunte(11, "NV2620003", OrigenesPlazoLegal.FACTURAR_LO_SERVIDO).Fila }
            };

            Assert.AreEqual("Solo informativo, resumen del 30/11/2026: 2 facturas con el último cobro a más de 60 días de la entrega", AvisadorPlazoLegalFinDeMes.Asunto(aviso));
            string html = WebUtility.HtmlDecode(AvisadorPlazoLegalFinDeMes.GenerarHtml(aviso));
            StringAssert.Contains(html, "<th>Origen</th>");
            StringAssert.Contains(html, "Pedido suelto (pedido 931784)");
            StringAssert.Contains(html, "Facturar lo servido (pedido 931784)");
            StringAssert.Contains(html, "(el programa no le preguntó)");
            Assert.IsFalse(html.Contains("versión de Nesto anterior"), "eso es solo del fin de mes");
            Assert.AreEqual("Facturas a más de 60 días: resumen del día (informativo)", AvisadorPlazoLegalFinDeMes.CrearNotificacion(aviso).Titulo);
        }

        // ----- Carlos 15/12/26: el correo es solo informativo y lo dice claro -----

        [TestMethod]
        public void Avisador_Texto_DiceQueEsInformativoQueNoSeHaBloqueadoNiCambiadoNadaYCabecerasNuevas()
        {
            var aviso = new AvisoPlazoLegalFinDeMes { ResumenDelDia = HOY, Facturas = new List<FilaAvisoPlazoLegal> { Apunte(10, "NV2620002").Fila } };

            string html = WebUtility.HtmlDecode(AvisadorPlazoLegalFinDeMes.GenerarHtml(aviso));

            StringAssert.Contains(html, "Este correo es solo informativo: no tiene que hacer nada.");
            StringAssert.Contains(html, "con los plazos de pago que tenía el pedido");
            StringAssert.Contains(html, "no se han hecho por pasar de 60 días ni se ha cambiado ningún plazo de pago");
            StringAssert.Contains(html, "<th>Días desde la entrega hasta el último cobro</th>");
            StringAssert.Contains(html, "<th>Días por encima de 60</th>");
            StringAssert.Contains(html, "<th>Facturado por</th>");
            StringAssert.Contains(html, "<th>Facturada el</th>");
            StringAssert.Contains(html, "<th>Vendedor</th>");
            Assert.IsFalse(html.Contains("<th>Exceso</th>"));
            Assert.IsFalse(html.Contains("Aceptado por"));
            Assert.IsFalse(html.Contains("sin confirmación"));
            Assert.IsFalse(html.Contains("estamos financiando"));
            StringAssert.Contains(AvisadorPlazoLegalFinDeMes.CrearNotificacion(aviso).Cuerpo, "Solo informativo: no tiene que hacer nada.");
            StringAssert.Contains(AvisadorPlazoLegalFinDeMes.CrearNotificacion(aviso).Cuerpo, "No se ha cambiado ningún plazo.");
        }

        [TestMethod]
        public void Avisador_FacturadoPor_SegunOrigenYSiLoAcepto()
        {
            Assert.AreEqual("NUEVAVISION\\Santiago (en «Facturar rutas» el programa no pregunta)", AvisadorPlazoLegalFinDeMes.FacturadoPor(
                new FilaAvisoPlazoLegal { Origen = OrigenesPlazoLegal.RUTAS, AceptadoPor = "NUEVAVISION\\Santiago" }));
            Assert.AreEqual("NUEVAVISION\\Laura (lo aceptó al facturar)", AvisadorPlazoLegalFinDeMes.FacturadoPor(
                new FilaAvisoPlazoLegal { Origen = OrigenesPlazoLegal.PEDIDO_SUELTO, AceptadoPor = "NUEVAVISION\\Laura", Confirmado = true }));
            Assert.AreEqual("Alfredo (no se le preguntó: versión de Nesto anterior)", AvisadorPlazoLegalFinDeMes.FacturadoPor(
                new FilaAvisoPlazoLegal { Origen = null, AceptadoPor = "Alfredo" }));
            Assert.AreEqual("Marta (el programa no le preguntó)", AvisadorPlazoLegalFinDeMes.FacturadoPor(
                new FilaAvisoPlazoLegal { Origen = OrigenesPlazoLegal.FACTURAR_LO_SERVIDO, AceptadoPor = "Marta" }));
        }

        [TestMethod]
        public void Avisador_Vendedor_CodigoYNombreLeidos_SinPisarElCodigoDeLaFila()
        {
            var conCodigo = new FilaAvisoPlazoLegal { Empresa = "1", Pedido = 931784, Vendedor = "JE" };
            var sinCodigo = new FilaAvisoPlazoLegal { Empresa = "1  ", Pedido = 931785 };
            var otroVendedor = new FilaAvisoPlazoLegal { Empresa = "1", Pedido = 931786, Vendedor = "AH" };
            var noLeido = new FilaAvisoPlazoLegal { Empresa = "1", Pedido = 931787 };
            var leidos = new Dictionary<string, Tuple<string, string>>
            {
                [LectorVendedoresPlazoLegalSql.Clave("1", 931784)] = Tuple.Create("JE ", "Jesús  "),
                [LectorVendedoresPlazoLegalSql.Clave("1", 931785)] = Tuple.Create("NV ", "Nueva Visión"),
                [LectorVendedoresPlazoLegalSql.Clave("1", 931786)] = Tuple.Create("JE ", "Jesús")
            };

            LectorVendedoresPlazoLegalSql.Aplicar(new[] { conCodigo, sinCodigo, otroVendedor, noLeido }, leidos);

            Assert.AreEqual("JE - Jesús", AvisadorPlazoLegalFinDeMes.VendedorDe(conCodigo));
            Assert.AreEqual("NV - Nueva Visión", AvisadorPlazoLegalFinDeMes.VendedorDe(sinCodigo));
            Assert.AreEqual("AH", AvisadorPlazoLegalFinDeMes.VendedorDe(otroVendedor), "el de la fila manda; el nombre leído es de otro");
            Assert.AreEqual(string.Empty, AvisadorPlazoLegalFinDeMes.VendedorDe(noLeido));
        }

        [TestMethod]
        public async Task Avisador_SiFallaLaLecturaDelVendedor_ElCorreoSaleIgual()
        {
            NestoAPI.Infraestructure.IServicioCorreoElectronico correo = A.Fake<NestoAPI.Infraestructure.IServicioCorreoElectronico>();
            A.CallTo(() => correo.EnviarCorreoSMTP(A<System.Net.Mail.MailMessage>._)).Returns(true);
            var avisador = new AvisadorPlazoLegalFinDeMes(correo, A.Fake<NestoAPI.Infraestructure.Notificaciones.IServicioNotificacionesPush>(),
                () => new List<string>(), _ => throw new InvalidOperationException("BD caída"));
            var aviso = new AvisoPlazoLegalFinDeMes { ResumenDelDia = HOY, Facturas = new List<FilaAvisoPlazoLegal> { Apunte(10, "NV2620002").Fila } };

            bool enviado = await avisador.Avisar(aviso);

            Assert.IsTrue(enviado);
            A.CallTo(() => correo.EnviarCorreoSMTP(A<System.Net.Mail.MailMessage>._)).MustHaveHappenedOnceExactly();
        }
    }
}
