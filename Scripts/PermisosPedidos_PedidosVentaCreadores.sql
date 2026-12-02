/*
    Permisos de los pedidos (Carlos 02/12/26), corte 1: dbo.PedidosVentaCreadores, QUIÉN CREÓ cada pedido de venta.

    Para qué: desde el 02/12/26 pueden modificar o borrar un pedido su vendedor (o su jefe de equipo), QUIEN LO CREÓ, las tiendas y
    Almacén, Facturación, Administración, Dirección e Informática; y en la lista de pedidos de cada uno salen también los que creó él
    aunque el vendedor sea otro (la centralita coge un pedido de un cliente de David: lo ve y lo amplía quien lo cogió). CabPedidoVta.Usuario
    no sirve (se pisa en cada PUT y viene del cuerpo), por eso la tabla.

    La escribe la API (NVEntities.SaveChanges → RegistroCreadorPedido) al grabar CADA cabecera nueva, con el usuario del TOKEN sin dominio
    (autorizaciones: el que la pidió), por la misma conexión y justo después de la cabecera. Una fila por pedido; nunca se modifica.
    Los pedidos anteriores o creados fuera de la API (Nesto viejo) no tienen fila: la API toma el Usuario de su primera línea.

    Fuera del EDMX. Sin el script la API funciona igual que antes (no apunta nada; la lista sale como siempre).

    Ejecutar en SSMS contra NV como sa (CREATE y GRANT). Idempotente: se puede lanzar dos veces. Se puede lanzar ANTES o DESPUÉS del
    deploy de la API.
    PRECAUCIÓN (#542, #294): nada de índices filtrados ni de columnas calculadas indexadas.
    GRANT: SELECT e INSERT. Sin UPDATE ni DELETE (el rastro no se toca).
*/

SET NOCOUNT ON;
USE NV;
GO

IF OBJECT_ID('dbo.PedidosVentaCreadores', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.PedidosVentaCreadores (
        Numero int NOT NULL,                            -- CabPedidoVta.Número (la numeración es global)
        Empresa char(3) NOT NULL,                       -- CabPedidoVta.Empresa
        Usuario nvarchar(128) NOT NULL,                 -- sin dominio («mjose», no «NUEVAVISION\mjose»)
        Fecha datetime NOT NULL CONSTRAINT DF_PedidosVentaCreadores_Fecha DEFAULT (GETDATE()),
        Origen nvarchar(100) NULL,                      -- «Token /api/PedidosVenta», «Solicitante …», «Cabecera (sin token)»
        CONSTRAINT PK_PedidosVentaCreadores PRIMARY KEY CLUSTERED (Numero, Empresa)
    );
    PRINT 'PedidosVentaCreadores: creada.';
END
ELSE
    PRINT 'PedidosVentaCreadores: ya existía.';
GO

-- La lista de pedidos y la búsqueda piden «los que creó este usuario»: por usuario y, dentro, del más nuevo al más viejo.
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_PedidosVentaCreadores_Usuario' AND object_id = OBJECT_ID('dbo.PedidosVentaCreadores'))
    CREATE INDEX IX_PedidosVentaCreadores_Usuario ON dbo.PedidosVentaCreadores (Usuario, Numero) INCLUDE (Empresa);
GO

GRANT SELECT, INSERT ON dbo.PedidosVentaCreadores TO [NUEVAVISION\RDS2016$];
GO

-- Comprobación: los últimos apuntados y por quién
SELECT TOP 20 Numero, Empresa, Usuario, Fecha, Origen FROM dbo.PedidosVentaCreadores ORDER BY Numero DESC;
SELECT Usuario, COUNT(*) AS Pedidos, MIN(Fecha) AS Desde FROM dbo.PedidosVentaCreadores GROUP BY Usuario ORDER BY Pedidos DESC;
GO
