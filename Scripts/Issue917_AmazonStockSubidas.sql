/*
    NestoAPI#917 corte 3 (30/12/26): el rastro de la subida automática de la CANTIDAD a Amazon.es y sus parámetros. Fuera del EDMX: la API lo lee y
    escribe por ADO.NET. Detalle: docs/claude/canales-amazon.md, «Subida de la cantidad a Amazon, corte 3».

      dbo.AmazonStockSubidas   una fila por SKU de la lista y pasada. Modo Ensayo (Amazon valida y no cambia nada) o Real. Resultado Aceptada,
                               Rechazada, Error o NoSubida, con su motivo. Verificacion (solo Real y Aceptada): en la pasada siguiente, si
                               el informe de Amazon tiene lo que se subió (Aplicada), no lo tiene (NoAplicada) o no se puede saber (SinComparar).
                               Reactiva = 1: el listado estaba inactivo a 0 y se sube para reactivarlo; si no ha servido, MotivoVerificacion lo dice.

    Lanzar este script NO enciende nada: el interruptor se crea en 'Apagado' y la lista de SKU, vacía. Sin el script, la subida no hace nada
    aunque se encienda (lo dice en el GET, en ELMAH y en el correo) y la sombra y su correo siguen igual.

    Ejecutar en SSMS contra NV como sa (CREATE y GRANT). Idempotente: si la tabla o una fila de parámetros ya existen, no se tocan. Se para con un
    error si dbo.AmazonStockSubidas existe SIN la columna Reactiva (la marca de este script). GRANT sin DELETE: no se borra nada.
*/

SET NOCOUNT ON;
USE NV;
GO

IF OBJECT_ID('dbo.AmazonStockSubidas', 'U') IS NOT NULL AND COL_LENGTH('dbo.AmazonStockSubidas', 'Reactiva') IS NULL
BEGIN
    RAISERROR('dbo.AmazonStockSubidas existe y no es la de este script (le falta la columna Reactiva). No se ha hecho nada.', 16, 1);
    SET NOEXEC ON;
END
GO

IF OBJECT_ID('dbo.AmazonStockSubidas', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.AmazonStockSubidas (
        Id int IDENTITY(1, 1) NOT NULL,
        Pasada varchar(20) NOT NULL,                -- la misma en todas las filas de una pasada: 20270105-064512345
        Fecha datetime NOT NULL,
        Usuario nvarchar(50) NULL,                  -- quién lanzó el ensayo, o el job
        Modo varchar(10) NOT NULL,
        Sku nvarchar(100) NOT NULL,
        Producto nvarchar(200) NULL,                -- en un lote, «A+B»
        CantidadAntes int NULL,                     -- la de Amazon según el informe de la pasada
        CantidadSubida int NULL,                    -- la que se sube (o se subiría)
        Resultado varchar(12) NOT NULL,
        Motivo nvarchar(500) NULL,
        Respuesta nvarchar(2000) NULL,              -- los avisos y errores de Amazon, recortados
        SubmissionId nvarchar(100) NULL,
        Verificacion varchar(12) NULL,
        FechaVerificacion datetime NULL,
        MotivoVerificacion nvarchar(500) NULL,
        Reactiva bit NOT NULL CONSTRAINT DF_AmazonStockSubidas_Reactiva DEFAULT (0),
        CONSTRAINT PK_AmazonStockSubidas PRIMARY KEY CLUSTERED (Id),
        CONSTRAINT CK_AmazonStockSubidas_Modo CHECK (Modo IN ('Ensayo', 'Real')),
        CONSTRAINT CK_AmazonStockSubidas_Resultado CHECK (Resultado IN ('Aceptada', 'Rechazada', 'Error', 'NoSubida')),
        CONSTRAINT CK_AmazonStockSubidas_Verificacion CHECK (Verificacion IS NULL OR Verificacion IN ('Aplicada', 'NoAplicada', 'SinComparar'))
    );
    CREATE INDEX IX_AmazonStockSubidas_Fecha ON dbo.AmazonStockSubidas (Fecha);
    CREATE INDEX IX_AmazonStockSubidas_Pasada ON dbo.AmazonStockSubidas (Pasada);
    PRINT 'AmazonStockSubidas: creada.';
END
ELSE
    PRINT 'AmazonStockSubidas: ya existía (no se toca).';
GO

GRANT SELECT, INSERT, UPDATE ON dbo.AmazonStockSubidas TO [NUEVAVISION\RDS2016$];
GO

INSERT INTO ParametrosUsuario (Empresa, Clave, Usuario, Valor, Usuario2, [Fecha Modificación])
SELECT '1', v.Clave, '(defecto)', v.Valor, 'StockAmazon917', GETDATE()
FROM (VALUES
    ('CanalesExternos.Amazon.StockSubida', 'Apagado'),          -- Apagado / Ensayo / Encendido (cualquier otra cosa = Apagado)
    ('CanalesExternos.Amazon.StockSubida.Skus', ''),            -- separados por coma o punto y coma; caben 162 caracteres (unos 20 SKU)
    ('CanalesExternos.Amazon.StockSubida.TopePorSku', '999'),   -- nunca se enseña más de esto
    ('CanalesExternos.Amazon.StockSubida.MaxPorPasada', '25'),  -- SKU por pasada, como mucho
    ('CanalesExternos.Amazon.StockSubida.PctACero', '50'),      -- si bajan a 0 más de este % (y al menos 3), no se sube nada
    ('CanalesExternos.Amazon.StockSubida.HorasInforme', '6')    -- con un informe de Amazon más viejo, no se sube nada
) v (Clave, Valor)
WHERE NOT EXISTS (SELECT 1 FROM ParametrosUsuario p WHERE p.Empresa = '1' AND p.Clave = v.Clave AND p.Usuario = '(defecto)');
GO

SET NOEXEC OFF;
GO

-- Comprobación: la tabla y los seis parámetros
SELECT t.name AS Tabla, t.create_date AS Creada FROM sys.tables t WHERE t.name = 'AmazonStockSubidas';
SELECT RTRIM(Clave) AS Clave, RTRIM(Valor) AS Valor FROM ParametrosUsuario
WHERE Empresa = '1' AND Usuario = '(defecto)' AND Clave LIKE 'CanalesExternos.Amazon.StockSubida%' ORDER BY Clave;
GO

/*
    ENCENDER, paso a paso (cada UPDATE se nota en la siguiente pasada, sin publicar):

      UPDATE ParametrosUsuario SET Valor = '12345,23456', Usuario2 = 'StockAmazon917', [Fecha Modificación] = GETDATE()
      WHERE Empresa = '1' AND Usuario = '(defecto)' AND Clave = 'CanalesExternos.Amazon.StockSubida.Skus';
      -- y, en este orden y con un día de por medio, Valor = 'Ensayo' y Valor = 'Encendido' en:
      UPDATE ParametrosUsuario SET Valor = 'Ensayo', Usuario2 = 'StockAmazon917', [Fecha Modificación] = GETDATE()
      WHERE Empresa = '1' AND Usuario = '(defecto)' AND Clave = 'CanalesExternos.Amazon.StockSubida';

    APAGAR: el último con Valor = 'Apagado'. No deshace lo ya subido: esa cantidad se queda en Amazon hasta que alguien la cambie.
*/
