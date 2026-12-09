/*
    NestoAPI#914 (encuestas a clientes, corte E2, Carlos 09/12/26): las tablas del ENVÍO y de las RESPUESTAS.

    Lanzar este script NO manda nada a nadie: el envío a clientes lo hace el job «calidad-encuestas-envio» (laborables a las 10:15) y solo
    con la fila de ParametrosUsuario «(defecto)» Calidad.EncuestasEnvio = «1», que NO crea este script (nace apagado). Con las tablas se
    pueden hacer ensayos de verdad (POST api/Calidad/Encuestas/Ensayo a una dirección @nuevavision.es): su enlace funciona y se puede
    contestar y comentar; los ensayos van con Ensayo = 1 y no cuentan en nada.

      dbo.CalidadEncuestasEnvios      una fila por encuesta MANDADA (o ensayada): la encuesta decidida (dbo.CalidadEncuestas.Id; NULL en los
                                      ensayos), cliente, contacto, evento (Tema, Origen, Pedido), el vendedor al que se cuenta (el de la
                                      pregunta en el tema Vendedor; si no, el de la ficha) y el de la ficha al mandarla, canal (Correo/Push),
                                      a qué dirección fue, la pregunta tal cual, la HUELLA del enlace (SHA-256 del identificador: el enlace no
                                      se guarda, así que con la tabla no se puede fabricar uno), cuándo se mandó, cuándo caduca (30 días) y,
                                      si no se pudo entregar, el error.
      dbo.CalidadEncuestasRespuestas  como mucho una por envío: la nota (1 Mal, 2 Regular, 3 Bien, 4 Excelente), el comentario opcional,
                                      cuándo contestó y cuándo cambió por última vez, cuántas veces cambió de nota y si es DUDOSA (cambió en
                                      menos de 30 s: un antivirus de correo que abre todos los botones; no cuenta como contestada).

    «Contestada» para el gobernador (el intervalo de 60/30 días y el freno de 4 sin contestar) = respuesta no dudosa de un envío que no es
    ensayo. Sin estas tablas, como en E1.

    Fuera del EDMX. Sin el script la API funciona igual: el job no manda nada (aunque esté encendido; ELMAH lo dice), el ensayo se manda con
    un enlace que no vale y GET api/Calidad/Encuestas/Resultados lo avisa.

    Ejecutar en SSMS contra NV como sa (CREATE y GRANT). Idempotente: se puede lanzar dos veces (si una tabla ya existe, no se toca).
    ANTES: Scripts/Issue914e_CalidadEncuestas.sql (lanzado el 27/11).
    PRECAUCIÓN (#542, #294): nada de índices filtrados ni de columnas calculadas indexadas.
    GRANT: SELECT, INSERT y UPDATE (marcar el error de un envío; cambiar la nota y el comentario). Sin DELETE.
*/

SET NOCOUNT ON;
USE NV;
GO

IF OBJECT_ID('dbo.CalidadEncuestasEnvios', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.CalidadEncuestasEnvios (
        Id int IDENTITY(1,1) NOT NULL,
        EncuestaId int NULL,                        -- dbo.CalidadEncuestas.Id (NULL en los ensayos)
        Empresa char(3) NOT NULL,
        Cliente varchar(10) NOT NULL,
        Contacto varchar(3) NOT NULL,
        Tema varchar(30) NOT NULL,
        Origen varchar(50) NOT NULL,                -- el evento que la disparó (EntregaPedido, VendedorCambioFicha, …)
        Pedido int NULL,
        Vendedor varchar(10) NULL,                  -- al que se le cuenta en los resultados
        VendedorFicha varchar(10) NULL,             -- el de la ficha al mandarla
        Canal varchar(10) NOT NULL,                 -- Correo | Push
        Destino varchar(255) NULL,                  -- la dirección (por correo)
        Pregunta nvarchar(300) NOT NULL,
        Huella char(64) NOT NULL,                   -- SHA-256 del identificador del enlace (el enlace NO se guarda)
        EnviadaEl datetime NOT NULL,
        Caduca datetime NOT NULL,
        Ensayo bit NOT NULL CONSTRAINT DF_CalidadEncuestasEnvios_Ensayo DEFAULT (0),
        Usuario varchar(50) NULL,
        Error nvarchar(400) NULL,                   -- no se pudo entregar (no cuenta como enviada)
        Creado datetime NOT NULL CONSTRAINT DF_CalidadEncuestasEnvios_Creado DEFAULT (GETDATE()),
        CONSTRAINT PK_CalidadEncuestasEnvios PRIMARY KEY CLUSTERED (Id),
        CONSTRAINT UQ_CalidadEncuestasEnvios_Huella UNIQUE (Huella),
        CONSTRAINT CK_CalidadEncuestasEnvios_Canal CHECK (Canal IN ('Correo', 'Push'))
    );
    PRINT 'CalidadEncuestasEnvios: creada.';
END
ELSE
    PRINT 'CalidadEncuestasEnvios: ya existía (no se toca).';
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_CalidadEncuestasEnvios_Encuesta' AND object_id = OBJECT_ID('dbo.CalidadEncuestasEnvios'))
    CREATE INDEX IX_CalidadEncuestasEnvios_Encuesta ON dbo.CalidadEncuestasEnvios (EncuestaId);
GO
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_CalidadEncuestasEnvios_Fecha' AND object_id = OBJECT_ID('dbo.CalidadEncuestasEnvios'))
    CREATE INDEX IX_CalidadEncuestasEnvios_Fecha ON dbo.CalidadEncuestasEnvios (Empresa, EnviadaEl);
GO

IF OBJECT_ID('dbo.CalidadEncuestasRespuestas', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.CalidadEncuestasRespuestas (
        Id int IDENTITY(1,1) NOT NULL,
        EnvioId int NOT NULL,
        Nota tinyint NOT NULL,                      -- 1 Mal | 2 Regular | 3 Bien | 4 Excelente
        Comentario nvarchar(1000) NULL,
        RespondidaEl datetime NOT NULL,             -- la primera vez
        ModificadaEl datetime NOT NULL,             -- el último cambio de nota
        ComentadaEl datetime NULL,
        CambiosNota int NOT NULL CONSTRAINT DF_CalidadEncuestasRespuestas_Cambios DEFAULT (0),
        Dudosa bit NOT NULL CONSTRAINT DF_CalidadEncuestasRespuestas_Dudosa DEFAULT (0),
        CONSTRAINT PK_CalidadEncuestasRespuestas PRIMARY KEY CLUSTERED (Id),
        CONSTRAINT UQ_CalidadEncuestasRespuestas_Envio UNIQUE (EnvioId),
        CONSTRAINT FK_CalidadEncuestasRespuestas_Envio FOREIGN KEY (EnvioId) REFERENCES dbo.CalidadEncuestasEnvios (Id),
        CONSTRAINT CK_CalidadEncuestasRespuestas_Nota CHECK (Nota IN (1, 2, 3, 4))
    );
    PRINT 'CalidadEncuestasRespuestas: creada.';
END
ELSE
    PRINT 'CalidadEncuestasRespuestas: ya existía (no se toca).';
GO

GRANT SELECT, INSERT, UPDATE ON dbo.CalidadEncuestasEnvios TO [NUEVAVISION\RDS2016$];
GRANT SELECT, INSERT, UPDATE ON dbo.CalidadEncuestasRespuestas TO [NUEVAVISION\RDS2016$];
GO

-- Comprobación
SELECT t.name AS Tabla, t.create_date AS Creada, (SELECT COUNT(*) FROM sys.columns c WHERE c.object_id = t.object_id) AS Columnas
FROM sys.tables t WHERE t.name IN ('CalidadEncuestasEnvios', 'CalidadEncuestasRespuestas') ORDER BY t.name;
-- El interruptor (debe NO existir o valer distinto de «1» hasta que Carlos lo decida)
SELECT RTRIM(Clave) AS Clave, RTRIM(ISNULL(Valor, '')) AS Valor FROM ParametrosUsuario
WHERE Empresa = '1' AND Usuario = '(defecto)' AND Clave IN ('Calidad.EncuestasEnvio', 'Calidad.EncuestasEnvioPush');
GO
