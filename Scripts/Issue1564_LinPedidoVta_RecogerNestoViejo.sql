/*
    Novedad 1564 (Carlos 10/12/26): «recoger» escrito a mano en Nesto viejo. En una tienda la clienta paga todo, se lleva lo que hay y
    el resto se le sirve cuando haya. Desde el 10/12/26 eso lo calcula la API («Pagar todo y servir lo que falta» en el detalle del pedido
    de Nesto, POST api/PedidosVenta/{empresa}/{pedido}/PagarTodoYServirLoQueFalta). Escribir la columna «recoger» a mano en Nesto viejo
    queda SOLO para Alfredo y Santiago (casos especiales), y hay que poder MEDIR cuántas veces se usa mientras se permite.
    Requiere antes Issue590_fnEsNestoViejo.sql (fnEsNestoViejo, fnNestoViejoModo, fnNestoViejoPermitido y dbo.NestoViejoSombra).
    Como sa en NV. Se puede lanzar entero y repetir (idempotente). NO lo lanza Claude: SIN LANZAR.

    EMPIEZA EN MODO SOMBRA: no rechaza nada, solo apunta cada cambio de Recoger hecho desde Nesto viejo en dbo.NestoViejoSombra
    (Operacion 'RecogerLinea': Fecha, Usuario = login de Windows, Clave = empresa/pedido/nº orden, Detalle = producto, recoger antes ->
    después, cantidad, almacén, estado, YaFacturado y lo que mandó Nesto viejo). Para MEDIRLO:
        SELECT CAST(Fecha AS date) Dia, Usuario, Resultado, COUNT(*) Cambios
        FROM dbo.NestoViejoSombra WHERE Operacion = 'RecogerLinea' GROUP BY CAST(Fecha AS date), Usuario, Resultado ORDER BY 1 DESC, 2;
      o desde la API (Dirección e Informática): GET api/PedidosVenta/RecogerNestoViejo?dias=30
    PASAR A BLOQUEO (desde Nesto viejo solo pueden Alfredo y Santiago; los demás reciben el mensaje y no se guarda):
        UPDATE ParametrosUsuario SET Valor = 'Bloqueo', [Fecha Modificación] = GETDATE() WHERE Empresa = '1' AND Usuario = '(defecto)' AND Clave = 'NestoViejo_RecogerLinea_Modo';
    VOLVER A SOMBRA:
        UPDATE ParametrosUsuario SET Valor = 'Sombra',  [Fecha Modificación] = GETDATE() WHERE Empresa = '1' AND Usuario = '(defecto)' AND Clave = 'NestoViejo_RecogerLinea_Modo';
    Apagado total (ni bloquea ni apunta):
        DISABLE TRIGGER dbo.trgLinPedidoVtaNestoViejoRecoger ON dbo.LinPedidoVta;   (y ENABLE TRIGGER … para volver)
    El interruptor general de TODOS los bloqueos de Nesto viejo sigue siendo el de Issue590_fnEsNestoViejo.sql.

    EXCEPCIONES: fila por usuario en ParametrosUsuario, Clave 'NestoViejo_RecogerLinea', Valor '1' (fnNestoViejoPermitido). El usuario se
    escribe SIN dominio, como guarda Nesto viejo sus parámetros ('Alfredo'), igual que en los demás scripts de #590. Este script da de alta
    'Alfredo' y 'Santiago' si no existen. ANTES DE LANZARLO, comprobar que así se llaman en Nesto viejo (los de #590 solo escriben
    'Alfredo'; 'Santiago' NO se ha comprobado contra la BD):
        SELECT DISTINCT Usuario FROM ParametrosUsuario WHERE Empresa = '1' AND (Usuario LIKE 'Alfredo%' OR Usuario LIKE 'Santiago%');
    En modo Bloqueo, sus cambios quedan apuntados como 'Permitido' (se siguen midiendo).

    QUÉ APUNTA / BLOQUEA: un UPDATE de dbo.LinPedidoVta lanzado por Nesto viejo (fnEsNestoViejo() = 1) desde la propia sentencia del
    cliente (TRIGGER_NESTLEVEL() = 1) que CAMBIA Recoger en alguna fila (ISNULL(antes) <> ISNULL(después)). En Bloqueo, la sentencia
    entera se deshace (ROLLBACK), como los demás bloqueos de #590.
    QUÉ NO: la API (EntityFramework / «Pagar todo y servir lo que falta» / el picking con «Todo ahora», GeneradorPendientes), Nesto nuevo,
    SSMS, sa, el Agente y Hangfire (fnEsNestoViejo() = 0 -> RETURN en la primera línea); un UPDATE que no lleva Recoger en el SET (sale sin
    mirar filas); un UPDATE que deja Recoger igual; INSERT y DELETE; lo que cambie otro desencadenador en cadena.

    RIESGO (sin comprobar, no se ha podido consultar producción): un procedimiento prd… que Nesto viejo llame directamente y que cambie
    Recoger corre con TRIGGER_NESTLEVEL() = 1 y contaría como «a mano» (en Sombra solo se apunta; en Bloqueo SE PARARÍA). El «Pedido por»
    del Detalle lo distingue («exec prd…»). Antes de pasar a Bloqueo, mirar qué objetos escriben Recoger:
        SELECT o.type_desc, OBJECT_NAME(m.object_id) AS Objeto
        FROM sys.sql_modules m INNER JOIN sys.objects o ON o.object_id = m.object_id
        WHERE LOWER(m.definition) LIKE '%recoger%' AND LOWER(m.definition) LIKE '%linpedidovta%'
        ORDER BY o.type_desc, Objeto;
      y en el rastro de la sombra, las filas cuyo Detalle lleve «Pedido por: exec»:
        SELECT TOP 100 Fecha, Usuario, Clave, Detalle FROM dbo.NestoViejoSombra
        WHERE Operacion = 'RecogerLinea' AND Detalle LIKE '%Pedido por: exec%' ORDER BY Id DESC;
    (prdCrearAlbaránVta tenía una regla que ponía Recoger = 0, DESACTIVADA el 28/09/26: ver Scripts/Issue729_prdCrearAlbaranVta_ReservasEmpresa1.sql.)

    CONVIVENCIA: trgLinPedidoVtaUpd (que prohíbe cambiar Recoger con picking) sigue igual; trgLinPedidoVtaNestoViejoLineas y
    trgLinPedidoVtaNestoViejoOtroAlmacen (#590) también. Este no escribe en LinPedidoVta y no pide orden (AFTER UPDATE, sin «First»): si
    bloquea, el ROLLBACK deshace también lo que hubieran hecho los demás.
    RENDIMIENTO: para todo lo que no es Nesto viejo, una función que solo mira APP_NAME(). Siendo Nesto viejo, un UPDATE sin Recoger en
    el SET sale en la segunda comprobación. El lote del cliente (sys.dm_exec_input_buffer de la propia sesión) solo se lee para apuntar.

    PRUEBA (tras lanzarlo): conexión de SSMS con «Opciones > Parámetros de conexión adicionales»: Application Name=Nesto
        BEGIN TRAN;
        DECLARE @orden int = (SELECT TOP (1) [Nº Orden] FROM dbo.LinPedidoVta WHERE Empresa = '1' AND TipoLinea = 1 AND Cantidad > 1
                              AND Estado = 1 AND ISNULL(Picking, 0) = 0 AND Recoger = 0 ORDER BY [Nº Orden] DESC);
        UPDATE dbo.LinPedidoVta SET Recoger = 1 WHERE [Nº Orden] = @orden;
        SELECT TOP 5 * FROM dbo.NestoViejoSombra WHERE Operacion = 'RecogerLinea' ORDER BY Id DESC;  -- 'Sombra' (o el error en Bloqueo)
        IF @@TRANCOUNT > 0 ROLLBACK;
      (En Sombra, el ROLLBACK de la prueba se lleva también la fila del rastro: es lo esperado.)
*/
USE NV;
GO
SET NOCOUNT ON;
SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
GO
IF OBJECT_ID(N'dbo.fnEsNestoViejo') IS NULL OR OBJECT_ID(N'dbo.fnNestoViejoModo') IS NULL
   OR OBJECT_ID(N'dbo.fnNestoViejoPermitido') IS NULL OR OBJECT_ID(N'dbo.NestoViejoSombra') IS NULL
BEGIN
    RAISERROR(N'Falta Issue590_fnEsNestoViejo.sql: lánzalo antes y vuelve a lanzar este. No se ha tocado nada.', 16, 1);
    SET NOEXEC ON;   -- el resto del script ya no se ejecuta
END
GO

-- ANTES
SELECT 'ANTES' Momento, t.name, t.is_disabled, te.type_desc AS Evento, te.is_first, te.is_last
FROM sys.triggers t INNER JOIN sys.trigger_events te ON te.object_id = t.object_id
WHERE t.parent_id = OBJECT_ID(N'dbo.LinPedidoVta')
ORDER BY t.name, te.type_desc;
SELECT 'ANTES' Momento, Empresa, Clave, Usuario, Valor FROM ParametrosUsuario WHERE Empresa = '1' AND Clave LIKE 'NestoViejo[_]RecogerLinea%';
GO

-- 1) Filas: modo Sombra, «(defecto)» sin permiso y las dos excepciones de Carlos (si ya existen, NO se tocan)
IF NOT EXISTS (SELECT 1 FROM ParametrosUsuario WHERE Empresa = '1' AND Clave = 'NestoViejo_RecogerLinea_Modo' AND Usuario = '(defecto)')
    INSERT INTO ParametrosUsuario (Empresa, Clave, Usuario, Valor, Usuario2, [Fecha Modificación])
    VALUES ('1', 'NestoViejo_RecogerLinea_Modo', '(defecto)', 'Sombra', 'Novedad 1564', GETDATE());
IF NOT EXISTS (SELECT 1 FROM ParametrosUsuario WHERE Empresa = '1' AND Clave = 'NestoViejo_RecogerLinea' AND Usuario = '(defecto)')
    INSERT INTO ParametrosUsuario (Empresa, Clave, Usuario, Valor, Usuario2, [Fecha Modificación])
    VALUES ('1', 'NestoViejo_RecogerLinea', '(defecto)', '0', 'Novedad 1564', GETDATE());
IF NOT EXISTS (SELECT 1 FROM ParametrosUsuario WHERE Empresa = '1' AND Clave = 'NestoViejo_RecogerLinea' AND RTRIM(Usuario) = 'Alfredo')
    INSERT INTO ParametrosUsuario (Empresa, Clave, Usuario, Valor, Usuario2, [Fecha Modificación])
    VALUES ('1', 'NestoViejo_RecogerLinea', 'Alfredo', '1', 'Novedad 1564', GETDATE());
IF NOT EXISTS (SELECT 1 FROM ParametrosUsuario WHERE Empresa = '1' AND Clave = 'NestoViejo_RecogerLinea' AND RTRIM(Usuario) = 'Santiago')
    INSERT INTO ParametrosUsuario (Empresa, Clave, Usuario, Valor, Usuario2, [Fecha Modificación])
    VALUES ('1', 'NestoViejo_RecogerLinea', 'Santiago', '1', 'Novedad 1564', GETDATE());
GO

-- 2) El desencadenador
CREATE OR ALTER TRIGGER dbo.trgLinPedidoVtaNestoViejoRecoger ON dbo.LinPedidoVta
AFTER UPDATE
AS
BEGIN
    -- Novedad 1564 (10/12/26): Recoger a mano desde Nesto viejo, solo Alfredo y Santiago; en Sombra solo se apunta (para medir).
    IF dbo.fnEsNestoViejo() = 0 RETURN;     -- API, Nesto nuevo, SSMS, sa, jobs: nada más (primera línea a propósito)
    IF NOT UPDATE(Recoger) RETURN;          -- el SET no lleva Recoger
    IF TRIGGER_NESTLEVEL() > 1 RETURN;      -- lo cambia otro desencadenador en cadena, no la sentencia de Nesto viejo
    SET NOCOUNT ON;

    DECLARE @cambios TABLE (Clave nvarchar(100), Detalle nvarchar(2000));
    INSERT @cambios (Clave, Detalle)
    SELECT TOP (200)
           LEFT(RTRIM(i.Empresa) + N'/' + CONVERT(nvarchar(12), i.Número) + N'/' + CONVERT(nvarchar(12), i.[Nº Orden]), 100),
           N'RECOGER ' + ISNULL(RTRIM(i.Producto), N'') + N' ' + ISNULL(CONVERT(nvarchar(12), d.Recoger), N'NULL')
               + N'->' + ISNULL(CONVERT(nvarchar(12), i.Recoger), N'NULL')
               + N' de ' + ISNULL(CONVERT(nvarchar(12), i.Cantidad), N'NULL')
               + N' alm ' + ISNULL(RTRIM(i.Almacén), N'') + N' estado ' + CONVERT(nvarchar(6), i.Estado)
               + CASE WHEN i.YaFacturado = 1 THEN N' yaFacturado' ELSE N'' END
               + N' cliente ' + ISNULL(RTRIM(i.[Nº Cliente]), N'') + N'/' + ISNULL(RTRIM(i.Contacto), N'')
    FROM inserted i
    INNER JOIN deleted d ON d.Empresa = i.Empresa AND d.Número = i.Número AND d.[Nº Orden] = i.[Nº Orden]
    WHERE ISNULL(d.Recoger, -2147483648) <> ISNULL(i.Recoger, -2147483648);
    IF NOT EXISTS (SELECT 1 FROM @cambios) RETURN;   -- Recoger en el SET pero sin cambiar

    -- Qué mandó Nesto viejo (el principio del lote o de la llamada): distingue un cambio a mano de un procedimiento prd…
    DECLARE @pedidoPor nvarchar(300);
    SELECT @pedidoPor = LEFT(REPLACE(REPLACE(b.event_info, NCHAR(13), N' '), NCHAR(10), N' '), 300)
    FROM sys.dm_exec_input_buffer(@@SPID, NULL) b;
    UPDATE @cambios SET Detalle = LEFT(Detalle + N' | Pedido por: ' + ISNULL(@pedidoPor, N'?'), 2000);

    DECLARE @modo varchar(10) = dbo.fnNestoViejoModo('RecogerLinea');
    DECLARE @permitido bit = dbo.fnNestoViejoPermitido('RecogerLinea');

    IF @modo = 'Bloqueo' AND @permitido = 0
    BEGIN
        RAISERROR (N'La columna «recoger» ya no se escribe a mano. Si la clienta paga todo y se lleva solo lo que hay, use «Pagar todo y servir lo que falta» en el pedido de Nesto (Ventas › Pedidos). Si es un caso especial, avise a Alfredo o a Santiago.', 16, 1);
        ROLLBACK TRANSACTION;
        -- Tras el ROLLBACK del desencadenador, esto ya no se deshace: queda el rastro del intento.
        INSERT INTO dbo.NestoViejoSombra (Operacion, Resultado, Tabla, Clave, Detalle)
        SELECT 'RecogerLinea', 'Bloqueado', 'LinPedidoVta', Clave, Detalle FROM @cambios;
        RETURN;
    END

    INSERT INTO dbo.NestoViejoSombra (Operacion, Resultado, Tabla, Clave, Detalle)
    SELECT 'RecogerLinea', CASE WHEN @modo = 'Bloqueo' THEN 'Permitido' ELSE 'Sombra' END, 'LinPedidoVta', Clave, Detalle FROM @cambios;
END
GO

-- DESPUÉS: trgLinPedidoVtaNestoViejoRecoger creado y activo; los demás, sin cambios
SELECT 'DESPUES' Momento, t.name, t.is_disabled, t.modify_date, te.type_desc AS Evento, te.is_first, te.is_last
FROM sys.triggers t INNER JOIN sys.trigger_events te ON te.object_id = t.object_id
WHERE t.parent_id = OBJECT_ID(N'dbo.LinPedidoVta')
ORDER BY t.name, te.type_desc;
SELECT 'DESPUES' Momento, Empresa, Clave, Usuario, Valor FROM ParametrosUsuario WHERE Empresa = '1' AND Clave LIKE 'NestoViejo[_]RecogerLinea%';
GO
SET NOEXEC OFF;
GO

-- SEGUIMIENTO (medir mientras se permite):
-- SELECT TOP 100 * FROM dbo.NestoViejoSombra WHERE Operacion = 'RecogerLinea' ORDER BY Id DESC;
-- SELECT CAST(Fecha AS date) Dia, Usuario, Resultado, COUNT(*) Cambios
-- FROM dbo.NestoViejoSombra WHERE Operacion = 'RecogerLinea' GROUP BY CAST(Fecha AS date), Usuario, Resultado ORDER BY 1 DESC, 2;
-- Y los de la API (el botón de Nesto), para comparar: SELECT Fecha, Usuario, Anterior, Nuevo FROM dbo.Modificaciones WHERE Tabla = 'PedidoRecogerTienda' ORDER BY id DESC;

/* VUELTA ATRÁS completa (el interruptor de arriba suele bastar):
DROP TRIGGER IF EXISTS dbo.trgLinPedidoVtaNestoViejoRecoger;
DELETE FROM ParametrosUsuario WHERE Empresa = '1' AND Clave IN ('NestoViejo_RecogerLinea', 'NestoViejo_RecogerLinea_Modo');
*/
