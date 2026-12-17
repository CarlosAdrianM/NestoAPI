using NestoAPI.Infraestructure.ValidadoresServirJunto;
using NestoAPI.Models;
using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.Data.Entity;
using System.Linq;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.PedidosVenta
{
    /// <summary>
    /// Novedad 1711 (pedido 933411 de Reina, Carlos 17/12/26): en «Pagar todo y servir lo que falta», lo que la clienta NO se lleva hoy aunque
    /// haya stock en la tienda. LÍMITE de Carlos: «pagar todo e ir a recogerlo a tienda cuando quiera la clienta, bien; pagarlo todo, que se
    /// lleve lo que quiera de tienda ahora y el resto de Algete de una vez, también; lo que no permitimos de ninguna manera es pagarlo todo,
    /// que se lleve una parte de tienda y el resto mandarlo de Algete poco a poco». Los textos (ensayo, hecho y nota) dicen distinto lo que no
    /// se lleva teniendo stock y lo que no hay. PURA. Sin «no se lo lleva hoy» (NoSeLleva = 0 en todas las líneas), los textos de antes.
    /// </summary>
    public static class ReglaNoSeLlevaHoy
    {
        /// <summary>«Ruta»: lo que no se lleva sale de Algete con lo demás, todo junto. Sin nada marcado, el texto de siempre.</summary>
        public static string TextoRuta(DecisionRecogerTienda d, string rutaNota)
        {
            List<string> noSeLleva = ProductosNoSeLleva(d);
            if (!noSeLleva.Any())
            {
                return $"Lo que falta se le enviará por ruta ({rutaNota}) desde Algete en cuanto haya stock de todo.";
            }
            string conLoQueFalta = d.Lineas.Any(l => l.Falta > 0) ? " con lo que falta" : string.Empty;
            return $"Lo que no se lleva hoy ({ReglaLoQueFaltaEnAlgete.Referencias(noSeLleva)}) no sale de la tienda: se le enviará por ruta " +
                $"({rutaNota}) desde Algete{conLoQueFalta}, todo junto, en cuanto haya stock de todo.";
        }

        /// <summary>
        /// «Recoge en tienda»: lo que no se lleva se queda en la tienda para cuando venga a recogerlo (sin prometer reposición); lo que falta,
        /// el texto de la novedad 1711 (<see cref="ReglaLoQueFaltaEnAlgete.TextoRecogeEnTienda"/>). Sin nada marcado, el texto de siempre.
        /// </summary>
        public static string TextoRecogeEnTienda(DecisionRecogerTienda d, DateTime? proximaReposicion)
        {
            List<string> noSeLleva = ProductosNoSeLleva(d);
            if (!noSeLleva.Any())
            {
                return ReglaLoQueFaltaEnAlgete.TextoRecogeEnTienda(d, proximaReposicion);
            }
            string tienda = TextosServirJuntoTienda.Sede(d.Almacen);
            string enTienda = $"Lo que no se lleva hoy ({ReglaLoQueFaltaEnAlgete.Referencias(noSeLleva)}) se queda en la tienda de {tienda} para " +
                "cuando venga a recogerlo.";
            return d.Lineas.Any(l => l.Falta > 0)
                ? enTienda + "\r\n" + ReglaLoQueFaltaEnAlgete.TextoRecogeEnTienda(d, proximaReposicion)
                : enTienda;
        }

        /// <summary>
        /// «Recoge en tienda»: cuándo está TODO en la tienda. Si no falta nada por stock (solo hay lo que no se lleva), ya está: hoy. Si no, la
        /// regla de la novedad 1711 (<see cref="ReglaLoQueFaltaEnAlgete.LlegadaEstimada"/>).
        /// </summary>
        public static DateTime? LlegadaEstimada(DecisionRecogerTienda d, DateTime? proximaReposicion, DateTime hoy)
            => d != null && d.Lineas.Any() && !d.Lineas.Any(l => l.Falta > 0)
                ? hoy.Date
                : ReglaLoQueFaltaEnAlgete.LlegadaEstimada(d, proximaReposicion);

        /// <summary>Para el rastro: por producto, lo que no se llevó habiendo stock y lo que faltaba.</summary>
        public static List<NoSeLlevaRecogerTienda> PorProducto(DecisionRecogerTienda d)
            => (d?.Lineas ?? new List<LineaPagarTodoYServirLoQueFaltaDTO>())
                .GroupBy(l => ReglaRecogerTienda.Clave(l.Producto))
                .Where(g => g.Sum(l => l.NoSeLleva) > 0)
                .Select(g => new NoSeLlevaRecogerTienda
                {
                    Producto = g.First().Producto?.Trim(),
                    Unidades = g.Sum(l => l.NoSeLleva),
                    Falta = g.Sum(l => l.Falta)
                })
                .ToList();

        /// <summary>
        /// El aviso de la nota con «Recoge en tienda» si la clienta no se llevó algo habiendo stock; null si no (vale el de antes). Primero lo
        /// que se queda en la tienda y después, para lo que faltaba, <paramref name="avisoDeLoQueFalta"/> (el aviso de siempre o el de la
        /// novedad 1711, sin repetir su principio). Una nota y la misma fecha que antes: no cambia cómo nace.
        /// </summary>
        public static string AvisoNotaRecogeEnTienda(string almacenTienda, IEnumerable<string> productosNota, EntregaGuardadaRecogerTienda guardada,
            DateTime? llegada, string avisoSinFecha, Func<IList<string>, string> avisoDeLoQueFalta)
        {
            List<string> enNota = Distintos(productosNota);
            Dictionary<string, NoSeLlevaRecogerTienda> noSeLleva = PorClave(guardada);
            List<string> seQuedan = enNota.Where(p => noSeLleva.ContainsKey(ReglaRecogerTienda.Clave(p))).ToList();
            if (!seQuedan.Any())
            {
                return null;
            }
            string inicio = Inicio(almacenTienda);
            string enTienda = $"{ReglaLoQueFaltaEnAlgete.Referencias(seQuedan.Select(p => ConUnidades(p, noSeLleva[ReglaRecogerTienda.Clave(p)].Unidades)).ToList())}: " +
                "NO SE LO LLEVÓ y se queda en la tienda (había stock) para cuando venga a recogerlo.";
            List<string> faltan = enNota.Where(p => !noSeLleva.TryGetValue(ReglaRecogerTienda.Clave(p), out NoSeLlevaRecogerTienda n) || n.Falta > 0).ToList();
            if (!faltan.Any())
            {
                return inicio + enTienda + (llegada.HasValue ? string.Empty : "\r\n" + avisoSinFecha);
            }
            string resto = avisoDeLoQueFalta?.Invoke(faltan) ?? string.Empty;
            if (resto.StartsWith(inicio, StringComparison.Ordinal))
            {
                resto = resto.Substring(inicio.Length);
            }
            return inicio + enTienda + " Lo demás: " + resto;
        }

        /// <summary>
        /// El aviso de la nota por «Ruta» si la clienta no se llevó algo habiendo stock; null si no (vale <c>AvisoPorRuta</c> de siempre).
        /// </summary>
        public static string AvisoNotaRuta(string almacenTienda, EntregaGuardadaRecogerTienda guardada)
        {
            List<string> noSeLleva = PorClave(guardada).Values.Select(n => n.Producto?.Trim()).Where(p => !string.IsNullOrEmpty(p)).ToList();
            if (!noSeLleva.Any())
            {
                return null;
            }
            return $"SE ENVÍA POR RUTA DESDE ALGETE, TODO JUNTO: es lo que faltaba en la tienda de {TextosServirJuntoTienda.Sede(almacenTienda?.Trim())} " +
                $"y lo que la clienta no se llevó aunque había en la tienda ({ReglaLoQueFaltaEnAlgete.Referencias(noSeLleva)}). No se sirve por partes.";
        }

        private static string Inicio(string almacenTienda)
            => $"SE RECOGE EN LA TIENDA DE {TextosServirJuntoTienda.Sede(almacenTienda?.Trim()).ToUpperInvariant()}: ";

        private static string ConUnidades(string producto, int unidades) => $"{producto} ({unidades} {(unidades == 1 ? "ud." : "uds.")})";

        private static List<string> ProductosNoSeLleva(DecisionRecogerTienda d)
            => (d?.Lineas ?? new List<LineaPagarTodoYServirLoQueFaltaDTO>()).Where(l => l.NoSeLleva > 0).OrderBy(l => l.NumeroOrden)
                .Select(l => l.Producto?.Trim()).Where(p => !string.IsNullOrEmpty(p))
                .GroupBy(ReglaRecogerTienda.Clave).Select(g => g.First()).ToList();

        private static List<string> Distintos(IEnumerable<string> productos)
            => (productos ?? Enumerable.Empty<string>()).Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p.Trim())
                .GroupBy(ReglaRecogerTienda.Clave).Select(g => g.First()).ToList();

        private static Dictionary<string, NoSeLlevaRecogerTienda> PorClave(EntregaGuardadaRecogerTienda guardada)
            => (guardada?.NoSeLleva ?? new List<NoSeLlevaRecogerTienda>())
                .Where(n => n != null && !string.IsNullOrWhiteSpace(n.Producto) && n.Unidades > 0)
                .GroupBy(n => ReglaRecogerTienda.Clave(n.Producto))
                .ToDictionary(g => g.Key, g => g.First());
    }

    /// <summary>
    /// Novedad 1711 (Carlos 17/12/26): la nota de entrega que nace de «Pagar todo y servir lo que falta» con «Ruta» sale de Algete TODO JUNTO
    /// y no se puede pasar a un modo que la sirva por partes. Se reconoce por el rastro, nunca por el comentario: la marca que deja
    /// <see cref="NotasEntrega.CreadorNotaEntregaPendiente"/> al crearla (Modificaciones, Tabla <see cref="TABLA_MARCA"/>) o, para las nacidas
    /// antes de la marca, la última elección «Ruta» del pedido de origen (Tabla <see cref="ReglaRecogerTienda.TABLA_MODIFICACIONES"/>). PURA.
    /// </summary>
    public static class ReglaNotaRutaTodoJunto
    {
        public const string TABLA_MARCA = "NotaEntregaRutaTodoJunto";

        /// <summary>«Empresa 1 · pedido 933500» (la misma forma que el rastro de la elección).</summary>
        public static string Clave(string empresa, int pedido) => ReglaRecogerTienda.RastroAnterior(empresa, pedido);

        /// <summary>Los modos que no la parten: todo junto (1), junto con lo pendiente (6) y retenido (5, no sale).</summary>
        public static bool ModoPermitido(byte modoEfectivo)
            => Constantes.Pedidos.ModosServicio.EsTodoJunto(modoEfectivo) || Constantes.Pedidos.ModosServicio.EsRetenido(modoEfectivo);

        public static string MensajeCambioModo(int nota, byte modoNuevo)
            => $"La nota de entrega {nota} es lo que faltaba de un pedido pagado entero en la tienda y se envía por ruta desde Algete todo junto: " +
               $"no se puede pasar a «{Constantes.Pedidos.ModosServicio.Nombre(modoNuevo)}». Lo que se paga todo en la tienda y se manda desde Algete " +
               "sale de una vez, nunca por partes.";

        public static string MensajeServirLoQueHay(int nota)
            => $"La nota de entrega {nota} es lo que faltaba de un pedido pagado entero en la tienda y se envía por ruta desde Algete todo junto: " +
               "no se puede servir solo lo que hay. Elija «Esperar»: saldrá cuando esté todo.";

        /// <summary>El JSON de la marca (para saber de dónde viene).</summary>
        public static string MarcaNueva(int pedidoOrigen, int albaranOrigen, string almacenTienda)
            => JsonConvert.SerializeObject(new { PedidoOrigen = pedidoOrigen, AlbaranOrigen = albaranOrigen, Almacen = almacenTienda?.Trim() });

        /// <summary>
        /// ¿Es una nota «Ruta» todo junto? Con la marca de la nota, sí. Sin ella, si la última elección del pedido de origen fue «Ruta» (notas
        /// nacidas antes de la marca).
        /// </summary>
        public static bool EsNotaRuta(IEnumerable<FilaRastroNotaRuta> filas, string claveNota, string claveOrigen)
        {
            List<FilaRastroNotaRuta> lista = (filas ?? Enumerable.Empty<FilaRastroNotaRuta>()).Where(f => f != null).ToList();
            if (lista.Any(f => f.Tabla == TABLA_MARCA && f.Anterior == claveNota))
            {
                return true;
            }
            if (claveOrigen == null)
            {
                return false;
            }
            FilaRastroNotaRuta eleccion = lista.Where(f => f.Tabla == ReglaRecogerTienda.TABLA_MODIFICACIONES && f.Anterior == claveOrigen)
                .OrderByDescending(f => f.Id).FirstOrDefault();
            return ReglaRecogerTienda.LeerEntregaGuardada(eleccion?.Nuevo)?.Entrega == EntregasLoQueFalta.RUTA;
        }
    }

    public class FilaRastroNotaRuta
    {
        public int Id { get; set; }
        public string Tabla { get; set; }
        public string Anterior { get; set; }
        public string Nuevo { get; set; }
    }

    /// <summary>Novedad 1711: la lectura (UNA consulta a Modificaciones) y las dos guardas que la usan.</summary>
    public static class GuardaNotaRutaTodoJunto
    {
        /// <summary>Lee si la nota es «Ruta» todo junto. Una consulta; solo se llama para notas de entrega.</summary>
        public static async Task<bool> EsNotaRuta(NVEntities db, string empresa, int nota, int? pedidoOrigen)
        {
            string claveNota = ReglaNotaRutaTodoJunto.Clave(empresa, nota);
            string claveOrigen = pedidoOrigen.HasValue && pedidoOrigen.Value > 0 ? ReglaNotaRutaTodoJunto.Clave(empresa, pedidoOrigen.Value) : null;
            string tablaMarca = ReglaNotaRutaTodoJunto.TABLA_MARCA;
            string tablaEleccion = ReglaRecogerTienda.TABLA_MODIFICACIONES;
            List<FilaRastroNotaRuta> filas = await db.Modificaciones
                .Where(m => (m.Tabla == tablaMarca && m.Anterior == claveNota)
                    || (claveOrigen != null && m.Tabla == tablaEleccion && m.Anterior == claveOrigen))
                .Select(m => new FilaRastroNotaRuta { Id = m.id, Tabla = m.Tabla, Anterior = m.Anterior, Nuevo = m.Nuevo })
                .ToListAsync().ConfigureAwait(false);
            return ReglaNotaRutaTodoJunto.EsNotaRuta(filas, claveNota, claveOrigen);
        }

        /// <summary>
        /// PUT del pedido: el motivo si se intenta pasar una nota «Ruta» todo junto a un modo que la parte; null si vale. No consulta nada si
        /// no es una nota, si el modo no cambia o si el modo nuevo no la parte.
        /// </summary>
        public static async Task<string> MotivoCambioModo(CabPedidoVta cabecera, byte modoAnterior, byte modoNuevo,
            Func<string, int, int?, Task<bool>> esNotaRuta)
        {
            if (cabecera == null || !cabecera.NotaEntrega || modoNuevo == modoAnterior || ReglaNotaRutaTodoJunto.ModoPermitido(modoNuevo)
                || esNotaRuta == null)
            {
                return null;
            }
            bool esRuta = await esNotaRuta(cabecera.Empresa?.Trim(), cabecera.Número, cabecera.PedidoOrigen).ConfigureAwait(false);
            return esRuta ? ReglaNotaRutaTodoJunto.MensajeCambioModo(cabecera.Número, modoNuevo) : null;
        }

        /// <summary>
        /// «Servir lo que hay» de un pedido retenido por falta: ¿es una nota «Ruta» todo junto? Dos lecturas cortas (la cabecera y, solo si es
        /// nota, el rastro), en una acción que se usa poco.
        /// </summary>
        public static async Task<bool> EsNotaRutaDelPedido(string empresa, int pedido)
        {
            using (var db = new NVEntities())
            {
                var cabecera = await db.CabPedidoVtas.Where(c => c.Empresa == empresa && c.Número == pedido)
                    .Select(c => new { c.NotaEntrega, c.PedidoOrigen }).FirstOrDefaultAsync().ConfigureAwait(false);
                return cabecera != null && cabecera.NotaEntrega && await EsNotaRuta(db, empresa, pedido, cabecera.PedidoOrigen).ConfigureAwait(false);
            }
        }
    }
}
