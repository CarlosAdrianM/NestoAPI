/*
    Prepagos huérfanos anteriores al 01/11/26 (Carlos, 01/12/26).

    Son prepagos SIN FACTURAR (Factura NULL, Importe <> 0) que cuelgan de un pedido que ya no tiene ninguna línea viva
    (estados -1 a 2) o que ya no existe: las líneas se fueron a otro pedido, o el pedido se anuló, y el prepago se quedó en una
    cabecera muerta. El 01/12/26 había 34: 16 de cobros nuestros (tarjeta, transferencia, Bizum, PayPal; 5.513,06 €, de 2020 a
    octubre de 2026) y 18 de Amazon (cuentas 440).

    Carlos: «Los prepagos viejos ya no valen, porque los habremos contabilizado por diario al cuadrar el banco. Todo lo anterior
    a 01/11/26 se puede borrar porque hasta el 31/10/26 tengo el banco cuadrado.»

    Qué hace: copia esas filas a dbo.Copia_20261201_PrepagosHuerfanos (se queda en la BD) y las borra. SOLO las de fecha
    (FechaModificacion) anterior al 01/11/2026. No toca ningún prepago de un pedido con líneas vivas, ni ninguno facturado.

    Ejecutar en SSMS contra NV como sa. Todo o nada. Repetirlo no hace nada (ya no quedará ninguna que cumpla).
*/
SET NOCOUNT ON;
SET XACT_ABORT ON;
USE NV;
GO

DECLARE @corte datetime = '20261101';

IF OBJECT_ID('tempdb..#Huerfanos') IS NOT NULL DROP TABLE #Huerfanos;
SELECT p.Id
  INTO #Huerfanos
  FROM Prepagos p
 WHERE p.Factura IS NULL
   AND p.Importe <> 0
   AND p.FechaModificacion < @corte
   AND NOT EXISTS (SELECT 1 FROM LinPedidoVta l
                    WHERE l.Empresa = p.Empresa AND l.[Número] = p.Pedido AND l.Estado BETWEEN -1 AND 2);

DECLARE @n int = (SELECT COUNT(*) FROM #Huerfanos);
PRINT CONCAT('Prepagos huérfanos anteriores al 01/11/2026: ', @n, ' (el 01/12/26 eran 34)');
IF @n = 0
BEGIN
    PRINT 'No hay nada que borrar.';
    RETURN;
END
IF @n > 60
BEGIN
    RAISERROR('Salen más de 60 prepagos: no es lo que se vio el 01/12/26 (34). No se borra nada: revíselo.', 16, 1);
    RETURN;
END

-- Lo que se va a borrar, para verlo antes en la salida
SELECT p.Id, p.Empresa, p.Pedido, p.Importe, RTRIM(p.CuentaContable) Cuenta, RTRIM(p.ConceptoAdicional) Concepto,
       CONVERT(varchar(10), p.FechaModificacion, 120) Fecha
  FROM Prepagos p JOIN #Huerfanos h ON h.Id = p.Id
 ORDER BY p.FechaModificacion, p.Id;

BEGIN TRANSACTION;

IF OBJECT_ID('dbo.Copia_20261201_PrepagosHuerfanos') IS NULL
    SELECT p.* INTO dbo.Copia_20261201_PrepagosHuerfanos FROM Prepagos p JOIN #Huerfanos h ON h.Id = p.Id;
ELSE
BEGIN
    -- La copia ya existe (segunda pasada): se añaden las que falten
    SET IDENTITY_INSERT dbo.Copia_20261201_PrepagosHuerfanos ON;
    DECLARE @cols nvarchar(max) = STUFF((SELECT ',' + QUOTENAME(name) FROM sys.columns
                                          WHERE object_id = OBJECT_ID('dbo.Prepagos') AND is_computed = 0
                                          ORDER BY column_id FOR XML PATH('')), 1, 1, '');
    DECLARE @sql nvarchar(max) = N'INSERT INTO dbo.Copia_20261201_PrepagosHuerfanos (' + @cols + N') SELECT ' + @cols +
        N' FROM Prepagos p WHERE p.Id IN (SELECT Id FROM #Huerfanos) AND p.Id NOT IN (SELECT Id FROM dbo.Copia_20261201_PrepagosHuerfanos)';
    EXEC sp_executesql @sql;
    SET IDENTITY_INSERT dbo.Copia_20261201_PrepagosHuerfanos OFF;
END

DELETE p FROM Prepagos p JOIN #Huerfanos h ON h.Id = p.Id;
DECLARE @borrados int = @@ROWCOUNT;

IF @borrados <> @n
BEGIN
    ROLLBACK TRANSACTION;
    RAISERROR('El número de filas borradas no coincide con las previstas. No se ha borrado nada.', 16, 1);
    RETURN;
END

COMMIT TRANSACTION;
PRINT CONCAT('Borrados ', @borrados, ' prepagos huérfanos. Copia en dbo.Copia_20261201_PrepagosHuerfanos.');
GO
