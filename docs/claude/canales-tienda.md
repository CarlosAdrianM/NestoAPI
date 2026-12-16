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
  Desde el 16/12/26 (Carlos) el «Para quién» va aparte (`OfertasPermitidas.Destinatarios`, sección «Ofertas solo para profesionales» de
  precios-campanas.md) y la audiencia es SIEMPRE 0 o igual a él: hacia la tienda NO cambia nada (el mensaje sigue llevando `Audiencia` 0/1/2).
  Los clientes nuevos mandan `Destinatarios` y `EnLaWeb`; los que mandan solo `Audiencia` siguen funcionando (1/2 pone el «Para quién»). El
  bloque `Audiencia/Bloque` con 1/2 pone también el «Para quién».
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
  Desde el 09/12/26 lo recoge el REPASO NOCTURNO (sección «Sincronización sin repetidos», abajo): manda lo que difiere de lo último enviado,
  también lo caducado y lo borrado fuera de la API.
  ⚠️ Odoo lee el mismo topic y su `nesto_sync` lanza ValueError con una `Tabla` desconocida (reintentos y DLQ): antes de encender el interruptor,
  añadir «Ofertas» a `tablas_ignoradas` en `controllers.py` de odoo-custom-addons.
- Pedidos web (pendiente, en Nesto: `CanalesExternos/CanalExternoPedidosPrestashop.AnadirLineasAsync`): hoy todo `total_discounts` que no es cheque
  regalo ni cupón de Nesto se reparte como descuento de la tienda y solo valen 5/10/15 % exactos. Con el N+M la tienda mandará N+M unidades a precio
  normal y una `order_cart_rule` por unidad regalada con código `NM-{Id}-…`: hay que sacarlas de `total_discounts` como los cheques y cupones y
  partir la línea del producto (en una de familia, el de menor precio) en N cobradas y M de regalo al 100 %, que es lo que reconoce
  `ValidadorOfertasPermitidas`.
- Tests: `OfertasTiendaTests` (regla, mensaje y JSON, constructor, interruptor), `OfertasTiendaControllerTests` y los de audiencia en
  `OfertasPermitidasProductoControllerTests` y `OfertasPermitidasFamiliaControllerTests`.

## Sincronización sin repetidos: no mandar a la tienda ni a Odoo lo que no ha cambiado (aprobado por Carlos el 09/12/26)
- Por qué: medido por los receptores (2-8/12/26), ~13.350 mensajes de Productos de ~5.400 productos; en la tienda el 85 % no cambiaba nada (2,2 s
  cada uno) y en Odoo solo 18 eran cambios reales. Encolan de más el nocturno de stocks (48 h), los disparadores de extracto y de líneas de pedido
  (con sus kits), la vigencia de campañas, el sentinel de precio, el outlet y varios endpoints; la cola agrupa por producto dentro de una pasada
  pero no recordaba lo último enviado. La tienda vio que entre dos mensajes «sin cambios» casi siempre difiere el `Usuario`.
- EL PUNTO ÚNICO de los mensajes de producto: `PublicadorProductosTienda` (`Infraestructure/Sincronizacion/ProductosPublicados/`), que implementa
  `IGestorProductos` (sin forzar) e `IPublicadorProductos.Publicar(dto, source, usuario, forzar)`. Construye el mensaje
  (`GestorProductos.ConstruirMensaje`), calcula la huella, decide y publica por el `GestorProductos` de siempre. Pasan por él: la cola
  (job `sincronizar-productos`), GET api/Productos/Sync, la ficha de la tienda (PUT/POST api/PrestashopProductos, en línea, y sus reintentos de
  Hangfire `ReintentoPublicacionTiendaJobsService`), GET api/Productos/Publicar/{id} y POST api/Productos/PublicarTodos. No queda ningún otro
  sitio que publique «Productos» (comprobado: solo `GestorProductos` construye ese mensaje y solo estos cuatro lo crean).
- LA HUELLA (`ReglaEnvioProducto.Huella`, núcleo común `HuellaMensajeSync`, como `CachePorHuellaPedido`): SHA-256 en hexadecimal (char(64)) del
  mensaje serializado con System.Text.Json (el mismo serializador del bus), SIN `Tabla`, `Source` ni `Usuario`. El mensaje no lleva fechas de
  modificación. Entra TODO lo demás, también el detalle de `Stocks` por almacén (stock, pendientes, disponible, montable y fecha estimada de
  recepción): la tienda usa el stock y Odoo puede usar el resto; solo se quita lo que es ruido. Un campo nuevo del mensaje entra solo (si se
  quedara fuera, un cambio real no llegaría). Listas: `Stocks` por almacén, `ProductosKit` y `ComponentesKit` por referencia, ordinal;
  `CategoriasSecundarias` NO se ordena (su orden es el de la pantalla, contrato #414).
- LA REGLA (pura) `ReglaEnvioProducto.Decidir`: forzado o marcado por Republicar → se manda (Forzado); sin huella → Nuevo; huella distinta →
  Cambio; idéntica pero con N días desde el último envío → RedSeguridad; si no → Identico (no se manda con la huella encendida). RED DE
  SEGURIDAD obligatoria (la piden la tienda y Odoo, que se autocorrigen con el repetido): 7 días; 3 si el producto está dado de baja (Estado < 0)
  o tiene stock (algún almacén con stock, disponible o montable, o disponible total): la tienda descuenta sola al vender y solo se corrige con
  nuestro mensaje, y un nulo con existencias solo se desactiva al llegarle el SIGUIENTE mensaje.
- INTERRUPTOR (ParametrosUsuario empresa 1 «(defecto)», caché 2 min, `InterruptorHuellaProductos`): `Tienda.HuellaProductos` = `Apagado`
  (como antes, sin calcular nada) | `Sombra` (SIN FILA: se manda TODO como antes, se apunta la huella y se cuenta lo que se habría ahorrado) |
  `Encendido` (lo idéntico no se manda); lo que no se entienda, Sombra. `Tienda.HuellaProductos.DiasRed` (7) y
  `Tienda.HuellaProductos.DiasRedBajaOStock` (3), enteros ≥ 1.
- En sombra un idéntico sale y se apunta, pero NO reinicia la red de seguridad (`FechaEnvio` solo cambia si la regla lo mandaba): así la
  sombra cuenta lo mismo que contaría encendida. Encendido, un idéntico no se manda NI se escribe nada (solo el contador en memoria).
- La huella SOLO se guarda si la publicación fue bien (si Pub/Sub falla, lanza como siempre: la pasada lo deja pendiente o el reintento de la
  ficha lo vuelve a intentar). Si la BD de la huella falla al leer, se manda sin mirarla (nunca se pierde un mensaje por la huella); si falla al
  guardar, ELMAH (con freno de 10 min) y sigue.
- A DEMANDA = FORZADO (se manda sí o sí y actualiza la huella): Publicar/{id}, PublicarTodos, la ficha de la tienda (PrestashopProductos: guardar
  es «mándalo»; y el aviso de «vuelva a guardar la ficha» tras agotar los reintentos sigue valiendo) y sus reintentos. POST api/Productos/Republicar
  (el que usa Odoo para vaciar su DLQ, odoo-custom-addons#23) marca `ForzarEnvio = 1` en la fila de cada producto ANTES de encolar; la pasada
  lo manda aunque sea idéntico y quita la marca. La cola normal (triggers, nocturnos, campañas…) no fuerza.
- PrestashopProductos sigue publicando EN LÍNEA (no por la cola): pasar por la cola con una pasada inmediata habría cambiado su comportamiento
  ante fallos de Pub/Sub (hoy: 200 con aviso «La tienda se actualizará en unos minutos» y reintentos 2-4-8-16 min con correo a Tienda online)
  y la pasada tiene candado (si el job está en marcha no se puede lanzar otra). Pasa por el punto único con la huella, forzado.
- GET api/Productos/Sync usa ahora el MISMO candado que el job (`SincronizacionJobsService.IntentarConCandadoDeProductos`, «sincronizar-productos»):
  si el job está en marcha, 409 «La pasada de sincronización de productos ya está en marcha…» y no procesa nada (antes podía publicar dos veces
  las mismas filas). No lo llama nadie de Nesto, NestoApp ni Odoo.
- Contador barato por día: en memoria (`ContadorEnviosProductos`, por fecha + Source + motivo, enviados y omitidos) y volcado a
  `dbo.ProductosPublicadosResumen` cada 200 mensajes, cada 10 minutos y al final de cada pasada de la cola (si el proceso se recicla se pierde lo
  no volcado: unos minutos). Nada de una fila por producto en ELMAH ni en Modificaciones. Ojo: la cola publica siempre con Source «Nesto viejo»,
  así que el desglose por Source separa cola / ficha («Nesto») / «Test manual» / «PublicarTodos», no qué encoló cada producto.
- `GET api/ProductosPublicados/Resumen?desde=&hasta=` (Dirección e Informática, 403; sin fechas los últimos 14 días, como mucho 120): Modo, días de
  la red, HayTablas, y por día Mensajes, Enviados, Omitidos, Identicos (lo que la huella ahorra o, en sombra, habría ahorrado), RedSeguridad,
  Forzados, Cambios, Nuevos, PorcentajeIdenticos y PorSource; suma lo aún no volcado (SinVolcar).
- Tablas (fuera del EDMX; `Scripts/Sync_ProductosPublicados.sql`, idempotente, como sa, SIN LANZAR; crea la fila del interruptor con `Sombra`):
  `dbo.ProductosPublicados` (PK Empresa + Producto; Huella, FechaEnvio, FechaUltimoCambio, FechaUltimoMensaje, Mensajes, ForzarEnvio, UltimoMotivo,
  UltimoSource), `dbo.ProductosPublicadosResumen` (PK Fecha + Source + Motivo; Enviados, Omitidos) y `dbo.OfertasTiendaEnviadas`. Sin ellas todo
  funciona como antes (se mira cada 5 minutos si ya existen). Escrituras con UPDLOCK + HOLDLOCK en una transacción (sin carreras), fechas por
  parámetro.
- No cambia: el contrato de los mensajes, los disparadores de la BD ni las ventanas de los jobs nocturnos (con la huella dejan de hacer ruido).
- OFERTAS (#877), el mismo patrón: `EnviadorOfertasTienda` (`OfertasTienda/OfertasTiendaEnviadas.cs`) es el punto único de los mensajes
  «Ofertas»: publica y, si fue bien, apunta en `dbo.OfertasTiendaEnviadas` (Empresa, Tipo, Id, Estado, Huella, FechaEnvio). Huella sin `Tabla`,
  `Source`, `Usuario` ni `FechaModificacion` (en una borrada vale «ahora»), con `Productos` ordenados. La publicación tras guardar y el reenvío
  completo (a demanda) mandan siempre y apuntan. Job `ofertas-tienda-repaso` (todas las noches a la 1:15, tras `vigencia-campanas`): APAGADO
  mientras `Tienda.PublicarOfertas` lo esté y sin la tabla no hace nada; calcula la vista previa y manda SOLO lo que difiere de lo último
  enviado (o no se ha enviado nunca) y «retirada» a toda oferta que conste activa en la tabla y ya no salga (borrada o con audiencia 0 fuera de
  la API: el reenvío completo no sabía retirarlas). LA REGLA (pura) `ReglaRepasoOfertasTienda.QueMandar`. No hay reenvío completo cada noche
  (decisión de Carlos): el manual se queda para la carga inicial. `GET api/OfertasTienda/Repaso` ([Authorize], solo lectura, también apagado): lo
  que mandaría hoy el repaso, con su motivo.
- Medición nocturna «s» (huella de un producto y resumen de 30 días) y «s1» (ofertas enviadas).
- Tests: `ProductosPublicadosTests` (huella, regla, configuración, punto único en los tres modos, forzado, fallos, volcado, resumen y su GET,
  Republicar y el candado de Sync) y `OfertasTiendaEnviadasTests` (huella, repaso, enviador y GET de repaso).
- Para encender: lanzar el script, dejar unos días en sombra mirando el Resumen (Identicos / PorcentajeIdenticos) y `UPDATE ... Valor = 'Encendido'`
  (sección 5 del script). Antes de encender las ofertas, sigue haciendo falta que Odoo ignore la tabla «Ofertas».
