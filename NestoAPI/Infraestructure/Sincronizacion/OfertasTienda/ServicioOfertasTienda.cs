using Hangfire;
using NestoAPI.Models;
using NestoAPI.Models.Sincronizacion;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.Sincronizacion.OfertasTienda
{
    /// <summary>Un mensaje que se mandaría a la tienda, con el porqué de su estado y los productos que se quedan fuera (vista previa).</summary>
    public class OfertaTiendaPreviaDTO
    {
        public OfertaSyncMessage Mensaje { get; set; }
        /// <summary>Por qué va retirada (null si va activa).</summary>
        public string Motivo { get; set; }
        public List<ProductoFueraOfertaTienda> ProductosFuera { get; set; } = new List<ProductoFueraOfertaTienda>();
    }

    /// <summary>Una oferta general que NO se manda y por qué (p. ej. audiencia 0).</summary>
    public class OfertaTiendaDescartadaDTO
    {
        public int Id { get; set; }
        public string Producto { get; set; }
        public string Familia { get; set; }
        public string Nombre { get; set; }
        public DateTime? FechaDesde { get; set; }
        public DateTime? FechaHasta { get; set; }
        public string Motivo { get; set; }
    }

    /// <summary>GET api/OfertasTienda/VistaPrevia: lo que se mandaría hoy a la tienda en un reenvío completo.</summary>
    public class VistaPreviaOfertasTiendaDTO
    {
        public DateTime Fecha { get; set; }
        /// <summary>Tienda.PublicarOfertas: con él apagado no se publica nada (la vista previa funciona igual).</summary>
        public bool PublicacionEncendida { get; set; }
        /// <summary>False si falta Scripts/Issue877_OfertasPermitidas_Audiencia.sql (todas las ofertas cuentan con audiencia 0).</summary>
        public bool HayColumnaAudiencia { get; set; }
        public int Activas { get; set; }
        public int Retiradas { get; set; }
        public List<OfertaTiendaPreviaDTO> Mensajes { get; set; } = new List<OfertaTiendaPreviaDTO>();
        public List<OfertaTiendaDescartadaDTO> NoSeMandan { get; set; } = new List<OfertaTiendaDescartadaDTO>();
    }

    /// <summary>
    /// NestoAPI#877: construye los mensajes «Ofertas» con <see cref="ReglaOfertaTienda"/> sobre lo que lee <see cref="IFuenteOfertasTienda"/>
    /// (dos lecturas: las ofertas y, en una consulta, los productos de las que pueden ir activas).
    /// </summary>
    public class ConstructorOfertasTienda
    {
        private readonly IFuenteOfertasTienda fuente;

        public ConstructorOfertasTienda(IFuenteOfertasTienda fuente)
        {
            this.fuente = fuente ?? throw new ArgumentNullException(nameof(fuente));
        }

        /// <summary>
        /// Lo que se mandaría hoy en un reenvío completo (o solo de <paramref name="soloIds"/>): activas las que pueden y retiradas las que
        /// tienen audiencia y no pueden; las demás, en <see cref="VistaPreviaOfertasTiendaDTO.NoSeMandan"/>.
        /// </summary>
        public async Task<VistaPreviaOfertasTiendaDTO> VistaPrevia(string empresa, DateTime hoy, string usuario, IEnumerable<int> soloIds = null)
        {
            List<FilaOfertaTienda> filas = await fuente.LeerOfertas(empresa).ConfigureAwait(false);
            HashSet<int> ids = soloIds == null ? null : new HashSet<int>(soloIds);
            List<FilaOfertaTienda> elegidas = filas.Where(f => ids == null || ids.Contains(f.NOrden)).OrderBy(f => f.NOrden).ToList();
            List<ProductoOfertaTienda> productos = await ProductosDe(empresa, elegidas, hoy).ConfigureAwait(false);

            VistaPreviaOfertasTiendaDTO vista = new VistaPreviaOfertasTiendaDTO { Fecha = hoy.Date };
            DateTime ahora = DateTime.Now;
            foreach (FilaOfertaTienda fila in elegidas)
            {
                ProductosOfertaTienda productosOferta = null;
                string motivo = ReglaOfertaTienda.MotivoNoActivaPorLaFila(fila, hoy);
                if (motivo == null)
                {
                    productosOferta = ReglaOfertaTienda.Productos(fila, productos, filas, hoy);
                    if (productosOferta.Incluidos.Count == 0)
                    {
                        motivo = ReglaOfertaTienda.MOTIVO_SIN_PRODUCTOS;
                    }
                }
                AccionOfertaTienda accion = ReglaOfertaTienda.DecidirReenvio(fila, motivo);
                if (accion == AccionOfertaTienda.Nada)
                {
                    vista.NoSeMandan.Add(new OfertaTiendaDescartadaDTO
                    {
                        Id = fila.NOrden,
                        Producto = fila.Numero,
                        Familia = fila.EsDeFamilia ? fila.Familia : null,
                        Nombre = ReglaOfertaTienda.Etiqueta(fila.CantidadConPrecio, fila.CantidadRegalo),
                        FechaDesde = fila.FechaDesde,
                        FechaHasta = fila.FechaHasta,
                        Motivo = motivo
                    });
                    continue;
                }
                vista.Mensajes.Add(new OfertaTiendaPreviaDTO
                {
                    Mensaje = ReglaOfertaTienda.Mensaje(empresa, fila.NOrden, fila, accion, productosOferta?.Incluidos, usuario, ahora),
                    Motivo = accion == AccionOfertaTienda.Activa ? null : motivo,
                    ProductosFuera = productosOferta?.Fuera ?? new List<ProductoFueraOfertaTienda>()
                });
            }
            vista.Activas = vista.Mensajes.Count(m => m.Mensaje.Estado == OfertaSyncMessage.ESTADO_ACTIVA);
            vista.Retiradas = vista.Mensajes.Count - vista.Activas;
            return vista;
        }

        /// <summary>
        /// El mensaje de UNA oferta tras guardarla, borrarla o cambiar su audiencia, con su estado de AHORA (no el del momento de guardar).
        /// null = no hay que mandar nada (nunca tuvo audiencia).
        /// </summary>
        public async Task<OfertaSyncMessage> ParaPublicar(string empresa, int nOrden, byte audienciaAnterior, DateTime hoy, string usuario)
        {
            List<FilaOfertaTienda> filas = await fuente.LeerOfertas(empresa).ConfigureAwait(false);
            FilaOfertaTienda fila = filas.FirstOrDefault(f => f.NOrden == nOrden);
            string motivo = ReglaOfertaTienda.MotivoNoActivaPorLaFila(fila, hoy);
            List<string> incluidos = null;
            if (motivo == null)
            {
                List<ProductoOfertaTienda> productos = await ProductosDe(empresa, new List<FilaOfertaTienda> { fila }, hoy).ConfigureAwait(false);
                incluidos = ReglaOfertaTienda.Productos(fila, productos, filas, hoy).Incluidos;
                if (incluidos.Count == 0)
                {
                    motivo = ReglaOfertaTienda.MOTIVO_SIN_PRODUCTOS;
                }
            }
            AccionOfertaTienda accion = ReglaOfertaTienda.Decidir(fila, audienciaAnterior, motivo);
            return accion == AccionOfertaTienda.Nada
                ? null
                : ReglaOfertaTienda.Mensaje(empresa, nOrden, fila, accion, incluidos, usuario, DateTime.Now);
        }

        /// <summary>Solo se leen los productos de las ofertas que pueden ir activas (con audiencia, sin caducar, sin denegar).</summary>
        private async Task<List<ProductoOfertaTienda>> ProductosDe(string empresa, IEnumerable<FilaOfertaTienda> filas, DateTime hoy)
        {
            List<FilaOfertaTienda> posibles = filas.Where(f => ReglaOfertaTienda.MotivoNoActivaPorLaFila(f, hoy) == null).ToList();
            if (posibles.Count == 0)
            {
                return new List<ProductoOfertaTienda>();
            }
            List<string> familias = posibles.Where(f => f.EsDeFamilia).Select(f => f.Familia).ToList();
            List<string> referencias = posibles.Where(f => !f.EsDeFamilia).Select(f => f.Numero).ToList();
            return await fuente.LeerProductos(empresa, familias, referencias).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// NestoAPI#877: el interruptor de la publicación de ofertas, ParametrosUsuario empresa 1, «(defecto)», <see cref="CLAVE"/>. SOLO «1»
    /// enciende; sin fila (o cualquier otro valor), APAGADO. Caché de 2 minutos; si no se puede leer, apagado. Nunca lanza.
    /// </summary>
    public static class InterruptorPublicarOfertasTienda
    {
        public const string CLAVE = "Tienda.PublicarOfertas";
        internal const string USUARIO_DEFECTO = "(defecto)";
        internal static readonly TimeSpan DURACION = TimeSpan.FromMinutes(2);

        /// <summary>Para los tests (null = ParametrosUsuario).</summary>
        internal static Func<bool> Sustituto { get; set; }

        private static readonly object cerrojo = new object();
        private static bool? enCache;
        private static DateTime leidoUtc;

        public static bool Interpretar(string valor) => valor?.Trim() == "1";

        public static bool Encendido()
        {
            if (Sustituto != null)
            {
                return Sustituto();
            }
            lock (cerrojo)
            {
                if (enCache.HasValue && DateTime.UtcNow - leidoUtc < DURACION)
                {
                    return enCache.Value;
                }
            }
            bool encendido;
            try
            {
                encendido = Interpretar(new LectorParametrosUsuario().LeerParametroSinDefecto(
                    Constantes.Empresas.EMPRESA_POR_DEFECTO, USUARIO_DEFECTO, CLAVE));
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"[Ofertas en la tienda] No se ha podido leer el interruptor {CLAVE}; no se publica. {ex.Message}", ex));
                return false;
            }
            lock (cerrojo)
            {
                enCache = encendido;
                leidoUtc = DateTime.UtcNow;
            }
            return encendido;
        }

        internal static void Olvidar()
        {
            lock (cerrojo)
            {
                enCache = null;
            }
        }
    }

    /// <summary>NestoAPI#877: quien programa la publicación de una oferta tras guardarla (sustituible en los tests).</summary>
    public interface IProgramadorOfertasTienda
    {
        /// <summary>Programa la publicación (si el interruptor está encendido). Nunca lanza: lo guardado ya está hecho.</summary>
        void Programar(string empresa, int nOrden, byte audienciaAnterior, string usuario);
    }

    /// <summary>Por Hangfire (lo diferido, siempre por Hangfire): el job lee el estado de la oferta en el momento de publicar.</summary>
    public class ProgramadorOfertasTiendaHangfire : IProgramadorOfertasTienda
    {
        public void Programar(string empresa, int nOrden, byte audienciaAnterior, string usuario)
        {
            try
            {
                if (!InterruptorPublicarOfertasTienda.Encendido())
                {
                    return;
                }
                string empresaLimpia = empresa?.Trim();
                _ = BackgroundJob.Enqueue(() => OfertasTiendaJobs.Publicar(empresaLimpia, nOrden, audienciaAnterior, usuario));
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"[Ofertas en la tienda] No se ha podido programar la publicación de la oferta {nOrden}: {ex.Message}", ex));
            }
        }
    }

    /// <summary>NestoAPI#877: publica en el bus de siempre (<see cref="TOPIC"/>, el de Productos y Clientes).</summary>
    public class PublicadorOfertasTienda
    {
        public const string TOPIC = "sincronizacion-tablas";
        private readonly SincronizacionEventWrapper bus;

        public PublicadorOfertasTienda(SincronizacionEventWrapper bus)
        {
            this.bus = bus ?? throw new ArgumentNullException(nameof(bus));
        }

        public static PublicadorOfertasTienda Produccion()
            => new PublicadorOfertasTienda(new SincronizacionEventWrapper(new GooglePubSubEventPublisher()));

        public Task Publicar(OfertaSyncMessage mensaje) => bus.PublishSincronizacionEventAsync(TOPIC, mensaje);
    }

    /// <summary>NestoAPI#877: los jobs de Hangfire de la publicación de ofertas. Los dos vuelven a mirar el interruptor.</summary>
    public static class OfertasTiendaJobs
    {
        /// <summary>Una oferta tras guardarla, borrarla o cambiar su audiencia. Cada reintento vuelve a leer el estado actual.</summary>
        [AutomaticRetry(Attempts = 3)]
        public static async Task Publicar(string empresa, int nOrden, byte audienciaAnterior, string usuario)
        {
            if (!InterruptorPublicarOfertasTienda.Encendido())
            {
                Console.WriteLine($"⏸️ [Hangfire] Oferta {nOrden}: {InterruptorPublicarOfertasTienda.CLAVE} apagado, no se publica");
                return;
            }
            using (NVEntities db = new NVEntities())
            {
                db.Configuration.LazyLoadingEnabled = false;
                OfertaSyncMessage mensaje = await new ConstructorOfertasTienda(new FuenteOfertasTiendaSql(db))
                    .ParaPublicar(empresa, nOrden, audienciaAnterior, DateTime.Today, usuario).ConfigureAwait(false);
                if (mensaje == null)
                {
                    Console.WriteLine($"ℹ️ [Hangfire] Oferta {nOrden}: nunca ha ido a la web, no se manda nada");
                    return;
                }
                await PublicadorOfertasTienda.Produccion().Publicar(mensaje).ConfigureAwait(false);
                Console.WriteLine($"📤 [Hangfire] Oferta {nOrden} publicada en la tienda: {mensaje.Estado}, {mensaje.Productos.Count} productos");
            }
        }

        /// <summary>Un trozo del reenvío completo: los mensajes de esas ofertas con su estado de ahora.</summary>
        [AutomaticRetry(Attempts = 3)]
        public static async Task ReenviarTrozo(string empresa, List<int> ids, string usuario)
        {
            if (!InterruptorPublicarOfertasTienda.Encendido())
            {
                Console.WriteLine($"⏸️ [Hangfire] Reenvío de ofertas: {InterruptorPublicarOfertasTienda.CLAVE} apagado, no se publica");
                return;
            }
            using (NVEntities db = new NVEntities())
            {
                db.Configuration.LazyLoadingEnabled = false;
                VistaPreviaOfertasTiendaDTO vista = await new ConstructorOfertasTienda(new FuenteOfertasTiendaSql(db))
                    .VistaPrevia(empresa, DateTime.Today, usuario, ids).ConfigureAwait(false);
                PublicadorOfertasTienda publicador = PublicadorOfertasTienda.Produccion();
                foreach (OfertaTiendaPreviaDTO previa in vista.Mensajes)
                {
                    await publicador.Publicar(previa.Mensaje).ConfigureAwait(false);
                }
                Console.WriteLine($"📤 [Hangfire] Reenvío de ofertas: {vista.Activas} activas y {vista.Retiradas} retiradas publicadas ({ids?.Count ?? 0} pedidas)");
            }
        }
    }
}
