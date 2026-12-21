-- OneShot 21/12/26 (Novedades 1673, Laura): el pedido 933080 (tienda online OLQKFLPZS, cliente 42236) lo canceló la clienta y sigue
-- retenido porque su prepago automático «Tienda Online Pago con tarjeta Redsys» (Id 118402, 136,37 EUR, fecha de cobro 13/12/26, sin
-- factura, Origen CANAL_EXTERNO) no se puede borrar ni desde Nesto ni desde la API. Queda una línea (41622); las otras tres las borró
-- Alfredo el 14/12 y la última se la bloqueó el disparador de «pedido con cobro».
-- Por qué se puede quitar (comprobado el 21/12/26 con la tienda y con Nesto): el cobro Redsys es BUENO (Ds_Response 0000, autorización
-- 114929, un solo cargo de 136,37) y YA ESTÁ CONTABILIZADO: el mismo pedido de la tienda se importó dos veces el 14/12, a las 10:07 como
-- 933080 con el cliente equivocado (42236, la clienta del pedido anterior) y a las 10:53 como 933097 con el bueno (42237), que se sirvió y
-- se facturó (NV2620050) con su prepago 118409 de 136,37. El 118402 es el segundo prepago del MISMO cargo: sobra.
-- El script comprueba también que el 118409 sigue facturado; si no, no borra nada.
-- Lanzar como sa. Comprueba antes que sigue igual; si algo ha cambiado, no hace nada. Después Laura borra el pedido en Nesto.
USE NV;
SET NOCOUNT ON; SET XACT_ABORT ON;
BEGIN TRAN;
IF NOT EXISTS (SELECT 1 FROM dbo.Prepagos WHERE Id = 118402 AND Pedido = 933080 AND Importe = 136.37 AND Factura IS NULL)
   OR NOT EXISTS (SELECT 1 FROM dbo.Prepagos WHERE Id = 118409 AND Pedido = 933097 AND Importe = 136.37 AND RTRIM(Factura) = 'NV2620050')
BEGIN
    PRINT 'El prepago 118402 ya no está como se esperaba (facturado, cambiado o borrado), o el 118409 del pedido 933097 ya no está facturado: no se toca nada.';
    ROLLBACK; RETURN;
END
DECLARE @protector bit = CASE WHEN EXISTS (SELECT 1 FROM sys.triggers WHERE name = 'trgPrepagosProteger' AND parent_id = OBJECT_ID('dbo.Prepagos') AND is_disabled = 0) THEN 1 ELSE 0 END;
IF @protector = 1 DISABLE TRIGGER dbo.trgPrepagosProteger ON dbo.Prepagos;
DELETE dbo.Prepagos WHERE Id = 118402 AND Pedido = 933080 AND Factura IS NULL;
DECLARE @borrados int = @@ROWCOUNT;
IF @protector = 1 ENABLE TRIGGER dbo.trgPrepagosProteger ON dbo.Prepagos;
INSERT dbo.Modificaciones (Tabla, Anterior, Nuevo, Usuario, Fecha)
SELECT 'Prepagos', 'Prepago 118402 del pedido 933080: 136,37 EUR, Tienda Online Pago con tarjeta Redsys, fecha de cobro 13/12/26', 'Borrado a mano: pedido de la tienda OLQKFLPZS importado dos veces; el cargo está contabilizado en el 933097, prepago 118409 (Novedades 1673)', SUSER_SNAME(), GETDATE()
WHERE @borrados = 1;
IF @borrados = 1 BEGIN COMMIT; PRINT 'Prepago 118402 borrado. Ya se puede borrar el pedido 933080 desde Nesto.'; END
ELSE BEGIN ROLLBACK; PRINT 'No se ha borrado nada.'; END
