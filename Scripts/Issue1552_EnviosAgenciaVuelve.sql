/*
    Sugerencia 1552 (Aida, aprobada por Carlos el 02/12/26): un envío INCIDENTADO «vuelve».

    EnviosAgenciaVuelve: Logística sabe que la agencia nos trae de vuelta un envío incidentado (estado 3) antes de que la agencia lo
    ponga en devuelto (4). Lo marca desde la pestaña Incidentados de Agencias (POST api/EnviosAgencias/{id}/Vuelve) y sale ya en
    Agencias › Devueltos (GET api/EnviosAgencias/Devueltos?soloVuelven=true), con lo que se haya apuntado para cuando llegue
    (Reenviar o Abonar de NestoAPI#699, en EnviosAgenciaReenvios). Una fila por envío (Envio único): quién lo marcó y cuándo.
    Quitar la marca (DELETE api/EnviosAgencias/{id}/Vuelve) BORRA la fila; el rastro de las dos cosas queda en EnviosHistoria
    (Campo 'Vuelve', con quién y cuándo).

    Fuera del EDMX: la API la lee y escribe por SQL y comprueba que existe (OBJECT_ID). SIN EL SCRIPT, marcar o quitar la marca
    contesta 503 «falta lanzar el script», nadie sale marcado y soloVuelven=true se ignora (Devueltos lista todos los devueltos e
    incidentados, como siempre). Se puede lanzar antes o después del deploy (tras lanzarlo con la API arrancada, basta reciclar el
    app pool o esperar al siguiente deploy si ya se había preguntado).

    Ejecutar en SSMS contra NV como sa (CREATE y GRANT: el login nuevavision no puede). Idempotente: se puede lanzar dos veces.
    PRECAUCIÓN (#542, #294): nada de índices filtrados ni de columnas calculadas indexadas.
    Sin FK a EnviosAgencia a propósito (incidencia 1191: no bloquear el borrado de un envío por una tabla fuera del EDMX).
    GRANT: SELECT, INSERT y DELETE a la cuenta con la que corre la API ([NUEVAVISION\RDS2016$], ver feedback_scripts_sql_grants_por_bd).
*/

SET NOCOUNT ON;
USE NV;
GO

IF OBJECT_ID('dbo.EnviosAgenciaVuelve', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.EnviosAgenciaVuelve (
        Envio int NOT NULL,                                 -- EnviosAgencia.Numero del incidentado
        Fecha datetime NOT NULL CONSTRAINT DF_EnviosAgenciaVuelve_Fecha DEFAULT (GETDATE()),
        Usuario varchar(50) NOT NULL,                       -- quién lo marcó
        CONSTRAINT PK_EnviosAgenciaVuelve PRIMARY KEY CLUSTERED (Envio)
    );
    PRINT 'EnviosAgenciaVuelve: creada.';
END
ELSE
    PRINT 'EnviosAgenciaVuelve: ya existía.';
GO

GRANT SELECT, INSERT, DELETE ON dbo.EnviosAgenciaVuelve TO [NUEVAVISION\RDS2016$];
GO

-- Comprobación
SELECT COLUMN_NAME, DATA_TYPE, CHARACTER_MAXIMUM_LENGTH, IS_NULLABLE
FROM INFORMATION_SCHEMA.COLUMNS
WHERE TABLE_NAME = 'EnviosAgenciaVuelve'
ORDER BY ORDINAL_POSITION;
GO

/*
    Consultas útiles:

    -- Incidentados marcados «vuelve» con lo apuntado para cuando lleguen:
    SELECT v.Envio, e.Agencia, e.Estado, e.Pedido, e.Cliente, v.Usuario AS MarcadoPor, v.Fecha AS MarcadoEl,
           ISNULL(r.Decision, 'SinDecidir') AS Decision, r.EnvioNuevo, r.Usuario AS DecididoPor, r.Fecha AS DecididoEl,
           h.Fecha AS HaVueltoEl
    FROM dbo.EnviosAgenciaVuelve v
    JOIN dbo.EnviosAgencia e ON e.Numero = v.Envio
    LEFT JOIN dbo.EnviosAgenciaReenvios r ON r.EnvioOrigen = v.Envio
    LEFT JOIN dbo.EnviosAgenciaHaVuelto h ON h.Envio = v.Envio
    ORDER BY v.Fecha DESC;

    -- El rastro (marcas y marcas quitadas):
    SELECT NumeroEnvio, ValorAnterior, Observaciones, Usuario, FechaModificacion
    FROM dbo.EnviosHistoria WHERE Campo = 'Vuelve' ORDER BY FechaModificacion DESC;
*/
