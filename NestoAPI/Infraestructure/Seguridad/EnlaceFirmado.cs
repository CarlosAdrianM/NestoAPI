using System;
using System.Configuration;
using System.Security.Cryptography;
using System.Text;

namespace NestoAPI.Infraestructure.Seguridad
{
    /// <summary>
    /// EL NÚCLEO de los enlaces opacos firmados (09/12/26): el pase de acceso a la app (<c>PaseAccesoApp</c>) y el enlace de las encuestas a
    /// clientes (NestoAPI#914 E2) son lo mismo con distinto secreto. Puro (sin BD).
    /// <para>Forma: base64url de 24 bytes = 12 aleatorios (el identificador) + los 12 primeros bytes de HMAC-SHA256(secreto, identificador).
    /// 32 caracteres [A-Za-z0-9-_]: cabe sin escapar en una URL. NO lleva nada del cliente (ni número, ni correo, ni caducidad): a quien lo
    /// lea no le dice nada. Lo que identifica a quién es va en la BD, guardado por la HUELLA (SHA-256 del identificador), nunca por el
    /// enlace: quien lea la tabla no puede fabricar uno que valga. La caducidad también va en la BD.</para>
    /// <para>La firma deja descartar un enlace inventado o mal copiado sin ir a la BD. Se compara en tiempo constante
    /// (<see cref="ComparacionSegura"/>).</para>
    /// </summary>
    public static class EnlaceFirmado
    {
        internal const int BYTES_ID = 12;
        internal const int BYTES_FIRMA = 12;
        internal const int LONGITUD = 32; // base64url de 24 bytes, sin relleno

        /// <summary>
        /// El secreto de un tipo de enlace: el de <paramref name="settingPropio"/> en la configuración si está; si no, HMAC(as:AudienceSecret,
        /// <paramref name="etiqueta"/>), que es otra clave por cada etiqueta (firmar un tipo de enlace nunca sirve para firmar otro ni un JWT)
        /// sin tener que tocar la configuración del servidor. Null si no hay ninguno: sin secreto no hay enlaces (falla en cerrado).
        /// </summary>
        public static byte[] Secreto(string settingPropio, string etiqueta)
        {
            string propio = string.IsNullOrWhiteSpace(settingPropio) ? null : ConfigurationManager.AppSettings[settingPropio];
            if (!string.IsNullOrWhiteSpace(propio))
            {
                return Encoding.UTF8.GetBytes(propio.Trim());
            }
            return Derivar(ConfigurationManager.AppSettings["as:AudienceSecret"], etiqueta);
        }

        /// <summary>HMAC(clave maestra, etiqueta). Null sin clave maestra.</summary>
        internal static byte[] Derivar(string maestra, string etiqueta)
        {
            if (string.IsNullOrWhiteSpace(maestra))
            {
                return null;
            }
            using (var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(maestra)))
            {
                return hmac.ComputeHash(Encoding.UTF8.GetBytes(etiqueta ?? string.Empty));
            }
        }

        /// <summary>Un enlace nuevo y la huella con la que se guarda. Null si no hay secreto.</summary>
        public static string Crear(byte[] secreto, out string huella)
        {
            huella = null;
            if (secreto == null || secreto.Length == 0)
            {
                return null;
            }
            byte[] id = new byte[BYTES_ID];
            using (RandomNumberGenerator rng = RandomNumberGenerator.Create())
            {
                rng.GetBytes(id);
            }
            byte[] firma = Firma(secreto, id);
            byte[] enlace = new byte[BYTES_ID + BYTES_FIRMA];
            Buffer.BlockCopy(id, 0, enlace, 0, BYTES_ID);
            Buffer.BlockCopy(firma, 0, enlace, BYTES_ID, BYTES_FIRMA);
            huella = Huella(id);
            return Base64Url(enlace);
        }

        /// <summary>
        /// Comprueba la forma y la firma. True y la huella con la que buscarlo si es nuestro; false si está mal formado, mal copiado o
        /// inventado (sin tocar la BD).
        /// </summary>
        public static bool Leer(string enlace, byte[] secreto, out string huella)
        {
            huella = null;
            if (secreto == null || secreto.Length == 0 || string.IsNullOrWhiteSpace(enlace))
            {
                return false;
            }
            string limpio = enlace.Trim();
            if (limpio.Length != LONGITUD)
            {
                return false;
            }
            byte[] bytes = DesdeBase64Url(limpio);
            if (bytes == null || bytes.Length != BYTES_ID + BYTES_FIRMA)
            {
                return false;
            }
            byte[] id = new byte[BYTES_ID];
            byte[] firma = new byte[BYTES_FIRMA];
            Buffer.BlockCopy(bytes, 0, id, 0, BYTES_ID);
            Buffer.BlockCopy(bytes, BYTES_ID, firma, 0, BYTES_FIRMA);
            byte[] esperada = Firma(secreto, id);
            if (!ComparacionSegura.SonIguales(Convert.ToBase64String(esperada), Convert.ToBase64String(firma)))
            {
                return false;
            }
            huella = Huella(id);
            return true;
        }

        private static byte[] Firma(byte[] secreto, byte[] id)
        {
            using (var hmac = new HMACSHA256(secreto))
            {
                byte[] completa = hmac.ComputeHash(id);
                byte[] corta = new byte[BYTES_FIRMA];
                Buffer.BlockCopy(completa, 0, corta, 0, BYTES_FIRMA);
                return corta;
            }
        }

        /// <summary>SHA-256 del identificador en hexadecimal (64 caracteres): la clave de la fila en la BD.</summary>
        internal static string Huella(byte[] id)
        {
            using (SHA256 sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(id);
                var s = new StringBuilder(hash.Length * 2);
                foreach (byte b in hash)
                {
                    _ = s.Append(b.ToString("x2"));
                }
                return s.ToString();
            }
        }

        internal static string Base64Url(byte[] bytes) =>
            Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

        internal static byte[] DesdeBase64Url(string texto)
        {
            foreach (char c in texto)
            {
                if (!(char.IsLetterOrDigit(c) && c < 128) && c != '-' && c != '_')
                {
                    return null;
                }
            }
            string b64 = texto.Replace('-', '+').Replace('_', '/');
            switch (b64.Length % 4)
            {
                case 2: b64 += "=="; break;
                case 3: b64 += "="; break;
                case 1: return null;
            }
            try
            {
                return Convert.FromBase64String(b64);
            }
            catch (FormatException)
            {
                return null;
            }
        }
    }
}
