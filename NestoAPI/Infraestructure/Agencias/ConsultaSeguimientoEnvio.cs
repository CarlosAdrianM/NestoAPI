using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.Agencias
{
    /// <summary>
    /// Novedad 1743 (21/12/26): respuesta de GET api/EnviosAgencias/{id}/Seguimiento, la misma para todas las agencias. Siempre
    /// llega (salvo 403/404): si la agencia no da los pasos o falla, <see cref="TieneEventos"/> es false y <see cref="Mensaje"/>
    /// dice por qué, de usted.
    /// </summary>
    public class SeguimientoEnvioDTO
    {
        public int Numero { get; set; }
        /// <summary>El id de la agencia (EnviosAgencia.Agencia).</summary>
        public int Agencia { get; set; }
        public string NombreAgencia { get; set; }
        /// <summary>El albarán o código de barras de la agencia (null si todavía no lo tiene).</summary>
        public string CodigoSeguimiento { get; set; }
        /// <summary>EnviosAgencia.Estado tal cual (no lo cambia esta consulta).</summary>
        public short Estado { get; set; }
        /// <summary>El enlace de su página, el mismo de GET …/EnlaceSeguimiento (null si no hay).</summary>
        public string Url { get; set; }
        /// <summary>La agencia da el historial (implementa <see cref="IEventosSeguimientoAgenciaRemota"/>) y ha devuelto algún paso.</summary>
        public bool TieneEventos { get; set; }
        /// <summary>
        /// Se le ha preguntado a la agencia (da el historial y el envío tiene código), haya contestado o no. Con TieneEventos =
        /// false, el Mensaje es lo que ha pasado al preguntarle (no lo encuentra, cupo, error): el cliente lo enseña en vez de
        /// abrir su página a ciegas. Aditivo, no está en el encargo original.
        /// </summary>
        public bool AgenciaConsultada { get; set; }
        public List<EventoSeguimientoEnvioDTO> Eventos { get; set; } = new List<EventoSeguimientoEnvioDTO>();
        /// <summary>Texto para el usuario cuando no hay pasos que enseñar; null si los hay.</summary>
        public string Mensaje { get; set; }
    }

    /// <summary>Novedad 1743: un paso del seguimiento, del más reciente al más antiguo.</summary>
    public class EventoSeguimientoEnvioDTO
    {
        public DateTime? Fecha { get; set; }
        public string Descripcion { get; set; }
        public string Detalle { get; set; }
        public string Lugar { get; set; }
        /// <summary>Nuestro estado (los valores de EnviosAgencia.Estado) si el paso se traduce a uno; null si no.</summary>
        public short? Estado { get; set; }
    }

    /// <summary>Lo que ha pasado al pedir el historial a la agencia.</summary>
    public enum ResultadoEventosSeguimiento
    {
        /// <summary>La agencia no implementa <see cref="IEventosSeguimientoAgenciaRemota"/> (o no tiene seguimiento remoto).</summary>
        AgenciaSinHistorial,
        SinCodigo,
        ConEventos,
        NoEncontrado,
        CupoAgotado,
        Error
    }

    /// <summary>
    /// Novedad 1743: la regla PURA de qué se le dice al usuario según lo que haya pasado al pedir el historial. Sin agencias:
    /// solo el nombre para el texto.
    /// </summary>
    public static class ReglaSeguimientoEnvio
    {
        public const string MENSAJE_SIN_HISTORIAL = "Esta agencia no da el detalle del seguimiento: se abre su página.";
        public const string MENSAJE_SIN_CODIGO = "El envío todavía no tiene número de seguimiento.";

        public static (bool TieneEventos, bool AgenciaConsultada, string Mensaje) Decidir(ResultadoEventosSeguimiento resultado, string nombreAgencia,
            string error = null)
        {
            string agencia = string.IsNullOrWhiteSpace(nombreAgencia) ? "La agencia" : nombreAgencia.Trim();
            switch (resultado)
            {
                case ResultadoEventosSeguimiento.ConEventos:
                    return (true, true, null);
                case ResultadoEventosSeguimiento.SinCodigo:
                    return (false, false, MENSAJE_SIN_CODIGO);
                case ResultadoEventosSeguimiento.NoEncontrado:
                    return (false, true, $"{agencia} no encuentra todavía este envío.");
                case ResultadoEventosSeguimiento.CupoAgotado:
                    return (false, true, $"{agencia} no permite más consultas ahora mismo. Vuelva a intentarlo en unos minutos.");
                case ResultadoEventosSeguimiento.Error:
                    string motivo = string.IsNullOrWhiteSpace(error) ? "no ha contestado." : error.Trim();
                    return (false, true, $"No se ha podido consultar a {agencia}: {motivo}");
                default:
                    return (false, false, MENSAJE_SIN_HISTORIAL);
            }
        }
    }

    /// <summary>
    /// Novedad 1743: la consulta del seguimiento de un envío para Nesto. Pregunta a la agencia (si implementa
    /// <see cref="IEventosSeguimientoAgenciaRemota"/> y el envío tiene código), pasa los pasos al DTO y, con
    /// <see cref="ReglaSeguimientoEnvio"/>, el mensaje. Un fallo de la agencia NO lanza: va al <c>registrarError</c> (ELMAH) y al
    /// mensaje; el corte por cupo es esperable y no se registra (como en «Actualizar estado»). Solo lectura.
    /// </summary>
    public static class ConsultaSeguimientoEnvio
    {
        public static async Task<SeguimientoEnvioDTO> ConsultarAsync(SeguimientoEnvioDTO envio, IEventosSeguimientoAgenciaRemota agencia,
            Action<Exception> registrarError = null)
        {
            if (envio == null) throw new ArgumentNullException(nameof(envio));
            envio.Eventos = new List<EventoSeguimientoEnvioDTO>();
            string codigo = envio.CodigoSeguimiento?.Trim();
            envio.CodigoSeguimiento = string.IsNullOrEmpty(codigo) ? null : codigo;

            ResultadoEventosSeguimiento resultado;
            string error = null;
            if (agencia == null)
            {
                resultado = ResultadoEventosSeguimiento.AgenciaSinHistorial;
            }
            else if (envio.CodigoSeguimiento == null)
            {
                resultado = ResultadoEventosSeguimiento.SinCodigo;
            }
            else
            {
                try
                {
                    IReadOnlyList<EventoSeguimientoRemoto> eventos = await agencia.ConsultarEventosAsync(envio.CodigoSeguimiento).ConfigureAwait(false);
                    envio.Eventos = (eventos ?? new List<EventoSeguimientoRemoto>())
                        .Where(e => e != null)
                        .Select(e => new EventoSeguimientoEnvioDTO
                        {
                            Fecha = e.Fecha,
                            Descripcion = string.IsNullOrWhiteSpace(e.Descripcion) ? e.Codigo?.Trim() : e.Descripcion.Trim(),
                            Detalle = string.IsNullOrWhiteSpace(e.Detalle) ? null : e.Detalle.Trim(),
                            Lugar = string.IsNullOrWhiteSpace(e.Lugar) ? null : e.Lugar.Trim(),
                            Estado = e.Estado.HasValue ? (short?)e.Estado.Value : null
                        })
                        .ToList();
                    resultado = envio.Eventos.Any() ? ResultadoEventosSeguimiento.ConEventos : ResultadoEventosSeguimiento.NoEncontrado;
                }
                catch (CupoAgenciaAgotadoException)
                {
                    resultado = ResultadoEventosSeguimiento.CupoAgotado;
                }
                catch (Exception ex)
                {
                    resultado = ResultadoEventosSeguimiento.Error;
                    error = ex.Message;
                    try
                    {
                        registrarError?.Invoke(new Exception(
                            $"No se pudo consultar el seguimiento del envío {envio.Numero} ({envio.NombreAgencia?.Trim()}, {envio.CodigoSeguimiento}): {ex.Message}", ex));
                    }
                    catch
                    {
                        // el registro nunca tumba la respuesta
                    }
                }
            }

            (bool tieneEventos, bool consultada, string mensaje) = ReglaSeguimientoEnvio.Decidir(resultado, envio.NombreAgencia, error);
            envio.TieneEventos = tieneEventos;
            envio.AgenciaConsultada = consultada;
            envio.Mensaje = mensaje;
            return envio;
        }
    }
}
