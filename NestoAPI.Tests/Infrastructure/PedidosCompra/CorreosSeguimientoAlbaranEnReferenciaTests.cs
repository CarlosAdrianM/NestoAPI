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
    /// 02/12/26 (Carlos, caso real del 01/12/26): «La referencia que da la agencia contiene el albarán de un aviso de salida ya recogido → es el
    /// mismo pedido.» El aviso de Weelko «Albarán AM/OUT/09117» (13:07) quedó enlazado al 221012 por sus líneas; el correo de TXT «Expedición
    /// 300-8519123» (14:44) con «Referencia: SO254374AMOUT09117» se quedó con cuatro pedidos de Weelko (221029 sugerido, 221012, 220980, 220181)
    /// y hubo que asignarlo a mano.
    /// </summary>
    [TestClass]
    public class CorreosSeguimientoAlbaranEnReferenciaTests
    {
        private const string PROVEEDOR = "413";

        private const string WEELKO_SALIDA = "Hola NUEVA VISION, SA ¡Su pedido está preparado y ha salido de nuestro almacén! Podrá seguir el estado de la entrega a través "
            + "del siguiente enlace: Tracking Le informamos que en su espacio personal de la B2B ya puede consultar y descargar su factura electrónica. "
            + "Dirección de entrega Fecha de la compra Número de pedido Referencia cliente NUEVA VISION, SA 28/11/2026 10:12:41 "
            + "AM/OUT/09117 29711 El pedido será enviado por: TXT 2026.V2 Resumen del pedido: Producto Cantidad [F806.N] UTECH HIGH FREQUENCY 2,00 "
            + "[WKB001] HIGHTECH AIR - PRESSOTHERAPY MACHINE 1,00 TXT 2026.V2: Servicio de transporte 1,00 ¡Quedamos a su disposición! Hasta pronto. "
            + "WEELKO BARCELONA, S.L.";

        private const string TXT_EXPEDICION = "Grupo TXT le efectuará en breve la entrega de la expedición 300-8519123 Enviado por: Nombre: WEELKO BARCELONA SL "
            + "Dirección: P.I. LA VALLDAN CAMI DE LA GARRETA 92 Referencia: SO254374AMOUT09117 Destinatario: Nombre: NUEVA VISION, SA Dirección: Rio Tietar, 11 nave 22 "
            + "Población: Algete Para más información, no dude en contactar con nosotros al 902 02 06 16. También puede ver los datos de la expedición en el enlace: "
            + "https://Tracking.txt.es?TOKEN=ngclgmbfhfhhjhhhhhhhlkfhjmcfh Por favor no conteste a este mensaje, se ha generado de forma automática";

        private static readonly DateTime AVISO = new DateTime(2026, 12, 1, 13, 7, 0);
        private static readonly DateTime AGENCIA = new DateTime(2026, 12, 1, 14, 44, 0);
        private static readonly DateTime AHORA = new DateTime(2026, 12, 1, 15, 0, 0);
        private static readonly DateTime ANTES = new DateTime(2026, 12, 10);
        private static int siguiente = 1;

        private RepositorioCorreosSeguimientoEnMemoria repositorio;
        private List<Exception> errores;

        #region El albarán del aviso (nivel 1)

        [TestMethod]
        public void Weelko_Albaran_DelAsuntoYDelTexto()
        {
            var weelko = new FormatoAvisoSalidaWeelko();
            Assert.AreEqual("AM/OUT/09117", weelko.Albaran("Albarán AM/OUT/09117"));
            Assert.AreEqual("WK/OUT/78316", weelko.Albaran("Albarán wk / OUT / 78316"), "sin espacios y en mayúsculas");
            Assert.IsNull(weelko.Albaran("Pedido SO253360"));
            Assert.IsNull(new FormatoAvisoSalidaDduueett().Albaran("Albarán AM/OUT/09117"), "por defecto, ninguno");
            Assert.AreEqual("AM/OUT/09117", FormatosAvisoSalida.Albaran("Albarán AM/OUT/09117\n" + WEELKO_SALIDA));
            Assert.IsNull(FormatosAvisoSalida.Albaran(null));
        }

        #endregion

        #region LA REGLA (pura)

        private static AvisoConAlbaran Aviso(string albaran = "AM/OUT/09117", int pedido = 221012, string proveedor = PROVEEDOR, DateTime? recibido = null) =>
            new AvisoConAlbaran
            {
                MensajeId = "<aviso" + pedido + albaran + "@weelko>", Recibido = recibido ?? AVISO, Albaran = albaran,
                AlbaranNormalizado = ReglaReferenciaContieneAlbaran.Normalizar(albaran), Empresa = "1", Pedido = pedido, Proveedor = proveedor
            };

        private static List<PedidoCompraEnAire> EnAire(params int[] pedidos) =>
            (pedidos.Any() ? pedidos : new[] { 221029, 221012, 220980, 220181 })
                .Select(p => new PedidoCompraEnAire { Empresa = "1", Pedido = p, Proveedor = PROVEEDOR }).ToList();

        private static readonly List<string> REFERENCIAS = new List<string> { "SO254374AMOUT09117", "SO254374", "AMOUT09117" };

        [TestMethod]
        public void Normalizar_SoloLetrasYCifrasEnMayusculas()
        {
            Assert.AreEqual("AMOUT09117", ReglaReferenciaContieneAlbaran.Normalizar("am/OUT/09117"));
            Assert.AreEqual("ALBARAN0912345", ReglaReferenciaContieneAlbaran.Normalizar("Albarán 09-12 345"), "sin tildes, espacios ni guiones");
            Assert.AreEqual(string.Empty, ReglaReferenciaContieneAlbaran.Normalizar(null));
            Assert.IsTrue(ReglaReferenciaContieneAlbaran.Contiene("SO254374AMOUT09117", "AM/OUT/09117"));
            Assert.IsFalse(ReglaReferenciaContieneAlbaran.Contiene("SO254374AMOUT09118", "AM/OUT/09117"));
        }

        [TestMethod]
        public void Regla_LaReferenciaContieneElAlbaran_EsElPedidoDelAviso()
        {
            ResultadoAlbaranEnReferencia r = ReglaReferenciaContieneAlbaran.Decidir(REFERENCIAS, PROVEEDOR, AGENCIA, "<txt@txt.es>", new[] { Aviso() }, EnAire());

            Assert.IsNotNull(r);
            Assert.AreEqual(221012, r.Candidato.Pedido);
            Assert.AreEqual(AsignadorPedidosCompra.MOTIVO_ALBARAN_EN_REFERENCIA, r.Candidato.Motivo);
            Assert.AreEqual("SO254374AMOUT09117", r.Referencia, "la referencia entera, no el trozo");
            Assert.AreEqual("La referencia SO254374AMOUT09117 contiene el albarán AM/OUT/09117 del aviso de salida del 01/12: es del pedido 221012.", r.Explicacion);
            Assert.AreEqual(r.Explicacion, r.Candidato.Explicacion);
        }

        [TestMethod]
        public void Regla_AlbaranCorto_NoCasaConCualquierCosa()
        {
            Assert.IsFalse(ReglaReferenciaContieneAlbaran.AlbaranValido("1234"), "4 cifras, pero menos de 6 caracteres");
            Assert.IsFalse(ReglaReferenciaContieneAlbaran.AlbaranValido("AMOUT123"), "8 caracteres, pero solo 3 cifras");
            Assert.IsFalse(ReglaReferenciaContieneAlbaran.AlbaranValido("ABCDEFGH"));
            Assert.IsTrue(ReglaReferenciaContieneAlbaran.AlbaranValido("AB1234"));
            Assert.IsNull(ReglaReferenciaContieneAlbaran.Decidir(new[] { "SO254374AMOUT12345" }, PROVEEDOR, AGENCIA, null, new[] { Aviso("1234") }, EnAire()));
            Assert.IsNull(ReglaReferenciaContieneAlbaran.Decidir(new[] { "SO254374AMOUT123" }, PROVEEDOR, AGENCIA, null, new[] { Aviso("AM/OUT/123") }, EnAire()));
        }

        [TestMethod]
        public void Regla_AvisoDeOtroProveedor_NoDecide()
        {
            Assert.IsNull(ReglaReferenciaContieneAlbaran.Decidir(REFERENCIAS, "999", AGENCIA, null, new[] { Aviso() }, EnAire()));
            Assert.IsNull(ReglaReferenciaContieneAlbaran.Decidir(REFERENCIAS, null, AGENCIA, null, new[] { Aviso() }, EnAire()), "sin proveedor propuesto, nada");
        }

        [TestMethod]
        public void Regla_AvisoAntiguo_NoDecide_YUnoUnPocoPosteriorSi()
        {
            Assert.IsNotNull(ReglaReferenciaContieneAlbaran.Decidir(REFERENCIAS, PROVEEDOR, AGENCIA, null,
                new[] { Aviso(recibido: AGENCIA.AddDays(-ReglaReferenciaContieneAlbaran.DIAS_AVISO_ANTES)) }, EnAire()), "15 días antes, aún vale");
            Assert.IsNull(ReglaReferenciaContieneAlbaran.Decidir(REFERENCIAS, PROVEEDOR, AGENCIA, null,
                new[] { Aviso(recibido: AGENCIA.AddDays(-ReglaReferenciaContieneAlbaran.DIAS_AVISO_ANTES - 1)) }, EnAire()), "16 días antes, no");
            Assert.IsNotNull(ReglaReferenciaContieneAlbaran.Decidir(REFERENCIAS, PROVEEDOR, AGENCIA, null, new[] { Aviso(recibido: AGENCIA.AddDays(2)) }, EnAire()),
                "el aviso que llega después del correo de la agencia también vale (se vuelve a mirar)");
            Assert.IsNull(ReglaReferenciaContieneAlbaran.Decidir(REFERENCIAS, PROVEEDOR, AGENCIA, null,
                new[] { Aviso(recibido: AGENCIA.AddDays(ReglaReferenciaContieneAlbaran.DIAS_AVISO_DESPUES + 1)) }, EnAire()));
        }

        [TestMethod]
        public void Regla_VariosAvisosDePedidosDistintos_NoDecide_YDelMismoPedidoSi()
        {
            Assert.IsNull(ReglaReferenciaContieneAlbaran.Decidir(new[] { "SO254374AMOUT09117" }, PROVEEDOR, AGENCIA, null,
                new[] { Aviso(), Aviso("OUT/09117", 220980) }, EnAire()), "dos avisos de pedidos distintos casan: no se elige a ciegas");
            ResultadoAlbaranEnReferencia r = ReglaReferenciaContieneAlbaran.Decidir(new[] { "SO254374AMOUT09117" }, PROVEEDOR, AGENCIA, null,
                new[] { Aviso(recibido: AVISO.AddDays(-1)), Aviso() }, EnAire());
            Assert.AreEqual(221012, r.Candidato.Pedido);
            Assert.AreEqual(AVISO, r.Aviso.Recibido, "el aviso más reciente para la explicación");
        }

        [TestMethod]
        public void Regla_PedidoDelAvisoYaNoEstaEnElAire_NoDecide()
        {
            Assert.IsNull(ReglaReferenciaContieneAlbaran.Decidir(REFERENCIAS, PROVEEDOR, AGENCIA, null, new[] { Aviso() }, EnAire(221029, 220980)));
            Assert.IsNull(ReglaReferenciaContieneAlbaran.Decidir(REFERENCIAS, PROVEEDOR, AGENCIA, "<a>", new[] { new AvisoConAlbaran
            {
                MensajeId = "<a>", Recibido = AVISO, Albaran = "AM/OUT/09117", AlbaranNormalizado = "AMOUT09117", Empresa = "1", Pedido = 221012, Proveedor = PROVEEDOR
            } }, EnAire()), "el propio correo no es su aviso");
        }

        private static AsignacionPedidoCompra CuatroDeWeelko(string motivo = AsignadorPedidosCompra.MOTIVO_REMITENTE_PAQUETE) => new AsignacionPedidoCompra
        {
            ProveedorPropuesto = PROVEEDOR,
            Candidatos = new[] { 221029, 221012, 220980, 220181 }
                .Select(p => new CandidatoPedidoCompra { Empresa = "1", Pedido = p, Proveedor = PROVEEDOR, Motivo = motivo }).ToList()
        };

        [TestMethod]
        public void Completar_DeCuatroCandidatosAUno()
        {
            AsignacionPedidoCompra a = ReglaReferenciaContieneAlbaran.Completar(CuatroDeWeelko(), REFERENCIAS, AGENCIA, null, new[] { Aviso() }, EnAire());

            CandidatoPedidoCompra unico = a.Candidatos.Single();
            Assert.AreEqual(221012, unico.Pedido);
            Assert.AreEqual(PROVEEDOR, a.ProveedorPropuesto);
            Assert.AreEqual(221012, ReglaAsignacionInequivoca.Pedido(false, a.Candidatos).Pedido, "inequívoco, como cualquier criterio fuerte");
        }

        [TestMethod]
        public void Completar_NuestroNumeroManda_YLaConfirmacionQueApuntaAOtroPedidoTambien()
        {
            AsignacionPedidoCompra porNumero = CuatroDeWeelko(AsignadorPedidosCompra.MOTIVO_NUMERO);
            Assert.AreSame(porNumero, ReglaReferenciaContieneAlbaran.Completar(porNumero, REFERENCIAS, AGENCIA, null, new[] { Aviso() }, EnAire()));

            var porConfirmacion = new AsignacionPedidoCompra
            {
                ProveedorPropuesto = PROVEEDOR,
                Candidatos = new List<CandidatoPedidoCompra> { new CandidatoPedidoCompra { Empresa = "1", Pedido = 220980, Proveedor = PROVEEDOR, Motivo = AsignadorPedidosCompra.MOTIVO_PEDIDO_PROVEEDOR } }
            };
            Assert.AreSame(porConfirmacion, ReglaReferenciaContieneAlbaran.Completar(porConfirmacion, REFERENCIAS, AGENCIA, null, new[] { Aviso() }, EnAire()),
                "dos referencias que dicen cosas distintas: no se elige");

            var sinProveedor = new AsignacionPedidoCompra();
            Assert.AreSame(sinProveedor, ReglaReferenciaContieneAlbaran.Completar(sinProveedor, REFERENCIAS, AGENCIA, null, new[] { Aviso() }, EnAire()));
        }

        private static CorreoSeguimientoFila FilaAviso(string candidatos, int? aplicado = null) => new CorreoSeguimientoFila
        {
            MensajeId = "<aviso@weelko>", Recibido = AVISO, Asunto = "Albarán AM/OUT/09117", Extracto = "¡Su pedido está preparado y ha salido de nuestro almacén!",
            AvisoProveedor = true, ProveedorPropuesto = PROVEEDOR, PedidosCandidatos = candidatos, EmpresaAplicada = aplicado.HasValue ? "1" : null, PedidoAplicado = aplicado
        };

        private static string Candidatos(string motivo, params int[] pedidos) => AsignadorPedidosCompra.Serializar(pedidos
            .Select(p => new CandidatoPedidoCompra { Empresa = "1", Pedido = p, Proveedor = PROVEEDOR, Motivo = motivo }).ToList());

        [TestMethod]
        public void Aviso_SoloConAlbaranYPedidoSeguro()
        {
            AvisoConAlbaran porLineas = ReglaReferenciaContieneAlbaran.Aviso(FilaAviso(Candidatos(AsignadorPedidosCompra.MOTIVO_LINEAS_AVISO, 221012)));
            Assert.AreEqual(221012, porLineas.Pedido);
            Assert.AreEqual("AM/OUT/09117", porLineas.Albaran);
            Assert.AreEqual("AMOUT09117", porLineas.AlbaranNormalizado);
            Assert.AreEqual(220980, ReglaReferenciaContieneAlbaran.Aviso(FilaAviso(Candidatos(AsignadorPedidosCompra.MOTIVO_DOMINIO, 221012, 220980), 220980)).Pedido,
                "aplicado (por quien sea): su pedido");
            Assert.IsNull(ReglaReferenciaContieneAlbaran.Aviso(FilaAviso(Candidatos(AsignadorPedidosCompra.MOTIVO_DOMINIO, 221012, 220980))), "varios candidatos");
            Assert.IsNull(ReglaReferenciaContieneAlbaran.Aviso(FilaAviso(Candidatos(AsignadorPedidosCompra.MOTIVO_CONTROL_PENDIENTES, 221012))),
                "uno solo, pero por un criterio débil");
            CorreoSeguimientoFila descartado = FilaAviso(Candidatos(AsignadorPedidosCompra.MOTIVO_LINEAS_AVISO, 221012));
            descartado.Descartado = true;
            Assert.IsNull(ReglaReferenciaContieneAlbaran.Aviso(descartado));
            CorreoSeguimientoFila sinAlbaran = FilaAviso(Candidatos(AsignadorPedidosCompra.MOTIVO_LINEAS_AVISO, 221012));
            sinAlbaran.Asunto = "Su pedido";
            Assert.IsNull(ReglaReferenciaContieneAlbaran.Aviso(sinAlbaran));
        }

        [TestMethod]
        public void ReferenciasDeFila_SeReleenDelExtractoConLaClaseDeLaAgencia()
        {
            var fila = new CorreoSeguimientoFila
            {
                MensajeId = "<txt>", Recibido = AGENCIA, RemitenteDireccion = "info@txt.es", Asunto = "Grupo TXT - Expedición 300-8519123", Agencia = "TXT",
                Extracto = TXT_EXPEDICION
            };
            CollectionAssert.Contains(ReglaReferenciaContieneAlbaran.ReferenciasDeFila(fila), "SO254374AMOUT09117");
            fila.RemitenteDireccion = "otro@ejemplo.test";
            Assert.AreEqual(0, ReglaReferenciaContieneAlbaran.ReferenciasDeFila(fila).Count, "si no es un correo de la propia agencia, nada");
        }

        #endregion

        #region De punta a punta (job y reanálisis)

        [TestInitialize]
        public void Inicializar()
        {
            repositorio = new RepositorioCorreosSeguimientoEnMemoria();
            Pedido(221029, new DateTime(2026, 11, 30, 9, 0, 0), ("45654", 2));
            Pedido(221012, new DateTime(2026, 11, 27, 9, 0, 0), ("32831", 2), ("40695", 1));
            Pedido(220980, new DateTime(2026, 11, 20, 9, 0, 0), ("33253", 3));
            Pedido(220181, new DateTime(2026, 10, 15, 9, 0, 0), ("45182", 6));
            repositorio.Referencias.Add(new ReferenciaProductoProveedor { Proveedor = PROVEEDOR, ReferenciaProveedor = "F806.N", Producto = "32831" });
            repositorio.Referencias.Add(new ReferenciaProductoProveedor { Proveedor = PROVEEDOR, ReferenciaProveedor = "WKB001", Producto = "40695" });
            // Como en el caso real: el remitente del paquete de TXT, en la memoria (motivo RemitentePaquete)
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

        private static CorreoCompras CorreoAviso() => new CorreoCompras
        {
            Id = "g" + siguiente, MensajeId = "<albaran" + siguiente++ + "@weelko.test>", Recibido = AVISO, RemitenteDireccion = "noreply@weelko.com",
            Asunto = "Albarán AM/OUT/09117", Cuerpo = WEELKO_SALIDA
        };

        private static CorreoCompras CorreoTxt(string cuerpo = TXT_EXPEDICION) => new CorreoCompras
        {
            Id = "g" + siguiente, MensajeId = "<albaran" + siguiente++ + "@txt.test>", Recibido = AGENCIA, RemitenteDireccion = "info@txt.es",
            Asunto = "Grupo TXT - Expedición 300-8519123", Cuerpo = cuerpo
        };

        private ServicioAplicacionCorreosCompras Aplicacion() => new ServicioAplicacionCorreosCompras(repositorio, () => true, A.Fake<IAvisadorCorreosPorAsignar>(),
            (empresa, productos, descripcion, causas) => { }, () => AHORA, errores.Add, _ => false, () => new TimeSpan(11, 0, 0));

        private ServicioCorreosSeguimientoCompras Servicio(ILectorBuzonCompras lector, bool aplicar = true) =>
            new ServicioCorreosSeguimientoCompras(lector, repositorio, errores.Add, horaCorte: () => new TimeSpan(11, 0, 0), esFestivo: _ => false,
                aplicacion: aplicar ? Aplicacion() : null, diasPedidoDePendientes: () => 30);

        private async Task Pasada(bool aplicar, params CorreoCompras[] correos)
        {
            ILectorBuzonCompras lector = A.Fake<ILectorBuzonCompras>();
            A.CallTo(() => lector.Buzon).Returns("buzon@ejemplo.test");
            A.CallTo(() => lector.LeerNuevos(A<string>._, A<DateTime>._)).Returns(new LecturaBuzonCompras { Correos = correos.ToList() });
            _ = await Servicio(lector, aplicar).Pasada(AHORA);
        }

        private CorreoSeguimientoFila FilaTxt() => repositorio.Correos.Single(c => c.Agencia == "TXT" && c.AvisoProveedor != true);
        private CorreoSeguimientoFila FilaAvisoGuardada() => repositorio.Correos.Single(c => c.AvisoProveedor == true);

        [TestMethod]
        public async Task CasoReal_AvisoYLuegoLaAgencia_LaAgenciaQuedaConElPedidoDelAvisoYSeAplica()
        {
            await Pasada(true, CorreoAviso());
            Assert.AreEqual(221012, FilaAvisoGuardada().PedidoAplicado, "el aviso, por sus líneas (como el 01/12)");

            await Pasada(true, CorreoTxt());

            CorreoSeguimientoFila txt = FilaTxt();
            CandidatoPedidoCompra candidato = AsignadorPedidosCompra.Deserializar(txt.PedidosCandidatos).Single();
            Assert.AreEqual(221012, candidato.Pedido, "antes: 221029 (sugerido), 221012, 220980 y 220181, sin asignar");
            Assert.AreEqual(AsignadorPedidosCompra.MOTIVO_ALBARAN_EN_REFERENCIA, candidato.Motivo);
            Assert.AreEqual("La referencia SO254374AMOUT09117 contiene el albarán AM/OUT/09117 del aviso de salida del 01/12: es del pedido 221012.",
                candidato.Explicacion);
            Assert.AreEqual(221012, txt.PedidoAplicado, "criterio fuerte: el job lo aplica como los demás");
            Assert.AreEqual(0, errores.Count, string.Join(" | ", errores.Select(e => e.Message)));
        }

        [TestMethod]
        public async Task SinElAviso_LaAgenciaSigueConLosCuatroPedidosYSinAplicar()
        {
            await Pasada(true, CorreoTxt());

            CorreoSeguimientoFila txt = FilaTxt();
            CollectionAssert.AreEquivalent(new[] { 221029, 221012, 220980, 220181 },
                AsignadorPedidosCompra.Deserializar(txt.PedidosCandidatos).Select(c => c.Pedido).ToArray(), "como el 01/12: lo existente no cambia");
            Assert.IsTrue(AsignadorPedidosCompra.Deserializar(txt.PedidosCandidatos).All(c => c.Motivo == AsignadorPedidosCompra.MOTIVO_REMITENTE_PAQUETE));
            Assert.IsNull(txt.PedidoAplicado);
        }

        [TestMethod]
        public async Task OtroAlbaranEnLaReferencia_NoSeToca()
        {
            await Pasada(true, CorreoAviso());
            await Pasada(true, CorreoTxt(TXT_EXPEDICION.Replace("SO254374AMOUT09117", "SO254374AMOUT09118")));

            Assert.AreEqual(4, AsignadorPedidosCompra.Deserializar(FilaTxt().PedidosCandidatos).Count);
            Assert.IsNull(FilaTxt().PedidoAplicado);
        }

        [TestMethod]
        public async Task AlReves_LaAgenciaAntesQueElAviso_ElJobLaEnlazaAlLlegarElAviso()
        {
            await Pasada(true, CorreoTxt());
            Assert.IsNull(FilaTxt().PedidoAplicado, "aún sin aviso: por asignar");

            await Pasada(true, CorreoAviso());

            CorreoSeguimientoFila txt = FilaTxt();
            Assert.AreEqual(AsignadorPedidosCompra.MOTIVO_ALBARAN_EN_REFERENCIA, AsignadorPedidosCompra.Deserializar(txt.PedidosCandidatos).Single().Motivo);
            Assert.AreEqual(221012, txt.PedidoAplicado);
            Assert.AreEqual(221012, FilaAvisoGuardada().PedidoAplicado);
            Assert.AreEqual(0, errores.Count, string.Join(" | ", errores.Select(e => e.Message)));
        }

        [TestMethod]
        public async Task LosDosEnLaMismaTanda_LaAgenciaPrimero_SeEnlazanIgual()
        {
            await Pasada(true, CorreoTxt(), CorreoAviso());

            Assert.AreEqual(221012, FilaTxt().PedidoAplicado);
            Assert.AreEqual(221012, FilaAvisoGuardada().PedidoAplicado);
        }

        [TestMethod]
        public async Task Reanalizar_LaAgenciaSinAplicar_QuedaConElPedidoDelAvisoSinAplicar()
        {
            // Guardados sin fase 3 (nada aplicado): la agencia con sus cuatro pedidos, el aviso con el suyo por las líneas
            await Pasada(false, CorreoTxt());
            await Pasada(false, CorreoAviso());
            Assert.AreEqual(4, AsignadorPedidosCompra.Deserializar(FilaTxt().PedidosCandidatos).Count);

            ILectorBuzonCompras lector = A.Fake<ILectorBuzonCompras>();
            A.CallTo(() => lector.Buzon).Returns("buzon@ejemplo.test");
            var releidos = new List<CorreoCompras>
            {
                new CorreoCompras { Id = "r1", MensajeId = FilaTxt().MensajeId, Recibido = AGENCIA, RemitenteDireccion = "info@txt.es", Asunto = "Grupo TXT - Expedición 300-8519123", Cuerpo = TXT_EXPEDICION },
                new CorreoCompras { Id = "r2", MensajeId = FilaAvisoGuardada().MensajeId, Recibido = AVISO, RemitenteDireccion = "noreply@weelko.com", Asunto = "Albarán AM/OUT/09117", Cuerpo = WEELKO_SALIDA }
            };
            A.CallTo(() => lector.LeerPagina(A<string>._, A<DateTime>._, A<DateTime>._)).Returns(new LecturaBuzonCompras { Correos = releidos });

            ResultadoReanalisisCorreos r = await Servicio(lector, aplicar: false).Reanalizar(7, AHORA);

            Assert.AreEqual(EstadoPasadaCorreosSeguimiento.Hecha, r.Estado);
            CorreoSeguimientoFila txt = FilaTxt();
            CandidatoPedidoCompra candidato = AsignadorPedidosCompra.Deserializar(txt.PedidosCandidatos).Single();
            Assert.AreEqual(221012, candidato.Pedido);
            Assert.AreEqual(AsignadorPedidosCompra.MOTIVO_ALBARAN_EN_REFERENCIA, candidato.Motivo);
            Assert.IsNull(txt.PedidoAplicado, "Reanalizar nunca aplica");
        }

        #endregion
    }
}
