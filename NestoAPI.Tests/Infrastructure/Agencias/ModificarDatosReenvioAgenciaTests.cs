using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Controllers;
using NestoAPI.Infraestructure.Agencias;
using NestoAPI.Infraestructure.Agencias.Innovatrans;
using NestoAPI.Infraestructure.Contabilidad;
using NestoAPI.Infraestructure.Exceptions;
using NestoAPI.Models;
using NestoAPI.Tests.Controllers;
using System;
using System.Collections.Generic;
using System.Data.Entity;
using System.Data.Entity.Infrastructure;
using System.Linq;
using System.Net;
using System.Security.Claims;
using System.Threading.Tasks;
using System.Web.Http.Results;

namespace NestoAPI.Tests.Infrastructure.Agencias
{
    /// <summary>
    /// NestoAPI#597 (incidencia 509, 06/10/26): cambiar retorno, reembolso o servicio de un envío con etiqueta
    /// viva. Matriz agencia × estado de la etiqueta × campo: Innovatrans/CTT se reenvían a la agencia, GLS viaja en
    /// el cierre o se pide a mano, entregado se bloquea (409) y pendiente sigue libre.
    /// </summary>
    [TestClass]
    public class ModificarDatosReenvioAgenciaTests
    {
        private static readonly DateTime HOY = new DateTime(2026, 10, 6);
        private const string USUARIO = @"NUEVAVISION\aida";
        private const string ALBARAN_CTT = "0082800081234567";
        private const string ALBARAN_CTT_NUEVO = "0082800081239999";
        private const string ALBARAN_INNOVATRANS = "6522393001";

        private NVEntities db;
        private IContabilidadService contabilidad;
        private IFabricaAgenciasRemotas fabrica;
        private IAgenciaRemota ctt;
        private IAgenciaRemota innovatrans;
        private TramitacionEnviosService servicio;
        private readonly List<EnviosAgencia> envios = new List<EnviosAgencia>();
        private readonly List<EnvioHistoria> historiaGuardada = new List<EnvioHistoria>();
        private readonly List<(bool Exito, string Error)> auditorias = new List<(bool, string)>();
        private readonly List<ExtractoCliente> extracto = new List<ExtractoCliente>();
        private IProcedimientosExtractoCliente procedimientos;

        private class TransaccionDirecta : IAmbitoTransaccion
        {
            public Task<T> EjecutarAsync<T>(NVEntities db, Func<Task<T>> cuerpo) => cuerpo();
        }

        [TestInitialize]
        public void Setup()
        {
            db = A.Fake<NVEntities>();
            contabilidad = A.Fake<IContabilidadService>();

            DbSet<EnviosAgencia> fakeEnvios = FakeDbSet(envios);
            A.CallTo(() => fakeEnvios.Include(A<string>.Ignored)).Returns(fakeEnvios);
            A.CallTo(() => db.EnviosAgencias).Returns(fakeEnvios);
            A.CallTo(() => db.ExtractosCliente).Returns(FakeDbSet(extracto));
            DbSet<EnvioHistoria> fakeHistoria = A.Fake<DbSet<EnvioHistoria>>();
            A.CallTo(() => fakeHistoria.Add(A<EnvioHistoria>.Ignored)).Invokes((EnvioHistoria h) => historiaGuardada.Add(h)).ReturnsLazily((EnvioHistoria h) => h);
            A.CallTo(() => db.EnviosHistorias).Returns(fakeHistoria);
            A.CallTo(() => db.SaveChangesAsync()).Returns(Task.FromResult(1));
            A.CallTo(() => contabilidad.CrearLineas(db, A<List<PreContabilidad>>.Ignored)).Returns(Task.FromResult(1));
            A.CallTo(() => contabilidad.ContabilizarDiario(db, "1", "_Reembolso", USUARIO)).Returns(Task.FromResult(90001));

            ctt = A.Fake<IAgenciaRemota>();
            innovatrans = A.Fake<IAgenciaRemota>();
            fabrica = A.Fake<IFabricaAgenciasRemotas>();
            A.CallTo(() => fabrica.Crear(Constantes.Agencias.AGENCIA_CTT)).Returns(ctt);
            A.CallTo(() => fabrica.Crear(Constantes.Agencias.AGENCIA_INNOVATRANS)).Returns(innovatrans);
            A.CallTo(() => fabrica.Crear(Constantes.Agencias.AGENCIA_GLS)).Returns((IAgenciaRemota)null);

            procedimientos = A.Fake<IProcedimientosExtractoCliente>();
            servicio = new TramitacionEnviosService(db, contabilidad, () => HOY, procedimientos, new TransaccionDirecta(),
                fabrica, (envio, agencia, exito, error) => { auditorias.Add((exito, error)); return Task.CompletedTask; });
        }

        private static DbSet<T> FakeDbSet<T>(List<T> datos) where T : class
        {
            IQueryable<T> data = datos.AsQueryable();
            DbSet<T> fakeSet = A.Fake<DbSet<T>>(o => o.Implements<IQueryable<T>>().Implements<IDbAsyncEnumerable<T>>());
            A.CallTo(() => ((IQueryable<T>)fakeSet).Provider).Returns(new TestAsyncQueryProvider<T>(data.Provider));
            A.CallTo(() => ((IQueryable<T>)fakeSet).Expression).Returns(data.Expression);
            A.CallTo(() => ((IQueryable<T>)fakeSet).ElementType).Returns(data.ElementType);
            A.CallTo(() => ((IQueryable<T>)fakeSet).GetEnumerator()).ReturnsLazily(() => data.GetEnumerator());
            A.CallTo(() => ((IDbAsyncEnumerable<T>)fakeSet).GetAsyncEnumerator()).ReturnsLazily(() => new TestAsyncEnumerator<T>(data.GetEnumerator()));
            return fakeSet;
        }

        private EnviosAgencia Envio(int agencia, short estado, string codigoBarras, string nombreAgencia, decimal reembolso = 0M)
        {
            EnviosAgencia envio = new EnviosAgencia
            {
                Numero = 249483,
                Agencia = agencia,
                Empresa = "1  ",
                Cliente = "15191     ",
                Contacto = "0  ",
                Pedido = 927833,
                Vendedor = "NV ",
                Nombre = "CLIENTE",
                Direccion = "Calle Mayor 1",
                CodPostal = "28001",
                Poblacion = "MADRID",
                Peso = 2M,
                Bultos = 1,
                Reembolso = reembolso,
                Retorno = 0,
                Servicio = 48,
                Estado = estado,
                CodigoBarras = codigoBarras,
                Fecha = HOY,
                FechaEntrega = HOY.AddDays(1),
                Empresa1 = new Empresa { Número = "1  ", FormaPagoEfectivo = "EFC", DelegaciónVarios = "ALG", FormaVentaVarios = "DIR" },
                AgenciasTransporte = new AgenciaTransporte { Numero = agencia, Nombre = nombreAgencia, CuentaReembolsos = "5720000001 " }
            };
            envios.Add(envio);
            return envio;
        }

        private EnviosAgencia EnvioCtt(short estado = Constantes.Agencias.ESTADO_TRAMITADO, string codigoBarras = ALBARAN_CTT)
            => Envio(Constantes.Agencias.AGENCIA_CTT, estado, codigoBarras, "CTT");

        private EnviosAgencia EnvioGls(short estado)
            => Envio(Constantes.Agencias.AGENCIA_GLS, estado, "61771001234567", "ASM");

        private static ModificarDatosEnvioDTO SinCambios(EnviosAgencia envio) => new ModificarDatosEnvioDTO
        {
            Reembolso = envio.Reembolso,
            Retorno = envio.Retorno,
            Estado = envio.Estado,
            FechaEntrega = envio.FechaEntrega,
            Observaciones = "incidencia 509"
        };

        private static EtiquetaDataTrans Zpl() => new EtiquetaDataTrans { Tipo = "application/zpl", Codificacion = "base64", Contenido = "XlhBfkNJMTUw" };

        private void CttAcepta(Action<DatosEnvioRemoto> capturar = null)
        {
            A.CallTo(() => ctt.ModificarYEtiquetarAsync(A<DatosEnvioRemoto>.Ignored, ALBARAN_CTT))
                .Invokes((DatosEnvioRemoto d, string _) => capturar?.Invoke(d))
                .Returns(Task.FromResult(new ResultadoTramitacionRemota { Exito = true, Albaran = ALBARAN_CTT_NUEVO, Bultos = 1, Etiqueta = Zpl() }));
        }

        [TestMethod]
        public async Task CttViva_CambiaRetorno_ReenviaConAlbaranNuevoGuardaYDevuelveLaEtiqueta()
        {
            EnviosAgencia envio = EnvioCtt();
            DatosEnvioRemoto enviados = null;
            CttAcepta(d => enviados = d);
            ModificarDatosEnvioDTO datos = SinCambios(envio);
            datos.Retorno = 1;

            ResultadoModificacionEnvio resultado = await servicio.ModificarDatosAsync(envio.Numero, datos, USUARIO);

            Assert.AreEqual(1, enviados.Retorno, "a CTT va el envío YA con el retorno nuevo (adicional RET)");
            Assert.AreEqual("Calle Mayor 1", enviados.Direccion, "el resto del envío, tal cual está grabado");
            Assert.AreEqual(1, envio.Retorno);
            Assert.AreEqual(ALBARAN_CTT_NUEVO, envio.CodigoBarras, "CTT anula y registra: el envío se queda con el albarán nuevo");
            A.CallTo(() => db.SaveChangesAsync()).MustHaveHappened();
            CollectionAssert.AreEqual(new[] { "Retorno", "CodigoBarras" }, historiaGuardada.Select(h => h.Campo).ToArray());
            Assert.AreEqual(ALBARAN_CTT, historiaGuardada[1].ValorAnterior, "queda rastro del albarán anulado");

            Assert.IsTrue(resultado.ReenviadoAAgencia);
            Assert.AreEqual(ALBARAN_CTT_NUEVO, resultado.Albaran);
            Assert.IsFalse(resultado.Reimpresion, "albarán nuevo, no reimpresión");
            Assert.AreEqual("XlhBfkNJMTUw", resultado.EtiquetaContenido);
            Assert.AreEqual("base64", resultado.EtiquetaCodificacion);
            StringAssert.Contains(resultado.Aviso, "Reenviado a CTT con albarán nuevo " + ALBARAN_CTT_NUEVO);
            StringAssert.Contains(resultado.Aviso, "etiqueta nueva");
            Assert.AreEqual(1, auditorias.Count);
            Assert.IsTrue(auditorias[0].Exito);
        }

        [TestMethod]
        public async Task CttViva_CambiaServicio_ReenviaConElServicioNuevo()
        {
            EnviosAgencia envio = EnvioCtt(Constantes.Agencias.ESTADO_EN_CURSO);
            DatosEnvioRemoto enviados = null;
            CttAcepta(d => enviados = d);
            ModificarDatosEnvioDTO datos = SinCambios(envio);
            datos.Servicio = 24;

            ResultadoModificacionEnvio resultado = await servicio.ModificarDatosAsync(envio.Numero, datos, USUARIO);

            Assert.AreEqual(24, enviados.Servicio);
            Assert.AreEqual(24, envio.Servicio);
            Assert.AreEqual("48", historiaGuardada.Single(h => h.Campo == "Servicio").ValorAnterior);
            Assert.IsTrue(resultado.ReenviadoAAgencia);
        }

        [TestMethod]
        public async Task CttViva_AgenciaRechaza_502ConSuMotivoYBdIntacta()
        {
            EnviosAgencia envio = EnvioCtt();
            A.CallTo(() => ctt.ModificarYEtiquetarAsync(A<DatosEnvioRemoto>.Ignored, ALBARAN_CTT))
                .Returns(Task.FromResult(new ResultadoTramitacionRemota { Exito = false, Error = "CTT no permite anular el envío: ya recogido" }));
            ModificarDatosEnvioDTO datos = SinCambios(envio);
            datos.Retorno = 1;

            NestoBusinessException ex = await Assert.ThrowsExceptionAsync<NestoBusinessException>(() => servicio.ModificarDatosAsync(envio.Numero, datos, USUARIO));

            Assert.AreEqual(HttpStatusCode.BadGateway, ex.StatusCode);
            StringAssert.Contains(ex.Message, "ya recogido");
            Assert.AreEqual(0, envio.Retorno);
            Assert.AreEqual(ALBARAN_CTT, envio.CodigoBarras);
            Assert.AreEqual(0, historiaGuardada.Count);
            A.CallTo(() => db.SaveChangesAsync()).MustNotHaveHappened();
            Assert.IsFalse(auditorias.Single().Exito, "el rechazo queda auditado");
        }

        [TestMethod]
        public async Task CttViva_ErrorDeConexion_502YBdIntacta()
        {
            EnviosAgencia envio = EnvioCtt();
            A.CallTo(() => ctt.ModificarYEtiquetarAsync(A<DatosEnvioRemoto>.Ignored, A<string>.Ignored))
                .ThrowsAsync(new AgenciaRemotaException("CTT no responde"));
            ModificarDatosEnvioDTO datos = SinCambios(envio);
            datos.Retorno = 1;

            NestoBusinessException ex = await Assert.ThrowsExceptionAsync<NestoBusinessException>(() => servicio.ModificarDatosAsync(envio.Numero, datos, USUARIO));

            Assert.AreEqual(HttpStatusCode.BadGateway, ex.StatusCode);
            Assert.AreEqual(0, envio.Retorno);
            A.CallTo(() => db.SaveChangesAsync()).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task CttViva_NoResponde_MensajeClaroConElCodigoYLoCrudoDentro()
        {
            // Sugerencia 507: el mismo aviso que al tramitar, en vez de «CTT no ha aceptado el cambio…: … HTTP 500 …».
            EnviosAgencia envio = EnvioCtt();
            var crudo = new AgenciaRemotaException("CTT (Manifiesto) respondió HTTP 500: CONNECTIVITY") { EsTransitoria = true };
            A.CallTo(() => ctt.ModificarYEtiquetarAsync(A<DatosEnvioRemoto>.Ignored, A<string>.Ignored)).ThrowsAsync(crudo);
            ModificarDatosEnvioDTO datos = SinCambios(envio);
            datos.Retorno = 1;

            NestoBusinessException ex = await Assert.ThrowsExceptionAsync<NestoBusinessException>(() => servicio.ModificarDatosAsync(envio.Numero, datos, USUARIO));

            Assert.AreEqual(HttpStatusCode.BadGateway, ex.StatusCode);
            Assert.AreEqual(FallosAgenciaRemota.CODIGO_NO_RESPONDE, ex.GetErrorCode());
            Assert.AreEqual(FallosAgenciaRemota.MensajeNoResponde("CTT"), ex.Message);
            Assert.AreSame(crudo, ex.InnerException);
            Assert.AreEqual(0, envio.Retorno);
            Assert.IsFalse(auditorias.Single().Exito);
        }

        [TestMethod]
        public async Task CttViva_NoContestaATiempo_AvisaDeComprobarEnLaWebQueNoSeHaCreadoYa()
        {
            // Sugerencia 507 (13/10/26): CTT reenvía el cambio anulando y registrando un albarán nuevo; con un timeout pudo crearlo.
            EnviosAgencia envio = EnvioCtt();
            A.CallTo(() => ctt.ModificarCreaEnvioNuevo).Returns(true);
            var timeout = new AgenciaRemotaException("CTT (Manifiesto): la petición agotó el tiempo de espera.",
                new TaskCanceledException()) { EsTransitoria = true };
            A.CallTo(() => ctt.ModificarYEtiquetarAsync(A<DatosEnvioRemoto>.Ignored, A<string>.Ignored)).ThrowsAsync(timeout);
            ModificarDatosEnvioDTO datos = SinCambios(envio);
            datos.Retorno = 1;

            NestoBusinessException ex = await Assert.ThrowsExceptionAsync<NestoBusinessException>(() => servicio.ModificarDatosAsync(envio.Numero, datos, USUARIO));

            Assert.AreEqual(FallosAgenciaRemota.CODIGO_NO_RESPONDE, ex.GetErrorCode());
            Assert.AreEqual(FallosAgenciaRemota.MensajeNoResponde("CTT", puedeHaberseCreado: true), ex.Message);
            Assert.AreEqual(0, envio.Retorno);
        }

        [TestMethod]
        public async Task AgenciaQueModificaElMismoAlbaran_NoContestaATiempo_NoAvisaDeComprobar()
        {
            // Innovatrans modifica el mismo albarán: un timeout no puede dejar un envío de más
            EnviosAgencia envio = EnvioCtt();
            A.CallTo(() => ctt.ModificarCreaEnvioNuevo).Returns(false);
            A.CallTo(() => ctt.ModificarYEtiquetarAsync(A<DatosEnvioRemoto>.Ignored, A<string>.Ignored))
                .ThrowsAsync(new AgenciaRemotaException("timeout", new TaskCanceledException()) { EsTransitoria = true });
            ModificarDatosEnvioDTO datos = SinCambios(envio);
            datos.Retorno = 1;

            NestoBusinessException ex = await Assert.ThrowsExceptionAsync<NestoBusinessException>(() => servicio.ModificarDatosAsync(envio.Numero, datos, USUARIO));

            Assert.AreEqual(FallosAgenciaRemota.MensajeNoResponde("CTT"), ex.Message);
        }

        [TestMethod]
        public async Task CttViva_SoloObservacionesEstadoYFecha_NoLlamaALaAgencia()
        {
            EnviosAgencia envio = EnvioCtt();
            ModificarDatosEnvioDTO datos = SinCambios(envio);
            datos.Estado = Constantes.Agencias.ESTADO_INCIDENTADO;
            datos.FechaEntrega = HOY.AddDays(3);

            ResultadoModificacionEnvio resultado = await servicio.ModificarDatosAsync(envio.Numero, datos, USUARIO);

            A.CallTo(() => ctt.ModificarYEtiquetarAsync(A<DatosEnvioRemoto>.Ignored, A<string>.Ignored)).MustNotHaveHappened();
            Assert.AreEqual(Constantes.Agencias.ESTADO_INCIDENTADO, envio.Estado);
            Assert.IsNull(resultado.Aviso);
            Assert.IsFalse(resultado.ReenviadoAAgencia);
        }

        [TestMethod]
        public async Task CttViva_Rehusar_NoLlamaALaAgencia()
        {
            // «Rehusar»: el paquete vuelve; es contabilidad (RHS), no un cambio que la agencia tenga que leer.
            EnviosAgencia envio = EnvioCtt();
            ModificarDatosEnvioDTO datos = SinCambios(envio);
            datos.Retorno = 3;
            datos.Rehusar = true;

            _ = await Assert.ThrowsExceptionAsync<NestoBusinessException>(() => servicio.ModificarDatosAsync(envio.Numero, datos, USUARIO),
                "sin movimiento en el extracto el rehúse falla, pero por su motivo de siempre");

            A.CallTo(() => ctt.ModificarYEtiquetarAsync(A<DatosEnvioRemoto>.Ignored, A<string>.Ignored)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task InnovatransViva_CambiaReembolso_ModificaConElMismoAlbaranYContabiliza()
        {
            EnviosAgencia envio = Envio(Constantes.Agencias.AGENCIA_INNOVATRANS, Constantes.Agencias.ESTADO_TRAMITADO, ALBARAN_INNOVATRANS, "Innovatrans", reembolso: 0M);
            DatosEnvioRemoto enviados = null;
            A.CallTo(() => innovatrans.ModificarYEtiquetarAsync(A<DatosEnvioRemoto>.Ignored, ALBARAN_INNOVATRANS))
                .Invokes((DatosEnvioRemoto d, string _) => enviados = d)
                .Returns(Task.FromResult(new ResultadoTramitacionRemota { Exito = true, Albaran = ALBARAN_INNOVATRANS, Bultos = 1, Etiqueta = Zpl() }));
            ModificarDatosEnvioDTO datos = SinCambios(envio);
            datos.Reembolso = 45.90M;

            ResultadoModificacionEnvio resultado = await servicio.ModificarDatosAsync(envio.Numero, datos, USUARIO);

            Assert.AreEqual(45.90M, enviados.Reembolso);
            Assert.AreEqual(45.90M, envio.Reembolso);
            Assert.AreEqual(ALBARAN_INNOVATRANS, envio.CodigoBarras);
            Assert.AreEqual(90001, resultado.Asiento, "el cambio de reembolso se contabiliza como siempre");
            Assert.IsTrue(resultado.Reimpresion, "Innovatrans modifica: mismo albarán, etiqueta reimpresa");
            CollectionAssert.AreEqual(new[] { "Reembolso" }, resultado.CamposModificados);
            StringAssert.Contains(resultado.Aviso, "Modificado en Innovatrans");
        }

        [TestMethod]
        public async Task CttEnCursoSinTramitar_CambiaReembolso_ReenviaYGuardaSinContabilizar()
        {
            // Regresión 04/12/26 (envío 251932 de CTT): sin tramitar no hay nada contabilizado del reembolso; se contabiliza al
            // tramitar con el importe que tenga entonces. Cambiarlo no deshace ni rehace nada.
            EnviosAgencia envio = Envio(Constantes.Agencias.AGENCIA_CTT, (short)Constantes.Agencias.ESTADO_EN_CURSO, ALBARAN_CTT, "CTT", reembolso: 645.06M);
            CttAcepta();
            ModificarDatosEnvioDTO datos = SinCambios(envio);
            datos.Reembolso = 0M;

            ResultadoModificacionEnvio resultado = await servicio.ModificarDatosAsync(envio.Numero, datos, USUARIO);

            Assert.AreEqual(0M, envio.Reembolso);
            Assert.AreEqual(0, resultado.Asiento);
            Assert.AreEqual("Reembolso", historiaGuardada.First().Campo);
            A.CallTo(() => contabilidad.CrearLineas(A<NVEntities>.Ignored, A<List<PreContabilidad>>.Ignored)).MustNotHaveHappened();
            A.CallTo(() => procedimientos.DesliquidarAsync(A<NVEntities>.Ignored, A<string>.Ignored, A<int>.Ignored)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task GlsSinCerrar_CambiaRetorno_LibreConAvisoDelCierre()
        {
            EnviosAgencia envio = EnvioGls(Constantes.Agencias.ESTADO_EN_CURSO);
            ModificarDatosEnvioDTO datos = SinCambios(envio);
            datos.Retorno = 1;

            ResultadoModificacionEnvio resultado = await servicio.ModificarDatosAsync(envio.Numero, datos, USUARIO);

            Assert.AreEqual(1, envio.Retorno);
            A.CallTo(() => db.SaveChangesAsync()).MustHaveHappened();
            Assert.AreEqual("El cambio viajará a GLS en el cierre del día", resultado.Aviso);
            Assert.IsFalse(resultado.ReenviadoAAgencia);
            Assert.AreEqual(0, auditorias.Count);
        }

        [TestMethod]
        public async Task GlsCerrada_CambiaRetorno_SoloEnNestoConAvisoDePedirloALaAgencia()
        {
            EnviosAgencia envio = EnvioGls(Constantes.Agencias.ESTADO_TRAMITADO);
            ModificarDatosEnvioDTO datos = SinCambios(envio);
            datos.Retorno = 1;

            ResultadoModificacionEnvio resultado = await servicio.ModificarDatosAsync(envio.Numero, datos, USUARIO);

            Assert.AreEqual(1, envio.Retorno);
            Assert.AreEqual(TramitacionEnviosService.AVISO_PEDIR_A_LA_AGENCIA, resultado.Aviso);
            StringAssert.Contains(resultado.Aviso, "solo se ha guardado en Nesto");
        }

        [TestMethod]
        public async Task Entregado_CambiaRetorno_409SinTocarNada()
        {
            EnviosAgencia envio = EnvioCtt(Constantes.Agencias.ESTADO_ENTREGADO);
            ModificarDatosEnvioDTO datos = SinCambios(envio);
            datos.Retorno = 1;

            NestoBusinessException ex = await Assert.ThrowsExceptionAsync<NestoBusinessException>(() => servicio.ModificarDatosAsync(envio.Numero, datos, USUARIO));

            Assert.AreEqual(HttpStatusCode.Conflict, ex.StatusCode);
            Assert.AreEqual($"El envío {envio.Numero} ya está entregado/recogido: el siguiente albarán crea un envío nuevo con su propio retorno/reembolso.", ex.Message);
            Assert.AreEqual(0, envio.Retorno);
            A.CallTo(() => db.SaveChangesAsync()).MustNotHaveHappened();
            A.CallTo(() => ctt.ModificarYEtiquetarAsync(A<DatosEnvioRemoto>.Ignored, A<string>.Ignored)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task RetornoYaRecibido_CambiaReembolso_409()
        {
            EnviosAgencia envio = EnvioGls(Constantes.Agencias.ESTADO_TRAMITADO);
            envio.FechaRetornoRecibido = HOY;
            ModificarDatosEnvioDTO datos = SinCambios(envio);
            datos.Reembolso = 10M;

            NestoBusinessException ex = await Assert.ThrowsExceptionAsync<NestoBusinessException>(() => servicio.ModificarDatosAsync(envio.Numero, datos, USUARIO));

            Assert.AreEqual(HttpStatusCode.Conflict, ex.StatusCode);
            Assert.AreEqual(0M, envio.Reembolso);
        }

        [TestMethod]
        public async Task Entregado_SoloEstado_SigueLibre()
        {
            EnviosAgencia envio = EnvioCtt(Constantes.Agencias.ESTADO_ENTREGADO);
            ModificarDatosEnvioDTO datos = SinCambios(envio);
            datos.Estado = Constantes.Agencias.ESTADO_TRAMITADO;

            _ = await servicio.ModificarDatosAsync(envio.Numero, datos, USUARIO);

            Assert.AreEqual(Constantes.Agencias.ESTADO_TRAMITADO, envio.Estado);
        }

        [TestMethod]
        public async Task TramitarAMano_EnCursoConReembolsoATramitado_NoSeGuardaNiLlamaALaAgencia()
        {
            // Carlos 04/12/26: el reembolso solo se contabiliza en el camino normal de tramitar; pasando el estado a mano no se
            // contabilizaría nunca (y aquí tampoco, porque se mira el estado ANTERIOR).
            EnviosAgencia envio = Envio(Constantes.Agencias.AGENCIA_CTT, (short)Constantes.Agencias.ESTADO_EN_CURSO, ALBARAN_CTT, "CTT", reembolso: 645.06M);
            ModificarDatosEnvioDTO datos = SinCambios(envio);
            datos.Estado = Constantes.Agencias.ESTADO_TRAMITADO;

            NestoAPI.Infraestructure.Exceptions.NestoBusinessException ex = await Assert.ThrowsExceptionAsync<NestoAPI.Infraestructure.Exceptions.NestoBusinessException>(
                () => servicio.ModificarDatosAsync(envio.Numero, datos, USUARIO));

            StringAssert.Contains(ex.Message, "Tramítelo por el camino normal");
            Assert.AreEqual(System.Net.HttpStatusCode.BadRequest, ex.StatusCode);
            Assert.AreEqual((short)Constantes.Agencias.ESTADO_EN_CURSO, envio.Estado);
            Assert.AreEqual(0, historiaGuardada.Count);
            A.CallTo(() => db.SaveChangesAsync()).MustNotHaveHappened();
            A.CallTo(() => ctt.ModificarYEtiquetarAsync(A<DatosEnvioRemoto>.Ignored, A<string>.Ignored)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task TramitarAMano_EnCursoSinReembolsoATramitado_SeGuarda()
        {
            EnviosAgencia envio = EnvioCtt((short)Constantes.Agencias.ESTADO_EN_CURSO);
            ModificarDatosEnvioDTO datos = SinCambios(envio);
            datos.Estado = Constantes.Agencias.ESTADO_TRAMITADO;

            _ = await servicio.ModificarDatosAsync(envio.Numero, datos, USUARIO);

            Assert.AreEqual(Constantes.Agencias.ESTADO_TRAMITADO, envio.Estado);
        }

        [TestMethod]
        public async Task TramitarAMano_TramitadoConReembolsoAEntregado_SeGuarda()
        {
            EnviosAgencia envio = Envio(Constantes.Agencias.AGENCIA_CTT, Constantes.Agencias.ESTADO_TRAMITADO, ALBARAN_CTT, "CTT", reembolso: 645.06M);
            ModificarDatosEnvioDTO datos = SinCambios(envio);
            datos.Estado = Constantes.Agencias.ESTADO_ENTREGADO;

            _ = await servicio.ModificarDatosAsync(envio.Numero, datos, USUARIO);

            Assert.AreEqual(Constantes.Agencias.ESTADO_ENTREGADO, envio.Estado);
        }

        [TestMethod]
        public async Task Pendiente_CambiaRetorno_LibreSinLlamar()
        {
            EnviosAgencia envio = EnvioCtt((short)Constantes.Agencias.ESTADO_PENDIENTE, codigoBarras: null);
            ModificarDatosEnvioDTO datos = SinCambios(envio);
            datos.Retorno = 1;

            ResultadoModificacionEnvio resultado = await servicio.ModificarDatosAsync(envio.Numero, datos, USUARIO);

            Assert.AreEqual(1, envio.Retorno);
            Assert.IsNull(resultado.Aviso);
            A.CallTo(() => ctt.ModificarYEtiquetarAsync(A<DatosEnvioRemoto>.Ignored, A<string>.Ignored)).MustNotHaveHappened();
        }

        // ===== Sugerencia 544 (Aida, 08/10/26): un envío devuelto nunca cobra el reembolso =====

        private EnviosAgencia EnvioCttDevuelto(decimal reembolso = 147.09M)
        {
            EnviosAgencia envio = Envio(Constantes.Agencias.AGENCIA_CTT, Constantes.Agencias.ESTADO_DEVUELTO, ALBARAN_CTT, "CTT", reembolso);
            envio.Numero = 249193;
            envio.Pedido = 927159;
            return envio;
        }

        [TestMethod]
        public async Task Devuelto_QuitaReembolso_SinLlamarALaAgenciaYContabiliza()
        {
            // El caso de Aida: envío 249193 de CTT devuelto con 147,09 de reembolso. Antes, 409.
            EnviosAgencia envio = EnvioCttDevuelto();
            ModificarDatosEnvioDTO datos = SinCambios(envio);
            datos.Reembolso = 0M;

            ResultadoModificacionEnvio resultado = await servicio.ModificarDatosAsync(envio.Numero, datos, USUARIO);

            Assert.AreEqual(0M, envio.Reembolso);
            Assert.AreEqual(90001, resultado.Asiento, "se deshace el reembolso en _Reembolso, como en cualquier cambio manual");
            CollectionAssert.AreEqual(new[] { "Reembolso" }, resultado.CamposModificados);
            Assert.AreEqual(TramitacionEnviosService.AVISO_REEMBOLSO_DEVUELTO, resultado.Aviso);
            Assert.IsFalse(resultado.ReenviadoAAgencia);
            Assert.AreEqual(ALBARAN_CTT, envio.CodigoBarras, "sin albarán nuevo: la etiqueta ya no está viva");
            A.CallTo(() => ctt.ModificarYEtiquetarAsync(A<DatosEnvioRemoto>.Ignored, A<string>.Ignored)).MustNotHaveHappened();
            Assert.AreEqual(0, auditorias.Count);
            A.CallTo(() => contabilidad.CrearLineas(db, A<List<PreContabilidad>>.That.Matches(l =>
                l.Count == 1 && l[0].Debe == 147.09M && l[0].Concepto.StartsWith("Deshago Reembolso 927159")))).MustHaveHappened();
        }

        [TestMethod]
        public async Task Devuelto_ConRetornoYaRecibido_TambienDejaQuitarElReembolso()
        {
            EnviosAgencia envio = EnvioCttDevuelto();
            envio.FechaRetornoRecibido = HOY;
            ModificarDatosEnvioDTO datos = SinCambios(envio);
            datos.Reembolso = 0M;

            _ = await servicio.ModificarDatosAsync(envio.Numero, datos, USUARIO);

            Assert.AreEqual(0M, envio.Reembolso);
        }

        [TestMethod]
        public async Task Devuelto_CambiaRetorno_Sigue409()
        {
            EnviosAgencia envio = EnvioCttDevuelto();
            ModificarDatosEnvioDTO datos = SinCambios(envio);
            datos.Retorno = 1;

            NestoBusinessException ex = await Assert.ThrowsExceptionAsync<NestoBusinessException>(() => servicio.ModificarDatosAsync(envio.Numero, datos, USUARIO));

            Assert.AreEqual(HttpStatusCode.Conflict, ex.StatusCode);
            Assert.AreEqual(0, envio.Retorno);
        }

        [TestMethod]
        public async Task Devuelto_CambiaReembolsoYRetornoALaVez_Sigue409()
        {
            EnviosAgencia envio = EnvioCttDevuelto();
            ModificarDatosEnvioDTO datos = SinCambios(envio);
            datos.Reembolso = 0M;
            datos.Retorno = 1;

            NestoBusinessException ex = await Assert.ThrowsExceptionAsync<NestoBusinessException>(() => servicio.ModificarDatosAsync(envio.Numero, datos, USUARIO));

            Assert.AreEqual(HttpStatusCode.Conflict, ex.StatusCode);
            Assert.AreEqual(147.09M, envio.Reembolso);
        }

        // ===== NestoAPI#809 (Aida, transferencia CTT 20261103_002): entregado y sin pagar, el reembolso se iguala a lo que cobró la agencia =====

        private static readonly DateTime TRAMITADO = new DateTime(2026, 10, 27);

        private EnviosAgencia EnvioCttEntregado(decimal reembolso = 182.44M)
        {
            // El caso real: envío 250264, pedido 928370, CTT entregado con 182,44 y CTT cobró 175,93.
            EnviosAgencia envio = Envio(Constantes.Agencias.AGENCIA_CTT, Constantes.Agencias.ESTADO_ENTREGADO, ALBARAN_CTT, "CTT", reembolso);
            envio.Numero = 250264;
            envio.Pedido = 928370;
            envio.Fecha = TRAMITADO;
            return envio;
        }

        /// <summary>El S/Pago que liquidó la factura al contabilizar el reembolso (en la fecha que se diga).</summary>
        private ExtractoCliente PagoReembolsoLiquidado(EnviosAgencia envio, DateTime fecha)
        {
            ExtractoCliente pago = new ExtractoCliente
            {
                Nº_Orden = 7777001,
                Empresa = envio.Empresa,
                Número = envio.Cliente,
                Contacto = envio.Contacto,
                Fecha = fecha,
                TipoApunte = Constantes.ExtractosCliente.TiposApunte.PAGO,
                Concepto = TramitacionEnviosService.GenerarConcepto(envio),
                Importe = -envio.Reembolso,
                ImportePdte = 0M,
                Nº_Documento = envio.Pedido.ToString()
            };
            extracto.Add(pago);
            return pago;
        }

        private TramitacionEnviosService ServicioConRegistro(IRegistroReembolsosAlEntregar registro)
            => new TramitacionEnviosService(db, contabilidad, () => HOY, procedimientos, new TransaccionDirecta(),
                fabrica, (e, agencia, exito, error) => { auditorias.Add((exito, error)); return Task.CompletedTask; }, registro);

        [TestMethod]
        public async Task EntregadoSinPagar_CambiaSoloElReembolso_SinLlamarALaAgenciaConAsientoYAviso()
        {
            EnviosAgencia envio = EnvioCttEntregado();
            ModificarDatosEnvioDTO datos = SinCambios(envio);
            datos.Reembolso = 175.93M;

            ResultadoModificacionEnvio resultado = await servicio.ModificarDatosAsync(envio.Numero, datos, USUARIO);

            Assert.AreEqual(175.93M, envio.Reembolso);
            Assert.AreEqual(Constantes.Agencias.ESTADO_ENTREGADO, envio.Estado);
            Assert.AreEqual(90001, resultado.Asiento);
            CollectionAssert.AreEqual(new[] { "Reembolso" }, resultado.CamposModificados);
            Assert.AreEqual("Reembolso", historiaGuardada.Single().Campo);
            Assert.AreEqual("Envío entregado: el reembolso se cambia solo en Nesto (lo que cobró la agencia), sin avisar a la agencia.", resultado.Aviso);
            Assert.IsFalse(resultado.ReenviadoAAgencia);
            Assert.AreEqual(ALBARAN_CTT, envio.CodigoBarras);
            A.CallTo(() => ctt.ModificarYEtiquetarAsync(A<DatosEnvioRemoto>.Ignored, A<string>.Ignored)).MustNotHaveHappened();
            Assert.AreEqual(0, auditorias.Count);
            A.CallTo(() => contabilidad.CrearLineas(db, A<List<PreContabilidad>>.That.Matches(l =>
                l.Count == 2
                && l[0].Debe == 182.44M && l[0].Concepto.StartsWith("Deshago Reembolso 928370")
                && l[1].Haber == 175.93M && l[1].Concepto.StartsWith("Rehago Reembolso 928370")))).MustHaveHappened();
        }

        [TestMethod]
        public async Task EntregadoSinPagar_ContabilizadoAlTramitar_DesliquidaElPagoDeLaFechaDelEnvio()
        {
            // Los de octubre: el S/Pago se apuntó al tramitar, con la fecha del envío.
            EnviosAgencia envio = EnvioCttEntregado();
            ExtractoCliente pago = PagoReembolsoLiquidado(envio, TRAMITADO);
            ModificarDatosEnvioDTO datos = SinCambios(envio);
            datos.Reembolso = 175.93M;

            _ = await servicio.ModificarDatosAsync(envio.Numero, datos, USUARIO);

            A.CallTo(() => procedimientos.DesliquidarAsync(db, "1", pago.Nº_Orden)).MustHaveHappenedOnceExactly();
            A.CallTo(() => contabilidad.CrearLineas(db, A<List<PreContabilidad>>.That.Matches(l =>
                l.Count == 2 && l[0].Debe == 182.44M && l[0].Liquidado == pago.Nº_Orden && l[1].Haber == 175.93M))).MustHaveHappened();
        }

        [TestMethod]
        public async Task EntregadoSinPagar_DiferidoContabilizadoAlEntregar_DesliquidaElPagoDeLaFechaContable()
        {
            // NestoAPI#742: el S/Pago se apuntó al entregar; su fecha es la que guardó el registro, no la del envío.
            DateTime entregado = new DateTime(2026, 10, 29);
            EnviosAgencia envio = EnvioCttEntregado();
            ExtractoCliente pago = PagoReembolsoLiquidado(envio, entregado);
            IRegistroReembolsosAlEntregar registro = A.Fake<IRegistroReembolsosAlEntregar>();
            A.CallTo(() => registro.LeerAsync(envio.Numero)).Returns(Task.FromResult(
                new RegistroReembolsoAlEntregar { EnvioId = envio.Numero, Asiento = 88001, FechaContable = entregado }));
            servicio = ServicioConRegistro(registro);
            ModificarDatosEnvioDTO datos = SinCambios(envio);
            datos.Reembolso = 175.93M;

            ResultadoModificacionEnvio resultado = await servicio.ModificarDatosAsync(envio.Numero, datos, USUARIO);

            Assert.AreEqual(90001, resultado.Asiento);
            Assert.AreEqual(175.93M, envio.Reembolso);
            A.CallTo(() => procedimientos.DesliquidarAsync(db, "1", pago.Nº_Orden)).MustHaveHappenedOnceExactly();
            A.CallTo(() => contabilidad.CrearLineas(db, A<List<PreContabilidad>>.That.Matches(l =>
                l.Count == 2 && l[0].Debe == 182.44M && l[0].Liquidado == pago.Nº_Orden && l[1].Haber == 175.93M))).MustHaveHappened();
        }

        [TestMethod]
        public async Task EntregadoSinPagar_DiferidoContabilizadoAlEntregar_NoBuscaElPagoEnLaFechaDelEnvio()
        {
            // Si se buscara con la fecha de tramitar, no se desliquidaría el S/Pago que de verdad liquidó la factura.
            DateTime entregado = new DateTime(2026, 10, 29);
            EnviosAgencia envio = EnvioCttEntregado();
            ExtractoCliente pagoEnFechaDeTramitar = PagoReembolsoLiquidado(envio, TRAMITADO);
            IRegistroReembolsosAlEntregar registro = A.Fake<IRegistroReembolsosAlEntregar>();
            A.CallTo(() => registro.LeerAsync(envio.Numero)).Returns(Task.FromResult(
                new RegistroReembolsoAlEntregar { EnvioId = envio.Numero, Asiento = 88001, FechaContable = entregado }));
            servicio = ServicioConRegistro(registro);
            ModificarDatosEnvioDTO datos = SinCambios(envio);
            datos.Reembolso = 175.93M;

            _ = await servicio.ModificarDatosAsync(envio.Numero, datos, USUARIO);

            A.CallTo(() => procedimientos.DesliquidarAsync(A<NVEntities>.Ignored, A<string>.Ignored, pagoEnFechaDeTramitar.Nº_Orden)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task EntregadoSinPagar_DiferidoAunSinContabilizar_SoloElCampoSinApuntes()
        {
            EnviosAgencia envio = EnvioCttEntregado();
            IRegistroReembolsosAlEntregar registro = A.Fake<IRegistroReembolsosAlEntregar>();
            A.CallTo(() => registro.LeerAsync(envio.Numero)).Returns(Task.FromResult(new RegistroReembolsoAlEntregar { EnvioId = envio.Numero }));
            servicio = ServicioConRegistro(registro);
            ModificarDatosEnvioDTO datos = SinCambios(envio);
            datos.Reembolso = 175.93M;

            ResultadoModificacionEnvio resultado = await servicio.ModificarDatosAsync(envio.Numero, datos, USUARIO);

            Assert.AreEqual(175.93M, envio.Reembolso);
            Assert.AreEqual(0, resultado.Asiento);
            A.CallTo(() => contabilidad.CrearLineas(A<NVEntities>.Ignored, A<List<PreContabilidad>>.Ignored)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task EntregadoSinPagar_CambiaRetorno_Sigue409()
        {
            EnviosAgencia envio = EnvioCttEntregado();
            ModificarDatosEnvioDTO datos = SinCambios(envio);
            datos.Retorno = 1;

            NestoBusinessException ex = await Assert.ThrowsExceptionAsync<NestoBusinessException>(() => servicio.ModificarDatosAsync(envio.Numero, datos, USUARIO));

            Assert.AreEqual(HttpStatusCode.Conflict, ex.StatusCode);
            Assert.AreEqual(0, envio.Retorno);
        }

        [TestMethod]
        public async Task EntregadoSinPagar_CambiaReembolsoYRetornoALaVez_Sigue409()
        {
            EnviosAgencia envio = EnvioCttEntregado();
            ModificarDatosEnvioDTO datos = SinCambios(envio);
            datos.Reembolso = 175.93M;
            datos.Retorno = 1;

            NestoBusinessException ex = await Assert.ThrowsExceptionAsync<NestoBusinessException>(() => servicio.ModificarDatosAsync(envio.Numero, datos, USUARIO));

            Assert.AreEqual(HttpStatusCode.Conflict, ex.StatusCode);
            Assert.AreEqual(182.44M, envio.Reembolso);
            A.CallTo(() => db.SaveChangesAsync()).MustNotHaveHappened();
            A.CallTo(() => contabilidad.CrearLineas(A<NVEntities>.Ignored, A<List<PreContabilidad>>.Ignored)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task EntregadoSinPagar_CambiaReembolsoYServicio_Sigue409()
        {
            EnviosAgencia envio = EnvioCttEntregado();
            ModificarDatosEnvioDTO datos = SinCambios(envio);
            datos.Reembolso = 175.93M;
            datos.Servicio = 24;

            NestoBusinessException ex = await Assert.ThrowsExceptionAsync<NestoBusinessException>(() => servicio.ModificarDatosAsync(envio.Numero, datos, USUARIO));

            Assert.AreEqual(HttpStatusCode.Conflict, ex.StatusCode);
            Assert.AreEqual(182.44M, envio.Reembolso);
        }

        [TestMethod]
        public async Task EntregadoYaPagadoPorLaAgencia_CambiaReembolso_YaEstaCobrado()
        {
            EnviosAgencia envio = EnvioCttEntregado();
            envio.FechaPagoReembolso = HOY;
            ModificarDatosEnvioDTO datos = SinCambios(envio);
            datos.Reembolso = 175.93M;

            NestoBusinessException ex = await Assert.ThrowsExceptionAsync<NestoBusinessException>(() => servicio.ModificarDatosAsync(envio.Numero, datos, USUARIO));

            Assert.AreEqual("No se puede modificar este envío, porque ya está cobrado", ex.Message);
            Assert.AreEqual(182.44M, envio.Reembolso);
            A.CallTo(() => contabilidad.CrearLineas(A<NVEntities>.Ignored, A<List<PreContabilidad>>.Ignored)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task RepartoPropioEntregado_CambiaReembolso_NoEntraPorAquiSigue409()
        {
            EnviosAgencia envio = Envio(Constantes.Agencias.AGENCIA_REPARTO_PROPIO, Constantes.Agencias.ESTADO_ENTREGADO, "RP249483", "Reparto propio", 50M);
            envio.FechaPagoReembolso = HOY; // #778: nace pagado
            ModificarDatosEnvioDTO datos = SinCambios(envio);
            datos.Reembolso = 40M;

            NestoBusinessException ex = await Assert.ThrowsExceptionAsync<NestoBusinessException>(() => servicio.ModificarDatosAsync(envio.Numero, datos, USUARIO));

            Assert.AreEqual(HttpStatusCode.Conflict, ex.StatusCode);
            Assert.AreEqual(50M, envio.Reembolso);
        }

        [TestMethod]
        public void EsCambioSoloDeReembolsoDeUnEntregadoSinPagar_RepartoPropioSinFechaDePago_TampocoEntra()
        {
            EnviosAgencia envio = Envio(Constantes.Agencias.AGENCIA_REPARTO_PROPIO, Constantes.Agencias.ESTADO_ENTREGADO, "RP249483", "Reparto propio", 50M);
            ModificarDatosEnvioDTO datos = SinCambios(envio);
            datos.Reembolso = 40M;

            Assert.IsFalse(TramitacionEnviosService.EsCambioSoloDeReembolsoDeUnEntregadoSinPagar(envio, datos));
        }

        [TestMethod]
        public async Task QuitarReembolsoDevuelto_PorLaViaManualConElUsuarioDelSistema()
        {
            EnviosAgencia envio = EnvioCttDevuelto();
            const string SISTEMA = "SeguimientoEnvios";
            A.CallTo(() => contabilidad.ContabilizarDiario(db, "1", "_Reembolso", SISTEMA)).Returns(Task.FromResult(90002));

            ResultadoModificacionEnvio resultado = await servicio.QuitarReembolsoDevueltoAsync(envio.Numero, SISTEMA);

            Assert.AreEqual(0M, envio.Reembolso);
            Assert.AreEqual(Constantes.Agencias.ESTADO_DEVUELTO, envio.Estado, "el estado no se toca");
            Assert.AreEqual(90002, resultado.Asiento);
            EnvioHistoria fila = historiaGuardada.Single();
            Assert.AreEqual("Reembolso", fila.Campo);
            Assert.AreEqual(SISTEMA, fila.Usuario);
            Assert.AreEqual(TramitacionEnviosService.OBSERVACIONES_REEMBOLSO_DEVUELTO, fila.Observaciones);
            A.CallTo(() => contabilidad.CrearLineas(db, A<List<PreContabilidad>>.That.Matches(l => l.Single().Usuario == SISTEMA))).MustHaveHappened();
            A.CallTo(() => ctt.ModificarYEtiquetarAsync(A<DatosEnvioRemoto>.Ignored, A<string>.Ignored)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task QuitarReembolsoDevuelto_NoDevueltoSinReembolsoOYaPagado_NoHaceNada()
        {
            EnviosAgencia entregado = Envio(Constantes.Agencias.AGENCIA_CTT, Constantes.Agencias.ESTADO_ENTREGADO, ALBARAN_CTT, "CTT", 50M);
            entregado.Numero = 1;
            EnviosAgencia sinReembolso = Envio(Constantes.Agencias.AGENCIA_CTT, Constantes.Agencias.ESTADO_DEVUELTO, ALBARAN_CTT, "CTT", 0M);
            sinReembolso.Numero = 2;
            EnviosAgencia pagado = Envio(Constantes.Agencias.AGENCIA_CTT, Constantes.Agencias.ESTADO_DEVUELTO, ALBARAN_CTT, "CTT", 30M);
            pagado.Numero = 3;
            pagado.FechaPagoReembolso = HOY;

            Assert.IsNull(await servicio.QuitarReembolsoDevueltoAsync(1, USUARIO));
            Assert.IsNull(await servicio.QuitarReembolsoDevueltoAsync(2, USUARIO));
            Assert.IsNull(await servicio.QuitarReembolsoDevueltoAsync(3, USUARIO));
            Assert.IsNull(await servicio.QuitarReembolsoDevueltoAsync(99, USUARIO));

            Assert.AreEqual(50M, entregado.Reembolso);
            Assert.AreEqual(30M, pagado.Reembolso);
            A.CallTo(() => db.SaveChangesAsync()).MustNotHaveHappened();
            A.CallTo(() => contabilidad.CrearLineas(A<NVEntities>.Ignored, A<List<PreContabilidad>>.Ignored)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task CttViva_AceptaPeroFallaLaBd_500ConLosDosAlbaranes()
        {
            EnviosAgencia envio = EnvioCtt();
            CttAcepta();
            A.CallTo(() => db.SaveChangesAsync()).ThrowsAsync(new InvalidOperationException("timeout"));
            ModificarDatosEnvioDTO datos = SinCambios(envio);
            datos.Retorno = 1;

            NestoBusinessException ex = await Assert.ThrowsExceptionAsync<NestoBusinessException>(() => servicio.ModificarDatosAsync(envio.Numero, datos, USUARIO));

            Assert.AreEqual(HttpStatusCode.InternalServerError, ex.StatusCode);
            StringAssert.Contains(ex.Message, ALBARAN_CTT_NUEVO);
            StringAssert.Contains(ex.Message, ALBARAN_CTT);
        }
    }

    /// <summary>NestoAPI#597: el endpoint traduce los StatusCode de la excepción de negocio (409, 502).</summary>
    [TestClass]
    public class ModificarDatosEnvioControllerCodigosTests
    {
        private ITramitacionEnviosService fakeServicio;
        private EnviosAgenciasController controller;

        [TestInitialize]
        public void Setup()
        {
            fakeServicio = A.Fake<ITramitacionEnviosService>();
            controller = new EnviosAgenciasController(A.Fake<NVEntities>(), fakeServicio);
            controller.User = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim(ClaimTypes.Name, @"NUEVAVISION\aida") }, "Bearer"));
        }

        [DataTestMethod]
        [DataRow(HttpStatusCode.Conflict)]
        [DataRow(HttpStatusCode.BadGateway)]
        public async Task ModificarDatosEnvio_ExcepcionConCodigo_DevuelveEseCodigoConElTexto(HttpStatusCode codigo)
        {
            A.CallTo(() => fakeServicio.ModificarDatosAsync(A<int>.Ignored, A<ModificarDatosEnvioDTO>.Ignored, A<string>.Ignored))
                .Throws(new NestoBusinessException("motivo") { StatusCode = codigo });

            var resultado = await controller.ModificarDatosEnvio(1, new ModificarDatosEnvioDTO()) as NegotiatedContentResult<string>;

            Assert.IsNotNull(resultado);
            Assert.AreEqual(codigo, resultado.StatusCode);
            Assert.AreEqual("motivo", resultado.Content);
        }

        [TestMethod]
        public async Task ModificarDatosEnvio_AgenciaNoResponde_502ConMessageCodigoYDetalle()
        {
            A.CallTo(() => fakeServicio.ModificarDatosAsync(A<int>.Ignored, A<ModificarDatosEnvioDTO>.Ignored, A<string>.Ignored))
                .Throws(new NestoBusinessException(FallosAgenciaRemota.MensajeNoResponde("CTT"),
                    new ErrorContext { ErrorCode = FallosAgenciaRemota.CODIGO_NO_RESPONDE },
                    new AgenciaRemotaException("CTT (Manifiesto) respondió HTTP 500: CONNECTIVITY") { EsTransitoria = true })
                { StatusCode = HttpStatusCode.BadGateway });

            var resultado = await controller.ModificarDatosEnvio(1, new ModificarDatosEnvioDTO()) as ResponseMessageResult;

            Assert.IsNotNull(resultado);
            Assert.AreEqual(HttpStatusCode.BadGateway, resultado.Response.StatusCode);
            var cuerpo = Newtonsoft.Json.Linq.JObject.Parse(await resultado.Response.Content.ReadAsStringAsync());
            Assert.AreEqual(EnviosAgenciasController.CODIGO_AGENCIA_NO_RESPONDE, (string)cuerpo["Codigo"]);
            Assert.AreEqual(FallosAgenciaRemota.MensajeNoResponde("CTT"), (string)cuerpo["Message"]);
            StringAssert.Contains((string)cuerpo["Detalle"], "CONNECTIVITY");
        }
    }
}
