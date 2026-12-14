using NestoAPI.Infraestructure.Pagos;
using NestoAPI.Infraestructure.PedidosVenta;
using NestoAPI.Models;
using NestoAPI.Models.Pagos;
using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Common;
using System.Data.Entity;
using System.Data.SqlClient;
using System.Linq;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.Traspasos
{
    /// <summary>
    /// Implementación del servicio de traspaso de pedidos entre empresas.
    ///
    /// PROCESO COMPLETO:
    /// 1. HayQueTraspasar() determina si un pedido debe traspasarse
    /// 2. TraspasarPedidoAEmpresa() ejecuta el traspaso:
    ///    - Reutiliza la conexión del DbContext (no crea una nueva)
    ///    - Usa transacción del DbContext
    ///    - Copia cliente usando prdCopiarCliente (SqlCommand con parámetros)
    ///    - Copia productos usando prdCopiarProducto (SqlCommand con parámetros)
    ///    - Copia cuentas contables usando prdCopiarCuentaContable (SqlCommand con parámetros)
    ///    - Actualiza empresa en cabecera y líneas
    ///    - Recalcula IVA/RE/Total con ParámetrosIVA de empresa destino
    ///    - Guarda cambios de forma transaccional
    ///
    /// MEJORAS:
    /// - Reutiliza la conexión del DbContext (evita inconsistencias)
    /// - Usa parámetros en SqlCommand (protección contra inyección SQL)
    /// - Verifica estado de conexión antes de abrirla
    /// - Los procedimientos almacenados se ejecutan con SqlCommand directamente
    ///   para evitar el error UnintentionalCodeFirstException
    /// </summary>
    public class ServicioTraspasoEmpresa : IServicioTraspasoEmpresa
    {
        private readonly NVEntities db;
        private readonly ServicioPedidosVenta servicioPedidos;

        public ServicioTraspasoEmpresa(NVEntities db) : this(db, new ServicioPedidosVenta())
        {
        }

        public ServicioTraspasoEmpresa(NVEntities db, ServicioPedidosVenta servicioPedidos)
        {
            this.db = db ?? throw new ArgumentNullException(nameof(db));
            this.servicioPedidos = servicioPedidos ?? throw new ArgumentNullException(nameof(servicioPedidos));
        }

        /// <summary>
        /// NestoAPI#733 (Carlos, 29/10/26): solo pasan a la empresa espejo las líneas ya albaraneadas (Estado >= 2), como se ha
        /// hecho siempre: lo pendiente se queda en la empresa 1 con su cabecera (el stock y las reservas de hueco viven en la 1)
        /// y se traspasa cuando se sirva. Antes se movían TODAS las líneas y la segunda entrega quedaba en la 3, donde no se
        /// puede albaranear (928217: «sin ubicacion reservada» y luego «Fecha no permitida»).
        /// </summary>
        /// <summary>
        /// 11/11/26 (albaranes 732939 y 732940): la facturación de rutas albaranea en la empresa 1 y prdCrearAlbaránVta deja en
        /// Ubicaciones.EmpresaAlbaranVta = 1. El traspaso movía las líneas y CabAlbaránVta (9-bis) a la espejo, pero no esas
        /// filas: al deshacer el albarán en la 3, prdDeshacerExtractoProducto las busca con EmpresaAlbaranVta = 3, no las
        /// encuentra y deja la reserva (-3) sin devolver → hueco descuadrado en 1 unidad (1.093 filas así desde mayo).
        /// Va DESPUÉS de mover las cabeceras y en la misma transacción: solo toca las filas cuyo albarán ya tiene su cabecera
        /// en la empresa destino y ninguna en la de origen (un número repetido entre empresas no se toca). Ubicaciones.Empresa
        /// no cambia: el stock y los huecos siguen en la empresa 1.
        /// Entra por la línea del pedido (Ubicaciones.NºOrdenVta, que tiene índice): Ubicaciones no tiene índice por albarán y
        /// buscar por AlbaránVta recorrería la tabla entera en cada factura de ruta.
        /// </summary>
        internal const string SQL_MOVER_UBICACIONES_ALBARANES =
            @"UPDATE u
              SET EmpresaAlbaranVta = @EmpresaDestino
              FROM Ubicaciones u
              INNER JOIN LinPedidoVta l ON l.[Nº Orden] = u.NºOrdenVta
              WHERE l.Empresa = @EmpresaDestino
                AND l.Número = @NumeroPedido
                AND l.[Nº Albarán] IS NOT NULL
                AND u.AlbaránVta = l.[Nº Albarán]
                AND u.EmpresaAlbaranVta = @EmpresaOrigen
                AND EXISTS (SELECT 1 FROM CabAlbaránVta c
                            WHERE c.Empresa = @EmpresaDestino AND c.Número = u.AlbaránVta)
                AND NOT EXISTS (SELECT 1 FROM CabAlbaránVta o
                                WHERE o.Empresa = @EmpresaOrigen AND o.Número = u.AlbaránVta)";

        /// <summary>
        /// El orden de las sentencias del traspaso que tocan el albarán: primero las líneas, después las cabeceras (9-bis) y al
        /// final las ubicaciones, que dependen de que la cabecera ya esté en la empresa destino. Lo fija un test.
        /// </summary>
        internal static readonly string[] ORDEN_TRASPASO_ALBARAN = { "LinPedidoVta", "CabAlbaránVta", "Ubicaciones" };

        internal const string SQL_MOVER_LINEAS_ALBARANEADAS =
            @"UPDATE LinPedidoVta
              SET Empresa = @EmpresaDestino
              WHERE Empresa = @EmpresaOrigen
                AND Número = @NumeroPedido
                AND Estado >= 2";

        /// <summary>
        /// Determina si un pedido debe ser traspasado a la empresa espejo.
        ///
        /// CRITERIO ACTUAL:
        /// - Si el campo IVA de la cabecera del pedido es NULL → TRUE (debe traspasarse)
        /// - Si el campo IVA tiene algún valor → FALSE (no debe traspasarse)
        ///
        /// LÓGICA DE NEGOCIO:
        /// Los pedidos con IVA null requieren traspaso a la empresa espejo (3)
        /// antes de ser facturados.
        /// </summary>
        public bool HayQueTraspasar(CabPedidoVta pedido)
        {
            if (pedido == null)
            {
                return false;
            }

            // Si IVA es null o vacío → traspasar
            return VaAEmpresaEspejo(pedido.IVA);
        }

        /// <summary>
        /// ¿El pedido acabará facturando en la empresa espejo? (IVA vacío = traspaso al
        /// facturar). Regla ÚNICA compartida: la validación de NIF de Verifactu (#327) no
        /// aplica a esos pedidos — la espejo factura en serie GB, que no tramita Verifactu
        /// (caso cliente 9093, 22/07/26).
        /// </summary>
        public static bool VaAEmpresaEspejo(string iva)
        {
            return string.IsNullOrWhiteSpace(iva);
        }

        /// <summary>
        /// Ejecuta un procedimiento almacenado usando SqlCommand directamente.
        /// Evita el error UnintentionalCodeFirstException de Entity Framework.
        /// IMPORTANTE: Usa SIEMPRE parámetros para evitar inyección SQL.
        /// </summary>
        private async Task ExecuteStoredProcedureAsync(
            DbConnection connection,
            DbTransaction transaction,
            string procedureName,
            params SqlParameter[] parameters)
        {
            using (var cmd = connection.CreateCommand())
            {
                cmd.Transaction = transaction;
                cmd.CommandText = procedureName;
                cmd.CommandType = CommandType.StoredProcedure;
                cmd.CommandTimeout = 60; // 60 segundos timeout

                if (parameters != null && parameters.Length > 0)
                {
                    foreach (var param in parameters)
                    {
                        _ = cmd.Parameters.Add(param);
                    }
                }

                try
                {
                    _ = await cmd.ExecuteNonQueryAsync();
                }
                catch (SqlException ex)
                {
                    // Re-lanzar con contexto adicional
                    throw new InvalidOperationException(
                        $"Error ejecutando procedimiento '{procedureName}': {ex.Message}", ex);
                }
            }
        }

        /// <summary>
        /// Ejecuta un comando SQL directo usando la conexión y transacción actuales.
        /// Usado para UPDATEs que modifican claves primarias (no permitidos por EF).
        /// </summary>
        private async Task<int> ExecuteSqlCommandAsync(
            DbConnection connection,
            DbTransaction transaction,
            string sqlCommand,
            params SqlParameter[] parameters)
        {
            using (var cmd = connection.CreateCommand())
            {
                cmd.Transaction = transaction;
                cmd.CommandText = sqlCommand;
                cmd.CommandType = CommandType.Text;
                cmd.CommandTimeout = 60;

                if (parameters != null && parameters.Length > 0)
                {
                    foreach (var param in parameters)
                    {
                        _ = cmd.Parameters.Add(param);
                    }
                }

                try
                {
                    return await cmd.ExecuteNonQueryAsync();
                }
                catch (SqlException ex)
                {
                    throw new InvalidOperationException(
                        $"Error ejecutando SQL: {ex.Message}\nSQL: {sqlCommand}", ex);
                }
            }
        }

        /// <summary>
        /// Ejecuta una consulta SQL que devuelve un valor escalar (SELECT COUNT, SUM, etc.).
        /// </summary>
        private async Task<T> ExecuteSqlQueryScalarAsync<T>(
            DbConnection connection,
            DbTransaction transaction,
            string sqlQuery,
            params SqlParameter[] parameters)
        {
            using (var cmd = connection.CreateCommand())
            {
                cmd.Transaction = transaction;
                cmd.CommandText = sqlQuery;
                cmd.CommandType = CommandType.Text;
                cmd.CommandTimeout = 60;

                if (parameters != null && parameters.Length > 0)
                {
                    foreach (var param in parameters)
                    {
                        _ = cmd.Parameters.Add(param);
                    }
                }

                try
                {
                    var result = await cmd.ExecuteScalarAsync();
                    if (result == null || result == DBNull.Value)
                    {
                        return default;
                    }
                    return (T)Convert.ChangeType(result, typeof(T));
                }
                catch (SqlException ex)
                {
                    throw new InvalidOperationException(
                        $"Error ejecutando consulta SQL: {ex.Message}\nSQL: {sqlQuery}", ex);
                }
            }
        }

        /// <summary>
        /// Traspasa un pedido de una empresa a otra.
        ///
        /// PROCESO SEGURO (SIN deshabilitar constraints):
        /// 1. Validar parámetros (pedido no null, empresas no vacías, diferentes)
        /// 2. Verificar que pedido.Empresa == empresaOrigen
        /// 3. Reutilizar conexión del DbContext + transacción:
        ///    a. Copiar cliente con prdCopiarCliente (SqlCommand con parámetros)
        ///    b. Copiar productos con prdCopiarProducto (SqlCommand con parámetros)
        ///    c. Copiar cuentas contables con prdCopiarCuentaContable (SqlCommand con parámetros)
        ///    d. Verificar si existe cabecera en empresa destino
        ///    e. Si NO existe: INSERT cabecera en empresa destino (copia completa)
        ///    f. UPDATE líneas: cambiar Empresa a destino (SQL directo - funciona con albaranadas)
        ///    g. Verificar si quedan líneas en empresa origen
        ///    h. Si NO quedan líneas: DELETE cabecera huérfana de empresa origen, SALVO que tenga prepagos sin facturar
        ///       (Carlos 01/12/26, ReglaTraspasoConPrepagos: se conserva vacía con su prepago, rastro y aviso)
        ///    h. Refrescar objetos en memoria (Detach + Reload)
        ///    i. Recalcular importes con ParámetrosIVA de empresa destino
        ///    j. SaveChanges() para guardar importes recalculados
        ///    k. Commit() - solo si todo salió bien
        ///
        /// VENTAJAS:
        /// - Reutiliza conexión del DbContext (evita inconsistencias)
        /// - Usa parámetros SQL (protección contra inyección)
        /// - Deshabilita temporalmente FK para permitir UPDATE de PK
        /// - UPDATE directo permite cambiar PK sin problemas
        /// - Solo mueve las líneas albaranadas (Estado >= 2); las pendientes se quedan en origen (NestoAPI#733)
        /// - Mantiene el mismo número de pedido
        /// - No hay riesgo de perder datos (UPDATE en lugar de INSERT + DELETE)
        /// - Todo dentro de una transacción - si falla, rollback automático
        /// </summary>
        public async Task<ResultadoTraspasoEmpresa> TraspasarPedidoAEmpresa(CabPedidoVta pedido, string empresaOrigen, string empresaDestino, string usuario)
        {
            var resultado = new ResultadoTraspasoEmpresa();

            // 1. Validaciones de parámetros
            if (pedido == null)
            {
                throw new ArgumentNullException(nameof(pedido));
            }

            if (string.IsNullOrWhiteSpace(empresaOrigen))
            {
                throw new ArgumentException("La empresa de origen no puede ser null o vacía", nameof(empresaOrigen));
            }

            if (string.IsNullOrWhiteSpace(empresaDestino))
            {
                throw new ArgumentException("La empresa de destino no puede ser null o vacía", nameof(empresaDestino));
            }

            if (empresaOrigen.Trim() == empresaDestino.Trim())
            {
                throw new ArgumentException("La empresa de origen y destino deben ser diferentes");
            }

            // 2. Verificar que el pedido pertenece a la empresa origen
            if (pedido.Empresa?.Trim() != empresaOrigen.Trim())
            {
                throw new InvalidOperationException(
                    $"El pedido {pedido.Número} pertenece a la empresa '{pedido.Empresa}', " +
                    $"pero se intentó traspasar desde empresa '{empresaOrigen}'");
            }

            // Guardar datos necesarios antes de iniciar la transacción
            int numeroPedido = pedido.Número;
            string clienteNumero = pedido.Nº_Cliente?.Trim();

            // 3. Reutilizar la conexión del DbContext
            var connection = db.Database.Connection;
            bool connectionWasOpen = connection.State == ConnectionState.Open;

            try
            {
                // Abrir conexión solo si no está abierta
                if (!connectionWasOpen)
                {
                    await connection.OpenAsync();
                }

                // Crear transacción desde el DbContext
                using (var transaction = db.Database.BeginTransaction())
                {
                    try
                    {
                        // 4. Copiar cliente a la empresa destino usando SqlCommand con parámetros
                        // NOTA: prdCopiarCliente NO tiene transacción interna → se revierte con transaction
                        await ExecuteStoredProcedureAsync(
                            connection,
                            transaction.UnderlyingTransaction,
                            "prdCopiarCliente",
                            new SqlParameter("@EmpresaOrigen", SqlDbType.NVarChar, 10) { Value = empresaOrigen.Trim() },
                            new SqlParameter("@EmpresaDestino", SqlDbType.NVarChar, 10) { Value = empresaDestino.Trim() },
                            new SqlParameter("@NumCliente", SqlDbType.NVarChar, 10) { Value = (object)clienteNumero ?? DBNull.Value }
                        );

                        // 5. Copiar productos y cuentas contables del pedido
                        if (pedido.LinPedidoVtas != null && pedido.LinPedidoVtas.Any())
                        {
                            // 5a. Copiar productos únicos (líneas tipo PRODUCTO = 1)
                            // ADVERTENCIA: prdCopiarProducto tiene COMMIT interno
                            // Si el traspaso falla después, los productos quedan copiados (no es crítico)
                            var productosUnicos = pedido.LinPedidoVtas
                                .Where(l => l.TipoLinea == Constantes.TiposLineaVenta.PRODUCTO)
                                .Select(l => l.Producto?.Trim())
                                .Where(p => !string.IsNullOrEmpty(p))
                                .Distinct()
                                .ToList();

                            foreach (var producto in productosUnicos)
                            {
                                await ExecuteStoredProcedureAsync(
                                    connection,
                                    transaction.UnderlyingTransaction,
                                    "prdCopiarProducto",
                                    new SqlParameter("@EmpresaOrigen", SqlDbType.NVarChar, 10) { Value = empresaOrigen.Trim() },
                                    new SqlParameter("@EmpresaDestino", SqlDbType.NVarChar, 10) { Value = empresaDestino.Trim() },
                                    new SqlParameter("@NumProducto", SqlDbType.NVarChar, 20) { Value = producto }
                                );
                            }

                            // 5b. Copiar cuentas contables únicas (líneas tipo CUENTA_CONTABLE = 2)
                            // NOTA: prdCopiarCuentaContable NO tiene transacción interna → se revierte con transaction
                            var cuentasContablesUnicas = pedido.LinPedidoVtas
                                .Where(l => l.TipoLinea == Constantes.TiposLineaVenta.CUENTA_CONTABLE)
                                .Select(l => l.Producto?.Trim())
                                .Where(c => !string.IsNullOrEmpty(c))
                                .Distinct()
                                .ToList();

                            foreach (var cuenta in cuentasContablesUnicas)
                            {
                                await ExecuteStoredProcedureAsync(
                                    connection,
                                    transaction.UnderlyingTransaction,
                                    "prdCopiarCuentaContable",
                                    new SqlParameter("@EmpresaOrigen", SqlDbType.NVarChar, 10) { Value = empresaOrigen.Trim() },
                                    new SqlParameter("@EmpresaDestino", SqlDbType.NVarChar, 10) { Value = empresaDestino.Trim() },
                                    new SqlParameter("@NumCuenta", SqlDbType.NVarChar, 20) { Value = cuenta }
                                );
                            }
                        }

                        // 6. Verificar si ya existe la cabecera en empresa destino
                        System.Diagnostics.Debug.WriteLine($"  → Verificando si existe cabecera en empresa destino");

                        var existeCabeceraDestino = await ExecuteSqlQueryScalarAsync<int>(
                            connection,
                            transaction.UnderlyingTransaction,
                            @"SELECT COUNT(*)
                              FROM CabPedidoVta
                              WHERE Empresa = @EmpresaDestino
                                AND Número = @NumeroPedido",
                            new SqlParameter("@EmpresaDestino", SqlDbType.NVarChar, 10) { Value = empresaDestino.Trim() },
                            new SqlParameter("@NumeroPedido", SqlDbType.Int) { Value = numeroPedido }
                        );

                        if (existeCabeceraDestino == 0)
                        {
                            // 7. Leer parámetros para la cabecera en empresa destino
                            // IMPORTANTE: Usamos el USUARIO AUTENTICADO (el que ejecuta), NO el pedido.Usuario
                            // Razón: El usuario autenticado tiene los parámetros de facturación correctos
                            System.Diagnostics.Debug.WriteLine($"  → Leyendo parámetros para empresa destino");

                            string serieFacturacion = null;

                            if (!string.IsNullOrEmpty(usuario))
                            {
                                // Método centralizado: extrae usuario sin dominio y busca en ParametrosUsuario
                                serieFacturacion = Controllers.ParametrosUsuarioController.LeerParametro(
                                    empresaDestino.Trim(),
                                    usuario.Trim(),
                                    "SerieFacturacionDefecto"
                                );
                            }

                            // Si no se encuentra el parámetro o el usuario es null, mantener la serie original
                            if (string.IsNullOrEmpty(serieFacturacion))
                            {
                                System.Diagnostics.Debug.WriteLine($"  ⚠ No se encontró SerieFacturacionDefecto para usuario '{usuario}' en empresa {empresaDestino}, se mantendrá la serie original");
                            }
                            else
                            {
                                System.Diagnostics.Debug.WriteLine($"  ✓ Serie para facturación: {serieFacturacion}");
                            }

                            // 8. Copiar cabecera a empresa destino usando INSERT
                            System.Diagnostics.Debug.WriteLine($"  → Copiando cabecera a empresa destino con INSERT");

                            // NestoAPI#482: el espejo copia también ModoServicio; sin él, un pedido en modo 3 o 4
                            // llegaba al espejo como NULL y se servía por ServirJunto (= según entre).
                            string sqlInsert = string.IsNullOrEmpty(serieFacturacion)
                                ? @"INSERT INTO CabPedidoVta (
                                      Empresa, Número, [Nº Cliente], Contacto, Fecha, [Forma Pago], PlazosPago, [Primer Vencimiento],
                                      IVA, Vendedor, Comentarios, ComentarioPicking, [Periodo Facturacion], Ruta, Serie, CCC, Origen,
                                      Agrupada, MotivoDevolución, ContactoCobro, NoComisiona, NotaEntrega, vtoBuenoPlazosPago,
                                      Operador, FijarPrimerVto, MantenerJunto, ServirJunto, ModoServicio, Usuario, [Fecha Modificación], SuPedido
                                    )
                                    SELECT
                                      @EmpresaDestino, Número, [Nº Cliente], Contacto, Fecha, [Forma Pago], PlazosPago, [Primer Vencimiento],
                                      @IVA, Vendedor, Comentarios, ComentarioPicking, [Periodo Facturacion], Ruta, Serie, CCC, Origen,
                                      Agrupada, MotivoDevolución, ContactoCobro, NoComisiona, NotaEntrega, vtoBuenoPlazosPago,
                                      Operador, FijarPrimerVto, MantenerJunto, ServirJunto, ModoServicio, Usuario, [Fecha Modificación], SuPedido
                                    FROM CabPedidoVta
                                    WHERE Empresa = @EmpresaOrigen
                                      AND Número = @NumeroPedido"
                                : @"INSERT INTO CabPedidoVta (
                                      Empresa, Número, [Nº Cliente], Contacto, Fecha, [Forma Pago], PlazosPago, [Primer Vencimiento],
                                      IVA, Vendedor, Comentarios, ComentarioPicking, [Periodo Facturacion], Ruta, Serie, CCC, Origen,
                                      Agrupada, MotivoDevolución, ContactoCobro, NoComisiona, NotaEntrega, vtoBuenoPlazosPago,
                                      Operador, FijarPrimerVto, MantenerJunto, ServirJunto, ModoServicio, Usuario, [Fecha Modificación], SuPedido
                                    )
                                    SELECT
                                      @EmpresaDestino, Número, [Nº Cliente], Contacto, Fecha, [Forma Pago], PlazosPago, [Primer Vencimiento],
                                      @IVA, Vendedor, Comentarios, ComentarioPicking, [Periodo Facturacion], Ruta, @Serie, CCC, Origen,
                                      Agrupada, MotivoDevolución, ContactoCobro, NoComisiona, NotaEntrega, vtoBuenoPlazosPago,
                                      Operador, FijarPrimerVto, MantenerJunto, ServirJunto, ModoServicio, Usuario, [Fecha Modificación], SuPedido
                                    FROM CabPedidoVta
                                    WHERE Empresa = @EmpresaOrigen
                                      AND Número = @NumeroPedido";

                            var parametrosInsert = new List<SqlParameter>
                            {
                                new SqlParameter("@EmpresaOrigen", SqlDbType.NVarChar, 10) { Value = empresaOrigen.Trim() },
                                new SqlParameter("@EmpresaDestino", SqlDbType.NVarChar, 10) { Value = empresaDestino.Trim() },
                                new SqlParameter("@NumeroPedido", SqlDbType.Int) { Value = numeroPedido },
                                new SqlParameter("@IVA", SqlDbType.NVarChar, 10) { Value = Constantes.Empresas.IVA_POR_DEFECTO }
                            };

                            if (!string.IsNullOrEmpty(serieFacturacion))
                            {
                                parametrosInsert.Add(new SqlParameter("@Serie", SqlDbType.NVarChar, 10) { Value = serieFacturacion.Trim() });
                            }

                            _ = await ExecuteSqlCommandAsync(
                                connection,
                                transaction.UnderlyingTransaction,
                                sqlInsert,
                                parametrosInsert.ToArray()
                            );

                            System.Diagnostics.Debug.WriteLine($"  ✓ Cabecera copiada a empresa destino");
                        }
                        else
                        {
                            System.Diagnostics.Debug.WriteLine($"  ✓ Cabecera ya existe en empresa destino");
                        }

                        // 9. Actualizar Empresa en líneas del pedido
                        System.Diagnostics.Debug.WriteLine($"  → Moviendo líneas a empresa destino: {empresaOrigen} → {empresaDestino}");

                        int lineasMovidas = await ExecuteSqlCommandAsync(
                            connection,
                            transaction.UnderlyingTransaction,
                            SQL_MOVER_LINEAS_ALBARANEADAS,
                            new SqlParameter("@EmpresaOrigen", SqlDbType.NVarChar, 10) { Value = empresaOrigen.Trim() },
                            new SqlParameter("@EmpresaDestino", SqlDbType.NVarChar, 10) { Value = empresaDestino.Trim() },
                            new SqlParameter("@NumeroPedido", SqlDbType.Int) { Value = numeroPedido }
                        );

                        System.Diagnostics.Debug.WriteLine($"  ✓ {lineasMovidas} líneas movidas a empresa destino");

                        // 9-bis (NestoAPI#318): mover TAMBIÉN las cabeceras de albarán de las líneas
                        // traspasadas. El UPDATE de arriba mueve las líneas albaranadas (Estado >= 2)
                        // con su [Nº Albarán], pero CabAlbaránVta se quedaba en la empresa origen:
                        // albarán "partido" entre empresas (caso real: albarán 725848 del pedido
                        // 922531, 17/07/26; 763 huérfanos históricos, 543 solo en 2026 desde que la
                        // facturación de rutas albaranea antes de traspasar). El contador de albaranes
                        // es GLOBAL (ContadoresGlobales.Albaranes), así que el número no puede chocar
                        // con futuros albaranes del destino; la guarda cubre los duplicados legacy
                        // (302 números repetidos entre empresas, anteriores a esta corrección).
                        var albaranesEnConflicto = await ExecuteSqlQueryScalarAsync<int>(
                            connection,
                            transaction.UnderlyingTransaction,
                            @"SELECT COUNT(*)
                              FROM CabAlbaránVta c
                              WHERE c.Empresa = @EmpresaDestino
                                AND c.Número IN (SELECT DISTINCT l.[Nº Albarán]
                                                 FROM LinPedidoVta l
                                                 WHERE l.Empresa = @EmpresaDestino
                                                   AND l.Número = @NumeroPedido
                                                   AND l.[Nº Albarán] IS NOT NULL)
                                AND EXISTS (SELECT 1 FROM CabAlbaránVta o
                                            WHERE o.Empresa = @EmpresaOrigen AND o.Número = c.Número)",
                            new SqlParameter("@EmpresaOrigen", SqlDbType.NVarChar, 10) { Value = empresaOrigen.Trim() },
                            new SqlParameter("@EmpresaDestino", SqlDbType.NVarChar, 10) { Value = empresaDestino.Trim() },
                            new SqlParameter("@NumeroPedido", SqlDbType.Int) { Value = numeroPedido }
                        );

                        if (albaranesEnConflicto > 0)
                        {
                            throw new InvalidOperationException(
                                $"El pedido {numeroPedido} tiene un albarán cuyo número ya existe en la empresa " +
                                $"{empresaDestino.Trim()}: no se puede traspasar sin partir el albarán entre empresas. " +
                                "Revisar los números de albarán duplicados entre empresas (NestoAPI#318).");
                        }

                        // Solo se mueve la cabecera si ninguna OTRA línea de la empresa origen sigue
                        // referenciando ese albarán (un albarán compartido con otro pedido no se puede
                        // partir; con el flujo actual —un albarán por pedido— no debería ocurrir).
                        int albaranesMovidos = await ExecuteSqlCommandAsync(
                            connection,
                            transaction.UnderlyingTransaction,
                            @"UPDATE CabAlbaránVta
                              SET Empresa = @EmpresaDestino
                              WHERE Empresa = @EmpresaOrigen
                                AND Número IN (SELECT DISTINCT l.[Nº Albarán]
                                               FROM LinPedidoVta l
                                               WHERE l.Empresa = @EmpresaDestino
                                                 AND l.Número = @NumeroPedido
                                                 AND l.[Nº Albarán] IS NOT NULL)
                                AND NOT EXISTS (SELECT 1 FROM LinPedidoVta lo
                                                WHERE lo.Empresa = @EmpresaOrigen
                                                  AND lo.[Nº Albarán] = CabAlbaránVta.Número)",
                            new SqlParameter("@EmpresaOrigen", SqlDbType.NVarChar, 10) { Value = empresaOrigen.Trim() },
                            new SqlParameter("@EmpresaDestino", SqlDbType.NVarChar, 10) { Value = empresaDestino.Trim() },
                            new SqlParameter("@NumeroPedido", SqlDbType.Int) { Value = numeroPedido }
                        );

                        System.Diagnostics.Debug.WriteLine($"  ✓ {albaranesMovidos} cabecera(s) de albarán movida(s) a empresa destino");

                        // 9-ter (11/11/26): las ubicaciones consumidas por esos albaranes pasan a apuntar a la empresa
                        // destino, igual que su cabecera. Ver SQL_MOVER_UBICACIONES_ALBARANES.
                        int ubicacionesMovidas = await ExecuteSqlCommandAsync(
                            connection,
                            transaction.UnderlyingTransaction,
                            SQL_MOVER_UBICACIONES_ALBARANES,
                            new SqlParameter("@EmpresaOrigen", SqlDbType.NVarChar, 10) { Value = empresaOrigen.Trim() },
                            new SqlParameter("@EmpresaDestino", SqlDbType.NVarChar, 10) { Value = empresaDestino.Trim() },
                            new SqlParameter("@NumeroPedido", SqlDbType.Int) { Value = numeroPedido }
                        );

                        System.Diagnostics.Debug.WriteLine($"  ✓ {ubicacionesMovidas} ubicación(es) de albarán pasadas a empresa destino");

                        // 10. Verificar si quedan líneas en empresa origen y eliminar cabecera huérfana si no quedan
                        if (lineasMovidas > 0)
                        {
                            System.Diagnostics.Debug.WriteLine($"  → Verificando si quedan líneas en empresa origen");

                            var lineasRestantesOrigen = await ExecuteSqlQueryScalarAsync<int>(
                                connection,
                                transaction.UnderlyingTransaction,
                                @"SELECT COUNT(*)
                                  FROM LinPedidoVta
                                  WHERE Empresa = @EmpresaOrigen
                                    AND Número = @NumeroPedido",
                                new SqlParameter("@EmpresaOrigen", SqlDbType.NVarChar, 10) { Value = empresaOrigen.Trim() },
                                new SqlParameter("@NumeroPedido", SqlDbType.Int) { Value = numeroPedido }
                            );

                            // Carlos 01/12/26: la cabecera con prepagos sin facturar NO se borra (la cascada de la FK se los llevaba
                            // sin rastro). Se queda vacía con su prepago, con rastro en Modificaciones y aviso a quien traspasa; el
                            // vigilante de huérfanos la saca al día siguiente. Ver ReglaTraspasoConPrepagos.
                            List<PrepagoPendientePedido> prepagosOrigen = lineasRestantesOrigen == 0
                                ? await LeerPrepagosPendientesAsync(connection, transaction.UnderlyingTransaction, empresaOrigen.Trim(), numeroPedido)
                                : new List<PrepagoPendientePedido>();
                            // Carlos 14/12/26: tampoco con un enlace de pago pendiente o cobrado (la lectura de siempre, con el contexto y la
                            // transacción del traspaso). Si no se pueden leer, la cabecera se conserva: vacía no hace daño; borrada, sí.
                            bool enlacesLeidos = true;
                            List<EnlacePagoPedido> enlacesOrigen = new List<EnlacePagoPedido>();
                            if (lineasRestantesOrigen == 0)
                            {
                                try
                                {
                                    enlacesOrigen = LectorEnlacesPagoPedido.Leer(db, empresaOrigen.Trim(), numeroPedido);
                                }
                                catch (Exception exEnlaces)
                                {
                                    enlacesLeidos = false;
                                    ElmahHelper.Log(new Exception($"[Traspaso a la empresa espejo] No se han podido leer los enlaces de pago del pedido {numeroPedido}: " +
                                        $"la cabecera vacía se conserva. {exEnlaces.Message}", exEnlaces), "Sistema (traspaso)");
                                }
                            }

                            if (lineasRestantesOrigen == 0 && !enlacesLeidos)
                            {
                                System.Diagnostics.Debug.WriteLine($"  ⚠ Cabecera de origen sin líneas y sin poder leer sus enlaces de pago: se conserva");
                            }
                            else if (lineasRestantesOrigen == 0 && !ReglaTraspasoConPrepagos.SePuedeBorrarLaCabecera(lineasRestantesOrigen, prepagosOrigen, enlacesOrigen))
                            {
                                string usuarioRastro = UsuarioAuditoriaHelper.ParaAuditoria(usuario);
                                foreach (PrepagoPendientePedido prepago in ReglaTraspasoConPrepagos.PrepagosPendientes(prepagosOrigen))
                                {
                                    _ = await ExecuteSqlCommandAsync(
                                        connection,
                                        transaction.UnderlyingTransaction,
                                        TrasladoPrepagos.SQL_RASTRO,
                                        new SqlParameter("@tabla", ReglaPrepagosSiguenLineas.TABLA_RASTRO),
                                        new SqlParameter("@anterior", ReglaTraspasoConPrepagos.RastroAnterior(prepago)),
                                        new SqlParameter("@nuevo", ReglaTraspasoConPrepagos.RastroNuevo(numeroPedido, empresaDestino)),
                                        new SqlParameter("@usuario", (object)usuarioRastro ?? DBNull.Value)
                                    );
                                }
                                foreach (EnlacePagoPedido enlace in ReglaTraspasoConPrepagos.EnlacesQueRetienen(enlacesOrigen))
                                {
                                    _ = await ExecuteSqlCommandAsync(
                                        connection,
                                        transaction.UnderlyingTransaction,
                                        TrasladoPrepagos.SQL_RASTRO,
                                        new SqlParameter("@tabla", ReglaEnlacesSiguenLineas.TABLA_RASTRO),
                                        new SqlParameter("@anterior", ReglaTraspasoConPrepagos.RastroAnteriorEnlace(enlace, empresaOrigen, numeroPedido)),
                                        new SqlParameter("@nuevo", ReglaTraspasoConPrepagos.RastroNuevoEnlace(numeroPedido, empresaDestino)),
                                        new SqlParameter("@usuario", (object)usuarioRastro ?? DBNull.Value)
                                    );
                                }
                                resultado.Avisos.Add(ReglaTraspasoConPrepagos.Aviso(numeroPedido, prepagosOrigen, enlacesOrigen));
                                System.Diagnostics.Debug.WriteLine($"  ⚠ Cabecera de origen sin líneas pero con prepagos sin facturar o enlaces de pago: se conserva");
                            }
                            else if (lineasRestantesOrigen == 0)
                            {
                                System.Diagnostics.Debug.WriteLine($"  → Eliminando cabecera huérfana de empresa origen");

                                _ = await ExecuteSqlCommandAsync(
                                    connection,
                                    transaction.UnderlyingTransaction,
                                    @"DELETE FROM CabPedidoVta
                                      WHERE Empresa = @EmpresaOrigen
                                        AND Número = @NumeroPedido",
                                    new SqlParameter("@EmpresaOrigen", SqlDbType.NVarChar, 10) { Value = empresaOrigen.Trim() },
                                    new SqlParameter("@NumeroPedido", SqlDbType.Int) { Value = numeroPedido }
                                );

                                System.Diagnostics.Debug.WriteLine($"  ✓ Cabecera huérfana eliminada de empresa origen");
                            }
                            else
                            {
                                System.Diagnostics.Debug.WriteLine($"  ✓ Quedan {lineasRestantesOrigen} líneas en empresa origen, cabecera mantenida");
                            }
                        }
                        else
                        {
                            System.Diagnostics.Debug.WriteLine($"  ⚠ Cabecera sin líneas - mantenida para no perder datos");
                        }

                        // 11. Refrescar el objeto pedido en memoria para que EF vea los cambios
                        // IMPORTANTE: Necesitamos que EF "olvide" el objeto viejo y cargue el nuevo
                        // porque cambiamos la PK con SQL directo
                        System.Diagnostics.Debug.WriteLine($"  → Refrescando objeto pedido en memoria");

                        db.Entry(pedido).State = EntityState.Detached;

                        var pedidoActualizado = await db.CabPedidoVtas
                            .Include(p => p.LinPedidoVtas)
                            .FirstOrDefaultAsync(p =>
                                p.Empresa == empresaDestino.Trim() &&
                                p.Número == numeroPedido);

                        if (pedidoActualizado == null)
                        {
                            throw new InvalidOperationException(
                                $"No se pudo recargar el pedido {numeroPedido} después del traspaso a empresa {empresaDestino}");
                        }

                        System.Diagnostics.Debug.WriteLine($"  ✓ Pedido recargado desde BD con empresa {empresaDestino}");

                        // 12. Recalcular importes con ParámetrosIVA de empresa destino
                        // IMPORTANTE: Ahora trabajamos con el pedido recargado
                        System.Diagnostics.Debug.WriteLine($"  → Recalculando importes con ParámetrosIVA de empresa {empresaDestino}");

                        var gestorPedidos = new GestorPedidosVenta(servicioPedidos);
                        gestorPedidos.RecalcularImportesLineasPedido(pedidoActualizado);

                        System.Diagnostics.Debug.WriteLine($"  ✓ Importes recalculados");

                        // 13. Guardar los importes recalculados (UPDATE normal de EF)
                        System.Diagnostics.Debug.WriteLine($"  → Guardando importes recalculados");
                        _ = await db.SaveChangesAsync();

                        // 14. Commit de la transacción
                        System.Diagnostics.Debug.WriteLine($"  → Commit de transacción");
                        transaction.Commit();

                        System.Diagnostics.Debug.WriteLine($"  ✓✓✓ Traspaso completado exitosamente ✓✓✓");
                    }
                    catch (Exception ex)
                    {
                        // Rollback en caso de error con protección contra conexión cerrada
                        System.Diagnostics.Debug.WriteLine($"  ❌ ERROR en traspaso: {ex.Message}");

                        try
                        {
                            if (transaction != null)
                            {
                                System.Diagnostics.Debug.WriteLine($"  → Ejecutando Rollback de transacción");
                                transaction.Rollback();
                                System.Diagnostics.Debug.WriteLine($"  ✓ Rollback completado");
                            }
                        }
                        catch (Exception rollbackEx)
                        {
                            // Si falla el Rollback (por conexión cerrada, etc.), loggear pero no re-lanzar
                            // La excepción original del traspaso es más importante
                            System.Diagnostics.Debug.WriteLine($"  ⚠ ERROR en Rollback (no crítico): {rollbackEx.Message}");
                        }

                        // Re-lanzar la excepción ORIGINAL del traspaso
                        throw;
                    }
                }
            }
            finally
            {
                // Solo cerrar la conexión si nosotros la abrimos
                if (!connectionWasOpen && connection.State == ConnectionState.Open)
                {
                    connection.Close();
                }
            }

            // IMPORTANTE: El objeto 'pedido' que se pasó como parámetro quedó Detached
            // El caller debe recargar el pedido desde la BD si necesita trabajar con él
            // O alternativamente, podríamos retornar el pedidoActualizado, pero eso
            // cambiaría la firma del método (void → Task<CabPedidoVta>)
            System.Diagnostics.Debug.WriteLine($"NOTA: El pedido {numeroPedido} fue traspasado a empresa {empresaDestino}. El objeto parámetro quedó Detached.");
            return resultado;
        }

        /// <summary>
        /// Los prepagos sin facturar del pedido de origen (la consulta de la medida 1, <see cref="TrasladoPrepagos"/>), en la conexión y
        /// la transacción del traspaso.
        /// </summary>
        private static async Task<List<PrepagoPendientePedido>> LeerPrepagosPendientesAsync(
            DbConnection connection, DbTransaction transaction, string empresa, int pedido)
        {
            var prepagos = new List<PrepagoPendientePedido>();
            using (var cmd = connection.CreateCommand())
            {
                cmd.Transaction = transaction;
                cmd.CommandText = TrasladoPrepagos.SQL_PREPAGOS_PENDIENTES;
                cmd.CommandType = CommandType.Text;
                cmd.CommandTimeout = 60;
                _ = cmd.Parameters.Add(new SqlParameter("@empresa", SqlDbType.NVarChar, 10) { Value = empresa });
                _ = cmd.Parameters.Add(new SqlParameter("@pedido", SqlDbType.Int) { Value = pedido });
                using (var reader = await cmd.ExecuteReaderAsync())
                {
                    while (await reader.ReadAsync())
                    {
                        prepagos.Add(new PrepagoPendientePedido
                        {
                            Id = Convert.ToInt32(reader["Id"]),
                            Empresa = reader["Empresa"] as string,
                            Pedido = Convert.ToInt32(reader["Pedido"]),
                            Importe = Convert.ToDecimal(reader["Importe"]),
                            Factura = reader["Factura"] as string,
                            CuentaContable = reader["CuentaContable"] as string,
                            ConceptoAdicional = reader["ConceptoAdicional"] as string
                        });
                    }
                }
            }
            return prepagos;
        }
    }
}
