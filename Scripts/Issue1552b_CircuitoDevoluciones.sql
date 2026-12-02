/*
    Circuito completo de devoluciones (Carlos 02/12/26; sigue a la sugerencia 1552 y a NestoAPI#699/#870).

    1. dbo.EnviosAgenciaAbonos: la constancia de que un envío «para abonar» YA está abonado (o de que no procede). Hasta hoy, en
       Agencias › Devueltos un «Abonar» se daba por resuelto en cuanto la caja volvía, se hubiera hecho la rectificativa o no.
       Ahora «Abonar» solo está resuelto cuando hay fila aquí:
         - Tipo 'Circuito': la rectificativa la hizo POST api/EnviosAgencias/{id}/Abono (escaneando lo que ha vuelto), por el mismo
           camino que Copiar factura. Una fila por rectificativa (un envío con líneas de dos facturas tiene dos).
         - Tipo 'Manual': se abonó por fuera (POST api/EnviosAgencias/{id}/AbonoHecho con la rectificativa, que tiene que existir).
         - Tipo 'NoProcede': no procede abonar (POST api/EnviosAgencias/{id}/NoProcedeAbonar, con su motivo).
       Cada fila deja además una línea en EnviosHistoria (Campo 'Abono').

    2. dbo.EnviosAgenciaReenvios (la de #699), dos retoques para poder CAMBIAR lo decidido mientras la caja no ha vuelto
       (POST/PUT api/EnviosAgencias/{id}/CambiarDecision) y para cerrar un «Abonar» que la agencia acaba entregando:
         - GRANT DELETE: volver a «SinDecidir» es borrar la fila (el rastro queda en EnviosHistoria, Campo 'Decision').
         - El CHECK CK_EnviosAgenciaReenvios_EnvioNuevo admite 'EntregadoPorLaAgencia' SIN reenvío anulado (EnvioAnulado NULL): es lo
           que queda cuando la agencia entrega un envío que se había dado por devuelto para abonar (o con la devolución a origen
           solicitada y sin decidir).

    Fuera del EDMX: la API lo lee y escribe por SQL y comprueba que EnviosAgenciaAbonos existe (OBJECT_ID). SIN EL SCRIPT, todo como
    hoy: «Abonar» se resuelve al volver la caja, Devueltos no trae abonos, y AbonoHecho, NoProcedeAbonar, Abono (no el GET de líneas)
    y CambiarDecision contestan 503 SIN_SCRIPT; si la agencia entrega un «Abonar», solo se quita la marca «vuelve» y se avisa.
    Se puede lanzar antes o después del deploy (tras lanzarlo con la API arrancada, basta reciclar el app pool si ya se había
    preguntado: la existencia de la tabla se guarda en memoria cuando ya existe).

    Ejecutar en SSMS contra NV como sa (CREATE, ALTER y GRANT: el login nuevavision no puede). Idempotente: se puede lanzar dos veces.
    PRECAUCIÓN (#542, #294): nada de índices filtrados ni de columnas calculadas indexadas.
    Sin FK a EnviosAgencia a propósito (incidencia 1191: no bloquear el borrado de un envío por una tabla fuera del EDMX).
    GRANT: a la cuenta con la que corre la API ([NUEVAVISION\RDS2016$], ver feedback_scripts_sql_grants_por_bd).
*/

SET NOCOUNT ON;
USE NV;
GO

IF OBJECT_ID('dbo.EnviosAgenciaAbonos', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.EnviosAgenciaAbonos (
        Id int IDENTITY(1,1) NOT NULL,
        Envio int NOT NULL,                                 -- EnviosAgencia.Numero del devuelto / incidentado
        Tipo varchar(20) NOT NULL,                          -- 'Circuito' | 'Manual' | 'NoProcede'
        Empresa varchar(3) NULL,                            -- la de la rectificativa
        PedidoAbono int NULL,                               -- el pedido de abono que crea Copiar factura
        FacturaAbono varchar(20) NULL,                      -- la rectificativa (NULL si el pedido de abono no llegó a facturarse)
        FacturaOriginal varchar(20) NULL,                   -- la factura que se abona
        Parcial bit NOT NULL CONSTRAINT DF_EnviosAgenciaAbonos_Parcial DEFAULT (0),
        Unidades decimal(12, 2) NULL,
        Importe decimal(14, 2) NULL,                        -- base imponible abonada, en positivo
        Motivo nvarchar(255) NULL,
        Usuario varchar(50) NOT NULL,
        Fecha datetime NOT NULL CONSTRAINT DF_EnviosAgenciaAbonos_Fecha DEFAULT (GETDATE()),
        CONSTRAINT PK_EnviosAgenciaAbonos PRIMARY KEY CLUSTERED (Id),
        CONSTRAINT CK_EnviosAgenciaAbonos_Tipo CHECK (Tipo IN ('Circuito', 'Manual', 'NoProcede'))
    );
    PRINT 'EnviosAgenciaAbonos: creada.';
END
ELSE
    PRINT 'EnviosAgenciaAbonos: ya existía.';
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_EnviosAgenciaAbonos_Envio' AND object_id = OBJECT_ID('dbo.EnviosAgenciaAbonos'))
BEGIN
    CREATE NONCLUSTERED INDEX IX_EnviosAgenciaAbonos_Envio ON dbo.EnviosAgenciaAbonos (Envio);
    PRINT 'IX_EnviosAgenciaAbonos_Envio: creado.';
END
GO

GRANT SELECT, INSERT ON dbo.EnviosAgenciaAbonos TO [NUEVAVISION\RDS2016$];
GO

-- EnviosAgenciaReenvios: volver a «SinDecidir» borra la fila.
GRANT DELETE ON dbo.EnviosAgenciaReenvios TO [NUEVAVISION\RDS2016$];
GO

-- EntregadoPorLaAgencia sin reenvío anulado (la agencia entregó un «Abonar» o un «vuelve» sin decidir).
IF EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_EnviosAgenciaReenvios_EnvioNuevo'
           AND parent_object_id = OBJECT_ID('dbo.EnviosAgenciaReenvios')
           AND definition LIKE '%EnvioAnulado%IS NOT NULL%')
BEGIN
    ALTER TABLE dbo.EnviosAgenciaReenvios DROP CONSTRAINT CK_EnviosAgenciaReenvios_EnvioNuevo;
    ALTER TABLE dbo.EnviosAgenciaReenvios WITH CHECK ADD CONSTRAINT CK_EnviosAgenciaReenvios_EnvioNuevo CHECK (
           (Decision = 'Reenviar' AND EnvioNuevo IS NOT NULL)
        OR (Decision = 'Abonar' AND EnvioNuevo IS NULL)
        OR (Decision = 'EntregadoPorLaAgencia' AND EnvioNuevo IS NULL));
    PRINT 'CK_EnviosAgenciaReenvios_EnvioNuevo: EntregadoPorLaAgencia ya no exige EnvioAnulado.';
END
ELSE
    PRINT 'CK_EnviosAgenciaReenvios_EnvioNuevo: ya estaba al día (o no existe).';
GO

-- Comprobación
SELECT COLUMN_NAME, DATA_TYPE, CHARACTER_MAXIMUM_LENGTH, IS_NULLABLE
FROM INFORMATION_SCHEMA.COLUMNS
WHERE TABLE_NAME = 'EnviosAgenciaAbonos'
ORDER BY ORDINAL_POSITION;

SELECT name, definition FROM sys.check_constraints WHERE parent_object_id = OBJECT_ID('dbo.EnviosAgenciaReenvios');
GO

/*
    Consultas útiles:

    -- Los «Abonar» que siguen sin abonar (lo que Devueltos enseña como pendiente):
    SELECT r.EnvioOrigen, r.Usuario AS DecididoPor, r.Fecha AS DecididoEl, h.Fecha AS HaVueltoEl, e.Pedido, e.Cliente
    FROM dbo.EnviosAgenciaReenvios r
    JOIN dbo.EnviosAgencia e ON e.Numero = r.EnvioOrigen
    LEFT JOIN dbo.EnviosAgenciaHaVuelto h ON h.Envio = r.EnvioOrigen
    WHERE r.Decision = 'Abonar' AND NOT EXISTS (SELECT 1 FROM dbo.EnviosAgenciaAbonos a WHERE a.Envio = r.EnvioOrigen)
    ORDER BY r.Fecha;

    -- Los abonos apuntados:
    SELECT * FROM dbo.EnviosAgenciaAbonos ORDER BY Fecha DESC;

    -- El rastro de los cambios de decisión:
    SELECT NumeroEnvio, ValorAnterior, Observaciones, Usuario, FechaModificacion
    FROM dbo.EnviosHistoria WHERE Campo = 'Decision' ORDER BY FechaModificacion DESC;
*/
