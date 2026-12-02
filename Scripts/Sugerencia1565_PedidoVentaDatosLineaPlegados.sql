-- Sugerencia 1565 (02/12/26): el cuadro de datos de la línea del detalle del pedido de Nesto se puede plegar
-- y se recuerda por usuario. Parámetro nuevo -> fila «(defecto)» (0 = desplegado). Idempotente. Lanzar como sa en NV.
IF NOT EXISTS (SELECT 1 FROM ParametrosUsuario WHERE Empresa='1' AND Usuario='(defecto)' AND Clave='PedidoVentaDatosLineaPlegados')
BEGIN
    INSERT INTO ParametrosUsuario (Empresa, Clave, Usuario, Valor, Usuario2, [Fecha Modificación])
    VALUES ('1','PedidoVentaDatosLineaPlegados','(defecto)','0','Sugerencia1565',GETDATE());
    PRINT 'Fila (defecto) creada.';
END
ELSE PRINT 'Ya aplicado.';
