/*
    Job «videos-youtube» (21/12/26): desde el 16/12/26 el proceso de NVIA va dentro de NestoAPI, pero la cuenta de la API solo podía LEER
    dbo.Videos. NVIA insertaba con su propio login, así que nadie lo vio hasta la primera pasada con un vídeo nuevo ya con subtítulos:
    ELMAH 21/12/26 9:00, «Se denegó el permiso INSERT en el objeto 'Videos'» (vídeo 3R1Ids09caI «Tratamiento facial de oxígeno»).
    El vídeo no se guarda y la push de «Nuevo protocolo disponible» no sale; el job lo cuenta en «Con error» y acaba en Succeeded.

    Lo que escribe RepositorioVideosYouTube: INSERT en Videos y en VideosProductos (crear el vídeo con sus productos) y UPDATE de
    Videos.FechaBaja (dar de baja el que se pone en privado). No borra nada.

    Lanzar como sa en la BD NV. Se puede lanzar más de una vez. Después, lanzar el job «videos-youtube» a mano desde el panel de Hangfire
    (o esperar a la pasada de las 9:00 del siguiente laborable): reintenta solo lo que quedó sin guardar.
*/
USE NV;
GO
GRANT SELECT, INSERT, UPDATE ON dbo.Videos TO [NUEVAVISION\RDS2016$];
GRANT SELECT, INSERT, UPDATE ON dbo.VideosProductos TO [NUEVAVISION\RDS2016$];
GO
SELECT OBJECT_NAME(pe.major_id) AS Tabla, pr.name AS Principal, pe.permission_name AS Permiso
FROM sys.database_permissions pe
JOIN sys.database_principals pr ON pr.principal_id = pe.grantee_principal_id
WHERE pe.major_id IN (OBJECT_ID('dbo.Videos'), OBJECT_ID('dbo.VideosProductos')) AND pr.name = 'NUEVAVISION\RDS2016$'
ORDER BY 1, 3;
GO
