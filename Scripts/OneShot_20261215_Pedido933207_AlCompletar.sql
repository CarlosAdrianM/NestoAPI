-- Pedido 933207 (empresa 1), incidencia 1685 de Marta, NestoAPI#926: pasa la facturación a «Al completar el pedido».
-- La app lo manda bien, pero trgCabPedidoVtaUpd lo devuelve a «Por entregas» en cada guardado (el PUT lleva PlazosPago en el SET).
-- Este UPDATE no lleva PlazosPago, así que el disparador no lo toca. Lanzar en SSMS ANTES de facturar el picking 100338.
USE NV;
SET XACT_ABORT ON;
BEGIN TRAN;

UPDATE dbo.CabPedidoVta
SET MantenerJunto = 1, ModoFacturacion = 2
WHERE Empresa = '1' AND Número = 933207
  AND MantenerJunto = 0 AND ModoFacturacion = 1
  AND NOT EXISTS (SELECT 1 FROM dbo.LinPedidoVta l WHERE l.Empresa = '1' AND l.Número = 933207 AND l.Estado = 4);

IF @@ROWCOUNT = 1
BEGIN
    COMMIT;
    PRINT 'Hecho: 933207 en «Al completar el pedido».';
END
ELSE
BEGIN
    ROLLBACK;
    PRINT 'No se ha cambiado nada: ya estaba cambiado o ya tiene líneas facturadas.';
END

SELECT Número, MantenerJunto, ModoFacturacion, ModoServicio, PlazosPago FROM dbo.CabPedidoVta WHERE Empresa = '1' AND Número = 933207;
