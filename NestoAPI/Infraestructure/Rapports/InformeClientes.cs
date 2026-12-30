using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace NestoAPI.Infraestructure.Rapports
{
    // Sugerencia 1795 (Sancho; decisiones de Carlos 28/12/26): «Informe completo de clientes», un Excel con una fila por contacto de cada ficha
    // de la cartera, que se genera por Hangfire y se manda por correo a quien lo pide. Calcado de «Fichas sin contactar» (sugerencia 1776): mismo
    // alcance por token y mismas formas de llevar una ficha. Aquí, LA REGLA (pura); la lectura está en InformeClientesLector.cs.

    /// <summary>Un contacto de una ficha (Clientes de la empresa 1).</summary>
    public class FichaInformeCliente
    {
        public string Cliente { get; set; }
        public string Contacto { get; set; }
        public bool Principal { get; set; }
        public string Nombre { get; set; }
        public string Vendedor { get; set; }
        public short Estado { get; set; }
        public string Direccion { get; set; }
        public string CodigoPostal { get; set; }
        public string Poblacion { get; set; }
        public string Provincia { get; set; }
        public DateTime? FechaAlta { get; set; }
    }

    /// <summary>Quién lleva un grupo de producto de un contacto (VendedoresClienteGrupoProducto): así lleva Israel la peluquería.</summary>
    public class GrupoInformeCliente
    {
        public string Cliente { get; set; }
        public string Contacto { get; set; }
        public string Grupo { get; set; }
        public string Vendedor { get; set; }
        public short Estado { get; set; }
    }

    /// <summary>Venta (base imponible) ya sumada por contacto y grupo. Anno solo en las anuales; Familia y UnionLaser solo en las del periodo.</summary>
    public class VentaInformeCliente
    {
        public string Cliente { get; set; }
        public string Contacto { get; set; }
        public string Grupo { get; set; }
        public int Anno { get; set; }
        public string Familia { get; set; }
        public bool UnionLaser { get; set; }
        public decimal Importe { get; set; }
    }

    /// <summary>Rapports del periodo ya contados por contacto, autor, tipo, estado y si llevan comentario.</summary>
    public class RapportsInformeCliente
    {
        public string Cliente { get; set; }
        public string Contacto { get; set; }
        public string Vendedor { get; set; }
        public string Tipo { get; set; }
        public short Estado { get; set; }
        public bool ConComentario { get; set; }
        public int Cuantos { get; set; }
        public DateTime Ultimo { get; set; }
    }

    /// <summary>Lo que un pedido del periodo tiene de cada grupo de producto en un contacto.</summary>
    public class PedidoInformeCliente
    {
        public int Numero { get; set; }
        public string Cliente { get; set; }
        public string Contacto { get; set; }
        public string Grupo { get; set; }
        public decimal Importe { get; set; }
        /// <summary>Lleva alguna unidad en positivo (un pedido con todo en negativo es un abono, no un pedido).</summary>
        public bool ConVenta { get; set; }
    }

    /// <summary>Todo lo leído de la BD para el informe.</summary>
    public class DatosInformeClientes
    {
        /// <summary>Los vendedores cuyas filas salen.</summary>
        public List<string> Vendedores { get; set; } = new List<string>();
        public List<FichaInformeCliente> Fichas { get; set; } = new List<FichaInformeCliente>();
        public List<GrupoInformeCliente> Grupos { get; set; } = new List<GrupoInformeCliente>();
        public List<VentaInformeCliente> VentasAnuales { get; set; } = new List<VentaInformeCliente>();
        public List<VentaInformeCliente> VentasPeriodo { get; set; } = new List<VentaInformeCliente>();
        public List<RapportsInformeCliente> Rapports { get; set; } = new List<RapportsInformeCliente>();
        public List<PedidoInformeCliente> Pedidos { get; set; } = new List<PedidoInformeCliente>();
        /// <summary>Código de familia → descripción.</summary>
        public Dictionary<string, string> Familias { get; set; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Una fila del Excel: un contacto en la cartera de un vendedor.</summary>
    public class FilaInformeClientes
    {
        public string Cliente { get; set; }
        public string Nombre { get; set; }
        public string Vendedor { get; set; }
        public short Estado { get; set; }
        public string Contacto { get; set; }
        public string Direccion { get; set; }
        public string CodigoPostal { get; set; }
        public string Poblacion { get; set; }
        public string Provincia { get; set; }
        /// <summary>En el orden de <see cref="InformeClientes.Annos"/>.</summary>
        public decimal[] VentasAnuales { get; set; }
        public DateTime? FechaAlta { get; set; }
        public int Visitas { get; set; }
        public DateTime? UltimaVisita { get; set; }
        /// <summary>Llamadas y WhatsApp.</summary>
        public int Llamadas { get; set; }
        public DateTime? UltimaLlamada { get; set; }
        public int ContactosTotales => Visitas + Llamadas;
        public int ContactosEfectivos { get; set; }
        /// <summary>Código de familia → venta del periodo.</summary>
        public Dictionary<string, decimal> VentasFamilia { get; } = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
        public decimal VentaUnionLaser { get; set; }
        public decimal VentaCursos { get; set; }
        public decimal VentaCosmetica { get; set; }
        public int Pedidos { get; set; }
        public decimal ImportePedidos { get; set; }
        public decimal ImporteMedio => ReglaInformeClientes.ImporteMedio(ImportePedidos, Pedidos);
    }

    /// <summary>El informe listo para pintar.</summary>
    public class InformeClientes
    {
        public DateTime Hoy { get; set; }
        public DateTime Desde { get; set; }
        /// <summary>Último día del periodo, incluido.</summary>
        public DateTime Hasta { get; set; }
        /// <summary>Los tres años anteriores y el vigente, de menor a mayor.</summary>
        public int[] Annos { get; set; }
        /// <summary>Las familias con venta en el periodo: código y encabezado de su columna, por orden alfabético.</summary>
        public List<KeyValuePair<string, string>> Familias { get; set; } = new List<KeyValuePair<string, string>>();
        public List<FilaInformeClientes> Filas { get; set; } = new List<FilaInformeClientes>();
    }

    /// <summary>LA REGLA del informe completo de clientes, pura.</summary>
    public static class ReglaInformeClientes
    {
        public const string MOTIVO_SIN_PERMISO = "No tiene permiso para pedir el informe de clientes de ese vendedor: solo el de los suyos.";
        public const string MOTIVO_SIN_VENDEDOR = "Su usuario no tiene vendedor ni equipo: no hay cartera con la que hacer el informe.";
        public const string FAMILIA_VACIA = "";
        public const string TITULO_FAMILIA_VACIA = "Sin familia";
        public const int ANNOS_ANTERIORES = 3;
        /// <summary>Tope del periodo: la actividad y las ventas por familia se leen línea a línea.</summary>
        public const int MAXIMO_ANNOS_PERIODO = 5;

        /// <summary>
        /// QUÉ FICHAS ENTRAN POR SU ESTADO (Sancho, 29/12/26, sugerencia 1795): solo los clientes ACTIVOS, con TODOS sus contactos. Un cliente
        /// es activo si tiene al menos un contacto sin anular (Estado &gt;= 0); de ese cliente salen todos sus contactos, también los anulados,
        /// con su estado en una columna. El cliente con todos sus contactos anulados no sale. Este es el único sitio que lo decide.
        /// </summary>
        public static HashSet<string> ClientesQueEntran(IEnumerable<FichaInformeCliente> fichas)
        {
            return new HashSet<string>((fichas ?? Enumerable.Empty<FichaInformeCliente>())
                .Where(f => f?.Cliente != null && f.Estado >= 0).Select(f => f.Cliente.Trim()), StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Los vendedores que salen cuando se piden todos: los de calle y el de peluquería, que también visita (Israel, desde el principio).
        /// </summary>
        public static readonly short[] ESTADOS_VENDEDORES_DE_CALLE =
        {
            Constantes.Vendedores.ESTADO_VENDEDOR_PRESENCIAL, Constantes.Vendedores.ESTADO_VENDEDOR_PELUQUERIA
        };

        /// <summary>Los tres años anteriores y el vigente: dependen del año en curso, nunca del periodo.</summary>
        public static int[] Annos(DateTime hoy) => Enumerable.Range(hoy.Year - ANNOS_ANTERIORES, ANNOS_ANTERIORES + 1).ToArray();

        /// <summary>
        /// Contacto efectivo (Carlos): SOLO lo exacto. No lo es el rapport sin comentario ni el marcado como «no contactado» (Estado 1). El
        /// texto no se interpreta.
        /// </summary>
        public static bool EsEfectivo(short estado, bool conComentario) => estado == ResumenRapportsDia.ESTADO_VIGENTE && conComentario;

        /// <summary>Los rapports que cuentan como intento: vigentes y no contactados (los anulados y los de gestión, no).</summary>
        public static bool CuentaElRapport(short estado) => estado == ResumenRapportsDia.ESTADO_VIGENTE || estado == ResumenRapportsDia.ESTADO_NO_CONTACTADO;

        public static bool EsVisita(string tipo) => Igual(tipo, Constantes.SeguimientosCliente.Tipos.TIPO_VISITA_PRESENCIAL);

        /// <summary>Los WhatsApp cuentan como llamadas (Carlos).</summary>
        public static bool EsLlamada(string tipo) => Igual(tipo, Constantes.SeguimientosCliente.Tipos.TIPO_VISITA_TELEFONICA)
            || Igual(tipo, Constantes.SeguimientosCliente.Tipos.TIPO_WHATSAPP);

        public static decimal ImporteMedio(decimal total, int pedidos)
            => pedidos == 0 ? 0m : Math.Round(total / pedidos, 2, MidpointRounding.AwayFromZero);

        /// <summary>
        /// El periodo pedido (yyyy-MM-dd). Sin «hasta», hoy; sin «desde», el 1 de enero del año de «hasta». Error de usted si no vale.
        /// </summary>
        public static (DateTime Desde, DateTime Hasta, string Error) Periodo(string desde, string hasta, DateTime hoy)
        {
            DateTime fin = hoy.Date;
            if (!string.IsNullOrWhiteSpace(hasta) && !Fecha(hasta, out fin))
            {
                return (default(DateTime), default(DateTime), $"La fecha final «{hasta.Trim()}» no es válida: indíquela como AAAA-MM-DD.");
            }
            var inicio = new DateTime(fin.Year, 1, 1);
            if (!string.IsNullOrWhiteSpace(desde) && !Fecha(desde, out inicio))
            {
                return (default(DateTime), default(DateTime), $"La fecha inicial «{desde.Trim()}» no es válida: indíquela como AAAA-MM-DD.");
            }
            if (inicio > fin)
            {
                return (inicio, fin, $"La fecha inicial ({inicio:dd/MM/yyyy}) no puede ser posterior a la final ({fin:dd/MM/yyyy}).");
            }
            if (inicio > hoy.Date)
            {
                return (inicio, fin, $"La fecha inicial ({inicio:dd/MM/yyyy}) todavía no ha llegado.");
            }
            if (inicio.AddYears(MAXIMO_ANNOS_PERIODO) <= fin)
            {
                return (inicio, fin, $"El periodo no puede ser de más de {MAXIMO_ANNOS_PERIODO} años.");
            }
            return (inicio, fin, null);
        }

        private static bool Fecha(string texto, out DateTime fecha)
            => DateTime.TryParseExact(texto.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out fecha) && fecha.Year >= 1900;

        /// <summary>
        /// El informe. Cada cifra va a UNA sola fila, así que la suma de una columna es el total real de esas carteras:
        /// <list type="bullet">
        /// <item>Filas: una por contacto con el vendedor de su ficha y otra por cada vendedor que lleve algún grupo de producto de ese contacto
        /// (el de peluquería), siempre que ese vendedor esté en <see cref="DatosInformeClientes.Vendedores"/>.</item>
        /// <item>Contacto: el del documento. Si ese contacto ya no existe en la ficha, el principal (sin principal, el primero).</item>
        /// <item>Ventas y pedidos: lo de un grupo de producto que lleva otro vendedor es de ese vendedor; lo demás, del de la ficha. Un pedido con
        /// parte de los dos reparte el importe, pero se cuenta una vez, en la fila que más lleva.</item>
        /// <item>Rapports: del vendedor de grupo si los escribió él; todos los demás, del de la ficha.</item>
        /// </list>
        /// </summary>
        public static InformeClientes Construir(DatosInformeClientes datos, DateTime desde, DateTime hasta, DateTime hoy)
        {
            int[] annos = Annos(hoy);
            var informe = new InformeClientes { Hoy = hoy.Date, Desde = desde.Date, Hasta = hasta.Date, Annos = annos };
            var reparto = new Reparto(datos, annos.Length);

            foreach (VentaInformeCliente v in datos.VentasAnuales)
            {
                int n = Array.IndexOf(annos, v.Anno);
                FilaInformeClientes fila = n < 0 ? null : reparto.DelGrupo(v.Cliente, v.Contacto, v.Grupo);
                if (fila != null)
                {
                    fila.VentasAnuales[n] += v.Importe;
                }
            }
            foreach (VentaInformeCliente v in datos.VentasPeriodo)
            {
                FilaInformeClientes fila = reparto.DelGrupo(v.Cliente, v.Contacto, v.Grupo);
                if (fila == null)
                {
                    continue;
                }
                string familia = v.Familia?.Trim() ?? FAMILIA_VACIA;
                _ = fila.VentasFamilia.TryGetValue(familia, out decimal llevaba);
                fila.VentasFamilia[familia] = llevaba + v.Importe;
                fila.VentaUnionLaser += v.UnionLaser ? v.Importe : 0m;
                fila.VentaCursos += Igual(v.Grupo, Constantes.Productos.GRUPO_CURSOS) ? v.Importe : 0m;
                fila.VentaCosmetica += Igual(v.Grupo, Constantes.Productos.GRUPO_COSMETICA) ? v.Importe : 0m;
            }
            foreach (RapportsInformeCliente r in datos.Rapports.Where(r => CuentaElRapport(r.Estado)))
            {
                bool visita = EsVisita(r.Tipo);
                FilaInformeClientes fila = visita || EsLlamada(r.Tipo) ? reparto.DelAutor(r.Cliente, r.Contacto, r.Vendedor) : null;
                if (fila == null)
                {
                    continue;
                }
                if (visita)
                {
                    fila.Visitas += r.Cuantos;
                    fila.UltimaVisita = Mayor(fila.UltimaVisita, r.Ultimo);
                }
                else
                {
                    fila.Llamadas += r.Cuantos;
                    fila.UltimaLlamada = Mayor(fila.UltimaLlamada, r.Ultimo);
                }
                fila.ContactosEfectivos += EsEfectivo(r.Estado, r.ConComentario) ? r.Cuantos : 0;
            }
            foreach (IGrouping<int, PedidoInformeCliente> pedido in datos.Pedidos.GroupBy(p => p.Numero).Where(g => g.Any(p => p.ConVenta)))
            {
                RepartirPedido(pedido, reparto);
            }

            HashSet<string> salen = new HashSet<string>(datos.Vendedores.Select(v => v.Trim()), StringComparer.OrdinalIgnoreCase);
            HashSet<string> activos = ClientesQueEntran(datos.Fichas);
            informe.Filas = reparto.Filas
                .Where(f => salen.Contains(f.Vendedor ?? string.Empty) && activos.Contains((f.Cliente ?? string.Empty).Trim()))
                .OrderBy(f => f.Vendedor, StringComparer.OrdinalIgnoreCase)
                .ThenBy(f => f.Cliente.PadLeft(10), StringComparer.OrdinalIgnoreCase)
                .ThenBy(f => f.Contacto.PadLeft(3), StringComparer.OrdinalIgnoreCase)
                .ToList();
            informe.Familias = Familias(informe.Filas, datos.Familias);
            return informe;
        }

        private static void RepartirPedido(IEnumerable<PedidoInformeCliente> partes, Reparto reparto)
        {
            var porFila = new Dictionary<FilaInformeClientes, decimal>();
            foreach (PedidoInformeCliente p in partes)
            {
                // Aunque la fila no salga en el informe (un vendedor fuera del alcance), manda igual: el pedido no se cuenta dos veces
                FilaInformeClientes fila = reparto.DelGrupo(p.Cliente, p.Contacto, p.Grupo);
                if (fila != null)
                {
                    _ = porFila.TryGetValue(fila, out decimal llevaba);
                    porFila[fila] = llevaba + p.Importe;
                }
            }
            if (porFila.Count == 0)
            {
                return;
            }
            foreach (KeyValuePair<FilaInformeClientes, decimal> f in porFila)
            {
                f.Key.ImportePedidos += f.Value;
            }
            porFila.OrderByDescending(f => f.Value).ThenByDescending(f => reparto.EsDeLaFicha(f.Key))
                .ThenBy(f => f.Key.Contacto, StringComparer.OrdinalIgnoreCase).First().Key.Pedidos++;
        }

        /// <summary>Una columna por familia con venta en alguna fila, por orden alfabético; si dos se llaman igual, con su código.</summary>
        internal static List<KeyValuePair<string, string>> Familias(IEnumerable<FilaInformeClientes> filas, IDictionary<string, string> nombres)
        {
            List<KeyValuePair<string, string>> columnas = filas.SelectMany(f => f.VentasFamilia).Where(v => v.Value != 0m).Select(v => v.Key)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Select(codigo => new KeyValuePair<string, string>(codigo, codigo.Length == 0 ? TITULO_FAMILIA_VACIA
                    : nombres != null && nombres.TryGetValue(codigo, out string nombre) && !string.IsNullOrWhiteSpace(nombre) ? nombre.Trim() : codigo))
                .ToList();
            var repetidos = new HashSet<string>(columnas.GroupBy(c => c.Value, StringComparer.CurrentCultureIgnoreCase).Where(g => g.Count() > 1)
                .Select(g => g.Key), StringComparer.CurrentCultureIgnoreCase);
            return columnas
                .Select(c => repetidos.Contains(c.Value) && c.Key.Length > 0 ? new KeyValuePair<string, string>(c.Key, $"{c.Value} ({c.Key})") : c)
                .OrderBy(c => c.Key.Length == 0).ThenBy(c => c.Value, StringComparer.CurrentCultureIgnoreCase)
                .ToList();
        }

        private static DateTime? Mayor(DateTime? una, DateTime otra) => una == null || otra > una.Value ? otra : una;

        internal static bool Igual(string uno, string otro) => string.Equals(uno?.Trim(), otro?.Trim(), StringComparison.OrdinalIgnoreCase);

        /// <summary>A qué fila va cada cifra: el contacto y, dentro de él, el vendedor.</summary>
        private sealed class Reparto
        {
            private sealed class DelContacto
            {
                public FilaInformeClientes Ficha;
                public readonly Dictionary<string, FilaInformeClientes> PorGrupo = new Dictionary<string, FilaInformeClientes>(StringComparer.OrdinalIgnoreCase);
            }

            private readonly Dictionary<string, DelContacto> contactos = new Dictionary<string, DelContacto>(StringComparer.OrdinalIgnoreCase);
            private readonly Dictionary<string, string> principales = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            private readonly HashSet<FilaInformeClientes> deLaFicha = new HashSet<FilaInformeClientes>();

            public List<FilaInformeClientes> Filas { get; } = new List<FilaInformeClientes>();

            public Reparto(DatosInformeClientes datos, int annos)
            {
                Dictionary<string, List<GrupoInformeCliente>> grupos = datos.Grupos
                    .Where(g => !string.IsNullOrWhiteSpace(g.Vendedor) && !Igual(g.Vendedor, Constantes.Vendedores.VENDEDOR_GENERAL))
                    .GroupBy(g => Clave(g.Cliente, g.Contacto), StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);
                foreach (IGrouping<string, FichaInformeCliente> cliente in datos.Fichas.GroupBy(f => f.Cliente.Trim(), StringComparer.OrdinalIgnoreCase))
                {
                    principales[cliente.Key] = cliente.OrderByDescending(f => f.Principal)
                        .ThenBy(f => (f.Contacto ?? string.Empty).Trim().PadLeft(3), StringComparer.OrdinalIgnoreCase).First().Contacto;
                    foreach (FichaInformeCliente f in cliente)
                    {
                        var contacto = new DelContacto { Ficha = Fila(f, f.Vendedor, f.Estado, annos) };
                        _ = deLaFicha.Add(contacto.Ficha);
                        contactos[Clave(f.Cliente, f.Contacto)] = contacto;
                        if (!grupos.TryGetValue(Clave(f.Cliente, f.Contacto), out List<GrupoInformeCliente> suyos))
                        {
                            continue;
                        }
                        var porVendedor = new Dictionary<string, FilaInformeClientes>(StringComparer.OrdinalIgnoreCase);
                        foreach (GrupoInformeCliente g in suyos)
                        {
                            string vendedor = g.Vendedor.Trim();
                            if (Igual(vendedor, f.Vendedor))
                            {
                                continue; // la lleva por los dos sitios: una sola fila
                            }
                            if (!porVendedor.TryGetValue(vendedor, out FilaInformeClientes fila))
                            {
                                // Cada estado vale para su asignación, como en la cobertura de cartera; anulada la ficha, anulada para todos
                                fila = Fila(f, vendedor, f.Estado < 0 ? f.Estado : g.Estado, annos);
                                porVendedor[vendedor] = fila;
                            }
                            contacto.PorGrupo[g.Grupo?.Trim() ?? string.Empty] = fila;
                        }
                    }
                }
            }

            public bool EsDeLaFicha(FilaInformeClientes fila) => deLaFicha.Contains(fila);

            /// <summary>La fila del vendedor que lleva ese grupo de producto; si no lo lleva nadie aparte, la de la ficha.</summary>
            public FilaInformeClientes DelGrupo(string cliente, string contacto, string grupo)
            {
                DelContacto c = Buscar(cliente, contacto);
                return c == null ? null : c.PorGrupo.TryGetValue(grupo?.Trim() ?? string.Empty, out FilaInformeClientes fila) ? fila : c.Ficha;
            }

            /// <summary>La fila de quien escribió el rapport si lleva algún grupo de ese contacto; si no, la de la ficha.</summary>
            public FilaInformeClientes DelAutor(string cliente, string contacto, string autor)
            {
                DelContacto c = Buscar(cliente, contacto);
                return c == null ? null : c.PorGrupo.Values.FirstOrDefault(f => Igual(f.Vendedor, autor)) ?? c.Ficha;
            }

            private DelContacto Buscar(string cliente, string contacto)
            {
                if (contactos.TryGetValue(Clave(cliente, contacto), out DelContacto suyo))
                {
                    return suyo;
                }
                return principales.TryGetValue(cliente?.Trim() ?? string.Empty, out string principal)
                    && contactos.TryGetValue(Clave(cliente, principal), out DelContacto delPrincipal) ? delPrincipal : null;
            }

            private FilaInformeClientes Fila(FichaInformeCliente f, string vendedor, short estado, int annos)
            {
                var fila = new FilaInformeClientes
                {
                    Cliente = f.Cliente.Trim(), Contacto = f.Contacto?.Trim() ?? string.Empty, Nombre = f.Nombre?.Trim(), Vendedor = vendedor?.Trim(),
                    Estado = estado, Direccion = f.Direccion?.Trim(), CodigoPostal = f.CodigoPostal?.Trim(), Poblacion = f.Poblacion?.Trim(),
                    Provincia = f.Provincia?.Trim(), FechaAlta = f.FechaAlta, VentasAnuales = new decimal[annos]
                };
                Filas.Add(fila);
                return fila;
            }

            private static string Clave(string cliente, string contacto) => (cliente?.Trim() ?? string.Empty) + "/" + (contacto?.Trim() ?? string.Empty);
        }
    }
}
