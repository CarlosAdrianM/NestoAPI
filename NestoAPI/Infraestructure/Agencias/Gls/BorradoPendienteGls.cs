using NestoAPI.Models;
using System;
using System.Linq;
using System.Threading.Tasks;
using System.Xml.Linq;

namespace NestoAPI.Infraestructure.Agencias.Gls
{
    /// <summary>Lo que contesta GLS (GetExpCli) por un código de barras.</summary>
    public enum RespuestaExpedicionGls
    {
        /// <summary>Devuelve la expedición (&lt;exp&gt;).</summary>
        LaTiene,
        /// <summary>Contesta sin expedición. OJO: lo mismo pasa con una uid equivocada; por sí solo NO prueba que no la tenga.</summary>
        SinExpedicion,
        /// <summary>No contesta (error HTTP, tiempo agotado, respuesta que no es XML…).</summary>
        SinRespuesta
    }

    /// <summary>La consulta de solo lectura GetExpCli (la del seguimiento) reducida a lo que importa para borrar.</summary>
    public interface IConsultaExpedicionGls
    {
        Task<RespuestaExpedicionGls> ConsultarAsync(string codigoBarras);
    }

    /// <summary>Sobre el mismo cliente que el seguimiento (<see cref="IClienteTrackingGls"/>). Nunca lanza.</summary>
    public class ConsultaExpedicionGls : IConsultaExpedicionGls
    {
        private readonly IClienteTrackingGls cliente;

        public ConsultaExpedicionGls(IClienteTrackingGls cliente)
        {
            this.cliente = cliente ?? throw new ArgumentNullException(nameof(cliente));
        }

        public async Task<RespuestaExpedicionGls> ConsultarAsync(string codigoBarras)
        {
            if (string.IsNullOrWhiteSpace(codigoBarras))
            {
                return RespuestaExpedicionGls.SinRespuesta;
            }
            try
            {
                XDocument doc = await cliente.ConsultarAsync(codigoBarras.Trim()).ConfigureAwait(false);
                if (doc == null)
                {
                    return RespuestaExpedicionGls.SinRespuesta;
                }
                return doc.Descendants().Any(e => e.Name.LocalName == "exp") ? RespuestaExpedicionGls.LaTiene : RespuestaExpedicionGls.SinExpedicion;
            }
            catch (Exception)
            {
                return RespuestaExpedicionGls.SinRespuesta;
            }
        }
    }

    /// <summary>GET api/EnviosAgencias/{id}/PuedeBorrarPendiente.</summary>
    public class PuedeBorrarPendienteDTO
    {
        public int Envio { get; set; }
        public bool PuedeBorrar { get; set; }
        /// <summary>Ver <see cref="ReglaBorrarPendienteGls"/> (SIN_CODIGO, NO_LO_TIENE; o NO_PENDIENTE, NO_ES_GLS, GRABADO_EN_GLS, GLS_LO_TIENE, GLS_NO_RESPONDE, NO_SE_PUEDE_SABER).</summary>
        public string Codigo { get; set; }
        /// <summary>Para el usuario, de usted.</summary>
        public string Motivo { get; set; }
    }

    /// <summary>
    /// 17/12/26 (envío 251983): un envío PENDIENTE de GLS lleva código de barras desde que se crea (lo calcula Nesto en local), así que tener
    /// código no quiere decir que GLS lo tenga. Se deja borrar SOLO si las dos cosas dicen que no: no consta una grabación aceptada en
    /// AgenciasLlamadasWeb (<see cref="CambiosGrabacionGls.DesdeLaBD"/>) Y GLS contesta que no lo tiene. Como GetExpCli contesta igual
    /// («no se encuentra la expedición») con una uid equivocada, ese «no» solo vale si, en la misma pasada, GLS SÍ devuelve un envío
    /// nuestro reciente de la misma agencia (control). Si algo no se puede saber, no se borra y se dice por qué. Pura.
    /// </summary>
    public static class ReglaBorrarPendienteGls
    {
        public const string SIN_CODIGO = "SIN_CODIGO";
        public const string NO_LO_TIENE = "NO_LO_TIENE";
        public const string NO_PENDIENTE = "NO_PENDIENTE";
        public const string NO_ES_GLS = "NO_ES_GLS";
        public const string GRABADO_EN_GLS = "GRABADO_EN_GLS";
        public const string GLS_LO_TIENE = "GLS_LO_TIENE";
        public const string GLS_NO_RESPONDE = "GLS_NO_RESPONDE";
        public const string NO_SE_PUEDE_SABER = "NO_SE_PUEDE_SABER";

        /// <summary>Lo que se sabe del envío antes de preguntar a GLS: null = hay que preguntar.</summary>
        public static PuedeBorrarPendienteDTO AntesDePreguntar(EnviosAgencia envio, bool? grabacionAceptada)
        {
            string codigo = envio.CodigoBarras?.Trim();
            if (envio.Estado >= Constantes.Agencias.ESTADO_EN_CURSO)
            {
                return No(envio, NO_PENDIENTE, $"El envío {envio.Numero} ya no está pendiente: actualice la lista.");
            }
            if (string.IsNullOrEmpty(codigo))
            {
                return Si(envio, SIN_CODIGO, null);
            }
            if (!AgenciasGls.Es(envio.Agencia))
            {
                return No(envio, NO_ES_GLS, $"No se puede borrar un envío ya registrado en la agencia (albarán {codigo}) porque la agencia no permite anularlo desde Nesto.");
            }
            if (grabacionAceptada == true)
            {
                return No(envio, GRABADO_EN_GLS, $"No se puede borrar: el envío {envio.Numero} (código {codigo}) ya se grabó en GLS. Anúlelo antes en GLS o hable con Almacén.");
            }
            if (grabacionAceptada == null)
            {
                return No(envio, NO_SE_PUEDE_SABER, $"No se ha podido comprobar si el envío {envio.Numero} se grabó en GLS: no se borra. Pruebe más tarde.");
            }
            return null;
        }

        /// <summary>
        /// Con lo que ha contestado GLS por el envío y por el envío de control (null = no había ningún envío de control que preguntar).
        /// </summary>
        public static PuedeBorrarPendienteDTO Decidir(EnviosAgencia envio, RespuestaExpedicionGls delEnvio, RespuestaExpedicionGls? delControl)
        {
            string codigo = envio.CodigoBarras?.Trim();
            switch (delEnvio)
            {
                case RespuestaExpedicionGls.LaTiene:
                    return No(envio, GLS_LO_TIENE, $"No se puede borrar: GLS tiene el envío {envio.Numero} (código {codigo}). Anúlelo antes en GLS o hable con Almacén.");
                case RespuestaExpedicionGls.SinRespuesta:
                    return No(envio, GLS_NO_RESPONDE, $"GLS no responde ahora mismo y no se puede saber si tiene el envío {envio.Numero}: no se borra. Pruebe más tarde.");
            }
            if (delControl == RespuestaExpedicionGls.LaTiene)
            {
                return Si(envio, NO_LO_TIENE, null);
            }
            if (delControl == RespuestaExpedicionGls.SinRespuesta)
            {
                return No(envio, GLS_NO_RESPONDE, $"GLS no responde ahora mismo y no se puede saber si tiene el envío {envio.Numero}: no se borra. Pruebe más tarde.");
            }
            // Sin control, o GLS tampoco devuelve un envío que sí tiene: la respuesta vacía puede ser de la cuenta, no del envío
            return No(envio, NO_SE_PUEDE_SABER, $"GLS no da datos del envío {envio.Numero}, pero tampoco de otro envío nuestro que sí tiene, así que no " +
                "se puede asegurar que no lo tenga: no se borra. Pruebe más tarde o avise a Informática si sigue pasando.");
        }

        private static PuedeBorrarPendienteDTO Si(EnviosAgencia envio, string codigo, string motivo)
            => new PuedeBorrarPendienteDTO { Envio = envio.Numero, PuedeBorrar = true, Codigo = codigo, Motivo = motivo };

        private static PuedeBorrarPendienteDTO No(EnviosAgencia envio, string codigo, string motivo)
            => new PuedeBorrarPendienteDTO { Envio = envio.Numero, PuedeBorrar = false, Codigo = codigo, Motivo = motivo };
    }

    /// <summary>El orden de las comprobaciones (BD, GLS por el envío, GLS por el control). Nunca lanza.</summary>
    public class ComprobacionBorradoPendienteGls
    {
        private readonly Func<EnviosAgencia, Task<XElement>> grabacion;
        private readonly IConsultaExpedicionGls consulta;
        private readonly Func<EnviosAgencia, Task<string>> codigoControl;

        /// <param name="grabacion">La grabación aceptada del envío (<see cref="CambiosGrabacionGls.DesdeLaBD"/>), null si no hay.</param>
        /// <param name="codigoControl">El código de un envío reciente de la misma agencia que GLS tiene que tener, o null.</param>
        public ComprobacionBorradoPendienteGls(Func<EnviosAgencia, Task<XElement>> grabacion, IConsultaExpedicionGls consulta,
            Func<EnviosAgencia, Task<string>> codigoControl)
        {
            this.grabacion = grabacion ?? throw new ArgumentNullException(nameof(grabacion));
            this.consulta = consulta ?? throw new ArgumentNullException(nameof(consulta));
            this.codigoControl = codigoControl ?? throw new ArgumentNullException(nameof(codigoControl));
        }

        public async Task<PuedeBorrarPendienteDTO> ComprobarAsync(EnviosAgencia envio)
        {
            if (envio == null)
            {
                throw new ArgumentNullException(nameof(envio));
            }
            bool? grabada = null;
            bool hacePreguntar = envio.Estado < Constantes.Agencias.ESTADO_EN_CURSO && !string.IsNullOrWhiteSpace(envio.CodigoBarras) && AgenciasGls.Es(envio.Agencia);
            if (hacePreguntar)
            {
                try
                {
                    grabada = await grabacion(envio).ConfigureAwait(false) != null;
                }
                catch (Exception ex)
                {
                    ElmahHelper.Log(new Exception($"[Borrar pendiente GLS] No se ha podido leer la grabación del envío {envio.Numero}: {ex.Message}", ex));
                }
            }
            PuedeBorrarPendienteDTO antes = ReglaBorrarPendienteGls.AntesDePreguntar(envio, grabada);
            if (antes != null)
            {
                return antes;
            }
            RespuestaExpedicionGls delEnvio = await consulta.ConsultarAsync(envio.CodigoBarras).ConfigureAwait(false);
            RespuestaExpedicionGls? delControl = null;
            if (delEnvio == RespuestaExpedicionGls.SinExpedicion)
            {
                string control = null;
                try
                {
                    control = await codigoControl(envio).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    ElmahHelper.Log(new Exception($"[Borrar pendiente GLS] No se ha podido leer el envío de control: {ex.Message}", ex));
                }
                if (!string.IsNullOrWhiteSpace(control))
                {
                    delControl = await consulta.ConsultarAsync(control).ConfigureAwait(false);
                }
            }
            return ReglaBorrarPendienteGls.Decidir(envio, delEnvio, delControl);
        }
    }
}
