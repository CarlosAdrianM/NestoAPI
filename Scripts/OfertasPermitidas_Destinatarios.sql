/*
    Ofertas para profesionales (Carlos 16/12/26): «Para quién» de una oferta N+M, separado de «En la web».

    Columna nueva OfertasPermitidas.Destinatarios (tinyint NULL):
        NULL = sin elegir: la oferta vale para todos, EXACTAMENTE como hoy (todas las ofertas actuales se quedan así hasta que Manuel
               las revise; nada cambia el día de lanzar esto)
        1    = solo profesionales: no vale en un pedido de público final (cliente 10458 o ficha en estado 8); se pide autorización
        2    = profesionales y público
    OfertasPermitidas.Audiencia (NestoAPI#877) se queda como lo que viaja a la web y es SIEMPRE 0 (no va a la web) o igual a
    Destinatarios. Una denegación no tiene «Para quién» (vale para todos). Lo deciden Compras y Dirección desde la pantalla de Ofertas
    (api/OfertasPermitidasProducto y api/OfertasPermitidasFamilia: campos Destinatarios y EnLaWeb).

    Lanzar como sa en la BD de Nesto (NestoConnection). Idempotente: se puede lanzar dos veces.
    - Necesita Scripts/Issue877_OfertasPermitidas_Audiencia.sql lanzado antes (la columna Audiencia). Si no está, se para sin tocar nada.
    - La columna va en su propio lote y con EXEC (un lote se compila entero antes de ejecutarse); lo demás, en lotes posteriores.
    - Restricciones CHECK solo si no existen (marca: su nombre).
    - Sin GRANT: la API ya escribe en OfertasPermitidas (INSERT/UPDATE/DELETE de la pantalla de Ofertas y los UPDATE de Audiencia y
      AcumulaPrecioEspecial); una columna nueva no es un verbo nuevo.

    ORDEN DE LOS PASOS (no puede romper la API publicada antes, ni la de después):
    - Se puede lanzar ANTES o DESPUÉS de publicar la API nueva.
      · Con la API anterior publicada: no conoce Destinatarios; sus INSERT dejan NULL y sus UPDATE solo tocan Audiencia. La restricción
        de coherencia de este script es la TOLERANTE (sección 4): Audiencia 0, o Destinatarios NULL, o iguales. Así la API anterior puede
        seguir poniendo una audiencia 1/2 a una oferta sin «Para quién» (la API nueva la lee como «Para quién» = audiencia, y la sección 3
        lo rellena si se vuelve a lanzar). Lo que NUNCA puede quedar es una audiencia que contradiga al «Para quién».
      · Con la API nueva publicada y sin este script: funciona como hoy; el «Para quién» se deduce de la audiencia y no se escribe.
    - La restricción ESTRICTA (Audiencia 0 o igual a Destinatarios, sin el hueco de NULL) solo cuando la API nueva esté publicada y no
      se vaya a volver a la anterior: sección 6, comentada.

    Tras lanzarlo, la API lo ve en el siguiente reciclado del app pool (la comprobación de columnas se recuerda por proceso; si se lanza
    con la API arrancada, la siguiente llamada lo ve porque solo se recuerda el «sí»). La marca «solo profesionales» se relee cada 5 min.
*/

SET NOCOUNT ON;
GO

-- 0. Requisito: la columna Audiencia (NestoAPI#877). Sin ella, no se ejecuta nada más.
IF COL_LENGTH('dbo.OfertasPermitidas', 'Audiencia') IS NULL
BEGIN
    RAISERROR('Falta lanzar antes Scripts/Issue877_OfertasPermitidas_Audiencia.sql (columna OfertasPermitidas.Audiencia). No se ha tocado nada.', 16, 1);
    SET NOEXEC ON;
END
GO

-- 1. La columna (NULL = sin elegir = como hoy)
IF COL_LENGTH('dbo.OfertasPermitidas', 'Destinatarios') IS NULL
    EXEC(N'ALTER TABLE dbo.OfertasPermitidas ADD Destinatarios tinyint NULL;');
GO

-- 2. Solo NULL, 1 o 2
IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_OfertasPermitidas_Destinatarios'
               AND parent_object_id = OBJECT_ID('dbo.OfertasPermitidas'))
    EXEC(N'ALTER TABLE dbo.OfertasPermitidas WITH CHECK ADD CONSTRAINT CK_OfertasPermitidas_Destinatarios
        CHECK (Destinatarios IS NULL OR Destinatarios IN (1, 2));');
GO

-- 3. Ensayo y relleno: las que ya están en la web (Audiencia 1/2) sin «Para quién» toman el de la web (1/2 implica el «Para quién»).
--    Hoy no debería haber ninguna. Las denegaciones no (una denegación no tiene «Para quién»).
EXEC(N'SELECT COUNT(*) AS SeRellenan FROM dbo.OfertasPermitidas WHERE Audiencia > 0 AND Destinatarios IS NULL AND Denegar = 0;');
EXEC(N'UPDATE dbo.OfertasPermitidas SET Destinatarios = Audiencia WHERE Audiencia > 0 AND Destinatarios IS NULL AND Denegar = 0;');
GO

-- 4. Coherencia TOLERANTE con la web: la audiencia es 0 o igual al «Para quién» (o la API anterior aún no lo ha escrito: NULL).
IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_OfertasPermitidas_DestinatariosAudiencia'
               AND parent_object_id = OBJECT_ID('dbo.OfertasPermitidas'))
    EXEC(N'ALTER TABLE dbo.OfertasPermitidas WITH CHECK ADD CONSTRAINT CK_OfertasPermitidas_DestinatariosAudiencia
        CHECK (Audiencia = 0 OR Destinatarios IS NULL OR Audiencia = Destinatarios);');
GO

-- 5. Comprobación: la columna, sus dos restricciones y cómo quedan las ofertas generales
SELECT c.name AS Columna, t.name AS Tipo, c.is_nullable AS AdmiteNulos,
       (SELECT COUNT(*) FROM sys.check_constraints WHERE parent_object_id = OBJECT_ID('dbo.OfertasPermitidas')
            AND name IN ('CK_OfertasPermitidas_Destinatarios', 'CK_OfertasPermitidas_DestinatariosAudiencia')) AS RestriccionesCheck
FROM sys.columns c JOIN sys.types t ON t.user_type_id = c.user_type_id
WHERE c.object_id = OBJECT_ID('dbo.OfertasPermitidas') AND c.name = 'Destinatarios';

EXEC(N'SELECT Destinatarios, Audiencia, Denegar, COUNT(*) AS Ofertas FROM dbo.OfertasPermitidas WHERE Cliente IS NULL
       GROUP BY Destinatarios, Audiencia, Denegar ORDER BY Destinatarios, Audiencia, Denegar;');
GO

SET NOEXEC OFF;
GO

/*
    6. (OPCIONAL, solo con la API nueva publicada y sin vuelta atrás) Coherencia ESTRICTA: sin el hueco de NULL para la API anterior.
       Antes, la sección 3 otra vez por si la API anterior puso alguna audiencia entre medias:

        UPDATE dbo.OfertasPermitidas SET Destinatarios = Audiencia WHERE Audiencia > 0 AND Destinatarios IS NULL AND Denegar = 0;
        ALTER TABLE dbo.OfertasPermitidas DROP CONSTRAINT CK_OfertasPermitidas_DestinatariosAudiencia;
        ALTER TABLE dbo.OfertasPermitidas WITH CHECK ADD CONSTRAINT CK_OfertasPermitidas_DestinatariosAudiencia
            CHECK (Audiencia = 0 OR Audiencia = Destinatarios);

       Si falla por una denegación con audiencia (la API no lo permite desde #877), quitarle la audiencia antes:
        UPDATE dbo.OfertasPermitidas SET Audiencia = 0 WHERE Denegar = 1 AND Audiencia > 0;
*/
