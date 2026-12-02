/*
    Cuenta de explotación por sedes «con los mismos permisos que el balance» (Carlos 02/12/26): GET api/Informes/CuentaExplotacionSedes
    (y /Pdf y /PuedeVer). La ven los grupos Dirección e Informática y, además, quien tenga en ParametrosUsuario su fila PROPIA de
    Informes.VerContabilidad = "1". En Nesto el balance lo ve Dirección y Alfredo (que no es de Dirección ni de Administración), así que
    se le da a Alfredo. Administración ya no lo ve.

    La API lo lee SOLO de la fila del propio usuario (LeerParametroSinDefecto): la de «(defecto)» no da permiso a nadie. Aun así se crea
    con "0" para que Nesto no falle si algún día lo lee con leerParametro (como PermitirFacturarLoServido). Es una clave de permiso
    (ReglaCambioParametroUsuario.CLAVES_PERMISO): solo Dirección o Informática pueden cambiarla por la API. Usuario sin dominio, como en el
    resto de ParametrosUsuario. La API guarda la lectura 2 minutos: tras lanzar el script puede tardar eso en notarse.

    Para dárselo a alguien más:
        INSERT INTO ParametrosUsuario (Empresa, Clave, Usuario, Valor, Usuario2, [Fecha Modificación])
        VALUES ('1', 'Informes.VerContabilidad', 'Fulano', '1', 'VerContabilidad', GETDATE());

    Lanzar en SSMS contra NV. Idempotente: se puede lanzar dos veces (la marca «ya aplicado» es la fila de «(defecto)» y el valor de
    Alfredo; si ya están, no cambia nada). Se puede lanzar antes o después del deploy: sin él, solo Dirección e Informática (403 al resto).
    Sin GRANT nuevo: ParametrosUsuario ya lo lee NestoAPI.
*/

SET NOCOUNT ON;
USE NV;
GO

IF EXISTS (SELECT 1 FROM ParametrosUsuario WHERE Empresa = '1' AND Clave = 'Informes.VerContabilidad' AND Usuario = '(defecto)')
    PRINT 'Ya aplicado: la fila «(defecto)» de Informes.VerContabilidad ya existe (se revisa Alfredo igualmente).';
ELSE
    INSERT INTO ParametrosUsuario (Empresa, Clave, Usuario, Valor, Usuario2, [Fecha Modificación])
    VALUES ('1', 'Informes.VerContabilidad', '(defecto)', '0', 'VerContabilidad', GETDATE());

IF NOT EXISTS (SELECT 1 FROM ParametrosUsuario WHERE Empresa = '1' AND Clave = 'Informes.VerContabilidad' AND Usuario = 'Alfredo')
    INSERT INTO ParametrosUsuario (Empresa, Clave, Usuario, Valor, Usuario2, [Fecha Modificación])
    VALUES ('1', 'Informes.VerContabilidad', 'Alfredo', '1', 'VerContabilidad', GETDATE());
ELSE
    UPDATE ParametrosUsuario SET Valor = '1', Usuario2 = 'VerContabilidad', [Fecha Modificación] = GETDATE()
    WHERE Empresa = '1' AND Clave = 'Informes.VerContabilidad' AND Usuario = 'Alfredo' AND RTRIM(Valor) <> '1';
GO

-- VERIFICACIÓN: dos filas ((defecto) = 0, Alfredo = 1)
SELECT Empresa, Clave, Usuario, Valor FROM ParametrosUsuario WHERE Empresa = '1' AND Clave = 'Informes.VerContabilidad';
GO
