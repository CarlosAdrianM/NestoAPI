-- OneShot 18/12/26: las 5 aportaciones de siembra del trivial (valoraciones de los mensajes 65, 78 y 79 hechas con el usuario de
-- Carlos por la API) pasan al usuario «Asesor», para que las afirmaciones le salgan también a Carlos en el trivial y en «Validar».
-- Solo la tabla de aportaciones (clave y usuario). Se puede repetir: lo ya pasado no se toca.
USE NV;
SET NOCOUNT ON;
BEGIN TRAN;
UPDATE dbo.BuscadorAsesorAportaciones
SET Usuario = 'Asesor', Clave = REPLACE(Clave, '|Carlos|', '|Asesor|')
WHERE Usuario = 'Carlos' AND Mensaje IN (65, 78, 79) AND Propuesta BETWEEN 1 AND 5;
DECLARE @filas int = @@ROWCOUNT;
IF @filas > 5 BEGIN ROLLBACK; RAISERROR('Más filas de las esperadas: no se cambia nada.', 16, 1); RETURN; END
COMMIT;
SELECT @filas Aportaciones;
SELECT Clave, Propuesta, Usuario FROM dbo.BuscadorAsesorAportaciones ORDER BY Propuesta;
