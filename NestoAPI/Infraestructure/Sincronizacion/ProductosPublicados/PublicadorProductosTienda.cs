using NestoAPI.Models;
using NestoAPI.Models.Sincronizacion;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.Sincronizacion.ProductosPublicados
{
    /// <summary>Lo que ha pasado con una publicación de producto por el punto único.</summary>
    public class ResultadoEnvioProducto
    {
        /// <summary>El mensaje ha salido al bus.</summary>
        public bool Enviado { get; set; }
        public ModoHuellaProductos Modo { get; set; }
        /// <summary>null con la huella apagada o sin tablas (no se ha calculado nada).</summary>
        public MotivoEnvioProducto? Motivo { get; set; }
        public string Huella { get; set; }
    }

    /// <summary>
    /// El ÚNICO punto por el que sale un mensaje de producto (Tabla «Productos») al bus <c>sincronizacion-tablas</c>: la cola de Nesto_sync
    /// (job <c>sincronizar-productos</c> y GET api/Productos/Sync), la ficha de la tienda (PrestashopProductos y sus reintentos) y las
    /// publicaciones a demanda (Publicar/{id}, PublicarTodos). Quien solo conoce <see cref="IGestorProductos"/> pasa por aquí sin
    /// forzar; quien publica a demanda, con <see cref="PublicacionProductos.PublicarForzado"/>.
    /// </summary>
    public interface IPublicadorProductos
    {
        /// <summary>Construye el mensaje, calcula la huella y decide (<see cref="ReglaEnvioProducto"/>). Lanza si Pub/Sub falla (y entonces no se guarda la huella).</summary>
        Task<ResultadoEnvioProducto> Publicar(ProductoDTO dto, string source, string usuario, bool forzar);
    }

    public static class PublicacionProductos
    {
        /// <summary>
        /// Publicación a demanda: se manda sí o sí y se actualiza la huella. Si <paramref name="gestor"/> no es el punto único (un gestor de
        /// prueba), se publica como siempre.
        /// </summary>
        public static Task PublicarForzado(this IGestorProductos gestor, ProductoDTO dto, string source, string usuario)
            => gestor is IPublicadorProductos publicador
                ? publicador.Publicar(dto, source, usuario, forzar: true)
                : gestor.PublicarProductoSincronizar(dto, source, usuario);
    }

    /// <summary>
    /// Sincronización sin repetidos (Carlos 09/12/26). Medido por los receptores la semana del 2 al 8/12: ~13.350 mensajes de Productos de
    /// ~5.400 productos; en la tienda el 85 % no cambiaba nada (2,2 s cada uno) y en Odoo solo 18 eran cambios reales. Aquí se guarda la
    /// huella de lo último ENVIADO de cada producto y, con el interruptor <see cref="ConfiguracionHuellaProductos.CLAVE_MODO"/>:
    /// <list type="bullet">
    /// <item>Apagado: como antes, sin calcular nada.</item>
    /// <item>Sombra (sin fila): se manda TODO como antes, se apunta la huella y se cuenta lo que se habría ahorrado.</item>
    /// <item>Encendido: lo idéntico no se manda (salvo la red de seguridad y lo forzado).</item>
    /// </list>
    /// Sin las tablas, como Apagado. Si la BD de la huella falla, se manda (nunca se pierde un mensaje por la huella). La huella solo se
    /// guarda si la publicación fue bien.
    /// </summary>
    public class PublicadorProductosTienda : IPublicadorProductos, IGestorProductos
    {
        public const string USUARIO_ELMAH = "Sistema (huella de productos)";
        /// <summary>Volcado del contador en memoria a la BD: a los N mensajes o a los M minutos (y al final de cada pasada de la cola).</summary>
        internal const int VOLCAR_A_LOS_MENSAJES = 200;
        internal static readonly TimeSpan VOLCAR_A_LOS_MINUTOS = TimeSpan.FromMinutes(10);

        private readonly IGestorProductos envio;
        private readonly IRepositorioProductosPublicados repositorio;
        private readonly Func<ConfiguracionHuellaProductos> configuracion;
        private readonly Func<DateTime> reloj;
        private readonly Action<Exception> log;

        /// <param name="envio">El que publica de verdad en Pub/Sub (<see cref="GestorProductos"/>).</param>
        /// <param name="repositorio">null = sin huella (como Apagado).</param>
        /// <param name="configuracion">Por defecto <see cref="InterruptorHuellaProductos.Leer"/>.</param>
        /// <param name="log">A ELMAH como mucho cada 10 minutos, por defecto.</param>
        public PublicadorProductosTienda(IGestorProductos envio, IRepositorioProductosPublicados repositorio,
            Func<ConfiguracionHuellaProductos> configuracion = null, Func<DateTime> reloj = null, Action<Exception> log = null)
        {
            this.envio = envio ?? throw new ArgumentNullException(nameof(envio));
            this.repositorio = repositorio;
            this.configuracion = configuracion ?? (() => InterruptorHuellaProductos.Leer(repositorio));
            this.reloj = reloj ?? (() => DateTime.Now);
            this.log = log ?? LogConFreno;
        }

        /// <summary>El de producción: Pub/Sub de verdad detrás y la huella en la BD de Nesto (si no se puede crear el repositorio, sin huella).</summary>
        public static PublicadorProductosTienda Produccion(IGestorProductos envio)
        {
            IRepositorioProductosPublicados repositorio = null;
            try
            {
                repositorio = RepositorioProductosPublicadosSql.DesdeConfiguracion();
            }
            catch (Exception ex)
            {
                LogConFreno(new Exception($"[Huella de productos] Sin repositorio, se publica sin huella: {ex.Message}", ex));
            }
            return new PublicadorProductosTienda(envio, repositorio);
        }

        public static PublicadorProductosTienda Produccion()
            => Produccion(new GestorProductos(new SincronizacionEventWrapper(new GooglePubSubEventPublisher())));

        public Task PublicarProductoSincronizar(ProductoDTO productoDTO, string source = "Nesto", string usuario = null)
            => Publicar(productoDTO, source, usuario, forzar: false);

        public async Task<ResultadoEnvioProducto> Publicar(ProductoDTO dto, string source, string usuario, bool forzar)
        {
            ConfiguracionHuellaProductos config = LeerConfiguracion();
            if (dto == null || config.Modo == ModoHuellaProductos.Apagado || repositorio == null || !repositorio.HayTablas())
            {
                await envio.PublicarProductoSincronizar(dto, source, usuario).ConfigureAwait(false);
                return new ResultadoEnvioProducto { Enviado = true, Modo = config.Modo };
            }

            string empresa = Constantes.Empresas.EMPRESA_POR_DEFECTO;
            string producto = dto.Producto?.Trim();
            DateTime ahora = reloj();
            ProductoSyncMessage mensaje = GestorProductos.ConstruirMensaje(dto, source, usuario);
            string huella = ReglaEnvioProducto.Huella(mensaje);

            ProductoPublicadoRegistrado anterior;
            try
            {
                anterior = await repositorio.Leer(empresa, producto).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                // Sin poder leer la huella, se manda: nunca se pierde un mensaje por la huella.
                log(new Exception($"[Huella de productos] No se ha podido leer la huella del producto {producto}; se manda sin mirarla: {ex.Message}", ex));
                await envio.PublicarProductoSincronizar(dto, source, usuario).ConfigureAwait(false);
                return new ResultadoEnvioProducto { Enviado = true, Modo = config.Modo, Huella = huella };
            }

            DecisionEnvioProducto decision = ReglaEnvioProducto.Decidir(huella, anterior, forzar, ahora, config, ReglaEnvioProducto.EsBajaOConStock(mensaje));
            bool mandar = decision.Mandar || config.Modo == ModoHuellaProductos.Sombra;
            if (!mandar)
            {
                await Contar(ahora, source, decision.Motivo, enviado: false).ConfigureAwait(false);
                return new ResultadoEnvioProducto { Enviado = false, Modo = config.Modo, Motivo = decision.Motivo, Huella = huella };
            }

            // Si Pub/Sub falla, lanza aquí: ni huella ni contador (el reintento o la pasada siguiente lo vuelven a intentar).
            await envio.PublicarProductoSincronizar(dto, source, usuario).ConfigureAwait(false);

            try
            {
                await repositorio.Guardar(empresa, producto, huella, ahora, decision.Mandar, decision.Motivo, source).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                log(new Exception($"[Huella de productos] Publicado el producto {producto}, pero no se ha podido guardar su huella: {ex.Message}", ex));
            }
            await Contar(ahora, source, decision.Motivo, enviado: true).ConfigureAwait(false);
            return new ResultadoEnvioProducto { Enviado = true, Modo = config.Modo, Motivo = decision.Motivo, Huella = huella };
        }

        /// <summary>Vuelca a la BD lo contado en memoria (al final de cada pasada de la cola). Nunca lanza.</summary>
        public async Task Volcar()
        {
            if (repositorio == null)
            {
                return;
            }
            List<FilaResumenEnviosProductos> filas = ContadorEnviosProductos.Extraer();
            if (filas.Count == 0)
            {
                return;
            }
            try
            {
                if (!repositorio.HayTablas())
                {
                    return;
                }
                await repositorio.SumarResumen(filas).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                ContadorEnviosProductos.Devolver(filas);
                log(new Exception($"[Huella de productos] No se ha podido volcar el resumen de envíos ({filas.Sum(f => f.Enviados + f.Omitidos)} mensajes); se reintenta en el siguiente volcado: {ex.Message}", ex));
            }
        }

        private async Task Contar(DateTime ahora, string source, MotivoEnvioProducto motivo, bool enviado)
        {
            ContadorEnviosProductos.Sumar(ahora.Date, source, motivo.ToString(), enviado);
            if (ContadorEnviosProductos.TocaVolcar(DateTime.UtcNow, VOLCAR_A_LOS_MENSAJES, VOLCAR_A_LOS_MINUTOS))
            {
                await Volcar().ConfigureAwait(false);
            }
        }

        private ConfiguracionHuellaProductos LeerConfiguracion()
        {
            try
            {
                return configuracion() ?? ConfiguracionHuellaProductos.PorDefecto();
            }
            catch (Exception ex)
            {
                log(new Exception($"[Huella de productos] No se ha podido leer la configuración; se usa la de por defecto (sombra): {ex.Message}", ex));
                return ConfiguracionHuellaProductos.PorDefecto();
            }
        }

        private static readonly object cerrojoLog = new object();
        private static DateTime ultimoLogUtc = DateTime.MinValue;

        /// <summary>A ELMAH como mucho una vez cada 10 minutos: con la BD caída serían miles de filas.</summary>
        internal static void LogConFreno(Exception ex)
        {
            lock (cerrojoLog)
            {
                if (DateTime.UtcNow - ultimoLogUtc < TimeSpan.FromMinutes(10))
                {
                    Console.WriteLine($"⚠️ {ex.Message}");
                    return;
                }
                ultimoLogUtc = DateTime.UtcNow;
            }
            ElmahHelper.Log(ex, USUARIO_ELMAH);
        }
    }

    /// <summary>
    /// El interruptor y los días de la red de seguridad (ParametrosUsuario empresa 1 «(defecto)», claves que empiezan por
    /// «Tienda.HuellaProductos»), en una sola lectura con caché de 2 minutos. Si no se puede leer: lo último leído o, si nunca, Sombra.
    /// </summary>
    public static class InterruptorHuellaProductos
    {
        internal static readonly TimeSpan DURACION = TimeSpan.FromMinutes(2);

        /// <summary>Para los tests (null = ParametrosUsuario).</summary>
        internal static Func<ConfiguracionHuellaProductos> Sustituto { get; set; }

        private static readonly object cerrojo = new object();
        private static ConfiguracionHuellaProductos enCache;
        private static DateTime leidoUtc;

        public static ConfiguracionHuellaProductos Leer(IRepositorioProductosPublicados repositorio)
        {
            if (Sustituto != null)
            {
                return Sustituto();
            }
            lock (cerrojo)
            {
                if (enCache != null && DateTime.UtcNow - leidoUtc < DURACION)
                {
                    return enCache;
                }
            }
            ConfiguracionHuellaProductos leida;
            try
            {
                leida = repositorio == null
                    ? ConfiguracionHuellaProductos.PorDefecto()
                    : ConfiguracionHuellaProductos.Desde(repositorio.LeerParametros(Constantes.Empresas.EMPRESA_POR_DEFECTO));
            }
            catch (Exception ex)
            {
                PublicadorProductosTienda.LogConFreno(new Exception($"[Huella de productos] No se han podido leer los parámetros: {ex.Message}", ex));
                lock (cerrojo)
                {
                    return enCache ?? ConfiguracionHuellaProductos.PorDefecto();
                }
            }
            lock (cerrojo)
            {
                enCache = leida;
                leidoUtc = DateTime.UtcNow;
            }
            return leida;
        }

        internal static void Olvidar()
        {
            lock (cerrojo)
            {
                enCache = null;
            }
        }
    }

    /// <summary>
    /// El contador barato por día (en memoria, por fecha + Source + motivo), que se vuelca a <c>dbo.ProductosPublicadosResumen</c> cada
    /// <see cref="PublicadorProductosTienda.VOLCAR_A_LOS_MENSAJES"/> mensajes, cada <see cref="PublicadorProductosTienda.VOLCAR_A_LOS_MINUTOS"/>
    /// y al final de cada pasada de la cola. Si el proceso se recicla se pierde lo no volcado (como mucho unos minutos de cuentas): es para
    /// decidir cuándo encender, no contabilidad. Nada de una fila por producto en ELMAH ni en Modificaciones.
    /// </summary>
    public static class ContadorEnviosProductos
    {
        private static readonly object cerrojo = new object();
        private static readonly Dictionary<string, FilaResumenEnviosProductos> pendientes = new Dictionary<string, FilaResumenEnviosProductos>(StringComparer.OrdinalIgnoreCase);
        private static int mensajesPendientes;
        private static DateTime ultimoVolcadoUtc = DateTime.UtcNow;

        public static void Sumar(DateTime fecha, string source, string motivo, bool enviado)
        {
            lock (cerrojo)
            {
                FilaResumenEnviosProductos fila = Fila(fecha, source, motivo);
                if (enviado)
                {
                    fila.Enviados++;
                }
                else
                {
                    fila.Omitidos++;
                }
                mensajesPendientes++;
            }
        }

        public static bool TocaVolcar(DateTime ahoraUtc, int aLosMensajes, TimeSpan aLosMinutos)
        {
            lock (cerrojo)
            {
                return mensajesPendientes > 0 && (mensajesPendientes >= aLosMensajes || ahoraUtc - ultimoVolcadoUtc >= aLosMinutos);
            }
        }

        /// <summary>Lo contado y aún sin volcar (copia), para el GET del resumen.</summary>
        public static List<FilaResumenEnviosProductos> Pendientes()
        {
            lock (cerrojo)
            {
                return pendientes.Values.Select(Copia).ToList();
            }
        }

        /// <summary>Saca lo pendiente para volcarlo (y lo deja a cero).</summary>
        public static List<FilaResumenEnviosProductos> Extraer()
        {
            lock (cerrojo)
            {
                List<FilaResumenEnviosProductos> filas = pendientes.Values.ToList();
                pendientes.Clear();
                mensajesPendientes = 0;
                ultimoVolcadoUtc = DateTime.UtcNow;
                return filas;
            }
        }

        /// <summary>Si el volcado falla, lo extraído vuelve a lo pendiente.</summary>
        public static void Devolver(IEnumerable<FilaResumenEnviosProductos> filas)
        {
            lock (cerrojo)
            {
                foreach (FilaResumenEnviosProductos f in filas ?? Enumerable.Empty<FilaResumenEnviosProductos>())
                {
                    FilaResumenEnviosProductos fila = Fila(f.Fecha, f.Source, f.Motivo);
                    fila.Enviados += f.Enviados;
                    fila.Omitidos += f.Omitidos;
                    mensajesPendientes += f.Enviados + f.Omitidos;
                }
            }
        }

        internal static void Vaciar()
        {
            _ = Extraer();
        }

        private static FilaResumenEnviosProductos Fila(DateTime fecha, string source, string motivo)
        {
            string s = RepositorioProductosPublicadosSql.Recortar(source, 50) ?? string.Empty;
            string m = motivo ?? string.Empty;
            string clave = fecha.Date.ToString("yyyyMMdd", System.Globalization.CultureInfo.InvariantCulture) + "|" + s + "|" + m;
            if (!pendientes.TryGetValue(clave, out FilaResumenEnviosProductos fila))
            {
                fila = new FilaResumenEnviosProductos { Fecha = fecha.Date, Source = s, Motivo = m };
                pendientes[clave] = fila;
            }
            return fila;
        }

        private static FilaResumenEnviosProductos Copia(FilaResumenEnviosProductos f)
            => new FilaResumenEnviosProductos { Fecha = f.Fecha, Source = f.Source, Motivo = f.Motivo, Enviados = f.Enviados, Omitidos = f.Omitidos };
    }
}
