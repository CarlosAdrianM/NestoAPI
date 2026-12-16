using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Controllers;
using NestoAPI.Infraestructure;
using NestoAPI.Infraestructure.Clientes;
using NestoAPI.Infraestructure.SugerenciasProductos;
using NestoAPI.Infraestructure.Sincronizacion.OfertasTienda;
using NestoAPI.Infraestructure.ValidadoresPedido;
using NestoAPI.Models;
using NestoAPI.Models.PedidosVenta;
using NestoAPI.Models.Sincronizacion;
using System;
using System.Collections.Generic;
using System.Linq;

namespace NestoAPI.Tests.Infrastructure
{
    /// <summary>
    /// Ofertas para profesionales (Carlos 16/12/26): «Para quién» (OfertasPermitidas.Destinatarios) separado de «En la web» (Audiencia).
    /// Una oferta solo para profesionales no vale en un pedido de público final (10458 o ficha en estado 8): se pide autorización como con
    /// cualquier otra oferta no permitida. Sin la marca (todas las de hoy), todo como hoy.
    /// </summary>
    [TestClass]
    public class OfertasDestinatariosTests
    {
        private const string PRODUCTO = "45931";
        private const int OFERTA_PROPIA = 843;
        private const int OFERTA_FAMILIA = 41;
        private const int OFERTA_CLIENTE = 900;

        private IServicioPrecios servicio;
        private Func<HashSet<int>> lectorAnterior;
        private Func<HashSet<int>> lectorAcumulaAnterior;
        private Producto producto;

        [TestInitialize]
        public void Setup()
        {
            lectorAnterior = OfertasSoloProfesionales.Lector;
            lectorAcumulaAnterior = OfertasQueAcumulanPrecioEspecial.Lector;
            OfertasQueAcumulanPrecioEspecial.Lector = () => new HashSet<int>();
            OfertasQueAcumulanPrecioEspecial.Invalidar();
            Marcar();

            servicio = A.Fake<IServicioPrecios>();
            producto = new Producto { Empresa = "1", Número = PRODUCTO, Nombre = "PACK COFRE", PVP = 30M, Familia = "CV", Grupo = "COS", SubGrupo = "PRG" };
            A.CallTo(() => servicio.BuscarProducto(PRODUCTO)).Returns(producto);
            A.CallTo(() => servicio.BuscarOfertasPermitidas(PRODUCTO)).Returns(new List<OfertaPermitida> { Propia() });
        }

        [TestCleanup]
        public void Cleanup()
        {
            OfertasSoloProfesionales.Lector = lectorAnterior;
            OfertasSoloProfesionales.Invalidar();
            OfertasQueAcumulanPrecioEspecial.Lector = lectorAcumulaAnterior;
            OfertasQueAcumulanPrecioEspecial.Invalidar();
        }

        private static void Marcar(params int[] soloProfesionales)
        {
            OfertasSoloProfesionales.Lector = () => new HashSet<int>(soloProfesionales);
            OfertasSoloProfesionales.Invalidar();
        }

        private static OfertaPermitida Propia(bool denegar = false)
            => new OfertaPermitida { Empresa = "1", NºOrden = OFERTA_PROPIA, Número = PRODUCTO, CantidadConPrecio = 6, CantidadRegalo = 1, Denegar = denegar };

        private static OfertaPermitida DeFamilia()
            => new OfertaPermitida { Empresa = "1", NºOrden = OFERTA_FAMILIA, Familia = "CV", CantidadConPrecio = 6, CantidadRegalo = 1 };

        private static OfertaPermitida DelCliente(string cliente)
            => new OfertaPermitida { Empresa = "1", NºOrden = OFERTA_CLIENTE, Número = PRODUCTO, Cliente = cliente, CantidadConPrecio = 6, CantidadRegalo = 1 };

        private void PublicoFinal(bool es)
            => A.CallTo(() => servicio.EsPublicoFinal(A<string>._, A<string>._)).Returns(es);

        private static PedidoVentaDTO Pedido(int cobradas, int regaladas, string cliente = "5")
        {
            var pedido = new PedidoVentaDTO { empresa = "1", cliente = cliente, contacto = "0" };
            pedido.Lineas.Add(new LineaPedidoVentaDTO { tipoLinea = Constantes.TiposLineaVenta.PRODUCTO, Producto = PRODUCTO, AplicarDescuento = false, Cantidad = (short)cobradas, PrecioUnitario = 30M });
            pedido.Lineas.Add(new LineaPedidoVentaDTO { tipoLinea = Constantes.TiposLineaVenta.PRODUCTO, Producto = PRODUCTO, AplicarDescuento = false, Cantidad = (short)regaladas, PrecioUnitario = 0 });
            return pedido;
        }

        private RespuestaValidacion Validar(string cliente = "5")
            => ValidadorOfertasPermitidas.EsOfertaPermitida(producto, Pedido(6, 1, cliente), servicio);

        // ------------------------------------------------------------- Público final: la regla única

        [TestMethod]
        public void ReglaPublicoFinal_ElDeMostradorOElEstado8()
        {
            Assert.IsTrue(ReglaPublicoFinal.EsPublicoFinal(Constantes.ClientesEspeciales.PUBLICO_FINAL, 3), "El 10458 está en estado 3 y lo es");
            Assert.IsTrue(ReglaPublicoFinal.EsPublicoFinal("10458     ", null), "Con el relleno del char");
            Assert.IsTrue(ReglaPublicoFinal.EsPublicoFinal("12345", Constantes.Clientes.Estados.PUBLICO_FINAL));
            Assert.IsFalse(ReglaPublicoFinal.EsPublicoFinal("12345", 0));
            Assert.IsFalse(ReglaPublicoFinal.EsPublicoFinal("12345", null));
        }

        // ------------------------------------------------------------- La regla de qué ofertas valen para el cliente

        [TestMethod]
        public void ParaElCliente_SinNingunaMarcada_NiSiquieraPreguntaPorElCliente()
        {
            int preguntas = 0;
            List<OfertaPermitida> reglas = new List<OfertaPermitida> { Propia(), DeFamilia() };

            List<OfertaPermitida> quedan = ReglaDestinatariosOferta.ParaElCliente(reglas, () => { preguntas++; return true; }, o => false);

            Assert.AreEqual(2, quedan.Count, "Todo null = como hoy");
            Assert.AreEqual(0, preguntas, "Sin ninguna oferta solo para profesionales no se lee el estado del cliente");
        }

        [TestMethod]
        public void ParaElCliente_Profesional_SeQuedanTodas()
        {
            List<OfertaPermitida> quedan = ReglaDestinatariosOferta.ParaElCliente(new List<OfertaPermitida> { Propia(), DeFamilia() },
                () => false, o => o.NºOrden == OFERTA_PROPIA);

            Assert.AreEqual(2, quedan.Count);
        }

        [TestMethod]
        public void ParaElCliente_PublicoFinal_SinLasSoloParaProfesionales_PeroConLasDelClienteYLasDenegaciones()
        {
            OfertaPermitida denegada = Propia(denegar: true);
            denegada.NºOrden = 844;
            List<OfertaPermitida> reglas = new List<OfertaPermitida> { Propia(), DeFamilia(), DelCliente("10458"), denegada };

            List<OfertaPermitida> quedan = ReglaDestinatariosOferta.ParaElCliente(reglas, () => true,
                o => o.NºOrden == OFERTA_PROPIA || o.NºOrden == OFERTA_CLIENTE || o.NºOrden == 844);

            CollectionAssert.AreEquivalent(new[] { OFERTA_FAMILIA, OFERTA_CLIENTE, 844 }, quedan.Select(o => o.NºOrden).ToList(),
                "La del cliente se aplica aunque sea público final y una denegación vale para todos");
        }

        [TestMethod]
        public void Efectivos_ElGuardadoOElDeLaWeb()
        {
            Assert.IsNull(ReglaDestinatariosOferta.Efectivos(null, 0));
            Assert.AreEqual((byte?)1, ReglaDestinatariosOferta.Efectivos(1, 0), "Fuera de la web conserva el «Para quién»");
            Assert.AreEqual((byte?)2, ReglaDestinatariosOferta.Efectivos(null, 2), "Una API anterior solo escribe la audiencia: 2 implica profesionales y público");
            Assert.AreEqual((byte?)1, ReglaDestinatariosOferta.Efectivos(1, 1));
        }

        // ------------------------------------------------------------- La validación del pedido

        [TestMethod]
        public void Validar_TodoNull_PublicoFinalComoHoy()
        {
            PublicoFinal(true);

            RespuestaValidacion r = Validar();

            Assert.IsTrue(r.ValidacionSuperada, "Sin «Para quién» la oferta vale para todos, como hoy");
            A.CallTo(() => servicio.EsPublicoFinal(A<string>._, A<string>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public void Validar_SoloProfesionales_PedidoDeLaTiendaOnline_NoSeVuelveAFiltrar()
        {
            // El 31517 tiene la ficha en estado 8: la tienda ya filtró por el grupo del cliente y el pedido viene cobrado con la oferta.
            Marcar(OFERTA_PROPIA);
            PublicoFinal(true);
            PedidoVentaDTO pedido = Pedido(6, 1, Constantes.ClientesEspeciales.TIENDA_ONLINE);
            pedido.comentarios = "TOTAL PEDIDO: 180,00";
            foreach (LineaPedidoVentaDTO linea in pedido.Lineas)
            {
                linea.formaVenta = Constantes.FormasVenta.TIENDA_ONLINE;
            }

            Assert.IsTrue(ValidadorOfertasPermitidas.EsOfertaPermitida(producto, pedido, servicio).ValidacionSuperada);

            pedido.comentarios = null;
            Assert.IsFalse(ValidadorOfertasPermitidas.EsOfertaPermitida(producto, pedido, servicio).ValidacionSuperada,
                "El mismo cliente en un pedido hecho a mano sí es público final");
        }

        [TestMethod]
        public void Validar_SoloProfesionales_ProfesionalLaPasa()
        {
            Marcar(OFERTA_PROPIA);
            PublicoFinal(false);

            Assert.IsTrue(Validar().ValidacionSuperada);
        }

        [TestMethod]
        public void Validar_SoloProfesionales_PublicoFinal_NoPermitidaConMotivoClaroYSinDenegacionExpresa()
        {
            Marcar(OFERTA_PROPIA);
            PublicoFinal(true);

            RespuestaValidacion r = Validar();

            Assert.IsFalse(r.ValidacionSuperada);
            Assert.IsFalse(r.AutorizadaDenegadaExpresamente, "Se pide autorización como con cualquier otra oferta no permitida");
            Assert.AreEqual(PRODUCTO, r.ProductoId);
            Assert.AreEqual("La oferta 6+1 del producto 45931 es solo para profesionales y el cliente es de público final: no se puede hacer sin autorización.",
                r.Motivo);
        }

        [TestMethod]
        public void Validar_SoloProfesionalesPeroOtraDeFamiliaParaTodos_PublicoFinalLaPasa()
        {
            Marcar(OFERTA_PROPIA);
            PublicoFinal(true);
            A.CallTo(() => servicio.BuscarOfertasPermitidas(PRODUCTO)).Returns(new List<OfertaPermitida> { Propia(), DeFamilia() });

            Assert.IsTrue(Validar().ValidacionSuperada, "La de familia sin marca le vale");
        }

        [TestMethod]
        public void Validar_OfertaDelPropioCliente_SeAplicaAunqueSeaPublicoFinal()
        {
            Marcar(OFERTA_PROPIA, OFERTA_CLIENTE);
            PublicoFinal(true);
            A.CallTo(() => servicio.BuscarOfertasPermitidas(PRODUCTO)).Returns(new List<OfertaPermitida> { Propia(), DelCliente("10458") });

            Assert.IsTrue(Validar("10458").ValidacionSuperada);
        }

        [TestMethod]
        public void Validar_Denegacion_SigueValiendoParaTodos()
        {
            // La denegación no tiene destinatarios: aunque la marca la nombrara, deniega a un profesional y a un público final.
            Marcar(OFERTA_PROPIA, 844);
            OfertaPermitida denegada = Propia(denegar: true);
            denegada.NºOrden = 844;
            A.CallTo(() => servicio.BuscarOfertasPermitidas(PRODUCTO)).Returns(new List<OfertaPermitida> { DeFamilia(), denegada });

            PublicoFinal(false);
            RespuestaValidacion profesional = Validar();
            PublicoFinal(true);
            RespuestaValidacion publico = Validar();

            Assert.IsTrue(profesional.AutorizadaDenegadaExpresamente && !profesional.ValidacionSuperada);
            Assert.IsTrue(publico.AutorizadaDenegadaExpresamente && !publico.ValidacionSuperada);
        }

        [TestMethod]
        public void Validar_ElEstadoSeLeeUnaVezPorPedido_ConElServicioCacheado()
        {
            Marcar(OFERTA_PROPIA);
            PublicoFinal(false);
            IServicioPrecios cacheado = new ServicioPreciosCacheado(servicio);
            PedidoVentaDTO pedido = Pedido(6, 1);

            _ = ValidadorOfertasPermitidas.EsOfertaPermitida(producto, pedido, cacheado);
            _ = ValidadorDescuentosPermitidos.EsDescuentoPermitido(producto, pedido, cacheado);
            _ = ValidadorOfertasPermitidas.EsOfertaPermitida(producto, pedido, cacheado);

            A.CallTo(() => servicio.EsPublicoFinal("5", "0")).MustHaveHappenedOnceExactly();
        }

        // ------------------------------------------------------------- La caché de la marca

        [TestMethod]
        public void OfertasSoloProfesionales_SinColumnas_NingunaConsulta_ConAudienciaSolaO_ConLasDos()
        {
            Assert.IsNull(OfertasSoloProfesionales.Consulta(false, false), "Sin columnas: nada, como hoy");
            StringAssert.Contains(OfertasSoloProfesionales.Consulta(true, false), "Audiencia = 1");
            StringAssert.Contains(OfertasSoloProfesionales.Consulta(true, true), "COALESCE(Destinatarios, NULLIF(Audiencia, 0)) = 1");
            StringAssert.Contains(OfertasSoloProfesionales.Consulta(true, true), "Cliente IS NULL AND Denegar = 0");
        }

        [TestMethod]
        public void OfertasSoloProfesionales_UnaLecturaHastaQueSeInvalida_YSiFallaComoHoy()
        {
            int lecturas = 0;
            OfertasSoloProfesionales.Lector = () => { lecturas++; return new HashSet<int> { 7 }; };
            OfertasSoloProfesionales.Invalidar();

            Assert.IsTrue(OfertasSoloProfesionales.EsSoloProfesionales(7));
            Assert.IsFalse(OfertasSoloProfesionales.EsSoloProfesionales(8));
            Assert.AreEqual(1, lecturas);
            OfertasSoloProfesionales.Invalidar();
            _ = OfertasSoloProfesionales.EsSoloProfesionales(7);
            Assert.AreEqual(2, lecturas);

            OfertasSoloProfesionales.Lector = () => throw new InvalidOperationException("sin base de datos");
            OfertasSoloProfesionales.Invalidar();
            Assert.IsFalse(OfertasSoloProfesionales.EsSoloProfesionales(7), "Si no se puede leer, profesional (como hoy)");
        }

        // ------------------------------------------------------------- Lo que se guarda: «Para quién» y «En la web»

        private static ResultadoPublicoOferta Resolver(PublicoOferta actual, byte? destinatarios, bool? enLaWeb, byte? audiencia = null, bool denegar = false)
            => ReglaDestinatariosOferta.Resolver(actual, destinatarios, enLaWeb, audiencia, denegar);

        [TestMethod]
        public void Resolver_NadaQueTocar_NoCambia()
        {
            ResultadoPublicoOferta r = Resolver(new PublicoOferta(1, 1), null, null);

            Assert.IsFalse(r.Cambia);
            Assert.AreEqual((byte)1, r.Publico.Audiencia);
            Assert.AreEqual((byte?)1, r.Publico.Destinatarios);
        }

        [TestMethod]
        public void Resolver_ParaQuienSinWeb_Y_EnLaWebConParaQuien()
        {
            ResultadoPublicoOferta soloPara = Resolver(PublicoOferta.Ninguno(), 1, null);
            ResultadoPublicoOferta enWeb = Resolver(PublicoOferta.Ninguno(), 2, true);

            Assert.AreEqual((byte?)1, soloPara.Publico.Destinatarios);
            Assert.AreEqual((byte)0, soloPara.Publico.Audiencia, "Elegir para quién no la pone en la web");
            Assert.AreEqual((byte?)2, enWeb.Publico.Destinatarios);
            Assert.AreEqual((byte)2, enWeb.Publico.Audiencia, "En la web la audiencia es el «Para quién»");
        }

        [TestMethod]
        public void Resolver_EnLaWebSinParaQuien_400()
        {
            Assert.AreEqual(DestinatariosOferta.MENSAJE_WEB_SIN_DESTINATARIOS, Resolver(PublicoOferta.Ninguno(), null, true).Error);
            Assert.AreEqual(DestinatariosOferta.MENSAJE_WEB_SIN_DESTINATARIOS, Resolver(new PublicoOferta(1, 1), 0, null).Error,
                "Quitar el «Para quién» a una oferta que está en la web");
        }

        [TestMethod]
        public void Resolver_CambiarParaQuienDeUnaQueEstaEnLaWeb_CambiaLaAudiencia()
        {
            ResultadoPublicoOferta r = Resolver(new PublicoOferta(1, 1), 2, null);

            Assert.IsTrue(r.Cambia);
            Assert.AreEqual((byte)2, r.Publico.Audiencia);
        }

        [TestMethod]
        public void Resolver_QuitarDeLaWeb_ConservaElParaQuien()
        {
            ResultadoPublicoOferta r = Resolver(new PublicoOferta(1, 1), null, false);

            Assert.AreEqual((byte)0, r.Publico.Audiencia);
            Assert.AreEqual((byte?)1, r.Publico.Destinatarios);
        }

        [TestMethod]
        public void Resolver_ClientesQueSoloMandanLaAudiencia()
        {
            ResultadoPublicoOferta uno = Resolver(PublicoOferta.Ninguno(), null, null, audiencia: 1);
            ResultadoPublicoOferta cero = Resolver(new PublicoOferta(2, 2), null, null, audiencia: 0);
            ResultadoPublicoOferta igual = Resolver(new PublicoOferta(1, 0), null, null, audiencia: 0);

            Assert.AreEqual((byte?)1, uno.Publico.Destinatarios, "1/2 implica el «Para quién»");
            Assert.AreEqual((byte)1, uno.Publico.Audiencia);
            Assert.AreEqual((byte)0, cero.Publico.Audiencia, "0 la quita de la web…");
            Assert.AreEqual((byte?)2, cero.Publico.Destinatarios, "…sin borrar el «Para quién»");
            Assert.AreEqual((byte?)1, igual.Publico.Destinatarios, "Un Nesto viejo que reenvía el 0 que leyó no borra el «Para quién»");
        }

        [TestMethod]
        public void Resolver_AudienciaQueContradice_400()
        {
            Assert.AreEqual(DestinatariosOferta.MENSAJE_AUDIENCIA_CONTRADICE, Resolver(PublicoOferta.Ninguno(), 1, null, audiencia: 2).Error);
            Assert.AreEqual(DestinatariosOferta.MENSAJE_AUDIENCIA_CONTRADICE, Resolver(PublicoOferta.Ninguno(), 1, false, audiencia: 1).Error);
            Assert.AreEqual(DestinatariosOferta.MENSAJE_AUDIENCIA_CONTRADICE, Resolver(PublicoOferta.Ninguno(), 1, true, audiencia: 0).Error);
            Assert.IsNull(Resolver(PublicoOferta.Ninguno(), 1, true, audiencia: 1).Error, "Los tres coherentes valen");
        }

        [TestMethod]
        public void Resolver_Denegacion()
        {
            Assert.AreEqual(DestinatariosOferta.MENSAJE_DENEGADA, Resolver(PublicoOferta.Ninguno(), 1, null, denegar: true).Error);
            Assert.AreEqual(AudienciasOferta.MENSAJE_DENEGADA, Resolver(PublicoOferta.Ninguno(), 1, true, denegar: true).Error);
            Assert.AreEqual(AudienciasOferta.MENSAJE_DENEGADA, Resolver(new PublicoOferta(1, 1), null, null, denegar: true).Error,
                "Una que estaba en la web no puede pasar a denegación sin quitarla");

            ResultadoPublicoOferta seQuita = Resolver(new PublicoOferta(1, 0), null, null, denegar: true);
            Assert.IsNull(seQuita.Error);
            Assert.IsNull(seQuita.Publico.Destinatarios, "Si la tenía guardada y pasa a denegación, se quita: vale para todos");
            Assert.IsTrue(seQuita.Cambia);
        }

        [TestMethod]
        public void Resolver_ValoresFueraDeRango_400()
        {
            Assert.AreEqual(DestinatariosOferta.MENSAJE_NO_VALIDO, Resolver(PublicoOferta.Ninguno(), 3, null).Error);
            Assert.AreEqual(AudienciasOferta.MENSAJE_NO_VALIDA, Resolver(PublicoOferta.Ninguno(), null, null, audiencia: 3).Error);
        }

        // ------------------------------------------------------------- Sugerencias de la plantilla («Puede ofrecer»)

        [TestMethod]
        public void SugerenciasPotenciar_PublicoFinal_SinLasOfertasSoloParaProfesionales()
        {
            List<CandidatoPotenciar> candidatos = new List<CandidatoPotenciar>
            {
                new CandidatoPotenciar { Producto = "A", Tipo = CandidatoPotenciar.TIPO_OFERTA, Detalle = "6+1", SoloProfesionales = true },
                new CandidatoPotenciar { Producto = "A", Tipo = CandidatoPotenciar.TIPO_NOVEDAD },
                new CandidatoPotenciar { Producto = "B", Tipo = CandidatoPotenciar.TIPO_OFERTA, Detalle = "3+1" }
            };

            Assert.AreEqual(3, MotorSugerenciasProductos.ParaElCliente(candidatos, "12345", 0).Count, "Profesional: todas");
            List<CandidatoPotenciar> publico = MotorSugerenciasProductos.ParaElCliente(candidatos, "12345", Constantes.Clientes.Estados.PUBLICO_FINAL);
            Assert.AreEqual(2, publico.Count);
            Assert.IsFalse(publico.Any(c => c.SoloProfesionales), "La novedad de A se queda; su oferta solo para profesionales, no");
        }

        // ------------------------------------------------------------- El mensaje «Ofertas» a la tienda: solo Audiencia 0/1/2, como siempre

        private static readonly DateTime AHORA = new DateTime(2026, 12, 16, 10, 0, 0);

        /// <summary>Lo que se guarda al decidir en la pantalla y el mensaje que sale de esa fila (activa si está en la web, si no retirada).</summary>
        private static OfertaSyncMessage MensajeTrasGuardar(PublicoOferta anterior, byte? destinatarios, bool? enLaWeb)
        {
            ResultadoPublicoOferta r = Resolver(anterior, destinatarios, enLaWeb);
            Assert.IsNull(r.Error, r.Error);
            FilaOfertaTienda fila = new FilaOfertaTienda
            {
                Empresa = "1", NOrden = OFERTA_PROPIA, Numero = PRODUCTO, CantidadConPrecio = 6, CantidadRegalo = 1,
                Audiencia = r.Publico.Audiencia, Destinatarios = r.Publico.Destinatarios, FechaModificacion = AHORA
            };
            AccionOfertaTienda accion = fila.Audiencia > 0 ? AccionOfertaTienda.Activa : AccionOfertaTienda.Retirada;
            return ReglaOfertaTienda.Mensaje("1", OFERTA_PROPIA, fila, accion, new[] { PRODUCTO }, "Manuel", AHORA);
        }

        [TestMethod]
        public void MensajeTienda_FueraDeLaWeb_Audiencia0_SeaCualSeaElParaQuien()
        {
            Assert.AreEqual(0, MensajeTrasGuardar(PublicoOferta.Ninguno(), null, null).Audiencia, "Sin marcar y sin «Para quién» (todas las de hoy)");
            Assert.AreEqual(0, MensajeTrasGuardar(PublicoOferta.Ninguno(), null, false).Audiencia);
            Assert.AreEqual(0, MensajeTrasGuardar(PublicoOferta.Ninguno(), 1, false).Audiencia);
            Assert.AreEqual(0, MensajeTrasGuardar(PublicoOferta.Ninguno(), 2, null).Audiencia,
                "«Para quién» = todos NO la pone en la web: si no, se publicarían todas las ofertas vigentes");
        }

        [TestMethod]
        public void MensajeTienda_EnLaWebSoloProfesionales_Audiencia1()
        {
            OfertaSyncMessage m = MensajeTrasGuardar(PublicoOferta.Ninguno(), 1, true);

            Assert.AreEqual(1, m.Audiencia);
            Assert.AreEqual(OfertaSyncMessage.ESTADO_ACTIVA, m.Estado);
        }

        [TestMethod]
        public void MensajeTienda_EnLaWebParaTodos_Audiencia2()
        {
            Assert.AreEqual(2, MensajeTrasGuardar(PublicoOferta.Ninguno(), 2, true).Audiencia);
        }

        [TestMethod]
        public void MensajeTienda_EnLaWebSinParaQuien_NoSePuedeGuardar_YLaDeAntesConAudiencia2SigueSaliendoCon2()
        {
            // «En la web» sí con «Para quién» sin elegir no se puede guardar por la API (400). Solo existe en una fila que escribió la API anterior
            // (o Nesto viejo) con la audiencia: entonces el mensaje lleva esa audiencia, que es la que ya tenía la tienda.
            Assert.AreEqual(DestinatariosOferta.MENSAJE_WEB_SIN_DESTINATARIOS, Resolver(PublicoOferta.Ninguno(), null, true).Error);
            Assert.AreEqual(2, MensajeTrasGuardar(new PublicoOferta(null, 2), null, null).Audiencia);
            Assert.AreEqual(1, MensajeTrasGuardar(new PublicoOferta(null, 1), null, null).Audiencia,
                "Una audiencia 1 de antes es «solo profesionales»: no se abre al público final por no tener la columna nueva");
        }

        [TestMethod]
        public void MensajeTienda_SinCamposNuevos()
        {
            string[] campos = typeof(OfertaSyncMessage).GetProperties().Select(p => p.Name).ToArray();

            CollectionAssert.DoesNotContain(campos, "Destinatarios");
            CollectionAssert.DoesNotContain(campos, "EnLaWeb");
            CollectionAssert.Contains(campos, "Audiencia");
        }

        [TestMethod]
        public void MensajeTienda_CambiarElParaQuienDeUnaEnLaWeb_SeRepublicaConOtraHuella()
        {
            PublicoOferta antes = new PublicoOferta(1, 1);
            OfertaSyncMessage anterior = MensajeTrasGuardar(PublicoOferta.Ninguno(), 1, true);

            OfertaSyncMessage nuevo = MensajeTrasGuardar(antes, 2, null);

            Assert.AreEqual(2, nuevo.Audiencia);
            Assert.IsTrue(ReglaOfertaTienda.HayQueAvisar(antes.Audiencia, (byte)nuevo.Audiencia), "Se programa la publicación al guardar");
            Assert.AreNotEqual(ReglaRepasoOfertasTienda.Huella(anterior), ReglaRepasoOfertasTienda.Huella(nuevo),
                "Y el repaso nocturno la manda si no salió: la huella cambia");
        }

        [TestMethod]
        public void MensajeTienda_PonerEnLaWeb_SePublica()
        {
            PublicoOferta antes = new PublicoOferta(2, 0);

            OfertaSyncMessage m = MensajeTrasGuardar(antes, null, true);

            Assert.AreEqual(2, m.Audiencia);
            Assert.IsTrue(ReglaOfertaTienda.HayQueAvisar(antes.Audiencia, (byte)m.Audiencia));
            Assert.AreEqual(AccionOfertaTienda.Activa, ReglaOfertaTienda.Decidir(new FilaOfertaTienda { Audiencia = 2, CantidadConPrecio = 6, CantidadRegalo = 1 },
                antes.Audiencia, null));
        }

        [TestMethod]
        public void MensajeTienda_QuitarDeLaWeb_LaRetira()
        {
            PublicoOferta antes = new PublicoOferta(1, 1);

            OfertaSyncMessage m = MensajeTrasGuardar(antes, null, false);

            Assert.AreEqual(0, m.Audiencia);
            Assert.AreEqual(OfertaSyncMessage.ESTADO_RETIRADA, m.Estado);
            Assert.IsTrue(ReglaOfertaTienda.HayQueAvisar(antes.Audiencia, 0));
            Assert.AreEqual(AccionOfertaTienda.Retirada, ReglaOfertaTienda.Decidir(new FilaOfertaTienda { Audiencia = 0, Destinatarios = 1 },
                antes.Audiencia, ReglaOfertaTienda.MOTIVO_AUDIENCIA_CERO));
        }

        [TestMethod]
        public void MensajeTienda_CambiarElParaQuienDeUnaFueraDeLaWeb_NoMandaNada()
        {
            // La tienda no la tiene ni la va a tener: el mensaje sería el mismo «retirada» con audiencia 0, nada que mandar.
            PublicoOferta antes = new PublicoOferta(1, 0);

            OfertaSyncMessage m = MensajeTrasGuardar(antes, 2, null);

            Assert.AreEqual(0, m.Audiencia);
            Assert.IsFalse(ReglaOfertaTienda.HayQueAvisar(antes.Audiencia, 0));
        }

        // ------------------------------------------------------------- Marcado en bloque (POST api/OfertasTienda/Audiencia/Bloque)

        [TestMethod]
        public void MarcadoEnBloque_ConLaColumna_PoneLosDosYCambiaSiElParaQuienEsOtro()
        {
            StringAssert.Contains(RepositorioAudienciaOferta.SqlMarcar(true, 1, "@p2"), "Destinatarios = @p0");
            Assert.IsFalse(RepositorioAudienciaOferta.SqlMarcar(true, 0, "@p2").Contains("Destinatarios"), "0 solo la quita de la web");
            Assert.IsFalse(RepositorioAudienciaOferta.SqlMarcar(false, 1, "@p2").Contains("Destinatarios"), "Sin la columna, la de siempre");

            Assert.IsTrue(OfertasTiendaController.CambiaEnBloque(new FilaOfertaTienda { Audiencia = 0, Destinatarios = 2 }, 1));
            Assert.IsTrue(OfertasTiendaController.CambiaEnBloque(new FilaOfertaTienda { Audiencia = 0, Destinatarios = 1 }, 1), "Pasa a la web");
            Assert.IsFalse(OfertasTiendaController.CambiaEnBloque(new FilaOfertaTienda { Audiencia = 1, Destinatarios = null }, 1), "Ya era 1");
            Assert.IsFalse(OfertasTiendaController.CambiaEnBloque(new FilaOfertaTienda { Audiencia = 0, Destinatarios = 1 }, 0));
        }
    }
}
