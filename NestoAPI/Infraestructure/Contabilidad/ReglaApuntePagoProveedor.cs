using NestoAPI.Models;
using NestoAPI.Models.Bancos;
using System;

namespace NestoAPI.Infraestructure.Contabilidad
{
    /// <summary>
    /// NestoAPI#939 (Carlos 29/12/26): LA REGLA (pura) del apunte de un pago a proveedor contra un banco. Da lo mismo, campo a campo, que
    /// <c>ReglaPagoProveedor.CrearLineaPago</c> de Nesto (el cuadre de banco), que pasará a usarla en otra issue. Hoy la usa el pago de la
    /// factura de compra (<see cref="PedidosCompra.ServicioPagoFacturaCompra"/>). Quien contabilice un pago a proveedor en un sitio nuevo, por aquí.
    /// </summary>
    public static class ReglaApuntePagoProveedor
    {
        /// <param name="efecto">Lo que se paga (el movimiento pendiente del extracto del proveedor). Con Id 0 no se liquida contra nada.</param>
        /// <param name="importeMovimiento">Como lo da el banco: negativo = sale dinero (pago, al Debe del proveedor); positivo = entra (al Haber).</param>
        /// <param name="fecha">La del apunte del banco; no tiene por qué ser la de la factura.</param>
        /// <param name="cuentaBanco">Bancos.[Cuenta Contable]: la contrapartida.</param>
        /// <param name="usuario">Quien lo contabiliza: sin él, prdContabilizar puede dar «Fecha no permitida».</param>
        /// <param name="empresa">Null = la 1, como el cuadre de banco.</param>
        public static PreContabilidad Crear(ExtractoProveedorDTO efecto, decimal importeMovimiento, DateTime fecha, string cuentaBanco,
            string usuario = null, string empresa = null)
        {
            if (efecto == null)
            {
                throw new ArgumentNullException(nameof(efecto));
            }
            return new PreContabilidad
            {
                Empresa = string.IsNullOrWhiteSpace(empresa) ? Constantes.Empresas.EMPRESA_POR_DEFECTO : empresa.Trim(),
                Diario = Constantes.DiariosContables.CONCILIACION_BANCO,
                Asiento = 1,
                TipoApunte = Constantes.TiposExtractoCliente.PAGO,
                TipoCuenta = Constantes.Contabilidad.TiposCuenta.PROVEEDOR,
                Nº_Cuenta = efecto.Proveedor,
                Contacto = efecto.Contacto,
                Concepto = Concepto(efecto.DocumentoProveedor, efecto.Documento),
                Nº_Documento = efecto.Documento,
                NºDocumentoProv = efecto.DocumentoProveedor,
                Fecha = fecha.Date,
                FechaVto = fecha.Date,
                Delegación = efecto.Delegacion,
                FormaVenta = efecto.FormaVenta,
                FormaPago = Constantes.FormasPago.TRANSFERENCIA,
                Debe = importeMovimiento < 0 ? -importeMovimiento : 0,
                Haber = importeMovimiento > 0 ? importeMovimiento : 0,
                Liquidado = efecto.Id,
                Contrapartida = cuentaBanco,
                Usuario = usuario
            };
        }

        /// <summary>«N/Pago S/Fra.{documento del proveedor}[ - {nuestro documento}]», sin repetirlo si son el mismo.</summary>
        public static string Concepto(string documentoProveedor, string documento)
            => $"N/Pago S/Fra.{documentoProveedor}" +
                (!string.IsNullOrWhiteSpace(documento) && documento != documentoProveedor ? $" - {documento}" : string.Empty);
    }
}
