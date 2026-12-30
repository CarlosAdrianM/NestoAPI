/*
    Novedad 1811 (Carlos, Dirección, 30/12/26): límite de tiempo de los pedidos «Al completar el pedido» que llegan al fin de mes sin completar.
    SIN LANZAR: lo lanza Carlos como sa en NV. Idempotente. Da igual antes o después de publicar la API.

      1. dbo.FinDeMesAlCompletarValidaciones: quién validó, en el SEGUNDO cierre sin completarse, que el pedido se quede otro mes sin facturar.
           - Cierre: el mes que se cierra (SIEMPRE el día 1). La validación vale solo para ese cierre.
           - Una por empresa, pedido y cierre. Quitarla (DELETE de la API) borra la fila; el rastro queda en Modificaciones (Tabla «Pedidos»).
         Sin la tabla, el fin de mes factura como hasta ahora aunque el interruptor esté encendido, y la vista previa lo dice.
      2. El interruptor Facturacion.FinDeMes.AlCompletarConLimite («(defecto)»), que nace «Apagado» (si ya está, no se toca):
           'Apagado'    el fin de mes, como hasta ahora.
           'Sombra'     la vista previa enseña qué pasaría con cada pedido; no cambia nada de lo que se factura.
           'Encendido'  se aplica (como muy pronto, en el cierre de enero de 2027).

    GRANT: SELECT, INSERT y DELETE. Reglas en docs/claude/facturacion-contabilidad.md.
*/
SET NOCOUNT ON;
SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
USE NV;
GO
IF OBJECT_ID('dbo.FinDeMesAlCompletarValidaciones', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.FinDeMesAlCompletarValidaciones (
        Id int IDENTITY(1,1) NOT NULL CONSTRAINT PK_FinDeMesAlCompletarValidaciones PRIMARY KEY CLUSTERED,
        Empresa char(3) NOT NULL,
        Pedido int NOT NULL,
        Cierre date NOT NULL,                           -- primer día del mes que se cierra
        Usuario nvarchar(50) NOT NULL,
        Fecha datetime NOT NULL CONSTRAINT DF_FinDeMesAlCompletarValidaciones_Fecha DEFAULT (GETDATE()),
        CONSTRAINT CK_FinDeMesAlCompletarValidaciones_Cierre CHECK (DAY(Cierre) = 1),
        CONSTRAINT UQ_FinDeMesAlCompletarValidaciones UNIQUE (Empresa, Cierre, Pedido)
    );
    PRINT 'Creada dbo.FinDeMesAlCompletarValidaciones.';
END
ELSE
    PRINT 'dbo.FinDeMesAlCompletarValidaciones ya existía: no se cambia.';
GO
GRANT SELECT, INSERT, DELETE ON dbo.FinDeMesAlCompletarValidaciones TO [NUEVAVISION\RDS2016$];
GO
IF NOT EXISTS (SELECT 1 FROM ParametrosUsuario WHERE Empresa = '1' AND Clave = 'Facturacion.FinDeMes.AlCompletarConLimite' AND Usuario = '(defecto)')
BEGIN
    INSERT INTO ParametrosUsuario (Empresa, Clave, Usuario, Valor, Usuario2, [Fecha Modificación])
    VALUES ('1', 'Facturacion.FinDeMes.AlCompletarConLimite', '(defecto)', 'Apagado', 'Novedad1811', GETDATE());
    PRINT 'Creado el interruptor, apagado.';
END
GO
-- Para encenderlo (o ponerlo en 'Sombra'), aparte:
--   UPDATE ParametrosUsuario SET Valor = 'Sombra', Usuario2 = 'Novedad1811', [Fecha Modificación] = GETDATE()
--   WHERE Empresa = '1' AND Clave = 'Facturacion.FinDeMes.AlCompletarConLimite' AND Usuario = '(defecto)';
SELECT RTRIM(Clave) AS Clave, RTRIM(Usuario) AS Usuario, RTRIM(ISNULL(Valor, '')) AS Valor, [Fecha Modificación]
FROM ParametrosUsuario WHERE Empresa = '1' AND Clave = 'Facturacion.FinDeMes.AlCompletarConLimite';
GO
