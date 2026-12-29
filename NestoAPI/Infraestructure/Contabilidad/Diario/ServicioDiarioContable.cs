using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Entity;
using System.Data.SqlClient;
using System.Linq;
using System.Net;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.Contabilidad.Diario
{
    public interface IServicioDiarioContable
    {
        Task<List<DiarioContableDTO>> LeerDiarios(string empresa);
        Task<List<LineaDiarioDTO>> LeerLineas(string empresa, string diario);
        Task<LineaDiarioDTO> CrearLinea(LineaDiarioDTO linea, string usuario);
        Task<LineaDiarioDTO> ModificarLinea(int numeroOrden, LineaDiarioDTO linea, string usuario);
        Task BorrarLinea(string empresa, int numeroOrden);
        Task<List<CuentaDiarioDTO>> LeerCuentas(PeticionCuentasDiario peticion);
        Task<ResultadoContabilizarDiario> Contabilizar(PeticionContabilizarDiario peticion, string usuario);
    }

    /// <summary>
    /// Nesto#669: la ventana «Diario» (asientos manuales en PreContabilidad). Cada línea se escribe en su propia instrucción: el disparador
    /// trgPreContUpd está hecho para UNA fila. Contabilizar es ContabilidadService.ContabilizarDiario (el único sitio de prdContabilizar)
    /// dentro de una «todo o nada», con el diario bloqueado frente a los demás usuarios de esta ventana.
    /// </summary>
    public class ServicioDiarioContable : IServicioDiarioContable
    {
        internal Func<NVEntities> CrearContexto { get; set; } = () => new NVEntities();

        internal const string SQL_DIARIOS = @"
SELECT RTRIM(Empresa) AS Empresa, RTRIM([Número]) AS Numero, RTRIM([Descripción]) AS Descripcion, CAST(ISNULL(Predefinido, 0) AS bit) AS Predefinido,
       CAST(ISNULL(Caja, 0) AS bit) AS Caja, CAST(ISNULL(Sistema, 0) AS bit) AS Sistema
FROM Diarios WITH (NOLOCK)
WHERE Empresa = @empresa AND ISNULL(Estado, 0) >= 0
ORDER BY [Número]";

        // Las columnas con los nombres de la entidad (SqlQuery no usa el mapeo del EDMX)
        private const string COLUMNAS_LINEA = @"
SELECT p.Empresa, p.[Nº Orden] AS [Nº_Orden], p.TipoApunte, p.TipoCuenta, p.[Nº Cuenta] AS [Nº_Cuenta], p.[Nº Remesa] AS [Nº_Remesa], p.Contacto, p.Concepto,
       p.Debe, p.Haber, p.Fecha, p.[Nº Documento] AS [Nº_Documento], p.Efecto, p.Asiento, p.Diario, p.[Asiento Automático] AS [Asiento_Automático],
       p.[IVA Cliente/Prov] AS IVA_Cliente_Prov, p.[IVA Producto] AS IVA_Producto, p.ImporteIVA, p.[Delegación], p.FormaVenta, p.FechaVto, p.FormaPago,
       p.ImporteApunte, p.Vendedor, p.CCC, p.Contrapartida, p.Liquidado, p.Ruta, p.CajaLiquidada, p.[NºDocumentoProv], p.CentroCoste, p.Origen,
       p.Departamento, p.TipoRuta, p.FechaProveedor, p.Usuario, p.[Fecha Modificación] AS [Fecha_Modificación]
FROM PreContabilidad p WITH ({0})
WHERE p.Empresa = @empresa AND p.Diario = @diario
ORDER BY p.Asiento, p.[Nº Orden]";

        internal static readonly string SQL_LINEAS = COLUMNAS_LINEA.Replace("{0}", "NOLOCK");
        /// <summary>Al contabilizar: las líneas quedan bloqueadas hasta el final.</summary>
        internal static readonly string SQL_LINEAS_BLOQUEANDO = COLUMNAS_LINEA.Replace("{0}", "UPDLOCK, ROWLOCK");

        internal const string SQL_CUENTAS = @"
SELECT RTRIM(Empresa) AS Empresa, RTRIM([Nº Cuenta]) AS Cuenta, CAST(NULL AS varchar(3)) AS Contacto, RTRIM(Concepto) AS Nombre, CAST(Estado AS int) AS Estado,
       CAST(1 AS bit) AS Principal, Bloqueada, [SóloAuto] AS SoloAutomatico
FROM PlanCuentas WITH (NOLOCK) WHERE Empresa = @empresa AND [Nº Cuenta] IN ({0})";

        internal const string SQL_CLIENTES = @"
SELECT RTRIM(Empresa) AS Empresa, RTRIM([Nº Cliente]) AS Cuenta, RTRIM(Contacto) AS Contacto, RTRIM(Nombre) AS Nombre, CAST(ISNULL(Estado, 0) AS int) AS Estado,
       ClientePrincipal AS Principal, CAST(0 AS bit) AS Bloqueada, CAST(0 AS bit) AS SoloAutomatico
FROM Clientes WITH (NOLOCK) WHERE Empresa IN (@empresa, '1') AND [Nº Cliente] IN ({0})";

        internal const string SQL_PROVEEDORES = @"
SELECT RTRIM(Empresa) AS Empresa, RTRIM([Número]) AS Cuenta, RTRIM(Contacto) AS Contacto, RTRIM(Nombre) AS Nombre, CAST(ISNULL(Estado, 0) AS int) AS Estado,
       ProveedorPrincipal AS Principal, CAST(0 AS bit) AS Bloqueada, CAST(0 AS bit) AS SoloAutomatico
FROM Proveedores WITH (NOLOCK) WHERE Empresa = @empresa AND [Número] IN ({0})";

        internal const string SQL_LONGITUD = "SELECT CAST(ISNULL(LongitudCuenta, 8) AS int) FROM Empresas WITH (NOLOCK) WHERE [Número] = @empresa";
        internal const string SQL_FORMAS_PAGO = "SELECT RTRIM([Número]) FROM FormasPago WITH (NOLOCK) WHERE Empresa = @empresa";

        private const int MAXIMO_EN_LA_LISTA = 500;

        // ---------------------------------------------------------------- leer

        public async Task<List<DiarioContableDTO>> LeerDiarios(string empresa)
        {
            using (NVEntities db = CrearContexto())
            {
                return await Diarios(db, empresa).ConfigureAwait(false);
            }
        }

        private static Task<List<DiarioContableDTO>> Diarios(NVEntities db, string empresa)
            => db.Database.SqlQuery<DiarioContableDTO>(SQL_DIARIOS, Char("@empresa", empresa, 3)).ToListAsync();

        private static async Task<DiarioContableDTO> Diario(NVEntities db, string empresa, string diario)
            => (await Diarios(db, empresa).ConfigureAwait(false)).FirstOrDefault(d => string.Equals(d.Numero, diario?.Trim(), StringComparison.OrdinalIgnoreCase))
                ?? throw ReglasDiarioContable.Error(HttpStatusCode.NotFound, ReglasDiarioContable.CODIGO_DIARIO_NO_EXISTE,
                    $"El diario «{diario?.Trim()}» no existe o está anulado en la empresa {empresa?.Trim()}.", empresa);

        public async Task<List<LineaDiarioDTO>> LeerLineas(string empresa, string diario)
        {
            using (NVEntities db = CrearContexto())
            {
                List<LineaDiarioDTO> lineas = await Lineas(db, empresa, diario, SQL_LINEAS).ConfigureAwait(false);
                await PonerNombres(db, empresa, lineas).ConfigureAwait(false);
                return lineas;
            }
        }

        private static async Task<List<LineaDiarioDTO>> Lineas(NVEntities db, string empresa, string diario, string sql)
            => (await db.Database.SqlQuery<PreContabilidad>(sql, Char("@empresa", empresa, 3), Char("@diario", diario, 10)).ToListAsync().ConfigureAwait(false))
                .Select(ReglasDiarioContable.ADto).ToList();

        private static async Task<FichasDiario> PonerNombres(NVEntities db, string empresa, List<LineaDiarioDTO> lineas)
        {
            FichasDiario fichas = await Fichas(db, empresa, Consultas(lineas)).ConfigureAwait(false);
            foreach (LineaDiarioDTO l in lineas)
            {
                l.NombreCuenta = ReglasDiarioContable.Resolver(new CuentaDiarioConsulta { TipoCuenta = l.TipoCuenta, Cuenta = l.Cuenta, Contacto = l.Contacto }, empresa, fichas).Nombre;
                l.NombreContrapartida = string.IsNullOrEmpty(l.Contrapartida) ? null
                    : ReglasDiarioContable.Resolver(new CuentaDiarioConsulta { Cuenta = l.Contrapartida }, empresa, fichas).Nombre;
            }
            return fichas;
        }

        private static List<CuentaDiarioConsulta> Consultas(IEnumerable<LineaDiarioDTO> lineas) => lineas
            .SelectMany(l => new[]
            {
                new CuentaDiarioConsulta { TipoCuenta = l.TipoCuenta, Cuenta = l.Cuenta },
                new CuentaDiarioConsulta { TipoCuenta = Constantes.Contabilidad.TiposCuenta.CUENTA_CONTABLE, Cuenta = l.Contrapartida }
            }).ToList();

        public async Task<List<CuentaDiarioDTO>> LeerCuentas(PeticionCuentasDiario peticion)
        {
            List<CuentaDiarioConsulta> cuentas = peticion?.Cuentas?.Where(c => c != null).ToList() ?? new List<CuentaDiarioConsulta>();
            using (NVEntities db = CrearContexto())
            {
                FichasDiario fichas = await Fichas(db, peticion?.Empresa, cuentas).ConfigureAwait(false);
                fichas.LongitudCuenta = await Longitud(db, peticion?.Empresa).ConfigureAwait(false);
                return cuentas.Select(c => ReglasDiarioContable.Resolver(c, peticion.Empresa, fichas)).ToList();
            }
        }

        private static async Task<int> Longitud(NVEntities db, string empresa)
        {
            int longitud = await db.Database.SqlQuery<int>(SQL_LONGITUD, Char("@empresa", empresa, 3)).FirstOrDefaultAsync().ConfigureAwait(false);
            return longitud == 0 ? 8 : longitud;
        }

        private static async Task<FichasDiario> Fichas(NVEntities db, string empresa, List<CuentaDiarioConsulta> cuentas)
        {
            List<string> De(string tipo) => cuentas.Where(c => (ReglasDiarioContable.Limpio(c.TipoCuenta) ?? Constantes.Contabilidad.TiposCuenta.CUENTA_CONTABLE) == tipo)
                .Select(c => ReglasDiarioContable.Limpio(c.Cuenta)).Where(c => c != null && c.Length <= 10).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            return new FichasDiario
            {
                Cuentas = await LeerFichas(db, SQL_CUENTAS, empresa, De(Constantes.Contabilidad.TiposCuenta.CUENTA_CONTABLE)).ConfigureAwait(false),
                Clientes = await LeerFichas(db, SQL_CLIENTES, empresa, De(Constantes.Contabilidad.TiposCuenta.CLIENTE)).ConfigureAwait(false),
                Proveedores = await LeerFichas(db, SQL_PROVEEDORES, empresa, De(Constantes.Contabilidad.TiposCuenta.PROVEEDOR)).ConfigureAwait(false)
            };
        }

        private static async Task<List<FichaCuentaDiario>> LeerFichas(NVEntities db, string sql, string empresa, List<string> cuentas)
        {
            var fichas = new List<FichaCuentaDiario>();
            for (int desde = 0; desde < cuentas.Count; desde += MAXIMO_EN_LA_LISTA)
            {
                List<string> grupo = cuentas.Skip(desde).Take(MAXIMO_EN_LA_LISTA).ToList();
                object[] parametros = grupo.Select((c, i) => (object)Char("@c" + i, c, 10)).Concat(new object[] { Char("@empresa", empresa, 3) }).ToArray();
                fichas.AddRange(await db.Database.SqlQuery<FichaCuentaDiario>(sql.Replace("{0}", string.Join(", ", grupo.Select((c, i) => "@c" + i))), parametros)
                    .ToListAsync().ConfigureAwait(false));
            }
            return fichas;
        }

        // ---------------------------------------------------------------- escribir una línea

        public async Task<LineaDiarioDTO> CrearLinea(LineaDiarioDTO linea, string usuario)
        {
            ComprobarLinea(linea);
            using (NVEntities db = CrearContexto())
            {
                DiarioContableDTO diario = await Diario(db, linea.Empresa, linea.Diario).ConfigureAwait(false);
                var nueva = new PreContabilidad { Empresa = diario.Empresa, Diario = diario.Numero };
                await Escribir(db, "Diario contable: línea nueva", diario.Empresa, diario.Numero, () =>
                {
                    ReglasDiarioContable.Copiar(linea, nueva);
                    Firmar(nueva, usuario);
                    _ = db.PreContabilidades.Add(nueva);
                    return Task.CompletedTask;
                }).ConfigureAwait(false);
                return await Guardada(db, nueva).ConfigureAwait(false);
            }
        }

        public async Task<LineaDiarioDTO> ModificarLinea(int numeroOrden, LineaDiarioDTO linea, string usuario)
        {
            ComprobarLinea(linea);
            using (NVEntities db = CrearContexto())
            {
                // Primero sin bloquear: el 404 y el 409 previsibles no abren transacción
                PreContabilidad guardada = await Buscar(db, linea.Empresa, numeroOrden).ConfigureAwait(false);
                ComprobarVersion(guardada, linea.Version);
                await Escribir(db, "Diario contable: modificar una línea", guardada.Empresa, guardada.Diario, async () =>
                {
                    await db.Entry(guardada).ReloadAsync().ConfigureAwait(false);
                    if (db.Entry(guardada).State == EntityState.Detached)
                    {
                        throw NoExiste();
                    }
                    ComprobarVersion(guardada, linea.Version);
                    ReglasDiarioContable.Copiar(linea, guardada);
                    Firmar(guardada, usuario);
                }).ConfigureAwait(false);
                return await Guardada(db, guardada).ConfigureAwait(false);
            }
        }

        public async Task BorrarLinea(string empresa, int numeroOrden)
        {
            using (NVEntities db = CrearContexto())
            {
                PreContabilidad guardada = await Buscar(db, empresa, numeroOrden).ConfigureAwait(false);
                await Escribir(db, "Diario contable: borrar una línea", guardada.Empresa, guardada.Diario, () =>
                {
                    _ = db.PreContabilidades.Remove(guardada);
                    return Task.CompletedTask;
                }).ConfigureAwait(false);
            }
        }

        private static void ComprobarLinea(LineaDiarioDTO linea)
        {
            string motivo = ReglasDiarioContable.PrepararParaGuardar(linea);
            if (motivo != null)
            {
                throw ReglasDiarioContable.Error(HttpStatusCode.BadRequest, ReglasDiarioContable.CODIGO_LINEA_NO_VALIDA, motivo, linea?.Empresa);
            }
        }

        private static async Task<PreContabilidad> Buscar(NVEntities db, string empresa, int numeroOrden)
            => await db.PreContabilidades.FirstOrDefaultAsync(p => p.Empresa == empresa && p.Nº_Orden == numeroOrden).ConfigureAwait(false) ?? throw NoExiste();

        private static Exception NoExiste() => ReglasDiarioContable.Error(HttpStatusCode.NotFound, ReglasDiarioContable.CODIGO_LINEA_NO_EXISTE,
            "Esa línea ya no está en el diario: otro usuario la ha borrado o el diario se ha contabilizado. Actualice el diario.");

        /// <summary>Sin Version no se compara (quien no la manda pisa lo que haya).</summary>
        private static void ComprobarVersion(PreContabilidad guardada, string version)
        {
            if (!string.IsNullOrWhiteSpace(version) && !string.Equals(ReglasDiarioContable.ADto(guardada).Version, version.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                throw ReglasDiarioContable.Error(HttpStatusCode.Conflict, ReglasDiarioContable.CODIGO_LINEA_CAMBIADA,
                    $"Otro usuario ({guardada.Usuario?.Trim()}) ha cambiado esta línea mientras usted la tenía en pantalla. Actualice el diario.");
            }
        }

        private static void Firmar(PreContabilidad linea, string usuario)
        {
            linea.Usuario = usuario;
            linea.Fecha_Modificación = DateTime.Now;
        }

        private static Task Escribir(NVEntities db, string operacion, string empresa, string diario, Func<Task> cambio)
            => UnidadDeTrabajo.TodoONadaAsync(db, operacion, async unidad =>
            {
                // Compartido: escribir no estorba a otro que escribe, pero espera a que acabe quien está contabilizando
                await Bloquear(db, empresa, diario, exclusivo: false).ConfigureAwait(false);
                await cambio().ConfigureAwait(false);
                await db.SaveChangesAsync().ConfigureAwait(false);
            });

        /// <summary>Lo guardado, con los importes que ha calculado el disparador y el nombre de la cuenta.</summary>
        private static async Task<LineaDiarioDTO> Guardada(NVEntities db, PreContabilidad linea)
        {
            // Sin seguimiento y no con Reload: la clave recién escrita es «1» y la que vuelve «1  » (char), y EF no la reconoce
            string empresa = linea.Empresa;
            int orden = linea.Nº_Orden;
            PreContabilidad enLaTabla = await db.PreContabilidades.AsNoTracking().FirstOrDefaultAsync(p => p.Empresa == empresa && p.Nº_Orden == orden).ConfigureAwait(false);
            LineaDiarioDTO dto = ReglasDiarioContable.ADto(enLaTabla ?? throw NoExiste());
            _ = await PonerNombres(db, dto.Empresa, new List<LineaDiarioDTO> { dto }).ConfigureAwait(false);
            return dto;
        }

        private static async Task Bloquear(NVEntities db, string empresa, string diario, bool exclusivo)
        {
            var resultado = new SqlParameter("@r", SqlDbType.Int) { Direction = ParameterDirection.Output };
            _ = await db.Database.ExecuteSqlCommandAsync(
                $"EXEC @r = sp_getapplock @Resource = @recurso, @LockMode = '{(exclusivo ? "Exclusive" : "Shared")}', @LockOwner = 'Transaction', @LockTimeout = 15000",
                resultado, new SqlParameter("@recurso", SqlDbType.NVarChar, 255) { Value = $"DiarioContable:{empresa?.Trim()}:{diario?.Trim().ToUpperInvariant()}" }).ConfigureAwait(false);
            if (resultado.Value is int r && r < 0)
            {
                throw ReglasDiarioContable.Error(HttpStatusCode.Conflict, ReglasDiarioContable.CODIGO_OCUPADO,
                    "Otro usuario está trabajando ahora mismo en este diario. Espere un momento y vuelva a intentarlo.");
            }
        }

        // ---------------------------------------------------------------- contabilizar

        public async Task<ResultadoContabilizarDiario> Contabilizar(PeticionContabilizarDiario peticion, string usuario)
        {
            using (NVEntities db = CrearContexto())
            {
                DiarioContableDTO diario = await Diario(db, peticion.Empresa, peticion.Diario).ConfigureAwait(false);
                ResultadoContabilizarDiario previo = await Revisar(db, diario, peticion, SQL_LINEAS).ConfigureAwait(false);
                previo.Ensayo = peticion.Ensayo;
                if (peticion.Ensayo || !previo.Correcto)
                {
                    return previo;
                }
            }
            return await ContabilidadService.ReintentarSiDeadlockYDecirlo(() => ContabilizarUnaVez(peticion, usuario),
                () => $"diario {peticion.Diario?.Trim()} de la empresa {peticion.Empresa?.Trim()}, usuario {usuario}").ConfigureAwait(false);
        }

        private static async Task<ResultadoContabilizarDiario> Revisar(NVEntities db, DiarioContableDTO diario, PeticionContabilizarDiario peticion, string sqlLineas)
        {
            List<LineaDiarioDTO> lineas = await Lineas(db, diario.Empresa, diario.Numero, sqlLineas).ConfigureAwait(false);
            string cambios = ReglasDiarioContable.QueHaCambiado(peticion.Lineas, lineas);
            if (cambios != null)
            {
                return new ResultadoContabilizarDiario { Codigo = ReglasDiarioContable.CODIGO_CAMBIADO, Mensaje = cambios };
            }
            FichasDiario fichas = await Fichas(db, diario.Empresa, Consultas(lineas)).ConfigureAwait(false);
            fichas.LongitudCuenta = await Longitud(db, diario.Empresa).ConfigureAwait(false);
            if (lineas.Any(l => l.TipoCuenta == Constantes.Contabilidad.TiposCuenta.CLIENTE))
            {
                fichas.FormasPago = new HashSet<string>(await db.Database.SqlQuery<string>(SQL_FORMAS_PAGO, Char("@empresa", diario.Empresa, 3)).ToListAsync().ConfigureAwait(false),
                    StringComparer.OrdinalIgnoreCase);
            }
            return ReglasDiarioContable.Validar(diario, lineas, fichas);
        }

        private async Task<ResultadoContabilizarDiario> ContabilizarUnaVez(PeticionContabilizarDiario peticion, string usuario)
        {
            using (NVEntities db = CrearContexto())
            {
                db.Database.CommandTimeout = 120;
                DiarioContableDTO diario = await Diario(db, peticion.Empresa, peticion.Diario).ConfigureAwait(false);
                ResultadoContabilizarDiario resultado = null;
                List<int> contabilizadas = null;
                return await UnidadDeTrabajo.TodoONadaAsync(db, $"Contabilizar el diario {diario.Numero} de la empresa {diario.Empresa}", async unidad =>
                {
                    await Bloquear(db, diario.Empresa, diario.Numero, exclusivo: true).ConfigureAwait(false);
                    // Otra vez, ya con las líneas bloqueadas: entre la revisión de antes y ahora las ha podido tocar otro
                    resultado = await Revisar(db, diario, peticion, SQL_LINEAS_BLOQUEANDO).ConfigureAwait(false);
                    if (!resultado.Correcto)
                    {
                        return resultado;
                    }
                    List<LineaDiarioDTO> lineas = ReglasDiarioContable.SeContabilizan(diario, await Lineas(db, diario.Empresa, diario.Numero, SQL_LINEAS_BLOQUEANDO).ConfigureAwait(false));
                    contabilizadas = lineas.Select(l => l.NumeroOrden).ToList();
                    // Las escritas con Nesto viejo pueden llevar la contrapartida en blanco en vez de NULL, y con eso el procedimiento dice «cuenta de
                    // mayor». De una en una, por el disparador
                    foreach (LineaDiarioDTO linea in lineas.Where(l => l.Contrapartida != null && l.Contrapartida.Length == 0))
                    {
                        _ = await db.Database.ExecuteSqlCommandAsync("UPDATE PreContabilidad SET Contrapartida = NULL WHERE Empresa = @empresa AND [Nº Orden] = @orden",
                            Char("@empresa", diario.Empresa, 3), new SqlParameter("@orden", linea.NumeroOrden)).ConfigureAwait(false);
                    }
                    foreach (string cliente in lineas.Where(l => l.TipoCuenta == Constantes.Contabilidad.TiposCuenta.CLIENTE).Select(l => l.Cuenta).Distinct())
                    {
                        await ContabilidadService.CopiarClienteSiEsDeOtraEmpresa(db, diario.Empresa, cliente).ConfigureAwait(false);
                    }
                    int asiento = await new ContabilidadService().ContabilizarDiario(db, diario.Empresa, diario.Numero, usuario).ConfigureAwait(false);
                    if (asiento <= 0)
                    {
                        throw new Exception($"No se ha podido contabilizar el diario {diario.Numero}: el procedimiento ha devuelto {asiento}. No se ha contabilizado nada.");
                    }
                    resultado.Contabilizado = true;
                    resultado.UltimoAsiento = asiento;
                    resultado.Mensaje = Resumen(resultado);
                    return resultado;
                }, async () => contabilizadas == null ? null : await SinContabilizar(db, diario, contabilizadas).ConfigureAwait(false)).ConfigureAwait(false);
            }
        }

        private static string Resumen(ResultadoContabilizarDiario r) => r.Asientos == 1
            ? $"Se ha contabilizado el asiento {r.UltimoAsiento} ({r.Lineas} {(r.Lineas == 1 ? "línea" : "líneas")})."
            : $"Se han contabilizado {r.Asientos} asientos ({r.Lineas} líneas). El último es el {r.UltimoAsiento}.";

        /// <summary>Postcondición: ninguna de las contabilizadas sigue en el diario (en uno predefinido siguen, pero sin fecha).</summary>
        private static async Task<string> SinContabilizar(NVEntities db, DiarioContableDTO diario, List<int> contabilizadas)
        {
            List<LineaDiarioDTO> quedan = await Lineas(db, diario.Empresa, diario.Numero, SQL_LINEAS_BLOQUEANDO).ConfigureAwait(false);
            int pendientes = quedan.Count(l => contabilizadas.Contains(l.NumeroOrden) && !(diario.Predefinido && l.Fecha == null));
            return pendientes == 0 ? null : $"{pendientes} líneas siguen en el diario después de contabilizarlo.";
        }

        private static SqlParameter Char(string nombre, string valor, int longitud)
            => new SqlParameter(nombre, SqlDbType.Char, longitud) { Value = (object)valor?.Trim() ?? DBNull.Value };
    }
}
