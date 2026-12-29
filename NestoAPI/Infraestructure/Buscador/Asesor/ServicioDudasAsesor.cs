using Hangfire;
using NestoAPI.Controllers;
using NestoAPI.Infraestructure.Agencias.RepartoPropio;
using NestoAPI.Infraestructure.Notificaciones;
using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.Buscador.Asesor
{
    /// <summary>
    /// Las dudas técnicas para formadoras (Carlos 29/12/26; docs/claude/buscador.md): la supervisión crea una con los dos criterios que se
    /// contradicen, las formadoras contestan y <see cref="ReglaDudaTecnica"/> dice qué cambia. No llama a ningún modelo para redactar.
    /// </summary>
    public class ServicioDudasAsesor
    {
        public const int MAXIMO_LISTA = 500;
        public const string MENSAJE_FALTA_A = "Diga de qué criterio es la duda (CriterioA).";
        public const string MENSAJE_MISMO = "Los dos criterios son el mismo.";
        public const string MENSAJE_PREGUNTA = "Escriba la pregunta para las formadoras (1.000 caracteres como mucho).";
        public const string MENSAJE_YA_EXISTE = "Ya hay una duda sin decidir con esos criterios.";
        public const string AVISO_APAGADO = "No hay formadoras (Buscador.Asesor.Dudas.Formadoras): la duda queda guardada, pero no la ve nadie.";

        private readonly IRepositorioDudasAsesor dudas;
        private readonly IRepositorioGestionAsesor gestion;
        private readonly IParametrosAsesor parametros;
        private readonly IProgramadorDudasAsesor programador;
        private readonly Func<Task> trasCambioCriterio;
        private readonly Func<DateTime> ahora;
        private readonly Action<Exception> registrar;

        /// <param name="trasCambioCriterio">Recalcular vectores y recargar el catálogo (<see cref="ServicioGestionAsesor.TrasCambioCriterio"/>).</param>
        public ServicioDudasAsesor(IRepositorioDudasAsesor dudas, IRepositorioGestionAsesor gestion, IParametrosAsesor parametros,
            IProgramadorDudasAsesor programador, Func<Task> trasCambioCriterio, Func<DateTime> ahora = null, Action<Exception> registrar = null)
        {
            this.dudas = dudas ?? throw new ArgumentNullException(nameof(dudas));
            this.gestion = gestion ?? throw new ArgumentNullException(nameof(gestion));
            this.parametros = parametros;
            this.programador = programador;
            this.trasCambioCriterio = trasCambioCriterio;
            this.ahora = ahora ?? (() => DateTime.Now);
            this.registrar = registrar ?? (ex => ElmahHelper.Log(ex, "Sistema (asesor)"));
        }

        private ParametrosDudasAsesor Parametros() => parametros?.Dudas() ?? new ParametrosDudasAsesor();

        private async Task<CriterioLeidoAsesor> Criterio(string clave)
        {
            CriterioLeidoAsesor c = await gestion.LeerCriterioAsync(clave).ConfigureAwait(false)
                ?? throw new AsesorNoEncontradoException($"No se encuentra el criterio {clave}.");
            if (!c.Activo)
            {
                throw new AsesorPeticionInvalidaException($"El criterio {c.Clave} ya está desactivado: no hace falta preguntar por él.");
            }
            return c;
        }

        public async Task<ResultadoCrearDudaTecnicaDTO> CrearAsync(PeticionCrearDudaTecnicaDTO peticion, string usuario)
        {
            string a = peticion?.CriterioA?.Trim();
            string b = string.IsNullOrWhiteSpace(peticion?.CriterioB) ? null : peticion.CriterioB.Trim();
            string pregunta = peticion?.Pregunta?.Trim();
            if (string.IsNullOrEmpty(a))
            {
                throw new AsesorPeticionInvalidaException(MENSAJE_FALTA_A);
            }
            if (string.Equals(a, b, StringComparison.OrdinalIgnoreCase))
            {
                throw new AsesorPeticionInvalidaException(MENSAJE_MISMO);
            }
            if (string.IsNullOrEmpty(pregunta) || pregunta.Length > ReglaDudaTecnica.LARGO_PREGUNTA)
            {
                throw new AsesorPeticionInvalidaException(MENSAJE_PREGUNTA);
            }
            CriterioLeidoAsesor ca = await Criterio(a).ConfigureAwait(false);
            CriterioLeidoAsesor cb = b == null ? null : await Criterio(b).ConfigureAwait(false);
            string Autor(CriterioLeidoAsesor c)
            {
                string autores = string.Join(", ", ReglaTextoCriterioDuda.Autores(c));
                return autores.Length == 0 ? null : autores;
            }
            int id = await dudas.CrearAsync(new DudaTecnicaNueva
            {
                ClaveA = ca.Clave,
                ClaveB = cb?.Clave,
                Pregunta = pregunta,
                OrigenA = ca.Origen,
                FuenteA = ReglaTextoCriterioDuda.Fuente(ca),
                AutorA = Autor(ca),
                OrigenB = cb?.Origen,
                FuenteB = ReglaTextoCriterioDuda.Fuente(cb),
                AutorB = Autor(cb),
                UsuarioAlta = ReglaPuntosAsesor.UsuarioLibro(usuario)
            }).ConfigureAwait(false) ?? throw new AsesorConflictoException(ReglaDudaTecnica.CODIGO_YA_EXISTE, MENSAJE_YA_EXISTE);

            ResultadoCrearDudaTecnicaDTO r = new ResultadoCrearDudaTecnicaDTO { Id = id, Formadoras = Parametros().Todas() };
            if (r.Formadoras.Count == 0)
            {
                r.Avisos.Add(AVISO_APAGADO);
            }
            Avisar(r.Formadoras.Select(f => new AvisoDudaTecnica
            {
                Usuario = f,
                Titulo = ReglaDudaTecnica.TITULO_NUEVA,
                Cuerpo = $"«{pregunta}» La tiene en el asesor, en la carta «Duda técnica». Su respuesta puede anular un criterio: conteste solo si está segura."
            }));
            return r;
        }

        public async Task<List<DudaTecnicaSupervisionDTO>> ListaAsync(string estado)
        {
            string e = null;
            if (!string.IsNullOrWhiteSpace(estado) && !string.Equals(estado.Trim(), "Todas", StringComparison.OrdinalIgnoreCase))
            {
                e = EstadosDudaTecnica.Normalizar(estado) ?? throw new AsesorPeticionInvalidaException("El estado tiene que ser Pendiente, Decidida, EnDesacuerdo o Todas.");
            }
            return (await dudas.LeerAsync(false, e, MAXIMO_LISTA).ConfigureAwait(false)).Select(d => new DudaTecnicaSupervisionDTO
            {
                Id = d.Id,
                Pregunta = d.Pregunta,
                CriterioA = ReglaTextoCriterioDuda.Leer(d.A),
                CriterioB = ReglaTextoCriterioDuda.Leer(d.B),
                Estado = d.Estado,
                Decision = d.Decision,
                Explicacion = d.Explicacion,
                DecididaPor = d.DecididaPor,
                EsFinal = d.EsFinal,
                Decidida = d.Decidida,
                CriterioNuevo = d.CriterioNuevo,
                UsuarioAlta = d.UsuarioAlta,
                FechaAlta = d.FechaAlta,
                Respuestas = d.Respuestas
            }).ToList();
        }

        private async Task<List<DudaTecnicaLeida>> LasQueLeTocan(string usuario, ParametrosDudasAsesor p) =>
            (await dudas.LeerAsync(true, null, MAXIMO_LISTA).ConfigureAwait(false)).Where(d => ReglaDudaTecnica.LeToca(d, usuario, p)).ToList();

        /// <summary>Las que tiene que contestar: primero las que esperan su decisión final, luego las que no ha contestado nadie, y las más antiguas antes.</summary>
        public async Task<List<CartaDudaTecnicaDTO>> PendientesAsync(string usuario)
        {
            ParametrosDudasAsesor p = Parametros();
            bool decide = p.EsDecisora(usuario);
            return (await LasQueLeTocan(usuario, p).ConfigureAwait(false))
                .OrderBy(d => d.Estado == EstadosDudaTecnica.EN_DESACUERDO ? 0 : d.Estado == EstadosDudaTecnica.PENDIENTE ? 1 : 2).ThenBy(d => d.Id)
                .Select(d => new CartaDudaTecnicaDTO
                {
                    Id = d.Id,
                    Pregunta = d.Pregunta,
                    CriterioA = ReglaTextoCriterioDuda.Leer(d.A),
                    CriterioB = ReglaTextoCriterioDuda.Leer(d.B),
                    Estado = decide ? d.Estado : EstadosDudaTecnica.PENDIENTE,
                    Fecha = d.FechaAlta,
                    Decide = decide,
                    Respuestas = decide ? d.Respuestas : new List<RespuestaDadaDudaTecnicaDTO>(),
                    PuntosPosibles = p.PuntosResolver
                }).ToList();
        }

        /// <summary>Si es formadora y cuántas tiene (para saber si se enseña la carta). Quien no lo es no lee ninguna tabla.</summary>
        public async Task<SoyFormadoraAsesorDTO> SoyFormadoraAsync(string usuario)
        {
            ParametrosDudasAsesor p = Parametros();
            return !p.EsFormadora(usuario) ? new SoyFormadoraAsesorDTO() : new SoyFormadoraAsesorDTO
            {
                EsFormadora = true,
                Decide = p.EsDecisora(usuario),
                Pendientes = (await LasQueLeTocan(usuario, p).ConfigureAwait(false)).Count
            };
        }

        public async Task<ResultadoRespuestaDudaTecnicaDTO> ContestarAsync(int id, string usuario, PeticionRespuestaDudaTecnicaDTO peticion)
        {
            ParametrosDudasAsesor p = Parametros();
            string libro = ReglaPuntosAsesor.UsuarioLibro(usuario);
            DateTime momento = ahora();
            ResultadoEscrituraDudaTecnica r = await dudas.ContestarAsync(id, libro, e => ReglaDudaTecnica.Planificar(e, libro, peticion, p, momento))
                .ConfigureAwait(false);
            // Ya está confirmado: nada de lo que viene puede hacer fallar la respuesta
            Avisar(r.Plan.Avisos);
            if (r.Plan.Criterios.Count > 0 && trasCambioCriterio != null)
            {
                try
                {
                    await trasCambioCriterio().ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    registrar(new Exception($"[Buscador asesor] No se ha podido recargar el asesor tras la duda {id}: {ex.Message}", ex));
                }
            }
            return new ResultadoRespuestaDudaTecnicaDTO
            {
                Duda = id,
                Estado = r.Plan.Duda.Estado,
                Aplicada = r.Plan.Aplicada,
                Texto = r.Plan.Texto,
                Puntos = new PuntosPreguntaAsesorDTO { Ganados = r.Plan.PuntosGanados, Total = r.Total }
            };
        }

        private void Avisar(IEnumerable<AvisoDudaTecnica> avisos)
        {
            foreach (AvisoDudaTecnica a in avisos.Where(x => !string.IsNullOrWhiteSpace(x.Usuario)))
            {
                try
                {
                    programador?.EncolarAviso(a.Usuario, a.Titulo, a.Cuerpo);
                }
                catch (Exception ex)
                {
                    registrar(new Exception($"[Buscador asesor] No se ha podido encolar el aviso de una duda técnica a {a.Usuario}: {ex.Message}", ex));
                }
            }
        }
    }

    /// <summary>Las campanas de las dudas, por Hangfire (sustituible en los tests).</summary>
    public interface IProgramadorDudasAsesor
    {
        void EncolarAviso(string usuario, string titulo, string cuerpo);
    }

    public class ProgramadorDudasAsesorHangfire : IProgramadorDudasAsesor
    {
        public void EncolarAviso(string usuario, string titulo, string cuerpo) => BackgroundJob.Enqueue(() => DudasAsesorJobsService.Avisar(usuario, titulo, cuerpo));
    }

    public static class DudasAsesorJobsService
    {
        /// <summary>Una campana de Nesto a una persona (un job por persona: si falla, se reintenta solo la suya).</summary>
        [AutomaticRetry(Attempts = 3, OnAttemptsExceeded = AttemptsExceededAction.Delete)]
        public static Task Avisar(string usuario, string titulo, string cuerpo) =>
            new ServicioNotificacionesPush().GuardarEnBuzonDeUsuario(AvisosFurgonetaSinDescargar.ConDominio(usuario), Constantes.Aplicaciones.NESTO, Componer(titulo, cuerpo));

        internal static NotificacionPushDTO Componer(string titulo, string cuerpo) => new NotificacionPushDTO
        {
            Titulo = titulo,
            Cuerpo = cuerpo,
            Tipo = NotificacionesController.TIPO_AVISO_NESTO,
            Datos = new Dictionary<string, string> { ["tipo"] = NotificacionesController.TIPO_AVISO_NESTO }
        };
    }
}
