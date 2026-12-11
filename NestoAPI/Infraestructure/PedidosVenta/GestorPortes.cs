using NestoAPI.Models;
using NestoAPI.Models.Picking;
using System;
using System.Collections.Generic;
using System.Linq;

namespace NestoAPI.Infraestructure.PedidosVenta
{
    public class ResultadoGestionPortes
    {
        public bool Modificado { get; set; }
        public decimal ImportePortesEliminados { get; set; }
    }

    public class ResultadoPortes
    {
        public decimal ImportePortes { get; set; }
        public decimal ComisionReembolso { get; set; }
        public decimal ImporteMinimoPedidoSinPortes { get; set; }
        public decimal ImporteActualPedido { get; set; }
        public decimal ImporteFaltaParaPortesGratis { get; set; }
        public bool PortesGratis { get; set; }
        public bool EsContraReembolso { get; set; }
        public string CuentaPortes { get; set; }
        public string CuentaReembolso { get; set; }
    }

    public class PedidoPortesInput
    {
        public string CodigoPostal { get; set; }
        public string Ruta { get; set; }
        public string FormaPago { get; set; }
        public string PlazosPago { get; set; }
        public string CCC { get; set; }
        public string PeriodoFacturacion { get; set; }
        public bool NotaEntrega { get; set; }
        public bool EsCanalExterno { get; set; }
        public bool EsPrecioPublicoFinal { get; set; }
        public string Iva { get; set; }
        public decimal BaseImponibleProductos { get; set; }
        public bool AnadirPortes { get; set; } = true;
        /// <summary>
        /// NestoAPI#488: fecha del pedido, que es la que decide el importe de los portes provinciales
        /// (3,50 € hasta el 30/09/2026, 5 € desde el 01/10/2026). Sin ella (simulaciones de la app o
        /// de la tienda para un pedido que aún no existe) se usa la fecha actual.
        /// </summary>
        public DateTime? FechaPedido { get; set; }

        /// <summary>
        /// Issue #159: si es <c>true</c> y la fecha actual es anterior a
        /// <see cref="Constantes.Pedidos.FECHA_CORTE_NO_COBRAR_COMISION_REEMBOLSO"/>,
        /// el cálculo de comisión por contra reembolso se fuerza a 0. A partir de esa
        /// fecha el flag se ignora. Para testear el corte sin congelar el reloj, el
        /// cálculo respeta <see cref="GestorPortes.FechaActualParaPruebas"/>.
        /// </summary>
        public bool NoCobrarComisionReembolso { get; set; }

        /// <summary>
        /// NestoAPI#571: la casilla «Recoge en tienda» de la plantilla (simulación de un pedido que aún no existe). Con
        /// <c>true</c> el resultado no lleva ni portes ni comisión contra reembolso, igual que una ruta de recogida (AM, ALC,
        /// REI). Null o <c>false</c>: manda la ruta, como siempre.
        /// </summary>
        public bool? RecogeEnTienda { get; set; }
    }

    public class GestorPortes
    {
        /// <summary>
        /// Issue #159: permite a los tests fijar una "fecha actual" distinta de <see cref="DateTime.Now"/>
        /// para validar el comportamiento alrededor de la fecha de corte
        /// <see cref="Constantes.Pedidos.FECHA_CORTE_NO_COBRAR_COMISION_REEMBOLSO"/>.
        /// En producción siempre es <c>null</c>.
        /// </summary>
        internal static DateTime? FechaActualParaPruebas { get; set; }

        /// <summary>
        /// Issue #159: override del incremento de reembolso para tests. En producción la
        /// constante <see cref="Constantes.Portes.INCREMENTO_REEMBOLSO"/> está a 0 (fase de
        /// solo-visibilidad), pero los tests necesitan simular un valor distinto de cero
        /// para validar el efecto del flag <c>NoCobrarComisionReembolso</c>.
        /// En producción siempre es <c>null</c>.
        /// </summary>
        internal static decimal? IncrementoReembolsoParaPruebas { get; set; }

        private static DateTime FechaActual() => FechaActualParaPruebas ?? DateTime.Now;

        private static decimal IncrementoReembolso()
            => IncrementoReembolsoParaPruebas ?? Constantes.Portes.INCREMENTO_REEMBOLSO;

        /// <summary>
        /// Issue #159: devuelve si hoy debemos honrar el flag <c>NoCobrarComisionReembolso</c>.
        /// Antes de <see cref="Constantes.Pedidos.FECHA_CORTE_NO_COBRAR_COMISION_REEMBOLSO"/>
        /// el flag es efectivo; a partir de esa fecha se ignora.
        /// </summary>
        internal static bool FlagNoCobrarReembolsoEsEfectivo()
            => FechaActual() < Constantes.Pedidos.FECHA_CORTE_NO_COBRAR_COMISION_REEMBOLSO;

        /// <summary>
        /// Determina si un pedido es contra reembolso basándose en los datos de la cabecera.
        /// Centraliza la lógica que antes estaba duplicada en GestorPedidosVenta.ImporteReembolso()
        /// y GestorEnviosAgencia.ImporteReembolso().
        /// </summary>
        public static bool EsContraReembolso(string formaPago, string plazosPago,
            string ccc, string periodoFacturacion, bool notaEntrega)
        {
            if (ccc != null)
                return false;

            if (periodoFacturacion == Constantes.Pedidos.PERIODO_FACTURACION_FIN_DE_MES)
                return false;

            if (formaPago == "CNF" ||
                formaPago == Constantes.FormasPago.TRANSFERENCIA ||
                formaPago == "CHC" ||
                formaPago == Constantes.FormasPago.TARJETA)
                return false;

            if (notaEntrega)
                return false;

            if (!string.IsNullOrWhiteSpace(plazosPago) && plazosPago.Trim() == Constantes.PlazosPago.PREPAGO)
                return false;

            return true;
        }

        /// <summary>
        /// Calcula portes y comisión de reembolso de forma pura (sin acceso a BD).
        /// </summary>
        public static ResultadoPortes CalcularPortes(PedidoPortesInput input)
        {
            var resultado = new ResultadoPortes
            {
                ImporteActualPedido = input.BaseImponibleProductos
            };

            // Tienda online y Glovo no llevan portes ni reembolso
            if (input.EsCanalExterno || input.Ruta == Constantes.Pedidos.RUTA_GLOVO)
            {
                resultado.PortesGratis = true;
                resultado.ImporteFaltaParaPortesGratis = 0;
                return resultado;
            }

            // Nota de entrega no lleva portes ni reembolso
            if (input.NotaEntrega)
            {
                resultado.PortesGratis = true;
                resultado.ImporteFaltaParaPortesGratis = 0;
                return resultado;
            }

            // Issue #199: EsContraReembolso depende solo de la cabecera (FormaPago, CCC, PlazosPago,
            // Periodo_Facturacion, NotaEntrega). Lo calculamos antes de los early-returns por almacén
            // sin portes y BaseImponibleProductos<=0 para que los flujos GET (que pueden ver una base
            // de productos a 0 cuando todos los productos son sobre-pedido) sigan informando la flag,
            // y la UI pueda mostrar la casilla "No cobrar comisión contra reembolso".
            // Si IVA=null, NestoAPI reseteará al guardar CCC/FormaPago/PlazosPago/PeriodoFacturacion
            // a (null, EFC, CONTADO, NRM) en PutPedidoVenta. El cálculo de portes debe hacer el mismo
            // supuesto para que los clientes que aún no tienen IVA asignado (ej. NestoApp antes de
            // completar cliente) reciban un resultado coherente con lo que se persistirá.
            string formaPagoEfectiva = input.FormaPago;
            string plazosPagoEfectivo = input.PlazosPago;
            string cccEfectivo = input.CCC;
            string periodoFacturacionEfectivo = input.PeriodoFacturacion;
            if (input.Iva == null)
            {
                formaPagoEfectiva = Constantes.FormasPago.EFECTIVO;
                plazosPagoEfectivo = Constantes.PlazosPago.CONTADO;
                cccEfectivo = null;
                periodoFacturacionEfectivo = Constantes.Pedidos.PERIODO_FACTURACION_NORMAL;
            }
            // Bug NestoApp/Nesto: si el cliente tiene RCB/CCC en sus condiciones de pago y el usuario
            // cambia la cabecera a EFC en la plantilla, la UI puede mantener el CCC=cliente.CCC en el
            // input de CalcularPortes. Al persistir, EFC.CCCObligatorio=false anula el CCC en la
            // cabecera (PutPedidoVenta, cabPedidoVta.CCC = formaPago.CCCObligatorio ? pedido.ccc : null),
            // así que el pedido se cobra contra reembolso. Espejamos esa normalización aquí para que
            // la UI muestre la casilla "No cobrar comisión por reembolso" cuando corresponda.
            if (formaPagoEfectiva == Constantes.FormasPago.EFECTIVO)
            {
                cccEfectivo = null;
            }
            resultado.EsContraReembolso = EsContraReembolso(
                formaPagoEfectiva, plazosPagoEfectivo,
                cccEfectivo, periodoFacturacionEfectivo, input.NotaEntrega);

            // Si no se deben añadir portes (ej: almacén REI/ALC, o desactivado manualmente)
            if (!input.AnadirPortes)
            {
                resultado.PortesGratis = true;
                resultado.ImporteFaltaParaPortesGratis = 0;
                return resultado;
            }

            // NestoAPI#571: lo recoge el cliente en la tienda (ruta AM, ALC o REI, o la casilla de la plantilla): ni portes
            // ni comisión contra reembolso, porque no hay agencia que cobre (paga al recoger). EsContraReembolso sí se informa.
            if (input.RecogeEnTienda == true || TiendasRecogida.EsRutaDeRecogida(input.Ruta))
            {
                resultado.PortesGratis = true;
                resultado.ImporteFaltaParaPortesGratis = 0;
                return resultado;
            }

            // Sin productos no tiene sentido cobrar portes ni reembolso,
            // pero calculamos umbral e importe para que los clientes puedan
            // usarlos en comparaciones locales cuando se añadan productos.
            if (input.BaseImponibleProductos <= 0 && GestorImportesMinimos.esRutaConPortes(input.Ruta))
            {
                resultado.PortesGratis = true;
                resultado.ImporteMinimoPedidoSinPortes = ObtenerUmbralPortesGratis(
                    input.CodigoPostal, input.EsPrecioPublicoFinal, input.Iva);
                resultado.ImporteFaltaParaPortesGratis = resultado.ImporteMinimoPedidoSinPortes;
                AsignarImporteYCuentaPortes(resultado, input.CodigoPostal, input.FechaPedido ?? FechaActual());
                return resultado;
            }
            else if (input.BaseImponibleProductos <= 0)
            {
                resultado.PortesGratis = true;
                return resultado;
            }

            decimal incrementoReembolso = IncrementoReembolso();
            if (resultado.EsContraReembolso && incrementoReembolso > 0
                && !(input.NoCobrarComisionReembolso && FlagNoCobrarReembolsoEsEfectivo()))
            {
                resultado.ComisionReembolso = incrementoReembolso;
                resultado.CuentaReembolso = Constantes.Cuentas.CUENTA_PORTES_VENTA_GENERAL;
            }

            // Rutas sin portes: no llevan portes pero sí pueden llevar reembolso (salvo las de recogida en tienda, arriba)
            if (!GestorImportesMinimos.esRutaConPortes(input.Ruta))
            {
                resultado.PortesGratis = true;
                resultado.ImporteFaltaParaPortesGratis = 0;
                return resultado;
            }

            // Determinar umbral según tipo de pedido
            decimal umbralPortesGratis = ObtenerUmbralPortesGratis(
                input.CodigoPostal, input.EsPrecioPublicoFinal, input.Iva);
            resultado.ImporteMinimoPedidoSinPortes = umbralPortesGratis;
            resultado.PortesGratis = input.BaseImponibleProductos >= umbralPortesGratis;
            resultado.ImporteFaltaParaPortesGratis = resultado.PortesGratis
                ? 0
                : umbralPortesGratis - input.BaseImponibleProductos;

            if (!resultado.PortesGratis)
            {
                AsignarImporteYCuentaPortes(resultado, input.CodigoPostal, input.FechaPedido ?? FechaActual());
            }

            return resultado;
        }

        private static void AsignarImporteYCuentaPortes(ResultadoPortes resultado, string codigoPostal, DateTime fechaPedido)
        {
            // NestoAPI#192: Canarias y Baleares tienen importe propio. La cuenta contable
            // es CUENTA_PORTES_CEX porque al crear el pedido aún no sabemos qué agencia
            // hará el envío (CEX, GLS o Sending). Si en el futuro queremos imputación real
            // por agencia, habría que mover la creación de la línea de portes al momento
            // de crear el envío, no al crear el pedido.
            if (EsCanarias(codigoPostal))
            {
                resultado.ImportePortes = Constantes.Portes.CANARIAS;
                resultado.CuentaPortes = Constantes.Cuentas.CUENTA_PORTES_CEX;
            }
            else if (EsBaleares(codigoPostal))
            {
                resultado.ImportePortes = Constantes.Portes.BALEARES;
                resultado.CuentaPortes = Constantes.Cuentas.CUENTA_PORTES_CEX;
            }
            else if (EsProvincial(codigoPostal))
            {
                resultado.ImportePortes = Constantes.Portes.Provincial(fechaPedido);
                resultado.CuentaPortes = Constantes.Cuentas.CUENTA_PORTES_ONTIME;
            }
            else
            {
                resultado.ImportePortes = Constantes.Portes.PENINSULAR;
                resultado.CuentaPortes = Constantes.Cuentas.CUENTA_PORTES_CEX;
            }
        }

        /// <summary>
        /// Determina si el código postal corresponde a envío provincial (más barato).
        /// Provincias: Madrid (28), Guadalajara (19), Toledo (45).
        /// </summary>
        public static bool EsProvincial(string codigoPostal)
        {
            if (string.IsNullOrEmpty(codigoPostal))
                return false;

            return codigoPostal.StartsWith("28") ||
                   codigoPostal.StartsWith("19") ||
                   codigoPostal.StartsWith("45");
        }

        public static bool EsBaleares(string codigoPostal)
            => ProvinciaEspanola(codigoPostal) == "07";

        public static bool EsCanarias(string codigoPostal)
        {
            string provincia = ProvinciaEspanola(codigoPostal);
            return provincia == "35" || provincia == "38";
        }

        // NestoAPI#596: las dos primeras cifras del CP español canónico (Direcciones.CodigoPostal), o
        // null si no es español. Así «3500-001» (Viseu, Portugal) ya no cuenta como Canarias, y el CP
        // con blancos o sin el cero a la izquierda se reconoce igual.
        private static string ProvinciaEspanola(string codigoPostal)
            => Direcciones.CodigoPostal.EsEspanol(codigoPostal)
                ? Direcciones.CodigoPostal.Normalizar(codigoPostal, Direcciones.CodigoPostal.ESPANA).Substring(0, 2)
                : null;

        /// <summary>
        /// Obtiene el umbral de importe a partir del cual los portes son gratis,
        /// teniendo en cuenta el tipo de pedido y la zona geográfica.
        /// Provincial (28, 19, 45): 75€, Peninsular: 100€, Baleares: 150€, Canarias: 400€.
        /// Los casos de canal externo y Glovo se gestionan antes (early return con PortesGratis=true).
        /// </summary>
        public static decimal ObtenerUmbralPortesGratis(string codigoPostal,
            bool esPrecioPublicoFinal = false, string iva = "")
        {
            // Espejo: IVA vacío/null → umbral más alto
            if (string.IsNullOrEmpty(iva))
            {
                return GestorImportesMinimos.IMPORTE_MINIMO_ESPEJO;
            }

            // Precio público final (caso especial de tienda online que sí pasa por aquí)
            if (esPrecioPublicoFinal)
            {
                return GestorImportesMinimos.IMPORTE_MINIMO_TIENDA_ONLINE_PRECIO_PUBLICO_FINAL;
            }

            // Código postal desconocido: devolver el umbral más alto (Canarias).
            // El cliente debe hacer una nueva llamada cuando disponga del CP real.
            if (string.IsNullOrEmpty(codigoPostal))
            {
                return GestorImportesMinimos.IMPORTE_MINIMO_CANARIAS;
            }

            // Por zona geográfica
            if (EsCanarias(codigoPostal))
            {
                return GestorImportesMinimos.IMPORTE_MINIMO_CANARIAS;
            }

            if (EsBaleares(codigoPostal))
            {
                return GestorImportesMinimos.IMPORTE_MINIMO_BALEARES;
            }

            if (EsProvincial(codigoPostal))
            {
                return GestorImportesMinimos.IMPORTE_MINIMO;
            }

            // Resto peninsular
            return GestorImportesMinimos.IMPORTE_MINIMO_PENINSULAR;
        }

        /// <summary>
        /// NestoAPI#335: identifica una línea de comisión contra reembolso VIVA (pendiente o
        /// en curso) sobre la entidad LinPedidoVta. Un único predicado compartido por la
        /// detección y el borrado del PUT de PedidosVentaController: la versión anterior
        /// duplicaba la condición tres veces y el borrado exigía además Picking == 0, que es
        /// justo lo que dejaba la comisión viva cuando el almacén ya la había reservado.
        /// </summary>
        public static bool EsComisionReembolsoViva(LinPedidoVta linea)
        {
            return linea.TipoLinea == Constantes.TiposLineaVenta.CUENTA_CONTABLE &&
                linea.Producto != null &&
                linea.Producto.Trim() == Constantes.Cuentas.CUENTA_PORTES_VENTA_GENERAL &&
                EsTextoReembolso(linea.Texto) &&
                EsEstadoVivoCuentaContable(linea.Estado);
        }

        /// <summary>
        /// NestoAPI#509: identifica una línea de portes VIVA sobre la entidad LinPedidoVta: cuenta
        /// contable 624xxx que no sea la comisión contra reembolso (que también cuelga de 624), en
        /// presupuesto, pendiente o en curso. Único predicado para la detección y el borrado del
        /// PUT de PedidosVentaController (antes la condición estaba repetida y solo contaba
        /// PENDIENTE..EN_CURSO, así que la línea de portes de un presupuesto, en -3, no contaba y
        /// cada guardado del presupuesto añadía otra: el «doble porte» de Paloma, 22/09/26).
        /// </summary>
        public static bool EsLineaPortesViva(LinPedidoVta linea)
        {
            return EsCuentaPortesSinCondonacion(linea.TipoLinea, linea.Producto, linea.Texto) &&
                !EsTextoReembolso(linea.Texto) &&
                EsEstadoVivoCuentaContable(linea.Estado);
        }

        /// <summary>
        /// NestoAPI#918 (Carlos 11/12/26): LA regla de «la línea de condonación del club NO son portes». Cuenta contable 624… que no es la
        /// condonación (cuelga de la misma cuenta que los portes, con su texto fijo). La usan <see cref="EsLineaPortesViva"/> (guardado,
        /// «junto con lo pendiente») y el picking (<c>PedidoPicking.LlevaPortes</c>, que además sigue contando la comisión contra reembolso
        /// como hasta ahora). <see cref="EsLineaPortesDto"/> mira el mismo texto.
        /// </summary>
        public static bool EsCuentaPortesSinCondonacion(byte? tipoLinea, string producto, string texto)
        {
            return tipoLinea == Constantes.TiposLineaVenta.CUENTA_CONTABLE &&
                producto != null &&
                producto.Trim().StartsWith("624") &&
                !Club.ReglaCondonacionPortesClub.EsTextoCondonacion(texto);
        }

        /// <summary>
        /// NestoAPI#918 (11/12/26): el importe de los portes ESTÁNDAR que pone la API para ese código postal y fecha del pedido (la misma
        /// fuente que <see cref="CalcularPortes"/>: Canarias, Baleares, provincial o peninsular).
        /// </summary>
        public static decimal ImportePortesEstandar(string codigoPostal, DateTime fechaPedido)
        {
            var resultado = new ResultadoPortes();
            AsignarImporteYCuentaPortes(resultado, codigoPostal, fechaPedido);
            return resultado.ImportePortes;
        }

        /// <summary>
        /// Pedido 932043 (30/11/26): ¿el pedido sigue llevando portes vivos DESPUÉS de lo que el PUT ha borrado? La línea de
        /// portes que llega vaciada (cantidad 0) o que no llega se borra en el bucle de líneas; aquí no puede contar como «ya
        /// lleva portes», o el pedido se quedaría sin ellos aunque no llegue al mínimo. No depende de que EF quite la entidad
        /// borrada de la colección de la cabecera: lo dice <paramref name="estaBorrada"/> (en el PUT, el estado de su entrada).
        /// </summary>
        public static bool LlevaPortesVivos(IEnumerable<LinPedidoVta> lineasBD, Func<LinPedidoVta, bool> estaBorrada)
        {
            return (lineasBD ?? Enumerable.Empty<LinPedidoVta>())
                .Where(l => l != null && (estaBorrada == null || !estaBorrada(l)))
                .Any(EsLineaPortesViva);
        }

        /// <summary>
        /// Pedido 932043 (30/11/26): ¿es una línea de portes del DTO? Cuenta contable que no sea la comisión contra reembolso,
        /// con la cuenta de portes (624…) o, si llega sin cuenta (NestoApp la mandó con el producto vacío), con «portes» en el texto.
        /// </summary>
        public static bool EsLineaPortesDto(Models.PedidosVenta.LineaPedidoVentaDTO linea)
        {
            // NestoAPI#918 corte 2 (11/12/26): la línea de condonación del club tampoco es una línea de portes
            if (linea == null || linea.tipoLinea != Constantes.TiposLineaVenta.CUENTA_CONTABLE || EsTextoReembolso(linea.texto)
                || Club.ReglaCondonacionPortesClub.EsTextoCondonacion(linea.texto))
            {
                return false;
            }
            if (string.IsNullOrWhiteSpace(linea.Producto))
            {
                return linea.texto != null && linea.texto.IndexOf("portes", StringComparison.OrdinalIgnoreCase) >= 0;
            }
            return linea.Producto.Trim().StartsWith("624");
        }

        /// <summary>
        /// Pedido 932043 (30/11/26): el correo «Modificación Pedido» (y la respuesta) enseñan los portes que han quedado guardados,
        /// no los que mandó el cliente. Quita del DTO las líneas de portes con Nº de orden (id ≠ 0) que ya no están en la BD tras
        /// el PUT: la vaciada (cantidad 0, que el bucle de líneas borra) o una con un Nº de orden viejo. La que el PUT regenera
        /// (id 0) se queda. Antes salían las dos: «Portes | 0 | 5,00 € | 0,00 €» sin cuenta y debajo «62400002 | Portes | 1 | 5,00 €».
        /// Las líneas de producto borradas no se tocan (el correo las enseña a 0 como eliminadas, a propósito).
        /// Devuelve cuántas ha quitado.
        /// </summary>
        public static int QuitarLineasPortesQueNoQuedan(ICollection<Models.PedidosVenta.LineaPedidoVentaDTO> lineasDto,
            IEnumerable<int> numerosOrdenQueQuedan)
        {
            if (lineasDto == null)
            {
                return 0;
            }
            var quedan = new HashSet<int>(numerosOrdenQueQuedan ?? Enumerable.Empty<int>());
            var sobran = lineasDto.Where(l => l != null && l.id != 0 && !quedan.Contains(l.id) && EsLineaPortesDto(l)).ToList();
            foreach (var linea in sobran)
            {
                _ = lineasDto.Remove(linea);
            }
            return sobran.Count;
        }

        /// <summary>
        /// Pedido 932043 (Carlos 30/11/26: «Sí, crea esa regla»): el importe de una línea de portes YA GUARDADA solo lo cambia quien
        /// puede suprimir los portes (Almacén y Compras, la misma regla que <c>DebeAnadirPortes</c>). Para los demás, si la línea de
        /// portes viva de la BD (<see cref="EsLineaPortesViva"/>, buscada por su Nº de orden) llega con otro precio, otra cantidad u
        /// otros descuentos (de línea, de producto o «aplicar descuento»), se le devuelven en el DTO los valores guardados, en silencio:
        /// el resto del pedido se guarda igual. Vale en las dos direcciones (bajar o subir). La línea que llega con cantidad 0 no se
        /// toca: es un borrado, y el PUT la borra y repone los portes si corresponden (caso 932043). Las líneas nuevas (id 0) tampoco:
        /// las trata <see cref="AplicarImportePortesDeLaApi"/>. El llamante decide si se aplica (<c>DebeProtegerImportePortes</c>).
        /// Devuelve cuántas líneas ha restaurado.
        /// </summary>
        public static int RestaurarImporteLineasPortesGuardadas(IEnumerable<Models.PedidosVenta.LineaPedidoVentaDTO> lineasDto,
            IEnumerable<LinPedidoVta> lineasBD)
        {
            if (lineasDto == null || lineasBD == null)
            {
                return 0;
            }
            var portesBD = lineasBD.Where(l => l != null && EsLineaPortesViva(l)).ToList();
            int restauradas = 0;
            foreach (var linea in lineasDto.Where(l => l != null && l.id != 0 && l.Cantidad != 0))
            {
                LinPedidoVta guardada = portesBD.FirstOrDefault(l => l.Nº_Orden == linea.id);
                if (guardada == null)
                {
                    continue;
                }
                decimal precio = guardada.Precio ?? 0;
                int cantidad = guardada.Cantidad ?? 0;
                if (linea.PrecioUnitario == precio && linea.Cantidad == cantidad && linea.DescuentoLinea == guardada.Descuento
                    && linea.DescuentoProducto == guardada.DescuentoProducto && linea.AplicarDescuento == guardada.Aplicar_Dto)
                {
                    continue;
                }
                linea.PrecioUnitario = precio;
                linea.Cantidad = cantidad;
                linea.DescuentoLinea = guardada.Descuento;
                linea.DescuentoProducto = guardada.DescuentoProducto;
                linea.AplicarDescuento = guardada.Aplicar_Dto;
                restauradas++;
            }
            return restauradas;
        }

        /// <summary>
        /// Pedido 932043 (Carlos 30/11/26): una línea de portes NUEVA (id 0, <see cref="EsLineaPortesDto"/>) que manda quien no puede
        /// suprimir los portes no puede valer menos que los portes que calcula la API. Si el pedido lleva portes
        /// (<paramref name="resultado"/> con importe y sin portes gratis) y la línea vale menos (cantidad × precio con sus descuentos de
        /// línea y de producto), se queda como la crearía la API: 1 × <see cref="ResultadoPortes.ImportePortes"/>, sin descuento de
        /// línea ni de producto («aplicar descuento» no se toca). Solo la rebaja: una línea igual o más cara no se toca, para no
        /// descuadrar lo que ya se ha cobrado del carrito de la app de clientes (TNV#68: el DTO ya lleva la línea que calculó la API).
        /// Si el pedido no lleva portes, tampoco se toca. Devuelve si la ha cambiado.
        /// </summary>
        public static bool AplicarImportePortesDeLaApi(Models.PedidosVenta.LineaPedidoVentaDTO linea, ResultadoPortes resultado)
        {
            if (linea == null || linea.id != 0 || resultado == null || resultado.PortesGratis || resultado.ImportePortes <= 0
                || !EsLineaPortesDto(linea))
            {
                return false;
            }
            if (ImporteLineaPortes(linea) >= RoundingHelper.DosDecimalesRound(resultado.ImportePortes))
            {
                return false;
            }
            linea.Cantidad = 1;
            linea.PrecioUnitario = resultado.ImportePortes;
            linea.DescuentoLinea = 0;
            linea.DescuentoProducto = 0;
            return true;
        }

        /// <summary>
        /// Pedido 932043: copia a la fila de la BD el importe que la regla ha dejado en el DTO (precio, cantidad y descuentos). Los
        /// importes calculados (bruto, base, IVA) los recalcula después el llamante con <c>GestorPedidosVenta.CalcularImportesLinea</c>.
        /// </summary>
        public static void CopiarImporteALinea(Models.PedidosVenta.LineaPedidoVentaDTO linea, LinPedidoVta fila)
        {
            if (linea == null || fila == null)
            {
                return;
            }
            fila.Precio = linea.PrecioUnitario;
            fila.Cantidad = (short)linea.Cantidad;
            fila.Descuento = linea.DescuentoLinea;
            fila.DescuentoProducto = linea.DescuentoProducto;
            fila.Aplicar_Dto = linea.AplicarDescuento;
        }

        // Lo que vale la línea de portes sin los descuentos que no dependen de ella (cliente y pronto pago), a dos decimales.
        private static decimal ImporteLineaPortes(Models.PedidosVenta.LineaPedidoVentaDTO linea)
        {
            decimal descuentos = linea.AplicarDescuento
                ? 1 - ((1 - linea.DescuentoProducto) * (1 - linea.DescuentoLinea))
                : linea.DescuentoLinea;
            return RoundingHelper.DosDecimalesRound(linea.Cantidad * linea.PrecioUnitario * (1 - descuentos));
        }

        /// <summary>
        /// Estados en los que una línea de cuenta contable (portes o reembolso) sigue siendo «la
        /// de este pedido»: presupuesto, pendiente y en curso. Albarán y factura quedan fuera: ya se
        /// cobraron con su entrega.
        /// </summary>
        internal static bool EsEstadoVivoCuentaContable(short estado)
        {
            return estado == Constantes.EstadosLineaVenta.PRESUPUESTO
                || estado == Constantes.EstadosLineaVenta.PENDIENTE
                || estado == Constantes.EstadosLineaVenta.EN_CURSO;
        }

        private static bool EsTextoReembolso(string texto)
        {
            return texto != null && texto.IndexOf("reembolso", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        /// <summary>
        /// NestoAPI#508: fecha de entrega con la que debe nacer una línea de cuenta contable (portes o
        /// reembolso) que el PUT añade a un pedido existente: la de la mercancía viva en BD (la menor
        /// entre las líneas de producto en presupuesto/pendiente/en curso), no la que traiga el DTO.
        /// Si no hay ninguna (pedido sin productos vivos), se usa la del DTO. Con la del DTO, un cambio
        /// de fecha que el servidor no aplica a las líneas con picking dejaba la línea de portes sola
        /// en la fecha nueva (pedido 926673).
        /// </summary>
        public static DateTime FechaEntregaLineaCuentaContable(IEnumerable<LinPedidoVta> lineasBD, DateTime fechaDto)
        {
            var fechasProductosVivos = (lineasBD ?? Enumerable.Empty<LinPedidoVta>())
                .Where(l => l.TipoLinea == Constantes.TiposLineaVenta.PRODUCTO && EsEstadoVivoCuentaContable(l.Estado))
                .Select(l => l.Fecha_Entrega)
                .ToList();
            return fechasProductosVivos.Any() ? fechasProductosVivos.Min() : fechaDto;
        }

        /// <summary>
        /// NestoAPI#580: la línea de la que copia almacén, delegación, forma de venta, ESTADO y fecha una
        /// línea de cuenta contable nueva (portes o comisión contra reembolso): la primera que aún queda
        /// por servir (presupuesto, pendiente o en curso). Null si ya no queda ninguna: entonces no hay
        /// nada que enviar ni portes que cobrar.
        ///
        /// Antes se copiaba de la primera línea del pedido, fuera cual fuera. En el pedido 926291 esa
        /// línea ya estaba en albarán, los portes nacieron en estado 2 SIN albarán, la agrupación de fin
        /// de mes (que une por Nº Albarán) los dejó solos y se facturaron sin albarán (NV2616067).
        /// </summary>
        public static Models.PedidosVenta.LineaPedidoVentaDTO LineaReferenciaCuentaContable(IEnumerable<Models.PedidosVenta.LineaPedidoVentaDTO> lineas)
            => lineas?.FirstOrDefault(l => EsEstadoVivoCuentaContable(l.estado));

        /// <summary>
        /// La línea de portes que el PUT de un pedido añade cuando hacen falta y no lleva ninguna viva. Toma almacén,
        /// estado y demás de una línea aún por servir (<see cref="LineaReferenciaCuentaContable"/>), como el reembolso
        /// desde NestoAPI#580; null si no queda ninguna: no se añaden portes a lo ya servido. Antes tomaba la primera
        /// línea, y en un pedido ya albaranado nacía en estado 2 y la guarda de CrearLineaVta tumbaba el guardado
        /// (pedidos 928974, 928975 y 928977 al poner «Su pedido», 21/10/26; 927608 el 20/10).
        /// </summary>
        public static Models.PedidosVenta.LineaPedidoVentaDTO CrearLineaPortesPut(ResultadoPortes resultado,
            IEnumerable<Models.PedidosVenta.LineaPedidoVentaDTO> lineasDto, IEnumerable<LinPedidoVta> lineasBD, string iva)
        {
            var referencia = LineaReferenciaCuentaContable(lineasDto);
            if (resultado == null || referencia == null)
            {
                return null;
            }
            return new Models.PedidosVenta.LineaPedidoVentaDTO
            {
                tipoLinea = Constantes.TiposLineaVenta.CUENTA_CONTABLE,
                almacen = referencia.almacen,
                Producto = resultado.CuentaPortes,
                Cantidad = 1,
                delegacion = referencia.delegacion,
                formaVenta = referencia.formaVenta,
                estado = referencia.estado,
                texto = "Portes",
                PrecioUnitario = resultado.ImportePortes,
                iva = iva,
                vistoBueno = true,
                usuario = referencia.usuario,
                // NestoAPI#508: la fecha de la mercancía viva en BD, no la del DTO.
                fechaEntrega = FechaEntregaLineaCuentaContable(lineasBD, referencia.fechaEntrega)
            };
        }

        /// <summary>
        /// Gestiona las líneas de portes y comisión reembolso en un pedido DTO.
        /// Añade o quita líneas según corresponda.
        /// Devuelve true si se modificaron las líneas.
        /// </summary>
        public static ResultadoGestionPortes GestionarLineasPortes(
            ICollection<Models.PedidosVenta.LineaPedidoVentaDTO> lineas,
            ResultadoPortes resultado,
            string iva,
            IEnumerable<Models.PedidosBase.ParametrosIvaBase> parametrosIva)
        {
            var resultadoGestion = new ResultadoGestionPortes();

            // Buscar líneas existentes de portes (cuentas 624xxx). Excluimos las líneas cuyo
            // texto contiene "reembolso" porque la cuenta de comisión reembolso también empieza
            // por 624 y, sin este filtro, se confundiría con una línea de portes (issue #159).
            var lineaPortesExistente = lineas.FirstOrDefault(l =>
                l.tipoLinea == Constantes.TiposLineaVenta.CUENTA_CONTABLE &&
                l.Producto != null &&
                l.Producto.Trim().StartsWith("624") &&
                !(l.texto != null && l.texto.IndexOf("reembolso", StringComparison.OrdinalIgnoreCase) >= 0) &&
                // NestoAPI#918 corte 2: la condonación del club no es la línea de portes
                !Club.ReglaCondonacionPortesClub.EsTextoCondonacion(l.texto));

            // Buscar línea existente de comisión reembolso
            var lineaReembolsoExistente = lineas.FirstOrDefault(l =>
                l.tipoLinea == Constantes.TiposLineaVenta.CUENTA_CONTABLE &&
                l.Producto != null &&
                l.Producto.Trim() == Constantes.Cuentas.CUENTA_PORTES_VENTA_GENERAL &&
                l.texto != null &&
                l.texto.IndexOf("reembolso", StringComparison.OrdinalIgnoreCase) >= 0);

            // Gestionar línea de portes
            if (resultado.ImportePortes > 0 && !resultado.PortesGratis)
            {
                if (lineaPortesExistente == null)
                {
                    var lineaReferencia = LineaReferenciaCuentaContable(lineas);
                    if (lineaReferencia != null)
                    {
                        var lineaPortes = CrearLineaPortes(resultado, lineaReferencia, iva, parametrosIva);
                        lineas.Add(lineaPortes);
                        resultadoGestion.Modificado = true;
                    }
                }
            }
            else if (lineaPortesExistente != null && lineaPortesExistente.id == 0 &&
                     !Constantes.FormasVenta.EsCanalExterno(lineaPortesExistente.formaVenta))
            {
                // Solo quitar si es línea nueva (id == 0) y no viene de un canal externo.
                // Los canales externos (Amazon, TiendaOnline, etc.) gestionan sus propios portes.
                resultadoGestion.ImportePortesEliminados = lineaPortesExistente.PrecioUnitario;
                lineas.Remove(lineaPortesExistente);
                resultadoGestion.Modificado = true;
            }

            // Gestionar línea de comisión reembolso
            if (resultado.ComisionReembolso > 0 && resultado.EsContraReembolso)
            {
                if (lineaReembolsoExistente == null)
                {
                    var lineaReferencia = LineaReferenciaCuentaContable(lineas);
                    if (lineaReferencia != null)
                    {
                        var lineaReembolso = CrearLineaReembolso(resultado, lineaReferencia, iva, parametrosIva);
                        lineas.Add(lineaReembolso);
                        resultadoGestion.Modificado = true;
                    }
                }
            }
            else if (lineaReembolsoExistente != null)
            {
                // A diferencia de la línea de portes (que se protege con id==0 para no borrar
                // portes traídos por canales externos como Amazon), la línea de comisión por
                // reembolso solo la genera NestoAPI. Si CalcularPortes dice que ya no procede
                // (ej. NoCobrarComisionReembolso=true en el PUT) hay que quitarla del DTO
                // siempre, persistida o no, para que el correo de modificación no la siga
                // mostrando después de que el PUT la haya borrado de BD.
                lineas.Remove(lineaReembolsoExistente);
                resultadoGestion.Modificado = true;
            }

            return resultadoGestion;
        }

        private static Models.PedidosVenta.LineaPedidoVentaDTO CrearLineaPortes(
            ResultadoPortes resultado,
            Models.PedidosVenta.LineaPedidoVentaDTO lineaReferencia,
            string iva,
            IEnumerable<Models.PedidosBase.ParametrosIvaBase> parametrosIva)
        {
            var linea = new Models.PedidosVenta.LineaPedidoVentaDTO
            {
                tipoLinea = Constantes.TiposLineaVenta.CUENTA_CONTABLE,
                almacen = lineaReferencia.almacen,
                Producto = resultado.CuentaPortes,
                Cantidad = 1,
                delegacion = lineaReferencia.delegacion,
                formaVenta = lineaReferencia.formaVenta,
                estado = lineaReferencia.estado,
                texto = "Portes",
                PrecioUnitario = resultado.ImportePortes,
                iva = iva,
                vistoBueno = true,
                usuario = lineaReferencia.usuario,
                fechaEntrega = lineaReferencia.fechaEntrega
            };

            AsignarIva(linea, iva, parametrosIva);
            return linea;
        }

        private static Models.PedidosVenta.LineaPedidoVentaDTO CrearLineaReembolso(
            ResultadoPortes resultado,
            Models.PedidosVenta.LineaPedidoVentaDTO lineaReferencia,
            string iva,
            IEnumerable<Models.PedidosBase.ParametrosIvaBase> parametrosIva)
        {
            var linea = new Models.PedidosVenta.LineaPedidoVentaDTO
            {
                tipoLinea = Constantes.TiposLineaVenta.CUENTA_CONTABLE,
                almacen = lineaReferencia.almacen,
                Producto = resultado.CuentaReembolso,
                Cantidad = 1,
                delegacion = lineaReferencia.delegacion,
                formaVenta = lineaReferencia.formaVenta,
                estado = lineaReferencia.estado,
                texto = Constantes.Portes.TEXTO_COMISION_REEMBOLSO,
                PrecioUnitario = resultado.ComisionReembolso,
                iva = iva,
                vistoBueno = true,
                usuario = lineaReferencia.usuario,
                fechaEntrega = lineaReferencia.fechaEntrega
            };

            AsignarIva(linea, iva, parametrosIva);
            return linea;
        }

        private static void AsignarIva(
            Models.PedidosVenta.LineaPedidoVentaDTO linea,
            string iva,
            IEnumerable<Models.PedidosBase.ParametrosIvaBase> parametrosIva)
        {
            if (parametrosIva != null && parametrosIva.Any() && !string.IsNullOrEmpty(iva))
            {
                var parametro = parametrosIva.SingleOrDefault(p => p.CodigoIvaProducto == iva.Trim());
                if (parametro != null)
                {
                    linea.PorcentajeIva = parametro.PorcentajeIvaProducto;
                    linea.PorcentajeRecargoEquivalencia = parametro.PorcentajeRecargoEquivalencia;
                }
            }
        }

        /// <summary>
        /// NestoAPI#436: los datos con los que se calculan los portes de un pedido. Estaban escritos
        /// dos veces (POST y PUT de PedidosVenta) y el carrito de la app sería la tercera; que se
        /// separasen significaría enseñarle al cliente un importe de envío distinto del que acaba
        /// llevando su pedido.
        /// </summary>
        /// <param name="anadirPortes">
        /// Lo decide el llamante con <c>PedidosVentaController.DebeAnadirPortes</c>, porque depende
        /// de quién sea el usuario (solo Almacén y Compras pueden suprimirlos).
        /// </param>
        public static PedidoPortesInput ConstruirInput(
            Models.PedidosVenta.PedidoVentaDTO pedido,
            string codigoPostal,
            decimal baseImponibleProductos,
            bool anadirPortes)
        {
            return new PedidoPortesInput
            {
                CodigoPostal = codigoPostal,
                Ruta = pedido.ruta?.Trim(),
                FormaPago = pedido.formaPago?.Trim(),
                PlazosPago = pedido.plazosPago?.Trim(),
                CCC = pedido.ccc,
                PeriodoFacturacion = pedido.periodoFacturacion?.Trim(),
                NotaEntrega = pedido.notaEntrega,
                EsCanalExterno = false,
                Iva = pedido.iva?.Trim(),
                BaseImponibleProductos = baseImponibleProductos,
                AnadirPortes = anadirPortes,
                FechaPedido = pedido.fecha,
                NoCobrarComisionReembolso = pedido.NoCobrarComisionReembolso
            };
        }

        /// <summary>
        /// Calcula la base imponible de solo productos (excluyendo líneas de cuentas contables tipo portes).
        /// Esta sobrecarga cuenta TODAS las líneas de producto: equivale al caso "servir junto" (una
        /// única entrega). Para aplicar la exclusión de líneas sobre pedido usar la sobrecarga con
        /// servirJunto + IGestorStocks.
        /// </summary>
        public static decimal CalcularBaseImponibleProductos(IEnumerable<Models.PedidosVenta.LineaPedidoVentaDTO> lineas)
        {
            return LineasParaBasePortes(lineas).Sum(l => l.BaseImponible);
        }

        /// <summary>
        /// Calcula la base imponible para portes aplicando la regla de "sobre pedido" (NestoAPI#211),
        /// replicando el comportamiento del picking en el alta del pedido:
        /// - Servir junto MARCADO: es una única entrega, así que TODAS las líneas cuentan
        ///   (incondicionalmente, sin exigir stock confirmado).
        /// - Servir junto DESMARCADO: cada línea va por su cuenta; se excluyen las líneas de producto
        ///   "sobre pedido" (estado != 0 sin stock suficiente en el almacén del pedido), que irán en una
        ///   entrega posterior y por tanto no suman a esta entrega para el umbral de portes.
        /// </summary>
        public static decimal CalcularBaseImponibleProductos(
            IEnumerable<Models.PedidosVenta.LineaPedidoVentaDTO> lineas,
            bool servirJunto,
            IGestorStocks gestorStocks)
        {
            decimal baseCompleta = CalcularBaseImponibleProductos(lineas);
            if (servirJunto || gestorStocks == null)
            {
                return baseCompleta;
            }

            // Issue #299 (espejo del backstop del picking): si los productos del pedido llegan a
            // IMPORTE_SIN_PORTES nunca hay portes, así que no procede excluir nada por sobre pedido
            // (GestorImportesMinimos.LosProductosDelPedidoOriginalLlegabanAlImporteSinPortes).
            if (baseCompleta >= GestorImportesMinimos.IMPORTE_SIN_PORTES)
            {
                return baseCompleta;
            }

            return LineasParaBasePortes(lineas)
                .Where(l => !EsLineaSobrePedidoEnAlmacen(l, gestorStocks))
                .Sum(l => l.BaseImponible);
        }

        // Líneas que entran en la base de portes: productos y cuentas contables que NO son portes/reembolso.
        // NestoAPI#593 (TNV): tampoco la línea del cheque regalo. El cheque es un descuento sobre un pedido que ya supera
        // el mínimo del canje (250 €); si restara de la base, un pedido que llega justo al envío gratis (400 € en
        // Canarias) pasaría a pagar portes por usar el cheque. Vale igual para el carrito de la app, POST y PUT.
        // NestoAPI#613: el cupón de evento, igual («solo productos: no reduce cursos ni portes»).
        private static IEnumerable<Models.PedidosVenta.LineaPedidoVentaDTO> LineasParaBasePortes(
            IEnumerable<Models.PedidosVenta.LineaPedidoVentaDTO> lineas)
        {
            // Incidencia 1537 (01/12/26): la regla es UNA para el guardado, la consulta del detalle y el picking (ReglaBasePortes).
            string productoCupon = Cupones.ReglasCupon.ProductoCupon;
            return lineas
                .Where(l => l != null)
                // NestoAPI#691: los cursos de la plantilla van en un pedido aparte: no suman para los portes del de productos
                .Where(l => !Eventos.ReglasCursosPlantilla.EsLineaConEvento(l))
                .Where(l => ReglaBasePortes.Cuenta(l, productoCupon));
        }

        /// <summary>
        /// Incidencia 1537 (pedido 931694, 01/12/26): la base de portes de un pedido YA GUARDADO, la que enseña el detalle del pedido
        /// (GET api/PedidosVenta/CalcularPortes). Líneas vivas (pendiente a en curso) que no son sobre pedido (o son parciales) y
        /// que cuentan según <see cref="ReglaBasePortes"/>: el cupón y el cheque regalo no restan (antes el cupón sí: el 931694, con
        /// 101,39 € de productos y un cupón de −82,64, decía «faltan 81,25 €» y 7 € de portes que el guardado no había puesto).
        /// </summary>
        public static decimal BaseImponibleProductosGuardado(IEnumerable<LinPedidoVta> lineas, string productoCupon,
            ICollection<string> productosCheque, bool cuponReduceBasePortes)
        {
            return (lineas ?? Enumerable.Empty<LinPedidoVta>())
                .Where(l => l != null &&
                            l.Estado >= Constantes.EstadosLineaVenta.PENDIENTE &&
                            l.Estado <= Constantes.EstadosLineaVenta.EN_CURSO &&
                            (l.EstadoProducto == Constantes.Productos.ESTADO_NO_SOBRE_PEDIDO || l.LineaParcial))
                .Where(l => ReglaBasePortes.Cuenta(l, productoCupon, productosCheque, cuponReduceBasePortes))
                .Sum(l => l.Base_Imponible);
        }

        // Una línea de PRODUCTO es "sobre pedido en el almacén" si el estado del PRODUCTO != 0 y no
        // hay stock suficiente en el almacén del pedido. Las cuentas contables (no portes) nunca se
        // excluyen. Solo se consulta el stock para productos con estado != 0 (estado 0 nunca es
        // sobre pedido), para no añadir consultas innecesarias en el caso normal.
        // Issue #299: aquí se usaba linea.estado, que es el estado de la LÍNEA de venta (-1/1...),
        // no el del producto: toda línea viva pasaba el filtro y el chequeo de stock excluía de la
        // base productos normales sin stock → portes indebidos. EstadoProducto null (clientes que
        // no lo envían y el servidor no pudo resolver) se trata como NO sobre pedido: mejor perder
        // una exclusión que cobrar portes de más.
        private static bool EsLineaSobrePedidoEnAlmacen(
            Models.PedidosVenta.LineaPedidoVentaDTO linea, IGestorStocks gestorStocks)
        {
            short estadoProducto = linea.EstadoProducto ?? Constantes.Productos.ESTADO_NO_SOBRE_PEDIDO;
            if (linea.tipoLinea != Constantes.TiposLineaVenta.PRODUCTO ||
                estadoProducto == Constantes.Productos.ESTADO_NO_SOBRE_PEDIDO)
            {
                return false;
            }

            int stockAlmacen = gestorStocks.Stock(linea.Producto?.Trim(), linea.almacen?.Trim());
            return EsSobrePedidoParaPortes(
                estadoProducto, linea.Cantidad, stockAlmacen,
                stockDisponibleTodosAlmacenes: 0, servirJunto: false);
        }

        /// <summary>
        /// Determina si una línea es "sobre pedido" a efectos del cálculo de portes.
        /// Un producto de estado 0 nunca es sobre pedido.
        /// Un producto de estado != 0 es sobre pedido solo si no hay stock suficiente:
        /// - Con servirJunto: se mira el stock de todos los almacenes
        /// - Sin servirJunto: se mira solo el stock del almacén del pedido
        /// </summary>
        public static bool EsSobrePedidoParaPortes(short estadoProducto, int cantidadPedida,
            int stockDisponibleAlmacen, int stockDisponibleTodosAlmacenes, bool servirJunto)
        {
            if (estadoProducto == Constantes.Productos.ESTADO_NO_SOBRE_PEDIDO)
            {
                return false;
            }

            int stockRelevante = servirJunto ? stockDisponibleTodosAlmacenes : stockDisponibleAlmacen;
            return stockRelevante < cantidadPedida;
        }
    }
}
