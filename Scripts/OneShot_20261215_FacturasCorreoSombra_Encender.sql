/*
    Compras.FacturasCorreoSombra: encender EN SOMBRA el lector de facturas del buzón de Compras (decisión de Carlos, 15/12/26).

    Job compras-facturas-correo-sombra, L-V 9:45 y 12:45: lee el buzón y apunta en dbo.ComprasFacturasCorreoSombra qué adjuntos son facturas
    y de qué pedido. No adjunta nada, no registra facturas y no contesta a nadie. Resultados: GET api/FacturasProveedor/Correo/Sombra.

    Idempotente. Para APAGARLO: UPDATE de Valor a '0' en esa fila. Reglas en docs/claude/compras.md.
*/

SET NOCOUNT ON;
GO

IF NOT EXISTS (SELECT 1 FROM ParametrosUsuario WHERE Empresa = '1' AND Clave = 'Compras.FacturasCorreoSombra' AND Usuario = '(defecto)')
    INSERT INTO ParametrosUsuario (Empresa, Clave, Usuario, Valor, Usuario2, [Fecha Modificación])
    VALUES ('1', 'Compras.FacturasCorreoSombra', '(defecto)', '1', 'OneShot20261215', GETDATE());
ELSE
    UPDATE ParametrosUsuario SET Valor = '1', Usuario2 = 'OneShot20261215', [Fecha Modificación] = GETDATE()
    WHERE Empresa = '1' AND Clave = 'Compras.FacturasCorreoSombra' AND Usuario = '(defecto)' AND RTRIM(ISNULL(Valor, '')) <> '1';
GO

-- Comprobación (solo lectura)
SELECT RTRIM(Clave) AS Clave, RTRIM(Usuario) AS Usuario, RTRIM(ISNULL(Valor, '')) AS Valor, [Fecha Modificación]
FROM ParametrosUsuario
WHERE Empresa = '1' AND Clave = 'Compras.FacturasCorreoSombra';
GO
