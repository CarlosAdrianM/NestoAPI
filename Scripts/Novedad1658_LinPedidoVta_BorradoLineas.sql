/*
    Novedad 1658 (Lidia; Carlos 11/12/26): un pedido con dinero no se queda sin líneas, y queda rastro de QUIÉN borra líneas.
    Caso: el 931624 del 39346 es hoy una cabecera SIN líneas con un pago TPV de 95,59 € a su nombre; ese saldo retuvo el 932837 en
    el picking. Nadie sabe quién ni cómo le quitó las líneas: LinPedidoVta no guarda nada de lo borrado. Hay más casos desde
    septiembre (926042, 927599, 927600): el vigilante nocturno los busca con la invariante «pedido-vacio-con-cobro».
    SIN LANZAR: lo lanza Carlos como sa en NV, desde SSMS. Se puede lanzar entero y repetir (idempotente).
    Requiere antes Issue590_fnEsNestoViejo.sql (fnEsNestoViejo, fnNestoViejoModo, fnNestoViejoPermitido) y las columnas
    PagosTPV.EmpresaPedido / PagosTPV.Pedido (#849). Si falta algo, para con un mensaje sin tocar nada.

    QUÉ CREA
    --------
    (a) dbo.LinPedidoVtaBorradas: una fila por CADA línea borrada de LinPedidoVta, venga de donde venga (API, Nesto viejo, SSMS,
        procedimientos, jobs): empresa, pedido, nº de orden, cliente, producto, texto, cantidad, precio, total, estado, picking,
        albarán, factura, usuario y fecha de modificación de la línea; quién la borra (SUSER_SNAME y ORIGINAL_LOGIN), APP_NAME(),
        HOST_NAME(), la fecha y, si el borrado deja el pedido vacío con dinero, el caso (columna Resultado).
        Sin IDENTITY (no cambia @@IDENTITY de quien borra). Sin claves ajenas ni CHECK: nada puede hacer fallar el INSERT.
    (b) dbo.trgLinPedidoVtaBorradas, AFTER DELETE en LinPedidoVta:
        1. Apunta el rastro, set-based (una INSERT … SELECT FROM deleted), dentro de TRY/CATCH con SET XACT_ABORT OFF (en un
           disparador está ON por defecto y cualquier error condenaría la transacción del que borra aunque se capturase; la misma
           técnica que trgLinPedidoVta_SyncTienda #872 y la de ExtractoProducto #818). Si el rastro falla, se pierde el rastro,
           NUNCA el borrado.
        2. Mira los pedidos tocados: si tras el borrado el pedido se queda SIN NINGUNA línea y tiene alguna fila en Prepagos sin
           factura (misma empresa y pedido) o un enlace de PagosTPV cobrado (EmpresaPedido, Pedido, Estado 'Autorizado'), es un
           «pedido vacío con cobro» y se marca en Resultado de sus líneas:
             - borrado de Nesto viejo (fnEsNestoViejo() = 1, la propia sentencia del cliente: TRIGGER_NESTLEVEL() = 1):
                 · modo Sombra (con el que EMPIEZA): 'Sombra' (se deja borrar y queda apuntado);
                 · modo Bloqueo: RAISERROR de usted y ROLLBACK; tras el ROLLBACK se apunta de nuevo el intento como 'Bloqueado';
                 · usuario con excepción (fnNestoViejoPermitido): 'Permitido';
             - cualquier otro programa (la API, SSMS, procedimientos, jobs): 'FueraDeAlcance' (se apunta, NUNCA se bloquea).

    POR QUÉ EL BLOQUEO ES SOLO PARA NESTO VIEJO (y no hace falta que la API marque nada)
    -----------------------------------------------------------------------------------------
    Estudiado en el código de la API (11/12/26):
      - Borrar el pedido entero (DELETE api/PedidosVenta, BorrarCabeceraConSusLineas): «DELETE FROM LinPedidoVta» y la cabecera en
        la MISMA transacción. Cuando corre este disparador, la cabecera aún existe: el pedido «se queda sin líneas». ReglaBorrarPedidoVenta
        ya no deja borrar pedidos con prepagos, pero un enlace de PagosTPV cobrado no lo mira: bloquear aquí rompería ese borrado.
      - Unir pedidos (GestorPedidosVenta.PersistirUnion): el PUT de la ampliación BORRA sus líneas (db.LinPedidoVtas.Remove) y los
        prepagos pasan al original DESPUÉS (TrasladoPrepagos.SiQuedaSinLineas), en la misma transacción. Al borrar las líneas, la
        ampliación está vacía y aún tiene sus prepagos: bloquear aquí rompería la unión.
      - Agrupar (PersistenciaMovimientoLineasSql) y el traspaso a la empresa espejo (ServicioTraspasoEmpresa) MUEVEN las líneas con
        UPDATE (no borran): este disparador ni se entera. La cabecera que queda vacía con prepagos la trata ReglaTraspasoConPrepagos.
    Distinguir esos caminos con SESSION_CONTEXT (como trgPrepagosProteger) obligaría a abrir a mano la conexión de EF en cada uno y a
    acertar con todos los que borran líneas (PUT, plantilla, picking, muestras sin stock…). Limitar el bloqueo a Nesto viejo es lo
    más seguro: la API no cambia y ninguno de sus caminos puede romperse por esto. Lo que haga la API queda apuntado como
    'FueraDeAlcance': si aparecen casos, se arreglan en la API con una regla (como ReglaBorrarPedidoVenta), no en este disparador.

    QUÉ NO HACE
    -----------
    - No bloquea nada en modo Sombra. No bloquea nunca a la API ni a nada que no sea Nesto viejo.
    - No mira UPDATE ni INSERT (mover líneas de pedido con UPDATE de Número no es borrar).
    - No borra ni cambia nada de Prepagos, PagosTPV, CabPedidoVta ni LinPedidoVta. No escribe en LinPedidoVta.
    - No cuenta como «con cobro» un prepago ya facturado ni un enlace que no esté 'Autorizado'.

    CÓMO SE ENCIENDE EL BLOQUEO (Nesto viejo)
    -----------------------------------------
        UPDATE ParametrosUsuario SET Valor = 'Bloqueo', [Fecha Modificación] = GETDATE() WHERE Empresa = '1' AND Usuario = '(defecto)' AND Clave = 'NestoViejo_BorrarLineasConCobro_Modo';
    VOLVER A SOMBRA:
        UPDATE ParametrosUsuario SET Valor = 'Sombra',  [Fecha Modificación] = GETDATE() WHERE Empresa = '1' AND Usuario = '(defecto)' AND Clave = 'NestoViejo_BorrarLineasConCobro_Modo';
    EXCEPCIÓN para un usuario (en Bloqueo sigue pudiendo, y queda 'Permitido'):
        INSERT INTO ParametrosUsuario (Empresa, Clave, Usuario, Valor, Usuario2, [Fecha Modificación])
        VALUES ('1', 'NestoViejo_BorrarLineasConCobro', 'Alfredo', '1', 'Novedad 1658', GETDATE());
    Antes de pasar a Bloqueo, mirar unos días lo apuntado (ver SEGUIMIENTO): en especial las filas de Nesto viejo cuyo «PedidoPor»
    empiece por «exec prd…» (un procedimiento que Nesto viejo llama y que borra líneas: unir, traspasar o copiar en Nesto viejo
    si lo hace con DELETE + INSERT). Borrar desde Nesto viejo un pedido ENTERO que tiene prepago también se parará en Bloqueo
    (como en la API, ReglaBorrarPedidoVenta): es lo que se quiere.

    APAGAR sin borrar nada (ni rastro ni bloqueo):
        DISABLE TRIGGER dbo.trgLinPedidoVtaBorradas ON dbo.LinPedidoVta;     (y ENABLE TRIGGER … para volver)
      Recomendado también ANTES de una purga masiva de líneas por script de sa (el rastro apuntaría cada una).
    DESINSTALAR del todo: ver «VUELTA ATRÁS» al final (DROP del disparador; la tabla y los parámetros, si se quiere).

    CONVIVENCIA con los disparadores de LinPedidoVta
    ------------------------------------------------
    trgLinPedidoVtaUpd (FOR INSERT, UPDATE) y trgLinPedidoVtaDlt (FOR DELETE) siguen igual; trgLinPedidoVtaNestoViejoLineas,
    trgLinPedidoVtaNestoViejoOtroAlmacen (AFTER UPDATE, DELETE: puede parar el borrado antes), trgLinPedidoVtaNestoViejoRecoger,
    trgLinPedidoVtaTotalRedondeadoSombra y trgLinPedidoVta_SyncTienda (AFTER INSERT, UPDATE, DELETE, el último) también. Este no
    escribe en LinPedidoVta y no pide orden: si bloquea, el ROLLBACK deshace también lo que hubieran hecho los demás (el encolado
    de la tienda incluido, que es lo correcto: la línea no se ha borrado). El rastro va en ESTE disparador, así que lo que pare
    otro disparador antes (OtroAlmacen en Bloqueo) se deshace con su ROLLBACK y no queda como borrado: correcto, no se borró.

    PERMISOS: la tabla la escribe un disparador de dbo (encadenamiento de propiedad): no hace falta GRANT a nadie. La API no la
    lee todavía (si algún día la lee: GRANT SELECT ON dbo.LinPedidoVtaBorradas TO [NUEVAVISION\RDS2016$];).
    RENDIMIENTO: un INSERT … SELECT de las filas borradas y, por pedido tocado (normalmente uno), tres EXISTS por clave. Los
    borrados de líneas son pocos al día.

    PROBADO (11/12/26) en LocalDB con una copia mínima de las tablas (LinPedidoVta, Prepagos, PagosTPV, ParametrosUsuario) e
    Issue590_fnEsNestoViejo.sql: lanzado dos veces (idempotente); borrar una línea suelta → rastro con Resultado NULL; la última de
    un pedido con prepago sin facturar desde otro programa → 'FueraDeAlcance' y se borra; con el prepago facturado → NULL; desde
    «Nesto viejo» (fnEsNestoViejo forzada a 1) con un enlace 'Autorizado' en Sombra → 'Sombra' y se borra; en Bloqueo, el pedido
    entero → el mensaje, nada borrado y sus dos líneas 'Bloqueado' en el rastro; en Bloqueo, una línea que no lo deja vacío → pasa.
    SIN COMPROBAR (no se ha podido consultar producción): que dbo.LinPedidoVtaBorradas no exista ya (si existe con otras columnas,
    el script para y lo dice); que PagosTPV tenga EmpresaPedido y Pedido (#849; si no, para); los tipos exactos de LinPedidoVta (la
    tabla de rastro usa tipos anchos y LEFT() para que nunca falle por longitud).

    PRUEBA (tras lanzarlo; no deja nada: ROLLBACK)
        -- 1) Rastro: borrar una línea cualquiera dentro de una transacción
        BEGIN TRAN;
        DECLARE @orden int = (SELECT TOP (1) [Nº Orden] FROM dbo.LinPedidoVta WHERE Empresa = '1' AND Estado = -1 ORDER BY [Nº Orden] DESC);
        DELETE FROM dbo.LinPedidoVta WHERE [Nº Orden] = @orden;
        SELECT TOP 5 * FROM dbo.LinPedidoVtaBorradas ORDER BY Fecha DESC;   -- la línea, con SSMS en Programa y Resultado NULL
        ROLLBACK;
        -- 2) Caso: con una conexión de SSMS con «Parámetros de conexión adicionales»: Application Name=Nesto, borrar TODAS las
        --    líneas de un pedido pendiente que tenga un prepago sin facturar: en Sombra, Resultado 'Sombra' en sus filas; en
        --    Bloqueo, el mensaje y nada borrado (y una fila 'Bloqueado' por línea, que sí queda aunque se haga ROLLBACK).
        BEGIN TRAN;
        DECLARE @pedido int = (SELECT TOP (1) p.Pedido FROM dbo.Prepagos p WHERE p.Empresa = '1' AND p.Factura IS NULL
                               AND EXISTS (SELECT 1 FROM dbo.LinPedidoVta l WHERE l.Empresa = p.Empresa AND l.Número = p.Pedido AND l.Estado = -1)
                               ORDER BY p.Pedido DESC);
        DELETE FROM dbo.LinPedidoVta WHERE Empresa = '1' AND Número = @pedido;
        SELECT TOP 20 * FROM dbo.LinPedidoVtaBorradas WHERE Numero = @pedido ORDER BY Fecha DESC;
        IF @@TRANCOUNT > 0 ROLLBACK;
*/
USE NV;
GO
SET NOCOUNT ON;
SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
GO
IF OBJECT_ID(N'dbo.fnEsNestoViejo') IS NULL OR OBJECT_ID(N'dbo.fnNestoViejoModo') IS NULL OR OBJECT_ID(N'dbo.fnNestoViejoPermitido') IS NULL
BEGIN
    RAISERROR(N'Falta Issue590_fnEsNestoViejo.sql: lánzalo antes y vuelve a lanzar este. No se ha tocado nada.', 16, 1);
    SET NOEXEC ON;   -- el resto del script ya no se ejecuta
END
GO
IF COL_LENGTH(N'dbo.PagosTPV', N'EmpresaPedido') IS NULL OR COL_LENGTH(N'dbo.PagosTPV', N'Pedido') IS NULL
BEGIN
    RAISERROR(N'Faltan PagosTPV.EmpresaPedido o PagosTPV.Pedido (NestoAPI#849). No se ha tocado nada.', 16, 1);
    SET NOEXEC ON;
END
GO
-- Si la tabla ya existe (de una ejecución anterior), tiene que tener las columnas de este script; si no, se para sin tocar nada.
IF OBJECT_ID(N'dbo.LinPedidoVtaBorradas', N'U') IS NOT NULL
   AND (COL_LENGTH(N'dbo.LinPedidoVtaBorradas', N'Resultado') IS NULL OR COL_LENGTH(N'dbo.LinPedidoVtaBorradas', N'PedidoPor') IS NULL
        OR COL_LENGTH(N'dbo.LinPedidoVtaBorradas', N'NumeroOrden') IS NULL OR COL_LENGTH(N'dbo.LinPedidoVtaBorradas', N'BorradoPor') IS NULL)
BEGIN
    RAISERROR(N'dbo.LinPedidoVtaBorradas ya existe con otras columnas: revísela antes. No se ha tocado nada.', 16, 1);
    SET NOEXEC ON;
END
GO

-- ANTES
SELECT 'ANTES' Momento, t.name, t.is_disabled, te.type_desc AS Evento, te.is_first, te.is_last
FROM sys.triggers t INNER JOIN sys.trigger_events te ON te.object_id = t.object_id
WHERE t.parent_id = OBJECT_ID(N'dbo.LinPedidoVta')
ORDER BY t.name, te.type_desc;
SELECT 'ANTES' Momento, name, create_date FROM sys.tables WHERE name = N'LinPedidoVtaBorradas';
SELECT 'ANTES' Momento, Empresa, Clave, Usuario, Valor FROM ParametrosUsuario WHERE Empresa = '1' AND Clave LIKE 'NestoViejo[_]BorrarLineasConCobro%';
GO

-- 1) La tabla del rastro (sin IDENTITY, sin FK, sin CHECK; todo NULL salvo la fecha)
IF OBJECT_ID(N'dbo.LinPedidoVtaBorradas', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.LinPedidoVtaBorradas (
        Fecha           datetime2(3)   NOT NULL CONSTRAINT DF_LinPedidoVtaBorradas_Fecha DEFAULT (SYSDATETIME()),
        Empresa         nvarchar(10)   NULL,
        Numero          int            NULL,
        NumeroOrden     int            NULL,
        Cliente         nvarchar(20)   NULL,
        Contacto        nvarchar(10)   NULL,
        TipoLinea       int            NULL,
        Producto        nvarchar(30)   NULL,
        Texto           nvarchar(100)  NULL,
        Cantidad        int            NULL,
        Precio          decimal(38, 6) NULL,
        Total           decimal(38, 6) NULL,
        Estado          int            NULL,
        Picking         int            NULL,
        Albaran         int            NULL,
        Factura         nvarchar(20)   NULL,
        Almacen         nvarchar(10)   NULL,
        UsuarioLinea    nvarchar(128)  NULL,   -- LinPedidoVta.Usuario: quien la tocó por última vez
        ModificadaLinea datetime       NULL,   -- LinPedidoVta.[Fecha Modificación]
        BorradoPor      nvarchar(128)  NULL,   -- SUSER_SNAME(): el login con el que se borra (RDS2016$ = la API)
        LoginOriginal   nvarchar(128)  NULL,   -- ORIGINAL_LOGIN(): el de la conexión aunque haya EXECUTE AS
        Programa        nvarchar(128)  NULL,   -- APP_NAME(): 'EntityFramework', 'Nesto' (Nesto viejo), SSMS…
        Equipo          nvarchar(128)  NULL,   -- HOST_NAME()
        PedidoPor       nvarchar(300)  NULL,   -- el principio del lote del cliente (sys.dm_exec_input_buffer): «DELETE …», «exec prd…»
        Resultado       varchar(15)    NULL    -- NULL = borrado normal; caso «pedido vacío con cobro»: Sombra | Permitido | Bloqueado | FueraDeAlcance
    );
    CREATE CLUSTERED INDEX IX_LinPedidoVtaBorradas_Fecha ON dbo.LinPedidoVtaBorradas (Fecha);
    CREATE INDEX IX_LinPedidoVtaBorradas_Pedido ON dbo.LinPedidoVtaBorradas (Numero, Empresa) INCLUDE (Resultado);
    PRINT 'dbo.LinPedidoVtaBorradas creada.';
END
ELSE
    PRINT 'dbo.LinPedidoVtaBorradas ya existía: no se toca.';
GO

-- 2) Filas «(defecto)»: modo Sombra y sin excepciones (si ya existen, NO se tocan)
IF NOT EXISTS (SELECT 1 FROM ParametrosUsuario WHERE Empresa = '1' AND Clave = 'NestoViejo_BorrarLineasConCobro_Modo' AND Usuario = '(defecto)')
    INSERT INTO ParametrosUsuario (Empresa, Clave, Usuario, Valor, Usuario2, [Fecha Modificación])
    VALUES ('1', 'NestoViejo_BorrarLineasConCobro_Modo', '(defecto)', 'Sombra', 'Novedad 1658', GETDATE());
IF NOT EXISTS (SELECT 1 FROM ParametrosUsuario WHERE Empresa = '1' AND Clave = 'NestoViejo_BorrarLineasConCobro' AND Usuario = '(defecto)')
    INSERT INTO ParametrosUsuario (Empresa, Clave, Usuario, Valor, Usuario2, [Fecha Modificación])
    VALUES ('1', 'NestoViejo_BorrarLineasConCobro', '(defecto)', '0', 'Novedad 1658', GETDATE());
GO

-- 3) El desencadenador
CREATE OR ALTER TRIGGER dbo.trgLinPedidoVtaBorradas ON dbo.LinPedidoVta
AFTER DELETE
AS
BEGIN
    -- Novedad 1658 (11/12/26): rastro de cada línea borrada y, desde Nesto viejo, un pedido con cobro no se queda sin líneas.
    IF @@ROWCOUNT = 0 RETURN;     -- lo primero: @@ROWCOUNT es el de la sentencia que disparó
    SET NOCOUNT ON;
    SET XACT_ABORT OFF;           -- que un error del rastro no condene la transacción de quien borra (como #818 y #872)

    DECLARE @esNestoViejo bit = dbo.fnEsNestoViejo();
    DECLARE @nivel int = TRIGGER_NESTLEVEL();
    DECLARE @pedidoPor nvarchar(300);
    DECLARE @casos TABLE (Empresa nvarchar(10), Numero int);

    BEGIN TRY
        SELECT @pedidoPor = LEFT(REPLACE(REPLACE(b.event_info, NCHAR(13), N' '), NCHAR(10), N' '), 300)
        FROM sys.dm_exec_input_buffer(@@SPID, NULL) b;
    END TRY
    BEGIN CATCH
        SET @pedidoPor = NULL;
    END CATCH

    -- Pedidos que tras el borrado se quedan sin ninguna línea y tienen dinero a su nombre
    BEGIN TRY
        INSERT @casos (Empresa, Numero)
        SELECT p.Empresa, p.Número
        FROM (SELECT DISTINCT d.Empresa, d.Número FROM deleted d) p
        WHERE NOT EXISTS (SELECT 1 FROM dbo.LinPedidoVta l WHERE l.Empresa = p.Empresa AND l.Número = p.Número)
          AND (   EXISTS (SELECT 1 FROM dbo.Prepagos pp WHERE pp.Empresa = p.Empresa AND pp.Pedido = p.Número AND pp.Factura IS NULL)
               OR EXISTS (SELECT 1 FROM dbo.PagosTPV t WHERE t.EmpresaPedido = p.Empresa AND t.Pedido = p.Número AND t.Estado = 'Autorizado'));
    END TRY
    BEGIN CATCH
        DELETE @casos;   -- si no se puede saber, no se bloquea nada
    END CATCH

    DECLARE @resultado varchar(15) = NULL;
    IF EXISTS (SELECT 1 FROM @casos)
    BEGIN
        IF @esNestoViejo = 1 AND @nivel = 1
        BEGIN
            DECLARE @modo varchar(10) = dbo.fnNestoViejoModo('BorrarLineasConCobro');
            DECLARE @permitido bit = dbo.fnNestoViejoPermitido('BorrarLineasConCobro');
            SET @resultado = CASE WHEN @modo <> 'Bloqueo' THEN 'Sombra' WHEN @permitido = 1 THEN 'Permitido' ELSE 'Bloqueado' END;
        END
        ELSE
            SET @resultado = 'FueraDeAlcance';
    END

    -- Las filas del rastro, en una variable de tabla: tras un ROLLBACK, «deleted» se queda vacía, pero una variable de tabla no
    -- se deshace (así queda el rastro del intento bloqueado, como en los bloqueos de #590).
    DECLARE @lineas TABLE (Empresa nvarchar(10), Numero int, NumeroOrden int, Cliente nvarchar(20), Contacto nvarchar(10), TipoLinea int,
        Producto nvarchar(30), Texto nvarchar(100), Cantidad int, Precio decimal(38, 6), Total decimal(38, 6), Estado int, Picking int,
        Albaran int, Factura nvarchar(20), Almacen nvarchar(10), UsuarioLinea nvarchar(128), ModificadaLinea datetime, Resultado varchar(15));
    BEGIN TRY
        INSERT @lineas
        SELECT LEFT(RTRIM(d.Empresa), 10), d.Número, d.[Nº Orden], LEFT(RTRIM(d.[Nº Cliente]), 20), LEFT(RTRIM(d.Contacto), 10),
               d.TipoLinea, LEFT(RTRIM(d.Producto), 30), LEFT(RTRIM(d.Texto), 100), d.Cantidad, d.Precio, d.Total, d.Estado,
               d.Picking, d.[Nº Albarán], LEFT(RTRIM(d.[Nº Factura]), 20), LEFT(RTRIM(d.Almacén), 10), LEFT(RTRIM(d.Usuario), 128),
               d.[Fecha Modificación],
               -- Bloqueado: se deshace la sentencia entera (todas sus líneas, sean del pedido con cobro o no)
               CASE WHEN @resultado = 'Bloqueado' THEN 'Bloqueado'
                    WHEN EXISTS (SELECT 1 FROM @casos c WHERE c.Empresa = d.Empresa AND c.Numero = d.Número) THEN @resultado END
        FROM deleted d;
    END TRY
    BEGIN CATCH
        DELETE @lineas;   -- sin rastro, pero el borrado sigue (o se bloquea) igual
    END CATCH

    IF @resultado = 'Bloqueado'
    BEGIN
        DECLARE @pedidos nvarchar(200) = (SELECT TOP (1) CONVERT(nvarchar(12), Numero) FROM @casos ORDER BY Numero);
        RAISERROR (N'No se ha borrado nada: el pedido %s se quedaría sin ninguna línea y tiene un cobro a su nombre (un prepago o un pago con tarjeta). Antes hay que devolver ese cobro o pasarlo a otro pedido (Administración). Si las líneas van a otro pedido, use «Unir pedidos» en Nesto.', 16, 1, @pedidos);
        ROLLBACK TRANSACTION;
        -- Tras el ROLLBACK del desencadenador, lo que sigue ya no se deshace: queda el rastro del intento.
    END

    BEGIN TRY
        INSERT INTO dbo.LinPedidoVtaBorradas (Empresa, Numero, NumeroOrden, Cliente, Contacto, TipoLinea, Producto, Texto, Cantidad,
            Precio, Total, Estado, Picking, Albaran, Factura, Almacen, UsuarioLinea, ModificadaLinea, BorradoPor, LoginOriginal,
            Programa, Equipo, PedidoPor, Resultado)
        SELECT l.Empresa, l.Numero, l.NumeroOrden, l.Cliente, l.Contacto, l.TipoLinea, l.Producto, l.Texto, l.Cantidad, l.Precio, l.Total,
               l.Estado, l.Picking, l.Albaran, l.Factura, l.Almacen, l.UsuarioLinea, l.ModificadaLinea,
               LEFT(SUSER_SNAME(), 128), LEFT(ORIGINAL_LOGIN(), 128), LEFT(APP_NAME(), 128), LEFT(HOST_NAME(), 128), @pedidoPor, l.Resultado
        FROM @lineas l;
    END TRY
    BEGIN CATCH
        -- Ni ROLLBACK ni THROW: perder el rastro es malo; perder (o impedir) el borrado por culpa del rastro, peor.
    END CATCH
END
GO

-- DESPUÉS: trgLinPedidoVtaBorradas creado y activo; los demás, sin cambios
SELECT 'DESPUES' Momento, t.name, t.is_disabled, t.modify_date, te.type_desc AS Evento, te.is_first, te.is_last
FROM sys.triggers t INNER JOIN sys.trigger_events te ON te.object_id = t.object_id
WHERE t.parent_id = OBJECT_ID(N'dbo.LinPedidoVta')
ORDER BY t.name, te.type_desc;
SELECT 'DESPUES' Momento, name, create_date FROM sys.tables WHERE name = N'LinPedidoVtaBorradas';
SELECT 'DESPUES' Momento, Empresa, Clave, Usuario, Valor FROM ParametrosUsuario WHERE Empresa = '1' AND Clave LIKE 'NestoViejo[_]BorrarLineasConCobro%';
GO
SET NOEXEC OFF;
GO

-- SEGUIMIENTO:
-- Lo borrado hoy, por programa y usuario:
--   SELECT Programa, LoginOriginal, COUNT(*) Lineas, COUNT(DISTINCT Numero) Pedidos FROM dbo.LinPedidoVtaBorradas
--   WHERE Fecha >= CAST(GETDATE() AS date) GROUP BY Programa, LoginOriginal ORDER BY Lineas DESC;
-- Los casos «pedido vacío con cobro» (lo que se pararía en Bloqueo es Resultado = 'Sombra'):
--   SELECT Fecha, Empresa, Numero, Cliente, Programa, LoginOriginal, Resultado, PedidoPor FROM dbo.LinPedidoVtaBorradas
--   WHERE Resultado IS NOT NULL ORDER BY Fecha DESC;
-- Quién vació un pedido concreto:
--   SELECT * FROM dbo.LinPedidoVtaBorradas WHERE Numero = 931624 ORDER BY Fecha;

/* VUELTA ATRÁS completa (el interruptor «_Modo» o DISABLE TRIGGER suelen bastar):
DROP TRIGGER IF EXISTS dbo.trgLinPedidoVtaBorradas;
DELETE FROM ParametrosUsuario WHERE Empresa = '1' AND Clave IN ('NestoViejo_BorrarLineasConCobro', 'NestoViejo_BorrarLineasConCobro_Modo');
-- Y, si ya no se quiere el rastro (se pierde lo apuntado): DROP TABLE IF EXISTS dbo.LinPedidoVtaBorradas;
*/
