# Precios, ofertas y campañas

Documentación de NestoAPI para Claude, por temas (el índice está en `CLAUDE.md`). Vigencias de la tienda, N+M, campañas en bloque, descuentos autorizados, «Ofertas para ti» y su push.
Lo nuevo de este tema se apunta aquí, en su sección o en una nueva; en `CLAUDE.md` solo se toca su línea del índice.

### Pedidos de la tienda: ofertas vigentes el día del pedido (feria online 12-16/11/26)
- `GestorPrecios.EsPedidoValido` valida un pedido de la tienda online (`VigenciaPedidoTienda.EsPedidoTiendaOnline`: «TOTAL PEDIDO:»
  en comentarios + todas las líneas WEB; la misma regla usa `ValidadorRegalosTiendaOnline`) con la vigencia de DescuentosProducto,
  OfertasPermitidas, combinadas, escalonadas y regalos por importe del día `pedido.fecha` (en el PUT, `cabPedidoVta.Fecha`), si es
  anterior a hoy y de hace como mucho `DIAS_MAXIMOS_ATRAS` (15). Cómo: `ServicioPrecios.ParaDia(dia)` (instancia, sin estáticos);
  el motor de precios y las sugerencias siguen con hoy. Regalos por importe con día: por día inclusive.
- **Un día de margen (Black Friday 2026, Carlos 18/11/26)**: para esos pedidos de la tienda (mismo usuario permitido), lo que acabó
  el día D vale todavía para un pedido del D+1 (`VigenciaPedidoTienda.DIAS_MARGEN_TIENDA` = 1; regla `VigenteParaPedidoTienda` /
  `Vigencia.EsVigente(desde, hasta, dia, diasMargenFin)`): `vigencia-campanas` la retira hacia la 1:00 y la tienda tarda un par de
  horas en actualizarse. Por eso el día del pedido cuenta también si es HOY (`ParaDia(dia, diasMargenFin)`). Solo por el FINAL: lo
  que aún no ha empezado no vale. Vendedores (Nesto, NestoApp) y pedidos que no son de la tienda: acaba el día D, como siempre.

### Oferta N+M que además admite el precio especial (Novedades 1263, 13/11/26; continuación de #589)
- La regla general NO cambia: un N+M exige cobrar a precio de ficha y sin descuento (`ReglasOfertasPermitidas.MotivoCobradoFueraDeTarifa`).
  Excepción por DATO: `OfertasPermitidas.AcumulaPrecioEspecial` = 1 (fuera del EDMX, `Scripts/Novedades1263_OfertaAcumulaPrecioEspecial.sql`;
  sin la columna, ninguna acumula) en una oferta PROPIA del producto (no vale en la de la familia). `OfertasQueAcumulanPrecioEspecial`
  (caché de 5 min) + `ReglasOfertasPermitidas.PrecioEspecialAdmitido` (pura): el suelo del precio pasa a ser el precio especial vigente
  del producto para ese cliente; ni por debajo ni con descuento. Primer caso: packs 45929/45930/45931, 6+1 del 12 al 16/11/26 (feria online).
- `GET api/PlantillaVentas/CargarPrecio` admite `cantidadOferta` (opcional): con unidades de oferta, `aplicarDescuento` = false y la oferta
  marcada, devuelve el precio especial sin descuento (`AplicarPrecioEspecialQueAcumulaConLaOferta`). Nesto y NestoApp solo mandan ese dato.
  Las sugerencias de N+M siguen exigiendo precio de ficha (no proponen el 6+1 en un producto con precio especial).
- **La casilla por la API (#589 corte 2, 01/12/26; para Nesto#506)**: `api/OfertasPermitidasProducto` (`[Authorize]`, sin más permisos: la
  issue no dice quién la marca, así que los mismos que el resto del guardado) lleva el campo JSON `AcumulaPrecioEspecial`. GET: `bool` en cada
  fila (una sola lectura `SQL_MARCADAS` para todas; sin la columna, false). POST `api/OfertasPermitidasProducto` y PUT
  `api/OfertasPermitidasProducto/{nOrden}`: `bool?` (null = en el POST false, en el PUT NO se toca: un Nesto viejo no apaga la casilla); la
  respuesta trae el valor que queda en la fila. `Denegar` + `AcumulaPrecioEspecial: true` → 400 «Una oferta denegada no puede ser acumulable con
  precio especial» (solo si llega true; un PUT con null y Denegar no la apaga). Escritura por SQL (`RepositorioAcumulaPrecioEspecial`, fuera del
  EDMX) en la MISMA transacción que el SaveChanges de la oferta (en el POST, tras tener el NºOrden). Sin la columna se guarda la oferta y se
  ignora la casilla (respuesta false). Al guardar o borrar se invalida la caché de `OfertasQueAcumulanPrecioEspecial`. Sin script nuevo (la
  columna es la de Novedades1263). No avisa de la acumulable de familia: esta pantalla solo tiene ofertas de producto.
- **Quién la marca (decisión de Carlos, 02/12/26)**: solo Compras y Dirección (y Informática, como en el resto del repo, para probar;
  `OfertasPermitidasProductoController.PuedeMarcarAcumulable`). Quien no puede y manda un valor DISTINTO del guardado (en el POST, `true`;
  en el PUT, distinto de la marca actual, que solo se lee en ese caso) → **403** «Solo Compras o Dirección pueden marcar una oferta como
  acumulable con el precio especial.» sin guardar nada (`MENSAJE_SIN_PERMISO_ACUMULABLE`; va antes de las validaciones de 400). Con null o
  el mismo valor que ya tiene, se guarda el resto como siempre (`CambiaLaMarca`, pura). Para que Nesto deshabilite la casilla:
  `GET api/OfertasPermitidasProducto/PuedeMarcarAcumulable` → `bool` JSON (`true`/`false`).

### Sugerencias de ofertas: nunca de un producto nulo (sugerencia 1567, 02/12/26)
- Caso: la plantilla decía «El pedido supera los 120,00 €: le corresponde 1 unidad del producto 40144 de regalo.» con el 40144 NULO
  (Estado -1), por la fila Id 1 de `RegaloImportePedido` (sin fechas, de 2021). `GestorSugerenciasOfertas.EsProductoNulo` (Estado &lt; 0;
  producto sin ficha o con Estado null no cuenta como nulo) por `IServicioPrecios.BuscarProducto`, que en `Calcular` va en la caché de la
  petición (`ServicioPreciosCacheado`): son los mismos productos que ya leen la validación o el stock del regalo, sin lecturas de más.
- Dónde: regalo por importe (ni «le corresponde» ni «añadiendo X €»); N+M (`SugerirParaProducto`: ni el regalo ni «con N más»); combinada
  (un regalo suelto nulo cuenta como sin stock y la oferta no se sugiere; en un grupo de alternativas se quitan los nulos; «ampliar» no
  propone más unidades de un nulo); escalonada «ampliar» (se propone el de más unidades que NO sea nulo). NO se toca el «descuento no
  aplicado» de la escalonada: es el precio de una línea que ya está en el pedido, no ofrece el producto.
- La VALIDACIÓN no cambia (`ValidadorRegaloPorImportePedido` y demás): si el vendedor pone a mano el regalo nulo, lo acepta como antes
  mientras la fila esté vigente. Para el 40144, `Scripts/OneShot_20261202_RegaloImportePedido_40144.sql` (lo lanza Carlos) le pone
  FechaFin 01/12/26 a la fila Id 1 en vez de borrarla (idempotente; al final lista otros regalos vigentes de productos nulos).

### Guardar ofertas: solo Compras y Dirección (decisión de Carlos, 02/12/26)
- Crear, modificar y borrar ofertas lo hacen solo Compras y Dirección (e Informática, como en el resto del repo). UN ÚNICO PUNTO:
  `PermisoOfertas` (`Infraestructure/PermisoOfertas.cs`: `PuedeGuardar(IPrincipal)`, `Comprobar(ApiController)` → null o el 403,
  `MENSAJE_SIN_PERMISO`); la casilla Acumulable (`PuedeMarcarAcumulable`) llama a la misma regla. 403 texto «Las ofertas solo las pueden
  crear o cambiar Compras y Dirección.» en la primera línea del método (antes de validar o leer nada).
- Dónde: POST/PUT/DELETE de `api/OfertasPermitidasProducto`, `api/OfertasPermitidasFamilia`, `api/OfertasCombinadas` y
  `api/OfertasEscalonadas` (los cuatro de la pantalla de Ofertas de Nesto, `Modulos/OfertasCombinadas`, que manda JWT en todas sus
  llamadas; Familia y Combinadas no llevan `[Authorize]` de clase: sin token, el guardado da 403 y los GET siguen igual). Los GET, abiertos
  como siempre. Para que Nesto apague los botones: `GET api/OfertasPermitidasProducto/PuedeGuardar` → `bool` JSON.
- Ningún flujo automático guarda por estos endpoints (comprobado 02/12/26 en Nesto y NestoApp: solo la pantalla de Ofertas; NestoApp solo lee
  `api/OfertasAutorizadas`). Lo que escribe `OfertasPermitidas` por otro camino sigue igual: copiar condiciones en el cambio de forma fiscal
  (`RepositorioCambioFiscal`, SQL directo) y Nesto viejo. NO se tocaron (no son «guardar una oferta» o hay duda): `api/Campanas` (campañas de
  la tienda, con su propia republicación), `api/OfertasAutorizadas/.../InformarVendedores` (la push) y las demás de cupones, cheques y
  Ganavisiones.

### Oferta N+M mezclando productos (NestoAPI#904, sugerencia 583 de Paloma; regla de Manuel 24/11/26; llevada a master el 01/12/26)
- Solo VALIDACIÓN (ni sugerencias ni tienda). Cuando el producto a producto falla (`ValidadorOfertasPermitidas`: «La oferta máxima…» o «No se
  encuentra autorización…»; `ValidadorDescuentosPermitidos`: el producto que SOLO va de regalo), se prueba LA REGLA (pura) `ReglaOfertaMezclada`
  (`ValidadoresPedido/OfertaMezclada.cs`; lectura en `OfertaMezcladaPedido`). Grupo = productos del pedido de la MISMA familia con el MISMO N y M
  autorizado (propia si la tiene, si no la de familia sin producto; filtros de cliente y denegaciones #564 de siempre; SIN las filas con
  `FiltroProducto`, que ya mezclaban por nombre desde antes con la «oferta combinada» del validador y no se tocan), al menos dos productos.
  Vale si cobradas·M ≥ regaladas·N y regaladas ≥ M (2 tónicos 40396 + 1 gel 40400 cobrados y 1 de regalo = 3+1; 6+2 = dos 3+1). Cobradas a ficha y
  sin descuento (con AcumulaPrecioEspecial, el precio especial admitido de 1263); el que solo lleva cobradas con su descuento no cuenta, el que además
  lleva regalo tumba la mezcla. Se regala el de MENOR PVP de ficha: si no, «En una oferta mezclada se regala el producto de menor precio: …». Los demás
  motivos, los de siempre. Sin scripts ni datos: usa las filas de OfertasPermitidas que ya hay. Familia sin N+M autorizado: no se mezcla nada.
- Se apartan antes los N+M que se cumplen solos (incidencia 1715, Carlos 17/12/26; caso: 3+1 del A y del B a 19,95 € y 2 de 33,95 € + 1 de 30,95 €
  cobrados con 1 de 30,95 € de regalo, que se rechazaba comparando con los de 19,95 €). `ReglaOfertaMezclada.Resto`: cada producto aparta
  mín(cobradas / N, regaladas / M) grupos completos con SUS unidades; lo que sobra (cobradas o regalos) vuelve al resto y el «menor precio» se mira
  SOLO en el resto. La cuenta de cantidades sigue siendo la del total, que es la misma que la del resto (apartar quita N cobradas y M regalos:
  cobradas·M − regaladas·N no cambia), así que ni se cuenta una cobrada dos veces ni se regala más de lo permitido. Apartar todo lo posible es
  siempre lo más favorable y no depende del orden (quitar productos del resto solo baja el regalo más caro o sube el cobrado más barato); lo que
  pasaba sigue pasando y el regalo caro con cobrados baratos de verdad mezclados se rechaza con el mismo mensaje (`OfertaMezcladaTests`, Incidencia1715_*).

### Campaña en bloque (Black Friday 2026, 20/11/26)
- `POST api/Campanas/Bloque?ensayo=true&incluirLineas=false` (`[Authorize]`, como crear campañas; ensayo por defecto: no escribe nada) y
  `POST api/Campanas/Bloque/Excel` (siempre ensayo; hojas «Productos» con TODAS las líneas y «Resumen»). Cuerpo `PeticionCampanaBloqueDTO`
  {Nombre ≤50, FechaDesde, FechaHasta (las dos obligatorias), Empresa (solo 1), Audiencia (0/1/2, por defecto de reglas y excepciones),
  Reglas [{Familia, Descuento, Audiencia?, ProductosExcluidos, TextosExcluidos, GruposExcluidos, SubgruposExcluidos («OUT» o «COS/OUT»),
  CondicionContado?}], Excepciones [{Producto, Descuento, Audiencia?, CondicionContado?}], ProductosExcluidos, DesbloquearAplicarDto,
  CondicionContado, TextoAvisoContado}. Descuentos en TANTO POR UNO (0 < d < 1). Crea filas POR PRODUCTO de DescuentosProducto con Campana.
- LA REGLA (pura) `ReglaCampanaBloque.Calcular` (`Infraestructure/Campanas/CampanaBloque.cs`): ya estaba (fila de ESTA campaña) · NoExiste ·
  EstadoNoVivo (null o < 0) · MateriaPrima (MTP) · Muestra (MMP) · ExcluidoPorReferencia · (solo por regla, no excepción) ExcluidoPorGrupo /
  Subgrupo / Texto (sin mayúsculas ni tildes, palabra entera) · SinPvp · FichaBloqueada («Aplicar Dto» = 0 sin desbloqueo) · solape. La
  excepción manda sobre su regla. Solape = otra fila de tarifa de producto (sin cliente/proveedor, desde 1 ud.) que se solapa en fechas:
  mejor o igual (precio efectivo) → fuera `YaTieneDescuentoMejorOIgual`; peor → se crea (Carlos 20/11/26, «queda el mejor de los dos»),
  `Solape` = true; nunca se borra nada. OJO: el motor no desempata dos filas de producto de la misma CantidadMínima (FirstOrDefault de SQL).
- De verdad: UNA transacción (`RepositorioCampanaBloqueSql`, applock `CampanaBloque:{empresa}:{campaña}`): SqlBulkCopy a una temporal + un
  INSERT … NOT EXISTS por tabla (DescuentosProducto, `CampanasAplicarDto` con las fichas a desbloquear, `CampanasCondicionContado`) y UNA
  fila en Modificaciones (Tabla `CampanaBloque`). Idempotente. Tienda: si aún no ha empezado no encola nada (lo hace `vigencia-campanas` el
  día que empieza); si ya corre, una vez los productos creados con audiencia > 0. Sin las tablas que hagan falta → 503.
- Baja por nombre (`DELETE api/Campanas/PorNombre/{n}` y `…/Cerrar`): por Nº Orden en una sentencia (ya no EF fila a fila), en la misma
  transacción el desbloqueo (lo no activado se borra; lo activado se cierra ayer y el job devuelve la ficha) y el contado; rastro
  `CampanaBorrada`/`CampanaCerrada`; solo encola lo que puede estar en la tienda (`ReglaCampanaBloque.PuedeEstarEnLaTienda`: ya empezada
  y acabada hace ≤ 2 días). Script `Scripts/BlackFriday2026_CampanasBloque.sql` (GRANT INSERT/DELETE/UPDATE en las dos tablas).
- **Distribuidores: la campaña ENCIMA del suyo (Carlos 20/11/26)**: marca por DATO `dbo.CampanasAcumulanDistribuidores` (Campana, FechaDesde,
  FechaHasta; `Scripts/BlackFriday2026_CampanasAcumulanDistribuidores.sql`; caché 5 min; sin ella, nada cambia). La rellena el alta en bloque con
  `AcumulaParaDistribuidores` (misma transacción) y la quitan la baja (borra) y el cierre (FechaHasta). LA REGLA `DescuentoDistribuidorCampana`
  (pura): `1 − (1 − propio) × (1 − campaña)` a 4 decimales (30+20 → 44 %; 50+25 → 62,5 %); propio = lo que el motor da SIN la fila de tarifa del
  producto (si el cliente tiene descuento propio del producto, ese); con PRECIO ESPECIAL propio no se compone; nunca peor que hoy (máximo). Solo
  la fila de campaña de PRODUCTO. Distribuidor = LA REGLA `ClientesDistribuidores` (algún contacto con estado 6 o 67; la usan también los cheques
  regalo; caché 10 min por cliente). Motor: `GestorPrecios.ConCampanaDeDistribuidor` tras el descuento propio del producto (primero la marca, sin
  ella ni consulta); validación: `ValidadorDescuentosPermitidos.DescuentoCompuestoDistribuidor` autoriza hasta el compuesto (propio = la mayor
  de las demás filas autorizadas). La tienda no cambia (no viaja nada de esto).
- **Una fila de campaña autoriza, pero no es un techo (Carlos 25/11/26, caso Israel, cliente 206, Lisap 43165)**: en `ValidadorDescuentosPermitidos`
  LA REGLA (pura) `ReglaDescuentosQuePrevalecen.Filtrar`: la fila específica del producto prevalece sobre familia/grupo/cliente (es la forma de
  marcar un techo) SOLO si alguna aplicable por cantidad es PERMANENTE (sin `Campana`); entonces cuentan las del producto (permanentes y de campaña:
  la campaña sube el techo esos días). Si las únicas del producto son de campaña, cuentan TODAS: la campaña suma permiso y no tapa el 52 % pactado
  por familia o grupo. Vale también para el precio autorizado; el compuesto de distribuidores no cambia. El motor de precios no se toca.
  (`ValidadorOfertasYDescuentosPermitidos` tiene la lógica vieja, pero no se usa en ningún sitio.)
- **Solo autorizan los niveles del motor (Carlos 25/11/26)**: `ServicioPrecios.BuscarDescuentosPermitidos` sigue leyendo con la consulta AMPLIA
  (familia O grupo) y después LA REGLA (pura) `ReglaFilaAutorizaProducto.Casa/Filtrar` deja solo: fila de producto; global de familia (sin filtro),
  familia+grupo (grupo de la ficha) o familia+grupo+subgrupo (#467, el Outlet: contra la categoría principal o una secundaria); del cliente: grupo
  (sin familia), familia, familia+grupo, familia+filtro. Una GLOBAL de solo grupo NO autoriza («tiene que ser una fila con ese cliente, con ese grupo
  y el producto a NULL»), ni una global de familia con filtro. Antes, Schwarzkop|PEL|OUT 50 % autorizaba el 50 % en todo PEL (695 líneas 15/09-24/11).
  Interruptor ParametrosUsuario «(defecto)» `Validacion.DescuentosCriteriosEstrictos` (sin fila o «1» = estricto; «0» = la consulta amplia de antes;
  sin crear filas, caché 1 min: `InterruptorDescuentosCriteriosEstrictos`). Afecta a todos los que usan esa lectura (validador de descuentos, precio
  especial admitido de ValidadorOfertasPermitidas y de PlantillaVentas, que solo miran filas de producto).
- **El redondeo a céntimos no inventa descuento (Laura 26/11/26, pedido de la tienda con el 22450)**: `MontarOfertaPedido` redondea el precio medio
  a 2 decimales (`precioCalculado`) y con él `descuentoReal` de un producto barato sale mayor del que es (1,67 € con el 10 % = 1,503 € → 1,50 →
  «10,18 %», y la fila de campaña del 10 % no lo autorizaba; 145 de las 5.151 filas del Black Friday estaban igual). Salió al encender los criterios
  estrictos: antes lo tapaba una fila amplia. Ahora `PrecioDescuentoProducto.precioSinRedondear` / `descuentoRealSinRedondear` y
  `ValidadorDescuentosPermitidos` da por bueno el MENOR de los dos descuentos (redondeado como siempre o exacto): nunca más estricto que antes.
  El voucher de la tienda (`ValidadorDescuentoTiendaOnline`, 5 %, 10 % y 15 % exactos; el 10 % es el cupón «Cumpleaños», 09/12/26) y el precio autorizado no cambian.
- **Solo en stock (NestoAPI#889, Manuel 23/11/26; aviso NO estricto, como el del contado)**: `CondicionStock` en la petición (y `bool?` en regla y
  excepción) → una fila por producto en `dbo.CampanasCondicionStock` (Campana, Empresa, Producto, FechaDesde, FechaHasta; `Scripts/BlackFriday2026_CampanasCondicionStock.sql`;
  sin ella, ni aviso y el alta con la marca da 503), en la misma transacción; relanzar el alta con la marca sobre una campaña ya creada solo
  añade estas filas; la baja y el cierre por nombre también las quitan/cierran. Caché `CampanasCondicionStock` (10 min, ELMAH una vez). LA REGLA
  (pura) `AvisoCampanaSoloEnStock.Avisar` (`CondicionesCampana/`): líneas de producto -1..1 con DescuentoProducto o DescuentoLinea > 0 de un producto
  con fila vigente hoy, sumadas por producto; disponible (Carlos 24/11/26) = ExtractoProducto ALG+REI+ALC de las empresas 1 y 3 + lo que va de
  camino entre sedes (PreExtrProducto con traspaso) − LinPedidoVta -1..1 de OTROS pedidos (1 y 3) en esos almacenes, en UNA consulta
  (`LectorDisponibleCampanaStockSql`, solo si alguna línea es de la campaña). No llega → aviso `CampanaSoloEnStock` («El descuento de Black Friday
  del 45929 (NOMBRE) es solo para lo que haya en stock: hoy hay 2 de 5.») en `AvisosGrabacion` (POST), `Avisos` (PUT) y el correo. Nunca
  bloquea, quita el descuento ni rompe el guardado. Ni presupuestos ni la tienda online.
  **Pregunta antes de guardar (Carlos 24/11/26, como el contado)**: `POST api/PedidosVenta/AvisoCampanaSoloEnStock` (`PedidosVentaCondicionesCampanaController`,
  cuerpo = el `PedidoVentaDTO` que se va a guardar; solo lectura, siempre 200, nunca lanza) → {HayAviso, Campana, Mensaje (de usted, sin la pregunta final),
  Productos [{Producto, Nombre, Pedidas, Disponibles, ConDescuento, SinDescuento, DescuentoCampana, DescuentoSinCampana, PrecioSinCampana, Texto}]}.
  Al guardar, `PedidoVentaDTO.CampanaSoloEnStock` (solo de entrada, POST y PUT): null = como antes (aviso después); «QuitarDescuento» = ANTES de validar,
  LA REGLA pura `ReglaCampanaSoloEnStock.Ajustar` (`CampanaSoloEnStockPregunta.cs`): por producto, las unidades con descuento se limitan a lo disponible
  (por orden de línea; las intocables primero) y el resto va «sin campaña» en una línea NUEVA (`LineaPedidoVentaDTO.CopiaParaPartir`) o en la propia si
  no queda ninguna con descuento (Precio, DescuentoProducto, AplicarDescuento del motor y DescuentoLinea a 0); aviso `CampanaSoloEnStockAplicado` y no el de
  después; en el PUT solo líneas pendientes (-1) sin picking. «MantenerDescuento» = tal cual, sin aviso. «Sin campaña» = el motor con
  `PrecioDescuentoProducto.campanaExcluida` (las filas de tarifa del producto de esa campaña no cuentan; sin el dato, la consulta de siempre); un
  distribuidor sale con su descuento propio, sin componer. Una ficha que la campaña desbloquea (`CampanasAplicarDto` sin restaurar, vigente o activada, sin «Aplicar Dto» = 1 de antes;
  `ReglaCampanaSoloEnStock.FichaDesbloqueadaPorLaCampana`, una lectura por tanda) va «sin campaña» sin descuento (`aplicarDescuento` false). Una línea que ya va a precio «sin campaña» o peor no cuenta (lo partido no se vuelve a preguntar).

### «Ofertas para ti»: las ofertas de una campaña para cada cliente de la app y su push (25/11/26)
- Vale para CUALQUIER campaña (filas de tarifa por producto con `Campana`), no solo el Black Friday. Todo en `Infraestructure/Campanas/OfertasParaTi/`.
  LA REGLA (pura) `ReglaOfertasParaTi`: candidata = fila vigente hoy (`Vigencia`), audiencia 1 o 2 (lo que la tienda publica al profesional; el 0 no se
  anuncia), Estado ≥ 0, ni MMP ni MTP, con descuento (precio fijo → 1 − Precio/PVP); un producto en dos campañas, la de más. Por cliente: fuera lo
  pendiente (-1..1) y lo comprado desde el inicio de su campaña; orden 1) habituales que le tocan (≥ 2 días en 12 meses y ≥ 60 % del ciclo, mediana),
  2) habituales, 3) de sus 5 familias de más importe en 24 meses (descuento, popularidad), 4) lo demás (popularidad, descuento); como mucho 2 por
  familia entre los N si hay alternativas. `Motivo` LoSuelesPedir/TeToca/DeTusMarcas/TePuedeInteresar y `Texto` de tú. Stock = el lector de «solo en
  stock» (#889, pedido 0) por tramos y solo lo que hace falta.
- **El ranking de cada cliente (Carlos 25/11/26: «lo más vendido de la campaña es muy genérico»)**: con los criterios de las sugerencias de la
  plantilla, NUNCA con popularidad global de relleno. `IFuentesSugerenciasOfertas` (`FuentesSugerenciasOfertasSql`, el repositorio de las sugerencias,
  sin consultas nuevas): comprado junto (pares del job con lo comprado en 12 meses como «carrito», `ReglasSugerencias.CompradoJunto`), parecidos
  (afinidad item-kNN) y su perfil (grupo/subgrupo, la base de «a potenciar»), restringidos a la campaña. LA REGLA `ReglaRankingOfertasParaTi`
  (`SelectorOfertasConPrecio.cs`): grupos 1 le toca, 2 habitual, 3 comprado junto («Quienes piden X suelen pedir también este», `CompradoJunto`),
  4 parecido («Lo piden profesionales que compran lo mismo que tú», `Parecido`; la afinidad no guarda el producto suyo), 5 sus marcas, 6 su perfil
  («Lo piden profesionales como tú», `TePuedeInteresar`), 7 ninguna. Al modelo 1 (`IPuntuadorReposicion`) van las de sus fuentes y, hasta 300
  (`MAXIMO_PUNTUADOS`), las demás por popularidad (un cliente sin historial se ordena por lo que el modelo sabe de su perfil, #683). Orden: lo
  puntuado por probabilidad, detrás sus fuentes sin puntuar por la regla, al final el grupo 7. «Personal» = de sus fuentes o puntuada: solo eso va
  a la franja y a la push; sin modelo ni fuentes, `HayOfertas` false. El ranking y los precios ya calculados se guardan con el contexto de la
  campaña (`ContextoOfertasParaTi.Rankings`, `ResultadoOfertasCliente.Precios`; 10 min en `CacheContextoOfertasParaTi`); el stock se mira al recorrer.
- **Selección DESPUÉS del precio (caso 15191, 255 descuentos propios: veía UNA oferta)**: `SelectorOfertasConPrecio.Recorrer` recorre el ranking,
  mira el stock por tandas de 20, calcula el precio SOLO de lo que hace falta (precio a precio: el motor no calcula por tandas) y salta lo que no
  mejora (`ReglaPreciosOfertaParaTi.Mejora`). Franja y push: hasta N con diversidad (2 por familia si hay alternativas, `ReglaSeleccionOfertasParaTi.Acumulador`),
  60 consultas de precio y 200 productos mirados como mucho; 1 o 2 que mejoren, esas; ninguna, `HayOfertas` false + `Mensaje` «Ahora mismo no hay
  ofertas que mejoren tus precios habituales.». Contrato aditivo: `Total`, `Mensaje`, `HayMasOfertas` (pinta «Ver todas las ofertas del Black Friday»).
- `GET api/Pedidos/Cliente/Ofertas?campana=&maximo=5` (`OfertasClienteController`; cliente del claim, sin él 401; siempre 200): `Precio` por el camino de la
  app (`ProductosController.GetProductoPrecioReal`, 1 ud.) y `PrecioAntes` con `campanaExcluida` (`CalculadorPrecioSinCampanaMotor`, ficha desbloqueada
  sin descuento). Cargo 30 sin importes, cargo 31 con la tarifa en `Precio` (`ReglaPreciosOfertaParaTi`).
- `GET api/Pedidos/Cliente/Ofertas/Todas?campana=&desde=0&cuantas=20&familia=&texto=` (mismo controlador y reglas): el ranking ENTERO (también el grupo 7)
  filtrado por familia (código o nombre) y texto (nombre o referencia, sin tildes ni mayúsculas, `ReglaRankingOfertasParaTi.PasaFiltro`), desde la
  posición `desde`, hasta `cuantas` (1..50) que mejoran, sin diversidad, como mucho 150 productos mirados por petición → {Campana, Titulo, FechaHasta,
  TextoHasta, PrecioOculto, DescuentoOculto, Desde, Siguiente (null = no hay más), HayMas, TotalCampana, Familias (solo con desde 0), Ofertas}.
- `POST api/Campanas/Push?ensayo=true` (`CampanasPushController`, Dirección/Informática, 403 de usted; ensayo por defecto: solo lee, síncrono; DE VERDAD:
  202 {JobId, Campana, Mensaje} y el envío en Hangfire, `CampanaPushJobs.Enviar` sin reintentos ni concurrencia, con el resultado en Modificaciones
  Tabla `CampanaPush` (cifras, `ClientesEnviados`, `SaltadosDetalle`, `ConsultasPrecio`, `ProductosPuntuados`, `Segundos`); la petición y el horario se
  comprueban antes de encolar, `ServicioPushCampana.ValidarParaEnviar`). Destinatarios (`FuentePushCampanaSql.FiltroDestinatarios`): NestoTiendas activo
  con `RecibirConsejos` y Cliente, Empresa «1» O NULL (la app no la manda: los 60 dispositivos la tienen NULL y la push no encontraba a nadie;
  25/11/26), sin baja «Avisos de reposición» (las bajas van siempre con la empresa 1), SoloClientes/ExcluirClientes; sin repetir la campaña en
  `DiasSinRepetir` días mirando el BUZÓN (Datos con `"campana":"…"`). Las ofertas, la MISMA selección que la franja; `IncluirSinOfertas` por defecto
  FALSE (saltado «No hay ofertas que le mejoren el precio.»). El cuerpo solo nombra lo suyo (todo lo que no es «TePuedeInteresar»: «Producto 3
  (−30 %) y 1 más pensados para ti.»); si todo es «TePuedeInteresar», «Mira las ofertas del Black Friday que hemos elegido para ti.». Datos: SIEMPRE
  `tipo` «ofertas», `campana` e `imagenUrl`; NUNCA `productos` (los push de campaña no tocan el carrito). De verdad solo de 9 a 21, por `EnviarConsejoACliente`.
- ⚠️ `RecordatorioReposicionPushJobsService.ClientesConConsejos` tiene el MISMO filtro (`d.Empresa == EMPRESA`) y por eso el recordatorio de reposición
  no ha llegado nunca a ningún cliente: se deja así A PROPÓSITO (`// PENDIENTE (25/11/26)`) hasta que la versión nueva de la app esté en producción
  (con la de hoy esos avisos llenan el carrito).
- **Registro en sombra para reentrenar (Carlos 25/11/26)**: `dbo.OfertasClienteMostradas` (fuera del EDMX, `Scripts/OfertasClienteMostradas.sql`; sin
  ella todo igual y nada se registra, ELMAH una vez): una fila por oferta SERVIDA y cliente, día y origen («Cinco», «Todas», «Push»; índice único,
  `ReglaRegistroOfertas.Deduplicar`) con Posicion, PosicionRanking, Probabilidad, Motivo, VersionModelo, Descuento y Precio, insertada en segundo
  plano (`RegistroOfertasMostradas`, ADO con Enlist=false) al servir la franja, cada página de «Ver todas» y la push DE VERDAD que sale. `POST
  api/Pedidos/Cliente/Ofertas/Eventos` {Campana, Eventos [{Producto, Accion Vista|Abierta|Anadida, Cantidad, Origen Cinco|Todas}]} (cliente del JWT;
  SIEMPRE 204; 100 como mucho): `ReglaRegistroOfertas.Aplicar` sobre la fila del día (o una nueva sin Posicion): VistaEl/AbiertaEl/AnadidaEl la
  primera vez, CantidadAnadida se suma. Job `ofertas-cliente-compras` 3:35 Madrid (cola «indicadores», `CompraOfertasMostradasJobsService`):
  CompradaEl/PedidoCompra con el primer pedido del producto (no presupuesto) del día enseñado a los 7 siguientes, una consulta por tanda de 500,
  idempotente. `GET api/Campanas/Ofertas/Resultado?campana=&dias=30` (Dirección/Informática; 503 sin tabla): Total, PorOrigen, PorMotivo y PorDecil
  (deciles de probabilidad de más a menos) con servidas, vistas, abiertas, añadidas, compradas y sus porcentajes. Nada se entrena todavía.
- **Push programada: `?cuando=` (Carlos 29/11/26: «todo lo que se lanza en diferido debe ser Hangfire, porque los demás ordenadores se apagan al
  acabar la sesión»; la del sábado 28/11 no salió porque dependía de que alguien la lanzara a su hora)**. `POST api/Campanas/Push?ensayo=false&cuando=2026-11-30T18:00`
  (hora peninsular, futura y como mucho a 14 días: si no, 400 de usted, también en ensayo) NO envía ahora: `BackgroundJob.Schedule` del mismo
  `CampanaPushJobs.Enviar` para esa hora, 202 con `JobId` y `ProgramadaPara`. El horario 9:00-21:00 y el «Cierre» se validan contra esa hora (se puede
  programar de noche para mañana), y el ensayo con `cuando` calcula lo que saldría entonces. Para anularla: borrar el trabajo en el panel de Hangfire.
- **El «momento» de la push: más de una push por campaña sin repetir lo mismo (Carlos 27/11/26; vale para CUALQUIER campaña: en el código no hay
  nombre, fecha ni «Black Friday»; todo sale del título de la campaña sin el año y de su fecha de fin)**. Campo nuevo `Momento` en la petición
  (`MomentosPushCampana`): `Arranque` (por defecto si no viene: TODO como antes, misma selección y mismos textos), `Recordatorio` o `Cierre`; otro
  valor, 400. `Cierre` solo si la campaña acaba hoy o mañana (`ReglaMomentoPushCampana.ValidarCierre`, 400 de usted; también en ensayo y antes de
  encolar: `ServicioPushCampana.ValidarAntesDeEncolar`, que lee la campaña guardada 10 min). El fin con hora (`ReglaMomentoPushCampana.Fin`): el más
  tardío de las filas vigentes; una fila sin hora acaba a las 23:59 (`CandidataOferta.FechaHastaExacta`, la de la fila tal cual).
  LA REGLA (pura) `ReglaMomentoPushCampana.Lista` sobre el ranking guardado (sin tocarlo: lo de «lo que miró» va en copias):
  Recordatorio = lo «Personal» sin lo ya anunciado por push de ESA campaña (filas Origen «Push» de `OfertasClienteMostradas`, cualquier día) y,
  como desempate de grupo sobre el ranking, primero lo que convierte (TeToca, LoSuelesPedir, DeTusMarcas: 5-8 % y 2 % comprado frente a 0 % de
  CompradoJunto y TePuedeInteresar en la primera push), cada grupo en su orden. Cierre = primero lo que añadió, abrió o vio (en ese orden; a
  igualdad, el del ranking; cualquier origen, también «Ver todas»), AUNQUE se le anunciase, con motivo nuevo `LoMiraste` (texto «Lo añadiste al
  carrito y sigue con descuento» / «Lo miraste y sigue con descuento» / de lo solo visto «Sigue con descuento»); después lo «Personal» sin lo
  anunciado. Lo comprado desde el inicio y lo pendiente no está en el ranking, así que no vuelve; stock y «mejora su precio» se miran igual
  (`SelectorOfertasConPrecio.Recorrer`, mismos topes y diversidad). Si se le quitó algo y no queda nada: saltado «Ya se le han anunciado todas sus
  ofertas.» (con `IncluirSinOfertas` true, el texto de sin ofertas de siempre).
  Lo ya anunciado y lo que miró: `IFuentePushCampana.LeerIntereses`, UNA consulta para todos los destinatarios (tandas de 200; `FuentePushCampanaSql.SQL_INTERESES`,
  por Empresa, Campana y Cliente IN, agrupado por cliente y producto). Sin la tabla, no se quita nada y la respuesta lleva `Aviso`.
  Textos (`TextosMomentoPushCampana`, pura, de tú; título ≤ 45 y cuerpo ≤ 110, el nombre del producto o de la campaña recortado con «…», como
  mucho 40): Arranque los de siempre; Recordatorio «{Campaña}: más ofertas para ti» / «Te hemos elegido otras: {Producto} (−30 %) y 2 más.» (una:
  «Te hemos elegido otra: {Producto} (−30 %).»; sin nombrables «Te hemos elegido otras ofertas de {Campaña}. ¡Échales un vistazo!»); Cierre hoy
  «Último día de {Campaña}» / «Termina hoy a las 23:59: {Producto} (−30 %) y 2 más.», mañana «{Campaña}: termina mañana» / «Termina mañana: …»
  (con hora si no acaba al final del día); si el primero es `LoMiraste`, «{Producto} sigue al −30 % hasta esta noche.» / «hasta mañana». Con
  `Titulo`/`Cuerpo` en la petición mandan las plantillas, como siempre. Datos de la push: además `momento` (nunca `productos`). Ensayo y
  Modificaciones: `Momento`, `Fin` («yyyy-MM-dd HH:mm»), `Aviso`; por mensaje `Momento`, `Ofertas` [{Producto, Nombre, Motivo, Texto, Descuento}]
  y `QuitadasYaAnunciadas` (aditivo). La franja y «Ver todas» no cambian. ⚠️ `DiasSinRepetir` (2 por defecto) sigue mirando el buzón: para un
  recordatorio al día siguiente de otra push hay que pasar `DiasSinRepetir` 1 (o 0).

### Descuentos pactados de un cliente por la API (Carlos 26/11/26; caso 35253, Lisap Keraplant al 50 %, hasta hoy por script de sa)
- `POST api/Clientes/{empresa}/{cliente}/DescuentosPactados?ensayo=true` {Familia?, Producto?, GrupoProducto?, FiltroProducto?, Descuento (TANTO POR UNO,
  0 < d < 1) | Precio, CantidadMinima (1)} → {Ensayo, Creada, Fila, ProductosAfectados, Ejemplo {Producto, Nombre, Pvp, PrecioConDescuento,
  DescuentoEfectivo}, Mensaje, Avisos}. UNA fila de DescuentosProducto del cliente (sin contacto, proveedor, subgrupo, fechas ni campaña; AudienciaOferta 0).
  LA REGLA (pura) `ReglasCondicionesCliente` (`Infraestructure/Clientes/CondicionesCliente.cs`): solo las combinaciones que el motor mira para un cliente
  (producto —con descuento o precio fijo—, grupo, familia, familia + grupo, familia + filtro; el precio fijo solo con producto) → 400 de usted si no.
  Misma clave (producto, familia, grupo, filtro y cantidad mínima, sin mayúsculas ni espacios) con el mismo valor → 200 `Creada` false; con otro valor →
  409 `DESCUENTO_PACTADO_YA_EXISTE` (bórrela primero). Ensayo (por defecto): a cuántos productos vivos aplica (Estado ≥ 0, familia y grupo exactos, nombre
  que EMPIEZA por el filtro, como el motor) y el precio del primero con SOLO esta fila (el motor puede encontrar otra mejor); de verdad con 0 productos → 400.
  De verdad: INSERT … NOT EXISTS (UPDLOCK) + Modificaciones (Tabla `DescuentoPactado`, JSON de la fila) en una transacción.
- `GET …/DescuentosPactados` (todas las filas del cliente, también las de contacto o campaña) y `DELETE …/DescuentosPactados/{numeroOrden}` (solo una fila
  de ESE cliente, 404 si no; rastro con la fila borrada). Crear y borrar: Dirección e Informática (son condiciones comerciales; 403 de usted a los demás);
  leer: además Administración. Cliente de la tienda, 403. Sin script. La tienda no cambia (las filas de cliente no viajan).

### De dónde sale el descuento que la API pone sola: «por Outlet» o «de la campaña X» (01/12/26, hecho el 02/12/26)
- Caso: un vendedor metió en NestoApp un pedido y a un producto de Cazcarra le salió un 20 % «que yo no le he puesto» y pidió quitarlo. Era correcto:
  estado 4, el cuadre del Outlet (#643) lo tiene en la categoría secundaria COS/OUM y la fila de `DescuentosProducto` «familia Cazcarra + COS/OUM, 20 %,
  `Campana` = Outlet, sin cliente» la aplica el motor solo (#467). Nada le decía por qué.
- El motor (`GestorPrecios.calcularDescuentoProducto`) apunta en `PrecioDescuentoProducto.filaDescuento` la fila que ha dado el descuento FINAL (la última
  que lo fija, la que ya ha leído: sin consultas nuevas); null si es una muestra (100 %), si gana un precio especial (descuento 0) o si no sale de una fila;
  con el compuesto de distribuidores, la fila de la campaña. No cambia ningún precio, descuento ni validación.
- LA REGLA (pura) `ReglaMotivoDescuento` (`Infraestructure/ReglaMotivoDescuento.cs`): descuento 0 o sin fila → nada; fila de una de las tres categorías
  Outlet (`ReglasOutlet.TODAS`: PEL/OUT, COS/OUM, COS/OUT) o con `Campana` «Outlet» → «Descuento por Outlet» (`Outlet`); otra fila con `Campana` →
  «Descuento de la campaña {Campana}» (`Campana`); el normal del cliente, la familia o el producto → nada.
- Contrato (aditivo, PascalCase; null cuando no hay motivo): `MotivoDescuento` (texto de usted listo para enseñar) y `OrigenDescuento` («Outlet»,
  «Campana» o null) en los DOS endpoints por los que Nesto y NestoApp reciben el descuento sugerido de una línea:
  - `GET api/PlantillaVentas/CargarPrecio?empresa&cliente&contacto&productoPrecio&cantidad&aplicarDescuento&cantidadOferta` → `PrecioProductoDTO`
    (plantilla de venta de Nesto, `PlantillaVentaViewModel`; y de NestoApp, `selector-plantilla-venta-detalle.service`). Con la oferta que acumula el precio
    especial (Novedades 1263) el descuento queda 0 y el motivo null.
  - `GET api/Productos?empresa&id&cliente&contacto&cantidad` → `ProductoPlantillaDTO` (Nesto al añadir una línea en el detalle del pedido,
    `ServicioProducto.BuscarProductoDirecto`; NestoApp `linea-venta.service`). Se calcula DESPUÉS de `PoliticaPreciosOcultos.AplicarNivel`: a quien no ve
    los descuentos (cargo 31) o los precios (30) no se le dice de dónde salen.
  - `GET api/PlantillaVentas/ComprobarCondiciones` no calcula el descuento (comprueba el que le mandan): sin los campos. El POST/PUT del pedido tampoco.
- `PlantillaVentasController.CalcularDescuentoProducto` (sustituible en los tests, como en `ProductosController`). Tests: `MotivoDescuentoTests`
  (regresión `CasoCazcarraCosOum_ElMotorDiceQueEsPorOutlet_YNoCambiaElDescuento`).

## Ofertas solo para profesionales: «Para quién» separado de «En la web» (Carlos 16/12/26)
- Qué: una oferta N+M de `OfertasPermitidas` tiene DOS datos que antes iban mezclados en `Audiencia` (0 no va a la web / 1 solo profesionales /
  2 todos, #877): (a) **«Para quién»** = `OfertasPermitidas.Destinatarios` (tinyint NULL, fuera del EDMX): 1 solo profesionales, 2 profesionales y
  público, NULL sin elegir = vale para todos, **como hoy** (las ofertas actuales se quedan así hasta que Manuel las revise: nada cambia al publicar);
  cuenta en la validación del pedido, en las sugerencias de la plantilla y en la web. (b) **«En la web»** sí/no; para ponerla hay que haber elegido
  (a). `Audiencia` sigue siendo lo que viaja a la tienda (el mensaje no cambia) y es SIEMPRE 0 o igual a `Destinatarios`.
- Público final = la regla ÚNICA `Infraestructure/Clientes/ReglaPublicoFinal` (pura): cliente 10458 (`ClientesEspeciales.PUBLICO_FINAL`, que está en
  estado 3) o ficha en estado 8 (`Clientes.Estados.PUBLICO_FINAL`). La misma que Nesto en `PrecioConIvaPublicoFinal.vb`, sin su condición del IVA
  (allí es solo para enseñar el precio con IVA). Ojo: el genérico de la tienda (31517) también está en estado 8.
- La regla de las ofertas: `ReglaDestinatariosOferta.ParaElCliente/ParaElPedido` quita, si el cliente es de público final, las AUTORIZACIONES
  GENERALES solo para profesionales. Nunca las de un cliente concreto (se aplican aunque sea público final) ni las DENEGACIONES (no tienen «Para
  quién»: valen para todos). «Para quién» efectivo = `Destinatarios` o, si es NULL, la audiencia de la web (`Efectivos`: una API anterior solo
  escribe la audiencia, y 1/2 implica el «Para quién»).
- Rendimiento: la marca sale de `OfertasSoloProfesionales` (como `OfertasQueAcumulanPrecioEspecial`: UNA lectura para todas las ofertas, caché de
  5 min, se tira al guardar o borrar una oferta y en el bloque; si falla, vacía un minuto = como hoy, y «[Ofertas solo para profesionales]» en
  ELMAH). El estado del cliente solo se lee si alguna oferta del producto lleva la marca: `IServicioPrecios.EsPublicoFinal(cliente, contacto)`
  (`ServicioPrecios`: empresa 1, sin contacto la principal, el 10458 sin leer; si falla, profesional y a ELMAH), memoizado por pedido en
  `ServicioPreciosCacheado`. Mientras ninguna oferta lleve `Destinatarios = 1`, ni una consulta más por línea ni por pedido.
- En el pedido: oferta solo para profesionales a un público final = NO permitida, sin denegación expresa (`AutorizadaDenegadaExpresamente`
  false): el mismo circuito de autorización y permisos que cualquier oferta no permitida. Motivo, de usted: «La oferta 6+1 del producto 45931 es
  solo para profesionales y el cliente es de público final: no se puede hacer sin autorización.» (`ValidadorOfertasPermitidas.EsOfertaPermitida`
  repite la validación con `ServicioPreciosComoProfesional` y, si a un profesional se le aceptaría, pone ese motivo; si no, el de siempre).
- Dónde se usa la regla: `ValidadorOfertasPermitidas` (producto a producto), `ValidadorDescuentosPermitidos` (el mismo filtro para decidir si la
  línea se valida como oferta o como descuento: si no, una oferta de filtro de nombre se escaparía de los dos), `OfertaMezcladaPedido` (#904),
  `GestorSugerenciasOfertas` (las ofertas sugeridas de la plantilla, que además validan cada candidata con el pipeline), la oferta que acumula el
  precio especial en `CargarPrecio` (`PlantillaVentasController.AplicarPrecioEspecialQueAcumulaConLaOferta`) y «Puede ofrecer»
  (`CandidatoPotenciar.SoloProfesionales` en `LeerPotenciar` desde la caché, y `MotorSugerenciasProductos.ParaElCliente` con
  `DatosGrupoVendedor.EstadoCliente`, leído en la MISMA consulta de la ficha: sin consulta nueva).
- Fuera, y por qué: los recordatorios de ofertas de Rapports (`ImpulsoOfertasContacto`, #866: elige la mejor oferta por producto para TODA la
  cartera con caché por día y la cartera no trae el estado; hacerlo por cliente pide el estado en `SQL_ASIGNACION` y dos mapas de ofertas);
  la lectura de ofertas autorizadas de NestoApp (`TiposOfertaAutorizada`, solo enseña, no decide); combinadas, escalonadas y campañas (fuera del
  encargo); `ValidadorOfertasYDescuentosPermitidos` (obsoleto, fuera del pipeline); anomalías y «Ofertas para ti» (no leen `OfertasPermitidas`).
- Pedidos ya guardados: se sigue el criterio de siempre. El PUT solo valida el pedido si cambia alguna línea, hay líneas nuevas o se acepta un
  presupuesto (y entonces el pedido ENTERO con las ofertas de HOY, salvo los de la tienda, con las del día del pedido); igual que una oferta
  caducada, una que ha pasado a «solo profesionales» rechaza al modificar las líneas de un pedido de público final y no al tocar solo la
  cabecera; lo autorizado (`CreadoSinPasarValidacion` con permiso) sigue igual. Unir/ampliar pasan por el mismo PUT.
- Tienda online: un pedido que viene de la tienda (`VigenciaPedidoTienda.EsPedidoTiendaOnline`) NO se vuelve a filtrar, sea el 31517 o una ficha
  propia en estado 8: la tienda ya filtró por el grupo del cliente y el pedido viene cobrado con la oferta. El mismo cliente en un pedido a
  mano sí es público final. El «Para quién» no tiene vigencia:
  manda el de hoy, también con la validación del día del pedido.
- Mantenimiento (`api/OfertasPermitidasProducto` y `api/OfertasPermitidasFamilia`, `PermisoOfertas` sin cambios): GET con `Destinatarios`
  (byte?, el efectivo) y `EnLaWeb` (bool) ADITIVOS junto a `Audiencia`; POST/PUT con `Destinatarios` (null no tocar, 0 quitar, 1, 2) y `EnLaWeb`
  (null no tocar). Una regla pura `ReglaDestinatariosOferta.Resolver` contra lo guardado: «En la web» sin «Para quién» → 400; denegada con
  «Para quién» → 400 (si lo tenía guardado y pasa a denegación, se quita); denegada en la web → 400 de #877; clientes que aún mandan solo
  `Audiencia`: 1/2 pone el «Para quién» y la web, 0 la quita de la web sin borrar el «Para quién», si contradice a los otros dos → 400. Cambiar
  el «Para quién» de una que está en la web cambia la audiencia y se publica como siempre. Las dos columnas en UNA sentencia y en la misma
  transacción que la oferta (`RepositorioAudienciaOferta.GuardarPublicoAsync`). `POST api/OfertasTienda/Audiencia/Bloque`: 1/2 pone también el
  «Para quién» (`SqlMarcar`), 0 solo quita de la web; la respuesta trae `DestinatariosAnterior`.
- Hacia la tienda (mensaje «Ofertas», sin campos nuevos): `Audiencia` = la columna guardada. «En la web» no → 0 sea cual sea el «Para
  quién» (un «Para quién» = todos NUNCA pone la oferta en la web); sí con 1 → 1; sí con 2 → 2. «En la web» sí sin «Para quién» no se puede
  guardar (400); solo existe en filas de antes con la audiencia, y el mensaje lleva esa audiencia (una 1 de antes sigue siendo «solo
  profesionales», no se abre). Cambiar el «Para quién» de una que está en la web cambia la audiencia: se programa la publicación y cambia la
  huella (el repaso nocturno la manda); quitarla de la web la retira; cambiar el «Para quién» de una que no está en la web no manda nada.
- Contrato para Nesto (pantalla, después): GET `{ …, "Audiencia": 1, "Destinatarios": 1, "EnLaWeb": true }`; POST/PUT
  `{ …, "Destinatarios": 1, "EnLaWeb": true }` sin `Audiencia`. 400 con el texto en `Message`.
- Script `Scripts/OfertasPermitidas_Destinatarios.sql` (SIN LANZAR, sa): requiere el de #877; columna en su lote con EXEC, CHECK 1/2, relleno de
  las que tengan audiencia sin «Para quién», CHECK de coherencia TOLERANTE (`Audiencia = 0 OR Destinatarios IS NULL OR Audiencia =
  Destinatarios`) para que la API anterior siga funcionando; la estricta, comentada, solo con la API nueva publicada. Sin GRANT.
- Tests: `OfertasDestinatariosTests` (regla de público final, filtro, validador con su motivo, denegación, oferta del cliente, una lectura por
  pedido, caché, Resolver, «Puede ofrecer», bloque) y los de `OfertasPermitidasProductoControllerTests` / `OfertasPermitidasFamiliaControllerTests`.
  `InicializacionPruebas` (AssemblyInitialize) deja la marca vacía sin base de datos.
