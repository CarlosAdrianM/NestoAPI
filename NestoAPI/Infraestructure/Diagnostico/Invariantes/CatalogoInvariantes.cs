using NestoAPI.Models;
using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.Linq;

namespace NestoAPI.Infraestructure.Diagnostico.Invariantes
{
    // Incidencia 1629, capa 3 de la red de seguridad contra datos a medias (Carlos 10/12/26): un vigilante nocturno, EN SOMBRA, de las
    // reglas que SIEMPRE deben cumplirse en la BD («invariantes»). Cada una es una consulta de SOLO LECTURA (WITH (NOLOCK), acotada por su
    // fecha de arranque, TOP de ejemplos) que debe devolver 0 filas. Ver docs/claude/plataforma-avisos.md.

    public static class AreasInvariante
    {
        public const string STOCK = "Stock";
        public const string PEDIDOS = "Pedidos";
        public const string FACTURAS = "Facturas";
        public const string CONTABILIDAD = "Contabilidad";
        public const string COBROS = "Cobros";
    }

    /// <summary>Una fila que incumple la regla: <see cref="Referencia"/> la identifica (para no avisar dos veces) y <see cref="Detalle"/> la explica.</summary>
    public class FilaInvariante
    {
        /// <summary>El recuento total (COUNT(*) OVER (), antes del TOP): igual en todas las filas.</summary>
        public int Total { get; set; }
        public string Referencia { get; set; }
        public string Detalle { get; set; }
    }

    /// <summary>Una invariante del catálogo.</summary>
    public class Invariante
    {
        public string Clave { get; set; }
        public string Nombre { get; set; }
        public string Area { get; set; }
        /// <summary>Lo anterior a esta fecha se ignora (para no avisar del histórico).</summary>
        public DateTime Desde { get; set; }
        /// <summary>
        /// La consulta: devuelve Total (COUNT(*) OVER ()), Referencia y Detalle de las filas que incumplen, con TOP (@Tope). Parámetros:
        /// @Desde (la fecha de arranque), @Ahora (hora local del servidor) y @Tope. Null si la invariante se mide con <see cref="Medir"/>.
        /// </summary>
        public string Sql { get; set; }
        /// <summary>Solo para las que reutilizan un vigilante que ya existe (no SQL propio). Recibe la hora y el tope.</summary>
        [JsonIgnore]
        public Func<DateTime, int, List<FilaInvariante>> Medir { get; set; }
        public string QueHacer { get; set; }
        /// <summary>
        /// Se mide y se ve en GET api/Diagnostico/Invariantes y en ELMAH, pero no va al correo de avisos: lo que ya se ha decidido dejar como está.
        /// </summary>
        public bool SinCorreo { get; set; }
    }

    /// <summary>
    /// El catálogo de invariantes (puro: crearlo no toca la BD). Para añadir una: su clave (única, en minúsculas y con guiones), su área, su
    /// fecha de arranque, la consulta con WITH (NOLOCK) en CADA tabla y sin ninguna palabra de escritura (lo comprueba un test) y qué hacer.
    /// </summary>
    public static class CatalogoInvariantes
    {
        /// <summary>Ejemplos por invariante (las filas que se guardan y que se pueden avisar).</summary>
        public const int TOPE_EJEMPLOS = 20;

        /// <summary>Arranque de las del caso de la incidencia 1629 (para ver también lo que dejó el fallo del 10/12).</summary>
        public static readonly DateTime DESDE_INCIDENCIA_1629 = new DateTime(2026, 12, 1);
        /// <summary>Arranque de las demás: desde que existe el vigilante.</summary>
        public static readonly DateTime DESDE_VIGILANTE = new DateTime(2026, 12, 10);
        /// <summary>Novedad 1658 (Carlos 11/12/26): «pedido-vacio-con-cobro» mira desde septiembre (casos 926042, 927599, 927600 y 931624).</summary>
        public static readonly DateTime DESDE_PEDIDO_VACIO_CON_COBRO = new DateTime(2026, 9, 1);

        /// <summary>Pago de un efecto liquidado (Carlos 11/12/26): desde que existen los cobros reservados.</summary>
        public static readonly DateTime DESDE_COBROS_RESERVADOS = new DateTime(2026, 12, 11);

        /// <summary>
        /// Novedad 1659 (Carlos 11/12/26): desde que el prepago va en un asiento aparte (#860, 13/11/26), cuando empezaron los céntimos del
        /// cliente genérico de la tienda online.
        /// </summary>
        public static readonly DateTime DESDE_EXTRACTO_TIENDA = new DateTime(2026, 11, 13);

        /// <summary>
        /// Suplidos (Carlos 22/12/26): la cuenta puente de suplidos (la que tiene IVA «SUP» en el plan de cuentas; hoy la 44000004) es de
        /// saldo cero: sube al pagar por cuenta del cliente y baja al facturárselo. Su saldo tiene que ser SIEMPRE la suma de las líneas
        /// «SUP» de pedido que aún no se han facturado (la línea se mete al pagar). Una fila por empresa que no cuadra; la referencia lleva la
        /// diferencia, así que si cambia se vuelve a avisar. Sin ninguna cuenta con IVA SUP no lee nada más. Foto de hoy: @Desde solo está
        /// por la forma común.
        /// </summary>
        public static readonly DateTime DESDE_SUPLIDOS = new DateTime(2026, 12, 22);

        internal static readonly string SQL_SUPLIDOS_SALDO_DESCUADRADO = $@"SELECT TOP (@Tope) COUNT(*) OVER () AS Total,
       RTRIM(e.[Número]) + '|' + CONVERT(varchar(30), CAST(s.Saldo - q.Pendiente AS money)) AS Referencia,
       'Empresa ' + RTRIM(e.[Número]) + ': la cuenta de suplidos tiene un saldo de ' + CONVERT(varchar(30), CAST(s.Saldo AS money)) +
       ' € y las líneas de suplido sin facturar suman ' + CONVERT(varchar(30), CAST(q.Pendiente AS money)) + ' € (diferencia ' +
       CONVERT(varchar(30), CAST(s.Saldo - q.Pendiente AS money)) + ' €)' AS Detalle
FROM dbo.Empresas e WITH (NOLOCK)
CROSS APPLY (SELECT ISNULL(SUM(c.Debe - c.Haber), 0) AS Saldo
             FROM dbo.PlanCuentas p WITH (NOLOCK)
             JOIN dbo.Contabilidad c WITH (NOLOCK) ON c.Empresa = p.Empresa AND c.[Nº Cuenta] = p.[Nº Cuenta]
             WHERE p.Empresa = e.[Número] AND p.IVA = '{Constantes.Empresas.IVA_SUPLIDO}') s
CROSS APPLY (SELECT ISNULL(SUM(l.[Base Imponible]), 0) AS Pendiente
             FROM dbo.LinPedidoVta l WITH (NOLOCK)
             WHERE l.Empresa = e.[Número] AND l.Estado BETWEEN {Constantes.EstadosLineaVenta.PENDIENTE} AND {Constantes.EstadosLineaVenta.ALBARAN}
               AND l.IVA = '{Constantes.Empresas.IVA_SUPLIDO}') q
WHERE EXISTS (SELECT 1 FROM dbo.PlanCuentas p2 WITH (NOLOCK) WHERE p2.Empresa = e.[Número] AND p2.IVA = '{Constantes.Empresas.IVA_SUPLIDO}')
  AND ROUND(s.Saldo - q.Pendiente, 2) <> 0 AND @Ahora >= @Desde
ORDER BY e.[Número]";

        /// <summary>
        /// Novedad 1659: el extracto del cliente genérico de la tienda online (facturas simplificadas, todo al contado) debe estar SIEMPRE a
        /// cero. Apuntes con pendiente modificados hace más de un día. Carlos 30/12/26 (pedido 930634): no sale el cobro de un pedido que
        /// aún tiene líneas sin facturar (lo que deja «Pasar al extracto»: Nº Documento = el pedido, ReglaPrepagoAlExtracto.Documento);
        /// espera a que se facture. Se compara como texto: la BD no tiene TRY_CONVERT.
        /// </summary>
        internal static readonly string SQL_EXTRACTO_TIENDA_CON_PENDIENTE = $@"SELECT TOP (@Tope) COUNT(*) OVER () AS Total,
       RTRIM(e.Empresa) + '|' + CAST(e.[Nº Orden] AS varchar(20)) AS Referencia,
       'Apunte ' + CAST(e.[Nº Orden] AS varchar(20)) + ' (empresa ' + RTRIM(e.Empresa) + ', tipo ' + RTRIM(e.TipoApunte) + ') ' +
       RTRIM(ISNULL(e.[Nº Documento], '')) + ' del ' + CONVERT(varchar(10), e.Fecha, 103) + ' «' + RTRIM(ISNULL(e.Concepto, '')) + '»: ' +
       CONVERT(varchar(30), e.ImportePdte) + ' € pendientes' AS Detalle
FROM dbo.ExtractoCliente e WITH (NOLOCK)
WHERE e.[Número] = '{Constantes.ClientesEspeciales.TIENDA_ONLINE}' AND e.ImportePdte <> 0 AND e.Fecha >= @Desde
  AND e.Empresa IN ({ExtractosCliente.EmpresasDeLaDeuda.SQL_LISTA})
  AND e.[Fecha Modificación] < DATEADD(day, -1, @Ahora)
  AND NOT (RTRIM(e.TipoApunte) = '{Constantes.TiposExtractoCliente.PAGO}' AND e.Importe < 0
           AND EXISTS (SELECT 1 FROM dbo.CabPedidoVta c WITH (NOLOCK)
                       INNER JOIN dbo.LinPedidoVta l WITH (NOLOCK) ON l.Empresa = c.Empresa AND l.[Número] = c.[Número]
                       WHERE c.Empresa = e.Empresa AND c.[Nº Cliente] = e.[Número]
                         AND CAST(c.[Número] AS varchar(20)) = RTRIM(e.[Nº Documento])
                         AND l.Estado BETWEEN {Constantes.EstadosLineaVenta.PENDIENTE} AND {Constantes.EstadosLineaVenta.ALBARAN}))
ORDER BY e.Fecha, e.[Nº Orden]";

        /// <summary>Reserva viva cuyo apunte de cobro ya no tiene pendiente (o no existe).</summary>
        internal const string SQL_COBRO_RESERVADO_SIN_PENDIENTE = @"SELECT TOP (@Tope) COUNT(*) OVER () AS Total,
       CAST(cr.Id AS varchar(20)) AS Referencia,
       'Reserva ' + CAST(cr.Id AS varchar(20)) + ' (' + cr.Estado + ') del cliente ' + RTRIM(cr.Cliente) + ', ' + RTRIM(cr.Documento) + '/' + RTRIM(cr.Efecto) +
       ', cobro ' + CAST(cr.NumOrdenCobro AS varchar(20)) + ' de ' + CONVERT(varchar(30), cr.ImporteCobro) + ' €' +
       CASE WHEN e.[Nº Orden] IS NULL THEN ' que ya no existe' ELSE ' sin nada pendiente' END AS Detalle
FROM dbo.CobrosReservados cr WITH (NOLOCK)
LEFT JOIN dbo.ExtractoCliente e WITH (NOLOCK) ON e.Empresa = cr.Empresa AND e.[Nº Orden] = cr.NumOrdenCobro
WHERE cr.Fecha >= @Desde AND cr.Estado IN ('Reservado', 'Avisado') AND ISNULL(e.ImportePdte, 0) = 0
ORDER BY cr.Id";

        /// <summary>Impagado (tipo 4, no de gastos) pendiente desde hace más de un día con una reserva viva de su recibo.</summary>
        internal const string SQL_IMPAGADO_CON_RESERVA = @"SELECT TOP (@Tope) COUNT(*) OVER () AS Total,
       RTRIM(i.Empresa) + '|' + CAST(i.[Nº Orden] AS varchar(20)) AS Referencia,
       'Impagado ' + CAST(i.[Nº Orden] AS varchar(20)) + ' del cliente ' + RTRIM(cr.Cliente) + ', ' + RTRIM(cr.Documento) + '/' + RTRIM(cr.Efecto) +
       ', ' + CONVERT(varchar(30), i.ImportePdte) + ' € pendientes desde el ' + CONVERT(varchar(16), i.[Fecha Modificación], 120) +
       ', con la reserva ' + CAST(cr.Id AS varchar(20)) + ' (' + cr.Estado + ') del cobro ' + CAST(cr.NumOrdenCobro AS varchar(20)) AS Detalle
FROM dbo.CobrosReservados cr WITH (NOLOCK)
INNER JOIN dbo.ExtractoCliente i WITH (NOLOCK) ON i.Empresa = cr.Empresa AND i.[Número] = cr.Cliente AND i.[Nº Documento] = cr.Documento
    AND ISNULL(i.Efecto, '') = cr.Efecto AND i.TipoApunte = '4' AND i.ImportePdte > 0 AND i.Concepto NOT LIKE 'Gastos Impagado %'
WHERE cr.Fecha >= @Desde AND cr.Estado IN ('Reservado', 'Avisado') AND i.[Fecha Modificación] < DATEADD(day, -1, @Ahora)
ORDER BY i.[Fecha Modificación]";

        /// <summary>
        /// Diarios de producto que escribe la API y contabiliza EN EL ACTO con prdExtrProducto (lista BLANCA): una fila suya en
        /// PreExtrProducto más de 15 minutos después es un dato a medias. Los que se dejan pendientes a propósito (General, PendRepo,
        /// PendRepo2, RepoAlgAlc, plantillas antiguas, el inventario «_RegInvent») no están y no cuentan.
        /// </summary>
        public static readonly string[] DIARIOS_PRODUCTO_AL_MOMENTO =
        {
            Constantes.DiariosProducto.ENTREGA_FACTURADA,               // _EntregFac: notas de entrega de lo ya facturado (ServicioNotasEntrega)
            Constantes.DiariosProducto.MONTAR_KIT,                      // _MontarKit: UbicacionService.PersistirMontarKit
            AlmacenesFicticios.ReglasAlmacenesFicticios.DIARIO,         // _Ficticio: MovimientoTraspasoStockSql
            ProductosIncompletos.ReglasProductosIncompletos.DIARIO,     // _SacaPieza
            ProductosIncompletos.ReglasProductosIncompletos.DIARIO_BAJA,// _BajaIncom
            Reposiciones.TransaccionDiferenciasReposicionSql.DIARIO,    // _ErrRepo: diferencias de reposición
            Agencias.Perdidos.ReglasEnvioPerdido.DIARIO_PRODUCTOS       // _PerdAgen: la caja de un envío perdido que vuelve (17/12/26)
        };

        public const int MINUTOS_MARGEN_STOCK = 15;
        public const int MINUTOS_MARGEN_FACTURA = 30;
        public const int HORAS_MARGEN_PEDIDO_SIN_LINEAS = 2;
        public const int DIAS_VENTANA_ASIENTOS = 7;
        public const int DIAS_VENTANA_COBROS_TPV = 30;
        /// <summary>Hasta cuántos días después del enlace se busca su cobro contabilizado a mano (pedido 933660, 30/12/26).</summary>
        public const int DIAS_COBRO_A_MANO = 90;

        internal static string ListaSql(IEnumerable<string> valores) => string.Join(", ", valores.Select(v => "'" + v.Replace("'", "''") + "'"));

        public static List<Invariante> Crear()
        {
            return new List<Invariante>
            {
                new Invariante
                {
                    Clave = "preextr-pendiente",
                    Nombre = "Movimientos de stock de la API sin contabilizar (PreExtrProducto de un diario automático de hace más de 15 minutos)",
                    Area = AreasInvariante.STOCK,
                    Desde = DESDE_INCIDENCIA_1629,
                    Sql = $@"SELECT TOP (@Tope) COUNT(*) OVER () AS Total,
       RTRIM(p.Empresa) + '|' + RTRIM(p.Diario) + '|' + CAST(p.[Nº Orden] AS varchar(20)) AS Referencia,
       'Diario ' + RTRIM(p.Diario) + ', producto ' + RTRIM(p.[Número]) + ' en ' + RTRIM(p.[Almacén]) + ', ' + CAST(p.Cantidad AS varchar(10)) +
       ' u., estado ' + CAST(p.Estado AS varchar(6)) + ISNULL(', línea ' + CAST(p.LinPedido AS varchar(20)), '') +
       ISNULL(', traspaso ' + CAST(p.[NºTraspaso] AS varchar(20)), '') + ', del ' + CONVERT(varchar(16), p.[Fecha Modificación], 120) +
       ' (' + RTRIM(ISNULL(p.Usuario, '')) + ')' AS Detalle
FROM dbo.PreExtrProducto p WITH (NOLOCK)
WHERE p.Diario IN ({ListaSql(DIARIOS_PRODUCTO_AL_MOMENTO)})
  AND p.Fecha >= @Desde
  AND p.[Fecha Modificación] < DATEADD(minute, -{MINUTOS_MARGEN_STOCK}, @Ahora)
ORDER BY p.[Fecha Modificación]",
                    QueHacer = "El stock no ha bajado (o subido) aunque el documento ya lo dé por hecho. Si es «_EntregFac», termine la nota con " +
                        "POST api/PedidosVenta/{empresa}/{nota}/TerminarEntrega (primero en ensayo). En los demás diarios, mire en ELMAH qué falló a esa " +
                        "hora y avise a Informática antes de contabilizar el diario a mano (podría llevarse movimientos de otros)."
                },
                new Invariante
                {
                    Clave = "nota-facturada-sin-extracto",
                    Nombre = "Líneas de nota de entrega ya facturadas sin su baja de stock en ExtractoProducto (incidencia 1629)",
                    Area = AreasInvariante.STOCK,
                    Desde = DESDE_INCIDENCIA_1629,
                    Sql = $@"SELECT TOP (@Tope) COUNT(*) OVER () AS Total,
       RTRIM(l.Empresa) + '|' + CAST(l.[Nº Orden] AS varchar(20)) AS Referencia,
       'Nota ' + CAST(l.[Número] AS varchar(20)) + ', línea ' + CAST(l.[Nº Orden] AS varchar(20)) + ', producto ' + RTRIM(ISNULL(l.Producto, '')) +
       ' en ' + RTRIM(ISNULL(l.[Almacén], '')) + ', ' + CAST(l.Cantidad AS varchar(10)) + ' u., modificada el ' +
       CONVERT(varchar(16), l.[Fecha Modificación], 120) AS Detalle
FROM dbo.LinPedidoVta l WITH (NOLOCK)
WHERE l.Estado = {Constantes.EstadosLineaVenta.NOTA_ENTREGA} AND l.YaFacturado = 1 AND l.TipoLinea = 1 AND l.Cantidad <> 0
  AND l.[Fecha Modificación] >= @Desde
  AND l.[Fecha Modificación] < DATEADD(minute, -{MINUTOS_MARGEN_STOCK}, @Ahora)
  AND NOT EXISTS (SELECT 1 FROM dbo.ExtractoProducto x WITH (NOLOCK)
                  WHERE x.Empresa = l.Empresa AND x.[Número] = l.Producto AND x.LinPedido = l.[Nº Orden]
                    AND x.Diario = '{Constantes.DiariosProducto.ENTREGA_FACTURADA}')
ORDER BY l.[Fecha Modificación]",
                    QueHacer = "Es el caso de la incidencia 1629: la nota se dio por entregada pero el stock no bajó. Termínela con " +
                        "POST api/PedidosVenta/{empresa}/{nota}/TerminarEntrega (primero en ensayo; si dice que no hay stock, reciba antes la reposición)."
                },
                new Invariante
                {
                    Clave = "nota-sin-notasentrega",
                    Nombre = "Líneas en nota de entrega (estado −2) sin su fila en NotasEntrega",
                    Area = AreasInvariante.PEDIDOS,
                    Desde = DESDE_INCIDENCIA_1629,
                    Sql = $@"SELECT TOP (@Tope) COUNT(*) OVER () AS Total,
       RTRIM(l.Empresa) + '|' + CAST(l.[Nº Orden] AS varchar(20)) AS Referencia,
       'Pedido ' + CAST(l.[Número] AS varchar(20)) + ', línea ' + CAST(l.[Nº Orden] AS varchar(20)) + ', ' + RTRIM(ISNULL(l.Producto, '')) +
       ', modificada el ' + CONVERT(varchar(16), l.[Fecha Modificación], 120) + ' (' + RTRIM(ISNULL(l.Usuario, '')) + ')' AS Detalle
FROM dbo.LinPedidoVta l WITH (NOLOCK)
WHERE l.Estado = {Constantes.EstadosLineaVenta.NOTA_ENTREGA}
  AND l.[Fecha Modificación] >= @Desde
  AND l.[Fecha Modificación] < DATEADD(minute, -{MINUTOS_MARGEN_STOCK}, @Ahora)
  AND NOT EXISTS (SELECT 1 FROM dbo.NotasEntrega n WITH (NOLOCK) WHERE n.[NºOrden] = l.[Nº Orden])
ORDER BY l.[Fecha Modificación]",
                    QueHacer = "La línea dice que salió en una nota de entrega, pero la nota no existe: no saldrá en «Notas de entrega sin fecha» ni se " +
                        "podrá facturar bien. Mire en ELMAH qué falló a esa hora y avise a Informática."
                },
                new Invariante
                {
                    Clave = "linea-facturada-sin-factura",
                    Nombre = "Líneas facturadas (estado 4) sin número de factura o con una que no existe en CabFacturaVta",
                    Area = AreasInvariante.FACTURAS,
                    Desde = DESDE_INCIDENCIA_1629,
                    Sql = $@"SELECT TOP (@Tope) COUNT(*) OVER () AS Total,
       RTRIM(l.Empresa) + '|' + CAST(l.[Nº Orden] AS varchar(20)) AS Referencia,
       'Pedido ' + CAST(l.[Número] AS varchar(20)) + ', línea ' + CAST(l.[Nº Orden] AS varchar(20)) + ', factura «' + RTRIM(ISNULL(l.[Nº Factura], '')) +
       '», modificada el ' + CONVERT(varchar(16), l.[Fecha Modificación], 120) + ' (' + RTRIM(ISNULL(l.Usuario, '')) + ')' AS Detalle
FROM dbo.LinPedidoVta l WITH (NOLOCK)
WHERE l.Estado = {Constantes.EstadosLineaVenta.FACTURA}
  AND l.[Fecha Modificación] >= @Desde
  AND l.[Fecha Modificación] < DATEADD(minute, -{MINUTOS_MARGEN_STOCK}, @Ahora)
  AND (l.[Nº Factura] IS NULL OR RTRIM(l.[Nº Factura]) = ''
       OR NOT EXISTS (SELECT 1 FROM dbo.CabFacturaVta f WITH (NOLOCK) WHERE f.Empresa = l.Empresa AND f.[Número] = l.[Nº Factura]))
ORDER BY l.[Fecha Modificación]",
                    QueHacer = "La línea está facturada pero su factura no existe: no está en ningún libro de IVA ni en Verifactu. Avise a Informática " +
                        "con el pedido y la línea; no la toque a mano."
                },
                new Invariante
                {
                    Clave = "linea-albaran-sin-albaran",
                    Nombre = "Líneas de producto en albarán o factura (estado 2 o 4) sin número de albarán o con uno que no existe en CabAlbaránVta",
                    Area = AreasInvariante.PEDIDOS,
                    Desde = DESDE_INCIDENCIA_1629,
                    Sql = $@"SELECT TOP (@Tope) COUNT(*) OVER () AS Total,
       RTRIM(l.Empresa) + '|' + CAST(l.[Nº Orden] AS varchar(20)) AS Referencia,
       'Pedido ' + CAST(l.[Número] AS varchar(20)) + ', línea ' + CAST(l.[Nº Orden] AS varchar(20)) + ', estado ' + CAST(l.Estado AS varchar(6)) +
       ', albarán ' + ISNULL(CAST(l.[Nº Albarán] AS varchar(20)), '(ninguno)') + ', modificada el ' + CONVERT(varchar(16), l.[Fecha Modificación], 120) AS Detalle
FROM dbo.LinPedidoVta l WITH (NOLOCK)
WHERE l.Estado IN ({Constantes.EstadosLineaVenta.ALBARAN}, {Constantes.EstadosLineaVenta.FACTURA}) AND l.TipoLinea = 1
  AND l.[Fecha Modificación] >= @Desde
  AND l.[Fecha Modificación] < DATEADD(minute, -{MINUTOS_MARGEN_STOCK}, @Ahora)
  AND (l.[Nº Albarán] IS NULL
       OR NOT EXISTS (SELECT 1 FROM dbo.CabAlbaránVta a WITH (NOLOCK) WHERE a.Empresa = l.Empresa AND a.[Número] = l.[Nº Albarán]))
ORDER BY l.[Fecha Modificación]",
                    QueHacer = "Un producto servido sin albarán: el stock y la trazabilidad no cuadran. Las líneas de cuenta contable o portes facturadas " +
                        "sin albarán son legítimas y no salen aquí. Avise a Informática con el pedido y la línea."
                },
                new Invariante
                {
                    // Carlos 18/12/26: la consulta de descuadres que lanzaba él cada mañana (stock de ALG, empresas 1 + 3, contra la suma
                    // de sus ubicaciones vivas). Es una foto de hoy, sin histórico que ignorar: @Desde solo está por la forma común.
                    // Medida en real: 1,6 s y 0 filas.
                    Clave = "stock-alg-descuadrado-con-ubicaciones",
                    Nombre = "Productos que se ubican cuyo stock de Algete no coincide con la suma de sus ubicaciones",
                    Area = AreasInvariante.STOCK,
                    Desde = new DateTime(2026, 12, 18),
                    Sql = $@"SELECT TOP (@Tope) COUNT(*) OVER () AS Total,
       RTRIM(p.[Número]) + '|' + CAST(s.Stock - u.Ubicado AS varchar(12)) AS Referencia,
       'Producto ' + RTRIM(p.[Número]) + ' (' + RTRIM(ISNULL(p.Nombre, '')) + '): stock en Algete ' + CAST(s.Stock AS varchar(12)) +
       ', en sus ubicaciones ' + CAST(u.Ubicado AS varchar(12)) AS Detalle
FROM dbo.Productos p WITH (NOLOCK)
CROSS APPLY (SELECT ISNULL(SUM(x.Cantidad), 0) AS Stock FROM dbo.ExtractoProducto x WITH (NOLOCK)
             WHERE x.Empresa IN ('1', '3') AND x.[Número] = p.[Número] AND x.[Almacén] = '{Constantes.Almacenes.ALGETE}') s
CROSS APPLY (SELECT ISNULL(SUM(b.Cantidad), 0) AS Ubicado FROM dbo.Ubicaciones b WITH (NOLOCK)
             WHERE b.Empresa IN ('1', '3') AND b.[Número] = p.[Número] AND b.[Almacén] = '{Constantes.Almacenes.ALGETE}' AND b.Estado >= 0) u
WHERE p.Empresa = '{Constantes.Empresas.EMPRESA_POR_DEFECTO}' AND p.Ubicar <> 0 AND p.Ficticio = 0 AND s.Stock <> u.Ubicado AND @Ahora >= @Desde
ORDER BY p.[Número]",
                    QueHacer = "El stock del producto en Algete (empresas 1 y 3) y lo que suman sus ubicaciones (estado 0 o mayor) deben ser iguales. " +
                        "Avise a Informática con el producto: hay que ver qué movimiento no pasó por las ubicaciones antes de cuadrarlo, y si hace " +
                        "falta, contarlo en su hueco con Ariadna."
                },
                new Invariante
                {
                    Clave = "recoger-fuera-de-rango",
                    Nombre = "Líneas de producto con «Recoger» negativo o mayor que la cantidad",
                    Area = AreasInvariante.PEDIDOS,
                    Desde = DESDE_VIGILANTE,
                    Sql = $@"SELECT TOP (@Tope) COUNT(*) OVER () AS Total,
       RTRIM(l.Empresa) + '|' + CAST(l.[Nº Orden] AS varchar(20)) AS Referencia,
       'Pedido ' + CAST(l.[Número] AS varchar(20)) + ', línea ' + CAST(l.[Nº Orden] AS varchar(20)) + ', ' + RTRIM(ISNULL(l.Producto, '')) +
       ': cantidad ' + CAST(l.Cantidad AS varchar(10)) + ', recoger ' + CAST(l.Recoger AS varchar(10)) + ', estado ' + CAST(l.Estado AS varchar(6)) AS Detalle
FROM dbo.LinPedidoVta l WITH (NOLOCK)
WHERE l.TipoLinea = 1 AND l.Cantidad > 0 AND (l.Recoger < 0 OR l.Recoger > l.Cantidad)
  AND l.[Fecha Modificación] >= @Desde
ORDER BY l.[Fecha Modificación]",
                    QueHacer = "Lo que se sirve es Cantidad − Recoger: con Recoger fuera de 0..Cantidad se serviría una cantidad negativa o de más. " +
                        "Corrija la línea en el pedido (o avise a Informática si tiene picking o albarán). Los abonos (cantidad negativa) no se miran."
                },
                new Invariante
                {
                    Clave = "asiento-descuadrado",
                    Nombre = $"Asientos descuadrados (Debe ≠ Haber) de los últimos {DIAS_VENTANA_ASIENTOS} días",
                    Area = AreasInvariante.CONTABILIDAD,
                    Desde = DESDE_VIGILANTE,
                    Sql = $@"SELECT TOP (@Tope) COUNT(*) OVER () AS Total,
       RTRIM(c.Empresa) + '|' + CAST(c.Asiento AS varchar(20)) + '|' + CONVERT(varchar(10), MIN(c.Fecha), 120) AS Referencia,
       'Empresa ' + RTRIM(c.Empresa) + ', asiento ' + CAST(c.Asiento AS varchar(20)) + ' del ' + CONVERT(varchar(10), MIN(c.Fecha), 103) +
       ': Debe ' + CONVERT(varchar(30), SUM(c.Debe)) + ', Haber ' + CONVERT(varchar(30), SUM(c.Haber)) +
       ', diario ' + RTRIM(ISNULL(MAX(c.Diario), '')) + ' (' + RTRIM(ISNULL(MAX(c.Usuario), '')) + ')' AS Detalle
FROM dbo.Contabilidad c WITH (NOLOCK)
WHERE c.Asiento IS NOT NULL
  AND c.Fecha >= DATEADD(day, -60, CASE WHEN @Desde > DATEADD(day, -{DIAS_VENTANA_ASIENTOS}, @Ahora) THEN @Desde ELSE DATEADD(day, -{DIAS_VENTANA_ASIENTOS}, @Ahora) END)
  AND EXISTS (SELECT 1 FROM dbo.Contabilidad r WITH (NOLOCK)
              WHERE r.Empresa = c.Empresa AND r.Asiento = c.Asiento
                AND r.Fecha >= CASE WHEN @Desde > DATEADD(day, -{DIAS_VENTANA_ASIENTOS}, @Ahora) THEN @Desde ELSE DATEADD(day, -{DIAS_VENTANA_ASIENTOS}, @Ahora) END)
GROUP BY c.Empresa, c.Asiento
HAVING ABS(SUM(c.Debe) - SUM(c.Haber)) >= 0.005
ORDER BY MIN(c.Fecha)",
                    QueHacer = "Un asiento que no cuadra descuadra el balance. Mírelo en Nesto (extracto de la cuenta) y avise a Administración e Informática " +
                        "antes del cierre del mes."
                },
                new Invariante
                {
                    Clave = "rectificativa-sin-vinculacion",
                    Nombre = "Facturas rectificativas (series RV y RC) sin ninguna vinculación con la factura que rectifican",
                    Area = AreasInvariante.FACTURAS,
                    Desde = DESDE_VIGILANTE,
                    Sql = $@"SELECT TOP (@Tope) COUNT(*) OVER () AS Total,
       RTRIM(f.Empresa) + '|' + RTRIM(f.[Número]) AS Referencia,
       'Factura ' + RTRIM(f.[Número]) + ' (empresa ' + RTRIM(f.Empresa) + ') del ' + CONVERT(varchar(10), f.Fecha, 103) + ', cliente ' +
       RTRIM(ISNULL(f.[Nº Cliente], '')) + ' (' + RTRIM(ISNULL(f.Usuario, '')) + ')' AS Detalle
FROM dbo.CabFacturaVta f WITH (NOLOCK)
WHERE RTRIM(f.Serie) IN ('RV', 'RC')
  AND f.Fecha >= @Desde
  AND f.[Fecha Modificación] < DATEADD(minute, -{MINUTOS_MARGEN_FACTURA}, @Ahora)
  AND NOT EXISTS (SELECT 1 FROM dbo.LinFacturaVtaRectificacion r WITH (NOLOCK)
                  WHERE r.Empresa = f.Empresa AND r.NumeroFactura = RTRIM(f.[Número]))
ORDER BY f.Fecha",
                    QueHacer = "Verifactu necesita saber qué factura rectifica cada rectificativa. Si se hizo copiando la factura, falló el paso de las " +
                        "vinculaciones (GestorCopiaPedidos); si se hizo a mano, la búsqueda automática no encontró la original. Avise a Informática."
                },
                new Invariante
                {
                    Clave = "factura-sin-datos-fiscales",
                    Nombre = "Facturas de la empresa 1 sin los datos fiscales guardados (nombre o NIF)",
                    Area = AreasInvariante.FACTURAS,
                    Desde = DESDE_VIGILANTE,
                    Sql = $@"SELECT TOP (@Tope) COUNT(*) OVER () AS Total,
       RTRIM(f.Empresa) + '|' + RTRIM(f.[Número]) AS Referencia,
       'Factura ' + RTRIM(f.[Número]) + ' del ' + CONVERT(varchar(10), f.Fecha, 103) + ', cliente ' + RTRIM(ISNULL(f.[Nº Cliente], '')) +
       ' (' + RTRIM(ISNULL(f.Usuario, '')) + ')' AS Detalle
FROM dbo.CabFacturaVta f WITH (NOLOCK)
WHERE f.Empresa = '{Constantes.Empresas.EMPRESA_POR_DEFECTO}'
  AND f.Fecha >= @Desde
  AND f.[Fecha Modificación] < DATEADD(minute, -{MINUTOS_MARGEN_FACTURA}, @Ahora)
  AND (f.NombreFiscal IS NULL OR RTRIM(f.NombreFiscal) = '' OR f.CifNif IS NULL OR RTRIM(f.CifNif) = '')
  -- 30/12/26 (CV2600877): la apartada a propósito con «No declarar» (anterior a Verifactu) ya está vista y decidida: no se repite cada noche
  AND ISNULL(RTRIM(f.VerifactuEstado), '') <> '{Verifactu.VerifactuJobsService.ESTADO_DESCARTADA}'
ORDER BY f.Fecha",
                    QueHacer = "La factura se creó pero no se guardaron los datos fiscales del cliente (ServicioFacturas.PersistirDatosFiscalesFactura): la " +
                        "factura y Verifactu saldrían con los datos de hoy de la ficha, no con los del día de la factura. Desde el 21/12/26 la API no factura " +
                        "si la ficha principal no tiene nombre (ReglaDatosFiscalesParaFacturar), y desde el 22/12/26 tampoco una factura completa sin NIF " +
                        "(rectificativas, abonos y la espejo sí, con aviso). " +
                        "Si falta el nombre, vino de Nesto viejo u otro programa. Escríbalo en la ficha principal del cliente y complete la factura con " +
                        "POST api/Verifactu/CompletarDatosFiscales (ensayo por defecto): rellena lo que le falta y la manda a Verifactu. Avise a Informática."
                },
                // Incidencia 1629, capa 2 (11/12/26): el «a medias» de un camino que NO va en una transacción (facturar encadena procedimientos):
                // la copia que abona sin facturar deja en RectificativaPendiente qué línea de qué factura rectifica, y ServicioFacturas.
                // VincularRectificativaPendiente, al facturar por la API, la pasa a LinFacturaVtaRectificacion y la borra (best-effort, después
                // de prdCrearFacturaVta). Si la línea ya está facturada y la fila sigue ahí, ese paso no se hizo (o no se terminó). Las copias
                // facturan en serie NV, así que «rectificativa-sin-vinculacion» (solo RV/RC) no lo ve.
                new Invariante
                {
                    Clave = "rectificativa-pendiente-sin-vincular",
                    Nombre = "Líneas de abono ya facturadas cuya vinculación sigue pendiente (RectificativaPendiente)",
                    Area = AreasInvariante.FACTURAS,
                    Desde = DESDE_INCIDENCIA_1629,
                    Sql = $@"SELECT TOP (@Tope) COUNT(*) OVER () AS Total,
       RTRIM(rp.Empresa) + '|' + CAST(rp.NumeroPedido AS varchar(20)) + '|' + CAST(rp.NumeroLinea AS varchar(20)) AS Referencia,
       'Pedido ' + CAST(rp.NumeroPedido AS varchar(20)) + ', línea ' + CAST(rp.NumeroLinea AS varchar(20)) + ': facturada en la ' + RTRIM(f.[Número]) +
       ' del ' + CONVERT(varchar(10), f.Fecha, 103) + ' y sin vincular a la ' + RTRIM(rp.FacturaOriginalNumero) + ' (línea ' +
       CAST(rp.FacturaOriginalLinea AS varchar(20)) + ')' +
       CASE WHEN EXISTS (SELECT 1 FROM dbo.LinFacturaVtaRectificacion r WITH (NOLOCK)
                         WHERE r.Empresa = l.Empresa AND r.NumeroFactura = RTRIM(f.[Número]) AND r.NumeroLinea = l.[Nº Orden])
            THEN ' (la vinculación sí está: falta borrar la pendiente)' ELSE '' END AS Detalle
FROM dbo.RectificativaPendiente rp WITH (NOLOCK)
INNER JOIN dbo.LinPedidoVta l WITH (NOLOCK) ON l.Empresa = rp.Empresa AND l.[Número] = rp.NumeroPedido AND l.[Nº Orden] = rp.NumeroLinea
INNER JOIN dbo.CabFacturaVta f WITH (NOLOCK) ON f.Empresa = l.Empresa AND f.[Número] = l.[Nº Factura]
WHERE l.Estado = {Constantes.EstadosLineaVenta.FACTURA}
  AND f.Fecha >= @Desde
  AND f.[Fecha Modificación] < DATEADD(minute, -{MINUTOS_MARGEN_FACTURA}, @Ahora)
ORDER BY f.Fecha",
                    QueHacer = "La factura salió pero no se pasaron sus vinculaciones (qué factura rectifica cada línea): Verifactu no la declara como " +
                        "rectificativa. Avise a Informática: hay que crear las filas de LinFacturaVtaRectificacion desde RectificativaPendiente (lo que hace " +
                        "ServicioFacturas.VincularRectificativaPendiente), borrar las pendientes y enviar la factura a Verifactu. Si el detalle dice que la " +
                        "vinculación ya está, solo sobra la pendiente (y mientras siga, lo abonado de esa línea cuenta dos veces al volver a abonar la factura)."
                },
                new Invariante
                {
                    Clave = "cobro-tpv-rendido",
                    Nombre = $"Cobros con tarjeta autorizados que no se pudieron contabilizar tras los reintentos (últimos {DIAS_VENTANA_COBROS_TPV} días)",
                    Area = AreasInvariante.COBROS,
                    Desde = DESDE_VIGILANTE,
                    Sql = $@"SELECT TOP (@Tope) COUNT(*) OVER () AS Total,
       'PagosTPV|' + CAST(m.id AS varchar(20)) AS Referencia,
       'Reintento rendido el ' + CONVERT(varchar(16), m.Fecha, 120) + ': ' + LEFT(ISNULL(m.Anterior, ''), 300) AS Detalle
FROM dbo.Modificaciones m WITH (NOLOCK)
WHERE m.Tabla = '{Pagos.ReintentoContabilizacionCobroTPV.TABLA_RASTRO}'
  AND m.Fecha >= CASE WHEN @Desde > DATEADD(day, -{DIAS_VENTANA_COBROS_TPV}, @Ahora) THEN @Desde ELSE DATEADD(day, -{DIAS_VENTANA_COBROS_TPV}, @Ahora) END
  AND m.Anterior LIKE '%{Pagos.ReintentoContabilizacionCobroTPV.PROCESO}%'
  AND m.Nuevo LIKE '%""Resultado"":""Se rinde""%'
ORDER BY m.Fecha",
                    QueHacer = "El cliente ha pagado con tarjeta y el cobro no está apuntado (ni en su extracto ni como prepago): Administración ya recibió " +
                        "un correo «NestoPago» de ese cobro. Compruebe que se ha apuntado a mano; si ya está, no haga nada (sigue saliendo hasta que pasen los días de la ventana)."
                },
                // Carlos 30/12/26: las cabeceras vacías SIN dinero a su nombre no son un fallo: se quedan como rastro de lo que le fue pasando
                // al pedido (unir, mover o borrar sus líneas) y se aceptan. El invariante «pedido-sin-lineas» se ha retirado; las que tienen un
                // prepago o un enlace cobrado siguen saliendo en «pedido-vacio-con-cobro».
                new Invariante
                {
                    Clave = "pedido-vacio-con-cobro",
                    Nombre = "Pedidos sin ninguna línea con dinero a su nombre (prepago sin facturar o enlace de pago cobrado)",
                    Area = AreasInvariante.PEDIDOS,
                    Desde = DESDE_PEDIDO_VACIO_CON_COBRO,
                    Sql = $@"SELECT TOP (@Tope) COUNT(*) OVER () AS Total,
       RTRIM(c.Empresa) + '|' + CAST(c.[Número] AS varchar(20)) AS Referencia,
       'Pedido ' + CAST(c.[Número] AS varchar(20)) + ' (empresa ' + RTRIM(c.Empresa) + ') del cliente ' + RTRIM(ISNULL(c.[Nº Cliente], '')) +
       ' sin líneas' + ISNULL(', prepagos sin facturar ' + CONVERT(varchar(30), pp.Importe) + ' € (' + CAST(pp.Filas AS varchar(10)) + ')', '') +
       ISNULL(', cobrado con enlace ' + CONVERT(varchar(30), tpv.Importe) + ' € (' + CAST(tpv.Enlaces AS varchar(10)) + ', orden ' + RTRIM(tpv.Orden) + ')' +
              CASE WHEN tpv.ConApunte > 0 THEN ', cobro contabilizado sin liquidar: ' + CONVERT(varchar(30), tpv.PendienteApunte) + ' €' ELSE '' END +
              CASE WHEN tpv.SinContabilizar > 0 THEN ', sin contabilizar' ELSE '' END, '') +
       ', modificado el ' + CONVERT(varchar(16), c.[Fecha Modificación], 120) + ' (' + RTRIM(ISNULL(c.Usuario, '')) + ')' AS Detalle
FROM dbo.CabPedidoVta c WITH (NOLOCK)
OUTER APPLY (SELECT SUM(p.Importe) AS Importe, COUNT(*) AS Filas
             FROM dbo.Prepagos p WITH (NOLOCK)
             WHERE p.Empresa = c.Empresa AND p.Pedido = c.[Número] AND p.Factura IS NULL
             HAVING COUNT(*) > 0) pp
OUTER APPLY (SELECT SUM(t.Importe) AS Importe, COUNT(*) AS Enlaces, MIN(t.NumeroOrden) AS Orden,
                    SUM(CASE WHEN ex.Apuntes IS NOT NULL THEN 1 ELSE 0 END) AS ConApunte,
                    SUM(ISNULL(ex.Pendiente, 0)) AS PendienteApunte,
                    SUM(CASE WHEN ex.Apuntes IS NULL THEN 1 ELSE 0 END) AS SinContabilizar
             FROM dbo.PagosTPV t WITH (NOLOCK)
             -- el apunte «Pago TPV» del cobro en el extracto del cliente: TipoApunte 3 y Nº Documento = los 10 últimos de la orden
             OUTER APPLY (SELECT COUNT(*) AS Apuntes, ABS(SUM(e.ImportePdte)) AS Pendiente, SUM(ABS(e.ImportePdte)) AS PendienteAbs
                          FROM dbo.ExtractoCliente e WITH (NOLOCK)
                          WHERE e.Empresa = t.Empresa AND e.[Número] = t.Cliente AND e.TipoApunte = '{Constantes.TiposExtractoCliente.PAGO}'
                            AND e.[Nº Documento] = RIGHT(RTRIM(t.NumeroOrden), 10)
                          HAVING COUNT(*) > 0) ex
             WHERE t.EmpresaPedido = c.Empresa AND t.Pedido = c.[Número] AND t.Estado = '{Constantes.EstadosPagoTPV.AUTORIZADO}'
               -- cobrado y contabilizado con su apunte liquidado: no es una alarma (Carlos 14/12/26)
               AND NOT (ex.Apuntes IS NOT NULL AND ex.PendienteAbs = 0)
               -- contabilizado a mano (pedido 933660, Carlos 30/12/26): el apunte del banco lleva «TPV » y la orden en el concepto
               AND NOT (ex.Apuntes IS NULL
                        AND EXISTS (SELECT 1 FROM dbo.Contabilidad k WITH (NOLOCK)
                                    WHERE k.Empresa = t.Empresa AND k.Debe > 0
                                      AND k.Fecha >= DATEADD(day, -1, t.FechaCreacion) AND k.Fecha < DATEADD(day, {DIAS_COBRO_A_MANO + 1}, t.FechaCreacion)
                                      AND k.Concepto LIKE '%TPV ' + RTRIM(t.NumeroOrden) + '%'))
               -- el cobro es un prepago (#849) en este pedido (ya sale en «pp») o en el pedido al que siguió a las líneas
               AND NOT EXISTS (SELECT 1 FROM dbo.Prepagos p2 WITH (NOLOCK)
                               WHERE p2.Empresa = t.EmpresaPedido AND p2.ConceptoAdicional LIKE '%' + RTRIM(t.NumeroOrden) + '%')
             HAVING COUNT(*) > 0) tpv
WHERE c.Fecha >= @Desde
  AND c.[Fecha Modificación] < DATEADD(hour, -{HORAS_MARGEN_PEDIDO_SIN_LINEAS}, @Ahora)
  AND NOT EXISTS (SELECT 1 FROM dbo.LinPedidoVta l WITH (NOLOCK) WHERE l.Empresa = c.Empresa AND l.[Número] = c.[Número])
  AND (pp.Filas IS NOT NULL OR tpv.Enlaces IS NOT NULL)
ORDER BY c.[Fecha Modificación]",
                    QueHacer = "El cliente ha pagado un pedido que ya no tiene nada (novedad 1658: el pago del 931624 hizo retener el 932837 en el picking). " +
                        "Pase el prepago al pedido donde fueron sus líneas o devuélvalo (Administración); si el dinero era de otro pedido del cliente, " +
                        "muévalo allí. No borre la cabecera hasta que el cobro esté resuelto. Un enlace cobrado cuyo apunte «Pago TPV» ya está " +
                        "liquidado no sale (Carlos 14/12/26); si dice «cobro contabilizado sin liquidar», el dinero está a cuenta del cliente: " +
                        "liquídelo con la factura de las líneas; si dice «sin contabilizar», no hay ni apunte (tampoco uno hecho a mano con «TPV » y la orden en el " +
                        "concepto) ni prepago de ese cobro: Administración."
                },
                new Invariante
                {
                    Clave = "prepagos-huerfanos",
                    Nombre = "Prepagos sin facturar que se han quedado sin pedido donde aplicarse (el vigilante de las 7:20)",
                    Area = AreasInvariante.COBROS,
                    Desde = Pagos.ReglaPrepagosHuerfanos.DESDE,
                    Medir = MedirPrepagosHuerfanos,
                    QueHacer = "Los avisa a Administración el job «prepagos-huerfanos» (L-V 7:20), cada uno una sola vez; aquí solo se cuentan. " +
                        "Qué hacer con cada caso, en el correo de ese aviso o en GET api/Prepagos/Huerfanos."
                },
                new Invariante
                {
                    Clave = "extracto-tienda-con-pendiente",
                    Nombre = "Apuntes con pendiente del cliente genérico de la tienda online (su extracto debe estar siempre a cero)",
                    Area = AreasInvariante.COBROS,
                    Desde = DESDE_EXTRACTO_TIENDA,
                    Sql = SQL_EXTRACTO_TIENDA_CON_PENDIENTE,
                    QueHacer = "El cliente de las facturas simplificadas de la tienda lo paga todo al contado: no puede deber ni tener nada a favor " +
                        "(novedad 1659). Si son céntimos (±0,01 € entre la factura y el prepago), regularícelos con POST " +
                        "api/ExtractosCliente/RegularizarCentimos (ensayo primero) y mire en ELMAH «[Céntimo del extracto]» por qué no se hizo al " +
                        "facturar. Si es más, falta liquidar un cobro con su factura o hay un prepago mal aplicado: Administración. El cobro de " +
                        "un pedido que aún no se ha facturado del todo («Pasar al extracto») no sale: espera a su factura."
                },
                new Invariante
                {
                    Clave = "suplidos-saldo-descuadrado",
                    Nombre = "La cuenta de suplidos no cuadra con las líneas de suplido de pedido sin facturar",
                    Area = AreasInvariante.CONTABILIDAD,
                    Desde = DESDE_SUPLIDOS,
                    Sql = SQL_SUPLIDOS_SALDO_DESCUADRADO,
                    QueHacer = "La cuenta de suplidos (IVA «SUP» en el plan de cuentas) es de saldo cero: lo pagado por cuenta de un cliente tiene que " +
                        "estar en una línea de suplido de su pedido hasta que se le factura. Si el saldo es mayor, hay un pago sin su línea en el " +
                        "pedido (o con menos importe); si es menor, una línea de suplido sin su pago contabilizado. Mire solo lo abierto: los " +
                        "últimos apuntes de la cuenta y las líneas con IVA SUP sin facturar. Administración."
                },
                new Invariante
                {
                    Clave = "inmovilizado-serie-repetida",
                    Nombre = "Dos inmovilizados vivos con el mismo producto y número de serie",
                    Area = AreasInvariante.CONTABILIDAD,
                    Desde = DESDE_INMOVILIZADO_SERIE,
                    Sql = SQL_INMOVILIZADO_SERIE_REPETIDA,
                    QueHacer = "Un aparato no puede estar en dos inmovilizados (caso 1822 y 1828, NestoAPI#913). Lea la serie en los dos aparatos y corrija " +
                        "la descripción y el número de serie de la ficha equivocada; mire también su registro en la ventana de Alquileres. Si de " +
                        "verdad es el mismo aparato, sobra un inmovilizado: Administración."
                },
                new Invariante
                {
                    Clave = "cobro-reservado-sin-pendiente",
                    Nombre = "Cobros reservados a un efecto (reserva viva) cuyo apunte ya no tiene nada pendiente",
                    Area = AreasInvariante.COBROS,
                    Desde = DESDE_COBROS_RESERVADOS,
                    Medir = (ahora, tope) => MedirCobrosReservados(SQL_COBRO_RESERVADO_SIN_PENDIENTE, ahora, tope),
                    QueHacer = "Alguien ha liquidado a mano el cobro reservado (o se ha borrado el apunte) y la reserva sigue viva: el picking lo " +
                        "sigue tratando como reservado. Mire con qué se liquidó y libere la reserva (POST api/Cobros/Reservados/{id}/Liberar)."
                },
                new Invariante
                {
                    Clave = "impagado-con-reserva-sin-liquidar",
                    Nombre = "Impagados pendientes de más de un día con un cobro reservado vivo de su recibo",
                    Area = AreasInvariante.COBROS,
                    Desde = DESDE_COBROS_RESERVADOS,
                    Medir = (ahora, tope) => MedirCobrosReservados(SQL_IMPAGADO_CON_RESERVA, ahora, tope),
                    QueHacer = "El banco devolvió el recibo y el cobro reservado no se ha liquidado con él (el job «cobros-reservados» de las 8:40 " +
                        "y el de tras el fichero de impagados lo hacen solos). Mire en ELMAH «[Cobros reservados]» por qué falló y pruebe " +
                        "POST api/Cobros/Reservados/Liquidar?ensayo=true."
                }
            };
        }

        /// <summary>
        /// Las de los cobros reservados: sin dbo.CobrosReservados (Scripts/CobrosReservados.sql sin lanzar) no hay nada que medir y dan 0
        /// filas, no «no se pudo medir». Misma forma que las de SQL (Total, Referencia, Detalle; @Desde, @Ahora, @Tope).
        /// </summary>
        internal static List<FilaInvariante> MedirCobrosReservados(string sql, DateTime ahora, int tope)
        {
            using (var db = new NVEntities())
            {
                db.Database.CommandTimeout = EjecutorInvariantesSql.TIEMPO_ESPERA;
                bool hayTabla = db.Database.SqlQuery<bool>(Cobros.EfectosLiquidados.RepositorioEfectosLiquidadosSql.SQL_EXISTE_TABLA).FirstOrDefault();
                if (!hayTabla)
                {
                    return new List<FilaInvariante>();
                }
                return db.Database.SqlQuery<FilaInvariante>(sql,
                    new System.Data.SqlClient.SqlParameter("@Tope", tope),
                    new System.Data.SqlClient.SqlParameter("@Desde", DESDE_COBROS_RESERVADOS),
                    new System.Data.SqlClient.SqlParameter("@Ahora", ahora)).ToList();
            }
        }

        /// <summary>NestoAPI#913: foto de hoy (los inmovilizados no se borran), no de lo creado desde esa fecha.</summary>
        internal static readonly DateTime DESDE_INMOVILIZADO_SERIE = new DateTime(2026, 12, 1);

        /// <summary>
        /// La serie, por la columna o por el «n/s …» del final de la descripción; el producto, por la columna o por el «ref.…» de delante.
        /// Más simple que ReglaSerieInmovilizado a propósito (sin TRY_CONVERT ni STRING_SPLIT): lo que escribe el alta. SIN MEDIR.
        /// </summary>
        internal const string SQL_INMOVILIZADO_SERIE_REPETIDA = @"
SELECT TOP (@Tope) COUNT(*) OVER () AS Total,
       RTRIM(a.Empresa) + '|' + RTRIM(a.[Número]) + '|' + RTRIM(b.[Número]) AS Referencia,
       'Inmovilizados ' + RTRIM(a.[Número]) + ' y ' + RTRIM(b.[Número]) + ' (empresa ' + RTRIM(a.Empresa) + '): producto ' + ca.Producto + ', serie '
           + CASE WHEN ca.Serie IN (cb.Serie, tb.Serie) THEN ca.Serie ELSE ta.Serie END AS Detalle
FROM dbo.Inmovilizados a WITH (NOLOCK)
CROSS APPLY (SELECT CHARINDEX('n/s', a.[Descripción]) AS EnSerie, CHARINDEX('ref.', a.[Descripción]) AS EnRef) pa
CROSS APPLY (SELECT CASE WHEN pa.EnSerie > 0 THEN NULLIF(UPPER(LTRIM(RTRIM(SUBSTRING(a.[Descripción], pa.EnSerie + 3, 50)))), '') END AS Serie,
                    CASE WHEN pa.EnRef > 0 AND pa.EnSerie > pa.EnRef + 4 THEN NULLIF(UPPER(LTRIM(RTRIM(SUBSTRING(a.[Descripción], pa.EnRef + 4, pa.EnSerie - pa.EnRef - 4)))), '') END AS Ref) ta
CROSS APPLY (SELECT ISNULL(NULLIF(UPPER(LTRIM(RTRIM(a.Producto))), ''), ta.Ref) AS Producto, NULLIF(UPPER(LTRIM(RTRIM(a.NumeroSerie))), '') AS Serie) ca
JOIN dbo.Inmovilizados b WITH (NOLOCK) ON b.Empresa = a.Empresa AND b.[Número] > a.[Número]
CROSS APPLY (SELECT CHARINDEX('n/s', b.[Descripción]) AS EnSerie, CHARINDEX('ref.', b.[Descripción]) AS EnRef) pb
CROSS APPLY (SELECT CASE WHEN pb.EnSerie > 0 THEN NULLIF(UPPER(LTRIM(RTRIM(SUBSTRING(b.[Descripción], pb.EnSerie + 3, 50)))), '') END AS Serie,
                    CASE WHEN pb.EnRef > 0 AND pb.EnSerie > pb.EnRef + 4 THEN NULLIF(UPPER(LTRIM(RTRIM(SUBSTRING(b.[Descripción], pb.EnRef + 4, pb.EnSerie - pb.EnRef - 4)))), '') END AS Ref) tb
CROSS APPLY (SELECT ISNULL(NULLIF(UPPER(LTRIM(RTRIM(b.Producto))), ''), tb.Ref) AS Producto, NULLIF(UPPER(LTRIM(RTRIM(b.NumeroSerie))), '') AS Serie) cb
WHERE a.Estado >= 0 AND b.Estado >= 0 AND @Ahora >= @Desde
  AND ca.Producto = cb.Producto
  AND (ca.Serie IN (cb.Serie, tb.Serie) OR ta.Serie IN (cb.Serie, tb.Serie))
ORDER BY a.Empresa, a.[Número], b.[Número]";

        /// <summary>Reutiliza la consulta del vigilante que ya existe (no la duplica).</summary>
        internal static List<FilaInvariante> MedirPrepagosHuerfanos(DateTime ahora, int tope)
        {
            using (var db = new NVEntities())
            {
                db.Database.CommandTimeout = EjecutorInvariantesSql.TIEMPO_ESPERA;
                List<Pagos.PrepagoHuerfanoDTO> huerfanos = new Pagos.ConsultaPrepagosHuerfanos(new Pagos.LectorPrepagosHuerfanosSql(db)).Huerfanos(ahora);
                return huerfanos.Take(tope).Select(h => new FilaInvariante
                {
                    Total = huerfanos.Count,
                    Referencia = $"{h.Empresa}|{h.Id}",
                    Detalle = $"{Pagos.ReglaPrepagosHuerfanos.NombreCaso(h.Caso)}: prepago {h.Id}, pedido {h.Pedido} ({h.Empresa}), cliente {h.Cliente}, {h.Importe:N2} €"
                }).ToList();
            }
        }
    }
}
