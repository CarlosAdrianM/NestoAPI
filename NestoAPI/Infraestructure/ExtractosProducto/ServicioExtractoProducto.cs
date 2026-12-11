using NestoAPI.Infraestructure.Contabilidad;
using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Entity;
using System.Data.SqlClient;
using System.Linq;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.ExtractosProducto
{
    /// <summary>
    /// El dueño de PreExtrProducto y de prdExtrProducto, con la misma filosofía que ContabilidadService con
    /// PreContabilidad y prdContabilizar: crear las líneas del pre-extracto y contabilizar un diario. Las sobrecargas
    /// con <see cref="NVEntities"/> van dentro de la transacción del llamante.
    /// </summary>
    public interface IServicioExtractoProducto
    {
        /// <summary>Crea las líneas con su propio contexto y las guarda.</summary>
        Task<int> CrearLineas(List<PreExtrProducto> lineas);
        /// <summary>Las añade al contexto del llamante, que las guarda con el resto de sus cambios.</summary>
        Task<int> CrearLineas(NVEntities db, List<PreExtrProducto> lineas);
        Task<int> ContabilizarDiario(string empresa, string diario, string usuario);
        /// <summary>prdExtrProducto sobre la conexión y la transacción del llamante. Devuelve lo que devuelve el procedimiento.</summary>
        Task<int> ContabilizarDiario(NVEntities db, string empresa, string diario, string usuario);
        Task<int> CrearLineasYContabilizarDiario(List<PreExtrProducto> lineas);
        /// <summary>Dentro de la transacción del llamante: añade, guarda y contabiliza.</summary>
        Task<int> CrearLineasYContabilizarDiario(List<PreExtrProducto> lineas, NVEntities db);
        /// <summary>
        /// Incidencia 1629: prdExtrProducto SOLO con las líneas del diario de ese traspaso. El procedimiento contabiliza todo lo del
        /// diario entero; las demás líneas (de otra nota que se quedó a medias, por ejemplo) se apartan al diario «RepoEscond» mientras
        /// dura la llamada y se devuelven después (el apartado de NestoAPI#553), todo dentro de la transacción del llamante (obligatoria).
        /// </summary>
        Task<int> ContabilizarDiarioDelTraspaso(NVEntities db, string empresa, string diario, int numeroTraspaso, string usuario);
    }

    /// <summary>
    /// Aquí vive la ÚNICA llamada de NestoAPI a prdExtrProducto (la usan los kits, las notas de entrega y la entrada
    /// de reposiciones) y los únicos PreExtrProductos.Add.
    /// </summary>
    public class ServicioExtractoProducto : IServicioExtractoProducto
    {
        private const int LONGITUD_TEXTO = 50;

        public async Task<int> CrearLineas(List<PreExtrProducto> lineas)
        {
            using (var db = new NVEntities())
            {
                int creadas = await CrearLineas(db, lineas).ConfigureAwait(false);
                _ = await db.SaveChangesAsync().ConfigureAwait(false);
                return creadas;
            }
        }

        public Task<int> CrearLineas(NVEntities db, List<PreExtrProducto> lineas)
        {
            int creadas = 0;
            foreach (PreExtrProducto linea in lineas ?? new List<PreExtrProducto>())
            {
                if (linea.Texto != null && linea.Texto.Length > LONGITUD_TEXTO)
                {
                    linea.Texto = linea.Texto.Substring(0, LONGITUD_TEXTO);
                }
                _ = db.PreExtrProductos.Add(linea);
                creadas++;
            }
            return Task.FromResult(creadas);
        }

        public async Task<int> ContabilizarDiario(string empresa, string diario, string usuario)
        {
            using (var db = new NVEntities())
            {
                return await ContabilizarDiario(db, empresa, diario, usuario).ConfigureAwait(false);
            }
        }

        public async Task<int> ContabilizarDiario(NVEntities db, string empresa, string diario, string usuario)
        {
            // La regla de prdExtrProducto, adelantada con un mensaje que dice qué productos (el procedimiento solo dice
            // «No puede contabilizar una merma sin centro de coste»)
            bool esDiarioDeMermas = await db.DiariosProductos
                .AnyAsync(d => d.Empresa == empresa && d.Número == diario && d.Número.StartsWith("merma"))
                .ConfigureAwait(false);
            if (esDiarioDeMermas)
            {
                List<PreExtrProducto> lineas = await db.PreExtrProductos
                    .Where(p => p.Empresa == empresa && p.Diario == diario)
                    .ToListAsync()
                    .ConfigureAwait(false);
                string error = ErrorAntesDeContabilizar(esDiarioDeMermas, lineas);
                if (error != null)
                {
                    throw new Exception(error);
                }
            }

            // NestoAPI#693: los productos que se van a mover (antes de contabilizar: después el diario queda vacío), para
            // recalcular las fechas prometidas de los pedidos que los llevan. Solo con el interruptor encendido.
            List<string> productosMovidos = await ProductosDelDiarioSiHaceFalta(db, empresa, diario).ConfigureAwait(false);

            var empresaParametro = new SqlParameter("@Empresa", SqlDbType.Char, 3) { Value = empresa };
            var diarioParametro = new SqlParameter("@Diario", SqlDbType.Char, 10) { Value = diario };
            var resultadoParametro = new SqlParameter { ParameterName = "@Resultado", SqlDbType = SqlDbType.Int, Direction = ParameterDirection.Output };
            try
            {
                // Sin usuario va NULL y el procedimiento pone SYSTEM_USER («if @Usuario is null ... set @Usuario =
                // SYSTEM_USER»): el comportamiento de siempre de kits y notas de entrega
                var usuarioParametro = new SqlParameter("@Usuario", SqlDbType.VarChar, 30)
                {
                    Value = string.IsNullOrWhiteSpace(usuario) ? (object)DBNull.Value : usuario
                };
                _ = await db.Database.ExecuteSqlCommandAsync("EXEC @Resultado = prdExtrProducto @Empresa, @Diario, @Usuario",
                    resultadoParametro, empresaParametro, diarioParametro, usuarioParametro).ConfigureAwait(false);
                int resultadoContabilizar = resultadoParametro.Value is int resultado ? resultado : 0;
                if (productosMovidos != null && productosMovidos.Any())
                {
                    AnotarPromesaRiesgoTrasConfirmar(db, empresa, diario, productosMovidos);
                }
                return resultadoContabilizar;
            }
            catch (SqlException ex)
            {
                throw new Exception(MensajeDeError(ex.Errors.Cast<SqlError>().Select(e => new KeyValuePair<int, string>(e.Number, e.Message))), ex);
            }
        }

        /// <summary>
        /// NestoAPI#693: el evento de «promesa en riesgo» del diario contabilizado. Antes se programaba aquí mismo, DENTRO de la transacción
        /// del llamante (reposiciones, recepción de compras, notas de entrega, montar kit…): si luego se deshacía, el job avisaba de un
        /// movimiento que no había ocurrido. Ahora se programa solo cuando esa transacción se confirma (<see cref="UnidadDeTrabajo.TrasConfirmar"/>);
        /// sin transacción, al momento, como antes. Lo que se anota no cambia. Nunca lanza.
        /// </summary>
        private static void AnotarPromesaRiesgoTrasConfirmar(NVEntities db, string empresa, string diario, List<string> productos)
        {
            string descripcion = $"movimiento de stock (diario {diario?.Trim()})";
            try
            {
                UnidadDeTrabajo.TrasConfirmar(db, $"Promesa en riesgo del diario {diario?.Trim()}",
                    () => Infraestructure.PedidosVenta.EventosPromesaRiesgo.Anotar(empresa, productos, descripcion));
            }
            catch (Exception ex)
            {
                UnidadDeTrabajo.Registrar(new Exception($"[Promesa en riesgo #693] No se ha podido apuntar el evento del diario {diario?.Trim()}: {ex.Message}", ex));
            }
        }

        /// <summary>NestoAPI#693: los productos del diario, solo si el aviso de promesas en riesgo está encendido. Nunca lanza.</summary>
        private static async Task<List<string>> ProductosDelDiarioSiHaceFalta(NVEntities db, string empresa, string diario)
        {
            if (!Infraestructure.PedidosVenta.EventosPromesaRiesgo.Encendido)
            {
                return null;
            }
            try
            {
                return await db.PreExtrProductos
                    .Where(p => p.Empresa == empresa && p.Diario == diario)
                    .Select(p => p.Número)
                    .Distinct()
                    .ToListAsync()
                    .ConfigureAwait(false);
            }
            catch (Exception)
            {
                return null; // el aviso es un extra: la contabilización sigue
            }
        }

        /// <summary>Incidencia 1629 (capa 2): el contexto de las sobrecargas que abren el suyo. Los tests lo cambian por uno contra LocalDB.</summary>
        internal Func<NVEntities> CrearContexto { get; set; } = () => new NVEntities();

        /// <summary>El procedimiento no ha contabilizado (devuelve ≤ 0) sin lanzar: se deshace todo y se devuelve lo que devolvió.</summary>
        private sealed class NoContabilizadoException : Exception
        {
            public NoContabilizadoException(int resultado, string diario)
                : base($"prdExtrProducto no ha contabilizado el diario {diario?.Trim()} (devuelve {resultado}).")
            {
                Resultado = resultado;
            }

            public int Resultado { get; }
        }

        internal const string SQL_PENDIENTES_DEL_DIARIO = @"
            SELECT COUNT(*) FROM dbo.PreExtrProducto WHERE Empresa = @p0 AND Diario = @p1 AND Estado >= 0";

        public async Task<int> CrearLineasYContabilizarDiario(List<PreExtrProducto> lineas)
        {
            // Incidencia 1629 (capa 2): por el núcleo «todo o nada» (antes, BeginTransaction). El contrato no cambia: si el procedimiento
            // devuelve ≤ 0 se deshace y se devuelve ese valor; si lanza, se deshace y se relanza. Además: postcondición (prdExtrProducto
            // contabiliza el diario entero, así que no puede quedar nada suyo en PreExtrProducto) y lo deshecho queda en ELMAH.
            string empresa = lineas[0].Empresa;
            string diario = lineas[0].Diario;
            using (NVEntities db = CrearContexto())
            {
                try
                {
                    return await UnidadDeTrabajo.TodoONadaAsync(db, $"Crear y contabilizar el diario {diario?.Trim()}", async u =>
                    {
                        int resultado = await CrearLineasYContabilizarDiario(lineas, db).ConfigureAwait(false);
                        if (resultado <= 0)
                        {
                            throw new NoContabilizadoException(resultado, diario);
                        }
                        return resultado;
                    }, postcondicion: async () =>
                    {
                        int pendientes = (await db.Database.SqlQuery<int>(SQL_PENDIENTES_DEL_DIARIO, empresa, diario).ToListAsync().ConfigureAwait(false)).Single();
                        return pendientes > 0 ? $"{pendientes} línea(s) del diario {diario?.Trim()} se han quedado sin contabilizar en PreExtrProducto." : null;
                    }).ConfigureAwait(false);
                }
                catch (NoContabilizadoException ex)
                {
                    return ex.Resultado;
                }
            }
        }

        public async Task<int> CrearLineasYContabilizarDiario(List<PreExtrProducto> lineas, NVEntities db)
        {
            _ = await CrearLineas(db, lineas).ConfigureAwait(false);
            _ = await db.SaveChangesAsync().ConfigureAwait(false);
            return await ContabilizarDiario(db, lineas[0].Empresa, lineas[0].Diario, lineas[0].Usuario).ConfigureAwait(false);
        }

        public async Task<int> ContabilizarDiarioDelTraspaso(NVEntities db, string empresa, string diario, int numeroTraspaso, string usuario)
        {
            if (db == null)
            {
                throw new ArgumentNullException(nameof(db));
            }
            if (db.Database.CurrentTransaction == null)
            {
                // Sin transacción, si el procedimiento falla las otras líneas se quedarían en el diario apartado
                throw new InvalidOperationException("ContabilizarDiarioDelTraspaso necesita la transacción del llamante.");
            }
            // El apartado de siempre (NestoAPI#553): lo que no es del traspaso va a «RepoEscond» y vuelve después, en la misma
            // transacción; si el procedimiento falla, el ROLLBACK (el suyo o el del llamante) lo devuelve también.
            List<int> apartadas = await PreparacionAlmacen.ApartadoTraspasosSql.Apartar(db, empresa, diario, numeroTraspaso).ConfigureAwait(false);
            int resultado = await ContabilizarDiario(db, empresa, diario, usuario).ConfigureAwait(false);
            await PreparacionAlmacen.ApartadoTraspasosSql.Devolver(db, empresa, diario, apartadas).ConfigureAwait(false);
            return resultado;
        }

        /// <summary>
        /// El RAISERROR de prdComprobarStockNegativo («No se puede realizar la acción. Se quedaría un stock negativo.»), en cualquier
        /// punto de la cadena de excepciones.
        /// </summary>
        public static bool EsErrorStockNegativo(Exception ex)
        {
            for (Exception e = ex; e != null; e = e.InnerException)
            {
                if (e.Message != null && e.Message.IndexOf("negativ", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return true;
                }
            }
            return false;
        }

        /// <summary>Lo que prdExtrProducto rechazaría antes de empezar, con un mensaje que dice qué falta. Null si nada.</summary>
        internal static string ErrorAntesDeContabilizar(bool esDiarioDeMermas, IEnumerable<PreExtrProducto> lineas)
        {
            if (!esDiarioDeMermas)
            {
                return null;
            }
            List<string> sinCentro = (lineas ?? Enumerable.Empty<PreExtrProducto>())
                .Where(l => string.IsNullOrWhiteSpace(l.CentroCoste))
                .Select(l => l.Número?.Trim())
                .Distinct()
                .ToList();
            return sinCentro.Any()
                ? $"No puede contabilizar una merma sin centro de coste. Falta en: {string.Join(", ", sinCentro)}."
                : null;
        }

        /// <summary>El motivo del procedimiento sin el ruido de transacciones (el mismo filtro que prdContabilizar).</summary>
        internal static string MensajeDeError(IEnumerable<KeyValuePair<int, string>> errores)
        {
            return ContabilidadService.ComponerMensajeSinRuidoDeTransacciones(errores);
        }
    }
}
