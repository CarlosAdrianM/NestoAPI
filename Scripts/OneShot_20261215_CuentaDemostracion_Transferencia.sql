/*
    Cuenta de demostración de la app (revisión de Apple): cliente 42246 de la empresa 1.
    Nació con EFC/CONTADO y la app nunca ofrece el efectivo, así que solo salían la tarjeta y Google Pay / Apple Pay: el revisor no podía
    terminar un pedido. Con TRN/CONTADO en su ficha, la app ofrece también la transferencia. Una fila, de un cliente ficticio. Idempotente.
*/
SET NOCOUNT ON;
UPDATE cp
SET FormaPago = 'TRN'
FROM dbo.CondPagoClientes AS cp
INNER JOIN dbo.Clientes AS c ON c.Empresa = cp.Empresa AND c.[Nº Cliente] = cp.[Nº Cliente] AND c.Contacto = cp.Contacto
WHERE cp.Empresa = '1' AND cp.[Nº Cliente] = '42246' AND c.Nombre LIKE 'CLIENTE DE DEMOSTRACI%' AND cp.FormaPago = 'EFC';
SELECT @@ROWCOUNT AS Cambiadas;

-- Comprobación: tiene que salir TRN / CONTADO
SELECT [Nº Cliente] AS Cliente, Contacto, FormaPago, PlazosPago, ImporteMínimo
FROM dbo.CondPagoClientes WHERE Empresa = '1' AND [Nº Cliente] = '42246';
