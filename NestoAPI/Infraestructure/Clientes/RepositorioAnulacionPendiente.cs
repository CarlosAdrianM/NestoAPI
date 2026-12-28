using NestoAPI.Infraestructure.ExtractosCliente;
using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Data.Entity;
using System.Data.SqlClient;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.Clientes
{
    /// <summary>Lo que hace falta saber de una ficha para decidir.</summary>
    public class FichaAnulacionPendiente
    {
        public short? Estado { get; set; }
        public string Nombre { get; set; }
    }

    /// <summary>Lo que lee y escribe la anulación pendiente. Sustituible en los tests.</summary>
    public interface IRepositorioAnulacionPendiente
    {
        bool ExisteTabla();
        string LeerInterruptor();
        /// <summary>El valor de <see cref="ReglaAnulacionPendiente.PARAMETRO_DIAS_AVISO"/>, o null.</summary>
        string LeerDiasAviso();
        /// <summary>Los Id de las peticiones de las que se ha avisado desde ese día (Modificaciones).</summary>
        Task<HashSet<int>> AvisadasDesde(DateTime desde);
        Task MarcarAvisadas(IEnumerable<AnulacionPendienteFila> filas);
        /// <summary>Null si la ficha no existe.</summary>
        Task<FichaAnulacionPendiente> LeerFicha(string empresa, string cliente, string contacto);
        /// <summary>Lo que dice <see cref="GuardiaAnulacionCliente"/>.</summary>
        Task<List<string>> MotivosParaNoAnular(string empresa, string cliente);
        Task<AnulacionPendienteFila> Leer(int id);
        /// <summary>La petición viva de la ficha, o null.</summary>
        Task<AnulacionPendienteFila> LeerPendiente(string empresa, string cliente, string contacto);
        /// <summary>Las vivas, de la más antigua a la más nueva (las que mira el job).</summary>
        Task<List<AnulacionPendienteFila>> LeerPendientes();
        /// <summary>Crea la petición si no hay una viva de la misma ficha. False si ya la había.</summary>
        Task<bool> Crear(AnulacionPendienteFila fila);
        /// <summary>Cierra una petición viva. False si ya no lo estaba.</summary>
        Task<bool> Cerrar(int id, string estado, string usuario, string detalle);
        Task<List<AnulacionPendienteDTO>> Listar(string empresa, string cliente, string contacto);
        /// <summary>
        /// Anula la ficha y cierra la petición, todo o nada, por <see cref="CambioClienteComercial"/>. False si la petición ya no estaba viva
        /// (cancelada entre medias): no se toca nada. <paramref name="alConfirmar"/> solo corre si todo ha quedado guardado.
        /// </summary>
        Task<bool> Anular(AnulacionPendienteFila fila, Func<Task> alConfirmar);
    }

    /// <summary>
    /// dbo.ClientesAnulacionPendiente por SQL (fuera del EDMX, Scripts/ClientesAnulacionPendiente.sql). Un contexto por operación: en el job,
    /// el fallo de una ficha no ensucia la siguiente.
    /// </summary>
    public class RepositorioAnulacionPendienteSql : IRepositorioAnulacionPendiente
    {
        internal Func<NVEntities> CrearContexto { get; set; } = () =>
        {
            var db = new NVEntities();
            db.Configuration.LazyLoadingEnabled = false;
            return db;
        };

        internal const string COLUMNAS = @"Id, RTRIM(Empresa) AS Empresa, RTRIM(Cliente) AS Cliente, RTRIM(Contacto) AS Contacto, Motivo, Comentario,
    Usuario, FechaPeticion, Estado, FechaResolucion, UsuarioResolucion, Detalle";

        // Un solo INSERT (atómico): dos peticiones a la vez de la misma ficha dejan una sola fila viva.
        internal const string SQL_CREAR = @"
INSERT INTO dbo.ClientesAnulacionPendiente (Empresa, Cliente, Contacto, Motivo, Comentario, Usuario, FechaPeticion, Estado)
SELECT @empresa, @cliente, @contacto, @motivo, @comentario, @usuario, GETDATE(), 'Pendiente'
WHERE NOT EXISTS (SELECT 1 FROM dbo.ClientesAnulacionPendiente WITH (UPDLOCK, HOLDLOCK)
    WHERE Empresa = @empresa AND Cliente = @cliente AND Contacto = @contacto AND Estado = 'Pendiente')";

        internal const string SQL_CERRAR = @"
UPDATE dbo.ClientesAnulacionPendiente SET Estado = @estado, FechaResolucion = GETDATE(), UsuarioResolucion = @usuario, Detalle = @detalle
WHERE Id = @id AND Estado = 'Pendiente'";

        internal const string SQL_CERRAR_FICHA = @"
UPDATE dbo.ClientesAnulacionPendiente SET Estado = 'Anulado', FechaResolucion = GETDATE(), UsuarioResolucion = @usuario, Detalle = @detalle
WHERE Empresa = @empresa AND Cliente = @cliente AND Contacto = @contacto AND Estado = 'Pendiente'";

        // Lo mismo que mira GuardiaAnulacionCliente (deuda en EmpresasDeLaDeuda.QueCuentan, líneas entre PENDIENTE y EN_CURSO), resumido y en
        // una sola consulta. Es para enseñarlo: la que decide es la guardia.
        internal static readonly string SQL_LISTAR = @"
SELECT p.Id, RTRIM(p.Empresa) AS Empresa, RTRIM(p.Cliente) AS Cliente, RTRIM(p.Contacto) AS Contacto, RTRIM(c.Nombre) AS Nombre,
    RTRIM(c.Vendedor) AS Vendedor, RTRIM(g.Vendedor) AS VendedorPeluqueria, c.Estado AS EstadoCliente, p.Motivo, p.Comentario, p.Usuario, p.FechaPeticion,
    CAST(ISNULL(d.Deuda, 0) AS decimal(18, 2)) AS Deuda, ISNULL(d.Apuntes, 0) AS ApuntesPendientes, ISNULL(l.Pedidos, 0) AS PedidosSinServir
FROM dbo.ClientesAnulacionPendiente p
LEFT JOIN dbo.Clientes c ON c.Empresa = p.Empresa AND c.[Nº Cliente] = p.Cliente AND c.Contacto = p.Contacto
OUTER APPLY (SELECT TOP 1 x.Vendedor FROM dbo.VendedoresClienteGrupoProducto x
    WHERE x.Empresa = p.Empresa AND x.Cliente = p.Cliente AND x.Contacto = p.Contacto AND x.GrupoProducto = @peluqueria) g
OUTER APPLY (SELECT SUM(e.ImportePdte) AS Deuda, COUNT(*) AS Apuntes FROM dbo.ExtractoCliente e
    WHERE e.[Número] = p.Cliente AND e.ImportePdte <> 0
        AND ((p.Empresa IN (" + EmpresasDeLaDeuda.SQL_LISTA + ") AND e.Empresa IN (" + EmpresasDeLaDeuda.SQL_LISTA + @")) OR e.Empresa = p.Empresa)) d
OUTER APPLY (SELECT COUNT(DISTINCT v.[Número]) AS Pedidos FROM dbo.LinPedidoVta v
    WHERE v.Empresa = p.Empresa AND v.[Nº Cliente] = p.Cliente AND v.Estado BETWEEN @pendiente AND @enCurso) l
WHERE p.Estado = 'Pendiente'
    AND (@empresa IS NULL OR p.Empresa = @empresa) AND (@cliente IS NULL OR p.Cliente = @cliente) AND (@contacto IS NULL OR p.Contacto = @contacto)
ORDER BY p.FechaPeticion, p.Id";

        public bool ExisteTabla()
        {
            using (NVEntities db = CrearContexto())
            {
                return ColumnasOpcionales.ExisteTabla(db, ReglaAnulacionPendiente.TABLA);
            }
        }

        public string LeerInterruptor() => LeerParametro(ReglaAnulacionPendiente.PARAMETRO);

        public string LeerDiasAviso() => LeerParametro(ReglaAnulacionPendiente.PARAMETRO_DIAS_AVISO);

        private static string LeerParametro(string clave)
            => new LectorParametrosUsuario().LeerParametroSinDefecto(Constantes.Empresas.EMPRESA_POR_DEFECTO,
                Constantes.ParametrosUsuario.USUARIO_POR_DEFECTO, clave);

        public async Task<HashSet<int>> AvisadasDesde(DateTime desde)
        {
            using (NVEntities db = CrearContexto())
            {
                List<string> ids = await db.Database.SqlQuery<string>(
                    "SELECT Anterior FROM dbo.Modificaciones WITH (NOLOCK) WHERE Fecha >= @desde AND Tabla = @tabla",
                    new SqlParameter("@desde", desde), new SqlParameter("@tabla", ReglaAnulacionPendiente.TABLA_RASTRO_ESPERA)).ToListAsync().ConfigureAwait(false);
                return new HashSet<int>(ids.Select(i => int.TryParse(i, NumberStyles.None, CultureInfo.InvariantCulture, out int id) ? id : 0).Where(i => i > 0));
            }
        }

        public async Task MarcarAvisadas(IEnumerable<AnulacionPendienteFila> filas)
        {
            using (NVEntities db = CrearContexto())
            {
                foreach (AnulacionPendienteFila fila in filas)
                {
                    _ = await db.Database.ExecuteSqlCommandAsync("INSERT INTO dbo.Modificaciones (Tabla, Anterior, Nuevo) VALUES (@tabla, @id, @texto)",
                        new SqlParameter("@tabla", ReglaAnulacionPendiente.TABLA_RASTRO_ESPERA),
                        new SqlParameter("@id", fila.Id.ToString(CultureInfo.InvariantCulture)),
                        new SqlParameter("@texto", $"{fila.Empresa}/{fila.Cliente}/{fila.Contacto}: se ha recordado a {fila.Usuario} que sigue esperando")).ConfigureAwait(false);
                }
            }
        }

        public async Task<FichaAnulacionPendiente> LeerFicha(string empresa, string cliente, string contacto)
        {
            using (NVEntities db = CrearContexto())
            {
                return await db.Clientes.Where(c => c.Empresa == empresa && c.Nº_Cliente == cliente && c.Contacto == contacto)
                    .Select(c => new FichaAnulacionPendiente { Estado = c.Estado, Nombre = c.Nombre })
                    .FirstOrDefaultAsync().ConfigureAwait(false);
            }
        }

        public async Task<List<string>> MotivosParaNoAnular(string empresa, string cliente)
        {
            using (NVEntities db = CrearContexto())
            {
                return await GuardiaAnulacionCliente.MotivosParaNoAnular(db, empresa, cliente).ConfigureAwait(false);
            }
        }

        public async Task<AnulacionPendienteFila> Leer(int id)
        {
            using (NVEntities db = CrearContexto())
            {
                return await db.Database.SqlQuery<AnulacionPendienteFila>(
                    "SELECT " + COLUMNAS + " FROM dbo.ClientesAnulacionPendiente WHERE Id = @id", new SqlParameter("@id", id))
                    .FirstOrDefaultAsync().ConfigureAwait(false);
            }
        }

        public async Task<AnulacionPendienteFila> LeerPendiente(string empresa, string cliente, string contacto)
        {
            using (NVEntities db = CrearContexto())
            {
                return await db.Database.SqlQuery<AnulacionPendienteFila>(
                    "SELECT TOP 1 " + COLUMNAS + " FROM dbo.ClientesAnulacionPendiente " +
                    "WHERE Empresa = @empresa AND Cliente = @cliente AND Contacto = @contacto AND Estado = 'Pendiente' ORDER BY Id",
                    Ficha(empresa, cliente, contacto)).FirstOrDefaultAsync().ConfigureAwait(false);
            }
        }

        public async Task<List<AnulacionPendienteFila>> LeerPendientes()
        {
            using (NVEntities db = CrearContexto())
            {
                return await db.Database.SqlQuery<AnulacionPendienteFila>(
                    "SELECT " + COLUMNAS + " FROM dbo.ClientesAnulacionPendiente WHERE Estado = 'Pendiente' ORDER BY FechaPeticion, Id")
                    .ToListAsync().ConfigureAwait(false);
            }
        }

        public async Task<bool> Crear(AnulacionPendienteFila fila)
        {
            using (NVEntities db = CrearContexto())
            {
                object[] parametros = Ficha(fila.Empresa, fila.Cliente, fila.Contacto).Concat(new object[]
                {
                    Texto("@motivo", fila.Motivo, 30), Texto("@comentario", fila.Comentario, 200), Texto("@usuario", fila.Usuario, 50)
                }).ToArray();
                return await db.Database.ExecuteSqlCommandAsync(SQL_CREAR, parametros).ConfigureAwait(false) > 0;
            }
        }

        public async Task<bool> Cerrar(int id, string estado, string usuario, string detalle)
        {
            using (NVEntities db = CrearContexto())
            {
                return await CerrarEn(db, id, estado, usuario, detalle).ConfigureAwait(false);
            }
        }

        private static async Task<bool> CerrarEn(NVEntities db, int id, string estado, string usuario, string detalle)
            => await db.Database.ExecuteSqlCommandAsync(SQL_CERRAR, new SqlParameter("@id", id), Texto("@estado", estado, 10),
                Texto("@usuario", usuario, 50), Texto("@detalle", detalle, 500)).ConfigureAwait(false) > 0;

        public async Task<List<AnulacionPendienteDTO>> Listar(string empresa, string cliente, string contacto)
        {
            using (NVEntities db = CrearContexto())
            {
                return await db.Database.SqlQuery<AnulacionPendienteDTO>(SQL_LISTAR,
                    Ficha(empresa, cliente, contacto).Concat(new object[]
                    {
                        Clave("@peluqueria", Constantes.Productos.GRUPO_PELUQUERIA, 3),
                        new SqlParameter("@pendiente", (int)Constantes.EstadosLineaVenta.PENDIENTE),
                        new SqlParameter("@enCurso", (int)Constantes.EstadosLineaVenta.EN_CURSO)
                    }).ToArray()).ToListAsync().ConfigureAwait(false);
            }
        }

        public async Task<bool> Anular(AnulacionPendienteFila fila, Func<Task> alConfirmar)
        {
            using (NVEntities db = CrearContexto())
            {
                bool anulada = false;
                await UnidadDeTrabajo.TodoONadaAsync(db, $"Anular el cliente {fila.Cliente} al quedarse sin deuda", async unidad =>
                {
                    // Primero la petición: si la han cancelado entre medias, no casa ninguna fila y no se anula.
                    if (!await CerrarEn(db, fila.Id, ReglaAnulacionPendiente.ANULADO, ReglaAnulacionPendiente.USUARIO_SISTEMA,
                        "Anulada sola: ya no tenía deuda ni productos sin servir.").ConfigureAwait(false))
                    {
                        return;
                    }
                    Cliente ficha = await db.Clientes.SingleAsync(c => c.Empresa == fila.Empresa && c.Nº_Cliente == fila.Cliente && c.Contacto == fila.Contacto)
                        .ConfigureAwait(false);
                    await GuardiaAnulacionCliente.ExigirAnulable(db, ficha.Empresa, ficha.Nº_Cliente).ConfigureAwait(false);
                    string antes = ReglaAnulacionPendiente.RastroAntes(fila, ficha.Estado, ficha.Vendedor);
                    string usuario = UsuarioAuditoriaHelper.ParaAuditoria(fila.Usuario);
                    await CambioClienteComercial.AplicarYGuardarAsync(db, ficha, new ClienteDTO
                    {
                        empresa = ficha.Empresa,
                        cliente = ficha.Nº_Cliente,
                        contacto = ficha.Contacto,
                        estado = Constantes.Clientes.Estados.NULO,
                        motivoCambioEstado = fila.Motivo,
                        comentarioCambioEstado = fila.Comentario,
                        usuario = usuario
                    }, usuario).ConfigureAwait(false);
                    _ = await db.Database.ExecuteSqlCommandAsync("INSERT INTO dbo.Modificaciones (Tabla, Anterior, Nuevo, Usuario) VALUES (@tabla, @antes, @despues, @usuario)",
                        new SqlParameter("@tabla", ReglaAnulacionPendiente.TABLA_RASTRO), new SqlParameter("@antes", antes),
                        new SqlParameter("@despues", ReglaAnulacionPendiente.RastroDespues(fila, ficha.Vendedor)), new SqlParameter("@usuario", usuario)).ConfigureAwait(false);
                    anulada = true;
                    if (alConfirmar != null)
                    {
                        unidad.AlConfirmar(alConfirmar);
                    }
                }, async () =>
                {
                    if (!anulada)
                    {
                        return null;
                    }
                    short? estado = await db.Database.SqlQuery<short?>("SELECT Estado FROM dbo.Clientes WHERE Empresa = @empresa AND [Nº Cliente] = @cliente AND Contacto = @contacto",
                        Ficha(fila.Empresa, fila.Cliente, fila.Contacto)).FirstOrDefaultAsync().ConfigureAwait(false);
                    return ReglaAnulacionPendiente.EstaAnulada(estado) ? null
                        : string.Format(CultureInfo.InvariantCulture, "la ficha ha quedado en el estado {0}.", estado);
                }).ConfigureAwait(false);
                return anulada;
            }
        }

        /// <summary>
        /// Al anular a mano, se cierra su petición: si la ficha se recupera ese mismo día, esta noche no se vuelve a anular. Nunca lanza (la
        /// ficha ya está guardada); si falla, la cierra el job. Sin la tabla, nada.
        /// </summary>
        internal static void CerrarPorAnulacionAMano(NVEntities db, Cliente ficha, string usuario)
        {
            if (ficha == null || !ReglaAnulacionPendiente.EstaAnulada(ficha.Estado) || !ColumnasOpcionales.ExisteTabla(db, ReglaAnulacionPendiente.TABLA))
            {
                return;
            }
            try
            {
                _ = db.Database.ExecuteSqlCommand(SQL_CERRAR_FICHA, Ficha(ficha.Empresa, ficha.Nº_Cliente, ficha.Contacto)
                    .Concat(new object[] { Texto("@usuario", usuario, 50), Texto("@detalle", ReglaAnulacionPendiente.DETALLE_A_MANO, 500) }).ToArray());
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"[Anulación pendiente] No se ha podido cerrar la petición del cliente {ficha.Nº_Cliente?.Trim()}, ya anulado a mano: {ex.Message}", ex));
            }
        }

        private static object[] Ficha(string empresa, string cliente, string contacto)
            => new object[] { Clave("@empresa", empresa, 3), Clave("@cliente", cliente, 10), Clave("@contacto", contacto, 3) };

        /// <summary>varchar, como las claves: con nvarchar SQL Server convertiría la columna y no usaría el índice.</summary>
        private static SqlParameter Clave(string nombre, string valor, int largo)
        {
            SqlParameter parametro = Texto(nombre, valor, largo);
            parametro.SqlDbType = System.Data.SqlDbType.VarChar;
            return parametro;
        }

        private static SqlParameter Texto(string nombre, string valor, int largo)
        {
            string limpio = valor?.Trim();
            if (string.IsNullOrEmpty(limpio))
            {
                return new SqlParameter(nombre, System.Data.SqlDbType.NVarChar, largo) { Value = DBNull.Value };
            }
            return new SqlParameter(nombre, System.Data.SqlDbType.NVarChar, largo) { Value = limpio.Length > largo ? limpio.Substring(0, largo) : limpio };
        }
    }
}
