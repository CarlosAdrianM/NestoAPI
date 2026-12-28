# Calidad: KPI del pedido perfecto y señales de calidad

Documentación de NestoAPI para Claude, por temas (el índice está en `CLAUDE.md`). Épica NestoAPI#914 (KPI de calidad, Carlos 26/11/26).
Este fichero es LA REFERENCIA de las definiciones de toda la épica: si una definición cambia, cambia aquí (con fecha y motivo).
Lo nuevo de este tema se apunta aquí, en su sección o en una nueva; en `CLAUDE.md` solo se toca su línea del índice.

### Principios (Carlos 26/11/26)
- NADA manual: ni errores ni costes los apunta nadie; todo sale de lo que ya hace el sistema.
- Primero en sombra (solo lectura, Dirección e Informática). Sin nombres de personas en lo agregado (el detalle por pedido sí lleva vendedor y
  usuario, porque el corte 5 los usará).
- Pedido perfecto = «lo meto, tenemos stock de todo, lo servimos al día siguiente, se cobra al contado y no hay ningún problema». Todo lo que se
  salga es un MOTIVO (puede haber varios). Los pedidos que no pasan la validación no llegan a ser pedido: no entran.

### El Edén fuera del KPI y de la calidad (Carlos 11/12/26)

Los pedidos de El Edén (cliente 15191, `Constantes.ClientesEspeciales.EL_EDEN`) no son de un cliente de verdad y no cuentan para nada de
calidad. UNA regla: `Infraestructure/Calidad/ReglaClientesFueraDeCalidad.cs` (`Excluido(cliente)` para C#, `SQL_LISTA` para «NOT IN (…)»;
para añadir otro cliente, solo ahí). Sin consultas nuevas. Dónde se aplica:
- **Pedido perfecto** (y con él el **tablero** —EntregasIncompletas, BultosDeMenosReparto y los demás KPI que salen de los pedidos— y el
  **correo semanal**): `LectorPedidoPerfectoSql.SQL_UNIVERSO` filtra `c.[Nº Cliente] NOT IN ('15191')` al crear #p, así que tampoco entran
  sus facturas (#f), rectificativas, envíos, reclamaciones, fotos ni eventos (todo cuelga de #p). Y `ServicioPedidoPerfecto.CalcularSinCache`
  aplica el mismo predicado por si otro lector lo trajera.
- **Indicadores de Almacén** (`ReglaCalidadAlmacen.Evaluar`, en C#, sin tocar `LectorCalidadAlmacenSql`): fuera sus líneas; y fuera la parada
  (picking + producto) cuyas líneas son TODAS de El Edén (su falta, su descuadre). Si el producto lo llevaba además otro pedido en ese
  picking, la parada cuenta, solo con las líneas del otro. Las reclamaciones de envío se casan con esas líneas, así que tampoco cuentan.
- **Encuestas**: `GobernadorEncuestas.DecidirDia` (el único camino de la simulación, la sombra y el envío) no lo toma como candidata; y
  `ServicioEnvioEncuestas` descarta las pendientes de El Edén que ya estuvieran apuntadas en la sombra.
- **Sin tocar, y por qué**: `FuentesCandidatosEncuesta` (las consultas de candidatas: el gobernador ya lo quita, sin cambiar SQL);
  `LectorCalidadAlmacenSql` (SQL_UNIVERSO, SQL_SIN_LECTURAS —pickings en papel, por número de picking, sin cliente— y las lecturas de
  Ariadna, que no llevan cliente); `dbo.CalidadEventos` de Almacén por usuario (EtiquetaConPackingIncompleto, LecturaDeMas: van por persona,
  no por cliente) y `MedicionLecturasDeMasSql`; los KPI del tablero que no son de pedidos (pérdida desconocida, diferencias de reposición,
  códigos de barras). Tampoco se apunta menos en `RegistroCalidad` (las señales se siguen guardando; se ignoran al leer los pedidos).
- Club, campañas y listas de vendedores, sin tocar.
- Tests: `ClientesFueraDeCalidadTests` (regla, SQL del universo, servicio del pedido perfecto, parada de Almacén solo de El Edén y
  compartida, encuestas). Los tests de envío de encuestas y del lector de Almacén usaban 15191 como cliente de ejemplo: ahora 40483.

### Pedido perfecto, corte 1 (NestoAPI#914, 26/11/26)
- `GET api/Calidad/PedidoPerfecto/Resumen?empresa=1&desde=&hasta=` → {Empresa, Desde, Hasta, Pedidos, Perfectos, PorcentajePerfectos,
  PerfectosSinContarInformativos, PorcentajePerfectosSinContarInformativos, Motivos[{Motivo, Texto, EsError, Evaluado, EvaluadoDesde, PedidosEvaluados,
  Pedidos, Porcentaje}], PorMes[{Mes «yyyy-MM», Pedidos, Perfectos, Porcentaje}], PorCanal[{Canal, Pedidos, Perfectos, Porcentaje}],
  MotivosNoEvaluados[{Motivo, PorQue, EvaluadoDesde, PedidosSinEvaluar}], CalculadoEl, Aviso (tablas opcionales que faltan)}.
- `GET api/Calidad/PedidoPerfecto/Pedidos?empresa=1&desde=&hasta=&motivo=&pagina=1&tamano=100` → {Empresa, Desde, Hasta, Motivo, Pagina, Tamano,
  Total, Pedidos[{Empresa, Pedido, Fecha, Cliente, Contacto, Canal, Vendedor, Usuario, UsuarioEsDelAlta, Importe, Perfecto,
  PerfectoSinContarInformativos, Motivos[], MotivosNoEvaluados[], PrimerAlbaran, DiasLaborablesHastaServir, Albaranes, ModoServicio, PlazosPago,
  FormaPago, LlevaLineasNegativas, TieneNotaEntregaSoloAparatos (30/11/26)}]} ordenado por fecha y pedido. `motivo` = nombre del enum (sin distinguir mayúsculas; un número o un nombre que no existe → 400 con la lista).
- `CalidadPedidoPerfectoController`: solo Dirección e Informática (403 de usted). Periodo [desde, hasta): por defecto de hoy − 12 meses a hoy − 21 días
  (para que hayan tenido tiempo de servirse y cobrarse); desde < hasta, como mucho 13 meses, hasta ≤ mañana (400 de usted). Si la lectura falla: 503 y ELMAH.
- Código: `Infraestructure/Calidad/PedidoPerfecto/`: LA REGLA (pura) `ReglaPedidoPerfecto.Evaluar(HechosPedidoPerfecto, ContextoPedidoPerfecto)`, el
  enum `MotivoPedidoPerfecto` con su atributo (Texto de usted, `EsError`), el lector `LectorPedidoPerfectoSql` y `ServicioPedidoPerfecto` (resumen,
  página y caché en memoria de 30 min por empresa+periodo, compartida por los dos GET; si la lectura falla no se cachea). Sin tabla nueva ni job.
- Lector: SOLO LECTURA (READ UNCOMMITTED + NOLOCK), una ida por MES (tabla temporal #p con los pedidos del mes, #f con sus facturas y #r con lo rectificado de ellas; varios
  resultados en el mismo lote) + tres consultas para todo el periodo (Modificaciones, CalidadEventos, primera foto). Sin N+1. Las tablas fuera del
  EDMX son opcionales (OBJECT_ID): sin ellas su parte no se lee y lo que dependa queda «no evaluado» (y sale en `Aviso`).
- «No evaluado»: por PEDIDO, un motivo puede no poderse mirar (no hay rastro de esa época, plazo sin vencer…). Un motivo no evaluado no cuenta ni a
  favor ni en contra: Perfecto = ningún motivo entre los que SÍ se han podido mirar. El `Porcentaje` de cada motivo es sobre sus `PedidosEvaluados`.
  `EvaluadoDesde` = desde cuándo hay rastro (null = siempre); los pedidos con Fecha anterior no se evalúan para ese motivo.

#### Universo
Empresa del parámetro (1 por defecto); `CabPedidoVta.Fecha` en [desde, hasta); con alguna línea de producto (`TipoLinea = 1`) con `Cantidad > 0`
(queda fuera solo el abono puro); sin líneas de presupuesto (Estado −3);
`TipoRectificativa` vacío y `PedidoOrigen` NULL (ni rectificativas ni copias); y `NotaEntrega = 0` (decisión de este corte: las notas de entrega
procesan a −2 y nunca tienen albarán; saldrían todas «sin servir»). Los clientes especiales NO se quitan: van clasificados en `Canal`.
- Líneas negativas (Carlos 26/11/26, cambia el corte 1): antes se quitaba el pedido con ALGUNA línea en negativo; en 10 semanas eran 358 de ~3.800 y
  la mayoría no eran abonos: cheque regalo (CHEQUE50_OCT26, TipoLinea 1, −1), «TiCKET Suscríbete y ahorra», descuento de portes (TipoLinea 2, 624…)
  o una devolución suelta dentro de un pedido normal. Ahora ENTRAN. Servido, pendiente, albaranes, primer albarán, fecha de entrega, almacén,
  tienda y cursos miran solo las líneas de producto con `Cantidad > 0` (el −1 del cheque no es «pendiente» ni otro albarán); el `Importe` suma todas.
  El detalle por pedido lleva `LlevaLineasNegativas` (alguna línea con cantidad < 0).

#### Canal (con lo que ya hace el código; el primero que case)
1. `Interno`: El Edén (15191, `ClientesEspeciales.EL_EDEN`) o materiales de cursos (31794).
2. `Amazon`: alguna línea con Forma Venta STK (`FormasVenta.AMAZON`) o cliente 32624.
3. `TiendaOnline`: alguna línea WEB o cliente 31517 («FACT. SIMP. VENTAS TIENDA ONLINE»).
4. `OtroCanalExterno`: alguna línea QRU (Perfumes Club) o BLT (Miravia).
5. `App`: alguna línea APP (pedidos del cliente en TiendasNuevaVision).
6. `Cursos`: todas las líneas de producto del grupo CUR.
7. `TiendaFisica`: alguna línea de producto con almacén REI o ALC, o cliente 9500 «PEDIDO TIENDA».
8. `Otros`: cliente 10458 (público final).
9. `Vendedor`: el resto.

#### Motivos (definiciones exactas)
| Motivo | EsError | Cómo se calcula | Desde cuándo |
|---|---|---|---|
| `NoServidoDeUnaVez` | sí | Algo servido (línea de producto en estado ≥ 2) y (más de un `Nº Albarán` distinto entre ellas, o alguna línea de producto aún en −1/1). | Siempre |
| `SinServir` | sí | Ninguna línea de producto en estado ≥ 2, alguna en −1/1, y han pasado 21 días naturales desde la referencia (ver abajo). Dentro del plazo o con Fecha Entrega 31/12/2099: no evaluado. | Siempre |
| `NoSalioAlDiaSiguiente` | sí | Días laborables (sin sábados, domingos ni festivos del ALMACÉN de las líneas: `GestorFestivos.EsFestivo`) d con referencia < d ≤ primer `Fecha Albarán`; > 1 → motivo. Pedido del viernes servido el lunes = 1 (perfecto); metido en sábado, el lunes hace de día del pedido. No evaluado: sin albarán, modo 6 o sin fecha (2099). | Siempre |
| `FaltabaStock` | sí | Alguna foto de `dbo.FechasEntregaFotos` del pedido con `FechaFoto` ≤ Fecha + 3 días y `Origen` Tienda, EnCamino, Proveedor o SinStock (lo que no sale del stock de Algete). | Primera `FechaFoto` (11/11/26) |
| `NoCobradoAlContado` | NO (informativo) | `PlazosPago` distinto de CONTADO, CR (contado riguroso) y PRE (prepago). Sin plazos: no evaluado. | Siempre |
| `EntregaIncompleta` (13) | sí | Otro pedido con `PedidoOrigen` = este que es la NOTA DE ENTREGA de lo pendiente: su `NotaEntrega` = 1 (marca firme) o, de respaldo, su `Comentarios` contiene «NOTA DE ENTREGA: pendiente de entregar del pedido N » con N = este pedido. Desde el 30/11/26, las notas que SOLO llevan aparatos (grupo APA) no cuentan. Ver abajo. | Siempre (pero el enlace `PedidoOrigen` solo existe desde #542, 25/09/26: lo albaranado antes no puede salir) |
| `FacturaRectificadaEntera` (14) | sí | Alguna de sus facturas (`Nº Factura` de sus líneas) es `FacturaOriginalNumero` de `LinFacturaVtaRectificacion` (con otra `NumeroFactura`) y las unidades rectificadas ≥ las unidades de producto (TipoLinea 1, Cantidad > 0) de ESTE pedido en esa factura (> 0). Rectificadas = Σ ABS(`CantidadRectificada`) de las filas cuya `FacturaOriginalLinea` (= `Nº Orden`) es una línea de producto de este pedido en esa factura, más las filas que no casan con ninguna línea de la factura si la factura solo lleva este pedido. | Siempre |
| `FacturaRectificadaEnParte` (15) | sí | Alguna factura rectificada (como arriba) y ninguna entera. Excluyentes: rectificadas = entera + en parte. | Siempre |
| `TieneCopia` (16) | NO (informativo) | Otro pedido con `PedidoOrigen` = este que NO es nota de entrega (ni marca ni comentario). Hoy no debería haber: solo #542 rellena `PedidoOrigen` (la copia de pedidos no, `GestorCopiaPedidos`); está para no perderla de vista. | Siempre |
| `Impagado` | sí | `ExtractoCliente` TipoApunte 4, Importe > 0, Concepto que no empieza por «Gastos Impagado» (como `ModeloImpagados`), mismo empresa + cliente + `Nº Documento` = su factura. | Siempre |
| `IncidenciaDeAgenciaOReenvio` | sí | Envíos del pedido con Estado ≥ 1: más de uno, o alguno en 3 (incidentado), 4 (devuelto) o 5 (cerrado a mano), o con «Reenviar» en `EnviosAgenciaReenvios` (#699), o su caja «ha vuelto» (`EnviosAgenciaHaVuelto`, #870). | Siempre (lo que hay HOY: un incidentado que acabó entregado no deja rastro en GLS) |
| `TocadoTrasElPicking` | sí | «Quitar picking» de Nesto en Modificaciones (Tabla LinPedidoVta, Nuevo «Pedido N…: sin picking (quitado por …») o eventos `QuitarPicking` / `AmpliacionConPickingMismoPedido`. | 09/11/26 (#590) o el primer evento, lo que sea antes |
| `EnvioDeRutaPropiaForzado` | sí | Evento `EnvioRutaPropiaFueraDeDia`. SIN CONECTAR: no hay un punto único donde se fuerce; hoy siempre no evaluado. | Primer evento |
| `EntregaIncompletaDelReparto` | sí | Envío de la agencia 14 con DetalleEstado «Entregado (reparto propio): …» (#880 corte 1) o con filas en `RepartoBultosPendientes` (#880 corte 2). Sin envío de la 14: no aplica (falso, evaluado). | Envíos de la 14 desde el 19/11/26 |
| `PidioCambiarAlgoConPicking` | sí | Eventos `CambioDeModoConPicking` o `AmpliacionConPickingPedidoNuevo`. | Primer evento |
| `ErrorDeEnvioReclamado` (17) | sí | Alguna línea de producto servida del pedido (TipoLinea 1, Cantidad > 0, estado ≥ 2 con Fecha Albarán, sin ficticios ni cursos) con `ReenviadoSinCoste` o `CambiadoPorOtro` (ver «Error de envío reclamado» abajo: la MISMA regla y lectura que Almacén). No evaluado: nada servido, o alguna línea servida hace menos de `Calidad.DiasReclamacionEnvio` días (salvo que otra ya tenga el error). El detalle lleva `SubMotivosReclamacion` y `PruebasReclamacion`. | Siempre (27/11/26) |

**Error de envío reclamado y las rectificativas (27/11/26).** Un pedido con `CambiadoPorOtro` tiene SIEMPRE también `FacturaRectificadaEntera`
o `FacturaRectificadaEnParte` (el cambio sale de una línea rectificada): son dos motivos del mismo pedido, uno dice «hay rectificativa» y otro
«y fue porque se mandó otra cosa». El porcentaje de perfectos no cuenta nada dos veces (un pedido es perfecto o no), pero la suma de los
`Pedidos` de cada motivo sí puede pasar del total. `ReenviadoSinCoste` no tiene por qué tener rectificativa: es justo el pedido que se tuvo que
reenviar y antes salía «perfecto». `AbonadoSinReposicion` (rectificada sin reposición) NO es este motivo: ya lo dicen los de rectificativa.

**Rectificativas, notas de entrega y copias, partidos (Carlos 27/11/26).** El antiguo `TieneRectificativaOAbono` (6) mezclaba cosas distintas: de
27/08 a 05/11/26 (empresa 1, 3.645 pedidos) lo tenían 204; 46 por «copia», que eran todas NOTAS DE ENTREGA de lo pendiente (entrega
incompleta), y 161 por factura rectificada (85 enteras, 13 en más de la mitad, 64 en menos). Se partió en los cuatro de arriba; el 6 NO se
reutiliza y el nombre antiguo ya no existe (`?motivo=TieneRectificativaOAbono` → 400). Los tres primeros son error, como el antiguo: el
porcentaje de perfectos no cambia; solo una copia que no sea nota deja de ser error (sí sigue quitando el «perfecto» a secas, como `NoCobradoAlContado`).
- Cómo se reconoce la nota: el ÚNICO sitio que rellena `PedidoOrigen` es `CreadorNotaEntregaPendiente` (#542, tras el albarán con líneas
  `Recoger`: el pedido se factura entero y lo no entregado va a una nota), siempre con `NotaEntrega` = 1, `AlbaranOrigen` y el comentario
  (`PREFIJO_COMENTARIO`). Por eso manda la marca; el comentario (de ESE pedido, no de otro) es solo respaldo. Regla: `ReglaPedidoPerfecto.EsNotaEntregaDeLoPendiente`.
- Notas que solo llevan aparatos (Carlos 30/11/26: «las notas que solo llevan aparatos se excluyen: es la forma normal de vender un aparato, no un
  fallo»): la consulta de los hijos (`SQL_RECTIFICATIVAS_IMPAGADOS`, resultado 2) cuenta, con un OUTER APPLY sobre las líneas de cada hijo, sus
  líneas de producto (TipoLinea 1) y cuántas son del grupo APA (`Constantes.Productos.GRUPO_APARATOS`). Solo aparatos = al menos una línea de
  producto y todas APA (`ReglaPedidoPerfecto.EsNotaSoloAparatos`; una nota sin líneas de producto SÍ cuenta). `ReglaPedidoPerfecto.AnadirNotaEntrega`:
  `TieneNotaEntregaPendiente` = alguna nota que NO es solo de aparatos (con dos notas, una de cada, cuenta) y `TieneNotaEntregaSoloAparatos`,
  informativo (sale en el detalle de `/Pedidos`). Vale para el motivo `EntregaIncompleta` y para el KPI `EntregasIncompletas` (un solo hecho). La
  fuente de encuestas `ProblemaNotaEntregaPendiente` lee su propia consulta y NO cambia.
- NO se pisa con `EntregaIncompletaDelReparto` (11): ese es el repartidor de la 14 que llega con bultos de menos (#880, DetalleEstado o
  `RepartoBultosPendientes`), no crea nota; este es lo que se queda sin entregar AL HACER EL ALBARÁN. Un pedido puede tener los dos (son dos
  fallos distintos). Tampoco con `NoServidoDeUnaVez`: las líneas con `Recoger` quedan en albarán/factura, así que ese no salta; este motivo
  es justo lo que aquél no ve. Ni con `IncidenciaDeAgenciaOReenvio`: el envío de la nota va con el número de la nota, no del pedido.

Referencia de los plazos: el día del pedido o, si la menor `Fecha Entrega` de sus líneas de producto es posterior (fecha pedida por el cliente), esa.
Decisiones (corte 1): modo 6 «Junto con lo pendiente del cliente» espera a propósito → no se evalúa el día siguiente; los modos 2/3/4 sí se evalúan
(esperar o partir es una consecuencia de que faltaba algo); «Recoge en tienda» se mide igual (el albarán sale de Algete). `DiasLaborablesHastaServir`
se da siempre que haya albarán (también en modo 6), cuente o no.

### Señales de calidad: dbo.CalidadEventos (NestoAPI#914, 26/11/26)
- Lo que se sale del pedido perfecto y hasta ahora solo salía por correo o push y se perdía. Tabla fuera del EDMX `Scripts/Issue914_CalidadEventos.sql`
  (Id, Fecha, Tipo, Empresa, Pedido, Cliente, Contacto, Documento, Usuario sin dominio, Imputado, Detalle JSON ≤ 1.000, Importe; índices (Empresa,
  Pedido) y (Tipo, Fecha); GRANT SELECT, INSERT). Sin ella: nada se apunta (ELMAH una vez) y los motivos que dependen de eventos, no evaluados.
- UN único punto: `RegistroCalidad.Apuntar(tipo, usuario, empresa, pedido, cliente, contacto, documento, imputado, detalle, importe)`
  (`Infraestructure/Calidad/RegistroCalidad.cs`): nunca lanza, nunca retrasa (segundo plano con `QueueBackgroundWorkItem`, conexión propia sin
  alistar y con `TransactionScope.Suppress`: no entra en la transacción de quien llama). `Importe` solo si es un coste que sale solo.
- Tipos (`TiposEventoCalidad`) y dónde se apuntan:

| Tipo | Dónde | Motivo |
|---|---|---|
| `CambioDeModoConPicking` | `PedidosVentaSolicitudesController.PostSolicitudCambioModo` (el correo «X pide cambiar el modo de entrega… ya tiene picking», #533), aunque el correo no salga. Detalle {ModoActual, ModoPedido, Comentario, CorreoEnviado}. | `PidioCambiarAlgoConPicking` |
| `QuitarPicking` | `ServicioQuitarPicking.Quitar` tras quitarlo (pedido entero o líneas). Usuario = quien lo quita (Almacén). Detalle {Lineas, PedidoEntero}. | `TocadoTrasElPicking` |
| `AmpliacionConPickingPedidoNuevo` | `ServicioAmpliacionPedidoEnPreparacion.SepararDelPut` (lo añadido se va a un pedido nuevo). Detalle {PedidoNuevo, Pickings, Productos}. | `PidioCambiarAlgoConPicking` |
| `AmpliacionConPickingMismoPedido` | `ServicioAmpliacionPedidoEnPreparacion.DespuesDeGuardar` con PedirAlmacen o AvisarAlmacen (se queda en el mismo pedido). | `TocadoTrasElPicking` |
| `RecogidaAnulada` | `ServicioRepartoPropio.AnularRecogida` (parada en reparto). Pedido = la nota NR; Documento «Envio N». | (ninguno: las notas no entran) |
| `RecogidaMarcadaPorError` | `ServicioRepartoPropio.AnularRecogidaMarcada` (caso 930553). Imputado: no se sabe aquí quién marcó «Recogido». | (ninguno) |
| `EnvioRutaPropiaFueraDeDia` | SIN CONECTAR (no hay un punto único donde se fuerce). | `EnvioDeRutaPropiaForzado` |
| `CobroDeMasConfirmado` | `ServicioRepartoPropio.Entregar`: efectivo con `ConfirmarCobroDeMas` = true, lo cobrado pasa del reembolso (`ReglaReembolsoEntero.EsDeMas`), no es nota de cobro y la entrega se registra NUEVA (el reintento con la misma clave no apunta). Usuario = el repartidor; Importe = lo cobrado de más; Documento «Envio N»; Detalle {Reembolso, Cobrado}. | (ninguno todavía) |
| `NoEstabaEnSuHueco` | `ServicioCambioHuecoPicking.ApuntarNoEstabaEnSuHueco` (EL punto único), desde `ServicioCambioHuecoPicking.Cambiar` (picking) y `ServicioCambioHuecoReposicion.Cambiar` (reposición) cuando el cambio de hueco de Ariadna#12 se hace (movidas > 0, nunca en ensayo). Usuario = el mozo; Empresa; sin pedido (un picking sirve a varios); Documento «Picking N» / «Traspaso N»; Detalle {Tipo, Producto, HuecoOrigen, HuecoDestino, Cantidad, Movidas}; Imputado vacío (quien lo ubicó no se sabe ahí). Hasta ahora no quedaba rastro (ni Modificaciones): lo que no estaba pasaba a «pendiente de ubicar» sin más. Conectado el 27/11/26 (corte 2). | (ninguno: para el corte 3, ubicaciones y cadena de custodia, y para «falta que sí estaba») |
| `EtiquetaConPackingIncompleto` | `ServicioEtiquetaPacking.Imprimir` (POST api/Almacen/Pedidos/{pedido}/Etiqueta), al grabar el envío de la etiqueta con productos sin leer en la mesa (`ReglaPackingIncompleto`): el mozo confirmó tras el 409 PACKING_INCOMPLETO (`Modo` «Confirmado») o la Ariadna no avisa (anterior a 2.48, «SinAviso»). Una vez por envío. Usuario = el empaquetador; Empresa, Pedido, Cliente/Contacto del envío; Documento «Envio N»; Detalle {Modo, Picking, Unidades, Productos[{Pedido, Producto, Cantidad}]}. Conectado el 27/11/26. | (ninguno: indicador informativo del empaquetador en el resumen de Almacén) |
| `LecturaDeMas` | `ServicioPreparacionAlmacen.GuardarMirandoLoDeMas` (POST api/Almacen/Escaneos, 30/11/26): una lectura NUEVA del recorrido (PICK o REPO) que pasa de lo esperado porque otra PDA ya había cogido esas unidades (`docs/claude/almacen-etiquetas.md`, «Lecturas de más con varias PDA»). Una por lectura (un reenvío no). Usuario = quien subió tarde; Empresa; sin pedido; Documento «Picking N» / «Traspaso N»; Detalle {Tipo, Numero, Producto, Unidades, Hueco, LoHabiaCogido, IdCliente, Dispositivo, FechaEscaneo, RetrasoSegundos}; Imputado vacío (no es culpa de uno solo). Tipo varchar(40) SIN CHECK: no hace falta script. | (ninguno: INFORMATIVO, `Resumen.LecturasDeMas` aparte de los oficiales) |
| `ProductoDeOtraReposicion` | `ServicioLecturasRecepcion.Mover` (POST api/Almacen/Recepciones/REPO/{traspaso}/Lecturas/Mover, NestoAPI#645 corte 2, 01/12/26): al recibir una reposición, un producto era de OTRA pendiente del mismo origen (venía en el bulto equivocado) y se contó en esa. Una por lectura movida (el reintento no). Usuario = quien lo mueve; Empresa; sin pedido; Documento «Traspaso N» (la que lo traía); Detalle {Traspaso, OtraReposicion, Producto, Cantidad, Origen, Destino, LeidoPor, IdCliente}; Imputado vacío. Sin script (Tipo sin CHECK). | (ninguno: INFORMATIVO, error de quien preparó en el origen) |
| `RecogidaSinMarcar` | `ServicioRepartoPropio.CerrarRecogidaAlDescargar` (sugerencia 1560, 02/12/26): la recogida se cerró al descargar su NR en Algete porque el repartidor no pulsó «Recogido» en la parada. Una por cierre (el reintento no). Usuario = quien descarga; Imputado = quien la recogió; Documento «Envio N»; Detalle {Envio, Bulto, Recogido, RecogidoPor}. | (ninguno: INFORMATIVO) |
| `EntregaRepartoDesdeOficina` | `ServicioRepartoPropio.DarPorEntregado` (POST api/RepartoPropio/Envios/{id}/DarPorEntregado, sugerencia 1560, 02/12/26): la oficina dio por entregado un envío de la 14 que no se cerró en la parada. Usuario = quien lo da por entregado; Documento «Envio N»; Detalle {Envio, Recogida, Motivo, FechaEntrega, Lecturas, Repartidor}; Imputado vacío. | (ninguno: INFORMATIVO) |
| `ReposicionSinCajaFisica` | `OrigenRecepcionReposiciones.Terminar` (NestoAPI#645, decisión de Carlos 02/12/26): una reposición con bultos se terminó SIN leer su etiqueta porque todo su contenido llegó en la caja de otra (lecturas movidas con …/Lecturas/Mover; `ReglaSinCajaFisica`). Una por recepción terminada así (ni ensayo ni reintento). Usuario = quien la termina; Empresa; Documento «Traspaso N»; Detalle {Traspaso, Reposiciones, Destino, Parcial}; Imputado vacío. El rastro con quién, cuándo y motivo, además, en Modificaciones «ReposicionSinCajaFisica». Sin script (Tipo sin CHECK). | (ninguno: INFORMATIVO, error de quien preparó en el origen) |
| `CobroRepetidoConfirmado` | `ServicioCobrosReparto.Cobrar` (POST Cobros, con `CobrosRecientes`): con `Confirmar` = true se vuelve a mirar si se habría frenado (409 COBRO_REPETIDO o COBRO_TODO_A_CUENTA) y, si el cobro se contabiliza, se apunta. Usuario = el repartidor; sin pedido; Cliente/Contacto; Documento «Asiento N»; Importe = el cobro entero si es repetido, lo que va a cuenta si es todo a cuenta; Detalle {Motivo = el código}. Mirarlo es UNA lectura más solo en los confirmados; si falla, no se apunta y el cobro sigue. El cobro de una nota de cobro (dentro de la entrega) no se frena y no apunta. | (ninguno todavía) |

- Los dos cobros confirmados del reparto se conectaron el 26/11/26 (arriba). Candidatos vistos y NO conectados (habría que adivinar o no son del
  pedido perfecto): pedido retenido por falta (#858, ya en `PedidosRetenidosPorFalta`); entrega incompleta (#880, ya en
  `RepartoBultosPendientes`); aplazar líneas con picking (`AplazamientoPedidoConPicking`); cambiar el cliente con picking (#876, ya en Modificaciones).
  Pedir autorización de un pedido que no pasa la validación NO cuenta (Carlos 26/11/26).

### Encuestas a clientes, corte E1 en sombra (#914, 27/11/26)
Especificación: el último comentario de la issue («Corte nuevo: la voz del cliente»). E1 NO envía NADA (ni correo, ni push, ni WhatsApp) ni tiene
plantillas ni página de respuesta (eso es E2). Código en `Infraestructure/Calidad/Encuestas/`.

- **El gobernador** (`GobernadorEncuestas`, PURO, con tests): historial del cliente + su situación + las candidatas de un día → como mucho UNA y, de
  las demás, por qué no (`MotivoDescarteEncuesta`, el primero que se cumple, en este orden): `Baja` → `Impago` → `TopeEntreEncuestas` → `TemaRepetido`
  → `SinCanal`; las que pasan y no ganan, `OtraCandidataElegida`; y, con el día entero decidido, las que pasan del tope diario, `TopeDiario`.
  - Intervalo (desde el 04/12/26, sustituye al ×2 por ignoradas): los que se le PASAN (la regla no lee parámetros), según la ÚLTIMA encuesta del
    cliente (`GobernadorEncuestas.Intervalo`):
    - Contestada (`RespondidaEl` con valor) o sin historial: `diasEntre` (60). Suelo `DIAS_ENTRE_MINIMO` = 30 (Carlos 27/11/26: NUNCA menos): `ConSuelo`.
    - Sin contestar: `diasEntreSinRespuesta` (30), con suelo de 14 y nunca más que el de contestada (`SinRespuestaConLimites`).
    - FRENO (decisión del agente, NO de Carlos): con `SIN_CONTESTAR_PARA_FRENO` = 4 o más ENVIADAS seguidas sin contestar, `INTERVALO_FRENO_DIAS` = 90
      (o el de contestada si es mayor). Una contestada corta la racha.
    - Las filas en SOMBRA (EnviadaEl NULL) cuentan como «sin contestar» para el intervalo (30) pero NO para el freno (ni suman ni cortan la racha: no
      se enviaron). Así, en sombra y en la simulación (nadie contesta nunca) sale el VOLUMEN MÁXIMO y el intervalo de contestada no cambia nada.
    - `IntervaloDias` de cada encuesta guardada = el aplicado de verdad (30, 60 o 90); el de `CalidadEncuestasDias` sigue siendo el de contestada.
    - `ReglaEncuestaIgnorada` (14 días sin respuesta) se ha QUITADO: ya no la usaba nadie (cuando el intervalo importa ya han pasado ≥ 30 días desde la
      última, así que «sin respuesta» basta). Si E3 la necesita, que la vuelva a crear.
  - Tope diario (`ReglaTopeDiarioEncuestas`, PURA, 04/12/26): tras decidir cada cliente, si las elegidas del día pasan de `topeDiario`, se quedan las
    de más prioridad con EL MISMO orden que entre candidatas (clase, el tema por el que hace más que no se le pregunta a ese cliente, evento más
    reciente, tema, fuente, pedido, vendedor, contacto y, entre clientes, el cliente) y el resto va a descartes con `TopeDiario`. Lo aplica
    `DecidirDia`, así que vale igual en el job y en la simulación.
  - Tema repetido: la última fue de esa clave, o hubo una de esa clave hace menos de 12 meses. Clave (`CandidataEncuesta.ClaveTema`) = el tema y, en el
    de Vendedor, «Vendedor|código»: si le cambian el vendedor se le puede preguntar por el nuevo (el tope general sigue mandando). Decisión de este
    corte: «dos seguidas» también se mira por vendedor.
  - Prioridad (`ClaseCandidataEncuesta`): ProblemaResuelto > Cambio > PrimeraVez > Otra; a igualdad, el TEMA por el que hace más que no se le pregunta
    (nunca = el que más); después el evento más reciente; después un orden fijo (tema, fuente, pedido, vendedor).
- **Parámetros** (ParametrosUsuario empresa 1, «(defecto)», leídos con `LeerParametroSinDefecto`: no crean fila): `Calidad.EncuestasDiasEntre` (si
  CONTESTÓ la última; 60 sin fila; < 30 → 30, > 180 → 180, ilegible → 60, y la respuesta lo dice en `Aviso`), `Calidad.EncuestasDiasEntreSinRespuesta`
  (04/12/26; si NO contestó; 30 sin fila; < 14 → 14; mayor que el de contestada → el de contestada; ilegible → 30; con `Aviso`),
  `Calidad.EncuestasTopeDiario` (04/12/26; 150 sin fila; < 70 → 70; ilegible → 150; con `Aviso`), `Calidad.EncuestasSombra` (solo «1» enciende el
  job; nace apagado), `Calidad.EncuestasDiasTrasAparato` (15), `Calidad.EncuestasDiasTrasFormacion` (7). En el job, un `Aviso` de parámetro va a ELMAH.
- **Bajas**: la baja de TODO de `CorreosPostCompraBajas` (#532, Tipo NULL; por cliente o por cualquiera de sus correos), con la misma lectura que el
  recordatorio de reposición (`RepositorioRecordatorioReposicionSql.SQL_BAJAS` + `ConstruirBajas`). Las bajas por tipo (vídeos, reposición) y las de
  push de `NotificacionesClientesBajas` (#692: solo EventosYCursos y AvisosReposicion) NO cuentan: son de otra cosa. Sin la tabla o si falla, no se
  mira (y sale en `Aviso`).
- **Impago en gestión**: un impagado SIN LIQUIDAR: `ExtractoCliente` TipoApunte 4, Importe > 0, Concepto que no empieza por «Gastos Impagado» (como
  `ModeloImpagados`) e `ImportePdte` ≠ 0; cuenta desde la fecha del más antiguo.
- **Clientes que nunca**: `ReglaClientesEncuesta` = los de factura simplificada (tienda online 31517, Amazon 32624, público final 10458, materiales de
  cursos 31794, pedido tienda 9500) y El Edén (15191).
- **Canal previsto** (`ReglaCanalEncuesta`, solo se calcula): push si el cliente tiene la app con avisos (`FuentePushCampanaSql.FiltroDestinatarios`,
  el de la push de campaña); si no, correo: el primero válido (`ComercialesPedido.EsCorreoValido`) de las personas de contacto activas (Estado ≥ 0)
  de ESE contacto o, si no tiene, de otro contacto del cliente; si no, `SinCanal`. NO se exige «Enviar boletín» (no es un correo comercial; duda
  abierta para Carlos).

#### Candidatas por evento (`IFuenteCandidatosEncuesta`, una clase por evento; `FuentesCandidatosEncuesta.Todas()`)
Cada fuente lee con NOLOCK, en UNA consulta, la ventana de FECHAS DEL EVENTO = la de días de candidatura menos su retraso; el día de la candidata =
fecha del evento + retraso (salvo los cambios de vendedor, que ensanchan la ventana con `Ventana` y ponen su día con `ReglaDiaCambioVendedor`; ver
abajo). Cada candidata lleva cliente, contacto, tema, clase, motivo de usted, fecha del evento y enlaces (pedido, factura, envío,
evento, producto, vendedor + nombre + ámbito, profesora).

| Fuente | Tema / clase | Evento (de dónde) | Retraso |
|---|---|---|---|
| `EntregaPedido` | Entrega / Otra | `EnviosAgencia` Estado 2 + `FechaEntrega` (la real en ese estado: la pone el seguimiento de GLS, Innovatrans y CTT y el repartidor de la 14 en Ariadna). Sin notas, rectificativas ni copias; con alguna línea de producto servida. | 2 |
| `VendedorPrimerPedido` | Vendedor / PrimeraVez | Primer pedido del cliente con ESE vendedor por ámbito, con LA REGLA de comisiones y factura (`ComercialesPedido.CodigosVendedores`, sin dar la peluquería huérfana al de estética): líneas PEL → `VendedoresPedidoGrupoProducto` PEL; el resto → `CabPedidoVta.Vendedor`. Un pedido mixto da DOS. | 3 |
| `VendedorCambioFicha` | Vendedor / Cambio | `LogModificaciones` (trgClientesUpd: Tabla Clientes, Columna Vendedor, ValorAntiguo); el nuevo = el que tiene HOY la ficha; el cambio que cuenta es el ÚLTIMO (se leen los apuntes desde el inicio de la ventana hasta hoy y se exige `HAVING MAX(Fecha) < @hasta`). Solo con CONTACTO del nuevo (ver abajo). | 30 y contacto (`ReglaDiaCambioVendedor`) |
| `VendedorPeluqueriaCambioFicha` | Vendedor / Cambio | `VendedoresClienteGrupoProducto` PEL NO deja rastro: su `FechaModificacion` y un vendedor distinto del de peluquería del último pedido ANTERIOR del cliente. Sin pedido PEL anterior, no sale. Solo con CONTACTO del nuevo. | 30 y contacto |
| `ProblemaNotaEntregaPendiente` | Problema / ProblemaResuelto | La nota de lo pendiente (`NotaEntrega` = 1 con `PedidoOrigen`, #542) entregada (su envío en Estado 2). | 2 |
| `ProblemaReenvioEntregado` | Problema | `EnviosAgenciaReenvios` «Reenviar» con el reenvío entregado. Opcional (tabla). | 2 |
| `ProblemaBultosPendientesCerrados` | Problema | `RepartoBultosPendientes` (#880) con TODOS los bultos del envío cerrados; el último `FechaCierre`. Opcional. | 2 |
| `ProblemaRectificativa` | Problema | `CabFacturaVta` con filas en `LinFacturaVtaRectificacion` (la misma fuente que FacturaRectificadaEntera/EnParte). | 3 |
| `CobroPrimerGiro` | Cobro / PrimeraVez | Primer recibo del cliente en una remesa (`ExtractoCliente` TipoApunte 2 con Remesa; el día, `Remesas.Fecha`, como ModeloImpagados) sin otro en una remesa anterior. | 3 |
| `TecnicaAparato` | Información técnica / Otra | Pedido entregado (como `EntregaPedido`) con una línea del grupo «APA» (`Constantes.Productos.GRUPO_APARATOS`, el de las reglas de muestras y de ruta; `NecesitaNumSerie` es solo un subconjunto). Carlos: las profesoras intervienen sobre todo con aparatos y cursos, y la puesta en marcha es después. | `DiasTrasAparato` (15) |
| `TecnicaFormacionSinEvento` | Información técnica | Línea CUR facturada (`[Fecha Factura]`, Estado ≥ 4) que es formación sin evento (`ReglasFormacionPlantilla.EsFormacion` y no el `ProductoCurso` de ningún evento). | `DiasTrasFormacion` (7) |
| `TecnicaAsistenciaEvento` | Información técnica | `EventosInscripciones` Estado «Asistio» (#908; de pago o gratuito); profesora = `Eventos.Ponente`. Los cursos CON evento solo salen por aquí (si asistió). | 2 |

- **Cambio de vendedor: un mes y solo con contacto (04/12/26)**. `ReglaDiaCambioVendedor` (PURA): día = el mayor entre (cambio + 30) y (primer
  contacto + 3); sin contacto, no sale TODAVÍA (no se descarta: sale cuando lo haya); pasados 180 días desde el cambio, ya no sale. Contacto = el
  PRIMERO desde el DÍA del cambio de: un rapport hablado del vendedor nuevo (`SeguimientoCliente` Empresa + Número = cliente, `Vendedor` = el nuevo,
  `Estado` 0, `Tipo` T/V/W, como la cartera de rapports) o un pedido del cliente con él (estética: `CabPedidoVta.Vendedor`; peluquería:
  `VendedoresPedidoGrupoProducto` PEL, la regla de `VendedorPrimerPedido`; sin notas de entrega ni rectificativas) QUE HAYA METIDO ÉL (Carlos
  04/12/26: «los contactos los contamos como dices, por rapports y por pedidos del vendedor»; un pedido que el cliente hace solo —tienda online,
  app TNV— o que mete otra persona NO cuenta). `SqlPedidoDelVendedor`: el creador es LA REGLA de `ReglaCreadorPedido` en SQL
  (`dbo.PedidosVentaCreadores` por número, prefiriendo la misma empresa; si no hay fila, el `Usuario` de la línea más antigua de `LinPedidoVta`;
  sin dominio y sin espacios). Nunca `CabPedidoVta.Usuario` (viene del cuerpo y se pisa en cada PUT). Sin la tabla (script no lanzado) la fuente
  usa `SqlSinTablaOpcional` (solo la primera línea): `IFuenteCandidatosEncuesta.TablaOpcional`, que el lector mira con `OBJECT_ID`. El usuario
  es del vendedor si tiene el parámetro «Vendedor» (`ParametrosUsuario` de la empresa) con ese código o una fila en `UsuarioVendedor` (de donde
  sale el claim de NestoApp), como `ServicioVendedoresVisibles`; los dos comparados sin dominio («NUEVAVISION\x» = «x») y sin espacios. Los
  pedidos de TNV llevan en las líneas «APP\cliente» y su creador es el usuario del token del cliente: no son de ningún vendedor, fuera. Pedidos
  antiguos sin fila en la tabla: cuenta quien metió la primera línea; sin usuario en ninguna, no cuentan. Las dos fuentes leen los cambios
  de [días − 180, días − 30) (`Ventana`) y el contacto en la MISMA consulta (subconsulta por cliente con NOLOCK: busca por Empresa + cliente en
  `SeguimientoCliente` y `CabPedidoVta`, nunca pedidos por fecha a pelo). No sale dos días distintos: con el mismo primer contacto el día es
  siempre el mismo y el job procesa cada día una sola vez; si un rapport se apunta con fecha atrasada, el día nuevo ya está procesado y no se
  repite (como mucho se pierde); y el tema repetido «Vendedor|código» (12 meses) lo frenaría igual. Dudas abiertas: un pedido que un vendedor
  mete en nombre de otro (centralita, compañero) no cuenta para el de la ficha, aunque haya hablado con él (eso lo cubre el rapport); si alguien
  que tramita los pedidos de la tienda online tiene el parámetro «Vendedor» igual al nuevo, sus pedidos contarían.
  Decisiones del AGENTE (no de Carlos): los 3 días tras el contacto, el límite de 180 días y contar el pedido desde el DÍA del cambio (no la hora).
- **Qué se pregunta (para E2, 04/12/26)**: una NOTA obligatoria y un COMENTARIO opcional. Lo que se procesa (KPI, avisos de E3) es la NOTA; el
  comentario se guarda (`Texto`) para leerlo. Nada programado todavía.
- **Decisiones de Carlos del 04/12/26, literales** (el resto de esta tanda, marcado arriba como del agente):
  - Intervalo: «depende de si ha contestado o no. Si contesta, no le enviaría otra en menos de 60 días. Si no contesta, sí que lo podemos bajar a
    30 o menos si quieres, porque no le estamos quitando tiempo, solo le damos más oportunidades de contestar.»
  - Volumen: «70 no lo veo excesivo, si ponemos tope que sea por encima de eso, cuando pueda dar problemas de spam.» (tope 150 por defecto y suelo
    de 70: elección del agente dentro de eso).
  - Qué se pregunta: «nota, más comentario opcional. Lo que procesamos es la nota.»
  - Cambio de vendedor: «Igual no conoce todavía al nuevo si lanzamos la pregunta el mismo día que se cambia, igual debía ser un mes después.»
  - Del agente: el freno de 90 días tras 4 enviadas seguidas sin contestar, el suelo de 14 del intervalo sin respuesta, el tope por defecto de 150,
    los 3 días tras el contacto y el límite de 180 días del cambio de vendedor.
- Fuera por falta de datos: el CAMBIO DE FORMA DE PAGO de la ficha (`CondPagoCliente` no tiene fecha ni el disparador lo apunta); las incidencias de
  agencia que acabaron entregadas sin reenvío (el seguimiento no guarda la historia del estado); la entrega de lo que no va por agencia (recoge en
  tienda, agencias sin seguimiento, que nunca llegan a Estado 2); quién hizo la puesta en marcha o la formación de un aparato (no consta: haría falta
  apuntarlo, p. ej. un rapport de la profesora con el pedido); el pedido de una inscripción a un evento.
- Vendedores que no son una persona (`ReglaVendedorEncuesta.EsPersona`): el general «NV» (`ComercialesPedido.EsComercialReal`), Estado 99 (para
  anular) y Estado negativo. Nombre visible = `Vendedores.Descripción` (el del correo del pedido). Ámbito `Estetica`/`Peluqueria`
  (`AmbitosVendedorEncuesta.Texto`: «de estética»/«de peluquería», SIN género: Vendedores no lo tiene; E2 tendrá que redactar «la atención de X, que
  le atiende en …»). El vendedor guardado es al que se avisará de una nota mala (E3).

#### Tablas (`Scripts/Issue914e_CalidadEncuestas.sql`, fuera del EDMX, como sa; idempotente)
- `dbo.CalidadEncuestas`: una fila por encuesta decidida (UNIQUE Empresa + Cliente + Fecha), con todo lo de la candidata, `CanalPrevisto`, `Correo`,
  `IntervaloDias`, `Sombra` = 1 y las columnas de E2 vacías (`EnviadaEl`, `CanalEnvio`, `RespondidaEl`, `Nota` 1-3, `Texto`). GRANT SELECT, INSERT, UPDATE.
- `dbo.CalidadEncuestasDescartes` (las candidatas no cogidas y el motivo) y `dbo.CalidadEncuestasDias` (día procesado: lo que hace el job idempotente).
  GRANT SELECT, INSERT. `Motivo` es varchar(30) SIN CHECK: el motivo nuevo `TopeDiario` (04/12/26) se guarda sin script.
- Sin el script: la simulación funciona (no escribe), el job no hace nada (ELMAH una vez) y `…/Sombra` da 503 (ELMAH una vez).

#### Job y endpoints
- Job `calidad-encuestas-sombra` (todos los días 4:45, cola «indicadores»): con `Calidad.EncuestasSombra` = 1 y las tablas, las candidatas de AYER →
  gobernador con el historial GUARDADO (sombra incluida, 800 días; `EnviadaEl`/`RespondidaEl` → enviada/contestada) y el tope diario → guarda en
  una transacción encuestas, descartes (también los `TopeDiario`) y el día. Día ya procesado: nada.
  Nunca lanza (ELMAH).
- `GET api/Calidad/Encuestas/Simulacion?desde=&hasta=&diasEntre=&diasEntreSinRespuesta=&comparar=` (Dirección e Informática, 403 de usted;
  `CalidadPedidoPerfectoController.PuedeVer`). Días de candidatura [desde, hasta): por defecto los 90 hasta hoy; como mucho 180; hasta ≤ hoy.
  `diasEntre` (el de CONTESTADA) 30-180 (si no, 400); sin él, el del parámetro. `diasEntreSinRespuesta` 14-180 (si no, 400); sin él, el del
  parámetro; mayor que el de contestada → el de contestada, y el `Aviso` lo dice. El tope diario, siempre el del parámetro. NO escribe: recorre día a
  día con el historial EN MEMORIA desde vacío; nadie contesta, así que manda el intervalo sin respuesta (volumen máximo; el `Aviso` lo dice). Lee las
  candidatas UNA vez (caché 30 min por rango y retrasos) y con `comparar=30,45,60` (hasta 5, cada uno 30-180, de contestada) aplica el gobernador
  una vez por intervalo → `ComparacionSimulacionEncuestasDTO` {Empresa, Desde, Hasta, Candidatas, TopeDiario, Comparacion[{DiasEntre,
  DiasEntreSinRespuesta, FueraPorTopeDiario, Encuestas, MediaPorDia, MaximoPorDia, ClientesEncuestados, ClientesCon1, ClientesCon2,
  ClientesCon3oMas, MaximoEncuestasMismoCliente, PerdidasPorTope, PorTema}], Simulaciones[], Aviso, CalculadoEl}. Sin `comparar` →
  `SimulacionEncuestasDTO` {Empresa, Desde, Hasta, DiasEntre, DiasEntreSinRespuesta, TopeDiario, FueraPorTopeDiario, Dias, Candidatas, Encuestas,
  MediaPorDia, MaximoPorDia,
  DiaDelMaximo, ClientesConCandidatas, ClientesEncuestados, ClientesPorNumeroDeEncuestas[{«1»|«2»|«3 o más», Clientes}], MaximoEncuestasMismoCliente,
  PerdidasPorTope, PorTema[{Tema, Candidatas, Encuestas}], PorCanal[{Canal, Encuestas}], PorOrigen[{Origen, Tema, Candidatas, Encuestas}],
  Descartes[{Motivo, Candidatas}], PorDia[{Dia, Candidatas, Encuestas}], MasDescartadosPorTope (20: {Cliente, Candidatas, DescartadasPorTope,
  Encuestas}), Aviso, CalculadoEl}. Límite: canal, bajas e impagos son los de HOY (un impagado ya cobrado no se ve); lo dice el `Aviso`. Fallo → 503.
- `GET api/Calidad/Encuestas/Sombra?dias=30` (1-365): lo guardado por el job en [hoy − dias, hoy), con el mismo `SimulacionEncuestasDTO`
  (`DiasEntre` = el del último día procesado; `DiasEntreSinRespuesta` y `TopeDiario`, los de HOY en los parámetros: no se guardan por día;
  `FueraPorTopeDiario`, de los descartes guardados). 503 sin el script.
### Encuestas a clientes, corte E2: envío, enlace firmado, página y resultados (#914, 09/12/26)
Todo lo necesario para ENVIAR, sin enviar a ningún cliente: el job de envío nace APAGADO. Código en `Infraestructure/Calidad/Encuestas/`
(`EnvioEncuestasModelo.cs`, `PlantillasEncuesta.cs`, `RepositorioEnvioEncuestasSql.cs`, `ServicioEnvioEncuestas.cs`), `Controllers/EncuestaPublicaController.cs`
y `Infraestructure/Seguridad/EnlaceFirmado.cs`.
- **Interruptores** (ParametrosUsuario «(defecto)», solo «1» enciende, sin fila = apagado; ningún script los crea):
  - `Calidad.EncuestasEnvio`: el job `calidad-encuestas-envio` (laborables 10:15, cola «indicadores») MANDA. Apagado no lee nada. Encendido, el job de
    las 4:45 decide aunque `Calidad.EncuestasSombra` esté apagado (lo decidido es lo que se manda).
  - `Calidad.EncuestasEnvioPush`: la push. TiendasNuevaVision todavía NO abre una push `tipo` = «Encuesta» con `url` (antes de encenderla, issue
    gemela en TNV). Apagado, a quien tiene la app se le manda por CORREO si tiene (`ReglaCanalEnvioEncuesta`).
- **Enlace firmado** (`EnlaceEncuesta`, sobre el núcleo `EnlaceFirmado`, el MISMO del pase de acceso a la app, que ahora delega en él: no hay un
  tercer mecanismo): 12 bytes aleatorios + 12 de HMAC-SHA256, base64url de 32 caracteres, sin nada del cliente ni la caducidad dentro. En la BD solo
  la HUELLA (SHA-256 del identificador): con la tabla no se fabrica un enlace. La firma se comprueba en tiempo constante (`ComparacionSegura`) ANTES
  de ir a la BD (un enlace inventado no toca la BD). Secreto propio `Calidad:SecretoEncuestas` (opcional) o, sin él, HMAC(as:AudienceSecret,
  «NestoAPI enlace de encuesta a clientes v1»): un pase de la app no vale como encuesta ni al revés. Caduca a los 30 días (`EnlaceEncuesta.DIAS_VALIDEZ`,
  del agente: el plazo del pase). URL `https://api.nuevavision.es/encuesta/{enlace}` (la pregunta) y `/encuesta/{enlace}/{1-4}` (cada botón).
- **Plantillas** (puras): correo como el de bienvenida (#911): tablas con estilos en línea, claro y oscuro, de usted, sin precios; remitente la
  dirección de la tienda con «El equipo de Nueva Visión». Asunto «Una pregunta sobre …», el `Motivo` de E1, UNA pregunta y cuatro botones Mal /
  Regular / Bien / Excelente (los textos del tablero, `ReglaNotaKpi`). La pregunta depende del evento (`ReglaPreguntaEncuesta`: entrega del pedido N,
  atención de «Nombre», cómo lo resolvimos, facturas y recibos, el curso / la formación / el aparato). Push equivalente (`PlantillaPushEncuesta`) con
  Datos {tipo: Encuesta, url}. Pie: cómo darse de baja (desde la página) y que los avisos de pedidos y facturas siguen.
- **Página pública** (`EncuestaPublicaController`, anónima como /d/{token}; no-store, noindex, no-referrer; claro/oscuro con el envoltorio del
  seguimiento del reparto): `GET encuesta/{enlace}` enseña la pregunta (no apunta: es lo que abre la push); `GET encuesta/{enlace}/{nota}` apunta o
  cambia la nota y da «Gracias» con el cuadro de comentario; `POST encuesta/{enlace}/comentario` (formulario; 1000 caracteres; sin nota, vuelve a la
  pregunta); `POST encuesta/{enlace}/baja` (CorreosPostCompraBajas con Tipo «EncuestasCalidad», el de las preferencias de la app sin tocar su lista
  de tipos; en los ensayos no escribe; vale aunque haya caducado). Enlace mal formado o que no está → 404 amable; caducado → 410 amable; demasiadas
  peticiones (60 por IP y hora, `LimitadorPeticiones` del acceso a la app) → 429 amable; la BD falla → 503 amable (ELMAH). Nunca un error técnico.
- **Qué es «contestada»** (`ReglaRespuestaEncuesta`; lo mismo para el gobernador y los resultados): hay respuesta y NO es dudosa. El GET de un botón
  es idempotente: la misma nota otra vez no escribe nada (una respuesta por envío, UNIQUE EnvioId y MERGE con HOLDLOCK); otra nota la cambia
  (`CambiosNota`) hasta que caduca. DUDOSA = cambió de nota menos de 30 s después de la anterior (los antivirus del correo abren todos los botones);
  un cambio posterior a esos 30 s la vuelve buena. Los navegadores automáticos (sin agente, bot, crawler, preview, Safe Links, Barracuda, Proofpoint,
  Mimecast, Outlook al previsualizar…: `ReglaAgenteAutomatico`) ven la pregunta pero NO apuntan. Decisiones del agente: los 30 s y la lista de agentes.
- **Gobernador**: `SQL_HISTORIAL` lee contestada = `RespondidaEl` O una respuesta no dudosa de un envío que no es ensayo (sin las tablas de E2, como
  en E1). Enviada = `EnviadaEl`, que pone el envío. La baja de «EncuestasCalidad» cuenta como baja (`ReglaCanalEncuesta.Situacion`).
- **Job de envío** (`ServicioEnvioEncuestas.EnviarPendientes`): las decididas de los últimos 4 días (`DIAS_PENDIENTE`: lo del fin de semana sale el
  lunes) sin `EnviadaEl` y sin envío, de la más reciente a la más antigua, hasta el tope diario menos lo ya mandado hoy (sin ensayos ni fallidas). Vuelve
  a mirar HOY bajas (de todo; y de «EncuestasCalidad» por cliente o por la dirección del correo, como el post-compra), impago en gestión y canal; si
  no puede leer las bajas, no manda NINGUNA. Por cada una: apunta el envío y marca la encuesta (`EnviadaEl`, `CanalEnvio`, `Sombra` = 0) en una
  transacción y DESPUÉS manda; si falla, `Error` en el envío y la encuesta vuelve a no enviada, sin reintento (decisión del agente: mejor una
  encuesta de menos que dos). Vendedor de los resultados: el de la pregunta en el tema Vendedor; si no, el de la ficha al mandarla
  (`ReglaVendedorResultadoEncuesta`); se guardan los dos.
- **Endpoints autenticados** (Dirección e Informática, `CalidadPedidoPerfectoController.PuedeVer`, 403 de usted):
  `GET api/Calidad/Encuestas/Correo?origen=EntregaPedido` (el HTML de muestra; sus botones llevan un enlace que no vale);
  `POST api/Calidad/Encuestas/Ensayo {Para, Origen}` → UNA muestra solo a @nuevavision.es (`ReglaDestinoEnsayoBienvenida`, la de #911; 400 si no),
  con un enlace que FUNCIONA si están las tablas (envío con `Ensayo` = 1, que no cuenta en nada) y la push equivalente en la respuesta (no se manda);
  `GET api/Calidad/Encuestas/Resultados?desde=&hasta=` (hasta sin incluir; 90 días por defecto, como mucho 365): Total, PorVendedor y PorOrigen
  {Enviadas, Contestadas, PorcentajeRespuesta, Notas {Mal, Regular, Bien, Excelente}, PorcentajeBienOExcelente, Comentarios}, Fallidas, Dudosas
  y ComentariosRecibidos; sin ensayos.
- **Tablas** (`Scripts/Issue914v_CalidadEncuestasEnvios.sql`, sin lanzar; fuera del EDMX; como sa; después de Issue914e): `dbo.CalidadEncuestasEnvios`
  (EncuestaId, cliente, contacto, Tema, Origen, Pedido, Vendedor, VendedorFicha, Canal, Destino, Pregunta, Huella UNIQUE, EnviadaEl, Caduca, Ensayo,
  Usuario, Error) y `dbo.CalidadEncuestasRespuestas` (EnvioId UNIQUE, Nota 1-4, Comentario, RespondidaEl, ModificadaEl, ComentadaEl, CambiosNota,
  Dudosa). GRANT SELECT, INSERT, UPDATE. Las columnas `Nota` (1-3) y `Texto` de `CalidadEncuestas` se quedan vacías: la nota vive en las respuestas.
- **Medición nocturna**: «o» (historial con las respuestas), «o1» (pendientes de mandar), «o2» (resultados de 90 días).
- **Cómo entraría un KPI** (no hecho): «% Bien + Excelente» de las contestadas por vendedor (dueño Vendedor del tablero) y por preparador/repartidor
  del pedido en el tema PreparacionEntrega, con la semana del ENVÍO y madurando a los 30 días (cuando caduca el enlace: hasta entonces la nota puede
  cambiar), con un mínimo de contestadas por dueño para dar nota. Saldría de `LeerResultados` sin consulta nueva.
- Antes de encender: lanzar Issue914v, un ensayo, mirar la página en el móvil (claro y oscuro) y decidir el remitente si no es el de la tienda.

### Almacén: preparación de pedidos, corte 2 (NestoAPI#914, 27/11/26)
- Solo lectura y en sombra, mismos permisos que el pedido perfecto (Dirección e Informática; 403 de usted). Aquí SÍ van nombres (es por preparador):
  antes de enseñárselo a nadie más, informar a los trabajadores (principio de la issue).
- **El preparador es el de Ariadna**: quien leyó el producto en el recorrido del picking (`dbo.PreparacionEscaneos`, TipoOrigen PICK, Fase PICK; Usuario
  sin dominio, #823: «NUEVAVISION\Alfredo» y «Alfredo» son la misma persona). Es fiable porque cada lectura la manda la PDA con el usuario del token
  (no se teclea) y con IdCliente único. NO se usa `EtiquetasPicking.UsuarioQuePrepara` (desde Nesto sale siempre el mismo usuario) ni la cabecera del
  picking de Nesto viejo. `PreparacionSalidasTerminadas.Usuario` (quién lo terminó) se lee, pero no manda.
- Pickings compartidos (pregunta abierta de la issue; decisión de este corte): cada PARADA (producto en un picking) es de quien leyó más unidades
  netas de ese producto (empate: la lectura más reciente; sin cogidas, quien dio la falta); cada línea, del de su parada. Un picking con paradas de
  dos personas cuenta para las dos y sale en `PickingsCompartidos`.
- Universo: los pickings (TipoOrigen PICK) cuya PRIMERA lectura del recorrido cae en [desde, hasta). Líneas = LinPedidoVta con ese Picking,
  TipoLinea 1, sin ficticios, Cantidad − Recoger > 0 (lo que se recoge, como el packing), agrupadas por pedido + producto. Una línea dada ENTERA por
  falta sale del picking (Picking = 0 al terminar) y solo queda su parada. Los pickings del rango de números del periodo sin ninguna lectura del
  recorrido (hechos en papel) no entran: salen contados en `PickingsSinRastro` (por almacén; estimación, los números son correlativos).
- `GET api/Calidad/Almacen/Resumen?empresa=1&desde=&hasta=` → {Empresa, Desde, Hasta, Total, Preparadores[], Indicadores[{Indicador, Texto, EsError,
  Ambito, EvaluadoDesde, Evaluadas, Con, Porcentaje}], IndicadoresNoEvaluados[{Indicador, PorQue, EvaluadoDesde, SinEvaluar}], SinRastro[{Indicador,
  Que, HaceFalta}], LineasSinPreparador, PickingsSinRastro{Pickings, Pedidos, Lineas, PorAlmacen}, PreparadorDesde, CalculadoEl, Aviso}. Total y cada
  preparador: {Preparador, Pickings, PickingsCompartidos, Pedidos, Lineas, Paradas, Unidades (cogidas netas), LineasConError, LineasEvaluadasError,
  PorcentajeError, Indicadores[{Indicador, Ambito, Evaluadas, Con, Porcentaje}]}. Ámbito Linea: sobre sus líneas evaluadas; Parada: sobre sus paradas
  evaluadas, y la falta se imputa a quien la dio; Lecturas: recuento sin denominador.
- `GET api/Calidad/Almacen/Detalle?empresa=1&preparador=&desde=&hasta=&indicador=&pagina=1&tamano=100` → {…, TotalLineas, TotalParadas,
  Lineas[{Picking, FechaPicking, Pedido, Cliente, Contacto, Producto, LineasPedido (Nº Orden), Cantidad, Almacen, Factura, Preparador, PackingEvaluado,
  Empaquetador, MetidasEnPacking, FaltasEnPacking, UnidadesRectificadas, Indicadores, NoEvaluados}], Paradas[{Picking, FechaPicking, Producto,
  Preparador, OtrosQueLeyeron, Cogidas, Faltas, DioLaFalta, CantidadEnLineas, MetidasEnPacking, FaltasEnPacking, Indicadores, NoEvaluados}],
  NoCasadas[{Picking, Usuario, Pantalla, Lecturas}]}. `preparador` opcional (sin dominio, sin distinguir mayúsculas); `indicador` = nombre del enum
  (un número o un nombre que no existe → 400 con la lista); con indicador solo salen las líneas/paradas que lo tienen (las paradas, imputadas a él).
- Periodo: por defecto de hoy − 3 meses a hoy (hoy no entra); como mucho 13 meses; hasta ≤ mañana. No hay rastro de Ariadna antes del 30/09/26 (#556).
- Código: `Infraestructure/Calidad/Almacen/`: LA REGLA (pura) `ReglaCalidadAlmacen.Evaluar(LecturaCalidadAlmacen)`, el enum `IndicadorAlmacen` con su
  atributo (Texto de usted, Ámbito, EsError), el lector `LectorCalidadAlmacenSql` (`LeerTanda` probado con resultados simulados) y `ServicioCalidadAlmacen`
  (caché 30 min por empresa + periodo, compartida por los dos GET; un fallo no se cachea; 503 + ELMAH). Controlador `CalidadAlmacenController`.
- Lector: SOLO LECTURA (READ UNCOMMITTED + NOLOCK), una ida por MES: #c (pickings con lecturas en la tanda, por IX_PreparacionEscaneos_Fecha) → #k
  (los que EMPIEZAN en la tanda) → todo lo demás por clave (IX_PreparacionEscaneos_Origen; LinPedidoVta por Empresa + Picking; rectificativas por
  factura + línea; no casadas por IX_LecturasNoCasadasAlmacen_Fecha). Nunca recorre LinPedidoVta ni ExtractoProducto por fechas. Tablas opcionales
  (OBJECT_ID): `PreparacionSalidasTerminadas`, `LecturasNoCasadasAlmacen`; sin `PreparacionEscaneos` no hay nada (Aviso).

#### Indicadores de almacén (definiciones exactas)
| Indicador | EsError | Ámbito | Cómo se calcula | Desde cuándo |
|---|---|---|---|---|
| `ErrorDeEnvioReclamado` (OFICIAL 1) | sí | Línea | `ReenviadoSinCoste` o `CambiadoPorOtro` en alguna de sus líneas (abajo). Es «el error real» de Carlos: lo que el cliente reclamó. Sobre las líneas servidas y ya evaluables (albarán de hace ≥ N días). No evaluado: sin albarán, servida hace menos de N días o sin preparador. | Primera lectura PICK |
| `ReenviadoSinCoste` | sí (parte del anterior) | Línea | Sub-motivo: se le volvió a mandar el mismo producto sin coste. | Como el anterior |
| `CambiadoPorOtro` | sí (parte del anterior) | Línea | Sub-motivo: rectificada y se le cargó o mandó sin coste otro producto parecido. | Como el anterior |
| `AbonadoSinReposicion` | NO | Línea | Sub-motivo informativo: rectificada sin reposición ni cambio (devolución o abono comercial). Solo si la línea NO tiene error. | Como el anterior |
| `FaltaEnPacking` (OFICIAL 2) | sí | Línea | El pedido se empaquetó con Ariadna en ese picking (alguna lectura PACK del pedido en ese picking) y las faltas netas del PACK de ese producto en ese pedido son > 0: el recorrido lo dio por cogido y en la mesa no apareció (la «falta de packing» de #556, que avisa a Compras; deshacerla = «ha aparecido»). Se imputa al preparador. | Primera lectura PACK (nunca antes de la primera PICK) |
| `DescuadrePickingPacking` | NO | Parada | Todos los pedidos del picking con ese producto se empaquetaron con Ariadna y (metidas en packing + faltas de packing) ≠ cogidas en el recorrido. Puede ser del preparador (leyó de más o de menos) o del empaquetador (cerró sin meterlo ni dar la falta). **Informativo, no se cuenta a nadie (decisión de Carlos 27/11/26).** | Como el anterior |
| `FaltaEnPicking` | NO | Parada | Faltas netas del recorrido (Metodo FALTA, con sus «deshacer») de ese producto en ese picking > 0. Imputada a quien la dio. Es falta de stock o de ubicación, no del mozo, salvo que el producto estuviera (eso es «FaltaQueSiEstaba», sin rastro). | Primera lectura PICK |
| `FaltaDeshechaPorOtro` | NO (casi-error) | Parada | Alguien tiene faltas netas > 0 del producto en el picking y OTRA persona faltas netas < 0 (quitó su falta: el producto sí estaba). Imputada a quien la dio. Deshacer la propia no cuenta. | Primera lectura PICK |
| `FaltaQueSiEstaba` | NO | Parada | (27/11/26, con el hueco de cada lectura) Versión SIMPLE (`ReglaFaltaQueSiEstaba`, pura): una falta neta del recorrido (Metodo FALTA, con sus deshacer) de ese producto en ese picking, en un hueco (columna `Hueco` o, si no, el `Motivo` de la falta), y en las 4 horas siguientes OTRA salida (otro picking o una reposición; la misma no, eso es `FaltaDeshechaPorOtro`) coge ese producto de ESE MISMO hueco (`Hueco` de la cogida, comparado sin barras). Lo de «sin que entre stock en el hueco entre medias» no se puede saber (las ubicaciones no guardan cuándo entró cada unidad): por eso la ventana corta. Imputada a quien dio la falta. Detalle de la parada: `CogidasDespuesDeLaFalta`. Límite (Ariadna 2.48): en las salidas que no cambian la reserva, si el mozo lo coge de otro hueco la app manda el de la parada; puede acusar en falso, por eso es informativo y con ventana corta (mejor quedarse corto). Sin la columna: no evaluado y sigue en `SinRastro`. | La primera lectura con hueco del periodo (y nunca sin la columna) |
| `LineaRectificada` | NO | Línea | Alguna de sus líneas (`Nº Orden`) es `FacturaOriginalLinea` de `LinFacturaVtaRectificacion` (misma factura original, otra factura). No se sabe por qué (precio, cliente, devolución, producto equivocado…). Sin factura todavía: no evaluada. | Primera lectura PICK |
| `LecturaNoCasada` | NO (casi-error) | Lecturas | Filas de `LecturasNoCasadasAlmacen` (TipoOrigen PICK, de esos pickings) del usuario: Ariadna paró un código desconocido o de otro producto. No cuenta contra nadie (issue). | Primera fila de la tabla (Ariadna#43) |

- **Los dos indicadores OFICIALES por preparador (Carlos 27/11/26)**: (1) `ErrorDeEnvioReclamado` sobre sus líneas servidas y evaluables (el
  error real: lo que el cliente reclamó) y (2) `FaltaEnPacking` sobre sus líneas empaquetadas con Ariadna (el error que se cazó antes de salir).
  Cada uno con su denominador, en `Total`/`Preparadores[].ErrorDeEnvioReclamado` y `.FaltaEnPacking` ({Indicador, Ambito, Evaluadas, Con,
  Porcentaje}, la misma fila que en `Indicadores`); el resumen lleva `IndicadoresOficiales` = ["ErrorDeEnvioReclamado", "FaltaEnPacking"],
  `Indicadores[].Oficial` y `DiasReclamacionEnvio`. `FaltaDeshechaPorOtro` (la fiabilidad de las faltas que dio) y `DescuadrePickingPacking`,
  informativos. `LineasConError`/`PorcentajeError` se quedan (no se rompe el contrato) pero ahora son la UNIÓN de las líneas con algún error
  (FaltaEnPacking o ErrorDeEnvioReclamado) sobre las evaluadas para alguno: mezcla denominadores; para leer, los dos oficiales por separado.
- Detalle: cada línea lleva `SubMotivosReclamacion` (aunque aún no cuente), `ReclamacionEvaluada` y `PruebasReclamacion[{SubMotivo, Pedido,
  Linea, Fecha, Producto, Cantidad, Importe, FacturaRectificativa, EnRectificativa, NotaEntrega}]`: la línea posterior que lo demuestra.
- Sin rastro (salen en `SinRastro` con lo que haría falta): `FaltaQueSiEstaba` SOLO mientras no exista `PreparacionEscaneos.Hueco`
  (`Scripts/Issue914c_PreparacionEscaneosHueco.sql`; con la columna sale de `SinRastro` y se mide, ver la tabla; `NoEstabaEnSuHueco` es la otra cara),
  `ProductoOCantidadEquivocados` y `ReenvioPorPreparacion` salieron de `SinRastro` el 27/11/26: los mide `ErrorDeEnvioReclamado`.
  `EtiquetaConPackingIncompleto` también (27/11/26): se apunta al grabar el envío de la etiqueta y sale en el resumen.
- **Etiquetas con el packing incompleto (27/11/26, Carlos: «avisar y dejar seguir»)**: indicador INFORMATIVO del EMPAQUETADOR, no del preparador.
  `Resumen.EtiquetasConPackingIncompleto` = {EvaluadoDesde (primer evento), Total, PorEmpaquetador[{Empaquetador, Etiquetas, Confirmadas,
  SinAviso}]}: recuento de eventos `EtiquetaConPackingIncompleto` de `dbo.CalidadEventos` por usuario (sin dominio), con la FECHA DEL EVENTO en el
  periodo (no la del picking), por (Tipo, Fecha). Sin la tabla: vacío y en el Aviso. Cómo se decide «incompleto»: `docs/claude/almacen-etiquetas.md`.

#### Lecturas de más con varias PDA (NestoAPI#914, Carlos 30/11/26: «Arreglarlo… pero medir por la noche (en Hangfire)»)
- Lo de ahora (desde el 30/11/26): `Resumen.LecturasDeMas` = {EvaluadoDesde (primer evento), Total {Veces, Unidades}, PorUsuario [{Usuario, Veces,
  Unidades}]}: eventos `LecturaDeMas` de `dbo.CalidadEventos` con la fecha del EVENTO en el periodo, por quien subió tarde (las unidades, del
  Detalle). INFORMATIVO: no entra en los dos oficiales ni en `Indicadores`. Sale como nota en el correo semanal (sección Almacén).
- Lo pasado: el job nocturno (abajo). Qué se arregló y la regla: `docs/claude/almacen-etiquetas.md`.
- **Medición** (`Infraestructure/Calidad/Almacen/MedicionLecturasDeMas*.cs`): LA REGLA pura `ReglaMedicionLecturasDeMas.Clasificar` sobre lo que lee
  `LectorLecturasDeMasSql` (SOLO LECTURA, READ UNCOMMITTED + NOLOCK, por tandas de un mes, una ida por tanda): las recogidas PICK y REPO cuya
  PRIMERA lectura del recorrido cae en la tanda (IX_PreparacionEscaneos_Fecha) y, por clave, lo leído neto por producto, lo esperado HOY (PICK:
  Cantidad − Recoger de las LinPedidoVta con ese picking, cualquier estado, sin ficticios, y lo servido; REPO: la salida del traspaso en
  PreExtrProducto o ExtractoProducto por NºTraspaso con el diario `DiarioSalidaRep`) y lo que pedían las paradas al leer (SUM de los `TotalParada`
  DISTINTOS, #713). Solo de los productos con lo leído > lo esperado baja a cada lectura, al packing (Fase PACK del picking) y a
  `dbo.DiferenciasReposiciones` (opcional).
- Clases: `Carrera` (dos o más personas o dispositivos: la de las dos PDA, con la huella: `RetrasoMaximoSegundos` = lo más que tardó en subir una
  lectura, FechaRegistro − FechaEscaneo, y quién (`SubioTarde`); `SegundosEntreLecturas` = las lecturas más cercanas de dos personas o PDA
  distintas), `UnSoloDispositivo` (otra causa: aparte) y `Descartado` (`ProductoFueraDelPicking`: el producto ya no tiene líneas con ese
  picking, un pedido sacado, #590; `ProductoFueraDeLaReposicion`; `EsperadoCambiadoDespues`: al leer las paradas pedían eso o más, las líneas
  cambiaron después; si aun así pasa de lo de entonces, cuenta sobre lo de entonces). Las filas anteriores a #574 (columna `Picking`, renombrada a
  `NumeroOrigen` con TipoOrigen PICK por defecto) no caen: son de antes del 30/09/26.
- Después: PICK `CorregidoEnPacking` (en el packing se metió lo esperado o menos), `SalioDeMas` (metidas &gt; máx(esperado, servido);
  `UnidadesDespues` = lo de más) o `SinPackingConAriadna`; REPO `SobraEnTienda` (Diferencia &gt; 0 en DiferenciasReposiciones), `SinSobraApuntada`
  o `SinDatosDeLaTienda` (sin la tabla).
- Se GUARDA en `dbo.CalidadLecturasDeMas` (`Scripts/Issue914l_CalidadLecturasDeMas.sql`, sa, idempotente; GRANT SELECT, INSERT, DELETE): una fila
  por recogida y producto; medir otra vez un periodo lo SUSTITUYE (DELETE por FechaPrimeraLectura + INSERT, en una transacción). Sin el script el
  job no guarda nada y deja el resumen en ELMAH («Carreras de dos PDA: N (U unidades; X salieron de más en el packing; Y llegaron de más a la
  tienda). Un solo dispositivo: … Descartados: …»).
- `GET api/Calidad/Almacen/LecturasDeMas?empresa=1&desde=&hasta=` (Dirección e Informática, 403 de usted; por defecto desde el 01/10/2026 hasta
  mañana; ≤ 13 meses) → {Empresa, Desde, Hasta, MedidoEl, Resumen {Carrera, UnSoloDispositivo: {Casos, Unidades, Pickings, Reposiciones, Despues
  {…: casos}}, Descartados, DescartadosPorMotivo}, Casos [{Empresa, TipoOrigen, NumeroOrigen, Producto, Descripcion, FechaPrimeraLectura,
  Esperado, Cogidas, DeMas, Faltas, Clase, MotivoDescarte, Usuarios, Personas, Dispositivos, RetrasoMaximoSegundos, SubioTarde,
  SegundosEntreLecturas, Despues, UnidadesDespues, MedidoEl}] (primero las carreras, lo más reciente antes), Aviso}. 503 si no se puede leer.
- `POST api/Calidad/Almacen/LecturasDeMas/Medir?empresa=1&desde=2026-10-01[&hasta=][&cuando=]` (mismo permiso) → 202 {JobId, Programado (hora de
  Madrid), Desde, Hasta, Mensaje}. Sin `cuando`: de lunes a viernes antes de las 22:00, las 22:00 de hoy; si no, se encola ya. Con `cuando`
  (Madrid): ni en horario (L-V 8-20), ni pasado, ni a más de 7 días (400). El job (`LecturasDeMasJobsService.Medir`, cola «indicadores») si
  arranca en horario por retraso de la cola se reprograma para las 22:00.
- Recurrente `calidad-lecturas-de-mas`: los DOMINGOS a la 1:10 de Madrid (antes de los entrenamientos del domingo, 3:30 y 4:40), la última semana
  [hoy − 7, hoy).

#### Error de envío reclamado (NestoAPI#914, Carlos 27/11/26)
«El error real es cuando decimos que hemos mandado un producto y en realidad hemos mandado otro (o ninguno). ¿Cómo nos damos cuenta? Porque el
cliente protesta. ¿Cómo se podría ver en los datos? Mirando si después del pedido hay una rectificativa o se vuelve a enviar el mismo producto sin
coste.» Código: `Infraestructure/Calidad/Reclamaciones/` (LA REGLA pura `ReglaErrorEnvioReclamado.Evaluar`, y la lectura común
`LectorReclamacionesEnvioSql.SQL_RECLAMACIONES`, que se pega al lote de cada lector partiendo de su `#s0 (Empresa, Pedido, Linea)`: en Almacén,
las líneas de los pickings; en el pedido perfecto, las líneas servidas de los pedidos del mes). Por LÍNEA servida (con albarán), mirando desde
su Fecha Albarán hasta N días después; N = parámetro «(defecto)» `Calidad.DiasReclamacionEnvio` (1-365; sin fila o mal, 45; se lee con un
SELECT de la fila «(defecto)», no crea filas). No evaluada: sin albarán o servida hace menos de N días (el cliente aún puede reclamar; si ya se ve
algo, sale en el detalle pero no cuenta). En Almacén, además, sin preparador de Ariadna.
- **`ReenviadoSinCoste`**: el mismo cliente recibe el MISMO producto en otra línea de producto (otro pedido o nota de entrega; estado ≠ −3) con
  Cantidad > 0 y `Base Imponible` = 0, en un pedido cuya `Fecha` cae en [Fecha Albarán, Fecha Albarán + N]. Falsos positivos cerrados: la línea
  original ya iba gratis (base 0), era muestra (MMP) o parte de una oferta; la posterior es muestra/material promocional (SubGrupo MMP), lleva
  `NºOferta` (la gratis de un N+M o un regalo de oferta), es un producto de `dbo.Ganavisiones` o de `dbo.RegaloImportePedido` vigente ese día,
  es del MISMO pedido o es la nota de lo pendiente de ESE pedido (#542, `PedidoOrigen` = el pedido). Cada línea posterior demuestra UNA
  reclamación: la de la última vez que se le sirvió ese producto antes (quien lo compra dos veces en la ventana no cuenta doble).
- **`CambiadoPorOtro`**: la línea está rectificada (`LinFacturaVtaRectificacion` por FacturaOriginalNumero + FacturaOriginalLinea, otra factura)
  y se le carga o manda sin coste OTRO producto «parecido» = misma `Familia` (marca) o mismo `Grupo` + `SubGrupo` (nunca MMP), que no sea un
  regalo (como arriba), y: (a) en la MISMA rectificativa (sus líneas por `Nº Factura`, cargado o sin coste), salvo que la rectificativa también
  abone ese otro producto (eso es una refacturación de precio o de cliente, no un cambio); o (b) SIN COSTE en otro pedido del mismo cliente con
  Fecha a ±7 días de la rectificativa y no antes del albarán. Decisión: lo CARGADO en un pedido normal no cuenta (con quien compra cada semana la
  regla «misma familia o subgrupo» sería demasiado laxa); por eso no hizo falta el «precio de tarifa parecido».
- **`AbonadoSinReposicion`** (informativo, NO es del preparador): rectificada y ni reenvío ni cambio (devolución, abono comercial, precio).
- `ErrorDeEnvioReclamado` = `ReenviadoSinCoste` o `CambiadoPorOtro`.
- Falsos positivos que quedan: un regalo comercial del vendedor al 100 % del mismo producto que no lleve oferta ni sea Ganavisiones (sale como
  reenvío); un producto que esté en `dbo.Ganavisiones` o `RegaloImportePedido` y SÍ se reenvió por error (sale como regalo: falso negativo);
  en `CambiadoPorOtro` (b), un regalo sin oferta de un producto de la misma marca cerca de una rectificativa por otra causa. Un reenvío con coste
  (se le vuelve a cobrar) no se ve. Lo que el cliente reclamó y se arregló sin documento (le llevó el comercial el producto) tampoco.
- Lectura (SOLO LECTURA, NOLOCK, en el mismo lote de cada tanda): las servidas por PK de LinPedidoVta; lo posterior del mismo producto por
  LinPedidoVta Empresa + Nº Cliente + Producto (como `RegistroOfertasMostradas`) y su CabPedidoVta por PK; las rectificaciones por factura +
  línea; las líneas de sus rectificativas por Nº Factura; y lo sin coste del cliente alrededor de la rectificativa por CabPedidoVta Empresa +
  Nº Cliente + Fecha (solo de los clientes con líneas rectificadas). Nunca LinPedidoVta por fechas a pelo.
- NO imputables a preparación (decisión de este corte, se quedan en el pedido perfecto): `EntregaIncompleta` (#542: las líneas con `Recoger` se deciden
  antes del picking, que ya no las recoge) y `TocadoTrasElPicking` (lo hace Almacén a petición de otro).
### Tablero de KPI con nota semanal (#914, 27/11/26)
Idea de Carlos (como los informes de Amazon): cada KPI tiene su valor «ahora» y una nota por semana (POOR, FAIR, GOOD, FANTASTIC) para ver la
evolución. Cada persona ve SOLO los suyos; Dirección e Informática, los de todos en una vista aparte. Este corte es solo la API; las pantallas
(fondo de Nesto, franja de NestoApp) vienen después, con issue gemela cuando el contrato esté cerrado. Antes de encenderlo en pantallas, informar
a los trabajadores (ya dicho en la épica).

- Código: `Infraestructure/Calidad/Tablero/`. `IKpiTablero` (una clase por KPI, `KpisTablero.cs`; catálogo `CatalogoKpiTablero.Todos`): Clave
  estable, Nombre, Descripcion (de usted), TiposDueno (`Empresa`, `Almacen`, `Vendedor`, `Preparador`, `Repartidor` desde el 04/12/26), Unidad (Porcentaje, Euros, Unidades),
  Sentido (MasEsMejor/MenosEsMejor), DiasMaduracion, PorQueMadura, AvisoProvisional (30/11/26), TieneFuente y `Calcular(PeriodoKpi, IFuentesKpi)` → [{TipoDueno, Dueno, Valor,
  Numerador, Denominador, Detalle}]. Las fuentes (`FuentesKpiSql`) NO tienen consultas paralelas: reutilizan la de #893, el pedido perfecto y las
  filas de #634/#906; memoria por instancia (dos KPI que leen lo mismo, una lectura) y los pedidos por MESES naturales enteros.
- Semana = lunes a domingo. Cerrada el lunes siguiente + DiasMaduracion (`SemanaKpi.CerradaEl`).

#### Catálogo (definiciones exactas)
| Clave | Dueño | Unidad / sentido | Maduración | Definición |
|---|---|---|---|---|
| `PerdidaDesconocida` | Almacén (ALG, REI, ALC) | € a coste, menos es mejor | 0 | La consulta `GestorPerdidaDesconocida.SQL_PERDIDA_DESCONOCIDA` (#893: ExtractoProducto 1+3, `_RegInvent` y `_ErrRepo`) de [lunes, lunes+7) y `GestorPerdidaDesconocida.Construir` con la semana como periodo ÚNICO (todas las filas al «mes 1», para que no la parta un cambio de mes o de año). Valor = `PerdidaRealValor` del acumulado (falta que no cuadra con sobra del mismo producto en otro almacén); Numerador = `PerdidaRealUnidades`. Sin porcentaje: #893 no da una base de lo vendido o movido. |
| `DiferenciasReposicion` | Almacén o tienda imputado | € a coste, menos es mejor | 7 | Diferencias de `DiferenciasReposiciones` con FechaRecepcion en la semana, imputadas a QUIEN PIERDE (`ReglaQuienPierdeReposicion`): Confirmada/NoEstaba → origen y ErrorRecepcion/Sobraba → destino (`ReglaIndicadorErrores.ErroresDe`); Desacuerdo → lo que decidió `ReglaImputacionDesacuerdo` unidad a unidad (`DiferenciasReposicionImputaciones.AlmacenImputado`). Pendientes (o sin origen): sin imputar, en el Detalle. Valor = unidades imputadas × `Productos.PrecioMedio` de hoy (faltas y sobras); Numerador = unidades. Sin la tabla de #634: nada. |
| `DiferenciasInventario` | Almacén | € a coste, menos es mejor | 0 | Las filas `_RegInvent` de la MISMA consulta de #893 en la semana (la fecha del inventario contabilizado). Por producto, altas y bajas SIN netear entre sí: Valor = Σ (altas + bajas) × coste; Numerador = productos descuadrados («líneas»; un producto contado dos veces en la semana cuenta una). |
| `EntregasIncompletas` | Vendedor del pedido (`HechosPedidoPerfecto.Vendedor`, Trim + mayúsculas, sin los vacíos) y empresa («1») | %, menos es mejor | 3 | Universo «servidos desde Algete» (`ServidosDesdeAlgete`, ver abajo). Incompleto = SOLO `TieneNotaEntregaPendiente` (#542, motivo EntregaIncompleta: el pedido se factura entero con unidades que no se entregan; es una decisión de la venta, no del almacén). Las notas que solo llevan aparatos NO cuentan (30/11/26, el mismo hecho que el motivo; el Detalle dice cuántos se han dejado fuera por eso). Valor = incompletos / servidos. Cambio del 30/11/26 (antes: dueño empresa y almacén de salida, todos los almacenes, y contaba también los bultos de menos del reparto). |
| `BultosDeMenosReparto` («Entregas del reparto con bultos de menos») | Repartidor que lo entregó (`HechosPedidoPerfecto.RepartidorRepartoPropio`, 04/12/26; antes Almacén ALG) y empresa («1») | %, menos es mejor | 3 | Del universo «servidos desde Algete», los que fueron por NUESTRO reparto (`PrimerEnvioRepartoPropio` con valor: algún envío de la agencia 14). Incompleto = `EntregaIncompleta` (#880: DetalleEstado «Entregado (reparto propio): …» o `RepartoBultosPendientes`). Solo cuentan los pedidos en los que la regla PUDO mirar el motivo EntregaIncompletaDelReparto (no está en `NoEvaluados`: hay rastro desde el 19/11/26, por la fecha del primer envío de la 14); los demás salen en el Detalle. Sin ninguno evaluado: Valor, Numerador y Denominador null (no se inventan ceros). Una fila por repartidor (ordenadas por nombre) con la misma cuenta sobre sus pedidos; los pedidos sin repartidor conocido (sin prueba de entrega) solo cuentan para la empresa y su Detalle dice cuántos son. Madura 3 días: lo servido el viernes se entrega el lunes o el martes. (30/11/26; por repartidor, 04/12/26) |
| `PedidoPerfecto` | Vendedor (`CabPedidoVta.Vendedor`) y empresa | %, más es mejor | 21 (`ReglaPedidoPerfecto.DIAS_PLAZO_SIN_SERVIR`, el plazo más largo de la regla) | Pedidos METIDOS en la semana (universo y regla del corte 1), perfectos SIN contar los informativos (`PerfectoSinContarInformativos`: «no se cobró al contado» y «tiene copia» no son culpa de nadie). Detalle = el motivo de error con más pedidos («Lo que más resta: NoSalioAlDiaSiguiente (2 de 4 pedidos)…»). Un impagado que llega cuando la semana ya no se recalcula (más de 8 semanas cerradas) no la cambia. |
| `ReenviadoSinCoste` | Preparador | € | 14 (provisional) | SIN FUENTE: el indicador `ErrorDeEnvioReclamado` del corte de almacén se programa en otra rama. La clase está registrada, devuelve vacío, el job no la calcula y el tablero la lista como «todavía no disponible». TODO en la clase: el lector a enchufar. |
| `CoberturaCartera` («Cobertura de cartera», 16/12/26) | Vendedor (solo) | %, más es mejor | 0 | De las fichas que lleva el vendedor HOY (Clientes empresa 1, Vendedor = V, Estado 0 o 9), las distintas (cliente + contacto) con algún rapport vigente (SeguimientoCliente Estado 0) de ese mismo vendedor en el mes que acaba en D = el último día del periodo (el domingo; en curso, hoy). Numerador = contactadas; Denominador = cartera; Valor = % con un decimal. Sin umbrales al nacer. Solo rehace las 2 últimas semanas cerradas. Ver «Cobertura de cartera» abajo. |
| `EnviosRepuestos` («Envíos repuestos por pérdida de la agencia», 17/12/26) | Agencia (su número) y empresa («1», todas las agencias) | %, menos es mejor | 28 | Envíos TRAMITADOS (Estado ≥ 1) con la fecha del ENVÍO en la semana, de todas las empresas, sin el reparto propio (14); repuestos = los que están en `dbo.EnviosAgenciaPerdidos` sin anular (ver «Envíos perdidos» en agencias-envios.md). Numerador = repuestos, Denominador = envíos, Valor = %. Sin umbrales al nacer. |
| `CosteEnviosRepuestos` («Coste de los envíos repuestos», 17/12/26) | Agencia y empresa | €, menos es mejor | 28 | Lo mismo en euros a coste (`Coste` de la fila), sin los que vuelven al almacén («HaVuelto»: cuentan como repuestos pero no como coste, y el Detalle lo dice). SOLO Dirección, Informática y Compras (`ReglaKpiCoste`). |

#### Entregas: solo Algete (Carlos 30/11/26)
«Los pedidos incompletos solo son un problema en el almacén Algete, porque cuestan gastos de transporte. En el resto de almacenes no los mediría.»
- Universo de `EntregasIncompletas` y `BultosDeMenosReparto` (`ServidosDesdeAlgete`): pedidos del universo del pedido perfecto con PRIMER albarán en la
  semana (buscados entre los metidos hasta 28 días antes del lunes; lo más viejo se escapa), cuyo almacén es ALG (vacío cuenta como ALG, como en los
  festivos) y que NO son de Amazon (`ReglaPedidoPerfecto.EsAmazon`: alguna línea STK o el cliente 32624, lo mismo que el canal `Amazon`).
- Almacén del pedido (`HechosPedidoPerfecto.Almacen`, también para los festivos de `NoSalioAlDiaSiguiente`): el que más líneas de producto con
  cantidad positiva tiene; en empate, ALG si está entre los empatados; si no, el primero alfabético (`ReglaPedidoPerfecto.AlmacenDelPedido`, pura).
  Antes era `MAX(RTRIM(Almacén))`, el último alfabético: un pedido con líneas de ALG y REI salía REI, y salía «AMZ» como si fuera un almacén. El
  lector lo saca en el MISMO recorrido de LinPedidoVta: recuentos de ALG, REI, ALC y «otro» (con el primero de esos otros, `OtroAlmacen`); dos
  almacenes que no son ninguno de los tres en el mismo pedido se cuentan juntos como el primero (no se ha querido un segundo recorrido por eso).
- Filas viejas: hasta el 30/11/26 había filas de `EntregasIncompletas` con TipoDueno Almacen (ALC, ALG, AMZ, REI). Las lecturas las ignoran (solo
  valen las de un tipo que siga en `TiposDueno`, `FilasKpi.EsDeSuTipo`) y `GuardarSemana` borra TODAS las filas del KPI y la semana (cualquier
  tipo) antes de insertar: tras publicar, `POST api/Calidad/Tablero/Recalcular?semanas=12` las quita (y calcula `BultosDeMenosReparto` hacia atrás).
  Lo mismo con las filas de `BultosDeMenosReparto` de tipo Almacen (ALG) hasta el 04/12/26.

#### KPI de reparto: por repartidor, no por almacén (Carlos 04/12/26)
«Los KPI de reparto no deben ser de Algete, todo el reparto es Algete, no habrá nunca nada con qué compararlo. Deben colgar del repartidor, para
poder comparar unos con otros.» Los KPI de reparto que se añadan nacen con dueño `Repartidor` (y empresa), nunca `Almacen`.
- Repartidor de un envío de la 14 = el `Usuario` de su prueba de entrega `Tipo = 'Entrega'` más reciente (`dbo.EnviosAgenciaPruebasEntrega`, fuera
  del EDMX, opcional en el lector por `SQL_TABLAS`): UNA columna más de `SQL_ENVIOS` (subconsulta TOP 1 correlacionada con NOLOCK, solo si
  `e.Agencia = 14`; `LectorPedidoPerfectoSql.SQL_ENVIO_REPARTIDOR`). Normalizado sin dominio, Trim y mayúsculas (`ReglaRepartidorReparto.Normalizar`,
  la misma forma que `DuenoKpi`: «NUEVAVISION\Andre» = «Andre» = «ANDRE»).
- Repartidor del PEDIDO (`ReglaRepartidorReparto.DelPedido`, pura): el del envío de la 14 con entrega incompleta si alguno tiene repartidor (el
  más antiguo); si no, el del primer envío de la 14 (por fecha) que tenga repartidor; sin ninguna prueba de entrega, null. No toca los motivos
  del pedido perfecto.
- En el correo semanal: el nombre del repartidor («Andre»), «del repartidor Andre», «por repartidor».
- Sin `Scripts/Issue914u` (CHECK viejo): `RepositorioTableroSql.GuardarSemana` intenta guardar la semana entera; si choca con
  `CK_CalidadKpiSemanas_TipoDueno` (error 547), la transacción se deshace y se vuelve a guardar SIN las filas de tipo Repartidor
  (`ReglaTiposDuenoGuardables.ConCheckViejo`): las demás (la empresa) se guardan. El resto de esa ejecución ya no lo intenta (por instancia: tras
  lanzar el script, la siguiente ejecución los guarda sin reiniciar nada). UN aviso en ELMAH por proceso que nombra el script. Aprobar umbrales
  de tipo Repartidor sin el script: 400 de usted.

#### Tablas (fuera del EDMX; `Scripts/Issue914t_CalidadTablero.sql`, idempotente, como sa)
- `dbo.CalidadKpiSemanas` (Id, Kpi, TipoDueno, Dueno, Semana date = lunes (CHECK), Valor, Numerador, Denominador decimal(19,4), Detalle nvarchar(400),
  CalculadoEl; ÚNICA Kpi+TipoDueno+Dueno+Semana). Cada semana de un KPI se sustituye entera (DELETE + INSERT en transacción). GRANT SELECT, INSERT, DELETE.
- `dbo.CalidadKpiUmbrales` (Id, Kpi, TipoDueno, CortePoorFair, CorteFairGood, CorteGoodFantastic, VigenteDesde (lunes), Usuario, FechaModificacion;
  ÚNICA Kpi+TipoDueno+VigenteDesde). GRANT SELECT, INSERT, UPDATE.
- CHECK del tipo de dueño en las dos (`CK_CalidadKpiSemanas_TipoDueno`, `CK_CalidadKpiUmbrales_TipoDueno`): Empresa, Almacen, Vendedor, Preparador
  y Repartidor. En las tablas ya creadas, el Repartidor lo añade `Scripts/Issue914u_CalidadTablero_TipoDuenoRepartidor.sql` (04/12/26, como sa,
  idempotente: «ya aplicado» si la definición ya nombra Repartidor); el CREATE de Issue914t ya lo lleva para instalaciones nuevas.
- Sin el script: los endpoints dan 503 (de usted, con el nombre del script) y el job no hace nada (ELMAH una vez).

#### Nota y tendencia (LA REGLA, `ReglaNotaKpi`, pura)
- Más es mejor: valor < PoorFair → POOR; < FairGood → FAIR; < GoodFantastic → GOOD; si no, FANTASTIC (el corte empieza la nota de arriba). Menos es
  mejor: los cortes van de mayor a menor y > PoorFair → POOR, > FairGood → FAIR, > GoodFantastic → GOOD; si no, FANTASTIC. Sin umbrales o sin valor:
  null («sin nota»).
- La nota NO se guarda: se saca con el umbral VIGENTE ESA SEMANA (VigenteDesde ≤ lunes, el más reciente). Por eso un cambio de umbral no reescribe las
  notas pasadas.
- Tendencia (Sube/Baja/Igual) del VALOR de la última semana cerrada frente a la media de las 4 anteriores con valor; Igual si cambia ≤ 2 % de la media
  (con media 0, solo si sigue en 0). `Mejora` = si es a mejor según el sentido.

#### Valor en curso
- Solo los KPI con maduración 0 (hoy: pérdida desconocida e inventario): [lunes, mañana), caché en memoria de 15 min por KPI (y las fuentes de la
  semana compartidas esos 15 min: los dos leen la misma consulta), marcado `EnCurso` y con `NotaProvisional` (nunca nota definitiva). Si falla: null y ELMAH.
- Con maduración > 0: sin valor en curso; `SemanaActualDisponibleEl` dice cuándo se podrá cerrar la semana actual.

#### Semanas provisionales (Carlos 30/11/26)
El pedido perfecto madura 21 días y va 3-4 semanas por detrás. Las semanas YA TERMINADAS (lunes + 7 ≤ hoy) pero aún no cerradas para un KPI que
madura se calculan y se enseñan como PROVISIONALES. Sin cambiar el esquema: una fila es provisional si su semana no está cerrada HOY para ese KPI
(`SemanaKpi.EsProvisional` = terminada y no `EstaCerrada(lunes, DiasMaduracion, hoy)`); se deriva al leer, no se guarda ninguna marca.
- Un valor provisional NUNCA da nota definitiva, tendencia, tira ni entra en la propuesta de umbrales. Todas esas lecturas pasan por
  `FilasKpi.Definitivas` (cerradas hoy y de un tipo de dueño del KPI): `Mios` (UltimaSemana, Tendencia, Ultimas), `{kpi}/Semanas` (Semanas),
  `Tablero?semana=` (semana cerrada), `Umbrales/Propuesta` y el correo (tabla, tira y «Lo que más ha cambiado»).
- Cada KPI dice qué puede cambiar todavía (`IKpiTablero.AvisoProvisional`, de usted; se añade al Detalle de la fila provisional con
  `FilasKpi.DetalleProvisional`). Pedido perfecto: «Provisional: todavía puede bajar (pedidos que aún pueden quedarse sin servir, impagados,
  reclamaciones o rectificativas que lleguen después).»
- Cuando la semana se cierra, el job la recalcula entre las cerradas más recientes y el valor definitivo pisa al provisional.

#### Job y recalcular
- `calidad-tablero-kpi` (`TableroKpiJobsService.CalcularSemanal`), los LUNES a las 4:20 Madrid, cola «indicadores». Por KPI con fuente: de sus últimas 12
  semanas CERRADAS, las que no están guardadas y SIEMPRE las 8 más recientes (datos tardíos: resoluciones de diferencias, impagados, entregas del
  reparto); y además (30/11/26), de los que maduran, TODAS las provisionales (terminadas y sin cerrar, `SemanaKpi.Provisionales`), siempre. Si por
  retraso de la cola arrancase en horario (L-V 8-20), se reprograma a las 21:00. Un fallo en una semana no para el resto (ELMAH).
- Semanas que se rehacen por KPI (16/12/26): `IKpiTablero.SemanasRecalcularSiempre` (8, `SemanaKpi.SEMANAS_RECALCULAR_POR_DEFECTO`, en todos
  menos `CoberturaCartera`, que tiene 2). LA REGLA `SemanaKpi.SemanasARecalcular(kpi, pedidas)`: un KPI con menos de 8 se queda en las suyas aunque se
  pidan más (el job o el recalcular a mano); los demás, las pedidas. Las que faltan por guardar se calculan igual (una vez).
- `POST api/Calidad/Tablero/Recalcular?semanas=12[&ahora=true]` (Dirección/Informática; 1-104): recalcula TODAS las semanas cerradas de las últimas N y
  las provisionales, salvo las ya guardadas de un KPI que recalcula menos (la cobertura de cartera: solo sus 2 últimas). Se ENCOLA (202 {JobId, Programado, Semanas, Mensaje}); de L a V de 8 a 20 se programa para las 21:00 salvo `ahora=true` (como el
  entrenamiento de impagados).

#### «Quién soy» (`ResolutorIdentidadTablero`)
- Vendedor: `ServicioVendedoresVisibles.VendedoresDelUsuario` (parámetro de usuario «Vendedor», claim «Vendedor» de NestoApp y UsuarioVendedor), como
  «clientes para contactar».
- Almacén: `AlmacénPedidoVta` (ParametrosUsuario) SOLO para los grupos Almacén (sin él, ALG) y Tiendas (sin él, ninguno). Un vendedor con
  AlmacénPedidoVta no es dueño de un almacén.
- Preparador: el usuario sin dominio (el de Ariadna), si es de Almacén o Tiendas.
- Repartidor (04/12/26): el usuario sin dominio, solo si es del grupo Almacén (los repartidores son de Almacén); cada repartidor ve SOLO el suyo.
- Empresa: Dirección. Informática ve todo en la vista de Dirección pero no tiene «suyos» de empresa.
- Se quedan sin KPI (lista vacía): Administración, Compras, Facturación, Informática sin vendedor, Tiendas sin AlmacénPedidoVta, clientes de la tienda.

#### Endpoints (`CalidadTableroController`, `[Authorize]`)
- `GET api/Calidad/Tablero/Mios` (cualquier autenticado) → [{Kpi, Nombre, Descripcion, TipoDueno, Dueno, Unidad, Sentido, Disponible, DiasMaduracion,
  EnCurso {Semana, EnCurso, HastaDia, Valor, Numerador, Denominador, Detalle, NotaProvisional, CalculadoEl} | null, SemanaActualDisponibleEl,
  UltimaSemana {Semana, Valor, Numerador, Denominador, Detalle, Nota, CalculadoEl}, Tendencia, Mejora, Ultimas [{Semana, Valor, Nota}] (8, de la más
  antigua a la más nueva), Provisionales [{Semana, Valor, Numerador, Denominador, Detalle, NotaProvisional, CerradaEl, CalculadoEl}] (30/11/26: las
  terminadas sin cerrar, de la más antigua a la más nueva; vacía si no hay; `NotaProvisional` con el umbral vigente esa semana, como la del en curso),
  TieneUmbrales, Aviso}]. Nunca los de otro; sin ninguno, [] (200). Desde el 30/11/26 un vendedor ve también sus `EntregasIncompletas`; desde el
  04/12/26, cada repartidor (usuario de Almacén) sus `BultosDeMenosReparto` (los suyos, no los de Algete).
- `GET api/Calidad/Tablero/{kpi}/Semanas?semanas=12[&tipoDueno=&dueno=]` → {Kpi, Nombre, Unidad, Sentido, TipoDueno, Dueno, DiasMaduracion,
  PorQueMadura, Disponible, Semanas [SemanaKpiDTO] (SOLO las cerradas, de la más nueva a la más antigua), Provisionales (como en Mios), EnCurso,
  SemanaActualDisponibleEl, Umbrales (vigentes), Aviso}.
  Sin `dueno`, el propio (sin ninguno: Dueno null, Semanas [] y Aviso «Usted no tiene este indicador»); con un `dueno` que no es suyo, solo
  Dirección/Informática (403 de usted). KPI que no existe: 404; tipo que no es del KPI o semanas fuera de 1-104: 400.
- `GET api/Calidad/Tablero?semana=` (Dirección/Informática; sin semana, la pasada; una que no ha empezado, 400) → {Semana, Kpis [{Kpi, Nombre, Unidad,
  Sentido, Disponible, Cerrada, EnCurso, Provisional, DisponibleEl, Valores [{TipoDueno, Dueno, Valor, Numerador, Denominador, Detalle, Nota, NotaProvisional}], Aviso}]}.
  Una semana terminada y sin cerrar para un KPI (30/11/26): Cerrada = false, Provisional = true, sus Valores guardados con `NotaProvisional` (Nota
  null) y el Detalle con el aviso del KPI, y Aviso «Provisional: … puede cambiar hasta el …». Sin filas, el Aviso de siempre.
- `GET api/Calidad/Tablero/Umbrales/Propuesta?kpi=[&tipoDueno=]` (Dirección/Informática) → {Kpi, Nombre, Unidad, Sentido, Tipos [{TipoDueno,
  SemanasDueno, Desde, Hasta, Propuesta {CortePoorFair, CorteFairGood, CorteGoodFantastic} | null, Distribucion {POOR, FAIR, GOOD, FANTASTIC},
  Vigentes, DistribucionVigentes, Aviso}]}. Propuesta = percentiles 25, 50 y 75 (interpolados, como PERCENTIL.INC) de todas las semanas-dueño
  guardadas de ese tipo de semanas CERRADAS (nunca las provisionales), en el sentido bueno, redondeados a números legibles (10-100 entero; 1-10 un decimal; < 1 dos; ≥ 100 dos cifras
  significativas). Hacen falta 8.
- `PUT api/Calidad/Tablero/Umbrales` {Kpi, TipoDueno, CortePoorFair, CorteFairGood, CorteGoodFantastic, VigenteDesde?} (Dirección/Informática) →
  UmbralesDTO. Cortes en orden según el sentido (iguales valen). Sin VigenteDesde: el PRIMERO de un KPI y tipo vale desde siempre (03/01/2000: da nota
  al histórico); un cambio, desde el lunes de esta semana; un VigenteDesde pasado con umbrales ya aprobados, 400. El mismo VigenteDesde dos veces
  cambia esa fila. Rastro en Modificaciones (Tabla «CalidadKpiUmbrales», Anterior/Nuevo en JSON) en la misma transacción; Usuario = el del token
  (`UsuarioAuditoriaHelper`).

#### Mediana del resto en la evolución (03/12/26)
Carlos quiere comparar en el gráfico de evolución de Nesto la línea de cada persona con la de sus compañeros. Decidido: la MEDIANA del resto
(robusta ante un valor disparatado), no la media. Contrato aditivo en `GET api/Calidad/Tablero/{kpi}/Semanas`: cada semana, en `Semanas`
(`SemanaKpiDTO`) y en `Provisionales` (`SemanaProvisionalDTO`), lleva `MedianaResto` (decimal?) y `DuenosResto` (int).
- LA REGLA (`ReglaMedianaResto`, pura): «los demás» = filas de `dbo.CalidadKpiSemanas` de ese Kpi, ese TipoDueno y esa semana, con Valor, de un
  tipo que siga siendo del KPI (`FilasKpi.EsDeSuTipo`) y que no son del dueño pedido (Trim y sin distinguir mayúsculas; dueño null = todos).
  Mediana clásica (par: media de los dos centrales), sin redondear (redondea quien pinta).
- Con menos de 2 «demás» (`MINIMO_DUENOS_RESTO`): `MedianaResto` null y `DuenosResto` el número real (0 o 1). Con uno solo, la «mediana» sería el
  dato exacto de un compañero, y cada persona solo ve lo suyo. No se devuelve nada que identifique a los demás.
- Provisionales: el job las guarda para TODOS los dueños, así que llevan la misma regla con sus valores provisionales.
- Rendimiento: ninguna consulta nueva. `Evolucion` hace UNA lectura de todos los dueños del KPI y el tipo en el rango
  (`LeerSemanas(kpi, tipo, null, …)`) y separa en memoria las filas del dueño (antes leía solo las suyas).
- Permisos sin cambios (el controlador ya decide de quién se puede ver la evolución). `Mios` y el tablero de Dirección no la llevan.

#### Cobertura de cartera (Carlos 16/12/26)
- **Desde el 23/12/26 la cartera son las fichas en estado 0, 9 y 6** (Carlos: «hay que tener en cuenta las fichas de estado 0, 9 y 6»;
  6 = Distribuidor): `ReglaCoberturaCartera.ESTADO_CLIENTE_DISTRIBUIDOR` y `@estadoDistribuidor` en `SQL_CARTERA`, UN sitio para el KPI,
  el correo de rapports y «Fichas sin contactar». Donde abajo dice «estado 0 o 9», léase «0, 9 o 6». Las semanas ya guardadas del KPI no
  se rehacen (solo las 2 últimas). Los vendedores de baja siguen sin salir aunque tengan fichas vivas (AGR, 887): se deja como está.
Para los jefes de ventas: ver si una zona está sobredimensionada (cuántos clientes distintos de su cartera ha contactado cada vendedor en el
último mes). Sale en dos sitios con LA MISMA regla y EL MISMO lector: el correo diario de rapports (`api/SeguimientosClientes/Resumen`) y el KPI
`CoberturaCartera` del tablero. Código: `Infraestructure/Rapports/CoberturaCartera.cs` (`ReglaCoberturaCartera` pura, `LectorCoberturaCarteraSql`
con `SQL_COBERTURA_CARTERA`) y `Infraestructure/Calidad/Tablero/KpiCoberturaCartera.cs`.
- Cartera de V = filas de `Clientes` (ficha = cliente + contacto, la clave) con Empresa 1, Vendedor = V y Estado 0 (calle) o 9 (teléfono).
  MÁS, desde el 17/12/26 (Carlos: Israel salía «0 de 1»), las que lleva por grupo de producto (`VendedoresClienteGrupoProducto`, peluquería) con
  el Estado DE ESA FILA 0 o 9 y la ficha sin anular (Estado ≥ 0), aunque la ficha sea de otro vendedor o esté en otro estado: cada estado vale
  para su asignación, como en `RepositorioCarteraContactoSql`. Una ficha por los dos sitios cuenta una vez. Del 17/11 al 16/12: IF 0 de 1 → 109 de
  151; PA 333 → 421 fichas, MPP 779 → 821, LHY 767 → 773; aparece PI (47, todas de peluquería).
- Contactadas = de ESA cartera, las fichas con algún `SeguimientoCliente` de la empresa 1, Estado 0 (vigente: el 1, «no contactado», no cuenta),
  Vendedor = V y Fecha en la ventana. Los rapports a fichas de otro vendedor o de otro estado NO cuentan; dos contactos del mismo cliente son dos fichas.
- Ventana: un mes natural exacto que acaba en D incluido, [D.AddMonths(-1).AddDays(1), D + 1): D = 15/12 → del 16/11 al 15/12; D = 31/03 → del
  01/03 (AddMonths(-1) da el 28/02). Sin laborables, viernes ni festivos.
- Vendedores: todos los que tienen cartera y ficha en `Vendedores` con Estado ≥ 0 (de cualquier estado), MENOS el general (NV). También los de 0
  contactadas: es justo lo que interesa ver.
- Texto: «158 de 196 (81 %)», porcentaje entero AwayFromZero; sin cartera, sin dato.
- UNA consulta agrupada por vendedor, NOLOCK y parámetros (medida «y1» en `MedirConsultas`). Valores reales del 16/11 al 15/12/26 para cordura: MRM
  125 de 145, JE 158 de 196, DV 0 de 274, PA 71 de 334 (9 en estado 0 + 325 en estado 9), LHY 187 de 780.
- **La cartera es la de HOY: no hay histórico.** Por eso en el tablero solo se rehacen siempre las 2 últimas semanas cerradas (por los rapports que
  se meten tarde) y no 8; las que falten por guardar se calculan una vez, y `Recalcular` tampoco pisa las viejas ya guardadas. Una semana calculada
  más de 2 semanas (14 días) después de su domingo lo dice en el Detalle: «…, con la cartera del dd/MM».
- Tablero: D = el último día del periodo (el domingo; en curso, hoy): la ventana es el mes que acaba ahí, no la semana. Dueño Vendedor solo (lo ve
  cada vendedor en `Mios`), sin maduración (hay valor en curso). Nace SIN umbrales (sin nota; el correo semanal lo enseña «sin umbral»).
- Correo diario de rapports: una columna más, la última, «Cobertura de cartera» (vacía en las filas sin vendedor o sin cartera), una línea bajo la
  tabla («Cobertura de cartera: clientes suyos distintos con los que ha hablado en el último mes (del 16/11 al 15/12), de los que lleva.») y, en
  «Sin ningún rapport este día», la suya entre lo que se dice («David (DV): 0 de 274 (0 %)»). Se lee UNA vez por petición aunque salgan varios
  correos (Lazy en `GetResumenSeguimientosClientes`); si falla, el correo sale igual sin la columna y el fallo va a ELMAH («[Cobertura de cartera]»).
  A la IA no se le pasa.
- **Nota y color en el correo de rapports** (16/12/26): con umbrales aprobados de `CoberturaCartera`/Vendedor, la celda y lo de «Sin ningún rapport»
  llevan la nota escrita y su color («158 de 196 (81 %) · Regular», «David (DV): 0 de 274 (0 %) · Mal») y, bajo la tabla, «Notas de la cobertura:
  Mal por debajo del 75 %, Regular del 75 al 85 %, …». La nota sale de LA regla (`ReglaNotaKpi.Nota`, `ReglaCoberturaCartera.Nota`) con el
  umbral VIGENTE la semana de la fecha (`ReglaCoberturaCartera.UmbralesVigentes`) y el MISMO valor que el KPI (`PorcentajeKpi` =
  `SemanaKpi.Porcentaje`, un decimal: 846 de 1.000 es «85 %» en el texto pero 84,6 → Regular). Los umbrales se leen con EL repositorio del
  tablero (`RepositorioTableroSql.LeerUmbrales`), UNA vez por petición y solo si hay cobertura (Lazy; `LeerUmbralesCoberturaParaCorreo`). Sin
  umbrales, sin la tabla (SqlException 208, en silencio) o si la lectura falla (ELMAH «[Cobertura de cartera]»): el correo sale como antes, sin
  nota ni color. **No hay umbrales sembrados**: se aprueban por `PUT api/Calidad/Tablero/Umbrales` tras publicar, `{"Kpi":"CoberturaCartera",
  "TipoDueno":"Vendedor","CortePoorFair":75,"CorteFairGood":85,"CorteGoodFantastic":95}` (Mal < 75, Regular 75-85, Bien 85-95, Excelente ≥ 95;
  el primero vale «desde siempre», así que también da nota al histórico del tablero). Test con los bordes 74,9 / 75 / 84,9 / 85 / 94,9 / 95.

#### Cómo se aprueban los umbrales
1. Lanzar el script. 2. `POST …/Recalcular?semanas=26` (se programa para la noche). 3. `GET …/Umbrales/Propuesta?kpi=X` y mirar la distribución.
4. Carlos aprueba (o ajusta) con `PUT …/Umbrales`, uno por KPI y tipo de dueño. Hasta entonces, el KPI se enseña sin nota.

### Correo semanal de calidad (27/11/26)
Carlos: «de momento, un correo automático cada lunes, SOLO A MÍ (no a Dirección), con el resumen. Y lo comentaremos en cada sesión de todos modos.»
Código: `Infraestructure/Calidad/ResumenSemanal/` (LA REGLA pura `ReglaCorreoResumenSemanal.Componer(DatosResumenSemanal)` → `CorreoResumenSemanal`
con todos los textos; el pintor puro `PintorCorreoResumenSemanal.Pintar`; `ServicioCorreoResumenSemanal` lee, manda y apunta; job
`CorreoResumenSemanalJobsService`). Controlador `CalidadResumenSemanalController`.

- **Destinatario**: UNA dirección en ParametrosUsuario empresa 1, «(defecto)», `Calidad.CorreoResumenSemanal` (`LeerParametroSinDefecto`: leerla no crea
  fila). Sin fila, vacía, con coma/punto y coma (una lista no vale) o mal escrita → NO se manda nada y ELMAH una sola vez por arranque. Ninguna
  dirección a fuego (el remitente es el de siempre, nesto@). `Scripts/Issue914r_CalidadCorreoResumen.sql` crea la fila VACÍA (idempotente; no la pisa).
- **Job** `calidad-correo-resumen-semanal`: los LUNES a las 7:30 de Madrid, cola «indicadores» (después del tablero de las 4:20). La semana = la de lunes
  a domingo anterior (`ReglaCorreoResumenSemanal.SemanaCerrada`). Si el tablero aún no tiene ESA semana (ningún KPI sin maduración con filas: su job se
  fue a las 21:00 por ir la cola con retraso; la pérdida desconocida siempre guarda los tres almacenes), no manda y se reprograma UNA vez para las 23:00
  (`Reintentar`, que manda con lo que haya).
- **No calcula nada pesado**: el tablero, de `dbo.CalidadKpiSemanas`/`CalidadKpiUmbrales` (las semanas de la tira y la tendencia de todos los KPI, una
  lectura); Almacén, `ServicioCalidadAlmacen.Resumen` de la semana cerrada (con su caché, como el endpoint); encuestas, lo guardado en sombra
  (`ServicioEncuestas.SombraEntre`, la semana; `DiasProcesados` nuevo en el DTO) y el interruptor. Cada parte por su lado: si falla o falta su tabla,
  su sección dice «No disponible: …» (y ELMAH si es un fallo) y el resto del correo sale igual.
- **Idempotente por semana**: el envío se apunta en `dbo.Modificaciones` (Tabla `CalidadCorreoResumenSemanal`, Anterior «Semana yyyy-MM-dd», Nuevo
  {Destinatario, Asunto}, Usuario = el sistema o quien lo pidió); antes de mandar se mira esa fila (Fecha ≥ el lunes siguiente). Ya mandada → no se manda.
  Si no se puede mirar, NO se manda (mejor uno de menos que dos). Se apunta DESPUÉS de que el SMTP lo acepte (si no lo acepta, no se apunta).
- **Contenido** (HTML sobrio, ≤ 640 px, estilos en línea, de usted): asunto «Calidad: semana del 23 al 29/11/2026»; «Lo que más ha cambiado» (hasta 5:
  los KPI/dueños cuya última semana cerrada se separa más, en proporción, de la media de sus 4 anteriores con valor, con `ReglaNotaKpi.Tendencia`
  y `Mejora`; media 0 va delante; «Pérdida desconocida en Alcobendas: 312 € (FAIR), sube respecto a las 4 semanas anteriores (180 €), a peor.»);
  Tablero (por KPI con fuente, la semana si ya está cerrada para él o, si madura, «La semana del … estará el …» y la última cerrada, y DEBAJO
  (30/11/26) una línea por semana provisional posterior: «Semana del 23/11, provisional (puede cambiar hasta el 21/12): Toda la empresa 82,0 % ·
  Vendedor JE 75,0 %.» con el aviso del KPI, sin nota; tabla, tira y cambios solo con semanas cerradas y tipos de dueño del KPI; tabla dueño,
  valor, nota o «sin umbral», y tira de las 8 últimas: P/F/G/★, «·» con valor sin nota, «–» sin dato; sin fuente, «Todavía no disponible»; sin
  filas, «no está calculada»); Almacén (los dos oficiales por preparador y el total, «sin evaluar» o «2,5 % (1 de 40)», con la nota de los N días de
  reclamación, pickings en papel, líneas sin preparador, etiquetas con packing incompleto y el Aviso); Encuestas en sombra (cuántas se habrían
  mandado, de cuántas candidatas y en cuántos días procesados, el tope, por tema y por canal; apagado, lo dice); Pendiente de usted (KPI y tipos sin
  umbrales con la ruta de la propuesta, scripts que faltan del tablero, de las encuestas y los `SinRastro` de Almacén que piden un script, y el
  interruptor `Calidad.EncuestasSombra` apagado); pie con las rutas de la API de cada cifra y que es solo para él.
- **Probarlo**: `POST api/Calidad/ResumenSemanal/Enviar?semana=&ensayo=true` (Dirección/Informática, 403 de usted). Sin `semana`, la última cerrada;
  una semana sin acabar o de hace más de 104 semanas → 400. `ensayo=true` (por defecto) NO manda ni apunta: devuelve {Semana, Ensayo, Enviado, Estado,
  Destinatario, YaEnviadoEl, Asunto, Html, Mensaje} (dice a quién saldría y si ya se mandó). `ensayo=false` lo manda SOLO al configurado (la petición no
  admite otro): 200 Enviado; 409 si ya se mandó esa semana o no hay destinatario; 503 si no se puede comprobar o el SMTP no lo acepta. Es el mismo camino
  que el job (sin el aplazamiento).

## Notas en español y KPI de códigos de barras (09/12/26)
- **Notas en español** (Carlos 09/12/26): de cara al usuario las notas son **Mal, Regular, Bien, Excelente**. Los valores internos NO cambian:
  `NotaKpi` (POOR…FANTASTIC), las columnas `CortePoorFair`/`CorteFairGood`/`CorteGoodFantastic` y el cuerpo del PUT de umbrales siguen igual, y
  `Nota`/`NotaProvisional` siguen viajando con la clave (Nesto elige el color con ella). Contrato ADITIVO: `NotaTexto` en `NotaSemanaDTO`,
  `SemanaKpiDTO` y `ValorTableroDTO`; `NotaProvisionalTexto` en `SemanaProvisionalDTO`, `ValorEnCursoDTO` y `ValorTableroDTO`; `Mal`/`Regular`/
  `Bien`/`Excelente` en `DistribucionNotasDTO` (además de POOR…). Todo sale de `ReglaNotaKpi.Texto`. Los 400 de los cortes: «Mal/Regular ≤
  Regular/Bien ≤ Bien/Excelente» (≥ con «menos es mejor»). Correo semanal: la nota en español y la tira **«M R B ★»** con su leyenda (los colores,
  desde el 16/12/26, los de «Colores de las notas»).
  Nesto traduce la clave en local (`ReglasTableroKpi.TextoDeNota`): funciona con cualquier versión de la API.
- **Umbrales aprobados por Carlos el 09/12/26** (se guardan por `PUT api/Calidad/Tablero/Umbrales` tras publicar; cortes Mal/Regular, Regular/Bien,
  Bien/Excelente): Pedido perfecto 75 / 85 / 95 (Empresa y Vendedor); Entregas incompletas 3 / 2 / 0,5 (Empresa y Vendedor); Pérdida desconocida
  300 / 100 / 30; Diferencias de inventario 500 / 150 / 50; Diferencias de reposición 100 / 10 / 0 (Almacén). Sin nota a propósito: Bultos de menos
  del reparto, Reenviado sin coste y los tres de códigos de barras.
- **KPI de códigos de barras** (Carlos 09/12/26: «motivar a quien usa Ariadna a poner los códigos que faltan —unos 2.400 productos sin código— sin que
  los metan sin control»). `Tablero/KpisCodigosBarras.cs`; fuente `FuentesKpiSql.CodigosBarrasAnadidos` (una consulta con NOLOCK a
  `dbo.ProductosCodigosBarras`, `Origen = 'Almacen'`, Fecha en la semana). Dueños: **Preparador** (el usuario de Ariadna, sin dominio y en mayúsculas,
  `ReglaCodigosBarrasKpi.Persona`; lo ve en «Mios» quien es de Almacén o Tiendas) y **Empresa**. Sin script: Preparador ya estaba en los CHECK.
  Se excluyen los usuarios del sistema (`USUARIOS_SISTEMA`: NestoAPI#605, sa, RDS2016$, Sync stocks nocturno…; y cualquier cuenta de máquina `…$`,
  con `#` o «Sync …»). Interno = `CodigoBarrasInterno.EsInterno` (EAN-13 del 29); el resto, de fabricante.
  - `CodigosBarrasFabricante` y `CodigosBarrasInternos` (Unidades, más es mejor, sin maduración: valor en curso): añadidos esa semana que SIGUEN
    ACTIVOS y son válidos. Dos KPI y no uno con desglose porque el tablero guarda UN valor por KPI y dueño, y cada cifra necesita su tendencia, su
    mediana del resto y sus umbrales; el Detalle de cada uno dice cuántos hubo del otro y cuántos ya no cuentan. El job recalcula las 8 últimas
    semanas: un código que se da de baja después deja de contar.
  - `CodigosBarrasProblemas` (Porcentaje, menos es mejor, **madura 28 días**: un código mal puesto se descubre al leerlo en pickings y
    recepciones): de lo añadido esa semana, cuántos están de baja o cambiados (Activo = 0: «Dar de baja» o el cambio del código de la ficha, que da
    de baja el anterior por el trigger) o no son válidos (`ValidadorGtin.MotivoNoValido`, la regla del informe semanal «informe-codigos-barras»:
    dígito de control, longitud, letras). Los **compartidos** con otro producto NO cuentan. Como el pedido perfecto, una baja después de cerrar
    puede mover una semana mientras esté entre las 8 que recalcula el job. Lo que borra la limpieza de #776 (`Issue776_LimpiarCodigosBarras.ps1`)
    desaparece y no cuenta.
  - **«Dar de baja» ya no pisa Usuario y Fecha** (09/12/26): antes ponía a quien daba de baja, y el problema se le imputaba a él. Ahora la fila
    conserva el alta y la baja va a `dbo.Modificaciones` (Tabla `CodigoBarrasBaja`: Anterior = el alta, Nuevo = `DadoDeBajaPor` y Fecha, mismo
    SaveChanges; `IRepositorioCodigosBarras.ApuntarBaja`). Por eso las filas de baja con Fecha anterior al 09/12/26 (`CORTE_BAJAS_CON_AUTOR`) no
    cuentan para nadie (no se sabe quién las añadió). Volver a activar un código sí lo pone a nombre de quien lo reactiva (es un alta).
- **«Lectura de producto equivocado», HECHA (Carlos 09/12/26, tercera causa de `CodigosBarrasProblemas`, no un KPI nuevo)**. La misma consulta
  `FuentesKpiSql.SQL_CODIGOS_BARRAS_ANADIDOS` lleva, por código, `LecturasEnOtroProducto`: filas de `dbo.LecturasNoCasadasAlmacen` (OUTER APPLY con
  NOLOCK por `IX_LecturasNoCasadasAlmacen_Codigo`) con el mismo Empresa y Codigo, `ProductoLeido` = el producto del código, `ProductoEsperado` con
  valor y distinto, y `FechaLectura` ≥ el alta. Tabla opcional (`IF OBJECT_ID … IS NULL` en el mismo lote: sin ella, 0 y todo como antes).
  - **Qué es «confirmada»**: al mirar el código, la única confirmación que deja rastro es que ese código se DIO DE BAJA o se cambió (Activo = 0). El
    «aviso de Compras» de la propuesta (el del código parecido, sugerencia 822) es una campana sin rastro consultable y acaba igual en una baja; y
    «se añadió después al producto esperado» es exactamente cómo se crea un código COMPARTIDO legítimo, que Carlos dejó fuera. Por prudencia:
    confirmada = lectura en otro producto + baja. Estado nuevo `EstadoCodigoBarrasKpi.LeidoEnOtroProducto` (baja con lecturas, alta ≥ 09/12/26),
    que tiene prioridad sobre `DadoDeBaja`: un código es UN problema como mucho (`ReglaCodigosBarrasKpi.EsProblema`). Consecuencia: el PORCENTAJE no
    cambia respecto a contar las bajas; lo que cambia es que el Detalle dice POR QUÉ («N leídos como el producto que no era y quitados, …»).
  - Leído en otro producto y TODAVÍA activo (`LeidoEnOtroProductoSinConfirmar`): NO cuenta (lo normal es que el mozo cogiera el producto que no
    era: entonces el código está bien). Sale en el Detalle («Otros N se han leído como el producto que no era pero siguen activos: no cuentan
    mientras no se confirme»), para que Compras o Almacén lo miren. Si algún día se quiere contar sin baja, haría falta la señal explícita de abajo.
  - Mismos dueños (Preparador = quien AÑADIÓ el código, y Empresa), misma maduración (28 días), sin umbrales.
- **Propuesta original (09/12/26, ya implementada arriba con la confirmación por baja)**: la API ya se entera. Desde Ariadna#43, cuando lo leído
  casa con otro producto de la lista («No coincide: ha leído X y toca Y») o con ninguno, Ariadna llama en segundo plano a
  `POST api/Almacen/Lecturas/NoCasadas` (`LecturasAlmacenController`, `LecturasAlmacen.cs`) → `dbo.LecturasNoCasadasAlmacen` con Codigo leído,
  ProductoEsperado, ProductoLeido, Pantalla, origen, Usuario y fecha (recorrido, packing, enviar reposición, recibir, ubicar); ya se usa como
  indicador `LecturaNoCasada` de Almacén por preparador. Lo que falta es imputárselo a QUIEN AÑADIÓ el código: con `ProductoLeido` + `Codigo`
  se busca la fila de `ProductosCodigosBarras` (Producto = ProductoLeido, Codigo) y su Usuario (desde el 09/12/26, también si se dio de baja).
  Propuesta: un cuarto KPI `CodigosBarrasLeidosEquivocados` (o sumarlo como tercera causa de `CodigosBarrasProblemas`) que cuente los códigos
  añadidos que tienen alguna lectura no casada en la que ProductoLeido ≠ ProductoEsperado y que después se confirma como error (el mismo código
  dado de baja o con aviso de Compras), para no castigar el caso normal de un mozo que coge el producto que no era (ahí el código está bien). Sin
  cambiar Ariadna; si se quiere más precisión, que Ariadna mande el Id de la fila casada o que la pantalla pregunte «¿el código está mal?» y lo
  mande como señal nueva (`TiposEventoCalidad.CodigoBarrasEquivocado`). Límite: el apunte de Ariadna no tiene cola (sin red, se pierde).

## Colores de las notas (16/12/26)
Carlos: «asignar un color a cada una de las cuatro notas y mostrarlo siempre en su color: el correo de cobertura, el tablero de calidad y todos los
sitios donde nos refiramos a las cuatro notas. La mejor verde y la peor roja.» Decidido: **Mal = rojo, Regular = naranja, Bien = azul, Excelente =
verde**; el **gris**, solo para «sin nota», «sin umbral» y lo provisional (antes Bien era verde y Excelente azul, y en Nesto Regular amarillo).
Se irán ajustando con datos.
- **UNA fuente**: `Infraestructure/Calidad/Tablero/ColoresNotaKpi.cs` (nadie más en la API escribe esos hex). Dos juegos por nota: intenso (marcas
  con letra blanca, botones, puntos del gráfico) y suave (fondo claro + texto oscuro, celdas y etiquetas):

  | Nota | Intenso | Fondo suave | Texto suave |
  |---|---|---|---|
  | Mal | #C62828 | #F8D7DA | #842029 |
  | Regular | #BF5000 | #FFE5D0 | #7A3E00 |
  | Bien | #1565C0 | #CFE2FF | #084298 |
  | Excelente | #2E7D32 | #D1E7DD | #0F5132 |
  | Sin nota | #757575 | #EEEEEE | #616161 |

  Contraste AA (4,5:1) comprobado en `ColoresNotaKpiTests` (blanco sobre intenso, texto sobre suave). El naranja de partida #C75300 daba 4,5009
  (justo el límite): se oscureció a #BF5000 (4,8). **El color nunca va solo**: siempre con el texto o la letra de la nota.
- **Dónde sale**: correo semanal de calidad (`PintorCorreoResumenSemanal`: la tira con las letras en su color intenso, el valor y la columna Nota
  en su suave con `bgcolor`, la leyenda con las propias marcas y la nota que nombra «Lo que más ha cambiado», `CorreoResumenSemanal.NotasCambios`
  y `FilaKpiCorreo.NotaClave` aditivos); correo diario de rapports (la cobertura de cartera, ver «Cobertura de cartera»); encuestas (los cuatro
  botones del correo con su intenso y letra blanca, sin repintarlos en oscuro; en la página /encuesta los botones igual, la elegida con «✓» y un
  anillo, y la nota contestada en el texto en su suave: con fondo propio, se leen igual en claro y en oscuro); Nesto (tablero de KPI y gráfico de
  evolución, su copia `ColoresNotaKpi` en Modulos/Cajas con los mismos valores). Los DTO del tablero siguen mandando la clave (`Nota`) y el texto;
  el color lo pone quien pinta.
- Sitios revisados que NO enseñan las notas en color: `GET api/Calidad/Encuestas/Resultados` (recuentos Mal/Regular/Bien/Excelente en JSON, sin
  pantalla) y los DTO del tablero (`NotaTexto`): sin HTML que pintar.

## Envíos repuestos por pérdida de la agencia (17/12/26)

Carlos: medir por agencia cuántos envíos pierde (en % de los tramitados) y cuánto nos cuesta reponerlos (las agencias no pagan nunca).
Código: `Infraestructure/Calidad/Tablero/KpisEnviosRepuestos.cs` (`ReglaEnviosRepuestos` pura, `KpiEnviosRepuestos`, `KpiCosteEnviosRepuestos`,
`ReglaKpiCoste`) y la fuente `FuentesKpiSql.EnviosAgencias` (UNA consulta, `SQL_ENVIOS_AGENCIAS`).
- Dueño nuevo `Agencia` (`TipoDuenoKpi.Agencia`, el número de AgenciasTransporte) y la empresa. Nadie es «dueño» de una agencia: solo se ven en la
  vista de Dirección (`GET api/Calidad/Tablero`) y en la evolución con `dueno=` (Dirección e Informática).
- Fecha = la del ENVÍO, no la del registro. Madura 28 días (un envío se da por perdido semanas después) y se rehacen siempre las 8 últimas
  semanas cerradas (lo que se da por perdido tarde entra al recalcular). Sin umbrales: los decide Carlos.
- Los euros (`CosteEnviosRepuestos`) los ven solo Dirección, Informática y Compras: LA MISMA regla que el coste de los perdidos
  (`ReglasEnvioPerdido.VeCoste`, por `ReglaKpiCoste.PuedeVer`). `Mios` y el tablero los quitan a los demás y `{kpi}/Semanas` da 403
  (`MENSAJE_SIN_PERMISO_COSTE`). El correo semanal NO lo lleva (`ReglaKpiCoste.SinCoste`: va a una dirección y no se sabe quién lo lee);
  el % sí («Agencia 1»).
- CHECK del tipo de dueño: `Scripts/CalidadTablero_TipoDuenoAgencia.sql` (como sa, idempotente, «ya aplicado» si ya nombra Agencia; SIN LANZAR).
  Sin él, las filas de tipo Agencia no se guardan y la de la empresa sí; `RepositorioTableroSql` deja fuera solo los tipos nuevos de la semana que
  choca (`ReglaTiposDuenoGuardables.NuevosEn`/`Sin`), así que un CHECK sin Agencia no le quita las filas del repartidor a otro KPI; un aviso en
  ELMAH por proceso y tipo con su script.
- `GET api/Calidad/Agencias?desde=&hasta=` (fechas del envío, incluidas; sin ellas, 90 días; como mucho 731) → [{Agencia, NombreAgencia, Envios,
  Repuestos, PorcentajeRepuestos, Coste (null salvo VeCoste), Recuperados}], la misma fuente que los KPI. Clientes de la tienda 403; sin
  Scripts/EnviosAgenciaPerdidos.sql, 503.
- Tests: `KpisEnviosRepuestosTests`.

## Errores del reparto y a quién se imputan (#914, 23/12/26)
Lo que quedó pendiente el 04/12/26 del «KPI del reparto por repartidor». Código: `Infraestructure/Calidad/Tablero/KpiErroresReparto.cs`
(`ReglaErroresReparto`, pura, y el KPI) y `LectorErroresRepartoSql.cs`; la fuente es `IFuentesKpi.ErroresReparto`. Sin tablas ni scripts nuevos.
- **KPI `ErroresReparto`** («Errores del reparto»): repartidor (normalizado con `ReglaRepartidorReparto`) y empresa («1»); unidades, menos es
  mejor; **sin umbrales** (los aprueba Carlos); madura 14 días (`DIAS_REGULARIZACION`) y se rehacen las 8 últimas semanas cerradas. Valor =
  suma de los errores imputados. Quien ha repartido en la semana (ha cargado, recogido o entregado algún bulto) sale con 0 si no tiene
  ninguno; sin nada de reparto en la semana, ninguna fila. No cuenta El Edén.
- **Qué es un error y de quién** (decisiones de Carlos, 04/12/26 y 23/12/26):

| Hecho | A quién | De dónde sale |
|---|---|---|
| `BultoSinDescargar`: un bulto se carga cuando constaba en la furgoneta de otro **desde un día anterior** | **Al otro**, el que no lo descargó. Nunca al que carga («Al que está cargando no se le puede imputar error alguno, es el otro el que no descargó») | `RepartoBultosMovimientos`: un «Cargado» cuyo movimiento anterior del mismo código es «Cargado» o «Recogido» de otra persona. Por la fecha en que lo carga el segundo |
| `CobroRepetidoRegularizado`: se cobra dos veces la misma deuda y luego se deshace el asiento o se regulariza en su caja | Al repartidor que confirmó el segundo cobro | Señal `CobroRepetidoConfirmado` con Motivo `COBRO_REPETIDO`, su caja en `Modificaciones` («CobroReparto») y los apuntes de esa caja en `Contabilidad` (empresas 1 y 3). Deshecho = el asiento ya no tiene apuntes en la caja; regularizado = otro asiento posterior, hasta 14 días, saca de la misma caja EXACTAMENTE lo cobrado y no es el cierre (`TRASP_CAJA`) |
| `JornadaConBultos` (23/12/26): termina la jornada con bultos encima | Al que la termina | `RepartoJornadas`: una por repartidor y día, la ÚLTIMA (si descarga y vuelve a terminar con 0, no cuenta) |
| `RecogidaSinMarcar` (23/12/26): no pulsó «Recogido» y se cerró al descargar el NR | Al que la recogió | Señal del mismo nombre, solo si su Detalle trae `Recogido` (la lectura). Sin ella la señal lleva a quien DESCARGÓ: informativo, sin repartidor |
| `EntregaDesdeOficina` (23/12/26): la oficina tuvo que «Dar por entregado» | Al último que llevó sus bultos | Señal `EntregaRepartoDesdeOficina`, `Repartidor` del Detalle. Si no se leyó ningún bulto (caso 251511), no consta: informativo, sin repartidor |

- **Informativo: no se imputa a nadie ni suma** (sale en el repartidor que hizo la entrega o el cobro, con `Imputado` null): cobro de más
  (`CobroDeMas`, decidido: no es un error); `CambioDeReparto` (el bulto cambia de furgoneta el MISMO día, decidido el 23/12/26: no es un
  error; `MismoDia` true); cobro repetido sin regularizar o que no se puede comprobar (`CobroRepetido`); `CobroTodoACuenta` (aunque se
  regularice) y `BultoDeMenos` (con su situación: lo llevaba otro, volvió al almacén, no se cargó, no se leyó).
- **La sección**: `GET api/Calidad/Reparto/Errores?desde=&hasta=` (incluidos; 28 días por defecto, 92 como mucho): `{Desde, Hasta, Errores,
  Repartidores: [{Repartidor, Errores, Informativos, Hechos: [{Fecha, Tipo, EsError, Imputado, Repartidor, Documento, Pedido, Cliente, Importe,
  MismoDia, Texto}]}], SinRepartidor}`. Dirección, Informática y, desde el 23/12/26, el grupo Almacén, los de todos (OJO: los repartidores
  son del grupo Almacén, así que también se ven entre ellos; no hay grupo de reparto); los demás, solo lo suyo (vacío si no reparten); clientes de la
  tienda 403; sin las tablas, 503. El KPI sale solo en `api/Calidad/Tablero` y en el correo semanal, como los demás.
- **Límites**: que deshacer un asiento quita sus apuntes de `Contabilidad` se supone (es de Nesto viejo, `prdDeshacerAsiento`; sin comprobar en
  la BD). Un cobro repartido entre las empresas 1 y 3 y regularizado en dos asientos no se reconoce, y un gasto del mismo importe exacto en
  esos 14 días contaría como regularización. El job de las 22:00 no guarda a quién avisó: no se puede contar.
- Un mismo bulto puede dar dos errores: la jornada que termina con él encima y, si otro día lo carga otro, `BultoSinDescargar`.
- **Sin decidir (Carlos)**: a quién se imputa cada caso de bulto de menos; si el «todo a cuenta» regularizado es un error; los 14 días; y qué
  más medir del reparto (km, paradas, reembolsos) y con qué sentido.
- Consultas SIN MEDIR: están en la medición nocturna (`MedicionConsultas`, «y2»). Las cajas solo se leen si hay algún cobro repetido en el periodo.
- Tests: `KpiErroresRepartoTests`.

## Errores del reparto: quien reparte ve solo los suyos aunque sea de Almacén (Carlos 28/12/26)
- Andrey está en Almacén y en reparto; Miguel, en reparto y servicio técnico. En `GET api/Calidad/Reparto/Errores`, Dirección e Informática
  ven a todos; Almacén también, salvo quien ha repartido en el periodo pedido (`ReglaErroresReparto.HaRepartido`: sale entre los
  repartidores de la lectura), que ve solo los suyos y sin la lista «sin repartidor». Sin grupo ni parámetro nuevo.
- Límite conocido: quien es de Almacén y pide un periodo en el que no repartió ve a todos.
- Test: `KpiErroresRepartoTests.Endpoint_DeAlmacenQueAdemasReparte_SoloVeLosSuyos`.
