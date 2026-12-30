using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Infraestructure.CanalesExternos.Amazon;
using NestoAPI.Models.CanalesExternos;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading;
using System.Threading.Tasks;

namespace NestoAPI.Tests.Infrastructure.CanalesExternos.Amazon
{
    /// <summary>NestoAPI#917 corte 3: el PATCH de la cantidad, con un HttpMessageHandler falso (nunca Amazon).</summary>
    [TestClass]
    public class AmazonListadosGatewayTests
    {
        private AmazonFalso amazon;
        private List<TimeSpan> esperas;

        private AmazonListadosGateway Gateway()
        {
            var credenciales = A.Fake<IAmazonCredencialStore>();
            A.CallTo(() => credenciales.Obtener()).Returns(new AmazonSpApiCredencial { ClientId = "id", ClientSecret = "secreto", RefreshToken = "refresco" });
            esperas = new List<TimeSpan>();
            return new AmazonListadosGateway(credenciales, new AmazonSpApiOpciones(), new HttpClient(amazon), t => { esperas.Add(t); return Task.CompletedTask; });
        }

        [TestInitialize]
        public void Inicializar() => amazon = new AmazonFalso();

        [TestMethod]
        public async Task Cambiar_ElCuerpoExacto_SoloLaCantidadDelCanalPropio_YLaRuta()
        {
            amazon.Responder(HttpStatusCode.OK, @"{""sku"":""41677/2"",""status"":""ACCEPTED"",""submissionId"":""s-1"",""issues"":[]}");

            RespuestaCambioListadoAmazon r = await Gateway().CambiarCantidadAsync("41677/2", "BEAUTY", 7, soloEnsayo: false);

            Assert.AreEqual("PATCH", amazon.Peticiones.Single().Metodo);
            Assert.AreEqual("https://sellingpartnerapi-eu.amazon.com/listings/2021-08-01/items/A302IUJ673AU08/41677%2F2?marketplaceIds=A1RKKUPIHCS9HS",
                amazon.Peticiones.Single().Url, "la barra del SKU va escapada y sin modo de ensayo");
            Assert.AreEqual("{\"productType\":\"BEAUTY\",\"patches\":[{\"op\":\"merge\",\"path\":\"/attributes/fulfillment_availability\"," +
                "\"value\":[{\"fulfillment_channel_code\":\"DEFAULT\",\"quantity\":7}]}]}", amazon.Peticiones.Single().Cuerpo);
            Assert.AreEqual("ACCEPTED", r.Estado);
            Assert.AreEqual("s-1", r.SubmissionId);
            Assert.AreEqual(string.Empty, r.Avisos);
        }

        [TestMethod]
        public async Task Ensayo_VaEnModoDeValidacion_YElMasDeUnLoteSeEscapa()
        {
            amazon.Responder(HttpStatusCode.OK, @"{""sku"":""A+B"",""status"":""VALID"",""submissionId"":""s-2""}");

            RespuestaCambioListadoAmazon r = await Gateway().CambiarCantidadAsync("A+B", "BEAUTY", 0, soloEnsayo: true);

            StringAssert.EndsWith(amazon.Peticiones.Single().Url, "/A%2BB?marketplaceIds=A1RKKUPIHCS9HS&mode=VALIDATION_PREVIEW");
            Assert.AreEqual("VALID", r.Estado);
        }

        [TestMethod]
        public async Task NoValido_DevuelveLosAvisosDeAmazon()
        {
            amazon.Responder(HttpStatusCode.OK, @"{""sku"":""1"",""status"":""INVALID"",""submissionId"":""s-3"",""issues"":[
                {""code"":""90000900"",""message"":""The attributes are invalid."",""severity"":""ERROR"",""categories"":[""INVALID_ATTRIBUTE""]},
                {""code"":""1"",""message"":""Otro"",""severity"":""WARNING"",""categories"":[]}]}");

            RespuestaCambioListadoAmazon r = await Gateway().CambiarCantidadAsync("1", "BEAUTY", 3, false);

            Assert.AreEqual("INVALID", r.Estado);
            Assert.AreEqual("ERROR 90000900: The attributes are invalid. | WARNING 1: Otro", r.Avisos);
        }

        [TestMethod]
        public async Task Un429_SeRepiteConElMismoCuerpo_YRespetaRetryAfter()
        {
            amazon.Responder((HttpStatusCode)429, "{}", retryAfter: 3);
            amazon.Responder((HttpStatusCode)429, "{}");
            amazon.Responder(HttpStatusCode.OK, @"{""status"":""ACCEPTED"",""submissionId"":""s""}");

            RespuestaCambioListadoAmazon r = await Gateway().CambiarCantidadAsync("1", "BEAUTY", 3, false);

            Assert.AreEqual("ACCEPTED", r.Estado);
            Assert.AreEqual(3, amazon.Peticiones.Count);
            Assert.AreEqual(1, amazon.Peticiones.Select(p => p.Cuerpo).Distinct().Count());
            CollectionAssert.AreEqual(new[] { TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(2) }, esperas);
        }

        [TestMethod]
        public async Task Un429QueNoSePasa_YUn403_SonExcepcionesConSuCodigo()
        {
            for (int i = 0; i < ClienteSpApiVendedor.INTENTOS_429; i++)
            {
                amazon.Responder((HttpStatusCode)429, "{}");
            }
            AmazonSpApiException saturado = await Assert.ThrowsExceptionAsync<AmazonSpApiException>(() => Gateway().LeerAsync("1"));
            Assert.AreEqual(429, saturado.Codigo);
            Assert.AreEqual(ClienteSpApiVendedor.INTENTOS_429, amazon.Peticiones.Count);

            amazon = new AmazonFalso();
            amazon.Responder(HttpStatusCode.Forbidden, @"{""errors"":[{""code"":""Unauthorized""}]}");
            AmazonSpApiException denegado = await Assert.ThrowsExceptionAsync<AmazonSpApiException>(() => Gateway().CambiarCantidadAsync("1", "BEAUTY", 3, false));
            Assert.AreEqual(403, denegado.Codigo);
            StringAssert.Contains(denegado.Cuerpo, "Unauthorized");
            Assert.AreEqual(1, amazon.Peticiones.Count, "un 403 no se repite");
        }

        [TestMethod]
        public async Task Leer_ElTipoDeProductoDeEspana_YLosCanales()
        {
            amazon.Responder(HttpStatusCode.OK, @"{""sku"":""1"",""summaries"":[{""marketplaceId"":""OTRO"",""productType"":""X""},
                {""marketplaceId"":""A1RKKUPIHCS9HS"",""productType"":""NAIL_POLISH""}],""fulfillmentAvailability"":[{""fulfillmentChannelCode"":""DEFAULT"",""quantity"":4}]}");

            FichaListadoAmazon f = await Gateway().LeerAsync("1");

            Assert.AreEqual("NAIL_POLISH", f.ProductType);
            CollectionAssert.AreEqual(new[] { "DEFAULT" }, f.Canales);
            Assert.AreEqual("GET", amazon.Peticiones.Single().Metodo);
            StringAssert.EndsWith(amazon.Peticiones.Single().Url, "&includedData=summaries,fulfillmentAvailability");
        }

        [TestMethod]
        public void NiNegativosNiSinTipoDeProducto()
        {
            Assert.ThrowsException<ArgumentOutOfRangeException>(() => AmazonListadosGateway.Cuerpo("BEAUTY", -1));
            Assert.ThrowsException<ArgumentException>(() => AmazonListadosGateway.Cuerpo(" ", 1));
        }

        /// <summary>El token siempre se da; lo demás, por orden.</summary>
        private class AmazonFalso : HttpMessageHandler
        {
            private readonly Queue<HttpResponseMessage> respuestas = new Queue<HttpResponseMessage>();
            public readonly List<(string Metodo, string Url, string Cuerpo)> Peticiones = new List<(string, string, string)>();

            public void Responder(HttpStatusCode codigo, string cuerpo, int? retryAfter = null)
            {
                var r = new HttpResponseMessage(codigo) { Content = new StringContent(cuerpo) };
                if (retryAfter.HasValue)
                {
                    r.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(retryAfter.Value));
                }
                respuestas.Enqueue(r);
            }

            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                if (request.RequestUri.AbsoluteUri.Contains("/auth/o2/token"))
                {
                    return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(@"{""access_token"":""t""}") };
                }
                Peticiones.Add((request.Method.Method, request.RequestUri.AbsoluteUri, request.Content == null ? null : await request.Content.ReadAsStringAsync()));
                return respuestas.Dequeue();
            }
        }
    }
}
