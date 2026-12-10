/*
    Documentos de proveedor en el blob, corte 1 (Carlos 10/12/26). SCRIPT B. SIN LANZAR: lo lanza Carlos, el ÚLTIMO.

    Quita la columna dbo.PedidosCompraAdjuntos.Contenido cuando ya no queda ningún documento con el contenido en ella (todos migrados al blob
    con POST api/PedidosCompra/Adjuntos/Migrar?aplicar=true, que al terminar dice «quedan 0»). Si queda alguno, lo dice y NO hace nada.
    Antes: Scripts/DocumentosProveedor_Blob.sql (script A). La API funciona antes y después (lo detecta con COL_LENGTH).

    Pasos: quita la restricción CK_PedidosCompraAdjuntos_ContenidoORuta (usa la columna), quita Contenido y pone en su lugar
    CK_PedidosCompraAdjuntos_ConRuta (RutaBlob IS NOT NULL). Marca de «ya aplicado»: la columna Contenido ya no existe.
    Lanzar en SSMS contra NV como sa. Sin GRANT nuevo.
*/
SET NOCOUNT ON;
USE NV;
GO

IF OBJECT_ID(N'dbo.PedidosCompraAdjuntos', N'U') IS NULL OR COL_LENGTH(N'dbo.PedidosCompraAdjuntos', N'RutaBlob') IS NULL
BEGIN
    RAISERROR(N'Falta el script A (Scripts/DocumentosProveedor_Blob.sql): no se toca nada.', 16, 1);
    SET NOEXEC ON;
END
GO

IF COL_LENGTH(N'dbo.PedidosCompraAdjuntos', N'Contenido') IS NULL
BEGIN
    PRINT N'Ya aplicado: la columna Contenido ya no existe.';
    SET NOEXEC ON;
END
GO

DECLARE @quedan int;
EXEC sp_executesql N'SELECT @n = COUNT(*) FROM dbo.PedidosCompraAdjuntos WHERE Contenido IS NOT NULL', N'@n int OUTPUT', @n = @quedan OUTPUT;
IF @quedan > 0
BEGIN
    PRINT N'NO SE HACE NADA: quedan ' + CAST(@quedan AS nvarchar(10)) + N' documentos con el contenido en la columna. '
        + N'Termine la migración (POST api/PedidosCompra/Adjuntos/Migrar?aplicar=true) y vuelva a lanzar este script.';
    SET NOEXEC ON;
END
GO

-- Todo con EXEC: si la columna ya no existe, el lote no falla al compilarse
BEGIN TRANSACTION;
IF EXISTS (SELECT 1 FROM sys.check_constraints WHERE parent_object_id = OBJECT_ID(N'dbo.PedidosCompraAdjuntos') AND name = N'CK_PedidosCompraAdjuntos_ContenidoORuta')
    ALTER TABLE dbo.PedidosCompraAdjuntos DROP CONSTRAINT CK_PedidosCompraAdjuntos_ContenidoORuta;
-- Otra vez dentro de la transacción, con bloqueo: que nadie haya grabado un contenido entre medias
DECLARE @entreMedias int;
EXEC sp_executesql N'SELECT @n = COUNT(*) FROM dbo.PedidosCompraAdjuntos WITH (TABLOCKX, HOLDLOCK) WHERE Contenido IS NOT NULL', N'@n int OUTPUT', @n = @entreMedias OUTPUT;
IF @entreMedias > 0
BEGIN
    ROLLBACK TRANSACTION;
    PRINT N'NO SE HACE NADA: alguien ha grabado un documento en la columna entre medias. Migre y vuelva a lanzar.';
END
ELSE
BEGIN
    EXEC(N'ALTER TABLE dbo.PedidosCompraAdjuntos DROP COLUMN Contenido');
    COMMIT TRANSACTION;
    PRINT N'Quitada la columna Contenido.';
END
GO

IF COL_LENGTH(N'dbo.PedidosCompraAdjuntos', N'Contenido') IS NULL
   AND NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE parent_object_id = OBJECT_ID(N'dbo.PedidosCompraAdjuntos') AND name = N'CK_PedidosCompraAdjuntos_ConRuta')
    EXEC(N'ALTER TABLE dbo.PedidosCompraAdjuntos WITH CHECK ADD CONSTRAINT CK_PedidosCompraAdjuntos_ConRuta CHECK (RutaBlob IS NOT NULL)');
GO

SET NOEXEC OFF;
GO

-- Comprobación
SELECT CASE WHEN COL_LENGTH(N'dbo.PedidosCompraAdjuntos', N'Contenido') IS NULL THEN N'SÍ' ELSE N'NO' END AS ColumnaContenidoQuitada,
       (SELECT COUNT(*) FROM dbo.PedidosCompraAdjuntos WHERE RutaBlob IS NULL) AS FilasSinRutaBlob;
GO
