using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace NestoAPI.Infraestructure.Sincronizacion.ProductosPublicados
{
    /// <summary>
    /// Sincronización sin repetidos (Carlos 09/12/26): la huella de un mensaje del bus <c>sincronizacion-tablas</c>, para saber si lo que
    /// se va a mandar es IGUAL a lo último que se mandó. Núcleo común de productos y ofertas (DRY).
    /// <para>Forma canónica: el mensaje serializado con System.Text.Json (el mismo serializador que <c>GooglePubSubEventPublisher</c>), SIN
    /// los campos que son ruido (los pasa quien llama: Usuario, Source, Tabla, fechas de modificación) y con las listas cuyo orden no
    /// significa nada ordenadas con comparador ordinal. Todo lo demás entra: un campo nuevo del mensaje entra solo en la huella sin tocar
    /// esto (si un cambio no se viera, el receptor se quedaría sin él; al revés, como mucho, se manda de más).</para>
    /// <para>SHA-256 en hexadecimal en mayúsculas: 64 caracteres (<c>char(64)</c> en las tablas). Pura.</para>
    /// </summary>
    public static class HuellaMensajeSync
    {
        public const int LONGITUD = 64;

        /// <param name="mensaje">El mensaje tal y como va al bus.</param>
        /// <param name="camposFuera">Propiedades de primer nivel que NO entran (ruido).</param>
        /// <param name="normalizar">Para ordenar listas u otros arreglos del árbol antes de calcular.</param>
        public static string Calcular(object mensaje, IEnumerable<string> camposFuera, Action<JsonObject> normalizar = null)
        {
            if (mensaje == null)
            {
                return null;
            }
            JsonNode nodo = JsonSerializer.SerializeToNode(mensaje, mensaje.GetType());
            if (nodo is JsonObject objeto)
            {
                foreach (string campo in camposFuera ?? Enumerable.Empty<string>())
                {
                    _ = objeto.Remove(campo);
                }
                normalizar?.Invoke(objeto);
            }
            return Sha256(nodo?.ToJsonString() ?? string.Empty);
        }

        /// <summary>Ordena (ordinal) un arreglo de primer nivel por la clave que devuelve <paramref name="clave"/>; si no es arreglo, nada.</summary>
        public static void OrdenarArreglo(JsonObject objeto, string propiedad, Func<JsonNode, string> clave)
        {
            if (objeto == null || !(objeto[propiedad] is JsonArray arreglo) || arreglo.Count < 2)
            {
                return;
            }
            List<JsonNode> elementos = arreglo.ToList();
            arreglo.Clear();
            foreach (JsonNode elemento in elementos.OrderBy(e => clave(e) ?? string.Empty, StringComparer.Ordinal).ThenBy(e => e?.ToJsonString() ?? string.Empty, StringComparer.Ordinal))
            {
                arreglo.Add(elemento);
            }
        }

        /// <summary>El texto de un valor del árbol (cadena, número…) o de una propiedad de un objeto del árbol, sin espacios a los lados.</summary>
        public static string Texto(JsonNode nodo, string propiedad = null)
        {
            JsonNode valor = propiedad == null ? nodo : (nodo as JsonObject)?[propiedad];
            if (valor == null)
            {
                return null;
            }
            return valor is JsonValue v && v.TryGetValue(out string s) ? s?.Trim() : valor.ToJsonString();
        }

        public static string Sha256(string texto)
        {
            using (SHA256 sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes(texto ?? string.Empty));
                StringBuilder hex = new StringBuilder(LONGITUD);
                foreach (byte b in hash)
                {
                    _ = hex.Append(b.ToString("X2"));
                }
                return hex.ToString();
            }
        }

        public static bool Iguales(string a, string b)
            => !string.IsNullOrWhiteSpace(a) && !string.IsNullOrWhiteSpace(b) && string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase);
    }
}
