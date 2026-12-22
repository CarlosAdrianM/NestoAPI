using NestoAPI.Infraestructure.Agencias.RepartoPropio;
using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Entity;
using System.Data.SqlClient;
using System.Linq;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.Reposiciones
{
    /// <summary>
    /// Sugerencia 1760 (Laura Camacho, Reina; Carlos 22/12/26): lo que el reparto propio tiene HOY en una tienda, leído de una vez y sin
    /// escribir nada (<see cref="ILectorParadasTienda"/>). Lo interpreta <see cref="ReglaParadaRepartoTienda"/>.
    /// </summary>
    public class LecturaParadasTienda
    {
        /// <summary>Existe dbo.RepartoParadasReposicion (Scripts/Issue759_ParadasReparto.sql).</summary>
        public bool HayTablaParadas { get; set; }
        /// <summary>Existen dbo.RepartoEnviosInternos y dbo.RepartoBultosMovimientos.</summary>
        public bool HayTablaEnviosInternos { get; set; }
        /// <summary>Paradas «Reposición {tienda}» de hoy sin entregar (el repartidor ya lleva cargado algún bulto de Algete para la tienda).</summary>
        public int ReposicionesPendientes { get; set; }
        /// <summary>La última parada «Reposición {tienda}» entregada hoy (cuándo).</summary>
        public DateTime? ReposicionEntregada { get; set; }
        /// <summary>Envíos internos vivos con destino la tienda y algún bulto ya en una furgoneta.</summary>
        public int InternosEntregaEnFurgoneta { get; set; }
        /// <summary>Envíos internos vivos que salen de la tienda, dados de alta hoy, con algún bulto aún allí.</summary>
        public int InternosRecogidaPendiente { get; set; }
        /// <summary>El último envío interno entregado hoy en la tienda (cuándo).</summary>
        public DateTime? InternoEntregado { get; set; }
        /// <summary>El último bulto de un envío interno recogido hoy en la tienda (cuándo).</summary>
        public DateTime? InternoRecogido { get; set; }
        /// <summary>Existen ReposicionesTraspasos.FechaRecogida y UsuarioRecogida (Scripts/Issue581_ReposicionesTraspasos_Recogida.sql).</summary>
        public bool HayColumnaRecogida { get; set; }
        /// <summary>Existe además ReposicionesTraspasos.LaLleva (Scripts/Issue814_ReposicionesTraspasos_LaLleva.sql).</summary>
        public bool HayColumnaLaLleva { get; set; }
        /// <summary>
        /// Cuándo se llevó el repartidor la puntual de hoy de la tienda a Algete (la primera marcada; las que lleva un compañero no cuentan).
        /// En un día sin viaje del calendario no hay «la de hoy» automática: esto es lo que hace las veces de su recogida.
        /// </summary>
        public DateTime? FechaRecogidaPuntual { get; set; }
        public string UsuarioRecogidaPuntual { get; set; }
    }

    /// <summary>Lo que <see cref="ReglaParadaRepartoTienda"/> concluye de una <see cref="LecturaParadasTienda"/>.</summary>
    public class ParadaRepartoTienda
    {
        /// <summary>El repartidor tiene hoy una parada en la tienda y todavía no la ha hecho: puede llevarse una puntual.</summary>
        public bool Pendiente { get; set; }
        /// <summary>Sin parada pendiente: la hora de la última parada que hizo hoy en la tienda (ya ha pasado). Null si no ha pasado.</summary>
        public DateTime? YaPaso { get; set; }
        /// <summary>Qué le lleva a la tienda o qué recoge allí («una reposición de Algete»). Null sin parada pendiente.</summary>
        public string Que { get; set; }
    }

    /// <summary>
    /// Sugerencia 1760 (Carlos, 22/12/26: «La API sabe cuándo el repartidor va a ir a Reina o a Alcobendas, porque tiene la parada
    /// apuntada en su ruta»). LA REGLA, pura: ¿el repartidor va a pasar hoy por la tienda y aún no ha pasado?
    /// <para>Cuenta como parada pendiente en la tienda (lo que ya está en la ruta de hoy del reparto propio, GET api/RepartoPropio/Envios):</para>
    /// <list type="bullet">
    /// <item>Una parada «Reposición {tienda}» de HOY sin entregar (RepartoParadasReposicion). Nace cuando el repartidor carga en Algete el
    /// primer bulto de una reposición Algete → tienda: lleva algo para la tienda en la furgoneta.</item>
    /// <item>Un envío interno vivo con ENTREGA en la tienda y algún bulto ya en una furgoneta (último movimiento Cargado o Recogido).</item>
    /// <item>Un envío interno vivo con RECOGIDA en la tienda, dado de alta HOY, con algún bulto aún allí.</item>
    /// </list>
    /// <para>No cuenta (ver docs/claude/reposiciones-festivos.md): una reposición Algete → tienda terminada pero sin cargar todavía, el
    /// calendario Algete → tienda, envíos de la agencia 14 o notas de recogida o cobro a la dirección de la tienda, paradas de reposición
    /// de días anteriores sin entregar y envíos internos de días anteriores sin ningún bulto en una furgoneta.</para>
    /// <para>Ya ha pasado (sin parada pendiente): la última parada hecha hoy en la tienda: la reposición entregada, el envío interno
    /// entregado o el último bulto de envío interno recogido allí. Con una parada pendiente, manda la pendiente.</para>
    /// </summary>
    public static class ReglaParadaRepartoTienda
    {
        public static ParadaRepartoTienda Evaluar(LecturaParadasTienda lectura)
        {
            var resultado = new ParadaRepartoTienda();
            if (lectura == null)
            {
                return resultado;
            }
            var que = new List<string>();
            if (lectura.HayTablaParadas && lectura.ReposicionesPendientes > 0)
            {
                que.Add("una reposición de Algete");
            }
            if (lectura.HayTablaEnviosInternos && lectura.InternosEntregaEnFurgoneta > 0)
            {
                que.Add(lectura.InternosEntregaEnFurgoneta == 1 ? "un envío interno" : "envíos internos");
            }
            if (lectura.HayTablaEnviosInternos && lectura.InternosRecogidaPendiente > 0)
            {
                que.Add(lectura.InternosRecogidaPendiente == 1 ? "la recogida de un envío interno" : "la recogida de envíos internos");
            }
            if (que.Any())
            {
                resultado.Pendiente = true;
                resultado.Que = Unir(que);
                return resultado;
            }
            List<DateTime> hechas = new[]
            {
                lectura.HayTablaParadas ? lectura.ReposicionEntregada : null,
                lectura.HayTablaEnviosInternos ? lectura.InternoEntregado : null,
                lectura.HayTablaEnviosInternos ? lectura.InternoRecogido : null
            }.Where(f => f.HasValue).Select(f => f.Value).ToList();
            resultado.YaPaso = hechas.Any() ? hechas.Max() : (DateTime?)null;
            return resultado;
        }

        private static string Unir(List<string> partes)
            => partes.Count == 1 ? partes[0] : string.Join(", ", partes.Take(partes.Count - 1)) + " y " + partes.Last();
    }

    /// <summary>Sugerencia 1760: lee lo que necesita <see cref="ReglaParadaRepartoTienda"/> (y la recogida de la puntual de hoy) de una vez.</summary>
    public interface ILectorParadasTienda
    {
        /// <summary>Null si no se ha podido leer: se trata como «sin parada».</summary>
        Task<LecturaParadasTienda> Leer(string empresa, string tienda, string destino, DateTime hoy);
    }

    /// <summary>Para las pruebas que no lo miran: no se sabe nada (sin parada, como antes).</summary>
    internal sealed class SinLectorParadasTienda : ILectorParadasTienda
    {
        internal static readonly SinLectorParadasTienda Instancia = new SinLectorParadasTienda();

        public Task<LecturaParadasTienda> Leer(string empresa, string tienda, string destino, DateTime hoy)
            => Task.FromResult<LecturaParadasTienda>(null);
    }

    /// <summary>
    /// Sugerencia 1760: UNA consulta corta y de solo lectura (NOLOCK) que solo se hace en un día sin viaje del calendario de la tienda a
    /// Algete. Las tablas y columnas opcionales se comprueban antes (sin ellas, 0/null); lo que nombra columnas que pueden no existir va
    /// por sp_executesql, como <see cref="ViajesReposicionPuntualSql.SQL_VIAJE_DEL_DIA"/>.
    /// </summary>
    public class LectorParadasTiendaSql : ILectorParadasTienda
    {
        private static readonly string ENTREGA_EI = "-(" + ReglasEnviosInternos.BASE_PARADAS + " + 2 * e.Id)";

        internal static readonly string SQL_PARADAS_TIENDA = @"
SET NOCOUNT ON;
DECLARE @hoy datetime = @p0;
DECLARE @manana datetime = DATEADD(day, 1, @p0);
DECLARE @hayParadas bit = CASE WHEN OBJECT_ID('dbo.RepartoParadasReposicion') IS NULL THEN 0 ELSE 1 END;
DECLARE @hayInternos bit = CASE WHEN OBJECT_ID('dbo.RepartoEnviosInternos') IS NULL OR OBJECT_ID('dbo.RepartoBultosMovimientos') IS NULL THEN 0 ELSE 1 END;
DECLARE @hayColumna bit = CASE WHEN OBJECT_ID('dbo.ReposicionesTraspasos') IS NULL OR COL_LENGTH('dbo.ReposicionesTraspasos', 'FechaRecogida') IS NULL
                                 OR COL_LENGTH('dbo.ReposicionesTraspasos', 'UsuarioRecogida') IS NULL THEN 0 ELSE 1 END;
DECLARE @hayLaLleva bit = CASE WHEN @hayColumna = 1 AND COL_LENGTH('dbo.ReposicionesTraspasos', 'LaLleva') IS NOT NULL THEN 1 ELSE 0 END;
DECLARE @repoPendientes int = 0, @repoEntregada datetime = NULL;
DECLARE @eiEntrega int = 0, @eiRecogida int = 0, @eiEntregado datetime = NULL, @eiRecogido datetime = NULL;
DECLARE @fecha datetime = NULL, @usuario varchar(30) = NULL;
IF @hayParadas = 1
BEGIN
    SELECT @repoPendientes = COUNT(*) FROM dbo." + RepositorioParadasReposicion.TABLA + @" WITH (NOLOCK)
    WHERE Destino = @p1 AND Estado = '" + ParadaReposicion.ESTADO_EN_REPARTO + @"' AND Fecha = CAST(@hoy AS date);
    SELECT @repoEntregada = MAX(FechaEntrega) FROM dbo." + RepositorioParadasReposicion.TABLA + @" WITH (NOLOCK)
    WHERE Destino = @p1 AND Estado = '" + ParadaReposicion.ESTADO_ENTREGADA + @"' AND FechaEntrega >= @hoy AND FechaEntrega < @manana;
END
IF @hayInternos = 1
BEGIN
    SELECT @eiEntrega = COUNT(*) FROM dbo." + ReglasEnviosInternos.TABLA + @" e WITH (NOLOCK)
    WHERE e.Estado = '" + EstadosEnvioInterno.PENDIENTE + @"' AND e.Destino = @p1
      AND EXISTS (SELECT 1 FROM dbo.RepartoBultosMovimientos m WITH (NOLOCK)
                  WHERE m.TipoCodigo = 'EI' AND m.EnvioId = " + ENTREGA_EI + @" AND m.Tipo IN ('" + TiposMovimientoBulto.CARGADO + "', '" + TiposMovimientoBulto.RECOGIDO + @"')
                    AND NOT EXISTS (SELECT 1 FROM dbo.RepartoBultosMovimientos p WITH (NOLOCK)
                                    WHERE p.Codigo = m.Codigo AND (p.FechaHora > m.FechaHora OR (p.FechaHora = m.FechaHora AND p.Id > m.Id))));
    SELECT @eiRecogida = COUNT(*) FROM dbo." + ReglasEnviosInternos.TABLA + @" e WITH (NOLOCK)
    WHERE e.Estado = '" + EstadosEnvioInterno.PENDIENTE + @"' AND e.Origen = @p1 AND e.FechaAlta >= @hoy AND e.FechaAlta < @manana
      AND (SELECT COUNT(DISTINCT m.Codigo) FROM dbo.RepartoBultosMovimientos m WITH (NOLOCK)
           WHERE m.TipoCodigo = 'EI' AND m.EnvioId = " + ENTREGA_EI + @") < e.Bultos;
    SELECT @eiEntregado = MAX(e.FechaRecepcion) FROM dbo." + ReglasEnviosInternos.TABLA + @" e WITH (NOLOCK)
    WHERE e.Estado = '" + EstadosEnvioInterno.ENTREGADO + @"' AND e.Destino = @p1 AND e.FechaRecepcion >= @hoy AND e.FechaRecepcion < @manana;
    SELECT @eiRecogido = MAX(m.FechaHora) FROM dbo.RepartoBultosMovimientos m WITH (NOLOCK)
    INNER JOIN dbo." + ReglasEnviosInternos.TABLA + @" e WITH (NOLOCK) ON m.EnvioId = " + ENTREGA_EI + @"
    WHERE m.TipoCodigo = 'EI' AND m.Tipo = '" + TiposMovimientoBulto.RECOGIDO + @"' AND e.Origen = @p1 AND m.FechaHora >= @hoy AND m.FechaHora < @manana;
END
IF @hayColumna = 1
BEGIN
    DECLARE @sql nvarchar(max) = N'SELECT TOP 1 @fecha = FechaRecogida, @usuario = UsuarioRecogida FROM dbo.ReposicionesTraspasos
        WHERE Empresa = @e AND Origen = @o AND Destino = @d AND Herramienta = ''" + HerramientasReposicion.PUNTUAL + @"''
          AND FechaCreacion >= @hoy AND FechaCreacion < DATEADD(day, 1, @hoy) AND FechaRecogida IS NOT NULL'
        + CASE WHEN @hayLaLleva = 1 THEN N' AND LaLleva IS NULL' ELSE N'' END + N' ORDER BY FechaRecogida';
    EXEC sp_executesql @sql,
        N'@e char(3), @o char(3), @d char(3), @hoy datetime, @fecha datetime OUTPUT, @usuario varchar(30) OUTPUT',
        @e = @p2, @o = @p1, @d = @p3, @hoy = @hoy, @fecha = @fecha OUTPUT, @usuario = @usuario OUTPUT;
END
SELECT @hayParadas AS HayTablaParadas, @hayInternos AS HayTablaEnviosInternos,
       ISNULL(@repoPendientes, 0) AS ReposicionesPendientes, @repoEntregada AS ReposicionEntregada,
       ISNULL(@eiEntrega, 0) AS InternosEntregaEnFurgoneta, ISNULL(@eiRecogida, 0) AS InternosRecogidaPendiente,
       @eiEntregado AS InternoEntregado, @eiRecogido AS InternoRecogido,
       @hayColumna AS HayColumnaRecogida, @hayLaLleva AS HayColumnaLaLleva,
       @fecha AS FechaRecogidaPuntual, @usuario AS UsuarioRecogidaPuntual;";

        private readonly NVEntities db;

        public LectorParadasTiendaSql(NVEntities db)
        {
            this.db = db ?? throw new ArgumentNullException(nameof(db));
        }

        public async Task<LecturaParadasTienda> Leer(string empresa, string tienda, string destino, DateTime hoy)
        {
            try
            {
                return await db.Database.SqlQuery<LecturaParadasTienda>(SQL_PARADAS_TIENDA,
                    RegistroReposicionesTraspasosSql.Fecha("@p0", hoy.Date), RegistroReposicionesTraspasosSql.Char("@p1", tienda, 3),
                    RegistroReposicionesTraspasosSql.Char("@p2", empresa, 3), RegistroReposicionesTraspasosSql.Char("@p3", destino, 3))
                    .SingleAsync().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                // Nunca rompe el estado de la puntual: sin lectura, «sin parada» (como antes: solo con un compañero)
                ElmahHelper.Log(new Exception($"[Puntual sin viaje] No se pudo leer si el repartidor pasa hoy por {tienda}: {ex.Message}", ex));
                return null;
            }
        }
    }
}
