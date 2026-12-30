using NestoAPI.Infraestructure.Contabilidad;
using NestoAPI.Infraestructure.Exceptions;
using NestoAPI.Infraestructure.PedidosVenta;
using NestoAPI.Models;
using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.Data;
using System.Data.SqlClient;
using System.Linq;
using System.Net;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.Aparatos
{
    /// <summary>NestoAPI#913 (30/12/26): SOLO LECTURA (NOLOCK) de lo que hace falta para el alta y no está en <see cref="LectorAparatosSql"/>. SIN MEDIR.</summary>
    public class LectorAltaInmovilizadoSql : ILectorAltaInmovilizado
    {
        private readonly NVEntities db;

        public LectorAltaInmovilizadoSql(NVEntities db)
        {
            this.db = db ?? throw new ArgumentNullException(nameof(db));
        }

        internal const string SQL_GRUPOS = @"
SELECT RTRIM(g.[Número]) AS Numero, RTRIM(g.[Descripción]) AS Descripcion, CAST(g.[NºCuotas] AS int) AS Meses, RTRIM(g.CtaInmovilizado) AS CuentaInmovilizado,
       CAST(0 AS bit) AS Propuesto, CAST(CASE WHEN g.CoeficienteLineal IS NULL THEN 0 ELSE 1 END AS bit) AS TieneCoeficiente
FROM dbo.GruposInmovilizado g WITH (NOLOCK) WHERE g.Empresa = @empresa";

        internal const string SQL_CENTROS_COSTE = @"
SELECT RTRIM(c.[Número]) AS Codigo, RTRIM(c.[Descripción]) AS Descripcion, RTRIM(c.Departamento) AS Departamento
FROM dbo.CentrosCoste c WITH (NOLOCK) WHERE c.Empresa = @empresa AND c.Estado >= 0 ORDER BY c.[Número]";

        internal const string SQL_DELEGACIONES = @"
SELECT RTRIM(d.[Número]) AS Codigo, RTRIM(d.[Descripción]) AS Descripcion
FROM dbo.Delegaciones d WITH (NOLOCK) WHERE d.Empresa = @empresa ORDER BY d.[Número]";

        internal const string SQL_DEPARTAMENTOS = @"
SELECT RTRIM(d.[Número]) AS Codigo, RTRIM(d.[Descripción]) AS Descripcion, RTRIM(d.[Delegación]) AS Delegacion
FROM dbo.Departamentos d WITH (NOLOCK) WHERE d.Empresa = @empresa ORDER BY d.[Delegación], d.[Número]";

        internal const string SQL_ALMACENES = @"
SELECT RTRIM(a.[Número]) AS Almacen, CAST(ISNULL(a.ControlUbicaciones, 0) AS bit) AS ConUbicaciones
FROM dbo.Almacenes a WITH (NOLOCK) WHERE a.Empresa = @empresa";

        internal const string SQL_STOCK = @"
SELECT RTRIM(e.Empresa) AS Empresa, RTRIM(e.[Almacén]) AS Almacen, CAST(SUM(e.Cantidad) AS int) AS Cantidad
FROM dbo.ExtractoProducto e WITH (NOLOCK)
WHERE e.Empresa IN ('1', '3') AND e.[Número] = @producto
GROUP BY e.Empresa, e.[Almacén]
HAVING SUM(e.Cantidad) <> 0";

        /// <summary>El mismo criterio que el procedimiento: empresa 1 y estados 0 a 2.</summary>
        internal const string SQL_HUECOS = @"
SELECT RTRIM(u.[Almacén]) AS Almacen, RTRIM(u.Pasillo) AS Pasillo, RTRIM(u.Fila) AS Fila, RTRIM(u.Columna) AS Columna, CAST(SUM(u.Cantidad) AS int) AS Cantidad
FROM dbo.Ubicaciones u WITH (NOLOCK)
WHERE u.Empresa = @empresa AND u.[Número] = @producto AND u.Estado BETWEEN 0 AND 2 AND u.Pasillo IS NOT NULL AND u.Fila IS NOT NULL AND u.Columna IS NOT NULL
GROUP BY u.[Almacén], u.Pasillo, u.Fila, u.Columna
HAVING SUM(u.Cantidad) > 0";

        internal const string SQL_PRECIO_MEDIO = "SELECT CAST(p.PrecioMedio AS decimal(19, 4)) FROM dbo.Productos p WITH (NOLOCK) WHERE p.Empresa = @empresa AND p.[Número] = @producto";

        /// <summary>Qué admite el procedimiento: @Grupo y @UsuarioApi (Scripts/Issue913c) y la imputación del asiento (Issue913d).</summary>
        internal const string SQL_PARAMETROS_PROCEDIMIENTO = "SELECT CAST(p.name AS varchar(128)) FROM sys.parameters p WHERE p.object_id = OBJECT_ID('dbo.prdPasarProductoAInmovilizado')";
        internal static readonly string[] PARAMETROS_913C = { "@Grupo", "@UsuarioApi" };
        internal static readonly string[] PARAMETROS_913D = { "@DelegacionAsiento", "@CentroCosteAsiento", "@Departamento" };

        private Task<List<T>> Consulta<T>(string sql, string producto = null)
        {
            var parametros = new List<object>();
            if (sql.Contains("@empresa"))
            {
                parametros.Add(new SqlParameter("@empresa", SqlDbType.Char, 3) { Value = Constantes.Empresas.EMPRESA_POR_DEFECTO });
            }
            if (sql.Contains("@producto"))
            {
                parametros.Add(new SqlParameter("@producto", SqlDbType.Char, 15) { Value = producto });
            }
            return db.Database.SqlQuery<T>(sql, parametros.ToArray()).ToListAsync();
        }

        public async Task<DatosAltaInmovilizado> Leer(string producto)
        {
            var parametros = new HashSet<string>(await Consulta<string>(SQL_PARAMETROS_PROCEDIMIENTO).ConfigureAwait(false), StringComparer.OrdinalIgnoreCase);
            var datos = new DatosAltaInmovilizado
            {
                Grupos = await Consulta<GrupoInmovilizadoDTO>(SQL_GRUPOS).ConfigureAwait(false),
                CentrosCoste = await Consulta<CentroCosteAltaInmovilizadoDTO>(SQL_CENTROS_COSTE).ConfigureAwait(false),
                Delegaciones = await Consulta<CodigoAltaInmovilizadoDTO>(SQL_DELEGACIONES).ConfigureAwait(false),
                Departamentos = await Consulta<DepartamentoAltaInmovilizadoDTO>(SQL_DEPARTAMENTOS).ConfigureAwait(false),
                ProcedimientoPreparado = PARAMETROS_913C.All(parametros.Contains),
                ProcedimientoConImputacion = PARAMETROS_913D.All(parametros.Contains)
            };
            if (!string.IsNullOrWhiteSpace(producto))
            {
                datos.Almacenes = await Consulta<AlmacenAltaFila>(SQL_ALMACENES).ConfigureAwait(false);
                datos.Stock = await Consulta<StockAltaFila>(SQL_STOCK, producto.Trim()).ConfigureAwait(false);
                datos.Huecos = await Consulta<HuecoAltaDTO>(SQL_HUECOS, producto.Trim()).ConfigureAwait(false);
                datos.PrecioMedio = (await Consulta<decimal?>(SQL_PRECIO_MEDIO, producto.Trim()).ConfigureAwait(false)).FirstOrDefault();
            }
            return datos;
        }
    }

    /// <summary>
    /// NestoAPI#913 (30/12/26): el ÚNICO sitio de la API que llama a prdPasarProductoAInmovilizado (el mismo de Nesto viejo: baja de stock,
    /// ficha, amortización inicial y asiento). Devuelve el número creado; con un error de SQL, su motivo sin el ruido de transacciones.
    /// </summary>
    internal static class ProcedimientoAltaInmovilizado
    {
        /// <summary>El procedimiento monta la fecha como texto «dd/mm/aaaa»: sin DATEFORMAT dmy, con la cuenta de la API podría leerse al revés.</summary>
        internal const string SQL = @"SET DATEFORMAT dmy;
EXEC @Resultado = dbo.prdPasarProductoAInmovilizado @Empresa, @Producto, @Almacen, @Delegacion, @CentroCoste, @Pasillo, @Fila, @Columna, @Grupo = @Grupo, @UsuarioApi = @Usuario";

        /// <summary>Con Scripts/Issue913d: la delegación del asiento y del extracto es la del inmovilizado, no la de quien lo pide.</summary>
        internal const string SQL_IMPUTACION = ", @DelegacionAsiento = @Delegacion, @CentroCosteAsiento = @CentroCoste, @Departamento = @Departamento";

        internal static async Task<int> Ejecutar(NVEntities db, ResultadoAltaInmovilizadoDTO plan, string usuario)
        {
            var resultado = new SqlParameter("@Resultado", SqlDbType.Int) { Direction = ParameterDirection.Output };
            SqlParameter Tres(string nombre, string valor) => new SqlParameter(nombre, SqlDbType.Char, 3) { Value = (object)valor ?? DBNull.Value };
            try
            {
                var parametros = new List<object>
                {
                    resultado,
                    Tres("@Empresa", Constantes.Empresas.EMPRESA_POR_DEFECTO),
                    new SqlParameter("@Producto", SqlDbType.Char, 15) { Value = plan.Producto },
                    Tres("@Almacen", plan.Almacen), Tres("@Delegacion", plan.Delegacion), Tres("@CentroCoste", plan.CentroCoste),
                    Tres("@Pasillo", plan.HuecoElegido?.Pasillo), Tres("@Fila", plan.HuecoElegido?.Fila), Tres("@Columna", plan.HuecoElegido?.Columna),
                    Tres("@Grupo", plan.Grupo),
                    new SqlParameter("@Usuario", SqlDbType.VarChar, 30) { Value = usuario }
                };
                if (plan.ImputaElAsiento)
                {
                    parametros.Add(Tres("@Departamento", plan.Departamento));
                }
                _ = await db.Database.ExecuteSqlCommandAsync(plan.ImputaElAsiento ? SQL + SQL_IMPUTACION : SQL, parametros.ToArray()).ConfigureAwait(false);
            }
            catch (SqlException ex)
            {
                string motivo = ContabilidadService.ComponerMensajeSinRuidoDeTransacciones(ex.Errors.Cast<SqlError>().Select(e => new KeyValuePair<int, string>(e.Number, e.Message)));
                throw new NestoBusinessException($"No se ha podido crear el inmovilizado y no se ha guardado nada. {motivo}",
                    new ErrorContext { ErrorCode = CodigosAltaInmovilizado.FALLO }, ex) { StatusCode = HttpStatusCode.Conflict, RegistrarEnLog = true };
            }
            int numero = resultado.Value is int n ? n : -1;
            if (numero <= 0)
            {
                throw new NestoBusinessException("No se ha podido crear el inmovilizado y no se ha guardado nada.",
                    new ErrorContext { ErrorCode = CodigosAltaInmovilizado.FALLO }) { StatusCode = HttpStatusCode.Conflict, RegistrarEnLog = true };
            }
            return numero;
        }
    }

    public class EscritorAltaInmovilizadoSql : IEscritorAltaInmovilizado
    {
        public const string TABLA_RASTRO = "InmovilizadoAlta";
        internal const string DIARIO = "_AltaInmov";

        private readonly NVEntities db;

        public EscritorAltaInmovilizadoSql(NVEntities db)
        {
            this.db = db ?? throw new ArgumentNullException(nameof(db));
        }

        /// <summary>El procedimiento numera con el máximo + 1 sin bloquear: las altas de la API van de una en una.</summary>
        internal const string SQL_BLOQUEO = "EXEC @r = sp_getapplock @Resource = 'AltaInmovilizado', @LockMode = 'Exclusive', @LockOwner = 'Transaction', @LockTimeout = 30000";

        internal const string SQL_FICHA = @"
UPDATE dbo.Inmovilizados SET [Descripción] = @Descripcion, Producto = @Producto, NumeroSerie = @NumeroSerie
WHERE Empresa = @Empresa AND [Número] = @Inmovilizado AND Estado >= 0 AND Grupo = @Grupo";

        internal const string SQL_COMPROBAR = @"
SELECT (SELECT COUNT(*) FROM dbo.PreExtrProducto WHERE Empresa = @Empresa AND Diario = @Diario AND [Número] = @Producto AND Estado >= 0)
     + (SELECT COUNT(*) FROM dbo.PreContabilidad WHERE Empresa = @Empresa AND Diario = @Diario)";

        internal const string SQL_ENLAZADO = @"
SELECT COUNT(*) FROM dbo.CabAlquileres WHERE Empresa = @Empresa AND [Número] = @Registro AND Inmovilizado = @Inmovilizado";

        public async Task<ResultadoAltaInmovilizadoDTO> Crear(Func<Task<ResultadoAltaInmovilizadoDTO>> replanificar, string usuario)
        {
            string quien = string.IsNullOrWhiteSpace(usuario) ? UsuarioAuditoriaHelper.DESCONOCIDO : usuario.Trim();
            quien = quien.Length <= UsuarioAuditoriaHelper.LONGITUD_MAXIMA ? quien : quien.Substring(0, UsuarioAuditoriaHelper.LONGITUD_MAXIMA);
            ResultadoAltaInmovilizadoDTO plan = null;
            return await UnidadDeTrabajo.TodoONadaAsync(db, "Pasar un producto a inmovilizado", async u =>
            {
                var bloqueo = new SqlParameter("@r", SqlDbType.Int) { Direction = ParameterDirection.Output };
                _ = await db.Database.ExecuteSqlCommandAsync(SQL_BLOQUEO, bloqueo).ConfigureAwait(false);
                if (bloqueo.Value is int r && r < 0)
                {
                    throw ReglaAltaInmovilizado.Error(HttpStatusCode.Conflict, CodigosAltaInmovilizado.OCUPADO, "Otra persona está creando un inmovilizado ahora mismo. Espere un momento y vuelva a intentarlo.");
                }
                plan = await replanificar().ConfigureAwait(false);
                int numero = await ProcedimientoAltaInmovilizado.Ejecutar(db, plan, quien).ConfigureAwait(false);
                plan.Ensayo = false;
                plan.Inmovilizado = numero.ToString(System.Globalization.CultureInfo.InvariantCulture);
                plan.Codigo = Inmovilizados.CodigoInmovilizado.Componer(plan.Inmovilizado);

                int fichas = await db.Database.ExecuteSqlCommandAsync(SQL_FICHA,
                    new SqlParameter("@Descripcion", SqlDbType.Char, 50) { Value = plan.Descripcion },
                    new SqlParameter("@Producto", SqlDbType.Char, 15) { Value = plan.Producto },
                    new SqlParameter("@NumeroSerie", SqlDbType.VarChar, 30) { Value = plan.NumeroSerie },
                    Empresa(), Inmovilizado(plan), new SqlParameter("@Grupo", SqlDbType.Char, 3) { Value = plan.Grupo }).ConfigureAwait(false);
                if (fichas != 1)
                {
                    throw new PostcondicionIncumplidaException(u.Operacion, $"La ficha del inmovilizado {plan.Inmovilizado} no ha quedado con el grupo {plan.Grupo}.");
                }
                if (plan.Registro.HasValue && !await EscritorEnlacesInmovilizadoSql.EscribirEnTransaccion(db, new EnlaceInmovilizado
                {
                    Empresa = Constantes.Empresas.EMPRESA_POR_DEFECTO,
                    Registro = plan.Registro.Value,
                    Inmovilizado = plan.Inmovilizado,
                    Producto = plan.Producto,
                    NumeroSerie = plan.NumeroSerie
                }, quien).ConfigureAwait(false))
                {
                    throw ReglaAltaInmovilizado.Error(HttpStatusCode.Conflict, CodigosAltaInmovilizado.REGISTRO_NO_ENLAZABLE,
                        $"El registro {plan.Registro} de Alquileres ha cambiado mientras tanto. No se ha guardado nada: vuelva a intentarlo.");
                }
                _ = await db.Database.ExecuteSqlCommandAsync(EscritorEnlacesInmovilizadoSql.SQL_RASTRO,
                    new SqlParameter("@Tabla", SqlDbType.NVarChar, 50) { Value = TABLA_RASTRO },
                    new SqlParameter("@Anterior", SqlDbType.NVarChar, -1) { Value = plan.Inmovilizado },
                    new SqlParameter("@Nuevo", SqlDbType.NVarChar, -1)
                    {
                        Value = JsonConvert.SerializeObject(new
                        {
                            plan.Inmovilizado, plan.Producto, plan.NumeroSerie, SerieNoConocidaConfirmada = !plan.SerieConocida, plan.Almacen, plan.Hueco, plan.Grupo, plan.Meses, plan.Registro, plan.Importe,
                            plan.Delegacion, plan.CentroCoste, plan.Departamento, plan.ImputaElAsiento
                        })
                    },
                    new SqlParameter("@UsuarioRastro", SqlDbType.NVarChar, 50) { Value = quien }).ConfigureAwait(false);

                // NestoAPI#693: el stock lo mueve el procedimiento por dentro, sin pasar por IServicioExtractoProducto: el mismo aviso que daría él
                if (EventosPromesaRiesgo.Encendido)
                {
                    string producto = plan.Producto;
                    u.AlConfirmar(() => EventosPromesaRiesgo.Anotar(Constantes.Empresas.EMPRESA_POR_DEFECTO, new List<string> { producto }, $"movimiento de stock (diario {DIARIO})"));
                }
                return plan;
            }, postcondicion: async () =>
            {
                int pendientes = (await db.Database.SqlQuery<int>(SQL_COMPROBAR, Empresa(), new SqlParameter("@Diario", SqlDbType.Char, 10) { Value = DIARIO },
                    new SqlParameter("@Producto", SqlDbType.Char, 15) { Value = plan.Producto }).ToListAsync().ConfigureAwait(false)).Single();
                if (pendientes > 0)
                {
                    return $"Han quedado {pendientes} líneas sin contabilizar en el diario {DIARIO}.";
                }
                if (plan.Registro.HasValue)
                {
                    int enlazados = (await db.Database.SqlQuery<int>(SQL_ENLAZADO, Empresa(), new SqlParameter("@Registro", SqlDbType.Int) { Value = plan.Registro.Value },
                        Inmovilizado(plan)).ToListAsync().ConfigureAwait(false)).Single();
                    return enlazados == 1 ? null : $"El registro {plan.Registro} de Alquileres no ha quedado enlazado.";
                }
                return null;
            }).ConfigureAwait(false);
        }

        private static SqlParameter Empresa() => new SqlParameter("@Empresa", SqlDbType.Char, 3) { Value = Constantes.Empresas.EMPRESA_POR_DEFECTO };

        private static SqlParameter Inmovilizado(ResultadoAltaInmovilizadoDTO plan) => new SqlParameter("@Inmovilizado", SqlDbType.Char, 10) { Value = plan.Inmovilizado };
    }
}
