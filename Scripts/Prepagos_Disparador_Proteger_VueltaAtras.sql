/*
    Medida 3 de los prepagos (Carlos, Dirección, 01/12/26): VUELTA ATRÁS del disparador opcional trgPrepagosProteger
    (Scripts/Prepagos_Disparador_Proteger.sql). Lo quita y todo vuelve a como antes (la columna Origen se queda: la API la sigue usando
    para rechazar los cambios por su lado).

    Para quitarlo solo un momento (un script de sa), mejor deshabilitarlo y volver a habilitarlo:
        DISABLE TRIGGER dbo.trgPrepagosProteger ON dbo.Prepagos;
        ENABLE  TRIGGER dbo.trgPrepagosProteger ON dbo.Prepagos;

    Lanzar como sa en NV. Idempotente.
*/
SET NOCOUNT ON;
USE NV;
GO
IF OBJECT_ID(N'dbo.trgPrepagosProteger', N'TR') IS NOT NULL
BEGIN
    DROP TRIGGER dbo.trgPrepagosProteger;
    PRINT 'Prepagos: quitado trgPrepagosProteger.';
END
ELSE
    PRINT 'Prepagos: trgPrepagosProteger no existía.';
GO
