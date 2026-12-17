using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Threading.Tasks;
using System.Xml.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Infraestructure.Agencias.Gls;
using NestoAPI.Models;

namespace NestoAPI.Tests.Infrastructure.Agencias
{
    /// <summary>
    /// 17/12/26 (envío 251983): un pendiente de GLS con código de barras (calculado en local) solo se borra si no consta grabación
    /// aceptada Y GLS contesta que no lo tiene, con un envío de control que sí devuelve. Ninguna prueba llama a GLS.
    /// </summary>
    [TestClass]
    public class BorradoPendienteGlsTests
    {
        private const string CODIGO = "61771000123456";
        private const string CONTROL = "61771000999999";

        private static EnviosAgencia Pendiente(int agencia = Constantes.Agencias.AGENCIA_GLS, string codigo = CODIGO, short estado = -1)
            => new EnviosAgencia { Numero = 251983, Agencia = agencia, CodigoBarras = codigo, Estado = estado, Fecha = new DateTime(2026, 12, 16) };

        /// <summary>El cliente falso de GetExpCli: XML con o sin &lt;exp&gt; por código, o una excepción.</summary>
        private class ClienteTrackingFalso : IClienteTrackingGls
        {
            public Dictionary<string, Func<XDocument>> Respuestas { get; } = new Dictionary<string, Func<XDocument>>();
            public List<string> Consultados { get; } = new List<string>();

            public Task<XDocument> ConsultarAsync(string albaran)
            {
                Consultados.Add(albaran);
                return Task.FromResult(Respuestas[albaran]());
            }
        }

        private static XDocument ConExpedicion() => XDocument.Parse("<expediciones><exp><estado>EN REPARTO</estado></exp></expediciones>");
        private static XDocument SinExpedicion() => XDocument.Parse("<expediciones><Error>No se encuentra la expedición</Error></expediciones>");
        private static XDocument Caida() => throw new HttpRequestException("500");

        private static ComprobacionBorradoPendienteGls Comprobacion(ClienteTrackingFalso cliente, XElement grabacion = null, string control = CONTROL,
            bool grabacionFalla = false)
            => new ComprobacionBorradoPendienteGls(
                e => grabacionFalla ? throw new InvalidOperationException("BD") : Task.FromResult(grabacion),
                new ConsultaExpedicionGls(cliente),
                e => Task.FromResult(control));

        [TestMethod]
        public async Task GlsNoLoTieneYElControlSi_SePuedeBorrar()
        {
            var cliente = new ClienteTrackingFalso();
            cliente.Respuestas[CODIGO] = SinExpedicion;
            cliente.Respuestas[CONTROL] = ConExpedicion;

            PuedeBorrarPendienteDTO r = await Comprobacion(cliente).ComprobarAsync(Pendiente());

            Assert.IsTrue(r.PuedeBorrar);
            Assert.AreEqual(ReglaBorrarPendienteGls.NO_LO_TIENE, r.Codigo);
            CollectionAssert.AreEqual(new[] { CODIGO, CONTROL }, cliente.Consultados);
        }

        [TestMethod]
        public async Task GlsLoTiene_NoSeBorra()
        {
            var cliente = new ClienteTrackingFalso();
            cliente.Respuestas[CODIGO] = ConExpedicion;

            PuedeBorrarPendienteDTO r = await Comprobacion(cliente).ComprobarAsync(Pendiente());

            Assert.IsFalse(r.PuedeBorrar);
            Assert.AreEqual(ReglaBorrarPendienteGls.GLS_LO_TIENE, r.Codigo);
            StringAssert.Contains(r.Motivo, "GLS tiene el envío 251983");
        }

        [TestMethod]
        public async Task GlsNoResponde_NoSeBorraYSeDiceQueSePruebeMasTarde()
        {
            var cliente = new ClienteTrackingFalso();
            cliente.Respuestas[CODIGO] = Caida;

            PuedeBorrarPendienteDTO r = await Comprobacion(cliente).ComprobarAsync(Pendiente());

            Assert.IsFalse(r.PuedeBorrar);
            Assert.AreEqual(ReglaBorrarPendienteGls.GLS_NO_RESPONDE, r.Codigo);
            StringAssert.Contains(r.Motivo, "Pruebe más tarde");
        }

        // Lo que pidió Carlos: una respuesta vacía por credenciales (uid) equivocadas no es «no lo tiene»
        [TestMethod]
        public async Task RespuestaVaciaTambienDelControl_CuentaEquivocada_NoSeBorra()
        {
            var cliente = new ClienteTrackingFalso();
            cliente.Respuestas[CODIGO] = SinExpedicion;
            cliente.Respuestas[CONTROL] = SinExpedicion;

            PuedeBorrarPendienteDTO r = await Comprobacion(cliente).ComprobarAsync(Pendiente());

            Assert.IsFalse(r.PuedeBorrar);
            Assert.AreEqual(ReglaBorrarPendienteGls.NO_SE_PUEDE_SABER, r.Codigo);
        }

        [TestMethod]
        public async Task SinEnvioDeControl_NoSeBorra()
        {
            var cliente = new ClienteTrackingFalso();
            cliente.Respuestas[CODIGO] = SinExpedicion;

            PuedeBorrarPendienteDTO r = await Comprobacion(cliente, control: null).ComprobarAsync(Pendiente());

            Assert.IsFalse(r.PuedeBorrar);
            Assert.AreEqual(ReglaBorrarPendienteGls.NO_SE_PUEDE_SABER, r.Codigo);
        }

        [TestMethod]
        public async Task ElControlNoResponde_NoSeBorra()
        {
            var cliente = new ClienteTrackingFalso();
            cliente.Respuestas[CODIGO] = SinExpedicion;
            cliente.Respuestas[CONTROL] = Caida;

            PuedeBorrarPendienteDTO r = await Comprobacion(cliente).ComprobarAsync(Pendiente());

            Assert.IsFalse(r.PuedeBorrar);
            Assert.AreEqual(ReglaBorrarPendienteGls.GLS_NO_RESPONDE, r.Codigo);
        }

        [TestMethod]
        public async Task ConGrabacionAceptada_NoSeBorraNiSePreguntaAGls()
        {
            var cliente = new ClienteTrackingFalso();

            PuedeBorrarPendienteDTO r = await Comprobacion(cliente, grabacion: new XElement("Servicios")).ComprobarAsync(Pendiente());

            Assert.IsFalse(r.PuedeBorrar);
            Assert.AreEqual(ReglaBorrarPendienteGls.GRABADO_EN_GLS, r.Codigo);
            Assert.AreEqual(0, cliente.Consultados.Count);
        }

        [TestMethod]
        public async Task SinPoderLeerLaGrabacion_NoSeBorra()
        {
            var cliente = new ClienteTrackingFalso();

            PuedeBorrarPendienteDTO r = await Comprobacion(cliente, grabacionFalla: true).ComprobarAsync(Pendiente());

            Assert.IsFalse(r.PuedeBorrar);
            Assert.AreEqual(ReglaBorrarPendienteGls.NO_SE_PUEDE_SABER, r.Codigo);
            Assert.AreEqual(0, cliente.Consultados.Count);
        }

        [TestMethod]
        public async Task SinCodigo_SePuedeBorrarSinPreguntar()
        {
            var cliente = new ClienteTrackingFalso();

            PuedeBorrarPendienteDTO r = await Comprobacion(cliente).ComprobarAsync(Pendiente(codigo: "  "));

            Assert.IsTrue(r.PuedeBorrar);
            Assert.AreEqual(ReglaBorrarPendienteGls.SIN_CODIGO, r.Codigo);
            Assert.AreEqual(0, cliente.Consultados.Count);
        }

        [TestMethod]
        public async Task OtraAgenciaConCodigo_NoSeBorraComoHastaAhora()
        {
            var cliente = new ClienteTrackingFalso();

            PuedeBorrarPendienteDTO r = await Comprobacion(cliente).ComprobarAsync(Pendiente(agencia: Constantes.Agencias.AGENCIA_SENDING));

            Assert.IsFalse(r.PuedeBorrar);
            Assert.AreEqual(ReglaBorrarPendienteGls.NO_ES_GLS, r.Codigo);
            Assert.AreEqual(0, cliente.Consultados.Count);
        }

        [TestMethod]
        public async Task YaNoEstaPendiente_NoSeBorra()
        {
            var cliente = new ClienteTrackingFalso();

            PuedeBorrarPendienteDTO r = await Comprobacion(cliente).ComprobarAsync(Pendiente(estado: Constantes.Agencias.ESTADO_EN_CURSO));

            Assert.IsFalse(r.PuedeBorrar);
            Assert.AreEqual(ReglaBorrarPendienteGls.NO_PENDIENTE, r.Codigo);
        }

        [TestMethod]
        public async Task ConsultaExpedicion_RespuestaQueNoEsXml_SinRespuesta()
        {
            var cliente = new ClienteTrackingFalso();
            cliente.Respuestas[CODIGO] = () => XDocument.Parse("<html");

            Assert.AreEqual(RespuestaExpedicionGls.SinRespuesta, await new ConsultaExpedicionGls(cliente).ConsultarAsync(CODIGO));
        }
    }
}
