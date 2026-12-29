# Eventos, inscripciones y cupones

Documentación de NestoAPI para Claude, por temas (el índice está en `CLAUDE.md`). Inscripciones, señal, asistencia, paso a gratuito, cupones de evento.
Lo nuevo de este tema se apunta aquí, en su sección o en una nueva; en `CLAUDE.md` solo se toca su línea del índice.

### Eventos: candidatos a invitar, en MODO SOMBRA (NestoAPI#850, 11/11/26)
- Solo se recogen datos (nada visible; cortes 2-4 en la issue). `dbo.EventosCandidatos` (fuera del EDMX, `Scripts/EventosCandidatosSombra.sql`):
  foto por evento + cliente NV + día con características y puntuación `ReglaCandidatosEventos` (`reglas-1`, umbral 0,30, máx. 500) más
  300 de control al azar (semilla por evento y día). El resultado NO se copia: `dbo.vEventosCandidatosResultado`. Distancia: dirección de
  `DireccionesCoordenadas` o centro del CP (`dbo.CentrosCodigosPostales`, `Scripts/CentrosCodigosPostales_GeoNames.ps1`, GeoNames CC-BY)
  a `SedesReparto`. Al crear/anunciar (Hangfire) y job `eventos-candidatos-sombra` 3:15. `GET api/Eventos/CandidatosSombra` (Dirección/Informática).

### Teléfono de la ficha en los inscritos (fleco de la sugerencia 1362, 19/11/26)
- `InscripcionEventoDTO.Telefono` (solo lectura): `Clientes.Teléfono` del cliente/contacto de la inscripción, de la misma consulta por tanda que
  la dirección (`Completar`). La hoja «Imprimir lista» de Nesto usa el de la persona que asiste y, si no, este.

### Evento de pago que pasa a gratuito (Novedades 1233, 12/11/26)
- `PUT api/Eventos/{id}` que deja las dos señales a 0: las Reservadas sin dinero ni documentos pasan a Inscrita / Gratuita (FechaLimitePago
  y FormaPago a NULL, rastro en Modificaciones) y sus enlaces de pago pendientes (cadena de reintentos incluida) se anulan con el UPDATE de
  `AnulacionEnlacesPago`, todo en la transacción del evento (si un enlace ya no está pendiente: 409 y nada cambia). Las Caducadas igual solo si
  caben TODAS en las plazas libres (no las «No podré ir» ni las de un cliente con otra viva). Reglas puras: `ReglasPasoAGratuitoEvento`;
  transición exclusiva `ReglasInscripcionEvento.PuedePasarPorPasoAGratuito` (no está en `PuedePasar`).
- Con alguna pagada, facturada, con lista pasada, cobro, señal, factura del curso, cupón o enlace cobrado/compartido con otro evento: 400 como
  antes (todo o nada). Nunca se deshacen facturas ni cupones. La respuesta trae `InscripcionesConvertidasAGratuitas`, `InscripcionesRecuperadas`,
  `CaducadasSinRecuperar`, `EnlacesPagoAnulados` y `MensajePasoAGratuito`.
- Un cobro tardío del enlace de una Inscrita no la paga ni factura: ELMAH + aviso de pago fuera de plazo a Administración. Los jobs de aviso,
  liberación y caducidad se saltan los eventos que hoy son gratuitos. `CrearEvento` con productos requeridos y sin importes nace 0/0.

### Anular una inscripción sin pagar con su enlace de pago (Carlos 16/12/26, «que se anule, pero preguntando primero al usuario»)
- Caso: dos enlaces hechos con el precio viejo; al anular la inscripción, el enlace seguía Pendiente y la clienta lo podía pagar.
- `DELETE api/Eventos/Inscripciones/{id}?anularEnlace=true` (ADITIVO: sin el parámetro, exactamente lo de antes; Nesto viejo y TNV no lo mandan).
  La CLIENTA con su token (TNV) no necesita el parámetro: su enlace se anula siempre y sin preguntar (Carlos 16/12/26), también en las
  versiones de la app ya instaladas; si es compartido, `MensajeParaLaClienta` en `Avisos` y la app lo enseña.
  Con él: inscripción y enlace en UNA transacción por `UnidadDeTrabajo.TodoONadaAsync` (`AnulacionInscripcionConEnlace.cs`, seams
  `EnTransaccion` y `AnularEnlacesPago`), con EL UPDATE de `AnulacionEnlacesPago` (el del paso a gratuito y «Anular enlace»): la cadena entera
  (original y reintentos pendientes, `ReglasPasoAGratuitoEvento.SeAnula`). Rastro de cada enlace en Modificaciones (Tabla PagosTPV,
  `TextosModificacion`) con el usuario real y motivo automático «Anulada la inscripción N del evento …».
- Regla pura `ReglaAnularEnlaceInscripcion.Decidir`: Autorizado en la cadena (al leer, o el UPDATE no lo encuentra pendiente) → 409
  `ENLACE_PAGO_PAGADO` y nada cambia; inscripción ya pagada con el parámetro → 409 (sin él, el 400 de siempre); compartido con otra
  inscripción sin anular (`CompartidoCon`, NestoAPI#691, pedido de cursos; caducadas y gratuitas también cuentan) → solo la inscripción;
  denegado/anulado/devuelto sin nada pendiente → solo la inscripción («no hacía falta»); sin enlace → solo la inscripción.
- Permiso: quien puede anular la inscripción (cualquiera de la casa o la propia clienta desde la tienda) anula su enlace por esta vía; `POST
  api/Pagos/{id}/Anular` (Administración) no cambia.
- Respuesta: `ResultadoEnlacePago` (Anulado/Compartido/NoPendiente/SinEnlace), la frase en `Avisos` y `EnlacePagoCompartidoCon`. En las listas
  (del evento y del cliente), junto a `UrlPago`: `ImporteEnlacePago` (misma consulta) y `EnlacePagoCompartidoCon` (UNA consulta más por lista,
  solo si hay enlaces que se pueden pagar).
- Nesto: si `UrlPago` (enlace que se puede pagar), segunda pregunta Sí/No con `ShowConfirmationAnswer` («Esta inscripción tiene un enlace de
  pago de 120,00 € sin pagar. ¿Anula también el enlace? …»); compartido, no se ofrece y se explica en la primera; al terminar, qué se ha
  anulado (`TextosAnularInscripcion`). Con una API anterior el parámetro se ignora y Nesto dice que el enlace NO se ha anulado.
- Pendiente fuera de aquí: NestoApp y la tienda (TNV) siguen llamando sin el parámetro (el enlace se queda pendiente como antes).

### Cambiar la forma de pago de una inscripción sin pagar (sugerencia 1777, 28/12/26)
- Caso: Lidia quería pasar una inscripción de tarjeta (enlace pendiente) a transferencia y había que anularla y volver a inscribir. Decisión de
  Carlos (23/12/26): se puede cambiar MIENTRAS NO ESTÉ PAGADA, anulando su enlace de pago si lo tiene.
- `PUT api/Eventos/Inscripciones/{id}/FormaPago` { FormaPago, GenerarEnlacePago?, Correo?, Ensayo? } (`CambioFormaPagoInscripcion.cs`, regla pura
  `ReglaCambiarFormaPagoInscripcion.Decidir`). Cualquiera de la casa, como anular; el cliente de la tienda online, 403. Ensayo = true no cambia
  nada y contesta lo que pasaría (con los mismos 400 y 409).
- Solo Reservada y de pago. Pagada (o facturada, o con la asistencia pasada) → 409 `INSCRIPCION_YA_PAGADA`; anulada, caducada o gratuita → 400.
  Enlace cobrado (al leer, o el UPDATE ya no lo encuentra pendiente) → 409 `ENLACE_PAGO_PAGADO`; compartido con otra sin anular → 409
  `ENLACE_PAGO_COMPARTIDO`. Con un 409 no cambia nada. La misma forma: 200 «Ya tenía esa forma de pago.», salvo tarjeta con `GenerarEnlacePago` y
  sin ningún enlace pendiente en su cadena, que genera uno.
- UNA transacción (`EnTransaccion` → `UnidadDeTrabajo.TodoONadaAsync`): relee el estado con UPDLOCK (`RepositorioCobroSenalCaja.SQL_ESTADO`, por si
  se está cobrando en Cajas), anula la cadena del enlace con el MISMO núcleo que anular la inscripción (`LeerEnlaceDeLaInscripcion`,
  `AnularEnlacesConRastro`), cambia la forma y deja el rastro (Modificaciones, Tabla `InscripcionFormaPago`, «{id}: Tarjeta» → «Transferencia»).
  El último día para pagar NO cambia.
- El enlace nuevo, con el mismo método que inscribir (`IniciarEnlacePago`, la señal de su modalidad), DESPUÉS de confirmar: si falla, el cambio
  queda hecho, va a ELMAH y se dice en `Avisos`.
- `PagoTPVId` se CONSERVA al pasar a transferencia o efectivo (si la clienta ya tenía Redsys abierto y paga, la inscripción se reconoce). Por eso
  las listas y los avisos de pago solo dan el enlace si `PagaConEnlace` (forma Tarjeta o sin indicar) y se puede pagar: antes los avisos no
  miraban el estado del enlace. Al generar uno nuevo se sobrescribe: un pago tardío del viejo quedaría solo en el extracto.
- El rastro va por SQL (`ApuntarModificacion`), no por EF: `Modificaciones.Usuario` es Computed en el EDMX y EF dejaba la cuenta del servidor.
  Corregido también en «anular la inscripción con su enlace», que hasta el 28/12/26 no guardaba el usuario real.
- Nesto: «Cambiar forma de pago…» en los inscritos (botón y menú), con diálogo para elegir la forma y Sí/No que dice lo que va a pasar.

### Lista de asistencia: eventos online y lista sin nadie marcado (NestoAPI#908, Masterclass Rosácea 24/11/26)
- LA REGLA (pura) `ReglasListaAsistencia` (`Infraestructure/Eventos/ListaAsistenciaEvento.cs`). Evento ONLINE (`FormatosEvento.EsOnline`; el Mixto
  sí pasa lista): `POST api/Eventos/{id}/Asistencia` → 400 `LISTA_EVENTO_ONLINE` sin tocar nada; al día siguiente el job de siempre
  (`DarPorAsistidosSinLista`) da por asistidas a las pagadas (las «No podré ir», No asistió, como siempre) y su correo a la tienda dice «Evento
  online: no se pasa lista» (no «nadie ha pasado lista… pasen lista»). `EventoDTO.SePasaLista` y `TextoListaAsistencia` (solo lectura, «Evento
  online: todas las inscritas pagadas se dan por asistidas.»). Cualquier evento: guardar la lista con inscritas pagadas y NINGUNA marcada → 409
  `LISTA_SIN_ASISTENTES` (details `perderanElCupon`) salvo `AsistenciaEventoDTO.Confirmar` = true. «Muy pocas respecto a las inscritas»: sin umbral
  decidido, no se pregunta. Gemela en Nesto.

### La señal de un evento se cobra en Cajas (caso del cliente 33895, Carlos 19/11/26)
- `GET api/Eventos/Inscripciones/SinPagar?cliente=&empresa=1`: reservas (Reservada/Caducada, de pago, evento de hoy en adelante) con `Importe`
  (la señal), `Documento` INS{id}, `Cobrable`/`Motivo` (`ReglasCobroSenalCaja.MotivoNoCobrable`: señal de #591, propuesta de #615 sin confirmar,
  enlace cobrado, pedido de cursos #691, o `IConfirmadorSenalEvento.MotivoNoFacturaSolo`: interruptor apagado / no automatizable) y `CobroYaApuntado`.
- `POST api/Eventos/Inscripciones/{id}/CobroCaja` {FormaPago EFC|TAR|TRN, Importe, CuentaCobro?, Fecha?, Diario?, Delegacion?, FormaVenta?,
  ConceptoAdicional?} (`ServicioInscripcionesEventos.CobrarSenalEnCaja`, `Infraestructure/Eventos/CobroSenalCaja.cs`): importe ≠ señal → 400 (entera o
  nada); tiendas efectivo/tarjeta, Administración/Dirección también transferencia (`PermisosEventos.PuedeCobrarSenalEnCaja`). En UNA transacción
  (`RepositorioCobroSenalCaja.Registrar`, applock por inscripción, estado releído): cobro a cuenta «INS{id}» = los apuntes de un cobro a cuenta de Cajas
  (`ConstructorApuntesCobroSenalCaja`, prdContabilizar por el núcleo de siempre), anula el enlace pendiente y deja la inscripción Pagada; si ya hay cobro
  INS{id} no lo repite. Después, `TrasPagar` (el corte 2 de siempre): pedido + factura exenta, `LiquidadorSenalCurso` liquida el cobro INS{id} contra el
  efecto (LIQUIDADA) y cupón. Relanzar = terminar sin cobrar otra vez. Rastro en Modificaciones (Tabla `CobroSenalCaja`).
- «Marcar pagada» (y inscribir ya pagada): solo Administración/Dirección/Informática (`PuedeMarcarPagadaAMano`, 403 de usted). Facturar a mano y la
  asistencia siguen con `PuedeMarcarPagada`. POST/PUT PedidosVenta con la referencia del curso de un evento vivo (sin EventoId; en el PUT, líneas nuevas):
  aviso `CursoVendidoAMano` (POST en `AvisosGrabacion`), se guarda igual. Nesto: Cajas › Cobros enseña las reservas; Marcar pagada oculto a las tiendas.

### Datos de la transferencia de una inscripción (NestoAPI#887, duda de Paloma, novedad 1421; Carlos 23/11/26)
- `GET api/Eventos/Inscripciones/{id}/DatosTransferencia` (solo lectura; la casa: cliente de la tienda 403; 404 sin inscripción; 409 si no es una reserva
  —Reservada— de pago; 400 si la empresa no tiene cuenta) → {InscripcionId, EventoId, Evento, Empresa, Cliente, Contacto, Iban, Titular, Concepto «Cliente
  29606 - INS123» (el documento del cobro en Cajas), Importe (la señal según la modalidad), Texto (una línea por dato, para pegar), Recordatorio («Cuando
  llegue la transferencia, Administración apunta el cobro en Cajas › Cobros (documento INS123).»: para quien copia, no va en el Texto)}. Como el del pedido
  de prepago (sugerencia 396): IBAN y beneficiario de `LectorDatosPagoEmpresa`. LAS REGLAS (puras) `ReglasDatosTransferenciaInscripcion`
  (`Infraestructure/Eventos/DatosTransferenciaInscripcion.cs`).
- Los avisos de plazo de pago (`RecordatorioEventosJobsService.CorreoPago`) y de evento lleno (`PlazasLlenasEventosJobsService.CorreoAviso`) de una reserva
  por transferencia sin enlace dicen ahora beneficiario, IBAN, importe y concepto (`ReglasInscripcionEvento.ComoPagarSinEnlace(forma, datos)`) en vez de
  «si no tiene los datos de la cuenta, pídanoslos»; sin cuenta o si falla la lectura, lo de siempre (nunca rompe el aviso). Gemela Nesto: botón
  «Copiar datos de transferencia» junto a «Copiar enlace» en los inscritos.

### Enlace de la reunión y dosier en PDF en UN correo, dos días antes (NestoAPI#895, sugerencia 1427 de Pilar, OK de Carlos 24/11/26)
- Ya existían: el enlace en su campo `Eventos.EnlaceOnline` (#875, `EnlaceOnlineEventos.cs`, el recordatorio de las 10:00 lo lleva a las online y se
  manda al inscribirse tarde) y el dosier en PDF (sugerencia 1332, `DosierEventos.cs`, `dbo.EventosDosier` + marca `EventosInscripciones.DosierEnviado`,
  `Scripts/EventosDosier.sql`), que salía 2 HORAS antes de empezar en un correo aparte. Lo de #895: el dosier sale DOS días antes y en el MISMO correo
  que el enlace, para poder imprimirlo con tiempo. Sin script nuevo.
- A quién: `ReglasDosierEvento.LoRecibe` = las formalizadas (pagadas, facturadas o inscritas en un gratuito, sin «No podré ir»; también «Asistió»): una
  reserva sin pagar no. Una sola vez por inscripción (la marca `DosierEnviado`, apartada con un UPDATE condicional antes de mandar; si el correo falla,
  se suelta).
- Cómo: el recordatorio de las 10:00 (`RecordatorioEventosJobsService`, eventos de dentro de 1-2 días) lleva el dosier ADJUNTO («Le adjuntamos el
  dosier del evento, en PDF, para que pueda imprimirlo con tiempo.») si la inscripción no lo tiene (`DependenciasRecordatorioEventos.Dosieres`,
  `DosierDe`, `ReservarDosier`); igual el recordatorio que sale al inscribirse o pagar tarde o al poner el enlace tarde (`EnlaceOnlineEventosJobs`).
  El job `eventos-dosier` (cada 15 min, 7:00-21:45 Madrid) mira ahora los eventos de hoy y de los dos días siguientes y manda, desde las 10:30 de dos
  días antes (`ReglasDosierEvento.MomentoEnvio`, `DIAS_ANTES_DOSIER`, `HORA_ENVIO`), a quien el recordatorio no se lo llevó (recordatorio apagado
  —interruptor Eventos:RecordatorioAsistencia—, dosier subido después, correo que falló); ese correo también lleva el enlace a quien se conecta
  (`ReglasDosierEvento.Correo` con forma y enlace) y dice «que es el miércoles 18 de noviembre a las 17:00, online» (el mismo día, «que empieza hoy…»).
  Al inscribirse o quedar pagada con el evento a menos de dos días: el recordatorio con enlace y dosier si es online y el recordatorio está encendido;
  si no (presencial, o apagado), el dosier solo (con el enlace si lo lleva) por `DosierEventosJobs.AlInscribirse`. Sin hora de inicio, sin dosier
  (como antes). Sustituir el dosier con «reenviar» sigue igual (versión actualizada a quien tenía el anterior).
- Nada se manda si el evento no tiene dosier (el recordatorio sale como antes) ni enlace a quien no se conecta. `EnvioPrevisto` del dosier = dos días
  antes a las 10:30. Gemela Nesto: el texto «sale solo dos días antes, con el recordatorio» junto al dosier del evento (hoy dice «2 horas antes»).
- Abierto para Carlos: si el recordatorio de las 10:00 sigue apagado en producción, el dosier sale igual a las 10:30 con el enlace (un correo), pero
  sin los botones de confirmar asistencia; y la app (TNV) no recibe el dosier (solo el correo).

### Cupón de evento adelantado por excepción (NestoAPI#885, 23/11/26)
- `POST api/Cupones/{codigo}/Adelantar` {Motivo 1..500} → 200 `CuponDTO`: un cupón de Origen «Evento» que hoy está Emitido (vale desde el día
  del evento) pasa a valer desde HOY (`ValidoDesde` = hoy y Estado Activo; ni importe, ni caducidad, ni inscripción ni factura). 400 sin motivo,
  404, 409 `CUPON_NO_SE_PUEDE_ADELANTAR` si ya vale, está usado, anulado, caducado o no es de evento (`ReglaAdelantarCupon.MotivoNoAdelantable`).
  UN lote con transacción (`RepositorioCupones.SQL_ADELANTAR`, UPDATE condicionado): el cupón y la fila de Modificaciones (Tabla `CuponAdelantado`,
  JSON con código, empresa, cliente, contacto, importe, ValidoDesde anterior y nuevo, usuario y motivo). Después, campana de Nesto a Administración
  (`AvisadorCuponAdelantado`, tipo `CuponAdelantado`; nunca rompe). Sin cambios de esquema.
- LA REGLA de permisos (pura, `ReglaAdelantarCupon` en `Infraestructure/Cupones/AdelantarCupon.cs`): Dirección siempre (sin leer nada); si no,
  la fila PROPIA de ParametrosUsuario empresa 1 `Cupones.PuedeAdelantar` (sin «(defecto)», no se crea al leer): «1» = cualquier cliente,
  «Equipo» = solo si `Clientes.Vendedor` del cliente/contacto del cupón (sin contacto, el principal) es él o de su equipo (`VendedoresEquipoString`;
  su vendedor = claim «Vendedor» o parámetro «Vendedor»). Sin permiso, 403; cliente de la tienda, 403.
- `CuponDTO.SePuedeAdelantar` en GET por código y en los del cliente: solo se miran permisos si hay algún Emitido de evento (una comprobación por
  petición; con «Equipo», una lectura de vendedores por empresa). X-API-KEY o cliente: false.
- Espejo de PrestaShop (#614): si el cart_rule está Activo allí, el adelanto pone `EspejoPendienteDesde` y `HayQueSincronizar`/`SQL_PENDIENTES`
  vuelven a mandar entero (PUT con el date_from nuevo) un Activo marcado pendiente; se intenta en el acto y, si falla, el job de cada 15 min.
- **Quién lo adelantó y aviso si no asiste (NestoAPI#910, para NestoApp#297, 26/11/26; sin script)**: `CuponDTO.Adelantado` (bool),
  `AdelantadoPor` (usuario sin dominio) y `AdelantadoEl` (fecha y hora) en GET por código y en los del cliente: del rastro «CuponAdelantado» de
  Modificaciones (no hay columnas), UNA lectura por petición (`LeerRastrosAdelanto`: Tabla + Fecha ≥ la emisión más antigua de los cupones de evento
  de la respuesta) y solo si hay alguno de evento; LA REGLA `ReglaAdelantarCupon.Adelantos` (el último por código; usuario del JSON). Si falla,
  ELMAH y sin esos datos. «No asiste» = la inscripción pasa a «No asistió» (la lista guardada sin marcarla, o el job del día siguiente con las «No
  podré ir»), es decir, `ServicioCupones.AplicarAsistencia` con false: si su cupón estaba adelantado, push de NestoApp `CuponAdelantadoSinAsistir`
  (`AvisadorCuponAdelantadoSinAsistir`: al vendedor del cliente —Clientes.Vendedor del contacto o el principal— y a su jefe de equipo,
  `JefeEquipo`; Datos tipo, empresa, cliente, contacto, codigo, importe, evento; texto de usted con el evento, el importe, quién lo adelantó y
  si se anuló o ya está usado en el pedido N). UNA vez por cupón: fila «CuponAdelantadoSinAsistir» (Anterior = el código) en Modificaciones
  (`AnotarAvisoSinAsistir`, INSERT … WHERE NOT EXISTS); volver a pasar la lista no repite. El cupón no se toca más de lo de siempre (anulado si no
  estaba usado; usado, ELMAH como antes). Nunca rompe la lista.

### Un cupón nunca puede superar al pedido (caso del pedido 931694, Carlos 27/11/26: «Sí, cierra el hueco»)
- El hueco: desde el 29/10/26 el mínimo es el del evento y los 21 cupones emitidos tenían `PedidoMinimo` = 0. El cupón EV-2611-WGMB (100 €) entró en
  el 931694 con 62,87 € de productos IVA incluido → pedido en −28,65 € (factura negativa). Otro cliente quiso lo mismo con 62,35 €.
- LA REGLA, en el único sitio (`ReglasCupon.PedidoMinimo(importe, guardado)`): el mínimo efectivo es el MAYOR entre `PedidoMinimoSinTope` (el guardado;
  NULL = el doble, como antes) y el propio importe del cupón. 100 € con mínimo 0 → 100 €; con mínimo del evento 150 → 150; los antiguos (doble) no cambian.
  Sigue siendo IVA incluido y solo productos (ni cursos ni portes). La emisión no cambia: se guarda lo del evento y el tope se aplica al leer.
- Lo heredan: POST/PUT de PedidosVenta (`ServicioCanjeCupones.Comprobar`), el carrito de TNV (`CarritoCupones`) y de PrestaShop (`ComprobarCarrito`), el
  `CuponDTO.PedidoMinimo` y `Mensaje` (Nesto/NestoApp calculan «faltan…» con ese mínimo), el cart_rule del espejo (`minimum_amount`), el push y el correo
  de emisión, y el picking (`CuponesPicking`: la línea del cupón solo sale con la entrega que llega al mínimo → no hay factura negativa por partes).
- Mensaje de `CUPON_PEDIDO_MINIMO` cuando manda el importe (`MensajeCuponSuperaAlPedido`, details `cuponSuperaAlPedido` = true): «El cupón EV-2611-WGMB
  es de 100,00 € y este pedido lleva 62,87 € en productos (IVA incluido, sin contar cursos ni portes). El cupón se usa de una vez y no puede superar al
  pedido: guárdelo para un pedido de 100,00 € o más. No caduca hasta el 24/05/2027.» Si manda el del evento, el de siempre («Para usar el cupón…faltan…»).
- Pedidos que YA lo llevaban: si el cupón está Usado en ESE pedido con `FechaUso` anterior a `ReglasCupon.INICIO_TOPE_IMPORTE_CUPON` (27/11/26: el día de la decisión; los usados ese día ya cumplían la regla), en ese
  pedido vale el mínimo de antes (`PedidoMinimoEnElPedido`): el PUT del 931694 se sigue guardando, su picking sale como antes y su DTO enseña 0. Añadir un
  cupón (línea nueva en el guardado) siempre con la regla; y uno aplicado desde el 27/11 tampoco deja bajar el pedido por debajo del cupón quitando
  líneas (el mínimo se mira en cada guardado). Hueco aceptado: un cupón añadido el 27/11 tras publicar queda como «de antes».
- Portes (incidencia 1537, 01/12/26): el cupón no resta de la base del mínimo de portes en ningún camino (guardado, detalle del pedido y
  picking), salvo que su tipo lo diga (`Cupones.ReduceBasePortes`, por defecto 0). Ver «El cupón no hace pagar portes» en `pedidos-venta.md`.
- Los cart_rule ya activos en PrestaShop siguen con su `minimum_amount` viejo hasta que se vuelvan a espejar (la tienda pregunta igualmente a
  `ComprobarCarrito`). No se reenvió ningún correo: el texto nuevo es para los próximos.

### Cupones pendientes por vendedor: la pestaña «Cupones» de Rapports (sugerencia 1539, OK de Carlos 01/12/26)
- Calca la pestaña «Cheques regalo» (`GET api/ChequesRegalo/Resumen` y `/Pendientes`, `ChequesRegaloController` +
  `Infraestructure/ChequesRegalo/EstadisticaChequesRegalo.cs`): mismas formas, mismos permisos. Código: `CuponesController` +
  `Infraestructure/Cupones/EstadisticaCupones.cs` (`ReglasEstadisticaCupones`, `ServicioEstadisticaCupones`, `RepositorioEstadisticaCupones`).
- Permisos (los del cheque, `IServicioVendedoresVisibles`): con `vendedor`, 403 si no lo puede ver (`PuedeVer`); sin él, Dirección todos, jefe
  de ventas su equipo, el resto el suyo (`LeerVisibles`). Token con claim «cliente», 403. 403 con el texto «Solo puedes ver los cupones de tu
  vendedor o de los vendedores de tu equipo.».
- Dueño del cupón: `Clientes.Vendedor` (estética) del contacto del cupón o, si no tiene o ya no existe, del principal. Sin vendedor → fila «(sin vendedor)».
- **`GET api/Cupones/Resumen?vendedor=&desde=&origen=&empresa=1`** (todos opcionales; `desde` = FechaEmision ≥ ese día; `origen` = `Evento`
  o `Manual`; sin ellos, todos los cupones de la empresa) → `ResumenCuponesDTO` { `Desde`, `Origen`, `Vendedores`: [fila], `Total`: fila }.
  Fila (`ResumenCuponesVendedorDTO`): `Vendedor`, `Nombre`, `Emitidos` (= Usados + Pendientes + Caducados; los anulados aparte), `Usados`
  (= EnPedido + Servidos), `EnPedido`, `Servidos`, `Pendientes` (incluye `AunNoValen`), `AunNoValen`, `Caducados`, `Anulados`,
  `ImportePendiente` (IVA incluido, de los Pendientes). Con visibles salen todos aunque no tengan ninguno; ordenadas por nombre. Sin
  campaña: nunca 404 (si no hay cupones, filas a 0).
- **`GET api/Cupones/Pendientes?vendedor=&todos=false&desde=&origen=&empresa=1`** → `[CuponPendienteDTO]`, el que caduca antes primero (luego
  vendedor y nombre): `Id`, `Codigo`, `Empresa`, `Cliente`, `Contacto`, `Nombre`, `PersonaContacto`, `Direccion`, `CodigoPostal`, `Poblacion`,
  `Provincia`, `Telefono` (tal cual la ficha, con «/»), `Vendedor`, `NombreVendedor`, `Estado` (`Pendiente` | `AunNoVale`; con todos=true también
  `EnPedido`, `Servido`, `Caducado`, `Anulado`), `SePuedeUsar`, `AunNoVale`, `Importe`, `PedidoMinimo` (el de hoy, `ReglasCupon.PedidoMinimo`),
  `Origen`, `EventoId`, `Evento` (título), `FechaEvento`, `ValidoDesde`, `Caducidad`, `DiasParaCaducar` (0 = hoy es el último día; 0 en los no
  pendientes), `Adelantado` (de evento y `ValidoDesde` < día del evento, #885), `FechaEmision`, `UsadoEnPedido` (solo usados),
  `FechaUltimoContacto`, `DiasDesdeUltimoContacto`, `FechaUltimoIntento` (rapports T/V/W, como el cheque).
- LA REGLA (pura) `ReglasEstadisticaCupones.Clasificar`: sobre `ReglasCupon.EstadoEfectivo` (no se reescribe la vigencia): Emitido → AunNoVale,
  Activo → Pendiente, Usado → EnPedido si está en un pedido de Nesto con la línea sin servir y sin `FacturaUso`, si no Servido (también el gastado
  en PrestaShop sin pedido), Caducado, Anulado. El usado cuyo pedido ya no tiene la línea, Pendiente (libre, como siempre).
- UNA consulta (`RepositorioEstadisticaCupones.SQL_CUPONES`: `RepositorioCupones.LISTA_COLUMNAS` + `ORIGEN`, tolerante a las columnas opcionales,
  más ficha, vendedor, persona de contacto y rapports) y el reparto en memoria, como el cheque; sin la tabla, nada. Sin script.

## Pasar el curso a cupón con IVA (02/12/26)
- Por qué (Carlos 02/12/26): una clienta quiere desgravarse el IVA: «que abonemos los 100 € del curso y carguemos los 82,65 € del cupón, que en
  su extracto da cero». Contradice A PROPÓSITO el «nunca rectificativa» del modelo fiscal de #610 (curso exento + cupón como descuento comercial).
  Cuesta el IVA de la factura nueva (Nueva Visión ingresa ese IVA, que antes no ingresaba). La consulta al asesor (¿el cupón es descuento comercial
  o anticipo de bienes?) SIGUE ABIERTA. Decisión: construido y encendido, sin interruptor.
- **`POST api/Eventos/Inscripciones/{id}/PasarCursoACupon?ensayo=true|false`** (por defecto `ensayo=true`: no escribe nada) →
  `ResultadoCursoACuponDTO` {InscripcionId, Ensayo, YaHecho, Estado (null/EnCurso/Hecho/Error), Evento, Cliente, Contacto, FacturaCurso {Empresa,
  Pedido, Numero, Serie, Fecha, Importe}, Rectificativa {Empresa, Pedido, Numero (null en el ensayo), Serie (RC), Importe −señal}, FacturaCupon
  {…, Serie NV, Producto (`ReglasCupon.ProductoCupon`), Texto, Base, PorcentajeIva, Iva, PorcentajeRecargo, Recargo, Total}, Extracto
  {EstadoLiquidacion Pendiente/Liquidada/SinLiquidar, ImporteRectificativa, ImporteFacturaCupon, QuedaPendiente, Texto}, Cupon {Codigo, Importe,
  Estado, UsadoEnPedido, FacturaUso, Texto}, Aviso («El curso deja de facturarse exento y pasa a llevar IVA: Nueva Visión ingresa X € de IVA que
  antes no ingresaba.»), Mensaje}. Código: `Infraestructure/Eventos/CursoACupon.cs` (LAS REGLAS puras `ReglasCursoACupon`, `ServicioCursoACupon`)
  y `CursoACuponSql.cs` (`LectorCursoACupon`, `PasosCursoACupon`).
- Permiso (`ReglasCursoACupon.PuedePasar`): Almacén (Facturación), Facturación, Administración, Dirección e Informática; cliente de la tienda nunca.
  403 `CURSO_A_CUPON_SIN_PERMISO`. 404 sin inscripción. 409 (`MotivoNoProcede`, ensayo incluido): `SIN_FACTURA` (EventosInscripcionesCurso no
  Facturada), `SIN_CUPON` (no reembolsable, gratuita), `FACTURA_YA_CORREGIDA`
  (LinFacturaVtaRectificacion o RectificativaPendiente; en la factura de la plantilla #691, por SU línea), `IMPORTES_DISTINTOS` (curso ≠ cupón),
  `CLIENTE_SIN_IVA`, `OCUPADA`, `RECTIFICATIVA_A_MEDIAS`. 503 `CURSO_A_CUPON_SIN_SCRIPT` sin la tabla (nada cambia). Fallo de un paso: 400 `CURSO_A_CUPON_ERROR`.
- Pasos (patrón de reintentos seguros de la facturación del curso: `prdCrearFacturaVta` abre su transacción y Verifactu va por HTTP, así que NO
  hay una transacción común; nada se encola ni abre otra conexión dentro de una): candado en `dbo.EventosCursoACupon` (`Scripts/EventosCursoACupon.sql`)
  → 1) rectificativa por `GestorCopiaPedidos.CopiarFactura` (InvertirCantidades, albarán y factura, serie RC, vinculaciones, datos fiscales de la
  original y Verifactu: lo de siempre; comentario con la marca «[Curso pasado a cupón, inscripción N]») → 2) pedido NV creado directo (como
  `CreadorPedidoCurso`) con UNA línea del producto del cupón en positivo, contado, la forma de pago del curso, periodo normal, apuntado en la fila
  en su misma transacción → 3) factura por `FacturadorPedidoCurso.Facturar` → 4) liquidación del efecto de la RC (−) contra el de la NV (+) por
  `ServicioLiquidarEfectos` (prdLiquidar, sin tocar procedimientos); sin los dos efectos o de empresas distintas, `SinLiquidar` + correo a
  Administración → 5) Hecho + fila en Modificaciones (Tabla `CursoPasadoACupon`, Anterior «INS{id}|empresa|factura», Nuevo JSON) en un lote.
  Repetir: `YaHecho` sin tocar nada. Al retomar tras un fallo: lo apuntado no se repite; sin RC apuntada se adopta la que ya rectifique la factura y,
  si quedó un pedido de rectificativa sin facturar con la marca, 409 (no se abona dos veces).
- VÍA ACOTADA del cupón en positivo: el pedido NV no pasa por POST/PUT de PedidosVenta, así que no pasa por `ServicioCanjeCupones` (uno por pedido,
  mínimo, reserva) y se factura al momento (ni picking ni PUT). `ApuntarFacturaDeUsoCupon` no encuentra cupón usado en ese pedido. EL CUPÓN NO SE
  TOCA (ni la anulación de #613 ni nada: el servicio solo lee `IRepositorioCupones`; test expreso, canjeado y sin canjear).
- Cuadre (`ReglasCursoACupon.FacturaCupon`): la base es la del cupón (`ReglasCupon.PrecioLinea` con el IVA y el RE de la ficha, a 2 decimales con
  `RoundingHelper`); si el céntimo de al lado da la señal exacta, ese. 50 € → 41,32 + 8,68 = 50,00; 60 € → 49,59 + 10,41 = 60,00; con RE, 100 € →
  79,24 + 16,64 + 4,12 = 100,00. **100 € al 21 % no cuadra con ninguna base** (82,64 + 17,35 = 99,99; 82,65 + 17,36 = 100,01): sale 99,99 (el mismo
  céntimo que ya descuenta el cupón: su línea es −82,64) y tras liquidar quedaba −0,01 € a favor de la clienta en la rectificativa: desde el
  02/12/26 ese céntimo se REGULARIZA en el mismo paso (viñeta siguiente). Con RE, 60 € tampoco cuadra (47,54 → 59,99; 47,55 → 60,01).
- **El céntimo se regulariza como redondeo (Carlos 02/12/26, la «opción 2» de abajo)**. La factura NO se toca (sigue saliendo por 99,99). Paso
  4b de `ServicioCursoACupon.Pasar`, tras liquidar y antes de terminar, solo con `EstadoLiquidacion = Liquidada`: si total − señal ≠ 0 y no pasa
  de `ToleranciaRedondeoCobro.MAXIMA` (0,05 €, la de #824: `ReglasCursoACupon.SeRegulariza`), `PasosCursoACupon.Regularizar` lee el efecto
  que se queda con el céntimo (el de la RC si queda a favor de la clienta, el de la NV si quedaría a cobrarle; por su `Nº Orden` de la fila) y
  contabiliza dos líneas (`ReglasCursoACupon.LineasRegularizacion`, pura): la del cliente, TipoApunte 3, que LIQUIDA ese efecto (Debe 0,01 en
  la RC / Haber 0,01 en la NV, con su documento, efecto, delegación, forma de venta y de pago), y la de Regularización de saldo al lado
  contrario: Haber de **75900004** (ingreso) si queda a favor de la clienta, Debe de **65900004** (gasto) si quedaría a cobrarle (como #824).
  Diario `_CobrosTPV` (el que ya usa #824 con esas cuentas; no se estrena diario). Por `IContabilidadService.CrearLineasYContabilizarDiario`,
  que abre SU contexto y SU transacción: no hay ninguna abierta (nada dentro de un `TransactionScope`). Idempotente: si el efecto ya no tiene
  nada pendiente (intento anterior) no se contabiliza otra vez; si tiene otro importe, no se toca. Rastro: la marca «Regularizado 0,01 € como
  redondeo (cuenta 75900004, asiento N).» en `EventosCursoACupon.Mensaje` (sin columnas nuevas: el script de la tabla es de hoy) y
  `Regularizacion {Importe, Cuenta, Asiento}` en el JSON de Modificaciones. NUNCA hace fallar el paso: si supera la tolerancia, el efecto no
  tiene lo esperado o falla el asiento, queda como antes (el céntimo en el extracto), la fila lo dice en `Mensaje`, ELMAH si es excepción y
  correo a Administración; el paso termina Hecho. Sin liquidar (`SinLiquidar`), no se regulariza: lo hace Administración a mano con todo.
- Respuesta (aditivo en `Extracto`): `QuedaPendiente` pasa a 0 cuando se regulariza (o se regularizará, en el ensayo); `Regularizado` (en
  positivo), `CuentaRegularizacion`, `AsientoRegularizacion` (null en el ensayo) y `TextoRegularizacion`: en el ensayo «La factura sale por
  99,99 €: el céntimo de diferencia con el abono se regulariza como redondeo.» (también en `Mensaje`), hecho «… se ha regularizado como redondeo
  (asiento N, cuenta 75900004).», por encima de la tolerancia «… supera la tolerancia de redondeo (0,05 €): no se regulariza y queda en el
  extracto.». 50 € (cuadra): nada que regularizar, todo null/0. Tests `Regularizacion_*` en `CursoACuponTests` (100 € al 21 %, 60 € con RE →
  59,99, 50 €).
- **¿Los 100,00 € exactos con más decimales en el precio? NO (investigado 02/12/26; código sin cambiar)**. Cómo se calcula el IVA en cada eslabón:
  línea (`GestorPedidosVenta.CalcularImportesLinea` y el auto-fix `ServicioFacturas.RecalcularLineasPedido`, que se ejecuta SIEMPRE antes de
  `prdCrearFacturaVta`): Precio a 4 decimales, Bruto = Cantidad × Precio, **Base = ROUND(Bruto, 2) − ImporteDto** (#242: si no, descuadra el
  asiento, cuya cuenta 700 es SUM(ROUND(Bruto, 2))), ImporteIVA = Base × % sin redondear (no se usa para el total). Factura
  (`prdCrearFacturaVta`, texto en `Scripts/OneShot_20261009_prdCrearFacturaVta_Estado95Nuevos.sql`): por cada (cuenta IVA, % IVA, % RE),
  IVA = ROUND(SUM(Base) × % / 100, 2), RE igual, y el efecto/430 = ROUND(SUM(Base), 2) + IVA + RE; el total de las líneas solo se mira con
  tolerancia de 0,02 €. PDF (`GestorFacturas`) y Verifactu (`MapeadorFacturaVerifactu`): ROUND(SUM(ImporteIVA de las líneas), 2) por tipo = lo
  mismo. Así que el total depende SOLO de la suma de bases por tipo, y con bases de céntimos B + ROUND(0,21 B) nunca da 100,00 (haría falta
  B entre 82,6405 y 82,6487). No hay «precio IVA incluido» (IVA = total − base) en ningún eslabón; `EsPrecioPublicoFinal` es solo de portes e
  importe mínimo. Además una factura con 82,64 de base y 17,36 de IVA al 21 % NO es correcta (82,64 × 21 % = 17,35). El canje del cupón en un
  pedido con más productos al 21 % no tiene «total de línea»: lo que quita al total es −99,99 o −100,00 según el resto de la base de ese tipo,
  y ninguna base fija lo garantiza (ni eligiéndola pedido a pedido: en el 21 % de los casos ni 82,64 ni 82,65 dan −100,00). PrestaShop (`cart_rules`, reduction_tax = 1)
  enseña −100,00. Opciones (Carlos 02/12/26 eligió la 2, ver arriba): (1) dejarlo así y que el céntimo lo regularice Administración; (2) **recomendada**: regularizar
  el céntimo del extracto en el mismo paso, como `ToleranciaRedondeoCobro` (#824: 65900004 / 75900004), sin tocar facturas ni SP; (3) base
  82,65 → 100,01 (la clienta paga un céntimo de más); (4) línea de 0,01 € exenta «redondeo» (apaño fiscal, no); (5) base a 4 decimales o IVA
  forzado en la línea: lo revierte el auto-fix, exige tocar el SP y da una factura con la cuota mal calculada (no).
- Lista de inscripciones (del evento y del cliente, aditivo): `CursoPasadoACupon`, `FacturaRectificativaCursoACupon`, `FacturaCuponCursoACupon` y
  `PuedePasarCursoACupon` (permiso + curso Facturado + con cupón + factura sin corregir + sin hacer; la corrección se mira por factura entera).
  UNA consulta (`LectorCursoACupon.LeerMarcas`); sin la tabla o si falla, sin marcas y la lista sale igual. Gemela Nesto: el botón.
- **Cliente de fin de mes: se permite, con periodo normal (Carlos 02/12/26)**. Antes 409 `CURSO_A_CUPON_FIN_DE_MES` (quitado). Las dos facturas
  salen hoy SIN cambiar la ficha: la del cupón ya se creaba con `Periodo_Facturacion = NRM` (como el pedido del curso, `CreadorPedidoCurso`); la
  rectificativa, con `CopiarFacturaRequest.ForzarPeriodoNormal` (INTERNA: `internal`, no llega por el JSON del POST CopiarFactura; en
  `GestorCopiaPedidos.CrearPedidoNuevo` pone NRM en vez del periodo de la ficha, y `ServicioFacturas.CrearFactura` ya no la deja «FDM»).
  `ResultadoCursoACuponDTO.AvisoFinDeMes` (aditivo, null si la ficha es normal o ya estaba hecho): «El cliente factura a fin de mes: estas dos
  facturas saldrán hoy.»; el ensayo lo repite en `Mensaje`.
- **El estado del cupón no rechaza: siempre, una sola vez (Carlos 02/12/26)**: «El cupón siempre va a estar inutilizado porque es un cupón que ya se
  usó. Tenemos que permitirlo siempre. Bueno, siempre no: solo una vez por cupón usado». Antes 409 `CURSO_A_CUPON_CUPON_NO_VALE` (anulado o
  caducado; quitado). El caso NORMAL es el cupón ya canjeado (Usado), que ya pasaba antes: `EstadoEfectivo` deja «Usado» aunque haya pasado la
  caducidad (test `MotivoNoProcede_CuponYaCanjeado_SePermite_EsElCasoNormal`). Ahora solo se exige que la inscripción tenga cupón (`SIN_CUPON`)
  y que no esté hecho: «una vez» = la fila de `dbo.EventosCursoACupon` de la inscripción (el cupón es de una sola inscripción,
  `Cupones.EventoInscripcionId`; Hecho → `YaHecho` sin repetir) más `FACTURA_YA_CORREGIDA`. En la lista, `MarcaCursoACupon.TieneCupon` (antes
  `CuponVivo`: Usado o Emitido/Activo sin caducar) = existe un cupón de la inscripción, en el estado que sea. `CuponCursoACuponDTO.Aviso`
  (aditivo, null si está canjeado; el ensayo lo repite en `Mensaje`): «El cupón todavía no se ha usado: el cargo se compensará cuando lo use.»
  (Emitido/Activo) o «El cupón está caducado/anulado: el cargo no se compensará con ningún descuento.». El cupón sigue sin tocarse.

## Club Platino: reserva de cursos sin señal (NestoAPI#918, 11/12/26) — APAGADO

Al inscribir en un evento de pago (`Inscribir`), una Platino con beneficios entra como la gratuita (Inscrita, modalidad Gratuita: sin
señal, sin enlace, sin factura y sin cupón) y se apunta el beneficio `ReservaCursos`; a la tercera falta («No asistió» de la lista de
asistencia) pierde el derecho y paga como las demás. `InscripcionEventoDTO.ReservaClubPlatino` y el aviso en `Avisos` (aditivos).
Interruptor `Club.ReservaCursos`. Detalle, dudas y la prioridad en eventos con aforo (sin construir) en docs/claude/club-oro-platino.md.

## Pedido de cursos cobrado con prepagos a mano: sus inscripciones quedan pagadas solas (incidencia 1796, 29/12/26)

**Caso:** inscripción 62 (evento 7, cliente 33751), pedido de cursos de la plantilla 934014 (#691). Administración apuntó el cobro como DOS
prepagos en el pedido (120 € y 5 €, transferencia) y la inscripción siguió «Reservada» con la casilla «Pagado» vacía: un prepago puesto a mano
no era ninguno de los caminos que marcan la inscripción (enlace del pedido, señal por transferencia, Cajas, «Marcar pagada»). Carlos: «hay que
cerrar el hueco de fondo; si es automático, mucho mejor, porque está claro que a Administración se le había pasado».

- **Por evento, no por repaso** (Carlos 29/12/26: «se hace el evento y entonces salta y lo comprueba»; los repasos cada pocos minutos saturan y
  quien mete el prepago mira a los dos segundos). El evento es GUARDAR UN PEDIDO CON PREPAGOS SIN FACTURAR: el PUT y el POST de
  `api/PedidosVenta`, ya guardado, llaman a `PrepagosPedidoCursosJobs.TrasGuardarPedido` (`ComprobarPrepagosPedidoCursos` en el controlador; sin
  prepagos no se consulta nada). Una consulta corta por ese pedido (`SQL_RESERVAS_DEL_PEDIDO`) y, si es de cursos con reservas sin pagar, quedan
  pagadas en la misma petición. Nunca lanza: su fallo va a ELMAH.
- **Red de seguridad: job `eventos-prepagos-pedido-cursos`, UNA vez al día** (7:35, Madrid; `SQL_RESERVAS_CON_PREPAGO`, de solo lectura, NOLOCK),
  por si el evento falló en su momento (Nesto viejo no conoce los prepagos: todos pasan por la API). Si marca algo lo dice en ELMAH («Red de seguridad diaria…»).
- **Contabilizar un cobro** (Cajas, enlace) ya marcaba la inscripción por sus caminos de siempre; no se ha tocado.
- **`ServicioInscripcionesEventos.RegistrarPrepagosPedidoCursos(empresa, pedido, inscripciones)`**: si los prepagos SIN FACTURAR del pedido
  cubren TODO lo que deben sus reservas (`ReglaPrepagoPedidoCursos.CubreLoPendiente`, entero o nada: con 120 € de 125 € espera al segundo cobro),
  las apunta como pagadas (importe de su modalidad, usuario «NestoAPI») y sigue por `TrasPagar`, el camino de siempre: factura de la línea,
  cupón, avisos, y el de pago fuera de plazo si estaba caducada. Idempotente. Anuladas y gratuitas no se tocan.
- **Forma de pago** (`ReglaPrepagoPedidoCursos.Forma`): caja (570) = Efectivo; lo demás, Transferencia. Nunca Tarjeta, porque el liquidador
  buscaría el cobro de un enlace y avisaría en falso; así la liquidación queda `SIN_COBRO` sin aviso (el prepago liquida la factura al crearla).
- **Lo que no hace:** no anula un enlace de pago pendiente de esa inscripción (queda vivo, como con «Marcar pagada»); no reparte prepagos que no
  llegan; no mira pedidos con el curso ya facturado.
- **Sin probar** contra la BD real ni Hangfire; la consulta, lanzada a mano el 29/12/26, devuelve solo el 934014 / inscripción 62: la red diaria
  la dejará pagada a las 7:35 del día siguiente a publicar (o antes, al volver a guardar el pedido).
- Tests: `FacturacionCursosEventosTests` (`Regresion1796_…`, `ReglaPrepagoPedidoCursos_…`, `PrepagosPedidoCursosJobs_…`).
