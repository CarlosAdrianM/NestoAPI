/*
    Envíos perdidos por la agencia (Carlos 17/12/26), tablero de KPI: el tipo de dueño «Agencia» para EnviosRepuestos y CosteEnviosRepuestos.

    Amplía los CHECK del tipo de dueño de las dos tablas de Scripts/Issue914t_CalidadTablero.sql para que admitan 'Agencia' (y 'Repartidor',
    por si Scripts/Issue914u no se hubiera lanzado):
      CK_CalidadKpiSemanas_TipoDueno   y   CK_CalidadKpiUmbrales_TipoDueno
      TipoDueno IN ('Empresa', 'Almacen', 'Vendedor', 'Preparador', 'Repartidor', 'Agencia')   (TipoDueno es varchar(12): cabe).

    Sin este script la API funciona igual: al guardar una semana de esos dos KPI, las filas de tipo Agencia se quedan fuera (la de la empresa
    se guarda) y sale UN aviso en ELMAH por proceso que nombra este script; aprobar umbrales de tipo Agencia da 400 de usted.
    Después de lanzarlo: POST api/Calidad/Tablero/Recalcular?semanas=12.

    Ejecutar en SSMS contra NV como sa (ALTER). Idempotente: si el CHECK ya admite 'Agencia', no lo toca («ya aplicado»). Si falta una
    tabla, no hace nada con ella (hay que lanzar antes Issue914t). Sin GRANT nuevos. Sin lanzar a 17/12/26.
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
                AND parent_object_id = OBJECT_ID('dbo.CalidadKpiSemanas') AND definition LIKE '%Agencia%')
    PRINT 'CalidadKpiSemanas: ya aplicado (el CHECK ya admite Agencia).';
ELSE
BEGIN
    IF EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_CalidadKpiSemanas_TipoDueno' AND parent_object_id = OBJECT_ID('dbo.CalidadKpiSemanas'))
        ALTER TABLE dbo.CalidadKpiSemanas DROP CONSTRAINT CK_CalidadKpiSemanas_TipoDueno;
    ALTER TABLE dbo.CalidadKpiSemanas ADD CONSTRAINT CK_CalidadKpiSemanas_TipoDueno
        CHECK (TipoDueno IN ('Empresa', 'Almacen', 'Vendedor', 'Preparador', 'Repartidor', 'Agencia'));
    PRINT 'CalidadKpiSemanas: CHECK del tipo de dueño con Agencia.';
END
GO

------------------------------------------------------------------------------------------------
-- 2. dbo.CalidadKpiUmbrales
------------------------------------------------------------------------------------------------
IF OBJECT_ID('dbo.CalidadKpiUmbrales', 'U') IS NULL
    PRINT 'CalidadKpiUmbrales: no existe; lance antes Scripts/Issue914t_CalidadTablero.sql.';
ELSE IF EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_CalidadKpiUmbrales_TipoDueno'
                AND parent_object_id = OBJECT_ID('dbo.CalidadKpiUmbrales') AND definition LIKE '%Agencia%')
    PRINT 'CalidadKpiUmbrales: ya aplicado (el CHECK ya admite Agencia).';
ELSE
BEGIN
    IF EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_CalidadKpiUmbrales_TipoDueno' AND parent_object_id = OBJECT_ID('dbo.CalidadKpiUmbrales'))
        ALTER TABLE dbo.CalidadKpiUmbrales DROP CONSTRAINT CK_CalidadKpiUmbrales_TipoDueno;
    ALTER TABLE dbo.CalidadKpiUmbrales ADD CONSTRAINT CK_CalidadKpiUmbrales_TipoDueno
        CHECK (TipoDueno IN ('Empresa', 'Almacen', 'Vendedor', 'Preparador', 'Repartidor', 'Agencia'));
    PRINT 'CalidadKpiUmbrales: CHECK del tipo de dueño con Agencia.';
END
GO

-- Comprobación: las dos definiciones deben nombrar 'Agencia'.
SELECT OBJECT_NAME(parent_object_id) AS Tabla, name, definition
FROM sys.check_constraints
WHERE name IN ('CK_CalidadKpiSemanas_TipoDueno', 'CK_CalidadKpiUmbrales_TipoDueno');
GO
