using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace NestoAPI.Infraestructure.Buscador.Asesor
{
    // Dudas técnicas para formadoras (Carlos 29/12/26; docs/claude/buscador.md): dos criterios que se contradicen (o uno que no se sabe si
    // vale) y las formadoras dicen cuál. No confundir con DudaAsesor.cs, que son las preguntas de tipo «duda» que se le hacen al asesor.

    public static class RespuestasDudaTecnica
    {
        public const string VALE_A = "ValeA";
        public const string VALE_B = "ValeB";
        public const string NINGUNA = "NingunaDeLasDos";
        public const string NO_ES_CONTRADICCION = "NoEsContradiccion";

        public static readonly IReadOnlyList<string> TODAS = new[] { VALE_A, VALE_B, NINGUNA, NO_ES_CONTRADICCION };

        public static string Normalizar(string r) => TODAS.FirstOrDefault(t => string.Equals(t, (r ?? string.Empty).Trim(), StringComparison.OrdinalIgnoreCase));

        public static bool ExigeExplicacion(string r) => r == NINGUNA || r == NO_ES_CONTRADICCION;
    }

    public static class EstadosDudaTecnica
    {
        public const string PENDIENTE = "Pendiente";
        public const string DECIDIDA = "Decidida";
        public const string EN_DESACUERDO = "EnDesacuerdo";

        public static readonly IReadOnlyList<string> TODOS = new[] { PENDIENTE, DECIDIDA, EN_DESACUERDO };

        public static string Normalizar(string e) => TODOS.FirstOrDefault(t => string.Equals(t, (e ?? string.Empty).Trim(), StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Quién contesta las dudas, quién decide y cuántos puntos (ParametrosUsuario «(defecto)»).</summary>
    public class ParametrosDudasAsesor
    {
        public const string CLAVE_FORMADORAS = "Buscador.Asesor.Dudas.Formadoras";
        public const string CLAVE_DECIDE = "Buscador.Asesor.Dudas.Decide";
        public const string CLAVE_PUNTOS_RESOLVER = "Buscador.Asesor.Dudas.PuntosResolver";
        public const string CLAVE_PUNTOS_CORRECCION = "Buscador.Asesor.Dudas.PuntosCorreccion";
        public const int PUNTOS_RESOLVER_POR_DEFECTO = 20;
        public const int PUNTOS_CORRECCION_POR_DEFECTO = 2;

        public HashSet<string> Formadoras { get; set; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> Decide { get; set; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        /// <summary>La de «Buscador.Asesor.Juego.DirectoraTecnica»: también es formadora y su respuesta también es la definitiva.</summary>
        public HashSet<string> DirectoraTecnica { get; set; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> CuentasDePrueba { get; set; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        public int PuntosResolver { get; set; } = PUNTOS_RESOLVER_POR_DEFECTO;
        /// <summary>En positivo: lo que se RESTA al autor del criterio que pierde.</summary>
        public int PuntosCorreccion { get; set; } = PUNTOS_CORRECCION_POR_DEFECTO;

        /// <summary>Sin formadoras, la función está apagada para todos (también para quien decide y para la directora técnica).</summary>
        public bool Encendido => Formadoras.Count > 0;

        public bool EsFormadora(string usuario) => Encendido && Todas().Contains(ReglaPuntosAsesor.UsuarioLibro(usuario), StringComparer.OrdinalIgnoreCase);

        /// <summary>Su respuesta es la definitiva.</summary>
        public bool EsDecisora(string usuario)
        {
            string u = ReglaPuntosAsesor.UsuarioLibro(usuario);
            return Encendido && (Decide.Contains(u) || DirectoraTecnica.Contains(u));
        }

        /// <summary>Todas las que contestan (nadie con la función apagada), sin repetir.</summary>
        public List<string> Todas() => Encendido
            ? Formadoras.Concat(Decide).Concat(DirectoraTecnica).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(u => u, StringComparer.OrdinalIgnoreCase).ToList()
            : new List<string>();

        public static ParametrosDudasAsesor Interpretar(Func<string, string> leer)
        {
            leer = leer ?? (_ => null);
            return new ParametrosDudasAsesor
            {
                Formadoras = ReglaParametrosVotacionAsesor.Lista(leer(CLAVE_FORMADORAS)),
                Decide = ReglaParametrosVotacionAsesor.Lista(leer(CLAVE_DECIDE)),
                DirectoraTecnica = ReglaParametrosVotacionAsesor.Lista(leer(ReglaParametrosVotacionAsesor.CLAVE_DIRECTORA_TECNICA)),
                CuentasDePrueba = ReglaParametrosVotacionAsesor.Lista(leer(ReglaMarcadorAsesor.CLAVE_FUERA_DEL_MARCADOR)),
                PuntosResolver = ReglaParametrosVotacionAsesor.Entero(leer(CLAVE_PUNTOS_RESOLVER), PUNTOS_RESOLVER_POR_DEFECTO, 0, 1000),
                PuntosCorreccion = ReglaParametrosVotacionAsesor.Entero(leer(CLAVE_PUNTOS_CORRECCION), PUNTOS_CORRECCION_POR_DEFECTO, 0, 1000)
            };
        }
    }

    /// <summary>Falta Scripts/BuscadorAsesorDudas.sql: las dudas técnicas contestan 503; lo demás sigue igual.</summary>
    public class AsesorDudasSinTablasException : Exception
    {
        public const string CODIGO = "BUSCADOR_ASESOR_DUDAS_SIN_TABLAS";
        public const string MENSAJE = "Las dudas técnicas del asesor todavía no están preparadas. Avise a Informática.";

        public AsesorDudasSinTablasException(Exception interna = null) : base(MENSAJE, interna)
        {
        }
    }

    // ---------------------------------------------------------------- Lo que entra y sale por la API

    public class PeticionCrearDudaTecnicaDTO
    {
        public string CriterioA { get; set; }
        /// <summary>Vacío si la duda es sobre un solo criterio.</summary>
        public string CriterioB { get; set; }
        public string Pregunta { get; set; }
    }

    public class ResultadoCrearDudaTecnicaDTO
    {
        public int Id { get; set; }
        /// <summary>A quién se le manda la campana.</summary>
        public List<string> Formadoras { get; set; } = new List<string>();
        public List<string> Avisos { get; set; } = new List<string>();
    }

    public class PeticionRespuestaDudaTecnicaDTO
    {
        /// <summary>ValeA, ValeB, NingunaDeLasDos o NoEsContradiccion.</summary>
        public string Respuesta { get; set; }
        /// <summary>Obligatoria con NingunaDeLasDos y NoEsContradiccion.</summary>
        public string Explicacion { get; set; }
    }

    public class ResultadoRespuestaDudaTecnicaDTO
    {
        public int Duda { get; set; }
        public string Estado { get; set; }
        /// <summary>Si lo que ha contestado es lo que vale ahora.</summary>
        public bool Aplicada { get; set; }
        public string Texto { get; set; }
        public PuntosPreguntaAsesorDTO Puntos { get; set; }
    }

    public class SoyFormadoraAsesorDTO
    {
        public bool EsFormadora { get; set; }
        /// <summary>Su respuesta es la decisión definitiva.</summary>
        public bool Decide { get; set; }
        public int Pendientes { get; set; }
    }

    /// <summary>Un criterio en texto legible y de dónde sale.</summary>
    public class CriterioDudaTecnicaDTO
    {
        public string Clave { get; set; }
        /// <summary>recomendar, evitar o preguntar.</summary>
        public string Sentido { get; set; }
        /// <summary>Qué recomienda, evita o pregunta.</summary>
        public string Que { get; set; }
        public string Porque { get; set; }
        public string Condiciones { get; set; }
        public string Seguridad { get; set; }
        public List<string> Necesidades { get; set; } = new List<string>();
        public List<string> Zonas { get; set; } = new List<string>();
        public string Marca { get; set; }
        public string Referencia { get; set; }
        /// <summary>Lo que dice la fuente, literal.</summary>
        public string Cita { get; set; }
        /// <summary>Protocolo, Curso, Persona o Juego.</summary>
        public string Origen { get; set; }
        /// <summary>«Vídeo 1957, minuto 3», «Curso o dosier d267», «Nuestro equipo: Carlos, 17/12/2026»…</summary>
        public string Fuente { get; set; }
        public List<string> Autores { get; set; } = new List<string>();
        public bool Activo { get; set; }
    }

    public class RespuestaDadaDudaTecnicaDTO
    {
        public string Usuario { get; set; }
        public string Respuesta { get; set; }
        public string Explicacion { get; set; }
        public DateTime Fecha { get; set; }
    }

    /// <summary>La carta «Duda técnica» de una formadora.</summary>
    public class CartaDudaTecnicaDTO
    {
        public int Id { get; set; }
        public string Pregunta { get; set; }
        public CriterioDudaTecnicaDTO CriterioA { get; set; }
        /// <summary>Null si la duda es sobre un solo criterio.</summary>
        public CriterioDudaTecnicaDTO CriterioB { get; set; }
        public string Estado { get; set; }
        public DateTime Fecha { get; set; }
        /// <summary>Su respuesta será la definitiva.</summary>
        public bool Decide { get; set; }
        /// <summary>Lo que han contestado las demás: solo a quien decide (a las otras no se les dice, para que contesten sin condicionarse).</summary>
        public List<RespuestaDadaDudaTecnicaDTO> Respuestas { get; set; } = new List<RespuestaDadaDudaTecnicaDTO>();
        public int PuntosPosibles { get; set; }
    }

    public class DudaTecnicaSupervisionDTO
    {
        public int Id { get; set; }
        public string Pregunta { get; set; }
        public CriterioDudaTecnicaDTO CriterioA { get; set; }
        public CriterioDudaTecnicaDTO CriterioB { get; set; }
        public string Estado { get; set; }
        public string Decision { get; set; }
        public string Explicacion { get; set; }
        public string DecididaPor { get; set; }
        /// <summary>La ha dado quien tiene la última palabra: ya no cambia.</summary>
        public bool EsFinal { get; set; }
        public DateTime? Decidida { get; set; }
        /// <summary>El criterio que ha nacido de una respuesta «No es una contradicción».</summary>
        public string CriterioNuevo { get; set; }
        public string UsuarioAlta { get; set; }
        public DateTime FechaAlta { get; set; }
        public List<RespuestaDadaDudaTecnicaDTO> Respuestas { get; set; } = new List<RespuestaDadaDudaTecnicaDTO>();
    }

    /// <summary>Un apunte del libro de puntos de quien pregunta (GET …/Puntos/Mios).</summary>
    public class ApuntePuntosAsesorDTO
    {
        public DateTime Fecha { get; set; }
        public string Concepto { get; set; }
        public string Texto { get; set; }
        public int Puntos { get; set; }
        /// <summary>Solo en los de las dudas técnicas (el motivo de los apuntes a mano es de Dirección y no se enseña).</summary>
        public string Motivo { get; set; }
    }

    // ---------------------------------------------------------------- Lo que se lee y lo que se escribe

    public class DudaTecnicaLeida
    {
        public int Id { get; set; }
        public string ClaveA { get; set; }
        public string ClaveB { get; set; }
        public string Pregunta { get; set; }
        public string Estado { get; set; } = EstadosDudaTecnica.PENDIENTE;
        public string Decision { get; set; }
        public string Explicacion { get; set; }
        public string DecididaPor { get; set; }
        public bool EsFinal { get; set; }
        public DateTime? Decidida { get; set; }
        /// <summary>Lo desactivó ESTA duda (y no estaba ya desactivado): solo eso se deshace.</summary>
        public bool DesactivadoA { get; set; }
        public bool DesactivadoB { get; set; }
        public string CriterioNuevo { get; set; }
        public string UsuarioAlta { get; set; }
        public DateTime FechaAlta { get; set; }
        public CriterioLeidoAsesor A { get; set; }
        public CriterioLeidoAsesor B { get; set; }
        public List<RespuestaDadaDudaTecnicaDTO> Respuestas { get; set; } = new List<RespuestaDadaDudaTecnicaDTO>();
    }

    public class DudaTecnicaNueva
    {
        public string ClaveA { get; set; }
        public string ClaveB { get; set; }
        public string Pregunta { get; set; }
        public string OrigenA { get; set; }
        public string FuenteA { get; set; }
        public string AutorA { get; set; }
        public string OrigenB { get; set; }
        public string FuenteB { get; set; }
        public string AutorB { get; set; }
        public string UsuarioAlta { get; set; }
    }

    public class LineaDudaTecnica
    {
        public string Usuario { get; set; }
        public string Clave { get; set; }
        public string Concepto { get; set; }
        public int Puntos { get; set; }
        public string Motivo { get; set; }
    }

    /// <summary>Lo que hay, leído con bloqueo dentro de la transacción.</summary>
    public class EstadoDudaTecnica
    {
        public DudaTecnicaLeida Duda { get; set; }
        /// <summary>El criterio D{id} si ya nació de una respuesta anterior; null si no.</summary>
        public CriterioLeidoAsesor Nuevo { get; set; }
        /// <summary>Los usuarios del libro de puntos: así se sabe que el «quien» de un criterio de persona es un usuario y no un nombre cualquiera.</summary>
        public HashSet<string> UsuariosConocidos { get; set; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        /// <summary>Las líneas del libro de ESTA duda.</summary>
        public List<LineaDudaTecnica> Lineas { get; set; } = new List<LineaDudaTecnica>();
        /// <summary>Los criterios que OTRA duda ya decidida da por malos: al deshacer esta no se reactivan.</summary>
        public HashSet<string> DescartadosPorOtra { get; set; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    }

    public class CambioCriterioDudaTecnica
    {
        public string Clave { get; set; }
        public bool Activo { get; set; }
        /// <summary>Solo el criterio nuevo D{id}: sus Datos (se crea si no existe).</summary>
        public string Datos { get; set; }
        public string RastroAnterior { get; set; }
        public string RastroNuevo { get; set; }
    }

    public class AvisoDudaTecnica
    {
        /// <summary>Sin dominio.</summary>
        public string Usuario { get; set; }
        public string Titulo { get; set; }
        public string Cuerpo { get; set; }
    }

    /// <summary>Lo que hay que escribir, todo en la misma transacción (los avisos, después de confirmar).</summary>
    public class PlanDudaTecnica
    {
        public string Usuario { get; set; }
        public string Respuesta { get; set; }
        public string Explicacion { get; set; }
        /// <summary>Cómo queda la duda (se escribe entera).</summary>
        public DudaTecnicaLeida Duda { get; set; }
        public List<CambioCriterioDudaTecnica> Criterios { get; set; } = new List<CambioCriterioDudaTecnica>();
        public List<LineaDudaTecnica> Lineas { get; set; } = new List<LineaDudaTecnica>();
        public List<AvisoDudaTecnica> Avisos { get; set; } = new List<AvisoDudaTecnica>();
        public bool Aplicada { get; set; }
        public int PuntosGanados { get; set; }
        public string Texto { get; set; }
    }

    public class ResultadoEscrituraDudaTecnica
    {
        public PlanDudaTecnica Plan { get; set; }
        public int Total { get; set; }
    }

    /// <summary>Los criterios en claro, para la carta, los motivos y el criterio nuevo (pura).</summary>
    public static class ReglaTextoCriterioDuda
    {
        public const string ORIGEN_PERSONA = "Persona";
        /// <summary>La marca de un criterio nacido de una duda técnica (Origen «Persona», clave D{duda}).</summary>
        public const string MARCA = "origen_duda";

        internal static JObject Datos(string datos)
        {
            try
            {
                return TextoPython.Leer(datos) as JObject ?? new JObject();
            }
            catch (JsonException)
            {
                return new JObject();
            }
        }

        private static string Texto(JObject d, string clave)
        {
            JToken t = TextoPython.Get(d, clave);
            string s = TextoPython.Verdad(t) ? TextoPython.Str(t).Trim() : null;
            return string.IsNullOrEmpty(s) ? null : s;
        }

        private static List<string> Lista(JObject d, string clave) =>
            TextoPython.Elementos(TextoPython.Get(d, clave)).Select(TextoPython.Str).Where(s => !string.IsNullOrWhiteSpace(s)).ToList();

        /// <summary>Nació de una duda técnica (o del juego): su «que» es una frase entera y una importación no lo toca.</summary>
        public static bool NacidoDeUnaDuda(string datos) => !string.IsNullOrEmpty(datos) && datos.Contains(MARCA) && TextoPython.Verdad(TextoPython.Get(Datos(datos), MARCA));

        /// <summary>Quién lo introdujo, si fue una persona (del juego o de nuestro equipo); vacío si sale de un vídeo o de un curso.</summary>
        public static List<string> Autores(CriterioLeidoAsesor c)
        {
            if (c == null || !(EsOrigen(c, ReglaCriterioJuego.ORIGEN) || EsOrigen(c, ORIGEN_PERSONA)))
            {
                return new List<string>();
            }
            return (Texto(Datos(c.Datos), "quien") ?? string.Empty).Split(',').Select(a => a.Trim()).Where(a => a.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }

        public static bool EsOrigen(CriterioLeidoAsesor c, string origen) => string.Equals(c?.Origen?.Trim(), origen, StringComparison.OrdinalIgnoreCase);

        public static string Fuente(CriterioLeidoAsesor c)
        {
            if (c == null)
            {
                return null;
            }
            JObject d = Datos(c.Datos);
            string quien = Texto(d, "quien");
            string fecha = DateTime.TryParseExact(Texto(d, "fecha"), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime f)
                ? ", " + f.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture) : string.Empty;
            if (NacidoDeUnaDuda(c.Datos))
            {
                return $"Respuesta de {quien} a la duda técnica {Texto(d, "duda")}{fecha}";
            }
            if (EsOrigen(c, ReglaCriterioJuego.ORIGEN))
            {
                return $"Afirmación de {quien ?? "un compañero"}, validada por los compañeros{fecha}";
            }
            if (EsOrigen(c, ORIGEN_PERSONA))
            {
                return $"Nuestro equipo: {quien ?? "sin nombre"}{fecha}";
            }
            string video = Texto(d, "video");
            if (video != null)
            {
                string minuto = Texto(d, "minuto");
                return "Vídeo " + video + (minuto == null ? string.Empty : ", minuto " + minuto);
            }
            string fuente = Texto(d, "fuente");
            return fuente != null ? "Curso o dosier " + fuente : c.Origen;
        }

        public static CriterioDudaTecnicaDTO Leer(CriterioLeidoAsesor c)
        {
            if (c == null)
            {
                return null;
            }
            JObject d = Datos(c.Datos);
            return new CriterioDudaTecnicaDTO
            {
                Clave = c.Clave,
                Sentido = Texto(d, "sentido") ?? ReglaCriterioJuego.RECOMENDAR,
                Que = Texto(d, "que"),
                Porque = Texto(d, "porque"),
                Condiciones = Texto(d, "condiciones"),
                Seguridad = Texto(d, "seguridad"),
                Necesidades = Lista(d, "necesidades"),
                Zonas = Lista(d, "zonas"),
                Marca = Texto(d, "marca"),
                Referencia = Texto(d, "referencia"),
                Cita = Texto(d, "cita"),
                Origen = c.Origen,
                Fuente = Fuente(c),
                Autores = Autores(c),
                Activo = c.Activo
            };
        }

        /// <summary>El criterio en una frase: «evitar exfoliación mecánica». Los del juego y los de una duda ya son una frase entera.</summary>
        public static string Frase(CriterioLeidoAsesor c)
        {
            if (c == null)
            {
                return string.Empty;
            }
            JObject d = Datos(c.Datos);
            string que = Texto(d, "que") ?? c.Clave;
            string sentido = Texto(d, "sentido");
            return EsOrigen(c, ReglaCriterioJuego.ORIGEN) || NacidoDeUnaDuda(c.Datos) || sentido == null ? que : sentido + " " + que;
        }

        /// <summary>Como mucho <paramref name="n"/> caracteres, cortado por palabra y con «…».</summary>
        public static string Extracto(string s, int n)
        {
            string t = string.Join(" ", (s ?? string.Empty).Split((char[])null, StringSplitOptions.RemoveEmptyEntries));
            if (t.Length <= n)
            {
                return t;
            }
            string corto = t.Substring(0, Math.Max(1, n - 1));
            int espacio = corto.LastIndexOf(' ');
            return (espacio > n / 2 ? corto.Substring(0, espacio) : corto).TrimEnd(' ', ',', '.', ';', ':') + "…";
        }

        public static string ClaveNuevo(int duda) => "D" + duda.ToString(CultureInfo.InvariantCulture);

        /// <summary>
        /// Los Datos del criterio que nace de «No es una contradicción», con la forma de uno de persona. La explicación va tal cual en «que»
        /// (sin que la redacte ningún modelo); la duda y las dos versiones, en «condiciones», para que el asesor sepa de qué habla. La pregunta
        /// va en «pregunta_duda»: «pregunta» la usa el asesor como «pregunta de nuestros cursos».
        /// </summary>
        public static JObject DatosNuevo(DudaTecnicaLeida duda, string formadora, string explicacion, DateTime ahora) => new JObject
        {
            ["quien"] = formadora,
            ["fecha"] = ahora.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            ["necesidades"] = Union(duda, "necesidades"),
            ["perfil"] = new JObject { ["piel"] = new JArray(), ["edad"] = null, ["fototipo"] = null, ["otros"] = new JArray() },
            ["zonas"] = Union(duda, "zonas"),
            ["sentido"] = ReglaCriterioJuego.RECOMENDAR,
            ["tipo"] = null,
            ["que"] = explicacion,
            ["referencia"] = null,
            ["marca"] = null,
            ["activos"] = new JArray(),
            ["formato"] = null,
            ["uso"] = null,
            ["porque"] = null,
            ["condiciones"] = "Aclara la duda «" + duda.Pregunta?.Trim() + "»" + (duda.B == null
                ? $" sobre «{Frase(duda.A)}»."
                : $": «{Frase(duda.A)}» y «{Frase(duda.B)}» no se contradicen."),
            ["seguridad"] = null,
            ["cita"] = null,
            ["confianza"] = "alta",
            ["ficha"] = null,
            ["referencia_estado"] = "sin",
            [MARCA] = true,
            ["duda"] = duda.Id,
            ["pregunta_duda"] = duda.Pregunta,
            ["criterios_duda"] = new JArray(new[] { duda.ClaveA, duda.ClaveB }.Where(k => !string.IsNullOrEmpty(k)))
        };

        private static JArray Union(DudaTecnicaLeida duda, string clave) => new JArray(new[] { duda.A, duda.B }.Where(c => c != null)
            .SelectMany(c => Lista(Datos(c.Datos), clave)).Distinct(StringComparer.OrdinalIgnoreCase));
    }

    /// <summary>
    /// LA REGLA (pura) de las dudas técnicas: qué pasa cuando una formadora contesta.
    /// <list type="bullet">
    /// <item>Pendiente: lo que conteste decide y se aplica. Si es quien decide (o la directora técnica), además es la definitiva.</item>
    /// <item>Decidida por otra formadora: si contesta igual, solo se registra; si contesta distinto, «EnDesacuerdo» sin tocar lo aplicado y
    /// aviso a quien decide. Si quien contesta es quien decide, manda y se aplica (deshaciendo lo anterior si es distinto).</item>
    /// <item>Decidida con la definitiva: solo se registra, y si es distinta se avisa a quien la dio.</item>
    /// </list>
    /// </summary>
    public static class ReglaDudaTecnica
    {
        public const int LARGO_EXPLICACION = 2000;
        public const int LARGO_PREGUNTA = 1000;
        public const int LARGO_MOTIVO = 500;
        public const string CODIGO_YA_CONTESTADA = "DUDA_YA_CONTESTADA";
        public const string CODIGO_YA_EXISTE = "DUDA_YA_EXISTE";
        public const string MENSAJE_RESPUESTA = "Elija una respuesta: ValeA, ValeB, NingunaDeLasDos o NoEsContradiccion.";
        public const string MENSAJE_EXPLICACION = "Escriba la explicación: con esta respuesta es obligatoria.";
        public const string MENSAJE_SIN_SEGUNDA = "Esta duda es sobre un solo criterio: no hay una segunda versión que elegir.";
        public const string MENSAJE_YA_CONTESTADA = "Usted ya ha contestado esta duda.";
        public const string MENSAJE_NO_ENCONTRADA = "No se encuentra esa duda.";
        public const string TITULO_NUEVA = "Hay una duda técnica del asesor que necesita su respuesta";
        public const string TITULO_DESACUERDO = "Dos formadoras no coinciden en una duda técnica del asesor";
        public const string TITULO_OTRA_RESPUESTA = "Otra formadora ha contestado algo distinto a una duda técnica";
        public const string TITULO_CORRECCION = "Una formadora ha revisado un criterio suyo del asesor";
        public const string TITULO_CORRECCION_DESHECHA = "Se le devuelven los puntos de un criterio suyo del asesor";
        public const string TITULO_DECISION_DESHECHA = "La decisión final de una duda técnica ha sido otra";
        public const string TEXTO_CONSULTE = "Consúltelo con la directora técnica y dé la decisión final";
        public const string TEXTO_APLICADA = "Gracias. Su respuesta ya se ha aplicado en el asesor.";
        public const string TEXTO_COINCIDE = "Gracias. Su respuesta coincide con la que ya se había aplicado.";
        public const string TEXTO_DESACUERDO = "Gracias. Otra formadora ha contestado algo distinto, así que falta la decisión final. Mientras tanto no se cambia nada.";
        public const string TEXTO_REGISTRADA = "Gracias. Su respuesta queda registrada. La decisión final ya estaba dada y no cambia.";

        public static string ClaveResolver(int duda) => "D" + duda.ToString(CultureInfo.InvariantCulture) + "|" + ConceptosPuntosAsesor.DUDA;
        public static string ClaveCorreccion(int duda, string criterio) =>
            "D" + duda.ToString(CultureInfo.InvariantCulture) + "|" + ConceptosPuntosAsesor.DUDA_CORRECCION + "|" + criterio;

        /// <summary>Si esa duda es para esa formadora ahora: no la ha contestado y su respuesta puede cambiar algo.</summary>
        public static bool LeToca(DudaTecnicaLeida d, string usuario, ParametrosDudasAsesor p)
        {
            if (d == null || p == null || !p.EsFormadora(usuario))
            {
                return false;
            }
            if (d.Estado == EstadosDudaTecnica.EN_DESACUERDO)
            {
                return p.EsDecisora(usuario);
            }
            return !d.EsFinal && !d.Respuestas.Any(r => ReglaPuntosAsesor.MismaPersona(r.Usuario, usuario));
        }

        public static string TextoRespuesta(string respuesta, bool dosCriterios)
        {
            switch (respuesta)
            {
                case RespuestasDudaTecnica.VALE_A:
                    return dosCriterios ? "Es correcta la primera" : "Es correcta";
                case RespuestasDudaTecnica.VALE_B:
                    return "Es correcta la segunda";
                case RespuestasDudaTecnica.NINGUNA:
                    return dosCriterios ? "Ninguna de las dos" : "No es correcta";
                default:
                    return dosCriterios ? "No es una contradicción" : "Depende del caso";
            }
        }

        public static PlanDudaTecnica Planificar(EstadoDudaTecnica e, string usuario, PeticionRespuestaDudaTecnicaDTO peticion, ParametrosDudasAsesor p, DateTime ahora)
        {
            DudaTecnicaLeida d = e?.Duda ?? throw new AsesorNoEncontradoException(MENSAJE_NO_ENCONTRADA);
            string quien = ReglaPuntosAsesor.UsuarioLibro(usuario);
            string respuesta = RespuestasDudaTecnica.Normalizar(peticion?.Respuesta) ?? throw new AsesorPeticionInvalidaException(MENSAJE_RESPUESTA);
            string explicacion = string.IsNullOrWhiteSpace(peticion.Explicacion) ? null : peticion.Explicacion.Trim();
            if (explicacion == null && RespuestasDudaTecnica.ExigeExplicacion(respuesta))
            {
                throw new AsesorPeticionInvalidaException(MENSAJE_EXPLICACION);
            }
            if (explicacion?.Length > LARGO_EXPLICACION)
            {
                throw new AsesorPeticionInvalidaException($"La explicación tiene más de {LARGO_EXPLICACION} caracteres.");
            }
            if (respuesta == RespuestasDudaTecnica.VALE_B && string.IsNullOrEmpty(d.ClaveB))
            {
                throw new AsesorPeticionInvalidaException(MENSAJE_SIN_SEGUNDA);
            }
            bool decisora = p.EsDecisora(quien);
            bool enDesacuerdo = d.Estado == EstadosDudaTecnica.EN_DESACUERDO;
            if (d.Respuestas.Any(r => ReglaPuntosAsesor.MismaPersona(r.Usuario, quien)) && !(decisora && enDesacuerdo))
            {
                throw new AsesorConflictoException(CODIGO_YA_CONTESTADA, MENSAJE_YA_CONTESTADA);
            }

            PlanDudaTecnica plan = new PlanDudaTecnica { Usuario = quien, Respuesta = respuesta, Explicacion = explicacion, Duda = Copia(d) };
            bool misma = d.Decision == respuesta;
            if (d.Estado == EstadosDudaTecnica.PENDIENTE)
            {
                Aplicar(plan, e, p, decisora, ahora);
                return plan;
            }
            if (d.EsFinal)
            {
                plan.Aplicada = misma;
                plan.Texto = misma ? TEXTO_COINCIDE : TEXTO_REGISTRADA;
                if (!misma)
                {
                    plan.Avisos.Add(new AvisoDudaTecnica
                    {
                        Usuario = d.DecididaPor,
                        Titulo = TITULO_OTRA_RESPUESTA,
                        Cuerpo = $"Duda: «{d.Pregunta}». Usted decidió: {Dicho(d, d.Decision, d.Explicacion)} {quien} ha contestado: {Dicho(d, respuesta, explicacion)} "
                            + "No se ha cambiado nada: sigue valiendo su decisión."
                    });
                }
                return plan;
            }
            if (decisora)
            {
                if (!misma)
                {
                    Aplicar(plan, e, p, true, ahora);
                    return plan;
                }
                Confirmar(plan, e, p, enDesacuerdo, ahora);
                return plan;
            }
            plan.Aplicada = misma;
            if (enDesacuerdo)
            {
                plan.Texto = TEXTO_DESACUERDO;
                return plan;
            }
            if (misma)
            {
                plan.Texto = TEXTO_COINCIDE;
                return plan;
            }
            plan.Duda.Estado = EstadosDudaTecnica.EN_DESACUERDO;
            plan.Texto = TEXTO_DESACUERDO;
            // Sin nadie en «Decide», la directora técnica; sin ella, quien creó la duda: que no se quede sin saberlo nadie
            IEnumerable<string> quienDecide = p.Decide.Count > 0 ? p.Decide : p.DirectoraTecnica.Count > 0 ? p.DirectoraTecnica : (IEnumerable<string>)new[] { d.UsuarioAlta };
            foreach (string u in quienDecide.Where(u => !string.IsNullOrWhiteSpace(u)))
            {
                plan.Avisos.Add(new AvisoDudaTecnica
                {
                    Usuario = u,
                    Titulo = TITULO_DESACUERDO,
                    Cuerpo = $"Duda: «{d.Pregunta}». {d.DecididaPor} ha contestado: {Dicho(d, d.Decision, d.Explicacion)} {quien} ha contestado: "
                        + $"{Dicho(d, respuesta, explicacion)} {TEXTO_CONSULTE} en el asesor, en la carta «Duda técnica»."
                });
            }
            return plan;
        }

        private static string Dicho(DudaTecnicaLeida d, string respuesta, string explicacion) =>
            $"«{TextoRespuesta(respuesta, d.B != null)}»" + (string.IsNullOrWhiteSpace(explicacion) ? "." : $" («{ReglaTextoCriterioDuda.Extracto(explicacion, 300)}»).");

        private static DudaTecnicaLeida Copia(DudaTecnicaLeida d) => new DudaTecnicaLeida
        {
            Id = d.Id,
            ClaveA = d.ClaveA,
            ClaveB = d.ClaveB,
            Pregunta = d.Pregunta,
            Estado = d.Estado,
            Decision = d.Decision,
            Explicacion = d.Explicacion,
            DecididaPor = d.DecididaPor,
            EsFinal = d.EsFinal,
            Decidida = d.Decidida,
            DesactivadoA = d.DesactivadoA,
            DesactivadoB = d.DesactivadoB,
            CriterioNuevo = d.CriterioNuevo,
            UsuarioAlta = d.UsuarioAlta,
            FechaAlta = d.FechaAlta,
            A = d.A,
            B = d.B,
            Respuestas = d.Respuestas
        };

        /// <summary>
        /// Quien decide coincide con lo aplicado: pasa a ser la definitiva sin mover criterios ni quitar puntos a quien acertó. Gana puntos solo
        /// si ha resuelto un desacuerdo. En «No es una contradicción» vale SU explicación (es el texto del criterio nuevo).
        /// </summary>
        private static void Confirmar(PlanDudaTecnica plan, EstadoDudaTecnica e, ParametrosDudasAsesor p, bool enDesacuerdo, DateTime ahora)
        {
            DudaTecnicaLeida d = plan.Duda;
            d.Estado = EstadosDudaTecnica.DECIDIDA;
            d.EsFinal = true;
            d.DecididaPor = plan.Usuario;
            d.Decidida = ahora;
            d.Explicacion = plan.Explicacion ?? d.Explicacion;
            plan.Aplicada = true;
            plan.Texto = enDesacuerdo ? TEXTO_APLICADA : TEXTO_COINCIDE;
            if (plan.Respuesta == RespuestasDudaTecnica.NO_ES_CONTRADICCION)
            {
                CriterioNuevo(plan, e, ahora);
            }
            if (enDesacuerdo)
            {
                plan.Lineas.Add(LineaResolver(plan, p));
                plan.PuntosGanados = p.PuntosResolver;
            }
        }

        private static LineaDudaTecnica LineaResolver(PlanDudaTecnica plan, ParametrosDudasAsesor p) => new LineaDudaTecnica
        {
            Usuario = plan.Usuario,
            Clave = ClaveResolver(plan.Duda.Id),
            Concepto = ConceptosPuntosAsesor.DUDA,
            Puntos = p.PuntosResolver,
            Motivo = ReglaTextoCriterioDuda.Extracto($"Ha resuelto la duda técnica {plan.Duda.Id}: «{plan.Duda.Pregunta}».", LARGO_MOTIVO)
        };

        /// <summary>
        /// Deja los criterios y el libro como manda esta respuesta, venga de donde venga: lo que esta duda desactivó y ya no pierde se
        /// reactiva, y los puntos de una decisión anterior que ya no vale se quedan a 0.
        /// </summary>
        private static void Aplicar(PlanDudaTecnica plan, EstadoDudaTecnica e, ParametrosDudasAsesor p, bool definitiva, DateTime ahora)
        {
            DudaTecnicaLeida d = plan.Duda;
            string r = plan.Respuesta;
            d.Estado = EstadosDudaTecnica.DECIDIDA;
            d.Decision = r;
            d.Explicacion = plan.Explicacion;
            d.DecididaPor = plan.Usuario;
            d.EsFinal = definitiva;
            d.Decidida = ahora;
            plan.Aplicada = true;
            plan.Texto = TEXTO_APLICADA;

            d.DesactivadoA = Mover(plan, e, d.A, d.DesactivadoA, r == RespuestasDudaTecnica.VALE_B || r == RespuestasDudaTecnica.NINGUNA);
            d.DesactivadoB = Mover(plan, e, d.B, d.DesactivadoB, r == RespuestasDudaTecnica.VALE_A || r == RespuestasDudaTecnica.NINGUNA);
            if (r == RespuestasDudaTecnica.NO_ES_CONTRADICCION)
            {
                CriterioNuevo(plan, e, ahora);
            }
            else if (e.Nuevo?.Activo == true)
            {
                plan.Criterios.Add(Cambio(plan, e.Nuevo, false));
            }

            plan.Lineas.Add(LineaResolver(plan, p));
            plan.PuntosGanados = p.PuntosResolver;
            if (d.DesactivadoA)
            {
                Corregir(plan, e, p, d.A, d.B);
            }
            if (d.DesactivadoB)
            {
                Corregir(plan, e, p, d.B, d.A);
            }
            Anular(plan, e);
        }

        /// <summary>Activa o desactiva si hace falta. Devuelve si queda desactivado POR ESTA duda.</summary>
        private static bool Mover(PlanDudaTecnica plan, EstadoDudaTecnica e, CriterioLeidoAsesor c, bool loDesactivoEsta, bool pierde)
        {
            if (c == null)
            {
                return false;
            }
            if (pierde)
            {
                if (c.Activo)
                {
                    plan.Criterios.Add(Cambio(plan, c, false));
                }
                return loDesactivoEsta || c.Activo;
            }
            if (loDesactivoEsta && !c.Activo && !e.DescartadosPorOtra.Contains(c.Clave))
            {
                plan.Criterios.Add(Cambio(plan, c, true));
            }
            return false;
        }

        private static CambioCriterioDudaTecnica Cambio(PlanDudaTecnica plan, CriterioLeidoAsesor c, bool activo) => new CambioCriterioDudaTecnica
        {
            Clave = c.Clave,
            Activo = activo,
            RastroAnterior = $"Criterio {c.Clave}: {(c.Activo ? "activo" : "desactivado")}",
            RastroNuevo = $"Criterio {c.Clave}: {(activo ? "activo" : "desactivado")}. Duda {plan.Duda.Id}: lo decide {plan.Usuario}"
        };

        private static void CriterioNuevo(PlanDudaTecnica plan, EstadoDudaTecnica e, DateTime ahora)
        {
            string clave = ReglaTextoCriterioDuda.ClaveNuevo(plan.Duda.Id);
            plan.Duda.CriterioNuevo = clave;
            plan.Criterios.Add(new CambioCriterioDudaTecnica
            {
                Clave = clave,
                Activo = true,
                Datos = ReglaTextoCriterioDuda.DatosNuevo(plan.Duda, plan.Usuario, plan.Explicacion, ahora).ToString(Formatting.None),
                RastroAnterior = e.Nuevo == null ? null : $"Criterio {clave}: {ReglaTextoCriterioDuda.Frase(e.Nuevo)}",
                RastroNuevo = $"Criterio {clave}: {plan.Explicacion}. Duda {plan.Duda.Id}: lo decide {plan.Usuario}"
            });
        }

        /// <summary>
        /// Los puntos que se restan a los autores del criterio que pierde. Del juego, sus autores son usuarios; de un criterio de persona, solo si
        /// «quien» es un usuario del libro de puntos. Nunca a la propia formadora ni a una cuenta de prueba; de un vídeo o un curso, a nadie.
        /// </summary>
        private static void Corregir(PlanDudaTecnica plan, EstadoDudaTecnica e, ParametrosDudasAsesor p, CriterioLeidoAsesor pierde, CriterioLeidoAsesor otro)
        {
            if (p.PuntosCorreccion <= 0)
            {
                return;
            }
            bool delJuego = ReglaTextoCriterioDuda.EsOrigen(pierde, ReglaCriterioJuego.ORIGEN);
            foreach (string autor in ReglaTextoCriterioDuda.Autores(pierde).Select(ReglaPuntosAsesor.UsuarioLibro).Distinct(StringComparer.OrdinalIgnoreCase)
                .Where(a => (delJuego || e.UsuariosConocidos.Contains(a)) && !ReglaPuntosAsesor.MismaPersona(a, plan.Usuario) && !p.CuentasDePrueba.Contains(a)))
            {
                LineaDudaTecnica linea = new LineaDudaTecnica
                {
                    Usuario = autor,
                    Clave = ClaveCorreccion(plan.Duda.Id, pierde.Clave),
                    Concepto = ConceptosPuntosAsesor.DUDA_CORRECCION,
                    Puntos = -p.PuntosCorreccion,
                    Motivo = MotivoCorreccion(plan, pierde, otro, p.PuntosCorreccion)
                };
                plan.Lineas.Add(linea);
                if (!e.Lineas.Any(l => MismaLinea(l, linea) && l.Puntos != 0))
                {
                    plan.Avisos.Add(new AvisoDudaTecnica { Usuario = autor, Titulo = TITULO_CORRECCION, Cuerpo = linea.Motivo });
                }
            }
        }

        /// <summary>Qué decía su criterio, qué ha contestado la formadora (con su explicación) y cuánto se resta; entero en 500 caracteres.</summary>
        internal static string MotivoCorreccion(PlanDudaTecnica plan, CriterioLeidoAsesor pierde, CriterioLeidoAsesor otro, int puntos)
        {
            string Componer(int n)
            {
                string Corto(string s) => ReglaTextoCriterioDuda.Extracto(s, n);
                string decision = plan.Respuesta == RespuestasDudaTecnica.NINGUNA || otro == null
                    ? " y ha decidido que no es correcto"
                    : $" y ha decidido que lo correcto es «{Corto(ReglaTextoCriterioDuda.Frase(otro))}»";
                string explicacion = string.IsNullOrWhiteSpace(plan.Explicacion) ? "." : $": «{Corto(plan.Explicacion)}».";
                return $"Una formadora ({plan.Usuario}) ha revisado su criterio «{Corto(ReglaTextoCriterioDuda.Frase(pierde))}»{decision}{explicacion}"
                    + $" Se le {(puntos == 1 ? "resta 1 punto" : $"restan {puntos} puntos")}.";
            }
            int largo = LARGO_MOTIVO;
            string motivo = Componer(largo);
            while (motivo.Length > LARGO_MOTIVO && largo > 40)
            {
                largo -= 10;
                motivo = Componer(largo);
            }
            return motivo;
        }

        private static bool MismaLinea(LineaDudaTecnica a, LineaDudaTecnica b) =>
            string.Equals(a.Clave, b.Clave, StringComparison.OrdinalIgnoreCase) && ReglaPuntosAsesor.MismaPersona(a.Usuario, b.Usuario);

        /// <summary>Los apuntes de una decisión anterior de esta duda que ya no salen de la de ahora: a 0, y se avisa.</summary>
        private static void Anular(PlanDudaTecnica plan, EstadoDudaTecnica e)
        {
            foreach (LineaDudaTecnica vieja in e.Lineas.Where(l => l.Puntos != 0 && !plan.Lineas.Any(n => MismaLinea(l, n))).ToList())
            {
                string motivo = ReglaTextoCriterioDuda.Extracto($"{plan.Usuario} ha dado la decisión final de la duda técnica {plan.Duda.Id} "
                    + $"(«{ReglaTextoCriterioDuda.Extracto(plan.Duda.Pregunta, 200)}») y es otra: este apunte ya no cuenta.", LARGO_MOTIVO);
                plan.Lineas.Add(new LineaDudaTecnica { Usuario = vieja.Usuario, Clave = vieja.Clave, Concepto = vieja.Concepto, Puntos = 0, Motivo = motivo });
                plan.Avisos.Add(new AvisoDudaTecnica
                {
                    Usuario = vieja.Usuario,
                    Titulo = vieja.Puntos < 0 ? TITULO_CORRECCION_DESHECHA : TITULO_DECISION_DESHECHA,
                    Cuerpo = motivo
                });
            }
        }
    }
}
