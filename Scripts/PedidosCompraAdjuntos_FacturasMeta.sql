/*
    Facturas de Meta Ads a partir de su PDF y adjuntos de los pedidos de compra (Carlos 09/12/26).

    dbo.PedidosCompraAdjuntos: ficheros (PDF o imagen, hasta 10 MB) colgados de un pedido de compra, de cualquier proveedor.
    - api/PedidosCompra/{empresa}/{pedido}/Adjuntos (GET listado sin contenido, GET …/{id} descarga, POST multipart, DELETE con rastro
      en Modificaciones, Tabla «PedidoCompraAdjunto»).
    - POST api/FacturasProveedor/Meta guarda aquí el PDF de cada factura que registra (Origen «FacturaMeta», NumeroFacturaProveedor con el
      número entero FBADS-…), en la misma transacción que el pedido, el albarán y la factura. El número y la huella SHA-256 del PDF son lo
      que impide registrar dos veces la misma factura (además de proveedor + NºDocumentoProv en CabFacturaCmp y CabPedidoCmp).

    Puede ir ANTES o DESPUÉS de publicar la API: sin esto, los adjuntos contestan 503 SIN_TABLA y POST api/FacturasProveedor/Meta solo
    ensaya (de verdad, 503 SIN_TABLA). Lanzar como sa en NV. Idempotente: se puede relanzar. GRANT a [NUEVAVISION\RDS2016$].

    Sin clave ajena a CabPedidoCmp (su clave es Empresa + Número, char/int de las tablas viejas): si se borra un pedido de compra, sus
    adjuntos se quedan huérfanos (no se ven desde ningún pedido). NO rellena nada.

    El registro de verdad además necesita el interruptor (fila de ParametrosUsuario, empresa 1, usuario «(defecto)»):
        Compras.FacturasMeta = 1
    y, si se quieren cambiar, Compras.FacturasMeta.Proveedor (1252), .Cuenta (62700003), .Delegacion (ALG), .FormaVenta (ADM) y
    .CentroCoste (CA). Sin fila, los de código. Este script NO crea esas filas.
*/
SET NOCOUNT ON;
USE NV;
GO
IF OBJECT_ID(N'dbo.PedidosCompraAdjuntos', N'U') IS NOT NULL
    PRINT N'Ya aplicado: dbo.PedidosCompraAdjuntos existe (no se cambia; solo se repasan los permisos).';
GO
IF OBJECT_ID(N'dbo.PedidosCompraAdjuntos', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.PedidosCompraAdjuntos (
        Id int IDENTITY(1,1) NOT NULL CONSTRAINT PK_PedidosCompraAdjuntos PRIMARY KEY CLUSTERED,
        Empresa char(3) NOT NULL,
        Pedido int NOT NULL,
        Nombre nvarchar(200) NOT NULL,
        TipoContenido varchar(100) NOT NULL,
        Tamano int NOT NULL CONSTRAINT CK_PedidosCompraAdjuntos_Tamano CHECK (Tamano > 0 AND Tamano <= 10485760),
        Huella char(64) NOT NULL,                       -- SHA-256 del contenido en hexadecimal (minúsculas)
        Contenido varbinary(max) NOT NULL,
        Origen varchar(20) NOT NULL CONSTRAINT DF_PedidosCompraAdjuntos_Origen DEFAULT ('Manual'),   -- 'Manual' | 'FacturaMeta'
        NumeroFacturaProveedor nvarchar(50) NULL,       -- el número entero de la factura (FBADS-…), si viene de un registro
        Usuario nvarchar(50) NOT NULL,
        Fecha datetime NOT NULL CONSTRAINT DF_PedidosCompraAdjuntos_Fecha DEFAULT (GETDATE())
    );
    CREATE INDEX IX_PedidosCompraAdjuntos_Pedido ON dbo.PedidosCompraAdjuntos (Empresa, Pedido);
    CREATE INDEX IX_PedidosCompraAdjuntos_Huella ON dbo.PedidosCompraAdjuntos (Huella);
    CREATE INDEX IX_PedidosCompraAdjuntos_NumeroFactura ON dbo.PedidosCompraAdjuntos (NumeroFacturaProveedor) WHERE NumeroFacturaProveedor IS NOT NULL;
    PRINT N'Creada dbo.PedidosCompraAdjuntos.';
END
GO
IF OBJECT_ID(N'dbo.PedidosCompraAdjuntos', N'U') IS NOT NULL
    GRANT SELECT, INSERT, DELETE ON dbo.PedidosCompraAdjuntos TO [NUEVAVISION\RDS2016$];
GO
-- Comprobación
SELECT CASE WHEN OBJECT_ID(N'dbo.PedidosCompraAdjuntos', N'U') IS NOT NULL
            THEN N'OK: dbo.PedidosCompraAdjuntos (adjuntos de los pedidos de compra y facturas de Meta)'
            ELSE N'FALTA dbo.PedidosCompraAdjuntos' END AS Resultado;
GO
