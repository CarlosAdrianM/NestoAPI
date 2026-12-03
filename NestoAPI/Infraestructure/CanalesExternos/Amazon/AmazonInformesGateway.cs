using System;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace NestoAPI.Infraestructure.CanalesExternos.Amazon
{
    /// <summary>
    /// NestoAPI#917: informes de la SP-API (Reports 2021-06-30), SOLO LECTURA. Pedir un informe no cambia nada en Amazon. Se abstrae
    /// en interfaz para probar la lectura de listados con FakeItEasy.
    /// </summary>
    public interface IAmazonInformesGateway
    {
        /// <summary>getReports: el informe más reciente de ese tipo y marketplace TERMINADO (DONE) desde <paramref name="desdeUtc"/>;
        /// null si no hay ninguno.</summary>
        Task<AmazonInformeEstado> BuscarInformeTerminadoAsync(string reportType, string marketplaceId, DateTime desdeUtc);

        /// <summary>createReport: lo encola y devuelve su reportId.</summary>
        Task<string> CrearInformeAsync(string reportType, string marketplaceId);

        /// <summary>getReport: su estado (IN_QUEUE, IN_PROGRESS, DONE, CANCELLED, FATAL) y su documento.</summary>
        Task<AmazonInformeEstado> ObtenerInformeAsync(string reportId);

        /// <summary>getReportDocument + descarga (descomprimida) del contenido.</summary>
        Task<string> DescargarDocumentoAsync(string reportDocumentId);
    }

    public class AmazonInformeEstado
    {
        public string ReportId { get; set; }
        public string ProcessingStatus { get; set; }
        public string ReportDocumentId { get; set; }
        public DateTime? CreatedTimeUtc { get; set; }

        public bool Terminado => string.Equals(ProcessingStatus, "DONE", StringComparison.OrdinalIgnoreCase);
        public bool Fallido => string.Equals(ProcessingStatus, "CANCELLED", StringComparison.OrdinalIgnoreCase)
            || string.Equals(ProcessingStatus, "FATAL", StringComparison.OrdinalIgnoreCase);
    }

    public class AmazonInformesGateway : IAmazonInformesGateway
    {
        private const string VersionInformes = "2021-06-30";
        private readonly ClienteSpApiVendedor _spApi;

        public AmazonInformesGateway(IAmazonCredencialStore credenciales, AmazonSpApiOpciones opciones = null, HttpClient http = null)
        {
            _spApi = new ClienteSpApiVendedor(credenciales, opciones, http);
        }

        public async Task<AmazonInformeEstado> BuscarInformeTerminadoAsync(string reportType, string marketplaceId, DateTime desdeUtc)
        {
            string ruta = $"/reports/{VersionInformes}/reports?reportTypes={Uri.EscapeDataString(reportType)}"
                + $"&processingStatuses=DONE&marketplaceIds={Uri.EscapeDataString(marketplaceId)}"
                + $"&createdSince={Uri.EscapeDataString(desdeUtc.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture))}"
                + "&pageSize=10";
            JObject json = await _spApi.LlamarAsync(HttpMethod.Get, ruta).ConfigureAwait(false);
            return (json["reports"] as JArray ?? new JArray())
                .Select(Leer)
                .Where(i => i.Terminado && !string.IsNullOrEmpty(i.ReportDocumentId))
                .OrderByDescending(i => i.CreatedTimeUtc ?? DateTime.MinValue)
                .FirstOrDefault();
        }

        public async Task<string> CrearInformeAsync(string reportType, string marketplaceId)
        {
            JObject json = await _spApi.LlamarAsync(HttpMethod.Post, $"/reports/{VersionInformes}/reports", new JObject
            {
                ["reportType"] = reportType,
                ["marketplaceIds"] = new JArray(marketplaceId)
            }).ConfigureAwait(false);
            return (string)json["reportId"];
        }

        public async Task<AmazonInformeEstado> ObtenerInformeAsync(string reportId)
        {
            JObject json = await _spApi.LlamarAsync(HttpMethod.Get, $"/reports/{VersionInformes}/reports/{Uri.EscapeDataString(reportId)}").ConfigureAwait(false);
            return Leer(json);
        }

        public async Task<string> DescargarDocumentoAsync(string reportDocumentId)
        {
            JObject json = await _spApi.LlamarAsync(HttpMethod.Get, $"/reports/{VersionInformes}/documents/{Uri.EscapeDataString(reportDocumentId)}").ConfigureAwait(false);
            string url = (string)json["url"];
            if (string.IsNullOrEmpty(url))
            {
                return null;
            }
            return await _spApi.DescargarDocumentoAsync(url, (string)json["compressionAlgorithm"]).ConfigureAwait(false);
        }

        private static AmazonInformeEstado Leer(JToken informe)
        {
            return new AmazonInformeEstado
            {
                ReportId = (string)informe["reportId"],
                ProcessingStatus = (string)informe["processingStatus"],
                ReportDocumentId = (string)informe["reportDocumentId"],
                CreatedTimeUtc = (DateTime?)informe["createdTime"]
            };
        }
    }
}
