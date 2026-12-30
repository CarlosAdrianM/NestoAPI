using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace NestoAPI.Infraestructure.Buscador.Asesor
{
    /// <summary>Lo que se contesta a «¿Es correcta esta respuesta?».</summary>
    public static class VotosVerificacionAsesor
    {
        public const string SI = "Si";
        public const string NO = "No";
        public const string EN_PARTE = "EnParte";
        public const string NO_LO_SE = "NoLoSe";

        /// <summary>El voto tal cual se guarda (sin distinguir mayúsculas, tildes ni espacios); null si no es ninguno de los cuatro.</summary>
        public static string Normalizar(string voto)
        {
            switch (ReglaRetoAsesor.SinTildes((voto ?? string.Empty).Trim()).Replace(" ", string.Empty).ToUpperInvariant())
            {
                case "SI":
                    return SI;
                case "NO":
                    return NO;
                case "ENPARTE":
                    return EN_PARTE;
                case "NOLOSE":
                case "NOSE":
                    return NO_LO_SE;
                default:
                    return null;
            }
        }

        /// <summary>«No» y «En parte» dicen que la respuesta no está bien: hay que explicar por qué.</summary>
        public static bool ExigeMotivo(string voto) => voto == NO || voto == EN_PARTE;

        /// <summary>El voto con los nombres de <see cref="ReglaVotacionCriterio"/>: «En parte» pesa como un «No».</summary>
        internal static string ComoCriterio(string voto) => voto == SI ? VotosAsesor.SI : ExigeMotivo(voto) ? VotosAsesor.NO : VotosAsesor.NO_SE;
    }

    public static class EstadosVerificacionAsesor
    {
        public const string SIN_VERIFICAR = "SinVerificar";
        /// <summary>Lo dicen los compañeros: no es una certeza (esa solo la da la directora técnica).</summary>
        public const string VERIFICADA_POR_COMPANEROS = "VerificadaPorCompaneros";
        public const string CONFIRMADA = "Confirmada";
        public const string EN_REVISION = "EnRevision";
        public const string INCORRECTA = "Incorrecta";

        public static readonly IReadOnlyList<string> TODOS = new[] { SIN_VERIFICAR, VERIFICADA_POR_COMPANEROS, CONFIRMADA, EN_REVISION, INCORRECTA };

        public static string Normalizar(string estado) => TODOS.FirstOrDefault(t => string.Equals(t, (estado ?? string.Empty).Trim(), StringComparison.OrdinalIgnoreCase));

        /// <summary>La ha cerrado la directora técnica: ya no admite ningún voto.</summary>
        public static bool EsDefinitivo(string estado) => estado == CONFIRMADA || estado == INCORRECTA;
    }

    public class DecisionVerificacionAsesor
    {
        public string Estado { get; set; }
        /// <summary>«DirectoraTecnica:usuario», «Votos» o null si sigue sin verificar.</summary>
        public string DecididaPor { get; set; }
        public int Si { get; set; }
        /// <summary>«No» + «En parte».</summary>
        public int No { get; set; }
    }

    /// <summary>
    /// LA REGLA de verificar las respuestas a las dudas (pura; Carlos 30/12/26). Todas las cifras están aquí.
    ///   - Un solo voto nunca da nada por bueno. El de la directora técnica decide en el acto: «Sí» = Confirmada; «No» o «En parte» = Incorrecta.
    ///   - Sin ella: VerificadaPorCompaneros con <see cref="VOTOS_SI"/> «Sí» de personas distintas y ventaja de 2; EnRevision con 2 votos en contra
    ///     o al llegar a <see cref="MAXIMO_VOTOS"/> sin ponerse de acuerdo.
    ///   - Fuera de SinVerificar ya no se pregunta a los compañeros.
    /// Quién cuenta (fiabilidad, cuentas de prueba), la ventaja y el mínimo de «No» son los de <see cref="ReglaVotacionCriterio"/>, que es quien
    /// cuenta los votos: aquí solo se traduce el resultado.
    /// </summary>
    public static class ReglaVerificacionDuda
    {
        public const string CLAVE_ENCENDIDO = "Buscador.Asesor.Verificaciones";
        public const string TITULO = "¿Es correcta esta respuesta?";
        public const int VOTOS_SI = 3;
        public const int VENTAJA = ReglaVotacionCriterio.VENTAJA;
        public const int VOTOS_EN_CONTRA = ReglaVotacionCriterio.MINIMO_NO;
        /// <summary>El tope duro de votos que cuentan.</summary>
        public const int MAXIMO_VOTOS = 5;
        public const int MINIMO_MOTIVO = ReglaPuntosAsesor.MINIMO_MOTIVO;
        public const int LARGO_MOTIVO = 500;

        public const int PUNTOS_VERIFICAR = ReglaPuntosAsesor.PUNTOS_JUZGAR;
        public const int PUNTOS_NO_LO_SE = 2;
        /// <summary>«No lo sé» que puntúan al día: los demás se guardan igual, sin puntos.</summary>
        public const int TOPE_NO_LO_SE_DIA = 3;
        public const int PUNTOS_ACIERTO = ReglaPuntosAsesor.PUNTOS_ACIERTO;

        /// <summary>Mezclada con los retos: una de cada estas cartas es una duda por verificar.</summary>
        public const int UNA_DE_CADA = 3;

        public const string MENSAJE_VOTO = "Conteste «Si», «No», «EnParte» o «NoLoSe».";
        public static readonly string MENSAJE_MOTIVO = $"Explique en una línea qué no es correcto ({MINIMO_MOTIVO} caracteres como mínimo).";
        public static readonly string MENSAJE_MOTIVO_LARGO = $"El motivo tiene más de {LARGO_MOTIVO} caracteres.";
        public const string MENSAJE_NO_ENCONTRADA = "No se encuentra esa respuesta entre las que se pueden verificar.";
        public const string MENSAJE_YA_VOTADA = "Ya ha contestado sobre esta respuesta.";
        public const string MENSAJE_CERRADA = "Esta respuesta ya no necesita más votos.";
        public const string MENSAJE_APAGADAS = "Ahora mismo no se están verificando respuestas.";

        // ------------------------------------------------------------------------------------------------ Qué se juega

        /// <summary>
        /// ¿Se puede preguntar por ESTA respuesta? Una duda contestada, con la privacidad de los retos, sin cortar por programa (embarazo,
        /// medicación, fuera de tema), ni continuación, ni de un cliente de la tienda, ni retirada. También las de Sabe «no»: que conteste que
        /// no consta cuando sí consta es justo lo que se quiere saber. Null si se puede; si no, el motivo.
        /// </summary>
        public static string MotivoNoVerificable(MensajeJuegoAsesor m)
        {
            if (m == null)
            {
                return ReglaRetoAsesor.MOTIVO_TIPO;
            }
            if (m.EsContinuacion)
            {
                return ReglaRetoAsesor.MOTIVO_CONTINUACION;
            }
            if (!string.IsNullOrWhiteSpace(m.Cliente))
            {
                return ReglaRetoAsesor.MOTIVO_TIENDA;
            }
            if (m.AptoForzado == false)
            {
                return ReglaRetoAsesor.MOTIVO_RETIRADO;
            }
            if (RespuestaGuardadaAsesor.Corte(m.Detalle) != null)
            {
                return ReglaRetoAsesor.MOTIVO_CORTE;
            }
            RespuestaPreguntarAsesorDTO r = RespuestaGuardadaAsesor.Leer(m.Respuesta);
            return r.Tipo != TiposPreguntaAsesor.DUDA || string.IsNullOrWhiteSpace(r.Respuesta) ? ReglaRetoAsesor.MOTIVO_TIPO : ReglaRetoAsesor.MotivoNoApta(m.Pregunta);
        }

        /// <summary>De seguridad (embarazo, lactancia, medicación o enfermedad en la pregunta o en la respuesta): solo para la directora técnica.</summary>
        public static bool EsSeguridad(MensajeJuegoAsesor m, string medicacion) =>
            ReglaCriterioJuego.EsSeguridad(null, new CriterioPropuestoAsesorDTO { Texto = RespuestaGuardadaAsesor.Leer(m?.Respuesta).Respuesta }, m?.Pregunta, medicacion);

        /// <summary>
        /// ¿Se contestó con los textos de ahora? Se comparan los que redactan una duda (DUDA, DUDA_REPASO y JUEZ): no tiene sentido verificar lo
        /// que hoy se contestaría de otra manera. Un cambio de criterios NO se detecta (límite conocido: el mensaje no guarda su versión).
        /// </summary>
        public static bool ConLosTextosDeAhora(string guardadas, string actuales)
        {
            Dictionary<string, string> a = Versiones(guardadas);
            Dictionary<string, string> b = Versiones(actuales);
            return new[] { TextosAsesor.DUDA, TextosAsesor.DUDA_REPASO, TextosAsesor.JUEZ }
                .All(t => a.TryGetValue(t, out string x) && b.TryGetValue(t, out string y) && x == y);
        }

        private static Dictionary<string, string> Versiones(string s)
        {
            Dictionary<string, string> r = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (string[] p in (s ?? string.Empty).Split(';').Select(x => x.Split(':')).Where(x => x.Length == 2))
            {
                r[p[0].Trim()] = p[1].Trim();
            }
            return r;
        }

        /// <summary>
        /// La que toca, entre las que ese usuario no ha contestado: nunca una suya; las de seguridad y las que están en revisión, solo la
        /// directora técnica (que las tiene las primeras). Luego la que está más cerca de decidirse y, a igualdad, la más antigua: mientras no
        /// la conteste sale la misma. Null si no hay.
        /// </summary>
        public static CandidataVerificacionAsesor Elegir(IEnumerable<CandidataVerificacionAsesor> candidatas, string usuario, bool esDirectora, int? salvo, string versiones,
            string medicacion) =>
            (candidatas ?? Enumerable.Empty<CandidataVerificacionAsesor>())
                .Where(c => c.Mensaje.Id != salvo && !ReglaPuntosAsesor.MismaPersona(c.Mensaje.Usuario, usuario) && MotivoNoVerificable(c.Mensaje) == null
                    && ConLosTextosDeAhora(c.VersionesTextos, versiones)
                    && (esDirectora || ((c.Estado ?? EstadosVerificacionAsesor.SIN_VERIFICAR) == EstadosVerificacionAsesor.SIN_VERIFICAR && !EsSeguridad(c.Mensaje, medicacion))))
                .OrderByDescending(c => c.Estado == EstadosVerificacionAsesor.EN_REVISION)
                .ThenByDescending(c => esDirectora && EsSeguridad(c.Mensaje, medicacion))
                .ThenByDescending(c => c.Votos)
                .ThenBy(c => c.Mensaje.Id)
                .FirstOrDefault();

        /// <summary>Mezclada con los retos, ¿la carta siguiente es una duda? Una de cada <see cref="UNA_DE_CADA"/> de las de hoy.</summary>
        public static bool LeTocaEntreLosRetos(int retosVistosHoy, int verificacionesHoy) => (retosVistosHoy + verificacionesHoy) % UNA_DE_CADA == UNA_DE_CADA - 1;

        // ------------------------------------------------------------------------------------------------ Votar

        /// <summary>La votación de los criterios con lo que aquí cambia: tres «Sí» y quién decide.</summary>
        private static ParametrosVotacionAsesor Votacion(ParametrosVotacionAsesor p, IEnumerable<string> directoras) => new ParametrosVotacionAsesor
        {
            DirectoraTecnica = new HashSet<string>(directoras ?? Enumerable.Empty<string>(), StringComparer.OrdinalIgnoreCase),
            VotosParaAceptar = VOTOS_SI,
            CuentasDePrueba = p?.CuentasDePrueba ?? new HashSet<string>(StringComparer.OrdinalIgnoreCase),
            SeguridadSoloDirectoraTecnica = true
        };

        /// <param name="directoras">Las de «Buscador.Asesor.Dudas.Decide» y la directora técnica del juego.</param>
        /// <param name="cuenta">Si cuenta el voto de ese usuario (<see cref="ReglaFiabilidadVotante"/>).</param>
        public static DecisionVerificacionAsesor Decidir(IEnumerable<VotoLeidoAsesor> votos, bool seguridad, ParametrosVotacionAsesor p, IEnumerable<string> directoras,
            Func<string, bool> cuenta = null)
        {
            DecisionVotacionAsesor d = ReglaVotacionCriterio.Decidir(0, (votos ?? Enumerable.Empty<VotoLeidoAsesor>())
                .Where(v => VotosVerificacionAsesor.Normalizar(v?.Voto) != null)
                .Select(v => new VotoLeidoAsesor
                {
                    Usuario = v.Usuario,
                    Voto = VotosVerificacionAsesor.ComoCriterio(VotosVerificacionAsesor.Normalizar(v.Voto)),
                    Fecha = v.Fecha,
                    FechaModificacion = v.FechaModificacion
                }), seguridad, Votacion(p, directoras), cuenta);
            bool deLaDirectora = d.DecididaPor != null && d.DecididaPor.StartsWith("DirectoraTecnica", StringComparison.Ordinal);
            string estado = deLaDirectora
                ? d.Estado == EstadosPropuestaAsesor.ACEPTADA ? EstadosVerificacionAsesor.CONFIRMADA : EstadosVerificacionAsesor.INCORRECTA
                : d.SoloDirectoraTecnica ? EstadosVerificacionAsesor.SIN_VERIFICAR
                : d.Estado == EstadosPropuestaAsesor.ACEPTADA ? EstadosVerificacionAsesor.VERIFICADA_POR_COMPANEROS
                : d.No >= VOTOS_EN_CONTRA || d.Si + d.No >= MAXIMO_VOTOS ? EstadosVerificacionAsesor.EN_REVISION
                : EstadosVerificacionAsesor.SIN_VERIFICAR;
            return new DecisionVerificacionAsesor
            {
                Estado = estado,
                DecididaPor = deLaDirectora ? d.DecididaPor : estado == EstadosVerificacionAsesor.SIN_VERIFICAR ? null : "Votos",
                Si = d.Si,
                No = d.No
            };
        }

        private static string Clave(int mensaje, string concepto) => "R" + mensaje.ToString(CultureInfo.InvariantCulture) + "|" + concepto;

        private static bool Acierta(string voto, string estado) =>
            estado == EstadosVerificacionAsesor.INCORRECTA ? VotosVerificacionAsesor.ExigeMotivo(voto)
            : (estado == EstadosVerificacionAsesor.CONFIRMADA || estado == EstadosVerificacionAsesor.VERIFICADA_POR_COMPANEROS) && voto == VotosVerificacionAsesor.SI;

        /// <summary>
        /// EL NÚCLEO de votar (puro): con lo leído y bloqueado, qué voto se guarda, a qué estado pasa y qué puntos se apuntan. Los puntos solo
        /// suman: un acierto ya dado no se quita aunque la directora técnica decida después otra cosa.
        /// </summary>
        public static PlanVerificacionAsesor Planificar(int mensaje, EstadoVerificacionAsesor e, VotoLeidoAsesor nuevo, bool seguridad, ParametrosVotacionAsesor p, IReadOnlyCollection<string> directoras)
        {
            string usuario = ReglaPuntosAsesor.UsuarioLibro(nuevo.Usuario);
            string voto = VotosVerificacionAsesor.Normalizar(nuevo.Voto);
            string antes = e?.Estado ?? EstadosVerificacionAsesor.SIN_VERIFICAR;
            List<VotoLeidoAsesor> votos = (e?.Votos ?? new List<VotoLeidoAsesor>()).ToList();
            if (votos.Any(v => ReglaPuntosAsesor.MismaPersona(v.Usuario, usuario)))
            {
                throw new AsesorConflictoException(AsesorConflictoException.VERIFICACION_YA_VOTADA, MENSAJE_YA_VOTADA);
            }
            bool esDirectora = directoras.Contains(usuario, StringComparer.OrdinalIgnoreCase);
            if (EstadosVerificacionAsesor.EsDefinitivo(antes) || (!esDirectora && antes != EstadosVerificacionAsesor.SIN_VERIFICAR))
            {
                throw new AsesorConflictoException(AsesorConflictoException.VERIFICACION_CERRADA, MENSAJE_CERRADA);
            }
            votos.Add(new VotoLeidoAsesor { Usuario = usuario, Voto = voto, Motivo = nuevo.Motivo, Fecha = nuevo.Fecha, FechaModificacion = nuevo.Fecha });
            DecisionVerificacionAsesor d = Decidir(votos, seguridad, p, directoras,
                u => ReglaFiabilidadVotante.Cuenta(e?.Control != null && e.Control.TryGetValue(u, out ControlVotanteAsesor c) ? c : null, p));
            // Un «No lo sé» de la directora técnica no saca nada de la revisión ni deshace lo que ya habían verificado los compañeros
            string estado = voto == VotosVerificacionAsesor.NO_LO_SE ? antes : d.Estado;
            PlanVerificacionAsesor plan = new PlanVerificacionAsesor
            {
                Usuario = usuario,
                Voto = voto,
                Motivo = nuevo.Motivo,
                Estado = estado,
                CambiaEstado = estado != antes,
                DecididaPor = estado != antes ? d.DecididaPor : null,
                MotivoDecision = estado != antes && esDirectora ? nuevo.Motivo : null
            };
            bool noLoSe = voto == VotosVerificacionAsesor.NO_LO_SE;
            if (!noLoSe || (e?.NoLoSeHoy ?? 0) < TOPE_NO_LO_SE_DIA)
            {
                string concepto = noLoSe ? ConceptosPuntosAsesor.VERIFICAR_NO_LO_SE : ConceptosPuntosAsesor.VERIFICAR;
                plan.Lineas.Add(new LineaPlanAsesor { Usuario = usuario, Concepto = concepto, Clave = Clave(mensaje, concepto), Puntos = noLoSe ? PUNTOS_NO_LO_SE : PUNTOS_VERIFICAR });
            }
            if (plan.CambiaEstado)
            {
                plan.Lineas.AddRange(votos
                    .Where(v => !directoras.Contains(ReglaPuntosAsesor.UsuarioLibro(v.Usuario), StringComparer.OrdinalIgnoreCase)
                        && Acierta(VotosVerificacionAsesor.Normalizar(v.Voto), estado))
                    .Select(v => new LineaPlanAsesor
                    {
                        Usuario = ReglaPuntosAsesor.UsuarioLibro(v.Usuario),
                        Concepto = ConceptosPuntosAsesor.VERIFICAR_ACIERTO,
                        Clave = Clave(mensaje, ConceptosPuntosAsesor.VERIFICAR_ACIERTO),
                        Puntos = PUNTOS_ACIERTO
                    }));
            }
            return plan;
        }

        /// <summary>Lo que se le dice a quien acaba de contestar.</summary>
        public static string Texto(PlanVerificacionAsesor plan)
        {
            if (plan.Voto == VotosVerificacionAsesor.NO_LO_SE)
            {
                return "Gracias. No se lo volveremos a preguntar.";
            }
            switch (plan.Estado)
            {
                case EstadosVerificacionAsesor.CONFIRMADA:
                    return "Gracias. La respuesta queda confirmada.";
                case EstadosVerificacionAsesor.INCORRECTA:
                    return "Gracias. La respuesta queda marcada como incorrecta.";
                case EstadosVerificacionAsesor.VERIFICADA_POR_COMPANEROS:
                    return "Gracias. Con su voto, la respuesta queda verificada por los compañeros.";
                case EstadosVerificacionAsesor.EN_REVISION:
                    return "Gracias. La respuesta pasa a revisión.";
                default:
                    return "Gracias. Tienen que verla más compañeros antes de darla por buena.";
            }
        }

        /// <summary>El % de correctas entre las cerradas (verificadas o confirmadas frente a incorrectas); null si no hay ninguna cerrada.</summary>
        public static decimal? PorcentajeCorrectas(int verificadas, int confirmadas, int incorrectas)
        {
            int cerradas = verificadas + confirmadas + incorrectas;
            return cerradas == 0 ? (decimal?)null : Math.Round(100m * (verificadas + confirmadas) / cerradas, 1, MidpointRounding.AwayFromZero);
        }
    }

    // ---------------------------------------------------------------------------------------------------- Modelo

    /// <summary>Falta Scripts/BuscadorAsesorVerificaciones.sql: solo estos endpoints contestan 503; lo demás sigue igual.</summary>
    public class AsesorVerificacionesSinTablasException : Exception
    {
        public const string CODIGO = "BUSCADOR_ASESOR_VERIFICACIONES_SIN_TABLAS";
        public const string MENSAJE = "Verificar las respuestas del asesor todavía no está preparado. Avise a Informática.";

        public AsesorVerificacionesSinTablasException(Exception interna = null) : base(MENSAJE, interna)
        {
        }
    }

    public class CandidataVerificacionAsesor
    {
        public MensajeJuegoAsesor Mensaje { get; set; }
        public string VersionesTextos { get; set; }
        /// <summary>Null = nadie ha votado todavía.</summary>
        public string Estado { get; set; }
        /// <summary>Los votos que no son «No lo sé».</summary>
        public int Votos { get; set; }
    }

    /// <summary>Lo que se lee, bloqueado, antes de guardar un voto.</summary>
    public class EstadoVerificacionAsesor
    {
        public string Estado { get; set; }
        public List<VotoLeidoAsesor> Votos { get; set; } = new List<VotoLeidoAsesor>();
        public Dictionary<string, ControlVotanteAsesor> Control { get; set; } = new Dictionary<string, ControlVotanteAsesor>(StringComparer.OrdinalIgnoreCase);
        /// <summary>Los «No lo sé» de hoy de quien vota que ya han puntuado.</summary>
        public int NoLoSeHoy { get; set; }
    }

    public class PlanVerificacionAsesor
    {
        public string Usuario { get; set; }
        public string Voto { get; set; }
        public string Motivo { get; set; }
        public string Estado { get; set; }
        public bool CambiaEstado { get; set; }
        public string DecididaPor { get; set; }
        public string MotivoDecision { get; set; }
        public List<LineaPlanAsesor> Lineas { get; set; } = new List<LineaPlanAsesor>();
    }

    public class ResultadoVerificacionAsesor
    {
        public PlanVerificacionAsesor Plan { get; set; }
        public int TotalAntes { get; set; }
        public int TotalDespues { get; set; }
    }

    public class VerificacionLeidaAsesor
    {
        public MensajeJuegoAsesor Mensaje { get; set; }
        public string Estado { get; set; }
        public bool Seguridad { get; set; }
        public string DecididaPor { get; set; }
        public DateTime? FechaEstado { get; set; }
        public List<VotoLeidoAsesor> Votos { get; set; } = new List<VotoLeidoAsesor>();
    }

    // ---------------------------------------------------------------------------------------------------- Lo que sale

    /// <summary>La carta: la pregunta y lo que contestó el asesor. Nunca dice quién preguntó ni lo que han votado los demás.</summary>
    public class CartaVerificacionAsesorDTO
    {
        public int Mensaje { get; set; }
        public string Titulo { get; set; } = ReglaVerificacionDuda.TITULO;
        public string Pregunta { get; set; }
        public string Respuesta { get; set; }
        /// <summary>«si», «parte» o «no»: si el asesor dijo que lo sabía.</summary>
        public string Sabe { get; set; }
        public List<NombradoAsesorDTO> Nombrados { get; set; } = new List<NombradoAsesorDTO>();
        public int MinimoMotivo { get; set; } = ReglaVerificacionDuda.MINIMO_MOTIVO;
        public int PuntosPosibles { get; set; }
        /// <summary>Quien la ve es la directora técnica: su voto decide.</summary>
        public bool Decide { get; set; }
    }

    public class PeticionVerificacionAsesorDTO
    {
        /// <summary>Si, No, EnParte o NoLoSe.</summary>
        public string Voto { get; set; }
        /// <summary>Obligatorio con No y EnParte.</summary>
        public string Motivo { get; set; }
    }

    public class RespuestaVerificacionAsesorDTO
    {
        public int Mensaje { get; set; }
        public string Estado { get; set; }
        public PuntosPreguntaAsesorDTO Puntos { get; set; }
        public string Texto { get; set; }
    }

    public class ResumenVerificacionesAsesorDTO
    {
        public bool Encendido { get; set; }
        public int Dudas { get; set; }
        public int SinVerificar { get; set; }
        /// <summary>De las SinVerificar, las de seguridad: solo las ve la directora técnica.</summary>
        public int SinVerificarSoloDirectora { get; set; }
        public int VerificadasPorCompaneros { get; set; }
        public int Confirmadas { get; set; }
        public int EnRevision { get; set; }
        public int Incorrectas { get; set; }
        /// <summary>(verificadas + confirmadas) / (verificadas + confirmadas + incorrectas), con un decimal; null si no hay ninguna cerrada.</summary>
        public decimal? PorcentajeCorrectas { get; set; }
    }

    public class VotoVerificacionAsesorDTO
    {
        public string Usuario { get; set; }
        public string Voto { get; set; }
        public string Motivo { get; set; }
        public DateTime Fecha { get; set; }
    }

    public class VerificacionAsesorDTO
    {
        public int Mensaje { get; set; }
        public string Pregunta { get; set; }
        public string Respuesta { get; set; }
        public string Sabe { get; set; }
        public DateTime FechaPregunta { get; set; }
        public string Estado { get; set; }
        public bool Seguridad { get; set; }
        /// <summary>«Votos» o «DirectoraTecnica:usuario»; null si sigue sin verificar.</summary>
        public string DecididaPor { get; set; }
        public DateTime? FechaEstado { get; set; }
        public List<VotoVerificacionAsesorDTO> Votos { get; set; } = new List<VotoVerificacionAsesorDTO>();
    }
}
