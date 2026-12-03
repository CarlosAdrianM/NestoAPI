/*
    Hora de llegada de las reposiciones aprendida de las lecturas reales (Carlos 03/12/26).
    Interruptor: ParametrosUsuario empresa '1', usuario '(defecto)', clave 'FechasEntrega.HoraLlegadaReposicionAprendida'.

    OPCIONAL: sin la fila, la API ya lo tiene ENCENDIDO (como el de Amazon en sombra: cualquier valor que no sea '0' es encendido).
    Este script solo deja la fila a la vista, con '1', para poder apagarlo luego sin publicar: Valor = '0' y el motor de fechas de
    entrega vuelve a la hora fija del calendario en 5 minutos como mucho (caché del interruptor).

    Idempotente: si la fila ya existe no la toca (no pisa un '0' puesto a propósito). Sin GRANT nuevo. Lanzar cuando se quiera.
    Para verlo: GET api/Reposiciones/HorasLlegada (columna Encendido).
*/

SET NOCOUNT ON;

IF NOT EXISTS (SELECT 1 FROM ParametrosUsuario WHERE Empresa = '1' AND Clave = 'FechasEntrega.HoraLlegadaReposicionAprendida' AND Usuario = '(defecto)')
    INSERT INTO ParametrosUsuario (Empresa, Clave, Usuario, Valor, Usuario2, [Fecha Modificación])
    VALUES ('1', 'FechasEntrega.HoraLlegadaReposicionAprendida', '(defecto)', '1', 'HoraLlegadaAprendida', GETDATE());
GO

SELECT RTRIM(Clave) AS Clave, RTRIM(Usuario) AS Usuario, RTRIM(Valor) AS Valor FROM ParametrosUsuario
WHERE Empresa = '1' AND Clave = 'FechasEntrega.HoraLlegadaReposicionAprendida';
GO
