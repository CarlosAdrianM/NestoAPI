/*
    Nesto#660: la ventana «Factura de proveedor» de Nesto, de momento SOLO para Carlos. La ve quien tenga en ParametrosUsuario su fila PROPIA
    de Compras.UsarFacturaProveedor = "1": ni Dirección ni Informática la ven por el grupo, y la fila de «(defecto)» (que se crea con "0") no
    da permiso a nadie. Solo decide quién VE la ventana: los endpoints de compras siguen con sus permisos.

    Es una clave de permiso (ReglaCambioParametroUsuario.CLAVES_PERMISO): por la API solo la cambian Dirección o Informática. Usuario sin
    dominio. Nesto lo mira al arrancar.

    Para dárselo a alguien más:
        INSERT INTO ParametrosUsuario (Empresa, Clave, Usuario, Valor, Usuario2, [Fecha Modificación])
        VALUES ('1', 'Compras.UsarFacturaProveedor', 'Fulano', '1', 'Nesto660', GETDATE());

    Lanzar en SSMS contra NV. Idempotente. Antes o después del deploy: sin él, la ventana no la ve nadie.
*/

SET NOCOUNT ON;
USE NV;
GO

IF EXISTS (SELECT 1 FROM ParametrosUsuario WHERE Empresa = '1' AND Clave = 'Compras.UsarFacturaProveedor' AND Usuario = '(defecto)')
    PRINT 'Ya aplicado: la fila «(defecto)» de Compras.UsarFacturaProveedor ya existe (se revisa Carlos igualmente).';
ELSE
    INSERT INTO ParametrosUsuario (Empresa, Clave, Usuario, Valor, Usuario2, [Fecha Modificación])
    VALUES ('1', 'Compras.UsarFacturaProveedor', '(defecto)', '0', 'Nesto660', GETDATE());

IF NOT EXISTS (SELECT 1 FROM ParametrosUsuario WHERE Empresa = '1' AND Clave = 'Compras.UsarFacturaProveedor' AND Usuario = 'Carlos')
    INSERT INTO ParametrosUsuario (Empresa, Clave, Usuario, Valor, Usuario2, [Fecha Modificación])
    VALUES ('1', 'Compras.UsarFacturaProveedor', 'Carlos', '1', 'Nesto660', GETDATE());
ELSE
    UPDATE ParametrosUsuario SET Valor = '1', Usuario2 = 'Nesto660', [Fecha Modificación] = GETDATE()
    WHERE Empresa = '1' AND Clave = 'Compras.UsarFacturaProveedor' AND Usuario = 'Carlos' AND RTRIM(Valor) <> '1';
GO

-- VERIFICACIÓN: dos filas ((defecto) = 0, Carlos = 1)
SELECT Empresa, Clave, Usuario, Valor FROM ParametrosUsuario WHERE Empresa = '1' AND Clave = 'Compras.UsarFacturaProveedor';
GO
