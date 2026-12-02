/*
    02/12/26 (Carlos, lead 42197): el disparador trgClientesUpd manda el correo «Cambio de Vendedor» también cuando la ficha la
    da de alta la importación de leads de Meta (Usuario de la ficha = «LeadsMeta»): «S/V → MRM». Ese correo no aporta nada: el
    vendedor ya recibe el aviso del lead por la campana.

    Arreglo: no se manda el correo si TODAS las filas del cambio tienen Usuario = «LeadsMeta». Si después una persona cambia el
    vendedor de esa ficha, el Usuario de la ficha pasa a ser el suyo y el correo sale como siempre. Solo se toca la condición que
    envía el correo; el log de modificaciones y todo lo demás del disparador quedan igual (se reescribe su propio texto con ese
    único cambio).

    Como sa en NV. Se puede lanzar entero y repetir: si ya está aplicado, lo dice y no hace nada.
*/
USE NV;
GO
SET NOCOUNT ON;
SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
GO

DECLARE @def nvarchar(max) = (SELECT definition FROM sys.sql_modules WHERE object_id = OBJECT_ID('dbo.trgClientesUpd'));
DECLARE @viejo nvarchar(400) = N'if @destinatarios is not null and rtrim(@destinatarios) <> '''' begin';
DECLARE @nuevo nvarchar(400) = N'if @destinatarios is not null and rtrim(@destinatarios) <> '''' and exists (select 1 from inserted where rtrim(isnull(Usuario, '''')) <> ''LeadsMeta'') begin';

IF @def IS NULL
BEGIN
    RAISERROR(N'No encuentro el disparador dbo.trgClientesUpd. No se ha cambiado nada.', 16, 1);
    RETURN;
END

DECLARE @vecesNuevo int = (LEN(@def) - LEN(REPLACE(@def, @nuevo, N''))) / LEN(@nuevo);
DECLARE @vecesViejo int = (LEN(@def) - LEN(REPLACE(@def, @viejo, N''))) / LEN(@viejo);

IF @vecesNuevo = 1 AND @vecesViejo = 0
BEGIN
    PRINT N'Ya estaba aplicado: el disparador ya no manda el correo de los leads de Meta. No se cambia nada.';
    RETURN;
END
IF @vecesViejo <> 1 OR @vecesNuevo <> 0
BEGIN
    RAISERROR(N'El disparador no está como se esperaba (la condición del correo debería salir 1 vez; sale %d, y %d ya cambiadas). No se ha cambiado nada.', 16, 1, @vecesViejo, @vecesNuevo);
    RETURN;
END

DECLARE @cabecera int = PATINDEX(N'%CREATE TRIGGER%', @def);
IF @cabecera = 0
BEGIN
    RAISERROR(N'No encuentro «CREATE TRIGGER» en el texto del disparador. No se ha cambiado nada.', 16, 1);
    RETURN;
END

SET @def = REPLACE(@def, @viejo, @nuevo);
SET @def = STUFF(@def, @cabecera, LEN(N'CREATE TRIGGER'), N'ALTER TRIGGER');

EXEC sys.sp_executesql @def;
PRINT N'trgClientesUpd cambiado: ya no manda el correo «Cambio de Vendedor» cuando la ficha es de LeadsMeta.';
GO

-- Comprobación: tiene que salir 1.
SELECT (LEN(definition) - LEN(REPLACE(definition, N'<> ''LeadsMeta'') begin', N''))) / LEN(N'<> ''LeadsMeta'') begin') AS VecesCambiado
FROM sys.sql_modules WHERE object_id = OBJECT_ID('dbo.trgClientesUpd');
GO
