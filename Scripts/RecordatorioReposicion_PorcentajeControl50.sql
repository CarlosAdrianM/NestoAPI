/*
    Recordatorio de reposición (#532/#736): grupo de control del correo al 50 % (Carlos 10/12/26).
    Sin fila, la API usa el 10 %. El reparto es por hash estable: subir el porcentaje no saca a nadie que ya estuviera en el control.
    Como sa en NV. Se puede repetir (idempotente): crea la fila «(defecto)» si no existe y, si existe, la deja en 50.
    Para volver al 10 %: UPDATE … SET Valor = '10' (o borrar la fila).
*/
SET NOCOUNT ON;

SELECT 'ANTES' AS Momento, Empresa, Clave, Usuario, Valor, Usuario2, [Fecha Modificación]
FROM ParametrosUsuario
WHERE Empresa = '1' AND Clave = 'RecordatorioReposicionPorcentajeControl';

IF NOT EXISTS (SELECT 1 FROM ParametrosUsuario WHERE Empresa = '1' AND Usuario = '(defecto)' AND Clave = 'RecordatorioReposicionPorcentajeControl')
    INSERT INTO ParametrosUsuario (Empresa, Clave, Usuario, Valor, Usuario2, [Fecha Modificación])
    VALUES ('1', 'RecordatorioReposicionPorcentajeControl', '(defecto)', '50', 'Control50', GETDATE());
ELSE
    UPDATE ParametrosUsuario SET Valor = '50', Usuario2 = 'Control50', [Fecha Modificación] = GETDATE()
    WHERE Empresa = '1' AND Usuario = '(defecto)' AND Clave = 'RecordatorioReposicionPorcentajeControl' AND RTRIM(Valor) <> '50';

SELECT 'DESPUES' AS Momento, Empresa, Clave, Usuario, Valor, Usuario2, [Fecha Modificación]
FROM ParametrosUsuario
WHERE Empresa = '1' AND Clave = 'RecordatorioReposicionPorcentajeControl';
