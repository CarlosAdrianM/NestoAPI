/*
    Fichero de tarjetas del 03/12/26 cargado TRES veces el 04/12/26 (09:55:32, 09:56:08 y 09:56:18, usuario Carlos): el control de
    «fichero ya cargado» comparaba la fecha de captura con la FechaOperacion (con hora) del primer movimiento y no saltaba.

    Este script borra SOLO las 16 filas de MovimientoTPV de la segunda y la tercera carga (Id 8472 a 8487). Se queda la primera
    (Id 8464 a 8471, 8 movimientos, 1.235,15 € de operaciones y 8,04 € de comisión).

    NO toca la contabilidad: los asientos de comisiones repetidos son el 1212326 y el 1212327 (diario de comisiones de banco, 8,04 €
    cada uno, 62600008 al Debe y 57200013 al Haber, documento TPV_041226). Hay que anularlos aparte, como se anula cualquier asiento;
    el bueno es el 1212325.

    Lleva comprobaciones: si las filas no son exactamente las esperadas, no borra nada. Idempotente (la segunda vez no encuentra filas).
    Ninguna tabla referencia MovimientoTPV por clave ajena.
*/

SET NOCOUNT ON;
SET XACT_ABORT ON;
GO

DECLARE @filas int, @importe decimal(18, 4), @comision decimal(18, 4), @otras int;

SELECT @filas = COUNT(*), @importe = ISNULL(SUM(ImporteOperacion), 0), @comision = ISNULL(SUM(ImporteComision), 0)
FROM MovimientoTPV
WHERE Id BETWEEN 8472 AND 8487;

SELECT @otras = COUNT(*)
FROM MovimientoTPV
WHERE Id BETWEEN 8472 AND 8487
  AND (CAST(FechaCaptura AS date) <> '20261203' OR FechaCreacion < '20261204 09:56:00' OR FechaCreacion >= '20261204 09:57:00');

IF @filas = 0
    PRINT 'Nada que borrar: las filas 8472-8487 ya no están.';
ELSE IF @filas <> 16 OR @importe <> 2470.30 OR @comision <> 16.08 OR @otras <> 0
    PRINT 'NO SE BORRA NADA: las filas 8472-8487 no son las esperadas (16 filas, 2.470,30 € y 16,08 € de comisión, captura del 03/12/26).';
ELSE
BEGIN
    BEGIN TRAN;
    DELETE FROM MovimientoTPV WHERE Id BETWEEN 8472 AND 8487;
    IF @@ROWCOUNT <> 16
    BEGIN
        ROLLBACK;
        PRINT 'NO SE BORRA NADA: el borrado no afectó a 16 filas.';
    END
    ELSE
    BEGIN
        COMMIT;
        PRINT 'Borradas las 16 filas repetidas (Id 8472 a 8487).';
    END
END
GO

-- Comprobación (solo lectura): debe quedar una sola carga del 03/12/26, con 8 movimientos
SELECT CONVERT(varchar(19), FechaCreacion, 120) AS Carga, COUNT(*) AS Movimientos, SUM(ImporteOperacion) AS Importe, SUM(ImporteComision) AS Comision
FROM MovimientoTPV
WHERE CAST(FechaCaptura AS date) = '20261203'
GROUP BY CONVERT(varchar(19), FechaCreacion, 120);
GO
