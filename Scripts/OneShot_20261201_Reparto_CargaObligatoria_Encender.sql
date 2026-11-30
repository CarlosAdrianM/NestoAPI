/*
    Reparto.CargaObligatoria: encenderla el MARTES 01/12/26 (Carlos 30/11/26: el 30 es el último día del Black Friday y no quiere complicar el día; decidido el 27/11, con el aviso ya
    mandado ese día a los repartidores por Ariadna y a Almacén por Nesto).

    Crea (o pone a «1») la fila de ParametrosUsuario empresa '1', «(defecto)», clave «Reparto.CargaObligatoria». Solo «1» enciende. Desde ese
    momento, entregar un envío o una nota de entrega/recogida que no lleva cargada quien entrega da 409 NO_CARGADA en Ariadna («Esta parada
    la lleva X, no usted: lea alguno de sus bultos…»). Reglas en docs/claude/reparto-propio.md (ReglaCargaObligatoria).

    La fila no existía, y PUT api/ParametrosUsuario no crea la «(defecto)» (da 404): por eso va por script.
    Idempotente. Se puede lanzar con la cuenta de siempre (no crea objetos). No hace falta publicar ni reciclar el pool.
    Vuelta atrás inmediata: UPDATE de Valor a '0' en esa fila.
*/

SET NOCOUNT ON;
GO

IF NOT EXISTS (SELECT 1 FROM ParametrosUsuario WHERE Empresa = '1' AND Clave = 'Reparto.CargaObligatoria' AND Usuario = '(defecto)')
    INSERT INTO ParametrosUsuario (Empresa, Clave, Usuario, Valor, Usuario2, [Fecha Modificación])
    VALUES ('1', 'Reparto.CargaObligatoria', '(defecto)', '1', 'OneShot20261201', GETDATE());
ELSE
    UPDATE ParametrosUsuario SET Valor = '1', Usuario2 = 'OneShot20261201', [Fecha Modificación] = GETDATE()
    WHERE Empresa = '1' AND Clave = 'Reparto.CargaObligatoria' AND Usuario = '(defecto)' AND RTRIM(ISNULL(Valor, '')) <> '1';
GO

-- Comprobación (solo lectura)
SELECT RTRIM(Clave) AS Clave, RTRIM(Usuario) AS Usuario, RTRIM(ISNULL(Valor, '')) AS Valor, [Fecha Modificación]
FROM ParametrosUsuario
WHERE Empresa = '1' AND Clave = 'Reparto.CargaObligatoria';
GO
