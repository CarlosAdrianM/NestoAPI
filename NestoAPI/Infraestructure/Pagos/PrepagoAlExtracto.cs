using NestoAPI.Infraestructure.Contabilidad;
using NestoAPI.Infraestructure.PedidosVenta;
using NestoAPI.Models;
using NestoAPI.Models.PedidosVenta;
using System;
using System.Collections.Generic;
using System.Data.SqlClient;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.Pagos
{
    // Prepagos (Carlos, Dirección, 21/12/26): «Pasar al extracto». Un prepago sin facturar de un pedido que tarda en salir se
    // contabiliza YA como un cobro a cuenta del cliente (como si se hubiese cobrado por las cajas) y se quita del pedido, para cuadrar el
    // banco sin esperar a la factura (caso 930634, más de un mes). El cobro queda NOMBRANDO a su pedido («S/Pago pedido N …», Nº
    // Documento = N), la misma convención del reembolso de las agencias, que ClasificadorSaldoAFavor reconoce como saldo reservado a ese
    // pedido: el picking lo sigue viendo pagado y no se gasta en otro pedido del cliente.

    /// <summary>Lo que hace falta de un prepago, su pedido y su cuenta para pasarlo al extracto (UNA lectura).</summary>
    public class PrepagoAlExtractoLeido
    {
        public int Id { get; set; }
        public string Empresa { get; set; }
        public int Pedido { get; set; }
        public decimal Importe { get; set; }
        public string Factura { get; set; }
        public string CuentaContable { get; set; }
        public string ConceptoAdicional { get; set; }
        public DateTime? FechaCobro { get; set; }
        public string Origen { get; set; }
        public bool PedidoExiste { get; set; }
        public string Cliente { get; set; }
        public string Contacto { get; set; }
        public string Vendedor { get; set; }
        public string Ruta { get; set; }
        public string FormaPagoPedido { get; set; }
        /// <summary>De la primera línea del pedido (null si no tiene ninguna).</summary>
        public string Delegacion { get; set; }
        public string FormaVenta { get; set; }
        public bool CuentaExiste { get; set; }
        public short? CuentaEstado { get; set; }
        public string CuentaNombre { get; set; }
    }

    public class PeticionPrepagoAlExtractoDTO
    {
        /// <summary>True (por defecto, también sin cuerpo) = solo dice lo que haría, sin escribir nada.</summary>
        public bool? Ensayo { get; set; }
    }

    public class LineaAsientoPrepagoDTO
    {
        public string TipoCuenta { get; set; }
        public string Cuenta { get; set; }
        public string Contacto { get; set; }
        public string Concepto { get; set; }
        public string Documento { get; set; }
        public decimal Debe { get; set; }
        public decimal Haber { get; set; }
    }

    public class ResultadoPrepagoAlExtractoDTO
    {
        public bool Ensayo { get; set; }
        public int PrepagoId { get; set; }
        public string Empresa { get; set; }
        public int Pedido { get; set; }
        public string Cliente { get; set; }
        public string Contacto { get; set; }
        public decimal Importe { get; set; }
        public string CuentaContable { get; set; }
        public string NombreCuenta { get; set; }
        public DateTime Fecha { get; set; }
        public string Diario { get; set; }
        public string Concepto { get; set; }
        public string Documento { get; set; }
        /// <summary>Null en el ensayo.</summary>
        public int? Asiento { get; set; }
        public List<LineaAsientoPrepagoDTO> Lineas { get; set; } = new List<LineaAsientoPrepagoDTO>();
        public List<string> Avisos { get; set; } = new List<string>();
        /// <summary>La frase para el diálogo de confirmación (ensayo) o la del resultado (real).</summary>
        public string Mensaje { get; set; }
    }

    /// <summary>Un «no» de negocio con su código HTTP y su código de error (mensaje de usted).</summary>
    public class PrepagoAlExtractoException : Exception
    {
        public HttpStatusCode Estado { get; }
        public string Codigo { get; }

        public PrepagoAlExtractoException(HttpStatusCode estado, string codigo, string mensaje) : base(mensaje)
        {
            Estado = estado;
            Codigo = codigo;
        }
    }

    /// <summary>LA REGLA (pura) de «Pasar al extracto».</summary>
    public static class ReglaPrepagoAlExtracto
    {
        /// <summary>
        /// El diario de los cobros con tarjeta (ServicioPagos, EnlaceEfectoLiquidado): ya existe en dbo.Diarios y se contabiliza en el
        /// acto, así que nunca tiene líneas ajenas esperando. Aun así, si las tiene, no se contabiliza (se llevaría las ajenas): 409.
        /// </summary>
        public const string DIARIO = "_CobrosTPV";
        public const int LONGITUD_CONCEPTO = 50;

        public const string CODIGO_NO_EXISTE = "PREPAGO_NO_EXISTE";
        public const string CODIGO_FACTURADO = "PREPAGO_FACTURADO";
        public const string CODIGO_IMPORTE_CERO = "PREPAGO_IMPORTE_CERO";
        public const string CODIGO_PEDIDO_NO_EXISTE = "PEDIDO_NO_EXISTE";
        public const string CODIGO_PEDIDO_SIN_LINEAS = "PEDIDO_SIN_LINEAS";
        public const string CODIGO_SIN_CUENTA = "PREPAGO_SIN_CUENTA";
        public const string CODIGO_CUENTA_ANULADA = "PREPAGO_CUENTA_ANULADA";
        public const string CODIGO_DIARIO_OCUPADO = "DIARIO_CON_LINEAS_PENDIENTES";

        public const string MENSAJE_SIN_PERMISO = "Solo Administración, Dirección o Informática pueden pasar un prepago al extracto del cliente.";

        /// <summary>Para el botón de Nesto: sin consultas (con lo que ya trae el pedido) y con el permiso del usuario.</summary>
        public static bool PuedePasar(PrepagoDTO prepago, bool tienePermiso)
            => tienePermiso && prepago != null && prepago.Id.HasValue && prepago.Id.Value > 0
                && string.IsNullOrWhiteSpace(prepago.Factura) && prepago.Importe != 0;

        public static void MarcarPuedePasar(IEnumerable<PrepagoDTO> prepagos, bool tienePermiso)
        {
            foreach (PrepagoDTO prepago in (prepagos ?? Enumerable.Empty<PrepagoDTO>()).Where(p => p != null))
            {
                prepago.PuedePasarAlExtracto = PuedePasar(prepago, tienePermiso);
            }
        }

        /// <summary>El «no» (404/409/400) o null si se puede pasar.</summary>
        public static PrepagoAlExtractoException Motivo(PrepagoAlExtractoLeido p, int id)
        {
            if (p == null)
            {
                return new PrepagoAlExtractoException(HttpStatusCode.NotFound, CODIGO_NO_EXISTE,
                    $"El prepago {id} no existe. Si acaba de pasarlo al extracto, ya está hecho: recargue el pedido.");
            }
            if (!string.IsNullOrWhiteSpace(p.Factura))
            {
                return new PrepagoAlExtractoException(HttpStatusCode.Conflict, CODIGO_FACTURADO,
                    $"El prepago {p.Id} ya está facturado (factura {p.Factura.Trim()}): su cobro ya está contabilizado.");
            }
            if (p.Importe == 0)
            {
                return new PrepagoAlExtractoException(HttpStatusCode.BadRequest, CODIGO_IMPORTE_CERO,
                    $"El prepago {p.Id} es de 0 €: no hay nada que contabilizar.");
            }
            if (!p.PedidoExiste || string.IsNullOrWhiteSpace(p.Cliente))
            {
                return new PrepagoAlExtractoException(HttpStatusCode.NotFound, CODIGO_PEDIDO_NO_EXISTE,
                    $"El pedido {p.Pedido} del prepago {p.Id} no existe: avise a Administración.");
            }
            if (string.IsNullOrWhiteSpace(p.FormaVenta))
            {
                return new PrepagoAlExtractoException(HttpStatusCode.Conflict, CODIGO_PEDIDO_SIN_LINEAS,
                    $"El pedido {p.Pedido} no tiene ninguna línea: no se sabe con qué forma de venta y delegación contabilizar el cobro. " +
                    "Avise a Administración.");
            }
            if (string.IsNullOrWhiteSpace(p.CuentaContable))
            {
                return new PrepagoAlExtractoException(HttpStatusCode.BadRequest, CODIGO_SIN_CUENTA,
                    $"El prepago {p.Id} no tiene cuenta contable: póngasela antes de pasarlo al extracto.");
            }
            if (!p.CuentaExiste || (p.CuentaEstado ?? 0) < Constantes.Cuentas.ESTADO_ACTIVA)
            {
                ResultadoCuentasPrepago cuenta = ReglaCuentaPrepago.Decidir(
                    new[] { new PrepagoDTO { CuentaContable = p.CuentaContable, ConceptoAdicional = p.ConceptoAdicional, Importe = p.Importe } },
                    p.CuentaExiste ? new[] { new CuentaPlanPrepago { Cuenta = p.CuentaContable, Nombre = p.CuentaNombre, Estado = p.CuentaEstado ?? 0 } }
                        : new CuentaPlanPrepago[0],
                    p.Empresa);
                return new PrepagoAlExtractoException(HttpStatusCode.Conflict, CODIGO_CUENTA_ANULADA,
                    cuenta.Motivo ?? $"La cuenta {p.CuentaContable.Trim()} del prepago no existe o está anulada en el plan de cuentas.");
            }
            return null;
        }

        /// <summary>
        /// La fecha del asiento: la del cobro (lo que hay en el banco). Sin fecha de cobro o con una futura, hoy, y se dice. Si el periodo
        /// está cerrado (FechasPermitidas), lo dice prdContabilizar al hacerlo de verdad y no se hace nada.
        /// </summary>
        public static DateTime Fecha(PrepagoAlExtractoLeido p, DateTime hoy, List<string> avisos)
        {
            if (p.FechaCobro.HasValue && p.FechaCobro.Value.Date <= hoy.Date)
            {
                return p.FechaCobro.Value.Date;
            }
            avisos?.Add(p.FechaCobro.HasValue
                ? $"La fecha de cobro del prepago ({p.FechaCobro.Value:dd/MM/yyyy}) es posterior a hoy: se contabiliza con la de hoy."
                : "El prepago no tiene fecha de cobro: se contabiliza con la de hoy. Si el cobro es de otro día, ponga antes su fecha de cobro.");
            return hoy.Date;
        }

        /// <summary>«S/Pago pedido 930634 Transferencia …»: el pedido lo PRIMERO (es el número que reserva el saldo), recortado a 50.</summary>
        public static string Concepto(int pedido, string conceptoAdicional)
        {
            string concepto = $"S/Pago pedido {pedido.ToString(CultureInfo.InvariantCulture)}";
            string adicional = conceptoAdicional?.Trim();
            if (!string.IsNullOrEmpty(adicional))
            {
                concepto += " " + adicional;
            }
            return concepto.Length > LONGITUD_CONCEPTO ? concepto.Substring(0, LONGITUD_CONCEPTO) : concepto;
        }

        public static string Documento(int pedido) => pedido.ToString(CultureInfo.InvariantCulture);

        /// <summary>Tarjeta si el cobro vino de un enlace o de la app; si no, la forma de pago del pedido.</summary>
        public static string FormaPago(PrepagoAlExtractoLeido p)
        {
            string origen = OrigenesPrepago.Normalizar(p.Origen);
            return origen == OrigenesPrepago.ENLACE_TPV || origen == OrigenesPrepago.APP
                ? Constantes.FormasPago.TARJETA
                : (string.IsNullOrWhiteSpace(p.FormaPagoPedido) ? Constantes.FormasPago.TRANSFERENCIA : p.FormaPagoPedido.Trim());
        }

        /// <summary>
        /// El asiento: cliente (pago, Haber = importe) y la cuenta del prepago al Debe, con el pedido como documento. Un importe negativo
        /// (una devolución apuntada como prepago) va al revés.
        /// </summary>
        public static List<PreContabilidad> Lineas(PrepagoAlExtractoLeido p, DateTime fecha, string usuario)
        {
            decimal importe = Math.Abs(p.Importe);
            bool cobro = p.Importe > 0;
            string concepto = Concepto(p.Pedido, p.ConceptoAdicional);
            string documento = Documento(p.Pedido);
            string delegacion = string.IsNullOrWhiteSpace(p.Delegacion) ? "ALG" : p.Delegacion.Trim();
            PreContabilidad Base() => new PreContabilidad
            {
                Empresa = p.Empresa?.Trim(),
                Diario = DIARIO,
                Asiento = 1,
                Asiento_Automático = true,
                Fecha = fecha,
                FechaVto = fecha,
                TipoApunte = Constantes.TiposExtractoCliente.PAGO,
                Concepto = concepto,
                Nº_Documento = documento,
                Delegación = delegacion,
                FormaVenta = p.FormaVenta?.Trim(),
                FormaPago = FormaPago(p),
                Origen = p.Empresa?.Trim(),
                Usuario = usuario,
                Fecha_Modificación = DateTime.Now
            };
            PreContabilidad cliente = Base();
            cliente.TipoCuenta = Constantes.Contabilidad.TiposCuenta.CLIENTE;
            cliente.Nº_Cuenta = p.Cliente?.Trim();
            cliente.Contacto = string.IsNullOrWhiteSpace(p.Contacto) ? "0" : p.Contacto.Trim();
            cliente.Vendedor = p.Vendedor?.Trim();
            cliente.Ruta = p.Ruta?.Trim();
            cliente.Haber = cobro ? importe : 0;
            cliente.Debe = cobro ? 0 : importe;

            PreContabilidad cuenta = Base();
            cuenta.TipoCuenta = Constantes.Contabilidad.TiposCuenta.CUENTA_CONTABLE;
            cuenta.Nº_Cuenta = p.CuentaContable?.Trim();
            cuenta.Debe = cobro ? importe : 0;
            cuenta.Haber = cobro ? 0 : importe;
            return new List<PreContabilidad> { cuenta, cliente };
        }

        public static ResultadoPrepagoAlExtractoDTO Resultado(PrepagoAlExtractoLeido p, DateTime fecha, List<PreContabilidad> lineas, List<string> avisos,
            bool ensayo, int? asiento)
        {
            string importe = p.Importe.ToString("N2", CultureInfo.GetCultureInfo("es-ES"));
            string cuenta = p.CuentaContable?.Trim() + (string.IsNullOrWhiteSpace(p.CuentaNombre) ? string.Empty : $" ({p.CuentaNombre.Trim()})");
            string cliente = p.Cliente?.Trim() + (string.IsNullOrWhiteSpace(p.Contacto) ? string.Empty : $"/{p.Contacto.Trim()}");
            return new ResultadoPrepagoAlExtractoDTO
            {
                Ensayo = ensayo,
                PrepagoId = p.Id,
                Empresa = p.Empresa?.Trim(),
                Pedido = p.Pedido,
                Cliente = p.Cliente?.Trim(),
                Contacto = p.Contacto?.Trim(),
                Importe = p.Importe,
                CuentaContable = p.CuentaContable?.Trim(),
                NombreCuenta = p.CuentaNombre?.Trim(),
                Fecha = fecha,
                Diario = DIARIO,
                Concepto = Concepto(p.Pedido, p.ConceptoAdicional),
                Documento = Documento(p.Pedido),
                Asiento = asiento,
                Avisos = avisos ?? new List<string>(),
                Lineas = lineas.Select(l => new LineaAsientoPrepagoDTO
                {
                    TipoCuenta = l.TipoCuenta,
                    Cuenta = l.Nº_Cuenta,
                    Contacto = l.Contacto,
                    Concepto = l.Concepto,
                    Documento = l.Nº_Documento,
                    Debe = l.Debe,
                    Haber = l.Haber
                }).ToList(),
                Mensaje = ensayo
                    ? $"Se contabilizará un cobro de {importe} € del cliente {cliente} contra la cuenta {cuenta} con fecha {fecha:dd/MM/yyyy} " +
                      $"y se quitará el prepago del pedido {p.Pedido}. El cobro queda reservado a este pedido."
                    : $"Cobro de {importe} € contabilizado en el extracto del cliente {cliente} (asiento {asiento}) y quitado del pedido {p.Pedido}. " +
                      "El cobro queda reservado a este pedido."
            };
        }
    }

    public interface IRepositorioPrepagoAlExtracto
    {
        /// <summary>El prepago con su pedido y su cuenta; null si no existe. Con <paramref name="bloquear"/>, UPDLOCK en la fila del prepago.</summary>
        Task<PrepagoAlExtractoLeido> Leer(int id, bool bloquear);
        /// <summary>Las líneas que hay ya en el diario (con bloqueo, para que nadie meta otras mientras se contabiliza).</summary>
        Task<int> LineasPendientesDiario(string empresa, string diario);
        /// <summary>prdContabilizar en la MISMA transacción; devuelve el asiento (&lt;= 0 = no se ha hecho).</summary>
        Task<int> Contabilizar(List<PreContabilidad> lineas);
        /// <summary>Borra el prepago sin facturar (con el permiso de sesión del disparador si es automático). Devuelve las filas borradas.</summary>
        Task<int> Borrar(int id, bool automatico);
        Task Rastro(string anterior, string nuevo, string usuario);
        /// <summary>Todo o nada: la lectura con bloqueo, el asiento, el borrado y el rastro en UNA transacción.</summary>
        Task<T> TodoONada<T>(string operacion, Func<Task<T>> cuerpo);
    }

    public class ServicioPrepagoAlExtracto
    {
        public const string TABLA_RASTRO = "Prepagos";
        public const string MOTIVO_RASTRO = "PasadoAlExtracto";

        private readonly IRepositorioPrepagoAlExtracto repositorio;
        private readonly Func<DateTime> hoy;

        public ServicioPrepagoAlExtracto(IRepositorioPrepagoAlExtracto repositorio, Func<DateTime> hoy = null)
        {
            this.repositorio = repositorio ?? throw new ArgumentNullException(nameof(repositorio));
            this.hoy = hoy ?? (() => DateTime.Today);
        }

        public async Task<ResultadoPrepagoAlExtractoDTO> Pasar(int id, bool ensayo, string usuario)
        {
            if (ensayo)
            {
                PrepagoAlExtractoLeido leido = await repositorio.Leer(id, false).ConfigureAwait(false);
                PrepagoAlExtractoException no = ReglaPrepagoAlExtracto.Motivo(leido, id);
                if (no != null)
                {
                    throw no;
                }
                var avisos = new List<string>();
                DateTime fecha = ReglaPrepagoAlExtracto.Fecha(leido, hoy(), avisos);
                int pendientes = await repositorio.LineasPendientesDiario(leido.Empresa?.Trim(), ReglaPrepagoAlExtracto.DIARIO).ConfigureAwait(false);
                if (pendientes > 0)
                {
                    avisos.Add(MensajeDiarioOcupado(pendientes));
                }
                if (ReglaPrepagoAutomatico.EsAutomatico(leido.Origen))
                {
                    avisos.Add("Es un cobro automático (" + OrigenesPrepago.Normalizar(leido.Origen) + "): se quita del pedido igualmente, " +
                        "porque su dinero pasa entero al extracto del cliente.");
                }
                return ReglaPrepagoAlExtracto.Resultado(leido, fecha, ReglaPrepagoAlExtracto.Lineas(leido, fecha, usuario), avisos, true, null);
            }

            // Orden dentro de UNA transacción: 1) releer el prepago con UPDLOCK (el segundo clic espera aquí y luego ya no lo encuentra);
            // 2) diario sin líneas ajenas; 3) asiento (prdContabilizar en la misma conexión); 4) borrar el prepago; 5) rastro. Cualquier
            // fallo deshace todo: nunca queda el dinero en el extracto Y en el pedido, ni en ninguno de los dos.
            return await repositorio.TodoONada($"Pasar el prepago {id} al extracto", async () =>
            {
                PrepagoAlExtractoLeido leido = await repositorio.Leer(id, true).ConfigureAwait(false);
                PrepagoAlExtractoException no = ReglaPrepagoAlExtracto.Motivo(leido, id);
                if (no != null)
                {
                    throw no;
                }
                var avisos = new List<string>();
                DateTime fecha = ReglaPrepagoAlExtracto.Fecha(leido, hoy(), avisos);
                int pendientes = await repositorio.LineasPendientesDiario(leido.Empresa?.Trim(), ReglaPrepagoAlExtracto.DIARIO).ConfigureAwait(false);
                if (pendientes > 0)
                {
                    throw new PrepagoAlExtractoException(HttpStatusCode.Conflict, ReglaPrepagoAlExtracto.CODIGO_DIARIO_OCUPADO, MensajeDiarioOcupado(pendientes));
                }
                List<PreContabilidad> lineas = ReglaPrepagoAlExtracto.Lineas(leido, fecha, usuario);
                int asiento = await repositorio.Contabilizar(lineas).ConfigureAwait(false);
                if (asiento <= 0)
                {
                    throw new InvalidOperationException($"prdContabilizar no ha dado asiento ({asiento}) para el prepago {id} del pedido {leido.Pedido}.");
                }
                int borrados = await repositorio.Borrar(id, ReglaPrepagoAutomatico.EsAutomatico(leido.Origen)).ConfigureAwait(false);
                if (borrados != 1)
                {
                    throw new InvalidOperationException($"Se esperaba borrar el prepago {id} sin facturar y se han borrado {borrados} filas.");
                }
                string anterior = string.Format(CultureInfo.InvariantCulture, "Id:{0}, empresa {1}, pedido {2}, importe {3:0.00}, cuenta {4}, concepto {5}, origen {6}, fecha cobro {7}",
                    leido.Id, leido.Empresa?.Trim(), leido.Pedido, leido.Importe, leido.CuentaContable?.Trim(), leido.ConceptoAdicional?.Trim(),
                    leido.Origen?.Trim() ?? "a mano", leido.FechaCobro?.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture) ?? "sin fecha");
                string nuevo = string.Format(CultureInfo.InvariantCulture, "{0}: asiento {1} del {2:dd/MM/yyyy} en {3}, cliente {4}/{5}, «{6}»",
                    MOTIVO_RASTRO, asiento, fecha, ReglaPrepagoAlExtracto.DIARIO, leido.Cliente?.Trim(), leido.Contacto?.Trim(),
                    ReglaPrepagoAlExtracto.Concepto(leido.Pedido, leido.ConceptoAdicional));
                await repositorio.Rastro(anterior, nuevo, usuario).ConfigureAwait(false);
                return ReglaPrepagoAlExtracto.Resultado(leido, fecha, lineas, avisos, false, asiento);
            }).ConfigureAwait(false);
        }

        internal static string MensajeDiarioOcupado(int pendientes)
            => $"El diario {ReglaPrepagoAlExtracto.DIARIO} tiene {pendientes} línea(s) pendientes de contabilizar de otro cobro: " +
               "no se puede contabilizar este ahora (se las llevaría). Inténtelo en unos minutos y, si sigue, avise a Informática.";
    }

    /// <summary>La de verdad: todo con el MISMO contexto, dentro de <see cref="UnidadDeTrabajo.TodoONadaAsync{T}"/>.</summary>
    public class RepositorioPrepagoAlExtractoSql : IRepositorioPrepagoAlExtracto
    {
        internal const string SQL_LEER = @"
SELECT p.Id, p.Empresa, p.Pedido, p.Importe, p.Factura, p.CuentaContable, p.ConceptoAdicional, {0} AS FechaCobro, {1} AS Origen,
    CAST(CASE WHEN c.[Número] IS NULL THEN 0 ELSE 1 END AS bit) AS PedidoExiste,
    c.[Nº Cliente] AS Cliente, c.Contacto, c.Vendedor, c.Ruta, c.[Forma Pago] AS FormaPagoPedido,
    l.[Delegación] AS Delegacion, l.[Forma Venta] AS FormaVenta,
    CAST(CASE WHEN pc.[Nº Cuenta] IS NULL THEN 0 ELSE 1 END AS bit) AS CuentaExiste, pc.Estado AS CuentaEstado, pc.Concepto AS CuentaNombre
FROM dbo.Prepagos p {2}
LEFT JOIN dbo.CabPedidoVta c ON c.Empresa = p.Empresa AND c.[Número] = p.Pedido
OUTER APPLY (SELECT TOP 1 x.[Delegación], x.[Forma Venta] FROM dbo.LinPedidoVta x
             WHERE x.Empresa = p.Empresa AND x.[Número] = p.Pedido ORDER BY x.[Nº Orden]) l
LEFT JOIN dbo.PlanCuentas pc ON pc.Empresa = p.Empresa AND pc.[Nº Cuenta] = p.CuentaContable
WHERE p.Id = @id";

        internal const string SQL_PENDIENTES_DIARIO =
            "SELECT COUNT(*) FROM dbo.PreContabilidad WITH (UPDLOCK, HOLDLOCK) WHERE Empresa = @empresa AND Diario = @diario";

        internal const string SQL_BORRAR = "DELETE FROM dbo.Prepagos WHERE Id = @id AND Factura IS NULL";

        internal const string SQL_RASTRO = "INSERT INTO dbo.Modificaciones (Tabla, Anterior, Nuevo, Usuario) VALUES (@Tabla, @Anterior, @Nuevo, @Usuario)";

        private readonly NVEntities db;
        private readonly IContabilidadService contabilidad;

        public RepositorioPrepagoAlExtractoSql(NVEntities db, IContabilidadService contabilidad = null)
        {
            this.db = db;
            this.contabilidad = contabilidad ?? new ContabilidadService();
        }

        internal static string Sql(bool conFechaCobro, bool conOrigen, bool bloquear)
            => string.Format(CultureInfo.InvariantCulture, SQL_LEER,
                conFechaCobro ? "p.FechaCobro" : "CAST(NULL AS datetime)",
                conOrigen ? "p.Origen" : "CAST(NULL AS varchar(20))",
                bloquear ? "WITH (UPDLOCK, ROWLOCK)" : string.Empty);

        public async Task<PrepagoAlExtractoLeido> Leer(int id, bool bloquear)
        {
            string sql = Sql(ColumnasOpcionales.Existen(db, "Prepagos", "FechaCobro"), ColumnasOpcionales.Existen(db, "Prepagos", "Origen"), bloquear);
            return await db.Database.SqlQuery<PrepagoAlExtractoLeido>(sql, new SqlParameter("@id", id)).FirstOrDefaultAsync().ConfigureAwait(false);
        }

        public Task<int> LineasPendientesDiario(string empresa, string diario)
            => db.Database.SqlQuery<int>(SQL_PENDIENTES_DIARIO, new SqlParameter("@empresa", empresa ?? string.Empty), new SqlParameter("@diario", diario))
                .FirstAsync();

        public Task<int> Contabilizar(List<PreContabilidad> lineas) => contabilidad.CrearLineasYContabilizarDiario(lineas, db);

        public async Task<int> Borrar(int id, bool automatico)
        {
            if (!automatico)
            {
                return await db.Database.ExecuteSqlCommandAsync(SQL_BORRAR, new SqlParameter("@id", id)).ConfigureAwait(false);
            }
            // El disparador trgPrepagosProteger no deja borrar un prepago automático salvo con el permiso de la sesión. La transacción
            // ya tiene la conexión abierta: el permiso, el borrado y su retirada van en la MISMA sesión.
            _ = await db.Database.ExecuteSqlCommandAsync(PermisoPrepagosAutomaticos.SQL_PERMITIR).ConfigureAwait(false);
            try
            {
                return await db.Database.ExecuteSqlCommandAsync(SQL_BORRAR, new SqlParameter("@id", id)).ConfigureAwait(false);
            }
            finally
            {
                try
                {
                    _ = await db.Database.ExecuteSqlCommandAsync(PermisoPrepagosAutomaticos.SQL_QUITAR).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    ElmahHelper.Log(new Exception($"[Prepago al extracto] No se ha podido quitar el permiso de la sesión: {ex.Message}", ex));
                }
            }
        }

        public Task Rastro(string anterior, string nuevo, string usuario)
            => db.Database.ExecuteSqlCommandAsync(SQL_RASTRO,
                new SqlParameter("@Tabla", ServicioPrepagoAlExtracto.TABLA_RASTRO),
                new SqlParameter("@Anterior", anterior ?? string.Empty),
                new SqlParameter("@Nuevo", nuevo ?? string.Empty),
                new SqlParameter("@Usuario", (object)usuario ?? DBNull.Value));

        public Task<T> TodoONada<T>(string operacion, Func<Task<T>> cuerpo)
            => UnidadDeTrabajo.TodoONadaAsync(db, operacion, _ => cuerpo());
    }
}
