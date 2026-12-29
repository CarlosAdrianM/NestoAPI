/*
    Nesto#669: la ventana «Diario» de Nesto (asientos manuales, api/DiarioContable), de momento SOLO para Carlos. La usa quien tenga en
    ParametrosUsuario su fila PROPIA de Contabilidad.UsarDiario = "1": ni Dirección ni Informática la ven por el grupo, y la fila de
    «(defecto)» (que se crea con "0") no da permiso a nadie.

    Es una clave de permiso (ReglaCambioParametroUsuario.CLAVES_PERMISO): por la API solo la cambian Dirección o Informática. Usuario sin
    dominio. La API puede tardar un par de minutos en notarlo, y Nesto lo mira al arrancar.

    Para dárselo a alguien más:
        INSERT INTO ParametrosUsuario (Empresa, Clave, Usuario, Valor, Usuario2, [Fecha Modificación])
        VALUES ('1', 'Contabilidad.UsarDiario', 'Fulano', '1', 'Nesto669', GETDATE());

    Lanzar en SSMS contra NV. Idempotente. Antes o después del deploy: sin él, la ventana no la ve nadie (403).
    Sin GRANT nuevo por el parámetro. OJO: la API lee además la tabla Diarios, y en SQL propio PreContabilidad, PlanCuentas, Clientes,
    Proveedores, Empresas y FormasPago; la última consulta comprueba el permiso sobre Diarios (la única que la API podría no leer ya).
*/

SET NOCOUNT ON;
USE NV;
GO

IF EXISTS (SELECT 1 FROM ParametrosUsuario WHERE Empresa = '1' AND Clave = 'Contabilidad.UsarDiario' AND Usuario = '(defecto)')
    PRINT 'Ya aplicado: la fila «(defecto)» de Contabilidad.UsarDiario ya existe (se revisa Carlos igualmente).';
ELSE
    INSERT INTO ParametrosUsuario (Empresa, Clave, Usuario, Valor, Usuario2, [Fecha Modificación])
    VALUES ('1', 'Contabilidad.UsarDiario', '(defecto)', '0', 'Nesto669', GETDATE());

IF NOT EXISTS (SELECT 1 FROM ParametrosUsuario WHERE Empresa = '1' AND Clave = 'Contabilidad.UsarDiario' AND Usuario = 'Carlos')
    INSERT INTO ParametrosUsuario (Empresa, Clave, Usuario, Valor, Usuario2, [Fecha Modificación])
    VALUES ('1', 'Contabilidad.UsarDiario', 'Carlos', '1', 'Nesto669', GETDATE());
ELSE
    UPDATE ParametrosUsuario SET Valor = '1', Usuario2 = 'Nesto669', [Fecha Modificación] = GETDATE()
    WHERE Empresa = '1' AND Clave = 'Contabilidad.UsarDiario' AND Usuario = 'Carlos' AND RTRIM(Valor) <> '1';
GO

-- VERIFICACIÓN: dos filas ((defecto) = 0, Carlos = 1)
SELECT Empresa, Clave, Usuario, Valor FROM ParametrosUsuario WHERE Empresa = '1' AND Clave = 'Contabilidad.UsarDiario';

-- VERIFICACIÓN: quién puede leer Diarios (si no sale el usuario de la API ni un rol suyo: GRANT SELECT ON dbo.Diarios TO ese usuario)
SELECT USER_NAME(p.grantee_principal_id) AS Quien, p.permission_name, p.state_desc
FROM sys.database_permissions p WHERE p.major_id = OBJECT_ID('dbo.Diarios');
GO
