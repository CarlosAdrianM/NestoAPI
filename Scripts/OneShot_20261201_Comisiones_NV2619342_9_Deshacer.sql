/*
    VUELTA ATRÁS de OneShot_20261201_Comisiones_NV2619342_1_QuitarAManuel.sql (y del paso 3, si se llegó a lanzar): deja la línea
    330789700 otra vez en el vendedor MR y el resumen y el detalle de noviembre de 2026 de MR como estaban el 01/12/26 a las 07:43,
    a partir de las copias dbo.Copia_20261201_*.

    Ejecutar en SSMS contra NV como sa. Todo o nada. Las copias NO se borran.
*/
SET NOCOUNT ON;
SET XACT_ABORT ON;
USE NV;
GO

IF OBJECT_ID('dbo.Copia_20261201_ComisionesResumen_MR') IS NULL
   OR OBJECT_ID('dbo.Copia_20261201_ComisionesDetalle_MR') IS NULL
   OR OBJECT_ID('dbo.Copia_20261201_VendedorLinPedidoVta') IS NULL
BEGIN
    RAISERROR('No existen las copias del paso 1: no hay nada que deshacer.', 16, 1);
    RETURN;
END

BEGIN TRANSACTION;

UPDATE v SET Vendedor = c.Vendedor, Usuario = SUSER_SNAME(), FechaModificacion = GETDATE()
  FROM VendedorLinPedidoVta v JOIN dbo.Copia_20261201_VendedorLinPedidoVta c ON c.Id = v.Id;
PRINT CONCAT('VendedorLinPedidoVta: ', @@ROWCOUNT, ' fila (se espera 1)');

-- El resumen de noviembre de MR: fuera lo que haya (nada, o lo guardado en el paso 3) y dentro la copia, con sus Id de antes
DELETE FROM ComisionesAnualesResumenMes WHERE RTRIM(Vendedor) = 'MR' AND Anno = 2026 AND Mes = 11;
SET IDENTITY_INSERT ComisionesAnualesResumenMes ON;
INSERT INTO ComisionesAnualesResumenMes (Id, Vendedor, Anno, Mes, Etiqueta, Venta, Tipo, Comision, Usuario, FechaModificacion)
SELECT Id, Vendedor, Anno, Mes, Etiqueta, Venta, Tipo, Comision, Usuario, FechaModificacion FROM dbo.Copia_20261201_ComisionesResumen_MR;
PRINT CONCAT('ComisionesAnualesResumenMes: ', @@ROWCOUNT, ' filas repuestas (se esperan 6)');
SET IDENTITY_INSERT ComisionesAnualesResumenMes OFF;

IF NOT EXISTS (SELECT 1 FROM ComisionesAnualesDetalle WHERE Id = 330789700)
BEGIN
    INSERT INTO ComisionesAnualesDetalle (Id, EstadoFamilia, BaseImponible, Vendedor, Etiqueta, Anno, Mes, Pedido, Usuario, FechaModificacion)
    SELECT Id, EstadoFamilia, BaseImponible, Vendedor, Etiqueta, Anno, Mes, Pedido, Usuario, FechaModificacion FROM dbo.Copia_20261201_ComisionesDetalle_MR;
    PRINT CONCAT('ComisionesAnualesDetalle: ', @@ROWCOUNT, ' fila repuesta (se espera 1)');
END

COMMIT TRANSACTION;

SELECT Id, RTRIM(Vendedor) Vendedor, Anno, Mes, RTRIM(Etiqueta) Etiqueta, Venta, Tipo, Comision
  FROM ComisionesAnualesResumenMes WHERE RTRIM(Vendedor) = 'MR' AND Anno = 2026 AND Mes = 11 ORDER BY Id;
GO
