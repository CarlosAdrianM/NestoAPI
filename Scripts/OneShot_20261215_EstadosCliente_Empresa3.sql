-- 15/12/26 (ELMAH 34107, pedido 933064, cliente 31519/2 en estado 10 «Alumnas»): los estados de cliente que existen en la
-- empresa 1 y faltan en la 3. Sin ellos, prdCopiarCliente falla (FK_Clientes_EstadosCliente) al traspasar a la empresa 3 el
-- pedido de un cliente que todavía no tiene ficha allí, y «Facturar rutas» no lo factura hasta que alguien le crea la ficha a mano.
-- Faltaban 15 el 15/12/26: 5, 10, 13, 21, 42, 47, 50, 53, 58, 62, 67, 68, 71, 95 y 99. Solo añade filas al catálogo: no cambia
-- ningún cliente ni los estados que la 3 ya tiene. Se puede lanzar más de una vez.
-- Al crear un estado nuevo en la 1, crearlo también en la 3 (o volver a lanzar esto).
USE NV;
SET XACT_ABORT ON;

INSERT INTO dbo.EstadosCliente (Empresa, Número, Descripción, Provisional, [%Comision], Usuario, [Fecha Modificación])
SELECT '3', a.Número, a.Descripción, a.Provisional, a.[%Comision], SYSTEM_USER, GETDATE()
FROM dbo.EstadosCliente a
WHERE a.Empresa = '1'
  AND NOT EXISTS (SELECT 1 FROM dbo.EstadosCliente b WHERE b.Empresa = '3' AND b.Número = a.Número);

-- Comprobación: no debe salir ninguna fila
SELECT a.Número, a.Descripción
FROM dbo.EstadosCliente a
WHERE a.Empresa = '1'
  AND NOT EXISTS (SELECT 1 FROM dbo.EstadosCliente b WHERE b.Empresa = '3' AND b.Número = a.Número);
