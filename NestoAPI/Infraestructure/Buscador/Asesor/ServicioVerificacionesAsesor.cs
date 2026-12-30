using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.Buscador.Asesor
{
    /// <summary>
    /// Verificar jugando las respuestas a las dudas (Carlos 30/12/26; docs/claude/buscador.md): la carta «¿Es correcta esta respuesta?», el voto y
    /// la supervisión. Las reglas, en <see cref="ReglaVerificacionDuda"/>.
    /// </summary>
    public class ServicioVerificacionesAsesor
    {
        public const int MAXIMO_LISTA = 200;

        private readonly IRepositorioVerificacionesAsesor repositorio;
        private readonly IProveedorCatalogoAsesor catalogo;
        private readonly IParametrosAsesor parametros;
        private readonly TarjetasAsesor tarjetas;
        private readonly Func<DateTime> ahora;

        public ServicioVerificacionesAsesor(IRepositorioVerificacionesAsesor repositorio, IProveedorCatalogoAsesor catalogo, IParametrosAsesor parametros,
            TarjetasAsesor tarjetas = null, Func<DateTime> ahora = null)
        {
            this.repositorio = repositorio ?? throw new ArgumentNullException(nameof(repositorio));
            this.catalogo = catalogo;
            this.parametros = parametros;
            this.tarjetas = tarjetas ?? new TarjetasAsesor(null, null, null);
            this.ahora = ahora ?? (() => DateTime.Now);
        }

        /// <summary>Quien decide: «Buscador.Asesor.Dudas.Decide» y la directora técnica del juego (aunque las dudas técnicas estén apagadas).</summary>
        internal static List<string> Directoras(IParametrosAsesor p) =>
            (p?.Dudas()?.Decide ?? Enumerable.Empty<string>()).Concat(p?.Votacion()?.DirectoraTecnica ?? Enumerable.Empty<string>())
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        private bool EsDirectora(string usuario) => Directoras(parametros).Contains(ReglaPuntosAsesor.UsuarioLibro(usuario), StringComparer.OrdinalIgnoreCase);

        private async Task<CatalogoAsesor> Catalogo()
        {
            try
            {
                return catalogo == null ? null : await catalogo.ObtenerAsync().ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is AsesorSinDatosException || ex is AsesorSinTablasException)
            {
                return catalogo.Actual;
            }
        }

        /// <summary>
        /// La carta que toca (la misma hasta que se contesta); null si no hay o si está apagado. Con <paramref name="mezcla"/>, solo cuando le toca
        /// entre los retos de hoy. Con <paramref name="salvo"/>, otra que no sea esa.
        /// </summary>
        public async Task<CartaVerificacionAsesorDTO> SiguienteAsync(string usuario, bool mezcla, int? salvo)
        {
            if (!parametros.VerificacionesEncendidas())
            {
                return null;
            }
            string libro = ReglaPuntosAsesor.UsuarioLibro(usuario);
            if (mezcla)
            {
                Tuple<int, int> hoy = await repositorio.CartasDeHoyAsync(libro, ahora().Date).ConfigureAwait(false);
                if (!ReglaVerificacionDuda.LeTocaEntreLosRetos(hoy.Item1, hoy.Item2))
                {
                    return null;
                }
            }
            bool directora = EsDirectora(usuario);
            CatalogoAsesor cat = await Catalogo().ConfigureAwait(false);
            CandidataVerificacionAsesor c = ReglaVerificacionDuda.Elegir(await repositorio.LeerCandidatasAsync(libro, directora).ConfigureAwait(false), usuario, directora, salvo,
                cat?.Versiones, cat?.Texto(TextosAsesor.MEDICACION));
            if (c == null)
            {
                return null;
            }
            RespuestaPreguntarAsesorDTO r = RespuestaGuardadaAsesor.Leer(c.Mensaje.Respuesta);
            await tarjetas.Completar(cat, r.Nombrados, true, true).ConfigureAwait(false);
            return new CartaVerificacionAsesorDTO
            {
                Mensaje = c.Mensaje.Id,
                Pregunta = c.Mensaje.Pregunta?.Trim(),
                Respuesta = ReglaNombresInternosAsesor.Quitar(r.Respuesta), // las guardadas antes del 30/12/26 los llevan
                Sabe = r.Sabe,
                Nombrados = r.Nombrados,
                Decide = directora,
                PuntosPosibles = ReglaVerificacionDuda.PUNTOS_VERIFICAR + (directora ? 0 : ReglaVerificacionDuda.PUNTOS_ACIERTO)
            };
        }

        public async Task<RespuestaVerificacionAsesorDTO> VotarAsync(int mensaje, string usuario, PeticionVerificacionAsesorDTO peticion)
        {
            string voto = VotosVerificacionAsesor.Normalizar(peticion?.Voto) ?? throw new AsesorPeticionInvalidaException(ReglaVerificacionDuda.MENSAJE_VOTO);
            string motivo = string.IsNullOrWhiteSpace(peticion.Motivo) ? null : ReglaEjemplosAsesor.EnUnaLinea(peticion.Motivo);
            if ((motivo?.Length ?? 0) > ReglaVerificacionDuda.LARGO_MOTIVO)
            {
                throw new AsesorPeticionInvalidaException(ReglaVerificacionDuda.MENSAJE_MOTIVO_LARGO);
            }
            if (VotosVerificacionAsesor.ExigeMotivo(voto) && !ReglaPuntosAsesor.TieneTexto(motivo, ReglaVerificacionDuda.MINIMO_MOTIVO))
            {
                throw new AsesorPeticionInvalidaException(ReglaVerificacionDuda.MENSAJE_MOTIVO);
            }
            if (!parametros.VerificacionesEncendidas())
            {
                throw new AsesorConflictoException(AsesorConflictoException.VERIFICACIONES_APAGADAS, ReglaVerificacionDuda.MENSAJE_APAGADAS);
            }
            MensajeJuegoAsesor m = await repositorio.LeerMensajeAsync(mensaje).ConfigureAwait(false);
            CatalogoAsesor cat = await Catalogo().ConfigureAwait(false);
            bool seguridad = m != null && ReglaVerificacionDuda.EsSeguridad(m, cat?.Texto(TextosAsesor.MEDICACION));
            if (ReglaVerificacionDuda.MotivoNoVerificable(m) != null || ReglaPuntosAsesor.MismaPersona(m.Usuario, usuario) || (seguridad && !EsDirectora(usuario)))
            {
                throw new AsesorNoEncontradoException(ReglaVerificacionDuda.MENSAJE_NO_ENCONTRADA);
            }
            DateTime momento = ahora();
            string libro = ReglaPuntosAsesor.UsuarioLibro(usuario);
            ParametrosVotacionAsesor p = parametros.Votacion() ?? new ParametrosVotacionAsesor();
            List<string> directoras = Directoras(parametros);
            VotoLeidoAsesor nuevo = new VotoLeidoAsesor { Usuario = libro, Voto = voto, Motivo = motivo, Fecha = momento };
            ResultadoVerificacionAsesor r = await repositorio.VotarAsync(mensaje, libro, momento.Date, seguridad, m.VersionesTextos,
                e => ReglaVerificacionDuda.Planificar(mensaje, e, nuevo, seguridad, p, directoras)).ConfigureAwait(false);
            return new RespuestaVerificacionAsesorDTO
            {
                Mensaje = mensaje,
                Estado = r.Plan.Estado,
                Puntos = new PuntosPreguntaAsesorDTO { Ganados = Math.Max(0, r.TotalDespues - r.TotalAntes), Total = r.TotalDespues },
                Texto = ReglaVerificacionDuda.Texto(r.Plan)
            };
        }

        /// <summary>
        /// Cuántas dudas hay en cada estado y el % de correctas. Las que nadie ha votado son las que se pueden jugar hoy (con los textos de ahora);
        /// las votadas cuentan siempre, aunque los textos hayan cambiado.
        /// </summary>
        public async Task<ResumenVerificacionesAsesorDTO> ResumenAsync()
        {
            Dictionary<string, int> votadas = await repositorio.ContarAsync().ConfigureAwait(false);
            CatalogoAsesor cat = await Catalogo().ConfigureAwait(false);
            string medicacion = cat?.Texto(TextosAsesor.MEDICACION);
            List<CandidataVerificacionAsesor> abiertas = (await repositorio.LeerCandidatasAsync(string.Empty, false).ConfigureAwait(false))
                .Where(c => ReglaVerificacionDuda.MotivoNoVerificable(c.Mensaje) == null && (c.Estado != null || ReglaVerificacionDuda.ConLosTextosDeAhora(c.VersionesTextos, cat?.Versiones)))
                .ToList();
            int De(string estado) => votadas.TryGetValue(estado, out int n) ? n : 0;
            ResumenVerificacionesAsesorDTO r = new ResumenVerificacionesAsesorDTO
            {
                Encendido = parametros.VerificacionesEncendidas(),
                SinVerificar = abiertas.Count,
                SinVerificarSoloDirectora = abiertas.Count(c => ReglaVerificacionDuda.EsSeguridad(c.Mensaje, medicacion)),
                VerificadasPorCompaneros = De(EstadosVerificacionAsesor.VERIFICADA_POR_COMPANEROS),
                Confirmadas = De(EstadosVerificacionAsesor.CONFIRMADA),
                EnRevision = De(EstadosVerificacionAsesor.EN_REVISION),
                Incorrectas = De(EstadosVerificacionAsesor.INCORRECTA)
            };
            r.Dudas = r.SinVerificar + r.VerificadasPorCompaneros + r.Confirmadas + r.EnRevision + r.Incorrectas;
            r.PorcentajeCorrectas = ReglaVerificacionDuda.PorcentajeCorrectas(r.VerificadasPorCompaneros, r.Confirmadas, r.Incorrectas);
            return r;
        }

        /// <summary>Las de un estado (por defecto, las que están en revisión) con lo que ha dicho cada uno, para supervisión y formadoras.</summary>
        public async Task<List<VerificacionAsesorDTO>> ListaAsync(string estado)
        {
            string e = string.IsNullOrWhiteSpace(estado) ? EstadosVerificacionAsesor.EN_REVISION : EstadosVerificacionAsesor.Normalizar(estado)
                ?? throw new AsesorPeticionInvalidaException("El estado tiene que ser " + string.Join(", ", EstadosVerificacionAsesor.TODOS) + ".");
            return (await repositorio.LeerAsync(e, MAXIMO_LISTA).ConfigureAwait(false)).Select(v =>
            {
                RespuestaPreguntarAsesorDTO r = RespuestaGuardadaAsesor.Leer(v.Mensaje.Respuesta);
                return new VerificacionAsesorDTO
                {
                    Mensaje = v.Mensaje.Id,
                    Pregunta = v.Mensaje.Pregunta?.Trim(),
                    Respuesta = ReglaNombresInternosAsesor.Quitar(r.Respuesta), // las guardadas antes del 30/12/26 los llevan
                    Sabe = r.Sabe,
                    FechaPregunta = v.Mensaje.Fecha,
                    Estado = v.Estado,
                    Seguridad = v.Seguridad,
                    DecididaPor = v.DecididaPor,
                    FechaEstado = v.FechaEstado,
                    Votos = v.Votos.Select(x => new VotoVerificacionAsesorDTO { Usuario = x.Usuario, Voto = x.Voto, Motivo = x.Motivo, Fecha = x.Fecha }).ToList()
                };
            }).ToList();
        }
    }
}
