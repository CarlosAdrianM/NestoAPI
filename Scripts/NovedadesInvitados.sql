/*
    NestoAPI#936 (Carlos, 18/12/26): invitados a una sugerencia privada de Novedades. Doc: docs/claude/plataforma-avisos.md.

    Una sugerencia privada (NestoAPI#650) solo la ven quien la crea y Dirección / Informática. Con esta tabla se puede invitar a otros
    usuarios, al crearla o después: la ven, la comentan, se les puede mencionar y les llegan sus avisos.

    dbo.NovedadesInvitados: una fila por invitado. Clave y Aplicacion son las de los mencionables de Novedades («NUEVAVISION\usuario» en
    Nesto; el nombre de usuario en NestoApp). Al quitar a alguien se borra su fila. Si la sugerencia pasa a pública las filas se quedan,
    pero no cuentan (ya la ven todos); si vuelve a privada, vuelven a contar.
    La API la lee y escribe por SQL (fuera del EDMX) y comprueba que existe: SIN EL SCRIPT no hay ningún invitado, todo funciona como
    hoy y Nesto no enseña el selector (GET api/Novedades/Invitables devuelve una lista vacía).
    Se puede lanzar antes o después del deploy.

    Ejecutar en SSMS contra NV (NestoConnection), como sa (CREATE y GRANT). Idempotente: se puede volver a lanzar (dice «ya existía»).
    PRECAUCIÓN (#542, #294): nada de índices filtrados ni de columnas calculadas indexadas. Sin más índices que la clave: serán pocas filas.
    GRANT: SELECT, INSERT y DELETE a la cuenta con la que corre la API ([NUEVAVISION\RDS2016$]). Sin UPDATE: no se cambia ninguna fila.
*/

SET NOCOUNT ON;
USE NV;
GO

IF OBJECT_ID('dbo.NovedadesInvitados', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.NovedadesInvitados (
        NovedadId int NOT NULL CONSTRAINT FK_NovedadesInvitados_Novedades REFERENCES dbo.Novedades (Id) ON DELETE CASCADE,
        Clave nvarchar(128) NOT NULL,
        Nombre nvarchar(100) NULL,
        Aplicacion varchar(20) NULL,                         -- Nesto o NestoApp: por dónde le llegan los avisos
        InvitadoPor nvarchar(128) NULL,
        Fecha datetime NOT NULL CONSTRAINT DF_NovedadesInvitados_Fecha DEFAULT (GETDATE()),
        CONSTRAINT PK_NovedadesInvitados PRIMARY KEY CLUSTERED (NovedadId, Clave)
    );
    PRINT 'NovedadesInvitados: creada.';
END
ELSE
    PRINT 'NovedadesInvitados: ya existía (no se toca).';
GO

GRANT SELECT, INSERT, DELETE ON dbo.NovedadesInvitados TO [NUEVAVISION\RDS2016$];
GO
PRINT 'NovedadesInvitados: permisos SELECT, INSERT y DELETE dados.';
GO

-- Comprobación
SELECT name, create_date FROM sys.tables WHERE name = 'NovedadesInvitados';
