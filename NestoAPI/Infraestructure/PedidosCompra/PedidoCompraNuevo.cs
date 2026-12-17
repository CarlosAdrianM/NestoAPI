using NestoAPI.Infraestructure.Exceptions;
using NestoAPI.Models;
using NestoAPI.Models.PedidosBase;
using NestoAPI.Models.PedidosCompra;
using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Entity;
using System.Data.SqlClient;
using System.Linq;
using System.Net;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.PedidosCompra
{
    // Nesto#661 (épica Nesto#660, Carlos 17/12/26): un pedido de compra NUEVO, en blanco, con los datos del proveedor como los pone
    // prdCrearPedidoCmpAuto: forma y plazos de pago de CondPagoProveedores (la fila de importe mínimo 0), IVA, periodo de facturación y días en
    // servir de Proveedores y el primer vencimiento de prdCalcularFechaPrimerVtoProveedor. No graba nada: el pedido vive en la pantalla y se
    // guarda por el POST de siempre (CrearPedido) cuando tiene alguna línea. Detalle en docs/claude/compras.md.

    /// <summary>La ficha del proveedor (Proveedores) que necesita el pedido.</summary>
    public class ProveedorPedidoNuevo
    {
        public string Proveedor { get; set; }
        public string Contacto { get; set; }
        public string Nombre { get; set; }
        public string Direccion { get; set; }
        public string Iva { get; set; }
        public string PeriodoFacturacion { get; set; }
        public int DiasEnServir { get; set; }
    }

    /// <summary>Una fila de CondPagoProveedores (fuera del EDMX).</summary>
    public class CondicionPagoProveedor
    {
        public string FormaPago { get; set; }
        public string PlazosPago { get; set; }
        public decimal ImporteMinimo { get; set; }
    }

    public interface ILectorPedidoCompraNuevo
    {
        /// <summary>Contacto null = el principal (ProveedorPrincipal) o, si no lo hay, el primero. Null si el proveedor no existe.</summary>
        Task<ProveedorPedidoNuevo> LeerProveedor(string empresa, string proveedor, string contacto);
        Task<List<CondicionPagoProveedor>> LeerCondiciones(string empresa, string proveedor, string contacto);
        /// <summary>prdCalcularFechaPrimerVtoProveedor.</summary>
        Task<DateTime?> CalcularPrimerVencimiento(string empresa, string proveedor, string contacto, DateTime fecha, string plazosPago);
        Task<decimal> LeerDescuentoProntoPago(string empresa, string plazosPago);
        Task<List<ParametrosIvaBase>> LeerParametrosIva(string empresa, string ivaProveedor);
        Task<string> LeerCorreoRecepcionPedidos(string empresa, string proveedor, string contacto);
    }

    /// <summary>LA REGLA (pura).</summary>
    public static class ReglaPedidoCompraNuevo
    {
        public const string PETICION_INVALIDA = "PETICION_PEDIDO_COMPRA_NUEVO_INVALIDA";
        public const string PROVEEDOR_NO_EXISTE = "PROVEEDOR_NO_EXISTE";
        public const string PROVEEDOR_SIN_CONDICIONES_PAGO = "PROVEEDOR_SIN_CONDICIONES_PAGO";
        public const string PRIMER_VENCIMIENTO_NO_CALCULADO = "PRIMER_VENCIMIENTO_NO_CALCULADO";

        /// <summary>La fila de importe mínimo 0 (la que usa prdCrearPedidoCmpAuto); null si no la hay.</summary>
        public static CondicionPagoProveedor CondicionBase(IEnumerable<CondicionPagoProveedor> condiciones)
            => (condiciones ?? Enumerable.Empty<CondicionPagoProveedor>()).FirstOrDefault(c => c != null && c.ImporteMinimo == 0 && !string.IsNullOrWhiteSpace(c.PlazosPago));

        public static string MensajeSinCondiciones(string proveedor, bool tieneOtras)
            => tieneOtras
                ? $"El proveedor {proveedor} no tiene condiciones de pago para importe mínimo 0, solo para importes mayores. Póngale en su ficha la forma y los plazos de pago (importe mínimo 0) antes de hacerle un pedido."
                : $"El proveedor {proveedor} no tiene condiciones de pago. Póngale en su ficha la forma y los plazos de pago antes de hacerle un pedido.";

        public static PedidoCompraDTO Construir(string empresa, ProveedorPedidoNuevo proveedor, CondicionPagoProveedor condicion, DateTime fecha,
            DateTime primerVencimiento, decimal descuentoPP, List<ParametrosIvaBase> parametrosIva, string correo)
            => new PedidoCompraDTO
            {
                Id = 0,
                Empresa = empresa,
                Proveedor = proveedor.Proveedor?.Trim(),
                Contacto = proveedor.Contacto?.Trim(),
                Fecha = fecha.Date,
                FormaPago = condicion.FormaPago?.Trim(),
                PlazosPago = condicion.PlazosPago?.Trim(),
                PrimerVencimiento = primerVencimiento,
                CodigoIvaProveedor = proveedor.Iva?.Trim(),
                PeriodoFacturacion = proveedor.PeriodoFacturacion?.Trim(),
                DiasEnServir = proveedor.DiasEnServir,
                Nombre = proveedor.Nombre?.Trim(),
                Direccion = proveedor.Direccion?.Trim(),
                DescuentoPP = descuentoPP,
                ParametrosIva = parametrosIva ?? new List<ParametrosIvaBase>(),
                CorreoRecepcionPedidos = correo,
                Lineas = new List<LineaPedidoCompraDTO>()
            };

        public static NestoBusinessException Error(HttpStatusCode estado, string codigo, string mensaje, string empresa, string proveedor)
            => new NestoBusinessException(mensaje, new ErrorContext { ErrorCode = codigo, Empresa = empresa }.WithData("proveedor", proveedor)) { StatusCode = estado };
    }

    public class ServicioPedidoCompraNuevo
    {
        private readonly ILectorPedidoCompraNuevo lector;

        public ServicioPedidoCompraNuevo(ILectorPedidoCompraNuevo lector)
        {
            this.lector = lector ?? throw new ArgumentNullException(nameof(lector));
        }

        /// <summary>
        /// El pedido en blanco (Id 0, sin líneas). 400 sin proveedor; 404 PROVEEDOR_NO_EXISTE; 409 PROVEEDOR_SIN_CONDICIONES_PAGO (no se inventan
        /// plazos) y PRIMER_VENCIMIENTO_NO_CALCULADO.
        /// </summary>
        public async Task<PedidoCompraDTO> Preparar(string empresa, string proveedor, string contacto, DateTime fecha)
        {
            empresa = string.IsNullOrWhiteSpace(empresa) ? Constantes.Empresas.EMPRESA_POR_DEFECTO : empresa.Trim();
            if (string.IsNullOrWhiteSpace(proveedor))
            {
                throw ReglaPedidoCompraNuevo.Error(HttpStatusCode.BadRequest, ReglaPedidoCompraNuevo.PETICION_INVALIDA, "Indique el proveedor del pedido.", empresa, proveedor);
            }
            proveedor = proveedor.Trim();
            contacto = string.IsNullOrWhiteSpace(contacto) ? null : contacto.Trim();

            ProveedorPedidoNuevo datos = await lector.LeerProveedor(empresa, proveedor, contacto).ConfigureAwait(false);
            if (datos == null)
            {
                string queContacto = contacto == null ? string.Empty : $" con el contacto {contacto}";
                throw ReglaPedidoCompraNuevo.Error(HttpStatusCode.NotFound, ReglaPedidoCompraNuevo.PROVEEDOR_NO_EXISTE,
                    $"No existe el proveedor {proveedor}{queContacto} en la empresa {empresa}.", empresa, proveedor);
            }
            string contactoProveedor = datos.Contacto?.Trim();

            List<CondicionPagoProveedor> condiciones = await lector.LeerCondiciones(empresa, proveedor, contactoProveedor).ConfigureAwait(false)
                ?? new List<CondicionPagoProveedor>();
            CondicionPagoProveedor condicion = ReglaPedidoCompraNuevo.CondicionBase(condiciones);
            if (condicion == null)
            {
                throw ReglaPedidoCompraNuevo.Error(HttpStatusCode.Conflict, ReglaPedidoCompraNuevo.PROVEEDOR_SIN_CONDICIONES_PAGO,
                    ReglaPedidoCompraNuevo.MensajeSinCondiciones(proveedor, condiciones.Any()), empresa, proveedor);
            }

            DateTime? primerVencimiento = await lector.CalcularPrimerVencimiento(empresa, proveedor, contactoProveedor, fecha.Date, condicion.PlazosPago.Trim())
                .ConfigureAwait(false);
            if (primerVencimiento == null)
            {
                throw ReglaPedidoCompraNuevo.Error(HttpStatusCode.Conflict, ReglaPedidoCompraNuevo.PRIMER_VENCIMIENTO_NO_CALCULADO,
                    $"No se ha podido calcular el primer vencimiento del proveedor {proveedor} con los plazos {condicion.PlazosPago.Trim()}. Revise los plazos de pago de su ficha.",
                    empresa, proveedor);
            }

            decimal descuentoPP = await lector.LeerDescuentoProntoPago(empresa, condicion.PlazosPago.Trim()).ConfigureAwait(false);
            List<ParametrosIvaBase> parametros = await lector.LeerParametrosIva(empresa, datos.Iva?.Trim()).ConfigureAwait(false);
            string correo = await lector.LeerCorreoRecepcionPedidos(empresa, proveedor, contactoProveedor).ConfigureAwait(false);

            return ReglaPedidoCompraNuevo.Construir(empresa, datos, condicion, fecha, primerVencimiento.Value, descuentoPP, parametros, correo);
        }
    }

    public class LectorPedidoCompraNuevoSql : ILectorPedidoCompraNuevo
    {
        private readonly NVEntities db;

        public LectorPedidoCompraNuevoSql(NVEntities db)
        {
            this.db = db ?? throw new ArgumentNullException(nameof(db));
        }

        internal const string SQL_CONDICIONES = @"
SELECT RTRIM(c.FormaPago) AS FormaPago, RTRIM(c.PlazosPago) AS PlazosPago, CAST(ISNULL(c.[ImporteMínimo], 0) AS decimal(19, 4)) AS ImporteMinimo
FROM CondPagoProveedores c
WHERE c.Empresa = @p0 AND c.[NºProveedor] = @p1 AND c.Contacto = @p2
ORDER BY c.[ImporteMínimo]";

        internal const string SQL_PRIMER_VENCIMIENTO = "EXEC prdCalcularFechaPrimerVtoProveedor @p0, @p1, @p2, @p3, @p4, @p5 OUTPUT";

        private static SqlParameter Char(string nombre, string valor, int largo)
            => new SqlParameter(nombre, SqlDbType.Char, largo) { Value = (object)valor?.Trim() ?? DBNull.Value };

        public async Task<ProveedorPedidoNuevo> LeerProveedor(string empresa, string proveedor, string contacto)
        {
            IQueryable<Proveedor> consulta = db.Proveedores.AsNoTracking().Where(p => p.Empresa == empresa && p.Número == proveedor);
            consulta = contacto != null
                ? consulta.Where(p => p.Contacto == contacto)
                : consulta.OrderByDescending(p => p.ProveedorPrincipal).ThenBy(p => p.Contacto);
            return await consulta.Select(p => new ProveedorPedidoNuevo
            {
                Proveedor = p.Número,
                Contacto = p.Contacto,
                Nombre = p.Nombre,
                Direccion = p.Dirección,
                Iva = p.IVA,
                PeriodoFacturacion = p.PeriodoFacturación,
                DiasEnServir = p.DíasEnServir
            }).FirstOrDefaultAsync().ConfigureAwait(false);
        }

        public Task<List<CondicionPagoProveedor>> LeerCondiciones(string empresa, string proveedor, string contacto)
            => db.Database.SqlQuery<CondicionPagoProveedor>(SQL_CONDICIONES, Char("@p0", empresa, 3), Char("@p1", proveedor, 10), Char("@p2", contacto, 3))
                .ToListAsync();

        public async Task<DateTime?> CalcularPrimerVencimiento(string empresa, string proveedor, string contacto, DateTime fecha, string plazosPago)
        {
            var salida = new SqlParameter("@p5", SqlDbType.DateTime) { Direction = ParameterDirection.Output };
            _ = await db.Database.ExecuteSqlCommandAsync(TransactionalBehavior.DoNotEnsureTransaction, SQL_PRIMER_VENCIMIENTO,
                Char("@p0", empresa, 3), Char("@p1", proveedor, 10), Char("@p2", contacto, 3),
                new SqlParameter("@p3", SqlDbType.DateTime) { Value = fecha }, Char("@p4", plazosPago, 10), salida).ConfigureAwait(false);
            return salida.Value == null || salida.Value == DBNull.Value ? (DateTime?)null : (DateTime)salida.Value;
        }

        public async Task<decimal> LeerDescuentoProntoPago(string empresa, string plazosPago)
        {
            PlazoPago plazo = await db.PlazosPago.AsNoTracking().FirstOrDefaultAsync(p => p.Empresa == empresa && p.Número == plazosPago).ConfigureAwait(false);
            return plazo?.DtoProntoPago ?? 0;
        }

        public Task<List<ParametrosIvaBase>> LeerParametrosIva(string empresa, string ivaProveedor)
            => db.ParametrosIVA.AsNoTracking()
                .Where(p => p.Empresa == empresa && p.IVA_Cliente_Prov == ivaProveedor)
                .Select(p => new ParametrosIvaBase
                {
                    CodigoIvaProducto = p.IVA_Producto.Trim(),
                    PorcentajeIvaProducto = (decimal)p.C__IVA / 100
                }).ToListAsync();

        public async Task<string> LeerCorreoRecepcionPedidos(string empresa, string proveedor, string contacto)
            => (await db.PersonasContactoProveedores.AsNoTracking().FirstOrDefaultAsync(p => p.Empresa == empresa && p.NºProveedor == proveedor &&
                p.Contacto == contacto && p.Cargo == Constantes.Proveedores.PersonasContacto.RECEPCION_PEDIDOS).ConfigureAwait(false))?.CorreoElectrónico?.Trim();
    }
}
