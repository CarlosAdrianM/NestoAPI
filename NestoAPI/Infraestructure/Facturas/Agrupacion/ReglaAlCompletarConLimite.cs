using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace NestoAPI.Infraestructure.Facturas.Agrupacion
{
    public enum ModoAlCompletarConLimite
    {
        /// <summary>Sin fila, vacío o cualquier otro valor: el fin de mes, como siempre.</summary>
        Apagado,
        /// <summary>La vista previa enseña qué pasaría con cada pedido; no cambia nada de lo que se factura.</summary>
        Sombra,
        Encendido
    }

    /// <summary>Novedad 1811: el interruptor Facturacion.FinDeMes.AlCompletarConLimite (ParametrosUsuario, «(defecto)»). Sin caché: se lee una vez por fin de mes.</summary>
    public static class InterruptorAlCompletarConLimite
    {
        public const string CLAVE = "Facturacion.FinDeMes.AlCompletarConLimite";
        internal const string USUARIO_DEFECTO = "(defecto)";

        /// <summary>Se sustituye en los tests.</summary>
        internal static Func<string> LectorValor { get; set; } =
            () => new LectorParametrosUsuario().LeerParametroSinDefecto(Constantes.Empresas.EMPRESA_POR_DEFECTO, USUARIO_DEFECTO, CLAVE);

        /// <summary>Puede lanzar (sin BD): quien llama decide qué hace si no se puede leer.</summary>
        public static ModoAlCompletarConLimite Leer() => Interpretar(LectorValor());

        public static ModoAlCompletarConLimite Interpretar(string valor)
        {
            string limpio = valor?.Trim();
            if (limpio == "1" || string.Equals(limpio, "Encendido", StringComparison.OrdinalIgnoreCase))
            {
                return ModoAlCompletarConLimite.Encendido;
            }
            return string.Equals(limpio, "Sombra", StringComparison.OrdinalIgnoreCase) ? ModoAlCompletarConLimite.Sombra : ModoAlCompletarConLimite.Apagado;
        }
    }

    /// <summary>
    /// Novedad 1811 (Carlos, Dirección, 30/12/26): los pedidos «Al completar el pedido» que llegan al fin de mes sin completar, «mejor que no se
    /// agrupen, pero con un límite de tiempo»: el mes del primer albarán sin facturar esperan; al mes siguiente alguien tiene que decidir; al
    /// tercero se factura lo servido sí o sí. Pura: sin BD. Los meses son naturales y se cuentan desde el PRIMER ALBARÁN SIN FACTURAR (no desde la
    /// fecha del pedido) porque lo que se acumula y la ley manda facturar es lo entregado.
    /// </summary>
    public static class ReglaAlCompletarConLimite
    {
        /// <summary>El primer cierre al que se aplica (Carlos: enero de 2027). En los anteriores, encendido se comporta como «Sombra».</summary>
        public static readonly DateTime PRIMER_CIERRE = new DateTime(2027, 1, 1);
        public const int MES_DE_DECIDIR = 2;
        public const int MES_OBLIGATORIO = 3;

        public const string TRAMO_MES_DEL_PEDIDO = "MesDelPedido";
        public const string TRAMO_NECESITA_DECISION = "NecesitaDecision";
        public const string TRAMO_SE_FACTURA = "SeFacturaLoServido";

        public const string DECISION_SE_QUEDA = "SeQuedaOtroMes";
        public const string DECISION_FACTURAR = "FacturarLoServido";

        public const string CODIGO_ESPERA = "AL_COMPLETAR_ESPERA";
        public const string CODIGO_SE_QUEDA = "AL_COMPLETAR_SE_QUEDA_OTRO_MES";
        public const string CODIGO_PENDIENTE = "AL_COMPLETAR_PENDIENTE_DE_DECIDIR";

        private static readonly CultureInfo ES = new CultureInfo("es-ES");

        /// <summary>
        /// El mes que se cierra con esa fecha de corte: hasta el día 15, el anterior (el mismo criterio que las retenciones: es repasar el mes
        /// anterior dentro del plazo legal); después, el de la fecha. Sin esto, repasar enero el 3 de febrero (el corte por defecto es hoy) haría
        /// un mes más viejos todos los pedidos.
        /// </summary>
        public static DateTime CierreDe(DateTime fechaCorte) => ReglaRetencionFinDeMes.MesPorDefecto(fechaCorte);

        public static string TextoCierre(DateTime cierre) => cierre.ToString("yyyy-MM", CultureInfo.InvariantCulture);

        /// <summary>1 = el primer albarán sin facturar es del mes que se cierra (o posterior). Null si no hay ningún albarán con fecha.</summary>
        public static int? Meses(IEnumerable<DateTime> albaranesSinFacturar, DateTime cierre)
        {
            List<DateTime> fechas = (albaranesSinFacturar ?? Enumerable.Empty<DateTime>()).ToList();
            if (!fechas.Any())
            {
                return null;
            }
            DateTime primero = fechas.Min();
            return Math.Max(1, (cierre.Year * 12) + cierre.Month - (primero.Year * 12) - primero.Month + 1);
        }

        public static string Tramo(int meses)
            => meses >= MES_OBLIGATORIO ? TRAMO_SE_FACTURA : meses == MES_DE_DECIDIR ? TRAMO_NECESITA_DECISION : TRAMO_MES_DEL_PEDIDO;

        /// <summary>
        /// Lo que hace el fin de mes con el pedido. Una validación «Se queda otro mes» solo cuenta en el tramo de decidir y manda sobre «Facturar lo
        /// servido» (para facturar, primero se quita: facturar no tiene vuelta atrás).
        /// </summary>
        public static void Aplicar(PedidoSinCompletarFinDeMes pedido, ValidacionAlCompletar validacion, bool facturarLoServido, DateTime cierre)
        {
            pedido.Tramo = Tramo(pedido.MesesSinCompletar ?? 1);
            pedido.Cierre = TextoCierre(cierre);
            pedido.Obligatorio = pedido.Tramo == TRAMO_SE_FACTURA;
            if (pedido.Tramo == TRAMO_NECESITA_DECISION)
            {
                pedido.Decision = validacion != null
                    ? new DecisionAlCompletar { Tipo = DECISION_SE_QUEDA, Usuario = validacion.Usuario?.Trim(), Fecha = validacion.Fecha }
                    : facturarLoServido ? new DecisionAlCompletar { Tipo = DECISION_FACTURAR } : null;
            }
            pedido.SeFactura = pedido.Obligatorio || pedido.Decision?.Tipo == DECISION_FACTURAR;
            pedido.PendienteDeDecidir = pedido.Tramo == TRAMO_NECESITA_DECISION && pedido.Decision == null;
            pedido.Texto = Texto(pedido, cierre);
        }

        /// <summary>Con qué código sale en Saltados el pedido que no se factura.</summary>
        public static string CodigoSalto(PedidoSinCompletarFinDeMes pedido)
            => pedido.PendienteDeDecidir ? CODIGO_PENDIENTE : pedido.Decision?.Tipo == DECISION_SE_QUEDA ? CODIGO_SE_QUEDA : CODIGO_ESPERA;

        internal static string Texto(PedidoSinCompletarFinDeMes p, DateTime cierre)
        {
            string pedido = $"El pedido {p.Pedido} («Al completar el pedido») tiene {p.TotalServido.ToString("N2", ES)} € servidos sin facturar desde el "
                + $"{p.FechaPrimerAlbaran?.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture)} y {Lineas(p.LineasPendientes)} sin servir";
            string siguiente = NombreMes(cierre.AddMonths(1));
            if (p.Tramo == TRAMO_SE_FACTURA)
            {
                return $"{pedido}: es su {Ordinal(p.MesesSinCompletar ?? MES_OBLIGATORIO)} cierre sin completarse, así que se factura lo servido, en una factura propia, "
                    + "aunque no lo marque. Lo que falta sigue en el pedido.";
            }
            if (p.Decision?.Tipo == DECISION_SE_QUEDA)
            {
                return $"{pedido}: no se factura ni se agrupa en el cierre de {NombreMes(cierre)} porque {ReglaRetencionFinDeMes.SinDominio(p.Decision.Usuario)} validó el "
                    + $"{p.Decision.Fecha?.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture)} que se quede otro mes. En {siguiente} se facturará lo servido.";
            }
            if (p.Decision?.Tipo == DECISION_FACTURAR)
            {
                return $"{pedido}: se factura lo servido, en una factura propia, porque así se ha decidido. Lo que falta sigue en el pedido.";
            }
            if (p.PendienteDeDecidir)
            {
                return $"{pedido}: es su segundo cierre sin completarse y hay que decidir si se queda otro mes o se factura lo servido. Mientras no lo decida, no se "
                    + $"factura. En {siguiente} se facturará lo servido en cualquier caso.";
            }
            return $"{pedido}: es su primer cierre, así que espera a completarse y no se factura ni se agrupa. Si en {siguiente} sigue igual, habrá que decidir qué se hace.";
        }

        internal static string TextoFacturado(PedidoSinCompletarFinDeMes p)
            => p.Obligatorio
                ? $"Pedido {p.Pedido}: facturado lo servido porque era su {Ordinal(p.MesesSinCompletar ?? MES_OBLIGATORIO)} cierre sin completarse (albaranes desde el {p.FechaPrimerAlbaran:dd/MM/yyyy})."
                : $"Pedido {p.Pedido}: facturado lo servido porque así se decidió en su segundo cierre sin completarse.";

        internal static string NombreMes(DateTime mes) => ReglaRetencionFinDeMes.NombreMes(mes);

        private static string Lineas(int n) => n == 1 ? "1 línea" : $"{n} líneas";

        private static string Ordinal(int meses) => meses == 3 ? "tercer" : $"{meses}.º";
    }

    /// <summary>Novedad 1811: la decisión de un pedido en su segundo cierre.</summary>
    public class DecisionAlCompletar
    {
        /// <summary>«SeQuedaOtroMes» (guardada, con quién y cuándo) o «FacturarLoServido» (viene en FacturarLoServidoDe: sin usuario ni fecha).</summary>
        public string Tipo { get; set; }
        public string Usuario { get; set; }
        public DateTime? Fecha { get; set; }
    }

    /// <summary>Novedad 1811: lo de los pedidos «Al completar» sin completar en la vista previa.</summary>
    public class PreviaAlCompletarFinDeMes
    {
        /// <summary>«Apagado», «Sombra» o «Encendido»: lo que dice el interruptor.</summary>
        public string Modo { get; set; } = ModoAlCompletarConLimite.Apagado.ToString();
        /// <summary>true = la regla decide lo que se factura en este cierre. false con Pedidos = solo informa de lo que pasaría.</summary>
        public bool Aplica { get; set; }
        /// <summary>El mes que se cierra (yyyy-MM): el que hay que mandar al validar.</summary>
        public string Cierre { get; set; }
        /// <summary>Falta dbo.FinDeMesAlCompletarValidaciones: no se puede validar nada.</summary>
        public bool FaltaTabla { get; set; }
        /// <summary>Cuántos están pendientes de decidir.</summary>
        public int PendientesDeDecidir { get; set; }
        /// <summary>Todos los pedidos sin completar, también los que no se facturan (vacía con el interruptor apagado).</summary>
        public IList<PedidoSinCompletarFinDeMes> Pedidos { get; set; } = new List<PedidoSinCompletarFinDeMes>();
    }

    /// <summary>Novedad 1811: lo que ha hecho el fin de mes con los pedidos «Al completar» sin completar (listas vacías si la regla no aplica).</summary>
    public class ResultadoAlCompletarFinDeMes
    {
        public string Modo { get; set; } = ModoAlCompletarConLimite.Apagado.ToString();
        public bool Aplica { get; set; }
        public string Cierre { get; set; }
        /// <summary>No facturados: alguien tiene que decidir. Mientras haya alguno, el fin de mes no está terminado.</summary>
        public IList<PedidoSinCompletarFinDeMes> PendientesDeDecidir { get; } = new List<PedidoSinCompletarFinDeMes>();
        /// <summary>No facturados porque esperan: su primer cierre o validados.</summary>
        public IList<PedidoSinCompletarFinDeMes> SeQuedan { get; } = new List<PedidoSinCompletarFinDeMes>();
        /// <summary>Facturado lo servido por esta regla, con NumeroFactura y el motivo en Texto.</summary>
        public IList<PedidoSinCompletarFinDeMes> Facturados { get; } = new List<PedidoSinCompletarFinDeMes>();
    }
}
