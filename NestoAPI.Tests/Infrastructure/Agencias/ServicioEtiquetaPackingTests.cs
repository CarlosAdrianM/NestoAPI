using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Infraestructure;
using NestoAPI.Infraestructure.Agencias;
using NestoAPI.Models;
using NestoAPI.Models.Agencias;
using NestoAPI.Models.Facturas;
using NestoAPI.Models.PreparacionAlmacen;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Security.Principal;
using System.Threading.Tasks;

namespace NestoAPI.Tests.Infrastructure.Agencias
{
    /// <summary>NestoAPI#595 (slice 5, Ariadna#13): la etiqueta de agencia desde el packing, un camino por prueba.</summary>
    [TestClass]
    public class ServicioEtiquetaPackingTests
    {
        private const int PEDIDO = 926940;
        private IPasosEtiquetaPacking pasos;
        private ILectorParametrosUsuario parametros;
        private ServicioEtiquetaPacking servicio;
        private IPrincipal usuario;
        private List<Exception> registrados;

        [TestInitialize]
        public void Preparar()
        {
            pasos = A.Fake<IPasosEtiquetaPacking>();
            parametros = A.Fake<ILectorParametrosUsuario>();
            registrados = new List<Exception>();
            usuario = new GenericPrincipal(new GenericIdentity("Andre", "Bearer"), new[] { "Almacén" });
            servicio = new ServicioEtiquetaPacking(_ => pasos, parametros, ex => registrados.Add(ex))
            {
                MotivoPedidoRetenido = (e, p, rp) => Task.FromResult<string>(null)
            };

            A.CallTo(() => pasos.LeerEnvioEnCurso(A<string>._, A<int>._)).Returns(Task.FromResult<EnviosAgencia>(null));
            A.CallTo(() => pasos.LeerEntrega("1", PEDIDO)).Returns(new EntregaParaEtiqueta { Bultos = 2 });
            A.CallTo(() => pasos.NombreAgencia(Constantes.Agencias.AGENCIA_CTT)).Returns("CTT");
            A.CallTo(() => pasos.NombreAgencia(Constantes.Agencias.AGENCIA_GLS)).Returns("GLS");
            A.CallTo(() => pasos.NombreAgencia(Constantes.Agencias.AGENCIA_CANTERAS)).Returns("Canteras");
            A.CallTo(() => pasos.Tramitar(A<int>._)).Returns(PasoEtiquetaAgencia.Bien("CTT123", 2));
            A.CallTo(() => pasos.Imprimir(A<int>._, A<string>._)).ReturnsLazily((int _, string impresora) =>
                Task.FromResult(PasoEtiquetaAgencia.Bien("CTT123", 2, impresora ?? "ZEBRA PACKING")));
        }

        private static PeticionEtiquetaPackingDTO Peticion(decimal peso = 3.5m, string impresora = null, params string[] confirmaciones)
            => new PeticionEtiquetaPackingDTO { Empresa = "1", Peso = peso, Impresora = impresora, Confirmaciones = confirmaciones.ToList() };

        private static EnviosAgencia Envio(int agencia, string codigo = "", short bultos = 2, int numero = 5001)
            => new EnviosAgencia { Numero = numero, Empresa = "1  ", Agencia = agencia, Pedido = PEDIDO, Bultos = bultos, CodigoBarras = codigo,
                Estado = Constantes.Agencias.ESTADO_EN_CURSO };

        private void CreaElEnvio(int agencia, List<string> avisos = null)
        {
            EnviosAgencia envio = Envio(agencia);
            A.CallTo(() => pasos.CrearDesdePedido(A<CrearEnvioDesdePedidoDTO>._, A<string>._)).Returns(ResultadoEnvioDesdePedido.Creado(
                new EnvioDesdePedidoDTO { Envio = envio, Origen = PropuestaEnvioDTO.ORIGEN_NUEVO, Flujo = ServicioEnvioDesdePedido.FlujoDe(agencia),
                    EtiquetaEnNesto = ServicioEnvioDesdePedido.FlujoDe(agencia) != FlujosEnvioDesdePedido.REGISTRAR_AL_IMPRIMIR,
                    Avisos = avisos ?? new List<string>() }));
        }

        private void FacturarActivado(string valor = "1")
            => A.CallTo(() => parametros.LeerParametro("1", "Andre", ServicioEtiquetaPacking.PARAMETRO_FACTURAR)).Returns(valor);

        // ------------------------------------------------------------ CTT nuevo: graba, registra e imprime

        [TestMethod]
        public async Task Ctt_Nuevo_GrabaConLasCajasDeLaEntregaRegistraEImprime()
        {
            CreaElEnvio(Constantes.Agencias.AGENCIA_CTT);

            ResultadoEtiquetaPacking resultado = await servicio.Imprimir(PEDIDO, Peticion(3.5m, null, "SinPicking"), usuario);

            Assert.AreEqual(TipoResultadoEtiquetaPacking.Hecha, resultado.Tipo);
            EtiquetaPackingDTO etiqueta = resultado.Etiqueta;
            Assert.IsTrue(etiqueta.Impresa);
            Assert.IsTrue(etiqueta.EnvioNuevo);
            Assert.IsFalse(etiqueta.Reimpresion);
            Assert.IsFalse(etiqueta.EtiquetaEnNesto);
            Assert.AreEqual(5001, etiqueta.Envio);
            Assert.AreEqual("CTT123", etiqueta.CodigoBarras);
            Assert.AreEqual("ZEBRA PACKING", etiqueta.Impresora);
            Assert.AreEqual("Etiqueta de CTT impresa en ZEBRA PACKING (2 bultos).", etiqueta.Message);
            A.CallTo(() => pasos.CrearDesdePedido(A<CrearEnvioDesdePedidoDTO>.That.Matches(p =>
                p.Empresa == "1" && p.Pedido == PEDIDO && p.Bultos == 2 && p.Peso == 3.5m && p.Confirmaciones.Single() == "SinPicking"),
                "Andre")).MustHaveHappenedOnceExactly()
                .Then(A.CallTo(() => pasos.Tramitar(5001)).MustHaveHappenedOnceExactly())
                .Then(A.CallTo(() => pasos.Imprimir(5001, null)).MustHaveHappenedOnceExactly());
        }

        [TestMethod]
        public async Task Ctt_ConImpresora_LaPasaAImprimir()
        {
            CreaElEnvio(Constantes.Agencias.AGENCIA_CTT);

            ResultadoEtiquetaPacking resultado = await servicio.Imprimir(PEDIDO, Peticion(2m, " ZEBRA2 "), usuario);

            A.CallTo(() => pasos.Imprimir(5001, "ZEBRA2")).MustHaveHappenedOnceExactly();
            Assert.AreEqual("ZEBRA2", resultado.Etiqueta.Impresora);
        }

        [TestMethod]
        public async Task Sugerencia1773_RepartoPropioDeOtraRuta_409YAlConfirmarSigue()
        {
            CreaElEnvio(Constantes.Agencias.AGENCIA_REPARTO_PROPIO);
            Conflicto409ConCodigoDTO conflicto = NestoAPI.Infraestructure.Agencias.RepartoPropio.ReglaRepartoPropioRutaAjena.Conflicto(5001, PEDIDO, "00");
            A.CallTo(() => pasos.Tramitar(5001)).ReturnsLazily(() => Task.FromResult(pasos.AvisaRutaAjena && !pasos.ConfirmarRutaAjena
                ? new PasoEtiquetaAgencia { Estado = HttpStatusCode.Conflict, Mensaje = conflicto.Message, ConflictoConCodigo = conflicto }
                : PasoEtiquetaAgencia.Bien("RP5001", 2)));
            PeticionEtiquetaPackingDTO peticion = Peticion(2m, null);
            peticion.AvisaRutaAjena = true;

            ResultadoEtiquetaPacking pregunta = await servicio.Imprimir(PEDIDO, peticion, usuario);

            Assert.AreEqual(TipoResultadoEtiquetaPacking.RutaAjena, pregunta.Tipo);
            Assert.AreEqual("REPARTO_PROPIO_RUTA_AJENA", pregunta.ConflictoConCodigo.Codigo);
            A.CallTo(() => pasos.Imprimir(A<int>._, A<string>._)).MustNotHaveHappened();

            peticion.ConfirmarRutaAjena = true;
            ResultadoEtiquetaPacking confirmado = await servicio.Imprimir(PEDIDO, peticion, usuario);

            Assert.AreEqual(TipoResultadoEtiquetaPacking.Hecha, confirmado.Tipo);
        }

        [TestMethod]
        public async Task RepartoPropio_Nuevo_GrabaRegistraConAlbaranRPEImprimeEnLaImpresoraPedida()
        {
            // NestoAPI#803 (pedido 929779, ruta AT): el envío de la 14 sale del packing con sus etiquetas RP{envío}-{N}.
            int propio = Constantes.Agencias.AGENCIA_REPARTO_PROPIO;
            CreaElEnvio(propio);
            A.CallTo(() => pasos.NombreAgencia(propio)).Returns("Reparto propio");
            A.CallTo(() => pasos.Tramitar(5001)).Returns(PasoEtiquetaAgencia.Bien("RP5001", 2));
            A.CallTo(() => pasos.Imprimir(5001, A<string>._)).ReturnsLazily((int _, string impresora) =>
                Task.FromResult(PasoEtiquetaAgencia.Bien("RP5001", 2, impresora)));

            ResultadoEtiquetaPacking resultado = await servicio.Imprimir(PEDIDO, Peticion(2m, "ZEBRA BOLSAS"), usuario);

            Assert.AreEqual(TipoResultadoEtiquetaPacking.Hecha, resultado.Tipo);
            EtiquetaPackingDTO etiqueta = resultado.Etiqueta;
            Assert.IsFalse(etiqueta.EtiquetaEnNesto);
            Assert.IsTrue(etiqueta.Impresa);
            Assert.IsTrue(etiqueta.EnvioNuevo);
            Assert.AreEqual(propio, etiqueta.Agencia);
            Assert.AreEqual("RP5001", etiqueta.CodigoBarras);
            Assert.AreEqual("Etiqueta de Reparto propio impresa en ZEBRA BOLSAS (2 bultos).", etiqueta.Message);
            A.CallTo(() => pasos.Tramitar(5001)).MustHaveHappenedOnceExactly()
                .Then(A.CallTo(() => pasos.Imprimir(5001, "ZEBRA BOLSAS")).MustHaveHappenedOnceExactly());
        }

        [TestMethod]
        public async Task RepartoPropio_YaRegistrado_SeReimprimeSinGrabarNiTramitarOtraVez()
        {
            // NestoAPI#803: el intento anterior lo dejó Tramitado con su albarán (falló la impresora): solo se imprime.
            int propio = Constantes.Agencias.AGENCIA_REPARTO_PROPIO;
            EnviosAgencia registrado = Envio(propio, "RP5001");
            registrado.Estado = Constantes.Agencias.ESTADO_TRAMITADO;
            A.CallTo(() => pasos.LeerEnvioEnCurso("1", PEDIDO)).Returns(registrado);
            A.CallTo(() => pasos.Imprimir(5001, A<string>._)).Returns(PasoEtiquetaAgencia.Bien("RP5001", 2, "ZEBRA BOLSAS"));

            EtiquetaPackingDTO etiqueta = (await servicio.Imprimir(PEDIDO, Peticion(), usuario)).Etiqueta;

            Assert.IsTrue(etiqueta.Reimpresion);
            Assert.IsTrue(etiqueta.Impresa);
            Assert.AreEqual("RP5001", etiqueta.CodigoBarras);
            A.CallTo(() => pasos.CrearDesdePedido(A<CrearEnvioDesdePedidoDTO>._, A<string>._)).MustNotHaveHappened();
            A.CallTo(() => pasos.Tramitar(A<int>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task Ctt_LosAvisosDeLaGrabacionYLaEntregaSinFotosVanEnLaRespuesta()
        {
            // NestoAPI#771: ya no se avisa por cada caja sin foto, sino si la entrega no tiene ninguna
            A.CallTo(() => pasos.LeerEntrega("1", PEDIDO)).Returns(new EntregaParaEtiqueta { Bultos = 3, BultosSinFoto = 3, Fotos = 0, OtrosPedidos = new List<int> { 926941 } });
            CreaElEnvio(Constantes.Agencias.AGENCIA_CTT, new List<string> { "La agencia no ha dado la plaza." });

            EtiquetaPackingDTO etiqueta = (await servicio.Imprimir(PEDIDO, Peticion(), usuario)).Etiqueta;

            A.CallTo(() => pasos.CrearDesdePedido(A<CrearEnvioDesdePedidoDTO>.That.Matches(p => p.Bultos == 3), A<string>._)).MustHaveHappened();
            CollectionAssert.Contains(etiqueta.Avisos, "La agencia no ha dado la plaza.");
            CollectionAssert.Contains(etiqueta.Avisos, EntregaParaEtiqueta.AVISO_SIN_FOTOS_TEXTO);
            Assert.IsTrue(etiqueta.Avisos.Any(a => a.Contains("926941")));
        }

        // ------------------------------------------------------------ lo que dice DesdePedido pasa tal cual

        [TestMethod]
        public async Task ConPendientes_DevuelveElConflictoYNoTramitaNiImprime()
        {
            var conflicto = new ConflictoEnvioDesdePedidoDTO
            {
                Pendientes = new List<AvisoPropuestaEnvio> { new AvisoPropuestaEnvio { Codigo = CodigosAvisoPropuestaEnvio.SIN_PICKING, Tipo = TiposAvisoPropuestaEnvio.CONFIRMAR, Texto = "Sin picking." } }
            };
            A.CallTo(() => pasos.CrearDesdePedido(A<CrearEnvioDesdePedidoDTO>._, A<string>._)).Returns(ResultadoEnvioDesdePedido.ConPendientes(conflicto));

            ResultadoEtiquetaPacking resultado = await servicio.Imprimir(PEDIDO, Peticion(), usuario);

            Assert.AreEqual(TipoResultadoEtiquetaPacking.Conflicto, resultado.Tipo);
            Assert.AreSame(conflicto, resultado.Conflicto);
            A.CallTo(() => pasos.Tramitar(A<int>._)).MustNotHaveHappened();
            A.CallTo(() => pasos.Imprimir(A<int>._, A<string>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task Ampliacion_NoSeConfirmaDesdeElPacking_400ParaHacerlaEnNesto()
        {
            // Los bultos de una ampliación son los del envío entero; el packing solo sabe los de esta entrega
            var conflicto = new ConflictoEnvioDesdePedidoDTO
            {
                Pendientes = new List<AvisoPropuestaEnvio>
                {
                    new AvisoPropuestaEnvio { Codigo = CodigosAvisoPropuestaEnvio.AMPLIACION, Tipo = TiposAvisoPropuestaEnvio.CONFIRMAR,
                        Texto = "Este pedido es una ampliación del envío 4999: se actualizarían los datos de ese envío y el nº total de bultos pasaría a ser 2." }
                }
            };
            A.CallTo(() => pasos.CrearDesdePedido(A<CrearEnvioDesdePedidoDTO>._, A<string>._)).Returns(ResultadoEnvioDesdePedido.ConPendientes(conflicto));

            ResultadoEtiquetaPacking resultado = await servicio.Imprimir(PEDIDO, Peticion(3m, null, "Ampliacion", "SinPicking"), usuario);

            Assert.AreEqual(TipoResultadoEtiquetaPacking.Invalida, resultado.Tipo);
            Assert.AreEqual(CodigosEtiquetaPacking.AMPLIACION, resultado.Error.Codigo);
            StringAssert.Contains(resultado.Error.Message, "Agencias de Nesto");
            // Aunque llegue confirmada, no se pasa a DesdePedido
            A.CallTo(() => pasos.CrearDesdePedido(A<CrearEnvioDesdePedidoDTO>.That.Matches(p =>
                p.Confirmaciones.Count == 1 && p.Confirmaciones[0] == "SinPicking"), A<string>._)).MustHaveHappenedOnceExactly();
            A.CallTo(() => pasos.Tramitar(A<int>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task Invalido_DevuelveElErrorDeDesdePedido()
        {
            A.CallTo(() => pasos.CrearDesdePedido(A<CrearEnvioDesdePedidoDTO>._, A<string>._)).Returns(
                ResultadoEnvioDesdePedido.Invalido(CodigosErrorEnvioDesdePedido.PESO_OBLIGATORIO, "Indique el peso."));

            ResultadoEtiquetaPacking resultado = await servicio.Imprimir(PEDIDO, Peticion(0m), usuario);

            Assert.AreEqual(TipoResultadoEtiquetaPacking.Invalida, resultado.Tipo);
            Assert.AreEqual(CodigosErrorEnvioDesdePedido.PESO_OBLIGATORIO, resultado.Error.Codigo);
            A.CallTo(() => pasos.Tramitar(A<int>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task PedidoQueNoExiste_NoEncontrado()
        {
            A.CallTo(() => pasos.CrearDesdePedido(A<CrearEnvioDesdePedidoDTO>._, A<string>._)).Returns(ResultadoEnvioDesdePedido.NoEncontrado());

            Assert.AreEqual(TipoResultadoEtiquetaPacking.NoEncontrado, (await servicio.Imprimir(PEDIDO, Peticion(), usuario)).Tipo);
        }

        [TestMethod]
        public async Task SinCajasEnElPacking_SinBultosYNoGrabaNada()
        {
            A.CallTo(() => pasos.LeerEntrega("1", PEDIDO)).Returns(new EntregaParaEtiqueta { Bultos = 0 });

            ResultadoEtiquetaPacking resultado = await servicio.Imprimir(PEDIDO, Peticion(), usuario);

            Assert.AreEqual(TipoResultadoEtiquetaPacking.Invalida, resultado.Tipo);
            Assert.AreEqual(CodigosEtiquetaPacking.SIN_BULTOS, resultado.Error.Codigo);
            A.CallTo(() => pasos.CrearDesdePedido(A<CrearEnvioDesdePedidoDTO>._, A<string>._)).MustNotHaveHappened();
        }

        // ------------------------------------------------------------ NestoAPI#740: los bultos se dicen al imprimir

        [TestMethod]
        public async Task BultosTecleados_SinCajasCerradas_GrabaElEnvioConEsosBultos()
        {
            A.CallTo(() => pasos.LeerEntrega("1", PEDIDO)).Returns(new EntregaParaEtiqueta { Bultos = 0 });
            CreaElEnvio(Constantes.Agencias.AGENCIA_CTT);
            PeticionEtiquetaPackingDTO peticion = Peticion();
            peticion.Bultos = 3;

            ResultadoEtiquetaPacking resultado = await servicio.Imprimir(PEDIDO, peticion, usuario);

            Assert.AreNotEqual(TipoResultadoEtiquetaPacking.Invalida, resultado.Tipo);
            A.CallTo(() => pasos.CrearDesdePedido(A<CrearEnvioDesdePedidoDTO>.That.Matches(p => p.Bultos == 3), A<string>._)).MustHaveHappened();
        }

        [TestMethod]
        public async Task BultosTecleados_SinPackingEnCurso_TambienValen()
        {
            A.CallTo(() => pasos.LeerEntrega("1", PEDIDO)).Returns(Task.FromResult<EntregaParaEtiqueta>(null));
            CreaElEnvio(Constantes.Agencias.AGENCIA_CTT);
            PeticionEtiquetaPackingDTO peticion = Peticion();
            peticion.Bultos = 1;

            await servicio.Imprimir(PEDIDO, peticion, usuario);

            A.CallTo(() => pasos.CrearDesdePedido(A<CrearEnvioDesdePedidoDTO>.That.Matches(p => p.Bultos == 1), A<string>._)).MustHaveHappened();
        }

        [TestMethod]
        public async Task BultosTecleados_MandanSobreLasCajas_YSinAvisoDeCajasSinFoto()
        {
            A.CallTo(() => pasos.LeerEntrega("1", PEDIDO)).Returns(new EntregaParaEtiqueta { Bultos = 2, BultosSinFoto = 2, OtrosPedidos = new List<int> { 926941 } });
            CreaElEnvio(Constantes.Agencias.AGENCIA_CTT);
            PeticionEtiquetaPackingDTO peticion = Peticion();
            peticion.Bultos = 4;

            EtiquetaPackingDTO etiqueta = (await servicio.Imprimir(PEDIDO, peticion, usuario)).Etiqueta;

            A.CallTo(() => pasos.CrearDesdePedido(A<CrearEnvioDesdePedidoDTO>.That.Matches(p => p.Bultos == 4), A<string>._)).MustHaveHappened();
            Assert.IsFalse(etiqueta.Avisos.Any(a => a.Contains("sin foto")));
            Assert.IsTrue(etiqueta.Avisos.Any(a => a.Contains("926941")), "El aviso de otros pedidos de la entrega sigue saliendo");
        }

        [TestMethod]
        public async Task BultosACero_ComoSiempre_LasCajasCerradas()
        {
            A.CallTo(() => pasos.LeerEntrega("1", PEDIDO)).Returns(new EntregaParaEtiqueta { Bultos = 2 });
            CreaElEnvio(Constantes.Agencias.AGENCIA_CTT);
            PeticionEtiquetaPackingDTO peticion = Peticion();
            peticion.Bultos = 0;

            await servicio.Imprimir(PEDIDO, peticion, usuario);

            A.CallTo(() => pasos.CrearDesdePedido(A<CrearEnvioDesdePedidoDTO>.That.Matches(p => p.Bultos == 2), A<string>._)).MustHaveHappened();
        }

        [TestMethod]
        [DataRow(-1)]
        [DataRow(ServicioEtiquetaPacking.MAXIMO_BULTOS + 1)]
        public async Task BultosFueraDeRango_400SinGrabarNada(int bultos)
        {
            PeticionEtiquetaPackingDTO peticion = Peticion();
            peticion.Bultos = bultos;

            ResultadoEtiquetaPacking resultado = await servicio.Imprimir(PEDIDO, peticion, usuario);

            Assert.AreEqual(TipoResultadoEtiquetaPacking.Invalida, resultado.Tipo);
            A.CallTo(() => pasos.CrearDesdePedido(A<CrearEnvioDesdePedidoDTO>._, A<string>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task SinPacking_SinBultos()
        {
            A.CallTo(() => pasos.LeerEntrega("1", PEDIDO)).Returns(Task.FromResult<EntregaParaEtiqueta>(null));

            Assert.AreEqual(CodigosEtiquetaPacking.SIN_BULTOS, (await servicio.Imprimir(PEDIDO, Peticion(), usuario)).Error.Codigo);
        }

        [TestMethod]
        public async Task SinEmpresa_LaDeDefecto()
        {
            CreaElEnvio(Constantes.Agencias.AGENCIA_CTT);

            _ = await servicio.Imprimir(PEDIDO, new PeticionEtiquetaPackingDTO { Peso = 1m }, usuario);

            A.CallTo(() => pasos.CrearDesdePedido(A<CrearEnvioDesdePedidoDTO>.That.Matches(p => p.Empresa == Constantes.Empresas.EMPRESA_POR_DEFECTO), A<string>._))
                .MustHaveHappenedOnceExactly();
        }

        // ------------------------------------------------------------ GLS y Canteras: la etiqueta sigue en Nesto

        [TestMethod]
        public async Task Gls_GrabaElEnvioYDiceQueLaEtiquetaSeSacaEnNesto()
        {
            FacturarActivado();
            CreaElEnvio(Constantes.Agencias.AGENCIA_GLS);

            ResultadoEtiquetaPacking resultado = await servicio.Imprimir(PEDIDO, Peticion(), usuario);

            Assert.AreEqual(TipoResultadoEtiquetaPacking.Hecha, resultado.Tipo);
            Assert.IsTrue(resultado.Etiqueta.EtiquetaEnNesto);
            Assert.IsFalse(resultado.Etiqueta.Impresa);
            Assert.AreEqual("La etiqueta de GLS hay que sacarla en Nesto.", resultado.Etiqueta.Message);
            Assert.IsTrue(resultado.Etiqueta.Avisos[0].StartsWith("El envío 5001 está grabado (2 bultos)"));
            A.CallTo(() => pasos.Tramitar(A<int>._)).MustNotHaveHappened();
            A.CallTo(() => pasos.Imprimir(A<int>._, A<string>._)).MustNotHaveHappened();
            // Se factura en Nesto al sacar la etiqueta, como hoy
            A.CallTo(() => pasos.Facturar(A<string>._, A<int>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task Gls_ConElEnvioYaGrabado_NoGrabaOtro()
        {
            A.CallTo(() => pasos.LeerEnvioEnCurso("1", PEDIDO)).Returns(Envio(Constantes.Agencias.AGENCIA_GLS, "61771234567890"));

            ResultadoEtiquetaPacking resultado = await servicio.Imprimir(PEDIDO, Peticion(), usuario);

            Assert.IsTrue(resultado.Etiqueta.EtiquetaEnNesto);
            Assert.IsFalse(resultado.Etiqueta.EnvioNuevo);
            Assert.IsTrue(resultado.Etiqueta.Avisos[0].StartsWith("El envío 5001 ya estaba grabado"));
            A.CallTo(() => pasos.CrearDesdePedido(A<CrearEnvioDesdePedidoDTO>._, A<string>._)).MustNotHaveHappened();
        }

        // ------------------------------------------------------------ NestoAPI#552 (fase 4): GLS por la API

        [TestMethod]
        public async Task Gls_ConElInterruptorEncendido_ImprimeEnElServidorSinRegistrarEnGls()
        {
            servicio.GlsEtiquetaPorApi = () => true;
            CreaElEnvio(Constantes.Agencias.AGENCIA_GLS);

            ResultadoEtiquetaPacking resultado = await servicio.Imprimir(PEDIDO, Peticion(), usuario);

            Assert.AreEqual(TipoResultadoEtiquetaPacking.Hecha, resultado.Tipo);
            Assert.IsFalse(resultado.Etiqueta.EtiquetaEnNesto);
            Assert.IsTrue(resultado.Etiqueta.Impresa);
            Assert.IsFalse(resultado.Etiqueta.Reimpresion);
            A.CallTo(() => pasos.Tramitar(A<int>._)).MustNotHaveHappened();
            A.CallTo(() => pasos.Imprimir(5001, null)).MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public async Task Gls_ConElInterruptorEncendidoYElEnvioYaGrabado_EsReimpresion()
        {
            servicio.GlsEtiquetaPorApi = () => true;
            A.CallTo(() => pasos.LeerEnvioEnCurso("1", PEDIDO)).Returns(Envio(Constantes.Agencias.AGENCIA_GLS, "61771234567890"));

            ResultadoEtiquetaPacking resultado = await servicio.Imprimir(PEDIDO, Peticion(), usuario);

            Assert.IsTrue(resultado.Etiqueta.Impresa);
            Assert.IsTrue(resultado.Etiqueta.Reimpresion);
            A.CallTo(() => pasos.Tramitar(A<int>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task GlsEmpresaEspejo_ConElInterruptorEncendido_TambienSeImprimeEnElServidor()
        {
            // NestoAPI#552 (fase 5, Carlos 27/10/26): la agencia 5 pasa a la API igual que la 1.
            servicio.GlsEtiquetaPorApi = () => true;
            CreaElEnvio(Constantes.Agencias.AGENCIA_GLS_EMPRESA_ESPEJO);

            ResultadoEtiquetaPacking resultado = await servicio.Imprimir(PEDIDO, Peticion(), usuario);

            Assert.IsFalse(resultado.Etiqueta.EtiquetaEnNesto);
            Assert.IsTrue(resultado.Etiqueta.Impresa);
            A.CallTo(() => pasos.Tramitar(A<int>._)).MustNotHaveHappened();
            A.CallTo(() => pasos.Imprimir(5001, null)).MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public async Task GlsEmpresaEspejo_ConElInterruptorApagado_SigueEnNesto()
        {
            servicio.GlsEtiquetaPorApi = () => false;
            CreaElEnvio(Constantes.Agencias.AGENCIA_GLS_EMPRESA_ESPEJO);

            ResultadoEtiquetaPacking resultado = await servicio.Imprimir(PEDIDO, Peticion(), usuario);

            Assert.IsTrue(resultado.Etiqueta.EtiquetaEnNesto);
            A.CallTo(() => pasos.Imprimir(A<int>._, A<string>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task Canteras_TambienEnNesto()
        {
            CreaElEnvio(Constantes.Agencias.AGENCIA_CANTERAS);

            ResultadoEtiquetaPacking resultado = await servicio.Imprimir(PEDIDO, Peticion(), usuario);

            Assert.IsTrue(resultado.Etiqueta.EtiquetaEnNesto);
            Assert.AreEqual("La etiqueta de Canteras hay que sacarla en Nesto.", resultado.Etiqueta.Message);
            A.CallTo(() => pasos.Tramitar(A<int>._)).MustNotHaveHappened();
        }

        // ------------------------------------------------------------ fallos: el envío queda grabado

        [TestMethod]
        public async Task FallaTramitar_ElEnvioQuedaGrabadoYNoSeImprime()
        {
            CreaElEnvio(Constantes.Agencias.AGENCIA_CTT);
            A.CallTo(() => pasos.Tramitar(5001)).Returns(PasoEtiquetaAgencia.Mal(HttpStatusCode.BadGateway, "CTT no responde"));

            ResultadoEtiquetaPacking resultado = await servicio.Imprimir(PEDIDO, Peticion(), usuario);

            Assert.AreEqual(TipoResultadoEtiquetaPacking.FalloAgencia, resultado.Tipo);
            Assert.AreEqual(CodigosEtiquetaPacking.TRAMITAR_FALLIDO, resultado.Etiqueta.Codigo);
            Assert.AreEqual(5001, resultado.Etiqueta.Envio);
            Assert.IsFalse(resultado.Etiqueta.Impresa);
            StringAssert.Contains(resultado.Etiqueta.Message, "CTT no responde.");
            StringAssert.Contains(resultado.Etiqueta.Message, "El envío está grabado");
            A.CallTo(() => pasos.Imprimir(A<int>._, A<string>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task FallaImprimir_ElEnvioQuedaRegistradoYNoSeFactura()
        {
            FacturarActivado();
            CreaElEnvio(Constantes.Agencias.AGENCIA_CTT);
            A.CallTo(() => pasos.Imprimir(5001, A<string>._)).Returns(PasoEtiquetaAgencia.Mal(HttpStatusCode.BadGateway, "La impresora ZEBRA no existe"));

            ResultadoEtiquetaPacking resultado = await servicio.Imprimir(PEDIDO, Peticion(), usuario);

            Assert.AreEqual(TipoResultadoEtiquetaPacking.FalloAgencia, resultado.Tipo);
            Assert.AreEqual(CodigosEtiquetaPacking.IMPRIMIR_FALLIDO, resultado.Etiqueta.Codigo);
            Assert.AreEqual("CTT123", resultado.Etiqueta.CodigoBarras);
            StringAssert.Contains(resultado.Etiqueta.Message, "La impresora ZEBRA no existe.");
            StringAssert.Contains(resultado.Etiqueta.Message, "registrado en CTT (albarán CTT123)");
            A.CallTo(() => pasos.Facturar(A<string>._, A<int>._)).MustNotHaveHappened();
        }

        // ------------------------------------------------------------ reintentos: sin duplicar

        [TestMethod]
        public async Task Reintento_EnvioEnCursoSinAlbaran_NoGrabaOtroYLoRegistra()
        {
            A.CallTo(() => pasos.LeerEnvioEnCurso("1", PEDIDO)).Returns(Envio(Constantes.Agencias.AGENCIA_CTT, ""));

            ResultadoEtiquetaPacking resultado = await servicio.Imprimir(PEDIDO, Peticion(), usuario);

            Assert.AreEqual(TipoResultadoEtiquetaPacking.Hecha, resultado.Tipo);
            Assert.IsFalse(resultado.Etiqueta.EnvioNuevo);
            Assert.IsFalse(resultado.Etiqueta.Reimpresion);
            A.CallTo(() => pasos.LeerEntrega(A<string>._, A<int>._)).MustNotHaveHappened();
            A.CallTo(() => pasos.CrearDesdePedido(A<CrearEnvioDesdePedidoDTO>._, A<string>._)).MustNotHaveHappened();
            A.CallTo(() => pasos.Tramitar(5001)).MustHaveHappenedOnceExactly();
            A.CallTo(() => pasos.Imprimir(5001, null)).MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public async Task Reimpresion_EnvioConAlbaran_NoTramitaYSoloImprime()
        {
            A.CallTo(() => pasos.LeerEnvioEnCurso("1", PEDIDO)).Returns(Envio(Constantes.Agencias.AGENCIA_CTT, "CTT123 "));

            ResultadoEtiquetaPacking resultado = await servicio.Imprimir(PEDIDO, Peticion(), usuario);

            Assert.IsTrue(resultado.Etiqueta.Reimpresion);
            Assert.IsTrue(resultado.Etiqueta.Impresa);
            Assert.AreEqual("Etiqueta de CTT reimpresa en ZEBRA PACKING (2 bultos).", resultado.Etiqueta.Message);
            A.CallTo(() => pasos.Tramitar(A<int>._)).MustNotHaveHappened();
            A.CallTo(() => pasos.CrearDesdePedido(A<CrearEnvioDesdePedidoDTO>._, A<string>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task Innovatrans_MismoCaminoQueCtt()
        {
            A.CallTo(() => pasos.NombreAgencia(Constantes.Agencias.AGENCIA_INNOVATRANS)).Returns("Innovatrans");
            CreaElEnvio(Constantes.Agencias.AGENCIA_INNOVATRANS);

            ResultadoEtiquetaPacking resultado = await servicio.Imprimir(PEDIDO, Peticion(), usuario);

            Assert.IsTrue(resultado.Etiqueta.Impresa);
            StringAssert.StartsWith(resultado.Etiqueta.Message, "Etiqueta de Innovatrans impresa");
            A.CallTo(() => pasos.Tramitar(5001)).MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public async Task LosPasosSeLiberanAlAcabar()
        {
            CreaElEnvio(Constantes.Agencias.AGENCIA_CTT);

            _ = await servicio.Imprimir(PEDIDO, Peticion(), usuario);

            A.CallTo(() => pasos.Dispose()).MustHaveHappenedOnceExactly();
        }

        // ------------------------------------------------------------ facturar al imprimir (#592)

        [TestMethod]
        public async Task FacturarActivado_FacturaDespuesDeImprimir()
        {
            FacturarActivado();
            CreaElEnvio(Constantes.Agencias.AGENCIA_CTT);
            var respuesta = new FacturarRutasResponseDTO();
            respuesta.Facturas.Add(new FacturaCreadaDTO { NumeroFactura = "NV26/001234", Avisos = new List<string> { "El NIF no está en la AEAT." } });
            respuesta.Albaranes.Add(new AlbaranCreadoDTO { NumeroAlbaran = 777 });
            A.CallTo(() => pasos.Facturar("1", PEDIDO)).Returns(respuesta);

            EtiquetaPackingDTO etiqueta = (await servicio.Imprimir(PEDIDO, Peticion(), usuario)).Etiqueta;

            Assert.IsTrue(etiqueta.Facturado);
            CollectionAssert.Contains(etiqueta.Avisos, $"Pedido {PEDIDO} facturado en la factura NV26/001234 (albarán 777).");
            CollectionAssert.Contains(etiqueta.Avisos, "El NIF no está en la AEAT.");
            A.CallTo(() => pasos.Imprimir(A<int>._, A<string>._)).MustHaveHappened()
                .Then(A.CallTo(() => pasos.Facturar("1", PEDIDO)).MustHaveHappenedOnceExactly());
        }

        [TestMethod]
        public async Task FacturarDesactivadoOSinParametro_NoFactura()
        {
            CreaElEnvio(Constantes.Agencias.AGENCIA_CTT);
            A.CallTo(() => parametros.LeerParametro(A<string>._, A<string>._, A<string>._)).Returns("0");

            EtiquetaPackingDTO etiqueta = (await servicio.Imprimir(PEDIDO, Peticion(), usuario)).Etiqueta;

            Assert.IsFalse(etiqueta.Facturado);
            A.CallTo(() => pasos.Facturar(A<string>._, A<int>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task FacturarFalla_LaEtiquetaSigueHechaYSeAvisa()
        {
            FacturarActivado();
            CreaElEnvio(Constantes.Agencias.AGENCIA_CTT);
            A.CallTo(() => pasos.Facturar(A<string>._, A<int>._)).ThrowsAsync(new InvalidOperationException("Su usuario no tiene permiso para facturar."));

            ResultadoEtiquetaPacking resultado = await servicio.Imprimir(PEDIDO, Peticion(), usuario);

            Assert.AreEqual(TipoResultadoEtiquetaPacking.Hecha, resultado.Tipo);
            Assert.IsTrue(resultado.Etiqueta.Impresa);
            Assert.IsFalse(resultado.Etiqueta.Facturado);
            Assert.IsTrue(resultado.Etiqueta.Avisos.Any(a => a.StartsWith($"No se ha podido facturar el pedido {PEDIDO}: Su usuario no tiene permiso")));
            Assert.AreEqual(1, registrados.Count);
        }

        [TestMethod]
        public void FacturarAlImprimir_AceptaUnoTrueYSi_ConOSinDominio()
        {
            A.CallTo(() => parametros.LeerParametro("1", "Andre", ServicioEtiquetaPacking.PARAMETRO_FACTURAR)).Returns("sí");
            A.CallTo(() => parametros.LeerParametro("1", "Pedro", ServicioEtiquetaPacking.PARAMETRO_FACTURAR)).Returns(null);

            Assert.IsTrue(servicio.FacturarAlImprimir("NUEVAVISION\\Andre"));
            Assert.IsTrue(servicio.FacturarAlImprimir("Andre"));
            Assert.IsFalse(servicio.FacturarAlImprimir("Pedro"));
            Assert.IsFalse(servicio.FacturarAlImprimir(null));
        }

        [TestMethod]
        public void ResumenFacturacion_ErroresDocumentoEnPapelYReimpresion()
        {
            var respuesta = new FacturarRutasResponseDTO();
            respuesta.PedidosConErrores.Add(new PedidoConErrorDTO { TipoError = ServicioEtiquetaPacking.TIPO_ERROR_SIN_LINEAS, MensajeError = "No tiene líneas.", Severidad = NivelSeveridad.Error });
            respuesta.PedidosConErrores.Add(new PedidoConErrorDTO { TipoError = "MantenerJunto", MensajeError = "Queda pendiente por MantenerJunto.", Severidad = NivelSeveridad.Warning });
            respuesta.Albaranes.Add(new AlbaranCreadoDTO { NumeroAlbaran = 5, DatosImpresion = new DocumentoParaImprimir() });

            List<string> primera = ServicioEtiquetaPacking.ResumenFacturacion(respuesta, PEDIDO, reimpresion: false, out bool facturado);
            List<string> reimpresion = ServicioEtiquetaPacking.ResumenFacturacion(respuesta, PEDIDO, reimpresion: true, out _);

            Assert.IsTrue(facturado);
            CollectionAssert.Contains(primera, $"Albarán 5 del pedido {PEDIDO} creado.");
            CollectionAssert.Contains(primera, "No se ha facturado: Sin líneas para facturar: No tiene líneas.");
            CollectionAssert.Contains(primera, "Queda pendiente por MantenerJunto.");
            CollectionAssert.Contains(primera, $"El pedido {PEDIDO} lleva el documento en papel: imprímalo desde Nesto.");
            Assert.IsFalse(reimpresion.Any(a => a.Contains("Sin líneas")));
        }

        // ------------------------------------------------------------ las cajas de la entrega

        [TestMethod]
        public void EntregaParaEtiqueta_UnaCajaCompartidaCuentaUnaVezYDiceLosOtrosPedidos()
        {
            var packing = new PackingAlmacenDTO
            {
                Picking = 99633,
                Entregas = new List<EntregaPackingAlmacenDTO>
                {
                    new EntregaPackingAlmacenDTO
                    {
                        Pedidos = new List<PedidoPackingAlmacenDTO> { new PedidoPackingAlmacenDTO { Pedido = PEDIDO }, new PedidoPackingAlmacenDTO { Pedido = 926941 } },
                        Bultos = new List<BultoAlmacenDTO>
                        {
                            // caja 1 compartida por los dos pedidos (la misma foto, una fila por pedido)
                            new BultoAlmacenDTO { Pedido = PEDIDO, Picking = 99633, Bulto = 1, TieneFoto = true, RutaBlob = "1/926940/a.jpg" },
                            new BultoAlmacenDTO { Pedido = 926941, Picking = 99633, Bulto = 1, TieneFoto = true, RutaBlob = "1/926940/a.jpg" },
                            // caja 2 solo del otro pedido
                            new BultoAlmacenDTO { Pedido = 926941, Picking = 99633, Bulto = 2, TieneFoto = true, RutaBlob = "1/926941/b.jpg" },
                            // caja 3 sin foto
                            new BultoAlmacenDTO { Pedido = PEDIDO, Picking = 99633, Bulto = 3, TieneFoto = false }
                        }
                    },
                    new EntregaPackingAlmacenDTO { Pedidos = new List<PedidoPackingAlmacenDTO> { new PedidoPackingAlmacenDTO { Pedido = 1 } } }
                }
            };

            EntregaParaEtiqueta entrega = EntregaParaEtiqueta.De(packing, PEDIDO);

            Assert.AreEqual(3, entrega.Bultos);
            Assert.AreEqual(1, entrega.BultosSinFoto);
            Assert.AreEqual(2, entrega.Fotos, "NestoAPI#771: las dos fotos de caja (la compartida cuenta una vez)");
            CollectionAssert.AreEqual(new List<int> { 926941 }, entrega.OtrosPedidos);
            Assert.IsNull(EntregaParaEtiqueta.De(packing, 12345));
        }

        [TestMethod]
        public async Task Issue771_CajasSinFotoPeroConFotoDelPacking_SinAviso()
        {
            A.CallTo(() => pasos.LeerEntrega("1", PEDIDO)).Returns(new EntregaParaEtiqueta { Bultos = 3, BultosSinFoto = 3, Fotos = 1 });
            CreaElEnvio(Constantes.Agencias.AGENCIA_CTT);

            EtiquetaPackingDTO etiqueta = (await servicio.Imprimir(PEDIDO, Peticion(), usuario)).Etiqueta;

            Assert.IsFalse(etiqueta.Avisos.Any(a => a.Contains("foto")), "con una foto del packing basta (mínimo 1 por entrega)");
        }

        [TestMethod]
        public async Task Issue771_SinSaberLasFotos_NoSeAvisa()
        {
            A.CallTo(() => pasos.LeerEntrega("1", PEDIDO)).Returns(new EntregaParaEtiqueta { Bultos = 2, BultosSinFoto = 2, Fotos = null });
            CreaElEnvio(Constantes.Agencias.AGENCIA_CTT);

            EtiquetaPackingDTO etiqueta = (await servicio.Imprimir(PEDIDO, Peticion(), usuario)).Etiqueta;

            Assert.IsFalse(etiqueta.Avisos.Any(a => a.Contains("foto")));
        }

        [TestMethod]
        public void Issue771_EntregaParaEtiqueta_CuentaLasFotosLibresDelPacking()
        {
            var packing = new PackingAlmacenDTO
            {
                Picking = 99633,
                Entregas = new List<EntregaPackingAlmacenDTO>
                {
                    new EntregaPackingAlmacenDTO
                    {
                        Pedidos = new List<PedidoPackingAlmacenDTO> { new PedidoPackingAlmacenDTO { Pedido = PEDIDO }, new PedidoPackingAlmacenDTO { Pedido = 926941 } },
                        Bultos = new List<BultoAlmacenDTO>
                        {
                            new BultoAlmacenDTO { Pedido = PEDIDO, Picking = 99633, Bulto = 1, TieneFoto = false },
                            new BultoAlmacenDTO { Pedido = PEDIDO, Picking = 99633, Bulto = 2, TieneFoto = false }
                        },
                        Fotos = new List<FotoPackingAlmacenDTO>
                        {
                            // la misma foto en los dos pedidos de la entrega cuenta una vez
                            new FotoPackingAlmacenDTO { Id = 1, Pedido = PEDIDO, Picking = 99633, RutaBlob = "1/926940/99633/packing-a.jpg" },
                            new FotoPackingAlmacenDTO { Id = 2, Pedido = 926941, Picking = 99633, RutaBlob = "1/926940/99633/packing-a.jpg" },
                            new FotoPackingAlmacenDTO { Id = 3, Pedido = PEDIDO, Picking = 99633, RutaBlob = "1/926940/99633/packing-b.jpg" }
                        }
                    }
                }
            };

            EntregaParaEtiqueta entrega = EntregaParaEtiqueta.De(packing, PEDIDO);

            Assert.AreEqual(2, entrega.Bultos);
            Assert.AreEqual(2, entrega.BultosSinFoto);
            Assert.AreEqual(2, entrega.Fotos);
        }

        [TestMethod]
        public void EntregaParaEtiqueta_SinPacking_LosBultosDelPedido()
        {
            EntregaParaEtiqueta entrega = EntregaParaEtiqueta.De(new[]
            {
                new BultoAlmacenDTO { Pedido = PEDIDO, Picking = 5, Bulto = 1, TieneFoto = true, RutaBlob = "x" },
                new BultoAlmacenDTO { Pedido = PEDIDO, Picking = 5, Bulto = 2, TieneFoto = true, RutaBlob = "y" }
            });

            Assert.AreEqual(2, entrega.Bultos);
            Assert.AreEqual(0, entrega.BultosSinFoto);
        }

        [TestMethod]
        public void MensajeDe_HttpErrorTextoOCuerpo()
        {
            Assert.AreEqual("CTT no responde", PasosEtiquetaPackingApi.MensajeDe("{\"Message\":\"CTT no responde\",\"Codigo\":\"AgenciaNoResponde\"}"));
            Assert.AreEqual("Primero hay que tramitar el envío.", PasosEtiquetaPackingApi.MensajeDe("\"Primero hay que tramitar el envío.\""));
            Assert.AreEqual("texto suelto", PasosEtiquetaPackingApi.MensajeDe(" texto suelto "));
            Assert.IsNull(PasosEtiquetaPackingApi.MensajeDe(""));
        }
    
        /// <summary>NestoAPI#698/#734 (29/10/26): un pedido retenido no saca etiqueta desde el packing ni graba envío.</summary>
        [TestMethod]
        public async Task Imprimir_PedidoRetenido_NoGrabaEnvioYDiceElMotivo()
        {
            servicio.MotivoPedidoRetenido = (e, p, rp) => Task.FromResult("El pedido está retenido: esperando a Administración.");

            ResultadoEtiquetaPacking resultado = await servicio.Imprimir(PEDIDO, new PeticionEtiquetaPackingDTO(), usuario);

            Assert.AreEqual(TipoResultadoEtiquetaPacking.Invalida, resultado.Tipo);
            Assert.AreEqual(CodigosEtiquetaPacking.PEDIDO_RETENIDO, resultado.Error.Codigo);
            A.CallTo(() => pasos.CrearDesdePedido(A<CrearEnvioDesdePedidoDTO>._, A<string>._)).MustNotHaveHappened();
            A.CallTo(() => pasos.Tramitar(A<int>._)).MustNotHaveHappened();
        }

        // ------------------------------------------------------------ NestoAPI#765: notas de entrega

        [TestMethod]
        public async Task Reembolso_DelPacking_VaEnLosCambiosDelEnvio()
        {
            CreaElEnvio(Constantes.Agencias.AGENCIA_CTT);
            PeticionEtiquetaPackingDTO peticion = Peticion();
            peticion.Reembolso = 45.5m;

            await servicio.Imprimir(PEDIDO, peticion, usuario);

            A.CallTo(() => pasos.CrearDesdePedido(A<CrearEnvioDesdePedidoDTO>.That.Matches(p => p.Cambios != null && p.Cambios.Reembolso == 45.5m),
                A<string>._)).MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public async Task Reembolso_Cero_TambienSeManda_LaNotaNoCobraNada()
        {
            CreaElEnvio(Constantes.Agencias.AGENCIA_CTT);
            PeticionEtiquetaPackingDTO peticion = Peticion();
            peticion.Reembolso = 0m;

            await servicio.Imprimir(PEDIDO, peticion, usuario);

            A.CallTo(() => pasos.CrearDesdePedido(A<CrearEnvioDesdePedidoDTO>.That.Matches(p => p.Cambios != null && p.Cambios.Reembolso == 0m),
                A<string>._)).MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public async Task Reembolso_SinIndicar_ElDeLaPropuestaComoSiempre()
        {
            CreaElEnvio(Constantes.Agencias.AGENCIA_CTT);

            await servicio.Imprimir(PEDIDO, Peticion(), usuario);

            A.CallTo(() => pasos.CrearDesdePedido(A<CrearEnvioDesdePedidoDTO>.That.Matches(p => p.Cambios == null), A<string>._))
                .MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public async Task Reembolso_Negativo_400SinGrabarNada()
        {
            PeticionEtiquetaPackingDTO peticion = Peticion();
            peticion.Reembolso = -1m;

            ResultadoEtiquetaPacking resultado = await servicio.Imprimir(PEDIDO, peticion, usuario);

            Assert.AreEqual(TipoResultadoEtiquetaPacking.Invalida, resultado.Tipo);
            StringAssert.Contains(resultado.Error.Message, "reembolso");
            A.CallTo(() => pasos.CrearDesdePedido(A<CrearEnvioDesdePedidoDTO>._, A<string>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task FacturarAlImprimir_NotaDeRepartoPropio_NoSeProcesa_LaProcesaFacturarRutasConSuDocumentoNE()
        {
            // Si se procesara aquí, Facturar rutas ya no la vería: ni parada (#758) ni documento NE (Ariadna no imprime documentos)
            FacturarActivado();
            CreaElEnvio(Constantes.Agencias.AGENCIA_CTT);
            A.CallTo(() => pasos.EsNotaDeRepartoPropio("1", PEDIDO)).Returns(true);

            EtiquetaPackingDTO etiqueta = (await servicio.Imprimir(PEDIDO, Peticion(), usuario)).Etiqueta;

            Assert.IsTrue(etiqueta.Impresa);
            Assert.IsFalse(etiqueta.Facturado);
            A.CallTo(() => pasos.Facturar(A<string>._, A<int>._)).MustNotHaveHappened();
            Assert.IsTrue(etiqueta.Avisos.Any(a => a.Contains("la procesa Facturar rutas")));
        }

        [TestMethod]
        public async Task FacturarAlImprimir_SiNoEsNotaDeRepartoPropio_SeFacturaComoSiempre()
        {
            FacturarActivado();
            CreaElEnvio(Constantes.Agencias.AGENCIA_CTT);
            A.CallTo(() => pasos.EsNotaDeRepartoPropio("1", PEDIDO)).Returns(false);
            A.CallTo(() => pasos.Facturar("1", PEDIDO)).Returns(new FacturarRutasResponseDTO());

            await servicio.Imprimir(PEDIDO, Peticion(), usuario);

            A.CallTo(() => pasos.Facturar("1", PEDIDO)).MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public async Task FacturarAlImprimir_SiNoSePuedeSaberSiEsNota_NoSeFactura_YQuedaEnElmah()
        {
            FacturarActivado();
            CreaElEnvio(Constantes.Agencias.AGENCIA_CTT);
            A.CallTo(() => pasos.EsNotaDeRepartoPropio("1", PEDIDO)).Throws(new InvalidOperationException("sin BD"));

            EtiquetaPackingDTO etiqueta = (await servicio.Imprimir(PEDIDO, Peticion(), usuario)).Etiqueta;

            Assert.IsTrue(etiqueta.Impresa);
            A.CallTo(() => pasos.Facturar(A<string>._, A<int>._)).MustNotHaveHappened();
            Assert.IsTrue(registrados.Any(e => e.Message.Contains("#765")));
        }

        // ------------------------------------------------------------ NestoAPI#831: la etiqueta RP de un aplazado sale

        private const string APLAZADO = "El pedido 926940 está aplazado hasta el 10/11/2026 (tiene el picking 99812 en el almacén con esa fecha de entrega).";

        /// <summary>Aplazado y no retenido: con «etiqueta del reparto propio» no bloquea; sin ella, sí.</summary>
        private void Aplazado() => servicio.MotivoPedidoRetenido = (e, p, rp) => Task.FromResult(rp ? null : APLAZADO);

        private void RepartoPropioRegistrado(DateTime? fechaReparto)
        {
            int propio = Constantes.Agencias.AGENCIA_REPARTO_PROPIO;
            EnviosAgencia envio = Envio(propio);
            envio.FechaEntrega = fechaReparto;
            A.CallTo(() => pasos.CrearDesdePedido(A<CrearEnvioDesdePedidoDTO>._, A<string>._)).Returns(ResultadoEnvioDesdePedido.Creado(
                new EnvioDesdePedidoDTO { Envio = envio, Origen = PropuestaEnvioDTO.ORIGEN_NUEVO, Flujo = ServicioEnvioDesdePedido.FlujoDe(propio), Avisos = new List<string>() }));
            A.CallTo(() => pasos.NombreAgencia(propio)).Returns("Reparto propio");
            A.CallTo(() => pasos.Tramitar(5001)).Returns(PasoEtiquetaAgencia.Bien("RP5001", 2));
            A.CallTo(() => pasos.Imprimir(5001, A<string>._)).Returns(PasoEtiquetaAgencia.Bien("RP5001", 2, "ZEBRA BOLSAS"));
        }

        [TestMethod]
        public async Task Aplazado831_RepartoPropio_SacaLaEtiquetaYNoFactura()
        {
            Aplazado();
            FacturarActivado();
            servicio.Hoy = () => new DateTime(2026, 11, 6);
            RepartoPropioRegistrado(new DateTime(2026, 11, 10));

            ResultadoEtiquetaPacking resultado = await servicio.Imprimir(PEDIDO, Peticion(), usuario);

            Assert.AreEqual(TipoResultadoEtiquetaPacking.Hecha, resultado.Tipo, resultado.Error?.Message);
            Assert.IsTrue(resultado.Etiqueta.Impresa);
            A.CallTo(() => pasos.Tramitar(5001)).MustHaveHappenedOnceExactly();
            A.CallTo(() => pasos.Facturar(A<string>._, A<int>._)).MustNotHaveHappened();
            Assert.IsTrue(resultado.Etiqueta.Avisos.Any(a => a.Contains("se reparte el 10/11") && a.Contains("Facturar rutas")),
                string.Join(" | ", resultado.Etiqueta.Avisos));
        }

        [TestMethod]
        public async Task RepartoPropio831_ConFechaDeRepartoFutura_NoFacturaAlImprimir()
        {
            FacturarActivado();
            servicio.Hoy = () => new DateTime(2026, 11, 6);
            RepartoPropioRegistrado(new DateTime(2026, 11, 9));

            ResultadoEtiquetaPacking resultado = await servicio.Imprimir(PEDIDO, Peticion(), usuario);

            Assert.AreEqual(TipoResultadoEtiquetaPacking.Hecha, resultado.Tipo);
            A.CallTo(() => pasos.Facturar(A<string>._, A<int>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task Aplazado831_OtraAgenciaYaGrabada_SigueBloqueado()
        {
            Aplazado();
            A.CallTo(() => pasos.LeerEnvioEnCurso("1", PEDIDO)).Returns(Envio(Constantes.Agencias.AGENCIA_CTT));

            ResultadoEtiquetaPacking resultado = await servicio.Imprimir(PEDIDO, Peticion(), usuario);

            Assert.AreEqual(TipoResultadoEtiquetaPacking.Invalida, resultado.Tipo);
            Assert.AreEqual(CodigosEtiquetaPacking.PEDIDO_RETENIDO, resultado.Error.Codigo);
            Assert.AreEqual(APLAZADO, resultado.Error.Message);
            A.CallTo(() => pasos.Tramitar(A<int>._)).MustNotHaveHappened();
            A.CallTo(() => pasos.Imprimir(A<int>._, A<string>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task Aplazado831_DesdePedidoLoParaPorNoSerRepartoPropio_PedidoRetenido()
        {
            Aplazado();
            A.CallTo(() => pasos.CrearDesdePedido(A<CrearEnvioDesdePedidoDTO>._, A<string>._))
                .Returns(ResultadoEnvioDesdePedido.Invalido(CodigosErrorEnvioDesdePedido.PEDIDO_RETENIDO, APLAZADO));

            ResultadoEtiquetaPacking resultado = await servicio.Imprimir(PEDIDO, Peticion(), usuario);

            Assert.AreEqual(TipoResultadoEtiquetaPacking.Invalida, resultado.Tipo);
            Assert.AreEqual(CodigosEtiquetaPacking.PEDIDO_RETENIDO, resultado.Error.Codigo);
            A.CallTo(() => pasos.Tramitar(A<int>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task Retenido831_NiSiquieraElRepartoPropio()
        {
            servicio.MotivoPedidoRetenido = (e, p, rp) => Task.FromResult("El pedido 926940 está retenido hasta nuevo aviso.");
            RepartoPropioRegistrado(new DateTime(2026, 11, 10));

            ResultadoEtiquetaPacking resultado = await servicio.Imprimir(PEDIDO, Peticion(), usuario);

            Assert.AreEqual(CodigosEtiquetaPacking.PEDIDO_RETENIDO, resultado.Error.Codigo);
            A.CallTo(() => pasos.CrearDesdePedido(A<CrearEnvioDesdePedidoDTO>._, A<string>._)).MustNotHaveHappened();
        }
        // ------------------------------------------------------------ NestoAPI#828 (S1): la factura física, en el packing

        private static FacturarRutasResponseDTO ConFacturaFisica(int pedido, string numero, string impresoEn)
        {
            var respuesta = new FacturarRutasResponseDTO();
            respuesta.Facturas.Add(new FacturaCreadaDTO
            {
                Empresa = "1", NumeroPedido = pedido, NumeroFactura = numero,
                DatosImpresion = new DocumentoParaImprimir { BytesPDF = new byte[] { 1 }, NumeroCopias = 1, TipoBandeja = TipoBandejaImpresion.Lower, ImpresoEnServidor = impresoEn }
            });
            return respuesta;
        }

        [TestMethod]
        public async Task Papel828_FacturaFisicaImpresa_DiceQueLaMetaEnLaCajaYLaMarca()
        {
            FacturarActivado();
            CreaElEnvio(Constantes.Agencias.AGENCIA_CTT);
            A.CallTo(() => pasos.Facturar("1", PEDIDO)).Returns(ConFacturaFisica(PEDIDO, "NV2617986", "HP LaserJet Algete"));

            EtiquetaPackingDTO etiqueta = (await servicio.Imprimir(PEDIDO, Peticion(), usuario)).Etiqueta;

            Assert.IsTrue(etiqueta.Facturado);
            CollectionAssert.AreEqual(new List<int> { PEDIDO }, etiqueta.PedidosFacturados);
            Assert.AreEqual("Meta en la caja la factura NV2617986 (en «HP LaserJet Algete»).", etiqueta.MeterEnLaCaja);
            Assert.AreEqual(EstadosDocumentoEnPapel.IMPRESO, etiqueta.DocumentosEnPapel.Single().Estado);
            Assert.AreEqual(5001, etiqueta.DocumentosEnPapel.Single().Envio);
            Assert.IsFalse(etiqueta.DocumentosPendientes);
            A.CallTo(() => pasos.Marcar(A<DocumentoEnPapelDTO>.That.Matches(m => m.Documento == "NV2617986" && m.Estado == EstadosDocumentoEnPapel.IMPRESO),
                AplicacionesDocumentoEnPapel.ARIADNA)).MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public async Task Papel828_LaImpresoraFalla_LaEtiquetaSaleIgualYQuedaPendiente()
        {
            FacturarActivado();
            CreaElEnvio(Constantes.Agencias.AGENCIA_CTT);
            FacturarRutasResponseDTO respuesta = ConFacturaFisica(PEDIDO, "NV2617986", null);
            respuesta.PedidosConErrores.Add(new PedidoConErrorDTO { NumeroPedido = PEDIDO, TipoError = NestoAPI.Infraestructure.Facturas.ImpresionDocumentosServidor.TIPO_ERROR,
                MensajeError = "No se ha podido imprimir la factura NV2617986 en «HP»: atasco. Imprímalo desde Nesto.", Severidad = NivelSeveridad.Warning });
            A.CallTo(() => pasos.Facturar("1", PEDIDO)).Returns(respuesta);

            ResultadoEtiquetaPacking resultado = await servicio.Imprimir(PEDIDO, Peticion(), usuario);

            Assert.AreEqual(TipoResultadoEtiquetaPacking.Hecha, resultado.Tipo);
            Assert.IsTrue(resultado.Etiqueta.Impresa);
            Assert.IsTrue(resultado.Etiqueta.DocumentosPendientes);
            Assert.IsNull(resultado.Etiqueta.MeterEnLaCaja);
            Assert.IsTrue(resultado.Etiqueta.Avisos.Any(a => a.StartsWith("La factura NV2617986 del pedido 926940 no ha salido por la impresora") && a.Contains("Reintentar impresión")));
        }

        [TestMethod]
        public async Task Papel828_RutaPropiaDeHoy_SeFacturaEImprimeEnElPacking_ComoAntesDel828()
        {
            // Carlos 10/11/26: F8 vuelve a facturar el pedido de ruta propia del día y el servidor imprime sus copias en el packing
            FacturarActivado();
            servicio.Hoy = () => new DateTime(2026, 11, 10);
            RepartoPropioRegistrado(new DateTime(2026, 11, 10));
            A.CallTo(() => pasos.RutaDelPedido("1", PEDIDO)).Returns("AT");
            FacturarRutasResponseDTO respuesta = ConFacturaFisica(PEDIDO, "NV2617986", "HP");
            respuesta.Facturas.Single().DatosImpresion.NumeroCopias = 2;
            A.CallTo(() => pasos.Facturar("1", PEDIDO)).Returns(respuesta);

            EtiquetaPackingDTO etiqueta = (await servicio.Imprimir(PEDIDO, Peticion(), usuario)).Etiqueta;

            A.CallTo(() => pasos.Facturar("1", PEDIDO)).MustHaveHappenedOnceExactly();
            Assert.IsTrue(etiqueta.Facturado);
            Assert.AreEqual(EstadosDocumentoEnPapel.IMPRESO, etiqueta.DocumentosEnPapel.Single().Estado);
            Assert.IsFalse(etiqueta.Avisos.Any(a => a.Contains("no se factura al imprimir la etiqueta")), string.Join(" | ", etiqueta.Avisos));
        }

        [TestMethod]
        public async Task Papel828_RutaPropia_RepartoDeOtroDia_SigueSinFacturar831()
        {
            FacturarActivado();
            servicio.Hoy = () => new DateTime(2026, 11, 6);
            RepartoPropioRegistrado(new DateTime(2026, 11, 9));
            A.CallTo(() => pasos.RutaDelPedido("1", PEDIDO)).Returns("AT");

            EtiquetaPackingDTO etiqueta = (await servicio.Imprimir(PEDIDO, Peticion(), usuario)).Etiqueta;

            A.CallTo(() => pasos.Facturar(A<string>._, A<int>._)).MustNotHaveHappened();
            Assert.IsTrue(etiqueta.Avisos.Any(a => a.Contains("se reparte el 09/11")), string.Join(" | ", etiqueta.Avisos));
        }
        // ------------------------------------------------------------ NestoAPI#828 (S2): toda la entrega (servir junto)

        private const int OTRO = 926941;
        private const int TERCERO = 926942;

        [TestMethod]
        public async Task Papel828_Entrega_FacturaTodosLosPedidos_UnaFacturaPorPedido()
        {
            FacturarActivado();
            CreaElEnvio(Constantes.Agencias.AGENCIA_CTT);
            A.CallTo(() => pasos.LeerEntrega("1", PEDIDO)).Returns(new EntregaParaEtiqueta { Bultos = 2, OtrosPedidos = new List<int> { OTRO } });
            A.CallTo(() => pasos.Facturar("1", PEDIDO)).Returns(ConFacturaFisica(PEDIDO, "NV2617986", "HP"));
            A.CallTo(() => pasos.Facturar("1", OTRO)).Returns(ConFacturaFisica(OTRO, "NV2617987", "HP"));

            EtiquetaPackingDTO etiqueta = (await servicio.Imprimir(PEDIDO, Peticion(), usuario)).Etiqueta;

            A.CallTo(() => pasos.Facturar("1", PEDIDO)).MustHaveHappenedOnceExactly()
                .Then(A.CallTo(() => pasos.Facturar("1", OTRO)).MustHaveHappenedOnceExactly());
            CollectionAssert.AreEqual(new List<int> { PEDIDO, OTRO }, etiqueta.PedidosFacturados);
            Assert.AreEqual(2, etiqueta.DocumentosEnPapel.Count);
            Assert.AreEqual("Meta en la caja la factura NV2617986 y la factura NV2617987 (en «HP»).", etiqueta.MeterEnLaCaja);
            CollectionAssert.Contains(etiqueta.Avisos, $"Pedido {OTRO} facturado en la factura NV2617987.");
        }

        [TestMethod]
        public async Task Papel828_Entrega_ElOtroPedidoRetenido_NoSeFacturaYSeDice()
        {
            FacturarActivado();
            CreaElEnvio(Constantes.Agencias.AGENCIA_CTT);
            A.CallTo(() => pasos.LeerEntrega("1", PEDIDO)).Returns(new EntregaParaEtiqueta { Bultos = 2, OtrosPedidos = new List<int> { OTRO, TERCERO } });
            servicio.MotivoPedidoRetenido = (e, p, rp) => Task.FromResult(p == OTRO ? "El pedido 926941 está retenido." : null);

            EtiquetaPackingDTO etiqueta = (await servicio.Imprimir(PEDIDO, Peticion(), usuario)).Etiqueta;

            A.CallTo(() => pasos.Facturar("1", OTRO)).MustNotHaveHappened();
            A.CallTo(() => pasos.Facturar("1", PEDIDO)).MustHaveHappenedOnceExactly();
            A.CallTo(() => pasos.Facturar("1", TERCERO)).MustHaveHappenedOnceExactly();
            Assert.IsTrue(etiqueta.Avisos.Any(a => a.StartsWith($"El pedido {OTRO} de la misma entrega no se factura") && a.Contains("retenido")));
        }

        [TestMethod]
        public async Task Papel828_Entrega_SiNoSeSabeSiElOtroEstaRetenido_NoSeFactura()
        {
            FacturarActivado();
            CreaElEnvio(Constantes.Agencias.AGENCIA_CTT);
            A.CallTo(() => pasos.LeerEntrega("1", PEDIDO)).Returns(new EntregaParaEtiqueta { Bultos = 2, OtrosPedidos = new List<int> { OTRO } });
            servicio.MotivoPedidoRetenido = (e, p, rp) => p == OTRO ? throw new InvalidOperationException("sin BD") : Task.FromResult<string>(null);

            EtiquetaPackingDTO etiqueta = (await servicio.Imprimir(PEDIDO, Peticion(), usuario)).Etiqueta;

            A.CallTo(() => pasos.Facturar("1", OTRO)).MustNotHaveHappened();
            Assert.IsTrue(registrados.Any(r => r.Message.Contains("#828")));
        }

        [TestMethod]
        public async Task Papel828_Reimpresion_LeeLaEntregaParaFacturarLosDemas()
        {
            // El envío ya existía (repetir F8): la entrega no se leyó para grabarlo y hay que leerla para los demás pedidos
            FacturarActivado();
            A.CallTo(() => pasos.LeerEnvioEnCurso("1", PEDIDO)).Returns(Envio(Constantes.Agencias.AGENCIA_CTT, "CTT123"));
            A.CallTo(() => pasos.LeerEntrega("1", PEDIDO)).Returns(new EntregaParaEtiqueta { Bultos = 2, OtrosPedidos = new List<int> { OTRO } });

            EtiquetaPackingDTO etiqueta = (await servicio.Imprimir(PEDIDO, Peticion(), usuario)).Etiqueta;

            Assert.IsTrue(etiqueta.Reimpresion);
            A.CallTo(() => pasos.CrearDesdePedido(A<CrearEnvioDesdePedidoDTO>._, A<string>._)).MustNotHaveHappened();
            A.CallTo(() => pasos.Facturar("1", OTRO)).MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public async Task Papel828_UnFalloInesperadoDelPapel_NoTumbaLaEtiqueta()
        {
            FacturarActivado();
            CreaElEnvio(Constantes.Agencias.AGENCIA_CTT);
            A.CallTo(() => pasos.Facturar("1", PEDIDO)).Returns(ConFacturaFisica(PEDIDO, "NV2617986", "HP"));
            var rota = A.Fake<NestoAPI.Infraestructure.Facturas.IImpresoraPapelPacking>();
            A.CallTo(() => rota.Aplicacion).Throws(new InvalidOperationException("se ha roto"));
            servicio.ImpresoraPapel = rota;

            ResultadoEtiquetaPacking resultado = await servicio.Imprimir(PEDIDO, Peticion(), usuario);

            Assert.AreEqual(TipoResultadoEtiquetaPacking.Hecha, resultado.Tipo);
            Assert.IsTrue(resultado.Etiqueta.Impresa);
            Assert.IsTrue(resultado.Etiqueta.Avisos.Any(a => a.StartsWith($"La etiqueta está hecha, pero no se ha podido terminar la factura o el papel del pedido {PEDIDO}: se ha roto")));
            Assert.IsTrue(registrados.Any(r => r.Message.Contains("#828") && r.Message.Contains("se ha roto")));
        }

        [TestMethod]
        public async Task Papel828_FacturaYCartaDelCheque_LasDosEnLaCaja()
        {
            FacturarActivado();
            CreaElEnvio(Constantes.Agencias.AGENCIA_CTT);
            FacturarRutasResponseDTO respuesta = ConFacturaFisica(PEDIDO, "NV2617986", "HP");
            respuesta.CartasChequeRegalo.Add(new CartaChequeRegaloDTO
            {
                Empresa = "1", NumeroPedido = PEDIDO, NumeroFactura = "NV2617986",
                DatosImpresion = new DocumentoParaImprimir { BytesPDF = new byte[] { 2 }, NumeroCopias = 1, ImpresoEnServidor = "HP" }
            });
            A.CallTo(() => pasos.Facturar("1", PEDIDO)).Returns(respuesta);

            EtiquetaPackingDTO etiqueta = (await servicio.Imprimir(PEDIDO, Peticion(), usuario)).Etiqueta;

            Assert.AreEqual("Meta en la caja la factura NV2617986 y la carta del cheque regalo de la factura NV2617986 (en «HP»).", etiqueta.MeterEnLaCaja);
            A.CallTo(() => pasos.Marcar(A<DocumentoEnPapelDTO>.That.Matches(m => m.Tipo == TiposDocumentoEnPapel.CARTA_CHEQUE && m.Estado == EstadosDocumentoEnPapel.IMPRESO),
                AplicacionesDocumentoEnPapel.ARIADNA)).MustHaveHappenedOnceExactly();
        }

        // ------------------------------------------------------------ NestoAPI#828 (S3): «Reintentar impresión»

        [TestMethod]
        public async Task Papel828_Reintentar_ReimprimeLoPendienteDeLaEntregaSinFacturarNiImprimirLaEtiqueta()
        {
            const int otro = 926941;
            A.CallTo(() => pasos.LeerEntrega("1", PEDIDO)).Returns(new EntregaParaEtiqueta { Bultos = 2, OtrosPedidos = new List<int> { otro } });
            A.CallTo(() => pasos.LeerEnvioEnCurso("1", PEDIDO)).Returns(Envio(Constantes.Agencias.AGENCIA_CTT, "CTT123"));
            A.CallTo(() => pasos.LeerMarcas("1", otro)).ReturnsLazily(() => Task.FromResult(new List<DocumentoEnPapelDTO>
            {
                new DocumentoEnPapelDTO { Empresa = "1", Pedido = otro, Tipo = TiposDocumentoEnPapel.FACTURA, Documento = "NV2617987", Estado = EstadosDocumentoEnPapel.PENDIENTE }
            }));
            var documentos = new NestoAPI.Models.PedidosVenta.DocumentosImpresionPedidoDTO();
            documentos.Facturas.Add(new FacturaCreadaDTO
            {
                Empresa = "1", NumeroPedido = otro, NumeroFactura = "NV2617987",
                DatosImpresion = new DocumentoParaImprimir { BytesPDF = new byte[] { 1 }, NumeroCopias = 1 }
            });
            A.CallTo(() => pasos.Regenerar("1", otro, TiposDocumentoEnPapel.FACTURA, "NV2617987")).Returns(documentos);
            var impresoraPapel = A.Fake<NestoAPI.Infraestructure.Facturas.IImpresoraPapelPacking>();
            A.CallTo(() => impresoraPapel.Aplicacion).Returns(AplicacionesDocumentoEnPapel.ARIADNA);
            A.CallTo(() => impresoraPapel.Imprimir(A<List<NestoAPI.Infraestructure.Facturas.DocumentoAImprimirEnServidor>>._, A<string>._))
                .Invokes((List<NestoAPI.Infraestructure.Facturas.DocumentoAImprimirEnServidor> docs, string _) => docs.ForEach(d => d.Datos.ImpresoEnServidor = "HP"));
            servicio.ImpresoraPapel = impresoraPapel;

            NestoAPI.Infraestructure.Facturas.ResultadoDocumentosEnPapel resultado = await servicio.ReintentarDocumentosEnPapel(PEDIDO, "1", usuario);

            Assert.AreEqual("NV2617987", resultado.Documentos.Single().Documento);
            Assert.AreEqual(EstadosDocumentoEnPapel.IMPRESO, resultado.Documentos.Single().Estado);
            Assert.AreEqual(5001, resultado.Documentos.Single().Envio);
            A.CallTo(() => pasos.Facturar(A<string>._, A<int>._)).MustNotHaveHappened();
            A.CallTo(() => pasos.Imprimir(A<int>._, A<string>._)).MustNotHaveHappened();
            A.CallTo(() => pasos.Dispose()).MustHaveHappenedOnceExactly();
        }
    }
}
