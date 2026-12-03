-- Sugerencia 1585 (Alberto Sancho, aprobada por Carlos el 03/12/26): parámetro de usuario AvisosPedidosEnRiesgoAlcance = DE QUÉ pedidos en
-- riesgo (#693) recibe avisos cada uno, aparte del canal (AvisosPedidosEnRiesgo). Valores: Todos (lo de siempre: también los que le llegan
-- por ser jefe de equipo o Dirección) | SoloMios (solo los pedidos en los que es comercial o que grabó). Se cambia con
-- PUT api/PedidosVenta/PromesaEnRiesgo/Avisos { "Alcance": "SoloMios" }. Sin fila, manda «(defecto)»; sin ella, Todos.
-- Lanzar como sa en NV. Idempotente.
SET NOCOUNT ON;
IF NOT EXISTS (SELECT 1 FROM dbo.ParametrosUsuario WHERE Empresa = '1' AND Clave = 'AvisosPedidosEnRiesgoAlcance' AND Usuario = '(defecto)')
    INSERT INTO dbo.ParametrosUsuario (Empresa, Clave, Usuario, Valor, Usuario2, [Fecha Modificación])
    VALUES ('1', 'AvisosPedidosEnRiesgoAlcance', '(defecto)', 'Todos', 'Sugerencia1585', GETDATE());
SELECT Usuario, Valor FROM dbo.ParametrosUsuario WHERE Empresa = '1' AND Clave = 'AvisosPedidosEnRiesgoAlcance';
