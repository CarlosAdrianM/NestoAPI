using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace NestoAPI.Infraestructure.Buscador.Asesor
{
    /// <summary>Los tipos de aportación (lo que alguien dijo al valorar) que pueden acabar en un criterio.</summary>
    public static class TiposAportacionAsesor
    {
        public const string ECHA_EN_FALTA = "EchaEnFalta";
        public const string NO_ENCAJA = "NoEncaja";
        public const string RECOMENDARIA = "Recomendaria";
        public const string FALTA_PREGUNTAR = "FaltaPreguntar";
        public const string DANO = "Dano";

        public static readonly IReadOnlyList<string> TODOS = new[] { DANO, ECHA_EN_FALTA, NO_ENCAJA, RECOMENDARIA, FALTA_PREGUNTAR };

        public static string Normalizar(string tipo) => TODOS.FirstOrDefault(t => string.Equals(t, (tipo ?? string.Empty).Trim(), StringComparison.OrdinalIgnoreCase));
    }

    public static class EstadosPropuestaAsesor
    {
        public const string SIN_REDACTAR = "SinRedactar";
        public const string EN_VOTACION = "EnVotacion";
        public const string ACEPTADA = "Aceptada";
        public const string RECHAZADA = "Rechazada";

        public static readonly IReadOnlyList<string> TODOS = new[] { SIN_REDACTAR, EN_VOTACION, ACEPTADA, RECHAZADA };

        public static bool EstaDecidida(string estado) => estado == ACEPTADA || estado == RECHAZADA;

        public static string Normalizar(string estado) => TODOS.FirstOrDefault(t => string.Equals(t, (estado ?? string.Empty).Trim(), StringComparison.OrdinalIgnoreCase));
    }

    public static class VotosAsesor
    {
        public const string SI = "Si";
        public const string NO = "No";
        public const string NO_SE = "NoSe";

        /// <summary>«Si», «No» o «NoSe» (sin distinguir mayúsculas, con o sin tilde ni espacio); null si no es ninguno.</summary>
        public static string Normalizar(string voto)
        {
            string v = (voto ?? string.Empty).Trim().Replace(" ", string.Empty).Replace("í", "i").Replace("Í", "I").ToUpperInvariant();
            switch (v)
            {
                case "SI":
                    return SI;
                case "NO":
                    return NO;
                case "NOSE":
                case "NOLOSE":
                    return NO_SE;
                default:
                    return null;
            }
        }
    }

    /// <summary>Una cosa concreta que alguien dijo al valorar un mensaje y que puede acabar en un criterio.</summary>
    public class AportacionAsesor
    {
        public string Clave { get; set; }
        public int Mensaje { get; set; }
        /// <summary>Sin dominio.</summary>
        public string Usuario { get; set; }
        public string Tipo { get; set; }
        public string Producto { get; set; }
        public string Texto { get; set; }
        public DateTime Fecha { get; set; }
        /// <summary>«Lo mismo» dentro del mensaje: tipo|producto.</summary>
        public string Grupo => ReglaAportacionesAsesor.Grupo(Tipo, Producto);
    }

    /// <summary>
    /// LA REGLA (pura) de qué aportaciones salen de una valoración y cómo se agrupan en propuestas. Hacen propuesta: «echa en falta» siempre;
    /// «no encaja» y «la recomendaría» solo con un motivo de verdad (el mismo listón que da los puntos del motivo); «falta preguntar» con
    /// texto; «puede hacer daño» siempre. «Orden» no (es solo informativa). Varias del mismo mensaje que dicen lo mismo (mismo tipo y
    /// producto; todas las «falta preguntar» juntas, todos los «daño» juntos) son UNA propuesta.
    /// </summary>
    public static class ReglaAportacionesAsesor
    {
        public const int LARGO_TEXTO = 2000;

        public static string Clave(int mensaje, string usuarioLibro, string tipo, string producto) =>
            "M" + mensaje.ToString(CultureInfo.InvariantCulture) + "|" + ReglaPuntosAsesor.UsuarioLibro(usuarioLibro) + "|" + tipo + "|"
            + (producto ?? string.Empty).Trim().ToUpperInvariant();

        public static string Grupo(string tipo, string producto) => tipo + "|" + (producto ?? string.Empty).Trim().ToUpperInvariant();

        private static string Recortar(string s)
        {
            string t = s?.Trim();
            return string.IsNullOrEmpty(t) ? null : t.Length > LARGO_TEXTO ? t.Substring(0, LARGO_TEXTO) : t;
        }

        /// <param name="opciones">Las referencias de las opciones del mensaje (las que dio el asesor).</param>
        public static List<AportacionAsesor> De(int mensaje, string usuario, ValoracionAsesorDTO v, IReadOnlyList<string> opciones, DateTime fecha)
        {
            List<AportacionAsesor> r = new List<AportacionAsesor>();
            string u = ReglaPuntosAsesor.UsuarioLibro(usuario);
            if (v == null || u.Length == 0)
            {
                return r;
            }
            void Anadir(string tipo, string producto, string texto)
            {
                string p = string.IsNullOrWhiteSpace(producto) ? null : producto.Trim();
                string clave = Clave(mensaje, u, tipo, p);
                if (r.Any(a => a.Clave == clave))
                {
                    return;
                }
                r.Add(new AportacionAsesor { Clave = clave, Mensaje = mensaje, Usuario = u, Tipo = tipo, Producto = p, Texto = Recortar(texto), Fecha = fecha });
            }

            if (v.Daño)
            {
                Anadir(TiposAportacionAsesor.DANO, null, v.Comentario);
            }
            HashSet<string> delMensaje = new HashSet<string>((opciones ?? new List<string>()).Select(o => (o ?? string.Empty).Trim()), StringComparer.OrdinalIgnoreCase);
            foreach (string falta in (v.ProductosEchaEnFalta ?? new List<string>()).Select(p => (p ?? string.Empty).Trim())
                .Where(p => p.Length > 0 && !delMensaje.Contains(p)).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                string motivo = v.MotivosEchaEnFalta?.FirstOrDefault(m => string.Equals((m.Key ?? string.Empty).Trim(), falta, StringComparison.OrdinalIgnoreCase)).Value;
                Anadir(TiposAportacionAsesor.ECHA_EN_FALTA, falta, motivo);
            }
            foreach (JuicioOpcionAsesorDTO j in ReglaPuntosAsesor.Juicios(v, opciones))
            {
                if (!ReglaPuntosAsesor.TieneTexto(j.Motivo, ReglaPuntosAsesor.MINIMO_MOTIVO))
                {
                    continue;
                }
                Anadir(j.Juicio == JuiciosAsesor.NO_ENCAJA ? TiposAportacionAsesor.NO_ENCAJA : TiposAportacionAsesor.RECOMENDARIA, j.Producto, j.Motivo);
            }
            if (ReglaPuntosAsesor.TieneTexto(v.FaltaPreguntar, ReglaPuntosAsesor.MINIMO_FALTA_PREGUNTAR))
            {
                Anadir(TiposAportacionAsesor.FALTA_PREGUNTAR, null, v.FaltaPreguntar);
            }
            return r;
        }

        /// <summary>
        /// Lo que hay que hacer con las aportaciones de un mensaje: las que aún no están enlazadas, a qué grupo van, y qué grupos necesitan
        /// una propuesta nueva (los que no tienen ya una).
        /// </summary>
        public static PlanAportacionesAsesor Plan(IEnumerable<AportacionAsesor> todas, IEnumerable<string> clavesYaEnlazadas, IEnumerable<string> gruposConPropuesta)
        {
            HashSet<string> enlazadas = new HashSet<string>(clavesYaEnlazadas ?? Enumerable.Empty<string>(), StringComparer.OrdinalIgnoreCase);
            HashSet<string> grupos = new HashSet<string>(gruposConPropuesta ?? Enumerable.Empty<string>(), StringComparer.OrdinalIgnoreCase);
            PlanAportacionesAsesor plan = new PlanAportacionesAsesor();
            foreach (AportacionAsesor a in todas ?? Enumerable.Empty<AportacionAsesor>())
            {
                if (a == null || enlazadas.Contains(a.Clave))
                {
                    continue;
                }
                plan.Nuevas.Add(a);
                if (!grupos.Contains(a.Grupo) && !plan.GruposNuevos.Contains(a.Grupo, StringComparer.OrdinalIgnoreCase))
                {
                    plan.GruposNuevos.Add(a.Grupo);
                }
            }
            return plan;
        }
    }

    public class PlanAportacionesAsesor
    {
        public List<AportacionAsesor> Nuevas { get; set; } = new List<AportacionAsesor>();
        public List<string> GruposNuevos { get; set; } = new List<string>();
    }

    /// <summary>Un voto leído (el usuario sin dominio).</summary>
    public class VotoLeidoAsesor
    {
        public string Usuario { get; set; }
        public string Voto { get; set; }
        public string Motivo { get; set; }
        public DateTime Fecha { get; set; }
        public DateTime FechaModificacion { get; set; }
        /// <summary>Validacion o Trivial.</summary>
        public string Origen { get; set; }
    }

    public class ParametrosVotacionAsesor
    {
        public const int VOTOS_PARA_ACEPTAR_POR_DEFECTO = 3;
        public const int TRIVIAL_CADA_PREGUNTAS_POR_DEFECTO = 3;
        public const int TRIVIAL_MAXIMO_DIA_POR_DEFECTO = 5;
        public const int TRIVIAL_SALTADAS_SEGUIDAS_POR_DEFECTO = 3;
        public const int CONTROL_CADA_POR_DEFECTO = 6;
        public const int CONTROL_MINIMO_POR_DEFECTO = 5;
        public const int CONTROL_ACIERTO_MINIMO_POR_DEFECTO = 60;

        /// <summary>Los usuarios (sin dominio) cuyo voto decide.</summary>
        public HashSet<string> DirectoraTecnica { get; set; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        public int VotosParaAceptar { get; set; } = VOTOS_PARA_ACEPTAR_POR_DEFECTO;
        /// <summary>
        /// Carlos 22/12/26: las cuentas de prueba (las de «fuera del marcador», <see cref="ReglaMarcadorAsesor.CLAVE_FUERA_DEL_MARCADOR"/>)
        /// no cuentan en la votación ni como autoras ni como votantes: las propuestas 1, 2 y 4 se aceptaron con dos personas porque la
        /// cuenta «Asesor» de las pruebas del 18/12 figuraba como autora y sumó el tercer «Sí».
        /// </summary>
        public HashSet<string> CuentasDePrueba { get; set; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        public bool SeguridadSoloDirectoraTecnica { get; set; } = true;
        public int TrivialCadaPreguntas { get; set; } = TRIVIAL_CADA_PREGUNTAS_POR_DEFECTO;
        public int TrivialMaximoDia { get; set; } = TRIVIAL_MAXIMO_DIA_POR_DEFECTO;
        public int TrivialSaltadasSeguidas { get; set; } = TRIVIAL_SALTADAS_SEGUIDAS_POR_DEFECTO;
        public int ControlCada { get; set; } = CONTROL_CADA_POR_DEFECTO;
        public int ControlMinimo { get; set; } = CONTROL_MINIMO_POR_DEFECTO;
        /// <summary>En %.</summary>
        public int ControlAciertoMinimo { get; set; } = CONTROL_ACIERTO_MINIMO_POR_DEFECTO;
    }

    /// <summary>Los parámetros de la votación y del trivial (ParametrosUsuario «(defecto)»); sin fila o mal escritos, lo de por defecto.</summary>
    public static class ReglaParametrosVotacionAsesor
    {
        public const string CLAVE_DIRECTORA_TECNICA = "Buscador.Asesor.Juego.DirectoraTecnica";
        public const string CLAVE_VOTOS_PARA_ACEPTAR = "Buscador.Asesor.Juego.VotosParaAceptar";
        public const string CLAVE_SEGURIDAD_SOLO_DIRECTORA = "Buscador.Asesor.Juego.SeguridadSoloDirectoraTecnica";
        public const string CLAVE_TRIVIAL_CADA_PREGUNTAS = "Buscador.Asesor.Juego.TrivialCadaPreguntas";
        public const string CLAVE_TRIVIAL_MAXIMO_DIA = "Buscador.Asesor.Juego.TrivialMaximoDia";
        public const string CLAVE_TRIVIAL_SALTADAS_SEGUIDAS = "Buscador.Asesor.Juego.TrivialSaltadasSeguidas";
        public const string CLAVE_CONTROL_CADA = "Buscador.Asesor.Juego.ControlCada";
        public const string CLAVE_CONTROL_MINIMO = "Buscador.Asesor.Juego.ControlMinimo";
        public const string CLAVE_CONTROL_ACIERTO_MINIMO = "Buscador.Asesor.Juego.ControlAciertoMinimo";

        public static HashSet<string> Lista(string valor) => new HashSet<string>(
            (valor ?? string.Empty).Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries).Select(ReglaPuntosAsesor.UsuarioLibro).Where(u => u.Length > 0),
            StringComparer.OrdinalIgnoreCase);

        public static int Entero(string valor, int defecto, int minimo, int maximo) =>
            int.TryParse((valor ?? string.Empty).Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) && n >= minimo && n <= maximo ? n : defecto;

        /// <summary>«0», «no» o «false» = no; cualquier otra cosa (o sin fila) = sí.</summary>
        public static bool Si(string valor)
        {
            string v = (valor ?? string.Empty).Trim().ToUpperInvariant();
            return !(v == "0" || v == "NO" || v == "FALSE");
        }

        public static ParametrosVotacionAsesor Interpretar(Func<string, string> leer)
        {
            leer = leer ?? (_ => null);
            return new ParametrosVotacionAsesor
            {
                CuentasDePrueba = Lista(leer(ReglaMarcadorAsesor.CLAVE_FUERA_DEL_MARCADOR)),
                DirectoraTecnica = Lista(leer(CLAVE_DIRECTORA_TECNICA)),
                VotosParaAceptar = Entero(leer(CLAVE_VOTOS_PARA_ACEPTAR), ParametrosVotacionAsesor.VOTOS_PARA_ACEPTAR_POR_DEFECTO, 1, 100),
                SeguridadSoloDirectoraTecnica = Si(leer(CLAVE_SEGURIDAD_SOLO_DIRECTORA)),
                TrivialCadaPreguntas = Entero(leer(CLAVE_TRIVIAL_CADA_PREGUNTAS), ParametrosVotacionAsesor.TRIVIAL_CADA_PREGUNTAS_POR_DEFECTO, 1, 1000),
                TrivialMaximoDia = Entero(leer(CLAVE_TRIVIAL_MAXIMO_DIA), ParametrosVotacionAsesor.TRIVIAL_MAXIMO_DIA_POR_DEFECTO, 0, 1000),
                TrivialSaltadasSeguidas = Entero(leer(CLAVE_TRIVIAL_SALTADAS_SEGUIDAS), ParametrosVotacionAsesor.TRIVIAL_SALTADAS_SEGUIDAS_POR_DEFECTO, 1, 1000),
                ControlCada = Entero(leer(CLAVE_CONTROL_CADA), ParametrosVotacionAsesor.CONTROL_CADA_POR_DEFECTO, 0, 1000),
                ControlMinimo = Entero(leer(CLAVE_CONTROL_MINIMO), ParametrosVotacionAsesor.CONTROL_MINIMO_POR_DEFECTO, 1, 1000),
                ControlAciertoMinimo = Entero(leer(CLAVE_CONTROL_ACIERTO_MINIMO), ParametrosVotacionAsesor.CONTROL_ACIERTO_MINIMO_POR_DEFECTO, 0, 100)
            };
        }
    }

    /// <summary>
    /// LA REGLA (pura) de la fiabilidad de quien vota: con al menos <see cref="ParametrosVotacionAsesor.ControlMinimo"/> de control
    /// contestadas (Sí/No) y menos de <see cref="ParametrosVotacionAsesor.ControlAciertoMinimo"/> % de aciertos, sus votos NO cuentan. Con
    /// menos de las mínimas, cuentan. La directora técnica cuenta siempre (eso lo mira <see cref="ReglaVotacionCriterio"/>).
    /// </summary>
    public static class ReglaFiabilidadVotante
    {
        public static bool Cuenta(ControlVotanteAsesor c, ParametrosVotacionAsesor p)
        {
            p = p ?? new ParametrosVotacionAsesor();
            if (c == null || c.Contestadas < Math.Max(1, p.ControlMinimo))
            {
                return true;
            }
            // aciertos / contestadas >= minimo %  (en enteros, sin redondeos)
            return c.Aciertos * 100 >= p.ControlAciertoMinimo * c.Contestadas;
        }

        public static decimal? Porcentaje(ControlVotanteAsesor c) =>
            c == null || c.Contestadas == 0 ? (decimal?)null : Math.Round(100m * c.Aciertos / c.Contestadas, 1, MidpointRounding.AwayFromZero);

        /// <summary>Lo que se enseña en supervisión: null con menos de las mínimas.</summary>
        public static FiabilidadAsesorDTO Supervision(ControlVotanteAsesor c, ParametrosVotacionAsesor p)
        {
            p = p ?? new ParametrosVotacionAsesor();
            return c == null || c.Contestadas < Math.Max(1, p.ControlMinimo)
                ? null
                : new FiabilidadAsesorDTO { Contestadas = c.Contestadas, Aciertos = c.Aciertos, Cuenta = Cuenta(c, p) };
        }
    }

    /// <summary>
    /// LA REGLA (pura) del trivial de la espera (Carlos, 14:00): sale en una de cada N preguntas del usuario (cuando ya lleva N-1, 2N-1…
    /// guardadas hoy), como mucho M al día; uno de cada K es de control; tras S saltadas seguidas, obligatorio.
    /// </summary>
    public static class ReglaTrivialAsesor
    {
        public const int LARGO_PREGUNTA = 120;

        public static bool Toca(SituacionTrivialAsesor s, ParametrosVotacionAsesor p)
        {
            p = p ?? new ParametrosVotacionAsesor();
            if (s == null || p.TrivialMaximoDia <= 0 || s.TrivialHoy >= p.TrivialMaximoDia)
            {
                return false;
            }
            int cada = Math.Max(1, p.TrivialCadaPreguntas);
            return (s.MensajesHoy + 1) % cada == 0;
        }

        /// <summary>Si el siguiente trivial (el n.º TrivialTotal + 1 del usuario) es de control.</summary>
        public static bool EsControl(SituacionTrivialAsesor s, ParametrosVotacionAsesor p)
        {
            p = p ?? new ParametrosVotacionAsesor();
            return s != null && p.ControlCada > 0 && (s.TrivialTotal + 1) % p.ControlCada == 0;
        }

        public static bool Obligatorio(SituacionTrivialAsesor s, ParametrosVotacionAsesor p)
        {
            p = p ?? new ParametrosVotacionAsesor();
            return s != null && s.SaltadasSeguidas >= Math.Max(1, p.TrivialSaltadasSeguidas);
        }

        /// <summary>El texto tal cual: «Sobre «pregunta resumida»: afirmación».</summary>
        public static string Afirmacion(string pregunta, string texto)
        {
            string q = (pregunta ?? string.Empty).Trim().Replace("\r", " ").Replace("\n", " ");
            if (q.Length > LARGO_PREGUNTA)
            {
                q = q.Substring(0, LARGO_PREGUNTA - 1).TrimEnd() + "…";
            }
            string t = (texto ?? string.Empty).Trim();
            return q.Length == 0 ? t : "Sobre «" + q + "»: " + t;
        }

        /// <summary>
        /// La de control que se saca: primero las que decidió la directora técnica, luego las más recientes. Null si no hay.
        /// </summary>
        public static CandidataValidacionAsesor ElegirControl(IEnumerable<CandidataValidacionAsesor> decididas) =>
            (decididas ?? Enumerable.Empty<CandidataValidacionAsesor>())
                .OrderByDescending(c => (c.DecididaPor ?? string.Empty).StartsWith("DirectoraTecnica", StringComparison.OrdinalIgnoreCase))
                .ThenByDescending(c => c.Fecha)
                .FirstOrDefault();
    }

    public class DecisionVotacionAsesor
    {
        /// <summary>EnVotacion, Aceptada o Rechazada.</summary>
        public string Estado { get; set; }
        /// <summary>Votos | DirectoraTecnica:usuario (null si sigue en votación).</summary>
        public string DecididaPor { get; set; }
        public int Si { get; set; }
        public int No { get; set; }
        public int NoSe { get; set; }
        /// <summary>Los «Sí» que faltan para aceptarse sola; null si solo la decide la directora técnica o ya está decidida.</summary>
        public int? FaltanParaDecidir { get; set; }
        public bool SoloDirectoraTecnica { get; set; }
    }

    /// <summary>
    /// LA REGLA de la votación de una propuesta (pura). El voto Sí o No de la directora técnica decide en el acto y manda sobre todo (el
    /// último suyo). Sin él: «Sí» = autores (su aportación ya es un «Sí») + votos Sí; se acepta con Sí ≥ VotosParaAceptar y Sí − No ≥ 2; se
    /// rechaza con No ≥ 2 y No − Sí ≥ 2. «NoSe» no cuenta. Una de seguridad, con SeguridadSoloDirectoraTecnica, solo la decide ella.
    /// </summary>
    public static class ReglaVotacionCriterio
    {
        public const int VENTAJA = 2;
        public const int MINIMO_NO = 2;

        public static bool EsDirectora(ParametrosVotacionAsesor p, string usuario) =>
            p?.DirectoraTecnica != null && p.DirectoraTecnica.Contains(ReglaPuntosAsesor.UsuarioLibro(usuario));

        /// <param name="cuenta">Si el voto de ese usuario cuenta (<see cref="ReglaFiabilidadVotante"/>); null = todos. La directora técnica
        /// cuenta siempre.</param>
        public static bool EsCuentaDePrueba(ParametrosVotacionAsesor p, string usuario) =>
            p?.CuentasDePrueba != null && p.CuentasDePrueba.Contains(ReglaPuntosAsesor.UsuarioLibro(usuario));

        /// <summary>Los autores que suman un «Sí» cada uno: personas distintas, sin las cuentas de prueba (Carlos 22/12/26).</summary>
        public static int AutoresQueCuentan(IEnumerable<string> autores, ParametrosVotacionAsesor p) =>
            (autores ?? Enumerable.Empty<string>()).Where(a => !string.IsNullOrWhiteSpace(a)).Select(ReglaPuntosAsesor.UsuarioLibro)
                .Distinct(StringComparer.OrdinalIgnoreCase).Count(a => !EsCuentaDePrueba(p, a));

        public static DecisionVotacionAsesor Decidir(int autores, IEnumerable<VotoLeidoAsesor> votos, bool seguridad, ParametrosVotacionAsesor p,
            Func<string, bool> cuenta = null)
        {
            p = p ?? new ParametrosVotacionAsesor();
            List<VotoLeidoAsesor> lista = (votos ?? Enumerable.Empty<VotoLeidoAsesor>())
                .Where(v => v != null && VotosAsesor.Normalizar(v.Voto) != null && !EsCuentaDePrueba(p, v.Usuario)
                    && (cuenta == null || EsDirectora(p, v.Usuario) || cuenta(v.Usuario)))
                .ToList();
            DecisionVotacionAsesor d = new DecisionVotacionAsesor
            {
                Si = Math.Max(0, autores) + lista.Count(v => VotosAsesor.Normalizar(v.Voto) == VotosAsesor.SI),
                No = lista.Count(v => VotosAsesor.Normalizar(v.Voto) == VotosAsesor.NO),
                NoSe = lista.Count(v => VotosAsesor.Normalizar(v.Voto) == VotosAsesor.NO_SE),
                SoloDirectoraTecnica = seguridad && p.SeguridadSoloDirectoraTecnica
            };
            VotoLeidoAsesor directora = lista
                .Where(v => EsDirectora(p, v.Usuario) && VotosAsesor.Normalizar(v.Voto) != VotosAsesor.NO_SE)
                .OrderByDescending(v => v.FechaModificacion)
                .FirstOrDefault();
            if (directora != null)
            {
                d.Estado = VotosAsesor.Normalizar(directora.Voto) == VotosAsesor.SI ? EstadosPropuestaAsesor.ACEPTADA : EstadosPropuestaAsesor.RECHAZADA;
                d.DecididaPor = "DirectoraTecnica:" + ReglaPuntosAsesor.UsuarioLibro(directora.Usuario);
                return d;
            }
            if (d.SoloDirectoraTecnica)
            {
                d.Estado = EstadosPropuestaAsesor.EN_VOTACION;
                return d;
            }
            int minimo = Math.Max(1, p.VotosParaAceptar);
            if (d.Si >= minimo && d.Si - d.No >= VENTAJA)
            {
                d.Estado = EstadosPropuestaAsesor.ACEPTADA;
                d.DecididaPor = "Votos";
                return d;
            }
            if (d.No >= MINIMO_NO && d.No - d.Si >= VENTAJA)
            {
                d.Estado = EstadosPropuestaAsesor.RECHAZADA;
                d.DecididaPor = "Votos";
                return d;
            }
            d.Estado = EstadosPropuestaAsesor.EN_VOTACION;
            d.FaltanParaDecidir = Math.Max(1, Math.Max(minimo - d.Si, d.No + VENTAJA - d.Si));
            return d;
        }

        /// <summary>Si el voto coincide con lo que ha salido (Sí → aceptada, No → rechazada).</summary>
        /// <summary>Los «Sí» que faltan para aceptarse sola con esas cuentas (para ordenar las candidatas); null si solo decide la directora.</summary>
        public static int? Faltan(int si, int no, bool seguridad, ParametrosVotacionAsesor p)
        {
            p = p ?? new ParametrosVotacionAsesor();
            if (seguridad && p.SeguridadSoloDirectoraTecnica)
            {
                return null;
            }
            int minimo = Math.Max(1, p.VotosParaAceptar);
            return Math.Max(1, Math.Max(minimo - si, no + VENTAJA - si));
        }

        public static bool Acierta(string voto, string estado) =>
            (VotosAsesor.Normalizar(voto) == VotosAsesor.SI && estado == EstadosPropuestaAsesor.ACEPTADA)
            || (VotosAsesor.Normalizar(voto) == VotosAsesor.NO && estado == EstadosPropuestaAsesor.RECHAZADA);
    }

    /// <summary>Un producto de un criterio (de una propuesta o del juego).</summary>
    public class ProductoCriterioAsesorDTO
    {
        public string Producto { get; set; }
        public string Nombre { get; set; }
        /// <summary>«recomendar» o «evitar».</summary>
        public string Sentido { get; set; }
    }

    /// <summary>La redacción de un criterio: la del modelo, la corregida por gestión o la guardada.</summary>
    public class CriterioPropuestoAsesorDTO
    {
        public string Pregunta { get; set; }
        public string Texto { get; set; }
        public List<ProductoCriterioAsesorDTO> Productos { get; set; } = new List<ProductoCriterioAsesorDTO>();
        public bool Seguridad { get; set; }
        public string Aviso { get; set; }
    }

    /// <summary>Lo que se sabe de un producto para validarlo y nombrarlo.</summary>
    public class ProductoLeidoAsesor
    {
        public string Producto { get; set; }
        public string Nombre { get; set; }
        public string Familia { get; set; }
        public int Estado { get; set; }
        public bool Anulado => Estado < 0;
    }

    /// <summary>
    /// LA REGLA (pura) de la redacción y del criterio del juego: valida una redacción, lee la del modelo, monta el mensaje para el modelo
    /// (solo DATOS: las instrucciones son el texto CRITERIO de la tabla de textos) y los <c>Datos</c> del criterio con la MISMA forma que un
    /// criterio de persona (con «quien»), para que entre por el mismo camino que los demás criterios de nuestro equipo.
    /// </summary>
    public static class ReglaCriterioJuego
    {
        public const string ORIGEN = "Juego";
        public const string RECOMENDAR = "recomendar";
        public const string EVITAR = "evitar";
        public const string PREGUNTAR = "preguntar";
        public const int LARGO_TEXTO = 2000;
        public const int LARGO_PREGUNTA = 500;
        public const int LARGO_AVISO = 500;
        public const int MAXIMO_PRODUCTOS = 20;
        public const int TOKENS_REDACTAR = 700;

        public static string Sentido(string s)
        {
            string v = (s ?? string.Empty).Trim().ToLowerInvariant();
            return v == RECOMENDAR || v == EVITAR ? v : null;
        }

        /// <summary>
        /// Comprueba una redacción (la de gestión al forzar o corregir): texto, pregunta, productos que existan y no estén anulados, sentido.
        /// Devuelve la redacción limpia con los nombres puestos; lanza <see cref="AsesorPeticionInvalidaException"/> con el motivo de usted.
        /// </summary>
        public static CriterioPropuestoAsesorDTO Validar(CriterioPropuestoAsesorDTO c, IReadOnlyDictionary<string, ProductoLeidoAsesor> leidos)
        {
            if (c == null || string.IsNullOrWhiteSpace(c.Texto))
            {
                throw new AsesorPeticionInvalidaException("Escriba el texto del criterio.");
            }
            if (c.Texto.Trim().Length > LARGO_TEXTO)
            {
                throw new AsesorPeticionInvalidaException($"El texto del criterio tiene más de {LARGO_TEXTO} caracteres.");
            }
            if ((c.Pregunta?.Trim().Length ?? 0) > LARGO_PREGUNTA)
            {
                throw new AsesorPeticionInvalidaException($"La pregunta tiene más de {LARGO_PREGUNTA} caracteres.");
            }
            if ((c.Aviso?.Trim().Length ?? 0) > LARGO_AVISO)
            {
                throw new AsesorPeticionInvalidaException($"El aviso tiene más de {LARGO_AVISO} caracteres.");
            }
            List<ProductoCriterioAsesorDTO> productos = (c.Productos ?? new List<ProductoCriterioAsesorDTO>()).Where(p => p != null).ToList();
            if (productos.Count > MAXIMO_PRODUCTOS)
            {
                throw new AsesorPeticionInvalidaException($"Como mucho {MAXIMO_PRODUCTOS} productos en un criterio.");
            }
            List<ProductoCriterioAsesorDTO> limpios = new List<ProductoCriterioAsesorDTO>();
            List<string> malos = new List<string>();
            foreach (ProductoCriterioAsesorDTO p in productos)
            {
                string referencia = (p.Producto ?? string.Empty).Trim();
                if (referencia.Length == 0)
                {
                    throw new AsesorPeticionInvalidaException("Falta la referencia de uno de los productos.");
                }
                string sentido = Sentido(p.Sentido);
                if (sentido == null)
                {
                    throw new AsesorPeticionInvalidaException($"El sentido del producto {referencia} tiene que ser «recomendar» o «evitar».");
                }
                if (limpios.Any(x => string.Equals(x.Producto, referencia, StringComparison.OrdinalIgnoreCase)))
                {
                    throw new AsesorPeticionInvalidaException($"El producto {referencia} está repetido.");
                }
                if (leidos == null || !leidos.TryGetValue(referencia, out ProductoLeidoAsesor leido) || leido.Anulado)
                {
                    malos.Add(referencia);
                    continue;
                }
                limpios.Add(new ProductoCriterioAsesorDTO { Producto = leido.Producto, Nombre = leido.Nombre, Sentido = sentido });
            }
            if (malos.Count > 0)
            {
                throw new AsesorPeticionInvalidaException(string.Format(CultureInfo.InvariantCulture, ServicioJuegoAsesor.MENSAJE_PRODUCTOS_NO_VALIDOS, string.Join(", ", malos)));
            }
            return new CriterioPropuestoAsesorDTO
            {
                Pregunta = string.IsNullOrWhiteSpace(c.Pregunta) ? null : c.Pregunta.Trim(),
                Texto = c.Texto.Trim(),
                Productos = limpios,
                Seguridad = c.Seguridad,
                Aviso = string.IsNullOrWhiteSpace(c.Aviso) ? null : c.Aviso.Trim()
            };
        }

        /// <summary>
        /// La redacción que devuelve el modelo ({pregunta, texto, productos:[{ref|producto, sentido}], seguridad, aviso}). Las referencias que
        /// no existen o están anuladas se quitan con un aviso. Null si no trae texto (entonces la propuesta se queda sin redactar).
        /// </summary>
        public static CriterioPropuestoAsesorDTO LeerBorrador(JObject j, IReadOnlyDictionary<string, ProductoLeidoAsesor> leidos, List<string> avisos)
        {
            string texto = TextoPython.Cadena(TextoPython.Get(j, "texto"))?.Trim();
            if (string.IsNullOrEmpty(texto))
            {
                return null;
            }
            CriterioPropuestoAsesorDTO c = new CriterioPropuestoAsesorDTO
            {
                Pregunta = Cortar(TextoPython.Cadena(TextoPython.Get(j, "pregunta")), LARGO_PREGUNTA),
                Texto = Cortar(texto, LARGO_TEXTO),
                Seguridad = TextoPython.Verdad(TextoPython.Get(j, "seguridad")),
                Aviso = Cortar(TextoPython.Cadena(TextoPython.Get(j, "aviso")), LARGO_AVISO)
            };
            foreach (JToken p in TextoPython.Elementos(TextoPython.Get(j, "productos")))
            {
                string referencia = (TextoPython.Cadena(TextoPython.Get(p, "ref")) ?? TextoPython.Cadena(TextoPython.Get(p, "producto")) ?? string.Empty).Trim();
                if (referencia.Length == 0 || c.Productos.Any(x => string.Equals(x.Producto, referencia, StringComparison.OrdinalIgnoreCase)))
                {
                    continue;
                }
                if (leidos == null || !leidos.TryGetValue(referencia, out ProductoLeidoAsesor leido) || leido.Anulado)
                {
                    avisos?.Add($"La referencia {referencia} no existe o está anulada: se ha quitado.");
                    continue;
                }
                if (c.Productos.Count >= MAXIMO_PRODUCTOS)
                {
                    break;
                }
                c.Productos.Add(new ProductoCriterioAsesorDTO
                {
                    Producto = leido.Producto,
                    Nombre = leido.Nombre,
                    Sentido = Sentido(TextoPython.Cadena(TextoPython.Get(p, "sentido"))) ?? RECOMENDAR
                });
            }
            return c;
        }

        private static string Cortar(string s, int n)
        {
            string t = s?.Trim();
            return string.IsNullOrEmpty(t) ? null : t.Length > n ? t.Substring(0, n) : t;
        }

        /// <summary>Las referencias que se nombran en el borrador del modelo (para leerlas de una vez).</summary>
        public static List<string> ReferenciasBorrador(JObject j) =>
            TextoPython.Elementos(TextoPython.Get(j, "productos"))
                .Select(p => (TextoPython.Cadena(TextoPython.Get(p, "ref")) ?? TextoPython.Cadena(TextoPython.Get(p, "producto")) ?? string.Empty).Trim())
                .Where(r => r.Length > 0 && r.Length <= 15)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

        private static string Nombre(IReadOnlyDictionary<string, ProductoLeidoAsesor> nombres, string referencia) =>
            referencia != null && nombres != null && nombres.TryGetValue(referencia, out ProductoLeidoAsesor p) && !string.IsNullOrWhiteSpace(p.Nombre) ? p.Nombre : null;

        public static string TextoTipo(string tipo)
        {
            switch (tipo)
            {
                case TiposAportacionAsesor.ECHA_EN_FALTA:
                    return "Echa en falta";
                case TiposAportacionAsesor.NO_ENCAJA:
                    return "No encaja";
                case TiposAportacionAsesor.RECOMENDARIA:
                    return "La recomendaría";
                case TiposAportacionAsesor.FALTA_PREGUNTAR:
                    return "Faltó preguntar";
                case TiposAportacionAsesor.DANO:
                    return "Puede hacer daño";
                default:
                    return tipo;
            }
        }

        /// <summary>
        /// El mensaje para el modelo: la pregunta (con lo anterior de la charla), lo que contestó el asesor y lo que dijeron las personas. Solo
        /// datos; lo que tiene que hacer el modelo con ellos está en el texto CRITERIO.
        /// </summary>
        public static string MensajeRedactar(string pregunta, string antes, RespuestaPreguntarAsesorDTO respuesta, IEnumerable<AportacionAsesor> aportaciones,
            IReadOnlyDictionary<string, ProductoLeidoAsesor> nombres)
        {
            StringBuilder sb = new StringBuilder();
            if (!string.IsNullOrWhiteSpace(antes))
            {
                sb.Append("ANTES:\n").Append(antes.Trim()).Append("\n");
            }
            sb.Append("PREGUNTA: ").Append((pregunta ?? string.Empty).Trim()).Append("\n\nRESPUESTA DEL ASESOR:\n");
            respuesta = respuesta ?? new RespuestaPreguntarAsesorDTO();
            if (!string.IsNullOrWhiteSpace(respuesta.Respuesta))
            {
                sb.Append(respuesta.Respuesta.Trim()).Append("\n");
            }
            foreach (OpcionAsesorDTO o in respuesta.Opciones ?? new List<OpcionAsesorDTO>())
            {
                sb.Append("- [").Append(o.Producto).Append("] ").Append(o.Nombre).Append(": ").Append(o.PorQue).Append("\n");
            }
            if (!string.IsNullOrWhiteSpace(respuesta.Aviso))
            {
                sb.Append("AVISO: ").Append(respuesta.Aviso.Trim()).Append("\n");
            }
            sb.Append("\nAPORTACIONES:\n");
            foreach (AportacionAsesor a in aportaciones ?? Enumerable.Empty<AportacionAsesor>())
            {
                sb.Append("- ").Append(TextoTipo(a.Tipo));
                if (!string.IsNullOrEmpty(a.Producto))
                {
                    string nombre = Nombre(nombres, a.Producto) ?? (respuesta.Opciones ?? new List<OpcionAsesorDTO>())
                        .FirstOrDefault(o => string.Equals(o.Producto?.Trim(), a.Producto, StringComparison.OrdinalIgnoreCase))?.Nombre;
                    sb.Append(" [").Append(a.Producto).Append("]").Append(string.IsNullOrWhiteSpace(nombre) ? string.Empty : " " + nombre.Trim());
                }
                if (!string.IsNullOrWhiteSpace(a.Texto))
                {
                    sb.Append(": ").Append(a.Texto.Trim().Replace("\n", " "));
                }
                sb.Append("\n");
            }
            return sb.ToString();
        }

        /// <summary>
        /// ¿Es de seguridad? Nace de un «puede hacer daño», la redacción lo dice, o la pregunta o el texto hablan de embarazo o lactancia, o de
        /// una medicación o enfermedad (la misma expresión MEDICACION con la que corta el asesor).
        /// </summary>
        public static bool EsSeguridad(string tipo, CriterioPropuestoAsesorDTO c, string pregunta, string medicacion)
        {
            if (tipo == TiposAportacionAsesor.DANO || (c?.Seguridad ?? false))
            {
                return true;
            }
            string texto = (pregunta ?? string.Empty) + " " + (c?.Pregunta ?? string.Empty) + " " + (c?.Texto ?? string.Empty) + " " + (c?.Aviso ?? string.Empty);
            if (ReglaRespuestaAsesor.EsEmbarazo(texto))
            {
                return true;
            }
            try
            {
                return ReglaRespuestaAsesor.EsMedicacion(texto, medicacion);
            }
            catch (ArgumentException)
            {
                return false;
            }
        }

        /// <summary>
        /// Los <c>Datos</c> del criterio, con la forma de un criterio de persona (quien, fecha, necesidades, perfil, zonas, sentido, tipo, que,
        /// referencia, marca, porque, condiciones, seguridad…), para que el asesor lo trate como uno de «nuestro equipo» y, si es de
        /// seguridad o evita, como un aviso. La pregunta de la propuesta NO va en «pregunta» (esa la usa el asesor como «pregunta de nuestros
        /// cursos»): va en «pregunta_juego» y en «condiciones».
        /// </summary>
        public static JObject Datos(CriterioPropuestoAsesorDTO c, string tipo, IEnumerable<string> autores, string familiaUnica, int propuesta, int mensaje,
            string decididaPor, DateTime fecha)
        {
            List<ProductoCriterioAsesorDTO> productos = c?.Productos ?? new List<ProductoCriterioAsesorDTO>();
            string sentido = productos.Count > 0
                ? (productos.All(p => p.Sentido == EVITAR) ? EVITAR : RECOMENDAR)
                : tipo == TiposAportacionAsesor.FALTA_PREGUNTAR ? PREGUNTAR : tipo == TiposAportacionAsesor.DANO ? EVITAR : RECOMENDAR;
            StringBuilder condiciones = new StringBuilder();
            if (!string.IsNullOrWhiteSpace(c?.Pregunta))
            {
                condiciones.Append("Para preguntas como «").Append(c.Pregunta.Trim()).Append("».");
            }
            if (productos.Count > 1 || (productos.Count == 1 && productos[0].Sentido != sentido))
            {
                foreach (IGrouping<string, ProductoCriterioAsesorDTO> g in productos.GroupBy(p => p.Sentido))
                {
                    condiciones.Append(condiciones.Length > 0 ? " " : string.Empty)
                        .Append(g.Key == EVITAR ? "Evitar: " : "Recomendar: ")
                        .Append(string.Join("; ", g.Select(p => (string.IsNullOrWhiteSpace(p.Nombre) ? string.Empty : p.Nombre.Trim() + " ") + "[" + p.Producto + "]")))
                        .Append(".");
                }
            }
            string seguridad = c != null && c.Seguridad ? (string.IsNullOrWhiteSpace(c.Aviso) ? c.Texto : c.Aviso) : null;
            JObject perfil = new JObject { ["piel"] = new JArray(), ["edad"] = null, ["fototipo"] = null, ["otros"] = new JArray() };
            return new JObject
            {
                ["quien"] = string.Join(", ", (autores ?? Enumerable.Empty<string>()).Where(a => !string.IsNullOrWhiteSpace(a)).Distinct(StringComparer.OrdinalIgnoreCase)),
                ["fecha"] = fecha.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                ["necesidades"] = new JArray(),
                ["perfil"] = perfil,
                ["zonas"] = new JArray(),
                ["sentido"] = sentido,
                ["tipo"] = productos.Count > 0 ? "producto" : null,
                ["que"] = c?.Texto,
                ["referencia"] = productos.Count == 1 ? productos[0].Producto : null,
                ["marca"] = productos.Count == 1 ? familiaUnica : null,
                ["activos"] = new JArray(),
                ["formato"] = null,
                ["uso"] = null,
                ["porque"] = null,
                ["condiciones"] = condiciones.Length > 0 ? condiciones.ToString() : null,
                ["seguridad"] = seguridad,
                ["cita"] = null,
                ["confianza"] = "media",
                ["ficha"] = productos.Count == 1 ? productos[0].Nombre : null,
                ["referencia_estado"] = productos.Count == 1 ? "casa" : "sin",
                ["origen_juego"] = true,
                ["propuesta"] = propuesta,
                ["mensaje"] = mensaje,
                ["pregunta_juego"] = c?.Pregunta,
                ["aviso_juego"] = c?.Aviso,
                ["productos"] = JArray.FromObject(productos.Select(p => new { producto = p.Producto, nombre = p.Nombre, sentido = p.Sentido })),
                ["decidida_por"] = decididaPor,
                ["aceptada_el"] = fecha.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture)
            };
        }

        /// <summary>Lo que se enseña de un criterio del juego, leído de sus <c>Datos</c>.</summary>
        public static CriterioJuegoAsesorDTO Leer(string clave, string datos, bool activo, bool tieneVector)
        {
            JObject d;
            try
            {
                d = TextoPython.Leer(datos) as JObject ?? new JObject();
            }
            catch (JsonException)
            {
                d = new JObject();
            }
            List<ProductoCriterioAsesorDTO> productos = TextoPython.Elementos(TextoPython.Get(d, "productos")).Select(p => new ProductoCriterioAsesorDTO
            {
                Producto = TextoPython.Cadena(TextoPython.Get(p, "producto")),
                Nombre = TextoPython.Cadena(TextoPython.Get(p, "nombre")),
                Sentido = TextoPython.Cadena(TextoPython.Get(p, "sentido"))
            }).ToList();
            DateTime? fecha = DateTime.TryParse(TextoPython.Cadena(TextoPython.Get(d, "aceptada_el")), CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime f) ? f : (DateTime?)null;
            JToken propuesta = TextoPython.Get(d, "propuesta");
            JToken mensaje = TextoPython.Get(d, "mensaje");
            return new CriterioJuegoAsesorDTO
            {
                Clave = clave,
                Pregunta = TextoPython.Cadena(TextoPython.Get(d, "pregunta_juego")),
                Texto = TextoPython.Cadena(TextoPython.Get(d, "que")),
                Productos = productos,
                Seguridad = TextoPython.Verdad(TextoPython.Get(d, "seguridad")),
                Aviso = TextoPython.Cadena(TextoPython.Get(d, "aviso_juego")),
                Activo = activo,
                Autores = (TextoPython.Cadena(TextoPython.Get(d, "quien")) ?? string.Empty).Split(',').Select(a => a.Trim()).Where(a => a.Length > 0).ToList(),
                AceptadoPor = TextoPython.Cadena(TextoPython.Get(d, "decidida_por")),
                Fecha = fecha,
                Propuesta = propuesta != null && propuesta.Type == JTokenType.Integer ? propuesta.Value<int>() : (int?)null,
                Mensaje = mensaje != null && mensaje.Type == JTokenType.Integer ? mensaje.Value<int>() : (int?)null,
                TieneVector = tieneVector,
                Usos = null
            };
        }

        /// <summary>La clave del criterio n.º <paramref name="n"/>: J{n}.</summary>
        public static string Clave(int n) => "J" + n.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>LA REGLA (pura) de «¿cambia la respuesta?» al volver a preguntar: los productos (y su orden), el aviso o el tipo.</summary>
    public static class ReglaProbarAsesor
    {
        private static List<string> Refs(IEnumerable<ITarjetaAsesor> t) =>
            (t ?? Enumerable.Empty<ITarjetaAsesor>()).Select(x => (x?.Producto ?? string.Empty).Trim()).Where(x => x.Length > 0).ToList();

        public static List<string> Diferencias(RespuestaPreguntarAsesorDTO antes, RespuestaPreguntarAsesorDTO ahora)
        {
            antes = antes ?? new RespuestaPreguntarAsesorDTO();
            ahora = ahora ?? new RespuestaPreguntarAsesorDTO();
            List<string> r = new List<string>();
            void Comparar(string que, List<string> a, List<string> b)
            {
                if (!a.SequenceEqual(b, StringComparer.OrdinalIgnoreCase))
                {
                    r.Add($"{que}: antes {(a.Count == 0 ? "ninguna" : string.Join(", ", a))}; ahora {(b.Count == 0 ? "ninguna" : string.Join(", ", b))}.");
                }
            }
            Comparar("Opciones", Refs(antes.Opciones), Refs(ahora.Opciones));
            Comparar("Según la respuesta", Refs(antes.SegunRespuesta), Refs(ahora.SegunRespuesta));
            Comparar("Nombrados", Refs(antes.Nombrados), Refs(ahora.Nombrados));
            if (!string.Equals(antes.Tipo ?? TiposPreguntaAsesor.RECOMENDAR, ahora.Tipo ?? TiposPreguntaAsesor.RECOMENDAR, StringComparison.OrdinalIgnoreCase))
            {
                r.Add($"Tipo: antes {antes.Tipo}; ahora {ahora.Tipo}.");
            }
            if (!string.Equals((antes.Aviso ?? string.Empty).Trim(), (ahora.Aviso ?? string.Empty).Trim(), StringComparison.Ordinal))
            {
                r.Add(string.IsNullOrWhiteSpace(antes.Aviso) ? "Ahora lleva un aviso." : string.IsNullOrWhiteSpace(ahora.Aviso) ? "Ya no lleva el aviso." : "El aviso es distinto.");
            }
            return r;
        }
    }
}
