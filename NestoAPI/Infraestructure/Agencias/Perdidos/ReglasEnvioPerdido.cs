using NestoAPI.Infrastructure;
using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace NestoAPI.Infraestructure.Agencias.Perdidos
{
    public static class SolucionesEnvioPerdido
    {
        public const string REPONER = "Reponer";
        public const string ABONAR = "Abonar";

        /// <summary>«reponer», « Abonar »… → la forma buena; null si no es ninguna.</summary>
        public static string Normalizar(string solucion)
        {
            string s = solucion?.Trim();
            if (string.Equals(s, REPONER, StringComparison.OrdinalIgnoreCase)) return REPONER;
            if (string.Equals(s, ABONAR, StringComparison.OrdinalIgnoreCase)) return ABONAR;
            return null;
        }
    }

    public static class EstadosEnvioPerdido
    {
        /// <summary>Repuesto: la nota de reposición está hecha y el coste en el gasto de la agencia. Las agencias no pagan (Carlos 17/12/26): no se reclama.</summary>
        public const string REGISTRADO = "Registrado";
        /// <summary>Apareció antes de reponer: nota borrada y coste deshecho.</summary>
        public const string ANULADA = "Anulada";
    }

    public static class AparicionesEnvioPerdido
    {
        public const string ANTES_DE_REPONER = "AntesDeReponer";
        public const string HA_VUELTO = "HaVuelto";
        public const string ENTREGADO = "Entregado";

        public static string Normalizar(string que)
        {
            string q = que?.Trim();
            foreach (string valido in new[] { ANTES_DE_REPONER, HA_VUELTO, ENTREGADO })
            {
                if (string.Equals(q, valido, StringComparison.OrdinalIgnoreCase))
                {
                    return valido;
                }
            }
            return null;
        }
    }

    public static class CodigosEnvioPerdido
    {
        public const string SIN_SCRIPT = "SIN_SCRIPT";
        public const string YA_REGISTRADO = "YA_REGISTRADO";
        public const string NO_REGISTRADO = "NO_REGISTRADO";
        public const string SIN_PEDIDO = "SIN_PEDIDO";
        public const string REPARTO_PROPIO = "REPARTO_PROPIO";
        public const string ESTADO_ENVIO = "ESTADO_ENVIO";
        public const string CON_REEMBOLSO = "CON_REEMBOLSO";
        public const string ABONAR_PENDIENTE = "ABONAR_PENDIENTE";
        public const string SIN_LINEAS = "SIN_LINEAS";
        public const string LINEAS_INVALIDAS = "LINEAS_INVALIDAS";
        public const string PETICION_INVALIDA = "PETICION_INVALIDA";
        public const string PASO_NO_PERMITIDO = "PASO_NO_PERMITIDO";
        public const string HA_VUELTO_PENDIENTE = "HA_VUELTO_PENDIENTE";
        public const string NOTA_EN_MARCHA = "NOTA_EN_MARCHA";
        public const string SIN_CUENTA = "SIN_CUENTA";
        public const string VARIAS_EMPRESAS = "VARIAS_EMPRESAS";
    }

    /// <summary>Lo que hace falta del envío para saber si se puede dar por perdido.</summary>
    public class SituacionEnvioPerdido
    {
        public int Envio { get; set; }
        public int? Pedido { get; set; }
        public int Agencia { get; set; }
        public short Estado { get; set; }
        public decimal Reembolso { get; set; }
        public bool HaVuelto { get; set; }
        public bool AbonoHecho { get; set; }
        public bool Registrado { get; set; }
    }

    /// <summary>Un «no se puede»: su código y su texto de usted.</summary>
    public class MotivoEnvioPerdido
    {
        public string Codigo { get; set; }
        public string Mensaje { get; set; }
    }

    /// <summary>Una línea del pedido que salió en el envío perdido, con lo que hace falta para reponerla y para el coste.</summary>
    public class LineaEnvioPerdidoLeida
    {
        public string Empresa { get; set; }
        public int Pedido { get; set; }
        public int NumeroOrden { get; set; }
        public byte? TipoLinea { get; set; }
        public string Producto { get; set; }
        public string Texto { get; set; }
        public int Cantidad { get; set; }
        public decimal Coste { get; set; }
        public decimal? PrecioMedio { get; set; }
        public string Grupo { get; set; }
        public string Almacen { get; set; }
        public string CentroCoste { get; set; }
        public string Departamento { get; set; }
        public string Delegacion { get; set; }
        public string FormaVenta { get; set; }
        public int? Disponible { get; set; }
    }

    /// <summary>Una línea elegida para reponer, con su cantidad.</summary>
    public class LineaAReponer
    {
        public LineaEnvioPerdidoLeida Linea { get; set; }
        public int Cantidad { get; set; }
        public decimal CosteUnitario => ReglasEnvioPerdido.CosteUnitario(Linea);
        public decimal CosteTotal => Math.Round(CosteUnitario * Cantidad, 2, MidpointRounding.AwayFromZero);
    }

    /// <summary>Un recibo de la factura del envío, tal como se lee.</summary>
    public class EfectoEnvioPerdidoLeido
    {
        public int Id { get; set; }
        public string Empresa { get; set; }
        public string TipoApunte { get; set; }
        public string Documento { get; set; }
        public string Efecto { get; set; }
        public decimal Importe { get; set; }
        public decimal ImportePdte { get; set; }
        public DateTime? Vencimiento { get; set; }
        public int? Remesa { get; set; }
        public string Estado { get; set; }
    }

    /// <summary>
    /// Envíos que pierde la agencia (Carlos 17/12/26). LA REGLA, pura: cuándo se puede dar un envío por perdido, qué líneas se reponen, el
    /// coste, el máximo legal, qué recibos se retienen, los asientos y los textos. Sin base de datos.
    /// </summary>
    public static class ReglasEnvioPerdido
    {
        private static readonly CultureInfo ES = CultureInfo.GetCultureInfo("es-ES");

        public const string TABLA = "EnviosAgenciaPerdidos";
        /// <summary>El Campo de EnviosHistoria de cada paso.</summary>
        public const string CAMPO_HISTORIA = "Perdido";
        public const string TABLA_RASTRO = "EnvioPerdido";
        public const string TABLA_RASTRO_EFECTO = "EnvioPerdidoEfecto";

        /// <summary>
        /// El comentario con el que empieza la etiqueta de la nota de reposición. Lo usa el pedido perfecto (#914) para no contarla como una
        /// entrega incompleta del pedido original: si se cambia, cambia también allí (va por esta constante).
        /// </summary>
        public const string PREFIJO_COMENTARIO = "REPOSICIÓN del envío ";

        /// <summary>
        /// El diario PROPIO de PreContabilidad de los asientos de lo perdido (Carlos 17/12/26: para controlar lo que se pierde por agencia), con la
        /// agencia y el envío en el concepto. Se contabiliza en la misma transacción en la que se inserta: nunca deja líneas a medias.
        /// </summary>
        public const string DIARIO = "_PerdAgen";

        /// <summary>
        /// 17/12/26: el diario de PRODUCTOS (DiariosProducto, lo da el script) de la entrada de stock cuando la caja perdida vuelve al almacén
        /// («Ha aparecido» › «Ha vuelto»). Propio y con el mismo nombre que el contable: no es _EntregFac (prdExtrProducto le da un trato
        /// especial a sus líneas de pedido), lleva NºTraspaso (fuera de la pérdida desconocida) y se contabiliza en el acto.
        /// </summary>
        public const string DIARIO_PRODUCTOS = "_PerdAgen";

        public const string PARAMETRO_CUENTA = "Agencias.CuentaPerdidas.";
        public const string CUENTA_POR_DEFECTO = "62400000";

        /// <summary>Lo que no se sabe de un centro de coste, delegación o departamento (los de las comisiones del TPV).</summary>
        public const string CENTRO_COSTE_POR_DEFECTO = "CA";
        public const string DELEGACION_POR_DEFECTO = "ALG";
        public const string DEPARTAMENTO_POR_DEFECTO = "ADM";

        private static readonly Dictionary<int, string> CUENTAS = new Dictionary<int, string>
        {
            // Numero de AgenciasTransporte (comprobado en la BD el 17/12/26): una agencia tiene un número por empresa
            [1] = "62400016",  // GLS (ASM) de la empresa 1
            [2] = "62400016",  // GLS de la 5
            [3] = "62400016",  // GLS de la 4
            [5] = "62400016",  // GLS de la 3
            [4] = "62400015",  // OnTime de la 1
            [6] = "62400015",  // OnTime de la 3
            [8] = "62400005",  // Correos Express de la 1
            [9] = "62400005",  // Correos Express de la 4
            [10] = "62400006", // Sending
            [12] = "62400019", // Innovatrans
            [13] = "62400020"  // CTT
        };

        public static string CuentaPorDefecto(int agencia) => CUENTAS.TryGetValue(agencia, out string cuenta) ? cuenta : CUENTA_POR_DEFECTO;

        /// <summary>La cuenta del parámetro si es una cuenta (8 dígitos); si no, la de siempre de la agencia.</summary>
        public static string CuentaGasto(string parametro, int agencia)
        {
            string p = parametro?.Trim();
            return !string.IsNullOrEmpty(p) && p.Length == 8 && p.All(char.IsDigit) ? p : CuentaPorDefecto(agencia);
        }

        /// <summary>Por qué no se puede dar por perdido (null si se puede).</summary>
        public static MotivoEnvioPerdido MotivoNoPuede(SituacionEnvioPerdido s)
        {
            if (s == null)
            {
                return null;
            }
            if (s.Registrado)
            {
                return Motivo(CodigosEnvioPerdido.YA_REGISTRADO, $"El envío {s.Envio} ya está dado por perdido.");
            }
            if (!s.Pedido.HasValue)
            {
                return Motivo(CodigosEnvioPerdido.SIN_PEDIDO, $"El envío {s.Envio} no tiene pedido: no se sabe qué hay que reponer.");
            }
            if (s.Agencia == Constantes.Agencias.AGENCIA_REPARTO_PROPIO)
            {
                return Motivo(CodigosEnvioPerdido.REPARTO_PROPIO, $"El envío {s.Envio} es de nuestro reparto propio: no lo pierde una agencia. " +
                    "Busque sus bultos (furgoneta y almacén) o, si de verdad no aparece, hable con Dirección.");
            }
            if (s.Estado < Constantes.Agencias.ESTADO_TRAMITADO)
            {
                return Motivo(CodigosEnvioPerdido.ESTADO_ENVIO, $"El envío {s.Envio} todavía no ha salido: no se puede haber perdido.");
            }
            if (s.Estado == Constantes.Agencias.ESTADO_ENTREGADO)
            {
                return Motivo(CodigosEnvioPerdido.ESTADO_ENVIO, $"La agencia dice que el envío {s.Envio} está entregado: no se puede dar por perdido. " +
                    "Si el cliente dice que no lo tiene, pida a la agencia la prueba de entrega.");
            }
            if (s.Estado == Constantes.Agencias.ESTADO_DEVUELTO)
            {
                return Motivo(CodigosEnvioPerdido.ESTADO_ENVIO, $"El envío {s.Envio} está devuelto: la mercancía vuelve. Decida en Agencias › Devueltos si se reenvía o se abona.");
            }
            if (s.HaVuelto)
            {
                return Motivo(CodigosEnvioPerdido.ESTADO_ENVIO, $"La caja del envío {s.Envio} ya ha vuelto al almacén: no está perdido.");
            }
            if (s.AbonoHecho)
            {
                return Motivo(CodigosEnvioPerdido.ESTADO_ENVIO, $"El envío {s.Envio} ya está abonado en el circuito de devoluciones.");
            }
            if (s.Reembolso != 0)
            {
                return Motivo(CodigosEnvioPerdido.CON_REEMBOLSO, $"El envío {s.Envio} lleva un reembolso de {s.Reembolso.ToString("N2", ES)} €. " +
                    "Todavía no se puede dar por perdido desde aquí: habría que cobrarlo en la reposición y deshacer el del envío perdido sin " +
                    "apuntarlo dos veces, y eso no tiene aún un camino probado. Hable con Administración.");
            }
            return null;
        }

        private static MotivoEnvioPerdido Motivo(string codigo, string mensaje) => new MotivoEnvioPerdido { Codigo = codigo, Mensaje = mensaje };

        /// <summary>Solo las líneas de producto (sin portes, cuentas ni textos), con cantidad.</summary>
        public static List<LineaEnvioPerdidoLeida> LineasDeProducto(IEnumerable<LineaEnvioPerdidoLeida> lineas)
            => (lineas ?? Enumerable.Empty<LineaEnvioPerdidoLeida>())
                .Where(l => l != null && l.TipoLinea == Constantes.TiposLineaVenta.PRODUCTO && l.Cantidad > 0 && !string.IsNullOrWhiteSpace(l.Producto))
                .OrderBy(l => l.NumeroOrden)
                .ToList();

        /// <summary>
        /// Las que se reponen: sin petición, todas enteras; con ella, las pedidas con su cantidad (1..la que salió). Error con el motivo si
        /// alguna no es del envío o la cantidad no cabe.
        /// </summary>
        public static List<LineaAReponer> Elegir(IReadOnlyList<LineaEnvioPerdidoLeida> delEnvio, IEnumerable<EnvioPerdidoLineaPeticionDTO> pedidas, out string error)
        {
            error = null;
            List<EnvioPerdidoLineaPeticionDTO> lista = pedidas?.Where(p => p != null).ToList();
            if (lista == null || lista.Count == 0)
            {
                return delEnvio.Select(l => new LineaAReponer { Linea = l, Cantidad = l.Cantidad }).ToList();
            }
            var resultado = new List<LineaAReponer>();
            foreach (IGrouping<int, EnvioPerdidoLineaPeticionDTO> grupo in lista.GroupBy(p => p.NumeroOrden))
            {
                LineaEnvioPerdidoLeida linea = delEnvio.FirstOrDefault(l => l.NumeroOrden == grupo.Key);
                if (linea == null)
                {
                    error = $"La línea {grupo.Key} no es de este envío (o no es un producto).";
                    return null;
                }
                int cantidad = grupo.Sum(p => p.Cantidad);
                if (cantidad <= 0 || cantidad > linea.Cantidad)
                {
                    error = $"De la línea {grupo.Key} ({linea.Producto?.Trim()}) salieron {linea.Cantidad} unidades: no se pueden reponer {cantidad}.";
                    return null;
                }
                resultado.Add(new LineaAReponer { Linea = linea, Cantidad = cantidad });
            }
            return resultado.OrderBy(r => r.Linea.NumeroOrden).ToList();
        }

        /// <summary>El de la línea; si es 0, el precio medio de la ficha.</summary>
        public static decimal CosteUnitario(LineaEnvioPerdidoLeida l)
            => l == null ? 0m : l.Coste > 0 ? l.Coste : Math.Max(0m, l.PrecioMedio ?? 0m);

        public static decimal Coste(IEnumerable<LineaAReponer> lineas)
            => (lineas ?? Enumerable.Empty<LineaAReponer>()).Sum(l => l.CosteTotal);

        /// <summary>Un recibo que se puede retener: cartera, pendiente, sin remesa y en estado normal.</summary>
        public static bool EsRetenible(EfectoEnvioPerdidoLeido e)
            => e != null && e.TipoApunte?.Trim() == Constantes.TiposExtractoCliente.CARTERA && e.ImportePdte != 0 && !e.Remesa.HasValue
                && (string.IsNullOrWhiteSpace(e.Estado) || e.Estado.Trim() == Constantes.ExtractosCliente.Estados.NORMAL);

        /// <summary>Los recibos retenibles y los avisos de los que no (remesados, cobrados, ya retenidos o con otro estado).</summary>
        public static List<EfectoEnvioPerdidoLeido> Retenibles(IEnumerable<EfectoEnvioPerdidoLeido> efectos, List<string> avisos)
        {
            var retenibles = new List<EfectoEnvioPerdidoLeido>();
            foreach (EfectoEnvioPerdidoLeido e in (efectos ?? Enumerable.Empty<EfectoEnvioPerdidoLeido>())
                .Where(x => x != null && x.TipoApunte?.Trim() == Constantes.TiposExtractoCliente.CARTERA))
            {
                string recibo = $"El recibo {e.Efecto?.Trim()} de la factura {e.Documento?.Trim()}";
                if (EsRetenible(e))
                {
                    retenibles.Add(e);
                }
                else if (e.ImportePdte != 0 && e.Remesa.HasValue)
                {
                    avisos?.Add($"{recibo} ya está en la remesa {e.Remesa}: no se puede retener. Si hay que devolverlo, avise a Administración.");
                }
                else if (e.ImportePdte == 0)
                {
                    avisos?.Add($"{recibo} ya está cobrado: no hay nada que retener.");
                }
                else
                {
                    avisos?.Add($"{recibo} está en estado {e.Estado?.Trim()}: se deja como está.");
                }
            }
            return retenibles;
        }

        public static string AvisoFacturaConOtrosPedidos(string factura, IEnumerable<int> otros)
            => $"La factura {factura} lleva también otros pedidos ({string.Join(", ", otros)}): no se retiene su recibo. Si hace falta, retenga a mano la parte de este pedido.";

        public static EnvioPerdidoEfectoDTO Dto(EfectoEnvioPerdidoLeido e) => new EnvioPerdidoEfectoDTO
        {
            Documento = e.Documento?.Trim(),
            Efecto = e.Efecto?.Trim(),
            Importe = e.ImportePdte,
            Vencimiento = e.Vencimiento
        };

        public static EnvioPerdidoEfectoDTO Dto(EfectoRetenidoPerdido e) => new EnvioPerdidoEfectoDTO
        {
            Documento = e.Documento,
            Efecto = e.Efecto,
            Importe = e.Importe,
            Vencimiento = e.Vencimiento
        };

        public static EfectoRetenidoPerdido Retenido(EfectoEnvioPerdidoLeido e) => new EfectoRetenidoPerdido
        {
            Id = e.Id,
            Empresa = e.Empresa?.Trim(),
            Documento = e.Documento?.Trim(),
            Efecto = e.Efecto?.Trim(),
            Importe = e.ImportePdte,
            Vencimiento = e.Vencimiento,
            EstadoAnterior = string.IsNullOrWhiteSpace(e.Estado) ? null : e.Estado.Trim()
        };

        // ---------------------------------------------------------------- transiciones

        public static bool PuedeAparecer(EnvioPerdidoDTO r) => r != null && r.Estado != EstadosEnvioPerdido.ANULADA && string.IsNullOrEmpty(r.Aparecido);

        public const string MENSAJE_HA_VUELTO_SIN_SCRIPT = "Para apuntar que la caja ha vuelto falta el diario de productos _PerdAgen (Scripts/EnviosAgenciaPerdidos.sql).";

        /// <summary>
        /// «Ha vuelto» (17/12/26): la caja perdida vuelve ENTERA al almacén. Se puede si aún no ha aparecido ni está anulado y está el diario de
        /// productos. Null = se puede; si no, el motivo de usted.
        /// </summary>
        public static string MotivoNoPuedeHaVuelto(EnvioPerdidoDTO r, bool diarioProductos)
        {
            if (r == null)
            {
                return "El envío no está dado por perdido.";
            }
            if (!PuedeAparecer(r))
            {
                return $"El envío perdido {r.Envio} ya tiene apuntado que ha aparecido o está anulado.";
            }
            return diarioProductos ? null : MENSAJE_HA_VUELTO_SIN_SCRIPT;
        }

        /// <summary>
        /// «Ha vuelto» es la caja entera: sin <paramref name="pedidas"/>, todas; con ellas, tienen que ser exactamente las del registro y sus
        /// cantidades. Una caja que vuelve a medias cambia el coste y el KPI de la agencia: no se apunta desde aquí. Null si vale.
        /// </summary>
        public static string ErrorLineasHaVuelto(EnvioPerdidoDTO r, IEnumerable<EnvioPerdidoLineaPeticionDTO> pedidas)
        {
            List<EnvioPerdidoLineaPeticionDTO> lista = (pedidas ?? Enumerable.Empty<EnvioPerdidoLineaPeticionDTO>()).Where(p => p != null).ToList();
            if (lista.Count == 0)
            {
                return null;
            }
            Dictionary<int, int> registradas = (r?.Lineas ?? new List<LineaPerdida>()).GroupBy(l => l.NumeroOrden).ToDictionary(g => g.Key, g => g.Sum(l => l.Cantidad));
            Dictionary<int, int> pedidasPorLinea = lista.GroupBy(p => p.NumeroOrden).ToDictionary(g => g.Key, g => g.Sum(p => p.Cantidad));
            bool iguales = registradas.Count == pedidasPorLinea.Count
                && registradas.All(kv => pedidasPorLinea.TryGetValue(kv.Key, out int c) && c == kv.Value);
            return iguales ? null : "Solo se puede apuntar que ha vuelto la caja ENTERA (todas sus líneas y unidades). Si ha vuelto a medias, " +
                "hable con Administración: el coste de lo que falta sigue siendo de la agencia.";
        }

        /// <summary>El texto de la entrada de stock (ExtractoProducto, 50 caracteres): con el envío y la agencia.</summary>
        public static string TextoEntradaHaVuelto(int envio, string agencia)
            => Recortar($"Vuelve envío {envio} perdido por {agencia}", 50);

        // ---------------------------------------------------------------- textos

        public static string NombreAgencia(string nombre, int agencia)
            => string.IsNullOrWhiteSpace(nombre) ? $"la agencia {agencia}" : nombre.Trim();

        public static string ComentarioNota(int envio, string agencia, int pedido)
            => $"{PREFIJO_COMENTARIO}{envio} perdido por {agencia} (pedido {pedido})";

        public static string TextoAvisoVendedor(string agencia, int pedido, string nombreCliente, int nota)
            => $"{agencia} ha perdido el envío del pedido {pedido} de {nombreCliente?.Trim()}. Se lo volvemos a mandar en la nota {nota}; no tiene que hacer nada.";

        /// <summary>«Perdido GLS envío 252192 ped 933411»: la agencia y el envío en el concepto del diario propio.</summary>
        public static string Concepto(string que, string agencia, int envio, int pedido)
            => Recortar($"{que} {agencia} envío {envio} ped {pedido}", 50);

        /// <summary>
        /// El texto de la baja de stock (_EntregFac) de la nota de reposición: con la agencia y el envío. Null si la nota no es una reposición
        /// (se deja el de siempre). El diario de productos NO cambia: _EntregFac lo tratan aparte prdExtrProducto, los invariantes y la guardia
        /// de las notas a medias.
        /// </summary>
        public static string TextoBajaStockNota(string comentariosNota)
        {
            string c = comentariosNota?.Trim();
            int inicio = string.IsNullOrEmpty(c) ? -1 : c.IndexOf(PREFIJO_COMENTARIO, StringComparison.Ordinal);
            if (inicio < 0)
            {
                return null;
            }
            // «…comentario del original…\r\nREPOSICIÓN del envío N perdido por GLS (pedido P)\r\n…» → «Reposición envío N perdido por GLS»
            string resto = c.Substring(inicio + PREFIJO_COMENTARIO.Length);
            int salto = resto.IndexOfAny(new[] { '\r', '\n' });
            if (salto >= 0)
            {
                resto = resto.Substring(0, salto);
            }
            int parentesis = resto.IndexOf(" (pedido", StringComparison.Ordinal);
            return Recortar("Reposición envío " + (parentesis > 0 ? resto.Substring(0, parentesis) : resto), 50);
        }

        public static string Recortar(string texto, int largo)
        {
            if (texto == null)
            {
                return null;
            }
            string t = texto.Trim();
            return t.Length <= largo ? t : t.Substring(0, largo);
        }

        // ---------------------------------------------------------------- asientos

        /// <summary>Datos comunes de un asiento.</summary>
        public class CabeceraAsiento
        {
            public string Empresa { get; set; }
            public int Envio { get; set; }
            public int Pedido { get; set; }
            public string NombreAgencia { get; set; }
            public string Usuario { get; set; }
            public DateTime Hoy { get; set; }
        }

        /// <summary>
        /// El coste de lo perdido: Debe la cuenta de gasto de la agencia (con el centro de coste, la delegación y el departamento de la primera
        /// línea, o los de por defecto) / Haber la variación de existencias del grupo de cada producto (<paramref name="cuentaVariacion"/>: grupo →
        /// cuenta). Con <paramref name="deshacer"/>, al revés. Sin coste, sin líneas. Error si falta la cuenta de algún grupo.
        /// </summary>
        public static List<PreContabilidad> AsientoCoste(CabeceraAsiento c, string cuentaGasto, IEnumerable<LineaAReponer> lineas,
            IReadOnlyDictionary<string, string> cuentaVariacion, bool deshacer, out string error)
        {
            error = null;
            var asiento = new List<PreContabilidad>();
            List<LineaAReponer> conCoste = (lineas ?? Enumerable.Empty<LineaAReponer>()).Where(l => l.CosteTotal != 0).ToList();
            if (conCoste.Count == 0)
            {
                return asiento;
            }
            string concepto = Concepto(deshacer ? "Aparecido" : "Perdido", c.NombreAgencia, c.Envio, c.Pedido);
            LineaEnvioPerdidoLeida primera = conCoste[0].Linea;
            decimal total = conCoste.Sum(l => l.CosteTotal);
            asiento.Add(Linea(c, cuentaGasto, concepto, deshacer ? 0m : total, deshacer ? total : 0m, primera, conCentroCoste: true));
            foreach (IGrouping<string, LineaAReponer> grupo in conCoste.GroupBy(l => l.Linea.Grupo?.Trim() ?? string.Empty))
            {
                if (cuentaVariacion == null || !cuentaVariacion.TryGetValue(grupo.Key, out string cuenta) || string.IsNullOrWhiteSpace(cuenta))
                {
                    error = $"El grupo «{grupo.Key}» no tiene cuenta de variación de existencias (GruposProducto.CtaVariación): no se puede apuntar el coste.";
                    return null;
                }
                decimal importe = grupo.Sum(l => l.CosteTotal);
                asiento.Add(Linea(c, cuenta.Trim(), concepto, deshacer ? importe : 0m, deshacer ? 0m : importe, grupo.First().Linea, conCentroCoste: false));
            }
            return asiento;
        }

        private static PreContabilidad Linea(CabeceraAsiento c, string cuenta, string concepto, decimal debe, decimal haber, LineaEnvioPerdidoLeida referencia,
            bool conCentroCoste)
        {
            return new PreContabilidad
            {
                Empresa = c.Empresa,
                Diario = DIARIO,
                Asiento = 1,
                Asiento_Automático = true,
                Fecha = c.Hoy.Date,
                FechaVto = c.Hoy.Date,
                TipoCuenta = Constantes.Contabilidad.TiposCuenta.CUENTA_CONTABLE,
                TipoApunte = Constantes.TiposExtractoCliente.SIN_ESPECIFICAR,
                Nº_Cuenta = cuenta,
                Concepto = concepto,
                Nº_Documento = Recortar(c.Envio.ToString(CultureInfo.InvariantCulture), 10),
                Debe = debe,
                Haber = haber,
                CentroCoste = conCentroCoste ? Valor(referencia?.CentroCoste, CENTRO_COSTE_POR_DEFECTO) : null,
                Departamento = conCentroCoste ? Valor(referencia?.Departamento, DEPARTAMENTO_POR_DEFECTO) : null,
                Delegación = Valor(referencia?.Delegacion, DELEGACION_POR_DEFECTO),
                FormaVenta = referencia?.FormaVenta?.Trim(),
                Origen = c.Empresa,
                Usuario = c.Usuario,
                Fecha_Modificación = DateTime.Now
            };
        }

        private static string Valor(string valor, string porDefecto) => string.IsNullOrWhiteSpace(valor) ? porDefecto : valor.Trim();

        /// <summary>«Pendiente de salir», «En el envío N (tramitado)», «Entregada el 17/12/26», «Anulada».</summary>
        public static string EstadoReposicion(EnvioPerdidoDTO r, bool notaExiste, int? envioReposicion, short? estadoEnvio, DateTime? fechaEntrega)
        {
            if (r == null || !r.NotaReposicion.HasValue)
            {
                return r?.Estado == EstadosEnvioPerdido.ANULADA ? "Anulada" : "Sin reposición";
            }
            if (!notaExiste)
            {
                return "Anulada";
            }
            if (!envioReposicion.HasValue)
            {
                return "Pendiente de salir";
            }
            switch (estadoEnvio)
            {
                case Constantes.Agencias.ESTADO_ENTREGADO:
                case Constantes.Agencias.ESTADO_CERRADO_A_MANO:
                    return fechaEntrega.HasValue ? $"Entregada el {fechaEntrega.Value.ToString("dd/MM/yy", ES)}" : "Entregada";
                case Constantes.Agencias.ESTADO_INCIDENTADO:
                    return $"Incidentada (envío {envioReposicion})";
                case Constantes.Agencias.ESTADO_DEVUELTO:
                    return $"Devuelta (envío {envioReposicion})";
                case Constantes.Agencias.ESTADO_TRAMITADO:
                    return $"En camino (envío {envioReposicion})";
                default:
                    return $"Preparando el envío {envioReposicion}";
            }
        }

        /// <summary>La reposición ya no espera nada: entregada (o cerrada a mano), o sin nota (anulada o borrada). Fuera de «soloAbiertos».</summary>
        public static bool ReposicionTerminada(EnvioPerdidoDTO r, bool notaExiste, short? estadoEnvioReposicion)
            => r == null || r.Estado == EstadosEnvioPerdido.ANULADA || !r.NotaReposicion.HasValue || !notaExiste
                || estadoEnvioReposicion == Constantes.Agencias.ESTADO_ENTREGADO || estadoEnvioReposicion == Constantes.Agencias.ESTADO_CERRADO_A_MANO;

        // ---------------------------------------------------------------- quién ve el coste

        /// <summary>
        /// LA regla de quién ve el coste de lo perdido (Carlos 17/12/26): Dirección, Informática y Compras; nadie más (Alfredo y Aida no). Se
        /// contabiliza igual; el asiento está en la contabilidad. Lo decide el servidor: a los demás, todos los importes de coste a null. Vale
        /// para la preparación, el registro, las listas, los productos por agencia y el KPI en euros.
        /// </summary>
        public static bool VeCoste(System.Security.Principal.IPrincipal usuario)
            => usuario != null && (Novedades.ReglasPerfilesNovedades.EsDireccionOInformatica(usuario)
                || usuario.IsInRoleSinDominio(Constantes.GruposSeguridad.COMPRAS));

        public static EnvioPerdidoDTO Ocultar(EnvioPerdidoDTO r, bool veCoste)
        {
            if (r == null)
            {
                return null;
            }
            r.VeCoste = veCoste;
            if (!veCoste)
            {
                r.Coste = null;
                foreach (LineaPerdida l in r.Lineas ?? new List<LineaPerdida>())
                {
                    l.CosteUnitario = null;
                }
            }
            return r;
        }

        public static EnvioPerdidoPreparacionDTO Ocultar(EnvioPerdidoPreparacionDTO p, bool veCoste)
        {
            if (p == null)
            {
                return null;
            }
            p.VeCoste = veCoste;
            if (!veCoste)
            {
                p.Coste = null;
                foreach (EnvioPerdidoLineaDTO l in p.Lineas ?? new List<EnvioPerdidoLineaDTO>())
                {
                    l.Coste = null;
                }
            }
            Ocultar(p.Registro, veCoste);
            return p;
        }

        public static EnvioPerdidoResultadoDTO Ocultar(EnvioPerdidoResultadoDTO r, bool veCoste)
        {
            if (r == null)
            {
                return null;
            }
            r.VeCoste = veCoste;
            if (!veCoste)
            {
                r.Coste = null;
            }
            Ocultar(r.Registro, veCoste);
            return r;
        }

        public static List<EnvioPerdidoProductoDTO> Ocultar(List<EnvioPerdidoProductoDTO> filas, bool veCoste)
        {
            if (!veCoste)
            {
                foreach (EnvioPerdidoProductoDTO f in filas ?? new List<EnvioPerdidoProductoDTO>())
                {
                    f.Coste = null;
                }
            }
            return filas;
        }

        // ---------------------------------------------------------------- control de productos por agencia

        /// <summary>
        /// Lo perdido por agencia y producto, de las filas (sin las anuladas: apareció antes de reponer). Nombre del producto con
        /// <paramref name="nombres"/>. Ordenado por agencia y por coste de mayor a menor.
        /// </summary>
        public static List<EnvioPerdidoProductoDTO> ProductosPorAgencia(IEnumerable<EnvioPerdidoDTO> filas, Func<int, string> nombreAgencia,
            IReadOnlyDictionary<string, string> nombres)
        {
            return (filas ?? Enumerable.Empty<EnvioPerdidoDTO>())
                .Where(f => f != null && f.Estado != EstadosEnvioPerdido.ANULADA)
                .SelectMany(f => (f.Lineas ?? new List<LineaPerdida>()).Select(l => new { f.Agencia, f.Envio, Linea = l }))
                .Where(x => !string.IsNullOrWhiteSpace(x.Linea.Producto))
                .GroupBy(x => new { x.Agencia, Producto = x.Linea.Producto.Trim() })
                .Select(g => new EnvioPerdidoProductoDTO
                {
                    Agencia = g.Key.Agencia,
                    NombreAgencia = NombreAgencia(nombreAgencia?.Invoke(g.Key.Agencia), g.Key.Agencia),
                    Producto = g.Key.Producto,
                    Nombre = nombres != null && nombres.TryGetValue(g.Key.Producto, out string n) ? n?.Trim() : null,
                    Unidades = g.Sum(x => x.Linea.Cantidad),
                    Envios = g.Select(x => x.Envio).Distinct().Count(),
                    Coste = Math.Round(g.Sum(x => (x.Linea.CosteUnitario ?? 0m) * x.Linea.Cantidad), 2, MidpointRounding.AwayFromZero)
                })
                .OrderBy(p => p.NombreAgencia).ThenByDescending(p => p.Coste).ThenBy(p => p.Producto)
                .ToList();
        }

        /// <summary>Los recibos se devuelven cuando la reposición se ha entregado (o cerrado a mano) o la nota ya no existe.</summary>
        public static bool TocaLiberar(EnvioPerdidoDTO r, bool notaExiste, short? estadoEnvioReposicion)
            => r != null && r.EfectosRetenidos != null && r.EfectosRetenidos.Count > 0 && !r.EfectosLiberados.HasValue
                && (!r.NotaReposicion.HasValue || !notaExiste
                    || estadoEnvioReposicion == Constantes.Agencias.ESTADO_ENTREGADO
                    || estadoEnvioReposicion == Constantes.Agencias.ESTADO_CERRADO_A_MANO);
    }

    /// <summary>
    /// Envíos perdidos (17/12/26): la propuesta de envío de la nota de reposición no va por la agencia que perdió el original si hay otra
    /// posible. «La misma» es el mismo número o el mismo nombre (GLS de la empresa 1 y de la espejo).
    /// </summary>
    public static class ReglaAgenciaReposicion
    {
        public static bool MismaAgencia(int agencia, int perdio, Func<int, string> nombre)
        {
            if (agencia == perdio)
            {
                return true;
            }
            string a = nombre?.Invoke(agencia);
            string p = nombre?.Invoke(perdio);
            return !string.IsNullOrWhiteSpace(a) && string.Equals(a.Trim(), p?.Trim(), StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>La primera del ranking (de más barata a más cara) que no sea la que lo perdió, o null si no hay otra.</summary>
        public static int? Otra(int perdio, IEnumerable<int> ranking, Func<int, string> nombre)
        {
            foreach (int agencia in ranking ?? Enumerable.Empty<int>())
            {
                if (agencia > 0 && !MismaAgencia(agencia, perdio, nombre))
                {
                    return agencia;
                }
            }
            return null;
        }

        public static string Aviso(string agenciaPerdio, string otra)
            => otra != null
                ? $"Es la reposición de un envío que perdió {agenciaPerdio}: se propone {otra} (la más barata de las demás)."
                : $"Es la reposición de un envío que perdió {agenciaPerdio}, pero no hay otra agencia para este destino: se propone la misma.";
    }
}
