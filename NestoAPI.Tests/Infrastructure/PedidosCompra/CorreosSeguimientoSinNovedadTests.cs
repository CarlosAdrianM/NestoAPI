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
    /// 30/11/26 (Carlos): un correo posterior SIN fecha no vuelve a empujar la llegada. Caso real: envío DHL 4313144860, pedido de compra
    /// 220993. El correo 41 (26/11 19:56, «DHL - Notificación de Entrega», sin entrega estimada) se aplicó con recepción 27/11; #865 lo
    /// recalculó al 30/11 a las 8:00; a las 8:00 entró otro correo del envío sin fecha (el 46) y a las 8:30 la recepción pasó al 02/12
    /// (30/11 8:00 + 48 h «sin agencia»).
    /// </summary>
    [TestClass]
    public class CorreosSeguimientoSinNovedadTests
    {
        private const string CODIGO = "4313144860";
        private const int PEDIDO = 220993;
        private static readonly DateTime RECIBIDO_41 = new DateTime(2026, 11, 26, 19, 56, 0);
        private static readonly DateTime RECIBIDO_46 = new DateTime(2026, 11, 30, 8, 0, 0);
        private static readonly DateTime DIA_27 = new DateTime(2026, 11, 27);
        private static readonly DateTime HOY = new DateTime(2026, 11, 30);
        private static readonly DateTime DIA_02 = new DateTime(2026, 12, 2);

        private RepositorioCorreosSeguimientoEnMemoria repositorio;
        private List<string> promesas;
        private List<Exception> errores;

        [TestInitialize]
        public void Preparar()
        {
            repositorio = new RepositorioCorreosSeguimientoEnMemoria();
            promesas = new List<string>();
            errores = new List<Exception>();
        }

        private static CorreoSeguimientoFila Fila(int id, DateTime recibido, string agencia, string codigo = CODIGO) => new CorreoSeguimientoFila
        {
            Id = id, MensajeId = "<sn" + id + "@ejemplo.test>", Recibido = recibido, Agencia = agencia, Codigo = codigo,
            RemitenteDireccion = "noreply@dhl.com", Asunto = "DHL - Notificación de Entrega"
        };

        private ServicioAplicacionCorreosCompras Aplicacion(DateTime ahora) => new ServicioAplicacionCorreosCompras(repositorio, () => true,
            A.Fake<IAvisadorCorreosPorAsignar>(), (empresa, productos, descripcion, causas) => promesas.AddRange(productos), () => ahora, errores.Add,
            _ => false, () => new TimeSpan(11, 0, 0));

        /// <summary>El 220993 en el aire con sus dos líneas a <paramref name="fechaLineas"/> y el correo 41 de DHL ya aplicado con el 27/11.</summary>
        private void Aplicado41(DateTime fechaLineas)
        {
            repositorio.AnadirPedido(PEDIDO, "128", "MAYSTAR, S.L.", new DateTime(2026, 11, 24, 10, 0, 0), fechaLineas, fechaLineas);
            CorreoSeguimientoFila f41 = Fila(41, RECIBIDO_41, "DHL");
            _ = repositorio.Insertar(f41).Result;
            CorreoSeguimientoFila guardado = repositorio.Correos.Single();
            guardado.PedidosCandidatos = AsignadorPedidosCompra.Serializar(new List<CandidatoPedidoCompra>
            {
                new CandidatoPedidoCompra { Empresa = "1", Pedido = PEDIDO, Proveedor = "128", Motivo = "ControlPendientes" }
            });
            guardado.EmpresaAplicada = "1";
            guardado.PedidoAplicado = PEDIDO;
            guardado.FechaRecepcionAplicada = DIA_27;
            guardado.AplicadoEl = RECIBIDO_41.AddMinutes(10);
            guardado.AplicadoPor = ServicioAplicacionCorreosCompras.APLICADO_POR_AUTOMATICO;
        }

        /// <summary>Guarda <paramref name="nueva"/> y pasa el job sobre ella a esa hora.</summary>
        private async Task<ResultadoCorreoGuardado> Llega(CorreoSeguimientoFila nueva, DateTime ahora)
        {
            Assert.IsTrue(await repositorio.Insertar(nueva));
            Dictionary<string, ResultadoCorreoGuardado> desenlaces = await Aplicacion(ahora).AlGuardar(new[] { nueva });
            Assert.AreEqual(0, errores.Count, string.Join(" | ", errores.Select(e => e.Message)));
            return desenlaces[nueva.MensajeId];
        }

        #region La regla: el plazo desde el primer correo

        [TestMethod]
        public void Caso220993_SinFechaEnElEnvio_ElPlazoSeCuentaDesdeElPrimerCorreo_NoDesdeElUltimo()
        {
            var envio = new List<CorreoSeguimientoFila> { Fila(41, RECIBIDO_41, "DHL"), Fila(46, RECIBIDO_46, null) };

            Assert.AreEqual(DIA_27, ReglaFechaRecepcionPorCorreo.DiaDeLlegada(envio), "26/11 19:56 + 24 h de DHL = 27/11 (antes, 30/11 8:00 + 48 h = 02/12)");
            Assert.AreEqual(HOY, ReglaFechaRecepcionPorCorreo.Calcular(envio, HOY), "Con el suelo de hoy, el 30/11: nunca el 02/12");
            Assert.AreEqual(ReglaFechaRecepcionPorCorreo.ORIGEN_HORAS, ReglaFechaRecepcionPorCorreo.Origen(envio));
        }

        [TestMethod]
        public void SinFecha_LaAgenciaEsLaPrimeraConocidaDelBulto()
        {
            // El primero sin agencia (48 h) y el segundo de DHL (24 h): manda el primero con las horas de DHL
            var envio = new List<CorreoSeguimientoFila> { Fila(1, RECIBIDO_41, null), Fila(2, RECIBIDO_41.AddHours(2), "DHL") };
            Assert.AreEqual(DIA_27, ReglaFechaRecepcionPorCorreo.DiaDeLlegada(envio));

            // Sin ninguna conocida, 48 h desde el primero
            // 22/12/26: el plazo da el sábado 28/11 y Algete no recibe en sábado: lunes 30/11
            Assert.AreEqual(new DateTime(2026, 11, 30), ReglaFechaRecepcionPorCorreo.DiaDeLlegada(new[] { Fila(3, RECIBIDO_41, null), Fila(4, RECIBIDO_46, null) }));
        }

        [TestMethod]
        public void SinFecha_VariosBultos_MandaElQueLlegaMasTarde_CadaUnoDesdeSuPrimerCorreo()
        {
            var envio = new List<CorreoSeguimientoFila>
            {
                Fila(1, RECIBIDO_41, "DHL", "4313144111"),
                Fila(2, RECIBIDO_41.AddDays(2), "DHL", "4313144111"), // el mismo bulto otra vez: no cuenta
                Fila(3, RECIBIDO_41.AddDays(1), "DHL", "4313144222")  // otro bulto que salió un día después
            };
            // 22/12/26: sábado 28/11 → lunes 30/11 (Algete no recibe en sábado)
            Assert.AreEqual(new DateTime(2026, 11, 30), ReglaFechaRecepcionPorCorreo.DiaDeLlegada(envio));
        }

        [TestMethod]
        public void ConFechaEnAlgunBulto_MandaLaFecha_ComoSiempre()
        {
            CorreoSeguimientoFila conFecha = Fila(46, RECIBIDO_46, "DHL");
            conFecha.EntregaEstimadaDia = DIA_02;
            conFecha.OrigenEntrega = OrigenEntregaCorreo.AGENCIA;
            Assert.AreEqual(DIA_02, ReglaFechaRecepcionPorCorreo.DiaDeLlegada(new[] { Fila(41, RECIBIDO_41, "DHL"), conFecha }));
        }

        #endregion

        #region La regla: qué aporta un correo nuevo de un envío ya aplicado

        private static CorreoSeguimientoFila Aplicada() => new CorreoSeguimientoFila
        {
            Id = 41, Recibido = RECIBIDO_41, Agencia = "DHL", Codigo = CODIGO, EmpresaAplicada = "1  ", PedidoAplicado = PEDIDO, FechaRecepcionAplicada = DIA_27
        };

        [TestMethod]
        public void NoMueve_SinFechaNiEstadoNiBultoNuevo()
        {
            CorreoSeguimientoFila nueva = Fila(46, RECIBIDO_46, "DHL");
            Assert.IsTrue(ReglaCorreoSinNovedad.NoMueve(new[] { Aplicada(), nueva }, new[] { nueva }, "1", PEDIDO));
        }

        [TestMethod]
        public void NoMueve_UnEnCaminoSinDia_TampocoAporta()
        {
            CorreoSeguimientoFila enCamino = Fila(46, RECIBIDO_46, "DHL");
            enCamino.EstadoEnvio = nameof(EstadoEnvioAgencia.EnCamino);
            Assert.IsTrue(ReglaCorreoSinNovedad.NoMueve(new[] { Aplicada(), enCamino }, new[] { enCamino }, "1", PEDIDO));
        }

        [TestMethod]
        public void Mueve_ConEntregaEstimada_IntentoFallido_Entregado_OBultoNuevo()
        {
            CorreoSeguimientoFila conFecha = Fila(46, RECIBIDO_46, "DHL");
            conFecha.EntregaEstimadaDia = DIA_02;
            Assert.IsFalse(ReglaCorreoSinNovedad.NoMueve(new[] { Aplicada(), conFecha }, new[] { conFecha }, "1", PEDIDO), "Con entrega estimada");

            CorreoSeguimientoFila fallido = Fila(47, RECIBIDO_46, "DHL");
            fallido.EstadoEnvio = nameof(EstadoEnvioAgencia.IntentoFallido);
            Assert.IsFalse(ReglaCorreoSinNovedad.NoMueve(new[] { Aplicada(), fallido }, new[] { fallido }, "1", PEDIDO), "Intento fallido");

            CorreoSeguimientoFila entregado = Fila(48, RECIBIDO_46, "DHL");
            entregado.EstadoEnvio = nameof(EstadoEnvioAgencia.Entregado);
            Assert.IsFalse(ReglaCorreoSinNovedad.NoMueve(new[] { Aplicada(), entregado }, new[] { entregado }, "1", PEDIDO), "Entregado");

            CorreoSeguimientoFila otroBulto = Fila(49, RECIBIDO_46, "DHL");
            otroBulto.Seguimientos = "[{\"Codigo\":\"" + CODIGO + "\"},{\"Codigo\":\"4313144999\"}]";
            Assert.IsFalse(ReglaCorreoSinNovedad.NoMueve(new[] { Aplicada(), otroBulto }, new[] { otroBulto }, "1", PEDIDO), "Un bulto que no se conocía");
        }

        [TestMethod]
        public void Mueve_SiElEnvioNoEstabaAplicadoAEsePedido()
        {
            CorreoSeguimientoFila nueva = Fila(46, RECIBIDO_46, "DHL");
            Assert.IsFalse(ReglaCorreoSinNovedad.NoMueve(new[] { nueva }, new[] { nueva }, "1", PEDIDO), "Primera vez: lo de siempre");
            Assert.IsFalse(ReglaCorreoSinNovedad.NoMueve(new[] { Aplicada(), nueva }, new[] { nueva }, "1", 220000), "Aplicado a otro pedido");
        }

        #endregion

        #region El job, de punta a punta

        [TestMethod]
        public async Task Caso220993_CorreoSinFecha_NoPasaLaRecepcionAl02()
        {
            Aplicado41(HOY); // el 27/11 que puso el 41, recalculado al 30/11 por #865 a las 8:00

            ResultadoCorreoGuardado r = await Llega(Fila(46, RECIBIDO_46, "DHL"), RECIBIDO_46.AddMinutes(30));

            Assert.IsTrue(repositorio.Lineas[PEDIDO].All(l => l.FechaRecepcion == HOY), "Sigue el 30/11: nunca el 02/12");
            Assert.AreEqual(DesenlaceCorreoSeguimiento.SinNovedad, r.Desenlace);
            Assert.AreEqual(PEDIDO, r.Pedido);
            Assert.AreEqual(0, repositorio.Rastros.Count, "Ni UPDATE ni rastro");
            Assert.AreEqual(0, repositorio.LlamadasAplicar);
            Assert.AreEqual(0, promesas.Count);
            Assert.IsNull(repositorio.Correos.Last().PedidoAplicado, "El correo sin novedad queda sin aplicar (cuenta en el envío)");
            StringAssert.Contains(TextosReenvioCorreoSeguimiento.QueSeHaHecho(r), "se mantiene la fecha que tiene");
        }

        [TestMethod]
        public async Task CorreoSinFecha_RespetaUnaFechaPuestaAMano()
        {
            DateTime aMano = new DateTime(2026, 12, 4);
            Aplicado41(aMano);

            ResultadoCorreoGuardado r = await Llega(Fila(46, RECIBIDO_46, "DHL"), RECIBIDO_46.AddMinutes(30));

            Assert.IsTrue(repositorio.Lineas[PEDIDO].All(l => l.FechaRecepcion == aMano));
            Assert.AreEqual(DesenlaceCorreoSeguimiento.SinNovedad, r.Desenlace);
        }

        [TestMethod]
        public async Task CorreoConEntregaEstimada_SiMueveLaFecha_ConRastroYPromesa()
        {
            Aplicado41(HOY);
            CorreoSeguimientoFila conFecha = Fila(46, RECIBIDO_46, "DHL");
            conFecha.EntregaEstimadaDia = DIA_02;
            conFecha.OrigenEntrega = OrigenEntregaCorreo.AGENCIA;

            ResultadoCorreoGuardado r = await Llega(conFecha, RECIBIDO_46.AddMinutes(30));

            Assert.IsTrue(repositorio.Lineas[PEDIDO].All(l => l.FechaRecepcion == DIA_02), "Lo dice la agencia: el 02/12");
            Assert.AreEqual(DesenlaceCorreoSeguimiento.FechaCambiada, r.Desenlace);
            Assert.AreEqual(1, repositorio.Rastros.Count);
            Assert.AreEqual(2, promesas.Count, "Retrasa: promesa en riesgo de sus dos productos");
            Assert.AreEqual(PEDIDO, repositorio.Correos.Last().PedidoAplicado);
        }

        [TestMethod]
        public async Task SinNovedad_YLuegoUnoConFecha_SeAplicanLosDos()
        {
            Aplicado41(HOY);
            _ = await Llega(Fila(46, RECIBIDO_46, "DHL"), RECIBIDO_46.AddMinutes(30));
            CorreoSeguimientoFila conFecha = Fila(47, RECIBIDO_46.AddHours(2), "DHL");
            conFecha.EntregaEstimadaDia = new DateTime(2026, 12, 1);
            conFecha.OrigenEntrega = OrigenEntregaCorreo.AGENCIA;

            _ = await Llega(conFecha, RECIBIDO_46.AddHours(2).AddMinutes(5));

            Assert.IsTrue(repositorio.Lineas[PEDIDO].All(l => l.FechaRecepcion == new DateTime(2026, 12, 1)));
            Assert.IsTrue(repositorio.Correos.All(c => c.PedidoAplicado == PEDIDO), "El que no aportaba se aplica con el siguiente");
        }

        [TestMethod]
        public async Task PrimeraVezSinFecha_SeAplicaComoSiempre()
        {
            repositorio.AnadirPedido(PEDIDO, "128", "MAYSTAR, S.L.", new DateTime(2026, 11, 24, 10, 0, 0), new DateTime(2026, 12, 10));
            CorreoSeguimientoFila primero = Fila(46, RECIBIDO_46, "DHL");
            primero.PedidosCandidatos = AsignadorPedidosCompra.Serializar(new List<CandidatoPedidoCompra>
            {
                new CandidatoPedidoCompra { Empresa = "1", Pedido = PEDIDO, Proveedor = "128", Motivo = "NumeroPedido" }
            });

            ResultadoCorreoGuardado r = await Llega(primero, RECIBIDO_46.AddMinutes(30));

            Assert.AreEqual(DesenlaceCorreoSeguimiento.FechaCambiada, r.Desenlace);
            Assert.IsTrue(repositorio.Lineas[PEDIDO].All(l => l.FechaRecepcion == new DateTime(2026, 12, 1)), "30/11 8:00 + 24 h de DHL");
        }

        #endregion

        // Carlos 22/12/26 (Tevian → 221050): el correo del 22/12 decía «a partir de mañana» y salía el 24/12, Nochebuena, con el almacén
        // cerrado (festivo de empresa); el 25 es festivo y el 26 y 27, fin de semana: hasta el lunes 28 no se puede recibir.
        [TestMethod]
        public void LlegadaPrevistaEnDiaCerrado_PasaAlSiguienteLaborableDeAlgete()
        {
            Func<DateTime, bool> festivos = d => d == new DateTime(2026, 12, 24) || d == new DateTime(2026, 12, 25);

            Assert.AreEqual(new DateTime(2026, 12, 28), ReglaFechaRecepcionPorCorreo.DiaQueSeRecibe(new DateTime(2026, 12, 24), festivos));
            Assert.AreEqual(new DateTime(2026, 12, 23), ReglaFechaRecepcionPorCorreo.DiaQueSeRecibe(new DateTime(2026, 12, 23), festivos), "un laborable no se mueve");
            Assert.AreEqual(new DateTime(2026, 12, 28), ReglaFechaRecepcionPorCorreo.DiaQueSeRecibe(new DateTime(2026, 12, 26)), "sin festivos, al menos los fines de semana");

            CorreoSeguimientoFila aviso = Fila(1, new DateTime(2026, 12, 22, 10, 17, 0), null);
            aviso.EntregaEstimadaDia = new DateTime(2026, 12, 24);
            Assert.AreEqual(new DateTime(2026, 12, 28), ReglaFechaRecepcionPorCorreo.DiaDeLlegada(new[] { aviso }, festivos));
            Assert.AreEqual(new DateTime(2026, 12, 28), ReglaFechaRecepcionPorCorreo.Calcular(new[] { aviso }, new DateTime(2026, 12, 22), festivos));
        }    }
}
