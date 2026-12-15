/*
    Sugerencia 1691 de Manuel (Carlos 15/12/26): los contactos que se ANULAN (Estado = -1) se quedan a nombre de su vendedor en vez de
    pasar al genérico «NV». La API ya lo hace (ReglaVendedorContactoAnulado), pero la mayoría de las anulaciones se hacen aún desde
    Nesto viejo, que escribe directo en la tabla: lo tiene que hacer el disparador.

    Qué cambia: en dbo.trgClientesUpd, dentro de «if update(estado)», la ÚNICA condición del UPDATE que ya pone el vendedor NV a los
    que pasan a estado 2 (David Sánchez 26/06/06):
        where i.estado=2
    pasa a
        where i.estado=2
            or (i.estado=-1 and isnull(c.vendedor, '') <> 'NV'
                and exists (select 1 from deleted as d where <misma ficha> and isnull(d.estado, 0) <> -1))
    - El estado 2 sigue EXACTAMENTE igual (también cuando el estado va en el SET sin cambiar, como hasta ahora).
    - Para el -1 se compara con deleted: update(estado) salta también cuando la columna va en el SET con el mismo valor (Nesto viejo y
      la API antigua guardan la fila entera). Un contacto que YA era nulo y se guarda no cambia de vendedor; uno que se recupera
      (de -1 a otro estado) tampoco: manda lo que elija el usuario. Las altas directamente en -1 (sin deleted) no se tocan.
    - Anular con saldo: más arriba el disparador hace ROLLBACK («No puede anular un cliente con saldo») y sigue ejecutando lo que viene
      detrás, ya fuera de la transacción; pero tras ese ROLLBACK inserted y deleted quedan VACÍAS, así que este UPDATE no toca nada y el
      contacto conserva su vendedor (comprobado en LocalDB el 15/12/26).
    - Un vendedor vacío (NULL) también pasa a NV, igual que en la API.
    - Justo detrás, un UPDATE NUEVO (decidido el 15/12/26, Manuel: «sí, todos a NV»): las filas de VendedoresClienteGrupoProducto
      (peluquería) de los contactos que PASAN a -1 (misma comparación con deleted) y no estén ya en NV pasan a NV. Solo el vendedor:
      ni el estado de la fila ni el usuario; no se crea ninguna fila. Igual que la API.
      Ese UPDATE es de OTRA tabla, así que SÍ dispara trgVendedoresClienteGrupoProducto (el único de esa tabla, volcado el 15/12/26):
      apunta el vendedor anterior en logmodificaciones y manda UN correo «Cambio de Vendedor por Grupo de Producto» por sentencia a
      los vendedores afectados con correo y de alta (el anterior y NV, si lo tiene; su «más de 10 minutos» compara la [Fecha Modificación]
      de la ficha del VENDEDOR, no la de la fila: la tabla de grupos no tiene esa columna y el nombre se resuelve contra Vendedores, así
      que en la práctica es siempre), con copia a Carlos y a Manuel. O sea: CADA anulación desde
      Nesto viejo de un contacto con vendedor de peluquería distinto de NV manda ese correo (las de la API también: lo dispara el
      UPDATE de EF o este, uno de los dos, nunca dos). Si sp_send_dbmail fallara al encolar, la anulación fallaría con él, como ya
      pasa hoy con cualquier cambio de vendedor de peluquería (no añade un riesgo de otro tipo). Su bloque de «estado» no actúa (el
      UPDATE solo lleva Vendedor). Comprobado en LocalDB con varias filas y dentro del disparador.

    Qué NO pasa al cambiar el vendedor de la FICHA así (igual que con el estado 2 desde 2006):
    - El UPDATE de dentro no vuelve a disparar trgClientesUpd (RECURSIVE_TRIGGERS está en OFF): no hay correo «Cambio de Vendedor» ni
      fila de «Vendedor» en logmodificaciones. El cambio de estado sí queda (SeguimientoCambiosEstadoCliente y logmodificaciones) y el
      bloque de sincronización de este mismo disparador ya apunta la ficha en Nesto_sync por el cambio de estado (Odoo lee la ficha
      con el NV ya puesto).
    - trgClientesNestoViejoVendedor (NestoAPI#590) SÍ se dispara con ese UPDATE de dentro (es otro disparador), pero sale en su tercera
      línea: IF TRIGGER_NESTLEVEL() > 1 RETURN (está a nivel 2: lo lanza trgClientesUpd, no el usuario). Para el UPDATE de Nesto viejo
      (nivel 1), su inserted/deleted son los de esa sentencia, donde el vendedor no cambia: @cambios queda vacío y sale sin bloquear.
      O sea: anular desde Nesto viejo no da «Esto ya solo se puede hacer desde Nesto» aunque el bloqueo del vendedor esté encendido.
    - trgClientesNestoViejoDirecciones sale porque el UPDATE de dentro no lleva columnas de dirección.

    Se reescribe el propio texto del disparador con esos dos cambios en el mismo sitio (patrón de OneShot_20261202_trgClientesUpd_SinCorreoLeadsMeta.sql).
    Como sa en NV. Se puede lanzar entero y repetir: si ya está aplicado, lo dice y no hace nada. Vuelta atrás:
    Sugerencia1691_trgClientesUpd_NuloAlGenerico_VueltaAtras.sql.

    Orden: este primero y después, si se quiere, Sugerencia1691_Clientes_NulosAlGenerico_Limpieza.sql (da igual el orden: son
    independientes; la limpieza arregla los que ya están mal y este evita los nuevos).
*/
USE NV;
GO
SET NOCOUNT ON;
SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
GO

DECLARE @def nvarchar(max) = (SELECT definition FROM sys.sql_modules WHERE object_id = OBJECT_ID('dbo.trgClientesUpd'));
DECLARE @nl nchar(2) = NCHAR(13) + NCHAR(10);
DECLARE @marca nvarchar(100) = N'Sugerencia 1691';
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

DECLARE @vecesMarca int = (LEN(@def) - LEN(REPLACE(@def, @marca, N''))) / LEN(@marca);
DECLARE @vecesViejo int = (LEN(@def) - LEN(REPLACE(@def, @viejo, N''))) / LEN(@viejo);

IF @vecesMarca > 0
BEGIN
    PRINT N'Ya estaba aplicado: el disparador ya pasa a NV los contactos que se anulan. No se cambia nada.';
    RETURN;
END
-- La condición del estado 2 tiene que estar UNA vez, y la definición tiene que ser la de hoy (la del correo sin los leads de Meta,
-- OneShot_20261202): si alguien ha cambiado el disparador después, mejor pararse y mirarlo.
IF @vecesViejo <> 1
BEGIN
    RAISERROR(N'El disparador no está como se esperaba («where i.estado=2» debería salir 1 vez y sale %d). No se ha cambiado nada.', 16, 1, @vecesViejo);
    RETURN;
END
IF CHARINDEX(N'<> ''LeadsMeta'') begin', @def) = 0
   OR CHARINDEX(N'update clientes set vendedor=''NV'' FROM inserted as i inner join clientes as c', @def) = 0
BEGIN
    RAISERROR(N'La definición de trgClientesUpd no es la esperada (la del 02/12/26, con el correo sin los leads de Meta y el UPDATE de NV con alias c). No se ha cambiado nada.', 16, 1);
    RETURN;
END
IF (SELECT is_recursive_triggers_on FROM sys.databases WHERE name = DB_NAME()) = 1
BEGIN
    RAISERROR(N'RECURSIVE_TRIGGERS está encendido en esta base de datos: el UPDATE de dentro volvería a disparar trgClientesUpd. No se ha cambiado nada; avise a Carlos.', 16, 1);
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
PRINT N'trgClientesUpd cambiado: los contactos que pasan a nulo (-1) se quedan en el vendedor NV.';
GO

-- Comprobación: tiene que salir 2 (los dos comentarios del cambio).
SELECT (LEN(definition) - LEN(REPLACE(definition, N'Sugerencia 1691', N''))) / LEN(N'Sugerencia 1691') AS VecesCambiado
FROM sys.sql_modules WHERE object_id = OBJECT_ID('dbo.trgClientesUpd');
GO
