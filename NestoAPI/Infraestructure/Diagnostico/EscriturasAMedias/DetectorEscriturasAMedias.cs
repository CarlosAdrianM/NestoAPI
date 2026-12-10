using Elmah;
using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Transactions;
using System.Web;

namespace NestoAPI.Infraestructure.Diagnostico.EscriturasAMedias
{
    /// <summary>Lo que se apunta en ELMAH de una escritura a medias.</summary>
    public sealed class EntradaEscrituraAMedias
    {
        /// <summary>Primera línea (la que se ve en la lista de ELMAH, ≤ 500).</summary>
        public string Mensaje { get; set; }
        /// <summary>Todo: usuario, tablas, fallos, respuesta.</summary>
        public string Detalle { get; set; }
        public string Usuario { get; set; }
    }

    /// <summary>
    /// Incidencia 1629: LA REGLA (pura) del detector. Registra solo si: encendido, la acción no la declara esperada, la petición acabó en
    /// ≥ 400 o con excepción (o el job falló) y hay escrituras CONFIRMADAS que cuentan (fuera de las exclusiones). Y el texto.
    /// </summary>
    public static class ReglaEscrituraAMedias
    {
        public const string PREFIJO = "[Escritura a medias]";
        public const string TIPO_ELMAH = "EscrituraAMedias";
        public const int LONGITUD_MENSAJE = 500;
        public const int LONGITUD_RESPUESTA = 1000;
        public const int LONGITUD_DETALLE = 8000;
        public const int GRUPOS_EN_MENSAJE = 8;

        public static bool DebeRegistrar(int? codigo, bool huboExcepcion, ResumenEscrituras resumen)
        {
            if (resumen == null || resumen.EscrituraParcialEsperada)
            {
                return false;
            }
            bool fallo = huboExcepcion || (codigo.HasValue && codigo.Value >= 400);
            return fallo && resumen.ConfirmadasQueCuentan > 0;
        }

        /// <summary>«LinPedidoVta U×3, PreExtrProducto I×3, EXEC prdAlgo ✗».</summary>
        public static string Lista(IEnumerable<GrupoEscrituras> grupos, int maximo)
        {
            List<string> trozos = new List<string>();
            List<GrupoEscrituras> todos = grupos.ToList();
            foreach (GrupoEscrituras g in todos.Take(maximo))
            {
                trozos.Add(Trozo(g));
            }
            if (todos.Count > maximo)
            {
                trozos.Add($"y {todos.Count - maximo} más");
            }
            return string.Join(", ", trozos);
        }

        private static string Trozo(GrupoEscrituras g)
        {
            var texto = new StringBuilder(g.Nombre);
            if (g.Confirmadas > 0)
            {
                _ = texto.Append(g.Tipo == TipoEscritura.Exec && g.Confirmadas == 1 ? string.Empty : "×" + g.Confirmadas);
            }
            if (g.Fallidas > 0)
            {
                _ = texto.Append(" ✗").Append(g.Fallidas > 1 ? "×" + g.Fallidas : string.Empty);
            }
            return texto.ToString();
        }

        public static EntradaEscrituraAMedias Texto(string origen, string resultado, string usuario, ResumenEscrituras resumen, string respuesta,
            Exception excepcion, string plantillaRuta = null)
        {
            List<GrupoEscrituras> cuentan = resumen.Grupos.Where(g => g.Cuenta && g.Confirmadas > 0).ToList();
            List<GrupoEscrituras> fallidos = resumen.Grupos.Where(g => g.Fallidas > 0 && !(g.Cuenta && g.Confirmadas > 0)).ToList();
            List<GrupoEscrituras> noCuentan = resumen.Grupos.Where(g => !g.Cuenta && g.Confirmadas > 0).ToList();

            string lista = Lista(cuentan.Concat(fallidos), GRUPOS_EN_MENSAJE);
            string mensaje = ContextoEscrituras.Recortar($"{PREFIJO} {origen} → {resultado}: {lista}", LONGITUD_MENSAJE - 1);

            var detalle = new StringBuilder();
            _ = detalle.AppendLine($"{PREFIJO} {origen} → {resultado}");
            if (!string.IsNullOrWhiteSpace(plantillaRuta))
            {
                _ = detalle.AppendLine("Ruta: " + plantillaRuta);
            }
            _ = detalle.AppendLine("Usuario: " + (string.IsNullOrWhiteSpace(usuario) ? "(sin usuario)" : usuario));
            _ = detalle.AppendLine("Ha quedado guardado (cuenta): " + Lista(cuentan, ContextoEscrituras.MAXIMO_GRUPOS));
            if (fallidos.Count > 0)
            {
                _ = detalle.AppendLine("Falló: " + Lista(fallidos, ContextoEscrituras.MAXIMO_GRUPOS));
            }
            if (noCuentan.Count > 0)
            {
                _ = detalle.AppendLine("También guardado, no cuenta (rastro): " + Lista(noCuentan, ContextoEscrituras.MAXIMO_GRUPOS));
            }
            List<GrupoEscrituras> deshechos = resumen.Grupos.Where(g => g.Descartadas > 0).ToList();
            if (deshechos.Count > 0)
            {
                _ = detalle.AppendLine("Deshecho (rollback): " + string.Join(", ", deshechos.Select(g => g.Nombre + "×" + g.Descartadas)));
            }
            if (resumen.Pendientes > 0)
            {
                _ = detalle.AppendLine($"Sin confirmar al terminar (transacción sin commit visto): {resumen.Pendientes}");
            }
            if (resumen.Desbordado)
            {
                _ = detalle.AppendLine("(Demasiadas escrituras: la lista no está completa.)");
            }
            foreach (string fallo in resumen.MensajesFallo)
            {
                _ = detalle.AppendLine("Error SQL: " + fallo);
            }
            if (!string.IsNullOrWhiteSpace(respuesta))
            {
                _ = detalle.AppendLine("Respuesta: " + ContextoEscrituras.Recortar(respuesta.Trim(), LONGITUD_RESPUESTA));
            }
            if (excepcion != null)
            {
                _ = detalle.AppendLine("Excepción: " + ContextoEscrituras.Recortar(excepcion.GetType().Name + ": " + InterceptorEscriturasAMedias.MensajeSql(excepcion), LONGITUD_RESPUESTA));
            }
            _ = detalle.AppendLine("Ver docs/claude/plataforma-avisos.md, «Red de seguridad contra datos a medias».");

            return new EntradaEscrituraAMedias
            {
                Mensaje = mensaje,
                Detalle = ContextoEscrituras.Recortar(detalle.ToString(), LONGITUD_DETALLE),
                Usuario = usuario
            };
        }
    }

    /// <summary>
    /// Interruptor ParametrosUsuario empresa 1, «(defecto)», <see cref="CLAVE"/>: sin fila o cualquier valor = ENCENDIDO (solo registra);
    /// «0» = apagado. Caché de <see cref="MINUTOS_CACHE"/> minutos, lectura fuera de la transacción ambiente. Nunca lanza (si falla, encendido).
    /// </summary>
    public static class InterruptorEscrituraAMedias
    {
        public const string CLAVE = "Diagnostico.EscrituraAMedias";
        public const int MINUTOS_CACHE = 5;
        internal const string USUARIO_DEFECTO = "(defecto)";
        private static readonly object bloqueo = new object();
        private static bool? cache;
        private static DateTime caduca;
        private static bool leyendo;

        /// <summary>Para los tests (null = ParametrosUsuario).</summary>
        internal static ILectorParametrosUsuario Lector { get; set; }
        /// <summary>Para los tests: null = leer.</summary>
        internal static Func<bool> Forzado { get; set; }

        public static bool Encendido()
        {
            try
            {
                if (Forzado != null)
                {
                    return Forzado();
                }
                lock (bloqueo)
                {
                    if (cache.HasValue && DateTime.Now < caduca)
                    {
                        return cache.Value;
                    }
                    // Mientras se lee, los demás usan lo que había (o encendido): una sola lectura a la vez
                    if (leyendo)
                    {
                        return cache ?? true;
                    }
                    leyendo = true;
                }
                bool encendido;
                try
                {
                    using (new TransactionScope(TransactionScopeOption.Suppress))
                    {
                        encendido = Interpretar((Lector ?? new LectorParametrosUsuario()).LeerParametroSinDefecto(
                            Constantes.Empresas.EMPRESA_POR_DEFECTO, USUARIO_DEFECTO, CLAVE));
                    }
                }
                catch
                {
                    encendido = true;
                }
                lock (bloqueo)
                {
                    cache = encendido;
                    caduca = DateTime.Now.AddMinutes(MINUTOS_CACHE);
                    leyendo = false;
                }
                return encendido;
            }
            catch
            {
                return true;
            }
        }

        public static bool Interpretar(string valor) => valor?.Trim() != "0";

        internal static void Olvidar()
        {
            lock (bloqueo)
            {
                cache = null;
                caduca = DateTime.MinValue;
                leyendo = false;
                Forzado = null;
                Lector = null;
            }
        }
    }

    /// <summary>
    /// Incidencia 1629 (Carlos 10/12/26), capa 1 de la red de seguridad contra datos a medias: SOLO REGISTRA. Abre un contexto por petición
    /// (<see cref="EscrituraAMediasHandler"/>) o por job de Hangfire (<see cref="FiltroEscrituraAMediasHangfire"/>), el interceptor de EF apunta
    /// en él las escrituras y, al terminar, si la petición acabó en ≥ 400 (o con excepción) habiendo dejado escrituras confirmadas que cuentan,
    /// UNA entrada en ELMAH «[Escritura a medias] MÉTODO ruta → código: …». No cambia ninguna respuesta y nunca lanza.
    /// </summary>
    public static class DetectorEscriturasAMedias
    {
        private static readonly AsyncLocal<ContextoEscrituras> actual = new AsyncLocal<ContextoEscrituras>();

        /// <summary>Para los tests: dónde se registra (null = ELMAH).</summary>
        internal static Action<EntradaEscrituraAMedias> Registrador { get; set; }

        /// <summary>El contexto de la petición o el job en curso (null fuera de ellos o con el interruptor apagado).</summary>
        public static ContextoEscrituras Actual => actual.Value;

        /// <summary>Abre el contexto y lo deja en el AsyncLocal (llega a todo lo que cuelga de ahí, también tras los await). Null si apagado.</summary>
        public static ContextoEscrituras Abrir(string origen)
        {
            try
            {
                if (!InterruptorEscrituraAMedias.Encendido())
                {
                    actual.Value = null;
                    return null;
                }
                var contexto = new ContextoEscrituras(origen);
                actual.Value = contexto;
                return contexto;
            }
            catch
            {
                return null;
            }
        }

        /// <summary>Para los tests: suelta el contexto del hilo sin registrar nada.</summary>
        internal static void Soltar()
        {
            actual.Value = null;
        }

        /// <summary>La acción declara que su 4xx deja rastro a propósito.</summary>
        public static void MarcarEsperada()
        {
            try
            {
                ContextoEscrituras contexto = actual.Value;
                if (contexto != null)
                {
                    contexto.EscrituraParcialEsperada = true;
                }
            }
            catch
            {
            }
        }

        /// <summary>
        /// Cierra el contexto y, si toca, registra. <paramref name="codigo"/>: el de la respuesta (null si no la hubo); <paramref name="respuesta"/>:
        /// el cuerpo del error, ya en texto. Devuelve la entrada registrada (para los tests) o null. Nunca lanza.
        /// </summary>
        public static EntradaEscrituraAMedias Cerrar(ContextoEscrituras contexto, string origen, int? codigo, string resultado, string usuario,
            string respuesta, Exception excepcion, string plantillaRuta = null)
        {
            try
            {
                if (contexto == null)
                {
                    return null;
                }
                contexto.Cerrar();
                if (ReferenceEquals(actual.Value, contexto))
                {
                    actual.Value = null;
                }
                ResumenEscrituras resumen = contexto.Resumen();
                if (!ReglaEscrituraAMedias.DebeRegistrar(codigo, excepcion != null, resumen))
                {
                    return null;
                }
                EntradaEscrituraAMedias entrada = ReglaEscrituraAMedias.Texto(origen, resultado, usuario, resumen, respuesta, excepcion, plantillaRuta);
                Registrar(entrada);
                return entrada;
            }
            catch
            {
                return null;
            }
        }

        private static void Registrar(EntradaEscrituraAMedias entrada)
        {
            try
            {
                if (Registrador != null)
                {
                    Registrador(entrada);
                    return;
                }
                ElmahHelper.SinTransaccion(() =>
                {
                    HttpContext http = HttpContext.Current;
                    var excepcion = new EscrituraAMediasException(entrada.Mensaje);
                    Error error = http != null ? new Error(excepcion, http) : new Error(excepcion);
                    error.Type = ReglaEscrituraAMedias.TIPO_ELMAH;
                    error.Message = entrada.Mensaje;
                    error.Detail = entrada.Detalle;
                    if (string.IsNullOrWhiteSpace(error.User))
                    {
                        error.User = string.IsNullOrWhiteSpace(entrada.Usuario) ? "Sistema (escritura a medias)" : entrada.Usuario;
                    }
                    _ = ErrorLog.GetDefault(http)?.Log(error);
                });
            }
            catch
            {
            }
        }
    }

    /// <summary>La «excepción» con la que se apunta en ELMAH (nunca se lanza).</summary>
    public sealed class EscrituraAMediasException : Exception
    {
        public EscrituraAMediasException(string mensaje) : base(mensaje)
        {
        }
    }
}
