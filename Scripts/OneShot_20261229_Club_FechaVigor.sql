/*
    Club Oro y Platino (#918): la entrada en vigor pasa del 01/01/2027 al viernes 08/01/2027.
    Decisión de Carlos del 29/12/26, confirmada ese día por Manuel y Sancho en la novedad 1794: hasta el 8 nadie figura como socia, los
    beneficios cuentan solo desde el 8 y no se regulariza nada del 1 al 7. El nivel de cada clienta no cambia.
    SIN LANZAR: lo lanza Carlos. Sin esta fila la fecha es la del código (01/01/2027).

    OJO: esto NO enciende el club. Sigue apagado mientras Club.Activo no tenga fila con «1». Idempotente.
    Formato de la fecha: yyyy-MM-dd (ModeloClub.CLAVE_FECHA_VIGOR). Doc: docs/claude/club-oro-platino.md.
*/
SET NOCOUNT ON;
USE NV;
GO
DECLARE @Valor varchar(10) = '2027-01-08';

IF NOT EXISTS (SELECT 1 FROM ParametrosUsuario WHERE Empresa = '1' AND Clave = 'Club.FechaVigor' AND Usuario = '(defecto)')
    INSERT INTO ParametrosUsuario (Empresa, Clave, Usuario, Valor, Usuario2, [Fecha Modificación])
    VALUES ('1', 'Club.FechaVigor', '(defecto)', @Valor, 'OneShot20261229', GETDATE());
ELSE
    UPDATE ParametrosUsuario SET Valor = @Valor, Usuario2 = 'OneShot20261229', [Fecha Modificación] = GETDATE()
    WHERE Empresa = '1' AND Clave = 'Club.FechaVigor' AND Usuario = '(defecto)' AND RTRIM(ISNULL(Valor, '')) <> @Valor;
GO
-- Comprobación (solo lectura)
SELECT RTRIM(Clave) AS Clave, RTRIM(Usuario) AS Usuario, RTRIM(ISNULL(Valor, '')) AS Valor, [Fecha Modificación]
FROM ParametrosUsuario
WHERE Empresa = '1' AND Clave LIKE 'Club.%'
ORDER BY Clave;
GO
