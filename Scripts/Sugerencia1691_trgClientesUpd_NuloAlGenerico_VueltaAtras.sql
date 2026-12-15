/*
    VUELTA ATRÁS de Sugerencia1691_trgClientesUpd_NuloAlGenerico.sql (15/12/26): deja la condición del UPDATE del vendedor NV de
    dbo.trgClientesUpd como estaba (solo «where i.estado=2») y quita el UPDATE de las filas de peluquería. Lo demás del disparador no se toca.
    Los contactos (y sus filas de peluquería) que ya se pasaron a NV no vuelven a su vendedor (para eso, el bloque de deshacer de
    Sugerencia1691_Clientes_NulosAlGenerico_Limpieza.sql, que solo cubre los de la limpieza).

    Como sa en NV. Se puede lanzar entero y repetir: si no está aplicado, lo dice y no hace nada.
*/
USE NV;
GO
SET NOCOUNT ON;
SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
GO

DECLARE @def nvarchar(max) = (SELECT definition FROM sys.sql_modules WHERE object_id = OBJECT_ID('dbo.trgClientesUpd'));
DECLARE @nl nchar(2) = NCHAR(13) + NCHAR(10);
-- Exactamente el mismo texto que pone el script de ida
DECLARE @viejo nvarchar(100) = N'where i.estado=2';
DECLARE @nuevo nvarchar(4000) = N'where i.estado=2' + @nl
    + N'			-- Sugerencia 1691 (15/12/26): también al PASAR a nulo (-1); comparado con deleted porque update(estado) salta aunque no cambie.' + @nl
    + N'			or (i.estado=-1 and isnull(c.vendedor, '''') <> ''NV'' and exists (select 1 from deleted as d where d.empresa=i.empresa and d.[nº cliente]=i.[nº cliente] and d.contacto=i.contacto and isnull(d.estado, 0) <> -1))' + @nl
    + N'			-- Sugerencia 1691: y sus filas de vendedor por grupo de producto (peluquería), solo el vendedor; dispara trgVendedoresClienteGrupoProducto (un correo por sentencia).' + @nl
    + N'			update v set Vendedor = ''NV'' from VendedoresClienteGrupoProducto as v inner join inserted as i on v.Empresa = i.empresa and v.Cliente = i.[nº cliente] and v.Contacto = i.contacto inner join deleted as d on d.empresa = i.empresa and d.[nº cliente] = i.[nº cliente] and d.contacto = i.contacto where i.estado = -1 and isnull(d.estado, 0) <> -1 and v.Vendedor <> ''NV''';

IF @def IS NULL
BEGIN
    RAISERROR(N'No encuentro el disparador dbo.trgClientesUpd. No se ha cambiado nada.', 16, 1);
    RETURN;
END

DECLARE @vecesNuevo int = (LEN(@def) - LEN(REPLACE(@def, @nuevo, N''))) / LEN(@nuevo);
IF @vecesNuevo = 0 AND CHARINDEX(N'Sugerencia 1691', @def) = 0
BEGIN
    PRINT N'No estaba aplicado: el disparador no tiene el cambio de la sugerencia 1691. No se cambia nada.';
    RETURN;
END
IF @vecesNuevo <> 1
BEGIN
    RAISERROR(N'El disparador tiene «Sugerencia 1691» pero no con el texto esperado (lo han tocado a mano). No se ha cambiado nada: mírelo antes.', 16, 1);
    RETURN;
END

DECLARE @cabecera int = PATINDEX(N'%CREATE TRIGGER%', @def);
IF @cabecera = 0
BEGIN
    RAISERROR(N'No encuentro «CREATE TRIGGER» en el texto del disparador. No se ha cambiado nada.', 16, 1);
    RETURN;
END

SET @def = REPLACE(@def, @nuevo, @viejo);
SET @def = STUFF(@def, @cabecera, LEN(N'CREATE TRIGGER'), N'ALTER TRIGGER');

EXEC sys.sp_executesql @def;
PRINT N'trgClientesUpd como antes: solo el estado 2 pasa a NV.';
GO

-- Comprobación: tiene que salir 0.
SELECT (LEN(definition) - LEN(REPLACE(definition, N'Sugerencia 1691', N''))) / LEN(N'Sugerencia 1691') AS VecesCambiado
FROM sys.sql_modules WHERE object_id = OBJECT_ID('dbo.trgClientesUpd');
GO
