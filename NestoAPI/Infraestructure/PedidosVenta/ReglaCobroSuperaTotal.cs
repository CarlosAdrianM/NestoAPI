using NestoAPI.Infraestructure.Exceptions;
using NestoAPI.Infraestructure.Pagos;
using NestoAPI.Infraestructure.Verifactu;
using NestoAPI.Models;
using NestoAPI.Models.Pagos;
using NestoAPI.Models.PedidosVenta;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.PedidosVenta
{
    /// <summary>Lo que ha decidido <see cref="ReglaCobroSuperaTotal.Evaluar"/>: cuánto había cobrado y cuánto sobra antes y después del PUT.</summary>
    public class ResultadoCobroSuperaTotal
    {
        /// <summary>Prepagos sin facturar + enlaces cobrados que no son ya un prepago.</summary>
        public decimal Cobrado { get; set; }
        public decimal TotalAnterior { get; set; }
        public decimal TotalNuevo { get; set; }
        /// <summary>Lo que ya sobraba antes de este cambio (0 si nada).</summary>
        public decimal SobraAntes { get; set; }
        /// <summary>Lo que sobra con el cambio (cobrado − total nuevo, 0 si nada).</summary>
        public decimal Sobra { get; set; }
        /// <summary>Este cambio hace que sobre (o que sobre más que antes): hay que preguntar o, confirmado, avisar.</summary>
        public bool Empeora { get; set; }
    }

    /// <summary>La campana a Administración de un pedido guardado con cobro de más (viaja a Hangfire: solo datos).</summary>
    public class AvisoCobroSuperaTotalDTO
    {
        public string Empresa { get; set; }
        public int Pedido { get; set; }
        public string Cliente { get; set; }
        public string Contacto { get; set; }
        public string NombreCliente { get; set; }
        public decimal Cobrado { get; set; }
        public decimal TotalNuevo { get; set; }
        public decimal Sobra { get; set; }
        public string Usuario { get; set; }
    }

    /// <summary>
    /// Carlos 21/12/26 (confirmado el 22/12/26; pedido 933660: se quitaron líneas después de cobrarlo y el cliente se quedó con 8,47 €
    /// pagados de más sin que nadie se enterara): al MODIFICAR un pedido (PUT), si el cambio baja el total de forma que lo ya cobrado
    /// (<see cref="Cobrado"/>) pasa a superarlo, o a superarlo en más que antes, se pregunta: 409 COBRO_SUPERA_TOTAL confirmable, sin guardar
    /// nada. Con <see cref="PedidoVentaDTO.ConfirmarCobroSuperaTotal"/> se guarda, con campana a Administración y rastro en Modificaciones.
    /// <para>Solo si el cliente sabe preguntar (<see cref="PedidoVentaDTO.AvisaCobroSuperaTotal"/> = true, el Nesto nuevo): NestoApp,
    /// TiendasNuevaVision, Nesto viejo y las llamadas internas (unir pedidos) guardan como siempre. El Edén, nunca. Si ya sobraba y el cambio
    /// no lo empeora, no se pregunta. El total es el de las líneas sin facturar (pendiente, en curso y albarán): lo facturado ya no lleva
    /// prepago sin facturar. PURA.</para>
    /// </summary>
    public static class ReglaCobroSuperaTotal
    {
        public const string ERROR_CODE = "COBRO_SUPERA_TOTAL";
        public const string TIPO_AVISO = "CobroSuperaTotal";
        public const string TABLA_RASTRO = "CobroSuperaTotal";
        /// <summary>Menos de un céntimo no es sobrar (redondeos).</summary>
        internal const decimal MARGEN = 0.005m;
        private static readonly CultureInfo es = new CultureInfo("es-ES");

        /// <summary>El total que cuenta: líneas pendientes, en curso o en albarán (sin presupuestos, notas procesadas ni facturadas).</summary>
        public static decimal TotalSinFacturar(IEnumerable<LinPedidoVta> lineas) => Redondear((lineas ?? Enumerable.Empty<LinPedidoVta>())
            .Where(l => l != null && l.Estado >= Constantes.EstadosLineaVenta.PENDIENTE && l.Estado < Constantes.EstadosLineaVenta.FACTURA)
            .Sum(l => l.Total));

        /// <summary>¿Hay que mirarlo? Solo si el cliente sabe preguntar, no es El Edén y el total baja.</summary>
        public static bool HayQueMirar(PedidoVentaDTO pedido, decimal totalAnterior, decimal totalNuevo) =>
            pedido != null && pedido.AvisaCobroSuperaTotal == true && !ReglaProductosRepetidos.EsElEden(pedido.cliente)
            && totalNuevo < totalAnterior - MARGEN;

        /// <summary>Lo cobrado del pedido: prepagos sin facturar + enlaces cobrados que aún no son un prepago (nunca negativo).</summary>
        public static decimal Cobrado(IEnumerable<decimal> prepagosSinFacturar, decimal enlacesCobradosSinPrepago)
        {
            decimal cobrado = Redondear((prepagosSinFacturar ?? Enumerable.Empty<decimal>()).Sum() + Math.Max(0, enlacesCobradosSinPrepago));
            return cobrado < 0 ? 0 : cobrado;
        }

        public static ResultadoCobroSuperaTotal Evaluar(decimal cobrado, decimal totalAnterior, decimal totalNuevo)
        {
            decimal sobraAntes = Sobra(cobrado, totalAnterior);
            decimal sobra = Sobra(cobrado, totalNuevo);
            return new ResultadoCobroSuperaTotal
            {
                Cobrado = Redondear(cobrado),
                TotalAnterior = Redondear(totalAnterior),
                TotalNuevo = Redondear(totalNuevo),
                SobraAntes = sobraAntes,
                Sobra = sobra,
                Empeora = sobra > sobraAntes + MARGEN
            };
        }

        internal static decimal Sobra(decimal cobrado, decimal total)
        {
            decimal sobra = Redondear(cobrado - total);
            return sobra > MARGEN ? sobra : 0;
        }

        private static decimal Redondear(decimal importe) => Math.Round(importe, 2, MidpointRounding.AwayFromZero);

        private static string Euros(decimal importe) => importe.ToString("N2", es) + " €";

        /// <summary>«Con este cambio sobran 8,47 € de lo que el cliente ya ha pagado. ¿Quiere guardar igualmente? Se avisará a Administración.»</summary>
        public static string Mensaje(ResultadoCobroSuperaTotal r) =>
            $"Con este cambio sobran {Euros(r.Sobra)} de lo que el cliente ya ha pagado. ¿Quiere guardar igualmente? Se avisará a Administración.";

        /// <summary>
        /// El 409 (nada guardado): error.details = { cobrado, totalAnterior, totalNuevo, sobra, sobraAntes, puedeConfirmar = true }. Sí → repetir
        /// el PUT con ConfirmarCobroSuperaTotal = true.
        /// </summary>
        public static NestoBusinessException Error(string empresa, int pedido, string cliente, ResultadoCobroSuperaTotal r)
        {
            var contexto = new ErrorContext { ErrorCode = ERROR_CODE, Empresa = empresa?.Trim(), Pedido = pedido, Cliente = cliente?.Trim() }
                .WithData("cobrado", r.Cobrado)
                .WithData("totalAnterior", r.TotalAnterior)
                .WithData("totalNuevo", r.TotalNuevo)
                .WithData("sobra", r.Sobra)
                .WithData("sobraAntes", r.SobraAntes)
                .WithData("puedeConfirmar", true);
            return new NestoBusinessException(Mensaje(r), contexto) { StatusCode = HttpStatusCode.Conflict };
        }

        /// <summary>El aviso de la respuesta del PUT y del correo de la modificación, ya guardado con la confirmación.</summary>
        public static string TextoGuardado(int pedido, ResultadoCobroSuperaTotal r) =>
            $"El pedido {pedido} se queda en {Euros(r.TotalNuevo)} y el cliente ya ha pagado {Euros(r.Cobrado)}: sobran {Euros(r.Sobra)}. " +
            "Se ha avisado a Administración.";

        public static AvisoCobroSuperaTotalDTO Aviso(string empresa, int pedido, string cliente, string contacto, string nombreCliente,
            ResultadoCobroSuperaTotal r, string usuario) => new AvisoCobroSuperaTotalDTO
            {
                Empresa = empresa?.Trim(),
                Pedido = pedido,
                Cliente = cliente?.Trim(),
                Contacto = contacto?.Trim(),
                NombreCliente = nombreCliente?.Trim(),
                Cobrado = r.Cobrado,
                TotalNuevo = r.TotalNuevo,
                Sobra = r.Sobra,
                Usuario = usuario?.Trim()
            };

        /// <summary>La campana a Administración: pedido, cliente y cuánto sobra.</summary>
        public static NotificacionPushDTO Notificacion(AvisoCobroSuperaTotalDTO a)
        {
            string cliente = a.Cliente + (string.IsNullOrWhiteSpace(a.Contacto) || a.Contacto == "0" ? string.Empty : "/" + a.Contacto)
                + (string.IsNullOrWhiteSpace(a.NombreCliente) ? string.Empty : " (" + a.NombreCliente + ")");
            string quien = string.IsNullOrWhiteSpace(a.Usuario) ? string.Empty : $" {UsuarioSinDominio(a.Usuario)} lo ha guardado sabiéndolo.";
            return new NotificacionPushDTO
            {
                Titulo = $"Cobro de más en el pedido {a.Pedido.ToString(CultureInfo.InvariantCulture)}",
                Cuerpo = $"El pedido {a.Pedido.ToString(CultureInfo.InvariantCulture)} del cliente {cliente} se queda en {Euros(a.TotalNuevo)} y ya ha " +
                    $"pagado {Euros(a.Cobrado)}: sobran {Euros(a.Sobra)}. Devuélvalos o déjelos a cuenta.{quien}",
                Tipo = TIPO_AVISO,
                Datos = new Dictionary<string, string>
                {
                    { "empresa", a.Empresa ?? string.Empty },
                    { "pedido", a.Pedido.ToString(CultureInfo.InvariantCulture) },
                    { "cliente", a.Cliente ?? string.Empty },
                    { "sobra", a.Sobra.ToString(CultureInfo.InvariantCulture) }
                }
            };
        }

        /// <summary>El rastro en Modificaciones, en el mismo SaveChanges del PUT.</summary>
        public static Modificacion Rastro(string empresa, int pedido, string cliente, ResultadoCobroSuperaTotal r, string usuario) => new Modificacion
        {
            Tabla = TABLA_RASTRO,
            Anterior = $"{empresa?.Trim()}/{pedido.ToString(CultureInfo.InvariantCulture)} cliente {cliente?.Trim()}: total {r.TotalAnterior.ToString("0.00", CultureInfo.InvariantCulture)}, " +
                $"cobrado {r.Cobrado.ToString("0.00", CultureInfo.InvariantCulture)}, sobraba {r.SobraAntes.ToString("0.00", CultureInfo.InvariantCulture)}",
            Nuevo = $"Guardado con confirmación: total {r.TotalNuevo.ToString("0.00", CultureInfo.InvariantCulture)}, sobran {r.Sobra.ToString("0.00", CultureInfo.InvariantCulture)}; " +
                "aviso a Administración",
            Usuario = usuario,
            Fecha = DateTime.Now
        };

        private static string UsuarioSinDominio(string usuario)
        {
            int barra = usuario.LastIndexOf('\\');
            return barra >= 0 ? usuario.Substring(barra + 1) : usuario;
        }
    }

    /// <summary>Lo cobrado con enlaces de pago de un pedido que aún no es un prepago (sustituible en los tests).</summary>
    public interface ILectorCobroPedido
    {
        decimal EnlacesCobradosSinPrepago(string empresa, int pedido);
    }

    /// <summary>
    /// Los enlaces «Autorizado» del pedido (LA lectura de siempre, <see cref="LectorEnlacesPagoPedido.Leer"/>) menos los que ya son un prepago
    /// (#849: concepto «Enlace pago pedido N {orden}» en cualquier pedido de la empresa, como la invariante «pedido-vacio-con-cobro»), para
    /// no contarlos dos veces. Solo se llama si el total baja y el cliente sabe preguntar.
    /// </summary>
    public class LectorCobroPedidoSql : ILectorCobroPedido
    {
        private readonly NVEntities db;

        public LectorCobroPedidoSql(NVEntities db)
        {
            this.db = db ?? throw new ArgumentNullException(nameof(db));
        }

        public decimal EnlacesCobradosSinPrepago(string empresa, int pedido)
        {
            string emp = empresa?.Trim();
            List<EnlacePagoPedido> autorizados = LectorEnlacesPagoPedido.Leer(db, emp, pedido).Where(EnlacesPagoPedido.EstaAutorizado).ToList();
            if (autorizados.Count == 0)
            {
                return 0;
            }
            List<int> ids = autorizados.Select(e => e.Id).ToList();
            Dictionary<int, string> ordenes = db.PagosTPV.AsNoTracking().Where(p => ids.Contains(p.Id))
                .Select(p => new { p.Id, p.NumeroOrden }).ToList()
                .ToDictionary(p => p.Id, p => p.NumeroOrden?.Trim());
            var sinPrepago = new List<EnlacePagoPedido>();
            foreach (EnlacePagoPedido enlace in autorizados)
            {
                string orden = ordenes.TryGetValue(enlace.Id, out string o) ? o : null;
                bool yaEsPrepago = !string.IsNullOrEmpty(orden)
                    && db.Prepagos.AsNoTracking().Any(p => p.Empresa == emp && p.ConceptoAdicional.Contains(orden));
                if (!yaEsPrepago)
                {
                    sinPrepago.Add(enlace);
                }
            }
            return EnlacesPagoPedido.ImporteAutorizado(sinPrepago);
        }
    }

    /// <summary>
    /// El cobro que supera el total al modificar un pedido (<see cref="ReglaCobroSuperaTotal"/>): decide, lanza el 409 y, guardado con la
    /// confirmación, programa la campana a Administración por Hangfire. El controller solo le pasa los totales y los prepagos.
    /// </summary>
    public class ServicioCobroSuperaTotal
    {
        private readonly ILectorCobroPedido lector;
        private readonly Action<Exception> registrar;

        public ServicioCobroSuperaTotal(ILectorCobroPedido lector, Action<Exception> registrar = null)
        {
            this.lector = lector ?? throw new ArgumentNullException(nameof(lector));
            this.registrar = registrar ?? (e => ElmahHelper.Log(e));
        }

        /// <summary>
        /// Null si no hay nada que decir (el cliente no sabe preguntar, El Edén, el total no baja o no hace que sobre más). Si hay que
        /// preguntar y no está confirmado, lanza el 409. Confirmado, devuelve el resultado para el rastro y la campana. Si los enlaces no
        /// se pueden leer, cuentan solo los prepagos (a ELMAH).
        /// </summary>
        public ResultadoCobroSuperaTotal Comprobar(PedidoVentaDTO pedido, decimal totalAnterior, decimal totalNuevo, IEnumerable<decimal> prepagosSinFacturar)
        {
            if (!ReglaCobroSuperaTotal.HayQueMirar(pedido, totalAnterior, totalNuevo))
            {
                return null;
            }
            List<decimal> prepagos = (prepagosSinFacturar ?? Enumerable.Empty<decimal>()).ToList();
            decimal enlaces = 0;
            try
            {
                enlaces = lector.EnlacesCobradosSinPrepago(pedido.empresa, pedido.numero);
            }
            catch (Exception ex)
            {
                registrar(new Exception($"[Cobro supera el total] Pedido {pedido.numero}: no se pudieron leer los enlaces de pago; cuentan solo los prepagos. {ex.Message}", ex));
            }
            ResultadoCobroSuperaTotal resultado = ReglaCobroSuperaTotal.Evaluar(ReglaCobroSuperaTotal.Cobrado(prepagos, enlaces), totalAnterior, totalNuevo);
            if (!resultado.Empeora)
            {
                return null;
            }
            if (pedido.ConfirmarCobroSuperaTotal != true)
            {
                throw ReglaCobroSuperaTotal.Error(pedido.empresa, pedido.numero, pedido.cliente, resultado);
            }
            return resultado;
        }

        /// <summary>Encola la campana (ya guardado el pedido). Nunca lanza.</summary>
        public static void ProgramarAviso(AvisoCobroSuperaTotalDTO aviso, Action<AvisoCobroSuperaTotalDTO> encolador = null)
        {
            try
            {
                (encolador ?? (a => Hangfire.BackgroundJob.Enqueue(() => AvisarAdministracion(a))))(aviso);
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"[Cobro supera el total] Pedido {aviso?.Pedido}: no se ha podido programar el aviso a Administración. {ex.Message}", ex));
            }
        }

        private const string DOMINIO = "NUEVAVISION\\";

        /// <summary>Hangfire: la campana a cada persona de Administración. Sin reintentos (avisaría dos veces).</summary>
        [Hangfire.AutomaticRetry(Attempts = 0)]
        public static async Task AvisarAdministracion(AvisoCobroSuperaTotalDTO aviso)
        {
            await AvisarAdministracion(aviso, () => MiembrosGrupoDominio.Leer(Constantes.GruposSeguridad.ADMINISTRACION),
                (u, n) => new Notificaciones.ServicioNotificacionesPush().GuardarEnBuzonDeUsuario(u, Constantes.Aplicaciones.NESTO, n)).ConfigureAwait(false);
        }

        internal static async Task<int> AvisarAdministracion(AvisoCobroSuperaTotalDTO aviso, Func<List<string>> administracion,
            Func<string, NotificacionPushDTO, Task> campana)
        {
            if (aviso == null)
            {
                return 0;
            }
            NotificacionPushDTO notificacion = ReglaCobroSuperaTotal.Notificacion(aviso);
            int avisados = 0;
            List<string> usuarios = (administracion() ?? new List<string>())
                .Select(u => u?.Trim()).Where(u => !string.IsNullOrWhiteSpace(u))
                .Select(u => u.Contains("\\") ? u : DOMINIO + u)
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            foreach (string usuario in usuarios)
            {
                try
                {
                    await campana(usuario, notificacion).ConfigureAwait(false);
                    avisados++;
                }
                catch (Exception ex)
                {
                    ElmahHelper.Log(new Exception($"[Cobro supera el total] Pedido {aviso.Pedido}: no se ha podido avisar a {usuario}. {ex.Message}", ex));
                }
            }
            if (avisados == 0)
            {
                ElmahHelper.Log(new Exception($"[Cobro supera el total] Pedido {aviso.Pedido}: nadie de Administración ha recibido la campana " +
                    $"(sobran {aviso.Sobra:0.00} €)."));
            }
            return avisados;
        }
    }
}
