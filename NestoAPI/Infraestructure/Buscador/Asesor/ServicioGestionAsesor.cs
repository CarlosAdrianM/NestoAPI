using Hangfire;
using NestoAPI.Infraestructure.Clientes.Embudo;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.Buscador.Asesor
{
    /// <summary>
    /// Las propuestas de criterio por votos, el trivial de la espera y la supervisión del asesor (18/12/26; docs/claude/buscador.md).
    /// Lo que dicen los jugadores al valorar se agrupa en propuestas (<see cref="ReglaAportacionesAsesor"/>), un job las redacta con el modelo
    /// (texto CRITERIO), los demás las votan (<see cref="ReglaVotacionCriterio"/>) y al aceptarse nace el criterio J{n} por EL núcleo
    /// <see cref="ReglaDecisionPropuestaAsesor"/>, el mismo que usa el «forzar» de Dirección e Informática.
    /// </summary>
    public class ServicioGestionAsesor
    {
        public const string MENSAJE_NO_ENCONTRADA = "No se encuentra esa propuesta.";
        public const string MENSAJE_SIN_TEXTO_CRITERIO = "Falta el texto CRITERIO del asesor: impórtelo antes de redactar propuestas.";
        public const string MENSAJE_TOPE_GASTO = "El asesor ha llegado al gasto máximo de hoy. Mañana volverá a estar disponible.";
        public const string MENSAJE_MOTIVO = "Escriba el motivo.";
        public const string MENSAJE_SOLO_JUEGO = "Solo se pueden cambiar aquí los criterios que nacen del juego.";
        public const string MENSAJE_CRITERIO_NO_ENCONTRADO = "No se encuentra ese criterio.";
        public const string CONCEPTO_GASTO_REDACTAR = "Redactar";
        public const string CONCEPTO_GASTO_PROBAR = "Probar";
        public const int MAXIMO_INTENTOS = 10;
        public const int MAXIMO_REDACTAR_POR_PASADA = 20;
        public const int DIAS_REPASO = 3;
        public const int MAXIMO_MENSAJES_REPASO = 200;
        public const int MAXIMO_RETOS = 500;
        public const int LARGO_RESUMEN = 200;
        public const int MAXIMO_FUERA_MARCADOR = 50;

        private readonly IRepositorioAsesor repositorio;
        private readonly IRepositorioJuegoAsesor juego;
        private readonly IRepositorioGestionAsesor gestion;
        private readonly IProveedorCatalogoAsesor catalogo;
        private readonly IClienteIaAsesor ia;
        private readonly IParametrosAsesor parametros;
        private readonly TarjetasAsesor tarjetas;
        private readonly IParametrosEmbudoDiario escritura;
        private readonly Func<ServicioAsesorBuscador> asesor;
        private readonly Func<ServicioVectoresAsesor> vectores;
        private readonly IProgramadorGestionAsesor programador;
        private readonly Func<DateTime> ahora;
        private readonly Action<Exception> registrar;

        public ServicioGestionAsesor(IRepositorioAsesor repositorio, IRepositorioJuegoAsesor juego, IRepositorioGestionAsesor gestion,
            IProveedorCatalogoAsesor catalogo, IClienteIaAsesor ia, IParametrosAsesor parametros, TarjetasAsesor tarjetas = null,
            IParametrosEmbudoDiario escritura = null, Func<ServicioAsesorBuscador> asesor = null, Func<ServicioVectoresAsesor> vectores = null,
            IProgramadorGestionAsesor programador = null, Func<DateTime> ahora = null, Action<Exception> registrar = null)
        {
            this.repositorio = repositorio ?? throw new ArgumentNullException(nameof(repositorio));
            this.juego = juego ?? throw new ArgumentNullException(nameof(juego));
            this.gestion = gestion ?? throw new ArgumentNullException(nameof(gestion));
            this.catalogo = catalogo;
            this.ia = ia;
            this.parametros = parametros;
            this.tarjetas = tarjetas ?? new TarjetasAsesor(null, null, null);
            this.escritura = escritura;
            this.asesor = asesor;
            this.vectores = vectores;
            this.programador = programador;
            this.ahora = ahora ?? (() => DateTime.Now);
            this.registrar = registrar ?? (ex => ElmahHelper.Log(ex, "Sistema (asesor)"));
        }

        private ParametrosVotacionAsesor Votacion() => parametros?.Votacion() ?? new ParametrosVotacionAsesor();

        private async Task<CatalogoAsesor> Catalogo()
        {
            if (catalogo == null)
            {
                return null;
            }
            try
            {
                return await catalogo.ObtenerAsync().ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is AsesorSinDatosException || ex is AsesorSinTablasException)
            {
                return catalogo.Actual;
            }
        }

        // ============================================================================================ Propuestas: nacer y redactar

        /// <summary>Enlaza lo que se ha dicho al valorar un mensaje a sus propuestas. Devuelve las que siguen sin redactar.</summary>
        public async Task<List<int>> ProponerDeMensajeAsync(int mensaje)
        {
            MensajeJuegoAsesor m = await juego.LeerMensajeAsync(mensaje).ConfigureAwait(false);
            if (m == null || !string.IsNullOrWhiteSpace(m.Cliente))
            {
                return new List<int>();
            }
            List<string> opciones = RespuestaGuardadaAsesor.Opciones(m.Respuesta);
            List<ValoracionLeidaAsesor> valoraciones = await gestion.LeerValoracionesAsync(mensaje).ConfigureAwait(false);
            DateTime fecha = ahora();
            List<AportacionAsesor> aportaciones = valoraciones
                .SelectMany(v => ReglaAportacionesAsesor.De(mensaje, v.Usuario, v.Valoracion, opciones, fecha))
                .ToList();
            if (aportaciones.Count == 0)
            {
                return new List<int>();
            }
            return await gestion.EnlazarAportacionesAsync(mensaje, aportaciones).ConfigureAwait(false);
        }

        /// <summary>Lo anterior de la charla (si la pregunta era una continuación), como «Persona: … / Asesora: …».</summary>
        private async Task<List<MensajeHistorialAsesor>> HistorialAntes(MensajeJuegoAsesor m)
        {
            if (m == null || !m.EsContinuacion)
            {
                return new List<MensajeHistorialAsesor>();
            }
            return Anteriores(m, await repositorio.LeerHistorialAsync(m.Charla).ConfigureAwait(false));
        }

        /// <summary>De los mensajes de la charla, los anteriores a <paramref name="m"/> (vacío si no es una continuación).</summary>
        internal static List<MensajeHistorialAsesor> Anteriores(MensajeJuegoAsesor m, IEnumerable<MensajeHistorialAsesor> charla)
        {
            if (m == null || !m.EsContinuacion || charla == null)
            {
                return new List<MensajeHistorialAsesor>();
            }
            return charla.Where(x => x.Id < m.Id).OrderBy(x => x.Id).ToList();
        }

        /// <summary>«Antes» (carta y supervisión): lo anterior de la charla como «Persona: … / Asesora: …»; null si no hay.</summary>
        internal static string TextoAntes(List<MensajeHistorialAsesor> anteriores)
        {
            List<string> h = ServicioAsesorBuscador.Historial(anteriores ?? new List<MensajeHistorialAsesor>());
            return h.Count == 0 ? null : string.Join("\n", h);
        }

        private async Task<string> Antes(MensajeJuegoAsesor m) => TextoAntes(await HistorialAntes(m).ConfigureAwait(false));

        /// <summary>
        /// Redacta una propuesta con el modelo (texto CRITERIO). Desde el job (<paramref name="desdeJob"/>) nunca lanza: sin el texto o con el
        /// tope del gasto alcanzado la deja para luego, y un fallo del modelo se apunta en la propuesta. A mano, lanza (409, 429 o 503).
        /// </summary>
        public async Task<ResultadoRedactarAsesorDTO> RedactarAsync(int id, string usuario, bool ensayo, bool desdeJob)
        {
            PropuestaConMensajeAsesor pm = await gestion.LeerPropuestaAsync(id).ConfigureAwait(false);
            if (pm == null)
            {
                throw new AsesorNoEncontradoException(MENSAJE_NO_ENCONTRADA);
            }
            if (EstadosPropuestaAsesor.EstaDecidida(pm.Propuesta.Estado))
            {
                if (desdeJob)
                {
                    return null;
                }
                throw new AsesorConflictoException(AsesorConflictoException.PROPUESTA_DECIDIDA, ReglaDecisionPropuestaAsesor.MENSAJE_DECIDIDA);
            }
            CatalogoAsesor cat = await Catalogo().ConfigureAwait(false);
            string instrucciones = cat?.Texto(TextosAsesor.CRITERIO);
            if (string.IsNullOrWhiteSpace(instrucciones))
            {
                if (desdeJob)
                {
                    return null;
                }
                throw new AsesorConflictoException(AsesorConflictoException.SIN_TEXTO_CRITERIO, MENSAJE_SIN_TEXTO_CRITERIO);
            }
            if (await repositorio.GastoHoyAsync().ConfigureAwait(false) >= (parametros?.GastoDiaUsd() ?? ReglaPermisosAsesor.GASTO_DIA_POR_DEFECTO))
            {
                if (desdeJob)
                {
                    return null;
                }
                throw new AsesorTopeException(MENSAJE_TOPE_GASTO);
            }

            RespuestaPreguntarAsesorDTO respuesta = RespuestaGuardadaAsesor.Leer(pm.Mensaje.Respuesta);
            Dictionary<string, ProductoLeidoAsesor> nombres = await gestion.LeerProductosAsync(
                pm.Aportaciones.Where(a => a.Producto != null).Select(a => a.Producto).ToList()).ConfigureAwait(false);
            string mensajeModelo = ReglaCriterioJuego.MensajeRedactar(pm.Mensaje.Pregunta, await Antes(pm.Mensaje).ConfigureAwait(false), respuesta,
                pm.Aportaciones, nombres);
            string modelo = parametros?.Modelo() ?? ReglaPermisosAsesor.MODELO_POR_DEFECTO;
            List<string> avisos = new List<string>();
            CriterioPropuestoAsesorDTO borrador;
            try
            {
                RespuestaChatIa r = await ia.ChatJsonAsync(modelo, instrucciones, mensajeModelo, ReglaCriterioJuego.TOKENS_REDACTAR).ConfigureAwait(false);
                await Gasto(CONCEPTO_GASTO_REDACTAR, usuario, id, modelo, r).ConfigureAwait(false);
                JObject j = Json(r?.Contenido) ?? throw new AsesorIaException("La redacción no es un JSON.");
                Dictionary<string, ProductoLeidoAsesor> leidos = await gestion.LeerProductosAsync(ReglaCriterioJuego.ReferenciasBorrador(j)).ConfigureAwait(false);
                borrador = ReglaCriterioJuego.LeerBorrador(j, leidos, avisos) ?? throw new AsesorIaException("La redacción no trae texto.");
            }
            catch (AsesorIaException ex)
            {
                if (!ensayo)
                {
                    await gestion.GuardarRedaccionAsync(id, null, false, null, ex.Message).ConfigureAwait(false);
                }
                if (desdeJob)
                {
                    return null;
                }
                throw;
            }
            borrador.Seguridad = ReglaCriterioJuego.EsSeguridad(pm.Propuesta.Tipo, borrador, pm.Mensaje.Pregunta, cat.Texto(TextosAsesor.MEDICACION));
            if (!ensayo)
            {
                await gestion.GuardarRedaccionAsync(id, borrador, borrador.Seguridad, modelo, null).ConfigureAwait(false);
            }
            else
            {
                avisos.Add("Ensayo: no se ha guardado nada.");
            }
            return new ResultadoRedactarAsesorDTO { Ensayo = ensayo, Propuesta = id, Criterio = borrador, Avisos = avisos };
        }

        private static JObject Json(string s)
        {
            if (string.IsNullOrWhiteSpace(s))
            {
                return null;
            }
            try
            {
                return JObject.Parse(s);
            }
            catch (JsonException)
            {
                return null;
            }
        }

        private async Task Gasto(string concepto, string usuario, int? referencia, string modelo, RespuestaChatIa r)
        {
            if (r == null)
            {
                return;
            }
            try
            {
                await gestion.GuardarGastoAsync(concepto, usuario ?? "Sistema", referencia, modelo, r.TokensEntrada, r.TokensSalida,
                    PreciosIaAsesor.Chat(modelo, r.TokensEntrada, r.TokensSalida)).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                registrar(new Exception("[Buscador asesor] No se ha podido apuntar el gasto de " + concepto + ": " + ex.Message, ex));
            }
        }

        /// <summary>El job tras una valoración: las propuestas de ese mensaje y su redacción. Nunca lanza.</summary>
        public async Task ProponerYRedactarAsync(int mensaje)
        {
            try
            {
                foreach (int id in await ProponerDeMensajeAsync(mensaje).ConfigureAwait(false))
                {
                    await RedactarAsync(id, null, false, true).ConfigureAwait(false);
                }
            }
            catch (AsesorGestionSinTablasException)
            {
                // Sin el script: nada
            }
            catch (Exception ex)
            {
                registrar(new Exception($"[Buscador asesor] Propuestas del mensaje {mensaje}: {ex.Message}", ex));
            }
        }

        /// <summary>El job de cada hora: las valoraciones de los últimos días que no tienen propuesta y las que siguen sin redactar. Nunca lanza.</summary>
        public async Task RepasarAsync()
        {
            try
            {
                foreach (int mensaje in await gestion.LeerMensajesValoradosAsync(ahora().Date.AddDays(-DIAS_REPASO), MAXIMO_MENSAJES_REPASO).ConfigureAwait(false))
                {
                    await ProponerDeMensajeAsync(mensaje).ConfigureAwait(false);
                }
                foreach (int id in await gestion.LeerParaRedactarAsync(MAXIMO_REDACTAR_POR_PASADA, MAXIMO_INTENTOS).ConfigureAwait(false))
                {
                    if (await RedactarAsync(id, null, false, true).ConfigureAwait(false) == null
                        && await repositorio.GastoHoyAsync().ConfigureAwait(false) >= (parametros?.GastoDiaUsd() ?? ReglaPermisosAsesor.GASTO_DIA_POR_DEFECTO))
                    {
                        break;
                    }
                }
            }
            catch (AsesorGestionSinTablasException)
            {
                // Sin el script: nada
            }
            catch (Exception ex)
            {
                registrar(new Exception("[Buscador asesor] Repaso de propuestas: " + ex.Message, ex));
            }
        }

        // ============================================================================================ Validar (la carta) y votar

        /// <summary>Primero las que están más cerca de decidirse; luego las más antiguas.</summary>
        internal static List<CandidataValidacionAsesor> Ordenar(IEnumerable<CandidataValidacionAsesor> candidatas, ParametrosVotacionAsesor p) =>
            (candidatas ?? Enumerable.Empty<CandidataValidacionAsesor>())
                .OrderBy(c => ReglaVotacionCriterio.Faltan(c.Autores + c.Si, c.No, c.Seguridad, p) ?? int.MaxValue)
                .ThenBy(c => c.Fecha)
                .ThenBy(c => c.Propuesta)
                .ToList();

        /// <summary>La carta de hoy (estable) o, con <paramref name="otra"/>, una que no haya visto hoy; null si no hay.</summary>
        public async Task<CartaValidacionAsesorDTO> SiguienteAsync(string usuario, bool otra)
        {
            string libro = ReglaPuntosAsesor.UsuarioLibro(usuario);
            DateTime hoy = ahora().Date;
            List<CandidataValidacionAsesor> lista = Ordenar(await gestion.LeerCandidatasAsync(libro, hoy, false).ConfigureAwait(false), Votacion());
            if (lista.Count == 0)
            {
                return null;
            }
            CandidataValidacionAsesor elegida = otra
                ? lista.FirstOrDefault(c => !c.VistaHoy) ?? lista[0]
                : lista.FirstOrDefault(c => c.VistaHoy) ?? lista[0];
            await gestion.MarcarVistaAsync(libro, hoy, elegida.Propuesta).ConfigureAwait(false);
            PropuestaConMensajeAsesor pm = await gestion.LeerPropuestaAsync(elegida.Propuesta).ConfigureAwait(false);
            if (pm == null)
            {
                return null;
            }
            CatalogoAsesor cat = await Catalogo().ConfigureAwait(false);
            RespuestaPreguntarAsesorDTO r = RespuestaGuardadaAsesor.Leer(pm.Mensaje.Respuesta);
            RespuestaCartaAsesorDTO respuesta = new RespuestaCartaAsesorDTO
            {
                Tipo = r.Tipo,
                Aviso = r.Aviso,
                Respuesta = r.Respuesta,
                PreguntaClave = r.PreguntaClave,
                Opciones = r.Opciones ?? new List<OpcionAsesorDTO>(),
                SegunRespuesta = r.SegunRespuesta ?? new List<SegunRespuestaAsesorDTO>(),
                Nombrados = r.Nombrados ?? new List<NombradoAsesorDTO>()
            };
            AfirmacionAsesorDTO afirmacion = Afirmacion(pm.Propuesta);
            await tarjetas.Completar(cat, respuesta.Opciones.Cast<ITarjetaAsesor>().Concat(respuesta.SegunRespuesta).Concat(respuesta.Nombrados)
                .Concat(afirmacion.Productos), true, true).ConfigureAwait(false);
            return new CartaValidacionAsesorDTO
            {
                Propuesta = pm.Propuesta.Id,
                Pregunta = pm.Mensaje.Pregunta,
                Antes = await Antes(pm.Mensaje).ConfigureAwait(false),
                Respuesta = respuesta,
                Afirmacion = afirmacion,
                PuntosPosibles = ReglaPuntosAsesor.PUNTOS_VALIDAR + ReglaPuntosAsesor.PUNTOS_ACIERTO
            };
        }

        private static AfirmacionAsesorDTO Afirmacion(PropuestaLeidaAsesor p)
        {
            CriterioPropuestoAsesorDTO c = p.Criterio() ?? new CriterioPropuestoAsesorDTO();
            return new AfirmacionAsesorDTO
            {
                Texto = c.Texto,
                Seguridad = p.Seguridad,
                Aviso = c.Aviso,
                Productos = (c.Productos ?? new List<ProductoCriterioAsesorDTO>())
                    .Select(x => new ProductoAfirmacionAsesorDTO { Producto = x.Producto, Nombre = x.Nombre, Sentido = x.Sentido }).ToList()
            };
        }

        public async Task<CuantasAsesorDTO> CuantasAsync(string usuario)
        {
            try
            {
                return new CuantasAsesorDTO { Cuantas = await gestion.ContarPendientesAsync(ReglaPuntosAsesor.UsuarioLibro(usuario)).ConfigureAwait(false) };
            }
            catch (AsesorGestionSinTablasException)
            {
                return new CuantasAsesorDTO { Cuantas = 0 };
            }
        }

        /// <summary>
        /// Votar una propuesta (desde la carta o desde el trivial). Por EL núcleo, en una transacción; tras confirmar, si nace o cambia un
        /// criterio, su vector y la recarga del catálogo (Hangfire si fallan). Desde el trivial, sin estado (no se sabe si era de control).
        /// </summary>
        public async Task<RespuestaVotoAsesorDTO> VotarAsync(int id, string usuario, PeticionVotoAsesorDTO peticion)
        {
            if (VotosAsesor.Normalizar(peticion?.Voto) == null)
            {
                throw new AsesorPeticionInvalidaException(ReglaDecisionPropuestaAsesor.MENSAJE_VOTO);
            }
            if ((peticion.Motivo?.Trim().Length ?? 0) > ReglaDecisionPropuestaAsesor.LARGO_MOTIVO)
            {
                throw new AsesorPeticionInvalidaException($"El motivo tiene más de {ReglaDecisionPropuestaAsesor.LARGO_MOTIVO} caracteres.");
            }
            bool trivial = string.Equals(peticion.Origen?.Trim(), PeticionVotoAsesorDTO.ORIGEN_TRIVIAL, StringComparison.OrdinalIgnoreCase);
            string libro = ReglaPuntosAsesor.UsuarioLibro(usuario);
            DateTime momento = ahora();
            ParametrosVotacionAsesor p = Votacion();
            CatalogoAsesor cat = await Catalogo().ConfigureAwait(false);
            AccionPropuestaAsesor accion = new AccionPropuestaAsesor
            {
                Usuario = libro,
                Voto = peticion.Voto,
                Motivo = peticion.Motivo,
                Origen = trivial ? PeticionVotoAsesorDTO.ORIGEN_TRIVIAL : PeticionVotoAsesorDTO.ORIGEN_VALIDACION,
                Ahora = momento
            };
            ResultadoDecisionAsesor r = await gestion.DecidirAsync(id, libro, momento.Date,
                e => ReglaDecisionPropuestaAsesor.Planificar(e, accion, p, (red, por) => DatosCriterio(red, e, por, cat, momento)), false).ConfigureAwait(false);
            await TrasDecidir(r.Plan).ConfigureAwait(false);
            int ganados = Math.Max(0, r.TotalDespues - r.TotalAntes);
            RespuestaVotoAsesorDTO dto = new RespuestaVotoAsesorDTO
            {
                Propuesta = id,
                Puntos = new PuntosPreguntaAsesorDTO { Ganados = ganados, Total = r.TotalDespues }
            };
            if (trivial)
            {
                dto.Estado = null;
                dto.Texto = ganados > 0 ? string.Format(CultureInfo.InvariantCulture, RespuestaVotoAsesorDTO.TEXTO_TRIVIAL_PUNTOS, ganados) : RespuestaVotoAsesorDTO.TEXTO_TRIVIAL;
            }
            else
            {
                dto.Estado = r.Plan.Estado;
                dto.Texto = r.Plan.Estado == EstadosPropuestaAsesor.ACEPTADA && r.Plan.CambiaEstado ? RespuestaVotoAsesorDTO.TEXTO_ACEPTADA
                    : r.Plan.Estado == EstadosPropuestaAsesor.RECHAZADA && r.Plan.CambiaEstado ? RespuestaVotoAsesorDTO.TEXTO_RECHAZADA
                    : RespuestaVotoAsesorDTO.TEXTO_EN_VOTACION;
            }
            return dto;
        }

        /// <summary>Los Datos del criterio con la forma de uno de persona (ver <see cref="ReglaCriterioJuego.Datos"/>).</summary>
        private static string DatosCriterio(CriterioPropuestoAsesorDTO redaccion, EstadoDecisionAsesor e, string decididaPor, CatalogoAsesor cat, DateTime momento)
        {
            string familia = null;
            if (redaccion?.Productos?.Count == 1 && cat != null)
            {
                familia = cat.Productos.FirstOrDefault(x => string.Equals(x.Producto, redaccion.Productos[0].Producto, StringComparison.OrdinalIgnoreCase))?.Familia;
            }
            return ReglaCriterioJuego.Datos(redaccion, e.Propuesta.Tipo, e.Autores, familia, e.Propuesta.Id, e.Propuesta.Mensaje, decididaPor, momento)
                .ToString(Formatting.None);
        }

        /// <summary>Tras confirmar: si ha nacido o cambiado un criterio, su vector y la recarga del catálogo. Nunca lanza.</summary>
        private async Task<bool> TrasDecidir(PlanDecisionAsesor plan)
        {
            if (plan == null || !plan.Decide || plan.AccionCriterio == AccionCriterioAsesor.Nada)
            {
                return false;
            }
            return await TrasCambioCriterio().ConfigureAwait(false);
        }

        /// <summary>Tras activar, desactivar o crear un criterio (también desde una duda técnica): vectores y recarga del catálogo. Nunca lanza.</summary>
        internal async Task<bool> TrasCambioCriterio()
        {
            bool calculado = false;
            try
            {
                if (vectores == null || ServicioVectoresAsesor.EnMarcha)
                {
                    programador?.EncolarVectoresConReintento();
                }
                else
                {
                    ResultadoVectoresAsesorDTO r = await vectores().RecalcularAsync().ConfigureAwait(false);
                    calculado = r != null && r.Calculados > 0;
                }
            }
            catch (Exception ex)
            {
                registrar(new Exception("[Buscador asesor] El vector del criterio nuevo se reintentará por Hangfire: " + ex.Message, ex));
                try
                {
                    programador?.EncolarVectoresConReintento();
                }
                catch (Exception ex2)
                {
                    registrar(ex2);
                }
            }
            catalogo?.Invalidar();
            return calculado;
        }

        // ============================================================================================ El trivial de la espera

        /// <summary>
        /// Si toca trivial a ese usuario ahora, lo apunta y lo devuelve; null si no toca, no hay qué preguntar o falta el script. Una
        /// lectura y, si toca, otra de la afirmación: nunca llama al modelo.
        /// </summary>
        public async Task<TrivialAsesorDTO> TrivialAsync(string usuario)
        {
            try
            {
                string libro = ReglaPuntosAsesor.UsuarioLibro(usuario);
                DateTime hoy = ahora().Date;
                ParametrosVotacionAsesor p = Votacion();
                SituacionTrivialAsesor s = await gestion.LeerSituacionTrivialAsync(usuario, libro, hoy).ConfigureAwait(false);
                if (!ReglaTrivialAsesor.Toca(s, p))
                {
                    return null;
                }
                bool control = ReglaTrivialAsesor.EsControl(s, p);
                CandidataValidacionAsesor elegida = null;
                if (control)
                {
                    elegida = ReglaTrivialAsesor.ElegirControl((await gestion.LeerCandidatasAsync(libro, hoy, true).ConfigureAwait(false)).Where(c => !c.Seguridad));
                    control = elegida != null;
                }
                if (elegida == null)
                {
                    elegida = Ordenar((await gestion.LeerCandidatasAsync(libro, hoy, false).ConfigureAwait(false)).Where(c => !c.Seguridad), p).FirstOrDefault();
                }
                if (elegida == null)
                {
                    return null;
                }
                PropuestaConMensajeAsesor pm = await gestion.LeerPropuestaAsync(elegida.Propuesta).ConfigureAwait(false);
                if (pm == null || string.IsNullOrWhiteSpace(pm.Propuesta.Texto))
                {
                    return null;
                }
                bool obligatorio = ReglaTrivialAsesor.Obligatorio(s, p);
                await gestion.CrearTrivialAsync(libro, elegida.Propuesta, control, obligatorio).ConfigureAwait(false);
                return new TrivialAsesorDTO
                {
                    Id = elegida.Propuesta,
                    Afirmacion = ReglaTrivialAsesor.Afirmacion(pm.Mensaje.Pregunta, pm.Propuesta.Texto),
                    Obligatorio = obligatorio,
                    Productos = ProductosTrivial(pm.Propuesta)
                };
            }
            catch (AsesorGestionSinTablasException)
            {
                return null;
            }
        }

        /// <summary>
        /// Los productos que nombra la afirmación del trivial: los mismos de la carta (de la redacción guardada, sin otra lectura), solo
        /// referencia, nombre y sentido; sin los que no tienen referencia ni repetidos.
        /// </summary>
        internal static List<ProductoTrivialAsesorDTO> ProductosTrivial(PropuestaLeidaAsesor p)
        {
            return (p?.Criterio()?.Productos ?? new List<ProductoCriterioAsesorDTO>())
                .Where(x => x != null && !string.IsNullOrWhiteSpace(x.Producto))
                .GroupBy(x => x.Producto.Trim(), StringComparer.OrdinalIgnoreCase)
                .Select(g => g.First())
                .Select(x => new ProductoTrivialAsesorDTO { Producto = x.Producto.Trim(), Nombre = x.Nombre?.Trim(), Sentido = x.Sentido })
                .ToList();
        }

        public async Task SaltarAsync(int id, string usuario)
        {
            await gestion.SaltarTrivialAsync(ReglaPuntosAsesor.UsuarioLibro(usuario), id).ConfigureAwait(false);
        }

        // ============================================================================================ Supervisión

        public async Task<PaginaPropuestasAsesorDTO> PropuestasAsync(FiltroPropuestasAsesor f)
        {
            ParametrosVotacionAsesor p = Votacion();
            PaginaPropuestasLeidaAsesor leida = await gestion.LeerPropuestasAsync(f).ConfigureAwait(false);
            Dictionary<string, ProductoLeidoAsesor> nombres = await gestion.LeerProductosAsync(
                leida.Filas.SelectMany(x => x.Aportaciones).Where(a => a.Producto != null).Select(a => a.Producto).Distinct(StringComparer.OrdinalIgnoreCase).ToList())
                .ConfigureAwait(false);
            PaginaPropuestasAsesorDTO r = new PaginaPropuestasAsesorDTO
            {
                Total = leida.Total,
                EnVotacion = leida.EnVotacion,
                SinRedactar = leida.SinRedactar,
                Seguridad = leida.Seguridad,
                Pagina = f.Pagina,
                Tamano = f.Tamano
            };
            foreach (PropuestaConMensajeAsesor x in leida.Filas)
            {
                PropuestaLeidaAsesor pr = x.Propuesta;
                List<VotoLeidoAsesor> votos = leida.Votos.TryGetValue(pr.Id, out List<VotoLeidoAsesor> v) ? v : new List<VotoLeidoAsesor>();
                List<string> autores = x.Aportaciones.Select(a => a.Usuario).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                ControlVotanteAsesor Control(string u) => leida.Control.TryGetValue(ReglaPuntosAsesor.UsuarioLibro(u), out ControlVotanteAsesor c) ? c : null;
                DecisionVotacionAsesor d = ReglaVotacionCriterio.Decidir(ReglaVotacionCriterio.AutoresQueCuentan(autores, p), votos, pr.Seguridad, p, u => ReglaFiabilidadVotante.Cuenta(Control(u), p));
                r.Filas.Add(new PropuestaSupervisionAsesorDTO
                {
                    Propuesta = pr.Id,
                    Estado = pr.Estado,
                    Tipo = pr.Tipo,
                    Seguridad = pr.Seguridad,
                    Mensaje = pr.Mensaje,
                    Charla = x.Mensaje.Charla,
                    FechaMensaje = x.Mensaje.Fecha,
                    PreguntadoPor = ReglaPuntosAsesor.UsuarioLibro(x.Mensaje.Usuario),
                    Pregunta = x.Mensaje.Pregunta,
                    EsContinuacion = x.Mensaje.EsContinuacion,
                    Antes = x.Mensaje.EsContinuacion && leida.Historiales != null && leida.Historiales.TryGetValue(x.Mensaje.Charla, out List<MensajeHistorialAsesor> hc)
                        ? TextoAntes(Anteriores(x.Mensaje, hc))
                        : null,
                    RespuestaResumen = Resumen(x.Mensaje.Respuesta),
                    Criterio = pr.Criterio(),
                    Aportaciones = x.Aportaciones.Select(a => new AportacionSupervisionAsesorDTO
                    {
                        Clave = a.Clave,
                        Usuario = a.Usuario,
                        Tipo = a.Tipo,
                        Producto = a.Producto,
                        NombreProducto = a.Producto != null && nombres.TryGetValue(a.Producto, out ProductoLeidoAsesor n) ? n.Nombre : null,
                        Texto = a.Texto,
                        Fecha = a.Fecha
                    }).ToList(),
                    Autores = autores,
                    Votos = votos.Select(o => new VotoSupervisionAsesorDTO
                    {
                        Usuario = o.Usuario,
                        Voto = o.Voto,
                        Motivo = o.Motivo,
                        Fecha = o.FechaModificacion,
                        EsDirectoraTecnica = ReglaVotacionCriterio.EsDirectora(p, o.Usuario),
                        Origen = o.Origen,
                        Fiabilidad = ReglaFiabilidadVotante.Supervision(Control(o.Usuario), p)
                    }).ToList(),
                    Si = d.Si,
                    No = d.No,
                    NoSe = d.NoSe,
                    FaltanParaDecidir = pr.Estado == EstadosPropuestaAsesor.EN_VOTACION ? d.FaltanParaDecidir : null,
                    SoloDirectoraTecnica = d.SoloDirectoraTecnica,
                    CriterioClave = pr.CriterioClave,
                    CriterioActivo = pr.CriterioClave != null && leida.CriteriosActivos.TryGetValue(pr.CriterioClave, out bool activo) ? activo : (bool?)null,
                    Fecha = pr.Fecha,
                    Decidida = pr.Decidida,
                    DecididaPor = pr.DecididaPor,
                    MotivoDecision = pr.MotivoDecision,
                    Intentos = pr.Intentos,
                    UltimoError = pr.UltimoError
                });
            }
            return r;
        }

        internal static string Resumen(string respuestaJson)
        {
            RespuestaPreguntarAsesorDTO r = RespuestaGuardadaAsesor.Leer(respuestaJson);
            string texto = (r.Opciones ?? new List<OpcionAsesorDTO>()).Count > 0
                ? string.Join("; ", r.Opciones.Select(o => $"{o.Nombre?.Trim()} ({o.Producto?.Trim()})"))
                : r.Respuesta ?? r.Aviso ?? r.PreguntaClave ?? string.Empty;
            return texto.Length > LARGO_RESUMEN ? texto.Substring(0, LARGO_RESUMEN - 1) + "…" : texto;
        }

        /// <summary>Comprueba una redacción de gestión y dice si es de seguridad.</summary>
        private async Task<CriterioPropuestoAsesorDTO> ValidarRedaccion(CriterioPropuestoAsesorDTO c, string tipo, string pregunta)
        {
            Dictionary<string, ProductoLeidoAsesor> leidos = await gestion.LeerProductosAsync(
                (c?.Productos ?? new List<ProductoCriterioAsesorDTO>()).Where(x => x != null).Select(x => (x.Producto ?? string.Empty).Trim()).ToList()).ConfigureAwait(false);
            CriterioPropuestoAsesorDTO limpia = ReglaCriterioJuego.Validar(c, leidos);
            CatalogoAsesor cat = await Catalogo().ConfigureAwait(false);
            limpia.Seguridad = ReglaCriterioJuego.EsSeguridad(tipo, limpia, pregunta, cat?.Texto(TextosAsesor.MEDICACION));
            return limpia;
        }

        /// <summary>Forzar aceptar o rechazar (Dirección e Informática), con rastro, por EL núcleo. Ensayo por defecto.</summary>
        public async Task<ResultadoForzarAsesorDTO> ForzarAsync(int id, string usuario, PeticionForzarAsesorDTO peticion)
        {
            string decision = string.Equals(peticion?.Decision?.Trim(), PeticionForzarAsesorDTO.ACEPTAR, StringComparison.OrdinalIgnoreCase) ? EstadosPropuestaAsesor.ACEPTADA
                : string.Equals(peticion?.Decision?.Trim(), PeticionForzarAsesorDTO.RECHAZAR, StringComparison.OrdinalIgnoreCase) ? EstadosPropuestaAsesor.RECHAZADA
                : throw new AsesorPeticionInvalidaException("La decisión tiene que ser «Aceptar» o «Rechazar».");
            if (string.IsNullOrWhiteSpace(peticion.Motivo))
            {
                throw new AsesorPeticionInvalidaException(MENSAJE_MOTIVO);
            }
            if (peticion.Motivo.Trim().Length > ReglaDecisionPropuestaAsesor.LARGO_MOTIVO)
            {
                throw new AsesorPeticionInvalidaException($"El motivo tiene más de {ReglaDecisionPropuestaAsesor.LARGO_MOTIVO} caracteres.");
            }
            CriterioPropuestoAsesorDTO redaccion = null;
            if (peticion.Criterio != null)
            {
                PropuestaConMensajeAsesor pm = await gestion.LeerPropuestaAsync(id).ConfigureAwait(false) ?? throw new AsesorNoEncontradoException(MENSAJE_NO_ENCONTRADA);
                redaccion = await ValidarRedaccion(peticion.Criterio, pm.Propuesta.Tipo, pm.Mensaje.Pregunta).ConfigureAwait(false);
            }
            string libro = ReglaPuntosAsesor.UsuarioLibro(usuario);
            DateTime momento = ahora();
            CatalogoAsesor cat = await Catalogo().ConfigureAwait(false);
            AccionPropuestaAsesor accion = new AccionPropuestaAsesor
            {
                Usuario = libro,
                Forzar = decision,
                Motivo = peticion.Motivo,
                Redaccion = redaccion,
                SeguridadRedaccion = redaccion?.Seguridad ?? false,
                Ahora = momento
            };
            ResultadoDecisionAsesor r = await gestion.DecidirAsync(id, libro, momento.Date,
                e => ReglaDecisionPropuestaAsesor.Planificar(e, accion, Votacion(), (red, por) => DatosCriterio(red, e, por, cat, momento)), peticion.Ensayo)
                .ConfigureAwait(false);
            ResultadoForzarAsesorDTO dto = new ResultadoForzarAsesorDTO
            {
                Ensayo = peticion.Ensayo,
                Propuesta = id,
                Estado = r.Plan.Estado,
                CriterioClave = r.Plan.CriterioClave,
                PuntosDados = r.Plan.Lineas.Where(l => l.Concepto == ConceptosPuntosAsesor.CRITERIO)
                    .Select(l => new PuntosDadosAsesorDTO { Usuario = l.Usuario, Puntos = l.Puntos }).ToList()
            };
            if (peticion.Ensayo)
            {
                dto.Avisos.Add("Ensayo: no se ha guardado nada.");
            }
            else
            {
                dto.VectorCalculado = await TrasDecidir(r.Plan).ConfigureAwait(false);
            }
            return dto;
        }

        /// <summary>Corregir la redacción de una propuesta sin redactar o en votación (los votos se quedan).</summary>
        public async Task<PropuestaSupervisionAsesorDTO> CorregirPropuestaAsync(int id, string usuario, PeticionCorregirCriterioAsesorDTO peticion)
        {
            if (string.IsNullOrWhiteSpace(peticion?.Motivo))
            {
                throw new AsesorPeticionInvalidaException(MENSAJE_MOTIVO);
            }
            PropuestaConMensajeAsesor pm = await gestion.LeerPropuestaAsync(id).ConfigureAwait(false) ?? throw new AsesorNoEncontradoException(MENSAJE_NO_ENCONTRADA);
            if (EstadosPropuestaAsesor.EstaDecidida(pm.Propuesta.Estado))
            {
                throw new AsesorConflictoException(AsesorConflictoException.PROPUESTA_DECIDIDA, ReglaDecisionPropuestaAsesor.MENSAJE_DECIDIDA
                    + " Corríjala al forzarla o en su criterio.");
            }
            CriterioPropuestoAsesorDTO redaccion = await ValidarRedaccion(peticion, pm.Propuesta.Tipo, pm.Mensaje.Pregunta).ConfigureAwait(false);
            if (!await gestion.GuardarRedaccionAsync(id, redaccion, redaccion.Seguridad, "Gestion:" + ReglaPuntosAsesor.UsuarioLibro(usuario), null).ConfigureAwait(false))
            {
                throw new AsesorConflictoException(AsesorConflictoException.PROPUESTA_DECIDIDA, ReglaDecisionPropuestaAsesor.MENSAJE_DECIDIDA);
            }
            PaginaPropuestasAsesorDTO pagina = await PropuestasAsync(new FiltroPropuestasAsesor
            {
                Id = id,
                Desde = new DateTime(2000, 1, 1),
                HastaExclusive = DateTime.MaxValue.Date,
                Pagina = 1,
                Tamano = 1
            }).ConfigureAwait(false);
            return pagina.Filas.FirstOrDefault();
        }

        public async Task<List<CriterioJuegoAsesorDTO>> CriteriosAsync(string origen)
        {
            if (!string.Equals((origen ?? string.Empty).Trim(), ReglaCriterioJuego.ORIGEN, StringComparison.OrdinalIgnoreCase))
            {
                throw new AsesorPeticionInvalidaException("Por ahora solo se pueden ver aquí los criterios del juego: origen=Juego.");
            }
            return (await gestion.LeerCriteriosJuegoAsync().ConfigureAwait(false))
                .Select(c => ReglaCriterioJuego.Leer(c.Clave, c.Datos, c.Activo, c.TieneVector)).ToList();
        }

        private async Task<CriterioLeidoAsesor> CriterioDelJuego(string clave)
        {
            CriterioLeidoAsesor c = await gestion.LeerCriterioAsync(clave).ConfigureAwait(false) ?? throw new AsesorNoEncontradoException(MENSAJE_CRITERIO_NO_ENCONTRADO);
            if (!string.Equals(c.Origen, ReglaCriterioJuego.ORIGEN, StringComparison.OrdinalIgnoreCase))
            {
                throw new AsesorPeticionInvalidaException(MENSAJE_SOLO_JUEGO);
            }
            return c;
        }

        public async Task<ResultadoCriterioAsesorDTO> ActivoCriterioAsync(string clave, string usuario, PeticionActivoCriterioAsesorDTO peticion)
        {
            if (peticion == null)
            {
                throw new AsesorPeticionInvalidaException("Diga si el criterio queda activo o no.");
            }
            if (!peticion.Activo && string.IsNullOrWhiteSpace(peticion.Motivo))
            {
                throw new AsesorPeticionInvalidaException(MENSAJE_MOTIVO);
            }
            // Carlos 28/12/26: desactivar (o volver a activar) vale para un criterio de cualquier origen, p. ej. los que nombran un
            // producto anulado: no se puede recomendar lo que no se va a poder vender. Corregir el texto sigue siendo solo del juego.
            CriterioLeidoAsesor c = await gestion.LeerCriterioAsync(clave).ConfigureAwait(false) ?? throw new AsesorNoEncontradoException(MENSAJE_CRITERIO_NO_ENCONTRADO);
            ResultadoCriterioAsesorDTO r = new ResultadoCriterioAsesorDTO { Clave = c.Clave, Activo = peticion.Activo };
            if (c.Activo == peticion.Activo)
            {
                r.Avisos.Add(peticion.Activo ? "Ya estaba activo." : "Ya estaba desactivado.");
                return r;
            }
            await gestion.CambiarCriterioAsync(c.Clave, peticion.Activo, null, ReglaPuntosAsesor.UsuarioLibro(usuario),
                $"Criterio {c.Clave}: {(c.Activo ? "activo" : "desactivado")}",
                $"Criterio {c.Clave}: {(peticion.Activo ? "activo" : "desactivado")}. {peticion.Motivo?.Trim()}").ConfigureAwait(false);
            r.VectorCalculado = await TrasCambioCriterio().ConfigureAwait(false);
            return r;
        }

        public async Task<ResultadoCriterioAsesorDTO> CorregirCriterioAsync(string clave, string usuario, PeticionCorregirCriterioAsesorDTO peticion)
        {
            if (string.IsNullOrWhiteSpace(peticion?.Motivo))
            {
                throw new AsesorPeticionInvalidaException(MENSAJE_MOTIVO);
            }
            CriterioLeidoAsesor c = await CriterioDelJuego(clave).ConfigureAwait(false);
            CriterioJuegoAsesorDTO antes = ReglaCriterioJuego.Leer(c.Clave, c.Datos, c.Activo, false);
            JObject viejos = Json(c.Datos) ?? new JObject();
            string tipo = TextoPython.Cadena(TextoPython.Get(viejos, "sentido")) == ReglaCriterioJuego.PREGUNTAR ? TiposAportacionAsesor.FALTA_PREGUNTAR : null;
            CriterioPropuestoAsesorDTO redaccion = await ValidarRedaccion(peticion, tipo, antes.Pregunta).ConfigureAwait(false);
            redaccion.Seguridad = redaccion.Seguridad || peticion.Seguridad;
            CatalogoAsesor cat = await Catalogo().ConfigureAwait(false);
            string familia = redaccion.Productos.Count == 1 && cat != null
                ? cat.Productos.FirstOrDefault(x => string.Equals(x.Producto, redaccion.Productos[0].Producto, StringComparison.OrdinalIgnoreCase))?.Familia
                : null;
            JObject datos = ReglaCriterioJuego.Datos(redaccion, tipo, antes.Autores, familia, antes.Propuesta ?? 0, antes.Mensaje ?? 0, antes.AceptadoPor, antes.Fecha ?? ahora());
            datos["corregido_por"] = ReglaPuntosAsesor.UsuarioLibro(usuario);
            datos["corregido_el"] = ahora().ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture);
            await gestion.CambiarCriterioAsync(c.Clave, null, datos.ToString(Formatting.None), ReglaPuntosAsesor.UsuarioLibro(usuario),
                $"Criterio {c.Clave}: {antes.Texto}", $"Criterio {c.Clave} corregido: {redaccion.Texto}. {peticion.Motivo.Trim()}").ConfigureAwait(false);
            return new ResultadoCriterioAsesorDTO { Clave = c.Clave, Activo = c.Activo, VectorCalculado = await TrasCambioCriterio().ConfigureAwait(false) };
        }

        /// <summary>
        /// Vuelve a hacer la pregunta de un mensaje con el catálogo de ahora: sin guardar mensaje, sin puntos, sin contar en las preguntas del
        /// usuario; su coste sí cuenta en el gasto del día.
        /// </summary>
        public async Task<ResultadoProbarAsesorDTO> ProbarAsync(int mensaje, string usuario)
        {
            await gestion.LeerParaRedactarAsync(1, 0).ConfigureAwait(false); // sin el script: 503 antes de gastar
            MensajeJuegoAsesor m = await juego.LeerMensajeAsync(mensaje).ConfigureAwait(false) ?? throw new AsesorNoEncontradoException(ServicioAsesorBuscador.MENSAJE_MENSAJE_NO_ENCONTRADO);
            List<MensajeHistorialAsesor> historial = await HistorialAntes(m).ConfigureAwait(false);
            RespuestaPreguntarAsesorDTO nueva = await asesor().PreguntarAsync(m.Charla, m.Pregunta, usuario, true, null, null, new ModoPruebaAsesor
            {
                Historial = historial,
                GuardarGasto = (modelo, entrada, salida, coste) => gestion.GuardarGastoAsync(CONCEPTO_GASTO_PROBAR, usuario, mensaje, modelo, entrada, salida, coste)
            }).ConfigureAwait(false);
            RespuestaPreguntarAsesorDTO vieja = RespuestaGuardadaAsesor.Leer(m.Respuesta);
            List<string> diferencias = ReglaProbarAsesor.Diferencias(vieja, nueva);
            return new ResultadoProbarAsesorDTO { Mensaje = mensaje, Antes = vieja, Ahora = nueva, Cambia = diferencias.Count > 0, Diferencias = diferencias };
        }

        public async Task<PaginaRetosAsesorDTO> RetosAsync(string estado, int pagina, int tamano)
        {
            string e = (estado ?? "Todos").Trim();
            List<RetoGestionAsesorDTO> todos = (await gestion.LeerMensajesRetoAsync(MAXIMO_RETOS).ConfigureAwait(false))
                .Select(m =>
                {
                    string motivo = ReglaRetoAsesor.MotivoPorRegla(m);
                    return new RetoGestionAsesorDTO
                    {
                        Mensaje = m.Id,
                        Fecha = m.Fecha,
                        Usuario = ReglaPuntosAsesor.UsuarioLibro(m.Usuario),
                        Pregunta = m.Pregunta,
                        Opciones = RespuestaGuardadaAsesor.Opciones(m.Respuesta).Count,
                        AptoPorRegla = motivo == null,
                        MotivoRegla = motivo,
                        AMano = m.AptoForzado,
                        Apto = m.AptoForzado ?? motivo == null,
                        Valoraciones = m.Valoraciones
                    };
                }).ToList();
            IEnumerable<RetoGestionAsesorDTO> filtrados;
            switch (e.ToUpperInvariant())
            {
                case "APTOS":
                    filtrados = todos.Where(x => x.Apto);
                    break;
                case "NOAPTOS":
                    filtrados = todos.Where(x => !x.Apto);
                    break;
                case "AMANO":
                    filtrados = todos.Where(x => x.AMano.HasValue);
                    break;
                case "TODOS":
                    filtrados = todos;
                    break;
                default:
                    throw new AsesorPeticionInvalidaException("El estado tiene que ser Todos, Aptos, NoAptos o AMano.");
            }
            List<RetoGestionAsesorDTO> lista = filtrados.ToList();
            return new PaginaRetosAsesorDTO
            {
                Total = lista.Count,
                Pagina = pagina,
                Tamano = tamano,
                Filas = lista.Skip((pagina - 1) * tamano).Take(tamano).ToList()
            };
        }

        public FueraDelMarcadorAsesorDTO FueraDelMarcador() => new FueraDelMarcadorAsesorDTO
        {
            Usuarios = ReglaParametrosVotacionAsesor.Lista(parametros?.FueraDelMarcador()).OrderBy(u => u, StringComparer.OrdinalIgnoreCase).ToList()
        };

        public async Task<FueraDelMarcadorAsesorDTO> GuardarFueraDelMarcadorAsync(FueraDelMarcadorAsesorDTO peticion, string usuario)
        {
            List<string> usuarios = (peticion?.Usuarios ?? new List<string>()).Select(u => (u ?? string.Empty).Trim()).Where(u => u.Length > 0).ToList();
            if (usuarios.Count > MAXIMO_FUERA_MARCADOR)
            {
                throw new AsesorPeticionInvalidaException($"Como mucho {MAXIMO_FUERA_MARCADOR} usuarios.");
            }
            string malo = usuarios.FirstOrDefault(u => u.Contains(",") || u.Contains(";") || u.Length > ReglaPuntosAsesor.LARGO_MAXIMO_USUARIO);
            if (malo != null)
            {
                throw new AsesorPeticionInvalidaException($"El usuario «{malo}» no es válido (sin comas y {ReglaPuntosAsesor.LARGO_MAXIMO_USUARIO} caracteres como mucho).");
            }
            List<string> limpios = usuarios.Select(ReglaPuntosAsesor.UsuarioLibro).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(u => u, StringComparer.OrdinalIgnoreCase).ToList();
            await escritura.Escribir(ReglaMarcadorAsesor.CLAVE_FUERA_DEL_MARCADOR, string.Join(",", limpios), usuario,
                "Asesor, fuera del marcador. " + (peticion?.Motivo?.Trim() ?? string.Empty)).ConfigureAwait(false);
            ParametrosAsesorUsuario.Olvidar(ReglaMarcadorAsesor.CLAVE_FUERA_DEL_MARCADOR);
            return new FueraDelMarcadorAsesorDTO { Usuarios = limpios };
        }

        /// <summary>El lunes de la semana de <paramref name="dia"/>.</summary>
        internal static DateTime Lunes(DateTime dia) => dia.Date.AddDays(-(((int)dia.DayOfWeek + 6) % 7));

        public async Task<ResumenGestionAsesorDTO> ResumenAsync()
        {
            DateTime hoy = ahora().Date;
            DateTime lunes = Lunes(hoy);
            ResumenBdGestionAsesor b = await gestion.LeerResumenAsync(lunes, hoy).ConfigureAwait(false);
            return new ResumenGestionAsesorDTO
            {
                PreguntasHoy = b.PreguntasHoy,
                PreguntasSemana = b.PreguntasSemana,
                Valoraciones = b.Valoraciones,
                Participantes = b.Participantes,
                PropuestasEnVotacion = b.EnVotacion,
                SinRedactar = b.SinRedactar,
                Seguridad = b.Seguridad,
                AceptadasSolasSemana = b.AceptadasSolasSemana,
                RechazadasSemana = b.RechazadasSemana,
                CriteriosDelJuego = b.CriteriosDelJuego,
                VotosSemana = b.VotosSemana,
                GastoHoyUsd = b.GastoHoy,
                GastoMesUsd = b.GastoMes,
                DesdeSemana = lunes
            };
        }

        public async Task<List<VotanteAsesorDTO>> VotantesAsync()
        {
            ParametrosVotacionAsesor p = Votacion();
            return (await gestion.LeerVotantesAsync().ConfigureAwait(false)).Select(v =>
            {
                ControlVotanteAsesor c = new ControlVotanteAsesor { Contestadas = v.Contestadas, Aciertos = v.Aciertos };
                return new VotanteAsesorDTO
                {
                    Usuario = v.Usuario,
                    Votos = v.Votos,
                    Contestadas = v.Contestadas,
                    Aciertos = v.Aciertos,
                    Porcentaje = ReglaFiabilidadVotante.Porcentaje(c),
                    Cuenta = ReglaFiabilidadVotante.Cuenta(c, p)
                };
            }).ToList();
        }
    }

    /// <summary>Lo diferido de la gestión, por Hangfire (sustituible en los tests).</summary>
    public interface IProgramadorGestionAsesor
    {
        void EncolarPropuestas(int mensaje);
        void EncolarVectoresConReintento();
    }

    public class ProgramadorGestionAsesorHangfire : IProgramadorGestionAsesor
    {
        public void EncolarPropuestas(int mensaje) => BackgroundJob.Enqueue(() => GestionAsesorJobsService.ProponerYRedactar(mensaje));
        public void EncolarVectoresConReintento() => BackgroundJob.Enqueue(() => GestionAsesorJobsService.RecalcularVectoresConReintento());
    }

    public static class GestionAsesorJobsService
    {
        public const string JOB_REPASO = "buscador-asesor-propuestas";
        /// <summary>Cada hora, de 8 a 20, laborables y sábados (lo que quedó sin redactar o sin propuesta).</summary>
        public const string CRON_REPASO = "15 8-20 * * 1-6";

        internal static ServicioGestionAsesor Crear()
        {
            IProveedorCatalogoAsesor catalogo = ProveedorCatalogoAsesor.Instancia;
            return new ServicioGestionAsesor(RepositorioAsesorSql.DesdeConfiguracion(), RepositorioJuegoAsesorSql.DesdeConfiguracion(),
                RepositorioGestionAsesorSql.DesdeConfiguracion(), catalogo, new ClienteIaAsesorOpenAI(), new ParametrosAsesorUsuario(),
                vectores: () => new ServicioVectoresAsesor(RepositorioAsesorSql.DesdeConfiguracion(), new ClienteIaAsesorOpenAI(), catalogo),
                programador: new ProgramadorGestionAsesorHangfire());
        }

        /// <summary>Tras una valoración: sus propuestas y su redacción. Nunca falla (lo que no sale, lo recoge el repaso).</summary>
        [AutomaticRetry(Attempts = 0, OnAttemptsExceeded = AttemptsExceededAction.Delete)]
        public static void ProponerYRedactar(int mensaje)
        {
            Task.Run(() => Crear().ProponerYRedactarAsync(mensaje)).GetAwaiter().GetResult();
        }

        [AutomaticRetry(Attempts = 0, OnAttemptsExceeded = AttemptsExceededAction.Delete)]
        [DisableConcurrentExecution(timeoutInSeconds: 1800)]
        public static void Repasar()
        {
            Task.Run(() => Crear().RepasarAsync()).GetAwaiter().GetResult();
        }

        /// <summary>El vector de un criterio nuevo cuando no se pudo al momento: con reintentos (y si hay otro recálculo en marcha, espera).</summary>
        [AutomaticRetry(Attempts = 5, OnAttemptsExceeded = AttemptsExceededAction.Fail)]
        [DisableConcurrentExecution(timeoutInSeconds: 3600)]
        public static void RecalcularVectoresConReintento()
        {
            if (ServicioVectoresAsesor.EnMarcha)
            {
                throw new InvalidOperationException("Hay otro recálculo de vectores en marcha: se reintenta luego.");
            }
            IProveedorCatalogoAsesor catalogo = ProveedorCatalogoAsesor.Instancia;
            ServicioVectoresAsesor servicio = new ServicioVectoresAsesor(RepositorioAsesorSql.DesdeConfiguracion(), new ClienteIaAsesorOpenAI(), catalogo);
            ResultadoVectoresAsesorDTO r = Task.Run(() => servicio.RecalcularAsync()).GetAwaiter().GetResult();
            catalogo.Invalidar();
            System.Diagnostics.Trace.TraceInformation($"[Buscador asesor] Vectores tras un criterio del juego: {r.Mensaje}");
        }
    }
}
