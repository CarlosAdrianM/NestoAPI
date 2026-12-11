/*
    Pago de un efecto ya liquidado, en Cajas (Carlos 11/12/26). SIN LANZAR: lo lanza Carlos como sa en NV.

    dbo.CobrosReservados: un cobro de Cajas que paga UN efecto que ya estaba liquidado (normalmente un recibo girado al banco que el
    cliente paga también por otro lado antes de devolverlo). El cobro se contabiliza como un pago (tipo 3, HABER al cliente) con el
    documento y el efecto del recibo, SIN liquidarlo con nada, y esta fila lo RESERVA a ese recibo: no es saldo libre para los pedidos
    (picking) mientras la reserva esté viva. Cuando llega la devolución del banco (impagado + «Gastos Impagado …»), la API los liquida
    contra el cobro; si pasan N días laborables sin devolución, avisa a Administración una vez. Ver docs/claude/facturacion-contabilidad.md.

    - Estado: Reservado | Avisado (las dos «vivas») | Liquidado | LiquidadoEnParte | Liberado. SIN CHECK cerrado a propósito: un estado
      nuevo no debe pedir otro script (feedback del 28/10/26 con CK_CabPedidoVta_ModoServicio).
    - Estrategia: ReciboGirado | Defecto (texto libre, sin CHECK por lo mismo).
    - Clave: la clave de idempotencia de la petición (Guid de Cajas). Única.
    - Una sola reserva viva por efecto: índice único filtrado (Empresa, NumOrdenEfecto) WHERE Estado IN ('Reservado', 'Avisado').

    Puede ir ANTES o DESPUÉS de publicar la API: sin la tabla, los endpoints de api/Cobros/EfectosLiquidados, api/Cobros/EfectoLiquidado y
    api/Cobros/Reservados contestan 503 COBROS_RESERVADOS_SIN_TABLA, el job «cobros-reservados» no hace nada y el picking y el vigilante
    nocturno siguen como hoy. Idempotente: se puede relanzar. La marca de «ya aplicado» es la propia tabla (nombre nuevo).
    GRANT a [NUEVAVISION\RDS2016$] (la cuenta con la que corre la API).

    El parámetro de días del aviso es opcional (fila de ParametrosUsuario, empresa 1, usuario «(defecto)»):
        Cobros.EfectoLiquidado.DiasAviso = 10   (sin fila, 10 días laborables desde el giro)
    Este script NO crea esa fila.
*/
SET NOCOUNT ON;
-- El índice filtrado necesita estas dos opciones al crearlo (sqlcmd sin -I trae QUOTED_IDENTIFIER OFF).
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
USE NV;
GO
IF OBJECT_ID(N'dbo.CobrosReservados', N'U') IS NOT NULL
    PRINT N'Ya aplicado: dbo.CobrosReservados existe (no se cambia; solo se repasan el índice filtrado y los permisos).';
GO
IF OBJECT_ID(N'dbo.CobrosReservados', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.CobrosReservados (
        Id int IDENTITY(1,1) NOT NULL CONSTRAINT PK_CobrosReservados PRIMARY KEY CLUSTERED,
        Empresa char(3) NOT NULL,                       -- la del efecto (y la del cobro)
        Cliente varchar(10) NOT NULL,
        Contacto varchar(3) NOT NULL,
        NumOrdenCobro int NOT NULL,                     -- el apunte de pago (tipo 3) en ExtractoCliente
        Asiento int NOT NULL,
        NumOrdenEfecto int NOT NULL,                    -- el efecto ya liquidado que paga
        Documento varchar(20) NOT NULL,
        Efecto varchar(10) NOT NULL,
        Remesa int NULL,
        Estrategia varchar(30) NOT NULL,                -- 'ReciboGirado' | 'Defecto'
        ImporteCobro decimal(18, 2) NOT NULL,
        ImporteEfecto decimal(18, 2) NOT NULL,
        ImporteGastos decimal(18, 2) NOT NULL CONSTRAINT DF_CobrosReservados_ImporteGastos DEFAULT (0),
        FechaCobro date NOT NULL,
        FechaGiro date NULL,
        FechaLimiteAviso date NULL,                     -- solo ReciboGirado: giro + N laborables
        Estado varchar(20) NOT NULL CONSTRAINT DF_CobrosReservados_Estado DEFAULT ('Reservado'),
        FechaResolucion datetime NULL,
        NumOrdenImpagado int NULL,
        NumOrdenGastos int NULL,
        Detalle nvarchar(1000) NULL,
        Usuario nvarchar(50) NOT NULL,
        Fecha datetime NOT NULL CONSTRAINT DF_CobrosReservados_Fecha DEFAULT (GETDATE()),
        Clave uniqueidentifier NOT NULL CONSTRAINT UQ_CobrosReservados_Clave UNIQUE
    );
    CREATE INDEX IX_CobrosReservados_Cliente ON dbo.CobrosReservados (Cliente, Estado);
    CREATE INDEX IX_CobrosReservados_Estado ON dbo.CobrosReservados (Estado, FechaLimiteAviso);
    PRINT N'Creada dbo.CobrosReservados.';
END
GO
IF OBJECT_ID(N'dbo.CobrosReservados', N'U') IS NOT NULL
   AND NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'dbo.CobrosReservados') AND name = N'UX_CobrosReservados_EfectoVivo')
BEGIN
    EXEC(N'CREATE UNIQUE INDEX UX_CobrosReservados_EfectoVivo ON dbo.CobrosReservados (Empresa, NumOrdenEfecto) WHERE Estado IN (''Reservado'', ''Avisado'');');
    PRINT N'Creado el índice único filtrado UX_CobrosReservados_EfectoVivo (una reserva viva por efecto).';
END
GO
IF OBJECT_ID(N'dbo.CobrosReservados', N'U') IS NOT NULL
    GRANT SELECT, INSERT, UPDATE ON dbo.CobrosReservados TO [NUEVAVISION\RDS2016$];
GO
-- Comprobación
SELECT CASE WHEN OBJECT_ID(N'dbo.CobrosReservados', N'U') IS NOT NULL
             AND EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'dbo.CobrosReservados') AND name = N'UX_CobrosReservados_EfectoVivo')
            THEN N'OK: dbo.CobrosReservados con su índice único filtrado'
            ELSE N'FALTA dbo.CobrosReservados o su índice UX_CobrosReservados_EfectoVivo' END AS Resultado;
GO
