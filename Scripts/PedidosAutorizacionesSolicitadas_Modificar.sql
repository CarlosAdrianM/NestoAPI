/*
    Carlos 17/12/26: «Pedir autorización» también al MODIFICAR un pedido que ya existe (detalle del pedido, «Modificar con plantilla» y
    ampliar desde la plantilla). Ver docs/claude/pedidos-venta.md, «Pedir autorización de cambios en un pedido que ya existe».

    Dos columnas nuevas en dbo.PedidosAutorizacionesSolicitadas (la tabla de Scripts/PedidosAutorizacionesSolicitadas.sql, que ya tiene
    que existir):
      - PedidoExistente int NULL: el pedido que se quiere cambiar. NULL = un pedido nuevo (todo lo de antes).
      - VersionPedido varchar(32) NULL: la Version del pedido (NestoAPI#873) con la que se pidió. Al autorizar, si ya no es la misma
        (o el pedido está en preparación, servido o borrado), 409 y no se toca nada.

    Sin este script: lo de crear pedidos sigue igual (la API lee las dos columnas como NULL) y pedir cambios en un pedido que ya existe
    da 503 con un mensaje claro. La API lo mira cada 5 minutos: no hace falta reiniciarla.

    Lanzar en SSMS contra NV como sa (antes o después de publicar la API). Idempotente: la marca de «ya aplicado» es el nombre de cada
    columna nueva en sys.columns (no existía antes). Sin índices filtrados ni columnas calculadas (#542, #294).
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
    ALTER TABLE dbo.PedidosAutorizacionesSolicitadas ADD PedidoExistente int NULL;
    PRINT 'PedidosAutorizacionesSolicitadas.PedidoExistente: creada.';
END
ELSE
    PRINT 'PedidosAutorizacionesSolicitadas.PedidoExistente: ya existía.';
GO

IF NOT EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID(N'dbo.PedidosAutorizacionesSolicitadas') AND name = N'VersionPedido')
BEGIN
    ALTER TABLE dbo.PedidosAutorizacionesSolicitadas ADD VersionPedido varchar(32) NULL;
    PRINT 'PedidosAutorizacionesSolicitadas.VersionPedido: creada.';
END
ELSE
    PRINT 'PedidosAutorizacionesSolicitadas.VersionPedido: ya existía.';
GO

-- La API ya lee, inserta y actualiza la tabla (GRANT de la tabla entera, que vale para las columnas nuevas). Se repite por si acaso:
-- no cambia nada si ya lo tenía.
GRANT SELECT, INSERT, UPDATE ON dbo.PedidosAutorizacionesSolicitadas TO [NUEVAVISION\RDS2016$];
GO

SET NOEXEC OFF;
GO

-- Comprobación: tienen que salir las dos (PedidoExistente int, VersionPedido varchar 32)
SELECT c.name AS Columna, t.name AS Tipo, c.max_length AS Largo, c.is_nullable AS AdmiteNull
FROM sys.columns c INNER JOIN sys.types t ON t.user_type_id = c.user_type_id
WHERE c.object_id = OBJECT_ID(N'dbo.PedidosAutorizacionesSolicitadas') AND c.name IN (N'PedidoExistente', N'VersionPedido');
