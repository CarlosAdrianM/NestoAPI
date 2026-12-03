/*
    NestoAPI#917 corte 2 (Carlos 03/12/26, «Correo diario de momento»): correo diario con las diferencias del stock de Amazon en sombra.
    Deja a la vista la fila del parámetro VACÍA (correo APAGADO). El código funciona igual sin la fila (sin fila = no se manda).
    Parámetro: ParametrosUsuario empresa '1', usuario '(defecto)', clave 'CanalesExternos.Amazon.StockSombraCorreo'.
      Vacío o sin fila = no se manda.
      Con direcciones separadas por punto y coma = el job amazon-stock-sombra (6:40) las manda tras su pasada, los días laborables, una vez al día.
    Encenderlo (lo hace Carlos; se nota en la siguiente pasada, sin publicar):
      UPDATE ParametrosUsuario SET Valor = 'enrique@nuevavision.es;carlosadrian@nuevavision.es', Usuario2 = 'StockAmazon917', [Fecha Modificación] = GETDATE()
      WHERE Empresa = '1' AND Clave = 'CanalesExternos.Amazon.StockSombraCorreo' AND Usuario = '(defecto)';
      (las direcciones de ejemplo hay que comprobarlas).
    Apagarlo: el mismo UPDATE con Valor = ''.
    Idempotente: si la fila ya existe no la toca. Sin GRANT nuevo (Modificaciones ya la escribe la API).
*/

SET NOCOUNT ON;

IF NOT EXISTS (SELECT 1 FROM ParametrosUsuario WHERE Empresa = '1' AND Clave = 'CanalesExternos.Amazon.StockSombraCorreo' AND Usuario = '(defecto)')
    INSERT INTO ParametrosUsuario (Empresa, Clave, Usuario, Valor, Usuario2, [Fecha Modificación])
    VALUES ('1', 'CanalesExternos.Amazon.StockSombraCorreo', '(defecto)', '', 'StockAmazon917', GETDATE());
GO

SELECT RTRIM(Clave) AS Clave, RTRIM(Usuario) AS Usuario, RTRIM(Valor) AS Valor FROM ParametrosUsuario
WHERE Empresa = '1' AND Clave = 'CanalesExternos.Amazon.StockSombraCorreo';
GO
