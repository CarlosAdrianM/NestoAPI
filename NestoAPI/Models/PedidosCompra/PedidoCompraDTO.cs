using Nesto.Modulos.PedidoCompra.Models;
using NestoAPI.Infraestructure.PedidosCompra;
using NestoAPI.Models.PedidosBase;
using System;
using System.Collections.Generic;
using System.Linq;

namespace NestoAPI.Models.PedidosCompra
{
    public class PedidoCompraDTO : PedidoBase<LineaPedidoCompraDTO>
    {
        public PedidoCompraDTO()
        {
            Lineas = new List<LineaPedidoCompraDTO>();
            ParametrosIva = new List<ParametrosIvaBase>();
        }
        public int Id { get; set; }
        public string Empresa { get; set; }
        public string Proveedor { get; set; }
        public string Contacto { get; set; }
        public DateTime Fecha { get; set; }
        public string FormaPago { get; set; }
        public string PlazosPago { get; set; }
        public DateTime PrimerVencimiento { get; set; }
        public int DiasEnServir { get; set; }
        public string CodigoIvaProveedor { get; set; }
        public string FacturaProveedor { get; set; }
        public string Comentarios { get; set; }
        public string Nombre { get; set; }
        public string Direccion { get; set; }
        public string PeriodoFacturacion { get; set; }
        public string PathPedido { get; set; }
        public string CorreoRecepcionPedidos { get; set; }
        /// <summary>NestoAPI#932 (aditivo): la huella del pedido al leerlo; se devuelve en PUT …/{empresa}/{pedido}/Cambios para no pisar a otra persona.</summary>
        public string Version { get; set; }
        /*
        public decimal BaseImponible { get => Math.Round(Lineas.Sum(l => l.BaseImponible), 2, MidpointRounding.AwayFromZero); }
        public decimal Total { get => Math.Round(Lineas.Sum(l => l.Total), 2, MidpointRounding.AwayFromZero); }
        public string Usuario { get; set; }
        */
        // NestoAPI#510: esta clase redeclaraba Lineas (IEnumerable) OCULTANDO la List<T> de PedidoBase.
        // Los setters de DescuentoPP/DescuentoEntidad de la base recorrían SU Lineas (siempre vacía) y el
        // pronto pago de cabecera nunca llegaba a las líneas. Se usa la de la base.
        public IEnumerable<ParametrosIvaBase> ParametrosIva { get; set; }

        /// <summary>
        /// NestoAPI#933: el total como la factura de compra (bases por tipo, IVA y recargo redondeados por tipo y suma; ReglaIvaPorTipoCompra).
        /// Con varios tipos de IVA, la suma del total de cada línea podía dar un céntimo distinto del contabilizado.
        /// </summary>
        public override decimal Total => ReglaIvaPorTipoCompra.Total(ImportesLineas());

        /// <summary>NestoAPI#933 (aditivo): el desglose por tipo de IVA del que sale <see cref="Total"/>.</summary>
        public List<ImportePorTipoIvaDTO> ImportesPorTipoIva => ReglaIvaPorTipoCompra.PorTipo(ImportesLineas());

        /// <summary>
        /// NestoAPI#933 (aditivo): el IRPF que se retiene (round(sum(base × % IRPF), 2), como prdCrearFacturaCmp). <see cref="Total"/> ya lo
        /// resta, como LinPedidoCmp.Total: es lo que se debe al proveedor.
        /// </summary>
        public decimal ImporteIrpf => ReglaIvaPorTipoCompra.Irpf(ImportesLineas());

        private IEnumerable<ImporteLineaCompra> ImportesLineas()
            => (Lineas ?? Enumerable.Empty<LineaPedidoCompraDTO>()).Where(l => l != null).Select(l => new ImporteLineaCompra
            {
                BaseImponible = l.BaseImponible,
                PorcentajeIva = l.PorcentajeIva,
                PorcentajeRecargo = l.PorcentajeRecargoEquivalencia,
                PorcentajeIrpf = l.PorcentajeIrpf
            });


        internal CabPedidoCmp ToCabPedidoCmp()
        {
            CabPedidoCmp cabecera = new CabPedidoCmp
            {
                Empresa = Empresa,
                Número = Id,
                NºProveedor = Proveedor,
                Contacto = Contacto,
                Fecha = Fecha,
                FormaPago = FormaPago,
                PlazosPago = PlazosPago,
                PrimerVencimiento = PrimerVencimiento,
                IVA = CodigoIvaProveedor,
                PeriodoFacturación = PeriodoFacturacion,
                DíasEnServir = (byte)DiasEnServir,
                Comentarios = Comentarios,
                NºDocumentoProv = FacturaProveedor,
                PathPedido = PathPedido,
                Usuario = Usuario,
                Fecha_Modificación = DateTime.Now
            };

            foreach (var linea in Lineas.Where(l => !(l.Cantidad == 0 && l.TipoLinea == Constantes.TiposLineaCompra.PRODUCTO)))
            {
                cabecera.LinPedidoCmps.Add(new LinPedidoCmp
                {
                    Empresa = cabecera.Empresa,
                    Número = cabecera.Número,
                    NºProveedor = Proveedor,
                    Contacto = Contacto,
                    Almacén = Constantes.Almacenes.ALGETE,
                    Delegación = linea.Delegacion ?? Constantes.Empresas.DELEGACION_POR_DEFECTO,
                    FormaVenta = linea.FormaVenta ?? Constantes.Empresas.FORMA_VENTA_POR_DEFECTO,
                    Estado = (short)linea.Estado,
                    TipoLínea = linea.TipoLinea,
                    Producto = linea.Producto,
                    Texto = TruncarTexto(linea.Texto),
                    FechaRecepción = new DateTime(linea.FechaRecepcion.Year, linea.FechaRecepcion.Month, linea.FechaRecepcion.Day),
                    Cantidad = (short)(linea.CantidadCobrada != null ? linea.CantidadCobrada : linea.Cantidad),
                    Precio = linea.PrecioUnitario,
                    Descuento = linea.DescuentoLinea,
                    DescuentoProveedor = linea.DescuentoProveedor,
                    DescuentoProducto = linea.DescuentoProducto,
                    // NestoAPI#510: el pronto pago del plazo viaja a la línea; el trigger de BD
                    // recalcula SumaDescuentos con él y la base de arriba ya lo incluye.
                    DescuentoPP = linea.DescuentoPP,
                    AplicarDto = linea.AplicarDescuento,
                    IVA = linea.CodigoIvaProducto,
                    Grupo = linea.Grupo,
                    Subgrupo = linea.Subgrupo,
                    PrecioTarifa = linea.PrecioTarifa,
                    EstadoProducto = (short)linea.EstadoProducto,
                    VistoBueno = true,
                    Departamento = linea.Departamento,
                    CentroCoste = linea.CentroCoste,
                    Bruto = linea.Bruto,
                    ImporteDto = linea.ImporteDescuento,
                    BaseImponible = linea.BaseImponible,
                    PorcentajeIVA = linea.PorcentajeIva,
                    ImporteIVA = linea.ImporteIva,
                    Total = linea.Total,
                    C__IRPF = linea.PorcentajeIrpf, // NestoAPI#933: el IRPF de la línea (Total ya lo resta)
                    Enviado = linea.Enviado,
                    Usuario = cabecera.Usuario,
                    Fecha_Modificación = DateTime.Now
                });
                if (linea.CantidadRegalo != null && linea.CantidadRegalo != 0)
                {
                    cabecera.LinPedidoCmps.Add(new LinPedidoCmp
                    {
                        Empresa = cabecera.Empresa,
                        Número = cabecera.Número,
                        NºProveedor = Proveedor,
                        Contacto = Contacto,
                        Almacén = Constantes.Almacenes.ALGETE,
                        Delegación = linea.Delegacion ?? Constantes.Empresas.DELEGACION_POR_DEFECTO,
                        FormaVenta = linea.FormaVenta ?? Constantes.Empresas.FORMA_VENTA_POR_DEFECTO,
                        Estado = (short)linea.Estado,
                        TipoLínea = linea.TipoLinea,
                        Producto = linea.Producto,
                        Texto = TruncarTexto(linea.Texto),
                        FechaRecepción = new DateTime(linea.FechaRecepcion.Year, linea.FechaRecepcion.Month, linea.FechaRecepcion.Day),
                        Cantidad = (short)linea.CantidadRegalo,
                        Precio = 0,
                        Descuento = linea.DescuentoLinea,
                        DescuentoProveedor = linea.DescuentoProveedor,
                        DescuentoProducto = linea.DescuentoProducto,
                        DescuentoPP = linea.DescuentoPP, // NestoAPI#510
                        AplicarDto = linea.AplicarDescuento,
                        IVA = linea.CodigoIvaProducto,
                        PorcentajeIVA = linea.PorcentajeIva,
                        Grupo = linea.Grupo,
                        Subgrupo = linea.Subgrupo,
                        PrecioTarifa = linea.PrecioTarifa,
                        EstadoProducto = (short)linea.EstadoProducto,
                        VistoBueno = true,
                        Departamento = linea.Departamento,
                        CentroCoste = linea.CentroCoste,
                        Bruto = 0,
                        ImporteDto = 0,
                        BaseImponible = 0,
                        ImporteIVA = 0,
                        Total = 0,
                        Usuario = cabecera.Usuario,
                        Fecha_Modificación = DateTime.Now
                    });
                }
            }

            return cabecera;
        }

        // El campo Texto de LinPedidoCmp es nvarchar(50): si la descripción de la línea es más larga,
        // EF rechaza el SaveChanges con DbEntityValidationException (alta del pedido de compra fallida).
        // Se trunca a la longitud de la columna, igual que ya hace el pedido de venta
        // (GestorPedidosVenta.CrearLineaPedido).
        private static string TruncarTexto(string texto)
            => texto != null && texto.Length > 50 ? texto.Substring(0, 50) : texto;
    }
}