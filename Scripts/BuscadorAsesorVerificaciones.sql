/*
    Buscador asesor: verificar jugando las respuestas a las dudas (Carlos 30/12/26; docs/claude/buscador.md, «Verificar jugando las respuestas a
    las dudas»). Fuera del EDMX: la API lo lee y escribe por ADO.NET. Necesita antes Scripts/BuscadorAsesor.sql, BuscadorAsesorJuego.sql y
    BuscadorAsesorGestion.sql.

      dbo.BuscadorAsesorVerificaciones        una fila por respuesta con algún voto. SinVerificar → VerificadaPorCompaneros | EnRevision (votos) o
                                              Confirmada | Incorrecta (solo la directora técnica). Una duda sin fila es que nadie la ha votado.
                                              VersionesTextos = con qué textos contestó el asesor.
      dbo.BuscadorAsesorVerificacionesVotos   una contestación por persona y respuesta (nunca se le vuelve a preguntar): Si, No, EnParte, NoLoSe.
                                              No y EnParte, con su motivo.

    Los puntos van al libro que ya hay (dbo.BuscadorAsesorPuntos), con claves R{mensaje}|Verificar, |VerificarNoLoSe y |VerificarAcierto.

    OJO: al lanzarlo queda ENCENDIDO (sin fila en el parámetro Buscador.Asesor.Verificaciones). Para apagarlo, el bloque del final. Sin el
    script, esos endpoints contestan 503 BUSCADOR_ASESOR_VERIFICACIONES_SIN_TABLAS y el resto del asesor sigue igual.

    Ejecutar en SSMS contra NV como sa (CREATE y GRANT). Idempotente; se para con un error si faltan los scripts anteriores o si
    dbo.BuscadorAsesorVerificaciones existe SIN la columna FechaEstado (la marca de este script).
    GRANT al usuario de la API sin DELETE: no se borra nada.
*/

SET NOCOUNT ON;
USE NV;
GO

IF OBJECT_ID('dbo.BuscadorAsesorMensajes', 'U') IS NULL OR OBJECT_ID('dbo.BuscadorAsesorPuntos', 'U') IS NULL OR OBJECT_ID('dbo.BuscadorAsesorTrivial', 'U') IS NULL
BEGIN
    RAISERROR('Faltan tablas del asesor: lance antes Scripts/BuscadorAsesor.sql, BuscadorAsesorJuego.sql y BuscadorAsesorGestion.sql. No se ha hecho nada.', 16, 1);
    SET NOEXEC ON;
END
GO

IF OBJECT_ID('dbo.BuscadorAsesorVerificaciones', 'U') IS NOT NULL AND COL_LENGTH('dbo.BuscadorAsesorVerificaciones', 'FechaEstado') IS NULL
BEGIN
    RAISERROR('dbo.BuscadorAsesorVerificaciones existe y no es la de este script (le falta la columna FechaEstado). No se ha hecho nada.', 16, 1);
    SET NOEXEC ON;
END
GO

IF OBJECT_ID('dbo.BuscadorAsesorVerificaciones', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.BuscadorAsesorVerificaciones (
        Mensaje int NOT NULL,
        Estado varchar(25) NOT NULL CONSTRAINT DF_BuscadorAsesorVerificaciones_Estado DEFAULT ('SinVerificar'),
        Seguridad bit NOT NULL CONSTRAINT DF_BuscadorAsesorVerificaciones_Seguridad DEFAULT (0),   -- solo la decide la directora técnica
        VersionesTextos varchar(200) NULL,
        DecididaPor varchar(70) NULL,               -- Votos | DirectoraTecnica:usuario
        MotivoDecision nvarchar(500) NULL,          -- el de la directora técnica
        FechaEstado datetime NULL,                  -- cuándo salió de SinVerificar o cambió de estado
        FechaAlta datetime NOT NULL CONSTRAINT DF_BuscadorAsesorVerificaciones_FechaAlta DEFAULT (GETDATE()),
        CONSTRAINT PK_BuscadorAsesorVerificaciones PRIMARY KEY CLUSTERED (Mensaje),
        CONSTRAINT FK_BuscadorAsesorVerificaciones_Mensaje FOREIGN KEY (Mensaje) REFERENCES dbo.BuscadorAsesorMensajes (Id),
        CONSTRAINT CK_BuscadorAsesorVerificaciones_Estado CHECK (Estado IN ('SinVerificar', 'VerificadaPorCompaneros', 'Confirmada', 'EnRevision', 'Incorrecta'))
    );
    PRINT 'BuscadorAsesorVerificaciones: creada.';
END
ELSE
    PRINT 'BuscadorAsesorVerificaciones: ya existía (no se toca).';
GO

IF OBJECT_ID('dbo.BuscadorAsesorVerificacionesVotos', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.BuscadorAsesorVerificacionesVotos (
        Id int IDENTITY(1, 1) NOT NULL,
        Mensaje int NOT NULL,
        Usuario varchar(50) NOT NULL,               -- sin dominio
        Voto varchar(10) NOT NULL,
        Motivo nvarchar(500) NULL,
        Fecha datetime NOT NULL CONSTRAINT DF_BuscadorAsesorVerificacionesVotos_Fecha DEFAULT (GETDATE()),
        CONSTRAINT PK_BuscadorAsesorVerificacionesVotos PRIMARY KEY CLUSTERED (Id),
        CONSTRAINT UQ_BuscadorAsesorVerificacionesVotos_MensajeUsuario UNIQUE (Mensaje, Usuario),
        CONSTRAINT FK_BuscadorAsesorVerificacionesVotos_Mensaje FOREIGN KEY (Mensaje) REFERENCES dbo.BuscadorAsesorVerificaciones (Mensaje),
        CONSTRAINT CK_BuscadorAsesorVerificacionesVotos_Voto CHECK (Voto IN ('Si', 'No', 'EnParte', 'NoLoSe')),
        CONSTRAINT CK_BuscadorAsesorVerificacionesVotos_Motivo CHECK (Voto IN ('Si', 'NoLoSe') OR LEN(ISNULL(Motivo, '')) > 0)
    );
    PRINT 'BuscadorAsesorVerificacionesVotos: creada.';
END
ELSE
    PRINT 'BuscadorAsesorVerificacionesVotos: ya existía (no se toca).';
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_BuscadorAsesorVerificacionesVotos_UsuarioFecha' AND object_id = OBJECT_ID('dbo.BuscadorAsesorVerificacionesVotos'))
    CREATE INDEX IX_BuscadorAsesorVerificacionesVotos_UsuarioFecha ON dbo.BuscadorAsesorVerificacionesVotos (Usuario, Fecha);
GO

GRANT SELECT, INSERT, UPDATE ON dbo.BuscadorAsesorVerificaciones TO [NUEVAVISION\RDS2016$];
GRANT SELECT, INSERT, UPDATE ON dbo.BuscadorAsesorVerificacionesVotos TO [NUEVAVISION\RDS2016$];
GO

SET NOEXEC OFF;
GO

-- Comprobación: las dos tablas
SELECT t.name AS Tabla, t.create_date AS Creada FROM sys.tables t WHERE t.name IN ('BuscadorAsesorVerificaciones', 'BuscadorAsesorVerificacionesVotos') ORDER BY t.name;
GO

/*
    PARÁMETRO (solo para APAGARLO; idempotente). Quién decide son los que ya hay: Buscador.Asesor.Dudas.Decide y
    Buscador.Asesor.Juego.DirectoraTecnica. Las cuentas que no cuentan, Buscador.Asesor.Juego.FueraDelMarcador.

UPDATE dbo.ParametrosUsuario SET Valor = '0', [Fecha Modificación] = GETDATE()
WHERE Empresa = '1' AND Usuario = '(defecto)' AND Clave = 'Buscador.Asesor.Verificaciones';
IF @@ROWCOUNT = 0
    INSERT INTO dbo.ParametrosUsuario (Empresa, Clave, Usuario, Valor, Usuario2, [Fecha Modificación])
    VALUES ('1', 'Buscador.Asesor.Verificaciones', '(defecto)', '0', 'VerificarAsesor', GETDATE());
*/
