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
    /// 03/12/26. Caso real: pedido de compra 221028 (proveedor 838, ANUBIS COSMETICS), DHL 0879493413. Correo 52 (02/12 06:31, «está en
    /// camino», fecha prevista 3/12/2026; aplicado a las 8:00: recepción 03/12), correo 55 (02/12 11:44, «está en reparto hoy»; aplicado a las
    /// 12:00 SIN adelantar: EstadoEnvio y OrigenEntrega a NULL), DHL lo entrega a las 12:26 y el correo 57 (02/12 20:12, «ha sido entregado») no
    /// pone ninguna fecha. Albarán el 03/12 a las 10:45. Carlos: «En el caso en que la agencia diga que ya está entregado, pero en Nesto el pedido
    /// tenga una fecha de recepción futura, sí habría que actualizarla.»
    /// </summary>
    [TestClass]
    public class CorreosSeguimientoEntregaConfirmadaTests
    {
        #region Textos reales (dbo.ComprasCorreosSeguimiento Id 52, 55 y 57)

        private const string DHL_REMITENTE = "noreply@dhl.com";
        private const string CODIGO = "0879493413";
        private const int PEDIDO = 221028;

        private const string ASUNTO_52 = "DHL - Tu envío 0879493413 está en camino";
        private const string TEXTO_52 = "Hola NUEVA VISION, S.A. ,\n" +
            "El envío de ANUBIS COSMETICS S.L. con nº de seguimiento 0879493413 está en camino. Fecha prevista de entrega: 3/12/2026\n" +
            "Ten en cuenta que esta es una fecha orientativa. Te avisaremos de nuevo cuando el envío esté listo para entregarse. En algunos casos como, " +
            "por ejemplo, grandes superficies o zonas con restricción horaria, esta fecha puede sufrir cambios.\n" +
            "Datos del envío\nReferencia cliente:\nBultos: 1\nPeso: 102 kg\nDirección de envío\nNUEVA VISION, S.A.\nCalle del Río Tiétar,11\nAlgete\n28110";

        private const string ASUNTO_55 = "DHL - Tu envío 0879493413 está en reparto hoy";
        private const string TEXTO_55 = "Hola NUEVA VISION, S.A. ,\n" +
            "Tu envío de ANUBIS COSMETICS S.L. con nº de seguimiento 0879493413\n" +
            "está en reparto hoy.\n" +
            "Datos del envío\nReferencia cliente:\nBultos: 1\nPeso: 102 kg\nDirección de envío\nNUEVA VISION, S.A.\nCalle del Río Tiétar,11\nAlgete\n28110\n" +
            "Puedes seguir tus envíos o modificar tu entrega\naccediendo al siguiente enlace y escogiendo entre las diferentes\n" +
            "alternativas de entrega que ofrecemos:\nVer estado y gestionar entrega\nUn saludo,\nEquipo DHL eCommerce España\n" +
            "Consulta la política de privacidad de DHL eCommerce España.";

        private const string ASUNTO_57 = "DHL - Tu envío 0879493413 ha sido entregado";
        private const string TEXTO_57 = "Hola NUEVA VISION, S.A. ,\n" +
            "Tu envío de ANUBIS COSMETICS S.L. con nº de seguimiento 0879493413\n" +
            "ya ha sido entregado.\n" +
            "Datos de la entrega\nReceptor: Andrei -\nFecha y hora de la entrega: 2/12/2026 12:26:30\n" +
            "Un saludo,\nEquipo DHL eCommerce España\nConsulta la política de privacidad de DHL eCommerce España.\n" +
            "Este es un mensaje automático, por favor no respondas a este email.";

        /// <summary>
        /// SUPUESTO (no se ha visto el HTML original): el botón «Ver estado y gestionar entrega» de DHL eCommerce lleva un enlace de seguimiento
        /// SIN el código; por eso 52 y 55 se guardaron con Codigo NULL y 57 (sin ese botón) con el código del texto.
        /// </summary>
        private const string ENLACE_OPACO = "https://seguimiento.dhl.es/ls/click?upn=u001.AbCdEfGhIjKlMn";

        private static string Html(string texto, bool conEnlace) => "<html><body>" +
            string.Join("", texto.Split('\n').Select(l => "<p>" + System.Net.WebUtility.HtmlEncode(l) + "</p>")) +
            (conEnlace ? $"<p><a href='{ENLACE_OPACO}'>Ver estado y gestionar entrega</a></p>" : string.Empty) + "</body></html>";

        #endregion

        private static readonly DateTime DIA_02 = new DateTime(2026, 12, 2);
        private static readonly DateTime DIA_03 = new DateTime(2026, 12, 3);
        private static readonly DateTime DIA_05 = new DateTime(2026, 12, 5);
        private static readonly DateTime RECIBIDO_52 = new DateTime(2026, 12, 2, 6, 31, 20);
        private static readonly DateTime RECIBIDO_55 = new DateTime(2026, 12, 2, 11, 44, 16);
        private static readonly DateTime RECIBIDO_57 = new DateTime(2026, 12, 2, 20, 12, 17);
        private static int siguiente = 1;

        private RepositorioCorreosSeguimientoEnMemoria repositorio;
        private List<Exception> errores;
        private List<string> promesas;
        private DateTime ahora;
        private bool interruptor;
        private ILectorBuzonCompras lector;
        private LecturaBuzonCompras lectura;

        [TestInitialize]
        public void Preparar()
        {
            repositorio = new RepositorioCorreosSeguimientoEnMemoria();
            errores = new List<Exception>();
            promesas = new List<string>();
            interruptor = true;
            lector = A.Fake<ILectorBuzonCompras>();
            A.CallTo(() => lector.Buzon).Returns("compras@ejemplo.test");
            A.CallTo(() => lector.LeerNuevos(A<string>._, A<DateTime>._)).ReturnsLazily(() => Task.FromResult(lectura));
        }

        private static CorreoCompras Correo(string asunto, string texto, DateTime recibido, bool conEnlace) => new CorreoCompras
        {
            Id = "ec" + siguiente, MensajeId = "<ec" + siguiente++ + "@ejemplo.test>", Recibido = recibido, RemitenteDireccion = DHL_REMITENTE,
            Asunto = asunto, Cuerpo = Html(texto, conEnlace), CuerpoEsHtml = true
        };

        private CorreoCompras Correo52() => Correo(ASUNTO_52, TEXTO_52, RECIBIDO_52, true);
        private CorreoCompras Correo55() => Correo(ASUNTO_55, TEXTO_55, RECIBIDO_55, true);
        private CorreoCompras Correo57() => Correo(ASUNTO_57, TEXTO_57, RECIBIDO_57, false);

        private static AnalisisCorreoSeguimiento Analizar(CorreoCompras correo) =>
            AnalizadorCorreoSeguimiento.Analizar(correo, AgenciasEntradaRegistradas.Todas, new List<RemitenteMarcado>());

        private ServicioAplicacionCorreosCompras Aplicacion() => new ServicioAplicacionCorreosCompras(repositorio, () => interruptor,
            A.Fake<IAvisadorCorreosPorAsignar>(), (empresa, productos, descripcion, causas) => promesas.AddRange(productos), () => ahora, errores.Add,
            _ => false, () => new TimeSpan(11, 0, 0));

        private async Task Pasada(params CorreoCompras[] correos)
        {
            lectura = new LecturaBuzonCompras { Correos = correos.ToList() };
            _ = await new ServicioCorreosSeguimientoCompras(lector, repositorio, errores.Add, horaCorte: () => new TimeSpan(11, 0, 0), esFestivo: _ => false,
                aplicacion: Aplicacion()).Pasada(ahora);
            Assert.AreEqual(0, errores.Count, string.Join(" | ", errores.Select(e => e.Message)));
        }

        /// <summary>El 221028 de Anubis (838), enviado el 01/12, con tres líneas en el aire a <paramref name="fecha"/>.</summary>
        private void Pedido221028(DateTime fecha) => repositorio.AnadirPedido(PEDIDO, "838", "ANUBIS COSMETICS, S.L.", new DateTime(2026, 12, 1, 10, 0, 0),
            fecha, fecha, fecha);

        #region DHL: su clase lee el estado, la entrega y el código

        [TestMethod]
        public void Dhl_EnCamino52_EstadoYFechaPrevista_ConElCodigoDelTexto()
        {
            AnalisisCorreoSeguimiento a = Analizar(Correo52());

            Assert.AreEqual("DHL", a.Agencia);
            Assert.AreEqual(EstadoEnvioAgencia.EnCamino, a.EstadoEnvio);
            Assert.AreEqual(DIA_03, a.EntregaEstimada?.Dia);
            Assert.AreEqual(OrigenEntregaCorreo.AGENCIA, a.OrigenEntrega);
            Assert.AreEqual(CODIGO, a.Seguimientos.First().Codigo, "Antes: Codigo NULL (el enlace del botón no trae el código y tapaba el del texto)");
            Assert.AreEqual(ENLACE_OPACO, a.Seguimientos.First().Url, "El enlace se conserva");
        }

        [TestMethod]
        public void Dhl_EnRepartoHoy55_EsLaEntregaDelDiaDelCorreo()
        {
            AnalisisCorreoSeguimiento a = Analizar(Correo55());

            Assert.AreEqual(EstadoEnvioAgencia.EnReparto, a.EstadoEnvio, "Antes: NULL (DHL no tenía lectura propia)");
            Assert.AreEqual(DIA_02, a.EntregaEstimada?.Dia, "Antes: NULL, y la recepción se quedaba en recibido + 24 h = 03/12");
            Assert.IsNull(a.EntregaEstimada.Desde, "Sin tramo");
            Assert.AreEqual(OrigenEntregaCorreo.AGENCIA, a.OrigenEntrega);
            Assert.AreEqual(CODIGO, a.Seguimientos.First().Codigo);
        }

        [TestMethod]
        public void Dhl_Entregado57_EstadoSinFecha()
        {
            AnalisisCorreoSeguimiento a = Analizar(Correo57());

            Assert.AreEqual(EstadoEnvioAgencia.Entregado, a.EstadoEnvio, "Antes: NULL (solo lo veía el patrón del asunto)");
            Assert.IsNull(a.EntregaEstimada, "«Fecha y hora de la entrega» no es una entrega estimada");
            Assert.AreEqual(CODIGO, a.Seguimientos.First().Codigo);
        }

        [TestMethod]
        public void Dhl_ConEnlaceQueSiTraeCodigo_NoCambiaNada()
        {
            var correo = new CorreoCompras
            {
                Id = "x", MensajeId = "<x@ejemplo.test>", Recibido = RECIBIDO_52, RemitenteDireccion = DHL_REMITENTE, Asunto = ASUNTO_52, CuerpoEsHtml = true,
                Cuerpo = "<html><body><p>Tu envío 1234567890</p><a href='https://www.dhl.com/es-es/home/seguimiento.html?tracking-id=4313144860'>Seguir</a></body></html>"
            };
            List<SeguimientoCorreo> s = new AgenciaEntradaDhl().ExtraerSeguimientos(correo);
            Assert.AreEqual(1, s.Count);
            Assert.AreEqual("4313144860", s[0].Codigo);
        }

        #endregion

        #region El caso 221028 de punta a punta (los tres correos en orden)

        [TestMethod]
        public async Task Caso221028_LosTresCorreos_ElRepartoDeHoyAdelantaAl02_YElEntregadoYaNoTieneNadaQueAdelantar()
        {
            Pedido221028(DIA_05);

            ahora = new DateTime(2026, 12, 2, 8, 0, 0);
            await Pasada(Correo52());
            CorreoSeguimientoFila f52 = repositorio.Correos.Single();
            Assert.AreEqual(PEDIDO, f52.PedidoAplicado, "Se asigna al 221028");
            Assert.IsTrue(repositorio.Lineas[PEDIDO].All(l => l.FechaRecepcion == DIA_03), "8:00: el 03/12 de la fecha prevista");

            ahora = new DateTime(2026, 12, 2, 12, 0, 0);
            await Pasada(Correo55());
            CorreoSeguimientoFila f55 = repositorio.Correos.Single(c => c.Asunto == ASUNTO_55);
            Assert.AreEqual(nameof(EstadoEnvioAgencia.EnReparto), f55.EstadoEnvio);
            Assert.AreEqual(OrigenEntregaCorreo.AGENCIA, f55.OrigenEntrega);
            Assert.AreEqual(DIA_02, f55.FechaRecepcionAplicada);
            Assert.IsTrue(repositorio.Lineas[PEDIDO].All(l => l.FechaRecepcion == DIA_02), "12:00: en reparto hoy → 02/12 (antes se quedaba en el 03/12)");

            // El job no corre a las 20:12: el entregado se procesa a las 8:00 del 03/12
            int rastros = repositorio.Rastros.Count;
            ahora = new DateTime(2026, 12, 3, 8, 0, 0);
            await Pasada(Correo57());
            CorreoSeguimientoFila f57 = repositorio.Correos.Single(c => c.Asunto == ASUNTO_57);
            Assert.AreEqual(nameof(EstadoEnvioAgencia.Entregado), f57.EstadoEnvio);
            Assert.IsTrue(repositorio.Correos.All(c => c.Codigo == CODIGO), "Los tres en el mismo bulto");
            Assert.IsTrue(repositorio.Lineas[PEDIDO].All(l => l.FechaRecepcion == DIA_02), "Ya era el 02/12 (antes de hoy): no se toca");
            Assert.AreEqual(rastros, repositorio.Rastros.Count, "Sin rastro");
            Assert.IsNull(f57.PedidoAplicado, "Ni se marca");
        }

        #endregion

        #region La regla en el job (correos guardados)

        private static CorreoSeguimientoFila Fila(DateTime recibido, string codigo = CODIGO, string estado = null) => new CorreoSeguimientoFila
        {
            MensajeId = "<f" + siguiente++ + "@ejemplo.test>", Recibido = recibido, Agencia = "DHL", Codigo = codigo, RemitenteDireccion = DHL_REMITENTE,
            Asunto = estado == nameof(EstadoEnvioAgencia.Entregado) ? ASUNTO_57 : ASUNTO_52, EstadoEnvio = estado
        };

        /// <summary>Un correo del envío <paramref name="codigo"/> ya aplicado al 221028 con <paramref name="fecha"/>.</summary>
        private CorreoSeguimientoFila Aplicado(DateTime recibido, DateTime fecha, string codigo = CODIGO)
        {
            CorreoSeguimientoFila f = Fila(recibido, codigo);
            _ = repositorio.Insertar(f).Result;
            CorreoSeguimientoFila guardado = repositorio.Correos.Last();
            guardado.PedidosCandidatos = AsignadorPedidosCompra.Serializar(new List<CandidatoPedidoCompra>
            {
                new CandidatoPedidoCompra { Empresa = "1", Pedido = PEDIDO, Proveedor = "838", Motivo = "NombreProveedor" }
            });
            guardado.EmpresaAplicada = "1";
            guardado.PedidoAplicado = PEDIDO;
            guardado.FechaRecepcionAplicada = fecha;
            guardado.AplicadoEl = recibido.AddMinutes(20);
            guardado.AplicadoPor = ServicioAplicacionCorreosCompras.APLICADO_POR_AUTOMATICO;
            return guardado;
        }

        private async Task<ResultadoCorreoGuardado> Llega(CorreoSeguimientoFila nueva)
        {
            Assert.IsTrue(await repositorio.Insertar(nueva));
            Dictionary<string, ResultadoCorreoGuardado> desenlaces = await Aplicacion().AlGuardar(new[] { nueva });
            Assert.AreEqual(0, errores.Count, string.Join(" | ", errores.Select(e => e.Message)));
            return desenlaces[nueva.MensajeId];
        }

        private CorreoSeguimientoFila Entregado57() => repositorio.Correos.Single(c => c.EstadoEnvio == nameof(EstadoEnvioAgencia.Entregado));

        [TestMethod]
        public async Task Entregado_ConFechaFutura_PasaAHoy_ConRastroYTexto()
        {
            // Como pasó de verdad: el 55 no adelantó y las líneas siguen en el 03/12 cuando llega el entregado (si el job lo procesa el 02/12)
            Pedido221028(DIA_03);
            _ = Aplicado(RECIBIDO_52, DIA_03);
            _ = Aplicado(RECIBIDO_55, DIA_03);
            ahora = new DateTime(2026, 12, 2, 20, 30, 0);

            ResultadoCorreoGuardado r = await Llega(Fila(RECIBIDO_57, estado: nameof(EstadoEnvioAgencia.Entregado)));

            Assert.IsTrue(repositorio.Lineas[PEDIDO].All(l => l.FechaRecepcion == DIA_02), "La mercancía ya está dentro: 02/12");
            Assert.AreEqual(DesenlaceCorreoSeguimiento.Entregado, r.Desenlace);
            Assert.AreEqual(3, r.LineasCambiadas);
            PeticionAplicacionFecha rastro = repositorio.Rastros.Single();
            Assert.AreEqual(ReglaFechaRecepcionPorCorreo.ORIGEN_ENTREGADO, rastro.OrigenFecha);
            Assert.IsTrue(rastro.EntregaConfirmada);
            StringAssert.Contains(RastroAplicacionFecha.Nuevo(rastro, 3, null, null), ReglaEntregaConfirmada.MOTIVO_RASTRO);
            Assert.AreEqual(PEDIDO, Entregado57().PedidoAplicado, "El correo queda aplicado");
            Assert.AreEqual(DIA_02, Entregado57().FechaRecepcionAplicada);
            Assert.AreEqual("La agencia dice que ya está entregado: la fecha de recepción del pedido de compra 221028 pasa del 03/12/2026 a hoy, " +
                "02/12/2026, en 3 líneas (la mercancía ya está dentro; la recepción la marca el albarán).", TextosReenvioCorreoSeguimiento.QueSeHaHecho(r));
            Assert.AreEqual(0, promesas.Count, "Adelantar no pone ninguna promesa en riesgo");
        }

        [TestMethod]
        public async Task Entregado_ProcesadoUnSabado_TambienPasaAHoy()
        {
            Pedido221028(new DateTime(2026, 12, 7));
            _ = Aplicado(RECIBIDO_52, new DateTime(2026, 12, 7));
            ahora = new DateTime(2026, 12, 5, 9, 0, 0); // sábado

            ResultadoCorreoGuardado r = await Llega(Fila(new DateTime(2026, 12, 4, 21, 0, 0), estado: nameof(EstadoEnvioAgencia.Entregado)));

            Assert.IsTrue(repositorio.Lineas[PEDIDO].All(l => l.FechaRecepcion == DIA_05), "Aunque no sea laborable: el día en que se procesa");
            Assert.AreEqual(3, r.LineasCambiadas);
        }

        [TestMethod]
        public async Task Entregado_ConFechaDeHoy_NoTocaNada()
        {
            Pedido221028(DIA_02);
            _ = Aplicado(RECIBIDO_55, DIA_02);
            ahora = new DateTime(2026, 12, 2, 20, 30, 0);

            ResultadoCorreoGuardado r = await Llega(Fila(RECIBIDO_57, estado: nameof(EstadoEnvioAgencia.Entregado)));

            Assert.IsTrue(repositorio.Lineas[PEDIDO].All(l => l.FechaRecepcion == DIA_02));
            Assert.AreEqual(0, repositorio.Rastros.Count);
            Assert.IsNull(Entregado57().PedidoAplicado, "Ni se marca el correo");
            Assert.AreEqual("La agencia dice que ya está entregado, pero el pedido de compra 221028 ya tiene la fecha 02/12/2026, hoy (02/12/2026) o antes: " +
                "no se cambia ninguna fecha (la recepción la marca el albarán).", TextosReenvioCorreoSeguimiento.QueSeHaHecho(r));
        }

        [TestMethod]
        public async Task Entregado_ConFechaPasada_NoLaLlevaAHoy()
        {
            DateTime dia01 = new DateTime(2026, 12, 1);
            Pedido221028(dia01);
            _ = Aplicado(RECIBIDO_52.AddDays(-1), dia01);
            ahora = new DateTime(2026, 12, 3, 8, 0, 0);

            ResultadoCorreoGuardado r = await Llega(Fila(RECIBIDO_57, estado: nameof(EstadoEnvioAgencia.Entregado)));

            Assert.IsTrue(repositorio.Lineas[PEDIDO].All(l => l.FechaRecepcion == dia01), "Pasada: se queda (la recoge #865 si hace falta)");
            Assert.AreEqual(0, repositorio.Rastros.Count);
            StringAssert.Contains(TextosReenvioCorreoSeguimiento.QueSeHaHecho(r), "ya tiene la fecha 01/12/2026, hoy (03/12/2026) o antes");
        }

        [TestMethod]
        public async Task Entregado_ConElAlbaranYaHecho_NoTocaNada()
        {
            Pedido221028(DIA_05);
            _ = Aplicado(RECIBIDO_52, DIA_05);
            repositorio.Recibir(PEDIDO, DIA_03);
            ahora = new DateTime(2026, 12, 3, 12, 0, 0);

            ResultadoCorreoGuardado r = await Llega(Fila(RECIBIDO_57, estado: nameof(EstadoEnvioAgencia.Entregado)));

            Assert.AreEqual(0, repositorio.Rastros.Count);
            Assert.IsNull(Entregado57().PedidoAplicado);
            StringAssert.Contains(TextosReenvioCorreoSeguimiento.QueSeHaHecho(r), "ya no tiene nada enviado y sin recibir");
        }

        [TestMethod]
        public async Task Entregado_ConElEnvioYaMedidoComoRecibido_EsYaRecibido()
        {
            Pedido221028(DIA_05);
            CorreoSeguimientoFila aplicado = Aplicado(RECIBIDO_52, DIA_05);
            aplicado.EmpresaReal = "1";
            aplicado.PedidoReal = PEDIDO;
            aplicado.FechaAlbaranReal = DIA_03;
            ahora = new DateTime(2026, 12, 3, 12, 0, 0);

            ResultadoCorreoGuardado r = await Llega(Fila(RECIBIDO_57, estado: nameof(EstadoEnvioAgencia.Entregado)));

            Assert.AreEqual(DesenlaceCorreoSeguimiento.YaRecibido, r.Desenlace);
            Assert.IsTrue(repositorio.Lineas[PEDIDO].All(l => l.FechaRecepcion == DIA_05));
        }

        [TestMethod]
        public async Task Entregado_ConElInterruptorApagado_NoTocaNada_YLoDice()
        {
            Pedido221028(DIA_03);
            _ = Aplicado(RECIBIDO_52, DIA_03);
            interruptor = false;
            ahora = new DateTime(2026, 12, 2, 20, 30, 0);

            ResultadoCorreoGuardado r = await Llega(Fila(RECIBIDO_57, estado: nameof(EstadoEnvioAgencia.Entregado)));

            Assert.IsTrue(repositorio.Lineas[PEDIDO].All(l => l.FechaRecepcion == DIA_03));
            Assert.AreEqual(0, repositorio.LlamadasAplicar);
            StringAssert.Contains(TextosReenvioCorreoSeguimiento.QueSeHaHecho(r), "está apagado");
        }

        [TestMethod]
        public async Task DosEnviosDelMismoPedido_SoloSeAdelantaLoDelEntregado()
        {
            // Envío A (0879493413) puso el 04/12 a todo el pedido; luego la línea 3 pasó al 06/12 con el envío B (otro código), que sigue en camino
            DateTime dia04 = new DateTime(2026, 12, 4), dia06 = new DateTime(2026, 12, 6);
            repositorio.AnadirPedido(PEDIDO, "838", "ANUBIS COSMETICS, S.L.", new DateTime(2026, 12, 1, 10, 0, 0), dia04, dia04, dia06);
            _ = Aplicado(RECIBIDO_52, dia04);
            _ = Aplicado(RECIBIDO_52.AddHours(1), dia06, "0879499999");
            ahora = new DateTime(2026, 12, 2, 20, 30, 0);

            ResultadoCorreoGuardado r = await Llega(Fila(RECIBIDO_57, estado: nameof(EstadoEnvioAgencia.Entregado)));

            List<LineaCompraCorreo> lineas = repositorio.Lineas[PEDIDO];
            Assert.AreEqual(DIA_02, lineas[0].FechaRecepcion);
            Assert.AreEqual(DIA_02, lineas[1].FechaRecepcion);
            Assert.AreEqual(dia06, lineas[2].FechaRecepcion, "La del otro envío, que aún no ha llegado, no se toca");
            Assert.AreEqual(2, r.LineasCambiadas);
            Assert.AreEqual(1, r.LineasDeOtroEnvio);
            StringAssert.Contains(TextosReenvioCorreoSeguimiento.QueSeHaHecho(r), "pasa del 04/12/2026 a hoy, 02/12/2026, en 2 líneas");
            StringAssert.Contains(TextosReenvioCorreoSeguimiento.QueSeHaHecho(r), "Una línea con fecha posterior es de otro envío que aún no ha llegado: no se toca.");
        }

        [TestMethod]
        public async Task DosEnviosDelMismoPedido_SiTodoLoFuturoEsDelOtro_NoTocaNada()
        {
            DateTime dia06 = new DateTime(2026, 12, 6);
            Pedido221028(dia06);
            _ = Aplicado(RECIBIDO_52, DIA_03);
            _ = Aplicado(RECIBIDO_52.AddHours(1), dia06, "0879499999"); // pisó todo el pedido con su 06/12
            ahora = new DateTime(2026, 12, 2, 20, 30, 0);

            ResultadoCorreoGuardado r = await Llega(Fila(RECIBIDO_57, estado: nameof(EstadoEnvioAgencia.Entregado)));

            Assert.IsTrue(repositorio.Lineas[PEDIDO].All(l => l.FechaRecepcion == dia06));
            Assert.AreEqual(0, repositorio.Rastros.Count);
            StringAssert.Contains(TextosReenvioCorreoSeguimiento.QueSeHaHecho(r), "son de otro envío que aún no ha llegado");
        }

        [TestMethod]
        public async Task OtroBultoDelMismoEnvioSinLlegar_NoSeAdelantaNada()
        {
            // Un aviso con los dos bultos (como el resumen de MBE) y el segundo bulto con su entrega el 05/12
            Pedido221028(DIA_05);
            CorreoSeguimientoFila aviso = Aplicado(RECIBIDO_52, DIA_05);
            aviso.Seguimientos = "[{\"Codigo\":\"" + CODIGO + "\"},{\"Codigo\":\"0879497777\"}]";
            CorreoSeguimientoFila otroBulto = Aplicado(RECIBIDO_52.AddHours(1), DIA_05, "0879497777");
            otroBulto.EntregaEstimadaDia = DIA_05;
            otroBulto.OrigenEntrega = OrigenEntregaCorreo.AGENCIA;
            ahora = new DateTime(2026, 12, 2, 20, 30, 0);

            ResultadoCorreoGuardado r = await Llega(Fila(RECIBIDO_57, estado: nameof(EstadoEnvioAgencia.Entregado)));

            Assert.IsTrue(repositorio.Lineas[PEDIDO].All(l => l.FechaRecepcion == DIA_05));
            Assert.AreEqual(0, repositorio.LlamadasAplicar);
            StringAssert.Contains(TextosReenvioCorreoSeguimiento.QueSeHaHecho(r), "otro bulto del mismo envío aún no ha llegado (se espera el 05/12/2026)");
        }

        #endregion

        #region La regla pura

        [TestMethod]
        public void Filtrar_SinEntregaConfirmada_EsLoDeSiempre()
        {
            var lineas = new List<LineaCompraCorreo> { new LineaCompraCorreo { NumeroOrden = 1, FechaRecepcion = DIA_05 } };
            (List<LineaCompraCorreo> adelantan, List<LineaCompraCorreo> deOtro) = ReglaEntregaConfirmada.Filtrar(lineas, new PeticionAplicacionFecha { Fecha = DIA_02 });
            Assert.AreEqual(1, adelantan.Count);
            Assert.AreEqual(0, deOtro.Count);
        }

        [TestMethod]
        public void Filtrar_OtroEnvioConSusLineasDelAviso_RespetaEsasYNoLasDemas()
        {
            var lineas = new List<LineaCompraCorreo>
            {
                new LineaCompraCorreo { NumeroOrden = 1, FechaRecepcion = DIA_05 },
                new LineaCompraCorreo { NumeroOrden = 2, FechaRecepcion = DIA_05 },
                new LineaCompraCorreo { NumeroOrden = 3, FechaRecepcion = null },
                new LineaCompraCorreo { NumeroOrden = 4, FechaRecepcion = new DateTime(2026, 12, 1) }
            };
            var peticion = new PeticionAplicacionFecha
            {
                Fecha = DIA_02, EntregaConfirmada = true, FechasDelEnvio = new List<DateTime> { DIA_05 },
                OtrosEnvios = new List<EnvioVivoDelPedido> { new EnvioVivoDelPedido { Fechas = new List<DateTime> { DIA_05 }, Ordenes = new List<int> { 2 } } }
            };
            (List<LineaCompraCorreo> adelantan, List<LineaCompraCorreo> deOtro) = ReglaEntregaConfirmada.Filtrar(lineas, peticion);
            CollectionAssert.AreEqual(new[] { 1 }, adelantan.Select(l => l.NumeroOrden).ToList(), "Sin fecha o pasada, nada; la 2 es del otro");
            CollectionAssert.AreEqual(new[] { 2 }, deOtro.Select(l => l.NumeroOrden).ToList());
        }

        [TestMethod]
        public void OtrosEnviosVivos_UnoEntregadoNoCuenta_NiElDeOtroPedido()
        {
            CorreoSeguimientoFila Con(int id, string codigo, int pedido, DateTime fecha, string estado = null) => new CorreoSeguimientoFila
            {
                Id = id, Recibido = RECIBIDO_52.AddMinutes(id), Codigo = codigo, EmpresaAplicada = "1", PedidoAplicado = pedido, FechaRecepcionAplicada = fecha, EstadoEnvio = estado
            };
            var propio = new List<CorreoSeguimientoFila> { Con(1, CODIGO, PEDIDO, DIA_03) };
            var todos = propio.Concat(new[]
            {
                Con(2, "0879490002", PEDIDO, DIA_05),                                          // vivo
                Con(3, "0879490003", PEDIDO, DIA_05), Con(4, "0879490003", PEDIDO, DIA_05, "Entregado"), // ya entregado
                Con(5, "0879490005", 220000, DIA_05)                                           // de otro pedido
            }).ToList();

            List<EnvioVivoDelPedido> vivos = ReglaEntregaConfirmada.OtrosEnviosVivos(todos, propio, "1", PEDIDO);

            Assert.AreEqual(1, vivos.Count);
            CollectionAssert.AreEqual(new[] { DIA_05 }, vivos[0].Fechas);
            Assert.IsNull(vivos[0].Ordenes, "Aplicado a todo el pedido");
        }

        #endregion
    }
}
