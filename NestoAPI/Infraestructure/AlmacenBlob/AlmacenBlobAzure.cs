using NestoAPI.Infraestructure.PreparacionAlmacen;
using System;
using System.Collections.Concurrent;
using System.Configuration;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.AlmacenBlob
{
    /// <summary>
    /// Un contenedor de Azure Storage (Carlos 10/12/26, documentos de proveedor en el blob). El núcleo reutilizable de los almacenes de
    /// blob: subir, bajar y comprobar que el contenedor existe. SIN borrar: lo que se guarda aquí (facturas de proveedor) tiene obligación de
    /// conservación y la API nunca lo borra. Detrás de una interfaz para no salir a Azure en los tests.
    /// </summary>
    public interface IAlmacenBlob
    {
        /// <summary>Hay cadena de conexión: se puede subir y bajar.</summary>
        bool Configurado { get; }

        /// <summary>El nombre del contenedor (para los mensajes, la migración y la fila de la BD).</summary>
        string Contenedor { get; }

        Task Subir(string ruta, byte[] contenido, string tipoContenido);

        /// <summary>El blob entero, o null si no existe.</summary>
        Task<byte[]> Descargar(string ruta);

        /// <summary>true si el contenedor existe; false si Azure dice que no (hay que crearlo).</summary>
        Task<bool> ExisteContenedor();
    }

    /// <summary>
    /// El de verdad: la cuenta de almacenamiento de siempre (cadena <see cref="AlmacenFotosBultosAzure.CLAVE_CONEXION"/>, la de las fotos de
    /// los bultos y las capturas de Novedades), firmas SAS hechas a mano (<see cref="SasBlobAzure"/>, sin SDK) de cinco minutos que solo usa la
    /// API. Nunca se da un enlace hacia fuera: quien quiera el fichero lo pide a la API, que comprueba los permisos y se lo sirve.
    /// Calcado de <c>AlmacenCapturasNovedadesAzure</c> (#754), que de momento sigue con su propia copia.
    /// </summary>
    public class AlmacenBlobAzure : IAlmacenBlob
    {
        private static readonly HttpClient clienteCompartido = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
        /// <summary>Los contenedores (cuenta/contenedor) que ya se han visto: un contenedor no desaparece, no se vuelve a preguntar.</summary>
        private static readonly ConcurrentDictionary<string, bool> contenedoresVistos = new ConcurrentDictionary<string, bool>(StringComparer.OrdinalIgnoreCase);

        private readonly SasBlobAzure.CuentaAlmacenamiento cuenta;
        private readonly HttpClient cliente;
        private readonly Func<DateTime> ahoraUtc;

        public AlmacenBlobAzure(string contenedor)
            : this(contenedor, ConfigurationManager.AppSettings[AlmacenFotosBultosAzure.CLAVE_CONEXION], clienteCompartido, () => DateTime.UtcNow)
        {
        }

        internal AlmacenBlobAzure(string contenedor, string cadenaDeConexion, HttpClient cliente, Func<DateTime> ahoraUtc)
        {
            if (string.IsNullOrWhiteSpace(contenedor))
            {
                throw new ArgumentException("Falta el nombre del contenedor.", nameof(contenedor));
            }
            Contenedor = contenedor.Trim();
            cuenta = SasBlobAzure.LeerCadenaDeConexion(cadenaDeConexion);
            this.cliente = cliente;
            this.ahoraUtc = ahoraUtc;
        }

        public bool Configurado => cuenta != null;

        public string Contenedor { get; }

        public async Task Subir(string ruta, byte[] contenido, string tipoContenido)
        {
            ExigirConfiguracion();
            if (contenido == null)
            {
                throw new ArgumentNullException(nameof(contenido));
            }
            Uri destino = SasBlobAzure.UrlFirmada(cuenta, Contenedor, ruta, SasBlobAzure.PERMISO_SUBIDA, ahoraUtc().AddMinutes(5), ahoraUtc().AddMinutes(-5));
            using (var peticion = new HttpRequestMessage(HttpMethod.Put, destino))
            {
                peticion.Headers.Add("x-ms-blob-type", "BlockBlob");
                peticion.Headers.Add("x-ms-version", SasBlobAzure.VERSION_SERVICIO);
                peticion.Content = new ByteArrayContent(contenido);
                peticion.Content.Headers.ContentType = new MediaTypeHeaderValue(string.IsNullOrWhiteSpace(tipoContenido) ? "application/octet-stream" : tipoContenido.Trim());
                using (HttpResponseMessage respuesta = await cliente.SendAsync(peticion).ConfigureAwait(false))
                {
                    if (!respuesta.IsSuccessStatusCode)
                    {
                        string detalle = respuesta.Content == null ? null : await respuesta.Content.ReadAsStringAsync().ConfigureAwait(false);
                        // La dirección lleva la firma: no va al mensaje
                        throw new InvalidOperationException(
                            $"No se ha podido guardar «{ruta}» en el contenedor {Contenedor}: {(int)respuesta.StatusCode} {respuesta.ReasonPhrase} {CodigoError(respuesta)}. {Recortar(detalle)}");
                    }
                }
            }
        }

        public async Task<byte[]> Descargar(string ruta)
        {
            ExigirConfiguracion();
            using (HttpResponseMessage respuesta = await Leer(ruta).ConfigureAwait(false))
            {
                if (respuesta.StatusCode == HttpStatusCode.NotFound)
                {
                    return null;
                }
                if (!respuesta.IsSuccessStatusCode)
                {
                    throw new InvalidOperationException(
                        $"No se ha podido leer «{ruta}» del contenedor {Contenedor}: {(int)respuesta.StatusCode} {respuesta.ReasonPhrase} {CodigoError(respuesta)}.");
                }
                return await respuesta.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
            }
        }

        public async Task<bool> ExisteContenedor()
        {
            ExigirConfiguracion();
            string clave = cuenta.Nombre + "/" + Contenedor;
            if (contenedoresVistos.ContainsKey(clave))
            {
                return true;
            }
            // Se pide un blob que no existe: Azure contesta BlobNotFound si el contenedor está y ContainerNotFound si no.
            using (HttpResponseMessage respuesta = await Leer("comprobacion/no-existe-" + Guid.NewGuid().ToString("N")).ConfigureAwait(false))
            {
                string codigo = CodigoError(respuesta);
                if (string.Equals(codigo, "ContainerNotFound", StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }
                if (respuesta.StatusCode == HttpStatusCode.NotFound || respuesta.IsSuccessStatusCode)
                {
                    contenedoresVistos[clave] = true;
                    return true;
                }
                throw new InvalidOperationException(
                    $"No se ha podido comprobar el contenedor {Contenedor}: {(int)respuesta.StatusCode} {respuesta.ReasonPhrase} {codigo}.");
            }
        }

        private Task<HttpResponseMessage> Leer(string ruta)
        {
            // Cinco minutos hacia atrás por si el reloj del servidor va adelantado respecto al de Azure
            Uri origen = SasBlobAzure.UrlFirmada(cuenta, Contenedor, ruta, SasBlobAzure.PERMISO_LECTURA,
                ahoraUtc().AddMinutes(5), ahoraUtc().AddMinutes(-5));
            var peticion = new HttpRequestMessage(HttpMethod.Get, origen);
            peticion.Headers.Add("x-ms-version", SasBlobAzure.VERSION_SERVICIO);
            return cliente.SendAsync(peticion);
        }

        private static string CodigoError(HttpResponseMessage respuesta) =>
            respuesta.Headers.TryGetValues("x-ms-error-code", out var valores) ? valores.FirstOrDefault() : null;

        private void ExigirConfiguracion()
        {
            if (!Configurado)
            {
                throw new InvalidOperationException(
                    $"Falta la cadena de conexión del almacenamiento ({AlmacenFotosBultosAzure.CLAVE_CONEXION}) para el contenedor {Contenedor}.");
            }
        }

        private static string Recortar(string texto) => texto != null && texto.Length > 300 ? texto.Substring(0, 300) : texto;
    }
}
