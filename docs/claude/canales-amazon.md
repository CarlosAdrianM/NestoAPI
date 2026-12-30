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
  Las reglas 2 a 7 (listas de estados, familias y números) NO están (Enrique 03/12/26: no hacen falta en Amazon, ver abajo). La 11, desde el
  29/12/26 (última sección), y los lotes «A+B» también.
- **SKU** (`InterpreteSkuAmazon`): `producto` (base), `producto/N` (duplicado), `productoxN` (pack de N, también `productoxN/M`); «FBA» en el SKU
  o canal distinto de DEFAULT = FBA, no se toca (cantidad null); lo demás, `NoReconocido`. Packs: unidades entre N, hacia abajo. Duplicados:
  cada listado la cantidad entera (`DuplicadosCompartidos`, la única desde el 03/12/26; ver «Decisiones de Enrique»).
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
- ~~Decisiones abiertas~~: contestadas por Enrique el 03/12/26 (sección siguiente).

## Decisiones de Enrique sobre el corte 2 (NestoAPI#917, 03/12/26, pasadas por Carlos)
**Principio común (decisión de Enrique, 03/12/26): «ante la duda, enseñar más stock: preferimos no poder servir un pedido a dejar de vender».**
Sigue todo en sombra y de solo lectura; FBA no se toca y las tiendas siguen con sus 3 días.
1. **Duplicados** (varios SKU del mismo producto): «todos deben mostrar la cantidad entera. Si pasa, será algo residual, pero prefiero no poder
   servir un pedido que nos llegue que dejar de vender». → `ReglaStockAmazon` usa `DuplicadosCompartidos` (cada SKU el disponible entero);
   `DuplicadosRepartidos` (el reparto a partes iguales, que era el de por defecto) se ha quitado del código.
2. **Packs y suelto**: «que muestre la cantidad total de packs que haya y toda la cantidad también en el producto suelto». → el pack de N
   floor(disponible / N) y el suelto el disponible entero, sin reservar unidades para ninguno (ya era así; con la 1, un pack duplicado
   «x9/2» enseña también todos los packs).
3. **Reglas 3 a 7 de la consulta heredada**: «en Amazon da igual todo eso» (esos productos no existen en Seller Central y el listing de Starsoft
   está cerrado). → NO están en la regla (nunca se pusieron en el corte 2) y no se ponen: el universo lo acota el informe de listados de Amazon
   (solo se calcula lo que existe allí). Las que se omiten: 3 «fuera por grupo» (recambios de aparatología APA/010 y grupo MTP); 4 «fuera por
   número de producto» (cortapuntas 36486, Starsoft 37150-37154, Química Alemana 32755 y 40789, cartílago de tiburón 22072 y 24211); 5 «fuera
   el material promocional 999 de Anubis, Paraíso, Faby y Lisap»; 6 «fuera los Otros aparatos de Maystar, Depil ok y Eva Visnú»; 7 «estados
   admitidos» por familia y lista (queda solo: nulo, sin estado o ficticio = 0). La 2 (proveedor «de orden 1») tampoco está (ya «sobra»).
4. **Regla 11 (kits que se desmontan para vender componentes)**: «son cosas muy raras… prefiero duplicar stocks que dejar de vender algo». →
   kit y componentes enseñan cada uno su disponible completo, sin reservas cruzadas: el kit, su stock más los que se pueden montar con lo
   disponible de sus componentes; el componente, el suyo, sin restarle lo que se usaría para montar kits. Lo que la 11 hacía (SUMAR al
   componente las unidades de los kits ya montados) no se puso ese día; **está desde el 29/12/26** (última sección).
- **La subida manual, hoy** (Enrique): (a) la última fue el 03/12 por la mañana; se sube a diario. (b) El informe de errores de Amazon da unas
  5.000 advertencias al día porque la plantilla sube TODOS los productos y Amazon solo tiene algunos: no es un problema y, con el informe de
  listados como universo, desaparece. (c) **Paso a mano que no se veía**: Enrique pone el stock a mano a los SKU antiguos de Staleks (los
  recambios que venían en negro), con sufijo «/2», «/3»…; la consulta no los cubre.
- **SKU con sufijo «/N»**: `InterpreteSkuAmazon` los resuelve al producto de delante de la barra («41677/2» → 41677, `Duplicado`) y, con la 1,
  enseñan el disponible entero, aunque el SKU base no exista en Amazon. Quedan fuera (salen `NoReconocido` o como otro producto): un sufijo que no
  sea un número («12345/abc»), un sufijo con guion («12345-2» se lee como el producto «12345-2», que no existe → `ProductoNoExiste` si Amazon tiene
  cantidad), y los productos con «x» o «/» en el número (el patrón los parte). En el informe de la sombra salen TODOS, cuadren o no: `ConSufijo`
  en el GET de la sombra (con el filtro `sku`, sin paginar; `Motivo` null si cuadra) y `Resumen.ConSufijo` / `ConSufijoDiferencias`, también en
  el texto de ELMAH del job, para que Enrique lo compare con lo que pone a mano.
- **Qué cambia en la sombra** (esperable): suben los duplicados «/N» (antes se repartían) y los packs duplicados «xN/M»; los demás no cambian.
  Los `SufijoSinActualizar` cambian de cifra: dejan de salir los que Amazon tenía por encima del reparto y hasta el disponible entero, y salen
  los que Amazon tiene por debajo de él (los «/N» de Staleks, puestos a mano, se verán aquí).
- **Para pasar de la sombra a subir de verdad** (corte 3; construido y apagado el 30/12/26, última sección): permiso de escritura de listados en la aplicación de la SP-API y sus límites; el
  disparo por producto desde la cola de #818 más la pasada nocturna; guardar y avisar lo que Amazon rechace; el interruptor apagado por defecto;
  comparar también con lo que sube hoy la plantilla y que la lista diaria de diferencias les llegue a Enrique y Laura; y su visto bueno sobre la
  sombra (condición de la issue) antes de que Carlos lo encienda, primero con unos pocos SKU.

## Correo diario de la sombra para Enrique (NestoAPI#917 corte 2, Carlos 03/12/26: «Correo diario de momento»)
- **Qué**: tras la pasada del job `amazon-stock-sombra` (6:40), DENTRO de ese mismo job de Hangfire (nunca en una petición), un correo con las
  diferencias de esa pasada: por fila SKU, producto, nombre, cantidad en Amazon, calculada, diferencia (calculada − Amazon) y el motivo en
  palabras (`ReglaCorreoStockAmazonSombra.MotivoLegible`, nunca el código interno); de mayor a menor diferencia en valor absoluto. Los que
  cuadran no salen: arriba solo «N listados de envío propio, M con diferencia» (los de FBA, aparte y sin tocar). Aparte y SIEMPRE, el bloque
  «Listados con sufijo (/2, /3…)» con todos los `ConSufijo` (cuadren o no: «Cuadra»). Más de 200 filas en un bloque: las 200 primeras en el
  cuerpo y TODO en un CSV adjunto (`StockAmazonSombra_aaaa-mm-dd.csv`, punto y coma y BOM, columna «Bloque» Diferencia/Sufijo). Sin precios
  ni márgenes. Cabecera de usted: cálculo en sombra que NO sube nada, compara el stock de ahora con lo que hay en Amazon (su última subida),
  conteste a Carlos con lo que no le cuadre. HTML de tablas con estilos en línea (Outlook), como los demás correos internos.
- **Destinatarios por dato**: ParametrosUsuario «(defecto)» `CanalesExternos.Amazon.StockSombraCorreo`, direcciones separadas por «;» (las mal
  escritas se saltan). Sin fila o vacía = NO se manda (apagado por defecto). `Scripts/Issue917_StockAmazonSombraCorreo.sql` crea la fila VACÍA;
  las pone Carlos (ojo: `Valor` es char(162)). Remitente `nesto@nuevavision.es` «Nesto - Nueva Visión», como el correo semanal de calidad.
- **Reglas del envío** (`ServicioCorreoStockAmazonSombra.EnviarDiario`): solo si la pasada ha ido bien (si falla ya va a ELMAH y no hay
  correo); solo laborables (`JobsFestivos.EsLaborable` con los festivos de Algete); uno al día: se apunta en `dbo.Modificaciones` (Tabla
  `StockAmazonSombraCorreo`, Anterior «Día aaaa-mm-dd») y si ya está, no se repite aunque se relance el job; si el servidor de correo no lo
  acepta, no se apunta y va a ELMAH. Un fallo del correo no tumba la pasada. El interruptor `CanalesExternos.Amazon.StockSombra` a «0» apaga
  la pasada y, con ella, el correo.
- **Ensayo** `POST api/CanalesExternos/Amazon/Stock/Sombra/Correo` `{Ensayo: true, Destinatario}` (Dirección e Informática; 403 si no, 400 sin
  `Ensayo` o con un destinatario que no sea UNA dirección @nuevavision.es, 503 apagado): con la última pasada (o una nueva si no la hay),
  devuelve `{Estado, Mensaje, Enviado, Destinatarios, Asunto, ConDiferencia, ConSufijo, ConAdjunto, Html}`; con `Destinatario` lo manda SOLO a
  esa dirección con «[ENSAYO]» en el asunto, sin mirar el día ni marcarlo como enviado.
- Tests: `CorreoStockAmazonSombraTests` (17).

## Kits que se desmontan y lotes con «+» (29/12/26)
Decidido por Carlos tras la respuesta de Enrique del 29/12/26 («tenemos varios kits de las refs. 43229 y 43191, que se pueden desmontar y por
eso en Amazon aparecen cantidades mucho más altas, pero es correcto que sea así»). Sigue EN SOMBRA; el stock de la web (#818) no cambia.
1. **Componentes: se suma lo que hay dentro de los kits YA MONTADOS** (la regla 11 de la consulta heredada, corregida): disponible del kit ×
   cantidad por kit, de TODOS los kits que lo contienen (la antigua cogía el mínimo). Casos reales (tests de regresión): 43230 = 51 + 9 × 70 (kit
   43229) = 681; 43192 = 19 + 4 × 70 (kit 43191) = 299, más 5 por cada 44491 montado. En `ReglaStockAmazon.Disponible` (`DentroDeKitsMontados`):
   - **Qué disponible del kit**: solo su propio stock menos su pendiente de entregar (`CalcularCantidadDisponibleTotal`). NUNCA los montables: se
     montarían con este mismo componente, que ya está contado suelto.
   - **Un solo nivel, sin recursión**: del kit no se mira lo que haya dentro de otro kit. En un kit de kits, el de dentro sí suma lo suyo. Los
     montables de un kit siguen calculándose solo con lo SUELTO de sus componentes (con lo de dentro de los kits se contaría a sí mismo).
   - **Entra como stock del componente**, así que lo que el componente tiene pendiente de entregar por encima de su stock suelto también se le
     descuenta: 0 sueltas, 10 pendientes y 70 en un kit = 60, no 70 (esas 10 ya están vendidas).
   - **Almacén**, como cualquier producto: los kits de Algete, 1 día; los de las tiendas solo cuentan si en Algete no hay nada (ni suelto ni en
     kits), con 3 días.
   - **Filtros**: el componente nulo o ficticio sigue a 0. El kit cuenta sea cual sea su ESTADO (la consulta antigua, solo estado 0): uno anulado
     con unidades montadas es justo el que se desmonta, y ante la duda se enseña más. No cuentan los kits ficticios, un kit que se contenga a sí
     mismo ni una cantidad por kit ≤ 0.
   - Kit y componente enseñan los dos la misma unidad: es lo que quiere Enrique («prefiero duplicar stocks que dejar de vender»).
   - Consulta nueva `LectorDatosStockAmazonSql.SQL_KITS_QUE_CONTIENEN` (Kits + Productos por `NúmeroAsociado`, NOLOCK, tandas de 500), **SIN
     MEDIR**: `SQL_KITS` busca por el kit y no trae los kits que no están en Amazon. El stock de esos kits va en las mismas tandas de siempre.
   - **En el correo**, el motivo lo dice: «Amazon tiene menos de lo que hay (se cuentan 630 unidades dentro de kits ya montados: 43229)», también
     en «Cuadra» del bloque de sufijos. Son unidades del producto, también en los packs. En el GET, `UnidadesEnKits` y `KitsDesmontables`
     (aditivos).
2. **Lotes «A+B»** (`TipoSkuAmazon.Lote`, `ReglaStockAmazon.CalcularLote`; caso «41214+42269»): el MÍNIMO del disponible de sus productos (con
   montables y kits desmontables, como el suelto), sin reservar nada para los sueltos. 3 días si alguno sale de las tiendas.
   - **Con sufijo**, igual que los demás SKU: «/N» solo al final y es otro listado del mismo lote, con la cantidad entera. «xN» es de SU trozo:
     «A+Bx3» = 1 de A y 3 de B, min(A, B/3); leerlo como 3 lotes enteros daría menos stock. Un producto repetido suma («A+A» = 2 de A).
   - **No se sabe leer** (`SkuNoReconocido`, cantidad null, nunca 0): un trozo vacío o ilegible, «/N» en medio, o un producto que NO EXISTE en
     Nesto. Un producto nulo o ficticio sí existe: el lote va a 0.
   - Motivos de la diferencia: los normales («A cero en Amazon y hay stock»…), no el de duplicado o pack. Con «FBA» o su canal, no se tocan.
   - Antes un lote se leía como un producto llamado «41214+42269» que no existía.

## Subida de la cantidad a Amazon, corte 3 (NestoAPI#917, 30/12/26): construida y APAGADA
Enrique dio el visto bueno al cálculo el 30/12/26. Se enciende después del puente, con él delante. **La escritura contra Amazon no se ha probado**:
solo con dobles. Lo primero que habla de verdad con Amazon es el ensayo.
- **Qué sube**: solo la CANTIDAD de envío propio (canal DEFAULT) de Amazon.es, y solo de los SKU de una lista cerrada. Ni FBA, ni precios, ni días de
  tramitación (la sombra los calcula, pero NO se suben: un producto que pasa a salir de las tiendas sigue con los días que tuviera).
- **Qué cantidad**: la `CantidadCalculada` de la sombra, de la misma pasada (`ResultadoStockAmazonSombra.Todos`, de `ComparadorStockAmazon.Todos`),
  si no es la que ya tiene Amazon. No hay otra regla de stock.
- **Cuándo**: en el job `amazon-stock-sombra` (6:40), tras calcular y antes del correo (`SubidaStockAmazonJobsService.TrasLaSombra`). Nunca en una
  petición. Un fallo de la subida no tumba la sombra ni el correo.

**Las reglas** (`ReglaSubidaStockAmazon`, pura; cada SKU que no sube lleva su motivo):
1. Producto que no existe, SKU que no se reconoce o cualquier tipo u origen que no esté en la lista de los que valen: NO se sube nunca. Caso real:
   KM-K4GA-V3ZQ, que no existe en Nesto, con 35 en Amazon y 0 calculado.
2. FBA nunca: por el informe y, otra vez, por los canales que dice Amazon justo antes de escribir.
3. Listado que no esté «Active»: no se sube, **salvo el «Inactive» con un 0 en Amazon y más de 0 calculado** (30/12/26). Amazon da por inactivo el que
   se queda sin unidades (developer-docs.amazon.com, «Understanding Amazon listing status and seller-fulfilled inventory management»): si no se subiera,
   no volvería nunca solo. Se apunta con `Reactiva` = 1 y «Estaba inactivo a 0: se sube para reactivarlo». Un inactivo con otra cantidad en Amazon, sin
   cantidad en el informe o con 0 calculado, y un «Incomplete», siguen sin subirse, con su motivo.
4. Negativa → 0; nunca más del tope por SKU.
5. Frenos: como mucho N SKU por pasada (los demás, en la siguiente, por el orden de la lista); y si bajan a 0 de golpe al menos 3 y más del 50 % de los
   que se saben calcular, no se sube NADA (parecería un fallo al leer el stock).
6. Informe de Amazon de más de 6 horas, o sin fecha: nada.
7. Sombra fallida o sin cálculo: nada (con la subida encendida, se dice en ELMAH).

**Parámetros**: ParametrosUsuario, empresa 1, usuario «(defecto)». Sin fila o con un valor que no vale, el de por defecto. Se leen en cada pasada.

| Clave | Por defecto | Qué es |
|---|---|---|
| `CanalesExternos.Amazon.StockSubida` | Apagado | `Apagado`, `Ensayo` o `Encendido`; cualquier otra cosa = Apagado |
| `CanalesExternos.Amazon.StockSubida.Skus` | vacía | SKU separados por coma o punto y coma. Caben 162 caracteres (unos 20) |
| `CanalesExternos.Amazon.StockSubida.TopePorSku` | 999 | 1 a 9999 |
| `CanalesExternos.Amazon.StockSubida.MaxPorPasada` | 25 | 0 a 500 |
| `CanalesExternos.Amazon.StockSubida.PctACero` | 50 | 0 a 100 |
| `CanalesExternos.Amazon.StockSubida.HorasInforme` | 6 | 1 a 24 |

**Cómo se escribe** (`AmazonListadosGateway`, Listings Items API 2021-08-01, sobre `ClienteSpApiVendedor`): por SKU, un GET (`summaries` para el
`productType`, obligatorio en el PATCH, y `fulfillmentAvailability` para el canal) y un
`PATCH /listings/2021-08-01/items/A302IUJ673AU08/{sku}?marketplaceIds=A1RKKUPIHCS9HS` (en ensayo, `&mode=VALIDATION_PREVIEW`):

```json
{"productType":"…","patches":[{"op":"merge","path":"/attributes/fulfillment_availability","value":[{"fulfillment_channel_code":"DEFAULT","quantity":7}]}]}
```

- `merge` y no `replace`: es lo que documenta Amazon para cambiar la cantidad sin tocar los días de tramitación ni la fecha de reposición
  (developer-docs.amazon.com/sp-api/docs/merge-a-listing). Modo de ensayo, estados y límites: …/sp-api/reference/patchlistingsitem.
- Respuesta: `ACCEPTED` (de verdad) o `VALID` (ensayo) = Aceptada; `INVALID` = Rechazada, con los avisos. `ACCEPTED` es «recibido», no «aplicado»: por
  eso se comprueba al día siguiente.
- Límite: 5 peticiones por segundo; medio segundo entre SKU. `ClienteSpApiVendedor` NO reintentaba los 429: ahora sí, para todos sus usuarios (4
  intentos, con Retry-After o 1, 2 y 4 segundos), y los errores salen como `AmazonSpApiException` (mismo mensaje, con el código).
- Un 403 para la pasada y dice qué pedir en Seller Central: el rol «Product Listing» o el «Inventory and Order Tracking» (con uno basta, y es el mismo
  requisito que para leer listados, que ya funciona). Tres errores seguidos también la paran.

**Rastro**: `dbo.AmazonStockSubidas` (`Scripts/Issue917_AmazonStockSubidas.sql`, SIN LANZAR; crea también las filas de los parámetros, en Apagado). Una
fila por SKU de la lista y pasada. La fila se escribe ANTES de llamar a Amazon: sin tabla, o si no se puede apuntar, no se sube. Una fila «Error» con «No
consta la respuesta de Amazon» = mirar en Seller Central. Además, UNA entrada por pasada en ELMAH, «[Subida de stock a Amazon]».

**Comprobación**: en la pasada siguiente del job (informe posterior a la subida), cada subida real aceptada queda `Aplicada`, `NoAplicada` (Amazon no la
tiene y nuestro cálculo sigue igual) o `SinComparar` (el cálculo ha cambiado o el SKU ya no está). Una reactivación que sigue inactiva, o a 0 habiendo
stock, es `NoAplicada` aunque el cálculo haya cambiado, con `MotivoVerificacion`: puede estar inactivo por otra causa, hay que mirarlo en Seller Central. Las `NoAplicada` salen en el correo y en ELMAH; se
vuelve a subir una vez por pasada, como cualquier diferencia. Puede ser también un cambio a mano o una venta que aún no ha entrado en Nesto. El correo solo
sale en laborables: lo del fin de semana está en ELMAH y en la tabla.

**Correo de Enrique**: con el interruptor en Ensayo o Encendido, bloque «Subida automática» al principio (en ensayo, «ENSAYO: no se ha cambiado nada en
Amazon»), con los subidos «de N a M», los que no y su motivo, y las no aplicadas. Apagado, el correo es el de siempre.

**Endpoints** (Dirección e Informática; 403 los demás). NO hay ninguno que suba de verdad, a propósito.
- `GET api/CanalesExternos/Amazon/Stock/Subida?recalcular=false`: interruptor, qué subiría ahora cada SKU o por qué no, y las 10 últimas pasadas. Usa la
  última pasada de la sombra: a partir de unas 6 horas dirá que el informe es viejo (con `recalcular=true` puede reutilizar un informe de hasta 20 horas).
- `POST api/CanalesExternos/Amazon/Stock/Subida/Ensayo`: 202, por Hangfire, con informe y cálculo nuevos y siempre en ensayo, diga lo que diga el
  interruptor. No comprueba subidas anteriores ni manda correo. 400 sin SKU en la lista; 503 sin la tabla o con la sombra apagada.

**Encender, paso a paso**
1. Publicar la API y lanzar el script (sa). Todo sigue apagado.
2. Elegir con Enrique 3 a 5 SKU que tengan stock de sobra y estén activos, y ponerlos en `…Skus` tal como están en Amazon.
3. `POST …/Subida/Ensayo` y mirar el GET: todos «Aceptada», o con un motivo que se entienda. Un 403 aquí es el permiso de la aplicación. No está
   comprobado que Amazon exija en el ensayo el mismo permiso que para escribir.
4. `Ensayo` en el interruptor un día, para que Enrique vea el bloque en su correo.
5. **Enrique deja esos SKU fuera de su hoja**, o los pone a lo mismo: si no, su subida pisa la nuestra y al día siguiente saldrán como no aplicadas.
6. `Encendido`. Se nota en la pasada de las 6:40 siguiente.

**El primer día**: la entrada de ELMAH; el bloque del correo; en Seller Central, que la cantidad de cada SKU sea la subida **y que los días de tramitación
no hayan cambiado**; y al día siguiente, que no haya ninguna no aplicada. **Apagar**: `Apagado` (o vaciar la lista). No deshace lo subido.

**Siguiente corte, sin construir**: la subida al momento, por cada movimiento de stock (desde la cola de #818). Hará falta juntar los cambios seguidos del
mismo producto, saber qué SKU (duplicados, packs, lotes y kits) dependen de él, un freno por hora además del de por pasada, y decidir qué pasa con los días de
tramitación.
