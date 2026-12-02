/*
    Carlos 02/12/26: ¿QUIÉN GUARDA EL TOTAL DE LAS LÍNEAS REDONDEADO A 2 DECIMALES? (solo apunta: no toca ni bloquea nada)

    Contexto: antes de facturar, la API recalcula las líneas del pedido (ServicioFacturas.RecalcularLineasPedido) y varias
    veces al día encuentra líneas con el Total guardado con 2 decimales (50,64) cuando la base + IVA + RE da 50,6385. No cambia
    la base, ni el IVA, ni el total del pedido (desde el 02/12/26 ese caso ya no va a ELMAH: ReglaDesvioLineasFactura), pero
    alguien escribe así las líneas y queremos saber quién: este desencadenador lo apunta en dbo.LinPedidoVtaTotalRedondeadoSombra
    con el programa (APP_NAME), el equipo, el login y el usuario de la línea.

    Como sa en NV. Se puede lanzar entero y repetir (idempotente): la tabla, si ya existe, no se toca; el desencadenador se
    vuelve a crear igual (CREATE OR ALTER). No depende de Issue590_fnEsNestoViejo.sql (calcula «es Nesto viejo» con el mismo
    criterio, APP_NAME() = 'Nesto', pero sin su interruptor general, para que el rastro diga la verdad aunque esté apagado).

    QUÉ APUNTA: cada fila que queda, tras un INSERT o un UPDATE de LinPedidoVta, con
        Estado entre -1 y 2 (las que se facturan),
        Total = ROUND(Total, 2) (el Total con 2 decimales) y
        ABS(Total - ([Base Imponible] + ImporteIVA + ImporteRE)) > 0,0001 (pero la suma tiene más decimales),
    y que es nueva (INSERT) o a la que se le ha cambiado el Total en esa sentencia. Si una sentencia toca más de 200 filas así,
    se apuntan las 200 primeras.

    RENDIMIENTO: la primera instrucción es un IF NOT EXISTS sobre «inserted» con esa condición; en el 99 % de las sentencias sale
    ahí sin leer nada más. NUNCA FALLA: SET XACT_ABORT OFF y TRY/CATCH que no relanza: un fallo del rastro no puede tumbar una
    venta (si la tabla no existe, sale sin hacer nada). No devuelve conjuntos de resultados (SET NOCOUNT ON).
    Riesgo residual, para saberlo: un error que condene la transacción (XACT_STATE() = -1, algo muy raro en un INSERT de una
    tabla propia sin restricciones) haría fallar la sentencia; si pasara alguna vez, se apaga en una línea (abajo).

    PERMISOS: no hace falta GRANT. Escribe el desencadenador (dbo) en una tabla de dbo: encadenamiento de propiedad, igual que
    dbo.NestoViejoSombra. Nadie más que sa la lee.

    APAGAR sin borrar nada:  DISABLE TRIGGER dbo.trgLinPedidoVtaTotalRedondeadoSombra ON dbo.LinPedidoVta;
    QUITARLO (cuando se sepa quién es): al final del fichero, comentado.
*/
USE NV;
GO
SET NOCOUNT ON;
SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
GO

-- ANTES
SELECT 'ANTES' Momento, t.name, t.is_disabled, t.modify_date FROM sys.triggers t WHERE t.parent_id = OBJECT_ID(N'dbo.LinPedidoVta');
SELECT 'ANTES' Momento, name, type_desc, create_date FROM sys.objects WHERE name = N'LinPedidoVtaTotalRedondeadoSombra';
GO

------------------------------------------------------------------------------------------------------------------------------
-- 1) El rastro
------------------------------------------------------------------------------------------------------------------------------
IF OBJECT_ID(N'dbo.LinPedidoVtaTotalRedondeadoSombra', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.LinPedidoVtaTotalRedondeadoSombra (
        Id            int IDENTITY(1, 1) NOT NULL CONSTRAINT PK_LinPedidoVtaTotalRedondeadoSombra PRIMARY KEY,
        Fecha         datetime2(3)  NOT NULL CONSTRAINT DF_LinPedidoVtaTotalRedondeadoSombra_Fecha DEFAULT (SYSDATETIME()),
        Empresa       char(3)       NOT NULL,
        Numero        int           NOT NULL,
        NumOrden      int           NOT NULL,
        Producto      char(15)      NULL,
        Estado        smallint      NULL,
        TotalAntes    money         NULL,      -- NULL si es un INSERT
        TotalDespues  money         NOT NULL,
        BaseImponible money         NOT NULL,
        ImporteIVA    money         NOT NULL,
        ImporteRE     money         NOT NULL,
        EsInsert      bit           NOT NULL,
        AppName       nvarchar(128) NULL,      -- APP_NAME(): 'Nesto' = Nesto viejo, 'EntityFramework' = la API, 'Microsoft SQL Server Management Studio'…
        HostName      nvarchar(128) NULL,      -- HOST_NAME()
        LoginName     nvarchar(128) NULL,      -- ORIGINAL_LOGIN()
        UsuarioLinea  varchar(30)   NULL,      -- LinPedidoVta.Usuario tal como queda la fila
        EsNestoViejo  bit           NOT NULL,  -- APP_NAME() = 'Nesto' (criterio de dbo.fnEsNestoViejo, sin su interruptor)
        NivelTrigger  int           NULL       -- TRIGGER_NESTLEVEL(): > 1 si lo cambia otro desencadenador en cadena
    );
    CREATE INDEX IX_LinPedidoVtaTotalRedondeadoSombra_Fecha ON dbo.LinPedidoVtaTotalRedondeadoSombra (Fecha);
    PRINT 'dbo.LinPedidoVtaTotalRedondeadoSombra creada.';
END
ELSE
    PRINT 'dbo.LinPedidoVtaTotalRedondeadoSombra ya existía: no se toca.';
GO

------------------------------------------------------------------------------------------------------------------------------
-- 2) El desencadenador (solo apunta)
------------------------------------------------------------------------------------------------------------------------------
CREATE OR ALTER TRIGGER dbo.trgLinPedidoVtaTotalRedondeadoSombra ON dbo.LinPedidoVta
AFTER INSERT, UPDATE
AS
BEGIN
    -- Carlos 02/12/26: en SOMBRA. Quién deja el Total de la línea con 2 decimales cuando la suma tiene más. No toca ni bloquea.
    SET NOCOUNT ON;

    -- Salida barata: casi ninguna sentencia pasa de aquí.
    IF NOT EXISTS (SELECT 1 FROM inserted i
                   WHERE i.Estado BETWEEN -1 AND 2
                     AND i.Total = ROUND(i.Total, 2)
                     AND ABS(i.Total - (i.[Base Imponible] + i.ImporteIVA + i.ImporteRE)) > 0.0001)
        RETURN;

    SET XACT_ABORT OFF;   -- en un desencadenador viene a ON: que un error no condene la transacción de la venta
    BEGIN TRY
        IF OBJECT_ID(N'dbo.LinPedidoVtaTotalRedondeadoSombra', N'U') IS NULL RETURN;   -- sin tabla, nada

        INSERT INTO dbo.LinPedidoVtaTotalRedondeadoSombra
            (Empresa, Numero, NumOrden, Producto, Estado, TotalAntes, TotalDespues, BaseImponible, ImporteIVA, ImporteRE,
             EsInsert, AppName, HostName, LoginName, UsuarioLinea, EsNestoViejo, NivelTrigger)
        SELECT TOP (200)
               i.Empresa, i.Número, i.[Nº Orden], i.Producto, i.Estado, d.Total, i.Total, i.[Base Imponible], i.ImporteIVA, i.ImporteRE,
               CASE WHEN d.[Nº Orden] IS NULL THEN 1 ELSE 0 END,
               APP_NAME(), HOST_NAME(), ORIGINAL_LOGIN(), i.Usuario,
               CASE WHEN APP_NAME() = N'Nesto' THEN 1 ELSE 0 END,
               TRIGGER_NESTLEVEL()
        FROM inserted i
        LEFT JOIN deleted d ON d.Empresa = i.Empresa AND d.Número = i.Número AND d.[Nº Orden] = i.[Nº Orden]
        WHERE i.Estado BETWEEN -1 AND 2
          AND i.Total = ROUND(i.Total, 2)
          AND ABS(i.Total - (i.[Base Imponible] + i.ImporteIVA + i.ImporteRE)) > 0.0001
          AND (d.[Nº Orden] IS NULL OR d.Total <> i.Total);
    END TRY
    BEGIN CATCH
        -- A propósito, nada: el rastro nunca puede tumbar una venta. Sin RAISERROR, sin THROW, sin ROLLBACK.
    END CATCH
END
GO

-- DESPUÉS: trgLinPedidoVtaTotalRedondeadoSombra creado y activo; los demás, sin cambios
SELECT 'DESPUES' Momento, t.name, t.is_disabled, t.modify_date FROM sys.triggers t WHERE t.parent_id = OBJECT_ID(N'dbo.LinPedidoVta');
SELECT 'DESPUES' Momento, name, type_desc, create_date FROM sys.objects WHERE name = N'LinPedidoVtaTotalRedondeadoSombra';
GO

/* PRUEBA (no cambia nada: se deshace):
BEGIN TRAN;
UPDATE TOP (1) dbo.LinPedidoVta SET Total = ROUND([Base Imponible] + ImporteIVA + ImporteRE, 2)
WHERE Estado = -1 AND ABS(ROUND([Base Imponible] + ImporteIVA + ImporteRE, 2) - ([Base Imponible] + ImporteIVA + ImporteRE)) > 0.0001;
SELECT TOP 5 * FROM dbo.LinPedidoVtaTotalRedondeadoSombra ORDER BY Id DESC;   -- tiene que salir la fila, AppName = SSMS
ROLLBACK;
*/

/* LEER LA SOMBRA: quién lo hace, agrupado por programa y usuario
SELECT AppName, EsNestoViejo, LoginName, RTRIM(UsuarioLinea) AS UsuarioLinea, EsInsert, NivelTrigger,
       COUNT(*) AS Lineas, COUNT(DISTINCT CONCAT(Empresa, '/', Numero)) AS Pedidos,
       MIN(Fecha) AS Primera, MAX(Fecha) AS Ultima
FROM dbo.LinPedidoVtaTotalRedondeadoSombra
GROUP BY AppName, EsNestoViejo, LoginName, RTRIM(UsuarioLinea), EsInsert, NivelTrigger
ORDER BY Lineas DESC;

-- Las últimas, con el detalle
SELECT TOP 100 * FROM dbo.LinPedidoVtaTotalRedondeadoSombra ORDER BY Id DESC;
*/

/* QUITARLO cuando se sepa quién es (primero el desencadenador, luego la tabla):
DROP TRIGGER IF EXISTS dbo.trgLinPedidoVtaTotalRedondeadoSombra;
DROP TABLE IF EXISTS dbo.LinPedidoVtaTotalRedondeadoSombra;
*/
