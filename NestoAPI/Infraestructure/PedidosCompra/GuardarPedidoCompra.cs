using NestoAPI.Models;
using NestoAPI.Models.PedidosCompra;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace NestoAPI.Infraestructure.PedidosCompra
{
    // NestoAPI#932 (épica Nesto#660, Carlos 17/12/26): guardar de verdad los cambios de la cabecera y de las líneas de un pedido de compra.
    // El PUT de siempre (api/PedidosCompra) NO cambia: el Nesto publicado lo usa con su DTO para enviar el pedido y no debe empezar a borrar
    // ni cambiar nada. Esto va por un endpoint NUEVO, PUT api/PedidosCompra/{empresa}/{pedido}/Cambios, con la versión del GET para no pisar
    // a otra persona. Detalle en docs/claude/compras.md.

    /// <summary>Cuerpo de PUT api/PedidosCompra/{empresa}/{pedido}/Cambios.</summary>
    public class PeticionGuardarPedidoCompraDTO
    {
        /// <summary>El pedido como lo deja quien edita (el mismo DTO del GET).</summary>
        public PedidoCompraDTO Pedido { get; set; }
        /// <summary>La <c>Version</c> que dio el GET. Obligatoria: si el pedido ha cambiado desde entonces, 409 PEDIDO_COMPRA_CAMBIADO.</summary>
        public string Version { get; set; }
    }

    public class LineaNoModificableDTO
    {
        public int Id { get; set; }
        public string Producto { get; set; }
        public string Motivo { get; set; }
    }

    public class ResultadoGuardarPedidoCompraDTO
    {
        public string Empresa { get; set; }
        public int Pedido { get; set; }
        /// <summary>La versión nueva, para el siguiente guardado.</summary>
        public string Version { get; set; }
        public bool CabeceraCambiada { get; set; }
        public int LineasNuevas { get; set; }
        public int LineasCambiadas { get; set; }
        public int LineasBorradas { get; set; }
        /// <summary>Líneas con albarán (o factura) que se querían cambiar o borrar: no se tocan.</summary>
        public List<LineaNoModificableDTO> LineasNoModificables { get; set; } = new List<LineaNoModificableDTO>();
        public string Mensaje { get; set; }
    }

    /// <summary>
    /// La HUELLA del pedido de compra (pura): SHA-256 de lo que se puede editar en la cabecera y de cada línea (nº de orden, estado, tipo,
    /// producto, texto, cantidad, precio, descuentos, IVA, fecha de recepción, delegación, forma de venta, departamento, centro de coste,
    /// enviado e importes). Cualquier cambio de otra persona (o de Nesto viejo) la cambia.
    /// </summary>
    public static class HuellaPedidoCompra
    {
        public static string Calcular(CabPedidoCmp cabecera, IEnumerable<LinPedidoCmp> lineas)
        {
            if (cabecera == null)
            {
                return null;
            }
            var sb = new StringBuilder();
            _ = sb.Append(T(cabecera.NºDocumentoProv)).Append('|').Append(F(cabecera.Fecha)).Append('|').Append(T(cabecera.FormaPago)).Append('|')
                .Append(T(cabecera.PlazosPago)).Append('|').Append(F(cabecera.PrimerVencimiento)).Append('|').Append(cabecera.Comentarios ?? string.Empty).Append('|')
                .Append(T(cabecera.IVA)).Append('|').Append(T(cabecera.PathPedido)).Append('\n');
            foreach (LinPedidoCmp l in (lineas ?? Enumerable.Empty<LinPedidoCmp>()).OrderBy(x => x.NºOrden))
            {
                _ = sb.Append(l.NºOrden).Append('|').Append(l.Estado).Append('|').Append(T(l.TipoLínea)).Append('|').Append(T(l.Producto)).Append('|')
                    .Append(T(l.Texto)).Append('|').Append(l.Cantidad).Append('|').Append(D(l.Precio)).Append('|').Append(D(l.Descuento)).Append('|')
                    .Append(D(l.DescuentoProveedor)).Append('|').Append(D(l.DescuentoProducto)).Append('|').Append(D(l.DescuentoPP)).Append('|')
                    .Append(l.AplicarDto).Append('|').Append(T(l.IVA)).Append('|').Append(F(l.FechaRecepción)).Append('|').Append(T(l.Delegación)).Append('|')
                    .Append(T(l.FormaVenta)).Append('|').Append(T(l.Departamento)).Append('|').Append(T(l.CentroCoste)).Append('|').Append(l.Enviado).Append('|')
                    .Append(D(l.BaseImponible)).Append('|').Append(D(l.Total)).Append('\n');
            }
            using (var sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes(sb.ToString()));
                return string.Concat(hash.Take(16).Select(b => b.ToString("x2")));
            }
        }

        private static string T(string s) => s?.Trim() ?? string.Empty;
        private static string D(decimal d) => d.ToString("0.######", CultureInfo.InvariantCulture);
        private static string F(DateTime? f) => f?.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture) ?? string.Empty;
    }

    /// <summary>Lo que hay que hacer en la BD (lo aplica el llamante con EF dentro de su «todo o nada»).</summary>
    public class PlanGuardarPedidoCompra
    {
        public bool CabeceraCambiada { get; set; }
        public List<LinPedidoCmp> Nuevas { get; } = new List<LinPedidoCmp>();
        public List<LinPedidoCmp> Cambiadas { get; } = new List<LinPedidoCmp>();
        public List<LinPedidoCmp> Borrar { get; } = new List<LinPedidoCmp>();
        public List<LineaNoModificableDTO> NoModificables { get; } = new List<LineaNoModificableDTO>();
    }

    /// <summary>
    /// LA REGLA (pura) de guardar los cambios de un pedido de compra sobre las entidades cargadas:
    /// <list type="bullet">
    /// <item>Cabecera: nº de documento del proveedor, fecha, forma y plazos de pago, primer vencimiento y comentarios (solo si cambian).</item>
    /// <item>Líneas por su nº de orden: las del DTO sin nº (Id ≤ 0) se añaden como las crea el POST (ToCabPedidoCmp, regalo incluido); las
    /// que están se cambian si cambia algo de lo editable; las del pedido que no vienen se borran. Una línea de producto que se deja a 0
    /// unidades se borra (el POST tampoco las graba).</item>
    /// <item>Las que ya tienen albarán o factura (estado ≥ 2) NO se tocan: si se querían cambiar o borrar, van a NoModificables con el porqué.</item>
    /// </list>
    /// </summary>
    public static class ReglaGuardarPedidoCompra
    {
        public const string CODIGO_CAMBIADO = "PEDIDO_COMPRA_CAMBIADO";
        public const string CODIGO_PETICION = "PETICION_GUARDAR_PEDIDO_COMPRA_INVALIDA";
        public const short ESTADO_ALBARAN = 2;
        public const int LONGITUD_DOCUMENTO = 20;

        public static string Validar(PeticionGuardarPedidoCompraDTO peticion, string empresa, int pedido)
        {
            if (peticion?.Pedido == null)
            {
                return "Falta el pedido.";
            }
            if (string.IsNullOrWhiteSpace(peticion.Version))
            {
                return "Falta la versión del pedido: vuelva a cargarlo antes de guardar.";
            }
            if (peticion.Pedido.Id != 0 && peticion.Pedido.Id != pedido)
            {
                return $"El pedido de la petición ({peticion.Pedido.Id}) no es el {pedido}.";
            }
            if (!string.IsNullOrWhiteSpace(peticion.Pedido.FacturaProveedor) && peticion.Pedido.FacturaProveedor.Trim().Length > LONGITUD_DOCUMENTO)
            {
                return $"El número de documento del proveedor es demasiado largo: como mucho {LONGITUD_DOCUMENTO} caracteres.";
            }
            return null;
        }

        public static string MotivoNoModificable(LinPedidoCmp linea)
            => linea.Estado >= ESTADO_ALBARAN
                ? (string.IsNullOrWhiteSpace(linea.NºFactura)
                    ? $"Ya tiene albarán{(linea.NºAlbarán.HasValue ? $" ({linea.NºAlbarán})" : string.Empty)}: no se puede cambiar ni borrar."
                    : $"Ya está facturada ({linea.NºFactura.Trim()}): no se puede cambiar ni borrar.")
                : null;

        public static PlanGuardarPedidoCompra Aplicar(CabPedidoCmp cabecera, PedidoCompraDTO dto, string usuario, DateTime ahora)
        {
            var plan = new PlanGuardarPedidoCompra();
            plan.CabeceraCambiada = AplicarCabecera(cabecera, dto, usuario, ahora);

            // Las líneas del DTO convertidas como las graba el POST (mismo mapeo); el Id del DTO es el NºOrden
            List<LineaPedidoCompraDTO> lineasDto = (dto.Lineas ?? new List<LineaPedidoCompraDTO>()).Where(l => l != null).ToList();
            List<LinPedidoCmp> actuales = cabecera.LinPedidoCmps.ToList();
            var idsQueVienen = new HashSet<int>(lineasDto.Where(l => l.Id > 0).Select(l => l.Id));

            foreach (LineaPedidoCompraDTO l in lineasDto)
            {
                List<LinPedidoCmp> convertidas = Convertir(cabecera, dto, l, usuario);
                if (l.Id <= 0)
                {
                    foreach (LinPedidoCmp nueva in convertidas)
                    {
                        nueva.Usuario = usuario;
                        nueva.Fecha_Modificación = ahora;
                        plan.Nuevas.Add(nueva);
                    }
                    continue;
                }
                LinPedidoCmp actual = actuales.FirstOrDefault(a => a.NºOrden == l.Id);
                if (actual == null)
                {
                    plan.NoModificables.Add(new LineaNoModificableDTO { Id = l.Id, Producto = l.Producto?.Trim(), Motivo = "Ya no está en el pedido (la ha borrado otra persona)." });
                    continue;
                }
                LinPedidoCmp deseada = convertidas.FirstOrDefault();
                ConservarImputacionQueNoViene(l, deseada, actual);
                bool borrar = deseada == null; // producto a 0 unidades
                bool cambia = borrar || Cambia(actual, deseada);
                if (!cambia)
                {
                    continue;
                }
                string motivo = MotivoNoModificable(actual);
                if (motivo != null)
                {
                    plan.NoModificables.Add(new LineaNoModificableDTO { Id = actual.NºOrden, Producto = actual.Producto?.Trim(), Motivo = motivo });
                    continue;
                }
                if (borrar)
                {
                    plan.Borrar.Add(actual);
                    continue;
                }
                Copiar(deseada, actual);
                actual.Usuario = usuario;
                actual.Fecha_Modificación = ahora;
                plan.Cambiadas.Add(actual);
                // El regalo que trae la línea (CantidadRegalo) en una línea que ya existía va como línea nueva, igual que en el POST
                foreach (LinPedidoCmp regalo in convertidas.Skip(1))
                {
                    regalo.Usuario = usuario;
                    regalo.Fecha_Modificación = ahora;
                    plan.Nuevas.Add(regalo);
                }
            }

            foreach (LinPedidoCmp actual in actuales.Where(a => !idsQueVienen.Contains(a.NºOrden)))
            {
                string motivo = MotivoNoModificable(actual);
                if (motivo != null)
                {
                    plan.NoModificables.Add(new LineaNoModificableDTO { Id = actual.NºOrden, Producto = actual.Producto?.Trim(), Motivo = motivo });
                }
                else
                {
                    plan.Borrar.Add(actual);
                }
            }
            return plan;
        }

        private static bool AplicarCabecera(CabPedidoCmp c, PedidoCompraDTO dto, string usuario, DateTime ahora)
        {
            bool cambia = false;
            string documento = Vacio(dto.FacturaProveedor);
            if (Vacio(c.NºDocumentoProv) != documento) { c.NºDocumentoProv = documento; cambia = true; }
            if (dto.Fecha != default(DateTime) && c.Fecha != dto.Fecha) { c.Fecha = dto.Fecha; cambia = true; }
            string forma = Vacio(dto.FormaPago);
            if (forma != null && Vacio(c.FormaPago) != forma) { c.FormaPago = forma; cambia = true; }
            string plazos = Vacio(dto.PlazosPago);
            if (plazos != null && Vacio(c.PlazosPago) != plazos) { c.PlazosPago = plazos; cambia = true; }
            if (dto.PrimerVencimiento != default(DateTime) && c.PrimerVencimiento != dto.PrimerVencimiento) { c.PrimerVencimiento = dto.PrimerVencimiento; cambia = true; }
            if ((c.Comentarios ?? string.Empty) != (dto.Comentarios ?? string.Empty)) { c.Comentarios = dto.Comentarios; cambia = true; }
            if (cambia)
            {
                c.Usuario = usuario;
                c.Fecha_Modificación = ahora;
            }
            return cambia;
        }

        private static List<LinPedidoCmp> Convertir(CabPedidoCmp cabecera, PedidoCompraDTO dto, LineaPedidoCompraDTO linea, string usuario)
        {
            var uno = new PedidoCompraDTO
            {
                Empresa = cabecera.Empresa?.Trim(),
                Id = cabecera.Número,
                Proveedor = cabecera.NºProveedor?.Trim(),
                Contacto = cabecera.Contacto?.Trim(),
                Usuario = usuario,
                Lineas = new List<LineaPedidoCompraDTO> { linea }
            };
            return uno.ToCabPedidoCmp().LinPedidoCmps.ToList();
        }

        /// <summary>¿Cambia algo de lo que se edita? (no se comparan los importes: los recalcula la BD)</summary>
        /// <summary>
        /// 29/12/26 (encontrado con Nesto#663): delegación, forma de venta, departamento y centro de coste que NO vienen (null) no se tocan: se
        /// quedan los guardados. Un cliente que no los conoce (el GET no los daba, y Nesto 1.10.86 no los manda) guardaba un comentario y dejaba
        /// la línea en ALG/VAR, sin departamento ni centro de coste. Cadena vacía sí es «quitarlo» en departamento y centro de coste (se guardan
        /// a null, no a espacios); delegación y forma de venta no pueden ir vacías, así que también se conservan.
        /// </summary>
        internal static void ConservarImputacionQueNoViene(LineaPedidoCompraDTO dto, LinPedidoCmp deseada, LinPedidoCmp actual)
        {
            if (dto == null || deseada == null || actual == null)
            {
                return;
            }
            if (string.IsNullOrWhiteSpace(dto.Delegacion)) { deseada.Delegación = actual.Delegación; }
            if (string.IsNullOrWhiteSpace(dto.FormaVenta)) { deseada.FormaVenta = actual.FormaVenta; }
            if (dto.Departamento == null) { deseada.Departamento = actual.Departamento; }
            else if (string.IsNullOrWhiteSpace(dto.Departamento)) { deseada.Departamento = null; }
            if (dto.CentroCoste == null) { deseada.CentroCoste = actual.CentroCoste; }
            else if (string.IsNullOrWhiteSpace(dto.CentroCoste)) { deseada.CentroCoste = null; }
        }

        public static bool Cambia(LinPedidoCmp actual, LinPedidoCmp deseada)
            => Vacio(actual.TipoLínea) != Vacio(deseada.TipoLínea)
            || Vacio(actual.Producto) != Vacio(deseada.Producto)
            || Vacio(actual.Texto) != Vacio(deseada.Texto)
            || actual.Cantidad != deseada.Cantidad
            || actual.Precio != deseada.Precio
            || actual.Descuento != deseada.Descuento
            || actual.DescuentoProveedor != deseada.DescuentoProveedor
            || actual.DescuentoProducto != deseada.DescuentoProducto
            || actual.DescuentoPP != deseada.DescuentoPP
            || actual.AplicarDto != deseada.AplicarDto
            || Vacio(actual.IVA) != Vacio(deseada.IVA)
            || actual.FechaRecepción?.Date != deseada.FechaRecepción?.Date
            || Vacio(actual.Delegación) != Vacio(deseada.Delegación)
            || Vacio(actual.FormaVenta) != Vacio(deseada.FormaVenta)
            || Vacio(actual.Departamento) != Vacio(deseada.Departamento)
            || Vacio(actual.CentroCoste) != Vacio(deseada.CentroCoste);

        private static void Copiar(LinPedidoCmp de, LinPedidoCmp a)
        {
            a.TipoLínea = de.TipoLínea;
            a.Producto = de.Producto;
            a.Texto = de.Texto;
            a.Cantidad = de.Cantidad;
            a.Precio = de.Precio;
            a.Descuento = de.Descuento;
            a.DescuentoProveedor = de.DescuentoProveedor;
            a.DescuentoProducto = de.DescuentoProducto;
            a.DescuentoPP = de.DescuentoPP;
            a.AplicarDto = de.AplicarDto;
            a.IVA = de.IVA;
            a.PorcentajeIVA = de.PorcentajeIVA;
            a.Grupo = de.Grupo;
            a.Subgrupo = de.Subgrupo;
            a.FechaRecepción = de.FechaRecepción;
            a.Delegación = de.Delegación;
            a.FormaVenta = de.FormaVenta;
            a.Departamento = de.Departamento;
            a.CentroCoste = de.CentroCoste;
            a.Bruto = de.Bruto;
            a.ImporteDto = de.ImporteDto;
            a.BaseImponible = de.BaseImponible;
            a.ImporteIVA = de.ImporteIVA;
            // NestoAPI#933: el [% IRPF] de la línea guardada NO se toca (no se edita en Nesto y un Nesto anterior no lo manda); el total
            // se rehace con él, como lo guarda la BD (total = base + IVA − base × % IRPF).
            a.Total = de.Total + de.BaseImponible * de.C__IRPF - de.BaseImponible * a.C__IRPF;
        }

        private static string Vacio(string s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
    }
}
