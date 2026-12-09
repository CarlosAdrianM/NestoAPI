/*
    NestoAPI#918 (club de clientas Oro y Platino, corte 1, Carlos 09/12/26): las tablas del registro, las propuestas y la foto nocturna.

    Lanzar este script NO enciende nada ni hace a nadie miembro: el club va detrás del interruptor de ParametrosUsuario «(defecto)»
    Club.Activo = «1» (este script NO lo crea: sin fila, apagado) y de la fecha de entrada en vigor Club.FechaVigor (sin fila, 2027-01-01).
    Con el club apagado, el job nocturno «club-calculo» no hace nada; la foto para preparar la lista inicial se calcula a mano
    (POST api/Club/Foto/Calcular, Dirección e Informática) y las propuestas con POST api/Club/Revision?ensayo=false.

      dbo.ClubMiembros        una fila por clienta del club (el TITULAR: la ficha más antigua de sus fichas equivalentes #876, o la que ya
                              era miembro): nivel, desde cuándo, quién dio el visto bueno, si es excepción y su motivo.
      dbo.ClubHistorial       cada cambio de nivel (alta, subida, bajada, salida, excepción, mantenida): antes, después, quién, cuándo, por qué.
      dbo.ClubPropuestas      lo que propone cada revisión (alta, subida, bajada, salida) con las cifras que la motivan; Pendiente hasta que
                              quien aprueba (Alberto o Manuel) la aprueba o la rechaza (con motivo), o hasta que caduca.
      dbo.ClubFotos           una fila por cálculo (la noche o a mano): periodo y cuántas clientas.
      dbo.ClubFotosClientas   las cifras de cada clienta en ese cálculo (compras de 12 meses sin aparatos, impagados de 24, vendedor, quién
                              aprueba). Se guardan las 14 últimas fotos; el resto se borra al guardar una nueva.

    Fuera del EDMX. Sin el script la API funciona igual: nadie es miembro (IServicioClub.NivelVigente da «Ninguno»), los listados lo avisan,
    el visto bueno da 503 y el job no hace nada.

    Ejecutar en SSMS contra NV como sa (CREATE y GRANT). Idempotente: se puede lanzar dos veces (si una tabla ya existe, no se toca).
    PRECAUCIÓN (#542, #294): nada de índices filtrados ni de columnas calculadas indexadas. Una sola propuesta pendiente por clienta lo
    garantiza el código (la revisión caduca la anterior), no un índice filtrado.
    GRANT: miembros SELECT, INSERT, UPDATE y DELETE (la salida del club borra la fila; queda en el historial); historial SELECT e INSERT;
    propuestas SELECT, INSERT y UPDATE; fotos SELECT, INSERT y DELETE (la purga de las antiguas).
*/

SET NOCOUNT ON;
USE NV;
GO

IF OBJECT_ID('dbo.ClubMiembros', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.ClubMiembros (
        Empresa char(3) NOT NULL,
        Cliente varchar(10) NOT NULL,               -- el titular (una de sus fichas equivalentes)
        Nivel varchar(10) NOT NULL,                 -- Oro | Platino
        Desde datetime NOT NULL,                    -- desde cuándo tiene este nivel
        AprobadoPor varchar(50) NOT NULL,           -- quien dio el último visto bueno
        Excepcion bit NOT NULL CONSTRAINT DF_ClubMiembros_Excepcion DEFAULT (0),
        MotivoExcepcion nvarchar(500) NULL,
        PropuestaId int NULL,                       -- la propuesta aprobada (NULL en una excepción directa)
        Modificado datetime NOT NULL CONSTRAINT DF_ClubMiembros_Modificado DEFAULT (GETDATE()),
        CONSTRAINT PK_ClubMiembros PRIMARY KEY CLUSTERED (Empresa, Cliente),
        CONSTRAINT CK_ClubMiembros_Nivel CHECK (Nivel IN ('Oro', 'Platino')),
        CONSTRAINT CK_ClubMiembros_Excepcion CHECK (Excepcion = 0 OR MotivoExcepcion IS NOT NULL)
    );
    PRINT 'ClubMiembros: creada.';
END
ELSE
    PRINT 'ClubMiembros: ya existía (no se toca).';
GO

IF OBJECT_ID('dbo.ClubHistorial', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.ClubHistorial (
        Id int IDENTITY(1,1) NOT NULL,
        Empresa char(3) NOT NULL,
        Cliente varchar(10) NOT NULL,
        NivelAnterior varchar(10) NULL,             -- NULL = no era miembro
        NivelNuevo varchar(10) NULL,                -- NULL = sale del club
        Tipo varchar(15) NOT NULL,                  -- Alta | Subida | Bajada | Salida | Excepcion | Mantenida
        Fecha datetime NOT NULL,
        Usuario varchar(50) NOT NULL,
        Motivo nvarchar(500) NULL,
        PropuestaId int NULL,
        Excepcion bit NOT NULL CONSTRAINT DF_ClubHistorial_Excepcion DEFAULT (0),
        Compras12Meses decimal(18, 2) NULL,
        CONSTRAINT PK_ClubHistorial PRIMARY KEY CLUSTERED (Id)
    );
    PRINT 'ClubHistorial: creada.';
END
ELSE
    PRINT 'ClubHistorial: ya existía (no se toca).';
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_ClubHistorial_Cliente' AND object_id = OBJECT_ID('dbo.ClubHistorial'))
    CREATE INDEX IX_ClubHistorial_Cliente ON dbo.ClubHistorial (Empresa, Cliente, Fecha);
GO

IF OBJECT_ID('dbo.ClubPropuestas', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.ClubPropuestas (
        Id int IDENTITY(1,1) NOT NULL,
        Empresa char(3) NOT NULL,
        Cliente varchar(10) NOT NULL,
        Nombre nvarchar(100) NULL,
        Tipo varchar(10) NOT NULL,                  -- Alta | Subida | Bajada | Salida
        Causa varchar(15) NOT NULL,                 -- Compras | Impagados
        NivelActual varchar(10) NULL,
        NivelPropuesto varchar(10) NULL,            -- NULL = salir
        Revision varchar(15) NOT NULL,              -- Trimestral | CierreAnio
        Periodo char(7) NOT NULL,                   -- yyyy-MM de la revisión
        FotoId int NULL,
        Compras12Meses decimal(18, 2) NOT NULL,
        Minimo decimal(18, 2) NOT NULL,
        Impagados int NOT NULL,
        ImpagadosSinLiquidar int NOT NULL,
        Vendedor varchar(10) NULL,
        Aprobador varchar(10) NOT NULL,             -- Calle (Alberto) | Telefono (Manuel)
        Estado varchar(10) NOT NULL CONSTRAINT DF_ClubPropuestas_Estado DEFAULT ('Pendiente'),
        Creada datetime NOT NULL CONSTRAINT DF_ClubPropuestas_Creada DEFAULT (GETDATE()),
        ResueltaPor varchar(50) NULL,
        ResueltaEl datetime NULL,
        Motivo nvarchar(500) NULL,                  -- el del rechazo (obligatorio) o por qué caducó
        CONSTRAINT PK_ClubPropuestas PRIMARY KEY CLUSTERED (Id),
        CONSTRAINT CK_ClubPropuestas_Tipo CHECK (Tipo IN ('Alta', 'Subida', 'Bajada', 'Salida')),
        CONSTRAINT CK_ClubPropuestas_Causa CHECK (Causa IN ('Compras', 'Impagados')),
        CONSTRAINT CK_ClubPropuestas_Revision CHECK (Revision IN ('Trimestral', 'CierreAnio')),
        CONSTRAINT CK_ClubPropuestas_Aprobador CHECK (Aprobador IN ('Calle', 'Telefono')),
        CONSTRAINT CK_ClubPropuestas_Estado CHECK (Estado IN ('Pendiente', 'Aprobada', 'Rechazada', 'Caducada'))
    );
    PRINT 'ClubPropuestas: creada.';
END
ELSE
    PRINT 'ClubPropuestas: ya existía (no se toca).';
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_ClubPropuestas_Estado' AND object_id = OBJECT_ID('dbo.ClubPropuestas'))
    CREATE INDEX IX_ClubPropuestas_Estado ON dbo.ClubPropuestas (Empresa, Estado, Cliente);
GO

IF OBJECT_ID('dbo.ClubFotos', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.ClubFotos (
        Id int IDENTITY(1,1) NOT NULL,
        Empresa char(3) NOT NULL,
        Fecha datetime NOT NULL,                    -- cuándo se calculó
        Desde date NOT NULL,                        -- compras desde (incluido)
        Hasta date NOT NULL,                        -- hasta (excluido: el día del cálculo)
        Clientas int NOT NULL,
        Usuario varchar(50) NULL,
        CONSTRAINT PK_ClubFotos PRIMARY KEY CLUSTERED (Id)
    );
    PRINT 'ClubFotos: creada.';
END
ELSE
    PRINT 'ClubFotos: ya existía (no se toca).';
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_ClubFotos_Empresa' AND object_id = OBJECT_ID('dbo.ClubFotos'))
    CREATE INDEX IX_ClubFotos_Empresa ON dbo.ClubFotos (Empresa, Id);
GO

IF OBJECT_ID('dbo.ClubFotosClientas', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.ClubFotosClientas (
        FotoId int NOT NULL,
        Cliente varchar(10) NOT NULL,               -- el titular
        Fichas varchar(500) NULL,                   -- todas sus fichas, separadas por comas (el titular primero)
        Nombre nvarchar(100) NULL,
        Vendedor varchar(10) NULL,
        NombreVendedor nvarchar(50) NULL,
        EstadoVendedor smallint NULL,
        Aprobador varchar(10) NULL,                 -- Calle | Telefono
        Compras12Meses decimal(18, 2) NOT NULL,
        Impagados int NOT NULL,
        ImpagadosSinLiquidar int NOT NULL,
        ImpagadoMasAntiguo datetime NULL,           -- el sin liquidar más antiguo (de los meses del parámetro)
        CONSTRAINT PK_ClubFotosClientas PRIMARY KEY CLUSTERED (FotoId, Cliente),
        CONSTRAINT FK_ClubFotosClientas_Foto FOREIGN KEY (FotoId) REFERENCES dbo.ClubFotos (Id)
    );
    PRINT 'ClubFotosClientas: creada.';
END
ELSE
    PRINT 'ClubFotosClientas: ya existía (no se toca).';
GO

GRANT SELECT, INSERT, UPDATE, DELETE ON dbo.ClubMiembros TO [NUEVAVISION\RDS2016$];
GRANT SELECT, INSERT ON dbo.ClubHistorial TO [NUEVAVISION\RDS2016$];
GRANT SELECT, INSERT, UPDATE ON dbo.ClubPropuestas TO [NUEVAVISION\RDS2016$];
GRANT SELECT, INSERT, DELETE ON dbo.ClubFotos TO [NUEVAVISION\RDS2016$];
GRANT SELECT, INSERT, DELETE ON dbo.ClubFotosClientas TO [NUEVAVISION\RDS2016$];
GO

-- Comprobación
SELECT t.name AS Tabla, t.create_date AS Creada, (SELECT COUNT(*) FROM sys.columns c WHERE c.object_id = t.object_id) AS Columnas
FROM sys.tables t WHERE t.name IN ('ClubMiembros', 'ClubHistorial', 'ClubPropuestas', 'ClubFotos', 'ClubFotosClientas') ORDER BY t.name;
-- Los parámetros del club (sin filas = valores por defecto y el club APAGADO hasta que Carlos lo decida)
SELECT RTRIM(Clave) AS Clave, RTRIM(ISNULL(Valor, '')) AS Valor FROM ParametrosUsuario
WHERE Empresa = '1' AND Usuario = '(defecto)' AND Clave LIKE 'Club.%' ORDER BY Clave;
GO
