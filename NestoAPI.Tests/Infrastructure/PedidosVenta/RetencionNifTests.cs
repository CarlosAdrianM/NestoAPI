using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Controllers;
using NestoAPI.Infraestructure.Clientes;
using NestoAPI.Infraestructure.Clientes.Embudo;
using NestoAPI.Infraestructure.Eventos;
using NestoAPI.Infraestructure.PedidosVenta.Retencion;
using NestoAPI.Models;
using NestoAPI.Models.Picking;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Security.Principal;
using System.Threading.Tasks;
using System.Web.Http;
using System.Web.Http.Results;

namespace NestoAPI.Tests.Infrastructure.PedidosVenta
{
    /// <summary>Retención de pedidos por NIF incorrecto (Carlos, 16/12/26).</summary>
    [TestClass]
    public class RetencionNifTests
    {
        private const string NIF_MALO = "12345678A";
        private IRepositorioPedidosRetenidos repositorio;
        private ILectorEstadoNifClientes lector;
        private List<Exception> registrados;

        [TestInitialize]
        public void Inicializar()
        {
            repositorio = A.Fake<IRepositorioPedidosRetenidos>();
            lector = A.Fake<ILectorEstadoNifClientes>();
            registrados = new List<Exception>();
            _ = A.CallTo(() => repositorio.TablaExiste()).Returns(true);
            _ = A.CallTo(() => repositorio.LeerActiva(A<string>._, A<int>._)).Returns((RetencionPedidoDTO)null);
        }

        [TestCleanup]
        public void Limpiar()
        {
            InterruptorRetencionNif.LeerSustituto = null;
            RetencionNifPicking.CrearLector = null;
            RetencionNifPicking.Interruptor = null;
            RetencionNifPicking.Retener = null;
            RetencionNifCursos.LeerEstado = null;
            RetencionNifCursos.Interruptor = null;
            RetencionNifJobsService.EncolarSustituto = null;
        }

        private static ResultadoValidacionNif Incorrecto(string nif = NIF_MALO) =>
            new ResultadoValidacionNif { Estado = EstadoValidacionNif.Incorrecto, Nif = nif, ResultadoAeat = "NO IDENTIFICADO" };

        private static CabeceraPedidoRetencion Cabecera(int pedido = 930001, string cliente = "15000", string iva = "G21",
            bool notaEntrega = false, bool quedaPendiente = true, decimal? importe = 100M, byte? modo = 1) => new CabeceraPedidoRetencion
            {
                Empresa = "1",
                Pedido = pedido,
                Cliente = cliente,
                Iva = iva,
                NotaEntrega = notaEntrega,
                QuedaPendiente = quedaPendiente,
                ImportePendiente = importe,
                ModoServicio = modo
            };

        private ServicioRetencionNif Servicio(bool encendido = true, bool transaccionDeFuera = false, Action<string, int> alConfirmar = null)
        {
            var servicio = new ServicioRetencionNif(repositorio, lector, () => encendido, () => new DateTime(2026, 12, 16, 10, 0, 0),
                ex => registrados.Add(ex), avisarAlmacen: (r, c, p) => Task.CompletedTask)
            {
                HayTransaccionDeFuera = () => transaccionDeFuera,
                RetenerAlConfirmarSustituto = alConfirmar
            };
            return servicio;
        }

        private static DatosRetencionNif Datos(Action<DatosRetencionNif> cambiar = null)
        {
            var datos = new DatosRetencionNif
            {
                InterruptorEncendido = true,
                EstadoNif = EstadoValidacionNif.Incorrecto,
                Empresa = "1",
                Cliente = "15000",
                Iva = "G21",
                QuedaPendiente = true
            };
            cambiar?.Invoke(datos);
            return datos;
        }

        #region Interruptor y regla

        [TestMethod]
        public void Interruptor_SoloUnoEnciende_SinFilaApagado()
        {
            Assert.IsTrue(InterruptorRetencionNif.Interpretar("1"));
            Assert.IsTrue(InterruptorRetencionNif.Interpretar(" 1 "));
            Assert.IsFalse(InterruptorRetencionNif.Interpretar(null));
            Assert.IsFalse(InterruptorRetencionNif.Interpretar(""));
            Assert.IsFalse(InterruptorRetencionNif.Interpretar("0"));
            Assert.IsFalse(InterruptorRetencionNif.Interpretar("Sí"));
        }

        [TestMethod]
        public void Interruptor_SiNoSePuedeLeer_Apagado()
        {
            InterruptorRetencionNif.LeerSustituto = () => throw new InvalidOperationException("sin BD");
            Assert.IsFalse(InterruptorRetencionNif.Encendido());
            InterruptorRetencionNif.LeerSustituto = () => "1";
            Assert.IsTrue(InterruptorRetencionNif.Encendido());
        }

        [TestMethod]
        public void Regla_NifIncorrectoConTodoEnRegla_Retiene()
        {
            Assert.IsTrue(ReglaRetencionNif.DebeRetener(Datos()));
        }

        [TestMethod]
        public void Regla_NoRetieneEnNingunaDeLasExcepciones()
        {
            Assert.IsFalse(ReglaRetencionNif.DebeRetener(null));
            Assert.IsFalse(ReglaRetencionNif.DebeRetener(Datos(d => d.InterruptorEncendido = false)), "interruptor apagado");
            Assert.IsFalse(ReglaRetencionNif.DebeRetener(Datos(d => d.EstadoNif = EstadoValidacionNif.SinValidar)), "sin validar (AEAT caída)");
            Assert.IsFalse(ReglaRetencionNif.DebeRetener(Datos(d => d.EstadoNif = EstadoValidacionNif.Correcto)));
            Assert.IsFalse(ReglaRetencionNif.DebeRetener(Datos(d => d.EstadoNif = EstadoValidacionNif.Extranjero)), "extranjero");
            Assert.IsFalse(ReglaRetencionNif.DebeRetener(Datos(d => d.EstadoNif = null)));
            Assert.IsFalse(ReglaRetencionNif.DebeRetener(Datos(d => d.Cliente = "9500")), "factura simplificada");
            Assert.IsFalse(ReglaRetencionNif.DebeRetener(Datos(d => d.Empresa = "3")), "empresa espejo");
            Assert.IsFalse(ReglaRetencionNif.DebeRetener(Datos(d => d.Iva = null)), "sin IVA: acaba en la espejo");
            Assert.IsFalse(ReglaRetencionNif.DebeRetener(Datos(d => d.NotaEntrega = true)), "nota de entrega");
            Assert.IsFalse(ReglaRetencionNif.DebeRetener(Datos(d => d.Presupuesto = true)), "presupuesto");
            Assert.IsFalse(ReglaRetencionNif.DebeRetener(Datos(d => d.QuedaPendiente = false)), "nada por albaranear");
            Assert.IsFalse(ReglaRetencionNif.DebeRetener(Datos(d => d.EsAbono = true)), "abono");
        }

        [TestMethod]
        public void Regla_EmpresaVaciaEsLaPorDefecto()
        {
            Assert.IsTrue(ReglaRetencionNif.DebeRetener(Datos(d => d.Empresa = null)));
            Assert.IsTrue(ReglaRetencionNif.DebeRetener(Datos(d => d.Empresa = "1  ")));
        }

        [TestMethod]
        public void Regla_RetencionPorNif_PorUsuarioOPorPrefijo_LaDeAManoNo()
        {
            Assert.IsTrue(ReglaRetencionNif.EsRetencionPorNif(new RetencionPedidoDTO { Usuario = ReglaRetencionNif.USUARIO, Motivo = "x" }));
            Assert.IsTrue(ReglaRetencionNif.EsRetencionPorNif(new RetencionPedidoDTO { Usuario = "Carlos", Motivo = ReglaRetencionNif.MotivoRetencion("15000", NIF_MALO, null) }));
            Assert.IsFalse(ReglaRetencionNif.EsRetencionPorNif(new RetencionPedidoDTO { Usuario = "Carlos", Motivo = "Lo pide el cliente" }));
            Assert.IsFalse(ReglaRetencionNif.EsRetencionPorNif(null));
        }

        [TestMethod]
        public void Regla_MotivoDiceElNifYQueHacer_SinPasarDe500()
        {
            string motivo = ReglaRetencionNif.MotivoRetencion("15000", NIF_MALO, "NO IDENTIFICADO");
            StringAssert.StartsWith(motivo, ReglaRetencionNif.PREFIJO_MOTIVO);
            StringAssert.Contains(motivo, NIF_MALO);
            StringAssert.Contains(motivo, "Corrija el NIF");
            StringAssert.Contains(motivo, "se libera solo");
            Assert.IsTrue(ReglaRetencionNif.MotivoRetencion("15000", new string('X', 600), null).Length <= ServicioRetencionPedidos.LONGITUD_MAXIMA_MOTIVO);
            Assert.AreEqual("el NIF va mal", ReglaRetencionNif.MotivoSinPrefijo(ReglaRetencionNif.PREFIJO_MOTIVO + "el NIF va mal"));
        }

        [TestMethod]
        public void Regla_FacturaSoloSeFrenaSinNadaAlbaranado()
        {
            Assert.IsTrue(ReglaRetencionNif.FrenaLaFactura(true, EstadoValidacionNif.Incorrecto, false));
            Assert.IsFalse(ReglaRetencionNif.FrenaLaFactura(true, EstadoValidacionNif.Incorrecto, true), "el paquete ya salió: se factura y se avisa");
            Assert.IsFalse(ReglaRetencionNif.FrenaLaFactura(false, EstadoValidacionNif.Incorrecto, false), "interruptor apagado");
            Assert.IsFalse(ReglaRetencionNif.FrenaLaFactura(true, EstadoValidacionNif.SinValidar, false));
        }

        [TestMethod]
        public void Textos_BloqueoSalidaYRecordatorio_DeLaDelNif_NoMandanALiberar()
        {
            var retencion = new RetencionPedidoDTO
            {
                Pedido = 930001,
                Usuario = ReglaRetencionNif.USUARIO,
                Motivo = ReglaRetencionNif.MotivoRetencion("15000", NIF_MALO, null),
                Fecha = new DateTime(2026, 12, 10)
            };
            string bloqueo = TextosRetencion.BloqueoSalida(930001, retencion);
            StringAssert.Contains(bloqueo, NIF_MALO);
            Assert.IsFalse(bloqueo.Contains("«Liberar»"), bloqueo);
        }

        [TestMethod]
        public void EstadoDe_ClienteDePortugalSinNifEspanol_EsExtranjeroNoIncorrecto()
        {
            ResultadoValidacionNif estado = ServicioValidacionNif.EstadoDe("15000", "PT123456789", "Cliente", "PT", null);
            Assert.AreEqual(EstadoValidacionNif.Extranjero, estado.Estado);
            ResultadoValidacionNif china = ServicioValidacionNif.EstadoDe("15000", "EA1234567", "Cliente", "CN", null);
            Assert.AreEqual(EstadoValidacionNif.Extranjero, china.Estado);
        }

        [TestMethod]
        public void EstadoDe_RegistroIncorrectoVigente_EsIncorrecto_YConElNifCambiadoSinValidar()
        {
            var registro = new ValidacionNifRegistro { Nif = NIF_MALO, Nombre = "Cliente", Estado = ServicioValidacionNif.ESTADO_INCORRECTO };
            Assert.AreEqual(EstadoValidacionNif.Incorrecto, ServicioValidacionNif.EstadoDe("15000", NIF_MALO, "Cliente", "ES", registro).Estado);
            Assert.AreEqual(EstadoValidacionNif.SinValidar, ServicioValidacionNif.EstadoDe("15000", "00000000T", "Cliente", "ES", registro).Estado);
            Assert.AreEqual(EstadoValidacionNif.Excluido, ServicioValidacionNif.EstadoDe("9500", NIF_MALO, "Cliente", "ES", registro).Estado);
        }

        #endregion

        #region Al guardar (POST y PUT)

        [TestMethod]
        public async Task RetenerTrasGuardar_NifIncorrecto_RetieneConUsuarioYPrefijo_YDevuelveElAviso()
        {
            _ = A.CallTo(() => repositorio.LeerCabecera("1", 930001)).Returns(Cabecera());
            _ = A.CallTo(() => repositorio.LeerActiva("1", 930001)).Returns((RetencionPedidoDTO)null);

            AvisoPedidoDTO aviso = await Servicio().RetenerTrasGuardar("1", 930001, Incorrecto(), "Carlos");

            Assert.IsNotNull(aviso);
            Assert.AreEqual(ReglaRetencionNif.TIPO_AVISO, aviso.Tipo);
            StringAssert.Contains(aviso.Mensaje, "RETENIDO");
            StringAssert.Contains(aviso.Mensaje, NIF_MALO);
            _ = A.CallTo(() => repositorio.Insertar(A<RetencionPedidoDTO>.That.Matches(r =>
                r.Usuario == ReglaRetencionNif.USUARIO && r.Motivo.StartsWith(ReglaRetencionNif.PREFIJO_MOTIVO) && r.HastaFecha == null
                && r.ModoServicioAnterior == 1))).MustHaveHappenedOnceExactly();
            _ = A.CallTo(() => repositorio.CambiarModoServicio("1", 930001, Constantes.Pedidos.ModosServicio.RETENIDO, ReglaRetencionNif.USUARIO,
                A<string>._, A<string>._)).MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public async Task RetenerTrasGuardar_InterruptorApagado_NoLeeNiEscribeNada()
        {
            AvisoPedidoDTO aviso = await Servicio(encendido: false).RetenerTrasGuardar("1", 930001, Incorrecto(), "Carlos");

            Assert.IsNull(aviso);
            A.CallTo(() => repositorio.LeerCabecera(A<string>._, A<int>._)).MustNotHaveHappened();
            A.CallTo(() => repositorio.Insertar(A<RetencionPedidoDTO>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task RetenerTrasGuardar_NifCorrectoOSinValidar_NoHaceNada()
        {
            Assert.IsNull(await Servicio().RetenerTrasGuardar("1", 930001, new ResultadoValidacionNif { Estado = EstadoValidacionNif.Correcto }, "Carlos"));
            Assert.IsNull(await Servicio().RetenerTrasGuardar("1", 930001, new ResultadoValidacionNif { Estado = EstadoValidacionNif.SinValidar }, "Carlos"));
            A.CallTo(() => repositorio.Insertar(A<RetencionPedidoDTO>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task RetenerTrasGuardar_PedidoSinIvaONotaOAbono_NoRetiene()
        {
            _ = A.CallTo(() => repositorio.LeerCabecera("1", 1)).Returns(Cabecera(pedido: 1, iva: null));
            _ = A.CallTo(() => repositorio.LeerCabecera("1", 2)).Returns(Cabecera(pedido: 2, notaEntrega: true));
            _ = A.CallTo(() => repositorio.LeerCabecera("1", 3)).Returns(Cabecera(pedido: 3, importe: -50M));
            _ = A.CallTo(() => repositorio.LeerCabecera("1", 4)).Returns(Cabecera(pedido: 4, cliente: "9500"));

            for (int pedido = 1; pedido <= 4; pedido++)
            {
                Assert.IsNull(await Servicio().RetenerTrasGuardar("1", pedido, Incorrecto(), "Carlos"), $"pedido {pedido}");
            }
            A.CallTo(() => repositorio.Insertar(A<RetencionPedidoDTO>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task RetenerTrasGuardar_YaRetenidoAMano_NoLaPisa_PeroAvisa()
        {
            _ = A.CallTo(() => repositorio.LeerCabecera("1", 930001)).Returns(Cabecera(modo: Constantes.Pedidos.ModosServicio.RETENIDO));
            _ = A.CallTo(() => repositorio.LeerActiva("1", 930001)).Returns(new RetencionPedidoDTO { Id = 7, Usuario = "Carlos", Motivo = "Lo pide el cliente" });

            AvisoPedidoDTO aviso = await Servicio().RetenerTrasGuardar("1", 930001, Incorrecto(), "Carlos");

            Assert.IsNotNull(aviso);
            A.CallTo(() => repositorio.Insertar(A<RetencionPedidoDTO>._)).MustNotHaveHappened();
            A.CallTo(() => repositorio.CambiarModoServicio(A<string>._, A<int>._, A<byte?>._, A<string>._, A<string>._, A<string>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task RetenerTrasGuardar_SiFallaLaBD_NoLanzaYVaAElmah()
        {
            _ = A.CallTo(() => repositorio.LeerCabecera("1", 930001)).Throws(new InvalidOperationException("caída"));

            AvisoPedidoDTO aviso = await Servicio().RetenerTrasGuardar("1", 930001, Incorrecto(), "Carlos");

            Assert.IsNull(aviso);
            Assert.AreEqual(1, registrados.Count);
        }

        [TestMethod]
        public async Task RetenerTrasGuardar_DentroDeUnaTransaccionDeFuera_NoAbreOtraConexion_SeRetieneAlConfirmar()
        {
            var encolados = new List<int>();

            AvisoPedidoDTO aviso = await Servicio(transaccionDeFuera: true, alConfirmar: (e, p) => encolados.Add(p))
                .RetenerTrasGuardar("1", 930001, Incorrecto(), "Carlos");

            Assert.IsNull(aviso);
            CollectionAssert.AreEqual(new[] { 930001 }, encolados);
            A.CallTo(() => repositorio.LeerCabecera(A<string>._, A<int>._)).MustNotHaveHappened();
            A.CallTo(() => repositorio.TablaExiste()).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task RetenerTrasModificar_LeeElEstadoSinAeat_YRetiene()
        {
            _ = A.CallTo(() => lector.Leer("15000", false)).Returns(Incorrecto());
            _ = A.CallTo(() => repositorio.LeerCabecera("1", 930001)).Returns(Cabecera());
            _ = A.CallTo(() => repositorio.LeerActiva("1", 930001)).Returns((RetencionPedidoDTO)null);

            AvisoPedidoDTO aviso = await Servicio().RetenerTrasModificar("1", 930001, "15000", "Carlos");

            Assert.IsNotNull(aviso);
            A.CallTo(() => lector.Leer("15000", true)).MustNotHaveHappened();
            A.CallTo(() => repositorio.Insertar(A<RetencionPedidoDTO>._)).MustHaveHappenedOnceExactly();
        }

        #endregion

        [TestMethod]
        public void AjustarModo_RetenidoPorNif_ElModoViejoNoDa400_YSiPideOtroSeAvisa()
        {
            var retencion = new RetencionPedidoDTO { Usuario = ReglaRetencionNif.USUARIO, Motivo = "x", ModoServicioAnterior = 1 };
            var mismo = new NestoAPI.Models.PedidosVenta.PedidoVentaDTO { numero = 930001, modoServicio = 1 };
            var otro = new NestoAPI.Models.PedidosVenta.PedidoVentaDTO { numero = 930001, modoServicio = 2 };

            Assert.IsNull(ReglaRetencionNif.AjustarModoAlModificar(mismo, Constantes.Pedidos.ModosServicio.RETENIDO, retencion));
            AvisoPedidoDTO aviso = ReglaRetencionNif.AjustarModoAlModificar(otro, Constantes.Pedidos.ModosServicio.RETENIDO, retencion);

            Assert.AreEqual(Constantes.Pedidos.ModosServicio.RETENIDO, mismo.modoServicio);
            Assert.AreEqual(Constantes.Pedidos.ModosServicio.RETENIDO, otro.modoServicio);
            Assert.AreEqual(ReglaRetencionNif.TIPO_AVISO_MODO, aviso.Tipo);
            Assert.IsNull(Constantes.Pedidos.ModosServicio.Normalizar(otro, Constantes.Pedidos.ModosServicio.RETENIDO), "ya no da 400");
        }

        [TestMethod]
        public void AjustarModo_RetencionAMano_NoSeToca_SigueEl400DeSiempre()
        {
            var pedido = new NestoAPI.Models.PedidosVenta.PedidoVentaDTO { numero = 930001, modoServicio = 2 };

            Assert.IsNull(ReglaRetencionNif.AjustarModoAlModificar(pedido, Constantes.Pedidos.ModosServicio.RETENIDO, new RetencionPedidoDTO { Usuario = "Carlos", Motivo = "Lo pide" }));
            Assert.AreEqual((byte?)2, pedido.modoServicio);
            Assert.IsNull(ReglaRetencionNif.AjustarModoAlModificar(pedido, 1, new RetencionPedidoDTO { Usuario = ReglaRetencionNif.USUARIO }), "no está retenido");
        }

        #region Liberar a mano, albarán y etiqueta

        [TestMethod]
        public async Task MotivoNoLiberar_ConElNifIncorrecto_Da409ConQueHacer()
        {
            _ = A.CallTo(() => repositorio.LeerCabecera("1", 930001)).Returns(Cabecera(modo: Constantes.Pedidos.ModosServicio.RETENIDO));
            _ = A.CallTo(() => lector.Leer("15000", false)).Returns(Incorrecto());

            string motivo = await Servicio().MotivoNoLiberar("1", 930001);

            StringAssert.Contains(motivo, "No se puede liberar el pedido 930001");
            StringAssert.Contains(motivo, NIF_MALO);
            StringAssert.Contains(motivo, "Corrija el NIF");
        }

        [TestMethod]
        public async Task MotivoNoLiberar_ConElNifBienOApagado_SeLibera()
        {
            _ = A.CallTo(() => repositorio.LeerCabecera("1", 930001)).Returns(Cabecera());
            _ = A.CallTo(() => lector.Leer("15000", false)).Returns(new ResultadoValidacionNif { Estado = EstadoValidacionNif.Correcto });

            Assert.IsNull(await Servicio().MotivoNoLiberar("1", 930001));
            Assert.IsNull(await Servicio(encendido: false).MotivoNoLiberar("1", 930001));
        }

        [TestMethod]
        public async Task ConBloqueoNif_ElDeSiempreManda_YDetrasElDelNif()
        {
            _ = A.CallTo(() => repositorio.LeerCabecera("1", 930001)).Returns(Cabecera());
            _ = A.CallTo(() => lector.Leer("15000", false)).Returns(Incorrecto());

            string reembolso = await ServicioRetencionNif.ConBloqueoNif((e, p) => Task.FromResult("consulta abierta"), () => Servicio())("1", 930001);
            string nif = await ServicioRetencionNif.ConBloqueoNif((e, p) => Task.FromResult<string>(null), () => Servicio())("1", 930001);

            Assert.AreEqual("consulta abierta", reembolso);
            StringAssert.Contains(nif, NIF_MALO);
        }

        [TestMethod]
        public async Task LiberarAMano_ConElNifIncorrecto_Conflicto_YNoTocaNada()
        {
            _ = A.CallTo(() => repositorio.LeerCabecera("1", 930001)).Returns(Cabecera(modo: Constantes.Pedidos.ModosServicio.RETENIDO));
            _ = A.CallTo(() => lector.Leer("15000", false)).Returns(Incorrecto());
            var retencion = new ServicioRetencionPedidos(repositorio, bloqueoLiberacionAMano: ServicioRetencionNif.ConBloqueoNif(null, () => Servicio()));

            ResultadoRetencion resultado = await retencion.LiberarAMano("1", 930001, "Carlos");

            Assert.IsTrue(resultado.Conflicto);
            StringAssert.Contains(resultado.Error, NIF_MALO);
            A.CallTo(() => repositorio.Liberar(A<int>._, A<DateTime>._, A<string>._, A<string>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task MotivoNoSale_PedidoNoRetenidoDeClienteConNifIncorrecto_NoSale_SinEscribir()
        {
            _ = A.CallTo(() => repositorio.LeerCabecera("1", 930001)).Returns(Cabecera());
            _ = A.CallTo(() => lector.Leer("15000", false)).Returns(Incorrecto());

            string motivo = await Servicio().MotivoNoSale("1", 930001);

            StringAssert.Contains(motivo, "No se puede enviar ni albaranear");
            A.CallTo(() => repositorio.Insertar(A<RetencionPedidoDTO>._)).MustNotHaveHappened();
            A.CallTo(() => repositorio.CambiarModoServicio(A<string>._, A<int>._, A<byte?>._, A<string>._, A<string>._, A<string>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task MotivoNoSale_NotaDeEntregaOApagado_Sale_SinLeerElNif()
        {
            _ = A.CallTo(() => repositorio.LeerCabecera("1", 930001)).Returns(Cabecera(notaEntrega: true));

            Assert.IsNull(await Servicio().MotivoNoSale("1", 930001));
            Assert.IsNull(await Servicio(encendido: false).MotivoNoSale("1", 930001));
            A.CallTo(() => lector.Leer(A<string>._, A<bool>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task MotivoNoSale_SiFallaLaLectura_Sale_YVaAElmah()
        {
            _ = A.CallTo(() => repositorio.LeerCabecera("1", 930001)).Throws(new InvalidOperationException("caída"));

            Assert.IsNull(await Servicio().MotivoNoSale("1", 930001));
            Assert.AreEqual(1, registrados.Count);
        }

        #endregion

        #region Liberación automática

        private void Retenidas(params PedidoRetenidoListadoDTO[] retenidas)
        {
            _ = A.CallTo(() => repositorio.LeerListado("1")).Returns(retenidas.ToList());
            foreach (PedidoRetenidoListadoDTO r in retenidas)
            {
                _ = A.CallTo(() => repositorio.LeerCabecera("1", r.Pedido)).Returns(Cabecera(pedido: r.Pedido, cliente: r.Cliente, modo: Constantes.Pedidos.ModosServicio.RETENIDO));
                _ = A.CallTo(() => repositorio.LeerActiva("1", r.Pedido)).Returns(r);
            }
        }

        private static PedidoRetenidoListadoDTO PorNif(int pedido, string cliente) => new PedidoRetenidoListadoDTO
        {
            Id = pedido, Empresa = "1", Pedido = pedido, Cliente = cliente, Usuario = ReglaRetencionNif.USUARIO,
            Motivo = ReglaRetencionNif.MotivoRetencion(cliente, NIF_MALO, null), ModoServicioAnterior = 2
        };

        [TestMethod]
        public async Task Liberar_NifYaCorrecto_VuelveASuModo_YLaDeAManoNoSeToca()
        {
            var aMano = new PedidoRetenidoListadoDTO { Id = 99, Empresa = "1", Pedido = 930099, Cliente = "15001", Usuario = "Carlos", Motivo = "Lo pide el cliente" };
            Retenidas(PorNif(930001, "15000"), aMano);
            _ = A.CallTo(() => lector.Leer("15000", true)).Returns(new ResultadoValidacionNif { Estado = EstadoValidacionNif.Correcto });

            ResultadoLiberacionNif resultado = await Servicio().LiberarLasQueYaPueden();

            CollectionAssert.AreEqual(new[] { 930001 }, resultado.PedidosLiberados);
            A.CallTo(() => repositorio.Liberar(930001, A<DateTime>._, ReglaRetencionNif.USUARIO, ReglaRetencionNif.MOTIVO_LIBERACION_CORREGIDO)).MustHaveHappenedOnceExactly();
            A.CallTo(() => repositorio.CambiarModoServicio("1", 930001, (byte?)2, ReglaRetencionNif.USUARIO, A<string>._, A<string>._)).MustHaveHappenedOnceExactly();
            A.CallTo(() => repositorio.Liberar(99, A<DateTime>._, A<string>._, A<string>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task Liberar_NifSigueIncorrecto_SeQueda_YPreguntaUnaVezPorCliente()
        {
            Retenidas(PorNif(930001, "15000"), PorNif(930002, "15000"));
            _ = A.CallTo(() => lector.Leer("15000", true)).Returns(Incorrecto());

            ResultadoLiberacionNif resultado = await Servicio().LiberarLasQueYaPueden();

            Assert.AreEqual(2, resultado.Revisadas);
            Assert.AreEqual(0, resultado.Liberadas);
            A.CallTo(() => lector.Leer("15000", true)).MustHaveHappenedOnceExactly();
            A.CallTo(() => repositorio.Liberar(A<int>._, A<DateTime>._, A<string>._, A<string>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task Liberar_InterruptorApagado_SueltaTodasLasDelNif_SinLeerElNif()
        {
            Retenidas(PorNif(930001, "15000"), PorNif(930002, "15002"));

            ResultadoLiberacionNif resultado = await Servicio(encendido: false).LiberarLasQueYaPueden();

            Assert.AreEqual(2, resultado.Liberadas);
            A.CallTo(() => lector.Leer(A<string>._, A<bool>._)).MustNotHaveHappened();
            A.CallTo(() => repositorio.Liberar(A<int>._, A<DateTime>._, ReglaRetencionNif.USUARIO, ReglaRetencionNif.MOTIVO_LIBERACION_APAGADO)).MustHaveHappenedTwiceExactly();
        }

        [TestMethod]
        public async Task Liberar_SoloDeUnCliente()
        {
            Retenidas(PorNif(930001, "15000"), PorNif(930002, "15002"));
            _ = A.CallTo(() => lector.Leer(A<string>._, true)).Returns(new ResultadoValidacionNif { Estado = EstadoValidacionNif.Extranjero });

            ResultadoLiberacionNif resultado = await Servicio().LiberarLasQueYaPueden("15002");

            CollectionAssert.AreEqual(new[] { 930002 }, resultado.PedidosLiberados);
        }

        [TestMethod]
        public async Task Liberar_UnFalloNoParaALasDemas()
        {
            Retenidas(PorNif(930001, "15000"), PorNif(930002, "15002"));
            _ = A.CallTo(() => lector.Leer("15000", true)).Throws(new InvalidOperationException("AEAT"));
            _ = A.CallTo(() => lector.Leer("15002", true)).Returns(new ResultadoValidacionNif { Estado = EstadoValidacionNif.Correcto });

            ResultadoLiberacionNif resultado = await Servicio().LiberarLasQueYaPueden();

            CollectionAssert.AreEqual(new[] { 930002 }, resultado.PedidosLiberados);
            Assert.AreEqual(1, registrados.Count);
        }

        [TestMethod]
        public async Task Liberar_SinTabla_NoHaceNada()
        {
            _ = A.CallTo(() => repositorio.TablaExiste()).Returns(false);

            ResultadoLiberacionNif resultado = await Servicio().LiberarLasQueYaPueden();

            Assert.AreEqual(0, resultado.Revisadas);
            A.CallTo(() => repositorio.LeerListado(A<string>._)).MustNotHaveHappened();
        }

        #endregion

        #region Picking

        private static PedidoPicking PedidoPicking(int id, string cliente, string iva = "G21", bool nota = false, byte? modo = 1, decimal baseImponible = 100M) => new PedidoPicking
        {
            Empresa = "1",
            Id = id,
            Cliente = cliente,
            Iva = iva,
            EsNotaEntrega = nota,
            ModoServicio = modo,
            Lineas = new List<LineaPedidoPicking> { new LineaPedidoPicking { BaseImponible = baseImponible } }
        };

        [TestMethod]
        public void Picking_ClienteConNifIncorrecto_NoSale_QuedaRetenido_UnaConsulta()
        {
            var retenidos = new List<int>();
            List<string> preguntados = null;
            RetencionNifPicking.Interruptor = () => true;
            RetencionNifPicking.CrearLector = () => lector;
            RetencionNifPicking.Retener = (e, p, c, est) => retenidos.Add(p);
            _ = A.CallTo(() => lector.LeerIncorrectos(A<IEnumerable<string>>._))
                .Invokes((IEnumerable<string> c) => preguntados = c.ToList())
                .Returns(new Dictionary<string, ResultadoValidacionNif> { ["15000"] = Incorrecto() });
            var malo = PedidoPicking(1, "15000");
            var bueno = PedidoPicking(2, "15002");
            var nota = PedidoPicking(3, "15000", nota: true);
            var sinIva = PedidoPicking(4, "15000", iva: null);
            var abono = PedidoPicking(5, "15000", baseImponible: -20M);

            List<PedidoPicking> fuera = RetencionNifPicking.Aplicar(new List<PedidoPicking> { malo, bueno, nota, sinIva, abono });

            CollectionAssert.AreEqual(new[] { malo }, fuera);
            Assert.AreEqual(Constantes.Pedidos.ModosServicio.RETENIDO, malo.ModoServicio);
            Assert.IsTrue(ReglaRetencionNif.EsRetencionPorNif(malo.Retencion));
            Assert.AreEqual((byte?)1, bueno.ModoServicio);
            Assert.AreEqual((byte?)1, nota.ModoServicio);
            CollectionAssert.AreEqual(new[] { 1 }, retenidos);
            CollectionAssert.AreEquivalent(new[] { "15000", "15002" }, preguntados.Distinct().ToList());
            A.CallTo(() => lector.LeerIncorrectos(A<IEnumerable<string>>._)).MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public void Picking_ApagadoOSiFallaLaLectura_SaleComoAntes()
        {
            RetencionNifPicking.CrearLector = () => lector;
            RetencionNifPicking.Interruptor = () => false;
            var pedido = PedidoPicking(1, "15000");
            Assert.AreEqual(0, RetencionNifPicking.Aplicar(new List<PedidoPicking> { pedido }).Count);
            A.CallTo(() => lector.LeerIncorrectos(A<IEnumerable<string>>._)).MustNotHaveHappened();

            RetencionNifPicking.Interruptor = () => true;
            _ = A.CallTo(() => lector.LeerIncorrectos(A<IEnumerable<string>>._)).Throws(new InvalidOperationException("caída"));
            Assert.AreEqual(0, RetencionNifPicking.Aplicar(new List<PedidoPicking> { pedido }).Count);
            Assert.AreEqual((byte?)1, pedido.ModoServicio);
        }

        [TestMethod]
        public void Picking_SiNoSePuedeGuardarLaRetencion_NoSaleIgual()
        {
            RetencionNifPicking.Interruptor = () => true;
            RetencionNifPicking.CrearLector = () => lector;
            RetencionNifPicking.Retener = (e, p, c, est) => throw new InvalidOperationException("sin tabla");
            _ = A.CallTo(() => lector.LeerIncorrectos(A<IEnumerable<string>>._))
                .Returns(new Dictionary<string, ResultadoValidacionNif> { ["15000"] = Incorrecto() });
            var pedido = PedidoPicking(1, "15000");

            Assert.AreEqual(1, RetencionNifPicking.Aplicar(new List<PedidoPicking> { pedido }).Count);
            Assert.AreEqual(Constantes.Pedidos.ModosServicio.RETENIDO, pedido.ModoServicio);
        }

        [TestMethod]
        public void Picking_ElPedidoQueNoSale_ExplicaElNif_YNoMandaALiberar()
        {
            var pedido = PedidoPicking(1, "15000", modo: Constantes.Pedidos.ModosServicio.RETENIDO);
            pedido.Retencion = new RetencionPedidoDTO { Usuario = ReglaRetencionNif.USUARIO, Motivo = ReglaRetencionNif.MotivoRetencion("15000", NIF_MALO, null) };
            pedido.MotivoNoSale = MotivoNoSalePicking.Retenido;

            string mensaje = ExplicadorPedidoSinPicking.Error(pedido, null, null).Message;

            StringAssert.Contains(mensaje, "El pedido 1 no sale: está retenido porque el NIF");
            Assert.IsFalse(mensaje.Contains("«Liberar»"), mensaje);
        }

        #endregion

        #region Ficha: NIF y país

        [TestMethod]
        public void Ficha_NifSinFormatoEspanolConEspana_Rechaza_ConOtroPaisNo()
        {
            StringAssert.Contains(ReglaNifPaisFicha.MotivoAlta("AB1234567", "ES", true), "elija en «País»");
            StringAssert.Contains(ReglaNifPaisFicha.MotivoAlta("AB1234567", null, true), "elija en «País»");
            Assert.IsNull(ReglaNifPaisFicha.MotivoAlta("AB1234567", "PT", true));
            Assert.IsNull(ReglaNifPaisFicha.MotivoAlta("AB1234567", "ES", false), "interruptor apagado");
            Assert.IsNull(ReglaNifPaisFicha.MotivoAlta(null, "ES", true), "sin NIF, como siempre");
            Assert.IsNull(ReglaNifPaisFicha.MotivoAlta("  ", "ES", true));
        }

        [TestMethod]
        public void Ficha_NifEspanolBienFormado_ConEspaciosGuionesOEs_Vale()
        {
            Assert.IsNull(ReglaNifPaisFicha.MotivoAlta("00000000T", "ES", true));
            Assert.IsNull(ReglaNifPaisFicha.MotivoAlta("00000000-T", "ES", true));
            Assert.IsNull(ReglaNifPaisFicha.MotivoAlta("ES 00000000T", "ES", true));
            Assert.IsNull(ReglaNifPaisFicha.MotivoAlta("X0000000T", "ES", true), "NIE");
            Assert.IsNotNull(ReglaNifPaisFicha.MotivoAlta("00000000A", "ES", true), "letra de control mal");
        }

        [TestMethod]
        public void Ficha_Modificar_SoloSiCambianElNifOElPais()
        {
            Assert.IsNull(ReglaNifPaisFicha.MotivoModificar("AB1234567", "ES", "AB1234567", null, true), "ficha antigua sin tocar el NIF");
            Assert.IsNull(ReglaNifPaisFicha.MotivoModificar("AB1234567", "ES", "AB-1234567", "", true), "mismo NIF con otro formato");
            Assert.IsNotNull(ReglaNifPaisFicha.MotivoModificar("00000000T", "ES", "AB1234567", null, true), "NIF nuevo sin formato");
            Assert.IsNotNull(ReglaNifPaisFicha.MotivoModificar("AB1234567", "PT", "AB1234567", "ES", true), "vuelve a España con un NIF extranjero");
            Assert.IsNull(ReglaNifPaisFicha.MotivoModificar("00000000T", "ES", "AB1234567", "FR", true), "NIF nuevo con su país");
            Assert.IsTrue(ReglaNifPaisFicha.CambiaNifOPais("00000000T", "ES", "11111111H", null));
            Assert.IsTrue(ReglaNifPaisFicha.CambiaNifOPais("AB1234567", "ES", "AB1234567", "PT"));
            Assert.IsFalse(ReglaNifPaisFicha.CambiaNifOPais("AB1234567", "ES", "AB 1234567", null));
        }

        #endregion

        #region Cursos

        [TestMethod]
        public void Cursos_ConElNifIncorrecto_NoSeInscribeNiSeCobraNiSeFactura()
        {
            RetencionNifCursos.Interruptor = () => true;
            RetencionNifCursos.LeerEstado = c => Incorrecto();
            var inscripcion = new EventoInscripcion { Id = 33, Empresa = "1", Cliente = "15000" };

            StringAssert.Contains(RetencionNifCursos.MotivoNoInscribir("1", "15000", "Curso de uñas", false), NIF_MALO);
            StringAssert.Contains(RetencionNifCursos.MotivoNoInscribir("1", "15000", "Curso de uñas", true), "Póngase en contacto");
            Assert.IsFalse(RetencionNifCursos.MotivoNoInscribir("1", "15000", "Curso", true).Contains(NIF_MALO), "a la clienta no se le enseña el NIF");
            StringAssert.Contains(RetencionNifCursos.MotivoNoCobrar(inscripcion), "No se puede cobrar la señal");
            StringAssert.Contains(RetencionNifCursos.MotivoNoFacturar(inscripcion), "a cuenta del cliente");
        }

        [TestMethod]
        public void Cursos_ApagadoSimplificadaOtraEmpresaOFallo_NoFrena()
        {
            RetencionNifCursos.LeerEstado = c => Incorrecto();
            RetencionNifCursos.Interruptor = () => false;
            Assert.IsNull(RetencionNifCursos.MotivoNoInscribir("1", "15000", "Curso", false));
            RetencionNifCursos.Interruptor = () => true;
            Assert.IsNull(RetencionNifCursos.MotivoNoInscribir("1", "9500", "Curso", false));
            Assert.IsNull(RetencionNifCursos.MotivoNoInscribir("3", "15000", "Curso", false));
            RetencionNifCursos.LeerEstado = c => new ResultadoValidacionNif { Estado = EstadoValidacionNif.Correcto };
            Assert.IsNull(RetencionNifCursos.MotivoNoInscribir("1", "15000", "Curso", false));
        }

        #endregion

        #region Correo del NIF incorrecto

        [TestMethod]
        public void CorreoNif_SinPeriodoDeGracia_YSegunElInterruptor()
        {
            string encendida = NotificadorNifIncorrecto.TextoConsecuencia(false, true);
            string apagada = NotificadorNifIncorrecto.TextoConsecuencia(false, false);
            string factura = NotificadorNifIncorrecto.TextoConsecuencia(true, true);

            StringAssert.Contains(encendida, "RETENIDO");
            Assert.IsFalse(apagada.Contains("RETENIDO"));
            StringAssert.Contains(factura, "se ha emitido igualmente");
            foreach (string texto in new[] { encendida, apagada, factura })
            {
                Assert.IsFalse(texto.Contains("01/12/2026"), texto);
            }
        }

        #endregion

        #region Endpoints

        private static IPrincipal Usuario(params string[] roles)
        {
            var identidad = new ClaimsIdentity(new[] { new Claim(ClaimTypes.Name, "carlos") }, "test");
            foreach (string rol in roles)
            {
                identidad.AddClaim(new Claim(ClaimTypes.Role, rol));
            }
            return new ClaimsPrincipal(identidad);
        }

        private RetencionNifController Controlador(bool encendido, bool puedeCambiar, IParametrosEmbudoDiario parametros = null, List<string> encolados = null)
        {
            return new RetencionNifController
            {
                CrearLector = () => lector,
                Interruptor = () => encendido,
                PuedeCambiar = u => puedeCambiar,
                CrearParametros = () => parametros ?? A.Fake<IParametrosEmbudoDiario>(),
                EncolarLiberacion = c => encolados?.Add(c ?? "(todos)"),
                User = Usuario()
            };
        }

        [TestMethod]
        public async Task GetEstadoNif_Incorrecto_DiceQueSeRetienen_YValidaSoloSiHaceFalta()
        {
            _ = A.CallTo(() => lector.Leer("15000", true)).Returns(Incorrecto());

            var respuesta = await Controlador(true, false).GetEstadoNif("15000") as OkNegotiatedContentResult<EstadoNifClienteDTO>;

            Assert.IsNotNull(respuesta);
            Assert.AreEqual("Incorrecto", respuesta.Content.Estado);
            Assert.IsTrue(respuesta.Content.RetienePedidos);
            StringAssert.Contains(respuesta.Content.Texto, "RETENIDOS");
        }

        [TestMethod]
        public void EstadoNif_Dto_ApagadoOCorrectoOSimplificada()
        {
            Assert.IsFalse(EstadoNifClienteDTO.Crear("15000", Incorrecto(), false).RetienePedidos);
            Assert.IsNotNull(EstadoNifClienteDTO.Crear("15000", Incorrecto(), false).Texto, "apagado: avisa igual de que el NIF está mal");
            Assert.IsNull(EstadoNifClienteDTO.Crear("15000", new ResultadoValidacionNif { Estado = EstadoValidacionNif.Correcto }, true).Texto);
            Assert.IsFalse(EstadoNifClienteDTO.Crear("9500", Incorrecto(), true).RetienePedidos);
            Assert.AreEqual("SinValidar", EstadoNifClienteDTO.Crear("15000", null, true).Estado);
        }

        [TestMethod]
        public async Task PutInterruptor_SinSerDireccionNiInformatica_403_YNoEscribe()
        {
            IParametrosEmbudoDiario parametros = A.Fake<IParametrosEmbudoDiario>();

            IHttpActionResult respuesta = await Controlador(true, false, parametros).PutInterruptor(new CambiarInterruptorRetencionNifDTO { Encendido = false });

            Assert.AreEqual(System.Net.HttpStatusCode.Forbidden, respuesta.GetType().GetProperty("StatusCode").GetValue(respuesta));
            A.CallTo(() => parametros.Escribir(A<string>._, A<string>._, A<string>._, A<string>._, A<bool>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task PutInterruptor_Apagar_EscribeConRastro_YSueltaLasRetenidas()
        {
            IParametrosEmbudoDiario parametros = A.Fake<IParametrosEmbudoDiario>();
            var encolados = new List<string>();

            IHttpActionResult respuesta = await Controlador(true, true, parametros, encolados)
                .PutInterruptor(new CambiarInterruptorRetencionNifDTO { Encendido = false, Motivo = "Pruebas" });

            Assert.IsInstanceOfType(respuesta, typeof(OkNegotiatedContentResult<InterruptorRetencionNifDTO>));
            A.CallTo(() => parametros.Escribir(InterruptorRetencionNif.CLAVE, "0", A<string>._, "Pruebas", true)).MustHaveHappenedOnceExactly();
            CollectionAssert.AreEqual(new[] { "(todos)" }, encolados);
        }

        [TestMethod]
        public async Task PutInterruptor_Encender_NoSueltaNada()
        {
            IParametrosEmbudoDiario parametros = A.Fake<IParametrosEmbudoDiario>();
            var encolados = new List<string>();

            _ = await Controlador(false, true, parametros, encolados).PutInterruptor(new CambiarInterruptorRetencionNifDTO { Encendido = true });

            A.CallTo(() => parametros.Escribir(InterruptorRetencionNif.CLAVE, "1", A<string>._, A<string>._, true)).MustHaveHappenedOnceExactly();
            Assert.AreEqual(0, encolados.Count);
        }

        [TestMethod]
        public void Controlador_CerradoAClientesDeLaTienda()
        {
            Assert.IsTrue(typeof(RetencionNifController).GetCustomAttributes(typeof(NestoAPI.Infraestructure.Seguridad.CerradoAClientesTiendaAttribute), true).Any());
            Assert.IsTrue(typeof(RetencionNifController).GetCustomAttributes(typeof(AuthorizeAttribute), true).Any());
        }

        [TestMethod]
        public void EncolarLiberacion_NuncaLanza()
        {
            RetencionNifJobsService.EncolarSustituto = c => throw new InvalidOperationException("sin Hangfire");
            RetencionNifJobsService.EncolarLiberacion("15000");
        }

        #endregion
    }
}
