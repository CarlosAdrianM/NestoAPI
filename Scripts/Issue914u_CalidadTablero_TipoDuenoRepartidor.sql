/*
    NestoAPI#914, tablero de KPI: el tipo de dueño «Repartidor» (Carlos 04/12/26: «Los KPI de reparto no deben ser de Algete, todo el
    reparto es Algete, no habrá nunca nada con qué compararlo. Deben colgar del repartidor, para poder comparar unos con otros.»).

    Amplía los CHECK del tipo de dueño de las dos tablas de Scripts/Issue914t_CalidadTablero.sql para que admitan 'Repartidor':
      CK_CalidadKpiSemanas_TipoDueno   y   CK_CalidadKpiUmbrales_TipoDueno
      TipoDueno IN ('Empresa', 'Almacen', 'Vendedor', 'Preparador', 'Repartidor')   (TipoDueno es varchar(12): cabe).

    Sin este script la API funciona igual: al guardar una semana, las filas de tipo Repartidor se quedan fuera (las demás se guardan) y sale
    UN aviso en ELMAH por proceso que nombra este script; aprobar umbrales de tipo Repartidor da 400 de usted.
    Después de lanzarlo: POST api/Calidad/Tablero/Recalcular?semanas=12 (calcula BultosDeMenosReparto por repartidor hacia atrás y borra
    las filas viejas de tipo Almacen de ese KPI).

    Ejecutar en SSMS contra NV como sa (ALTER). Idempotente: si el CHECK ya admite 'Repartidor', no lo toca («ya aplicado»). Si falta una
    tabla, no hace nada con ella (hay que lanzar antes Issue914t). Sin GRANT nuevos.
*/

SET NOCOUNT ON;
USE NV;
GO

------------------------------------------------------------------------------------------------
-- 1. dbo.CalidadKpiSemanas
------------------------------------------------------------------------------------------------
IF OBJECT_ID('dbo.CalidadKpiSemanas', 'U') IS NULL
    PRINT 'CalidadKpiSemanas: no existe; lance antes Scripts/Issue914t_CalidadTablero.sql.';
ELSE IF EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_CalidadKpiSemanas_TipoDueno'
                AND parent_object_id = OBJECT_ID('dbo.CalidadKpiSemanas') AND definition LIKE '%Repartidor%')
    PRINT 'CalidadKpiSemanas: ya aplicado (el CHECK ya admite Repartidor).';
ELSE
BEGIN
    IF EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_CalidadKpiSemanas_TipoDueno' AND parent_object_id = OBJECT_ID('dbo.CalidadKpiSemanas'))
        ALTER TABLE dbo.CalidadKpiSemanas DROP CONSTRAINT CK_CalidadKpiSemanas_TipoDueno;
    ALTER TABLE dbo.CalidadKpiSemanas ADD CONSTRAINT CK_CalidadKpiSemanas_TipoDueno
        CHECK (TipoDueno IN ('Empresa', 'Almacen', 'Vendedor', 'Preparador', 'Repartidor'));
    PRINT 'CalidadKpiSemanas: CHECK del tipo de dueño con Repartidor.';
END
GO

------------------------------------------------------------------------------------------------
-- 2. dbo.CalidadKpiUmbrales
------------------------------------------------------------------------------------------------
IF OBJECT_ID('dbo.CalidadKpiUmbrales', 'U') IS NULL
    PRINT 'CalidadKpiUmbrales: no existe; lance antes Scripts/Issue914t_CalidadTablero.sql.';
ELSE IF EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_CalidadKpiUmbrales_TipoDueno'
                AND parent_object_id = OBJECT_ID('dbo.CalidadKpiUmbrales') AND definition LIKE '%Repartidor%')
    PRINT 'CalidadKpiUmbrales: ya aplicado (el CHECK ya admite Repartidor).';
ELSE
BEGIN
    IF EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_CalidadKpiUmbrales_TipoDueno' AND parent_object_id = OBJECT_ID('dbo.CalidadKpiUmbrales'))
        ALTER TABLE dbo.CalidadKpiUmbrales DROP CONSTRAINT CK_CalidadKpiUmbrales_TipoDueno;
    ALTER TABLE dbo.CalidadKpiUmbrales ADD CONSTRAINT CK_CalidadKpiUmbrales_TipoDueno
        CHECK (TipoDueno IN ('Empresa', 'Almacen', 'Vendedor', 'Preparador', 'Repartidor'));
    PRINT 'CalidadKpiUmbrales: CHECK del tipo de dueño con Repartidor.';
END
GO

-- Comprobación: las dos definiciones deben nombrar 'Repartidor'.
SELECT OBJECT_NAME(parent_object_id) AS Tabla, name, definition
FROM sys.check_constraints
WHERE name IN ('CK_CalidadKpiSemanas_TipoDueno', 'CK_CalidadKpiUmbrales_TipoDueno');
GO
