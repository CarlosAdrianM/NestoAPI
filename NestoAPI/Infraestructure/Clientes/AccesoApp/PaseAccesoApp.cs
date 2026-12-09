using NestoAPI.Infraestructure.Seguridad;
using System;
using System.Configuration;
using System.Security.Cryptography;
using System.Text;

namespace NestoAPI.Infraestructure.Clientes.AccesoApp
{
    /// <summary>
    /// App de clientes (TNV, 09/12/26): el PASE DE ACCESO, «el enlace que ya sabe quién es el cliente». Puro (sin BD).
    /// <para>Forma: base64url de 24 bytes = 12 aleatorios (el identificador) + los 12 primeros bytes de HMAC-SHA256(secreto, identificador).
    /// 32 caracteres [A-Za-z0-9-_]: cabe sin escapar en el referrer de Google Play. NO lleva nada del cliente (ni número, ni correo, ni
    /// caducidad): a quien lo lea no le dice nada. Lo que identifica al cliente está en dbo.PasesAccesoApp, guardado por la HUELLA
    /// (SHA-256 del identificador), nunca por el pase: quien lea la tabla no puede fabricar un pase que valga.</para>
    /// <para>La firma deja descartar un pase inventado o mal copiado sin ir a la BD. Se compara en tiempo constante
    /// (<see cref="ComparacionSegura"/>), como el resto de AuthController.</para>
    /// </summary>
    public static class PaseAccesoApp
    {
        internal const int BYTES_ID = 12;
        internal const int BYTES_FIRMA = 12;
        internal const int LONGITUD = 32; // base64url de 24 bytes, sin relleno
        public const int DIAS_VALIDEZ = 30;

        /// <summary>Clave propia del pase en secretos.config (opcional). Sin ella, se deriva de as:AudienceSecret.</summary>
        public const string SETTING_SECRETO = "Auth:SecretoPaseApp";
        private const string ETIQUETA_DERIVACION = "NestoAPI pase de acceso a la app v1";

        /// <summary>
        /// El secreto con el que se firman los pases: <see cref="SETTING_SECRETO"/> si está; si no, HMAC(as:AudienceSecret, etiqueta), que
        /// es otra clave (firmar un pase nunca sirve para firmar un JWT ni al revés) sin tener que tocar la configuración del servidor.
        /// Null si no hay ninguno: sin secreto no hay pases (falla en cerrado).
        /// </summary>
        public static byte[] Secreto()
        {
            string propio = ConfigurationManager.AppSettings[SETTING_SECRETO];
            if (!string.IsNullOrWhiteSpace(propio))
            {
                return Encoding.UTF8.GetBytes(propio.Trim());
            }
            string audiencia = ConfigurationManager.AppSettings["as:AudienceSecret"];
            if (string.IsNullOrWhiteSpace(audiencia))
            {
                return null;
            }
            using (var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(audiencia)))
            {
                return hmac.ComputeHash(Encoding.UTF8.GetBytes(ETIQUETA_DERIVACION));
            }
        }

        /// <summary>Un pase nuevo y la huella con la que se guarda. Null si no hay secreto.</summary>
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
            byte[] pase = new byte[BYTES_ID + BYTES_FIRMA];
            Buffer.BlockCopy(id, 0, pase, 0, BYTES_ID);
            Buffer.BlockCopy(firma, 0, pase, BYTES_ID, BYTES_FIRMA);
            huella = Huella(id);
            return Base64Url(pase);
        }

        /// <summary>
        /// Comprueba la forma y la firma del pase. True y la huella con la que buscarlo si es nuestro; false si está mal formado, mal copiado
        /// o inventado (sin tocar la BD).
        /// </summary>
        public static bool Leer(string pase, byte[] secreto, out string huella)
        {
            huella = null;
            if (secreto == null || secreto.Length == 0 || string.IsNullOrWhiteSpace(pase))
            {
                return false;
            }
            string limpio = pase.Trim();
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

        /// <summary>SHA-256 del identificador en hexadecimal (64 caracteres): la clave de la fila en dbo.PasesAccesoApp.</summary>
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

    /// <summary>Lo guardado de un pase (dbo.PasesAccesoApp).</summary>
    public class PaseGuardado
    {
        public string Huella { get; set; }
        public string Empresa { get; set; }
        public string Cliente { get; set; }
        public string Contacto { get; set; }
        public string Correo { get; set; }
        public string Nif { get; set; }
        /// <summary>El utm_source del correo que lo llevaba (para medir).</summary>
        public string Origen { get; set; }
        public DateTime Creado { get; set; }
        public DateTime Caduca { get; set; }
        public DateTime? Usado { get; set; }
    }

    public enum EstadoPase
    {
        Valido,
        NoValido,
        Caducado,
        Usado
    }

    /// <summary>App de clientes (09/12/26): qué vale un pase guardado ahora. Pura.</summary>
    public static class ReglaPaseAccesoApp
    {
        public const string CODIGO_NO_VALIDO = "PASE_NO_VALIDO";
        public const string CODIGO_CADUCADO = "PASE_CADUCADO";
        public const string CODIGO_USADO = "PASE_USADO";

        /// <summary>Sin fila → NoValido; usado → Usado (aunque además haya caducado); pasada la caducidad → Caducado.</summary>
        public static EstadoPase Evaluar(PaseGuardado pase, DateTime ahora)
        {
            if (pase == null)
            {
                return EstadoPase.NoValido;
            }
            if (pase.Usado.HasValue)
            {
                return EstadoPase.Usado;
            }
            return ahora > pase.Caduca ? EstadoPase.Caducado : EstadoPase.Valido;
        }

        public static string Codigo(EstadoPase estado)
        {
            switch (estado)
            {
                case EstadoPase.Caducado: return CODIGO_CADUCADO;
                case EstadoPase.Usado: return CODIGO_USADO;
                default: return CODIGO_NO_VALIDO;
            }
        }

        public static string Mensaje(EstadoPase estado)
        {
            switch (estado)
            {
                case EstadoPase.Caducado: return "Este enlace ha caducado. Identifíquese con su correo.";
                case EstadoPase.Usado: return "Este enlace ya se ha usado. Identifíquese con su correo.";
                default: return "Este enlace no es válido. Identifíquese con su correo.";
            }
        }
    }
}
