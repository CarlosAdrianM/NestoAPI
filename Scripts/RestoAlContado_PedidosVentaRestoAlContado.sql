/*
    El resto al contado (Carlos 15/12/26): «El resto al contado, pero avisando antes al usuario y que lo acepte explícitamente».
    Un pedido «Por entregas» con plazos PARTIDOS (2/30, 3/30…) que la ficha del cliente solo admite a partir de un importe
    (CondPagoClientes.ImporteMínimo; p. ej. el 2858: 3/30 desde 301 €) se factura en varias veces. Hasta ahora el resto pequeño
    (990 € y después 10 €) se facturaba también a 30/60/90.

    Esta tabla guarda la ACEPTACIÓN de cada pedido: quién, cuándo, para qué plazos y con qué importe mínimo. Una por pedido (la última
    manda: se sobrescribe si se vuelve a aceptar, p. ej. con otros plazos). La escribe la API al guardar el pedido (PUT/POST de
    api/PedidosVenta con AceptaRestoAlContado = true) y la lee al facturar (ServicioFacturas.CrearFactura, el único sitio que llama a
    prdCrearFacturaVta): solo con la aceptación guardada y para los mismos plazos, una factura que NO es la primera del pedido y deja lo
    que le queda por facturar por debajo del mínimo aceptado se hace al contado; el pedido conserva sus plazos.

    Sin esta tabla la API no pregunta ni factura nada al contado: todo como hasta ahora. Además hace falta el interruptor
    (ParametrosUsuario, empresa 1, «(defecto)», Clave Facturacion.RestoAlContado, Valor «1»; sin fila = apagado), en el bloque del final,
    COMENTADO: encenderlo es decisión aparte.

    GRANT: SELECT, INSERT y UPDATE (la API no borra filas).
    Lanzar como sa en NV. Idempotente.
*/
SET NOCOUNT ON;
SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
USE NV;
GO
IF OBJECT_ID('dbo.PedidosVentaRestoAlContado', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.PedidosVentaRestoAlContado (
        Empresa char(3) NOT NULL,
        Pedido int NOT NULL,
        PlazosPago char(10) NOT NULL,                  -- los plazos para los que se aceptó (si el pedido cambia de plazos, no vale)
        ImporteMinimo money NOT NULL,                  -- el mínimo de la ficha que se aceptó (con IVA, como el Total de las líneas)
        Usuario nvarchar(256) NULL,                    -- quien lo aceptó (con dominio)
        Fecha datetime NOT NULL CONSTRAINT DF_PedidosVentaRestoAlContado_Fecha DEFAULT (GETDATE()),
        CONSTRAINT PK_PedidosVentaRestoAlContado PRIMARY KEY CLUSTERED (Empresa, Pedido)
    );
    PRINT 'Creada dbo.PedidosVentaRestoAlContado.';
END
ELSE
    PRINT 'dbo.PedidosVentaRestoAlContado ya existía: no se cambia.';
GO
-- La API la lee por número de pedido (único en todas las empresas: un pedido traspasado a la espejo conserva el número).
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_PedidosVentaRestoAlContado_Pedido' AND object_id = OBJECT_ID('dbo.PedidosVentaRestoAlContado'))
BEGIN
    CREATE NONCLUSTERED INDEX IX_PedidosVentaRestoAlContado_Pedido ON dbo.PedidosVentaRestoAlContado (Pedido) INCLUDE (PlazosPago, ImporteMinimo, Usuario, Fecha);
    PRINT 'Creado el índice IX_PedidosVentaRestoAlContado_Pedido.';
END
ELSE
    PRINT 'El índice IX_PedidosVentaRestoAlContado_Pedido ya existía.';
GO
GRANT SELECT, INSERT, UPDATE ON dbo.PedidosVentaRestoAlContado TO [NUEVAVISION\RDS2016$];
GO

/*
-- Interruptor (decisión aparte, NO se enciende con este script). La fila «(defecto)» a «0» deja la clave visible y apagada; «1» enciende.
IF NOT EXISTS (SELECT 1 FROM dbo.ParametrosUsuario WHERE Empresa = '1' AND Usuario = '(defecto)' AND Clave = 'Facturacion.RestoAlContado')
    INSERT INTO dbo.ParametrosUsuario (Empresa, Clave, Usuario, Valor, Usuario2, [Fecha Modificación])
    VALUES ('1', 'Facturacion.RestoAlContado', '(defecto)', '0', 'RestoAlContado', GETDATE());
-- UPDATE dbo.ParametrosUsuario SET Valor = '1' WHERE Empresa = '1' AND Usuario = '(defecto)' AND Clave = 'Facturacion.RestoAlContado';
GO
*/
