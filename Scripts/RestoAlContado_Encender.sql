-- Enciende el resto al contado de los pedidos «Por entregas» con plazos partidos (Carlos 16/12/26). Como sa en NV. Idempotente.
-- Antes: API y Nesto 1.10.80.0 publicados y Scripts/RestoAlContado_PedidosVentaRestoAlContado.sql lanzado (los tres, hechos el 16/12/26).
-- Para apagarlo en cualquier momento, sin publicar: el mismo UPDATE con Valor = '0'.
USE NV;
GO
SET NOCOUNT ON;
IF OBJECT_ID('dbo.PedidosVentaRestoAlContado') IS NULL
    RAISERROR('Falta la tabla dbo.PedidosVentaRestoAlContado: no se enciende.', 16, 1);
ELSE IF EXISTS (SELECT 1 FROM dbo.ParametrosUsuario WHERE Empresa = '1' AND Usuario = '(defecto)' AND Clave = 'Facturacion.RestoAlContado')
    UPDATE dbo.ParametrosUsuario SET Valor = '1', [Fecha Modificación] = GETDATE()
    WHERE Empresa = '1' AND Usuario = '(defecto)' AND Clave = 'Facturacion.RestoAlContado';
ELSE
    INSERT INTO dbo.ParametrosUsuario (Empresa, Clave, Usuario, Valor, Usuario2, [Fecha Modificación])
    VALUES ('1', 'Facturacion.RestoAlContado', '(defecto)', '1', 'RestoAlContado', GETDATE());
SELECT Empresa, Usuario, Clave, Valor, [Fecha Modificación] FROM dbo.ParametrosUsuario
WHERE Usuario = '(defecto)' AND Clave = 'Facturacion.RestoAlContado';
GO
