using NestoAPI.Infraestructure.Contabilidad;
using NestoAPI.Infraestructure.Exceptions;
using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Entity;
using System.Data.SqlClient;
using System.Linq;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.Agencias
{
    /// <summary>
    /// Nesto#340 (Agencias, slice A4.1): CIERRE de un envío ya registrado en la agencia — pasarlo a
    /// Tramitado en nuestra BD y contabilizar su reembolso. Es el segundo paso de "tramitar": el
    /// primero (hablar con la agencia y traer la etiqueta) vive en
    /// <c>EnviosAgenciasController.TramitarEnvio</c>.
    ///
    /// Portado de <c>AgenciaService.TramitarEnvio</c> / <c>ContabilizarReembolso</c> del cliente
    /// (Nesto#415), que eran de los últimos sitios donde Nesto escribía en la BD con Entity Framework
    /// y, además, el único que llamaba a <c>prdContabilizar</c> por su cuenta.
    ///
    /// El SP se ejecuta por <see cref="IContabilidadService.ContabilizarDiario"/>, que ya trae las
    /// validaciones adelantadas de #343 (gasto sin centro de coste) y #296 (RAISERROR de negocio
    /// enterrado en el ruido de transacciones): así el SP conserva un único call site.
    /// </summary>
    public class TramitacionEnviosService : ITramitacionEnviosService
    {
        private readonly NVEntities _db;
        private readonly IContabilidadService _contabilidad;
        private readonly Func<DateTime> _hoy;
        private readonly IProcedimientosExtractoCliente _procedimientos;
        private readonly IAmbitoTransaccion _transaccion;
        private readonly IFabricaAgenciasRemotas _fabricaAgencias;
        private readonly Func<EnviosAgencia, IAgenciaRemota, bool, string, Task> _auditarOperacionRemota;
        private readonly IRegistroReembolsosAlEntregar _reembolsosAlEntregar;

        public TramitacionEnviosService(NVEntities db)
            : this(db, new FabricaAgenciasRemotas(db), null)
        {
            // Sugerencia 1701 (corte 2): solo con la BD de verdad (los tests con dobles no tramitan).
            TrasTramitar = RepartoPropio.ServicioCierreAutomaticoRepartoPropio.TrasTramitarConContextoPropio;
        }

        /// <summary>
        /// Sugerencia 1701 (corte 2): tras pasar un envío a Tramitado por primera vez, los incidentados de la 14 del mismo pedido que
        /// sustituye se cierran (o el aviso de por qué no). Null = nada. Nunca debe lanzar (y si lanza, no deshace la tramitación).
        /// </summary>
        internal Func<int, string, Task<List<RepartoPropio.ResultadoCierreAutomaticoRepartoDTO>>> TrasTramitar { get; set; }

        /// <summary>
        /// NestoAPI#597: con la fábrica de agencias remotas, ModificarDatosAsync reenvía a la agencia los
        /// cambios de una etiqueta viva. El auditor (el AuditarOperacion del controlador, que escribe en
        /// AgenciasLlamadasWeb) recibe cada llamada a la agencia, aceptada o no.
        /// </summary>
        public TramitacionEnviosService(NVEntities db, IFabricaAgenciasRemotas fabricaAgencias,
            Func<EnviosAgencia, IAgenciaRemota, bool, string, Task> auditarOperacionRemota)
            : this(db, new ContabilidadService(), () => DateTime.Today, new ProcedimientosExtractoCliente(), new AmbitoTransaccionDb(),
                  fabricaAgencias, auditarOperacionRemota, new RegistroReembolsosAlEntregar(db))
        {
        }

        // El reloj se inyecta porque la fecha del apunte y la de entrega prevista son parte del
        // contrato que verifican los tests de paridad con el cliente.
        public TramitacionEnviosService(NVEntities db, IContabilidadService contabilidad, Func<DateTime> hoy)
            : this(db, contabilidad, hoy, new ProcedimientosExtractoCliente(), new AmbitoTransaccionDb())
        {
        }

        // A4.4: los SPs del extracto y la transacción van tras interfaces para poder probar
        // ModificarDatosAsync entero con dobles en memoria (TramitarAsync no pudo).
        public TramitacionEnviosService(NVEntities db, IContabilidadService contabilidad, Func<DateTime> hoy,
            IProcedimientosExtractoCliente procedimientos, IAmbitoTransaccion transaccion)
            : this(db, contabilidad, hoy, procedimientos, transaccion, null, null)
        {
        }

        /// <param name="reembolsosAlEntregar">NestoAPI#742: el registro de los reembolsos diferidos al entregar. Null = como
        /// antes de #742 (todas las agencias, menos la 14, contabilizan al tramitar).</param>
        public TramitacionEnviosService(NVEntities db, IContabilidadService contabilidad, Func<DateTime> hoy,
            IProcedimientosExtractoCliente procedimientos, IAmbitoTransaccion transaccion,
            IFabricaAgenciasRemotas fabricaAgencias, Func<EnviosAgencia, IAgenciaRemota, bool, string, Task> auditarOperacionRemota,
            IRegistroReembolsosAlEntregar reembolsosAlEntregar = null)
        {
            _reembolsosAlEntregar = reembolsosAlEntregar;
            _db = db;
            _contabilidad = contabilidad;
            _hoy = hoy;
            _procedimientos = procedimientos;
            _transaccion = transaccion;
            _fabricaAgencias = fabricaAgencias;
            _auditarOperacionRemota = auditarOperacionRemota;
        }

        /// <summary>
        /// Cierra el envío (Estado Tramitado, fecha de hoy, entrega prevista mañana) y, si lleva
        /// reembolso, lo contabiliza. Devuelve el asiento (0 si no había reembolso que contabilizar).
        /// </summary>
        /// <summary>
        /// Las fechas al tramitar: Fecha = hoy y FechaEntrega = mañana. NestoAPI#831: en el reparto propio FechaEntrega es el día
        /// de reparto (lo pusieron la propuesta o /Tramitar) y no se pisa; solo si no tiene o es de un día pasado, hoy.
        /// </summary>
        internal static void FechasAlTramitar(EnviosAgencia envio, DateTime hoy)
        {
            envio.Fecha = hoy;
            if (envio.Agencia == Constantes.Agencias.AGENCIA_REPARTO_PROPIO)
            {
                if (!envio.FechaEntrega.HasValue || envio.FechaEntrega.Value.Date < hoy.Date)
                {
                    envio.FechaEntrega = hoy.Date;
                }
                return;
            }
            envio.FechaEntrega = hoy.AddDays(1);    // se entrega al día siguiente
        }

        public async Task<ResultadoTramitacionEnvio> TramitarAsync(int numeroEnvio, string usuario)
        {
            // OJO con la forma de esta consulta. Con Include + SingleOrDefaultAsync(predicado),
            // EF6 envuelve todo en una subconsulta TOP(2) llamada "Limit1" y ahí chocan las
            // columnas que se llaman igual en las tablas incluidas (Empresas.Número): SQL Server
            // responde "La columna 'Número' se ha especificado varias veces para 'Limit1'" y no
            // se puede tramitar NADA. Pasó el 28/08/2026, 17 veces en cuatro minutos.
            //
            // Con Where + ToListAsync no hay subconsulta: sale un SELECT plano con sus JOIN.
            // Numero es la clave (identity), así que como mucho viene una fila.
            //
            // Esto NO lo pueden pillar los tests: usan dobles en memoria y el error es del SQL
            // que genera EF. Cualquier cambio aquí hay que probarlo tramitando un envío de verdad.
            List<EnviosAgencia> envios = await _db.EnviosAgencias
                .Include(e => e.AgenciasTransporte)
                .Include(e => e.Empresa1)
                .Where(e => e.Numero == numeroEnvio)
                .ToListAsync()
                .ConfigureAwait(false);
            EnviosAgencia envio = envios.SingleOrDefault();
            if (envio == null)
            {
                throw new NestoBusinessException($"No existe el envío {numeroEnvio}.");
            }

            // Issue #135: el sentinel "no cobrar reembolso" (-1) no puede viajar a la agencia como
            // importe negativo. Se convierte a 0 ANTES de tramitar, igual que hacía el cliente.
            if (envio.Reembolso < 0)
            {
                envio.Reembolso = 0;
            }

            DateTime hoy = _hoy();
            short estadoAnterior = envio.Estado;
            envio.Estado = Constantes.Agencias.ESTADO_TRAMITADO;
            FechasAlTramitar(envio, hoy);

            // El cambio de estado y la contabilización del reembolso van juntos o no van: si el
            // asiento falla, el envío NO puede quedar tramitado (el cliente lo resolvía con un
            // TransactionScope alrededor de los dos contextos).
            int asiento;
            using (DbContextTransaction transaccion = _db.Database.BeginTransaction())
            {
                try
                {
                    // NestoAPI#739/#742: el momento lo decide la agencia (y el interruptor de #742). El reparto propio (14) no
                    // contabiliza al tramitar: lo hace al entregar, con lo que de verdad ha cobrado el repartidor (su caja).
                    asiento = await ReembolsoAlTramitarAsync(envio, estadoAnterior, usuario).ConfigureAwait(false);
                    _ = await _db.SaveChangesAsync().ConfigureAwait(false);
                    transaccion.Commit();
                }
                catch (Exception)
                {
                    // #291: rollback seguro — con una transacción zombi (SP abortado por dentro) el
                    // Rollback normal lanzaría y taparía la excepción de verdad.
                    transaccion.RollbackSeguro();
                    throw;
                }
            }
            var resultado = new ResultadoTramitacionEnvio
            {
                Numero = envio.Numero,
                Asiento = asiento,
                Mensaje = $"Envío del pedido {envio.Pedido} tramitado correctamente."
            };
            // Sugerencia 1701 (corte 2): ya confirmada la tramitación, fuera de su transacción; un fallo no la deshace.
            if (estadoAnterior < Constantes.Agencias.ESTADO_TRAMITADO && TrasTramitar != null)
            {
                try
                {
                    resultado.EnviosIncidentadosAnteriores = await TrasTramitar(envio.Numero, usuario).ConfigureAwait(false)
                        ?? new List<RepartoPropio.ResultadoCierreAutomaticoRepartoDTO>();
                    resultado.Mensaje = RepartoPropio.ReglaCierreAutomaticoRepartoPropio.AnadirAlMensaje(resultado.Mensaje, resultado.EnviosIncidentadosAnteriores);
                }
                catch (Exception ex)
                {
                    ElmahHelper.Log(new Exception($"{RepartoPropio.ServicioCierreAutomaticoRepartoPropio.PREFIJO} Envío {envio.Numero} tramitado; " +
                        $"no se ha podido mirar si sustituye a un incidentado: {ex.Message}", ex));
                }
            }
            return resultado;
        }

        /// <summary>
        /// NestoAPI#739: ¿TramitarAsync contabiliza el reembolso? Si lo hay y la agencia lo contabiliza al tramitar (todas menos el
        /// reparto propio, que lo hace al entregar: <see cref="MomentosContabilizarReembolso"/>).
        /// </summary>
        internal static bool ContabilizaReembolsoAlTramitar(EnviosAgencia envio)
            => envio.Reembolso != 0 && MomentosContabilizarReembolso.De(envio.Agencia) == MomentoContabilizarReembolso.AlTramitar;

        /// <summary>
        /// NestoAPI#742: ¿el reembolso de este envío se difiere a la entrega (contra la CuentaReembolsos de la agencia)? Solo
        /// reembolsos positivos (el cliente paga al recibir; el -1 «no cobrar» ya es 0 aquí), de una agencia que no sea la 14
        /// (tiene lo suyo), con seguimiento (si no, nunca pasaría sola a Entregado) y con el interruptor y el script.
        /// </summary>
        internal bool DifiereReembolsoAlEntregar(EnviosAgencia envio)
            => envio.Reembolso > 0
            && envio.Agencia != Constantes.Agencias.AGENCIA_REPARTO_PROPIO
            && _reembolsosAlEntregar != null
            && _reembolsosAlEntregar.Activo()
            && MomentosContabilizarReembolso.De(envio.Agencia, true, TieneSeguimiento(envio.Agencia)) == MomentoContabilizarReembolso.AlEntregar;

        private bool TieneSeguimiento(int agencia)
        {
            try
            {
                return _fabricaAgencias?.AgenciasConSeguimiento?.Contains(agencia) == true;
            }
            catch (Exception)
            {
                // Sin poder saberlo (la puerta de agencias lee la BD), lo seguro es lo de siempre: contabilizar al tramitar.
                return false;
            }
        }

        /// <summary>
        /// NestoAPI#742: lo que TramitarAsync hace con el reembolso, dentro de su transacción. Devuelve el asiento (0 si no
        /// contabiliza). Tres casos:
        /// <list type="bullet">
        /// <item>Diferido (#742): no contabiliza; deja la fila pendiente en EnviosAgenciaReembolsosAlEntregar y la
        /// contabilización la hace <see cref="ContabilizarReembolsoAlEntregarAsync"/> cuando el seguimiento lo vea Entregado.
        /// Si el envío YA estaba tramitado (se vuelve a confirmar), no se crea fila: o ya la tiene, o se tramitó antes del
        /// cambio y su reembolso ya está contabilizado (decisión 1 de Carlos: nunca dos veces).</item>
        /// <item>La 14 (#739): nada; lo hace al entregar contra la caja del repartidor.</item>
        /// <item>El resto: al tramitar, como siempre.</item>
        /// </list>
        /// </summary>
        internal async Task<int> ReembolsoAlTramitarAsync(EnviosAgencia envio, short estadoAnterior, string usuario)
        {
            if (DifiereReembolsoAlEntregar(envio))
            {
                if (estadoAnterior < Constantes.Agencias.ESTADO_TRAMITADO)
                {
                    await _reembolsosAlEntregar.MarcarPendienteAsync(envio.Numero, usuario).ConfigureAwait(false);
                }
                return 0;
            }
            return ContabilizaReembolsoAlTramitar(envio)
                ? await ContabilizarReembolsoAsync(envio, usuario).ConfigureAwait(false)
                : 0;
        }

        /// <summary>NestoAPI#742: ¿un envío en este estado contabiliza ya su reembolso diferido? Solo ENTREGADO (decisión 2 de
        /// Carlos: incidentados, devueltos y cerrados a mano no; el cliente no ha pagado y la factura sigue pendiente).</summary>
        internal static bool DebeContabilizarseAlEntregar(EnviosAgencia envio)
            => envio != null
            && envio.Estado == Constantes.Agencias.ESTADO_ENTREGADO
            && envio.Reembolso > 0
            && envio.Agencia != Constantes.Agencias.AGENCIA_REPARTO_PROPIO
            && !envio.FechaPagoReembolso.HasValue;

        /// <summary>
        /// NestoAPI#742: contabiliza el reembolso DIFERIDO de un envío entregado, contra la CuentaReembolsos de su agencia (la
        /// misma puerta que al tramitar: <see cref="ContabilizarReembolsoAsync(EnviosAgencia, string)"/>). Una sola vez: sin
        /// fila pendiente (envío de antes del cambio, ya contabilizado al tramitar, o ya contabilizado al entregar) no hace
        /// nada, y la reserva de la fila va en la MISMA transacción que el asiento, así que dos pasadas simultáneas no lo
        /// duplican y un fallo deja la fila pendiente para la siguiente. No depende del interruptor: lo que se tramitó con él
        /// encendido se contabiliza al entregarse aunque luego se apague. Devuelve el asiento (0 si no tocaba).
        ///
        /// Fecha del apunte: la de HOY (la de la pasada que ve la entrega), no la FechaEntrega de la agencia. Es el día en que
        /// reconocemos que la agencia nos lo debe, siempre cae en un periodo abierto (FechasPermitidas) aunque la agencia
        /// informe la entrega con días de retraso, y con el seguimiento cada 30 minutos en horario de reparto coincide con la
        /// de la entrega casi siempre. Es también lo que se hacía al tramitar (hoy, no la fecha de la etiqueta).
        /// </summary>
        public async Task<int> ContabilizarReembolsoAlEntregarAsync(int numeroEnvio, string usuario)
        {
            if (_reembolsosAlEntregar == null || !_reembolsosAlEntregar.TablaDisponible())
            {
                return 0;
            }
            RegistroReembolsoAlEntregar registro = await _reembolsosAlEntregar.LeerAsync(numeroEnvio).ConfigureAwait(false);
            if (registro == null || registro.Contabilizado)
            {
                return 0;
            }
            // Where + ToListAsync, nunca SingleOrDefaultAsync con Include: ver la nota de TramitarAsync (Limit1).
            List<EnviosAgencia> envios = await _db.EnviosAgencias
                .Include(e => e.AgenciasTransporte)
                .Include(e => e.Empresa1)
                .Where(e => e.Numero == numeroEnvio)
                .ToListAsync()
                .ConfigureAwait(false);
            EnviosAgencia envio = envios.SingleOrDefault();
            if (!DebeContabilizarseAlEntregar(envio))
            {
                return 0;
            }
            return await _transaccion.EjecutarAsync(_db, async () =>
            {
                if (!await _reembolsosAlEntregar.ReservarAsync(numeroEnvio).ConfigureAwait(false))
                {
                    return 0;   // otra pasada se ha adelantado
                }
                int asiento = await ContabilizarReembolsoAsync(envio, usuario).ConfigureAwait(false);
                await _reembolsosAlEntregar.MarcarContabilizadoAsync(numeroEnvio, asiento, envio.Reembolso, _hoy(), usuario).ConfigureAwait(false);
                return asiento;
            }).ConfigureAwait(false);
        }

        /// <summary>NestoAPI#742: ¿el reembolso de este envío está diferido y todavía SIN contabilizar?</summary>
        private async Task<bool> ReembolsoPendienteDeContabilizarAsync(int numeroEnvio)
        {
            if (_reembolsosAlEntregar == null)
            {
                return false;
            }
            RegistroReembolsoAlEntregar registro = await _reembolsosAlEntregar.LeerAsync(numeroEnvio).ConfigureAwait(false);
            return registro != null && !registro.Contabilizado;
        }

        /// <summary>
        /// Contabiliza el reembolso del envío: crea el apunte de PreContabilidad y lanza el diario.
        /// Devuelve el número de asiento.
        /// </summary>
        public Task<int> ContabilizarReembolsoAsync(EnviosAgencia envio, string usuario)
            => ContabilizarReembolsoAsync(envio, usuario, null);

        /// <summary>
        /// NestoAPI#739: lo mismo, por un importe distinto del reembolso del envío (lo que ha cobrado de verdad el repartidor del
        /// reparto propio). Null = el reembolso del envío, como siempre.
        /// </summary>
        public Task<int> ContabilizarReembolsoAsync(EnviosAgencia envio, string usuario, decimal? importe)
        {
            if (envio.AgenciasTransporte == null || string.IsNullOrWhiteSpace(envio.AgenciasTransporte.CuentaReembolsos))
            {
                throw new NestoBusinessException(
                    "Esta agencia no tiene establecida una cuenta de reembolsos. No se puede contabilizar.");
            }
            return ContabilizarReembolsoAsync(envio, usuario, importe, envio.AgenciasTransporte.CuentaReembolsos);
        }

        /// <summary>
        /// NestoAPI#739: lo mismo contra una cuenta explícita en vez de la CuentaReembolsos de la agencia. El reparto propio
        /// cobra en la caja del repartidor que entrega (su parámetro CajaDefecto, decisión de Carlos 29/10/26: con dos
        /// repartidores, cada uno en su caja). Las demás agencias siguen por la sobrecarga sin cuenta.
        /// </summary>
        public Task<int> ContabilizarReembolsoAsync(EnviosAgencia envio, string usuario, decimal? importe, string cuentaContrapartida)
            => ContabilizarReembolsoAsync(envio, usuario, importe, cuentaContrapartida, null);

        /// <summary>
        /// NestoAPI#801: lo mismo en una empresa explícita (la del PEDIDO en el reparto propio, <see cref="RepartoPropio.EmpresaDelCobroReparto"/>):
        /// el apunte va a esa empresa y la factura a liquidar se busca en ella. Null = <c>envio.Empresa</c>, como siempre (las agencias
        /// de fuera no cambian).
        /// </summary>
        public Task<int> ContabilizarReembolsoAsync(EnviosAgencia envio, string usuario, decimal? importe, string cuentaContrapartida, string empresa)
            => ContabilizarReembolsoAsync(envio, usuario, importe, cuentaContrapartida, empresa, null);

        /// <summary>
        /// NestoAPI#807: lo mismo liquidando un movimiento ya elegido (<paramref name="movimientoALiquidar"/>: la factura pendiente del
        /// pedido que da <see cref="RepartoPropio.EmpresaDelCobroReparto"/>, en el reparto propio). Null = se busca como siempre en
        /// <paramref name="empresa"/>.
        /// </summary>
        public async Task<int> ContabilizarReembolsoAsync(EnviosAgencia envio, string usuario, decimal? importe, string cuentaContrapartida, string empresa,
            ExtractoCliente movimientoALiquidar)
        {
            if (string.IsNullOrWhiteSpace(cuentaContrapartida))
            {
                throw new NestoBusinessException("No hay cuenta contra la que contabilizar el reembolso. No se puede contabilizar.");
            }

            string empresaCobro = EmpresaDelCobro(envio, empresa);
            // Novedad 1747: en las agencias de fuera (sin empresa ni movimiento ni importe explícitos: el reparto propio trae los
            // suyos), primero la factura del propio pedido; sin ella, la elección de siempre.
            if (movimientoALiquidar == null && string.IsNullOrWhiteSpace(empresa) && !importe.HasValue && !EsRepartoPropio(envio))
            {
                movimientoALiquidar = await FacturaDelPedidoALiquidarAsync(envio).ConfigureAwait(false);
            }
            ExtractoCliente movimientoLiq = movimientoALiquidar
                ?? (importe.HasValue
                    ? await CalcularMovimientoLiqAsync(envio, importe.Value, empresaCobro).ConfigureAwait(false)
                    : await CalcularMovimientoLiqAsync(envio, empresaCobro).ConfigureAwait(false));
            Empresa datosEmpresa = await DatosEmpresaAsync(envio, empresaCobro).ConfigureAwait(false);
            PreContabilidad linea = ConstruirApunteReembolso(envio, movimientoLiq, _hoy(), usuario, empresaCobro, datosEmpresa);
            linea.Contrapartida = cuentaContrapartida.Trim();
            // Carlos 09/11/26: en el reparto propio, el nombre del repartidor que cobra (el que entrega, dueño de la caja)
            linea.Concepto = GenerarConcepto(envio, usuario);
            if (importe.HasValue)
            {
                linea.Haber = importe.Value;
            }
            // NestoAPI#431: el apunte entra por la puerta canónica (ContabilidadService.CrearLineas),
            // no con un Add a pelo. La puerta normaliza FechaVto, Fecha_Modificación y el largo del
            // concepto — los campos que aquí se fueron descubriendo de uno en uno el 31/08/26, a
            // despliegue por campo. ConstruirApunteReembolso los sigue asignando (es el contrato de
            // paridad con el cliente), y la puerta queda de red para el siguiente campo que aparezca.
            // Con empresa distinta de la 1 la puerta ejecuta además prdCopiarCliente, como el resto
            // de apuntes de cliente (decidido 01/09/26; medido: el 100% de los envíos del último año
            // son de la empresa 1, así que hoy esa rama no llega a ejecutarse).
            _ = await _contabilidad.CrearLineas(_db, new List<PreContabilidad> { linea }).ConfigureAwait(false);

            int asiento = await _contabilidad
                .ContabilizarDiario(_db, linea.Empresa, Constantes.Contabilidad.Diarios.DIARIO_REEMBOLSOS, usuario)
                .ConfigureAwait(false);
            if (asiento <= 0)
            {
                throw new Exception($"No se ha podido contabilizar el reembolso del envío {envio.Numero}.");
            }
            return asiento;
        }


        // ===== Nesto#415 / Nesto#340 (Agencias A4.3): pago de reembolsos =====

        /// <summary>
        /// La agencia liquida los reembolsos que cobró: un apunte al HABER de la cuenta de reembolsos
        /// de la agencia de cada envío y uno al DEBE del cliente al que se le paga por la suma, en el
        /// diario _PagoReemb; después prdContabilizar y, en la MISMA transacción,
        /// FechaPagoReembolso = hoy en los envíos. Sustituye a <c>AgenciasViewModel.OnContabilizarReembolso</c>
        /// (Nesto), que hacía todo esto por Entity Framework y era el último sitio fuera de la API que
        /// llamaba a prdContabilizar (Nesto#415: sin ELMAH, sin reintento ante deadlock, con el
        /// login de Windows del usuario en vez del canal centralizado).
        ///
        /// Como TramitarAsync, la parte que toca la base de datos NO la pillan los tests (dobles en
        /// memoria); la construcción de los apuntes y las validaciones son estáticas y sí.
        /// </summary>
        public async Task<ResultadoPagoReembolsos> PagarReembolsosAsync(PagoReembolsosDTO datos, string usuario)
        {
            if (datos == null || datos.NumerosEnvio == null || datos.NumerosEnvio.Count == 0)
            {
                throw new NestoBusinessException("No hay ningún reembolso seleccionado.");
            }
            if (string.IsNullOrWhiteSpace(datos.Empresa) || string.IsNullOrWhiteSpace(datos.Cliente))
            {
                throw new NestoBusinessException("Faltan la empresa o el cliente al que se le paga.");
            }

            string empresaId = datos.Empresa.Trim();
            string cliente = datos.Cliente.Trim();
            List<int> numeros = datos.NumerosEnvio.Distinct().ToList();

            // Where + ToListAsync, nunca SingleOrDefaultAsync con Include: ver la nota de TramitarAsync (Limit1).
            List<EnviosAgencia> envios = await _db.EnviosAgencias
                .Include(e => e.AgenciasTransporte)
                .Where(e => numeros.Contains(e.Numero))
                .ToListAsync()
                .ConfigureAwait(false);
            // NestoAPI#742: un reembolso diferido sin contabilizar no está en la cuenta de reembolsos de la agencia; pagarlo
            // dejaría el haber del pago sin su debe y descuadraría la liquidación (#349). Tampoco sale en la pestaña Reembolsos.
            HashSet<int> pendientes = _reembolsosAlEntregar == null
                ? null
                : await _reembolsosAlEntregar.LeerPendientesAsync().ConfigureAwait(false);
            string error = ErrorEnviosAPagar(envios, numeros, empresaId, pendientes);
            if (error != null)
            {
                throw new NestoBusinessException(error);
            }

            // Los filtros van en SQL, que ignora el relleno de los char (reference_migracion_ef_padding_cadenas).
            Empresa empresa = (await _db.Empresas.Where(e => e.Número == empresaId).ToListAsync().ConfigureAwait(false)).FirstOrDefault();
            if (empresa == null)
            {
                throw new NestoBusinessException($"No existe la empresa {empresaId}.");
            }
            AgenciaTransporte agenciaCobra = (await _db.AgenciasTransportes.Where(a => a.Numero == datos.Agencia).ToListAsync().ConfigureAwait(false)).FirstOrDefault();
            if (agenciaCobra == null)
            {
                throw new NestoBusinessException($"No existe la agencia {datos.Agencia}.");
            }
            // El cliente al que se paga tiene que estar de alta como principal (el ViewModel lo
            // comprobaba antes de contabilizar; mismo criterio que GET api/Clientes/ExistePrincipalActivo).
            bool existeCliente = await Controllers.ClientesController
                .PrincipalesActivos(_db.Clientes, empresaId, cliente)
                .AnyAsync()
                .ConfigureAwait(false);
            if (!existeCliente)
            {
                throw new NestoBusinessException($"El cliente {cliente} no existe en la empresa {empresaId} (o no está de alta como principal).");
            }

            DateTime hoy = _hoy();
            List<PreContabilidad> lineas = ConstruirApuntesPagoReembolsos(envios, agenciaCobra, empresa, cliente, hoy, usuario);
            decimal importe = envios.Sum(e => e.Reembolso);

            // El asiento y la fecha de pago de los envíos van juntos o no van (el cliente lo resolvía
            // con un TransactionScope alrededor de los dos).
            using (DbContextTransaction transaccion = _db.Database.BeginTransaction())
            {
                try
                {
                    _ = await _contabilidad.CrearLineas(_db, lineas).ConfigureAwait(false);
                    int asiento = await _contabilidad
                        .ContabilizarDiario(_db, empresaId, Constantes.Contabilidad.Diarios.DIARIO_PAGO_REEMBOLSOS, usuario)
                        .ConfigureAwait(false);
                    if (asiento <= 0)
                    {
                        throw new Exception($"No se ha podido contabilizar el pago de los reembolsos al cliente {cliente}.");
                    }
                    foreach (EnviosAgencia envio in envios)
                    {
                        envio.FechaPagoReembolso = hoy;
                        envio.Usuario = usuario;
                    }
                    _ = await _db.SaveChangesAsync().ConfigureAwait(false);
                    transaccion.Commit();
                    return new ResultadoPagoReembolsos
                    {
                        Asiento = asiento,
                        Envios = envios.Count,
                        Importe = importe,
                        Mensaje = $"Pagados {envios.Count} reembolsos ({importe:N2} €) al cliente {cliente}. Asiento {asiento}."
                    };
                }
                catch (Exception)
                {
                    // #291: rollback seguro — con una transacción zombi (SP abortado por dentro) el
                    // Rollback normal lanzaría y taparía la excepción de verdad.
                    transaccion.RollbackSeguro();
                    throw;
                }
            }
        }

        /// <summary>
        /// Por qué NO se pueden pagar estos envíos, o null si todo está bien. Se acumulan todos los
        /// motivos, que el usuario selecciona varias filas y conviene que vea la lista entera.
        /// </summary>
        internal static string ErrorEnviosAPagar(List<EnviosAgencia> envios, List<int> numeros, string empresa, ISet<int> reembolsosSinContabilizar = null)
        {
            List<string> errores = new List<string>();
            foreach (int numero in numeros)
            {
                EnviosAgencia envio = envios.FirstOrDefault(e => e.Numero == numero);
                if (envio == null)
                {
                    errores.Add($"No existe el envío {numero}.");
                    continue;
                }
                if (!string.Equals(envio.Empresa?.Trim(), empresa?.Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    errores.Add($"El envío {numero} es de la empresa {envio.Empresa?.Trim()}, no de la {empresa?.Trim()}.");
                }
                if (envio.FechaPagoReembolso.HasValue)
                {
                    errores.Add($"El reembolso del envío {numero} (pedido {envio.Pedido}) ya se pagó el {envio.FechaPagoReembolso.Value:dd/MM/yyyy}.");
                }
                if (envio.Reembolso == 0)
                {
                    errores.Add($"El envío {numero} (pedido {envio.Pedido}) no tiene reembolso.");
                }
                if (RepartoPropio.ReembolsoRepartoPropio.EsAgenciaRepartoPropio(envio.Agencia))
                {
                    // NestoAPI#778: lo cobra el repartidor (caja o tarjeta); ninguna agencia lo liquida.
                    errores.Add($"El envío {numero} (pedido {envio.Pedido}) es del reparto propio: su reembolso lo cobra el repartidor.");
                }
                if (envio.AgenciasTransporte == null || string.IsNullOrWhiteSpace(envio.AgenciasTransporte.CuentaReembolsos))
                {
                    errores.Add($"La agencia del envío {numero} no tiene establecida una cuenta de reembolsos.");
                }
                if (reembolsosSinContabilizar != null && reembolsosSinContabilizar.Contains(numero))
                {
                    errores.Add($"El reembolso del envío {numero} (pedido {envio.Pedido}) todavía no está contabilizado: se contabiliza cuando la agencia lo entrega.");
                }
            }
            return errores.Count == 0 ? null : string.Join(" ", errores);
        }

        /// <summary>
        /// Los apuntes de PreContabilidad del pago, campo a campo como los construía el cliente
        /// (Nesto: <c>AgenciasViewModel.OnContabilizarReembolso</c>): uno al haber de la cuenta de
        /// reembolsos de la agencia de CADA envío (Nº documento = 10 primeras letras del nombre de
        /// esa agencia) y uno al debe del cliente por la suma, con la forma de pago en efectivo de
        /// la empresa y el vendedor general. Delegación y forma de venta iban a pelo en el cliente
        /// ("ALG"/"VAR"), no los "varios" de la empresa; se respeta. Es el contrato que fija el test
        /// de paridad, porque una sola diferencia descuadra el cuadre de reembolsos.
        /// </summary>
        internal static List<PreContabilidad> ConstruirApuntesPagoReembolsos(List<EnviosAgencia> envios,
            AgenciaTransporte agenciaCobra, Empresa empresa, string cliente, DateTime hoy, string usuario)
        {
            string empresaId = empresa.Número.Trim();
            List<PreContabilidad> lineas = new List<PreContabilidad>();
            foreach (EnviosAgencia envio in envios)
            {
                lineas.Add(new PreContabilidad
                {
                    Empresa = empresaId,
                    Diario = Constantes.Contabilidad.Diarios.DIARIO_PAGO_REEMBOLSOS,
                    Asiento = 1,
                    Fecha = hoy,
                    FechaVto = hoy,
                    TipoApunte = Constantes.ExtractosCliente.TiposApunte.PAGO,
                    TipoCuenta = Constantes.Contabilidad.TiposCuenta.CUENTA_CONTABLE,
                    Nº_Cuenta = envio.AgenciasTransporte.CuentaReembolsos.Trim(),
                    Concepto = Recortar50($"Pago reembolso {envio.Cliente?.Trim()}"),
                    Haber = envio.Reembolso,
                    Nº_Documento = NumeroDocumento(envio.AgenciasTransporte.Nombre),
                    Delegación = Constantes.Almacenes.ALGETE,
                    FormaVenta = Constantes.Empresas.FORMA_VENTA_POR_DEFECTO,
                    Usuario = usuario,
                    Fecha_Modificación = DateTime.Now
                });
            }
            lineas.Add(new PreContabilidad
            {
                Empresa = empresaId,
                Diario = Constantes.Contabilidad.Diarios.DIARIO_PAGO_REEMBOLSOS,
                Asiento = 1,
                Fecha = hoy,
                FechaVto = hoy,
                TipoApunte = Constantes.ExtractosCliente.TiposApunte.PAGO,
                TipoCuenta = Constantes.Contabilidad.TiposCuenta.CLIENTE,
                Nº_Cuenta = cliente.Trim(),
                Contacto = "0",
                Concepto = Recortar50($"Pago reembolso {agenciaCobra.Nombre?.Trim()}"),
                Debe = envios.Sum(e => e.Reembolso),
                Nº_Documento = NumeroDocumento(agenciaCobra.Nombre),
                Delegación = Constantes.Almacenes.ALGETE,
                FormaVenta = Constantes.Empresas.FORMA_VENTA_POR_DEFECTO,
                FormaPago = empresa.FormaPagoEfectivo,
                Vendedor = Constantes.Vendedores.VENDEDOR_GENERAL,
                Usuario = usuario,
                Fecha_Modificación = DateTime.Now
            });
            return lineas;
        }

        private static string NumeroDocumento(string nombreAgencia)
        {
            string nombre = nombreAgencia?.Trim() ?? string.Empty;
            return nombre.Length > 10 ? nombre.Substring(0, 10) : nombre;
        }

        private static string Recortar50(string concepto)
        {
            return concepto.Length > 50 ? concepto.Substring(0, 50) : concepto;
        }


        // ===== Nesto#340 (Agencias A4.4): modificar los datos de un envío tramitado =====

        private const string ESTADO_EFECTO_REHUSADO = "RHS";
        private static readonly System.Globalization.CultureInfo CASTELLANO = new System.Globalization.CultureInfo("es-ES");

        /// <summary>
        /// Reembolso, tipo de retorno, estado y fecha de entrega de un envío YA tramitado, desde la
        /// pestaña Tramitados de Agencias (y «Rehusar»). Sustituye a <c>AgenciasViewModel.modificarEnvio</c>
        /// + <c>contabilizarModificacionReembolso</c> de Nesto, los últimos bloques de Entity Framework
        /// del cliente: historia del envío, y si cambia el reembolso, desliquidar el pago anterior
        /// (prdDesliquidar), apunte que lo deshace y apunte que lo rehace en _Reembolso (prdContabilizar);
        /// si se rehúsa, el efecto de la factura pasa a RHS (prdModificarEfectoCliente). Todo en una
        /// transacción con el usuario del JWT.
        ///
        /// Diferencia a mejor: el cliente reutilizaba UN objeto de historia para todos los campos, así
        /// que solo quedaba registrado el último cambiado; aquí se escribe una fila por campo.
        /// </summary>
        public async Task<ResultadoModificacionEnvio> ModificarDatosAsync(int numeroEnvio, ModificarDatosEnvioDTO datos, string usuario)
        {
            if (datos == null)
            {
                throw new NestoBusinessException("Faltan los datos a modificar.");
            }

            // Where + ToListAsync, nunca SingleOrDefaultAsync con Include: ver la nota de TramitarAsync (Limit1).
            List<EnviosAgencia> envios = await _db.EnviosAgencias
                .Include(e => e.AgenciasTransporte)
                .Include(e => e.Empresa1)
                .Where(e => e.Numero == numeroEnvio)
                .ToListAsync()
                .ConfigureAwait(false);
            EnviosAgencia envio = envios.SingleOrDefault();
            if (envio == null)
            {
                throw new NestoBusinessException($"No existe el envío {numeroEnvio}.");
            }
            if (RepartoPropio.ReembolsoRepartoPropio.PagadoPorLaAgencia(envio))
            {
                // Carlos 14/12/16: no se pueden modificar los envíos que estén cobrados. NestoAPI#778: el reparto propio no
                // cuenta (su FechaPagoReembolso la lleva desde que nace).
                throw new NestoBusinessException("No se puede modificar este envío, porque ya está cobrado");
            }
            // Carlos 04/12/26: pasar a tramitado a mano un envío con reembolso, no (antes de hablar con la agencia y sin guardar nada).
            string tramitarAMano = ReglaTramitarAManoConReembolso.Motivo(envio.Numero, envio.Estado, datos.Estado, datos.Reembolso, envio.Agencia);
            if (tramitarAMano != null)
            {
                throw new NestoBusinessException(tramitarAMano);
            }

            // NestoAPI#597: qué pasa con la agencia ANTES de tocar nada (409 entregado, 502 rechazo).
            ReenvioAgencia reenvio = await ResolverAgenciaAsync(envio, datos).ConfigureAwait(false);

            decimal reembolsoAnterior = envio.Reembolso;
            short estadoAnterior = envio.Estado;
            List<EnvioHistoria> historia = ConstruirHistoria(envio, datos, usuario, DateTime.Now);
            string albaranNuevo = reenvio.Resultado?.Albaran?.Trim();
            string albaranAnterior = envio.CodigoBarras?.Trim();
            if (!string.IsNullOrEmpty(albaranNuevo) && albaranNuevo != albaranAnterior)
            {
                // CTT: el albarán anterior queda anulado en la agencia; que quede rastro de cuál era.
                historia.Add(FilaHistoria(envio, datos, usuario, DateTime.Now, "CodigoBarras", albaranAnterior));
            }

            try
            {
                return await GuardarModificacionAsync(envio, datos, usuario, reembolsoAnterior, estadoAnterior, historia, reenvio, albaranNuevo).ConfigureAwait(false);
            }
            catch (Exception ex) when (reenvio.Resultado != null)
            {
                // La agencia YA tiene el cambio (CTT: el albarán viejo está anulado) y nuestra BD no:
                // no se puede deshacer allí, así que se avisa alto y claro con los dos albaranes.
                string mensaje = $"{reenvio.NombreAgencia} ya tiene el cambio del envío {envio.Numero} (albarán {albaranNuevo}), " +
                    $"pero no se pudo guardar en Nesto, que sigue con el albarán {albaranAnterior}: {ex.Message}";
                try
                {
                    Elmah.ErrorLog.GetDefault(null)?.Log(new Elmah.Error(new Exception(mensaje, ex)));
                }
                catch
                {
                    // El logueo nunca debe tapar el error real.
                }
                throw new NestoBusinessException(mensaje, ex) { StatusCode = System.Net.HttpStatusCode.InternalServerError, RegistrarEnLog = true };
            }
        }

        private async Task<ResultadoModificacionEnvio> GuardarModificacionAsync(EnviosAgencia envio, ModificarDatosEnvioDTO datos, string usuario,
            decimal reembolsoAnterior, short estadoAnterior, List<EnvioHistoria> historia, ReenvioAgencia reenvio, string albaranNuevo)
        {
            return await _transaccion.EjecutarAsync(_db, async () =>
            {
                foreach (EnvioHistoria fila in historia)
                {
                    _ = _db.EnviosHistorias.Add(fila);
                }
                AplicarCambios(envio, datos);
                if (!string.IsNullOrEmpty(albaranNuevo))
                {
                    envio.CodigoBarras = albaranNuevo;
                }
                if (historia.Count > 0)
                {
                    _ = await _db.SaveChangesAsync().ConfigureAwait(false);
                }

                int asiento = 0;
                if (reembolsoAnterior != datos.Reembolso)
                {
                    asiento = await ContabilizarModificacionReembolsoAsync(envio, estadoAnterior, reembolsoAnterior, datos.Reembolso, usuario).ConfigureAwait(false);
                }

                bool rehusado = false;
                if (datos.Rehusar)
                {
                    // Paridad con el cliente: el movimiento se busca con el reembolso ANTERIOR.
                    ExtractoCliente factura = await CalcularMovimientoLiqAsync(envio, reembolsoAnterior).ConfigureAwait(false);
                    if (factura == null)
                    {
                        throw new NestoBusinessException($"No se encuentra en el extracto del cliente {envio.Cliente?.Trim()} el movimiento del envío {envio.Numero} para marcarlo como rehusado.");
                    }
                    await _procedimientos.ModificarEfectoClienteAsync(_db, factura.Nº_Orden, factura.FechaVto, factura.CCC, factura.Ruta,
                        ESTADO_EFECTO_REHUSADO, factura.Concepto).ConfigureAwait(false);
                    rehusado = true;
                }

                ResultadoTramitacionRemota remoto = reenvio.Resultado;
                return new ResultadoModificacionEnvio
                {
                    Numero = envio.Numero,
                    CamposModificados = historia.Select(h => h.Campo).ToList(),
                    Asiento = asiento,
                    Rehusado = rehusado,
                    Mensaje = historia.Count == 0 && !rehusado
                        ? $"El envío {envio.Numero} no tenía nada que modificar."
                        : $"Envío {envio.Numero} modificado ({string.Join(", ", historia.Select(h => h.Campo))}{(rehusado ? ", rehusado" : string.Empty)}).",
                    Aviso = reenvio.Aviso,
                    ReenviadoAAgencia = remoto != null,
                    Albaran = remoto != null ? albaranNuevo : null,
                    Bultos = remoto?.Bultos ?? 0,
                    Reimpresion = remoto != null && !reenvio.AlbaranNuevo,
                    EtiquetaTipo = remoto?.Etiqueta?.Tipo,
                    EtiquetaCodificacion = remoto?.Etiqueta?.Codificacion,
                    EtiquetaContenido = remoto?.Etiqueta?.Contenido
                };
            }).ConfigureAwait(false);
        }

        /// <summary>Lo que ha pasado con la agencia al modificar (NestoAPI#597).</summary>
        private class ReenvioAgencia
        {
            /// <summary>Respuesta de ModificarYEtiquetarAsync si se reenvió y la agencia lo aceptó; null si no se llamó.</summary>
            public ResultadoTramitacionRemota Resultado { get; set; }
            public bool AlbaranNuevo { get; set; }
            public string NombreAgencia { get; set; }
            public string Aviso { get; set; }
        }

        /// <summary>
        /// NestoAPI#597 (regla de Carlos, 06/10/26). Retorno, reembolso y servicio son lo que la agencia leyó al
        /// registrar el envío; estado, fecha de entrega y observaciones son nuestros y siguen libres. Si cambia
        /// alguno de los tres:
        /// <list type="number">
        /// <item>Entregado, devuelto o con el retorno ya recibido → 409, sin tocar nada.</item>
        /// <item>Etiqueta pendiente (Estado &lt; 0 o sin código de barras) → libre, como siempre.</item>
        /// <item>Agencia con gestión remota (Innovatrans, CTT) → se reenvía con ModificarYEtiquetarAsync (el camino de
        /// /Modificar); si rechaza, 502 y nada guardado.</item>
        /// <item>Agencia que tramita al cerrar (GLS…): En curso (0) = aún no se ha mandado → libre, viaja en el cierre;
        /// Tramitado o más = ya cerrado → solo en Nesto, y hay que pedírselo a la agencia.</item>
        /// </list>
        /// «Rehusar» queda fuera: el paquete ya lo tiene la agencia de vuelta y es una operación de contabilidad.
        /// </summary>
        private async Task<ReenvioAgencia> ResolverAgenciaAsync(EnviosAgencia envio, ModificarDatosEnvioDTO datos)
        {
            ReenvioAgencia sinLlamada = new ReenvioAgencia();
            if (datos.Rehusar || !CambiaLoQueLeyoLaAgencia(envio, datos))
            {
                return sinLlamada;
            }
            if (EsCambioSoloDeReembolsoDeUnDevuelto(envio, datos))
            {
                // Sugerencia 544 (Aida, 08/10/26): un envío devuelto a origen nunca va a cobrar el reembolso,
                // así que quitarlo (o cambiarlo) es contabilidad nuestra: sin llamar a la agencia, cuya
                // etiqueta ya no está viva.
                return new ReenvioAgencia { NombreAgencia = NombreAgencia(envio), Aviso = AVISO_REEMBOLSO_DEVUELTO };
            }
            if (EsCambioSoloDeReembolsoDeUnEntregadoSinPagar(envio, datos))
            {
                // NestoAPI#809 (Aida, transferencia CTT 20261103_002; Carlos 04/11/26): la agencia ya cobró lo que cobró y nos
                // lo va a pagar; el reembolso se iguala a eso en Nesto para que «Contabilizar reembolsos» cuadre. La etiqueta ya
                // no está viva: sin llamar a la agencia. Recontabiliza como cualquier cambio manual (Deshago + Rehago).
                return new ReenvioAgencia { NombreAgencia = NombreAgencia(envio), Aviso = AVISO_REEMBOLSO_ENTREGADO };
            }
            if (EstaEntregadoORecogido(envio))
            {
                throw new NestoBusinessException($"El envío {envio.Numero} ya está entregado/recogido: el siguiente albarán crea un envío " +
                    "nuevo con su propio retorno/reembolso.") { StatusCode = System.Net.HttpStatusCode.Conflict };
            }
            if (!TieneEtiquetaViva(envio))
            {
                return sinLlamada;
            }

            IAgenciaRemota agencia = _fabricaAgencias?.Crear(envio.Agencia);
            string nombre = NombreAgencia(envio);
            if (agencia == null)
            {
                return new ReenvioAgencia
                {
                    NombreAgencia = nombre,
                    Aviso = envio.Estado == Constantes.Agencias.ESTADO_EN_CURSO
                        ? $"El cambio viajará a {nombre} en el cierre del día"
                        : AVISO_PEDIR_A_LA_AGENCIA
                };
            }

            // Lo que más falla al contabilizar se mira ANTES de llamar: con la agencia ya cambiada no hay vuelta atrás.
            if (datos.Reembolso != envio.Reembolso && !RepartoPropio.ReembolsoRepartoPropio.EsAgenciaRepartoPropio(envio.Agencia)
                && string.IsNullOrWhiteSpace(envio.AgenciasTransporte?.CuentaReembolsos))
            {
                throw new NestoBusinessException("Esta agencia no tiene establecida una cuenta de reembolsos. No se puede contabilizar.");
            }

            DatosEnvioRemoto remotos = DatosEnvioRemoto.DesdeEnvio(envio);
            remotos.Reembolso = datos.Reembolso;
            remotos.Retorno = datos.Retorno;
            remotos.Servicio = datos.Servicio ?? envio.Servicio;
            string albaranAnterior = envio.CodigoBarras.Trim();

            ResultadoTramitacionRemota resultado;
            try
            {
                resultado = await agencia.ModificarYEtiquetarAsync(remotos, albaranAnterior).ConfigureAwait(false);
            }
            catch (AgenciaRemotaException ex)
            {
                await AuditarAsync(envio, agencia, false, ex.Message).ConfigureAwait(false);
                if (FallosAgenciaRemota.NoResponde(ex))
                {
                    // Sugerencia 507: «CTT no responde ahora mismo…» (Codigo AGENCIA_NO_RESPONDE) en vez del texto crudo. CTT
                    // modifica anulando y registrando un albarán nuevo: con un timeout pudo crearlo, como en el alta.
                    bool puedeHaberseCreado = agencia.ModificarCreaEnvioNuevo && FallosAgenciaRemota.EsTimeout(ex);
                    throw new NestoBusinessException(FallosAgenciaRemota.MensajeNoResponde(nombre, puedeHaberseCreado),
                        new ErrorContext { ErrorCode = FallosAgenciaRemota.CODIGO_NO_RESPONDE, Empresa = envio.Empresa?.Trim() }, ex)
                    { StatusCode = System.Net.HttpStatusCode.BadGateway };
                }
                throw new NestoBusinessException($"{nombre} no ha aceptado el cambio del envío {envio.Numero}: {ex.Message}")
                { StatusCode = System.Net.HttpStatusCode.BadGateway };
            }
            if (resultado == null || string.IsNullOrWhiteSpace(resultado.Albaran))
            {
                string motivo = resultado?.Error ?? "sin respuesta";
                await AuditarAsync(envio, agencia, false, motivo).ConfigureAwait(false);
                throw new NestoBusinessException($"{nombre} no ha aceptado el cambio del envío {envio.Numero}: {motivo}")
                { StatusCode = System.Net.HttpStatusCode.BadGateway };
            }
            // Con albarán la agencia SÍ lo aplicó, aunque la etiqueta fallara (igual que en /Modificar).
            await AuditarAsync(envio, agencia, resultado.Exito, resultado.Exito ? null : resultado.Error).ConfigureAwait(false);

            bool albaranNuevo = resultado.Albaran.Trim() != albaranAnterior;
            string aviso = albaranNuevo
                ? $"Reenviado a {nombre} con albarán nuevo {resultado.Albaran.Trim()} (el {albaranAnterior} queda anulado): pega la etiqueta nueva en el paquete"
                : $"Modificado en {nombre} (albarán {albaranAnterior}): pega la etiqueta reimpresa en el paquete";
            if (!resultado.Exito || string.IsNullOrEmpty(resultado.Etiqueta?.Contenido))
            {
                aviso += $". {nombre} no ha devuelto la etiqueta: reimprímela desde Agencias" +
                    (string.IsNullOrWhiteSpace(resultado.Error) ? string.Empty : $" ({resultado.Error})");
            }
            return new ReenvioAgencia { Resultado = resultado, AlbaranNuevo = albaranNuevo, NombreAgencia = nombre, Aviso = aviso };
        }

        /// <summary>El texto de siempre de Nesto (#512): en una agencia sin modificación remota el cambio solo queda en Nesto.</summary>
        internal const string AVISO_PEDIR_A_LA_AGENCIA = "El cambio solo se ha guardado en Nesto: NO se avisa a la agencia ni se modifica " +
            "nada en su sistema. Pídaselo a la agencia por correo o por teléfono.";

        /// <summary>Sugerencia 544: lo que se le dice al usuario al cambiar el reembolso de un envío devuelto.</summary>
        internal const string AVISO_REEMBOLSO_DEVUELTO = "Envío devuelto: el reembolso se cambia solo en Nesto, sin avisar a la agencia.";

        /// <summary>NestoAPI#809: lo que se le dice al usuario al cambiar el reembolso de un envío entregado y sin pagar por la agencia.</summary>
        internal const string AVISO_REEMBOLSO_ENTREGADO = "Envío entregado: el reembolso se cambia solo en Nesto (lo que cobró la agencia), sin avisar a la agencia.";

        /// <summary>Sugerencia 544: lo que queda en la historia cuando el seguimiento quita el reembolso de un devuelto.</summary>
        internal const string OBSERVACIONES_REEMBOLSO_DEVUELTO = "Reembolso quitado automáticamente: envío devuelto a origen";

        /// <summary>
        /// Sugerencia 544 (decisión de Carlos, 08/10/26): en un envío DEVUELTO (Estado 4) se puede cambiar el
        /// reembolso, y solo el reembolso: retorno y servicio siguen bloqueados como en entregados y recogidos.
        /// Se mira el Estado grabado (no FechaRetornoRecibido): un devuelto cuyo paquete ya ha vuelto al almacén
        /// sigue sin cobrar nada.
        /// </summary>
        internal static bool EsCambioSoloDeReembolsoDeUnDevuelto(EnviosAgencia envio, ModificarDatosEnvioDTO datos)
            => envio.Estado == Constantes.Agencias.ESTADO_DEVUELTO
            && envio.Reembolso != datos.Reembolso
            && envio.Retorno == datos.Retorno
            && (!datos.Servicio.HasValue || datos.Servicio.Value == envio.Servicio);

        /// <summary>
        /// NestoAPI#809 (Carlos 04/11/26): en un envío ENTREGADO (Estado 2) cuyo reembolso aún no ha pagado la agencia
        /// (FechaPagoReembolso null) se puede cambiar el reembolso, y solo el reembolso, para dejarlo en lo que cobró de verdad
        /// la agencia. Retorno y servicio siguen bloqueados (409). El reparto propio no entra: su reembolso lo cobra nuestro
        /// repartidor y nace con FechaPagoReembolso (#778), así que sigue como estaba.
        /// </summary>
        internal static bool EsCambioSoloDeReembolsoDeUnEntregadoSinPagar(EnviosAgencia envio, ModificarDatosEnvioDTO datos)
            => envio.Estado == Constantes.Agencias.ESTADO_ENTREGADO
            && !envio.FechaPagoReembolso.HasValue
            && !RepartoPropio.ReembolsoRepartoPropio.EsAgenciaRepartoPropio(envio.Agencia)
            && envio.Reembolso != datos.Reembolso
            && envio.Retorno == datos.Retorno
            && (!datos.Servicio.HasValue || datos.Servicio.Value == envio.Servicio);

        /// <summary>
        /// Sugerencia 544: un envío devuelto a origen con reembolso pendiente de cobrar (positivo y sin pagar
        /// por la agencia) es un reembolso que no llegará nunca.
        /// </summary>
        internal static bool DebeQuitarseReembolsoPorDevuelto(EnviosAgencia envio)
            => envio != null
            && envio.Estado == Constantes.Agencias.ESTADO_DEVUELTO
            && envio.Reembolso > 0
            && !RepartoPropio.ReembolsoRepartoPropio.PagadoPorLaAgencia(envio);

        /// <summary>
        /// Sugerencia 544: el seguimiento ha pasado el envío a DEVUELTO y ningún devuelto cobra reembolso, así
        /// que se quita por la MISMA vía que el cambio manual (<see cref="ModificarDatosAsync"/>: historia,
        /// desliquidar el S/Pago si liquidaba algo, «Deshago» en _Reembolso y prdContabilizar), sin llamar a
        /// la agencia. Devuelve null si el envío no está en ese caso (no existe, no está devuelto, no tiene
        /// reembolso positivo o ya está pagado por la agencia).
        /// </summary>
        public async Task<ResultadoModificacionEnvio> QuitarReembolsoDevueltoAsync(int numeroEnvio, string usuario)
        {
            List<EnviosAgencia> envios = await _db.EnviosAgencias
                .Where(e => e.Numero == numeroEnvio)
                .ToListAsync()
                .ConfigureAwait(false);
            EnviosAgencia envio = envios.SingleOrDefault();
            if (!DebeQuitarseReembolsoPorDevuelto(envio))
            {
                return null;
            }
            ModificarDatosEnvioDTO datos = new ModificarDatosEnvioDTO
            {
                Reembolso = 0,
                Retorno = envio.Retorno,
                Estado = envio.Estado,
                FechaEntrega = envio.FechaEntrega,
                Observaciones = OBSERVACIONES_REEMBOLSO_DEVUELTO
            };
            return await ModificarDatosAsync(numeroEnvio, datos, usuario).ConfigureAwait(false);
        }

        /// <summary>Texto que marca en el historial y en Modificaciones un cambio hecho solo en Nesto con la confirmación de la agencia.</summary>
        public const string PREFIJO_CAMBIO_CONFIRMADO_AGENCIA = "Cambio confirmado por la agencia por teléfono: ";

        /// <summary>
        /// NestoAPI#725 (Carlos, 28/10/26): guarda un cambio de datos que ya viajaron a la agencia (CTT, Innovatrans) SIN
        /// reenviarlo, porque el usuario confirma que la agencia se lo ha confirmado por teléfono. Queda marcado: una fila en
        /// EnviosHistoria (lo que lee GET api/EnviosAgencias/{id}/Historia) y otra en Modificaciones por cada dato, con el texto
        /// de la confirmación y el usuario; el descuadre, si lo hay, es imputable a la agencia. Si cambia el reembolso, se
        /// contabiliza como en «Modificar datos» (<see cref="ContabilizarModificacionReembolsoAsync"/>). Todo en una transacción:
        /// <paramref name="guardarEnvio"/> es el guardado del envío que hace el llamante (el PUT) y su SaveChanges escribe
        /// también la historia y las modificaciones. <paramref name="estadoAnterior"/> es el Estado grabado ANTES del PUT (sin
        /// tramitar no se contabiliza nada: <see cref="SinTramitarNoHayReembolsoContabilizado"/>). Devuelve el asiento del
        /// reembolso (0 si no cambia o no tocaba).
        /// </summary>
        public async Task<int> GuardarCambioConfirmadoPorAgenciaAsync(int numeroEnvio, IList<DatosQueViajaronALaAgencia.CampoCambiado> cambios,
            short estadoAnterior, decimal reembolsoAnterior, decimal reembolsoNuevo, string confirmacion, string usuario, Func<Task> guardarEnvio)
        {
            if (cambios == null || cambios.Count == 0)
            {
                throw new ArgumentException("No hay cambios que registrar.", nameof(cambios));
            }
            if (guardarEnvio == null)
            {
                throw new ArgumentNullException(nameof(guardarEnvio));
            }
            DateTime ahora = DateTime.Now;
            return await _transaccion.EjecutarAsync(_db, async () =>
            {
                foreach (EnvioHistoria fila in HistoriaCambioConfirmado(numeroEnvio, cambios, confirmacion, usuario, ahora))
                {
                    _ = _db.EnviosHistorias.Add(fila);
                }
                foreach (Modificacion fila in ModificacionesCambioConfirmado(numeroEnvio, cambios, confirmacion, usuario))
                {
                    _ = _db.Modificaciones.Add(fila);
                }
                await guardarEnvio().ConfigureAwait(false);

                if (reembolsoAnterior == reembolsoNuevo || !cambios.Any(c => c.Campo == CAMPO_REEMBOLSO))
                {
                    return 0;
                }
                // Where + ToListAsync, nunca SingleOrDefaultAsync con Include: ver la nota de TramitarAsync (Limit1). Si el envío
                // ya lo sigue el contexto (el PUT), EF devuelve esa misma instancia, ya guardada, con la agencia y la empresa.
                List<EnviosAgencia> envios = await _db.EnviosAgencias
                    .Include(e => e.AgenciasTransporte)
                    .Include(e => e.Empresa1)
                    .Where(e => e.Numero == numeroEnvio)
                    .ToListAsync()
                    .ConfigureAwait(false);
                EnviosAgencia envio = envios.SingleOrDefault() ?? throw new NestoBusinessException($"No existe el envío {numeroEnvio}.");
                return await ContabilizarModificacionReembolsoAsync(envio, estadoAnterior, reembolsoAnterior, reembolsoNuevo, usuario).ConfigureAwait(false);
            }).ConfigureAwait(false);
        }

        private const string CAMPO_REEMBOLSO = "Reembolso";

        /// <summary>NestoAPI#725: una fila de EnviosHistoria por dato, con el valor anterior (máx. 50) y la confirmación.</summary>
        internal static List<EnvioHistoria> HistoriaCambioConfirmado(int numeroEnvio, IEnumerable<DatosQueViajaronALaAgencia.CampoCambiado> cambios,
            string confirmacion, string usuario, DateTime ahora)
            => cambios.Select(c => new EnvioHistoria
            {
                NumeroEnvio = numeroEnvio,
                Campo = Acotar(c.Campo, 50),
                ValorAnterior = Acotar(c.Anterior ?? string.Empty, 50),
                Observaciones = $"{PREFIJO_CAMBIO_CONFIRMADO_AGENCIA}{confirmacion?.Trim()}. Nuevo valor: {c.Nuevo}. No se ha reenviado a la agencia.",
                Usuario = Acotar(usuario, 50),
                FechaModificacion = ahora
            }).ToList();

        /// <summary>NestoAPI#725: una fila de Modificaciones (Tabla EnviosAgencia) por dato, con anterior, nuevo, confirmación y usuario.</summary>
        internal static List<Modificacion> ModificacionesCambioConfirmado(int numeroEnvio, IEnumerable<DatosQueViajaronALaAgencia.CampoCambiado> cambios,
            string confirmacion, string usuario)
            => cambios.Select(c => new Modificacion
            {
                Tabla = "EnviosAgencia",
                Anterior = $"Envío {numeroEnvio} {c.Campo}={c.Anterior}",
                Nuevo = $"Envío {numeroEnvio} {c.Campo}={c.Nuevo} ({PREFIJO_CAMBIO_CONFIRMADO_AGENCIA.TrimEnd()} {confirmacion?.Trim()}; usuario {usuario})",
                // La columna la rellena la BD (Computed); el usuario del token va también en Nuevo.
                Usuario = Acotar(usuario, 50)
            }).ToList();

        private static string Acotar(string valor, int maximo)
            => valor == null || valor.Length <= maximo ? valor : valor.Substring(0, maximo);

        /// <summary>Retorno, reembolso o servicio: lo que la agencia leyó al registrar el envío.</summary>
        internal static bool CambiaLoQueLeyoLaAgencia(EnviosAgencia envio, ModificarDatosEnvioDTO datos)
            => envio.Reembolso != datos.Reembolso
            || envio.Retorno != datos.Retorno
            || (datos.Servicio.HasValue && datos.Servicio.Value != envio.Servicio);

        /// <summary>
        /// Entregado (2), devuelto a origen (4) o cerrado a mano (5, NestoAPI#676: terminado aunque la agencia no lo
        /// confirmara) según el Estado grabado (lo pone el poll de seguimiento o el usuario), o con el retorno ya
        /// recibido en el almacén (FechaRetornoRecibido). Se mira el estado ANTERIOR al cambio: marcar a la vez
        /// «entregado» y otro retorno no se bloquea a sí mismo.
        /// </summary>
        internal static bool EstaEntregadoORecogido(EnviosAgencia envio)
            => envio.Estado == Constantes.Agencias.ESTADO_ENTREGADO
            || envio.Estado == Constantes.Agencias.ESTADO_DEVUELTO
            || envio.Estado == Constantes.Agencias.ESTADO_CERRADO_A_MANO
            || envio.FechaRetornoRecibido.HasValue;

        /// <summary>Etiqueta viva: registrada (código de barras y Estado ≥ 0) y no entregada ni recogida.</summary>
        internal static bool TieneEtiquetaViva(EnviosAgencia envio)
            => !string.IsNullOrWhiteSpace(envio.CodigoBarras)
            && envio.Estado >= Constantes.Agencias.ESTADO_EN_CURSO
            && !EstaEntregadoORecogido(envio);

        private static string NombreAgencia(EnviosAgencia envio)
        {
            if (Gls.AgenciasGls.Es(envio.Agencia))
            {
                return "GLS";
            }
            string nombre = envio.AgenciasTransporte?.Nombre?.Trim();
            return string.IsNullOrEmpty(nombre) ? "la agencia" : nombre;
        }

        private async Task AuditarAsync(EnviosAgencia envio, IAgenciaRemota agencia, bool exito, string error)
        {
            if (_auditarOperacionRemota == null)
            {
                return;
            }
            try
            {
                await _auditarOperacionRemota(envio, agencia, exito, error).ConfigureAwait(false);
            }
            catch
            {
                // Best-effort, como AuditarOperacion: la auditoría nunca cambia el resultado.
            }
        }

        private static EnvioHistoria FilaHistoria(EnviosAgencia envio, ModificarDatosEnvioDTO datos, string usuario, DateTime ahora, string campo, string valorAnterior)
            => new EnvioHistoria
            {
                NumeroEnvio = envio.Numero,
                Campo = campo,
                ValorAnterior = valorAnterior,
                Observaciones = datos.Observaciones,
                Usuario = usuario,
                FechaModificacion = ahora
            };

        /// <summary>Una fila de EnviosHistoria por campo que cambia, con el valor ANTERIOR en el formato del cliente.</summary>
        internal static List<EnvioHistoria> ConstruirHistoria(EnviosAgencia envio, ModificarDatosEnvioDTO datos, string usuario, DateTime ahora)
        {
            List<EnvioHistoria> historia = new List<EnvioHistoria>();
            void Anotar(string campo, string valorAnterior)
            {
                historia.Add(FilaHistoria(envio, datos, usuario, ahora, campo, valorAnterior));
            }
            if (envio.Reembolso != datos.Reembolso)
            {
                Anotar("Reembolso", envio.Reembolso.ToString("C", CASTELLANO));
            }
            if (envio.Retorno != datos.Retorno)
            {
                Anotar("Retorno", string.IsNullOrWhiteSpace(datos.RetornoAnteriorDescripcion) ? envio.Retorno.ToString() : datos.RetornoAnteriorDescripcion);
            }
            if (envio.Estado != datos.Estado)
            {
                Anotar("Estado", envio.Estado.ToString());
            }
            if (envio.FechaEntrega != datos.FechaEntrega)
            {
                Anotar("FechaEntrega", envio.FechaEntrega?.ToString(CASTELLANO));
            }
            if (datos.Servicio.HasValue && datos.Servicio.Value != envio.Servicio)
            {
                Anotar("Servicio", envio.Servicio.ToString());
            }
            return historia;
        }

        internal static void AplicarCambios(EnviosAgencia envio, ModificarDatosEnvioDTO datos)
        {
            envio.Reembolso = datos.Reembolso;
            envio.Retorno = datos.Retorno;
            envio.Estado = datos.Estado;
            envio.FechaEntrega = datos.FechaEntrega;
            if (datos.Servicio.HasValue)
            {
                envio.Servicio = datos.Servicio.Value;
            }
            // NestoAPI#778: si el reparto propio pasa a tener reembolso, nace pagado.
            RepartoPropio.ReembolsoRepartoPropio.AplicarFechaPago(envio);
        }

        /// <summary>
        /// 04/12/26 (envío 251932 de CTT, pedido 932456): un envío que aún no estaba tramitado (pendiente o en curso, aunque
        /// tenga la etiqueta registrada en la agencia) no tiene nada contabilizado del reembolso: se contabiliza (o se difiere,
        /// #742) al tramitar, con el importe que tenga entonces. Cambiarle el reembolso no deshace ni rehace nada; antes se
        /// apuntaba un «Deshago» de 645,06 € que nunca se había contabilizado y descuadraba la 55500092. Se mira el estado
        /// ANTERIOR al cambio (el que tenía al llegar la petición), no el que se graba con ella.
        /// </summary>
        internal static bool SinTramitarNoHayReembolsoContabilizado(short estadoAnterior)
            => estadoAnterior < Constantes.Agencias.ESTADO_TRAMITADO;

        /// <summary>
        /// Calcado de <c>AgenciasViewModel.contabilizarModificacionReembolso</c>: se desliquida el pago
        /// anterior si estaba liquidado, se deshace (debe, asiento 1) y se rehace (haber, asiento 2)
        /// en el diario _Reembolso. Devuelve el asiento (0 si no había nada que apuntar, o si el envío aún no estaba
        /// tramitado: <see cref="SinTramitarNoHayReembolsoContabilizado"/>).
        /// </summary>
        internal async Task<int> ContabilizarModificacionReembolsoAsync(EnviosAgencia envio, short estadoAnterior, decimal importeAnterior, decimal importeNuevo, string usuario)
        {
            if (SinTramitarNoHayReembolsoContabilizado(estadoAnterior))
            {
                return 0;
            }
            // NestoAPI#742: si el reembolso está diferido y aún sin contabilizar, no hay nada que deshacer ni rehacer: basta con
            // el campo, y al entregarse se contabiliza el importe nuevo. Así un devuelto (Sugerencia 544) se queda sin reembolso
            // sin un solo apunte (decisión 2 de Carlos: los devueltos no se contabilizan nunca).
            if (await ReembolsoPendienteDeContabilizarAsync(envio.Numero).ConfigureAwait(false))
            {
                return 0;
            }
            // 20/11/26 (envío 251237, Alfredo): el reembolso del reparto propio no se contabiliza ni al tramitar ni al cambiarlo; lo
            // cobra nuestro repartidor y se apunta al entregar contra su caja (#739). La agencia 14 no tiene CuentaReembolsos y
            // cambiar el reembolso de un envío suyo ya tramitado daba 400 «no tiene establecida una cuenta de reembolsos».
            if (RepartoPropio.ReembolsoRepartoPropio.EsAgenciaRepartoPropio(envio.Agencia))
            {
                return 0;
            }
            if (envio.AgenciasTransporte == null || string.IsNullOrWhiteSpace(envio.AgenciasTransporte.CuentaReembolsos))
            {
                throw new NestoBusinessException("Esta agencia no tiene establecida una cuenta de reembolsos. No se puede contabilizar.");
            }

            ExtractoCliente movimientoDesliq = await CalcularMovimientoDesliqAsync(envio, importeAnterior).ConfigureAwait(false);
            if (movimientoDesliq != null && movimientoDesliq.Importe != movimientoDesliq.ImportePdte)
            {
                await _procedimientos.DesliquidarAsync(_db, envio.Empresa.Trim(), movimientoDesliq.Nº_Orden).ConfigureAwait(false);
            }

            DateTime hoy = _hoy();
            List<PreContabilidad> lineas = new List<PreContabilidad>();
            if (importeAnterior != 0)
            {
                lineas.Add(ConstruirApunteModificacionReembolso(envio, "Deshago", asiento: 1, debe: importeAnterior, haber: 0,
                    liquidado: movimientoDesliq?.Nº_Orden, hoy, usuario));
            }
            // Paridad con el cliente: el movimiento a liquidar se elige con el reembolso ANTERIOR (el
            // objeto que pasaba el ViewModel aún no tenía el nuevo), y solo si queda pendiente positivo.
            ExtractoCliente movimientoLiq = await CalcularMovimientoLiqAsync(envio, importeAnterior).ConfigureAwait(false);
            if (importeNuevo != 0)
            {
                lineas.Add(ConstruirApunteModificacionReembolso(envio, "Rehago", asiento: 2, debe: 0, haber: importeNuevo,
                    liquidado: movimientoLiq != null && movimientoLiq.ImportePdte > 0 ? movimientoLiq.Nº_Orden : (int?)null, hoy, usuario));
            }
            if (lineas.Count == 0)
            {
                return 0;
            }

            _ = await _contabilidad.CrearLineas(_db, lineas).ConfigureAwait(false);
            int asientoContable = await _contabilidad
                .ContabilizarDiario(_db, envio.Empresa.Trim(), Constantes.Contabilidad.Diarios.DIARIO_REEMBOLSOS, usuario)
                .ConfigureAwait(false);
            if (asientoContable <= 0)
            {
                throw new Exception($"No se ha podido contabilizar la modificación del reembolso del envío {envio.Numero}.");
            }
            return asientoContable;
        }

        /// <summary>Apunte de deshago/rehago, campo a campo como en el cliente (con los "varios" de la empresa).</summary>
        internal static PreContabilidad ConstruirApunteModificacionReembolso(EnviosAgencia envio, string prefijo, int asiento,
            decimal debe, decimal haber, int? liquidado, DateTime hoy, string usuario)
        {
            Empresa empresa = envio.Empresa1;
            string concepto = $"{prefijo} Reembolso {envio.Pedido} a {envio.AgenciasTransporte?.Nombre?.Trim()} c/{envio.Cliente?.Trim()}";
            return new PreContabilidad
            {
                Empresa = envio.Empresa.Trim(),
                Diario = Constantes.Contabilidad.Diarios.DIARIO_REEMBOLSOS,
                Asiento = asiento,
                TipoApunte = Constantes.ExtractosCliente.TiposApunte.PAGO,
                TipoCuenta = Constantes.Contabilidad.TiposCuenta.CLIENTE,
                Nº_Cuenta = envio.Cliente.Trim(),
                Contacto = envio.Contacto?.Trim(),
                Fecha = hoy,
                FechaVto = hoy,
                Debe = debe,
                Haber = haber,
                Concepto = concepto.Length > 50 ? concepto.Substring(0, 50) : concepto,
                Contrapartida = envio.AgenciasTransporte.CuentaReembolsos.Trim(),
                Asiento_Automático = false,
                FormaPago = empresa?.FormaPagoEfectivo,
                Vendedor = envio.Vendedor,
                Nº_Documento = envio.Pedido.ToString(),
                Delegación = empresa?.DelegaciónVarios,
                FormaVenta = empresa?.FormaVentaVarios,
                Liquidado = liquidado,
                Usuario = usuario,
                Fecha_Modificación = DateTime.Now
            };
        }

        /// <summary>
        /// El PAGO que se contabilizó al tramitar (por concepto, fecha e importe), para desliquidarlo. NestoAPI#742: si se
        /// contabilizó al ENTREGAR, su fecha es la que guardó el registro, no la de tramitar.
        /// </summary>
        private async Task<ExtractoCliente> CalcularMovimientoDesliqAsync(EnviosAgencia envio, decimal importeAnterior)
        {
            string concepto = GenerarConcepto(envio);
            decimal importe = -importeAnterior;
            RegistroReembolsoAlEntregar registro = _reembolsosAlEntregar == null
                ? null
                : await _reembolsosAlEntregar.LeerAsync(envio.Numero).ConfigureAwait(false);
            DateTime fechaApunte = registro?.FechaContable ?? envio.Fecha;
            List<ExtractoCliente> movimientos = await _db.ExtractosCliente
                .Where(e => e.Empresa == envio.Empresa && e.Número == envio.Cliente && e.Contacto == envio.Contacto
                    && e.Fecha == fechaApunte && e.TipoApunte == Constantes.ExtractosCliente.TiposApunte.PAGO
                    && e.Concepto == concepto && e.Importe == importe)
                .ToListAsync()
                .ConfigureAwait(false);
            return movimientos.LastOrDefault();
        }

        /// <summary>
        /// NestoAPI#773 (tarjeta que liquida): el movimiento del extracto que liquidaría el reembolso del envío por ese importe, con
        /// la MISMA elección que el cobro en efectivo (<see cref="ContabilizarReembolsoAsync(EnviosAgencia, string, decimal?, string)"/>).
        /// Null si no hay ninguno (cliente especial o nada pendiente). Solo lee.
        /// </summary>
        public Task<ExtractoCliente> BuscarMovimientoALiquidarAsync(EnviosAgencia envio, decimal importe)
            => CalcularMovimientoLiqAsync(envio, importe, envio.Empresa);

        /// <summary>NestoAPI#801: lo mismo buscando en una empresa explícita (la del pedido en el reparto propio). Null = la del envío.</summary>
        public Task<ExtractoCliente> BuscarMovimientoALiquidarAsync(EnviosAgencia envio, decimal importe, string empresa)
            => CalcularMovimientoLiqAsync(envio, importe, EmpresaDelCobro(envio, empresa));

        private Task<ExtractoCliente> CalcularMovimientoLiqAsync(EnviosAgencia envio, decimal reembolso)
            => CalcularMovimientoLiqAsync(envio, reembolso, envio.Empresa);

        private async Task<ExtractoCliente> CalcularMovimientoLiqAsync(EnviosAgencia envio, decimal reembolso, string empresa)
        {
            string cliente = envio.Cliente?.Trim();
            if (cliente == Constantes.ClientesEspeciales.AMAZON || cliente == Constantes.ClientesEspeciales.TIENDA_ONLINE)
            {
                return null;
            }
            List<ExtractoCliente> movimientos = await LeerExtractoPendienteAsync(empresa, envio.Cliente, reembolso > 0).ConfigureAwait(false);
            return ElegirMovimientoLiq(movimientos, reembolso, _hoy());
        }

        /// <summary>
        /// Apunte de PreContabilidad del reembolso, campo a campo como lo construía el cliente
        /// (Nesto: <c>AgenciaService.ContabilizarReembolso</c>). Es el contrato que fija el test de
        /// paridad, porque una sola diferencia aquí descuadra la contabilidad. Lo único que no es
        /// puro es <c>Fecha Modificación</c>, que es la marca de CUÁNDO se escribió la fila (y por
        /// eso va con la hora, a diferencia de <c>Fecha</c>, que es la fecha contable).
        ///
        /// El USUARIO hay que ponerlo a mano, y es justo lo que faltaba (31/08/2026, primer día
        /// del piloto de tramitación por API): `PreContabilidad.Usuario` es NOT NULL con DEFAULT
        /// `suser_sname()`. Desde Nesto viejo el default lo rellenaba SQL Server con las
        /// credenciales Windows del usuario; por la API, EF6 VALIDA ANTES DE ENVIAR, ve el campo
        /// obligatorio vacío y revienta con "El campo Usuario es obligatorio" — la sentencia no
        /// llega nunca al servidor y el default no tiene ocasión de actuar.
        ///
        /// Efecto: la agencia aceptaba el envío pero el reembolso no se contabilizaba y el envío
        /// se quedaba ABIERTO. Exactamente la señal de alarma que buscábamos (agencia OK + envío
        /// sin cerrar), y solo en los envíos CON reembolso.
        ///
        /// Se pone el usuario del Identity, que además es mejor dato que el `suser_sname()` de
        /// antes: identifica a la persona, no a la cuenta con la que se conecta la aplicación.
        /// </summary>
        internal static PreContabilidad ConstruirApunteReembolso(EnviosAgencia envio, ExtractoCliente movimientoLiq, DateTime hoy, string usuario)
            => ConstruirApunteReembolso(envio, movimientoLiq, hoy, usuario, envio.Empresa, envio.Empresa1);

        /// <summary>
        /// NestoAPI#801: el mismo apunte en otra empresa (la del pedido en el reparto propio), con los datos «varios» y la forma de
        /// pago en efectivo de ESA empresa.
        /// </summary>
        internal static PreContabilidad ConstruirApunteReembolso(EnviosAgencia envio, ExtractoCliente movimientoLiq, DateTime hoy, string usuario,
            string codigoEmpresa, Empresa empresa)
        {
            PreContabilidad linea = new PreContabilidad
            {
                Empresa = codigoEmpresa.Trim(),
                Diario = Constantes.Contabilidad.Diarios.DIARIO_REEMBOLSOS,
                TipoApunte = Constantes.ExtractosCliente.TiposApunte.PAGO,
                TipoCuenta = Constantes.Contabilidad.TiposCuenta.CLIENTE,
                Nº_Cuenta = envio.Cliente.Trim(),
                Contacto = envio.Contacto.Trim(),
                // La fecha es la de HOY, no la del envío: la etiqueta puede ser del día anterior.
                Fecha = hoy,
                FechaVto = hoy,
                Haber = envio.Reembolso,
                Concepto = GenerarConcepto(envio),
                // Null-safe por el reparto propio (#739): su agencia no tiene cuenta y la sobrecarga con cuenta la pisa.
                Contrapartida = envio.AgenciasTransporte?.CuentaReembolsos?.Trim(),
                Asiento_Automático = false,
                FormaPago = empresa?.FormaPagoEfectivo,
                Vendedor = envio.Vendedor,
                Usuario = usuario,
                // MISMA trampa que Usuario, y la de al lado en la tabla: `Fecha Modificación` es
                // NOT NULL con DEFAULT (getdate()), pero la propiedad es DateTime no nullable, así
                // que sin asignarla EF manda 01/01/0001 — y SQL Server no puede convertir ese
                // datetime2 a datetime, cuyo mínimo es 1753. El default no llega a actuar nunca.
                //
                // No se vio el 31/08 a la vez que el Usuario porque la VALIDACIÓN de EF cortaba
                // antes de llegar al SQL: arreglado el primero, apareció el segundo. Comprobado
                // que ya no queda ningún otro campo obligatorio sin asignar (Nº Orden es identity,
                // Debe y CajaLiquidada valen con su valor por defecto de C#).
                Fecha_Modificación = DateTime.Now
            };

            if (movimientoLiq == null)
            {
                // Sin movimiento que liquidar (cliente especial, o no se encontró la deuda): el pago
                // queda suelto contra el pedido, con los datos "varios" de la empresa.
                linea.Nº_Documento = envio.Pedido.ToString();
                linea.Delegación = empresa?.DelegaciónVarios;
                linea.FormaVenta = empresa?.FormaVentaVarios;
            }
            else
            {
                linea.Nº_Documento = movimientoLiq.Nº_Documento;
                linea.Liquidado = movimientoLiq.Nº_Orden;
                linea.Delegación = movimientoLiq.Delegación;
                linea.FormaVenta = movimientoLiq.FormaVenta;
                linea.Ruta = movimientoLiq.Ruta;
                linea.Efecto = movimientoLiq.Efecto;
            }
            return linea;
        }

        /// <summary>Concepto del apunte, recortado a los 50 caracteres que admite la columna.</summary>
        internal static string GenerarConcepto(EnviosAgencia envio)
        {
            string concepto = $"S/Pago pedido {envio.Pedido} a {envio.AgenciasTransporte?.Nombre?.Trim()} c/{envio.Cliente?.Trim()}";
            return concepto.Length > 50 ? concepto.Substring(0, 50) : concepto;
        }

        /// <summary>
        /// Carlos 09/11/26: en el reparto propio, «a Miguel» (el repartidor que cobra, sin dominio) en vez de «a Reparto propio»;
        /// sin repartidor, el nombre de la agencia (y si tampoco, «Reparto propio»). Las demás agencias, como siempre.
        /// <para>Solo para el apunte del cobro: la búsqueda del pago a desliquidar (<see cref="CalcularMovimientoDesliqAsync"/>)
        /// sigue con <see cref="GenerarConcepto(EnviosAgencia)"/>, pero no llega al reparto propio (su agencia no tiene
        /// CuentaReembolsos y la modificación del reembolso se corta antes).</para>
        /// </summary>
        internal static string GenerarConcepto(EnviosAgencia envio, string repartidor)
        {
            if (!EsRepartoPropio(envio))
            {
                return GenerarConcepto(envio);
            }
            string nombre = UsuarioAuditoriaHelper.SinDominio(repartidor);
            if (string.IsNullOrWhiteSpace(nombre))
            {
                nombre = envio.AgenciasTransporte?.Nombre?.Trim();
            }
            if (string.IsNullOrWhiteSpace(nombre))
            {
                nombre = NOMBRE_REPARTO_PROPIO;
            }
            string concepto = $"S/Pago pedido {envio.Pedido} a {nombre} c/{envio.Cliente?.Trim()}";
            return concepto.Length > 50 ? concepto.Substring(0, 50) : concepto;
        }

        internal const string NOMBRE_REPARTO_PROPIO = "Reparto propio";

        private static bool EsRepartoPropio(EnviosAgencia envio)
            => envio.Agencia == Constantes.Agencias.AGENCIA_REPARTO_PROPIO
                || envio.AgenciasTransporte?.Numero == Constantes.Agencias.AGENCIA_REPARTO_PROPIO;

        /// <summary>NestoAPI#801: la empresa explícita (recortada) o, sin ella, la del envío (sin recortar, como siempre).</summary>
        private static string EmpresaDelCobro(EnviosAgencia envio, string empresa)
            => string.IsNullOrWhiteSpace(empresa) ? envio.Empresa : empresa.Trim();

        /// <summary>
        /// La ficha de la empresa del apunte (forma de pago en efectivo, delegación y forma de venta «varios»): la del envío si es la
        /// misma (la de siempre, ya cargada); si no (#801, pedido de otra empresa), la de la tabla Empresas.
        /// </summary>
        private async Task<Empresa> DatosEmpresaAsync(EnviosAgencia envio, string empresa)
        {
            string codigo = empresa?.Trim();
            if (string.Equals(codigo, envio.Empresa?.Trim(), StringComparison.Ordinal))
            {
                return envio.Empresa1;
            }
            List<Empresa> empresas = await _db.Empresas.Where(e => e.Número == codigo).ToListAsync().ConfigureAwait(false);
            return empresas.FirstOrDefault(e => string.Equals(e.Número?.Trim(), codigo, StringComparison.Ordinal)) ?? empresas.FirstOrDefault();
        }

        /// <summary>
        /// Novedad 1747 (<see cref="ReglaFacturaPedidoReembolso"/>): la factura pendiente del pedido del envío a liquidar con su reembolso,
        /// o null para seguir con la elección de siempre. Dos lecturas cortas (las facturas del pedido en LinPedidoVta y sus pendientes en la
        /// 1 y la 3). Nunca impide contabilizar: si no se pueden leer, como antes. Con la factura en otra empresa no se liquida entre
        /// empresas (la cuenta de reembolsos de la agencia y su pago, <see cref="ErrorEnviosAPagar"/>, van en la del envío): como antes y
        /// «[Reembolso con la factura en otra empresa]» en ELMAH para liquidarlo a mano.
        /// </summary>
        private async Task<ExtractoCliente> FacturaDelPedidoALiquidarAsync(EnviosAgencia envio)
        {
            // La tienda online (31517) y Amazon SÍ pasan por aquí: la elección de siempre no les liquida nada (no se puede adivinar cuál
            // de sus miles de facturas es), pero la factura de SU pedido es justo la que paga el reembolso (el 31517 nunca debe nada ni
            // tiene nada a favor). Si no la hay, siguen como siempre: suelto contra el pedido.
            string cliente = envio?.Cliente?.Trim();
            if (envio == null || !envio.Pedido.HasValue || envio.Reembolso <= 0)
            {
                return null;
            }

            EleccionFacturaReembolso eleccion;
            try
            {
                int pedido = envio.Pedido.Value;
                List<RepartoPropio.FacturaPedidoReparto> facturas = (await _db.LinPedidoVtas
                        .Where(l => l.Número == pedido && l.Nº_Factura != null && l.Nº_Factura != "")
                        .Select(l => new { l.Número, l.Empresa, l.Nº_Factura })
                        .Distinct()
                        .ToListAsync().ConfigureAwait(false))
                    .Select(l => new RepartoPropio.FacturaPedidoReparto { Pedido = l.Número, Empresa = l.Empresa, Factura = l.Nº_Factura })
                    .ToList();
                if (facturas.Count == 0)
                {
                    return null;
                }
                List<string> documentos = facturas.Select(f => f.Factura).Distinct().ToList();
                string[] empresas = ExtractosCliente.EmpresasDeLaDeuda.Todas;
                string numeroCliente = envio.Cliente;
                List<ExtractoCliente> pendientes = await _db.ExtractosCliente
                    .Where(e => e.Número == numeroCliente && e.ImportePdte > 0 && empresas.Contains(e.Empresa)
                        && documentos.Contains(e.Nº_Documento))
                    .ToListAsync().ConfigureAwait(false);
                eleccion = ReglaFacturaPedidoReembolso.Elegir(envio, facturas, pendientes);
            }
            catch (Exception ex)
            {
                RegistrarEnElmah($"[Reembolso sin leer la factura del pedido] Envío {envio.Numero}, pedido {envio.Pedido}: se liquida como antes. {ex.Message}", ex);
                return null;
            }

            if (eleccion.Decision == DecisionFacturaReembolso.FacturaEnOtraEmpresa)
            {
                RegistrarEnElmah($"[Reembolso con la factura en otra empresa] Envío {envio.Numero} (empresa {envio.Empresa?.Trim()}), pedido {envio.Pedido}, " +
                    $"cliente {cliente}: la factura {eleccion.DocumentoFactura} está pendiente en la empresa {eleccion.EmpresaFactura}. El reembolso " +
                    $"({envio.Reembolso:0.00} €) se contabiliza en la {envio.Empresa?.Trim()} como antes y no la liquida: hay que liquidarla a mano.", null);
            }
            return eleccion.Movimiento;
        }

        private static void RegistrarEnElmah(string mensaje, Exception interna)
        {
            try
            {
                Elmah.ErrorLog.GetDefault(null)?.Log(new Elmah.Error(new Exception(mensaje, interna)));
            }
            catch
            {
                // El registro nunca impide contabilizar.
            }
        }

        private Task<ExtractoCliente> CalcularMovimientoLiqAsync(EnviosAgencia envio)
            => CalcularMovimientoLiqAsync(envio, envio.Empresa);

        // Busca en el extracto del cliente la deuda que este reembolso liquida.
        private async Task<ExtractoCliente> CalcularMovimientoLiqAsync(EnviosAgencia envio, string empresa)
        {
            string cliente = envio.Cliente?.Trim();
            if (cliente == Constantes.ClientesEspeciales.AMAZON || cliente == Constantes.ClientesEspeciales.TIENDA_ONLINE)
            {
                // Sus cobros no se liquidan contra el extracto: van por el circuito de canales externos.
                return null;
            }

            bool positivos = envio.Reembolso > 0;
            List<ExtractoCliente> movimientos = await LeerExtractoPendienteAsync(empresa, envio.Cliente, positivos)
                .ConfigureAwait(false);
            return ElegirMovimientoLiq(movimientos, envio.Reembolso, _hoy());
        }

        /// <summary>
        /// Elección del movimiento a liquidar, calcada del cliente. Pura para poder testear las
        /// tres ramas (uno solo, varios con importe exacto, varios sin coincidencia).
        /// </summary>
        internal static ExtractoCliente ElegirMovimientoLiq(List<ExtractoCliente> movimientos, decimal reembolso, DateTime hoy)
        {
            if (movimientos == null || movimientos.Count == 0)
            {
                return null;
            }
            if (movimientos.Count == 1)
            {
                return movimientos.Single();
            }

            List<ExtractoCliente> conImporte = reembolso > 0
                ? movimientos.Where(m => m.ImportePdte == reembolso).ToList()
                // Con reembolso negativo (devolución) se exige además que sea de hoy: con la fecha del
                // envío había problemas cuando la etiqueta era del día anterior.
                : movimientos.Where(m => m.ImportePdte == reembolso && m.Fecha == hoy).ToList();

            return conImporte.Count == 0 ? movimientos.Last() : conImporte.Last();
        }

        // Apuntes vivos del cliente: pendientes del signo que toca, en estado normal y sin los
        // cursos (serie CV), que se cobran aparte.
        private async Task<List<ExtractoCliente>> LeerExtractoPendienteAsync(string empresa, string cliente, bool positivos)
        {
            IQueryable<ExtractoCliente> query = _db.ExtractosCliente
                .Where(e => e.Empresa == empresa && e.Número == cliente
                    && (e.Estado == Constantes.ExtractosCliente.Estados.NORMAL || e.Estado == null)
                    && !e.Nº_Documento.StartsWith(Constantes.Series.SERIE_CURSOS));
            query = positivos
                ? query.Where(e => e.ImportePdte > 0)
                : query.Where(e => e.ImportePdte < 0);
            return await query.ToListAsync().ConfigureAwait(false);
        }
    }

    /// <summary>Resultado de tramitar un envío: lo que la ventana de Agencias enseña al usuario.</summary>
    public class ResultadoTramitacionEnvio
    {
        public int Numero { get; set; }
        public int Asiento { get; set; }
        public string Mensaje { get; set; }
        /// <summary>
        /// Sugerencia 1701 (corte 2, aditivo): los incidentados de la 14 del mismo pedido que este envío ha cerrado como devueltos (los
        /// sustituye y sus bultos están en el almacén) o por qué no. Vacía si no hay ninguno. Sus mensajes van también al final de Mensaje.
        /// </summary>
        public List<RepartoPropio.ResultadoCierreAutomaticoRepartoDTO> EnviosIncidentadosAnteriores { get; set; } = new List<RepartoPropio.ResultadoCierreAutomaticoRepartoDTO>();
    }

    /// <summary>Nesto#415 (A4.3): qué reembolsos paga la agencia y a qué cliente.</summary>
    public class PagoReembolsosDTO
    {
        public string Empresa { get; set; }
        /// <summary>Cliente al que se le paga (normalmente la propia agencia como cliente).</summary>
        public string Cliente { get; set; }
        /// <summary>Agencia seleccionada en la pestaña: da el concepto y el Nº documento del apunte del cliente.</summary>
        public int Agencia { get; set; }
        public List<int> NumerosEnvio { get; set; }
    }

    public class ResultadoPagoReembolsos
    {
        public int Asiento { get; set; }
        public int Envios { get; set; }
        public decimal Importe { get; set; }
        public string Mensaje { get; set; }
    }

    /// <summary>Nesto#340 (A4.4): los datos que la pestaña Tramitados de Agencias deja cambiar de un envío.</summary>
    public class ModificarDatosEnvioDTO
    {
        public decimal Reembolso { get; set; }
        public short Retorno { get; set; }
        /// <summary>Descripción del tipo de retorno ANTERIOR (la sabe el cliente, por agencia), para la historia.</summary>
        public string RetornoAnteriorDescripcion { get; set; }
        public short Estado { get; set; }
        public DateTime? FechaEntrega { get; set; }
        /// <summary>«Rehusar»: además de los cambios, el efecto de la factura en el extracto pasa a RHS.</summary>
        public bool Rehusar { get; set; }
        public string Observaciones { get; set; }
        /// <summary>NestoAPI#597: servicio nuevo (códigos de cada agencia). Null = no se cambia (Nesto aún no lo manda).</summary>
        public short? Servicio { get; set; }
    }

    public class ResultadoModificacionEnvio
    {
        public int Numero { get; set; }
        public List<string> CamposModificados { get; set; }
        public int Asiento { get; set; }
        public bool Rehusado { get; set; }
        public string Mensaje { get; set; }
        /// <summary>
        /// NestoAPI#597: lo que ha pasado con la agencia, para enseñárselo al usuario tal cual: reenviado (y qué
        /// etiqueta pegar), «viajará en el cierre del día» o «pídeselo a la agencia». Null si no aplica.
        /// </summary>
        public string Aviso { get; set; }
        /// <summary>NestoAPI#597: true si el cambio se reenvió a la agencia y esta lo aceptó.</summary>
        public bool ReenviadoAAgencia { get; set; }
        /// <summary>Albarán con el que queda el envío tras reenviarlo (en CTT, uno nuevo). Null si no se reenvió.</summary>
        public string Albaran { get; set; }
        public int Bultos { get; set; }
        /// <summary>True si la agencia mantuvo el albarán (Innovatrans) y la etiqueta es una reimpresión; false si es un albarán nuevo (CTT).</summary>
        public bool Reimpresion { get; set; }
        /// <summary>Etiqueta nueva, como en TramitarEnvioResultadoDTO (ZPL, normalmente en base64). Null si no hay.</summary>
        public string EtiquetaTipo { get; set; }
        public string EtiquetaCodificacion { get; set; }
        public string EtiquetaContenido { get; set; }
    }

    /// <summary>
    /// prdDesliquidar y prdModificarEfectoCliente no están en el EDMX del servidor: se lanzan por SQL.
    /// Tras una interfaz para que ModificarDatosAsync se pueda probar sin base de datos.
    /// </summary>
    public interface IProcedimientosExtractoCliente
    {
        Task DesliquidarAsync(NVEntities db, string empresa, int numOrden);
        Task ModificarEfectoClienteAsync(NVEntities db, int numOrden, DateTime? fechaVto, string ccc, string ruta, string estado, string concepto);
    }

    public class ProcedimientosExtractoCliente : IProcedimientosExtractoCliente
    {
        public async Task DesliquidarAsync(NVEntities db, string empresa, int numOrden)
        {
            // Sugerencia 1714: por EL núcleo (único call site de prdDesliquidar); mismo comportamiento que antes.
            _ = await NestoAPI.Infraestructure.ExtractosCliente.ProcedimientoDesliquidar.EjecutarAsync(db, empresa, numOrden).ConfigureAwait(false);
            await RecargarExtractosEnMemoriaAsync(db).ConfigureAwait(false);
        }

        /// <summary>
        /// 23/09/26 (envío 247500, cliente 41084, Aida): el SP cambia ImportePdte POR SQL, pero EF no se entera.
        /// Si el movimiento ya estaba cargado en el contexto (CalcularMovimientoDesliqAsync lo carga para
        /// decidir si desliquidar), cualquier consulta posterior devuelve la ENTIDAD EN MEMORIA con el
        /// pendiente viejo (0): la validación previa a contabilizar decía «pendiente del movimiento 0,00 €»
        /// justo después de haberlo desliquidado, y la modificación del reembolso fallaba. Tras un SP que
        /// toca el extracto se recargan de la BD los movimientos que EF tenga en memoria.
        /// No lo pueden cubrir los tests (dobles en memoria): es comportamiento del contexto de EF.
        /// </summary>
        internal static async Task RecargarExtractosEnMemoriaAsync(NVEntities db)
        {
            foreach (var entrada in db.ChangeTracker.Entries<ExtractoCliente>().ToList())
            {
                await entrada.ReloadAsync().ConfigureAwait(false);
            }
        }

        public async Task ModificarEfectoClienteAsync(NVEntities db, int numOrden, DateTime? fechaVto, string ccc, string ruta, string estado, string concepto)
        {
            // @Estado es de entrada/salida en el SP (char(3)).
            _ = await db.Database.ExecuteSqlCommandAsync("EXEC prdModificarEfectoCliente @NumOrden, @FechaVto, @CCC, @Ruta, @Estado OUTPUT, @Concepto",
                new SqlParameter("@NumOrden", SqlDbType.Int) { Value = numOrden },
                new SqlParameter("@FechaVto", SqlDbType.DateTime) { Value = (object)fechaVto ?? DBNull.Value },
                new SqlParameter("@CCC", SqlDbType.Char, 3) { Value = (object)ccc ?? DBNull.Value },
                new SqlParameter("@Ruta", SqlDbType.Char, 3) { Value = (object)ruta ?? DBNull.Value },
                new SqlParameter("@Estado", SqlDbType.Char, 3) { Value = estado, Direction = ParameterDirection.InputOutput },
                new SqlParameter("@Concepto", SqlDbType.Char, 50) { Value = (object)concepto ?? DBNull.Value }).ConfigureAwait(false);
            await RecargarExtractosEnMemoriaAsync(db).ConfigureAwait(false);
        }
    }

    /// <summary>La transacción de base de datos tras una interfaz: en los tests el cuerpo se ejecuta tal cual.</summary>
    public interface IAmbitoTransaccion
    {
        Task<T> EjecutarAsync<T>(NVEntities db, Func<Task<T>> cuerpo);
    }

    public class AmbitoTransaccionDb : IAmbitoTransaccion
    {
        public async Task<T> EjecutarAsync<T>(NVEntities db, Func<Task<T>> cuerpo)
        {
            using (DbContextTransaction transaccion = db.Database.BeginTransaction())
            {
                try
                {
                    T resultado = await cuerpo().ConfigureAwait(false);
                    transaccion.Commit();
                    return resultado;
                }
                catch (Exception)
                {
                    // #291: rollback seguro — con una transacción zombi el Rollback normal taparía el error real.
                    transaccion.RollbackSeguro();
                    throw;
                }
            }
        }
    }

    public interface ITramitacionEnviosService
    {
        Task<ResultadoTramitacionEnvio> TramitarAsync(int numeroEnvio, string usuario);
        Task<int> ContabilizarReembolsoAsync(EnviosAgencia envio, string usuario);
        /// <summary>NestoAPI#742: contabiliza el reembolso diferido de un envío ya entregado (una sola vez). 0 si no tocaba.</summary>
        Task<int> ContabilizarReembolsoAlEntregarAsync(int numeroEnvio, string usuario);
        Task<ResultadoPagoReembolsos> PagarReembolsosAsync(PagoReembolsosDTO datos, string usuario);
        Task<ResultadoModificacionEnvio> ModificarDatosAsync(int numeroEnvio, ModificarDatosEnvioDTO datos, string usuario);
        Task<ResultadoModificacionEnvio> QuitarReembolsoDevueltoAsync(int numeroEnvio, string usuario);
        Task<int> GuardarCambioConfirmadoPorAgenciaAsync(int numeroEnvio, IList<DatosQueViajaronALaAgencia.CampoCambiado> cambios,
            short estadoAnterior, decimal reembolsoAnterior, decimal reembolsoNuevo, string confirmacion, string usuario, Func<Task> guardarEnvio);
    }
}
