/*
    Incidencia 1809 (Santiago y Carlos, 30/12/26): los inmovilizados 1822 y 1828 tenían los dos «n/s 101266» en la descripción.

    Lo comprobado en los datos y confirmado por Santiago en el hilo (comentario 2360):
      - El 101266 es el que se entregó al cliente 42191 (registro de Alquileres 2042, pedido 932396) -> inmovilizado 1828. Está bien.
      - El del cliente 17983 (registro 1716, pedido 920837, entrada facturada el 30/06/26) es el 99236 -> inmovilizado 1822.
        La 101266 no pudo ser: se recibió el 11/08/26 (compra 219778), después de esa entrega.

    Qué hace:
      1. Inmovilizado 1822: descripción «… n/s 99236» y sus columnas Producto / NumeroSerie.
      2. Inmovilizado 1828: solo rellena Producto / NumeroSerie (la descripción ya es correcta).
      3. Registro de Alquileres 2042: su fecha de entrega era 30/06/26, copiada del 1716. Se pone la del albarán de su pedido
         932396 (03/12/26). SI SANTIAGO DICE OTRA FECHA, cambiar @EntregaReal antes de lanzar (o comentar ese bloque).

    Se puede lanzar dos veces: solo toca lo que sigue como estaba antes. Lanzar como sa en la base de datos NV.
*/
SET NOCOUNT ON;
SET XACT_ABORT ON;

DECLARE @EntregaReal date = '20261203';

BEGIN TRANSACTION;

SELECT 'Antes' AS Momento, RTRIM(Número) AS Inmovilizado, RTRIM(Descripción) AS Descripcion, RTRIM(ISNULL(Producto, '')) AS Producto, RTRIM(ISNULL(NumeroSerie, '')) AS NumeroSerie
FROM dbo.Inmovilizados WHERE Empresa = '1' AND Número IN ('1822', '1828');

UPDATE dbo.Inmovilizados
SET Descripción = REPLACE(Descripción, N'n/s 101266', N'n/s 99236'),
    Producto = '40252',
    NumeroSerie = '99236'
WHERE Empresa = '1' AND Número = '1822'
  AND (Descripción LIKE N'%n/s 101266%' OR ISNULL(NumeroSerie, '') <> '99236');

UPDATE dbo.Inmovilizados
SET Producto = '40252',
    NumeroSerie = '101266'
WHERE Empresa = '1' AND Número = '1828'
  AND Descripción LIKE N'%n/s 101266%' AND ISNULL(NumeroSerie, '') <> '101266';

UPDATE dbo.CabAlquileres
SET FechaEntrega = @EntregaReal
WHERE Empresa = '1' AND Número = 2042 AND Cliente = '42191' AND CAST(FechaEntrega AS date) = '20260630';

SELECT 'Después' AS Momento, RTRIM(Número) AS Inmovilizado, RTRIM(Descripción) AS Descripcion, RTRIM(ISNULL(Producto, '')) AS Producto, RTRIM(ISNULL(NumeroSerie, '')) AS NumeroSerie
FROM dbo.Inmovilizados WHERE Empresa = '1' AND Número IN ('1822', '1828');

SELECT Número AS Registro, RTRIM(Cliente) AS Cliente, RTRIM(ISNULL(Inmovilizado, '')) AS Inmovilizado, RTRIM(ISNULL(NumeroSerie, '')) AS NumeroSerie, CAST(FechaEntrega AS date) AS FechaEntrega
FROM dbo.CabAlquileres WHERE Empresa = '1' AND Número IN (1716, 2042);

COMMIT TRANSACTION;
