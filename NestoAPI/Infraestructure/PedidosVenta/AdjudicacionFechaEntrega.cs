using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace NestoAPI.Infraestructure.PedidosVenta
{
    /// <summary>
    /// Incidencia 1750 (corte 1): el interruptor de la adjudicación por antigüedad en la fecha de entrega. ParametrosUsuario empresa 1, usuario
    /// «(defecto)», clave <see cref="InterruptorAdjudicacionPorAntiguedad.CLAVE"/>.
    /// </summary>
    public enum ModoAdjudicacionPorAntiguedad
    {
        /// <summary>«Apagado» o «0»: la regla de antes y no se calcula ni se apunta nada.</summary>
        Apagado,
        /// <summary>Sin fila (o cualquier otro valor): la fecha que ve el usuario sale con la regla de antes y se apunta la diferencia con la nueva.</summary>
        Sombra,
        /// <summary>«Encendido» o «1»: la fecha sale con la adjudicación por antigüedad (y se sigue apuntando la diferencia con la de antes).</summary>
        Encendido
    }

    /// <summary>Incidencia 1750: lee el interruptor (caché de 5 minutos; si no se puede leer, Sombra, que no cambia nada de lo que se ve).</summary>
    public static class InterruptorAdjudicacionPorAntiguedad
    {
        public const string CLAVE = "FechasEntrega.AdjudicacionPorAntiguedad";
        internal const string USUARIO_DEFECTO = "(defecto)";
        private static readonly TimeSpan CADUCIDAD = TimeSpan.FromMinutes(5);
        private static readonly object cerrojo = new object();
        private static string valor;
        private static DateTime leido = DateTime.MinValue;

        /// <summary>Para los tests (null = ParametrosUsuario).</summary>
        internal static Func<string> Sustituto { get; set; }

        public static ModoAdjudicacionPorAntiguedad Modo()
        {
            if (Sustituto != null)
            {
                return Interpretar(Sustituto());
            }
            lock (cerrojo)
            {
                if (DateTime.UtcNow - leido > CADUCIDAD)
                {
                    try
                    {
                        valor = new LectorParametrosUsuario().LeerParametroSinDefecto(Constantes.Empresas.EMPRESA_POR_DEFECTO, USUARIO_DEFECTO, CLAVE);
                    }
                    catch
                    {
                        valor = null; // sin poder leer: Sombra
                    }
                    leido = DateTime.UtcNow;
                }
                return Interpretar(valor);
            }
        }

        public static ModoAdjudicacionPorAntiguedad Interpretar(string texto)
        {
            string limpio = texto?.Trim();
            if (limpio == "0" || string.Equals(limpio, "Apagado", StringComparison.OrdinalIgnoreCase))
            {
                return ModoAdjudicacionPorAntiguedad.Apagado;
            }
            if (limpio == "1" || string.Equals(limpio, "Encendido", StringComparison.OrdinalIgnoreCase))
            {
                return ModoAdjudicacionPorAntiguedad.Encendido;
            }
            return ModoAdjudicacionPorAntiguedad.Sombra;
        }
    }

    /// <summary>Incidencia 1750: una fila de <c>dbo.FechasEntregaAdjudicacionSombra</c> (una diferencia entre la regla de antes y la nueva).</summary>
    public class FilaSombraAdjudicacionDTO
    {
        public long Id { get; set; }
        public DateTime Fecha { get; set; }
        public string Empresa { get; set; }
        public int Pedido { get; set; }
        /// <summary>«Sombra» o «Encendido»: cuál de las dos vio el usuario.</summary>
        public string Modo { get; set; }
        /// <summary>Quién lo calculó: «el pedido 933092, que se está modificando en la plantilla», la promesa en riesgo…</summary>
        public string QuienEspera { get; set; }
        /// <summary>La fecha de entrega a la agencia con la regla de antes (el disponible de todas las sedes).</summary>
        public DateTime? FechaAntes { get; set; }
        /// <summary>La fecha con la adjudicación por antigüedad.</summary>
        public DateTime? FechaNueva { get; set; }
        public bool CambiaFecha { get; set; }
        /// <summary>Productos cuyo reparto cambia, separados por comas.</summary>
        public string Productos { get; set; }
        /// <summary>Una línea por línea del pedido que cambia: «35946 x1: tiendas 0 → 1, sin fecha 1 → 0».</summary>
        public string Diferencias { get; set; }
        public string RepartoAntes { get; set; }
        public string RepartoNuevo { get; set; }
        public string MotivoAntes { get; set; }
        public string MotivoNuevo { get; set; }
        /// <summary>SHA-256 de lo que cambia (no las fechas): la misma diferencia del mismo pedido se apunta una vez al día.</summary>
        public string Huella { get; set; }
        public DateTime FechaCalculo { get; set; }
    }

    /// <summary>Incidencia 1750: lo que devuelve el GET de la sombra.</summary>
    public class SombraAdjudicacionDTO
    {
        public string Modo { get; set; }
        public bool TablaDisponible { get; set; }
        public DateTime Desde { get; set; }
        public DateTime Hasta { get; set; }
        public int Filas { get; set; }
        public int PedidosDistintos { get; set; }
        public int CambianFecha { get; set; }
        /// <summary>Con la regla nueva la fecha sale antes (al pedido más antiguo le aparece lo que le corresponde).</summary>
        public int Adelantan { get; set; }
        /// <summary>Con la regla nueva la fecha sale después (el posterior ya no cuenta con lo que es de otro).</summary>
        public int Retrasan { get; set; }
        public List<FilaSombraAdjudicacionDTO> Detalle { get; set; } = new List<FilaSombraAdjudicacionDTO>();
    }

    /// <summary>
    /// Incidencia 1750 (corte 1): el reparto de cada línea de la fecha de entrega en texto y la comparación entre la regla de antes y la de la
    /// adjudicación por antigüedad. Puro.
    /// </summary>
    public static class ReglaSombraAdjudicacion
    {
        /// <summary>
        /// El reparto de una línea: «35946 x2: Algete 1, kits 0, montaje 0, tiendas REI 1, de camino 0, hacia tiendas 0, proveedor 0, sin fecha 0
        /// (motivo)». Siempre con todos los campos, para comparar texto con texto.
        /// </summary>
        public static string Reparto(LineaFechaEntregaAgencia l)
        {
            if (l == null)
            {
                return string.Empty;
            }
            string tiendas = l.EnTiendas == null || !l.EnTiendas.Any(t => t.Value > 0)
                ? "0"
                : string.Join(" ", l.EnTiendas.Where(t => t.Value > 0).OrderBy(t => t.Key, StringComparer.OrdinalIgnoreCase).Select(t => $"{t.Key} {t.Value}"));
            int sinFecha = CertezaFechaEntrega.SinStock(l);
            string texto = $"{l.Producto?.Trim()} x{l.Cantidad}: Algete {l.EnAlgete}, kits {l.DeKits?.Values.Sum() ?? 0}, montaje {l.Montaje + l.MontajeConComponentes}, " +
                $"tiendas {tiendas}, de camino {l.EnCaminoDeTiendas}, hacia tiendas {l.HaciaTiendas?.Sum(h => h?.Unidades ?? 0) ?? 0}, " +
                $"proveedor {l.DelProveedor}{(l.DelProveedor > 0 && l.FechaProveedor.HasValue ? " (" + l.FechaProveedor.Value.ToString("dd/MM/yy", CultureInfo.InvariantCulture) + ")" : string.Empty)}, " +
                $"sin fecha {sinFecha}";
            return sinFecha > 0 && !string.IsNullOrWhiteSpace(l.MotivoSinFecha) ? $"{texto} ({l.MotivoSinFecha.Trim()})" : texto;
        }

        /// <summary>
        /// La fila de la sombra si el reparto cambia (null si es idéntico línea a línea). <paramref name="antes"/> y <paramref name="nuevo"/> son las
        /// mismas líneas del pedido, en el mismo orden (las da <see cref="RepartidorStockFechaEntregaAgencia.Repartir"/> con y sin adjudicación).
        /// </summary>
        public static FilaSombraAdjudicacionDTO Comparar(string empresa, int pedido, ModoAdjudicacionPorAntiguedad modo, string quienEspera,
            IList<LineaFechaEntregaAgencia> antes, IList<LineaFechaEntregaAgencia> nuevo, DateTime ahora)
        {
            antes = antes ?? new List<LineaFechaEntregaAgencia>();
            nuevo = nuevo ?? new List<LineaFechaEntregaAgencia>();
            var diferencias = new List<string>();
            var productos = new List<string>();
            int lineas = Math.Max(antes.Count, nuevo.Count);
            for (int i = 0; i < lineas; i++)
            {
                LineaFechaEntregaAgencia a = i < antes.Count ? antes[i] : null;
                LineaFechaEntregaAgencia n = i < nuevo.Count ? nuevo[i] : null;
                string diferencia = Diferencia(a, n);
                if (diferencia != null)
                {
                    diferencias.Add(diferencia);
                    string producto = (a ?? n)?.Producto?.Trim();
                    if (!string.IsNullOrEmpty(producto) && !productos.Contains(producto, StringComparer.OrdinalIgnoreCase))
                    {
                        productos.Add(producto);
                    }
                }
            }
            if (!diferencias.Any())
            {
                return null;
            }
            string textoDiferencias = string.Join(Environment.NewLine, diferencias);
            return new FilaSombraAdjudicacionDTO
            {
                Fecha = ahora.Date,
                Empresa = string.IsNullOrWhiteSpace(empresa) ? Constantes.Empresas.EMPRESA_POR_DEFECTO : empresa.Trim(),
                Pedido = pedido,
                Modo = modo.ToString(),
                QuienEspera = quienEspera,
                Productos = string.Join(", ", productos),
                Diferencias = textoDiferencias,
                RepartoAntes = string.Join(Environment.NewLine, antes.Select(Reparto)),
                RepartoNuevo = string.Join(Environment.NewLine, nuevo.Select(Reparto)),
                Huella = Huella(textoDiferencias),
                FechaCalculo = ahora
            };
        }

        /// <summary>Pone las dos fechas en la fila y si cambia.</summary>
        public static void ConFechas(FilaSombraAdjudicacionDTO fila, DateTime? antes, string motivoAntes, DateTime? nueva, string motivoNuevo)
        {
            if (fila == null)
            {
                return;
            }
            fila.FechaAntes = antes;
            fila.FechaNueva = nueva;
            fila.MotivoAntes = motivoAntes;
            fila.MotivoNuevo = motivoNuevo;
            fila.CambiaFecha = antes?.Date != nueva?.Date;
        }

        /// <summary>«35946 x1: tiendas 0 → REI 1, sin fecha 1 → 0» con solo lo que cambia; null si no cambia nada.</summary>
        internal static string Diferencia(LineaFechaEntregaAgencia antes, LineaFechaEntregaAgencia nuevo)
        {
            string a = Reparto(antes);
            string n = Reparto(nuevo);
            if (a == n)
            {
                return null;
            }
            string[] partesA = Partes(a, out string cabecera);
            string[] partesN = Partes(n, out string cabeceraNueva);
            var cambios = new List<string>();
            for (int i = 0; i < Math.Max(partesA.Length, partesN.Length); i++)
            {
                string pa = i < partesA.Length ? partesA[i] : string.Empty;
                string pn = i < partesN.Length ? partesN[i] : string.Empty;
                if (pa == pn)
                {
                    continue;
                }
                string nombre = Nombre(pa.Length > 0 ? pa : pn);
                cambios.Add($"{nombre} {Valor(pa, nombre)} → {Valor(pn, nombre)}");
            }
            return $"{cabecera ?? cabeceraNueva}: {string.Join(", ", cambios)}";
        }

        private static readonly string[] CAMPOS = { "Algete", "kits", "montaje", "tiendas", "de camino", "hacia tiendas", "proveedor", "sin fecha" };

        private static string[] Partes(string reparto, out string cabecera)
        {
            int dosPuntos = reparto.IndexOf(": ", StringComparison.Ordinal);
            cabecera = dosPuntos < 0 ? null : reparto.Substring(0, dosPuntos);
            string resto = dosPuntos < 0 ? reparto : reparto.Substring(dosPuntos + 2);
            return resto.Split(new[] { ", " }, StringSplitOptions.None);
        }

        private static string Nombre(string parte) => CAMPOS.OrderByDescending(c => c.Length).FirstOrDefault(c => parte.StartsWith(c + " ", StringComparison.Ordinal)) ?? parte;

        private static string Valor(string parte, string nombre) =>
            parte.StartsWith(nombre + " ", StringComparison.Ordinal) ? parte.Substring(nombre.Length + 1) : (parte.Length == 0 ? "—" : parte);

        private static string Huella(string texto)
        {
            using (SHA256 sha = SHA256.Create())
            {
                byte[] bytes = sha.ComputeHash(Encoding.UTF8.GetBytes(texto ?? string.Empty));
                return string.Concat(bytes.Select(b => b.ToString("x2", CultureInfo.InvariantCulture)));
            }
        }

        /// <summary>El resumen del GET: cuántas filas, pedidos distintos, cuántas cambian la fecha y en qué sentido.</summary>
        public static SombraAdjudicacionDTO Resumir(IEnumerable<FilaSombraAdjudicacionDTO> filas, ModoAdjudicacionPorAntiguedad modo, bool tablaDisponible,
            DateTime desde, DateTime hasta)
        {
            List<FilaSombraAdjudicacionDTO> lista = (filas ?? Enumerable.Empty<FilaSombraAdjudicacionDTO>()).Where(f => f != null).ToList();
            bool Antes(FilaSombraAdjudicacionDTO f) => f.FechaNueva.HasValue && (!f.FechaAntes.HasValue || f.FechaNueva.Value.Date < f.FechaAntes.Value.Date);
            bool Despues(FilaSombraAdjudicacionDTO f) => f.FechaAntes.HasValue && (!f.FechaNueva.HasValue || f.FechaNueva.Value.Date > f.FechaAntes.Value.Date);
            return new SombraAdjudicacionDTO
            {
                Modo = modo.ToString(),
                TablaDisponible = tablaDisponible,
                Desde = desde.Date,
                Hasta = hasta.Date,
                Filas = lista.Count,
                PedidosDistintos = lista.Select(f => $"{f.Empresa?.Trim()}|{f.Pedido}").Distinct().Count(),
                CambianFecha = lista.Count(f => f.CambiaFecha),
                Adelantan = lista.Count(Antes),
                Retrasan = lista.Count(Despues),
                Detalle = lista
            };
        }
    }
}
