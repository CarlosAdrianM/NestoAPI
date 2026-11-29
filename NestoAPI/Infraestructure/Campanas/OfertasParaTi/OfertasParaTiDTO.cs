using System;
using System.Collections.Generic;

namespace NestoAPI.Infraestructure.Campanas.OfertasParaTi
{
    /// <summary>«Ofertas para ti»: por qué se le enseña una oferta a un cliente (va tal cual en el JSON).</summary>
    public static class MotivosOfertaParaTi
    {
        /// <summary>Lo compra a menudo (2 días o más en 12 meses) y, por su ritmo, todavía no le toca.</summary>
        public const string LO_SUELES_PEDIR = "LoSuelesPedir";
        /// <summary>Lo compra a menudo y ya ha pasado el 60 % de su ciclo desde la última vez.</summary>
        public const string TE_TOCA = "TeToca";
        /// <summary>De una de las familias (marcas) que más compra en 24 meses.</summary>
        public const string DE_TUS_MARCAS = "DeTusMarcas";
        /// <summary>Lo demás: por descuento y por lo que lo piden otros profesionales.</summary>
        public const string TE_PUEDE_INTERESAR = "TePuedeInteresar";
        /// <summary>Quienes piden lo que él pide suelen pedir también este (pares de las sugerencias de la plantilla).</summary>
        public const string COMPRADO_JUNTO = "CompradoJunto";
        /// <summary>Lo piden los clientes que compran como él (afinidad item-kNN de las sugerencias).</summary>
        public const string PARECIDO = "Parecido";
        /// <summary>Solo en la push de cierre (27/11/26): lo añadió al carrito, lo abrió o lo vio en la app y aún no lo ha pedido.</summary>
        public const string LO_MIRASTE = "LoMiraste";
    }

    /// <summary>Una fila vigente de una campaña (DescuentosProducto de tarifa, por producto) con la ficha del producto.</summary>
    public class FilaCampanaOferta
    {
        public string Campana { get; set; }
        public string Producto { get; set; }
        public decimal Descuento { get; set; }
        public decimal? Precio { get; set; }
        public byte AudienciaOferta { get; set; }
        public DateTime? FechaDesde { get; set; }
        public DateTime? FechaHasta { get; set; }
        public string Nombre { get; set; }
        public string Familia { get; set; }
        public string NombreFamilia { get; set; }
        public string Grupo { get; set; }
        public string SubGrupo { get; set; }
        public decimal? PVP { get; set; }
        public short? Estado { get; set; }
    }

    /// <summary>Un producto en oferta (una sola fila por producto: si está en dos campañas, la de más descuento).</summary>
    public class CandidataOferta
    {
        public string Producto { get; set; }
        public string Nombre { get; set; }
        public string Familia { get; set; }
        public string NombreFamilia { get; set; }
        public string Campana { get; set; }
        /// <summary>El de la fila de la campaña, en tanto por uno (con precio fijo, 1 − Precio/PVP).</summary>
        public decimal Descuento { get; set; }
        public DateTime? FechaDesde { get; set; }
        public DateTime? FechaHasta { get; set; }
        /// <summary>La de la fila tal cual, con su hora si la tiene (para el «termina a las …» de la push de cierre).</summary>
        public DateTime? FechaHastaExacta { get; set; }
        /// <summary>Clientes distintos que lo compraron en 12 meses (SugerenciasProductosPopularidad; 0 si no hay tabla).</summary>
        public int Popularidad { get; set; }
    }

    /// <summary>Lo que hace falta de un cliente para elegir sus ofertas.</summary>
    public class HistorialClienteOfertas
    {
        public string Cliente { get; set; }
        /// <summary>Compras (albaranes) de 24 meses, por producto y día.</summary>
        public List<CorreosPostCompra.CompraDiaReposicion> Compras { get; set; } = new List<CorreosPostCompra.CompraDiaReposicion>();
        /// <summary>Productos que tiene en un pedido pendiente o en curso (-1..1).</summary>
        public ISet<string> Pendientes { get; set; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        /// <summary>Producto → familia de lo que ha comprado (para «De tus marcas»).</summary>
        public IDictionary<string, string> FamiliaDe { get; set; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Una candidata ya mirada contra el historial del cliente, en el orden de la regla.</summary>
    public class CandidataEvaluada
    {
        public CandidataOferta Candidata { get; set; }
        public string Motivo { get; set; }
        public string Texto { get; set; }
        public int CantidadSugerida { get; set; } = 1;
        /// <summary>1 le toca, 2 habitual, 3 de sus marcas, 4 lo demás.</summary>
        public int Grupo { get; set; }
        public bool Habitual => Grupo == 1 || Grupo == 2;
    }

    /// <summary>Una oferta elegida para el cliente (antes de precios y fotos).</summary>
    public class OfertaElegida
    {
        public CandidataOferta Candidata { get; set; }
        public string Motivo { get; set; }
        public string Texto { get; set; }
        public int CantidadSugerida { get; set; } = 1;
        public bool Habitual { get; set; }
        /// <summary>La P1 del modelo 1, si se ha usado. Null: ordenada por la regla.</summary>
        public float? Probabilidad { get; set; }
        /// <summary>Le cuadra a ESTE cliente: la trae una fuente suya (le toca, habitual, comprado junto, parecido, sus marcas, su perfil)
        /// o la ha puntuado el modelo. Las que no, solo salen en «Ver todas».</summary>
        public bool Personal { get; set; }
        /// <summary>El grupo de la regla (<see cref="ReglaRankingOfertasParaTi"/>): 1 le toca … 6 su perfil, 7 ninguna fuente.</summary>
        public int Grupo { get; set; }
    }

    /// <summary>Las ofertas de un cliente y cómo se han ordenado.</summary>
    public class ResultadoOfertasCliente
    {
        public string Cliente { get; set; }
        public List<OfertaElegida> Ofertas { get; set; } = new List<OfertaElegida>();
        /// <summary>«m1-…» si las ha ordenado el modelo 1; null si la regla.</summary>
        public string VersionModelo { get; set; }
        /// <summary>Productos que se han pasado al modelo (para medir el coste).</summary>
        public int Puntuados { get; set; }
        /// <summary>Los precios ya calculados para este cliente (producto → precios; null = no se pudo), para no repetirlos entre la franja,
        /// la pantalla, «Ver todas» y la push mientras el ranking siga guardado.</summary>
        public System.Collections.Concurrent.ConcurrentDictionary<string, PreciosOferta> Precios { get; } =
            new System.Collections.Concurrent.ConcurrentDictionary<string, PreciosOferta>(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Lo que traen las fuentes de las sugerencias de la plantilla para un cliente, ya restringido a los productos de la campaña.</summary>
    public class FuentesClienteOfertas
    {
        /// <summary>Producto → (confianza del mejor par, nombre del producto suyo que lo trae).</summary>
        public Dictionary<string, Tuple<decimal, string>> CompradoJunto { get; set; } = new Dictionary<string, Tuple<decimal, string>>(StringComparer.OrdinalIgnoreCase);
        /// <summary>Producto → afinidad (item-kNN).</summary>
        public Dictionary<string, decimal> Parecidos { get; set; } = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
        /// <summary>Producto → clientes de su perfil (grupo y subgrupo en el que más compra) que lo compran.</summary>
        public Dictionary<string, int> Perfil { get; set; } = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Una oferta elegida con sus precios ya calculados (y que mejoran los de siempre del cliente).</summary>
    public class OfertaConPrecio
    {
        public OfertaElegida Oferta { get; set; }
        public PreciosOferta Precios { get; set; }
    }

    // ------------------------------------------------------------------------------------------------
    // GET api/Pedidos/Cliente/Ofertas

    /// <summary>La respuesta del endpoint de la app (siempre 200).</summary>
    public class OfertasParaTiRespuestaDTO
    {
        public bool HayOfertas { get; set; }
        public string Campana { get; set; }
        public string Titulo { get; set; }
        /// <summary>«yyyy-MM-dd»; null si la campaña no tiene fin.</summary>
        public string FechaHasta { get; set; }
        public string TextoHasta { get; set; }
        /// <summary>Quien la pide no ve los precios (cargo 30): las ofertas van sin importes.</summary>
        public bool PrecioOculto { get; set; }
        /// <summary>Quien la pide no ve los descuentos (cargo 31): va la tarifa en Precio, sin PrecioAntes ni Descuento.</summary>
        public bool DescuentoOculto { get; set; }
        /// <summary>Cuántas ofertas van (= Ofertas.Count).</summary>
        public int Total { get; set; }
        /// <summary>Con <c>HayOfertas</c> false, el texto para el cliente (de tú); null si hay ofertas.</summary>
        public string Mensaje { get; set; }
        /// <summary>Hay más ofertas de la campaña que estas: la app pinta «Ver todas las ofertas» con el <c>Titulo</c> de la campaña (GET …/Ofertas/Todas).</summary>
        public bool HayMasOfertas { get; set; }
        public List<OfertaParaTiDTO> Ofertas { get; set; } = new List<OfertaParaTiDTO>();
    }

    /// <summary>GET api/Pedidos/Cliente/Ofertas/Todas: una página del ranking del cliente, solo lo que le mejora el precio.</summary>
    public class TodasOfertasParaTiRespuestaDTO
    {
        public string Campana { get; set; }
        public string Titulo { get; set; }
        public string FechaHasta { get; set; }
        public string TextoHasta { get; set; }
        public bool PrecioOculto { get; set; }
        public bool DescuentoOculto { get; set; }
        /// <summary>La posición del ranking (ya filtrado) desde la que se ha mirado.</summary>
        public int Desde { get; set; }
        /// <summary>Por dónde seguir (el <c>desde</c> de la página siguiente); null si no hay más.</summary>
        public int? Siguiente { get; set; }
        public bool HayMas { get; set; }
        /// <summary>Productos de la campaña vigentes hoy para profesionales (sin filtros).</summary>
        public int TotalCampana { get; set; }
        /// <summary>Solo en la primera página (desde = 0): las familias de la campaña con cuántos productos. Null en las demás.</summary>
        public List<FamiliaOfertasDTO> Familias { get; set; }
        public List<OfertaParaTiDTO> Ofertas { get; set; } = new List<OfertaParaTiDTO>();
    }

    public class FamiliaOfertasDTO
    {
        public string Familia { get; set; }
        public int Productos { get; set; }
    }

    public class OfertaParaTiDTO
    {
        public string Producto { get; set; }
        public string Nombre { get; set; }
        public string UrlFoto { get; set; }
        public string Familia { get; set; }
        /// <summary>La campaña de esta oferta (sin campaña pedida, cada oferta puede ser de una).</summary>
        public string Campana { get; set; }
        /// <summary>Lo que pagaría sin la campaña (precio unitario neto, sin IVA). Null si no lo ve.</summary>
        public decimal? PrecioAntes { get; set; }
        /// <summary>Lo que le da el motor de precios hoy (precio unitario neto, sin IVA). Null si no ve precios.</summary>
        public decimal? Precio { get; set; }
        /// <summary>1 − Precio/PrecioAntes, en tanto por uno. Null si no ve descuentos.</summary>
        public decimal? Descuento { get; set; }
        public int CantidadSugerida { get; set; }
        public string Motivo { get; set; }
        public string Texto { get; set; }
    }

    /// <summary>Los dos precios de una oferta para un cliente (los del motor de siempre).</summary>
    public class PreciosOferta
    {
        /// <summary>Precio unitario efectivo hoy, con la campaña.</summary>
        public decimal Precio { get; set; }
        /// <summary>Precio unitario efectivo sin la campaña.</summary>
        public decimal PrecioAntes { get; set; }
        /// <summary>La tarifa profesional (Productos.PVP).</summary>
        public decimal Tarifa { get; set; }
    }

    // ------------------------------------------------------------------------------------------------
    // POST api/Campanas/Push

    /// <summary>
    /// La petición. Carlos 25/11/26: los push de campaña NUNCA tocan el carrito: ya no hay «Modo» (si llega en el JSON, se ignora: no es
    /// una propiedad) y la push es siempre tipo «ofertas».
    /// </summary>
    public class PeticionCampanaPushDTO
    {
        public string Campana { get; set; }
        public string Titulo { get; set; }
        public string Cuerpo { get; set; }
        public string ImagenUrl { get; set; }
        public int? Maximo { get; set; }
        public List<string> SoloClientes { get; set; } = new List<string>();
        public List<string> ExcluirClientes { get; set; } = new List<string>();
        public int? DiasSinRepetir { get; set; }
        public bool? IncluirSinOfertas { get; set; }
        public string CuerpoSinOfertas { get; set; }
        /// <summary>«Arranque» (por defecto: como siempre), «Recordatorio» o «Cierre» (solo si la campaña acaba hoy o mañana). 27/11/26.</summary>
        public string Momento { get; set; }
    }

    /// <summary>Una oferta elegida para la push de un cliente (en el ensayo, para decidir).</summary>
    public class OfertaPushCampanaDTO
    {
        public string Producto { get; set; }
        public string Nombre { get; set; }
        public string Motivo { get; set; }
        public string Texto { get; set; }
        /// <summary>El de la fila de la campaña (el que sale en el texto), en tanto por uno.</summary>
        public decimal Descuento { get; set; }
    }

    public class SaltadoPushCampanaDTO
    {
        public string Cliente { get; set; }
        public string Motivo { get; set; }
    }

    public class MensajePushCampanaDTO
    {
        public string Cliente { get; set; }
        public string Titulo { get; set; }
        public string Cuerpo { get; set; }
        public List<string> Productos { get; set; } = new List<string>();
        public string ImagenUrl { get; set; }
        /// <summary>Dispositivos a los que ha salido (0 en ensayo).</summary>
        public int Enviados { get; set; }
        public string Momento { get; set; }
        /// <summary>Las ofertas elegidas, en orden, con su motivo.</summary>
        public List<OfertaPushCampanaDTO> Ofertas { get; set; } = new List<OfertaPushCampanaDTO>();
        /// <summary>Las de su ranking que no se han mirado porque ya se le anunciaron por push de esta campaña (Recordatorio y Cierre).</summary>
        public int QuitadasYaAnunciadas { get; set; }
    }

    /// <summary>El 202 del envío de verdad: va en segundo plano (Hangfire) y el resultado queda en Modificaciones (Tabla CampanaPush).</summary>
    public class PushCampanaEncoladaDTO
    {
        public string JobId { get; set; }
        public string Campana { get; set; }
        public string Mensaje { get; set; }
        /// <summary>Con <c>cuando</c>: la hora peninsular a la que la enviará el servidor («yyyy-MM-dd HH:mm»); null si sale ahora.</summary>
        public string ProgramadaPara { get; set; }
    }

    public class RespuestaCampanaPushDTO
    {
        public bool Ensayo { get; set; }
        public string Campana { get; set; }
        public string Momento { get; set; }
        /// <summary>El fin de la campaña con su hora («yyyy-MM-dd HH:mm»; null sin fin).</summary>
        public string Fin { get; set; }
        /// <summary>Algo que conviene saber antes de mandarla (p. ej., sin el registro no se quita lo ya anunciado). Null si nada.</summary>
        public string Aviso { get; set; }
        public int Destinatarios { get; set; }
        public int ConOfertas { get; set; }
        public int SinOfertas { get; set; }
        /// <summary>Consultas al motor de precios de toda la tanda (el coste: cada una, unas pocas consultas a la BD).</summary>
        public int ConsultasPrecio { get; set; }
        /// <summary>Productos pasados al modelo en toda la tanda (los rankings ya guardados no cuentan).</summary>
        public int ProductosPuntuados { get; set; }
        /// <summary>Lo que ha tardado el cálculo (y el envío, de verdad).</summary>
        public decimal Segundos { get; set; }
        public List<SaltadoPushCampanaDTO> Saltados { get; set; } = new List<SaltadoPushCampanaDTO>();
        public List<MensajePushCampanaDTO> Mensajes { get; set; } = new List<MensajePushCampanaDTO>();
    }
}
