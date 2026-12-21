# Agencias y envíos

Documentación de NestoAPI para Claude, por temas (el índice está en `CLAUDE.md`). Seguimiento, retrasados, devueltos y reenvíos, prueba de entrega, picking de cada envío.
Lo nuevo de este tema se apunta aquí, en su sección o en una nueva; en `CLAUDE.md` solo se toca su línea del índice.

### Agency and Shipping
- Multiple shipping agencies supported
- Special handling for Glovo (`GestorAgenciasGlovo`)
- Shipping cost tracking through specific accounts
- **Seguimiento automático y Retrasados (sugerencia 1329, 18/11/26)**: LA REGLA `ReglaSeguimientoAutomaticoAgencia`: una agencia tiene
  seguimiento automático si la consulta el job de seguimiento (`IFabricaAgenciasRemotas.AgenciasConSeguimiento`: perfil con
  `IPerfilConSeguimiento` + puerta de activas, sin cuarentena ni sombra; con perfil de seguimiento: GLS 1, Innovatrans 12 y CTT 13) o si su perfil declara
  `IPerfilConEstadosPropios` (el reparto propio 14: el repartidor cierra los envíos desde Ariadna). `GET api/EnviosAgencias/Retrasados`
  solo lista las de esa regla: Canteras (11), la GLS de la espejo (5), Glovo, Sending, CEX… no salen (se quedaban 60 días en Tramitado).
  Ninguna agencia escrita a mano: la que tenga perfil con seguimiento entra sola.
  Reparto propio en Retrasados que nadie cerró en la parada (sugerencia 1560, 02/12/26): la recogida se cierra al descargar su NR y la oficina
  tiene `POST api/RepartoPropio/Envios/{id}/DarPorEntregado` (ver `docs/claude/reparto-propio.md`).
- **Reenvío que sobra (novedad 1366, 19/11/26; «cerrado a mano = entregado»)**: la anulación de #699 (borra el reenvío sin tramitar, Estado < 1,
  y la decisión pasa a EntregadoPorLaAgencia) también cuando el original queda Entregado o Cerrado a mano por una persona: entrega del repartidor
  (`ServicioRepartoPropio.ResolverReenvioSobrante`), «Dar por cerrado», PUT de estado y «Borrar envío» del reenvío (si el original ya está terminado,
  anula en vez de dar 409). LA REGLA: `ReenvioEntregadoPorLaAgencia.EstaTerminado`/`PasaATerminado` (el seguimiento sigue con `PasaAEntregado`).
  Campana `ReenvioAnulado` a quien pidió el reenvío.
- **Devueltos: quién decide (Carlos 19/11/26; desde el 02/12/26 también Administración, ver sugerencia 1552 abajo)**: `POST {id}/Reenviar` y `{id}/Abonar` solo quien hizo el pedido, su vendedor (claim «Vendedor» o
  usuario del vendedor) y Almacén, Dirección e Informática (Administración NO): `PermisosDevueltos` (mismo núcleo que RetencionPorFalta/Decidir), 403
  de usted. «Ya está aquí» (`HaVuelto`, las dos rutas): Almacén, Dirección e Informática. El GET de Devueltos sigue abierto a empleados y vendedores.
  Los GET de EnviosAgencias con datos personales (Pendientes, PorPedido, Tramitados, Historia, Propuesta, UltimoEnvioCliente…) dan 403 a un token de
  cliente de la tienda (`ValidadorAccesoCliente.EsClienteTienda`); la app del cliente usa PedidosClienteController.
- **Devueltos: `Resuelto` (sugerencia 1329)**: `EnvioDevueltoDTO.Resuelto` (solo lectura, `ReglaDevueltoResuelto`) = la caja ha vuelto
  (#870) + decisión tomada + (si es Reenviar) el reenvío ya tramitado; y siempre los `EntregadoPorLaAgencia` (Carlos 18/11/26: si la agencia acabó entregando, ya no se espera caja).
  Desde el 02/12/26 (con el script Issue1552b), «Abonar» solo está resuelto con el abono apuntado: ver «Circuito completo de devoluciones». La API devuelve todos; Nesto oculta los resueltos por defecto
  (casilla «Ver también los resueltos») y tiene una caja de lectura que llama a `POST api/EnviosAgencias/HaVuelto` {Codigo}.
- **Devueltos por pedido (sugerencia 1356, 19/11/26)**: `GET api/EnviosAgencias/Devueltos?empresa=&pedido=` filtra en la consulta (misma
  ventana de 60 días); sin `pedido`, como siempre. Lo usa la pestaña «Entrega» del pedido en Nesto. Reenviar/Abonar
  no son libres: los decide `PermisosDevueltos` (ver «quién decide» arriba; desde el 02/12/26 también Administración).

### Devueltos: solo lo que vuelve, y la decisión apuntada antes de que llegue (sugerencia 1552, 02/12/26)
- **El diseño de la pestaña Devueltos lo decide Aida** (Logística/Administración, quien la usa); Carlos lo aprueba. Lo pidió en la
  sugerencia 1552: en Devueltos solo los devueltos de verdad (4) y los incidentados que Logística marque «vuelve»; la decisión (abonar o
  volver a enviar) se apunta desde Incidentados en cualquier momento y queda guardada. Condición de Carlos: «no depender de que nadie se
  acuerde después» (antes se apuntaba en un papelito).
- **Nombre en pantalla (Carlos y Aida, 02/12/26): «Solicitada devolución a origen»**. Todos los textos que ve el usuario (mensajes del
  POST/DELETE, 403 `MENSAJE_VUELVE`, 409 `NO_INCIDENTADO`, 503 sin script y la nota de `Observaciones` en EnviosHistoria) hablan de
  «solicitar la devolución a origen» / «quitar la devolución solicitada». Los IDENTIFICADORES siguen siendo «Vuelve» y no se cambian:
  ruta `/Vuelve`, clases `ReglasVuelve`/`EnvioVuelveDTO`, propiedades `Vuelve`/`FechaVuelve`/`UsuarioVuelve`, parámetro `soloVuelven`,
  tabla `EnviosAgenciaVuelve` y los valores grabados en EnviosHistoria (`Campo = "Vuelve"`, «Vuelve»/«NoVuelve»), para no tocar datos guardados.
- **Marca «vuelve» (en pantalla, «Solicitada devolución a origen»)**: `dbo.EnviosAgenciaVuelve` (Envio PK, Fecha, Usuario; fuera del EDMX, `Scripts/Issue1552_EnviosAgenciaVuelve.sql`)
  + línea `Vuelve` en EnviosHistoria al marcar y al quitarla (`Infraestructure/Agencias/EnviosVuelven.cs`). `POST api/EnviosAgencias/{id}/Vuelve`
  (solo un incidentado; idempotente, `SinCambios`; 409 `YA_DEVUELTO` / `NO_INCIDENTADO`) y `DELETE …/{id}/Vuelve` (borra la fila, deja rastro
  con quién la puso; no toca la decisión). 404 y 503 sin el script, `{ Message, Codigo }` como HaVuelto.
- **La decisión anticipada NO es un mecanismo nuevo**: `Reenviar` y `Abonar` (#699) ya admitían un incidentado. Reenviar crea ya el envío
  nuevo en Pendientes y la guarda de #870 no lo deja salir hasta que la caja ha vuelto; si la agencia acaba entregando el original, el
  reenvío se anula solo (EntregadoPorLaAgencia). Abonar solo deja la decisión. Quién y cuándo: `UsuarioDecision`/`FechaDecision` de siempre.
- **Listados**: `GET api/EnviosAgencias/Devueltos?soloVuelven=true` = LA REGLA `ReglasVuelve.SaleEnDevueltos`: devueltos (4), incidentados
  marcados «vuelve» o cuya caja ya ha vuelto (#870) y, como siempre, los EntregadoPorLaAgencia. Sin el parámetro, como siempre (todos);
  sin el script, se ignora. Cada fila trae `Vuelve`, `FechaVuelve`, `UsuarioVuelve`. Para la pestaña Incidentados:
  `GET api/EnviosAgencias/Incidentados/Decisiones?empresa=` (mismas filas que Incidentados, forma de `EnvioDevueltoDTO`; 400 sin el script de #699).
- **Permisos (`PermisosDevueltos`, único sitio)**: Administración (Logística) entra en `GRUPOS_DECIDEN`: Reenviar, Abonar y «vuelve» los
  hacen quien hizo el pedido, su vendedor, Almacén, Dirección, Informática y Administración (403 `MENSAJE_DECIDIR` / `MENSAJE_VUELVE`).
  «Ya está aquí» (`GRUPOS_HA_VUELTO`) sigue solo Almacén, Dirección e Informática. Sustituye lo de «Administración NO» del 19/11/26.

### Al vendedor solo se le pregunta lo que ya se ha decidido que vuelva (Carlos 03/12/26; NestoApp 2.30.0)
- Caso: NestoApp 2.30.0 (pantallas «envios-devueltos»/«envio-devuelto») llama a `GET api/EnviosAgencias/Devueltos?empresa=1` (y `…&pedido=N`) SIN
  `soloVuelven=true`: la API le devolvía también los incidentados sin «Solicitada devolución a origen» y el vendedor David pulsó
  «Reenviar» en seis en un minuto (`POST …/{id}/Reenviar`), creando reenvíos que nadie había pedido; Aida (Logística) los vio como decisiones
  falsas. Carlos: el sistema solo debe preguntar al vendedor qué hacer «cuando ya se ha decidido que venga devuelto».
- **(a) `Devueltos` filtra SIEMPRE** con `ReglasVuelve.SaleEnDevueltos` (devueltos 4, incidentados marcados «vuelve» o cuya caja ha vuelto, y
  los EntregadoPorLaAgencia), venga o no `soloVuelven` (se acepta por compatibilidad y ya no cambia nada), para todos. Quién lo usaba sin el
  parámetro: NestoApp 2.30.0 y la pestaña «Entrega» del detalle del pedido en Nesto (`CargarDelPedido`, `?pedido=N`), los dos para preguntar
  al vendedor; la pestaña Devueltos de Agencias ya mandaba `soloVuelven=true` y la de Incidentados usa `Incidentados/Decisiones`. Nadie
  legítimo necesitaba la lista sin filtro, así que no hay parámetro para pedir «todos». Sin el script Issue1552, como antes (nadie puede marcar).
- **(b) Defensa en profundidad**: `POST …/{id}/Reenviar` y `…/{id}/Abonar` sobre un INCIDENTADO (3) sin marca «vuelve» y cuya caja no ha vuelto
  (LA REGLA pura `ReglasVuelve.DevolucionSinSolicitar`; lectura `IServicioReenviosEnvio.DevolucionSinSolicitarAsync`), si quien lo pide NO es de
  `PermisosDevueltos.GRUPOS_DECIDEN` (Almacén, Dirección, Informática, Administración) —es decir, solo tiene permiso por ser el vendedor o haber
  hecho el pedido— → 409 `{ Message, Codigo = "DEVOLUCION_NO_SOLICITADA" }`: «Este envío (N) sigue en reparto con incidencia: Logística aún no ha
  solicitado su devolución a origen, así que todavía no hay que decidir si se vuelve a enviar o se abona. Si el cliente necesita otra cosa,
  hable con Logística (Administración).». Va DESPUÉS del 403 de permisos. Logística y los demás grupos siguen apuntando la decisión anticipada
  de la sugerencia 1552. Los devueltos (4) no cambian. Sin el script Issue1552, no se bloquea (como antes). `CambiarDecision` no se toca (solo
  cambia una decisión ya tomada).
- Los seis reenvíos que ya creó David NO se tocan desde aquí: Logística decide (anular con `CambiarDecision` → SinDecidir, que anula el reenvío
  si aún no tiene etiqueta). NestoApp: issue gemela para tratar el 409 `DEVOLUCION_NO_SOLICITADA` (enseñar el Message). Tests en
  `ReenviosEnvioTests` (el controlador siempre pide `soloVuelven`, vendedor y quien hizo el pedido 409 en los dos, con la marca sí, Logística y
  Almacén sí, devuelto de verdad sí, sin script como antes, la regla).

### Circuito completo de devoluciones (Carlos 02/12/26)
El circuito de punta a punta: (1) Logística marca un incidentado «Solicitada devolución a origen»; (2) sale en Devueltos; (3) se apunta qué
se hará al llegar (Abonar o Reenviar), y se puede cambiar mientras no llegue; (4) Almacén lee la caja («ha vuelto»); (5a) si era para
abonar, escanea en Nesto lo que viene y se hace la rectificativa solo de eso; (5b) si era para reenviar, sale la etiqueta nueva. Todo
aditivo: sin `Scripts/Issue1552b_CircuitoDevoluciones.sql`, como antes (los endpoints nuevos que escriben dan 503 `SIN_SCRIPT`). Errores
nuevos siempre `{ Message, Codigo }` (`CodigosCircuitoDevoluciones`). Código: `AbonosEnvio.cs`, `AbonoEnvioDevuelto.cs`,
`CambioDecisionEnvio.cs`, `EntregaTrasDevolucion.cs` (en `Infraestructure/Agencias/`).
- **El abono consta (punto 1)**: `dbo.EnviosAgenciaAbonos` (fuera del EDMX: Envio, Tipo `Circuito`/`Manual`/`NoProcede`, Empresa,
  PedidoAbono, FacturaAbono, FacturaOriginal, Parcial, Unidades, Importe, Motivo, Usuario, Fecha; una fila por rectificativa) + línea
  `Abono` en EnviosHistoria. LA REGLA `ReglaDevueltoResuelto`: con la tabla, «Abonar» está resuelto SOLO si consta el abono o «no procede»
  (haya vuelto la caja o no); sin ella, como antes (la caja basta). `EnvioDevueltoDTO` gana `AbonoHecho`, `FacturasAbono`, `PedidosAbono`,
  `FechaAbono`, `UsuarioAbono`, `AbonoParcial`, `AbonoNoProcede`, `MotivoAbono` (y `PuedeCambiarDecision`, punto 3). A mano:
  `POST …/{id}/AbonoHecho` {Factura (tiene que existir: 400 `FACTURA_NO_EXISTE`), Parcial, Motivo} (sin decidir: apunta «Abonar»; Reenviar
  409 `DECISION_REENVIAR`) y `POST …/{id}/NoProcedeAbonar` {Motivo} (solo con «Abonar»: 409 `NO_ES_ABONAR`). Permisos
  `PermisosDevueltos.PuedeAbonarEnvio`: Almacén, Dirección, Informática y Administración (no el vendedor ni quien hizo el pedido).
- **Abonar escaneando (punto 2)**: `GET …/{id}/LineasParaAbonar` (cualquier empleado; siempre 200 si existe) → {Envio, Empresa, Pedido,
  Cliente, Contacto, Nombre, Decision, HaVuelto, FechaHaVuelto, AbonoHecho, FacturasAbono, Criterio, Pickings, Facturas [{Empresa, Factura,
  FechaFactura, Cliente, Contacto, Albaranes, Lineas = las de GET …/CopiarFactura/Lineas}], AlbaranesSinFacturar, OtrosEnviosDelPedido,
  Abonable, Avisos, Mensaje}. LA REGLA `ReglasLineasEnvio.Seleccionar`: con los pickings del envío (EnviosAgenciaPickings) las líneas de
  esos pickings (`Criterio` «Pickings»); sin dato o si no casan, todo lo servido del pedido («Pedido», aviso si el pedido tiene más envíos);
  «salió» = Estado ≥ 2; se buscan en la empresa del envío, la 1 y la espejo (pedido traspasado). Sin pedido o sin facturar: 200 sin
  facturas y con Mensaje. Una factura que agrupa pedidos (fin de mes) solo trae las líneas del envío. `POST …/{id}/Abono` {Lineas [{Factura?
  (obligatoria si hay varias facturas), Pedido?, NumeroOrden, Cantidad, NoVendible}], Ensayo (POR DEFECTO true), Motivo, Forzar} (o
  `?forzar=true`) → `AbonoEnvioResultadoDTO` {Envio, Ensayo, DecisionApuntada, Forzado, Lineas [{Factura, Pedido, NumeroOrden, Producto,
  Texto, Cantidad, Precio, BaseImponible, ImporteIVA, ImporteRE, Total, NoVendible}], Unidades, BaseImponible, ImporteIVA, ImporteRE, Total
  (en positivo, proporcional a lo facturado), Parcial, Abonos [{FacturaOriginal, Exitoso, PedidoAbono, FacturaAbono, Unidades,
  BaseImponible, Mensaje}], Estado (EstadoAbonoEnvioDTO), Avisos, Mensaje}. La rectificativa la hace el MISMO
  `IGestorCopiaPedidos.CopiarFactura` que `POST api/PedidosVenta/CopiarFactura` (una por factura: InvertirCantidades, CrearAlbaranYFactura,
  MantenerCondicionesOriginales, Lineas, LineasNoVendibles, comentario «[Abono del envío N devuelto por la agencia] motivo»); sus «ya
  abonado» siguen mandando. Caja sin volver: 409 `CAJA_NO_HA_VUELTO` salvo forzar (Almacén y Dirección, `PuedeForzarAbono`; si no, 403
  `FORZAR_SIN_PERMISO`; deja línea `Abono`/«Forzado» en la historia). Sin decidir: se apunta «Abonar» (en ensayo, solo se avisa). 400
  `LINEAS_INVALIDAS` (todos juntos) / `COPIA_FALLIDA` (la primera falla: nada escrito); si falla una factura posterior, 200 con aviso.
  Parcial = queda algún PRODUCTO del envío sin abonar (los portes no cuentan). Ninguna transacción propia (MSDTC). Sin el script, el ensayo
  va y el abono real da 503. `LineaFacturaParaCopiarDTO` gana `PorcentajeIVA`, `ImporteIVA`, `ImporteRE` (aditivo).
  **Límite conocido (sin cambiar)**: la línea de abono vuelve al almacén de la línea original sin ubicación y «No vendible» solo queda en
  el comentario del abono (NestoAPI#863 corte 1).
- **Cambiar la decisión (punto 3)**: `POST` o `PUT …/{id}/CambiarDecision` {Decision Abonar|Reenviar|SinDecidir, Motivo (obligatorio), y con
  Reenviar los datos del Reenviar} → {Envio, Pedido, DecisionAnterior, Decision, SinCambios, EnvioNuevo, EnvioAnulado, Avisos, Mensaje}.
  Solo con la caja sin volver (409 `CAJA_YA_HA_VUELTO`) y sin abono ni «no procede» (409 `ABONO_HECHO`); EntregadoPorLaAgencia, 409
  `DECISION_FINAL`; la misma decisión, 200 `SinCambios`. De Reenviar a otra cosa: el reenvío se ANULA por el mismo lote SQL que la anulación
  de `ReenvioEntregadoPorLaAgencia` (`AnularReenvioPorCambioAsync`), SOLO si sigue PENDIENTE (Estado -1: al imprimir su etiqueta pasa a en
  curso); si no, 409 `REENVIO_CON_ETIQUETA` («avise a Logística»). A Abonar la fila guarda EnvioAnulado y quién/cuándo nuevos; a SinDecidir
  se borra (GRANT DELETE del script). Si el reenvío añadió portes, aviso para quitarlos. De Abonar a Reenviar: el Reenviar de siempre
  sustituyendo la fila en su transacción (`ReenviarSustituyendoAsync`). Sin decidir no es un cambio: va por Reenviar/Abonar (sin la
  condición de la caja). Rastro `Decision` en EnviosHistoria (de qué a qué, motivo y usuario). Permisos: los de decidir (`PermisosDevueltos`).
  `PuedeCambiarDecision` (LA REGLA `ReglasCambioDecision.PuedeCambiar`): con el script, Abonar o Reenviar con el reenvío pendiente, sin caja
  ni abono.
- **La agencia acaba entregando (punto 4)**: `ReenvioEntregadoPorLaAgencia`, solo en la transición del SEGUIMIENTO a Entregado (2; no un
  cierre a mano ni el repartidor), con «Abonar» o con la marca «vuelve» y sin decidir: sin abono hecho, la decisión pasa a
  EntregadoPorLaAgencia (sin reenvío anulado: necesita el CHECK del script; sin él, la decisión se queda), se quita la marca «vuelve» y
  campana + push NestoApp (`EntregadoNoAbonar`) a quien apuntó la decisión y a quien marcó: «El envío N se dio por devuelto para abonar, pero
  la agencia lo ha ENTREGADO el dd/MM: no hay que abonarlo.». Con el abono YA hecho: la decisión se queda, se quita la marca y aviso a
  Administración: correo con prioridad alta a administracion@ (copia Logística) y campana `EntregadoYaAbonado` al grupo («URGENTE… ya se
  había abonado con la factura X…: revise si hay que volver a facturarlo.»). No es una urgente de la ventana roja (#775: no hay nada que
  contestar). Cada paso por separado; nunca rompe el seguimiento (ELMAH).
- **Devueltos sin límite para lo pendiente (punto 5)**: LA REGLA `ReglaDevueltosSinLimite`: la ventana de 60 días como siempre y, de antes,
  solo lo marcado «vuelve» o con Abonar/Reenviar sin resolver. `LectorDevueltosPendientes` lo saca de las tablas pequeñas
  (EnviosAgenciaReenvios y EnviosAgenciaVuelve, quitando ya en SQL lo resuelto; EnviosAgencia solo por clave) y luego se lee EnviosAgencia por
  Numero (mismo filtro de empresa y pedido). Si falla, ELMAH y la ventana de siempre. Medido de noche (l1, l2 de `MedicionConsultas`).
- **La etiqueta del reenvío, sola (punto 6)**: `POST …/{id}/HaVuelto?imprimirEtiqueta=true&impresora=` y `POST …/HaVuelto` {Codigo,
  ImprimirEtiqueta, Impresora} (o en la ruta). Tras marcar, si el reenvío espera etiqueta, el camino de SERVIDOR de la etiqueta del packing
  de Ariadna (`ServicioEtiquetaPacking.TramitarEImprimirAsync`, extraído sin cambiar el packing, con `PasosEtiquetaPackingApi` y el usuario
  de la petición): Tramitar si la agencia «registra al imprimir» (CTT, Innovatrans, reparto propio) y aún no tiene albarán, e
  ImprimirEtiqueta en la impresora pedida o en la de etiquetas del usuario para esa agencia (`ImpresorasAgencia`). GLS sin
  `Agencias:GlsTramitarPorApi`, Canteras y demás: su etiqueta sigue en Nesto. El fallo no deshace el «ha vuelto». `EnvioHaVueltoDTO` gana
  `QueHacer` (Abonar|Reenviar|SinDecidir; EntregadoPorLaAgencia → SinDecidir), `EtiquetaImpresa`, `Impresora`, `MotivoSinEtiqueta` y
  `ReenvioPendienteDeEtiqueta` {Envio, Agencia, NombreAgencia, CodigoBarras, Bultos, Estado, EtiquetaEnNesto} (null si no hay reenvío
  esperando o ya se imprimió). Nesto: con `EtiquetaEnNesto`, imprimir ese envío desde Agencias › Pendientes en el acto; Ariadna: mandar
  `ImprimirEtiqueta=true` y, si no sale, enseñar `MotivoSinEtiqueta` y destacar `QueHacer`.

### Prueba de entrega de cualquier agencia (10/11/26)
- `GET api/EnviosAgencias/{id}/PruebaEntrega` (`PruebasEntregaController`, permisos de `PermisosRepartoPropio.PuedeVerDatosPersonales`):
  siempre 200 con `PruebaEntregaEnvioDTO` (Disponible false + Mensaje si no hay: agencia sin prueba, sin entregar, la agencia
  falla); 403 sin permiso, 404 si no existe. Documento en base64 + TipoDocumento, o UrlDocumento. Nunca se guarda copia: se pide
  a la agencia en cada consulta. `GET api/RepartoPropio/Envios/{id}/PruebaEntrega` y `…/Firma` siguen igual.
- `ServicioPruebasEntrega` resuelve el proveedor por la agencia en el registro de perfiles SIN puerta y convierte cualquier fallo
  en mensaje (ELMAH). Proveedores: `PruebaEntregaRepartoPropio` (la de Ariadna + firma PNG), `PruebaEntregaCTT` (`cls/pods/{código}`
  con hash MD5 de código + centro + CP destino; receptor del evento 2100 del seguimiento), `PruebaEntregaGls` (GetExpCli: pod,
  NombreEntrega, DniEntrega y la imagen de la digitalización «POD», que hoy es un JPEG y se trae desde el servidor).
- **Agencia nueva** = una clase `IProveedorPruebaEntrega` + `IPerfilConPruebaEntrega` en su perfil (`PerfilesAgencias.cs`). Ni el
  endpoint ni Nesto cambian (Nesto: `MostradorPruebaEntrega` en ControlesUsuario, en Agencias › Tramitados y en el detalle del pedido).

### Reenvíos: solo sale lo que ha vuelto (NestoAPI#870, 16/11/26)
- El reenvío de «Reenviar» (#699) nace en Pendientes (corte 1). La caja del original «ha vuelto» = fila en `dbo.EnviosAgenciaHaVuelto`
  (fuera del EDMX, `Scripts/Issue870_EnviosAgenciaHaVuelto.sql`; Envio, Fecha, Usuario, Como Lectura/YaEstaAqui/AlImprimir, Codigo) + línea
  `HaVuelto` en EnviosHistoria (`Infraestructure/Agencias/EnviosHaVuelto.cs`). Idempotente; se marca aunque no tenga reenvío; solo lo que ha salido (Estado >= 1).
- `POST api/EnviosAgencias/{id}/HaVuelto` (Nesto, «Ya está aquí» en Devueltos) y `POST api/EnviosAgencias/HaVuelto` {Codigo} (Ariadna, Entradas › F6
  «Ha vuelto un paquete»: CodigoBarras exacto o con 1-4 cifras de bulto al final, o el número de envío tecleado). 404/409 (NO_HA_SALIDO,
  VARIOS_ENVIOS)/503 sin el script. Con reenvío esperando: campana `EnvioHaVuelto` + push NestoApp a quien lo pidió (no si lo marca él ni forzado).
- LA GUARDA (`ServicioEnviosHaVuelto.EsperandoCajaAsync`): reenvío (Decision Reenviar, < tramitado) sin vuelta del original → 409 `ESPERANDO_CAJA`
  en PUT (pendiente→en curso/tramitado), Tramitar, ImprimirEtiqueta, EtiquetaZpl y ConfirmarTramitacion; `?yaEstaAqui=true` fuerza y marca
  (AlImprimir). TramitarTodos (GLS) lo salta (`Resultado` EsperandoCaja). La propuesta de envío no reutiliza ese pendiente. Sin las tablas o si
  falla la comprobación: no actúa (ELMAH). EntregadoPorLaAgencia sigue igual. Devueltos trae HaVuelto/FechaHaVuelto/UsuarioHaVuelto/ComoHaVuelto/ReenvioEsperandoCaja.

### Qué picking lleva cada envío (incidencia 1328, 18/11/26)
- `dbo.EnviosAgenciaPickings` (Envio, Picking, FechaAlta, Usuario; PK Envio+Picking; fuera del EDMX, `Scripts/Issue1328_EnviosAgenciaPickings.sql`;
  sin ella, todo como antes y ELMAH una vez). Un único punto: `RepositorioPickingsEnvio` (`Infraestructure/Agencias/PickingsEnvio.cs`, nunca lanza).
  Se apunta (unión, nunca se quita) con los pickings de las líneas del pedido en curso o en albarán (`ReglasPickingsEnvio.PickingsDeLasLineas`) al
  crear en curso por POST api/EnviosAgencias, en DesdePedido (nuevo, pendiente reutilizado, ampliación; también el packing de Ariadna) y en el PUT
  de un envío aún en el almacén que queda en curso o más (`ApuntarAlModificar`). El reenvío (#699) copia los del original; el retorno de
  GestionEnTransito lleva `SIN_MERCANCIA` (0). La etiqueta pendiente (estado -1), las paradas de notas y las notas de cobro no apuntan (sin dato).
- LA REGLA (`AplazamientoPedidoConPicking.YaLoTieneLaAgencia(envios, pickings, …)`, `EnvioDelPedido.PuedeLlevar`): la agencia «ya tiene» las
  líneas que cambian de fecha si un envío del pedido tramitado o más (no devuelto ni reparto propio por entregar) PUEDE llevarlas: con dato, si
  lleva alguno de sus pickings; sin dato, si no está terminado (entregado 2 o cerrado a mano 5: lo terminado no puede contener lo que sigue en el
  almacén). Lo mismo filtra las etiquetas a anular y los envíos del reparto propio a los que se mueve el día. La usan el PUT del pedido (por línea)
  y AvisarLogisticaAplazamiento. Caso 930358: el 250999 entregado (picking 100095) ya no bloquea aplazar el 100114.

### Cambiar el reembolso de un envío sin tramitar no contabiliza nada (envío 251932, 04/12/26)

- El caso: envío 251932 de CTT (pedido 932456, cliente 42171), en curso (Estado 0) con la etiqueta ya registrada en CTT. Alfredo pasó el
  reembolso de 645,06 a 0 con «cambio confirmado por la agencia por teléfono» (#725) y 30 s después lo tramitó. La modificación metió un
  «Deshago Reembolso 932456 a CTT» de 645,06 (cliente al Debe, 55500092 al Haber) de algo que nunca se había contabilizado: descuadre en la
  55500092 («Aviso descuadre en Agencia») que Administración quitó a mano.
- LA REGLA (`TramitacionEnviosService.SinTramitarNoHayReembolsoContabilizado`, el único punto, al principio de
  `ContabilizarModificacionReembolsoAsync`): si el envío estaba pendiente o en curso (Estado < `ESTADO_TRAMITADO`) ANTES del cambio, no hay
  nada que deshacer ni rehacer, porque el reembolso se contabiliza (o se difiere, #742) al tramitar con el importe que tenga entonces. Se
  guardan igual el campo, la historia y Modificaciones; solo no hay apuntes. Se mira el estado anterior, no el que trae la petición: «Modificar
  datos» (`ModificarDatosAsync`) lo toma antes de `AplicarCambios` y el PUT con cambio confirmado pasa `registrado.Estado`
  (`GuardarCambioConfirmadoPorAgenciaAsync(…, estadoAnterior, …)`).
- Tramitado, entregado (#809), incidentado, devuelto (sugerencia 544) o cerrado a mano: como antes (Deshago/Rehago, o nada si hay fila
  diferida sin contabilizar de #742; nada en la 14).

### Pasar a tramitado «a mano» un envío con reembolso, no (Carlos 04/12/26, «Bloquearlo»)

- El hueco que dejó la sección anterior: el reembolso se contabiliza (o se deja pendiente para la entrega, #742) SOLO en el camino normal
  de tramitar (POST …/Tramitar, …/ConfirmarTramitacion, TramitarTodos: `ReembolsoAlTramitarAsync`). Comprobado en el código que dos caminos
  cambian el Estado a mano: el PUT api/EnviosAgencias/{id} (copia el Estado del cuerpo) y POST …/{id}/ModificarDatos (`AplicarCambios` copia
  `datos.Estado`). Si por ellos un envío pasa de pendiente o en curso a tramitado o más, nadie contabiliza su reembolso: el PUT no
  contabiliza nada, y «Modificar datos» tampoco, porque mira el estado ANTERIOR (`SinTramitarNoHayReembolsoContabilizado`).
- LA REGLA (`ReglaTramitarAManoConReembolso.Motivo`, el único punto, en los dos caminos y antes de nada más): estado anterior <
  `ESTADO_TRAMITADO`, estado nuevo >= `ESTADO_TRAMITADO` y reembolso > 0 → 400 de usted («Tramítelo por el camino normal (Tramitar) para que
  se contabilice») y no se guarda nada (en «Modificar datos», antes de hablar con la agencia). Ni con la confirmación de la agencia (#725):
  el problema es la contabilidad, no la agencia.
- Se puede, como siempre: sin reembolso (o con el -1 «no cobrar»), tramitado → tramitado o más, pendiente → en curso, y el reparto propio
  (agencia 14): su reembolso no se contabiliza al tramitar sino al entregar contra la caja del repartidor (`MomentosContabilizarReembolso`).
- Incluye entregado, incidentado, devuelto y cerrado a mano desde un envío nunca tramitado (todos son >= 1). El cierre manual de
  `CierreManualEnvio` va por su propio endpoint y no pasa por la regla.
- Tests: `ReglaTramitarAManoConReembolsoTests`, `PutEnviosAgenciaReembolsoTests` (TramitarAMano_*) y `ModificarDatosReenvioAgenciaTests`
  (TramitarAMano_*).

### Comparativa con agencias sombra: job retirado (Carlos 14/12/26)
- El job de Hangfire `comparativa-agencia-sombra` (diario a las 6:30) registraba en `ComparativaAgenciaSombra` qué envíos reales habría ganado
  cada agencia SOMBRA (`AgenciasTransporte.EsSombra = 1`, p. ej. CTT antes de entrar) y a qué coste. Desde octubre no queda ninguna agencia
  sombra y corría en vacío: se ha quitado su alta del arranque y `Startup` hace `RecurringJob.RemoveIfExists("comparativa-agencia-sombra")`
  (el patrón de los jobs retirados) para que desaparezca del servidor al publicar.
- Se quedan, por si vuelve a haber una agencia sombra: el servicio `ComparativaAgenciaSombraJobsService`, la tabla y el backfill bajo demanda
  `POST api/Agencias/ComparativaSombra/Recalcular?dias=30` (`AgenciasTarifasController`). Para volver a tenerlo a diario, deshacer el cambio
  de `Startup.cs`.
- Test: `ComparativaAgenciaSombraJobsServiceTests.Startup_ElJobDiarioSeRetira_YElServicioSeQueda` (lee `Startup.cs`).

## El reenvío de GLS no saca etiqueta al volver la caja (incidencia 1680, 14/12/26)

Caso: Alfredo marcó «ha vuelto» el 251667 (GLS, «Reenviar») y salió una pegatina del reenvío 252192, que seguía en Pendientes sin
tramitar. La imprimía la API (`EtiquetaDelReenvio` con `imprimirEtiqueta=true` y `Agencias:GlsTramitarPorApi` encendido), no Nesto.

Desde hoy, en `EnviosAgenciasController.EtiquetaDelReenvio`: si el reenvío es de GLS (`AgenciasGls.Es`), no se imprime nada aunque se
pida (Nesto ya no la pide desde `da7906d0`; Ariadna sí), con o sin el interruptor. Queda `ReenvioPendienteDeEtiqueta` y
`MotivoSinEtiqueta` = `MOTIVO_GLS_SIN_ETIQUETA_AL_VOLVER` («con GLS la etiqueta sale al tramitar el envío en Agencias › Pendientes.»).
Las demás agencias, igual que antes. Tests: `EtiquetaReenvioHaVueltoTests` (Incidencia1680_*).

## Envíos perdidos por la agencia: reponer sin cobrar, coste al gasto de la agencia (17/12/26)

Cuando la agencia pierde un envío (tramitado o incidentado, sin reembolso, que no es de la 14) se REPONE al cliente sin volver a facturar
y el coste de lo perdido va al gasto de esa agencia. Las agencias no pagan nunca: no hay reclamación (Carlos lo quitó el 17/12/26, ni
columnas ni endpoints apagados).

- `GET api/EnviosAgencias/{id}/Perdido`: la preparación (líneas de producto del pedido, facturas, recibos que se retendrían, cuenta del
  gasto, `PuedeRegistrar`/`MotivoNoPuede`/`CodigoNoPuede`, `PuedeGestionar`, `VeCoste`, `Registro` si ya está).
- `POST api/EnviosAgencias/{id}/Perdido` con `{Solucion: "Reponer", Lineas?, Motivo, RetenerRecibo = true, Ensayo = true}`. Por defecto
  ENSAYO. De verdad, TODO O NADA en una transacción y con `sp_getapplock` por envío: nota de entrega de reposición (`YaFacturado`, todo
  junto, comentario «REPOSICIÓN del envío N …», `PedidoOrigen` = el pedido), asiento del coste en el diario contable `_PerdAgen`
  (Debe la cuenta de gasto de la agencia, Haber la variación de existencias de cada grupo; concepto con agencia y envío), recibos del
  pedido en cartera sin remesa retenidos hasta que se entregue la reposición, fila en `dbo.EnviosAgenciaPerdidos`, historia del envío
  (campo «Perdido», sin importes) y rastro en Modificaciones (`EnvioPerdido`, sin coste). Tras confirmar, si había un reenvío pendiente
  del envío perdido se anula, y aviso al vendedor.
- `GET api/EnviosAgencias/Perdidos?soloAbiertos=true` (la pestaña «Perdidos»; abiertos = la reposición aún no entregada) y
  `GET api/EnviosAgencias/Perdidos/Productos?desde=&hasta=&agencia=` (control de los productos perdidos por agencia, por la fecha del
  ENVÍO; sin fechas, el último año).
- `POST api/EnviosAgencias/{id}/Perdido/Aparecido` con `{Que: AntesDeReponer|Entregado|HaVuelto, Lineas, Motivo, Ensayo}`:
  AntesDeReponer anula la nota y deshace el asiento (409 `NOTA_EN_MARCHA` si la nota ya está en picking o servida); Entregado solo apunta y
  avisa (el cliente se queda con los dos); HaVuelto: ver «La caja perdida vuelve al almacén» más abajo (antes 409 `HA_VUELTO_PENDIENTE`).
- Retrasados, Incidentados, Devueltos e Incidentados/Decisiones quitan los envíos perdidos registrados; con `incluirPerdidos=true` salen
  marcados (`Perdido`, aditivo).
- La propuesta de envío de la nota de reposición no ofrece la agencia que lo perdió (aviso `REPOSICION_ENVIO_PERDIDO`).
- Al entregarse la reposición (gancho en `ReenvioEntregadoPorLaAgencia`) se liberan los recibos; el job `agencias-perdidos` (L-V 9:35)
  libera los que se quedaran.
- Quién: registrar y «ha aparecido», quien puede abonar un envío (`PermisosDevueltos.PuedeAbonarEnvio`). El COSTE (líneas, total, importe
  del asiento) solo lo ven Dirección, Informática y Compras: UNA regla `ReglasEnvioPerdido.VeCoste` y `Ocultar` en todas las respuestas
  (campo `VeCoste`); historia, Modificaciones, avisos y mensajes no llevan importes para nadie. El número de asiento sí lo ven todos.
- Cuenta del gasto: parámetro `Agencias.CuentaPerdidas.{agencia}` en «(defecto)» o, sin él, la de la agencia (1, 2, 3 y 5 GLS 62400016,
  4 y 6 OnTime 62400015, 8 y 9 Correos Express 62400005, 10 62400006, 12 62400019, 13 62400020); sin cuenta, 409 `SIN_CUENTA`.
- Bloqueados con 409 claro (no se hacen a medias): `ABONAR_PENDIENTE` (abonar sin reponer: `CopiarFactura` siempre mete el stock de
  vuelta, y lo perdido no vuelve; qué hay que decidir, en «Abonar un envío perdido: por qué sigue en 409»), `CON_REEMBOLSO`, `REPARTO_PROPIO`.
- Diario de productos: se queda `_EntregFac` (lo usan invariantes, guardias de la nota, `TerminarNotaEntrega` y `prdCrearAlbaranVta`);
  solo cambia el texto de la baja de stock de la nota de reposición («Reposición envío N perdido por X», `TextoBajaStockNota`). El control
  de lo perdido sale de la tabla, no del diario.
- Pedido perfecto: la nota de reposición no cuenta como entrega incompleta (`LectorPedidoPerfectoSql`).
- Script: `Scripts/EnviosAgenciaPerdidos.sql` (tabla, parámetros y alta idempotente del diario `_PerdAgen` en `dbo.Diarios` para las
  empresas 1 y 3, con Sistema = 1, Caja = 0, Predefinido = 0 y Estado = 0, que es de donde lo lee `prdContabilizar`; SIN LANZAR). Sin la
  tabla o sin el diario de la empresa (`IDatosEnviosPerdidos.DiarioDisponibleAsync`), 503 `SIN_SCRIPT` antes de escribir nada, y la
  preparación sale con `PuedeRegistrar = false` y ese código.
- «Abonar» sigue bloqueado con 409 y la preparación y cada fila lo dicen de antemano: `PuedeAbonar`/`MotivoNoPuedeAbonar` (siempre false).
  `PuedeHaVuelto`/`MotivoNoPuedeHaVuelto` dicen si se puede apuntar que la caja ha vuelto (aditivos).
- Tests: `EnviosPerdidosTests` y `CaminosTodoONadaLocalDbTests.EnvioPerdido_*` (LocalDB: fallo del rastro o del asiento no deja nada).

### La caja perdida vuelve al almacén («Ha aparecido» › «Ha vuelto», 17/12/26)

`POST api/EnviosAgencias/{id}/Perdido/Aparecido` con `{Que: "HaVuelto", Motivo, Ensayo = true}`. Solo la caja ENTERA: sin `Lineas`, todas
las del registro; con `Lineas`, tienen que ser exactamente las del registro y sus unidades (si no, 400 `LINEAS_INVALIDAS`: una caja a
medias cambia el coste y el KPI de la agencia, que con «HaVuelto» quita el coste entero y la cuenta como recuperada). De verdad, TODO O NADA
con el mismo `sp_getapplock` por envío (`EscrituraEnviosPerdidosSql.HaVueltoAsync`):
- entra el stock de cada línea en SU almacén (el de la línea del pedido) por el núcleo `MovimientoTraspasoStockSql` → `prdExtrProducto`
  (su único punto), con un NºTraspaso nuevo y el diario de PRODUCTOS propio `_PerdAgen` (texto «Vuelve envío N perdido por X»). No es
  `_EntregFac` a propósito: prdExtrProducto trata aparte sus líneas con LinPedido. Lleva NºTraspaso, así que no cuenta como pérdida
  desconocida; está en la lista blanca de `preextr-pendiente` (`CatalogoInvariantes.DIARIOS_PRODUCTO_AL_MOMENTO`).
- en un almacén con ubicaciones y producto que se ubica, «pendiente de ubicar» por la puerta (`IPuertaUbicaciones.EntradaPorEnvioPerdidoVuelto`,
  tipo `EnvioPerdidoVuelto`), porque prdExtrProducto llamado desde la API no toca Ubicaciones.
- el coste de esas líneas, al revés, en el diario contable `_PerdAgen` (`ReglasEnvioPerdido.AsientoCoste(…, deshacer: true)`), con la
  cuenta del registro; la fila queda `Aparecido = HaVuelto` y `AsientoDeshecho` = el contraasiento; historia y rastro sin importes.
- NO se tocan: la nota de reposición (el cliente sigue esperando lo suyo), los recibos (se liberan como siempre al entregarse la
  reposición) ni el extracto del cliente.
- Postcondición: la fila en «HaVuelto» y nada del traspaso en PreExtrProducto.
- 503 `SIN_SCRIPT` (también en ensayo, para que la pantalla no pida confirmar) sin el diario de productos: alta idempotente en
  `Scripts/EnviosAgenciaPerdidos.sql` (`DiariosProducto`, empresas 1 y 3, Sistema = 1, RecalculaPrecioMedio = 0). La lista lo lee una vez
  por empresa (`IDatosEnviosPerdidos.DiarioProductosDisponibleAsync`) para `PuedeHaVuelto`.
- Riesgos contables vistos: el stock entra al coste medio del momento por prdExtrProducto (como cualquier traspaso de sistema, sin
  recalcular el precio medio), y el contraasiento usa el coste guardado en la fila, el mismo del asiento original: se anulan exactos.
- Tests: `EnviosPerdidosTests` (Aparecido_HaVuelto_*, HaVuelto_SoloLaCajaEntera, Lista_HaVuelto_*) y
  `CaminosTodoONadaLocalDbTests.EnvioPerdidoHaVuelto_*` (falla prdExtrProducto o el contraasiento: no queda nada, ni el número de traspaso).

### Abonar un envío perdido: por qué sigue en 409 (17/12/26)

«Abonar» (devolver el dinero en vez de reponer) se ha estudiado y NO se ha hecho; sigue el 409 `ABONAR_PENDIENTE`. Lo que hay que decidir:
- `CopiarFactura` NO es todo o nada: crea el pedido por EF y luego `prdCrearAlbaranVta` y `prdCrearFacturaVta` por separado (los «pasos
  reanudables» que Carlos dejó pendientes). Un fallo a medias dejaría una rectificativa sin la otra mitad.
- Sus líneas negativas de producto meten el stock de vuelta, y lo perdido no vuelve. Dos salidas, las dos con riesgo:
  (A) rectificativa con líneas de cuenta en lugar de productos: no devuelve stock, pero cambia comisiones, ventas y KPI por producto, el
  RE de esas líneas, `MotivoYaAbonado` por producto y lo que lee Verifactu de la vinculación con la factura original;
  (B) rectificativa normal de productos + una salida de stock compensatoria en `_PerdAgen`: el stock queda bien, pero son tres pasos en
  SP distintos sin transacción común y las ubicaciones quedarían «pendiente de ubicar» de algo que no está.
- Lo que no cambia en ninguna de las dos: el coste sigue al gasto de la agencia, y si la factura lleva varios pedidos solo se abonan las
  líneas del envío. Hace falta que Carlos elija A o B y, mejor, el diseño de pasos reanudables de la facturación.

## Borrar el reenvío pendiente de un original incidentado: «Dar por cerrado» el original (17/12/26)

`DELETE api/EnviosAgencias/{id}` de un envío que es `EnvioNuevo` de un reenvío (#699) sigue en 409, pero si el original sigue
INCIDENTADO y no es del reparto propio, el mensaje ya no dice «avise a Informática»: dice que se dé por cerrado ese envío (con su número
y pedido) en Incidentados, porque `DarPorCerrado` anula solo el reenvío pendiente (novedad 1366). Ese texto NO lleva la clave
`FK_EnviosAgenciaReenvios` (Nesto la cambiaría por su texto fijo y se perdería el número). Devuelto, reparto propio o sin original: el
mensaje de siempre. `EnviosAgenciasController.MensajeBorrarReenvioNuevo`; tests en `CrearEtiquetaPendienteTests`.

## Borrar un pendiente de GLS con código de barras: lo decide el servidor preguntando a GLS (envío 251983, 17/12/26)

En GLS el código de barras lo calcula Nesto al crear el envío, así que un pendiente con código no tiene por qué estar en GLS. Nesto lo
bloqueaba siempre. `GET api/EnviosAgencias/{id}/PuedeBorrarPendiente` → `{Envio, PuedeBorrar, Codigo, Motivo}` (aditivo; el DELETE no
cambia). Solo `PuedeBorrar = true` si: sin código (`SIN_CODIGO`), o GLS (`AgenciasGls.Es`: 1 y 5) sin grabación aceptada en
AgenciasLlamadasWeb (`CambiosGrabacionGls.DesdeLaBD`) Y GetExpCli (la consulta de solo lectura del seguimiento) sin expedición Y, en la
misma pasada, GLS SÍ devuelve el envío de control (el tramitado más reciente de esa agencia en 30 días): sin control, una respuesta vacía
podría ser de una uid equivocada (`NO_LO_TIENE`). Si no: `GRABADO_EN_GLS`, `GLS_LO_TIENE`, `GLS_NO_RESPONDE` («pruebe más tarde»),
`NO_SE_PUEDE_SABER` (sin leer la grabación, sin control o control vacío), `NO_ES_GLS` (otras agencias sin anulación remota, como antes),
`NO_PENDIENTE`. `ReglaBorrarPendienteGls` (pura) y `ComprobacionBorradoPendienteGls` (`Infraestructure/Agencias/Gls/BorradoPendienteGls.cs`).
Nesto lo pregunta antes de borrar un pendiente con código de una agencia sin anulación remota; con API vieja, como siempre.
Tests: `BorradoPendienteGlsTests` (cliente falso, nunca llama a GLS) y `CrearEtiquetaPendienteTests.GetPuedeBorrarPendiente_*`.

## Avisos al cliente de envíos retrasados, EN SOMBRA (propuesta del 17/12/26, Carlos 18/12/26)
- Propuesta en Documentos, «Propuesta avisos de retraso de envíos.md» (un correo «como Amazon» a los 3 días laborables sin entregar). Carlos
  decidió «en sombra primero»: programado, SIN mandar nada a nadie, apuntando cada día a quién se habría avisado y con qué texto.
- La lista de partida es LA de Retrasados: la consulta salió del controlador a `ConsultaEnviosRetrasados.LeerAsync` (un único punto; GET
  api/EnviosAgencias/Retrasados la usa igual que antes) y los perdidos se marcan con el mismo `PerdidosDeAsync`. `EnvioRetrasadoDTO.Pais` es aditivo.
- LA REGLA (pura) `ReglaAvisoRetrasoEnvio` (`Infraestructure/Agencias/AvisosRetraso/`): 3 laborables desde la salida (sin contar el día de salida;
  salida el lunes → el jueves) con `JobsFestivos.EsLaborable` y los festivos de Algete; +2 en Baleares y Canarias (CP 07, 35, 38; Ceuta y Melilla
  no); se avisa hasta 2 laborables después del umbral (un festivo o un día sin job) y no más tarde (`FueraDePlazo`: al arrancar no salen de golpe
  todos los viejos). Una sola vez por envío (la clave de la tabla). Fuera, con su motivo: reparto propio (14), perdido registrado, no tramitado
  (entregado, incidentado, devuelto, cerrado), sin pedido, El Edén, Amazon, clientes internos (31794, 9500, 10458), país distinto de España (0 =
  España), sin correo válido (se usa el primero del campo) y esperando a que el cliente lo recoja (PENDIENTE/DISPONIBLE PARA RECOGER, RECOGER
  EN DELEGACIÓN, PARCELSHOP, PUNTO DE RECOGIDA). La tienda online (31517) SÍ entra, marcada `TiendaOnline` (sin decidir: la sombra da los
  números con y sin ella).
- A quién: el correo del envío; las respuestas, al vendedor del envío (`ResponderA` = Vendedores.Mail, null si no tiene).
- El texto (`PlantillaAvisoRetrasoEnvio`, de usted): «Su pedido N salió de nuestro almacén el lunes 14 de diciembre con GLS y todavía no le ha
  llegado. Sentimos el retraso.», lo último que dijo la agencia, el enlace de seguimiento (`RegistroSeguimientoAgencias.UrlDeEnvio`), «Lo estamos
  vigilando con la agencia…» y el bloque de la app SIN pase (`BloqueAppCorreo.SinCliente(CorreoConBloqueApp.RetrasoEnvio)`, utm correo_retraso):
  el pase escribe en dbo.PasesAccesoApp y la sombra no escribe nada más. Al mandarlo de verdad, `BloqueAppCorreo.Html(…)` con pase. No promete fecha.
- `dbo.EnviosAgenciaAvisosRetrasoSombra` (`Scripts/EnviosAgenciaAvisosRetrasoSombra.sql`, SIN LANZAR; idempotente, SELECT e INSERT): una fila
  por envío con el correo entero (Para, ResponderA, Asunto, Html, Enlace). Sin la tabla: el job calcula y deja «[Avisos de retraso en sombra] Falta
  el script…» en ELMAH (una vez al día), los GET salen vacíos con TablaDisponible = false.
- Job `agencias-avisos-retraso-sombra` L-V 11:20 (festivos de Algete fuera; tras las vueltas de la mañana del seguimiento), sin reintentos.
  Interruptor `Agencias.AvisoRetrasoCliente` en ParametrosUsuario «(defecto)»: sin fila = Sombra; «Apagado» = nada; «Encendido» NO manda todavía,
  funciona como Sombra y lo dice (`TextoModo`). Caché de 5 minutos.
- `GET api/EnviosAgencias/AvisosRetraso/Sombra?desde=&hasta=` (por defecto los últimos 7 días, como mucho 92): modo, resumen por día y agencia
  (Avisos y TiendaOnline), Total/TotalSinTiendaOnline y cada aviso con su texto. `POST …/AvisosRetraso/Sombra/Calcular?ensayo=true` (ensayo por
  defecto): lo de hoy con los que quedan fuera y su motivo (`Fuera`) y los que aún no (`AunNo`); sin ensayo apunta como el job (nunca manda).
  Permisos: Dirección, Informática y quien puede abonar un envío (`PermisosDevueltos.PuedeAbonarEnvio`: Almacén y Administración); 403 al resto
  y a los clientes de la tienda.
- Pendiente de decidir para encenderlo: si la tienda online entra, a quién responden (vendedor o Tienda Online), el aviso al vendedor en la campana
  y si hay segundo aviso. Comparar la sombra con lo que de verdad pasó (cuántos se entregaron al día siguiente) antes de mandar nada.

## Seguimiento de un envío dentro de Nesto (novedad 1743, 21/12/26)
- Por qué: Nesto va por escritorio remoto y el enlace de seguimiento se abría en el navegador DEL SERVIDOR; la web pública de CTT
  (`cttexpress.com/localizador-de-envios?sc=…`) no enseña nada a la IP de RDS2016 (desde el correo, en el PC del usuario, sí). La API
  ya habla con la API de integración de CTT con credenciales. Decisión de Carlos: enseñar el seguimiento DENTRO de Nesto, leído por la API,
  con interfaces: lo común en un sitio y lo de cada agencia en su clase; en Nesto, nada propio de una agencia.
- LO ÚNICO que implementa una agencia nueva: `IEventosSeguimientoAgenciaRemota.ConsultarEventosAsync(albaran)` → lista de
  `EventoSeguimientoRemoto {Fecha, Codigo, Descripcion, Detalle, Lugar, Estado?}` del más reciente al más antiguo (vacía = no lo encuentra o
  sin pasos; lanza `CupoAgenciaAgotadoException`/`AgenciaRemotaException`), en `IAgenciaRemota.cs`. Opcional: si la agencia sale por un
  decorador, el decorador lo reenvía (CTT: `AgenciaRemotaCTTConReintentos`, con reintentos de transitorios).
- Hoy SOLO CTT. Misma petición que el estado (`AgenciaRemotaCTT.RutaHistorial` / `EventosDeHistorial`, también en `PruebaEntregaCTT`) y la misma
  tabla `ESTADOS_CTT`; `LeerTodosLosEventos` lee todos los eventos (no solo STATUS; el tipo va delante del código si no es STATUS) con los campos
  que ya se leían: `type`, `code`, `description`, `event_date`, `detail.incident_type_name`. CTT no da el lugar en eso: `Lugar` null. Estado
  nuestro solo en los STATUS de código conocido (anulado, no). Con 429 NO busca en el listado por fechas (solo da el último estado): sube el cupo.
  Sin probar contra CTT real (los tests construyen el JSON con esos campos).
- Las demás, no: GLS solo lee `estado`/`incidencia` de GetExpCli (habría que leer campos nuevos de su XML sin poder probarlo); Innovatrans
  tiene los estados e incidencias de DataTrans ya leídos, pero su decorador es el común (`AgenciaRemotaConReintentos`) y habría que darle uno
  propio; el reparto propio no es una agencia remota (su enlace es nuestra página firmada y se ve desde cualquier sitio). Siguen abriendo su página.
- `GET api/EnviosAgencias/{id}/Seguimiento` (`EnviosAgenciasController.Seguimiento.cs`): 404 si no existe, 403 a clientes de la tienda; si no,
  SIEMPRE 200 con `SeguimientoEnvioDTO {Numero, Agencia, NombreAgencia, CodigoSeguimiento, Estado, Url (el de …/EnlaceSeguimiento),
  TieneEventos, AgenciaConsultada (aditivo: se le preguntó a la agencia), Eventos [{Fecha, Descripcion, Detalle, Lugar, Estado}], Mensaje}`.
  Solo lectura (ni estado, ni historia, ni AgenciasLlamadasWeb). `ConsultaSeguimientoEnvio` orquesta; `ReglaSeguimientoEnvio.Decidir` (pura)
  da el mensaje: sin interfaz «Esta agencia no da el detalle del seguimiento: se abre su página.»; sin código «El envío todavía no tiene número de
  seguimiento.»; lista vacía «{Agencia} no encuentra todavía este envío.»; cupo «{Agencia} no permite más consultas ahora mismo. Vuelva a
  intentarlo en unos minutos.» (no va a ELMAH, como «Actualizar estado»); error «No se ha podido consultar a {Agencia}: …» (a ELMAH).
- Nesto: `ControlesUsuario.Services.MostradorSeguimientoEnvio` + diálogo `SeguimientoEnvioDialog` (común, como la prueba de entrega).
  `TieneEventos` → la ventana con los pasos; `AgenciaConsultada` sin pasos → la ventana con el Mensaje y «Copiar enlace»/«Abrir en el
  navegador»; si no (agencia sin historial, API vieja o caída) → el navegador como antes. Lo usan el detalle del pedido (columna «Enlace») y
  Agencias («Abrir seguimiento»).
- Tests: `SeguimientoEnvioEventosTests` (parseo, orden, vacía, 404, 429, error, decorador, regla, consulta y endpoint con agencia falsa).

## El reembolso de una agencia de fuera liquida la factura de SU pedido (novedad 1747, 21/12/26)

Caso: cliente 31517, pedido 933261 contra reembolso con ASM. Al entregarse, el reembolso diferido (#742, `ContabilizarReembolsoAlEntregarAsync`
→ `ContabilizarReembolsoAsync`) apuntó −97,97 «S/Pago pedido 933261 a ASM c/31517» (Nº Documento «933261», usuario SeguimientoEnvios) SIN
liquidar la NV2620252 del propio pedido: la factura siguió como deuda vencida y retuvo nueve pedidos en el picking (eso ya lo arregla
`ReglaDeudaFacturasPedidoNombrado`, ver pedidos-venta.md). **Causa confirmada en el código, y no era la empresa:** el 31517 es
`Constantes.ClientesEspeciales.TIENDA_ONLINE` y la elección de siempre (`CalcularMovimientoLiqAsync`) devuelve null para la tienda online y
Amazon SIN mirar el extracto («sus cobros van por el circuito de canales externos»), así que `ConstruirApunteReembolso` lo deja suelto con
Nº Documento = el pedido. A cualquier envío contra reembolso de la tienda le pasaba igual. Además, para los demás clientes, la elección de
siempre mira solo `envio.Empresa` y elige por importe o el último, nunca por el pedido. (En qué empresa está la NV2620252 no se ha mirado en
la BD; si estuviera en la 3, el cambio de abajo tampoco la liquidaría, ver la regla.)

**Regla** (`Infraestructure/Agencias/ReglaFacturaPedidoReembolso`, pura; decisión de Carlos):
- Agencias de fuera, reembolso POSITIVO de un envío con pedido, de cualquier cliente (también la tienda online y Amazon: la factura de
  SU pedido es justo la que paga; el 31517 nunca debe nada ni tiene nada a favor, facturacion-contabilidad.md): primero la factura del propio pedido (Nº Factura de sus LinPedidoVta) en las
  empresas de la deuda (`EmpresasDeLaDeuda`: 1 y 3), con el núcleo del reparto propio (`EmpresaDelCobroReparto.FacturasDelPedido`,
  `PendientesDelCliente` y `PendientesDeLasFacturas`, #801/#807; `DeEnvio` usa los mismos tres y no cambia). Mismo filtro que siempre: pendiente
  positivo, estado normal (o null) y sin serie CV.
- En la empresa del envío: la que cuadra con el reembolso y, si no, la de mayor pendiente (la más reciente si empatan). Parcial o de más se
  liquida igual que liquidaba la elección de siempre con un único movimiento.
- Sin factura pendiente (sin facturar, ya liquidada, solo en la 4, devoluciones, sin pedido): la elección de siempre, sin cambios (la tienda
  online y Amazon, suelto contra el pedido como hasta hoy).
- **Factura en la 3 con el envío en la 1: NO se liquida entre empresas.** El apunte va contra la `CuentaReembolsos` de la agencia en la empresa
  del envío y su pago (`PagarReembolsosAsync`, `ErrorEnviosAPagar` exige que el envío sea de la empresa del pago) también; apuntarlo en la 3
  dejaría la cuenta de reembolsos de la agencia descuadrada entre empresas (#349). Se deja como antes y se registra
  «[Reembolso con la factura en otra empresa]» en ELMAH con el envío, el pedido, la factura y su empresa, para liquidarla a mano. (El reparto
  propio sí apunta en la empresa de la factura porque cobra en la caja del repartidor, no en una cuenta de agencia.)
- Nunca impide contabilizar: si no se pueden leer las facturas, como antes y «[Reembolso sin leer la factura del pedido]» en ELMAH.
- Dónde: `TramitacionEnviosService.ContabilizarReembolsoAsync`, solo cuando no vienen empresa, importe ni movimiento explícitos y no es la 14
  (al tramitar y al entregar: misma puerta). El momento, la reserva idempotente de `EnviosAgenciaReembolsosAlEntregar`, la modificación del
  reembolso (Deshago/Rehago), «Rehusar» y el reparto propio no cambian. Dos lecturas cortas más por reembolso (LinPedidoVta del pedido y sus
  pendientes en la 1 y la 3).
- Tests: `ReglaFacturaPedidoReembolsoTests` (caso exacto 97,97 con una deuda antigua del mismo importe que la elección de siempre habría
  liquidado, sin factura, ya liquidada, en la 3, en la 4, parcial, varias facturas, devolución/cursos/estado y, en el servicio, el apunte del
  caso exacto con el 31517, la regresión sin factura de un cliente normal y de la tienda online, la factura del pedido antes que la que cuadra
  por importe, sin nada pendiente, la 3 como antes y el movimiento explícito que no lee nada).
- Queda igual en el reparto propio: `EmpresaDelCobroReparto.DeEnviosAsync` no lee el extracto de la tienda online ni de Amazon (sin cambiar hoy).
- El apunte ya hecho del 31517 se liquida a mano en el Extracto de Cliente.
