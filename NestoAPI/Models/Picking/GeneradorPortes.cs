using NestoAPI.Controllers;
using NestoAPI.Infraestructure.PedidosVenta;
using System;
using System.Linq;

namespace NestoAPI.Models.Picking
{
    public class GeneradorPortes
    {
        private readonly NVEntities db;
        private readonly PedidoPicking pedido;
        private readonly GestorPedidosVenta gestorPedidos;

        public GeneradorPortes(NVEntities db, PedidoPicking pedido)
            : this(db, pedido, new GestorPedidosVenta(new ServicioPedidosVenta()))
        {
        }

        // Constructor para tests: se puede inyectar un GestorPedidosVenta construido
        // con un IServicioPedidosVenta mockeado para aislarnos de la BD real.
        internal GeneradorPortes(NVEntities db, PedidoPicking pedido, GestorPedidosVenta gestorPedidos)
        {
            this.db = db;
            this.pedido = pedido;
            this.gestorPedidos = gestorPedidos;
        }

        public void Ejecutar()
        {
            AnadirLineaPortesSiNoExiste();
            AnadirLineaComisionReembolsoSiProcede();
        }

        private void AnadirLineaPortesSiNoExiste()
        {
            // Delegamos el cálculo a GestorPortes (lógica centralizada)
            bool esProvincial = GestorPortes.EsProvincial(pedido.CodigoPostal);
            string cuenta = esProvincial
                ? Constantes.Cuentas.CUENTA_PORTES_ONTIME
                : Constantes.Cuentas.CUENTA_PORTES_CEX;
            // NestoAPI#488: el importe provincial depende de la fecha DEL PEDIDO, no del día que sale.
            decimal portes = esProvincial
                ? Constantes.Portes.Provincial(pedido.Fecha ?? DateTime.Today)
                : Constantes.Portes.PENINSULAR;

            // Si ya tiene portes, no los volvemos a añadir. NestoAPI#918 (11/12/26): la línea de condonación del club cuelga de la misma
            // cuenta y no son portes (LA regla de GestorPortes, aquí en SQL por su texto fijo).
            string prefijo = Infraestructure.Club.ReglaCondonacionPortesClub.PREFIJO_TEXTO;
            string prefijoSinTilde = Infraestructure.Club.ReglaCondonacionPortesClub.PREFIJO_TEXTO_SIN_TILDE;
            LinPedidoVta lineaPortes = db.LinPedidoVtas.FirstOrDefault(l => l.Empresa == pedido.Empresa && l.Número == pedido.Id && l.Producto != null && l.Producto.Trim() == cuenta && l.Estado == Constantes.EstadosLineaVenta.EN_CURSO
                && (l.Texto == null || !(l.Texto.StartsWith(prefijo) || l.Texto.StartsWith(prefijoSinTilde))));
            if (lineaPortes != null)
            {
                return;
            }

            LinPedidoVta lineaVta = gestorPedidos.CrearLineaVta(pedido.Empresa, pedido.Id, PedidosVentaController.TIPO_LINEA_CUENTA_CONTABLE, cuenta, 1, portes, "");
            db.LinPedidoVtas.Add(lineaVta);
            pedido.Lineas.Add(new LineaPedidoPicking
            {
                Id = 0,
                Cantidad = 1,
                CantidadReservada = 1,
                BaseImponible = portes,
                TipoLinea = Constantes.TiposLineaVenta.CUENTA_CONTABLE,
                Producto = cuenta,
                FechaEntrega = DateTime.Today
            });
            AnadirCondonacionClub(cuenta, portes);
        }

        /// <summary>
        /// NestoAPI#918 (Carlos 11/12/26): los portes que el picking añade a una entrega parcial también se condonan a las socias, con la
        /// misma línea (misma cuenta, −1, mismo texto) y las mismas tres llaves que en el guardado. Nunca rompe el picking: si algo falla,
        /// los portes salen sin condonar y queda en ELMAH.
        /// </summary>
        private void AnadirCondonacionClub(string cuenta, decimal portes)
        {
            Infraestructure.Club.DecisionCondonacionPortes decision = Infraestructure.Club.CondonacionPortesClub.DecidirPortesDelPicking(
                pedido.Empresa, pedido.Cliente, pedido.CodigoPostal, pedido.Ruta, pedido.Fecha ?? DateTime.Today, portes,
                () => Infraestructure.Club.CondonacionPortesClub.QuitadaAProposito(db, pedido.Empresa, pedido.Id));
            LineaPedidoPicking lineaPicking = Infraestructure.Club.ReglaCondonacionPortesClub.LineaPicking(decision, cuenta, DateTime.Today);
            if (lineaPicking == null)
            {
                return;
            }
            try
            {
                LinPedidoVta lineaVta = gestorPedidos.CrearLineaVta(pedido.Empresa, pedido.Id, PedidosVentaController.TIPO_LINEA_CUENTA_CONTABLE, cuenta, -1, decision.Importe, "");
                lineaVta.Texto = decision.Texto;
                db.LinPedidoVtas.Add(lineaVta);
                pedido.Lineas.Add(lineaPicking);
            }
            catch (Exception ex)
            {
                Infraestructure.ElmahHelper.Log(new Exception($"{Infraestructure.Club.ServicioClub.PREFIJO} [Condonación de portes] Picking del pedido {pedido.Id}: " +
                    $"{ex.Message} (los portes salen sin condonar)", ex), "Sistema (picking)");
            }
        }

        // NestoAPI#174: si el pedido es contra reembolso y no queda ninguna línea de
        // comisión sin picking asignado (porque ya se facturó en un picking anterior
        // o nunca se creó), añadimos una nueva. El picking actual le asignará el nº
        // y se facturará en este ciclo, igual que los portes. Cubre el caso del split
        // de envíos, donde cada envío debe llevar su propia comisión.
        private void AnadirLineaComisionReembolsoSiProcede()
        {
            CabPedidoVta cabecera = db.CabPedidoVtas
                .FirstOrDefault(c => c.Empresa == pedido.Empresa && c.Número == pedido.Id);
            if (cabecera == null)
            {
                return;
            }

            bool esContraReembolso = GestorPortes.EsContraReembolso(
                cabecera.Forma_Pago,
                cabecera.PlazosPago,
                cabecera.CCC,
                cabecera.Periodo_Facturacion,
                cabecera.NotaEntrega);

            string cuentaReembolso = Constantes.Cuentas.CUENTA_PORTES_VENTA_GENERAL;
            // Identificamos la línea por su texto (lo mismo que hace
            // GestorPortes.GestionarLineasPortesYReembolso). La cuenta es la misma que
            // la de portes, por eso hace falta un filtro adicional por texto.
            // Picking == null indica que la línea aún no ha sido enganchada a un
            // picking concreto y por tanto sigue pendiente de facturar.
            bool yaHayComisionSinPicking = db.LinPedidoVtas.Any(l =>
                l.Empresa == pedido.Empresa
                && l.Número == pedido.Id
                && l.Producto != null
                && l.Producto.Trim() == cuentaReembolso
                && l.Texto != null
                && l.Texto.Contains("reembolso")
                && l.Picking == null);

            if (!DebeAnadirComisionReembolso(
                    esContraReembolso,
                    cabecera.NoCobrarComisionReembolso,
                    GestorPortes.FlagNoCobrarReembolsoEsEfectivo(),
                    yaHayComisionSinPicking))
            {
                return;
            }

            LinPedidoVta lineaComision = gestorPedidos.CrearLineaVta(
                pedido.Empresa,
                pedido.Id,
                PedidosVentaController.TIPO_LINEA_CUENTA_CONTABLE,
                cuentaReembolso,
                1,
                Constantes.Portes.INCREMENTO_REEMBOLSO,
                "");
            // CrearLineaVta usa por defecto el Concepto del plan contable; sobreescribimos
            // con el texto canónico para que futuras búsquedas por "reembolso" la detecten.
            lineaComision.Texto = Constantes.Portes.TEXTO_COMISION_REEMBOLSO;
            db.LinPedidoVtas.Add(lineaComision);
            pedido.Lineas.Add(new LineaPedidoPicking
            {
                Id = 0,
                Cantidad = 1,
                CantidadReservada = 1,
                BaseImponible = Constantes.Portes.INCREMENTO_REEMBOLSO,
                TipoLinea = Constantes.TiposLineaVenta.CUENTA_CONTABLE,
                Producto = cuentaReembolso,
                FechaEntrega = DateTime.Today
            });
        }

        /// <summary>
        /// Regla de negocio pura sobre cuándo añadir una línea de comisión por contra
        /// reembolso en picking. Aislada como método estático para poder cubrirla con
        /// tests unitarios sin arrastrar la dependencia de BD de GeneradorPortes.
        /// </summary>
        internal static bool DebeAnadirComisionReembolso(
            bool esContraReembolso,
            bool noCobrarComisionReembolso,
            bool flagNoCobrarEsEfectivo,
            bool yaHayLineaComisionSinPicking)
        {
            if (!esContraReembolso) return false;
            if (noCobrarComisionReembolso && flagNoCobrarEsEfectivo) return false;
            if (yaHayLineaComisionSinPicking) return false;
            return true;
        }
    }
}
