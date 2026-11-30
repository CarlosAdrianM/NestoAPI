using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Controllers;
using NestoAPI.Infraestructure.PedidosCompra.CorreosSeguimiento;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace NestoAPI.Tests.Infrastructure.PedidosCompra
{
    /// <summary>
    /// 30/11/26. Caso real: envío SEUR PV26-58844 de Postquam (proveedor 451, pedido 221026). Correo 39 (26/11 21:08, «Entrega prevista Viernes
    /// 27 de Noviembre»), correo 42 (27/11 16:57, «no hemos podido entregar tu envío», AUSENCIA) y correo 43 (27/11 17:04, «será entregado hoy»).
    /// Carlos: «Se supone que nosotros ya habíamos adelantado la fecha de recepción a esa fecha y al recibir este correo hay que retrasarla al
    /// próximo día laborable». Más: el descarte que se quita cuando hoy es evidente (Carlos 30/11/26) y los avisos del propio Nesto (correo Id 46).
    /// </summary>
    [TestClass]
    public class CorreosSeguimientoIntentoFallidoTests
    {
        #region Textos reales

        internal const string SEUR_REMITENTE = "infoenvios@mail.seur.info";
        internal const string ASUNTO_FALLIDO = "NUEVA VISION S.A., no hemos podido entregar tu envío de POSTQUAM";
        internal const string TEXTO_FALLIDO = "Selecciona una solución para realizar la entrega de tu envío PV26-58844.\n" +
            "Si no puedes visualizar correctamente este mensaje, pincha aquí .\n" +
            "Hola NUEVA VISION S.A., hemos intentado entregar tu envío el\n" +
            "27-11-2026\n" +
            "pero no ha sido posible por\n" +
            "AUSENCIA\n" +
            "Gestiona tu envío\n" +
            "Puedes gestionar la entrega para recibir tu envío cuanto antes. No obstante, si no realizas modificaciones, lo depositaremos en un punto SEUR Pickup cercano o realizaremos un nuevo intento de entrega en el próximo día hábil.\n" +
            "Recibirás una nueva notificación informativa el día de la entrega.\n" +
            "Datos de la entrega\n" +
            "Identificador de envío: PV26-58844\n" +
            "Remitente: Postquam\n" +
            "Dirección: C/ Rio Tietar 11 Po.ind. Los Nogales, Algete, 28110\n" +
            "Gracias por confiar en SEUR.\n" +
            "Más información en SEUR.com";

        internal const string ASUNTO_PREVISTA = "NUEVA VISION S.A., tu envío ya tiene fecha prevista de entrega";
        internal const string TEXTO_PREVISTA = "Tu envío PV26-58844 de Postquam ya tiene fecha prevista de entrega.\nEntrega prevista Viernes 27 de Noviembre\n" +
            "Datos de la entrega\nIdentificador de envío: PV26-58844\nRemitente: Postquam\nGracias por confiar en SEUR.";

        internal const string ASUNTO_HOY = "NUEVA VISION S.A., tu envío de POSTQUAM será entregado hoy";
        internal const string TEXTO_HOY = "Hola NUEVA VISION S.A., tu envío será entregado\nHOY\nDatos de la entrega\nIdentificador de envío: PV26-58844\n" +
            "Remitente: Postquam\nGracias por confiar en SEUR.";

        /// <summary>Correo Id 46 (30/11 8:00): el aviso de fechas vencidas de #865, que manda el propio Nesto a Compras.</summary>
        internal const string ASUNTO_VENCIDAS = "Pedidos a proveedor con la fecha prevista vencida (30/11/2026): 2 pedidos, 3 líneas con clientes esperando";
        internal const string TEXTO_VENCIDAS = "Pedidos a proveedor con la fecha prevista vencida\n" +
            "220993 MAYSTAR S.L (65) 44733 CARTUCHO CERA TIBIA LAVANDA CREMA C/A.ESENCIAL ALG 2000 27/11/2026 3 30/11/2026 / Había pasado la fecha " +
            "(27/11/2026); la hemos cambiado al 30/11/2026: DHL lo tiene en camino (expedición 4313144860, aviso del 26/11): debería llegar hoy.";

        #endregion

        private static readonly DateTime VIERNES = new DateTime(2026, 11, 27);
        private static readonly DateTime LUNES = new DateTime(2026, 11, 30);
        private static readonly TimeSpan CORTE = new TimeSpan(11, 0, 0);
        private static int siguiente = 1;

        private RepositorioCorreosSeguimientoEnMemoria repositorio;
        private List<Exception> errores;
        private DateTime ahora;
        private ILectorBuzonCompras lector;
        private LecturaBuzonCompras lectura;
        private Func<DateTime, bool> festivo = _ => false;

        [TestInitialize]
        public void Preparar()
        {
            repositorio = new RepositorioCorreosSeguimientoEnMemoria();
            errores = new List<Exception>();
            festivo = _ => false;
            lector = A.Fake<ILectorBuzonCompras>();
            A.CallTo(() => lector.Buzon).Returns("compras@ejemplo.test");
            A.CallTo(() => lector.LeerNuevos(A<string>._, A<DateTime>._)).ReturnsLazily(() => Task.FromResult(lectura));
            repositorio.RemitentesPaquete.Add(new RemitentePaqueteRecordado { Id = 1, RemitentePaquete = "postquam", Empresa = "1", Proveedor = "451" });
        }

        private static CorreoCompras Correo(string remitente, string asunto, string cuerpo, DateTime recibido) => new CorreoCompras
        {
            Id = "if" + siguiente, MensajeId = "<if" + siguiente++ + "@ejemplo.test>", Recibido = recibido, RemitenteDireccion = remitente,
            Asunto = asunto, Cuerpo = cuerpo
        };

        private static AnalisisCorreoSeguimiento Analizar(CorreoCompras correo) =>
            AnalizadorCorreoSeguimiento.Analizar(correo, AgenciasEntradaRegistradas.Todas, new List<RemitenteMarcado>());

        private ServicioAplicacionCorreosCompras Aplicacion() => new ServicioAplicacionCorreosCompras(repositorio, () => true,
            A.Fake<IAvisadorCorreosPorAsignar>(), (empresa, productos, descripcion, causas) => { }, () => ahora, errores.Add, festivo, () => CORTE);

        private async Task Pasada(params CorreoCompras[] correos)
        {
            lectura = new LecturaBuzonCompras { Correos = correos.ToList() };
            _ = await new ServicioCorreosSeguimientoCompras(lector, repositorio, errores.Add, horaCorte: () => CORTE, esFestivo: festivo,
                aplicacion: Aplicacion()).Pasada(ahora);
        }

        private CorreoCompras Prevista39() => Correo(SEUR_REMITENTE, ASUNTO_PREVISTA, TEXTO_PREVISTA, new DateTime(2026, 11, 26, 21, 8, 0));
        private CorreoCompras Fallido42(DateTime? recibido = null) => Correo(SEUR_REMITENTE, ASUNTO_FALLIDO, TEXTO_FALLIDO, recibido ?? VIERNES.AddHours(16).AddMinutes(57));
        private CorreoCompras Hoy43(DateTime? recibido = null) => Correo(SEUR_REMITENTE, ASUNTO_HOY, TEXTO_HOY, recibido ?? VIERNES.AddHours(17).AddMinutes(4));

        /// <summary>El 221026 de Postquam (451), con dos líneas en el aire.</summary>
        private void Pedido221026(DateTime creado, DateTime? fecha1 = null, DateTime? fecha2 = null) =>
            repositorio.AnadirPedido(221026, "451", "POSTQUAM COSMETIC, S.L.", creado, fecha1 ?? new DateTime(2026, 12, 4), fecha2 ?? new DateTime(2026, 12, 4));

        /// <summary>El correo 39 se aplica el jueves por la noche: las dos líneas al viernes 27/11.</summary>
        private async Task Aplicado39()
        {
            Pedido221026(new DateTime(2026, 11, 20, 10, 0, 0));
            ahora = new DateTime(2026, 11, 26, 21, 30, 0);
            await Pasada(Prevista39());
            Assert.IsTrue(repositorio.Lineas[221026].All(l => l.FechaRecepcion == VIERNES), "El 39 pone el viernes 27/11");
        }

        private CorreoSeguimientoFila Fila(string asunto) => repositorio.Correos.Single(c => c.Asunto == asunto);

        #region SEUR: el formato del intento fallido

        [TestMethod]
        public void Seur_IntentoFallido_TextoReal_DiaMotivoYCodigo()
        {
            AnalisisCorreoSeguimiento a = Analizar(Fallido42());

            Assert.IsTrue(a.Guardar);
            Assert.AreEqual("SEUR", a.Agencia);
            Assert.AreEqual("PV26-58844", a.Seguimientos.Single().Codigo);
            Assert.AreEqual(EstadoEnvioAgencia.IntentoFallido, a.EstadoEnvio);
            Assert.AreEqual(VIERNES, a.IntentoFallido.Dia);
            Assert.AreEqual("AUSENCIA", a.IntentoFallido.Motivo);
            Assert.IsNull(a.EntregaEstimada, "El análisis es puro: el nuevo intento lo pone el servicio con el calendario");
            Assert.IsFalse(a.EsSalidaNuestra);
        }

        [TestMethod]
        public void Seur_IntentoFallido_OtroMotivo_SeGuardaTalCual()
        {
            AnalisisCorreoSeguimiento a = Analizar(Correo(SEUR_REMITENTE, ASUNTO_FALLIDO, TEXTO_FALLIDO.Replace("AUSENCIA", "DIRECCIÓN INCOMPLETA."), VIERNES.AddHours(17)));
            Assert.AreEqual(EstadoEnvioAgencia.IntentoFallido, a.EstadoEnvio);
            Assert.AreEqual("DIRECCIÓN INCOMPLETA", a.IntentoFallido.Motivo);

            AnalisisCorreoSeguimiento enLaLinea = Analizar(Correo(SEUR_REMITENTE, ASUNTO_FALLIDO,
                TEXTO_FALLIDO.Replace("pero no ha sido posible por\nAUSENCIA", "pero no ha sido posible por: CERRADO"), VIERNES.AddHours(17)));
            Assert.AreEqual("CERRADO", enLaLinea.IntentoFallido.Motivo);
        }

        [TestMethod]
        public void Seur_IntentoFallido_SinFechaEnElTexto_ElDiaDelCorreo()
        {
            AnalisisCorreoSeguimiento a = Analizar(Correo(SEUR_REMITENTE, ASUNTO_FALLIDO,
                "Identificador de envío: PV26-58844\nRemitente: Postquam", new DateTime(2026, 11, 25, 18, 0, 0)));
            Assert.AreEqual(EstadoEnvioAgencia.IntentoFallido, a.EstadoEnvio);
            Assert.AreEqual(new DateTime(2026, 11, 25), a.IntentoFallido.Dia);
            Assert.IsNull(a.IntentoFallido.Motivo);
        }

        [TestMethod]
        public void Seur_LosOtrosFormatos_SeReconocenIgual()
        {
            AnalisisCorreoSeguimiento prevista = Analizar(Prevista39());
            Assert.AreEqual(EstadoEnvioAgencia.EnCamino, prevista.EstadoEnvio);
            Assert.AreEqual(VIERNES, prevista.EntregaEstimada.Dia);
            Assert.IsNull(prevista.IntentoFallido);
            Assert.AreEqual("PV26-58844", prevista.Seguimientos.Single().Codigo);

            AnalisisCorreoSeguimiento hoy = Analizar(Hoy43());
            Assert.AreEqual(EstadoEnvioAgencia.EnReparto, hoy.EstadoEnvio);
            Assert.AreEqual(VIERNES, hoy.EntregaEstimada.Dia);
            Assert.IsNull(hoy.IntentoFallido);
        }

        [TestMethod]
        public void NuevoIntento_ElProximoDiaHabil()
        {
            Assert.AreEqual(LUNES, ReglaIntentoEntregaFallido.NuevoIntento(VIERNES, _ => false), "Viernes → lunes");
            Assert.AreEqual(new DateTime(2026, 12, 1), ReglaIntentoEntregaFallido.NuevoIntento(VIERNES, d => d == LUNES), "Con el lunes festivo, el martes");
            Assert.AreEqual(new DateTime(2026, 12, 3), ReglaIntentoEntregaFallido.NuevoIntento(new DateTime(2026, 12, 2), _ => false), "Miércoles → jueves");
            Assert.AreEqual(new DateTime(2026, 12, 9), ReglaIntentoEntregaFallido.NuevoIntento(new DateTime(2026, 12, 7), d => d.Day == 8), "Con la Inmaculada por medio");
        }

        #endregion

        #region El job: la fecha de recepción se retrasa (y solo lo que puso el envío)

        [TestMethod]
        public async Task Job_IntentoFallido_RetrasaAlLunes_ConRastroYFila()
        {
            await Aplicado39();
            ahora = VIERNES.AddHours(17).AddMinutes(10);
            await Pasada(Fallido42());

            Assert.IsTrue(repositorio.Lineas[221026].All(l => l.FechaRecepcion == LUNES), "Del viernes al lunes");
            CorreoSeguimientoFila f42 = Fila(ASUNTO_FALLIDO);
            Assert.AreEqual(nameof(EstadoEnvioAgencia.IntentoFallido), f42.EstadoEnvio);
            Assert.AreEqual(LUNES, f42.EntregaEstimadaDia);
            Assert.AreEqual(OrigenEntregaCorreo.AGENCIA, f42.OrigenEntrega);
            Assert.AreEqual(VIERNES, f42.IntentoFallidoDia);
            Assert.AreEqual("AUSENCIA", f42.MotivoIntentoFallido);
            Assert.AreEqual(new DateTime(2026, 12, 1), f42.DisponibleEstimado);
            Assert.AreEqual(221026, f42.PedidoAplicado);
            PeticionAplicacionFecha rastro = repositorio.Rastros.Last();
            Assert.AreEqual(ReglaIntentoEntregaFallido.ORIGEN, rastro.OrigenFecha);
            Assert.AreEqual(f42.Id, rastro.CorreoIntentoFallido);
            Assert.AreEqual("AUSENCIA", rastro.MotivoIntentoFallido);
            CollectionAssert.AreEqual(new[] { VIERNES }, rastro.SoloRetrasarFechasDelEnvio);
            StringAssert.Contains(RastroAplicacionFecha.Nuevo(rastro, 2, null, null), "\"Motivo\":\"AUSENCIA\"");
            Assert.IsFalse(errores.Any(), string.Join(" | ", errores.Select(e => e.Message)));
        }

        [TestMethod]
        public async Task Job_IntentoFallido_ConFestivoElLunes_AlMartes()
        {
            festivo = d => d == LUNES;
            await Aplicado39();
            ahora = VIERNES.AddHours(17).AddMinutes(10);
            await Pasada(Fallido42());
            Assert.IsTrue(repositorio.Lineas[221026].All(l => l.FechaRecepcion == new DateTime(2026, 12, 1)));
        }

        [TestMethod]
        public async Task Job_IntentoFallido_NoRetrasaUnaFechaPuestaAMano()
        {
            await Aplicado39();
            repositorio.Lineas[221026][1].FechaRecepcion = new DateTime(2026, 11, 26); // alguien la cambió a mano
            ahora = VIERNES.AddHours(17).AddMinutes(10);
            await Pasada(Fallido42());

            Assert.AreEqual(LUNES, repositorio.Lineas[221026][0].FechaRecepcion, "La que puso el envío, se retrasa");
            Assert.AreEqual(new DateTime(2026, 11, 26), repositorio.Lineas[221026][1].FechaRecepcion, "La puesta a mano, no");
        }

        [TestMethod]
        public async Task Job_IntentoFallido_PedidoYaRecibido_NoTocaNada()
        {
            await Aplicado39();
            int aplicaciones = repositorio.LlamadasAplicar;
            repositorio.Recibir(221026, VIERNES);
            ahora = VIERNES.AddHours(17).AddMinutes(10);
            await Pasada(Fallido42());

            Assert.AreEqual(aplicaciones, repositorio.LlamadasAplicar, "Ya llegó: no se pone fecha");
            Assert.IsNull(Fila(ASUNTO_FALLIDO).PedidoAplicado);
        }

        [TestMethod]
        public void Regla_SoloRetrasaLoDelEnvio()
        {
            var lineas = new List<LineaCompraCorreo>
            {
                new LineaCompraCorreo { NumeroOrden = 1, FechaRecepcion = VIERNES },
                new LineaCompraCorreo { NumeroOrden = 2, FechaRecepcion = new DateTime(2026, 11, 26) },
                new LineaCompraCorreo { NumeroOrden = 3, FechaRecepcion = null },
                new LineaCompraCorreo { NumeroOrden = 4, FechaRecepcion = new DateTime(2026, 12, 4) }
            };
            CollectionAssert.AreEqual(new[] { 1, 3, 4 }, ReglaIntentoEntregaFallido.QueSePuedenCambiar(lineas, LUNES, new[] { VIERNES }).Select(l => l.NumeroOrden).ToList());
            var sin = ReglaIntentoEntregaFallido.Filtrar(lineas, new PeticionAplicacionFecha { Fecha = LUNES });
            Assert.AreEqual(4, sin.Cambian.Count, "Sin intento fallido, lo de siempre");
            var con = ReglaIntentoEntregaFallido.Filtrar(lineas, new PeticionAplicacionFecha { Fecha = LUNES, SoloRetrasarFechasDelEnvio = new List<DateTime> { VIERNES } });
            Assert.AreEqual(2, con.Respetadas.Single().NumeroOrden);
            StringAssert.Contains(ReglaIntentoEntregaFallido.TextoRespetadas(1), "Una línea");
        }

        #endregion

        #region Orden de llegada: 16:57 «no hemos podido» y 17:04 «será entregado hoy»

        [TestMethod]
        public async Task Job_ElHoyDeSieteMinutosDespues_NoDejaLaRecepcionEnUnDiaTerminado()
        {
            await Aplicado39();
            ahora = VIERNES.AddHours(17).AddMinutes(1);
            await Pasada(Fallido42());
            ahora = VIERNES.AddHours(17).AddMinutes(30);
            await Pasada(Hoy43());

            Assert.IsTrue(repositorio.Lineas[221026].All(l => l.FechaRecepcion == LUNES), "A las 17:30 el viernes ya ha terminado para el almacén");
            Assert.AreEqual(221026, Fila(ASUNTO_HOY).PedidoAplicado);
            Assert.AreEqual(LUNES, Fila(ASUNTO_HOY).FechaRecepcionAplicada);
        }

        [TestMethod]
        public async Task Job_LosDosEnLaMismaTanda_TambienElLunes()
        {
            await Aplicado39();
            ahora = VIERNES.AddHours(17).AddMinutes(30);
            await Pasada(Fallido42(), Hoy43());
            Assert.IsTrue(repositorio.Lineas[221026].All(l => l.FechaRecepcion == LUNES));
        }

        [TestMethod]
        public async Task Job_ElHoyAntesDelCorte_ElMismoDiaAunAbierto_Manda()
        {
            await Aplicado39();
            ahora = VIERNES.AddHours(9).AddMinutes(10);
            await Pasada(Fallido42(VIERNES.AddHours(9)));
            Assert.IsTrue(repositorio.Lineas[221026].All(l => l.FechaRecepcion == LUNES));
            ahora = VIERNES.AddHours(9).AddMinutes(30);
            await Pasada(Hoy43(VIERNES.AddHours(9).AddMinutes(5)));
            Assert.IsTrue(repositorio.Lineas[221026].All(l => l.FechaRecepcion == VIERNES), "Manda el más reciente: a las 9:30 el viernes sigue abierto");
        }

        [TestMethod]
        public void Regla_UnCorreoPosteriorConUnDiaMasTardio_SiCorrige()
        {
            var fallido = new CorreoSeguimientoFila { Id = 42, Recibido = VIERNES.AddHours(17), Codigo = "PV26-58844", EstadoEnvio = "IntentoFallido", EntregaEstimadaDia = LUNES, OrigenEntrega = "Agencia" };
            var martes = new CorreoSeguimientoFila { Id = 50, Recibido = LUNES.AddHours(8), Codigo = "PV26-58844", EstadoEnvio = "EnCamino", EntregaEstimadaDia = LUNES.AddDays(1), OrigenEntrega = "Agencia" };
            var hoy = new CorreoSeguimientoFila { Id = 43, Recibido = VIERNES.AddHours(17).AddMinutes(4), Codigo = "PV26-58844", EstadoEnvio = "EnReparto", EntregaEstimadaDia = VIERNES, OrigenEntrega = "Agencia" };

            Assert.AreEqual(LUNES.AddDays(1), ReglaFechaRecepcionPorCorreo.Calcular(new[] { fallido, martes }, LUNES), "Una reprogramación posterior manda");
            Assert.AreEqual(LUNES, ReglaFechaRecepcionPorCorreo.Calcular(new[] { fallido, hoy }, VIERNES), "Sin saber si el día sigue abierto, el nuevo intento");
            Assert.AreEqual(ReglaIntentoEntregaFallido.ORIGEN, ReglaFechaRecepcionPorCorreo.Origen(new[] { fallido, hoy }));
            Assert.AreEqual(VIERNES, ReglaFechaRecepcionPorCorreo.Calcular(new[] { fallido, hoy }, VIERNES, null, d => d == VIERNES));
            Assert.AreEqual(OrigenEntregaCorreo.AGENCIA, ReglaFechaRecepcionPorCorreo.Origen(new[] { fallido, hoy }, d => d == VIERNES));
        }

        [TestMethod]
        public void Regla_DiaAunAbierto_HoyLaborableYAntesDelCorte()
        {
            Assert.IsTrue(ReglaIntentoEntregaFallido.DiaAunAbierto(VIERNES.AddHours(10), () => CORTE, _ => false)(VIERNES));
            Assert.IsFalse(ReglaIntentoEntregaFallido.DiaAunAbierto(VIERNES.AddHours(17), () => CORTE, _ => false)(VIERNES), "Pasado el corte");
            Assert.IsFalse(ReglaIntentoEntregaFallido.DiaAunAbierto(LUNES.AddHours(8), () => CORTE, _ => false)(VIERNES), "Otro día");
            Assert.IsFalse(ReglaIntentoEntregaFallido.DiaAunAbierto(VIERNES.AddHours(8), () => CORTE, d => d == VIERNES)(VIERNES), "Festivo");
            Assert.IsFalse(ReglaIntentoEntregaFallido.DiaAunAbierto(VIERNES.AddHours(8), () => throw new InvalidOperationException(), _ => false)(VIERNES), "Sin hora de corte, terminado");
        }

        [TestMethod]
        public void Reenvio_DiceElIntentoFallidoConSuMotivo()
        {
            Assert.AreEqual("intento de entrega fallido el 27/11/2026 (AUSENCIA)", ReglaIntentoEntregaFallido.Texto(VIERNES, "AUSENCIA"));
            Assert.AreEqual("intento de entrega fallido", TextosReenvioCorreoSeguimiento.TextoEstadoEnvio("IntentoFallido"));
            Assert.AreEqual("entregado", TextosReenvioCorreoSeguimiento.TextoEstadoEnvio("Entregado"));
        }

        #endregion

        #region Descarte que se quita cuando hoy es evidente (Carlos 30/11/26)

        /// <summary>El 39 llega sin pedido (aún no existía) y Carlos lo descarta el viernes a las 9:13.</summary>
        private async Task Descartado39()
        {
            ahora = new DateTime(2026, 11, 26, 21, 30, 0);
            await Pasada(Prevista39());
            CorreoSeguimientoFila f39 = Fila(ASUNTO_PREVISTA);
            Assert.IsNull(f39.PedidoAplicado);
            f39.Descartado = true;
            f39.AplicadoPor = "Carlos";
            f39.AplicadoEl = VIERNES.AddHours(9).AddMinutes(13);
        }

        [TestMethod]
        public async Task Descarte_PedidoCreadoDespuesYUnico_SeQuitaYSeAsigna()
        {
            await Descartado39();
            Pedido221026(VIERNES.AddHours(9).AddMinutes(52));
            ahora = VIERNES.AddHours(17).AddMinutes(1);
            await Pasada(Fallido42());

            CorreoSeguimientoFila f39 = Fila(ASUNTO_PREVISTA), f42 = Fila(ASUNTO_FALLIDO);
            Assert.AreEqual(221026, f42.PedidoAplicado);
            Assert.AreEqual(221026, f39.PedidoAplicado, "Todo el envío");
            Assert.AreNotEqual(true, f39.Descartado);
            Assert.AreEqual(ServicioAplicacionCorreosCompras.APLICADO_POR_AUTOMATICO, f42.AplicadoPor);
            Assert.IsTrue(repositorio.Lineas[221026].All(l => l.FechaRecepcion == LUNES));
            Assert.AreEqual(2, repositorio.RastrosDescarteQuitado.Count);
            StringAssert.Contains(repositorio.RastrosDescarteQuitado.First().DescarteQuitado, "27/11/2026 09:13 por Carlos");
            StringAssert.Contains(RastroAplicacionFecha.NuevoDescarte(repositorio.RastrosDescarteQuitado.First()), "221026");
        }

        [TestMethod]
        public async Task Descarte_ConElHoyDeLas1704_TambienSeAsigna()
        {
            await Descartado39();
            Pedido221026(VIERNES.AddHours(9).AddMinutes(52));
            ahora = VIERNES.AddHours(17).AddMinutes(30);
            await Pasada(Fallido42(), Hoy43());
            Assert.IsTrue(repositorio.Correos.All(c => c.PedidoAplicado == 221026));
            Assert.IsTrue(repositorio.Lineas[221026].All(l => l.FechaRecepcion == LUNES));
        }

        [TestMethod]
        public async Task Descarte_ElPedidoYaExistia_SeRespeta()
        {
            await Descartado39();
            Pedido221026(VIERNES.AddHours(9)); // antes de las 9:13: se descartó con él delante
            ahora = VIERNES.AddHours(17).AddMinutes(1);
            await Pasada(Fallido42());

            Assert.IsTrue(Fila(ASUNTO_FALLIDO).Descartado == true, "Hereda el descarte, como siempre");
            Assert.IsNull(Fila(ASUNTO_FALLIDO).PedidoAplicado);
            Assert.IsFalse(repositorio.RastrosDescarteQuitado.Any());
        }

        [TestMethod]
        public async Task Descarte_VariosPedidosNuevos_VuelveAPorAsignarConNota()
        {
            await Descartado39();
            Pedido221026(VIERNES.AddHours(9).AddMinutes(52));
            repositorio.AnadirPedido(221030, "451", "POSTQUAM COSMETIC, S.L.", VIERNES.AddHours(12), new DateTime(2026, 12, 4));
            ahora = VIERNES.AddHours(17).AddMinutes(1);
            await Pasada(Fallido42());

            CorreoSeguimientoFila f42 = Fila(ASUNTO_FALLIDO);
            Assert.AreNotEqual(true, f42.Descartado, "No hereda el descarte en silencio");
            Assert.IsNull(f42.PedidoAplicado);
            PorAsignarCorreosCompraDTO lista = ComprasAgenciasEntradaController.ComponerPorAsignar(await repositorio.LeerCorreos(ahora.AddDays(-17)),
                await repositorio.LeerPedidosEnAire("1"), ahora.Date.AddDays(-7), ahora.Date);
            EnvioPorAsignarDTO envio = lista.Envios.Single();
            StringAssert.Contains(envio.Explicacion, "Se descartó el 27/11/2026 09:13 por Carlos; desde entonces hay pedidos de ese proveedor: 221026, 221030.");
        }

        [TestMethod]
        public void Descarte_ConRemitenteIgnorado_SeRespeta()
        {
            var descartado = new CorreoSeguimientoFila
            {
                Id = 39, Recibido = VIERNES.AddHours(-3), Codigo = "PV26-58844", RemitenteDireccion = SEUR_REMITENTE, Descartado = true,
                AplicadoPor = "Carlos", AplicadoEl = VIERNES.AddHours(9)
            };
            var nuevo = new CorreoSeguimientoFila
            {
                Id = 42, Recibido = VIERNES.AddHours(17), Codigo = "PV26-58844", RemitenteDireccion = SEUR_REMITENTE,
                PedidosCandidatos = AsignadorPedidosCompra.Serializar(new List<CandidatoPedidoCompra> { new CandidatoPedidoCompra { Empresa = "1", Pedido = 221026, Proveedor = "451", Motivo = "RemitentePaquete" } })
            };
            var enAire = new List<PedidoCompraEnAire> { new PedidoCompraEnAire { Empresa = "1", Pedido = 221026, Proveedor = "451", FechaEnvio = VIERNES.AddHours(10) } };
            DecisionEnvio decision = MismoEnvio.Decidir(new[] { descartado, nuevo });

            Assert.AreEqual(DecisionDescarteEnvio.Quitar, ReglaDescarteEnvio.Decidir(decision, enAire).Decision);
            Assert.AreEqual(DecisionDescarteEnvio.Respetar, ReglaDescarteEnvio.Decidir(decision, enAire, d => d == SEUR_REMITENTE).Decision);
            Assert.AreEqual(DecisionDescarteEnvio.Respetar, ReglaDescarteEnvio.Decidir(decision, new List<PedidoCompraEnAire>()).Decision, "Ya no está en el aire");
            Assert.AreEqual(DecisionDescarteEnvio.Respetar, ReglaDescarteEnvio.Decidir(decision, null).Decision, "Sin saber los pedidos");
        }

        #endregion

        #region GLS: «está en camino» y «ya está en reparto» (envío 1386807225 de ALBI LINE, pedido 220956)

        internal const string GLS_REMITENTE = "no-reply@gls-spain.com";
        internal const string GLS_ASUNTO_CAMINO = "Tu envío 1386807225 de ALBI LINE está en camino.";
        internal const string GLS_TEXTO_CAMINO = "Tu pedido 11238 de ALBI LINE con Nº de seguimiento GLS 1386807225 está en camino.\n" +
            "Te lo entregaremos, como máximo, el 02/12/2026.";
        internal const string GLS_ASUNTO_REPARTO = "Hoy prevemos entregar tu envío de ALBI LINE";
        internal const string GLS_TEXTO_REPARTO = "¡Hola Nueva Vision S.a.!\n" +
            "Tu pedido 11238 de ALBI LINE con Nº de seguimiento GLS 1386807225 ya está en reparto.\n" +
            "¿A qué hora llegará mi envío?\n" +
            "Seguimiento en tiempo real\n" +
            "Datos destino\n" +
            "C/ Rio Tiétar, 11 ( Pol.ind.los Nogales ), 28110, Algete.\n" +
            "Si no vas a estar en casa, te lo hacemos fácil.\n" +
            "Recoge tu envío en un GLS Point\n" +
            "LA PERCHITA DE NONI\nMAYOR 16 LOCAL B 28110 ALGETE\nLunes: De 10:00:00 a 15:00:00 - De 17:00:00 a 20:00:00\nSábado: De 10:00:00 a 14:00:00";

        [TestMethod]
        public void Gls_EnCamino_LaFechaYElEstado()
        {
            AnalisisCorreoSeguimiento a = Analizar(Correo(GLS_REMITENTE, GLS_ASUNTO_CAMINO, GLS_TEXTO_CAMINO, new DateTime(2026, 11, 27, 20, 13, 0)));
            Assert.AreEqual("GLS", a.Agencia);
            Assert.AreEqual("1386807225", a.Seguimientos.First().Codigo);
            Assert.AreEqual(EstadoEnvioAgencia.EnCamino, a.EstadoEnvio);
            Assert.AreEqual(new DateTime(2026, 12, 2), a.EntregaEstimada.Dia);
        }

        [TestMethod]
        public void Gls_EnReparto_ElDiaDelCorreo_SinTomarLosHorariosDelGlsPoint()
        {
            AnalisisCorreoSeguimiento a = Analizar(Correo(GLS_REMITENTE, GLS_ASUNTO_REPARTO, GLS_TEXTO_REPARTO, LUNES.AddHours(9)));
            Assert.IsTrue(a.Guardar);
            Assert.AreEqual("GLS", a.Agencia);
            Assert.AreEqual("1386807225", a.Seguimientos.First().Codigo);
            Assert.AreEqual(EstadoEnvioAgencia.EnReparto, a.EstadoEnvio);
            Assert.AreEqual(LUNES, a.EntregaEstimada.Dia);
            Assert.IsNull(a.EntregaEstimada.Desde);
            Assert.IsNull(a.EntregaEstimada.Hasta);
            Assert.AreEqual(OrigenEntregaCorreo.AGENCIA, a.OrigenEntrega);

            AnalisisCorreoSeguimiento soloAsunto = Analizar(Correo(GLS_REMITENTE, GLS_ASUNTO_REPARTO, "Recoge tu envío en un GLS Point\nNº de seguimiento GLS 1386807225", LUNES.AddHours(9)));
            Assert.AreEqual(EstadoEnvioAgencia.EnReparto, soloAsunto.EstadoEnvio);
            Assert.AreEqual(LUNES, soloAsunto.EntregaEstimada.Dia);
        }

        [TestMethod]
        public async Task Gls_Job_ElRepartoAdelantaLaRecepcionAHoy()
        {
            repositorio.AnadirPedido(220956, "300", "ALBI LINE, S.L.", new DateTime(2026, 11, 20), new DateTime(2026, 12, 4));
            ahora = new DateTime(2026, 11, 27, 20, 30, 0);
            await Pasada(Correo(GLS_REMITENTE, GLS_ASUNTO_CAMINO, "Pedido 220956. " + GLS_TEXTO_CAMINO, new DateTime(2026, 11, 27, 20, 13, 0)));
            Assert.AreEqual(new DateTime(2026, 12, 2), repositorio.Lineas[220956].Single().FechaRecepcion);
            Assert.AreEqual(nameof(EstadoEnvioAgencia.EnCamino), Fila(GLS_ASUNTO_CAMINO).EstadoEnvio);

            ahora = LUNES.AddHours(9).AddMinutes(30);
            await Pasada(Correo(GLS_REMITENTE, GLS_ASUNTO_REPARTO, GLS_TEXTO_REPARTO, LUNES.AddHours(9)));
            Assert.AreEqual(LUNES, repositorio.Lineas[220956].Single().FechaRecepcion, "Llega hoy: se adelanta del 02/12 al 30/11");
            Assert.AreEqual(nameof(EstadoEnvioAgencia.EnReparto), Fila(GLS_ASUNTO_REPARTO).EstadoEnvio);
            Assert.AreEqual(LUNES, Fila(GLS_ASUNTO_REPARTO).EntregaEstimadaDia);
        }

        #endregion

        #region Avisos del propio Nesto (correo Id 46)

        [TestMethod]
        public void Nesto_ElAvisoDeFechasVencidas_NoEsUnSeguimiento()
        {
            AnalisisCorreoSeguimiento a = Analizar(Correo(CorreoDelSistema.REMITENTE, ASUNTO_VENCIDAS, TEXTO_VENCIDAS, LUNES.AddHours(8)));
            Assert.IsFalse(a.Guardar);
            Assert.IsTrue(a.DelSistema);
            Assert.IsNull(a.AgenciaSinReconocer);
            Assert.IsFalse(a.Seguimientos.Any());
        }

        [TestMethod]
        public void Nesto_NuestroAvisoReenviadoPorUnaPersona_TampocoUnaAgenciaReenviada_Si()
        {
            string reenvioNuestro = "---------- Mensaje reenviado ---------\nDe: Nesto - Nueva Visión <nesto@nuevavision.es>\nAsunto: " + ASUNTO_VENCIDAS + "\n\n" + TEXTO_VENCIDAS;
            Assert.IsTrue(Analizar(Correo("carlosadrian@nuevavision.es", "RV: algo", reenvioNuestro, LUNES.AddHours(9))).DelSistema);
            Assert.IsTrue(Analizar(Correo("manuelrodriguez@nuevavision.es", "RE: " + ASUNTO_VENCIDAS, "Mirad esto", LUNES.AddHours(9))).DelSistema, "Por el asunto");

            string reenvioUps = "---------- Mensaje reenviado ---------\nDe: UPS <pkginfo@ups.com>\nAsunto: Tu paquete está de camino\n\n" +
                CorreosSeguimientoIntermediariosTests.UPS_ESTIMADA;
            AnalisisCorreoSeguimiento ups = Analizar(Correo("santiagocampillo@nuevavision.es", "RV: Tu paquete está de camino", reenvioUps, new DateTime(2026, 11, 12, 9, 0, 0)));
            Assert.IsFalse(ups.DelSistema);
            Assert.IsTrue(ups.Guardar, "Lo que reenvía Compras desde su dirección sigue valiendo");
            Assert.AreEqual("UPS", ups.Agencia);
        }

        [TestMethod]
        public async Task Nesto_Job_ElAvisoNoSeGuardaNiTocaLaFechaDelEnvioDeDhl()
        {
            repositorio.AnadirPedido(220993, "65", "MAYSTAR S.L", new DateTime(2026, 11, 20), LUNES);
            repositorio.Correos.Add(new CorreoSeguimientoFila
            {
                Id = 41, MensajeId = "dhl-41", Recibido = new DateTime(2026, 11, 26, 10, 0, 0), FechaCaptura = new DateTime(2026, 11, 26, 10, 0, 0),
                RemitenteDireccion = "noreply@dhl.com", Agencia = "DHL", Codigo = "4313144860", EmpresaAplicada = "1", PedidoAplicado = 220993,
                FechaRecepcionAplicada = new DateTime(2026, 11, 27)
            });
            ahora = LUNES.AddHours(8).AddMinutes(30);
            await Pasada(Correo(CorreoDelSistema.REMITENTE, ASUNTO_VENCIDAS, TEXTO_VENCIDAS, LUNES.AddHours(8)));

            Assert.AreEqual(1, repositorio.Correos.Count, "No se guarda");
            Assert.AreEqual(0, repositorio.LlamadasAplicar);
            Assert.IsTrue(repositorio.Lineas[220993].All(l => l.FechaRecepcion == LUNES), "El 30/11 del job de vencidas sigue");
        }

        [TestMethod]
        public void Nesto_UnAvisoYaGuardado_NoEntraEnElEnvio()
        {
            var dhl = new CorreoSeguimientoFila { Id = 41, Recibido = new DateTime(2026, 11, 26, 10, 0, 0), Agencia = "DHL", Codigo = "4313144860", EmpresaAplicada = "1", PedidoAplicado = 220993 };
            var nuestro = new CorreoSeguimientoFila { Id = 46, Recibido = LUNES.AddHours(8), RemitenteDireccion = CorreoDelSistema.REMITENTE, Asunto = ASUNTO_VENCIDAS, Codigo = "4313144860" };

            Assert.AreEqual(1, MismoEnvio.Grupo(dhl, new[] { dhl, nuestro }).Count);
            Assert.IsFalse(MismoEnvio.Agrupar(new[] { dhl, nuestro }).SelectMany(g => g).Contains(nuestro));
            // Por qué salió el 02/12: sin entrega estimada en ningún correo, manda el más reciente (el 46, sin agencia: 48 h desde el 30/11 8:00)
            Assert.AreEqual(new DateTime(2026, 12, 2), PlazoAgenciaEntrada.DiaDeLlegada(nuestro.Recibido, (string)null));
            Assert.AreEqual(new DateTime(2026, 11, 27), ReglaFechaRecepcionPorCorreo.Calcular(MismoEnvio.Grupo(dhl, new[] { dhl, nuestro }), new DateTime(2026, 11, 26)),
                "Ahora, sin el 46: DHL, recibido + 24 h");
        }

        #endregion
    }
}
