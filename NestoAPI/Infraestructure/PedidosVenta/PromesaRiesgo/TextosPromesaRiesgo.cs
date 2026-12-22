using NestoAPI.Models;
using NestoAPI.Models.PedidosVenta;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace NestoAPI.Infraestructure.PedidosVenta
{
    /// <summary>Lo que hace falta de un riesgo para avisar (la fila más el cliente y sus comerciales).</summary>
    public class AvisoPromesaRiesgo
    {
        public RiesgoPromesa Riesgo { get; set; }
        public string Cliente { get; set; }
        public string NombreCliente { get; set; }
        /// <summary>Nombres de los comerciales del pedido (para el correo).</summary>
        public string Comerciales { get; set; }
        /// <summary>True si es un riesgo que ya se avisó y ha empeorado.</summary>
        public bool Empeora { get; set; }
        /// <summary>Carlos (18/11/26): la buena noticia de un pedido ya avisado al que le ha llegado lo que faltaba (el Motivo ya lo dice).</summary>
        public bool YaLlego { get; set; }
    }

    /// <summary>
    /// NestoAPI#693: los textos, puros y de usted. Carlos (18/11/26): una o dos líneas por pedido con QUÉ FALTA (resumido), CUÁNDO LLEGA
    /// y CUÁNDO SALE; nada de lo que sí está en Algete. «Faltan 45949 JABON CARBON ACTIVO y 5 productos más (50 uds.): llegan el miércoles 18/11 del
    /// proveedor. Sale el jueves 19/11 (aproximado). Va todo junto.» Sale del desglose del motor de #606
    /// (<see cref="FechaEntregaAgenciaDTO.Desglose"/>); la certeza en una palabra (<see cref="TextosCertezaFechaEntrega.CalificativoCorto"/>).
    /// </summary>
    public static class TextosPromesaRiesgo
    {
        public const string TIPO_NOTIFICACION = "PromesaEnRiesgo";
        /// <summary>Sin culpables y sin saber qué faltaba.</summary>
        public const string TODO_EN_ALGETE = "Ya está todo en Algete: sale en el próximo picking.";
        /// <summary>Largo máximo del nombre del producto en la frase (se corta por palabra).</summary>
        public const int LARGO_NOMBRE = 30;
        private static readonly CultureInfo castellano = new CultureInfo("es-ES");

        /// <summary>«jueves 22/10/2026» o «sin fecha».</summary>
        public static string Fecha(DateTime? fecha) => fecha.HasValue ? GestorPresupuestos.DiaCorreo(fecha.Value.Date) : "sin fecha";

        /// <summary>
        /// «jueves 19/11» o, de otro año, «viernes 08/01/2027». Nunca «hoy» ni «mañana» (Carlos, 18/11/26): la frase se guarda y se lee
        /// días después en el listado de Nesto. <paramref name="hoy"/> solo decide si va el año.
        /// </summary>
        public static string DiaCorto(DateTime dia, DateTime hoy) => $"{castellano.DateTimeFormat.GetDayName(dia.DayOfWeek)} {Numeros(dia, hoy)}";

        /// <summary>«el jueves 19/11» o, de otro año, «el viernes 08/01/2027».</summary>
        public static string ElDia(DateTime dia, DateTime hoy) => "el " + DiaCorto(dia, hoy);

        private static string Numeros(DateTime dia, DateTime hoy) =>
            dia.Year == hoy.Year ? dia.ToString("dd/MM", CultureInfo.InvariantCulture) : dia.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);

        /// <summary>El nombre recortado a <see cref="LARGO_NOMBRE"/> letras por palabra («JABON CARBON ACTIVO DETOXIFICANTE» → «JABON CARBON ACTIVO»).</summary>
        public static string NombreCorto(string nombre)
        {
            string limpio = nombre?.Trim();
            if (string.IsNullOrEmpty(limpio) || limpio.Length <= LARGO_NOMBRE)
            {
                return limpio;
            }
            string corte = limpio.Substring(0, LARGO_NOMBRE + 1);
            int espacio = corte.LastIndexOf(' ');
            return (espacio > 0 ? corte.Substring(0, espacio) : limpio.Substring(0, LARGO_NOMBRE)).Trim();
        }

        /// <summary>Las partidas que no llegan a la prometida (sin fecha, o que salen después).</summary>
        public static List<PartidaFechaEntregaAgenciaDTO> PartidasQueFallan(DateTime prometida, FechaEntregaAgenciaDTO calculo)
        {
            return (calculo?.Desglose ?? new List<PartidaFechaEntregaAgenciaDTO>())
                .Where(p => p != null && (!p.PuedeSalirEl.HasValue || p.PuedeSalirEl.Value.Date > prometida.Date))
                .ToList();
        }

        /// <summary>
        /// Los culpables: lo que NO está listo en Algete (tienda, de camino, proveedor, sin stock, kit), sale después de la prometida y
        /// RETIENE la salida del pedido (<see cref="RetieneLaSalida"/>). En «Todo junto», con la prometida pasada, hasta lo de Algete «sale
        /// después»: eso no es culpa de nadie (Carlos, 23/10/26). Pedido 932041 (03/12/26): en un pedido que no va todo junto, lo que sale
        /// más tarde por su cuenta (después de la fecha que da el motor) no es culpable: no la retrasa.
        /// </summary>
        public static List<PartidaFechaEntregaAgenciaDTO> Culpables(DateTime prometida, FechaEntregaAgenciaDTO calculo) =>
            PartidasQueFallan(prometida, calculo).Where(p => !EstaListaEnAlgete(p) && RetieneLaSalida(p, calculo)).ToList();

        /// <summary>
        /// Pedido 932041 (03/12/26): lo que no está listo en Algete y sale después de la prometida, pero NO retiene la salida del pedido:
        /// saldrá más tarde, aparte (solo en los pedidos que no van todo junto). Se dice aparte en <see cref="Motivo"/>; no es culpable.
        /// </summary>
        public static List<PartidaFechaEntregaAgenciaDTO> VanAparte(DateTime prometida, FechaEntregaAgenciaDTO calculo) =>
            PartidasQueFallan(prometida, calculo).Where(p => !EstaListaEnAlgete(p) && !RetieneLaSalida(p, calculo)).ToList();

        /// <summary>
        /// Pedido 932041 (Carlos, 03/12/26): si la partida retiene la fecha de salida que da el motor (<see cref="FechaEntregaAgenciaDTO.FechaEntregaAgencia"/>).
        /// En «Todo junto» (y modo 6), la fecha es la de la entrega completa: todo la retiene, como siempre. En el resto la fecha es la de la
        /// PRIMERA entrega: la retiene lo que sale ese día o antes (lo que el motor esperó para sacarla, p. ej. lo de las tiendas en el modo
        /// «Tras reponer de tiendas»); lo que sale después, o sin fecha, va en otra entrega y no la retrasa. Sin fecha en el pedido, todo la
        /// retiene (no se sabe cuál).
        /// </summary>
        public static bool RetieneLaSalida(PartidaFechaEntregaAgenciaDTO partida, FechaEntregaAgenciaDTO calculo)
        {
            DateTime? fecha = calculo?.FechaEntregaAgencia?.Date;
            if (partida == null || !fecha.HasValue || calculo.Aplica == FechaEntregaAgenciaDTO.APLICA_COMPLETA)
            {
                return true;
            }
            return partida.PuedeSalirEl.HasValue && partida.PuedeSalirEl.Value.Date <= fecha.Value;
        }

        /// <summary>
        /// Sugerencia 1340: un pedido en modo 6 que llega tarde porque lo pendiente del cliente con lo que se junta sale después de la
        /// prometida (o sin fecha). Tiene culpable (lo que espera lo pendiente): se avisa en el acto, no se observa.
        /// </summary>
        public static bool LoRetrasaLoPendienteDelCliente(DateTime prometida, FechaEntregaAgenciaDTO calculo)
        {
            JuntoConPendienteFechaDTO junto = calculo?.JuntoConPendiente;
            return junto != null && junto.LoRetrasaLoPendiente && (!junto.Fecha.HasValue || junto.Fecha.Value.Date > prometida.Date);
        }

        /// <summary>
        /// Sugerencia 1340: «Va junto con la nota de entrega 929701, que espera el 45238 CONJUNTO DUPLO STARPIL BASIC: sale el lunes 30/11
        /// (aproximado).» Sin fecha: «… y todavía no tiene fecha.»
        /// </summary>
        public static string MotivoJuntoConPendiente(FechaEntregaAgenciaDTO calculo, DateTime hoy)
        {
            JuntoConPendienteFechaDTO junto = calculo?.JuntoConPendiente;
            if (junto == null)
            {
                return null;
            }
            string producto = string.IsNullOrWhiteSpace(junto.Producto) ? null
                : string.IsNullOrWhiteSpace(junto.NombreProducto) ? junto.Producto.Trim() : $"{junto.Producto.Trim()} {NombreCorto(junto.NombreProducto)}";
            string que = producto == null ? "que espera a que llegue lo que le falta" : $"que espera el {producto}";
            if (!junto.Fecha.HasValue)
            {
                return $"Va junto con {junto.DocumentoQueRetrasa ?? junto.Documentos}, {que} y todavía no tiene fecha.";
            }
            string certeza = TextosCertezaFechaEntrega.CalificativoCorto(junto.Certeza);
            return $"Va junto con {junto.DocumentoQueRetrasa ?? junto.Documentos}, {que}: sale {ElDia(junto.Fecha.Value, hoy)}" +
                (certeza == null ? "." : $" ({certeza}).");
        }

        /// <summary>El pedido tiene fecha de entrega posterior (la frase del motor «Tiene fecha de entrega el …»).</summary>
        public static bool TieneFechaEntregaPosterior(FechaEntregaAgenciaDTO calculo) => FraseDelMotor(calculo?.Motivo?.Trim(), "Tiene fecha de entrega") != null;

        /// <summary>Lo que falta ahora, con el nombre recortado (para la causa original).</summary>
        public static List<FaltaPromesaRiesgo> Faltas(DateTime prometida, FechaEntregaAgenciaDTO calculo, IDictionary<string, string> nombres) =>
            Culpables(prometida, calculo)
                .Where(p => !string.IsNullOrWhiteSpace(p.Producto))
                .GroupBy(p => p.Producto.Trim(), StringComparer.OrdinalIgnoreCase)
                .Select(g => new FaltaPromesaRiesgo { Producto = g.Key, Nombre = NombreCorto(Nombre(nombres, g.Key)), Unidades = g.Sum(p => p.Unidades) })
                .ToList();

        /// <summary>
        /// La frase del pedido (Carlos, 18/11/26): qué falta, cuándo llega y cuándo sale. Los productos con la misma causa y la misma fecha,
        /// juntos («y 5 productos más»). Sin culpables: la fecha de entrega del pedido (si es lo que lo retiene) o <see cref="TODO_EN_ALGETE"/>
        /// (ya no se dice «todo está listo en Algete, pero no salió el …», que no era cierto).
        /// </summary>
        /// <param name="nombres">Producto → descripción (opcional).</param>
        /// <param name="hoy">Solo para el año (otro año: «08/01/2027»).</param>
        public static string Motivo(DateTime prometida, FechaEntregaAgenciaDTO calculo, IDictionary<string, string> nombres, DateTime hoy)
        {
            List<PartidaFechaEntregaAgenciaDTO> culpables = Culpables(prometida, calculo);
            string motor = calculo?.Motivo?.Trim();
            // Sugerencia 1340: lo que retrasa a un pedido en modo 6 es lo pendiente del cliente; si el propio pedido no tiene culpables, se dice eso.
            if (!culpables.Any() && LoRetrasaLoPendienteDelCliente(prometida, calculo))
            {
                return MotivoJuntoConPendiente(calculo, hoy);
            }
            string aparte = Aparte(VanAparte(prometida, calculo), hoy);
            if (!culpables.Any())
            {
                string fechaEntrega = FraseDelMotor(motor, "Tiene fecha de entrega");
                return fechaEntrega != null ? "El pedido " + char.ToLower(fechaEntrega[0], castellano) + fechaEntrega.Substring(1) + aparte : TODO_EN_ALGETE;
            }

            List<Grupo> grupos = Agrupar(culpables);
            int productos = culpables.Select(p => p.Producto?.Trim() ?? string.Empty).Distinct(StringComparer.OrdinalIgnoreCase).Count();
            string falta;
            if (grupos.Count == 1)
            {
                Grupo g = grupos[0];
                bool plural = g.Unidades > 1 || g.Productos.Count > 1;
                falta = $"{(plural ? "Faltan" : "Falta")} {QueProductos(g, nombres)} ({Unidades(g.Unidades)}): {FraseLarga(g.Primera, plural, hoy)}.";
            }
            else if (productos == 1)
            {
                // Un solo producto repartido entre varios sitios: «Faltan 42485 PARCHES (3 uds.): 1 viene de camino (jueves 22/10) y 2 vienen de Reina (viernes 23/10).»
                int unidades = grupos.Sum(g => g.Unidades);
                string producto = Producto(grupos[0].Productos[0], nombres);
                falta = $"{(unidades > 1 ? "Faltan" : "Falta")} {producto} ({Unidades(unidades)}): " +
                    Enumerar(grupos.Select(g => $"{g.Unidades} {FraseCorta(g.Primera, g.Unidades > 1, hoy)}")) + ".";
            }
            else
            {
                var partes = new List<string>();
                for (int i = 0; i < grupos.Count; i++)
                {
                    Grupo g = grupos[i];
                    partes.Add(g.Productos.Count == 1
                        ? $"{g.Productos[0]} {FraseCorta(g.Primera, false, hoy)}"
                        : $"{(i > 0 ? "otros " : string.Empty)}{g.Productos.Count} {FraseCorta(g.Primera, true, hoy)}");
                }
                falta = $"Faltan {productos} productos: {Enumerar(partes)}.";
            }

            string motivo = falta + " " + Sale(culpables, grupos, hoy);
            bool hayListo = (calculo?.Desglose ?? new List<PartidaFechaEntregaAgenciaDTO>()).Any(p => p != null && EstaListaEnAlgete(p));
            if (hayListo && EsTodoJunto(motor))
            {
                motivo += " Va todo junto.";
            }
            return motivo + aparte;
        }

        /// <summary>
        /// Pedido 932041 (03/12/26): lo que sale más tarde por su cuenta, sin retrasar el pedido, en una frase aparte (con espacio delante):
        /// « Va aparte, más tarde, y no retrasa el pedido: 42276 (12 uds.) del proveedor (lunes 21/12).» Vacío si no hay nada.
        /// </summary>
        private static string Aparte(List<PartidaFechaEntregaAgenciaDTO> partidas, DateTime hoy)
        {
            if (partidas == null || !partidas.Any())
            {
                return string.Empty;
            }
            List<Grupo> grupos = Agrupar(partidas);
            var partes = grupos.Select(g => (g.Productos.Count == 1 ? g.Productos[0] : $"{g.Productos[0]} {YMas(g.Productos.Count - 1)}") +
                $" ({Unidades(g.Unidades)}) {FraseCorta(g.Primera, g.Productos.Count > 1 || g.Unidades > 1, hoy)}").ToList();
            bool varios = partidas.Select(p => p.Producto?.Trim() ?? string.Empty).Distinct(StringComparer.OrdinalIgnoreCase).Count() > 1;
            return $" {(varios ? "Van" : "Va")} aparte, más tarde, y no {(varios ? "retrasan" : "retrasa")} el pedido: {Enumerar(partes)}.";
        }

        /// <summary>
        /// La buena noticia de un pedido avisado al que le ha llegado lo que faltaba: «Faltaba 45949 JABON CARBON ACTIVO; llegó el 17/11.
        /// Sale el martes 17/11.» Sin la causa original, <see cref="TODO_EN_ALGETE"/>. La llegada va con la fecha (es un hecho pasado que se guarda).
        /// </summary>
        public static string YaLlego(IList<FaltaPromesaRiesgo> faltaba, DateTime llego, DateTime? sale, DateTime hoy)
        {
            List<FaltaPromesaRiesgo> lista = (faltaba ?? new List<FaltaPromesaRiesgo>()).Where(f => f != null && !string.IsNullOrWhiteSpace(f.Producto)).ToList();
            if (!lista.Any())
            {
                return TODO_EN_ALGETE;
            }
            FaltaPromesaRiesgo primera = lista[0];
            string producto = string.IsNullOrWhiteSpace(primera.Nombre) ? primera.Producto.Trim() : $"{primera.Producto.Trim()} {primera.Nombre.Trim()}";
            bool varios = lista.Count > 1;
            string mas = varios ? " " + YMas(lista.Count - 1) : string.Empty;
            string cuando = sale.HasValue ? ElDia(sale.Value, hoy) : "en el próximo picking";
            return $"{(varios ? "Faltaban" : "Faltaba")} {producto}{mas}; {(varios ? "llegaron" : "llegó")} {ElDia(llego, hoy)}. Sale {cuando}.";
        }

        /// <summary>Lo que se sabe (barato) de por qué un pedido con todo en Algete no sale.</summary>
        public class CausasSinSalir
        {
            /// <summary>Plazos de pago PRE: puede estar esperando el pago (no se sabe si está cubierto: se dice como posibilidad).</summary>
            public bool Prepago { get; set; }
            /// <summary>Fila «Pendiente» en PedidosRetenidosPorFalta (#858): espera la decisión del vendedor.</summary>
            public bool RetenidoPorFalta { get; set; }
            /// <summary>Novedad 1616 (09/12/26): suma de los prepagos sin facturar del pedido.</summary>
            public decimal ImportePrepagos { get; set; }
            /// <summary>Novedad 1616: suma del Total de las líneas pendientes (Estado −1 a 1) del pedido.</summary>
            public decimal ImportePendiente { get; set; }
            /// <summary>Novedad 1616: el cobro más reciente de esos prepagos (FechaCobro si existe la columna; si no, FechaModificacion).</summary>
            public DateTime? PagadoEl { get; set; }

            /// <summary>
            /// Novedad 1616 (pedido 932460, María José, 09/12/26): de prepago y sus prepagos sin facturar cubren lo pendiente (con el mismo
            /// descuadre que el picking, <see cref="DESCUADRE_PREPAGO"/>). Entonces no hay que pedir que compruebe el pago.
            /// </summary>
            public bool PrepagoCubierto => Prepago && ImportePrepagos > 0 && ImportePrepagos >= ImportePendiente - DESCUADRE_PREPAGO;
        }

        /// <summary>El mismo margen que PedidoPicking para dar por cubierto un prepago.</summary>
        public const decimal DESCUADRE_PREPAGO = .25M;

        public const string REVISE_GENERICO = "Revise el pedido (retenido, pendiente de prepago, fecha de entrega…).";
        /// <summary>Novedad 1616: el paréntesis genérico cuando ya se sabe que está pagado (no se nombra el prepago).</summary>
        public const string REVISE_GENERICO_PAGADO = "Revise el pedido (retenido, fecha de entrega…).";

        /// <summary>
        /// Carlos (18/11/26): el caso raro, todo en Algete desde hace al menos un día laborable completo y sin salir. Frase verdadera: desde
        /// cuándo lo vemos todo en Algete y, si se sabe, la causa; si no, el paréntesis genérico. «Está todo en Algete desde el lunes 16/11 y
        /// sigue sin salir. Es de prepago: compruebe que está pagado. Revise el pedido.»
        /// </summary>
        public static string SigueSinSalir(DateTime desde, FechaEntregaAgenciaDTO calculo, CausasSinSalir causas, DateTime hoy)
        {
            var conocidas = new List<string>();
            if (causas?.RetenidoPorFalta == true)
            {
                conocidas.Add("Está retenido por una falta, esperando la decisión del vendedor");
            }
            // Novedad 1616: «compruebe que está pagado» solo si sus prepagos no cubren lo pendiente; si lo cubren, se dice que está pagado
            // (no es una causa) y el paréntesis genérico ya no nombra el prepago.
            bool pagado = causas?.PrepagoCubierto == true;
            if (causas?.Prepago == true && !pagado)
            {
                conocidas.Add("Es de prepago: compruebe que está pagado");
            }
            string motor = calculo?.Motivo;
            if (TieneFechaEntregaPosterior(calculo))
            {
                conocidas.Add("El pedido tiene una fecha de entrega posterior");
            }
            if (motor != null && motor.Contains("Alguna línea tiene una fecha de entrega posterior"))
            {
                conocidas.Add("Alguna línea tiene una fecha de entrega posterior");
            }
            if (motor != null && (motor.Contains("próximo reparto de nuestra ruta") || motor.Contains("hora de corte de nuestra ruta")))
            {
                conocidas.Add("Va por nuestra ruta y sale el día de reparto de su zona");
            }
            string inicio = $"Está todo en Algete desde {ElDia(desde, hoy)} y sigue sin salir.";
            if (pagado)
            {
                inicio += causas.PagadoEl.HasValue ? $" Está pagado ({ElDia(causas.PagadoEl.Value, hoy)})." : " Está pagado.";
            }
            return conocidas.Any() ? $"{inicio} {string.Join(". ", conocidas)}. Revise el pedido."
                : $"{inicio} {(pagado ? REVISE_GENERICO_PAGADO : REVISE_GENERICO)}";
        }

        // ------------------------------------------------------------------ piezas

        private class Grupo
        {
            public PartidaFechaEntregaAgenciaDTO Primera { get; set; }
            public List<string> Productos { get; } = new List<string>();
            public int Unidades { get; set; }
            public DateTime? Orden { get; set; }
        }

        /// <summary>Misma causa (origen, tienda, pedido lejano…) y mismas fechas → un grupo. Ordenados de lo que antes sale a lo último.</summary>
        private static List<Grupo> Agrupar(IEnumerable<PartidaFechaEntregaAgenciaDTO> culpables)
        {
            var grupos = new Dictionary<string, Grupo>();
            var orden = new List<Grupo>();
            foreach (PartidaFechaEntregaAgenciaDTO p in culpables)
            {
                string clave = string.Join("|", p.Origen, p.Tienda?.Trim(), D(p.PuedeSalirEl), D(p.FechaPrevistaProveedor), p.LlegadaSupuesta.HasValue,
                    D(p.FechaOrientativa), D(p.FechaPrevistaProveedorOrientativo), p.PedidoProveedorOrientativo.HasValue, D(p.LlegaAAlgete), p.Kit?.Trim(),
                    p.ComponenteQueFalta?.Trim(), p.OrigenComponente, p.TraspasoEnCamino, p.TiendaEnCamino?.Trim());
                if (!grupos.TryGetValue(clave, out Grupo g))
                {
                    g = new Grupo { Primera = p, Orden = p.PuedeSalirEl ?? p.FechaOrientativa ?? DateTime.MaxValue };
                    grupos[clave] = g;
                    orden.Add(g);
                }
                string producto = p.Producto?.Trim() ?? string.Empty;
                if (!g.Productos.Contains(producto, StringComparer.OrdinalIgnoreCase))
                {
                    g.Productos.Add(producto);
                }
                g.Unidades += p.Unidades;
            }
            return orden.OrderBy(g => g.Primera.PuedeSalirEl.HasValue ? 0 : 1).ThenBy(g => g.Orden).ToList();
        }

        private static string D(DateTime? fecha) => fecha?.ToString("yyyyMMdd", CultureInfo.InvariantCulture);

        /// <summary>Cuándo sale: «Sale el jueves 19/11 (aproximado).», «Lo último sale…», «Sin fecha segura (orientativo: 15/12).» o «Sin fecha.».</summary>
        private static string Sale(List<PartidaFechaEntregaAgenciaDTO> culpables, List<Grupo> grupos, DateTime hoy)
        {
            if (culpables.All(p => p.PuedeSalirEl.HasValue))
            {
                DateTime ultima = culpables.Max(p => p.PuedeSalirEl.Value.Date);
                string certeza = PeorCerteza(culpables.Where(p => p.PuedeSalirEl.Value.Date == ultima));
                bool variasFechas = culpables.Select(p => p.PuedeSalirEl.Value.Date).Distinct().Count() > 1;
                string calificativo = certeza == null ? string.Empty : $" ({certeza})";
                return $"{(variasFechas ? "Lo último sale" : "Sale")} {ElDia(ultima, hoy)}{calificativo}.";
            }
            List<PartidaFechaEntregaAgenciaDTO> sinFecha = culpables.Where(p => !p.PuedeSalirEl.HasValue).ToList();
            if (sinFecha.All(p => p.FechaOrientativa.HasValue))
            {
                DateTime orientativa = culpables.Select(p => (p.PuedeSalirEl ?? p.FechaOrientativa).Value.Date).Max();
                return $"Sin fecha segura ({TextosCertezaFechaEntrega.CORTO_ORIENTATIVO}: {DiaCorto(orientativa, hoy)}).";
            }
            return "Sin fecha.";
        }

        private static string PeorCerteza(IEnumerable<PartidaFechaEntregaAgenciaDTO> partidas)
        {
            string peor = partidas.Select(TextosCertezaFechaEntrega.Certeza)
                .OrderByDescending(TextosCertezaFechaEntrega.Gravedad).FirstOrDefault();
            return TextosCertezaFechaEntrega.CalificativoCorto(peor);
        }

        /// <summary>«45949 JABON CARBON ACTIVO y 5 productos más».</summary>
        private static string QueProductos(Grupo g, IDictionary<string, string> nombres)
        {
            string primero = Producto(g.Productos[0], nombres);
            return g.Productos.Count > 1 ? $"{primero} {YMas(g.Productos.Count - 1)}" : primero;
        }

        private static string YMas(int otros) => otros == 1 ? "y otro producto" : $"y {otros} productos más";

        private static string Producto(string producto, IDictionary<string, string> nombres)
        {
            string nombre = NombreCorto(Nombre(nombres, producto));
            return string.IsNullOrWhiteSpace(nombre) ? producto : $"{producto} {nombre}";
        }

        private static string Nombre(IDictionary<string, string> nombres, string producto) =>
            nombres != null && producto != null && nombres.TryGetValue(producto, out string nombre) ? nombre : null;

        /// <summary>Cuándo llega lo que falta, para una sola causa: «llegan el miércoles 18/11 del proveedor», «viene de Reina», «el proveedor lo trae hacia el lunes 14/12».</summary>
        internal static string FraseLarga(PartidaFechaEntregaAgenciaDTO p, bool plural, DateTime hoy)
        {
            string n = plural ? "n" : string.Empty;
            string s = plural ? "s" : string.Empty;
            switch (p.Origen)
            {
                case PartidaFechaEntregaAgenciaDTO.ORIGEN_TIENDA when p.VaHaciaTienda:
                    // Incidencia 1688 (pedido 933092): va camino de la tienda y tiene que volver a Algete
                    return TextosCertezaFechaEntrega.HaciaTienda(p, plural);
                case PartidaFechaEntregaAgenciaDTO.ORIGEN_TIENDA:
                    string tienda = CalculadoraFechaEntregaAgencia.NombreAlmacen(p.Tienda?.Trim());
                    return p.PuedeSalirEl.HasValue ? $"viene{n} de {tienda}" : $"está{n} en {tienda}, sin fecha de reposición";
                case PartidaFechaEntregaAgenciaDTO.ORIGEN_EN_CAMINO:
                    // Pedido 930942: la tienda y la reposición REALES («viene de camino en la reposición 81463 de Alcobendas»)
                    return $"viene{n} de camino {CalculadoraFechaEntregaAgencia.DeCamino(p)}";
                case PartidaFechaEntregaAgenciaDTO.ORIGEN_PROVEEDOR:
                    if (!p.FechaPrevistaProveedor.HasValue)
                    {
                        return $"está{n} pedido{s} al proveedor, sin fecha prevista";
                    }
                    if (p.LlegadaSupuesta.HasValue)
                    {
                        return $"el proveedor tenía que traerlo{s} {ElDia(p.FechaPrevistaProveedor.Value, hoy)} y aún no ha llegado";
                    }
                    return $"llega{n} {ElDia(p.FechaPrevistaProveedor.Value, hoy)} del proveedor";
                case PartidaFechaEntregaAgenciaDTO.ORIGEN_SIN_STOCK when p.MotivoSinFecha == CalculadoraFechaEntregaAgencia.MOTIVO_TRASPASO_SIN_SITUAR:
                    // Incidencia 1688: no se inventa una fecha
                    return CalculadoraFechaEntregaAgencia.MOTIVO_TRASPASO_SIN_SITUAR + ", sin fecha";
                case PartidaFechaEntregaAgenciaDTO.ORIGEN_SIN_STOCK:
                    if (!string.IsNullOrWhiteSpace(p.ComponenteQueFalta))
                    {
                        // NestoAPI#606 (packs montables): el pack espera un componente sin fecha
                        return $"para montarlo falta el componente {p.ComponenteQueFalta.Trim()}, sin fecha de llegada";
                    }
                    if (p.FechaPrevistaProveedorOrientativo.HasValue)
                    {
                        return $"el proveedor lo{s} trae hacia {ElDia(p.FechaPrevistaProveedorOrientativo.Value, hoy)}";
                    }
                    if (p.MotivoSinFecha == RepartidorStockFechaEntregaAgencia.MOTIVO_PARA_PEDIDOS_ANTERIORES)
                    {
                        // Incidencia 1750 (solo con la adjudicación por antigüedad encendida): hay stock o compra, pero es de pedidos anteriores.
                        // Antes decía «no hay stock ni pedido al proveedor», que era falso.
                        return RepartidorStockFechaEntregaAgencia.MOTIVO_PARA_PEDIDOS_ANTERIORES + ", sin fecha";
                    }
                    return p.FechaOrientativa.HasValue ? $"aún no está{n} pedido{s} al proveedor" : "no hay stock ni pedido al proveedor";
                case PartidaFechaEntregaAgenciaDTO.ORIGEN_KIT:
                    return "hay que desmontar un kit en Algete";
                case PartidaFechaEntregaAgenciaDTO.ORIGEN_MONTAJE:
                    // NestoAPI#606 (packs montables): con todo en Algete, montarlo; si espera un componente, lo que dice ese componente
                    PartidaFechaEntregaAgenciaDTO componente = MontajeKits.ComoComponente(p);
                    return componente == null
                        ? "hay que montarlo en Algete"
                        : $"para montarlo falta el componente {p.ComponenteQueFalta.Trim()}, que {FraseLarga(componente, false, hoy)}";
                default:
                    return $"no está{n} en Algete";
            }
        }

        /// <summary>Lo mismo, corto y con la fecha entre paréntesis, para enumerar varias causas: «viene de Reina (19/11)», «del proveedor (01/12)».</summary>
        internal static string FraseCorta(PartidaFechaEntregaAgenciaDTO p, bool plural, DateTime hoy)
        {
            string n = plural ? "n" : string.Empty;
            string Con(string texto, DateTime? dia) => dia.HasValue ? $"{texto} ({DiaCorto(dia.Value, hoy)})" : texto;
            switch (p.Origen)
            {
                case PartidaFechaEntregaAgenciaDTO.ORIGEN_TIENDA when p.VaHaciaTienda:
                    // Incidencia 1688: corto, «va camino de Reina y vuelve (17/12)»
                    string destino = CalculadoraFechaEntregaAgencia.NombreAlmacen(p.Tienda?.Trim());
                    return Con(plural ? $"van camino de {destino} y vuelven" : $"va camino de {destino} y vuelve", p.LlegaAAlgete ?? p.PuedeSalirEl);
                case PartidaFechaEntregaAgenciaDTO.ORIGEN_TIENDA:
                    string tienda = CalculadoraFechaEntregaAgencia.NombreAlmacen(p.Tienda?.Trim());
                    return p.PuedeSalirEl.HasValue ? Con($"viene{n} de {tienda}", p.LlegaAAlgete ?? p.PuedeSalirEl) : $"está{n} en {tienda}, sin fecha";
                case PartidaFechaEntregaAgenciaDTO.ORIGEN_EN_CAMINO:
                    return Con(p.TraspasoEnCamino.HasValue || !string.IsNullOrWhiteSpace(p.TiendaEnCamino)
                        ? $"viene{n} de camino {CalculadoraFechaEntregaAgencia.DeCamino(p)}"
                        : $"viene{n} de camino", p.PuedeSalirEl);
                case PartidaFechaEntregaAgenciaDTO.ORIGEN_PROVEEDOR:
                    if (!p.FechaPrevistaProveedor.HasValue)
                    {
                        return "del proveedor, sin fecha";
                    }
                    return p.LlegadaSupuesta.HasValue ? "del proveedor, con retraso" : Con("del proveedor", p.FechaPrevistaProveedor);
                case PartidaFechaEntregaAgenciaDTO.ORIGEN_SIN_STOCK when p.MotivoSinFecha == CalculadoraFechaEntregaAgencia.MOTIVO_TRASPASO_SIN_SITUAR:
                    return "en un traspaso sin situar, sin fecha";
                case PartidaFechaEntregaAgenciaDTO.ORIGEN_SIN_STOCK:
                    if (!string.IsNullOrWhiteSpace(p.ComponenteQueFalta))
                    {
                        return $"falta el componente {p.ComponenteQueFalta.Trim()}, sin fecha";
                    }
                    if (p.FechaPrevistaProveedorOrientativo.HasValue)
                    {
                        return Con("del proveedor", p.FechaPrevistaProveedorOrientativo);
                    }
                    if (p.MotivoSinFecha == RepartidorStockFechaEntregaAgencia.MOTIVO_PARA_PEDIDOS_ANTERIORES)
                    {
                        return "para pedidos anteriores, sin fecha"; // Incidencia 1750
                    }
                    return p.FechaOrientativa.HasValue ? "sin pedir al proveedor" : "sin stock ni pedido";
                case PartidaFechaEntregaAgenciaDTO.ORIGEN_KIT:
                    return Con("de un kit", p.PuedeSalirEl);
                case PartidaFechaEntregaAgenciaDTO.ORIGEN_MONTAJE:
                    PartidaFechaEntregaAgenciaDTO componente = MontajeKits.ComoComponente(p);
                    return componente == null
                        ? Con($"se monta{n} en Algete", p.PuedeSalirEl)
                        : $"falta el componente {p.ComponenteQueFalta.Trim()}: {FraseCorta(componente, false, hoy)}";
                default:
                    return "fuera de Algete";
            }
        }

        private static string Enumerar(IEnumerable<string> partes)
        {
            List<string> lista = partes.ToList();
            return lista.Count <= 1 ? string.Join(string.Empty, lista) : string.Join(", ", lista.Take(lista.Count - 1)) + " y " + lista.Last();
        }

        private static bool EstaListaEnAlgete(PartidaFechaEntregaAgenciaDTO p)
            => p.Origen == PartidaFechaEntregaAgenciaDTO.ORIGEN_ALGETE || p.Origen == PartidaFechaEntregaAgenciaDTO.ORIGEN_PICKING;

        private static bool EsTodoJunto(string motor)
            => motor != null && (motor.Contains("«" + Constantes.Pedidos.ModosServicio.Nombre(Constantes.Pedidos.ModosServicio.TODO_JUNTO) + "»")
                || motor.Contains("«" + Constantes.Pedidos.ModosServicio.Nombre(Constantes.Pedidos.ModosServicio.JUNTO_CON_LO_PENDIENTE) + "»"));

        /// <summary>La frase del motivo del motor que empieza por <paramref name="inicio"/>, con su punto. Null si no está.</summary>
        internal static string FraseDelMotor(string motor, string inicio)
        {
            int i = motor?.IndexOf(inicio, StringComparison.Ordinal) ?? -1;
            if (i < 0)
            {
                return null;
            }
            int fin = motor.IndexOf(". ", i, StringComparison.Ordinal);
            return fin < 0 ? motor.Substring(i).Trim() : motor.Substring(i, fin - i + 1).Trim();
        }

        /// <summary>«Reina mandó 1 de 3 en la reposición 81094». Null si la causa no dice nada de este pedido.</summary>
        public static string TextoCausa(CausaPromesaRiesgo causa, int necesita, int pedido)
        {
            if (causa == null)
            {
                return null;
            }
            if (causa.Mandadas.HasValue && !string.IsNullOrWhiteSpace(causa.Tienda))
            {
                string tienda = CalculadoraFechaEntregaAgencia.NombreAlmacen(causa.Tienda.Trim());
                string reposicion = causa.Traspaso.HasValue ? $" en la reposición {causa.Traspaso.Value}" : " en la reposición";
                return causa.Mandadas.Value < necesita
                    ? $"{tienda} mandó {causa.Mandadas.Value} de {necesita}{reposicion}"
                    : $"{tienda} mandó {causa.Mandadas.Value}{reposicion}";
            }
            if (causa.PedidoOrigen.HasValue)
            {
                return causa.PedidoOrigen.Value == pedido
                    ? "se ha modificado el pedido"
                    : $"también lo lleva el pedido {causa.PedidoOrigen.Value}, grabado o modificado después";
            }
            return string.IsNullOrWhiteSpace(causa.Texto) ? null : causa.Texto.Trim();
        }

        private static string Unidades(int unidades) => $"{unidades} {(unidades == 1 ? "ud." : "uds.")}";

        public static string TextoCliente(string cliente, string nombre)
        {
            string numero = cliente?.Trim();
            return string.IsNullOrWhiteSpace(nombre) ? numero : $"{numero} - {nombre.Trim()}";
        }

        /// <summary>«se queda sin fecha» / «se retrasa al viernes 23/10/2026».</summary>
        public static string QuePasa(DateTime? nueva) => nueva.HasValue ? $"se retrasa al {Fecha(nueva)}" : "se queda sin fecha";

        /// <summary>
        /// La campana. El título dice la fecha nueva y el cuerpo, el cliente, la prometida y la frase (que ya dice cuándo sale: no se repite).
        /// La buena noticia: «El pedido 929751 ya sale» + la frase.
        /// </summary>
        public static NotificacionPushDTO Notificacion(AvisoPromesaRiesgo aviso)
        {
            RiesgoPromesa r = aviso.Riesgo;
            string cliente = TextoCliente(aviso.Cliente, aviso.NombreCliente);
            string titulo;
            string cuerpo;
            if (aviso.YaLlego)
            {
                titulo = $"El pedido {r.Pedido} ya sale";
                cuerpo = $"Cliente {cliente}. {r.Motivo}";
            }
            else
            {
                string empeora = aviso.Empeora ? " (ya se le avisó y ha empeorado)" : string.Empty;
                titulo = $"El pedido {r.Pedido} {QuePasa(r.FechaNueva)}";
                cuerpo = $"Cliente {cliente}. Prometido a la agencia para el {Fecha(r.FechaPrometida)}{empeora}. {r.Motivo} " +
                    "Revise el pedido y, si hace falta, avise al cliente.";
            }
            return new NotificacionPushDTO
            {
                Titulo = titulo,
                Cuerpo = cuerpo,
                Tipo = TIPO_NOTIFICACION,
                Datos = new Dictionary<string, string>
                {
                    ["tipo"] = TIPO_NOTIFICACION,
                    ["empresa"] = r.Empresa?.Trim(),
                    ["pedido"] = r.Pedido.ToString(CultureInfo.InvariantCulture),
                    ["cliente"] = aviso.Cliente?.Trim()
                }
            };
        }

        /// <summary>
        /// El correo resumen: una tabla con los pedidos en riesgo, del que antes se va a la agencia al que más tarde, y debajo, una línea por
        /// cada pedido avisado al que ya le ha llegado lo que faltaba.
        /// </summary>
        public static string CuerpoCorreo(IEnumerable<AvisoPromesaRiesgo> avisos, bool sombra)
        {
            List<AvisoPromesaRiesgo> todos = (avisos ?? Enumerable.Empty<AvisoPromesaRiesgo>()).ToList();
            List<AvisoPromesaRiesgo> lista = todos.Where(a => !a.YaLlego)
                .OrderBy(a => a.Riesgo.FechaPrometida).ThenBy(a => a.Riesgo.Pedido).ToList();
            List<AvisoPromesaRiesgo> yaSalen = todos.Where(a => a.YaLlego).OrderBy(a => a.Riesgo.Pedido).ToList();
            var s = new StringBuilder();
            if (sombra)
            {
                _ = s.Append("<p><b>MODO SOMBRA</b> (Pedidos:AvisoPromesaRiesgo = Sombra): esto NO le ha llegado a nadie más; es lo que se habría avisado.</p>");
            }
            if (lista.Any())
            {
                _ = s.Append("<p>");
                _ = s.Append(lista.Count == 1
                    ? "Este pedido ya no llega a la fecha de entrega a la agencia que se le prometió al cliente:"
                    : $"Estos {lista.Count} pedidos ya no llegan a la fecha de entrega a la agencia que se le prometió al cliente:");
                _ = s.Append("</p>");
                _ = s.Append("<table border=\"1\" cellpadding=\"4\" cellspacing=\"0\" style=\"border-collapse:collapse; font-family:Arial; font-size:12px\">");
                _ = s.Append("<tr style=\"background-color:#eeeeee\"><th>Pedido</th><th>Cliente</th><th>Comercial</th><th>Prometida</th><th>Ahora</th><th>Qué falta</th></tr>");
                foreach (AvisoPromesaRiesgo a in lista)
                {
                    RiesgoPromesa r = a.Riesgo;
                    string estilo = r.FechaNueva.HasValue ? string.Empty : " style=\"color:red\"";
                    _ = s.Append("<tr>")
                        .Append($"<td>{r.Pedido}</td>")
                        .Append($"<td>{Html(TextoCliente(a.Cliente, a.NombreCliente))}</td>")
                        .Append($"<td>{Html(a.Comerciales)}</td>")
                        .Append($"<td>{Html(Fecha(r.FechaPrometida))}</td>")
                        .Append($"<td{estilo}><b>{Html(Fecha(r.FechaNueva))}</b>{(a.Empeora ? " (ha empeorado)" : string.Empty)}</td>")
                        .Append($"<td>{Html(r.Motivo)}</td>")
                        .Append("</tr>");
                }
                _ = s.Append("</table>");
                _ = s.Append("<p>Revise cada pedido y, si hace falta, avise al cliente o cambie lo que convenga (modo de servir, reposición puntual, " +
                    "sustituir el producto o renegociar la fecha). No se le volverá a avisar de estos pedidos salvo que empeoren o les llegue lo que falta.</p>");
            }
            if (yaSalen.Any())
            {
                _ = s.Append(yaSalen.Count == 1
                    ? "<p>Ya ha llegado lo que faltaba a este pedido del que se le avisó:</p><ul>"
                    : $"<p>Ya ha llegado lo que faltaba a estos {yaSalen.Count} pedidos de los que se le avisó:</p><ul>");
                foreach (AvisoPromesaRiesgo a in yaSalen)
                {
                    _ = s.Append($"<li>Pedido {a.Riesgo.Pedido} ({Html(TextoCliente(a.Cliente, a.NombreCliente))}): {Html(a.Riesgo.Motivo)}</li>");
                }
                _ = s.Append("</ul>");
            }
            return s.ToString();
        }

        public static string AsuntoCorreo(int pedidos, bool sombra) =>
            (sombra ? "[Sombra] " : string.Empty) + (pedidos == 1
                ? "Un pedido ya no llega a la fecha prometida"
                : $"{pedidos} pedidos ya no llegan a la fecha prometida");

        /// <summary>El asunto con los dos bloques: los que no llegan y, aparte, los que ya salen.</summary>
        public static string AsuntoCorreo(IEnumerable<AvisoPromesaRiesgo> avisos, bool sombra)
        {
            List<AvisoPromesaRiesgo> lista = (avisos ?? Enumerable.Empty<AvisoPromesaRiesgo>()).ToList();
            int riesgos = lista.Count(a => !a.YaLlego);
            int yaSalen = lista.Count(a => a.YaLlego);
            if (riesgos > 0)
            {
                return AsuntoCorreo(riesgos, sombra) + (yaSalen == 0 ? string.Empty : yaSalen == 1 ? " (y uno ya sale)" : $" (y {yaSalen} ya salen)");
            }
            return (sombra ? "[Sombra] " : string.Empty) + (yaSalen == 1
                ? "Ya sale un pedido que no llegaba a la fecha prometida"
                : $"Ya salen {yaSalen} pedidos que no llegaban a la fecha prometida");
        }

        /// <summary>Solo &amp; &lt; &gt; y comillas: las tildes se quedan como están (como GestorPresupuestos).</summary>
        private static string Html(string texto) => (texto ?? string.Empty)
            .Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\"", "&quot;");
    }
}
