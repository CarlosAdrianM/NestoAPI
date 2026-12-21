-- Salud del job «videos-youtube» (Carlos 16/12/26: si caduca el token o falla algo, detectarlo en la siguiente sesión). SOLO LECTURA, BD NV:
--   sqlcmd -S DC2016 -d NV -E -f 65001 -W -i Scripts/Consulta_VideosYouTube_Salud.sql
-- Qué mirar:
--   1. Interruptor = 1 y UltimaEjecucionUtc del último laborable (no festivo en Madrid) a las 9:00. Sin filas: el job no está registrado.
--   2. Estado «Succeeded» y, en Datos, «Con error: 0». Los terminados se borran de Hangfire al día siguiente: si sale NULL pero la última
--      ejecución es la que toca, manda la consulta 3. Los «Failed» no se borran.
--   3. Errores de los últimos 15 días. «invalid_grant» = el token ha caducado o se ha revocado: identificarse con NVIA (/auth/initialize),
--      copiar el refresh_token nuevo a YouTube:RefreshToken de secretos.config (local y servidor) y lanzar el job a mano.
SET NOCOUNT ON;

SELECT h.Field, h.Value
INTO #job
FROM HangFire.Hash h WITH (NOLOCK)
WHERE h.[Key] = 'recurring-job:videos-youtube';

SELECT
    (SELECT RTRIM(Valor) FROM ParametrosUsuario WHERE Empresa = '1' AND Usuario = '(defecto)' AND Clave = 'Videos.ProcesarYouTube') AS Interruptor,
    (SELECT DATEADD(SECOND, TRY_CAST(Value AS bigint) / 1000, '19700101') FROM #job WHERE Field = 'LastExecution') AS UltimaEjecucionUtc,
    (SELECT DATEADD(SECOND, TRY_CAST(Value AS bigint) / 1000, '19700101') FROM #job WHERE Field = 'NextExecution') AS SiguienteEjecucionUtc,
    (SELECT COUNT(*) FROM #job) AS CamposDelJob;

SELECT j.Id, j.StateName AS Estado, s.CreatedAt AS DesdeUtc, LEFT(s.Data, 1500) AS Datos
FROM HangFire.Job j WITH (NOLOCK)
LEFT JOIN HangFire.State s WITH (NOLOCK) ON s.JobId = j.Id AND s.Id = j.StateId
WHERE CAST(j.Id AS varchar(20)) = (SELECT Value FROM #job WHERE Field = 'LastJobId')
   OR (j.StateName = 'Failed' AND j.InvocationData LIKE '%VideosYouTubeJobsService%');

SELECT TOP 30 TimeUtc, LEFT([Message], 400) AS Mensaje
FROM ELMAH_Error WITH (NOLOCK)
-- 21/12/26: por el usuario del job y no solo por la etiqueta: ELMAH guarda en Message el error MÁS INTERNO (p. ej. «Se denegó el permiso
-- INSERT en el objeto 'Videos'») y la etiqueta «[Vídeos de YouTube]» se queda en el detalle; filtrando por la etiqueta no salía nada.
WHERE TimeUtc > DATEADD(DAY, -15, GETUTCDATE()) AND ([User] LIKE N'Sistema (v_deos de YouTube)%' OR [Message] LIKE N'%[[]Vídeos de YouTube]%')
ORDER BY TimeUtc DESC;

DROP TABLE #job;
