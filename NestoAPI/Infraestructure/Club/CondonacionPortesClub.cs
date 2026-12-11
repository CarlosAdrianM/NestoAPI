using NestoAPI.Infraestructure.PedidosVenta;
using NestoAPI.Models;
using NestoAPI.Models.PedidosVenta;
using NestoAPI.Models.Picking;
using System;
using System.Collections.Generic;
using System.Configuration;
using System.Data;
using System.Data.SqlClient;
using System.Globalization;
using System.Linq;

namespace NestoAPI.Infraestructure.Club
{
    // ------------------------------------------------------------------------------------------------------------------
    // NestoAPI#918, corte 2 (Carlos 11/12/26): los portes del club en los pedidos de vendedor (Nesto, NestoApp, plantilla) como una LÍNEA
    // DE CONDONACIÓN aparte: la misma cuenta que la línea de portes, cantidad −1 y el importe condonado (Platino 100 %, Oro 50 %), con un
    // texto fijo que la reconoce. La línea de portes NO se toca (su importe solo lo cambian Almacén y Compras). APAGADA por tres llaves:
    // Club.Activo, Club.FechaVigor (las dos dentro de NivelVigente) y Club.CondonacionPortes (la suya). Documentación en
    // docs/claude/club-oro-platino.md, sección «Corte 2: portes condonados en los pedidos de vendedor».
    // ------------------------------------------------------------------------------------------------------------------

    /// <summary>Lo que decide la regla para un pedido: el importe a condonar (0 = ninguna línea) y por qué.</summary>
    public class DecisionCondonacionPortes
    {
        public decimal Importe { get; set; }
        public string Texto { get; set; }
        public NivelClub Nivel { get; set; }
        public string Motivo { get; set; }
        public bool Condona => Importe > 0m && Texto != null;
    }

    /// <summary>
    /// LA regla de la condonación de portes del club. Pura.
    /// <list type="bullet">
    /// <item>Solo con el interruptor encendido y una clienta con beneficios (<see cref="NivelVigenteClub.ConBeneficios"/>: miembro, sin
    /// suspender, club activo y en vigor).</item>
    /// <item>Solo en la península (CP español que no es Baleares 07, Canarias 35/38, Ceuta 51 ni Melilla 52; un CP de fuera o vacío no
    /// condona: lo decidido es «solo servicio estándar en península»).</item>
    /// <item>Platino 100 %, Oro 50 % de la base de la línea de portes, a dos decimales (AwayFromZero).</item>
    /// </list>
    /// </summary>
    public static class ReglaCondonacionPortesClub
    {
        /// <summary>El principio fijo del texto: lo que reconoce la línea (no se cambia sin cambiar el reconocedor).</summary>
        public const string PREFIJO_TEXTO = "CONDONACIÓN PORTES - CLUB ";
        /// <summary>El mismo principio sin la tilde, por si la línea pasa por algún sitio que se la quite.</summary>
        internal const string PREFIJO_TEXTO_SIN_TILDE = "CONDONACION PORTES - CLUB ";
        public const string TEXTO_PLATINO = PREFIJO_TEXTO + "PLATINO";
        public const string TEXTO_ORO = PREFIJO_TEXTO + "ORO 50 %";
        public const decimal PORCENTAJE_PLATINO = 100m;
        public const decimal PORCENTAJE_ORO = 50m;

        public const string MOTIVO_APAGADA = "La condonación de portes del club está apagada (ParametrosUsuario «(defecto)» Club.CondonacionPortes distinto de «1»).";
        public const string MOTIVO_FUERA_PENINSULA = "Los portes del club solo se condonan en la península.";
        public const string MOTIVO_SIN_PORTES = "El pedido no lleva portes.";
        public const string MOTIVO_NO_ESTANDAR = "Los portes del club solo se condonan en el servicio estándar (no en un envío urgente o especial).";
        public const string MOTIVO_QUITADA_A_PROPOSITO = "Almacén o Compras quitaron la condonación de este pedido a propósito.";

        /// <summary>Rastro en Modificaciones de la condonación que Almacén o Compras quitaron a propósito (Anterior = «empresa/pedido»).</summary>
        public const string TABLA_RASTRO_QUITADA = "CondonacionPortesClubQuitada";

        public static string ClaveRastroQuitada(string empresa, int pedido) =>
            (empresa ?? string.Empty).Trim() + "/" + pedido.ToString(CultureInfo.InvariantCulture);

        private static readonly string[] PROVINCIAS_FUERA_PENINSULA = { "07", "35", "38", "51", "52" };

        public static decimal Porcentaje(NivelClub nivel) =>
            nivel == NivelClub.Platino ? PORCENTAJE_PLATINO : nivel == NivelClub.Oro ? PORCENTAJE_ORO : 0m;

        public static string Texto(NivelClub nivel) =>
            nivel == NivelClub.Platino ? TEXTO_PLATINO : nivel == NivelClub.Oro ? TEXTO_ORO : null;

        /// <summary>El nivel que dice el texto de una línea de condonación (para el reconocedor); Ninguno si no es una.</summary>
        public static NivelClub NivelDeTexto(string texto)
        {
            if (!EsTextoCondonacion(texto))
            {
                return NivelClub.Ninguno;
            }
            string resto = texto.Trim().Substring(PREFIJO_TEXTO.Length).Trim();
            return resto.StartsWith("PLATINO", StringComparison.OrdinalIgnoreCase) ? NivelClub.Platino
                : resto.StartsWith("ORO", StringComparison.OrdinalIgnoreCase) ? NivelClub.Oro : NivelClub.Ninguno;
        }

        public static bool EsTextoCondonacion(string texto)
        {
            string t = texto?.Trim();
            return !string.IsNullOrEmpty(t) && (t.StartsWith(PREFIJO_TEXTO, StringComparison.OrdinalIgnoreCase)
                || t.StartsWith(PREFIJO_TEXTO_SIN_TILDE, StringComparison.OrdinalIgnoreCase));
        }

        private static bool EsCuentaPortes(string producto) => producto != null && producto.Trim().StartsWith("624");

        /// <summary>¿Es la línea de condonación del club? Cuenta contable 624… con el texto fijo.</summary>
        public static bool EsLineaCondonacion(LinPedidoVta linea) =>
            linea != null && linea.TipoLinea == Constantes.TiposLineaVenta.CUENTA_CONTABLE && EsCuentaPortes(linea.Producto) && EsTextoCondonacion(linea.Texto);

        public static bool EsLineaCondonacion(LineaPedidoVentaDTO linea) =>
            linea != null && linea.tipoLinea == Constantes.TiposLineaVenta.CUENTA_CONTABLE && EsCuentaPortes(linea.Producto) && EsTextoCondonacion(linea.texto);

        /// <summary>Península: CP español que no es de Baleares, Canarias, Ceuta ni Melilla.</summary>
        public static bool EsPeninsula(string codigoPostal)
        {
            if (!Direcciones.CodigoPostal.EsEspanol(codigoPostal))
            {
                return false;
            }
            string provincia = Direcciones.CodigoPostal.Normalizar(codigoPostal, Direcciones.CodigoPostal.ESPANA).Substring(0, 2);
            return !PROVINCIAS_FUERA_PENINSULA.Contains(provincia);
        }

        /// <summary>
        /// Decisión de Carlos (11/12/26): solo SERVICIO ESTÁNDAR. El pedido no guarda el servicio de la agencia (se elige al hacer el envío),
        /// así que no hay forma fiable de saber en el pedido si va urgente. Criterio conservador, con la misma fuente que pone los portes
        /// (GestorPortes): la ruta es de las que llevan portes de agencia o reparto propio (<c>GestorImportesMinimos.esRutaConPortes</c>: FW,
        /// 00, 16, AT, OT o sin ruta; ni Glovo ni recogida) y CADA línea de portes vale justo el importe estándar de ese CP y fecha
        /// (<see cref="GestorPortes.ImportePortesEstandar"/>). Unos portes con otro importe (los que Almacén o Compras suben para un urgente,
        /// o cambian a mano) no se condonan. Sin líneas de portes, false.
        /// </summary>
        public static bool EsServicioEstandar(string ruta, string codigoPostal, DateTime fechaPedido, IEnumerable<decimal> basesLineasPortes)
        {
            if (!GestorImportesMinimos.esRutaConPortes(ruta))
            {
                return false;
            }
            List<decimal> bases = (basesLineasPortes ?? Enumerable.Empty<decimal>()).ToList();
            if (bases.Count == 0)
            {
                return false;
            }
            decimal estandar = GestorPortes.ImportePortesEstandar(codigoPostal, fechaPedido);
            return estandar > 0m && bases.All(b => b == estandar);
        }

        public static decimal ImporteCondonado(decimal basePortes, NivelClub nivel) =>
            basePortes <= 0m ? 0m : Math.Round(basePortes * Porcentaje(nivel) / 100m, 2, MidpointRounding.AwayFromZero);

        public static DecisionCondonacionPortes Decidir(bool encendida, NivelVigenteClub nivel, string codigoPostal, decimal basePortes, bool servicioEstandar)
        {
            if (!encendida)
            {
                return new DecisionCondonacionPortes { Motivo = MOTIVO_APAGADA };
            }
            if (basePortes <= 0m)
            {
                return new DecisionCondonacionPortes { Motivo = MOTIVO_SIN_PORTES };
            }
            if (nivel == null || !nivel.ConBeneficios)
            {
                return new DecisionCondonacionPortes { Motivo = nivel?.Motivo ?? "No es miembro del club Oro y Platino." };
            }
            if (!EsPeninsula(codigoPostal))
            {
                return new DecisionCondonacionPortes { Nivel = nivel.Nivel, Motivo = MOTIVO_FUERA_PENINSULA };
            }
            if (!servicioEstandar)
            {
                return new DecisionCondonacionPortes { Nivel = nivel.Nivel, Motivo = MOTIVO_NO_ESTANDAR };
            }
            return new DecisionCondonacionPortes
            {
                Nivel = nivel.Nivel,
                Importe = ImporteCondonado(basePortes, nivel.Nivel),
                Texto = Texto(nivel.Nivel),
                Motivo = $"Miembro {nivel.Nivel}: portes condonados al {Porcentaje(nivel.Nivel).ToString("0", CultureInfo.InvariantCulture)} %."
            };
        }

        /// <summary>La línea de condonación del DTO: la cuenta, el almacén, el estado y la fecha de la línea de portes; cantidad −1.</summary>
        public static LineaPedidoVentaDTO CrearLinea(DecisionCondonacionPortes decision, string producto, string almacen, string delegacion,
            string formaVenta, short estado, string iva, string usuario, DateTime fechaEntrega, decimal porcentajeIva, decimal porcentajeRecargo)
        {
            if (decision == null || !decision.Condona || string.IsNullOrWhiteSpace(producto))
            {
                return null;
            }
            return new LineaPedidoVentaDTO
            {
                tipoLinea = Constantes.TiposLineaVenta.CUENTA_CONTABLE,
                almacen = almacen,
                Producto = producto.Trim(),
                Cantidad = -1,
                delegacion = delegacion,
                formaVenta = formaVenta,
                estado = estado,
                texto = decision.Texto,
                PrecioUnitario = decision.Importe,
                iva = iva,
                vistoBueno = true,
                usuario = usuario,
                fechaEntrega = fechaEntrega,
                PorcentajeIva = porcentajeIva,
                PorcentajeRecargoEquivalencia = porcentajeRecargo
            };
        }

        /// <summary>
        /// La línea del picking de la condonación de los portes que el picking añade a una entrega parcial (cuenta contable reservada
        /// entera, cantidad −1, base negativa y el texto fijo). Null si no condona.
        /// </summary>
        public static LineaPedidoPicking LineaPicking(DecisionCondonacionPortes decision, string cuenta, DateTime fechaEntrega)
        {
            if (decision == null || !decision.Condona || string.IsNullOrWhiteSpace(cuenta))
            {
                return null;
            }
            return new LineaPedidoPicking
            {
                Id = 0,
                Cantidad = -1,
                CantidadReservada = -1,
                BaseImponible = -decision.Importe,
                TipoLinea = Constantes.TiposLineaVenta.CUENTA_CONTABLE,
                Producto = cuenta,
                Texto = decision.Texto,
                FechaEntrega = fechaEntrega
            };
        }

        /// <summary>Lo condonado que ya lleva un pedido: menos la base de sus líneas de condonación (positivo).</summary>
        public static decimal ImporteActual(IEnumerable<LinPedidoVta> condonaciones) =>
            -(condonaciones ?? Enumerable.Empty<LinPedidoVta>()).Sum(l => l.Base_Imponible);

        /// <summary>
        /// El PUT: qué hacer con las líneas de condonación VIVAS que ya tiene el pedido para que quede justo la que toca. Si ya está la que
        /// toca (mismo importe y texto), nada. Si alguna está en un picking, nada (lo que el almacén ya tiene no se toca; la diferencia sale en
        /// la factura y se ve). Si no, se quitan todas y se añade la que toca (si toca alguna).
        /// </summary>
        public static (List<LinPedidoVta> Quitar, bool Anadir) PlanSincronizar(IList<LinPedidoVta> condonacionesVivas, DecisionCondonacionPortes decision)
        {
            var vivas = (condonacionesVivas ?? new List<LinPedidoVta>()).Where(l => l != null).ToList();
            decimal esperado = decision != null && decision.Condona ? decision.Importe : 0m;
            bool yaEsta = vivas.Count == (esperado > 0m ? 1 : 0)
                && Math.Abs(ImporteActual(vivas) - esperado) < 0.005m
                && (esperado == 0m || string.Equals(vivas[0].Texto?.Trim(), decision.Texto, StringComparison.OrdinalIgnoreCase));
            if (yaEsta || vivas.Any(l => (l.Picking ?? 0) != 0))
            {
                return (new List<LinPedidoVta>(), false);
            }
            return (vivas, esperado > 0m);
        }
    }

    /// <summary>
    /// Los enganches de la condonación en el POST y el PUT de PedidosVentaController. Nunca lanza: si algo falla, el pedido se guarda
    /// como siempre (sin condonación) y el fallo va a ELMAH. Solo pregunta al club si el interruptor está encendido y el pedido lleva portes.
    /// </summary>
    public static class CondonacionPortesClub
    {
        internal static Func<IServicioClub> Servicio { get; set; } = () => new ServicioClub();
        internal static Func<string, bool> Encendida { get; set; } = LeerInterruptor;
        internal static Action<Exception> Registrador { get; set; } = ex => ElmahHelper.Log(ex, "Sistema (condonación de portes del club)");

        internal static void Reiniciar()
        {
            Servicio = () => new ServicioClub();
            Encendida = LeerInterruptor;
            Registrador = ex => ElmahHelper.Log(ex, "Sistema (condonación de portes del club)");
            Hoy = () => DateTime.Today;
        }

        private static bool LeerInterruptor(string empresa) => new ServicioClub().Parametros(empresa)?.CondonacionPortes == true;

        private static bool EstaEncendida(string empresa)
        {
            try
            {
                return Encendida(empresa);
            }
            catch (Exception ex)
            {
                Avisar(ex);
                return false;
            }
        }

        /// <summary>
        /// POST: tras gestionar los portes, añade al DTO la línea de condonación si toca (y la devuelve para crear su LinPedidoVta). Si el
        /// pedido ya trae una (la reenvía Nesto), no añade otra.
        /// </summary>
        public static LineaPedidoVentaDTO AnadirEnPedidoNuevo(PedidoVentaDTO pedido, string codigoPostal)
        {
            try
            {
                if (pedido?.Lineas == null || !EstaEncendida(pedido.empresa))
                {
                    return null;
                }
                List<LineaPedidoVentaDTO> portes = pedido.Lineas.Where(l => GestorPortes.EsLineaPortesDto(l) && l.Cantidad != 0
                    && !string.IsNullOrWhiteSpace(l.Producto)).ToList();
                if (portes.Count == 0 || pedido.Lineas.Any(ReglaCondonacionPortesClub.EsLineaCondonacion))
                {
                    return null;
                }
                NivelVigenteClub nivel = Servicio().NivelVigente(pedido.empresa, pedido.cliente);
                bool estandar = ReglaCondonacionPortesClub.EsServicioEstandar(pedido.ruta, codigoPostal, pedido.fecha ?? Hoy(),
                    portes.Select(l => l.BaseImponible));
                DecisionCondonacionPortes decision = ReglaCondonacionPortesClub.Decidir(true, nivel, codigoPostal, portes.Sum(l => l.BaseImponible), estandar);
                LineaPedidoVentaDTO referencia = portes[0];
                LineaPedidoVentaDTO linea = ReglaCondonacionPortesClub.CrearLinea(decision, referencia.Producto, referencia.almacen, referencia.delegacion,
                    referencia.formaVenta, referencia.estado, referencia.iva ?? pedido.iva, referencia.usuario, referencia.fechaEntrega,
                    referencia.PorcentajeIva, referencia.PorcentajeRecargoEquivalencia);
                if (linea != null)
                {
                    pedido.Lineas.Add(linea);
                }
                return linea;
            }
            catch (Exception ex)
            {
                Avisar(ex);
                return null;
            }
        }

        /// <summary>
        /// PUT: lo que hay que quitar y añadir para que el pedido lleve la condonación que toca con los portes que le han quedado.
        /// <paramref name="lineasVivas"/>: las líneas del pedido que NO se borran en este PUT, con la de portes recién creada si la hay.
        /// Devuelve null si no hay que hacer nada.
        /// </summary>
        /// <param name="quitadaAhoraPorQuienPuede">
        /// Carlos 11/12/26: quien guarda es de Almacén o Compras (los mismos que cambian el importe de los portes) y ha quitado en este PUT
        /// una línea de condonación: no se repone y el plan pide dejar el rastro (<see cref="PlanCondonacionPut.ApuntarRastroQuitada"/>).
        /// </param>
        /// <param name="quitadaAntesAProposito">
        /// ¿Ya hay rastro de que la quitaron a propósito en este pedido? Solo se pregunta si el plan iba a poner una (una lectura acotada al
        /// pedido): entonces no se repone para nadie. Null = no.
        /// </param>
        public static PlanCondonacionPut PlanPedidoModificado(string empresa, string cliente, string codigoPostal, string ruta, DateTime? fechaPedido,
            IEnumerable<LinPedidoVta> lineasVivas, bool quitadaAhoraPorQuienPuede = false, Func<bool> quitadaAntesAProposito = null)
        {
            try
            {
                if (lineasVivas == null || !EstaEncendida(empresa))
                {
                    return null;
                }
                List<LinPedidoVta> vivas = lineasVivas.Where(l => l != null).ToList();
                List<LinPedidoVta> condonaciones = vivas.Where(l => ReglaCondonacionPortesClub.EsLineaCondonacion(l)
                    && GestorPortes.EsEstadoVivoCuentaContable(l.Estado)).ToList();
                List<LinPedidoVta> portes = vivas.Where(GestorPortes.EsLineaPortesViva).ToList();
                if (portes.Count == 0 && condonaciones.Count == 0)
                {
                    return null;
                }
                NivelVigenteClub nivel = portes.Count == 0 ? null : Servicio().NivelVigente(empresa, cliente);
                bool estandar = ReglaCondonacionPortesClub.EsServicioEstandar(ruta, codigoPostal, fechaPedido ?? Hoy(), portes.Select(l => l.Base_Imponible));
                DecisionCondonacionPortes decision = ReglaCondonacionPortesClub.Decidir(true, nivel, codigoPostal, portes.Sum(l => l.Base_Imponible), estandar);
                (List<LinPedidoVta> quitar, bool anadir) = ReglaCondonacionPortesClub.PlanSincronizar(condonaciones, decision);
                bool apuntarRastro = false;
                if (anadir && condonaciones.Count == 0)
                {
                    if (quitadaAhoraPorQuienPuede)
                    {
                        anadir = false;
                        apuntarRastro = true;
                    }
                    else if (quitadaAntesAProposito != null && quitadaAntesAProposito())
                    {
                        anadir = false;
                    }
                }
                if (quitar.Count == 0 && !anadir && !apuntarRastro)
                {
                    return null;
                }
                LinPedidoVta referencia = portes.FirstOrDefault();
                LineaPedidoVentaDTO nueva = anadir && referencia != null
                    ? ReglaCondonacionPortesClub.CrearLinea(decision, referencia.Producto, referencia.Almacén, referencia.Delegación, referencia.Forma_Venta,
                        referencia.Estado, referencia.IVA, referencia.Usuario, referencia.Fecha_Entrega, 0m, 0m)
                    : null;
                return new PlanCondonacionPut { Quitar = quitar, Anadir = nueva, Decision = decision, ApuntarRastroQuitada = apuntarRastro };
            }
            catch (Exception ex)
            {
                Avisar(ex);
                return null;
            }
        }

        internal static Func<DateTime> Hoy { get; set; } = () => DateTime.Today;

        /// <summary>
        /// La entrega parcial del picking: ¿se condonan los portes que acaba de añadir <c>GeneradorPortes</c>? Las mismas tres llaves, el
        /// nivel de <see cref="IServicioClub.NivelVigente"/> (en caché: la tabla de miembros entera, y el impagado solo de las socias) y el
        /// rastro de «quitada a propósito» solo si fuera a condonar. Null si no (o si algo falla: ELMAH y portes sin condonar).
        /// </summary>
        public static DecisionCondonacionPortes DecidirPortesDelPicking(string empresa, string cliente, string codigoPostal, string ruta,
            DateTime fechaPedido, decimal portes, Func<bool> quitadaAntesAProposito)
        {
            try
            {
                if (portes <= 0m || !EstaEncendida(empresa))
                {
                    return null;
                }
                NivelVigenteClub nivel = Servicio().NivelVigente(empresa, cliente);
                bool estandar = ReglaCondonacionPortesClub.EsServicioEstandar(ruta, codigoPostal, fechaPedido, new[] { portes });
                DecisionCondonacionPortes decision = ReglaCondonacionPortesClub.Decidir(true, nivel, codigoPostal, portes, estandar);
                if (!decision.Condona || (quitadaAntesAProposito != null && quitadaAntesAProposito()))
                {
                    return null;
                }
                return decision;
            }
            catch (Exception ex)
            {
                Avisar(ex);
                return null;
            }
        }

        /// <summary>¿Hay rastro de que Almacén o Compras quitaron la condonación de este pedido? Una lectura acotada. Nunca lanza (false).</summary>
        public static bool QuitadaAProposito(NVEntities db, string empresa, int pedido)
        {
            try
            {
                string clave = ReglaCondonacionPortesClub.ClaveRastroQuitada(empresa, pedido);
                return db.Modificaciones.Any(m => m.Tabla == ReglaCondonacionPortesClub.TABLA_RASTRO_QUITADA && m.Anterior == clave);
            }
            catch (Exception ex)
            {
                Avisar(ex);
                return false;
            }
        }

        /// <summary>El rastro de la condonación quitada a propósito (en el mismo SaveChanges del PUT).</summary>
        public static Modificacion RastroQuitada(string empresa, int pedido, string usuario, IEnumerable<LinPedidoVta> quitadas) => new Modificacion
        {
            Tabla = ReglaCondonacionPortesClub.TABLA_RASTRO_QUITADA,
            Anterior = ReglaCondonacionPortesClub.ClaveRastroQuitada(empresa, pedido),
            Nuevo = "Quitada a propósito por Almacén o Compras; no se repone en este pedido. Líneas: "
                + string.Join(", ", (quitadas ?? Enumerable.Empty<LinPedidoVta>()).Select(l =>
                    $"{l.Nº_Orden.ToString(CultureInfo.InvariantCulture)} ({l.Texto?.Trim()} {(-l.Base_Imponible).ToString("0.00", CultureInfo.InvariantCulture)})")),
            Usuario = usuario,
            Fecha = DateTime.Now
        };

        private static void Avisar(Exception ex)
        {
            try
            {
                Registrador?.Invoke(new Exception($"{ServicioClub.PREFIJO} [Condonación de portes] {ex?.Message} (el pedido se guarda sin condonación)", ex));
            }
            catch
            {
                // nunca romper el pedido
            }
        }
    }

    public class PlanCondonacionPut
    {
        public List<LinPedidoVta> Quitar { get; set; } = new List<LinPedidoVta>();
        public LineaPedidoVentaDTO Anadir { get; set; }
        public DecisionCondonacionPortes Decision { get; set; }
        /// <summary>Almacén o Compras la han quitado en este PUT: no se repone y se deja el rastro en Modificaciones.</summary>
        public bool ApuntarRastroQuitada { get; set; }
    }

    // ------------------------------------------------------------------------------------------------------------------ EL RECONOCEDOR

    /// <summary>Lo condonado de un pedido ya servido (las líneas de condonación con albarán), de una lectura.</summary>
    public class CondonacionPortesServida
    {
        public string Empresa { get; set; }
        public int Pedido { get; set; }
        public string Cliente { get; set; }
        public string Texto { get; set; }
        public DateTime Fecha { get; set; }
        /// <summary>Positivo: menos la base imponible de sus líneas de condonación.</summary>
        public decimal Importe { get; set; }
    }

    public interface ILectorCondonacionesPortesClub
    {
        List<CondonacionPortesServida> Leer(string empresa, DateTime desde, DateTime hasta);
    }

    /// <summary>Una consulta, sin bloquear, de las líneas de condonación servidas en el periodo (empresa y espejo).</summary>
    public class LectorCondonacionesPortesClubSql : ILectorCondonacionesPortesClub
    {
        internal const int TIMEOUT_SEGUNDOS = 120;

        internal const string SQL = @"SELECT l.Empresa, l.[Número] AS Pedido, RTRIM(MAX(l.[Nº Cliente])) AS Cliente, RTRIM(MAX(l.Texto)) AS Texto,
       MAX(l.[Fecha Albarán]) AS Fecha, CAST(-SUM(l.[Base Imponible]) AS decimal(18, 2)) AS Importe
FROM LinPedidoVta l WITH (NOLOCK)
WHERE l.Empresa IN (@empresa, @espejo) AND l.TipoLinea = 2 AND l.Estado >= 2 AND l.Producto LIKE '624%'
  AND l.[Fecha Albarán] >= @desde AND l.[Fecha Albarán] < @hasta AND (l.Texto LIKE @texto OR l.Texto LIKE @textoSinTilde)
GROUP BY l.Empresa, l.[Número]
HAVING SUM(l.[Base Imponible]) < 0";

        public List<CondonacionPortesServida> Leer(string empresa, DateTime desde, DateTime hasta)
        {
            var lista = new List<CondonacionPortesServida>();
            ConnectionStringSettings origen = ConfigurationManager.ConnectionStrings["NestoConnection"]
                ?? throw new ConfigurationErrorsException("Falta la cadena de conexión NestoConnection");
            string cadena = RepositorioSombraModoServicioSql.SinAlistar(
                new SqlConnectionStringBuilder(origen.ConnectionString) { ApplicationName = RepositorioClubSql.NOMBRE_APLICACION }.ConnectionString);
            using (var conexion = new SqlConnection(cadena))
            using (var comando = new SqlCommand(SQL, conexion) { CommandTimeout = TIMEOUT_SEGUNDOS })
            {
                comando.Parameters.Add("@empresa", SqlDbType.Char, 3).Value = empresa;
                comando.Parameters.Add("@espejo", SqlDbType.Char, 3).Value = Constantes.Empresas.EMPRESA_ESPEJO_POR_DEFECTO;
                comando.Parameters.Add("@desde", SqlDbType.DateTime).Value = desde;
                comando.Parameters.Add("@hasta", SqlDbType.DateTime).Value = hasta;
                comando.Parameters.Add("@texto", SqlDbType.VarChar, 60).Value = ReglaCondonacionPortesClub.PREFIJO_TEXTO + "%";
                comando.Parameters.Add("@textoSinTilde", SqlDbType.VarChar, 60).Value = ReglaCondonacionPortesClub.PREFIJO_TEXTO_SIN_TILDE + "%";
                conexion.Open();
                using (SqlDataReader r = comando.ExecuteReader())
                {
                    while (r.Read())
                    {
                        lista.Add(new CondonacionPortesServida
                        {
                            Empresa = (r["Empresa"] as string)?.Trim(),
                            Pedido = Convert.ToInt32(r["Pedido"], CultureInfo.InvariantCulture),
                            Cliente = r["Cliente"] as string,
                            Texto = r["Texto"] as string,
                            Fecha = r["Fecha"] == DBNull.Value ? DateTime.MinValue : Convert.ToDateTime(r["Fecha"], CultureInfo.InvariantCulture),
                            Importe = Convert.ToDecimal(r["Importe"], CultureInfo.InvariantCulture)
                        });
                    }
                }
            }
            return lista;
        }
    }

    public class ResultadoReconocimientoPortesClub
    {
        public int Leidas { get; set; }
        public int Apuntadas { get; set; }
        public int YaEstaban { get; set; }
        public int Fallidas { get; set; }
        public string Mensaje { get; set; }
    }

    /// <summary>
    /// EL RECONOCEDOR de la condonación: de noche (job club-calculo, tras la foto), las líneas de condonación SERVIDAS de los últimos
    /// <see cref="DIAS_ATRAS"/> días (nunca antes de la entrada en vigor) se apuntan en el registro de beneficios con la clave Portes y la
    /// referencia «Pedido N» (la misma que se usa a mano: lo apuntado a mano y lo automático del mismo pedido no se cuentan dos veces). El
    /// beneficio «Portes» de «Mi club» (<see cref="BeneficioPortesClub"/>) ya suma lo apuntado: no hay otra estrategia que lo lea, y las
    /// líneas de condonación no casan con el texto de la tienda de <c>SQL_PORTES</c>. Solo con el club vigente y el interruptor encendido.
    /// </summary>
    public class ReconocedorCondonacionPortesClub
    {
        public const int DIAS_ATRAS = 35;

        private readonly ILectorCondonacionesPortesClub lector;
        private readonly Func<ApunteBeneficioClub, ResultadoApunteRegistroClub> apuntar;
        private readonly ServicioClub servicio;

        public ReconocedorCondonacionPortesClub(ServicioClub servicio = null, ILectorCondonacionesPortesClub lector = null,
            Func<ApunteBeneficioClub, ResultadoApunteRegistroClub> apuntar = null)
        {
            this.servicio = servicio ?? new ServicioClub();
            this.lector = lector ?? new LectorCondonacionesPortesClubSql();
            this.apuntar = apuntar ?? RegistroBeneficiosClub.Apuntar;
        }

        public static string Referencia(string empresaClub, CondonacionPortesServida c) =>
            string.Equals(c.Empresa?.Trim(), empresaClub?.Trim(), StringComparison.OrdinalIgnoreCase)
                ? "Pedido " + c.Pedido.ToString(CultureInfo.InvariantCulture)
                : $"Pedido {c.Empresa?.Trim()}/{c.Pedido.ToString(CultureInfo.InvariantCulture)}";

        /// <summary>Pura: el apunte de una condonación servida (null si no se reconoce el nivel o no hay importe).</summary>
        public static ApunteBeneficioClub Apunte(string empresaClub, CondonacionPortesServida c, string titular)
        {
            NivelClub nivel = ReglaCondonacionPortesClub.NivelDeTexto(c?.Texto);
            if (c == null || nivel == NivelClub.Ninguno || c.Importe <= 0m || string.IsNullOrWhiteSpace(c.Cliente))
            {
                return null;
            }
            return new ApunteBeneficioClub
            {
                Empresa = empresaClub,
                Cliente = c.Cliente.Trim(),
                Titular = string.IsNullOrWhiteSpace(titular) ? c.Cliente.Trim() : titular.Trim(),
                Nivel = nivel.ToString(),
                Clave = ClavesBeneficioClub.PORTES,
                Fecha = c.Fecha == DateTime.MinValue ? DateTime.Today : c.Fecha,
                Importe = c.Importe,
                Detalle = $"Portes condonados por el club en el pedido {c.Pedido.ToString(CultureInfo.InvariantCulture)} (línea de condonación).",
                Origen = OrigenesBeneficioClub.AUTOMATICO,
                Referencia = Referencia(empresaClub, c),
                Pedido = c.Pedido,
                Usuario = ServicioClub.USUARIO_JOB
            };
        }

        public ResultadoReconocimientoPortesClub Reconocer(string empresa, DateTime hoy)
        {
            ParametrosClub p = servicio.Parametros(empresa);
            if (!ReglaVigenciaClub.Vigente(p, hoy))
            {
                return new ResultadoReconocimientoPortesClub { Mensaje = ReglaVigenciaClub.MotivoNoVigente(p, hoy) };
            }
            if (!p.CondonacionPortes)
            {
                return new ResultadoReconocimientoPortesClub { Mensaje = ReglaCondonacionPortesClub.MOTIVO_APAGADA };
            }
            DateTime desde = hoy.Date.AddDays(-DIAS_ATRAS);
            if (desde < p.FechaVigor.Date)
            {
                desde = p.FechaVigor.Date;
            }
            var resultado = new ResultadoReconocimientoPortesClub();
            foreach (CondonacionPortesServida c in lector.Leer(empresa, desde, hoy.Date.AddDays(1)) ?? new List<CondonacionPortesServida>())
            {
                resultado.Leidas++;
                ApunteBeneficioClub apunte = Apunte(empresa, c, servicio.TitularDe(empresa, c.Cliente));
                ResultadoApunteRegistroClub r = apunte == null ? null : apuntar(apunte);
                if (r?.Hecho == true)
                {
                    resultado.Apuntadas++;
                }
                else if (r?.YaEstaba == true)
                {
                    resultado.YaEstaban++;
                }
                else
                {
                    resultado.Fallidas++;
                }
            }
            resultado.Mensaje = $"{resultado.Leidas} pedido(s) con portes condonados: {resultado.Apuntadas} apuntado(s), {resultado.YaEstaban} ya estaban, {resultado.Fallidas} sin apuntar.";
            return resultado;
        }
    }
}
