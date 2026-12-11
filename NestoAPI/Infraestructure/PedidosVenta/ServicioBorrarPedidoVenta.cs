using NestoAPI.Infraestructure.Exceptions;
using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Data.Entity;
using System.Data.SqlClient;
using System.Linq;
using System.Net;
using System.Security.Principal;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.PedidosVenta
{
    /// <summary>
    /// NestoAPI#538 (Carlos 11/12/26): EL camino para borrar un pedido de venta, el del DELETE api/PedidosVenta y el del PUT que se queda sin
    /// líneas con SiQuedaSinLineas = «Borrar». Mismas comprobaciones y en el mismo orden que el DELETE de siempre: permiso de borrar,
    /// <see cref="ReglaBorrarPedidoVenta"/> (503 si no se puede comprobar), el «¿seguro?» de las inscripciones a eventos (#732), etiquetas
    /// pendientes, líneas y cabecera en UNA operación «todo o nada» (antes con su BeginTransaction), productos a la cola de la tienda (#705),
    /// cheque regalo, cupón, pago a plazos e inscripciones anuladas después (best-effort: el pedido ya está borrado).
    /// <para>Además, <see cref="BorrarCabeceraVacia"/>: al unir pedidos y al agrupar (P.O., fin de mes), la cabecera de origen que se queda sin
    /// NINGUNA línea se borra en la misma transacción si la regla lo permite (con prepago o enlace cobrado se queda: la ve el vigilante).</para>
    /// </summary>
    public class ServicioBorrarPedidoVenta
    {
        internal const string SQL_BORRAR_LINEAS_PEDIDO = "DELETE FROM LinPedidoVta WHERE Empresa = @p0 AND [Número] = @p1";

        /// <summary>
        /// La cabecera sin ninguna línea, con sus etiquetas pendientes (las que el DELETE borra con el pedido). La condición NOT EXISTS hace
        /// que una línea que aparezca a la vez la deje en paz. Prepagos, plazos y vendedores por grupo caen en cascada en la BD (no hay
        /// prepagos: lo ha comprobado la regla).
        /// </summary>
        internal const string SQL_BORRAR_CABECERA_VACIA = @"
IF NOT EXISTS (SELECT 1 FROM dbo.LinPedidoVta WHERE Empresa = @empresa AND [Número] = @pedido)
BEGIN
    DELETE FROM dbo.EnviosAgencia WHERE Empresa = @empresa AND Pedido = @pedido AND Estado < 0;
    DELETE FROM dbo.CabPedidoVta WHERE Empresa = @empresa AND [Número] = @pedido
        AND NOT EXISTS (SELECT 1 FROM dbo.LinPedidoVta WHERE Empresa = @empresa AND [Número] = @pedido);
    SELECT CAST(@@ROWCOUNT AS int);
END
ELSE
    SELECT CAST(0 AS int);";

        private readonly NVEntities db;
        private readonly ILectorBorrarPedidoVenta lector;

        public ServicioBorrarPedidoVenta(NVEntities db, ILectorBorrarPedidoVenta lector)
        {
            this.db = db ?? throw new ArgumentNullException(nameof(db));
            this.lector = lector ?? new LectorBorrarPedidoVentaSql(db);
        }

        internal Permisos.IServicioPermisosPedido Permisos { get; set; }
        internal Eventos.IInscripcionesPorCompraEventos Inscripciones { get; set; }
        internal ChequesRegalo.IServicioCanjeChequesRegalo Canje { get; set; }
        internal Cupones.IServicioCanjeCupones Cupones { get; set; }
        internal Pagos.PagoAPlazos.IServicioPagoAPlazos PagoAPlazos { get; set; }
        /// <summary>Incidencia 1479: borra líneas y cabecera (sustituible en los tests, sin base de datos). Null = <see cref="BorrarCabeceraConSusLineas"/>.</summary>
        internal Func<CabPedidoVta, Task> BorrarConLineas { get; set; }

        /// <summary>
        /// Lo que impide borrarlo (el 409 PEDIDO_NO_SE_PUEDE_BORRAR) o null si se puede. Si no se puede comprobar, 503
        /// PEDIDO_BORRAR_SIN_COMPROBAR (no se borra nada).
        /// </summary>
        public async Task<NestoBusinessException> NoSePuedeBorrar(string empresa, int numero)
        {
            return ReglaBorrarPedidoVenta.Error(empresa, numero, await LeerDatos(empresa, numero).ConfigureAwait(true));
        }

        /// <summary>NestoAPI#538: lo que impide borrarlo, dicho para ir dentro de otra frase (<see cref="ReglaBorrarPedidoVenta.CausasYQueHacer"/>); null si se puede.</summary>
        public async Task<string> CausasNoSePuedeBorrar(string empresa, int numero)
        {
            return ReglaBorrarPedidoVenta.CausasYQueHacer(await LeerDatos(empresa, numero).ConfigureAwait(true));
        }

        private async Task<DatosBorrarPedidoVenta> LeerDatos(string empresa, int numero)
        {
            try
            {
                return await lector.Leer(empresa, numero).ConfigureAwait(true);
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"[Borrar pedido] No se ha podido comprobar si el pedido {numero} se puede borrar: {ex.Message}", ex));
                throw new NestoBusinessException($"No se ha podido comprobar si el pedido {numero} se puede borrar: no se ha borrado nada. Inténtelo de nuevo.",
                    new ErrorContext { ErrorCode = ReglaBorrarPedidoVenta.ERROR_SIN_COMPROBAR, Empresa = empresa?.Trim(), Pedido = numero }, ex)
                { StatusCode = HttpStatusCode.ServiceUnavailable };
            }
        }

        /// <summary>
        /// Borra el pedido (el DELETE de siempre). Null si no existe. Lanza el 403 de permisos, el 409 PEDIDO_NO_SE_PUEDE_BORRAR, el 503 si no
        /// se puede comprobar y el 409 PEDIDO_JUSTIFICA_INSCRIPCIONES_EVENTO sin <paramref name="anularInscripcionesEventos"/>.
        /// </summary>
        public async Task<CabPedidoVta> Borrar(string empresa, int numero, bool anularInscripcionesEventos, IPrincipal principal, IPrincipal usuario)
        {
            CabPedidoVta cabPedidoVta = await db.CabPedidoVtas.FirstOrDefaultAsync(p => p.Empresa == empresa && p.Número == numero).ConfigureAwait(true);
            if (cabPedidoVta == null)
            {
                return null;
            }
            // Permisos de los pedidos (Carlos 02/12/26): como el PUT, antes de mirar nada más
            await Permisos.Comprobar(principal, empresa, numero, PedidosVenta.Permisos.AccionPedido.Borrar, cabPedidoVta.Vendedor ?? string.Empty).ConfigureAwait(true);

            // Novedades 1283: primero «no se puede» (mercancía o dinero en marcha), luego el «¿seguro?» de las inscripciones. Antes de tocar nada.
            NestoBusinessException noSePuedeBorrar = await NoSePuedeBorrar(empresa, numero).ConfigureAwait(true);
            if (noSePuedeBorrar != null)
            {
                throw noSePuedeBorrar;
            }

            // NestoAPI#732: el pedido justifica inscripciones gratuitas por compra: se pregunta antes de borrar
            List<Eventos.InscripcionAfectadaPedidoDTO> inscripcionesJustificadas = await InscripcionesSinFallar(empresa, numero).ConfigureAwait(true);
            if (inscripcionesJustificadas.Any() && !anularInscripcionesEventos)
            {
                throw Eventos.ReglasProductosRequeridosEvento.Aviso(empresa?.Trim(), numero, inscripcionesJustificadas, borrarPedido: true);
            }

            // Issue #135: Eliminar etiquetas pendientes asociadas al pedido
            List<EnviosAgencia> etiquetasPendientes = await db.EnviosAgencias
                .Where(e => e.Empresa == empresa && e.Pedido == numero && e.Estado < Constantes.Agencias.ESTADO_EN_CURSO)
                .ToListAsync().ConfigureAwait(true);
            foreach (EnviosAgencia etiqueta in etiquetasPendientes)
            {
                _ = db.EnviosAgencias.Remove(etiqueta);
            }

            // NestoAPI#705: las líneas las borra el SQL con la cabecera (no pasan por el ChangeTracker y SaveChanges no las ve), así que sus
            // productos se apuntan aquí para devolver a la tienda el stock que comprometían.
            List<string> productosAEncolar = await ProductosLineasVentaABorrar(empresa, numero).ConfigureAwait(true);

            // Incidencia 1479: la FK de las líneas con la cabecera NO borra en cascada; líneas y cabecera, todo o nada.
            if (BorrarConLineas != null)
            {
                await BorrarConLineas(cabPedidoVta).ConfigureAwait(true);
            }
            else
            {
                await BorrarCabeceraConSusLineas(cabPedidoVta).ConfigureAwait(true);
            }

            await db.EncolarProductosLineasVentaSinRomperAsync(productosAEncolar).ConfigureAwait(true);

            string nombre = usuario?.Identity?.Name;
            // NestoAPI#593 (c4): el cheque regalo que estuviera en el pedido vuelve a estar libre. Best-effort.
            try
            {
                await Canje.LiberarPedido(numero, nombre).ConfigureAwait(true);
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"[Cheque regalo #593] No se pudo soltar el cheque del pedido {numero} al borrarlo: {ex.Message}", ex));
            }
            // NestoAPI#613: el cupón usado en el pedido vuelve a Activo. Best-effort.
            try
            {
                await Cupones.LiberarPedido(numero, nombre).ConfigureAwait(true);
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"[Cupones #613] No se pudo soltar el cupón del pedido {numero} al borrarlo: {ex.Message}", ex));
            }
            // NestoAPI#864: si el pedido tenía un pago a plazos vivo, se cancela. Nunca lanza.
            await PagoAPlazos.CancelarPorPedidoBorrado(empresa, numero, nombre).ConfigureAwait(true);

            // NestoAPI#732: confirmado, las inscripciones que justificaba se anulan y se avisa a la tienda. Best-effort.
            if (inscripcionesJustificadas.Any())
            {
                try
                {
                    _ = await Inscripciones.Anular(inscripcionesJustificadas, numero, true, UsuarioAuditoriaHelper.Resolver(usuario, null)).ConfigureAwait(true);
                }
                catch (Exception ex)
                {
                    ElmahHelper.Log(new Exception($"[Eventos #732] El pedido {numero} está borrado, pero no se han podido anular las inscripciones " +
                        $"{string.Join(", ", inscripcionesJustificadas.Select(a => a.Id))}: {ex.Message}", ex));
                }
            }
            return cabPedidoVta;
        }

        private async Task<List<Eventos.InscripcionAfectadaPedidoDTO>> InscripcionesSinFallar(string empresa, int numero)
        {
            try
            {
                return await Inscripciones.AfectadasAlBorrar(empresa, numero).ConfigureAwait(true) ?? new List<Eventos.InscripcionAfectadaPedidoDTO>();
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"[Eventos #732] No se ha podido mirar si el pedido {numero} justifica inscripciones a eventos: {ex.Message}", ex));
                return new List<Eventos.InscripcionAfectadaPedidoDTO>();
            }
        }

        /// <summary>Incidencia 1479: líneas (por SQL, sin ChangeTracker) y cabecera (con lo que haya pendiente en el contexto), todo o nada.</summary>
        private Task BorrarCabeceraConSusLineas(CabPedidoVta cabPedidoVta)
        {
            return UnidadDeTrabajo.TodoONadaAsync(db, $"Borrar el pedido {cabPedidoVta.Número}", async u =>
            {
                _ = await db.Database.ExecuteSqlCommandAsync(SQL_BORRAR_LINEAS_PEDIDO, cabPedidoVta.Empresa, cabPedidoVta.Número).ConfigureAwait(false);
                _ = db.CabPedidoVtas.Remove(cabPedidoVta);
                _ = await db.SaveChangesAsync().ConfigureAwait(false);
            });
        }

        private async Task<List<string>> ProductosLineasVentaABorrar(string empresa, int numero)
        {
            try
            {
                // AsNoTracking: con las líneas en el contexto, EF las borraría él al quitar la cabecera (relación identificadora).
                List<LinPedidoVta> lineas = await db.LinPedidoVtas.AsNoTracking()
                    .Where(l => l.Empresa == empresa && l.Número == numero && l.TipoLinea == Constantes.TiposLineaVenta.PRODUCTO)
                    .ToListAsync().ConfigureAwait(true);
                return Sincronizacion.ProductosLineasVentaSync.ProductosAEncolar(
                    lineas.Select(l => Sincronizacion.CambioLineaVenta.Borrado(Sincronizacion.ProductosLineasVentaSync.Foto(l))));
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"[NestoAPI#705] No se han podido leer las líneas del pedido {numero} para encolar sus productos: {ex.Message}", ex));
                return new List<string>();
            }
        }

        /// <summary>
        /// NestoAPI#538 (B3): tras unir o agrupar, la cabecera de origen que se ha quedado sin NINGUNA línea se borra, dentro de la transacción
        /// que haya (se une a ella) si <see cref="ReglaBorrarPedidoVenta"/> lo permite. Con prepago, enlace cobrado, envío… se queda (lo recoge
        /// el vigilante «pedido-vacio-con-cobro»). Devuelve si la ha borrado. Lo que falle al comprobar no rompe la unión: a ELMAH y se queda.
        /// </summary>
        public async Task<bool> BorrarCabeceraVacia(string empresa, int numero, string operacion)
        {
            string empresaLimpia = empresa?.Trim();
            DatosBorrarPedidoVenta datos;
            try
            {
                if (await (ContarLineas ?? ContarLineasSql)(empresaLimpia, numero).ConfigureAwait(false) > 0)
                {
                    return false;
                }
                datos = await lector.Leer(empresaLimpia, numero).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"[Pedido sin líneas #538] {operacion}: no se ha podido comprobar si el pedido {numero}, que se ha quedado vacío, " +
                    $"se puede borrar; se queda como está: {ex.Message}", ex));
                return false;
            }
            if (ReglaBorrarPedidoVenta.MotivoNoSePuedeBorrar(numero, datos) != null)
            {
                return false;
            }
            try
            {
                return await (BorrarCabeceraVaciaEnBd ?? BorrarCabeceraVaciaSql)(empresaLimpia, numero, operacion).ConfigureAwait(false) > 0;
            }
            catch (Exception ex)
            {
                // Un error de una sentencia (p. ej. una FK que no conocemos) no tumba la unión ni la agrupación: la cabecera se queda.
                ElmahHelper.Log(new Exception($"[Pedido sin líneas #538] {operacion}: el pedido {numero} se ha quedado vacío y no se ha podido borrar; " +
                    $"se queda como está: {ex.Message}", ex));
                return false;
            }
        }

        /// <summary>Para los tests (sin BD): cuántas líneas tiene el pedido. Null = la consulta.</summary>
        internal Func<string, int, Task<int>> ContarLineas { get; set; }
        /// <summary>Para los tests (sin BD): el borrado de la cabecera vacía; devuelve las cabeceras borradas. Null = SQL en un «todo o nada».</summary>
        internal Func<string, int, string, Task<int>> BorrarCabeceraVaciaEnBd { get; set; }

        private Task<int> ContarLineasSql(string empresa, int numero) => db.Database.SqlQuery<int>(
            "SELECT COUNT(*) FROM dbo.LinPedidoVta WHERE Empresa = @empresa AND [Número] = @pedido",
            new SqlParameter("@empresa", empresa), new SqlParameter("@pedido", numero)).FirstOrDefaultAsync();

        private Task<int> BorrarCabeceraVaciaSql(string empresa, int numero, string operacion) =>
            UnidadDeTrabajo.TodoONadaAsync(db, $"{operacion}: borrar el pedido {numero} vacío", u =>
                db.Database.SqlQuery<int>(SQL_BORRAR_CABECERA_VACIA,
                    new SqlParameter("@empresa", empresa), new SqlParameter("@pedido", numero)).FirstOrDefaultAsync());
    }
}
