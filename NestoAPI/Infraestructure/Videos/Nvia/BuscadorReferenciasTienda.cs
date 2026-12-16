using HtmlAgilityPack;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.Videos.Nvia
{
    public interface IBuscadorReferenciasTienda
    {
        /// <summary>Las referencias de la ficha (una) o del listado (varias) de ese enlace. Vacía si no hay o si falla.</summary>
        Task<List<string>> Buscar(string enlace);
    }

    public class BuscadorReferenciasTienda : IBuscadorReferenciasTienda
    {
        private static readonly HttpClient CLIENTE = new HttpClient(new HttpClientHandler { UseProxy = false })
        {
            Timeout = TimeSpan.FromSeconds(30)
        };

        private readonly Action<Exception> registrar;

        public BuscadorReferenciasTienda(Action<Exception> registrar = null)
        {
            this.registrar = registrar ?? (_ => { });
        }

        public async Task<List<string>> Buscar(string enlace)
        {
            if (!Uri.TryCreate(enlace?.Trim(), UriKind.Absolute, out Uri uri)
                || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            {
                return new List<string>();
            }
            try
            {
                using (HttpResponseMessage respuesta = await CLIENTE.GetAsync(uri).ConfigureAwait(false))
                {
                    return Extraer(await respuesta.Content.ReadAsStringAsync().ConfigureAwait(false));
                }
            }
            catch (Exception ex)
            {
                // Sin referencia el producto se guarda igual, como hacía NVIA.
                registrar(new Exception($"{ProcesadorVideosYouTube.ETIQUETA} No se ha podido leer {enlace}: {ex.Message}", ex));
                return new List<string>();
            }
        }

        internal static List<string> Extraer(string html)
        {
            var documento = new HtmlDocument();
            documento.LoadHtml(html ?? string.Empty);

            // Ficha de producto: un solo span.
            string deLaFicha = documento.DocumentNode.SelectSingleNode("//span[@itemprop='sku']")?.InnerText.Trim();
            if (!string.IsNullOrEmpty(deLaFicha))
            {
                return new List<string> { deLaFicha };
            }

            // Listado o resultados de búsqueda: un meta por producto.
            HtmlNodeCollection metas = documento.DocumentNode.SelectNodes("//meta[@itemprop='sku']");
            return metas == null
                ? new List<string>()
                : metas.Select(m => m.GetAttributeValue("content", string.Empty).Trim()).Where(s => s.Length > 0).Distinct().ToList();
        }
    }
}
