using NestoAPI.Infraestructure.Agencias.Gls;
using NestoAPI.Infraestructure.Agencias.RepartoPropio;
using NestoAPI.Models;
using System;

namespace NestoAPI.Infraestructure.Agencias
{
    /// <summary>
    /// Incidencia 1689 (Carlos 15/12/26; envío 252192 del pedido 931899, reenvío del 251667 de GLS): un envío sin tramitar que cambia de
    /// agencia se quedaba con el código de barras de la anterior («61197140252192», el de GLS calculado en local). En el reparto propio,
    /// Tramitar e «Imprimir etiqueta» veían código y lo reimprimían, y AgenciaRemotaRepartoPropio no lo reconoce (no es RP{número}):
    /// 502 siempre, sin salida desde la pantalla. Pura.
    /// </summary>
    public static class ReglaCodigoBarrasCambioAgencia
    {
        public const string CAMPO_HISTORIA = "CodigoBarras";

        /// <summary>Qué hacer con el código de barras de un envío que cambia de agencia.</summary>
        public enum Decision
        {
            /// <summary>No cambia la agencia, ya está tramitado, no tiene código o el PUT trae otro: no se toca nada.</summary>
            NoAplica,
            /// <summary>Era un código calculado en local por la agencia anterior y no registrado en ella: se vacía.</summary>
            Vaciar,
            /// <summary>Puede estar vivo en la agencia anterior: se conserva, como antes (y queda en ELMAH).</summary>
            Conservar
        }

        /// <summary>
        /// La decisión al cambiar de agencia (PUT). <paramref name="anteriorConGestionRemota"/>: la agencia anterior registra los envíos
        /// en su sistema al imprimir (CTT, Innovatrans). <paramref name="grabadoEnGls"/>: si la anterior es GLS, si hay una grabación
        /// aceptada con ese código (null = no se ha podido saber).
        /// </summary>
        public static Decision Decidir(EnviosAgencia registrado, EnviosAgencia nuevo, bool anteriorConGestionRemota, bool? grabadoEnGls)
        {
            if (registrado == null || nuevo == null || registrado.Agencia == nuevo.Agencia
                || registrado.Estado >= Constantes.Agencias.ESTADO_TRAMITADO || nuevo.Estado >= Constantes.Agencias.ESTADO_TRAMITADO)
            {
                return Decision.NoAplica;
            }
            string anterior = registrado.CodigoBarras?.Trim();
            if (string.IsNullOrEmpty(anterior) || !string.Equals(anterior, nuevo.CodigoBarras?.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                return Decision.NoAplica;
            }
            // El reparto propio no registra en nadie: su RP{número} (o uno ajeno que trajera) no vale en otra agencia.
            if (registrado.Agencia == Constantes.Agencias.AGENCIA_REPARTO_PROPIO)
            {
                return Decision.Vaciar;
            }
            // GLS: el código lo calcula Nesto (o la API) al crear el envío; solo está en GLS si se grabó (Agencias:GlsTramitarPorApi
            // graba sin pasar a Tramitado). Si no se sabe, prudencia.
            if (AgenciasGls.Es(registrado.Agencia))
            {
                return grabadoEnGls == false ? Decision.Vaciar : Decision.Conservar;
            }
            // CTT e Innovatrans: el albarán es suyo (se lo dan al registrar). Las demás: no sabemos de dónde sale. Como antes.
            return Decision.Conservar;
        }

        /// <summary>
        /// Rescate de los que ya están así: un envío del reparto propio sin tramitar (En curso o pendiente) cuyo código no es el suyo
        /// (RP{número}) se trata como si no tuviera código: se registra como un alta normal.
        /// </summary>
        public static bool EsCodigoAjenoRepartoPropio(EnviosAgencia envio)
        {
            if (envio == null || envio.Agencia != Constantes.Agencias.AGENCIA_REPARTO_PROPIO || envio.Estado > Constantes.Agencias.ESTADO_EN_CURSO)
            {
                return false;
            }
            string codigo = envio.CodigoBarras?.Trim();
            if (string.IsNullOrEmpty(codigo))
            {
                return false;
            }
            return !(CodigoBultoRepartoPropio.TryLeerAlbaran(codigo, out int numero) && numero == envio.Numero);
        }

        /// <summary>La fila de EnviosHistoria con el código que se quita (Campo «CodigoBarras», ValorAnterior el código).</summary>
        public static EnvioHistoria Historia(int numeroEnvio, string codigoAnterior, string observaciones, string usuario, DateTime ahora)
        {
            string codigo = codigoAnterior?.Trim() ?? string.Empty;
            string quien = string.IsNullOrWhiteSpace(usuario) ? "NestoAPI" : usuario.Trim();
            return new EnvioHistoria
            {
                NumeroEnvio = numeroEnvio,
                Campo = CAMPO_HISTORIA,
                ValorAnterior = codigo.Length <= 50 ? codigo : codigo.Substring(0, 50),
                Observaciones = observaciones,
                Usuario = quien.Length <= 50 ? quien : quien.Substring(0, 50),
                FechaModificacion = ahora
            };
        }

        public static string ObservacionesCambioAgencia(int agenciaAnterior, int agenciaNueva) =>
            $"Cambio de la agencia {agenciaAnterior} a la {agenciaNueva}: el código de barras de la anterior no se había registrado en ella " +
            "y no vale en la nueva; se registrará con el suyo (incidencia 1689).";

        public const string OBSERVACIONES_RESCATE =
            "El envío del reparto propio llevaba un código de barras que no es el suyo (de otra agencia): se registra con RP y su número (incidencia 1689).";
    }
}
