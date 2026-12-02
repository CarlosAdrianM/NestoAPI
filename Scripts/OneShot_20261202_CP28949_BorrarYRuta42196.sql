/*
    Incidencia 1540 (01/12/26): Google dio el código postal 28949, que no existe, al dar de alta el cliente 42196 (avenida de Montecarmelo,
    Madrid; el bueno es el 28049). La API creó el 28949 en CodigosPostales con ruta «00» y vendedor «NV». La ficha ya tiene el CP bueno
    (corregido el 01/12 por la API), pero su RUTA se quedó en «00».

    Qué hace (Carlos, 02/12/26: «Sí, prepáralo»):
      1. Pone a la ficha 42196 (todos sus contactos con CP 28049 y ruta «00») la ruta del CP 28049 (hoy «FW»), leída de CodigosPostales.
      2. Borra el CP 28949 de CodigosPostales SOLO si ningún cliente lo usa.
    Enseña el antes y el después. Idempotente: lanzado dos veces, la segunda no cambia nada.
    Desde el arreglo del 02/12 (ReglaCodigoPostalGoogle, CartoCiudad) la API ya no crea códigos postales inventados por Google.

    Lanzar como sa en NV.
*/
SET NOCOUNT ON;
USE NV;
GO

PRINT '--- ANTES';
SELECT RTRIM(Número) AS CP, RTRIM(Descripción) AS Descripcion, RTRIM(Ruta) AS Ruta, RTRIM(Vendedor) AS Vendedor
FROM CodigosPostales WHERE Empresa = '1' AND Número IN ('28949', '28049');
SELECT RTRIM([Nº Cliente]) AS Cliente, RTRIM(Contacto) AS Contacto, RTRIM(CodPostal) AS CP, RTRIM(Ruta) AS Ruta, RTRIM(Vendedor) AS Vendedor
FROM Clientes WHERE Empresa = '1' AND [Nº Cliente] = '42196';
GO

-- 1. La ruta de la ficha: la del código postal bueno.
DECLARE @ruta varchar(10) = (SELECT RTRIM(Ruta) FROM CodigosPostales WHERE Empresa = '1' AND Número = '28049');
IF @ruta IS NULL OR @ruta = '' OR @ruta = '00'
    PRINT 'El CP 28049 no tiene una ruta válida en CodigosPostales: no se cambia la ruta de la ficha.';
ELSE
BEGIN
    UPDATE Clientes SET Ruta = @ruta
    WHERE Empresa = '1' AND [Nº Cliente] = '42196' AND RTRIM(CodPostal) = '28049' AND RTRIM(ISNULL(Ruta, '')) = '00';
    PRINT 'Contactos de la ficha 42196 pasados a la ruta ' + @ruta + ': ' + CAST(@@ROWCOUNT AS varchar(10));
END
GO

-- 2. El código postal inventado, solo si nadie lo usa.
IF EXISTS (SELECT 1 FROM Clientes WHERE Empresa = '1' AND RTRIM(CodPostal) = '28949')
    PRINT 'El CP 28949 lo usa algún cliente: NO se borra. Revíselo antes.';
ELSE
BEGIN
    DELETE FROM CodigosPostales WHERE Empresa = '1' AND Número = '28949' AND RTRIM(Ruta) = '00' AND RTRIM(Vendedor) = 'NV';
    PRINT 'Filas del CP 28949 borradas: ' + CAST(@@ROWCOUNT AS varchar(10));
END
GO

PRINT '--- DESPUÉS';
SELECT RTRIM(Número) AS CP, RTRIM(Descripción) AS Descripcion, RTRIM(Ruta) AS Ruta, RTRIM(Vendedor) AS Vendedor
FROM CodigosPostales WHERE Empresa = '1' AND Número IN ('28949', '28049');
SELECT RTRIM([Nº Cliente]) AS Cliente, RTRIM(Contacto) AS Contacto, RTRIM(CodPostal) AS CP, RTRIM(Ruta) AS Ruta, RTRIM(Vendedor) AS Vendedor
FROM Clientes WHERE Empresa = '1' AND [Nº Cliente] = '42196';
GO
