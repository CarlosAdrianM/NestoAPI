/*
    Buscador asesor: propuestas de criterio por votos de los jugadores y supervisión (18/12/26; docs/claude/buscador.md, «Asesor:
    propuestas por votos y supervisión»). Fuera del EDMX: la API lo lee y escribe por ADO.NET. Necesita antes Scripts/BuscadorAsesor.sql
    y Scripts/BuscadorAsesorJuego.sql.

      dbo.BuscadorAsesorPropuestas          una propuesta de criterio por mensaje y «lo mismo» (Grupo = tipo|producto): la redacta sola un job
                                            con el modelo (texto CRITERIO) y la votan los jugadores. Estado SinRedactar → EnVotacion →
                                            Aceptada | Rechazada. Al aceptarse nace el criterio J{n} (Origen «Juego») en BuscadorAsesorCriterios.
      dbo.BuscadorAsesorAportaciones        cada cosa concreta que alguien dijo al valorar (clave M{mensaje}|{usuario}|{tipo}|{producto}) y la
                                            propuesta a la que pertenece: sus autores son los coautores de la propuesta (cuentan como un «Sí»).
      dbo.BuscadorAsesorVotos               un voto por persona y propuesta (Si, No, NoSe), que se puede cambiar mientras está en votación.
      dbo.BuscadorAsesorPropuestasVistas    qué propuesta vio cada jugador cada día (la carta del día es estable y «Otra» da una no vista).
      dbo.BuscadorAsesorTrivial             el trivial de la espera: cada afirmación que se le sacó a alguien mientras esperaba, si era de
                                            control (ya decidida: mide su fiabilidad), si fue obligatoria, y si la votó o la saltó.
      dbo.BuscadorAsesorGastos              lo que se gasta en el modelo fuera de una pregunta (redactar propuestas y «Probar»): cuenta en el
                                            gasto del día de los empleados.

    Lanzar este script no enciende nada que se vea sin más: las propuestas se empiezan a redactar con la siguiente valoración (y el job de
    reintento) si el texto CRITERIO está importado; sin él se quedan SinRedactar y no se pregunta a nadie. Sin el script, lo nuevo contesta
    503 BUSCADOR_ASESOR_GESTION_SIN_TABLAS y el asesor y el juego siguen como hoy.

    Parámetros (ParametrosUsuario, empresa 1, «(defecto)»; sin fila, lo que se dice):
      Buscador.Asesor.Juego.DirectoraTecnica                 lista de usuarios con comas (sin fila = nadie)
      Buscador.Asesor.Juego.VotosParaAceptar                 3
      Buscador.Asesor.Juego.SeguridadSoloDirectoraTecnica    1
      Buscador.Asesor.Juego.TrivialCadaPreguntas             3
      Buscador.Asesor.Juego.TrivialMaximoDia                 5
      Buscador.Asesor.Juego.TrivialSaltadasSeguidas          3
      Buscador.Asesor.Juego.ControlCada                      6
      Buscador.Asesor.Juego.ControlMinimo                    5
      Buscador.Asesor.Juego.ControlAciertoMinimo             60 (%)

    Ejecutar en SSMS contra NV como sa (CREATE y GRANT). Idempotente; se para con un error si faltan los scripts anteriores o si
    dbo.BuscadorAsesorPropuestas existe SIN la columna Grupo (la marca de este script).
    GRANT al usuario de la API sin DELETE: no se borra nada.
*/

SET NOCOUNT ON;
USE NV;
GO

IF OBJECT_ID('dbo.BuscadorAsesorCriterios', 'U') IS NULL OR OBJECT_ID('dbo.BuscadorAsesorPuntos', 'U') IS NULL
BEGIN
    RAISERROR('Faltan las tablas del asesor o del juego: lance antes Scripts/BuscadorAsesor.sql y Scripts/BuscadorAsesorJuego.sql. No se ha hecho nada.', 16, 1);
    SET NOEXEC ON;
END
GO

IF OBJECT_ID('dbo.BuscadorAsesorPropuestas', 'U') IS NOT NULL AND COL_LENGTH('dbo.BuscadorAsesorPropuestas', 'Grupo') IS NULL
BEGIN
    RAISERROR('dbo.BuscadorAsesorPropuestas existe y no es la de este script (le falta la columna Grupo). No se ha hecho nada.', 16, 1);
    SET NOEXEC ON;
END
GO

IF OBJECT_ID('dbo.BuscadorAsesorPropuestas', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.BuscadorAsesorPropuestas (
        Id int IDENTITY(1, 1) NOT NULL,
        Mensaje int NOT NULL,
        Grupo varchar(40) NOT NULL,                 -- tipo|producto: «lo mismo» dentro del mensaje
        Tipo varchar(20) NOT NULL,                  -- EchaEnFalta, NoEncaja, Recomendaria, FaltaPreguntar, Dano
        Producto varchar(15) NULL,
        Estado varchar(12) NOT NULL,
        Seguridad bit NOT NULL CONSTRAINT DF_BuscadorAsesorPropuestas_Seguridad DEFAULT (0),
        Pregunta nvarchar(500) NULL,                -- la redacción (null hasta redactarla)
        Texto nvarchar(2000) NULL,
        Productos nvarchar(max) NULL,               -- JSON: [{Producto, Nombre, Sentido}]
        Aviso nvarchar(500) NULL,
        CriterioClave varchar(100) NULL,            -- J{n} al aceptarse
        Intentos int NOT NULL CONSTRAINT DF_BuscadorAsesorPropuestas_Intentos DEFAULT (0),
        UltimoError nvarchar(500) NULL,
        Redactada datetime NULL,
        Modelo varchar(50) NULL,
        Decidida datetime NULL,
        DecididaPor varchar(60) NULL,               -- Votos | DirectoraTecnica:usuario | Gestion:usuario
        MotivoDecision nvarchar(500) NULL,
        Fecha datetime NOT NULL CONSTRAINT DF_BuscadorAsesorPropuestas_Fecha DEFAULT (GETDATE()),
        FechaModificacion datetime NOT NULL CONSTRAINT DF_BuscadorAsesorPropuestas_FechaModificacion DEFAULT (GETDATE()),
        CONSTRAINT PK_BuscadorAsesorPropuestas PRIMARY KEY CLUSTERED (Id),
        CONSTRAINT UQ_BuscadorAsesorPropuestas_MensajeGrupo UNIQUE (Mensaje, Grupo),
        CONSTRAINT FK_BuscadorAsesorPropuestas_Mensaje FOREIGN KEY (Mensaje) REFERENCES dbo.BuscadorAsesorMensajes (Id),
        CONSTRAINT CK_BuscadorAsesorPropuestas_Estado CHECK (Estado IN ('SinRedactar', 'EnVotacion', 'Aceptada', 'Rechazada'))
    );
    PRINT 'BuscadorAsesorPropuestas: creada.';
END
ELSE
    PRINT 'BuscadorAsesorPropuestas: ya existía (no se toca).';
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_BuscadorAsesorPropuestas_EstadoFecha' AND object_id = OBJECT_ID('dbo.BuscadorAsesorPropuestas'))
    CREATE INDEX IX_BuscadorAsesorPropuestas_EstadoFecha ON dbo.BuscadorAsesorPropuestas (Estado, Fecha);
GO

IF OBJECT_ID('dbo.BuscadorAsesorAportaciones', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.BuscadorAsesorAportaciones (
        Clave varchar(200) NOT NULL,                -- M{mensaje}|{usuario sin dominio}|{tipo}|{producto o vacío}
        Propuesta int NOT NULL,
        Mensaje int NOT NULL,
        Usuario varchar(50) NOT NULL,               -- sin dominio
        Tipo varchar(20) NOT NULL,
        Producto varchar(15) NULL,
        Texto nvarchar(2000) NULL,                  -- el motivo o el texto tal como lo escribió al valorar
        Fecha datetime NOT NULL CONSTRAINT DF_BuscadorAsesorAportaciones_Fecha DEFAULT (GETDATE()),
        CONSTRAINT PK_BuscadorAsesorAportaciones PRIMARY KEY CLUSTERED (Clave),
        CONSTRAINT FK_BuscadorAsesorAportaciones_Propuesta FOREIGN KEY (Propuesta) REFERENCES dbo.BuscadorAsesorPropuestas (Id)
    );
    PRINT 'BuscadorAsesorAportaciones: creada.';
END
ELSE
    PRINT 'BuscadorAsesorAportaciones: ya existía (no se toca).';
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_BuscadorAsesorAportaciones_Propuesta' AND object_id = OBJECT_ID('dbo.BuscadorAsesorAportaciones'))
    CREATE INDEX IX_BuscadorAsesorAportaciones_Propuesta ON dbo.BuscadorAsesorAportaciones (Propuesta) INCLUDE (Usuario);
GO
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_BuscadorAsesorAportaciones_Mensaje' AND object_id = OBJECT_ID('dbo.BuscadorAsesorAportaciones'))
    CREATE INDEX IX_BuscadorAsesorAportaciones_Mensaje ON dbo.BuscadorAsesorAportaciones (Mensaje);
GO

IF OBJECT_ID('dbo.BuscadorAsesorVotos', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.BuscadorAsesorVotos (
        Propuesta int NOT NULL,
        Usuario varchar(50) NOT NULL,               -- sin dominio
        Voto varchar(4) NOT NULL,
        Motivo nvarchar(500) NULL,
        Origen varchar(12) NOT NULL CONSTRAINT DF_BuscadorAsesorVotos_Origen DEFAULT ('Validacion'),   -- Validacion | Trivial
        Fecha datetime NOT NULL CONSTRAINT DF_BuscadorAsesorVotos_Fecha DEFAULT (GETDATE()),
        FechaModificacion datetime NOT NULL CONSTRAINT DF_BuscadorAsesorVotos_FechaModificacion DEFAULT (GETDATE()),
        CONSTRAINT PK_BuscadorAsesorVotos PRIMARY KEY CLUSTERED (Propuesta, Usuario),
        CONSTRAINT FK_BuscadorAsesorVotos_Propuesta FOREIGN KEY (Propuesta) REFERENCES dbo.BuscadorAsesorPropuestas (Id),
        CONSTRAINT CK_BuscadorAsesorVotos_Voto CHECK (Voto IN ('Si', 'No', 'NoSe'))
    );
    PRINT 'BuscadorAsesorVotos: creada.';
END
ELSE
    PRINT 'BuscadorAsesorVotos: ya existía (no se toca).';
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_BuscadorAsesorVotos_UsuarioFecha' AND object_id = OBJECT_ID('dbo.BuscadorAsesorVotos'))
    CREATE INDEX IX_BuscadorAsesorVotos_UsuarioFecha ON dbo.BuscadorAsesorVotos (Usuario, Fecha);
GO

IF OBJECT_ID('dbo.BuscadorAsesorPropuestasVistas', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.BuscadorAsesorPropuestasVistas (
        Usuario varchar(50) NOT NULL,               -- sin dominio
        Dia date NOT NULL,
        Propuesta int NOT NULL,
        Fecha datetime NOT NULL CONSTRAINT DF_BuscadorAsesorPropuestasVistas_Fecha DEFAULT (GETDATE()),
        CONSTRAINT PK_BuscadorAsesorPropuestasVistas PRIMARY KEY CLUSTERED (Usuario, Dia, Propuesta)
    );
    PRINT 'BuscadorAsesorPropuestasVistas: creada.';
END
ELSE
    PRINT 'BuscadorAsesorPropuestasVistas: ya existía (no se toca).';
GO

IF OBJECT_ID('dbo.BuscadorAsesorTrivial', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.BuscadorAsesorTrivial (
        Id int IDENTITY(1, 1) NOT NULL,
        Usuario varchar(50) NOT NULL,               -- sin dominio
        Propuesta int NOT NULL,
        EsControl bit NOT NULL,                     -- una ya decidida: mide la fiabilidad de quien vota
        Obligatorio bit NOT NULL,
        Estado varchar(10) NOT NULL,                -- Pendiente | Votada | Saltada
        Voto varchar(4) NULL,                       -- el de las de control (las normales van también a BuscadorAsesorVotos)
        Fecha datetime NOT NULL CONSTRAINT DF_BuscadorAsesorTrivial_Fecha DEFAULT (GETDATE()),
        FechaRespuesta datetime NULL,
        CONSTRAINT PK_BuscadorAsesorTrivial PRIMARY KEY CLUSTERED (Id),
        CONSTRAINT FK_BuscadorAsesorTrivial_Propuesta FOREIGN KEY (Propuesta) REFERENCES dbo.BuscadorAsesorPropuestas (Id),
        CONSTRAINT CK_BuscadorAsesorTrivial_Estado CHECK (Estado IN ('Pendiente', 'Votada', 'Saltada')),
        CONSTRAINT CK_BuscadorAsesorTrivial_Voto CHECK (Voto IS NULL OR Voto IN ('Si', 'No', 'NoSe'))
    );
    PRINT 'BuscadorAsesorTrivial: creada.';
END
ELSE
    PRINT 'BuscadorAsesorTrivial: ya existía (no se toca).';
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_BuscadorAsesorTrivial_UsuarioFecha' AND object_id = OBJECT_ID('dbo.BuscadorAsesorTrivial'))
    CREATE INDEX IX_BuscadorAsesorTrivial_UsuarioFecha ON dbo.BuscadorAsesorTrivial (Usuario, Fecha) INCLUDE (Propuesta, EsControl, Estado, Voto);
GO

IF OBJECT_ID('dbo.BuscadorAsesorGastos', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.BuscadorAsesorGastos (
        Id int IDENTITY(1, 1) NOT NULL,
        Concepto varchar(20) NOT NULL,              -- Redactar | Probar
        Usuario varchar(50) NOT NULL,
        Referencia int NULL,                        -- la propuesta o el mensaje
        Modelo varchar(50) NULL,
        TokensEntrada int NOT NULL CONSTRAINT DF_BuscadorAsesorGastos_TokensEntrada DEFAULT (0),
        TokensSalida int NOT NULL CONSTRAINT DF_BuscadorAsesorGastos_TokensSalida DEFAULT (0),
        Coste decimal(18, 6) NOT NULL CONSTRAINT DF_BuscadorAsesorGastos_Coste DEFAULT (0),   -- USD
        Fecha datetime NOT NULL CONSTRAINT DF_BuscadorAsesorGastos_Fecha DEFAULT (GETDATE()),
        CONSTRAINT PK_BuscadorAsesorGastos PRIMARY KEY CLUSTERED (Id)
    );
    PRINT 'BuscadorAsesorGastos: creada.';
END
ELSE
    PRINT 'BuscadorAsesorGastos: ya existía (no se toca).';
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_BuscadorAsesorGastos_Fecha' AND object_id = OBJECT_ID('dbo.BuscadorAsesorGastos'))
    CREATE INDEX IX_BuscadorAsesorGastos_Fecha ON dbo.BuscadorAsesorGastos (Fecha) INCLUDE (Coste);
GO

-- Las valoraciones por fecha (la lectura del job de reintento y del resumen)
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_BuscadorAsesorValoraciones_Fecha' AND object_id = OBJECT_ID('dbo.BuscadorAsesorValoraciones'))
    CREATE INDEX IX_BuscadorAsesorValoraciones_Fecha ON dbo.BuscadorAsesorValoraciones (Fecha);
GO

GRANT SELECT, INSERT, UPDATE ON dbo.BuscadorAsesorPropuestas TO [NUEVAVISION\RDS2016$];
GRANT SELECT, INSERT, UPDATE ON dbo.BuscadorAsesorAportaciones TO [NUEVAVISION\RDS2016$];
GRANT SELECT, INSERT, UPDATE ON dbo.BuscadorAsesorVotos TO [NUEVAVISION\RDS2016$];
GRANT SELECT, INSERT ON dbo.BuscadorAsesorPropuestasVistas TO [NUEVAVISION\RDS2016$];
GRANT SELECT, INSERT ON dbo.BuscadorAsesorGastos TO [NUEVAVISION\RDS2016$];
GRANT SELECT, INSERT, UPDATE ON dbo.BuscadorAsesorTrivial TO [NUEVAVISION\RDS2016$];
GO

SET NOEXEC OFF;
GO

-- Comprobación: las cinco tablas y la marca (columna Grupo en las propuestas)
SELECT t.name AS Tabla, t.create_date AS Creada FROM sys.tables t
WHERE t.name IN ('BuscadorAsesorPropuestas', 'BuscadorAsesorAportaciones', 'BuscadorAsesorVotos', 'BuscadorAsesorPropuestasVistas', 'BuscadorAsesorGastos',
    'BuscadorAsesorTrivial')
ORDER BY t.name;
SELECT CASE WHEN COL_LENGTH('dbo.BuscadorAsesorPropuestas', 'Grupo') IS NULL THEN 'NO' ELSE 'SÍ' END AS ConGrupo;
GO
