using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Data.Entity;
using System.Linq;
using System.Security.Principal;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.Clientes
{
    /// <summary>Sugerencia 1518: una ficha (contacto) del cliente, lo justo para cambiar la dirección de facturación.</summary>
    public class FichaDireccionFacturacion
    {
        public string Contacto { get; set; }
        public short? Estado { get; set; }
        public bool ClientePrincipal { get; set; }
        /// <summary>Clientes.ContactoDefecto de esta ficha (la entrega por defecto: solo cuenta el de la principal).</summary>
        public string ContactoDefecto { get; set; }
        public string Nombre { get; set; }
        public string Direccion { get; set; }
        public string CodigoPostal { get; set; }
        public string Poblacion { get; set; }
        public string Nif { get; set; }
    }

    /// <summary>Sugerencia 1518: cuerpo del POST api/Clientes/{empresa}/{cliente}/DireccionFacturacion.</summary>
    public class PeticionDireccionFacturacionDTO
    {
        /// <summary>El contacto (activo, del mismo cliente) que pasa a ser la dirección de facturación (ClientePrincipal).</summary>
        public string Contacto { get; set; }
    }

    /// <summary>Sugerencia 1518: respuesta del POST (ensayo o de verdad).</summary>
    public class ResultadoDireccionFacturacionDTO
    {
        public string Empresa { get; set; }
        public string Cliente { get; set; }
        /// <summary>El contacto que queda como dirección de facturación.</summary>
        public string Contacto { get; set; }
        /// <summary>«contacto 1 (CALLE MENOR, 5, 28001 MADRID)».</summary>
        public string DireccionNueva { get; set; }
        /// <summary>Los contactos que dejan de ser la dirección de facturación (normalmente uno; ninguno si no había).</summary>
        public List<string> ContactosAnteriores { get; set; } = new List<string>();
        public List<string> DireccionesAnteriores { get; set; } = new List<string>();
        /// <summary>La dirección de entrega por defecto después del cambio (no cambia), o null si no tiene.</summary>
        public string ContactoEntregaPorDefecto { get; set; }
        public bool Ensayo { get; set; }
        /// <summary>True solo si se ha escrito (no en el ensayo ni si ya lo era).</summary>
        public bool Cambiado { get; set; }
        /// <summary>False si el contacto ya era la única dirección de facturación: no hay nada que hacer.</summary>
        public bool HayCambios { get; set; }
        /// <summary>Lo que pasará (ensayo) o lo que ha pasado, de usted, para enseñarlo tal cual.</summary>
        public string Mensaje { get; set; }
        public List<string> Avisos { get; set; } = new List<string>();
    }

    /// <summary>Sugerencia 1518: GET api/Clientes/DireccionFacturacion/PuedeCambiar.</summary>
    public class PermisoDireccionFacturacionDTO
    {
        public bool PuedeCambiar { get; set; }
        /// <summary>Por qué no (de usted), o null si puede.</summary>
        public string Motivo { get; set; }
    }

    /// <summary>Lo que decide la regla: qué escribir, o por qué no.</summary>
    public class DecisionDireccionFacturacion
    {
        /// <summary>200, 400 o 404.</summary>
        public int Estado { get; set; } = 200;
        public string Motivo { get; set; }
        public FichaDireccionFacturacion Elegida { get; set; }
        /// <summary>Las fichas que hoy tienen ClientePrincipal y lo pierden (ordenadas por contacto).</summary>
        public List<FichaDireccionFacturacion> Quitar { get; set; } = new List<FichaDireccionFacturacion>();
        /// <summary>False si la elegida ya era la única principal.</summary>
        public bool HayCambios { get; set; }
        /// <summary>La entrega por defecto de hoy (el ContactoDefecto de la principal que manda), o null.</summary>
        public string ContactoEntrega { get; set; }
        /// <summary>Si no es null, se escribe en el ContactoDefecto de la elegida para que la entrega por defecto no cambie.</summary>
        public string ContactoDefectoACopiar { get; set; }
        /// <summary>
        /// Carlos 10/12/26: si hay contactos sin NIF y todos los que lo tienen llevan el mismo, ese NIF (tal como está escrito en la ficha)
        /// se copia a <see cref="ContactosSinNif"/>. Null si no hay nada que propagar.
        /// </summary>
        public string NifAPropagar { get; set; }
        public List<string> ContactosSinNif { get; set; } = new List<string>();
        public List<string> Avisos { get; set; } = new List<string>();
    }

    /// <summary>
    /// Sugerencia 1518 (Carlos 10/12/26): LA REGLA de cambiar la dirección de facturación de un cliente, lo que en Nesto viejo hace el icono de
    /// los contactos. «ClientePrincipal» y «dirección de facturación» son lo mismo: solo puede haber UNA ficha con ClientePrincipal por cliente
    /// (Empresa + Nº Cliente), así que la elegida pasa a true y todas las que lo tenían a false. Solo Administración, Dirección e Informática.
    /// La entrega por defecto vive en el ContactoDefecto de la principal (<see cref="ReglaContactoDefecto"/>): se copia a la nueva para que no
    /// cambie sin querer. Pura.
    /// </summary>
    public static class ReglaDireccionFacturacion
    {
        public const string TABLA_MODIFICACIONES = "ClienteDireccionFacturacion";

        public const string MOTIVO_SIN_PERMISO =
            "La dirección de facturación de un cliente solo la cambian Administración, Dirección e Informática. Pídaselo a Administración.";

        private static readonly string[] GRUPOS = { Constantes.GruposSeguridad.ADMINISTRACION, Constantes.GruposSeguridad.DIRECCION, Constantes.GruposSeguridad.INFORMATICA };

        /// <summary>Administración, Dirección e Informática; nunca un cliente de la tienda.</summary>
        public static bool PuedeCambiar(IPrincipal usuario) => ReglasCondicionesCliente.EsDeAlgunGrupo(usuario, GRUPOS);

        public static DecisionDireccionFacturacion Decidir(IEnumerable<FichaDireccionFacturacion> fichas, string cliente, string contacto)
        {
            List<FichaDireccionFacturacion> lista = (fichas ?? Enumerable.Empty<FichaDireccionFacturacion>()).Where(f => f != null).ToList();
            string numero = cliente?.Trim();
            string elegido = contacto?.Trim();
            if (string.IsNullOrEmpty(elegido))
            {
                return Error(400, "Indique el contacto que será la dirección de facturación.");
            }
            if (!lista.Any())
            {
                return Error(404, $"No existe el cliente {numero}.");
            }
            FichaDireccionFacturacion ficha = lista.FirstOrDefault(f => string.Equals(f.Contacto?.Trim(), elegido, StringComparison.OrdinalIgnoreCase));
            if (ficha == null)
            {
                return Error(404, $"El contacto {elegido} no es del cliente {numero}.");
            }
            if (!(ficha.Estado >= Constantes.Clientes.Estados.VISITA_PRESENCIAL))
            {
                return Error(400, $"El contacto {elegido} del cliente {numero} está anulado: no puede ser la dirección de facturación.");
            }

            List<FichaDireccionFacturacion> principales = lista.Where(f => f.ClientePrincipal)
                .OrderBy(f => f.Contacto?.Trim(), StringComparer.Ordinal).ToList();
            var decision = new DecisionDireccionFacturacion
            {
                Elegida = ficha,
                Quitar = principales.Where(p => !ReferenceEquals(p, ficha)).ToList()
            };
            decision.HayCambios = !ficha.ClientePrincipal || decision.Quitar.Any();

            // La principal que manda hoy al leer (la primera activa, como ReglaContactoDefecto; si no hay activa, la primera).
            FichaDireccionFacturacion principalHoy = principales.FirstOrDefault(p => p.Estado >= Constantes.Clientes.Estados.VISITA_PRESENCIAL)
                ?? principales.FirstOrDefault();
            string entrega = principalHoy?.ContactoDefecto?.Trim();
            decision.ContactoEntrega = string.IsNullOrEmpty(entrega) ? null : entrega;
            if (decision.HayCambios && decision.ContactoEntrega != null
                && !string.Equals(ficha.ContactoDefecto?.Trim(), decision.ContactoEntrega, StringComparison.OrdinalIgnoreCase))
            {
                decision.ContactoDefectoACopiar = decision.ContactoEntrega;
            }

            if (!decision.HayCambios)
            {
                decision.Motivo = $"El contacto {elegido} ya es la dirección de facturación del cliente {numero}: no hay nada que cambiar.";
                return decision;
            }
            if (principales.Count > 1)
            {
                decision.Avisos.Add($"El cliente tenía {principales.Count} contactos marcados como dirección de facturación " +
                    $"({string.Join(", ", principales.Select(p => p.Contacto?.Trim()))}): se deja solo el {elegido}.");
            }
            string nifNuevo = NifNormalizado(ficha.Nif);
            string nifHoy = NifNormalizado(principalHoy?.Nif);
            // Carlos 10/12/26: todos los contactos de un cliente llevan el mismo NIF. Si los que lo tienen coinciden, se copia a los que no.
            List<string> distintos = lista.Select(f => NifNormalizado(f.Nif)).Where(n => n != null).Distinct().ToList();
            List<FichaDireccionFacturacion> sinNif = lista.Where(f => NifNormalizado(f.Nif) == null).ToList();
            if (distintos.Count == 1 && sinNif.Any())
            {
                decision.NifAPropagar = lista.First(f => NifNormalizado(f.Nif) != null).Nif.Trim();
                decision.ContactosSinNif = sinNif.Select(f => f.Contacto?.Trim()).OrderBy(c => c, StringComparer.Ordinal).ToList();
                decision.Avisos.Add($"Se copiará el NIF {decision.NifAPropagar} a {(sinNif.Count == 1 ? "el contacto" : "los contactos")} " +
                    $"{string.Join(", ", decision.ContactosSinNif)}, que no lo {(sinNif.Count == 1 ? "tiene" : "tienen")}.");
            }
            else if (nifNuevo == null && distintos.Count > 1)
            {
                return Error(400, $"El contacto {elegido} no tiene NIF y los demás contactos del cliente {numero} no llevan todos el mismo " +
                    $"({string.Join(", ", distintos)}). Todos los contactos de un cliente deben tener el mismo NIF: corrija la ficha antes.");
            }
            else if (nifNuevo == null)
            {
                decision.Avisos.Add($"El contacto {elegido} no tiene NIF, ni ningún otro contacto del cliente: las facturas saldrían sin él. Revise la ficha antes de facturar.");
            }
            if (nifNuevo != null && nifHoy != null && nifHoy != nifNuevo)
            {
                // Carlos 10/12/26: todos los contactos de un cliente llevan el mismo NIF; si no, es un dato roto y no se cambia
                return Error(400, $"El NIF del contacto {elegido} ({nifNuevo}) no es el de la dirección de facturación de hoy ({nifHoy}). " +
                    "Todos los contactos de un cliente deben tener el mismo NIF: corrija la ficha antes de cambiar la dirección de facturación.");
            }
            return decision;
        }

        /// <summary>«contacto 1 (CALLE MENOR, 5, 28001 MADRID)» o «contacto 1» si no tiene dirección.</summary>
        public static string Describir(FichaDireccionFacturacion ficha)
        {
            if (ficha == null)
            {
                return null;
            }
            string lugar = string.Join(" ", new[] { ficha.CodigoPostal?.Trim(), ficha.Poblacion?.Trim() }.Where(t => !string.IsNullOrEmpty(t)));
            string direccion = string.Join(", ", new[] { ficha.Direccion?.Trim(), lugar }.Where(t => !string.IsNullOrEmpty(t)));
            return string.IsNullOrEmpty(direccion) ? $"contacto {ficha.Contacto?.Trim()}" : $"contacto {ficha.Contacto?.Trim()} ({direccion})";
        }

        /// <summary>El texto para enseñar: lo que pasará (ensayo) o lo que ha pasado.</summary>
        public static string Mensaje(string cliente, DecisionDireccionFacturacion d, bool ensayo)
        {
            if (!d.HayCambios)
            {
                return d.Motivo;
            }
            string numero = cliente?.Trim();
            string nueva = Describir(d.Elegida);
            List<FichaDireccionFacturacion> antes = d.Quitar;
            string texto;
            if (ensayo)
            {
                texto = antes.Any()
                    ? $"La dirección de facturación del cliente {numero} dejará de ser la del {string.Join(" y la del ", antes.Select(Describir))} y pasará a ser la del {nueva}."
                    : $"El cliente {numero} no tiene dirección de facturación: pasará a ser la del {nueva}.";
                texto += " Las facturas nuevas saldrán con esta dirección; las ya emitidas no cambian.";
            }
            else
            {
                texto = $"La dirección de facturación del cliente {numero} es ahora la del {nueva}.";
            }
            if (d.ContactoEntrega != null)
            {
                texto += $" La dirección de entrega por defecto no cambia (contacto {d.ContactoEntrega}).";
            }
            return texto;
        }

        /// <summary>«Empresa 1 · cliente 42143 · facturación: contacto 0» (o «sin contacto», o «contactos 0, 1»). Puro.</summary>
        public static string TextoRastro(string empresa, string cliente, IEnumerable<string> contactos)
        {
            List<string> lista = (contactos ?? Enumerable.Empty<string>()).Where(c => !string.IsNullOrWhiteSpace(c)).Select(c => c.Trim()).ToList();
            string quien = lista.Count == 0 ? "sin contacto" : (lista.Count == 1 ? "contacto " : "contactos ") + string.Join(", ", lista);
            return $"Empresa {empresa?.Trim()} · cliente {cliente?.Trim()} · facturación: {quien}";
        }

        /// <summary>
        /// Incidencia 1629 (capa 2): la postcondición de <see cref="RepositorioDireccionFacturacion.Guardar"/>. <paramref name="principales"/>
        /// son los contactos con ClientePrincipal leídos dentro de la transacción después de escribir: tiene que quedar solo el elegido. Null si
        /// es así; si no, el motivo (de usted). Pura.
        /// </summary>
        public static string MotivoPrincipalesAlGuardar(IEnumerable<string> principales, string cliente, string elegido)
        {
            List<string> lista = (principales ?? Enumerable.Empty<string>()).Where(c => c != null).Select(c => c.Trim()).Distinct().ToList();
            string contacto = elegido?.Trim();
            if (lista.Count == 1 && string.Equals(lista[0], contacto, StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }
            string quedan = lista.Count == 0 ? "ningún contacto" : (lista.Count == 1 ? "el contacto " : "los contactos ") + string.Join(", ", lista);
            return $"el cliente {cliente?.Trim()} se quedaría con {quedan} como dirección de facturación en vez de solo el {contacto}: " +
                "alguien lo ha cambiado a la vez. Recargue y vuelva a intentarlo.";
        }

        /// <summary>Incidencia 1629 (capa 2): la postcondición de copiar el NIF. Null si ninguno se ha quedado sin él; si no, el motivo. Pura.</summary>
        public static string MotivoSiguenSinNif(IEnumerable<string> contactosSinNif)
        {
            List<string> lista = (contactosSinNif ?? Enumerable.Empty<string>()).Where(c => c != null).Select(c => c.Trim()).Distinct().ToList();
            return lista.Any()
                ? $"{(lista.Count == 1 ? "el contacto" : "los contactos")} {string.Join(", ", lista)} {(lista.Count == 1 ? "sigue" : "siguen")} sin NIF. " +
                  "Recargue y vuelva a intentarlo."
                : null;
        }

        internal static string NifNormalizado(string nif)
        {
            string limpio = new string((nif ?? string.Empty).Where(char.IsLetterOrDigit).ToArray()).ToUpperInvariant();
            return limpio.Length == 0 ? null : limpio;
        }

        private static DecisionDireccionFacturacion Error(int estado, string motivo) => new DecisionDireccionFacturacion { Estado = estado, Motivo = motivo };
    }

    /// <summary>Sugerencia 1518: lectura de las fichas y escritura de ClientePrincipal (sustituible en los tests).</summary>
    public interface IRepositorioDireccionFacturacion
    {
        Task<List<FichaDireccionFacturacion>> LeerFichas(string empresa, string cliente);

        /// <summary>
        /// En UNA transacción: ClientePrincipal = 0 en <paramref name="quitar"/>, ClientePrincipal = 1 en <paramref name="poner"/> (y su
        /// ContactoDefecto si <paramref name="contactoDefecto"/> no es null) y UNA fila en Modificaciones.
        /// </summary>
        Task Guardar(string empresa, string cliente, IEnumerable<string> quitar, string poner, string contactoDefecto, string usuario,
            string rastroAnterior, string rastroNuevo);

        /// <summary>
        /// Carlos 10/12/26: copia el NIF que comparten los demás contactos a los que no lo tienen (solo si siguen sin él) y deja rastro en
        /// Modificaciones. Va antes de <see cref="Guardar"/>: completar un NIF que faltaba es correcto aunque luego el cambio no se haga.
        /// </summary>
        Task PropagarNif(string empresa, string cliente, IEnumerable<string> contactos, string nif, string usuario);
    }

    public partial class RepositorioDireccionFacturacion : IRepositorioDireccionFacturacion
    {
        // Primero se quitan y luego se pone: nunca hay dos principales a la vez dentro de la transacción. Una fila cada vez (trgClientesUpd).
        internal const string SQL_QUITAR = @"
            UPDATE dbo.Clientes SET ClientePrincipal = 0, Usuario = @p3
            WHERE Empresa = @p0 AND [Nº Cliente] = @p1 AND Contacto = @p2";

        internal const string SQL_PONER = @"
            UPDATE dbo.Clientes SET ClientePrincipal = 1, Usuario = @p3
            WHERE Empresa = @p0 AND [Nº Cliente] = @p1 AND Contacto = @p2";

        internal const string SQL_PONER_CON_ENTREGA = @"
            UPDATE dbo.Clientes SET ClientePrincipal = 1, Usuario = @p3, ContactoDefecto = @p4
            WHERE Empresa = @p0 AND [Nº Cliente] = @p1 AND Contacto = @p2";

        // Solo si sigue sin NIF: nunca pisa uno que alguien haya escrito entre la lectura y la escritura.
        internal const string SQL_PONER_NIF = @"
            UPDATE dbo.Clientes SET [CIF/NIF] = @p3, Usuario = @p4
            WHERE Empresa = @p0 AND [Nº Cliente] = @p1 AND Contacto = @p2 AND NULLIF(LTRIM(RTRIM([CIF/NIF])), '') IS NULL";

        public const string TABLA_MODIFICACIONES_NIF = "ClienteNifPropagado";

        internal const string SQL_RASTRO = @"
            INSERT INTO dbo.Modificaciones (Tabla, Anterior, Nuevo, Usuario) VALUES (@p0, @p1, @p2, @p3)";

        public async Task<List<FichaDireccionFacturacion>> LeerFichas(string empresa, string cliente)
        {
            using (var db = new NVEntities())
            {
                db.Configuration.LazyLoadingEnabled = false;
                db.Configuration.ProxyCreationEnabled = false;
                return await db.Clientes
                    .Where(c => c.Empresa == empresa && c.Nº_Cliente == cliente)
                    .Select(c => new FichaDireccionFacturacion
                    {
                        Contacto = c.Contacto,
                        Estado = c.Estado,
                        ClientePrincipal = c.ClientePrincipal,
                        ContactoDefecto = c.ContactoDefecto,
                        Nombre = c.Nombre,
                        Direccion = c.Dirección,
                        CodigoPostal = c.CodPostal,
                        Poblacion = c.Población,
                        Nif = c.CIF_NIF
                    })
                    .ToListAsync().ConfigureAwait(false);
            }
        }

        // Incidencia 1629 (capa 2): las fichas que quedan como principales, leídas dentro de la transacción después de escribir.
        internal const string SQL_PRINCIPALES = @"
            SELECT RTRIM(Contacto) FROM dbo.Clientes WHERE Empresa = @p0 AND [Nº Cliente] = @p1 AND ClientePrincipal = 1";

        /// <summary>Incidencia 1629 (capa 2): el contexto con el que se escribe. Los tests lo cambian por uno contra LocalDB.</summary>
        internal Func<NVEntities> CrearContexto { get; set; } = () => new NVEntities();

        public async Task Guardar(string empresa, string cliente, IEnumerable<string> quitar, string poner, string contactoDefecto, string usuario,
            string rastroAnterior, string rastroNuevo)
        {
            string quien = UsuarioAuditoriaHelper.ParaAuditoria(usuario);
            using (NVEntities db = CrearContexto())
            {
                // Incidencia 1629 (capa 2): por el núcleo «todo o nada» (antes, BeginTransaction). Postcondición: al acabar, la ÚNICA principal
                // del cliente es la elegida (si alguien marcó otra entre la lectura y la escritura, no se confirma: 409 como el de abajo).
                await UnidadDeTrabajo.TodoONadaAsync(db, $"Dirección de facturación del cliente {cliente?.Trim()}", async u =>
                {
                    foreach (string contacto in quitar ?? Enumerable.Empty<string>())
                    {
                        _ = await db.Database.ExecuteSqlCommandAsync(SQL_QUITAR, empresa, cliente, contacto, quien).ConfigureAwait(false);
                    }
                    int filas = contactoDefecto == null
                        ? await db.Database.ExecuteSqlCommandAsync(SQL_PONER, empresa, cliente, poner, quien).ConfigureAwait(false)
                        : await db.Database.ExecuteSqlCommandAsync(SQL_PONER_CON_ENTREGA, empresa, cliente, poner, quien, contactoDefecto).ConfigureAwait(false);
                    if (filas != 1)
                    {
                        // Se ha borrado o renumerado entre la lectura y la escritura: nada se queda a medias.
                        throw new InvalidOperationException($"El contacto {poner} del cliente {cliente} ya no existe. Recargue y vuelva a intentarlo.");
                    }
                    _ = await db.Database.ExecuteSqlCommandAsync(SQL_RASTRO, ReglaDireccionFacturacion.TABLA_MODIFICACIONES, rastroAnterior, rastroNuevo, quien)
                        .ConfigureAwait(false);
                }, postcondicion: async () => ReglaDireccionFacturacion.MotivoPrincipalesAlGuardar(
                    await db.Database.SqlQuery<string>(SQL_PRINCIPALES, empresa, cliente).ToListAsync().ConfigureAwait(false), cliente, poner))
                    .ConfigureAwait(false);
            }
        }
    }

    public partial class RepositorioDireccionFacturacion
    {
        public async Task PropagarNif(string empresa, string cliente, IEnumerable<string> contactos, string nif, string usuario)
        {
            List<string> lista = (contactos ?? Enumerable.Empty<string>()).Where(c => c != null).ToList();
            if (!lista.Any() || string.IsNullOrWhiteSpace(nif))
            {
                return;
            }
            string quien = UsuarioAuditoriaHelper.ParaAuditoria(usuario);
            using (NVEntities db = CrearContexto())
            {
                // Incidencia 1629 (capa 2): por el núcleo «todo o nada» (antes, BeginTransaction). Postcondición: ninguno de esos contactos
                // (de los que sigan existiendo) se queda sin NIF; si se queda, no se confirma nada (ni el rastro).
                await UnidadDeTrabajo.TodoONadaAsync(db, $"Copiar el NIF a los contactos del cliente {cliente?.Trim()}", async u =>
                {
                    foreach (string contacto in lista)
                    {
                        _ = await db.Database.ExecuteSqlCommandAsync(SQL_PONER_NIF, empresa, cliente, contacto, nif.Trim(), quien).ConfigureAwait(false);
                    }
                    _ = await db.Database.ExecuteSqlCommandAsync(SQL_RASTRO, TABLA_MODIFICACIONES_NIF,
                        $"Empresa {empresa} · cliente {cliente} · sin NIF: contactos {string.Join(", ", lista)}",
                        $"Empresa {empresa} · cliente {cliente} · NIF copiado de los demás contactos", quien).ConfigureAwait(false);
                }, postcondicion: async () =>
                {
                    var sinNif = new List<string>();
                    foreach (string contacto in lista)
                    {
                        sinNif.AddRange(await db.Database.SqlQuery<string>(SQL_SIGUE_SIN_NIF, empresa, cliente, contacto).ToListAsync().ConfigureAwait(false));
                    }
                    return ReglaDireccionFacturacion.MotivoSiguenSinNif(sinNif);
                }).ConfigureAwait(false);
            }
        }

        internal const string SQL_SIGUE_SIN_NIF = @"
            SELECT RTRIM(Contacto) FROM dbo.Clientes
            WHERE Empresa = @p0 AND [Nº Cliente] = @p1 AND Contacto = @p2 AND NULLIF(LTRIM(RTRIM([CIF/NIF])), '') IS NULL";
    }

    /// <summary>
    /// Sugerencia 1518: cambiar la dirección de facturación (ClientePrincipal) de un cliente, con ensayo. Escribe en una transacción con rastro
    /// en Modificaciones y después publica cada contacto a Odoo como cualquier cambio de ficha (si falla, queda cambiado y lo dice en Avisos).
    /// </summary>
    public class ServicioDireccionFacturacion
    {
        private readonly IRepositorioDireccionFacturacion repositorio;

        public ServicioDireccionFacturacion(IRepositorioDireccionFacturacion repositorio)
        {
            this.repositorio = repositorio ?? throw new ArgumentNullException(nameof(repositorio));
        }

        public static PermisoDireccionFacturacionDTO Permiso(IPrincipal usuario)
        {
            bool puede = ReglaDireccionFacturacion.PuedeCambiar(usuario);
            return new PermisoDireccionFacturacionDTO { PuedeCambiar = puede, Motivo = puede ? null : ReglaDireccionFacturacion.MOTIVO_SIN_PERMISO };
        }

        public async Task<ResultadoCondicionesCliente<ResultadoDireccionFacturacionDTO>> Cambiar(string empresa, string cliente,
            PeticionDireccionFacturacionDTO peticion, bool ensayo, IPrincipal usuario, Func<string, string, Task> publicar)
        {
            if (!ReglaDireccionFacturacion.PuedeCambiar(usuario))
            {
                return ResultadoCondicionesCliente<ResultadoDireccionFacturacionDTO>.Error(403, ReglaDireccionFacturacion.MOTIVO_SIN_PERMISO);
            }
            string emp = string.IsNullOrWhiteSpace(empresa) ? Constantes.Empresas.EMPRESA_POR_DEFECTO : empresa.Trim();
            string cli = cliente?.Trim();
            if (string.IsNullOrEmpty(cli))
            {
                return ResultadoCondicionesCliente<ResultadoDireccionFacturacionDTO>.Error(400, "Falta el cliente.");
            }
            List<FichaDireccionFacturacion> fichas = await repositorio.LeerFichas(emp, cli).ConfigureAwait(false) ?? new List<FichaDireccionFacturacion>();
            DecisionDireccionFacturacion d = ReglaDireccionFacturacion.Decidir(fichas, cli, peticion?.Contacto);
            if (d.Estado != 200)
            {
                return ResultadoCondicionesCliente<ResultadoDireccionFacturacionDTO>.Error(d.Estado, d.Motivo);
            }

            var respuesta = new ResultadoDireccionFacturacionDTO
            {
                Empresa = emp,
                Cliente = cli,
                Contacto = d.Elegida.Contacto?.Trim(),
                DireccionNueva = ReglaDireccionFacturacion.Describir(d.Elegida),
                ContactosAnteriores = d.Quitar.Select(f => f.Contacto?.Trim()).ToList(),
                DireccionesAnteriores = d.Quitar.Select(ReglaDireccionFacturacion.Describir).ToList(),
                ContactoEntregaPorDefecto = d.ContactoEntrega,
                Ensayo = ensayo,
                HayCambios = d.HayCambios,
                Mensaje = ReglaDireccionFacturacion.Mensaje(cli, d, ensayo),
                Avisos = d.Avisos
            };
            if (ensayo || !d.HayCambios)
            {
                return ResultadoCondicionesCliente<ResultadoDireccionFacturacionDTO>.Ok(respuesta);
            }

            string quien = UsuarioAuditoriaHelper.Resolver(usuario, UsuarioAuditoriaHelper.DESCONOCIDO);
            try
            {
                if (d.NifAPropagar != null)
                {
                    await repositorio.PropagarNif(emp, cli, d.ContactosSinNif, d.NifAPropagar, quien).ConfigureAwait(false);
                }
                await repositorio.Guardar(emp, cli, respuesta.ContactosAnteriores, respuesta.Contacto, d.ContactoDefectoACopiar, quien,
                    ReglaDireccionFacturacion.TextoRastro(emp, cli, respuesta.ContactosAnteriores),
                    ReglaDireccionFacturacion.TextoRastro(emp, cli, new[] { respuesta.Contacto })).ConfigureAwait(false);
            }
            catch (InvalidOperationException ex)
            {
                return ResultadoCondicionesCliente<ResultadoDireccionFacturacionDTO>.Error(409, ex.Message, "CLIENTE_CAMBIADO");
            }
            respuesta.Cambiado = true;
            if (publicar != null)
            {
                try
                {
                    await publicar(emp, cli).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    ElmahHelper.Log(new Exception($"[Dirección de facturación] {emp}/{cli} pasada al contacto {respuesta.Contacto}, pero no se ha podido publicar a Odoo: {ex.Message}", ex));
                    respuesta.Avisos.Add("La dirección de facturación está cambiada, pero no se ha podido mandar a Odoo: se mandará con el siguiente cambio de la ficha.");
                }
            }
            return ResultadoCondicionesCliente<ResultadoDireccionFacturacionDTO>.Ok(respuesta);
        }
    }
}
