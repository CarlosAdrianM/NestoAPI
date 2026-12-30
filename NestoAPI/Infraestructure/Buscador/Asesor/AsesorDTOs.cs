using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;

namespace NestoAPI.Infraestructure.Buscador.Asesor
{
    /// <summary>Faltan las tablas dbo.BuscadorAsesor* (Scripts/BuscadorAsesor.sql sin lanzar): 503 BUSCADOR_ASESOR_SIN_TABLAS.</summary>
    public class AsesorSinTablasException : Exception
    {
        public const string CODIGO = "BUSCADOR_ASESOR_SIN_TABLAS";
        public const string MENSAJE = "El asesor todavía no está preparado: faltan sus tablas en la base de datos.";

        public AsesorSinTablasException(Exception interna = null) : base(MENSAJE, interna)
        {
        }
    }

    /// <summary>No hay catálogo con el que contestar (sin fichas, sin vectores o sin los textos): 503 BUSCADOR_ASESOR_SIN_DATOS.</summary>
    public class AsesorSinDatosException : Exception
    {
        public const string CODIGO = "BUSCADOR_ASESOR_SIN_DATOS";

        public AsesorSinDatosException(string mensaje, Exception interna = null) : base(mensaje, interna)
        {
        }
    }

    /// <summary>Se ha llegado a un tope antes de gastar: 429.</summary>
    public class AsesorTopeException : Exception
    {
        public const string CODIGO = "BUSCADOR_ASESOR_TOPE";

        /// <summary>El código del error (por defecto el del tope del día).</summary>
        public string Codigo { get; }
        /// <summary>El estado HTTP: 429 los topes, 409 una conversación que ya no se puede retomar.</summary>
        public int Estado { get; }

        public AsesorTopeException(string mensaje, string codigo = CODIGO, int estado = 429) : base(mensaje)
        {
            Codigo = codigo ?? CODIGO;
            Estado = estado;
        }
    }

    /// <summary>La charla no existe o es de otra persona: 404.</summary>
    public class AsesorNoEncontradoException : Exception
    {
        public AsesorNoEncontradoException(string mensaje) : base(mensaje)
        {
        }
    }

    public class PreguntarAsesorDTO
    {
        public Guid? Charla { get; set; }
        public string Pregunta { get; set; }
        /// <summary>Opcional (lo elige quien pregunta): si viene, los pasos llegan por SignalR («asesorPaso»). Aditivo.</summary>
        public string IdPeticion { get; set; }
    }

    /// <summary>Lo que hace falta para pintar la tarjeta de un producto (Precio, foto, tamaño y unidad, y el disponible).</summary>
    public interface ITarjetaAsesor
    {
        string Producto { get; }
        int? Disponible { get; set; }
        decimal? Precio { get; set; }
        string UrlFoto { get; set; }
        int? Tamano { get; set; }
        string UnidadMedida { get; set; }
    }

    public class OpcionAsesorDTO : ITarjetaAsesor
    {
        public string Producto { get; set; }
        public string Nombre { get; set; }
        public string Familia { get; set; }
        public string PorQue { get; set; }
        /// <summary>Unidades disponibles (ALG, REI y ALC); null si no se han podido leer.</summary>
        public int? Disponible { get; set; }
        /// <summary>PVP de la ficha (null si no se sabe). Aditivo, para pintar la tarjeta.</summary>
        public decimal? Precio { get; set; }
        /// <summary>La foto del producto (la misma que la ficha); null si no tiene o la tienda no contesta a tiempo. Aditivo.</summary>
        public string UrlFoto { get; set; }
        /// <summary>Productos.Tamaño (null si no consta). Aditivo.</summary>
        public int? Tamano { get; set; }
        /// <summary>Productos.UnidadMedida (null si no consta). Aditivo.</summary>
        public string UnidadMedida { get; set; }
    }

    public class SegunRespuestaAsesorDTO : ITarjetaAsesor
    {
        public string Si { get; set; }
        public string Producto { get; set; }
        public string Nombre { get; set; }
        public string PorQue { get; set; }
        /// <summary>Unidades disponibles (null si no se han podido leer). Aditivo.</summary>
        public int? Disponible { get; set; }
        /// <summary>PVP de la ficha (null si no se sabe). Aditivo, para pintar la tarjeta.</summary>
        public decimal? Precio { get; set; }
        /// <summary>La foto del producto (la misma que la ficha); null si no tiene o la tienda no contesta a tiempo. Aditivo.</summary>
        public string UrlFoto { get; set; }
        /// <summary>Productos.Tamaño (null si no consta). Aditivo.</summary>
        public int? Tamano { get; set; }
        /// <summary>Productos.UnidadMedida (null si no consta). Aditivo.</summary>
        public string UnidadMedida { get; set; }
    }

    /// <summary>Un producto que nombra la respuesta a una duda.</summary>
    public class NombradoAsesorDTO : ITarjetaAsesor
    {
        public string Producto { get; set; }
        public string Nombre { get; set; }
        /// <summary>Unidades disponibles (null si no se ha podido leer).</summary>
        public int? Disponible { get; set; }
        /// <summary>PVP de la ficha (null si no se sabe). Aditivo, para pintar la tarjeta.</summary>
        public decimal? Precio { get; set; }
        /// <summary>La foto del producto (la misma que la ficha); null si no tiene o la tienda no contesta a tiempo. Aditivo.</summary>
        public string UrlFoto { get; set; }
        /// <summary>Productos.Tamaño (null si no consta). Aditivo.</summary>
        public int? Tamano { get; set; }
        /// <summary>Productos.UnidadMedida (null si no consta). Aditivo.</summary>
        public string UnidadMedida { get; set; }
    }

    public class PasoAsesorDTO
    {
        public string Paso { get; set; }
        public long Milisegundos { get; set; }
        public int TokensEntrada { get; set; }
        public int TokensSalida { get; set; }
        public decimal Coste { get; set; }
    }

    public class CandidatoAsesorDTO
    {
        public string Producto { get; set; }
        public string Nombre { get; set; }
    }

    /// <summary>Solo para Dirección e Informática.</summary>
    public class DetalleAsesorDTO
    {
        public JToken Entendido { get; set; }
        public List<CandidatoAsesorDTO> Candidatos { get; set; } = new List<CandidatoAsesorDTO>();
        public List<string> CriteriosUsados { get; set; } = new List<string>();
        public string PreguntaDescartada { get; set; }
        public string Corte { get; set; }
        public List<PasoAsesorDTO> Pasos { get; set; } = new List<PasoAsesorDTO>();
        public decimal Coste { get; set; }
        public string Modelo { get; set; }
        public string VersionesTextos { get; set; }
        /// <summary>Lo que dijo CLASE (tipo, producto, se_puede).</summary>
        public JToken Clase { get; set; }
        /// <summary>Las claves de los avisos y contraindicaciones que se mandaron al modelo.</summary>
        public List<string> AvisosUsados { get; set; } = new List<string>();
        /// <summary>Duda: la frase en la que se apoya, lo que dijo el juez y la primera respuesta si el juez la corrigió.</summary>
        public string Cita { get; set; }
        public JToken Juez { get; set; }
        public string Corregida { get; set; }
        /// <summary>v4: lo que no quería que llevase y cuántos productos se quitaron antes de buscar (por «sin» o por ser aparatos).</summary>
        public List<string> Sin { get; set; }
        public int Quitados { get; set; }
    }

    public class RespuestaPreguntarAsesorDTO
    {
        public Guid Charla { get; set; }
        /// <summary>Id del mensaje guardado (para valorarlo); null si no se pudo guardar.</summary>
        public int? Mensaje { get; set; }
        public bool EsContinuacion { get; set; }
        public string PreguntaClave { get; set; }
        public List<SegunRespuestaAsesorDTO> SegunRespuesta { get; set; } = new List<SegunRespuestaAsesorDTO>();
        public List<OpcionAsesorDTO> Opciones { get; set; } = new List<OpcionAsesorDTO>();
        public string Aviso { get; set; }
        /// <summary>«recomendar» (opciones), «duda» (respuesta directa) o «noEsPregunta» (un número o una referencia: solo Aviso). Aditivo.</summary>
        public string Tipo { get; set; } = TiposPreguntaAsesor.RECOMENDAR;
        /// <summary>«noEsPregunta»: el producto que tiene esa referencia; null si no hay ninguno (y siempre en los otros tipos). Aditivo.</summary>
        public ProductoBuscadoAsesorDTO ProductoBuscado { get; set; }
        /// <summary>Duda: la respuesta directa, de usted.</summary>
        public string Respuesta { get; set; }
        /// <summary>Duda: «si», «parte» o «no» (si lo sabemos con lo que consta).</summary>
        public string Sabe { get; set; }
        /// <summary>Duda: los productos que nombra la respuesta.</summary>
        public List<NombradoAsesorDTO> Nombrados { get; set; } = new List<NombradoAsesorDTO>();
        /// <summary>Las preguntas que le quedan hoy (contando esta). Aditivo.</summary>
        public int? PreguntasRestantes { get; set; }
        /// <summary>Su tope de preguntas del día. Aditivo.</summary>
        public int? TopeDia { get; set; }
        /// <summary>Clientes de la tienda: "" (sin club o sin saberse), "Oro" o "Platino"; null para los empleados. Aditivo.</summary>
        public string NivelClub { get; set; }
        /// <summary>Los puntos del juego por esta pregunta (null sin las tablas del juego o para clientes de la tienda). Aditivo.</summary>
        public PuntosPreguntaAsesorDTO Puntos { get; set; }
        public long Milisegundos { get; set; }
        public DetalleAsesorDTO Detalle { get; set; }
        /// <summary>Si la pregunta cuenta para el juego (nueva, no fuera de tema, de un empleado). No sale en el JSON.</summary>
        [JsonIgnore]
        public bool CuentaParaElJuego { get; set; }
        /// <summary>Por qué una pregunta nueva de un empleado no suma el punto (sale en Puntos.Motivo). No sale en el JSON.</summary>
        [JsonIgnore]
        public string MotivoSinPunto { get; set; }
    }

    /// <summary>El producto cuya referencia se ha escrito en el asesor, para ofrecer abrir su ficha.</summary>
    public class ProductoBuscadoAsesorDTO
    {
        public string Producto { get; set; }
        public string Nombre { get; set; }
        public bool Anulado { get; set; }
    }

    public class ValoracionAsesorDTO
    {
        /// <summary>Bien, Regular o Mal.</summary>
        public string Nota { get; set; }
        public string Comentario { get; set; }
        /// <summary>La respuesta podría hacer daño (salud, seguridad).</summary>
        public bool Daño { get; set; }
        /// <summary>Lo que el asesor debería haber preguntado.</summary>
        public string FaltaPreguntar { get; set; }
        /// <summary>Las referencias en el orden que habría puesto quien valora.</summary>
        public List<string> ProductosOrden { get; set; }
        /// <summary>Referencias que echa en falta.</summary>
        public List<string> ProductosEchaEnFalta { get; set; }
        /// <summary>El juicio de cada opción juzgada (una por producto). Aditivo.</summary>
        public List<JuicioOpcionAsesorDTO> Opciones { get; set; }
        /// <summary>Referencia que echa en falta → por qué la recomendaría. Aditivo.</summary>
        public Dictionary<string, string> MotivosEchaEnFalta { get; set; }
    }

    public class JuicioOpcionAsesorDTO
    {
        public string Producto { get; set; }
        /// <summary>«Recomendaria» o «NoEncaja» (<see cref="JuiciosAsesor"/>).</summary>
        public string Juicio { get; set; }
        /// <summary>Opcional, 500 caracteres como mucho.</summary>
        public string Motivo { get; set; }
    }

    public class ValoracionGuardadaAsesorDTO : ValoracionAsesorDTO
    {
        public int Mensaje { get; set; }
        public string Usuario { get; set; }
        public DateTime Fecha { get; set; }
    }

    public class MensajeAsesorDTO
    {
        public int Id { get; set; }
        public Guid Charla { get; set; }
        public string Usuario { get; set; }
        public DateTime Fecha { get; set; }
        public string Pregunta { get; set; }
        public bool EsContinuacion { get; set; }
        public JToken Entendido { get; set; }
        public JToken Respuesta { get; set; }
        public JToken Detalle { get; set; }
        public string Modelo { get; set; }
        public string VersionesTextos { get; set; }
        public decimal Coste { get; set; }
        public int Milisegundos { get; set; }
        public List<ValoracionGuardadaAsesorDTO> Valoraciones { get; set; } = new List<ValoracionGuardadaAsesorDTO>();
    }

    public class PaginaMensajesAsesorDTO
    {
        public int Total { get; set; }
        public int Pagina { get; set; }
        public int Tamano { get; set; }
        public List<MensajeAsesorDTO> Mensajes { get; set; } = new List<MensajeAsesorDTO>();
    }

    public class EstadoAsesorDTO
    {
        public int FichasActivas { get; set; }
        public int CriteriosActivos { get; set; }
        /// <summary>Fichas activas de productos anulados o que no existen.</summary>
        public int FichasFuera { get; set; }
        public int ProductosEnCatalogo { get; set; }
        public int CriteriosEnCatalogo { get; set; }
        /// <summary>Vectores que faltan o cuyo texto ha cambiado (lo que haría Vectores/Recalcular).</summary>
        public int VectoresProductosPendientes { get; set; }
        public int VectoresCriteriosPendientes { get; set; }
        public Dictionary<string, int> VersionesTextos { get; set; } = new Dictionary<string, int>();
        public List<string> TextosQueFaltan { get; set; } = new List<string>();
        public int PreguntasHoy { get; set; }
        /// <summary>Lo gastado hoy por los empleados (el tope de GastoDiaUsd).</summary>
        public decimal GastoHoyUsd { get; set; }
        /// <summary>Lo gastado hoy por los clientes de la tienda (su tope aparte).</summary>
        public decimal GastoHoyClientesUsd { get; set; }
        public decimal GastoMesUsd { get; set; }
        /// <summary>Buscador.Asesor.Clientes: si los clientes de la tienda pueden preguntar.</summary>
        public bool ClientesAbiertos { get; set; }
        public decimal TopeGastoDiaClientesUsd { get; set; }
        public string Modo { get; set; }
        /// <summary>Cuántos usuarios hay en Buscador.Asesor.Usuarios (solo cuenta con el modo «Usuarios»; 18/12/26, aditivo).</summary>
        public int UsuariosEnLaLista { get; set; }
        public string Modelo { get; set; }
        public int TopePreguntasDia { get; set; }
        public decimal TopeGastoDiaUsd { get; set; }
        public DateTime? CatalogoCargadoUtc { get; set; }
        public bool RecalculandoVectores { get; set; }
    }

    /// <summary>Lo que se lee de la BD para el estado (sin el catálogo).</summary>
    public class EstadoBdAsesor
    {
        public int FichasActivas { get; set; }
        public int CriteriosActivos { get; set; }
        public int PreguntasHoy { get; set; }
        public decimal GastoHoy { get; set; }
        public decimal GastoHoyClientes { get; set; }
        public decimal GastoMes { get; set; }
    }

    public class CharlaAsesor
    {
        public Guid Id { get; set; }
        public string Usuario { get; set; }
        /// <summary>El cliente de la tienda que la empezó (null si es de un empleado).</summary>
        public string Cliente { get; set; }
        /// <summary>El último mensaje (o cuándo empezó).</summary>
        public DateTime? UltimaActividad { get; set; }
        public int Mensajes { get; set; }
    }

    public class MensajeHistorialAsesor
    {
        public int Id { get; set; }
        public bool EsContinuacion { get; set; }
        public string Pregunta { get; set; }
        public string PreguntaClave { get; set; }
    }

    public class MensajeAsesorNuevo
    {
        public Guid Charla { get; set; }
        public string Usuario { get; set; }
        /// <summary>El cliente de la tienda (del token); null si pregunta un empleado.</summary>
        public string Cliente { get; set; }
        public string Pregunta { get; set; }
        public bool EsContinuacion { get; set; }
        public string PreguntaClave { get; set; }
        public string Entendido { get; set; }
        public string Respuesta { get; set; }
        public string Detalle { get; set; }
        public string VersionesTextos { get; set; }
        public string Modelo { get; set; }
        public int TokensEntrada { get; set; }
        public int TokensSalida { get; set; }
        public decimal Coste { get; set; }
        public string Pasos { get; set; }
        public int Milisegundos { get; set; }
    }
}
