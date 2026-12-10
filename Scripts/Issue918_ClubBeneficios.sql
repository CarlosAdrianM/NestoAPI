/*
    NestoAPI#918 (club de clientas Oro y Platino, Carlos 10/12/26): EL REGISTRO ÚNICO de los beneficios que da el club.
    «Necesitamos registrar todos los beneficios que pongamos en el club. Si no sabemos lo que damos, no sabemos si merece la pena darlo.»

      dbo.ClubBeneficios   una fila por beneficio disfrutado: ficha y titular, el nivel que tenía EN ESE MOMENTO (texto libre), la clave del
                           beneficio (catálogo en código, ClavesBeneficioClub), fecha, lo que se ahorra la clienta en euros SIN IVA (NULL si no
                           tiene valor en euros), el coste para la empresa si es distinto y se conoce (NULL si no; NUNCA sale hacia la app ni
                           hacia los vendedores), detalle para la clienta, origen (Automatico/Manual), referencia (pedido, inscripción, nota…),
                           quién, y la anulación (no se borra: se anula con motivo).

    Válida para CUALQUIER nivel y CUALQUIER beneficio futuro sin tocar el esquema (Carlos 10/12/26): Nivel y Clave son texto SIN CHECK y no hay
    columnas, índices ni lógica por nivel; el catálogo de claves vive en el código.

    Idempotencia SIN índice filtrado (#542, #294): ReferenciaUnica = la referencia si la hay; si no, «#» + un GUID. Índice ÚNICO por
    Empresa + Clave + ReferenciaUnica. Al anular, ReferenciaUnica pasa a «…#A<Id>» y la referencia queda libre para volver a apuntarla.

    Los portes de la tienda online NO se guardan aquí: siguen saliendo de sus líneas «GASTOS DE TRANSPORTE - CLUB …». Unos portes apuntados aquí
    con el número de un pedido que ya lleva esa línea no se cuentan dos veces.

    Lanzar este script no enciende nada (el club sigue detrás de Club.Activo). Sin el script la API funciona igual: «Mi club» solo enseña los
    portes de la tienda, el apunte a mano y los listados dan 503 y los enganches automáticos no hacen nada (ELMAH una sola vez).

    Orden: DESPUÉS de Scripts/Issue918_ClubOroPlatino.sql (no depende de sus tablas, pero sin aquellas no hay socias a las que apuntar nada).
    Ejecutar en SSMS contra NV como sa (CREATE y GRANT). Idempotente: si la tabla ya existe con la forma de este script, no se toca; si existe
    SIN la columna ReferenciaUnica (la marca de este script), se para con un error en vez de dar por buena otra tabla.
    GRANT: SELECT, INSERT y UPDATE (la anulación). Sin DELETE: no se borra nada.
*/

SET NOCOUNT ON;
USE NV;
GO

IF OBJECT_ID('dbo.ClubBeneficios', 'U') IS NOT NULL AND COL_LENGTH('dbo.ClubBeneficios', 'ReferenciaUnica') IS NULL
BEGIN
    RAISERROR('dbo.ClubBeneficios ya existe pero SIN la columna ReferenciaUnica: no es la de NestoAPI#918 (10/12/26). Revísela antes de seguir.', 16, 1);
    SET NOEXEC ON;
END
GO

IF OBJECT_ID('dbo.ClubBeneficios', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.ClubBeneficios (
        Id int IDENTITY(1,1) NOT NULL,
        Empresa char(3) NOT NULL,
        Cliente varchar(10) NOT NULL,               -- la ficha a la que se dio
        Titular varchar(10) NOT NULL,               -- la titular del club en ese momento (una de sus fichas equivalentes)
        Nivel varchar(20) NOT NULL,                 -- el nivel vigente al apuntarlo, en texto libre (hoy Oro | Platino; SIN CHECK)
        Clave varchar(30) NOT NULL,                 -- el beneficio (catálogo en código; SIN CHECK)
        Fecha datetime NOT NULL,                    -- cuándo lo disfrutó
        Importe decimal(18, 2) NULL,                -- lo que se ahorra la clienta, en euros SIN IVA; NULL = sin valor en euros
        Coste decimal(18, 2) NULL,                  -- coste para la empresa si es distinto y se conoce (solo Dirección e Informática)
        Detalle nvarchar(200) NOT NULL,             -- texto corto para la clienta
        Origen varchar(10) NOT NULL,                -- Automatico | Manual
        Referencia varchar(50) NULL,                -- pedido, línea, inscripción, nota… (idempotencia)
        ReferenciaUnica varchar(80) NOT NULL,       -- Referencia, o «#guid» sin ella; «…#A<Id>» al anular
        Pedido int NULL,                            -- el pedido, si lo hay (para no contar dos veces los portes de la tienda)
        Usuario varchar(50) NOT NULL,
        Creado datetime NOT NULL CONSTRAINT DF_ClubBeneficios_Creado DEFAULT (GETDATE()),
        Anulado bit NOT NULL CONSTRAINT DF_ClubBeneficios_Anulado DEFAULT (0),
        MotivoAnulacion nvarchar(300) NULL,
        AnuladoPor varchar(50) NULL,
        AnuladoEl datetime NULL,
        CONSTRAINT PK_ClubBeneficios PRIMARY KEY CLUSTERED (Id),
        CONSTRAINT CK_ClubBeneficios_Origen CHECK (Origen IN ('Automatico', 'Manual')),
        CONSTRAINT CK_ClubBeneficios_Importe CHECK (Importe IS NULL OR Importe >= 0),
        CONSTRAINT CK_ClubBeneficios_Coste CHECK (Coste IS NULL OR Coste >= 0),
        CONSTRAINT CK_ClubBeneficios_Anulado CHECK (Anulado = 0 OR MotivoAnulacion IS NOT NULL)
    );
    PRINT 'ClubBeneficios: creada.';
END
ELSE
    PRINT 'ClubBeneficios: ya existía (no se toca).';
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'UX_ClubBeneficios_Referencia' AND object_id = OBJECT_ID('dbo.ClubBeneficios'))
    CREATE UNIQUE INDEX UX_ClubBeneficios_Referencia ON dbo.ClubBeneficios (Empresa, Clave, ReferenciaUnica);
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_ClubBeneficios_Titular' AND object_id = OBJECT_ID('dbo.ClubBeneficios'))
    CREATE INDEX IX_ClubBeneficios_Titular ON dbo.ClubBeneficios (Empresa, Titular, Fecha);
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_ClubBeneficios_Cliente' AND object_id = OBJECT_ID('dbo.ClubBeneficios'))
    CREATE INDEX IX_ClubBeneficios_Cliente ON dbo.ClubBeneficios (Empresa, Cliente, Fecha);
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_ClubBeneficios_Fecha' AND object_id = OBJECT_ID('dbo.ClubBeneficios'))
    CREATE INDEX IX_ClubBeneficios_Fecha ON dbo.ClubBeneficios (Empresa, Fecha);
GO

GRANT SELECT, INSERT, UPDATE ON dbo.ClubBeneficios TO [NUEVAVISION\RDS2016$];
GO

SET NOEXEC OFF;
GO

-- Comprobación: la marca de este script es la columna ReferenciaUnica y el índice único UX_ClubBeneficios_Referencia
SELECT t.name AS Tabla, t.create_date AS Creada,
       (SELECT COUNT(*) FROM sys.columns c WHERE c.object_id = t.object_id) AS Columnas,
       CASE WHEN COL_LENGTH('dbo.ClubBeneficios', 'ReferenciaUnica') IS NULL THEN 'NO' ELSE 'SÍ' END AS ConReferenciaUnica,
       (SELECT COUNT(*) FROM sys.indexes i WHERE i.object_id = t.object_id AND i.name = 'UX_ClubBeneficios_Referencia' AND i.is_unique = 1) AS IndiceUnico
FROM sys.tables t WHERE t.name = 'ClubBeneficios';
GO
