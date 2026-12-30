using System;
using System.Collections.Generic;

namespace NestoAPI.Infraestructure.Buscador.Asesor
{
    /// <summary>Faltan las tablas del juego (Scripts/BuscadorAsesorJuego.sql sin lanzar): 503 BUSCADOR_ASESOR_JUEGO_SIN_TABLAS.</summary>
    public class AsesorJuegoSinTablasException : Exception
    {
        public const string CODIGO = "BUSCADOR_ASESOR_JUEGO_SIN_TABLAS";
        public const string MENSAJE = "El juego del asesor todavía no está preparado: faltan sus tablas en la base de datos.";

        public AsesorJuegoSinTablasException(Exception interna = null) : base(MENSAJE, interna)
        {
        }
    }

    /// <summary>Algo de la petición no vale (mensaje de usted para la pantalla): 400.</summary>
    public class AsesorPeticionInvalidaException : Exception
    {
        public AsesorPeticionInvalidaException(string motivo) : base(motivo)
        {
            Motivo = motivo;
        }

        /// <summary>El motivo DE USTED que escribe la regla (ReglaValoracionAsesor, ServicioJuegoAsesor) para el 400.</summary>
        public string Motivo { get; }
    }

    public class PuntosPreguntaAsesorDTO
    {
        public int Ganados { get; set; }
        public int Total { get; set; }
        /// <summary>Por qué esta pregunta no ha sumado el punto (null si lo ha sumado o si es por el tope del día o una continuación). Aditivo.</summary>
        public string Motivo { get; set; }
    }

    public class LineaPuntosAsesorDTO
    {
        public string Concepto { get; set; }
        public string Texto { get; set; }
        public int Puntos { get; set; }
    }

    public class PuntosValoracionAsesorDTO
    {
        /// <summary>Lo que gana ahora por ese mensaje (nunca negativo, aunque baje).</summary>
        public int Ganados { get; set; }
        /// <summary>Lo que tenía por ese mensaje antes de guardar.</summary>
        public int Antes { get; set; }
        /// <summary>Sus puntos de siempre, ya actualizados.</summary>
        public int Total { get; set; }
        /// <summary>Lo que tiene ahora por ese mensaje, por concepto.</summary>
        public List<LineaPuntosAsesorDTO> Desglose { get; set; } = new List<LineaPuntosAsesorDTO>();
    }

    public class RespuestaValoracionAsesorDTO
    {
        public int Mensaje { get; set; }
        /// <summary>Null sin las tablas del juego.</summary>
        public PuntosValoracionAsesorDTO Puntos { get; set; }
    }

    /// <summary>El reto: la pregunta de un compañero (sin decir de quién) con sus opciones barajadas.</summary>
    public class RetoAsesorDTO
    {
        public int Mensaje { get; set; }
        public string Pregunta { get; set; }
        public List<OpcionAsesorDTO> Opciones { get; set; } = new List<OpcionAsesorDTO>();
        public string Aviso { get; set; }
        /// <summary>Cuántos compañeros lo han valorado ya.</summary>
        public int ValoradoPor { get; set; }
        /// <summary>Lo que da juzgar todas las opciones más el extra del reto.</summary>
        public int PuntosPosibles { get; set; }
    }

    public class PeticionRetoAptoAsesorDTO
    {
        /// <summary>true = forzarlo, false = retirarlo, null = lo que diga la regla.</summary>
        public bool? Apto { get; set; }
    }

    public class ResultadoRetoAptoAsesorDTO
    {
        public int Mensaje { get; set; }
        public bool? Apto { get; set; }
        public bool AptoPorRegla { get; set; }
        /// <summary>Por qué la regla no lo da por apto (null si lo da).</summary>
        public string Motivo { get; set; }
    }

    public class ConceptoPuntosAsesorDTO
    {
        public string Concepto { get; set; }
        public string Texto { get; set; }
        public int Puntos { get; set; }
    }

    public class YoMarcadorAsesorDTO
    {
        public string Usuario { get; set; }
        public string Nombre { get; set; }
        public int Puntos { get; set; }
        public int PuntosSemana { get; set; }
        /// <summary>Null si no tiene puntos o es una cuenta de prueba.</summary>
        public int? Puesto { get; set; }
        public int? PuestoSemana { get; set; }
        /// <summary>Mensajes distintos en los que ha aportado algo.</summary>
        public int PreguntasAportadas { get; set; }
        /// <summary>Los puntos de hoy.</summary>
        public int Hoy { get; set; }
    }

    public class FilaMarcadorAsesorDTO
    {
        public int Puesto { get; set; }
        public string Usuario { get; set; }
        public string Nombre { get; set; }
        public int Puntos { get; set; }
        public bool EsYo { get; set; }
    }

    public class MarcadorAsesorDTO
    {
        public YoMarcadorAsesorDTO Yo { get; set; }
        public List<FilaMarcadorAsesorDTO> Semana { get; set; } = new List<FilaMarcadorAsesorDTO>();
        public List<FilaMarcadorAsesorDTO> Total { get; set; } = new List<FilaMarcadorAsesorDTO>();
        public List<ConceptoPuntosAsesorDTO> Conceptos { get; set; } = new List<ConceptoPuntosAsesorDTO>();
        /// <summary>El lunes de esta semana (la semana va de lunes a domingo).</summary>
        public DateTime DesdeSemana { get; set; }
    }

    public class CharlaResumenAsesorDTO
    {
        public Guid Charla { get; set; }
        /// <summary>La primera pregunta, 80 caracteres como mucho.</summary>
        public string Titulo { get; set; }
        /// <summary>La del último mensaje.</summary>
        public DateTime Fecha { get; set; }
        public int Mensajes { get; set; }
    }

    public class MensajeCharlaAsesorDTO
    {
        public int Mensaje { get; set; }
        public DateTime Fecha { get; set; }
        public string Pregunta { get; set; }
        public bool EsContinuacion { get; set; }
        public RespuestaPreguntarAsesorDTO Respuesta { get; set; }
        public ValoracionAsesorDTO MiValoracion { get; set; }
    }

    public class CharlaAsesorDTO
    {
        public Guid Charla { get; set; }
        public List<MensajeCharlaAsesorDTO> Mensajes { get; set; } = new List<MensajeCharlaAsesorDTO>();
    }

    public class PeticionPuntosAsesorDTO
    {
        public string Usuario { get; set; }
        /// <summary>«Criterio» o «Ajuste».</summary>
        public string Concepto { get; set; }
        /// <summary>Criterio: opcional (50). Ajuste: obligatorio y distinto de 0.</summary>
        public int? Puntos { get; set; }
        public int? Mensaje { get; set; }
        public string Motivo { get; set; }
        public bool Ensayo { get; set; } = true;
    }

    public class ResultadoPuntosAsesorDTO
    {
        public bool Ensayo { get; set; }
        public string Usuario { get; set; }
        public string Nombre { get; set; }
        public string Concepto { get; set; }
        public int Puntos { get; set; }
        public int? Mensaje { get; set; }
        public int TotalAntes { get; set; }
        public int TotalDespues { get; set; }
        public string Texto { get; set; }
    }

    // ---- Lo que se lee y se escribe (no sale tal cual) ----

    /// <summary>Un mensaje con lo que hace falta para el juego (dueño, opciones, si es reto).</summary>
    public class MensajeJuegoAsesor
    {
        public int Id { get; set; }
        public Guid Charla { get; set; }
        public string Usuario { get; set; }
        public string Cliente { get; set; }
        public DateTime Fecha { get; set; }
        public string Pregunta { get; set; }
        public bool EsContinuacion { get; set; }
        public string Respuesta { get; set; }
        public string Detalle { get; set; }
        /// <summary>Las versiones de los textos con los que se contestó (solo la leen las verificaciones).</summary>
        public string VersionesTextos { get; set; }
        /// <summary>Lo que ha decidido gestión (null = lo que diga la regla).</summary>
        public bool? AptoForzado { get; set; }
        public int Valoraciones { get; set; }
        /// <summary>Si ese usuario lo vio hoy como reto, cuándo (null si no).</summary>
        public DateTime? VistoHoy { get; set; }
    }

    /// <summary>Una fila del libro de puntos (dbo.BuscadorAsesorPuntos).</summary>
    public class LineaLibroAsesor
    {
        /// <summary>El usuario SIN dominio.</summary>
        public string Usuario { get; set; }
        /// <summary>Única por usuario: «M128|Juzgar|40123».</summary>
        public string Clave { get; set; }
        public string Concepto { get; set; }
        public int Puntos { get; set; }
        public int? Mensaje { get; set; }
    }

    /// <summary>La valoración de un usuario en un mensaje (para las coincidencias).</summary>
    public class ValoracionLeidaAsesor
    {
        public string Usuario { get; set; }
        public ValoracionAsesorDTO Valoracion { get; set; }
    }

    /// <summary>Lo que hay que escribir en el libro al guardar una valoración.</summary>
    public class PlanPuntosAsesor
    {
        /// <summary>El usuario (sin dominio) → sus líneas de ese mensaje en los conceptos que se recalculan.</summary>
        public Dictionary<string, List<LineaLibroAsesor>> PorUsuario { get; set; } = new Dictionary<string, List<LineaLibroAsesor>>(StringComparer.OrdinalIgnoreCase);
        /// <summary>El usuario (sin dominio) → los conceptos que se recalculan (lo que no esté en sus líneas se pone a 0).</summary>
        public Dictionary<string, IReadOnlyList<string>> Conceptos { get; set; } = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase);
    }

    public class ResultadoValoracionJuegoAsesor
    {
        public int Antes { get; set; }
        public int Total { get; set; }
        /// <summary>Lo que tiene ahora por ese mensaje (concepto, puntos), sin las de 0.</summary>
        public List<LineaLibroAsesor> Lineas { get; set; } = new List<LineaLibroAsesor>();
    }

    /// <summary>Los puntos de un usuario para el marcador.</summary>
    public class FilaPuntosUsuarioAsesor
    {
        public string Usuario { get; set; }
        public int Puntos { get; set; }
        public int PuntosSemana { get; set; }
        public int Hoy { get; set; }
        public int Aportadas { get; set; }
    }

    /// <summary>Una conversación leída entera (con las valoraciones de quien la pide).</summary>
    public class CharlaLeidaAsesor
    {
        public Guid Id { get; set; }
        public string Usuario { get; set; }
        public string Cliente { get; set; }
        public List<MensajeLeidoAsesor> Mensajes { get; set; } = new List<MensajeLeidoAsesor>();
        public Dictionary<int, ValoracionAsesorDTO> Valoraciones { get; set; } = new Dictionary<int, ValoracionAsesorDTO>();
    }

    public class MensajeLeidoAsesor
    {
        public int Id { get; set; }
        public DateTime Fecha { get; set; }
        public string Pregunta { get; set; }
        public bool EsContinuacion { get; set; }
        public string Respuesta { get; set; }
        public string Detalle { get; set; }
        public string Entendido { get; set; }
        public string Pasos { get; set; }
        public decimal Coste { get; set; }
        public string Modelo { get; set; }
        public string VersionesTextos { get; set; }
    }
}
