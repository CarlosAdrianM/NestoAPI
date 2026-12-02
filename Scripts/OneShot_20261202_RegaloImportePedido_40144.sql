/*
    02/12/26, sugerencia 1567 de Carlos: «Las ofertas de productos nulos no deberían mostrarse». En la plantilla de venta salía
    «El pedido supera los 120,00 €: le corresponde 1 unidad del producto 40144 de regalo.» con el 40144 NULO (Productos.Estado = -1).
    Viene de la fila Id 1 de dbo.RegaloImportePedido (producto 40144, sin FechaInicio ni FechaFin, de 2021), que sigue vigente.

    La API ya no sugiere regalos de productos nulos (GestorSugerenciasOfertas.EsProductoNulo, 02/12/26). Esto además CIERRA esa fila
    poniéndole FechaFin = ayer (01/12/26), en vez de borrarla: queda el rastro de que existió. Con FechaFin pasada deja de ser vigente
    para todo (sugerencias y ValidadorRegaloPorImportePedido: un 40144 a 0 € puesto a mano ya no lo autoriza esta fila).

    Idempotente: solo toca la fila si sigue siendo Id 1, producto 40144 y SIN FechaFin. Lanzar en NV (lo lanza Carlos).
    VUELTA ATRÁS: UPDATE dbo.RegaloImportePedido SET FechaFin = NULL, FechaModificacion = GETDATE() WHERE Id = 1 AND RTRIM(Producto) = '40144';
*/
SET NOCOUNT ON;
USE NV;
GO

-- ANTES: la fila y el estado del producto (tiene que salir Estado = -1)
SELECT 'ANTES' AS Momento, r.Id, RTRIM(r.Empresa) AS Empresa, RTRIM(r.Producto) AS Producto, r.ImportePedido, r.Cantidad,
       r.FechaInicio, r.FechaFin, RTRIM(r.Usuario) AS Usuario, r.FechaModificacion, p.Estado AS EstadoProducto, RTRIM(p.Nombre) AS Nombre
FROM dbo.RegaloImportePedido r
LEFT JOIN dbo.Productos p ON p.Empresa = r.Empresa AND p.[Número] = r.Producto
WHERE r.Id = 1;

UPDATE dbo.RegaloImportePedido
SET FechaFin = '20261201',
    Usuario = 'Sugerencia1567',
    FechaModificacion = GETDATE()
WHERE Id = 1
  AND RTRIM(Producto) = '40144'
  AND FechaFin IS NULL;

PRINT CASE WHEN @@ROWCOUNT = 1 THEN 'Fila Id 1 (40144) cerrada con FechaFin 01/12/2026.'
           ELSE 'No se ha tocado nada: la fila Id 1 ya tenía FechaFin, o no es la del 40144.' END;

-- DESPUÉS: FechaFin = 2026-12-01
SELECT 'DESPUES' AS Momento, Id, RTRIM(Producto) AS Producto, ImportePedido, Cantidad, FechaInicio, FechaFin, RTRIM(Usuario) AS Usuario, FechaModificacion
FROM dbo.RegaloImportePedido
WHERE Id = 1;

-- Por si hay más regalos por importe vigentes de productos nulos (solo lectura, para decidir):
SELECT r.Id, RTRIM(r.Producto) AS Producto, r.ImportePedido, r.Cantidad, r.FechaInicio, r.FechaFin, p.Estado
FROM dbo.RegaloImportePedido r
INNER JOIN dbo.Productos p ON p.Empresa = r.Empresa AND p.[Número] = r.Producto
WHERE p.Estado < 0 AND (r.FechaFin IS NULL OR r.FechaFin > GETDATE());
GO
