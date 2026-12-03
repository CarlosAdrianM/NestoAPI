/*
    Vigilancia (Carlos 03/12/26): ¿se están dando desde Nesto viejo descuentos de producto que ya no tocan?
    SOLO LECTURA. Pedidos de la empresa 1 creados SIN pasar por la API (sin fila en dbo.PedidosVentaCreadores, que existe desde el
    02/12/26 17:09) y sus líneas de producto con DescuentoProducto > 0 que NO explica ninguna fila VIGENTE de DescuentosProducto
    (del producto, de su familia o de su grupo; general o del cliente). «Caducada» dice qué campaña vencida coincide con ese descuento.
*/
SET NOCOUNT ON;
DECLARE @desde int = (SELECT MIN(Numero) FROM PedidosVentaCreadores WITH (NOLOCK) WHERE Empresa = '1');
SELECT l.Número Pedido, CONVERT(varchar(16), l.[Fecha Modificación], 120) Hora, REPLACE(RTRIM(l.Usuario), 'NUEVAVISION\', '') Usuario,
       RTRIM(l.[Nº Cliente]) Cliente, RTRIM(l.Producto) Producto, l.Cantidad, l.DescuentoProducto DtoProducto, l.Descuento DtoLinea,
       RTRIM(l.[Forma Venta]) FV, RTRIM(l.Almacén) Alm,
       ISNULL((SELECT TOP 1 RTRIM(ISNULL(x.Campana, '(sin campaña)')) + ' hasta ' + CONVERT(varchar(10), x.FechaHasta, 120)
               FROM DescuentosProducto x WITH (NOLOCK)
               WHERE x.Empresa = '1' AND x.[Nº Producto] = l.Producto AND x.Descuento = l.DescuentoProducto AND x.FechaHasta < CAST(GETDATE() AS date)
               ORDER BY x.FechaHasta DESC), '') Caducada
FROM LinPedidoVta l WITH (NOLOCK)
JOIN Productos pr WITH (NOLOCK) ON pr.Empresa = l.Empresa AND pr.Número = l.Producto
WHERE l.Empresa = '1' AND l.Número > @desde AND l.TipoLinea = 1 AND l.Cantidad > 0 AND l.DescuentoProducto > 0 AND l.Estado >= -1
  AND NOT EXISTS (SELECT 1 FROM PedidosVentaCreadores p WITH (NOLOCK) WHERE p.Empresa = '1' AND p.Numero = l.Número)
  AND NOT EXISTS (SELECT 1 FROM DescuentosProducto x WITH (NOLOCK)
                  WHERE x.Empresa = '1' AND x.[NºProveedor] IS NULL AND x.Descuento = l.DescuentoProducto
                    AND (x.FechaDesde IS NULL OR x.FechaDesde <= CAST(l.[Fecha Modificación] AS date))
                    AND (x.FechaHasta IS NULL OR x.FechaHasta >= CAST(l.[Fecha Modificación] AS date))
                    AND (x.[Nº Cliente] IS NULL OR x.[Nº Cliente] = l.[Nº Cliente])
                    AND (x.[Nº Producto] = l.Producto
                         OR (x.[Nº Producto] IS NULL AND (x.Familia IS NULL OR RTRIM(x.Familia) = RTRIM(pr.Familia))
                             AND (x.GrupoProducto IS NULL OR RTRIM(x.GrupoProducto) = RTRIM(pr.Grupo)))))
ORDER BY l.Número, l.[Nº Orden];
SELECT COUNT(DISTINCT c.Número) PedidosSinApi, MIN(CONVERT(varchar(16), c.[Fecha Modificación], 120)) Desde
FROM CabPedidoVta c WITH (NOLOCK)
WHERE c.Empresa = '1' AND c.Número > @desde AND NOT EXISTS (SELECT 1 FROM PedidosVentaCreadores p WITH (NOLOCK) WHERE p.Empresa = '1' AND p.Numero = c.Número);
