using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace NestoAPI.Infraestructure.CanalesExternos.Amazon
{
    /// <summary>Lo que hace falta saber de un listado justo antes de escribir en él.</summary>
    public class FichaListadoAmazon
    {
        /// <summary>El tipo de producto de Amazon (summaries[].productType), obligatorio en el PATCH. Null si no lo dice.</summary>
        public string ProductType { get; set; }
        /// <summary>Los canales de logística que tiene ahora: DEFAULT = envío propio; AMAZON_EU = FBA.</summary>
        public List<string> Canales { get; set; } = new List<string>();
    }

    /// <summary>La respuesta de Amazon a un cambio (o a su ensayo).</summary>
    public class RespuestaCambioListadoAmazon
    {
        public const string ACEPTADO = "ACCEPTED";
        public const string NO_VALIDO = "INVALID";
        /// <summary>Solo en el ensayo (VALIDATION_PREVIEW): se aceptaría, y no se ha cambiado nada.</summary>
        public const string VALIDO = "VALID";

        public string Estado { get; set; }
        public string SubmissionId { get; set; }
        /// <summary>Los avisos y errores de Amazon («ERROR 90000900: The attributes are invalid.»), separados por « | ».</summary>
        public string Avisos { get; set; }
    }

    /// <summary>
    /// NestoAPI#917 corte 3: la Listings Items API (2021-08-01). Lo ÚNICO que se puede cambiar por aquí es la cantidad de envío propio de un SKU
    /// en Amazon.es. En interfaz para que los tests no llamen a Amazon.
    /// </summary>
    public interface IAmazonListadosGateway
    {
        /// <summary>getListingsItem (summaries y fulfillmentAvailability). Solo lectura.</summary>
        Task<FichaListadoAmazon> LeerAsync(string sku);

        /// <summary>patchListingsItem de la cantidad. Con <paramref name="soloEnsayo"/>, en modo VALIDATION_PREVIEW: Amazon valida y no guarda nada.</summary>
        Task<RespuestaCambioListadoAmazon> CambiarCantidadAsync(string sku, string productType, int cantidad, bool soloEnsayo);
    }

    public class AmazonListadosGateway : IAmazonListadosGateway
    {
        /// <summary>El identificador de vendedor de Nueva Visión (no es un secreto: sale en la URL de la tienda en Amazon).</summary>
        public const string SELLER_ID = "A302IUJ673AU08";
        public const string MARKETPLACE_ES = "A1RKKUPIHCS9HS";
        public const string CANAL_ENVIO_PROPIO = "DEFAULT";
        private const string RUTA = "/listings/2021-08-01/items/" + SELLER_ID + "/";
        private static readonly HttpMethod PATCH = new HttpMethod("PATCH");

        private readonly ClienteSpApiVendedor _spApi;

        public AmazonListadosGateway(IAmazonCredencialStore credenciales, AmazonSpApiOpciones opciones = null, HttpClient http = null,
            Func<TimeSpan, Task> esperar = null)
        {
            _spApi = new ClienteSpApiVendedor(credenciales, opciones, http, esperar);
        }

        public async Task<FichaListadoAmazon> LeerAsync(string sku)
        {
            JObject json = await _spApi.LlamarAsync(HttpMethod.Get, Ruta(sku) + "&includedData=summaries,fulfillmentAvailability").ConfigureAwait(false);
            JArray resumenes = json["summaries"] as JArray ?? new JArray();
            JToken deEspana = resumenes.FirstOrDefault(s => (string)s["marketplaceId"] == MARKETPLACE_ES) ?? resumenes.FirstOrDefault();
            return new FichaListadoAmazon
            {
                ProductType = (string)deEspana?["productType"],
                Canales = (json["fulfillmentAvailability"] as JArray ?? new JArray())
                    .Select(f => (string)f["fulfillmentChannelCode"])
                    .Where(c => !string.IsNullOrWhiteSpace(c))
                    .ToList()
            };
        }

        public async Task<RespuestaCambioListadoAmazon> CambiarCantidadAsync(string sku, string productType, int cantidad, bool soloEnsayo)
        {
            JObject json = await _spApi.LlamarAsync(PATCH, Ruta(sku) + (soloEnsayo ? "&mode=VALIDATION_PREVIEW" : string.Empty),
                Cuerpo(productType, cantidad)).ConfigureAwait(false);
            return new RespuestaCambioListadoAmazon
            {
                Estado = (string)json["status"],
                SubmissionId = (string)json["submissionId"],
                Avisos = string.Join(" | ", (json["issues"] as JArray ?? new JArray())
                    .Select(i => $"{(string)i["severity"]} {(string)i["code"]}: {(string)i["message"]}".Trim()))
            };
        }

        /// <summary>
        /// El cuerpo del PATCH. «merge» y no «replace»: es la operación que Amazon documenta para cambiar la cantidad dejando como están los demás
        /// campos del canal (los días de tramitación, lead_time_to_ship_max_days, y la fecha de reposición).
        /// https://developer-docs.amazon.com/sp-api/docs/merge-a-listing
        /// </summary>
        internal static JObject Cuerpo(string productType, int cantidad)
        {
            if (string.IsNullOrWhiteSpace(productType))
            {
                throw new ArgumentException("Falta el tipo de producto de Amazon.", nameof(productType));
            }
            if (cantidad < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(cantidad), "La cantidad no puede ser negativa.");
            }
            return new JObject
            {
                ["productType"] = productType,
                ["patches"] = new JArray(new JObject
                {
                    ["op"] = "merge",
                    ["path"] = "/attributes/fulfillment_availability",
                    ["value"] = new JArray(new JObject
                    {
                        ["fulfillment_channel_code"] = CANAL_ENVIO_PROPIO,
                        ["quantity"] = cantidad
                    })
                })
            };
        }

        private static string Ruta(string sku)
        {
            if (string.IsNullOrWhiteSpace(sku))
            {
                throw new ArgumentException("Falta el SKU.", nameof(sku));
            }
            return RUTA + Uri.EscapeDataString(sku) + "?marketplaceIds=" + MARKETPLACE_ES;
        }
    }
}
