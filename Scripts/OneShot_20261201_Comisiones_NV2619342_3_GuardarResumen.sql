/*
    PASO 3 de la factura NV2619342 (ver OneShot_20261201_Comisiones_NV2619342_1_QuitarAManuel.sql): guarda el resumen de comisiones
    de noviembre de 2026 de Manuel (MR) con las cifras que ha calculado la API EN VIVO el 01/12/26 a las 10:41, ya sin la línea
    330789700 (GET api/Comisiones?vendedor=MR&anno=2026&mes=11):

        Etiqueta              Antes (07:43)              Ahora
        General               11.663,33  9,25 %  1.078,86   igual
        Unión Láser            3.020,00  13 %      392,60   0,00  13 %   0,00
        Familias Especiales      775,01   3 %       23,25   igual
        Otros Aparatos             0,00   2 %        0,00   igual
        Clientes nuevos               0  10          0,00   igual
        Tramos de mil                15   4         60,00   12   4   48,00
        TOTAL                                    1.554,71   1.150,11   (404,60 € menos)

    Ejecutar en SSMS contra NV como sa. Todo o nada. Solo actúa si MR no tiene filas de noviembre y la línea ya es de NV.
    Vuelta atrás: OneShot_20261201_Comisiones_NV2619342_9_Deshacer.sql.
*/
SET NOCOUNT ON;
SET XACT_ABORT ON;
USE NV;
GO

IF EXISTS (SELECT 1 FROM ComisionesAnualesResumenMes WHERE RTRIM(Vendedor) = 'MR' AND Anno = 2026 AND Mes = 11)
BEGIN
    PRINT 'MR ya tiene filas de noviembre de 2026 en el resumen: este paso ya está aplicado (o no se lanzó el paso 1). No se hace nada.';
    RETURN;
END
IF NOT EXISTS (SELECT 1 FROM VendedorLinPedidoVta WHERE Id = 330789700 AND RTRIM(Vendedor) = 'NV')
BEGIN
    RAISERROR('La línea 330789700 no es del vendedor NV: lance antes el paso 1. No se toca nada.', 16, 1);
    RETURN;
END

BEGIN TRANSACTION;

-- Los textos de las etiquetas se toman de la copia del paso 1 (así no dependen de las tildes de este fichero)
INSERT INTO ComisionesAnualesResumenMes (Vendedor, Anno, Mes, Etiqueta, Venta, Tipo, Comision)
SELECT c.Vendedor, c.Anno, c.Mes, c.Etiqueta,
       CASE c.Id WHEN 8303 THEN 0.00 WHEN 8307 THEN 12 ELSE c.Venta END,
       c.Tipo,
       CASE c.Id WHEN 8303 THEN 0.00 WHEN 8307 THEN 48.00 ELSE c.Comision END
  FROM dbo.Copia_20261201_ComisionesResumen_MR c
 ORDER BY c.Id;
PRINT CONCAT('ComisionesAnualesResumenMes: ', @@ROWCOUNT, ' filas guardadas (se esperan 6)');

IF (SELECT COUNT(*) FROM ComisionesAnualesResumenMes WHERE RTRIM(Vendedor) = 'MR' AND Anno = 2026 AND Mes = 11) <> 6
   OR (SELECT SUM(Comision) FROM ComisionesAnualesResumenMes WHERE RTRIM(Vendedor) = 'MR' AND Anno = 2026 AND Mes = 11) <> 1150.11
BEGIN
    ROLLBACK TRANSACTION;
    RAISERROR('El resultado no cuadra (se esperaban 6 filas y 1.150,11 € de comisión). No se ha guardado nada.', 16, 1);
    RETURN;
END

COMMIT TRANSACTION;

SELECT Id, RTRIM(Vendedor) Vendedor, Anno, Mes, RTRIM(Etiqueta) Etiqueta, Venta, Tipo, Comision
  FROM ComisionesAnualesResumenMes WHERE RTRIM(Vendedor) = 'MR' AND Anno = 2026 AND Mes = 11 ORDER BY Id;
PRINT 'Paso 3 hecho: comisión de noviembre de MR = 1.150,11 €.';
GO
