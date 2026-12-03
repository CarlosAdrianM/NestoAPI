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
