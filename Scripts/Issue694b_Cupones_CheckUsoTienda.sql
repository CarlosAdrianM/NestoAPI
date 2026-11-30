/*
    NestoAPI#694 (arreglo, 30/11/26): el CHECK CK_Cupones_Uso de Issue613_Cupones.sql exige UsadoEnPedido en todo cupón 'Usado',
    pero desde #694 un cupón gastado en la tienda PrestaShop queda Estado = 'Usado' con UsadoEnPedido = NULL y PedidoCanalUso = la
    referencia de la tienda, hasta que CanalesExternos importa el pedido. Issue694_CuponesTiendaPrestashop.sql añadió las columnas
    y no relajó el CHECK: el primer cupón gastado de verdad en la tienda (EV-2611-Z2MF, cliente 40434, domingo 29/11/26) dio
    «Instrucción UPDATE en conflicto con la restricción CHECK 'CK_Cupones_Uso'» 48 veces (cada 15 minutos, de 10:13 a 21:45) y
    el cupón sigue 'Activo' en Nesto.

    Ejecutar en SSMS contra NV como sa (ALTER TABLE: el login nuevavision no puede). Idempotente. DESPUÉS de
    Issue694_CuponesTiendaPrestashop.sql (necesita la columna PedidoCanalUso). No hace falta publicar la API ni reciclar el pool.
*/

SET NOCOUNT ON;
USE NV;
GO

IF COL_LENGTH('dbo.Cupones', 'PedidoCanalUso') IS NULL
BEGIN
    RAISERROR('Falta lanzar antes Issue694_CuponesTiendaPrestashop.sql (columna PedidoCanalUso).', 16, 1);
    RETURN;
END

IF EXISTS (SELECT 1 FROM sys.check_constraints
           WHERE name = 'CK_Cupones_Uso' AND parent_object_id = OBJECT_ID('dbo.Cupones') AND definition LIKE '%PedidoCanalUso%')
    PRINT 'CK_Cupones_Uso ya admite el uso en la tienda: no se hace nada.';
ELSE
BEGIN
    IF EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_Cupones_Uso' AND parent_object_id = OBJECT_ID('dbo.Cupones'))
        ALTER TABLE dbo.Cupones DROP CONSTRAINT CK_Cupones_Uso;
    ALTER TABLE dbo.Cupones WITH CHECK ADD CONSTRAINT CK_Cupones_Uso
        CHECK (Estado <> 'Usado' OR UsadoEnPedido IS NOT NULL OR PedidoCanalUso IS NOT NULL);
    PRINT 'CK_Cupones_Uso rehecho: Usado exige pedido de Nesto o referencia de la tienda.';
END
GO

-- Comprobación
SELECT name, definition FROM sys.check_constraints WHERE name = 'CK_Cupones_Uso' AND parent_object_id = OBJECT_ID('dbo.Cupones');
GO
