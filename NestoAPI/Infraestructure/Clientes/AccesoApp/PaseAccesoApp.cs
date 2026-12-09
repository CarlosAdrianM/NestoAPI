using NestoAPI.Infraestructure.Seguridad;
using System;

namespace NestoAPI.Infraestructure.Clientes.AccesoApp
{
    /// <summary>
    /// App de clientes (TNV, 09/12/26): el PASE DE ACCESO, «el enlace que ya sabe quién es el cliente». Puro (sin BD).
    /// <para>Es un <see cref="EnlaceFirmado"/> (el núcleo común con el enlace de las encuestas, NestoAPI#914 E2) con su propio secreto:
    /// 32 caracteres [A-Za-z0-9-_], cabe sin escapar en el referrer de Google Play, NO lleva nada del cliente; lo que identifica al cliente
    /// está en dbo.PasesAccesoApp, guardado por la HUELLA. La firma se comprueba en tiempo constante antes de ir a la BD.</para>
    /// </summary>
    public static class PaseAccesoApp
    {
        public const int DIAS_VALIDEZ = 30;

        /// <summary>Clave propia del pase en secretos.config (opcional). Sin ella, se deriva de as:AudienceSecret.</summary>
        public const string SETTING_SECRETO = "Auth:SecretoPaseApp";
        private const string ETIQUETA_DERIVACION = "NestoAPI pase de acceso a la app v1";

        /// <summary>
        /// El secreto con el que se firman los pases: <see cref="SETTING_SECRETO"/> si está; si no, HMAC(as:AudienceSecret, etiqueta), que
        /// es otra clave (firmar un pase nunca sirve para firmar un JWT ni al revés). Null si no hay ninguno: sin secreto no hay pases.
        /// </summary>
        public static byte[] Secreto() => EnlaceFirmado.Secreto(SETTING_SECRETO, ETIQUETA_DERIVACION);

        /// <summary>Un pase nuevo y la huella con la que se guarda. Null si no hay secreto.</summary>
        public static string Crear(byte[] secreto, out string huella) => EnlaceFirmado.Crear(secreto, out huella);

        /// <summary>
        /// Comprueba la forma y la firma del pase. True y la huella con la que buscarlo si es nuestro; false si está mal formado, mal copiado
        /// o inventado (sin tocar la BD).
        /// </summary>
        public static bool Leer(string pase, byte[] secreto, out string huella) => EnlaceFirmado.Leer(pase, secreto, out huella);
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
