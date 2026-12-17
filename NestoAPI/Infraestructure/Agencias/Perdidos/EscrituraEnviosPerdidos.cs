using NestoAPI.Infraestructure.Contabilidad;
using NestoAPI.Infraestructure.Contadores;
using NestoAPI.Infraestructure.ExtractosProducto;
using NestoAPI.Infraestructure.Exceptions;
using NestoAPI.Infraestructure.NotasEntrega;
using NestoAPI.Infraestructure.PedidosVenta;
using NestoAPI.Infraestructure.Reposiciones;
using NestoAPI.Infraestructure.Ubicaciones;
using NestoAPI.Models;
using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Entity;
using System.Data.SqlClient;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.Agencias.Perdidos
{
    /// <summary>Lo que hace falta para registrar un envío perdido con «Reponer» (ya comprobado por el servicio).</summary>
    public class PlanReponerPerdido
    {
        public EnvioPerdidoDTO Registro { get; set; }
        public string NombreAgencia { get; set; }
        public List<LineaAReponer> Lineas { get; set; } = new List<LineaAReponer>();
        public string CuentaGasto { get; set; }
        public IReadOnlyDictionary<string, string> CuentasVariacion { get; set; }
        public List<EfectoEnvioPerdidoLeido> EfectosARetener { get; set; } = new List<EfectoEnvioPerdidoLeido>();
        public string Usuario { get; set; }
        public DateTime Hoy { get; set; }
    }

    /// <summary>Lo que ha quedado escrito al registrar.</summary>
    public class RegistroPerdidoHecho
    {
        public int Nota { get; set; }
        public int? Asiento { get; set; }
        public List<EfectoRetenidoPerdido> Retenidos { get; set; } = new List<EfectoRetenidoPerdido>();
        public List<string> Avisos { get; set; } = new List<string>();
    }

    /// <summary>Lo que ha quedado escrito al apuntar que la caja ha vuelto.</summary>
    public class HaVueltoPerdidoHecho
    {
        /// <summary>El NºTraspaso de la entrada de stock (ExtractoProducto, diario <see cref="ReglasEnvioPerdido.DIARIO_PRODUCTOS"/>).</summary>
        public int Traspaso { get; set; }
        /// <summary>El contraasiento del coste (null si no había coste).</summary>
        public int? Contraasiento { get; set; }
        /// <summary>Unidades que han quedado «pendientes de ubicar» en un almacén con ubicaciones.</summary>
        public int PendientesDeUbicar { get; set; }
    }

    /// <summary>Las escrituras de los envíos perdidos, cada una todo o nada (sustituible en los tests).</summary>
    public interface IEscrituraEnviosPerdidos
    {
        Task<RegistroPerdidoHecho> RegistrarReponerAsync(PlanReponerPerdido plan);
        /// <summary>«Ha aparecido» sin nada que deshacer (Entregado): solo la fila y la historia.</summary>
        Task<bool> ApuntarAparecidoAsync(int envio, string que, string usuario, string motivo);
        /// <summary>
        /// «Ha aparecido» antes de reponer: borra la nota (aún sin picking), deshace el asiento del coste, devuelve los recibos y la fila pasa a
        /// Anulada. Devuelve el contraasiento (null si no había coste).
        /// </summary>
        Task<int?> AnularAntesDeReponerAsync(EnvioPerdidoDTO registro, string nombreAgencia, List<LineaAReponer> lineas, string cuentaGasto,
            IReadOnlyDictionary<string, string> cuentasVariacion, string usuario, string motivo, DateTime hoy);
        /// <summary>Devuelve los recibos retenidos a su estado anterior (solo los que siguen en RTN). Devuelve cuántos.</summary>
        Task<int> LiberarEfectosAsync(EnvioPerdidoDTO registro, string usuario, string motivo);
        /// <summary>
        /// «Ha aparecido» › «Ha vuelto» (17/12/26): la caja perdida vuelve entera al almacén. Entra el stock de sus líneas (prdExtrProducto por
        /// su único punto, diario de productos <see cref="ReglasEnvioPerdido.DIARIO_PRODUCTOS"/>, pendiente de ubicar si el almacén lleva
        /// ubicaciones), se deshace el coste de esas líneas y la fila queda «HaVuelto». El extracto del cliente y la nota de reposición no se tocan.
        /// </summary>
        Task<HaVueltoPerdidoHecho> HaVueltoAsync(EnvioPerdidoDTO registro, string nombreAgencia, List<LineaAReponer> lineas, string cuentaGasto,
            IReadOnlyDictionary<string, string> cuentasVariacion, string usuario, string motivo, DateTime hoy);
    }

    /// <summary>
    /// Las escrituras de los envíos perdidos sobre la BD, cada una en UNA operación «todo o nada» (<see cref="UnidadDeTrabajo.TodoONadaAsync{T}"/>)
    /// con su bloqueo por envío (sp_getapplock) y su postcondición. Los asientos, por el único punto de prdContabilizar
    /// (<see cref="IContabilidadService.CrearLineasYContabilizarDiario(List{PreContabilidad}, NVEntities)"/>).
    /// </summary>
    public class EscrituraEnviosPerdidosSql : IEscrituraEnviosPerdidos
    {
        internal const string SQL_RASTRO = "INSERT INTO dbo.Modificaciones (Tabla, Anterior, Nuevo, Usuario) VALUES (@Tabla, @Anterior, @Nuevo, @Usuario)";

        internal const string SQL_RETENER = @"UPDATE dbo.ExtractoCliente SET Estado = @rtn, Usuario = @usuario, [Fecha Modificación] = GETDATE()
WHERE Empresa = @empresa AND [Nº Orden] = @id AND TipoApunte = '2' AND ImportePdte <> 0 AND Remesa IS NULL
  AND (Estado IS NULL OR RTRIM(Estado) = '' OR Estado = @nrm)";

        internal const string SQL_LIBERAR = @"UPDATE dbo.ExtractoCliente SET Estado = @anterior, Usuario = @usuario, [Fecha Modificación] = GETDATE()
WHERE Empresa = @empresa AND [Nº Orden] = @id AND Estado = @rtn";

        private readonly NVEntities db;
        private readonly IContabilidadService contabilidad;
        private readonly GestorPedidosVenta gestorPedidos;
        private readonly IServicioExtractoProducto extractos;
        private readonly INumeradorTraspasos numerador;
        private readonly IPuertaUbicaciones puerta;

        public EscrituraEnviosPerdidosSql(NVEntities db, IContabilidadService contabilidad = null, GestorPedidosVenta gestorPedidos = null,
            IServicioExtractoProducto extractos = null, INumeradorTraspasos numerador = null, IPuertaUbicaciones puerta = null)
        {
            this.db = db ?? throw new ArgumentNullException(nameof(db));
            this.contabilidad = contabilidad ?? new ContabilidadService();
            this.gestorPedidos = gestorPedidos ?? new GestorPedidosVenta(new ServicioPedidosVenta());
            this.extractos = extractos ?? new ServicioExtractoProducto();
            this.numerador = numerador ?? new NumeradorTraspasosSql();
            this.puerta = puerta ?? new PuertaUbicacionesSql(db);
        }

        /// <summary>La fecha de entrega de la reposición (hora de corte, ruta y festivos). Sustituible en los tests.</summary>
        internal Func<DateTime, string, string, DateTime> FechaEntregaAjustada { get; set; }

        public async Task<RegistroPerdidoHecho> RegistrarReponerAsync(PlanReponerPerdido plan)
        {
            EnvioPerdidoDTO r = plan.Registro;
            string usuario = Usuario30(plan.Usuario);
            RegistroPerdidoHecho hecho = new RegistroPerdidoHecho();
            db.Database.CommandTimeout = 120;
            return await UnidadDeTrabajo.TodoONadaAsync(db, $"Envío {r.Envio} perdido por la agencia", async u =>
            {
                await BloquearAsync(r.Envio).ConfigureAwait(false);
                if (await ExisteFilaAsync(r.Envio).ConfigureAwait(false))
                {
                    throw Conflicto(CodigosEnvioPerdido.YA_REGISTRADO, $"El envío {r.Envio} ya está dado por perdido.");
                }

                // 1. La nota de entrega con lo perdido (EL núcleo de la nota de lo pendiente de #542): ya facturada, todo junto y con fecha.
                CabPedidoVta original = await db.CabPedidoVtas.AsNoTracking()
                    .FirstOrDefaultAsync(c => c.Empresa == r.Empresa && c.Número == r.Pedido).ConfigureAwait(false)
                    ?? throw Conflicto(CodigosEnvioPerdido.SIN_PEDIDO, $"No existe el pedido {r.Pedido}.");
                List<int> ordenes = plan.Lineas.Select(l => l.Linea.NumeroOrden).ToList();
                Dictionary<int, LinPedidoVta> originales = (await db.LinPedidoVtas.AsNoTracking()
                    .Where(l => l.Empresa == r.Empresa && l.Número == r.Pedido && ordenes.Contains(l.Nº_Orden))
                    .ToListAsync().ConfigureAwait(false)).ToDictionary(l => l.Nº_Orden);
                int numero = db.TomarSiguienteNumeroPedido();
                CabPedidoVta nota = CreadorNotaEntregaPendiente.CabeceraNota(original, numero, null, usuario, plan.Hoy.Date,
                    Constantes.Pedidos.ModosServicio.TODO_JUNTO, ComentarioNota(original.Comentarios, r, plan.NombreAgencia));
                db.CabPedidoVtas.Add(nota);
                Func<DateTime, string, string, DateTime> ajustar = FechaEntregaAjustada
                    ?? ((fecha, ruta, almacen) => gestorPedidos.FechaEntregaAjustada(fecha, ruta, almacen));
                foreach (LineaAReponer l in plan.Lineas)
                {
                    if (!originales.TryGetValue(l.Linea.NumeroOrden, out LinPedidoVta linOriginal))
                    {
                        throw Conflicto(CodigosEnvioPerdido.LINEAS_INVALIDAS, $"La línea {l.Linea.NumeroOrden} del pedido {r.Pedido} ya no existe.");
                    }
                    DateTime fecha = ajustar(plan.Hoy.Date, nota.Ruta?.Trim(), linOriginal.Almacén?.Trim());
                    LinPedidoVta linea = CreadorNotaEntregaPendiente.LineaNota(linOriginal, nota, (short)l.Cantidad, usuario, fecha);
                    linea.Nº_Cliente = nota.Nº_Cliente;
                    linea.Contacto = nota.Contacto;
                    gestorPedidos.CalcularImportesLinea(linea, nota.IVA);
                    db.LinPedidoVtas.Add(linea);
                }
                _ = await db.SaveChangesAsync().ConfigureAwait(false);
                hecho.Nota = numero;

                // 2. El coste: Debe gasto de la agencia / Haber variación de existencias
                var cabecera = new ReglasEnvioPerdido.CabeceraAsiento
                {
                    Empresa = r.Empresa, Envio = r.Envio, Pedido = r.Pedido, NombreAgencia = plan.NombreAgencia, Usuario = usuario, Hoy = plan.Hoy
                };
                List<PreContabilidad> asiento = ReglasEnvioPerdido.AsientoCoste(cabecera, plan.CuentaGasto, plan.Lineas, plan.CuentasVariacion, false, out string error);
                if (asiento == null)
                {
                    throw Conflicto(CodigosEnvioPerdido.SIN_CUENTA, error);
                }
                if (asiento.Count > 0)
                {
                    int numeroAsiento = await contabilidad.CrearLineasYContabilizarDiario(asiento, db).ConfigureAwait(false);
                    if (numeroAsiento <= 0)
                    {
                        throw new InvalidOperationException($"prdContabilizar no ha dado asiento para el coste del envío perdido {r.Envio}.");
                    }
                    hecho.Asiento = numeroAsiento;
                }

                // 3. Los recibos, retenidos con su estado anterior (solo los que siguen como se leyeron)
                foreach (EfectoEnvioPerdidoLeido efecto in plan.EfectosARetener)
                {
                    int filas = await db.Database.ExecuteSqlCommandAsync(SQL_RETENER,
                        new SqlParameter("@rtn", Constantes.ExtractosCliente.Estados.RETENIDO), new SqlParameter("@usuario", usuario),
                        new SqlParameter("@empresa", efecto.Empresa), new SqlParameter("@id", efecto.Id),
                        new SqlParameter("@nrm", Constantes.ExtractosCliente.Estados.NORMAL)).ConfigureAwait(false);
                    if (filas == 1)
                    {
                        hecho.Retenidos.Add(ReglasEnvioPerdido.Retenido(efecto));
                    }
                    else
                    {
                        hecho.Avisos.Add($"El recibo {efecto.Efecto} de la factura {efecto.Documento} ha cambiado mientras tanto: no se ha retenido.");
                    }
                }

                // 4. La fila, la historia del envío y el rastro
                r.NotaReposicion = numero;
                r.AsientoCoste = hecho.Asiento;
                r.EfectosRetenidos = hecho.Retenidos;
                r.UsuarioRegistro = usuario;
                await RepositorioEnviosPerdidos.InsertarAsync(db, r).ConfigureAwait(false);
                // Sin importes: la historia y Modificaciones las lee cualquiera; el coste solo lo ven Dirección, Informática y Compras (y el asiento).
                await HistoriaEnvios.AnotarAsync(db, r.Envio, ReglasEnvioPerdido.CAMPO_HISTORIA, EstadosEnvioPerdido.REGISTRADO,
                    $"Perdido por la agencia ({plan.NombreAgencia}). Se repone en la nota {numero}" +
                    (hecho.Asiento.HasValue ? $"; coste al gasto de la agencia en el asiento {hecho.Asiento}" : string.Empty) +
                    (string.IsNullOrWhiteSpace(r.Motivo) ? "." : $". {r.Motivo.Trim()}"), usuario).ConfigureAwait(false);
                await RastroAsync(ReglasEnvioPerdido.TABLA_RASTRO, r.Envio.ToString(CultureInfo.InvariantCulture), JsonConvert.SerializeObject(new
                {
                    r.Pedido, Nota = numero, Asiento = hecho.Asiento, Cuenta = plan.CuentaGasto,
                    Retenidos = hecho.Retenidos.Select(e => new { e.Id, e.Documento, e.Efecto, e.EstadoAnterior })
                }), usuario).ConfigureAwait(false);
                return hecho;
            }, async () =>
            {
                EnvioPerdidoDTO fila = await new RepositorioEnviosPerdidos(db).LeerAsync(r.Envio).ConfigureAwait(false);
                if (fila == null || fila.NotaReposicion != hecho.Nota)
                {
                    return $"el envío {r.Envio} no ha quedado registrado con la nota {hecho.Nota}";
                }
                int lineas = await db.LinPedidoVtas.AsNoTracking().CountAsync(l => l.Empresa == r.Empresa && l.Número == hecho.Nota).ConfigureAwait(false);
                return lineas == plan.Lineas.Count ? null : $"la nota {hecho.Nota} tiene {lineas} líneas y deberían ser {plan.Lineas.Count}";
            }).ConfigureAwait(false);
        }

        /// <summary>El comentario del original (si lo tiene) y la etiqueta de la reposición.</summary>
        internal static string ComentarioNota(string comentarioOriginal, EnvioPerdidoDTO r, string agencia)
        {
            string etiqueta = ReglasEnvioPerdido.ComentarioNota(r.Envio, agencia, r.Pedido) + "\r\n" + CreadorNotaEntregaPendiente.AVISO_SERVIR_AL_HABER_STOCK;
            string original = comentarioOriginal?.Trim();
            return string.IsNullOrEmpty(original) ? etiqueta : original + "\r\n" + etiqueta;
        }

        public async Task<bool> ApuntarAparecidoAsync(int envio, string que, string usuario, string motivo)
        {
            string quien = Usuario30(usuario);
            return await UnidadDeTrabajo.TodoONadaAsync(db, $"Envío perdido {envio}: ha aparecido", async u =>
            {
                bool apuntado = await RepositorioEnviosPerdidos.ApuntarAparecidoAsync(db, envio, que, quien, motivo, false, null).ConfigureAwait(false);
                if (apuntado)
                {
                    await HistoriaEnvios.AnotarAsync(db, envio, ReglasEnvioPerdido.CAMPO_HISTORIA, "Aparecido",
                        $"Ha aparecido ({que}){(string.IsNullOrWhiteSpace(motivo) ? "." : ": " + motivo.Trim())}", quien).ConfigureAwait(false);
                }
                return apuntado;
            }).ConfigureAwait(false);
        }

        public async Task<int?> AnularAntesDeReponerAsync(EnvioPerdidoDTO registro, string nombreAgencia, List<LineaAReponer> lineas, string cuentaGasto,
            IReadOnlyDictionary<string, string> cuentasVariacion, string usuario, string motivo, DateTime hoy)
        {
            string quien = Usuario30(usuario);
            int? contraasiento = null;
            db.Database.CommandTimeout = 120;
            return await UnidadDeTrabajo.TodoONadaAsync(db, $"Envío perdido {registro.Envio}: ha aparecido antes de reponer", async u =>
            {
                await BloquearAsync(registro.Envio).ConfigureAwait(false);
                // 1. La nota, por el mismo DELETE que el de borrar un pedido, solo si sigue sin nada en marcha (bloqueada mientras se mira)
                if (registro.NotaReposicion.HasValue)
                {
                    int nota = registro.NotaReposicion.Value;
                    List<LinPedidoVta> lineasNota = await db.LinPedidoVtas
                        .SqlQuery("SELECT * FROM dbo.LinPedidoVta WITH (UPDLOCK, HOLDLOCK) WHERE Empresa = @p0 AND [Número] = @p1", registro.Empresa, nota)
                        .AsNoTracking().ToListAsync().ConfigureAwait(false);
                    if (lineasNota.Any(l => l.Estado != Constantes.EstadosLineaVenta.EN_CURSO || (l.Picking ?? 0) > 0))
                    {
                        throw Conflicto(CodigosEnvioPerdido.NOTA_EN_MARCHA, $"La nota {nota} ya tiene picking o ha salido: ya no se puede anular la reposición desde aquí.");
                    }
                    _ = await db.Database.ExecuteSqlCommandAsync("DELETE FROM dbo.EnviosAgencia WHERE Empresa = @p0 AND Pedido = @p1 AND Estado < 0",
                        registro.Empresa, nota).ConfigureAwait(false);
                    _ = await db.Database.ExecuteSqlCommandAsync(ServicioBorrarPedidoVenta.SQL_BORRAR_LINEAS_PEDIDO, registro.Empresa, nota).ConfigureAwait(false);
                    _ = await db.Database.ExecuteSqlCommandAsync("DELETE FROM dbo.CabPedidoVta WHERE Empresa = @p0 AND [Número] = @p1", registro.Empresa, nota).ConfigureAwait(false);
                }
                // 2. El coste, al revés
                if (registro.AsientoCoste.HasValue)
                {
                    var cabecera = new ReglasEnvioPerdido.CabeceraAsiento
                    {
                        Empresa = registro.Empresa, Envio = registro.Envio, Pedido = registro.Pedido, NombreAgencia = nombreAgencia, Usuario = quien, Hoy = hoy
                    };
                    List<PreContabilidad> asiento = ReglasEnvioPerdido.AsientoCoste(cabecera, cuentaGasto, lineas, cuentasVariacion, true, out string error);
                    if (asiento == null)
                    {
                        throw Conflicto(CodigosEnvioPerdido.SIN_CUENTA, error);
                    }
                    if (asiento.Count > 0)
                    {
                        int numero = await contabilidad.CrearLineasYContabilizarDiario(asiento, db).ConfigureAwait(false);
                        if (numero <= 0)
                        {
                            throw new InvalidOperationException($"prdContabilizar no ha dado asiento para deshacer el coste del envío {registro.Envio}.");
                        }
                        contraasiento = numero;
                    }
                }
                // 3. Los recibos, a su estado anterior
                await LiberarDentroAsync(registro, quien, "Ha aparecido antes de reponer").ConfigureAwait(false);
                // 4. La fila, anulada, y la historia
                bool apuntado = await RepositorioEnviosPerdidos.ApuntarAparecidoAsync(db, registro.Envio, AparicionesEnvioPerdido.ANTES_DE_REPONER, quien, motivo,
                    true, contraasiento).ConfigureAwait(false);
                if (!apuntado)
                {
                    throw Conflicto(CodigosEnvioPerdido.PASO_NO_PERMITIDO, $"El envío perdido {registro.Envio} ya tiene apuntado que ha aparecido o está anulado.");
                }
                await HistoriaEnvios.AnotarAsync(db, registro.Envio, ReglasEnvioPerdido.CAMPO_HISTORIA, registro.Estado,
                    $"Ha aparecido antes de reponer: nota {registro.NotaReposicion} borrada" +
                    (contraasiento.HasValue ? $" y coste deshecho en el asiento {contraasiento}" : string.Empty) +
                    (string.IsNullOrWhiteSpace(motivo) ? "." : $". {motivo.Trim()}"), quien).ConfigureAwait(false);
                return contraasiento;
            }, async () =>
            {
                EnvioPerdidoDTO fila = await new RepositorioEnviosPerdidos(db).LeerAsync(registro.Envio).ConfigureAwait(false);
                if (fila?.Estado != EstadosEnvioPerdido.ANULADA)
                {
                    return $"el envío perdido {registro.Envio} no ha quedado anulado";
                }
                bool notaSigue = registro.NotaReposicion.HasValue && await db.CabPedidoVtas.AsNoTracking()
                    .AnyAsync(c => c.Empresa == registro.Empresa && c.Número == registro.NotaReposicion.Value).ConfigureAwait(false);
                return notaSigue ? $"la nota {registro.NotaReposicion} sigue existiendo" : null;
            }).ConfigureAwait(false);
        }

        public async Task<HaVueltoPerdidoHecho> HaVueltoAsync(EnvioPerdidoDTO registro, string nombreAgencia, List<LineaAReponer> lineas, string cuentaGasto,
            IReadOnlyDictionary<string, string> cuentasVariacion, string usuario, string motivo, DateTime hoy)
        {
            string quien = Usuario30(usuario);
            var hecho = new HaVueltoPerdidoHecho();
            List<LineaMovimientoTraspaso> movimientos = (lineas ?? new List<LineaAReponer>())
                .Where(l => l.Cantidad > 0)
                .GroupBy(l => new { Almacen = l.Linea.Almacen?.Trim(), Producto = l.Linea.Producto?.Trim() })
                .Select(g => new LineaMovimientoTraspaso
                {
                    Almacen = g.Key.Almacen,
                    Producto = g.Key.Producto,
                    Cantidad = g.Sum(l => l.Cantidad),
                    Texto = ReglasEnvioPerdido.TextoEntradaHaVuelto(registro.Envio, nombreAgencia)
                }).ToList();
            if (movimientos.Count == 0)
            {
                throw Conflicto(CodigosEnvioPerdido.LINEAS_INVALIDAS, $"El envío perdido {registro.Envio} no tiene líneas que meter en el almacén.");
            }
            if (movimientos.Any(m => string.IsNullOrEmpty(m.Almacen) || string.IsNullOrEmpty(m.Producto)))
            {
                throw Conflicto(CodigosEnvioPerdido.LINEAS_INVALIDAS, $"No se sabe en qué almacén entra alguna línea del envío perdido {registro.Envio}: hable con Informática.");
            }
            db.Database.CommandTimeout = 120;
            return await UnidadDeTrabajo.TodoONadaAsync(db, $"Envío perdido {registro.Envio}: la caja ha vuelto", async u =>
            {
                await BloquearAsync(registro.Envio).ConfigureAwait(false);
                EnvioPerdidoDTO fila = await new RepositorioEnviosPerdidos(db).LeerAsync(registro.Envio).ConfigureAwait(false);
                if (!ReglasEnvioPerdido.PuedeAparecer(fila))
                {
                    throw Conflicto(CodigosEnvioPerdido.PASO_NO_PERMITIDO, $"El envío perdido {registro.Envio} ya tiene apuntado que ha aparecido o está anulado.");
                }

                // 1. La mercancía entra en el almacén de cada línea (el núcleo de los movimientos con traspaso: prdExtrProducto por su único punto)
                hecho.Traspaso = await numerador.Siguiente(db).ConfigureAwait(false);
                _ = await MovimientoTraspasoStockSql.Contabilizar(db, extractos, registro.Empresa, ReglasEnvioPerdido.DIARIO_PRODUCTOS, hecho.Traspaso,
                    movimientos, quien).ConfigureAwait(false);
                // Desde la API prdExtrProducto no toca Ubicaciones: lo que entra en un almacén con ubicaciones, «pendiente de ubicar» por la puerta
                foreach (LineaMovimientoTraspaso m in movimientos)
                {
                    bool conUbicaciones = await db.Database.SqlQuery<bool>(TransaccionDiferenciasReposicionSql.SQL_CON_UBICACIONES,
                        new SqlParameter("@p0", SqlDbType.Char, 3) { Value = registro.Empresa.Trim() },
                        new SqlParameter("@p1", SqlDbType.Char, 3) { Value = m.Almacen },
                        new SqlParameter("@p2", SqlDbType.Char, 15) { Value = m.Producto }).SingleAsync().ConfigureAwait(false);
                    if (conUbicaciones)
                    {
                        _ = await puerta.EntradaPorEnvioPerdidoVuelto(registro.Empresa, m.Almacen, m.Producto, m.Cantidad, hecho.Traspaso, quien).ConfigureAwait(false);
                        hecho.PendientesDeUbicar += m.Cantidad;
                    }
                }

                // 2. El coste de esas líneas, al revés
                if (registro.AsientoCoste.HasValue)
                {
                    var cabecera = new ReglasEnvioPerdido.CabeceraAsiento
                    {
                        Empresa = registro.Empresa, Envio = registro.Envio, Pedido = registro.Pedido, NombreAgencia = nombreAgencia, Usuario = quien, Hoy = hoy
                    };
                    List<PreContabilidad> asiento = ReglasEnvioPerdido.AsientoCoste(cabecera, cuentaGasto, lineas, cuentasVariacion, true, out string error);
                    if (asiento == null)
                    {
                        throw Conflicto(CodigosEnvioPerdido.SIN_CUENTA, error);
                    }
                    if (asiento.Count > 0)
                    {
                        int numero = await contabilidad.CrearLineasYContabilizarDiario(asiento, db).ConfigureAwait(false);
                        if (numero <= 0)
                        {
                            throw new InvalidOperationException($"prdContabilizar no ha dado asiento para deshacer el coste del envío {registro.Envio}.");
                        }
                        hecho.Contraasiento = numero;
                    }
                }

                // 3. La fila (la reposición sigue su curso: el cliente sigue esperando lo suyo), la historia y el rastro, sin importes
                bool apuntado = await RepositorioEnviosPerdidos.ApuntarAparecidoAsync(db, registro.Envio, AparicionesEnvioPerdido.HA_VUELTO, quien, motivo,
                    false, hecho.Contraasiento).ConfigureAwait(false);
                if (!apuntado)
                {
                    throw Conflicto(CodigosEnvioPerdido.PASO_NO_PERMITIDO, $"El envío perdido {registro.Envio} ya tiene apuntado que ha aparecido o está anulado.");
                }
                await HistoriaEnvios.AnotarAsync(db, registro.Envio, ReglasEnvioPerdido.CAMPO_HISTORIA, "Aparecido",
                    $"La caja ha vuelto al almacén: entrada de stock en el traspaso {hecho.Traspaso}" +
                    (hecho.Contraasiento.HasValue ? $" y coste deshecho en el asiento {hecho.Contraasiento}" : string.Empty) +
                    (string.IsNullOrWhiteSpace(motivo) ? "." : $". {motivo.Trim()}"), quien).ConfigureAwait(false);
                await RastroAsync(ReglasEnvioPerdido.TABLA_RASTRO, registro.Envio.ToString(CultureInfo.InvariantCulture), JsonConvert.SerializeObject(new
                {
                    Aparecido = AparicionesEnvioPerdido.HA_VUELTO, registro.Pedido, Traspaso = hecho.Traspaso, Contraasiento = hecho.Contraasiento,
                    Lineas = movimientos.Select(m => new { m.Almacen, m.Producto, m.Cantidad })
                }), quien).ConfigureAwait(false);
                return hecho;
            }, async () =>
            {
                EnvioPerdidoDTO fila = await new RepositorioEnviosPerdidos(db).LeerAsync(registro.Envio).ConfigureAwait(false);
                if (fila?.Aparecido != AparicionesEnvioPerdido.HA_VUELTO)
                {
                    return $"el envío perdido {registro.Envio} no ha quedado como «ha vuelto»";
                }
                // prdExtrProducto se lleva lo que contabiliza: si algo del traspaso sigue en PreExtrProducto, el stock no ha entrado
                int sinContabilizar = (await db.Database.SqlQuery<int>(SQL_SIN_CONTABILIZAR_HA_VUELTO,
                    new SqlParameter("@p0", SqlDbType.Char, 3) { Value = registro.Empresa.Trim() },
                    new SqlParameter("@p1", SqlDbType.Char, 10) { Value = ReglasEnvioPerdido.DIARIO_PRODUCTOS },
                    new SqlParameter("@p2", SqlDbType.Int) { Value = hecho.Traspaso }).ToListAsync().ConfigureAwait(false)).Single();
                return sinContabilizar == 0 ? null : $"el traspaso {hecho.Traspaso} tiene {sinContabilizar} líneas sin contabilizar en PreExtrProducto";
            }).ConfigureAwait(false);
        }

        internal const string SQL_SIN_CONTABILIZAR_HA_VUELTO = "SELECT COUNT(*) FROM dbo.PreExtrProducto WHERE Empresa = @p0 AND Diario = @p1 AND [NºTraspaso] = @p2";

        public async Task<int> LiberarEfectosAsync(EnvioPerdidoDTO registro, string usuario, string motivo)
        {
            string quien = Usuario30(usuario);
            return await UnidadDeTrabajo.TodoONadaAsync(db, $"Envío perdido {registro.Envio}: devolver los recibos", async u =>
            {
                await BloquearAsync(registro.Envio).ConfigureAwait(false);
                return await LiberarDentroAsync(registro, quien, motivo).ConfigureAwait(false);
            }).ConfigureAwait(false);
        }

        private async Task<int> LiberarDentroAsync(EnvioPerdidoDTO registro, string usuario, string motivo)
        {
            if (registro.EfectosRetenidos == null || registro.EfectosRetenidos.Count == 0 || registro.EfectosLiberados.HasValue)
            {
                return 0;
            }
            int liberados = 0;
            foreach (EfectoRetenidoPerdido e in registro.EfectosRetenidos)
            {
                liberados += await db.Database.ExecuteSqlCommandAsync(SQL_LIBERAR,
                    new SqlParameter("@anterior", (object)e.EstadoAnterior ?? DBNull.Value), new SqlParameter("@usuario", usuario),
                    new SqlParameter("@empresa", e.Empresa ?? registro.Empresa), new SqlParameter("@id", e.Id),
                    new SqlParameter("@rtn", Constantes.ExtractosCliente.Estados.RETENIDO)).ConfigureAwait(false);
            }
            await RepositorioEnviosPerdidos.MarcarLiberadosAsync(db, registro.Envio).ConfigureAwait(false);
            await RastroAsync(ReglasEnvioPerdido.TABLA_RASTRO_EFECTO, registro.Envio.ToString(CultureInfo.InvariantCulture),
                JsonConvert.SerializeObject(new { Liberados = liberados, De = registro.EfectosRetenidos.Count, Motivo = motivo }), usuario).ConfigureAwait(false);
            return liberados;
        }

        // ---------------------------------------------------------------- comunes

        private async Task BloquearAsync(int envio)
        {
            var bloqueo = new SqlParameter("@r", SqlDbType.Int) { Direction = ParameterDirection.Output };
            _ = await db.Database.ExecuteSqlCommandAsync(
                "EXEC @r = sp_getapplock @Resource = @recurso, @LockMode = 'Exclusive', @LockOwner = 'Transaction', @LockTimeout = 30000",
                bloqueo, new SqlParameter("@recurso", SqlDbType.NVarChar, 255) { Value = "EnvioPerdido:" + envio.ToString(CultureInfo.InvariantCulture) }).ConfigureAwait(false);
            if (bloqueo.Value is int r && r < 0)
            {
                throw Conflicto(CodigosEnvioPerdido.PASO_NO_PERMITIDO, $"Otra persona está tocando ahora mismo el envío perdido {envio}. Espere un momento y vuelva a intentarlo.");
            }
        }

        private async Task<bool> ExisteFilaAsync(int envio)
            => (await db.Database.SqlQuery<int>($"SELECT COUNT(*) FROM dbo.{ReglasEnvioPerdido.TABLA} WITH (UPDLOCK, HOLDLOCK) WHERE Envio = @p0", envio)
                .ToListAsync().ConfigureAwait(false)).FirstOrDefault() > 0;

        private Task RastroAsync(string tabla, string anterior, string nuevo, string usuario)
            => db.Database.ExecuteSqlCommandAsync(SQL_RASTRO, new SqlParameter("@Tabla", tabla), new SqlParameter("@Anterior", anterior),
                new SqlParameter("@Nuevo", nuevo), new SqlParameter("@Usuario", (object)usuario ?? DBNull.Value));

        internal static NestoBusinessException Conflicto(string codigo, string mensaje)
            => new NestoBusinessException(mensaje, new ErrorContext { ErrorCode = codigo }) { StatusCode = HttpStatusCode.Conflict, IsWarning = true };

        private static string Usuario30(string usuario)
        {
            string u = string.IsNullOrWhiteSpace(usuario) ? "NestoAPI" : usuario.Trim();
            return u.Length <= 30 ? u : u.Substring(0, 30);
        }
    }
}
