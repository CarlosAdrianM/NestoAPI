using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace NestoAPI.Infraestructure.CanalesExternos.Amazon
{
    /// <summary>
    /// NestoAPI#366: implementación HTTP de la SP-API de vendedor (Orders + Feeds 2021-06-30).
    /// El token LWA del vendedor y la descarga de documentos van por el núcleo común
    /// <see cref="ClienteSpApiVendedor"/> (#917), que comparte con los informes.
    /// </summary>
    public class AmazonFeedsGateway : IAmazonFeedsGateway
    {
        private const string VersionFeeds = "2021-06-30";

        private readonly ClienteSpApiVendedor _spApi;

        public AmazonFeedsGateway(IAmazonCredencialStore credenciales, AmazonSpApiOpciones opciones = null, HttpClient http = null)
        {
            _spApi = new ClienteSpApiVendedor(credenciales, opciones, http);
        }

        public async Task<AmazonPedidoInfo> ObtenerPedidoAsync(string amazonOrderId)
        {
            JObject json = await LlamarSpApiAsync(HttpMethod.Get, $"/orders/v0/orders/{Uri.EscapeDataString(amazonOrderId)}").ConfigureAwait(false);
            JToken payload = json["payload"] ?? json;
            return new AmazonPedidoInfo
            {
                AmazonOrderId = (string)payload["AmazonOrderId"],
                MarketplaceId = (string)payload["MarketplaceId"],
                SalesChannel = (string)payload["SalesChannel"],
                OrderStatus = (string)payload["OrderStatus"],
                FulfillmentChannel = (string)payload["FulfillmentChannel"]
            };
        }

        public async Task<AmazonFeedDocumento> CrearDocumentoFeedAsync(string contentType)
        {
            JObject json = await LlamarSpApiAsync(HttpMethod.Post, $"/feeds/{VersionFeeds}/documents",
                new JObject { ["contentType"] = contentType }).ConfigureAwait(false);
            return new AmazonFeedDocumento
            {
                FeedDocumentId = (string)json["feedDocumentId"],
                Url = (string)json["url"]
            };
        }

        public async Task SubirDocumentoAsync(string url, byte[] contenido, string contentType)
        {
            using (var peticion = new HttpRequestMessage(HttpMethod.Put, url))
            {
                peticion.Content = new ByteArrayContent(contenido);
                peticion.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(contentType);
                using (HttpResponseMessage resp = await _spApi.Http.SendAsync(peticion).ConfigureAwait(false))
                {
                    if (!resp.IsSuccessStatusCode)
                    {
                        string cuerpo = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                        throw new HttpRequestException($"Error subiendo el documento del feed a Amazon ({(int)resp.StatusCode}): {cuerpo}");
                    }
                }
            }
        }

        public async Task<string> CrearFeedAsync(string feedType, string marketplaceId, string feedDocumentId,
            IReadOnlyDictionary<string, string> feedOptions)
        {
            var cuerpo = new JObject
            {
                ["feedType"] = feedType,
                ["marketplaceIds"] = new JArray(marketplaceId),
                ["inputFeedDocumentId"] = feedDocumentId
            };
            if (feedOptions != null && feedOptions.Count > 0)
            {
                cuerpo["feedOptions"] = JObject.FromObject(feedOptions.ToDictionary(o => o.Key, o => o.Value));
            }
            JObject json = await LlamarSpApiAsync(HttpMethod.Post, $"/feeds/{VersionFeeds}/feeds", cuerpo).ConfigureAwait(false);
            return (string)json["feedId"];
        }

        public async Task<AmazonFeedEstado> ObtenerFeedAsync(string feedId)
        {
            JObject json = await LlamarSpApiAsync(HttpMethod.Get, $"/feeds/{VersionFeeds}/feeds/{Uri.EscapeDataString(feedId)}").ConfigureAwait(false);
            return new AmazonFeedEstado
            {
                FeedId = (string)json["feedId"],
                ProcessingStatus = (string)json["processingStatus"],
                ResultFeedDocumentId = (string)json["resultFeedDocumentId"]
            };
        }

        public async Task<string> DescargarInformeFeedAsync(string feedDocumentId)
        {
            if (string.IsNullOrEmpty(feedDocumentId))
            {
                return null;
            }
            JObject json = await LlamarSpApiAsync(HttpMethod.Get, $"/feeds/{VersionFeeds}/documents/{Uri.EscapeDataString(feedDocumentId)}").ConfigureAwait(false);
            string url = (string)json["url"];
            if (string.IsNullOrEmpty(url))
            {
                return null;
            }
            return await _spApi.DescargarDocumentoAsync(url, (string)json["compressionAlgorithm"]).ConfigureAwait(false);
        }

        private Task<JObject> LlamarSpApiAsync(HttpMethod metodo, string ruta, JObject cuerpo = null)
            => _spApi.LlamarAsync(metodo, ruta, cuerpo);
    }
}
