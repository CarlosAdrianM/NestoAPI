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
    /// El juego del asesor (18/12/26) y las conversaciones guardadas: puntos por aportar (<see cref="ReglaPuntosAsesor"/>), el reto
    /// (<see cref="ReglaRetoAsesor"/>), el marcador (<see cref="ReglaMarcadorAsesor"/>) y «Mis conversaciones». Solo empleados: los clientes
    /// de la tienda no llegan aquí. Sin las tablas del juego, la valoración se guarda como siempre y los puntos son null.
    /// </summary>
    public class ServicioJuegoAsesor
    {
        public const int TAMANO_PAGINA_MAXIMO = 100;
        public const int MAXIMO_APUNTES = 50;
        public const string MENSAJE_PRODUCTOS_NO_VALIDOS = "Estas referencias no existen o están anuladas: {0}.";

        private readonly IRepositorioAsesor repositorio;
        private readonly IRepositorioJuegoAsesor juego;
        private readonly IProveedorCatalogoAsesor catalogo;
        private readonly TarjetasAsesor tarjetas;
        private readonly IParametrosAsesor parametros;
        private readonly Func<DateTime> ahora;
        private readonly Action<Exception> registrar;

        public ServicioJuegoAsesor(IRepositorioAsesor repositorio, IRepositorioJuegoAsesor juego, IProveedorCatalogoAsesor catalogo, TarjetasAsesor tarjetas,
            IParametrosAsesor parametros, Func<DateTime> ahora = null, Action<Exception> registrar = null)
        {
            this.repositorio = repositorio ?? throw new ArgumentNullException(nameof(repositorio));
            this.juego = juego ?? throw new ArgumentNullException(nameof(juego));
            this.catalogo = catalogo;
            this.tarjetas = tarjetas ?? new TarjetasAsesor(null, null, null);
            this.parametros = parametros;
            this.ahora = ahora ?? (() => DateTime.Now);
            this.registrar = registrar ?? (ex => ElmahHelper.Log(ex, "Sistema (asesor)"));
        }

        /// <summary>
        /// Los puntos de una pregunta ya contestada: el punto si cuenta (nueva, no fuera de tema) y no ha llegado al tope del día, y el
        /// total. Null sin las tablas del juego o si no se ha podido (a ELMAH): nunca hace fallar la pregunta.
        /// </summary>
        public async Task<PuntosPreguntaAsesorDTO> PuntuarPreguntaAsync(RespuestaPreguntarAsesorDTO respuesta, string usuario)
        {
            bool noEsPregunta = respuesta?.Tipo == TiposPreguntaAsesor.NO_ES_PREGUNTA;
            if ((respuesta?.Mensaje == null && !noEsPregunta) || string.IsNullOrWhiteSpace(usuario))
            {
                return null;
            }
            try
            {
                string libro = ReglaPuntosAsesor.UsuarioLibro(usuario);
                PuntosPreguntaAsesorDTO p = noEsPregunta
                    ? new PuntosPreguntaAsesorDTO { Total = await juego.TotalAsync(libro).ConfigureAwait(false) } // sin mensaje no hay nada que apuntar
                    : await juego.PuntuarPreguntaAsync(libro, respuesta.Mensaje.Value, respuesta.CuentaParaElJuego, ahora()).ConfigureAwait(false);
                if (p != null)
                {
                    p.Motivo = respuesta.MotivoSinPunto;
                }
                return p;
            }
            catch (AsesorJuegoSinTablasException)
            {
                return null;
            }
            catch (Exception ex)
            {
                registrar(new Exception("[Buscador asesor] No se han podido apuntar los puntos de la pregunta: " + ex.Message, ex));
                return null;
            }
        }

        /// <summary>
        /// Valorar un mensaje: quien lo preguntó, Dirección e Informática, o cualquier empleado si el mensaje es un reto para él. Una por
        /// mensaje y usuario (repetirla la SUSTITUYE y los puntos se recalculan). Con las tablas del juego, la valoración y los puntos van en
        /// una transacción; sin ellas, la valoración se guarda como siempre y los puntos son null.
        /// </summary>
        public async Task<RespuestaValoracionAsesorDTO> ValorarAsync(int mensaje, string usuario, bool esGestion, ValoracionAsesorDTO valoracion)
        {
            MensajeJuegoAsesor m = await juego.LeerMensajeAsync(mensaje).ConfigureAwait(false);
            if (m == null)
            {
                throw new AsesorNoEncontradoException(ServicioAsesorBuscador.MENSAJE_MENSAJE_NO_ENCONTRADO);
            }
            bool esDueno = ServicioAsesorBuscador.MismoUsuario(m.Usuario, usuario) || ReglaPuntosAsesor.MismaPersona(m.Usuario, usuario);
            bool esReto = false;
            if (!esDueno)
            {
                try
                {
                    m.AptoForzado = await juego.LeerRetoForzadoAsync(mensaje).ConfigureAwait(false);
                    esReto = ReglaRetoAsesor.EsReto(m, usuario);
                }
                catch (AsesorJuegoSinTablasException)
                {
                    esReto = false;
                }
                if (!esReto && !esGestion)
                {
                    throw new AsesorNoEncontradoException(ServicioAsesorBuscador.MENSAJE_MENSAJE_NO_ENCONTRADO);
                }
            }

            List<string> opciones = RespuestaGuardadaAsesor.Opciones(m.Respuesta);
            string error = ReglaValoracionAsesor.Validar(valoracion, opciones);
            if (error != null)
            {
                throw new AsesorPeticionInvalidaException(error);
            }
            List<string> echa = (valoracion.ProductosEchaEnFalta ?? new List<string>()).Select(p => (p ?? string.Empty).Trim()).Where(p => p.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (echa.Count > 0)
            {
                HashSet<string> validas = await juego.ProductosValidosAsync(echa).ConfigureAwait(false);
                List<string> malas = echa.Where(p => !validas.Contains(p)).ToList();
                if (malas.Count > 0)
                {
                    throw new AsesorPeticionInvalidaException(string.Format(CultureInfo.InvariantCulture, MENSAJE_PRODUCTOS_NO_VALIDOS, string.Join(", ", malas)));
                }
            }
            valoracion.ProductosEchaEnFalta = valoracion.ProductosEchaEnFalta == null ? null : echa;
            if (string.IsNullOrWhiteSpace(valoracion.Nota))
            {
                valoracion.Nota = ReglaNotaAsesor.Deducir(valoracion, opciones);
            }

            try
            {
                ResultadoValoracionJuegoAsesor r = await juego.GuardarValoracionConPuntosAsync(mensaje, usuario, valoracion,
                    otras => ReglaPuntosAsesor.Plan(mensaje, usuario, opciones, valoracion, esReto, otras)).ConfigureAwait(false);
                int despues = r.Lineas.Sum(l => l.Puntos);
                return new RespuestaValoracionAsesorDTO
                {
                    Mensaje = mensaje,
                    Puntos = new PuntosValoracionAsesorDTO
                    {
                        Antes = r.Antes,
                        Ganados = Math.Max(0, despues - r.Antes),
                        Total = r.Total,
                        Desglose = ReglaPuntosAsesor.Desglose(r.Lineas)
                    }
                };
            }
            catch (AsesorJuegoSinTablasException)
            {
                // Sin el script del juego: como siempre (sin los juicios ni los motivos, que no tienen dónde guardarse)
                await repositorio.GuardarValoracionAsync(mensaje, usuario, valoracion).ConfigureAwait(false);
                return new RespuestaValoracionAsesorDTO { Mensaje = mensaje };
            }
        }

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
                // Sin catálogo, las tarjetas salen sin precio ni tamaño
                return catalogo.Actual;
            }
        }

        /// <summary>El reto de hoy de ese usuario (o el siguiente con <paramref name="otro"/>); null si no hay ninguno.</summary>
        public async Task<RetoAsesorDTO> RetoAsync(string usuario, bool otro)
        {
            DateTime hoy = ahora().Date;
            List<MensajeJuegoAsesor> candidatos = await juego.LeerCandidatosRetoAsync(usuario, hoy).ConfigureAwait(false);
            MensajeJuegoAsesor elegido = ReglaRetoAsesor.Elegir(candidatos, usuario, hoy, otro);
            if (elegido == null)
            {
                return null;
            }
            if (!elegido.VistoHoy.HasValue)
            {
                await juego.MarcarRetoVistoAsync(ReglaPuntosAsesor.UsuarioLibro(usuario), hoy, elegido.Id).ConfigureAwait(false);
            }
            RespuestaPreguntarAsesorDTO respuesta = RespuestaGuardadaAsesor.Leer(elegido.Respuesta);
            List<OpcionAsesorDTO> opciones = ReglaRetoAsesor.Barajar(
                respuesta.Opciones.Where(o => !string.IsNullOrWhiteSpace(o?.Producto)).ToList(), usuario, elegido.Id);
            await tarjetas.Completar(await Catalogo().ConfigureAwait(false), opciones, true, true).ConfigureAwait(false);
            return new RetoAsesorDTO
            {
                Mensaje = elegido.Id,
                Pregunta = elegido.Pregunta?.Trim(),
                Opciones = opciones,
                Aviso = respuesta.Aviso,
                ValoradoPor = elegido.Valoraciones,
                PuntosPosibles = ReglaPuntosAsesor.PuntosPosiblesReto(opciones.Count)
            };
        }

        /// <summary>Gestión fuerza (true), retira (false) o devuelve a la regla (null) un mensaje como reto.</summary>
        public async Task<ResultadoRetoAptoAsesorDTO> RetoAptoAsync(int mensaje, bool? apto, string usuario)
        {
            MensajeJuegoAsesor m = await juego.LeerMensajeAsync(mensaje).ConfigureAwait(false);
            if (m == null)
            {
                throw new AsesorNoEncontradoException(ServicioAsesorBuscador.MENSAJE_MENSAJE_NO_ENCONTRADO);
            }
            await juego.GuardarRetoForzadoAsync(mensaje, apto, usuario).ConfigureAwait(false);
            string motivo = ReglaRetoAsesor.MotivoPorRegla(m);
            return new ResultadoRetoAptoAsesorDTO { Mensaje = mensaje, Apto = apto, AptoPorRegla = motivo == null, Motivo = motivo };
        }

        public async Task<MarcadorAsesorDTO> MarcadorAsync(string usuario)
        {
            DateTime hoy = ahora().Date;
            List<FilaPuntosUsuarioAsesor> filas = await juego.LeerPuntosUsuariosAsync(ReglaMarcadorAsesor.Lunes(hoy), hoy).ConfigureAwait(false);
            HashSet<string> fuera = ReglaMarcadorAsesor.InterpretarFuera(parametros?.FueraDelMarcador());
            MarcadorAsesorDTO m = ReglaMarcadorAsesor.Montar(filas, usuario, fuera, hoy);
            m.Conceptos.AddRange(ReglaPuntosAsesor.ConceptosDudas(parametros?.Dudas(), usuario));
            if (parametros?.VerificacionesEncendidas() ?? false)
            {
                m.Conceptos.AddRange(ReglaPuntosAsesor.CONCEPTOS_VERIFICAR);
            }
            return m;
        }

        /// <summary>
        /// Los últimos apuntes de esa persona, del más reciente al más antiguo (29/12/26). El motivo solo sale en los de las dudas técnicas,
        /// que se escriben para ella; el de los apuntes a mano es de Dirección.
        /// </summary>
        public async Task<List<ApuntePuntosAsesorDTO>> ApuntesAsync(string usuario) =>
            (await juego.LeerApuntesAsync(ReglaPuntosAsesor.UsuarioLibro(usuario), MAXIMO_APUNTES).ConfigureAwait(false))
                .OrderByDescending(a => a.Fecha)
                .Select(a => new ApuntePuntosAsesorDTO
                {
                    Fecha = a.Fecha,
                    Concepto = a.Concepto,
                    Texto = ReglaPuntosAsesor.Texto(a.Concepto),
                    Puntos = a.Puntos,
                    Motivo = a.Concepto == ConceptosPuntosAsesor.DUDA || a.Concepto == ConceptosPuntosAsesor.DUDA_CORRECCION ? a.Motivo : null
                }).ToList();

        public Task<List<CharlaResumenAsesorDTO>> CharlasAsync(string usuario, int pagina, int tamano) =>
            juego.LeerCharlasAsync(usuario, Math.Max(1, pagina), Math.Max(1, Math.Min(TAMANO_PAGINA_MAXIMO, tamano)));

        /// <summary>Una conversación entera: solo la suya (Dirección e Informática, todas). Las tarjetas con el disponible de AHORA.</summary>
        public async Task<CharlaAsesorDTO> CharlaAsync(Guid charla, string usuario, bool esGestion)
        {
            CharlaLeidaAsesor c = await juego.LeerCharlaAsync(charla, usuario).ConfigureAwait(false);
            if (c == null || (!esGestion && (!ServicioAsesorBuscador.MismoUsuario(c.Usuario, usuario) || !string.IsNullOrWhiteSpace(c.Cliente))))
            {
                throw new AsesorNoEncontradoException(ServicioAsesorBuscador.MENSAJE_CHARLA_NO_ENCONTRADA);
            }
            CharlaAsesorDTO r = new CharlaAsesorDTO { Charla = c.Id };
            foreach (MensajeLeidoAsesor m in c.Mensajes)
            {
                RespuestaPreguntarAsesorDTO respuesta = RespuestaGuardadaAsesor.Leer(m.Respuesta);
                respuesta.Charla = c.Id;
                respuesta.Mensaje = m.Id;
                respuesta.EsContinuacion = m.EsContinuacion;
                respuesta.Detalle = esGestion ? Detalle(m) : null;
                r.Mensajes.Add(new MensajeCharlaAsesorDTO
                {
                    Mensaje = m.Id,
                    Fecha = m.Fecha,
                    Pregunta = m.Pregunta,
                    EsContinuacion = m.EsContinuacion,
                    Respuesta = respuesta,
                    MiValoracion = c.Valoraciones.TryGetValue(m.Id, out ValoracionAsesorDTO v) ? v : null
                });
            }
            List<ITarjetaAsesor> todas = r.Mensajes.SelectMany(x => x.Respuesta.Opciones.Cast<ITarjetaAsesor>()
                .Concat(x.Respuesta.SegunRespuesta).Concat(x.Respuesta.Nombrados)).ToList();
            await tarjetas.Completar(await Catalogo().ConfigureAwait(false), todas, true, true).ConfigureAwait(false);
            return r;
        }

        /// <summary>El detalle guardado (lo que se guarda de él, los pasos y el coste), para Dirección e Informática.</summary>
        internal static DetalleAsesorDTO Detalle(MensajeLeidoAsesor m)
        {
            DetalleAsesorDTO d;
            try
            {
                d = string.IsNullOrWhiteSpace(m.Detalle) ? new DetalleAsesorDTO() : JsonConvert.DeserializeObject<DetalleAsesorDTO>(m.Detalle) ?? new DetalleAsesorDTO();
            }
            catch (JsonException)
            {
                d = new DetalleAsesorDTO();
            }
            try
            {
                d.Entendido = string.IsNullOrWhiteSpace(m.Entendido) ? null : JToken.Parse(m.Entendido);
            }
            catch (JsonException)
            {
                d.Entendido = new JValue(m.Entendido);
            }
            try
            {
                d.Pasos = string.IsNullOrWhiteSpace(m.Pasos) ? new List<PasoAsesorDTO>() : JsonConvert.DeserializeObject<List<PasoAsesorDTO>>(m.Pasos) ?? new List<PasoAsesorDTO>();
            }
            catch (JsonException)
            {
                d.Pasos = new List<PasoAsesorDTO>();
            }
            d.Coste = m.Coste;
            d.Modelo = m.Modelo;
            d.VersionesTextos = m.VersionesTextos;
            return d;
        }

        /// <summary>Un apunte a mano de Dirección o Informática: un Criterio (50 por defecto) o un Ajuste. Con ensayo, no guarda nada.</summary>
        public async Task<ResultadoPuntosAsesorDTO> PuntosAManoAsync(PeticionPuntosAsesorDTO p, string usuarioAlta)
        {
            string usuario = ReglaPuntosAsesor.UsuarioLibro(p?.Usuario);
            if (usuario.Length == 0)
            {
                throw new AsesorPeticionInvalidaException("Diga a qué usuario.");
            }
            string concepto = string.Equals(p.Concepto?.Trim(), ConceptosPuntosAsesor.CRITERIO, StringComparison.OrdinalIgnoreCase) ? ConceptosPuntosAsesor.CRITERIO
                : string.Equals(p.Concepto?.Trim(), ConceptosPuntosAsesor.AJUSTE, StringComparison.OrdinalIgnoreCase) ? ConceptosPuntosAsesor.AJUSTE : null;
            if (concepto == null)
            {
                throw new AsesorPeticionInvalidaException("El concepto tiene que ser «Criterio» o «Ajuste».");
            }
            int puntos = p.Puntos ?? (concepto == ConceptosPuntosAsesor.CRITERIO ? ReglaPuntosAsesor.PUNTOS_CRITERIO : 0);
            if (puntos == 0 || Math.Abs(puntos) > 1000)
            {
                throw new AsesorPeticionInvalidaException("Ponga unos puntos distintos de 0 y de 1.000 como mucho (en un ajuste pueden ser negativos).");
            }
            if (concepto == ConceptosPuntosAsesor.CRITERIO && puntos < 0)
            {
                throw new AsesorPeticionInvalidaException("Un criterio no puede quitar puntos: use un ajuste.");
            }
            string motivo = p.Motivo?.Trim();
            if (string.IsNullOrEmpty(motivo) || motivo.Length > 500)
            {
                throw new AsesorPeticionInvalidaException("Escriba el motivo (500 caracteres como mucho).");
            }
            if (p.Mensaje.HasValue && await juego.LeerMensajeAsync(p.Mensaje.Value).ConfigureAwait(false) == null)
            {
                throw new AsesorNoEncontradoException(ServicioAsesorBuscador.MENSAJE_MENSAJE_NO_ENCONTRADO);
            }
            LineaLibroAsesor linea = new LineaLibroAsesor
            {
                Usuario = usuario,
                Concepto = concepto,
                Puntos = puntos,
                Mensaje = p.Mensaje,
                // Un criterio por usuario y mensaje (repetirlo lo cambia); lo demás, siempre un apunte nuevo
                Clave = concepto == ConceptosPuntosAsesor.CRITERIO && p.Mensaje.HasValue
                    ? ReglaPuntosAsesor.Clave(p.Mensaje.Value, ConceptosPuntosAsesor.CRITERIO)
                    : "A|" + concepto + "|" + Guid.NewGuid().ToString("N")
            };
            int antes = await juego.TotalAsync(usuario).ConfigureAwait(false);
            ResultadoPuntosAsesorDTO r = new ResultadoPuntosAsesorDTO
            {
                Ensayo = p.Ensayo,
                Usuario = usuario,
                Nombre = usuario,
                Concepto = concepto,
                Puntos = puntos,
                Mensaje = p.Mensaje,
                TotalAntes = antes
            };
            if (p.Ensayo)
            {
                // Un criterio que ya estaba se sustituye: el total no sube dos veces (se calcula aparte, sin guardar)
                r.TotalDespues = antes + puntos;
                r.Texto = "Ensayo: no se ha guardado nada.";
                return r;
            }
            r.TotalDespues = await juego.GuardarPuntosAManoAsync(linea, motivo, usuarioAlta).ConfigureAwait(false);
            r.Texto = "Apuntado.";
            return r;
        }
    }
}
