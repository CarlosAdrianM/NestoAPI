/*
    Avisos al cliente de envíos retrasados, EN SOMBRA (Carlos 18/12/26; propuesta en Documentos, «Propuesta avisos de retraso de envíos.md»).

    Cada día laborable a las 11:20 (job «agencias-avisos-retraso-sombra») la API decide a quién se HABRÍA avisado de que su envío va con
    retraso (3 días laborables sin entregar desde la salida; 5 en Baleares y Canarias) y con qué texto, y lo apunta aquí. NO se manda nada
    a nadie: ni correo, ni push, ni campana. Esta tabla es lo ÚNICO que escribe.

    dbo.EnviosAgenciaAvisosRetrasoSombra: una fila por envío (Envio = EnviosAgencia.Numero, clave): un envío se avisa una sola vez.
    La API la lee y escribe por SQL (fuera del EDMX) y comprueba que existe: SIN EL SCRIPT el job calcula igual y deja una línea en ELMAH
    («[Avisos de retraso en sombra] Falta el script…», una vez al día), el GET sale vacío con TablaDisponible = false y nada más cambia.
    Se puede lanzar antes o después del deploy.

    Ejecutar en SSMS contra NV como sa (CREATE y GRANT). Idempotente: se puede lanzar dos veces (marca «ya existía»).
    PRECAUCIÓN (#542, #294): nada de índices filtrados ni de columnas calculadas indexadas.
    Sin FK a EnviosAgencia a propósito (incidencia 1191: no bloquear el borrado de un envío por una tabla fuera del EDMX).
    GRANT: SELECT e INSERT a la cuenta con la que corre la API ([NUEVAVISION\RDS2016$], ver feedback_scripts_sql_grants_por_bd).
    Sin UPDATE ni DELETE: lo apuntado no se cambia.

    El interruptor (no hace falta crearlo): ParametrosUsuario empresa '1', usuario «(defecto)», clave Agencias.AvisoRetrasoCliente.
    Sin fila = Sombra. «Apagado» = el job no hace nada. «Encendido» todavía NO manda: funciona como Sombra y el GET lo dice.
*/

SET NOCOUNT ON;
USE NV;
GO

IF OBJECT_ID('dbo.EnviosAgenciaAvisosRetrasoSombra', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.EnviosAgenciaAvisosRetrasoSombra (
        Envio int NOT NULL,                                  -- EnviosAgencia.Numero
        Fecha date NOT NULL,                                 -- el día en que se habría avisado
        Empresa char(3) NULL,
        Pedido int NULL,
        Cliente varchar(10) NULL,
        Contacto varchar(3) NULL,
        Nombre nvarchar(100) NULL,
        Agencia int NOT NULL,
        NombreAgencia nvarchar(50) NULL,
        FechaSalida datetime NULL,                           -- EnviosAgencia.Fecha
        DiasLaborables int NOT NULL,                         -- laborables desde la salida hasta el día del aviso
        Umbral int NOT NULL,                                 -- los que pedía la regla (3, o 5 en las islas)
        Para nvarchar(255) NULL,                             -- el correo del envío
        ResponderA nvarchar(255) NULL,                       -- el del vendedor (las respuestas irían a él)
        Vendedor varchar(10) NULL,
        TiendaOnline bit NOT NULL CONSTRAINT DF_EnviosAgenciaAvisosRetrasoSombra_TiendaOnline DEFAULT (0),   -- cliente 31517 (sin decidir)
        DetalleEstado nvarchar(255) NULL,                    -- lo último que dijo la agencia
        Enlace nvarchar(500) NULL,                           -- seguimiento de la agencia
        Asunto nvarchar(200) NULL,
        Html nvarchar(max) NULL,                             -- el correo tal cual habría salido
        FechaCalculo datetime NOT NULL CONSTRAINT DF_EnviosAgenciaAvisosRetrasoSombra_FechaCalculo DEFAULT (GETDATE()),
        Usuario varchar(50) NOT NULL,                        -- «Sistema (avisos de retraso)» o quien lo calculó a mano
        CONSTRAINT PK_EnviosAgenciaAvisosRetrasoSombra PRIMARY KEY CLUSTERED (Envio)
    );
    CREATE NONCLUSTERED INDEX IX_EnviosAgenciaAvisosRetrasoSombra_Fecha ON dbo.EnviosAgenciaAvisosRetrasoSombra (Fecha, Agencia);
    PRINT 'EnviosAgenciaAvisosRetrasoSombra: creada.';
END
ELSE
    PRINT 'EnviosAgenciaAvisosRetrasoSombra: ya existía (no se toca).';
GO

GRANT SELECT, INSERT ON dbo.EnviosAgenciaAvisosRetrasoSombra TO [NUEVAVISION\RDS2016$];
GO
PRINT 'EnviosAgenciaAvisosRetrasoSombra: permisos SELECT e INSERT dados.';
GO
