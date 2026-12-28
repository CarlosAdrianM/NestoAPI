using NestoAPI.Infraestructure.Notificaciones;
using NestoAPI.Models;
using NestoAPI.Models.PedidosVenta;
using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace NestoAPI.Infraestructure.PedidosVenta.Autorizaciones
{
    /// <summary>Novedades 1258: los estados de una solicitud (columna Estado de dbo.PedidosAutorizacionesSolicitadas, con su CHECK).</summary>
    public static class EstadosAutorizacionPedido
    {
        public const string PENDIENTE = "Pendiente";
        public const string AUTORIZADA = "Autorizada";
        public const string DENEGADA = "Denegada";
        public const string ANULADA = "Anulada";
    }

    /// <summary>POST api/PedidosVenta/Autorizaciones: el pedido tal como se iba a guardar (el mismo cuerpo que POST api/PedidosVenta).</summary>
    public class SolicitarAutorizacionPedidoRequest
    {
        public PedidoVentaDTO Pedido { get; set; }
        /// <summary>Opcional, 500 como mucho.</summary>
        public string Comentario { get; set; }
        /// <summary>
        /// 17/12/26 (aditivo): ampliar desde la plantilla. El número del pedido al que se añade <see cref="Pedido"/> (la ampliación, con
        /// número 0), como hace POST api/PedidosVenta/UnirPedidos: la API junta las dos cosas con las MISMAS piezas de la unión y lo que
        /// se pide es una modificación de ese pedido. Null = como siempre (con <c>Pedido.numero</c> &gt; 0, cambios en ese pedido).
        /// </summary>
        public int? AmpliarPedido { get; set; }
    }

    /// <summary>POST …/{id}/Autorizar.</summary>
    public class AutorizarPedidoRequest
    {
        /// <summary>Opcional, 500 como mucho (se guarda en MotivoResolucion).</summary>
        public string Comentario { get; set; }
        /// <summary>
        /// Incidencia 1556 (02/12/26): opcional. Si la solicitud parece la misma petición que otra ya autorizada, sin esto a true
        /// Autorizar contesta 409 AUTORIZACION_POSIBLE_DUPLICADA y no crea nada; con true, se autoriza como siempre.
        /// </summary>
        public bool? ConfirmarDuplicada { get; set; }
        /// <summary>
        /// 17/12/26: quien autoriza sabe que son CAMBIOS en un pedido que ya existe (y los ha visto). Sin esto a true, una solicitud de
        /// modificación da 409 AUTORIZACION_ES_MODIFICACION y no se toca nada: un Nesto o una NestoApp de antes enseñan el pedido como si
        /// fuera nuevo y no deben aplicar algo distinto de lo que ven. Con las solicitudes de pedidos nuevos no se mira.
        /// </summary>
        public bool? ConfirmarModificacion { get; set; }
    }

    /// <summary>POST …/{id}/Denegar.</summary>
    public class DenegarPedidoRequest
    {
        /// <summary>Obligatorio, 1..500.</summary>
        public string Motivo { get; set; }
    }

    /// <summary>Un error de la validación con su producto.</summary>
    public class ErrorAutorizacionPedidoDTO
    {
        public string Producto { get; set; }
        public string Motivo { get; set; }
    }

    /// <summary>201 de POST api/PedidosVenta/Autorizaciones.</summary>
    public class SolicitudAutorizacionCreadaDTO
    {
        public int Id { get; set; }
        public string Estado { get; set; }
        public List<string> Motivos { get; set; } = new List<string>();
        public List<ErrorAutorizacionPedidoDTO> Errores { get; set; } = new List<ErrorAutorizacionPedidoDTO>();
        /// <summary>A quién le ha llegado (nombres sin dominio).</summary>
        public List<string> Destinatarios { get; set; } = new List<string>();
        /// <summary>17/12/26 (aditivo): el pedido que se quiere cambiar; null si es un pedido nuevo.</summary>
        public int? PedidoExistente { get; set; }
        public bool EsModificacion => PedidoExistente.HasValue;
        /// <summary>17/12/26: la solicitud pendiente de cambios en el mismo pedido, del mismo solicitante, que esta sustituye (anulada).</summary>
        public List<int> Sustituye { get; set; } = new List<int>();
    }

    /// <summary>GET api/PedidosVenta/Autorizaciones (y, con <see cref="Pedido"/>, GET …/{id}).</summary>
    public class AutorizacionPedidoDTO
    {
        public int Id { get; set; }
        public string Estado { get; set; }
        public string Empresa { get; set; }
        public string Cliente { get; set; }
        public string Contacto { get; set; }
        public string NombreCliente { get; set; }
        public string Solicitante { get; set; }
        public string NombreSolicitante { get; set; }
        public DateTime FechaSolicitud { get; set; }
        /// <summary>Base imponible del borrador.</summary>
        public decimal Importe { get; set; }
        public int NumeroLineas { get; set; }
        public List<string> Motivos { get; set; } = new List<string>();
        public List<ErrorAutorizacionPedidoDTO> Errores { get; set; } = new List<ErrorAutorizacionPedidoDTO>();
        public string Comentario { get; set; }
        public string UsuarioResolucion { get; set; }
        public DateTime? FechaResolucion { get; set; }
        public string MotivoResolucion { get; set; }
        public int? PedidoCreado { get; set; }
        /// <summary>
        /// NestoAPI#909 (para NestoApp#294): quien pregunta puede autorizarla (y denegarla): está Pendiente, no es suya y LA REGLA
        /// (<see cref="ReglaOmitirValidacionPedido"/>, la misma que en Autorizar) le deja.
        /// </summary>
        public bool PuedeAutorizar { get; set; }
        /// <summary>NestoAPI#909: es suya y está Pendiente (DELETE …/{id}).</summary>
        public bool PuedeAnular { get; set; }
        /// <summary>
        /// Incidencia 1556 (02/12/26): solo en una Pendiente que parece la misma petición que otra ya AUTORIZADA con su pedido
        /// (<see cref="ReglaAutorizacionDuplicada"/>); null si no.
        /// </summary>
        public PosibleDuplicadaDTO PosibleDuplicadaDe { get; set; }
        /// <summary>Incidencia 1556: el aviso listo para enseñar (de usted) cuando hay <see cref="PosibleDuplicadaDe"/>; null si no.</summary>
        public string TextoPosibleDuplicada { get; set; }
        /// <summary>
        /// 17/12/26 (aditivo): son cambios en este pedido, que ya existe (PUT por el mismo camino al autorizar). Null = un pedido nuevo,
        /// como siempre.
        /// </summary>
        public int? PedidoExistente { get; set; }
        public bool EsModificacion => PedidoExistente.HasValue;
        /// <summary>17/12/26: «Cambios en el pedido 931542» (null si es un pedido nuevo), para la lista y el detalle.</summary>
        public string TextoPedidoExistente { get; set; }
        /// <summary>
        /// 17/12/26: solo en una Pendiente de cambios con otra Pendiente de cambios en el MISMO pedido (de otra persona): al autorizar
        /// una, la otra ya no se podrá aplicar. Null si no.
        /// </summary>
        public string TextoOtraPendienteMismoPedido { get; set; }
        /// <summary>
        /// 17/12/26: solo en GET …/{id} de una de cambios: qué cambia respecto al pedido de AHORA (líneas añadidas, quitadas y cambiadas).
        /// Null si es un pedido nuevo o no se ha podido leer el pedido.
        /// </summary>
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public CambiosPedidoDTO Cambios { get; set; }
        /// <summary>
        /// 17/12/26: solo en GET …/{id} de una Pendiente de cambios que ya NO se puede aplicar (el pedido ha cambiado, está en preparación,
        /// servido o ya no existe): el mismo texto que daría el 409 al autorizar. Null si se puede.
        /// </summary>
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public string TextoNoAplicable { get; set; }
        /// <summary>
        /// Sugerencia 1775 (28/12/26): solo en GET …/{id} de una Pendiente de cambios cuyo pedido HA cambiado desde que se pidió pero se puede
        /// autorizar igualmente (los cambios de otros no chocan con lo solicitado): qué han cambiado los demás. Null si no ha cambiado.
        /// </summary>
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public string TextoFusion { get; set; }
        /// <summary>Solo en GET …/{id}: el pedido guardado.</summary>
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public PedidoVentaDTO Pedido { get; set; }
    }

    /// <summary>Nesto#657: lo que ha hecho una pasada del recordatorio de las pendientes.</summary>
    public class ResultadoRecordatorioAutorizacionesPedido
    {
        public List<int> Recordadas { get; set; } = new List<int>();
        /// <summary>Cuántos avisos a los que pueden autorizar (sin contar al solicitante).</summary>
        public int Avisados { get; set; }
    }

    /// <summary>200 de Autorizar, Denegar y DELETE.</summary>
    public class ResolucionAutorizacionPedidoDTO
    {
        public int Id { get; set; }
        public string Estado { get; set; }
        /// <summary>Solo al autorizar: el número del pedido creado (o, si eran cambios, el del pedido cambiado).</summary>
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public int? Pedido { get; set; }
        /// <summary>17/12/26 (aditivo): al autorizar unos cambios en un pedido que ya existía (no se ha creado ninguno).</summary>
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public bool? EraModificacion { get; set; }
        /// <summary>
        /// Sugerencia 1775 (aditivo): el pedido había cambiado desde que se pidió y los cambios solicitados se han aplicado sobre el de ahora.
        /// </summary>
        public bool Fusionada { get; set; }
        /// <summary>Sugerencia 1775: con <see cref="Fusionada"/>, lo que habían cambiado otros («Cabecera: …», «Línea N: …»; puede ir vacía).</summary>
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public List<string> CambiosDeOtros { get; set; }
    }

    /// <summary>Una fila de la tabla (lo que se lee y escribe por SQL).</summary>
    public class FilaAutorizacionPedido
    {
        public int Id { get; set; }
        public string Empresa { get; set; }
        public string Cliente { get; set; }
        public string Contacto { get; set; }
        public string Solicitante { get; set; }
        public DateTime FechaSolicitud { get; set; }
        /// <summary>Null en el listado (no se lee).</summary>
        public string PedidoJson { get; set; }
        /// <summary>JSON { Motivos: [..], Errores: [{Producto, Motivo}] }.</summary>
        public string Motivos { get; set; }
        public string Comentario { get; set; }
        public string Estado { get; set; }
        public string UsuarioResolucion { get; set; }
        public DateTime? FechaResolucion { get; set; }
        public string MotivoResolucion { get; set; }
        public int? PedidoCreado { get; set; }
        public string Huella { get; set; }
        public string PermisoNecesario { get; set; }
        public decimal Importe { get; set; }
        public int NumeroLineas { get; set; }
        public string Vendedor { get; set; }
        /// <summary>Los almacenes de las líneas, separados por comas (para la regla de Tiendas sin leer el JSON).</summary>
        public string Almacenes { get; set; }
        /// <summary>Solo en el listado y en el detalle: Clientes.Nombre.</summary>
        public string NombreCliente { get; set; }
        /// <summary>
        /// 17/12/26: el pedido que se quiere cambiar (columna fuera del script original, Scripts/PedidosAutorizacionesSolicitadas_Modificar.sql);
        /// null = un pedido nuevo. Sin la columna se lee siempre null.
        /// </summary>
        public int? PedidoExistente { get; set; }
        /// <summary>17/12/26: la Version del pedido (#873) con la que se pidió; al autorizar tiene que ser la misma.</summary>
        public string VersionPedido { get; set; }
        /// <summary>
        /// Sugerencia 1775: el pedido guardado tal como estaba al pedirla (JSON; Scripts/PedidosAutorizacionesSolicitadas_PedidoAntes.sql).
        /// Null sin la columna, en las de antes, en las de pedidos nuevos y en el listado (no se lee).
        /// </summary>
        public string PedidoAntes { get; set; }

        public List<string> ListaAlmacenes() => (Almacenes ?? string.Empty).Split(',')
            .Select(a => a.Trim()).Where(a => a.Length > 0).ToList();
    }

    /// <summary>Lo que se guarda de la validación (columna Motivos).</summary>
    public class MotivosAutorizacionPedido
    {
        public List<string> Motivos { get; set; } = new List<string>();
        public List<ErrorAutorizacionPedidoDTO> Errores { get; set; } = new List<ErrorAutorizacionPedidoDTO>();

        public static MotivosAutorizacionPedido De(RespuestaValidacion validacion)
        {
            var m = new MotivosAutorizacionPedido();
            if (validacion == null)
            {
                return m;
            }
            m.Motivos = (validacion.Motivos ?? new List<string>()).Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x.Trim()).Distinct().ToList();
            m.Errores = (validacion.Errores ?? new List<ErrorValidacion>())
                .Where(e => e != null && !string.IsNullOrWhiteSpace(e.Motivo))
                .Select(e => new ErrorAutorizacionPedidoDTO { Producto = e.ProductoId?.Trim(), Motivo = e.Motivo.Trim() })
                .ToList();
            if (m.Motivos.Count == 0 && m.Errores.Count > 0)
            {
                m.Motivos = m.Errores.Select(e => e.Motivo).Distinct().ToList();
            }
            return m;
        }

        public string AJson() => JsonConvert.SerializeObject(this);

        /// <summary>Tolera un JSON roto o una lista suelta de textos. Nunca lanza.</summary>
        public static MotivosAutorizacionPedido DeJson(string json)
        {
            if (string.IsNullOrWhiteSpace(json))
            {
                return new MotivosAutorizacionPedido();
            }
            try
            {
                string limpio = json.Trim();
                if (limpio.StartsWith("[", StringComparison.Ordinal))
                {
                    return new MotivosAutorizacionPedido { Motivos = JsonConvert.DeserializeObject<List<string>>(limpio) ?? new List<string>() };
                }
                MotivosAutorizacionPedido m = JsonConvert.DeserializeObject<MotivosAutorizacionPedido>(limpio) ?? new MotivosAutorizacionPedido();
                m.Motivos = m.Motivos ?? new List<string>();
                m.Errores = m.Errores ?? new List<ErrorAutorizacionPedidoDTO>();
                return m;
            }
            catch (JsonException)
            {
                return new MotivosAutorizacionPedido { Motivos = new List<string> { json.Trim() } };
            }
        }
    }

    /// <summary>Novedades 1258: las reglas puras de las autorizaciones de pedidos.</summary>
    public static class ReglasAutorizacionPedido
    {
        public const int LARGO_TEXTO = 500;
        /// <summary>Una solicitud idéntica de las últimas 24 h no se repite (409 YA_SOLICITADA).</summary>
        public static readonly TimeSpan VENTANA_IDENTICA = TimeSpan.FromHours(24);
        /// <summary>El listado mira 30 días atrás (solo las resueltas: las pendientes no caducan, Nesto#657).</summary>
        public const int DIAS_LISTADO = 30;

        /// <summary>
        /// Si una solicitud sale en el listado (lo mismo que hace <see cref="RepositorioAutorizacionesPedido.SQL_LISTADO"/>). Nesto#657
        /// (Carlos 01/12/26): las PENDIENTES salen siempre, tengan los días que tengan (una de más de 30 días seguía sin resolver y
        /// desaparecía del aviso de Nesto y de la ventana); las resueltas, solo las de <paramref name="desde"/> en adelante (30 días).
        /// Con <paramref name="soloPendientes"/>, solo las pendientes.
        /// </summary>
        public static bool EntraEnListado(FilaAutorizacionPedido fila, DateTime desde, bool soloPendientes)
        {
            if (fila == null)
            {
                return false;
            }
            bool pendiente = fila.Estado == EstadosAutorizacionPedido.PENDIENTE;
            return soloPendientes ? pendiente : (pendiente || fila.FechaSolicitud >= desde);
        }

        /// <summary>Si quien pregunta es quien la pidió (mismo usuario, con o sin dominio, sin mayúsculas).</summary>
        public static bool EsDe(string solicitante, string usuario)
        {
            string a = solicitante?.Trim();
            string b = usuario?.Trim();
            if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b))
            {
                return false;
            }
            return string.Equals(a, b, StringComparison.OrdinalIgnoreCase)
                || string.Equals(ReglaOmitirValidacionPedido.SinDominio(a), ReglaOmitirValidacionPedido.SinDominio(b), StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>Por qué no se puede resolver (autorizar, denegar o anular): ya no está pendiente. Null si se puede.</summary>
        public static string MotivoNoPendiente(FilaAutorizacionPedido fila)
        {
            if (fila == null || fila.Estado == EstadosAutorizacionPedido.PENDIENTE)
            {
                return null;
            }
            string quien = string.IsNullOrWhiteSpace(fila.UsuarioResolucion) ? null : ReglaOmitirValidacionPedido.SinDominio(fila.UsuarioResolucion);
            switch (fila.Estado)
            {
                case EstadosAutorizacionPedido.AUTORIZADA:
                    if (fila.PedidoExistente.HasValue)
                    {
                        return $"Esta solicitud ya está autorizada{(quien == null ? "" : " por " + quien)}: los cambios ya están en el pedido {fila.PedidoExistente.Value}.";
                    }
                    return fila.PedidoCreado.HasValue
                        ? $"Esta solicitud ya está autorizada{(quien == null ? "" : " por " + quien)}: es el pedido {fila.PedidoCreado.Value}."
                        : $"Esta solicitud ya está autorizada{(quien == null ? "" : " por " + quien)}.";
                case EstadosAutorizacionPedido.DENEGADA:
                    return $"Esta solicitud ya está denegada{(quien == null ? "" : " por " + quien)}.";
                case EstadosAutorizacionPedido.ANULADA:
                    return "Esta solicitud la ha anulado quien la pidió.";
                default:
                    return $"Esta solicitud ya no está pendiente ({fila.Estado}).";
            }
        }

        /// <summary>Un texto opcional de 500 como mucho: null si vale; si no, el motivo (de usted).</summary>
        public static string MotivoTextoNoValido(string texto, string nombre)
            => texto != null && texto.Trim().Length > LARGO_TEXTO ? $"{nombre} no puede pasar de {LARGO_TEXTO} caracteres." : null;

        /// <summary>
        /// La huella de «el mismo pedido»: empresa, cliente, contacto y las líneas (producto, tipo, cantidad, precio, descuento, si aplica
        /// descuento, oferta y almacén) sin importar el orden. SHA-256 en hexadecimal (64).
        /// </summary>
        public static string Huella(PedidoVentaDTO pedido)
        {
            if (pedido == null)
            {
                return null;
            }
            IEnumerable<string> lineas = (pedido.Lineas ?? new List<LineaPedidoVentaDTO>())
                .Where(l => l != null)
                .Select(l => string.Join("|",
                    (l.Producto ?? string.Empty).Trim().ToUpperInvariant(),
                    (l.tipoLinea ?? 0).ToString(CultureInfo.InvariantCulture),
                    l.Cantidad.ToString(CultureInfo.InvariantCulture),
                    Math.Round(l.PrecioUnitario, 4).ToString("0.0000", CultureInfo.InvariantCulture),
                    Math.Round(l.DescuentoLinea, 4).ToString("0.0000", CultureInfo.InvariantCulture),
                    l.AplicarDescuento ? "1" : "0",
                    (l.oferta ?? 0).ToString(CultureInfo.InvariantCulture),
                    (l.almacen ?? string.Empty).Trim().ToUpperInvariant()))
                .OrderBy(s => s, StringComparer.Ordinal);
            // 17/12/26: los cambios en un pedido que ya existe llevan su número (un pedido nuevo con las mismas líneas es otra cosa). Sin
            // número, la huella es la de siempre.
            IEnumerable<string> cabecera = new[]
            {
                (pedido.empresa ?? string.Empty).Trim(), (pedido.cliente ?? string.Empty).Trim(), (pedido.contacto ?? string.Empty).Trim()
            };
            if (pedido.numero > 0)
            {
                cabecera = cabecera.Concat(new[] { "N:" + pedido.numero.ToString(CultureInfo.InvariantCulture) });
            }
            string texto = string.Join("\n", cabecera.Concat(lineas));
            using (SHA256 sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes(texto));
                return string.Concat(hash.Select(b => b.ToString("x2", CultureInfo.InvariantCulture)));
            }
        }

        /// <summary>Los almacenes de las líneas (sin repetir), separados por comas.</summary>
        public static string Almacenes(PedidoVentaDTO pedido)
            => string.Join(",", (pedido?.Lineas ?? new List<LineaPedidoVentaDTO>())
                .Select(l => l?.almacen?.Trim()).Where(a => !string.IsNullOrEmpty(a)).Distinct(StringComparer.OrdinalIgnoreCase));

        /// <summary>
        /// Los que pueden autorizar ESTE pedido según <see cref="ReglaOmitirValidacionPedido"/>, sin el solicitante: Dirección, Almacén, los
        /// que tienen activado el parámetro de crear con errores y, si TODAS las líneas son de un mismo almacén, los de Tiendas con ese
        /// almacén; y, si la denegación pide un permiso propio, solo los que además lo tienen. <paramref name="parametros"/> son las filas
        /// PROPIAS de ParametrosUsuario (sin «(defecto)», que daría a todo el mundo). Usuarios con dominio, sin repetir. Pura.
        /// </summary>
        public static List<string> Destinatarios(IEnumerable<string> direccion, IEnumerable<string> almacen, IEnumerable<string> tiendas,
            IEnumerable<ParametroDestinatarioAutorizacion> parametros, IEnumerable<string> almacenesLineas, string permisoNecesario, string solicitante)
        {
            List<ParametroDestinatarioAutorizacion> filas = (parametros ?? Enumerable.Empty<ParametroDestinatarioAutorizacion>())
                .Where(p => p != null && !string.IsNullOrWhiteSpace(p.Usuario)).ToList();
            bool Activado(string usuario, string clave) => filas.Any(p => SinDominioIgual(p.Usuario, usuario)
                && string.Equals(p.Clave?.Trim(), clave, StringComparison.OrdinalIgnoreCase) && ReglaOmitirValidacionPedido.ValorActivado(p.Valor));

            var candidatos = new List<string>();
            candidatos.AddRange(direccion ?? Enumerable.Empty<string>());
            candidatos.AddRange(almacen ?? Enumerable.Empty<string>());
            candidatos.AddRange(filas.Where(p => string.Equals(p.Clave?.Trim(), Constantes.ParametrosUsuario.PERMITIR_CREAR_PEDIDO_CON_ERRORES,
                StringComparison.OrdinalIgnoreCase) && ReglaOmitirValidacionPedido.ValorActivado(p.Valor)).Select(p => p.Usuario));
            List<string> almacenes = (almacenesLineas ?? Enumerable.Empty<string>()).Select(a => a?.Trim()).ToList();
            foreach (string tienda in tiendas ?? Enumerable.Empty<string>())
            {
                string suAlmacen = filas.FirstOrDefault(p => SinDominioIgual(p.Usuario, tienda)
                    && string.Equals(p.Clave?.Trim(), ReglaOmitirValidacionPedido.PARAMETRO_ALMACEN, StringComparison.OrdinalIgnoreCase))?.Valor;
                if (ReglaOmitirValidacionPedido.GrupoPermite(false, false, null, true, () => suAlmacen, almacenes))
                {
                    candidatos.Add(tienda);
                }
            }
            return candidatos
                .Select(u => u?.Trim())
                .Where(u => !string.IsNullOrEmpty(u) && !u.StartsWith("(", StringComparison.Ordinal))
                .Where(u => string.IsNullOrWhiteSpace(permisoNecesario) || Activado(u, permisoNecesario.Trim()))
                .Where(u => !EsDe(solicitante, u))
                .Select(u => u.Contains("\\") ? u : DOMINIO + u)
                .GroupBy(u => ReglaOmitirValidacionPedido.SinDominio(u), StringComparer.OrdinalIgnoreCase)
                .Select(g => g.First())
                .ToList();
        }

        internal const string DOMINIO = "NUEVAVISION\\";

        /// <summary>
        /// Nesto#657: a quién se avisa de que ya está resuelta: los destinatarios del aviso inicial menos quien la ha resuelto (ya lo sabe)
        /// y menos quien la pidió (tiene su propio aviso, o la ha anulado él). Sin repetir. Pura.
        /// </summary>
        public static List<string> DemasAlResolver(IEnumerable<string> destinatarios, string quienResuelve, string solicitante)
            => (destinatarios ?? Enumerable.Empty<string>())
                .Where(u => !string.IsNullOrWhiteSpace(u))
                .Select(u => u.Trim())
                .Where(u => !EsDe(u, quienResuelve) && !EsDe(u, solicitante))
                .GroupBy(u => ReglaOmitirValidacionPedido.SinDominio(u), StringComparer.OrdinalIgnoreCase)
                .Select(g => g.First())
                .ToList();

        /// <summary>
        /// Nesto#657: el usuario de Nesto (con dominio, como los destinatarios) de quien pidió la autorización, para su campana. Null
        /// si no hay solicitante o es un correo (un cliente de la tienda no tiene campana de Nesto).
        /// </summary>
        public static string UsuarioDeNesto(string solicitante)
        {
            string limpio = solicitante?.Trim();
            if (string.IsNullOrEmpty(limpio) || limpio.Contains("@") || limpio.StartsWith("(", StringComparison.Ordinal))
            {
                return null;
            }
            return limpio.Contains("\\") ? limpio : DOMINIO + limpio;
        }

        private static bool SinDominioIgual(string a, string b)
            => string.Equals(ReglaOmitirValidacionPedido.SinDominio(a), ReglaOmitirValidacionPedido.SinDominio(b), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Nesto#657 (sugerencia 1523, Carlos 01/12/26): LA REGLA del recordatorio de las solicitudes que nadie resuelve. Se recuerda una
    /// Pendiente que lleva MÁS DE UN DÍA LABORABLE (<see cref="JobsFestivos.MasDeUnDiaLaborable"/>: la misma hora del siguiente laborable,
    /// sin fines de semana ni festivos de Algete) y que no se ha recordado ya ese día. Pura.
    /// </summary>
    public static class ReglaRecordatorioAutorizacionPedido
    {
        /// <summary>La clave del rastro de un recordatorio (Modificaciones.Anterior): «Solicitud 7 2026-12-01».</summary>
        public static string Clave(int id, DateTime dia)
            => "Solicitud " + id.ToString(CultureInfo.InvariantCulture) + " " + dia.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

        public static List<FilaAutorizacionPedido> ARecordar(IEnumerable<FilaAutorizacionPedido> filas, DateTime ahora, Func<DateTime, bool> esFestivo,
            IEnumerable<string> yaRecordadas)
        {
            var hechas = new HashSet<string>((yaRecordadas ?? Enumerable.Empty<string>()).Where(c => c != null).Select(c => c.Trim()), StringComparer.OrdinalIgnoreCase);
            return (filas ?? Enumerable.Empty<FilaAutorizacionPedido>())
                .Where(f => f != null && f.Estado == EstadosAutorizacionPedido.PENDIENTE)
                .GroupBy(f => f.Id)
                .Select(g => g.First())
                .Where(f => JobsFestivos.MasDeUnDiaLaborable(f.FechaSolicitud, ahora, esFestivo))
                .Where(f => !hechas.Contains(Clave(f.Id, ahora.Date)))
                .OrderBy(f => f.FechaSolicitud)
                .ToList();
        }
    }

    /// <summary>
    /// Sugerencia 1763 (María José; Carlos 22/12/26): LA REGLA del «Recordar» a mano de una solicitud pendiente, «con separación mínima
    /// entre envíos y máximo de envíos» para que no sea ruido. Cuenta como envío el aviso inicial (la fecha de la solicitud) y cada
    /// recordatorio a mano; los automáticos de Nesto#657 van aparte. Pura.
    /// </summary>
    public static class ReglaRecordarAutorizacionAMano
    {
        /// <summary>Cuántas veces se puede recordar a mano una misma solicitud.</summary>
        public const int MAXIMO = 3;
        /// <summary>Lo que hay que esperar desde que se pidió o desde el último recordatorio a mano.</summary>
        public static readonly TimeSpan SEPARACION = TimeSpan.FromHours(1);
        public const string CODIGO_PRONTO = "AUTORIZACION_RECORDADA_HACE_POCO";
        public const string CODIGO_AGOTADOS = "AUTORIZACION_RECORDATORIOS_AGOTADOS";
        private const string FORMATO = "yyyy-MM-ddTHH:mm:ss";

        private static string Prefijo(int id) => "Solicitud " + id.ToString(CultureInfo.InvariantCulture) + " a mano ";

        /// <summary>La clave del rastro (Modificaciones.Anterior): «Solicitud 38 a mano 2026-12-23T12:05:00».</summary>
        public static string Clave(int id, DateTime cuando) => Prefijo(id) + cuando.ToString(FORMATO, CultureInfo.InvariantCulture);

        /// <summary>Cuándo se ha recordado ya a mano ESA solicitud, de los rastros leídos (de cualquier solicitud).</summary>
        public static List<DateTime> Hechos(int id, IEnumerable<string> rastros)
        {
            string prefijo = Prefijo(id);
            var hechos = new List<DateTime>();
            foreach (string rastro in rastros ?? Enumerable.Empty<string>())
            {
                string r = rastro?.Trim();
                if (r != null && r.StartsWith(prefijo, StringComparison.OrdinalIgnoreCase)
                    && DateTime.TryParseExact(r.Substring(prefijo.Length), FORMATO, CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime cuando))
                {
                    hechos.Add(cuando);
                }
            }
            hechos.Sort();
            return hechos;
        }

        /// <summary>Desde cuándo se puede volver a recordar.</summary>
        public static DateTime Desde(DateTime fechaSolicitud, IReadOnlyCollection<DateTime> hechos)
            => (hechos != null && hechos.Count > 0 ? hechos.Max() : fechaSolicitud) + SEPARACION;

        /// <summary>Por qué no se puede recordar ahora (código y mensaje de usted); null si se puede.</summary>
        public static (string Codigo, string Mensaje)? MotivoNoSePuede(DateTime fechaSolicitud, DateTime ahora, IReadOnlyCollection<DateTime> hechos)
        {
            int van = hechos?.Count ?? 0;
            if (van >= MAXIMO)
            {
                return (CODIGO_AGOTADOS, $"Ya ha recordado esta solicitud {MAXIMO} veces, que es el máximo. Si le corre prisa, hable directamente con quien la autoriza.");
            }
            DateTime desde = Desde(fechaSolicitud, hechos);
            if (ahora < desde)
            {
                string cuando = desde.Date == ahora.Date ? "a las " + desde.ToString("HH:mm", CultureInfo.InvariantCulture)
                    : "el " + desde.ToString("dd/MM", CultureInfo.InvariantCulture) + " a las " + desde.ToString("HH:mm", CultureInfo.InvariantCulture);
                return (CODIGO_PRONTO, van == 0
                    ? $"Quien puede autorizarla ha recibido el aviso hace menos de una hora. Podrá recordárselo {cuando}."
                    : $"Ya se lo ha recordado hace menos de una hora. Podrá volver a recordárselo {cuando}.");
            }
            return null;
        }

        /// <summary>«Se lo hemos recordado a Manuel y Alberto. Puede recordarlo 2 veces más, la siguiente a partir de las 13:05.»</summary>
        public static string MensajeHecho(IEnumerable<string> avisados, int vanConEste, DateTime ahora)
        {
            List<string> nombres = (avisados ?? Enumerable.Empty<string>()).Select(ReglaOmitirValidacionPedido.SinDominio).Where(n => !string.IsNullOrWhiteSpace(n)).ToList();
            string aQuien = nombres.Count == 0 ? "quien puede autorizarla"
                : nombres.Count == 1 ? nombres[0]
                : string.Join(", ", nombres.Take(nombres.Count - 1)) + " y " + nombres.Last();
            int quedan = MAXIMO - vanConEste;
            string resto = quedan <= 0 ? "Ya no puede recordarla más veces."
                : $"Puede recordarla {(quedan == 1 ? "una vez" : quedan + " veces")} más, la siguiente a partir de las {(ahora + SEPARACION).ToString("HH:mm", CultureInfo.InvariantCulture)}.";
            return $"Se lo hemos recordado a {aQuien}. {resto}";
        }
    }

    /// <summary>Sugerencia 1763: la respuesta de POST api/PedidosVenta/Autorizaciones/{id}/Recordar.</summary>
    public class RecordatorioAManoAutorizacionDTO
    {
        public int Id { get; set; }
        /// <summary>A quién se le ha recordado (sin dominio).</summary>
        public List<string> Avisados { get; set; } = new List<string>();
        /// <summary>Cuántas veces puede recordarla todavía.</summary>
        public int Quedan { get; set; }
        /// <summary>Para enseñar tal cual (de usted).</summary>
        public string Mensaje { get; set; }
    }

    /// <summary>Una fila propia de ParametrosUsuario (para los destinatarios).</summary>
    public class ParametroDestinatarioAutorizacion
    {
        public string Usuario { get; set; }
        public string Clave { get; set; }
        public string Valor { get; set; }
    }

    /// <summary>Novedades 1258: los textos (de usted) de las autorizaciones de pedidos y sus notificaciones.</summary>
    public static class TextosAutorizacionPedido
    {
        /// <summary>A quien puede autorizar (NO urgente).</summary>
        public const string TIPO_PEDIDA = "AutorizacionPedidoPedida";
        /// <summary>A quien la pidió y a su vendedor.</summary>
        public const string TIPO_RESUELTA = "AutorizacionPedidoResuelta";

        public const string ERROR_SIN_TABLA = "Todavía no se pueden pedir autorizaciones de pedidos: falta la tabla PedidosAutorizacionesSolicitadas " +
            "(Scripts/PedidosAutorizacionesSolicitadas.sql). Avise a Informática.";
        public const string ERROR_NO_NECESITA = "Este pedido no necesita autorización: puede guardarlo.";
        public const string ERROR_SIN_PEDIDO = "Falta el pedido que quiere que le autoricen.";
        public const string ERROR_SIN_CLIENTE = "Falta el cliente del pedido.";
        public const string ERROR_SIN_LINEAS = "El pedido no tiene líneas.";
        public const string ERROR_NO_ENCONTRADA = "No existe esa solicitud de autorización.";
        public const string ERROR_SIN_PERMISO_VER = "Esta solicitud no es suya y usted no puede autorizar este pedido.";
        public const string ERROR_SIN_PERMISO_AUTORIZAR = "Usted no puede autorizar este pedido: solo quien puede crear un pedido que no pasa la validación " +
            "(Dirección, Almacén, Tiendas con todas las líneas de su almacén o quien tenga el permiso) y, si la denegación pide un permiso propio, quien lo tenga.";
        public const string ERROR_SIN_PERMISO_ANULAR = "Solo quien pidió la autorización puede anularla.";
        public const string ERROR_SIN_PERMISO_RECORDAR = "Solo quien pidió la autorización puede recordarla.";
        public const string ERROR_RECORDAR_SIN_NADIE = "No hay nadie que pueda autorizar esta solicitud: avise a Dirección.";
        public const string ERROR_SIN_MOTIVO = "Escriba por qué deniega el pedido.";
        public const string ERROR_YA_SOLICITADA = "Ya pidió la autorización de este mismo pedido y sigue pendiente.";
        public const string ERROR_SE_ESTA_AUTORIZANDO = "Otra persona está autorizando esta solicitud ahora mismo. Vuelva a mirarla en un momento.";
        public const string ERROR_PEDIDO_ILEGIBLE = "No se puede leer el pedido guardado en la solicitud. Pida que lo vuelvan a mandar.";
        public const string CODIGO_YA_SOLICITADA = "YA_SOLICITADA";

        /// <summary>«el cliente 15191 (PELUQUERÍA LUCÍA)».</summary>
        public static string Cliente(string cliente, string contacto, string nombre)
        {
            string c = cliente?.Trim();
            if (string.IsNullOrEmpty(c))
            {
                return "un cliente";
            }
            string con = string.IsNullOrWhiteSpace(contacto) || contacto.Trim() == "0" ? c : $"{c}/{contacto.Trim()}";
            return string.IsNullOrWhiteSpace(nombre) ? $"el cliente {con}" : $"el cliente {con} ({nombre.Trim()})";
        }

        private static readonly CultureInfo castellano = new CultureInfo("es-ES");

        public static string Importe(decimal importe) => importe.ToString("N2", castellano) + " €";

        /// <summary>«Ana pide autorización para un pedido de el cliente…» → «para un pedido del cliente 15191 (…) (123,45 €): primer motivo…».</summary>
        public static NotificacionPushDTO Pedida(FilaAutorizacionPedido f, IReadOnlyList<string> motivos)
        {
            string quien = ReglaOmitirValidacionPedido.SinDominio(f.Solicitante) ?? "Alguien";
            string primero = motivos != null && motivos.Count > 0 ? motivos[0].Trim().TrimEnd('.') : "no pasa la validación de ofertas y descuentos";
            string mas = motivos != null && motivos.Count > 1 ? "…" : ".";
            string cliente = Cliente(f.Cliente, f.Contacto, f.NombreCliente);
            string del = cliente.StartsWith("el ", StringComparison.Ordinal) ? "del " + cliente.Substring(3) : "de " + cliente;
            var n = new NotificacionPushDTO
            {
                Titulo = f.PedidoExistente.HasValue ? $"Autorización de cambios en un pedido: {quien}" : $"Autorización de pedido: {quien}",
                Cuerpo = (f.PedidoExistente.HasValue
                        ? $"{quien} pide autorización para cambios en el pedido {f.PedidoExistente.Value} {del} ({Importe(f.Importe)}): {primero}{mas}"
                        : $"{quien} pide autorización para un pedido {del} ({Importe(f.Importe)}): {primero}{mas}")
                    + (string.IsNullOrWhiteSpace(f.Comentario) ? string.Empty : $" Comentario: {f.Comentario.Trim()}"),
                Tipo = TIPO_PEDIDA,
                Datos = Datos(TIPO_PEDIDA, f)
            };
            return n;
        }

        /// <summary>A quien la pidió: autorizada (con el número de pedido) o denegada (con el motivo).</summary>
        public static NotificacionPushDTO Resuelta(FilaAutorizacionPedido f)
        {
            string quien = ReglaOmitirValidacionPedido.SinDominio(f.UsuarioResolucion) ?? "Alguien";
            string cliente = Cliente(f.Cliente, f.Contacto, f.NombreCliente);
            string del = cliente.StartsWith("el ", StringComparison.Ordinal) ? "del " + cliente.Substring(3) : "de " + cliente;
            string titulo;
            string cuerpo;
            if (f.PedidoExistente.HasValue)
            {
                // 17/12/26: cambios en un pedido que ya existía
                int numero = f.PedidoExistente.Value;
                if (f.Estado == EstadosAutorizacionPedido.AUTORIZADA)
                {
                    titulo = $"Cambios en el pedido {numero} autorizados";
                    cuerpo = $"{quien} ha autorizado los cambios en su pedido {numero} {del}: ya están guardados."
                        + (string.IsNullOrWhiteSpace(f.MotivoResolucion) ? string.Empty : $" Comentario: {f.MotivoResolucion.Trim()}");
                }
                else
                {
                    titulo = $"Cambios en el pedido {numero} no autorizados";
                    cuerpo = $"{quien} no ha autorizado los cambios en su pedido {numero} {del}: el pedido sigue como estaba."
                        + (string.IsNullOrWhiteSpace(f.MotivoResolucion) ? string.Empty : $" Motivo: {f.MotivoResolucion.Trim().TrimEnd('.')}.");
                }
            }
            else if (f.Estado == EstadosAutorizacionPedido.AUTORIZADA)
            {
                titulo = f.PedidoCreado.HasValue ? $"Pedido {f.PedidoCreado.Value} autorizado" : "Pedido autorizado";
                cuerpo = $"{quien} ha autorizado su pedido {del}" + (f.PedidoCreado.HasValue ? $": es el pedido {f.PedidoCreado.Value}." : ".")
                    + (string.IsNullOrWhiteSpace(f.MotivoResolucion) ? string.Empty : $" Comentario: {f.MotivoResolucion.Trim()}");
            }
            else
            {
                titulo = "Pedido no autorizado";
                cuerpo = $"{quien} no ha autorizado su pedido {del}."
                    + (string.IsNullOrWhiteSpace(f.MotivoResolucion) ? string.Empty : $" Motivo: {f.MotivoResolucion.Trim().TrimEnd('.')}.");
            }
            Dictionary<string, string> datos = Datos(TIPO_RESUELTA, f);
            datos["estado"] = f.Estado;
            if (f.PedidoCreado.HasValue)
            {
                datos["pedido"] = f.PedidoCreado.Value.ToString(CultureInfo.InvariantCulture);
            }
            return new NotificacionPushDTO { Titulo = titulo, Cuerpo = cuerpo, Tipo = TIPO_RESUELTA, Datos = datos };
        }

        /// <summary>
        /// Nesto#657: a los DEMÁS que podían autorizarla, cuando otro la autoriza, la deniega o quien la pidió la anula. Aviso discreto (NO
        /// urgente) en la campana; al guardarse, sus Nesto reciben «hayNotificacionesNuevas» y el aviso de encima de la lista de pedidos
        /// se vuelve a leer. Con el pedido creado lleva Datos["pedido"]: la campana lo abre como cualquier aviso de un pedido.
        /// </summary>
        public const string TIPO_CERRADA = "AutorizacionPedidoCerrada";

        /// <summary>«del cliente 32690» (sin el nombre, como lo pidió Carlos el 01/12/26).</summary>
        private static string DelCliente(FilaAutorizacionPedido f)
        {
            string cliente = Cliente(f.Cliente, f.Contacto, null);
            return cliente.StartsWith("el ", StringComparison.Ordinal) ? "del " + cliente.Substring(3) : "de " + cliente;
        }

        /// <summary>17/12/26: «el pedido del cliente 32690» o, si son cambios, «los cambios en el pedido 931542 del cliente 32690».</summary>
        private static string QueSePide(FilaAutorizacionPedido f)
            => f.PedidoExistente.HasValue ? $"los cambios en el pedido {f.PedidoExistente.Value} {DelCliente(f)}" : $"el pedido {DelCliente(f)}";

        /// <summary>17/12/26: «Cambios en el pedido 931542» (null si es un pedido nuevo).</summary>
        public static string TextoPedidoExistente(int? pedidoExistente)
            => pedidoExistente.HasValue ? $"Cambios en el pedido {pedidoExistente.Value}" : null;

        /// <summary>«el viernes 27/11» (con el año si no es el de <paramref name="ahora"/>).</summary>
        public static string Dia(DateTime fecha, DateTime ahora)
            => "el " + fecha.ToString("dddd", castellano) + " " + fecha.ToString(fecha.Year == ahora.Year ? "dd/MM" : "dd/MM/yyyy", castellano);

        /// <summary>
        /// Nesto#657: el recordatorio a los que pueden autorizarla. «Lleva pendiente de autorizar desde el viernes 27/11 el pedido del
        /// cliente 32690 (256,28 €), que pidió DLopez.» Mismo tipo que el aviso inicial: al pulsarlo se abre la ventana en esa solicitud.
        /// </summary>
        public static NotificacionPushDTO Recordatorio(FilaAutorizacionPedido f, DateTime ahora)
        {
            string quien = ReglaOmitirValidacionPedido.SinDominio(f.Solicitante) ?? "alguien";
            Dictionary<string, string> datos = Datos(TIPO_PEDIDA, f);
            datos["recordatorio"] = "1";
            return new NotificacionPushDTO
            {
                Titulo = $"Autorización de pedido sin resolver: {quien}",
                Cuerpo = $"Lleva pendiente de autorizar desde {Dia(f.FechaSolicitud, ahora)} {QueSePide(f)} ({Importe(f.Importe)}), que pidió {quien}.",
                Tipo = TIPO_PEDIDA,
                Datos = datos
            };
        }

        /// <summary>
        /// Sugerencia 1763: el recordatorio que manda A MANO quien la pidió. «DLopez le recuerda que sigue pendiente de autorizar el
        /// pedido del cliente 32690 (256,28 €), que pidió el viernes 27/11 a las 11:01.» Mismo tipo que el aviso inicial.
        /// </summary>
        public static NotificacionPushDTO RecordatorioAMano(FilaAutorizacionPedido f, DateTime ahora)
        {
            string quien = ReglaOmitirValidacionPedido.SinDominio(f.Solicitante) ?? "alguien";
            Dictionary<string, string> datos = Datos(TIPO_PEDIDA, f);
            datos["recordatorio"] = "1";
            return new NotificacionPushDTO
            {
                Titulo = $"{quien} le recuerda una autorización de pedido",
                Cuerpo = $"{quien} le recuerda que sigue pendiente de autorizar {QueSePide(f)} ({Importe(f.Importe)}), que pidió " +
                    $"{(f.FechaSolicitud.Date == ahora.Date ? "hoy" : Dia(f.FechaSolicitud, ahora))} a las {f.FechaSolicitud.ToString("HH:mm", castellano)}.",
                Tipo = TIPO_PEDIDA,
                Datos = datos
            };
        }

        /// <summary>Nesto#657: el recordatorio a quien la pidió (sigue pendiente). Al pulsarlo, la ventana en esa solicitud.</summary>
        public static NotificacionPushDTO RecordatorioAlSolicitante(FilaAutorizacionPedido f, DateTime ahora, bool hayQuienAutorice)
        {
            Dictionary<string, string> datos = Datos(TIPO_PEDIDA, f);
            datos["recordatorio"] = "1";
            return new NotificacionPushDTO
            {
                Titulo = "Su pedido sigue pendiente de autorizar",
                Cuerpo = (f.PedidoExistente.HasValue
                        ? $"Sus cambios en el pedido {f.PedidoExistente.Value} {DelCliente(f)} ({Importe(f.Importe)}) llevan pendientes de autorizar desde {Dia(f.FechaSolicitud, ahora)}. "
                        : $"Su pedido {DelCliente(f)} ({Importe(f.Importe)}) lleva pendiente de autorizar desde {Dia(f.FechaSolicitud, ahora)}. ")
                    + (hayQuienAutorice
                        ? "Se lo hemos vuelto a recordar a quien puede autorizarlo."
                        : "No hay nadie que pueda autorizarlo: avise a Dirección."),
                Tipo = TIPO_PEDIDA,
                Datos = datos
            };
        }

        /// <summary>
        /// Nesto#657: a los demás que podían autorizarla, ya resuelta. «El pedido del cliente 32690 que pedía autorización ya lo ha
        /// autorizado Carlos: es el pedido 931200.» / «… ya lo ha denegado Carlos.» / «… ya no hace falta: lo ha anulado DLopez, que lo pidió.»
        /// </summary>
        public static NotificacionPushDTO CerradaParaLosDemas(FilaAutorizacionPedido f)
        {
            string quien = ReglaOmitirValidacionPedido.SinDominio(f.UsuarioResolucion) ?? "alguien";
            string inicio = $"El pedido {DelCliente(f)} que pedía autorización";
            string cuerpo;
            if (f.PedidoExistente.HasValue)
            {
                cuerpo = CerradaCambios(f, quien);
            }
            else
            {
                switch (f.Estado)
                {
                    case EstadosAutorizacionPedido.AUTORIZADA:
                        cuerpo = $"{inicio} ya lo ha autorizado {quien}" + (f.PedidoCreado.HasValue ? $": es el pedido {f.PedidoCreado.Value}." : ".");
                        break;
                    case EstadosAutorizacionPedido.DENEGADA:
                        cuerpo = $"{inicio} ya lo ha denegado {quien}.";
                        break;
                    case EstadosAutorizacionPedido.ANULADA:
                        cuerpo = $"{inicio} ya no hace falta: lo ha anulado {quien}, que lo pidió.";
                        break;
                    default:
                        cuerpo = $"{inicio} ya no está pendiente ({f.Estado}).";
                        break;
                }
            }
            Dictionary<string, string> datos = Datos(TIPO_CERRADA, f);
            datos["estado"] = f.Estado;
            if (f.PedidoCreado.HasValue)
            {
                datos["pedido"] = f.PedidoCreado.Value.ToString(CultureInfo.InvariantCulture);
            }
            return new NotificacionPushDTO { Titulo = "Autorización de pedido resuelta", Cuerpo = cuerpo, Tipo = TIPO_CERRADA, Datos = datos };
        }

        /// <summary>17/12/26: a los demás, cuando eran cambios en un pedido que ya existía.</summary>
        private static string CerradaCambios(FilaAutorizacionPedido f, string quien)
        {
            string cambios = $"Los cambios en el pedido {f.PedidoExistente.Value} {DelCliente(f)} que pedían autorización";
            switch (f.Estado)
            {
                case EstadosAutorizacionPedido.AUTORIZADA:
                    return $"{cambios} ya los ha autorizado {quien}: ya están guardados.";
                case EstadosAutorizacionPedido.DENEGADA:
                    return $"{cambios} ya los ha denegado {quien}.";
                case EstadosAutorizacionPedido.ANULADA:
                    return $"{cambios} ya no hacen falta: los ha anulado {quien}, que los pidió.";
                default:
                    return $"{cambios} ya no están pendientes ({f.Estado}).";
            }
        }

        /// <summary>«notificacionResuelta» a los demás que podían autorizarla (Nesto la quita de la campana).</summary>
        public static NotificacionResueltaDTO NotificacionResuelta(FilaAutorizacionPedido f) => new NotificacionResueltaDTO
        {
            Tipo = TIPO_PEDIDA,
            Referencia = f.Id.ToString(CultureInfo.InvariantCulture),
            Respondio = ReglaOmitirValidacionPedido.SinDominio(f.UsuarioResolucion),
            Resultado = f.Estado
        };

        private static Dictionary<string, string> Datos(string tipo, FilaAutorizacionPedido f)
        {
            var datos = new Dictionary<string, string>
            {
                [NotificacionesUrgentes.DATO_TIPO] = tipo,
                ["id"] = f.Id.ToString(CultureInfo.InvariantCulture),
                [NotificacionesUrgentes.DATO_REFERENCIA] = f.Id.ToString(CultureInfo.InvariantCulture),
                ["empresa"] = string.IsNullOrWhiteSpace(f.Empresa) ? Constantes.Empresas.EMPRESA_POR_DEFECTO : f.Empresa.Trim()
            };
            if (!string.IsNullOrWhiteSpace(f.Cliente))
            {
                datos["cliente"] = f.Cliente.Trim();
            }
            if (!string.IsNullOrWhiteSpace(f.Contacto))
            {
                datos["contacto"] = f.Contacto.Trim();
            }
            if (f.PedidoExistente.HasValue)
            {
                // 17/12/26 (aditivo): son cambios en este pedido
                datos["pedidoExistente"] = f.PedidoExistente.Value.ToString(CultureInfo.InvariantCulture);
            }
            return datos;
        }
    }
}
