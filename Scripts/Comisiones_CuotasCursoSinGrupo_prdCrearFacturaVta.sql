/*
    Comisiones (Carlos 14/12/26): las cuotas de curso (cuenta 70500001) metidas SIN grupo no entran en ninguna comisión.
    La vista vstLinPedidoVtaComisiones une con GruposProducto (INNER JOIN): una línea sin grupo no existe para las comisiones.
    El arreglo del 10/04/26 en prdCrearFacturaVta pone la familia «Cursos» solo si la línea YA trae el grupo CUR; la que viene
    sin grupo se quedaba fuera (p. ej. CV, 14/05/26, «2ª CUOTA ELECTROESTÉTICA», 210 € de IM; antes, 12 líneas más de dic-25 a mar-26).

    Desde este script, al facturar: línea de cuenta contable (TipoLinea 2) de la 70500001, sin grupo y de un vendedor que no
    sea «NV» → grupo CUR y familia Cursos, como las demás cuotas. Las de vendedor NV (cursos subvencionados, unos 122.000 € al
    año) NO se tocan: no comisionan y cambiarían los informes de ventas por grupo.

    Solo hacia delante: no corrige nada de lo ya facturado (decisión de Carlos).

    Lanzar como sa en la BD NV. Se puede lanzar más de una vez. Si el procedimiento no tiene el bloque esperado, no cambia nada
    y lo dice.
*/
USE NV;
GO
SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
GO
DECLARE @def nvarchar(max) = OBJECT_DEFINITION(OBJECT_ID('dbo.prdCrearFacturaVta'));
DECLARE @cab nvarchar(200) = N'CREATE   PROCEDURE [dbo].[prdCrearFacturaVta]';
DECLARE @ancla nvarchar(200) = N'-- Carlos 10/04/26: ponemos la familia donde falte';
DECLARE @nueva nvarchar(2000) = @ancla + NCHAR(13) + NCHAR(10) +
N'-- Comisiones-CuotasCursoSinGrupo (Carlos 14/12/26): la cuota de curso que llega sin grupo, con vendedor, pasa a CUR / Cursos para que comisione.
update l set grupo=''CUR'', familia=''Cursos'' from linpedidovta l where l.empresa=@empresa and l.número=@pedido and l.TipoLinea=2 and l.Producto=''70500001'' and (l.grupo is null or ltrim(rtrim(l.grupo))='''') and exists (select 1 from VendedorLinPedidoVta v where v.Id = l.[Nº Orden] and ltrim(rtrim(v.Vendedor)) <> ''NV'')';
IF @def IS NULL
    RAISERROR('No existe dbo.prdCrearFacturaVta o no se puede leer su definición. No se ha cambiado nada.', 16, 1);
ELSE IF CHARINDEX(N'Comisiones-CuotasCursoSinGrupo', @def) > 0
    PRINT 'dbo.prdCrearFacturaVta: ya estaba aplicado (Comisiones-CuotasCursoSinGrupo). No se toca.';
ELSE IF CHARINDEX(@cab, @def) = 0 OR (LEN(@def) - LEN(REPLACE(@def, @ancla, N''))) / LEN(@ancla) <> 1
    RAISERROR('dbo.prdCrearFacturaVta no tiene la cabecera o el bloque del 10/04/26 esperados. No se ha cambiado nada: avise.', 16, 1);
ELSE
BEGIN
    SET @def = STUFF(@def, CHARINDEX(@cab, @def), LEN(@cab), REPLACE(@cab, N'CREATE', N'ALTER'));
    SET @def = REPLACE(@def, @ancla, @nueva);
    EXEC sys.sp_executesql @def;
    PRINT 'dbo.prdCrearFacturaVta: aplicado (Comisiones-CuotasCursoSinGrupo).';
END
GO
SELECT OBJECT_NAME(object_id) AS Procedimiento, LEN(definition) AS Largo, uses_ansi_nulls, uses_quoted_identifier,
       CASE WHEN definition LIKE N'%Comisiones-CuotasCursoSinGrupo%' THEN 'aplicado' ELSE 'SIN APLICAR' END AS Estado
FROM sys.sql_modules WHERE object_id = OBJECT_ID('dbo.prdCrearFacturaVta');
GO
