/*
    Pagos.EnlacesPedidoAlPrepago: encenderlo (Carlos 04/12/26, NestoAPI#849 corte 2).

    Crea (o pone a «1») la fila de ParametrosUsuario empresa '1', «(defecto)», clave «Pagos.EnlacesPedidoAlPrepago». Sin fila = sombra
    (el cobro va al extracto y deja rastro en Modificaciones, Tabla «PagosTPV»); «1» = el cobro de un enlace de pago de un pedido SIN
    FACTURAR va al prepago de ese pedido (Origen ENLACE_TPV, con la fecha del cobro); «0» = apagado del todo. Reglas en
    docs/claude/facturacion-contabilidad.md («Enlaces de pago…») y docs/claude/prepagos.md.

    Lo que se comprobó antes de encender (04/12/26): prdCrearFacturaVta contabiliza el prepago en asiento aparte con Prepagos.FechaCobro
    (#860) y trgPrepagosProteger está lanzado (Nesto viejo ya no puede borrar un pedido con un prepago automático sin facturar).

    La fila no existía, y PUT api/ParametrosUsuario no crea la «(defecto)» (da 404): por eso va por script.
    Idempotente. Se puede lanzar con la cuenta de siempre (no crea objetos). No hace falta publicar ni reciclar el pool.
    Los cobros ya apuntados en el extracto no se mueven: se liquidan contra su factura como siempre.
    Vuelta atrás inmediata: UPDATE de Valor a '0' en esa fila (o borrarla para volver a la sombra).
*/

SET NOCOUNT ON;
GO

IF NOT EXISTS (SELECT 1 FROM ParametrosUsuario WHERE Empresa = '1' AND Clave = 'Pagos.EnlacesPedidoAlPrepago' AND Usuario = '(defecto)')
    INSERT INTO ParametrosUsuario (Empresa, Clave, Usuario, Valor, Usuario2, [Fecha Modificación])
    VALUES ('1', 'Pagos.EnlacesPedidoAlPrepago', '(defecto)', '1', 'OneShot20261204', GETDATE());
ELSE
    UPDATE ParametrosUsuario SET Valor = '1', Usuario2 = 'OneShot20261204', [Fecha Modificación] = GETDATE()
    WHERE Empresa = '1' AND Clave = 'Pagos.EnlacesPedidoAlPrepago' AND Usuario = '(defecto)' AND RTRIM(ISNULL(Valor, '')) <> '1';
GO

-- Comprobación (solo lectura)
SELECT RTRIM(Clave) AS Clave, RTRIM(Usuario) AS Usuario, RTRIM(ISNULL(Valor, '')) AS Valor, [Fecha Modificación]
FROM ParametrosUsuario
WHERE Empresa = '1' AND Clave = 'Pagos.EnlacesPedidoAlPrepago';
GO
