-- Incidencia 1629 (10/12/26): notas de entrega que se quedaron A MEDIAS.
-- SOLO LECTURA (SELECT con NOLOCK): no cambia nada. Sin lanzar.
--
-- Qué es «a medias»: líneas de la nota ya en nota de entrega (LinPedidoVta.Estado = -2) cuya baja de stock de lo ya facturado sigue
-- en PreExtrProducto (Diario '_EntregFac', LinPedido = la línea) y NO tiene apunte en ExtractoProducto. Pasaba cuando prdExtrProducto
-- fallaba (p. ej. la tienda sin stock) DESPUÉS de guardar las líneas: el stock no ha bajado.
--
-- Cómo se termina cada nota (cuando haya stock), por la API publicada, primero en ensayo:
--   POST api/PedidosVenta/{empresa}/{nota}/TerminarEntrega              (ensayo: dice qué daría de baja y el stock que hay)
--   POST api/PedidosVenta/{empresa}/{nota}/TerminarEntrega?ensayo=false (lo hace; idempotente)
--
-- Ojo: mientras siga publicada la API de antes del arreglo, cualquier otra nota con algo ya facturado que se procese llama a
-- prdExtrProducto con el diario _EntregFac ENTERO y se lleva también estas bajas (si hay stock), o falla por ellas (si no lo hay).

DECLARE @Empresa char(3) = '1';

-- 1) Las líneas a medias, con su diagnóstico
SELECT  l.Empresa,
        l.[Número]                           AS Nota,
        l.[Nº Orden]                         AS LinPedido,
        l.Estado                             AS EstadoLinea,
        l.[Fecha Entrega]                    AS FechaEntrega,
        RTRIM(p.[Número])                    AS Producto,
        RTRIM(l.Texto)                       AS Descripcion,
        RTRIM(p.[Almacén])                   AS Almacen,
        p.Cantidad                           AS CantidadPre,
        p.Estado                             AS EstadoPre,
        p.[NºTraspaso]                       AS Traspaso,
        p.Fecha                              AS FechaPre,
        RTRIM(p.Usuario)                     AS UsuarioPre,
        CASE WHEN e.Hay = 1 THEN 1 ELSE 0 END AS YaEnExtracto,
        (SELECT ISNULL(SUM(s.Cantidad), 0) FROM ExtractoProducto s WITH (NOLOCK)
          WHERE s.Empresa = p.Empresa AND s.[Número] = p.[Número] AND s.[Almacén] = p.[Almacén]) AS StockHoyEmpresa,
        CASE
            WHEN l.Estado <> -2 THEN 'Revisar: la línea no está en nota de entrega'
            WHEN e.Hay = 1     THEN 'Revisar: ya tiene apunte en el extracto (otra baja la duplicaría)'
            WHEN p.Estado < 0  THEN 'Revisar: la baja está apartada (estado negativo)'
            ELSE 'A MEDIAS: terminar con POST …/TerminarEntrega'
        END                                  AS Diagnostico
FROM    PreExtrProducto p WITH (NOLOCK)
        INNER JOIN LinPedidoVta l WITH (NOLOCK) ON l.Empresa = p.Empresa AND l.[Nº Orden] = p.LinPedido
        OUTER APPLY (SELECT TOP 1 1 AS Hay FROM ExtractoProducto x WITH (NOLOCK)
                     WHERE x.Empresa = p.Empresa AND x.[Número] = p.[Número] AND x.[Almacén] = p.[Almacén]
                       AND x.Diario = p.Diario AND x.LinPedido = p.LinPedido) e
WHERE   p.Empresa = @Empresa
  AND   p.Diario = '_EntregFac'
ORDER BY l.[Número], l.[Nº Orden];

-- 2) Una fila por nota: lo que hay que terminar
SELECT  l.[Número]                AS Nota,
        COUNT(*)                  AS LineasPendientes,
        MIN(p.Fecha)              AS Desde,
        COUNT(DISTINCT p.[NºTraspaso]) AS Traspasos,
        SUM(CASE WHEN l.Estado = -2 THEN 0 ELSE 1 END) AS LineasNoEntregadas
FROM    PreExtrProducto p WITH (NOLOCK)
        INNER JOIN LinPedidoVta l WITH (NOLOCK) ON l.Empresa = p.Empresa AND l.[Nº Orden] = p.LinPedido
WHERE   p.Empresa = @Empresa
  AND   p.Diario = '_EntregFac'
GROUP BY l.[Número]
ORDER BY MIN(p.Fecha);

-- 3) Lo que quede en el diario _EntregFac sin línea de pedido (no debería haber nada: si lo hay, se mira a mano)
SELECT  p.[Nº Orden], RTRIM(p.[Número]) AS Producto, RTRIM(p.[Almacén]) AS Almacen, p.Cantidad, p.Estado, p.[NºTraspaso], p.[NºPedido],
        p.LinPedido, p.Fecha, RTRIM(p.Usuario) AS Usuario
FROM    PreExtrProducto p WITH (NOLOCK)
WHERE   p.Empresa = @Empresa
  AND   p.Diario = '_EntregFac'
  AND   NOT EXISTS (SELECT 1 FROM LinPedidoVta l WITH (NOLOCK) WHERE l.Empresa = p.Empresa AND l.[Nº Orden] = p.LinPedido)
ORDER BY p.Fecha;
