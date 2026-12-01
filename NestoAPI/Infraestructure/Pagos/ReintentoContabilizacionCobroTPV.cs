using NestoAPI.Infraestructure.Contabilidad;
using NestoAPI.Models;
using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.Data.Entity;
using System.Linq;
using System.Net;
using System.Net.Mail;
using System.Text;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.Pagos
{
    /// <summary>Carlos 01/12/26: un apunte de pago del extracto del cliente (lo que mira el reintento).</summary>
    public class ApunteCobroTPV
    {
        public int NumeroOrden { get; set; }
        public DateTime Fecha { get; set; }
        public string TipoApunte { get; set; }
        public decimal Importe { get; set; }
        public string Concepto { get; set; }
        public string Documento { get; set; }
        public string Usuario { get; set; }
    }

    /// <summary>Carlos 01/12/26: un prepago de un pedido del cliente.</summary>
    public class PrepagoCobroTPV
    {
        public int Pedido { get; set; }
        public decimal Importe { get; set; }
        public string Concepto { get; set; }
        public DateTime FechaModificacion { get; set; }
        public string Usuario { get; set; }
    }

    /// <summary>Carlos 01/12/26: lo leído para decidir si un cobro ya está resuelto.</summary>
    public class DatosEstadoCobroTPV
    {
        public IList<ApunteCobroTPV> Apuntes { get; set; } = new List<ApunteCobroTPV>();
        public IList<PrepagoCobroTPV> Prepagos { get; set; } = new List<PrepagoCobroTPV>();
        /// <summary>Lo que queda pendiente de cada efecto que pagaba el enlace (Nº de orden → ImportePdte).</summary>
        public IDictionary<int, decimal> PendienteEfectos { get; set; } = new Dictionary<int, decimal>();
    }

    public class ResolucionCobroTPV
    {
        /// <summary>true = NO hay que contabilizar.</summary>
        public bool Resuelto { get; set; }
        /// <summary>true = lo contabilizó la API (la notificación o un reintento anterior); false = alguien a mano (o dudoso).</summary>
        public bool PorLaApi { get; set; }
        public string Motivo { get; set; }

        internal static ResolucionCobroTPV Pendiente() => new ResolucionCobroTPV();
        internal static ResolucionCobroTPV Hecho(bool porLaApi, string motivo) => new ResolucionCobroTPV { Resuelto = true, PorLaApi = porLaApi, Motivo = motivo };
    }

    /// <summary>
    /// Carlos 01/12/26 (PagoTPV F32B71C40222, cliente 40222, 197,31 €, 30/11/26): la notificación de Redsys de un cobro autorizado no
    /// lo pudo contabilizar (interbloqueo 1205 tras los 3 reintentos de ContabilidadService) y quedó cobrado en el banco y sin apuntar;
    /// alguien lo arregló poniendo a mano un prepago en el pedido. Las reglas (puras) del reintento: cuándo y, sobre todo, cuándo NO
    /// (idempotencia: un cobro nunca se apunta dos veces).
    /// </summary>
    public static class ReglaReintentoCobroTPV
    {
        public const int MAX_REINTENTOS = 3;
        private static readonly int[] MINUTOS = { 5, 15, 60 };

        /// <summary>La espera antes del reintento n (1, 2, 3): 5, 15 y 60 minutos. Null si ya no toca.</summary>
        public static TimeSpan? Espera(int intento)
            => intento >= 1 && intento <= MINUTOS.Length ? TimeSpan.FromMinutes(MINUTOS[intento - 1]) : (TimeSpan?)null;

        /// <summary>Solo los caminos que apuntan dinero: el prepago del pedido de la app y el cobro contra el extracto.</summary>
        internal static bool HayQueReintentar(ServicioPagos.DestinoCobro destino)
            => destino == ServicioPagos.DestinoCobro.PrepagoPedido || destino == ServicioPagos.DestinoCobro.ContabilizarCobro;

        /// <summary>El concepto con el que ContabilizarCobro apunta el cobro en el extracto («Pago TPV …», 50 caracteres).</summary>
        public static string ConceptoContabilizacion(string descripcion)
        {
            string concepto = $"Pago TPV {descripcion}";
            return concepto.Length > 50 ? concepto.Substring(0, 50) : concepto;
        }

        /// <summary>
        /// ¿Ya está resuelto el cobro? Por orden: (1) el prepago que pone la API (mismo concepto, con el número de orden) o (2) el
        /// apunte que deja ContabilizarCobro (mismo concepto desde el día del cobro y por el importe): lo hizo la API; (3) un apunte de
        /// pago por el mismo importe desde el día del cobro con el número de orden o el documento del cobro, o (4) un prepago a mano en
        /// un pedido del cliente por el mismo importe puesto después del cobro: lo hizo alguien a mano; (5) los efectos que pagaba el
        /// enlace ya no tienen nada pendiente: dudoso, no se apunta y se avisa. Si no, pendiente.
        /// </summary>
        public static ResolucionCobroTPV Resolver(PagoTPV pago, bool esPrepagoPedido, string conceptoPrepago, DatosEstadoCobroTPV datos)
        {
            if (pago == null)
            {
                return ResolucionCobroTPV.Hecho(false, "El cobro ya no existe.");
            }
            datos = datos ?? new DatosEstadoCobroTPV();
            decimal importe = Math.Round(pago.Importe, 2, MidpointRounding.AwayFromZero);
            DateTime fechaCobro = (pago.FechaActualizacion ?? pago.FechaCreacion);
            DateTime diaCobro = fechaCobro.Date;
            string orden = pago.NumeroOrden?.Trim();
            string documentoCobro = pago.Documento?.Trim();
            string ultimosOrden = orden != null && orden.Length > 10 ? orden.Substring(orden.Length - 10) : orden;

            if (esPrepagoPedido && !string.IsNullOrWhiteSpace(conceptoPrepago)
                && datos.Prepagos.Any(p => string.Equals(p.Concepto?.Trim(), conceptoPrepago.Trim(), StringComparison.OrdinalIgnoreCase)))
            {
                return ResolucionCobroTPV.Hecho(true, $"El pedido ya tiene el prepago de este cobro («{conceptoPrepago.Trim()}»).");
            }

            // NestoAPI#849 (corte 2, 01/12/26): el cobro de un enlace puede haber ido al prepago de su pedido; ese prepago lleva la orden
            // de Redsys en el concepto («Enlace pago pedido 932185 F32B71C40222») y el importe del cobro.
            PrepagoCobroTPV prepagoDelCobro = string.IsNullOrWhiteSpace(orden) ? null : datos.Prepagos
                .FirstOrDefault(p => p != null && Math.Round(p.Importe, 2) == importe && Contiene(p.Concepto, orden));
            if (prepagoDelCobro != null)
            {
                return ResolucionCobroTPV.Hecho(true, $"El pedido {prepagoDelCobro.Pedido} ya tiene el prepago de este cobro («{prepagoDelCobro.Concepto?.Trim()}»).");
            }

            List<ApunteCobroTPV> pagosDesdeElCobro = datos.Apuntes
                .Where(a => a != null && a.Fecha.Date >= diaCobro && a.TipoApunte?.Trim() == Constantes.ExtractosCliente.TiposApunte.PAGO)
                .ToList();

            if (!esPrepagoPedido)
            {
                string concepto = ConceptoContabilizacion(pago.Descripcion).Trim();
                List<ApunteCobroTPV> conConcepto = pagosDesdeElCobro
                    .Where(a => string.Equals(a.Concepto?.Trim(), concepto, StringComparison.OrdinalIgnoreCase)).ToList();
                if (conConcepto.Any() && Math.Round(conConcepto.Sum(a => Math.Abs(a.Importe)), 2) >= importe)
                {
                    return ResolucionCobroTPV.Hecho(true, $"El cobro ya está apuntado en el extracto del cliente («{concepto}», apunte {conConcepto.First().NumeroOrden} del {conConcepto.First().Fecha:dd/MM/yyyy}).");
                }
            }

            ApunteCobroTPV aMano = pagosDesdeElCobro.FirstOrDefault(a =>
                Math.Round(Math.Abs(a.Importe), 2) == importe
                && (Contiene(a.Concepto, orden) || Contiene(a.Concepto, ultimosOrden)
                    || Igual(a.Documento, ultimosOrden) || (!string.IsNullOrWhiteSpace(documentoCobro) && (Igual(a.Documento, documentoCobro) || Contiene(a.Concepto, documentoCobro)))));
            if (aMano != null)
            {
                return ResolucionCobroTPV.Hecho(false, $"Ya hay un apunte de pago de {importe:N2} € en el extracto del cliente con el documento o la orden del cobro (apunte {aMano.NumeroOrden} del {aMano.Fecha:dd/MM/yyyy}, «{aMano.Concepto?.Trim()}», {aMano.Usuario?.Trim()}).");
            }

            PrepagoCobroTPV prepagoAMano = datos.Prepagos
                .Where(p => p != null && Math.Round(p.Importe, 2) == importe && p.FechaModificacion >= fechaCobro)
                .OrderBy(p => p.FechaModificacion)
                .FirstOrDefault();
            if (prepagoAMano != null)
            {
                return ResolucionCobroTPV.Hecho(false, $"Alguien ha puesto un prepago de {importe:N2} € en el pedido {prepagoAMano.Pedido} del cliente después del cobro («{prepagoAMano.Concepto?.Trim()}», {prepagoAMano.Usuario?.Trim()}, {prepagoAMano.FechaModificacion:dd/MM/yyyy HH:mm}).");
            }

            if (!esPrepagoPedido && datos.PendienteEfectos.Any() && datos.PendienteEfectos.Values.All(p => p == 0))
            {
                return ResolucionCobroTPV.Hecho(false, $"Los efectos que pagaba el cobro ({string.Join(", ", datos.PendienteEfectos.Keys.OrderBy(k => k))}) ya no tienen nada pendiente: alguien los ha liquidado. No se apunta para no duplicarlo; revise si el cobro con tarjeta quedó apuntado.");
            }

            return ResolucionCobroTPV.Pendiente();
        }

        private static bool Contiene(string texto, string buscado)
            => !string.IsNullOrWhiteSpace(texto) && !string.IsNullOrWhiteSpace(buscado) && texto.IndexOf(buscado.Trim(), StringComparison.OrdinalIgnoreCase) >= 0;

        private static bool Igual(string a, string b)
            => !string.IsNullOrWhiteSpace(a) && !string.IsNullOrWhiteSpace(b) && string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase);
    }

    public interface ILectorEstadoCobroTPV
    {
        /// <summary>El pago con sus efectos (o null).</summary>
        Task<PagoTPV> LeerPago(int id);

        /// <summary>Apuntes de pago del cliente desde el día del cobro, prepagos de sus pedidos desde ese día y el pendiente de los efectos.</summary>
        Task<DatosEstadoCobroTPV> LeerEstado(PagoTPV pago);
    }

    public class LectorEstadoCobroTPVEf : ILectorEstadoCobroTPV
    {
        private readonly Func<NVEntities> crearContexto;

        /// <param name="crearContexto">Null: <c>new NVEntities()</c>. La medición de consultas (01/12/26) le pone 120 s de espera.</param>
        public LectorEstadoCobroTPVEf(Func<NVEntities> crearContexto = null)
        {
            this.crearContexto = crearContexto ?? (() => new NVEntities());
        }

        public async Task<PagoTPV> LeerPago(int id)
        {
            using (var db = crearContexto())
            {
                db.Configuration.LazyLoadingEnabled = false;
                db.Configuration.ProxyCreationEnabled = false;
                return await db.PagosTPV.AsNoTracking().Include(p => p.PagosTPV_Efectos).FirstOrDefaultAsync(p => p.Id == id).ConfigureAwait(false);
            }
        }

        public async Task<DatosEstadoCobroTPV> LeerEstado(PagoTPV pago)
        {
            var datos = new DatosEstadoCobroTPV();
            string empresa = pago.Empresa?.Trim() ?? Constantes.Empresas.EMPRESA_POR_DEFECTO;
            string cliente = pago.Cliente?.Trim();
            DateTime dia = (pago.FechaActualizacion ?? pago.FechaCreacion).Date;
            string pago3 = Constantes.ExtractosCliente.TiposApunte.PAGO;
            using (var db = crearContexto())
            {
                db.Configuration.LazyLoadingEnabled = false;
                db.Configuration.ProxyCreationEnabled = false;
                if (!string.IsNullOrWhiteSpace(cliente))
                {
                    datos.Apuntes = await db.ExtractosCliente
                        .Where(e => e.Empresa == empresa && e.Número == cliente && e.Fecha >= dia && e.TipoApunte == pago3)
                        .Select(e => new ApunteCobroTPV { NumeroOrden = e.Nº_Orden, Fecha = e.Fecha, TipoApunte = e.TipoApunte, Importe = e.Importe, Concepto = e.Concepto, Documento = e.Nº_Documento, Usuario = e.Usuario })
                        .ToListAsync().ConfigureAwait(false);
                    datos.Prepagos = await db.Prepagos
                        .Where(p => p.Empresa == empresa && p.FechaModificacion >= dia && p.CabPedidoVta.Nº_Cliente == cliente)
                        .Select(p => new PrepagoCobroTPV { Pedido = p.Pedido, Importe = p.Importe, Concepto = p.ConceptoAdicional, FechaModificacion = p.FechaModificacion, Usuario = p.Usuario })
                        .ToListAsync().ConfigureAwait(false);
                }
                // El prepago de un pedido de la app (por si el pedido no fuera del cliente del cobro).
                if (int.TryParse(pago.Documento?.Trim(), out int pedido) && pedido > 0 && ServicioPagos.EsPagoDePedido(pago))
                {
                    List<PrepagoCobroTPV> delPedido = await db.Prepagos
                        .Where(p => p.Empresa == empresa && p.Pedido == pedido)
                        .Select(p => new PrepagoCobroTPV { Pedido = p.Pedido, Importe = p.Importe, Concepto = p.ConceptoAdicional, FechaModificacion = p.FechaModificacion, Usuario = p.Usuario })
                        .ToListAsync().ConfigureAwait(false);
                    foreach (PrepagoCobroTPV p in delPedido.Where(p => !datos.Prepagos.Any(x => x.Pedido == p.Pedido && x.Concepto == p.Concepto && x.Importe == p.Importe)))
                    {
                        datos.Prepagos.Add(p);
                    }
                }
                List<int> efectos = (pago.PagosTPV_Efectos ?? new List<PagoTPV_Efecto>()).Select(e => e.ExtractoClienteId).ToList();
                if (pago.ExtractoClienteId.HasValue)
                {
                    efectos.Add(pago.ExtractoClienteId.Value);
                }
                efectos = efectos.Distinct().ToList();
                if (efectos.Any())
                {
                    datos.PendienteEfectos = (await db.ExtractosCliente
                        .Where(e => efectos.Contains(e.Nº_Orden))
                        .Select(e => new { e.Nº_Orden, e.ImportePdte })
                        .ToListAsync().ConfigureAwait(false))
                        .GroupBy(e => e.Nº_Orden)
                        .ToDictionary(g => g.Key, g => g.Sum(e => e.ImportePdte));
                }
            }
            return datos;
        }
    }

    /// <summary>Qué ha hecho un reintento.</summary>
    public enum ResultadoReintentoCobroTPV
    {
        NoAplica,
        YaResuelto,
        Contabilizado,
        Reprogramado,
        Rendido
    }

    /// <summary>
    /// Carlos 01/12/26: el reintento (Hangfire) de contabilizar un cobro de Redsys cuya notificación falló: a los 5, 15 y 60 minutos;
    /// antes de cada uno comprueba que no esté ya resuelto (<see cref="ReglaReintentoCobroTPV.Resolver"/>) y, si lo está, no apunta,
    /// deja rastro (Modificaciones, Tabla «PagosTPV») y avisa a Administración. Solo reintenta el camino que falló, el mismo que la
    /// notificación (<see cref="ServicioPagos.AplicarCobroSegunDestino"/>). Tras el último, se rinde con un correo claro. Nunca lanza.
    /// </summary>
    public class ReintentoContabilizacionCobroTPV
    {
        internal const string TABLA_RASTRO = "PagosTPV";
        internal const string PROCESO = "Reintento de contabilizar un cobro de Redsys";

        private readonly ILectorEstadoCobroTPV lector;
        private readonly Func<PagoTPV, Task> aplicar;
        private readonly Action<int, int> encolar;
        private readonly IServicioCorreoElectronico correo;
        private readonly Action<string, string> rastro;

        internal ReintentoContabilizacionCobroTPV(ILectorEstadoCobroTPV lector, Func<PagoTPV, Task> aplicar, Action<int, int> encolar,
            IServicioCorreoElectronico correo, Action<string, string> rastro)
        {
            this.lector = lector ?? throw new ArgumentNullException(nameof(lector));
            this.aplicar = aplicar ?? throw new ArgumentNullException(nameof(aplicar));
            this.encolar = encolar ?? Encolar;
            this.correo = correo ?? new ServicioCorreoElectronico();
            this.rastro = rastro ?? ((_, __) => { });
        }

        /// <summary>Programa el reintento n (1..3) con su espera. Lo diferido, siempre por Hangfire.</summary>
        public static void Encolar(int pagoId, int intento)
        {
            TimeSpan? espera = ReglaReintentoCobroTPV.Espera(intento);
            if (espera.HasValue)
            {
                _ = Hangfire.BackgroundJob.Schedule(() => Reintentar(pagoId, intento), espera.Value);
            }
        }

        /// <summary>Punto de entrada de Hangfire. Sin reintentos de Hangfire: los lleva este job (y así nunca se apunta dos veces).</summary>
        [Hangfire.AutomaticRetry(Attempts = 0)]
        public static async Task Reintentar(int pagoId, int intento)
        {
            try
            {
                _ = await CrearPorDefecto().EjecutarAsync(pagoId, intento).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"[Reintento cobro TPV] El reintento {intento} del pago {pagoId} ha fallado: {ex.Message}", ex));
            }
        }

        internal static ReintentoContabilizacionCobroTPV CrearPorDefecto()
        {
            var servicio = new ServicioPagos(new RedsysService(), new ContabilidadService(), new LectorParametrosUsuario());
            return new ReintentoContabilizacionCobroTPV(new LectorEstadoCobroTPVEf(),
                async pago =>
                {
                    using (var db = new NVEntities())
                    {
                        await servicio.AplicarCobroSegunDestino(pago, db).ConfigureAwait(false);
                    }
                },
                Encolar,
                new ServicioCorreoElectronico(),
                (anterior, nuevo) =>
                {
                    using (var db = new NVEntities())
                    {
                        _ = db.Modificaciones.Add(new Modificacion { Tabla = TABLA_RASTRO, Anterior = anterior, Nuevo = nuevo, Usuario = "NestoAPI" });
                        _ = db.SaveChanges();
                    }
                });
        }

        public async Task<ResultadoReintentoCobroTPV> EjecutarAsync(int pagoId, int intento)
        {
            PagoTPV pago = null;
            try
            {
                pago = await lector.LeerPago(pagoId).ConfigureAwait(false);
                if (pago == null || !string.Equals(pago.Estado?.Trim(), Constantes.EstadosPagoTPV.AUTORIZADO, StringComparison.OrdinalIgnoreCase))
                {
                    Rastro(pagoId, pago, intento, "No aplica", pago == null ? "El pago ya no existe." : $"El pago está en estado {pago.Estado?.Trim()}, no autorizado.");
                    return ResultadoReintentoCobroTPV.NoAplica;
                }
                ServicioPagos.DestinoCobro destino = ServicioPagos.DestinoDelCobro(pago);
                if (!ReglaReintentoCobroTPV.HayQueReintentar(destino))
                {
                    Rastro(pagoId, pago, intento, "No aplica", $"Destino {destino}: no hay nada que apuntar.");
                    return ResultadoReintentoCobroTPV.NoAplica;
                }
                bool esPrepago = destino == ServicioPagos.DestinoCobro.PrepagoPedido;
                string conceptoPrepago = esPrepago
                    ? ServicioPagos.ConstruirPrepago(pago, int.Parse(pago.Documento.Trim()), pago.Empresa?.Trim() ?? Constantes.Empresas.EMPRESA_POR_DEFECTO).ConceptoAdicional
                    : null;

                // Lo primero, que no esté ya resuelto: la idempotencia es lo que más importa.
                DatosEstadoCobroTPV estado = await lector.LeerEstado(pago).ConfigureAwait(false);
                ResolucionCobroTPV resolucion = ReglaReintentoCobroTPV.Resolver(pago, esPrepago, conceptoPrepago, estado);
                if (resolucion.Resuelto)
                {
                    Rastro(pagoId, pago, intento, "Ya resuelto, no se apunta", resolucion.Motivo);
                    Avisar(pago, $"Cobro con tarjeta {pago.NumeroOrden}: {(resolucion.PorLaApi ? "ya estaba apuntado" : "lo da por resuelto a mano")}",
                        $"El cobro no se pudo contabilizar al llegar la notificación de Redsys. Antes del reintento {intento} se ha comprobado que ya está resuelto, así que NO se ha apuntado (para no duplicarlo): {resolucion.Motivo}");
                    return ResultadoReintentoCobroTPV.YaResuelto;
                }

                try
                {
                    await aplicar(pago).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    string error = MensajeCompleto(ex);
                    ElmahHelper.Log(new Exception($"[Reintento cobro TPV] Reintento {intento} del cobro {pago.NumeroOrden} (pago {pagoId}): {error}", ex));
                    if (intento < ReglaReintentoCobroTPV.MAX_REINTENTOS)
                    {
                        Rastro(pagoId, pago, intento, "Ha fallado, se reprograma", error);
                        encolar(pagoId, intento + 1);
                        return ResultadoReintentoCobroTPV.Reprogramado;
                    }
                    int intentos = intento + 1;
                    Rastro(pagoId, pago, intento, "Se rinde", error);
                    Avisar(pago, $"ERROR: cobro con tarjeta {pago.NumeroOrden} SIN contabilizar: hágalo a mano",
                        $"No se ha podido contabilizar tras {intentos} intentos (la notificación de Redsys y {ReglaReintentoCobroTPV.MAX_REINTENTOS} reintentos a los 5, 15 y 60 minutos): hágalo a mano. Último error: {error}");
                    return ResultadoReintentoCobroTPV.Rendido;
                }

                Rastro(pagoId, pago, intento, "Contabilizado", $"Destino {destino}.");
                Avisar(pago, $"Cobro con tarjeta {pago.NumeroOrden} contabilizado en el reintento {intento}",
                    $"El cobro que no se pudo contabilizar al llegar la notificación de Redsys se ha apuntado en el reintento {intento}. No hay que hacer nada.");
                return ResultadoReintentoCobroTPV.Contabilizado;
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"[Reintento cobro TPV] Error en el reintento {intento} del pago {pagoId}: {ex.Message}", ex));
                if (intento < ReglaReintentoCobroTPV.MAX_REINTENTOS)
                {
                    try
                    {
                        encolar(pagoId, intento + 1);
                        return ResultadoReintentoCobroTPV.Reprogramado;
                    }
                    catch (Exception exEncolar)
                    {
                        ElmahHelper.Log(new Exception($"[Reintento cobro TPV] No se ha podido reprogramar el pago {pagoId}: {exEncolar.Message}", exEncolar));
                    }
                }
                Avisar(pago, $"ERROR: cobro con tarjeta {pago?.NumeroOrden ?? pagoId.ToString()} SIN contabilizar: hágalo a mano",
                    $"No se ha podido comprobar ni contabilizar el cobro (pago {pagoId}) en el reintento {intento}: hágalo a mano. Error: {ex.Message}");
                return ResultadoReintentoCobroTPV.Rendido;
            }
        }

        private void Rastro(int pagoId, PagoTPV pago, int intento, string resultado, string detalle)
        {
            try
            {
                rastro(JsonConvert.SerializeObject(new { Proceso = PROCESO, Pago = pagoId, Orden = pago?.NumeroOrden?.Trim(), Cliente = pago?.Cliente?.Trim(), pago?.Importe, Intento = intento }),
                    JsonConvert.SerializeObject(new { Resultado = resultado, Detalle = detalle }));
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"[Reintento cobro TPV] No se ha podido dejar el rastro del pago {pagoId}: {ex.Message}", ex));
            }
        }

        private void Avisar(PagoTPV pago, string asunto, string texto)
        {
            try
            {
                using (var mail = new MailMessage())
                {
                    mail.From = new MailAddress(Constantes.Correos.CORREO_ADMON, "NestoPago");
                    mail.To.Add(Constantes.Correos.CORREO_ADMON);
                    mail.Subject = asunto;
                    mail.IsBodyHtml = true;
                    mail.BodyEncoding = Encoding.UTF8;
                    mail.SubjectEncoding = Encoding.UTF8;
                    var sb = new StringBuilder("<!DOCTYPE html><html><head><meta charset='utf-8'></head><body style='font-family: Arial, sans-serif; font-size: 13px;'>");
                    _ = sb.Append($"<p><b>{WebUtility.HtmlEncode(texto)}</b></p>");
                    if (pago != null)
                    {
                        _ = sb.Append("<table style='font-size: 13px;'>")
                            .Append($"<tr><td>Cliente</td><td>{WebUtility.HtmlEncode(pago.Cliente?.Trim())}/{WebUtility.HtmlEncode(pago.Contacto?.Trim())}</td></tr>")
                            .Append($"<tr><td>Importe</td><td>{pago.Importe:N2} €</td></tr>")
                            .Append($"<tr><td>Concepto</td><td>{WebUtility.HtmlEncode(pago.Descripcion?.Trim())}</td></tr>")
                            .Append($"<tr><td>Nº de orden</td><td>{WebUtility.HtmlEncode(pago.NumeroOrden?.Trim())}</td></tr>")
                            .Append($"<tr><td>Documento</td><td>{WebUtility.HtmlEncode(pago.Documento?.Trim())}</td></tr>")
                            .Append($"<tr><td>Fecha del cobro</td><td>{(pago.FechaActualizacion ?? pago.FechaCreacion):dd/MM/yyyy HH:mm}</td></tr>")
                            .Append("</table>");
                    }
                    _ = sb.Append("</body></html>");
                    mail.Body = sb.ToString();
                    if (!correo.EnviarCorreoSMTP(mail))
                    {
                        ElmahHelper.Log(new Exception($"[Reintento cobro TPV] No se ha podido mandar a Administración: {asunto}"));
                    }
                }
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"[Reintento cobro TPV] Error al avisar a Administración ({asunto}): {ex.Message}", ex));
            }
        }

        private static string MensajeCompleto(Exception ex)
        {
            var partes = new List<string>();
            for (Exception e = ex; e != null; e = e.InnerException)
            {
                partes.Add(e.Message);
            }
            return string.Join(" → ", partes.Distinct());
        }
    }
}
