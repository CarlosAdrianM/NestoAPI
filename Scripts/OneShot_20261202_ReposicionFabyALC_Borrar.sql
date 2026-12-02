/*
    URGENTE (02/12/26, sugerencia 1561 de Paloma): borrar la reposición especial de Faby de Alcobendas a Algete que se creó esta mañana
    por la API (POST api/Reposiciones/Exceso, 169 referencias y 359 unidades) y que sigue EN PREPARACIÓN (sin número de traspaso).
    Paloma y Santiago han decidido hacerla el miércoles 09/12, y mientras exista NO deja hacer la reposición puntual de hoy
    («Primero envía la de hoy.»): la puntual se bloquea con cualquier línea en preparación, aunque esté a 0.

    La API no tiene (todavía) forma de descartar una reposición en preparación: solo deja bajar cada línea a 0, y eso no la quita.

    Qué borra: las filas de PreExtrProducto del diario 'RepoAlcAlg', empresa 1, SIN número de traspaso, creadas hoy por
    NUEVAVISION\Carlos, estado 3. Son exactamente 169 filas y 359 unidades (comprobado a las 11:10). Si no cuadra ese recuento
    (porque alguien ha cambiado algo o se ha mezclado otra reposición), NO borra nada y lo dice.
    No toca stock ni ExtractoProducto: una reposición en preparación todavía no ha movido nada.

    Lanzar como sa en NV. Idempotente: la segunda vez dice que no hay nada.
*/
SET NOCOUNT ON;
USE NV;
GO

DECLARE @filas int, @unidades int, @otras int;
SELECT @filas = COUNT(*), @unidades = ISNULL(SUM(CAST(Cantidad AS int)), 0)
FROM PreExtrProducto
WHERE Empresa = '1' AND Diario = 'RepoAlcAlg' AND ISNULL([NºTraspaso], 0) = 0 AND Estado = 3
  AND RTRIM(Usuario) = 'NUEVAVISION\Carlos' AND Fecha >= '20261202' AND Fecha < '20261203';
SELECT @otras = COUNT(*)
FROM PreExtrProducto
WHERE Empresa = '1' AND Diario = 'RepoAlcAlg' AND ISNULL([NºTraspaso], 0) = 0
  AND NOT (Estado = 3 AND RTRIM(Usuario) = 'NUEVAVISION\Carlos' AND Fecha >= '20261202' AND Fecha < '20261203');

PRINT 'Filas de la reposición de Faby en preparación: ' + CAST(@filas AS varchar(10)) + ' (' + CAST(@unidades AS varchar(10)) + ' unidades). Otras filas en preparación en ese diario: ' + CAST(@otras AS varchar(10)) + '.';

IF @filas = 0
    PRINT 'No hay nada que borrar (¿ya se lanzó?).';
ELSE IF @filas <> 169 OR @otras <> 0
    PRINT 'NO SE BORRA NADA: se esperaban 169 filas y ninguna otra en preparación. Revíselo antes (puede haberse mezclado otra reposición).';
ELSE
BEGIN
    BEGIN TRANSACTION;
    DELETE FROM PreExtrProducto
    WHERE Empresa = '1' AND Diario = 'RepoAlcAlg' AND ISNULL([NºTraspaso], 0) = 0 AND Estado = 3
      AND RTRIM(Usuario) = 'NUEVAVISION\Carlos' AND Fecha >= '20261202' AND Fecha < '20261203';
    IF @@ROWCOUNT = 169
    BEGIN
        COMMIT TRANSACTION;
        PRINT 'Borradas las 169 filas. Alcobendas ya no tiene ninguna reposición en preparación: puede hacer la puntual.';
    END
    ELSE
    BEGIN
        ROLLBACK TRANSACTION;
        PRINT 'El borrado no afectó a 169 filas: deshecho, no se ha borrado nada.';
    END
END
GO

-- Comprobación: debe salir vacío
SELECT RTRIM(Diario) AS Diario, RTRIM([Almacén]) AS Almacen, Estado, COUNT(*) AS Filas, SUM(CAST(Cantidad AS int)) AS Unidades
FROM PreExtrProducto
WHERE Empresa = '1' AND Diario = 'RepoAlcAlg' AND ISNULL([NºTraspaso], 0) = 0
GROUP BY Diario, [Almacén], Estado;
GO
