/*
  OneShot 30/12/2026 - Producto 38139 (M ARGI-MASK WHITE): cuadrar las ubicaciones de Algete con su stock.  SIN LANZAR (sa).

  Qué pasó (invariante «stock-alg-descuadrado-con-ubicaciones»: stock 6, ubicaciones 7):
    - 28/12 12:56  Al recibir la reposición 81961 en ALC se leyó una unidad que no iba en ella (era de la 82003). El ajuste
                   automático bajó 1 de ALG (ExtractoProducto 4739049) pero NO quitó nada de Ubicaciones: el producto está en dos
                   huecos (001-002-010 y 006-003-001), ninguno era el de la reposición, y no se elige uno a ciegas
                   (DiferenciasReposiciones.Id 174, AjusteMensaje «No se han encontrado en ningún hueco de ALG 1 ud.»).
    - 28/12 14:37  Al resolverla como «error al recibir» se devolvió el stock a ALG (+1, 4739434) y, además, se metió 1 unidad en
                   Ubicaciones (fila 325456201), que se sumó a la fila libre 325407001 del hueco 006-003-001 (pasó de 1 a 2).
                   Esa unidad nunca se había quitado de los huecos: sobra.
  El código ya no lo hace (la entrada por diferencia de reposición solo mete en Ubicaciones lo que falta para llegar al stock).

  Qué hace: deja en 1 la fila libre 325407001 (hueco 006-003-001). Solo si sigue como se vio el 30/12 (2 unidades, libre) y si
  con ello el producto cuadra. Si Almacén lo ha contado o movido entretanto, no toca nada y lo dice.
*/
SET NOCOUNT ON;
SET XACT_ABORT ON;

DECLARE @Producto char(15) = '38139', @Fila int = 325407001;
DECLARE @Stock int, @Ubicado int;

SELECT @Stock = ISNULL(SUM(Cantidad), 0) FROM dbo.ExtractoProducto
WHERE Empresa IN ('1', '3') AND [Número] = @Producto AND [Almacén] = 'ALG';
SELECT @Ubicado = ISNULL(SUM(Cantidad), 0) FROM dbo.Ubicaciones
WHERE Empresa IN ('1', '3') AND [Número] = @Producto AND [Almacén] = 'ALG' AND Estado >= 0;

PRINT 'Antes: stock de ALG ' + CAST(@Stock AS varchar(12)) + ', en ubicaciones ' + CAST(@Ubicado AS varchar(12));

IF @Ubicado - @Stock <> 1
BEGIN
    PRINT 'El descuadre ya no es de 1 unidad de más en ubicaciones: no se toca nada. Revíselo.';
    RETURN;
END

BEGIN TRANSACTION;

UPDATE dbo.Ubicaciones SET Cantidad = 1
WHERE [NºOrden] = @Fila AND [Número] = @Producto AND [Almacén] = 'ALG' AND Estado = 0 AND Cantidad = 2
  AND PedidoVta IS NULL AND [NºOrdenRepo] IS NULL;

IF @@ROWCOUNT <> 1
BEGIN
    ROLLBACK TRANSACTION;
    PRINT 'La fila 325407001 ya no tiene 2 unidades libres: no se toca nada. Cuente el producto en sus huecos con Ariadna.';
    RETURN;
END

SELECT @Ubicado = ISNULL(SUM(Cantidad), 0) FROM dbo.Ubicaciones
WHERE Empresa IN ('1', '3') AND [Número] = @Producto AND [Almacén] = 'ALG' AND Estado >= 0;

IF @Ubicado <> @Stock
BEGIN
    ROLLBACK TRANSACTION;
    PRINT 'Tras el cambio no cuadraría (ubicaciones ' + CAST(@Ubicado AS varchar(12)) + '): deshecho.';
    RETURN;
END

COMMIT TRANSACTION;
PRINT 'Hecho: stock de ALG ' + CAST(@Stock AS varchar(12)) + ', en ubicaciones ' + CAST(@Ubicado AS varchar(12)) + '.';
