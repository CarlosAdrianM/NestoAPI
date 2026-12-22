using NestoAPI.Infraestructure.PedidosVenta.Permisos;
using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Data.Entity;
using System.Linq;
using System.Security.Principal;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.Rapports
{
    // Sugerencia 1610 (jefe de ventas; decisión de Carlos 04/12/26): al registrar un rapport NUEVO, el contacto «de trabajo» del cliente,
    // aunque se haya empezado desde otro contacto (el de facturación, por ejemplo). Ver docs/claude/clientes.md,
    // «Rapports: el contacto de trabajo al registrar (sugerencia 1610, 14/12/26)».

    /// <summary>Un contacto del cliente tal como se enseña al vendedor.</summary>
    public class ContactoDeTrabajoDTO
    {
        public string Contacto { get; set; }
        public string Nombre { get; set; }
        /// <summary>«Dirección, Población».</summary>
        public string Direccion { get; set; }
        public short? Estado { get; set; }
        /// <summary>El vendedor de la ficha de ese contacto (Nesto lo usa para «Quitar de mi listado» si el rapport cambia de contacto).</summary>
        public string Vendedor { get; set; }
    }

    /// <summary>GET api/SeguimientosClientes/ContactoDeTrabajo.</summary>
    public class RespuestaContactoDeTrabajo
    {
        /// <summary>
        /// <see cref="ReglaContactoDeTrabajo.NADA"/> (se guarda donde está, sin preguntar), <see cref="ReglaContactoDeTrabajo.PROPONER"/>
        /// (un solo contacto de trabajo, distinto del actual) o <see cref="ReglaContactoDeTrabajo.ELEGIR"/> (varios). Sin ninguno,
        /// Nada desde la sugerencia 1749 (22/12/26); <see cref="ReglaContactoDeTrabajo.AVISAR"/> ya no se devuelve.
        /// </summary>
        public string Accion { get; set; }
        /// <summary>Los contactos de trabajo (sin anulados), en orden de contacto. Vacía con Nada o Avisar.</summary>
        public List<ContactoDeTrabajoDTO> Contactos { get; set; } = new List<ContactoDeTrabajoDTO>();
        /// <summary>El contacto desde el que se está registrando el rapport. Null si el usuario no es vendedor de calle ni de teléfono.</summary>
        public ContactoDeTrabajoDTO ContactoActual { get; set; }
        /// <summary>0 (calle) o 9 (teléfono). Null si el usuario no es vendedor de calle ni de teléfono.</summary>
        public short? EstadoDeTrabajo { get; set; }
        /// <summary>El texto de usted para enseñar. Null con Nada.</summary>
        public string Mensaje { get; set; }
    }

    /// <summary>Lo que se lee de la BD: los contactos del cliente y el estado del vendedor del usuario (Vendedores.Estado).</summary>
    public class LecturaContactoDeTrabajo
    {
        public short? EstadoVendedor { get; set; }
        public List<ContactoDeTrabajoDTO> Contactos { get; set; } = new List<ContactoDeTrabajoDTO>();
    }

    /// <summary>
    /// LA REGLA (pura). «De trabajo» depende del vendedor que registra, con lo que ya existía (sugerencia 582,
    /// <see cref="Clientes.ContactoTelefonicoPrimero"/>): vendedor presencial (Vendedores.Estado 0, el equipo de calle) → los contactos en
    /// estado 0 (<see cref="Constantes.Clientes.Estados.VISITA_PRESENCIAL"/>); vendedor telefónico (Vendedores.Estado 9) → los contactos en
    /// estado 9 (<see cref="Constantes.Clientes.Estados.VISITA_TELEFONICA"/>). Cualquier otro (sin vendedor, «NV», peluquería, mini…): nada,
    /// se guarda donde está, como antes. Los anulados (estado negativo) nunca son de trabajo.
    /// </summary>
    public static class ReglaContactoDeTrabajo
    {
        public const string NADA = "Nada";
        public const string PROPONER = "Proponer";
        public const string ELEGIR = "Elegir";
        public const string AVISAR = "Avisar";

        /// <summary>El estado de cliente con el que trabaja ese vendedor; null si no es de calle ni de teléfono.</summary>
        public static short? EstadoDeTrabajo(string vendedor, short? estadoVendedor)
        {
            if (string.IsNullOrWhiteSpace(vendedor) || !estadoVendedor.HasValue
                || string.Equals(vendedor.Trim(), Constantes.Vendedores.VENDEDOR_GENERAL, StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }
            if (estadoVendedor.Value == Constantes.Vendedores.ESTADO_VENDEDOR_PRESENCIAL)
            {
                return Constantes.Clientes.Estados.VISITA_PRESENCIAL;
            }
            if (estadoVendedor.Value == Constantes.Vendedores.ESTADO_VENDEDOR_TELEFONICO)
            {
                return Constantes.Clientes.Estados.VISITA_TELEFONICA;
            }
            return null;
        }

        public static string DescripcionEstado(short estado)
            => estado == Constantes.Clientes.Estados.VISITA_TELEFONICA ? "visita telefónica"
             : estado == Constantes.Clientes.Estados.VISITA_PRESENCIAL ? "visita presencial"
             : null;

        private static string EstadoTexto(short estado)
        {
            string descripcion = DescripcionEstado(estado);
            return descripcion == null ? $"estado {estado}" : $"estado {estado} ({descripcion})";
        }

        /// <summary>«Contacto 0 — NOMBRE, Dirección, Población».</summary>
        public static string Texto(ContactoDeTrabajoDTO contacto)
        {
            if (contacto == null)
            {
                return string.Empty;
            }
            string texto = $"contacto {contacto.Contacto?.Trim()}";
            if (!string.IsNullOrWhiteSpace(contacto.Nombre))
            {
                texto += $" — {contacto.Nombre.Trim()}";
            }
            if (!string.IsNullOrWhiteSpace(contacto.Direccion))
            {
                texto += $", {contacto.Direccion.Trim()}";
            }
            return texto;
        }

        private static bool MismoContacto(string a, string b)
            => string.Equals(a?.Trim(), b?.Trim(), StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// Qué hacer antes de guardar. <paramref name="contactoActual"/> es el contacto desde el que se registra (debe estar en
        /// <paramref name="contactos"/>; si no, quien llama contesta 404).
        /// </summary>
        public static RespuestaContactoDeTrabajo Decidir(string vendedor, short? estadoVendedor, string contactoActual, IEnumerable<ContactoDeTrabajoDTO> contactos)
        {
            short? estadoTrabajo = EstadoDeTrabajo(vendedor, estadoVendedor);
            if (!estadoTrabajo.HasValue)
            {
                return new RespuestaContactoDeTrabajo { Accion = NADA };
            }
            List<ContactoDeTrabajoDTO> todos = (contactos ?? Enumerable.Empty<ContactoDeTrabajoDTO>()).Where(c => c != null).ToList();
            ContactoDeTrabajoDTO actual = todos.FirstOrDefault(c => MismoContacto(c.Contacto, contactoActual));
            List<ContactoDeTrabajoDTO> deTrabajo = todos
                .Where(c => c.Estado.HasValue && c.Estado.Value >= 0 && c.Estado.Value == estadoTrabajo.Value)
                .OrderBy(c => c.Contacto?.Trim()?.Length ?? 0).ThenBy(c => c.Contacto?.Trim(), StringComparer.Ordinal)
                .ToList();
            var respuesta = new RespuestaContactoDeTrabajo
            {
                EstadoDeTrabajo = estadoTrabajo,
                ContactoActual = actual,
                Contactos = deTrabajo
            };
            string estado = EstadoTexto(estadoTrabajo.Value);

            if (deTrabajo.Any(c => MismoContacto(c.Contacto, contactoActual)))
            {
                respuesta.Accion = NADA;
                return respuesta;
            }
            if (deTrabajo.Count == 1)
            {
                respuesta.Accion = PROPONER;
                respuesta.Mensaje = $"Ha empezado desde el contacto {contactoActual?.Trim()}, que no es el contacto con el que usted trabaja ({estado})." +
                    Environment.NewLine + Environment.NewLine +
                    $"Este rapport se va a registrar en el {Texto(deTrabajo[0])}. ¿Es correcto?";
                return respuesta;
            }
            if (deTrabajo.Count > 1)
            {
                respuesta.Accion = ELEGIR;
                respuesta.Mensaje = $"Este cliente tiene {deTrabajo.Count} contactos en {estado} y el contacto {contactoActual?.Trim()}, desde el que ha " +
                    "empezado, no es ninguno de ellos. ¿En cuál quiere registrar el rapport?";
                return respuesta;
            }
            // Sugerencia 1749 (Sancho; decisión de Carlos 22/12/26): sin ningún contacto de trabajo no hay otro donde ponerlo y la pregunta
            // («Este cliente no tiene ningún contacto en estado 0… ¿Quiere registrar el rapport en el contacto 1?») solo costaba un clic.
            // Se guarda donde se empezó, sin preguntar. AVISAR ya no se devuelve; la constante se queda porque Nesto la conoce.
            respuesta.Accion = NADA;
            return respuesta;
        }
    }

    /// <summary>Sugerencia 1610: el usuario del token y una sola consulta corta.</summary>
    public class ServicioContactoDeTrabajo
    {
        private readonly Func<IPrincipal, Task<UsuarioAccesoPedido>> resolverUsuario;
        private readonly Func<string, string, string, Task<LecturaContactoDeTrabajo>> leer;

        /// <param name="resolverUsuario">principal → usuario con su vendedor (<see cref="IServicioPermisosPedido.Usuario"/>).</param>
        /// <param name="leer">(empresa, cliente, vendedor) → contactos del cliente y estado del vendedor.</param>
        public ServicioContactoDeTrabajo(Func<IPrincipal, Task<UsuarioAccesoPedido>> resolverUsuario, Func<string, string, string, Task<LecturaContactoDeTrabajo>> leer)
        {
            this.resolverUsuario = resolverUsuario ?? throw new ArgumentNullException(nameof(resolverUsuario));
            this.leer = leer ?? throw new ArgumentNullException(nameof(leer));
        }

        /// <summary>Null si el cliente o el contacto no existen (404). Si el usuario no es vendedor, Nada sin ir a la BD.</summary>
        public async Task<RespuestaContactoDeTrabajo> Calcular(IPrincipal principal, string empresa, string cliente, string contacto)
        {
            UsuarioAccesoPedido usuario = await resolverUsuario(principal).ConfigureAwait(false);
            if (usuario == null || usuario.SinUsuario || usuario.EsClienteTienda || string.IsNullOrWhiteSpace(usuario.Vendedor)
                || string.Equals(usuario.Vendedor.Trim(), Constantes.Vendedores.VENDEDOR_GENERAL, StringComparison.OrdinalIgnoreCase))
            {
                return new RespuestaContactoDeTrabajo { Accion = ReglaContactoDeTrabajo.NADA };
            }
            LecturaContactoDeTrabajo lectura = await leer(empresa, cliente, usuario.Vendedor.Trim()).ConfigureAwait(false);
            if (lectura?.Contactos == null || !lectura.Contactos.Any(c => string.Equals(c.Contacto?.Trim(), contacto?.Trim(), StringComparison.OrdinalIgnoreCase)))
            {
                return null;
            }
            return ReglaContactoDeTrabajo.Decidir(usuario.Vendedor, lectura.EstadoVendedor, contacto, lectura.Contactos);
        }

        /// <summary>
        /// UNA consulta: los contactos del cliente (todos, también los anulados, para saber si el actual existe) y, en la misma, el estado
        /// del vendedor del usuario en la empresa por defecto (subconsulta por clave primaria).
        /// </summary>
        public static async Task<LecturaContactoDeTrabajo> LeerDeBD(NVEntities db, string empresa, string cliente, string vendedor)
        {
            string empresaVendedor = Constantes.Empresas.EMPRESA_POR_DEFECTO;
            var filas = await db.Clientes
                .Where(c => c.Empresa == empresa && c.Nº_Cliente == cliente)
                .Select(c => new
                {
                    c.Contacto,
                    c.Nombre,
                    c.Dirección,
                    c.Población,
                    c.Estado,
                    c.Vendedor,
                    EstadoVendedor = db.Vendedores.Where(v => v.Empresa == empresaVendedor && v.Número == vendedor)
                        .Select(v => (short?)v.Estado).FirstOrDefault()
                })
                .ToListAsync().ConfigureAwait(false);
            return new LecturaContactoDeTrabajo
            {
                EstadoVendedor = filas.Select(f => f.EstadoVendedor).FirstOrDefault(),
                Contactos = filas.Select(f => new ContactoDeTrabajoDTO
                {
                    Contacto = f.Contacto?.Trim(),
                    Nombre = f.Nombre?.Trim(),
                    Direccion = string.Join(", ", new[] { f.Dirección?.Trim(), f.Población?.Trim() }.Where(t => !string.IsNullOrEmpty(t))),
                    Estado = f.Estado,
                    Vendedor = f.Vendedor?.Trim()
                }).ToList()
            };
        }
    }
}
