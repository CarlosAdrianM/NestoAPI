# Canales externos: la tienda online (PrestaShop)

Documentación de NestoAPI para Claude, por temas (el índice está en `CLAUDE.md`). Qué productos viajan a la tienda y con qué datos
(puerta de publicación #432, mensaje de producto por el bus `sincronizacion-tablas`, módulo nestosync de la tienda).
Lo nuevo de este tema se apunta aquí, en su sección o en una nueva; en `CLAUDE.md` solo se toca su línea del índice.

### Dónde está cada cosa
- La puerta: `Infraestructure/Sincronizacion/PuertaPublicacionTienda.cs` (`Evaluar`, puro; `CargarDatos`; `ConstruirParaPublicarSiPasa`,
  el único camino de salida). Las reglas son la transcripción de la consulta legacy (decisiones del 31/08-01/09/26 en el propio fichero).
- El DTO: `ProductoDTO.ConstruirParaPublicar` (#422). El mensaje: `GestorProductos.ConstruirMensaje` (`ProductoSyncMessage`, serializado con
  System.Text.Json por `GooglePubSubEventPublisher`).
- Precios: `PrecioProfesional` = Productos.PVP; `PrecioPublicoFinal` = `ProductoDTO.LeerPrecioPublicoFinal` (PrestashopProductos.PVP_IVA_Incluido:
  positivo con visto bueno = fijo; NULL = PVP / 0,7 × (1 + IVA); -1 o familia `PublicoIgualQueProfesional` = PVP × (1 + IVA); el IVA de
  ParametrosIVA con el tipo del producto y G21 del cliente, 21 % si no está). El módulo de la tienda (nestosync 1.24.0) escribe SIN condiciones
  lo que llegue en `PrecioPublicoFinal` y con `PrecioProfesional` pone una fila de precio fija para el grupo de profesionales.

### Cursos simples por lista explícita (NestoAPI#700 corte 1, sugerencia 1586, Carlos 03/12/26)
- Caso: Laura rellenó en Nesto las fichas de tienda del 90079 y 90080, pulsó actualizar y no llegaron: la puerta rechaza todo ficticio
  («es un producto ficticio») y Nesto decía «actualizado» porque el PUT no avisaba de nada.
- Decisión: son cursos «simples» (se paga el precio y se asiste): sin evento, sin modalidades, exentos de IVA, sin foto. El diseño original
  de la issue (puerta por evento activo y bloque `Curso` con modalidades) queda como corte 2 y NO está hecho.
- LA REGLA de la puerta (`Evaluar`): un ficticio pasa SOLO si es de grupo CUR y su referencia está en la lista
  `ListaCursosPublicablesTienda` (ParametrosUsuario empresa 1, «(defecto)», `Tienda.CursosPublicables`, referencias separadas por comas;
  sin fila o vacía = ninguno; caché de 5 minutos; si no se puede leer, la última leída). NO se abre a todo CUR: en la tienda hay 67 fichas
  900xx que empezarían a pisarse (el 90077 pasaría de 60/100 a 100/140). Además el curso de la lista tiene que ser exento (IVA_Repercutido
  `EX`) y tener precio; después pasa por las demás reglas como cualquier producto (nombre, proveedor principal, matriz de estados…).
  Motivos legibles: «es un producto ficticio» (el resto de ficticios, igual que siempre), «es un curso que no está en la lista de cursos
  publicables (Tienda.CursosPublicables)», «…su IVA repercutido es «X» y no exento (EX)», «es un curso sin precio: ni la ficha de tienda ni
  Productos tienen un precio mayor que 0».
- EL PRECIO (`ReglaPrecioCursoTienda`, pura, `Infraestructure/Sincronizacion/CursosTienda.cs`): el fijado en la ficha de tienda
  (PVP_IVA_Incluido > 0 con visto bueno, como cualquier fijo #411); si no (NULL, el -1 que tienen las fichas de los cursos, 0 o sin visto
  bueno), el PVP de Productos si es > 0; sin ninguno, no se publica. En el mensaje `PrecioProfesional` = `PrecioPublicoFinal` = ese precio
  (exento: sin IVA añadido), `PorcentajeIva` 0 y sin `DescuentoPorcentajeProfesional`/`DescuentoPorcentajePublico` (null = sin oferta).
  Motivo: el 27/08/26 unos mensajes de cursos dejaron la fila de profesionales al 70 % y hubo que borrarla a mano.
  Sin esta regla, con la ficha a -1 saldría público = PVP × (1 + IVA de ParametrosIVA para EX): 270 si EX está en ParametrosIVA al 0 %,
  326,70 si no estuviera (cae al 21 %); con la ficha a NULL, 270 / 0,7 = 385,71 (más IVA si lo hubiera).
- El resto del mensaje, tal cual: `TipoIva` «EX» (de la ficha), `Estado` el de la ficha, `Grupo` CUR, `Subgrupo` y `Familia` (descripciones),
  nombre personalizado y descripciones de la ficha de tienda (solo con visto bueno, como siempre). `Stocks` va vacío (`[]`, el constructor no
  calcula stock de los ficticios) y `CantidadDisponibleTotal` 0: la tienda lo ignora para los cursos (prestashop-nestosync#41: comprable sin
  stock, nace inactivo, exento, textos al crear).
- Aviso al usuario: `PrestashopProductosController.PublicarProductoEnNestoSync` devuelve ahora, para CUALQUIER producto que la puerta no deja
  pasar, «Guardado en Nesto, pero el producto N no se publica en la tienda: {motivo}.» en `Aviso` del PUT (y del POST). Antes devolvía null.
  OJO: Nesto (CanalesExternosProductosService.SaveProductoAsync) hoy NO lee `Aviso` y siempre dice «Producto N actualizado en: …»; para
  que Laura lo vea hace falta el cambio en Nesto.
- Puesta en marcha: `Scripts/Issue700_CursosPublicablesTienda.sql` crea la fila VACÍA; Carlos la rellena con 90079,90080 cuando el módulo
  de la tienda esté listo, y después hay que volver a guardar la ficha de tienda (o api/Productos/Publicar/90079).
- Tests: `CursosTiendaTests` (lista, puerta con los casos y la regresión del resto de ficticios, precio, `Aplicar`, el JSON del 90079 y el
  aviso).

## Ofertas N+M en el carrito de la tienda (NestoAPI#877, sugerencia 1618, Carlos 09/12/26)
- Qué: las ofertas N+M de `OfertasPermitidas` (generales, sin cliente) que Manuel marque para la web viajan a la tienda como mensaje
  `Tabla` «Ofertas» por el MISMO bus que los productos (Pub/Sub, topic `sincronizacion-tablas`, `GooglePubSubEventPublisher`, System.Text.Json
  sin opciones), con `Source` «Nesto» (el propio API lo ignora como eco, #490). Solo el lado de NestoAPI; el módulo de la tienda lo hace otro equipo.
  Todo en `Infraestructure/Sincronizacion/OfertasTienda/` y el mensaje en `Models/Sincronizacion/OfertaSyncMessage.cs`.
- La marca: columna `OfertasPermitidas.Audiencia` (tinyint, 0 = no se publica en la web, por defecto; 1 = solo profesionales; 2 = todos), fuera
  del EDMX como `AcumulaPrecioEspecial` (#589): `RepositorioAudienciaOferta` (ColumnasOpcionales: sin la columna se lee 0 y no se escribe nada),
  script `Scripts/Issue877_OfertasPermitidas_Audiencia.sql` (SIN LANZAR; columna en su lote con EXEC, CHECK 0/1/2, fila del interruptor a «0»,
  sin GRANT porque la API ya escribe en la tabla). Se lee y cambia por `api/OfertasPermitidasProducto` y `api/OfertasPermitidasFamilia`
  (campo `Audiencia`: `byte` en el GET, `byte?` en POST/PUT; null = en el POST 0 y en el PUT no se toca; 3 o más → 400; Denegar con audiencia > 0
  → 400 «Una oferta denegada no se puede publicar en la web»). Quién: los mismos que guardan ofertas (`PermisoOfertas`, Compras y Dirección).
  Se guarda en la MISMA transacción que la oferta (y su casilla Acumulable).
- LA REGLA (pura) `ReglaOfertaTienda`: activa si tiene audiencia, no es denegación, N y M ≥ 1, no ha caducado (lo que aún no ha empezado SÍ va
  activa: viaja con su FechaDesde) y tiene al menos un producto. Productos: de producto, el suyo; de familia, los de la familia con el subgrupo de la
  regla (#564) y, en los dos, el filtro de nombre de siempre (`ReglasOfertasPermitidas.CumpleFiltro`); fuera los nulos (Estado < 0, como
  `EsProductoNulo`), los que la tienda no publica (`PuertaPublicacionTienda.Evaluar`, y sin PVP o sin Estado) y los que tienen ese N+M denegado por
  otra fila general vigente hoy (`MismaProporcion`, #564). Ordenados. `Mezclable` = oferta de familia (#904: se mezclan referencias y se regala la de
  MENOR precio). `Nombre` = `ReglaOfertaTienda.Etiqueta` «6+1», el MISMO texto que la plantilla de venta enseña para un N+M («Puede ofrecer»:
  «En oferta (6+1)», `CandidatoPotenciar.Detalle`, que ahora sale de esa misma función).
- Retirada: audiencia 0, caducada, borrada, denegada o sin productos → `Estado` «retirada» con `Productos` vacío (borrada: solo la clave y la
  fecha). Una oferta que nunca tuvo audiencia no se manda (`Decidir` con la audiencia de ANTES del cambio; el reenvío y la vista previa, sin «antes»,
  solo mandan retiradas las que tienen audiencia).
- Cuándo: al crear, modificar o borrar una oferta (producto o familia) que tenía o tiene audiencia (`HayQueAvisar`), y en la carga en bloque, el
  controlador llama a `IProgramadorOfertasTienda` → Hangfire `OfertasTiendaJobs.Publicar(empresa, nOrden, audienciaAnterior, usuario)`, que lee
  el estado de ESE momento (3 reintentos). Interruptor `Tienda.PublicarOfertas` (ParametrosUsuario empresa 1 «(defecto)», SOLO «1» enciende, sin
  fila apagado, caché 2 min, `InterruptorPublicarOfertasTienda`): apagado no se programa ni se publica nada (el job vuelve a mirarlo).
- Endpoints nuevos (`OfertasTiendaController`): `GET api/OfertasTienda/VistaPrevia` (`[Authorize]`, solo lectura, también apagado: Mensajes con
  Motivo y ProductosFuera, NoSeMandan con su motivo, Activas, Retiradas, PublicacionEncendida, HayColumnaAudiencia); `POST
  api/OfertasTienda/Reenviar?ensayo=true&tamanoTrozo=50` (Dirección e Informática, 403; lo mismo que la vista previa en trozos, un job
  `OfertasTiendaJobs.ReenviarTrozo` por trozo; de verdad con el interruptor apagado, 409); `POST api/OfertasTienda/Audiencia/Bloque?ensayo=true`
  {FechaHasta, Audiencia (1 por defecto)} (PermisoOfertas; la carga inicial autorizada por Manuel: generales no denegadas vigentes hoy que acaban
  justo ese día, productos y familias; ensayo dice cuántas y cuáles; de verdad UNA sentencia con Usuario y FechaModificación y la publicación de
  las que cambian; sin la columna, 503). Elegido endpoint con ensayo y no bloque en el script: así lo hace el repo (campañas en bloque, descuentos
  pactados) y Manuel ve la lista antes.
- Lecturas: las ofertas (unas 120 filas) y, en UNA consulta EF, los datos de la puerta de los productos de las que pueden ir activas
  (`FuenteOfertasTiendaSql.LeerProductos`). Medición nocturna «q».
- Lo que NO hace (corte 1): no republica una oferta de familia cuando cambia un producto (alta, baja, nulo) ni cuando cambia una denegación, ni
  lo que se toca desde Nesto viejo: para eso, el reenvío completo. La caducidad no se publica sola: la tienda tiene FechaHasta.
  ⚠️ Odoo lee el mismo topic y su `nesto_sync` lanza ValueError con una `Tabla` desconocida (reintentos y DLQ): antes de encender el interruptor,
  añadir «Ofertas» a `tablas_ignoradas` en `controllers.py` de odoo-custom-addons.
- Pedidos web (pendiente, en Nesto: `CanalesExternos/CanalExternoPedidosPrestashop.AnadirLineasAsync`): hoy todo `total_discounts` que no es cheque
  regalo ni cupón de Nesto se reparte como descuento de la tienda y solo valen 5/10/15 % exactos. Con el N+M la tienda mandará N+M unidades a precio
  normal y una `order_cart_rule` por unidad regalada con código `NM-{Id}-…`: hay que sacarlas de `total_discounts` como los cheques y cupones y
  partir la línea del producto (en una de familia, el de menor precio) en N cobradas y M de regalo al 100 %, que es lo que reconoce
  `ValidadorOfertasPermitidas`.
- Tests: `OfertasTiendaTests` (regla, mensaje y JSON, constructor, interruptor), `OfertasTiendaControllerTests` y los de audiencia en
  `OfertasPermitidasProductoControllerTests` y `OfertasPermitidasFamiliaControllerTests`.
