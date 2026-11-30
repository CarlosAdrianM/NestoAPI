using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Linq;

namespace NestoAPI.Infraestructure.Facturas.Agrupacion
{
    /// <summary>
    /// NestoAPI#727 (Carlos, 28/10/26): fin de mes en la API. Para cada cliente con pedidos de periodo FDM, los albaranes hasta
    /// la fecha de corte se reúnen en un único pedido y se factura ese pedido. Sugerencia 1522 (30/11/26): por defecto UNO POR
    /// CONTACTO (destino: un pedido de ese contacto); si el cliente junta sus contactos (dbo.ClientesFinDeMes), los de TODOS sus
    /// contactos en el del cliente principal, como desde #727. NestoAPI#792: uno por cada tipo de IVA de cabecera (una factura por IVA). Los pedidos con P.O. no entran nunca: el P.O. es la unidad de facturación y los factura
    /// <see cref="EstrategiaAgrupacionPO"/>. Las líneas pendientes y los albaranes posteriores al corte se quedan donde están.
    /// </summary>
    public class EstrategiaAgrupacionFinDeMes : IEstrategiaAgrupacionFinDeMes
    {
        private readonly NVEntities db;
        private readonly IRepositorioClientesFinDeMes preferencias;

        /// <param name="preferencias">Sugerencia 1522: quién junta sus contactos. Null = la tabla dbo.ClientesFinDeMes.</param>
        public EstrategiaAgrupacionFinDeMes(NVEntities db, IRepositorioClientesFinDeMes preferencias = null)
        {
            this.db = db ?? throw new ArgumentNullException(nameof(db));
            this.preferencias = preferencias ?? new RepositorioClientesFinDeMesSql();
        }

        public bool PreferenciasDisponibles => preferencias.TablaExiste();

        public IEnumerable<GrupoPedidosFinDeMes> SeleccionarGrupos(string empresa, DateTime fechaCorte, string cliente = null, string contacto = null)
        {
            List<CabPedidoVta> candidatos = Candidatos(empresa, fechaCorte, cliente, contacto)
                // NestoAPI#898: LA REGLA de la P.O.: aquí solo los que no tienen; los que tienen van por P.O. (una factura por P.O.).
                .Where(c => !ReglaPOAgrupacion.TienePO(c.SuPedido))
                .ToList();
            if (!candidatos.Any())
            {
                return new List<GrupoPedidosFinDeMes>();
            }
            return AgruparPedidos(candidatos, preferencias.ClientesQueJuntanContactos(empresa.Trim()));
        }

        public IEnumerable<CabPedidoVta> PedidosConPO(string empresa, DateTime fechaCorte, string cliente = null, string contacto = null)
        {
            return Candidatos(empresa, fechaCorte, cliente, contacto)
                .Where(c => ReglaPOAgrupacion.TienePO(c.SuPedido))
                .OrderBy(c => c.Número)
                .ToList();
        }

        /// <summary>
        /// Sugerencia 1522 (pura): los grupos de facturación. Siempre por empresa + cliente + IVA de cabecera (#792) + P.O. (#898,
        /// siempre «sin P.O.» aquí) y, salvo que el cliente esté en <paramref name="clientesQueJuntan"/>, también por contacto
        /// de cabecera: una factura por contacto, con su dirección y sus condiciones de pago, como el fin de mes de Nesto viejo.
        /// </summary>
        public static IList<GrupoPedidosFinDeMes> AgruparPedidos(IEnumerable<CabPedidoVta> pedidos, ISet<string> clientesQueJuntan)
        {
            var juntan = new HashSet<string>((clientesQueJuntan ?? new HashSet<string>()).Select(c => (c ?? string.Empty).Trim()), StringComparer.OrdinalIgnoreCase);
            return (pedidos ?? Enumerable.Empty<CabPedidoVta>())
                .Where(c => c != null)
                // NestoAPI#792: el IVA es de cabecera (CabPedidoVta.IVA → CabFacturaVta.IVA): pedidos con distinto IVA no
                // pueden ir en la misma factura (NV2617654 juntó contactos E52 y G21 del 31367). Una factura por cada IVA.
                .GroupBy(c =>
                {
                    string clienteGrupo = (c.Nº_Cliente ?? string.Empty).Trim();
                    bool junta = juntan.Contains(clienteGrupo);
                    return new
                    {
                        Empresa = (c.Empresa ?? string.Empty).Trim(),
                        Cliente = clienteGrupo,
                        IVA = (c.IVA ?? string.Empty).Trim().ToUpperInvariant(),
                        // NestoAPI#898: siempre "" (sin P.O.); va en la clave para que la regla sea explícita aunque cambie el filtro.
                        PO = ReglaPOAgrupacion.Clave(c.SuPedido),
                        Junta = junta,
                        // Sugerencia 1522: una factura por contacto salvo que el cliente junte sus contactos.
                        Contacto = junta ? null : (c.Contacto ?? string.Empty).Trim()
                    };
                })
                .OrderBy(g => g.Key.Cliente)
                .ThenBy(g => g.Key.Contacto)
                .ThenBy(g => g.Key.IVA)
                .Select(g => new GrupoPedidosFinDeMes
                {
                    Empresa = g.Key.Empresa,
                    Cliente = g.Key.Cliente,
                    IVA = g.Key.IVA,
                    Contacto = g.Key.Contacto,
                    JuntarContactos = g.Key.Junta,
                    Pedidos = g.OrderBy(p => p.Número).ToList()
                })
                .ToList();
        }

        // Los pedidos FDM no agrupados con algún albarán hasta el corte (con y sin P.O.).
        private List<CabPedidoVta> Candidatos(string empresa, DateTime fechaCorte, string cliente, string contacto)
        {
            if (string.IsNullOrWhiteSpace(empresa))
            {
                throw new ArgumentException("Falta la empresa.", nameof(empresa));
            }
            string clienteFiltro = string.IsNullOrWhiteSpace(cliente) ? null : cliente.Trim();
            string contactoFiltro = string.IsNullOrWhiteSpace(contacto) ? null : contacto.Trim();
            if (contactoFiltro != null && clienteFiltro == null)
            {
                throw new ArgumentException("Para filtrar por contacto hay que indicar también el cliente.", nameof(contacto));
            }

            // Mismo tope que el SP (fecha < @FechaAlbarán + 1): el día de corte entero.
            DateTime limite = fechaCorte.Date.AddDays(1);
            const string FDM = Constantes.Pedidos.PERIODO_FACTURACION_FIN_DE_MES;
            short albaran = Constantes.EstadosLineaVenta.ALBARAN;

            IQueryable<CabPedidoVta> consulta = db.CabPedidoVtas
                .Where(c => c.Empresa == empresa
                         && !c.Agrupada
                         && c.Periodo_Facturacion == FDM
                         && c.LinPedidoVtas.Any(l => l.Estado == albaran && l.Fecha_Albarán < limite));
            if (clienteFiltro != null)
            {
                consulta = consulta.Where(c => c.Nº_Cliente == clienteFiltro);
            }
            if (contactoFiltro != null)
            {
                consulta = consulta.Where(c => c.Contacto == contactoFiltro);
            }

            // En memoria repetimos los filtros de texto recortados (los char de la BD vienen rellenos de espacios).
            return consulta
                .ToList()
                .Where(c => c.LinPedidoVtas != null
                         && c.LinPedidoVtas.Any(l => MotorAgrupacionPedidos.LineaAgrupable(l, fechaCorte)))
                .ToList();
        }

        public CabPedidoVta ElegirDestino(GrupoPedidosFinDeMes grupo, DateTime fechaCorte)
        {
            if (grupo == null)
            {
                throw new ArgumentNullException(nameof(grupo));
            }
            if (grupo.Pedidos == null || !grupo.Pedidos.Any())
            {
                throw new ArgumentException("El grupo no tiene pedidos.", nameof(grupo));
            }

            // prdCrearFacturaVta factura todas las líneas en albarán del pedido: el destino no puede tener albaranes
            // posteriores al corte, o se irían en la factura de este mes.
            List<CabPedidoVta> limpios = grupo.Pedidos
                .Where(p => !TieneAlbaranesFueraDelCorte(p, fechaCorte))
                .ToList();
            if (!limpios.Any())
            {
                return null;
            }

            // Sugerencia 1522: una factura por contacto: el destino es un pedido de ESE contacto (el más antiguo) y la factura
            // sale a su nombre, con su dirección y sus condiciones de pago. No se cambia el contacto de nadie.
            if (!grupo.JuntarContactos && grupo.Contacto != null)
            {
                return DestinoAgrupacion.Elegir(
                    limpios.Where(p => string.Equals((p.Contacto ?? string.Empty).Trim(), grupo.Contacto, StringComparison.OrdinalIgnoreCase)),
                    grupo.Contacto);
            }

            // NestoAPI#792: el contacto principal solo se le pone al destino si tiene el IVA del grupo.
            string contactoPrincipal = DestinoAgrupacion.ContactoClientePrincipal(db, grupo.Empresa, grupo.Cliente, grupo.IVA);
            return DestinoAgrupacion.Elegir(limpios, contactoPrincipal);
        }

        /// <summary>¿Tiene el pedido líneas en albarán que no entran en este corte (posteriores o sin fecha de albarán)?</summary>
        public static bool TieneAlbaranesFueraDelCorte(CabPedidoVta pedido, DateTime fechaCorte)
        {
            return pedido?.LinPedidoVtas != null
                && pedido.LinPedidoVtas.Any(l => l.Estado == Constantes.EstadosLineaVenta.ALBARAN
                                              && !MotorAgrupacionPedidos.LineaAgrupable(l, fechaCorte));
        }
    }
}
