using NestoAPI.Controllers;
using NestoAPI.Infraestructure.Agencias;
using NestoAPI.Infraestructure.Exceptions;
using NestoAPI.Models;
using NestoAPI.Models.PedidosBase;
using NestoAPI.Models.PedidosVenta;
using NestoAPI.Models.Picking;
using NestoAPI.Models.RecursosHumanos;
using System;
using System.Collections.Generic;
using System.Data.Entity;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using System.Transactions;
using System.Web.Http;
using System.Web.Http.Results;

namespace NestoAPI.Infraestructure.PedidosVenta
{
    /// <summary>
    /// NestoAPI#303: qué hacer en el PUT con una línea existente que está protegida
    /// (picking, albarán, factura...).
    /// </summary>
    public enum TratamientoLineaProtegida
    {
        // La línea es editable con normalidad (pendiente/en curso/presupuesto y sin picking)
        NoEsProtegida,
        // Conservarla tal cual, sin tocarla ni borrarla
        ConservarTalCual,
        // El cliente intenta modificarla o borrarla: rechazar el PUT con error claro
        Rechazar
    }

    public class GestorPedidosVenta
    {
        /// <summary>
        /// NestoAPI#303: decide el tratamiento de una línea existente protegida en el PUT.
        /// - Editable (sin picking y en estado pendiente/en curso/presupuesto): no es protegida.
        /// - Protegida que viene en el payload con la MISMA cantidad: se conserva tal cual
        ///   (comportamiento de siempre: los clientes que mandan el pedido completo no la tocan).
        /// - Protegida en albarán/factura (estado >= 2) que NO viene en el payload: se conserva
        ///   tal cual. La plantilla (Nesto#397) no carga esas líneas, y su ausencia no puede
        ///   interpretarse como borrado.
        /// - Cualquier otro intento (borrarla, cambiarle la cantidad): rechazar con error claro.
        /// </summary>
        public static TratamientoLineaProtegida EvaluarLineaProtegida(bool tienePicking, short estado, bool vieneEnPayload, bool mismaCantidad)
        {
            bool esEditable = !tienePicking &&
                (estado == Constantes.EstadosLineaVenta.PENDIENTE ||
                 estado == Constantes.EstadosLineaVenta.EN_CURSO ||
                 estado == Constantes.EstadosLineaVenta.PRESUPUESTO);
            if (esEditable)
            {
                return TratamientoLineaProtegida.NoEsProtegida;
            }
            if (vieneEnPayload && mismaCantidad)
            {
                return TratamientoLineaProtegida.ConservarTalCual;
            }
            if (!vieneEnPayload && estado >= Constantes.EstadosLineaVenta.ALBARAN)
            {
                return TratamientoLineaProtegida.ConservarTalCual;
            }
            return TratamientoLineaProtegida.Rechazar;
        }

        /// <summary>
        /// NestoAPI#508: ¿el cliente intenta cambiar la fecha de entrega de una línea que ya tiene
        /// picking? Una línea así se conserva tal cual (<see cref="EvaluarLineaProtegida"/>), y hasta
        /// ahora el cambio de fecha se IGNORABA en silencio: el correo salía con la fecha nueva, el
        /// usuario creía que la había cambiado y la línea de portes nacía en la fecha nueva (pedido
        /// 926673, 22/09/26). Hay que rechazarlo con un aviso claro.
        /// Solo cuenta para líneas con picking que aún no están en albarán/factura (las servidas son
        /// historia y algún cliente puede mandarlas con la fecha normalizada). Una fecha sin informar
        /// (default) no es un cambio, y se compara solo el día.
        /// </summary>
        public static bool CambiaFechaEntregaDeLineaConPicking(bool tienePicking, short estado, DateTime fechaBD, DateTime fechaDto)
        {
            if (!tienePicking || estado >= Constantes.EstadosLineaVenta.ALBARAN)
            {
                return false;
            }
            if (fechaDto == default(DateTime))
            {
                return false;
            }
            return fechaDto.Date != fechaBD.Date;
        }

        private readonly IServicioPedidosVenta servicio;
        public GestorPedidosVenta(IServicioPedidosVenta servicio)
        {
            this.servicio = servicio;
        }

        internal string CalcularAlmacen(string usuario, string empresa, int numeroPedido)
        {
            return servicio.CalcularAlmacen(usuario, empresa, numeroPedido);
        }

        // Issue #299: los clientes no envían EstadoProducto; se rellena aquí desde la ficha del
        // producto antes de calcular la base de portes (regla sobre pedido de #211). Si el
        // producto no existe queda null (GestorPortes lo trata como no sobre pedido).
        public void RellenarEstadoProducto(PedidoVentaDTO pedido)
        {
            var estadosLeidos = new Dictionary<string, short?>();
            foreach (var linea in pedido.Lineas.Where(l =>
                l.tipoLinea == Constantes.TiposLineaVenta.PRODUCTO && !string.IsNullOrWhiteSpace(l.Producto)))
            {
                string codigo = linea.Producto.Trim();
                if (!estadosLeidos.TryGetValue(codigo, out short? estado))
                {
                    estado = servicio.LeerProducto(pedido.empresa, linea.Producto)?.Estado;
                    estadosLeidos[codigo] = estado;
                }
                linea.EstadoProducto = estado;
            }
        }
        /// <summary>
        /// Centro de coste de una línea de cuenta contable (6xx/7xx). Sale del vendedor: el que
        /// llega en la llamada o, si no, el de la cabecera guardada (camino del PUT).
        ///
        /// ELMAH 09/09/26: cuando NO hay vendedor en ningún sitio (cliente sin vendedor en la
        /// ficha; ya pasó en junio y hoy Laura lo intentó 4 veces seguidas con una línea de
        /// portes 62400003), el servicio reventaba con "falta el vendedor" y el pedido no entraba.
        /// Y en un POST era inevitable: la cabecera aún no está en la BD, así que preguntar por
        /// número de pedido nunca la encontraba. Dejar la línea sin centro de coste tampoco sirve:
        /// la fórmula de CamposNecesarios (prdComprobarCamposNecesarios, cuentas 620-639) exige
        /// centro de coste, delegación y departamento, y la factura no se podría contabilizar.
        /// Sin vendedor se imputa al centro de coste por defecto, igual que Nesto en Cajas
        /// (Nesto#382). Mismo remedio si el vendedor existe pero no lleva a ningún centro de coste.
        /// </summary>
        internal CentrosCoste CalcularCentroCosteCuentaContable(string empresa, int numeroPedido, string vendedor)
        {
            if (string.IsNullOrWhiteSpace(vendedor))
            {
                vendedor = servicio.LeerCabPedidoVta(empresa, numeroPedido)?.Vendedor;
            }
            CentrosCoste centroCoste = string.IsNullOrWhiteSpace(vendedor)
                ? null
                : servicio.CalcularCentroCoste(empresa, vendedor);
            return centroCoste ?? servicio.LeerCentroCoste(empresa, Constantes.Empresas.CENTRO_COSTE_POR_DEFECTO);
        }

        // NestoAPI#277: vendedor base del pedido = el del DTO o, si no viene, el de la ficha del cliente.
        // Ningún trigger lo rellena, así que hay que garantizarlo para no guardar la cabecera con vendedor NULL.
        internal string ResolverVendedorBase(PedidoVentaDTO pedido)
        {
            return !string.IsNullOrWhiteSpace(pedido.vendedor)
                ? pedido.vendedor.Trim()
                : servicio.LeerVendedorCliente(pedido.empresa, pedido.cliente, pedido.contacto);
        }

        // NestoAPI#277: vendedor de las líneas de cuenta contable (portes/reembolso). Como esas líneas no
        // tienen grupo, se les asigna el vendedor PREDOMINANTE del pedido: se calcula el vendedor de cada
        // línea de producto igual que prdActualizarComisionesPorGrupoProducto (vendedor de su grupo si existe,
        // si no el base) y se coge el más frecuente. Empate → base.
        internal string CalcularVendedorCuentaContable(PedidoVentaDTO pedido)
        {
            string vendedorBase = ResolverVendedorBase(pedido);

            IEnumerable<VendedorGrupoProductoDTO> vendedoresGrupo =
                pedido.VendedoresGrupoProducto != null && pedido.VendedoresGrupoProducto.Any()
                    ? pedido.VendedoresGrupoProducto
                    : servicio.LeerVendedoresClienteGrupo(pedido.empresa, pedido.cliente, pedido.contacto);

            Dictionary<string, string> vendedoresPorGrupo = vendedoresGrupo
                .Where(v => !string.IsNullOrWhiteSpace(v.grupoProducto) && !string.IsNullOrWhiteSpace(v.vendedor))
                .GroupBy(v => v.grupoProducto.Trim())
                .ToDictionary(g => g.Key, g => g.First().vendedor.Trim());

            List<string> gruposLineasProducto = (pedido.Lineas ?? new List<LineaPedidoVentaDTO>())
                .Where(l => l.tipoLinea == Constantes.TiposLineaVenta.PRODUCTO && l.Cantidad > 0 && !string.IsNullOrWhiteSpace(l.Producto))
                .Select(l => !string.IsNullOrWhiteSpace(l.GrupoProducto)
                    ? l.GrupoProducto
                    : servicio.LeerProducto(pedido.empresa, l.Producto)?.Grupo)
                .ToList();

            return CalcularVendedorPredominanteContable(gruposLineasProducto, vendedoresPorGrupo, vendedorBase);
        }

        // Función pura (testeable): dado el grupo de cada línea de producto, los vendedores por grupo y el
        // vendedor base, devuelve el vendedor de línea más frecuente (cada línea = vendedor de su grupo o base).
        // Empate → base. Sin líneas de producto → base.
        internal static string CalcularVendedorPredominanteContable(
            IEnumerable<string> gruposLineasProducto,
            IDictionary<string, string> vendedoresPorGrupo,
            string vendedorBase)
        {
            List<string> vendedoresLinea = gruposLineasProducto
                .Select(grupo =>
                {
                    string g = grupo?.Trim();
                    return g != null && vendedoresPorGrupo.TryGetValue(g, out string vg) && !string.IsNullOrWhiteSpace(vg)
                        ? vg.Trim()
                        : vendedorBase;
                })
                .Where(v => !string.IsNullOrWhiteSpace(v))
                .ToList();

            if (vendedoresLinea.Count == 0)
            {
                return vendedorBase;
            }

            var conteo = vendedoresLinea.GroupBy(v => v).Select(g => new { Vendedor = g.Key, N = g.Count() }).ToList();
            int maxN = conteo.Max(c => c.N);
            List<string> ganadores = conteo.Where(c => c.N == maxN).Select(c => c.Vendedor).ToList();
            return ganadores.Count == 1 ? ganadores[0] : vendedorBase; // empate → base
        }
        internal string CalcularDelegacion(string usuario, string empresa, int numeroPedido)
        {
            return servicio.CalcularDelegacion(usuario, empresa, numeroPedido);
        }
        internal string CalcularFormaVenta(string usuario, string empresa, int numeroPedido)
        {
            return servicio.CalcularFormaVenta(usuario, empresa, numeroPedido);
        }
        internal void CalcularDescuentoTodasLasLineas(List<LinPedidoVta> lineas, decimal descuento)
        {
            foreach (LinPedidoVta linea in lineas)
            {
                linea.Descuento = descuento;
                CalcularImportesLinea(linea);
            }
        }

        /// <summary>
        /// Recalcula los importes (IVA, RE, Total) de todas las líneas de un pedido.
        /// Útil cuando se cambia la empresa del pedido y hay que recalcular con los ParámetrosIVA de la nueva empresa.
        /// </summary>
        /// <param name="pedido">Pedido cuyas líneas se recalcularán</param>
        public void RecalcularImportesLineasPedido(CabPedidoVta pedido)
        {
            if (pedido == null)
                throw new ArgumentNullException(nameof(pedido));

            if (pedido.LinPedidoVtas == null || !pedido.LinPedidoVtas.Any())
                return; // No hay líneas que recalcular

            string iva = pedido.IVA;

            foreach (var linea in pedido.LinPedidoVtas)
            {
                CalcularImportesLinea(linea, iva);
            }
        }

        /// <summary>
        /// Parte una línea en dos: la original se queda con <paramref name="cantidad"/> y la nueva (añadida al contexto) con
        /// el resto, las dos con sus importes recalculados. Null si no queda nada que partir. Es el único sitio que parte
        /// líneas: lo usan el picking (GeneradorPendientes) y la salida de Ariadna al quitar lo que falta (NestoAPI#556).
        /// </summary>
        public LinPedidoVta DividirLinea(NVEntities db, LinPedidoVta linea, short cantidad)
        {
            if (linea.Cantidad <= cantidad)
            {
                return null; // no podemos dejar una cantidad mayor de la que ya hay
            }

            LinPedidoVta lineaNueva = (LinPedidoVta)db.Entry(linea).CurrentValues.ToObject();
            lineaNueva.Cantidad -= cantidad;
            CalcularImportesLinea(lineaNueva);
            _ = db.LinPedidoVtas.Add(lineaNueva);

            linea.Cantidad = cantidad;
            CalcularImportesLinea(linea);

            return lineaNueva;
        }

        // Si pongo public, lo confunde con el método POST, porque solo llevan un parámetro
        public void CalcularImportesLinea(LinPedidoVta linea)
        {
            string iva = servicio.LeerCabPedidoVta(linea.Empresa, linea.Número).IVA;
            CalcularImportesLinea(linea, iva);
        }
        public void CalcularImportesLinea(LinPedidoVta linea, string iva)
        {
            decimal baseImponible, bruto, importeDescuento, importeIVA, importeRE, sumaDescuentos, porcentajeRE;
            byte porcentajeIVA;
            ParametroIVA parametroIva;

            // Cálculo coherente con el SP prdCrearFacturaVta (Issue #242/#243)
            //
            // IMPORTANTE (29/12/25):
            // 1. Redondear Precio a 4 decimales PRIMERO (precisión del tipo money en SQL Server)
            //    Si no, cuando SQL Server redondea Precio y Bruto independientemente,
            //    la restricción CK_LinPedidoVta_5 ([bruto]=[precio]*[cantidad]) falla.
            // 2. Calcular Bruto = Cantidad * Precio_redondeado (sin redondear Bruto)
            //
            // CLAVE PARA EL ASIENTO CONTABLE (02/12/25):
            // El SP construye el asiento usando:
            //   - HABER Ventas (700): SUM(ROUND(Bruto, 2))
            //   - DEBE Descuentos (665): SUM(ROUND(Bruto * Dto, 2))
            //   - La diferencia debe coincidir con SUM(BaseImponible)
            //
            // Por tanto, BaseImponible debe calcularse como:
            //   BaseImponible = ROUND(Bruto, 2) - ROUND(Bruto * SumaDescuentos, 2)
            // Y NO como:
            //   BaseImponible = Bruto - ROUND(Bruto * SumaDescuentos, 2)  <-- INCORRECTO
            //
            // La diferencia (ej: 67.4325 vs 67.43) se acumula y descuadra el asiento.
            linea.Precio = RoundingHelper.Round(linea.Precio ?? 0, 4);
            bruto = (decimal)(linea.Cantidad * linea.Precio);
            if (linea.Aplicar_Dto)
            {
                sumaDescuentos = 1 - ((1 - linea.DescuentoCliente) * (1 - linea.DescuentoProducto) * (1 - linea.Descuento) * (1 - linea.DescuentoPP));
            }
            else
            {
                linea.DescuentoProducto = 0;
                sumaDescuentos = 1 - ((1 - linea.Descuento) * (1 - linea.DescuentoPP));
            }
            // Redondear ImporteDto a 2 decimales ANTES de restar (coherente con SP)
            importeDescuento = RoundingHelper.DosDecimalesRound(bruto * sumaDescuentos);
            // CLAVE: Usar ROUND(Bruto, 2) para que cuadre con el asiento contable del SP
            baseImponible = RoundingHelper.DosDecimalesRound(bruto) - importeDescuento;
            if (!string.IsNullOrWhiteSpace(iva))
            {
                parametroIva = servicio.LeerParametroIVA(linea.Empresa, iva, linea.IVA);
                porcentajeIVA = parametroIva != null ? (byte)parametroIva.C__IVA : (byte)0;
                porcentajeRE = parametroIva != null ? (decimal)parametroIva.C__RE / 100 : 0;
                importeIVA = baseImponible * porcentajeIVA / 100;
                importeRE = baseImponible * porcentajeRE;
            }
            else
            {
                porcentajeIVA = 0;
                porcentajeRE = 0;
                importeIVA = 0;
                importeRE = 0;
            }

            // Ponemos los valores en la línea
            linea.Bruto = bruto;
            linea.Base_Imponible = baseImponible;
            linea.Total = baseImponible + importeIVA + importeRE;
            linea.PorcentajeIVA = porcentajeIVA;
            linea.PorcentajeRE = porcentajeRE;
            linea.SumaDescuentos = sumaDescuentos;
            linea.ImporteDto = importeDescuento;
            linea.ImporteIVA = importeIVA;
            linea.ImporteRE = importeRE;
        }
        /// <summary>
        /// Código del error (400) al guardar un pedido con una línea de un producto que no existe en la empresa.
        /// </summary>
        public const string CODIGO_PRODUCTO_NO_EXISTE = "PRODUCTO_NO_EXISTE";

        /// <summary>
        /// La ficha del producto de una línea; si no existe en la empresa, NestoBusinessException (400) «El producto X no
        /// existe.» en vez de la NullReferenceException (500) de usar la ficha nula (Issue #280; ELMAH 13/10/26, PUT de
        /// NestoApp). Todos los caminos de CrearLineaVta pasan por aquí.
        /// </summary>
        private Producto LeerProductoQueExiste(string empresa, string numeroProducto)
        {
            Producto producto = servicio.LeerProducto(empresa, numeroProducto);
            if (producto == null)
            {
                throw new NestoBusinessException($"El producto {numeroProducto?.Trim()} no existe.",
                    new ErrorContext { ErrorCode = CODIGO_PRODUCTO_NO_EXISTE, Empresa = empresa?.Trim() });
            }
            return producto;
        }

        public LinPedidoVta CrearLineaVta(string empresa, int numeroPedido, byte tipoLinea, string producto, short cantidad, decimal precio, string usuario)
        {
            string delegacion = CalcularDelegacion(usuario, empresa, numeroPedido);
            string almacen = CalcularAlmacen(usuario, empresa, numeroPedido);
            string formaVenta = CalcularFormaVenta(usuario, empresa, numeroPedido);

            string texto;
            switch (tipoLinea)
            {
                case Constantes.TiposLineaVenta.CUENTA_CONTABLE:
                    texto = servicio.LeerPlanCuenta(empresa, producto).Concepto;
                    texto = texto.Substring(0, 50);
                    break;
                case Constantes.TiposLineaVenta.PRODUCTO:
                    texto = LeerProductoQueExiste(empresa, producto).Nombre;
                    break;
                case Constantes.TiposLineaVenta.INMOVILIZADO:
                    texto = servicio.LeerInmovilizado(empresa, producto).Descripción;
                    break;
                default:
                    texto = string.Empty;
                    break;
            }

            LineaPedidoVentaDTO linea = new LineaPedidoVentaDTO
            {
                tipoLinea = tipoLinea,
                estado = Constantes.EstadosLineaVenta.EN_CURSO,
                Producto = producto,
                texto = texto,
                Cantidad = cantidad,
                PrecioUnitario = precio,
                delegacion = delegacion,
                formaVenta = formaVenta,
                almacen = almacen,
                usuario = string.IsNullOrWhiteSpace(usuario) ? System.Environment.UserDomainName + "\\" + System.Environment.UserName : System.Environment.UserDomainName + "\\" + usuario
            };
            return CrearLineaVta(linea, empresa, numeroPedido);
        }
        public LinPedidoVta CrearLineaVta(LineaPedidoVentaDTO linea, string empresa, int numeroPedido)
        {
            return CrearLineaVta(linea, empresa, numeroPedido, null);
        }
        // NestoAPI#277: overload que permite forzar el vendedor de la línea (p. ej. el predominante para las
        // líneas de cuenta contable). Si vendedorContable es null se usa el de la cabecera (comportamiento previo).
        public LinPedidoVta CrearLineaVta(LineaPedidoVentaDTO linea, string empresa, int numeroPedido, string vendedorContable)
        {
            // Si hubiese en dos empresas el mismo pedido, va a dar error
            CabPedidoVta pedido = servicio.LeerCabPedidoVta(empresa, numeroPedido);
            return CrearLineaVta(linea, empresa, pedido, pedido.IVA, vendedorContable);
        }

        /// <summary>
        /// NestoAPI#718: la línea nueva de un PUT, con el IVA que la cabecera tiene en ESE guardado (<paramref name="ivaCabecera"/>),
        /// no con el que lee <see cref="IServicioPedidosVenta.LeerCabPedidoVta"/>, que va por otro contexto y ve la cabecera como
        /// estaba en la BD antes del PUT. Al pasar un pedido a «sin IVA» (Cambiar IVA de la plantilla → se factura por Global) el
        /// PUT dejaba las líneas que ya tenía a 0 % y creaba las nuevas al 21 % (928370, 929262): el reembolso salió mal.
        /// La empresa es la del pedido (la de sus líneas), no la que mande el cliente.
        /// </summary>
        public LinPedidoVta CrearLineaVtaConIvaCabecera(LineaPedidoVentaDTO linea, string empresa, int numeroPedido, string vendedorContable, string ivaCabecera)
        {
            CabPedidoVta pedido = servicio.LeerCabPedidoVta(empresa, numeroPedido);
            return CrearLineaVta(linea, empresa, pedido, ivaCabecera, vendedorContable);
        }

        /// <summary>Con la cabecera en la mano (incidencia 1790: la del pedido de los portes, que aún no está guardada).</summary>
        internal LinPedidoVta CrearLineaVta(LineaPedidoVentaDTO linea, string empresa, CabPedidoVta pedido, string ivaCabecera, string vendedorContable)
        {
            PlazoPago plazo = servicio.LeerPlazosPago(pedido.Empresa, pedido.PlazosPago);
            if (ivaCabecera != null && linea.tipoLinea == Constantes.TiposLineaVenta.PRODUCTO)
            {
                // ELMAH 13/10/26 (Inaki, NestoApp, PUT): con un producto que no existe, NullReferenceException aquí.
                Producto producto = LeerProductoQueExiste(empresa, linea.Producto);
                linea.iva = producto.IVA_Repercutido;
            }
            else if (ivaCabecera != null && linea.tipoLinea == Constantes.TiposLineaVenta.CUENTA_CONTABLE)
            {
                // ELMAH 26/11/26 (Laura, Nesto, PUT): con una cuenta que no existe, NullReferenceException aquí.
                PlanCuenta cuenta = servicio.LeerPlanCuenta(empresa, linea.Producto);
                if (cuenta == null)
                {
                    throw new NestoBusinessException($"La cuenta contable {linea.Producto?.Trim()} no existe: revise la línea «{linea.texto?.Trim()}».",
                        new ErrorContext { ErrorCode = CODIGO_PRODUCTO_NO_EXISTE, Empresa = empresa?.Trim() });
                }
                linea.iva = cuenta.IVA;
            }
            string vendedor = string.IsNullOrWhiteSpace(vendedorContable) ? pedido.Vendedor : vendedorContable;
            return CrearLineaVta(linea, pedido.Número, pedido.Empresa, ivaCabecera, plazo, pedido.Nº_Cliente, pedido.Contacto, pedido.Ruta, vendedor, pedido.Usuario);
        }
        public LinPedidoVta CrearLineaVta(LineaPedidoVentaDTO linea, int numeroPedido, string empresa, string iva, PlazoPago plazoPago, string cliente, string contacto)
        {
            CabPedidoVta pedido = servicio.LeerCabPedidoVta(empresa, numeroPedido);
            return CrearLineaVta(linea, numeroPedido, empresa, iva, plazoPago, cliente, contacto, pedido.Ruta, pedido.Vendedor, pedido.Usuario);
        }
        // NestoAPI#249: usuarioPedido = quien mete el pedido; decide el grupo comisionable de los
        // productos marcados. Con null no se convierte nada (queda el grupo de la ficha).
        public LinPedidoVta CrearLineaVta(LineaPedidoVentaDTO linea, int numeroPedido, string empresa, string iva, PlazoPago plazoPago, string cliente, string contacto, string ruta, string vendedor, string usuarioPedido = null)
        {
            // NestoAPI#580: una línea solo llega a albarán o factura por prdCrearAlbaránVta y
            // prdCrearFacturaVta, que le ponen el número. Insertarla ya en ese estado la dejaría sin
            // albarán y se podría facturar sin él (pedido 926291). Es un fallo del programa, no del
            // usuario: excepción de las que van a ELMAH. La BD lo impide además con
            // CK_LinPedidoVta_AlbaranYFacturaExigenNumeroAlbaran.
            if (linea.estado >= Constantes.EstadosLineaVenta.ALBARAN)
            {
                throw new InvalidOperationException(
                    $"No se puede crear la línea {linea.Producto?.Trim()} del pedido {numeroPedido} en estado {linea.estado}: " +
                    "una línea solo pasa a albarán o factura al crear el albarán o la factura");
            }

            string tipoExclusiva, grupo, subGrupo, familia;
            decimal coste, precioTarifa;
            short estadoProducto;
            CentrosCoste centroCoste = null;

            // Calculamos las variables que se pueden corresponden a la cabecera
            decimal descuentoCliente, descuentoPP;
            DescuentosCliente dtoCliente = servicio.LeerDescuentoCliente(empresa, cliente, contacto);
            descuentoCliente = dtoCliente != null ? dtoCliente.Descuento : 0;
            descuentoPP = plazoPago.DtoProntoPago;

            switch (linea.tipoLinea)
            {

                case Constantes.TiposLineaVenta.PRODUCTO:
                    // NestoAPI#361: los tres casos de abajo son de NEGOCIO (el usuario ha pedido
                    // algo que no se puede), no fallos del sistema: 400 con mensaje accionable y
                    // fuera de ELMAH, donde tapaban los errores de verdad. El de cantidad 0 salía
                    // a diario desde la plantilla de venta.
                    if (linea.Cantidad == 0)
                    {
                        throw new NestoBusinessException("No se pueden crear líneas de producto con cantidad 0");
                    }
                    // Issue #280: LeerProducto usa SingleOrDefault → null si el producto no existe en
                    // la empresa (código inexistente, descatalogado, empresa equivocada). Sin el guard,
                    // producto.Estado lanzaba una NullReferenceException opaca en vez de un mensaje útil.
                    Producto producto = LeerProductoQueExiste(empresa, linea.Producto);
                    if (producto.Estado < Constantes.Productos.ESTADO_NO_SOBRE_PEDIDO)
                    {
                        throw new NestoBusinessException($"El producto {producto.Número.Trim()} ({producto.Nombre?.Trim()}) está en un estado nulo ({producto.Estado})");
                    }
                    precioTarifa = (decimal)producto.PVP;
                    coste = (decimal)producto.PrecioMedio;
                    // NestoAPI#249: los productos marcados pueden comisionar por otro grupo según
                    // quién mete el pedido (guantes COS/PEL). Para el resto, el de la ficha.
                    // NestoAPI#319: al convertir el grupo, el subgrupo también se resuelve (el de la
                    // ficha puede no existir bajo el grupo convertido y rompería la FK al guardar).
                    GrupoSubgrupoLinea grupoLinea = ResolverGrupoProducto(producto, empresa, cliente, contacto, vendedor, usuarioPedido);
                    grupo = grupoLinea.Grupo;
                    subGrupo = grupoLinea.SubGrupo;
                    familia = producto.Familia;
                    _ = producto.IVA_Repercutido; // ¿Se usa? Ojo, que puede venir el IVA nulo y estar bien
                    estadoProducto = (short)producto.Estado;
                    break;

                case Constantes.TiposLineaVenta.CUENTA_CONTABLE:
                    precioTarifa = 0;
                    coste = 0;
                    grupo = null;
                    subGrupo = null;
                    familia = null;
                    _ = servicio.LeerEmpresa(empresa).TipoIvaDefecto;
                    estadoProducto = 0;
                    if (linea.Producto.Substring(0, 1) == "6" || linea.Producto.Substring(0, 1) == "7")
                    {
                        centroCoste = CalcularCentroCosteCuentaContable(empresa, numeroPedido, vendedor);
                    }
                    break;

                case Constantes.TiposLineaVenta.INMOVILIZADO:
                    precioTarifa = 0;
                    coste = 0;
                    familia = null;
                    _ = servicio.LeerEmpresa(empresa).TipoIvaDefecto;
                    estadoProducto = 0;
                    // NestoAPI#352 (parte 2, 20/08/26): la línea de inmovilizado comisiona por el
                    // grupo que elige QUIEN mete el pedido (Nesto lo pregunta al guardar). Antes
                    // caía en la rama default y se guardaba sin Grupo: no comisionaba, en
                    // silencio. Regla de la casa (#319): la comisión toca el bolsillo de un
                    // compañero — mejor error claro y accionable que comisionar mal (o no
                    // comisionar) sin avisar. El subgrupo se resuelve con la convención del
                    // grupo (código = grupo, o el primero) para no romper la FK de LinPedidoVta.
                    if (string.IsNullOrWhiteSpace(linea.GrupoProducto))
                    {
                        throw new Exception("La línea de inmovilizado necesita el grupo por el que comisiona " +
                            "(GrupoProducto). Desde Nesto se pregunta al guardar el pedido; si no te lo " +
                            "pregunta, actualiza Nesto.");
                    }
                    grupo = linea.GrupoProducto.Trim();
                    subGrupo = servicio.LeerSubGrupoParaGrupo(empresa, grupo);
                    if (string.IsNullOrWhiteSpace(subGrupo))
                    {
                        throw new Exception($"El grupo '{grupo}' de la línea de inmovilizado no existe o no " +
                            "tiene ningún subgrupo en SubGruposProducto: no se puede crear la línea.");
                    }
                    break;

                default:
                    precioTarifa = 0;
                    coste = 0;
                    grupo = null;
                    subGrupo = null;
                    familia = null;
                    _ = servicio.LeerEmpresa(empresa).TipoIvaDefecto;
                    estadoProducto = 0;
                    break;
            }


            // Posiblemente este if se pueda refactorizar con el switch de arriba, pero hay que comprobarlo bien primero
            tipoExclusiva = linea.tipoLinea == Constantes.TiposLineaVenta.PRODUCTO ? servicio.LeerTipoExclusiva(empresa, linea.Producto) : null;

            // Calculamos los valores que nos falten
            // esto habría que refactorizarlo para que solo lo lea una vez por pedido
            if (linea.almacen == null)
            {
                linea.almacen = CalcularAlmacen(linea.usuario, empresa, numeroPedido);
            }

            if (linea.formaVenta == null)
            {
                linea.formaVenta = CalcularFormaVenta(linea.usuario, empresa, numeroPedido);
            }

            if (linea.delegacion == null)
            {
                linea.delegacion = CalcularDelegacion(linea.usuario, empresa, numeroPedido);
            }


            LinPedidoVta lineaNueva = new LinPedidoVta
            {
                Estado = linea.estado,
                TipoLinea = linea.tipoLinea,
                Producto = linea.Producto,
                Texto = TruncarTexto(linea.texto), // 50 es la longitud del campo; NestoAPI#352: null-safe
                Cantidad = (short)linea.Cantidad,
                Fecha_Entrega = FechaEntregaAjustada(linea.fechaEntrega.Date, ruta, linea.almacen, CodigoPostalSiRutaInterna(empresa, cliente, contacto, ruta), empresa, cliente, contacto),
                Precio = linea.PrecioUnitario,
                PrecioTarifa = precioTarifa,
                Coste = coste,
                Descuento = linea.DescuentoLinea,
                DescuentoProducto = linea.DescuentoProducto,
                Aplicar_Dto = linea.AplicarDescuento,
                // Issue #45 / NestoAPI#98: VistoBueno siempre true (una línea sin visto bueno no se
                // factura y en las tiendas el cliente está esperando la factura). Estaba solo en el
                // POST y al AMPLIAR un pedido (PUT, líneas nuevas) Nesto las mandaba a false: 921722
                // (ALC, 01/09/26) se quedó con 3 líneas sin poder facturar. Aquí lo cubren todos los caminos.
                VtoBueno = true,
                Usuario = linea.usuario,
                Almacén = linea.almacen,
                IVA = linea.iva,
                Grupo = grupo,
                Empresa = empresa,
                Número = numeroPedido,
                Nº_Cliente = cliente,
                Contacto = contacto,
                DescuentoCliente = descuentoCliente,
                DescuentoPP = descuentoPP,
                Delegación = linea.delegacion,
                Forma_Venta = linea.formaVenta,
                SubGrupo = subGrupo,
                Familia = familia,
                TipoExclusiva = tipoExclusiva,
                Picking = 0,
                NºOferta = linea.oferta,
                BlancoParaBorrar = "NestoAPI",
                LineaParcial = linea.tipoLinea != Constantes.TiposLineaVenta.PRODUCTO || !EsSobrePedido(linea.Producto, (short)linea.Cantidad),
                EstadoProducto = estadoProducto,
                CentroCoste = centroCoste?.Número,
                Departamento = centroCoste?.Departamento
            };
            /*
            Nota sobre LineaParcial: aunque siga llamándos el campo línea parcial, por retrocompatibidad, en realidad
            ya nada tiene que ver con que se quede una parte de la línea sin entregar, sino que ahora indica si tiene
            que salir aunque no llegue al mínimo. De este modo, todo lo que sea estado 0, por ejemplo, sale siempre, por 
            lo que la línea parcial siempre será cero (no es sobre pedido).
            */

            CalcularImportesLinea(lineaNueva, iva);

            return lineaNueva;
        }

        private bool EsSobrePedido(string producto, short cantidad)
        {
            return servicio.EsSobrePedido(producto, cantidad);
        }

        // NestoAPI#352: una línea de inmovilizado (tipoLinea 3) cae en la rama default del switch y
        // suele llegar con texto null (el cliente no lo manda); el inicializador reventaba con
        // NullReferenceException en linea.texto.Length. El campo Texto es varchar(50) y no admite
        // null semánticamente, así que un texto ausente se guarda como cadena vacía.
        internal static string TruncarTexto(string texto)
        {
            if (string.IsNullOrEmpty(texto))
            {
                return string.Empty;
            }
            return texto.Length > 50 ? texto.Substring(0, 50) : texto;
        }

        // NestoAPI#319: grupo y subgrupo de una línea, resueltos JUNTOS (la FK de LinPedidoVta exige
        // que la combinación exista en SubGruposProducto).
        internal class GrupoSubgrupoLinea
        {
            public string Grupo { get; set; }
            public string SubGrupo { get; set; }
        }

        // NestoAPI#249: grupo de la línea de un producto. Para los NO marcados (lo normal) devuelve el
        // de la ficha con una sola consulta extra (los grupos alternativos). Para los marcados resuelve
        // con la regla de GestorComisiones.ResolverGrupoComisionable a partir de los vendedores por
        // grupo de la ficha del cliente (mismo origen que usa prdActualizarComisionesPorGrupoProducto).
        // NestoAPI#319 (caso real pedido 922572, producto 25720 PEL/DES -> ACC): al convertir el grupo,
        // el subgrupo de la ficha NO viaja con él — los subgrupos son independientes por grupo (que
        // COS/107 y PEL/107 compartan código no significa nada), y arrastrarlo rompía
        // FK_LinPedidoVta_SubGruposProducto (el pedido no se podía guardar). Decisión de Carlos
        // (17/07/26): la línea convertida lleva SIEMPRE un subgrupo YA EXISTENTE del grupo convertido
        // (jamás se crean subgrupos): el por defecto por convención (código = grupo: PEL/PEL,
        // ACC/ACC...) o, si no existe, el primero del grupo. Solo si el grupo no tiene NINGÚN
        // subgrupo (no debería pasar): ERROR claro y bloqueante — la comisión toca el bolsillo de un
        // compañero y NUNCA debe salir por el grupo equivocado en silencio (regla de Carlos: mejor
        // que falle y arreglarlo que comisionar mal).
        internal GrupoSubgrupoLinea ResolverGrupoProducto(Producto producto, string empresa, string cliente, string contacto, string vendedorCabecera, string usuarioPedido)
        {
            string grupoFicha = producto.Grupo;
            string subGrupoFicha = producto.SubGrupo;
            GrupoSubgrupoLinea ficha = new GrupoSubgrupoLinea { Grupo = grupoFicha, SubGrupo = subGrupoFicha };
            if (string.IsNullOrWhiteSpace(usuarioPedido))
            {
                return ficha;
            }

            List<string> gruposAlternativos = servicio.LeerGruposComisionablesAlternativos(empresa, producto.Número);
            if (gruposAlternativos == null || gruposAlternativos.Count == 0)
            {
                return ficha;
            }

            string vendedorUsuario = servicio.LeerVendedorDeUsuario(empresa, usuarioPedido);
            if (string.IsNullOrWhiteSpace(vendedorUsuario))
            {
                return ficha;
            }

            Dictionary<string, string> vendedoresPorGrupo = (servicio.LeerVendedoresClienteGrupo(empresa, cliente, contacto) ?? new List<VendedorGrupoProductoDTO>())
                .Where(v => !string.IsNullOrWhiteSpace(v.grupoProducto))
                .GroupBy(v => v.grupoProducto.Trim())
                .ToDictionary(g => g.Key, g => g.First().vendedor);

            string grupoResuelto = GestorComisiones.ResolverGrupoComisionable(grupoFicha, gruposAlternativos, vendedoresPorGrupo, vendedorCabecera, vendedorUsuario);

            if (string.IsNullOrWhiteSpace(grupoResuelto) || grupoResuelto.Trim() == grupoFicha?.Trim())
            {
                return ficha; // sin conversión: grupo y subgrupo de la ficha, como siempre
            }

            string subGrupoConvertido = servicio.LeerSubGrupoParaGrupo(empresa, grupoResuelto);
            if (string.IsNullOrWhiteSpace(subGrupoConvertido))
            {
                // La comisión NUNCA debe salir por el grupo equivocado en silencio: error claro
                // (accionable) en vez de comisionar por la ficha o romper con la FK críptica.
                throw new Exception(
                    $"El producto {producto.Número?.Trim()} comisiona por el grupo {grupoResuelto.Trim()} " +
                    $"pero ese grupo no tiene ningún subgrupo en SubGruposProducto: no se puede crear la línea. " +
                    "Crea un subgrupo para ese grupo o corrige el marcado del producto en ProductosGruposComisionablesAlternativos.");
            }

            return new GrupoSubgrupoLinea { Grupo = grupoResuelto, SubGrupo = subGrupoConvertido };
        }

        // A la hora de corte del picking (HoraCortePicking, 11:00 por defecto) se cierra la ruta y los pedidos que se metan son ya para el día siguiente
        internal DateTime FechaEntregaAjustada(DateTime fecha, string ruta, string almacen = "")
        {
            return FechaEntregaAjustada(fecha, ruta, almacen, (string)null);
        }

        /// <summary>
        /// NestoAPI#764: con el código postal de entrega. Si el pedido va por ruta interna y ese código postal tiene día de
        /// reparto (<see cref="DiasRepartoCodigosPostales.DiaRutaInterna"/>), el próximo día de su ruta; si no, como siempre.
        /// </summary>
        internal DateTime FechaEntregaAjustada(DateTime fecha, string ruta, string almacen, string codigoPostal)
        {
            return FechaEntregaAjustadaConCodigoPostal(fecha, ruta, almacen, codigoPostal);
        }

        /// <summary>
        /// NestoAPI#799: con el cliente y contacto del pedido: si el contacto tiene excepción de día de reparto
        /// (<see cref="DiasRepartoClientes"/>), manda sobre la de su código postal.
        /// </summary>
        internal DateTime FechaEntregaAjustada(DateTime fecha, string ruta, string almacen, string codigoPostal, string empresa, string cliente, string contacto)
        {
            return FechaEntregaAjustadaConCodigoPostal(fecha, ruta, almacen, codigoPostal, empresa, cliente, contacto);
        }

        /// <summary>
        /// Nesto#588: lo mismo que <see cref="FechaEntregaAjustada(DateTime, string, string, string)"/> (no usa nada del gestor),
        /// estático para que lo usen también quienes no tienen gestor (<see cref="FechasFuturasPedido"/>, al leer un pedido).
        /// </summary>
        internal static DateTime FechaEntregaAjustadaConCodigoPostal(DateTime fecha, string ruta, string almacen, string codigoPostal,
            string empresa = null, string cliente = null, string contacto = null)
        {
            TimeSpan horaCortePicking = Models.Picking.HoraCortePicking.Leer(Constantes.Empresas.EMPRESA_POR_DEFECTO);
            // NestoAPI#799: la excepción del contacto (si se conoce) manda sobre el código postal
            DayOfWeek? diaRutaInterna = DiasRepartoCodigosPostales.DiaRutaInterna(ruta, codigoPostal, empresa, cliente, contacto);
            // Mientras el picking automático de las 9 esté apagado, el picking real de la ruta interna es el de las 11 (el de
            // siempre): si se cortara a las 9, un pedido del día de su ruta grabado entre las 9 y las 11 se iría a la semana siguiente.
            TimeSpan horaCorteRutaInterna = diaRutaInterna.HasValue && PickingRutasInternasEncendido() ? CalendarioRutasDia.HORA_CORTE : horaCortePicking;
            return FechaEntregaAjustada(fecha, ruta, almacen, DateTime.Now, horaCortePicking, GestorFestivos.EsFestivo, diaRutaInterna, horaCorteRutaInterna);
        }

        /// <summary>NestoAPI#764: ¿está encendido el picking automático de las rutas internas (el de las 9)? Hook para los tests.</summary>
        internal static Func<bool> PickingRutasInternasEncendido { get; set; } = () => Picking.PickingRutasInternasJobsService.CrearPorDefecto().EstaEncendido();

        /// <summary>
        /// NestoAPI#764: el código postal de entrega del pedido SOLO si su ruta es interna (si no, no hace falta y no se lee).
        /// Uno por cliente y contacto en la vida del gestor (es por petición).
        /// </summary>
        internal string CodigoPostalSiRutaInterna(string empresa, string cliente, string contacto, string ruta)
        {
            if (string.IsNullOrWhiteSpace(cliente) || !DiasRepartoCodigosPostales.PuedeTenerDia(ruta))
            {
                return null;
            }
            string clave = $"{empresa?.Trim()}|{cliente.Trim()}|{contacto?.Trim()}";
            if (!codigosPostalesLeidos.TryGetValue(clave, out string codigoPostal))
            {
                try
                {
                    codigoPostal = servicio.LeerCodigoPostalEntrega(empresa, cliente, contacto);
                }
                catch (Exception ex)
                {
                    // Sin código postal, la fecha de siempre: nunca se deja de grabar un pedido por esto.
                    ElmahHelper.Log(new Exception($"NestoAPI#764: no se ha podido leer el código postal del cliente {cliente?.Trim()}/{contacto?.Trim()}: {ex.Message}", ex));
                    codigoPostal = null;
                }
                codigosPostalesLeidos[clave] = codigoPostal;
            }
            return codigoPostal;
        }

        private readonly Dictionary<string, string> codigosPostalesLeidos = new Dictionary<string, string>();

        /// <summary>NestoAPI#764: desde aquí, una fecha de entrega es de retención (2099...): no se mueve al día de la ruta.</summary>
        internal static readonly DateTime FECHA_RETENCION = new DateTime(2099, 1, 1);

        /// <summary>
        /// NestoAPI#606: la misma regla, sin reloj ni BD (el instante, la hora de corte y los festivos como dato), para que
        /// la calculadora de la fecha de entrega a la agencia use EXACTAMENTE la regla de la fecha mínima de los pedidos.
        /// </summary>
        internal static DateTime FechaEntregaAjustada(DateTime fecha, string ruta, string almacen, DateTime ahora, TimeSpan horaCorte,
            Func<DateTime, string, bool> esFestivo)
        {
            return FechaEntregaAjustada(fecha, ruta, almacen, ahora, horaCorte, esFestivo, null);
        }

        /// <param name="diaRutaInterna">NestoAPI#764: el día de reparto del pedido por nuestra ruta
        /// (<see cref="DiasRepartoCodigosPostales.DiaRutaInterna"/>); null = sin día, como siempre. Con día, desde Algete: el
        /// próximo día de su ruta (<see cref="CalendarioRutasDia"/>, corte a las 9:00, festivos de Algete); las fechas de
        /// retención (2099...) no se mueven. NestoAPI#841: las rutas propias (con día o sin él) tampoco salen un día sin reparto propio
        /// (<see cref="GestorFestivos.EsFestivoRepartoPropio(DateTime, Func{DateTime, string, bool})"/>).</param>
        /// <param name="horaCorteRutaInterna">La hora de corte del día de la ruta interna: <see cref="CalendarioRutasDia.HORA_CORTE"/> (9:00) con el
        /// picking automático de rutas internas encendido; apagado, la del picking de siempre (11:00). Null = 9:00.</param>
        internal static DateTime FechaEntregaAjustada(DateTime fecha, string ruta, string almacen, DateTime ahora, TimeSpan horaCorte,
            Func<DateTime, string, bool> esFestivo, DayOfWeek? diaRutaInterna, TimeSpan? horaCorteRutaInterna = null)
        {
            fecha = new DateTime(fecha.Year, fecha.Month, fecha.Day);
            if (string.IsNullOrEmpty(almacen))
            {
                almacen = Constantes.Almacenes.ALGETE;
            }
            DateTime hoy = ahora.Date;
            DateTime fechaMinima;

            if (diaRutaInterna.HasValue && almacen == Constantes.Almacenes.ALGETE && fecha < FECHA_RETENCION)
            {
                return CalendarioRutasDia.ProximoDiaReparto(diaRutaInterna.Value, fecha, ahora, horaCorteRutaInterna ?? CalendarioRutasDia.HORA_CORTE,
                    d => GestorFestivos.EsFestivoRepartoPropio(d, esFestivo));
            }

            if (ruta != Constantes.Pedidos.RUTA_GLOVO && GestorImportesMinimos.esRutaConPortes(ruta) && almacen == Constantes.Almacenes.ALGETE)
            {
                var diaActual = hoy.DayOfWeek;
                var diasSiguienteRuta = (diaActual == DayOfWeek.Friday) ? 3 : (diaActual == DayOfWeek.Saturday) ? 2 : 1;
                fechaMinima = ahora.TimeOfDay < horaCorte ? hoy : hoy.AddDays(diasSiguienteRuta);
            }
            else
            {
                fechaMinima = hoy;
            }

            var fechaDevolver = fechaMinima < fecha ? fecha : fechaMinima;

            // NestoAPI#841: por nuestra ruta (AT/16) desde Algete, tampoco un día sin reparto propio (el picking es el día del reparto)
            bool porNuestraRuta = almacen == Constantes.Almacenes.ALGETE && fecha < FECHA_RETENCION
                && NestoAPI.Models.Facturas.RutasPropiasConfiguradas.Contiene(ruta);
            while (porNuestraRuta ? GestorFestivos.EsFestivoRepartoPropio(fechaDevolver, esFestivo) : esFestivo(fechaDevolver, almacen))
            {
                fechaDevolver = fechaDevolver.AddDays(1);
            }

            return fechaDevolver;
        }

        /// <summary>
        /// La cabecera del DTO. Tolera los pedidos vacíos que se quedan a medio crear (sin cliente, contacto ni
        /// plazos): abrirlos tumbaba GetPedidoVenta con un NullReferenceException (ELMAH 23/09/26, pedido 926861).
        /// </summary>
        internal static PedidoVentaDTO CrearCabeceraDTO(CabPedidoVta cab)
        {
            return new PedidoVentaDTO
            {
                empresa = cab.Empresa?.Trim(),
                numero = cab.Número,
                cliente = cab.Nº_Cliente?.Trim(),
                contacto = cab.Contacto?.Trim(),
                fecha = cab.Fecha,
                formaPago = cab.Forma_Pago,
                plazosPago = cab.PlazosPago?.Trim(),
                primerVencimiento = cab.Primer_Vencimiento,
                iva = cab.IVA,
                vendedor = cab.Vendedor,
                comentarios = cab.Comentarios,
                comentarioPicking = cab.ComentarioPicking,
                avisarConImporteAlCogerPicking = cab.AvisarConImporteAlCogerPicking,
                periodoFacturacion = cab.Periodo_Facturacion,
                ruta = cab.Ruta,
                serie = cab.Serie,
                // Nesto#494: el CCC es char en BD y llegaba con relleno ("1  "); la lista de CCCs de la
                // ficha viene recortada, y el SelectorCCC de Nesto no lo encontraba y se quedaba en blanco.
                ccc = cab.CCC?.Trim(),
                origen = !string.IsNullOrWhiteSpace(cab.Origen) ? cab.Origen : cab.Empresa,
                contactoCobro = cab.ContactoCobro,
                noComisiona = cab.NoComisiona,
                vistoBuenoPlazosPago = cab.vtoBuenoPlazosPago,
                mantenerJunto = cab.MantenerJunto,
                servirJunto = cab.ServirJunto,
                // #482: al leer siempre con valor (NULL en BD = el que dice ServirJunto)
                modoServicio = Constantes.Pedidos.ModosServicio.Efectivo(cab.ModoServicio, cab.ServirJunto),
                // #542: igual que el de servicio, al leer siempre con valor (NULL en BD = el que dice MantenerJunto)
                modoFacturacion = Constantes.Pedidos.ModosFacturacion.Efectivo(cab.ModoFacturacion, cab.MantenerJunto),
                pedidoOrigen = cab.PedidoOrigen,
                albaranOrigen = cab.AlbaranOrigen,
                notaEntrega = cab.NotaEntrega,
                Agrupada = cab.Agrupada,
                suPedido = cab.SuPedido,
                NoCobrarComisionReembolso = cab.NoCobrarComisionReembolso,
                Usuario = cab.Usuario
            };
        }

        /// <summary>NestoAPI#688: las columnas de la casilla «¿Servir lo pendiente…?» (fuera del EDMX).</summary>
        internal static IRepositorioServirPendienteAlHaberStock RepositorioServirPendiente { get; set; } = new RepositorioServirPendienteAlHaberStock();

        /// <summary>NestoAPI#698: la tabla PedidosRetenidos (fuera del EDMX).</summary>
        internal static Retencion.IRepositorioPedidosRetenidos RepositorioRetenciones { get; set; } = new Retencion.RepositorioPedidosRetenidos();

        internal static async Task<PedidoVentaDTO> LeerPedido(string empresa, int numero)
        {
            using (NVEntities db = new NVEntities())
            {
                CabPedidoVta cabPedidoVta = await db.CabPedidoVtas.SingleOrDefaultAsync(c => c.Empresa == empresa && c.Número == numero).ConfigureAwait(false);
                if (cabPedidoVta == null)
                {
                    return null;
                }

                decimal totalComprobacion = RoundingHelper.DosDecimalesRound(cabPedidoVta.LinPedidoVtas.Sum(l => l.Total));

                PedidoVentaDTO pedido = CrearCabeceraDTO(cabPedidoVta);
                // NestoAPI#757: tipo, bultos y factura original de la nota (tabla fuera del EDMX); solo en las notas.
                if (pedido.notaEntrega)
                {
                    NotasEntrega.FilaNotaEntregaCabecera filaNota = null;
                    try
                    {
                        filaNota = await new NotasEntrega.RepositorioNotasEntregaCabecera(db).Leer(empresa, numero).ConfigureAwait(false);
                    }
                    catch (Exception ex)
                    {
                        ElmahHelper.Log(new Exception($"[Notas de entrega #757] No se ha podido leer la cabecera de la nota {numero}: {ex.Message}", ex));
                    }
                    NotasEntrega.ServicioNotasEntregaCabecera.RellenarCamposPedido(pedido, filaNota);
                }
                // NestoAPI#698: solo los retenidos (modo 5) leen su retención viva (tabla fuera del EDMX).
                if (Constantes.Pedidos.ModosServicio.EsRetenido(pedido.modoServicio))
                {
                    pedido.retencion = RepositorioRetenciones.LeerActivaSincrono(empresa, numero);
                }
                // NestoAPI#688: la casilla vive fuera del EDMX; solo se lee cuando aplica (nota o «Todo ahora»).
                if (pedido.notaEntrega || Constantes.Pedidos.ModosFacturacion.EsTodoAhora(pedido.modoFacturacion ?? 0))
                {
                    pedido.servirPendienteAlHaberStock = OpcionesModosPedido.ParaLeer(RepositorioServirPendiente.Leer(empresa, numero),
                        pedido.modoFacturacion ?? 0, pedido.notaEntrega);
                }

                var parametros = db.ParametrosIVA
                    .Where(p => p.Empresa == empresa && p.IVA_Cliente_Prov == pedido.iva)
                    .Select(p => new ParametrosIvaBase
                    {
                        CodigoIvaProducto = p.IVA_Producto.Trim(),
                        PorcentajeIvaProducto = (decimal)p.C__IVA / 100,
                        PorcentajeRecargoEquivalencia = (decimal)p.C__RE / 100
                    });

                pedido.ParametrosIva = await parametros.ToListAsync().ConfigureAwait(false);

                // Un pedido vacío (cabecera sin cliente, sin plazos ni líneas) también se tiene que poder abrir.
                var plazosPago = pedido.plazosPago == null ? null : db.PlazosPago.SingleOrDefault(p => p.Empresa == empresa && p.Número == pedido.plazosPago);
                pedido.DescuentoPP = plazosPago?.DtoProntoPago ?? 0;

                // Carlos 09/12/25: Issue #253/#52 - Join con Productos para obtener EsFicticio
                List<LineaPedidoVentaDTO> lineasPedido = (from l in db.LinPedidoVtas
                    join prod in db.Productos on new { l.Empresa, Producto = l.Producto } equals new { prod.Empresa, Producto = prod.Número } into prodJoin
                    from prod in prodJoin.DefaultIfEmpty()
                    where l.Empresa == empresa && l.Número == numero && l.Estado > -99
                    select new LineaPedidoVentaDTO
                    {
                        id = l.Nº_Orden,
                        almacen = l.Almacén,
                        AplicarDescuento = l.Aplicar_Dto,
                        Cantidad = l.Cantidad != null ? (short)l.Cantidad : (short)0,
                        delegacion = l.Delegación,
                        DescuentoEntidad = l.DescuentoCliente, // Carlos 28/01/26: Fix bug - DescuentoCliente no se mapeaba a DescuentoEntidad
                        DescuentoLinea = l.Descuento,
                        DescuentoProducto = l.DescuentoProducto,
                        estado = l.Estado,
                        // Issue #299: estado del PRODUCTO (no confundir con `estado`, el de la línea).
                        EstadoProducto = (short?)l.EstadoProducto,
                        fechaEntrega = l.Fecha_Entrega,
                        formaVenta = l.Forma_Venta,
                        GrupoProducto = l.Grupo,
                        iva = l.IVA,
                        oferta = l.NºOferta,
                        picking = l.Picking != null ? (int)l.Picking : 0,
                        recoger = l.Recoger, // #542
                        yaFacturado = l.YaFacturado, // #542
                        PrecioUnitario = l.Precio != null ? (decimal)l.Precio : 0,
                        Producto = l.Producto.Trim(),
                        SubgrupoProducto = l.SubGrupo,
                        texto = l.Texto.Trim(),
                        tipoLinea = l.TipoLinea,
                        usuario = l.Usuario,
                        vistoBueno = l.VtoBueno,
                        PorcentajeIva = parametros.Where(p => p.CodigoIvaProducto == l.IVA).FirstOrDefault() != null ? parametros.Where(p => p.CodigoIvaProducto == l.IVA).FirstOrDefault().PorcentajeIvaProducto : 0,
                        PorcentajeRecargoEquivalencia = parametros.Where(p => p.CodigoIvaProducto == l.IVA).FirstOrDefault() != null ? parametros.Where(p => p.CodigoIvaProducto == l.IVA).FirstOrDefault().PorcentajeRecargoEquivalencia : 0,
                        Factura = l.Nº_Factura.Trim(),
                        Albaran = l.Nº_Albarán,
                        // Carlos 09/12/25: Issue #253/#52 - EsFicticio es true si:
                        // 1. El producto tiene Ficticio=true, O
                        // 2. La línea es de tipo Cuenta Contable (tipoLinea=2)
                        EsFicticio = (prod != null && prod.Ficticio) || l.TipoLinea == Constantes.TiposLineaVenta.CUENTA_CONTABLE
                    })
                    .OrderBy(l => l.id)
                    .ToList();

                List<VendedorGrupoProductoDTO> vendedoresGrupoProductoPedido = db.VendedoresPedidosGruposProductos.Where(v => v.Empresa == empresa && v.Pedido == numero)
                    .Select(v => new VendedorGrupoProductoDTO
                    {
                        vendedor = v.Vendedor,
                        grupoProducto = v.GrupoProducto
                    })
                    .ToList();

                var filasPrepago = db.Prepagos.Where(p => p.Empresa == empresa && p.Pedido == numero).
                    Select(p => new
                    {
                        p.Id,
                        Dto = new PrepagoDTO
                        {
                            Importe = p.Importe,
                            Factura = p.Factura,
                            CuentaContable = p.CuentaContable,
                            ConceptoAdicional = p.ConceptoAdicional
                        }
                    })
                    .ToList();
                // NestoAPI#860: la fecha real del cobro (columna fuera del EDMX). Sin columna o si falla, sin fecha, como antes.
                if (filasPrepago.Any())
                {
                    try
                    {
                        Dictionary<int, DateTime> fechasCobro = new RepositorioFechaCobroPrepagos(db).Leer(empresa, numero);
                        foreach (var fila in filasPrepago)
                        {
                            fila.Dto.FechaCobro = fechasCobro.TryGetValue(fila.Id, out DateTime fecha) ? fecha : (DateTime?)null;
                        }
                    }
                    catch (Exception ex)
                    {
                        ElmahHelper.Log(new Exception($"[Fecha de cobro del prepago #860] Pedido {numero}: no se ha podido leer: {ex.Message}", ex));
                    }
                    // Medida 3 de los prepagos (01/12/26): de dónde viene (columna fuera del EDMX). Sin columna o si falla, sin origen.
                    try
                    {
                        Dictionary<int, string> origenes = new RepositorioOrigenPrepagos(db).Leer(empresa, numero);
                        foreach (var fila in filasPrepago)
                        {
                            fila.Dto.Origen = origenes.TryGetValue(fila.Id, out string origen) ? origen : null;
                        }
                    }
                    catch (Exception ex)
                    {
                        ElmahHelper.Log(new Exception($"[Origen del prepago] Pedido {numero}: no se ha podido leer: {ex.Message}", ex));
                    }
                }
                foreach (var fila in filasPrepago)
                {
                    fila.Dto.Id = fila.Id; // Carlos 21/12/26: para «Pasar al extracto» (aditivo)
                }
                List<PrepagoDTO> prepagos = filasPrepago.Select(f => f.Dto).ToList();

                List<EfectoPedidoVentaDTO> efectos = db.EfectosPedidosVentas.Where(p => p.Empresa == empresa && p.Pedido == numero).
                    Select(p => new EfectoPedidoVentaDTO
                    {
                        Id = p.Id,
                        FechaVencimiento = p.FechaVencimiento,
                        Importe = p.Importe,
                        FormaPago = p.FormaPago,
                        Ccc = p.CCC
                    })
                .ToList();
                // Nesto#494: mismo relleno que en la cabecera; los SelectorCCC de las filas de efectos lo sufren igual
                efectos.ForEach(e => e.Ccc = e.Ccc?.Trim());

                foreach (var linea in lineasPedido)
                {
                    linea.Pedido = pedido;
                }

                await MarcarBonificadosGanavisionesAsync(db, lineasPedido).ConfigureAwait(false);

                pedido.Lineas = lineasPedido;
                pedido.VendedoresGrupoProducto = vendedoresGrupoProductoPedido;
                pedido.Prepagos = prepagos;
                pedido.Efectos = efectos;
                pedido.crearEfectosManualmente = efectos.Any();
                pedido.EsPresupuesto = lineasPedido.Any(c => c.estado == Constantes.EstadosLineaVenta.PRESUPUESTO);
                // Nesto#588: «fechas futuras», con la regla de la lista (el código postal de entrega solo si puede tener día de ruta).
                // Nunca impide abrir el pedido: si falla, null y el cliente lo calcula como antes.
                try
                {
                    pedido.tieneFechasFuturas = FechasFuturasPedido.TieneFechasFuturas(lineasPedido, pedido.ruta,
                        CodigoPostalEntregaSiPuedeTenerDia(db, cabPedidoVta), cabPedidoVta.Empresa, cabPedidoVta.Nº_Cliente, cabPedidoVta.Contacto);
                }
                catch (Exception ex)
                {
                    ElmahHelper.Log(new Exception($"Nesto#588: no se ha podido calcular si el pedido {numero} tiene fechas futuras: {ex.Message}", ex));
                }

                decimal totalPedidoLeido = RoundingHelper.DosDecimalesRound(pedido.Total);
                if (Math.Abs(totalComprobacion - totalPedidoLeido) > 0.05M)
                {
                    Debug.Print($"No cuadra el total guardado ({totalComprobacion:c}) con el del pedido leído {totalPedidoLeido:c}");
                }

                return pedido;
            }
        }

        /// <summary>Nesto#588: el código postal de entrega del pedido (el de su contacto), solo si su ruta puede tener día de reparto.</summary>
        private static string CodigoPostalEntregaSiPuedeTenerDia(NVEntities db, CabPedidoVta cab)
        {
            if (string.IsNullOrWhiteSpace(cab.Nº_Cliente) || !DiasRepartoCodigosPostales.PuedeTenerDia(cab.Ruta?.Trim()))
            {
                return null;
            }
            return db.Clientes
                .Where(c => c.Empresa == cab.Empresa && c.Nº_Cliente == cab.Nº_Cliente && c.Contacto == cab.Contacto)
                .Select(c => c.CodPostal)
                .FirstOrDefault()?.Trim();
        }

        // Issue #279: marcar los regalos Ganavisiones CONFIRMADOS contra la tabla Ganavision (mismo
        // criterio de candidato y misma confirmación en lote que el flujo ServirJunto), para que los
        // clientes (Nesto#397) reconstruyan el pedido en la plantilla sin heurísticas de texto.
        internal static async Task MarcarBonificadosGanavisionesAsync(NVEntities db, List<LineaPedidoVentaDTO> lineasPedido)
        {
            var candidatos = lineasPedido
                .Where(l => l.tipoLinea == Constantes.TiposLineaVenta.PRODUCTO
                         && !string.IsNullOrWhiteSpace(l.Producto)
                         && l.Cantidad > 0
                         && l.BaseImponible == 0
                         && (l.oferta == null || l.oferta == 0))
                .ToList();

            if (!candidatos.Any())
            {
                return;
            }

            HashSet<string> confirmados = await ServirJunto.ServicioValidarServirJunto
                .ConfirmarGanavisionesContraBdAsync(db, candidatos.Select(l => l.Producto.Trim()).Distinct().ToList())
                .ConfigureAwait(false);

            foreach (var linea in candidatos)
            {
                linea.EsBonificadoGanavisiones = confirmados.Contains(linea.Producto.Trim());
            }
        }

        internal decimal ImporteReembolso(string empresa, int pedido) => CalcularReembolso(empresa, pedido).Importe;

        /// <summary>NestoAPI#785: <see cref="GestorEnviosAgencia.FacturadoContraReembolsoSinCobrar"/> del pedido de la BD.</summary>
        internal decimal FacturadoContraReembolsoSinCobrar(string empresa, int pedido)
            => GestorEnviosAgencia.FacturadoContraReembolsoSinCobrar(servicio.LeerCabPedidoVta(empresa, pedido), servicio);

        /// <summary>NestoAPI#718: el reembolso con su diagnóstico (si se ha corregido por facturarse en la empresa espejo).</summary>
        internal ReembolsoCalculado CalcularReembolso(string empresa, int pedido)
        {
            // NestoAPI#513: un único cálculo, el de GestorEnviosAgencia. Aquí solo se leen de BD
            // la cabecera y las líneas que mira (pendientes, para servir junto, y en curso con picking),
            // ya filtradas por la consulta.
            CabPedidoVta pedidoBD = servicio.LeerCabPedidoVta(empresa, pedido);
            if (pedidoBD == null)
            {
                return ReembolsoCalculado.Sin(0);
            }
            // NestoAPI#686: con «Mantener junto» o «Todo ahora», también los albaranes sin facturar (se facturan con este envío).
            return GestorEnviosAgencia.CalcularReembolso(pedidoBD,
                servicio.CargarLineasPedidoPendientes(pedido),
                servicio.CargarLineasPedidoSinPicking(pedido),
                servicio,
                GestorEnviosAgencia.SeFacturaTodoConEsteEnvio(pedidoBD) ? servicio.CargarLineasAlbaranSinFacturar(pedido) : null);
        }

        /// <summary>
        /// NestoAPI#686: ¿el envío de este pedido sale con reembolso 0 porque es al contado con «Mantener junto» y aún le
        /// quedan líneas pendientes? (Se avisa en la propuesta de envío y queda en ELMAH.)
        /// </summary>
        internal bool SaleSinReembolsoPorMantenerJunto(string empresa, int pedido)
        {
            CabPedidoVta pedidoBD = servicio.LeerCabPedidoVta(empresa, pedido);
            if (pedidoBD == null || !pedidoBD.MantenerJunto)
            {
                return false;
            }
            return GestorEnviosAgencia.SaleSinReembolsoPorMantenerJunto(pedidoBD, servicio.CargarLineasPedidoPendientes(pedido), servicio);
        }

        /// <summary>NestoAPI#686: el aviso para Agencias de Nesto (y a ELMAH), o null si el envío no sale sin reembolso por esto.</summary>
        internal string AvisoReembolsoMantenerJunto(string empresa, int pedido)
        {
            if (!SaleSinReembolsoPorMantenerJunto(empresa, pedido))
            {
                return null;
            }
            Agencias.ReembolsoMantenerJuntoInfo.Registrar(pedido);
            return MantenerJuntoContado.AVISO_ENVIO_SIN_REEMBOLSO;
        }

        /// <summary>
        /// NestoAPI#569: prepagos del pedido sin facturar (para avisar al hacer la etiqueta). NestoAPI#679: más lo cobrado con
        /// enlaces de pago del pedido, que el cliente también ha pagado ya (pedido 928521: salió contra reembolso con el enlace
        /// pagado). Si los enlaces no se pueden leer, quedan solo los prepagos, como hasta ahora.
        /// </summary>
        internal decimal ImportePrepagosPendientes(string empresa, int pedido)
        {
            decimal prepagos = GestorEnviosAgencia.ImportePrepagosPendientes(servicio.CargarPrepagosPedido(empresa, pedido));
            return prepagos + ImporteEnlacesPagoAutorizados(empresa, pedido);
        }

        /// <summary>NestoAPI#679: lo cobrado con enlaces de pago del pedido; 0 (y a ELMAH) si no se puede leer.</summary>
        internal decimal ImporteEnlacesPagoAutorizados(string empresa, int pedido)
        {
            try
            {
                return Pagos.EnlacesPagoPedido.ImporteAutorizado(servicio.CargarEnlacesPagoPedido(empresa, pedido));
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"Pedido {pedido}: no se pudieron leer los enlaces de pago (#679). {ex.Message}", ex));
                return 0m;
            }
        }

        internal async Task<PedidoVentaDTO> UnirPedidos(string empresa, int numeroPedidoOriginal, int numeroPedidoAmpliacion, bool sinPasarValidacion = false)
        {
            PedidoVentaDTO pedidoOriginal = await LeerPedido(empresa, numeroPedidoOriginal).ConfigureAwait(false);
            PedidoVentaDTO pedidoAmpliacion = await LeerPedido(empresa, numeroPedidoAmpliacion).ConfigureAwait(false);

            // NestoAPI#324: al unir dos pedidos existentes no hay DTO donde viaje el flag, así que
            // el cliente lo manda aparte cuando el usuario responde "unir de todas formas".
            pedidoAmpliacion.CreadoSinPasarValidacion = pedidoAmpliacion.CreadoSinPasarValidacion || sinPasarValidacion;

            try
            {
                return await UnirPedidos(pedidoOriginal, pedidoAmpliacion).ConfigureAwait(false);
            }
            catch (Exception ex) when (!(ex is NestoBusinessException))
            {
                // NestoAPI#216: las NestoBusinessException (p. ej. PedidoValidacionException) se dejan
                // pasar SIN envolver, para no perder el código PEDIDO_VALIDACION_FALLO que el cliente
                // necesita para ofrecer "¿Crear el pedido de todas formas?" también al unir pedidos.
                // Issue #274: se conserva la cadena de InnerException para que ELMAH registre la causa.
                throw new Exception(ex.Message, ex);
            }
        }

        internal async Task<PedidoVentaDTO> UnirPedidos(string empresa, int numeroPedidoOriginal, PedidoVentaDTO pedidoAmpliacion)
        {
            PedidoVentaDTO pedidoOriginal = await LeerPedido(empresa, numeroPedidoOriginal).ConfigureAwait(false);
            try
            {
                return await UnirPedidos(pedidoOriginal, pedidoAmpliacion).ConfigureAwait(false);
            }
            catch (Exception ex) when (!(ex is NestoBusinessException))
            {
                // NestoAPI#216: las NestoBusinessException (p. ej. PedidoValidacionException) se dejan
                // pasar SIN envolver, para no perder el código PEDIDO_VALIDACION_FALLO que el cliente
                // necesita para ofrecer "¿Crear el pedido de todas formas?" también al unir pedidos.
                // Issue #274: se conserva la cadena de InnerException para que ELMAH registre la causa.
                throw new Exception(ex.Message, ex);
            }
        }

        internal async Task<PedidoVentaDTO> UnirPedidos(PedidoVentaDTO pedidoOriginal, PedidoVentaDTO pedidoAmpliacion)
        {
            ComprobarPOAlUnir(pedidoOriginal, pedidoAmpliacion);
            ComprobarPresupuestoAlUnir(pedidoOriginal, pedidoAmpliacion);
            MoverLineasAmpliacionAPedidoOriginal(pedidoOriginal, pedidoAmpliacion);
            MoverPrepagosAmpliacionNueva(pedidoOriginal, pedidoAmpliacion);

            // NestoAPI#324: el pedido que se valida al persistir la unión es el ORIGINAL (con las
            // líneas ya movidas), pero el "unir de todas formas" que confirma el usuario viaja en la
            // AMPLIACIÓN. Sin propagar el flag, el reintento volvía a fallar con el mismo error de
            // validación y la pregunta no servía de nada.
            pedidoOriginal.CreadoSinPasarValidacion = pedidoOriginal.CreadoSinPasarValidacion || pedidoAmpliacion.CreadoSinPasarValidacion;
            // Caso 931007: la elección sobre lo que se añade a un pedido en preparación también viaja en la ampliación, pero solo si es una
            // ampliación nueva (la plantilla). Al unir dos pedidos que ya existen, lo añadido ya tiene su pedido: sin elección (409).
            if (pedidoAmpliacion.numero == 0 && string.IsNullOrWhiteSpace(pedidoOriginal.AmpliacionEnPreparacion))
            {
                pedidoOriginal.AmpliacionEnPreparacion = pedidoAmpliacion.AmpliacionEnPreparacion;
                pedidoOriginal.AvisaPickingCerrado = pedidoAmpliacion.AvisaPickingCerrado;
            }

            // NestoAPI#323: el timeout por defecto del TransactionScope es 60 segundos, y dentro van
            // los DOS PutPedidoVenta completos con su pipeline de validación (una consulta por
            // producto). Con la BD lenta (incidente 19/07/26, Jesus) el scope caducaba a mitad y
            // cada conexión posterior daba errores crípticos de transacción zombi, en cada reintento.
            // El nivel de aislamiento no se especifica para conservar el que ya había (Serializable).
            TransactionOptions opcionesTransaccion = new TransactionOptions
            {
                Timeout = TimeSpan.FromMinutes(5)
            };
            using (TransactionScope transaction = new TransactionScope(TransactionScopeOption.Required, opcionesTransaccion, TransactionScopeAsyncFlowOption.Enabled))
            {
                try
                {
                    await PersistirUnion(pedidoOriginal, pedidoAmpliacion).ConfigureAwait(true);
                    transaction.Complete();
                }
                catch (TransactionAbortedException ex)
                {
                    // Issue #274: la causa real del abort (deadlock, timeout del scope, DTC...) viene
                    // en la cadena de InnerException; sin conservarla, ELMAH solo registra "Se anuló
                    // la transacción" y el error es indiagnosticable. Se saca la causa raíz al mensaje
                    // (la ve también el usuario) y se conserva la cadena para el log.
                    Exception causaRaiz = ex.GetBaseException();
                    string causa = causaRaiz != ex ? " Causa: " + causaRaiz.Message : string.Empty;
                    throw new Exception(ex.Message + causa + MENSAJE_REINTENTAR_UNION, ex);
                }
                catch (Exception ex) when (EsErrorDeTransaccionZombi(ex))
                {
                    // NestoAPI#323: el scope caducó a mitad de la operación ("no se pudo reanudar la
                    // transacción", "completada pero no desechada"). El mensaje técnico no le dice
                    // nada al usuario: se le da uno accionable, conservando la causa para ELMAH.
                    throw new Exception("La operación ha tardado demasiado y se ha cancelado sin llegar a " +
                        $"guardar nada.{MENSAJE_REINTENTAR_UNION} Detalle técnico: {ex.Message}", ex);
                }
                catch (HttpResponseException ex)
                {
                    throw new Exception(MensajeDeRechazo(ex), ex);
                }
                catch (Exception ex) when (!(ex is NestoBusinessException))
                {
                    // NestoAPI#216: PutPedidoVenta lanza PedidoValidacionException (código
                    // PEDIDO_VALIDACION_FALLO) cuando el pedido unido no pasa validación. La dejamos
                    // propagar sin envolver para que el cliente ofrezca "¿Crear de todas formas?".
                    throw new Exception(ex.Message, ex);
                }
            }

            return pedidoOriginal;
        }

        /// <summary>
        /// Motivo de un rechazo del PUT durante la unión. PutPedidoVenta rechaza con errorPersonalizado
        /// (403 con el motivo en el CUERPO); el ReasonPhrase solo dice "Forbidden". Caso real 01/10/26
        /// (Jesus): unir sobre una nota de entrega llegaba como "Forbidden", el usuario reintentó tres
        /// veces y dos reintentos simultáneos se interbloquearon.
        /// </summary>
        internal static string MensajeDeRechazo(HttpResponseException ex)
        {
            string cuerpo = null;
            try
            {
                cuerpo = ex.Response?.Content?.ReadAsStringAsync().GetAwaiter().GetResult();
            }
            catch (Exception)
            {
                // Sin cuerpo legible: se queda el ReasonPhrase
            }
            return string.IsNullOrWhiteSpace(cuerpo) ? ex.Response?.ReasonPhrase : cuerpo.Trim();
        }

        private const string MENSAJE_REINTENTAR_UNION =" Vuelva a intentarlo en unos minutos; si el problema persiste, avise a informática.";

        /// <summary>
        /// NestoAPI#323: ¿la excepción viene de un TransactionScope caducado a mitad de operación?
        /// Cuando el scope aborta con trabajo en vuelo, las conexiones que intentan seguir alistándose
        /// fallan con SqlException 3971 ("El servidor no pudo reanudar la transacción"), 3961, o la
        /// InvalidOperationException de SqlClient "la transacción... se ha completado, pero no se ha
        /// desechado" (se reconoce por texto es/en: no expone código). TransactionException cubre las
        /// variantes de System.Transactions que no son TransactionAbortedException (tratada aparte, #274).
        /// </summary>
        internal static bool EsErrorDeTransaccionZombi(Exception exception)
        {
            for (Exception actual = exception; actual != null; actual = actual.InnerException)
            {
                if (actual is TransactionException)
                {
                    return true;
                }
                if (actual is System.Data.SqlClient.SqlException sqlException &&
                    (sqlException.Number == 3971 || sqlException.Number == 3961))
                {
                    return true;
                }
                if (actual is InvalidOperationException &&
                    (actual.Message.Contains("no se ha desechado") || actual.Message.Contains("has not been disposed")))
                {
                    return true;
                }
            }
            return false;
        }

        /// <summary>
        /// Persiste la unión: vuelve a guardar (PUT) el pedido de ampliación (si existe en BD) y el
        /// original ya con las líneas movidas. Extraído de <see cref="UnirPedidos"/> como punto de
        /// extensión (virtual) para poder testear el manejo de excepciones sin tocar la BD.
        /// </summary>
        protected virtual async Task PersistirUnion(PedidoVentaDTO pedidoOriginal, PedidoVentaDTO pedidoAmpliacion)
        {
            using (PedidosVentaController controller = new PedidosVentaController())
            {
                await PersistirUnionCon(controller.PutPedidoVenta, pedidoOriginal, pedidoAmpliacion).ConfigureAwait(true);
                // Medida 1 de los prepagos (Carlos 01/12/26): si la ampliación se ha quedado sin líneas vivas, sus prepagos sin facturar
                // pasan al original, en la MISMA transacción (el TransactionScope de UnirPedidos) y con el mismo contexto.
                TrasladarPrepagosAlUnir(controller.Contexto, pedidoOriginal, pedidoAmpliacion);
                // NestoAPI#538 (B3): la ampliación que se ha quedado sin NINGUNA línea se borra en la misma transacción, si se puede.
                _ = await BorrarAmpliacionSiQuedaVacia(new ServicioBorrarPedidoVenta(controller.Contexto, null), pedidoOriginal, pedidoAmpliacion).ConfigureAwait(true);
            }
        }

        /// <summary>
        /// NestoAPI#538 (B3): tras unir dos pedidos que ya existían, la ampliación sin ninguna línea se borra si
        /// <see cref="ReglaBorrarPedidoVenta"/> lo permite (con prepago o enlace cobrado se queda: la ve el vigilante). Una ampliación nueva
        /// (número 0) no existe en la BD; nunca entre empresas.
        /// </summary>
        internal static Task<bool> BorrarAmpliacionSiQuedaVacia(ServicioBorrarPedidoVenta servicio, PedidoVentaDTO pedidoOriginal, PedidoVentaDTO pedidoAmpliacion)
        {
            if (servicio == null || pedidoOriginal == null || pedidoAmpliacion == null || pedidoAmpliacion.numero == 0
                || pedidoAmpliacion.empresa?.Trim() != pedidoOriginal.empresa?.Trim())
            {
                return Task.FromResult(false);
            }
            return servicio.BorrarCabeceraVacia(pedidoAmpliacion.empresa, pedidoAmpliacion.numero, $"Unir el pedido {pedidoAmpliacion.numero} al {pedidoOriginal.numero}");
        }

        /// <summary>
        /// Medida 1 de los prepagos (Carlos 01/12/26): tras guardar la unión de dos pedidos que ya existían, los prepagos sin facturar de la
        /// ampliación, si se ha quedado sin líneas vivas, pasan al original (<see cref="TrasladoPrepagos.SiQuedaSinLineas"/>). Una ampliación
        /// nueva (de la plantilla, número 0) no tiene prepagos guardados.
        /// </summary>
        internal static List<PrepagoPendientePedido> TrasladarPrepagosAlUnir(NVEntities db, PedidoVentaDTO pedidoOriginal, PedidoVentaDTO pedidoAmpliacion)
        {
            if (db == null || pedidoOriginal == null || pedidoAmpliacion == null || pedidoAmpliacion.numero == 0)
            {
                return new List<PrepagoPendientePedido>();
            }
            string empresa = pedidoAmpliacion.empresa?.Trim();
            if (empresa != pedidoOriginal.empresa?.Trim())
            {
                return new List<PrepagoPendientePedido>(); // nunca entre empresas
            }
            return TrasladoPrepagos.SiQuedaSinLineas(db, empresa, pedidoAmpliacion.numero, pedidoOriginal.numero,
                pedidoOriginal.Usuario ?? pedidoAmpliacion.Usuario, TrasladoPrepagos.MOTIVO_UNIR);
        }

        /// <summary>
        /// NestoAPI#468: guarda la ampliación (si existe en BD) y después el original, COMPROBANDO
        /// el resultado de cada guardado. <see cref="PedidosVentaController.PutPedidoVenta"/> no
        /// lanza cuando rechaza el pedido: devuelve <c>BadRequest</c>. Al descartarse el resultado,
        /// la unión se daba por buena, se llamaba a <c>transaction.Complete()</c> y el cliente
        /// recibía un 200 con el pedido "ampliado" que en realidad no se había guardado (pedido
        /// 925807, 09/09/26: cuatro intentos, ninguna línea guardada, y el vendedor convencido de
        /// que estaba hecho). Peor todavía al unir dos pedidos existentes: el primer guardado deja
        /// la ampliación sin líneas y, si el segundo se rechaza en silencio, las líneas desaparecen
        /// de los dos pedidos.
        ///
        /// El guardado se recibe como delegado para poder testear el flujo sin tocar la BD.
        /// </summary>
        internal static async Task PersistirUnionCon(
            Func<PedidoVentaDTO, Task<IHttpActionResult>> guardar,
            PedidoVentaDTO pedidoOriginal,
            PedidoVentaDTO pedidoAmpliacion)
        {
            if (pedidoAmpliacion.numero != 0)
            {
                // NestoAPI#538: la ampliación se queda vacía A PROPÓSITO (sus líneas pasan al original): no se pregunta. Se borra después,
                // en la misma transacción, si se puede (BorrarAmpliacionSiQuedaVacia).
                pedidoAmpliacion.PermitirQuedarSinLineas = true;
                ComprobarGuardado(await guardar(pedidoAmpliacion).ConfigureAwait(true), pedidoAmpliacion.numero);
            }
            ComprobarGuardado(await guardar(pedidoOriginal).ConfigureAwait(true), pedidoOriginal.numero);
        }

        private static void ComprobarGuardado(IHttpActionResult resultado, int numeroPedido)
        {
            string motivo = MensajeDeErrorDelGuardado(resultado);
            if (motivo == null)
            {
                return;
            }

            // Excepción normal (no NestoBusinessException) a propósito: un rechazo de este tipo no
            // debe ofrecerle al usuario el "¿unir de todas formas?", que es solo para la validación
            // de precios y descuentos (NestoAPI#216/#324).
            throw new Exception($"No se ha podido guardar el pedido {numeroPedido}: {motivo}");
        }

        /// <summary>
        /// NestoAPI#468: motivo por el que un guardado no se completó, o null si fue correcto.
        /// Se mira el TIPO del resultado en vez de ejecutarlo, porque el controller se instancia a
        /// mano (sin Request) y ejecutar un <c>BadRequestErrorMessageResult</c> ahí revienta.
        /// Los resultados de éxito que devuelve hoy el PUT son 204 sin avisos y
        /// <c>Ok(RespuestaModificacionPedidoDTO)</c> cuando los hay.
        /// </summary>
        internal static string MensajeDeErrorDelGuardado(IHttpActionResult resultado)
        {
            switch (resultado)
            {
                case null:
                    return "el guardado no ha devuelto respuesta";
                case OkResult _:
                    return null;
                case StatusCodeResult codigo:
                    return (int)codigo.StatusCode < 400
                        ? null
                        : $"el servidor ha respondido {(int)codigo.StatusCode}";
                case BadRequestErrorMessageResult mensaje:
                    return mensaje.Message;
                case InvalidModelStateResult modelo:
                    return DescribirModelState(modelo.ModelState);
                case NotFoundResult _:
                    return "no se encuentra el pedido";
                case BadRequestResult _:
                    return "el pedido no es válido";
                default:
                    return EsOkConContenido(resultado)
                        ? null
                        : $"respuesta inesperada del guardado ({resultado.GetType().Name})";
            }
        }

        private static bool EsOkConContenido(IHttpActionResult resultado)
        {
            Type tipo = resultado.GetType();
            return tipo.IsGenericType
                && tipo.GetGenericTypeDefinition() == typeof(OkNegotiatedContentResult<>);
        }

        private static string DescribirModelState(System.Web.Http.ModelBinding.ModelStateDictionary modelState)
        {
            if (modelState == null)
            {
                return "el pedido no es válido";
            }

            string errores = string.Join("; ", modelState
                .SelectMany(entrada => entrada.Value.Errors
                    .Select(error => string.IsNullOrWhiteSpace(error.ErrorMessage)
                        ? error.Exception?.Message
                        : error.ErrorMessage))
                .Where(mensaje => !string.IsNullOrWhiteSpace(mensaje)));

            return string.IsNullOrWhiteSpace(errores) ? "el pedido no es válido" : errores;
        }

        /// <summary>
        /// Issue #346: mueve las líneas pendientes/en curso del pedido de ampliación al pedido
        /// original, filtrando las de portes/comisión reembolso para evitar duplicados.
        /// <see cref="EsLineaPortesOReembolso"/> determina qué se filtra. Extraído de
        /// <see cref="UnirPedidos"/> para poder testear el comportamiento sin tocar la BD.
        /// </summary>
        /// <summary>
        /// NestoAPI#898: al unir, LA REGLA de la P.O. (<see cref="NestoAPI.Infraestructure.Facturas.Agrupacion.ReglaPOAgrupacion"/>): dos pedidos de P.O.
        /// distintas (o uno con P.O. y otro sin ella) no se unen, porque acabarían en la misma factura. 400 de usted antes de tocar
        /// nada. Una ampliación nueva de la plantilla sin P.O. se une como siempre (toma la del original).
        /// </summary>
        internal static void ComprobarPOAlUnir(PedidoVentaDTO pedidoOriginal, PedidoVentaDTO pedidoAmpliacion)
        {
            if (pedidoOriginal == null || pedidoAmpliacion == null)
            {
                return;
            }
            string motivo = NestoAPI.Infraestructure.Facturas.Agrupacion.ReglaPOAgrupacion.MotivoNoSePuedenUnir(
                pedidoOriginal.numero, pedidoOriginal.suPedido,
                pedidoAmpliacion.numero, pedidoAmpliacion.suPedido,
                ampliacionEsNueva: pedidoAmpliacion.numero == 0);
            if (motivo != null)
            {
                throw new NestoBusinessException(motivo, new ErrorContext
                {
                    ErrorCode = NestoAPI.Infraestructure.Facturas.Agrupacion.ReglaPOAgrupacion.CODIGO_PO_DISTINTAS,
                    Empresa = pedidoOriginal.empresa,
                    Pedido = pedidoOriginal.numero,
                    Cliente = pedidoOriginal.cliente
                });
            }
        }

        /// <summary>
        /// Medida 1 de los prepagos (Carlos 01/12/26): una ampliación NUEVA (número 0, de la plantilla) no se guarda nunca como pedido, así
        /// que los prepagos que traiga se perdían por el camino. Pasan al DTO del original (sin repetir concepto), que los guarda en su PUT.
        /// </summary>
        internal static void MoverPrepagosAmpliacionNueva(PedidoVentaDTO pedidoOriginal, PedidoVentaDTO pedidoAmpliacion)
        {
            if (pedidoOriginal == null || pedidoAmpliacion == null || pedidoAmpliacion.numero != 0 || pedidoAmpliacion.Prepagos == null)
            {
                return;
            }
            if (pedidoOriginal.Prepagos == null)
            {
                pedidoOriginal.Prepagos = new List<PrepagoDTO>();
            }
            foreach (PrepagoDTO prepago in pedidoAmpliacion.Prepagos.Where(p => p != null && p.Factura == null && p.Importe != 0).ToList())
            {
                if (!pedidoOriginal.Prepagos.Any(p => p != null && p.Factura == null && p.ConceptoAdicional == prepago.ConceptoAdicional))
                {
                    prepago.Pedido = pedidoOriginal.numero;
                    pedidoOriginal.Prepagos.Add(prepago);
                }
            }
        }

        /// <summary>
        /// Sugerencia 1693 (15/12/26): un presupuesto (líneas en PRESUPUESTO) solo se puede unir a otro presupuesto. Hasta ahora sus líneas no
        /// se movían: con una ampliación nueva de la plantilla (número 0) se PERDÍAN y la respuesta era un 200; uniendo dos documentos que ya
        /// existían no pasaba nada. Ahora se dice claro, antes de tocar nada. Al revés (líneas de pedido sobre un presupuesto) sigue como
        /// siempre: pasan a presupuesto.
        /// </summary>
        internal static void ComprobarPresupuestoAlUnir(PedidoVentaDTO pedidoOriginal, PedidoVentaDTO pedidoAmpliacion)
        {
            string motivo = MotivoPresupuestoAlUnir(pedidoOriginal, pedidoAmpliacion);
            if (motivo != null)
            {
                throw new NestoBusinessException(motivo);
            }
        }

        /// <summary>PURA. El motivo de <see cref="ComprobarPresupuestoAlUnir"/> (null = se puede); 17/12/26, también para pedir autorización.</summary>
        internal static string MotivoPresupuestoAlUnir(PedidoVentaDTO pedidoOriginal, PedidoVentaDTO pedidoAmpliacion)
        {
            bool ampliacionLlevaPresupuesto = pedidoAmpliacion?.Lineas?.Any(l => l != null && l.estado == Constantes.EstadosLineaVenta.PRESUPUESTO) == true;
            return ampliacionLlevaPresupuesto && !EsPresupuestoAlUnir(pedidoOriginal)
                ? string.Format(MENSAJE_PRESUPUESTO_SOBRE_PEDIDO, pedidoOriginal?.numero)
                : null;
        }

        internal const string MENSAJE_PRESUPUESTO_SOBRE_PEDIDO = "El pedido {0} no es un presupuesto y no se le pueden añadir líneas de un presupuesto. " +
            "Elija un presupuesto para ampliar o guárdelo como presupuesto nuevo.";

        /// <summary>El original es un presupuesto (alguna línea en PRESUPUESTO): las líneas que se le añaden quedan en presupuesto.</summary>
        private static bool EsPresupuestoAlUnir(PedidoVentaDTO pedidoOriginal)
            => pedidoOriginal?.Lineas?.Any(l => l != null && l.estado == Constantes.EstadosLineaVenta.PRESUPUESTO) == true;

        internal static void MoverLineasAmpliacionAPedidoOriginal(PedidoVentaDTO pedidoOriginal, PedidoVentaDTO pedidoAmpliacion)
        {
            bool originalEsPresupuesto = EsPresupuestoAlUnir(pedidoOriginal);

            // Sugerencia 1693: sobre un presupuesto también se mueven las líneas en PRESUPUESTO de la ampliación (ampliar un presupuesto con
            // otro); antes solo las de -1 a 1 y las de un presupuesto se quedaban fuera.
            foreach (LineaPedidoVentaDTO linea in pedidoAmpliacion.Lineas
                .Where(l => (l.estado >= Constantes.EstadosLineaVenta.PENDIENTE && l.estado <= Constantes.EstadosLineaVenta.EN_CURSO)
                    || (originalEsPresupuesto && l.estado == Constantes.EstadosLineaVenta.PRESUPUESTO))
                .ToList())
            {
                if (EsLineaPortesOReembolso(linea))
                {
                    _ = pedidoAmpliacion.Lineas.Remove(linea);
                    continue;
                }

                linea.id = 0;
                if (originalEsPresupuesto)
                {
                    linea.estado = Constantes.EstadosLineaVenta.PRESUPUESTO;
                }
                pedidoOriginal.Lineas.Add(linea);
                _ = pedidoAmpliacion.Lineas.Remove(linea);
            }
        }

        internal static bool EsLineaPortesOReembolso(LineaPedidoVentaDTO linea)
        {
            if (linea.tipoLinea != Constantes.TiposLineaVenta.CUENTA_CONTABLE)
            {
                return false;
            }

            string producto = linea.Producto?.Trim();
            if (string.IsNullOrEmpty(producto))
            {
                return false;
            }

            // Cualquier cuenta 624xxx (Transportes) es portes o comisión reembolso.
            return producto.StartsWith("624");
        }
    }
}