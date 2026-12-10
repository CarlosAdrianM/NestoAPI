using NestoAPI.Infraestructure.PedidosVenta.Permisos;
using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Principal;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.Rapports
{
    /// <summary>
    /// Sugerencia 1628 (Carlos 10/12/26): la búsqueda de rapports por una palabra de «Lista de Rapports». LA REGLA (pura):
    /// - «Mis clientes»: los rapports de los clientes cuyo vendedor es alguien del EQUIPO de quien busca (él y, si es jefe, los suyos),
    ///   en CUALQUIER contacto de la ficha (Clientes) o como vendedor de un grupo de productos (VendedoresClientesGruposProductos, el de
    ///   peluquería). Es la regla de <see cref="Seguridad.ClientesDelVendedor"/>, y el equipo, el de la lista y la búsqueda de pedidos
    ///   (<see cref="ReglaAccesoPedido.EquipoCompleto"/>). Cuenta el vendedor de la ficha HOY, no quién escribió el rapport: si el
    ///   cliente es ahora suyo, ve también los del vendedor anterior.
    /// - «Ver todos»: la regla de siempre de «ver clientes de todos los vendedores» de Nesto (Administración, Dirección o el
    ///   parámetro <see cref="PARAMETRO_VER_CLIENTES_TODOS"/>; SelectorClienteService.ConstruirUrlBusqueda) más la de la API
    ///   (<see cref="Seguridad.ClientesDelVendedor.PARAMETRO_VER_TODOS"/> = «1») e Informática. Sin permiso, «todos» es un 403.
    /// </summary>
    public static class ReglaRapportsFiltrados
    {
        /// <summary>Parámetro de Nesto (empresa 1) que deja ver clientes de todos los vendedores («1» o «true»).</summary>
        public const string PARAMETRO_VER_CLIENTES_TODOS = "PermitirVerClientesTodosLosVendedores";

        /// <summary>
        /// La preferencia de Nesto (empresa 1) con la posición del interruptor «Ver rapports de todos los vendedores» («1» = todos).
        /// La API no la lee: solo la guarda Nesto. Fila «(defecto)» = «0»: Scripts/Sugerencia1628_RapportsVerTodosLosVendedores.sql.
        /// </summary>
        public const string PARAMETRO_PREFERENCIA = "RapportsVerTodosLosVendedores";

        public const string MOTIVO_SIN_PERMISO = "No tiene permiso para ver los rapports de todos los vendedores. Busque en los de sus clientes.";

        /// <summary>Los grupos que ven los rapports de todos los clientes sin parámetro.</summary>
        public static readonly string[] GRUPOS_VEN_TODOS =
        {
            Constantes.GruposSeguridad.ADMINISTRACION,
            Constantes.GruposSeguridad.DIRECCION,
            Constantes.GruposSeguridad.INFORMATICA
        };

        /// <summary>«1» o «true» (como Parametros.EsSi de Nesto).</summary>
        public static bool EsSi(string valor)
        {
            string texto = (valor ?? string.Empty).Trim();
            return texto == "1" || string.Equals(texto, "true", StringComparison.OrdinalIgnoreCase);
        }

        /// <param name="leerParametro">clave → valor del parámetro del usuario (empresa 1). Solo se llama si hace falta.</param>
        public static bool PuedeVerTodos(UsuarioAccesoPedido usuario, Func<string, string> leerParametro)
        {
            if (usuario == null || usuario.SinUsuario || usuario.EsClienteTienda)
            {
                return false;
            }
            if (usuario.Grupos != null && usuario.Grupos.Any(g => GRUPOS_VEN_TODOS.Contains(g?.Trim(), StringComparer.OrdinalIgnoreCase)))
            {
                return true;
            }
            if (leerParametro == null)
            {
                return false;
            }
            return EsSi(leerParametro(PARAMETRO_VER_CLIENTES_TODOS))
                || leerParametro(Seguridad.ClientesDelVendedor.PARAMETRO_VER_TODOS)?.Trim() == "1";
        }

        /// <summary>
        /// Los rapports cuyo comentario contiene <paramref name="filtro"/> y, con <paramref name="vendedores"/> (null = todos), solo los de
        /// clientes de esos vendedores: EXISTS en Clientes (cualquier contacto) o en VendedoresClientesGruposProductos, en una sola consulta.
        /// El vendedor con Trim, como <see cref="Seguridad.ClientesDelVendedor"/>; empresa y cliente, por la clave.
        /// </summary>
        public static IQueryable<SeguimientoCliente> Filtrar(IQueryable<SeguimientoCliente> seguimientos, IQueryable<Cliente> clientes,
            IQueryable<VendedorClienteGrupoProducto> grupos, string filtro, List<string> vendedores)
        {
            string texto = filtro ?? string.Empty;
            IQueryable<SeguimientoCliente> resultado = seguimientos.Where(s => s.Comentarios != null && s.Comentarios.Contains(texto));
            if (vendedores == null)
            {
                return resultado;
            }
            List<string> equipo = vendedores;
            return resultado.Where(s =>
                clientes.Any(c => c.Empresa == s.Empresa && c.Nº_Cliente == s.Número && equipo.Contains(c.Vendedor.Trim()))
                || grupos.Any(g => g.Empresa == s.Empresa && g.Cliente == s.Número && equipo.Contains(g.Vendedor.Trim())));
        }

        /// <summary>La misma proyección que la búsqueda de siempre (GET api/SeguimientosClientes?vendedor=&amp;filtro=), del más nuevo al más viejo.</summary>
        public static IQueryable<SeguimientoClienteDTO> Proyectar(IQueryable<SeguimientoCliente> seguimientos)
            => seguimientos.Select(s => new SeguimientoClienteDTO
            {
                Aparatos = s.Aparatos,
                Aviso = s.Aviso,
                Cliente = s.Número,
                ClienteNuevo = s.ClienteNuevo,
                Comentarios = s.Comentarios,
                Contacto = s.Contacto,
                Direccion = s.Cliente.Dirección,
                Empresa = s.Empresa,
                Estado = (SeguimientoClienteDTO.EstadoSeguimientoDTO)s.Estado,
                Fecha = s.Fecha,
                GestionAparatos = s.GestiónAparatos,
                Id = s.NºOrden,
                Nombre = s.Cliente.Nombre,
                Pedido = s.Pedido,
                PrimeraVisita = s.PrimeraVisita,
                Tipo = s.Tipo.Trim(),
                Usuario = s.Usuario,
                Vendedor = s.Vendedor
            }).OrderByDescending(s => s.Id);
    }

    /// <summary>Lo que contesta la búsqueda: o la lista o que no tiene permiso para «todos» (403).</summary>
    public class ResultadoRapportsFiltrados
    {
        public bool SinPermiso { get; set; }
        public string Motivo { get; set; }
        public List<SeguimientoClienteDTO> Rapports { get; set; } = new List<SeguimientoClienteDTO>();
    }

    /// <summary>
    /// Sugerencia 1628: quién es el usuario (del TOKEN, nunca del vendedor que mande el cliente: <see cref="IServicioPermisosPedido.Usuario"/>,
    /// con su vendedor y su equipo en caché) y la búsqueda con su alcance.
    /// </summary>
    public class ServicioRapportsFiltrados
    {
        private readonly Func<IPrincipal, Task<UsuarioAccesoPedido>> resolverUsuario;
        private readonly Func<string, string, string> leerParametro;

        /// <param name="resolverUsuario">principal → usuario con grupos, vendedor y equipo.</param>
        /// <param name="leerParametro">(usuario, clave) → valor del parámetro de ese usuario en la empresa 1.</param>
        public ServicioRapportsFiltrados(Func<IPrincipal, Task<UsuarioAccesoPedido>> resolverUsuario, Func<string, string, string> leerParametro)
        {
            this.resolverUsuario = resolverUsuario ?? throw new ArgumentNullException(nameof(resolverUsuario));
            this.leerParametro = leerParametro;
        }

        public async Task<bool> PuedeVerTodos(IPrincipal principal)
        {
            UsuarioAccesoPedido usuario = await resolverUsuario(principal).ConfigureAwait(false);
            return ReglaRapportsFiltrados.PuedeVerTodos(usuario, Lector(usuario));
        }

        private Func<string, string> Lector(UsuarioAccesoPedido usuario)
            => leerParametro == null || usuario == null || usuario.SinUsuario ? (Func<string, string>)null : clave => leerParametro(usuario.Usuario, clave);

        /// <summary>
        /// Sin texto, nada (antes un filtro vacío traía TODOS los rapports). Con «todos» y sin permiso, <see cref="ResultadoRapportsFiltrados.SinPermiso"/>.
        /// Sin vendedor (ni equipo) y sin «todos», lista vacía.
        /// </summary>
        public async Task<ResultadoRapportsFiltrados> Buscar(IPrincipal principal, string filtro, bool todosLosVendedores,
            IQueryable<SeguimientoCliente> seguimientos, IQueryable<Cliente> clientes, IQueryable<VendedorClienteGrupoProducto> grupos)
        {
            UsuarioAccesoPedido usuario = await resolverUsuario(principal).ConfigureAwait(false);
            if (usuario == null || usuario.SinUsuario || usuario.EsClienteTienda)
            {
                return new ResultadoRapportsFiltrados { SinPermiso = true, Motivo = ReglaRapportsFiltrados.MOTIVO_SIN_PERMISO };
            }
            List<string> vendedores = null;
            if (todosLosVendedores)
            {
                if (!ReglaRapportsFiltrados.PuedeVerTodos(usuario, Lector(usuario)))
                {
                    return new ResultadoRapportsFiltrados { SinPermiso = true, Motivo = ReglaRapportsFiltrados.MOTIVO_SIN_PERMISO };
                }
            }
            else
            {
                vendedores = ReglaAccesoPedido.EquipoCompleto(usuario);
                if (vendedores.Count == 0)
                {
                    return new ResultadoRapportsFiltrados();
                }
            }
            if (string.IsNullOrWhiteSpace(filtro))
            {
                return new ResultadoRapportsFiltrados();
            }
            IQueryable<SeguimientoCliente> filtrados = ReglaRapportsFiltrados.Filtrar(seguimientos, clientes, grupos, filtro.Trim(), vendedores);
            return new ResultadoRapportsFiltrados { Rapports = ReglaRapportsFiltrados.Proyectar(filtrados).ToList() };
        }
    }
}
