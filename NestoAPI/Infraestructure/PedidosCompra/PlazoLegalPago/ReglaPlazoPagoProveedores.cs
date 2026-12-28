using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace NestoAPI.Infraestructure.PedidosCompra.PlazoLegalPago
{
    // NestoAPI#923 (épica #919, Carlos 23/12/26): el indicador del plazo de pago a proveedores (Ley 3/2004 y art. 13.3 bis de la Ley General
    // de Subvenciones: 60 días). SOLO LECTURA. Definiciones y dudas abiertas en docs/claude/compras.md. Repo público: aquí, ni una cifra real.

    /// <summary>Una factura de proveedor tal como la lee <see cref="LectorPlazoPagoProveedoresSql"/>, con sus efectos ya resumidos.</summary>
    public class FacturaProveedorPlazo
    {
        public string Proveedor { get; set; }
        public string Nombre { get; set; }
        public string Nif { get; set; }
        /// <summary>El código de IVA de la ficha del proveedor: de él sale si es extranjero.</summary>
        public string IvaProveedor { get; set; }
        /// <summary>Código postal de la ficha del proveedor: con IVA «EX», Canarias, Ceuta y Melilla no son extranjero (28/12/26).</summary>
        public string CodPostalProveedor { get; set; }
        /// <summary>El grupo de la ficha del proveedor (los de IRPF no son proveedores comerciales).</summary>
        public string GrupoProveedor { get; set; }
        /// <summary>Nuestro número de factura (NºDocumento).</summary>
        public string Documento { get; set; }
        public string DocumentoProveedor { get; set; }
        /// <summary>El día que se contabilizó.</summary>
        public DateTime FechaContable { get; set; }
        /// <summary>La de la factura del proveedor; si no se apuntó, la contable.</summary>
        public DateTime FechaFactura { get; set; }
        /// <summary>El ÚLTIMO albarán de recepción de la factura; null si no viene de un pedido con albarán (gastos, servicios…).</summary>
        public DateTime? FechaAlbaran { get; set; }
        public decimal Importe { get; set; }
        public int Efectos { get; set; }
        public int EfectosPendientes { get; set; }
        /// <summary>Efectos liquidados contra un pago de verdad (TipoApunte 3).</summary>
        public int EfectosPagados { get; set; }
        /// <summary>El último pago de cualquiera de sus efectos.</summary>
        public DateTime? UltimoPago { get; set; }
    }

    public class TramoPlazoPagoDTO
    {
        public string Tramo { get; set; }
        public int Facturas { get; set; }
        public decimal Importe { get; set; }
    }

    /// <summary>Lo que NO entra en el cálculo, siempre con su motivo.</summary>
    public class ExclusionPlazoPagoDTO
    {
        public string Motivo { get; set; }
        public string Descripcion { get; set; }
        public int Facturas { get; set; }
        public decimal Importe { get; set; }
    }

    public class CriterioPlazoPagoDTO
    {
        /// <summary>FacturaTodos, FacturaSinExtranjeros, AlbaranTodos o AlbaranSinExtranjeros.</summary>
        public string Criterio { get; set; }
        public string Descripcion { get; set; }
        /// <summary>El que da mejor porcentaje por número de facturas (uno y solo uno).</summary>
        public bool EsElMejor { get; set; }
        /// <summary>Facturas pagadas en el periodo.</summary>
        public int Total { get; set; }
        public int EnPlazo { get; set; }
        public int FueraDePlazo { get; set; }
        /// <summary>Null si no hay ninguna factura.</summary>
        public decimal? PorcentajeNumero { get; set; }
        public decimal ImporteTotal { get; set; }
        public decimal ImporteEnPlazo { get; set; }
        public decimal ImporteFueraDePlazo { get; set; }
        public decimal? PorcentajeImporte { get; set; }
        public decimal? MediaDias { get; set; }
        /// <summary>Calculado sin redondear: un 89,996 % no cumple aunque se lea «90,00».</summary>
        public bool CumpleObjetivo { get; set; }
        /// <summary>Cuántas de las que están fuera tendrían que haberse pagado en plazo para llegar al objetivo.</summary>
        public int FaltanParaObjetivo { get; set; }
        /// <summary>Contando desde el albarán: las pagadas que no lo tienen y se cuentan desde la factura. 0 contando desde la factura.</summary>
        public int SinAlbaran { get; set; }
        public List<TramoPlazoPagoDTO> Tramos { get; set; } = new List<TramoPlazoPagoDTO>();
        public int Pendientes { get; set; }
        /// <summary>Las pendientes de pago que ya han superado el plazo a la fecha de corte (no entran en el porcentaje).</summary>
        public int PendientesFueraDePlazo { get; set; }
        public decimal ImportePendientesFueraDePlazo { get; set; }
        public List<ExclusionPlazoPagoDTO> Exclusiones { get; set; } = new List<ExclusionPlazoPagoDTO>();
    }

    public class ProveedorPlazoPagoDTO
    {
        public string Proveedor { get; set; }
        public string Nombre { get; set; }
        /// <summary>Pagadas en el periodo.</summary>
        public int Facturas { get; set; }
        public int FueraDePlazo { get; set; }
        public decimal ImporteFueraDePlazo { get; set; }
        public decimal? MediaDias { get; set; }
        public decimal? MediaDiasFueraDePlazo { get; set; }
        /// <summary>Σ importe × días de más: lo que costaría en tesorería haberlas pagado al llegar al plazo.</summary>
        public decimal EurosPorDiaDeMas { get; set; }
        public int PendientesFueraDePlazo { get; set; }
    }

    public class FacturaPlazoPagoDTO
    {
        public string Proveedor { get; set; }
        public string Nombre { get; set; }
        public string Nif { get; set; }
        public string Documento { get; set; }
        public string DocumentoProveedor { get; set; }
        public DateTime FechaFactura { get; set; }
        public DateTime? FechaAlbaran { get; set; }
        /// <summary>Desde cuándo se han contado los días con el criterio elegido.</summary>
        public DateTime FechaInicio { get; set; }
        /// <summary>El último pago; null si está pendiente a la fecha de corte o no hubo pago.</summary>
        public DateTime? FechaPago { get; set; }
        /// <summary>Hasta el último pago o, si está pendiente, hasta la fecha de corte. Null en las excluidas.</summary>
        public int? Dias { get; set; }
        public bool? EnPlazo { get; set; }
        public decimal Importe { get; set; }
        public int Efectos { get; set; }
        /// <summary>Pagada, Pendiente o Excluida.</summary>
        public string Situacion { get; set; }
        /// <summary>Por qué no entra en el cálculo; null si entra.</summary>
        public string MotivoExclusion { get; set; }
    }

    public class PlazoPagoProveedoresDTO
    {
        public string Empresa { get; set; }
        public DateTime Desde { get; set; }
        public DateTime Hasta { get; set; }
        /// <summary>A qué día se miran las pendientes: <see cref="Hasta"/>, o hoy si es posterior.</summary>
        public DateTime FechaCorte { get; set; }
        public int DiasMaximos { get; set; }
        public decimal Objetivo { get; set; }
        public string MejorCriterio { get; set; }
        /// <summary>El criterio de <see cref="Proveedores"/> y <see cref="Facturas"/>: el pedido o, si no se pide, el mejor.</summary>
        public string CriterioDelDetalle { get; set; }
        public List<CriterioPlazoPagoDTO> Criterios { get; set; } = new List<CriterioPlazoPagoDTO>();
        /// <summary>Solo con detalle=true.</summary>
        public List<ProveedorPlazoPagoDTO> Proveedores { get; set; }
        /// <summary>Solo con detalle=true. TODAS con el mismo criterio, incluidas las excluidas con su motivo.</summary>
        public List<FacturaPlazoPagoDTO> Facturas { get; set; }
        public List<string> Avisos { get; set; } = new List<string>();
    }

    /// <summary>
    /// LA REGLA (pura) del plazo de pago a proveedores. Una factura cuenta cuando está pagada ENTERA y por la fecha de su ÚLTIMO pago; el
    /// porcentaje es el de las facturas pagadas en el periodo. Se calcula con los cuatro criterios (desde la factura o desde el albarán, con o
    /// sin extranjeros) y cada uno se aplica por igual a TODAS las facturas.
    /// </summary>
    public static class ReglaPlazoPagoProveedores
    {
        public const int DIAS_MAXIMOS = 60;
        public const decimal OBJETIVO = 90M;

        public const string FACTURA_TODOS = "FacturaTodos";
        public const string FACTURA_SIN_EXTRANJEROS = "FacturaSinExtranjeros";
        public const string ALBARAN_TODOS = "AlbaranTodos";
        public const string ALBARAN_SIN_EXTRANJEROS = "AlbaranSinExtranjeros";

        public const string PAGADA = "Pagada";
        public const string PENDIENTE = "Pendiente";
        public const string EXCLUIDA = "Excluida";

        public const string MOTIVO_ABONO = "Abono";
        public const string MOTIVO_NO_COMERCIAL = "ProveedorNoComercial";
        public const string MOTIVO_SIN_EFECTOS = "SinEfectos";
        public const string MOTIVO_SIN_PAGO = "LiquidadaSinPago";
        public const string MOTIVO_EXTRANJERO = "ProveedorExtranjero";

        /// <summary>Los grupos de proveedores que no son comerciales (IRPF y similares), los del script de control de Carlos.</summary>
        private static readonly HashSet<string> gruposNoComerciales = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "IRE", "IRI", "IRP", "IRC" };
        /// <summary>IVA de la ficha del proveedor: IN = intracomunitario, EX = de fuera de la Unión.</summary>
        private static readonly HashSet<string> ivasExtranjeros = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "IN", "EX" };

        // En este orden se desempata: gana el más sencillo y el que menos excluye.
        private static readonly Criterio[] criterios =
        {
            new Criterio(FACTURA_TODOS, false, false, "Desde la fecha de la factura, con todos los proveedores"),
            new Criterio(FACTURA_SIN_EXTRANJEROS, false, true, "Desde la fecha de la factura, sin los proveedores extranjeros"),
            new Criterio(ALBARAN_TODOS, true, false, "Desde el albarán de recepción, con todos los proveedores"),
            new Criterio(ALBARAN_SIN_EXTRANJEROS, true, true, "Desde el albarán de recepción, sin los proveedores extranjeros")
        };

        private static readonly (string Nombre, int Hasta)[] tramos =
        {
            ("61-65", 65), ("66-75", 75), ("76-90", 90), ("91-120", 120), (">120", int.MaxValue)
        };

        private class Criterio
        {
            public Criterio(string clave, bool desdeAlbaran, bool sinExtranjeros, string descripcion)
            {
                Clave = clave;
                DesdeAlbaran = desdeAlbaran;
                SinExtranjeros = sinExtranjeros;
                Descripcion = descripcion;
            }
            public string Clave { get; }
            public bool DesdeAlbaran { get; }
            public bool SinExtranjeros { get; }
            public string Descripcion { get; }
        }

        private class Clasificada
        {
            public FacturaProveedorPlazo Factura { get; set; }
            public string Situacion { get; set; }
            public string Motivo { get; set; }
            public DateTime Inicio { get; set; }
            public int Dias { get; set; }
            public bool EnPlazo => Dias <= DIAS_MAXIMOS;
        }

        /// <summary>La clave tal como se escribe aquí, o null si no es ninguno de los cuatro criterios.</summary>
        public static string NormalizarCriterio(string criterio)
            => criterios.FirstOrDefault(c => string.Equals(c.Clave, criterio?.Trim(), StringComparison.OrdinalIgnoreCase))?.Clave;

        public static string ClavesDeCriterio => string.Join(", ", criterios.Select(c => c.Clave));

        /// <summary>
        /// Extranjero = IVA «IN» o «EX» en la ficha, salvo el «EX» de Canarias, Ceuta o Melilla (Carlos 28/12/26: la ley de plazos
        /// se les aplica igual). La ficha del proveedor no tiene país: se reconoce por el código postal español (35, 38, 51 o 52 y
        /// cinco cifras) junto con un NIF de forma española; ante la duda, extranjero como antes.
        /// </summary>
        public static bool EsExtranjero(FacturaProveedorPlazo f)
        {
            string iva = f?.IvaProveedor?.Trim() ?? string.Empty;
            if (!ivasExtranjeros.Contains(iva))
            {
                return false;
            }
            return !(string.Equals(iva, "EX", StringComparison.OrdinalIgnoreCase) && EsTerritorioEspanolSinIva(f.CodPostalProveedor) && TieneNifEspanol(f.Nif));
        }

        internal static bool EsTerritorioEspanolSinIva(string codigoPostal)
        {
            string cp = codigoPostal?.Trim() ?? string.Empty;
            return cp.Length == 5 && cp.All(char.IsDigit)
                && (cp.StartsWith("35") || cp.StartsWith("38") || cp.StartsWith("51") || cp.StartsWith("52"));
        }

        /// <summary>Forma de NIF español (con o sin «ES» delante): letra + 7 cifras + letra o cifra, o 8 cifras + letra.</summary>
        internal static bool TieneNifEspanol(string nif)
        {
            string limpio = new string((nif ?? string.Empty).Where(char.IsLetterOrDigit).ToArray()).ToUpperInvariant();
            if (limpio.StartsWith("ES") && limpio.Length == 11)
            {
                limpio = limpio.Substring(2);
            }
            if (limpio.Length != 9)
            {
                return false;
            }
            bool medio = limpio.Substring(1, 7).All(char.IsDigit);
            return medio && ((char.IsLetter(limpio[0]) && char.IsLetterOrDigit(limpio[8])) || (char.IsDigit(limpio[0]) && char.IsLetter(limpio[8])));
        }

        public static string DescripcionMotivo(string motivo)
        {
            switch (motivo)
            {
                case MOTIVO_ABONO: return "Abono o factura a cero: no hay nada que pagar.";
                case MOTIVO_NO_COMERCIAL: return "No es un proveedor comercial (retenciones de IRPF y similares).";
                case MOTIVO_SIN_EFECTOS: return "No tiene efectos en el extracto: no consta cuándo se pagó.";
                case MOTIVO_SIN_PAGO: return "Se liquidó sin un pago (con un abono, una regularización o un traspaso).";
                case MOTIVO_EXTRANJERO: return "Proveedor extranjero (IVA intracomunitario o de fuera de la Unión), con este criterio.";
                default: return null;
            }
        }

        /// <param name="desde">Primer día del periodo de PAGO.</param>
        /// <param name="hasta">Último día del periodo de pago, incluido.</param>
        /// <param name="criterioDetalle">El del detalle; null o desconocido = el mejor.</param>
        public static PlazoPagoProveedoresDTO Calcular(IEnumerable<FacturaProveedorPlazo> facturas, DateTime desde, DateTime hasta, DateTime hoy,
            bool detalle = false, string criterioDetalle = null)
        {
            desde = desde.Date;
            hasta = hasta.Date;
            DateTime corte = hasta <= hoy.Date ? hasta : hoy.Date;
            List<FacturaProveedorPlazo> lista = (facturas ?? Enumerable.Empty<FacturaProveedorPlazo>()).Where(f => f != null).ToList();
            Dictionary<string, List<Clasificada>> clasificadas = criterios.ToDictionary(c => c.Clave, c => Clasificar(lista, c, desde, corte));

            var resultado = new PlazoPagoProveedoresDTO
            {
                Desde = desde,
                Hasta = hasta,
                FechaCorte = corte,
                DiasMaximos = DIAS_MAXIMOS,
                Objetivo = OBJETIVO,
                Criterios = criterios.Select(c => Resumir(c, clasificadas[c.Clave])).ToList()
            };
            // OrderByDescending es estable: a igualdad gana el primero de la lista. Se compara SIN redondear.
            CriterioPlazoPagoDTO mejor = resultado.Criterios.OrderByDescending(c => c.Total == 0 ? -1M : (decimal)c.EnPlazo / c.Total).First();
            mejor.EsElMejor = true;
            resultado.MejorCriterio = mejor.Criterio;
            resultado.CriterioDelDetalle = NormalizarCriterio(criterioDetalle) ?? mejor.Criterio;
            if (detalle)
            {
                List<Clasificada> elegidas = clasificadas[resultado.CriterioDelDetalle];
                resultado.Proveedores = PorProveedor(elegidas);
                resultado.Facturas = elegidas.Select(ADto)
                    .OrderBy(f => f.Situacion == PAGADA ? 0 : f.Situacion == PENDIENTE ? 1 : 2)
                    .ThenByDescending(f => f.Dias).ThenBy(f => f.Proveedor, StringComparer.Ordinal).ThenBy(f => f.Documento, StringComparer.Ordinal)
                    .ToList();
            }
            int repetidos = clasificadas[FACTURA_TODOS].Where(c => c.Situacion != EXCLUIDA)
                .GroupBy(c => (c.Factura.Proveedor, c.Factura.Documento)).Count(g => g.Count() > 1);
            if (repetidos > 0)
            {
                resultado.Avisos.Add($"Hay {repetidos.ToString(CultureInfo.InvariantCulture)} números de documento con más de una factura del mismo proveedor: " +
                    "sus pagos no se pueden separar y todas llevan la fecha del último. Compruébelas.");
            }
            return resultado;
        }

        private static List<Clasificada> Clasificar(List<FacturaProveedorPlazo> facturas, Criterio criterio, DateTime desde, DateTime corte)
        {
            var resultado = new List<Clasificada>();
            foreach (FacturaProveedorPlazo f in facturas)
            {
                if (f.FechaContable.Date > corte)
                {
                    continue;
                }
                (string situacion, string motivo) = Situacion(f, criterio, corte);
                // Las pendientes salen todas, sean de cuando sean; lo pagado, por el último pago, y lo que se excluye sin pago, por su fecha.
                DateTime referencia = (f.UltimoPago ?? f.FechaContable).Date;
                if (situacion != PENDIENTE && (referencia < desde || referencia > corte))
                {
                    continue;
                }
                DateTime inicio = (criterio.DesdeAlbaran ? f.FechaAlbaran ?? f.FechaFactura : f.FechaFactura).Date;
                resultado.Add(new Clasificada
                {
                    Factura = f,
                    Situacion = situacion,
                    Motivo = motivo,
                    Inicio = inicio,
                    Dias = ((situacion == PAGADA ? f.UltimoPago.Value.Date : corte) - inicio).Days
                });
            }
            return resultado;
        }

        private static (string Situacion, string Motivo) Situacion(FacturaProveedorPlazo f, Criterio criterio, DateTime corte)
        {
            if (f.Importe <= 0)
            {
                return (EXCLUIDA, MOTIVO_ABONO);
            }
            if (gruposNoComerciales.Contains(f.GrupoProveedor?.Trim() ?? string.Empty))
            {
                return (EXCLUIDA, MOTIVO_NO_COMERCIAL);
            }
            if (criterio.SinExtranjeros && EsExtranjero(f))
            {
                return (EXCLUIDA, MOTIVO_EXTRANJERO);
            }
            if (f.Efectos == 0)
            {
                return (EXCLUIDA, MOTIVO_SIN_EFECTOS);
            }
            if (f.EfectosPendientes > 0)
            {
                return (PENDIENTE, null);
            }
            if (f.EfectosPagados == 0 || !f.UltimoPago.HasValue)
            {
                return (EXCLUIDA, MOTIVO_SIN_PAGO);
            }
            // Pagada después del corte: en el corte aún se debía.
            return (f.UltimoPago.Value.Date > corte ? PENDIENTE : PAGADA, null);
        }

        private static CriterioPlazoPagoDTO Resumir(Criterio criterio, List<Clasificada> facturas)
        {
            List<Clasificada> pagadas = facturas.Where(f => f.Situacion == PAGADA).ToList();
            List<Clasificada> fuera = pagadas.Where(f => !f.EnPlazo).ToList();
            List<Clasificada> pendientes = facturas.Where(f => f.Situacion == PENDIENTE).ToList();
            List<Clasificada> pendientesFuera = pendientes.Where(f => !f.EnPlazo).ToList();
            int enPlazo = pagadas.Count - fuera.Count;
            decimal importeTotal = pagadas.Sum(f => f.Factura.Importe);
            decimal importeFuera = fuera.Sum(f => f.Factura.Importe);
            int necesarias = (int)Math.Ceiling(pagadas.Count * OBJETIVO / 100M);
            return new CriterioPlazoPagoDTO
            {
                Criterio = criterio.Clave,
                Descripcion = criterio.Descripcion,
                Total = pagadas.Count,
                EnPlazo = enPlazo,
                FueraDePlazo = fuera.Count,
                PorcentajeNumero = Porcentaje(enPlazo, pagadas.Count),
                ImporteTotal = importeTotal,
                ImporteEnPlazo = importeTotal - importeFuera,
                ImporteFueraDePlazo = importeFuera,
                PorcentajeImporte = Porcentaje(importeTotal - importeFuera, importeTotal),
                MediaDias = Media(pagadas),
                CumpleObjetivo = pagadas.Count > 0 && enPlazo >= necesarias,
                FaltanParaObjetivo = Math.Max(0, necesarias - enPlazo),
                SinAlbaran = criterio.DesdeAlbaran ? pagadas.Count(f => !f.Factura.FechaAlbaran.HasValue) : 0,
                Tramos = Tramos(fuera),
                Pendientes = pendientes.Count,
                PendientesFueraDePlazo = pendientesFuera.Count,
                ImportePendientesFueraDePlazo = pendientesFuera.Sum(f => f.Factura.Importe),
                Exclusiones = facturas.Where(f => f.Situacion == EXCLUIDA).GroupBy(f => f.Motivo)
                    .OrderBy(g => g.Key, StringComparer.Ordinal)
                    .Select(g => new ExclusionPlazoPagoDTO
                    {
                        Motivo = g.Key,
                        Descripcion = DescripcionMotivo(g.Key),
                        Facturas = g.Count(),
                        Importe = g.Sum(f => f.Factura.Importe)
                    }).ToList()
            };
        }

        private static List<TramoPlazoPagoDTO> Tramos(List<Clasificada> fuera)
        {
            var resultado = new List<TramoPlazoPagoDTO>();
            int anterior = DIAS_MAXIMOS;
            foreach ((string nombre, int hasta) in tramos)
            {
                List<Clasificada> suyas = fuera.Where(f => f.Dias > anterior && f.Dias <= hasta).ToList();
                resultado.Add(new TramoPlazoPagoDTO { Tramo = nombre, Facturas = suyas.Count, Importe = suyas.Sum(f => f.Factura.Importe) });
                anterior = hasta;
            }
            return resultado;
        }

        /// <summary>Un proveedor por fila (los que tienen pagadas o pendientes fuera de plazo), de más a menos facturas tardías.</summary>
        private static List<ProveedorPlazoPagoDTO> PorProveedor(List<Clasificada> facturas)
            => facturas.Where(f => f.Situacion == PAGADA || (f.Situacion == PENDIENTE && !f.EnPlazo))
                .GroupBy(f => f.Factura.Proveedor)
                .Select(g =>
                {
                    List<Clasificada> pagadas = g.Where(f => f.Situacion == PAGADA).ToList();
                    List<Clasificada> fuera = pagadas.Where(f => !f.EnPlazo).ToList();
                    return new ProveedorPlazoPagoDTO
                    {
                        Proveedor = g.Key,
                        Nombre = g.Select(f => f.Factura.Nombre).FirstOrDefault(n => !string.IsNullOrEmpty(n)),
                        Facturas = pagadas.Count,
                        FueraDePlazo = fuera.Count,
                        ImporteFueraDePlazo = fuera.Sum(f => f.Factura.Importe),
                        MediaDias = Media(pagadas),
                        MediaDiasFueraDePlazo = Media(fuera),
                        EurosPorDiaDeMas = fuera.Sum(f => f.Factura.Importe * (f.Dias - DIAS_MAXIMOS)),
                        PendientesFueraDePlazo = g.Count(f => f.Situacion == PENDIENTE)
                    };
                })
                .OrderByDescending(p => p.FueraDePlazo).ThenByDescending(p => p.PendientesFueraDePlazo)
                .ThenBy(p => p.Proveedor, StringComparer.Ordinal)
                .ToList();

        private static FacturaPlazoPagoDTO ADto(Clasificada c)
        {
            bool excluida = c.Situacion == EXCLUIDA;
            return new FacturaPlazoPagoDTO
            {
                Proveedor = c.Factura.Proveedor,
                Nombre = c.Factura.Nombre,
                Nif = c.Factura.Nif,
                Documento = c.Factura.Documento,
                DocumentoProveedor = c.Factura.DocumentoProveedor,
                FechaFactura = c.Factura.FechaFactura.Date,
                FechaAlbaran = c.Factura.FechaAlbaran?.Date,
                FechaInicio = c.Inicio,
                FechaPago = c.Situacion == PENDIENTE ? null : c.Factura.UltimoPago?.Date,
                Dias = excluida ? (int?)null : c.Dias,
                EnPlazo = excluida ? (bool?)null : c.EnPlazo,
                Importe = c.Factura.Importe,
                Efectos = c.Factura.Efectos,
                Situacion = c.Situacion,
                MotivoExclusion = DescripcionMotivo(c.Motivo)
            };
        }

        private static decimal? Porcentaje(decimal parte, decimal total)
            => total == 0 ? (decimal?)null : RoundingHelper.DosDecimalesRound(100M * parte / total);

        private static decimal? Media(List<Clasificada> facturas)
            => facturas.Count == 0 ? (decimal?)null : RoundingHelper.DosDecimalesRound((decimal)facturas.Sum(f => (long)f.Dias) / facturas.Count);
    }
}
