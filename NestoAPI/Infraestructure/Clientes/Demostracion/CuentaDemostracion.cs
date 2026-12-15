using NestoAPI.Models;
using System;
using System.Configuration;
using System.Linq;
using System.Security.Claims;
using System.Security.Principal;

namespace NestoAPI.Infraestructure.Clientes.Demostracion
{
    /// <summary>
    /// Cuenta de demostración de la app de clientes para la revisión de Apple (guía 2.1(a), OK de Carlos 15/12/26). La app entra con correo +
    /// código de 6 cifras; para la cuenta de demostración el código es FIJO y no se manda ningún correo. Todo lo demás del inicio de sesión es
    /// igual (topes, caducidad de 10 minutos, 5 fallos, comparación en tiempo constante).
    /// <list type="bullet">
    /// <item>Correo y código: appSettings <see cref="CLAVE_CORREO"/> y <see cref="CLAVE_CODIGO"/>, en secretos.config (fuera del repositorio;
    /// los pone Carlos). Si falta alguno o el código no son 6 cifras: como apagada.</item>
    /// <item>Interruptor: ParametrosUsuario empresa 1, «(defecto)», <see cref="CLAVE_INTERRUPTOR"/>. Solo «1» la enciende; sin fila, otro valor
    /// o si no se puede leer: APAGADA. Caché de 1 minuto.</item>
    /// <item>Marca: el claim <see cref="CLAIM"/> lo pone el servidor en el JWT (también en el refresco). Con la cuenta apagada, un token con la
    /// marca deja de valer (401, <see cref="FiltroCuentaDemostracion"/> y el refresco).</item>
    /// </list>
    /// </summary>
    public static class CuentaDemostracion
    {
        public const string CLAVE_INTERRUPTOR = "Clientes.CuentaDemostracion";
        public const string CLAVE_CORREO = "Clientes.CuentaDemostracion.Correo";
        public const string CLAVE_CODIGO = "Clientes.CuentaDemostracion.Codigo";
        /// <summary>El claim de la marca (valor «1»).</summary>
        public const string CLAIM = "demostracion";

        /// <summary>Para los tests: sustituyen al interruptor y a la configuración (null = los de verdad).</summary>
        internal static Func<bool> InterruptorSustituto { get; set; }
        internal static Func<string, string> ConfiguracionSustituta { get; set; }

        private static readonly object cerrojo = new object();
        private static bool? encendido;
        private static DateTime leidoUtc;
        private static readonly TimeSpan DURACION_CACHE = TimeSpan.FromMinutes(1);

        /// <summary>LA REGLA del interruptor (pura): solo «1» enciende.</summary>
        public static bool InterpretarInterruptor(string valor) => valor?.Trim() == "1";

        /// <summary>LA REGLA del código (pura): exactamente 6 cifras.</summary>
        public static bool CodigoValido(string codigo) => codigo != null && codigo.Length == 6 && codigo.All(c => c >= '0' && c <= '9');

        private static string Configuracion(string clave)
            => ConfiguracionSustituta != null ? ConfiguracionSustituta(clave) : ConfigurationManager.AppSettings[clave];

        private static string CorreoConfigurado => Configuracion(CLAVE_CORREO)?.Trim();
        private static string CodigoConfigurado => Configuracion(CLAVE_CODIGO)?.Trim();

        private static bool InterruptorEncendido()
        {
            if (InterruptorSustituto != null)
            {
                return InterruptorSustituto();
            }
            lock (cerrojo)
            {
                if (encendido.HasValue && DateTime.UtcNow - leidoUtc < DURACION_CACHE)
                {
                    return encendido.Value;
                }
                try
                {
                    encendido = InterpretarInterruptor(new LectorParametrosUsuario()
                        .LeerParametroSinDefecto(Constantes.Empresas.EMPRESA_POR_DEFECTO, "(defecto)", CLAVE_INTERRUPTOR));
                }
                catch
                {
                    encendido = false;
                }
                leidoUtc = DateTime.UtcNow;
                return encendido.Value;
            }
        }

        /// <summary>¿Está encendida? Interruptor a «1», correo configurado y código de 6 cifras.</summary>
        public static bool Activa()
            => !string.IsNullOrEmpty(CorreoConfigurado) && CodigoValido(CodigoConfigurado) && InterruptorEncendido();

        /// <summary>¿Es el correo de la cuenta de demostración Y está activa? (sin distinguir mayúsculas ni espacios).</summary>
        public static bool EsCorreoActivo(string email)
            => !string.IsNullOrWhiteSpace(email) && string.Equals(email.Trim(), CorreoConfigurado, StringComparison.OrdinalIgnoreCase) && Activa();

        /// <summary>El código fijo, solo si la cuenta está activa (null si no).</summary>
        internal static string CodigoFijo() => Activa() ? CodigoConfigurado : null;

        /// <summary>¿Lleva el token la marca de demostración?</summary>
        public static bool EsTokenDemostracion(IPrincipal usuario)
            => (usuario?.Identity as ClaimsIdentity)?.FindFirst(CLAIM)?.Value == "1";

        public static Claim Marca() => new Claim(CLAIM, "1");

        /// <summary>Mensaje del 403 de lo que no se guarda (de tú, como la app).</summary>
        public const string MENSAJE_NO_SE_GUARDA = "Estás en la cuenta de demostración: esto no se guarda.";
        /// <summary>Mensaje de los cobros (tarjeta y Aplázame), que nunca llegan a la pasarela.</summary>
        public const string MENSAJE_NO_SE_COBRA = "Estás en la cuenta de demostración: no se cobra nada ni se llama a la pasarela de pago.";
        /// <summary>Mensaje del 401 con la cuenta apagada.</summary>
        public const string MENSAJE_APAGADA = "La cuenta de demostración no está disponible.";
        /// <summary>Mensaje del 403 cuando se piden datos de otro cliente.</summary>
        public const string MENSAJE_OTRO_CLIENTE = "Estás en la cuenta de demostración: solo puedes ver los datos de la cuenta de demostración.";

        /// <summary>El cliente del token («cliente»), sin espacios.</summary>
        public static string ClienteDelToken(IPrincipal usuario)
            => (usuario?.Identity as ClaimsIdentity)?.FindFirst("cliente")?.Value?.Trim();
    }
}
