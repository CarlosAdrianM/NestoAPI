/*
    Clientes.CuentaDemostracion: encender la cuenta de demostración de la app de clientes para la revisión de Apple (15/12/26).

    ANTES de lanzarlo: (1) API publicada con e9947da2 y 2d76ce6b, y con Clientes.CuentaDemostracion.Correo y
    Clientes.CuentaDemostracion.Codigo (6 cifras) en secretos.config; (2) ficha «Cliente de demostración» creada en Nesto con ese correo en su
    persona de contacto. Si falta el correo o el código, la cuenta sigue apagada aunque esta fila valga «1».

    Idempotente. No crea objetos. Tarda como mucho 1 minuto en notarse (caché). No hace falta reciclar el pool.
    APAGARLA cuando Apple acabe: UPDATE de Valor a '0' en esa fila (los tokens de demostración dejan de valer).
    Reglas en docs/claude/clientes.md.
*/

SET NOCOUNT ON;
GO

IF NOT EXISTS (SELECT 1 FROM ParametrosUsuario WHERE Empresa = '1' AND Clave = 'Clientes.CuentaDemostracion' AND Usuario = '(defecto)')
    INSERT INTO ParametrosUsuario (Empresa, Clave, Usuario, Valor, Usuario2, [Fecha Modificación])
    VALUES ('1', 'Clientes.CuentaDemostracion', '(defecto)', '1', 'OneShot20261215', GETDATE());
ELSE
    UPDATE ParametrosUsuario SET Valor = '1', Usuario2 = 'OneShot20261215', [Fecha Modificación] = GETDATE()
    WHERE Empresa = '1' AND Clave = 'Clientes.CuentaDemostracion' AND Usuario = '(defecto)' AND RTRIM(ISNULL(Valor, '')) <> '1';
GO

-- Comprobación (solo lectura)
SELECT RTRIM(Clave) AS Clave, RTRIM(Usuario) AS Usuario, RTRIM(ISNULL(Valor, '')) AS Valor, [Fecha Modificación]
FROM ParametrosUsuario
WHERE Empresa = '1' AND Clave = 'Clientes.CuentaDemostracion';
GO
