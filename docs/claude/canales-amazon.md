# Canales externos: Amazon

Documentación de NestoAPI para Claude, por temas (el índice está en `CLAUDE.md`). Lo que NestoAPI hace con Amazon (envío propio y FBA)
que no es facturación (las facturas de Seller Central y la credencial de la SP-API están en sus clases, `Infraestructure/CanalesExternos/Amazon/`).
Lo nuevo de este tema se apunta aquí, en su sección o en una nueva; en `CLAUDE.md` solo se toca su línea del índice.

## Stock de Amazon al momento, corte 1: las reglas de la consulta de hoy (NestoAPI#917, 03/12/26)

**Dónde está la consulta.** NO está en ningún repositorio: es el fichero que Enrique lanza a mano cada día
(«ConsultasActualizacionTiempoEntregaDiferenteSiSoloEnReina (4).sql», que pegó Carlos el 02/12/26). Copia literal, solo para consulta, en
`Scripts/Legacy_ConsultaAmazonStock.sql`. Es la variante de Amazon de la exportación antigua de la tienda
(`Scripts/Legacy_ConsultaPrestashopConClasificacion.sql`, tabla temporal `##ProdPS`): la misma consulta con una columna más,
`TiempoEntrega`, y con el stock solo de Algete (la de la tienda suma ALG, REI y ALC desde el 17/11/23). En Nesto (VB/C#) no aparece.

**Qué se sube de ella.** La plantilla de Amazon («AmazonconReina-Nueva_Versión (15).xlsm», tipo `seller-price-quantity`, generada el 19/11/26)
solo lleva rellenas 4 columnas: SKU, canal (envío propio), cantidad y días de tramitación. Ni precio ni nada más. Tiene 37.022 filas, todas con
cantidad: 5.256 con cantidad > 0 y 31.766 a 0 (lo que no sale en la consulta va a 0, no se deja en blanco); 228 con 3 días y el resto con 1.
Todas las SKU son el número de producto (83 llevan guion o letras, pero son números de producto como `45-02` o `BOLSA`): **ningún SKU con
sufijo** (`/2`, `x9`, `FBA`).

**Las reglas que deciden la cantidad**, en el orden en que las aplica. «Recomendación» es la mía; la decisión es de Carlos, con el visto
bueno regla a regla de Enrique y Laura Villacieros (condición de la issue: el corte 1 no se cierra sin él).

1. **Qué productos entran: empresa 1, no ficticios y con estado ≥ 0.** Los nulos (estado negativo) nunca. Sin fecha (de siempre).
   Recomendación: **sigue**.
2. **Proveedor «de orden 1».** El producto solo entra si su proveedor tiene `Orden = 1` o no tiene proveedor. Si tiene proveedores y ninguno
   es de orden 1, no entra (Carlos lo vio el 08/03/19: «no entran por tener el campo orden mal»); si tuviera dos de orden 1 saldría dos veces.
   Es un efecto secundario de sacar la referencia del proveedor para la tienda, no una regla de stock. Recomendación: **sobra**.
3. **Fuera por grupo:** recambios de aparatología (grupo APA, subgrupo 010, 10/06/16) y el grupo MTP (07/06/21). Recomendación: **dudosa,
   decide Carlos** (si sigue, que sea una marca o una tabla, no una línea del SQL).
4. **Fuera por número de producto, escritos a fuego:** cortapuntas 36486; Starsoft 37150 a 37154; Química Alemana 32755 y 40789 (Laura,
   24/01/22); cartílago de tiburón 22072 y 24211 («Google no admite especies protegidas», una razón de Google Shopping, no de Amazon).
   Recomendación: **dudosa, deciden Laura y Enrique** uno a uno; los que sigan, a una lista mantenible (tabla), no al código.
5. **Fuera el material promocional (subgrupo 999) de Anubis, Paraíso, Faby y Lisap** (Carlos, 25/04/17). En la consulta de la tienda está
   comentado; en la de Amazon sigue activo. Recomendación: **dudosa, decide Carlos**: si la idea es «el material promocional no se vende»,
   que valga para todas las familias y por el subgrupo de muestras, no para cuatro marcas.
6. **Fuera los «Otros aparatos» de Maystar, Depil ok y Eva Visnú** (sin fecha; se hace después de calcular). Recomendación: **dudosa, deciden
   Laura y Enrique**.
7. **Estados admitidos.** Entran los estados 0, 1 y 4; el 7 solo de L'Oréal; cualquier estado ≥ 0 de las familias `Schwarzkop` y
   `Eurostill`; el 3 de Essie, Eurostil, Fama, Klimt, Lisap, Thuya, Sabrina, agv y anubis (01/03/17); 31 productos fijos «que entran tengamos
   stock o no» (24/02/16; con la regla 12 solo entran si tienen stock, así que en la práctica se saltan el filtro de estado); y los kits de
   estado 0 con sus componentes, sea cual sea su estado ≥ 0 (28/03/16). Ojo: «Eurostill» y «Eurostil» están escritas de dos formas, así que una
   de las dos no casa con nada. Recomendación: **dudosa, decide Carlos**: o se vende todo lo que tiene stock (lo más simple, y lo que
   hace la tienda desde #818) o una regla «estado vendible en Amazon» única y mantenible, sin familias ni números a fuego.
8. **Stock base: Algete, empresas 1 y 3** (todo `ExtractoProducto` de ALG). Sin fecha. Recomendación: **sigue**.
9. **Sin stock en Algete y con stock en las tiendas: el de las tiendas, con 3 días de tramitación.** Si la cantidad de Algete es
   exactamente 0 y REI + ALC suman más de 0, se pone ese stock y `TiempoEntrega = 3` (Carlos 23/06/23 con Reina; Laura 30/11/23 añadió
   Alcobendas). Tres detalles: solo si el stock FÍSICO de Algete es 0 (con 2 en Algete comprometidos en pedidos, Amazon se queda a 0
   aunque Reina tenga 4); el stock de las tiendas se suma sin filtrar empresa; y luego se le resta lo pendiente de todos los almacenes
   (regla 13). Recomendación: **sigue, cambiando el «si Algete es 0» por «si el disponible de Algete es 0»**.
10. **Kits: se suman los que se pueden montar** con el stock de Algete de sus componentes: el mínimo entre componentes de
    `stock / cantidad por kit` (división entera). Solo kits de estado 0; se quitan los componentes nulos. El stock de los componentes se suma
    sin filtrar empresa y sin restarles lo pendiente (28/03/16). Recomendación: **sigue**, con el cálculo que ya usa la tienda
    (`ProductoService.CalcularKitsMontables`, sobre el DISPONIBLE de los componentes).
11. **Componentes: se les suma lo que hay en kits ya montados** (stock del kit × cantidad por kit; si el componente está en varios kits, el
    mínimo, no la suma) (28/03/16). Es vender un componente desmontando un kit. Recomendación: **sobra** (cuenta dos veces la misma unidad si
    el kit también se vende, y el mínimo entre kits no tiene sentido).
12. **Lo que se queda sin cantidad (< 1) se borra**, salvo lo que está en «Ofertas» o en «Nueva Colección Essie» (24/07/15). Para Amazon da
    igual: lo que no sale en la consulta va a 0 en la plantilla. Recomendación: **sigue** (= cantidad 0).
13. **Se resta lo pendiente de servir:** líneas de producto (`TipoLinea = 1`) de las empresas 1 y 3 en estado −1 a 1, **de cualquier
    almacén**: lo pendiente de Reina resta del stock de Algete, y también del de las tiendas cuando sale por la regla 9. Recomendación:
    **sigue, afinada**: lo pendiente de cada almacén resta del stock de ese almacén, y el total de la empresa nunca se supera (el disponible
    de #818, `ProductoDTO.CalcularCantidadDisponibleTotal`).
14. **Nunca menos de 0.** Recomendación: **sigue**.
15. **Días de tramitación: 1 siempre, 3 cuando sale de las tiendas** (regla 9). Recomendación: **sigue**.
16. **Solo el SKU igual al número de producto.** Los duplicados (`/2`, `/3`), los packs (`x9`) y los de FBA no están en la plantilla, así que
    su cantidad no cambia nunca. Recomendación: **falta**: duplicados y packs se calculan (corte 2); los de FBA no se tocan nunca.

**Lo que hace la consulta y no llega a Amazon** (la plantilla solo lleva SKU, canal, cantidad y días): precios (PVP/0,7, Anubis ×1,55, los
de `PrestashopProductos`), descuentos y «rebajado», nombres con tamaño, descripciones, categorías (Ofertas, Outlet, Pack Regalo, Exclusivo
Profesional, Rebajas, Presents… con sus listas de números), metadatos, EAN (Essie, ceros), la clasificación de más vendidos. Nada de eso
toca la cantidad, salvo que estar en «Ofertas» libra de la regla 12 (sin efecto en Amazon). La línea «Weelko, DDUUEETT y Mirplay a 6 si
están a 0» está en la consulta de la tienda pero NO en la de Amazon.

**Lo que falta saber de Enrique** (antes de dar por bueno el corte 1): cuándo fue la última subida, si mira el informe de errores de cada
subida (7 de los 11 listados «con stock y cantidad 0» del 02/12 llevaban cantidad en la plantilla y Amazon seguía a 0), y si hay más
pasos a mano entre la consulta y la plantilla.

## Stock de Amazon al momento, corte 2: en sombra y de solo lectura (NestoAPI#917, 03/12/26)
Nada escribe en Amazon ni cambia ningún stock. Todo en `Infraestructure/CanalesExternos/Amazon/StockAmazon/`.
- **LA REGLA** (pura): `ReglaStockAmazon` (`ReglaStockAmazon.cs`). Por producto, sin repetir la fórmula de stock:
  disponible de Algete = `ProductoDTO.CalcularCantidadDisponibleTotal` sobre ALG (stock − pendiente de entregar, empresas 1 y 3, nunca < 0),
  sin pasar del disponible de la EMPRESA (la misma función sobre ALG + REI + ALC: el de #818, sin reposiciones), más los kits montables con lo
  disponible en Algete de sus componentes (`ProductoService.CalcularKitsMontables`, el de la tienda) → 1 día. Si eso es 0 y la empresa tiene
  disponible (está en las tiendas): ese, con 3 días (reglas 9, 13 y 15 del corte 1, afinadas). Estado < 0 o nulo, ficticio o inexistente: 0.
  Las reglas 2 a 7 (listas de estados, familias y números) y la 11 NO están: se esperan las decisiones del corte 1.
- **SKU** (`InterpreteSkuAmazon`): `producto` (base), `producto/N` (duplicado), `productoxN` (pack de N, también `productoxN/M`); «FBA» en el SKU
  o canal distinto de DEFAULT = FBA, no se toca (cantidad null); lo demás, `NoReconocido`. Packs: unidades entre N, hacia abajo. Los listados
  que venden lo mismo (mismo tamaño de pack) se reparten las unidades con `IEstrategiaDuplicadosAmazon`: por defecto **`DuplicadosRepartidos`**
  (a partes iguales y el resto desde el base; la suma nunca pasa de lo que hay: la prudente); la alternativa, `DuplicadosCompartidos` (todos la
  cantidad entera). DECISIÓN ABIERTA de Carlos.
- **Lo que hay en Amazon**: informe `GET_MERCHANT_LISTINGS_ALL_DATA` de Amazon.es por la SP-API de informes (`AmazonInformesGateway`, solo
  lectura; columnas por nombre en `ParserListadosAmazon`). `LectorListadosAmazonSpApi` reutiliza el último terminado de menos de 20 horas; si no
  hay (o se pide refrescar), pide uno y espera hasta 10 minutos. El token del vendedor y la descarga de documentos son el núcleo común
  `ClienteSpApiVendedor` (sacado de `AmazonFeedsGateway`, #366, que ahora lo usa; los documentos se leen con su juego de caracteres, Cp1252 o UTF-8).
- **Lo de Nesto** (`LectorDatosStockAmazonSql`, NOLOCK, tandas de 500): fichas (estado, ficticio), componentes de los kits y el stock por el lector
  de la pestaña «Kit» (`LectorDisponiblesProductosSql`, empresas 1 y 3, ALG/REI/ALC).
- **La comparación** (`ComparadorStockAmazon`, pura): solo envío propio; un motivo por SKU, en este orden: `SkuNoReconocido`, `ProductoNoExiste`
  (solo si Amazon tiene cantidad), `SufijoSinActualizar` (duplicado o pack que no cuadra), `ACeroConStock`, `MasEnAmazonQueEnAlmacen`,
  `MenosEnAmazonQueEnAlmacen`. Resumen: listados, envío propio, FBA, coinciden, diferencias, con 3 días y por motivo.
- **Endpoint**: `GET api/CanalesExternos/Amazon/Stock/Sombra?motivo=&sku=&desde=0&limite=200&recalcular=false` (`StockAmazonSombraController`,
  `[Authorize]`; cliente de la tienda 403; motivo que no existe 400; apagado 503; límite máximo 2.000; `sku` busca en el SKU o el producto). Sin
  `recalcular` devuelve la última pasada en memoria (`CacheStockAmazonSombra`, 12 horas, una pasada a la vez); con él, recalcula con el informe
  reciente.
- **Job** `amazon-stock-sombra` (`StockAmazonSombraJobsService`, todos los días a las 6:40 de Madrid, sin reintentos): informe nuevo, pasada y el
  resumen a ELMAH con «[Stock Amazon en sombra] (informativo)» y las 25 primeras diferencias; si falla, a ELMAH con la misma etiqueta.
- **Interruptor**: ParametrosUsuario empresa 1 «(defecto)» `CanalesExternos.Amazon.StockSombra`: sin fila, encendido (es solo lectura); «0»,
  ni job ni endpoint (`InterruptorStockAmazonSombra`, `InterruptorCacheado` de 5 minutos).
- Sin tabla ni script: la pasada vive en memoria y su resumen en ELMAH. Si hace falta el histórico de diferencias por día (para la lista diaria
  a Enrique y Laura), será una tabla con su script.
- **Pendiente** para dar el corte 2 por cerrado: comparar también con lo que sube la plantilla (hoy no está en ningún sitio que lea la API), y
  que la lista diaria les llegue a Enrique y a Laura (hoy solo ELMAH y el endpoint).
- **Decisiones abiertas** (Carlos): duplicados repartidos o compartidos; si los packs comparten las unidades con el base (hoy sí: un pack de 9 y
  el base pueden vender la misma unidad, como dice la issue); qué reglas de productos (2 a 7) siguen; la 11 (vender componentes de kits montados).
