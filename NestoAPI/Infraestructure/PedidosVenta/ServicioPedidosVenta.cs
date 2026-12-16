using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Data.Entity;
using System.Linq;

namespace NestoAPI.Infraestructure.PedidosVenta
{
    public class ServicioPedidosVenta : IServicioPedidosVenta
    {
        private readonly NVEntities db = new NVEntities();

        public string CalcularAlmacen(string usuario, string empresa, int numeroPedido)
        {
            using (NVEntities db = new NVEntities())
            {
                string almacen = db.LinPedidoVtas.FirstOrDefault(l => l.Empresa == empresa && l.Número == numeroPedido)?.Almacén;
                if (!string.IsNullOrWhiteSpace(almacen))
                {
                    return almacen;
                }
                ParametroUsuario parametroUsuario;

                if (usuario != null)
                {
                    parametroUsuario = db.ParametrosUsuario.SingleOrDefault(p => p.Empresa == empresa && p.Usuario == usuario && p.Clave == "AlmacénPedidoVta");
                    if (parametroUsuario != null && !string.IsNullOrWhiteSpace(parametroUsuario.Valor))
                    {
                        return parametroUsuario.Valor.Trim();
                    }
                }

                return Constantes.Productos.ALMACEN_POR_DEFECTO;
            }
        }

        public CentrosCoste CalcularCentroCoste(string empresa, string vendedor)
        {
            if (string.IsNullOrWhiteSpace(vendedor))
            {
                throw new Exception("No se puede calcular el centro de coste porque falta el vendedor");
            }
            ParametroUsuario parametroUsuario;
            UsuarioVendedor usuarioVendedor = db.UsuarioVendedores.SingleOrDefault(u => u.Vendedor == vendedor);

            if (usuarioVendedor == null)
            {
                throw new Exception("El vendedor " + vendedor + " no tiene usuario");
            }

            string usuario = usuarioVendedor.Usuario;
            string numeroCentroCoste = string.Empty;
            if (!string.IsNullOrWhiteSpace(usuario))
            {
                parametroUsuario = db.ParametrosUsuario.SingleOrDefault(p => p.Empresa == empresa && p.Usuario == usuario && p.Clave == "CentroCosteDefecto");
                if (parametroUsuario != null && !string.IsNullOrWhiteSpace(parametroUsuario.Valor))
                {
                    numeroCentroCoste = parametroUsuario.Valor.Trim();
                }
            }
            else
            {
                throw new Exception("No se puede calcular el centro de coste porque el vendedor " + vendedor + " no tiene un usuario asociado");
            }

            return LeerCentroCoste(empresa, numeroCentroCoste);
        }

        public CentrosCoste LeerCentroCoste(string empresa, string numero)
        {
            return db.CentrosCostes.SingleOrDefault(c => c.Empresa == empresa && c.Número == numero);
        }

        public string CalcularDelegacion(string usuario, string empresa, int numeroPedido)
        {
            string delegacion = db.LinPedidoVtas.FirstOrDefault(l => l.Empresa == empresa && l.Número == numeroPedido)?.Delegación;
            if (!string.IsNullOrWhiteSpace(delegacion))
            {
                return delegacion;
            }
            ParametroUsuario parametroUsuario;

            if (usuario != null)
            {
                parametroUsuario = db.ParametrosUsuario.SingleOrDefault(p => p.Empresa == empresa && p.Usuario == usuario && p.Clave == "DelegaciónDefecto");
                if (parametroUsuario != null && !string.IsNullOrWhiteSpace(parametroUsuario.Valor))
                {
                    return parametroUsuario.Valor.Trim();
                }
            }

            return Constantes.Empresas.DELEGACION_POR_DEFECTO;
        }

        public string CalcularFormaVenta(string usuario, string empresa, int numeroPedido)
        {
            string formaVenta = db.LinPedidoVtas.FirstOrDefault(l => l.Empresa == empresa && l.Número == numeroPedido)?.Forma_Venta;
            if (!string.IsNullOrWhiteSpace(formaVenta))
            {
                return formaVenta;
            }
            ParametroUsuario parametroUsuario;

            if (usuario != null)
            {
                parametroUsuario = db.ParametrosUsuario.SingleOrDefault(p => p.Empresa == empresa && p.Usuario == usuario && p.Clave == "FormaVentaDefecto");
                if (parametroUsuario != null && !string.IsNullOrWhiteSpace(parametroUsuario.Valor))
                {
                    return parametroUsuario.Valor.Trim();
                }
            }

            return Constantes.Empresas.FORMA_VENTA_POR_DEFECTO;
        }

        public bool EsSobrePedido(string producto, short cantidad)
        {
            Producto productoBuscado = LeerProducto(Constantes.Empresas.EMPRESA_POR_DEFECTO, producto);
            if (productoBuscado.Estado == Constantes.Productos.ESTADO_NO_SOBRE_PEDIDO)
            {
                return false;
            }

            // Este db hay que refactorizarlo, porque no debería ser obligatorio
            using (NVEntities db = new NVEntities())
            {
                ProductoPlantillaDTO productoNuevo = new ProductoPlantillaDTO(producto, db);
                return productoNuevo.CantidadDisponible() < cantidad;
            }
        }

        public CabPedidoVta LeerCabPedidoVta(string empresa, int pedido)
        {
            return db.CabPedidoVtas.SingleOrDefault(c => c.Empresa == empresa && c.Número == pedido);
        }

        public DescuentosCliente LeerDescuentoCliente(string empresa, string cliente, string contacto)
        {
            return db.DescuentosClientes.OrderBy(d => d.ImporteMínimo).FirstOrDefault(d => d.Empresa == empresa && d.Nº_Cliente == cliente && d.Contacto == contacto);
        }

        public string LeerCodigoPostalEntrega(string empresa, string cliente, string contacto)
        {
            return db.Clientes
                .Where(c => c.Empresa == empresa && c.Nº_Cliente == cliente && c.Contacto == contacto)
                .Select(c => c.CodPostal)
                .FirstOrDefault()?.Trim();
        }

        public Empresa LeerEmpresa(string empresa)
        {
            return db.Empresas.SingleOrDefault(e => e.Número == empresa);
        }

        public Inmovilizado LeerInmovilizado(string empresa, string inmovilizado)
        {
            return db.Inmovilizados.Single(p => p.Empresa == empresa && p.Número == inmovilizado);
        }

        public ParametroIVA LeerParametroIVA(string empresa, string ivaClienteProveedor, string ivaProducto)
        {
            return db.ParametrosIVA.SingleOrDefault(p => p.Empresa == empresa && p.IVA_Cliente_Prov == ivaClienteProveedor && p.IVA_Producto == ivaProducto);
        }

        public PlanCuenta LeerPlanCuenta(string empresa, string cuenta)
        {
            return db.PlanCuentas.SingleOrDefault(c => c.Empresa == empresa && c.Nº_Cuenta == cuenta);
        }

        public PlazoPago LeerPlazosPago(string empresa, string plazosPago)
        {
            return db.PlazosPago.SingleOrDefault(p => p.Empresa == empresa && p.Número == plazosPago);
        }

        public Producto LeerProducto(string empresa, string producto)
        {
            return db.Productos.SingleOrDefault(p => p.Empresa == empresa && p.Número == producto);
        }

        // NestoAPI#277: vendedor base de la ficha del cliente (contacto exacto, con fallback al contacto '0').
        public string LeerVendedorCliente(string empresa, string cliente, string contacto)
        {
            string vendedor = db.Clientes
                .Where(c => c.Empresa == empresa && c.Nº_Cliente == cliente && c.Contacto == contacto)
                .Select(c => c.Vendedor).FirstOrDefault();
            if (string.IsNullOrWhiteSpace(vendedor))
            {
                vendedor = db.Clientes
                    .Where(c => c.Empresa == empresa && c.Nº_Cliente == cliente && c.Contacto == "0")
                    .Select(c => c.Vendedor).FirstOrDefault();
            }
            return vendedor?.Trim();
        }

        // NestoAPI#277: vendedores por grupo de producto de la ficha del cliente (VendedoresClienteGrupoProducto),
        // que es de donde prdActualizarComisionesPorGrupoProducto reconstruye los del pedido.
        public List<VendedorGrupoProductoDTO> LeerVendedoresClienteGrupo(string empresa, string cliente, string contacto)
        {
            return db.VendedoresClientesGruposProductos
                .Where(v => v.Empresa == empresa && v.Cliente == cliente && v.Contacto == contacto)
                .Select(v => new VendedorGrupoProductoDTO { vendedor = v.Vendedor, grupoProducto = v.GrupoProducto })
                .ToList();
        }

        // NestoAPI#249: grupos alternativos por los que puede comisionar un producto marcado.
        // Orden ALFABÉTICO: es el desempate cuando quien mete el pedido comisiona por varios
        // candidatos (determinista y explicable, en vez del orden de alta de las filas).
        public List<string> LeerGruposComisionablesAlternativos(string empresa, string producto)
        {
            return db.ProductosGruposComisionablesAlternativos
                .Where(g => g.Empresa == empresa && g.Producto == producto)
                .OrderBy(g => g.GrupoAlternativo)
                .Select(g => g.GrupoAlternativo)
                .ToList();
        }

        // NestoAPI#249: vendedor asociado al usuario que mete el pedido (ParametrosUsuario, clave
        // "Vendedor"). El usuario puede venir con dominio (DOMINIO\usuario): se quita, como hace
        // PostPedidoVenta con UltNumPedidoVta. Devuelve null si el usuario no tiene vendedor.
        public string LeerVendedorDeUsuario(string empresa, string usuario)
        {
            if (string.IsNullOrWhiteSpace(usuario))
            {
                return null;
            }
            string usuarioSinDominio = usuario.Substring(usuario.IndexOf('\\') + 1);
            string vendedor = Controllers.ParametrosUsuarioController.LeerParametro(empresa, usuarioSinDominio, "Vendedor");
            return string.IsNullOrWhiteSpace(vendedor) ? null : vendedor.Trim();
        }

        // NestoAPI#319: subgrupo existente para el grupo convertido (#249). Preferencia por la
        // convención código = grupo (PEL/PEL, ACC/ACC...); si no, el primero por orden (determinista).
        // SQL Server ignora el padding de los char en la comparación del Where; el Trim de la
        // preferencia se hace en memoria sobre la lista ya cargada.
        public string LeerSubGrupoParaGrupo(string empresa, string grupo)
        {
            List<string> subgrupos = db.SubGruposProductoes
                .Where(sg => sg.Empresa == empresa && sg.Grupo == grupo)
                .OrderBy(sg => sg.Número)
                .Select(sg => sg.Número)
                .ToList();
            if (subgrupos.Count == 0)
            {
                return null;
            }
            string porDefecto = subgrupos.FirstOrDefault(s => s?.Trim() == grupo?.Trim());
            return (porDefecto ?? subgrupos.First())?.Trim();
        }

        public string LeerTipoExclusiva(string empresa, string numeroProducto)
        {
            // la cláusula include es case sensitive, por lo que la familia "pure" es distinta a "Pure" y no la encuentra (es lo que da error)
            Producto producto = db.Productos.Include(f => f.Familia1).Where(p => p.Empresa == empresa && p.Número == numeroProducto).SingleOrDefault();
            return producto.Familia1.TipoExclusiva;
        }

        public List<LinPedidoVta> CargarLineasPedidoPendientes(int pedido)
        {
            using (var db = new NVEntities())
            {
                return db.LinPedidoVtas
                    .Where(l => l.Número == pedido && l.Estado == Constantes.EstadosLineaVenta.PENDIENTE)
                    .ToList();
            }
        }

        public List<LinPedidoVta> CargarLineasPedidoSinPicking(int pedido)
        {
            using (var db = new NVEntities())
            {
                return db.LinPedidoVtas
                        .Where(l => l.Número == pedido && l.Picking != 0 && l.Estado == Constantes.EstadosLineaVenta.EN_CURSO)
                        .ToList();
            }
        }

        public List<LinPedidoVta> CargarLineasAlbaranSinFacturar(int pedido)
        {
            using (var db = new NVEntities())
            {
                return db.LinPedidoVtas
                    .Where(l => l.Número == pedido && l.Estado == Constantes.EstadosLineaVenta.ALBARAN
                             && (l.Nº_Factura == null || l.Nº_Factura.Trim() == ""))
                    .ToList();
            }
        }

        public decimal ReembolsosCobradosDelPedido(string empresa, int pedido, DateTime desde)
        {
            using (var db = new NVEntities())
            {
                // Por número de pedido, sin empresa: la del envío es la de la agencia (puede ser la espejo).
                return db.EnviosAgencias
                    .Where(e => e.Pedido == pedido && e.Fecha >= desde && e.Reembolso > 0
                             && e.Estado >= Constantes.Agencias.ESTADO_TRAMITADO
                             && e.Estado != Constantes.Agencias.ESTADO_DEVUELTO
                             // Sugerencia 1701: un envío del reparto propio cerrado a mano tiene sus bultos de vuelta en el almacén y nadie
                             // cobró su reembolso: no cuenta (si no, el envío nuevo saldría sin reembolso). En otra agencia, cerrado = entregado.
                             && !(e.Agencia == Constantes.Agencias.AGENCIA_REPARTO_PROPIO && e.Estado == Constantes.Agencias.ESTADO_CERRADO_A_MANO))
                    .Select(e => (decimal?)e.Reembolso)
                    .Sum() ?? 0;
            }
        }

        public List<string> FacturasDelPedido(string empresa, int pedido)
        {
            using (var db = new NVEntities())
            {
                return db.LinPedidoVtas
                    .Where(l => l.Empresa == empresa && l.Número == pedido && l.Nº_Factura != null && l.Nº_Factura.Trim() != "")
                    .Select(l => l.Nº_Factura)
                    .Distinct()
                    .ToList()
                    .Select(f => f.Trim())
                    .Distinct()
                    .ToList();
            }
        }

        public decimal PendienteEfectivoDeFacturas(string empresa, string cliente, IEnumerable<string> facturas)
        {
            List<string> lista = (facturas ?? Enumerable.Empty<string>()).Where(f => !string.IsNullOrWhiteSpace(f)).Select(f => f.Trim()).Distinct().ToList();
            if (!lista.Any() || string.IsNullOrWhiteSpace(cliente))
            {
                return 0;
            }
            using (var db = new NVEntities())
            {
                return PendienteEfectivoDeFacturas(db.ExtractosCliente, empresa, cliente, lista);
            }
        }

        /// <summary>
        /// Los efectos del extracto (TipoApunte 2) de esas facturas cobrados en efectivo: lo que aún esté pendiente es lo que hay que
        /// cobrar a la entrega. Un efecto ya cobrado (ImportePdte 0, caso 925835 el 22/09/26) no puede volver a proponerse como reembolso.
        /// Carlos 11/12/26: en la empresa del pedido y en su espejo (<see cref="ExtractosCliente.EmpresasDeLaDeuda.QueCuentan"/>): el
        /// pedido de la 1 se factura en la 3 (GB); acotado a las facturas del pedido.
        /// </summary>
        internal static decimal PendienteEfectivoDeFacturas(IQueryable<ExtractoCliente> extracto, string empresa, string cliente, List<string> facturas)
        {
            string[] empresas = ExtractosCliente.EmpresasDeLaDeuda.QueCuentan(empresa);
            return extracto
                .Where(x => empresas.Contains(x.Empresa) && x.Número == cliente
                         && facturas.Contains(x.Nº_Documento.Trim())
                         && x.TipoApunte == Constantes.TiposApunteExtracto.EFECTO
                         && x.FormaPago == Constantes.FormasPago.EFECTIVO)
                .Select(x => (decimal?)x.ImportePdte)
                .Sum() ?? 0;
        }

        public List<EfectoPedidoVenta> CargarEfectosPedido(string empresa, int pedido)
        {
            using (var db = new NVEntities())
            {
                return db.EfectosPedidosVentas
                    .Where(e => e.Empresa == empresa && e.Pedido == pedido)
                    .ToList();
            }
        }

        public List<Prepago> CargarPrepagosPedido(string empresa, int pedido)
        {
            using (var db = new NVEntities())
            {
                return db.Prepagos
                    .Where(p => p.Empresa == empresa && p.Pedido == pedido)
                    .ToList();
            }
        }

        public List<Models.Pagos.EnlacePagoPedido> CargarEnlacesPagoPedido(string empresa, int pedido)
        {
            using (var db = new NVEntities())
            {
                return Pagos.LectorEnlacesPagoPedido.Leer(db, empresa, pedido);
            }
        }
    }
}