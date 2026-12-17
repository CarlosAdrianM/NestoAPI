-- Anula la cuenta 55500049 «Reem.pendientes amazon UK» (Carlos, 17/12/26). La API no puede: solo el rol Administración tiene UPDATE en
-- PlanCuentas. Solo la anula si sigue a cero y no hay prepagos sin facturar con ella. Se puede lanzar dos veces.
USE NV;
SET NOCOUNT ON;

IF (SELECT ISNULL(SUM(Debe - Haber), 0) FROM Contabilidad WHERE Empresa = '1' AND [Nº Cuenta] = '55500049') <> 0
    PRINT 'No se anula: la cuenta tiene saldo.';
ELSE IF EXISTS (SELECT 1 FROM Prepagos WHERE Empresa = '1' AND CuentaContable = '55500049' AND Factura IS NULL)
    PRINT 'No se anula: hay prepagos sin facturar con esta cuenta.';
ELSE
    UPDATE PlanCuentas SET Estado = -1 WHERE Empresa = '1' AND [Nº Cuenta] = '55500049' AND Estado >= 0;

SELECT Empresa, [Nº Cuenta], Concepto, Estado FROM PlanCuentas WHERE Empresa = '1' AND [Nº Cuenta] = '55500049';
