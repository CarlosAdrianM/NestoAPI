/*
    Medida 3 de los prepagos (Carlos, Dirección, 01/12/26): DE DÓNDE VIENE UN PREPAGO.

    dbo.Prepagos.Origen (varchar(20) NULL):
        NULL            = puesto a mano (transferencia, efectivo, lo que sea): se modifica y se borra como siempre.
        'APP'           = cobro de la app / la tienda de clientes (TNV) con tarjeta o con Aplázame (ServicioPagos, #436 y #663).
        'ENLACE_TPV'    = cobro de un enlace de pago (TPV virtual) de un pedido sin facturar (ServicioPagos, #849).
        'PAGO_PLAZOS'   = pago a plazos con una financiera (RepositorioPagoAPlazos, #864).
        'CANAL_EXTERNO' = Amazon, Miravia, la tienda online (lo manda Nesto, CanalesExternos, en el POST del pedido).
    Un prepago con Origen NO nulo es AUTOMÁTICO: la API no deja cambiarle importe, fecha de cobro ni cuenta, ni quitarlo (400 de usted).
    Lo que sí: facturarlo (Factura), moverlo de pedido cuando sus líneas se van a otro (medida 1) y que su propio camino lo corrija
    (cancelar o ajustar un pago a plazos).

    La columna NO está en el EDMX: la API la lee y la escribe con SQL aparte y, sin ella, todo funciona como hoy (ningún prepago es
    automático). Tras lanzar el script, la API la ve sola en la siguiente comprobación (no hace falta publicar).

    RELLENO DE LOS QUE YA HAY (solo sin facturar, y solo los INEQUÍVOCOS por el concepto; ante la duda, NULL):
        'Tarjeta app pedido %'  -> 'APP'         (solo lo escribe ServicioPagos: ProveedorCobroCarrito.Redsys)
        'Aplazame app pedido %' -> 'APP'         (solo la API: el carrito de la app con Aplázame y el pago a plazos con Aplázame,
                                                  que comparten prefijo; los dos son automáticos y se protegen igual)
        'Enlace pago pedido %'  -> 'ENLACE_TPV'  (solo ReglaCobroEnlaceAlPrepago.ConceptoPrepago, #849)
    Los de canales externos («Amazon.es 402-…», el prefijo de la tienda + forma de pago) NO se rellenan: el concepto no los distingue
    con seguridad de uno puesto a mano. Se quedan NULL (como hoy) y los nuevos llegarán marcados cuando Nesto mande Origen.
    Los ya facturados no se tocan (no hace falta: ya están contabilizados).

    ORDEN: lanzar DESPUÉS de OneShot_20261201_Prepagos_BorrarHuerfanosAnterioresNov26.sql y ANTES del disparador opcional
    (Prepagos_Disparador_Proteger.sql). Lanzar como sa en NV. Idempotente. La columna va en su propio lote y con EXEC (el lote entero
    se compila antes de ejecutarse). Sin GRANTs nuevos: la API ya lee y escribe dbo.Prepagos.
*/
SET NOCOUNT ON;
USE NV;
GO
-- Columna Origen (en su propio lote)
IF NOT EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID(N'dbo.Prepagos') AND name = N'Origen')
BEGIN
    EXEC(N'ALTER TABLE dbo.Prepagos ADD Origen varchar(20) NULL');
    PRINT 'Prepagos: añadida Origen (NULL = a mano, como hasta hoy).';
END
ELSE
    PRINT 'Prepagos: Origen ya existía; no se toca.';
GO
-- Relleno de los sin facturar inequívocos (solo los que aún no tienen origen: se puede lanzar las veces que haga falta)
UPDATE dbo.Prepagos SET Origen = 'APP'
WHERE Origen IS NULL AND Factura IS NULL AND (ConceptoAdicional LIKE N'Tarjeta app pedido %' OR ConceptoAdicional LIKE N'Aplazame app pedido %');
PRINT CONCAT('Prepagos: marcados como APP: ', @@ROWCOUNT);

UPDATE dbo.Prepagos SET Origen = 'ENLACE_TPV'
WHERE Origen IS NULL AND Factura IS NULL AND ConceptoAdicional LIKE N'Enlace pago pedido %';
PRINT CONCAT('Prepagos: marcados como ENLACE_TPV: ', @@ROWCOUNT);
GO
-- Comprobación
SELECT c.name AS Columna, t.name AS Tipo, c.max_length AS Longitud, c.is_nullable AS AdmiteNulos
FROM sys.columns c
JOIN sys.types t ON t.user_type_id = c.user_type_id
WHERE c.object_id = OBJECT_ID(N'dbo.Prepagos') AND c.name = N'Origen';

SELECT ISNULL(Origen, '(a mano)') AS Origen, COUNT(*) AS Prepagos, SUM(Importe) AS Importe
FROM dbo.Prepagos
WHERE Factura IS NULL
GROUP BY Origen;
GO
