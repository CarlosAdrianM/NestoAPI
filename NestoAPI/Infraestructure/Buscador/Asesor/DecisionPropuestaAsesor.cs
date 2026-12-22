using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace NestoAPI.Infraestructure.Buscador.Asesor
{
    /// <summary>Lo que se pide hacer con una propuesta: votarla (un jugador, desde la carta o el trivial) o forzarla (gestión).</summary>
    public class AccionPropuestaAsesor
    {
        /// <summary>Quién (sin dominio).</summary>
        public string Usuario { get; set; }
        public string Voto { get; set; }
        public string Motivo { get; set; }
        /// <summary>«Validacion» o «Trivial».</summary>
        public string Origen { get; set; }
        /// <summary>Al forzar: Aceptada o Rechazada; null = es un voto.</summary>
        public string Forzar { get; set; }
        /// <summary>Al forzar: la redacción corregida (ya validada); null = la que tiene.</summary>
        public CriterioPropuestoAsesorDTO Redaccion { get; set; }
        /// <summary>Si la redacción corregida es de seguridad.</summary>
        public bool SeguridadRedaccion { get; set; }
        public DateTime Ahora { get; set; }
    }

    /// <summary>
    /// EL NÚCLEO (puro) de votar y forzar una propuesta: con lo leído y bloqueado (<see cref="EstadoDecisionAsesor"/>), dice qué se escribe
    /// en la misma transacción: el voto, el estado, el criterio J{n} (crear, reactivar, desactivar o corregir) y las líneas del libro
    /// (Validar al votar; Acierto a los votantes y los 50 de Criterio a autores y coautores al decidirse). Lo usan la votación, el trivial
    /// y el «forzar» de Dirección e Informática.
    /// </summary>
    public static class ReglaDecisionPropuestaAsesor
    {
        public const int LARGO_MOTIVO = 500;
        public const string MENSAJE_VOTO = "Elija Sí, No o No lo sé.";
        public const string MENSAJE_AUTOR = "Esta afirmación sale de lo que usted aportó: no puede votarla.";
        public const string MENSAJE_DECIDIDA = "Esta afirmación ya está decidida.";
        public const string MENSAJE_SIN_REDACTAR = "Esta propuesta todavía no está redactada.";
        public const string MENSAJE_YA_ASI = "La propuesta ya está así.";
        public const string TABLA_RASTRO = "BuscadorAsesorPropuesta";
        private static readonly Regex CLAVE_J = new Regex(@"^J(\d{1,9})$", RegexOptions.CultureInvariant);

        public static string ClaveValidar(int propuesta) => "V" + propuesta.ToString(CultureInfo.InvariantCulture) + "|" + ConceptosPuntosAsesor.VALIDAR;
        public static string ClaveAcierto(int propuesta) => "V" + propuesta.ToString(CultureInfo.InvariantCulture) + "|" + ConceptosPuntosAsesor.ACIERTO;
        public static string ClaveCriterio(int propuesta) => "P" + propuesta.ToString(CultureInfo.InvariantCulture) + "|" + ConceptosPuntosAsesor.CRITERIO;

        /// <summary>La siguiente clave J{n} (la mayor + 1; J1 si no hay ninguna).</summary>
        public static string SiguienteClave(IEnumerable<string> clavesJ)
        {
            int maximo = 0;
            foreach (string c in clavesJ ?? Enumerable.Empty<string>())
            {
                Match m = CLAVE_J.Match((c ?? string.Empty).Trim());
                if (m.Success && int.TryParse(m.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int n) && n > maximo)
                {
                    maximo = n;
                }
            }
            return ReglaCriterioJuego.Clave(maximo + 1);
        }

        private static string Recortar(string s, int n)
        {
            string t = s?.Trim();
            return string.IsNullOrEmpty(t) ? null : t.Length > n ? t.Substring(0, n) : t;
        }

        /// <param name="datos">Los Datos (JSON) del criterio para esa redacción y quién lo decidió.</param>
        public static PlanDecisionAsesor Planificar(EstadoDecisionAsesor e, AccionPropuestaAsesor a, ParametrosVotacionAsesor p,
            Func<CriterioPropuestoAsesorDTO, string, string> datos)
        {
            if (e?.Propuesta == null)
            {
                throw new AsesorNoEncontradoException(ServicioGestionAsesor.MENSAJE_NO_ENCONTRADA);
            }
            p = p ?? new ParametrosVotacionAsesor();
            PropuestaLeidaAsesor pr = e.Propuesta;
            string usuario = ReglaPuntosAsesor.UsuarioLibro(a.Usuario);
            HashSet<string> autores = new HashSet<string>(e.Autores ?? new List<string>(), StringComparer.OrdinalIgnoreCase);
            PlanDecisionAsesor plan = new PlanDecisionAsesor { Estado = pr.Estado, Seguridad = pr.Seguridad };
            List<VotoLeidoAsesor> votos = (e.Votos ?? new List<VotoLeidoAsesor>()).ToList();
            string nuevoEstado;
            string decididaPor;

            if (a.Forzar == null)
            {
                string voto = VotosAsesor.Normalizar(a.Voto) ?? throw new AsesorPeticionInvalidaException(MENSAJE_VOTO);
                if (autores.Contains(usuario))
                {
                    throw new AsesorPeticionInvalidaException(MENSAJE_AUTOR);
                }
                bool trivial = string.Equals(a.Origen, PeticionVotoAsesorDTO.ORIGEN_TRIVIAL, StringComparison.OrdinalIgnoreCase) && e.Trivial.HasValue;
                if (trivial)
                {
                    plan.Trivial = e.Trivial;
                }
                // Validar: 2 por Sí/No (lo que ya tenía por esta, o 2 si no ha llegado al tope del día); «No lo sé», 0
                int actual = e.ValidarEsta ?? 0;
                int puntos = voto == VotosAsesor.NO_SE ? 0 : actual > 0 ? actual : e.ValidarHoy < ReglaPuntosAsesor.TOPE_VALIDAR_DIA ? ReglaPuntosAsesor.PUNTOS_VALIDAR : 0;
                if (puntos > 0 || e.ValidarEsta.HasValue)
                {
                    plan.Lineas.Add(new LineaPlanAsesor { Usuario = usuario, Clave = ClaveValidar(pr.Id), Concepto = ConceptosPuntosAsesor.VALIDAR, Puntos = puntos });
                }
                if (trivial && e.TrivialEsControl)
                {
                    // De control: no cambia nada de la afirmación (ni da acierto); solo mide la fiabilidad de quien vota
                    plan.VotoTrivial = voto;
                    return plan;
                }
                if (pr.Estado == EstadosPropuestaAsesor.SIN_REDACTAR)
                {
                    throw new AsesorConflictoException(AsesorConflictoException.PROPUESTA_SIN_REDACTAR, MENSAJE_SIN_REDACTAR);
                }
                bool directora = ReglaVotacionCriterio.EsDirectora(p, usuario);
                if (EstadosPropuestaAsesor.EstaDecidida(pr.Estado) && !directora)
                {
                    throw new AsesorConflictoException(AsesorConflictoException.PROPUESTA_DECIDIDA, MENSAJE_DECIDIDA);
                }
                plan.Voto = new VotoLeidoAsesor { Usuario = usuario, Voto = voto, Motivo = Recortar(a.Motivo, LARGO_MOTIVO), Fecha = a.Ahora, FechaModificacion = a.Ahora };
                plan.OrigenVoto = trivial || string.Equals(a.Origen, PeticionVotoAsesorDTO.ORIGEN_TRIVIAL, StringComparison.OrdinalIgnoreCase)
                    ? PeticionVotoAsesorDTO.ORIGEN_TRIVIAL : PeticionVotoAsesorDTO.ORIGEN_VALIDACION;
                votos.RemoveAll(v => ReglaPuntosAsesor.MismaPersona(v.Usuario, usuario));
                votos.Add(plan.Voto);
                Dictionary<string, ControlVotanteAsesor> control = e.Control ?? new Dictionary<string, ControlVotanteAsesor>(StringComparer.OrdinalIgnoreCase);
                DecisionVotacionAsesor d = ReglaVotacionCriterio.Decidir(ReglaVotacionCriterio.AutoresQueCuentan(autores, p), votos, pr.Seguridad, p,
                    u => ReglaFiabilidadVotante.Cuenta(control.TryGetValue(ReglaPuntosAsesor.UsuarioLibro(u), out ControlVotanteAsesor c) ? c : null, p));
                nuevoEstado = d.Estado;
                decididaPor = d.DecididaPor;
                if (!EstadosPropuestaAsesor.EstaDecidida(nuevoEstado) || decididaPor == null)
                {
                    // Sigue en votación (o la directora dice «No lo sé» de una ya decidida: se queda como estaba)
                    plan.Estado = EstadosPropuestaAsesor.EstaDecidida(pr.Estado) ? pr.Estado : EstadosPropuestaAsesor.EN_VOTACION;
                    return plan;
                }
                if (nuevoEstado == pr.Estado && decididaPor == pr.DecididaPor)
                {
                    return plan;
                }
            }
            else
            {
                nuevoEstado = a.Forzar;
                if (nuevoEstado == pr.Estado && a.Redaccion == null)
                {
                    throw new AsesorConflictoException(AsesorConflictoException.PROPUESTA_YA_DECIDIDA_ASI, MENSAJE_YA_ASI);
                }
                if (nuevoEstado == EstadosPropuestaAsesor.ACEPTADA && pr.Estado == EstadosPropuestaAsesor.SIN_REDACTAR && a.Redaccion == null)
                {
                    throw new AsesorConflictoException(AsesorConflictoException.PROPUESTA_SIN_REDACTAR, MENSAJE_SIN_REDACTAR + " Escriba la redacción al aceptarla.");
                }
                decididaPor = "Gestion:" + usuario;
                plan.MotivoDecision = Recortar(a.Motivo, LARGO_MOTIVO);
                if (a.Redaccion != null)
                {
                    plan.Redaccion = a.Redaccion;
                    plan.Seguridad = a.SeguridadRedaccion;
                }
                plan.UsuarioRastro = usuario;
                plan.RastroAnterior = $"Propuesta {pr.Id}: {pr.Estado}";
                plan.RastroNuevo = $"Propuesta {pr.Id}: {nuevoEstado}" + (a.Redaccion != null ? " (redacción corregida)" : string.Empty) + ". " + plan.MotivoDecision;
            }

            plan.Decide = true;
            plan.Estado = nuevoEstado;
            plan.CambiaEstado = nuevoEstado != pr.Estado;
            plan.DecididaPor = decididaPor;

            // Acierto: a cada votante con Sí/No que no sea autor, según lo que sale (se recalcula si cambia)
            foreach (VotoLeidoAsesor v in votos.Where(v => !autores.Contains(ReglaPuntosAsesor.UsuarioLibro(v.Usuario))))
            {
                string voto = VotosAsesor.Normalizar(v.Voto);
                if (voto == null || voto == VotosAsesor.NO_SE)
                {
                    continue;
                }
                plan.Lineas.Add(new LineaPlanAsesor
                {
                    Usuario = ReglaPuntosAsesor.UsuarioLibro(v.Usuario),
                    Clave = ClaveAcierto(pr.Id),
                    Concepto = ConceptosPuntosAsesor.ACIERTO,
                    Puntos = ReglaVotacionCriterio.Acierta(voto, nuevoEstado) ? ReglaPuntosAsesor.PUNTOS_ACIERTO : 0
                });
            }

            CriterioPropuestoAsesorDTO redaccion = plan.Redaccion ?? pr.Criterio();
            if (nuevoEstado == EstadosPropuestaAsesor.ACEPTADA)
            {
                foreach (string autor in autores.OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
                {
                    plan.Lineas.Add(new LineaPlanAsesor
                    {
                        Usuario = autor,
                        Clave = ClaveCriterio(pr.Id),
                        Concepto = ConceptosPuntosAsesor.CRITERIO,
                        Puntos = ReglaPuntosAsesor.PUNTOS_CRITERIO,
                        Mensaje = pr.Mensaje,
                        SoloSiNoExiste = true
                    });
                }
                if (string.IsNullOrWhiteSpace(pr.CriterioClave) || e.CriterioActivo == null)
                {
                    plan.AccionCriterio = AccionCriterioAsesor.Crear;
                    plan.CriterioClave = string.IsNullOrWhiteSpace(pr.CriterioClave) ? SiguienteClave(e.ClavesJ) : pr.CriterioClave.Trim();
                }
                else if (e.CriterioActivo == false)
                {
                    plan.AccionCriterio = AccionCriterioAsesor.Activar;
                    plan.CriterioClave = pr.CriterioClave.Trim();
                }
                else if (plan.Redaccion != null)
                {
                    plan.AccionCriterio = AccionCriterioAsesor.Actualizar;
                    plan.CriterioClave = pr.CriterioClave.Trim();
                }
                else
                {
                    plan.CriterioClave = pr.CriterioClave.Trim();
                }
                if (plan.AccionCriterio != AccionCriterioAsesor.Nada)
                {
                    plan.DatosCriterio = datos?.Invoke(redaccion, decididaPor);
                }
            }
            else if (nuevoEstado == EstadosPropuestaAsesor.RECHAZADA && !string.IsNullOrWhiteSpace(pr.CriterioClave))
            {
                plan.CriterioClave = pr.CriterioClave.Trim();
                if (e.CriterioActivo == true)
                {
                    plan.AccionCriterio = AccionCriterioAsesor.Desactivar;
                }
            }
            return plan;
        }
    }
}
