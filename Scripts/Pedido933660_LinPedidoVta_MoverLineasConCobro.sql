/*
    Pedido 933660 (cliente 41858; Carlos 21/12/26): un pedido con dinero a su nombre no se queda sin líneas tampoco MOVIENDO la línea.
    Caso: 18/12/26 Paloma crea el 933660 por la API (un producto y portes) con su enlace de pago; la clienta paga 48,34 € y
    entra como prepago 118555 del 933660 (Origen ENLACE_TPV); Alfredo borra la línea de portes desde Nesto viejo (rastro en
    dbo.LinPedidoVtaBorradas con Resultado NULL: aún quedaba otra línea); después la línea del producto (Nº Orden 331541700) aparece en el
    933643 de la misma clienta y se factura con él, sin cambiar su Fecha Modificación ni su Usuario y sin rastro en la API: se movió con
    un UPDATE de LinPedidoVta.Número, casi seguro desde Nesto viejo. El 933660 quedó vacío con el prepago sin facturar (lo avisó el
    vigilante: invariante «pedido-vacio-con-cobro» y job «prepagos-huerfanos»).
    trgLinPedidoVtaBorradas (Novedad1658_LinPedidoVta_BorradoLineas.sql) solo mira DELETE: «mover líneas con UPDATE de Número no es
    borrar». Ese es el agujero que cierra este script.

    SIN LANZAR: lo lanza Carlos como sa en NV, desde SSMS. Se puede lanzar entero y repetir (idempotente).
    Requiere antes Issue590_fnEsNestoViejo.sql (fnEsNestoViejo, fnNestoViejoModo, fnNestoViejoPermitido) y las columnas
    PagosTPV.EmpresaPedido / PagosTPV.Pedido (#849). Si falta algo, para con un mensaje sin tocar nada.

    QUÉ CREA
    --------
    (a) dbo.LinPedidoVtaMovidas: una fila por CADA línea que cambia de pedido (Empresa o Número) con un UPDATE, venga de donde venga:
        de qué pedido a qué pedido, nº de orden, cliente, producto, texto, cantidad, total, estado, picking, albarán, factura, usuario y
        fecha de la línea; quién (SUSER_SNAME, ORIGINAL_LOGIN), APP_NAME(), HOST_NAME(), el principio del lote y, si el pedido de ORIGEN
        se queda vacío con dinero, el caso (Resultado). Sin IDENTITY, sin FK, sin CHECK: nada puede hacer fallar el INSERT.
        POR QUÉ UNA TABLA PROPIA y no LinPedidoVtaBorradas: una línea movida NO está borrada (sigue viva en otro pedido) y tiene DOS
        pedidos (origen y destino); meterla en la de borradas obligaría a una columna de destino que allí sería casi siempre NULL, a
        estirar Resultado (varchar(15)) y a que todas las consultas de seguimiento de «lo borrado» la excluyeran. Las dos tablas tienen
        las mismas columnas de quién y cómo, así que se pueden juntar con UNION ALL cuando haga falta la historia de un pedido.
    (b) dbo.trgLinPedidoVtaMovidas, AFTER UPDATE en LinPedidoVta:
        1. Sale AL INSTANTE si la sentencia no actualiza ni Empresa ni Número (IF NOT UPDATE(...) RETURN: el 99,9 % de los UPDATE de
           LinPedidoVta, que son muchísimos, no pagan más que esa comprobación) y, si los actualiza, si ninguna línea cambia de verdad
           de pedido (inserted contra deleted por [Nº Orden]: «SET Número = Número» no cuenta).
        2. Apunta el rastro, set-based, dentro de TRY/CATCH con SET XACT_ABORT OFF (como trgLinPedidoVtaBorradas): si el rastro falla,
           se pierde el rastro, NUNCA el UPDATE.
        3. Mira los pedidos de ORIGEN: si tras el UPDATE se quedan SIN NINGUNA línea y tienen un prepago sin factura o un enlace de
           PagosTPV «Autorizado» a su nombre (LAS MISMAS condiciones que @casos de trgLinPedidoVtaBorradas), es un «pedido vacío con
           cobro» y se marca en Resultado:
             - de Nesto viejo (fnEsNestoViejo() = 1, la propia sentencia del cliente: TRIGGER_NESTLEVEL() = 1), con SU clave
               NestoViejo_MoverLineasConCobro_Modo:
                 · Sombra (con el que EMPIEZA: decisión de Carlos de no meter más bloqueos a Nesto viejo sin medir antes): 'Sombra'
                   (se deja mover y queda apuntado);
                 · Bloqueo: RAISERROR de usted y ROLLBACK; tras el ROLLBACK se apunta el intento como 'Bloqueado';
                 · usuario con excepción (NestoViejo_MoverLineasConCobro = '1'): 'Permitido';
             - cualquier otro programa (la API, SSMS, procedimientos, jobs): 'FueraDeAlcance' (se apunta, NUNCA se bloquea).

    POR QUÉ EL BLOQUEO ES SOLO PARA NESTO VIEJO
    -------------------------------------------
    La API mueve líneas con UPDATE en el motor de agrupación (PersistenciaMovimientoLineasSql: P.O. y fin de mes) y en el traspaso a la
    empresa espejo (ServicioTraspasoEmpresa), y DESPUÉS, en la misma transacción pero en otra sentencia, traslada el prepago y el enlace
    pendiente (TrasladoPrepagos.SiQuedaSinLineas) o deja la cabecera vacía a propósito con su cobro y un aviso (ReglaTraspasoConPrepagos,
    decisión pendiente con Administración). Cuando corre este disparador, el origen está vacío y aún tiene su prepago: bloquear a la API
    aquí rompería esos caminos legítimos. Lo de la API queda como 'FueraDeAlcance' (en la agrupación saldrá siempre que el origen tenga
    prepago, aunque un instante después lo siga a las líneas: es rastro, no alarma; la alarma es la invariante nocturna).

    QUÉ NO HACE
    -----------
    - No bloquea nada en modo Sombra. No bloquea nunca a la API ni a nada que no sea Nesto viejo.
    - No mira INSERT ni DELETE (el DELETE lo mira trgLinPedidoVtaBorradas). No mira el pedido de DESTINO.
    - No cambia nada de Prepagos, PagosTPV, CabPedidoVta ni LinPedidoVta. No escribe en LinPedidoVta.
    - No cuenta como «con cobro» un prepago ya facturado ni un enlace que no esté 'Autorizado' (como trgLinPedidoVtaBorradas).

    CÓMO SE ENCIENDE EL BLOQUEO (Nesto viejo), tras unos días en Sombra mirando el SEGUIMIENTO
        UPDATE ParametrosUsuario SET Valor = 'Bloqueo', [Fecha Modificación] = GETDATE() WHERE Empresa = '1' AND Usuario = '(defecto)' AND Clave = 'NestoViejo_MoverLineasConCobro_Modo';
    VOLVER A SOMBRA:
        UPDATE ParametrosUsuario SET Valor = 'Sombra',  [Fecha Modificación] = GETDATE() WHERE Empresa = '1' AND Usuario = '(defecto)' AND Clave = 'NestoViejo_MoverLineasConCobro_Modo';
    EXCEPCIÓN para un usuario (en Bloqueo sigue pudiendo, y queda 'Permitido'):
        INSERT INTO ParametrosUsuario (Empresa, Clave, Usuario, Valor, Usuario2, [Fecha Modificación])
        VALUES ('1', 'NestoViejo_MoverLineasConCobro', 'Alfredo', '1', 'Pedido 933660', GETDATE());
    ANTES de pasar a Bloqueo: mirar las filas 'Sombra' y su PedidoPor. Si Nesto viejo mueve líneas con un procedimiento («exec prd…») que
    también traslada el prepago DESPUÉS (como hace la API), en Bloqueo se pararía aunque el resultado final fuese bueno: comprobar que el
    prepago de esos pedidos acabó en el destino (consulta del SEGUIMIENTO) antes de bloquear.

    APAGAR sin borrar nada (ni rastro ni bloqueo):
        DISABLE TRIGGER dbo.trgLinPedidoVtaMovidas ON dbo.LinPedidoVta;     (y ENABLE TRIGGER … para volver)
      Recomendado también ANTES de un UPDATE masivo de Empresa/Número por script de sa.
    DESINSTALAR del todo: ver «VUELTA ATRÁS» al final.

    CONVIVENCIA con los disparadores de LinPedidoVta (trgLinPedidoVtaNestoViejoRecoger, trgLinPedidoVtaBorradas, trgLinPedidoVtaDlt,
    trgLinPedidoVtaUpd, trgLinPedidoVtaTotalRedondeadoSombra, trgLinPedidoVtaNestoViejoOtroAlmacen, trgLinPedidoVtaNestoViejoLineas y
    trgLinPedidoVta_SyncTienda): este solo lee y escribe en SU tabla, no escribe en LinPedidoVta (no dispara a nadie en cadena) y no pide
    orden. Si bloquea, el ROLLBACK deshace también lo que hubieran hecho los demás en esa sentencia (el encolado de la tienda incluido:
    correcto, la línea no se ha movido). Si otro (OtroAlmacen en Bloqueo) para el UPDATE antes, su ROLLBACK deshace este rastro: correcto,
    no se movió. trgLinPedidoVtaUpd es FOR INSERT, UPDATE y puede escribir en LinPedidoVta: si su UPDATE en cadena cambiara Número, aquí
    TRIGGER_NESTLEVEL() > 1 y quedaría 'FueraDeAlcance', nunca bloqueado.

    PERMISOS: la tabla la escribe un disparador de dbo (encadenamiento de propiedad): no hace falta GRANT. La API no la lee.
    RENDIMIENTO: para el UPDATE normal, UPDATE() sobre dos columnas y RETURN. Para los que mueven: un INSERT … SELECT y, por pedido de
    origen (normalmente uno), tres EXISTS por clave.

    PROBADO (21/12/26) en LocalDB con una copia mínima de las tablas (LinPedidoVta, Prepagos, PagosTPV, ParametrosUsuario) junto con
    Issue590_fnEsNestoViejo.sql y Novedad1658 (fnEsNestoViejo forzada a 1 por SESSION_CONTEXT para hacer de Nesto viejo): lanzado dos
    veces (idempotente); el caso 933660 desde «la API» (borrar portes y mover el producto) → borrada NULL y movida 'FueraDeAlcance', se
    mueve; UPDATE de otra columna y «SET Número = Número» → ninguna fila; Nesto viejo en Sombra, mover una de dos → NULL y la última →
    'Sombra'; en Bloqueo → el mensaje, 3609 «transaction ended in the trigger», @@TRANCOUNT 0, la línea sigue en el origen y queda
    'Bloqueado' (también dentro de una transacción abierta del cliente); prepago facturado → pasa (NULL); enlace 'Autorizado' con
    excepción del usuario → 'Permitido'. OJO: si quien lanza el UPDATE lo envuelve en TRY/CATCH, el RAISERROR salta a su CATCH sin
    llegar al ROLLBACK ni al rastro del trigger; la sentencia igualmente no se aplica (Nesto viejo, por ODBC, no usa TRY/CATCH).
    SIN COMPROBAR (no se ha podido mirar producción):
      - que [Nº Orden] sea único en LinPedidoVta (la clave del EDMX es Empresa + Número + Nº Orden; inserted y deleted se emparejan por
        [Nº Orden] porque Empresa y Número son justo lo que cambia; la API la trata como única: SingleAsync por Nº_Orden);
      - que dbo.LinPedidoVtaMovidas no exista ya (si existe con otras columnas, el script para y lo dice);
      - los tipos exactos de LinPedidoVta (la tabla de rastro usa tipos anchos y LEFT() para no fallar por longitud).
    Probarlo con la PRUEBA de abajo antes de dejarlo puesto.

    PRUEBA (tras lanzarlo; no deja nada: ROLLBACK)
        -- 1) Rastro: mover una línea pendiente a otro pedido del mismo cliente (desde SSMS: 'FueraDeAlcance' o NULL)
        BEGIN TRAN;
        DECLARE @orden int, @destino int;
        SELECT TOP (1) @orden = l.[Nº Orden], @destino = (SELECT TOP (1) c.Número FROM dbo.CabPedidoVta c WHERE c.Empresa = l.Empresa
               AND c.[Nº Cliente] = l.[Nº Cliente] AND c.Número <> l.Número ORDER BY c.Número DESC)
        FROM dbo.LinPedidoVta l WHERE l.Empresa = '1' AND l.Estado = -1 ORDER BY l.[Nº Orden] DESC;
        UPDATE dbo.LinPedidoVta SET Número = @destino WHERE [Nº Orden] = @orden;
        SELECT TOP 5 * FROM dbo.LinPedidoVtaMovidas ORDER BY Fecha DESC;
        ROLLBACK;
        -- 2) Caso: conexión de SSMS con «Parámetros de conexión adicionales»: Application Name=Nesto; mover TODAS las líneas de un
        --    pedido pendiente con un prepago sin facturar a otro pedido del cliente: en Sombra, 'Sombra'; en Bloqueo, el mensaje, nada
        --    movido y una fila 'Bloqueado' por línea (esa sí queda aunque se haga ROLLBACK).
        -- 3) Un UPDATE que no toca Número (p. ej. SET Usuario = Usuario) no deja ninguna fila.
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
    SET NOEXEC ON;
END
GO
IF COL_LENGTH(N'dbo.PagosTPV', N'EmpresaPedido') IS NULL OR COL_LENGTH(N'dbo.PagosTPV', N'Pedido') IS NULL
BEGIN
    RAISERROR(N'Faltan PagosTPV.EmpresaPedido o PagosTPV.Pedido (NestoAPI#849). No se ha tocado nada.', 16, 1);
    SET NOEXEC ON;
END
GO
IF OBJECT_ID(N'dbo.LinPedidoVtaMovidas', N'U') IS NOT NULL
   AND (COL_LENGTH(N'dbo.LinPedidoVtaMovidas', N'Resultado') IS NULL OR COL_LENGTH(N'dbo.LinPedidoVtaMovidas', N'NumeroDestino') IS NULL
        OR COL_LENGTH(N'dbo.LinPedidoVtaMovidas', N'NumeroOrden') IS NULL OR COL_LENGTH(N'dbo.LinPedidoVtaMovidas', N'MovidaPor') IS NULL)
BEGIN
    RAISERROR(N'dbo.LinPedidoVtaMovidas ya existe con otras columnas: revísela antes. No se ha tocado nada.', 16, 1);
    SET NOEXEC ON;
END
GO

-- ANTES
SELECT 'ANTES' Momento, t.name, t.is_disabled, te.type_desc AS Evento, te.is_first, te.is_last
FROM sys.triggers t INNER JOIN sys.trigger_events te ON te.object_id = t.object_id
WHERE t.parent_id = OBJECT_ID(N'dbo.LinPedidoVta')
ORDER BY t.name, te.type_desc;
SELECT 'ANTES' Momento, name, create_date FROM sys.tables WHERE name = N'LinPedidoVtaMovidas';
SELECT 'ANTES' Momento, Empresa, Clave, Usuario, Valor FROM ParametrosUsuario WHERE Empresa = '1' AND Clave LIKE 'NestoViejo[_]MoverLineasConCobro%';
GO

-- 1) La tabla del rastro (sin IDENTITY, sin FK, sin CHECK; todo NULL salvo la fecha)
IF OBJECT_ID(N'dbo.LinPedidoVtaMovidas', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.LinPedidoVtaMovidas (
        Fecha           datetime2(3)   NOT NULL CONSTRAINT DF_LinPedidoVtaMovidas_Fecha DEFAULT (SYSDATETIME()),
        EmpresaOrigen   nvarchar(10)   NULL,
        NumeroOrigen    int            NULL,
        EmpresaDestino  nvarchar(10)   NULL,
        NumeroDestino   int            NULL,
        NumeroOrden     int            NULL,
        Cliente         nvarchar(20)   NULL,
        Contacto        nvarchar(10)   NULL,
        TipoLinea       int            NULL,
        Producto        nvarchar(30)   NULL,
        Texto           nvarchar(100)  NULL,
        Cantidad        int            NULL,
        Total           decimal(38, 6) NULL,
        Estado          int            NULL,
        Picking         int            NULL,
        Albaran         int            NULL,
        Factura         nvarchar(20)   NULL,
        UsuarioLinea    nvarchar(128)  NULL,   -- LinPedidoVta.Usuario tras el UPDATE (Nesto viejo no lo cambia al mover: caso 933660)
        ModificadaLinea datetime       NULL,   -- LinPedidoVta.[Fecha Modificación] tras el UPDATE
        MovidaPor       nvarchar(128)  NULL,   -- SUSER_SNAME()
        LoginOriginal   nvarchar(128)  NULL,   -- ORIGINAL_LOGIN()
        Programa        nvarchar(128)  NULL,   -- APP_NAME(): 'EntityFramework', 'Nesto' (Nesto viejo), SSMS…
        Equipo          nvarchar(128)  NULL,   -- HOST_NAME()
        PedidoPor       nvarchar(300)  NULL,   -- el principio del lote del cliente (sys.dm_exec_input_buffer): «UPDATE …», «exec prd…»
        Resultado       varchar(15)    NULL    -- NULL = el origen no se queda vacío con cobro; si sí: Sombra | Permitido | Bloqueado | FueraDeAlcance
    );
    CREATE CLUSTERED INDEX IX_LinPedidoVtaMovidas_Fecha ON dbo.LinPedidoVtaMovidas (Fecha);
    CREATE INDEX IX_LinPedidoVtaMovidas_Origen ON dbo.LinPedidoVtaMovidas (NumeroOrigen, EmpresaOrigen) INCLUDE (Resultado);
    CREATE INDEX IX_LinPedidoVtaMovidas_Destino ON dbo.LinPedidoVtaMovidas (NumeroDestino, EmpresaDestino);
    PRINT 'dbo.LinPedidoVtaMovidas creada.';
END
ELSE
    PRINT 'dbo.LinPedidoVtaMovidas ya existía: no se toca.';
GO

-- 2) Filas «(defecto)»: modo SOMBRA y sin excepciones (si ya existen, NO se tocan)
IF NOT EXISTS (SELECT 1 FROM ParametrosUsuario WHERE Empresa = '1' AND Clave = 'NestoViejo_MoverLineasConCobro_Modo' AND Usuario = '(defecto)')
    INSERT INTO ParametrosUsuario (Empresa, Clave, Usuario, Valor, Usuario2, [Fecha Modificación])
    VALUES ('1', 'NestoViejo_MoverLineasConCobro_Modo', '(defecto)', 'Sombra', 'Pedido 933660', GETDATE());
IF NOT EXISTS (SELECT 1 FROM ParametrosUsuario WHERE Empresa = '1' AND Clave = 'NestoViejo_MoverLineasConCobro' AND Usuario = '(defecto)')
    INSERT INTO ParametrosUsuario (Empresa, Clave, Usuario, Valor, Usuario2, [Fecha Modificación])
    VALUES ('1', 'NestoViejo_MoverLineasConCobro', '(defecto)', '0', 'Pedido 933660', GETDATE());
GO

-- 3) El desencadenador
CREATE OR ALTER TRIGGER dbo.trgLinPedidoVtaMovidas ON dbo.LinPedidoVta
AFTER UPDATE
AS
BEGIN
    -- Pedido 933660 (21/12/26): rastro de cada línea que cambia de pedido y, desde Nesto viejo, un pedido con cobro no se queda vacío.
    IF @@ROWCOUNT = 0 RETURN;                              -- lo primero: @@ROWCOUNT es el de la sentencia que disparó
    IF NOT UPDATE([Número]) AND NOT UPDATE(Empresa) RETURN; -- casi todos los UPDATE de LinPedidoVta salen aquí
    SET NOCOUNT ON;
    SET XACT_ABORT OFF;           -- que un error del rastro no condene la transacción de quien mueve (como trgLinPedidoVtaBorradas)

    DECLARE @lineas TABLE (EmpresaOrigen nvarchar(10), NumeroOrigen int, EmpresaDestino nvarchar(10), NumeroDestino int, NumeroOrden int,
        Cliente nvarchar(20), Contacto nvarchar(10), TipoLinea int, Producto nvarchar(30), Texto nvarchar(100), Cantidad int,
        Total decimal(38, 6), Estado int, Picking int, Albaran int, Factura nvarchar(20), UsuarioLinea nvarchar(128),
        ModificadaLinea datetime, EmpresaOrigenClave char(3), NumeroOrigenClave int, Resultado varchar(15));
    BEGIN TRY
        INSERT @lineas
        SELECT LEFT(RTRIM(d.Empresa), 10), d.Número, LEFT(RTRIM(i.Empresa), 10), i.Número, i.[Nº Orden],
               LEFT(RTRIM(i.[Nº Cliente]), 20), LEFT(RTRIM(i.Contacto), 10), i.TipoLinea, LEFT(RTRIM(i.Producto), 30),
               LEFT(RTRIM(i.Texto), 100), i.Cantidad, i.Total, i.Estado, i.Picking, i.[Nº Albarán], LEFT(RTRIM(i.[Nº Factura]), 20),
               LEFT(RTRIM(i.Usuario), 128), i.[Fecha Modificación], d.Empresa, d.Número, NULL
        FROM inserted i
        INNER JOIN deleted d ON d.[Nº Orden] = i.[Nº Orden]
        WHERE d.Empresa <> i.Empresa OR d.Número <> i.Número;
    END TRY
    BEGIN CATCH
        DELETE @lineas;   -- si no se puede saber qué se movió, ni rastro ni bloqueo
    END CATCH
    IF NOT EXISTS (SELECT 1 FROM @lineas) RETURN;          -- «SET Número = Número»: nada se ha movido

    DECLARE @esNestoViejo bit = dbo.fnEsNestoViejo();
    DECLARE @nivel int = TRIGGER_NESTLEVEL();
    DECLARE @pedidoPor nvarchar(300);
    DECLARE @casos TABLE (Empresa char(3), Numero int);

    BEGIN TRY
        SELECT @pedidoPor = LEFT(REPLACE(REPLACE(b.event_info, NCHAR(13), N' '), NCHAR(10), N' '), 300)
        FROM sys.dm_exec_input_buffer(@@SPID, NULL) b;
    END TRY
    BEGIN CATCH
        SET @pedidoPor = NULL;
    END CATCH

    -- Pedidos de ORIGEN que tras el UPDATE se quedan sin ninguna línea y tienen dinero a su nombre (las condiciones de trgLinPedidoVtaBorradas)
    BEGIN TRY
        INSERT @casos (Empresa, Numero)
        SELECT p.EmpresaOrigenClave, p.NumeroOrigenClave
        FROM (SELECT DISTINCT EmpresaOrigenClave, NumeroOrigenClave FROM @lineas) p
        WHERE NOT EXISTS (SELECT 1 FROM dbo.LinPedidoVta l WHERE l.Empresa = p.EmpresaOrigenClave AND l.Número = p.NumeroOrigenClave)
          AND (   EXISTS (SELECT 1 FROM dbo.Prepagos pp WHERE pp.Empresa = p.EmpresaOrigenClave AND pp.Pedido = p.NumeroOrigenClave AND pp.Factura IS NULL)
               OR EXISTS (SELECT 1 FROM dbo.PagosTPV t WHERE t.EmpresaPedido = p.EmpresaOrigenClave AND t.Pedido = p.NumeroOrigenClave AND t.Estado = 'Autorizado'));
    END TRY
    BEGIN CATCH
        DELETE @casos;   -- si no se puede saber, no se bloquea nada
    END CATCH

    DECLARE @resultado varchar(15) = NULL;
    IF EXISTS (SELECT 1 FROM @casos)
    BEGIN
        IF @esNestoViejo = 1 AND @nivel = 1
        BEGIN
            DECLARE @modo varchar(10) = dbo.fnNestoViejoModo('MoverLineasConCobro');
            DECLARE @permitido bit = dbo.fnNestoViejoPermitido('MoverLineasConCobro');
            SET @resultado = CASE WHEN @modo <> 'Bloqueo' THEN 'Sombra' WHEN @permitido = 1 THEN 'Permitido' ELSE 'Bloqueado' END;
        END
        ELSE
            SET @resultado = 'FueraDeAlcance';
    END

    -- Las filas del rastro en la variable de tabla (no se deshace con el ROLLBACK: queda el rastro del intento bloqueado)
    UPDATE l SET Resultado = CASE WHEN @resultado = 'Bloqueado' THEN 'Bloqueado'
                                  WHEN EXISTS (SELECT 1 FROM @casos c WHERE c.Empresa = l.EmpresaOrigenClave AND c.Numero = l.NumeroOrigenClave)
                                      THEN @resultado END
    FROM @lineas l;

    IF @resultado = 'Bloqueado'
    BEGIN
        DECLARE @pedido nvarchar(12) = (SELECT TOP (1) CONVERT(nvarchar(12), Numero) FROM @casos ORDER BY Numero);
        RAISERROR (N'No se ha movido nada: el pedido %s se quedaría sin ninguna línea y tiene un cobro a su nombre (un prepago o un pago con tarjeta). Use «Unir pedidos» en Nesto, que pasa el cobro con las líneas, o pida a Administración que mueva antes el cobro.', 16, 1, @pedido);
        ROLLBACK TRANSACTION;
        -- Tras el ROLLBACK del desencadenador, lo que sigue ya no se deshace: queda el rastro del intento.
    END

    BEGIN TRY
        INSERT INTO dbo.LinPedidoVtaMovidas (EmpresaOrigen, NumeroOrigen, EmpresaDestino, NumeroDestino, NumeroOrden, Cliente, Contacto,
            TipoLinea, Producto, Texto, Cantidad, Total, Estado, Picking, Albaran, Factura, UsuarioLinea, ModificadaLinea, MovidaPor,
            LoginOriginal, Programa, Equipo, PedidoPor, Resultado)
        SELECT l.EmpresaOrigen, l.NumeroOrigen, l.EmpresaDestino, l.NumeroDestino, l.NumeroOrden, l.Cliente, l.Contacto, l.TipoLinea,
               l.Producto, l.Texto, l.Cantidad, l.Total, l.Estado, l.Picking, l.Albaran, l.Factura, l.UsuarioLinea, l.ModificadaLinea,
               LEFT(SUSER_SNAME(), 128), LEFT(ORIGINAL_LOGIN(), 128), LEFT(APP_NAME(), 128), LEFT(HOST_NAME(), 128), @pedidoPor, l.Resultado
        FROM @lineas l;
    END TRY
    BEGIN CATCH
        -- Ni ROLLBACK ni THROW: perder el rastro es malo; impedir el UPDATE por culpa del rastro, peor.
    END CATCH
END
GO

-- DESPUÉS: trgLinPedidoVtaMovidas creado y activo; los demás, sin cambios
SELECT 'DESPUES' Momento, t.name, t.is_disabled, t.modify_date, te.type_desc AS Evento, te.is_first, te.is_last
FROM sys.triggers t INNER JOIN sys.trigger_events te ON te.object_id = t.object_id
WHERE t.parent_id = OBJECT_ID(N'dbo.LinPedidoVta')
ORDER BY t.name, te.type_desc;
SELECT 'DESPUES' Momento, name, create_date FROM sys.tables WHERE name = N'LinPedidoVtaMovidas';
SELECT 'DESPUES' Momento, Empresa, Clave, Usuario, Valor FROM ParametrosUsuario WHERE Empresa = '1' AND Clave LIKE 'NestoViejo[_]MoverLineasConCobro%';
GO
SET NOEXEC OFF;
GO

-- SEGUIMIENTO:
-- Lo movido hoy, por programa y usuario:
--   SELECT Programa, LoginOriginal, COUNT(*) Lineas, COUNT(DISTINCT NumeroOrigen) Origenes FROM dbo.LinPedidoVtaMovidas
--   WHERE Fecha >= CAST(GETDATE() AS date) GROUP BY Programa, LoginOriginal ORDER BY Lineas DESC;
-- Los casos «pedido vacío con cobro» (lo que se pararía en Bloqueo es Resultado = 'Sombra') y si el cobro sigue hoy en el origen:
--   SELECT m.Fecha, m.EmpresaOrigen, m.NumeroOrigen, m.NumeroDestino, m.Cliente, m.Programa, m.LoginOriginal, m.Resultado, m.PedidoPor,
--          (SELECT SUM(pp.Importe) FROM dbo.Prepagos pp WHERE pp.Empresa = m.EmpresaOrigen AND pp.Pedido = m.NumeroOrigen AND pp.Factura IS NULL) PrepagoQueSigueEnElOrigen
--   FROM dbo.LinPedidoVtaMovidas m WHERE m.Resultado IS NOT NULL ORDER BY m.Fecha DESC;
-- La historia de un pedido (borradas y movidas):
--   SELECT Fecha, 'Borrada' Que, Numero Pedido, NULL Destino, NumeroOrden, Producto, Programa, LoginOriginal, Resultado FROM dbo.LinPedidoVtaBorradas WHERE Numero = 933660
--   UNION ALL
--   SELECT Fecha, 'Movida', NumeroOrigen, NumeroDestino, NumeroOrden, Producto, Programa, LoginOriginal, Resultado FROM dbo.LinPedidoVtaMovidas WHERE NumeroOrigen = 933660 OR NumeroDestino = 933660
--   ORDER BY Fecha;

/* VUELTA ATRÁS completa (el interruptor «_Modo» o DISABLE TRIGGER suelen bastar):
DROP TRIGGER IF EXISTS dbo.trgLinPedidoVtaMovidas;
DELETE FROM ParametrosUsuario WHERE Empresa = '1' AND Clave IN ('NestoViejo_MoverLineasConCobro', 'NestoViejo_MoverLineasConCobro_Modo');
-- Y, si ya no se quiere el rastro (se pierde lo apuntado): DROP TABLE IF EXISTS dbo.LinPedidoVtaMovidas;
*/
