using NestoAPI.Infraestructure.Exceptions;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.Reposiciones
{
    // ------------------------------------------------------------------------------------------------------------------
    // Descartar una reposición en preparación (caso de Alcobendas del 02/12/26, decisión de Carlos del mismo día)
    // ------------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// Lo que llega en DELETE api/Reposiciones/EnPreparacion (por la query string, como todos los DELETE de la API):
    /// <c>?origen=ALC&amp;empresa=1&amp;motivo=…&amp;confirmarAMedias=false&amp;productosLeidos=12&amp;unidadesLeidas=37</c>.
    /// </summary>
    public class PeticionDescartarReposicionDTO
    {
        /// <summary>Obligatorio: por qué se descarta («La tienda la deja para otro día»).</summary>
        public string Motivo { get; set; }
        /// <summary>Si está a medio preparar, hay que repetir la llamada con true después de enseñar el aviso.</summary>
        public bool ConfirmarAMedias { get; set; }
        /// <summary>
        /// Lo leído en la pantalla que pide descartarla. Las lecturas al preparar NO llegan a la API (Nesto las tiene en memoria y
        /// Ariadna en un borrador de la PDA): solo las sabe la pantalla. Cualquier valor &gt; 0 cuenta como «a medias».
        /// </summary>
        public int ProductosLeidos { get; set; }
        /// <summary>Ver <see cref="ProductosLeidos"/>.</summary>
        public int UnidadesLeidas { get; set; }
    }

    /// <summary>Lo que dice <see cref="ReglaDescartarReposicion"/> de una reposición en preparación.</summary>
    public class EvaluacionDescarteReposicion
    {
        public int Lineas { get; set; }
        public int Unidades { get; set; }
        /// <summary>Líneas ya bajadas a 0 a mano (nacen siempre con cantidad: a 0 solo llegan con PUT …/Lineas).</summary>
        public int LineasBajadas { get; set; }
        public int ProductosLeidos { get; set; }
        public int UnidadesLeidas { get; set; }
        public bool AMedias { get; set; }
        /// <summary>«Tiene 12 de 169 productos ya leídos (37 unidades).» Null si no está a medias.</summary>
        public string Resumen { get; set; }
    }

    /// <summary>El cuerpo del 409 REPOSICION_A_MEDIAS (mismo sobre que los demás 409 con código: Codigo, Message, Mensaje).</summary>
    public class ConflictoReposicionAMediasDTO
    {
        public string Codigo { get; set; } = ReglaDescartarReposicion.CODIGO_A_MEDIAS;
        public string Message { get; set; }
        public string Mensaje { get; set; }
        public string Resumen { get; set; }
        public string Origen { get; set; }
        public string Destino { get; set; }
        public int Lineas { get; set; }
        public int Unidades { get; set; }
        public int LineasBajadas { get; set; }
        public int ProductosLeidos { get; set; }
        public int UnidadesLeidas { get; set; }
    }

    /// <summary>La respuesta 200 de DELETE api/Reposiciones/EnPreparacion.</summary>
    public class ResultadoDescartarReposicionDTO
    {
        public string Empresa { get; set; }
        public string Origen { get; set; }
        public string Destino { get; set; }
        public int LineasBorradas { get; set; }
        public int Unidades { get; set; }
        public bool AMedias { get; set; }
        public string ResumenAMedias { get; set; }
        /// <summary>Cabeceras abiertas de ReposicionesTraspasos marcadas como descartadas (Omitida).</summary>
        public int CabecerasCerradas { get; set; }
        /// <summary>«Reposición de Alcobendas a Algete descartada: 169 líneas, 412 unidades.»</summary>
        public string Mensaje { get; set; }
    }

    /// <summary>409 REPOSICION_A_MEDIAS: no se ha borrado nada; el controlador devuelve <see cref="Conflicto"/> tal cual.</summary>
    public class ReposicionAMediasException : NestoBusinessException
    {
        public ConflictoReposicionAMediasDTO Conflicto { get; }

        public ReposicionAMediasException(ConflictoReposicionAMediasDTO conflicto) : base(conflicto?.Message)
        {
            Conflicto = conflicto;
            StatusCode = HttpStatusCode.Conflict;
        }
    }

    /// <summary>
    /// LA REGLA (pura) de descartar una reposición en preparación (Carlos, 02/12/26: «comprobar si está a medias; en ese caso que
    /// lo confirmen bien, que no se borre sin querer una reposición que está medio preparada»). A medias = la pantalla dice que
    /// lleva algo leído (cualquier valor &gt; 0) o alguna línea está ya bajada a 0 (lo que la API sí ve). Una línea bajada sin
    /// llegar a 0 no deja rastro en la base de datos: no se puede saber.
    /// </summary>
    public static class ReglaDescartarReposicion
    {
        public const string CODIGO_A_MEDIAS = "REPOSICION_A_MEDIAS";
        public const string TABLA_MODIFICACIONES = "ReposicionDescartada";
        public const int LARGO_MOTIVO = 500;
        /// <summary>ReposicionesTraspasos.Omitida es varchar(300).</summary>
        public const int LARGO_OMITIDA = 300;

        public static EvaluacionDescarteReposicion Evaluar(IEnumerable<FilaReposicionEnPreparacion> filas, int productosLeidos, int unidadesLeidas)
        {
            List<FilaReposicionEnPreparacion> lista = (filas ?? Enumerable.Empty<FilaReposicionEnPreparacion>()).Where(f => f != null).ToList();
            var evaluacion = new EvaluacionDescarteReposicion
            {
                Lineas = lista.Count,
                Unidades = lista.Sum(f => Math.Max(0, f.Cantidad)),
                LineasBajadas = lista.Count(f => f.Cantidad <= 0),
                ProductosLeidos = Math.Max(0, productosLeidos),
                UnidadesLeidas = Math.Max(0, unidadesLeidas)
            };
            var partes = new List<string>();
            if (evaluacion.ProductosLeidos > 0 && evaluacion.UnidadesLeidas > 0)
            {
                partes.Add($"tiene {evaluacion.ProductosLeidos} de {evaluacion.Lineas} productos ya leídos ({Unidades(evaluacion.UnidadesLeidas)})");
            }
            else if (evaluacion.ProductosLeidos > 0)
            {
                partes.Add($"tiene {evaluacion.ProductosLeidos} de {evaluacion.Lineas} productos ya leídos");
            }
            else if (evaluacion.UnidadesLeidas > 0)
            {
                partes.Add(evaluacion.UnidadesLeidas == 1 ? "tiene 1 unidad ya leída" : $"tiene {evaluacion.UnidadesLeidas} unidades ya leídas");
            }
            if (evaluacion.LineasBajadas > 0)
            {
                partes.Add(evaluacion.LineasBajadas == 1
                    ? $"1 de {evaluacion.Lineas} líneas ya está bajada a 0"
                    : $"{evaluacion.LineasBajadas} de {evaluacion.Lineas} líneas ya están bajadas a 0");
            }
            evaluacion.AMedias = partes.Count > 0;
            if (evaluacion.AMedias)
            {
                string texto = string.Join(" y ", partes) + ".";
                evaluacion.Resumen = char.ToUpperInvariant(texto[0]) + texto.Substring(1);
            }
            return evaluacion;
        }

        /// <summary>«Esta reposición está a medio preparar: tiene … Si la descarta, se pierde lo leído. Confírmelo expresamente.»</summary>
        public static string MensajeAMedias(EvaluacionDescarteReposicion evaluacion)
        {
            if (evaluacion?.AMedias != true)
            {
                return null;
            }
            string resumen = char.ToLowerInvariant(evaluacion.Resumen[0]) + evaluacion.Resumen.Substring(1);
            string pierde = evaluacion.ProductosLeidos > 0 || evaluacion.UnidadesLeidas > 0 ? "se pierde lo leído" : "se pierde lo ya preparado";
            return $"Esta reposición está a medio preparar: {resumen} Si la descarta, {pierde}. Confírmelo expresamente.";
        }

        /// <summary>El texto de ReposicionesTraspasos.Omitida de la cabecera abierta: «Descartada por Paloma el 02/12 10:15: …».</summary>
        public static string TextoOmitida(string usuario, DateTime momento, string motivo)
        {
            string texto = $"Descartada por {usuario} el {momento:dd/MM HH:mm}: {motivo}";
            return texto.Length <= LARGO_OMITIDA ? texto : texto.Substring(0, LARGO_OMITIDA);
        }

        private static string Unidades(int unidades) => unidades == 1 ? "1 unidad" : $"{unidades} unidades";
    }

    /// <summary>
    /// Las escrituras de descartar, en el mismo contexto y transacción que <see cref="IRepositorioPreparacionReposicion.EnTransaccion{T}"/>
    /// (las implementa <see cref="RepositorioPreparacionReposicionSql"/>).
    /// </summary>
    public interface IRepositorioDescartarReposicion
    {
        /// <summary>
        /// Borra las líneas en preparación del origen con EXACTAMENTE el filtro de
        /// <see cref="RepositorioPreparacionReposicionSql.SQL_LINEAS_EN_PREPARACION"/> (nunca nada con número de traspaso).
        /// </summary>
        Task<int> BorrarLineasEnPreparacion(string empresa, string diario, string origen);
        /// <summary>
        /// La(s) cabecera(s) abierta(s) de ReposicionesTraspasos de la ruta (sin número, sin preparar, sin Omitida) creadas desde
        /// <paramref name="desde"/>: Omitida = <paramref name="motivo"/> (no las numera Terminar, no cubren el viaje y el job da
        /// el día por tratado). Sin la columna Omitida, se borran. Sin la tabla, 0.
        /// </summary>
        Task<int> CerrarCabecerasAbiertas(string empresa, string origen, string destino, DateTime desde, string motivo);
        /// <summary>Una fila en Modificaciones.</summary>
        Task ApuntarModificacion(string tabla, string anterior, string nuevo, string usuario);
    }
}
