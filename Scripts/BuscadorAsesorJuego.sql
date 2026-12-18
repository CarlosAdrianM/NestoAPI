/*
    Buscador asesor, el juego (18/12/26; docs/claude/buscador.md, «Asesor, front office y juego»). Fuera del EDMX: la API lo lee y escribe
    por ADO.NET. Necesita antes Scripts/BuscadorAsesor.sql.

      dbo.BuscadorAsesorPuntos         el LIBRO de puntos: una fila por usuario y clave («M128|Juzgar|12345», «M128|Confirmado|FALTA:12345»,
                                       «M128|Criterio»…). Los puntos de una valoración se RECALCULAN cada vez (función pura de lo guardado):
                                       repetir o cambiar una valoración no acumula. Lo que deja de valer se queda a 0, no se borra. El usuario,
                                       SIN dominio (la misma persona desde Nesto y desde NestoApp). Sin CHECK en Concepto a propósito: los
                                       conceptos nuevos no necesitan script.
      dbo.BuscadorAsesorRetos          lo que decide Dirección o Informática de un mensaje como reto: Apto 1 = sí aunque la regla diga que no,
                                       0 = nunca, NULL = lo que diga la regla (ReglaRetoAsesor).
      dbo.BuscadorAsesorRetosVistos    qué reto vio cada usuario cada día: el reto del día es estable y «Otro» da uno que no haya visto.
      dbo.BuscadorAsesorValoraciones   + Opciones (JSON: el juicio Recomendaria/NoEncaja de cada opción y su motivo) y MotivosEchaEnFalta
                                       (JSON: referencia → por qué). Columnas nuevas, NULL: lo guardado no cambia.

    Lanzar este script no enciende nada distinto de lo que ya ve cada usuario: el asesor sigue con su interruptor (Buscador.Asesor). Sin el
    script, la valoración se guarda como hasta ahora con Puntos null, y el reto, el marcador y «Mis conversaciones» contestan 503
    BUSCADOR_ASESOR_JUEGO_SIN_TABLAS.

    Cuentas de prueba fuera de la clasificación: ParametrosUsuario, empresa 1, usuario «(defecto)», clave
    Buscador.Asesor.Juego.FueraDelMarcador, lista separada por comas (con o sin dominio). Sin fila, ninguna.

    Ejecutar en SSMS contra NV como sa (CREATE, ALTER y GRANT). Idempotente; se para con un error si falta Scripts/BuscadorAsesor.sql o si
    dbo.BuscadorAsesorPuntos existe SIN la columna Clave (la marca de este script), en vez de dar por buena otra tabla.
    GRANT al usuario de la API sin DELETE: no se borra nada.
*/

SET NOCOUNT ON;
USE NV;
GO

IF OBJECT_ID('dbo.BuscadorAsesorValoraciones', 'U') IS NULL OR OBJECT_ID('dbo.BuscadorAsesorMensajes', 'U') IS NULL
BEGIN
    RAISERROR('Faltan las tablas del asesor: lance antes Scripts/BuscadorAsesor.sql. No se ha hecho nada.', 16, 1);
    SET NOEXEC ON;
END
GO

IF OBJECT_ID('dbo.BuscadorAsesorPuntos', 'U') IS NOT NULL AND COL_LENGTH('dbo.BuscadorAsesorPuntos', 'Clave') IS NULL
BEGIN
    RAISERROR('dbo.BuscadorAsesorPuntos existe y no es la de este script (le falta la columna Clave). No se ha hecho nada.', 16, 1);
    SET NOEXEC ON;
END
GO

IF OBJECT_ID('dbo.BuscadorAsesorPuntos', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.BuscadorAsesorPuntos (
        Id int IDENTITY(1, 1) NOT NULL,
        Usuario varchar(50) NOT NULL,               -- sin dominio
        Clave varchar(150) NOT NULL,                -- qué se puntúa: una vez por usuario y clave
        Concepto varchar(20) NOT NULL,              -- Preguntar, Juzgar, Motivo, Orden, EchaEnFalta, MotivoFalta, FaltaPreguntar, Dano, Reto, Confirmado, Criterio, Ajuste
        Puntos int NOT NULL,
        Mensaje int NULL,
        Motivo nvarchar(500) NULL,                  -- los apuntes a mano (Criterio, Ajuste)
        UsuarioAlta varchar(50) NULL,               -- quién lo apuntó a mano
        Fecha datetime NOT NULL CONSTRAINT DF_BuscadorAsesorPuntos_Fecha DEFAULT (GETDATE()),  -- cuándo se ganó (la semana del marcador)
        FechaModificacion datetime NOT NULL CONSTRAINT DF_BuscadorAsesorPuntos_FechaModificacion DEFAULT (GETDATE()),
        CONSTRAINT PK_BuscadorAsesorPuntos PRIMARY KEY CLUSTERED (Id),
        CONSTRAINT UQ_BuscadorAsesorPuntos_UsuarioClave UNIQUE (Usuario, Clave)
    );
    PRINT 'BuscadorAsesorPuntos: creada.';
END
ELSE
    PRINT 'BuscadorAsesorPuntos: ya existía (no se toca).';
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_BuscadorAsesorPuntos_Mensaje' AND object_id = OBJECT_ID('dbo.BuscadorAsesorPuntos'))
    CREATE INDEX IX_BuscadorAsesorPuntos_Mensaje ON dbo.BuscadorAsesorPuntos (Mensaje, Usuario) INCLUDE (Clave, Concepto, Puntos);
GO
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_BuscadorAsesorPuntos_UsuarioFecha' AND object_id = OBJECT_ID('dbo.BuscadorAsesorPuntos'))
    CREATE INDEX IX_BuscadorAsesorPuntos_UsuarioFecha ON dbo.BuscadorAsesorPuntos (Usuario, Fecha) INCLUDE (Puntos, Concepto, Mensaje);
GO

IF OBJECT_ID('dbo.BuscadorAsesorRetos', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.BuscadorAsesorRetos (
        Mensaje int NOT NULL,
        Apto bit NULL,                              -- 1 sí, 0 nunca, NULL = la regla
        Usuario varchar(50) NOT NULL,
        Fecha datetime NOT NULL CONSTRAINT DF_BuscadorAsesorRetos_Fecha DEFAULT (GETDATE()),
        CONSTRAINT PK_BuscadorAsesorRetos PRIMARY KEY CLUSTERED (Mensaje),
        CONSTRAINT FK_BuscadorAsesorRetos_Mensaje FOREIGN KEY (Mensaje) REFERENCES dbo.BuscadorAsesorMensajes (Id)
    );
    PRINT 'BuscadorAsesorRetos: creada.';
END
ELSE
    PRINT 'BuscadorAsesorRetos: ya existía (no se toca).';
GO

IF OBJECT_ID('dbo.BuscadorAsesorRetosVistos', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.BuscadorAsesorRetosVistos (
        Usuario varchar(50) NOT NULL,               -- sin dominio
        Dia date NOT NULL,
        Mensaje int NOT NULL,
        Fecha datetime NOT NULL CONSTRAINT DF_BuscadorAsesorRetosVistos_Fecha DEFAULT (GETDATE()),
        CONSTRAINT PK_BuscadorAsesorRetosVistos PRIMARY KEY CLUSTERED (Usuario, Dia, Mensaje)
    );
    PRINT 'BuscadorAsesorRetosVistos: creada.';
END
ELSE
    PRINT 'BuscadorAsesorRetosVistos: ya existía (no se toca).';
GO

IF COL_LENGTH('dbo.BuscadorAsesorValoraciones', 'Opciones') IS NULL
BEGIN
    ALTER TABLE dbo.BuscadorAsesorValoraciones ADD Opciones nvarchar(max) NULL;
    PRINT 'BuscadorAsesorValoraciones.Opciones: añadida.';
END
GO
IF COL_LENGTH('dbo.BuscadorAsesorValoraciones', 'MotivosEchaEnFalta') IS NULL
BEGIN
    ALTER TABLE dbo.BuscadorAsesorValoraciones ADD MotivosEchaEnFalta nvarchar(max) NULL;
    PRINT 'BuscadorAsesorValoraciones.MotivosEchaEnFalta: añadida.';
END
GO

-- «Mis conversaciones»: las de un usuario, de la más reciente
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_BuscadorAsesorCharlas_UsuarioCreada' AND object_id = OBJECT_ID('dbo.BuscadorAsesorCharlas'))
    CREATE INDEX IX_BuscadorAsesorCharlas_UsuarioCreada ON dbo.BuscadorAsesorCharlas (Usuario, Creada) INCLUDE (Cliente);
GO

GRANT SELECT, INSERT, UPDATE ON dbo.BuscadorAsesorPuntos TO [NUEVAVISION\RDS2016$];
GRANT SELECT, INSERT, UPDATE ON dbo.BuscadorAsesorRetos TO [NUEVAVISION\RDS2016$];
GRANT SELECT, INSERT ON dbo.BuscadorAsesorRetosVistos TO [NUEVAVISION\RDS2016$];
GO

SET NOEXEC OFF;
GO

-- Comprobación: las tres tablas, las dos columnas y la marca (columna Clave en el libro)
SELECT t.name AS Tabla, t.create_date AS Creada, (SELECT COUNT(*) FROM sys.columns c WHERE c.object_id = t.object_id) AS Columnas
FROM sys.tables t WHERE t.name IN ('BuscadorAsesorPuntos', 'BuscadorAsesorRetos', 'BuscadorAsesorRetosVistos', 'BuscadorAsesorValoraciones') ORDER BY t.name;
SELECT CASE WHEN COL_LENGTH('dbo.BuscadorAsesorPuntos', 'Clave') IS NULL THEN 'NO' ELSE 'SÍ' END AS ConClave,
       CASE WHEN COL_LENGTH('dbo.BuscadorAsesorValoraciones', 'Opciones') IS NULL
              OR COL_LENGTH('dbo.BuscadorAsesorValoraciones', 'MotivosEchaEnFalta') IS NULL THEN 'NO' ELSE 'SÍ' END AS ValoracionesConJuicios;
GO
