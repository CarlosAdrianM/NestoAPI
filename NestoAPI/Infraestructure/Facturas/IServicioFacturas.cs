using NestoAPI.Models;
using NestoAPI.Models.Facturas;
using System;
using System.Collections.Generic;
using System.Net.Mail;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.Facturas
{
    public interface IServicioFacturas
    {
        Cliente CargarCliente(string empresa, string numeroCliente, string contacto);
        Cliente CargarClientePrincipal(string empresa, string numeroCliente);
        /// <summary>NestoAPI#874: la Dirección 2 del contacto (piso, rótulo, nave), o null/vacío. Solo para la dirección de ENTREGA.</summary>
        string LeerDireccion2Cliente(string empresa, string numeroCliente, string contacto);
        CabFacturaVta CargarCabFactura(string empresa, string numeroFactura);
        CabPedidoVta CargarCabPedido(string empresa, int numeroPedido);
        CabPedidoVta CargarCabPedidoPorAlbaran(string empresa, int numeroAlbaran);
        Empresa CargarEmpresa(string numeroEmpresa);
        Producto CargarProducto(string empresa, string numeroProducto);
        List<VencimientoFactura> CargarVencimientosExtracto(string empresa, string cliente, string numeroFactura);
        List<VencimientoFactura> CargarVencimientosOriginales(string empresa, string cliente, string numeroFactura);
        List<ImpagadoPendiente> CargarImpagadosPendientes(string empresa, string cliente, string numeroFactura);
        List<VendedorFactura> CargarVendedoresFactura(string empresa, string numeroFactura);
        string CuentaBancoEmpresa(string empresa);
        IEnumerable<FacturaCorreo> LeerFacturasDia(DateTime dia);
        List<VendedorFactura> CargarVendedoresPedido(string empresa, int pedido);
        PlazoPago CargarPlazosPago(string empresa, string plazosPago);
        string ComponerIban(string empresa, string cliente, string contacto, string ccc);
        List<ClienteCorreoFactura> LeerClientesCorreo(DateTime firstDayOfQuarter, DateTime lastDayOfQuarter);
        IEnumerable<FacturaCorreo> LeerFacturasCliente(string cliente, string contacto, DateTime firstDayOfQuarter, DateTime lastDayOfQuarter);
        bool EnviarCorreoSMTP(MailMessage mail);
        List<EfectoPedidoVenta> CargarEfectosPedido(string empresa, int pedido);
        Task<CrearFacturaResponseDTO> CrearFactura(string empresa, int pedido, string usuario, string usuarioAutenticado = null);
        /// <summary>
        /// Carlos 01/12/26: con el plazo legal de pago (60 días desde la entrega, Ley 3/2004): si se acepta, de dónde viene o si no se
        /// comprueba (<see cref="OpcionesPlazoLegalFactura"/>). La de arriba = esta con <see cref="OpcionesPlazoLegalFactura.PorDefecto"/>.
        /// </summary>
        Task<CrearFacturaResponseDTO> CrearFactura(string empresa, int pedido, string usuario, string usuarioAutenticado, OpcionesPlazoLegalFactura plazoLegal);
        // Issue #36: envío a Verifactu de una rectificativa, tras guardar sus vinculaciones.
        // NestoAPI#329: devuelve la respuesta del proveedor (null si no procedía enviar)
        Task<Verifactu.VerifactuResponse> EnviarRectificativaAVerifactu(string empresa, string numeroFactura);
        // NestoAPI#522 (parte 1): el envío diario le ha mandado al cliente el justificante provisional
        // (CabFacturaVta.VerifactuEnviadaProvisional = 1); el job le manda la definitiva al registrarla.
        void MarcarEnviadaProvisional(string empresa, string numeroFactura);
        // NestoAPI#522 (parte 1): correos de «factura por correo» del cliente de la factura (separados por
        // comas, como en el envío diario), o null si ya no tiene ninguno.
        string LeerCorreoFacturas(string empresa, string numeroFactura);
        // NestoAPI#593 (aviso): nota al pie de la factura que generó un cheque regalo (sin canjear y en plazo);
        // null o vacío si no generó ninguno.
        string LeerNotaChequeRegalo(string empresa, string numeroFactura);
    }
}
