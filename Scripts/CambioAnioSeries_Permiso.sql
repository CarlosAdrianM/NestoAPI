/*
    Series de facturas, cambio de año automático (Carlos 30/12/26). LANZAR ANTES DEL 1 DE ENERO, como sa en la BD NV.

    El trabajo «series-cambio-anio» de la API (Hangfire) hace cada 1 de enero a las 0:05 lo que se hacía a mano:
        update series set [factura inicial] = '2700000'
    La cuenta de la API no consta con permiso para escribir en dbo.Series (los procedimientos la escriben por ser del mismo propietario). Si no lo
    tiene, sin este script el trabajo FALLARÍA: mandaría un correo a Dirección e Informática y habría que lanzar el UPDATE a mano.

    Se puede lanzar más de una vez. No cambia ninguna serie.
    Para comprobarlo después: POST api/Facturas/Series/CambioDeAnio?ensayo=true&anio=2027 (no escribe nada) tiene que decir TienePermiso = true.
*/
USE NV;
GO
GRANT SELECT, UPDATE ON dbo.Series TO [NUEVAVISION\RDS2016$];
GO
-- Comprobación: SELECT y UPDATE
SELECT p.permission_name AS Permiso, p.state_desc AS Estado
FROM sys.database_permissions p INNER JOIN sys.database_principals u ON u.principal_id = p.grantee_principal_id
WHERE p.major_id = OBJECT_ID('dbo.Series') AND u.name = 'NUEVAVISION\RDS2016$';
GO
