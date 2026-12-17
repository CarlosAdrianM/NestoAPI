using NestoAPI.Infraestructure.Productos;
using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Data.Entity;
using System.Linq;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.Agencias.Perdidos
{
    /// <summary>La nota de reposición: si existe, si algo suyo ya está en marcha y su envío.</summary>
    public class SituacionNotaReposicion
    {
        public bool Existe { get; set; }
        /// <summary>Alguna línea con picking, albarán o ya entregada (Estado distinto de en curso o Picking &gt; 0).</summary>
        public bool EnMarcha { get; set; }
        public int? Envio { get; set; }
        public short? EstadoEnvio { get; set; }
        public DateTime? FechaEntregaEnvio { get; set; }
    }

    /// <summary>Lo que los envíos perdidos leen de la BD (sustituible en los tests).</summary>
    public interface IDatosEnviosPerdidos
    {
        IRepositorioEnviosPerdidos Perdidos { get; }
        Task<EnviosAgencia> LeerEnvioAsync(int envio);
        Task<string> NombreAgenciaAsync(int agencia);
        Task<bool> HaVueltoAsync(int envio);
        Task<bool> AbonoHechoAsync(int envio);
        Task<List<int>> PickingsAsync(int envio);
        Task<List<LineaPedidoEnvio>> LineasDelPedidoAsync(IEnumerable<string> empresas, int pedido);
        /// <summary>Las líneas con su producto, coste, grupo… (y el disponible si se puede leer).</summary>
        Task<List<LineaEnvioPerdidoLeida>> DetalleLineasAsync(string empresa, int pedido, IEnumerable<int> numerosOrden);
        Task<List<EfectoEnvioPerdidoLeido>> EfectosAsync(string empresa, IEnumerable<string> facturas);
        /// <summary>Los otros pedidos que lleva una factura.</summary>
        Task<List<int>> OtrosPedidosDeLaFacturaAsync(string empresa, string factura, int pedido);
        /// <summary>Los envíos sin tramitar (Estado &lt; 0) del pedido, salvo el dado.</summary>
        Task<List<int>> EnviosPendientesDelPedidoAsync(string empresa, int pedido);
        /// <summary>Si el envío es el reenvío (#699) de otro, el envío de origen.</summary>
        Task<int?> OrigenDelReenvioAsync(int envioNuevo);
        string LeerParametro(string clave);
        Task<string> NombreCuentaAsync(string empresa, string cuenta);
        /// <summary>¿Está dado de alta el diario contable <see cref="ReglasEnvioPerdido.DIARIO"/> en dbo.Diarios para esa empresa? (lo da el script)</summary>
        Task<bool> DiarioDisponibleAsync(string empresa);
        /// <summary>¿Está el diario de productos <see cref="ReglasEnvioPerdido.DIARIO_PRODUCTOS"/> en DiariosProducto para esa empresa? (lo da el script)</summary>
        Task<bool> DiarioProductosDisponibleAsync(string empresa);
        /// <summary>Grupo → GruposProducto.CtaVariación.</summary>
        Task<Dictionary<string, string>> CuentasVariacionAsync(string empresa, IEnumerable<string> grupos);
        /// <summary>Producto → nombre. Una consulta.</summary>
        Task<Dictionary<string, string>> NombresProductosAsync(IEnumerable<string> productos);
        /// <summary>La situación de cada nota de reposición (número → situación). Tres consultas para todas.</summary>
        Task<Dictionary<int, SituacionNotaReposicion>> NotasAsync(IEnumerable<int> notas);
        /// <summary>Los envíos dados (número → envío). Una consulta.</summary>
        Task<Dictionary<int, EnviosAgencia>> EnviosAsync(IEnumerable<int> envios);
        /// <summary>Todas las agencias (número → nombre).</summary>
        Task<Dictionary<int, string>> NombresAgenciasAsync();
    }

    public class DatosEnviosPerdidosSql : IDatosEnviosPerdidos
    {
        private readonly NVEntities db;
        private readonly DatosAbonoEnvioDevueltoEF circuito;
        private readonly Func<ILectorDisponiblesProductos> lectorDisponibles;
        private readonly ILectorParametrosUsuario parametros;

        public DatosEnviosPerdidosSql(NVEntities db, Func<ILectorDisponiblesProductos> lectorDisponibles = null, ILectorParametrosUsuario parametros = null)
        {
            this.db = db ?? throw new ArgumentNullException(nameof(db));
            circuito = new DatosAbonoEnvioDevueltoEF(db);
            Perdidos = new RepositorioEnviosPerdidos(db);
            this.lectorDisponibles = lectorDisponibles ?? (() => LectorDisponiblesProductosSql.DesdeConfiguracion());
            this.parametros = parametros ?? new LectorParametrosUsuario();
        }

        public IRepositorioEnviosPerdidos Perdidos { get; }

        public Task<EnviosAgencia> LeerEnvioAsync(int envio) => circuito.LeerEnvioAsync(envio);

        public async Task<string> NombreAgenciaAsync(int agencia)
            => (await db.AgenciasTransportes.AsNoTracking().Where(a => a.Numero == agencia).Select(a => a.Nombre).FirstOrDefaultAsync().ConfigureAwait(false))?.Trim();

        public async Task<bool> HaVueltoAsync(int envio)
            => circuito.HaVuelto.TablaDisponible() && await circuito.HaVuelto.LeerAsync(envio).ConfigureAwait(false) != null;

        public async Task<bool> AbonoHechoAsync(int envio)
            => circuito.Abonos.TablaDisponible() && ReglasAbonoEnvio.Resumir(await circuito.Abonos.LeerAsync(envio).ConfigureAwait(false)).AbonoHecho;

        public Task<List<int>> PickingsAsync(int envio) => circuito.PickingsDelEnvioAsync(envio);

        public Task<List<LineaPedidoEnvio>> LineasDelPedidoAsync(IEnumerable<string> empresas, int pedido) => circuito.LineasDelPedidoAsync(empresas, pedido);

        public async Task<List<LineaEnvioPerdidoLeida>> DetalleLineasAsync(string empresa, int pedido, IEnumerable<int> numerosOrden)
        {
            List<int> ordenes = (numerosOrden ?? Enumerable.Empty<int>()).Distinct().ToList();
            if (ordenes.Count == 0)
            {
                return new List<LineaEnvioPerdidoLeida>();
            }
            string e = empresa?.Trim();
            var filas = await (from l in db.LinPedidoVtas.AsNoTracking()
                               where l.Empresa == e && l.Número == pedido && ordenes.Contains(l.Nº_Orden)
                               join p in db.Productos.AsNoTracking() on new { l.Empresa, Numero = l.Producto } equals new { p.Empresa, Numero = p.Número } into ps
                               from p in ps.DefaultIfEmpty()
                               select new
                               {
                                   l.Empresa, l.Número, l.Nº_Orden, l.TipoLinea, l.Producto, l.Texto, l.Cantidad, l.Coste, PrecioMedio = (decimal?)p.PrecioMedio,
                                   l.Grupo, l.Almacén, l.CentroCoste, l.Departamento, l.Delegación, l.Forma_Venta
                               }).ToListAsync().ConfigureAwait(false);
            List<LineaEnvioPerdidoLeida> lineas = filas.Select(f => new LineaEnvioPerdidoLeida
            {
                Empresa = f.Empresa?.Trim(),
                Pedido = f.Número,
                NumeroOrden = f.Nº_Orden,
                TipoLinea = f.TipoLinea,
                Producto = f.Producto?.Trim(),
                Texto = f.Texto?.Trim(),
                Cantidad = f.Cantidad ?? 0,
                Coste = f.Coste,
                PrecioMedio = f.PrecioMedio,
                Grupo = f.Grupo?.Trim(),
                Almacen = f.Almacén?.Trim(),
                CentroCoste = f.CentroCoste?.Trim(),
                Departamento = f.Departamento?.Trim(),
                Delegacion = f.Delegación?.Trim(),
                FormaVenta = f.Forma_Venta?.Trim()
            }).ToList();
            RellenarDisponible(lineas);
            return lineas;
        }

        /// <summary>El disponible de hoy (ALG, REI, ALC) con la misma consulta que la pestaña «Kit». Si falla, sin disponible.</summary>
        private void RellenarDisponible(List<LineaEnvioPerdidoLeida> lineas)
        {
            try
            {
                List<string> productos = ReglaDisponiblesProductos.Normalizar(lineas.Where(l => l.TipoLinea == Constantes.TiposLineaVenta.PRODUCTO).Select(l => l.Producto));
                if (productos.Count == 0)
                {
                    return;
                }
                IReadOnlyList<string> almacenes = ReglaDisponiblesProductos.ALMACENES;
                List<DisponibleProductoDTO> disponibles = ReglaDisponiblesProductos.Montar(productos, almacenes, lectorDisponibles().Leer(productos, almacenes));
                foreach (LineaEnvioPerdidoLeida linea in lineas)
                {
                    DisponibleProductoDTO d = disponibles.FirstOrDefault(x => string.Equals(x.Producto, linea.Producto, StringComparison.OrdinalIgnoreCase));
                    DisponibleAlmacenDTO a = d?.Almacenes.FirstOrDefault(x => string.Equals(x.Almacen, linea.Almacen, StringComparison.OrdinalIgnoreCase));
                    linea.Disponible = a?.CantidadDisponible ?? d?.CantidadDisponibleTotal;
                }
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"[Envío perdido] No se ha podido leer el disponible: {ex.Message}", ex));
            }
        }

        public async Task<List<EfectoEnvioPerdidoLeido>> EfectosAsync(string empresa, IEnumerable<string> facturas)
        {
            List<string> lista = (facturas ?? Enumerable.Empty<string>()).Where(f => !string.IsNullOrWhiteSpace(f)).Select(f => f.Trim()).Distinct().ToList();
            if (lista.Count == 0)
            {
                return new List<EfectoEnvioPerdidoLeido>();
            }
            string e = empresa?.Trim();
            var filas = await db.ExtractosCliente.AsNoTracking()
                .Where(x => x.Empresa == e && lista.Contains(x.Nº_Documento) && x.TipoApunte == Constantes.TiposExtractoCliente.CARTERA)
                .Select(x => new { x.Nº_Orden, x.Empresa, x.TipoApunte, x.Nº_Documento, x.Efecto, x.Importe, x.ImportePdte, x.FechaVto, x.Remesa, x.Estado })
                .ToListAsync().ConfigureAwait(false);
            return filas.Select(f => new EfectoEnvioPerdidoLeido
            {
                Id = f.Nº_Orden,
                Empresa = f.Empresa?.Trim(),
                TipoApunte = f.TipoApunte?.Trim(),
                Documento = f.Nº_Documento?.Trim(),
                Efecto = f.Efecto?.Trim(),
                Importe = f.Importe,
                ImportePdte = f.ImportePdte,
                Vencimiento = f.FechaVto,
                Remesa = f.Remesa,
                Estado = f.Estado?.Trim()
            }).OrderBy(f => f.Documento).ThenBy(f => f.Efecto).ToList();
        }

        public Task<List<int>> OtrosPedidosDeLaFacturaAsync(string empresa, string factura, int pedido)
        {
            string e = empresa?.Trim();
            string f = factura?.Trim();
            return db.LinPedidoVtas.AsNoTracking().Where(l => l.Empresa == e && l.Nº_Factura == f && l.Número != pedido)
                .Select(l => l.Número).Distinct().OrderBy(n => n).ToListAsync();
        }

        public Task<List<int>> EnviosPendientesDelPedidoAsync(string empresa, int pedido)
            => db.EnviosAgencias.AsNoTracking()
                .Where(x => x.Pedido == pedido && x.Estado < Constantes.Agencias.ESTADO_EN_CURSO)
                .Select(x => x.Numero).OrderBy(n => n).ToListAsync();

        public async Task<int?> OrigenDelReenvioAsync(int envioNuevo)
        {
            if (!ColumnasOpcionales.ExisteTabla(db, RepositorioReenviosEnvio.TABLA))
            {
                return null;
            }
            List<int> origenes = await db.Database.SqlQuery<int>(
                $"SELECT EnvioOrigen FROM dbo.{RepositorioReenviosEnvio.TABLA} WHERE EnvioNuevo = @p0 AND Decision = @p1",
                envioNuevo, DecisionesReenvio.REENVIAR).ToListAsync().ConfigureAwait(false);
            return origenes.Count > 0 ? origenes[0] : (int?)null;
        }

        public string LeerParametro(string clave)
        {
            try
            {
                return parametros.LeerParametroSinDefecto(Constantes.Empresas.EMPRESA_POR_DEFECTO, Constantes.ParametrosUsuario.USUARIO_POR_DEFECTO, clave);
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"[Envío perdido] No se ha podido leer el parámetro {clave}: {ex.Message}", ex));
                return null;
            }
        }

        public async Task<string> NombreCuentaAsync(string empresa, string cuenta)
        {
            string e = empresa?.Trim();
            string c = cuenta?.Trim();
            return (await db.PlanCuentas.AsNoTracking().Where(p => p.Empresa == e && p.Nº_Cuenta == c).Select(p => p.Concepto)
                .FirstOrDefaultAsync().ConfigureAwait(false))?.Trim();
        }

        public async Task<bool> DiarioProductosDisponibleAsync(string empresa)
        {
            try
            {
                int n = await db.Database.SqlQuery<int>("SELECT COUNT(*) FROM dbo.DiariosProducto WITH (NOLOCK) WHERE Empresa = @p0 AND [Número] = @p1",
                    (empresa ?? Constantes.Empresas.EMPRESA_POR_DEFECTO).Trim(), ReglasEnvioPerdido.DIARIO_PRODUCTOS).FirstOrDefaultAsync().ConfigureAwait(false);
                return n > 0;
            }
            catch (System.Data.SqlClient.SqlException)
            {
                return false;
            }
        }

        public async Task<bool> DiarioDisponibleAsync(string empresa)
        {
            try
            {
                int n = await db.Database.SqlQuery<int>("SELECT COUNT(*) FROM dbo.Diarios WITH (NOLOCK) WHERE Empresa = @p0 AND [Número] = @p1",
                    (empresa ?? Constantes.Empresas.EMPRESA_POR_DEFECTO).Trim(), ReglasEnvioPerdido.DIARIO).FirstOrDefaultAsync().ConfigureAwait(false);
                return n > 0;
            }
            catch (System.Data.SqlClient.SqlException)
            {
                return false;
            }
        }

        public async Task<Dictionary<string, string>> CuentasVariacionAsync(string empresa, IEnumerable<string> grupos)
        {
            List<string> lista = (grupos ?? Enumerable.Empty<string>()).Where(g => !string.IsNullOrWhiteSpace(g)).Select(g => g.Trim()).Distinct().ToList();
            string e = empresa?.Trim();
            var filas = await db.GruposProductoes.AsNoTracking().Where(g => g.Empresa == e && lista.Contains(g.Número))
                .Select(g => new { g.Número, g.CtaVariación }).ToListAsync().ConfigureAwait(false);
            return filas.GroupBy(f => f.Número.Trim()).ToDictionary(g => g.Key, g => g.First().CtaVariación?.Trim());
        }

        public async Task<Dictionary<string, string>> NombresProductosAsync(IEnumerable<string> productos)
        {
            List<string> lista = (productos ?? Enumerable.Empty<string>()).Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p.Trim()).Distinct().ToList();
            if (lista.Count == 0)
            {
                return new Dictionary<string, string>();
            }
            string empresa = Constantes.Empresas.EMPRESA_POR_DEFECTO;
            var filas = await db.Productos.AsNoTracking().Where(p => p.Empresa == empresa && lista.Contains(p.Número))
                .Select(p => new { p.Número, p.Nombre }).ToListAsync().ConfigureAwait(false);
            return filas.GroupBy(f => f.Número.Trim()).ToDictionary(g => g.Key, g => g.First().Nombre?.Trim());
        }

        public async Task<Dictionary<int, SituacionNotaReposicion>> NotasAsync(IEnumerable<int> notas)
        {
            List<int> lista = (notas ?? Enumerable.Empty<int>()).Distinct().ToList();
            var resultado = new Dictionary<int, SituacionNotaReposicion>();
            if (lista.Count == 0)
            {
                return resultado;
            }
            List<int> existen = await db.CabPedidoVtas.AsNoTracking().Where(c => lista.Contains(c.Número)).Select(c => c.Número).ToListAsync().ConfigureAwait(false);
            var lineas = await db.LinPedidoVtas.AsNoTracking().Where(l => lista.Contains(l.Número))
                .Select(l => new { l.Número, l.Estado, l.Picking }).ToListAsync().ConfigureAwait(false);
            var envios = await db.EnviosAgencias.AsNoTracking().Where(x => x.Pedido.HasValue && lista.Contains(x.Pedido.Value) && x.Estado >= Constantes.Agencias.ESTADO_EN_CURSO)
                .Select(x => new { x.Numero, Pedido = x.Pedido.Value, x.Estado, x.FechaEntrega }).ToListAsync().ConfigureAwait(false);
            foreach (int nota in lista)
            {
                var envio = envios.Where(x => x.Pedido == nota).OrderByDescending(x => x.Numero).FirstOrDefault();
                resultado[nota] = new SituacionNotaReposicion
                {
                    Existe = existen.Contains(nota),
                    EnMarcha = lineas.Any(l => l.Número == nota && (l.Estado != Constantes.EstadosLineaVenta.EN_CURSO || (l.Picking ?? 0) > 0)),
                    Envio = envio?.Numero,
                    EstadoEnvio = envio?.Estado,
                    FechaEntregaEnvio = envio?.FechaEntrega
                };
            }
            return resultado;
        }

        public async Task<Dictionary<int, EnviosAgencia>> EnviosAsync(IEnumerable<int> envios)
        {
            List<int> lista = (envios ?? Enumerable.Empty<int>()).Distinct().ToList();
            if (lista.Count == 0)
            {
                return new Dictionary<int, EnviosAgencia>();
            }
            List<EnviosAgencia> filas = await db.EnviosAgencias.AsNoTracking().Where(x => lista.Contains(x.Numero)).ToListAsync().ConfigureAwait(false);
            return filas.ToDictionary(x => x.Numero);
        }

        public async Task<Dictionary<int, string>> NombresAgenciasAsync()
        {
            var filas = await db.AgenciasTransportes.AsNoTracking().Select(a => new { a.Numero, a.Nombre }).ToListAsync().ConfigureAwait(false);
            return filas.GroupBy(a => a.Numero).ToDictionary(g => g.Key, g => g.First().Nombre?.Trim());
        }
    }
}
