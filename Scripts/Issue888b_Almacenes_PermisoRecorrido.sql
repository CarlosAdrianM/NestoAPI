/*
    NestoAPI#888 / #642 (30/11/26): la API no tiene permiso de UPDATE en dbo.Almacenes.

    PUT api/Almacen/Recorrido guarda en dbo.Almacenes la fila que se coge a mano (FilaAMano, #642) y «primero la escalera»
    (PrimeroEscalera, #888). Los dos scripts anteriores daban por hecho que la API ya escribía en esa tabla
    (Issue888_RecorridoPrimeroEscalera.sql: «Sin GRANT nuevo: la API ya escribe en dbo.Almacenes»), y no era así: al activar
    «primero la escalera» en Algete el 30/11/26 dio «Se denegó el permiso UPDATE en el objeto 'Almacenes'» (500; no cambió nada,
    la transacción se deshizo entera). Cambiar FilaAMano por la API habría fallado igual.

    Da a la cuenta de la API permiso de UPDATE SOLO en esas dos columnas (nada más de la tabla).
    Ejecutar en SSMS contra NV como sa. Idempotente (un GRANT repetido no hace nada). No hace falta publicar ni reciclar el pool.
    Después, «primero la escalera» de Algete se activa por la API (PUT api/Almacen/Recorrido con PrimeroEscalera = true).
*/

SET NOCOUNT ON;
USE NV;
GO

IF COL_LENGTH('dbo.Almacenes', 'PrimeroEscalera') IS NULL OR COL_LENGTH('dbo.Almacenes', 'FilaAMano') IS NULL
BEGIN
    RAISERROR('Faltan las columnas FilaAMano o PrimeroEscalera en dbo.Almacenes: lance antes Issue641_RecorridoCalles.sql e Issue888_RecorridoPrimeroEscalera.sql.', 16, 1);
    RETURN;
END

GRANT UPDATE (FilaAMano, PrimeroEscalera) ON dbo.Almacenes TO [NUEVAVISION\RDS2016$];
GO

-- Comprobación
SELECT pr.name AS Cuenta, pe.permission_name AS Permiso, c.name AS Columna, pe.state_desc AS Estado
FROM sys.database_permissions pe
JOIN sys.database_principals pr ON pr.principal_id = pe.grantee_principal_id
LEFT JOIN sys.columns c ON c.object_id = pe.major_id AND c.column_id = pe.minor_id
WHERE pe.major_id = OBJECT_ID('dbo.Almacenes') AND pe.permission_name = 'UPDATE';
GO
