/*
    Incidencia 1537 (pedido 931694, Carlos 01/12/26): «el cupón no debe afectar a los portes: si sin el cupón el pedido llega al
    mínimo, no debería haber portes. Quizá haya que marcar en el propio tipo del cupón si afecta a portes o no».

    Columna nueva (fuera del EDMX; la API la lee por SQL con el mismo truco de APPLY que Cupones.PedidoMinimo, así que funciona
    igual ANTES de lanzar este script):
      - Cupones.ReduceBasePortes bit NOT NULL DEFAULT 0: 1 = la línea del cupón SÍ resta de la base con la que se mira el mínimo de
        portes (guardado, detalle del pedido y picking). 0 (todos los de hoy y los que se emitan sin decir nada) = no resta: el pedido
        paga portes, o no, como si no llevara el cupón. Es lo que ya hacía el guardado; el detalle y el picking lo hacen desde la
        versión de la API del 01/12/26 con o sin este script.

    Cómo se usa: lo decide quien emite cada tipo de cupón. Hoy ningún emisor la pone a 1 (evento y manual: no reducen). Si un tipo
    de cupón tiene que reducir la base, se emite con 1 o se marca a mano:
        UPDATE dbo.Cupones SET ReduceBasePortes = 1, FechaModificacion = GETDATE() WHERE Codigo = 'MN-2612-XXXX';

    Sin GRANT nuevo: la tabla ya los tiene (Issue613_Cupones.sql).
    Ejecutar en SSMS contra NV como sa (ALTER). Idempotente: se puede lanzar dos veces.
    PRECAUCIÓN (#542, #294): nada de índices filtrados ni de columnas calculadas indexadas.
*/

SET NOCOUNT ON;
USE NV;
GO

IF OBJECT_ID('dbo.Cupones') IS NULL
BEGIN
    RAISERROR('No existe dbo.Cupones: lance antes Issue613_Cupones.sql.', 16, 1);
    RETURN;
END
GO

IF OBJECT_ID('dbo.Cupones') IS NOT NULL AND COL_LENGTH('dbo.Cupones', 'ReduceBasePortes') IS NULL
    ALTER TABLE dbo.Cupones ADD ReduceBasePortes bit NOT NULL
        CONSTRAINT DF_Cupones_ReduceBasePortes DEFAULT (0);
GO

-- Comprobación: todos a 0 (nada cambia)
IF COL_LENGTH('dbo.Cupones', 'ReduceBasePortes') IS NOT NULL
    EXEC sp_executesql N'SELECT ReduceBasePortes, COUNT(*) AS Cupones FROM dbo.Cupones GROUP BY ReduceBasePortes;';
GO
