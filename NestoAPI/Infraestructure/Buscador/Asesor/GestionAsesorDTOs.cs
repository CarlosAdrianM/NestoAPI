using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.Buscador.Asesor
{
    /// <summary>Falta Scripts/BuscadorAsesorGestion.sql: lo nuevo de la validación y la supervisión contesta 503; lo demás sigue igual.</summary>
    public class AsesorGestionSinTablasException : Exception
    {
        public const string CODIGO = "BUSCADOR_ASESOR_GESTION_SIN_TABLAS";
        public const string MENSAJE = "La validación de afirmaciones del asesor todavía no está preparada. Avise a Informática.";

        public AsesorGestionSinTablasException(Exception interna = null) : base(MENSAJE, interna)
        {
        }
    }

    /// <summary>Un 409 con su código (propuesta ya decidida, sin redactar, sin el texto CRITERIO…).</summary>
    public class AsesorConflictoException : Exception
    {
        public const string PROPUESTA_DECIDIDA = "PROPUESTA_DECIDIDA";
        public const string PROPUESTA_SIN_REDACTAR = "PROPUESTA_SIN_REDACTAR";
        public const string PROPUESTA_YA_DECIDIDA_ASI = "PROPUESTA_YA_DECIDIDA_ASI";
        public const string SIN_TEXTO_CRITERIO = "BUSCADOR_ASESOR_SIN_TEXTO_CRITERIO";
        public const string VERIFICACION_YA_VOTADA = "VERIFICACION_YA_VOTADA";
        public const string VERIFICACION_CERRADA = "VERIFICACION_CERRADA";
        public const string VERIFICACIONES_APAGADAS = "VERIFICACIONES_APAGADAS";

        public string Codigo { get; }

        public AsesorConflictoException(string codigo, string mensaje) : base(mensaje)
        {
            Codigo = codigo;
        }
    }

    /// <summary>«Probar»: lo anterior de la charla que se da y dónde se apunta el gasto (modelo, tokens de entrada y salida, coste).</summary>
    public class ModoPruebaAsesor
    {
        public List<MensajeHistorialAsesor> Historial { get; set; } = new List<MensajeHistorialAsesor>();
        public Func<string, int, int, decimal, Task> GuardarGasto { get; set; }
    }

    // ---------------------------------------------------------------- La carta de validar y el trivial (neutros y anónimos)

    public class ProductoAfirmacionAsesorDTO : ITarjetaAsesor
    {
        public string Producto { get; set; }
        public string Nombre { get; set; }
        public string Sentido { get; set; }
        public int? Disponible { get; set; }
        public decimal? Precio { get; set; }
        public string UrlFoto { get; set; }
        public int? Tamano { get; set; }
        public string UnidadMedida { get; set; }
    }

    public class AfirmacionAsesorDTO
    {
        public string Texto { get; set; }
        public List<ProductoAfirmacionAsesorDTO> Productos { get; set; } = new List<ProductoAfirmacionAsesorDTO>();
        public bool Seguridad { get; set; }
        public string Aviso { get; set; }
    }

    /// <summary>Lo que contestó el asesor, como se enseña en la carta.</summary>
    public class RespuestaCartaAsesorDTO
    {
        public string Tipo { get; set; }
        public string Aviso { get; set; }
        public string Respuesta { get; set; }
        public string PreguntaClave { get; set; }
        public List<OpcionAsesorDTO> Opciones { get; set; } = new List<OpcionAsesorDTO>();
        public List<SegunRespuestaAsesorDTO> SegunRespuesta { get; set; } = new List<SegunRespuestaAsesorDTO>();
        public List<NombradoAsesorDTO> Nombrados { get; set; } = new List<NombradoAsesorDTO>();
    }

    /// <summary>La carta «¿Está de acuerdo con esta afirmación?»: sin autores, sin recuento, sin votos de nadie (precisión de Carlos, 13:45).</summary>
    public class CartaValidacionAsesorDTO
    {
        public const string TEXTO = "¿Está de acuerdo con esta afirmación?";

        public int Propuesta { get; set; }
        public string Pregunta { get; set; }
        public string Antes { get; set; }
        public RespuestaCartaAsesorDTO Respuesta { get; set; }
        public AfirmacionAsesorDTO Afirmacion { get; set; }
        public int PuntosPosibles { get; set; }
        public string Texto { get; set; } = TEXTO;
    }

    /// <summary>El trivial de la espera (Carlos, 14:00), con la forma que ya tiene Nesto.</summary>
    public class TrivialAsesorDTO
    {
        public const string TEXTO = "Mientras preparo la respuesta, ¿jugamos al trivial?";

        /// <summary>La propuesta (se vota con POST …/Validaciones/{Id}/Voto y Origen «Trivial»).</summary>
        public int Id { get; set; }
        /// <summary>El texto tal cual: la pregunta resumida y la afirmación.</summary>
        public string Afirmacion { get; set; }
        public bool Obligatorio { get; set; }
        public string Texto { get; set; } = TEXTO;
        public int PuntosPosibles { get; set; } = ReglaPuntosAsesor.PUNTOS_VALIDAR;
        /// <summary>
        /// Los productos que nombra la afirmación (los mismos de la carta, sin precio ni nada más), para abrir su ficha. Aditivo
        /// (18/12/26); vacío si no nombra ninguno.
        /// </summary>
        public List<ProductoTrivialAsesorDTO> Productos { get; set; } = new List<ProductoTrivialAsesorDTO>();
    }

    /// <summary>Un producto del trivial: solo la referencia, el nombre y si se recomienda o se evita.</summary>
    public class ProductoTrivialAsesorDTO
    {
        public string Producto { get; set; }
        public string Nombre { get; set; }
        /// <summary>«recomendar» o «evitar».</summary>
        public string Sentido { get; set; }
    }

    public class PeticionVotoAsesorDTO
    {
        public const string ORIGEN_VALIDACION = "Validacion";
        public const string ORIGEN_TRIVIAL = "Trivial";

        public string Voto { get; set; }
        public string Motivo { get; set; }
        /// <summary>«Trivial» si viene del trivial de la espera; si no, «Validacion».</summary>
        public string Origen { get; set; }
    }

    /// <summary>Tras votar: el estado (null desde el trivial) y los puntos; nunca el recuento ni los votos de los demás.</summary>
    public class RespuestaVotoAsesorDTO
    {
        public const string TEXTO_EN_VOTACION = "Gracias. Su voto está guardado.";
        public const string TEXTO_ACEPTADA = "Gracias. Con su voto, la afirmación pasa a ser un criterio del asesor.";
        public const string TEXTO_RECHAZADA = "Gracias. Con su voto, la afirmación queda descartada.";
        public const string TEXTO_TRIVIAL_PUNTOS = "¡Gracias! +{0} puntos.";
        public const string TEXTO_TRIVIAL = "Gracias.";

        public int Propuesta { get; set; }
        [JsonProperty(NullValueHandling = NullValueHandling.Include)]
        public string Estado { get; set; }
        public string Texto { get; set; }
        public PuntosPreguntaAsesorDTO Puntos { get; set; }
    }

    public class CuantasAsesorDTO
    {
        public int Cuantas { get; set; }
    }

    // ---------------------------------------------------------------- Supervisión

    public class AportacionSupervisionAsesorDTO
    {
        public string Clave { get; set; }
        public string Usuario { get; set; }
        public string Tipo { get; set; }
        public string Producto { get; set; }
        public string NombreProducto { get; set; }
        public string Texto { get; set; }
        public DateTime Fecha { get; set; }
    }

    public class FiabilidadAsesorDTO
    {
        public int Contestadas { get; set; }
        public int Aciertos { get; set; }
        public bool Cuenta { get; set; }
    }

    public class VotoSupervisionAsesorDTO
    {
        public string Usuario { get; set; }
        public string Voto { get; set; }
        public string Motivo { get; set; }
        public DateTime Fecha { get; set; }
        public bool EsDirectoraTecnica { get; set; }
        public string Origen { get; set; }
        /// <summary>Null con menos de las de control mínimas.</summary>
        public FiabilidadAsesorDTO Fiabilidad { get; set; }
    }

    public class VotanteAsesorDTO
    {
        public string Usuario { get; set; }
        public int Votos { get; set; }
        public int Contestadas { get; set; }
        public int Aciertos { get; set; }
        public decimal? Porcentaje { get; set; }
        public bool Cuenta { get; set; }
    }

    public class PropuestaSupervisionAsesorDTO
    {
        public int Propuesta { get; set; }
        public string Estado { get; set; }
        public string Tipo { get; set; }
        public bool Seguridad { get; set; }
        public int Mensaje { get; set; }
        public Guid Charla { get; set; }
        public DateTime FechaMensaje { get; set; }
        public string PreguntadoPor { get; set; }
        public string Pregunta { get; set; }
        public bool EsContinuacion { get; set; }
        /// <summary>Lo anterior de la charla, como en la carta (null si no es una continuación). Aditivo, del mismo lote que la página.</summary>
        public string Antes { get; set; }
        public string RespuestaResumen { get; set; }
        public CriterioPropuestoAsesorDTO Criterio { get; set; }
        public List<AportacionSupervisionAsesorDTO> Aportaciones { get; set; } = new List<AportacionSupervisionAsesorDTO>();
        public List<string> Autores { get; set; } = new List<string>();
        public List<VotoSupervisionAsesorDTO> Votos { get; set; } = new List<VotoSupervisionAsesorDTO>();
        public int Si { get; set; }
        public int No { get; set; }
        public int NoSe { get; set; }
        public int? FaltanParaDecidir { get; set; }
        public bool SoloDirectoraTecnica { get; set; }
        public string CriterioClave { get; set; }
        public bool? CriterioActivo { get; set; }
        public DateTime Fecha { get; set; }
        public DateTime? Decidida { get; set; }
        public string DecididaPor { get; set; }
        public string MotivoDecision { get; set; }
        public int Intentos { get; set; }
        public string UltimoError { get; set; }
    }

    public class PaginaPropuestasAsesorDTO
    {
        public int Total { get; set; }
        public int EnVotacion { get; set; }
        public int SinRedactar { get; set; }
        public int Seguridad { get; set; }
        public int Pagina { get; set; }
        public int Tamano { get; set; }
        public List<PropuestaSupervisionAsesorDTO> Filas { get; set; } = new List<PropuestaSupervisionAsesorDTO>();
    }

    public class FiltroPropuestasAsesor
    {
        /// <summary>Null = todas.</summary>
        public string Estado { get; set; }
        public string Tipo { get; set; }
        public bool? Seguridad { get; set; }
        public DateTime Desde { get; set; }
        public DateTime HastaExclusive { get; set; }
        public int Pagina { get; set; } = 1;
        public int Tamano { get; set; } = 50;
        /// <summary>Solo esa propuesta (para devolverla tras corregirla).</summary>
        public int? Id { get; set; }
    }

    public class PeticionForzarAsesorDTO
    {
        public const string ACEPTAR = "Aceptar";
        public const string RECHAZAR = "Rechazar";

        public string Decision { get; set; }
        public string Motivo { get; set; }
        public bool Ensayo { get; set; } = true;
        public CriterioPropuestoAsesorDTO Criterio { get; set; }
    }

    public class PuntosDadosAsesorDTO
    {
        public string Usuario { get; set; }
        public int Puntos { get; set; }
    }

    public class ResultadoForzarAsesorDTO
    {
        public bool Ensayo { get; set; }
        public int Propuesta { get; set; }
        public string Estado { get; set; }
        public string CriterioClave { get; set; }
        public List<PuntosDadosAsesorDTO> PuntosDados { get; set; } = new List<PuntosDadosAsesorDTO>();
        public bool VectorCalculado { get; set; }
        public List<string> Avisos { get; set; } = new List<string>();
    }

    public class PeticionRedactarAsesorDTO
    {
        public bool Ensayo { get; set; } = true;
    }

    public class ResultadoRedactarAsesorDTO
    {
        public bool Ensayo { get; set; }
        public int Propuesta { get; set; }
        public CriterioPropuestoAsesorDTO Criterio { get; set; }
        public List<string> Avisos { get; set; } = new List<string>();
    }

    public class PeticionProbarAsesorDTO
    {
        public int Mensaje { get; set; }
    }

    public class ResultadoProbarAsesorDTO
    {
        public int Mensaje { get; set; }
        public RespuestaPreguntarAsesorDTO Antes { get; set; }
        public RespuestaPreguntarAsesorDTO Ahora { get; set; }
        public bool Cambia { get; set; }
        public List<string> Diferencias { get; set; } = new List<string>();
    }

    public class CriterioJuegoAsesorDTO
    {
        public string Clave { get; set; }
        public string Pregunta { get; set; }
        public string Texto { get; set; }
        public List<ProductoCriterioAsesorDTO> Productos { get; set; } = new List<ProductoCriterioAsesorDTO>();
        public bool Seguridad { get; set; }
        public string Aviso { get; set; }
        public bool Activo { get; set; }
        public List<string> Autores { get; set; } = new List<string>();
        public string AceptadoPor { get; set; }
        public DateTime? Fecha { get; set; }
        public int? Propuesta { get; set; }
        public int? Mensaje { get; set; }
        public bool TieneVector { get; set; }
        /// <summary>Siempre null: contarlo no sale gratis de lo guardado (ver docs/claude/buscador.md).</summary>
        [JsonProperty(NullValueHandling = NullValueHandling.Include)]
        public int? Usos { get; set; }
    }

    public class PeticionActivoCriterioAsesorDTO
    {
        public bool Activo { get; set; }
        public string Motivo { get; set; }
    }

    public class PeticionCorregirCriterioAsesorDTO : CriterioPropuestoAsesorDTO
    {
        public string Motivo { get; set; }
    }

    public class ResultadoCriterioAsesorDTO
    {
        public string Clave { get; set; }
        public bool Activo { get; set; }
        public bool VectorCalculado { get; set; }
        public List<string> Avisos { get; set; } = new List<string>();
    }

    public class RetoGestionAsesorDTO
    {
        public int Mensaje { get; set; }
        public DateTime Fecha { get; set; }
        public string Usuario { get; set; }
        public string Pregunta { get; set; }
        public int Opciones { get; set; }
        public bool AptoPorRegla { get; set; }
        public string MotivoRegla { get; set; }
        public bool? AMano { get; set; }
        public bool Apto { get; set; }
        public int Valoraciones { get; set; }
    }

    public class PaginaRetosAsesorDTO
    {
        public int Total { get; set; }
        public int Pagina { get; set; }
        public int Tamano { get; set; }
        public List<RetoGestionAsesorDTO> Filas { get; set; } = new List<RetoGestionAsesorDTO>();
    }

    public class FueraDelMarcadorAsesorDTO
    {
        public List<string> Usuarios { get; set; } = new List<string>();
        public string Motivo { get; set; }
    }

    public class ResumenGestionAsesorDTO
    {
        public int PreguntasHoy { get; set; }
        public int PreguntasSemana { get; set; }
        public int Valoraciones { get; set; }
        public int Participantes { get; set; }
        public int PropuestasEnVotacion { get; set; }
        public int SinRedactar { get; set; }
        public int Seguridad { get; set; }
        public int AceptadasSolasSemana { get; set; }
        public int RechazadasSemana { get; set; }
        public int CriteriosDelJuego { get; set; }
        public int VotosSemana { get; set; }
        public decimal GastoHoyUsd { get; set; }
        public decimal GastoMesUsd { get; set; }
        public DateTime DesdeSemana { get; set; }
    }

    // ---------------------------------------------------------------- Lo que lee y escribe el repositorio

    /// <summary>Una propuesta tal como está guardada.</summary>
    public class PropuestaLeidaAsesor
    {
        public int Id { get; set; }
        public int Mensaje { get; set; }
        public string Grupo { get; set; }
        public string Tipo { get; set; }
        public string Producto { get; set; }
        public string Estado { get; set; }
        public bool Seguridad { get; set; }
        public string Pregunta { get; set; }
        public string Texto { get; set; }
        public string Productos { get; set; }
        public string Aviso { get; set; }
        public string CriterioClave { get; set; }
        public int Intentos { get; set; }
        public string UltimoError { get; set; }
        public DateTime? Redactada { get; set; }
        public DateTime? Decidida { get; set; }
        public string DecididaPor { get; set; }
        public string MotivoDecision { get; set; }
        public DateTime Fecha { get; set; }

        /// <summary>La redacción guardada (null si aún no tiene texto).</summary>
        public CriterioPropuestoAsesorDTO Criterio()
        {
            if (string.IsNullOrWhiteSpace(Texto))
            {
                return null;
            }
            List<ProductoCriterioAsesorDTO> productos = null;
            if (!string.IsNullOrWhiteSpace(Productos))
            {
                try
                {
                    productos = JsonConvert.DeserializeObject<List<ProductoCriterioAsesorDTO>>(Productos);
                }
                catch (JsonException)
                {
                    productos = null;
                }
            }
            return new CriterioPropuestoAsesorDTO
            {
                Pregunta = Pregunta,
                Texto = Texto,
                Productos = productos ?? new List<ProductoCriterioAsesorDTO>(),
                Seguridad = Seguridad,
                Aviso = Aviso
            };
        }
    }

    /// <summary>Las de control contestadas por alguien (Sí/No) y en cuántas acertó.</summary>
    public class ControlVotanteAsesor
    {
        public int Contestadas { get; set; }
        public int Aciertos { get; set; }
    }

    /// <summary>Lo que se lee, bloqueado, antes de decidir una propuesta.</summary>
    public class EstadoDecisionAsesor
    {
        public PropuestaLeidaAsesor Propuesta { get; set; }
        /// <summary>Los autores (sin dominio): quienes hicieron las aportaciones.</summary>
        public List<string> Autores { get; set; } = new List<string>();
        public List<VotoLeidoAsesor> Votos { get; set; } = new List<VotoLeidoAsesor>();
        /// <summary>Las de control de cada votante de la propuesta (sin fila = ninguna).</summary>
        public Dictionary<string, ControlVotanteAsesor> Control { get; set; } = new Dictionary<string, ControlVotanteAsesor>(StringComparer.OrdinalIgnoreCase);
        /// <summary>Null si la propuesta no tiene criterio o no existe la fila.</summary>
        public bool? CriterioActivo { get; set; }
        /// <summary>Las claves de criterio que empiezan por J (para la siguiente J{n}).</summary>
        public List<string> ClavesJ { get; set; } = new List<string>();
        /// <summary>Los votos de hoy de quien vota que ya han puntuado.</summary>
        public int ValidarHoy { get; set; }
        /// <summary>Los puntos que tiene quien vota por votar esta propuesta (null si no tiene línea).</summary>
        public int? ValidarEsta { get; set; }
        /// <summary>El trivial pendiente (o ya votado) de quien vota para esta propuesta, el más reciente; null si no hay.</summary>
        public int? Trivial { get; set; }
        public bool TrivialEsControl { get; set; }
    }

    public enum AccionCriterioAsesor
    {
        Nada,
        Crear,
        Activar,
        Desactivar,
        Actualizar
    }

    public class LineaPlanAsesor
    {
        public string Usuario { get; set; }
        public string Clave { get; set; }
        public string Concepto { get; set; }
        public int Puntos { get; set; }
        public int? Mensaje { get; set; }
        /// <summary>Solo se inserta si no está (los 50 del criterio: una vez, nunca se cambian).</summary>
        public bool SoloSiNoExiste { get; set; }
    }

    /// <summary>Lo que hay que escribir al votar o forzar una propuesta (todo en la misma transacción).</summary>
    public class PlanDecisionAsesor
    {
        /// <summary>El voto que se guarda en BuscadorAsesorVotos (null = ninguno: forzar o el voto de una de control).</summary>
        public VotoLeidoAsesor Voto { get; set; }
        public string OrigenVoto { get; set; }
        /// <summary>El trivial que se marca votado (con su voto si es de control).</summary>
        public int? Trivial { get; set; }
        public string VotoTrivial { get; set; }
        public string Estado { get; set; }
        public bool CambiaEstado { get; set; }
        /// <summary>Si hay que escribir la decisión (estado, quién, cuándo, criterio) en la propuesta.</summary>
        public bool Decide { get; set; }
        public string DecididaPor { get; set; }
        public string MotivoDecision { get; set; }
        public bool Seguridad { get; set; }
        /// <summary>La redacción nueva (corrección de gestión); null = la que ya tiene.</summary>
        public CriterioPropuestoAsesorDTO Redaccion { get; set; }
        public AccionCriterioAsesor AccionCriterio { get; set; }
        public string CriterioClave { get; set; }
        public string DatosCriterio { get; set; }
        public List<LineaPlanAsesor> Lineas { get; set; } = new List<LineaPlanAsesor>();
        /// <summary>El rastro en Modificaciones (las acciones de gestión); null sin rastro.</summary>
        public string RastroAnterior { get; set; }
        public string RastroNuevo { get; set; }
        public string UsuarioRastro { get; set; }
    }

    public class ResultadoDecisionAsesor
    {
        public PlanDecisionAsesor Plan { get; set; }
        public int TotalAntes { get; set; }
        public int TotalDespues { get; set; }
    }

    /// <summary>Una propuesta que puede votar alguien (lo justo para ordenarlas).</summary>
    public class CandidataValidacionAsesor
    {
        public int Propuesta { get; set; }
        public DateTime Fecha { get; set; }
        public bool Seguridad { get; set; }
        public int Autores { get; set; }
        public int Si { get; set; }
        public int No { get; set; }
        public bool VistaHoy { get; set; }
        /// <summary>Para las de control: quién la decidió.</summary>
        public string DecididaPor { get; set; }
    }

    /// <summary>Lo necesario para enseñar o redactar una propuesta: ella, su mensaje y sus aportaciones.</summary>
    public class PropuestaConMensajeAsesor
    {
        public PropuestaLeidaAsesor Propuesta { get; set; }
        public MensajeJuegoAsesor Mensaje { get; set; }
        public List<AportacionAsesor> Aportaciones { get; set; } = new List<AportacionAsesor>();
    }

    public class CriterioJuegoLeidoAsesor
    {
        public string Clave { get; set; }
        public string Datos { get; set; }
        public bool Activo { get; set; }
        public bool TieneVector { get; set; }
    }

    /// <summary>Lo que hace falta para decidir si toca trivial.</summary>
    public class SituacionTrivialAsesor
    {
        public int MensajesHoy { get; set; }
        public int TrivialHoy { get; set; }
        public int TrivialTotal { get; set; }
        /// <summary>Saltadas (o pendientes) seguidas desde la última votada, de la más reciente hacia atrás.</summary>
        public int SaltadasSeguidas { get; set; }
    }

    public class VotanteLeidoAsesor
    {
        public string Usuario { get; set; }
        public int Votos { get; set; }
        public int Contestadas { get; set; }
        public int Aciertos { get; set; }
    }

    public class ResumenBdGestionAsesor
    {
        public int PreguntasHoy { get; set; }
        public int PreguntasSemana { get; set; }
        public int Valoraciones { get; set; }
        public int Participantes { get; set; }
        public int EnVotacion { get; set; }
        public int SinRedactar { get; set; }
        public int Seguridad { get; set; }
        public int AceptadasSolasSemana { get; set; }
        public int RechazadasSemana { get; set; }
        public int CriteriosDelJuego { get; set; }
        public int VotosSemana { get; set; }
        public decimal GastoHoy { get; set; }
        public decimal GastoMes { get; set; }
    }
}
