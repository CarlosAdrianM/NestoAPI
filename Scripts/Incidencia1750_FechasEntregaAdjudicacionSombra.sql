/*
    Incidencia 1750 (Lidia; Carlos 22/12/26), corte 1: la adjudicación por antigüedad en la fecha de entrega, EN SOMBRA.

    Cada vez que el motor de fechas (#606) calcula la fecha de un pedido GRABADO (plantilla al modificarlo, correo, «Dónde está lo que falta»,
    promesa en riesgo…), con el interruptor en Sombra (o Encendido) reparte también lo de fuera de Algete (tiendas, de camino, compras) por
    antigüedad, como el picking, y si el reparto no coincide con el de antes («disponible de todas las sedes», que resta lo pendiente de TODOS
    sin orden) apunta aquí la diferencia y las dos fechas. Por Hangfire, nunca en la petición. Esta tabla es lo ÚNICO que escribe.

    dbo.FechasEntregaAdjudicacionSombra: una fila por pedido, día y diferencia (Huella = SHA-256 de lo que cambia): la misma diferencia del
    mismo pedido se apunta una vez al día aunque se calcule cien veces. La API la lee y escribe por SQL (fuera del EDMX) y comprueba que
    existe: SIN EL SCRIPT se calcula igual, no se apunta nada, ELMAH lo dice una vez al día («[Adjudicación por antigüedad en sombra] Falta el
    script…») y el GET api/PedidosVenta/FechasEntrega/AdjudicacionSombra sale vacío con TablaDisponible = false. Se puede lanzar antes o
    después del deploy.

    Ejecutar en SSMS contra NV como sa (CREATE y GRANT). Idempotente: se puede lanzar dos veces (marca «ya existía»).
    PRECAUCIÓN (#542, #294): nada de índices filtrados ni de columnas calculadas indexadas.
    Sin FK a CabPedidoVta a propósito (no bloquear el borrado de un pedido por una tabla fuera del EDMX).
    GRANT: SELECT e INSERT a la cuenta con la que corre la API ([NUEVAVISION\RDS2016$], ver feedback_scripts_sql_grants_por_bd).
    Sin UPDATE ni DELETE: lo apuntado no se cambia.

    El interruptor (no hace falta crearlo): ParametrosUsuario empresa '1', usuario «(defecto)», clave FechasEntrega.AdjudicacionPorAntiguedad.
    Sin fila = Sombra (el usuario ve lo de antes y se apunta la diferencia). «Apagado» = ni se calcula ni se apunta. «Encendido» = la fecha sale
    por antigüedad y se sigue apuntando la diferencia con la de antes.
*/

SET NOCOUNT ON;
USE NV;
GO

IF OBJECT_ID('dbo.FechasEntregaAdjudicacionSombra', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.FechasEntregaAdjudicacionSombra (
        Id bigint IDENTITY(1,1) NOT NULL,
        Fecha date NOT NULL,                                 -- el día del cálculo
        Empresa char(3) NOT NULL,
        Pedido int NOT NULL,
        Modo varchar(20) NOT NULL,                           -- «Sombra» o «Encendido»: cuál vio el usuario
        QuienEspera nvarchar(255) NULL,                      -- de dónde viene el cálculo
        FechaAntes date NULL,                                -- fecha de entrega a la agencia con la regla de antes
        FechaNueva date NULL,                                -- con la adjudicación por antigüedad
        CambiaFecha bit NOT NULL CONSTRAINT DF_FechasEntregaAdjudicacionSombra_CambiaFecha DEFAULT (0),
        Productos nvarchar(500) NULL,                        -- los que cambian, separados por comas
        Diferencias nvarchar(max) NULL,                      -- «X x1: tiendas 0 → REI 1, sin fecha 1 → 0», una línea por línea del pedido
        RepartoAntes nvarchar(max) NULL,
        RepartoNuevo nvarchar(max) NULL,
        MotivoAntes nvarchar(1000) NULL,
        MotivoNuevo nvarchar(1000) NULL,
        Huella char(64) NOT NULL,                            -- SHA-256 de Diferencias
        FechaCalculo datetime NOT NULL CONSTRAINT DF_FechasEntregaAdjudicacionSombra_FechaCalculo DEFAULT (GETDATE()),
        CONSTRAINT PK_FechasEntregaAdjudicacionSombra PRIMARY KEY CLUSTERED (Id)
    );
    CREATE NONCLUSTERED INDEX IX_FechasEntregaAdjudicacionSombra_Pedido ON dbo.FechasEntregaAdjudicacionSombra (Empresa, Pedido, Fecha, Huella);
    CREATE NONCLUSTERED INDEX IX_FechasEntregaAdjudicacionSombra_Fecha ON dbo.FechasEntregaAdjudicacionSombra (Fecha);
    PRINT 'FechasEntregaAdjudicacionSombra: creada.';
END
ELSE
    PRINT 'FechasEntregaAdjudicacionSombra: ya existía (no se toca).';
GO

GRANT SELECT, INSERT ON dbo.FechasEntregaAdjudicacionSombra TO [NUEVAVISION\RDS2016$];
GO
PRINT 'FechasEntregaAdjudicacionSombra: permisos SELECT e INSERT dados.';
GO
