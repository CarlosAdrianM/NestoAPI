/*
    NestoAPI#901, corte 2a (Carlos 02/12/26): RECONOCER EL INGRESO DE UN CURSO SUBVENCIONADO POR HORAS EJECUTADAS.

    Cada mes se reconoce como ingreso la parte de la subvención (PresupuestoIngresos del proyecto) que corresponde a las horas
    impartidas ese mes: regla de tres con las horas totales del curso, ACUMULADA (la última ejecución cierra el presupuesto exacto).
    La API contabiliza el asiento (52200000 al Debe / 74000005 al Haber, como el de octubre hecho a mano: asiento 1207400) y guarda
    la ejecución aquí; también se puede ADOPTAR un apunte de la 74000005 ya contabilizado a mano.

    Hace:
    1. dbo.Proyectos: columnas HorasTotales, SesionesTotales y Delegacion (todas NULL; sin ellas la API sigue igual que en el corte 1).
    2. dbo.ProyectosEjecuciones: una fila por ejecución (horas de un periodo, su importe y su asiento).
       - Asiento y NumeroOrdenApunteIngreso NULL = reservada (la API la completa tras contabilizar; si la contabilización falla, la borra).
       - Origen: «Contabilizada» (asiento hecho por la API) o «Adoptada» (apunte hecho a mano y registrado después).
       - Un apunte de la 74000005 solo puede ser de una ejecución (índice único filtrado).
    3. Rellena horas, sesiones y delegación ALC de los cuatro cursos que ya existen (por Código, solo si están a NULL).

    Puede ir ANTES o DESPUÉS de publicar la API: sin esto, api/Proyectos/{id}/Ejecuciones contesta 503 SIN_TABLA y lo demás de
    proyectos funciona igual. Requiere Scripts/Issue901_Proyectos.sql. Lanzar como sa en NV. Idempotente: se puede relanzar.
    GRANT a [NUEVAVISION\RDS2016$] (como sus hermanas); Modificaciones ya la escribe la API (Tabla «ProyectoEjecucion»).
*/
SET NOCOUNT ON;
USE NV;
GO
IF OBJECT_ID(N'dbo.Proyectos', N'U') IS NULL
    RAISERROR(N'Falta dbo.Proyectos: lance antes Scripts/Issue901_Proyectos.sql.', 16, 1);
GO
-- 1. Columnas nuevas de dbo.Proyectos
IF OBJECT_ID(N'dbo.Proyectos', N'U') IS NOT NULL AND COL_LENGTH(N'dbo.Proyectos', N'HorasTotales') IS NULL
    ALTER TABLE dbo.Proyectos ADD HorasTotales decimal(9,2) NULL;
GO
IF OBJECT_ID(N'dbo.Proyectos', N'U') IS NOT NULL AND COL_LENGTH(N'dbo.Proyectos', N'SesionesTotales') IS NULL
    ALTER TABLE dbo.Proyectos ADD SesionesTotales int NULL;
GO
IF OBJECT_ID(N'dbo.Proyectos', N'U') IS NOT NULL AND COL_LENGTH(N'dbo.Proyectos', N'Delegacion') IS NULL
    ALTER TABLE dbo.Proyectos ADD Delegacion nvarchar(3) NULL;
GO
IF OBJECT_ID(N'dbo.Proyectos', N'U') IS NOT NULL AND OBJECT_ID(N'dbo.CK_Proyectos_Horas', N'C') IS NULL
    ALTER TABLE dbo.Proyectos WITH CHECK ADD CONSTRAINT CK_Proyectos_Horas
        CHECK (ISNULL(HorasTotales, 1) > 0 AND ISNULL(SesionesTotales, 1) > 0);
GO
-- 2. Ejecuciones
IF OBJECT_ID(N'dbo.Proyectos', N'U') IS NOT NULL AND OBJECT_ID(N'dbo.ProyectosEjecuciones', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.ProyectosEjecuciones (
        Id int IDENTITY(1,1) NOT NULL CONSTRAINT PK_ProyectosEjecuciones PRIMARY KEY CLUSTERED,
        ProyectoId int NOT NULL CONSTRAINT FK_ProyectosEjecuciones_Proyectos REFERENCES dbo.Proyectos (Id),
        Empresa char(3) NOT NULL,
        Fecha date NOT NULL,                        -- la del asiento (fin del periodo)
        Horas decimal(9,2) NOT NULL CONSTRAINT CK_ProyectosEjecuciones_Horas CHECK (Horas > 0),
        Sesiones int NULL CONSTRAINT CK_ProyectosEjecuciones_Sesiones CHECK (Sesiones IS NULL OR Sesiones > 0),
        Importe decimal(18,2) NOT NULL CONSTRAINT CK_ProyectosEjecuciones_Importe CHECK (Importe > 0),
        Documento nvarchar(10) NULL,                -- SUBV_MMAA
        Concepto nvarchar(50) NULL,
        Asiento int NULL,                           -- NULL = reservada (contabilizando)
        NumeroOrdenApunteIngreso int NULL,          -- Contabilidad.[Nº Orden] del apunte de la 74000005
        Origen nvarchar(15) NOT NULL CONSTRAINT DF_ProyectosEjecuciones_Origen DEFAULT (N'Contabilizada')
            CONSTRAINT CK_ProyectosEjecuciones_Origen CHECK (Origen IN (N'Contabilizada', N'Adoptada')),
        Usuario nvarchar(50) NOT NULL,
        FechaAlta datetime NOT NULL CONSTRAINT DF_ProyectosEjecuciones_FechaAlta DEFAULT (GETDATE())
    );
    CREATE INDEX IX_ProyectosEjecuciones_Proyecto ON dbo.ProyectosEjecuciones (ProyectoId, Fecha) INCLUDE (Horas, Importe, Asiento);
    CREATE UNIQUE INDEX UX_ProyectosEjecuciones_Apunte ON dbo.ProyectosEjecuciones (Empresa, NumeroOrdenApunteIngreso)
        WHERE NumeroOrdenApunteIngreso IS NOT NULL;
END
GO
IF OBJECT_ID(N'dbo.Proyectos', N'U') IS NOT NULL
    GRANT SELECT, INSERT, UPDATE, DELETE ON dbo.Proyectos TO [NUEVAVISION\RDS2016$];
IF OBJECT_ID(N'dbo.ProyectosEjecuciones', N'U') IS NOT NULL
    GRANT SELECT, INSERT, UPDATE, DELETE ON dbo.ProyectosEjecuciones TO [NUEVAVISION\RDS2016$];
GO
-- 3. Los cuatro cursos que ya existen (solo lo que esté a NULL; ALC es donde se imparten)
IF COL_LENGTH(N'dbo.Proyectos', N'HorasTotales') IS NOT NULL
BEGIN
    UPDATE p SET
        HorasTotales = ISNULL(p.HorasTotales, v.Horas),
        SesionesTotales = ISNULL(p.SesionesTotales, v.Sesiones),
        Delegacion = ISNULL(p.Delegacion, N'ALC')
    FROM dbo.Proyectos p
    JOIN (VALUES (N'IMPP0108-9545', 360, 72),
                 (N'IMPP0208-9546', 640, 128),
                 (N'IMPE0210-9543', 650, 130),
                 (N'IMPE0210-9544', 650, 130)) v (Codigo, Horas, Sesiones) ON v.Codigo = p.Codigo
    WHERE p.HorasTotales IS NULL OR p.SesionesTotales IS NULL OR p.Delegacion IS NULL;
    PRINT CONCAT(N'Cursos con horas rellenadas ahora: ', @@ROWCOUNT);
END
GO
-- Comprobación
SELECT CASE WHEN COL_LENGTH(N'dbo.Proyectos', N'HorasTotales') IS NOT NULL
             AND COL_LENGTH(N'dbo.Proyectos', N'SesionesTotales') IS NOT NULL
             AND COL_LENGTH(N'dbo.Proyectos', N'Delegacion') IS NOT NULL
             AND OBJECT_ID(N'dbo.ProyectosEjecuciones', N'U') IS NOT NULL
            THEN N'OK: NestoAPI#901 corte 2a (horas de los proyectos y dbo.ProyectosEjecuciones)'
            ELSE N'FALTA algo' END AS Resultado;
SELECT Id, Codigo, Tipo, PresupuestoIngresos, HorasTotales, SesionesTotales, Delegacion
FROM dbo.Proyectos WHERE Codigo IN (N'IMPP0108-9545', N'IMPP0208-9546', N'IMPE0210-9543', N'IMPE0210-9544') ORDER BY Id;
GO
