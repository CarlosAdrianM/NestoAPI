using NestoAPI.Infraestructure.Vendedores;
using NestoAPI.Infraestructure.Clientes.AccesoApp;
using NestoAPI.Models;
using NestoAPI.Models.PedidosVenta;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Mail;
using System.Text;
using System.Threading.Tasks;
using System.Transactions;

namespace NestoAPI.Infraestructure
{
    public class GestorPresupuestos
    {
        /// <summary>NestoAPI#706: UTM de los enlaces a la tienda del correo de pedido.</summary>
        internal const string UTM_SOURCE_CORREO_PEDIDO = "nesto";
        internal const string UTM_CAMPAIGN_CORREO_PEDIDO = "correo_pedido";

        /// <summary>NestoAPI#706: el enlace a la ficha que lleva cada línea del correo de pedido. Null = sin enlace.</summary>
        internal static string EnlaceProductoCorreo(string rutaEnlace)
            => EnlacesTienda.ConUtm(rutaEnlace, UTM_SOURCE_CORREO_PEDIDO, EnlacesTienda.MEDIUM_EMAIL, UTM_CAMPAIGN_CORREO_PEDIDO);

        // Carlos 10/01/24: esto hay que refactorizarlo para poder hacerle tests
        // deben entrar ambos campos por inyección de dependencias
        private readonly NVEntities db = new NVEntities();
        private readonly IServicioVendedores servicioVendedores = new ServicioVendedores();
        private readonly IServicioGestorStocks servicioGestorStocks;
        private readonly IServicioCorreoElectronico servicioCorreo;
        private readonly Func<string, Task<string>> rutaImagenProvider;

        private readonly PedidoVentaDTO pedido;
        private readonly RespuestaValidacion respuestaValidacion;
        private readonly string TEXTO_PEDIDO;

        private string nombreVendedorCabecera = "";
        private string nombreVendedorPeluqueria = "";

        public GestorPresupuestos(PedidoVentaDTO pedido) : this(pedido, null)
        {
        }

        /// <summary>
        /// Presupuesto 927312 (29/09/26): el color del correo es «stock − pendientes de entregar» y da por hecho que
        /// las unidades de la línea ya están en pendientes. Las de un PRESUPUESTO no lo están (estado −3), así que
        /// con 0 de stock salía 0 ≥ 0 = verde. En esas líneas hay que descontar su propia cantidad.
        /// </summary>
        internal static int CantidadParaColorStock(LineaPedidoVentaDTO linea)
            => linea != null && linea.estado == Constantes.EstadosLineaVenta.PRESUPUESTO ? linea.Cantidad : 0;

        /// <summary>Pedido 925901: el color de una línea del correo y lo que cuelga de él.</summary>
        internal sealed class StockLineaCorreo
        {
            public string Color;
            /// <summary>La situación según el motor de la fecha de entrega a la agencia; null = color de <see cref="GestorStocks.ColorStock(string, string, int)"/> (respaldo).</summary>
            public Infraestructure.PedidosVenta.SituacionStockLineaCorreo? DelMotor;
            /// <summary>Tiene que venir de una tienda: reservas y el «¡¡¡ ATENCIÓN !!!» del modo de entrega.</summary>
            public bool TieneQueVenir;
            /// <summary>Falta de verdad (roja): NestoAPI#507 y el «¡¡¡ ATENCIÓN !!!».</summary>
            public bool FaltaStock;
        }

        /// <summary>
        /// Pedido 925901 (18/11/26, decisión de Carlos): el color de la línea sale del MISMO motor que el pie «Entrega a la agencia…
        /// Por qué:» (<see cref="FechaEntregaAgencia"/>, regla <see cref="Infraestructure.PedidosVenta.ReglaColorLineaCorreo"/>) cuando lo
        /// hay para ella; si no (presupuesto, línea que no es de Algete o ya servida, el motor falló o no la trae), de
        /// <see cref="GestorStocks.ColorStock(string, string, int)"/> como siempre. Un kit que se desmonta o un pack que se monta en
        /// Algete va en rosa pero no cuenta como «tiene que venir»: sale de Algete como lo libre, ni se reserva ni parte el pedido.
        /// </summary>
        internal StockLineaCorreo StockDeLinea(LineaPedidoVentaDTO linea, GestorStocks gestorStocks)
        {
            if (linea == null || linea.tipoLinea != Constantes.TiposLineaVenta.PRODUCTO)
            {
                return new StockLineaCorreo { Color = "black" };
            }
            Infraestructure.PedidosVenta.SituacionStockLineaCorreo? delMotor =
                Infraestructure.PedidosVenta.ReglaColorLineaCorreo.DeLinea(linea, FechaEntregaAgencia, pedido.EsPresupuesto);
            if (delMotor.HasValue)
            {
                return new StockLineaCorreo
                {
                    Color = Infraestructure.PedidosVenta.ReglaColorLineaCorreo.Color(delMotor.Value),
                    DelMotor = delMotor,
                    TieneQueVenir = delMotor.Value == Infraestructure.PedidosVenta.SituacionStockLineaCorreo.TieneQueVenir,
                    FaltaStock = delMotor.Value == Infraestructure.PedidosVenta.SituacionStockLineaCorreo.FaltaStock
                };
            }
            string color = gestorStocks.ColorStock(linea.Producto, linea.almacen, CantidadParaColorStock(linea));
            return new StockLineaCorreo
            {
                Color = color,
                TieneQueVenir = color == Infraestructure.PedidosVenta.ReglaColorLineaCorreo.ROSA,
                FaltaStock = color == Infraestructure.PedidosVenta.ReglaColorLineaCorreo.ROJO
            };
        }

        /// <summary>Pedido 925901: si falta stock de algo (NestoAPI#507) y si tiene que venir algo de una tienda, de los mismos colores que las líneas.</summary>
        internal static (bool faltaStockDeAlgo, bool tieneQueVenirAlgunProducto) ResumenStock(IEnumerable<StockLineaCorreo> lineas)
        {
            List<StockLineaCorreo> lista = (lineas ?? Enumerable.Empty<StockLineaCorreo>()).Where(l => l != null).ToList();
            return (lista.Any(l => l.FaltaStock), lista.Any(l => l.TieneQueVenir));
        }

        /// <summary>
        /// NestoAPI#335: avisos operativos acumulados durante el guardado (p. ej. "se quitó la
        /// comisión de reembolso pero el envío de agencia sigue con su importe"). Se pintan
        /// destacados al principio del correo para que el usuario pueda controlar el cambio.
        /// </summary>
        public List<string> Avisos { get; } = new List<string>();

        /// <summary>
        /// NestoAPI#606 (09/10): la fecha de entrega a la agencia del pedido (la calcula el controlador con
        /// <c>IServicioFechaEntregaAgencia</c>, la MISMA que se guarda como prometida en el alta). Null = el correo sale sin la sección.
        /// </summary>
        public FechaEntregaAgenciaDTO FechaEntregaAgencia { get; set; }

        /// <summary>
        /// NestoAPI#606: la prometida se acaba de dar en esta operación (alta, o presupuesto que pasa a pedido): el correo la
        /// enseña como la que se le ha dicho al cliente, sin «antes → ahora».
        /// </summary>
        public bool FechaEntregaAgenciaRecienPrometida { get; set; }

        /// <summary>
        /// Caso 931007: los productos añadidos a un pedido en preparación que se han pedido a Almacén para el envío de hoy (PedirAlmacen). El
        /// desglose los pinta como «Añadido después de sacar el picking (pendiente de que Almacén diga si entra en el envío de hoy)».
        /// </summary>
        public ISet<string> ProductosPendientesDeAlmacen { get; set; }

        /// <summary>
        /// Genera el bloque HTML de avisos destacados (amarillo). Estático y puro para poder
        /// testearlo sin montar el correo entero (mismo patrón que GenerarHtmlFechaEntregaComun).
        /// </summary>
        internal static string GenerarHtmlAvisos(IReadOnlyCollection<string> avisos)
        {
            if (avisos == null || avisos.Count == 0)
            {
                return string.Empty;
            }
            StringBuilder s = new StringBuilder();
            foreach (string aviso in avisos)
            {
                _ = s.AppendLine("<p style=\"background-color:#fff3cd; border:2px solid #ffc107; padding:10px\"><b>&#9888; " +
                    System.Net.WebUtility.HtmlEncode(aviso) + "</b></p>");
            }
            return s.ToString();
        }

        public GestorPresupuestos(PedidoVentaDTO pedido, RespuestaValidacion respuestaValidacion)
        {
            this.pedido = pedido;
            this.respuestaValidacion = respuestaValidacion;
            TEXTO_PEDIDO = pedido.EsPresupuesto ? "Presupuesto" : "Pedido";
            servicioGestorStocks = new ServicioGestorStocks();
            servicioCorreo = new ServicioCorreoElectronico(); // En producción, sin logger
            rutaImagenProvider = ProductoDTO.RutaImagen;
            // Pedidos lentos (01/12/26): en producción, el interruptor (encendido por defecto)
            CorreoPorHangfire = PedidosVenta.InterruptorCorreoPedidoHangfire.Encendido;
        }

        /// <summary>
        /// Pedidos lentos (Carlos 01/12/26): el correo sale por Hangfire (<see cref="PedidosVenta.CorreoPedidoJobs"/>) en vez de dentro de
        /// la petición. En producción, el interruptor «PedidoVenta.CorreoPorHangfire»; con el constructor de los tests, apagado (como antes).
        /// </summary>
        internal Func<bool> CorreoPorHangfire { get; set; } = () => false;

        /// <summary>El enlace de cada producto en la tienda (GET a la web). Sustituible en los tests.</summary>
        internal Func<string, Task<string>> RutaEnlaceProvider { get; set; } = ProductoDTO.RutaEnlace;

        /// <summary>Encola el correo ya montado y devuelve el id del job. Sustituible en los tests; lanza si Hangfire no lo acepta.</summary>
        internal Func<PedidosVenta.CorreoPedidoPendiente, string> EncolarCorreo { get; set; } = PedidosVenta.CorreoPedidoJobs.Encolar;

        /// <summary>El último <see cref="EnviarCorreo(string)"/> lo dejó encolado en Hangfire (no salió en la petición).</summary>
        public bool CorreoEncolado { get; private set; }

        /// <summary>
        /// El último <see cref="EnviarCorreo(string)"/> se hizo dentro de una transacción ambiente (unir pedidos, pedido nuevo de una
        /// ampliación, cambio de cliente): el correo se encola cuando se confirme y no sale si se deshace.
        /// </summary>
        public bool CorreoEsperaATransaccion { get; private set; }

        /// <summary>Lo que se encoló (o se mandó en la petición porque no se pudo encolar). Para los tests.</summary>
        internal PedidosVenta.CorreoPedidoPendiente CorreoPendiente { get; private set; }

        public GestorPresupuestos(
            PedidoVentaDTO pedido,
            RespuestaValidacion respuestaValidacion,
            NVEntities db,
            IServicioVendedores servicioVendedores,
            IServicioGestorStocks servicioGestorStocks,
            IServicioCorreoElectronico servicioCorreo = null,
            Func<string, Task<string>> rutaImagenProvider = null)
        {
            this.pedido = pedido;
            this.respuestaValidacion = respuestaValidacion;
            this.db = db;
            this.servicioVendedores = servicioVendedores;
            this.servicioGestorStocks = servicioGestorStocks;
            this.servicioCorreo = servicioCorreo;
            this.rutaImagenProvider = rutaImagenProvider ?? ProductoDTO.RutaImagen;
            TEXTO_PEDIDO = pedido.EsPresupuesto ? "Presupuesto" : "Pedido";
        }

        public async Task EnviarCorreo()
        {
            await EnviarCorreo("Nuevo");
        }

        // Correo del vendedor con fallback a INFORMATICA cuando el vendedor no existe (pedido sin vendedor
        // válido) o no tiene mail. Antes, un vendedor null provocaba NullReferenceException al enviar el
        // correo del pedido/presupuesto (NestoAPI#272).
        internal static string CorreoVendedorOInformatica(Vendedor vendedor)
            => !string.IsNullOrWhiteSpace(vendedor?.Mail) ? vendedor.Mail.Trim() : Constantes.Correos.INFORMATICA;

        public async Task EnviarCorreo(string tipoCorreo)
        {
            CorreoEncolado = false;
            CorreoEsperaATransaccion = false;
            CorreoPendiente = null;
            if (pedido.Lineas.Count == 0)
            {
                return;
            }
            bool porHangfire;
            try
            {
                porHangfire = CorreoPorHangfire?.Invoke() ?? false;
            }
            catch
            {
                porHangfire = false;
            }
            PedidosVenta.CorreoPedidoPendiente pendiente = porHangfire ? PedidosVenta.CorreoPedidoPendiente.Nuevo(pedido.numero, pedido.cliente) : null;

            MailMessage mail = new MailMessage
            {
                From = new MailAddress("nesto@nuevavision.es")
            };

            string correoVendedor = null;
            string correoVendedorPeluqueria = null;
            string correoUsuario = null;

            // Miramos si ponemos copia al vendedor de la cabecera. OJO: el vendedor puede ser null si el
            // pedido no tiene un vendedor válido (p.ej. aún sin asignar al crearlo), en cuyo caso el correo
            // cae a INFORMATICA en vez de reventar con NRE (NestoAPI#272).
            Vendedor vendedor = db.Vendedores.SingleOrDefault(v => v.Empresa == pedido.empresa && v.Número == pedido.vendedor);
            correoVendedor = CorreoVendedorOInformatica(vendedor);
            bool tieneLineasNoPeluqueria = db.LinPedidoVtas.Any(l => l.Empresa == pedido.empresa && l.Número == pedido.numero && l.Grupo != "PEL" && l.Base_Imponible != 0);
            if (tieneLineasNoPeluqueria)
            {
                mail.To.Add(new MailAddress(correoVendedor.ToLower()));
                nombreVendedorCabecera = vendedor?.Descripción?.Trim();
                var jefeVentas = await servicioVendedores.JefeEquipo(Constantes.Empresas.EMPRESA_POR_DEFECTO, pedido.vendedor);
                if (!(jefeVentas is null))
                {
                    var jefeVentasVendedor = db.Vendedores.SingleOrDefault(v => v.Empresa == Constantes.Empresas.EMPRESA_POR_DEFECTO && v.Número == jefeVentas.vendedor);
                    var correoJefeVentas = CorreoVendedorOInformatica(jefeVentasVendedor);
                    mail.CC.Add(new MailAddress(correoJefeVentas.ToLower()));
                }
            }

            // Miramos si ponemos copia al vendedor de peluquería
            bool tieneLineasPeluqueria = db.LinPedidoVtas.Any(l => l.Empresa == pedido.empresa && l.Número == pedido.numero && l.Grupo == "PEL" && l.Base_Imponible != 0);
            if (tieneLineasPeluqueria)
            {
                string numeroVendedorPeluqueria = db.VendedoresPedidosGruposProductos.SingleOrDefault(v => v.Empresa == pedido.empresa && v.Pedido == pedido.numero)?.Vendedor;
                Vendedor vendedorPeluqueria = db.Vendedores.SingleOrDefault(v => v.Empresa == pedido.empresa && v.Número == numeroVendedorPeluqueria);
                if (vendedorPeluqueria == null)
                {
                    vendedorPeluqueria = vendedor;
                }
                correoVendedorPeluqueria = (vendedorPeluqueria != null && vendedorPeluqueria.Mail != null) ? vendedorPeluqueria.Mail.Trim().ToLower() : correoVendedor;
                mail.To.Add(new MailAddress(correoVendedorPeluqueria));
                nombreVendedorPeluqueria = vendedorPeluqueria?.Descripción?.Trim();
            }

            // Miramos si ponemos al usuario que metió el pedido
            ParametroUsuario parametroUsuario;
            string usuarioParametro = pedido.Usuario.Substring(pedido.Usuario.IndexOf("\\") + 1);
            if (usuarioParametro != null)
            {
                parametroUsuario = db.ParametrosUsuario.SingleOrDefault(p => p.Empresa == pedido.empresa && p.Usuario == usuarioParametro && p.Clave == Parametros.Claves.CorreoDefecto);
                correoUsuario = parametroUsuario != null ? parametroUsuario.Valor : Constantes.Correos.INFORMATICA;
                if (correoUsuario != null && correoUsuario.Trim() != "")
                {
                    correoUsuario = correoUsuario.Trim().ToLower(); 
                    mail.CC.Add(correoUsuario);
                }
            }

            if (pedido.cliente == Constantes.ClientesEspeciales.EL_EDEN)
            {
                return;
            }
            mail.CC.Add("carlosadrian@nuevavision.es");
            mail.CC.Add("manuelrodriguez@nuevavision.es");
            if (LlevaCopiaAlJefeDeAlmacenPorIvaEnBlanco(tipoCorreo, pedido.iva))
            {
                mail.CC.Add(Constantes.Correos.JEFE_ALMACEN);
            }

            // Carlos 23/10/25: Agregar almacenes con reservas en copia
            // En modificaciones, incluimos tanto los almacenes que tenían reservas antes como los que las tienen ahora
            HashSet<string> almacenesParaCC = new HashSet<string>();

            if (tipoCorreo == "Modificación")
            {
                // Almacenes que TENÍAN reservas antes (para que sepan que algo cambió)
                HashSet<string> almacenesAnteriores = ObtenerAlmacenesConReservasAnteriores();
                foreach (string almacen in almacenesAnteriores)
                {
                    _ = almacenesParaCC.Add(almacen);
                }
            }

            // Almacenes que TIENEN reservas ahora (para nuevo pedido o para modificación)
            HashSet<string> almacenesActuales = ObtenerAlmacenesConReservas();
            foreach (string almacen in almacenesActuales)
            {
                _ = almacenesParaCC.Add(almacen);
            }

            // Añadir los correos de los almacenes
            foreach (string almacen in almacenesParaCC)
            {
                string correoAlmacen = ObtenerCorreoAlmacen(almacen);
                if (!string.IsNullOrEmpty(correoAlmacen))
                {
                    mail.CC.Add(correoAlmacen);
                }
            }

            mail.Subject = AsuntoCorreo(TEXTO_PEDIDO, pedido);
            var (tabla, faltaFotoProducto) = await GenerarTablaHTML(pedido, tipoCorreo, pendiente);
            mail.Body = tabla.ToString();
            mail.IsBodyHtml = true;
            if (pedido.Lineas.FirstOrDefault().almacen == Constantes.Almacenes.REINA)
            {
                mail.CC.Add(Constantes.Correos.TIENDA_REINA);
            }
            else if (pedido.Lineas.FirstOrDefault().almacen == Constantes.Almacenes.ALCOBENDAS)
            {
                mail.CC.Add(Constantes.Correos.TIENDA_ALCOBENDAS);
            }
            if (pedido.ruta == Constantes.Pedidos.RUTA_GLOVO)
            {
                mail.Subject = "[Entrega en 2h] " + mail.Subject;
                mail.Priority = MailPriority.High;
            }
            // NestoAPI#170: detectamos la foto ausente inspeccionando las líneas de
            // producto (tipoLinea=1), no el body del correo. El chequeo anterior
            // (Body.Contains) daba falsos positivos cuando cualquier texto del correo
            // casaba con los patrones, por eso tiendaonline recibía copias innecesarias.
            if (faltaFotoProducto ||
                pedido.Lineas.First().formaVenta == Constantes.FormasVenta.AMAZON ||
                pedido.Lineas.First().formaVenta == Constantes.FormasVenta.TIENDA_ONLINE)
            {
                mail.CC.Add(Constantes.Correos.TIENDA_ONLINE);
            }
            else if (pendiente != null)
            {
                // Pedidos lentos: la foto la mira el job; si falta alguna, pone esta copia él
                pendiente.CopiaTiendaOnlineSiFaltaFoto = true;
            }
            PlazoPago plazoPagoPedido = db.PlazosPago
                .SingleOrDefault(f => f.Empresa == pedido.empresa && f.Número == pedido.plazosPago);

            // Si se podría servir en varias entregas, ponemos en copia a administración — pero
            // SOLO si los plazos generan MÁS DE UN EFECTO (regla Carlos 20/08/26): con contado
            // o un único plazo se puede aplicar esa forma de pago a cada factura de cada
            // entrega sin problema; con 30/60/90 partido en facturas pequeñas quedan
            // vencimientos ridículos. El prepago ya está cobrado y no genera vencimientos
            // nuevos: deja de disparar la copia (antes Prepagos.Any() también la ponía).
            // NestoAPI#743: con facturación 2 «Al completar» o 3 «Todo ahora, lo pendiente se entrega
            // después» hay UNA sola factura por el pedido entero aunque se sirva en varias entregas: no
            // hay vencimientos troceados y administración no tiene nada que mirar por esto.
            byte modoFacturacionEfectivo = Constantes.Pedidos.ModosFacturacion.Efectivo(pedido.modoFacturacion, pedido.mantenerJunto);
            if (mail.Body.Contains("¡¡¡ ATENCIÓN !!!"))
            {
                mail.Priority = MailPriority.High;
                if (plazoPagoPedido != null && plazoPagoPedido.Nº_Plazos > 1
                    && !SeFacturaElPedidoEntero(modoFacturacionEfectivo))
                {
                    AnadirAdministracionSiFalta(mail);
                }
            }

            // Regla de financiación (Carlos 20/08/26): cada efecto debe quedar de al menos
            // 150 €, SALVO que la financiación media del plazo (columna Financiacion de
            // PlazosPago = días medios ponderados) no supere los 30 días del plazo estándar.
            // Ejemplos: 200 € a "30 días" vale (un efecto de 200); 200 € a "entrada y 30 días"
            // también (dos efectos de 100, pero financiación media 15 días — mejor que a 30);
            // 200 € a "30 y 60 días" NO (dos efectos de 100 a 45 días de media). No se
            // bloquea el pedido: administración va en copia y el asunto queda marcado para
            // que lo tengan controlado.
            decimal totalPedido = pedido.Lineas.Sum(l => l.Total);
            // NestoAPI#507: con el modo de servicio efectivo, fin de mes y si falta stock de algo
            // (calculado al montar las líneas del correo, que va antes que este bloque).
            if (EsFinanciacionARevisar(totalPedido, plazoPagoPedido,
                    Constantes.Pedidos.ModosServicio.Efectivo(pedido.modoServicio, pedido.servirJunto),
                    modoFacturacionEfectivo,
                    pedido.periodoFacturacion == Constantes.Pedidos.PERIODO_FACTURACION_FIN_DE_MES,
                    _faltaStockDeAlgo,
                    EstaAutorizadaEnFicha(pedido, totalPedido)))
            {
                mail.Priority = MailPriority.High;
                mail.Subject = "[Financiación a revisar] " + mail.Subject;
                AnadirAdministracionSiFalta(mail);
            }

            if (pendiente != null)
            {
                // Pedidos lentos (Carlos 01/12/26): el correo ya está montado con los datos de ahora; las fotos y el envío, por Hangfire
                pendiente.CopiarDe(mail);
                CorreoPendiente = pendiente;
                Transaction transaccionAmbiente = Transaction.Current;
                if (transaccionAmbiente != null)
                {
                    // Regresión 01/12/26 22:16 (UnirPedidos): Hangfire guarda el job con SU conexión; dentro de un TransactionScope de quien
                    // llama (unir pedidos, pedido nuevo de una ampliación en preparación, cambio de cliente) esa segunda conexión escala a
                    // MSDTC, que está deshabilitado, y la transacción entera muere. Se encola cuando la transacción se confirma; si se
                    // deshace, no hay pedido que contar y no sale correo.
                    EncolarAlConfirmarse(transaccionAmbiente, pendiente);
                    CorreoEsperaATransaccion = true;
                    return;
                }
                if (IntentarEncolar(pendiente, "se manda dentro de la petición"))
                {
                    CorreoEncolado = true;
                    return;
                }
                // Que no se pierda: se manda aquí, como antes
                await PedidosVenta.CorreoPedidoJobs.CompletarFotos(pendiente, rutaImagenProvider, RutaEnlaceProvider).ConfigureAwait(false);
                mail = pendiente.AMailMessage();
            }

            // Carlos 23/10/25: Usar siempre el servicio de correo (puede ser real o mockeado)
            // El ServicioCorreoElectronico ya tiene lógica de retry interna
            bool enviado = servicioCorreo.EnviarCorreoSMTP(mail);
            if (!enviado)
            {
                // NestoAPI#444: el servicio se traga el fallo del SMTP (reintenta una vez y calla) y
                // nadie se enteraba de que el correo del pedido no había salido. Nunca bloquea el
                // pedido: solo lo deja en ELMAH.
                try
                {
                    ElmahHelper.Notificar(new Exception($"No se ha podido enviar el correo interno del {mail.Subject} a {mail.To} (cc {mail.CC}). El pedido está creado; revisar el SMTP."));
                }
                catch
                {
                    // Si ni ELMAH responde, el pedido sigue siendo lo importante
                }
            }
        }

        /// <summary>Encola el correo ya montado. Si Hangfire no lo acepta, ELMAH y false (quien llama lo manda él).</summary>
        private bool IntentarEncolar(PedidosVenta.CorreoPedidoPendiente pendiente, string queSeHace)
        {
            try
            {
                _ = EncolarCorreo(pendiente);
                return true;
            }
            catch (Exception ex)
            {
                RegistrarFalloCorreo($"No se ha podido encolar en Hangfire el correo del {pendiente.Asunto}; {queSeHace}. {ex.Message}", ex);
                return false;
            }
        }

        /// <summary>
        /// Regresión 01/12/26 (UnirPedidos): con una transacción ambiente, el correo se encola DESPUÉS de que se confirme, fuera de ella
        /// (Hangfire usa otra conexión: dentro, la transacción escalaría a MSDTC y moriría). Si se deshace, no sale. Si Hangfire no lo
        /// acepta, se manda en ese momento (fotos y SMTP), igual que sin transacción. Nunca lanza: corre al cerrar la transacción.
        /// </summary>
        private void EncolarAlConfirmarse(Transaction transaccion, PedidosVenta.CorreoPedidoPendiente pendiente)
        {
            transaccion.TransactionCompleted += (sender, e) =>
            {
                try
                {
                    if (e.Transaction?.TransactionInformation.Status != TransactionStatus.Committed)
                    {
                        return;
                    }
                    using (new TransactionScope(TransactionScopeOption.Suppress))
                    {
                        if (IntentarEncolar(pendiente, "se manda al confirmarse la transacción"))
                        {
                            return;
                        }
                        PedidosVenta.CorreoPedidoJobs.Enviar(pendiente, rutaImagenProvider, RutaEnlaceProvider, servicioCorreo);
                    }
                }
                catch (Exception ex)
                {
                    RegistrarFalloCorreo($"No se ha podido mandar el correo del {pendiente.Asunto} al confirmarse la transacción. " +
                        $"El pedido está guardado. {ex.Message}", ex);
                }
            };
        }

        private static void RegistrarFalloCorreo(string mensaje, Exception ex)
        {
            try
            {
                ElmahHelper.Log(new Exception("[Correo del pedido] " + mensaje, ex));
            }
            catch
            {
                // Sin ELMAH, el pedido sigue siendo lo importante
            }
        }

        /// <summary>
        /// NestoAPI#444: el asunto del correo interno, marcado con el canal cuando el pedido lo
        /// ha hecho el propio cliente desde la app (usuario APP\\cliente) para que quien lo recibe
        /// sepa que no lo ha metido un empleado.
        /// </summary>
        internal static string AsuntoCorreo(string textoPedido, PedidoVentaDTO pedido)
        {
            string asunto = string.Format("{0} {1} - c/ {2}", textoPedido, pedido.numero, pedido.cliente);
            return EsPedidoDeLaApp(pedido.Usuario) ? "[APP] " + asunto : asunto;
        }

        internal static bool EsPedidoDeLaApp(string usuario)
        {
            return usuario != null && usuario.StartsWith(Constantes.FormasVenta.APP + "\\", StringComparison.OrdinalIgnoreCase);
        }
        /// <summary>NestoAPI#396: el mínimo por efecto y la financiación estándar viven en
        /// Constantes, porque la MISMA regla la aplican el correo y el selector de plazos.</summary>
        internal const decimal IMPORTE_MINIMO_EFECTO = Constantes.PlazosPago.IMPORTE_MINIMO_EFECTO;

        /// <summary>NestoAPI#507: si alguna línea del correo salió en rojo (sin stock en ningún sitio). Lo fija el montaje de las líneas.</summary>
        private bool _faltaStockDeAlgo;
        internal const decimal FINANCIACION_ESTANDAR_DIAS = Constantes.PlazosPago.FINANCIACION_ESTANDAR_DIAS;

        /// <summary>
        /// NestoAPI#396 (Carlos 21/08/26): ¿hay que marcar el correo para que administración lo
        /// mire? Son DOS riesgos distintos y basta con que se dé uno:
        ///
        /// A) <b>Ya sale bajo con el total del pedido</b>: los efectos quedan por debajo del
        ///    mínimo y la financiación media supera los 30 días estándar. Se perdona si el
        ///    cliente <b>tiene esa forma/plazos autorizada en ficha PARA ESE IMPORTE</b>: si ya
        ///    se le autorizó, está revisado y no hay nada que mirar. Este era justo el falso
        ///    aviso que motivó la issue.
        ///
        /// B) <b>Se va a partir en varias facturas</b>: sin "servir junto" NI "mantener junto",
        ///    el pedido se sirve en varias entregas y se factura troceado, así que cada factura
        ///    será por MENOS importe que el pedido y llevará sus varios plazos: ahí sí quedan
        ///    efectos ridículos. La autorización de ficha NO lo perdona, porque se concedió
        ///    para el importe del pedido entero, no para los trozos. Con cualquiera de los dos
        ///    flags marcados acabamos en UNA sola factura por el total y el riesgo desaparece
        ///    (MantenerJunto retiene la facturación hasta que todo está en albarán).
        ///
        /// Nunca bloquea el pedido: solo sube la prioridad, marca el asunto y pone a
        /// administración en copia.
        /// </summary>
        internal static bool EsFinanciacionARevisar(decimal totalPedido, PlazoPago plazoPago,
            bool servirJunto, bool mantenerJunto, bool autorizadaEnFicha)
        {
            // Compatibilidad con la regla original (#396): servir junto = 1, si no = 2 (siempre troceable).
            return EsFinanciacionARevisar(totalPedido, plazoPago,
                servirJunto ? Constantes.Pedidos.ModosServicio.TODO_JUNTO : Constantes.Pedidos.ModosServicio.SEGUN_VAYA_ENTRANDO,
                mantenerJunto, finDeMes: false, faltaStockDeAlgo: true, autorizadaEnFicha: autorizadaEnFicha);
        }

        /// <summary>
        /// NestoAPI#507 (22/09/26): el riesgo B («se va a partir en varias facturas») se decide con el modo
        /// de servicio EFECTIVO, no con el bool ServirJunto, y respeta fin de mes:
        /// <list type="bullet">
        /// <item>1 «Todo junto»: una sola factura, no trocea.</item>
        /// <item>3 «Tras reponer de tiendas»: espera la reposición y sale junto; solo trocea si además hay
        /// líneas ROJAS (sin stock en ningún sitio) que llegarán después.</item>
        /// <item>2 y 4: trocean (4 acaba en dos facturas).</item>
        /// <item>Fin de mes: todos los albaranes del mes van a una factura; trocear entregas no trocea vencimientos.</item>
        /// <item>Mantener junto: retiene la facturación hasta tenerlo todo.</item>
        /// </list>
        /// Desde #482 el defecto es el modo 3 y con la regla antigua casi todo pedido a «30 y 60» salía marcado
        /// (926712 fin de mes, 926697 normal, 21/09/26). El riesgo A no cambia.
        /// </summary>
        internal static bool EsFinanciacionARevisar(decimal totalPedido, PlazoPago plazoPago,
            byte modoEfectivo, bool mantenerJunto, bool finDeMes, bool faltaStockDeAlgo, bool autorizadaEnFicha)
        {
            // Compatibilidad (#507): sin modo de facturación, el bit MantenerJunto decide entre 2 y 1.
            return EsFinanciacionARevisar(totalPedido, plazoPago, modoEfectivo,
                Constantes.Pedidos.ModosFacturacion.Efectivo(null, mantenerJunto),
                finDeMes, faltaStockDeAlgo, autorizadaEnFicha);
        }

        /// <summary>
        /// NestoAPI#743 (29/10/26): el riesgo B también mira el modo de FACTURACIÓN efectivo
        /// (ModosFacturacion.Efectivo). Con 2 «Al completar el pedido» y con 3 «Todo ahora, lo pendiente
        /// se entrega después» se emite UNA sola factura por el pedido entero aunque se sirva en varias
        /// entregas, así que no hay vencimientos troceados y solo queda el riesgo A. Pedido 929646:
        /// 1.201 € a 4 plazos (45 días), servicio 4, facturación 3: salía «[Financiación a revisar]» sin motivo.
        /// </summary>
        internal static bool EsFinanciacionARevisar(decimal totalPedido, PlazoPago plazoPago,
            byte modoEfectivo, byte modoFacturacionEfectivo, bool finDeMes, bool faltaStockDeAlgo, bool autorizadaEnFicha)
        {
            if (plazoPago == null || plazoPago.Nº_Plazos == 0 || totalPedido <= 0)
            {
                return false;
            }
            // 30 días se los damos a todo el mundo: por debajo de ahí no hay financiación que revisar.
            if ((plazoPago.Financiacion ?? 0) <= FINANCIACION_ESTANDAR_DIAS)
            {
                return false;
            }

            bool seFacturaEntero = SeFacturaElPedidoEntero(modoFacturacionEfectivo) || finDeMes || !SeTroceaLaFacturacion(modoEfectivo, faltaStockDeAlgo);
            if (!seFacturaEntero && plazoPago.Nº_Plazos > 1)
            {
                return true; // riesgo B: facturas más pequeñas que el pedido, cada una a plazos
            }

            return EsFinanciacionExcesiva(totalPedido, plazoPago) && !autorizadaEnFicha; // riesgo A
        }

        /// <summary>NestoAPI#743: ¿el modo de facturación EFECTIVO emite una sola factura por el pedido entero?
        /// Sí con 2 «Al completar» y con 3 «Todo ahora, lo pendiente se entrega después»; no con 1 «Por entregas».</summary>
        internal static bool SeFacturaElPedidoEntero(byte modoFacturacionEfectivo)
        {
            return Constantes.Pedidos.ModosFacturacion.EsAlCompletar(modoFacturacionEfectivo)
                || Constantes.Pedidos.ModosFacturacion.EsTodoAhora(modoFacturacionEfectivo);
        }

        /// <summary>NestoAPI#507: ¿este modo de servicio va a partir el pedido en más de una factura?</summary>
        internal static bool SeTroceaLaFacturacion(byte modoEfectivo, bool faltaStockDeAlgo)
        {
            switch (modoEfectivo)
            {
                case Constantes.Pedidos.ModosServicio.TODO_JUNTO:
                case Constantes.Pedidos.ModosServicio.JUNTO_CON_LO_PENDIENTE: // sugerencia 1340: sale entero, como «Todo junto»
                    return false;
                case Constantes.Pedidos.ModosServicio.TRAS_REPONER_DE_TIENDAS:
                    return faltaStockDeAlgo;
                default:
                    return true; // 2 «Según vaya entrando» y 4 «Ahora lo que hay, el resto de una vez»
            }
        }

        /// <summary>
        /// ¿Los efectos de este pedido quedan por debajo del mínimo? El importe por efecto se
        /// aproxima como total/nº de plazos (los plazos de la casa reparten a partes iguales).
        /// Pura y estática para testear sin BD.
        /// </summary>
        internal static bool EsFinanciacionExcesiva(decimal totalPedido, PlazoPago plazoPago)
        {
            if (plazoPago == null || plazoPago.Nº_Plazos == 0 || totalPedido <= 0)
            {
                return false;
            }
            decimal importePorEfecto = totalPedido / plazoPago.Nº_Plazos;
            return importePorEfecto < IMPORTE_MINIMO_EFECTO
                && (plazoPago.Financiacion ?? 0) > FINANCIACION_ESTANDAR_DIAS;
        }

        /// <summary>
        /// NestoAPI#396: ¿la forma/plazos del pedido están autorizadas en la ficha del cliente
        /// PARA EL IMPORTE de ese pedido? Ojo: CondPagoCliente.ImporteMínimo es un UMBRAL, cada
        /// condición aplica de ese importe hacia arriba. Un cliente puede tener "30 días" desde
        /// 0 € y "30 y 60 días" desde 400 €: un pedido de 200 € a 30 y 60 NO está autorizado
        /// aunque esa condición figure en su ficha. Mismo criterio que PlazosPagoController.
        /// </summary>
        private bool EstaAutorizadaEnFicha(PedidoVentaDTO pedido, decimal totalPedido)
        {
            try
            {
                string formaPago = pedido.formaPago?.Trim();
                string plazosPago = pedido.plazosPago?.Trim();
                return db.CondPagoClientes.Any(c =>
                    c.Empresa == pedido.empresa
                    && c.Nº_Cliente == pedido.cliente
                    && c.Contacto == pedido.contacto
                    && c.FormaPago.Trim() == formaPago
                    && c.PlazosPago.Trim() == plazosPago
                    && (c.ImporteMínimo <= totalPedido || (totalPedido <= 0 && c.ImporteMínimo == 0)));
            }
            catch (Exception ex)
            {
                // Si no se puede consultar la ficha, se avisa (es lo prudente) pero queda rastro:
                // un fallo aquí no puede convertirse en "no autorizada" silenciosa para siempre.
                ElmahHelper.Log(new Exception(
                    $"Financiación: no se pudo comprobar la condición de pago autorizada del cliente " +
                    $"{pedido.cliente?.Trim()}/{pedido.contacto?.Trim()}: {ex.Message}", ex));
                return false;
            }
        }
        /// <summary>
        /// Carlos 28/10/26: cada vez que alguien mete un pedido con el IVA en blanco (ni G21, ni E52, ni exento) le llega
        /// copia a Alfredo, en el mismo correo del pedido nuevo. El IVA exento ("EX") NO lleva copia: solo el nulo o vacío.
        /// Solo en el correo del pedido nuevo; la modificación no cambia.
        /// </summary>
        internal static bool LlevaCopiaAlJefeDeAlmacenPorIvaEnBlanco(string tipoCorreo, string iva)
            => tipoCorreo == "Nuevo" && string.IsNullOrWhiteSpace(iva);

        private static void AnadirAdministracionSiFalta(MailMessage mail)
        {
            if (!mail.CC.Any(cc => cc.Address.Equals(Constantes.Correos.CORREO_ADMON, StringComparison.OrdinalIgnoreCase)))
            {
                mail.CC.Add(Constantes.Correos.CORREO_ADMON);
            }
        }

        // NestoAPI#170: detecta si la URL devuelta por Prestashop indica imagen ausente.
        // La tienda usa el patrón "…-home_default/.jpg" cuando no encuentra foto (el
        // nombre del archivo queda vacío entre el separador "/" y la extensión) y
        // "…/-" cuando ni siquiera hay directorio. También consideramos ruta vacía.
        internal static bool EsRutaImagenRota(string rutaImagen)
        {
            if (string.IsNullOrEmpty(rutaImagen)) return true;
            return rutaImagen.Contains("/-") || rutaImagen.Contains("-home_default/.jpg");
        }

        // Issue #241: genera la línea HTML con el P.O. (Su Pedido) del pedido para el cuerpo del correo.
        // Devuelve cadena vacía cuando no hay P.O., para que el correo quede idéntico al comportamiento
        // anterior en los pedidos sin P.O. El valor se escapa para no romper el HTML.
        internal static string GenerarLineaPO(string suPedido)
        {
            if (string.IsNullOrWhiteSpace(suPedido))
            {
                return string.Empty;
            }
            return "P.O.: " + WebUtility.HtmlEncode(suPedido.Trim()) + "<br>";
        }

        /// <summary>NestoAPI#874: la dirección del bloque «DIRECCIÓN DE ENTREGA» del correo, con la Dirección 2 (piso, rótulo, nave).</summary>
        internal static string DireccionEntregaCorreo(NVEntities db, PedidoVentaDTO pedido, Cliente cliente)
            => Clientes.DireccionCompletaCliente.Componer(cliente?.Dirección,
                Clientes.Direccion2ClienteSql.Leer(db, pedido?.empresa, pedido?.cliente, pedido?.contacto));

        /// <summary>
        /// Pedidos 932041/932042: <paramref name="leer"/> una vez por producto de las líneas de producto, todas a la vez (antes, una
        /// tras otra dentro del bucle de la tabla). Clave: el producto tal cual (null → ""); valor: lo que devuelve <paramref name="leer"/>.
        /// </summary>
        internal static async Task<IReadOnlyDictionary<string, string>> PorProductoALaVez(IEnumerable<LineaPedidoVentaDTO> lineas,
            Func<string, Task<string>> leer)
        {
            List<string> productos = lineas
                .Where(l => l.tipoLinea == Constantes.TiposLineaVenta.PRODUCTO)
                .Select(l => l.Producto)
                .GroupBy(p => p ?? string.Empty)
                .Select(g => g.First())
                .ToList();
            string[] valores = await Task.WhenAll(productos.Select(leer)).ConfigureAwait(false);
            var resultado = new Dictionary<string, string>();
            for (int i = 0; i < productos.Count; i++)
            {
                resultado[productos[i] ?? string.Empty] = valores[i];
            }
            return resultado;
        }

        /// <param name="fotosDiferidas">
        /// Pedidos lentos (01/12/26): con el correo por Hangfire, la foto y el enlace de cada producto NO se piden aquí: van como marcas
        /// de este correo y los pone el job (<see cref="PedidosVenta.CorreoPedidoJobs.CompletarFotos"/>); faltaFoto lo decide el job.
        /// Null: se piden aquí, como siempre.
        /// </param>
        private async Task<(StringBuilder tabla, bool faltaFoto)> GenerarTablaHTML(
            PedidoVentaDTO pedido, string tipoCorreo, PedidosVenta.CorreoPedidoPendiente fotosDiferidas = null)
        {
            StringBuilder s = new StringBuilder();
            bool faltaFoto = false;

            // Estilo general del correo
            _ = s.AppendLine("<style>");
            _ = s.AppendLine("  body { font-family: 'Arial', sans-serif; }");
            _ = s.AppendLine("  h1 { color: #333; }");
            _ = s.AppendLine("  table { border-collapse: collapse; width: 100%; }");
            _ = s.AppendLine("  th, td { border: 1px solid #ddd; padding: 8px; text-align: right; }");
            _ = s.AppendLine("  th { background-color: #f2f2f2; }");
            _ = s.AppendLine("  tr:nth-child(even) { background-color: #f9f9f9; }");
            _ = s.AppendLine("  tr:hover { background-color: #f5f5f5; }");
            _ = s.AppendLine("</style>");

            // Carlos 23/10/25: Si el almacén no es ALG, añadimos una coletilla para que se vea claramente
            string almacenPedido = pedido.Lineas.FirstOrDefault()?.almacen;
            string textoAlmacen = "";
            if (!string.IsNullOrEmpty(almacenPedido) && almacenPedido != Constantes.Almacenes.ALGETE)
            {
                textoAlmacen = $" (para recoger en {almacenPedido})";
            }
            _ = s.AppendLine(string.Format("<H1>{0} {1} {2}{3}</H1>", tipoCorreo, TEXTO_PEDIDO, pedido.numero, textoAlmacen));

            // NestoAPI#335: avisos operativos destacados, justo debajo del título.
            _ = s.Append(GenerarHtmlAvisos(Avisos));
            // Pedido 929421: si ya no queda nada por entregar, que se vea antes que nada.
            _ = s.Append(GenerarHtmlTodoServido(pedido.Lineas));

            _ = s.AppendLine("<table border=\"0\" style=\"width:100%\">");
            _ = s.AppendLine("<tr>");
            _ = s.AppendLine("<td width=\"50%\"><img src=\"http://www.productosdeesteticaypeluqueriaprofesional.com/logofra.jpg\"></td>");
            _ = s.AppendLine("<td width=\"50%\" style=\"text-align:center; vertical-align:middle\">" +
                "<b>NUEVA VISIÓN, S.A.</b><br>" +
                "<b>c/ Río Tiétar, 11</b><br>" +
                "<b>Políg. Ind. Los Nogales</b><br>" +
                "<b>28119 Algete (Madrid)</b><br>" +
                "</td>");
            _ = s.AppendLine("</tr>");
            _ = s.AppendLine("</table>");

            Cliente cliente = db.Clientes.SingleOrDefault(c => c.Empresa == pedido.empresa && c.Nº_Cliente == pedido.cliente && c.Contacto == pedido.contacto);
            DateTime fechaPedido = pedido.fecha ?? DateTime.Today;
            _ = s.AppendLine("<table border=\"1\" style=\"width:100%\">");
            _ = s.AppendLine("<tr>");
            _ = s.AppendLine("<td width=\"50%\" style=\"text-align:left; vertical-align:middle\">" +
                "<b>" + TEXTO_PEDIDO + " " + pedido.numero.ToString() + "</b><br>" +
                "Nº Cliente: " + pedido.cliente + "/" + pedido.contacto + "<br>" +
                "CIF/NIF: " + cliente.CIF_NIF + "<br>");
            // Issue #241: si el pedido tiene P.O. (Su Pedido) lo mostramos en el correo.
            // Si no lo tiene, el correo queda como antes (sin la línea).
            _ = s.Append(GenerarLineaPO(pedido.suPedido));
            if (!string.IsNullOrEmpty(nombreVendedorCabecera))
            {
                _ = s.AppendLine("Vendedor: " + nombreVendedorCabecera + "<br>");
            }
            if (!string.IsNullOrEmpty(nombreVendedorPeluqueria))
            {
                _ = s.AppendLine("Vendedor Peluquería: " + nombreVendedorPeluqueria + "<br>");
            }
            _ = s.AppendLine("Fecha: " + fechaPedido.ToString("D") + "<br>" +
                "Le Atendió: " + pedido.Usuario + "<br>" +
                "</td>");
            _ = s.AppendLine("<td width=\"50%\" style=\"text-align:left; vertical-align:middle\">" +
                "<b>DIRECCIÓN DE ENTREGA</b><br>" +
                cliente.Nombre + "<br>" +
                DireccionEntregaCorreo(db, pedido, cliente) + "<br>" +
                cliente.CodPostal + " " + cliente.Población + "<br>" +
                cliente.Provincia + "<br>" +
                "Tel. " + cliente.Teléfono + "<br>" +
                "<b>" + pedido.comentarios + "</b><br>" +
                "</td>");
            _ = s.AppendLine("</tr>");
            if (!string.IsNullOrEmpty(pedido.comentarios))
            {
                _ = s.AppendLine("<tr>");
                _ = s.AppendLine($"<td colspan='2'>Comentarios: {pedido.comentarios.Trim()}</td>");
                _ = s.AppendLine("</tr>");
            }
            if (!string.IsNullOrEmpty(pedido.comentarioPicking))
            {
                _ = s.AppendLine("<tr>");
                _ = s.AppendLine($"<td colspan='2'>Comentarios picking: {pedido.comentarioPicking.Trim()}</td>");
                _ = s.AppendLine("</tr>");
            }

            _ = s.AppendLine("</table>");

            // Carlos 24/10/25: Detectamos si hay líneas con reservas mirando los almacenes
            // Solo mostramos la columna si realmente hay almacenes con stock disponible para reservar
            bool hayLineasConReservas = false;
            GestorStocks gestorStocks = new GestorStocks(servicioGestorStocks);

            // Usar los métodos que ya existen para obtener almacenes con reservas
            HashSet<string> almacenesActuales = ObtenerAlmacenesConReservas();
            HashSet<string> almacenesAnteriores = tipoCorreo == "Modificación" ?
                ObtenerAlmacenesConReservasAnteriores() : new HashSet<string>();

            // Si hay algún almacén con reservas (actuales o anteriores), mostramos la columna
            hayLineasConReservas = almacenesActuales.Count > 0 || almacenesAnteriores.Count > 0;

            // Carlos 27/01/26: Issue #79 - Detectar si hay descuentos para mostrar/ocultar la columna
            bool hayDescuentos = pedido.Lineas.Any(l => l.SumaDescuentosSinPP > 0);
            // Issue #110: si todas las líneas se entregan el mismo día la fecha va una sola vez al
            // pie; solo cuando difieren se saca la columna por línea, para no alargar el correo.
            // Pedido 929421: con algo ya servido, las fechas son las de lo que queda por servir (sin nada servido, todas: como siempre).
            List<LineaPedidoVentaDTO> lineasParaFechas = Infraestructure.PedidosVenta.ReglaEstadoLineasCorreo.LineasParaFechas(pedido.Lineas);
            bool hayFechasEntregaDistintas = !TieneFechaEntregaUnica(lineasParaFechas);
            bool pedidoAMedias = Infraestructure.PedidosVenta.ReglaEstadoLineasCorreo.EsPedidoAMedias(pedido.Lineas);

            _ = s.AppendLine("<table border=\"1\" style=\"width:100%\">");
            _ = s.AppendLine("<thead align = \"right\">");
            _ = s.Append("<tr><th>Imagen</th>");
            _ = s.Append("<th>Producto</th>");
            _ = s.Append("<th>Descripción</th>");
            _ = s.Append("<th>Cantidad</th>");
            _ = s.Append("<th>Precio Und.</th>");
            if (hayDescuentos)
            {
                _ = s.Append("<th>Descuento</th>");
            }
            _ = s.Append("<th>Importe</th>");
            if (hayLineasConReservas)
            {
                _ = s.Append("<th>Reservar</th>");
            }
            if (hayFechasEntregaDistintas)
            {
                _ = s.Append("<th>F. Entrega</th>");
            }
            _ = s.AppendLine("</tr>");
            _ = s.AppendLine("</thead>");
            _ = s.AppendLine("<tbody align = \"right\">");

            // Pedido 925901 (18/11/26): el color de cada línea sale del motor de la fecha de entrega a la agencia (el mismo del pie
            // «Por qué:») cuando lo hay para ella; si no, de ColorStock como siempre. Lo que cuelga del color (si falta algo, si tiene
            // que venir algo de una tienda) se deriva de lo mismo.
            List<LineaPedidoVentaDTO> lineasCorreo = pedido.Lineas.ToList();
            List<StockLineaCorreo> stockLineas = lineasCorreo.Select(l => StockDeLinea(l, gestorStocks)).ToList();
            (bool faltaStockDeAlgo, bool tieneQueVenirAlgunProducto) = ResumenStock(stockLineas);

            // Estructura para guardar qué almacenes deben reservar stock
            Dictionary<string, HashSet<string>> almacenesConReservas = new Dictionary<string, HashSet<string>>();

            // Pedidos 932041/932042 (30/11/26): la foto y el enlace de cada producto son dos GET a la web (PHP) por línea; de uno en uno
            // eran 32 viajes seguidos en un pedido de 16 líneas. Se piden a la vez (una vez por producto) y la tabla sale igual.
            IReadOnlyDictionary<string, string> rutasImagen = null;
            IReadOnlyDictionary<string, string> rutasEnlace = null;
            if (fotosDiferidas == null)
            {
                Task<IReadOnlyDictionary<string, string>> pidiendoImagenes = PorProductoALaVez(lineasCorreo, rutaImagenProvider);
                Task<IReadOnlyDictionary<string, string>> pidiendoEnlaces = PorProductoALaVez(lineasCorreo, RutaEnlaceProvider);
                rutasImagen = await pidiendoImagenes.ConfigureAwait(false);
                rutasEnlace = await pidiendoEnlaces.ConfigureAwait(false);
            }

            for (int indiceLinea = 0; indiceLinea < lineasCorreo.Count; indiceLinea++)
            {
                LineaPedidoVentaDTO linea = lineasCorreo[indiceLinea];
                StockLineaCorreo stockLinea = stockLineas[indiceLinea];
                string colorCantidad = stockLinea.Color;
                string textoReserva = "";

                // Carlos 23/10/25: Calcular si la línea necesita reservas AHORA
                if (stockLinea.TieneQueVenir)
                {
                    // Mostrar reserva si es línea nueva, si la cantidad cambió, o si cambió el producto
                    if (linea.EsLineaNueva || linea.CambioProducto || (linea.CantidadAnterior.HasValue && linea.CantidadAnterior.Value != linea.Cantidad))
                    {
                        // Pedido 925901: con motor, se reserva lo que el motor trae de cada tienda (lo que dice el pie)
                        textoReserva = stockLinea.DelMotor.HasValue
                            ? CalcularReservasDesdeMotor(linea, gestorStocks, servicioGestorStocks, almacenesConReservas)
                            : CalcularReservasAlmacenes(linea, gestorStocks, servicioGestorStocks, almacenesConReservas);
                    }
                }
                // Carlos 23/10/25: En modificaciones, si la línea TENÍA reservas antes pero ya NO las necesita, informar
                // Carlos 28/10/25: FIX - Verificar SIEMPRE si antes necesitaba reservas, no solo cuando cambió algo
                // (las rojas no: les falta stock y no hay nada que liberar; ya cuentan en ResumenStock)
                else if (!stockLinea.FaltaStock && tipoCorreo == "Modificación" && linea.tipoLinea == Constantes.TiposLineaVenta.PRODUCTO && !linea.EsLineaNueva)
                {
                    // Verificar si ANTES necesitaba reservas (solo si tenemos CantidadAnterior)
                    if (linea.CantidadAnterior.HasValue)
                    {
                        string productoAnterior = linea.CambioProducto ? linea.ProductoAnterior : linea.Producto;
                        int cantidadAnterior = linea.CantidadAnterior.Value;

                        // Calcular si ANTES necesitaba reservas
                        int stockAlmacenAntes = gestorStocks.Stock(productoAnterior, linea.almacen);
                        int pendientesTotalesAntes = servicioGestorStocks.UnidadesPendientesEntregarAlmacen(productoAnterior, linea.almacen);
                        // Restar la cantidad actual del pedido para calcular pendientes de otros pedidos
                        int pendientesOtrosPedidosAntes = Math.Max(0, pendientesTotalesAntes - linea.Cantidad);
                        int disponibleAntes = stockAlmacenAntes - pendientesOtrosPedidosAntes;
                        int faltanteAntes = cantidadAnterior - disponibleAntes;

                        if (faltanteAntes > 0)
                        {
                            // Antes SÍ necesitaba reservas, pero ahora NO (no tiene que venir de ninguna tienda).
                            // Pedido 925901: el «antes» sigue con la cuenta de siempre (no hay motor del pedido anterior).
                            // Informar al almacén que debe LIBERAR reservas
                            // Esto puede pasar por:
                            // 1. Cambió el producto o la cantidad
                            // 2. Llegó stock al almacén principal
                            // 3. Se liberaron otros pedidos
                            textoReserva = GenerarTextoLiberarReservas(linea, productoAnterior, cantidadAnterior, gestorStocks, servicioGestorStocks);
                        }
                    }
                }

                _ = s.Append("<tr style=\"color: " + colorCantidad + ";\">");
                if (linea.tipoLinea == Constantes.TiposLineaVenta.PRODUCTO)
                {
                    string rutaImagen = fotosDiferidas == null
                        ? rutasImagen[linea.Producto ?? string.Empty]
                        : fotosDiferidas.MarcaImagen(fotosDiferidas.Indice(linea.Producto));
                    if (fotosDiferidas == null && EsRutaImagenRota(rutaImagen))
                    {
                        faltaFoto = true;
                    }
                    _ = s.Append("<td style=\"width: 100px; height: 100px; text-align:center; vertical-align:middle\"><img src=\"" + rutaImagen + "\" style=\"max-height:100%; max-width:100%\"></td>");
                }
                else
                {
                    _ = s.Append("<td style=\"width: 100px; height: 100px; text-align:center; vertical-align:middle\"></td>");
                }
                _ = s.Append("<td>" + linea.Producto + "</td>");
                // Pedido 929421: en qué está la línea (entregada, facturada; y en un pedido a medias, lo pendiente). Sin nada servido, nada.
                string marcaEstado = HtmlMarcaEstadoLinea(linea, pedidoAMedias);
                if (linea.tipoLinea == Constantes.TiposLineaVenta.PRODUCTO && fotosDiferidas != null)
                {
                    // Pedidos lentos: el job pone «<a href=…>» y «</a>» (o nada, sin URL) en lugar de las marcas
                    int indiceProducto = fotosDiferidas.Indice(linea.Producto);
                    _ = s.Append("<td>" + fotosDiferidas.MarcaEnlaceInicio(indiceProducto) + linea.texto
                        + fotosDiferidas.MarcaEnlaceFin(indiceProducto) + marcaEstado + "</td>");
                }
                else if (linea.tipoLinea == Constantes.TiposLineaVenta.PRODUCTO)
                {
                    // NestoAPI#706: la URL viene limpia (o null) y el correo le pone sus tres UTM; sin URL, sin enlace
                    string rutaEnlace = EnlaceProductoCorreo(rutasEnlace[linea.Producto ?? string.Empty]);
                    _ = s.Append(rutaEnlace == null
                        ? "<td>" + linea.texto + marcaEstado + "</td>"
                        : "<td><a href=\"" + rutaEnlace + "\">" + linea.texto + "</a>" + marcaEstado + "</td>");
                }
                else
                {
                    _ = s.Append("<td>" + linea.texto + marcaEstado + "</td>");
                }
                _ = s.Append("<td>" + linea.Cantidad.ToString() + "</td>");
                _ = s.Append("<td style=\"text-align:right\">" + linea.PrecioUnitario.ToString("C") + "</td>");
                if (hayDescuentos)
                {
                    _ = s.Append("<td style=\"text-align:right\">" + linea.SumaDescuentosSinPP.ToString("P") + "</td>");
                }
                _ = s.Append("<td style=\"text-align:right\">" + linea.BaseImponible.ToString("C") + "</td>");
                if (hayLineasConReservas)
                {
                    _ = s.Append("<td style=\"text-align:left\">" + textoReserva + "</td>");
                }
                if (hayFechasEntregaDistintas)
                {
                    _ = s.Append("<td>" + linea.fechaEntrega.ToShortDateString() + "</td>");
                }
                _ = s.AppendLine("</tr>");
            }
            // NestoAPI#482: el correo dice CÓMO se va a entregar el pedido (el modo de servicio), no si
            // una casilla estaba marcada. Siempre sale; en rojo cuando va a haber más de una entrega
            // por falta de stock de algo que está por venir (mismo criterio de aviso que antes).
            int colspanNotas = 6 + (hayDescuentos ? 1 : 0) + (hayLineasConReservas ? 1 : 0) + (hayFechasEntregaDistintas ? 1 : 0);
            // NestoAPI#507: la regla de financiación (riesgo B) necesita saber si falta stock de algo,
            // porque en «Tras reponer de tiendas» el pedido solo se trocea si hay líneas rojas.
            _faltaStockDeAlgo = faltaStockDeAlgo;
            // Issue #110: fecha de entrega común a todo el pedido, al pie y discreta (cuando las
            // líneas difieren no sale nada aquí: cada una lleva la suya en la columna F. Entrega).
            int colspanFechaEntrega = 6 + (hayDescuentos ? 1 : 0) + (hayLineasConReservas ? 1 : 0) + (hayFechasEntregaDistintas ? 1 : 0);
            // Pedido 929421: el bloque de entrega (modo de entrega y de facturación, fecha de entrega y fecha de entrega a la agencia),
            // solo si queda algo por entregar; a medias, con la frase de a qué se refiere.
            _ = s.Append(GenerarHtmlBloqueEntrega(pedido, faltaStockDeAlgo, tieneQueVenirAlgunProducto, colspanNotas, LeerTextoRetorno(pedido),
                FechaEntregaAgencia, tipoCorreo == "Modificación" && !FechaEntregaAgenciaRecienPrometida, ProductosPendientesDeAlmacen));

            // Carlos 01/12/25: Refactorizado para usar método testeable (Issue #48)
            int colspanValidacion = 6 + (hayDescuentos ? 1 : 0) + (hayLineasConReservas ? 1 : 0) + (hayFechasEntregaDistintas ? 1 : 0);
            string htmlValidacion = GenerarHtmlSeccionValidacion(pedido.CreadoSinPasarValidacion, respuestaValidacion, colspanValidacion, pedido.AutorizadoPor,
                pedido.SeparadoDelPedido, pedido.ValidadoAlAnadirse);
            if (!string.IsNullOrEmpty(htmlValidacion))
            {
                _ = s.Append(htmlValidacion);
            }
            _ = s.AppendLine("</tbody>");
            _ = s.AppendLine("</table>");

            // Carlos 27/01/26: Issue #79 - Mostrar descuento pronto pago si existe
            if (pedido.DescuentoPP > 0)
            {
                decimal importeDtoPP = pedido.Lineas.Sum(l => l.Bruto) * pedido.DescuentoPP;
                _ = s.AppendLine("<table border=\"1\" style=\"width:100%\">");
                _ = s.AppendLine("<tbody align=\"right\">");
                _ = s.AppendLine("<tr>");
                _ = s.AppendLine($"<td style=\"text-align:right\"><strong>Dto. PP: {pedido.DescuentoPP.ToString("P")}</strong></td>");
                _ = s.AppendLine($"<td style=\"text-align:right\"><strong>{importeDtoPP.ToString("C")}</strong></td>");
                _ = s.AppendLine("</tr>");
                _ = s.AppendLine("</tbody>");
                _ = s.AppendLine("</table>");
            }

            _ = s.AppendLine("<table border=\"1\" style=\"width:100%\">");
            _ = s.AppendLine("<thead align = \"right\">");
            _ = s.Append("<tr><th>Base Imponible</th>");
            _ = s.Append("<th>IVA</th>");
            _ = s.Append("<th>Importe IVA</th>");
            if (pedido.Lineas.Sum(l => l.ImporteRecargoEquivalencia) != 0)
            {
                _ = s.Append("<th>Importe RE</th>");
            }
            _ = s.Append("<th>Total</th></tr>");
            _ = s.AppendLine("</thead>");
            _ = s.AppendLine("<tbody align = \"right\">");
            _ = s.Append("<td style=\"text-align:right\">" + pedido.Lineas.Sum(l => l.BaseImponible).ToString("C") + "</td>");
            _ = s.Append("<td style=\"text-align:right\">" + pedido.iva + "</td>");
            _ = s.Append("<td style=\"text-align:right\">" + pedido.Lineas.Sum(l => l.ImporteIva).ToString("C") + "</td>");
            if (pedido.Lineas.Sum(l => l.ImporteRecargoEquivalencia) != 0)
            {
                _ = s.Append("<td style=\"text-align:right\">" + pedido.Lineas.Sum(l => l.ImporteRecargoEquivalencia).ToString("C") + "</td>");
            }
            _ = s.Append("<td style=\"text-align:right\">" + pedido.Lineas.Sum(l => l.Total).ToString("C") + "</td>");
            _ = s.AppendLine("</tr>");
            _ = s.AppendLine("</tbody>");
            _ = s.AppendLine("</table>");

            // Carlos 23/10/25: Mostrar periodo de facturación, efectos y/o forma de pago
            if (pedido.periodoFacturacion == Constantes.Pedidos.PERIODO_FACTURACION_FIN_DE_MES)
            {
                _ = s.AppendLine("<table border=\"1\" style=\"width:100%\">");
                _ = s.AppendLine("<thead align = \"center\">");
                _ = s.Append("<tr><th>Periodo de facturación</th>");
                _ = s.AppendLine("</thead>");
                _ = s.AppendLine("<tbody align = \"right\">");
                _ = s.Append("<tr><td style=\"text-align:center\">FIN DE MES</td>");
                _ = s.AppendLine("</tbody>");
                _ = s.AppendLine("</table>");
            }
            else if (pedido.crearEfectosManualmente && pedido.Efectos.Any())
            {
                _ = s.AppendLine("<table border=\"1\" style=\"width:100%\">");
                _ = s.AppendLine("<thead align = \"center\">");
                _ = s.Append("<tr><th>Vencimiento</th>");
                _ = s.Append("<th>Importe</th>");
                _ = s.Append("<th>Forma Pago</th>");
                _ = s.Append("<th>CCC</th></tr>");
                _ = s.AppendLine("</thead>");
                _ = s.AppendLine("<tbody align = \"right\">");
                foreach (EfectoPedidoVentaDTO efecto in pedido.Efectos)
                {
                    _ = s.Append("<tr><td style=\"text-align:center\">" + efecto.FechaVencimiento.ToString("d") + "</td>");
                    _ = s.Append("<td style=\"text-align:right\">" + efecto.Importe.ToString("C") + "</td>");
                    _ = s.Append("<td style=\"text-align:center\">" + efecto.FormaPago + "</td>");
                    _ = s.Append("<td style=\"text-align:center\">" + efecto.Ccc + "</td></tr>");
                }
                _ = s.AppendLine("</tbody>");
                _ = s.AppendLine("</table>");
            }
            else
            {
                _ = s.AppendLine("<table border=\"1\" style=\"width:100%\">");
                _ = s.AppendLine("<thead align = \"center\">");
                _ = s.Append("<tr><th>Forma de pago</th>");
                _ = s.Append("<th>Plazos de pago</th>");
                _ = s.Append("<th>CCC</th></tr>");
                _ = s.AppendLine("</thead>");
                _ = s.AppendLine("<tbody align = \"right\">");
                _ = s.Append("<tr><td style=\"text-align:center\">" + pedido.formaPago + "</td>");
                _ = s.Append("<td style=\"text-align:center\">" + pedido.plazosPago + "</td>");
                _ = s.Append($"<td style=\"text-align:center\"> {pedido.ccc} </td></tr>");
                _ = s.AppendLine("</tbody>");
                _ = s.AppendLine("</table>");
            }

            // Carlos 23/10/25: Mostrar tabla de prepagos SIEMPRE que existan (independiente de efectos)
            if (pedido.Prepagos != null && pedido.Prepagos.Any())
            {
                _ = s.AppendLine("<table border=\"1\" style=\"width:100%\">");
                _ = s.AppendLine("<thead align = \"center\">");
                _ = s.Append("<tr><th>Concepto</th>");
                _ = s.Append("<th>Importe</th></tr>");
                _ = s.AppendLine("</thead>");
                _ = s.AppendLine("<tbody align = \"right\">");
                foreach (PrepagoDTO prepago in pedido.Prepagos)
                {
                    string concepto = string.IsNullOrWhiteSpace(prepago.ConceptoAdicional)
                        ? "Prepago"
                        : $"Prepago {prepago.ConceptoAdicional.Trim()}";
                    _ = s.Append("<tr><td style=\"text-align:left\">" + concepto + "</td>");
                    _ = s.Append("<td style=\"text-align:right\">" + prepago.Importe.ToString("C") + "</td></tr>");
                }
                _ = s.AppendLine("</tbody>");
                _ = s.AppendLine("</table>");
            }

            // App de clientes (09/12/26): el bloque único de la app, si el cliente aún no la tiene, para que el vendedor se lo pueda
            // reenviar. El correo es INTERNO: nunca lleva pase (ni se mira a quién va).
            _ = s.AppendLine(BloqueAppCorreo.Html(CorreoConBloqueApp.Pedido, pedido.empresa, pedido.cliente, null, permitirPase: false));

            return (s, faltaFoto);
        }

        // Carlos 23/10/25: Cambiado de private a internal para poder hacer tests
        internal string CalcularReservasAlmacenes(LineaPedidoVentaDTO linea, GestorStocks gestorStocks,
            IServicioGestorStocks servicioGestorStocks, Dictionary<string, HashSet<string>> almacenesConReservas)
        {
            // Solo procesamos si es una línea de producto
            if (linea.tipoLinea != Constantes.TiposLineaVenta.PRODUCTO)
            {
                return "";
            }

            // Carlos 24/10/25: No reservamos para líneas en estado PRESUPUESTO (no confirmadas)
            if (linea.estado == Constantes.EstadosLineaVenta.PRESUPUESTO)
            {
                return "";
            }

            string prefijo = PrefijoCambioReservas(linea, gestorStocks, servicioGestorStocks);

            // Calculamos cuánto falta en el almacén solicitado
            int stockAlmacenSolicitado = gestorStocks.Stock(linea.Producto, linea.almacen);
            int pendientesTotales = servicioGestorStocks.UnidadesPendientesEntregarAlmacen(linea.Producto, linea.almacen);
            int pendientesOtrosPedidos = Math.Max(0, pendientesTotales - linea.Cantidad);
            int disponibleReal = stockAlmacenSolicitado - pendientesOtrosPedidos;
            int cantidadFaltante = Math.Max(0, linea.Cantidad - disponibleReal);

            if (cantidadFaltante <= 0)
            {
                // No falta nada, no necesitamos reservas
                // Carlos 23/10/25: pero si la cantidad cambió, devolvemos el prefijo
                return prefijo;
            }

            // Buscamos en otros almacenes (todos excepto el solicitado)
            List<string> almacenesDisponibles = new List<string>();
            StringBuilder textoReserva = new StringBuilder();

            foreach (string almacen in Constantes.Sedes.ListaSedes)
            {
                if (almacen == linea.almacen)
                {
                    continue; // Saltamos el almacén solicitado
                }

                int stockAlmacen = gestorStocks.Stock(linea.Producto, almacen);
                int pendientesAlmacen = servicioGestorStocks.UnidadesPendientesEntregarAlmacen(linea.Producto, almacen);
                int disponibleAlmacen = stockAlmacen - pendientesAlmacen;

                if (disponibleAlmacen > 0)
                {
                    almacenesDisponibles.Add(almacen);

                    // Guardamos que este almacén tiene reservas
                    if (!almacenesConReservas.ContainsKey(almacen))
                    {
                        almacenesConReservas[almacen] = new HashSet<string>();
                    }
                    _ = almacenesConReservas[almacen].Add(linea.Producto);
                }
            }

            // Generamos el texto de reserva
            if (almacenesDisponibles.Count == 0)
            {
                // Carlos 23/10/25: si no hay stock en otros almacenes, devolvemos solo el prefijo (si existe)
                return prefijo;
            }
            else if (almacenesDisponibles.Count == 1)
            {
                // Solo hay un almacén con stock
                string almacen = almacenesDisponibles[0];
                int stockAlmacen = gestorStocks.Stock(linea.Producto, almacen);
                int pendientesAlmacen = servicioGestorStocks.UnidadesPendientesEntregarAlmacen(linea.Producto, almacen);
                int disponibleAlmacen = stockAlmacen - pendientesAlmacen;
                int cantidadReservar = Math.Min(cantidadFaltante, disponibleAlmacen);

                _ = textoReserva.Append($"<strong>{almacen}: {cantidadReservar} uds</strong>");
            }
            else
            {
                // Carlos 23/10/25: Hay varios almacenes con stock
                // Mostramos cuánto falta EN TOTAL y qué almacenes tienen stock disponible
                _ = textoReserva.Append("<strong>");

                // Primero mostramos cuánto falta en total
                _ = textoReserva.Append($"Faltan {cantidadFaltante} uds. Stock disponible:<br/>");

                // Luego listamos los almacenes con stock disponible
                List<string> reservasPorAlmacen = new List<string>();

                foreach (string almacen in almacenesDisponibles)
                {
                    int stockAlmacen = gestorStocks.Stock(linea.Producto, almacen);
                    int pendientesAlmacen = servicioGestorStocks.UnidadesPendientesEntregarAlmacen(linea.Producto, almacen);
                    int disponibleAlmacen = stockAlmacen - pendientesAlmacen;

                    reservasPorAlmacen.Add($"{almacen}: {disponibleAlmacen} uds");
                }

                _ = textoReserva.Append(string.Join("<br/>", reservasPorAlmacen));
                _ = textoReserva.Append("</strong>");
            }

            // Carlos 23/10/25: combinamos el prefijo (si existe) con el texto de reserva
            return prefijo + textoReserva.ToString();
        }

        /// <summary>
        /// Pedido 925901 (18/11/26): la reserva de una línea que el motor de la fecha de entrega a la agencia (NestoAPI#606) trae de
        /// una tienda: lo que el pie dice que llega de cada tienda («Reposición Reina → Algete»), no la cuenta de
        /// <see cref="CalcularReservasAlmacenes"/> (stock − todos los pendientes). Ya viene de camino o es el componente de un pack: sin
        /// reserva. El «Antes: X uds → Ahora: Y uds» es el de siempre.
        /// </summary>
        internal string CalcularReservasDesdeMotor(LineaPedidoVentaDTO linea, GestorStocks gestorStocks,
            IServicioGestorStocks servicioGestorStocks, Dictionary<string, HashSet<string>> almacenesConReservas)
        {
            if (linea.tipoLinea != Constantes.TiposLineaVenta.PRODUCTO || linea.estado == Constantes.EstadosLineaVenta.PRESUPUESTO)
            {
                return "";
            }
            string prefijo = PrefijoCambioReservas(linea, gestorStocks, servicioGestorStocks);
            List<KeyValuePair<string, int>> reservas = Infraestructure.PedidosVenta.ReglaColorLineaCorreo.ReservasEnTiendas(
                Infraestructure.PedidosVenta.ReglaColorLineaCorreo.PartidasDe(FechaEntregaAgencia, linea.Producto));
            if (!reservas.Any())
            {
                return prefijo;
            }
            foreach (KeyValuePair<string, int> reserva in reservas)
            {
                if (!almacenesConReservas.ContainsKey(reserva.Key))
                {
                    almacenesConReservas[reserva.Key] = new HashSet<string>();
                }
                _ = almacenesConReservas[reserva.Key].Add(linea.Producto);
            }
            return prefijo + "<strong>" + string.Join("<br/>", reservas.Select(r => $"{r.Key}: {r.Value} uds")) + "</strong>";
        }

        /// <summary>Carlos 24/10/25: «Antes: X uds → Ahora: Y uds» solo si el producto anterior TAMBIÉN necesitaba reservas.</summary>
        private static string PrefijoCambioReservas(LineaPedidoVentaDTO linea, GestorStocks gestorStocks, IServicioGestorStocks servicioGestorStocks)
        {
            StringBuilder prefijo = new StringBuilder();
            bool productoAnteriorNecesitabaReservas = false;

            // Verificar si había un cambio de cantidad o producto
            if ((linea.CantidadAnterior.HasValue && linea.CantidadAnterior.Value != linea.Cantidad) || linea.CambioProducto)
            {
                // Determinar qué producto y cantidad usar para verificar si necesitaba reservas antes
                string productoAVerificar = linea.CambioProducto ? linea.ProductoAnterior : linea.Producto;
                int cantidadAVerificar = linea.CantidadAnterior ?? linea.Cantidad;

                // Calcular si el producto anterior necesitaba reservas
                int stockAlmacenAnterior = gestorStocks.Stock(productoAVerificar, linea.almacen);
                int pendientesTotalesAnterior = servicioGestorStocks.UnidadesPendientesEntregarAlmacen(productoAVerificar, linea.almacen);
                // Restar la cantidad actual del pedido para calcular pendientes de otros pedidos
                int pendientesOtrosPedidosAnterior = Math.Max(0, pendientesTotalesAnterior - linea.Cantidad);
                int disponibleAnterior = stockAlmacenAnterior - pendientesOtrosPedidosAnterior;
                int faltanteAnterior = Math.Max(0, cantidadAVerificar - disponibleAnterior);

                productoAnteriorNecesitabaReservas = faltanteAnterior > 0;

                // Solo mostramos el prefijo si el producto anterior TAMBIÉN necesitaba reservas
                if (productoAnteriorNecesitabaReservas && linea.CantidadAnterior.HasValue)
                {
                    _ = prefijo.Append($"<em>Antes: {linea.CantidadAnterior.Value} uds → Ahora: {linea.Cantidad} uds</em><br/>");
                }
            }

            return prefijo.ToString();
        }

        private HashSet<string> ObtenerAlmacenesConReservas()
        {
            HashSet<string> almacenes = new HashSet<string>();
            GestorStocks gestorStocks = new GestorStocks(servicioGestorStocks);

            foreach (LineaPedidoVentaDTO linea in pedido.Lineas)
            {
                // Carlos 24/10/25: Ignorar líneas en estado PRESUPUESTO
                if (linea.tipoLinea != Constantes.TiposLineaVenta.PRODUCTO ||
                    linea.estado == Constantes.EstadosLineaVenta.PRESUPUESTO)
                {
                    continue;
                }

                // Pedido 925901: con motor, las tiendas son las de las partidas «Reposición tienda → Algete» (lo que dice el pie)
                Infraestructure.PedidosVenta.SituacionStockLineaCorreo? delMotor =
                    Infraestructure.PedidosVenta.ReglaColorLineaCorreo.DeLinea(linea, FechaEntregaAgencia, pedido.EsPresupuesto);
                if (delMotor.HasValue)
                {
                    if (delMotor.Value == Infraestructure.PedidosVenta.SituacionStockLineaCorreo.TieneQueVenir)
                    {
                        foreach (KeyValuePair<string, int> reserva in Infraestructure.PedidosVenta.ReglaColorLineaCorreo.ReservasEnTiendas(
                            Infraestructure.PedidosVenta.ReglaColorLineaCorreo.PartidasDe(FechaEntregaAgencia, linea.Producto)))
                        {
                            _ = almacenes.Add(reserva.Key);
                        }
                    }
                    continue;
                }

                string colorCantidad = gestorStocks.ColorStock(linea.Producto, linea.almacen);
                if (colorCantidad != "DeepPink")
                {
                    continue;
                }

                // Esta línea tiene stock en otros almacenes pero no en el solicitado
                // Buscar en qué almacenes hay stock
                foreach (string almacen in Constantes.Sedes.ListaSedes)
                {
                    if (almacen == linea.almacen)
                    {
                        continue;
                    }

                    int stockAlmacen = gestorStocks.Stock(linea.Producto, almacen);
                    int pendientesAlmacen = servicioGestorStocks.UnidadesPendientesEntregarAlmacen(linea.Producto, almacen);
                    int disponibleAlmacen = stockAlmacen - pendientesAlmacen;

                    if (disponibleAlmacen > 0)
                    {
                        _ = almacenes.Add(almacen);
                    }
                }
            }

            return almacenes;
        }

        // Carlos 23/10/25: Obtener almacenes que TENÍAN reservas antes de la modificación
        private HashSet<string> ObtenerAlmacenesConReservasAnteriores()
        {
            HashSet<string> almacenes = new HashSet<string>();
            GestorStocks gestorStocks = new GestorStocks(servicioGestorStocks);

            foreach (LineaPedidoVentaDTO linea in pedido.Lineas)
            {
                // Carlos 24/10/25: Ignorar líneas nuevas, no productos y en estado PRESUPUESTO
                if (linea.EsLineaNueva ||
                    linea.tipoLinea != Constantes.TiposLineaVenta.PRODUCTO ||
                    linea.estado == Constantes.EstadosLineaVenta.PRESUPUESTO)
                {
                    continue;
                }

                // Si no tiene cantidad anterior, asumimos que no había reservas antes
                if (!linea.CantidadAnterior.HasValue)
                {
                    continue;
                }

                // Si cambió el producto, usamos el producto anterior para calcular
                string productoAEvaluar = linea.CambioProducto ? linea.ProductoAnterior : linea.Producto;

                // Calculamos el color que TENÍA antes (usando la cantidad anterior y el producto anterior si cambió)
                int stockAlmacenSolicitado = gestorStocks.Stock(productoAEvaluar, linea.almacen);
                int pendientesTotalesAlmacenSolicitado = servicioGestorStocks.UnidadesPendientesEntregarAlmacen(productoAEvaluar, linea.almacen);
                // Restar la cantidad actual del pedido para calcular pendientes de otros pedidos
                int pendientesOtrosPedidos = Math.Max(0, pendientesTotalesAlmacenSolicitado - linea.Cantidad);
                int disponibleAlmacenSolicitado = stockAlmacenSolicitado - pendientesOtrosPedidos;

                // Si antes no faltaba stock, no había reservas
                int cantidadFaltanteAnterior = linea.CantidadAnterior.Value - disponibleAlmacenSolicitado;
                if (cantidadFaltanteAnterior <= 0)
                {
                    continue;
                }

                // Si llegamos aquí, antes SÍ faltaba stock. Buscar en qué almacenes había stock disponible
                foreach (string almacen in Constantes.Sedes.ListaSedes)
                {
                    if (almacen == linea.almacen)
                    {
                        continue;
                    }

                    int stockAlmacen = gestorStocks.Stock(productoAEvaluar, almacen);
                    int pendientesAlmacen = servicioGestorStocks.UnidadesPendientesEntregarAlmacen(productoAEvaluar, almacen);
                    int disponibleAlmacen = stockAlmacen - pendientesAlmacen;

                    if (disponibleAlmacen > 0)
                    {
                        _ = almacenes.Add(almacen);
                    }
                }
            }

            return almacenes;
        }

        // Carlos 23/10/25: Generar texto para informar que se deben LIBERAR reservas
        // Cambiado de private a internal para poder hacer tests
        internal string GenerarTextoLiberarReservas(
            LineaPedidoVentaDTO linea,
            string productoAnterior,
            int cantidadAnterior,
            GestorStocks gestorStocks,
            IServicioGestorStocks servicioGestorStocks)
        {
            StringBuilder textoLiberar = new StringBuilder();

            // Calcular qué almacenes tenían stock del producto anterior
            int stockAlmacenSolicitado = gestorStocks.Stock(productoAnterior, linea.almacen);
            int pendientesTotalesAlmacenSolicitado = servicioGestorStocks.UnidadesPendientesEntregarAlmacen(productoAnterior, linea.almacen);
            // Restar la cantidad actual del pedido para calcular pendientes de otros pedidos
            int pendientesOtrosPedidos = Math.Max(0, pendientesTotalesAlmacenSolicitado - linea.Cantidad);
            int disponibleAlmacenSolicitado = stockAlmacenSolicitado - pendientesOtrosPedidos;
            int cantidadFaltanteAnterior = Math.Max(0, cantidadAnterior - disponibleAlmacenSolicitado);

            if (cantidadFaltanteAnterior <= 0)
            {
                return ""; // No había reservas antes
            }

            // Buscar en qué almacenes había stock disponible
            List<string> almacenesConStockAnterior = new List<string>();
            foreach (string almacen in Constantes.Sedes.ListaSedes)
            {
                if (almacen == linea.almacen)
                {
                    continue;
                }

                int stockAlmacen = gestorStocks.Stock(productoAnterior, almacen);
                int pendientesAlmacen = servicioGestorStocks.UnidadesPendientesEntregarAlmacen(productoAnterior, almacen);
                int disponibleAlmacen = stockAlmacen - pendientesAlmacen;

                if (disponibleAlmacen > 0)
                {
                    almacenesConStockAnterior.Add(almacen);
                }
            }

            if (almacenesConStockAnterior.Count == 0)
            {
                return ""; // No había almacenes con stock antes
            }

            // Generar el mensaje de liberar
            _ = textoLiberar.Append("<strong style=\"color: green;\">✓ LIBERAR: ");

            if (linea.CambioProducto)
            {
                // Cambió el producto
                _ = textoLiberar.Append($"Antes: {productoAnterior} ({cantidadAnterior} uds)");
                if (linea.Cantidad == 0)
                {
                    _ = textoLiberar.Append(" → ELIMINADO");
                }
                else
                {
                    _ = textoLiberar.Append($" → Ahora: {linea.Producto} ({linea.Cantidad} uds)");
                }
            }
            else if (linea.Cantidad == 0)
            {
                // Se eliminó la línea (cantidad = 0)
                _ = textoLiberar.Append($"{cantidadAnterior} uds ELIMINADAS");
            }
            else if (cantidadAnterior != linea.Cantidad)
            {
                // Cambió la cantidad (disminuyó o aumentó)
                _ = textoLiberar.Append($"Antes: {cantidadAnterior} uds → Ahora: {linea.Cantidad} uds");
            }
            else
            {
                // Carlos 28/10/25: NO cambió nada en la línea, pero llegó stock al almacén principal
                _ = textoLiberar.Append($"{linea.Cantidad} uds - Stock disponible en almacén principal");
            }

            _ = textoLiberar.Append("</strong>");

            return textoLiberar.ToString();
        }

        private string ObtenerCorreoAlmacen(string almacen)
        {
            switch (almacen)
            {
                case Constantes.Almacenes.REINA:
                    return Constantes.Correos.TIENDA_REINA;
                case Constantes.Almacenes.ALCOBENDAS:
                    return Constantes.Correos.TIENDA_ALCOBENDAS;
                default:
                    return null;
            }
        }

        /// <summary>
        /// Issue #110: ¿todas las líneas se entregan el mismo día? Si es así el correo muestra la
        /// fecha una sola vez al pie; si no, cada línea lleva la suya en una columna condicional
        /// (mismo criterio que "Descuento" o "Reservar": la columna solo aparece si aporta algo).
        /// Se compara solo la parte de fecha: la hora no es significativa en la entrega.
        /// Un pedido sin líneas se considera de fecha única, para no sacar una columna vacía.
        /// </summary>
        internal static bool TieneFechaEntregaUnica(IEnumerable<LineaPedidoVentaDTO> lineas)
        {
            if (lineas == null)
            {
                return true;
            }
            List<DateTime> fechas = lineas.Select(l => l.fechaEntrega.Date).Distinct().ToList();
            return fechas.Count <= 1;
        }

        /// <summary>
        /// Issue #110: fila de pie con la fecha de entrega común a todo el pedido. Devuelve cadena
        /// vacía si las líneas tienen fechas distintas (ese caso se resuelve con la columna por
        /// línea) o si no hay líneas.
        /// </summary>
        /// <param name="lineas">Líneas del pedido</param>
        /// <param name="colspan">Número de columnas de la tabla, para el colspan</param>
        /// <summary>
        /// NestoAPI#482: la fila del correo con el modo de entrega («Modo de entrega: Tras reponer de
        /// tiendas») y el de facturación («Modo de facturación: Al completar el pedido», NestoAPI#598,
        /// resuelto con ModosFacturacion.Efectivo; sustituye al antiguo «Marcado mantener junto»). Antes solo salía cuando la casilla
        /// «Servir junto» estaba desmarcada o «Mantener junto» marcada, y hablaba de casillas.
        /// Va en rojo con «¡¡¡ ATENCIÓN !!!» cuando no falta stock de nada pero hay algo por traer de
        /// una tienda y el modo va a partir el pedido en varias entregas (2 «Según vaya entrando» y 4
        /// «Ahora lo que hay, el resto de una vez»), no es de fin de mes y no se factura «al completar».
        /// Carlos, 17/09/26 (pedido 926430): en «Tras reponer de tiendas» NO se avisa, porque ese modo
        /// espera la reposición y sale en una sola entrega; avisar en rojo de una forma correcta de
        /// servir era muy llamativo. «Todo junto» tampoco avisa nunca.
        /// Carlos, 28/09/26: los pedidos de tienda (almacén REI o ALC) tampoco avisan: allí lo normal
        /// es que las líneas se entreguen según vaya entrando el stock.
        /// </summary>
        internal const string LO_PENDIENTE_EN_CUANTO_HAYA_STOCK = "Lo pendiente: se sirve en cuanto haya stock";
        internal const string LO_PENDIENTE_CUANDO_LO_INDIQUE = "Lo pendiente: se entrega cuando usted lo indique";

        /// <summary>
        /// Carlos 30/10/26 (retornos, sugerencia 906): el estado del retorno del envío del pedido va en la misma fila
        /// del modo de entrega, para que cada correo de modificación lo deje constancia sin alargar el correo.
        /// Null si el pedido aún no tiene envío pendiente o en curso (el primer correo suele salir antes de la etiqueta).
        /// </summary>
        internal static string TextoRetorno(short? retorno, int agencia)
        {
            if (retorno == null)
            {
                return null;
            }
            if (retorno == 0)
            {
                return "Retorno: No";
            }
            string nombre = null;
            _ = Agencias.Perfiles.CatalogoServiciosAgencias.De(agencia)?.Retornos.TryGetValue(retorno.Value, out nombre);
            return "Retorno: " + (string.IsNullOrWhiteSpace(nombre) ? "Sí" : nombre);
        }

        private string LeerTextoRetorno(PedidoVentaDTO pedido)
        {
            try
            {
                var envio = db.EnviosAgencias
                    .Where(e => e.Empresa == pedido.empresa && e.Pedido == pedido.numero
                        && (e.Estado == Constantes.Agencias.ESTADO_PENDIENTE || e.Estado == Constantes.Agencias.ESTADO_EN_CURSO))
                    .OrderByDescending(e => e.Numero)
                    .Select(e => new { e.Retorno, e.Agencia })
                    .FirstOrDefault();
                return envio == null ? null : TextoRetorno(envio.Retorno, envio.Agencia);
            }
            catch (Exception ex)
            {
                // El correo del pedido no puede caerse por esto.
                ElmahHelper.Log(ex);
                return null;
            }
        }

        internal static string GenerarHtmlModoServicio(PedidoVentaDTO pedido, bool faltaStockDeAlgo, bool tieneQueVenirAlgunProducto, int colspan, string textoRetorno = null)
        {
            byte modo = Constantes.Pedidos.ModosServicio.Efectivo(pedido.modoServicio, pedido.servirJunto);
            byte modoFacturacion = Constantes.Pedidos.ModosFacturacion.Efectivo(pedido.modoFacturacion, pedido.mantenerJunto);

            string color = "black";
            string texto = string.Empty;
            if (!faltaStockDeAlgo && tieneQueVenirAlgunProducto
                && Constantes.Pedidos.ModosServicio.SaleEnVariasEntregasSiHayQueReponer(modo)
                && pedido.periodoFacturacion != Constantes.Pedidos.PERIODO_FACTURACION_FIN_DE_MES && !Constantes.Pedidos.ModosFacturacion.EsAlCompletar(modoFacturacion)
                && !EsPedidoDeTienda(pedido))
            {
                color = "red";
                texto = "¡¡¡ ATENCIÓN !!! ";
            }
            texto += "Modo de entrega: " + Constantes.Pedidos.ModosServicio.Nombre(modo);
            // NestoAPI#688 (decisión 6): con «Todo junto» la facturación no se enseña (la ponen los triggers), salvo «Todo ahora».
            bool todoAhora = Constantes.Pedidos.ModosFacturacion.EsTodoAhora(modoFacturacion);
            if (!Constantes.Pedidos.ModosServicio.EsTodoJunto(modo) || todoAhora)
            {
                texto += ". Modo de facturación: " + Constantes.Pedidos.ModosFacturacion.Nombre(modoFacturacion);
            }
            if (todoAhora && !pedido.notaEntrega)
            {
                texto += pedido.servirPendienteAlHaberStock == true
                    ? ". " + LO_PENDIENTE_EN_CUANTO_HAYA_STOCK
                    : ". " + LO_PENDIENTE_CUANDO_LO_INDIQUE;
            }
            if (!string.IsNullOrEmpty(textoRetorno))
            {
                texto += ". " + textoRetorno;
            }

            StringBuilder s = new StringBuilder();
            _ = s.AppendLine("<tr style=\"color: " + color + ";\">");
            _ = s.AppendLine($"<td colspan='{colspan}'>{texto}</td>");
            _ = s.AppendLine("</tr>");
            return s.ToString();
        }

        /// <summary>
        /// Pedido 929421 (Carlos, 27/11/26): el bloque de entrega del pie (modo de entrega y de facturación, «Fecha de entrega» común y la
        /// fecha de entrega a la agencia con su «⚠ Cambia la fecha…»). Sin nada por entregar (<see cref="Infraestructure.PedidosVenta.ReglaEstadoLineasCorreo"/>)
        /// no sale nada: no es un cambio de fecha, es que ya no hay entrega (solo el retorno del envío, si lo hay, que es del envío).
        /// A medias, primero la frase de a qué se refiere y la fecha común de lo pendiente. Sin nada servido, idéntico a lo de siempre.
        /// </summary>
        internal static string GenerarHtmlBloqueEntrega(PedidoVentaDTO pedido, bool faltaStockDeAlgo, bool tieneQueVenirAlgunProducto,
            int colspan, string textoRetorno, FechaEntregaAgenciaDTO fechaEntregaAgencia, bool esModificacion,
            ISet<string> productosPendientesDeAlmacen = null)
        {
            StringBuilder s = new StringBuilder();
            if (!Infraestructure.PedidosVenta.ReglaEstadoLineasCorreo.QuedaAlgoPorEntregar(pedido.Lineas))
            {
                if (!string.IsNullOrEmpty(textoRetorno))
                {
                    _ = s.AppendLine("<tr>");
                    _ = s.AppendLine($"<td colspan='{colspan}'>{textoRetorno}</td>");
                    _ = s.AppendLine("</tr>");
                }
                return s.ToString();
            }
            string loQueFalta = Infraestructure.PedidosVenta.ReglaEstadoLineasCorreo.FraseLoQueFalta(pedido.Lineas);
            if (loQueFalta != null)
            {
                _ = s.AppendLine("<tr>");
                _ = s.AppendLine($"<td colspan='{colspan}' style=\"text-align:left\"><b>{EscaparHtml(loQueFalta)}</b></td>");
                _ = s.AppendLine("</tr>");
            }
            _ = s.Append(GenerarHtmlModoServicio(pedido, faltaStockDeAlgo, tieneQueVenirAlgunProducto, colspan, textoRetorno));
            _ = s.Append(GenerarHtmlFechaEntregaComun(Infraestructure.PedidosVenta.ReglaEstadoLineasCorreo.LineasParaFechas(pedido.Lineas), colspan));
            _ = s.Append(GenerarHtmlFechaEntregaAgencia(fechaEntregaAgencia, pedido.EsPresupuesto, esModificacion, pedido.Lineas, colspan,
                pedido.servirPendienteAlHaberStock == true, productosPendientesDeAlmacen));
            return s.ToString();
        }

        /// <summary>Pedido 929421: la frase de arriba del correo cuando ya no queda nada por entregar (vacía si queda algo).</summary>
        internal static string GenerarHtmlTodoServido(IEnumerable<LineaPedidoVentaDTO> lineas)
        {
            string frase = Infraestructure.PedidosVenta.ReglaEstadoLineasCorreo.FraseTodoServido(lineas);
            return frase == null
                ? string.Empty
                : "<p style=\"background-color:#e7f1ff; border:2px solid #0d6efd; padding:10px\"><b>&#9432; " + EscaparHtml(frase) + "</b></p>" + Environment.NewLine;
        }

        /// <summary>
        /// Pedido 929421: la marca de la línea en la celda de la descripción, debajo del texto. Las servidas en gris (no cambian el color
        /// de la fila, que sigue siendo el de siempre); «Pendiente de entregar» con el color de su fila. Vacía si no lleva marca.
        /// </summary>
        internal static string HtmlMarcaEstadoLinea(LineaPedidoVentaDTO linea, bool pedidoAMedias)
        {
            string marca = Infraestructure.PedidosVenta.ReglaEstadoLineasCorreo.Marca(linea, pedidoAMedias);
            if (marca == null)
            {
                return string.Empty;
            }
            return Infraestructure.PedidosVenta.ReglaEstadoLineasCorreo.EstaServida(linea)
                ? "<br><small style=\"color:#555555\"><b>" + EscaparHtml(marca) + "</b></small>"
                : "<br><small><b>" + EscaparHtml(marca) + "</b></small>";
        }

        internal static bool EsPedidoDeTienda(PedidoVentaDTO pedido)
        {
            string almacen = pedido.Lineas?.FirstOrDefault()?.almacen?.Trim();
            return almacen == Constantes.Almacenes.REINA || almacen == Constantes.Almacenes.ALCOBENDAS;
        }

        private static readonly CultureInfo castellano = new CultureInfo("es-ES");

        /// <summary>
        /// NestoAPI#606 (petición de Carlos, 09/10/26): en el correo, la fecha de entrega a la agencia que se le ha dicho al
        /// cliente y el desglose de por qué (stock, reposición de tienda con su ruta y llegada, pedido a proveedor con su número
        /// y fecha prevista, sin fecha). En la modificación, la prometida al crearlo frente a la de ahora, resaltada si cambia.
        /// Pura: todo sale de <paramref name="fecha"/> (<see cref="Infraestructure.PedidosVenta.CalculadoraFechaEntregaAgencia"/>),
        /// aquí solo se pinta. Vacía en presupuestos, sin cálculo (falló) o sin nada que decir.
        /// </summary>
        /// <param name="productosPendientesDeAlmacen">Caso 931007: lo añadido a un pedido en preparación que Almacén aún no ha dicho si entra hoy.</param>
        internal static string GenerarHtmlFechaEntregaAgencia(FechaEntregaAgenciaDTO fecha, bool esPresupuesto, bool esModificacion,
            IEnumerable<LineaPedidoVentaDTO> lineas, int colspan, bool servirPendienteAlHaberStock = false,
            ISet<string> productosPendientesDeAlmacen = null)
        {
            if (fecha == null || esPresupuesto)
            {
                return string.Empty;
            }
            List<PartidaFechaEntregaAgenciaDTO> desglose = fecha.Desglose ?? new List<PartidaFechaEntregaAgenciaDTO>();
            DateTime? ahora = fecha.FechaEntregaAgencia?.Date;
            DateTime? prometida = fecha.FechaPrometida?.Date;
            if (!ahora.HasValue && !desglose.Any() && !(esModificacion && prometida.HasValue))
            {
                return string.Empty; // Nada sale de Algete por agencia (p. ej. pedido de tienda): nada que decir.
            }

            Dictionary<string, string> descripciones = (lineas ?? Enumerable.Empty<LineaPedidoVentaDTO>())
                .Where(l => l != null && !string.IsNullOrWhiteSpace(l.Producto) && !string.IsNullOrWhiteSpace(l.texto))
                .GroupBy(l => l.Producto.Trim(), StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().texto.Trim(), StringComparer.OrdinalIgnoreCase);

            StringBuilder s = new StringBuilder();
            _ = s.AppendLine("<tr>");
            _ = s.Append($"<td colspan='{colspan}' style=\"text-align:left\">");

            string textoAhora = ahora.HasValue ? DiaCorreo(ahora.Value) : "sin fecha";
            if (esModificacion && prometida.HasValue && prometida != ahora)
            {
                _ = s.Append("<p style=\"background-color:#fff3cd; border:2px solid #ffc107; padding:6px; margin:0 0 4px 0\"><b>&#9888; Cambia la fecha de " +
                    $"entrega a la agencia. Antes: {DiaCorreo(prometida.Value)} &rarr; Ahora: {textoAhora}</b></p>");
            }
            else if (esModificacion && prometida.HasValue)
            {
                _ = s.Append($"<b>Entrega a la agencia: {textoAhora}</b> (la misma que se le dijo al cliente al crear el pedido)<br>");
            }
            else if (esModificacion)
            {
                _ = s.Append($"<b>Entrega a la agencia: {textoAhora}</b> (el pedido no tiene fecha prometida guardada: es anterior o nació sin fecha)<br>");
            }
            else
            {
                _ = s.Append($"<b>Entrega a la agencia: {textoAhora}</b>" + (ahora.HasValue ? " (la que se le ha dicho al cliente)" : string.Empty) + "<br>");
            }

            // Sugerencia 1340: el pedido en modo 6 sale con lo pendiente del cliente: con qué y, si es eso lo que lo retrasa, qué espera.
            if (!string.IsNullOrWhiteSpace(fecha.JuntoConPendiente?.Texto))
            {
                _ = s.Append(EscaparHtml(fecha.JuntoConPendiente.Texto.Trim()) + "<br>");
            }

            if (ahora.HasValue && fecha.Aplica == FechaEntregaAgenciaDTO.APLICA_PRIMERA && fecha.EntregaCompleta?.Date != ahora)
            {
                _ = s.Append(FraseRestoPrimeraEntrega(fecha.EntregaCompleta, desglose, servirPendienteAlHaberStock) + "<br>");
            }

            if (desglose.Any())
            {
                // Carlos (13/10/26): nada sale antes que la entrega en la que va. Con «Todo junto» espera al pedido entero y con
                // «Tras reponer de tiendas» la primera entrega espera a lo que llega de las tiendas; la fecha de lo que podría salir
                // antes confunde («el resto puede salir el martes» y no sale hasta el jueves). Solo lleva fecha lo que la marca.
                // Todo junto y sin fecha: no sale nada hasta que la haya, así que ninguna parte lleva la suya.
                bool todoJunto = fecha.Aplica == FechaEntregaAgenciaDTO.APLICA_COMPLETA;
                DateTime? esperaHasta = ahora ?? (todoJunto ? DateTime.MaxValue : (DateTime?)null);
                bool algunoEspera = esperaHasta.HasValue && desglose.Any(p => p.PuedeSalirEl.HasValue && p.PuedeSalirEl.Value.Date < esperaHasta.Value);
                bool esperaLoPendiente = fecha.JuntoConPendiente?.LoRetrasaLoPendiente == true;
                string porQue = esperaLoPendiente ? "Lo de este pedido (espera a lo pendiente del cliente para salir junto):"
                    : !algunoEspera ? "Por qué:"
                    : todoJunto ? "Por qué (va todo junto: sale cuando esté todo):"
                    : "Por qué (lo que hay en Algete espera para salir en la misma entrega que lo que llega):";
                _ = s.Append(esModificacion && prometida.HasValue && prometida != ahora
                    ? $"Por qué sale {(ahora.HasValue ? "el " + textoAhora : "sin fecha")} con el pedido como queda:"
                    : porQue);
                _ = s.Append("<ul style=\"margin:2px 0 2px 0\">");
                foreach (string item in ItemsDesglose(desglose, descripciones, esperaHasta, todoJunto, productosPendientesDeAlmacen))
                {
                    _ = s.Append(item);
                }
                _ = s.Append("</ul>");
            }
            // Pedido 931105: lo que retrasa la fecha es la fecha de entrega del pedido (la misma frase que el motivo del motor)
            if (fecha.NoAntesDeFechaEntrega.HasValue)
            {
                _ = s.Append(EscaparHtml(Infraestructure.PedidosVenta.TextosCertezaFechaEntrega.FechaEntregaDelPedido(fecha.NoAntesDeFechaEntrega.Value, DiaCorreo)) + "<br>");
            }
            if (!string.IsNullOrWhiteSpace(fecha.Aviso))
            {
                _ = s.Append("<i>" + EscaparHtml(fecha.Aviso.Trim()) + "</i>");
            }
            _ = s.AppendLine("</td>");
            _ = s.AppendLine("</tr>");
            return s.ToString();
        }

        /// <summary>
        /// La frase tras «Entrega a la agencia» cuando esa es solo la primera entrega. Carlos (13/10/26, pedido 928335): con
        /// facturación «todo ahora» lo que no sale en la primera entrega se factura ya y pasa a la nota de entrega, que nace SIN
        /// fecha (NestoAPI#582: la pone almacén). Decir solo «lo que falta aún no tiene fecha» junto a un desglose con todas las
        /// fechas («puede salir el jueves») se contradecía: se dice por qué no tiene fecha y cuándo podría salir.
        /// </summary>
        internal static string FraseRestoPrimeraEntrega(DateTime? entregaCompleta, List<PartidaFechaEntregaAgenciaDTO> desglose,
            bool servirPendienteAlHaberStock = false)
        {
            if (entregaCompleta.HasValue)
            {
                return $"Es la primera entrega; el pedido queda completo el {DiaCorreo(entregaCompleta.Value)}.";
            }
            List<PartidaFechaEntregaAgenciaDTO> aNota = (desglose ?? new List<PartidaFechaEntregaAgenciaDTO>()).Where(p => p.ANotaDeEntrega).ToList();
            if (!aNota.Any())
            {
                return "Es la primera entrega; lo que falta aún no tiene fecha.";
            }
            // NestoAPI#688: con la casilla, la nota nace con fecha y sale todo junto en cuanto haya stock.
            string inicio = servirPendienteAlHaberStock
                ? "Es la primera entrega; se factura todo ahora y lo que falta pasa a una nota de entrega que sale, todo junto, en cuanto haya stock"
                : "Es la primera entrega; se factura todo ahora y lo que falta pasa a una nota de entrega que nace sin fecha (la pone almacén)";
            return aNota.All(p => p.PuedeSalirEl.HasValue)
                ? $"{inicio}: podría salir el {DiaCorreo(aNota.Max(p => p.PuedeSalirEl.Value))}."
                : $"{inicio}: parte de lo que falta aún no tiene fecha de llegada.";
        }

        /// <summary>Un motivo del desglose: los productos que salen por la misma razón el mismo día.</summary>
        private sealed class BloqueDesglose
        {
            public string Cabecera;
            /// <summary>Lo que va tras la lista (o tras la cabecera si no se lista), antes del punto.</summary>
            public string Detalle = string.Empty;
            /// <summary>Lo que va tras el punto (el aviso del proveedor vencido).</summary>
            public string Coletilla = string.Empty;
            public string Estilo = string.Empty;
            /// <summary>NestoAPI#853: el grado de certeza de un vistazo, al principio («<b>[Aproximada]</b> »); vacía en lo seguro.</summary>
            public string Etiqueta = string.Empty;
            public List<PartidaFechaEntregaAgenciaDTO> Partidas;
        }

        /// <summary>
        /// Carlos (13/10/26, quejas de varios compañeros): el motivo de la fecha tiene que leerse de un vistazo. Si todo sale
        /// por la misma razón no se lista nada («Todo el pedido: con stock en Algete…»); si no, el motivo con más productos
        /// (al menos dos y más que cualquier otro) va al final sin lista («El resto: …») y solo se listan las excepciones: de
        /// diez productos, si falta uno se nombra el que falta, y si faltan nueve, el que hay.
        /// </summary>
        private static IEnumerable<string> ItemsDesglose(List<PartidaFechaEntregaAgenciaDTO> desglose, Dictionary<string, string> descripciones,
            DateTime? esperaHasta, bool todoJunto = false, ISet<string> productosPendientesDeAlmacen = null)
        {
            string Producto(PartidaFechaEntregaAgenciaDTO p)
            {
                string codigo = p.Producto?.Trim();
                string texto = codigo != null && descripciones.TryGetValue(codigo, out string descripcion) ? $"{codigo} {descripcion}" : codigo;
                return EscaparHtml(texto) + $" ({p.Unidades} {(p.Unidades == 1 ? "ud." : "uds.")})";
            }
            string Lista(IEnumerable<PartidaFechaEntregaAgenciaDTO> partidas) => string.Join(", ", partidas.Select(Producto));

            List<BloqueDesglose> bloques = BloquesDesglose(desglose, esperaHasta, todoJunto, productosPendientesDeAlmacen);
            BloqueDesglose resumido = bloques
                .Where(b => b.Partidas.Count >= 2 && bloques.All(o => o == b || o.Partidas.Count < b.Partidas.Count))
                .FirstOrDefault();

            foreach (BloqueDesglose b in bloques.Where(b => b != resumido))
            {
                yield return $"<li{b.Estilo}>{b.Etiqueta}{b.Cabecera}: {Lista(b.Partidas)}{b.Detalle}.{b.Coletilla}</li>";
            }
            if (resumido != null)
            {
                string prefijo = bloques.Count == 1 ? "Todo el pedido" : "El resto";
                string cabecera = char.ToLower(resumido.Cabecera[0], castellano) + resumido.Cabecera.Substring(1);
                yield return $"<li{resumido.Estilo}>{resumido.Etiqueta}{prefijo}: {cabecera}{resumido.Detalle}.{resumido.Coletilla}</li>";
            }
        }

        /// <param name="esperaHasta">El día en que sale la entrega: lo que podría salir antes espera a ella y no lleva fecha.</param>
        /// <summary>
        /// Caso 931007: las partidas con stock en Algete de un pedido que ya tiene algo en el picking que se añadieron DESPUÉS de sacarlo: las
        /// que se han pedido a Almacén para el envío de hoy y, con «Todo junto», todas (su picking coge todo o nada, así que solo puede ser
        /// algo añadido después: datos de antes de este cambio). Vacía si no hay nada en el picking.
        /// </summary>
        internal static List<PartidaFechaEntregaAgenciaDTO> PartidasAnadidasTrasElPicking(IEnumerable<PartidaFechaEntregaAgenciaDTO> desglose, bool todoJunto,
            ISet<string> productosPendientesDeAlmacen)
        {
            List<PartidaFechaEntregaAgenciaDTO> todas = (desglose ?? Enumerable.Empty<PartidaFechaEntregaAgenciaDTO>()).Where(p => p != null).ToList();
            if (!todas.Any(p => p.Origen == PartidaFechaEntregaAgenciaDTO.ORIGEN_PICKING))
            {
                return new List<PartidaFechaEntregaAgenciaDTO>();
            }
            return todas.Where(p => p.Origen == PartidaFechaEntregaAgenciaDTO.ORIGEN_ALGETE
                && (todoJunto || productosPendientesDeAlmacen?.Contains(p.Producto?.Trim() ?? string.Empty) == true)).ToList();
        }

        /// <param name="todoJunto">Caso 931007: con «Todo junto», lo que hay en Algete sin picking en un pedido que ya tiene picking solo puede
        /// ser algo añadido después (el picking de un «todo junto» coge todo o nada).</param>
        /// <param name="productosPendientesDeAlmacen">Caso 931007: lo añadido que se ha pedido a Almacén para el envío de hoy.</param>
        private static List<BloqueDesglose> BloquesDesglose(List<PartidaFechaEntregaAgenciaDTO> desglose, DateTime? esperaHasta,
            bool todoJunto = false, ISet<string> productosPendientesDeAlmacen = null)
        {
            string PuedeSalirSiempre(PartidaFechaEntregaAgenciaDTO p) => p.PuedeSalirEl.HasValue ? $"puede salir el {DiaCorreo(p.PuedeSalirEl.Value)}" : "sin fecha";
            string PuedeSalir(PartidaFechaEntregaAgenciaDTO p) =>
                esperaHasta.HasValue && p.PuedeSalirEl.HasValue && p.PuedeSalirEl.Value.Date < esperaHasta.Value ? null : PuedeSalirSiempre(p);
            string Parentesis(params string[] partes)
            {
                string dentro = string.Join("; ", partes.Where(t => !string.IsNullOrEmpty(t)));
                return dentro.Length == 0 ? string.Empty : $" ({dentro})";
            }
            var bloques = new List<BloqueDesglose>();
            // NestoAPI#853: la etiqueta de certeza del bloque (TextosCertezaFechaEntrega, la misma pieza que el motivo y la promesa en riesgo)
            string EtiquetaDe(PartidaFechaEntregaAgenciaDTO p)
            {
                string etiqueta = Infraestructure.PedidosVenta.TextosCertezaFechaEntrega.Etiqueta(Infraestructure.PedidosVenta.TextosCertezaFechaEntrega.Certeza(p));
                return etiqueta == null ? string.Empty : $"<b>[{etiqueta}]</b> ";
            }

            List<PartidaFechaEntregaAgenciaDTO> enPicking = desglose.Where(p => p.Origen == PartidaFechaEntregaAgenciaDTO.ORIGEN_PICKING).ToList();
            if (enPicking.Any())
            {
                bloques.Add(new BloqueDesglose { Cabecera = "Ya en el picking (sale hoy)", Partidas = enPicking });
            }
            // Caso 931007: lo añadido después de sacar el picking no «puede salir» sin más: o Almacén lo mete en el envío de hoy, o sale aparte
            List<PartidaFechaEntregaAgenciaDTO> anadidas = PartidasAnadidasTrasElPicking(desglose, todoJunto, productosPendientesDeAlmacen);
            foreach (var grupo in anadidas.GroupBy(p => productosPendientesDeAlmacen?.Contains(p.Producto?.Trim() ?? string.Empty) == true))
            {
                bloques.Add(new BloqueDesglose
                {
                    Cabecera = "Añadido después de sacar el picking" + (grupo.Key
                        ? " (pendiente de que Almacén diga si entra en el envío de hoy)"
                        : Parentesis("sale aparte", PuedeSalirSiempre(grupo.First()))),
                    Estilo = " style=\"color:#b26a00\"",
                    Partidas = grupo.ToList()
                });
            }
            foreach (var grupo in desglose.Where(p => p.Origen == PartidaFechaEntregaAgenciaDTO.ORIGEN_ALGETE && !anadidas.Contains(p)).GroupBy(p => PuedeSalir(p)))
            {
                bloques.Add(new BloqueDesglose { Cabecera = $"Con stock en Algete{Parentesis(PuedeSalir(grupo.First()))}", Partidas = grupo.ToList() });
            }
            // NestoAPI#606 (kits, 13/10/26): lo que falta en Algete y sale desmontando un kit libre que lo lleva.
            foreach (var grupo in desglose.Where(p => p.Origen == PartidaFechaEntregaAgenciaDTO.ORIGEN_KIT).GroupBy(p => new { p.Kit, Salida = PuedeSalir(p) }))
            {
                bloques.Add(new BloqueDesglose
                {
                    Cabecera = $"Desmontando el kit {EscaparHtml(grupo.Key.Kit)} en Algete{Parentesis(grupo.Key.Salida)}",
                    Partidas = grupo.ToList()
                });
            }
            // NestoAPI#606 (packs montables, 18/11/26): el pack se monta en Algete con sus componentes (ya allí, o cuando llegue el que falta)
            foreach (var grupo in desglose.Where(p => p.Origen == PartidaFechaEntregaAgenciaDTO.ORIGEN_MONTAJE)
                .GroupBy(p => new { Componente = p.ComponenteQueFalta?.Trim(), p.OrigenComponente, p.Tienda, p.FechaPrevistaProveedor, Salida = PuedeSalir(p) }))
            {
                PartidaFechaEntregaAgenciaDTO p = grupo.First();
                string llegada = Infraestructure.PedidosVenta.MontajeKits.LlegadaComponente(p, DiaCorreo);
                bloques.Add(string.IsNullOrWhiteSpace(grupo.Key.Componente)
                    ? new BloqueDesglose
                    {
                        Cabecera = $"Se monta en Algete con sus componentes{Parentesis(grupo.Key.Salida)}",
                        Partidas = grupo.ToList()
                    }
                    : new BloqueDesglose
                    {
                        Cabecera = $"Se monta en Algete cuando llegue {EscaparHtml(Infraestructure.PedidosVenta.MontajeKits.Componente(p))}" +
                            Parentesis(EscaparHtml(llegada), Infraestructure.PedidosVenta.TextosCertezaFechaEntrega.Calificativo(p), grupo.Key.Salida),
                        Etiqueta = EtiquetaDe(p),
                        Partidas = grupo.ToList()
                    });
            }
            foreach (var grupo in desglose.Where(p => p.Origen == PartidaFechaEntregaAgenciaDTO.ORIGEN_TIENDA && !p.VaHaciaTienda)
                .GroupBy(p => new { p.Tienda, p.LlegaAAlgete, p.PuedeSalirEl }))
            {
                string tienda = EscaparHtml(Infraestructure.PedidosVenta.CalculadoraFechaEntregaAgencia.NombreAlmacen(grupo.Key.Tienda));
                string llegada = grupo.Key.LlegaAAlgete.HasValue
                    ? $"llega a Algete el {DiaCorreo(grupo.Key.LlegaAAlgete.Value)} hacia las {grupo.Key.LlegaAAlgete.Value.ToString("HH:mm", castellano)}"
                    : null;
                string sinCalendario = grupo.Key.PuedeSalirEl.HasValue ? string.Empty : $" ({EscaparHtml(grupo.First().MotivoSinFecha)})";
                string salida = PuedeSalir(grupo.First());
                string enTiendas = grupo.Key.PuedeSalirEl.HasValue ? Infraestructure.PedidosVenta.TextosCertezaFechaEntrega.TEXTO_EN_TIENDAS : null;
                bloques.Add(new BloqueDesglose
                {
                    Cabecera = $"Reposición {tienda} &rarr; Algete{Parentesis(llegada, salida == null ? null : salida + sinCalendario, enTiendas)}",
                    Etiqueta = EtiquetaDe(grupo.First()),
                    Partidas = grupo.ToList()
                });
            }
            // Incidencia 1688 (pedido 933092): lo que va de camino A una tienda y tiene que volver a Algete (fecha aproximada, nunca «ya está en nuestras tiendas»)
            foreach (var grupo in desglose.Where(p => p.VaHaciaTienda).GroupBy(p => new { p.Tienda, p.TraspasoHaciaTienda, p.LlegaAAlgete, p.PuedeSalirEl }))
            {
                PartidaFechaEntregaAgenciaDTO p = grupo.First();
                string tienda = EscaparHtml(Infraestructure.PedidosVenta.CalculadoraFechaEntregaAgencia.NombreAlmacen(grupo.Key.Tienda));
                string llegada = grupo.Key.LlegaAAlgete.HasValue
                    ? $"vuelve a Algete el {DiaCorreo(grupo.Key.LlegaAAlgete.Value)} hacia las {grupo.Key.LlegaAAlgete.Value.ToString("HH:mm", castellano)}"
                    : null;
                string sinCalendario = grupo.Key.PuedeSalirEl.HasValue ? string.Empty : $" ({EscaparHtml(p.MotivoSinFecha)})";
                string salida = PuedeSalir(p);
                string reposicion = grupo.Key.TraspasoHaciaTienda.HasValue ? $" en la reposición {grupo.Key.TraspasoHaciaTienda.Value}" : string.Empty;
                bloques.Add(new BloqueDesglose
                {
                    Cabecera = $"Va camino de {tienda}{reposicion} y tiene que volver a Algete" +
                        Parentesis(llegada, salida == null ? null : salida + sinCalendario, Infraestructure.PedidosVenta.TextosCertezaFechaEntrega.Calificativo(p)),
                    Etiqueta = EtiquetaDe(p),
                    Partidas = grupo.ToList()
                });
            }
            foreach (var grupo in desglose.Where(p => p.Origen == PartidaFechaEntregaAgenciaDTO.ORIGEN_EN_CAMINO).GroupBy(p => PuedeSalir(p)))
            {
                bloques.Add(new BloqueDesglose
                {
                    Cabecera = $"Ya viene de camino desde una tienda{Parentesis(PuedeSalir(grupo.First()))}",
                    Etiqueta = EtiquetaDe(grupo.First()),
                    Partidas = grupo.ToList()
                });
            }
            foreach (var grupo in desglose.Where(p => p.Origen == PartidaFechaEntregaAgenciaDTO.ORIGEN_PROVEEDOR)
                .GroupBy(p => new { p.PedidoProveedor, p.FechaPrevistaProveedor, p.LlegadaSupuesta, p.PuedeSalirEl, p.ConSeguimientoAgencia, p.AgenciaSeguimiento }))
            {
                PartidaFechaEntregaAgenciaDTO p = grupo.First();
                string pedidoProveedor = p.PedidoProveedor.HasValue ? $"Pedido a proveedor {p.PedidoProveedor.Value}" : "Pedido a proveedor";
                var bloque = new BloqueDesglose { Partidas = grupo.ToList(), Etiqueta = EtiquetaDe(p) };
                if (!p.FechaPrevistaProveedor.HasValue)
                {
                    bloque.Cabecera = $"{pedidoProveedor} sin fecha prevista";
                }
                else if (p.LlegadaSupuesta.HasValue)
                {
                    bloque.Cabecera = $"{pedidoProveedor}, prevista el {DiaCorreo(p.FechaPrevistaProveedor.Value)}";
                    bloque.Coletilla = $" La fecha prevista ya pasó y no ha llegado; suponemos que llega el {DiaCorreo(p.LlegadaSupuesta.Value)} y {PuedeSalirSiempre(p)}, " +
                        "pero puede retrasarse.";
                    bloque.Estilo = " style=\"color:red\"";
                }
                else
                {
                    // NestoAPI#853: «ya enviado por UPS, que prevé entregarlo el…» (prácticamente segura) o «llegada estimada el…» (aproximada)
                    bloque.Cabecera = $"{pedidoProveedor}, {EscaparHtml(Infraestructure.PedidosVenta.TextosCertezaFechaEntrega.LlegadaProveedor(p, DiaCorreo))}" +
                        Parentesis(Infraestructure.PedidosVenta.TextosCertezaFechaEntrega.Calificativo(p), PuedeSalir(p));
                }
                bloques.Add(bloque);
            }
            foreach (var grupo in desglose.Where(p => p.Origen == PartidaFechaEntregaAgenciaDTO.ORIGEN_SIN_STOCK)
                .GroupBy(p => new
                {
                    Motivo = string.IsNullOrWhiteSpace(p.MotivoSinFecha) ? "no hay stock ni fecha de llegada" : p.MotivoSinFecha.Trim(),
                    p.FechaOrientativa, p.PedidoProveedorOrientativo, p.FechaPrevistaProveedorOrientativo
                }))
            {
                // NestoAPI#853: sin fecha, pero con la estimación orientativa si la hay (no es un compromiso)
                string orientativa = Infraestructure.PedidosVenta.TextosCertezaFechaEntrega.SinFechaOrientativa(grupo.First(), DiaCorreo);
                bloques.Add(orientativa == null
                    ? new BloqueDesglose { Cabecera = "Sin fecha", Detalle = ": " + EscaparHtml(grupo.Key.Motivo), Partidas = grupo.ToList() }
                    : new BloqueDesglose { Cabecera = "Sin fecha todavía", Detalle = ": " + EscaparHtml(orientativa), Etiqueta = EtiquetaDe(grupo.First()), Partidas = grupo.ToList() });
            }
            return bloques;
        }

        /// <summary>Solo &amp; &lt; &gt; y comillas: las tildes se quedan como están (WebUtility.HtmlEncode las convierte en &amp;#250;).</summary>
        private static string EscaparHtml(string texto) => (texto ?? string.Empty)
            .Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\"", "&quot;");

        /// <summary>«jueves 15/10/2026».</summary>
        internal static string DiaCorreo(DateTime dia) => dia.ToString("dddd dd/MM/yyyy", castellano);

        internal static string GenerarHtmlFechaEntregaComun(IEnumerable<LineaPedidoVentaDTO> lineas, int colspan)
        {
            List<LineaPedidoVentaDTO> listaLineas = lineas?.ToList() ?? new List<LineaPedidoVentaDTO>();
            if (!listaLineas.Any() || !TieneFechaEntregaUnica(listaLineas))
            {
                return string.Empty;
            }

            DateTime fecha = listaLineas.First().fechaEntrega.Date;
            StringBuilder s = new StringBuilder();
            _ = s.AppendLine("<tr>");
            _ = s.AppendLine($"<td colspan='{colspan}' style=\"text-align:right\">Fecha de entrega: {fecha.ToShortDateString()}</td>");
            _ = s.AppendLine("</tr>");
            return s.ToString();
        }

        /// <summary>
        /// Carlos 01/12/25: Método interno para generar el HTML de la sección de validación (Issue #48)
        /// Extraído para poder testear que la respuestaValidacion se muestra correctamente
        /// </summary>
        /// <param name="creadoSinPasarValidacion">Si el pedido fue creado sin pasar validación</param>
        /// <param name="respuesta">La respuesta de validación (puede ser null)</param>
        /// <param name="colspan">Número de columnas para el colspan</param>
        /// <returns>HTML de la sección de validación, o string vacío si no aplica</returns>
        /// <param name="separadoDelPedido">Pedido 931846: el pedido del que el sistema ha separado lo añadido en preparación (null si no).</param>
        /// <param name="validadoAlAnadirse">Pedido 931846: la marca de «sin validar» la puso el sistema porque las líneas ya pasaron la validación
        /// al añadirse: no se dice «creado sin pasar validación», solo se avisa si hoy no la pasaría.</param>
        internal string GenerarHtmlSeccionValidacion(bool creadoSinPasarValidacion, RespuestaValidacion respuesta, int colspan, string autorizadoPor = null,
            int? separadoDelPedido = null, bool validadoAlAnadirse = false)
        {
            string separacion = separadoDelPedido.HasValue
                ? $"<tr><td colspan='{colspan}'>Pedido creado automáticamente al separar del pedido {separadoDelPedido.Value} lo que se le añadió cuando ya estaba en preparación.</td></tr>{Environment.NewLine}"
                : string.Empty;
            if (!creadoSinPasarValidacion)
            {
                return separacion;
            }
            if (validadoAlAnadirse)
            {
                // Nadie decidió saltarse la validación: solo se dice si algo ha cambiado y hoy no la pasaría
                if (respuesta == null || respuesta.ValidacionSuperada)
                {
                    return separacion;
                }
                return separacion + "<tr style=\"color: red;\">" + Environment.NewLine
                    + $"<td colspan='{colspan}'>Aviso: estas líneas pasaron la validación al añadirse, pero ahora no la pasarían:<br/>• {MotivoValidacionNoSuperada(respuesta).Replace(Environment.NewLine, "<br/>• ")}</td>"
                    + Environment.NewLine + "</tr>" + Environment.NewLine;
            }

            StringBuilder s = new StringBuilder(separacion);
            _ = s.AppendLine("<tr style=\"color: red;\">");

            if (respuesta != null)
            {
                if (!respuesta.ValidacionSuperada)
                {
                    // La validación actual NO pasa - mostrar el motivo del error
                    string motivo = MotivoValidacionNoSuperada(respuesta);
                    _ = s.AppendLine($"<td colspan='{colspan}'>Nota: pedido creado sin pasar validación (actualmente NO pasaría la validación)<br/><strong>Motivo:</strong><br/>• {motivo.Replace(Environment.NewLine, "<br/>• ")}</td>");
                }
                else
                {
                    // La validación actual SÍ pasa - informar que ahora pasaría
                    string motivo = !string.IsNullOrEmpty(respuesta.Motivo) ?
                        respuesta.Motivo :
                        "El pedido ahora pasaría las validaciones correctamente";
                    _ = s.AppendLine($"<td colspan='{colspan}'>Nota: pedido creado sin pasar validación (actualmente pasaría la validación)<br/><strong>Info:</strong> {motivo.Replace(Environment.NewLine, "<br/>")}</td>");
                }
            }
            else
            {
                _ = s.AppendLine($"<td colspan='{colspan}'>Nota: pedido creado sin pasar validación (respuestaValidacion es null)</td>");
            }

            _ = s.AppendLine("</tr>");
            if (!string.IsNullOrWhiteSpace(autorizadoPor))
            {
                // Carlos 26/11/26: el pedido lo pidió uno y lo autorizó otro: que el correo diga quién.
                _ = s.Replace("</td>", $"<br/><strong>Autorizado por:</strong> {System.Net.WebUtility.HtmlEncode(autorizadoPor.Trim())}</td>", separacion.Length, s.Length - separacion.Length);
            }
            return s.ToString();
        }

        private static string MotivoValidacionNoSuperada(RespuestaValidacion respuesta)
            => !string.IsNullOrEmpty(respuesta.Motivo) ?
                respuesta.Motivo :
                (respuesta.Motivos != null && respuesta.Motivos.Any() ?
                    string.Join("<br/>• ", respuesta.Motivos.Select(m => m)) :
                    "Error de validación no especificado");

        public void Rellenar(int numeroPedido)
        {
            // cargar el pedido completo a partir del número
        }
    }
}