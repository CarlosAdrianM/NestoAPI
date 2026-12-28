/*
    Sugerencia 1775 (Carlos 23/12/26; caso 933632): autorizar cambios en un pedido que ha cambiado desde que se pidió, si lo que han cambiado
    otros no choca con lo solicitado. Ver docs/claude/pedidos-venta.md, «Autorizar cambios en un pedido que ha cambiado desde que se pidió:
    fusión».

    Una columna nueva en dbo.PedidosAutorizacionesSolicitadas (la tabla de Scripts/PedidosAutorizacionesSolicitadas.sql; las columnas de los
    cambios en un pedido que ya existe son las de Scripts/PedidosAutorizacionesSolicitadas_Modificar.sql, que tiene que ir antes):
      - PedidoAntes nvarchar(max) NULL: el pedido guardado (JSON) tal como estaba al pedir los cambios. NULL = un pedido nuevo o una
        solicitud de antes de esta columna.

    Sin este script: todo como hasta ahora (no se guarda y, si el pedido ha cambiado, al autorizar sale el 409 de siempre). Las solicitudes
    pedidas antes de lanzarlo tampoco se funden. La API lo mira cada 5 minutos: no hace falta reiniciarla.

    Lanzar en SSMS contra NV como sa (antes o después de publicar la API). Idempotente: la marca de «ya aplicado» es el nombre de la
    columna nueva en sys.columns (no existía antes). Sin permisos nuevos: la API ya tiene los de la tabla entera, que valen para la columna.
*/

SET NOCOUNT ON;
USE NV;
GO

IF OBJECT_ID(N'dbo.PedidosAutorizacionesSolicitadas', N'U') IS NULL
BEGIN
    RAISERROR('Falta dbo.PedidosAutorizacionesSolicitadas: lance antes Scripts/PedidosAutorizacionesSolicitadas.sql.', 16, 1);
    SET NOEXEC ON;
END
GO

IF NOT EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID(N'dbo.PedidosAutorizacionesSolicitadas') AND name = N'PedidoExistente')
BEGIN
    RAISERROR('Falta la columna PedidoExistente: lance antes Scripts/PedidosAutorizacionesSolicitadas_Modificar.sql.', 16, 1);
    SET NOEXEC ON;
END
GO

IF NOT EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID(N'dbo.PedidosAutorizacionesSolicitadas') AND name = N'PedidoAntes')
BEGIN
    ALTER TABLE dbo.PedidosAutorizacionesSolicitadas ADD PedidoAntes nvarchar(max) NULL;
    PRINT 'PedidosAutorizacionesSolicitadas.PedidoAntes: creada.';
END
ELSE
    PRINT 'PedidosAutorizacionesSolicitadas.PedidoAntes: ya existía.';
GO

SET NOEXEC OFF;
GO

-- Comprobación: tiene que salir PedidoAntes, nvarchar, -1 (max), admite NULL
SELECT c.name AS Columna, t.name AS Tipo, c.max_length AS Largo, c.is_nullable AS AdmiteNull
FROM sys.columns c INNER JOIN sys.types t ON t.user_type_id = c.user_type_id
WHERE c.object_id = OBJECT_ID(N'dbo.PedidosAutorizacionesSolicitadas') AND c.name = N'PedidoAntes';
