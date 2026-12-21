/*
    Prepago 118555 (48,34 €, enlace de pago 4C4AF0C41858, pedido 933660 del cliente 41858). Carlos 21/12/26.

    El pedido 933660 se cobró por enlace y después se quedó sin líneas: los portes se borraron y el producto pasó al pedido
    933643, que se facturó en la NV2620409. El prepago quedó huérfano y la factura con 39,88 € pendientes.

    El cobro YA está contabilizado por la API (asiento 1215078 del 21/12/26, fecha 18/12/26, cuenta 57200013):
    39,88 € liquidan el efecto de la NV2620409 y 8,46 € quedan a cuenta del cliente. Este script solo quita el prepago,
    para que el mismo dinero no se vuelva a contabilizar si alguien llenara y facturara el pedido 933660.

    Ejecutar en SSMS contra NV como sa. Idempotente. El disparador trgPrepagosProteger no deja borrar el prepago de un
    enlace de pago: se abre su paso solo en esta sesión (SESSION_CONTEXT NestoAPI.PrepagoAutomatico) y se cierra al acabar.
*/
SET NOCOUNT ON;
USE NV;
GO
IF NOT EXISTS (SELECT 1 FROM ExtractoCliente WHERE Empresa = '1' AND Asiento = 1215078 AND Número = '41858')
BEGIN
    RAISERROR('No se encuentra el asiento 1215078 del cliente 41858: no se borra el prepago.', 16, 1);
    RETURN;
END
IF EXISTS (SELECT 1 FROM Prepagos WHERE Id = 118555 AND Pedido = 933660 AND Importe = 48.34 AND Factura IS NULL)
BEGIN
    EXEC sys.sp_set_session_context @key = N'NestoAPI.PrepagoAutomatico', @value = 1;
    BEGIN TRANSACTION;
    INSERT INTO Modificaciones (Tabla, Anterior, Nuevo, Usuario)
    SELECT N'Prepagos',
           CONCAT(N'Prepago ', Id, N' pedido ', Pedido, N' ', CONVERT(varchar(20), Importe), N' € ', RTRIM(ConceptoAdicional)),
           N'Borrado: contabilizado como cobro en el asiento 1215078 (39,88 a NV2620409 y 8,46 a cuenta)',
           N'NUEVAVISION\Carlos'
    FROM Prepagos WHERE Id = 118555;
    DELETE FROM Prepagos WHERE Id = 118555;
    COMMIT TRANSACTION;
    EXEC sys.sp_set_session_context @key = N'NestoAPI.PrepagoAutomatico', @value = NULL;
    PRINT 'Prepago 118555 borrado.';
END
ELSE
    PRINT 'El prepago 118555 ya no está (o ha cambiado): no se hace nada.';
GO
SELECT Id, Pedido, Importe, Factura FROM Prepagos WHERE Id = 118555;
GO
