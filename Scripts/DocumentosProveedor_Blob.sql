/*
    Documentos de proveedor en el blob, corte 1 (Carlos 10/12/26). SCRIPT A. SIN LANZAR: lo lanza Carlos.

    dbo.PedidosCompraAdjuntos se queda con su nombre (hay código y filas), pero pasa a ser LA TABLA DE DOCUMENTOS DE PROVEEDOR:
      - El documento es la factura del proveedor (o rectificativa, albarán, otro), anclado por Empresa + Proveedor + NumeroDocumentoProv (el
        número ENTERO del proveedor, nvarchar(50)); encima, enlaces opcionales a Pedido (ahora NULL-able), FacturaCmp y Asiento.
      - El PDF va al blob (contenedor privado «documentos-proveedor», ruta {empresa}/{yyyy}/{huella}.{ext}): Contenedor y RutaBlob. Contenido
        pasa a NULL-able y se vacía con POST api/PedidosCompra/Adjuntos/Migrar; la columna se quita con DocumentosProveedor_QuitarContenido.sql.
        CHECK: Contenido o RutaBlob, al menos uno.
      - Ambito (texto libre, SIN CHECK): quién lo ve (Compras, Administracion, Profesores…; ParametrosUsuario «(defecto)»
        Compras.Documentos.Ambito.{Ambito}). Las filas que ya existen (las facturas de Meta y lo subido a mano) pasan a «Administracion».
      - Tipo (Factura/Rectificativa/Albaran/Otro, SIN CHECK), CorreoMensajeId (para cuando lleguen por correo).
      - Borrado LÓGICO: Borrado, BorradoPor, FechaBorrado, MotivoBorrado. Nunca se borra una fila ni un blob desde la API.
      - Rellena Proveedor desde su pedido (CabPedidoCmp.NºProveedor), NumeroDocumentoProv desde NumeroFacturaProveedor (el número entero
        FBADS-… de las de Meta), Tipo «Factura» y FacturaCmp (LinPedidoCmp.NºFactura de su pedido) en las de Meta. Asiento se queda NULL.

    Orden (docs/claude/compras.md): publicar la API → crear el contenedor «documentos-proveedor» (privado) → ESTE SCRIPT → Migrar con
    aplicar=false → Migrar con aplicar=true (las veces que haga falta) → DocumentosProveedor_QuitarContenido.sql.
    La API funciona antes y después de este script (lo detecta con COL_LENGTH, con caché de 5 minutos): antes, como siempre (PDF en la
    columna, todo «Administracion», sin quitar); después, el PDF al blob (sin cadena o sin contenedor, las subidas dan 503).

    Marca de «ya aplicado»: la columna RutaBlob (no existía). Cada paso es idempotente: se puede relanzar.
    Lanzar en SSMS contra NV como sa. GRANT: se añade UPDATE (el borrado lógico, la migración); se quita DELETE (nunca se borra).
*/
SET NOCOUNT ON;
USE NV;
GO

IF OBJECT_ID(N'dbo.PedidosCompraAdjuntos', N'U') IS NULL
BEGIN
    RAISERROR(N'Falta dbo.PedidosCompraAdjuntos: lance antes Scripts/PedidosCompraAdjuntos_FacturasMeta.sql.', 16, 1);
    SET NOEXEC ON;
END
GO

IF COL_LENGTH(N'dbo.PedidosCompraAdjuntos', N'RutaBlob') IS NOT NULL
    PRINT N'Ya aplicado (existe la columna RutaBlob): se repasan los pasos sin cambiar lo que ya está.';
GO

-- 1. Columnas nuevas (cada una en su lote, con EXEC: se usan en los lotes siguientes)
IF COL_LENGTH(N'dbo.PedidosCompraAdjuntos', N'Contenedor') IS NULL EXEC(N'ALTER TABLE dbo.PedidosCompraAdjuntos ADD Contenedor varchar(63) NULL');
GO
IF COL_LENGTH(N'dbo.PedidosCompraAdjuntos', N'RutaBlob') IS NULL EXEC(N'ALTER TABLE dbo.PedidosCompraAdjuntos ADD RutaBlob varchar(400) NULL');
GO
IF COL_LENGTH(N'dbo.PedidosCompraAdjuntos', N'Proveedor') IS NULL EXEC(N'ALTER TABLE dbo.PedidosCompraAdjuntos ADD Proveedor varchar(10) NULL');
GO
IF COL_LENGTH(N'dbo.PedidosCompraAdjuntos', N'NumeroDocumentoProv') IS NULL EXEC(N'ALTER TABLE dbo.PedidosCompraAdjuntos ADD NumeroDocumentoProv nvarchar(50) NULL');
GO
IF COL_LENGTH(N'dbo.PedidosCompraAdjuntos', N'FacturaCmp') IS NULL EXEC(N'ALTER TABLE dbo.PedidosCompraAdjuntos ADD FacturaCmp varchar(10) NULL');
GO
IF COL_LENGTH(N'dbo.PedidosCompraAdjuntos', N'Asiento') IS NULL EXEC(N'ALTER TABLE dbo.PedidosCompraAdjuntos ADD Asiento int NULL');
GO
IF COL_LENGTH(N'dbo.PedidosCompraAdjuntos', N'Tipo') IS NULL EXEC(N'ALTER TABLE dbo.PedidosCompraAdjuntos ADD Tipo varchar(20) NULL');
GO
-- NOT NULL con DEFAULT: las filas que ya existen quedan en «Administracion» (WITH VALUES)
IF COL_LENGTH(N'dbo.PedidosCompraAdjuntos', N'Ambito') IS NULL
    EXEC(N'ALTER TABLE dbo.PedidosCompraAdjuntos ADD Ambito varchar(30) NOT NULL CONSTRAINT DF_PedidosCompraAdjuntos_Ambito DEFAULT (''Administracion'') WITH VALUES');
GO
IF COL_LENGTH(N'dbo.PedidosCompraAdjuntos', N'CorreoMensajeId') IS NULL EXEC(N'ALTER TABLE dbo.PedidosCompraAdjuntos ADD CorreoMensajeId nvarchar(400) NULL');
GO
IF COL_LENGTH(N'dbo.PedidosCompraAdjuntos', N'Borrado') IS NULL
    EXEC(N'ALTER TABLE dbo.PedidosCompraAdjuntos ADD Borrado bit NOT NULL CONSTRAINT DF_PedidosCompraAdjuntos_Borrado DEFAULT (0) WITH VALUES');
GO
IF COL_LENGTH(N'dbo.PedidosCompraAdjuntos', N'BorradoPor') IS NULL EXEC(N'ALTER TABLE dbo.PedidosCompraAdjuntos ADD BorradoPor nvarchar(50) NULL');
GO
IF COL_LENGTH(N'dbo.PedidosCompraAdjuntos', N'FechaBorrado') IS NULL EXEC(N'ALTER TABLE dbo.PedidosCompraAdjuntos ADD FechaBorrado datetime NULL');
GO
IF COL_LENGTH(N'dbo.PedidosCompraAdjuntos', N'MotivoBorrado') IS NULL EXEC(N'ALTER TABLE dbo.PedidosCompraAdjuntos ADD MotivoBorrado nvarchar(300) NULL');
GO

-- 2. Contenido NULL-able (el PDF pasa al blob)
IF EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID(N'dbo.PedidosCompraAdjuntos') AND name = N'Contenido' AND is_nullable = 0)
BEGIN
    EXEC(N'ALTER TABLE dbo.PedidosCompraAdjuntos ALTER COLUMN Contenido varbinary(max) NULL');
    PRINT N'Contenido: ahora admite NULL.';
END
GO

-- 3. Pedido NULL-able (una factura de acreedor puede no tener pedido). El índice por pedido se quita y se vuelve a crear.
IF EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID(N'dbo.PedidosCompraAdjuntos') AND name = N'Pedido' AND is_nullable = 0)
BEGIN
    IF EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'dbo.PedidosCompraAdjuntos') AND name = N'IX_PedidosCompraAdjuntos_Pedido')
        DROP INDEX IX_PedidosCompraAdjuntos_Pedido ON dbo.PedidosCompraAdjuntos;
    ALTER TABLE dbo.PedidosCompraAdjuntos ALTER COLUMN Pedido int NULL;
    PRINT N'Pedido: ahora admite NULL.';
END
GO
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'dbo.PedidosCompraAdjuntos') AND name = N'IX_PedidosCompraAdjuntos_Pedido')
    CREATE INDEX IX_PedidosCompraAdjuntos_Pedido ON dbo.PedidosCompraAdjuntos (Empresa, Pedido);
GO

-- 4. Restricciones (después de las columnas, en su propio lote)
-- (si ya se lanzó el script B no hay columna Contenido ni hace falta: allí la restricción es CK_PedidosCompraAdjuntos_ConRuta)
IF COL_LENGTH(N'dbo.PedidosCompraAdjuntos', N'Contenido') IS NOT NULL
   AND NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE parent_object_id = OBJECT_ID(N'dbo.PedidosCompraAdjuntos') AND name = N'CK_PedidosCompraAdjuntos_ContenidoORuta')
    EXEC(N'ALTER TABLE dbo.PedidosCompraAdjuntos WITH CHECK ADD CONSTRAINT CK_PedidosCompraAdjuntos_ContenidoORuta CHECK (Contenido IS NOT NULL OR RutaBlob IS NOT NULL)');
GO
IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE parent_object_id = OBJECT_ID(N'dbo.PedidosCompraAdjuntos') AND name = N'CK_PedidosCompraAdjuntos_BorradoConMotivo')
    EXEC(N'ALTER TABLE dbo.PedidosCompraAdjuntos WITH CHECK ADD CONSTRAINT CK_PedidosCompraAdjuntos_BorradoConMotivo CHECK (Borrado = 0 OR MotivoBorrado IS NOT NULL)');
GO

-- 5. Rellenar lo que se sabe de las filas que ya existen (UPDATE simples; solo lo que está vacío)
UPDATE a SET Proveedor = RTRIM(c.[NºProveedor])
FROM dbo.PedidosCompraAdjuntos a
JOIN dbo.CabPedidoCmp c ON c.Empresa = a.Empresa AND c.[Número] = a.Pedido
WHERE a.Proveedor IS NULL AND c.[NºProveedor] IS NOT NULL;
PRINT N'Proveedor rellenado desde su pedido: ' + CAST(@@ROWCOUNT AS nvarchar(10)) + N' filas.';

UPDATE dbo.PedidosCompraAdjuntos SET NumeroDocumentoProv = NumeroFacturaProveedor
WHERE NumeroDocumentoProv IS NULL AND NumeroFacturaProveedor IS NOT NULL;
PRINT N'NumeroDocumentoProv rellenado desde NumeroFacturaProveedor: ' + CAST(@@ROWCOUNT AS nvarchar(10)) + N' filas.';

UPDATE dbo.PedidosCompraAdjuntos SET Tipo = 'Factura' WHERE Tipo IS NULL AND Origen = 'FacturaMeta';
PRINT N'Tipo «Factura» en las de Meta: ' + CAST(@@ROWCOUNT AS nvarchar(10)) + N' filas.';

-- La factura de compra de las de Meta: su pedido es de una sola línea y se factura entero, así que la de cualquiera de sus líneas
UPDATE a SET FacturaCmp = (SELECT TOP 1 RTRIM(l.[NºFactura]) FROM dbo.LinPedidoCmp l
                           WHERE l.Empresa = a.Empresa AND l.[Número] = a.Pedido AND l.[NºFactura] IS NOT NULL ORDER BY l.[NºFactura])
FROM dbo.PedidosCompraAdjuntos a
WHERE a.FacturaCmp IS NULL AND a.Origen = 'FacturaMeta' AND a.Pedido IS NOT NULL;
PRINT N'FacturaCmp en las de Meta: ' + CAST(@@ROWCOUNT AS nvarchar(10)) + N' filas.';
GO

-- 6. Índices: la clave de anclaje y la huella
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'dbo.PedidosCompraAdjuntos') AND name = N'IX_PedidosCompraAdjuntos_DocumentoProv')
    CREATE INDEX IX_PedidosCompraAdjuntos_DocumentoProv ON dbo.PedidosCompraAdjuntos (Empresa, Proveedor, NumeroDocumentoProv);
GO
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'dbo.PedidosCompraAdjuntos') AND name = N'IX_PedidosCompraAdjuntos_Huella')
    CREATE INDEX IX_PedidosCompraAdjuntos_Huella ON dbo.PedidosCompraAdjuntos (Huella);
GO

-- 7. Permisos: UPDATE (borrado lógico y migración). DELETE fuera: los documentos no se borran.
GRANT SELECT, INSERT, UPDATE ON dbo.PedidosCompraAdjuntos TO [NUEVAVISION\RDS2016$];
REVOKE DELETE ON dbo.PedidosCompraAdjuntos TO [NUEVAVISION\RDS2016$];
GO

SET NOEXEC OFF;
GO

-- Comprobación: la marca es la columna RutaBlob
SELECT CASE WHEN COL_LENGTH(N'dbo.PedidosCompraAdjuntos', N'RutaBlob') IS NOT NULL THEN N'SÍ' ELSE N'NO' END AS ConRutaBlob,
       CASE WHEN COL_LENGTH(N'dbo.PedidosCompraAdjuntos', N'Ambito') IS NOT NULL THEN N'SÍ' ELSE N'NO' END AS ConAmbito,
       CASE WHEN COL_LENGTH(N'dbo.PedidosCompraAdjuntos', N'Borrado') IS NOT NULL THEN N'SÍ' ELSE N'NO' END AS ConBorradoLogico,
       (SELECT is_nullable FROM sys.columns WHERE object_id = OBJECT_ID(N'dbo.PedidosCompraAdjuntos') AND name = N'Contenido') AS ContenidoAdmiteNull,
       (SELECT is_nullable FROM sys.columns WHERE object_id = OBJECT_ID(N'dbo.PedidosCompraAdjuntos') AND name = N'Pedido') AS PedidoAdmiteNull;
GO
IF COL_LENGTH(N'dbo.PedidosCompraAdjuntos', N'RutaBlob') IS NOT NULL
    EXEC(N'SELECT Ambito, Origen, COUNT(*) AS Filas, SUM(CASE WHEN Proveedor IS NULL THEN 1 ELSE 0 END) AS SinProveedor,
              SUM(CASE WHEN RutaBlob IS NULL THEN 1 ELSE 0 END) AS SinBlobTodavia
         FROM dbo.PedidosCompraAdjuntos GROUP BY Ambito, Origen ORDER BY Ambito, Origen');
GO
