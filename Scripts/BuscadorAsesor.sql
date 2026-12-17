/*
    Buscador asesor («Modo IA», 17/12/26): las tablas del asesor del buscador (docs/claude/buscador.md). Fuera del EDMX: la API las lee y
    escribe por ADO.NET.

      dbo.BuscadorAsesorFichas         una fila por producto: texto de la ficha, resumen y ficha de venta (JSON). Se importan.
      dbo.BuscadorAsesorCriterios      criterios (protocolos, cursos, personas) en JSON. Se importan.
      dbo.BuscadorAsesorTextos         las instrucciones al modelo, POR VERSIONES: cambiar un texto crea una versión nueva y deja de estar
                                       vigente la anterior (no se pisa nada).
      dbo.BuscadorAsesorVectores       el vector (float32 little-endian) de cada ficha y criterio, con la huella del texto del que sale y el
                                       modelo. Los calcula POST api/Buscador/Asesor/Vectores/Recalcular (Hangfire).
      dbo.BuscadorAsesorCharlas        una por conversación, con quien la empezó (solo esa persona puede seguirla).
      dbo.BuscadorAsesorMensajes       cada pregunta con lo entendido, la respuesta, las versiones de los textos, el modelo, los tokens, el
                                       coste (USD) y los milisegundos por paso. El gasto del día y las preguntas del día salen de aquí.
      dbo.BuscadorAsesorValoraciones   la valoración de un mensaje por cada usuario (Bien/Regular/Mal y lo demás); repetir la cambia.

    Lanzar este script no enciende nada: el interruptor Buscador.Asesor sin fila deja el asesor solo para Dirección e Informática, y sin
    fichas, criterios, textos ni vectores contesta 503 BUSCADOR_ASESOR_SIN_DATOS. Sin el script, todo contesta 503 BUSCADOR_ASESOR_SIN_TABLAS.

    Ejecutar en SSMS contra NV como sa (CREATE y GRANT). Idempotente: si una tabla ya existe con la forma de este script, no se toca; si
    dbo.BuscadorAsesorMensajes existe SIN la columna VersionesTextos (la marca de este script), se para con un error en vez de dar por buena
    otra tabla.
    GRANT al usuario de la API: SELECT, INSERT y UPDATE donde hace falta. Sin DELETE: no se borra nada (las fichas y criterios se desactivan).
*/

SET NOCOUNT ON;
USE NV;
GO

IF OBJECT_ID('dbo.BuscadorAsesorMensajes', 'U') IS NOT NULL AND COL_LENGTH('dbo.BuscadorAsesorMensajes', 'VersionesTextos') IS NULL
BEGIN
    RAISERROR('dbo.BuscadorAsesorMensajes ya existe pero SIN la columna VersionesTextos: no es la del asesor del buscador. Revísela antes de seguir.', 16, 1);
    SET NOEXEC ON;
END
GO

IF OBJECT_ID('dbo.BuscadorAsesorFichas', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.BuscadorAsesorFichas (
        Producto varchar(15) NOT NULL,
        Texto nvarchar(max) NOT NULL,
        Resumen nvarchar(max) NULL,             -- JSON
        Venta nvarchar(max) NULL,               -- JSON (fichas de venta de aparatos)
        Activa bit NOT NULL CONSTRAINT DF_BuscadorAsesorFichas_Activa DEFAULT (1),
        Usuario varchar(50) NOT NULL,
        Fecha datetime NOT NULL CONSTRAINT DF_BuscadorAsesorFichas_Fecha DEFAULT (GETDATE()),
        CONSTRAINT PK_BuscadorAsesorFichas PRIMARY KEY CLUSTERED (Producto)
    );
    PRINT 'BuscadorAsesorFichas: creada.';
END
ELSE
    PRINT 'BuscadorAsesorFichas: ya existía (no se toca).';
GO

IF OBJECT_ID('dbo.BuscadorAsesorCriterios', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.BuscadorAsesorCriterios (
        Clave varchar(100) NOT NULL,
        Origen varchar(20) NOT NULL,            -- Protocolo | Curso | Persona (texto libre)
        Datos nvarchar(max) NOT NULL,           -- JSON
        Activo bit NOT NULL CONSTRAINT DF_BuscadorAsesorCriterios_Activo DEFAULT (1),
        Usuario varchar(50) NOT NULL,
        Fecha datetime NOT NULL CONSTRAINT DF_BuscadorAsesorCriterios_Fecha DEFAULT (GETDATE()),
        CONSTRAINT PK_BuscadorAsesorCriterios PRIMARY KEY CLUSTERED (Clave)
    );
    PRINT 'BuscadorAsesorCriterios: creada.';
END
ELSE
    PRINT 'BuscadorAsesorCriterios: ya existía (no se toca).';
GO

IF OBJECT_ID('dbo.BuscadorAsesorTextos', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.BuscadorAsesorTextos (
        Clave varchar(30) NOT NULL,             -- ENTENDER | ELEGIR | REPASO | SIGUE | CLASE | DUDA | JUEZ | DUDA_REPASO | MEDICACION | NOTA_SIN | FAMILIAS_INGREDIENTES
        Version int NOT NULL,
        Texto nvarchar(max) NOT NULL,
        Vigente bit NOT NULL,
        Usuario varchar(50) NOT NULL,
        Fecha datetime NOT NULL CONSTRAINT DF_BuscadorAsesorTextos_Fecha DEFAULT (GETDATE()),
        CONSTRAINT PK_BuscadorAsesorTextos PRIMARY KEY CLUSTERED (Clave, Version)
    );
    PRINT 'BuscadorAsesorTextos: creada.';
END
ELSE
    PRINT 'BuscadorAsesorTextos: ya existía (no se toca).';
GO

IF OBJECT_ID('dbo.BuscadorAsesorVectores', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.BuscadorAsesorVectores (
        Tipo char(1) NOT NULL,                  -- P (ficha de producto) | C (criterio)
        Clave varchar(100) NOT NULL,            -- el producto o la clave del criterio
        Huella char(64) NOT NULL,               -- SHA-256 del texto del que sale el vector
        Modelo varchar(50) NOT NULL,
        Vector varbinary(max) NOT NULL,         -- float32 little-endian
        Fecha datetime NOT NULL CONSTRAINT DF_BuscadorAsesorVectores_Fecha DEFAULT (GETDATE()),
        CONSTRAINT PK_BuscadorAsesorVectores PRIMARY KEY CLUSTERED (Tipo, Clave),
        CONSTRAINT CK_BuscadorAsesorVectores_Tipo CHECK (Tipo IN ('P', 'C'))
    );
    PRINT 'BuscadorAsesorVectores: creada.';
END
ELSE
    PRINT 'BuscadorAsesorVectores: ya existía (no se toca).';
GO

IF OBJECT_ID('dbo.BuscadorAsesorCharlas', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.BuscadorAsesorCharlas (
        Id uniqueidentifier NOT NULL,
        Usuario varchar(50) NOT NULL,
        Cliente varchar(10) NULL,               -- el cliente de la tienda (del token); NULL = un empleado
        Creada datetime NOT NULL CONSTRAINT DF_BuscadorAsesorCharlas_Creada DEFAULT (GETDATE()),
        CONSTRAINT PK_BuscadorAsesorCharlas PRIMARY KEY CLUSTERED (Id)
    );
    PRINT 'BuscadorAsesorCharlas: creada.';
END
ELSE
    PRINT 'BuscadorAsesorCharlas: ya existía (no se toca).';
GO

IF OBJECT_ID('dbo.BuscadorAsesorMensajes', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.BuscadorAsesorMensajes (
        Id int IDENTITY(1,1) NOT NULL,
        Charla uniqueidentifier NOT NULL,
        Usuario varchar(50) NOT NULL,
        Cliente varchar(10) NULL,               -- el cliente de la tienda; NULL = un empleado (el gasto de cada uno va aparte)
        Pregunta nvarchar(1000) NOT NULL,
        EsContinuacion bit NOT NULL,            -- 0 = pregunta nueva (la charla se cuenta desde la última)
        PreguntaClave nvarchar(500) NULL,       -- la que hizo la asesora (forma parte de la charla)
        Entendido nvarchar(max) NULL,           -- JSON
        Respuesta nvarchar(max) NOT NULL,       -- JSON (lo que se devolvió)
        Detalle nvarchar(max) NULL,             -- JSON (candidatos, criterios, pregunta descartada, corte)
        VersionesTextos varchar(200) NULL,      -- p. ej. ELEGIR:3;ENTENDER:1;REPASO:1;SIGUE:1
        Modelo varchar(50) NULL,
        TokensEntrada int NOT NULL CONSTRAINT DF_BuscadorAsesorMensajes_TokensEntrada DEFAULT (0),
        TokensSalida int NOT NULL CONSTRAINT DF_BuscadorAsesorMensajes_TokensSalida DEFAULT (0),
        Coste decimal(18, 6) NOT NULL CONSTRAINT DF_BuscadorAsesorMensajes_Coste DEFAULT (0),   -- USD
        Pasos nvarchar(max) NULL,               -- JSON: milisegundos por paso
        Milisegundos int NOT NULL CONSTRAINT DF_BuscadorAsesorMensajes_Milisegundos DEFAULT (0),
        Fecha datetime NOT NULL CONSTRAINT DF_BuscadorAsesorMensajes_Fecha DEFAULT (GETDATE()),
        CONSTRAINT PK_BuscadorAsesorMensajes PRIMARY KEY CLUSTERED (Id),
        CONSTRAINT FK_BuscadorAsesorMensajes_Charla FOREIGN KEY (Charla) REFERENCES dbo.BuscadorAsesorCharlas (Id)
    );
    PRINT 'BuscadorAsesorMensajes: creada.';
END
ELSE
    PRINT 'BuscadorAsesorMensajes: ya existía (no se toca).';
GO

-- Los clientes de la tienda (límites por nivel del club): por si las tablas se crearon con una versión anterior de este script
IF COL_LENGTH('dbo.BuscadorAsesorCharlas', 'Cliente') IS NULL
    ALTER TABLE dbo.BuscadorAsesorCharlas ADD Cliente varchar(10) NULL;
IF COL_LENGTH('dbo.BuscadorAsesorMensajes', 'Cliente') IS NULL
    ALTER TABLE dbo.BuscadorAsesorMensajes ADD Cliente varchar(10) NULL;
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_BuscadorAsesorCharlas_ClienteCreada' AND object_id = OBJECT_ID('dbo.BuscadorAsesorCharlas'))
    CREATE INDEX IX_BuscadorAsesorCharlas_ClienteCreada ON dbo.BuscadorAsesorCharlas (Cliente, Creada);
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_BuscadorAsesorMensajes_Charla' AND object_id = OBJECT_ID('dbo.BuscadorAsesorMensajes'))
    CREATE INDEX IX_BuscadorAsesorMensajes_Charla ON dbo.BuscadorAsesorMensajes (Charla, Id);
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_BuscadorAsesorMensajes_UsuarioFecha' AND object_id = OBJECT_ID('dbo.BuscadorAsesorMensajes'))
    CREATE INDEX IX_BuscadorAsesorMensajes_UsuarioFecha ON dbo.BuscadorAsesorMensajes (Usuario, Fecha);
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_BuscadorAsesorMensajes_Fecha' AND object_id = OBJECT_ID('dbo.BuscadorAsesorMensajes'))
    CREATE INDEX IX_BuscadorAsesorMensajes_Fecha ON dbo.BuscadorAsesorMensajes (Fecha) INCLUDE (Coste, Cliente);
GO

IF OBJECT_ID('dbo.BuscadorAsesorValoraciones', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.BuscadorAsesorValoraciones (
        Mensaje int NOT NULL,
        Usuario varchar(50) NOT NULL,
        Nota varchar(10) NOT NULL,
        Comentario nvarchar(2000) NULL,
        [Daño] bit NOT NULL CONSTRAINT DF_BuscadorAsesorValoraciones_Dano DEFAULT (0),
        FaltaPreguntar nvarchar(500) NULL,
        ProductosOrden nvarchar(max) NULL,          -- JSON: referencias en el orden que habría puesto quien valora
        ProductosEchaEnFalta nvarchar(max) NULL,    -- JSON: referencias que echa en falta
        Fecha datetime NOT NULL CONSTRAINT DF_BuscadorAsesorValoraciones_Fecha DEFAULT (GETDATE()),
        CONSTRAINT PK_BuscadorAsesorValoraciones PRIMARY KEY CLUSTERED (Mensaje, Usuario),
        CONSTRAINT FK_BuscadorAsesorValoraciones_Mensaje FOREIGN KEY (Mensaje) REFERENCES dbo.BuscadorAsesorMensajes (Id),
        CONSTRAINT CK_BuscadorAsesorValoraciones_Nota CHECK (Nota IN ('Bien', 'Regular', 'Mal'))
    );
    PRINT 'BuscadorAsesorValoraciones: creada.';
END
ELSE
    PRINT 'BuscadorAsesorValoraciones: ya existía (no se toca).';
GO

GRANT SELECT, INSERT, UPDATE ON dbo.BuscadorAsesorFichas TO [NUEVAVISION\RDS2016$];
GRANT SELECT, INSERT, UPDATE ON dbo.BuscadorAsesorCriterios TO [NUEVAVISION\RDS2016$];
GRANT SELECT, INSERT, UPDATE ON dbo.BuscadorAsesorTextos TO [NUEVAVISION\RDS2016$];
GRANT SELECT, INSERT, UPDATE ON dbo.BuscadorAsesorVectores TO [NUEVAVISION\RDS2016$];
GRANT SELECT, INSERT ON dbo.BuscadorAsesorCharlas TO [NUEVAVISION\RDS2016$];
GRANT SELECT, INSERT ON dbo.BuscadorAsesorMensajes TO [NUEVAVISION\RDS2016$];
GRANT SELECT, INSERT, UPDATE ON dbo.BuscadorAsesorValoraciones TO [NUEVAVISION\RDS2016$];
GO

SET NOEXEC OFF;
GO

-- Comprobación: las siete tablas y la marca (columna VersionesTextos en los mensajes)
SELECT t.name AS Tabla, t.create_date AS Creada, (SELECT COUNT(*) FROM sys.columns c WHERE c.object_id = t.object_id) AS Columnas
FROM sys.tables t WHERE t.name LIKE 'BuscadorAsesor%' ORDER BY t.name;
SELECT CASE WHEN COL_LENGTH('dbo.BuscadorAsesorMensajes', 'VersionesTextos') IS NULL THEN 'NO' ELSE 'SÍ' END AS ConVersionesTextos;
GO
