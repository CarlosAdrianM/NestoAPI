/*
    Pedidos lentos (Carlos 01/12/26): el correo interno del pedido (alta y modificación) se monta dentro de la petición y la descarga de
    las fotos y el envío SMTP salen por Hangfire (job CorreoPedidoJobs.Enviar).
    Interruptor: ParametrosUsuario empresa '1', usuario '(defecto)', clave 'PedidoVenta.CorreoPorHangfire'. La API lee SOLO esa fila
    (no crea filas) con caché de 2 minutos: SIN la fila o con '1', por Hangfire (ENCENDIDO por defecto); con '0', como antes (el correo
    sale dentro de la petición). Este script solo crea la fila con '1' para que se vea en el mantenimiento de parámetros; NO hace falta
    para que funcione y no pisa un valor ya puesto.

    Para volver al envío en la petición sin publicar:
        UPDATE ParametrosUsuario SET Valor = '0', Usuario2 = 'CorreoPedido', [Fecha Modificación] = GETDATE()
        WHERE Empresa = '1' AND Clave = 'PedidoVenta.CorreoPorHangfire' AND Usuario = '(defecto)';

    Lanzar en SSMS contra NV. Idempotente. Antes o después del deploy. Sin GRANT nuevo: ParametrosUsuario ya lo lee NestoAPI.
*/

SET NOCOUNT ON;
USE NV;
GO

IF EXISTS (SELECT 1 FROM ParametrosUsuario WHERE Empresa = '1' AND Clave = 'PedidoVenta.CorreoPorHangfire' AND Usuario = '(defecto)')
    PRINT 'Ya aplicado: la fila «(defecto)» de PedidoVenta.CorreoPorHangfire ya existe (no se cambia su valor).';
ELSE
    INSERT INTO ParametrosUsuario (Empresa, Clave, Usuario, Valor, Usuario2, [Fecha Modificación])
    VALUES ('1', 'PedidoVenta.CorreoPorHangfire', '(defecto)', '1', 'CorreoPedido', GETDATE());
GO

SELECT RTRIM(Clave) AS Clave, RTRIM(Usuario) AS Usuario, RTRIM(Valor) AS Valor FROM ParametrosUsuario
WHERE Empresa = '1' AND Clave = 'PedidoVenta.CorreoPorHangfire';
GO
