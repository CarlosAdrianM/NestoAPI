using NestoAPI.Infraestructure.Facturas;
using NestoAPI.Models;
using NestoAPI.Models.Facturas;
using NestoAPI.Models.PedidosCompra;
using System;
using System.Collections.Generic;
using System.Data.Entity;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.PedidosCompra
{
    // Épica Nesto#660 «Factura de proveedor» (Carlos 17/12/26): cómo quedaría una factura de compra ANTES de contabilizarla. La usan el ensayo
    // de api/PedidosCompra/CrearAlbaranYFactura (NestoAPI#930) y el de api/PedidosCompra/{empresa}/{pedido}/Factura (NestoAPI#929).
    // Detalle en docs/claude/compras.md.

    /// <summary>Un aviso del ensayo. <c>Bloquea</c> = la real no se haría (o el procedimiento la rechazaría).</summary>
    public class AvisoFacturaCompraDTO
    {
        public string Codigo { get; set; }
        public string Mensaje { get; set; }
        public bool Bloquea { get; set; }
    }

    public class LineaPrevisualizacionFacturaCompraDTO
    {
        /// <summary>NºOrden de la línea (0 si el pedido aún no existe).</summary>
        public int Id { get; set; }
        public string TipoLinea { get; set; }
        public string Producto { get; set; }
        public string Texto { get; set; }
        public int Cantidad { get; set; }
        /// <summary>La cuenta de gasto o compra a la que iría (null si no se sabe: inmovilizado o grupo sin cuenta de compras).</summary>
        public string Cuenta { get; set; }
        public string NombreCuenta { get; set; }
        public string CodigoIva { get; set; }
        /// <summary>0,21 = 21 %.</summary>
        public decimal PorcentajeIva { get; set; }
        public decimal BaseImponible { get; set; }
        public string Delegacion { get; set; }
        public string FormaVenta { get; set; }
        public string Departamento { get; set; }
        public string CentroCoste { get; set; }
    }

    public class VencimientoPrevisualizacionDTO
    {
        public DateTime Fecha { get; set; }
        public decimal Importe { get; set; }
        public string FormaPago { get; set; }
    }

    public class ApunteAsientoPrevisualizacionDTO
    {
        /// <summary>«Proveedor» (la cuenta es el nº de proveedor) o «Contable».</summary>
        public string TipoCuenta { get; set; }
        public string Cuenta { get; set; }
        public string Concepto { get; set; }
        public decimal Debe { get; set; }
        public decimal Haber { get; set; }
    }

    public class PrevisualizacionFacturaCompraDTO
    {
        public string Empresa { get; set; }
        public int? Pedido { get; set; }
        public string Proveedor { get; set; }
        public string FacturaProveedor { get; set; }
        public DateTime Fecha { get; set; }
        public List<LineaPrevisualizacionFacturaCompraDTO> Lineas { get; set; } = new List<LineaPrevisualizacionFacturaCompraDTO>();
        public List<ImportePorTipoIvaDTO> ImportesPorTipoIva { get; set; } = new List<ImportePorTipoIvaDTO>();
        public decimal BaseImponible { get; set; }
        /// <summary>
        /// Lo que se debe al proveedor: bases e IVA por tipo MENOS el IRPF (como prdCrearFacturaCmp y como LinPedidoCmp.Total). Sin IRPF,
        /// la suma de los tipos de siempre.
        /// </summary>
        public decimal Total { get; set; }
        /// <summary>NestoAPI#933 (aditivo): bases más IVA, antes de restar el IRPF (el «total factura» de un profesional).</summary>
        public decimal TotalAntesIrpf { get; set; }
        /// <summary>NestoAPI#933 (aditivo): el IRPF retenido, round(sum(base × % IRPF), 2); va al proveedor de IRPF de la empresa.</summary>
        public decimal ImporteIrpf { get; set; }
        /// <summary>El que indicó quien llama (el del PDF), si lo indicó.</summary>
        public decimal? TotalEsperado { get; set; }
        public List<VencimientoPrevisualizacionDTO> Vencimientos { get; set; } = new List<VencimientoPrevisualizacionDTO>();
        /// <summary>
        /// El asiento que se espera: gasto o compra al Debe por cuenta, IVA soportado por tipo y el proveedor al Haber (al revés si es un
        /// abono). Lo contabiliza el procedimiento: esto es la previsión con las cuentas de las líneas, de los grupos y de ParametrosIVA.
        /// </summary>
        public List<ApunteAsientoPrevisualizacionDTO> Asiento { get; set; } = new List<ApunteAsientoPrevisualizacionDTO>();
        public List<AvisoFacturaCompraDTO> Avisos { get; set; } = new List<AvisoFacturaCompraDTO>();
        /// <summary>La primera fecha de compras permitida, si la de la factura está cerrada.</summary>
        public DateTime? FechaPropuesta { get; set; }
        /// <summary>NestoAPI#939: el pago por banco o la liquidación previstos (null si no se piden).</summary>
        public PagoFacturaCompraDTO Pago { get; set; }
        /// <summary>Sin avisos que bloqueen.</summary>
        public bool PuedeContabilizarse { get; set; }
    }

    /// <summary>Una línea tal como entra en la regla (del pedido guardado o del que llega en la petición).</summary>
    public class LineaEntradaFacturaCompra
    {
        public int Id { get; set; }
        public string TipoLinea { get; set; }
        public string Producto { get; set; }
        public string Grupo { get; set; }
        public string Texto { get; set; }
        public int Cantidad { get; set; }
        public decimal BaseImponible { get; set; }
        public string CodigoIva { get; set; }
        /// <summary>El que trae la línea (0,21); se usa si ParametrosIVA no tiene la combinación.</summary>
        public decimal PorcentajeIva { get; set; }
        /// <summary>Bruto (precio × cantidad) y descuentos en tanto por uno, tal como los usa el procedimiento para el asiento.</summary>
        public decimal Bruto { get; set; }
        public decimal DescuentoProducto { get; set; }
        public decimal DescuentoProveedor { get; set; }
        public decimal DescuentoLinea { get; set; }
        public decimal DescuentoPP { get; set; }
        /// <summary>LinPedidoCmp.[% IRPF] (0,15 = 15 %).</summary>
        public decimal PorcentajeIrpf { get; set; }
        public string Delegacion { get; set; }
        public string FormaVenta { get; set; }
        public string Departamento { get; set; }
        public string CentroCoste { get; set; }
    }

    public class CuentaPlanCompra
    {
        public string Cuenta { get; set; }
        public string Nombre { get; set; }
        public short Estado { get; set; }
    }

    /// <summary>Las cuentas de un grupo de producto para compras (GruposProducto).</summary>
    public class CuentasGrupoCompra
    {
        public string Grupo { get; set; }
        public string CtaCompras { get; set; }
        public string CtaAbonosCmp { get; set; }
        public string CtaDescuentosCmp { get; set; }
    }

    /// <summary>Las cuentas de la empresa que usa el procedimiento (Empresas): descuentos y proveedor de IRPF.</summary>
    public class CuentasEmpresaCompra
    {
        public string CtaDtoProveedor { get; set; }
        public string CtaDescuentoCmp { get; set; }
        public string CtaDtoPPCmp { get; set; }
        public string ProveedorIrpf { get; set; }
        public string ContactoProveedorIrpf { get; set; }
    }

    public class ParametroIvaCompra
    {
        public string CodigoIva { get; set; }
        /// <summary>0,21 = 21 %.</summary>
        public decimal PorcentajeIva { get; set; }
        public decimal PorcentajeRecargo { get; set; }
        public string CuentaSoportado { get; set; }
        public string CuentaRecargoSoportado { get; set; }
    }

    public class PlazoPagoCompra
    {
        public string Plazo { get; set; }
        public int NumeroPlazos { get; set; }
        public int DiasPrimerPlazo { get; set; }
        public int MesesPrimerPlazo { get; set; }
        public int DiasEntrePlazos { get; set; }
        public int MesesEntrePlazos { get; set; }
        /// <summary>Pronto pago del plazo (0,02 = 2 %), el que pone CrearPedido si el pedido no lo trae.</summary>
        public decimal DtoProntoPago { get; set; }
    }

    /// <summary>Todo lo que necesita la regla (leído antes: la regla no toca la BD).</summary>
    public class EntradaPrevisualizacionFacturaCompra
    {
        public string Empresa { get; set; }
        public int? Pedido { get; set; }
        public string Proveedor { get; set; }
        public string FacturaProveedor { get; set; }
        public DateTime Fecha { get; set; }
        public string FormaPago { get; set; }
        public string Plazo { get; set; }
        /// <summary>Null si el plazo no existe.</summary>
        public PlazoPagoCompra PlazoPago { get; set; }
        /// <summary>El de la cabecera; si es anterior a la fecha (o no hay), se calcula con el plazo.</summary>
        public DateTime? PrimerVencimiento { get; set; }
        public decimal? TotalEsperado { get; set; }
        public List<LineaEntradaFacturaCompra> Lineas { get; set; } = new List<LineaEntradaFacturaCompra>();
        /// <summary>Las cuentas del plan que se han encontrado (las que falten, no existen).</summary>
        public List<CuentaPlanCompra> CuentasPlan { get; set; } = new List<CuentaPlanCompra>();
        /// <summary>Grupo de producto → su cuenta de compras (GruposProducto.CtaCompras).</summary>
        public Dictionary<string, string> CuentasComprasGrupo { get; set; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        /// <summary>Grupo de producto → sus cuentas de abonos y de descuentos de compra (puede faltar: entonces no se prevén esos apuntes).</summary>
        public Dictionary<string, CuentasGrupoCompra> CuentasGrupo { get; set; } = new Dictionary<string, CuentasGrupoCompra>(StringComparer.OrdinalIgnoreCase);
        /// <summary>Null = no se ha leído (los descuentos de proveedor, compra y pronto pago y el IRPF quedan sin cuenta).</summary>
        public CuentasEmpresaCompra CuentasEmpresa { get; set; }
        /// <summary>ParametrosIVA del IVA de la cabecera (el del proveedor).</summary>
        public List<ParametroIvaCompra> ParametrosIva { get; set; } = new List<ParametroIvaCompra>();
        /// <summary>La factura ya contabilizada con ese proveedor y número, si la hay.</summary>
        public CrearFacturaCmpResponse YaRegistrada { get; set; }
        /// <summary>Null = no se ha comprobado (o la comprobación falló: decide el procedimiento).</summary>
        public ComprobacionFechaCompra ComprobacionFecha { get; set; }
    }

    /// <summary>
    /// LA REGLA (pura) de la previsión de una factura de compra: cuenta de cada línea (TipoLínea 2 = la cuenta que lleva; 1 = la cuenta de
    /// compras de su grupo; 3, inmovilizado, la pone el procedimiento; 0, texto, no cuenta), bases e IVA por tipo (<see cref="ReglaIvaPorTipoCompra"/>),
    /// vencimientos con el plazo, el asiento que se espera y los avisos: cuenta que no existe o anulada, factura ya registrada, total distinto
    /// del indicado y fecha de compras cerrada.
    /// </summary>
    public static class ReglaPrevisualizacionFacturaCompra
    {
        public const string CUENTA_NO_EXISTE = "CUENTA_NO_EXISTE";
        public const string CUENTA_ANULADA = "CUENTA_ANULADA";
        public const string SIN_CUENTA = "SIN_CUENTA";
        public const string FACTURA_YA_REGISTRADA = "FACTURA_YA_REGISTRADA";
        public const string TOTAL_DISTINTO = "TOTAL_DISTINTO";
        public const string FECHA_COMPRAS_CERRADA = "FECHA_COMPRAS_CERRADA";
        public const string PLAZO_NO_EXISTE = "PLAZO_NO_EXISTE";
        public const string SIN_LINEAS = "SIN_LINEAS";
        public const string INMOVILIZADO_CON_DESCUENTOS = "INMOVILIZADO_CON_DESCUENTOS";
        public const string RECARGO_EN_COMPRAS = "RECARGO_EN_COMPRAS";
        public const string IVA_SIN_CUENTA = "IVA_SIN_CUENTA";
        public const string IRPF_SIN_PROVEEDOR = "IRPF_SIN_PROVEEDOR";
        public const string DESCUENTO_PROVEEDOR_SIN_PREVER = "DESCUENTO_PROVEEDOR_SIN_PREVER";
        public const string TIPO_CUENTA_PROVEEDOR = "Proveedor";
        public const string TIPO_CUENTA_CONTABLE = "Contable";

        private static readonly CultureInfo es = CultureInfo.GetCultureInfo("es-ES");

        public static string Euros(decimal importe) => importe.ToString("N2", es) + " €";
        public static string Dia(DateTime fecha) => fecha.ToString("dd/MM/yyyy", es);

        public static bool LlevaImporte(string tipoLinea)
            => Limpia(tipoLinea) != Constantes.TiposLineaCompra.TEXTO && Limpia(tipoLinea) != null;

        /// <summary>La cuenta de gasto o compra de la línea, o null si no se sabe.</summary>
        public static string CuentaDeLinea(LineaEntradaFacturaCompra linea, IReadOnlyDictionary<string, string> cuentasComprasGrupo)
        {
            string tipo = Limpia(linea?.TipoLinea);
            if (tipo == Constantes.TiposLineaCompra.CUENTA_CONTABLE)
            {
                return Limpia(linea.Producto);
            }
            if (tipo == Constantes.TiposLineaCompra.PRODUCTO)
            {
                string grupo = Limpia(linea.Grupo);
                return grupo != null && cuentasComprasGrupo != null && cuentasComprasGrupo.TryGetValue(grupo, out string cuenta) ? Limpia(cuenta) : null;
            }
            return null;
        }

        /// <summary>Las cuentas del plan que hay que leer: las de las líneas y las del IVA.</summary>
        public static List<string> CuentasALeer(IEnumerable<LineaEntradaFacturaCompra> lineas, IReadOnlyDictionary<string, string> cuentasComprasGrupo, IEnumerable<ParametroIvaCompra> parametrosIva)
            => (lineas ?? Enumerable.Empty<LineaEntradaFacturaCompra>()).Where(l => LlevaImporte(l.TipoLinea)).Select(l => CuentaDeLinea(l, cuentasComprasGrupo))
                .Concat((parametrosIva ?? Enumerable.Empty<ParametroIvaCompra>()).SelectMany(p => new[] { Limpia(p.CuentaSoportado), Limpia(p.CuentaRecargoSoportado) }))
                .Where(c => c != null)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

        public static PrevisualizacionFacturaCompraDTO Construir(EntradaPrevisualizacionFacturaCompra e)
        {
            var r = new PrevisualizacionFacturaCompraDTO
            {
                Empresa = Limpia(e.Empresa),
                Pedido = e.Pedido,
                Proveedor = Limpia(e.Proveedor),
                FacturaProveedor = Limpia(e.FacturaProveedor),
                Fecha = e.Fecha.Date,
                TotalEsperado = e.TotalEsperado
            };
            Dictionary<string, CuentaPlanCompra> plan = (e.CuentasPlan ?? new List<CuentaPlanCompra>())
                .Where(c => Limpia(c?.Cuenta) != null)
                .GroupBy(c => Limpia(c.Cuenta), StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            Dictionary<string, ParametroIvaCompra> ivas = (e.ParametrosIva ?? new List<ParametroIvaCompra>())
                .Where(p => Limpia(p?.CodigoIva) != null)
                .GroupBy(p => Limpia(p.CodigoIva), StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var grupos = new Dictionary<string, string>(e.CuentasComprasGrupo ?? new Dictionary<string, string>(), StringComparer.OrdinalIgnoreCase);

            var importes = new List<(LineaPrevisualizacionFacturaCompraDTO Linea, ImporteLineaCompra Importe, ParametroIvaCompra Iva)>();
            var entradas = new List<LineaEntradaFacturaCompra>();
            var cuentasAvisadas = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (LineaEntradaFacturaCompra l in (e.Lineas ?? new List<LineaEntradaFacturaCompra>()).Where(x => x != null && LlevaImporte(x.TipoLinea)))
            {
                string cuenta = CuentaDeLinea(l, grupos);
                ivas.TryGetValue(Limpia(l.CodigoIva) ?? string.Empty, out ParametroIvaCompra iva);
                var linea = new LineaPrevisualizacionFacturaCompraDTO
                {
                    Id = l.Id,
                    TipoLinea = Limpia(l.TipoLinea),
                    Producto = Limpia(l.Producto),
                    Texto = Limpia(l.Texto),
                    Cantidad = l.Cantidad,
                    Cuenta = cuenta,
                    NombreCuenta = cuenta != null && plan.TryGetValue(cuenta, out CuentaPlanCompra delPlan) ? Limpia(delPlan.Nombre) : null,
                    CodigoIva = Limpia(l.CodigoIva),
                    PorcentajeIva = iva?.PorcentajeIva ?? l.PorcentajeIva,
                    BaseImponible = l.BaseImponible,
                    Delegacion = Limpia(l.Delegacion),
                    FormaVenta = Limpia(l.FormaVenta),
                    Departamento = Limpia(l.Departamento),
                    CentroCoste = Limpia(l.CentroCoste)
                };
                r.Lineas.Add(linea);
                importes.Add((linea, new ImporteLineaCompra
                {
                    BaseImponible = l.BaseImponible,
                    PorcentajeIva = linea.PorcentajeIva,
                    PorcentajeRecargo = iva?.PorcentajeRecargo ?? 0,
                    PorcentajeIrpf = l.PorcentajeIrpf
                }, iva));
                entradas.Add(l);
                if (linea.TipoLinea == Constantes.TiposLineaCompra.INMOVILIZADO && TieneDescuentos(l))
                {
                    r.Avisos.Add(new AvisoFacturaCompraDTO
                    {
                        Codigo = INMOVILIZADO_CON_DESCUENTOS,
                        Mensaje = $"La línea de inmovilizado «{linea.Texto ?? linea.Producto}» lleva descuentos: el procedimiento no admite inmovilizado con descuentos. Quíteselos y ponga el precio neto.",
                        Bloquea = true
                    });
                }
                AvisoCuenta(r, cuenta, plan, cuentasAvisadas, $"de la línea «{linea.Texto ?? linea.Producto}»");
                if (cuenta == null && linea.TipoLinea == Constantes.TiposLineaCompra.PRODUCTO)
                {
                    r.Avisos.Add(new AvisoFacturaCompraDTO
                    {
                        Codigo = SIN_CUENTA,
                        Mensaje = $"El grupo {Limpia(l.Grupo) ?? "(sin grupo)"} del producto {linea.Producto} no tiene cuenta de compras: la pondrá el procedimiento.",
                        Bloquea = false
                    });
                }
            }

            if (!r.Lineas.Any())
            {
                r.Avisos.Add(new AvisoFacturaCompraDTO { Codigo = SIN_LINEAS, Mensaje = "No hay líneas con importe que facturar.", Bloquea = true });
            }

            r.ImportesPorTipoIva = ReglaIvaPorTipoCompra.PorTipo(importes.Select(i => i.Importe));
            r.BaseImponible = r.ImportesPorTipoIva.Sum(t => t.BaseImponible);
            r.TotalAntesIrpf = ReglaIvaPorTipoCompra.TotalAntesIrpf(importes.Select(i => i.Importe));
            r.ImporteIrpf = ReglaIvaPorTipoCompra.Irpf(importes.Select(i => i.Importe));
            r.Total = r.TotalAntesIrpf - r.ImporteIrpf;

            // Cuentas del IVA que se van a usar, y lo que el procedimiento rechaza con su IVA
            foreach (ParametroIvaCompra iva in importes.Where(i => i.Iva != null).Select(i => i.Iva).Distinct())
            {
                if (Limpia(iva.CuentaRecargoSoportado) != null || iva.PorcentajeRecargo != 0)
                {
                    r.Avisos.Add(new AvisoFacturaCompraDTO
                    {
                        Codigo = RECARGO_EN_COMPRAS,
                        Mensaje = $"El IVA {Limpia(iva.CodigoIva)} del proveedor lleva recargo de equivalencia y el recargo no se admite en compras. Revise el IVA del pedido o de ParametrosIVA.",
                        Bloquea = true
                    });
                }
                if (iva.PorcentajeIva != 0 && Limpia(iva.CuentaSoportado) == null)
                {
                    r.Avisos.Add(new AvisoFacturaCompraDTO
                    {
                        Codigo = IVA_SIN_CUENTA,
                        Mensaje = $"El IVA {Limpia(iva.CodigoIva)} ({iva.PorcentajeIva * 100:0.##} %) no tiene cuenta de IVA soportado en ParametrosIVA: el procedimiento no puede contabilizarlo.",
                        Bloquea = true
                    });
                }
                else if (iva.PorcentajeIva != 0)
                {
                    AvisoCuenta(r, Limpia(iva.CuentaSoportado), plan, cuentasAvisadas, $"del IVA soportado {Limpia(iva.CodigoIva)}");
                }
            }
            if (r.ImporteIrpf != 0 && (Limpia(e.CuentasEmpresa?.ProveedorIrpf) == null || Limpia(e.CuentasEmpresa?.ContactoProveedorIrpf) == null))
            {
                r.Avisos.Add(new AvisoFacturaCompraDTO
                {
                    Codigo = IRPF_SIN_PROVEEDOR,
                    Mensaje = $"La factura lleva {Euros(r.ImporteIrpf)} de IRPF y la empresa {r.Empresa} no tiene proveedor de IRPF (Empresas.ProveedorIRPF): el procedimiento no puede contabilizarlo.",
                    Bloquea = true
                });
            }

            r.Asiento = Asiento(r, importes.Select(i => (i.Linea, i.Iva)).ToList(), entradas, e, plan, cuentasAvisadas);

            if (e.YaRegistrada != null)
            {
                r.Avisos.Add(new AvisoFacturaCompraDTO
                {
                    Codigo = FACTURA_YA_REGISTRADA,
                    Mensaje = $"La factura {r.FacturaProveedor} del proveedor {r.Proveedor} ya está registrada (factura {e.YaRegistrada.Factura}" +
                        (e.YaRegistrada.AsientoFactura > 0 ? $", asiento {e.YaRegistrada.AsientoFactura}" : string.Empty) + ").",
                    Bloquea = true
                });
            }

            if (e.TotalEsperado.HasValue && !CoincideTotal(r, e.TotalEsperado.Value))
            {
                r.Avisos.Add(new AvisoFacturaCompraDTO
                {
                    Codigo = TOTAL_DISTINTO,
                    Mensaje = MensajeTotalDistinto(r.Total, e.TotalEsperado.Value),
                    Bloquea = false
                });
            }

            if (e.ComprobacionFecha != null && !e.ComprobacionFecha.EsValida)
            {
                r.FechaPropuesta = e.ComprobacionFecha.FechaPropuesta;
                r.Avisos.Add(new AvisoFacturaCompraDTO
                {
                    Codigo = FECHA_COMPRAS_CERRADA,
                    Mensaje = e.ComprobacionFecha.FechaPropuesta.HasValue
                        ? FechaCompraNoPermitidaException.Mensaje(r.Fecha, e.ComprobacionFecha.FechaPropuesta.Value)
                        : $"Las compras están cerradas el {Dia(r.Fecha)} y no hay una fecha permitida que proponer.",
                    Bloquea = true
                });
            }

            r.Vencimientos = Vencimientos(e, r);
            r.PuedeContabilizarse = !r.Avisos.Any(a => a.Bloquea);
            return r;
        }

        public static string MensajeTotalDistinto(decimal total, decimal esperado)
            => $"El total calculado ({Euros(total)}) no coincide con el indicado ({Euros(esperado)}): diferencia de {Euros(total - esperado)}.";

        /// <summary>
        /// ¿El total indicado (el del PDF) es el de la previsión? Vale lo que se debe al proveedor y, si hay IRPF, también el total antes de
        /// restarlo (las facturas de profesionales dicen los dos).
        /// </summary>
        public static bool CoincideTotal(PrevisualizacionFacturaCompraDTO r, decimal esperado)
            => r != null && (esperado == r.Total || (r.ImporteIrpf != 0 && esperado == r.TotalAntesIrpf));

        /// <summary>¿La línea lleva algún descuento (el procedimiento no los admite en inmovilizado)?</summary>
        public static bool TieneDescuentos(LineaEntradaFacturaCompra l)
            => l != null && (l.DescuentoProducto != 0 || l.DescuentoProveedor != 0 || l.DescuentoLinea != 0 || l.DescuentoPP != 0);

        private static decimal R2(decimal importe) => RoundingHelper.DosDecimalesRound(importe);

        /// <summary>Un bruto de 0 con base (una línea que no lo trae): se toma la base, sin descuentos que separar.</summary>
        private static decimal BrutoDe(LineaEntradaFacturaCompra l)
            => l.Bruto == 0 && l.BaseImponible != 0 && !TieneDescuentos(l) ? l.BaseImponible : l.Bruto;

        private static void AvisoCuenta(PrevisualizacionFacturaCompraDTO r, string cuenta, Dictionary<string, CuentaPlanCompra> plan, HashSet<string> avisadas, string deQue)
        {
            if (cuenta == null || avisadas.Contains(cuenta))
            {
                return;
            }
            if (!plan.TryGetValue(cuenta, out CuentaPlanCompra delPlan))
            {
                _ = avisadas.Add(cuenta);
                r.Avisos.Add(new AvisoFacturaCompraDTO
                {
                    Codigo = CUENTA_NO_EXISTE,
                    Mensaje = $"La cuenta {cuenta} {deQue} no existe en el plan de cuentas de la empresa {r.Empresa}.",
                    Bloquea = true
                });
            }
            else if (delPlan.Estado < Constantes.Cuentas.ESTADO_ACTIVA)
            {
                _ = avisadas.Add(cuenta);
                string nombre = Limpia(delPlan.Nombre);
                r.Avisos.Add(new AvisoFacturaCompraDTO
                {
                    Codigo = CUENTA_ANULADA,
                    Mensaje = $"La cuenta {cuenta}{(nombre == null ? string.Empty : $" ({nombre})")} {deQue} está anulada en el plan de cuentas.",
                    Bloquea = true
                });
            }
        }

        /// <summary>
        /// El asiento como prdCrearFacturaCmp: líneas de producto con el BRUTO (round por línea) a la cuenta de compras del grupo (los negativos
        /// al Haber en su cuenta de abonos), el descuento de producto al Haber en la de descuentos del grupo, los de proveedor, compra y pronto
        /// pago en las de la empresa (con sus mismas fórmulas en cadena), las líneas de cuenta con su base, el inmovilizado con su base, el IVA por
        /// tipo, el IRPF al proveedor de IRPF y el proveedor por lo que se le debe (todo al otro lado en un abono).
        /// </summary>
        private static List<ApunteAsientoPrevisualizacionDTO> Asiento(PrevisualizacionFacturaCompraDTO r, List<(LineaPrevisualizacionFacturaCompraDTO Linea, ParametroIvaCompra Iva)> lineas,
            List<LineaEntradaFacturaCompra> entradas, EntradaPrevisualizacionFacturaCompra e, Dictionary<string, CuentaPlanCompra> plan, HashSet<string> cuentasAvisadas)
        {
            var apuntes = new List<ApunteAsientoPrevisualizacionDTO>();
            string concepto = $"S/Fra. {r.FacturaProveedor}".Trim();
            var grupos = e.CuentasGrupo ?? new Dictionary<string, CuentasGrupoCompra>(StringComparer.OrdinalIgnoreCase);
            CuentasGrupoCompra Grupo(LineaEntradaFacturaCompra l) => Limpia(l.Grupo) != null && grupos.TryGetValue(Limpia(l.Grupo), out CuentasGrupoCompra g) ? g : null;

            var productos = new List<(LineaPrevisualizacionFacturaCompraDTO Linea, LineaEntradaFacturaCompra Entrada)>();
            for (int i = 0; i < lineas.Count; i++)
            {
                if (lineas[i].Linea.TipoLinea == Constantes.TiposLineaCompra.PRODUCTO)
                {
                    productos.Add((lineas[i].Linea, entradas[i]));
                }
            }

            // Compras: el bruto de cada línea redondeado, por cuenta (los positivos al Debe en la de compras; los negativos al Haber en la de abonos)
            foreach (var g in productos.Where(x => R2(BrutoDe(x.Entrada)) >= 0).GroupBy(x => x.Linea.Cuenta ?? "?"))
            {
                apuntes.Add(Apunte(TIPO_CUENTA_CONTABLE, g.Key == "?" ? null : g.Key, concepto, g.Sum(x => R2(BrutoDe(x.Entrada))), alDebe: true));
            }
            foreach (var g in productos.Where(x => R2(BrutoDe(x.Entrada)) < 0).GroupBy(x => Limpia(Grupo(x.Entrada)?.CtaAbonosCmp) ?? x.Linea.Cuenta ?? "?"))
            {
                apuntes.Add(Apunte(TIPO_CUENTA_CONTABLE, g.Key == "?" ? null : g.Key, $"{concepto} abono", -g.Sum(x => R2(BrutoDe(x.Entrada))), alDebe: false));
            }

            // Descuento de producto: al Haber en la cuenta de descuentos de compra del grupo
            foreach (var g in productos.GroupBy(x => Limpia(Grupo(x.Entrada)?.CtaDescuentosCmp) ?? "?"))
            {
                decimal dto = g.Sum(x => R2(BrutoDe(x.Entrada) * x.Entrada.DescuentoProducto));
                if (dto != 0)
                {
                    string cuenta = g.Key == "?" ? null : g.Key;
                    AvisoCuenta(r, cuenta, plan, cuentasAvisadas, "de descuentos de compra del grupo");
                    apuntes.Add(Apunte(TIPO_CUENTA_CONTABLE, cuenta, $"{concepto} descuento producto", dto, alDebe: false));
                }
            }

            // Proveedor, compra y pronto pago, en cadena como el procedimiento
            List<LineaEntradaFacturaCompra> conDto = productos.Select(x => x.Entrada).ToList();
            decimal producto = conDto.Sum(l => R2(BrutoDe(l) * l.DescuentoProducto));
            decimal a = conDto.Sum(l => R2(BrutoDe(l) * (1 - (1 - l.DescuentoProducto) * (1 - l.DescuentoProveedor))));
            decimal b = conDto.Sum(l => R2(BrutoDe(l) * (1 - (1 - l.DescuentoProducto) * (1 - l.DescuentoProveedor) * (1 - l.DescuentoLinea))));
            decimal c = conDto.Sum(l => R2(BrutoDe(l) * (1 - (1 - l.DescuentoProducto) * (1 - l.DescuentoProveedor) * (1 - l.DescuentoLinea) * (1 - l.DescuentoPP))));
            if (conDto.Any(l => l.DescuentoProveedor != 0))
            {
                // El procedimiento lo cuenta también dentro del de compra: no se sabe con seguridad cómo quedará
                r.Avisos.Add(new AvisoFacturaCompraDTO
                {
                    Codigo = DESCUENTO_PROVEEDOR_SIN_PREVER,
                    Mensaje = "Hay líneas con descuento de proveedor: el asiento previsto no incluye los apuntes de descuento de proveedor ni de compra, que hará el procedimiento a su manera. Revise el asiento después de contabilizar.",
                    Bloquea = false
                });
            }
            else if (b - producto != 0)
            {
                string cuenta = Limpia(e.CuentasEmpresa?.CtaDescuentoCmp);
                AvisoCuenta(r, cuenta, plan, cuentasAvisadas, "de descuentos de compra de la empresa");
                apuntes.Add(Apunte(TIPO_CUENTA_CONTABLE, cuenta, $"{concepto} descuento compra", b - producto, alDebe: false));
            }
            if (c - b != 0)
            {
                string cuenta = Limpia(e.CuentasEmpresa?.CtaDtoPPCmp);
                AvisoCuenta(r, cuenta, plan, cuentasAvisadas, "de descuento por pronto pago de la empresa");
                apuntes.Add(Apunte(TIPO_CUENTA_CONTABLE, cuenta, $"{concepto} descuento pronto pago", c - b, alDebe: false));
            }

            // Líneas de cuenta (una por línea, con su base) e inmovilizado (con su base; la cuenta la pone el procedimiento)
            for (int i = 0; i < lineas.Count; i++)
            {
                LineaPrevisualizacionFacturaCompraDTO l = lineas[i].Linea;
                if (l.TipoLinea == Constantes.TiposLineaCompra.CUENTA_CONTABLE && R2(l.BaseImponible) != 0)
                {
                    apuntes.Add(Apunte(TIPO_CUENTA_CONTABLE, l.Cuenta, l.Texto ?? concepto, R2(l.BaseImponible), alDebe: true));
                }
            }
            foreach (var g in lineas.Where(x => x.Linea.TipoLinea != Constantes.TiposLineaCompra.PRODUCTO && x.Linea.TipoLinea != Constantes.TiposLineaCompra.CUENTA_CONTABLE)
                .GroupBy(x => x.Linea.Cuenta ?? "?"))
            {
                apuntes.Add(Apunte(TIPO_CUENTA_CONTABLE, g.Key == "?" ? null : g.Key, concepto, g.Sum(x => R2(x.Linea.BaseImponible)), alDebe: true));
            }

            foreach (ImportePorTipoIvaDTO tipo in r.ImportesPorTipoIva.Where(t => t.ImporteIva != 0 || t.ImporteRecargo != 0))
            {
                ParametroIvaCompra iva = lineas.Where(x => x.Linea.PorcentajeIva == tipo.PorcentajeIva && x.Iva != null && x.Iva.PorcentajeRecargo == tipo.PorcentajeRecargo)
                    .Select(x => x.Iva).FirstOrDefault();
                if (tipo.ImporteIva != 0)
                {
                    apuntes.Add(Apunte(TIPO_CUENTA_CONTABLE, Limpia(iva?.CuentaSoportado), $"{concepto} IVA {tipo.PorcentajeIva * 100:0.##} %", tipo.ImporteIva, alDebe: true));
                }
                if (tipo.ImporteRecargo != 0)
                {
                    apuntes.Add(Apunte(TIPO_CUENTA_CONTABLE, Limpia(iva?.CuentaRecargoSoportado), $"{concepto} recargo {tipo.PorcentajeRecargo * 100:0.##} %", tipo.ImporteRecargo, alDebe: true));
                }
            }
            if (r.ImporteIrpf != 0)
            {
                // Al Haber del proveedor de IRPF si se retiene; con el signo cambiado al Debe si es negativo (como el procedimiento)
                apuntes.Add(Apunte(TIPO_CUENTA_PROVEEDOR, Limpia(e.CuentasEmpresa?.ProveedorIrpf), $"{concepto} IRPF", r.ImporteIrpf, alDebe: false));
            }
            apuntes.Add(Apunte(TIPO_CUENTA_PROVEEDOR, r.Proveedor, concepto, r.Total, alDebe: false));
            return apuntes;
        }

        private static ApunteAsientoPrevisualizacionDTO Apunte(string tipoCuenta, string cuenta, string concepto, decimal importe, bool alDebe)
        {
            // Un importe negativo (abono) va al otro lado, en positivo
            bool debe = importe >= 0 ? alDebe : !alDebe;
            decimal valor = Math.Abs(importe);
            return new ApunteAsientoPrevisualizacionDTO { TipoCuenta = tipoCuenta, Cuenta = cuenta, Concepto = concepto, Debe = debe ? valor : 0, Haber = debe ? 0 : valor };
        }

        /// <summary>Primer vencimiento: el de la cabecera si no es anterior a la factura; si no, fecha + días y meses del primer plazo.</summary>
        public static DateTime PrimerVencimiento(DateTime fecha, DateTime? deLaCabecera, PlazoPagoCompra plazo)
        {
            if (deLaCabecera.HasValue && deLaCabecera.Value.Date >= fecha.Date)
            {
                return deLaCabecera.Value.Date;
            }
            return plazo == null ? fecha.Date : fecha.Date.AddDays(plazo.DiasPrimerPlazo).AddMonths(plazo.MesesPrimerPlazo);
        }

        private static List<VencimientoPrevisualizacionDTO> Vencimientos(EntradaPrevisualizacionFacturaCompra e, PrevisualizacionFacturaCompraDTO r)
        {
            DateTime primero = PrimerVencimiento(r.Fecha, e.PrimerVencimiento, e.PlazoPago);
            string forma = Limpia(e.FormaPago);
            if (e.PlazoPago == null || e.PlazoPago.NumeroPlazos < 1)
            {
                if (Limpia(e.Plazo) != null)
                {
                    r.Avisos.Add(new AvisoFacturaCompraDTO
                    {
                        Codigo = PLAZO_NO_EXISTE,
                        Mensaje = $"El plazo de pago {Limpia(e.Plazo)} no existe: los vencimientos son orientativos (uno solo).",
                        Bloquea = false
                    });
                }
                return new List<VencimientoPrevisualizacionDTO> { new VencimientoPrevisualizacionDTO { Fecha = primero, Importe = r.Total, FormaPago = forma } };
            }
            // El mismo reparto que la factura de venta (GestorFacturas.CalcularVencimientos): partes iguales y el resto en el último
            var plazo = new PlazoPago
            {
                Nº_Plazos = (byte)Math.Min(byte.MaxValue, e.PlazoPago.NumeroPlazos),
                DíasEntrePlazos = (byte)Math.Min(byte.MaxValue, e.PlazoPago.DiasEntrePlazos),
                MesesEntrePlazos = (byte)Math.Min(byte.MaxValue, e.PlazoPago.MesesEntrePlazos)
            };
            return GestorFacturas.CalcularVencimientos(r.Total, plazo, forma, null, primero)
                .Select(v => new VencimientoPrevisualizacionDTO { Fecha = v.Vencimiento, Importe = v.Importe, FormaPago = v.FormaPago })
                .ToList();
        }

        public static string Limpia(string texto) => string.IsNullOrWhiteSpace(texto) ? null : texto.Trim();
    }

    /// <summary>Lo que hay que leer de la BD para la previsión (EF; una consulta por tabla).</summary>
    public interface ILectorDatosFacturaCompra
    {
        Task<PlazoPagoCompra> LeerPlazo(string empresa, string plazo);
        /// <summary>Las cuentas de compras, abonos y descuentos de compra de los grupos (GruposProducto).</summary>
        Task<List<CuentasGrupoCompra>> LeerCuentasGrupos(string empresa, IReadOnlyCollection<string> grupos);
        /// <summary>Las cuentas de descuentos y el proveedor de IRPF de la empresa (Empresas); null si no se encuentra.</summary>
        Task<CuentasEmpresaCompra> LeerCuentasEmpresa(string empresa);
        Task<List<ParametroIvaCompra>> LeerParametrosIva(string empresa, string ivaCabecera);
        Task<List<CuentaPlanCompra>> LeerCuentas(string empresa, IReadOnlyCollection<string> cuentas);
    }

    public class LectorDatosFacturaCompraSql : ILectorDatosFacturaCompra
    {
        private readonly NVEntities db;

        public LectorDatosFacturaCompraSql(NVEntities db)
        {
            this.db = db ?? throw new ArgumentNullException(nameof(db));
        }

        public async Task<PlazoPagoCompra> LeerPlazo(string empresa, string plazo)
        {
            string numero = ReglaPrevisualizacionFacturaCompra.Limpia(plazo);
            if (numero == null)
            {
                return null;
            }
            return await db.PlazosPago.AsNoTracking().Where(p => p.Empresa == empresa && p.Número == numero)
                .Select(p => new PlazoPagoCompra
                {
                    Plazo = p.Número,
                    NumeroPlazos = p.Nº_Plazos,
                    DiasPrimerPlazo = p.DíasPrimerPlazo,
                    MesesPrimerPlazo = p.MesesPrimerPlazo,
                    DiasEntrePlazos = p.DíasEntrePlazos,
                    MesesEntrePlazos = p.MesesEntrePlazos,
                    DtoProntoPago = p.DtoProntoPago
                }).FirstOrDefaultAsync().ConfigureAwait(false);
        }

        public async Task<List<CuentasGrupoCompra>> LeerCuentasGrupos(string empresa, IReadOnlyCollection<string> grupos)
        {
            List<string> lista = (grupos ?? new List<string>()).Where(g => g != null).Distinct().ToList();
            if (!lista.Any())
            {
                return new List<CuentasGrupoCompra>();
            }
            var filas = await db.GruposProductoes.AsNoTracking().Where(g => g.Empresa == empresa && lista.Contains(g.Número))
                .Select(g => new { g.Número, g.CtaCompras, g.CtaAbonosCmp, g.CtaDescuentosCmp }).ToListAsync().ConfigureAwait(false);
            return filas.Select(f => new CuentasGrupoCompra
            {
                Grupo = f.Número?.Trim(),
                CtaCompras = ReglaPrevisualizacionFacturaCompra.Limpia(f.CtaCompras),
                CtaAbonosCmp = ReglaPrevisualizacionFacturaCompra.Limpia(f.CtaAbonosCmp),
                CtaDescuentosCmp = ReglaPrevisualizacionFacturaCompra.Limpia(f.CtaDescuentosCmp)
            }).ToList();
        }

        public async Task<CuentasEmpresaCompra> LeerCuentasEmpresa(string empresa)
        {
            var fila = await db.Empresas.AsNoTracking().Where(x => x.Número == empresa)
                .Select(x => new { x.CtaDtoProveedor, x.CtaDescuentoCmp, x.CtaDtoPPCmp, x.ProveedorIRPF, x.ContactoProveedorIRPF })
                .FirstOrDefaultAsync().ConfigureAwait(false);
            return fila == null ? null : new CuentasEmpresaCompra
            {
                CtaDtoProveedor = ReglaPrevisualizacionFacturaCompra.Limpia(fila.CtaDtoProveedor),
                CtaDescuentoCmp = ReglaPrevisualizacionFacturaCompra.Limpia(fila.CtaDescuentoCmp),
                CtaDtoPPCmp = ReglaPrevisualizacionFacturaCompra.Limpia(fila.CtaDtoPPCmp),
                ProveedorIrpf = ReglaPrevisualizacionFacturaCompra.Limpia(fila.ProveedorIRPF),
                ContactoProveedorIrpf = ReglaPrevisualizacionFacturaCompra.Limpia(fila.ContactoProveedorIRPF)
            };
        }

        public async Task<List<ParametroIvaCompra>> LeerParametrosIva(string empresa, string ivaCabecera)
        {
            string iva = ReglaPrevisualizacionFacturaCompra.Limpia(ivaCabecera);
            if (iva == null)
            {
                return new List<ParametroIvaCompra>();
            }
            var filas = await db.ParametrosIVA.AsNoTracking().Where(p => p.Empresa == empresa && p.IVA_Cliente_Prov == iva)
                .Select(p => new { p.IVA_Producto, p.C__IVA, p.C__RE, p.CtaSoportado, p.CtaRecargoSoportado }).ToListAsync().ConfigureAwait(false);
            return filas.Select(p => new ParametroIvaCompra
            {
                CodigoIva = p.IVA_Producto?.Trim(),
                PorcentajeIva = (p.C__IVA ?? 0) / 100,
                PorcentajeRecargo = (p.C__RE ?? 0) / 100,
                CuentaSoportado = p.CtaSoportado?.Trim(),
                CuentaRecargoSoportado = p.CtaRecargoSoportado?.Trim()
            }).ToList();
        }

        public async Task<List<CuentaPlanCompra>> LeerCuentas(string empresa, IReadOnlyCollection<string> cuentas)
        {
            List<string> lista = (cuentas ?? new List<string>()).Where(c => c != null).Distinct().ToList();
            if (!lista.Any())
            {
                return new List<CuentaPlanCompra>();
            }
            return await db.PlanCuentas.AsNoTracking().Where(c => c.Empresa == empresa && lista.Contains(c.Nº_Cuenta))
                .Select(c => new CuentaPlanCompra { Cuenta = c.Nº_Cuenta, Nombre = c.Concepto, Estado = c.Estado }).ToListAsync().ConfigureAwait(false);
        }
    }

    /// <summary>Lee lo que haga falta y construye la previsión (núcleo común del ensayo de #930 y del de #929).</summary>
    public static class PrevisualizadorFacturaCompra
    {
        public static async Task<PrevisualizacionFacturaCompraDTO> Previsualizar(ILectorDatosFacturaCompra lector, EntradaPrevisualizacionFacturaCompra entrada, string ivaCabecera)
        {
            string empresa = entrada.Empresa;
            if (entrada.PlazoPago == null)
            {
                entrada.PlazoPago = await lector.LeerPlazo(empresa, entrada.Plazo).ConfigureAwait(false);
            }
            List<string> grupos = entrada.Lineas.Where(l => ReglaPrevisualizacionFacturaCompra.Limpia(l.TipoLinea) == Constantes.TiposLineaCompra.PRODUCTO)
                .Select(l => ReglaPrevisualizacionFacturaCompra.Limpia(l.Grupo)).Where(g => g != null).Distinct().ToList();
            List<CuentasGrupoCompra> cuentasGrupos = await lector.LeerCuentasGrupos(empresa, grupos).ConfigureAwait(false) ?? new List<CuentasGrupoCompra>();
            entrada.CuentasGrupo = cuentasGrupos.Where(g => ReglaPrevisualizacionFacturaCompra.Limpia(g?.Grupo) != null)
                .GroupBy(g => g.Grupo.Trim(), StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            entrada.CuentasComprasGrupo = entrada.CuentasGrupo.Values.Where(g => g.CtaCompras != null)
                .ToDictionary(g => g.Grupo.Trim(), g => g.CtaCompras, StringComparer.OrdinalIgnoreCase);
            entrada.CuentasEmpresa = await lector.LeerCuentasEmpresa(empresa).ConfigureAwait(false);
            entrada.ParametrosIva = await lector.LeerParametrosIva(empresa, ivaCabecera).ConfigureAwait(false);
            List<string> cuentas = ReglaPrevisualizacionFacturaCompra.CuentasALeer(entrada.Lineas, entrada.CuentasComprasGrupo, entrada.ParametrosIva)
                .Concat(entrada.CuentasGrupo.Values.SelectMany(g => new[] { g.CtaAbonosCmp, g.CtaDescuentosCmp }))
                .Concat(new[] { entrada.CuentasEmpresa?.CtaDescuentoCmp, entrada.CuentasEmpresa?.CtaDtoPPCmp, entrada.CuentasEmpresa?.CtaDtoProveedor })
                .Select(ReglaPrevisualizacionFacturaCompra.Limpia).Where(c => c != null).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            entrada.CuentasPlan = await lector.LeerCuentas(empresa, cuentas).ConfigureAwait(false);
            return ReglaPrevisualizacionFacturaCompra.Construir(entrada);
        }
    }
}
