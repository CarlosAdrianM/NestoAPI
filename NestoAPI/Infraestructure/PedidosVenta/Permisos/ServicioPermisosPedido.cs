using NestoAPI.Infraestructure.Exceptions;
using NestoAPI.Infraestructure.Seguridad;
using NestoAPI.Infraestructure.Vendedores;
using NestoAPI.Infrastructure;
using NestoAPI.Models;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Data.Entity;
using System.Linq;
using System.Net;
using System.Security.Claims;
using System.Security.Principal;
using System.Threading.Tasks;
using System.Transactions;

namespace NestoAPI.Infraestructure.PedidosVenta.Permisos
{
    public enum ModoPermisosPedido
    {
        /// <summary>«0»: ni se calcula ni se apunta.</summary>
        Apagado,
        /// <summary>Sin fila, vacío, «sombra» (o cualquier otro valor): no bloquea; apunta en ELMAH quién habría sido rechazado.</summary>
        Sombra,
        /// <summary>«1»: 403 PEDIDO_AJENO.</summary>
        Bloquea
    }

    /// <summary>
    /// El interruptor ParametrosUsuario empresa 1, «(defecto)», <see cref="CLAVE"/>. Lee solo la fila de «(defecto)» (no crea filas), con
    /// caché de <see cref="MINUTOS_CACHE"/> minutos y fuera de la transacción ambiente. Nunca lanza (si falla, sombra).
    /// </summary>
    public static class InterruptorPermisosPedido
    {
        public const string CLAVE = "PedidoVenta.PermisosModificar";
        public const int MINUTOS_CACHE = 2;
        internal const string USUARIO_DEFECTO = "(defecto)";
        private static readonly object bloqueo = new object();
        private static ModoPermisosPedido? cache;
        private static DateTime caduca;

        /// <summary>Para los tests (null = ParametrosUsuario).</summary>
        internal static ILectorParametrosUsuario Lector { get; set; }
        /// <summary>Para los tests: null = leer.</summary>
        internal static Func<ModoPermisosPedido> Forzado { get; set; }

        public static ModoPermisosPedido Modo()
        {
            if (Forzado != null)
            {
                return Forzado();
            }
            lock (bloqueo)
            {
                if (cache.HasValue && DateTime.Now < caduca)
                {
                    return cache.Value;
                }
            }
            ModoPermisosPedido modo;
            try
            {
                // La lectura abre su NVEntities: fuera del TransactionScope de quien guarda (unir pedidos), que si no escalaría a MSDTC
                using (new TransactionScope(TransactionScopeOption.Suppress))
                {
                    modo = Interpretar((Lector ?? new LectorParametrosUsuario()).LeerParametroSinDefecto(
                        Constantes.Empresas.EMPRESA_POR_DEFECTO, USUARIO_DEFECTO, CLAVE));
                }
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"[Permisos de pedidos] No se ha podido leer el interruptor {CLAVE}; queda en sombra. {ex.Message}", ex));
                modo = ModoPermisosPedido.Sombra;
            }
            lock (bloqueo)
            {
                cache = modo;
                caduca = DateTime.Now.AddMinutes(MINUTOS_CACHE);
            }
            return modo;
        }

        public static ModoPermisosPedido Interpretar(string valor)
        {
            switch (valor?.Trim().ToUpperInvariant())
            {
                case "1":
                    return ModoPermisosPedido.Bloquea;
                case "0":
                    return ModoPermisosPedido.Apagado;
                default:
                    return ModoPermisosPedido.Sombra;
            }
        }

        internal static void Olvidar()
        {
            lock (bloqueo)
            {
                cache = null;
                Forzado = null;
                Lector = null;
            }
        }
    }

    public interface IServicioPermisosPedido
    {
        /// <summary>
        /// La comprobación del PUT, el DELETE y el cambio de cliente. Apagado: nada. Sombra: si no puede, una línea en ELMAH (una por
        /// usuario, pedido, acción y día) y sigue. Bloquea: si no puede, <see cref="NestoBusinessException"/> 403 PEDIDO_AJENO. Si algo falla
        /// al calcular, deja seguir (a ELMAH).
        /// </summary>
        Task Comprobar(IPrincipal principal, string empresa, int numero, AccionPedido accion, string vendedorCabecera);

        /// <summary>Para el GET de un pedido: la decisión (también en sombra). Null si está apagado o no se ha podido calcular.</summary>
        Task<DecisionAccesoPedido> Calcular(IPrincipal principal, string empresa, int numero, string vendedorCabecera);

        /// <summary>Quién es el usuario del token (grupos, vendedor, equipo). Para la búsqueda y las listas. Lanza si no se puede saber.</summary>
        Task<UsuarioAccesoPedido> Usuario(IPrincipal principal);
    }

    public class ServicioPermisosPedido : IServicioPermisosPedido
    {
        public const int MINUTOS_CACHE_USUARIO = 5;
        public const string PARAMETRO_VENDEDOR = "Vendedor";

        private readonly NVEntities db;
        private readonly IServicioVendedores servicioVendedores;

        public ServicioPermisosPedido(NVEntities db, IServicioVendedores servicioVendedores)
        {
            this.db = db;
            this.servicioVendedores = servicioVendedores ?? new ServicioVendedores();
            ResolverUsuario = ResolverUsuarioDeBD;
            LeerPedido = LeerPedidoDeBD;
        }

        // Sustituibles en los tests
        internal Func<ModoPermisosPedido> Modo { get; set; } = InterruptorPermisosPedido.Modo;
        internal Func<IPrincipal, Task<UsuarioAccesoPedido>> ResolverUsuario { get; set; }
        internal Func<string, int, string, Task<PedidoAcceso>> LeerPedido { get; set; }
        internal Action<string> ApuntarSombra { get; set; } = linea => ElmahHelper.Log(new Exception(linea));
        internal Action<string, Exception> ApuntarFallo { get; set; } = (texto, ex) => ElmahHelper.Log(new Exception(texto + " " + ex?.Message, ex));
        internal Func<DateTime> Hoy { get; set; } = () => DateTime.Today;
        internal RegistroSombraPermisosPedido Registro { get; set; } = RegistroSombraPermisosPedido.Compartido;

        public Task<UsuarioAccesoPedido> Usuario(IPrincipal principal) => ResolverUsuario(principal);

        public async Task Comprobar(IPrincipal principal, string empresa, int numero, AccionPedido accion, string vendedorCabecera)
        {
            ModoPermisosPedido modo = Modo();
            if (modo == ModoPermisosPedido.Apagado)
            {
                return;
            }
            UsuarioAccesoPedido usuario;
            PedidoAcceso pedido;
            DecisionAccesoPedido decision;
            try
            {
                usuario = await ResolverUsuario(principal).ConfigureAwait(true);
                if (usuario == null || usuario.SinUsuario)
                {
                    return;
                }
                pedido = await LeerPedido(empresa, numero, vendedorCabecera).ConfigureAwait(true);
                decision = ReglaAccesoPedido.PuedeModificar(usuario, pedido, accion);
            }
            catch (Exception ex)
            {
                ApuntarFallo($"[Permisos de pedidos] No se ha podido comprobar quién puede tocar el pedido {numero}; se deja seguir.", ex);
                return;
            }
            if (decision.Puede)
            {
                return;
            }
            if (modo == ModoPermisosPedido.Bloquea)
            {
                throw new NestoBusinessException(decision.Motivo, new ErrorContext
                {
                    ErrorCode = ReglaAccesoPedido.CODIGO_PEDIDO_AJENO,
                    Empresa = empresa?.Trim(),
                    Pedido = numero,
                    Usuario = usuario.Usuario
                })
                { StatusCode = HttpStatusCode.Forbidden };
            }
            try
            {
                if (Registro.PrimeraVezHoy(usuario.Usuario, empresa, numero, accion, Hoy()))
                {
                    ApuntarSombra(ReglaAccesoPedido.LineaSombra(usuario, pedido, accion, decision));
                }
            }
            catch (Exception ex)
            {
                ApuntarFallo("[Permisos de pedidos] No se ha podido apuntar la sombra.", ex);
            }
        }

        public async Task<DecisionAccesoPedido> Calcular(IPrincipal principal, string empresa, int numero, string vendedorCabecera)
        {
            try
            {
                if (Modo() == ModoPermisosPedido.Apagado)
                {
                    return null;
                }
                UsuarioAccesoPedido usuario = await ResolverUsuario(principal).ConfigureAwait(true);
                if (usuario == null || usuario.SinUsuario || usuario.EsClienteTienda)
                {
                    return null;
                }
                PedidoAcceso pedido = await LeerPedido(empresa, numero, vendedorCabecera).ConfigureAwait(true);
                return ReglaAccesoPedido.PuedeModificar(usuario, pedido, AccionPedido.Modificar);
            }
            catch (Exception ex)
            {
                ApuntarFallo($"[Permisos de pedidos] No se ha podido calcular si se puede modificar el pedido {numero}.", ex);
                return null;
            }
        }

        /// <summary>
        /// El pedido contra la BD por el MISMO contexto (dentro de la transacción de quien guarda, si la hay): vendedores por grupo y creador.
        /// </summary>
        private async Task<PedidoAcceso> LeerPedidoDeBD(string empresa, int numero, string vendedorCabecera)
        {
            string empresaPedido = string.IsNullOrWhiteSpace(empresa) ? Constantes.Empresas.EMPRESA_POR_DEFECTO : empresa.Trim();
            string vendedor = vendedorCabecera;
            if (vendedor == null)
            {
                var cabecera = await db.CabPedidoVtas.Where(c => c.Empresa == empresaPedido && c.Número == numero)
                    .Select(c => new { c.Vendedor }).FirstOrDefaultAsync().ConfigureAwait(true);
                if (cabecera == null)
                {
                    return null; // no existe: que conteste el 404 de quien llama
                }
                vendedor = cabecera.Vendedor ?? string.Empty;
            }
            List<string> grupos = await db.VendedoresPedidosGruposProductos
                .Where(v => v.Empresa == empresaPedido && v.Pedido == numero)
                .Select(v => v.Vendedor).ToListAsync().ConfigureAwait(true);
            CreadorPedido creador = await LectorCreadorPedido.Leer(db, empresaPedido, numero).ConfigureAwait(true);
            return new PedidoAcceso
            {
                Empresa = empresaPedido,
                Numero = numero,
                Vendedor = vendedor?.Trim(),
                VendedoresGrupo = grupos.Select(g => g?.Trim()).ToList(),
                Creador = creador
            };
        }

        private static readonly ConcurrentDictionary<string, Tuple<DateTime, string, List<string>>> cacheVendedor =
            new ConcurrentDictionary<string, Tuple<DateTime, string, List<string>>>(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// El usuario del token: nombre sin dominio, grupos (<see cref="PrincipalExtensions.IsInRoleSinDominio(IPrincipal, string)"/>), y su
        /// vendedor y equipo como en <see cref="ClientesDelVendedor"/> (claim «Vendedor» de NestoApp; si no, el parámetro «Vendedor» PROPIO
        /// de Nesto, sin caer en «(defecto)»). Vendedor y equipo, en caché <see cref="MINUTOS_CACHE_USUARIO"/> minutos y fuera de la
        /// transacción ambiente (otras conexiones).
        /// </summary>
        private async Task<UsuarioAccesoPedido> ResolverUsuarioDeBD(IPrincipal principal)
        {
            UsuarioAccesoPedido usuario = UsuarioDelToken(principal);
            if (usuario.SinUsuario || usuario.EsClienteTienda)
            {
                return usuario;
            }
            string claimVendedor = (principal?.Identity as ClaimsIdentity)?.FindFirst("Vendedor")?.Value?.Trim();
            string clave = usuario.Usuario + "|" + (claimVendedor ?? string.Empty);
            if (cacheVendedor.TryGetValue(clave, out Tuple<DateTime, string, List<string>> guardado) && guardado.Item1 > DateTime.Now)
            {
                usuario.Vendedor = guardado.Item2;
                usuario.Equipo = guardado.Item3;
                return usuario;
            }
            using (new TransactionScope(TransactionScopeOption.Suppress, TransactionScopeAsyncFlowOption.Enabled))
            {
                string vendedor = !string.IsNullOrEmpty(claimVendedor)
                    ? claimVendedor
                    : Controllers.ParametrosUsuarioController.LeerParametroSinDefecto(Constantes.Empresas.EMPRESA_POR_DEFECTO, usuario.Usuario, PARAMETRO_VENDEDOR)?.Trim();
                List<string> equipo = string.IsNullOrEmpty(vendedor)
                    ? new List<string>()
                    : await servicioVendedores.VendedoresEquipoString(Constantes.Empresas.EMPRESA_POR_DEFECTO, vendedor).ConfigureAwait(true) ?? new List<string>();
                usuario.Vendedor = string.IsNullOrEmpty(vendedor) ? null : vendedor;
                usuario.Equipo = equipo.Select(e => e?.Trim()).Where(e => !string.IsNullOrEmpty(e)).ToList();
            }
            cacheVendedor[clave] = Tuple.Create(DateTime.Now.AddMinutes(MINUTOS_CACHE_USUARIO), usuario.Vendedor, usuario.Equipo);
            return usuario;
        }

        /// <summary>Lo que sale del token sin ir a la BD: usuario sin dominio, grupos y si es cliente de la tienda.</summary>
        public static UsuarioAccesoPedido UsuarioDelToken(IPrincipal principal)
        {
            var usuario = new UsuarioAccesoPedido();
            if (principal?.Identity?.IsAuthenticated != true)
            {
                return usuario;
            }
            usuario.Usuario = RegistroCreadorPedido.Normalizar(principal.Identity.Name);
            usuario.EsClienteTienda = ValidadorAccesoCliente.EsClienteTienda(principal);
            usuario.Grupos = ReglaAccesoPedido.GRUPOS_CONOCIDOS.Where(g => principal.IsInRoleSinDominio(g)).ToList();
            return usuario;
        }
    }

    /// <summary>
    /// El tope de la sombra: una línea por usuario + pedido + acción y día (en memoria del proceso; al cambiar de día se vacía).
    /// </summary>
    public class RegistroSombraPermisosPedido
    {
        public static readonly RegistroSombraPermisosPedido Compartido = new RegistroSombraPermisosPedido();

        private readonly object candado = new object();
        private readonly HashSet<string> vistas = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private DateTime dia = DateTime.MinValue;

        public bool PrimeraVezHoy(string usuario, string empresa, int numero, AccionPedido accion, DateTime hoy)
        {
            lock (candado)
            {
                if (hoy.Date != dia)
                {
                    vistas.Clear();
                    dia = hoy.Date;
                }
                return vistas.Add($"{usuario?.Trim()}|{empresa?.Trim()}|{numero}|{accion}");
            }
        }
    }
}
