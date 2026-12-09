/*
    NestoAPI#901, corte 2c (Carlos 09/12/26): EL COSTE DE LA PROFESORA EN NÓMINA IMPUTADO AL CURSO SUBVENCIONADO.

    Cada mes, con las cifras del «Resumen Nómina» de la profesora (Coste Cargo E, Coste SS Emp, Prorrata Mes y Hor. Trabajada),
    POST api/Proyectos/CostesProfesora imputa al curso coste hora × horas de curso del mes, repartido en los tres apuntes de nóminas
    de ese mes y de la delegación de la profesora (64000000 «Haberes del Personal», 64000000 «Prorrata Mes s» y 64200000 «Coste SS
    empresa»), por el camino de siempre (dbo.ProyectosImputaciones). No contabiliza nada.

    Hace:
    1. dbo.Proyectos: columnas Profesora y DelegacionProfesora (NULL; sin ellas la API sigue igual que en el corte 2b).
    2. dbo.ProyectosCostesProfesora: una fila por curso, mes y profesora (índice único), con las cifras tecleadas, lo que fue a cada
       parte y el nº de orden de cada apunte. Es lo que reconoce un coste ya imputado (409 COSTE_YA_IMPUTADO salvo «Sustituir») y qué
       parte de cada imputación viene de aquí. Mes = día 1 del mes.

    Puede ir ANTES o DESPUÉS de publicar la API: sin esto, api/Proyectos/…/CostesProfesora contesta 503 SIN_TABLA y lo demás de
    proyectos funciona igual (la API detecta las columnas con COL_LENGTH). Requiere Scripts/Issue901_Proyectos.sql y
    Scripts/Issue901b_ProyectosEjecucion.sql. Lanzar como sa en NV. Idempotente: se puede relanzar. GRANT a [NUEVAVISION\RDS2016$]
    (como sus hermanas); Modificaciones ya la escribe la API (Tabla «ProyectoCosteProfesora»).

    NO rellena nada. La imputación de octubre de Eva hecha a mano en el proyecto 1 (apuntes 7154634, 7154646 y 7154636) no se adopta:
    la API avisa (409 APUNTE_YA_IMPUTADO_AL_PROYECTO) si alguien intenta imputarla otra vez.
*/
SET NOCOUNT ON;
USE NV;
GO
IF OBJECT_ID(N'dbo.Proyectos', N'U') IS NULL OR OBJECT_ID(N'dbo.ProyectosEjecuciones', N'U') IS NULL
    RAISERROR(N'Faltan dbo.Proyectos o dbo.ProyectosEjecuciones: lance antes Scripts/Issue901_Proyectos.sql y Scripts/Issue901b_ProyectosEjecucion.sql.', 16, 1);
GO
-- 1. Columnas nuevas de dbo.Proyectos
IF OBJECT_ID(N'dbo.Proyectos', N'U') IS NOT NULL AND COL_LENGTH(N'dbo.Proyectos', N'Profesora') IS NULL
    ALTER TABLE dbo.Proyectos ADD Profesora nvarchar(50) NULL;
GO
IF OBJECT_ID(N'dbo.Proyectos', N'U') IS NOT NULL AND COL_LENGTH(N'dbo.Proyectos', N'DelegacionProfesora') IS NULL
    ALTER TABLE dbo.Proyectos ADD DelegacionProfesora nvarchar(3) NULL;
GO
-- 2. Costes de profesora
IF OBJECT_ID(N'dbo.ProyectosCostesProfesora', N'U') IS NOT NULL
    PRINT N'Ya aplicado: dbo.ProyectosCostesProfesora existe (no se cambia; solo se repasan las columnas y los permisos).';
GO
IF OBJECT_ID(N'dbo.Proyectos', N'U') IS NOT NULL AND OBJECT_ID(N'dbo.ProyectosCostesProfesora', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.ProyectosCostesProfesora (
        Id int IDENTITY(1,1) NOT NULL CONSTRAINT PK_ProyectosCostesProfesora PRIMARY KEY CLUSTERED,
        ProyectoId int NOT NULL CONSTRAINT FK_ProyectosCostesProfesora_Proyectos REFERENCES dbo.Proyectos (Id),
        Empresa char(3) NOT NULL,
        Mes date NOT NULL CONSTRAINT CK_ProyectosCostesProfesora_Mes CHECK (DAY(Mes) = 1),
        Profesora nvarchar(50) NOT NULL,
        DelegacionProfesora nvarchar(3) NOT NULL,
        CosteCargoEmpresa decimal(18,2) NOT NULL CONSTRAINT CK_ProyectosCostesProfesora_Coste CHECK (CosteCargoEmpresa > 0),
        CosteSSEmpresa decimal(18,2) NOT NULL CONSTRAINT CK_ProyectosCostesProfesora_SS CHECK (CosteSSEmpresa >= 0),
        Prorrata decimal(18,2) NOT NULL CONSTRAINT CK_ProyectosCostesProfesora_Prorrata CHECK (Prorrata >= 0),
        HorasTrabajadas decimal(9,2) NOT NULL CONSTRAINT CK_ProyectosCostesProfesora_HorasTrabajadas CHECK (HorasTrabajadas > 0),
        HorasCurso decimal(9,2) NOT NULL CONSTRAINT CK_ProyectosCostesProfesora_HorasCurso CHECK (HorasCurso > 0),
        ImporteSueldo decimal(18,2) NOT NULL,       -- lo imputado sobre el apunte de «Haberes del Personal»
        ImporteProrrata decimal(18,2) NOT NULL,     -- sobre el de «Prorrata Mes s» (0 sin prorrata)
        ImporteSS decimal(18,2) NOT NULL,           -- sobre el de «Coste SS empresa»
        NumeroOrdenSueldo int NULL,                 -- Contabilidad.[Nº Orden] de cada apunte (NULL si su parte es 0)
        NumeroOrdenProrrata int NULL,
        NumeroOrdenSS int NULL,
        Usuario nvarchar(50) NOT NULL,
        FechaAlta datetime NOT NULL CONSTRAINT DF_ProyectosCostesProfesora_FechaAlta DEFAULT (GETDATE())
    );
    CREATE UNIQUE INDEX UX_ProyectosCostesProfesora_ProyectoMesProfesora ON dbo.ProyectosCostesProfesora (ProyectoId, Mes, Profesora);
    CREATE INDEX IX_ProyectosCostesProfesora_EmpresaMes ON dbo.ProyectosCostesProfesora (Empresa, Mes);
    PRINT N'Creada dbo.ProyectosCostesProfesora.';
END
GO
IF OBJECT_ID(N'dbo.ProyectosCostesProfesora', N'U') IS NOT NULL
    GRANT SELECT, INSERT, UPDATE, DELETE ON dbo.ProyectosCostesProfesora TO [NUEVAVISION\RDS2016$];
GO
-- Comprobación
SELECT CASE WHEN OBJECT_ID(N'dbo.ProyectosCostesProfesora', N'U') IS NOT NULL
             AND COL_LENGTH(N'dbo.Proyectos', N'Profesora') IS NOT NULL
             AND COL_LENGTH(N'dbo.Proyectos', N'DelegacionProfesora') IS NOT NULL
             AND COL_LENGTH(N'dbo.Proyectos', N'HorasTotales') IS NOT NULL
             AND OBJECT_ID(N'dbo.ProyectosEjecuciones', N'U') IS NOT NULL
            THEN N'OK: NestoAPI#901 corte 2c (dbo.ProyectosCostesProfesora y la profesora del proyecto)'
            ELSE N'FALTA algo' END AS Resultado;
GO
