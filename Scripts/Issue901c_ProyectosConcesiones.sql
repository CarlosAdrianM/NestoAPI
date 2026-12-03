/*
    NestoAPI#901, corte 2b (Carlos 03/12/26): LA CONCESIÓN DE UN CURSO SUBVENCIONADO.

    «Necesito poder meter los datos iniciales en la 522, en la del grupo 4, etc. cuando nos conceden un nuevo curso.»
    POST api/Proyectos/{id}/Concesion registra en el proyecto el expediente y lo concedido y contabiliza el asiento inicial,
    calcado de las concesiones de 2026 hechas a mano: 47080001 al DEBE / 52200000 al HABER por el total, «Nº Documento» = código del
    curso (MPE0210). POST …/Concesion/Adoptar registra una concesión ya contabilizada a mano (su apunte de la 47080001), sin contabilizar.

    Hace:
    1. dbo.ProyectosConcesiones: una fila por proyecto (índice único por ProyectoId) y un expediente en un solo proyecto por empresa.
       - Asiento y NumeroOrdenApunteDeuda NULL = reservada (la API la completa tras contabilizar; si la contabilización falla, la borra).
       - Origen: «Contabilizada» (asiento hecho por la API) o «Adoptada» (apunte hecho a mano y registrado después).
       - Un apunte de la 47080001 solo puede ser de una concesión (índice único filtrado).

    Puede ir ANTES o DESPUÉS de publicar la API: sin esto, api/Proyectos/{id}/Concesion contesta 503 SIN_TABLA y lo demás de proyectos
    funciona igual. Requiere Scripts/Issue901_Proyectos.sql y Scripts/Issue901b_ProyectosEjecucion.sql. Lanzar como sa en NV.
    Idempotente: se puede relanzar. GRANT a [NUEVAVISION\RDS2016$] (como sus hermanas); Modificaciones ya la escribe la API (Tabla
    «ProyectoConcesion»). NO rellena nada: las concesiones de los cuatro cursos de 2026 se adoptan desde Nesto (o por la API) con su
    nº de orden de la 47080001 y su expediente.
*/
SET NOCOUNT ON;
USE NV;
GO
IF OBJECT_ID(N'dbo.Proyectos', N'U') IS NULL OR OBJECT_ID(N'dbo.ProyectosEjecuciones', N'U') IS NULL
    RAISERROR(N'Faltan dbo.Proyectos o dbo.ProyectosEjecuciones: lance antes Scripts/Issue901_Proyectos.sql y Scripts/Issue901b_ProyectosEjecucion.sql.', 16, 1);
GO
IF OBJECT_ID(N'dbo.ProyectosConcesiones', N'U') IS NOT NULL
    PRINT N'Ya aplicado: dbo.ProyectosConcesiones existe (no se cambia nada; solo se repasan los permisos).';
GO
IF OBJECT_ID(N'dbo.Proyectos', N'U') IS NOT NULL AND OBJECT_ID(N'dbo.ProyectosConcesiones', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.ProyectosConcesiones (
        Id int IDENTITY(1,1) NOT NULL CONSTRAINT PK_ProyectosConcesiones PRIMARY KEY CLUSTERED,
        ProyectoId int NOT NULL CONSTRAINT FK_ProyectosConcesiones_Proyectos REFERENCES dbo.Proyectos (Id),
        Empresa char(3) NOT NULL,
        Expediente nvarchar(10) NOT NULL,           -- 2026/9543: el «Nº Documento» de los cobros en la 47080001
        Curso nvarchar(10) NOT NULL,                -- MPE0210: el «Nº Documento» de la concesión
        Fecha date NOT NULL,                        -- la del asiento (la de la resolución)
        Importe decimal(18,2) NOT NULL CONSTRAINT CK_ProyectosConcesiones_Importe CHECK (Importe > 0),
        Documento nvarchar(10) NULL,
        Concepto nvarchar(50) NULL,
        Asiento int NULL,                           -- NULL = reservada (contabilizando)
        NumeroOrdenApunteDeuda int NULL,            -- Contabilidad.[Nº Orden] del apunte de la 47080001 al Debe
        Origen nvarchar(15) NOT NULL CONSTRAINT DF_ProyectosConcesiones_Origen DEFAULT (N'Contabilizada')
            CONSTRAINT CK_ProyectosConcesiones_Origen CHECK (Origen IN (N'Contabilizada', N'Adoptada')),
        Usuario nvarchar(50) NOT NULL,
        FechaAlta datetime NOT NULL CONSTRAINT DF_ProyectosConcesiones_FechaAlta DEFAULT (GETDATE())
    );
    CREATE UNIQUE INDEX UX_ProyectosConcesiones_Proyecto ON dbo.ProyectosConcesiones (ProyectoId);
    CREATE UNIQUE INDEX UX_ProyectosConcesiones_Expediente ON dbo.ProyectosConcesiones (Empresa, Expediente);
    CREATE UNIQUE INDEX UX_ProyectosConcesiones_Apunte ON dbo.ProyectosConcesiones (Empresa, NumeroOrdenApunteDeuda)
        WHERE NumeroOrdenApunteDeuda IS NOT NULL;
    PRINT N'Creada dbo.ProyectosConcesiones.';
END
GO
IF OBJECT_ID(N'dbo.ProyectosConcesiones', N'U') IS NOT NULL
    GRANT SELECT, INSERT, UPDATE, DELETE ON dbo.ProyectosConcesiones TO [NUEVAVISION\RDS2016$];
GO
-- Comprobación
SELECT CASE WHEN OBJECT_ID(N'dbo.ProyectosConcesiones', N'U') IS NOT NULL
             AND COL_LENGTH(N'dbo.Proyectos', N'HorasTotales') IS NOT NULL
             AND OBJECT_ID(N'dbo.ProyectosEjecuciones', N'U') IS NOT NULL
            THEN N'OK: NestoAPI#901 corte 2b (dbo.ProyectosConcesiones)'
            ELSE N'FALTA algo' END AS Resultado;
GO
