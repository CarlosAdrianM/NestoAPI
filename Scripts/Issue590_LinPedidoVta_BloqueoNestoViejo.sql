/*
    NestoAPI#590 (Carlos 03/12/26: «Bloquear líneas ya»): Nesto viejo ya no mete líneas de PRODUCTO en los pedidos de venta.
    Caso: del 1 al 2 de diciembre entraron 17 líneas en las tiendas con descuentos de la campaña «Black Friday 2026» ya caducada:
    las filas de DescuentosProducto tienen FechaHasta 30/11, pero Nesto viejo (VB6, escribe directo en la BD con el login de
    Windows, APP_NAME() = 'Nesto') no mira la fecha. Nesto (Ventas › Pedidos) pasa por la API, que sí la mira.
    Requiere antes Issue590_fnEsNestoViejo.sql. Como sa en NV. Se puede lanzar entero y repetir (idempotente). NO lo lanza Claude.

    EMPIEZA EN MODO SOMBRA (Carlos 03/12/26: «lo dejamos en sombra un par de días»; solo apunta, no rechaza nada). EN MODO BLOQUEO: desde Nesto viejo no se guarda la línea y sale el mensaje
        «Las líneas de pedido ya solo se pueden meter desde Nesto (Ventas › Pedidos). Si no puede hacer algo allí, avise a Informática.»
    Cada intento queda en dbo.NestoViejoSombra (Operacion 'LineasPedido').
    INTERRUPTOR (pasa a solo apuntar, una línea):
        UPDATE ParametrosUsuario SET Valor = 'Sombra',  [Fecha Modificación] = GETDATE() WHERE Empresa = '1' AND Usuario = '(defecto)' AND Clave = 'NestoViejo_LineasPedido_Modo';
    VOLVER A BLOQUEAR:
        UPDATE ParametrosUsuario SET Valor = 'Bloqueo', [Fecha Modificación] = GETDATE() WHERE Empresa = '1' AND Usuario = '(defecto)' AND Clave = 'NestoViejo_LineasPedido_Modo';
    Apagado total (ni bloquea ni apunta):
        DISABLE TRIGGER dbo.trgLinPedidoVtaNestoViejoLineas ON dbo.LinPedidoVta;
      (y para volver: ENABLE TRIGGER dbo.trgLinPedidoVtaNestoViejoLineas ON dbo.LinPedidoVta;). El interruptor general de TODOS los
      bloqueos de Nesto viejo sigue siendo el de Issue590_fnEsNestoViejo.sql (fnEsNestoViejo con RETURN 0).
    Excepción para un usuario (sigue pudiendo en modo Bloqueo, y queda apuntado como 'Permitido'):
        INSERT INTO ParametrosUsuario (Empresa, Clave, Usuario, Valor, Usuario2, [Fecha Modificación])
        VALUES ('1', 'NestoViejo_LineasPedido', 'Alfredo', '1', 'NestoAPI#590', GETDATE());

    QUÉ BLOQUEA: un INSERT en dbo.LinPedidoVta lanzado por Nesto viejo (fnEsNestoViejo() = 1) desde la propia sentencia del cliente
    (TRIGGER_NESTLEVEL() = 1) con alguna línea de PRODUCTO (TipoLinea = 1) de cantidad POSITIVA. La sentencia entera (con todas sus
    filas) se deshace: ROLLBACK de la transacción, como los demás bloqueos de #590.
    QUÉ NO BLOQUEA:
      - las líneas negativas (abonos y devoluciones: Alfredo y Santiago los siguen haciendo por Nesto viejo) ni las de cantidad 0/NULL;
      - las líneas de texto (TipoLinea 0), cuenta contable (2: portes, 624…) e inmovilizado (3), ni las de TipoLinea NULL;
      - UPDATE ni DELETE (un UPDATE solo se APUNTA, nunca se para: ver «AGUJERO POSIBLE» más abajo);
      - lo que inserte otro desencadenador en cadena (TRIGGER_NESTLEVEL() > 1);
      - la API, Nesto nuevo, SSMS, sa, el Agente y los jobs de Hangfire (primera línea: fnEsNestoViejo() = 0 -> RETURN).

    OPERACIONES DE NESTO VIEJO QUE PODRÍAN QUEDARSE PARADAS SIN QUE EL USUARIO «META UNA LÍNEA» (deducidas del código y de los scripts;
    NO se ha podido consultar producción). TRIGGER_NESTLEVEL() solo cuenta DESENCADENADORES: un procedimiento prd… que Nesto viejo
    llama directamente y que inserta líneas corre con TRIGGER_NESTLEVEL() = 1 y SE BLOQUEA como si fuera una línea metida a mano.
      1. Meter una línea (también en presupuestos y en las tiendas) y el regalo de una oferta que Nesto viejo añade al grabarla: es lo
         que se quiere parar.
      2. Copiar un pedido o duplicar líneas en positivo: prdInsertarCopiaLineaVta existe e inserta en LinPedidoVta
         (Issue577_LinPedidoVtaFechaCreacion.sql). Copiar una factura para ABONARLA (en negativo) no se para.
      3. Partir una línea al servir solo una parte (la parte pendiente nace como línea nueva positiva; en la API es
         GestorPedidosVenta.DividirLinea, en Nesto viejo no se sabe con qué). Hoy el picking y la preparación van por la API/Ariadna.
      4. Crear un albarán desde Nesto viejo: prdCrearAlbaranVta llama a prdAgruparOfertasPedido («juntar las ofertas»). Si ese
         procedimiento junta insertando una línea nueva (en vez de UPDATE + DELETE), el albarán desde Nesto viejo FALLARÍA. Sin comprobar:
         no está su definición en el repositorio. ES EL RIESGO MÁS SERIO.
      5. Agrupar albaranes / fin de mes (prdAgruparAlbaranesVta): ya bloqueado desde Nesto viejo por #898 (NestoViejo_FinDeMes); solo
         importaría a quien tenga esa excepción, si el procedimiento mueve líneas insertándolas.
      6. Facturar desde Nesto viejo (prdCrearFacturaVta) y, si Nesto viejo traspasa a la empresa espejo insertando las líneas en la 3,
         ese traspaso. El traspaso de la API (ServicioTraspasoEmpresa, EF) no pasa por aquí.
      7. Unir pedidos o pasar líneas de un pedido a otro en Nesto viejo, si copia + borra en vez de cambiar el número.
      8. Un abono «con cambio» (la devolución en negativo y el producto que se lleva en positivo en la MISMA sentencia): se para entero;
         en sentencias separadas, solo la positiva.
    No afectan: portes (TipoLinea 2), textos (0), lo que hagan los desencadenadores de otras tablas, lo que pase por la API.

    COMPROBACIÓN ANTES DE LANZARLO (solo lectura; o dejarlo en Sombra un día con el interruptor de arriba y mirar el rastro):
      a) Qué procedimientos y disparadores insertan en LinPedidoVta (sobrecuenta: también salen los que insertan en una temporal
         «FROM LinPedidoVta»; mirar a mano los que salgan, sobre todo prdAgruparOfertasPedido, prdInsertarCopiaLineaVta y prdCrearFacturaVta):
            SELECT o.type_desc, OBJECT_NAME(m.object_id) AS Objeto
            FROM sys.sql_modules m INNER JOIN sys.objects o ON o.object_id = m.object_id
            WHERE LOWER(m.definition) LIKE '%insert%linpedidovta%'
            ORDER BY o.type_desc, Objeto;
            -- y, para el más dudoso:  EXEC sp_helptext 'prdAgruparOfertasPedido';
      b) Si aún quedan los .xel de la sombra de escrituras de Nesto viejo (Issue590_SombraEscriturasNestoViejo_XE.sql, 09-16/11/26):
         qué procedimientos lanzados por Nesto viejo insertaron líneas (Objeto = el procedimiento; vacío = sentencia del cliente). Fuera
         de horario: lee los ficheros.
            ;WITH xe AS (
                SELECT CAST(f.event_data AS xml) AS x
                FROM sys.fn_xe_file_target_read_file(N'Issue590_SombraEscriturasNestoViejo*.xel', NULL, NULL, NULL) f
                WHERE CAST(f.event_data AS nvarchar(max)) LIKE N'%insert%linpedidovta%')
            SELECT x.value('(event/@name)[1]', 'varchar(40)') AS Evento,
                   x.value('(event/data[@name="object_name"]/value)[1]', 'nvarchar(256)') AS Objeto,
                   COUNT(*) AS Veces,
                   COUNT(DISTINCT x.value('(event/action[@name="server_principal_name"]/value)[1]', 'nvarchar(128)')) AS Usuarios,
                   MIN(LEFT(x.value('(event/data[@name="statement"]/value)[1]', 'nvarchar(max)'), 300)) AS Ejemplo
            FROM xe GROUP BY x.value('(event/@name)[1]', 'varchar(40)'), x.value('(event/data[@name="object_name"]/value)[1]', 'nvarchar(256)')
            ORDER BY Veces DESC;
      c) Tras lanzarlo: lo bloqueado, con la orden que mandó Nesto viejo (el «Pedido por» de cada fila del rastro lleva el principio
         del lote del cliente: «INSERT …», «exec prdX …»). Una fila con «prd» es una operación de la lista de arriba, no una línea a mano:
            SELECT TOP 200 Fecha, Usuario, Resultado, Clave, Detalle FROM dbo.NestoViejoSombra WHERE Operacion = 'LineasPedido' ORDER BY Id DESC;

    AGUJERO POSIBLE (por eso el UPDATE se apunta, sin bloquear): si Nesto viejo da de alta la línea vacía (sin cantidad o sin tipo) y
    luego la rellena con un UPDATE (como hace con la cabecera del pedido, ver Issue590_PlazosPagoPedido_BloqueoNestoViejo.sql), el INSERT
    no tiene nada que parar. Para verlo, el UPDATE de Nesto viejo que convierte una línea en producto con cantidad positiva (antes no lo
    era) se apunta como 'Sombra' con «RELLENA» en el detalle. Si el primer día salen filas «RELLENA» y ninguna «ALTA» bloqueada, el
    bloqueo no está parando nada y hay que pensar otra cosa (Carlos decidió no bloquear UPDATE).

    RENDIMIENTO: para todo lo que no es Nesto viejo, el coste es una función que solo mira APP_NAME(). Siendo Nesto viejo, un INSERT
    sin líneas de producto positivas sale tras un EXISTS sobre «inserted»; un UPDATE que no lleva Cantidad ni TipoLinea en el SET sale
    sin mirar filas. El lote del cliente (sys.dm_exec_input_buffer de la propia sesión, que no pide permisos) solo se lee para apuntar.
    CONVIVENCIA con los disparadores de LinPedidoVta: trgLinPedidoVtaUpd (FOR INSERT, UPDATE), trgLinPedidoVtaDlt (FOR DELETE) y
    trgLinPedidoVtaNestoViejoOtroAlmacen (AFTER UPDATE, DELETE; #590 26/11/26). Este se pone el PRIMERO en INSERT
    (sp_settriggerorder) si ningún otro lo es, para parar antes de que trgLinPedidoVtaUpd haga su trabajo; si ya hay uno «First» en
    INSERT, no se toca y este corre en el orden que decida SQL Server (da igual: el ROLLBACK deshace también lo que hubieran hecho los
    otros). ALTER TRIGGER quita el orden, así que cada vez que se lanza el script se vuelve a poner. El UPDATE en cadena que hagan los
    demás disparadores no le afecta (TRIGGER_NESTLEVEL() > 1) y él no escribe en LinPedidoVta.

    PRUEBA (tras lanzarlo): conexión de SSMS con «Opciones > Parámetros de conexión adicionales»: Application Name=Nesto
        BEGIN TRAN;
        -- copia de una línea de producto positiva de un pedido pendiente reciente: tiene que dar el error «Las líneas de pedido ya solo se
        -- pueden meter desde Nesto…» y no insertar nada. Si el INSERT diera otro error (columnas), copiar a mano una línea cualquiera.
        DECLARE @orden int = (SELECT TOP (1) [Nº Orden] FROM dbo.LinPedidoVta WHERE Empresa = '1' AND TipoLinea = 1 AND Cantidad > 0 AND Estado = -1 ORDER BY [Nº Orden] DESC);
        INSERT INTO dbo.LinPedidoVta (Empresa, Número, [Nº Cliente], Contacto, TipoLinea, Producto, Almacén, [Fecha Entrega], Texto, Cantidad,
                                      Precio, IVA, PorcentajeIVA, PorcentajeRE, Bruto, DescuentoCliente, DescuentoProducto, Descuento, DescuentoPP,
                                      SumaDescuentos, ImporteDto, [Base Imponible], ImporteIVA, ImporteRE, Total, [Aplicar Dto], Delegación,
                                      [Forma Venta], Estado, Grupo, SubGrupo, Familia, GeneraBonificación, YaFacturado, VtoBueno, Coste, Reponer,
                                      Recoger, LineaParcial, Usuario, [Fecha Modificación])
        SELECT Empresa, Número, [Nº Cliente], Contacto, TipoLinea, Producto, Almacén, [Fecha Entrega], Texto, Cantidad,
               Precio, IVA, PorcentajeIVA, PorcentajeRE, Bruto, DescuentoCliente, DescuentoProducto, Descuento, DescuentoPP,
               SumaDescuentos, ImporteDto, [Base Imponible], ImporteIVA, ImporteRE, Total, [Aplicar Dto], Delegación,
               [Forma Venta], Estado, Grupo, SubGrupo, Familia, GeneraBonificación, YaFacturado, VtoBueno, Coste, Reponer,
               Recoger, LineaParcial, Usuario, GETDATE()
        FROM dbo.LinPedidoVta WHERE [Nº Orden] = @orden;
        IF @@TRANCOUNT > 0 ROLLBACK;
        SELECT TOP 5 * FROM dbo.NestoViejoSombra WHERE Operacion = 'LineasPedido' ORDER BY Id DESC;   -- 'Bloqueado'
      Y la negativa tiene que pasar (dentro de una transacción que se deshace): el mismo INSERT con «-Cantidad» en vez de «Cantidad»
      no da error ni apunta nada (antes del ROLLBACK, @@TRANCOUNT = 1 y la fila está).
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
SELECT 'ANTES' Momento, Empresa, Clave, Usuario, Valor FROM ParametrosUsuario WHERE Empresa = '1' AND Clave LIKE 'NestoViejo[_]LineasPedido%';
GO

-- 1) Filas «(defecto)»: modo Sombra (Carlos 03/12/26: un par de días apuntando antes de bloquear) y sin excepciones (si ya existen, NO se tocan)
IF NOT EXISTS (SELECT 1 FROM ParametrosUsuario WHERE Empresa = '1' AND Clave = 'NestoViejo_LineasPedido_Modo' AND Usuario = '(defecto)')
    INSERT INTO ParametrosUsuario (Empresa, Clave, Usuario, Valor, Usuario2, [Fecha Modificación])
    VALUES ('1', 'NestoViejo_LineasPedido_Modo', '(defecto)', 'Sombra', 'NestoAPI#590', GETDATE());
IF NOT EXISTS (SELECT 1 FROM ParametrosUsuario WHERE Empresa = '1' AND Clave = 'NestoViejo_LineasPedido' AND Usuario = '(defecto)')
    INSERT INTO ParametrosUsuario (Empresa, Clave, Usuario, Valor, Usuario2, [Fecha Modificación])
    VALUES ('1', 'NestoViejo_LineasPedido', '(defecto)', '0', 'NestoAPI#590', GETDATE());
GO

-- 2) El desencadenador
CREATE OR ALTER TRIGGER dbo.trgLinPedidoVtaNestoViejoLineas ON dbo.LinPedidoVta
AFTER INSERT, UPDATE
AS
BEGIN
    -- NestoAPI#590 03/12/26: las líneas de producto (positivas) solo se meten desde Nesto (API). Abonos, textos, portes, UPDATE y
    -- DELETE, no.
    IF dbo.fnEsNestoViejo() = 0 RETURN;     -- API, Nesto nuevo, SSMS, sa, jobs: nada más (primera línea a propósito)
    IF TRIGGER_NESTLEVEL() > 1 RETURN;      -- lo inserta otro desencadenador en cadena, no la sentencia de Nesto viejo
    SET NOCOUNT ON;

    DECLARE @esUpdate bit = CASE WHEN EXISTS (SELECT 1 FROM deleted) THEN 1 ELSE 0 END;
    DECLARE @cambios TABLE (Clave nvarchar(100), Detalle nvarchar(2000));

    IF @esUpdate = 0
    BEGIN
        IF NOT EXISTS (SELECT 1 FROM inserted WHERE TipoLinea = 1 AND Cantidad > 0) RETURN;   -- abonos, textos, portes: nada
        INSERT @cambios (Clave, Detalle)
        SELECT TOP (200)
               LEFT(RTRIM(i.Empresa) + N'/' + CONVERT(nvarchar(12), i.Número) + N'/' + CONVERT(nvarchar(12), i.[Nº Orden]), 100),
               N'ALTA ' + ISNULL(RTRIM(i.Producto), N'') + N' x' + CONVERT(nvarchar(12), i.Cantidad)
                   + N' a ' + ISNULL(CONVERT(nvarchar(30), i.Precio), N'?')
                   + CASE WHEN ISNULL(i.Descuento, 0) <> 0 THEN N' dto ' + CONVERT(nvarchar(30), i.Descuento) ELSE N'' END
                   + CASE WHEN ISNULL(i.DescuentoProducto, 0) <> 0 THEN N' dtoProducto ' + CONVERT(nvarchar(30), i.DescuentoProducto) ELSE N'' END
                   + N' alm ' + ISNULL(RTRIM(i.Almacén), N'') + N' estado ' + CONVERT(nvarchar(6), i.Estado)
                   + N' cliente ' + ISNULL(RTRIM(i.[Nº Cliente]), N'') + N'/' + ISNULL(RTRIM(i.Contacto), N'')
        FROM inserted i
        WHERE i.TipoLinea = 1 AND i.Cantidad > 0;
    END
    ELSE
    BEGIN
        -- UPDATE: NUNCA se bloquea. Solo se apunta la línea que pasa a ser de producto con cantidad positiva (alta en dos pasos).
        IF NOT UPDATE(Cantidad) AND NOT UPDATE(TipoLinea) RETURN;
        INSERT @cambios (Clave, Detalle)
        SELECT TOP (200)
               LEFT(RTRIM(i.Empresa) + N'/' + CONVERT(nvarchar(12), i.Número) + N'/' + CONVERT(nvarchar(12), i.[Nº Orden]), 100),
               N'RELLENA (no se bloquea) ' + ISNULL(RTRIM(i.Producto), N'') + N' x' + ISNULL(CONVERT(nvarchar(12), d.Cantidad), N'NULL')
                   + N'->' + CONVERT(nvarchar(12), i.Cantidad) + N' tipo ' + ISNULL(CONVERT(nvarchar(4), d.TipoLinea), N'NULL') + N'->1'
                   + N' alm ' + ISNULL(RTRIM(i.Almacén), N'') + N' estado ' + CONVERT(nvarchar(6), i.Estado)
        FROM inserted i
        INNER JOIN deleted d ON d.Empresa = i.Empresa AND d.Número = i.Número AND d.[Nº Orden] = i.[Nº Orden]
        WHERE i.TipoLinea = 1 AND i.Cantidad > 0
          AND NOT (ISNULL(d.TipoLinea, 255) = 1 AND ISNULL(d.Cantidad, 0) > 0);
        IF NOT EXISTS (SELECT 1 FROM @cambios) RETURN;
    END

    -- Qué mandó Nesto viejo (el principio del lote o de la llamada): distingue una línea a mano de un procedimiento prd…
    DECLARE @pedidoPor nvarchar(300);
    SELECT @pedidoPor = LEFT(REPLACE(REPLACE(b.event_info, NCHAR(13), N' '), NCHAR(10), N' '), 300)
    FROM sys.dm_exec_input_buffer(@@SPID, NULL) b;
    UPDATE @cambios SET Detalle = LEFT(Detalle + N' | Pedido por: ' + ISNULL(@pedidoPor, N'?'), 2000);

    IF @esUpdate = 1
    BEGIN
        INSERT INTO dbo.NestoViejoSombra (Operacion, Resultado, Tabla, Clave, Detalle)
        SELECT 'LineasPedido', 'Sombra', 'LinPedidoVta', Clave, Detalle FROM @cambios;
        RETURN;
    END

    DECLARE @modo varchar(10) = dbo.fnNestoViejoModo('LineasPedido');
    DECLARE @permitido bit = dbo.fnNestoViejoPermitido('LineasPedido');

    IF @modo = 'Bloqueo' AND @permitido = 0
    BEGIN
        RAISERROR (N'Las líneas de pedido ya solo se pueden meter desde Nesto (Ventas › Pedidos). Si no puede hacer algo allí, avise a Informática.', 16, 1);
        ROLLBACK TRANSACTION;
        -- Tras el ROLLBACK del desencadenador, esto ya no se deshace: queda el rastro del intento.
        INSERT INTO dbo.NestoViejoSombra (Operacion, Resultado, Tabla, Clave, Detalle)
        SELECT 'LineasPedido', 'Bloqueado', 'LinPedidoVta', Clave, Detalle FROM @cambios;
        RETURN;
    END

    INSERT INTO dbo.NestoViejoSombra (Operacion, Resultado, Tabla, Clave, Detalle)
    SELECT 'LineasPedido', CASE WHEN @modo = 'Bloqueo' THEN 'Permitido' ELSE 'Sombra' END, 'LinPedidoVta', Clave, Detalle FROM @cambios;
END
GO

-- 3) Orden: el primero en INSERT, salvo que ya haya otro «First» en INSERT (no se le quita a nadie). ALTER TRIGGER quita el orden.
IF NOT EXISTS (SELECT 1 FROM sys.triggers t INNER JOIN sys.trigger_events te ON te.object_id = t.object_id
               WHERE t.parent_id = OBJECT_ID(N'dbo.LinPedidoVta') AND te.type_desc = 'INSERT' AND te.is_first = 1
                 AND t.name <> N'trgLinPedidoVtaNestoViejoLineas')
    EXEC sp_settriggerorder @triggername = N'dbo.trgLinPedidoVtaNestoViejoLineas', @order = 'First', @stmttype = 'INSERT';
ELSE
    PRINT 'Ya hay otro disparador «First» en INSERT de LinPedidoVta: no se toca el orden.';
GO

-- DESPUÉS: trgLinPedidoVtaNestoViejoLineas creado y activo (First en INSERT si se pudo); los demás, sin cambios
SELECT 'DESPUES' Momento, t.name, t.is_disabled, t.modify_date, te.type_desc AS Evento, te.is_first, te.is_last
FROM sys.triggers t INNER JOIN sys.trigger_events te ON te.object_id = t.object_id
WHERE t.parent_id = OBJECT_ID(N'dbo.LinPedidoVta')
ORDER BY t.name, te.type_desc;
SELECT 'DESPUES' Momento, Empresa, Clave, Usuario, Valor FROM ParametrosUsuario WHERE Empresa = '1' AND Clave LIKE 'NestoViejo[_]LineasPedido%';
GO
SET NOEXEC OFF;
GO

-- SEGUIMIENTO:
-- SELECT TOP 100 * FROM dbo.NestoViejoSombra WHERE Operacion = 'LineasPedido' ORDER BY Id DESC;
-- SELECT CAST(Fecha AS date) Dia, Resultado, COUNT(*) Filas, COUNT(DISTINCT Usuario) Usuarios
-- FROM dbo.NestoViejoSombra WHERE Operacion = 'LineasPedido' GROUP BY CAST(Fecha AS date), Resultado ORDER BY 1 DESC, 2;

/* VUELTA ATRÁS completa (el interruptor de arriba suele bastar):
DROP TRIGGER IF EXISTS dbo.trgLinPedidoVtaNestoViejoLineas;
*/
