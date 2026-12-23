/*
    Compras.FacturasCorreoAdjuntar: guardar como documentos de proveedor las facturas SEGURAS del buzón de Compras (corte 3, 23/12/26).
    SIN LANZAR: lo lanza Carlos, después de publicar la API. Sin esta fila, APAGADO.

    @Valor:
      'Ensayo'     el job (L-V 9:45 y 12:45) dice en ELMAH qué facturas adjuntaría; no escribe nada.
      'Encendido'  las adjunta (blob + dbo.PedidosCompraAdjuntos, ámbito «Compras»).
      'Apagado'    nada.

    Necesita además Compras.FacturasCorreoSombra = 1 (ya encendida). Idempotente. Reglas en docs/claude/compras.md.
*/
SET NOCOUNT ON;
USE NV;
GO
DECLARE @Valor varchar(20) = 'Ensayo';   -- cambiar a 'Encendido' cuando el ensayo convenza

IF @Valor NOT IN ('Ensayo', 'Encendido', 'Apagado')
    RAISERROR(N'@Valor tiene que ser Ensayo, Encendido o Apagado: no se cambia nada.', 16, 1);
ELSE IF NOT EXISTS (SELECT 1 FROM ParametrosUsuario WHERE Empresa = '1' AND Clave = 'Compras.FacturasCorreoAdjuntar' AND Usuario = '(defecto)')
    INSERT INTO ParametrosUsuario (Empresa, Clave, Usuario, Valor, Usuario2, [Fecha Modificación])
    VALUES ('1', 'Compras.FacturasCorreoAdjuntar', '(defecto)', @Valor, 'OneShot20261223', GETDATE());
ELSE
    UPDATE ParametrosUsuario SET Valor = @Valor, Usuario2 = 'OneShot20261223', [Fecha Modificación] = GETDATE()
    WHERE Empresa = '1' AND Clave = 'Compras.FacturasCorreoAdjuntar' AND Usuario = '(defecto)' AND RTRIM(ISNULL(Valor, '')) <> @Valor;
GO
-- Comprobación (solo lectura)
SELECT RTRIM(Clave) AS Clave, RTRIM(Usuario) AS Usuario, RTRIM(ISNULL(Valor, '')) AS Valor, [Fecha Modificación]
FROM ParametrosUsuario
WHERE Empresa = '1' AND Clave = 'Compras.FacturasCorreoAdjuntar';
GO
