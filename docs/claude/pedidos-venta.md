# Pedidos de venta

Documentación de NestoAPI para Claude, por temas (el índice está en `CLAUDE.md`). Guardar, validar, autorizar, modos de servicio, picking y faltas, pago a plazos.
Lo nuevo de este tema se apunta aquí, en su sección o en una nueva; en `CLAUDE.md` solo se toca su línea del índice.

### Nota de entrega (solo cabecera) y borrar un pedido
- **Nota de entrega: cambios solo de cabecera (novedad 1365, 19/11/26)**: el PUT de una nota ya no da «No se puede ampliar una nota de entrega»
  si solo toca la cabecera («Recoger producto», aviso con importe, comentarios…): regla pura `PedidosVentaController.EsCambioSoloCabeceraEnNotaEntrega`
  (ni cliente, contacto, IVA ni DescuentoPP; ni líneas nuevas o que faltan; ni producto, texto, precio, cantidad, descuentos o fecha; fecha default y
  almacén vacío no cuentan). También en una nota ya procesada (líneas -2) sin nada facturado (`PuedeModificarsePedido`).
- **Borrar un pedido (Novedades 1283, Carlos 20/11/26: «nada puede desaparecer mientras haya mercancía o dinero en marcha»; sin excepciones por grupo)**:
  `DELETE api/PedidosVenta` comprueba ANTES de tocar nada LA REGLA (pura) `ReglaBorrarPedidoVenta.MotivoNoSePuedeBorrar`: líneas con picking, en albarán o
  factura o procesadas (-2), envíos en curso o más (las etiquetas pendientes se siguen borrando), CUALQUIER fila de prepago o lo cobrado con enlaces (`LectorEnlacesPagoPedido`).
  409 `PEDIDO_NO_SE_PUEDE_BORRAR` con todos los motivos en una frase y qué hacer; si no se puede leer (`LectorBorrarPedidoVentaSql`, una consulta + enlaces), 503 y nada
  borrado. Va ANTES del 409 de las inscripciones (#732). Los borrados internos (anular recogida #855, traspaso entre empresas) no pasan por aquí.
- **Enlace de pago cobrado o pendiente (Carlos 14/12/26)**: la misma regla impide borrar (y, por el 409 `PEDIDO_SIN_LINEAS` del PUT, dejar
  sin líneas) un pedido con un enlace «Autorizado» («tiene un cobro por enlace de pago de X €. Devuélvalo o páselo a otro pedido antes.»; antes
  «X € cobrados con un enlace de pago») o «Pendiente» («tiene un enlace de pago pendiente de X €. Anúlelo antes.»), de la misma lectura de
  enlaces; `details` añade `enlacesPendientes` e `importeEnlacesPendientes`. Casos y los demás cierres: docs/claude/prepagos.md, «Cobro de un
  enlace en un pedido vacío: cómo se cierra».
- **Prepagos que suman 0 tampoco (decisión de Carlos, 02/12/26)**: antes miraba la SUMA y con +50 y −50 dejaba borrar, perdiendo las dos filas. Ahora
  cualquier fila de `Prepagos` impide borrar: mismo 409 `PEDIDO_NO_SE_PUEDE_BORRAR` (`details` lleva además `numeroPrepagos`). Textos: uno con importe,
  «tiene un prepago de 84,80 €. Devuélvalo o páselo a otro pedido antes.»; varios, «tiene 3 cobros apuntados (prepagos) que suman 30,00 €. Devuélvalo…»;
  si suman 0, «tiene 2 cobros apuntados (prepagos) que suman 0,00 €. Aunque se compensen, son la constancia de lo cobrado y lo devuelto y no se borran con
  el pedido.». Test de regresión `ReglaBorrarPedidoVentaTests.PrepagosQueSumanCero_NoSePuedeBorrar`.

### Pedir autorización de un pedido que no pasa la validación (Novedades 1258, 20/11/26; Nesto gemelo)
- LA REGLA de quién puede «crearlo de todos modos» = quién puede AUTORIZAR el de otro: `ReglaOmitirValidacionPedido` (`Infraestructure/PedidosVenta/
  Autorizaciones/`), sacada tal cual del POST de PedidosVenta (que ya la usa): Dirección, Almacén o ParametrosUsuario `PermitirCrearPedidoConErroresValidacion`;
  Tiendas si TODAS las líneas son de su `AlmacénPedidoVta`; y el `PermisoNecesario` de la denegación (#501) si lo pide. Los parámetros se leen solo si hace
  falta (la fila «(defecto)» crea la del usuario). El PUT y `UsuarioPuedeOmitirValidacion` siguen con su copia de siempre (el PUT, desde el 17/12/26, con
  los parámetros de `UsuarioPermisosValidacion` al aplicar cambios autorizados).
- `dbo.PedidosAutorizacionesSolicitadas` (fuera del EDMX, `Scripts/PedidosAutorizacionesSolicitadas.sql`; sin ella los seis endpoints dan 503): PedidoJson
  (el DTO tal como se iba a guardar; `RecogeEnTienda` se guarda como lo mandó el cliente, no calculado), Motivos (JSON {Motivos, Errores}), Estado
  Pendiente/Autorizada/Denegada/Anulada (CHECK) y, además del contrato, Huella, PermisoNecesario, Importe, NumeroLineas, Vendedor y Almacenes.
- `PedidosVentaAutorizacionesController`: `POST api/PedidosVenta/Autorizaciones` {Pedido, Comentario?} (la API VUELVE a validar con `GestorPrecios.EsPedidoValido`:
  si pasa, 400 «no necesita autorización»; Pendiente idéntica del mismo solicitante —`ReglasAutorizacionPedido.Huella`: cliente, contacto y líneas sin
  orden— en 24 h → 409 {Message, Codigo YA_SOLICITADA, Id}) → 201 {Id, Estado, Motivos, Errores, Destinatarios}; `GET …?pendientes=true&mias=false` (30 días las resueltas; las Pendientes, siempre, Nesto#657;
  ve las suyas y las que LA REGLA le deja autorizar), `GET …/{id}` (+ Pedido; 403), `POST …/{id}/Autorizar` {Comentario?}, `POST …/{id}/Denegar` {Motivo 1..500},
  `DELETE …/{id}` (solo quien la pidió). 409 si ya no está Pendiente.
- **`PuedeAutorizar` y `PuedeAnular` (NestoAPI#909, para NestoApp#294, 26/11/26)**: aditivos en cada `AutorizacionPedidoDTO` de los dos GET, para QUIEN
  PREGUNTA (`ServicioAutorizacionesPedido.ConPermisos`): `PuedeAutorizar` = Pendiente + no es suya + LA REGLA de Autorizar/Denegar
  (`PuedeAutorizar` → `ReglaOmitirValidacionPedido.PuedeOmitir`, con Almacenes y PermisoNecesario guardados en la fila); `PuedeAnular` = suya y Pendiente.
  Los parámetros del usuario se leen una vez por petición (lector memorizado), nunca por fila; en las suyas o las resueltas ni se miran.
- Autorizar: bloqueo `sp_getapplock` de sesión `PedidoAutorizacion:{id}` (otro a la vez → 409), y el pedido se crea por `PedidosVentaController.PostPedidoVenta`
  (el MISMO camino, con el principal de quien autoriza) con Usuario = solicitante y `CreadoSinPasarValidacion`; `PedidosVentaController.UsuarioPermisosValidacion`
  = quien autoriza (sus parámetros, no los del solicitante). Si el alta falla, su respuesta tal cual y la solicitud sigue Pendiente. Rastro en Modificaciones
  (Tabla `PedidoAutorizado`).
- Avisos (`AvisosAutorizacionPedido`, nunca rompen): campana de Nesto NO urgente `AutorizacionPedidoPedida` {tipo, id, referencia, empresa, cliente, contacto} a los
  que pueden autorizar (`ReglasAutorizacionPedido.Destinatarios`: grupos del dominio + filas PROPIAS de ParametrosUsuario, sin «(defecto)» ni el solicitante);
  al resolver, `AutorizacionPedidoResuelta` {…, estado, pedido} al solicitante (campana) y push de NestoApp al vendedor del pedido, y `notificacionResuelta`
  (Tipo `AutorizacionPedidoPedida`, Referencia = Id) a los demás; al anular, solo `notificacionResuelta`.
  Push de NestoApp también a quien la pidió (Carlos 26/11/26) si tiene dispositivo de NestoApp y no es el vendedor del pedido (LA REGLA
  `ReglaPushAutorizacionResuelta.PushAlSolicitante`: ninguno de sus dispositivos es del vendedor; si alguno lo es, es la misma persona y no se duplica). La campana no cambia.

### Autorizaciones que no se quedan olvidadas (Nesto#657, sugerencia 1523, Carlos 01/12/26)
- Caso: desde el 23/11, 11 autorizadas en 35 min de media, una denegada a las 46 h y una Pendiente del viernes 27/11 sin resolver; solo se avisaba al pedirla.
- **Recordatorio**: job Hangfire `autorizaciones-pedido-pendientes` (`RecordatorioAutorizacionesPedidoJobsService`, L-V a las 9:20, nada en festivos de
  Algete por `JobsFestivos.SaltarSiFestivo`) → `ServicioAutorizacionesPedido.RecordarPendientes`. LA REGLA (pura) `ReglaRecordatorioAutorizacionPedido.ARecordar`:
  Pendiente desde hace MÁS DE UN DÍA LABORABLE (`JobsFestivos.MasDeUnDiaLaborable`, la misma hora del siguiente laborable; sacada de las consultas de
  reembolso #734, que ahora la llaman) y no recordada ese día. Campana NO urgente (`IAvisosAutorizacionPedido.Campana`) a los MISMOS destinatarios del aviso
  inicial (`IDestinatariosAutorizacionPedido.Leer`: Dirección, Almacén, Tiendas de ese almacén y filas propias de ParametrosUsuario, sin el solicitante) con el
  tipo del aviso inicial (`AutorizacionPedidoPedida` + Datos["recordatorio"]="1": abre la ventana en la solicitud): «Lleva pendiente de autorizar desde el viernes
  27/11 el pedido del cliente 32690 (256,28 €), que pidió DLopez.» (el usuario sin dominio: la API no tiene el nombre completo); y a quien la pidió
  (`ReglasAutorizacionPedido.UsuarioDeNesto`: con dominio; un correo no) «Su pedido … lleva pendiente de autorizar desde …». Sin nadie que pueda autorizarla:
  ELMAH y al solicitante «avise a Dirección». Sin pendientes, nada. Rastro y «no repetir»: `dbo.Modificaciones` Tabla `PedidoAutorizacionRecordada`,
  Anterior = «Solicitud {id} {yyyy-MM-dd}» (`RepositorioAutorizacionesPedido.RastrosDesde`); sin columna nueva ni script.
- **Las pendientes no caducan en el listado**: `SQL_LISTADO` = `(Estado = 'Pendiente' OR FechaSolicitud >= hoy − 30)`; con `pendientes=true`, todas las
  pendientes sin límite (`ReglasAutorizacionPedido.EntraEnListado`, la misma regla en C#). Las resueltas, sus 30 días de siempre.
- **Al resolverse se enteran los demás**: al autorizar, denegar o anular, además de `notificacionResuelta` (SignalR), `Campana` con tipo NUEVO
  `AutorizacionPedidoCerrada` (Datos id, empresa, cliente, estado y, si se autorizó, pedido: la campana de Nesto lo abre como cualquier aviso de un pedido) a
  `ReglasAutorizacionPedido.DemasAlResolver` (destinatarios del aviso inicial sin quien la resuelve ni el solicitante): «El pedido del cliente X que pedía
  autorización ya lo ha autorizado Y: es el pedido N.» / «… ya lo ha denegado Y.» / «… ya no hace falta: lo ha anulado Y, que lo pidió.». Al guardarse
  en el buzón, sus Nesto reciben `hayNotificacionesNuevas` y el aviso de la lista de pedidos (Nesto#657) se vuelve a leer.

### Petición de autorización duplicada: aviso al autorizar (incidencia 1556, 02/12/26)
- Caso: DLopez pidió autorización a las 12:49 (petición 9, 256,28 €, 17 líneas) y a las 12:51 otra vez con dos descuentos cambiados (petición 10,
  253,41 €, mismas 17 referencias y cantidades). Se autorizó la 10 (pedido creado) y la 9 se quedó pendiente; como las pendientes ya no caducan
  (Nesto#657), volvió a salir cinco días después. Falló por el modo de servicio; si no, el pedido habría salido DOS veces.
- LA REGLA (pura) `ReglaAutorizacionDuplicada` (`Infraestructure/PedidosVenta/Autorizaciones/`): una PENDIENTE es «posible duplicada» de otra del
  mismo empresa + cliente + contacto + solicitante (`EsDe`, con o sin dominio), pedida a `VENTANA` (24 h) o menos antes o después, que está AUTORIZADA
  con `PedidoCreado`, y cuyas líneas de producto (tipo 1, agrupadas por producto sumando cantidades; las cuentas contables, como los portes, no
  cuentan) coinciden en producto Y cantidad en al menos `COINCIDENCIA_MINIMA` (80 %: productos iguales / productos distintos de la que más tenga).
  Precios y descuentos no cuentan (es lo que se cambia al reintentar). Varias: la más cercana en el tiempo.
- Lectura: `RepositorioAutorizacionesPedido.ParejasPosiblesDuplicadas(idPendiente?)` (`SQL_PAREJAS_DUPLICADAS`): UNA consulta con las parejas
  Pendiente ↔ Autorizada con pedido del mismo cliente, contacto y solicitante en la ventana, y sus filas CON el JSON (lo normal: ninguna). El listado
  la hace UNA vez si hay alguna pendiente (nunca por fila); el detalle y Autorizar, con el id. Si falla: ELMAH y sin aviso (no rompe el listado).
  Medida en la nocturna (`MedicionConsultas`, «i.»).
- Contrato (aditivo en `AutorizacionPedidoDTO`, listado y detalle, solo en las Pendientes): `PosibleDuplicadaDe` {Id, FechaSolicitud, PedidoCreado,
  Importe} y `TextoPosibleDuplicada` «Parece la misma petición que la de las 12:51, que ya se autorizó y es el pedido 931878. Si la autoriza, saldrá
  el pedido dos veces.» (otro día: «… que la del 27/11 a las 12:51, …»); null si no.
- `POST …/{id}/Autorizar` {Comentario?, `ConfirmarDuplicada`?}: si es posible duplicada y no trae `ConfirmarDuplicada = true`, 409
  {Message: el texto, Codigo `AUTORIZACION_POSIBLE_DUPLICADA`, PosibleDuplicadaDe} y NO crea nada (se mira con el bloqueo cogido, justo antes del
  alta). Con la confirmación, como siempre (ni se consulta). Nesto 1.10.71.0 y NestoApp no mandan el campo: reciben el 409 y enseñan su «Message»
  como error (`ErroresApiReparto.MensajeDelCuerpo` en Nesto), que se lee tal cual; para autorizarla de verdad hará falta la pantalla nueva que
  pregunte y mande la confirmación. Tests: `AutorizacionDuplicadaTests` (regresión `CasoReal1556_LaPeticion9EsDuplicadaDeLa10`).

### Pedir autorización de cambios en un pedido que ya existe (Carlos 17/12/26)
Antes solo se podía pedir al CREAR; al modificar (detalle, «Modificar con plantilla», ampliar desde la plantilla) el PUT rechazaba y nada más.
- **Pedirla**: el mismo `POST api/PedidosVenta/Autorizaciones` con `Pedido.numero` > 0 (el cuerpo del PUT, con su `Version` #873 si la trae) o, al ampliar,
  `Pedido.numero` = 0 + `AmpliarPedido` = N aditivo (la API compone el pedido N con lo añadido con las MISMAS piezas de `UnirPedidos`:
  `AmpliacionAutorizacion.Componer`). Se valida como el PUT (fecha del pedido guardado); la `Version` que se guarda es la del cliente o, sin ella, la de ese
  momento. 409 `AUTORIZACION_PEDIDO_CAMBIADO` si ya no es la misma o está en preparación, servido o borrado; 400 si es de otro cliente o con
  `AmpliacionEnPreparacion`; PermisosModificar para quien la pide. Las preguntas del PUT (fecha lejana, repetidos, sin líneas, resto al contado…) se
  contestan ANTES (el PUT las hace antes de validar) y viajan en el DTO guardado.
- Dos columnas fuera del EDMX: `PedidoExistente` y `VersionPedido` (`Scripts/PedidosAutorizacionesSolicitadas_Modificar.sql`, SIN LANZAR). Sin ellas se
  leen NULL (crear sigue igual) y pedir cambios da 503 (`ColumnasModificacionExisten`, mirado cada 5 min).
- **Mientras está pendiente** el pedido no se bloquea. Pedir otra vez cambios en el mismo pedido ANULA las pendientes del mismo solicitante («Sustituida por
  la solicitud N»; `Sustituye` en el 201, `ReglaSustitucionAutorizacionPedido`); las de otra persona se quedan con `TextoOtraPendienteMismoPedido` en la
  lista. La huella lleva el número y la detección de duplicadas (incidencia 1556) no mira las de cambios (no crean pedido).
- **Autorizarla**: exige `ConfirmarModificacion = true` (aditivo): sin él, 409 `AUTORIZACION_ES_MODIFICACION` («Esta solicitud son cambios en el pedido N, que ya existe, no un pedido nuevo…») para que un
  Nesto o NestoApp de antes no lo autorice como si fuera un pedido nuevo. Con el bloqueo cogido, LA REGLA `ReglaModificacionAutorizable` otra vez (Version
  guardada = la de ahora, sin picking en lo vivo, no servido ni borrado) y, si cambió, 409 «El pedido N ha cambiado desde que se pidió: pida que lo vuelva a
  solicitar.» y sigue Pendiente (se puede denegar). Si no, EL PUT de siempre (`ModificarPedidoPorElPutDeSiempre`: principal de quien autoriza,
  `UsuarioPermisosValidacion`, Usuario = solicitante, `CreadoSinPasarValidacion`); lo que diga el PUT si no guarda, tal cual y sigue Pendiente. El PUT ahora
  mira los parámetros de omitir validación de `UsuarioPermisosValidacion ?? pedido.Usuario` (null salvo aquí: igual que antes).
- DTO aditivo: `PedidoExistente`, `EsModificacion`, `TextoPedidoExistente` («Cambios en el pedido N»); en el detalle de una pendiente, `Cambios` (añadidas,
  quitadas y cambiadas por Nº de orden con cantidad, precio y descuento; `ReglaCambiosModificacionPedido`) y `TextoNoAplicable`. Campana, push,
  recordatorios y el aviso a los demás hablan de «cambios en el pedido N»; `EraModificacion` en la respuesta de autorizar.
- Tests: `AutorizacionesModificacionPedidoTests`.

### Autorizar cambios en un pedido que ha cambiado desde que se pidió: fusión (sugerencia 1775, 28/12/26)
- Caso: a la vendedora le liberaron el pedido 933632 (un cambio de cabecera que no toca líneas) 40 minutos después de pedir la autorización, y al
  autorizar salía siempre «ha cambiado desde que se pidió». **Decisión de Carlos (23/12/26)**: fundir los dos cambios guardando el pedido «de antes».
- **Guardar el «antes»**: columna `PedidoAntes nvarchar(max) NULL` en `dbo.PedidosAutorizacionesSolicitadas`, fuera del EDMX
  (`Scripts/PedidosAutorizacionesSolicitadas_PedidoAntes.sql`, **SIN LANZAR**, idempotente, después de `…_Modificar.sql`). Al pedir cambios se guarda el pedido
  leído en ese momento (el mismo que ya se lee, antes de componer una ampliación). **Sin la columna** (`ColumnaPedidoAntesExiste`, cada 5 min) o en
  solicitudes de antes (NULL), todo como hasta ahora: 409. Solo se lee al abrir o resolver una; en los listados, null.
- **LA REGLA**, pura: `ReglaFusionModificacionPedido.Fusionar(antes, solicitado, ahora, versionAhora)`. Parte de lo solicitado y solo pone lo de ahora donde
  OTROS han cambiado algo; el fusionado lleva la Version de ahora. Los textos se comparan sin relleno y vacío = null.
  - **No se puede** si otros han cambiado empresa, cliente, contacto o si es nota de entrega; han añadido o quitado líneas (también unos portes); o han
    cambiado el contenido COMERCIAL de alguna, aunque la solicitud no la toque: tipo de línea, producto, cantidad, precio, los tres descuentos, aplicar
    descuento, oferta, IVA, almacén y estado (presupuesto / viva / servida; de pendiente a en curso no cuenta).
  - Lo no comercial de la línea (fecha de entrega, texto) y la cabecera, campo a campo: solo otro → lo de ahora; solo la solicitud → lo suyo; los dos al
    mismo valor → ese; a valores distintos → no se puede. Lo que lleva el servidor en la línea (visto bueno, recoger, picking, delegación, forma de venta…),
    lo de ahora. Una línea que la solicitud quita, quitada.
  - De dos en dos: modo de servicio y servir junto; modo de facturación y mantener junto; ruta y «Recoge en tienda» (al tomar la ruta de ahora va a null: un
    «no» leído antes la desharía en el PUT). El null de un cliente en los modos es «no lo toco», como en el PUT.
  - Prepagos, efectos y vendedor por grupo, cada colección entera: si la han tocado otros y la solicitud, no se puede.
  - Una solicitud SIN Version (NestoApp) no quita prepagos al no traerlos; como el fusionado sí la lleva, la regla le añade los que faltan.
  - Cada propiedad de `PedidoVentaDTO` y `LineaPedidoVentaDTO` está en una lista de la regla: `Fusion_CadaPropiedadDeLosDTOEstaDecidida` falla si se añade
    una sin decidirla.
- **Dónde engancha**: `ServicioAutorizacionesPedido.SePuedeAplicar`, al autorizar (bloqueo cogido) y en el detalle. Solo con
  `ReglaModificacionAutorizable.Causa` = `HaCambiado`: no existe, servido, en preparación o versión ilegible siguen igual. Si se puede, EL PUT de siempre con
  el fusionado (que valida lo suyo); si no, 409 `AUTORIZACION_PEDIDO_CAMBIADO` diciendo qué ha cambiado y sigue Pendiente.
- Aditivo: `Fusionada` y `CambiosDeOtros` («Cabecera: …», «Línea N: …») al autorizar; en el detalle de una pendiente, `TextoFusion` («El pedido ha cambiado
  desde que se pidió (…), pero no afecta a lo solicitado: se puede autorizar.») con `TextoNoAplicable` null. Rastro en `dbo.Modificaciones` (Tabla
  «PedidoAutorizacionFusionada»), después de guardar y sin que un fallo lo impida.
- Nesto lo enseña en el detalle y al autorizar. NestoApp no cambia: el mismo POST ya funde.
- Tests: `FusionModificacionPedidoTests`.

### Recoge en tienda (NestoAPI#571, cortes 1 y 2, 11/11/26)
- Sin columna: la ruta es la verdad. `TiendasRecogida.EsRutaDeRecogida` (AM, ALC, REI). `PedidoVentaDTO.RecogeEnTienda` (bool?): al leer,
  siempre calculado de la ruta; al escribir, null = no tocar (Nesto y apps viejas), y el POST/PUT lo traducen a ruta con las reglas puras
  de `Infraestructure/PedidosVenta/RecogeEnTienda.cs` (ALG→AM, ALC→ALC, REI→REI; false en ALC/REI → 400; el PUT compara con la ruta
  GUARDADA; bloqueo = `CambioAlmacenPedido.Motivo`; al desmarcar vuelve la ruta de la ficha, `RutaQueVale.Leer`).
- `GestorPortes.CalcularPortes`: ruta de recogida (o `PedidoPortesInput.RecogeEnTienda` = true, la plantilla de NestoApp) → ni portes NI
  comisión contra reembolso. Las demás rutas sin portes siguen llevando comisión. Pendientes: picking de recogidas de ALG e impresión en AM.

### Versión del pedido y 409 al guardar con copia vieja (NestoAPI#873, gemela Nesto#642, 17/11/26)
- Caso 929555: un PUT con una copia de antes del prepago («Prepagos: []») lo borró. `PedidoVentaDTO.Version` (opaca): LA REGLA pura
  `VersionPedidoVenta.Calcular` sobre UNA consulta (`LectorVersionPedidoSql`, sin NOLOCK): RowVersion de la cabecera, nº y MAX(RowVersion)
  de las líneas, y nº/suma de Id/CHECKSUM de prepagos y efectos (cambia con cualquier guardado, lo haga quien lo haga). La rellenan
  GET pedido (leída ANTES que el pedido: de más, nunca de menos), POST y la respuesta del PUT (`RespuestaModificacionPedidoDTO.Version`,
  ahora casi siempre 200). `GET api/PedidosVenta/{empresa}/{numero}/Version` → { Version, Usuario, Fecha } (sin leer el pedido).
- PUT con Version distinta → 409 `PEDIDO_CAMBIADO` { error: { code, message, details: { Version, Usuario, Fecha } }, Message } ANTES de tocar
  nada («El pedido 929555 lo ha modificado Aida a las 15:14 desde que usted lo abrió. Recárguelo y vuelva a hacer los cambios.»; quién y
  cuándo = lo más reciente de cabecera/líneas/prepagos/efectos). Sin Version (NestoApp, TNV, Nesto viejo, CambiarCliente, UnirPedidos), como antes.
- Prepagos (`AplicarPrepagosAlModificar`): los que no trae el PUT SOLO se quitan con la Version comprobada (`PuedeQuitarPrepagosQueNoVienen`);
  sin ella se conservan, aviso `PrepagoConservado` (respuesta y correo) y ELMAH. Añadir/actualizar por concepto, como siempre.
- `?devolverPedido=true` (opcional, por tamaño) en PUT y POST: la respuesta trae además el pedido tal como ha quedado (el del GET, con
  los Nº de orden de las líneas nuevas) y su Version, leídos de forma coherente (`LeerPedidoConVersionCoherente`: versión, pedido,
  versión; si cambia mientras, repite 3 veces; si no, null). PUT → `RespuestaModificacionPedidoDTO.Pedido`; POST → `PedidoGuardado` del
  cuerpo. Nulos no viajan. Nesto lo adopta como foto para «Recargar conservando mis cambios» (Nesto#642); NestoApp#285.
- SignalR: `pedidoCambiado` {Empresa, Pedido, Usuario, Fecha, Version} al grupo `Pedido:{empresa}:{numero}` del **AlmacenHub** (donde Nesto ya
  entra/sale con Entrar/Salir), a todos (Nesto ignora el suyo por la Version), solo si alguien lo tiene abierto, en segundo plano
  (`AvisoPedidoCambiado`, nunca lanza): PUT, POST, cobro de la app (`ServicioPagos`) y pago a plazos (`RepositorioPagoAPlazos`).
- **Lo que ha cambiado es el picking (Carlos 26/11/26)**: sacar el picking cambia la RowVersion de las líneas (y la Version) pero no Usuario ni
  Fecha, y Nesto decía «Carlos ha modificado este pedido a las 10:58» cuando fue Almacén. Aditivos, en la MISMA consulta (`LectorVersionPedidoSql`):
  `Pickings` (números ≠ 0 de las líneas, ordenados, sin repetir; FOR XML PATH, sin STRING_AGG) y `HuellaContenido` (`VersionPedidoVenta.HuellaContenido`,
  32 hex): cabecera sin nada del picking ni quién/cuándo (cliente, contacto, fecha, forma y plazos de pago, primer vencimiento, IVA, vendedor,
  comentarios, comentario de picking, avisar con importe, periodo, ruta, CCC, contacto de cobro, nota de entrega, mantener/servir junto, modo de
  servicio, su pedido, no cobrar comisión), líneas por Nº de orden (tipo, producto, cantidad, precio, descuentos, aplicar dto, texto, fecha de
  entrega, almacén, IVA y estado solo si ya está servida: -1→1 no cuenta), prepagos y efectos. Van en `GET …/Version` ({Version, Usuario, Fecha,
  Pickings, HuellaContenido}), en `details` del 409 `PEDIDO_CAMBIADO` y en `pedidoCambiado` (más `Motivo`). La regla del 409 NO cambia (Version).
  Punto único del picking: `GestorPicking` (al terminar de asignar, cada pedido que coge picking; `Usuario` = quien llama a api/Picking, sin él
  «Almacén») y `ServicioQuitarPicking` (Quitado) → `AvisoPedidoCambiado.PorPicking` con `Motivo` «PickingSacado» / «PickingQuitado»: solo si alguien
  tiene el pedido abierto (sin leer nada si no), en segundo plano, nunca lanza. Nesto: si llega una Version nueva y `HuellaContenido` es la que
  tenía, no es una modificación: con `Motivo` «PickingSacado», «{Usuario} ha sacado el picking {Pickings nuevos} de este pedido. Recárguelo antes
  de guardar.» («PickingQuitado»: «… ha quitado el picking …»); sin `Motivo` (p. ej. lo vio por GET Version), comparar `Pickings` con los que tenía.
- **Solo se nombra a alguien si su cambio es posterior a lo que cargó la pantalla (Carlos 04/12/26)**: «cuando he salido de la reunión ponía
  "Carlos ha modificado este pedido"… yo no he modificado nada». La Version cambia con cualquier escritura; Usuario y Fecha solo con las que los
  ponen, así que la API daba el último cambio CON NOMBRE aunque ya estuviera en lo que tenía la pantalla. Lo de Nesto#658 lo comparaba con el
  reloj del PC (30 s). Ahora, aditivo: `PedidoVentaDTO.UltimaModificacion` (la Fecha de `VersionPedidoVenta.UltimaModificacion` de los MISMOS datos
  que la Version, hora del servidor) en el GET del pedido, en el pedido devuelto por `LeerPedidoConVersionCoherente`, en el cuerpo del POST y en
  `RespuestaModificacionPedidoDTO.UltimaModificacion` del PUT. El cliente la devuelve en el PUT y el 409 pasa por
  `VersionPedidoVenta.SoloSiEsPosterior` (margen `SEGUNDOS_MARGEN_AUTORIA` = 1 s): si el último con nombre no es posterior, Usuario y Fecha van
  null y el mensaje es el «sin saber quién» («El pedido N ha cambiado desde que usted lo abrió…»). Sin `UltimaModificacion` (cliente viejo), como
  antes. `GET …/Version` NO cambia (Usuario/Fecha en bruto): Nesto compara él (`AutoriaYaEnLaVersion` con `pedido.Model.UltimaModificacion`, antes
  que el reloj del PC, que queda de respaldo), la pone al día al adoptar una Version (`ConVersionAlDiaAsync`) y tras el PUT/POST. La banda «sin
  autor» ya no lleva el nombre del último con nombre (se leía como «ha sido él»). Al propio usuario nunca «Carlos ha modificado»: si el cambio
  con nombre posterior es suyo, «Usted mismo ha modificado este pedido a las HH:mm desde otra ventana o con otra acción. Recárguelo antes de
  guardar.». Los avisos por SignalR (`AvisoPedidoCambiado.EnSegundoPlano`, `PorPicking`) siguen con su nombre: lo saben de verdad.
  Escrituras que cambian la Version SIN poner Usuario/Fecha (vistas en el código, sin mirar la BD): `PersistenciaMovimientoLineasSql` (Agrupada y
  el traslado de líneas), `RepositorioFechaEntregaAgencia`, `RepositorioServirPendienteAlHaberStock` (job), `RepositorioPedidosRetenidos`
  (modo de servicio), `PrepagosSiguenLineas`, `ServicioTraspasoEmpresa`, `SqlEscrituraPreciosMedios` (job), el recálculo/visto bueno de
  `ServicioFacturas` antes de una factura que falla (Nesto#658), los procedimientos de albarán, factura y picking y los disparadores de la BD
  que tocan la cabecera o las líneas. Tests: `VersionPedidoVentaTests` (SoloSiEsPosterior_*, PutPedidoVenta_LaVersionCambiaSinCambiarQuienNiCuando_*,
  _OtroGuardaDespuesDeCargar_*), Nesto `PedidoCambiadoAutoriaServidorTests`.

### Ampliar un pedido en preparación (caso 931007, 18/11/26)
- Añadir líneas de PRODUCTO (id 0, cantidad > 0, sin evento, cheque ni cupón) a un pedido EN PREPARACIÓN que sale hoy ya no pasa en silencio.
  LA REGLA (pura): `AmpliacionPedidoEnPreparacion.Evaluar`; «en preparación» = la de #533 (`CambioModoConPicking.TienePickingVivo` /
  `TieneAlbaranDeHoy`). No salta en presupuestos, notas, ni si hoy no sale (`GuardiaPedidoRetenido`: retenido, aplazado, por falta): ahí se guarda y
  campana normal a Almacén. Las de texto nuevas van con los productos; las de cuenta contable nuevas se quedan. Sustituye a `ComprobarSiSePuedenInsertarLineas` (no saltaba tras el corte).
- PUT (`ServicioAmpliacionPedidoEnPreparacion.Comprobar`, antes de tocar nada): `PedidoVentaDTO.AmpliacionEnPreparacion` null → 409 `PEDIDO_EN_PREPARACION`
  (details Pickings, Envio, AgenciaYaLoTiene, Opciones, Productos); «PedidoNuevo» → en UNA transacción el original sin lo añadido (el mismo PUT) y un
  pedido nuevo por el POST de siempre (`Separar`, núcleo común; sin prepago: lo dice el aviso), `RespuestaModificacionPedidoDTO.PedidoNuevo` (y en
  UnirPedidos `PedidoNuevoAmpliacion`; la elección solo viaja en una ampliación nueva, la plantilla); «PedirAlmacen» → solo si la agencia no lo tiene
  (`YaLoTieneLaAgencia`, en la 14 = cargado en la furgoneta) ni hay etiqueta en curso con reembolso: se guarda y se pregunta a Almacén.
- PedirAlmacen: `dbo.AmpliacionesPedidoEnPreparacion` (fuera del EDMX, `Scripts/AmpliacionesPedidoEnPreparacion.sql`; sin ella, 503 y PedidoNuevo igual).
  Urgente #775 (tipo `AmpliacionPedidoEnPreparacion`, acción «pregunta», referencia = Id) a los Nesto de Almacén. `POST api/PedidosVenta/AmpliacionesEnPreparacion/{id}/Respuesta`
  {Entra} (Almacén/Dirección/Informática): «Sí» saca el picking del pedido (`GestorPicking.SacarPicking`; si no coge lo añadido, cuenta como «No»), «No» o
  60 min sin respuesta (`AmpliacionesPedidoJobs.Vencer`, Hangfire) lo pasan a un pedido nuevo (`PasoAmpliacionAPedidoNuevo`: si ya tiene picking, no se
  toca y se avisa). `notificacionResuelta` + campana/push a quien lo pidió. `GET …/AmpliacionesEnPreparacion[?pendientes=false]`, `GET …/{id}`.
- Correo: lo añadido sin picking en un pedido con picking sale como «Añadido después de sacar el picking (pendiente de que Almacén diga…)» o, en
  «Todo junto», «(sale aparte; puede salir el…)» (`GestorPresupuestos.PartidasAnadidasTrasElPicking`).
- Correo del pedido nuevo separado (pedido 931846, Carlos 27/11/26): `ConstruirPedidoNuevo` pone `SeparadoDelPedido` y, en el «No»/vencimiento (marca de «sin validar» puesta por el sistema), `ValidadoAlAnadirse` (los dos JsonIgnore): el correo dice «Pedido creado automáticamente al separar del pedido N…» y no «creado sin pasar validación»; solo si hoy no la pasaría, «Aviso: estas líneas pasaron la validación al añadirse, pero ahora no la pasarían: …». Del PUT con `CreadoSinPasarValidacion` del usuario, las dos cosas.
- **Cupón o cheque añadido con picking vivo (NestoAPI#900, pedido 930535, 25/11/26)**: en el PUT, la línea NUEVA de cupón de evento o de cheque regalo
  (−1, ALG) de un pedido con UN picking vivo (líneas -1..1 con picking) toma ese picking (y pasa a en curso) si con lo ya entregado + ese picking llega a
  su mínimo: LA REGLA (pura) `ReglaDescuentoAnadidoConPicking.Decidir` (`Models/Picking/DescuentoAnadidoConPicking.cs`), con la MISMA decisión del picking
  (`CuponesPicking`/`ChequesRegaloPicking` + `ReservarCupones`/`ReservarChequesRegalo`). No lo toma (queda para la siguiente entrega, como antes): nota de
  entrega, sin picking vivo o con varios, etiqueta en curso (cambiaría el reembolso), la agencia ya lo tiene (`YaLoTieneLaAgencia`), fecha posterior a la
  del picking o no llega al mínimo. Otras líneas negativas no se tocan. Nunca rompe el PUT (ELMAH). Sin script.

### Productos repetidos al modificar: 409 PRODUCTOS_REPETIDOS confirmable (Carlos 11/12/26; NestoApp#311)

Al MODIFICAR (`PUT api/PedidosVenta`), una línea nueva (id 0) de un producto que el pedido ya tenía suele ser un despiste (se añade otra
vez en vez de cambiar la cantidad). Regla pura `Infraestructure/PedidosVenta/ReglaProductosRepetidos.cs`, llamada en el PUT justo tras
`AvisoFechaEntregaLejana.Comprobar`, antes de tocar ninguna línea:
- **Solo si el cliente sabe preguntar**: `PedidoVentaDTO.AvisaRepetidos = true` (aditivo; el Nesto nuevo lo mandará). Null o false
  (NestoApp hasta su gemela #311, Nesto viejo, llamadas internas como unir pedidos): se guarda como siempre. Con
  `ConfirmarRepetidos = true`, como hoy. No hay interruptor: lo decide el cliente con el campo.
- **409 `PRODUCTOS_REPETIDOS`, nada guardado**: `error.details.repetidos` = [{`producto`, `nombre`, `cantidadQueYaTenia`,
  `cantidadQueSeAnade`}] (nombres fijados con JsonProperty) y `error.details.puedeConfirmar = true`. Mensaje de usted: «El pedido N ya tenía
  el producto 17404 (NOMBRE): tenía 2 unidades y se añaden 1 unidad. ¿Lo añade igualmente en otra línea?» (con varios, la lista).
  Sí → repetir el PUT con `ConfirmarRepetidos = true`.
- **Qué cuenta**: líneas nuevas de producto (TipoLinea 1, cantidad > 0) cuyo producto está en una línea de producto que SE QUEDA tras el
  PUT: las que vienen en el cuerpo con cantidad (con su cantidad) y las de albarán o factura que no vienen (como `ProductosQueQuedanTrasElPut`).
  La que se borra en el mismo PUT (cantidad 0 o pendiente que no viene) no cuenta. Varias líneas nuevas del mismo producto se suman.
- **Qué no**: líneas nuevas con `oferta` (la parte gratis de un N+M, el mismo producto a otro precio dentro de la oferta), regalos (precio 0 o
  descuento del 100 %), cuentas contables y textos; El Edén (`Constantes.ClientesEspeciales.EL_EDEN`) no pregunta nunca. El nombre sale
  del Texto de la línea guardada (sin consulta nueva).
- Tests: `ProductosRepetidosTests` (409 con detalles y contrato JSON, sin campo / false / confirmado, El Edén, ofertas y regalos, línea
  borrada en el mismo PUT, la de albarán que no viene, varios repetidos, y que la llamada está antes de tocar las líneas).

### Qué modos de servicio se ofrecen: por plan de entregas (Carlos 19/11/26)
- En Algete ya no por colores: `SugeridorModoServicio` saca los hechos de cada grupo (unidades que salen AHORA, que traen las TIENDAS y sin cubrir) con
  la misma lectura (ColorStock con distintas cantidades, en memoria con el gestor precargado) y `ModosServicioPermitidos.CalcularPorPlanes` compara el
  plan de entregas de cada modo (`PlanEntregasModoServicio`: 1 una con todo; 2 lo de ahora y una por llegada; 3 espera a TODO lo de tiendas y sale con lo
  de ahora; 4 lo de ahora y una más con el resto). Una llegada de más de una unidad puede llegar partida («*»); las tiendas van en un solo suceso (sin
  desglose por tienda). Mismo plan → se ofrece uno (1 > 4 > 3 > 2), motivo «Con este pedido es lo mismo que «X»». El 3 necesita algo de tiendas, el 4
  algo ahora; #561 sigue (nada ahora ni en tiendas → 1), con un matiz (Carlos 19/11/26): si quedan VARIAS líneas sin cubrir (pueden llegar en
  fechas distintas) se ofrece también el 2 (`ModosServicioPermitidos.OfreceSegunVayaEntrandoSinNadaDisponible`); con una sola, solo el 1. Caso A (verde + entera en Reina): 3 = 1, no se ofrece. Caso B (2 uds., 1 en Reina): 3 sí.
  Una sola unidad sin cubrir: 2 = 4, solo el 4. El sugerido (regla de siempre, `Decidir`) se cambia a su equivalente ofrecido (`Ofrecido`). Tienda,
  otros almacenes, modo 6 y picking no cambian; al modificar, la comprobación tolerante de siempre (sin cambio de modo no se mira).
- **Recogida en tienda: por defecto «Según vaya entrando» (caso 931728, Carlos 30/11/26)**: un pedido de TNV para recoger en Algete (ruta AM)
  nació en «Tras reponer de tiendas», que vale por agencia pero no si el cliente va a recogerlo («para poder servir en cualquier momento lo que ya
  tenemos»). Pedido de Algete con ruta de recogida (`TiendasRecogida.EsRutaDeRecogida`) o, si aún no se ha traducido, `RecogeEnTienda` = true
  (`SugeridorModoServicio.EsRecogidaEnTienda`) → sugerido 2, Motivo `MOTIVO_RECOGIDA` («El pedido se recoge en tienda: se sirve según vaya
  entrando…»). Es el DEFECTO, no una restricción: `CalcularPorPlanes(…, recogeEnTienda: true)` solo AÑADE el 2 aunque tenga el mismo plan que
  otro (no se quita ninguno de los de hoy; el elegido expresamente se valida como siempre). Con todo en Algete, o #561 con una sola línea, el 2 no
  se ofrece y sale su equivalente («Todo junto»). Nunca sale por defecto el 3. El parámetro `ModoServicioPorDefecto` sigue mandando
  (`AplicarForzado`). La huella de `CachePorHuellaPedido` lleva «#RECOGE» si se recoge (la de los demás pedidos no cambia). Los tres sitios
  ya lo saben al sugerir: TNV pone la ruta de la tienda al construir el pedido (`ConstructorPedidoCliente`, carrito y POST), el POST traduce
  la marca a ruta ANTES de `ModoServicioAlCrear`, y la plantilla (endpoint de sugerencia) manda la ruta o la marca. Portes del carrito: con
  ruta de recogida no hay portes (el modo solo cambia la base). Tienda (REI/ALC), Amazon/otros y la sombra (#563, sin ruta) no cambian.

### Muestras o regalos sin stock en un pedido de TIENDA: el mensaje (incidencia 1460, Sancho, 25/11/26)
- En tienda solo vale el 2 y la API corrige en silencio «Todo junto» al 2 (`AplicarModoCorregido`, ahora marca `PedidoVentaDTO.ModoCorregidoPorTienda`,
  JsonIgnore); luego `ValidadorMaterialPromocional`/`ValidadorDisponibilidadRegalos` frenan el 2 y decían «elija otro modo («Todo junto»…)»: sin salida.
  Solo TEXTO (`TextosServirJuntoTienda`; tienda = `ModosServicioPermitidos.ClasificarAlmacen`): en tienda la salida es «bórrelas del pedido o páselo
  desde Algete (ALG)» y, con el modo corregido (llega por `ValidarServirJuntoRequest.ModoCorregidoPorTienda`, JsonIgnore, POST y PUT), «El pedido es
  de Alcobendas y allí solo puede salir «Según vaya entrando». No hay stock en Alcobendas de …: bórrelas del pedido (…) o páselo desde Algete (ALG).»
  En Algete, el texto de siempre. Reglas, `ProductosProblematicos` y `ValidarServirJunto` de pantalla (solo cambia su texto en tienda), igual.
- **Al GUARDAR, las muestras sin stock de un pedido de tienda se quitan solas (OK de Carlos 25/11/26)**: si la denegación es de `ValidadorMaterialPromocional`
  (`ValidarServirJuntoResponse.DenegadoPorMuestras` y `ProductoSinStockDTO.Disponibles`, JsonIgnore) en REI/ALC, con el interruptor `GestorMuestrasSinStock.CLAVE`
  y sin ser presupuesto ni nota, `PedidosVentaController.ValidarServirJuntoQuitandoMuestrasDeTiendaAsync` (POST y PUT, en el sitio de la validación de
  siempre: ANTES de portes, precios y líneas) aplica LA REGLA (pura) `ReglaMuestrasSinStockTienda` (`Infraestructure/PedidosVenta/MuestrasSinStockTienda.cs`)
  con la del picking (`GestorMuestrasSinStock.UnidadesQueSalen`: sin stock, fuera; parcial, lo que hay; el disponible lo gastan primero las intocables y luego
  por orden) y vuelve a validar (un regalo sin stock sigue dando su 400). En el PUT solo se tocan líneas nuevas o pendientes sin picking, y si el pedido ya
  tiene picking, solo las nuevas (`SePuedeQuitarMuestraAlModificar`); si lo que falla está en curso, el 400 de hoy. Solo muestras: el 400 de hoy + «Como el pedido
  no lleva nada más que muestras, no se quitan solas: se quedaría vacío.». Aviso `MuestrasSinStockQuitadas` en `AvisosGrabacion` (POST) / `Avisos` (PUT) y en el
  correo («En Alcobendas no hay stock de estas muestras y se han quitado del pedido: 39918 BOLSA…. De 42654 … solo hay 1 de 3; se ha dejado en lo que hay. Si las
  necesita, pase el pedido desde Algete (ALG).»); rastro en Modificaciones (Tabla LinPedidoVta, como el picking, usuario = quien guarda, Operacion «Pedido de
  tienda: muestra sin stock quitada al guardar») en el mismo guardado + ELMAH. `ValidarServirJunto` de pantalla, sin cambios (Nesto sigue preguntando).

### Modo de servicio 6, «Junto con lo pendiente del cliente» (sugerencia 1340, 18/11/26; Nesto gemelo)
- `ModosServicio.JUNTO_CON_LO_PENDIENTE` = 6: un «todo junto» (ServirJunto = 1, `EsTodoJunto`/`EsEntregaUnica` true, facturación como el 1) que
  además no sale hasta que pueda salir lo pendiente del MISMO empresa+cliente+contacto. `Efectivo(6, true)` = 6; ServirJunto desmarcado → 2.
  `EsValido` sigue siendo 1..4 (parámetro ModoServicioPorDefecto); `EsElegible` = 1..4 + 6. Nunca se sugiere.
- LA REGLA (`Infraestructure/PedidosVenta/JuntoConPendiente/ReglaJuntoConPendiente`): cuenta lo que tenga alguna línea de producto en ALG,
  -1/1, con cantidad y SIN picking (también 31/12/2099: las notas nacen así). No cuentan el propio, presupuestos, cursos (van en la tienda),
  notas de cobro/recogida (sin producto), retenidos (5) ni otros 6 (dos 6 no se esperan). Lectura en UNA consulta (`RepositorioJuntoConPendiente`).
- Script `Scripts/Sugerencia1340_ModoJuntoConLoPendiente.sql`: amplía CK_CabPedidoVta_ModoServicio a 1..6 (lección #698) y crea
  `PedidosJuntoConPendienteAvisos`. Sin él (`ModoAdmitido`, caché 5 min): no se ofrece, elegirlo → 400, el picking y el job no hacen nada.
- Se OFRECE (ModoServicioSugerido y OpcionesModos, copia de la sugerencia, la caché no se toca) solo si hay algo con lo que juntarse o el pedido ya
  está en 6, nunca en tienda; `ModoServicioPermitidoDTO.Explicacion` («Saldrá junto con la nota de entrega 929701.») y `PedidosConLosQueSeJunta`.
  POST/PUT: ENTRAR en el 6 sin nada pendiente o sin script → 400 `MODO_SERVICIO_NO_PERMITIDO` (alternativa 1); quien devuelve el 6 no se rechaza.
  Ofrecerlo lee SIN bloqueos (`LeerPendientesSinBloqueos`, READ UNCOMMITTED; ELMAH 30/11/26: 1205 en OpcionesModos) y, si falla, ELMAH y no se
  ofrece (nunca rompe); al guardar (`MotivoAlEntrar`, portes), el picking, la fecha y el job leen con la normal (`LeerPendientes`).
- Picking (`Models/Picking/JuntoConPendientePicking`): el rellenador arrastra los 6 del mismo contacto que un candidato y lo pendiente de los 6
  (picking de un pedido, de un cliente o de rutas). El 6 se decide DESPUÉS de los demás: sale si todo lo suyo está en la pasada y sale
  (`MotivoNoSalePicking.EsperaPendienteDelCliente` si no); mismo número de picking → un envío en el packing. Sin nada pendiente, como el 1.
- Portes (decisión 7): al grabar, la base de lo pendiente se suma y si lo pendiente ya lleva portes el 6 no los añade; en el picking el grupo
  que sale junto suma lo que se factura (`ImporteEntregaJunto`) y paga portes UNA vez (`PortesYaEnElGrupo`).
- Fecha (#606): el motor calcula el 6 como 1 y cada pendiente con su modo; sale el día del PEOR (`ReglaFechaJuntoConPendiente`,
  `FechaEntregaAgenciaDTO.JuntoConPendiente`): «Sale el lunes 30/11/2026, junto con la nota de entrega 929701, que espera el … (45238).» Va al pie
  del correo y a la promesa en riesgo (culpable propio; `SQL_CANDIDATOS` incluye los 6 cuyo contacto tiene pendiente el producto).
- Job `pedidos-junto-con-pendiente-esperando` (L-V 9:30): 15 días en 6 (desde PedidosModoServicioOrigen #704; si no, la fecha del pedido) y
  aún esperando → campana/push a quien lo hizo y push a su vendedor, una vez (`PedidosJuntoConPendienteAvisos`).

### Faltas al terminar el picking: aviso y muestras fuera (Novedades 1228, 12/11/26)
- `OrigenSalidaPicking.Terminar`: una falta de una MUESTRA (LinPedidoVta.SubGrupo MMP, no nota de entrega, interruptor
  `GestorMuestrasSinStock.CLAVE`) se QUITA del pedido (`ITransaccionSalida.QuitarDelPedido`: total = línea borrada; parcial = se queda
  con lo cogido y lo que falta no queda pendiente) con rastro `EscritorMuestrasSinStock.ModificacionFaltaPicking`, en la misma
  transacción; solo si del pedido sale algo más que muestras (si no, pendiente como siempre). Lo demás queda pendiente como hoy.
- Ya guardado, `IAvisadorFaltasPicking` (en segundo plano, nunca rompe el Terminar): por pedido, texto puro `AvisoFaltasPicking`
  (tipo `PickingConFaltas`, Datos pedido → NestoApp lo abre sin cambios) al buzón de quien hizo el pedido + su push de NestoApp, y push al
  vendedor si es otro (reglas de #688); a Compras (`TIPO_PICKING_FALTA`) lo pendiente sin compra que no es muestra. Ariadna: sin cambios
  (`ResultadoTerminarSalidaDTO.FaltasPorAvisar` es JsonIgnore).
- **«No está» = hueco a cero (C1, Carlos 12/11/26)**: `POST api/Almacen/Recogidas/{tipo}/{n}/NoEsta` {Producto, Hueco, Cantidad}
  (`ServicioNoEstaSalida`, núcleo común + `IOrigenNoEsta` por tipo: PICK y REPO, los dos únicos tipos de salida). En UNA transacción: applocks `InventarioRellenar:`,
  la reserva propia del hueco vuelve a libre, fila de Inventarios (usuario técnico «Ariadna (No está)», contado 0) y
  prdContabilizarInventario por su único call site (solo esas filas); cuadre comprobado (sin pendientes, hueco sin libre, extracto = lo
  libre) o se deshace. Luego reserva en el siguiente hueco (`HuecoPropuesto`) o, sin más, falta definitiva YA (`QuitarFaltasDeLosPedidos`,
  con A y B). `Regularizado` false = no se ha tocado nada (tienda, se está inventariando, interruptor…) y la app da la falta como
  siempre; 409 si falla. `?ensayo=true` (Admin/Dirección). Ariadna aún no lo llama.
- **REPO y ENCENDIDO (NestoAPI#858, Carlos 12/11/26)**: el origen solo pone (a) la reserva propia y cómo se suelta, (b) cómo se reserva
  en el siguiente hueco y (c) la falta definitiva; lo demás es núcleo. REPO (`OrigenNoEstaReposicion`): (a) estado 4 del traspaso
  (NºTraspasoRepo; las -4 de Nesto viejo no) → libre en su hueco por la MISMA escritura que el picking; (b) estado 4 con su NºOrdenRepo
  como CambiarHuecoReservaReposicion (`SQL_RESERVA_DE_LA_LIBRE_PARA_EL_TRASPASO`), sin «pendiente de ubicar»; (c) menos en la salida y
  en la entrada de PreExtrProducto SIN tocar Ubicaciones (`TransaccionSalidaSql.QuitarDelTraspaso`: el inventario ya la quitó del stock).
  Si era lo último por sacar del traspaso, `Regularizado` false (el Terminar no encontraría la salida). Interruptor en ParametrosUsuario
  empresa 1 «(defecto)» `Salidas.NoEstaRegulariza`: sin fila o «1» = encendido; «0»/false/no/off/apagado = apagado al momento
  (`Scripts/Issue858_NoEsta_Interruptor.sql`, opcional; el appSettings ya no se lee). Cada uno regularizado: rastro + línea «[No está] …» en ELMAH.

### «Todo junto» con falta de pago: pedido retenido por falta (NestoAPI#858 punto 4, 12/11/26)
- En `OrigenSalidaPicking.QuitarFaltasDeLosPedidos` (Terminar y falta definitiva del «No está»), dentro de su transacción
  (`ReglasRetencionTodoJunto.RetenerSiHaceFalta`, solo si la tx implementa `IRetencionTodoJuntoSalida`, como `TransaccionSalidaSql`): una falta
  que queda pendiente (no muestra ni quitada) de una línea con base > 0 y no ficticia, de un pedido en modo efectivo 1 del que sale algo más →
  fila «Pendiente» en `dbo.PedidosRetenidosPorFalta` (`Scripts/Issue858_PedidosRetenidosPorFalta.sql`; sin él, nada y ELMAH una vez).
  Plazo: `Picking.TodoJuntoPlazoHoras` (2) horas laborables L-V 8-18 sin festivos de Algete. Interruptor `Picking.TodoJuntoRetener` (apagado con «0»).
- Bloqueo con «Esperando al vendedor: no empaquetar…»: `GuardiaPedidoRetenido.Motivo` de producción (albarán, Facturar rutas, etiqueta del
  packing → 409) y cerrar caja/foto de bulto (`GuardarBulto`, 409). El packing marca `RetenidoPorFalta`, `AvisoRetencion`, `PlazoRetencion`.
- `GET api/PedidosVenta/RetenidosPorFalta`, `POST api/PedidosVenta/{empresa}/{pedido}/RetencionPorFalta/Decidir` {Decision ServirLoQueHay|Esperar}
  (quien hizo el pedido, su vendedor o Almacén/Administración/Dirección/Informática). «Esperar» solo con el picking terminado: las reservas del
  pedido pasan a «pendiente de ubicar» (el mozo las ubica con la PDA) y Picking = 0. Job `pedidos-retenidos-por-falta` (L-V cada 15 min 8-18):
  vencidas → Esperar + aviso `PedidoRetenidoPorFaltaEsperar`. El aviso `PickingConFaltas` lleva Datos `retenido`="true" y `plazo`.

### Saldo a favor y pedidos de prepago en el picking (Carlos 17/11/26)
- Un pago es de UN documento (Carlos 17/11/26): cada saldo a favor (ImportePdte < 0) se clasifica por los números de su Concepto (y, solo
  como pedido, su Nº Documento) contra los pedidos y facturas DEL MISMO cliente (`ClasificadorSaldoAFavor`, puro; el rellenador lee esos
  números en una consulta por cosa). Reservado a un pedido = solo cubre ese pedido, aunque no salga o ya esté facturado; reservado a una
  factura = no cubre ningún pedido; sin documento del cliente («curso WOW», 987654 de otro cliente, fechas) = saldo LIBRE.
- Disponible de un pedido PRE = sus Prepagos + lo reservado a él + su parte del saldo libre (± `DESCUADRE_PERMITIDO`). Libre = sin documento −
  deuda vencida (#815 igual) − lo que se llevan los otros PRE del cliente: los de pickings anteriores sin facturar (max(0, importe en picking −
  sus prepagos − lo reservado a ellos), `IRellenadorPrepagosService.PedidosPrepagoEnPicking`, una consulta) y, en la misma pasada, los de
  número menor que salen. Regla pura `ReglaSaldoAFavorPrepago`; acumulador `RepartoSaldoAFavorPrepago` (GestorPicking lo prepara y decide por
  número; el que no sale suelta su parte del LIBRE). Antes cada pedido veía el saldo entero (930831 y 930835 del 42004, picking 100105).

### A un pedido se le reserva como mucho el total de sus líneas (novedad 1658, Lidia; Carlos 11/12/26)
- Caso: el 932837 del 39346 (121,41 €, PRE) se retuvo «por prepago inexistente» estando pagado: 25,82 de prepago + 95,59 a favor con concepto
  «Pago TPV Pago pedido 931624 de Nueva Visión»; el 931624 es del mismo cliente pero hoy es una cabecera SIN líneas, y se quedaba ese saldo.
- Regla general: un saldo a favor que nombra un pedido del cliente se le reserva COMO MUCHO por el total de sus líneas (suma de
  `LinPedidoVta.Total`, todas, con IVA; empresas 1 y espejo sumadas); lo que sobra es saldo LIBRE. Pedido de 75 € y pago de 100 € → 75
  reservados y 25 libres. Cabecera sin líneas = tope 0 = todo libre. Varios saldos al mismo pedido: el tope es para la suma, repartido por
  nº de orden del extracto. Un pedido con líneas sigue reservando aunque esté facturado entero o no salga (la regla del 17/11/26 no cambia).
- Dónde: `ClasificadorSaldoAFavor.Clasificar(extractos, totalesPorPedido, facturas)` (puro; `ImporteReservado` y `TotalPedidoReservado` en
  `ExtractoClienteDTO`; `ParteReservada`/`ParteLibre` por apunte, y `ReservadoA`, `ReservadoAOtros` y `Libre` las usan). Los totales salen de
  la MISMA consulta que ya traía los pedidos del cliente (subconsulta con la suma de sus líneas; `TotalesPorPedido`). La sobrecarga con una
  lista de pedidos (sin totales) no pone tope: solo tests.
- Traza «[Picking: retenido por prepago]»: `SaldoReservadoAOtros` y `SaldoAFavorLibre` cuentan cada parte del apunte donde toca, y cada saldo
  dice «reservado al pedido N», «X reservado al pedido N (sus líneas suman T) y Y libre» o «libre: nombra el pedido N, que no tiene nada por
  cubrir (sus líneas suman 0,00)».
- Límite conocido (decisión de Carlos): el tope NO resta los prepagos del propio pedido nombrado; si ese pedido ya está pagado por Prepagos,
  su saldo a favor se le sigue reservando hasta el total de sus líneas. **Superado por la novedad 1676 (14/12/26), abajo.**

## A un pedido solo se le reserva lo que aún le falta por cubrir (novedad 1676, 14/12/26)
- Caso: el 933066 del 4312 (149,06 €, 125,35 de prepago) se retuvo «por prepago» con 23,71 a favor («Pago TPV Pago pedido 931083…»). El
  931083 ya estaba facturado entero (NV2618932, 134,32) y COBRADO (pendiente 0): la clienta pagó 158,03 en dos pagos y sobraron 23,71. Con la
  regla de la 1658 (tope = total de las líneas, 134,32) el sobrante se quedaba reservado a un pedido que ya no debía nada.
- Regla (Carlos 14/12/26): a un pedido nombrado se le reserva como mucho lo que AÚN LE FALTA POR CUBRIR =
  max(0, sin facturar − sus prepagos sin facturar) + lo pendiente de cobro de sus facturas. Sin facturar = `LinPedidoVta.Total` de Estado
  -1 a 2 (presupuestos y notas de entrega no cuentan); pendiente de las facturas = los apuntes de deuda (ImportePdte > 0, empresas de la
  deuda) del cliente cuyo Nº Documento es una factura de sus líneas. Facturado y cobrado entero = 0 = todo libre. Sin líneas = 0 (932837 /
  931624 sigue igual). Varios saldos al mismo pedido: lo que le falta se reparte por nº de orden, como en la 1658.
- Prepagos del propio pedido: SÍ se descuentan, pero solo de lo sin facturar. Al facturar, el prepago se queda en la factura, así que un
  prepago de más no paga una factura ya hecha (50 sin facturar, 80 de prepago y 30 pendientes de una factura → le faltan 30, no 0).
- Una factura de varios pedidos (fin de mes) cuenta entera en cada uno: se reserva de más, nunca de menos.
- Si no se sabe lo que le falta (falla la lectura de las facturas), lo conservador: hasta el total de sus líneas, como en la 1658, y
  «[Picking: saldo a favor] No se pudieron leer…» en ELMAH.
- Dónde: `ClasificadorSaldoAFavor.Clasificar(extractos, coberturas, facturas, cobrosReservados)` (puro), `CoberturaPedidoNombrado`
  (TotalLineas, SinFacturar, PrepagosSinFacturar, Facturas; `Conocida`), `FaltaPorCubrir`, `PendienteFacturas` y `Coberturas(filas,
  facturasPorPedido)` (suma las cabeceras de la 1 y la espejo; facturas null = no se sabe para los que tienen líneas facturadas). La
  sobrecarga con un diccionario de totales sigue siendo la regla de la 1658 (solo tests). En el DTO, `FaltaPorCubrirPedidoReservado` y
  `TopePedidoReservado` (texto para la traza).
- Consultas: la de los pedidos nombrados es LA MISMA, con tres subconsultas más por cabecera (sin facturar, prepagos sin facturar de esa
  empresa y si tiene líneas facturadas); y UNA lectura corta más por cliente, las facturas (distintas) de los pedidos con líneas facturadas,
  solo si hay alguno (`RellenadorPrepagosService.FacturasDeLosPedidos`). Lo pendiente de cada factura sale de los apuntes ya leídos.
- Traza «[Picking: retenido por prepago]»: igual que en la 1658 (`SaldoReservadoAOtros`, `SaldoAFavorLibre`, «X reservado al pedido N (…) y Y
  libre», «libre: nombra el pedido N, que no tiene nada por cubrir (…)»), y el paréntesis dice ahora «le falta por cubrir F: sin facturar S,
  prepagos R, facturas pendientes de cobro P; sus líneas suman T» o «sus líneas suman T; no se pudo leer lo que le falta por cubrir, se
  reserva hasta el total». También en «reservado al pedido N (…)» cuando no sobra nada.
- Otros consumidores: `ReservadoA` en `ConsumidoPorOtrosPedidos` (pickings anteriores) usa ya el tope nuevo. NO cambian: `reservadoA` de GET
  api/ExtractosCliente (solo cobros reservados de dbo.CobrosReservados, `LectorCobrosReservadosSaldo`), remesas (`ClientesConNegativos`, el
  mismo lector) e invariantes (SQL propio): ninguno usa `PedidoReservado` ni el clasificador.

### Pago a plazos de un pedido ya creado, con cualquier financiera (NestoAPI#864, 13/11/26; continuación de #663)
- Un empleado (Nesto) o un vendedor (NestoApp) pasa el pedido y el CLIENTE termina la financiación de ese pedido en la app (push) o con
  un enlace. TODO NEUTRO (Carlos 13/11/26): el núcleo `ServicioPagoAPlazos` (`Infraestructure/Pagos/PagoAPlazos/`: pedido, prepago, estados,
  canal, avisos, plazos) solo habla con `IProveedorPagoAPlazos` (condiciones y límites, crear la solicitud, URL de pago, interpretar y
  contestar la notificación, consultar/capturar, cancelar, reembolsar). Aplázame = `Pagos/Aplazame/ProveedorPagoAPlazosAplazame` (sobre
  `IClienteApiAplazame`). **Otra financiera** = una clase con la interfaz + una línea en `RegistroProveedoresPagoAPlazos.PorDefecto` + su
  código en el parámetro `PagoAPlazosProveedor`. Lo de la app de #663 (api/Pedidos/Cliente/…/Aplazame, PagosTPV, job `aplazame-capturas`) NO cambia.
- `dbo.SolicitudesPagoAPlazos` (fuera del EDMX, `Scripts/Issue864_PagoAPlazos.sql`; sin él los endpoints dan 503 y el job no hace nada).
  Estados: Pendiente → Aprobado → Capturado; Rechazado, Cancelado, Caducado. Referencia ante el proveedor `PAP-{Id}`. Parámetros «(defecto)»:
  `PagoAPlazosPedidos` (Apagado/Pruebas/Activo; interruptor PROPIO, no mira `AplazameApp`), `PagoAPlazosPedidosClientesPrueba`,
  `PagoAPlazosProveedor` (Aplazame), `PagoAPlazosDiasAviso` (3), `PagoAPlazosDiasValidezSolicitud` (7). Límites y plazo de captura: del proveedor.
- `GET api/PedidosVenta/{empresa}/{pedido}/PagoAPlazos/Disponible` (siempre 200: Disponible, Motivo, Proveedor, NombreProveedor, Importe,
  límites, DiasPlazoCaptura, ClienteTieneApp, Canal sugerido, Aviso), `POST …/PagoAPlazos` {Canal? App|Enlace, Correo?} (409 no disponible o
  App sin app; 400 canal/correo; 502 el proveedor falla; UrlPago si es Enlace o si la push no sale), `GET …/PagoAPlazos/Estado` (SinSolicitud…),
  `DELETE …/PagoAPlazos?motivo=`. Permisos (`PermisosPagoAPlazos`): como los enlaces de pago, menos los clientes de la tienda (403) y el
  vendedor de NestoApp solo con pedidos de sus clientes. App de clientes: `GET api/Pedidos/Cliente/{pedido}/PagoAPlazos` (UrlPago del WebView).
- Disponibilidad (`ReglasPagoAPlazos.MotivoNoDisponible`, pura): interruptor, proveedor operativo, ni nota de entrega ni presupuesto ni
  facturado, sin otra financiación concedida, pendiente (líneas -1/1/2 − prepagos − enlaces cobrados) > 0 y dentro de los límites, y todas las
  líneas sin servir con Fecha_Entrega ≤ hoy + plazo de captura (NO mira stock). `ClienteTieneApp` = dispositivo activo de NestoTiendas.
- Notificación: `POST api/PagoAPlazos/Notificacion/{proveedor}` (anónimo; la valida el proveedor). Aprobación = UPDATE condicional
  Pendiente→Aprobado con el importe EXACTO + Prepago (cuenta y prefijo del proveedor; Aplázame: los de #663) con `Prepagos.FechaCobro` (#860)
  = día de la aprobación, idempotente por el concepto; si el pedido ya debe menos de lo pedido, no se confirma. NO toca la forma de pago.
- Job `pago-a-plazos-pedidos` (L-S cada hora 8:35-20:35): todo en albarán → captura lo servido (nunca más de lo aprobado, preguntando antes
  lo ya capturado); a `PagoAPlazosDiasAviso` del límite sin salir → aviso (una vez); plazo vencido → cancela en el proveedor y QUITA el
  prepago (con parte servida: captura lo servido y ajusta el prepago); pedido borrado (también en `DELETE api/PedidosVenta`) → cancela;
  pendiente sin terminar a los 7 días → Caducado.
- Avisos (`TextosAvisosPagoAPlazos`): al cliente push `PagoAPlazosPendiente` (de tú; Datos tipo, empresa, pedido, idSolicitud, cliente,
  estado, proveedor, importe); a quien hizo el pedido, a quien pidió la financiación y a su vendedor (campana + push NestoApp)
  `PagoAPlazosAprobado`, `PagoAPlazosRechazado`, `PagoAPlazosPlazoCerca` (+fechaLimite, dias) y `PagoAPlazosPerdido`.
  El resultado también al CLIENTE (13/11/26; mismos Datos y dispositivos que el pendiente, sin app nada, TNV#99 los abre igual):
  `PagoAPlazosAprobadoCliente` (con el prepago recién creado, como el del vendedor) y `PagoAPlazosRechazadoCliente` (al pasar a Rechazado).

### Formación sin evento en la plantilla de venta (incidencia 1398, Pilar, Carlos 20/11/26)
- LA REGLA (pura) `ReglasFormacionPlantilla.EsFormacion` (`CursosPlantilla.cs`): grupo CUR que no es la referencia de un evento (EVENTO00123[NR]) ni la
  plantilla de los cursos (`ReglasProductoCurso.Plantilla`, 90077): 90324, 90047, MF…, IMPE…. La búsqueda de la plantilla (`BuscarProducto` y `Buscar`,
  vía `CatalogoCursosPlantilla.LineasCursos`) la saca (Estado ≥ 0) con `LineaPlantillaVenta.EsFormacion` = true y `EsCurso` = false (no se pide evento);
  los cursos de evento, como siempre (EsCurso).
- Al guardar (POST PedidosVenta): formación + productos (no presupuesto, sin cursos de evento) → `PreparacionCursos.Formacion` y
  `OrquestadorPedidoConFormacion`: los productos por el cauce de siempre y la formación, sola, por el MISMO cauce (`CopiaParaFormacion`: la cabecera
  sin prepagos, efectos ni sesión de sugerencias), que `SerieSegunLineas` pone en CV como hoy un pedido de solo formación. Respuesta: la del de
  productos con `PedidosAdicionales` [{Numero, Motivo «Formación»}]; si la formación falla, los productos se quedan y va en `AvisosCursos`. Solo
  formación: UN pedido (como antes). Sin inscripción, señal ni enlace: precio y descuento de quien la vende, con las validaciones de siempre.
  Formación en un presupuesto o con un curso de evento: el 400 de antes.

### Cambiar el cliente de un pedido con picking y ensayo (NestoAPI#876, Carlos 26/11/26)
- `POST api/PedidosVenta/{empresa}/{numero}/CambiarCliente` (#519, núcleo `GestorCambioClientePedido`, ahora también en `CambiarClienteDelPedido` para
  api/Clientes/CambioFiscal/PasarPedidos): el picking ya NO bloquea siempre. LA REGLA (pura) `ReglaCambioClienteConPicking` (`CambioClienteConPicking.cs`):
  un pedido con picking (sin albarán, factura ni envío de agencia: esas siguen parando, `CambioClientePedido.MotivoNoSePuede(…, admitirPicking: true)`)
  se cambia si y solo si, recalculado «en seco» para el cliente nuevo, ninguna línea cambia de precio, descuentos (producto, cliente, pronto pago,
  línea), IVA ni importes (al céntimo; precio y descuentos a 4 decimales) y la cabecera no cambia de IVA. Si algo cambiaría: 409 `{Message, Codigo:
  "CAMBIO_CLIENTE_CON_PICKING_CAMBIA"}` diciendo qué líneas y qué, y todo se deja como estaba (foto y `Restaurar`, sin SaveChanges).
- Con picking y sin cambios: líneas primero y luego la cabecera (como siempre), validación con el cliente nuevo, rastro en Modificaciones («CambiarCliente
  con picking sin cambios de importes (#876)» + pickings), SIN el PUT (que en un pedido con picking libera y recalcula portes y reembolsos) y con la
  ruta de antes (el picking ya es de esa ruta; lo dice `Avisos`). El picking y las reservas no se tocan. Después, campana a Almacén (`AvisadorRetencionAlmacen`,
  tipo `PedidoCambiaDeCliente`, Datos empresa/pedido/clienteAnterior/cliente/contacto/pickings; nunca rompe).
- `CambiarClientePedidoRequest.Ensayo` (aditivo): calcula en seco y devuelve `Cambios` (cabecera y líneas) sin guardar nada; los portes no se calculan en
  el ensayo (aviso). Respuesta (aditivo): `Ensayo`, `SinCambiosDeImportes`, `TeniaPicking`, `Avisos`.
- Nesto: el 409 con Codigo trae el texto para enseñarlo tal cual (hoy pinta el 400 de «quite el picking»); NestoApp no lo usa.

### Modificar un pedido con la plantilla: descuento de producto de cada línea (incidencia 1504, María José, pedido 931500, 27/11/26)
- `GET/POST api/PedidosVenta/ParaPlantilla` (`ConvertidorPedidoAPlantilla`) manda en `LineaParaPlantillaDTO.DescuentoProducto` (aditivo) el grabado en la línea de
  pago (en una oferta, el de la de pago; 0 si solo quedó la regalada), junto a `Descuento` (sigue siendo el de LÍNEA) y `AplicarDescuento`: ahí van los de campaña y
  el 100 % de las muestras. Nesto (`LineaParaPlantillaModel.DescuentoProducto As Decimal?`) lo usa si llega y si no hace una segunda lectura del pedido; NestoApp lo ignora.

### Portes vaciados o borrados al modificar: el correo pinta los que quedan y se reponen (pedido 932043, 30/11/26)
- El caso: un vendedor modificó desde NestoApp un pedido por debajo del mínimo y la línea de portes llegó vaciada (tipo 2, producto `''`, «Portes»,
  cantidad 0, 5 €; `AnadirPortes` = true) en dos PUT seguidos. La BD quedó bien, pero el correo «Modificación Pedido» pintó DOS filas: la vaciada
  («Portes | 0 | 5,00 € | 0,00 €», sin cuenta) y la regenerada («62400002 | Portes | 1 | 5,00 €»). El total era el bueno.
- Causa: el bucle de líneas del PUT borra la línea de BD que llega con cantidad 0 (o que no llega), el bloque de portes ve que ya no lleva portes vivos y
  crea otra (Nº de orden nuevo) que añade a `pedido.Lineas`; la vaciada se quedaba en el DTO, que es con lo que se monta el correo (y la respuesta). El
  «quitar del DTO» que ya había solo actuaba cuando la API quita portes que sobran, y buscaba por cuenta 624 (la vaciada venía sin cuenta).
- Arreglo: `GestorPortes.QuitarLineasPortesQueNoQuedan` (ya guardado, antes del correo y junto a `ReglaEstadoLineasCorreo.CopiarSituacionGuardada`)
  quita del DTO las líneas de portes (`EsLineaPortesDto`: cuenta contable que no es la comisión contra reembolso, con cuenta 624… o sin cuenta y con
  «portes» en el texto) con Nº de orden (id ≠ 0) que ya no están en la BD: la vaciada y la de un Nº de orden viejo. La regenerada (id 0) se queda. Las
  líneas de PRODUCTO borradas no se tocan (el correo las enseña a 0 como «ELIMINADAS», a propósito).
- La regla «un vendedor no quita los portes» ya existía y no cambia: `DebeAnadirPortes` (solo Almacén y Compras, `UsuarioPuedeSuprimirPortes`, pueden
  desmarcar «Añadir portes»; Reina y Alcobendas sin portes). Si un vendedor borra o vacía (cantidad 0) la línea, se borra y, si corresponden, el PUT
  la repone con el importe calculado. Endurecido: «ya lleva portes» (`GestorPortes.LlevaPortesVivos`) no cuenta la línea marcada como borrada en este PUT
  (antes dependía de que EF la quitase de la colección de la cabecera).
- El lado NestoApp va en NestoApp#304.
- **Ya guardado, nunca la foto del ChangeTracker** (ELMAH 30/11/26, dos uniones de pedidos desde NestoApp: «The object is in a detached state»).
  `ChangeTracker.Entries()` toma la foto de las entradas al llamarlo; `lineasVivasTrasElPut` es una consulta perezosa sobre esa foto y tras el
  SaveChanges las entradas borradas en el PUT (líneas movidas o quitadas, efectos…) quedan desprendidas: volver a recorrerla lanza. Pasaba en
  cualquier PUT que borrase algo, no solo al unir (comprobado con EF 6.5.1 fuera de la BD). Ahora el correo toma las líneas guardadas de
  `cabPedidoVta.LinPedidoVtas` (`ReglaEstadoLineasCorreo.AplicarLineasGuardadas`, que quita los portes que no quedan y copia la situación).
- **El importe de los portes tampoco lo cambia un vendedor** (Carlos 30/11/26: «Sí, crea esa regla»). Quién: la MISMA regla que suprimirlos
  (`UsuarioPuedeSuprimirPortes`: Almacén y Compras sí; los demás no). En qué pedidos: `PedidosVentaController.DebeProtegerImportePortes`; fuera
  Reina y Alcobendas (sin portes), Glovo y canales externos (sus portes son suyos), igual que el bloque de portes automáticos.
  - PUT, portes ya guardados: `GestorPortes.RestaurarImporteLineasPortesGuardadas`, nada más releer las líneas (antes de comparar, validar y del
    bucle de líneas). Si la línea de portes viva de la BD (`EsLineaPortesViva`, por Nº de orden) llega con otro precio, cantidad, descuento de línea,
    descuento de producto o «aplicar descuento», se le devuelven en el DTO los de la BD, EN SILENCIO (sin 400 ni aviso: el resto del pedido se
    guarda). Bajar o subir, igual. Cantidad 0 sigue siendo borrarlos (y se reponen si corresponden). Lo que mandó queda en `Modificaciones`.
  - Portes nuevos (id 0, `EsLineaPortesDto`) en el PUT y en el POST: `GestorPortes.AplicarImportePortesDeLaApi`, ya calculados los portes. Si el
    pedido los lleva y la línea vale menos (cantidad × precio con sus descuentos de línea y producto) que el importe de la API, se queda en 1 ×
    importe de la API, sin descuentos (fila de BD recalculada). Solo la REBAJA: más cara no se toca, porque el POST de la app de clientes (TNV#68)
    ya trae la línea que calculó la API y lo cobrado tiene que coincidir con lo facturado. Si el pedido no lleva portes, no se toca.
  - No interfiere: la API añade o quita sus portes como antes (no recalcula el importe de una línea ya guardada); la comisión contra reembolso no
    es portes; `GestorCambioClientePedido` y `UnirPedidos` mandan las líneas de portes como están (o las quitan).
  - Abierto para Carlos: el descuento pronto pago es de cabecera y alcanza también a los portes (no se toca); un vendedor que AÑADE portes a un
    pedido que no los lleva, o una segunda línea de portes, sigue entrando.

### El cupón no hace pagar portes: UNA regla para el mínimo de portes (incidencia 1537, pedido 931694, 01/12/26)
- El caso: pedido 931694 (cliente 34893, Murcia, ruta 00), 101,39 € de productos y la línea del cupón de evento (`CUPONEVENTO`, tipo 1, −1,
  base −82,64). Se guardó SIN portes (la regla del guardado ya sacaba el cupón, #593/#613), pero el detalle del pedido (`GET
  api/PedidosVenta/CalcularPortes`) decía 18,75 €, 7 € de portes y «faltan 81,25 €», y el picking de esa mañana los AÑADÍA (luego alguien
  los borró a mano): `RellenadorPickingService` sumaba en `ImporteOriginalSobrePedido/NoSobrePedido` la base de TODAS las líneas del pedido
  (cupón, cheque y portes incluidos) y `GestorImportesMinimos.ImporteEntrega` la de todas las de la pasada (el cupón sale con la entrega que
  llega a su mínimo): 18,75 < 75 y < 150 → `hayQueSumarPortes` = true.
- LA REGLA (pura): `Infraestructure/PedidosVenta/ReglaBasePortes.Cuenta` — cuentan las líneas de producto y las de cuenta contable que no son
  portes ni reembolso (624…, `CUENTA_PORTES_VENTA_GENERAL`); NO cuentan el cheque regalo (nunca) ni el cupón (salvo uno con
  `ReduceBasePortes`). Sobrecargas sobre `LineaPedidoVentaDTO` (marca `EsCupon`, `CodigoCupon` o el producto del cupón; `EsChequeRegalo`),
  `LinPedidoVta` (producto del cupón; productos de las campañas de cheque) y `LineaPedidoPicking` (marcas del rellenador o el producto).
  La usan: el guardado y el carrito de la app (`GestorPortes.CalcularBaseImponibleProductos`, más la exclusión de cursos #691), el detalle
  (`GestorPortes.BaseImponibleProductosGuardado`: además, como antes, solo líneas vivas y no sobre pedido) y el picking
  (`GestorImportesMinimos.LineasQueCuentan` y `ReglaBasePortes.ImportesOriginales` sobre `PedidoPicking.LineasOriginalesPortes`, en
  `RellenadorPickingService.RellenarImportesOriginales`, ya rellenos cupón y cheques). Lo pendiente del modo 6 ya solo sumaba cantidades > 0.
- Cambios de comportamiento a sabiendas: en el picking el cheque regalo que sale con la entrega tampoco resta ya (como en el guardado), y los
  importes originales ya no suman portes ni reembolso guardados («los productos del pedido original llegaban…»).
- **El tipo del cupón decide** (Carlos: «quizá haya que marcar en el propio tipo del cupón si afecta a portes o no»): columna
  `Cupones.ReduceBasePortes` bit NOT NULL DEFAULT 0 (`Scripts/Incidencia1537_CuponesReduceBasePortes.sql`). Cupones de evento y manuales hoy
  → 0 (no reduce). Un tipo que deba reducir la base se emite con 1 (o UPDATE a mano). Se lee como `CuponLeido.ReduceBasePortes` con el truco
  de APPLY de `PedidoMinimo` (`RepositorioCupones.APPLY_REDUCE_BASE_PORTES`): sin el script, 0 y todo funciona. Llega a la línea en
  `ServicioCanjeCupones.NormalizarLineas` (`LineaPedidoVentaDTO.CuponReduceBasePortes`, JsonIgnore; sin código en un PUT, el cupón del
  pedido), al picking por `CuponUsadoPicking`/`CuponPicking.ReduceBasePortes` y al detalle por `RellenadorPickingService.LeerCuponUsado`
  (solo si el pedido lleva la línea del cupón).
- Tests: `ReglaBasePortesTests` (el 931694 en guardado, detalle y picking; cupón que reduce; cheque y portes guardados; NormalizarLineas).

### Pedido duplicado en el POST y por qué tarda (pedidos 932041 y 932042, 30/11/26)
- El caso: Carlos creó desde la plantilla de Nesto un pedido de 16 líneas (cliente 24236, 1.029,49 €) y salieron DOS idénticos. IIS: dos
  `POST api/PedidosVenta` del mismo usuario, de 12.129 y 11.848 ms; el segundo salió ~5 s después del primero, con el primero aún en curso. En Nesto
  ya hay guarda contra la doble ejecución del comando; esto es la de la API.
- **Guarda** (`Infraestructure/PedidosVenta/GuardaPedidoDuplicado`): solo en el endpoint HTTP. `PostPedidoVentaUnaVez` es la acción de `POST
  api/PedidosVenta` (ruta por defecto, sin `[Route]`) y llama a `PostPedidoVenta`, que ahora es `[NonAction]`: es el núcleo que siguen usando sin
  guarda la tienda online (`PedidosClienteController`), las autorizaciones, la ampliación de un pedido en preparación y los tests.
  - Huella (`GuardaPedidoDuplicado.Huella`, pura, SHA-256): usuario autenticado (o `pedido.Usuario`), `Usuario` del pedido, empresa, cliente, contacto,
    presupuesto, nota de entrega, P.O., comentarios y de picking, ruta, forma y plazos de pago, modo de servicio, servir junto, fecha, serie, CCC, IVA,
    prepagos, y por línea tipo, producto, cantidad, precio, descuentos de línea y producto, «aplicar descuento», almacén, oferta, texto, evento y
    modalidad, cupón, cheque, forma de venta, IVA y fecha de entrega. Cadenas recortadas; el ORDEN de las líneas no cuenta.
  - Misma huella con la primera EN CURSO: la segunda espera (`ESPERA_MAXIMA`, 60 s) y devuelve el MISMO 201 con el pedido de la primera (Nesto, NestoApp
    y TNV leen `numero` y abren el ya creado; ningún contrato cambia). Si la espera se agota: 409 `PEDIDO_DUPLICADO` sin crear nada.
  - Misma huella dentro de `VENTANA` (60 s, constante) desde que la primera TERMINÓ bien: el mismo 201 con ese pedido. Pasada la ventana, se crea otro.
  - Si la primera falla (excepción o cualquier respuesta que no sea el 201 con pedido), se suelta y la siguiente pasa con normalidad.
  - Rastro: una línea `[Pedido duplicado] Pedido N del cliente C/K (…): … No se crea otro` en ELMAH cada vez que salta.
  - Límite: registro en memoria del proceso (`ConcurrentDictionary`, se limpia solo). Con un worker de IIS (lo de aquí) vale; en jardín web o granja
    cada proceso tiene el suyo y un reciclado lo vacía.
- **Medir** (`CronometroFasesPedido`): el alta cronometra sus fases y, si pasa de `UMBRAL` (5 s, constante), deja en ELMAH `[Pedido lento] Pedido N
  del cliente C/K (16 líneas, usuario U): 12,10 s en crearse; lo más lento, correo del pedido (7,90 s). cursos de la plantilla 0,05 s · … · (resto)`.
  Buscar `[Pedido lento]` en ELMAH tras publicar para saber la causa con datos reales. Solo mide; nunca lanza.
- **Sospechosos** (leyendo el código, sin medir; de más a menos):
  1. Correo del pedido (`GestorPresupuestos.GenerarTablaHTML`): por cada línea de producto, dos GET a la web (`ProductoDTO.RutaImagen` y `RutaEnlace`,
     PHP de la tienda, `HttpClient` nuevo, sin caché): 32 viajes UNO TRAS OTRO en 16 líneas. **Arreglado**: se piden a la vez, una vez por producto
     (`GestorPresupuestos.PorProductoALaVez`); la tabla sale igual. Propuesta: caché en memoria por producto.
  2. Modo de servicio al crear: `ComprobarModoServicioAlCrear` y `ModoServicioAlCrear` llaman a `SugeridorModoServicio.Sugerir` con `Stocks()` (un
     `GestorStocks` sin precarga: 2-5 consultas por producto, más la búsqueda binaria de cantidades), dos veces. Propuesta: el `StocksPrecargados(pedido)`
     que ya usa `PostOpcionesModos` (#517), uno para los dos y para los portes.
  3. `GestorPedidosVenta.CrearLineaVta`, 5-7 consultas por línea: `LeerDescuentoCliente` (mismos parámetros en todas), el producto leído tres veces
     (`LeerProductoQueExiste`, `LeerTipoExclusiva`, `EsSobrePedido`), grupos comisionables, y `PickingRutasInternasEncendido` por línea. Propuesta:
     leer una vez por pedido/producto.
  4. SMTP síncrono (`ServicioCorreoElectronico`, `client.Send` a Office 365; 2 s de espera y reintento si falla) dentro de la petición. **Hecho (01/12/26)**:
     correo por Hangfire, ver la sección siguiente.
  5. `ServicioFechaEntregaAgencia.CalcularYGuardarPrometidaAlCrear` (8-12 consultas de conjunto; en modo 6 recalcula los pendientes del cliente).
  6. `GestorPrecios.EsPedidoValido` (con caché por petición; 5-8 consultas por producto distinto).
  7. Menores: NIF contra la AEAT mientras el cliente está «sin validar» (si la AEAT no contesta, cada pedido lo reintenta); `?devolverPedido=true` relee
     el pedido; 16 INSERT con disparadores de sincronización.
- Tests: `GuardaPedidoDuplicadoTests` (huella, en curso, tras terminar, fallo, otro usuario, fuera de ventana, 409, concurrencia, el endpoint),
  `CronometroFasesPedidoTests`, `CorreoPedidoFotosALaVezTests`. Sin script.

### El correo del pedido, por Hangfire (sospechoso 4 de «[Pedido lento]», Carlos 01/12/26)
- Partición: DENTRO de la petición se sigue MONTANDO todo el correo (`GestorPresupuestos.EnviarCorreo`: destinatarios —vendedor, jefe,
  peluquería, usuario, almacenes con reservas, tiendas, Administración—, asunto, prioridad y el cuerpo con stock, reservas, validación,
  avisos y fechas de ESE momento), porque depende del estado de la BD justo al guardar. FUERA, por Hangfire (`CorreoPedidoJobs.Enviar`,
  `Infraestructure/PedidosVenta/CorreoPedidoHangfire.cs`): la foto y el enlace de cada producto (GET al PHP de la web) y el SMTP. El cuerpo
  lleva marcas por producto (`[[nesto-foto:{token}:{i}]]`, `[[nesto-enlace:…]]`/`[[nesto-enlace-fin:…]]`) que el job sustituye exactamente
  como antes (src vacío sin foto; `<a href>` con UTM o sin enlace) y, si falta alguna foto, añade la copia a la tienda online (#170) si no
  iba ya por la forma de venta. El job recibe `CorreoPedidoPendiente` (solo cadenas: direcciones, asunto, cuerpo, prioridad, productos;
  nada de EF). El remitente es nesto@ (este correo no va a nombre de quien lo manda, #854 no aplica) y no lleva adjuntos.
- Reintentos: `[AutomaticRetry(Attempts = 5)]`; el job lanza solo si el SMTP no lo acepta (tras el reintento interno del servicio), así
  Hangfire lo reintenta; si ya salió, no lanza (no se manda dos veces). Hueco aceptado: si el proceso muere justo entre el envío y el fin del
  job, Hangfire lo repetiría.
- Si el encolado falla: ELMAH «[Correo del pedido] No se ha podido encolar…» y se completa y manda en la petición (mismo correo). Un fallo al
  montar o mandar el correo nunca rompe el POST ni el PUT (`EnviarCorreoPedidoSinFallar`, ELMAH).
- Interruptor: ParametrosUsuario «(defecto)» `PedidoVenta.CorreoPorHangfire` (`InterruptorCorreoPedidoHangfire`, solo esa fila, caché de 2
  min, nunca crea filas): sin fila o «1», por Hangfire (encendido por defecto); «0»/«no»/«false»/«apagado», como antes. Script opcional
  `Scripts/PedidoVenta_CorreoPorHangfire_Interruptor.sql` (solo crea la fila con «1» para que se vea). Con el constructor de los tests de
  `GestorPresupuestos`, apagado.
- **Dentro de una transacción NO se encola (regresión del 01/12/26 22:16, arreglada el 02/12 en 1045ff0f)**: unir pedidos (`TransactionScope` de
  `GestorPedidosVenta.UnirPedidos` → `PutPedidoVenta` → correo) falló entero porque `BackgroundJob.Enqueue` usa OTRA conexión SQL: la transacción
  escala a MSDTC (deshabilitado en el servidor y no se va a habilitar; «El administrador de transacción ha deshabilitado su soporte para
  transacciones de red o remotas») y muere. Mismo riesgo en el pedido nuevo al ampliar uno en preparación
  (`ServicioAmpliacionPedidoEnPreparacion.Separar`) y en el cambio de cliente (`GestorCambioClientePedido`), y al leer el interruptor
  (`LeerParametroSinDefecto` abre su `NVEntities`). Ahora, con transacción ambiente, `GestorPresupuestos.EnviarCorreo` monta el correo y se
  apunta a `Transaction.TransactionCompleted`: si se CONFIRMA, encola bajo `Suppress` (si Hangfire no lo acepta, lo manda allí mismo); si se
  deshace, no sale correo. El interruptor se lee bajo `Suppress`. REGLA: nada que abra otra conexión (Hangfire, otro `NVEntities`,
  NestoConnection) dentro de un `TransactionScope`; antecedente idéntico, 17867f40 (13/10/26, sugerencia 579). Sin probar contra SQL real:
  comprobar tras publicar que una unión funciona y llega su correo.
- «[Pedido lento]»: la fase pasa a llamarse «correo del pedido (montar y encolar)» cuando se encola (sigue midiendo el montaje: lecturas de
  stock, reservas, vendedores…); «correo del pedido» si salió en la petición. Lo que sale de la petición: las descargas de fotos/enlaces y el
  SMTP con su espera de 2 s y reintento.
- Tests: `CorreoPedidoHangfireTests` (se encola sin SMTP ni fotos en la petición; apagado como hoy; el job manda exactamente el mismo correo
  —asunto, cuerpo, destinatarios, prioridad— que el de siempre, con y sin foto que falta; si falla el encolado, se manda en la petición;
  el job lanza si el SMTP no lo acepta; serializable; interruptor).

### «Todo ahora» elegido con el albarán ya hecho: aviso, NO «facturar ahora lo pendiente» fuera del picking (Carlos 01/12/26)
- Caso (30/11/26, pedidos 931412, 931784 y 931867): el pedido YA tenía un albarán y líneas pendientes (-1, sin picking); se pasó a «Todo
  ahora, lo pendiente se entrega después» (modo de facturación 3, #542), se pulsó «Crear factura» y solo se facturó el albarán, sin aviso.
- El modo 3 actúa en el PICKING: `GestorFacturarTodoAhora` (en memoria) pasa a Recoger lo que no hay, `GeneradorPendientes.EscribirLoQueSeRecoge`
  lo escribe en `LinPedidoVta.Recoger` (la línea en curso, aún sin picking: el trigger trgLinPedidoVtaUpd no deja cambiar Recoger con picking),
  `AsignadorPicking` le da número de picking en el mismo SaveChanges, `prdCrearAlbaránVta` factura la cantidad completa, mueve solo
  `Cantidad − Recoger` y marca YaFacturado, y `CreadorNotaEntregaPendiente.TrasAlbaran` crea la nota de entrega de lo pendiente.
- Se estudió hacerlo FUERA del picking (marcar a recoger, albarán por `ServicioAlbaranesVenta`, factura y nota) y NO es seguro:
  1. `prdCrearAlbaránVta` (Carlos 21/06/23): «No se puede crear albarán de líneas sin picking en un pedido que tiene líneas con picking»
     (`#LinPedidoVta` = TODAS las líneas del pedido, también las ya albaranadas). Justo el caso real: el albarán que ya tiene vino de un
     picking, así que albaranear lo pendiente sin picking falla. Darle un número de picking a mano es replicar `GestorPicking`/`AsignadorPicking`
     (reservas por antigüedad, ubicaciones reservadas, «tras reponer de tiendas», prepago, retenciones), que es lo que no hay que duplicar.
  2. El albarán solo coge líneas con `Fecha Entrega` ≤ la del albarán: habría que cambiar fechas de entrega.
  3. La nota de lo pendiente depende del interruptor `NotaEntregaAutomatica` (apagado o sombra = facturado y sin nota: se pierde la entrega).
  4. Las reglas que el picking aplica antes de convertir (`SeConvierte`: prepago, «tras reponer de tiendas», nota de entrega) habría que repetirlas.
- Lo hecho: `POST api/PedidosVenta/OpcionesModos` → `Facturacion.AvisoTodoAhora` (aditivo, null si no aplica; `OpcionesModosPedido.AvisoTodoAhora`,
  pura): con el modo 3 elegido en un pedido GUARDADO que tiene líneas -1/1 SIN picking y alguna en albarán: «Lo que ya está en albarán se
  facturará ahora; lo pendiente se facturará cuando el pedido pase por el picking.»; si lo servido ya está facturado (4) y no hay albarán (2):
  «Lo ya servido está facturado; lo pendiente se facturará cuando el pedido pase por el picking.». Solo entonces se leen sus líneas (una
  consulta; si falla, ELMAH y sin aviso). Nesto debe enseñarlo al elegir el modo 3 (pendiente la gemela).
- Corregido el comentario de `Constantes.Pedidos.ModosFacturacion.TODO_AHORA_Y_LO_PENDIENTE_DESPUES` («Corte 1: solo el dato…»: el corte 2
  está hecho). Tests: `AvisoTodoAhoraTests` y `OpcionesModosPedidoTests.PostOpcionesModos_TodoAhoraConAlbaranYPendientesSinPicking_Aviso`.

## Pedido CON precios a un cliente «sin valorar», solo al correo de facturación (incidencia 1534, Carlos 01/12/26)
- Por qué: con «Albarán valorado» desmarcado (`Clientes.AlbaranValorado` = 0) el cliente no quiere que sus empleados vean precios en
  ningún papel, y el documento del pedido sale sin precios. Una vendedora necesitaba mandarle a la dueña el pedido con importes. Decisión
  de Carlos: sacar precios a un cliente así es peligroso; SOLO cuando lo mandamos nosotros por correo a la persona de contacto con cargo 22
  (factura por correo, `CARGO_FACTURA_POR_CORREO`) del contacto del pedido, avisando y con confirmación.
- La descarga NO cambia: el PDF del pedido de un cliente sin valorar sigue saliendo sin precios siempre. `GestorFacturas.LeerPedido(e, p)`
  es el de siempre; solo `LeerPedido(e, p, forzarPrecios: true)` (internal, lo usa únicamente `ProveedorDocumentosCorreo.PdfPedidoValorado`)
  pone precios. Regla pura `GestorFacturas.PonerPreciosPedido`: proforma siempre, nota de entrega nunca, pedido si la ficha es valorada o
  se fuerza.
- Contrato (`EnvioDocumentosCorreoController`, `[Authorize]`, empleados; vendedores de NestoApp solo sus clientes, como «EnviarPorCorreo»):
  `POST api/PedidosVenta/{empresa}/{pedido}/EnviarValoradoAFacturacion` con `{ Ensayo, Confirmado }` →
  `ResultadoValoradoFacturacionDTO { SePuede, Motivo, AlbaranValorado, NecesitaConfirmacion, Destinatarios[], NombreContacto, Aviso,
  Enviado, Adjunto, Mensaje }`.
  - `Ensayo = true`: no envía; 200 con `SePuede` y, si no, `Motivo`: sin persona activa con cargo 22 y correo válido en el contacto del
    pedido («El cliente no tiene ninguna persona de contacto con el cargo «factura por correo» (22)…»; sin caer a otra persona), documento que
    no se descarga (`ReglaDocumentoNoDescargable`: «El documento N no se puede descargar.») o nota de entrega.
  - `Ensayo = false`: 400 sin cargo 22 o nota de entrega; 403 si no se descarga; 404 si no existe; si la ficha es «sin valorar» y no viene
    `Confirmado`, 409 con el aviso «La ficha de este cliente indica que sus documentos van sin valorar (sin precios). Se enviará con precios
    únicamente a {correos}. Confirme para continuar.». Con la ficha valorada, sin confirmación.
  - Envío: el mismo de «EnviarPorCorreo» (`GestorEnvioDocumentosCorreo.Enviar`): asunto «Pedido nº N», texto «Adjunto le enviamos el
    pedido nº N.», a nombre de quien lo manda (sugerencia 1167/#854) con copia a su correo, SOLO a los correos del cargo 22.
  - Rastro en `Modificaciones` (tabla Pedidos, «Pedido N»): «Pedido N CON PRECIOS con la ficha «sin valorar», confirmado por el usuario,
    enviado al correo de facturación (cargo 22) a {correos} (por {usuario})» (o «con precios (ficha valorada)»).
- Regla pura `ReglaValoradoAFacturacion` (Destinatarios, NecesitaConfirmacion, Aviso, Evaluar) con tests en `EnvioValoradoAFacturacionTests`.
- PENDIENTE: el botón en Nesto (ensayo → diálogo con el aviso → confirmar).

## «Estado» y «Salió» en la lista de pedidos de la ficha del cliente (sugerencia 1551, Carlos 02/12/26)
Paloma (tienda) quería ver, sin abrir cada pedido, el estado de las líneas y el día en que salió lo facturado. Decisión de Carlos: dos
columnas nuevas en la pestaña «Pedidos» de la ficha (`ClienteComercial.xaml`), siguiendo UNA línea por pedido.
- `GET api/PedidosVenta?vendedor=&cliente=` (y la lista de pendientes sin cliente, la de la app) trae en cada `ResumenPedidoVentaDTO`, de
  forma aditiva: `lineasPorEstado` (`RecuentoEstadosLineasDTO { presupuesto, notaEntrega, pendiente, enCurso, albaran, factura }`),
  `diasSalida` (`[{ fecha, lineas }]`, en orden), `textoEstado`, `textoSalio` y `detalleSalio` (para el tooltip).
- Regla pura `EstadoLineasListaPedidos` (tests en `EstadoLineasListaPedidosTests` y `PedidosVentaListadoTests`):
  - Estado: todas igual → «Facturado», «Albarán», «En curso», «Pendiente», «Nota de entrega» o «Presupuesto»; mezcla → de más avanzado a
    menos con el número de líneas: «Facturado (15) · En curso (1) · Pendiente (1)».
  - Salió: la FECHA DE ALBARÁN de las líneas en estado 2 o 4. Un día «27/11/26»; varios «27/11 y 01/12» / «25/11, 27/11 y 01/12»; más de
    tres «20/11, 25/11, … y 01/12»; nada servido, vacío. Detalle: «27/11/26: 15 líneas · 01/12/26: 1 línea». El mismo día con distinta
    hora cuenta como un día.
  - Solo líneas reales: las de texto (`TipoLinea` 0) no cuentan ni en el estado ni en los días.
- Rendimiento: los recuentos por estado van en la MISMA agrupación por pedido de `ResumirPedidos` (un `COUNT` condicional más por estado).
  Los días de salida, en UNA consulta más agrupada en SQL (pedido + fecha de albarán) para todos los números de la lista (≤ 50 en la
  ficha), como los seguimientos; nunca una por pedido. No se hizo con un `GroupBy` anidado dentro de la agrupación para no depender de
  cómo lo traduzca EF6 sin poder medirlo. En la lista de pendientes (la de la app) no hay nada servido y esa consulta no se lanza. Si
  falla, ELMAH «[Sugerencia 1551]» y la lista sale igual con «Salió» vacío.

### «Salió» en las notas de entrega: el día en que se procesó la nota (sugerencia 1665, 11/12/26)
Paloma: los pedidos en «Nota de entrega» tenían «Salió» vacío aunque ya habían salido (con número de seguimiento), porque una nota no
tiene albarán. Aprobado por Carlos 11/12/26.
- **El dato**: la fecha de la fila de la línea en `NotasEntrega` (`NºOrden` = `LinPedidoVta.Nº_Orden`, `Fecha`). La escribe
  `ServicioNotasEntrega` (`DateTime.Now`) en el MISMO paso en que pasa la línea a −2 (`NOTA_ENTREGA`) y dentro de su transacción (incidencia
  1629): Facturar rutas, `FacturarPedido`/etiqueta/picking con nota, «Entregar ahora» y la recogida del vendedor (#855). Estado −2 = nota
  ya procesada; antes de procesarse sus líneas están en curso o pendientes y siguen sin «Salió».
- **Descartados**: `Fecha_Entrega` (es la PREVISTA; en una nota de ruta no dice cuándo salió de verdad, y algunas de #542/#855 nacen a
  31/12/2099), `Fecha_Albarán` (null en las notas), `EnviosAgencia` (no todas las notas van con envío: «Entregar ahora», reparto propio
  sin envío, recogidas) y `ExtractoRuta.Fecha` (solo en rutas propias).
- **Regla pura** `EstadoLineasListaPedidos.FechaSalida(estado, fechaAlbaran, fechaNotaEntrega)`: 2/4 → fecha de albarán (como siempre),
  −2 → fecha de la nota, otro estado → nada. Sin fila en `NotasEntrega` (p. ej. una nota vieja que no la tuviera) no se inventa: esa línea
  no cuenta en «Salió». Si una línea tiene varias filas, la última (`MAX`). Mismo formato de siempre (un día, varios, tooltip con líneas
  por día; las horas distintas de la misma nota son un solo día).
- **Sin consultas nuevas**: va en LA MISMA consulta de los días de salida (`LeerDiasSalida`), con una subconsulta correlacionada por
  `Nº_Orden` solo para las líneas −2 (el PK de `NotasEntrega` empieza por `NºOrden`: seek). El SQL que genera EF6 se comprobó contra
  LocalDB el 11/12/26 (una sentencia, `CASE WHEN -2 = Estado` + `MAX` sobre `NotasEntrega`). En la agrupación por pedido no cambia nada.
- Vale para cualquier tipo de nota (Entrega, Recogida, Cobro): en una recogida es el día en que se procesó.
- Contrato aditivo: mismos campos (`diasSalida`, `textoSalio`, `detalleSalio`). Nesto (`ClienteComercial.xaml`) solo pinta `textoSalio`
  y el tooltip: no cambia. NestoApp no usa estos campos.
- Tests: `EstadoLineasListaPedidosTests` (`FechaSalida_*`) y `PedidosVentaListadoTests` (nota salida, nota sin salir, nota sin fila en
  `NotasEntrega`, mezcla con facturado y pedido normal en la misma lista; sigue siendo dos lecturas de `LinPedidoVtas`).

## Quién puede ver, buscar y modificar un pedido (02/12/26)
Hasta hoy cualquier token de empleado o vendedor podía abrir, modificar o borrar cualquier pedido, y `CabPedidoVta.Usuario` (que viene del
CUERPO y se pisa en cada PUT) no decía quién lo creó. Decisión de Carlos (02/12/26):
- **Crear**: como siempre, cualquiera para cualquier cliente (un cliente de otro vendedor llama a la centralita y se le coge el pedido).
- **Modificar o borrar**: (a) su vendedor (cabecera o vendedor de grupo, `VendedoresPedidosGruposProductos`) o el jefe de su equipo
  (`VendedoresEquipo`); (b) quien lo CREÓ; (c) cualquiera del grupo **Tiendas** (el cliente va a la tienda); (d) **Almacén, Facturación,
  Administración, Dirección e Informática**. Compras NO. Los demás, no. Ejemplo de Carlos (tests con nombre propio en `PermisosPedidoTests`):
  un cliente de David llama, le atiende María José y le coge un pedido: María José puede ampliarlo o modificarlo (lo creó), David también
  (es el vendedor); Lidia o Jesús, no.
- **Listas**: cada uno ve los suyos, y «los suyos» incluye los que CREÓ aunque el vendedor sea otro. **Búsqueda** por cliente o teléfono:
  Tiendas y los grupos de oficina de (d) encuentran los de cualquiera (y pueden abrirlos y modificarlos); el resto, también la
  centralita, solo los suyos (vendedor/equipo o creador).
- **Encendido**: una semana EN SOMBRA (no bloquea; apunta quién habría sido rechazado) y luego el interruptor, tras repasar la sombra.

### Corte 1: quién creó el pedido (`dbo.PedidosVentaCreadores`)
- Tabla fuera del EDMX, `Scripts/PermisosPedidos_PedidosVentaCreadores.sql` (sa, idempotente; GRANT SELECT e INSERT): `Numero`, `Empresa`,
  `Usuario` (SIN dominio, como `PedidosVentaController.UsuarioSinDominio`, sin espacios), `Fecha`, `Origen` («Token /ruta», «Solicitante»,
  «Cabecera (sin token)»). PK (Numero, Empresa) e `IX_PedidosVentaCreadores_Usuario (Usuario, Numero) INCLUDE (Empresa)`.
- Se apunta en `NVEntities.SaveChanges`/`SaveChangesAsync` (`RegistroCreadorPedido`, `Infraestructure/PedidosVenta/Permisos/`): las
  cabeceras `CabPedidoVta` en estado Added se miran antes de grabar y, justo después, un INSERT por la MISMA conexión del contexto (dentro
  de su transacción si la hay; nada de otra conexión, MSDTC). `IF OBJECT_ID(...) IS NOT NULL AND NOT EXISTS (...)`: sin la tabla no hace
  nada. try/catch a ELMAH «[Creador del pedido]»: nunca rompe el alta. Sin `DbContextTransaction` ni `TransactionScope`, el INSERT va justo
  después del commit de EF (si fallara, el pedido queda sin fila y vale la primera línea).
- Quién: el forzado por el contexto (`NVEntities.CreadorPedidosNuevos`: SOLO las autorizaciones, que ponen al SOLICITANTE, no a quien
  autoriza) → el usuario del TOKEN (`Thread.CurrentPrincipal`, que sigue al flujo async, o `HttpContext.Current.User`) → sin token
  (Hangfire, jobs) el `Usuario` de la cabecera.
- Caminos cubiertos (todos crean por EF y pasan por `SaveChanges`): POST de PedidosVenta (y por él la tienda/TNV `api/Pedidos/Cliente`,
  autorizaciones, pedido nuevo al ampliar uno en preparación, pedidos de cursos y de formación), `CursosPlantilla`, `FacturacionCursoEvento`,
  notas de entrega pendientes, notas de cobro, abonos de recogida, recogidas solicitadas y `GestorCopiaPedidos` (copiar factura y
  rectificativas). NO cubiertos: los pedidos de Nesto viejo y de procedimientos almacenados, y el traspaso a la empresa espejo
  (`ServicioTraspasoEmpresa`, INSERT a mano; conserva el número y la lectura busca por número, así que sigue valiendo la fila del original).
- `ReglaCreadorPedido` (pura): la tabla; si no hay fila (anteriores al 02/12/26 o fuera de la API), el `Usuario` de la línea más antigua
  (`LinPedidoVta.FechaCreacion` —NULL en las históricas—, luego Nº de orden); si tampoco, desconocido. `LectorCreadorPedido.Leer`: UNA
  consulta para las dos cosas.

### Corte 2: modificar y borrar, EN SOMBRA (interruptor `PedidoVenta.PermisosModificar`)
- `ReglaAccesoPedido.PuedeModificar(usuario, pedido, acción)` (pura), con su `Razon` («Su vendedor», «Jefe de equipo del vendedor», «Lo
  creó», «Tiendas», «Grupo Almacén»…) o su `Motivo` de usted: «El pedido N es de V y lo creó C: solo ellos, su jefe de equipo, las tiendas,
  Almacén, Administración o Dirección pueden modificarlo.» (sin creador conocido: «…: solo su vendedor, su jefe de equipo, quien lo creó…»;
  al borrar, «borrarlo»). Sin usuario (proceso interno sin token) = sí: las rutas HTTP exigen `[Authorize]`. Cliente de la tienda = no.
- Identidad SIEMPRE del token (`ServicioPermisosPedido`): usuario sin dominio, grupos con `IsInRoleSinDominio`, vendedor del claim
  «Vendedor» (NestoApp) o del parámetro «Vendedor» PROPIO de Nesto (`LeerParametroSinDefecto`: sin caer en «(defecto)»), y su equipo con
  `VendedoresEquipoString`; vendedor y equipo en caché 5 minutos y leídos bajo `TransactionScope(Suppress)`. Nunca `pedido.Usuario`.
- Dónde: `PUT api/PedidosVenta` (al principio, tras el 404, con `PrincipalParaValidacion()`), y por él unir pedidos (los dos PUT de
  `PersistirUnion`), el pedido en preparación que se amplía (`SepararDelPut` y la respuesta de Almacén a una ampliación) y el cambio de
  cliente; `DELETE api/PedidosVenta`; `CambiarClienteDelPedido` (`POST …/CambiarCliente` y el paso de pedidos del cambio de forma fiscal).
  NO cubiertos, a propósito: Retener/Liberar/AvisarLogistica (su flujo de vendedor y almacén), fecha de entrega y «servir lo pendiente» de
  una nota, pago a plazos, prepagos, facturar lo servido (es de Facturación) y `PonerDescuentoTodasLasLineas` (GET que solo calcula, no
  graba).
- Interruptor ParametrosUsuario empresa 1, «(defecto)», `PedidoVenta.PermisosModificar` (`InterruptorPermisosPedido`, caché 2 min, no crea
  filas, lectura bajo Suppress): sin fila, vacío o «sombra» (o cualquier otro valor) = **SOMBRA**; «1» = **BLOQUEA** (403,
  `NestoBusinessException` con `error.code` = `PEDIDO_AJENO` y el motivo en `error.message`); «0» = apagado del todo (ni calcula ni apunta).
  Si algo falla al calcular, deja seguir (ELMAH «[Permisos de pedidos]»).
- **Leer la sombra**: ELMAH, líneas «[Permiso de pedido en sombra] USUARIO (grupos; vendedor X) habría sido rechazado al MODIFICAR/BORRAR el
  pedido N del vendedor V, creado por C (primera línea): motivo». Una por usuario + pedido + acción y día (en memoria del proceso: tras un
  reciclado puede repetirse). Repasar durante la semana quién sale (¿falta algún grupo?, ¿algún vendedor sin parámetro «Vendedor»?,
  ¿creadores «(primera línea)» que no cuadran?) y, si todo es correcto, poner «1».
- `GET api/PedidosVenta?empresa&numero` lleva, ADITIVOS, `PuedeModificar` (bool?) y `MotivoNoPuedeModificar` (texto), con la misma regla
  y también en sombra, para que Nesto y NestoApp vayan pintándolo. Null = no calculado (apagado, cliente de la tienda, fallo): tratarlo
  como «sí». Cuesta dos consultas por clave (grupos y creador) más la identidad en caché.

### Corte 3: listas y búsqueda
- Listas: `GET api/PedidosVenta?vendedor=` (pendientes), `?vendedor=&cliente=` (ficha) y `?vendedor=&estado=` (presupuestos) añaden, cuando
  se filtra por vendedor, los pedidos CREADOS por el usuario del token. Cómo queda la consulta: ANTES, una consulta corta
  (`PedidosCreadosPorUsuario`: `SELECT TOP (500) Numero FROM PedidosVentaCreadores WHERE Usuario = @Usuario AND EXISTS (línea pendiente
  / en ese estado)`, o `JOIN CabPedidoVta … AND [Nº Cliente] = @Cliente`, por el índice de Usuario); con la lista vacía (o sin la tabla, o
  sin usuario) la consulta de la lista es EXACTAMENTE la de antes; con números, la condición de vendedor pasa a
  `(Vendedor IN (…) OR EXISTS (grupos…) OR Número IN (n1, n2…))` (`FiltroPedidosDelUsuario`), un IN de constantes cortas sobre la clave.
  En presupuestos es el mismo left join con `OR Número IN (…)` (un UNION duplicaría las líneas y sus importes).
- `GET api/PedidosVenta/Buscar?empresa=1&texto=…` → `List<ResumenPedidoVentaDTO>` (el de la lista; los 50 más recientes, sin filtrar
  por estado). `ReglaBusquedaPedidos.Clasificar`: solo cifras (con espacios, puntos, guiones, paréntesis o «+») y 9 o más quitado el
  34/0034 = teléfono (las 9 últimas, `LIKE` contra `Clientes.Teléfono` sin espacios, puntos ni guiones); menos cifras = número de cliente
  exacto; con letras, trozo del nombre de 3 caracteres o más; si no, 400 de usted. Hasta 50 clientes de esa empresa. Alcance
  (`ReglaBusquedaPedidos.Alcance`, decidido con el token, sin parámetro vendedor): Tiendas y grupos de oficina → cualquiera; los demás →
  su equipo (cabecera o grupo) o creados por él (`PedidosCreadosPorUsuario.DeClientes`). Cerrado a clientes de la tienda (atributo de clase).
- Medición nocturna (`CatalogoMedicionConsultas`): j1 creados pendientes del usuario que más ha creado, j2 la lista de pendientes con ellos,
  j3 búsqueda por nombre con alcance de vendedor, j4 por teléfono con alcance de Tiendas, j5 el creador del último pedido.

### Huecos conocidos (para el siguiente corte)
- `GET api/PedidosVenta?vendedor=` se fía del `vendedor` que MANDA EL CLIENTE (vacío = todos): cualquiera puede pedir la lista de otro.
- `GET api/PedidosVenta?empresa&numero` (abrir un pedido por número) no comprueba nada para empleados y vendedores: solo informa con
  `PuedeModificar`.
- `CabPedidoVta.Usuario` sigue viniendo del cuerpo y pisándose en cada PUT (la auditoría de quién lo tocó el último).
- `PermitirVerTodosLosPedidos` no da permiso para modificar (no estaba en la decisión); la búsqueda tampoco lo mira.

## IVA del pedido: el del contacto, salvo «IM»/«EX» de un canal externo (pedido 929498, 28/10/26; excepción Carlos 03/12/26)
- LA REGLA (`ReglaIvaContacto`, `Infraestructure/PedidosVenta/ReglaIvaContacto.cs`, solo en el POST): el IVA de cabecera es el de la
  ficha del CONTACTO; si el pedido trae otro, se sustituye, se vacían sus `ParametrosIva` y queda en ELMAH «[IVA del contacto]». Null (sin
  IVA, «Cambiar IVA») se respeta. Caso 929498: la plantilla mandó G21 a un contacto de recargo (E52).
- EXCEPCIÓN (Carlos/Dirección 03/12/26, «Sí, abrir la excepción»; caso 932434 y novedad 1545 de Nesto): en los pedidos de Amazon en que
  Amazon recauda el impuesto del destino, Nesto (`ReglaFiscalImpuestoRecaudadoAmazon`) manda «IM» (Reino Unido) o «EX» (Suiza, Noruega,
  resto) y las líneas con tipo «EX» al 0 %; el cliente genérico de Amazon es G21 en la ficha y la API lo machacaba. Se respeta el IVA del
  pedido SOLO si (`RespetaIvaDelCanalExterno`): es «IM» o «EX» (sin mayúsculas ni espacios), el pedido trae al menos un prepago con
  `Origen = CANAL_EXTERNO` (`PrepagoDTO.Origen`, medida 3 de los prepagos: lo manda Nesto CanalesExternos en todos sus prepagos desde el
  01/12/26; un valor desconocido o a mano no cuenta) y quien llama NO es un cliente de la tienda (token con claim «cliente»). Señal
  elegida: el `Origen` del prepago, porque es explícito, solo lo pone la importación de canales externos y no depende de la cuenta
  contable ni del texto del concepto. Cualquier otro caso (G21, E52, otro IVA con prepago de canal externo, IM/EX sin ese prepago), como
  el 28/10. Con la excepción se vacían también los `ParametrosIva` que traiga el pedido (podrían ser los de la ficha) y el POST los lee de
  ParametrosIVA para «IM»/«EX». Ojo: Nesto pone «IM» a TODOS los pedidos de Reino Unido (`CanalExternoPedidosAmazon`, desde siempre), no solo
  a los que recauda Amazon; también se respetan.
- Las LÍNEAS: los importes los calcula `GestorPedidosVenta.CalcularImportesLinea` con `ParametrosIVA` (IVA de cabecera + tipo de la
  línea); sin fila, 0 % en silencio. Para no grabar un pedido con IVA de más ni uno que luego no se pueda facturar, con la excepción
  aplicada `MotivoIvaCanalExterno` exige que cada línea que no sea de texto tenga su combinación en ParametrosIVA y al 0 % (IVA y recargo);
  si no, 400 de usted ANTES de grabar: «… la combinación EX + EX no está en los parámetros de IVA (ParametrosIVA) de la empresa 1. Avise a
  Informática para que la dé de alta al 0 %…» o «… saldría con IVA: la combinación … tiene un 21 % …». COMPROBACIÓN PENDIENTE (sin mirar
  producción): que existan IM + EX y EX + EX al 0 % en ParametrosIVA de la empresa 1 (IM + EX casi seguro, los pedidos de GB llevan años
  así; EX + EX no se sabe). Si falta, el primer pedido de Suiza/Noruega dará ese 400 y la importación de Nesto lo enseñará.
- Tests: `ReglaIvaContactoTests` (regresión del 929498, la excepción y sus límites, el 0 % de la línea).

## Nesto viejo ya no mete líneas de producto en los pedidos (épica #590, Carlos 03/12/26: «Bloquear líneas ya»)
- Caso: del 1 al 2/12 entraron 17 líneas en las tiendas con descuentos de «Black Friday 2026» ya caducada (DescuentosProducto con FechaHasta
  30/11): Nesto viejo (VB6, directo a la BD, `APP_NAME()` = 'Nesto') no mira las fechas; Nesto (Ventas › Pedidos) va por la API, que sí.
- `Scripts/Issue590_LinPedidoVta_BloqueoNestoViejo.sql` (sa, tras `Issue590_fnEsNestoViejo.sql`; SIN LANZAR a 03/12/26): disparador
  `trgLinPedidoVtaNestoViejoLineas` (AFTER INSERT, UPDATE) sobre `dbo.LinPedidoVta`. Bloquea el INSERT de Nesto viejo (`fnEsNestoViejo() = 1`,
  `TRIGGER_NESTLEVEL() = 1`) con alguna línea `TipoLinea = 1` y `Cantidad > 0`: ROLLBACK de la sentencia y «Las líneas de pedido ya solo se
  pueden meter desde Nesto (Ventas › Pedidos). Si no puede hacer algo allí, avise a Informática.». No bloquea: negativas (abonos de Alfredo y
  Santiago), texto/cuenta contable/inmovilizado, UPDATE, DELETE, lo anidado de otros disparadores, la API, SSMS, sa ni los jobs.
- Mecanismo común de #590: `ParametrosUsuario` «(defecto)» `NestoViejo_LineasPedido_Modo` = `Bloqueo` (empieza así) | `Sombra`;
  excepción por usuario `NestoViejo_LineasPedido` = '1' (queda 'Permitido'); rastro en `dbo.NestoViejoSombra` (Operacion 'LineasPedido',
  Detalle con «Pedido por: …», el principio del lote del cliente por `sys.dm_exec_input_buffer` de su propia sesión, para distinguir una línea
  a mano de un `prd…`). Apagado total: `DISABLE TRIGGER dbo.trgLinPedidoVtaNestoViejoLineas ON dbo.LinPedidoVta`. Se pone «First» en INSERT
  si ningún otro lo es (se repone en cada lanzamiento: ALTER TRIGGER quita el orden).
- El UPDATE nunca se bloquea, pero el que convierte una línea en producto con cantidad positiva se apunta como 'Sombra' («RELLENA»): si Nesto
  viejo diera de alta la línea vacía y la rellenara después, el INSERT no pararía nada y se vería ahí.
- Riesgos (en la cabecera del script, con dos consultas de comprobación de solo lectura: `sys.sql_modules` y los .xel de la sombra de
  escrituras de #590): TRIGGER_NESTLEVEL solo cuenta disparadores, así que un `prd…` que Nesto viejo llama y que inserta líneas positivas se
  para igual. Candidatos sin comprobar: `prdAgruparOfertasPedido` dentro de `prdCrearAlbaranVta` (albarán desde Nesto viejo; el más serio),
  `prdInsertarCopiaLineaVta` (copiar/duplicar), partir una línea, unir pedidos, traspaso a la espejo desde Nesto viejo, abono «con cambio»
  en una sola sentencia.
- Otros bloqueos de #590 (mismo patrón, `Scripts/Issue590_*_BloqueoNestoViejo.sql`): QuitarPicking, Inventario, DireccionesClientes,
  VendedorClientes, PlazosPagoPedido, FormaPagoYCccPedido, LineasOtroAlmacen (también sobre LinPedidoVta: UPDATE/DELETE de las tiendas en
  líneas de otro almacén), Facturas; el fin de mes, en `Issue898_FinDeMesNestoViejo_y_POEntera.sql` (facturacion-contabilidad.md).

## Regalo de bienvenida en el primer pedido de cada cliente (NestoAPI#912, Carlos 03/12/26)
- Es una PROPUESTA, no una línea que añada la API: Nesto (plantilla de venta y pedido nuevo) y NestoApp (plantilla) la leen de UN sitio,
  `GET api/PedidosVenta/RegaloPrimerPedido?empresa&cliente&contacto&almacen&pedido` (`PedidosVentaRegaloPrimerPedidoController`, `[Authorize]`,
  cerrado a clientes de la tienda; solo lectura), y pintan la línea; el vendedor la ve y puede quitarla, y si la quita no vuelve sola en ese
  pedido (lo lleva el cliente: pregunta una vez). Ni el POST/PUT, ni la tienda online, ni la app de clientes ni Amazon la añaden.
  200 `RegaloPrimerPedidoDTO` {Producto, Texto (nombre), Cantidad 1, Precio (PVP de ficha), Descuento 1 (tanto por uno, el descuento de
  producto que el motor ya da a las MMP), AplicarDescuento true, Iva, Familia, Grupo, Subgrupo, Motivo «Regalo de bienvenida por su primer
  pedido», Almacen, Disponible} o 204. `contacto` no cambia nada (cuenta el cliente entero); `almacen`: el del pedido, para el disponible (sin
  él, todas las sedes); `pedido` opcional al modificar uno guardado (cuentan solo los anteriores a él). `HayStock` y `AvisoStock` se quitaron
  el 03/12/26: sin disponible ya no hay propuesta.
- No va como una «sugerencia de oferta» más (`POST …/OfertasSugeridas`): esas se recalculan con cada cambio del pedido (volvería tras quitarla,
  contra la decisión de Carlos), dependen de su interruptor y de la caché por huella, y se apoyan en que el pedido ya tenga líneas.
- Producto por DATO: ParametrosUsuario empresa 1 «(defecto)» `PedidoVenta.ProductoBienvenida` (`RegaloPrimerPedido.CLAVE`, caché 60 s); vacío o
  sin fila = APAGADO. `Scripts/Issue912_ProductoBienvenida.sql` crea la fila vacía; Carlos la enciende con «39322» (PLANNING NV, MMP, PVP 4 €).
  Producto nulo, sin ficha o con Estado null → no se propone (`ReglaRegaloPrimerPedido.EsVendible`).
- «Primer pedido» (`RegaloPrimerPedido.EsPrimerPedido`): el cliente, con CUALQUIERA de sus contactos y con sus fichas equivalentes
  (`ClientesEquivalentes.Todas`, #876), no tiene ninguna línea con TipoLinea 1 y Estado >= -1 en la empresa ni en la espejo (3); con `pedido`
  > 0, solo las de pedidos con número menor. UNA consulta (`RepositorioRegaloPrimerPedidoSql.Sql`: TOP (1), NOLOCK, por Empresa + Nº Cliente con
  parámetros char(10), sin ORDER BY: corta en la primera línea), fuera de la transacción de quien guarda. Si falla: «no es el primero» + ELMAH.
- Validación (lo de verdad exacto): `RegaloPrimerPedido.Exencion` = UNA unidad si el pedido lleva el producto de bienvenida DE REGALO (línea de
  producto a base 0 sin oferta, `ValidadorRegaloSinStock.EsRegalo`) y es el primer pedido (caché de 10 s solo para no repetir la consulta en la
  misma validación; el GET no la usa). `ValidadorMuestrasYMaterialPromocional` resta esa unidad del importe (si la ficha es COS/MMP) y de las 10
  unidades; `ValidadorRegaloPrimerPedido` (aceptación, segundo de la lista: el último da el motivo cuando nadie acepta) acepta el producto solo
  si va exactamente UNA unidad de regalo (vale aunque la ficha no sea cosmética). Dos unidades: la segunda cuenta como siempre. Un pedido
  posterior: cuenta entero. Sin parámetro, ni una consulta (solo se mira si el pedido lleva algún regalo).
- **Sin disponible, ni se ofrece** (decisión de Carlos 03/12/26: «Si no hay stock, no se tiene ni que ofrecer, directamente como si no
  existiera… Más que sin stock, es sin stock DISPONIBLE. Si tengo 1 en stock y 1 pendiente de entregar, tampoco lo ofrecemos»): el GET
  contesta 204 si el disponible del producto en `almacen` (sin él, las sedes) es menor que 1. Es el MISMO disponible que usa el validador
  duro de regalos sin stock (`ValidadorRegaloSinStock`, #529): `IServicioPrecios.BuscarStockDisponibleParaRegalar` = stock de las empresas 1 y 3
  − pendiente de entregar (Estado -1 y 1) + reposición pendiente. Así nunca se propone algo que la validación luego rechace (el validador puede
  mirar todas las sedes en los modos que no son «Según vaya entrando», que da igual o más). Un producto ficticio no lleva stock y se propone
  siempre, como en ese validador. Con `pedido` > 0 (modificar uno guardado), lo que ESE pedido ya tiene pendiente del producto en ese almacén
  se le devuelve al disponible (`RepositorioRegaloPrimerPedidoSql.SqlPendientesEnElPedido`, NOLOCK): su propia línea no se resta a sí misma;
  si no se puede leer, 0 (lo estricto) y ELMAH.
- Si el pedido ya lleva la línea y el disponible se agota después, se queda como hasta ahora: la exención del 5 % no cambia; al volver a
  guardar con unidades nuevas lo frena el validador duro de regalos sin stock (400, el vendedor lo quita), y si falta en el picking, como es
  una MUESTRA (MMP), al terminar se quita del pedido (`GestorMuestrasSinStock`, «Faltas al terminar el picking»), sin dejar pendiente, si sale
  algo más que muestras. En un pedido de tienda (REI/ALC) la regla de «Muestras o regalos sin stock» solo quita las que frena
  `ValidadorMaterialPromocional`, no las del validador duro.
- Tests: `RegaloPrimerPedidoTests` (5 % justo con el planning, segundo pedido, dos unidades, apagado, ficha no cosmética, equivalentes,
  nulo, sin disponible → 204 y con disponible → 200, «1 en stock y 1 pendiente → no se propone», su propia línea al modificar, ficticio, 400).

## «Entregar ahora» una nota de entrega que se da en mano (sugerencia 1608 de Paloma, incidencia 1607, 04/12/26)

Caso real: la nota NE931675, que creó sola `CreadorNotaEntregaPendiente` (#542) con lo pendiente ya facturado del pedido 931633 (almacén ALC,
línea en curso, `YaFacturado`, sin picking, fecha de entrega 31/12/2099). Paloma entrega el producto en mano en la tienda y no podía cerrar
la nota: «Crear albarán» de una nota va a `FacturarPedido` con `SaltarPacking`, y `ObtenerNotaEntregaSinPicking` exige fecha de entrega
hasta hoy («Sin líneas para facturar…», ese mensaje NO cambia); y guardar la nota con otra fecha da «No se puede ampliar una nota de entrega»
(desde el 29/12/26, un 400 que dice qué se ha cambiado: ver «Cambiar la entrega de una nota de entrega»).
Decisión de Carlos 04/12/26: «Sí, con impresión».

- **API**: `POST api/PedidosVenta/{empresa}/{nota}/EntregarAhora` (vive en `FacturacionRutasController.EntregarNotaAhora`, con ruta `~/`,
  para no engordar `PedidosVentaController` y usar su gestor y sus permisos). Mismos permisos que `FacturarPedido`
  (`TienePermisosFacturarPedido`: Almacén, Dirección, Tiendas y Administración). En un paso: la fecha de hoy a las líneas EN CURSO de la nota
  (núcleo `GestorFechaEntregaNotas.AplicarFecha`, el mismo de `PonerFecha`: fecha, usuario y fuera el aviso de «sin fecha») y el proceso de
  siempre de la nota (`GestorFacturacionRutas.FacturarRutas` → `ServicioNotasEntrega`: estado −2 y baja de stock de lo `YaFacturado`). La
  fecha NO se guarda aparte: va en el mismo `SaveChanges` que el proceso de la nota y, desde la incidencia 1629 (10/12/26), ese `SaveChanges`
  y la baja de stock (`prdExtrProducto`) van en LA MISMA transacción de `ServicioNotasEntrega`: o se hace todo o no se cambia nada (antes el
  procedimiento iba después y fuera, y una tienda sin stock dejaba la nota a medias; ver la sección de la incidencia 1629). 200 con la respuesta de
  `FacturarPedido`; 400 de usted con el motivo si no se puede o si el proceso falla («No se ha podido dar por entregada la nota N. …»).
  No imprime: el servidor solo imprime para usuarios sin dominio (Ariadna) y Nesto imprime después.
- **Regla** `ReglaEntregarNotaAhora` (pura, con `EstadoNotaPacking`, que ahora también lee `TieneLineasEnCurso`): se puede solo si es una
  nota de ENTREGA (sin fila = Entrega; recogida y cobro no), con líneas en curso, ninguna con picking (esas van por el picking y el packing),
  sin envío grabado (`EnviosAgencia.Estado >= 0`: ya va con un envío de agencia o del reparto propio, también si está en una furgoneta) y que
  no sea de una ruta del reparto propio (al procesarla, `AsegurarParada` le crearía la parada al repartidor: esa la entrega él y se procesa
  en Facturar rutas). `IGuardiaNotaSinPacking.MotivoNoEntregarAhora` la lee de la BD.
- **Nesto**: botón «Entregar ahora» en el panel de la nota del detalle (junto a «Ver nota» / «Imprimir nota»), visible solo en una nota de
  entrega grabada con líneas en curso, ninguna con picking, y para los grupos que facturan. Una confirmación («Se va a dar por entregada la
  nota N: se da de baja del stock lo que ya estaba facturado. ¿Continuar?»), la llamada, la impresión de la nota (lo mismo que «Imprimir
  nota», 2 copias, sin volver a preguntar) y la recarga del pedido. Si la impresión falla, la nota queda entregada y se dice.
- Tests: `ReglaEntregarNotaAhoraTests`, `FacturacionRutasControllerEntregarAhoraTests` (hoy solo a lo en curso, fuera el aviso, permisos,
  400 sin tocar nada, proceso que falla, y regresión del mensaje «Sin líneas para facturar» del camino viejo); en Nesto,
  `DetallePedidoViewModelEntregarNotaAhoraTests`.

## Nota de entrega que se queda a medias: todo o nada y «Terminar entrega» (incidencia 1629, 10/12/26)

Caso real (datos aparte, fuera del repo): «Entregar ahora» de una nota de una tienda (ALC, tres líneas `YaFacturado`, sin picking) respondió
400 y dejó la nota A MEDIAS: las líneas en −2 con la fecha de hoy y tres filas en `PreExtrProducto` (diario `_EntregFac`, estado 0,
`LinPedido` = la línea) sin apunte en `ExtractoProducto`, así que el stock no bajó. La segunda pulsación dijo «no tiene nada en curso que
entregar». Nada en ELMAH.

- **Causa** (por el código, sin mirar la BD): `ServicioNotasEntrega` guardaba (−2, ubicaciones, `PreExtrProducto`, ExtractoRuta) con
  `SaveChanges` y DESPUÉS llamaba a `prdExtrProducto` fuera de toda transacción. El procedimiento comprueba el stock negativo
  (`prdComprobarStockNegativo`, «Se quedaría un stock negativo», RAISERROR 16) ANTES de abrir la suya: la tienda no tenía stock de lo que
  se estaba recibiendo y el fallo dejaba lo guardado. Afectaba a TODOS los caminos de `ServicioNotasEntrega` (Facturar rutas,
  `FacturarPedido` / etiqueta / picking con nota, Entregar ahora); la recogida del vendedor (#855) ya iba dentro de una transacción suya.
  Además el procedimiento contabiliza el diario ENTERO: las filas atascadas las barría la siguiente nota con algo ya facturado de cualquier
  almacén (terminándolas sin rastro si ya había stock) o la hacían fallar a ella.
- **Sin ELMAH**: `GestorFacturacionRutas.DetectarSeveridad` lo bajaba a Warning si CUALQUIER mensaje de la `SqlException` era de clase < 11
  (los PRINT del procedimiento cuentan como errores de clase 0) o de estado 2/3 (también el 266 de la transacción). Ahora
  `SeveridadSql`: solo mensajes informativos = Warning como siempre; si hay un error de clase ≥ 11, manda su estado (2 = Warning, 3 = Info,
  la convención de los RAISERROR de negocio) sin contar 266/3902/3903; si no, Error → ELMAH.
- **Todo o nada**: `ServicioNotasEntrega.Procesar` abre su transacción (`IBdNotaEntrega.Abrir`; si ya hay una de fuera, se usa esa y la
  confirma quien la abrió), comprueba antes el stock (`ReglaBajaStockNota`, la lectura de la novedad 1619 movida a
  `LectorStockAlmacenSql.LeerStockSiNoAdmiteNegativo`: null si el almacén admite negativo, con `UPDLOCK, HOLDLOCK`; solo empresa 1, porque
  el stock de ALG es 1 + 3 y en la 3 sola puede salir negativo con físico) y, sin stock, 400 de usted SIN tocar nada: «No se puede dar por
  entregada la nota N: en Alcobendas no hay stock de X (P) (hacen falta 1 unidad). Reciba antes la reposición (o el producto) en el almacén y
  vuelva a intentarlo. No se ha cambiado nada.» (aviso, no ELMAH). Si aun así falla el procedimiento, se deshace todo, EF olvida lo que había
  guardado en el contexto (`OlvidarCambiosSinGuardar`, para que el siguiente pedido del lote no lo vuelva a guardar) y el mensaje dice lo
  mismo o «No se ha podido dar de baja el stock de la nota N: … No se ha cambiado nada: puede volver a intentarlo.» (con el error dentro para
  ELMAH). El controlador de Entregar ahora devuelve ese texto tal cual, sin los «Inner».
- **Solo su traspaso**: la baja va por `ServicioExtractoProducto.ContabilizarDiarioDelTraspaso` (exige transacción): aparta las demás filas
  del diario con `ApartadoTraspasosSql` («RepoEscond», el de #553), llama al único punto de `prdExtrProducto` y las devuelve. Cambio de
  comportamiento: una nota ya NO barre las bajas atascadas de otras; esas se terminan a mano (abajo).
- **Terminar una nota a medias**: `POST api/PedidosVenta/{empresa}/{nota}/TerminarEntrega?ensayo=true` (ensayo por defecto; en
  `FacturacionRutasController`, permisos de `FacturarPedido`). Se eligió un endpoint aparte y no «volver a pulsar Entregar ahora» porque se
  puede ver antes qué hará, vale para las notas a medias de cualquier camino (no solo de Entregar ahora) y no cambia lo que hace Entregar
  ahora; el botón de Nesto solo sale con líneas en curso. Lee (con bloqueo) las filas `_EntregFac` de las líneas de la nota
  (`RepositorioNotasAMediasSql`), y `ReglaTerminarNotaAMedias` da 409 si una línea no está en −2, si alguna YA tiene apunte en el extracto
  (otra baja la duplicaría), si está apartada (estado < 0), si no van todas en un único traspaso o si el traspaso tiene filas que no son de la
  nota. Sin stock, el mismo 400 de antes. Sin filas pendientes: «no hay nada que terminar» (idempotente: el procedimiento borra lo que
  contabiliza). De verdad: `ContabilizarDiarioDelTraspaso` de ese traspaso y rastro en `Modificaciones` (Tabla `NotaEntregaTerminada`).
- **Entregar ahora sobre una nota a medias**: `EstadoNotaPacking.LineasAMedias` (líneas en −2 con fila en `_EntregFac`) y
  `ReglaEntregarNotaAhora` dice «La nota N ya consta como entregada, pero la baja de stock de N líneas se quedó a medias. No la vuelva a
  entregar: avise a Informática para terminarla.» en vez de «no tiene nada en curso».
- **Buscar otras**: `Scripts/Consulta_NotasEntregaAMedias.sql` (solo lectura, sin lanzar): las líneas a medias con su diagnóstico, una fila
  por nota y lo que quede en el diario sin línea de pedido. Mientras siga publicada la API de antes, otra nota con algo ya facturado se las
  puede llevar (o fallar por ellas).
- **Otros sitios con `PreExtrProducto` + `prdExtrProducto`** (revisados, sin cambiar): kits (`UbicacionService.PersistirMontarKit`),
  `MovimientoTraspasoStockSql` (almacenes ficticios, productos incompletos, diferencias de reposición), `PreparacionReposicion`,
  `CierreReposiciones`, `EscriturasSalida`: todos dentro de su transacción y los de almacén con el apartado; los kits contabilizan el diario
  entero (sin apartado) pero en transacción, así que no se quedan a medias.
- Tests: `BajaStockNotaEntregaTests` (regla, mensajes, severidad SQL con `SqlException` de verdad), `TerminarNotaEntregaTests`,
  `ServicioNotasEntregaTests` (región «Incidencia 1629»), `ReglaEntregarNotaAhoraTests`, `FacturacionRutasControllerEntregarAhoraTests`.

## «Solo mi cartera» en la lista de pedidos de Nesto (sugerencia 1606 de Paloma, 04/12/26)

Desde el 02/12/26 («Quién puede ver, buscar y modificar un pedido», corte 3) la lista de cada uno trae también los pedidos que CREÓ aunque
el vendedor sea otro. Paloma (tienda) quiere poder ver solo los de su cartera. Decisión de Carlos 04/12/26: una casilla, desmarcada por
defecto; no cambia permisos ni la búsqueda («Buscar en todos los pedidos» sigue igual).

- **API**: parámetro nuevo `soloCartera` en `GET api/PedidosVenta?vendedor=…&soloCartera=true` y `?vendedor=…&estado=-3&soloCartera=true`
  (sobrecargas nuevas `GetPedidosVenta(vendedor, soloCartera)` y `GetPedidosVenta(vendedor, estado, soloCartera)`; las de siempre las llaman
  con false). Con él, no se añaden los creados (`FiltroPedidosDelUsuario.CreadosSegunCartera`: ni se lee `PedidosVentaCreadores`, la
  consulta es la de antes del 02/12/26: vendedor del equipo o de sus grupos de productos). Sin él, NestoApp, TNV y Nesto no notan nada:
  test de enrutado con el selector real de Web API (`PedidosVentaControllerSoloCarteraTests`, cada consulta a su acción). Se eligió el
  parámetro y no un campo en el resumen porque «es de su cartera» incluye los grupos de productos del equipo, que Nesto no tiene.
- **Nesto**: casilla «Solo mi cartera» bajo «Mostrar Sólo Retenidos» (`ListaPedidosVentaViewModel.mostrarSoloMiCartera`). Al cambiarla se
  vuelve a pedir la lista (como «Mostrar Presupuestos») y se quitan las casillas que filtran en memoria; vale también con presupuestos. No se
  guarda por usuario: ninguna de las otras casillas se guarda. URL en `PedidoVentaService.UrlListaPedidos` (sin marcar, la de siempre).

## Pagar todo y servir lo que falta en una tienda (novedad 1564, 10/12/26)

Caso: en la tienda de Alcobendas (almacén ALC) se venden 41 unidades y solo hay 12. La clienta paga todo, se lleva las 12 y el resto se le
sirve después. Hasta hoy se escribía a mano la columna «recoger» en Nesto viejo. Decisiones de Carlos (10/12/26):
- **Permitido**: pagar todo, llevarse lo que hay y servir el resto desde Algete por ruta o recogiéndolo en la tienda.
- **Prohibido**: retener unidades ya facturadas para servirlas «cuando la clienta quiera», y enviar por ruta cuando la tienda tiene stock de
  todo (400 `ReglaRecogerTienda.MENSAJE_HAY_STOCK`: «Hay stock en la tienda para todo el pedido. Si hay que enviarlo por ruta, hágalo como un
  pedido del almacén de Algete.»).
- **Recoge en tienda**: la nota se queda en ALC con la fecha de la siguiente reposición ALG → ALC.
- **Ruta**: la nota nace en ALG, con fecha y «servir en cuanto haya stock» (todo junto, como #688).
- **Nesto viejo**: escribir «recoger» a mano queda solo para Alfredo y Santiago, y se mide (script de abajo).

- **API**: `POST api/PedidosVenta/{empresa}/{pedido}/PagarTodoYServirLoQueFalta` con `{Entrega: "Ruta"|"RecogeEnTienda", Ensayo}` (ensayo
  por defecto `true`; vive en `PedidosVentaRecogerTiendaController`, la lógica en `Infraestructure/PedidosVenta/PagarTodoYServirLoQueFalta.cs`).
  Solo Tiendas, Almacén, Administración, Dirección e Informática (403); `[CerradoAClientesTienda]`. Responde
  `ResultadoPagarTodoYServirLoQueFaltaDTO`: por línea Cantidad, Disponible, SeLleva, Queda y el Recoger que tenía; totales; `Mensaje` de
  usted (en el ensayo, para confirmar; de verdad, lo hecho y el paso siguiente: crear el albarán y la factura de siempre); `Avisos`;
  `RutaNota` y `LlegadaEstimada`. 400 si: falta la entrega, `NotaEntregaAutomatica` no está encendida (lo que falta se facturaría sin nota),
  presupuesto, nota de entrega, sin líneas vivas, líneas en más de un almacén o fuera de ALC/REI, hay stock para todo, o «Ruta» con la ruta
  de la ficha vacía o de recogida (AM, ALC, REI). 404 si no existe. 409 `PEDIDO_CAMBIADO` si una línea cambia entre la lectura y la escritura.
- **Qué escribe**: solo `LinPedidoVta.Recoger` (= Queda) de las líneas vivas, con un `UPDATE` que exige que la línea siga igual (sin picking,
  sin albarán, sin facturar, misma cantidad), y una fila en `Modificaciones` (Tabla `PedidoRecogerTienda`, Anterior «Empresa e · pedido p»,
  Nuevo JSON con Entrega, Almacen, RutaNota, LlegadaEstimada y las líneas), todo en una transacción. Esa fila es la que lee después el creador
  de la nota (y la que cuenta los usos por la API). El albarán y la factura los hace el botón de siempre: `prdCrearAlbaránVta` factura todo y
  mueve el stock de Cantidad − Recoger.
- **Disponible**: el de `GestorStocks.ColorStock` en el almacén de la tienda (stock − lo pendiente de entregar de OTROS pedidos; las líneas del
  propio pedido se devuelven al cálculo), repartido por Nº de orden. Es más estricto que el stock a secas: si en la tienda hay otro pedido
  pendiente de esas unidades, no cuentan.
- **La nota** (`CreadorNotaEntregaPendiente`, #542): solo si TODAS las líneas pendientes de entregar son de UN almacén de tienda mira la
  última elección del rastro (`LectorEntregaRecogerTienda`); si no hay elección (por ejemplo, «recoger» escrito a mano) o falla la lectura,
  todo como antes. Con «Ruta»: líneas en ALG, ruta de la elección, fecha ajustada a esa ruta en Algete, todo junto y
  `AVISO_SERVIR_AL_HABER_STOCK` + «SE ENVÍA POR RUTA DESDE ALGETE: es lo que faltaba en la tienda de …». Con «RecogeEnTienda»: líneas en la
  tienda con la fecha de `ServicioCalendarioReposiciones.LeerProximaLlegada(ALG → tienda)` y «SE RECOGE EN LA TIENDA DE …: llega en la
  reposición de Algete del dd/MM/yyyy (prevista).»; sin calendario, 2099 y el aviso de sin fecha.
- **¿Las líneas de la nota cuentan para la reposición?** Sí, sin cambios: `prdRellenarReposicionStock2` suma como pendientes del destino las
  líneas de ALG/REI/ALC en estado −1 a 1 (las de la nota quedan en curso en ALC) y mete el producto aunque no tenga stock máximo.
- **PUT del pedido**: al cambiar la cantidad de una línea sin facturar, Recoger nunca queda por encima de la nueva cantidad
  (`ReglaRecogerTienda.RecogerTrasCambiarCantidad`).
- **Nesto viejo**: `Scripts/Issue1564_LinPedidoVta_RecogerNestoViejo.sql` (SIN LANZAR; requiere `Issue590_fnEsNestoViejo.sql`):
  `trgLinPedidoVtaNestoViejoRecoger` apunta en `dbo.NestoViejoSombra` (Operacion `RecogerLinea`) cada cambio de Recoger hecho desde Nesto
  viejo; empieza en Sombra (`NestoViejo_RecogerLinea_Modo`), excepciones `NestoViejo_RecogerLinea` = 1 para Alfredo y Santiago (comprobar el
  usuario de Santiago antes de lanzarlo). Medirlo: `GET api/PedidosVenta/RecogerNestoViejo?dias=30` (Dirección e Informática; lista vacía si
  la tabla no existe) o la consulta de la cabecera del script.
- **Nesto**: en el detalle de un pedido de tienda grabado con líneas vivas (todas ALC o REI) y para los grupos que facturan, «Lo que falta en
  la tienda: ( ) Lo recoge en la tienda ( ) Se le envía por ruta [Pagar todo y servir lo que falta]». Sin elegir no se puede pulsar; guarda
  lo pendiente, pide el ensayo, enseña el `Mensaje` con los avisos, confirma, escribe y recarga. «A recoger» sigue de solo lectura.
- Tests: `PagarTodoYServirLoQueFaltaTests` (regla, servicio y controlador), `CreadorNotaEntregaPendienteTests` (las dos entregas, sin
  elección, Algete y lectura que falla); en Nesto, `DetallePedidoViewModelPagarTodoTests`.

### Lo que no hay en Algete no llega en la siguiente reposición (novedad 1711, 17/12/26)

Caso: pedido 933411 de Reina, «Recoge en tienda». El mensaje decía «le llegará en la siguiente reposición de Algete a Reina (prevista el
18/12/2026)» para todo, pero el 43951 no tenía stock en ningún almacén (solo pedidos de compra para el 24/12 y el 27/12). Carlos: «hay que
cambiar el mensaje, no puede dar esa fecha».
- **LA REGLA** (`ReglaLoQueFaltaEnAlgete`, `Infraestructure/PedidosVenta/LoQueFaltaEnAlgete.cs`, pura), por producto que queda (todas sus
  líneas): con disponible en Algete (el criterio de `ColorStock`: stock de ALG, empresas 1 + 3, − lo pendiente de entregar en ALG ≥ lo que
  queda) → la siguiente reposición, como antes; sin él → pendiente de compra con la llegada a Algete de sus compras (las mismas líneas que
  «Próxima entrada», `RepositorioProximaEntradaSql.EnElAire`, con `ReglaPedidoCompraViejo`: las de más de 6 meses no dan fecha; de hoy en
  adelante; la primera fecha en la que lo que llega cubre lo que falta, contando lo que ya esperan otros pedidos de Algete) o «sin fecha
  prevista». La fecha de compra se dice aproximada y que después tiene que ir a la tienda.
- **Mensaje** (ensayo y de verdad), separando las dos cosas con sus referencias, p. ej.: «Lo que falta lo recogerá en la tienda de Reina:
  · 43748 y 40400: le llegarán en la siguiente reposición de Algete a Reina (prevista el 18/12/2026). · 43951: sin stock en Algete,
  pendiente de compra; llegada a Algete prevista hacia el 24/12/2026 (fecha aproximada) y, después, a Reina en la siguiente reposición.»
  (una línea por viñeta). Si todo está en Algete, el texto es EXACTAMENTE el de antes. «Ruta» no cambia.
- **Lecturas**: el stock de ALG con la MISMA lectura que el de la tienda (`LeerStocks(…, "ALG")`) y, solo para los productos sin stock en
  Algete, sus compras (`IRepositorioRecogerTienda.LeerComprasAlgete`, una consulta corta por producto). Si falla el stock: no se promete
  fecha («le llegará en una reposición de Algete a Reina, sin fecha prevista (no se ha podido comprobar el stock de Algete)»), aviso
  `AVISO_SIN_STOCK_ALGETE` y ELMAH; si fallan las compras: lo de compra «sin fecha prevista», aviso `AVISO_SIN_COMPRAS` y ELMAH. Nunca bloquea.
- **DTO (aditivo)**: por línea `EnAlgete` (null si se lo lleva o no se pudo mirar), `PendienteDeCompra`, `LlegadaCompraAlgete`; en la
  respuesta `ProximaReposicion` (la siguiente reposición ALG → tienda, siempre) y `HayPendienteDeCompra`. **`LlegadaEstimada`** pasa a ser
  «cuándo está TODO en la tienda»: la siguiente reposición solo si todo está en Algete comprobado; null si algo depende de una compra o no se
  pudo comprobar (no se calcula la reposición posterior a la compra: sería otra fecha encadenada sobre una aproximada). Nesto solo la
  deserializa (no la enseña): enseña el `Mensaje` y los `Avisos`.
- **Rastro**: el JSON de Modificaciones lleva además `AlgeteComprobado` y `PendientesCompra` [{Producto, LlegadaCompra}]; su
  `LlegadaEstimada` es la nueva (null si algo depende de una compra).
- **La nota** (`CreadorNotaEntregaPendiente`, «Recoge en tienda»): el comentario lo hace `ReglaLoQueFaltaEnAlgete.AvisoNota` con lo guardado
  en el rastro (lo que el usuario vio y confirmó): «SE RECOGE EN LA TIENDA DE REINA: 43748 y 40400 llegan en la reposición de Algete del
  18/12/2026 (prevista). 43951: NO HAY STOCK EN ALGETE, pendiente de compra (llegada a Algete hacia el 24/12/2026, aproximada); después irá a
  la tienda en una reposición.»; sin comprobar, «llega en una reposición de Algete (no se pudo comprobar el stock de Algete: sin fecha
  prevista).». Elección anterior a esto (sin `AlgeteComprobado`) o todo con stock: el comentario de siempre.
- **La `Fecha_Entrega` de las líneas de la nota NO cambia** (sigue la siguiente reposición, o 2099 sin calendario). Qué pasaría si se
  cambiase a 2099 o a la fecha de la compra para lo que no está en Algete, para que decida Carlos:
  - 2099 (sin fecha): al hacer el albarán desde el detalle, Nesto preguntaría la fecha de esa nota (`GestorFechaEntregaNotas.NotasSinFecha`
    busca las líneas a 2099) y alguien tendría que acordarse de ponerla cuando llegue la compra; el pedido perfecto la trata como «no
    evaluado». **Corrección (29/12/26):** `prdRellenarReposicionStock2` SÍ está en el repositorio
    (`Scripts/Issue577_PropuestaReposicionSinBloqueo.sql`): suma las líneas de estado −1 a 1 por almacén y NO filtra por la fecha de entrega.
  - La fecha de la compra (24/12): es aproximada y, sin la reposición posterior, la nota «vencería» antes de llegar a la tienda; con la
    reposición encadenada, otra fecha más sobre una estimación.
  - Recomendación: dejarla como está (decidido el 17/12: no se toca) y, si hiciera falta, una segunda fase que, al recibir la compra en ALG,
    recoloque la fecha de esas líneas con la siguiente reposición (`LectorProximaReposicionTienda`), solo después de comprobar el SP en la BD.
- Tests: `LoQueFaltaEnAlgeteTests` (caso real con dos en Algete y uno con compra el 24/12, sin compras, compra de más de 6 meses, todo con
  stock con el texto idéntico al de antes —ensayo y de verdad—, nada con stock, lecturas que fallan, la regla de la fecha de compra y el
  aviso de la nota) y `CreadorNotaEntregaPendienteTests` (comentario sin prometer la reposición y fecha de la línea sin cambiar).

### «No se lo lleva hoy»: lo que la clienta no se lleva aunque haya stock (novedad 1711, 17/12/26)

Caso: pedido 933411 de Reina. El 33253 tenía stock en la tienda pero la clienta no se lo llevaba: tenía que salir en la misma factura y
quedar pendiente. Escribieron «recoger» a mano en Nesto viejo. LÍMITE de Carlos (literal): «La opción de pagar todo e ir a recogerlo a tienda
cuando quiera la clienta, me parece bien. Pagarlo todo y que se lleve lo que quiera de tienda ahora y el resto de Algete de una vez también me
parece bien. Lo que no permitimos de ninguna manera es pagarlo todo, que se lleve una parte de tienda y el resto mandarlo de Algete poco a poco.»
- **API (aditivo)**: `NoSeLlevaHoy` en la petición, `[{NumeroOrden, Unidades}]` (sin unidades, la línea entera). Validación (400 de usted):
  línea viva de ESE pedido (sin picking, albarán ni facturar), una sola vez, unidades entre 1 y la cantidad. Por línea, Queda = máximo entre
  lo que falta por stock y lo que no se lleva (sin contar dos veces; el disponible se reparte como siempre). DTO por línea: `NoSeLleva`
  (de lo que queda, lo que tenía stock) y `Falta` (= Queda − NoSeLleva). Sin la lista (null o vacía), EXACTAMENTE lo de antes: mismas
  cuentas, mismos textos y el mismo JSON del rastro (los campos nuevos solo se añaden con la lista). La lista viaja en el ensayo y en el de
  verdad; el rastro lleva `NoSeLlevaHoy` (la lista validada) y `NoSeLleva` [{Producto, Unidades, Falta}] (lo lee la nota).
- **El 400 de «hay stock para todo»** no aplica con algo marcado. **No se lleva NADA**: con «Recoge en tienda» se permite (es «pagar todo e
  ir a recogerlo cuando quiera»; ya pasaba sin stock ninguno); con «Ruta» y stock de TODO en la tienda, 400 `MENSAJE_NADA_POR_RUTA` («La
  clienta no se lleva nada y en la tienda hay stock de todo: para enviárselo por ruta, hágalo como un pedido del almacén de Algete. Si lo va a
  recoger en la tienda cuando quiera, elija «Recoge en tienda».»), la misma decisión del 10/12; con algo que falte por stock, sí (como hoy
  sin stock).
- **Textos** (`ReglaNoSeLlevaHoy`, `Infraestructure/PedidosVenta/NoSeLlevaHoy.cs`): viñeta «· 33253: se lleva 0 de 2; quedan 2 (2 no se las
  lleva hoy aunque hay en la tienda).» (con falta: «… y N faltan en la tienda»). «Recoge en tienda»: «Lo que no se lleva hoy (33253) se queda
  en la tienda de Reina para cuando venga a recogerlo.» sin prometer reposición y, si además falta algo, el texto de 1711 debajo; a Algete
  solo se le pregunta por lo que falta. `LlegadaEstimada` = hoy si no falta nada por stock. «Ruta»: «Lo que no se lleva hoy (33253) no sale
  de la tienda: se le enviará por ruta (16) desde Algete con lo que falta, todo junto, en cuanto haya stock de todo.» (sin falta, sin «con
  lo que falta»).
- **La nota** (`CreadorNotaEntregaPendiente`): NO cambia cómo nace (una nota, misma fecha: la siguiente reposición o 2099). Comentario con
  «Recoge en tienda»: «SE RECOGE EN LA TIENDA DE REINA: 33253 (2 uds.): NO SE LO LLEVÓ y se queda en la tienda (había stock) para cuando
  venga a recogerlo. Lo demás: …» (lo demás, el aviso de siempre o el de 1711). Con «Ruta»: «SE ENVÍA POR RUTA DESDE ALGETE, TODO JUNTO: es
  lo que faltaba en la tienda de Reina y lo que la clienta no se llevó aunque había en la tienda (33253). No se sirve por partes.» Sin nada
  marcado, los comentarios de siempre.
  - **¿Da problemas la misma fecha con «Recoge en tienda»?** Lo que se queda en la tienda nace con la fecha de la siguiente reposición: si
    viene antes, «Entregar ahora» la entrega (no espera a la fecha); si no viene nunca, la nota sigue viva como cualquier «Recoge en tienda»
    (y, cuando pasa la fecha, la promesa en riesgo/pedido perfecto la podrían ver tarde: es lo mismo que ya pasa hoy si no viene a por lo
    que llegó). Sin calendario, 2099 y el aviso «SIN FECHA…», como siempre. Las unidades no se mueven con el albarán (Recoger), así que el
    stock de la tienda las sigue teniendo y la nota las tiene reservadas; la reposición no pide nada de más (pendiente = stock).
- **Nota «Ruta» nunca por partes** (`ReglaNotaRutaTodoJunto`, `GuardaNotaRutaTodoJunto`): al crear la nota con «Ruta», una fila en
  Modificaciones (Tabla `NotaEntregaRutaTodoJunto`, Anterior «Empresa e · pedido NOTA», Nuevo {PedidoOrigen, AlbaranOrigen, Almacen}) en el
  mismo SaveChanges. Para las nacidas antes, vale la última elección «Ruta» del pedido de origen (rastro `PedidoRecogerTienda`). Nunca por el
  comentario. Una consulta, y solo para notas.
  - **PUT del pedido/nota**: pasar una de estas notas a «Según vaya entrando», «Tras reponer de tiendas» o «Ahora lo que hay, el resto de una
    vez» → 400 «La nota de entrega N es lo que faltaba de un pedido pagado entero en la tienda y se envía por ruta desde Algete todo junto:
    no se puede pasar a «…». Lo que se paga todo en la tienda y se manda desde Algete sale de una vez, nunca por partes.» Todo junto (1),
    junto con lo pendiente (6) y retenido (5) sí. Sin consulta si no es nota, si el modo no cambia o si el nuevo no la parte.
  - **Retenido por falta en el picking** (#858): «ServirLoQueHay» de una de estas notas → 400 «… no se puede servir solo lo que hay. Elija
    «Esperar»: saldrá cuando esté todo.» (`ServicioRetencionesPorFalta.EsNotaRutaTodoJunto`, dos lecturas cortas solo en esa decisión).
  - Ya cubierto: «Ampliar» y unir no aceptan notas (el PUT rechaza cambiar líneas de una nota, también dentro de UnirPedidos); desmarcar
    «Servir en cuanto haya stock» solo cambia la fecha (no el modo); el picking no parte un «todo junto».
  - **Caminos por los que aún podría salir a trozos (no tocados)**: (1) Nesto viejo escribe `ServirJunto` en CabPedidoVta sin pasar por la
    API (haría falta un disparador como los de #590); (2) una falta física en el picking con la retención «todo junto» apagada
    (`Picking.TodoJuntoRetener` = 0) o en una línea que no retiene (base 0, ficticio): lo cogido sale y la falta queda pendiente, como en
    cualquier «todo junto»; (3) el «No está» con falta definitiva, que pasa por la misma retención.
- **Nesto**: en «Lo que falta en la tienda» (detalle del pedido), debajo de las dos entregas, la lista de las líneas vivas con la casilla «No
  se lo lleva hoy» (sin marcar) y las unidades (por defecto, la línea entera; se ajustan entre 1 y la cantidad). El apartado se ve aunque
  haya stock de todo (como antes: lo que decide es la API). Al recargar o cambiar de pedido, desmarcado. Las líneas son las que había al
  cargar el pedido: una línea añadida sin recargar no sale hasta recargar (si se manda una que ya no es viva, 400 de la API).
- Tests: `NoSeLlevaHoyTests` (regla, validación, sin la lista igual, rastro, servicio con las dos entregas y la nota «Ruta»),
  `CreadorNotaEntregaPendienteTests` (marca, comentarios, una nota y misma fecha), `RetencionTodoJuntoTests` («ServirLoQueHay» de la nota
  «Ruta»); en Nesto, `DetallePedidoViewModelPagarTodoTests` (lista, desmarcado al recargar, misma lista en el ensayo y de verdad, cuerpo
  sin la lista igual que antes).

## Pedidos pendientes de recoger en una tienda (sugerencia 1627 de Paloma, 10/12/26): análisis y opción (B) construida

Paloma (Alcobendas) quiere ver los pedidos con almacén ALC pendientes de que vengan a recogerlos, también las notas de entrega. Carlos
pidió probar primero un filtro «almacen:ALC» en la lista de pedidos y, si complicaba, proponer.
- **Por qué no el filtro**: la barra de la lista filtra EN MEMORIA sobre lo ya cargado, y lo cargado son los pedidos del equipo de quien
  mira (más los que creó), o todos solo con `PermitirVerTodosLosPedidos` = «1» decidido en Nesto; además `ResumenPedidoVentaDTO` no trae
  el almacén. Haría falta cambiar qué carga la lista para Paloma (permisos) y añadir el almacén al resumen: no es «fácil».
- **Lo que ya sirve**: «Pendientes de entregar» (Pedidos › cinta, Nesto#552; `GET api/PedidosVenta/PendientesEntregar?almacen=ALC`):
  todas las líneas de producto pendientes o en curso de TODOS los vendedores en ese almacén, sin restricción de grupo, con las notas de
  entrega sin entregar (sus líneas están en curso), doble clic para abrir el pedido y Excel.
- **Propuesta a Carlos**: (A) sin código, usar esa pantalla con Almacén = ALC; (B) si se queda corta, columnas aditivas en la misma
  consulta (nota de entrega sí/no, teléfono, fecha del pedido como «desde cuándo») y una casilla «Una fila por pedido».
- **Construido (B), 10/12/26**:
  - API, aditivo y en la MISMA consulta (sin N+1): `LineaPendienteEntregarDTO` gana `Telefono` (el `Teléfono` de la ficha del contacto
    de la línea, recortado; null sin ficha), `FechaPedido` (`CabPedidoVta.Fecha`), `NotaEntrega` y `NumeroNota` («NE928000», por
    `CodigoNotaEntrega.Documento`, el mismo que el código de barras; null si no es nota).
  - `GET api/PedidosVenta/PendientesEntregar/PorPedido` (mismos filtros) = `PedidoPendienteEntregarDTO`: la misma consulta agrupada en
    memoria (`ServicioPendientesEntregar.AgruparPorPedido`): cliente, contacto, nombre y teléfono de su primera línea, vendedor, almacenes
    distintos separados por «, », fecha del pedido, PRIMERA fecha de entrega, nota, número de líneas, unidades (suma de cantidades) y Bruto.
    Mismo orden que las líneas (primera fecha de entrega y pedido).
  - Excel: las tres columnas nuevas al FINAL (Teléfono, Fecha pedido, Nota de entrega); `…/Excel?porPedido=true` saca la vista agrupada
    (sin el parámetro, como siempre).
  - Nesto: columnas nuevas al final de la rejilla, casilla «Una fila por pedido» (desmarcada por defecto; la vista de líneas no cambia),
    doble clic abre el pedido en las dos vistas, «Exportar a Excel» saca la que está en pantalla, la barra de filtro encuentra el teléfono
    y «NE…». La posición se guarda por usuario en `PendientesEntregarUnaFilaPorPedido` (como `RapportsVerTodosLosVendedores`; sin fila o
    si falla, desmarcada; se lee una vez por pantalla). Fila «(defecto)» = '0' con `Scripts/Sugerencia1627_PendientesEntregarUnaFilaPorPedido.sql`,
    SIN LANZAR.
  - **Fuera, a propósito: «se puede entregar ya» (stock)**. No es fiable barato: el disponible de una línea depende de cómo se reparte el
    stock entre los pedidos que compiten por él (la lógica de asignación de `ColorStock`/picking, por orden de entrega y prioridades), y
    calcularlo para todas las líneas de todos los almacenes es una agregación de `ExtractoProducto` por producto y almacén más ese reparto.
    Un «hay stock» sin reparto diría «sí» a dos pedidos que se pelean por la misma unidad. Si hace falta, que lo dé el motor de #606
    («Dónde está lo que falta») por pedido, no esta lista.

## Nota de entrega y su tipo en las listas de pedidos (NestoAPI#925, NestoApp#298, 11/12/26)

Para que NestoApp (y Nesto) distingan una nota de entrega en las listas sin abrir el detalle. Aditivo y de solo lectura:

- **Campos** (mismos nombres que espera NestoApp): `notaEntrega` (bool) y `tipoNotaEntrega` en `ResumenPedidoVentaDTO` (GET api/PedidosVenta,
  con cliente, y la búsqueda: todos pasan por `ResumirCabeceras`); `NotaEntrega` y `TipoNotaEntrega` en `PedidoPromesaRiesgoDTO`
  (GET api/PedidosVenta/PromesaEnRiesgo), `PedidoParaPlantillaDTO` (…/ParaPlantilla) y `RetencionPorFaltaDTO` (una nota con picking también
  puede quedarse retenida por falta).
- **Tipo**: «Entrega», «Recogida» o **«Cobro»** (sí existe: notas de solo cobro, NestoAPI#786); null si no es nota. LA regla es
  `TiposNotaEntrega.DeLaNota(esNota, tipoFila)`: la misma del detalle (`RellenarCamposPedido`) y de las paradas del reparto; sin fila en
  NotasEntregaCabecera (o con un tipo desconocido), «Entrega».
- **Sin consultas por fila**: si es nota sale de la MISMA consulta de cada lista (`CabPedidoVta.NotaEntrega`, en la agrupación o en el SQL
  del listado); el tipo, de UNA lectura de NotasEntregaCabecera por empresa para las notas de la lista (`TipoNotaEntregaListas.Rellenar`;
  sin notas, ni se pregunta). Si la tabla no existe o la lectura falla, las notas salen como «Entrega» y va a ELMAH («[Notas de entrega #925]»).
- **Límite**: la lista por estado (GET api/PedidosVenta?vendedor=&estado=, presupuestos) trae `notaEntrega` pero `tipoNotaEntrega` null:
  devuelve un IQueryable que se vuelve a ejecutar al serializar, así que lo que se rellena después no llega (por eso mismo
  `tieneFechasFuturas` tampoco llega en esa lista; no se ha tocado).
- `ParaPlantilla` copia lo que ya trae el detalle, sin leer nada más.

## Pedido que se queda sin líneas al modificarlo (NestoAPI#538, Carlos 11/12/26)

Cada día aparecían cabeceras sin líneas porque el usuario quitaba todas las líneas en vez de borrar el pedido. Decisión de Carlos: al
guardar un pedido que se queda sin líneas, avisar y ofrecer borrarlo. Encendido DIRECTO, sin sombra ni interruptor.

### Corte B1: el 409 PEDIDO_SIN_LINEAS y «Borrar» en el PUT (11/12/26)

- **LA regla** `ReglaPedidoSinLineas` (Infraestructure/PedidosVenta, pura): tenía alguna línea y no le queda ninguna. Las líneas automáticas
  de portes y la comisión contra reembolso (cuenta contable 624 viva, -3..1) NO cuentan: si solo quedan esas, está vacío. Las de texto y los
  presupuestos cuentan como cualquier otra. Lo que queda se calcula ANTES de tocar nada con el criterio del bucle de líneas del PUT
  (`QuedanTrasElPut`: una grabada se va si no viene o si viene a 0 y no lo estaba; una servida que no viene se conserva; las nuevas suman).
- **No aplica** a notas de entrega, cobro o recogida (`CabPedidoVta.NotaEntrega`), a cabeceras que ya estaban vacías ni a las llamadas
  internas: `PedidoVentaDTO.PermitirQuedarSinLineas` ([JsonIgnore], nunca viaja) lo pone `GestorPedidosVenta.PersistirUnionCon` en la
  ampliación al unir pedidos (se queda vacía a propósito).
- **Dónde**: `PedidosVentaController.ComprobarPedidoSinLineas`, en el PUT justo después de la comprobación de la nota de entrega y ANTES de
  la pregunta de las inscripciones a eventos (#732) y del bucle de líneas; y una guardia final sobre `lineasVivasTrasElPut` antes de guardar
  (portes repuestos o quitados incluidos), que solo da el 409.
- **Contrato** (aditivo):
  - `PedidoVentaDTO.SiQuedaSinLineas`: null | `"Borrar"` (sin distinguir mayúsculas).
  - Sin el campo: **409 `PEDIDO_SIN_LINEAS`**, formato de error de siempre, nada guardado. Si se puede borrar: «El pedido N se quedaría sin
    ninguna línea y no se ha guardado. Si quiere anularlo, bórrelo; si no, deje al menos una línea.» con `details { puedeBorrarse: true }`.
    Si no: «…no se ha guardado. Tampoco se puede borrar: <causas y qué hacer de ReglaBorrarPedidoVenta>» con
    `details { puedeBorrarse: false, motivo }` (`ReglaBorrarPedidoVenta.CausasYQueHacer`, el mismo texto del DELETE sin «El pedido N no se
    puede borrar:» delante).
  - Con `"Borrar"`: EL MISMO camino que el DELETE (`ServicioBorrarPedidoVenta.Borrar`): permiso de borrar, `ReglaBorrarPedidoVenta`
    (409 `PEDIDO_NO_SE_PUEDE_BORRAR`, no se vacía nada; 503 `PEDIDO_BORRAR_SIN_COMPROBAR`), el 409 de las inscripciones (con
    `ConfirmarAnularInscripcionesEventos` = true se anulan), etiquetas pendientes, cheque regalo, cupón, pago a plazos. Respuesta: la del PUT
    (`RespuestaModificacionPedidoDTO`) con **`PedidoBorrado = true`** (no viaja si es null) y un aviso `PedidoBorrado`.
- **Servicio común** `ServicioBorrarPedidoVenta`: el cuerpo de `DeleteCabPedidoVta` (que ahora solo lo llama), con el borrado de líneas y
  cabecera en `UnidadDeTrabajo.TodoONadaAsync` en vez de su `BeginTransaction`. El controlador lo monta con SUS dependencias (las que
  sustituyen los tests: `LectorBorrar`, `BorrarPedidoConLineas`, `InscripcionesPorCompra`…), así que los tests del DELETE pasan sin cambios.
  El controlador sigue en la lista congelada del trinquete por `GuardarConChequeRegalo`, que todavía abre su transacción.
- Antes de borrar desde el PUT, el contexto del PUT se suelta entero (cabecera con líneas, prepagos, plazos y el rastro en Modificaciones):
  si no, EF querría borrar otra vez las líneas que ya ha borrado el SQL.
- Tests: `PedidoSinLineasTests` (regla, mensajes, `ComprobarPedidoSinLineas` con dobles, orden en el código del PUT, regresión del 400 del
  POST sin líneas, unir y agrupar).
- **NestoApp**: issue gemela con el contrato; Nesto (WPF) lo hace otro agente contra este mismo contrato.

### Corte B3: unir y agrupar no dejan cabeceras vacías (11/12/26)

- `ServicioBorrarPedidoVenta.BorrarCabeceraVacia(empresa, numero, operacion)`: si el pedido no tiene NINGUNA línea y `ReglaBorrarPedidoVenta`
  lo permite, borra sus etiquetas pendientes y la cabecera por SQL (`DELETE … AND NOT EXISTS (líneas)`) dentro de la transacción que haya
  (TodoONada se une). Con prepago, enlace cobrado o pendiente (14/12/26; los pendientes con el pedido guardado ya han seguido a las líneas
  con `TrasladoPrepagos`), envío… se queda (lo recoge el vigilante «pedido-vacio-con-cobro»). Si algo falla, a ELMAH
  «[Pedido sin líneas #538]» y se queda: nunca tumba la unión ni la agrupación.
- **Unir** (`GestorPedidosVenta.PersistirUnion` → `BorrarAmpliacionSiQuedaVacia`): después de `TrasladarPrepagosAlUnir`, en el mismo
  TransactionScope. Solo ampliaciones que ya existían (número ≠ 0) y de la misma empresa.
- **Agrupar** (P.O., fin de mes: `PersistenciaMovimientoLineasSql.Mover` → `BorrarOrigenesVacios`): después del traslado de prepagos, en su
  misma transacción, cada origen distinto del destino (Mover es síncrono: se llama con `Task.Run(...).GetResult()`).
- El traspaso a la empresa espejo NO se ha tocado (`ReglaTraspasoConPrepagos` deja la cabecera vacía a propósito).

## Últimas ventas de un producto a un cliente con pedido, albarán, factura y descuentos (sugerencia 1660, abonos en tienda, 11/12/26)
- `GET api/PlantillaVentas/UltimasVentasProductoCliente?empresa=&clienteUltimasVentas=&productoUltimasVentas=` (plantilla de Nesto y
  NestoApp). Ampliado de forma ADITIVA: los mismos campos de siempre (`fecha`, `cantidad`, `precioBruto`, `descuentos` = SumaDescuentos,
  `precioNeto`) y, por venta, `pedido` (int, LinPedidoVta.Número), `albaran` (int?, Nº_Albarán), `factura` (string, Nº_Factura recortado),
  `precio` (decimal?, LinPedidoVta.Precio), `descuentoCliente`, `descuentoProducto`, `descuentoLinea` (LinPedidoVta.Descuento), `descuentoPP`
  y `aplicarDescuento` (bool, Aplicar_Dto). Los nombres JSON salen tal cual (no hay resolver camelCase en WebApiConfig).
- Parámetros opcionales nuevos: `soloVentas` (por defecto false = como hoy, con abonos; true = solo Cantidad > 0) y `maximo` (por defecto
  10, como hoy; ≤ 0 = 10; tope 100, `ULTIMAS_VENTAS_TOPE`). Sin ellos, la respuesta es la de siempre más los campos nuevos.
- La misma consulta (empresa y su empresa de IVA, con albarán, de la más reciente a la más antigua), ahora en
  `PlantillaVentasController.ConsultaUltimasVentas` (una sola consulta, sin N+1). Sigue con `[CerradoAClientesTienda]` (NestoAPI#190), sin cambios.
- Tests: `UltimasVentasProductoClienteTests` (en `PlantillaVentasControllerTests.cs`): campos de siempre y nuevos, abonos y `soloVentas`,
  `maximo` y su tope, filtro, nombres del JSON, parámetros opcionales y el filtro de clientes de la tienda.

## Crear el albarán sin stock: mensaje limpio al usuario (novedad 1678, 14/12/26)

- **Caso**: en una tienda, «Crear albarán y factura» del 1/933144 con el 45655 sin stock. `prdCrearAlbaránVta` aborta con el RAISERROR de
  `prdComprobarStockNegativo` y el `SqlException` trae, además, el «recuento de transacciones…» dos veces (266), el «Correo (Id.: 501888) en
  cola.» de sp_send_dbmail y el mismo producto dicho dos veces. Nesto pega `ExceptionMessage` + cada `InnerException` línea a línea: salían
  nueve líneas para decir una cosa.
- **Ahora** (`POST api/AlbaranesVenta/CrearAlbaran`, el de «Crear albarán» y «Crear albarán y factura» de Nesto): el mismo 500 y la misma
  forma del JSON (`InternalServerError`, `ExceptionMessage`), pero con UNA excepción sin `InnerException` y su texto limpio:
  - stock negativo con los productos nombrados → «No se puede crear el albarán del pedido 933144: el producto 45655 (CALENTADOR PISTOLAS DOBLE
    CON REGULADOR) se quedaría en stock negativo.» (varios: «los productos A (…), B y C (…) se quedarían…»; la descripción, de la línea que la
    trae);
  - cualquier otro error → la cadena de mensajes sin las líneas de ruido ni las repetidas.
  - ELMAH sigue recibiendo la excepción ENTERA, antes de limpiar.
- **En una tienda con «Todo ahora», el mensaje dice qué hacer (Carlos 23/12/26, pedido 933820)**: ese modo solo actúa en el picking de Algete
  (`GestorFacturarTodoAhora`), así que en ALC o REI crear el albarán sin stock da stock negativo aunque se haya elegido. A la frase de
  siempre se le añade: «En la tienda de Alcobendas, el modo «Todo ahora, lo pendiente se entrega después» no factura lo que no hay. Use «Pagar
  todo y servir lo que falta» en el pedido y vuelva a crear el albarán: así se cobra y se factura todo, y lo que falta queda en una nota de
  entrega.». LA regla (pura) `ReglaAlbaranSinStockTienda.Guia`: modo 3, no es nota de entrega y sus líneas vivas son de UNA tienda (lo que
  exige `PagarTodoYServirLoQueFalta`). La cabecera y las líneas se leen en el catch, solo si es stock negativo; si no se pueden leer, el
  mensaje de antes. Mismo 500 y mismo JSON; no cambia qué se puede hacer.
- **EL núcleo**: `Infraestructure/Exceptions/MensajesErrorSql` (puro): `EsRuido(numero, mensaje)` (266/3902/3903, «recuento de transacciones
  después de EXECUTE» / «Transaction count after EXECUTE» y la línea entera «Correo (Id.: N) en cola» / «Mail (Id: N) queued»),
  `Limpiar`/`LineasUtiles` (sin ruido y sin repetidas, mismas palabras sin mirar espacios ni mayúsculas), `TextoDeLaCadena`,
  `ProductosEnStockNegativo` y `MensajeAlbaranVenta`. `ContabilidadService.ComponerMensajeSinRuidoDeTransacciones` (#296, prdContabilizar,
  liquidar, prdExtrProducto) usa el mismo `EsRuido`: también deja fuera el «Correo … en cola».
- Tests: `MensajesErrorSqlTests` (el texto literal del 933144, varios productos, otro error, inglés, contabilidad y el controller: mismo
  `ExceptionResult` sin `InnerException`; los errores de negocio siguen tal cual).

## «Al completar el pedido» que se perdía al guardar: PlazosPago solo en el SET si cambia (NestoAPI#926, incidencia 1685, 15/12/26)
- **Caso**: pedido 933207 (Marta, NestoApp): elegía «Al completar el pedido», el PUT contestaba bien y la cabecera seguía en «Por entregas».
  Causa: el PUT marca la cabecera ENTERA como modificada (`db.Entry(cabPedidoVta).State = Modified`), así que PlazosPago iba siempre en el
  SET; el bloque `if update(PlazosPago)` de `trgCabPedidoVtaUpd`, con plazos de la ficha (CondPagoClientes del contacto de cobro), hace
  `update cabpedidovta set mantenerjunto=0` y ese UPDATE sin ModoFacturacion dispara `trgCabPedidoVtaModoFacturacion`, que pone
  ModoFacturacion = 1. Pasaba en CADA guardado de un pedido «al completar» con plazos de la ficha (también uno que nació así), sin rastro.
  Los disparadores NO se han tocado: el arreglo va en la API.
- **LA regla**, pura: `Infraestructure/PedidosVenta/ReglaPlazosModoFacturacion.Decidir(plazosAntes, plazosDespues, periodo, modoInformado,
  modo, mantenerJunto, plazosSonDeLaFicha)` → `DecisionPlazosModoFacturacion`:
  1. `PlazosCambian` comparando con Trim (un cambio de mayúsculas sí cuenta) lo guardado en la BD ANTES de pisarlo con lo que llega
     (después de `NormalizarPedidoSiIvaNull`, que puede cambiarlos). Sin cambios → `Property(PlazosPago).IsModified = false` tras el
     `State = Modified` (`GuardadoPlazosModoFacturacion.AplicarAlSet`): el disparador no actúa.
  2. La protección contraria, la que importa: plazos que NO son de la ficha (salvo contado, CR y fin de mes:
     `ModosFacturacionPermitidos.PlazosExigenUnaSolaFactura`) van en una sola factura. Modo INFORMADO: ya lo rechaza
     `NormalizarModoFacturacion` → `MotivoRechazo`. Sin informar y en «Por entregas» (1) → la API lo pasa a «Al completar» (2,
     `MantenerJunto` = true; `ModoCorregido`), lo que hasta hoy hacía el disparador. El 3 se respeta (el disparador también lo hacía). Solo
     en el PUT: en el POST lo hace el disparador de INSERT, que no pisa el 2. `PlazosSonDeLaFicha` (una consulta) solo se pregunta si hace falta.
  3. Plazos que cambian en el mismo guardado a unos de la ficha con «al completar» → `ReescribirModoTrasGuardar`: tras el SaveChanges y
     en la MISMA transacción, `UPDATE dbo.CabPedidoVta SET MantenerJunto, ModoFacturacion` (las dos a la vez, sin PlazosPago: ningún
     disparador actúa). Por `GuardarConChequeRegalo(…, trasGuardar)`: con cheques o cupones, dentro de su transacción; si no, por el núcleo
     `UnidadDeTrabajo.TodoONadaAsync` (se une al TransactionScope de UnirPedidos). Sin reescritura, el guardado queda exactamente como antes.
- **Que el usuario se entere** (Carlos: «no podemos cambiarlo sin más y que el usuario no se dé ni cuenta»):
  - Si la API cambia el modo (punto 2) y el pedido no lo tenía ya así guardado: `AvisoPedidoDTO` Tipo `ModoFacturacionPorPlazos` en la
    respuesta y en el correo de modificación: «La facturación del pedido ha quedado en «Al completar el pedido» y no en «Por entregas»: los
    plazos de pago no son los de la ficha del cliente, así que el pedido se factura de una vez.» (`MensajeModoCorregido`; no se repite en
    cada guardado).
  - Red de seguridad tras guardar (`ComprobacionModoFacturacionGuardado.Comprobar`): lee ModoFacturacion y MantenerJunto por clave
    (AsNoTracking) y compara su modo EFECTIVO con el que se quiso guardar (`ReglaPlazosModoFacturacion.MensajeModoNoGuardado`). Si no
    coincide: aviso Tipo `ModoFacturacionNoGuardado` («La facturación del pedido ha quedado en «X», no en «Y» como se pidió. Revísela y, si se
    repite, avise a Informática.», respuesta y correo) y ELMAH «[Modo de facturación no guardado] Pedido N (empresa E): pedido «…», guardado
    «…» (ModoFacturacion, MantenerJunto); plazos …; usuario …». Nunca rompe el PUT (si no puede leer, ELMAH «[Modo de facturación] … no se
    ha podido comprobar» y sigue). Nombres de `Constantes.Pedidos.ModosFacturacion.Nombre`.
  - Nesto (detalle y plantilla) filtra los avisos del PUT por los Tipo que conoce (`ProcesarAvisosModificacion`): los dos nuevos NO se
    enseñan en pantalla hasta que Nesto los conozca; sí llegan en el correo de modificación.
- **Los otros caminos que escriben PlazosPago (encargo C, «Sí, arregla todos los sitios», Carlos 15/12/26)**. Mismo núcleo
  (`ReglaPlazosModoFacturacion`: `PlazosCambian`, `DecidirConservando`, `ConservarAlCompletar`, `ModoTrasDisparador`, `MensajeModoCambiado`,
  `PorqueCambiaConLosPlazos`; `GuardadoPlazosModoFacturacion.PrepararConservando`/`ReescribirModo`; `ComprobacionModoFacturacionGuardado`):
  - **Cambiar el cliente del pedido** (`GestorCambioClientePedido`, paso 2): plazos iguales salvo el relleno → se deja el valor guardado
    (fuera del SET). Si cambian y el modo elegido es «al completar», se reescribe tras el SaveChanges en la MISMA transacción (el
    TransactionScope del cambio). Si el modo cambia por la ficha nueva (p. ej. «Por entregas» a «Al completar»), aviso «La facturación del
    pedido ha pasado de «X» a «Y»: es la que tiene la ficha del cliente nuevo.» en `Avisos`; y la red de seguridad (aviso + ELMAH). JSON:
    `CambiarClientePedidoRespuesta.Avisos` y `Cambios`. **Nesto solo enseña `Cambios`** (`CambiarClientePedidoRespuestaModel` no lee
    `Avisos`): la línea «Facturación: X → Y» ya salía en `Cambios` por `DescribirCambios`, y el aviso de la red de seguridad se añade también a
    `Cambios` para que se vea.
  - **Consulta de reembolso «sin reembolso»** (`RepositorioConsultasReembolso.CambiarFormaPago`, `TodoONadaAsync`): lee el modo, UPDATE con
    PlazosPago solo si cambia (`SQL_CAMBIAR_FORMA_PAGO_SIN_PLAZOS` si no), relee y, si el disparador ha quitado «al completar» y el pedido no
    queda al contado (`MantenerJuntoContado.EsContado`), lo vuelve a poner en la misma transacción. Si el modo acaba distinto
    (p. ej. «Por entregas» → «Al completar» con plazos que no son de la ficha, la protección del disparador que se respeta; o «al completar» →
    «por entregas» al quedar al contado), `ResultadoCambioFormaPagoPedido.Mensaje`; tras confirmar, `ComprobacionModoFacturacionGuardado`
    (ELMAH) en `AvisoNoGuardado`. JSON: los dos en `RespuestaConsultaReembolsoDTO.Avisos` (texto). **Nesto ya los enseña**
    (`ConsultaReembolsoDialogViewModel.AnadirAvisos`).
  - **Fin de mes, cambiar plazos del grupo** (`ServicioFacturarFinDeMes.CambiarPlazosGrupo`): aquí NO se conserva «Al completar el pedido».
    Con plazos de la ficha, el disparador lo pasa a «Por entregas» (su rama de la ficha NO excluye FDM, en contra de lo que decía la sección
    del fin de mes); conservarlo dejaría el grupo con «Al completar» sin completar (`SinCompletar`/`GruposSinCompletar`), que Nesto desmarca
    por defecto en una previa nueva (`CopiarDecisionesDe` solo guarda la marca en la misma sesión): cambiaría qué se factura. Se PREVÉ pedido a
    pedido (`ModoTrasDisparador` con una consulta a `CondPagoClientes` por contacto de cobro) y se dice: «Pedido N (si lo cambia): La
    facturación del pedido ha pasado de…» en el ensayo y «Pedido N: …» al guardar, con el modo que ha quedado en la BD (una lectura por
    grupo); si no es el previsto, «Pedido N: La facturación del pedido ha quedado en…» y ELMAH «[Modo de facturación no guardado]».
    JSON: `CambioPlazosGrupoFinDeMes.Avisos` (texto). **Nesto ya los enseña** (`FacturarFinDeMesDialogViewModel`, ShowNotification).
  - Ningún otro sitio de la API escribe PlazosPago en un pedido que ya existe (el PUT, ya arreglado; `CambioClienteConPicking.Restaurar` es
    en memoria; el resto son DTO o pedidos nuevos). Nada sobre plazos de varios vencimientos: pendiente de decidir.
- Tests: `ReglaPlazosModoFacturacionTests` (iguales con espacios, cambiados, de la ficha o no, contado, CR, FDM, informado o no, modos 1/2/3,
  avisos, red de seguridad que no rompe) y `PlazosModoFacturacionLocalDbTests` (LocalDB con el NVEntities de verdad y los DOS disparadores
  reproducidos: control sin el arreglo que pierde el 2; con él, el 2 se conserva con plazos iguales y con plazos que cambian a los de la
  ficha; comprobado que esos dos fallan sin el arreglo).

## Datos de transferencia con plazos con entrada: el importe es la entrada (sugerencia 1686, 15/12/26)
- Caso: María José, pedido 933217, TRN con plazos E1/30 y 450 €: `GET api/PedidosVenta/{empresa}/{numero}/DatosTransferencia` daba los
  450 € y el cliente solo tenía que pagar la entrada (225 €). OK de Carlos.
- LA REGLA pura `ReglaEntradaPedido` (`Infraestructure/PedidosVenta/ReglaEntradaPedido.cs`): plazos CON ENTRADA = más de un plazo y el
  primero a 0 días y 0 meses, o con «señal» (prdCrearFacturaVta vence el primero en la propia fecha de la factura). La entrada sale del
  MISMO reparto que hace la factura: prdCrearFacturaVta pone en cada efecto `ROUND(total / nº plazos, 2)` y en el último lo que queda; en
  C# es `GestorFacturas.CalcularVencimientos(importe, plazoPago, …)` (el de la proforma), que es el que se llama: 100 € en 3 = 33,33 de
  entrada; 100,01 € en 2 = 50,01. Con efectos a mano (EfectosPedidoVenta) que suman el total, como el procedimiento, mandan ellos: la
  entrada es lo que vence hoy o antes (nada que venza hoy = el total); si no suman el total, se ignoran (igual que la factura).
  Total ≤ 0, un plazo (contado, PRE, 1/30) o primer plazo con días o meses (2/30): sin entrada, el total. Cualquier forma de pago (Nesto lo
  usará también para proponer el importe del enlace de pago con tarjeta).
- DTO (aditivo): `Importe` = lo que hay que pagar ya (la entrada o el total), `TieneEntrada` (bool) e `ImporteTotal` (el total siempre).
  `Texto`: «Importe: 225,00 € (entrada)» y «Total del pedido: 450,00 €»; sin entrada, como antes.
- Lecturas: dos cortas por clave más (plazos de pago de la empresa y efectos a mano del pedido).
- NO descuenta los prepagos ya hechos (tampoco antes): un pedido con la entrada ya pagada sigue dando la entrada. Sin decidir.
- Quién lo usa: Nesto (botón «Copiar datos de transferencia» del detalle del pedido, `DatosTransferenciaPedido.vb`; hoy SOLO se
  habilita con forma TRN y plazos PRE o CONTADO, `EsPrepagoPorTransferencia`, así que con E1/30 Nesto aún no enseña el botón). NestoApp
  no lo usa. La plantilla de venta de Nesto solo mira si es transferencia.

## «Ampliar en» con presupuestos en la plantilla (sugerencia 1693 de Marta, 15/12/26)

Problema: «Ampliar en» de la plantilla solo enseñaba pedidos (líneas -1..1), así que un presupuesto no se podía ampliar y se creaba otro.
Y si se ampliaba un PEDIDO con la plantilla en modo presupuesto, las líneas -3 de la ampliación no se movían (`MoverLineasAmpliacionAPedidoOriginal`
solo movía -1..1): se perdían y la respuesta era un 200. **Decisión de Carlos**: al crear un presupuesto se enseñan SOLO presupuestos; al
crear un pedido, SOLO pedidos. La parte de Nesto la hace otro agente.

- **Contrato, aditivo**: `GET api/PlantillaVentas/PedidosPendientesDetalle?empresa=&cliente=&presupuestos=true` → solo presupuestos vivos,
  con sus líneas en presupuesto (número, base y entrega de esas), del más reciente al más antiguo (por número) y como mucho
  `MAXIMO_PRESUPUESTOS_PLANTILLA` (= `NUMERO_PRESUPUESTOS_MOSTRADOS`, 50). `GET api/PlantillaVentas/PedidosPendientes?empresa=&clientePendientes=&presupuestos=true`
  (NestoApp) → los mismos números y en el mismo orden. Sin el parámetro o con false: los mismos pedidos de siempre. `EsPresupuesto` nuevo en
  `PedidoPendientePlantillaDTO`. Las dos acciones siguen con `[CerradoAClientesTienda]` (403 al cliente de la tienda). Una consulta por llamada.
- **Qué es un presupuesto vivo**: la regla de siempre, `TransicionPresupuesto.EsPresupuestoVivo` (líneas editables —-3, -1, 1 sin picking—,
  alguna y todas en -3). Para que ninguno salga en las dos listas sin tocar la de pedidos, la de presupuestos es
  `EsPresupuestoVivoParaPlantilla` = vivo **y sin ninguna línea entre -1 y 1**; su traducción a SQL es `LineasPresupuestosVivos`
  (EXISTS correlados; test de equivalencia en memoria y contra LocalDB en `PresupuestosPlantillaLocalDbTests`).
- **Documento con líneas -3 y también en curso**: con las en curso CON picking (el «pasar a presupuesto» de #193 las deja así) es presupuesto
  vivo, pero sale solo en la lista de PEDIDOS (como siempre), con `EsPresupuesto = true` y las líneas/base de -1..1. Con las en curso SIN
  picking es una mezcla de datos viejos: no es presupuesto vivo, sale en la de pedidos con `EsPresupuesto = false`.
- **Unir** (`GestorPedidosVenta.UnirPedidos` → `PutPedidoVenta`), comprobado:
  - Presupuesto sobre presupuesto (plantilla o dos que ya existen): ahora se mueven también las líneas -3 de la ampliación; sus portes y su
    reembolso no (se calculan en el PUT del original, que ya cuenta los -3 como vivos: `GestorPortes.LlevaPortesVivos`). El DTO original
    (`LeerPedido`) lleva `EsPresupuesto = true`: el PUT no lo toma por «aceptar presupuesto» (`Decidir`), las nuevas nacen en -3
    (`EstadoLineaNueva`), sin picking, sin fecha prometida, sin `AmpliacionPedidoEnPreparacion`, sin los avisos que los presupuestos se saltan
    (regalos sin stock, muestras de tienda, «Su pedido») y el correo dice «Presupuesto». La validación de precios es la misma que al crear un
    presupuesto (el POST también valida los presupuestos). Dos que ya existen: la ampliación queda vacía y se borra (#538 B3).
  - **Presupuesto sobre pedido**: antes, con la plantilla, las líneas se perdían con un 200; entre dos que ya existían no pasaba nada.
    Ahora `ComprobarPresupuestoAlUnir` lanza `NestoBusinessException` («El pedido N no es un presupuesto…») antes de tocar nada. Cambio
    de comportamiento para Nesto/NestoApp publicados: un error claro en vez de perder líneas.
  - **Pedido sobre presupuesto**: como siempre, las líneas pasan a presupuesto (-3). No se ha cambiado.

## Lo que quedaba pendiente coge picking: aviso al vendedor y comentario repetido en el packing (sugerencia 1696 de Manuel, 16/12/26)

Dos cosas para el pedido que ya tuvo una entrega anterior y ahora coge picking lo que quedaba pendiente (unos 70 al mes).

**LA regla de «entrega anterior»** (`Infraestructure/PedidosVenta/ReglaEntregaAnterior.cs`): alguna línea de producto con cantidad
positiva en albarán o factura (`TipoLinea = 1 AND Cantidad > 0 AND Estado >= 2`, la misma que el pedido perfecto). En el picking se mira
en memoria sobre las líneas que ya lee el rellenador (`PedidoPicking.TieneEntregaAnterior`, sin consulta nueva; `TieneLineasServidas` del
modo 4 no se toca). En el packing, `LeerUltimasEntregasAsync`: UNA consulta corta por packing, con NOLOCK, por número de pedido (sin
empresa: el traspaso a la espejo conserva el número), solo de los pedidos con comentario (sin comentario no consulta) y sin las líneas de
ESE picking (un packing reimpreso con su albarán no es «entrega anterior»). Fecha = la del albarán, o la de la factura si no la tiene.

**1. Aviso al coger picking** (`Models/Picking/GestorAvisosPicking.cs`, el mismo núcleo que «Avisar con importe», NestoAPI#253/#555):
- `Preparar(candidatos, interruptor)` da UN aviso por pedido (empresa + número) con sus motivos `[Flags] MotivosAvisoPicking`:
  `Importe` (la casilla, con importe que sale) y `LoPendiente` (sin casilla: entrega anterior, productos que salen en esta tanda). Con
  las dos cosas, un solo correo, una sola campana y una sola push que dicen las dos.
- `LoPendiente` no se da a: notas de entrega, pedidos con forma de venta de `PREPARACION_TIENDA_ONLINE` (web, Amazon, Perfumes Club,
  Miravia y la app de clientes APP: nadie tiene que llamar al cliente; `EsTiendaOnline` del rellenador), El Edén (15191), ni si no sale
  ningún producto (solo portes, nada reservado).
- Interruptor `Picking.AvisoLoPendiente` en ParametrosUsuario «(defecto)» de la empresa 1: sin fila o vacío = encendido; «0», «false»,
  «no», «off» o «apagado» lo apagan. Solo se lee si algún pedido del picking lo necesita; si no se puede leer, apagado y a ELMAH (los de la
  casilla siguen).
- Nunca rompe el picking: cada pedido en su try, fallos a ELMAH (`RegistrarFallo`). Mismo transporte que antes: correo en la petición y
  campana/push con `Task.Run` (no es Hangfire; no se ha cambiado el transporte del aviso que ya existía).
- Correo: mismo asunto «Pedido N - c/ CLIENTE» (misma conversación de Outlook), al vendedor y a quien hizo el pedido, respuestas a almacén.
  Solo lo pendiente: «El pedido N del cliente C ha cogido picking.» · «Es **lo que quedaba pendiente** de un pedido que ya se sirvió en
  parte. Es el momento de avisar al cliente, por si quiere ampliar el pedido o quitar algo.» · «Estos son los productos que van ahora:»
  (Producto, Descripción, Cantidad; sin importes) · «Este aviso se genera automáticamente porque el pedido ya tuvo una entrega anterior.»
  Con la casilla además: el correo de siempre con ese párrafo debajo de la primera línea y el pie «…tiene marcada la casilla "Avisar con
  importe cuando coja picking" y ya tuvo una entrega anterior.»
- Campana y push (tipo `AvisoPickingConImporte`, el mismo: Nesto y NestoApp ya abren el pedido con él): solo lo pendiente, título «El
  pedido N sale con lo que quedaba pendiente» y cuerpo «Cliente C: el pedido ya se sirvió en parte. Avise al cliente por si quiere ampliar o
  quitar algo.»; con la casilla, el de siempre más «Es lo que quedaba pendiente: avise al cliente por si quiere ampliar o quitar algo.»

**2. Comentario de picking repetido en el packing** (`Infraestructure/PreparacionAlmacen/ReglaAvisoComentarioRepetido.cs`, LA regla
para el papel y para Ariadna): el comentario que se repite es `CabPedidoVta.ComentarioPicking` (el de la cabecera; Ariadna lo lee así en
`SQL_LINEAS_PACKING` y el papel lo trae `prdInformePicking`). Si hay comentario y el pedido ya tuvo una entrega anterior: «Este comentario
ya salió en la entrega del 25/11. Compruebe si ya se envió.» (sin fecha: «…ya salió en una entrega anterior…»). NO dice que se ignore:
puede que aquello no estuviera en el almacén la primera vez y haya que mandarlo ahora.
- Sale SIEMPRE que haya entrega anterior: no se puede saber de forma fiable y barata si el comentario se escribió o cambió después (Nesto
  viejo no deja rastro y en `Modificaciones` solo está el JSON entero de cada PUT de la API).
- Papel: `InformesService.LeerAvisosComentarioPackingAsync` (pedido → aviso) y `GeneradorPdfPacking.GenerarPdf(picking, lineas, avisos)`:
  debajo del recuadro amarillo del comentario, en cursiva y rojo. `PackingDTO` no lo lleva: lo materializa el SP con `SqlQuery`, que pide
  una columna por propiedad. OJO: la hoja viaja dentro de la caja, así que el cliente también lo lee (como el comentario).
- Ariadna: `PedidoPackingAlmacenDTO.AvisoComentario` (aditivo) en `GET api/Almacen/Packing…` (`LeerPacking` y `LeerPackingDePedido`, con
  `IRepositorioPreparacionAlmacen.LeerUltimasEntregasAnteriores`). Ariadna solo lo pinta (Ariadna `lectura-salidas-packing.md`).
- Tests: `AvisoPickingLoPendienteTests`, `AvisoComentarioRepetidoTests` (y `GestorAvisosPickingTests`, adaptado a `Preparar`).

## Retención de pedidos de clientes con el NIF incorrecto (Carlos, 16/12/26)

Decisiones de Carlos (no reabrir): ningún paquete sale sin poder hacer su factura, así que el freno va ANTES (pedido RETENIDO, modo 5 con
fila en `PedidosRetenidos`) y no se libera hasta que el NIF esté bien; se quita en ejecución con un interruptor; un cliente extranjero no es
«NIF incorrecto» (lo decide el país de la ficha, desde el alta); los de factura simplificada (9500 incluido) nunca se retienen; se avisa antes
(al elegir el cliente y al guardar).

- **Interruptor**: `Clientes.RetenerNifIncorrecto` en ParametrosUsuario «(defecto)», empresa 1. Solo «1» = encendido; sin fila, vacío,
  otro valor o fallo al leer = APAGADO. Se lee en cada uso (`InterruptorRetencionNif`). `GET/PUT api/Clientes/RetenerNifIncorrecto`
  (`RetencionNifController`; el PUT solo Dirección e Informática, 403 si no; rastro en Modificaciones por `ParametrosEmbudoDiarioEF.Escribir`).
  Al apagarlo se encolan por Hangfire las liberaciones. Sustituye a `Verifactu:BloquearNifIncorrecto` del Web.config (ya no se lee).
- **LA regla** (`ReglaRetencionNif.DebeRetener`, pura): interruptor encendido + estado del NIF del principal INCORRECTO (`ServicioValidacionNif.EstadoDe`,
  la regla de siempre: país de la UE ≠ ES o de fuera con documento no español = EXTRANJERO solo) + no simplificada + empresa 1 + con IVA (sin
  IVA acaba en la espejo, que no hace Verifactu) + no nota de entrega + no presupuesto + algo pendiente o en curso + no abono (lo pendiente
  suma en negativo: no sale paquete, y frenarlo dejaba a medias copias y rectificativas). SinValidar (AEAT caída, sin NIF) no retiene.
- **Se distingue de una retención a mano** por el usuario `Sistema (NIF incorrecto)` y el motivo que empieza por `NIF incorrecto: ` (dice el
  NIF, la respuesta de la AEAT y qué hacer). Sin fecha de revisión.
- **Al guardar** (`ServicioRetencionNif.RetenerTrasGuardar`; POST tras validar el NIF, PUT con `RetenerTrasModificar` sin ir a la AEAT):
  retiene y devuelve el aviso `PedidoRetenidoNifIncorrecto` (POST en `AvisosGrabacion`, PUT en `Avisos`). Nunca rompe el guardado. Ya retenido
  (a mano o por otra cosa): no lo pisa, avisa igual. Dentro del TransactionScope de quien llama (unir pedidos, ampliación, cambio de
  cliente) no abre otra conexión (MSDTC): se retiene por Hangfire al confirmarse (`RetencionNifJobsService.RetenerPedido`), sin aviso.
- **El PUT de un pedido retenido por el NIF con otro modo** (el cliente tenía el de antes en pantalla) ya no da 400 «Libérelo con Liberar»:
  el modo se queda en 5 y, si pedía uno distinto del que recupera al liberarse, aviso `ModoServicioRetenidoNif` (`ReglaRetencionNif.AjustarModoAlModificar`,
  con el contexto del PUT por `RepositorioPedidosRetenidos.LeerActivaCon`). Con una retención a mano, el 400 de siempre.
- **Picking** (`RetencionNifPicking.Aplicar` en `RellenadorPickingService.Ejecutar`, tras `RellenarRetenciones`): UNA consulta
  (`LectorEstadoNifClientes.LeerIncorrectos`, por tandas de 500) para todos los candidatos; los del NIF incorrecto pasan a modo 5 en memoria
  con su retención (motivo `Retenido`, el explicador dice «está retenido porque el NIF…» sin mandar a «Liberar») y se escribe la fila por su
  lado (si falla, ELMAH y no sale igual). Si no se puede leer, el picking sigue como antes (el albarán lo frena).
- **Albarán, etiqueta, envío y ampliación**: `GuardiaPedidoRetenido.Motivo` (producción) añade `MotivoNifIncorrecto` detrás de la retención y
  de la falta: el pedido de un cliente con el NIF incorrecto no sale aunque no esté retenido (de antes del interruptor, tiendas, caminos sin
  POST). Solo lee; nunca lanza (si falla, sale). `CrearAlbaran` lo comprueba antes de escribir nada (tras las faltas, que solo leen).
- **«Liberar» a mano**: 409 con qué hacer mientras el NIF siga mal (`ServicioRetencionNif.ConBloqueoNif`, detrás del de la consulta de
  reembolso), con CUALQUIER retención: la de a mano tampoco puede acabar con el pedido saliendo. Las liberaciones automáticas (fecha de
  revisión, consulta de reembolso) no se frenan: el picking y la guardia lo vuelven a parar.
- **Liberación automática** (`LiberarLasQueYaPueden`): solo las retenidas por el NIF; vuelven a su modo anterior si el interruptor está
  apagado, si el NIF ya no está INCORRECTO (con el NIF sin validar se pregunta a la AEAT una vez por cliente) o si el pedido ya no aplica
  (nota, sin pendiente, abono). Al momento por Hangfire tras `api/Clientes/CorregirNif`, `MarcarIdentificacionExtranjera`, la ficha con el
  NIF o el país cambiados (`GestorClientes.ModificarCliente`) y al apagar el interruptor; red de seguridad: job `retencion-nif-liberar`
  cada 15 minutos. Los recordatorios semanales de retenidos dicen «se liberará solo en cuanto se corrija el NIF».
- **Factura** (`ServicioFacturas.CrearFactura`): solo se frena sin nada albaranado (`FrenaLaFactura`; en la práctica nunca, porque para
  facturar hace falta albarán). Con el albarán hecho el paquete ya salió: se factura y se avisa. Correo del NIF incorrecto sin «periodo de
  gracia hasta el 01/12/2026»: dice lo que pasa según el interruptor (`NotificadorNifIncorrecto.TextoConsecuencia`).
- **Cursos** (`RetencionNifCursos`): «Inscribir» una reserva de pago sin cobrar → 400 (a la clienta de la app, sin enseñarle el NIF);
  cobrar la señal en Cajas → no se cobra (`ConfirmadorSenalEvento.MotivoNoFacturaSolo`); lo que llega YA cobrado (enlace, transferencia,
  marcar pagada, desde la tienda) entra, y su facturación se para antes del pedido y de la factura (`NoAutomatizable` con aviso a
  Administración; con el pedido de la plantilla ya creado, también): el dinero se queda a cuenta, sin liquidar. Con el NIF ya bien, «Facturar».
- **Ficha** (`ReglaNifPaisFicha`, con el interruptor encendido y solo en la ficha principal): alta o cambio de NIF/país con el país en España
  (o vacío) y un NIF sin formato de DNI/NIE/CIF (con «ES» delante vale; se normalizan espacios, guiones y puntos) → 400 que pide el país que
  expidió el documento. Sin NIF, como siempre; una ficha antigua se modifica si no se tocan el NIF ni el país. Leads de Meta (sin NIF) y Odoo
  (`BarreraClientesExternos`, no pasa por `PrepararCliente…`) no cambian.
- **Avisar antes**: `GET api/Clientes/{cliente}/EstadoNif` (`[CerradoAClientesTienda]`; solo va a la AEAT si está sin validar) con `Estado`,
  `RetienePedidos` y `Texto`. Nesto lo pinta al elegir el cliente en la plantilla y en el detalle del pedido, y enseña los avisos del guardado.
  Esta consulta NO guarda un INCORRECTO recién descubierto (`SinGuardarIncorrecto`): lo guarda el pedido, para que el vendedor siga recibiendo su
  correo («acaba de resultar incorrecto»). El correo y la campana dicen «RETENIDO» solo si ESE pedido lo está (`pedidoRetenido` en `Enviar`).
- Sin tablas nuevas ni scripts. Tests: `RetencionNifTests`; adaptados `ServicioFacturasCrearFacturaTests` (el freno con el albarán hecho).

## Pedido de un canal externo que ya está en Nesto (novedad 1673, 21/12/26)

**Caso** (14/12/26): el pedido OLQKFLPZS de la tienda online se importó DOS veces desde Canales Externos de Nesto: a las 10:07 como 933080
(con un cliente equivocado) y a las 10:53 como 933097. Cada importación creó su prepago automático (Origen `CANAL_EXTERNO`) del MISMO cobro
con tarjeta: cobro duplicado y un pedido sobrante que no se podía borrar (los prepagos no se tocan). Tras importar, el pedido sigue en la
tienda en estado 3 «Preparación en curso» y Nesto lo sigue listando, así que «Crear pedido» se podía volver a pulsar.

**Decisión de Carlos (Dirección)**: un pedido de un canal externo NO se importa dos veces mientras el primero siga vivo (su cabecera existe en
Nesto, tenga o no líneas); si el primero se borró, sí. Se corta EN ORIGEN, en la API, sin confirmar ni saltárselo.

- **La regla** (`Infraestructure/PedidosVenta/ReglaPedidoCanalYaImportado.cs`, pura): `ReferenciaCanal(pedido)` = la PRIMERA línea no vacía
  de `comentarios` (Trim), si es un único token sin espacios de 6 a 40 caracteres Y además (a) el pedido trae algún prepago con Origen
  `CANAL_EXTERNO` (Amazon, Miravia, la tienda online), o (b) tiene líneas, todas con forma de venta `WEB` (`Constantes.FormasVenta.TIENDA_ONLINE`),
  y el token son exactamente 9 letras mayúsculas (referencia de PrestaShop). Si no, null: un pedido tecleado a mano nunca cae en la regla.
- **La comprobación** (`ComprobacionPedidoCanalYaImportado.Comprobar`, mismo fichero): UNA consulta, solo si hay referencia y quien llama NO es
  cliente de la tienda (`ValidadorAccesoCliente.EsClienteTienda`; la app TNV no pasa por aquí): la cabecera más reciente de la MISMA empresa
  cuyo `Comentarios` empieza por la referencia y cuya `Fecha` es de los últimos 12 meses (`Select` de número y cliente).
- **Dónde**: al principio de `PedidosVentaController.PostPedidoVenta` (antes de la fecha de cobro, las cuentas de los prepagos, los cursos y
  todo lo que graba). `PostPedidoVentaUnaVez` (el endpoint `POST api/PedidosVenta`) envuelve a `PostPedidoVenta` con `GuardaPedidoDuplicado`,
  así que la guarda de 60 s va ANTES: el reintento de la MISMA petición (en curso o recién creada) recibe su 201 sin llegar a la regla; pasada
  la ventana, o con otra huella (otro cliente, como en el caso real), llega a la regla y recibe el 409. Los caminos internos que llaman a
  `PostPedidoVenta` (autorizaciones, carrito de TNV) también pasan por ella (el de TNV, con su token de cliente, la salta).
- **El 409** (`NestoBusinessException` → `GlobalExceptionFilter`, misma forma que `PRODUCTOS_REPETIDOS` o `PEDIDO_SIN_LINEAS`):
  `{ "error": { "code": "PEDIDO_CANAL_YA_IMPORTADO", "message": "El pedido OLQKFLPZS del canal externo ya está en Nesto: es el pedido 933080
  (cliente 15191). No se ha creado otra vez. Si aquel pedido está mal, corríjalo o bórrelo antes de volver a importarlo.", "details":
  { "empresa": "1", "pedido": 933080, "cliente": "15191", "referencia": "OLQKFLPZS" }, "timestamp": … } }`. Sin flag para confirmar.
- **Límites**: dos importaciones a la vez con huellas distintas (dos personas en el mismo segundo) podrían pasar las dos: la comprobación no
  bloquea; el botón de Nesto ya lo frena antes. El `StartsWith` casaría una referencia más larga que empiece igual (las de PrestaShop y Amazon
  tienen longitud fija).
- **Nesto** (Canales Externos, `OnCrearPedidoAsync`): si el pedido de la lista ya trae `PedidoNestoId` (se rellena al cargar: PrestaShop con
  `GET api/PedidosVenta/PorReferenciaCanal`, Amazon con el SellerOrderId) Y ese pedido sigue existiendo (`cargarPedidoSiExiste`), no llama a
  la API y lo dice; si se borró, lo crea (el SellerOrderId de Amazon no se entera del borrado). El `PedidoNestoId = 1` puesto a fuego en
  Miravia es un marcador (no un pedido) y no cuenta. Los pedidos «FBA …» (Amazon FBA y todos los de Miravia) llevan un espacio en la primera
  línea: la API no les saca referencia y solo los frena Nesto. Nesto 3a5791ef.
- Tests: `ReglaPedidoCanalYaImportadoTests` (regla, comprobación con la consulta y el POST del controlador).

## Una nota de entrega no lleva portes tampoco en el picking (regalo de Navidad, 21/12/26)

- Caso: las 52 notas de entrega del regalo de Navidad (solo una línea de texto, importe 0) cogieron picking el 18/12/26 y a 51 el picking
  les añadió portes (41 «Portes Ontime» de 6,05 € y 10 de 8,47 €), que Almacén borró una a una.
- Carlos (21/12/26): una nota de entrega no se factura, así que no tiene sentido ponerle portes a ninguna. Desde el 01/06/26 ninguna línea
  de una nota de entrega se ha facturado y no queda ninguna línea 624 en ninguna.
- Al guardar ya era así (`GestorPortes.CalcularPortes`: «Nota de entrega no lleva portes ni reembolso»). Faltaba en el picking:
  `PedidoPicking.hayQueSumarPortes` devuelve false si `EsNotaEntrega`, así que `GeneradorPortes` no se llama (ni portes ni comisión
  contra reembolso, que ya excluía las notas). Test: `PedidoPicking_hayQueSumarPortes_siEsNotaDeEntregaNuncaSeSumanPortes`.

## Modificar con la plantilla un pedido con un regalo de Ganavisiones sin disponible (novedades 1744 y 1746 de Sancho, 21/12/26)

Caso: pedido 933707 (cliente 4015), todo con picking 100408 y tres regalos de Ganavisiones (43222, 43223 y 43227). Sancho lo abre con
«Modificar con plantilla» solo para AÑADIR tres productos y la plantilla le dice «La línea del producto 43222 ya tiene picking en el
almacén y no se puede quitar desde la plantilla». Él no había quitado nada.

Causa (comprobada en el código): el 43222 tenía UNA unidad en Algete y era la que tenía reservada el propio pedido. La página de
Ganavisiones pide la lista de regalos que se pueden elegir hoy (GET api/Ganavisiones/ProductosBonificables, disponible = stock menos
pendiente de entregar, #117) y el 43222 salía sin disponible, así que no venía. La plantilla solo ponía las cantidades de los regalos
del pedido en los que SÍ venían en la lista (Issue #286): el 43222 se caía del DTO y saltaba la guardia de «línea con picking que
falta» (novedad 750). La API, en cambio, sí lo habría respetado al guardar (ValidadorGanavisiones #228 y ValidadorRegaloSinStock #528
solo miran las unidades nuevas).

Arreglo, en los dos lados:
- API, aditivo: `pedido` opcional en GET api/Ganavisiones/ProductosBonificables. Con él, lo que ESE pedido ya tiene reservado cuenta
  como disponible para él (CalcularStockProducto con pedidoExcluir, el mismo de NestoAPI#262). Sin él, como siempre (NestoApp y la
  tienda no cambian).
- API, aditivo: `Precio` e `Iva` en los regalos de GET api/PedidosVenta/ParaPlantilla (RegaloParaPlantillaDTO).
- Nesto: la plantilla manda `pedido` al modificar y LA REGLA `RegalosGuardadosPlantilla.Aplicar` (Modulos\PlantillaVenta\Models):
  un regalo que el pedido ya lleva guardado (idLineaPedido <> 0) se queda en el pedido aunque hoy no venga en la lista (caducado,
  retirado, sin Ganavisiones…) o venga bloqueado, con su precio, IVA y texto guardados (sin duplicar «(BONIFICADO)»). Sus
  Ganavisiones, si no viene en la lista, no se conocen y cuentan 0 en el contador (la API lo respeta igual). Los regalos nuevos solo
  se eligen de la lista, como siempre. Es el único punto donde se aplica el borrador a la lista (`PonerListaRegalos`).

Orden de publicación: la API primero (con una API anterior, el regalo conservado iría con precio 0 y sin IVA); Nesto después.

Mientras no se publica: añadir los productos desde el detalle del pedido (el PUT respeta los regalos guardados) o crear un pedido
aparte con una plantilla NUEVA (pestaña nueva, sin «Modificar con plantilla»). «Tampoco puedo crearlo nuevo» no se ha podido
reproducir con el código: lo más probable es que lo intentara en la misma plantilla, que tras el error sigue «modificando el pedido
933707» (NumeroPedidoEnEdicion no se vacía) y vuelve a hacer el PUT.

NestoApp (no tocado): su selector de regalos hace lo mismo (`limpiarSeleccionesInvalidas` quita los elegidos que no vienen en la
lista y no manda `pedido`); issue propuesta a Carlos.

## Ganavisiones: lo que hay en el almacén y lo que viene de camino (NestoAPI#938, 29/12/26)

Novedad 1734 (18/12/26): la lista de regalos de Nesto decía «ALG:1» y la unidad no estaba en la estantería de Algete: venía de Alcobendas en
la reposición del día. El disponible por almacén (`CalcularStockBase`: stock − pendiente de entregar + pendiente de reposición) no lo
distingue. Decisión de Carlos (18/12/26): el regalo se sigue ofreciendo, pero la lista DISTINGUE lo que hay de lo que viene de camino.

- Aditivo en cada elemento de `Stocks` (`StockAlmacenDTO`) de GET api/Ganavisiones/ProductosBonificables, y por tanto de POST
  api/Pedidos/Cliente/Ganavisiones: `disponibleEnAlmacen` y `disponibleDeCamino`. Suman siempre `cantidadDisponible`, que no cambia, como
  tampoco `stock`, `StockTotal`, `DisponibleTotal` ni qué regalos salen.
- LA regla es `Stocks.ReglaStockDeCamino.Repartir` (pura): sale del mismo `StockProducto` que el disponible, así que NO hay consultas nuevas.
  Lo pendiente de entregar se descuenta primero de lo que ya está; una reposición que sale (pendiente de reposición negativo) resta de lo
  que hay y no trae nada.
- «De camino» = lo que el disponible cuenta por `PendienteReposicion`: también la reposición que la tienda aún está preparando (no solo la
  terminada, que es lo que lee `SQL_EN_CAMINO_A_ALGETE` del motor de fechas). A propósito: tampoco está en el almacén y, con la otra
  consulta, esa unidad saldría como si ya estuviera.
- Límite: `PendienteReposicion` es el neto del almacén. Si del mismo producto entra una reposición y a la vez sale otra sin terminar, se
  compensan y lo de camino sale de menos (el total sigue bien).
- `StockAlmacenDTO` lo usa también PonerStock de la plantilla, que no cuenta las reposiciones: allí los dos campos son null y no salen en el
  JSON (igual que antes).
- Clientes, sin tocar: Nesto y NestoApp necesitan su parte (textos de las issues gemelas, en manos de Carlos). La app de clientes (TNV) no
  pinta unidades por almacén, solo si hay (`DisponibleTotal`): no necesita nada.
- Tests: `ReglaStockDeCaminoTests` y `GetProductosBonificables_LaUnidadVieneEnUnaReposicion_SeOfreceYDiceQueVieneDeCamino`.

## La deuda vencida de un pedido pagada con el cobro que nombra ese pedido no retiene a los demás (novedad 1747 de Laura, 21/12/26)

Caso: nueve pedidos de prepago del 31517, pagados enteros, retenidos en el picking. Deuda vencida: NV2620252 (97,97, pedido 933261,
contra reembolso). A favor: −97,97 «S/Pago pedido 933261 a ASM c/31517» (TipoApunte 3, Nº Documento «933261», usuario SeguimientoEnvios),
reservado al pedido 933261 por «lo pendiente de cobro de sus facturas» (novedad 1676). El mismo dinero pagaba la factura para la reserva
y no la pagaba para la deuda. No tenía nada que ver con la empresa 4 (la deuda ya solo mira las empresas 1 y 3).

- **Regla** (`Models/Picking/ReglaDeudaFacturasPedidoNombrado`, pura): la deuda vencida de las facturas de un pedido se compensa con el
  saldo a favor reservado a ESE pedido; nunca por debajo de 0 ni por más de lo reservado; una factura de varios pedidos no se compensa dos
  veces (en orden de pedido); un cobro que nombra otro pedido no compensa nada. Lo compensado deja de contar como pagado del pedido
  nombrado (`ReservadoQueQuedaAlPedido`, también en lo que «consumen» los pickings anteriores): el mismo dinero no paga dos veces. Usa el
  mismo criterio de deuda del picking (`PedidoPicking.EsDeudaVencidaQueCuenta`: vencida y no reembolso pendiente de entrega, #815).
- **Sin consultas nuevas**: las facturas de cada pedido ya venían en su cobertura (novedad 1676); el clasificador las deja en
  `ExtractoClienteDTO.FacturasPedidoReservado` ([JsonIgnore], solo el picking). Sin saber sus facturas (lectura fallida) no se compensa.
- **Traza** «[Picking: retenido por prepago]»: `DeudaCompensadaConSuPedido=…` y « Deuda vencida compensada con el saldo reservado a su
  pedido (no cuenta como deuda): NV2620252 97,97 (pedido 933261).»
- Tests en `PedidoPickingTest` (región «Novedad 1747»): el caso exacto (nueve pedidos, ninguno retenido), cobro menor (la diferencia sigue
  como deuda), cobro de otro pedido (no compensa), el pedido nombrado no cuenta dos veces y factura de dos pedidos.

**Por qué el cobro de SeguimientoEnvios no liquidó la factura** (sin cambiar la contabilidad): es el reembolso diferido (#742,
`ContabilizarReembolsoAlEntregarAsync` → `ContabilizarReembolsoAsync`). `ConstruirApunteReembolso` pone Nº Documento = el pedido y no
liquida (`Liquidado` vacío) cuando `CalcularMovimientoLiqAsync` no encuentra NINGÚN apunte positivo pendiente del cliente en
`envio.Empresa` (estado NRM o null, sin serie CV). `EnviosAgencia.Empresa` es siempre la 1 (lo dice `CobroTarjetaReparto`) y un pedido de
la 1 puede facturarse en la 3: la hipótesis más probable es que la NV2620252 esté en la empresa 3 (sin comprobar en la BD). Además,
`ElegirMovimientoLiq` elige por importe o el último, no la factura del pedido: con otras deudas en la 1 podría liquidar la que no es.
**Propuesta** (decide Carlos): buscar primero la factura del pedido del envío (Nº Factura de sus líneas) en las empresas de la deuda
(`EmpresasDeLaDeuda`), como ya hace el reparto propio con `EmpresaDelCobroReparto` y el movimiento elegido (#801/#807), y solo si no está,
lo de ahora. El apunte ya hecho del 31517 se liquida a mano en el Extracto de Cliente.
**Corrección (21/12/26, al implementarlo):** la causa era otra: el 31517 es la tienda online (`ClientesEspeciales.TIENDA_ONLINE`) y
`CalcularMovimientoLiqAsync` no le liquida nada por diseño. Hecho: ver agencias-envios.md, «El reembolso de una agencia de fuera liquida la
factura de SU pedido».

## «Recordar» a mano una solicitud de autorización (sugerencia 1763, 23/12/26)
- María José (22/12/26): «¿cómo puedo recordar que me autoricen un pedido?». Carlos: sí, «con separación mínima entre envíos y máximo
  de envíos», para que no sea ruido.
- `POST api/PedidosVenta/Autorizaciones/{id}/Recordar` (sin cuerpo): quien la pidió se la recuerda por la campana a los que pueden
  autorizarla (los mismos destinatarios del aviso inicial, `IDestinatariosAutorizacionPedido`). 200 con
  `RecordatorioAManoAutorizacionDTO { Id, Avisados, Quedan, Mensaje }` (el Mensaje, de usted, se enseña tal cual).
- `ReglaRecordarAutorizacionAMano` (pura): `SEPARACION` = 1 hora desde que se pidió o desde el último recordatorio a mano; `MAXIMO` = 3
  por solicitud. Son constantes (elegidas por Claude; si Carlos quiere otros valores, se cambian ahí). Los recordatorios automáticos de
  Nesto#657 (9:20, más de un día laborable) van aparte y no cuentan.
- Errores: 403 si no es suya (`ERROR_SIN_PERMISO_RECORDAR`); 409 si ya no está pendiente; 409 `AUTORIZACION_RECORDADA_HACE_POCO`
  («Podrá recordárselo a las 12:01»); 409 `AUTORIZACION_RECORDATORIOS_AGOTADOS`; 409 si no hay nadie que pueda autorizarla.
- Rastro en Modificaciones, Tabla `PedidoAutorizacionRecordadaAMano`, Anterior «Solicitud 38 a mano 2026-12-23T12:05:00»: de ahí se
  cuentan los envíos (`RastrosDesde` desde el día de la solicitud, sin consulta nueva). Se apunta ANTES de avisar.
- Nesto: botón «Recordar» en la ventana de autorizaciones, junto a «Anular mi solicitud» y con su misma condición
  (`PuedeRecordarSeleccionada`); no pregunta. NestoApp no tiene pantalla de autorizaciones: nada que hacer allí.

## Cambiar la entrega de una nota de entrega: de recoger en tienda a envío (incidencia 1790, 29/12/26)

Caso: la clienta paga todo en Alcobendas, lo que falta queda en una nota de entrega «recoge en tienda» (`CreadorNotaEntregaPendiente`) y luego
pide que se lo envíen. Al desmarcar «Recoge en tienda», pasar las líneas a ALG y dar a Modificar, el PUT decía «No se puede ampliar una nota de
entrega». Decisiones de Carlos (29/12/26): no hay una acción «Enviar desde Algete» a fuego (mañana puede ser otro almacén), es lo mismo que
desmarcar y cambiar el almacén; el stock sale del almacén nuevo; también puede hacerlo el vendedor; lo pagado entero en la tienda sale TODO
JUNTO; y «no puede convertirse esto en una puerta a crear pedidos sin portes».

- **Dónde**: `ReglaCambioEntregaNota` (pura) y `ServicioCambioEntregaNota` (`Infraestructure/NotasEntrega`). El PUT lo llama ANTES de
  `PuedeModificarsePedido`: deja la entidad y el DTO iguales, así que el resto del PUT lo ve como un cambio solo de cabecera. Lo que escribe
  (rastros, pedido de los portes) va en la transacción del guardado (`AlGuardar` → `PasoTrasGuardarPedido`).
- **Qué es un cambio de entrega**: cambia el almacén de alguna línea viva, o la casilla «Recoge en tienda», o la ruta hace pasar de recogida a
  envío (o al revés). Una ruta de envío por otra sigue siendo solo cabecera. Cualquier otro cambio de líneas: 400
  `NOTA_ENTREGA_CAMBIO_NO_ADMITIDO`, que dice qué se ha cambiado y qué sí se puede. Las notas de recogida y de cobro no entran: su cabecera se
  cambia como siempre y su almacén no.
- **Condiciones** (400 `NOTA_CAMBIO_ENTREGA_NO_VALIDO`): algo por entregar; sin picking, sin picking en curso y sin etiqueta de agencia viva; no
  retenida; todas las vivas al mismo almacén, que exista y no sea ficticio; almacén y ruta coherentes (#571: ALG → AM, ALC → ALC, REI → REI;
  desde ALC y REI no se envía); para enviar, la ruta elegida o la de la ficha (vacía o de recogida: se pide que la elija). Con el almacén en ALG
  y la casilla sin desmarcar, se recoge en Algete (AM). Las líneas ya entregadas (−2) se quedan como están, aunque la pantalla las cambie.
- **Al enviarse**: modo 1 y servir junto, marca `NotaEntregaRutaTodoJunto` (el PUT y «Servir lo que hay» ya no la parten), «servir en cuanto haya
  stock» y fecha de hoy ajustada a la ruta. **Al recogerse en una tienda**: la próxima reposición o 31/12/2099. Una fecha posterior a hoy puesta
  por el usuario se respeta. En los comentarios, «CAMBIO DE ENTREGA (29/12/2026, usuario): …».
- **Quién** (403 `NOTA_CAMBIO_ENTREGA_SIN_PERMISO`): Tiendas, Almacén, Administración, Dirección, Informática, el vendedor (de la nota, de sus
  grupos o de la ficha) y su jefe de equipo. Los clientes de la tienda online, nunca.
- **Reposiciones**: `prdRellenarReposicionStock2` (`Scripts/Issue577_PropuestaReposicionSinBloqueo.sql`) suma como pendientes las líneas −1 a 1 por
  almacén, sin mirar la fecha, y mete el producto aunque no tenga stock máximo: desde el cambio la nota pide en ALG y deja de pedir en la tienda,
  y la reposición tienda → ALG siguiente lo tiene en cuenta. Comprobado en el script, no en la BD. Lo que ya va de camino a la tienda no se desvía.
- **Rastro**: `Modificaciones`, Tabla `NotaEntregaCambioEntrega` (almacén, ruta y fecha antes y después, y el pedido de los portes).
- **Aviso** en la respuesta del PUT: Tipo `CambioEntregaNota`, Datos { Almacen, Ruta, FechaEntrega, PedidoPortes, Portes }.

**Los portes.** Al pasar de recogerse a enviarse se calculan como en un pedido normal (`GestorPortes`, `ReglaBasePortes`, club) con todo lo vivo.
La casilla «Añadir portes» no se mira. Si llega al mínimo o está exenta, se guarda sin preguntar. Si no:

- Con `AvisaPortesNota = true` en el PUT: 409 `NOTA_ENVIO_SIN_PORTES`, nada guardado, details { portes, base, minimo, falta, puedeConfirmar,
  opciones: [{ Codigo, Texto }] }. Se repite el PUT con `PortesNota` = el código. Sin la marca (Nesto viejo, NestoApp): 400 con el mismo código que
  pide actualizar Nesto. Cambia algo que antes pasaba: la ruta AM → una de envío en una nota de ALG se guardaba sin portes.
- **`FacturaSoloPortes`**: pedido normal del mismo cliente y contacto con SOLO la línea de portes, en modo 6 («Junto con lo pendiente del cliente»),
  con la misma ruta y fecha, enlazado en los comentarios de los dos. El picking lo saca con la nota y, si la nota no sale, espera (test
  `ElPedidoSoloDePortes_…`). Solo desde ALG y con el modo 6 admitido en la BD; si no, 400 con el motivo.
- Límites: espera también a otros pendientes del mismo contacto; la forma de pago (Carlos 29/12/26; «lo suyo es meter los portes en la factura completa,
  este caso no debería darse»): si la nota es en EFECTIVO contra reembolso (`ReglaCambioEntregaNota.PortesContraReembolso`: EFC y la regla de siempre
  `GestorPortes.EsContraReembolso`), el pedido de portes va como ella y lleva además la línea de comisión de reembolso (el reembolso es el pedido,
  más los portes, más la comisión; si el club condona todos los portes no se hace pedido solo para la comisión); en CUALQUIER otro caso (tarjeta,
  transferencia, recibo, a plazos, financiada) va con tarjeta y prepago (TAR/PRE, sin CCC: `FORMA_PAGO_PORTES`/`PLAZOS_PAGO_PORTES`), porque un
  reembolso de 3 o 6 € le cuesta a la agencia más o menos lo que se factura; el aviso dice cuál de las dos y, con prepago, que acuerde con el
  cliente cómo los paga (se retiene hasta que lo pague y la nota sale igual); si la nota vuelve a recogerse, ese
  pedido no se borra solo (el aviso lo dice); si algo falla después en el PUT, se pierde un número de pedido.

**Abonar lo facturado y volver a facturar con los portes: NO construido** (solo análisis; no sale en las opciones). La nota no guarda la factura:
solo `PedidoOrigen` y `AlbaranOrigen`, y `YaFacturado` en sus líneas (al entregarla baja stock y no factura). Lo que lo impide hoy:
- `GestorCopiaPedidos.ValidarLineasParaCopia` rechaza copiar una factura con líneas `YaFacturado` o con `Recoger` ≠ 0, y las de estas facturas
  llevan las dos cosas (`prdCrearAlbaránVta` pone `YaFacturado` a lo que se factura con `Recoger`).
- Aunque se quitara, la copia no lleva `Recoger`: la rectificativa metería en stock lo que no ha salido y la factura nueva lo sacaría otra vez, y
  la nota lo sacaría al entregarse. Habría que llevar `Recoger` en las dos. `prdCrearAlbaránVta` tiene un bloque para abonos con `Recoger`
  (`Scripts/Issue729_…sql`, diarios `_EntregFac` y `_RecogFac`), sin probar con este caso.
- Con `Recoger`, `CreadorNotaEntregaPendiente` crearía OTRA nota por cada albarán (el de la rectificativa y el de la factura nueva): habría que
  saltarlo y reapuntar `PedidoOrigen`/`AlbaranOrigen` de la que ya hay.
- El cobro de la original tiene que liquidar la nueva, que sale por más: queda pendiente la diferencia de los portes.
La nota seguiría funcionando (no mira la factura), pero son dos documentos fiscales y el stock en juego por unos portes: se recomienda la factura
solo de portes y, si hace falta la otra, a mano por Administración.

Nesto: en el detalle de una nota con algo por entregar se puede cambiar el almacén y, en ALG, desmarcar «Recoge en tienda»; ante el 409 pregunta
con las opciones de la API (`PortesNotaEnvioException`) y al guardar relee la nota. NestoApp no se ha tocado.
Tests: `CambioEntregaNotaTests`. Publicar la API antes que Nesto.

## Picking por tandas con lista del día y «solo online» (30/12/26)

Con Ariadna todo el packing se hace por pedido, con caja cerrada que no se reabre. Desde el **martes 05/01/2027** (el lunes 4, como siempre) el
picking de las 11 se prepara por tandas y lo de tienda online y Amazon sale según llega.

**Interruptor**: `Picking.Tandas.Desde` (yyyy-MM-dd, «(defecto)» de la empresa 1). Sin fila, vacío, ilegible o futuro = APAGADO, todo como siempre.
Vaciarlo vuelve atrás en un minuto (caché). Se lee solo en `Models/Picking/PickingTandas.cs`: `Encendido(dia)` (manda en los avisos) y `Activo(dia)`
(encendido **y** con la tabla: manda en la lista, las tandas y «Sale hoy»). Encendido sin tabla: picking de siempre y ELMAH «[Picking por tandas]».
`Scripts/PickingListaDia_Tandas.sql` (sin lanzar) crea `dbo.PickingListaDia` y las filas `Picking.Tandas.Desde` = 2027-01-05,
`Picking.Tandas.TopeUnidades` = 350 y `Picking.Online.FormasVenta` = WEB,STK.

| Endpoint | Qué hace |
|---|---|
| `GET api/Picking/SoloOnline` | Pedidos con TODAS sus líneas vivas de producto (−1 a 1) en las formas online. Horizonte del picking interactivo, sin tope. También con el interruptor apagado |
| `GET api/Picking/SiguienteTanda` | Saca la siguiente tanda. Sin nada pendiente, 200 con `Pedidos` vacío y «No queda nada del picking de hoy.» |
| `GET api/Picking/ListaDia` | Cómo va la lista y `ModoPorDefecto`: `General` (apagado), `SiguienteTanda` (pasado el corte y con pendientes, o sin poder hacer la lista) o `SoloOnline`. `EstadoLista` y `TextoLista`: `NoToca`, `SinCrear`, `EnMarcha` o `Terminada`. No saca nada, pero hace la lista si falta |
| `POST api/Picking/{empresa}/{pedido}/SaleHoy` | «Sale hoy (urgente)». Solo Almacén, Dirección e Informática (403) |
| `GET api/Picking/{empresa}/{pedido}/SaleHoy` | `Envio` y `Aviso`: el envío que el cliente ya tiene tramitado hoy (también el del propio pedido; genéricos no), para enseñarlo al confirmar. No marca nada |
| `GET api/Picking/SaleHoy/PuedeMarcar` | Para enseñar el botón (con el interruptor apagado, false) |
| `GET api/Picking` a secas | Encendido: la siguiente tanda si quedan pendientes; si no, solo online (Nesto sin actualizar). Apagado: el de siempre |
| `api/Picking/Automatico` y el job de las 11 | Encendido: congela la lista si no lo estaba y saca la primera tanda; si ya estaba, la siguiente |

- **Congelar** (`ServicioPickingTandas.Cierre`): una pasada del `GestorPicking` de siempre que decide y no asigna (`DecidirPicking`), con horizonte hoy.
  A los descartados se les hace lo de siempre (pendientes y correos). El orden es el de adjudicar el stock (`AdjudicacionPorAntiguedad.Ordenar`, la línea
  más antigua de cada pedido). Lo que llega o se puede servir DESPUÉS no entra hoy; un pedido web nuevo, con «Solo online». Las rutas propias (AT, 16)
  entran igual que en el picking general de siempre.
- **Nunca sin lista** (Carlos 30/12/26: «eso no puede ser»). Al congelar se guarda además una fila marca (`Pedido` 0, `Estado` `Congelada`), también si no
  había nada que sacar: así «terminada» y «no existe» no se confunden. Si pasado el corte, en un laborable de Algete, no hay lista, la hace quien primero la
  necesita (`ServicioPickingTandas.AsegurarLista`: ListaDia, SiguienteTanda, `api/Picking` a secas y «Sale hoy»), por el mismo camino y applock que el job y
  releyendo dentro. Deja ELMAH y, si ya habían pasado 5 minutos del corte, correo a Informática (una vez: solo se hace una vez al día). Con una lista vacía ya
  hecha, lo que llega después tampoco entra. El job se reintenta a 1, 2 y 5 minutos SOLO si falla antes de congelar (`ListaDelDiaSinCongelarException`),
  con el correo de fallo solo en el último intento; si al llegar ya hay lista y una tanda sacada, no saca otra.
- **Tanda** (`ReglasPickingTandas.SiguienteTanda`): los primeros pendientes, enteros, hasta el tope. El que no cabe cierra la tanda (no se salta) y el que
  él solo pasa del tope va solo. «Junto con lo pendiente del cliente» (modo 6): el grupo va junto o no va. Los urgentes, delante.
- Cada tanda es un picking normal con esos pedidos exactos. El que ya no puede salir queda `SinSalir` con su motivo y no se reintenta solo; si de una
  tanda no sale ninguno, se saca la siguiente. Los pickings de un pedido, un cliente o las rutas propias siguen igual y marcan `Sacado` lo que estuviera en la lista
  (`MarcaPickingListaDia`, gancho de todo picking grabado). Quitar el picking a un pedido NO lo devuelve a la lista: «Sale hoy» o su picking suelto.
- **Concurrencia**: congelar y sacar van bajo el MISMO applock del gestor. Un fallo devuelve la tanda a pendiente; las filas `EnTanda` de una ejecución cortada
  se recuperan en la siguiente.
- **«Sale hoy»**: fila urgente (sin lista, la crea solo con él y no la congela), rastro en Modificaciones (`PickingSaleHoy`) y, si alguna línea sin picking
  tenía fecha posterior, a hoy con un UPDATE directo: por el PUT, `FechaEntregaAjustada` la devolvería al siguiente laborable. No se salta el stock, una
  retención, el cierre del cliente ni el día de reparto: quedaría `SinSalir` con su motivo.
- **Ampliar un pedido ya etiquetado** (encendido): desaparece «PedirAlmacen» y el mensaje es `TextosPortesAmpliacion.YA_ETIQUETADO` (nunca
  «entregado», sino «tramitado»). «Ya etiquetado» = envío que lleva esos pickings EN CURSO (0: pasa de pendiente −1 a 0 al imprimir la etiqueta), reparto
  propio por entregar, o la agencia ya lo tiene. Solo informa: los portes del pedido nuevo los pone el POST de siempre, SOLO con sus líneas (5 € provincial
  por debajo de 75 €, 7 € peninsular por debajo de 100 €, 20 € Baleares/150 €, 100 € Canarias/400 €; por encima, sin portes aunque vaya en otro bulto).
- **Ampliar un pedido de la lista de hoy que aún no tiene picking** (encendido): 409 `PICKING_DEL_DIA_CERRADO` con `Opciones` `Ampliar` (mismo pedido; la línea
  nueva, con fecha del siguiente laborable) y `PedidoNuevo` (la separación de siempre), que se mandan en `AmpliacionEnPreparacion`. OPT-IN: solo si el PUT (o
  la ampliación de UnirPedidos) trae `AvisaPickingCerrado` = true; NestoApp y Nesto viejo guardan como siempre. No en presupuestos, notas de entrega ni pedidos
  que hoy no salen; si no se puede leer la lista, se guarda. Si mientras tanto coge picking, vuelve a preguntar con PEDIDO_EN_PREPARACION.
- **Textos de los portes** (`TextosPortesAmpliacion`, los cinco avisos en un sitio): son solo textos, el cálculo no cambia. Dicen «si cabe en el mismo bulto, no
  tendrá coste, pero si no cabe y va en bulto aparte sí se le añadirán portes» (`URGENTE_HOY`, redacción de Carlos del 30/12/26), pero el pedido nuevo NACE con sus portes si no llega al mínimo y nada se los quita al caber: por decidir.
- **Al crear un pedido** (`AvisoEnvioTramitadoHoy`, en `AvisosGrabacion`, tipo `EnvioTramitadoHoy`): si el cliente y contacto ya tienen hoy un envío
  etiquetado desde Algete. Ni bloquea ni pregunta; si falla la lectura, sin aviso. No en presupuestos, clientes genéricos (31517, 32624…) ni en el pedido
  que crea la separación. Nesto lo enseña en detalle, plantilla y Canales Externos.
- **Nesto**: en «Sacar picking», «Siguiente tanda (quedan N pedidos)» y «Solo online» arriba, con lo marcado que diga la API («Rutas» se oculta); al pinchar o
  escribir en el nº de pedido o en el cliente se elige ese. Botón «Sale hoy (urgente)» en la botonera del pedido.

**Sin medir**: `SQL_LEER` y `SQL_PEDIDO` (RepositorioPickingListaDia), `AvisoEnvioTramitadoHoy.SQL` y `SQL_ENVIO_DEL_CLIENTE_DEL_PEDIDO`. Pruebas contra SQL de verdad: `PickingTandasLocalDbTests`.

**Pendiente, fuera de este corte**: tope por volumen; agrupar por pasillos; «reabrir bulto» en Ariadna; corregir peso o bultos de un envío ya grabado; predecir la
agencia; festivos (no se ha tocado nada).
