/*
    Documentos de proveedor, corte 2 (Carlos 10/12/26): facturas del buzón de Compras EN SOMBRA.

    dbo.ComprasFacturasCorreoSombra: lo que el job compras-facturas-correo-sombra (y POST api/FacturasProveedor/Correo/Sombra/Leer) reconoce
    en cada adjunto de los correos del buzón de Compras: si parece una factura de proveedor, con qué certeza (Segura, Probable, Dudosa,
    NoEsFactura, YaEsta), el proveedor, el número, la fecha, los importes y adónde iría (pedido de compra o factura ya registrada), con los
    motivos. NUNCA guarda el PDF ni su texto: solo su nombre, tamaño y huella SHA-256. No toca dbo.PedidosCompraAdjuntos ni nada de negocio.
    Lo lee GET api/FacturasProveedor/Correo/Sombra.

    Puede ir ANTES o DESPUÉS de publicar la API: sin esta tabla el job y el POST no leen nada (lo dicen en el resultado) y el GET
    contesta Estado «SinTabla». Lanzar como sa en NV. Idempotente: se puede relanzar. GRANT a [NUEVAVISION\RDS2016$] (solo SELECT e INSERT:
    la API nunca actualiza ni borra estas filas).

    El job, además, necesita el interruptor (fila de ParametrosUsuario, empresa 1, usuario «(defecto)»):
        Compras.FacturasCorreoSombra = 1
    Sin fila, APAGADO. Este script NO crea esa fila.
*/
SET NOCOUNT ON;
USE NV;
GO
IF OBJECT_ID(N'dbo.ComprasFacturasCorreoSombra', N'U') IS NOT NULL
    PRINT N'Ya aplicado: dbo.ComprasFacturasCorreoSombra existe (no se cambia; solo se repasan los permisos).';
GO
IF OBJECT_ID(N'dbo.ComprasFacturasCorreoSombra', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.ComprasFacturasCorreoSombra (
        Id int IDENTITY(1,1) NOT NULL CONSTRAINT PK_ComprasFacturasCorreoSombra PRIMARY KEY CLUSTERED,
        MensajeId nvarchar(400) NOT NULL,              -- Message-ID del correo (o su SHA-256 si es muy largo), como ComprasCorreosSeguimiento
        Recibido datetime NOT NULL,
        Remitente nvarchar(320) NULL,
        Asunto nvarchar(200) NULL,                     -- recortado
        NombreAdjunto nvarchar(200) NOT NULL,          -- «nombre (2)» si el correo trae dos con el mismo nombre
        TipoAdjunto varchar(100) NULL,
        Tamano bigint NOT NULL,
        Huella char(64) NULL,                          -- SHA-256 del PDF (NULL si no se ha descargado)
        Certeza varchar(15) NOT NULL,                  -- Segura | Probable | Dudosa | NoEsFactura | YaEsta
        TipoDocumento varchar(20) NULL,                -- Factura | Rectificativa | Albaran | Pedido | Presupuesto | Proforma | Imagen | Xml | Otro
        Empresa char(3) NULL,
        Proveedor varchar(10) NULL,
        NombreProveedor nvarchar(100) NULL,
        PorQueProveedor varchar(30) NULL,              -- Nif | Correo | Dominio | Nif+Correo | Nif+Dominio
        NumeroFactura nvarchar(50) NULL,
        FechaFactura date NULL,
        BaseImponible decimal(18, 2) NULL,
        ImporteIva decimal(18, 2) NULL,
        Total decimal(18, 2) NULL,
        PedidoCompra int NULL,
        FacturaRegistrada varchar(10) NULL,
        Candidatos nvarchar(400) NULL,                 -- pedidos que cuadran, si hay varios
        Motivos nvarchar(2000) NULL,                   -- separados por « | »
        FechaCaptura datetime NOT NULL CONSTRAINT DF_ComprasFacturasCorreoSombra_FechaCaptura DEFAULT (GETDATE())
    );
    CREATE UNIQUE INDEX UX_ComprasFacturasCorreoSombra_Mensaje ON dbo.ComprasFacturasCorreoSombra (MensajeId, NombreAdjunto);
    CREATE INDEX IX_ComprasFacturasCorreoSombra_Recibido ON dbo.ComprasFacturasCorreoSombra (Recibido);
    PRINT N'Creada dbo.ComprasFacturasCorreoSombra.';
END
GO
IF OBJECT_ID(N'dbo.ComprasFacturasCorreoSombra', N'U') IS NOT NULL
    GRANT SELECT, INSERT ON dbo.ComprasFacturasCorreoSombra TO [NUEVAVISION\RDS2016$];
GO
-- Comprobación
SELECT CASE WHEN OBJECT_ID(N'dbo.ComprasFacturasCorreoSombra', N'U') IS NOT NULL
            THEN N'OK: dbo.ComprasFacturasCorreoSombra (facturas del buzón de Compras en sombra)'
            ELSE N'FALTA dbo.ComprasFacturasCorreoSombra' END AS Resultado;
GO
