/*
    02/12/26, tras OneShot_20261202_ReposicionFabyALC_Borrar.sql: ese script borró las 169 líneas de la reposición especial de Faby
    (ALC -> ALG, creada por POST api/Reposiciones/Exceso) pero NO su cabecera de dbo.ReposicionesTraspasos, que se quedó ABIERTA
    (NumTraspaso NULL, FechaPreparada NULL, Omitida NULL, Herramienta 'Nesto', FechaCorte NULL).

    Qué efecto tiene si se deja (leído en el código, 02/12/26):
    - Terminar numera la cabecera abierta MÁS RECIENTE de la ruta (SQL_NUMERAR_ABIERTA): la siguiente reposición ALC -> ALG que cree la
      API (el job o a mano) trae la suya, más reciente, y esta no se toca. Solo si la siguiente la hiciera Nesto viejo (sin cabecera),
      Terminar le pondría su número a ESTA (rastro equivocado: herramienta y usuario de la de Faby).
    - El job (BuscarTraspasoQueCubre) toma como «ya cubierta» cualquier cabecera no Omitida creada en el corte o después: solo afecta a
      cortes ALC -> ALG anteriores a la hora en que se creó (esta mañana) que el job no hubiera tratado ya. Los cortes de mañana en
      adelante son posteriores: el job de mañana no la ve. HayCabeceraDelDia solo mira las 'Automatico': tampoco la ve.
    - El relanzamiento a mano (POST api/Reposiciones/RellenarAutomatica) no la mira.
    Conclusión: no es urgente, pero conviene cerrarla igual que lo hace ahora DELETE api/Reposiciones/EnPreparacion (Omitida con el
    motivo), para que nunca la numere un Terminar de Nesto viejo.

    Qué hace: marca Omitida en la(s) cabecera(s) abierta(s) ALC -> ALG creadas hoy, SOLO si Alcobendas no tiene ahora ninguna línea en
    preparación hacia Algete (si la tiene, la abierta más reciente es la suya y no se toca nada). Idempotente.
    Lanzar en NV.
*/
SET NOCOUNT ON;
USE NV;
GO

DECLARE @enPreparacion int = (SELECT COUNT(*) FROM PreExtrProducto
                              WHERE Empresa = '1' AND Diario = 'RepoAlcAlg' AND [Almacén] <> 'ALC' AND Estado >= 0 AND ISNULL([NºTraspaso], 0) = 0);

SELECT Id, NumTraspaso, RTRIM(Origen) AS Origen, RTRIM(Destino) AS Destino, Herramienta, UsuarioCreacion, FechaCreacion, FechaCorte, FechaPreparada, Omitida
FROM dbo.ReposicionesTraspasos
WHERE Empresa = '1' AND Origen = 'ALC' AND Destino = 'ALG' AND NumTraspaso IS NULL AND FechaPreparada IS NULL AND Omitida IS NULL
  AND FechaCreacion >= '20261202' AND FechaCreacion < '20261203';

IF @enPreparacion > 0
    PRINT 'NO SE TOCA NADA: Alcobendas tiene ahora ' + CAST(@enPreparacion AS varchar(10)) + ' líneas en preparación; la cabecera abierta puede ser la suya.';
ELSE
BEGIN
    UPDATE dbo.ReposicionesTraspasos
    SET Omitida = 'Descartada el 02/12: la reposición especial de Faby se borró con OneShot_20261202_ReposicionFabyALC_Borrar.sql (se hará otro día)'
    WHERE Empresa = '1' AND Origen = 'ALC' AND Destino = 'ALG' AND NumTraspaso IS NULL AND FechaPreparada IS NULL AND Omitida IS NULL
      AND FechaCreacion >= '20261202' AND FechaCreacion < '20261203';
    PRINT 'Cabeceras cerradas: ' + CAST(@@ROWCOUNT AS varchar(10)) + '.';
END
GO
