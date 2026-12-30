/*
    Picking por tandas con la lista del día y «solo online» (Carlos 30/12/26). Doc: docs/claude/pedidos-venta.md, «Picking por tandas…».

    Qué hace: crea dbo.PickingListaDia (los pedidos del picking de las 11, congelados, con su tanda) y las filas «(defecto)» de sus parámetros.
    SIN LANZAR: lo lanza Carlos como sa, después de publicar la API y ANTES del martes 05/01/2027.

    El interruptor es Picking.Tandas.Desde (yyyy-MM-dd): hasta el 05/01/2027 todo funciona EXACTAMENTE como siempre (el lunes 4 también).
    Vaciarlo vuelve atrás en un minuto:
        UPDATE ParametrosUsuario SET Valor = '' WHERE Empresa = '1' AND Usuario = '(defecto)' AND Clave = 'Picking.Tandas.Desde';
    SIN EL SCRIPT no hay fila ni tabla: el picking sigue como siempre y no se cae nada.
    Con la fila pero sin la tabla: también como siempre (queda en ELMAH), aunque los avisos de pedido etiquetado sí se encienden.

    Idempotente: se puede lanzar dos veces; no toca ni la tabla ni un parámetro que ya exista.
    Sin índices filtrados ni columnas calculadas (#542, #294): que un pedido no esté dos veces pendiente lo garantiza la API (UPDLOCK, HOLDLOCK).
*/
SET NOCOUNT ON;
USE NV;
GO

IF OBJECT_ID('dbo.PickingListaDia', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.PickingListaDia (
        Id int IDENTITY(1,1) NOT NULL,
        Empresa char(3) NOT NULL,
        Dia date NOT NULL,
        Pedido int NOT NULL,
        Orden int NOT NULL,                    -- el orden en que el picking adjudica el stock (la línea más antigua, primero)
        Unidades int NOT NULL,                 -- unidades de producto que salen
        Grupo int NULL,                        -- los que tienen que ir en el mismo picking («Junto con lo pendiente del cliente»)
        Estado varchar(10) NOT NULL,           -- Pendiente, EnTanda (se está sacando), Sacado, SinSalir (con su Motivo) y Congelada (Pedido 0: la marca de que la lista del día ya está hecha)
        Tanda int NULL,
        Picking int NULL,
        Urgente bit NOT NULL CONSTRAINT DF_PickingListaDia_Urgente DEFAULT (0),   -- «Sale hoy (urgente)»
        Usuario varchar(50) NOT NULL,          -- quien congeló la lista o marcó el urgente
        FechaAlta datetime NOT NULL CONSTRAINT DF_PickingListaDia_FechaAlta DEFAULT (GETDATE()),
        FechaTanda datetime NULL,
        Motivo nvarchar(500) NULL,
        CONSTRAINT PK_PickingListaDia PRIMARY KEY CLUSTERED (Id),
        CONSTRAINT CK_PickingListaDia_Estado CHECK (Estado IN ('Pendiente', 'EnTanda', 'Sacado', 'SinSalir', 'Congelada'))
    );
    CREATE NONCLUSTERED INDEX IX_PickingListaDia_Dia ON dbo.PickingListaDia (Dia, Empresa, Pedido);
    PRINT 'PickingListaDia: creada.';
END
ELSE
    PRINT 'PickingListaDia: ya existía (no se toca).';
GO

GRANT SELECT, INSERT, UPDATE, DELETE ON dbo.PickingListaDia TO [NUEVAVISION\RDS2016$];
GO

INSERT INTO ParametrosUsuario (Empresa, Clave, Usuario, Valor, Usuario2, [Fecha Modificación])
SELECT '1', n.Clave, '(defecto)', n.Valor, 'PickingTandas', GETDATE()
FROM (SELECT 'Picking.Tandas.Desde' AS Clave, '2027-01-05' AS Valor
      UNION ALL SELECT 'Picking.Tandas.TopeUnidades', '350'
      UNION ALL SELECT 'Picking.Online.FormasVenta', 'WEB,STK') n      -- tienda online y Amazon
WHERE NOT EXISTS (SELECT 1 FROM ParametrosUsuario p WHERE p.Empresa = '1' AND p.Usuario = '(defecto)' AND p.Clave = n.Clave);
GO

-- Comprobación (solo lectura)
SELECT RTRIM(Clave) AS Clave, RTRIM(ISNULL(Valor, '')) AS Valor, [Fecha Modificación]
FROM ParametrosUsuario
WHERE Empresa = '1' AND Usuario = '(defecto)' AND Clave IN ('Picking.Tandas.Desde', 'Picking.Tandas.TopeUnidades', 'Picking.Online.FormasVenta');
GO
