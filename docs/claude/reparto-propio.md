# Reparto propio (agencia 14)

Documentación de NestoAPI para Claude, por temas (el índice está en `CLAUDE.md`). Furgoneta y bultos, paradas, recogidas, notas de cobro, envíos internos, fin de ruta, día de reparto.
Lo nuevo de este tema se apunta aquí, en su sección o en una nueva; en `CLAUDE.md` solo se toca su línea del índice.

### Furgoneta bulto a bulto (NestoAPI#772, 31/10/26)
- Cada bulto del reparto propio (`RP{envío}-{N}`, `NR{pedido}-{N}`, `R{traspaso}-{N}`) tiene su historia en `RepartoBultosMovimientos`
  (`Scripts/Issue772_FurgonetaBultos.sql`): Cargado, Recogido, Entregado, Descargado (Origen Repartidor/Almacen). «Lo que lleva encima»
  = último movimiento (por FechaHora del aparato e Id) Cargado o Recogido suyo (`NucleoFurgoneta`). `Cargar` sigue escribiendo en
  `EnviosAgenciaCargaBultos`/`RepartoParadasReposicionBultos` y además su Cargado con la MISMA clave (las NR no: el bulto no existe hasta recogerlo).
- `GET api/RepartoPropio/Furgoneta`, `POST Recoger`, `POST Descargar`, `POST Jornada/Terminar` (`ServicioRepartoPropio.Furgoneta.cs`);
  `BultosEntregados` en Entregar (opcional; sin leer, salen los de la parada que llevaba; obligatorio con `RepartoEscaneoEntregaObligatorio`="1" en «(defecto)»).
- Recoger el ÚLTIMO bulto R de una reposición de tienda → `MarcarRecogida` (como `POST Reposiciones/Recogida`) y `haCambiado` al grupo
  `Reposiciones:{tienda}` del AlmacenHub (Nesto, Enviar reposición). `GET Reposiciones/Puntual/Estado` trae BultosRecogidos/BultosTotal/RepartidorRecogida.
- **Leer en la lista un bulto que se recoge (incidencia 1793, 28/12/26)**: `GET Bulto/R…` de una reposición hacia Algete es 409 con `Codigo` `BULTO_SE_RECOGE` (no escribe nada) y Ariadna, en la lista, llama ella misma a `POST Recoger`: las validaciones siguen siendo solo las de Recoger. Si lo último del bulto es Descargado, 409 sin código, para que releerlo en Algete no lo vuelva a meter en la furgoneta. Es 409 y no 404 porque las Ariadna anteriores enseñan en cualquier 404 de esa lectura «Esa etiqueta no vale…» y solo en un 409 el mensaje de la API.
- Red de seguridad (`RedSeguridadFurgoneta`): recibir una REPO y el abono de una NR cierran lo que siga en una furgoneta. Job
  `furgoneta-sin-descargar` L-V 22:00 (campana a Almacén, Dirección y el repartidor). `GET api/Reposiciones/{traspaso}/Seguimiento`.
- **Sin etiqueta RP para recogidas y cobros (NestoAPI#847, 11/11/26)**: `ImprimirEtiqueta` y la reimpresión de `Tramitar` (la de Nesto)
  dan 409 con el motivo si el envío de la 14 es la parada de una nota de Recogida o de Cobro (`EtiquetaRepartoPropioDeNota`); sus
  bultos son NR{pedido}-{N}. Reimprimir la RP de una recogida dejó un bulto fantasma en la furgoneta. Si no se sabe el tipo, se imprime.
- **Entrega incompleta (NestoAPI#880 corte 1, 19/11/26)**: `EntregaIncompletaReparto.Evaluar` (pura, `FurgonetaBultos.cs`) clasifica cada bulto
  1..Bultos al entregar: Leido, EntregadoSinLeer (lo llevaba quien entrega), NoLeidoSeQueda (`EntregaRepartoDTO.SoloLeidos` = true con algún leído:
  NO se cierra, sigue en su furgoneta), NoSeCargo (sin carga vigente ni movimiento), VolvioAlAlmacen (Descargado), LoLlevaOtro. Si falta alguno y hay
  datos (algo cargado o leído; sin leer nada al cargar ni al entregar NO cuenta), el envío queda Entregado con DetalleEstado «Entregado (reparto propio):
  4 de 5 bultos. Falta RP…-5» (`PREFIJO_DETALLE`, `EsIncompleta`) + historia «Bultos» en la misma transacción; respuesta `BultosSinEntregar`,
  `BultosQueFaltan` {Codigo, Bulto, Situacion, Motivo}, `ResumenEntregaIncompleta` (también en el reintento); UN aviso tras el OK
  (`IAvisosEntregaIncompleta`: campana a Almacén + campana/push a quien hizo el pedido y su vendedor, tipo `EntregaIncompletaReparto`). El job de las
  22:00 no cierra los bultos de un envío incompleto. Ni recogidas, ni NC, ni reposiciones. `EntregaIncompleta` (+ `DetalleEntregaIncompleta`) en los
  DTO de envío: Nesto lo marca en Agencias › Tramitados («Incompleto», cabecera) y en la pestaña Entrega del pedido.
- **Bultos pendientes con cierre a mano (NestoAPI#880 corte 2, 26/11/26)**: cada bulto que FALTA en una entrega incompleta queda Pendiente en
  `dbo.RepartoBultosPendientes` (`Scripts/Issue880_RepartoBultosPendientes.sql`, fuera del EDMX, CHECK de Estado/Cierre/Situación y coherencia; sin él no se apunta
  nada y los endpoints dan 503), desde `CompletarEntregaIncompleta` (también en el reintento; único por Codigo; nunca rompe la entrega). Todo en `BultosPendientesReparto.cs`
  (LAS REGLAS `ReglasBultosPendientes`, `ServicioBultosPendientesReparto`, `RepositorioBultosPendientesSql`). `GET api/RepartoPropio/BultosPendientes?soloPendientes=true&empresa=
  &pedido=&envio=&dias=30` (`BultosPendientesRepartoController`; empleados y vendedores, 403 al cliente de la tienda; 500 como mucho) → [{Id, Empresa, EnvioId, Pedido, Cliente,
  Contacto, Nombre, Codigo, Bulto, Total, SituacionAlEntregar, MotivoFalta, Repartidor, FechaEntrega, Estado Pendiente|Cerrado, Cierre, MotivoCierre, UsuarioCierre, FechaCierre,
  DondeEsta (último movimiento de la furgoneta: «En la furgoneta de Miguel desde el 26/11 a las 9:42.», «En el almacén: lo descargó…»), Texto}]. `POST …/BultosPendientes/{id}/Cerrar`
  {Cierre EntregadoEnMano|Perdido|Abonado, Motivo 1..500} (Almacén, Dirección, Informática, `PermisosRepartoPropio.PuedeCerrarBultoPendiente`; 400/403/404/409 de usted): UPDATE
  condicionado a Pendiente + rastro `RepartoBultoPendienteCerrado` y, con EntregadoEnMano, el movimiento Entregado del bulto (Origen Almacen, «Entregado en mano: motivo», clave
  derivada del Id) en la MISMA transacción. Job `reparto-bultos-pendientes` L-V 9:00 Madrid (no en festivo de Algete): campana `BultosPendientesReparto` a Almacén. Seguimiento
  público: «Entregado parcialmente» (con «contacte con nosotros») mientras el envío esté Entregado incompleto y le quede algún Pendiente (`ReglasBultosPendientes.EntregaParcial`;
  si no se puede contar, se fía del DetalleEstado). Ni envíos internos (EI), ni recogidas, ni NC. Las entregas incompletas de antes del script no se apuntan.
- **Reembolso entero o autorizado (Carlos 19/11/26)**: en `Entregar` con Efectivo e `ImporteCobrado` < reembolso − 0,01 € hace falta la MISMA
  autorización que para no cobrar (Autorizada o Telefonica, #773; vale para cualquier importe); sin ella, 409 `Codigo` REEMBOLSO_PARCIAL (en la raíz
  y en error.code), regla pura `ReglaReembolsoEntero`. Cobrar de más no cambia. Las notas de cobro NO (lo de menos queda a cuenta). La petición de
  autorización admite `ImporteCobrado` opcional (sin columna: va en el Motivo; si Ariadna ya lo escribe, no se repite).
- **Cobrar MÁS que el reembolso, con confirmación (Carlos 26/11/26)**: en `Entregar` con Efectivo e `ImporteCobrado` > reembolso + 0,01 € → 409
  `{ error: { code, message, details: { reembolso, importeCobrado, deMas } }, Message, Codigo: "COBRO_DE_MAS" }` «Está cobrando 30,00 € más que el reembolso
  (120,00 €). Si es correcto, confírmelo: lo de más quedará a cuenta del cliente.» salvo `EntregaRepartoDTO.ConfirmarCobroDeMas` = true (opcional); confirmado,
  se contabiliza lo cobrado como hasta ahora. LA REGLA `ReglaReembolsoEntero.PideConfirmarDeMas`. Va DESPUÉS de la idempotencia: un reintento con la misma clave
  no se frena. Ni notas de cobro, ni enlace ni tarjeta. Ariadna: al recibir COBRO_DE_MAS, preguntar y reenviar con `ConfirmarCobroDeMas` = true (misma clave).
- **Bultos en la prueba de entrega (19/11/26)**: `PruebaEntregaDTO`/`PruebaEntregaEnvioDTO` traen (aditivo, solo reparto propio) `Bultos`
  [{Codigo, Bulto, Situacion, Entregado, Texto}] y `ResumenBultos` («Leídos 6 de 7. Sin leer: RP…-7.»), con la misma regla de #880 sobre el envío ya
  entregado (`EntregaIncompletaReparto.EvaluarEntregado`). Sin movimientos RP del envío (antiguos, otras agencias), null. Nesto lo pinta en una línea.
- **Packing entre dos PDA (incidencia 1169, Ariadna)**: F8 en la lista no vale para una entrega que ha terminado OTRA PDA y solo está
  resaltada (se reimprimía el envío del compañero y la propia no salía); vale al entrar en ella o elegirla con las flechas.
- **Incidencias 1189/1190 (11/11/26)**: cargar la parada de una RECOGIDA (o de una NC) ya no apunta Cargado RP (no hay bulto; la carga en
  `EnviosAgenciaCargaBultos` sigue: repartidor, soloMios, SinCargar igual). Una incidencia de un envío sin bultos en ninguna furgoneta
  apunta su Cargado (salió sin leer). Descargar admite el papel `NE{pedido}` (todos los RP de su envío en furgoneta) y con una NR cierra
  el RP sin bulto de su recogida. `SinLeer` = true en Descargar: quita de SU furgoneta un bulto de GET Furgoneta (409 `EN_OTRA_FURGONETA`
  si es de otro), rastro en Modificaciones (`FurgonetaDescargaSinLeer`) y campana a Almacén. La respuesta trae `Descargados`.
- **Entregado cierra el envío (caso 251099, Carlos 19/11/26)**: Entregar un ENVÍO apunta Entregado a los leídos y también a los demás RP
  de ese envío que lleve encima QUIEN ENTREGA (`CierreEntregaFurgoneta`): Descripcion con « (entregado sin leer)» y UNA fila en Modificaciones
  `FurgonetaEntregaSinLeer` (también al no leer ninguno). Los que lleve otro repartidor y las paradas de reposición no cambian. Lectura
  obligatoria = como hoy, al menos uno. Job de las 22:00: antes de avisar, los RP de envíos de la 14 ya en Estado 2 que sigan en una furgoneta
  se cierran igual (Origen Almacen, usuario el repartidor, rastro por envío) y no cuentan para el aviso; si no puede mirar el estado, avisa como siempre.
- **Solo lo cargado y carga obligatoria (punto 6, Carlos 20/11/26)**: una parada es de un repartidor solo cuando ha leído algo suyo (RP, o el papel
  NE/NR; las NC nacen asignadas). `GET Envios?soloMios=true&soloCargados=true` = SOLO las suyas (LA REGLA `NucleoParadasReparto.Visible(…, soloCargados)`;
  sin el parámetro, las suyas + las de nadie, como siempre). `SoloCargados` (opcional) en OrdenSugerido/Estimacion (ya eran solo las suyas).
  `POST Carga/Terminar` {Fecha?} → {SinCargar[{EnvioId, CodigoDocumento, Nombre, Poblacion, Bultos, BultosSinCargar}], Total, Mensaje}: lo de «Sin cargar»
  que no lleva NADIE; campana `RepartoSinCargar` a Almacén, una vez cada 30 min por conjunto (en memoria, `MemoriaAvisosSinCargar`). Interruptor «(defecto)»
  `Reparto.CargaObligatoria` (solo «1»): Entregar un envío o nota de entrega/recogida que no lleva quien entrega → 409 `NO_CARGADA`, salvo que en
  BultosEntregados venga algo de ESA parada: se carga a su nombre (`CargarEnvio` con Reasignar, clave derivada, mismo rastro) y sigue
  (`ReglaCargaObligatoria.Decidir`, `CargaObligatoriaReparto.cs`). Ni NC ni reposiciones; un reintento con la misma clave, tampoco.

### Envíos que nadie cerró en la parada: la recogida al descargar y «Dar por entregado» desde la oficina (sugerencia 1560, 02/12/26)
- Caso: en Agencias › Retrasados (14) salían a diario 251436 y 251530 (RECOGIDAS: NR «Recogido» y «Descargado», envío en Estado 1) y 251511/251512
  (entregados sin leer nada, ningún movimiento). Por qué las recogidas: `Recoger` (`ServicioRepartoPropio.Furgoneta.cs`, RecogerBulto) y
  `Descargar` (DescargarBulto) SOLO apuntan el bulto en RepartoBultosMovimientos; la parada la cierra únicamente `Entregar` (el «Recogido» de la
  parada en Ariadna, `EntregarEnvio`), y en Ariadna Recoger es la pantalla Furgoneta, aparte de la parada. Si el repartidor lee la NR y no pulsa
  «Recogido», nadie la cierra (y `POST Recogidas/Abono` le pide la parada recogida). No era deliberado: la solicitud #855 ya la da por «Recogida»
  con la NR recogida.
- Arreglo (LA REGLA `ReglasCierreSinParada.CerrarRecogidaAlDescargar`, `CierreSinParadaReparto.cs`): al DESCARGAR una NR (o volver a leerla ya
  descargada: así se cierran las que ya estaban en Algete) cuya parada de la 14 es una recogida en Tramitado o Incidentado (no «No recogida»
  pendiente de decidir), se cierra por el MISMO camino que «Recogido» (`EntregarEnvio`: prueba, historia «Reparto propio: recogido (N bultos)»,
  Estado 2, DetalleEstado), con la fecha y el usuario de la primera lectura «Recogido», BultosRecogidos = NR recogidos, clave derivada de la de la
  descarga, una línea «Nota» en EnviosHistoria («Recogida cerrada al descargar NR…-1 en Algete: Miguel no la marcó «Recogido» en la parada.») y la
  señal `RecogidaSinMarcar` (imputada a quien la recogió). El mensaje de la descarga lo dice. Al descargar y no al recoger: si se cerrara al
  recoger, el «Recogido» que el repartidor pulse después daría 409 «ya está entregado». Nunca rompe la descarga (ELMAH). Recogidas del vendedor
  e imprevistas (sin parada) no cambian.
- `POST api/RepartoPropio/Envios/{id}/DarPorEntregado` {Motivo (1..500), FechaEntrega? (no futura ni anterior al envío; sin ella, ahora),
  ClaveIdempotencia?} (Almacén, Dirección, Informática: `PermisosRepartoPropio.PuedeDarPorEntregado`; 403 de usted): para lo entregado o recogido
  sin cerrar en la parada. Mismo camino `EntregarEnvio` (como el repartidor; observaciones de la prueba «Dado por entregado desde la oficina: …»)
  + «Nota» en la historia («Dado por entregado desde la oficina por Alfredo: motivo») + señal `EntregaRepartoDesdeOficina`. LA REGLA
  `ReglasCierreSinParada.MotivoNoDarPorEntregado`: 409 si ya está entregado, no está en reparto, es nota de cobro, `CON_REEMBOLSO` (el cobro lo
  registra el repartidor), `RECOGIDA_PENDIENTE_DECIDIR` o `EN_FURGONETA` (el candado: con bultos en una furgoneta, que los descargue o entregue).
  200 `EstadoEnvioRepartoDTO`; misma clave = misma respuesta. «Dar por cerrado» sigue prohibido en la 14 (CIERRE_NO_PERMITIDO).
- Antes de esto había un camino, sin motivo ni permisos propios: `POST api/EnviosAgencias/{id}/ModificarDatos` con Estado 2 (pasa el candado si
  nada va en una furgoneta), pero exige mandar Reembolso y Retorno actuales (si no, los cambia y contabiliza) y no deja prueba de entrega.

### Manda el bulto: el candado de oficina y las lecturas rechazadas (Carlos 20/11/26)
- Un bulto del reparto propio está siempre en uno de: almacén sin cargar · furgoneta de un repartidor · entregado · de vuelta en el almacén. LA REGLA
  (pura) `CandadoFurgonetaEnvio.QuienLoLleva` (`CandadoFurgonetaEnvio.cs`): algún RP del envío (o el papel NR de su nota) cuyo último movimiento es
  Cargado o Recogido → quién y desde cuándo (núcleo `EnFurgoneta`, que usan también los envíos internos). Envíos 251169 (cargado 9:42, «cerrado a mano»
  9:43) y 251227 (borrado con la etiqueta pegada).
- En la 14, desde oficina, 409 `{ error, Message, Codigo: "EN_FURGONETA", Repartidor, Desde }` («No se puede: el envío 251169 lo lleva Andre en la
  furgoneta desde las 9:42. Que lo descargue o lo entregue primero.»): DarPorCerrado, Anular, DELETE y el PUT / ModificarDatos que cambie la agencia o
  pase a 2, 4 o 5 (`CambioQueFrena`). Sin el script de la furgoneta o si no se puede leer, se sigue (ELMAH). Lo del repartidor (Entregar, Incidencia,
  Descargar, Recoger) y los jobs no pasan por aquí. «Dar por cerrado» en la 14: SIEMPRE 409 `CIERRE_NO_PERMITIDO` (las recogidas «no recogidas» y
  «anuladas» van por RecogidasParadaReparto y no cambian). **Desde el 16/12/26 (sugerencia 1701), solo con todos sus bultos en el almacén: ver
  «Dar por cerrado un incidentado con todos sus bultos en el almacén».** Modificar (dirección) no cambia agencia ni estado: sin candado.
- DELETE api/EnviosAgencias/{id} deja SIEMPRE rastro (Modificaciones, Tabla `EnvioAgenciaBorrado`: las columnas del envío y la historia que se borra con
  él, `RastroBorradoEnvio`) en la MISMA transacción, de cualquier agencia y estado. (El borrado de un reenvío que sobra, `AnularPorEntregaAsync`, y el de
  las etiquetas pendientes al borrar un pedido no pasan por aquí.)
- `POST api/EnviosAgencias/{id}/Nota` {Texto 1..500} (Almacén, Administración, Dirección, Informática; 403 de usted): una línea en EnviosHistoria (Campo
  «Nota») sin tocar el envío. 200 {Numero, Texto, Usuario, Fecha}; 404.
- Lecturas rechazadas: `dbo.RepartoLecturasRechazadas` (`Scripts/RepartoLecturasRechazadas.sql`). Punto ÚNICO: el filtro `[ApuntarLecturasRechazadas]` de
  RepartoPropioController apunta en segundo plano (nunca rompe ni retrasa) todo 4xx de GetBulto, Cargar, Entregar, Incidencia, Recoger, Descargar y
  NoRecogida (`ReglaLecturasRechazadas`: código leído o EnvioId, Status, Codigo del 409, Mensaje 500, X-Dispositivo, X-Ariadna-Version). Sin la tabla, nada
  (ELMAH una vez). `GET api/RepartoPropio/LecturasRechazadas?dias=2&usuario=` (Almacén, Dirección, Informática; 500 como mucho; 503 sin el script).

### Dar por cerrado un incidentado con todos sus bultos en el almacén (sugerencia 1701, 16/12/26)
- Caso (Aida): en Agencias › Incidentados quedaban para siempre envíos de la 14 en Estado 3 ya resueltos (uno reenviado y cobrado con otro envío,
  tres abonados), todos con sus RP «Descargado». `DarPorCerrado` daba SIEMPRE `CIERRE_NO_PERMITIDO`, `Anular` no admite incidentados (aunque el
  mensaje mandaba anular) y «Dar por entregado» sería falso. Carlos: «Mientras no se nos despiste ningún bulto, y tengamos todos localizados y con
  trazabilidad completa, no veo problema en permitir darlos por cerrado».
- `POST api/EnviosAgencias/{id}/DarPorCerrado` {Motivo} en la 14 (mismo endpoint, mismos permisos que con las demás agencias: cualquier usuario
  con token, NO el permiso de «Dar por entregado»). LA REGLA (pura) `ReglaCierreAManoRepartoPropio` (`CierreAManoRepartoPropio.cs`), en este orden:
  400 de siempre sin motivo o si no está Incidentado (`CierreManualEnvio.Validar`, también vuelto a mirar bajo el bloqueo) · nota de RECOGIDA o de
  COBRO → 409 `CIERRE_NO_PERMITIDO` con su mensaje (recogidas: «Recogidas no recogidas» / «Anular recogida» / se cierra al descargar la NR; cobro: lo
  registra el repartidor) · algún bulto en una furgoneta → 409 `EN_FURGONETA` de siempre · algún RP{envío}-1..Bultos cuyo último movimiento NO es
  «Descargado» (sin lecturas, «Entregado» suelto o una lectura que no sitúa) → 409 `BULTOS_SIN_LOCALIZAR` con cuáles (`Bultos` [{Codigo, Bulto,
  Situacion EnAlmacen|EnFurgoneta|SinLecturas|Entregado|SinSituar, UltimoMovimiento, Repartidor, FechaHora, Texto}] en la raíz y en error.details) y
  qué hacer: «léalo en Ariadna con Cargar furgoneta y después Descargar; si no aparece, no lo cierre: avise a Almacén» · algo pendiente en Devueltos
  → 409 `DECISION_PENDIENTE` («Abonar» sin abono ni «no procede» en EnviosAgenciaAbonos, o «vuelve» sin decidir: cerrado dejaría de salir en Devueltos;
  «Reenviar» no frena). Una carga en EnviosAgenciaCargaBultos POSTERIOR al último movimiento del bulto cuenta como furgoneta (la carga se apunta antes
  que su «Cargado»).
- No se puede leer la historia, el tipo de nota o las decisiones (o faltan las tablas de la furgoneta) → 409 `BULTOS_SIN_COMPROBAR` y NO se cierra
  (ELMAH «[Reparto propio, sugerencia 1701]»): al revés que el candado de oficina, que sigue si no puede leer.
- Sin carrera con la carga: `BloqueoEnvioRepartoPropio` (sp_getapplock `RepartoPropioEnvio:{envío}`, de la transacción). El cierre (UnidadDeTrabajo
  «todo o nada» en `DatosCierreAManoRepartoSql`) toma el bloqueo, vuelve a leer el estado, lee y decide, y guarda en la misma transacción;
  `RepositorioCargaFurgoneta.Registrar` toma el MISMO bloqueo y vuelve a leer el Estado antes de apuntar la carga (no 1/3 → `EnvioFueraDeRepartoException`
  → 409 de usted, nada apuntado). Antes no había bloqueo compartido en las lecturas del reparto.
- Trazabilidad: las filas de siempre (Estado, DetalleEstado con «Dado por cerrado a mano: motivo») + una línea Campo «Bultos» (ValorAnterior = nº de
  bultos): «Reparto propio: dado por cerrado con sus 2 bultos de vuelta en el almacén. RP251500-1: descargado en el almacén por Miguel el 01/12/26 a
  las 18:05; …». NO se anula el reenvío «sobrante» (en la 14 los bultos han vuelto: el reenvío hace falta).
- Después: Cargar (también la carga obligatoria al entregar), Incidencia, Entregar y GET Bulto de un Estado 5 → 409 «El envío N ya no está en reparto:
  se dio por cerrado en la oficina con sus bultos en el almacén. No lo cargue…» (`NoEstaEnReparto`).
- Efecto de Estado 5 en la 14 (revisado el 16/12/26): reembolsos — nada lo contabiliza (solo Estado 2 y nunca la 14), GET Reembolsos no lista la 14
  (nace con FechaPagoReembolso), el EFC sigue como deuda del cliente; arreglado `ServicioPedidosVenta.ReembolsosCobradosDelPedido` (contaba el 5 como
  cobrado: el envío nuevo saldría sin reembolso) y `AplazamientoPedidoConPicking.YaLoTieneLaAgencia` (`EsRepartoPropioCerradoEnAlmacen`: la agencia no
  tiene nada). KPI de reparto y pedido perfecto: el 5 es «con incidencia», sin prueba de entrega ni repartidor. Retrasados, paradas, orden de ruta y
  Ariadna: solo 1/3. Seguimiento automático: la 14 no tiene; furgoneta-sin-descargar y bultos pendientes van por bultos (no hay en furgoneta).
  Seguimiento público y Mis pedidos: «Envío cerrado».
- Nesto (Agencias › Incidentados): «Dar por cerrado» activo también en la 14 con el aviso a la vista; los 409 (`EnvioRepartoPropioBloqueadoException`
  con los códigos nuevos; una API vieja con CIERRE_NO_PERMITIDO se ve igual) tal cual. El botón trabaja con UNA fila (la seleccionada).

### Incidentados que se cierran solos: abono, envío nuevo y aviso a Almacén (sugerencia 1701, corte 2, 16/12/26)
- Carlos («OK a las tres»): que un incidentado de la 14 no se quede olvidado, con la misma condición que el cierre a mano: TODOS sus bultos
  RP{envío}-1..Bultos con último movimiento «Descargado» (`ReglaCierreAManoRepartoPropio.Bultos`/`MotivoNoCerrar`), sin ninguno en furgoneta y bajo
  el MISMO bloqueo `RepartoPropioEnvio:{envío}` que Cargar. Si falta un bulto no se cierra y se dice cuál; un fallo al leer los bultos, el
  interruptor o la decisión = NO se cierra (ELMAH «[Reparto propio, sugerencia 1701]»). Nada de esto tira el abono, la descarga ni el envío nuevo.
- Estado que deja: **4 Devuelto** (no el 5 «a mano»), DetalleEstado «Devuelto: sus bultos están de vuelta en el almacén (reparto propio)», filas de
  EnviosHistoria Estado/DetalleEstado/«Bultos» (cada bulto, quién y cuándo lo descargó, y por qué se cierra) y «HaVuelto» (fila en
  EnviosAgenciaHaVuelto con Como «Lectura», SQL propio sin BEGIN/ROLLBACK para ir dentro de la transacción). Efectos del 4 en la 14 (revisado):
  GatingEntregaFacturas solo mira agencias con seguimiento; reembolsos: la 14 solo contabiliza al entregar y `ReembolsosCobradosDelPedido` y
  `AplazamientoPedidoConPicking` ya excluyen el 4; KPI y pedido perfecto: 3/4/5 son «con incidencia»; retrasados y paradas solo 1/3; seguimiento
  público «Devuelto»; `CandadoFurgonetaEnvio.EsEstadoTerminal` incluye el 4 (no se puede cargar). Sale en Devueltos 60 días, RESUELTO.
- Código: `CierreAutomaticoRepartoPropio.cs` (`ReglaCierreAutomaticoRepartoPropio` pura, `IDatosCierreAutomaticoReparto`/
  `DatosCierreAutomaticoRepartoSql`, `ServicioCierreAutomaticoRepartoPropio`). Interruptor `RepartoPropio.CierreAutomaticoDevueltos` en «(defecto)»:
  sin fila ENCENDIDO, «0»/«no»/«apagado» lo apaga; si no se puede leer, no se cierra nada.
- **1. Al abonar**: tras «Abono hecho» (`POST …/{id}/AbonoHecho`), «No procede abonar» y el abono escaneando (`POST …/{id}/Abono`, no en ensayo, con
  alguno Exitoso), si la decisión es «Abonar» y el abono consta (`ReglaDevueltoResuelto`: el abono parcial también cuenta). Aditivo:
  `CierreRepartoPropio` (`ResultadoCierreAutomaticoRepartoDTO` {Envio, Cerrado, Estado, Motivo Abono|EnvioNuevo, EnvioNuevo, Codigo, Mensaje, Bultos})
  en `EstadoAbonoEnvioDTO` y `AbonoEnvioResultadoDTO`, y su texto al final de `Mensaje` (y en Avisos del abono escaneando si no se cierra).
  Al revés: al descargar bultos (`ServicioRepartoPropio.Descargar`, punto único de Ariadna) se encola por Hangfire `TrasDescargaJob` por cada envío
  RP descargado: si ya consta el abono (o ya salió un envío que lo sustituye, punto 2) se cierra con el último bulto.
  NO cierra: copiar o rectificar una factura desde Pedidos (no se enlaza con el envío), ni «Reenviar»/«EntregadoPorLaAgencia».
- **2. Envío nuevo del mismo pedido sin «Reenviar»**: en el momento en que el nuevo pasa a Tramitado (≥ 1, no 4): `TramitacionEnviosService.TramitarAsync`
  (el único punto: ConfirmarTramitacion, TramitarTodos y Tramitar de la 14) y el PUT que lo pasa de < 1 a ≥ 1. No antes: un pendiente o en curso se
  puede borrar o anular y su etiqueta no prueba nada. Para cada incidentado de la 14 anterior (Numero menor) de la misma Empresa y Pedido:
  `ReglaCierreAutomaticoRepartoPropio.Sustituye`: su «Reenviar» con EnvioNuevo = este → sustituye; otro «Reenviar» o «EntregadoPorLaAgencia» → nada;
  «Abonar» → aviso «se dará por devuelto al apuntar su abono» (`DECISION_ABONAR`); sin decisión, los pickings de EnviosAgenciaPickings (> 0) deben
  ser EXACTAMENTE los mismos (son «de más»: el nuevo lleva los de todas las líneas en albarán, así que uno de más = puede ser otra mercancía) →
  si no, aviso `SUSTITUCION_DUDOSA` y no se cierra. Si sustituye y los bultos están: Devuelto, fila «Reenviar» con EnvioNuevo en
  EnviosAgenciaReenvios (Devueltos lo da por resuelto y nadie lo reenvía otra vez), HaVuelto y línea «Sustituye» en la historia del NUEVO. Si no
  se cierra: línea «Nota» en la historia del viejo con el porqué. Aditivo en la respuesta: `EnviosIncidentadosAnteriores` en
  `ResultadoTramitacionEnvio`, `TramitarEnvioResultadoDTO` y `ResultadoTramitarEnvioDTO`, los mensajes al final de Mensaje y en los avisos del PUT.
  Decisión mía (no pedida): también vale con un «Reenviar» explícito cuyo envío nuevo se tramita.
- **3. Aviso a Almacén**: job `reparto-incidentados-sin-decidir` (L-V 9:25, `JobsFestivos.SaltarSiFestivo` de Algete; `IncidentadosSinDecidirReparto.cs`).
  Candidatos (`ReglaIncidentadosSinDecidir.ParaAvisar`): Estado 3 de la 14, sin fila en EnviosAgenciaReenvios (con un envío posterior
  del pedido también se avisa y se dice: si lo sustituyera sin dudas ya se habría cerrado), no nota de recogida/cobro, TODOS los bultos en el almacén, y 2 laborables cumplidos (`SumarLaborables`) desde el último cambio
  de Estado en EnviosHistoria (sin él, FechaModificacion o Fecha). UNA campana a cada miembro del grupo Almacén con todos (15 como mucho en el texto),
  Tipo `RepartoIncidentadosSinDecidir`, Datos «envios». Una vez por envío: Modificaciones Tabla `RepartoIncidentadoSinDecidir`, Anterior
  `{envío}|{yyyyMMddHHmm del incidentado}` (si vuelve a incidentarse otro día, se avisa otra vez); sin nadie avisado no se apunta (mañana otra vez).
  Lecturas con NOLOCK, TOP 500. Interruptor `RepartoPropio.AvisoIncidentadosSinDecidir` (sin fila encendido, «0» lo apaga).
- Lo que NO cierra (huecos): un reenvío de mercancía ya facturada sin pickings en EnviosAgenciaPickings (dudosa); el envío nuevo de otro pedido.
  Nesto, NestoApp y Ariadna no pintan aún los campos nuevos
  (sí el texto, que va en Mensaje/Avisos).

### Envíos internos entre sedes (sugerencia 1277, Alfredo, 20/11/26)
- Lo que va de una sede a otra y NO es stock (café, folios, aparatos de demostración o de clientes): ni almacenes, ni ExtractoProducto, ni
  cliente/pedido ficticio. `dbo.RepartoEnviosInternos` (`Scripts/RepartoEnviosInternos.sql`, que además amplía la CHECK de TipoCodigo de
  RepartoBultosMovimientos con 'EI'; sin él, endpoints 503 y el reparto como antes). Bultos `EI{id}-{n}` con su historia en RepartoBultosMovimientos
  (TipoCodigo EI, EnvioId = la parada de entrega). Estado guardado Pendiente/Entregado/Anulado; EnCamino se deduce (algún bulto movido).
- LAS REGLAS (puras) `ReglasEnviosInternos` (`EnviosInternosReparto.cs`): sedes ALG/REI/ALC distintas, 1..50 bultos, descripción ≤200; paradas con EnvioId
  ≤ −1.000.000.000 (entrega −(1e9+2·id), recogida −(1e9+2·id+1); las de reposición, −Id, quedan por encima): RECOGIDA en el origen si no es Algete mientras
  quede algún bulto allí (de nadie hasta que alguien recoge uno), ENTREGA en el destino mientras esté vivo; `DondeEsta` por bulto; minutos de parada = reposición.
- Oficina (`ServicioEnviosInternos`): `POST api/RepartoPropio/EnviosInternos` {Origen, Destino, Descripcion, Bultos, Impresora?} → 201 {Id, Origen, Destino,
  Descripcion, Bultos, Estado, Codigos, EtiquetasImpresas} (etiqueta 4x6 de la plantilla del reparto propio, «ENVÍO INTERNO», en la impresora pedida o la
  ImpresoraAgencia del usuario; si no se puede, se crea igual); `POST …/{id}/ImprimirEtiquetas` {Impresora?}; `DELETE …/{id}?motivo=` (409 EN_FURGONETA
  con el cuerpo del candado; rastro `EnvioInternoAnulado`). Alta, impresión y anulación: Almacén, Dirección, Informática. `GET …/EnviosInternos?dias=7&soloVivos=true`
  (grupos del reparto) con `BultosDetalle` (Situacion SinCargar/EnFurgoneta/Entregado/Descargado y Texto).
- Reparto (`ServicioRepartoPropio.EnviosInternos.cs`): GET Envios las saca con `TipoParada` «EnvioInterno», `EsEnvioInterno`, `CodigoDocumento` EI{id},
  `FaseEnvioInterno` Recogida/Entrega, `SedeOrigen`, `SedeDestino`, `SedeParada`, `DescripcionEnvioInterno` y la dirección/coordenadas de la sede. GET Bulto/EI…:
  la de recogida si el bulto sigue en el origen, si no la de entrega. Cargar (origen Algete o bulto descargado), Recoger (origen tienda), Descargar y Entregar
  los de siempre con el código EI; Entregar exige el nombre de quien lo recibe (sin cobro, firma ni DNI), BultosEntregados opcional, «solo lo cargado»
  (`ReglaCargaObligatoria`) y entrega incompleta con el núcleo común `EntregaIncompletaReparto.EvaluarCodigos`. Sin Incidencia (400).

### Fin previsto de ruta del reparto propio (NestoAPI#881, 19/11/26)
- LA REGLA de los minutos por parada: `MinutosParadaReparto` (pura, `TiemposParadaReparto.cs`): envío y nota de entrega 15, nota de cobro 10,
  recogida 15, reposición 25; con servicio técnico, los tecleados en la nota, si no los del tipo, si no 60. Misma dirección (mismo cliente+contacto
  o mismas coordenadas a 4 decimales) = una vez (la mayor, en la primera). Colchón +15 % sobre los minutos del motor; descarga en Algete 15.
  Cierre: `HorarioCierreReparto` (L-J 17:00, V 15:00; sábado, domingo y `EsFestivoRepartoPropio` = sin cierre). Todo cambiable con
  ParametrosUsuario «(defecto)» `Reparto.MinutosParada*`, `Reparto.MinutosServicioTecnico`, `Reparto.ColchonConduccion` («15»),
  `Reparto.MinutosDescargaAlgete`, `Reparto.CierreLunesAJueves`/`CierreViernes` («17:00»), sin script (sin fila = el código; caché 5 min).
  Sustituye a los 5 min fijos: las llegadas y el «fuera de horario preferible» de OrdenSugerido (#763/#769) usan la misma regla y el colchón.
- `POST api/RepartoPropio/Estimacion` (misma petición que OrdenSugerido): evalúa el orden VIGENTE de las pendientes del repartidor, sin
  reordenar ni guardar → `EstimacionFinRutaDTO` (FinEstimado, LlegadaDestino, MinutosConduccion con colchón, MinutosParadas, MinutosDescarga, Km,
  HoraCierre, SeComparaConCierre, PasaDelCierre, MinutosDeMas, Aviso «Fin previsto 17:40 · 40 min después del cierre», Aproximada, Paradas[]
  con LlegadaEstimada y MinutosParada; además `MinutosRestantes` desde `CalculadoEl` y `HoraCierreDelDia` «17:00»: la PDA pinta ahora + MinutosRestantes). OrdenSugerido trae lo mismo en `FinRuta` (aditivo) y `MinutosParada` en cada parada. Cálculo puro
  `CalculoFinRuta`; servicio `ServicioRepartoPropio.FinRuta.cs`. Destino personalizado (casa) → solo se compara con el cierre si lleva algo para
  Algete (recogida pendiente en su ruta o NR/R «Recogido» en su furgoneta; la caja NO se mira) y entonces pasa por Algete. Sin coordenadas: centro
  del CP (`dbo.CentrosCodigosPostales`); sin OSRM: línea recta × 1,3 a 30 km/h. Nunca falla: sale `Aproximada`.
- **Servicio técnico (corte 2)**: `dbo.RepartoTiposServicioTecnico` (empieza vacía) y `NotasEntregaCabecera.TipoServicioTecnicoId`/`MinutosServicio`
  (`Scripts/Issue881_RepartoFinRutaYTiempos.sql`; sin él: tipos vacíos, POST/PUT 503, paradas sin servicio técnico). `GET/POST api/RepartoPropio/TiposServicioTecnico`
  (nombre repetido → el que hay), `GET/PUT api/NotasEntrega/{empresa}/{pedido}/ServicioTecnico` {TipoServicioTecnicoId | TipoServicioTecnicoNombre (crea el
  tipo), MinutosServicio 1..600; sin tipo = quitar; rastro `NotaServicioTecnico` en Modificaciones}. Al crear: `PedidoVentaDTO.tipoServicioTecnicoId/
  tipoServicioTecnicoNombre/minutosServicio` (solo POST; se valida antes y se guarda después) y los mismos campos en Confirmar una recogida solicitada.
  `GET Envios`: `ServicioTecnico` y `MinutosServicio` (tecleados, del tipo o 60) en las notas; entran en el fin de ruta. `ServicioServicioTecnicoReparto`.
- **Tiempos reales y modelo en sombra (corte 3)**: campos opcionales de la PDA: `FechaHoraLlegada` y `FechaHoraIr` en Entregar, Incidencia y Recoger
  (cuando cierra la reposición de una tienda); `Latitud`/`Longitud` en Cargar (al movimiento Cargado) y en Jornada/Terminar (`RepartoJornadas`, columnas
  opcionales). Tras cada OK, `dbo.RepartoParadasTiempos` (una fila por parada cerrada, idempotente por la clave; la inserción pone la parada ANTERIOR
  del repartidor ese día y su posición; `MinutosPrevistos` = la regla) y cada Estimacion/OrdenSugerido deja una foto en `dbo.RepartoEstimaciones`
  (una por repartidor cada 10 min; si no, actualiza). Nunca rompen (ELMAH). `ServicioRepartoPropio.Tiempos.cs`, `TiemposRealesReparto.cs` (ADO).
  Modelo (`RepartoPropio/ModeloTiemposParada/`, patrón ModeloPlazos): objetivo = (fin − fin anterior) − conducción en línea recta con colchón (fuera
  la primera del día y los intervalos > 120 min); segundo registro fin − llegada. Rasgos: tipo de parada, servicio técnico, bultos, cobro y forma, CP3,
  hora, día, repartidor, minutos tecleados. < 200 ejemplos → «sin datos suficientes». Job `reparto-tiempos-parada-modelo` 4:25 Madrid (cola
  «entrenamiento», nunca en horario): valida las últimas 4 semanas contra la REGLA y apunta SIEMPRE en `dbo.RepartoTiemposModeloEntrenamientos`;
  guarda `tiempos_parada.zip` en ModeloLlamadas:Carpeta si no empeora. Interruptor «(defecto)» `Reparto.TiempoParadaQuienManda` = «Regla» | «Modelo»
  (con «Modelo» el fin de ruta usa el modelo; `MinutosDe` en la respuesta). `GET api/RepartoPropio/TiemposParada/Comparacion` (Dirección/Informática).
- **Puerta del modelo de tiempos: el activo medido la misma noche (30/11/26, Carlos: «aplicar a los modelos de impagados de remesas y de tiempos de
  parada el mismo arreglo»; el de plazos #853 está en compras.md)**. Por qué: comparaba el error del candidato en la validación de ESTA noche (las
  últimas 4 semanas) con el error GUARDADO del activo (otras 4 semanas, las de su noche): con pocas paradas la cifra baila y el activo se queda
  congelado en una noche de suerte (trinquete). Ahora (`EvaluacionModeloTiemposParada.MedirActivo` → `MedicionActivoTiemposParada` →
  `PuertaCalidadTiemposParada.Decidir(…, medicion)`) se carga `tiempos_parada.zip` + `.json` y se mide su error en las MISMAS paradas que el
  candidato. Lo que vio el activo: todas las paradas leídas su día (`Fecha` del json: las de días anteriores y, si se entrenó a mano por la tarde,
  las de ese día); la etiqueta (minutos reales) se sabe el mismo día, no madura. Si el activo es posterior al inicio de la validación, solo cuentan
  las paradas de los días DESPUÉS del suyo (`Desde` = su día + 1) y enfrente va el mismo proceso de hoy entrenado con lo que se sabía ese día
  (`EntrenadorModeloTiemposParada.ComoEstabaEl`: paradas de ese día o anteriores; hacen falta 200, si no, «no medido»); con menos de 30 paradas no
  vistas no se guarda («pocas paradas que el activo no vio…»): como entrena cada noche, tras guardar uno pasan los días necesarios para juntar 30.
  Si es anterior a la validación, no vio nada de ella: contra el candidato de esta noche en toda. Si no se puede cargar o puntuar (sin json, otra
  `Version`, sin fecha, zip corrupto, excepción), la comparación de antes con el error guardado y el Motivo lo dice («… (no se pudo medir el activo
  esta noche: …; comparado con sus métricas guardadas)»); el job nunca se rompe. La fila sigue con el error del candidato; el Motivo añade
  «activo medido esta noche: error X min, en N paradas que no vio (desde el dd/MM/yyyy), frente a un candidato entrenado con lo que se sabía el
  dd/MM/yyyy» (recortado a los 500 de la columna con «…»; sin cambio de esquema). Holgura sin tocar (0,5 min). Se mide con la predicción de la
  validación (≥ 0, sin el recorte 1-240 del fin de ruta), igual para los dos. Común con plazos e impagados: `Rapports/PuertaActivoMedido.cs`
  (`MedicionActivoModelo<T>`, texto, caída, `Seguro`, `Recortar`). Hoy no entrena (25 de 200 ejemplos): la lógica está probada con datos
  sintéticos (puerta, job, caída y entrenamiento real con LightGBM). Tiempo extra: cargar el zip y, cuando hay ≥ 30 no vistas, un entrenamiento
  más del tamaño del final (segundos con estos volúmenes).
- **Aviso de paradas para recalcular el fin de ruta (19/11/26)**: `repartoCambiado` Motivo «Parada» (grupo «Reparto», Dispositivo «NestoAPI»: sin
  excluir PDA) cuando las paradas cambian por algo que NO hace el repartidor. LA REGLA (pura) `CambiosParadasReparto.AfectaAlReparto` (parada = 14 en
  Tramitado/Incidentado): nace (alta tramitada o paso a Tramitado), deja de serlo (borrado, pendiente/en curso, cerrado, otra agencia) o cambia
  día (fecha), reembolso o bultos; NO entregar ni incidencia (el repartidor ya avisa). Se mira en `NVEntities.SaveChanges` (todo lo de EF: tramitar,
  TramitarTodos, ConfirmarTramitacion, DesdePedido/packing, Facturar rutas, notas de cobro, aplazar, anular, reembolso desfasado…) y en el PUT de
  EnviosAgencias (adjunta la entidad: compara con lo registrado); también el PUT del servicio técnico de una nota. Punto único
  `AvisoParadasReparto.Avisar` → `AgrupadorAvisosParadas`: UN aviso tras 3 s sin más (máx. 20 s), en segundo plano, nunca lanza. Las paradas de
  reposición solo las crea/cierra el repartidor (Carga/Entrega): sin aviso nuevo. Lo que Nesto escriba en EnviosAgencia por su cuenta no avisa.
- **Informe por repartidor (corte 4, 20/11/26)**: `GET api/RepartoPropio/Informe?desde=&hasta=&repartidor=&soloMio=` (`InformeRepartoController`; Almacén,
  Dirección e Informática; sin fechas, los 7 últimos días; ≤ 366 días; sin `RepartoParadasTiempos`, 503). Solo lectura en CUATRO consultas (`RepositorioInformeReparto`:
  paradas del corte 3, movimientos de bultos agregados por usuario y día, «Terminar jornada» y la PRIMERA estimación del día; las tres últimas opcionales → `Aviso`).
  LA REGLA pura `CalculoInformeReparto` (`InformeReparto.cs`): paradas hechas = entregadas + recogidas; incidencias aparte; horas = primera carga (o primer
  movimiento) → último movimiento (bultos, paradas, jornada), sin descontar la comida; horas en ruta = primera → última parada cerrada; dinero = efectivo y
  tarjeta (enlace/tarjeta) de los reembolsos + otros cobros (notas de cobro); minutos de parada reales = fin − llegada (0..120) frente a `MinutosPrevistos`.
  Totales y medias por día de la semana (por repartidor y de todos) y desglose por CP y día. Km: ver corte 5. Sin PDF/Excel, ni cobros de deuda (POST Cobros: no están en estas tablas).
- **Km por mapa (corte 5, 26/11/26)**: SOLO por mapa (decisión de Carlos). `KmJornadasReparto.cs`: LA REGLA `CalculoKmJornada.Recorrido` = sede (Algete) → paradas cerradas
  del día CON posición (`RepartoParadasTiempos.Latitud/Longitud`, entregas, recogidas e incidencias) por `FechaHoraFin` → sede; sin posición o (0,0) fuera
  (`ParadasSinPosicion`), dos seguidas a < 30 m, una. Km por carretera con el motor del fin de ruta (`IMatrizTiempos`/`MatrizTiemposOsrm`, tramo i→i+1, bloques de ≤ 60
  puntos solapados en uno); si no responde, `MatrizTiempos.Heuristica` (línea recta × 1,3) y `Aproximada`. Job `reparto-km-jornadas` 3:50 Madrid (cola «indicadores»):
  los últimos 7 días sin hoy, solo lo que falta, cambia de paradas con posición o se calculó sin OSRM (`HayQueCalcular`) → `dbo.RepartoJornadasKm` (PK Repartidor+Dia,
  `Scripts/Issue881_RepartoJornadasKm.sql`; sin ella, nada). El informe la lee en su conexión: por jornada `Km`, `KmAproximados`, `ParadasSinPosicion`; en los totales
  (y por día de la semana) `Km`, `JornadasConKm`, `MediaKm` (aditivo; sin tabla o la jornada de hoy, null). Cuentakilómetros, no.

### Día de reparto de nuestra ruta: código postal y excepción por contacto (NestoAPI#764, #799)
- Las rutas propias (`RutasPropiasConfiguradas`: AT, 16…) tienen día de reparto: el del CP de entrega en `CodigosPostalesDiaReparto`
  (`DiasRepartoCodigosPostales`) o, si el contacto tiene excepción, el de `ClientesDiaReparto` (`DiasRepartoClientes`, #799,
  `Scripts/Issue799_ClientesDiaReparto.sql`). Ambas fuera del EDMX, caché de 10 min, sin tabla = sin días.
- LA REGLA: `DiasRepartoCodigosPostales.DiaRutaInterna(ruta, cp, empresa, cliente, contacto)` (la excepción manda). Úsala siempre que
  se conozca el cliente (fecha de entrega, FechaEntregaAgencia, fechas futuras, aviso de cierre, picking, sugerencia de ruta).
- `GET/PUT api/Clientes/DiaReparto` (PUT: Dirección/Almacén/Administración; Ruta null quita): invalida la caché y recalcula las líneas
  pendientes sin picking del contacto por ruta propia al día nuevo de ESA semana (`RepositorioDiasRepartoClientes.NuevaFechaEntrega`).

### Excepciones del día de reparto de nuestra ruta: adelantar o retrasar una semana (Carlos 21/12/26, Navidad)
- Para una fecha NOMINAL concreta (el día en que tocaría la ruta esa semana; afecta a los pedidos cuyo día de reparto es ese día de la
  semana), la fecha en que sale de verdad, antes o después. Tabla `dbo.RutasDiaRepartoExcepciones` (FechaNominal PK, FechaReparto,
  Motivo, Usuario, FechaModificacion; fuera del EDMX, `Scripts/RutasDiaRepartoExcepciones.sql`, que mete las cuatro de Navidad 2026:
  jueves 24/12 → miércoles 23/12, viernes 25/12 → lunes 28/12, jueves 31/12 → miércoles 30/12, viernes 01/01/27 → lunes 04/01/27).
  Sin tabla = sin excepciones (todo como antes) y los endpoints 503. Caché `ExcepcionesDiaRepartoRutas` (10 min, `Invalidar` al escribir).
- LA REGLA, en un solo punto: `CalendarioRutasDia.DiaRepartoDeLaSemana` mira la excepción de la nominal antes del «siguiente laborable»;
  la fecha de la excepción manda tal cual (no se vuelve a pasar por festivos: se valida al guardar). Las sobrecargas de siempre usan la
  caché; las nuevas reciben las excepciones como `Func<DateTime, DateTime?>` (pura, para los tests). `ProximoDiaReparto` mira desde dos
  semanas antes y, encontrado el primero, dos más, y se queda con el más temprano: con adelantos no se salta ni duplica semanas (desde el
  23/12 la ruta del jueves da el 23; desde el 24, el 30). Sin excepciones los repartos van en orden y da lo mismo que antes (test día a día
  de dos años contra el algoritmo anterior).
- Líneas YA guardadas: `CalendarioRutasDia.FechaQueCuenta(dia, fecha)`. Si la fecha está entre una nominal con excepción y el día en que
  esa ruta habría salido sin ella (el siguiente laborable), cuenta la de la excepción: una línea del jueves 24/12, o del lunes 28/12 como
  se calculaba antes (24 y 25 festivos), sale el miércoles 23/12. La usan el picking (`GestorReservasStock.BorrarLineasEntregaFutura` y
  `GestorRutaInternaPicking.Aplicar`, solo pedidos con día de reparto), `FechaRepartoPropio.Calcular` (día del envío de la 14) y la
  fecha de entrega al guardar o recalcular (`ProximoDiaReparto` con hora de corte). Consecuencia buscada: una fecha pedida a mano que
  cae en ese hueco también se adelanta (es el reparto de esa semana).
- Así se reflejan solos: la fecha de entrega al guardar (`GestorPedidosVenta.FechaEntregaAjustada`), el picking automático de las 9:00
  (el 23/12 saca la ruta del jueves; el 31/12, si no es festivo, no le toca), la fecha de entrega a la agencia y su explicación
  (`CalculadoraFechaEntregaAgencia`), la sugerencia de ruta (`ReglasRutaPropia`), las paradas y recogidas reprogramadas
  (`FechaRepartoPropio`). `GestorFestivos.EsFestivoRepartoPropio` NO cambia (un día adelantado no es festivo de nada).
- `GET api/Festivos/RutaInterna?desde=` (por defecto hoy), `POST api/Festivos/RutaInterna` {FechaNominal, FechaReparto, Motivo}
  (crear o cambiar la de esa nominal) y `DELETE api/Festivos/RutaInterna/{fechaNominal}`; escribir: Dirección, Informática, Almacén o
  Administración (`ExcepcionesRutaInternaController`). 400 (`ReglaExcepcionDiaRepartoRuta`): nominal en fin de semana o pasada, salida
  pasada, igual que la nominal, más de 7 días de diferencia, salida en fin de semana o festivo de reparto propio, sin motivo. Rastro en
  Modificaciones (Tabla «RutasDiaRepartoExcepciones»). Sin pantalla en Nesto todavía.
- Las agencias no cambian: son diarias (Carlos a Alfredo y Daniel, 21/12/26).

### Nota de cobro: parada de solo cobro (NestoAPI#786, 04/11/26)
- `NotasEntregaCabecera.Tipo` = «Cobro» (`TiposNotaEntrega.COBRO`; `Scripts/Issue786_NotasCobro.sql`: CHECK ampliada, columna
  `ImporteCobro` y tabla `NotasEntregaCobroEfectos` con los Nº Orden de ExtractoCliente en su orden). Pedido con NotaEntrega = 1 **sin
  líneas**: no entra en picking, packing ni Facturar rutas. No se crea ni se cambia por POST PedidosVenta / PUT Cabecera (400).
- `POST api/NotasEntrega/Cobro` (`ServicioNotasCobro`) `{ Cliente, Contacto?, Efectos?, Importe?, Fecha?, Comentario? }` → 201
  `NotaCobroDTO`; en la MISMA transacción crea la parada: envío de la agencia 14 ya tramitado, Bultos 0, Reembolso = importe (la suma de
  lo pendiente si no se da). Cualquier cliente, sea cual sea la ruta de su ficha (Carlos 13/11/26: si Almacén o Administración mandan a cobrar, es por algo); 409 si el contacto ya tiene otra en el reparto. Avisa `repartoCambiado` (Motivo «Parada»).
- En `GET api/RepartoPropio/Envios`: `TipoParada` «NotaCobro», `EsNotaCobro`, `CodigoDocumento` NC{pedido}, `EfectosCobro` (pendiente de
  ahora) y `EmpresaCobro` de los efectos (uno de la 3 → sin tarjeta). No va en la furgoneta, ni en SinCargar, ni se leen bultos al entregar.
- Entregar: efectivo → `ServicioCobrosReparto.Cobrar` (#766) con sus efectos y la MISMA clave que la entrega (idempotente; antes de tocar
  el envío), asiento y caja en la prueba; tarjeta → el enlace del envío lleva los efectos (`LiquidacionNotaCobro`: suman justo el importe,
  si no, a cuenta); sin cobro → autorización (#773). Firma: `TextoConformidadEntrega.Cobro` («he pagado X €»). Gemelas: Ariadna (PDA) y Nesto (pantalla).
- **Repartidor asignado (Carlos 04/11/26)**: `Repartidor` obligatorio en el POST (400 si no es de `GET api/RepartoPropio/Repartidores`:
  sin grupo de seguridad de reparto, son los que han movido o cargado bultos de la furgoneta en 90 días + el que lo pide,
  `ServicioRepartidores`). Se guarda en `NotasEntregaCabecera.Repartidor` (`Scripts/Issue786b_NotaCobroRepartidor.sql`; sin él, 400 al
  crear). En `GET Envios` la NC lleva ese `Repartidor` (no se carga: `CompletarCarga` no lo borra) y con soloMios solo le sale a él;
  las NC de antes (sin repartidor) siguen saliendo a todos. Ariadna no filtra: lo hace la API.

### Cobrar una deuda: cobro repetido o entero a cuenta (POST api/RepartoPropio/Cobros, #766; caso 9251 del 20/11/26, Carlos 26/11/26)
- Dos cobros en un minuto al mismo cliente y el segundo quedó entero «a cuenta». LA REGLA (pura) `ReglaCobroRepetidoReparto`
  (`CobroDeudaReparto.cs`), SOLO en POST Cobros (`ServicioCobrosReparto.CobrosRecientes`, lo pone el controlador; la nota de cobro, dentro de
  la entrega, no se frena): sin `Confirmar` = true (campo nuevo del cuerpo), (1) el cliente ya tiene un cobro del reparto en los últimos
  `MINUTOS_REPETIDO` (30) con OTRA clave (Modificaciones Tabla «CobroReparto», Fecha del registro, JSON con Cliente; incluye los de notas
  de cobro) → 409 `COBRO_REPETIDO` («Ya ha cobrado 84,80 € a este cliente a las 12:31. Si es otro cobro distinto, confírmelo.»; de otro
  repartidor, «Andre ya ha cobrado…»; details {Importe, Fecha, Usuario}); (2) no liquida ningún efecto (sin efectos o todos ya no
  pendientes) → 409 `COBRO_TODO_A_CUENTA` («Este cobro no corresponde a ninguna deuda del cliente: quedaría entero a cuenta. Confírmelo
  si es correcto.»; details {Importe}). Cuerpo del 409 = el de siempre del reparto: {error {code, message, details}, Message, Codigo}.
  Nada se contabiliza. El reintento con la MISMA clave devuelve lo de antes (va antes). Ariadna vieja (sin el campo) recibe el 409: querido.

### Recogida solicitada por el vendedor (NestoAPI#855, 12/11/26; gemelas Nesto#635 y NestoApp#259)
- `dbo.RecogidasSolicitadas` (fuera del EDMX, `Scripts/Issue855_RecogidasSolicitadas.sql`; sin él, 503 y el job no hace nada). Estado
  guardado Solicitada/Confirmada/Rechazada/Anulada; al leer se calcula EnReparto (parada de la 14 tramitada/incidentada) y Recogida
  (abono hecho, parada entregada o bultos NR recogidos). `QuienRecoge`: Reparto (solo ruta propia, `RutasRepartoPropio` + interruptor;
  400 «pídala como la recojo yo») o Vendedor (cualquier contacto).
- `POST/GET api/NotasEntrega/Recogidas/Solicitudes` (vendedor de NestoApp solo sus clientes, `PermisosRecogidasSolicitadas`; empleados),
  `GET …/Solicitudes/{id}`, `GET …/Pendientes`, `POST …/{id}/Confirmar` y `…/{id}/Rechazar` (los cuatro grupos de notas), `DELETE …/{id}?motivo=`.
- Confirmar crea la nota de recogida como #757 (pedido NotaEntrega = 1, líneas de texto de 50, NotasEntregaCabecera Recogida) en UNA
  transacción con la solicitud (`RepositorioRecogidasSolicitadas.Confirmar`). Con Vendedor las líneas nacen con fecha 31/12/2099: no
  entran en picking ni Facturar rutas (no hay parada) y `POST Recogidas/Abono` (la lectura del NR en Algete) no le pide la parada
  recogida (`ServicioAbonosRecogida.EsRecogidaDelVendedor`). Ese es el cierre en los dos casos; Descargar de Ariadna no vale (409 NO_EN_FURGONETA).
- Anular: quien la pidió (o los grupos de notas) mientras no esté en marcha (Solicitada, o Confirmada sin picking, envío ni abono: se borra
  la nota como Borrar pedido); en marcha, solo Almacén o Administración: se marca y la nota se queda (`AvisoAnulacion`, campana a Almacén).
- Avisos: campana a Almacén (`RecogidaSolicitada`), push NestoApp + campana Nesto a quien la pidió (`RecogidaSolicitadaResuelta`,
  `RecogidaSolicitadaAnulada`), `haCambiado` al grupo `RecogidasSolicitadas` del AlmacenHub. Job `recogidas-solicitadas-sin-respuesta`
  (L-V cada hora 8-20): un día laborable de Algete sin contestar → `RecogidaSolicitadaSinRespuesta` a Almacén y a quien la pidió, una vez.
- Al abonarla (`POST Recogidas/Abono`, ya guardado el abono; `ServicioRecogidasSolicitadas.AlAbonar`, nunca lo rompe): con Vendedor, su
  nota se procesa como nota de entrega (`ServicioNotasEntrega.ProcesarNotaRecogidaDelVendedor`: líneas a -2 con fecha de hoy, SIN
  ExtractoRuta; `RepositorioRecogidasSolicitadas.CerrarNotaDelVendedor`, una transacción, idempotente: si falla, ELMAH y se reintenta en
  la siguiente lectura del NR). Con abono nuevo, `RecogidaSolicitadaRecibida` (push + campana, Datos + `estado` «Recogida») a quien la
  pidió. Las notas de recogida sin solicitud y `ProcesarNotaEntrega` (Facturar rutas) no cambian.

### Recogida imprevista del repartidor (NestoAPI#859, 12/11/26; gemela Ariadna 29d1390)
- `POST api/RepartoPropio/RecogidasImprevistas/Comprobar` {EnvioParada? | Empresa?, Cliente, Contacto} y `POST api/RepartoPropio/RecogidasImprevistas`
  {Clave (Guid), FechaHora, …, Bultos 1-99, Texto ≤500, FotoBase64?, AceptaRetornoVivo} (`ServicioRecogidasImprevistas`, permisos de reparto).
  Retorno vivo = envío de otra agencia (no la 14) del contacto con Retorno ≠ 0, Tramitado o Incidentado, de los últimos 60 días, tras refrescar su
  seguimiento (4 s por envío; si no contesta, el estado guardado y se dice). Con retorno vivo sin aceptar: 409 `{Message, Codigo: "RETORNO_VIVO", RetornosVivos}`.
- Crear, en UNA transacción (`RepositorioRecogidasSolicitadas.CrearImprevista`, mismo núcleo `CrearNota` que Confirmar de #855): la nota NR con
  líneas a 31/12/2099 (sin picking ni parada), fila «Confirmada» con Origen «Repartidor», Clave y AvisoUrgente (`Scripts/Issue859_RecogidasImprevistas.sql`;
  sin él, 503) y los «Recogido» NR{p}-{n} en la furgoneta de quien llama. Misma Clave → la misma respuesta. Se cierra como la del vendedor al leer
  el NR (o NR-n) en Algete (`EsRecogidaDelVendedor` incluye Origen «Repartidor»). Foto opcional al blob de bultos (`recogidas-imprevistas/…`).
- Avisos: campana `RecogidaImprevista` a Almacén, haCambiado a Reparto y RecogidasSolicitadas; con retorno aceptado, urgente
  `RecogidaConRetornoEnCamino` (referencia = el envío; suena mientras siga vivo) y línea en EnviosHistoria. Nunca se toca la agencia.

### Parada de una nota de recogida: «No se ha recogido», comentario y «Anular recogida» (punto 5, Carlos 19/11/26)
- `POST api/RepartoPropio/Envios/{id}/NoRecogida` {ClaveIdempotencia, FechaHora?, Motivo (obligatorio, ≤500), Latitud?, Longitud?, FechaHoraLlegada?,
  FechaHoraIr?}: solo notas de recogida; la parada sale del reparto como Cerrado a mano (5), DetalleEstado «No recogido (reparto propio): motivo»,
  prueba Incidencia (Motivo Otro, la CHECK no cambia), sin bultos NR; 200 {EnvioId, Estado «NoRecogido»}; 409 `RECOGIDA_YA_RECOGIDA` con bultos NR en
  una furgoneta o abonada. `EntregaRepartoDTO.Comentario` (≤500, solo recogidas): historia, DetalleEstado «Recogido (reparto propio): …» y prueba
  (`PruebaEntregaDTO.Observaciones`). Con solicitud (#855): aviso a quien la pidió (`RecogidaSolicitadaNoRecogida`/`RecogidaSolicitadaComentario`).
- `POST api/RepartoPropio/Recogidas/{pedido}/Anular` {Motivo} (grupos del reparto): parada en reparto → Cerrado a mano «Recogida anulada: motivo», historia y
  Modificaciones `RecogidaAnulada` en UNA transacción (`RecogidasParadaRepartoSql.CerrarParada`, solo si sigue 1/3); la solicitud, Anulada. Las líneas de
  la nota no se tocan. Reglas puras `ReglasParadaRecogida` (`RecogidasParadaReparto.cs`).
- **Anular una recogida marcada «Recogido» por error (caso 930553, Carlos 26/11/26)**: el MISMO `POST …/Recogidas/{pedido}/Anular` {Motivo} vale también si la
  parada ya está Entregada (2), solo para Almacén y Dirección (`PermisosRepartoPropio.PuedeAnularRecogidaMarcada`; los demás grupos del reparto, 403 de
  usted) y si no hay abono de esa recogida (`NotasEntregaCabecera.PedidoAbono`, lo que mira `ServicioAbonosRecogida`; con abono, 409 `RECOGIDA_ABONADA`; si
  no se puede leer, 503). LA REGLA `ReglasParadaRecogida.MotivoNoAnulableMarcada`. Los bultos NR en una furgoneta NO lo impiden. En UNA transacción
  (`RecogidasParadaRepartoSql.AnularRecogidaMarcada`; el UPDATE exige Estado 2 y la nota sin abono con UPDLOCK: si cambia, 409): Cerrado a mano (5),
  DetalleEstado «Recogida anulada (marcada por error): motivo», historia, Modificaciones `RecogidaAnulada` (Nuevo con `MarcadaPorError`), la solicitud
  (#855) Confirmada → Anulada, y un Descargado (Origen Almacen, clave derivada) por cada NR{pedido}-{n} cuyo último movimiento es Cargado/Recogido.
  Después, el aviso de la solicitud anulada y `repartoCambiado` «Parada». Al quedar en 5, leer el NR en Algete ya no crea abono sin «Forzar».
  Las líneas de la nota no se tocan: ya están a -2 (Facturar rutas las procesó al crear la parada), así que ni picking ni Facturar rutas las vuelven a coger.
- **«No se ha recogido» pasa a Almacén, que decide (Carlos 20/11/26)**: con `dbo.RepartoRecogidasNoRecogidas` (`Scripts/RepartoRecogidasNoRecogidas.sql`;
  sin él, NoRecogida cierra como arriba y los endpoints nuevos dan 503) la recogida NO se cierra: el envío queda Incidentado (3) con el mismo DetalleEstado y
  FechaEntrega = `FechaRepartoPropio.FECHA_PENDIENTE_DECIDIR` (31/12/2099: no sale en ningún día, ni en SinCargar; leer su papel da «pendiente de que
  Almacén decida»), fila Pendiente (escrita ANTES que el envío; la lista exige el envío Incidentado de la 14) y campana `RecogidaNoRecogida` a Almacén.
  Contrato de NoRecogida igual. `GET api/RepartoPropio/Recogidas/NoRecogidas` → [{Pedido, CodigoDocumento, EnvioId, Cliente, Contacto, Nombre, Direccion,
  Poblacion, Motivo, Repartidor, FechaHora}]. `POST …/Recogidas/{pedido}/Reprogramar` {Fecha?} → {Pedido, CodigoDocumento, EnvioId, FechaEntrega, Mensaje}:
  la MISMA nota y parada vuelven a Tramitado ese día o, sin él, LA REGLA `ReglasParadaRecogida.FechaReprogramada` (desde mañana, su día de ruta interna
  `DiaRutaInterna` o el siguiente sin `EsFestivoRepartoPropio`); sin repartidor (sus cargas vigentes reciben un Descargado RP Origen Almacen), historia,
  Modificaciones `RecogidaReprogramada` en UNA transacción y `repartoCambiado` «Parada»; fecha pasada 400; no pendiente 409. `Anular` también la cierra
  (fila Anulada). Grupos del reparto (Almacén, Administración, Dirección, Informática).

### Envío que cambia de agencia con el código de barras de la anterior (incidencia 1689, Carlos 15/12/26)
- Caso: envío 252192 (pedido 931899), reenvío del 251667 de GLS, pasado a Reparto propio (14) en Estado 0 con CodigoBarras «61197140252192»
  (el de GLS que calcula `ReenviosEnvio` al crear el reenvío). Tramitar e «Imprimir etiqueta» veían código y lo reimprimían;
  `AgenciaRemotaRepartoPropio.ReimprimirAsync` solo reconoce `RP{número}`: 502 «No se pudo reimprimir la etiqueta» siempre. Anular daba 409
  porque `AnulacionEnvioRepartoPropio` frenaba cualquier envío de `EnviosAgenciaReenvios` (origen o nuevo). Nesto, al borrar, anula antes.
- **Causa, en el PUT** (`ReglaCodigoBarrasCambioAgencia.Decidir`, pura; el único camino de la API que cambia la agencia de un envío que ya
  existe: `ServicioEnvioDesdePedido` no cambia la del pendiente ni la de la ampliación, y no hay SQL con `SET Agencia`): un envío sin tramitar
  (antes y después < Tramitado) que cambia de agencia y trae el MISMO código que tenía:
  - de la 14: se vacía (el RP es nuestro, no está en nadie);
  - de GLS (1 o 5): se vacía solo si NO hay grabación aceptada con ese código en `AgenciasLlamadasWeb` (`CambiosGrabacionGls.DesdeLaBD`: con
    `Agencias:GlsTramitarPorApi` la API graba en GLS SIN pasar a Tramitado, así que un Estado 0 puede estar ya en GLS); grabado o sin poder
    saberlo, se conserva;
  - de CTT, Innovatrans o cualquier otra: se conserva, como antes.
  Si se vacía: `CodigoBarras` = "", fila en `EnviosHistoria` (Campo «CodigoBarras», ValorAnterior el código) y aviso en `Avisos` del PUT. Si
  se conserva: ELMAH «[Código de barras al cambiar de agencia]» (no bloquea nada).
- **Hueco que NO se decide aquí**: un envío de CTT o Innovatrans En curso (albarán real, registrado al imprimir) que se pasa a otra agencia
  por el PUT se queda con el albarán de la anterior y SIGUE VIVO en ella (nadie lo anula allí). Hoy no lo frena nada. Lo mismo un GLS ya
  grabado. Carlos (15/12/26): pedir que se anule antes, pero SIN callejón sin salida (GLS no se anula desde Nesto: `Agencias:GlsAnularPorApi` =
  false, nunca probado; Canteras tampoco; CTT e Innovatrans solo En curso). Propuesta pendiente de su OK: anular allí al cambiar y, si no se puede, confirmar a mano.
- **Rescate de los que ya están así** (`ReglaCodigoBarrasCambioAgencia.EsCodigoAjenoRepartoPropio`, la misma regla en los dos sitios que
  imprimen la etiqueta de la 14): envío de la 14, Estado ≤ En curso, con un código que no es `RP{su número}` → se trata como SIN código.
  - `POST …/{id}/Tramitar`: tras las guardas de siempre (caja del reenvío #870 y retenidos #698/#831), se quita el código (en memoria, con su
    fila en `EnviosHistoria`), se fija su día de reparto (`FijarFechaRepartoPropio`) y sigue el alta normal: RP{número}, bultos, En curso y el
    cierre a Tramitado (`CerrarRepartoPropioSiToca`).
  - `POST …/{id}/ImprimirEtiqueta`: tras sus guardas, llama a ese mismo Tramitar y, si va bien, imprime la etiqueta RP como siempre.
  - `GET …/{id}/EtiquetaZpl` no sirve a la 14 (solo GLS, 400 «se imprime desde Nesto»): no hay nada que rescatar ahí.
- **Anular el NUEVO de un reenvío** (la 14): ahora se puede (vuelve a etiqueta pendiente; no borra nada ni rompe el enlace de
  `EnviosAgenciaReenvios`, y la guarda de la caja #870 sigue actuando al volver a imprimirlo). El ORIGEN sigue con su 409 «tiene un reenvío»
  (`DatosAnulacionEnvioRepartoPropioEF.CONDICION_ORIGEN_REENVIO`; `EsNuevoDeReenvio` solo informativo). El DELETE no cambia (borrar un
  reenvío sigue con su 409). Revisado: ni Novedades 1162 ni #870 dependían de frenar al nuevo (el commit 2f4daf14 lo metió junto al origen
  sin motivo propio).
- Tests: `AnularEnvioRepartoPropioTests` (Incidencia1689_…: PUT GLS → 14 sin grabar, grabado, sin saberlo y CTT con albarán real; Tramitar e
  ImprimirEtiqueta con el código de GLS; el RP propio sigue reimprimiendo; anular el nuevo y el origen; las dos reglas) y
  `AnulacionEnvioRepartoPropioTests` (el lector solo frena al origen).

### Coordenadas de las paradas: CartoCiudad primero y UNA regla de aceptación (incidencia 1699 de Miguel, 16/12/26)
- **Caso**: «C/ Marqués de la Valdavia, 3, HERA BEAUTY», 28012 MADRID. Nominatim (limit=1, sin mirar) daba 40.631983,-4.002992 (Collado
  Villalba, 28400) con Precision «Direccion», y eso usaban el orden sugerido y el fin de ruta. CartoCiudad (IGN, gratis, sin clave) da el
  portal: 40.406293,-3.695782, CP 28012. Medido por Carlos con el GPS de 89 entregas reales: lo guardado (Nominatim) mediana 78 m, p75 808 m,
  13 a más de 300 m; CartoCiudad con el mismo CP, 74 de 89, mediana 16 m, p75 37 m.
- **Orden** (`ServicioGeocodificacion.BuscarDireccion`): 1) CartoCiudad (`GeocodificadorCartoCiudad`); 2) Nominatim con la calle, ahora con
  `addressdetails=1&limit=5` (`GeocodificadorNominatim.LeerCandidatos`); 3) el centro del CP (Nominatim sin calle, como siempre, Precision
  «CodigoPostal»); 4) «NoEncontrada». CartoCiudad no busca el centro del CP.
- **LA regla** (`ReglaAceptacionGeocodificacion`, pura, la misma para los dos): misma provincia (dos cifras) y la MISMA calle siempre
  (palabras sin tipo de vía, artículos ni números, una letra de diferencia en las de 5+; sin tratamientos si así coinciden: «Rubens» =
  «PINTOR RUBENS», «San José» ≠ «San José de Calasanz», «C.C.» cuenta como palabra). Orden: mismo CP y portal exacto > mismo CP y otro portal
  > mismo CP y la vía > otro CP del MISMO municipio con el portal exacto > (solo si la ficha no lleva número) otro CP del mismo municipio con
  la calle. Mismo municipio (`MismoMunicipio`): igual sin tildes ni artículos, o uno es el otro sin su «DE …» final («LAS ROZAS» / «Las Rozas
  de Madrid»), o la última parte cuando el otro no lleva «DE» («VILLALBA» / «Collado Villalba»); «MADRID» no es «Las Rozas de Madrid» ni
  «Torrejón de Ardoz» es «Torrejón de la Calzada». Todo lo demás se rechaza: otra provincia (46035, 01002…), otro municipio, municipios,
  topónimos y centros comerciales. Casos del CP de la ficha distinto del oficial dentro del mismo municipio (28110/28119 Algete,
  28820/28822 Coslada, 28937/28938 Móstoles, 28980/28982 Parla, 28660/28668 Boadilla): se aceptan con el portal exacto.
- **CartoCiudad**: por EL único acceso `Direcciones/ClienteCartoCiudad` (un HttpClient, las URL y el texto «calle número, población» sin
  CP), el mismo que el alta (`FuenteCodigoPostalCartoCiudad`, que sigue con sus 3 s y su comportamiento). El reparto: 10 s por llamada,
  `candidates?limit=10` y una pausa de 0,5 s entre llamadas para todo el proceso. Las vías vienen con lat/lng 0: se pide su ficha
  (`find?id=&type=`, como mucho 2 por dirección) y se toma el vértice central de su geometría.
- **Fuente** (sin columnas nuevas; Precision sigue siendo Direccion/CodigoPostal/NoEncontrada y el #881 la lee igual): «CartoCiudad»;
  «NominatimDefinitiva» (CartoCiudad contestó y no tenía nada aceptable); «NominatimProvisional» (CartoCiudad no contestó en esa pasada);
  «Nominatim» = las de ANTES de este cambio.
- **Cortes**: si CartoCiudad no contesta (error o tiempo agotado), UNA línea en ELMAH «[Geocodificación 1699] …» por pasada, no se le vuelve
  a llamar en esa pasada y se usa Nominatim (Fuente provisional); si Nominatim tampoco encuentra la calle, el centro del CP (provisional);
  y si ni eso, NO se apunta nada (nunca «NoEncontrada» por un corte: la siguiente pasada la reintenta). Si Nominatim no responde, la pasada
  para como antes.
- **Revisión de las antiguas** (`ServicioGeocodificacion.Revisar`, al final del job nocturno `geocodificar-clientes-rutas-propias`, 3:40,
  tope `MAXIMO_REVISION_POR_NOCHE` = 100, las más antiguas primero; eran 268, unas tres noches): las de Fuente «Nominatim» y
  «NominatimProvisional» se vuelven a buscar por el mismo camino y se reescriben con «CartoCiudad» o «NominatimDefinitiva», que ya no se
  revisan (así no hay bucle: cada una una vez, y las provisionales hasta que CartoCiudad conteste). Sin dejar nunca una dirección sin
  coordenadas: si la búsqueda nueva no da la calle (la vieja era Nominatim sin regla, y la nueva búsqueda de Nominatim con la regla la
  rechaza), queda el centro del CP; y si ni eso, las coordenadas de antes como aproximadas (Precision «CodigoPostal»). Si CartoCiudad no
  contesta, la revisión para sin tocar nada (ni pregunta a Nominatim).
- **La carga de la ruta no cambia de velocidad**: GET Envios y POST OrdenSugerido solo leen la caché (`ServicioGeocodificacion.Leer`) y, si
  falta algo, encolan `GeocodificarParadas` (Hangfire, como mucho uno cada 2 min). Las búsquedas van siempre en jobs, con tiempos acotados
  (CartoCiudad 10 s, Nominatim 15 s y su 1 petición/s). La geocodificación inversa de la firma (#770) no cambia.
- Tests: `GeocodificacionCartoCiudadTests` (regla: Valdavia con Madrid/Collado Villalba/Alcobendas, homónimos de otra provincia, Algete
  28110/28119, Las Rozas y Villalba, sin número, centro comercial, homónimos parciales; lectura de CartoCiudad y de Nominatim; orden de
  buscadores; cortes; revisión con tope y sin bucle) y `OrdenSugeridoRepartoTests` (lo de siempre sin CartoCiudad).

### Tramitar por Reparto propio un pedido de otra ruta: se avisa y se deja seguir (sugerencia 1773, 28/12/26)
- Caso (Alfredo): el 16/12/26 se imprimió la etiqueta de la 14 del pedido 933064, de una ruta que no es nuestra. En la 14 imprimir ya tramita; el
  pedido salió al día siguiente por otra agencia y el envío 252439 se quedó tramitado sin cargarse, en «Retrasados».
- **Decisión de Carlos (23/12/26)**: avisar y dejar seguir si el usuario confirma. No se bloquea.
- LA REGLA, pura: `ReglaRepartoPropioRutaAjena` (agencia, ruta, avisa, confirmar → Seguir/Preguntar, y el mensaje). «Ruta nuestra» =
  `RutasRepartoPropio.EsRutaPropia` (parámetro RutasRepartoPropio). Sin pedido o sin ruta legible, no se avisa.
- EL sitio que lo mira: `EnviosAgenciasController.GuardaRutaAjena`, tras la caja del reenvío (#870) y los retenidos (#698) y antes de tocar nada. Lee
  la ruta (`FechaRepartoPropio.RutaDelPedidoAsync`, una lectura) solo con la 14, un envío SIN tramitar y alguno de los dos avisos. Reimprimir un
  tramitado no pregunta: ya se decidió.
- Contrato (aditivo; sin los campos, todo como antes):
  - `POST api/EnviosAgencias/{id}/Tramitar?avisaRutaAjena=true[&confirmarRutaAjena=true]` (en la query, como `yaEstaAqui`: no lleva cuerpo).
  - `POST api/EnviosAgencias/{id}/ConfirmarTramitacion?avisaRutaAjena=true[&confirmarRutaAjena=true]` (el botón «Tramitar» y «Tramitar todos» de Nesto
    sobre un envío En curso). El envío solo se lee si viene alguno de los dos.
  - `POST api/EnviosAgencias/{id}/ImprimirEtiqueta` {Impresora, AvisaRutaAjena, ConfirmarRutaAjena}.
  - `POST api/Almacen/Pedidos/{pedido}/Etiqueta` (Ariadna) {…, AvisaRutaAjena, ConfirmarRutaAjena}: pasa los dos a Tramitar e ImprimirEtiqueta. Con el
    409 el envío queda grabado En curso, sin tramitar; repetir sigue desde él.
  - 409 `REPARTO_PROPIO_RUTA_AJENA` con el sobre de PACKING_INCOMPLETO (`Conflicto409ConCodigoDTO`): `error {code, message, details}`, `Message`,
    `Codigo`, `Mensaje`, `Detalles`; detalles = {Envio, Pedido, Ruta, puedeConfirmar: true}.
- Confirmado: fila en `dbo.Modificaciones` (Tabla «RepartoPropioRutaAjena», Anterior = el envío, Nuevo = {"Pedido":…,"Ruta":"…"}, Usuario), justo
  DESPUÉS de tramitar: si falla, ELMAH y el envío sigue tramitado.
- Nesto: `AgenciaRepartoPropio` manda siempre avisaRutaAjena y `AgenciasViewModel.RegistrarPreguntando` enseña la pregunta (Sí/No, por defecto No).
  Con No, el envío se queda En curso sin tramitar. El botón «Tramitar» (`TramitarUnEnvio`) pregunta lo mismo, también uno a uno en «Tramitar todos».
  Ariadna: con su próxima versión.
- No lo miran el PUT a tramitado ni la etiqueta del reenvío al volver su caja (HaVuelto).
- Tests: `ReglaRepartoPropioRutaAjenaTests`, `AnularEnvioRepartoPropioTests` (Sugerencia1773_…), `ServicioEtiquetaPackingTests` y
  `PasosEtiquetaPackingApiTests`; en Nesto, `AgenciasViewModelRutaAjenaTests`.
