-- OneShot 18/12/26: las 100 preguntas de siembra del asesor (mensajes 6 a 105, hechas con el usuario de Carlos por la API) pasan al
-- usuario «Asesor», para que salgan como reto a todos (también a Carlos) y no llenen su historial. Solo charlas y mensajes.
-- Se puede repetir: lo ya pasado no se toca.
USE NV;
SET NOCOUNT ON;
BEGIN TRAN;
UPDATE c SET Usuario = 'NUEVAVISION\Asesor'
FROM dbo.BuscadorAsesorCharlas c
WHERE c.Usuario = 'NUEVAVISION\Carlos'
  AND EXISTS (SELECT 1 FROM dbo.BuscadorAsesorMensajes m WHERE m.Charla = c.Id AND m.Id BETWEEN 6 AND 105)
  AND NOT EXISTS (SELECT 1 FROM dbo.BuscadorAsesorMensajes m WHERE m.Charla = c.Id AND m.Id NOT BETWEEN 6 AND 105);
DECLARE @charlas int = @@ROWCOUNT;
UPDATE dbo.BuscadorAsesorMensajes SET Usuario = 'NUEVAVISION\Asesor' WHERE Id BETWEEN 6 AND 105 AND Usuario = 'NUEVAVISION\Carlos';
DECLARE @mensajes int = @@ROWCOUNT;
IF @charlas > 100 OR @mensajes > 100 BEGIN ROLLBACK; RAISERROR('Más filas de las esperadas: no se cambia nada.', 16, 1); RETURN; END
COMMIT;
SELECT @charlas Charlas, @mensajes Mensajes;
SELECT RTRIM(Usuario) Usuario, COUNT(*) Mensajes FROM dbo.BuscadorAsesorMensajes GROUP BY Usuario;
