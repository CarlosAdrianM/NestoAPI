-- OneShot 18/12/26 (Novedades 1673, Laura): el pedido 932853 lo canceló la clienta y su prepago automático «Tienda Online Aplazame»
-- (Id 118314, 481,37 EUR, sin fecha de cobro, sin factura) nunca se cobró. Al ser automático (Origen CANAL_EXTERNO) ni Nesto ni la API
-- dejan borrarlo, y el pedido sigue retenido bloqueando stock. Este script quita SOLO ese prepago; después Laura borra el pedido en Nesto.
-- Lanzar como sa. Comprueba antes que sigue igual; si algo ha cambiado, no hace nada.
USE NV;
SET NOCOUNT ON; SET XACT_ABORT ON;
BEGIN TRAN;
IF NOT EXISTS (SELECT 1 FROM dbo.Prepagos WHERE Id = 118314 AND Pedido = 932853 AND Importe = 481.37 AND Factura IS NULL AND FechaCobro IS NULL)
BEGIN
    PRINT 'El prepago 118314 ya no está como se esperaba (facturado, cobrado, cambiado o borrado): no se toca nada.';
    ROLLBACK; RETURN;
END
DECLARE @protector bit = CASE WHEN EXISTS (SELECT 1 FROM sys.triggers WHERE name = 'trgPrepagosProteger' AND parent_id = OBJECT_ID('dbo.Prepagos') AND is_disabled = 0) THEN 1 ELSE 0 END;
IF @protector = 1 DISABLE TRIGGER dbo.trgPrepagosProteger ON dbo.Prepagos;
DELETE dbo.Prepagos WHERE Id = 118314 AND Pedido = 932853 AND Factura IS NULL AND FechaCobro IS NULL;
DECLARE @borrados int = @@ROWCOUNT;
IF @protector = 1 ENABLE TRIGGER dbo.trgPrepagosProteger ON dbo.Prepagos;
INSERT dbo.Modificaciones (Tabla, Anterior, Nuevo, Usuario, Fecha)
SELECT 'Prepagos', 'Prepago 118314 del pedido 932853: 481,37 EUR, Tienda Online Aplazame, sin cobrar', 'Borrado a mano: Aplázame no llegó a cobrarse y la clienta canceló (Novedades 1673)', SUSER_SNAME(), GETDATE()
WHERE @borrados = 1;
IF @borrados = 1 BEGIN COMMIT; PRINT 'Prepago 118314 borrado. Ya se puede borrar el pedido 932853 desde Nesto.'; END
ELSE BEGIN ROLLBACK; PRINT 'No se ha borrado nada.'; END
