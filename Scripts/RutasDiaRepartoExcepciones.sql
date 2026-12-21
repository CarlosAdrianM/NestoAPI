/*
    Excepciones del día de reparto de nuestra ruta (rutas AT/16 con día por código postal o por contacto). Carlos 21/12/26.

    Ejecutar en SSMS contra NV como sa (CREATE y GRANT: el login nuevavision no puede). Idempotente: se puede lanzar dos
    veces. No está en el EDMX (la API la lee y escribe con SQL a mano), así que se puede lanzar antes o después del deploy:
    sin ella, el día de reparto funciona como hasta ahora (el día de la ruta y, si es festivo, el siguiente laborable) y
    GET/POST/DELETE api/Festivos/RutaInterna contestan 503. PERO las fechas de Navidad de abajo solo cuentan con la tabla:
    para que la ruta del jueves 24/12 salga el miércoles 23/12, hay que lanzarlo ANTES del picking de las 9:00 del 23/12 (y
    mejor antes, para que los pedidos que se graben ya cojan la fecha buena).

    Una fila = una fecha NOMINAL (el día en que tocaría la ruta esa semana, de lunes a viernes; afecta a los pedidos cuyo día
    de reparto es ese día de la semana) y la fecha en que sale de verdad, antes o después. La fecha de reparto manda tal cual:
    la API comprueba al guardar que no sea fin de semana ni festivo de reparto propio, y como mucho 7 días de diferencia.
    Las de días pasados no estorban (se quedan como constancia). La API las lee en caché de 10 minutos (al cambiarlas por
    la API, al momento; si se tocan aquí a mano, tardan hasta 10 minutos en verse).

    PRECAUCIÓN (#542, #294): nada de índices filtrados ni de columnas calculadas indexadas.
    GRANT: SELECT, INSERT, UPDATE y DELETE (la API las crea, cambia y borra; el rastro queda en Modificaciones).
*/

SET NOCOUNT ON;
USE NV;
GO

IF OBJECT_ID(N'dbo.RutasDiaRepartoExcepciones', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.RutasDiaRepartoExcepciones (
        FechaNominal date NOT NULL,                     -- el día en que tocaría la ruta (lunes a viernes)
        FechaReparto date NOT NULL,                     -- el día en que sale de verdad
        Motivo nvarchar(200) NOT NULL,
        Usuario nvarchar(50) NOT NULL CONSTRAINT DF_RutasDiaRepartoExcepciones_Usuario DEFAULT (SUSER_SNAME()),
        FechaModificacion datetime NOT NULL CONSTRAINT DF_RutasDiaRepartoExcepciones_Fecha DEFAULT (GETDATE()),
        CONSTRAINT PK_RutasDiaRepartoExcepciones PRIMARY KEY CLUSTERED (FechaNominal),
        CONSTRAINT CK_RutasDiaRepartoExcepciones_Distintas CHECK (FechaReparto <> FechaNominal)
    );
END
GO

GRANT SELECT, INSERT, UPDATE, DELETE ON dbo.RutasDiaRepartoExcepciones TO [NUEVAVISION\RDS2016$];
GO

-- Navidad 2026 (Carlos 21/12/26): la ruta del jueves sale el miércoles y la del viernes, el lunes siguiente.
-- Solo inserta las que no estén (si alguien ya la cambió por la API, se respeta).
DECLARE @Navidad TABLE (FechaNominal date NOT NULL, FechaReparto date NOT NULL, Motivo nvarchar(200) NOT NULL);
INSERT INTO @Navidad (FechaNominal, FechaReparto, Motivo) VALUES
    ('20261224', '20261223', N'Nochebuena: la ruta del jueves sale el miércoles'),
    ('20261225', '20261228', N'Navidad: la ruta del viernes sale el lunes'),
    ('20261231', '20261230', N'Nochevieja: la ruta del jueves sale el miércoles'),
    ('20270101', '20270104', N'Año Nuevo: la ruta del viernes sale el lunes');

INSERT INTO dbo.RutasDiaRepartoExcepciones (FechaNominal, FechaReparto, Motivo, Usuario, FechaModificacion)
SELECT n.FechaNominal, n.FechaReparto, n.Motivo, N'NUEVAVISION\Carlos', GETDATE()
FROM @Navidad n
WHERE NOT EXISTS (SELECT 1 FROM dbo.RutasDiaRepartoExcepciones e WHERE e.FechaNominal = n.FechaNominal);

INSERT INTO Modificaciones (Tabla, Anterior, Nuevo, Usuario)
SELECT N'RutasDiaRepartoExcepciones', CONCAT(CONVERT(char(10), n.FechaNominal, 103), N': sin excepción'),
       CONCAT(CONVERT(char(10), n.FechaNominal, 103), N': ', CONVERT(char(10), n.FechaReparto, 103), N' ', n.Motivo), N'NUEVAVISION\Carlos'
FROM @Navidad n
JOIN dbo.RutasDiaRepartoExcepciones e ON e.FechaNominal = n.FechaNominal AND e.FechaReparto = n.FechaReparto
WHERE NOT EXISTS (SELECT 1 FROM Modificaciones m WHERE m.Tabla = N'RutasDiaRepartoExcepciones'
                  AND m.Nuevo LIKE CONCAT(CONVERT(char(10), n.FechaNominal, 103), N':%'));
GO

-- Comprobación: las cuatro de Navidad
SELECT FechaNominal, DATENAME(weekday, FechaNominal) AS DiaNominal, FechaReparto, DATENAME(weekday, FechaReparto) AS DiaReparto, Motivo, Usuario
FROM dbo.RutasDiaRepartoExcepciones ORDER BY FechaNominal;
GO
