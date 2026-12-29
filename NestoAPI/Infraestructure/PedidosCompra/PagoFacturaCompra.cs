using NestoAPI.Infraestructure.Contabilidad;
using NestoAPI.Infraestructure.Exceptions;
using NestoAPI.Infraestructure.ExtractosProveedor;
using NestoAPI.Models;
using NestoAPI.Models.Bancos;
using NestoAPI.Models.PedidosCompra;
using System;
using System.Collections.Generic;
using System.Data;
using System.Data.SqlClient;
using System.Linq;
using System.Net;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.PedidosCompra
{
    // NestoAPI#939 (épica Nesto#660, Carlos 29/12/26): al crear la factura de un proveedor, dejarla además PAGADA POR BANCO (Banco + FechaApunte)
    // o LIQUIDADA CON UN PAGO YA CONTABILIZADO (LiquidarConOrden), en la misma transacción. Lo usan los dos caminos que crean factura de compra:
    // api/PedidosCompra/CrearAlbaranYFactura (CreadorFacturaCompra) y api/PedidosCompra/{empresa}/{pedido}/Factura (ServicioFacturaPedidoCompra).
    // Detalle en docs/claude/compras.md.

    /// <summary>Lo que se pide hacer con la factura (ya validado). Null = nada: la factura queda pendiente de pago, como siempre.</summary>
    public class OpcionesPagoFacturaCompra
    {
        public const string CODIGO_PETICION = "PAGO_FACTURA_COMPRA_INVALIDO";

        public string Banco { get; private set; }
        public DateTime? FechaApunte { get; private set; }
        public int? LiquidarConOrden { get; private set; }
        public bool PorBanco => Banco != null;

        /// <summary>Null si no se pide nada; 400 de usted si la combinación no vale.</summary>
        public static OpcionesPagoFacturaCompra De(string banco, DateTime? fechaApunte, int? liquidarConOrden, bool crearPago = false)
        {
            string elBanco = string.IsNullOrWhiteSpace(banco) ? null : banco.Trim();
            if (elBanco == null && !fechaApunte.HasValue && !liquidarConOrden.HasValue)
            {
                return null;
            }
            string error = null;
            if (liquidarConOrden.HasValue && (elBanco != null || fechaApunte.HasValue))
            {
                error = "Elija una de las dos cosas: pagar la factura por un banco o liquidarla con un pago ya contabilizado, pero no las dos a la vez.";
            }
            else if (crearPago)
            {
                error = "No se puede pedir a la vez CrearPago y el pago por banco o la liquidación con un movimiento: elija uno.";
            }
            else if (liquidarConOrden.HasValue && liquidarConOrden.Value <= 0)
            {
                error = "Indique el número de orden del movimiento del extracto del proveedor con el que quiere liquidar la factura.";
            }
            else if (!liquidarConOrden.HasValue && elBanco == null)
            {
                error = "Indique el banco por el que se paga la factura.";
            }
            else if (!liquidarConOrden.HasValue && !fechaApunte.HasValue)
            {
                error = "Indique la fecha del apunte del banco.";
            }
            else if (elBanco != null && elBanco.Length > 3)
            {
                error = $"El banco «{elBanco}» no es válido: su número tiene como mucho tres caracteres.";
            }
            if (error != null)
            {
                throw new NestoBusinessException(error, new ErrorContext { ErrorCode = CODIGO_PETICION }) { StatusCode = HttpStatusCode.BadRequest };
            }
            return new OpcionesPagoFacturaCompra { Banco = elBanco, FechaApunte = fechaApunte?.Date, LiquidarConOrden = liquidarConOrden };
        }

        public static OpcionesPagoFacturaCompra De(CrearFacturaCmpRequest request)
            => request == null ? null : De(request.Banco, request.FechaApunte, request.LiquidarConOrden, request.CrearPago);
    }

    /// <summary>El pago o la liquidación de la factura: el previsto (ensayo) o el hecho.</summary>
    public class PagoFacturaCompraDTO
    {
        /// <summary>«Banco» o «Liquidacion».</summary>
        public string Tipo { get; set; }
        public string Banco { get; set; }
        public string NombreBanco { get; set; }
        public DateTime? FechaApunte { get; set; }
        public string Concepto { get; set; }
        /// <summary>Solo «Banco»: el proveedor y el banco (al revés si la factura es un abono).</summary>
        public List<ApunteAsientoPrevisualizacionDTO> Asiento { get; set; } = new List<ApunteAsientoPrevisualizacionDTO>();
        /// <summary>Solo «Banco» y de verdad: el asiento del pago (null en el ensayo).</summary>
        public int? AsientoPago { get; set; }
        /// <summary>Solo «Liquidacion»: el movimiento elegido.</summary>
        public int? LiquidarConOrden { get; set; }
        public string DocumentoMovimiento { get; set; }
        public string ConceptoMovimiento { get; set; }
        public DateTime? FechaMovimiento { get; set; }
        /// <summary>Con su signo en el extracto (un pago es negativo), antes y después de liquidar.</summary>
        public decimal? PendienteMovimiento { get; set; }
        public decimal? PendienteMovimientoDespues { get; set; }
        /// <summary>Lo pagado o liquidado de la factura, en positivo.</summary>
        public decimal Importe { get; set; }
        /// <summary>Lo que se queda sin pagar de la factura, con su signo (0 = pagada entera).</summary>
        public decimal PendienteFactura { get; set; }
        public string Mensaje { get; set; }
    }

    public class BancoPagoCompra
    {
        public string Numero { get; set; }
        public string Nombre { get; set; }
        public string CuentaContable { get; set; }
        /// <summary>PlanCuentas.Estado de su cuenta; null si la cuenta no está en el plan.</summary>
        public short? EstadoCuenta { get; set; }
    }

    /// <summary>Un movimiento de ExtractoProveedor.</summary>
    public class MovimientoProveedorCompra
    {
        public int Id { get; set; }
        public string Proveedor { get; set; }
        public string Contacto { get; set; }
        public string TipoApunte { get; set; }
        public string Documento { get; set; }
        public string DocumentoProveedor { get; set; }
        public string Concepto { get; set; }
        public DateTime Fecha { get; set; }
        public decimal ImportePdte { get; set; }
        public string Delegacion { get; set; }
        public string FormaVenta { get; set; }
        public bool Bloqueado { get; set; }
        public string NombreEstado { get; set; }
    }

    /// <summary>LA REGLA (pura): qué se paga o liquida, hasta dónde llega y qué lo impide.</summary>
    public static class ReglaPagoFacturaCompra
    {
        public const string TIPO_BANCO = "Banco";
        public const string TIPO_LIQUIDACION = "Liquidacion";
        public const string BANCO_NO_EXISTE = "BANCO_NO_EXISTE";
        public const string BANCO_SIN_CUENTA = "BANCO_SIN_CUENTA";
        public const string MOVIMIENTO_NO_EXISTE = "MOVIMIENTO_NO_EXISTE";
        public const string MOVIMIENTO_DE_OTRO_PROVEEDOR = "MOVIMIENTO_DE_OTRO_PROVEEDOR";
        public const string MOVIMIENTO_SIN_PENDIENTE = "MOVIMIENTO_SIN_PENDIENTE";
        public const string MOVIMIENTO_MISMO_SIGNO = "MOVIMIENTO_MISMO_SIGNO";
        public const string MOVIMIENTO_TIPO_NO_VALIDO = "MOVIMIENTO_TIPO_NO_VALIDO";
        public const string MOVIMIENTO_BLOQUEADO = "MOVIMIENTO_BLOQUEADO";
        public const string PAGO_MENOR_QUE_FACTURA = "PAGO_MENOR_QUE_FACTURA";
        public const string PAGO_MAYOR_QUE_FACTURA = "PAGO_MAYOR_QUE_FACTURA";
        public const string FACTURA_SIN_IMPORTE = "FACTURA_SIN_IMPORTE_QUE_PAGAR";
        public const string PAGO_VARIOS_VENCIMIENTOS = "PAGO_VARIOS_VENCIMIENTOS";

        private static string Limpia(string texto) => ReglaPrevisualizacionFacturaCompra.Limpia(texto);
        private static string Euros(decimal importe) => ReglaPrevisualizacionFacturaCompra.Euros(importe);

        private static void Aviso(List<AvisoFacturaCompraDTO> avisos, string codigo, string mensaje, bool bloquea = true)
            => avisos.Add(new AvisoFacturaCompraDTO { Codigo = codigo, Mensaje = mensaje, Bloquea = bloquea });

        /// <summary>Lo que impide usar ese banco (sin nada que ver con la factura).</summary>
        public static List<AvisoFacturaCompraDTO> AvisosBanco(OpcionesPagoFacturaCompra opciones, BancoPagoCompra banco, string empresa)
        {
            var avisos = new List<AvisoFacturaCompraDTO>();
            string cuenta = Limpia(banco?.CuentaContable);
            if (banco == null)
            {
                Aviso(avisos, BANCO_NO_EXISTE, $"No existe el banco {opciones.Banco} en la empresa {empresa}.");
            }
            else if (cuenta == null)
            {
                Aviso(avisos, BANCO_SIN_CUENTA, $"El banco {opciones.Banco} no tiene cuenta contable en su ficha: no se puede contabilizar el pago.");
            }
            else if (!banco.EstadoCuenta.HasValue)
            {
                Aviso(avisos, ReglaPrevisualizacionFacturaCompra.CUENTA_NO_EXISTE,
                    $"La cuenta {cuenta} del banco {opciones.Banco} no existe en el plan de cuentas de la empresa {empresa}.");
            }
            else if (banco.EstadoCuenta.Value < Constantes.Cuentas.ESTADO_ACTIVA)
            {
                Aviso(avisos, ReglaPrevisualizacionFacturaCompra.CUENTA_ANULADA,
                    $"La cuenta {cuenta} del banco {opciones.Banco} está anulada en el plan de cuentas.");
            }
            return avisos;
        }

        /// <summary>
        /// Lo que impide liquidar con ese movimiento. <paramref name="importeFactura"/> (con su signo; null = aún no se sabe) solo para el signo.
        /// Son las comprobaciones de prdLiquidarProv, que varias las rechaza en silencio, más el tipo de apunte.
        /// </summary>
        public static List<AvisoFacturaCompraDTO> AvisosMovimiento(int orden, MovimientoProveedorCompra movimiento, string proveedor, decimal? importeFactura, string empresa)
        {
            var avisos = new List<AvisoFacturaCompraDTO>();
            if (movimiento == null)
            {
                Aviso(avisos, MOVIMIENTO_NO_EXISTE, $"No existe el movimiento {orden} en el extracto de proveedores de la empresa {empresa}.");
                return avisos;
            }
            if (!string.Equals(Limpia(movimiento.Proveedor), Limpia(proveedor), StringComparison.OrdinalIgnoreCase))
            {
                Aviso(avisos, MOVIMIENTO_DE_OTRO_PROVEEDOR,
                    $"El movimiento {orden} es del proveedor {Limpia(movimiento.Proveedor)} y la factura es del {Limpia(proveedor)}: tienen que ser del mismo.");
                return avisos;
            }
            string tipo = Limpia(movimiento.TipoApunte);
            if (tipo != Constantes.TiposExtractoCliente.PAGO && tipo != Constantes.TiposExtractoCliente.CARTERA)
            {
                // Con un tipo 0 o 1 prdLiquidarProv contabiliza un asiento _LIQ, y lo hace sin usuario
                Aviso(avisos, MOVIMIENTO_TIPO_NO_VALIDO,
                    $"El movimiento {orden} no es un pago ni un efecto (tipo de apunte {tipo}): no se puede liquidar la factura con él desde aquí.");
            }
            if (movimiento.Bloqueado)
            {
                Aviso(avisos, MOVIMIENTO_BLOQUEADO, $"El movimiento {orden} tiene un estado que impide liquidarlo" +
                    (Limpia(movimiento.NombreEstado) == null ? "." : $" ({Limpia(movimiento.NombreEstado)})."));
            }
            if (movimiento.ImportePdte == 0)
            {
                Aviso(avisos, MOVIMIENTO_SIN_PENDIENTE, $"El movimiento {orden} ya no tiene importe pendiente: está liquidado.");
            }
            else if (importeFactura.HasValue && importeFactura.Value != 0
                && !ContabilidadService.EsParLiquidable(importeFactura.Value, movimiento.ImportePdte))
            {
                Aviso(avisos, MOVIMIENTO_MISMO_SIGNO, importeFactura.Value > 0
                    ? $"El movimiento {orden} tiene {Euros(movimiento.ImportePdte)} pendientes de pagar al proveedor: para liquidar la factura tiene que ser un pago o un abono."
                    : $"El movimiento {orden} tiene {Euros(movimiento.ImportePdte)} a nuestro favor: un abono solo se puede liquidar con algo pendiente de pagar.");
            }
            return avisos;
        }

        /// <summary>
        /// Cuánto del movimiento va a cada vencimiento, en orden y hasta donde llegue (los importes con su signo; el resultado, con el de la
        /// factura). Es lo que hace prdLiquidarProv de uno en uno: el menor queda a 0 y el otro, con la diferencia.
        /// </summary>
        public static List<decimal> Repartir(decimal pendienteMovimiento, IEnumerable<decimal> vencimientos)
        {
            decimal queda = Math.Abs(pendienteMovimiento);
            var reparto = new List<decimal>();
            foreach (decimal vencimiento in vencimientos ?? Enumerable.Empty<decimal>())
            {
                decimal parte = vencimiento != 0 && Math.Sign(vencimiento) != Math.Sign(pendienteMovimiento) ? Math.Min(queda, Math.Abs(vencimiento)) : 0;
                queda -= parte;
                reparto.Add(vencimiento < 0 ? -parte : parte);
            }
            return reparto;
        }

        /// <summary>
        /// El pago por banco: un solo apunte por todo lo que se debe (así cuadra con el movimiento del banco), con
        /// <see cref="ReglaApuntePagoProveedor"/>. <paramref name="efecto"/>: el primer vencimiento (en el ensayo, aún sin nº de orden ni factura).
        /// </summary>
        public static PagoFacturaCompraDTO PorBanco(OpcionesPagoFacturaCompra opciones, BancoPagoCompra banco, ExtractoProveedorDTO efecto,
            IReadOnlyCollection<decimal> vencimientos, List<AvisoFacturaCompraDTO> avisos, out PreContabilidad linea, string usuario = null, string empresa = null)
        {
            decimal total = vencimientos.Sum();
            linea = ReglaApuntePagoProveedor.Crear(efecto, -total, opciones.FechaApunte.Value, Limpia(banco?.CuentaContable), usuario, empresa);
            if (total == 0)
            {
                Aviso(avisos, FACTURA_SIN_IMPORTE, "La factura no tiene nada que pagar.");
            }
            else if (vencimientos.Count(v => v != 0) > 1)
            {
                Aviso(avisos, PAGO_VARIOS_VENCIMIENTOS, $"La factura tiene {vencimientos.Count(v => v != 0)} vencimientos: se pagan todos, " +
                    $"{Euros(Math.Abs(total))}, en un solo apunte del banco.", bloquea: false);
            }
            return new PagoFacturaCompraDTO
            {
                Tipo = TIPO_BANCO,
                Banco = opciones.Banco,
                NombreBanco = Limpia(banco?.Nombre),
                FechaApunte = opciones.FechaApunte,
                Concepto = linea.Concepto,
                Asiento = new List<ApunteAsientoPrevisualizacionDTO>
                {
                    new ApunteAsientoPrevisualizacionDTO { TipoCuenta = ReglaPrevisualizacionFacturaCompra.TIPO_CUENTA_PROVEEDOR, Cuenta = linea.Nº_Cuenta,
                        Concepto = linea.Concepto, Debe = linea.Debe, Haber = linea.Haber },
                    new ApunteAsientoPrevisualizacionDTO { TipoCuenta = ReglaPrevisualizacionFacturaCompra.TIPO_CUENTA_CONTABLE, Cuenta = linea.Contrapartida,
                        Concepto = linea.Concepto, Debe = linea.Haber, Haber = linea.Debe }
                },
                Importe = Math.Abs(total),
                PendienteFactura = 0,
                Mensaje = (total < 0 ? "Devolución de " : "Pago de ") + $"{Euros(Math.Abs(total))} por el banco {opciones.Banco}" +
                    $"{(Limpia(banco?.Nombre) == null ? string.Empty : $" ({Limpia(banco.Nombre)})")} con fecha {ReglaPrevisualizacionFacturaCompra.Dia(opciones.FechaApunte.Value)}."
            };
        }

        /// <summary>La liquidación con un movimiento que ya está: hasta donde llegue el menor de los dos, y se dice.</summary>
        public static PagoFacturaCompraDTO ConMovimiento(int orden, MovimientoProveedorCompra movimiento, IReadOnlyCollection<decimal> vencimientos,
            List<AvisoFacturaCompraDTO> avisos)
        {
            decimal total = vencimientos.Sum();
            decimal pendiente = movimiento?.ImportePdte ?? 0;
            decimal liquidado = Repartir(pendiente, vencimientos).Sum();
            decimal quedaFactura = total - liquidado;
            decimal quedaMovimiento = pendiente + liquidado;
            string mensaje = $"Se liquidan {Euros(Math.Abs(liquidado))} con el movimiento {orden}.";
            if (total == 0)
            {
                Aviso(avisos, FACTURA_SIN_IMPORTE, "La factura no tiene nada que liquidar.");
            }
            else if (liquidado != 0 && quedaFactura != 0)
            {
                string texto = $"El movimiento {orden} no llega para toda la factura: se liquidan {Euros(Math.Abs(liquidado))} y quedan pendientes " +
                    $"{Euros(Math.Abs(quedaFactura))} de la factura.";
                Aviso(avisos, PAGO_MENOR_QUE_FACTURA, texto, bloquea: false);
                mensaje = texto;
            }
            else if (liquidado != 0 && quedaMovimiento != 0)
            {
                string texto = $"El movimiento {orden} es mayor que la factura: se liquidan {Euros(Math.Abs(liquidado))} y al movimiento le quedan " +
                    $"{Euros(Math.Abs(quedaMovimiento))} pendientes.";
                Aviso(avisos, PAGO_MAYOR_QUE_FACTURA, texto, bloquea: false);
                mensaje = texto;
            }
            return new PagoFacturaCompraDTO
            {
                Tipo = TIPO_LIQUIDACION,
                LiquidarConOrden = orden,
                DocumentoMovimiento = Limpia(movimiento?.Documento),
                ConceptoMovimiento = Limpia(movimiento?.Concepto),
                FechaMovimiento = movimiento?.Fecha,
                PendienteMovimiento = movimiento?.ImportePdte,
                PendienteMovimientoDespues = movimiento == null ? (decimal?)null : quedaMovimiento,
                Importe = Math.Abs(liquidado),
                PendienteFactura = quedaFactura,
                Mensaje = mensaje
            };
        }
    }

    /// <summary>La BD del pago de la factura (sustituible en los tests).</summary>
    public interface IRepositorioPagoFacturaCompra
    {
        Task<BancoPagoCompra> LeerBanco(string empresa, string banco);
        /// <summary>Null si no existe. <paramref name="bloqueando"/>: UPDLOCK, dentro de la transacción.</summary>
        Task<MovimientoProveedorCompra> LeerMovimiento(string empresa, int orden, bool bloqueando);
        /// <summary>Los vencimientos pendientes (cartera) de la factura recién creada, por fecha.</summary>
        Task<List<MovimientoProveedorCompra>> LeerVencimientos(string empresa, string proveedor, int factura, int asiento);
        /// <summary>El apunte del proveedor del pago recién contabilizado; null si no se encuentra.</summary>
        Task<MovimientoProveedorCompra> LeerPago(string empresa, string proveedor, int factura, int asientoPago);
        /// <summary>Escribe la línea y la contabiliza en la transacción de quien llama. Devuelve el asiento.</summary>
        Task<int> Contabilizar(PreContabilidad linea);
        Task Liquidar(string empresa, int origen, int destino);
    }

    /// <summary>
    /// El pago o la liquidación de una factura de compra. <see cref="Prever"/> no escribe nada; <see cref="Aplicar"/> va DENTRO de la
    /// transacción que ha creado la factura y lanza si algo no queda como se esperaba, para que esa transacción se deshaga entera.
    /// </summary>
    public class ServicioPagoFacturaCompra
    {
        public const string CODIGO_NO_SE_PUEDE = "PAGO_FACTURA_COMPRA_NO_POSIBLE";

        private readonly IRepositorioPagoFacturaCompra repositorio;

        public ServicioPagoFacturaCompra(IRepositorioPagoFacturaCompra repositorio)
        {
            this.repositorio = repositorio ?? throw new ArgumentNullException(nameof(repositorio));
        }

        /// <summary>Añade a la previsión de la factura la de su pago (y sus avisos). Sin opciones, no toca nada.</summary>
        public async Task Prever(string empresa, OpcionesPagoFacturaCompra opciones, PrevisualizacionFacturaCompraDTO factura)
        {
            if (opciones == null)
            {
                return;
            }
            List<decimal> vencimientos = factura.Vencimientos.Select(v => v.Importe).ToList();
            if (opciones.PorBanco)
            {
                BancoPagoCompra banco = await repositorio.LeerBanco(empresa, opciones.Banco).ConfigureAwait(false);
                factura.Avisos.AddRange(ReglaPagoFacturaCompra.AvisosBanco(opciones, banco, empresa));
                factura.Pago = ReglaPagoFacturaCompra.PorBanco(opciones, banco,
                    new ExtractoProveedorDTO { Proveedor = factura.Proveedor, DocumentoProveedor = factura.FacturaProveedor }, vencimientos, factura.Avisos, out _);
            }
            else
            {
                int orden = opciones.LiquidarConOrden.Value;
                MovimientoProveedorCompra movimiento = await repositorio.LeerMovimiento(empresa, orden, bloqueando: false).ConfigureAwait(false);
                List<AvisoFacturaCompraDTO> avisos = ReglaPagoFacturaCompra.AvisosMovimiento(orden, movimiento, factura.Proveedor, factura.Total, empresa);
                // Si no vale, no se prevé ninguna liquidación (ni se enseñan los datos de otro proveedor)
                factura.Pago = ReglaPagoFacturaCompra.ConMovimiento(orden, avisos.Any() ? null : movimiento, vencimientos, avisos);
                if (factura.Pago.Importe == 0)
                {
                    factura.Pago.Mensaje = $"No se liquidaría nada con el movimiento {orden}.";
                }
                factura.Avisos.AddRange(avisos);
            }
            factura.PuedeContabilizarse = !factura.Avisos.Any(a => a.Bloquea);
        }

        /// <summary>Antes de abrir la transacción: 409 con lo que ya se ve que no puede ser (sin el importe, que aún no se sabe).</summary>
        public async Task ComprobarAntes(string empresa, string proveedor, OpcionesPagoFacturaCompra opciones)
        {
            LanzarSiBloquean(empresa, opciones.PorBanco
                ? ReglaPagoFacturaCompra.AvisosBanco(opciones, await repositorio.LeerBanco(empresa, opciones.Banco).ConfigureAwait(false), empresa)
                : ReglaPagoFacturaCompra.AvisosMovimiento(opciones.LiquidarConOrden.Value,
                    await repositorio.LeerMovimiento(empresa, opciones.LiquidarConOrden.Value, bloqueando: false).ConfigureAwait(false), proveedor, null, empresa));
        }

        /// <summary>Con la factura ya creada, en su misma transacción. Lanza si no se puede o si no queda como se esperaba.</summary>
        public async Task<PagoFacturaCompraDTO> Aplicar(string empresa, string proveedor, CrearFacturaCmpResponse factura, OpcionesPagoFacturaCompra opciones, string usuario)
        {
            List<MovimientoProveedorCompra> vencimientos = await repositorio.LeerVencimientos(empresa, proveedor, factura.Factura, factura.AsientoFactura).ConfigureAwait(false);
            return opciones.PorBanco
                ? await PagarPorBanco(empresa, proveedor, factura, vencimientos, opciones, usuario).ConfigureAwait(false)
                : await LiquidarConMovimiento(empresa, proveedor, factura, vencimientos, opciones.LiquidarConOrden.Value).ConfigureAwait(false);
        }

        private async Task<PagoFacturaCompraDTO> PagarPorBanco(string empresa, string proveedor, CrearFacturaCmpResponse factura,
            List<MovimientoProveedorCompra> vencimientos, OpcionesPagoFacturaCompra opciones, string usuario)
        {
            BancoPagoCompra banco = await repositorio.LeerBanco(empresa, opciones.Banco).ConfigureAwait(false);
            List<AvisoFacturaCompraDTO> avisos = ReglaPagoFacturaCompra.AvisosBanco(opciones, banco, empresa);
            MovimientoProveedorCompra primero = vencimientos.FirstOrDefault();
            PagoFacturaCompraDTO pago = ReglaPagoFacturaCompra.PorBanco(opciones, banco, new ExtractoProveedorDTO
            {
                Id = primero?.Id ?? 0,
                Proveedor = primero?.Proveedor ?? proveedor,
                Contacto = primero?.Contacto,
                Documento = primero?.Documento,
                DocumentoProveedor = primero?.DocumentoProveedor,
                Delegacion = primero?.Delegacion,
                FormaVenta = primero?.FormaVenta
            }, vencimientos.Select(v => v.ImportePdte).ToList(), avisos, out PreContabilidad linea, usuario, empresa);
            LanzarSiBloquean(empresa, avisos);

            int asiento = await repositorio.Contabilizar(linea).ConfigureAwait(false);
            if (asiento <= 0)
            {
                throw new InvalidOperationException($"No se ha podido contabilizar el pago de la factura {factura.Factura} (resultado {asiento}).");
            }
            pago.AsientoPago = asiento;

            // La línea ha liquidado el primer vencimiento (Liquidado); lo que sobra del pago va a los demás
            if (vencimientos.Count > 1)
            {
                MovimientoProveedorCompra apunte = await repositorio.LeerPago(empresa, proveedor, factura.Factura, asiento).ConfigureAwait(false);
                if (apunte == null)
                {
                    throw new InvalidOperationException($"No se encuentra en el extracto del proveedor el pago recién contabilizado (asiento {asiento}).");
                }
                foreach (MovimientoProveedorCompra vencimiento in vencimientos.Skip(1))
                {
                    await repositorio.Liquidar(empresa, apunte.Id, vencimiento.Id).ConfigureAwait(false);
                }
            }
            await Comprobar(empresa, proveedor, factura, 0).ConfigureAwait(false);
            return pago;
        }

        private async Task<PagoFacturaCompraDTO> LiquidarConMovimiento(string empresa, string proveedor, CrearFacturaCmpResponse factura,
            List<MovimientoProveedorCompra> vencimientos, int orden)
        {
            MovimientoProveedorCompra movimiento = await repositorio.LeerMovimiento(empresa, orden, bloqueando: true).ConfigureAwait(false);
            List<decimal> importes = vencimientos.Select(v => v.ImportePdte).ToList();
            List<AvisoFacturaCompraDTO> avisos = ReglaPagoFacturaCompra.AvisosMovimiento(orden, movimiento, proveedor, importes.Sum(), empresa);
            PagoFacturaCompraDTO pago = ReglaPagoFacturaCompra.ConMovimiento(orden, movimiento, importes, avisos);
            LanzarSiBloquean(empresa, avisos);

            List<decimal> reparto = ReglaPagoFacturaCompra.Repartir(movimiento.ImportePdte, importes);
            for (int i = 0; i < vencimientos.Count; i++)
            {
                if (reparto[i] != 0)
                {
                    await repositorio.Liquidar(empresa, orden, vencimientos[i].Id).ConfigureAwait(false);
                }
            }
            await Comprobar(empresa, proveedor, factura, pago.PendienteFactura).ConfigureAwait(false);
            MovimientoProveedorCompra despues = await repositorio.LeerMovimiento(empresa, orden, bloqueando: true).ConfigureAwait(false);
            if (despues?.ImportePdte != pago.PendienteMovimientoDespues)
            {
                throw new PostcondicionIncumplidaException($"Liquidar la factura {factura.Factura}",
                    $"el movimiento {orden} ha quedado con {despues?.ImportePdte} pendiente y se esperaba {pago.PendienteMovimientoDespues}.");
            }
            return pago;
        }

        /// <summary>La postcondición, dentro de la transacción: lo que queda pendiente de la factura es lo que se había dicho.</summary>
        private async Task Comprobar(string empresa, string proveedor, CrearFacturaCmpResponse factura, decimal pendienteEsperado)
        {
            decimal pendiente = (await repositorio.LeerVencimientos(empresa, proveedor, factura.Factura, factura.AsientoFactura).ConfigureAwait(false)).Sum(v => v.ImportePdte);
            if (pendiente != pendienteEsperado)
            {
                throw new PostcondicionIncumplidaException($"Pagar o liquidar la factura {factura.Factura}",
                    $"la factura ha quedado con {pendiente} pendiente y se esperaba {pendienteEsperado}.");
            }
        }

        private static void LanzarSiBloquean(string empresa, List<AvisoFacturaCompraDTO> avisos)
        {
            List<AvisoFacturaCompraDTO> bloquean = avisos.Where(a => a.Bloquea).ToList();
            if (bloquean.Any())
            {
                var ex = new NestoBusinessException(string.Join(" ", bloquean.Select(a => a.Mensaje)) + " No se ha creado nada.",
                    new ErrorContext { ErrorCode = CODIGO_NO_SE_PUEDE, Empresa = empresa }) { StatusCode = HttpStatusCode.Conflict };
                ex.Context.WithData("avisos", bloquean);
                throw ex;
            }
        }
    }

    /// <summary>La BD de verdad. El pago, por ContabilidadService (único sitio de prdContabilizar); la liquidación, por ProcedimientoLiquidarProveedor.</summary>
    internal class RepositorioPagoFacturaCompraSql : IRepositorioPagoFacturaCompra
    {
        private readonly NVEntities db;

        internal RepositorioPagoFacturaCompraSql(NVEntities db)
        {
            this.db = db ?? throw new ArgumentNullException(nameof(db));
        }

        internal const string SQL_BANCO = @"
SELECT RTRIM(b.[Número]) AS Numero, RTRIM(b.[Descripción]) AS Nombre, RTRIM(b.[Cuenta Contable]) AS CuentaContable, p.Estado AS EstadoCuenta
FROM Bancos b WITH (NOLOCK)
LEFT JOIN PlanCuentas p WITH (NOLOCK) ON p.Empresa = b.Empresa AND p.[Nº Cuenta] = b.[Cuenta Contable]
WHERE b.Empresa = @p0 AND b.[Número] = @p1";

        private const string COLUMNAS = @"
SELECT e.[NºOrden] AS Id, RTRIM(e.[Número]) AS Proveedor, RTRIM(e.Contacto) AS Contacto, RTRIM(e.TipoApunte) AS TipoApunte, RTRIM(e.[NºDocumento]) AS Documento,
       RTRIM(e.[NºDocumentoProv]) AS DocumentoProveedor, RTRIM(e.Concepto) AS Concepto, e.Fecha AS Fecha, CAST(e.ImportePdte AS decimal(19, 4)) AS ImportePdte,
       RTRIM(e.[Delegación]) AS Delegacion, RTRIM(e.FormaVenta) AS FormaVenta, ";

        internal const string SQL_MOVIMIENTO = COLUMNAS + @"CAST(ISNULL(s.[BloquearLiquidación], 0) AS bit) AS Bloqueado, RTRIM(s.[Descripción]) AS NombreEstado
FROM ExtractoProveedor e WITH ({BLOQUEO})
LEFT JOIN EstadosExtracto s WITH (NOLOCK) ON s.Empresa = e.Empresa AND s.[Número] = e.Estado
WHERE e.Empresa = @p0 AND e.[NºOrden] = @p1";

        // Lo que acaba de escribir esta misma transacción: sin NOLOCK
        internal const string SQL_DE_LA_FACTURA = COLUMNAS + @"CAST(0 AS bit) AS Bloqueado, CAST(NULL AS varchar(50)) AS NombreEstado
FROM ExtractoProveedor e
WHERE e.Empresa = @p0 AND e.[Número] = @p1 AND e.TipoApunte = @p2 AND e.[NºDocumento] = @p3 AND e.Asiento = @p4 AND e.ImportePdte <> 0
ORDER BY e.FechaVto, e.[NºOrden]";

        public Task<BancoPagoCompra> LeerBanco(string empresa, string banco)
            => db.Database.SqlQuery<BancoPagoCompra>(SQL_BANCO, Char("@p0", empresa, 3), Char("@p1", banco, 3)).FirstOrDefaultAsync();

        public Task<MovimientoProveedorCompra> LeerMovimiento(string empresa, int orden, bool bloqueando)
            => db.Database.SqlQuery<MovimientoProveedorCompra>(SQL_MOVIMIENTO.Replace("{BLOQUEO}", bloqueando ? "UPDLOCK, ROWLOCK" : "NOLOCK"),
                Char("@p0", empresa, 3), Int("@p1", orden)).FirstOrDefaultAsync();

        public Task<List<MovimientoProveedorCompra>> LeerVencimientos(string empresa, string proveedor, int factura, int asiento)
            => DeLaFactura(empresa, proveedor, Constantes.TiposExtractoCliente.CARTERA, factura, asiento);

        public async Task<MovimientoProveedorCompra> LeerPago(string empresa, string proveedor, int factura, int asientoPago)
            => (await DeLaFactura(empresa, proveedor, Constantes.TiposExtractoCliente.PAGO, factura, asientoPago).ConfigureAwait(false)).FirstOrDefault();

        private Task<List<MovimientoProveedorCompra>> DeLaFactura(string empresa, string proveedor, string tipoApunte, int factura, int asiento)
            => db.Database.SqlQuery<MovimientoProveedorCompra>(SQL_DE_LA_FACTURA, Char("@p0", empresa, 3), Char("@p1", proveedor, 10),
                Char("@p2", tipoApunte, 3), Char("@p3", factura.ToString(), 10), Int("@p4", asiento)).ToListAsync();

        public Task<int> Contabilizar(PreContabilidad linea)
            => new ContabilidadService().CrearLineasYContabilizarDiario(new List<PreContabilidad> { linea }, db);

        public Task Liquidar(string empresa, int origen, int destino) => ProcedimientoLiquidarProveedor.Liquidar(db, empresa, origen, destino);

        private static SqlParameter Char(string nombre, string valor, int longitud)
            => new SqlParameter(nombre, SqlDbType.Char, longitud) { Value = (object)valor?.Trim() ?? DBNull.Value };

        private static SqlParameter Int(string nombre, int valor) => new SqlParameter(nombre, SqlDbType.Int) { Value = valor };
    }
}
