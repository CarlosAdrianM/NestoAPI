-- Job «videos-youtube» (Carlos 16/12/26): el proceso de NVIA dentro de NestoAPI, de lunes a viernes a las 9:00 sin festivos.
-- Interruptor Videos.ProcesarYouTube en «(defecto)»: solo «1» lo enciende; sin fila, apagado. Se lee en cada ejecución.
-- Antes de encenderlo tienen que estar en el secretos.config del servidor: YouTube:ClientId, YouTube:ClientSecret y YouTube:RefreshToken.
-- Para apagarlo: UPDATE ParametrosUsuario SET Valor = '0' WHERE Empresa = '1' AND Usuario = '(defecto)' AND Clave = 'Videos.ProcesarYouTube';
-- Idempotente. Lanzar en la BD NV. SIN LANZAR a 16/12/26.

IF EXISTS (SELECT 1 FROM ParametrosUsuario WHERE Empresa = '1' AND Usuario = '(defecto)' AND Clave = 'Videos.ProcesarYouTube')
BEGIN
    UPDATE ParametrosUsuario SET Valor = '1', [Fecha Modificación] = GETDATE()
    WHERE Empresa = '1' AND Usuario = '(defecto)' AND Clave = 'Videos.ProcesarYouTube';
END
ELSE
BEGIN
    INSERT INTO ParametrosUsuario (Empresa, Clave, Usuario, Valor, Usuario2, [Fecha Modificación])
    VALUES ('1', 'Videos.ProcesarYouTube', '(defecto)', '1', 'VideosYouTube', GETDATE());
END
GO

SELECT Empresa, Clave, Usuario, Valor, [Fecha Modificación]
FROM ParametrosUsuario
WHERE Empresa = '1' AND Clave = 'Videos.ProcesarYouTube';
