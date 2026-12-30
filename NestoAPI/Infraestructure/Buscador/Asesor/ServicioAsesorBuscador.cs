using NestoAPI.Infraestructure.Club;
using NestoAPI.Infraestructure.PreparacionAlmacen;
using NestoAPI.Infraestructure.Productos;
using NestoAPI.Models;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.Buscador.Asesor
{
    /// <summary>
    /// La orquestación del asesor. Antes de gastar nada, los cortes por programa: medicación o enfermedad (en toda la charla) y embarazo.
    /// Después SIGUE (solo si hay charla), ENTENDER y CLASE a la vez (si resulta que es una pregunta nueva, se rehacen). Si CLASE dice
    /// «duda»: vectores, DUDA y, si dice que sabe «si» de algo que pregunta si se puede, el JUEZ (y la DUDA otra vez si la frase no lo
    /// dice). Si no: vectores, buscar, ELEGIR (con las referencias arregladas) y REPASO (solo si hay pregunta clave). Si OpenAI falla o
    /// devuelve algo que no es JSON: <see cref="AsesorIaException"/> (503), nunca una respuesta inventada.
    /// </summary>
    public class ServicioAsesorBuscador
    {
        public const int LARGO_MAXIMO_PREGUNTA = 1000;
        public const int TOKENS_ENTENDER = 400;
        public const int TOKENS_ELEGIR = 1500;
        public const int TOKENS_REPASO = 120;
        public const int TOKENS_SIGUE = 30;
        public const string MENSAJE_CHARLA_NO_ENCONTRADA = "No se encuentra esa conversación.";
        public const string MENSAJE_MENSAJE_NO_ENCONTRADO = "No se encuentra ese mensaje.";

        private readonly IRepositorioAsesor repositorio;
        private readonly IProveedorCatalogoAsesor catalogo;
        private readonly IClienteIaAsesor ia;
        private readonly IParametrosAsesor parametros;
        private readonly TarjetasAsesor tarjetas;
        private readonly Action<Exception> registrar;
        private readonly Func<string, Task<NivelVigenteClub>> nivelClub;
        private readonly Func<DateTime> ahora;

        /// <param name="nivelClub">El nivel vigente del club de un cliente de la tienda; null = no se sabe. Por defecto, el del login de la tienda
        /// (<see cref="NivelClubLogin"/>: 1,5 s como mucho y nunca lanza).</param>
        /// <param name="fotos">La foto de las tarjetas (18/12/26); sin él, sin foto.</param>
        public ServicioAsesorBuscador(IRepositorioAsesor repositorio, IProveedorCatalogoAsesor catalogo, IClienteIaAsesor ia, IParametrosAsesor parametros,
            Func<ILectorDisponiblesProductos> disponibles, Action<Exception> registrar = null, Func<string, Task<NivelVigenteClub>> nivelClub = null,
            Func<DateTime> ahora = null, IFotosProductoAlmacen fotos = null)
        {
            this.nivelClub = nivelClub ?? (cliente => NivelClubLogin.Leer(new ServicioClub(), Constantes.Empresas.EMPRESA_POR_DEFECTO, cliente));
            this.ahora = ahora ?? (() => DateTime.Now);
            this.repositorio = repositorio ?? throw new ArgumentNullException(nameof(repositorio));
            this.catalogo = catalogo ?? throw new ArgumentNullException(nameof(catalogo));
            this.ia = ia ?? throw new ArgumentNullException(nameof(ia));
            this.parametros = parametros ?? throw new ArgumentNullException(nameof(parametros));
            this.registrar = registrar ?? (ex => ElmahHelper.Log(ex, "Sistema (asesor)"));
            tarjetas = new TarjetasAsesor(disponibles, fotos, this.registrar);
        }

        private class Paso
        {
            public string Nombre;
            public RespuestaChatIa Chat;
            public RespuestaEmbeddingsIa Embeddings;
            public string Modelo;

            public PasoAsesorDTO DTO() => new PasoAsesorDTO
            {
                Paso = Nombre,
                Milisegundos = Chat?.Milisegundos ?? Embeddings?.Milisegundos ?? 0,
                TokensEntrada = Chat?.TokensEntrada ?? Embeddings?.Tokens ?? 0,
                TokensSalida = Chat?.TokensSalida ?? 0,
                Coste = Chat != null ? PreciosIaAsesor.Chat(Modelo, Chat.TokensEntrada, Chat.TokensSalida) : PreciosIaAsesor.Embeddings(Embeddings?.Tokens ?? 0)
            };
        }

        /// <summary>Las líneas de la charla desde la última pregunta nueva («Persona: …» y «Asesora: …»).</summary>
        public static List<string> Historial(IReadOnlyList<MensajeHistorialAsesor> mensajes)
        {
            List<string> h = new List<string>();
            if (mensajes == null || mensajes.Count == 0)
            {
                return h;
            }
            int desde = 0;
            for (int i = mensajes.Count - 1; i >= 0; i--)
            {
                if (!mensajes[i].EsContinuacion)
                {
                    desde = i;
                    break;
                }
            }
            foreach (MensajeHistorialAsesor m in mensajes.Skip(desde))
            {
                h.Add(ReglaRespuestaAsesor.MARCA_PERSONA + m.Pregunta);
                if (!string.IsNullOrEmpty(m.PreguntaClave))
                {
                    h.Add(ReglaRespuestaAsesor.MARCA_ASESORA + m.PreguntaClave);
                }
            }
            return h;
        }

        private async Task<JObject> ChatJson(string paso, string modelo, string sistema, string usuario, int tokens, List<Paso> pasos)
        {
            RespuestaChatIa r = await ia.ChatJsonAsync(modelo, sistema, usuario, tokens).ConfigureAwait(false);
            lock (pasos)
            {
                pasos.Add(new Paso { Nombre = paso, Chat = r, Modelo = modelo });
            }
            JToken token;
            try
            {
                token = TextoPython.Leer(r.Contenido);
            }
            catch (JsonException ex)
            {
                throw new AsesorIaException($"El paso {paso} ha devuelto algo que no es JSON.", null, ex);
            }
            if (!(token is JObject))
            {
                throw new AsesorIaException($"El paso {paso} no ha devuelto un objeto JSON.");
            }
            return (JObject)TextoPython.SinNull(token);
        }

        private string Texto(CatalogoAsesor c, string clave)
        {
            string t = c.Texto(clave);
            if (string.IsNullOrWhiteSpace(t))
            {
                throw new AsesorSinDatosException($"Falta el texto {clave} del asesor: impórtelo antes de usarlo.");
            }
            return t;
        }

        /// <summary>El usuario se guarda en 50 caracteres (el correo de un cliente de la tienda puede ser más largo): se compara igual.</summary>
        internal static bool MismoUsuario(string guardado, string usuario)
        {
            string Corto(string s)
            {
                string x = (s ?? string.Empty).Trim();
                return x.Length > 50 ? x.Substring(0, 50).TrimEnd() : x;
            }
            return string.Equals(Corto(guardado), Corto(usuario), StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>Lo que se sabe de los topes de quien pregunta, para la respuesta.</summary>
        private class Cuota
        {
            public int? TopeDia;
            public int? Restantes;
            public string NivelClub;
        }

        /// <summary>Las familias de ingredientes; si el texto no es válido (la importación no lo deja), sin familias y a ELMAH.</summary>
        private IReadOnlyDictionary<string, List<string>> Familias(CatalogoAsesor cat)
        {
            try
            {
                return ReglaFiltrosAsesor.Familias(Texto(cat, TextosAsesor.FAMILIAS_INGREDIENTES));
            }
            catch (ArgumentException ex)
            {
                registrar(new Exception("[Buscador asesor] Las familias de ingredientes no son válidas: " + ex.Message, ex));
                return new Dictionary<string, List<string>>();
            }
        }

        /// <summary>El nivel del club, sin lanzar nunca: si falla, no se sabe (y cuenta como el resto).</summary>
        private async Task<NivelVigenteClub> LeerNivelClub(string cliente)
        {
            try
            {
                return await nivelClub(cliente).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                registrar(new Exception("[Buscador asesor] No se ha podido leer el nivel del club: " + ex.Message, ex));
                return null;
            }
        }

        /// <param name="clienteTienda">El cliente del token si pregunta un cliente de la tienda (límites según su nivel del club); null si es
        /// un empleado.</param>
        /// <param name="alPaso">Se llama al empezar cada paso (ENTENDER, BUSCAR, ELEGIR, REPASO, DUDA, JUEZ) con el texto para la pantalla
        /// (<see cref="PasosVivosAsesor"/>). Si falla, la pregunta sigue.</param>
        /// <param name="prueba">«Probar» de la supervisión (18/12/26): la misma pregunta con el catálogo de ahora y lo anterior que se da, sin
        /// mirar de quién es la charla ni el tope de preguntas del usuario (sí el del gasto), sin guardar mensaje (su coste va a
        /// <see cref="ModoPruebaAsesor.GuardarGasto"/>) y siempre con el detalle.</param>
        public async Task<RespuestaPreguntarAsesorDTO> PreguntarAsync(Guid? charla, string pregunta, string usuario, bool conDetalle, string clienteTienda = null,
            Action<string, string> alPaso = null, ModoPruebaAsesor prueba = null)
        {
            void Paso(string paso, string texto)
            {
                if (alPaso == null)
                {
                    return;
                }
                try
                {
                    alPaso(paso, texto);
                }
                catch (Exception ex)
                {
                    registrar(new Exception("[Buscador asesor] No se ha podido avisar del paso " + paso + ": " + ex.Message, ex));
                }
            }

            Stopwatch reloj = Stopwatch.StartNew();
            string q = (pregunta ?? string.Empty).Trim();
            if (q.Length == 0 || q.Length > LARGO_MAXIMO_PREGUNTA)
            {
                throw new ArgumentException("La pregunta tiene que tener entre 1 y 1.000 caracteres.");
            }

            if (charla == Guid.Empty)
            {
                charla = null; // lo que se devuelve con «noEsPregunta» sin charla: la siguiente pregunta la empieza
            }
            string cliente = prueba != null || string.IsNullOrWhiteSpace(clienteTienda) ? null : clienteTienda.Trim();
            List<MensajeHistorialAsesor> mensajes = new List<MensajeHistorialAsesor>();
            CharlaAsesor leida = null;
            if (charla.HasValue && prueba == null)
            {
                leida = await repositorio.LeerCharlaAsync(charla.Value).ConfigureAwait(false);
                if (leida == null || !MismoUsuario(leida.Usuario, usuario)
                    || !string.Equals(leida.Cliente?.Trim() ?? string.Empty, cliente ?? string.Empty, StringComparison.OrdinalIgnoreCase))
                {
                    throw new AsesorNoEncontradoException(MENSAJE_CHARLA_NO_ENCONTRADA);
                }
            }

            // Un número o una referencia no es una pregunta (30/12/26): ni modelo, ni mensaje, ni topes. Dentro de una charla en la que el
            // asesor acaba de preguntar algo, sí puede ser la contestación (una edad, un fototipo): esa sigue su camino.
            if (prueba == null && ReglaCodigoAsesor.EsCodigo(q))
            {
                mensajes = leida == null ? mensajes : await repositorio.LeerHistorialAsync(leida.Id).ConfigureAwait(false) ?? mensajes;
                if (string.IsNullOrWhiteSpace(mensajes.LastOrDefault()?.PreguntaClave))
                {
                    return await NoEsPregunta(charla, q, cliente == null, reloj).ConfigureAwait(false);
                }
            }

            // Topes, antes de gastar
            Cuota cuota = new Cuota();
            if (cliente != null)
            {
                // Un cliente de la tienda: según su nivel del club (ReglaLimitesClientesAsesor); su gasto va aparte del de los empleados
                ParametrosClientesAsesor pc = parametros.Clientes() ?? new ParametrosClientesAsesor();
                SituacionClienteAsesor situacion = new SituacionClienteAsesor
                {
                    Club = await LeerNivelClub(cliente).ConfigureAwait(false),
                    EsNueva = leida == null,
                    PreguntasNuevasHoy = await repositorio.PreguntasNuevasHoyClienteAsync(cliente).ConfigureAwait(false),
                    MensajesConversacion = leida?.Mensajes ?? 0,
                    UltimaActividadConversacion = leida?.UltimaActividad,
                    Ahora = ahora(),
                    GastoClientesHoy = await repositorio.GastoHoyClientesAsync().ConfigureAwait(false)
                };
                DecisionLimitesAsesor decision = ReglaLimitesClientesAsesor.Decidir(pc, situacion);
                if (!decision.Puede)
                {
                    throw new AsesorTopeException(decision.Mensaje, decision.Codigo, decision.Estado);
                }
                cuota = new Cuota { TopeDia = decision.TopeDia, Restantes = decision.PreguntasRestantes, NivelClub = decision.NivelClub };
            }
            else if (prueba != null)
            {
                // Probar: solo el tope del gasto de los empleados (no es una pregunta del usuario)
                if (await repositorio.GastoHoyAsync().ConfigureAwait(false) >= parametros.GastoDiaUsd())
                {
                    throw new AsesorTopeException("El asesor ha llegado al gasto máximo de hoy. Mañana volverá a estar disponible.");
                }
            }
            else
            {
                int tope = parametros.PreguntasDia();
                int hoy = await repositorio.PreguntasHoyAsync(usuario).ConfigureAwait(false);
                if (hoy >= tope)
                {
                    throw new AsesorTopeException($"Ha llegado al máximo de {tope} preguntas al asesor por hoy. Mañana podrá seguir.");
                }
                decimal topeGasto = parametros.GastoDiaUsd();
                if (await repositorio.GastoHoyAsync().ConfigureAwait(false) >= topeGasto)
                {
                    throw new AsesorTopeException("El asesor ha llegado al gasto máximo de hoy. Mañana volverá a estar disponible.");
                }
                cuota = new Cuota { TopeDia = tope, Restantes = Math.Max(0, tope - hoy - 1) };
            }
            if (prueba != null)
            {
                mensajes = prueba.Historial ?? new List<MensajeHistorialAsesor>();
            }
            else if (charla.HasValue)
            {
                mensajes = await repositorio.LeerHistorialAsync(charla.Value).ConfigureAwait(false) ?? new List<MensajeHistorialAsesor>();
            }

            CatalogoAsesor cat = await catalogo.ObtenerAsync().ConfigureAwait(false);
            if (cat.Productos.Count == 0)
            {
                throw new AsesorSinDatosException("El asesor todavía no tiene productos con los que contestar.");
            }
            foreach (string clave in TextosAsesor.TODOS)
            {
                Texto(cat, clave);
            }
            string modelo = parametros.Modelo();
            List<Paso> pasos = new List<Paso>();
            List<string> h = Historial(mensajes);
            bool esContinuacion = false;
            string entera = q;
            JObject entendido = null;
            JObject clase = null;
            string tipo = TiposPreguntaAsesor.RECOMENDAR;
            RespuestaAsesor respuesta = null;
            RespuestaDudaAsesor duda = null;
            ResultadoBusquedaAsesor busqueda = null;
            ResultadoDudaAsesor preparada = null;
            FiltroAsesor filtro = null;
            List<ProductoAsesor> candidatos = new List<ProductoAsesor>();
            string medicacion = Texto(cat, TextosAsesor.MEDICACION);
            string continuada = h.Count > 0 ? string.Join("\n", h.Concat(new[] { ReglaRespuestaAsesor.MARCA_PERSONA + q })) : q;

            if (EsMedicacion(continuada, medicacion))
            {
                // Por programa y sin preguntar al modelo, mirando toda la charla: medicación o enfermedad
                respuesta = ReglaRespuestaAsesor.CorteMedicacion();
                esContinuacion = h.Count > 0;
                entera = continuada;
            }
            else if (ReglaRespuestaAsesor.EsEmbarazo(q))
            {
                // Por programa, sin preguntar al modelo
                respuesta = ReglaRespuestaAsesor.CorteEmbarazo();
                esContinuacion = h.Count > 0;
            }
            else
            {
                Paso(PasosVivosAsesor.ENTENDER, PasosVivosAsesor.TextoEntender);
                string entender = Texto(cat, TextosAsesor.ENTENDER);
                string textoClase = Texto(cat, TextosAsesor.CLASE);
                if (h.Count > 0)
                {
                    // SIGUE, ENTENDER y CLASE a la vez: la clasificación no suma tiempo
                    Task<JObject> sigue = ChatJson("SIGUE", modelo, Texto(cat, TextosAsesor.SIGUE), string.Join("\n", h) + "\nÚLTIMO MENSAJE: " + q, TOKENS_SIGUE, pasos);
                    Task<JObject> entenderContinuada = ChatJson("ENTENDER", modelo, entender, continuada, TOKENS_ENTENDER, pasos);
                    Task<JObject> claseContinuada = ChatJson("CLASE", modelo, textoClase, continuada, ReglaDudaAsesor.TOKENS_CLASE, pasos);
                    await Task.WhenAll(sigue, entenderContinuada, claseContinuada).ConfigureAwait(false);
                    JToken valor = TextoPython.Get(sigue.Result, "sigue");
                    if (valor != null && valor.Type == JTokenType.Boolean && !valor.Value<bool>())
                    {
                        Task<JObject> entenderNueva = ChatJson("ENTENDER (pregunta nueva)", modelo, entender, q, TOKENS_ENTENDER, pasos);
                        Task<JObject> claseNueva = ChatJson("CLASE (pregunta nueva)", modelo, textoClase, q, ReglaDudaAsesor.TOKENS_CLASE, pasos);
                        await Task.WhenAll(entenderNueva, claseNueva).ConfigureAwait(false);
                        entendido = entenderNueva.Result;
                        clase = claseNueva.Result;
                    }
                    else
                    {
                        esContinuacion = true;
                        entera = continuada;
                        entendido = entenderContinuada.Result;
                        clase = claseContinuada.Result;
                    }
                }
                else
                {
                    Task<JObject> entenderNueva = ChatJson("ENTENDER", modelo, entender, q, TOKENS_ENTENDER, pasos);
                    Task<JObject> claseNueva = ChatJson("CLASE", modelo, textoClase, q, ReglaDudaAsesor.TOKENS_CLASE, pasos);
                    await Task.WhenAll(entenderNueva, claseNueva).ConfigureAwait(false);
                    entendido = entenderNueva.Result;
                    clase = claseNueva.Result;
                }
                tipo = TiposPreguntaAsesor.De(clase);

                respuesta = ReglaRespuestaAsesor.Corte(entendido, entera);
                if (respuesta == null && tipo == TiposPreguntaAsesor.DUDA)
                {
                    Paso(PasosVivosAsesor.DUDA, PasosVivosAsesor.TextoDuda);
                    float[][] v = await Vectores(cat, DudaAsesor.TextosVectores(entera, clase), pasos).ConfigureAwait(false);
                    preparada = DudaAsesor.Preparar(cat, entera, clase, v[0], v[1]);
                    string textoDuda = Texto(cat, TextosAsesor.DUDA);
                    JObject primera = await ChatJson("DUDA", modelo, textoDuda, preparada.Mensaje, ReglaDudaAsesor.TOKENS_DUDA, pasos).ConfigureAwait(false);
                    JObject juez = null;
                    JObject corregida = null;
                    if (ReglaDudaAsesor.HayQueJuzgar(primera, clase))
                    {
                        Paso(PasosVivosAsesor.JUEZ, PasosVivosAsesor.TextoJuez);
                        juez = await ChatJson("JUEZ", modelo, Texto(cat, TextosAsesor.JUEZ), ReglaDudaAsesor.MensajeJuez(entera, primera), ReglaDudaAsesor.TOKENS_JUEZ, pasos).ConfigureAwait(false);
                        if (ReglaDudaAsesor.HayQueCorregir(juez))
                        {
                            corregida = await ChatJson("DUDA (repaso)", modelo, textoDuda,
                                ReglaDudaAsesor.MensajeRepaso(preparada.Mensaje, Texto(cat, TextosAsesor.DUDA_REPASO), juez), ReglaDudaAsesor.TOKENS_DUDA, pasos).ConfigureAwait(false);
                        }
                    }
                    duda = ReglaDudaAsesor.Procesar(primera, juez, corregida, cat, preparada);
                    respuesta = new RespuestaAsesor();
                }
                else if (respuesta == null)
                {
                    // v4: fuera lo que lleva lo que no quiere y, si pide un producto, los aparatos (por programa)
                    Paso(PasosVivosAsesor.BUSCAR, PasosVivosAsesor.TextoBuscar(cat.Productos.Count));
                    filtro = ReglaFiltrosAsesor.Preparar(cat, entendido, Familias(cat));
                    float[][] v = await Vectores(cat, new[] { entera, BuscadorAsesor.Busqueda(entendido, entera) }, pasos).ConfigureAwait(false);
                    busqueda = BuscadorAsesor.Buscar(cat, entera, entendido, v[0], v[1], filtro.Dentro);
                    busqueda.MensajeElegir = ReglaFiltrosAsesor.MensajeElegir(busqueda.MensajeElegir, filtro, Texto(cat, TextosAsesor.NOTA_SIN));
                    candidatos = busqueda.Candidatos.Select(i => cat.Productos[i]).ToList();
                    Paso(PasosVivosAsesor.ELEGIR, PasosVivosAsesor.TextoElegir);
                    JObject elegir = await ChatJson("ELEGIR", modelo, Texto(cat, TextosAsesor.ELEGIR), busqueda.MensajeElegir, TOKENS_ELEGIR, pasos).ConfigureAwait(false);
                    ReglaRespuestaAsesor.ArreglarReferencias(elegir, busqueda.MensajeElegir);
                    respuesta = ReglaRespuestaAsesor.Procesar(elegir, candidatos, entera);
                    if (respuesta.PreguntaClave != null)
                    {
                        Paso(PasosVivosAsesor.REPASO, PasosVivosAsesor.TextoRepaso);
                        JObject repaso = await ChatJson("REPASO", modelo, Texto(cat, TextosAsesor.REPASO),
                            ReglaRespuestaAsesor.MensajeRepaso(entera, respuesta), TOKENS_REPASO, pasos).ConfigureAwait(false);
                        ReglaRespuestaAsesor.AplicarRepaso(respuesta, repaso);
                    }
                    ReglaRespuestaAsesor.Avisos(respuesta, entendido, candidatos);
                    List<string> porQuesAntes = ReglaPulidoAsesor.Foto(respuesta);
                    ReglaRespuestaAsesor.Final(respuesta);
                    ReglaFiltrosAsesor.Aplicar(respuesta, entendido, filtro, cat);
                    ReglaPulidoAsesor.Aplicar(respuesta, porQuesAntes, filtro?.Sin);
                }
            }
            if (duda == null)
            {
                tipo = TiposPreguntaAsesor.RECOMENDAR;
            }

            List<PasoAsesorDTO> pasosDTO = pasos.Select(p => p.DTO()).ToList();
            DetalleAsesorDTO detalle = new DetalleAsesorDTO
            {
                Entendido = entendido,
                Clase = clase,
                Candidatos = candidatos.Select(p => new CandidatoAsesorDTO { Producto = p.Producto, Nombre = p.Nombre }).ToList(),
                CriteriosUsados = busqueda != null
                    ? busqueda.CriteriosPersonas.Concat(busqueda.Criterios).Select(i => cat.Criterios[i].Clave).ToList()
                    : duda != null ? duda.Criterios.Select(i => cat.Criterios[i].Clave).ToList() : new List<string>(),
                AvisosUsados = (busqueda?.Avisos ?? preparada?.Avisos ?? new List<int>()).Select(i => cat.Criterios[i].Clave).ToList(),
                PreguntaDescartada = respuesta.PreguntaDescartada,
                Corte = respuesta.Corte,
                Cita = duda?.Cita,
                Juez = duda?.Juez,
                Corregida = duda?.Corregida,
                Sin = filtro?.Sin,
                Quitados = filtro?.Quitados ?? 0,
                Pasos = pasosDTO,
                Coste = pasosDTO.Sum(p => p.Coste),
                Modelo = modelo,
                VersionesTextos = cat.Versiones
            };
            RespuestaPreguntarAsesorDTO dto = new RespuestaPreguntarAsesorDTO
            {
                Charla = charla ?? Guid.NewGuid(),
                EsContinuacion = esContinuacion,
                PreguntaClave = respuesta.PreguntaClave,
                SegunRespuesta = respuesta.SegunRespuesta.Select(x => new SegunRespuestaAsesorDTO { Si = x.Si, Producto = x.Producto, Nombre = x.Nombre, PorQue = x.PorQue }).ToList(),
                Opciones = respuesta.Opciones.Select(o => new OpcionAsesorDTO
                {
                    Producto = o.Producto,
                    Nombre = o.Nombre,
                    Familia = o.Familia,
                    PorQue = o.PorQue
                }).ToList(),
                Aviso = respuesta.Aviso,
                Tipo = tipo,
                Respuesta = duda?.Respuesta,
                Sabe = duda?.Sabe,
                Nombrados = (duda?.Nombrados ?? new List<NombradoAsesor>()).Select(n => new NombradoAsesorDTO
                {
                    Producto = n.Producto,
                    Nombre = n.Nombre
                }).ToList(),
                PreguntasRestantes = cuota.Restantes,
                TopeDia = cuota.TopeDia,
                NivelClub = cuota.NivelClub,
                // El juego (18/12/26): cuenta la pregunta nueva de un empleado que es una pregunta de verdad (30/12/26)
                CuentaParaElJuego = cliente == null && !esContinuacion && ReglaPuntosAsesor.MotivoNoPuntua(q, respuesta.Corte) == null,
                MotivoSinPunto = cliente == null && !esContinuacion ? ReglaPuntosAsesor.MotivoNoPuntua(q, respuesta.Corte) : null
            };
            // El disponible de opciones y nombrados (a todos, como siempre); lo de la tarjeta y el de «según la respuesta», solo a empleados
            // (una sola lectura del disponible y una de las fotos)
            IEnumerable<ITarjetaAsesor> conDisponible = dto.Opciones.Cast<ITarjetaAsesor>().Concat(dto.Nombrados);
            await tarjetas.Completar(cat, cliente == null ? conDisponible.Concat(dto.SegunRespuesta) : conDisponible, true, cliente == null).ConfigureAwait(false);
            dto.Milisegundos = reloj.ElapsedMilliseconds;

            if (prueba != null)
            {
                dto.CuentaParaElJuego = false;
                try
                {
                    if (prueba.GuardarGasto != null)
                    {
                        await prueba.GuardarGasto(modelo, pasosDTO.Sum(p => p.TokensEntrada), pasosDTO.Sum(p => p.TokensSalida), detalle.Coste).ConfigureAwait(false);
                    }
                }
                catch (Exception ex)
                {
                    registrar(new Exception("[Buscador asesor] No se ha podido apuntar el gasto de «Probar»: " + ex.Message, ex));
                }
                dto.Detalle = detalle;
                return dto;
            }

            try
            {
                dto.Mensaje = await repositorio.GuardarMensajeAsync(new MensajeAsesorNuevo
                {
                    Charla = dto.Charla,
                    Usuario = usuario,
                    Cliente = cliente,
                    Pregunta = q,
                    EsContinuacion = esContinuacion,
                    PreguntaClave = dto.PreguntaClave,
                    Entendido = entendido?.ToString(Formatting.None),
                    Respuesta = JsonConvert.SerializeObject(new { dto.PreguntaClave, dto.SegunRespuesta, dto.Opciones, dto.Aviso, dto.Tipo, dto.Respuesta, dto.Sabe, dto.Nombrados }),
                    Detalle = JsonConvert.SerializeObject(new { detalle.Candidatos, detalle.CriteriosUsados, detalle.AvisosUsados, detalle.PreguntaDescartada, detalle.Corte, detalle.Clase, detalle.Cita, detalle.Juez, detalle.Corregida, detalle.Sin, detalle.Quitados }),
                    VersionesTextos = cat.Versiones,
                    Modelo = modelo,
                    TokensEntrada = pasosDTO.Sum(p => p.TokensEntrada),
                    TokensSalida = pasosDTO.Sum(p => p.TokensSalida),
                    Coste = detalle.Coste,
                    Pasos = JsonConvert.SerializeObject(pasosDTO.Select(p => new { p.Paso, p.Milisegundos })),
                    Milisegundos = (int)Math.Min(int.MaxValue, dto.Milisegundos)
                }).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                // La respuesta ya está pagada: sale igual, sin número de mensaje
                registrar(new Exception("[Buscador asesor] No se ha podido guardar el mensaje: " + ex.Message, ex));
            }
            if (conDetalle)
            {
                dto.Detalle = detalle;
            }
            return dto;
        }

        /// <summary>La contestación a un código: el producto que es (una lectura por clave) o que escriba su duda con una frase.</summary>
        private async Task<RespuestaPreguntarAsesorDTO> NoEsPregunta(Guid? charla, string q, bool esEmpleado, Stopwatch reloj)
        {
            ProductoLeidoAsesor producto = null;
            string referencia = ReglaCodigoAsesor.Referencia(q);
            if (referencia != null)
            {
                try
                {
                    producto = await repositorio.LeerProductoAsync(referencia).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    registrar(new Exception("[Buscador asesor] No se ha podido buscar el producto " + referencia + ": " + ex.Message, ex));
                }
            }
            return new RespuestaPreguntarAsesorDTO
            {
                // Sin charla, vacía: una inventada aquí no existiría en la base de datos y la siguiente pregunta daría 404
                Charla = charla ?? Guid.Empty,
                Tipo = TiposPreguntaAsesor.NO_ES_PREGUNTA,
                Aviso = ReglaNoEsPreguntaAsesor.Aviso(producto),
                ProductoBuscado = ReglaNoEsPreguntaAsesor.Producto(producto),
                MotivoSinPunto = esEmpleado ? ReglaPuntosAsesor.MotivoNoPuntua(q, null) : null,
                Milisegundos = reloj.ElapsedMilliseconds
            };
        }

        private static bool EsMedicacion(string texto, string patron)
        {
            try
            {
                return ReglaRespuestaAsesor.EsMedicacion(texto, patron);
            }
            catch (ArgumentException ex)
            {
                throw new AsesorSinDatosException("El texto MEDICACION del asesor no es una expresión válida: vuelva a importarlo.", ex);
            }
        }

        /// <summary>Los vectores de los textos de la pregunta (una llamada), comprobando su forma.</summary>
        private async Task<float[][]> Vectores(CatalogoAsesor cat, string[] textos, List<Paso> pasos)
        {
            RespuestaEmbeddingsIa e = await ia.EmbeddingsAsync(PreciosIaAsesor.MODELO_EMBEDDINGS, textos).ConfigureAwait(false);
            lock (pasos)
            {
                pasos.Add(new Paso { Nombre = "VECTORES", Embeddings = e });
            }
            if (e?.Vectores == null || e.Vectores.Count != textos.Length || e.Vectores.Any(v => v == null || v.Length != cat.Dimension))
            {
                throw new AsesorIaException("Los vectores de la pregunta no tienen la forma esperada.");
            }
            return e.Vectores.ToArray();
        }

        /// <summary>Valorar un mensaje: quien lo preguntó o Dirección e Informática. Idempotente por usuario (la segunda vez la cambia).</summary>
        public async Task ValorarAsync(int mensaje, string usuario, bool esGestion, ValoracionAsesorDTO valoracion)
        {
            string dueno = await repositorio.LeerUsuarioMensajeAsync(mensaje).ConfigureAwait(false);
            if (dueno == null || (!esGestion && !MismoUsuario(dueno, usuario)))
            {
                throw new AsesorNoEncontradoException(MENSAJE_MENSAJE_NO_ENCONTRADO);
            }
            await repositorio.GuardarValoracionAsync(mensaje, usuario, valoracion).ConfigureAwait(false);
        }

        public Task<PaginaMensajesAsesorDTO> MensajesAsync(DateTime desde, DateTime hastaExclusive, string nota, int pagina, int tamano) =>
            repositorio.LeerMensajesAsync(desde, hastaExclusive, nota, pagina, tamano);

        public async Task<EstadoAsesorDTO> EstadoAsync()
        {
            EstadoBdAsesor bd = await repositorio.LeerEstadoAsync().ConfigureAwait(false);
            DatosCatalogoAsesor datos = await repositorio.LeerDatosCatalogoAsync().ConfigureAwait(false);
            List<HuellaVectorAsesor> huellas = await repositorio.LeerHuellasVectoresAsync().ConfigureAwait(false);
            List<VectorPendienteAsesor> pendientes = ReglaVectoresAsesor.Pendientes(datos, huellas, PreciosIaAsesor.MODELO_EMBEDDINGS);
            CatalogoAsesor actual = catalogo.Actual;
            return new EstadoAsesorDTO
            {
                FichasActivas = bd.FichasActivas,
                CriteriosActivos = bd.CriteriosActivos,
                FichasFuera = datos.FichasFuera.Count,
                ProductosEnCatalogo = actual?.Productos.Count ?? 0,
                CriteriosEnCatalogo = actual?.Criterios.Count ?? 0,
                VectoresProductosPendientes = pendientes.Count(p => p.Tipo == TiposVectorAsesor.PRODUCTO),
                VectoresCriteriosPendientes = pendientes.Count(p => p.Tipo == TiposVectorAsesor.CRITERIO),
                VersionesTextos = datos.Textos.Values.ToDictionary(t => t.Clave, t => t.Version),
                TextosQueFaltan = TextosAsesor.TODOS.Where(t => !datos.Textos.ContainsKey(t)).ToList(),
                PreguntasHoy = bd.PreguntasHoy,
                GastoHoyUsd = bd.GastoHoy,
                GastoHoyClientesUsd = bd.GastoHoyClientes,
                ClientesAbiertos = parametros.Clientes()?.Abierto ?? false,
                TopeGastoDiaClientesUsd = parametros.Clientes()?.GastoDiaUsd ?? ReglaLimitesClientesAsesor.GASTO_DIA_POR_DEFECTO,
                GastoMesUsd = bd.GastoMes,
                Modo = parametros.Modo().ToString(),
                UsuariosEnLaLista = ReglaPermisosAsesor.InterpretarUsuarios(parametros.Usuarios()).Count,
                Modelo = parametros.Modelo(),
                TopePreguntasDia = parametros.PreguntasDia(),
                TopeGastoDiaUsd = parametros.GastoDiaUsd(),
                CatalogoCargadoUtc = actual?.CargadoUtc,
                RecalculandoVectores = ServicioVectoresAsesor.EnMarcha
            };
        }
    }
}
