using System;
using System.Data.Entity;
using System.Linq;
using System.Threading.Tasks;
using NestoAPI.Models;

namespace NestoAPI.Infraestructure.PedidosVenta
{
    /// <summary>
    /// NestoAPI#926: lo que hace la BD con la <see cref="DecisionPlazosModoFacturacion"/> al guardar la cabecera del pedido en el PUT.
    /// </summary>
    public static class GuardadoPlazosModoFacturacion
    {
        /// <summary>MantenerJunto y ModoFacturacion A LA VEZ (trgCabPedidoVtaModoFacturacion no actúa) y SIN PlazosPago (el bloque de
        /// plazos de trgCabPedidoVtaUpd tampoco).</summary>
        internal const string SQL_REESCRIBIR_MODO =
            "UPDATE dbo.CabPedidoVta SET MantenerJunto = @p0, ModoFacturacion = @p1 WHERE Empresa = @p2 AND [Número] = @p3";

        /// <summary>Tras <c>State = Modified</c>: si los plazos no cambian, PlazosPago no va en el SET.</summary>
        public static void AplicarAlSet(DbContext db, CabPedidoVta cabecera, DecisionPlazosModoFacturacion decision)
        {
            if (db == null || cabecera == null || decision == null || decision.PlazosCambian)
            {
                return;
            }
            db.Entry(cabecera).Property(c => c.PlazosPago).IsModified = false;
        }

        /// <summary>
        /// Encargo C de NestoAPI#926 (cambio de cliente): la cabecera seguida por EF ya tiene puestos los plazos y el modo nuevos. Plazos
        /// iguales salvo el relleno → se deja el valor guardado (EF no los manda y el disparador no actúa). Devuelve la decisión: si
        /// <see cref="DecisionPlazosModoFacturacion.ReescribirModoTrasGuardar"/>, hay que llamar a <see cref="ReescribirModo"/> tras guardar.
        /// </summary>
        public static DecisionPlazosModoFacturacion PrepararConservando(CabPedidoVta cabecera, string plazosGuardados)
        {
            DecisionPlazosModoFacturacion decision = ReglaPlazosModoFacturacion.DecidirConservando(plazosGuardados, cabecera.PlazosPago,
                Constantes.Pedidos.ModosFacturacion.Efectivo(cabecera.ModoFacturacion, cabecera.MantenerJunto));
            if (!decision.PlazosCambian)
            {
                cabecera.PlazosPago = plazosGuardados;
            }
            return decision;
        }

        /// <summary>Vuelve a escribir el modo elegido (dentro de la transacción del guardado).</summary>
        public static Task ReescribirModo(DbContext db, string empresa, int numero, DecisionPlazosModoFacturacion decision) =>
            db.Database.ExecuteSqlCommandAsync(SQL_REESCRIBIR_MODO, decision.MantenerJunto, decision.ModoFacturacion, empresa, numero);

        /// <summary>
        /// El paso que hay que dar tras el SaveChanges del pedido, o null si no hace falta ninguno (entonces el guardado queda como siempre).
        /// </summary>
        public static PasoTrasGuardarPedido TrasGuardar(DbContext db, string empresa, int numero, DecisionPlazosModoFacturacion decision) =>
            decision != null && decision.ReescribirModoTrasGuardar
                ? new PasoTrasGuardarPedido
                {
                    Operacion = $"Guardar el pedido {numero} con su modo de facturación",
                    Ejecutar = () => ReescribirModo(db, empresa, numero, decision)
                }
                : null;

        /// <summary>
        /// Guarda con <paramref name="guardar"/> y, si hay un paso posterior, lo da en la MISMA transacción por el núcleo «todo o nada»
        /// (se une a la de fuera si la hay: UnirPedidos con su TransactionScope). Sin paso posterior, solo <paramref name="guardar"/>.
        /// </summary>
        public static async Task Guardar(DbContext db, Func<Task> guardar, PasoTrasGuardarPedido trasGuardar)
        {
            if (trasGuardar == null)
            {
                await guardar().ConfigureAwait(true);
                return;
            }
            await UnidadDeTrabajo.TodoONadaAsync(db, trasGuardar.Operacion, async u =>
            {
                await guardar().ConfigureAwait(true);
                await trasGuardar.Ejecutar().ConfigureAwait(true);
            }).ConfigureAwait(true);
        }
    }

    /// <summary>
    /// NestoAPI#926 (Carlos 15/12/26): la red de seguridad tras guardar el pedido. Lee de la BD el modo que ha quedado (una consulta corta por
    /// clave, sin seguimiento) y, si su modo efectivo no es el que se quiso guardar, devuelve el aviso para el usuario y lo deja en ELMAH con
    /// «[Modo de facturación no guardado]». NUNCA lanza: si no se puede comprobar, ELMAH y null.
    /// </summary>
    public static class ComprobacionModoFacturacionGuardado
    {
        /// <summary>Para los tests: dónde se registra (null = ELMAH).</summary>
        internal static Action<Exception> Registrador { get; set; }

        public static async Task<AvisoPedidoDTO> Comprobar(NVEntities db, string empresa, int numero, byte modoQueSeQuiso, string plazosPago, string usuario)
        {
            try
            {
                var fila = await db.CabPedidoVtas.AsNoTracking()
                    .Where(c => c.Empresa == empresa && c.Número == numero)
                    .Select(c => new { c.ModoFacturacion, c.MantenerJunto })
                    .FirstOrDefaultAsync().ConfigureAwait(true);
                string mensaje = ReglaPlazosModoFacturacion.MensajeModoNoGuardado(modoQueSeQuiso, fila != null, fila?.ModoFacturacion, fila?.MantenerJunto == true);
                if (mensaje == null)
                {
                    return null;
                }
                byte enBd = Constantes.Pedidos.ModosFacturacion.Efectivo(fila.ModoFacturacion, fila.MantenerJunto);
                Registrar(new Exception($"{ReglaPlazosModoFacturacion.PREFIJO_ELMAH_NO_GUARDADO} Pedido {numero} (empresa {empresa?.Trim()}): " +
                    $"pedido «{Constantes.Pedidos.ModosFacturacion.Nombre(modoQueSeQuiso)}», guardado «{Constantes.Pedidos.ModosFacturacion.Nombre(enBd)}» " +
                    $"(ModoFacturacion {fila.ModoFacturacion?.ToString() ?? "NULL"}, MantenerJunto {(fila.MantenerJunto ? 1 : 0)}); " +
                    $"plazos {plazosPago?.Trim()}; usuario {usuario}."));
                return new AvisoPedidoDTO
                {
                    Tipo = ReglaPlazosModoFacturacion.TIPO_AVISO_MODO_NO_GUARDADO,
                    Mensaje = mensaje,
                    Datos = new { ModoPedido = modoQueSeQuiso, ModoGuardado = enBd }
                };
            }
            catch (Exception ex)
            {
                Registrar(new Exception($"[Modo de facturación] Pedido {numero}: no se ha podido comprobar el modo guardado (el pedido sí se ha guardado): {ex.Message}", ex));
                return null;
            }
        }

        private static void Registrar(Exception ex)
        {
            try
            {
                if (Registrador != null)
                {
                    Registrador(ex);
                }
                else
                {
                    ElmahHelper.Log(ex);
                }
            }
            catch
            {
                // la comprobación nunca rompe el PUT
            }
        }
    }

    /// <summary>NestoAPI#926: un paso que va tras el SaveChanges del pedido, en su misma transacción.</summary>
    public sealed class PasoTrasGuardarPedido
    {
        /// <summary>El nombre de la operación (sale en ELMAH si se deshace).</summary>
        public string Operacion { get; set; }
        public Func<Task> Ejecutar { get; set; }
    }
}
