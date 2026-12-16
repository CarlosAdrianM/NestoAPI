using System;
using System.Collections.Generic;
using System.Data.Entity;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using NestoAPI.Infraestructure.Rectificativas;
using NestoAPI.Models;
using NestoAPI.Models.Rectificativas;

namespace NestoAPI.Infraestructure.Agencias
{
    /// <summary>Una factura de lo que salió en un envío, con sus líneas en el formato de GET …/CopiarFactura/Lineas.</summary>
    public class FacturaParaAbonarEnvioDTO : LineasFacturaParaCopiarDTO
    {
        public DateTime? FechaFactura { get; set; }
        public string Cliente { get; set; }
        public string Contacto { get; set; }
    }

    /// <summary>GET api/EnviosAgencias/{id}/LineasParaAbonar.</summary>
    public class LineasParaAbonarEnvioDTO
    {
        public int Envio { get; set; }
        public string Empresa { get; set; }
        public int? Pedido { get; set; }
        public string Cliente { get; set; }
        public string Contacto { get; set; }
        /// <summary>El destinatario del envío.</summary>
        public string Nombre { get; set; }
        /// <summary><see cref="DecisionesReenvio"/>.</summary>
        public string Decision { get; set; }
        public bool HaVuelto { get; set; }
        public DateTime? FechaHaVuelto { get; set; }
        public bool AbonoHecho { get; set; }
        public List<string> FacturasAbono { get; set; } = new List<string>();
        /// <summary><see cref="CriteriosLineasEnvio"/>: «Pickings» (las líneas de los pickings que lleva el envío) o «Pedido» (sin dato de pickings: todo el pedido).</summary>
        public string Criterio { get; set; }
        /// <summary>Los pickings que lleva el envío (vacía sin dato).</summary>
        public List<int> Pickings { get; set; } = new List<int>();
        /// <summary>Las facturas de lo que salió en el envío, cada una con sus líneas (solo las del envío).</summary>
        public List<FacturaParaAbonarEnvioDTO> Facturas { get; set; } = new List<FacturaParaAbonarEnvioDTO>();
        /// <summary>Albaranes de lo que salió en el envío que aún no están facturados (no se pueden abonar todavía).</summary>
        public List<int> AlbaranesSinFacturar { get; set; } = new List<int>();
        /// <summary>Los demás envíos que han salido del mismo pedido (con el criterio «Pedido», sus líneas pueden ser de otra caja).</summary>
        public List<int> OtrosEnviosDelPedido { get; set; } = new List<int>();
        /// <summary>Queda algo por abonar.</summary>
        public bool Abonable { get; set; }
        public List<string> Avisos { get; set; } = new List<string>();
        public string Mensaje { get; set; }
    }

    public static class CriteriosLineasEnvio
    {
        public const string PICKINGS = "Pickings";
        public const string PEDIDO = "Pedido";
    }

    /// <summary>Una línea que se abona: la de la factura y las unidades que han vuelto.</summary>
    public class LineaAbonarEnvioDTO
    {
        /// <summary>La factura de la línea: obligatoria solo si lo que salió en el envío está en varias facturas.</summary>
        public string Factura { get; set; }
        /// <summary>El pedido de la línea: solo si la factura agrupa varios pedidos y el Nº Orden está en más de uno.</summary>
        public int? Pedido { get; set; }
        /// <summary>Nº Orden de la línea facturada (el NumeroOrden de GET …/LineasParaAbonar).</summary>
        public int NumeroOrden { get; set; }
        /// <summary>Unidades que han vuelto (en positivo, de 1 a QuedanPorAbonar).</summary>
        public short Cantidad { get; set; }
        /// <summary>Vuelve estropeado: solo queda escrito en el abono para regularizar el stock a mano (NestoAPI#863 corte 1).</summary>
        public bool NoVendible { get; set; }
    }

    /// <summary>POST api/EnviosAgencias/{id}/Abono.</summary>
    public class AbonarEnvioDTO
    {
        public List<LineaAbonarEnvioDTO> Lineas { get; set; } = new List<LineaAbonarEnvioDTO>();
        /// <summary>Por defecto true: dice lo que se abonaría sin escribir nada. Con false, hace la rectificativa.</summary>
        public bool Ensayo { get; set; } = true;
        /// <summary>Queda en el comentario del abono y en la historia del envío.</summary>
        public string Motivo { get; set; }
        /// <summary>Abonar aunque no conste que la caja ha vuelto (solo Almacén y Dirección; deja rastro). También ?forzar=true.</summary>
        public bool Forzar { get; set; }
    }

    /// <summary>Una línea de lo que se abona (o se abonaría), en positivo.</summary>
    public class LineaAbonoEnvioDTO
    {
        public string Factura { get; set; }
        public int Pedido { get; set; }
        public int NumeroOrden { get; set; }
        public string Producto { get; set; }
        public string Texto { get; set; }
        /// <summary>Unidades que se abonan.</summary>
        public decimal Cantidad { get; set; }
        public decimal Precio { get; set; }
        public decimal BaseImponible { get; set; }
        public decimal ImporteIVA { get; set; }
        public decimal ImporteRE { get; set; }
        public decimal Total { get; set; }
        public bool NoVendible { get; set; }
    }

    /// <summary>Una rectificativa del abono (una por factura abonada).</summary>
    public class AbonoFacturaEnvioDTO
    {
        public string FacturaOriginal { get; set; }
        public bool Exitoso { get; set; }
        public int? PedidoAbono { get; set; }
        public string FacturaAbono { get; set; }
        public decimal Unidades { get; set; }
        public decimal BaseImponible { get; set; }
        public string Mensaje { get; set; }
    }

    /// <summary>La respuesta de POST api/EnviosAgencias/{id}/Abono (importes en positivo: lo que se abona).</summary>
    public class AbonoEnvioResultadoDTO
    {
        public int Envio { get; set; }
        public bool Ensayo { get; set; }
        /// <summary>Estaba «SinDecidir»: se ha apuntado (o, en ensayo, se apuntaría) «Abonar».</summary>
        public bool DecisionApuntada { get; set; }
        /// <summary>Se abona sin que conste que la caja ha vuelto (forzar).</summary>
        public bool Forzado { get; set; }
        public List<LineaAbonoEnvioDTO> Lineas { get; set; } = new List<LineaAbonoEnvioDTO>();
        public decimal Unidades { get; set; }
        public decimal BaseImponible { get; set; }
        public decimal ImporteIVA { get; set; }
        public decimal ImporteRE { get; set; }
        public decimal Total { get; set; }
        /// <summary>Tras este abono queda algo de lo que salió en el envío sin abonar.</summary>
        public bool Parcial { get; set; }
        /// <summary>Las rectificativas hechas (vacía en ensayo).</summary>
        public List<AbonoFacturaEnvioDTO> Abonos { get; set; } = new List<AbonoFacturaEnvioDTO>();
        /// <summary>Cómo queda el abono del envío (null en ensayo).</summary>
        public EstadoAbonoEnvioDTO Estado { get; set; }
        public List<string> Avisos { get; set; } = new List<string>();
        public string Mensaje { get; set; }
        /// <summary>Sugerencia 1701 (corte 2, aditivo): ver <see cref="EstadoAbonoEnvioDTO.CierreRepartoPropio"/>. Null en ensayo o si no aplica.</summary>
        public RepartoPropio.ResultadoCierreAutomaticoRepartoDTO CierreRepartoPropio { get; set; }
    }

    /// <summary>Una línea del pedido del envío, lo justo para saber qué salió en él y dónde está facturado.</summary>
    public class LineaPedidoEnvio
    {
        public string Empresa { get; set; }
        public int Pedido { get; set; }
        public int NumeroOrden { get; set; }
        public short Estado { get; set; }
        public int? Picking { get; set; }
        public int? Albaran { get; set; }
        public string Factura { get; set; }
        public DateTime? FechaFactura { get; set; }
        public string Cliente { get; set; }
        public string Contacto { get; set; }
    }

    /// <summary>Qué salió en un envío: sus líneas, con qué criterio y dónde están facturadas.</summary>
    public class SeleccionLineasEnvio
    {
        public string Criterio { get; set; }
        public List<LineaPedidoEnvio> Lineas { get; set; } = new List<LineaPedidoEnvio>();
        /// <summary>(Empresa, Factura) distintas, en orden.</summary>
        public List<LineaPedidoEnvio> Facturas { get; set; } = new List<LineaPedidoEnvio>();
        public List<int> AlbaranesSinFacturar { get; set; } = new List<int>();
        public List<string> Avisos { get; set; } = new List<string>();
    }

    /// <summary>
    /// Circuito de devoluciones, punto 2 (Carlos 02/12/26): LA REGLA (pura) de qué salió en un envío y qué se puede abonar de él.
    /// <list type="bullet">
    /// <item>Con los pickings del envío (EnviosAgenciaPickings, incidencia 1328): las líneas del pedido de esos pickings
    /// (<see cref="CriteriosLineasEnvio.PICKINGS"/>). Es lo exacto: un pedido servido en dos envíos no mezcla las cajas.</item>
    /// <item>Sin dato (envíos de antes del 18/11/26, o pickings que ya no casan con ninguna línea): todo lo que salió del pedido
    /// (<see cref="CriteriosLineasEnvio.PEDIDO"/>), con aviso si el pedido tiene más envíos.</item>
    /// <item>«Salió» = la línea está en albarán o facturada (Estado ≥ 2). Lo facturado se abona; lo que está en albarán sin facturar no
    /// tiene factura que abonar y se dice (AlbaranesSinFacturar).</item>
    /// </list>
    /// </summary>
    public static class ReglasLineasEnvio
    {
        private static readonly CultureInfo ES = CultureInfo.GetCultureInfo("es-ES");

        public static SeleccionLineasEnvio Seleccionar(IEnumerable<LineaPedidoEnvio> lineasPedido, IEnumerable<int> pickingsEnvio)
        {
            List<LineaPedidoEnvio> salieron = (lineasPedido ?? Enumerable.Empty<LineaPedidoEnvio>())
                .Where(l => l != null && (l.Estado >= Constantes.EstadosLineaVenta.ALBARAN || !string.IsNullOrWhiteSpace(l.Factura)))
                .OrderBy(l => l.Pedido).ThenBy(l => l.NumeroOrden).ToList();
            List<int> pickings = (pickingsEnvio ?? Enumerable.Empty<int>()).Where(p => p != ReglasPickingsEnvio.SIN_MERCANCIA).Distinct().ToList();
            var seleccion = new SeleccionLineasEnvio { Criterio = CriteriosLineasEnvio.PEDIDO, Lineas = salieron };
            if (pickings.Count > 0)
            {
                List<LineaPedidoEnvio> delEnvio = salieron.Where(l => l.Picking.HasValue && pickings.Contains(l.Picking.Value)).ToList();
                if (delEnvio.Count > 0)
                {
                    seleccion.Criterio = CriteriosLineasEnvio.PICKINGS;
                    seleccion.Lineas = delEnvio;
                }
                else if (salieron.Count > 0)
                {
                    seleccion.Avisos.Add($"Los pickings del envío ({string.Join(", ", pickings.OrderBy(p => p))}) no casan con ninguna línea servida " +
                        "del pedido: se enseña todo lo que salió del pedido. Compruebe que es lo de esta caja.");
                }
            }
            seleccion.Facturas = seleccion.Lineas.Where(l => !string.IsNullOrWhiteSpace(l.Factura))
                .GroupBy(l => new { Empresa = l.Empresa?.Trim(), Factura = l.Factura.Trim() })
                .Select(g => g.First()).ToList();
            seleccion.AlbaranesSinFacturar = seleccion.Lineas.Where(l => string.IsNullOrWhiteSpace(l.Factura) && l.Albaran.HasValue)
                .Select(l => l.Albaran.Value).Distinct().OrderBy(a => a).ToList();
            return seleccion;
        }

        /// <summary>¿Es esta línea de la factura una de las que salieron en el envío?</summary>
        public static bool EsDelEnvio(SeleccionLineasEnvio seleccion, string factura, LineaFacturaParaCopiarDTO linea)
            => seleccion != null && linea != null && seleccion.Lineas.Any(l => l.Pedido == linea.Pedido && l.NumeroOrden == linea.NumeroOrden
                && string.Equals(l.Factura?.Trim(), factura?.Trim(), StringComparison.OrdinalIgnoreCase));

        public static string MensajeSinPedido(int envio)
            => $"El envío {envio} no tiene pedido: no hay factura que abonar desde aquí. Abónelo con Copiar factura.";

        public static string MensajeNadaSalio(int envio, int pedido)
            => $"Del pedido {pedido} no consta nada servido (en albarán o facturado) para el envío {envio}: no hay nada que abonar.";

        public static string MensajeSinFacturar(int envio, IEnumerable<int> albaranes)
            => $"Lo que salió en el envío {envio} aún no está facturado (albarán {string.Join(", ", albaranes)}): no hay factura que abonar todavía. " +
               "Si no se debe facturar, avise a Administración; si se factura, abónelo después desde aquí.";

        public static string MensajeLineas(SeleccionLineasEnvio seleccion, int lineas)
        {
            string facturas = string.Join(", ", seleccion.Facturas.Select(f => f.Factura.Trim()));
            return $"{lineas} {(lineas == 1 ? "línea" : "líneas")} de {(seleccion.Facturas.Count == 1 ? "la factura" : "las facturas")} {facturas} " +
                (seleccion.Criterio == CriteriosLineasEnvio.PICKINGS ? "salieron en este envío." : "(todo lo servido del pedido: el envío no sabe qué picking llevaba).");
        }

        public static string AvisoOtrosEnvios(int pedido, IEnumerable<int> otros)
            => $"El pedido {pedido} tiene otros envíos ({string.Join(", ", otros)}): compruebe que las líneas son las de esta caja.";

        public static string AvisoSinFacturarParcial(IEnumerable<int> albaranes)
            => $"Hay líneas del envío aún sin facturar (albarán {string.Join(", ", albaranes)}): esas no se pueden abonar todavía.";

        /// <summary>Lo que se abona de una línea, en positivo: la parte proporcional de la base, el IVA y el recargo facturados.</summary>
        public static LineaAbonoEnvioDTO Importes(string factura, LineaFacturaParaCopiarDTO l, decimal cantidad, bool noVendible)
        {
            decimal facturadas = Math.Abs(l.Cantidad);
            decimal proporcion = facturadas == 0 ? 0 : cantidad / facturadas;
            decimal baseImponible = Redondear(Math.Abs(l.BaseImponible) * proporcion);
            decimal iva = Redondear(Math.Abs(l.ImporteIVA) * proporcion);
            decimal re = Redondear(Math.Abs(l.ImporteRE) * proporcion);
            return new LineaAbonoEnvioDTO
            {
                Factura = factura,
                Pedido = l.Pedido,
                NumeroOrden = l.NumeroOrden,
                Producto = l.Producto,
                Texto = l.Texto,
                Cantidad = cantidad,
                Precio = l.Precio,
                BaseImponible = baseImponible,
                ImporteIVA = iva,
                ImporteRE = re,
                Total = baseImponible + iva + re,
                NoVendible = noVendible
            };
        }

        private static decimal Redondear(decimal importe) => Math.Round(importe, 2, MidpointRounding.AwayFromZero);

        /// <summary>Una línea pedida, ya localizada en su factura.</summary>
        public class LineaElegidaEnvio
        {
            public FacturaParaAbonarEnvioDTO Factura { get; set; }
            public LineaFacturaParaCopiarDTO Linea { get; set; }
            public short Cantidad { get; set; }
            public bool NoVendible { get; set; }
        }

        /// <summary>
        /// Las líneas pedidas, localizadas en las facturas del envío (<paramref name="disponibles"/>), o todos los errores juntos y de
        /// usted: ninguna línea, factura que no es del envío, línea que no salió en él, ambigua (en varias facturas o pedidos), repetida,
        /// cantidad 0 o más de lo que queda por abonar.
        /// </summary>
        public static (List<LineaElegidaEnvio> Elegidas, List<string> Errores) Elegir(LineasParaAbonarEnvioDTO disponibles, IEnumerable<LineaAbonarEnvioDTO> pedidas)
        {
            var elegidas = new List<LineaElegidaEnvio>();
            var errores = new List<string>();
            List<LineaAbonarEnvioDTO> lista = (pedidas ?? Enumerable.Empty<LineaAbonarEnvioDTO>()).Where(p => p != null).ToList();
            if (lista.Count == 0)
            {
                errores.Add("Indique qué líneas se abonan (lo que ha vuelto en la caja) y cuántas unidades de cada una.");
                return (elegidas, errores);
            }
            List<FacturaParaAbonarEnvioDTO> facturas = disponibles?.Facturas ?? new List<FacturaParaAbonarEnvioDTO>();
            foreach (LineaAbonarEnvioDTO pedida in lista)
            {
                string factura = pedida.Factura?.Trim();
                if (!string.IsNullOrEmpty(factura) && !facturas.Any(f => string.Equals(f.Factura?.Trim(), factura, StringComparison.OrdinalIgnoreCase)))
                {
                    errores.Add($"La factura {factura} no es de lo que salió en este envío.");
                    continue;
                }
                var candidatas = facturas
                    .Where(f => string.IsNullOrEmpty(factura) || string.Equals(f.Factura?.Trim(), factura, StringComparison.OrdinalIgnoreCase))
                    .SelectMany(f => f.Lineas.Where(l => l.NumeroOrden == pedida.NumeroOrden && (!pedida.Pedido.HasValue || l.Pedido == pedida.Pedido.Value))
                        .Select(l => new { Factura = f, Linea = l }))
                    .ToList();
                if (candidatas.Count == 0)
                {
                    errores.Add($"La línea {pedida.NumeroOrden}{(pedida.Pedido.HasValue ? $" del pedido {pedida.Pedido}" : string.Empty)} no salió en este envío" +
                        (string.IsNullOrEmpty(factura) ? "." : $" (factura {factura})."));
                    continue;
                }
                if (candidatas.Count > 1)
                {
                    errores.Add($"La línea {pedida.NumeroOrden} está en {string.Join(", ", candidatas.Select(c => $"{c.Factura.Factura?.Trim()} (pedido {c.Linea.Pedido})").Distinct())}: " +
                        "indique la factura (y el pedido si hace falta).");
                    continue;
                }
                var elegida = candidatas[0];
                string nombre = string.IsNullOrWhiteSpace(elegida.Linea.Producto) ? elegida.Linea.Texto : elegida.Linea.Producto;
                if (elegidas.Any(e => ReferenceEquals(e.Linea, elegida.Linea)))
                {
                    errores.Add($"La línea {pedida.NumeroOrden} ({nombre}) está repetida en la petición.");
                    continue;
                }
                if (pedida.Cantidad <= 0)
                {
                    errores.Add($"La cantidad de la línea {pedida.NumeroOrden} ({nombre}) tiene que ser mayor que cero.");
                    continue;
                }
                if (pedida.Cantidad > elegida.Linea.QuedanPorAbonar)
                {
                    errores.Add($"De la línea {pedida.NumeroOrden} ({nombre}) quedan {Unidades(elegida.Linea.QuedanPorAbonar)} por abonar: no se pueden abonar {Unidades(pedida.Cantidad)}.");
                    continue;
                }
                elegidas.Add(new LineaElegidaEnvio { Factura = elegida.Factura, Linea = elegida.Linea, Cantidad = pedida.Cantidad, NoVendible = pedida.NoVendible });
            }
            return (errores.Any() ? new List<LineaElegidaEnvio>() : elegidas, errores);
        }

        /// <summary>
        /// Tras abonar <paramref name="elegidas"/>, ¿queda algo de lo que salió en el envío sin abonar? Solo cuentan los productos: los
        /// portes y demás cuentas contables no hacen parcial un abono.
        /// </summary>
        public static bool QuedaParcial(LineasParaAbonarEnvioDTO disponibles, IEnumerable<LineaElegidaEnvio> elegidas)
        {
            var ahora = (elegidas ?? Enumerable.Empty<LineaElegidaEnvio>()).ToList();
            return (disponibles?.Facturas ?? new List<FacturaParaAbonarEnvioDTO>())
                .SelectMany(f => f.Lineas)
                .Where(l => !l.EsCuentaContable)
                .Any(l => l.QuedanPorAbonar - ahora.Where(e => ReferenceEquals(e.Linea, l)).Sum(e => (decimal)e.Cantidad) > 0);
        }

        /// <summary>El comentario del abono (Copiar factura le añade su «[Rectificativa parcial de factura …]»).</summary>
        public static string Comentario(int envio, string motivo)
            => $"[Abono del envío {envio} devuelto por la agencia]" + (string.IsNullOrWhiteSpace(motivo) ? string.Empty : " " + motivo.Trim());

        public static string MensajeHecho(int envio, List<AbonoFacturaEnvioDTO> abonos, bool parcial)
        {
            List<AbonoFacturaEnvioDTO> hechos = abonos.Where(a => a.Exitoso).ToList();
            string cuales = string.Join("; ", hechos.Select(a => string.IsNullOrWhiteSpace(a.FacturaAbono)
                ? $"pedido de abono {a.PedidoAbono} (sin facturar) de la {a.FacturaOriginal}"
                : $"rectificativa {a.FacturaAbono} (pedido {a.PedidoAbono}) de la {a.FacturaOriginal}"));
            decimal unidades = hechos.Sum(a => a.Unidades);
            return $"Envío {envio} abonado: {cuales}, {Unidades(unidades)} ({hechos.Sum(a => a.BaseImponible).ToString("N2", ES)} € de base)." +
                (parcial ? " Queda parte de lo que salió sin abonar." : string.Empty);
        }

        public static string MensajeEnsayo(int envio, AbonoEnvioResultadoDTO r)
            => $"Ensayo: del envío {envio} se abonarían {Unidades(r.Unidades)}: {r.BaseImponible.ToString("N2", ES)} € de base, " +
               $"{(r.ImporteIVA + r.ImporteRE).ToString("N2", ES)} € de impuestos, {r.Total.ToString("N2", ES)} € en total. No se ha escrito nada.";

        public static string HistoriaForzado(string usuario)
            => $"Abono forzado sin que conste que la caja ha vuelto{(string.IsNullOrWhiteSpace(usuario) ? string.Empty : $" ({usuario.Trim()})")}.";

        public static string MensajeCajaNoHaVuelto(int envio)
            => $"La caja del envío {envio} no consta como vuelta: léala al llegar (Ariadna «Ha vuelto un paquete» o «Ya está aquí» en Agencias › Devueltos) " +
               "y abone después. Almacén o Dirección pueden abonarlo sin ella (forzar).";

        private static string Unidades(decimal unidades)
            => unidades == 1 ? "1 unidad" : $"{unidades.ToString("0.##", ES)} unidades";
    }

    /// <summary>Lo que lee y escribe el abono de un envío (sustituible en los tests).</summary>
    public interface IDatosAbonoEnvioDevuelto
    {
        IRepositorioAbonosEnvio Abonos { get; }
        IRepositorioReenviosEnvio Reenvios { get; }
        IRepositorioEnviosHaVuelto HaVuelto { get; }
        Task<EnviosAgencia> LeerEnvioAsync(int numero);
        /// <summary>Los pickings que lleva el envío (vacía sin dato o sin la tabla).</summary>
        Task<List<int>> PickingsDelEnvioAsync(int envio);
        /// <summary>Las líneas del pedido en esas empresas (la del envío, la 1 y la espejo: el pedido puede estar traspasado).</summary>
        Task<List<LineaPedidoEnvio>> LineasDelPedidoAsync(IEnumerable<string> empresas, int pedido);
        /// <summary>Los demás envíos del pedido que han salido (tramitado o más).</summary>
        Task<List<int>> OtrosEnviosDelPedidoAsync(int pedido, int envio);
        /// <summary>Una línea en EnviosHistoria.</summary>
        Task AnotarHistoriaAsync(int envio, string campo, string valorAnterior, string observaciones, string usuario);
    }

    public class DatosAbonoEnvioDevueltoEF : IDatosAbonoEnvioDevuelto
    {
        private readonly NVEntities db;

        public DatosAbonoEnvioDevueltoEF(NVEntities db)
        {
            this.db = db ?? throw new ArgumentNullException(nameof(db));
            Abonos = new RepositorioAbonosEnvio(db);
            Reenvios = new RepositorioReenviosEnvio(db);
            HaVuelto = new RepositorioEnviosHaVuelto(db);
        }

        public IRepositorioAbonosEnvio Abonos { get; }
        public IRepositorioReenviosEnvio Reenvios { get; }
        public IRepositorioEnviosHaVuelto HaVuelto { get; }

        public async Task<EnviosAgencia> LeerEnvioAsync(int numero)
            => (await db.EnviosAgencias.AsNoTracking().Where(e => e.Numero == numero).ToListAsync().ConfigureAwait(false)).FirstOrDefault();

        public async Task<List<int>> PickingsDelEnvioAsync(int envio)
        {
            Dictionary<int, List<int>> pickings = await new RepositorioPickingsEnvio(db).LeerAsync(new[] { envio }).ConfigureAwait(false);
            return pickings.TryGetValue(envio, out List<int> suyos) ? suyos : new List<int>();
        }

        public async Task<List<LineaPedidoEnvio>> LineasDelPedidoAsync(IEnumerable<string> empresas, int pedido)
        {
            List<string> lista = (empresas ?? Enumerable.Empty<string>()).Where(e => !string.IsNullOrWhiteSpace(e)).Select(e => e.Trim()).Distinct().ToList();
            // Por la clave (Empresa, Número): pocas filas.
            var filas = await db.LinPedidoVtas.AsNoTracking()
                .Where(l => lista.Contains(l.Empresa) && l.Número == pedido)
                .Select(l => new { l.Empresa, l.Número, l.Nº_Orden, l.Estado, l.Picking, l.Nº_Albarán, l.Nº_Factura, l.Fecha_Factura, l.Nº_Cliente, l.Contacto })
                .ToListAsync().ConfigureAwait(false);
            return filas.Select(f => new LineaPedidoEnvio
            {
                Empresa = f.Empresa?.Trim(),
                Pedido = f.Número,
                NumeroOrden = f.Nº_Orden,
                Estado = f.Estado,
                Picking = f.Picking,
                Albaran = f.Nº_Albarán,
                Factura = string.IsNullOrWhiteSpace(f.Nº_Factura) ? null : f.Nº_Factura.Trim(),
                FechaFactura = f.Fecha_Factura,
                Cliente = f.Nº_Cliente?.Trim(),
                Contacto = f.Contacto?.Trim()
            }).ToList();
        }

        public Task<List<int>> OtrosEnviosDelPedidoAsync(int pedido, int envio)
            => db.EnviosAgencias.AsNoTracking()
                .Where(e => e.Pedido == pedido && e.Numero != envio && e.Estado >= Constantes.Agencias.ESTADO_TRAMITADO)
                .Select(e => e.Numero).OrderBy(n => n).ToListAsync();

        public Task AnotarHistoriaAsync(int envio, string campo, string valorAnterior, string observaciones, string usuario)
            => HistoriaEnvios.AnotarAsync(db, envio, campo, valorAnterior, observaciones, usuario);
    }

    /// <summary>Una línea suelta en EnviosHistoria, por SQL (los apuntes del circuito de devoluciones que no van con otra escritura).</summary>
    internal static class HistoriaEnvios
    {
        internal static Task AnotarAsync(NVEntities db, int envio, string campo, string valorAnterior, string observaciones, string usuario)
            => db.Database.ExecuteSqlCommandAsync(
                "INSERT INTO dbo.EnviosHistoria (NumeroEnvio, Campo, ValorAnterior, Observaciones, Usuario, FechaModificacion) VALUES (@p0, @p1, @p2, @p3, @p4, GETDATE())",
                envio, ReglasAbonoEnvio.Recortar(campo, 50) ?? string.Empty, ReglasAbonoEnvio.Recortar(valorAnterior, 50) ?? string.Empty,
                observaciones ?? string.Empty, ReglasAbonoEnvio.Recortar(string.IsNullOrWhiteSpace(usuario) ? "NestoAPI" : usuario, 50));
    }

    public interface IServicioAbonoEnvioDevuelto
    {
        Task<ResultadoCircuito<LineasParaAbonarEnvioDTO>> LineasParaAbonarAsync(int envio);
        /// <param name="puedeForzar">Quien lo pide es de Almacén o Dirección (<see cref="PermisosDevueltos.PuedeForzarAbono"/>).</param>
        Task<ResultadoCircuito<AbonoEnvioResultadoDTO>> AbonarAsync(int envio, AbonarEnvioDTO peticion, string usuario, bool puedeForzar);
    }

    /// <summary>
    /// Circuito de devoluciones, punto 2 (Carlos 02/12/26): al llegar la caja de un envío «para abonar», Almacén ESCANEA en Nesto las
    /// referencias que vienen y se hace la rectificativa SOLO de lo que ha vuelto. Las líneas salen de la(s) factura(s) de lo que salió en
    /// ESE envío (<see cref="ReglasLineasEnvio"/>), con el mismo formato y núcleo que GET …/CopiarFactura/Lineas (lo ya abonado, lo que
    /// queda, los códigos de barras). La rectificativa la hace el MISMO <see cref="IGestorCopiaPedidos.CopiarFactura"/> que POST
    /// api/PedidosVenta/CopiarFactura (con Lineas, invirtiendo cantidades, con albarán y factura): una por factura. Al terminar, el abono
    /// queda apuntado en el envío (<see cref="RepositorioAbonosEnvio"/>, punto 1). Ninguna transacción propia: cada rectificativa es la de
    /// Copiar factura y el apunte va después.
    /// </summary>
    /// <remarks>
    /// STOCK (límite conocido, sin cambiar): la línea de abono vuelve al almacén de la línea original sin ubicación, y «No vendible» solo
    /// queda escrito en el comentario del abono (NestoAPI#863 corte 1) para regularizarlo a mano.
    /// </remarks>
    public class ServicioAbonoEnvioDevuelto : IServicioAbonoEnvioDevuelto
    {
        private readonly IDatosAbonoEnvioDevuelto datos;
        private readonly Func<IGestorCopiaPedidos> gestor;
        private readonly Func<int, string, Task<ResultadoReenvio>> apuntarAbonar;
        private readonly Func<string, IEnumerable<Models.PreparacionAlmacen.IConCodigosBarras>, Task> completarCodigos;

        public ServicioAbonoEnvioDevuelto(IDatosAbonoEnvioDevuelto datos, Func<IGestorCopiaPedidos> gestor,
            Func<int, string, Task<ResultadoReenvio>> apuntarAbonar,
            Func<string, IEnumerable<Models.PreparacionAlmacen.IConCodigosBarras>, Task> completarCodigos = null)
        {
            this.datos = datos ?? throw new ArgumentNullException(nameof(datos));
            this.gestor = gestor ?? throw new ArgumentNullException(nameof(gestor));
            this.apuntarAbonar = apuntarAbonar;
            this.completarCodigos = completarCodigos;
        }

        public async Task<ResultadoCircuito<LineasParaAbonarEnvioDTO>> LineasParaAbonarAsync(int id)
        {
            EnviosAgencia envio = await datos.LeerEnvioAsync(id).ConfigureAwait(false);
            if (envio == null)
            {
                return ResultadoCircuito<LineasParaAbonarEnvioDTO>.NoEncontrado(id);
            }
            return ResultadoCircuito<LineasParaAbonarEnvioDTO>.Correcto(await Leer(envio, true).ConfigureAwait(false));
        }

        /// <summary>Lo de GET …/LineasParaAbonar (sin los códigos de barras si <paramref name="conCodigos"/> es false).</summary>
        private async Task<LineasParaAbonarEnvioDTO> Leer(EnviosAgencia envio, bool conCodigos)
        {
            var dto = new LineasParaAbonarEnvioDTO
            {
                Envio = envio.Numero,
                Empresa = envio.Empresa?.Trim(),
                Pedido = envio.Pedido,
                Cliente = envio.Cliente?.Trim(),
                Contacto = envio.Contacto?.Trim(),
                Nombre = envio.Nombre?.Trim(),
                Decision = DecisionesReenvio.SIN_DECIDIR
            };
            RegistroReenvioEnvio decision = datos.Reenvios.TablaDisponible() ? await datos.Reenvios.LeerAsync(envio.Numero).ConfigureAwait(false) : null;
            if (!string.IsNullOrWhiteSpace(decision?.Decision))
            {
                dto.Decision = decision.Decision.Trim();
            }
            RegistroHaVuelto vuelta = datos.HaVuelto.TablaDisponible() ? await datos.HaVuelto.LeerAsync(envio.Numero).ConfigureAwait(false) : null;
            dto.HaVuelto = vuelta != null;
            dto.FechaHaVuelto = vuelta?.Fecha;
            if (datos.Abonos.TablaDisponible())
            {
                ResumenAbonoEnvio resumen = ReglasAbonoEnvio.Resumir(await datos.Abonos.LeerAsync(envio.Numero).ConfigureAwait(false));
                dto.AbonoHecho = resumen.AbonoHecho;
                dto.FacturasAbono = resumen.Facturas;
            }

            if (!envio.Pedido.HasValue)
            {
                dto.Criterio = CriteriosLineasEnvio.PEDIDO;
                dto.Mensaje = ReglasLineasEnvio.MensajeSinPedido(envio.Numero);
                return dto;
            }
            int pedido = envio.Pedido.Value;
            dto.Pickings = (await datos.PickingsDelEnvioAsync(envio.Numero).ConfigureAwait(false) ?? new List<int>())
                .Where(p => p != ReglasPickingsEnvio.SIN_MERCANCIA).Distinct().OrderBy(p => p).ToList();
            var empresas = new[] { envio.Empresa, Constantes.Empresas.EMPRESA_POR_DEFECTO, Constantes.Empresas.EMPRESA_ESPEJO_POR_DEFECTO };
            List<LineaPedidoEnvio> lineasPedido = await datos.LineasDelPedidoAsync(empresas, pedido).ConfigureAwait(false);
            SeleccionLineasEnvio seleccion = ReglasLineasEnvio.Seleccionar(lineasPedido, dto.Pickings);
            dto.Criterio = seleccion.Criterio;
            dto.Avisos.AddRange(seleccion.Avisos);
            dto.AlbaranesSinFacturar = seleccion.AlbaranesSinFacturar;
            if (seleccion.Criterio == CriteriosLineasEnvio.PEDIDO)
            {
                dto.OtrosEnviosDelPedido = await datos.OtrosEnviosDelPedidoAsync(pedido, envio.Numero).ConfigureAwait(false) ?? new List<int>();
                if (dto.OtrosEnviosDelPedido.Count > 0)
                {
                    dto.Avisos.Add(ReglasLineasEnvio.AvisoOtrosEnvios(pedido, dto.OtrosEnviosDelPedido));
                }
            }
            if (seleccion.Lineas.Count == 0)
            {
                dto.Mensaje = ReglasLineasEnvio.MensajeNadaSalio(envio.Numero, pedido);
                return dto;
            }
            if (seleccion.Facturas.Count == 0)
            {
                dto.Mensaje = ReglasLineasEnvio.MensajeSinFacturar(envio.Numero, seleccion.AlbaranesSinFacturar);
                return dto;
            }
            if (seleccion.AlbaranesSinFacturar.Count > 0)
            {
                dto.Avisos.Add(ReglasLineasEnvio.AvisoSinFacturarParcial(seleccion.AlbaranesSinFacturar));
            }

            IGestorCopiaPedidos copia = gestor();
            foreach (LineaPedidoEnvio f in seleccion.Facturas)
            {
                LineasFacturaParaCopiarDTO lineas = await copia.LineasParaCopiar(f.Empresa, f.Factura).ConfigureAwait(false);
                if (lineas == null)
                {
                    dto.Avisos.Add($"No se ha encontrado la factura {f.Factura}.");
                    continue;
                }
                var factura = new FacturaParaAbonarEnvioDTO
                {
                    Empresa = lineas.Empresa,
                    Factura = lineas.Factura,
                    FechaFactura = f.FechaFactura,
                    Cliente = f.Cliente,
                    Contacto = f.Contacto,
                    Lineas = (lineas.Lineas ?? new List<LineaFacturaParaCopiarDTO>()).Where(l => ReglasLineasEnvio.EsDelEnvio(seleccion, f.Factura, l)).ToList()
                };
                factura.Albaranes = factura.Lineas.Where(l => l.Albaran.HasValue).Select(l => l.Albaran.Value).Distinct().OrderBy(a => a).ToList();
                if (conCodigos)
                {
                    await ReglaSeleccionCopiaFactura.CompletarCodigosAsync(completarCodigos, factura.Empresa, factura).ConfigureAwait(false);
                }
                dto.Facturas.Add(factura);
            }
            int total = dto.Facturas.Sum(x => x.Lineas.Count);
            dto.Abonable = dto.Facturas.SelectMany(x => x.Lineas).Any(l => l.QuedanPorAbonar > 0);
            dto.Mensaje = ReglasLineasEnvio.MensajeLineas(seleccion, total) + (dto.Abonable ? string.Empty : " Ya está todo abonado.");
            return dto;
        }

        public async Task<ResultadoCircuito<AbonoEnvioResultadoDTO>> AbonarAsync(int id, AbonarEnvioDTO peticion, string usuario, bool puedeForzar)
        {
            peticion = peticion ?? new AbonarEnvioDTO();
            if (!peticion.Ensayo && (!datos.Abonos.TablaDisponible() || !datos.Reenvios.TablaDisponible()))
            {
                return ResultadoCircuito<AbonoEnvioResultadoDTO>.SinScript();
            }
            EnviosAgencia envio = await datos.LeerEnvioAsync(id).ConfigureAwait(false);
            if (envio == null)
            {
                return ResultadoCircuito<AbonoEnvioResultadoDTO>.NoEncontrado(id);
            }

            // La decisión: Abonar sigue; SinDecidir se apunta como Abonar en el mismo paso; Reenviar o entregado, 409.
            RegistroReenvioEnvio decision = datos.Reenvios.TablaDisponible() ? await datos.Reenvios.LeerAsync(id).ConfigureAwait(false) : null;
            var motivo = ReglasAbonoEnvio.MotivoNoAdmiteAbono(id, decision?.Decision);
            if (motivo.HasValue)
            {
                return Error(TipoResultadoCircuito.Conflicto, motivo.Value.Codigo, motivo.Value.Mensaje);
            }
            if (datos.Abonos.TablaDisponible())
            {
                ResumenAbonoEnvio resumen = ReglasAbonoEnvio.Resumir(await datos.Abonos.LeerAsync(id).ConfigureAwait(false));
                if (resumen.NoProcede)
                {
                    return Error(TipoResultadoCircuito.Conflicto, CodigosCircuitoDevoluciones.ABONO_HECHO, ReglasAbonoEnvio.MensajeYaResuelto(id, resumen));
                }
            }

            // La caja: tiene que haber vuelto, salvo forzar (Almacén y Dirección). Sin la tabla de #870 no se puede saber: no se exige.
            bool forzado = false;
            if (datos.HaVuelto.TablaDisponible() && await datos.HaVuelto.LeerAsync(id).ConfigureAwait(false) == null)
            {
                if (!peticion.Forzar)
                {
                    return Error(TipoResultadoCircuito.Conflicto, CodigosCircuitoDevoluciones.CAJA_NO_HA_VUELTO, ReglasLineasEnvio.MensajeCajaNoHaVuelto(id));
                }
                if (!puedeForzar)
                {
                    return Error(TipoResultadoCircuito.Prohibido, CodigosCircuitoDevoluciones.FORZAR_SIN_PERMISO, PermisosDevueltos.MENSAJE_FORZAR_ABONO);
                }
                forzado = true;
            }

            LineasParaAbonarEnvioDTO disponibles = await Leer(envio, false).ConfigureAwait(false);
            if (!envio.Pedido.HasValue)
            {
                return Error(TipoResultadoCircuito.Conflicto, CodigosCircuitoDevoluciones.SIN_PEDIDO, disponibles.Mensaje);
            }
            if (disponibles.Facturas.Count == 0)
            {
                return Error(TipoResultadoCircuito.Conflicto, CodigosCircuitoDevoluciones.SIN_FACTURA, disponibles.Mensaje);
            }
            var (elegidas, errores) = ReglasLineasEnvio.Elegir(disponibles, peticion.Lineas);
            if (errores.Any())
            {
                return Error(TipoResultadoCircuito.Invalido, CodigosCircuitoDevoluciones.LINEAS_INVALIDAS, string.Join(" ", errores));
            }

            var resultado = new AbonoEnvioResultadoDTO
            {
                Envio = id,
                Ensayo = peticion.Ensayo,
                Forzado = forzado,
                DecisionApuntada = decision == null,
                Lineas = elegidas.Select(e => ReglasLineasEnvio.Importes(e.Factura.Factura, e.Linea, e.Cantidad, e.NoVendible)).ToList(),
                Parcial = ReglasLineasEnvio.QuedaParcial(disponibles, elegidas)
            };
            resultado.Unidades = resultado.Lineas.Sum(l => l.Cantidad);
            resultado.BaseImponible = resultado.Lineas.Sum(l => l.BaseImponible);
            resultado.ImporteIVA = resultado.Lineas.Sum(l => l.ImporteIVA);
            resultado.ImporteRE = resultado.Lineas.Sum(l => l.ImporteRE);
            resultado.Total = resultado.Lineas.Sum(l => l.Total);
            resultado.Avisos.AddRange(disponibles.Avisos);
            if (forzado)
            {
                resultado.Avisos.Add("La caja no consta como vuelta: se abona forzando (queda en la historia del envío).");
            }

            if (peticion.Ensayo)
            {
                if (resultado.DecisionApuntada)
                {
                    resultado.Avisos.Add("Está sin decidir: al abonar se apuntará «Abonar».");
                }
                resultado.Mensaje = ReglasLineasEnvio.MensajeEnsayo(id, resultado);
                return ResultadoCircuito<AbonoEnvioResultadoDTO>.Correcto(resultado);
            }

            if (decision == null)
            {
                if (apuntarAbonar == null)
                {
                    return Error(TipoResultadoCircuito.Invalido, CodigosCircuitoDevoluciones.NO_ADMITE_DECISION, "Apunte antes que el envío se abona.");
                }
                ResultadoReenvio apuntado = await apuntarAbonar(id, usuario).ConfigureAwait(false);
                if (apuntado.Tipo != TipoResultadoReenvio.Correcto)
                {
                    RegistroReenvioEnvio ahora = await datos.Reenvios.LeerAsync(id).ConfigureAwait(false);
                    if (ahora?.Decision?.Trim() != DecisionesReenvio.ABONAR)
                    {
                        return Error(apuntado.Tipo == TipoResultadoReenvio.Conflicto ? TipoResultadoCircuito.Conflicto : TipoResultadoCircuito.Invalido,
                            CodigosCircuitoDevoluciones.NO_ADMITE_DECISION, apuntado.Mensaje);
                    }
                    resultado.DecisionApuntada = false;
                }
            }
            if (forzado)
            {
                await AnotarSeguro(id, ReglasAbonoEnvio.CAMPO_HISTORIA, "Forzado", ReglasLineasEnvio.HistoriaForzado(usuario), usuario).ConfigureAwait(false);
            }

            IGestorCopiaPedidos copia = gestor();
            foreach (IGrouping<FacturaParaAbonarEnvioDTO, ReglasLineasEnvio.LineaElegidaEnvio> porFactura in elegidas.GroupBy(e => e.Factura))
            {
                FacturaParaAbonarEnvioDTO factura = porFactura.Key;
                var request = new CopiarFacturaRequest
                {
                    Empresa = factura.Empresa,
                    Cliente = factura.Cliente,
                    NumeroFactura = factura.Factura,
                    InvertirCantidades = true,
                    CrearAlbaranYFactura = true,
                    MantenerCondicionesOriginales = true,
                    Lineas = porFactura.Select(e => new LineaACopiarDTO { NumeroOrden = e.Linea.NumeroOrden, Pedido = e.Linea.Pedido, Cantidad = e.Cantidad }).ToList(),
                    LineasNoVendibles = porFactura.Where(e => e.NoVendible).Select(e => e.Linea.NumeroOrden).Distinct().ToList(),
                    Comentarios = ReglasLineasEnvio.Comentario(id, peticion.Motivo)
                };
                var abono = new AbonoFacturaEnvioDTO
                {
                    FacturaOriginal = factura.Factura,
                    Unidades = porFactura.Sum(e => (decimal)e.Cantidad),
                    BaseImponible = resultado.Lineas.Where(l => l.Factura == factura.Factura).Sum(l => l.BaseImponible)
                };
                CopiarFacturaResponse respuesta;
                try
                {
                    respuesta = await copia.CopiarFactura(request, usuario).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    respuesta = new CopiarFacturaResponse { Exitoso = false, Mensaje = ex.Message };
                }
                abono.Exitoso = respuesta?.Exitoso == true;
                abono.Mensaje = respuesta?.Mensaje;
                if (!abono.Exitoso)
                {
                    if (!resultado.Abonos.Any(a => a.Exitoso))
                    {
                        // Nada hecho todavía: el mismo 400 que daría Copiar factura.
                        return Error(TipoResultadoCircuito.Invalido, CodigosCircuitoDevoluciones.COPIA_FALLIDA,
                            respuesta?.Mensaje ?? $"No se ha podido abonar la factura {factura.Factura}.");
                    }
                    resultado.Abonos.Add(abono);
                    resultado.Avisos.Add($"No se ha podido abonar la factura {factura.Factura}: {respuesta?.Mensaje} Lo demás sí está abonado; repita solo esas líneas.");
                    continue;
                }
                abono.PedidoAbono = respuesta.NumeroPedido;
                abono.FacturaAbono = string.IsNullOrWhiteSpace(respuesta.NumeroFactura) ? null : respuesta.NumeroFactura.Trim();
                resultado.Abonos.Add(abono);
                var registro = new RegistroAbonoEnvio
                {
                    Envio = id,
                    Tipo = TiposAbonoEnvio.CIRCUITO,
                    Empresa = factura.Empresa,
                    PedidoAbono = abono.PedidoAbono,
                    FacturaAbono = abono.FacturaAbono,
                    FacturaOriginal = factura.Factura,
                    Parcial = resultado.Parcial,
                    Unidades = abono.Unidades,
                    Importe = abono.BaseImponible,
                    Motivo = peticion.Motivo,
                    Usuario = usuario
                };
                try
                {
                    await datos.Abonos.InsertarAsync(registro, ReglasAbonoEnvio.TextoHistoria(registro)).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    Registrar(new Exception($"[Circuito de devoluciones] Envío {id}: hecha la rectificativa {abono.FacturaAbono} (pedido {abono.PedidoAbono}), " +
                        $"pero no se ha podido apuntar en el envío: {ex.Message}", ex));
                    resultado.Avisos.Add($"La rectificativa {abono.FacturaAbono ?? $"del pedido {abono.PedidoAbono}"} está hecha, pero no se ha podido apuntar en el envío: " +
                        "apúntela con «Abono hecho».");
                }
            }

            ResumenAbonoEnvio final = ReglasAbonoEnvio.Resumir(await datos.Abonos.LeerAsync(id).ConfigureAwait(false));
            RegistroReenvioEnvio decisionFinal = await datos.Reenvios.LeerAsync(id).ConfigureAwait(false);
            resultado.Estado = ReglasAbonoEnvio.Estado(id, decisionFinal?.Decision, final, resultado.DecisionApuntada);
            resultado.Mensaje = ReglasLineasEnvio.MensajeHecho(id, resultado.Abonos, resultado.Parcial)
                + (resultado.DecisionApuntada ? " Estaba sin decidir: queda apuntado «Abonar»." : string.Empty);
            resultado.Estado.Mensaje = resultado.Mensaje;
            return ResultadoCircuito<AbonoEnvioResultadoDTO>.Correcto(resultado);
        }

        private async Task AnotarSeguro(int envio, string campo, string valorAnterior, string observaciones, string usuario)
        {
            try
            {
                await datos.AnotarHistoriaAsync(envio, campo, valorAnterior, observaciones, usuario).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Registrar(new Exception($"[Circuito de devoluciones] Envío {envio}: no se ha podido dejar en la historia «{observaciones}»: {ex.Message}", ex));
            }
        }

        private static void Registrar(Exception ex)
        {
            try
            {
                ElmahHelper.Log(ex);
            }
            catch
            {
                // el registro nunca rompe el abono
            }
        }

        private static ResultadoCircuito<AbonoEnvioResultadoDTO> Error(TipoResultadoCircuito tipo, string codigo, string mensaje)
            => ResultadoCircuito<AbonoEnvioResultadoDTO>.Error(tipo, codigo, mensaje);
    }
}
