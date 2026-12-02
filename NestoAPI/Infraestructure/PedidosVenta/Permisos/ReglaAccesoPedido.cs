using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Linq;

namespace NestoAPI.Infraestructure.PedidosVenta.Permisos
{
    // Permisos de los pedidos (Carlos 02/12/26), corte 2: quién puede MODIFICAR o BORRAR un pedido. Ver docs/claude/pedidos-venta.md,
    // «Quién puede ver, buscar y modificar un pedido».

    public enum AccionPedido
    {
        Modificar,
        Borrar
    }

    /// <summary>Quién pide la operación, sacado SIEMPRE del token (nunca de pedido.Usuario).</summary>
    public class UsuarioAccesoPedido
    {
        /// <summary>Sin dominio. Null o vacío = sin usuario (proceso interno: Hangfire, jobs).</summary>
        public string Usuario { get; set; }
        /// <summary>Los grupos que tiene de <see cref="ReglaAccesoPedido.GRUPOS_CONOCIDOS"/> (para decidir y para el rastro).</summary>
        public List<string> Grupos { get; set; } = new List<string>();
        /// <summary>Su código de vendedor (claim «Vendedor» de NestoApp o parámetro «Vendedor» de Nesto). Null si no es vendedor.</summary>
        public string Vendedor { get; set; }
        /// <summary>Su equipo (él y, si es jefe, los suyos), como <c>ServicioVendedores.VendedoresEquipoString</c>.</summary>
        public List<string> Equipo { get; set; } = new List<string>();
        /// <summary>Token de cliente de la tienda (TNV): nunca modifica (además, PedidosVentaController ya le da 403).</summary>
        public bool EsClienteTienda { get; set; }

        public bool SinUsuario => string.IsNullOrWhiteSpace(Usuario);
    }

    /// <summary>Lo que hace falta saber del pedido.</summary>
    public class PedidoAcceso
    {
        public string Empresa { get; set; }
        public int Numero { get; set; }
        /// <summary>El vendedor de la cabecera.</summary>
        public string Vendedor { get; set; }
        /// <summary>Los vendedores por grupo de producto del pedido (VendedoresPedidosGruposProductos: el de peluquería).</summary>
        public List<string> VendedoresGrupo { get; set; } = new List<string>();
        public CreadorPedido Creador { get; set; }

        /// <summary>Cabecera y grupos, sin repetir y sin vacíos.</summary>
        public List<string> Vendedores() => new[] { Vendedor }.Concat(VendedoresGrupo ?? new List<string>())
            .Select(v => v?.Trim())
            .Where(v => !string.IsNullOrEmpty(v))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public class DecisionAccesoPedido
    {
        public bool Puede { get; set; }
        /// <summary>Por qué sí (para el rastro): «Su vendedor», «Jefe de equipo», «Lo creó», «Tiendas», «Grupo Almacén»…</summary>
        public string Razon { get; set; }
        /// <summary>Por qué no, de usted. Null si puede.</summary>
        public string Motivo { get; set; }
    }

    /// <summary>
    /// LA REGLA (pura). Pueden modificar o borrar un pedido: (a) su vendedor (cabecera o de grupo) o el jefe de su equipo; (b) quien lo
    /// CREÓ; (c) cualquiera del grupo Tiendas (el cliente va a la tienda); (d) Almacén, Facturación, Administración, Dirección e
    /// Informática. Compras NO. Sin usuario (procesos internos sin token), sí: las rutas HTTP exigen [Authorize].
    /// </summary>
    public static class ReglaAccesoPedido
    {
        public const string CODIGO_PEDIDO_AJENO = "PEDIDO_AJENO";

        public const string RAZON_SIN_USUARIO = "Proceso interno (sin usuario)";
        public const string RAZON_TIENDAS = "Tiendas";
        public const string RAZON_VENDEDOR = "Su vendedor";
        public const string RAZON_JEFE_EQUIPO = "Jefe de equipo del vendedor";
        public const string RAZON_CREADOR = "Lo creó";

        /// <summary>Los grupos de oficina que pueden con cualquier pedido (d).</summary>
        public static readonly string[] GRUPOS_OFICINA =
        {
            Constantes.GruposSeguridad.ALMACEN,
            Constantes.GruposSeguridad.FACTURACION,
            Constantes.GruposSeguridad.ADMINISTRACION,
            Constantes.GruposSeguridad.DIRECCION,
            Constantes.GruposSeguridad.INFORMATICA
        };

        /// <summary>Los grupos que se miran en el token (los que deciden y, para el rastro, Compras y Vendedores).</summary>
        public static readonly string[] GRUPOS_CONOCIDOS = new[] { Constantes.GruposSeguridad.TIENDAS }
            .Concat(GRUPOS_OFICINA)
            .Concat(new[] { Constantes.GruposSeguridad.COMPRAS, Constantes.GruposSeguridad.VENDEDORES })
            .ToArray();

        private static bool EnGrupo(UsuarioAccesoPedido usuario, string grupo)
            => usuario?.Grupos != null && usuario.Grupos.Any(g => string.Equals(g?.Trim(), grupo, StringComparison.OrdinalIgnoreCase));

        /// <summary>Tiendas o un grupo de oficina: pueden con cualquier pedido y, en la búsqueda, encuentran los de cualquiera.</summary>
        public static bool PuedeConCualquierPedido(UsuarioAccesoPedido usuario)
            => usuario != null && !usuario.EsClienteTienda
               && (EnGrupo(usuario, Constantes.GruposSeguridad.TIENDAS) || GRUPOS_OFICINA.Any(g => EnGrupo(usuario, g)));

        /// <summary>El equipo del usuario (con él mismo), sin vacíos.</summary>
        public static List<string> EquipoCompleto(UsuarioAccesoPedido usuario)
            => (usuario?.Equipo ?? new List<string>())
                .Concat(new[] { usuario?.Vendedor })
                .Select(v => v?.Trim())
                .Where(v => !string.IsNullOrEmpty(v))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

        public static DecisionAccesoPedido PuedeModificar(UsuarioAccesoPedido usuario, PedidoAcceso pedido, AccionPedido accion = AccionPedido.Modificar)
        {
            if (usuario == null || usuario.SinUsuario)
            {
                return Si(RAZON_SIN_USUARIO);
            }
            if (pedido == null)
            {
                return Si("Sin pedido");
            }
            if (!usuario.EsClienteTienda)
            {
                if (EnGrupo(usuario, Constantes.GruposSeguridad.TIENDAS))
                {
                    return Si(RAZON_TIENDAS);
                }
                string oficina = GRUPOS_OFICINA.FirstOrDefault(g => EnGrupo(usuario, g));
                if (oficina != null)
                {
                    return Si("Grupo " + oficina);
                }
                List<string> vendedores = pedido.Vendedores();
                string propio = usuario.Vendedor?.Trim();
                if (!string.IsNullOrEmpty(propio) && vendedores.Contains(propio, StringComparer.OrdinalIgnoreCase))
                {
                    return Si(RAZON_VENDEDOR);
                }
                if (EquipoCompleto(usuario).Intersect(vendedores, StringComparer.OrdinalIgnoreCase).Any())
                {
                    return Si(RAZON_JEFE_EQUIPO);
                }
                if (ReglaCreadorPedido.EsElCreador(pedido.Creador, usuario.Usuario))
                {
                    return Si(RAZON_CREADOR);
                }
            }
            return new DecisionAccesoPedido { Puede = false, Motivo = TextoNoPuede(pedido, accion) };
        }

        private static DecisionAccesoPedido Si(string razon) => new DecisionAccesoPedido { Puede = true, Razon = razon };

        /// <summary>
        /// «El pedido 932100 es de DV y lo creó mjose: solo ellos, su jefe de equipo, las tiendas, Almacén, Administración o Dirección
        /// pueden modificarlo.»
        /// </summary>
        public static string TextoNoPuede(PedidoAcceso pedido, AccionPedido accion)
        {
            string verbo = accion == AccionPedido.Borrar ? "borrarlo" : "modificarlo";
            List<string> vendedores = pedido?.Vendedores() ?? new List<string>();
            string deQuien = vendedores.Count == 0 ? "no tiene vendedor" : "es de " + Enumerar(vendedores);
            string creador = pedido?.Creador?.Usuario;
            string numero = pedido == null ? string.Empty : pedido.Numero.ToString();
            return creador != null
                ? $"El pedido {numero} {deQuien} y lo creó {creador}: solo ellos, su jefe de equipo, las tiendas, Almacén, Administración o Dirección pueden {verbo}."
                : $"El pedido {numero} {deQuien}: solo su vendedor, su jefe de equipo, quien lo creó, las tiendas, Almacén, Administración o Dirección pueden {verbo}.";
        }

        private static string Enumerar(List<string> elementos)
            => elementos.Count == 1 ? elementos[0] : string.Join(", ", elementos.Take(elementos.Count - 1)) + " y " + elementos.Last();

        /// <summary>
        /// La línea informativa de la sombra: «[Permiso de pedido en sombra] USUARIO (grupos…) habría sido rechazado al MODIFICAR el pedido
        /// N del vendedor V, creado por C: motivo».
        /// </summary>
        public const string PREFIJO_SOMBRA = "[Permiso de pedido en sombra]";

        public static string LineaSombra(UsuarioAccesoPedido usuario, PedidoAcceso pedido, AccionPedido accion, DecisionAccesoPedido decision)
        {
            string grupos = usuario?.Grupos == null || usuario.Grupos.Count == 0 ? "sin grupos" : string.Join(", ", usuario.Grupos);
            string vendedorUsuario = string.IsNullOrWhiteSpace(usuario?.Vendedor) ? string.Empty : $"; vendedor {usuario.Vendedor.Trim()}";
            List<string> vendedores = pedido?.Vendedores() ?? new List<string>();
            string creador = pedido?.Creador?.Usuario == null
                ? "creador desconocido"
                : $"creado por {pedido.Creador.Usuario}" + (pedido.Creador.Fuente == FuenteCreadorPedido.PrimeraLinea ? " (primera línea)" : string.Empty);
            return $"{PREFIJO_SOMBRA} {usuario?.Usuario} ({grupos}{vendedorUsuario}) habría sido rechazado al " +
                $"{(accion == AccionPedido.Borrar ? "BORRAR" : "MODIFICAR")} el pedido {pedido?.Numero} del vendedor " +
                $"{(vendedores.Count == 0 ? "(ninguno)" : string.Join(", ", vendedores))}, {creador}: {decision?.Motivo}";
        }
    }
}
