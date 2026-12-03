/*
    NestoAPI#912 (Carlos 03/12/26): regalo de bienvenida en el primer pedido de cada cliente.
    Deja a la vista la fila del parámetro VACÍA (función APAGADA). El código funciona igual sin la fila (sin fila = apagado).
    Parámetro: ParametrosUsuario empresa '1', usuario '(defecto)', clave 'PedidoVenta.ProductoBienvenida'.
      Vacío o sin fila = apagado: GET api/PedidosVenta/RegaloPrimerPedido contesta 204 y el planning cuenta para el 5 % de material
      promocional como cualquier muestra.
      Con un número de producto = encendido: ese producto, una unidad al 100 %, se PROPONE en la plantilla y en el pedido nuevo de
      Nesto y NestoApp del primer pedido de cada cliente, y esa unidad no cuenta para el 5 %.
    Encenderlo (lo hace Carlos; se nota en menos de un minuto, sin publicar):
      UPDATE ParametrosUsuario SET Valor = '39322', Usuario2 = 'Bienvenida912', [Fecha Modificación] = GETDATE()
      WHERE Empresa = '1' AND Clave = 'PedidoVenta.ProductoBienvenida' AND Usuario = '(defecto)';
    Apagarlo: el mismo UPDATE con Valor = ''.
    Idempotente: si la fila ya existe no la toca (no apaga lo que alguien haya encendido). Sin GRANT nuevo.
*/

SET NOCOUNT ON;

IF NOT EXISTS (SELECT 1 FROM ParametrosUsuario WHERE Empresa = '1' AND Clave = 'PedidoVenta.ProductoBienvenida' AND Usuario = '(defecto)')
    INSERT INTO ParametrosUsuario (Empresa, Clave, Usuario, Valor, Usuario2, [Fecha Modificación])
    VALUES ('1', 'PedidoVenta.ProductoBienvenida', '(defecto)', '', 'Bienvenida912', GETDATE());
GO

SELECT RTRIM(Clave) AS Clave, RTRIM(Usuario) AS Usuario, RTRIM(Valor) AS Valor FROM ParametrosUsuario
WHERE Empresa = '1' AND Clave = 'PedidoVenta.ProductoBienvenida';
GO
