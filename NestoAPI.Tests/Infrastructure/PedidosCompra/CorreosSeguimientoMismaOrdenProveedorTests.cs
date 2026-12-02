using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Infraestructure.PedidosCompra.CorreosSeguimiento;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace NestoAPI.Tests.Infrastructure.PedidosCompra
{
    /// <summary>
    /// 02/12/26 (Carlos, caso real del 01-02/12/26, Weelko, pedido de compra 221012): «misma orden del proveedor que un envío ya asignado → mismo
    /// pedido». 01/12 13:07 aviso «Albarán AM/OUT/09117» → 221012 por sus líneas; 14:44 TXT «Expedición 300-8519123», «Referencia:
    /// SO254374AMOUT09117» → 221012 (a mano); 02/12 10:43 aviso «Albarán WK/OUT/79398» → 221012 por sus líneas; 12:13 TXT «Expedición
    /// 300-8519168», «Referencia: SO254374WKOUT79398» → cinco candidatos y asignado a mano. Los dos envíos llevan la misma orden, SO254374.
    /// </summary>
    [TestClass]
    public class CorreosSeguimientoMismaOrdenProveedorTests
    {
        private const string PROVEEDOR = "413";

        private const string WEELKO_SALIDA_1 = "Hola NUEVA VISION, SA ¡Su pedido está preparado y ha salido de nuestro almacén! Podrá seguir el estado de la entrega a través "
            + "del siguiente enlace: Tracking Le informamos que en su espacio personal de la B2B ya puede consultar y descargar su factura electrónica. "
            + "Dirección de entrega Fecha de la compra Número de pedido Referencia cliente NUEVA VISION, SA 28/11/2026 10:12:41 "
            + "AM/OUT/09117 29711 El pedido será enviado por: TXT 2026.V2 Resumen del pedido: Producto Cantidad [F806.N] UTECH HIGH FREQUENCY 2,00 "
            + "[WKB001] HIGHTECH AIR - PRESSOTHERAPY MACHINE 1,00 TXT 2026.V2: Servicio de transporte 1,00 ¡Quedamos a su disposición! Hasta pronto. "
            + "WEELKO BARCELONA, S.L.";

        private const string WEELKO_SALIDA_2 = "Hola NUEVA VISION, SA ¡Su pedido está preparado y ha salido de nuestro almacén! Podrá seguir el estado de la entrega a través "
            + "del siguiente enlace: Tracking Le informamos que en su espacio personal de la B2B ya puede consultar y descargar su factura electrónica. "
            + "Dirección de entrega Fecha de la compra Número de pedido Referencia cliente NUEVA VISION, SA 28/11/2026 10:12:41 "
            + "WK/OUT/79398 21325 El pedido será enviado por: TXT 2026.V2 Resumen del pedido: Producto Cantidad [F806.N] UTECH HIGH FREQUENCY 2,00 "
            + "[WKB001] HIGHTECH AIR - PRESSOTHERAPY MACHINE 1,00 TXT 2026.V2: Servicio de transporte 1,00 ¡Quedamos a su disposición! Hasta pronto. "
            + "WEELKO BARCELONA, S.L.";

        private static string Txt(string expedicion, string referencia) =>
            $"Grupo TXT le efectuará en breve la entrega de la expedición {expedicion} Enviado por: Nombre: WEELKO BARCELONA SL "
            + $"Dirección: P.I. LA VALLDAN CAMI DE LA GARRETA 92 Referencia: {referencia} Destinatario: Nombre: NUEVA VISION, SA Dirección: Rio Tietar, 11 nave 22 "
            + "Población: Algete Para más información, no dude en contactar con nosotros al 902 02 06 16. También puede ver los datos de la expedición en el enlace: "
            + "https://Tracking.txt.es?TOKEN=ngclgmbfhfhhjhhhhhhhlkfhjmcfh Por favor no conteste a este mensaje, se ha generado de forma automática";

        private static readonly DateTime AVISO_1 = new DateTime(2026, 12, 1, 13, 7, 0);
        private static readonly DateTime TXT_1 = new DateTime(2026, 12, 1, 14, 44, 0);
        private static readonly DateTime AVISO_2 = new DateTime(2026, 12, 2, 10, 43, 0);
        private static readonly DateTime TXT_2 = new DateTime(2026, 12, 2, 12, 13, 0);
        private static readonly DateTime ANTES = new DateTime(2026, 12, 10);
        private static int siguiente = 1;

        private RepositorioCorreosSeguimientoEnMemoria repositorio;
        private List<Exception> errores;
        private DateTime ahora;

        #region LA REGLA (pura): la orden del proveedor

        [TestMethod]
        public void Orden_PorElAlbaranDelAviso_LoQueVaDelante()
        {
            Assert.AreEqual("SO254374", ReglaMismaOrdenProveedor.OrdenPorAlbaran("SO254374AMOUT09117", new[] { "AMOUT09117" }));
            Assert.IsNull(ReglaMismaOrdenProveedor.OrdenPorAlbaran("AMOUT09117", new[] { "AMOUT09117" }), "nada delante: sin orden");
            Assert.IsNull(ReglaMismaOrdenProveedor.OrdenPorAlbaran("SO1AMOUT09117", new[] { "AMOUT09117" }), "lo de delante es demasiado corto");
            Assert.AreEqual("SO254374", ReglaMismaOrdenProveedor.OrdenComun("SO254374WKOUT79398", "SO254374AMOUT09117", new[] { "AMOUT09117" }, mismaAgencia: false),
                "(a): la otra referencia empieza por la orden y sigue con letras; vale aunque sean agencias distintas");
            Assert.IsNull(ReglaMismaOrdenProveedor.OrdenComun("SO2543741WKOUT79398", "SO254374AMOUT09117", new[] { "AMOUT09117" }, mismaAgencia: true),
                "SO2543741 no es la orden SO254374 (la cifra sigue)");
        }

        [TestMethod]
        public void Orden_PorElPrefijoComun_SoloMismaAgenciaYLargo()
        {
            Assert.AreEqual("SO254374", ReglaMismaOrdenProveedor.OrdenComun("SO254374WKOUT79398", "SO254374AMOUT09117", null, mismaAgencia: true));
            Assert.IsNull(ReglaMismaOrdenProveedor.OrdenComun("SO254374WKOUT79398", "SO254374AMOUT09117", null, mismaAgencia: false), "(b) solo en la misma agencia");
            Assert.IsNull(ReglaMismaOrdenProveedor.PrefijoComun("SO2543741AB", "SO2543749CD"), "órdenes consecutivas: el prefijo se corta en «SO»");
            Assert.IsNull(ReglaMismaOrdenProveedor.PrefijoComun("AB1234XYZ1", "AB1234QQQ2"), "prefijo corto (6)");
            Assert.IsNull(ReglaMismaOrdenProveedor.PrefijoComun("ABCDEFGH12XA", "ABCDEFGH12YB"), "largo, pero con pocas cifras");
            Assert.IsNull(ReglaMismaOrdenProveedor.PrefijoComun("SO254374AMOUT", "SO254374AMOUT"), "iguales: podría ser un código fijo");
            Assert.IsNull(ReglaMismaOrdenProveedor.PrefijoComun("SO254374", "SO254374WKOUT79398"), "a una no le queda cola");
            Assert.AreEqual("SO254374", ReglaMismaOrdenProveedor.OrdenComun("so-254374/am/out/09117", "SO254374 WK OUT 79398", null, mismaAgencia: true),
                "se comparan normalizadas");
        }

        private static EnvioConOrden Envio(int pedido = 221012, string referencia = "SO254374AMOUT09117", string proveedor = PROVEEDOR, DateTime? recibido = null,
            string agencia = "TXT", string codigo = "300-8519123") => new EnvioConOrden
            {
                MensajeId = "<envio" + pedido + referencia + "@txt>", Recibido = recibido ?? TXT_1, Agencia = agencia, Codigo = codigo,
                Referencias = new List<string> { referencia }, Empresa = "1", Pedido = pedido, Proveedor = proveedor
            };

        private static List<PedidoCompraEnAire> EnAire(params int[] pedidos) =>
            (pedidos.Any() ? pedidos : new[] { 221029, 221012, 220980, 220181 })
                .Select(p => new PedidoCompraEnAire { Empresa = "1", Pedido = p, Proveedor = PROVEEDOR }).ToList();

        private static readonly List<string> REFERENCIAS_2 = new List<string> { "SO254374WKOUT79398", "SO254374", "WKOUT79398" };

        private static AvisoConAlbaran AvisoAm() => new AvisoConAlbaran
        {
            MensajeId = "<am@weelko>", Recibido = AVISO_1, Albaran = "AM/OUT/09117", AlbaranNormalizado = "AMOUT09117", Empresa = "1", Pedido = 221012, Proveedor = PROVEEDOR
        };

        [TestMethod]
        public void Decidir_PorElPrefijo_EsElPedidoDelOtroEnvio()
        {
            ResultadoMismaOrdenProveedor r = ReglaMismaOrdenProveedor.Decidir(REFERENCIAS_2, "TXT", PROVEEDOR, TXT_2, "<txt2>", new[] { Envio() }, null, EnAire());

            Assert.AreEqual(221012, r.Candidato.Pedido);
            Assert.AreEqual(AsignadorPedidosCompra.MOTIVO_MISMA_ORDEN_PROVEEDOR, r.Candidato.Motivo);
            Assert.AreEqual("SO254374", r.Orden);
            Assert.AreEqual("La referencia SO254374WKOUT79398 lleva la misma orden del proveedor, SO254374, que el envío 300-8519123 del 01/12, que es del pedido 221012.",
                r.Explicacion);
            Assert.AreEqual(r.Explicacion, r.Candidato.Explicacion);
        }

        [TestMethod]
        public void Decidir_PorElAlbaran_TambienConOtraAgencia()
        {
            Assert.IsNull(ReglaMismaOrdenProveedor.Decidir(REFERENCIAS_2, "MBE", PROVEEDOR, TXT_2, null, new[] { Envio() }, null, EnAire()),
                "sin avisos y otra agencia: el prefijo no basta");
            Assert.AreEqual(221012, ReglaMismaOrdenProveedor.Decidir(REFERENCIAS_2, "MBE", PROVEEDOR, TXT_2, null, new[] { Envio() }, new[] { AvisoAm() }, EnAire())
                .Candidato.Pedido, "con el aviso AM/OUT/09117 se sabe que la orden es SO254374");
        }

        [TestMethod]
        public void Decidir_OtroProveedor_NoDecide()
        {
            Assert.IsNull(ReglaMismaOrdenProveedor.Decidir(REFERENCIAS_2, "TXT", "999", TXT_2, null, new[] { Envio() }, null, EnAire()));
            Assert.IsNull(ReglaMismaOrdenProveedor.Decidir(REFERENCIAS_2, "TXT", null, TXT_2, null, new[] { Envio() }, null, EnAire()));
        }

        [TestMethod]
        public void Decidir_EnvioAntiguo_NoDecide_YUnoPosteriorSi()
        {
            Assert.IsNotNull(ReglaMismaOrdenProveedor.Decidir(REFERENCIAS_2, "TXT", PROVEEDOR, TXT_2, null,
                new[] { Envio(recibido: TXT_2.AddDays(-ReglaMismaOrdenProveedor.DIAS_ENVIO_ANTES)) }, null, EnAire())?.Candidato);
            Assert.IsNull(ReglaMismaOrdenProveedor.Decidir(REFERENCIAS_2, "TXT", PROVEEDOR, TXT_2, null,
                new[] { Envio(recibido: TXT_2.AddDays(-ReglaMismaOrdenProveedor.DIAS_ENVIO_ANTES - 1)) }, null, EnAire()));
            Assert.IsNotNull(ReglaMismaOrdenProveedor.Decidir(REFERENCIAS_2, "TXT", PROVEEDOR, TXT_2, null, new[] { Envio(recibido: TXT_2.AddDays(2)) }, null, EnAire())
                ?.Candidato, "el orden inverso: el otro envío se asignó después");
            Assert.IsNull(ReglaMismaOrdenProveedor.Decidir(REFERENCIAS_2, "TXT", PROVEEDOR, TXT_2, null,
                new[] { Envio(recibido: TXT_2.AddDays(ReglaMismaOrdenProveedor.DIAS_ENVIO_DESPUES + 1)) }, null, EnAire()));
        }

        [TestMethod]
        public void Decidir_EnviosDePedidosDistintos_NoDecide()
        {
            ResultadoMismaOrdenProveedor r = ReglaMismaOrdenProveedor.Decidir(REFERENCIAS_2, "TXT", PROVEEDOR, TXT_2, null,
                new[] { Envio(), Envio(220980, "SO254374XXOUT11111", codigo: "300-8510000") }, null, EnAire());

            Assert.IsNull(r.Candidato);
            Assert.AreEqual("La referencia SO254374WKOUT79398 lleva la orden del proveedor SO254374, que ya salió en envíos de pedidos distintos (220980, 221012): " +
                "no se elige por ella.", r.Explicacion);
            Assert.IsNull(ReglaMismaOrdenProveedor.Decidir(REFERENCIAS_2, "TXT", PROVEEDOR, TXT_2, null,
                new[] { Envio(), Envio(220980, "SO254374XXOUT11111", codigo: "300-8510000") }, null, EnAire(221012))?.Candidato,
                "aunque el otro pedido ya se haya recibido: la orden se repite en pedidos distintos (¿un código fijo?)");
        }

        [TestMethod]
        public void Decidir_PedidoYaRecibido_NoDecide()
        {
            ResultadoMismaOrdenProveedor r = ReglaMismaOrdenProveedor.Decidir(REFERENCIAS_2, "TXT", PROVEEDOR, TXT_2, null, new[] { Envio() }, null, EnAire(221029, 220980));
            Assert.IsNull(r.Candidato);
            Assert.IsNull(ReglaMismaOrdenProveedor.Decidir(REFERENCIAS_2, "TXT", PROVEEDOR, TXT_2, Envio().MensajeId, new[] { Envio() }, null, EnAire()),
                "el propio correo no es «otro envío»");
        }

        private static AsignacionPedidoCompra CincoDeWeelko(string motivo = AsignadorPedidosCompra.MOTIVO_REMITENTE_PAQUETE) => new AsignacionPedidoCompra
        {
            ProveedorPropuesto = PROVEEDOR,
            Candidatos = new[] { 221041, 221029, 221012, 220980, 220181 }
                .Select(p => new CandidatoPedidoCompra { Empresa = "1", Pedido = p, Proveedor = PROVEEDOR, Motivo = motivo }).ToList()
        };

        [TestMethod]
        public void Completar_DeCincoCandidatosAUno_YNuestroNumeroManda()
        {
            AsignacionPedidoCompra previa = CincoDeWeelko();
            AsignacionPedidoCompra a = ReglaMismaOrdenProveedor.Completar(previa, previa, REFERENCIAS_2, "TXT", TXT_2, null, new[] { Envio() }, null, EnAire());
            Assert.AreEqual(221012, ReglaAsignacionInequivoca.Pedido(false, a.Candidatos).Pedido);

            AsignacionPedidoCompra porNumero = CincoDeWeelko(AsignadorPedidosCompra.MOTIVO_NUMERO);
            Assert.AreSame(porNumero, ReglaMismaOrdenProveedor.Completar(porNumero, porNumero, REFERENCIAS_2, "TXT", TXT_2, null, new[] { Envio() }, null, EnAire()));
        }

        [TestMethod]
        public void Completar_ElAlbaranManda_YSiSeContradicenNoDecideNinguna()
        {
            AsignacionPedidoCompra previa = CincoDeWeelko();
            var porAlbaran = new AsignacionPedidoCompra
            {
                ProveedorPropuesto = PROVEEDOR,
                Candidatos = new List<CandidatoPedidoCompra>
                {
                    new CandidatoPedidoCompra { Empresa = "1", Pedido = 221012, Proveedor = PROVEEDOR, Motivo = AsignadorPedidosCompra.MOTIVO_ALBARAN_EN_REFERENCIA,
                        Explicacion = "La referencia SO254374WKOUT79398 contiene el albarán WK/OUT/79398 del aviso de salida del 02/12: es del pedido 221012." }
                }
            };
            Assert.AreSame(porAlbaran, ReglaMismaOrdenProveedor.Completar(previa, porAlbaran, REFERENCIAS_2, "TXT", TXT_2, null, new[] { Envio() }, null, EnAire()),
                "dicen lo mismo: se queda la del albarán");

            AsignacionPedidoCompra contradiccion = ReglaMismaOrdenProveedor.Completar(previa, porAlbaran, REFERENCIAS_2, "TXT", TXT_2, null,
                new[] { Envio(220980) }, null, EnAire());
            Assert.AreEqual(5, contradiccion.Candidatos.Count, "ninguna decide: los cinco de antes");
            Assert.AreEqual("La referencia SO254374WKOUT79398 contiene el albarán WK/OUT/79398 del aviso de salida del 02/12: es del pedido 221012. Pero la referencia " +
                "SO254374WKOUT79398 lleva la misma orden del proveedor, SO254374, que el envío 300-8519123 del 01/12, que es del pedido 220980: como no coinciden, " +
                "no se elige ninguno.", contradiccion.Candidatos[0].Explicacion);
            Assert.IsNull(ReglaAsignacionInequivoca.Pedido(false, contradiccion.Candidatos));
        }

        [TestMethod]
        public void Envio_SoloConPedidoSeguro()
        {
            var fila = new CorreoSeguimientoFila
            {
                MensajeId = "<txt1>", Recibido = TXT_1, Agencia = "TXT", Codigo = "300-8519123", ProveedorPropuesto = PROVEEDOR,
                PedidosCandidatos = AsignadorPedidosCompra.Serializar(CincoDeWeelko().Candidatos), EmpresaAplicada = "1", PedidoAplicado = 221012
            };
            var refs = new List<string> { "SO254374AMOUT09117" };
            Assert.AreEqual(221012, ReglaMismaOrdenProveedor.Envio(fila, refs).Pedido, "aplicado (a mano): su pedido");
            fila.PedidoAplicado = null;
            Assert.IsNull(ReglaMismaOrdenProveedor.Envio(fila, refs), "cinco candidatos sin aplicar");
            fila.PedidosCandidatos = AsignadorPedidosCompra.Serializar(new List<CandidatoPedidoCompra>
            {
                new CandidatoPedidoCompra { Empresa = "1", Pedido = 221012, Proveedor = PROVEEDOR, Motivo = AsignadorPedidosCompra.MOTIVO_CONTROL_PENDIENTES }
            });
            Assert.IsNull(ReglaMismaOrdenProveedor.Envio(fila, refs), "uno solo, pero por un criterio débil");
            fila.PedidosCandidatos = AsignadorPedidosCompra.Serializar(new List<CandidatoPedidoCompra>
            {
                new CandidatoPedidoCompra { Empresa = "1", Pedido = 221012, Proveedor = PROVEEDOR, Motivo = AsignadorPedidosCompra.MOTIVO_ALBARAN_EN_REFERENCIA }
            });
            Assert.AreEqual(221012, ReglaMismaOrdenProveedor.Envio(fila, refs).Pedido);
            Assert.IsNull(ReglaMismaOrdenProveedor.Envio(fila, new List<string>()), "sin referencias");
            fila.Descartado = true;
            Assert.IsNull(ReglaMismaOrdenProveedor.Envio(fila, refs));
        }

        #endregion

        #region De punta a punta: el caso real

        [TestInitialize]
        public void Inicializar()
        {
            repositorio = new RepositorioCorreosSeguimientoEnMemoria();
            Pedido(221041, new DateTime(2026, 12, 1, 16, 0, 0), ("45655", 1));
            Pedido(221029, new DateTime(2026, 11, 30, 9, 0, 0), ("45654", 2));
            Pedido(221012, new DateTime(2026, 11, 27, 9, 0, 0), ("32831", 2), ("40695", 1));
            Pedido(220980, new DateTime(2026, 11, 20, 9, 0, 0), ("33253", 3));
            Pedido(220181, new DateTime(2026, 10, 15, 9, 0, 0), ("45182", 6));
            repositorio.Referencias.Add(new ReferenciaProductoProveedor { Proveedor = PROVEEDOR, ReferenciaProveedor = "F806.N", Producto = "32831" });
            repositorio.Referencias.Add(new ReferenciaProductoProveedor { Proveedor = PROVEEDOR, ReferenciaProveedor = "WKB001", Producto = "40695" });
            repositorio.RemitentesPaquete.Add(new RemitentePaqueteRecordado
            {
                Id = 1, RemitentePaquete = ExtractorRemitentePaquete.Normalizar("WEELKO BARCELONA SL"), Empresa = "1", Proveedor = PROVEEDOR
            });
            errores = new List<Exception>();
        }

        private void Pedido(int numero, DateTime enviado, params (string Producto, int Cantidad)[] lineas)
        {
            repositorio.AnadirPedido(numero, PROVEEDOR, "WEELKO BARCELONA, S.L.", enviado, lineas.Select(_ => (DateTime?)ANTES).ToArray());
            repositorio.Pedidos.Last().Web = "www.weelko.com";
            repositorio.Lineas[numero] = lineas.Select((l, i) => new LineaCompraCorreo
            {
                NumeroOrden = i + 1, Producto = l.Producto, Estado = 1, Enviado = true, Cantidad = l.Cantidad, FechaRecepcion = ANTES, Proveedor = PROVEEDOR
            }).ToList();
        }

        private static CorreoCompras CorreoAviso(DateTime recibido, string albaran, string cuerpo) => new CorreoCompras
        {
            Id = "g" + siguiente, MensajeId = "<orden" + siguiente++ + "@weelko.test>", Recibido = recibido, RemitenteDireccion = "noreply@weelko.com",
            Asunto = "Albarán " + albaran, Cuerpo = cuerpo
        };

        private static CorreoCompras CorreoTxt(DateTime recibido, string expedicion, string referencia) => new CorreoCompras
        {
            Id = "g" + siguiente, MensajeId = "<orden" + siguiente++ + "@txt.test>", Recibido = recibido, RemitenteDireccion = "info@txt.es",
            Asunto = "Grupo TXT - Expedición " + expedicion, Cuerpo = Txt(expedicion, referencia)
        };

        private ServicioAplicacionCorreosCompras Aplicacion() => new ServicioAplicacionCorreosCompras(repositorio, () => true, A.Fake<IAvisadorCorreosPorAsignar>(),
            (empresa, productos, descripcion, causas) => { }, () => ahora, errores.Add, _ => false, () => new TimeSpan(11, 0, 0));

        private ServicioCorreosSeguimientoCompras Servicio(ILectorBuzonCompras lector) =>
            new ServicioCorreosSeguimientoCompras(lector, repositorio, errores.Add, horaCorte: () => new TimeSpan(11, 0, 0), esFestivo: _ => false,
                aplicacion: Aplicacion(), diasPedidoDePendientes: () => 30);

        private async Task Pasada(DateTime momento, params CorreoCompras[] correos)
        {
            ahora = momento;
            ILectorBuzonCompras lector = A.Fake<ILectorBuzonCompras>();
            A.CallTo(() => lector.Buzon).Returns("buzon@ejemplo.test");
            A.CallTo(() => lector.LeerNuevos(A<string>._, A<DateTime>._)).Returns(new LecturaBuzonCompras { Correos = correos.ToList() });
            _ = await Servicio(lector).Pasada(momento);
        }

        private CorreoSeguimientoFila FilaTxt(string expedicion) => repositorio.Correos.Single(c => c.Agencia == "TXT" && c.AvisoProveedor != true && c.Asunto.EndsWith(expedicion));

        private static CandidatoPedidoCompra Unico(CorreoSeguimientoFila fila) => AsignadorPedidosCompra.Deserializar(fila.PedidosCandidatos).Single();

        [TestMethod]
        public async Task CasoReal_LosCuatroCorreosEnOrden_ElCuartoAcabaEnEl221012()
        {
            await Pasada(AVISO_1.AddMinutes(5), CorreoAviso(AVISO_1, "AM/OUT/09117", WEELKO_SALIDA_1));
            await Pasada(TXT_1.AddMinutes(5), CorreoTxt(TXT_1, "300-8519123", "SO254374AMOUT09117"));
            await Pasada(AVISO_2.AddMinutes(5), CorreoAviso(AVISO_2, "WK/OUT/79398", WEELKO_SALIDA_2));
            await Pasada(TXT_2.AddMinutes(5), CorreoTxt(TXT_2, "300-8519168", "SO254374WKOUT79398"));

            Assert.AreEqual(221012, FilaTxt("300-8519123").PedidoAplicado);
            CorreoSeguimientoFila cuarto = FilaTxt("300-8519168");
            Assert.AreEqual(221012, Unico(cuarto).Pedido, "antes: cinco candidatos y a mano");
            Assert.AreEqual(AsignadorPedidosCompra.MOTIVO_ALBARAN_EN_REFERENCIA, Unico(cuarto).Motivo, "con el aviso WK/OUT/79398, decide la hermana (y esta no la contradice)");
            Assert.AreEqual(221012, cuarto.PedidoAplicado);
            Assert.AreEqual(0, errores.Count, string.Join(" | ", errores.Select(e => e.Message)));
        }

        [TestMethod]
        public async Task CasoReal_SinElAvisoWkOut_SoloLaOrdenDelProveedorLoResuelve()
        {
            await Pasada(AVISO_1.AddMinutes(5), CorreoAviso(AVISO_1, "AM/OUT/09117", WEELKO_SALIDA_1));
            await Pasada(TXT_1.AddMinutes(5), CorreoTxt(TXT_1, "300-8519123", "SO254374AMOUT09117"));
            await Pasada(TXT_2.AddMinutes(5), CorreoTxt(TXT_2, "300-8519168", "SO254374WKOUT79398"));

            CorreoSeguimientoFila cuarto = FilaTxt("300-8519168");
            CandidatoPedidoCompra candidato = Unico(cuarto);
            Assert.AreEqual(221012, candidato.Pedido);
            Assert.AreEqual(AsignadorPedidosCompra.MOTIVO_MISMA_ORDEN_PROVEEDOR, candidato.Motivo);
            Assert.AreEqual("La referencia SO254374WKOUT79398 lleva la misma orden del proveedor, SO254374, que el envío 300-8519123 del 01/12, que es del pedido 221012.",
                candidato.Explicacion);
            Assert.AreEqual(221012, cuarto.PedidoAplicado, "criterio fuerte: el job lo aplica");
            Assert.AreEqual(0, errores.Count, string.Join(" | ", errores.Select(e => e.Message)));
        }

        [TestMethod]
        public async Task SinNingunAviso_ElPrimeroAsignadoAMano_ElSegundoPorElPrefijo()
        {
            await Pasada(TXT_1.AddMinutes(5), CorreoTxt(TXT_1, "300-8519123", "SO254374AMOUT09117"));
            CorreoSeguimientoFila primero = FilaTxt("300-8519123");
            Assert.IsNull(primero.PedidoAplicado, "como el 01/12: por asignar");
            primero.EmpresaAplicada = "1"; // Compras lo asigna a mano
            primero.PedidoAplicado = 221012;
            primero.AplicadoPor = "Carlos";

            await Pasada(TXT_2.AddMinutes(5), CorreoTxt(TXT_2, "300-8519168", "SO254374WKOUT79398"));

            CorreoSeguimientoFila segundo = FilaTxt("300-8519168");
            Assert.AreEqual(AsignadorPedidosCompra.MOTIVO_MISMA_ORDEN_PROVEEDOR, Unico(segundo).Motivo);
            Assert.AreEqual(221012, segundo.PedidoAplicado);
        }

        [TestMethod]
        public async Task OtraOrden_NoSeToca()
        {
            await Pasada(AVISO_1.AddMinutes(5), CorreoAviso(AVISO_1, "AM/OUT/09117", WEELKO_SALIDA_1));
            await Pasada(TXT_1.AddMinutes(5), CorreoTxt(TXT_1, "300-8519123", "SO254374AMOUT09117"));
            await Pasada(TXT_2.AddMinutes(5), CorreoTxt(TXT_2, "300-8519168", "SO254380WKOUT79398"));

            CorreoSeguimientoFila cuarto = FilaTxt("300-8519168");
            Assert.AreEqual(5, AsignadorPedidosCompra.Deserializar(cuarto.PedidosCandidatos).Count, "lo existente no cambia: cinco candidatos");
            Assert.IsNull(cuarto.PedidoAplicado);
        }

        [TestMethod]
        public async Task AlReves_ElSegundoAntesQueElPrimero_ElJobLoEnlazaAlAsignarseElPrimero()
        {
            // El segundo envío llega primero y se queda por asignar; luego llegan el aviso AM/OUT y su envío, que se aplica por el albarán
            await Pasada(TXT_1.AddMinutes(1), CorreoTxt(TXT_1, "300-8519168", "SO254374WKOUT79398"));
            Assert.IsNull(FilaTxt("300-8519168").PedidoAplicado);

            await Pasada(TXT_1.AddMinutes(10), CorreoAviso(AVISO_1, "AM/OUT/09117", WEELKO_SALIDA_1), CorreoTxt(TXT_1.AddMinutes(5), "300-8519123", "SO254374AMOUT09117"));

            Assert.AreEqual(221012, FilaTxt("300-8519123").PedidoAplicado);
            Assert.AreEqual(AsignadorPedidosCompra.MOTIVO_MISMA_ORDEN_PROVEEDOR, Unico(FilaTxt("300-8519168")).Motivo);
            Assert.AreEqual(221012, FilaTxt("300-8519168").PedidoAplicado);
            Assert.AreEqual(0, errores.Count, string.Join(" | ", errores.Select(e => e.Message)));
        }

        #endregion

        #region Carlos 02/12/26: asignar a mano relanza las reglas sobre los envíos que esperaban

        private async Task<(CorreoSeguimientoFila Primero, CorreoSeguimientoFila Segundo)> LosDosPorAsignar()
        {
            await Pasada(TXT_1.AddMinutes(5), CorreoTxt(TXT_1, "300-8519123", "SO254374AMOUT09117"));
            await Pasada(TXT_2.AddMinutes(5), CorreoTxt(TXT_2, "300-8519168", "SO254374WKOUT79398"));
            CorreoSeguimientoFila primero = FilaTxt("300-8519123");
            CorreoSeguimientoFila segundo = FilaTxt("300-8519168");
            Assert.IsNull(primero.PedidoAplicado, "como el 02/12: por asignar");
            Assert.IsNull(segundo.PedidoAplicado, "como el 02/12: el segundo también se quedó por asignar");
            Assert.IsTrue(AsignadorPedidosCompra.Deserializar(segundo.PedidosCandidatos).Count > 1);
            return (primero, segundo);
        }

        [TestMethod]
        public async Task CasoReal_AsignarElPrimeroAMano_EnlazaYAplicaElSegundo()
        {
            (CorreoSeguimientoFila primero, CorreoSeguimientoFila segundo) = await LosDosPorAsignar();

            ResultadoOperacionCorreoCompra r = await Aplicacion().Asignar(primero.Id, new PeticionAsignarCorreoCompraDTO { Empresa = "1", Pedido = 221012 }, false, "Carlos");

            Assert.AreEqual(CodigoOperacionCorreoCompra.Ok, r.Codigo, r.Mensaje);
            Assert.AreEqual(221012, primero.PedidoAplicado);
            Assert.AreEqual(221012, segundo.PedidoAplicado, "el segundo envío, con la misma orden del proveedor, ya no espera a Reanalizar");
            EnvioEnlazadoTrasAsignarDTO enlazado = r.Respuesta.OtrosEnviosEnlazados.Single();
            Assert.AreEqual(segundo.Id, enlazado.CorreoId);
            Assert.AreEqual(221012, enlazado.Pedido);
            Assert.AreEqual(AsignadorPedidosCompra.MOTIVO_MISMA_ORDEN_PROVEEDOR, enlazado.Motivo);
            StringAssert.Contains(enlazado.Explicacion, "misma orden del proveedor, SO254374");
            Assert.IsTrue(enlazado.Aplicado);
            StringAssert.Contains(r.Mensaje, "Además, el envío 300-8519168 (lleva la misma orden del proveedor) queda con el pedido 221012 y con su fecha puesta.");
            Assert.AreEqual(0, errores.Count, string.Join(" | ", errores.Select(e => e.Message)));
        }

        [TestMethod]
        public async Task AsignarAMano_ConElInterruptorApagado_EnlazaSinAplicar()
        {
            (CorreoSeguimientoFila primero, CorreoSeguimientoFila segundo) = await LosDosPorAsignar();
            var apagado = new ServicioAplicacionCorreosCompras(repositorio, () => false, A.Fake<IAvisadorCorreosPorAsignar>(),
                (empresa, productos, descripcion, causas) => { }, () => ahora, errores.Add, _ => false, () => new TimeSpan(11, 0, 0));

            ResultadoOperacionCorreoCompra r = await apagado.Asignar(primero.Id, new PeticionAsignarCorreoCompraDTO { Empresa = "1", Pedido = 221012 }, false, "Carlos");

            Assert.AreEqual(CodigoOperacionCorreoCompra.Ok, r.Codigo, "la asignación a mano funciona con el interruptor apagado");
            Assert.AreEqual(221012, primero.PedidoAplicado);
            Assert.IsNull(segundo.PedidoAplicado, "el interruptor del job manda sobre lo que se relanza");
            Assert.AreEqual(221012, Unico(segundo).Pedido);
            Assert.IsFalse(r.Respuesta.OtrosEnviosEnlazados.Single().Aplicado);
            StringAssert.Contains(r.Mensaje, "queda con el pedido 221012, sin aplicar.");
        }

        [TestMethod]
        public async Task AsignarAMano_SiFallaElRelanzamiento_LaAsignacionSeHaceIgual()
        {
            (CorreoSeguimientoFila primero, _) = await LosDosPorAsignar();
            ServicioAplicacionCorreosCompras aplicacion = Aplicacion();
            aplicacion.CrearNucleo = _ => throw new InvalidOperationException("caído");

            ResultadoOperacionCorreoCompra r = await aplicacion.Asignar(primero.Id, new PeticionAsignarCorreoCompraDTO { Empresa = "1", Pedido = 221012 }, false, "Carlos");

            Assert.AreEqual(CodigoOperacionCorreoCompra.Ok, r.Codigo);
            Assert.AreEqual(221012, primero.PedidoAplicado);
            Assert.AreEqual(0, r.Respuesta.OtrosEnviosEnlazados.Count);
            Assert.IsTrue(errores.Any(e => e.Message.Contains("no se han podido relanzar")));
        }

        [TestMethod]
        public async Task AsignarAMano_OtraOrden_NoEnlazaNada()
        {
            await Pasada(TXT_1.AddMinutes(5), CorreoTxt(TXT_1, "300-8519123", "SO254374AMOUT09117"));
            await Pasada(TXT_2.AddMinutes(5), CorreoTxt(TXT_2, "300-8519168", "SO254380WKOUT79398"));
            CorreoSeguimientoFila primero = FilaTxt("300-8519123");

            ResultadoOperacionCorreoCompra r = await Aplicacion().Asignar(primero.Id, new PeticionAsignarCorreoCompraDTO { Empresa = "1", Pedido = 221012 }, false, "Carlos");

            Assert.AreEqual(CodigoOperacionCorreoCompra.Ok, r.Codigo);
            Assert.AreEqual(0, r.Respuesta.OtrosEnviosEnlazados.Count);
            Assert.IsNull(FilaTxt("300-8519168").PedidoAplicado);
            Assert.IsFalse(r.Mensaje.Contains("Además"));
        }

        [TestMethod]
        public void Relanzar_NoAlReasignarAOtroPedidoNiConElPedidoYaRecibido()
        {
            Assert.IsTrue(ReglaRelanzarTrasAsignar.Relanzar(new RespuestaAsignacionCorreoCompraDTO { Pedido = 221012 }));
            Assert.IsTrue(ReglaRelanzarTrasAsignar.Relanzar(new RespuestaAsignacionCorreoCompraDTO { Pedido = 221012, YaEstabaAplicado = true }),
                "ya aplicado al mismo: se relanza (idempotente)");
            Assert.IsFalse(ReglaRelanzarTrasAsignar.Relanzar(new RespuestaAsignacionCorreoCompraDTO { Pedido = 221012, PedidoAnterior = 220980 }),
                "reasignado a otro pedido");
            Assert.IsFalse(ReglaRelanzarTrasAsignar.Relanzar(new RespuestaAsignacionCorreoCompraDTO { Pedido = 221012, YaRecibido = true }));
            Assert.IsFalse(ReglaRelanzarTrasAsignar.Relanzar(null));
        }

        [TestMethod]
        public async Task Reasignar_AOtroPedido_NoRelanzaYLoDice()
        {
            (CorreoSeguimientoFila primero, CorreoSeguimientoFila segundo) = await LosDosPorAsignar();
            primero.EmpresaAplicada = "1"; // estaba aplicado (mal) al 220980
            primero.PedidoAplicado = 220980;
            primero.AplicadoPor = "Carlos";

            ResultadoOperacionCorreoCompra r = await Aplicacion().Asignar(primero.Id, new PeticionAsignarCorreoCompraDTO { Empresa = "1", Pedido = 221012 }, true, "Carlos");

            Assert.AreEqual(CodigoOperacionCorreoCompra.Ok, r.Codigo, r.Mensaje);
            Assert.AreEqual(220980, r.Respuesta.PedidoAnterior);
            Assert.AreEqual(0, r.Respuesta.OtrosEnviosEnlazados.Count);
            Assert.IsNull(segundo.PedidoAplicado);
            StringAssert.Contains(r.Mensaje, "Al cambiar de pedido no se relanzan las reglas");
        }

        #endregion
    }
}
