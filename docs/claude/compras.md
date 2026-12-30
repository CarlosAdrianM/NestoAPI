# Compras

Documentación de NestoAPI para Claude, por temas (el índice está en `CLAUDE.md`). Correos de seguimiento (#857), plazos y fechas de recepción, certeza, próxima entrada.
Lo nuevo de este tema se apunta aquí, en su sección o en una nueva; en `CLAUDE.md` solo se toca su línea del índice.

### Correos de seguimiento de compras: fase 1 en sombra y fase 3 (NestoAPI#857, 12/11/26)
- **Horario (Carlos 23/12/26):** el job corre cada 30 min TODOS los días y a cualquier hora (antes L-V 8:00-18:30: un aviso de la agencia
  de las 21:21 no movía la fecha hasta las 8:00 siguientes). No había motivo de coste: es una lectura delta de Graph. La campana de «por
  asignar» a Compras, solo L-V 8:00-19:00 (`EnHorarioDeAvisos`; fuera de horario el job va sin avisador y lo pendiente se avisa en la
  primera pasada en horario). El reenvío temporal a compras@ sale a cualquier hora.
- Job `compras-correos-seguimiento` (cada 30 min, `Infraestructure/PedidosCompra/CorreosSeguimiento/`): lee por
  Microsoft Graph (HttpClient, client credentials, SOLO lectura: nunca marca ni mueve) la bandeja de entrada del buzón de Compras con delta
  (`ComprasCorreosSeguimientoEstado`; sin enlace, los últimos 7 días; 410 = empezar de nuevo). Claves en secretos.config `ComprasBuzonTenant`,
  `ComprasBuzonClientId`, `ComprasBuzonSecreto`, `ComprasBuzon`: sin ellas no hace nada ni avisa. Sin `Scripts/Issue857_ComprasCorreosSeguimiento.sql`,
  tampoco (ELMAH una vez). 401/429/red: ELMAH y sigue desde la misma página en la siguiente pasada; el delta solo avanza si todo se guardó.
  El token de aplicación lo pide EL núcleo `Infraestructure/Graph/TokenAplicacionGraph.cs` (sacado de `LectorBuzonComprasGraph` el 22/12/26,
  mismo comportamiento), que comparten los materiales de difusión del club (club-oro-platino.md): un cliente nuevo de Graph lo reutiliza.
- Guarda en `ComprasCorreosSeguimiento` (idempotente por MensajeId) SOLO los correos con seguimiento o de un remitente marcado
  (`AgenciasEntradaRemitentes`): agencia, primer código/URL (JSON con todos), extracto de 500, nada de cuerpo ni adjuntos. Agencias:
  `IAgenciaEntrada` (núcleo `AgenciaEntradaPorPatrones` + una clase de datos por agencia en `AgenciasEntradaRegistradas`, `HorasHastaEntrega`
  24/48) + `AgenciaEntradaGenerica` (descubre: agencia NULL). Enlaces desenvueltos sin peticiones (safelinks, Proofpoint v2, google.com/url, redirect=…).
  Lo que capta el genérico (sin remitente marcado) lleva la agencia que el texto NOMBRE tras una etiqueta («Transportista:», «Enviado por:», «Agencia:»,
  «Carrier:», «Shipped via»…; `AgenciaPorNombreEnTexto`, `NombresEnTexto` de cada agencia, 40 caracteres de esa línea, gana el nombre más largo); el nombre
  suelto no cuenta. `AnalisisCorreoSeguimiento.AgenciaPorNombreEnTexto` no se guarda (sin columna). MBE (Mail Boxes Etc) es agencia registrada.
- Asignación en sombra (`AsignadorPedidosCompra`, pura): número de pedido nuestro > dirección de un contacto > dominio (web/contactos; nunca
  gratuito, nuestro o de agencia) > nombre del proveedor; con proveedor, TODOS sus pedidos en el aire (-1/1 Enviado) son candidatos. El job
  rellena PedidoReal/FechaAlbaranReal con el primer candidato albaraneado desde el día del correo (para medir). No toca compras (fase 3).
- `GET/POST/DELETE api/Compras/AgenciasEntrada/Remitentes`, `GET …/Candidatos?dias=30`, `GET …/Correos?dias=7` (Compras/Dirección/Informática).
- **Histórico** (`ServicioHistoricoCorreosCompras`): `POST …/Historico?meses=12[&ahora=true]` (Dirección/Informática; 1-24; 202 encolado en Hangfire,
  409 si hay otra viva, 503 sin claves o tablas) y `GET …/Historico` (progreso). Lee la bandeja por fechas (`LeerPagina`, sin delta) con el MISMO
  núcleo (`GuardarCorreos`), asignando contra los pedidos en el aire EL DÍA del correo (`EnAireEl`) y midiendo por lotes por Id. Progreso en
  `ComprasCorreosSeguimientoEstado` fila `historico|{buzón}` (JSON; reanuda por cursor de fecha); 429 → Retry-After (tope 5 min); 5 fallos → Fallo + ELMAH una vez.
  L-V 8-20 Madrid no empieza: se programa a las 21:00 (salvo `ahora`).
- **Adjuntos** (`Scripts/Issue857b_ComprasCorreosHistoricoYAdjuntos.sql`: `NumAdjuntos`, `Adjuntos` JSON de 10, sin los incrustados): una petición a Graph
  solo por correo GUARDADO con `hasAttachments`; sin las columnas (caché 10 min) se guarda como antes y `…/Correos` los da a null.
- **Entrega estimada y salidas nuestras** (`EntregaEstimadaCorreo.cs`, `Scripts/Issue857c_ComprasCorreosEntregaEstimada.sql`, 5 columnas opcionales con
  el mismo trato que los adjuntos): `ExtractorEntregaEstimada` (puro) saca día y tramo tras una etiqueta o frase («Entrega estimada», «te lo entregaremos,
  como máximo, el…», «will be delivered on…»; una fecha suelta no cuenta; fuera de [día del correo, +60] nada). `ReglaDisponibleCompra`: manda el FINAL del tramo
  (Carlos 12/11/26): antes del corte del picking en laborable de Algete, ese día; si no, el siguiente laborable. `EnvioNuestroDeSalida` («tu pedido … de NUEVA
  VISION», «remitente: NUEVA VISION»…; nombrarnos como destinatario no cuenta): se guarda con `EsSalidaNuestra` y SIN proveedor, candidatos ni disponible.
- **FASE 3: ya NO es solo sombra** (`Scripts/Issue857d_ComprasCorreosAplicarFecha.sql`; sin él, todo como antes y los endpoints nuevos 503). El job pone
  `LinPedidoCmp.FechaRecepción` (+Usuario «Correo de seguimiento», [Fecha Modificación]) de TODAS las líneas en el aire del pedido si el envío es
  inequívoco (un solo candidato), el correo es de los últimos 3 días y ParametrosUsuario «(defecto)» `Compras.CorreosSeguimientoAplicar` = «1» (si no,
  no escribe). Fecha = DÍA DE LLEGADA (`ReglaFechaRecepcionPorCorreo`: la entrega más tardía del envío o recibido + 24/48 h; nunca antes de hoy), no el
  disponible. Pisa lo que hubiera; misma fecha → ni UPDATE ni rastro. Rastro: Modificaciones Tabla `CompraFechaPorCorreo`; marca en el correo
  (EmpresaAplicada, PedidoAplicado, FechaRecepcionAplicada, AplicadoEl, AplicadoPor). El histórico NUNCA aplica. Anota la promesa en riesgo (#693) si retrasa.
- **Mismo envío** (`MismoEnvio`, puro, sin columna): correos que comparten un código (Codigo + Seguimientos) con < 10 días; se deciden juntos al final
  de la tanda (caso UPS ×3 + MBE con el proveedor). Heredan los candidatos (motivo `MismoEnvio`); uno aplicado fija el pedido de los demás. Remitente del
  paquete (`ExtractorRemitentePaquete`, columna `RemitentePaquete`) y su memoria `ComprasRemitentesPaquete` (motivo `RemitentePaquete`, tras el número).
  **Por el nombre del remitente (NestoAPI#905, caso Postquam/SEUR PV26-57984, 25/11/26)**: si ningún criterio da proveedor, LA REGLA (pura)
  `ReglaNombreRemitentePaquete` (`RemitentePaquete.cs`) compara el remitente con el nombre de los proveedores con pedidos en el aire: palabra
  DISTINTIVA entera (sin forma societaria, tildes ni mayúsculas; ≥ 5 letras; nunca las genéricas, `Genericas`: COSMETIC, DISTRIBUCIONES…) y solo
  si casa UN proveedor (el falso amigo no da ninguno). Motivo `NombreRemitentePaquete`, el último (tras número, memoria, correo, dominio y nombre;
  también sirve para dar por bueno un número suelto). Un pedido suyo → inequívoco; varios → por asignar. Aplicado el envío, el remitente pasa a
  la memoria (`ReglaRecordarRemitentePaquete`, usuario «(automático)»; nunca rompe). Sin script.
  Por asignar: UNA campana `CompraSeguimientoPorAsignar` a Compras por envío (`AvisarPendientes`, 20 min después de su último correo).
- `GET …/PorAsignar?dias=7` (por envío; candidatos con FechaEnvio, LineasPendientes/YaRecibidas y `Sugerido` = el enviado más reciente antes del primer
  correo, `ReglaPedidoSugerido`), `POST …/Correos/{id}/Asignar[?reasignar=true]` {Empresa, Pedido, RecordarRemitente} (también con el interruptor
  apagado; se propaga al envío; guarda `EligioSugerido`), `POST …/Correos/{id}/Descartar` (se propaga), `GET/DELETE …/RemitentesPaquete[/{id}]`,
  `POST …/Correos/Reanalizar?dias=7` (Dirección/Informática, 1-30: relee por fechas, rehace análisis y enlaces de lo no aplicado; no aplica ni avisa).
- **Avisos de salida del proveedor (#857e, Carlos 18/11/26; caso DDUUEETT 220923)**: no hay «correos de proveedor» aparte: el remitente marcado
  (`AgenciasEntradaRemitentes`, `Scripts/Issue857e_ComprasCorreosRemitentesPdf.sql`; sin él, como antes) puede ir SIN agencia (proveedor), con
  `FiltroTexto` («albarán de entrega|delivery note»: asunto o cuerpo, sin mayúsculas ni tildes, palabras enteras; si no casa, el correo es de un
  remitente sin marcar) y `LeerPdf`. Con `LeerPdf` (job y Reanalizar; el histórico NO) se bajan por Graph hasta 3 PDF de 5 MB y se leen EN MEMORIA
  (`ILectorTextoPdf` → PdfPig 0.1.16, 10 páginas; nada a disco ni a BD). `ExtractorAvisoSalida` (puro): pedido = número del texto que es un pedido
  en el aire de SU proveedor (etiquetado «REF/Pedido/PO…» primero; uno solo → inequívoco, motivo `PdfAdjunto`; sin proveedor, solo etiquetado),
  agencia por `AgenciaPorNombreEnTexto` («Compañía de transporte: SCHENKER») y entrega por `ExtractorEntregaEstimada`. Se guarda y aplica por el
  camino de siempre (fase 3, interruptor, 3 días, rastro, promesa en riesgo, reenvío con «Aviso de salida del proveedor: pedido N leído del PDF»).
  Columnas `AvisoProveedor`, `PedidoEnAdjunto`, `AdjuntoLeido` (SinPdf/Leido/SinTexto/Ilegible/Grande/NoDescargado). Certeza: un aviso del
  proveedor SIN código ni enlace (`CorreoAplicadoPedidoCompra.SinSeguimientoAgencia`) no es seguimiento de agencia → Aproximada, no CasiSegura.
- **Boletines y remitentes ignorados (#857e, falso positivo 18/11/26: boletín de comunicaciones@perfectbeauty.es por `track.…/click.php?L=…&J=…`)**:
  el genérico no cuenta los redirectores de clic (`RedirectorMailing`: dominios de envío masivo —sendgrid, list-manage, mailjet, acumbamail,
  brevo, hubspot…—, tramos click.php/click/ls/click/track/click… o parámetros L y J). Un boletín (`BoletinComercial`: «darse de baja»,
  «unsubscribe», «ver en el navegador»… o buzón comunicaciones@/newsletter@/news@/marketing@…) no se guarda por la vía genérica (solo si una agencia
  registrada saca su seguimiento o es de un remitente marcado). Marca `Ignorar` del remitente (columna del mismo Issue857e): sus correos ni se
  guardan, ni se reenvían, ni avisan. `POST …/Remitentes` con `Ignorar`; `POST …/Correos/{id}/Descartar?ignorarRemitente=true` deja la dirección
  exacta como ignorada (rastro `CompraCorreoRemitenteIgnorado` en Modificaciones; respuesta con `RemitenteIgnorado`). Nesto: botón pendiente.
- **Dos niveles (#857f, Carlos 19/11/26)**: NIVEL 1 = el FORMATO del aviso del proveedor (su ERP; `IFormatoAvisoSalida` en `FormatosAvisoSalida.cs`,
  núcleo `FormatoAvisoSalidaBase`; hoy `FormatoAvisoSalidaDduueett` y el genérico de respaldo): agencia, número de envío, pedido y su entrega. Formato
  nuevo = una clase + una línea en `FormatosAvisoSalida.Registrados`. NIVEL 2 = la AGENCIA (`IAgenciaEntrada`): además de reconocer y sacar el código,
  `EsCorreoPropio`, `LeerEntrega` (día, tramo y `EstadoEnvioAgencia` EnCamino/EnReparto/Reprogramada/Entregado de SUS correos; por defecto el extractor
  común; propias SEUR —«Entrega prevista Jueves 19 de Noviembre», «Se entregará HOY de 13:45 a 14:45»— y UPS) y `UrlSeguimiento` (UPS y DB Schenker/DSV).
  TODO lo de cada agencia vive en su clase (Carlos 19/11/26: nada de «si es Schenker…» fuera). Un correo de la propia agencia SIN código (SEUR, enlaces
  opacos) se guarda si dice entrega o estado; SEUR toma como código la referencia del remitente («Tu envío PV26-56989 de Postquam»).
  Precedencia (`ReglaFechaRecepcionPorCorreo`, por bulto): entregado > lo que dice la agencia (correo o consulta, `OrigenEntrega` Agencia/Consulta) >
  el aviso del proveedor (Proveedor; también filas de antes sin origen) > recibido + 24/48 h; nunca antes de hoy. Un correo «Entregado» no aplica
  la fecha del envío (desenlace `Entregado`), pero desde el 03/12/26 SÍ adelanta a hoy una fecha futura (sección «Entregado con fecha futura» al final). Consulta (marco, sin ninguna agencia hoy): `IConsultaEntregaAgencia` (se implementa SOLO en la clase de la agencia) +
  job `compras-consulta-entrega-agencias` L-V 7:30 Madrid (`ServicioConsultaEntregaAgencias`: aplicados con pedido en el aire, `ConsultaEntregaSegura`
  8 s y nunca lanza, `Corregir` con `PeticionAplicacionFecha.Corregir`), interruptor `Compras.CorreosSeguimientoConsultarAgencia` (solo «1»; escribir exige
  además el de aplicar). `Scripts/Issue857f_ComprasCorreosEstadoEnvio.sql`: `EstadoEnvio`, `OrigenEntrega`, `EntregaConsultadaEl` (opcionales, mismo trato).
  Reanalizar ahora también INSERTA lo que antes no se guardaba (`Insertados`). La DSV pública da 429: PROHIBIDO intentar leerla.
- **Nacex, MBE, Weelko y Schenker (#857g, Carlos 19/11/26)**: el analizador prueba PRIMERO las agencias que mandan el correo (`EsCorreoPropio`).
  `IAgenciaEntrada` suma `PlazoEnLaborables` y `LeerDatosEnvio` (`DatosEnvioAgencia`: remitente del paquete, referencias del remitente, mensajero
  real, salida nuestra); `SeguimientoCorreo.Agencia` = la agencia de ESE código si no es la del correo (su enlace lo compone ella). Nacex lee
  «Tu entrega está programada para el dd/MM/yyyy antes de las HH:mm» (día + Hasta, EnCamino; los horarios NACEX.shop no cuentan); código = el
  albarán; sin `UrlSeguimiento`. MBE = INTERMEDIARIO: por cada «Envío: N» del resumen, remitente (nombre hasta la forma societaria), «Ref.:»,
  «Courier:» y sus «Tracking:» (marcados con su agencia) + «Tracking MBE:»; los envíos nuestros del resumen no cuentan (todos nuestros = salida).
  Así queda en el mismo envío que los avisos de UPS, que dan la fecha. Weelko (`FormatoAvisoSalidaWeelko`, nivel 1): solo su CONFIRMACIÓN de pedido
  (`IFormatoAvisoSalida.Confirmacion`): no se guarda como correo ni pone fecha; va a `dbo.ComprasConfirmacionesProveedor`
  (`Scripts/Issue857g_ComprasConfirmacionesProveedor.sql`, opcional) con nuestros candidatos (`ReglaPedidoConfirmado`: la referencia, el único o el
  único enviado 48 h antes). Un correo con «Ref.: SO253360…» se asigna a esos candidatos (`ReglaPedidoProveedor`, motivo `PedidoProveedor`; no
  pisa número ni PDF). DB Schenker: 72 h LABORABLES (`PlazoAgenciaEntrada`, festivos de Algete); las demás, horas naturales como antes.
- **Fecha línea a línea por los productos del aviso (#857h, Carlos 20/11/26; caso Weelko WK/OUT/78316 → 220931)**: `IFormatoAvisoSalida.Lineas` (vacía en la
  base; Weelko lee su «Resumen del pedido»: «[REF] descripción … 2,00», el transporte sin corchetes no cuenta). LA REGLA (pura) `ReglaLineasAvisoSalida.Casar`
  (`LineasAvisoSalida.cs`): referencia → producto por ProveedoresProducto del proveedor de cada pedido; por producto, las unidades se reparten por nº de orden
  (como mucho lo pendiente); menos que lo pendiente = PARCIAL: la fecha se pone igual (no se parte la línea) y lo dice el rastro. Un pedido casa → inequívoco
  (motivo `LineasAviso`: solo nuestro número y el PDF mandan sobre él; va por delante del dominio, el nombre y las confirmaciones); varios → gana el ÚNICO que casa el aviso entero (todas sus líneas y unidades) y, si no lo hay o hay dos, por asignar con
  los dos; ninguno → como antes. Lectura: `LeerLineasAviso` (una consulta por tanda, solo si el aviso trae líneas; ni el histórico). Al aplicar (job, a mano,
  mismo envío —los correos de la agencia heredan las líneas, `LineasAvisoCorreo.DelEnvio`—, Corregir) se vuelve a casar con ESE pedido
  (`LeerLineasAvisoDelPedido`) y `PeticionAplicacionFecha.Ordenes` limita el UPDATE, la promesa en riesgo y el rastro (`LineasAviso`, `EnvioParcial`); sin
  casar ninguna, todo el pedido. Columnas `LineasAviso`/`LineasAplicadas` (`Scripts/Issue857h_ComprasCorreosLineasAplicadas.sql`; sin ellas, la fecha a todo
  el pedido). Certeza (#853/#869): un correo con `LineasAplicadas` solo da seguimiento a las líneas de esos PRODUCTOS (`ReglaSeguimientoAgencia.Vigente(…, producto)`).
  GET …/Correos y …/PorAsignar: `LineasAviso`, `LineasCasadas`, `LineasAplicadas`. Reenvío: «Fecha de recepción del 26/11 al 24/11 en 2 líneas del pedido…: 32831 (2 uds.) y 40695 (1 ud.).»
- **Control de pendientes (NestoAPI#897, regla de Carlos 25/11/26; caso Maystar 220093/220983/220993, DHL 4313144450)**: en un proveedor con
  `Proveedores.ControlPendientes` (en `PedidoCompraEnAire`, con `FechaPrimerEnvio` de `PedidosCompraEnvios` si está la tabla) y varios candidatos de
  ÉL, sin nuestro número, PDF, líneas del aviso ni confirmación, LA REGLA (pura) `ReglaControlPendientes` (`ControlPendientesCorreo.cs`): «de pendientes»
  = alguna línea ya recibida o enviado (primer envío o [Fecha Modificación]) más de N días antes del correo (ParametrosUsuario «(defecto)»
  `Compras.DiasPedidoDePendientes`, 30 sin fila; se lee solo si hay algo que decidir y nunca crea fila): nunca recibe la fecha por esta regla. De los
  demás enviados ANTES del correo: uno → ese; varios → el MÁS ANTIGUO (el otro puede venir agrupado: no se toca); ninguno → por asignar. Un solo
  candidato con motivo `ControlPendientes` y `Explicacion` en el JSON de candidatos («MAYSTAR, S.L. tiene control de pendientes: se asigna al pedido
  en curso más antiguo, 220983; el 220093 es de pendientes y el 220993 puede venir en el mismo envío.»), que va al reenvío y al rastro (`PorQuePedido`).
  Job y Reanalizar (el histórico no). `GET …/PorAsignar`: cada candidato con `DePendientes` y `MotivoDePendientes`. Bultos y kilos: los lee SOLO la
  clase de la agencia (`IBultosKilosAgencia`, hoy DHL: «Bultos.....: 8», «Kilos.......: 123»), al vuelo del `Extracto`: `Bultos`/`Kilos` en GET
  …/Correos y …/PorAsignar y «Bultos: 8 bultos, 123 kg» en el reenvío; nunca deciden. Sin script.
- **Delegación de origen de la agencia, aprendida (NestoAPI#857i, Carlos 25/11/26; DB Schenker ESVIC262013788, sin remitente, pedido ni referencia)**:
  la AGENCIA dice el origen (`IAgenciaEntrada.OrigenDelEnvio`/`NombreOrigen`, null por defecto; hoy SOLO `AgenciaEntradaSchenker`: ES + 3 letras + 9
  cifras, mapa `Delegaciones` VIC Vic, MNR Manresa; nada de «si es Schenker» fuera). Memoria `dbo.ComprasOrigenesAgencia` (Agencia, Origen, Empresa,
  Proveedor, Veces, UltimaVez, Usuario; `Scripts/Issue857i_ComprasOrigenesAgencia.sql`; sin ella, como antes, caché 10 min y ELMAH una vez). Se aprende
  (suma Veces) cuando el envío queda aplicado por una PERSONA (`Asignar`, `OrigenAgenciaAprendido` en la respuesta) o, en el job, por un criterio fuerte
  (`ReglaOrigenAgencia.MotivosQueEnsenan`: número, PDF, líneas del aviso); NUNCA de su propia regla ni del control de pendientes; descartar no toca nada.
  LA REGLA (pura) `ReglaOrigenAgencia` (`OrigenAgencia.cs`), solo si nada ha dado candidatos (tras el nombre del remitente, antes del control de
  pendientes), job y Reanalizar: recordados de esa agencia + origen en 12 meses; pedidos en el aire enviados ANTES del correo. Uno con uno → ese
  (motivo `OrigenAgencia`, `Explicacion` «DB Schenker desde Vic: las otras veces era de X; se asigna a su único pedido en el aire, 220989.»); uno con
  varios → por asignar con los suyos (decide #897 si tiene control de pendientes); varios recordados → nunca por frecuencia: solo uno con UN pedido
  → ese («…; B no tiene nada pendiente: …»); si no, por asignar con los de ellos (motivo `OrigenAgenciaVarios`, que no deja decidir a #897). `OrigenAgencia`
  («Vic» o la clave) y `Explicacion` en GET …/Correos y …/PorAsignar. `GET/DELETE …/OrigenesAgencia[/{id}]` (permisos de RemitentesPaquete; rastro
  `ComprasOrigenesAgencia`). Lo que el proveedor manda directo a un cliente no se sabe sin la web (prohibida): no se intenta.
- **Retoques del 25/11/26**: (1) DHL saca el remitente del paquete de «¡Muy pronto recibirás el envío de MAYSTAR S,L !» y su «Ref.Cliente.: 128013»
  (en `AgenciaEntradaDhl.LeerDatosEnvio`) va a `DatosEnvioAgencia.NumerosQueNoSonPedido`: el asignador no lo cuenta como número de pedido nuestro.
  (2) `ReglaRecordarRemitentePaquete`: al aplicarse un envío se recuerda el remitente del paquete de un correo cuyos candidatos PROPIOS llevan ese
  proveedor por cualquier criterio (no solo el nombre del remitente; nunca lo heredado), si aún no está en la memoria. (3) Reenvío por asignar: «Puede
  asignarlo ya en Nesto: Productos › Envíos por asignar.». La campana espera 20 min desde que se RECIBIÓ el último correo (ya era así); si no han
  pasado, `ProximoAvisoPendiente` y el job programa en Hangfire un aviso suelto (`CorreosSeguimientoComprasJobsService.AvisosPorAsignar`) si toca
  antes de la siguiente pasada. (4) LA REGLA (pura) `ReglaEnvioYaNoPendiente` (`MismoEnvio.cs`), por envío: aplicado o descartado algún correo, la
  agencia dice Entregado, ya tiene `PedidoReal`, o tiene candidatos (propios o heredados) y ninguno sigue en el aire → no sale en `GET …/PorAsignar`
  (salvo `?incluirLlegados=true`, con `MotivoYaNoPendiente`) ni avisa la campana. Caso DSV ESMNR264773770: los correos de estado que llegan DESPUÉS de
  aplicar el envío no se marcan aplicados (el job sale antes por «ya llegó»/«entregado»); lo resuelve la regla de listado.
- **El albarán del aviso dentro de la referencia de la agencia (Carlos 02/12/26; caso real del 01/12: Weelko «Albarán AM/OUT/09117» 13:07 → 221012 por
  sus líneas; TXT «Expedición 300-8519123» 14:44 con «Referencia: SO254374AMOUT09117» se quedó con cuatro pedidos —221029 sugerido, 221012, 220980,
  220181— y hubo que asignarlo a mano)**: «la referencia que da la agencia contiene el albarán de un aviso de salida ya recogido → es el mismo pedido».
  El albarán lo lee el FORMATO del aviso (`IFormatoAvisoSalida.Albaran`, null por defecto; Weelko: el «XX/OUT/N» de siempre, sin espacios y en
  mayúsculas; `FormatosAvisoSalida.Albaran`) del asunto + extracto guardados; la referencia, la clase de la agencia (`DatosEnvioAgencia.ReferenciasRemitente`,
  ya la daban TXT «Referencia:» y MBE «Ref.:»; no se guardan: en un correo ya guardado se releen de su extracto con su clase, `ReferenciasDeFila`).
  LA REGLA (pura) `ReglaReferenciaContieneAlbaran` (`AlbaranEnReferencia.cs`): las dos normalizadas (solo letras y cifras, mayúsculas, sin tildes);
  casa si la referencia CONTIENE el albarán y este tiene ≥ `LONGITUD_MINIMA` (6) caracteres con ≥ `DIGITOS_MINIMOS` (4) cifras; el aviso es del MISMO
  proveedor que el propuesto para el correo de la agencia (uno solo; sin proveedor, nada), ya tiene pedido (aplicado, o un único candidato por número,
  PDF, líneas o confirmación) y ese pedido sigue en el aire; recibido hasta `DIAS_AVISO_ANTES` (15) días antes del correo de la agencia o
  `DIAS_AVISO_DESPUES` (5) después. Avisos de pedidos distintos → no decide. Manda nuestro número, el PDF y las líneas; si hay candidatos por la
  confirmación del proveedor, solo si su pedido está entre ellos. Efecto: UN candidato con motivo `AlbaranEnReferencia` y `Explicacion` «La referencia
  SO254374AMOUT09117 contiene el albarán AM/OUT/09117 del aviso de salida del 01/12: es del pedido 221012.» (sale en …/PorAsignar, reenvío y rastro
  como la de #897). Es CRITERIO FUERTE: inequívoco, el job lo aplica con el interruptor `Compras.CorreosSeguimientoAplicar` (y su sombra de siempre),
  no deja decidir al control de pendientes y enseña el origen de la agencia (#857i). Dónde: `FilaAnalizada` (job y Reanalizar; el histórico no),
  tras las líneas del aviso y antes del origen y el control de pendientes, con los avisos de `LeerCorreos` leídos una vez por tanda solo si hace falta
  (`CacheAvisosAlbaran`). Los dos órdenes: el aviso antes (lo normal) → el correo de la agencia nace con el pedido; la agencia antes o en la misma
  tanda → al guardar el job un aviso NUEVO con albarán y pedido (`EnlazarAgenciasPorAlbaran`), los correos de agencia guardados de su proveedor, sin
  aplicar ni descartar, pasan a ese pedido (`ActualizarAsignacion`) y se deciden con la tanda (se aplican); Reanalizar también los deja con el pedido
  (sin aplicar, como siempre). Sin script. Tests: `CorreosSeguimientoAlbaranEnReferenciaTests` (textos reales).
- **La misma orden del proveedor que otro envío ya asignado (Carlos 02/12/26, «añade esa regla»; caso real Weelko 221012: TXT 300-8519123 del 01/12
  «Referencia: SO254374AMOUT09117», asignado al 221012, y TXT 300-8519168 del 02/12 12:13 «Referencia: SO254374WKOUT79398», que se quedó con CINCO
  candidatos y hubo que asignar a mano)**: un mismo pedido que el proveedor manda en dos envíos lleva la misma orden suya (`SO254374`) delante del
  albarán. LA REGLA (pura) `ReglaMismaOrdenProveedor` (`MismaOrdenProveedor.cs`, hermana de la anterior). La ORDEN sale de las referencias
  normalizadas por dos vías: (a) la referencia contiene el albarán de un aviso de ese proveedor → la orden es lo de DELANTE (≥ `LONGITUD_MINIMA_ORDEN`
  6 caracteres con ≥ `DIGITOS_MINIMOS_ORDEN` 4 cifras), y la otra referencia casa si tiene la misma o EMPIEZA por ella seguida de otro tramo (letras
  tras cifras o al revés: «SO2543741…» no es la orden «SO254374»); vale entre agencias distintas. (b) Sin avisos, solo entre referencias DE LA MISMA
  AGENCIA: el prefijo común, recortado al último cambio de tramo en las dos (dos órdenes consecutivas «SO2543741»/«SO2543749» se quedan en «SO»), con
  ≥ `LONGITUD_MINIMA_PREFIJO` 8 caracteres y ≥ `DIGITOS_MINIMOS_PREFIJO` 5 cifras, y a las dos les queda cola (dos referencias IGUALES no cuentan:
  puede ser un código fijo del proveedor). Casa con OTRO correo de agencia del MISMO proveedor propuesto con pedido seguro (aplicado por quien sea, a
  mano incluido, o un único candidato por número, PDF, líneas, confirmación, `AlbaranEnReferencia` o ella misma; `EnvioConOrden`, referencias
  releídas con `ReferenciasDeFila`), recibido hasta `DIAS_ENVIO_ANTES` (30) días antes o `DIAS_ENVIO_DESPUES` (5) después. Coincidencias con
  pedidos DISTINTOS (contando también los ya recibidos: así se ve una referencia fija) → no decide; su pedido fuera del aire → tampoco. Prioridad:
  manda nuestro número, el PDF, las líneas y `AlbaranEnReferencia` (si dicen el mismo pedido se queda la hermana; si dicen pedidos DISTINTOS no
  decide ninguna: vuelven los candidatos de antes con la `Explicacion` «… es del pedido 221012. Pero la referencia … que es del pedido 220980: como no
  coinciden, no se elige ninguno.»); por encima del remitente del paquete, el origen de la agencia y el control de pendientes; con candidatos por la
  confirmación, solo si su pedido está entre ellos. Efecto: UN candidato con motivo `MismaOrdenProveedor` y `Explicacion` «La referencia
  SO254374WKOUT79398 lleva la misma orden del proveedor, SO254374, que el envío 300-8519123 del 01/12, que es del pedido 221012.». CRITERIO FUERTE
  como la hermana (en `MotivosQueEnsenan` del origen y en la lista que no deja decidir al control de pendientes): el job lo aplica con el
  interruptor; Reanalizar lo deja puesto sin aplicar. Dónde: `FilaAnalizada`, justo tras la hermana (`CacheAvisosAlbaran` lee ahora 30 días y da
  también `Envios()`); el orden inverso (el segundo envío llega antes que el asignado) en el job, en el mismo `EnlazarAgenciasPorAlbaran`, que ahora
  también arranca con un envío NUEVO con pedido seguro. Asignar a mano el primero relanza las dos reglas (viñeta siguiente, 02/12/26).
  Sin script. Tests: `CorreosSeguimientoMismaOrdenProveedorTests` (los cuatro correos reales en orden y la variante sin el aviso WK/OUT/79398).
- **Asignar a mano relanza las dos reglas fuertes sobre los envíos que esperaban (Carlos 02/12/26; caso real: asignado a mano el primer envío
  del 221012, el segundo —misma orden del proveedor— siguió «por asignar» hasta `Reanalizar`)**. `POST …/Correos/{id}/Asignar`, tras asignar
  (y aprender), `RelanzarReglasSinFallar`: relee el correo y su envío ya con el pedido y llama a `ServicioCorreosSeguimientoCompras.EnlazarTrasAsignar`
  (el MISMO `EnlazarAgenciasPorAlbaran` del job, con lo asignado como «nuevo»: avisos con albarán → `AlbaranEnReferencia`, envíos con pedido
  seguro → `MismaOrdenProveedor`), que deja con su pedido los correos de agencia de ESE proveedor sin aplicar ni descartar; luego
  `AlGuardar` con ellos: el mismo camino del job (mismo envío, `Reciente`) y el MISMO interruptor `Compras.CorreosSeguimientoAplicar` (apagado:
  quedan con el pedido propuesto, sin aplicar). Núcleo sin buzón (`lector` null), sustituible en tests (`CrearNucleo`). NUNCA hace fallar la
  asignación: try/catch a ELMAH y lista vacía. Respuesta (aditivo): `OtrosEnviosEnlazados: [{ CorreoId, Empresa, Pedido, Motivo
  (AlbaranEnReferencia | MismaOrdenProveedor), Explicacion, Aplicado, Codigo }]` y en `Mensaje` «Además, el envío 300-8519168 (lleva la misma
  orden del proveedor) queda con el pedido 221012 y con su fecha puesta.» (o «…, sin aplicar.»). Casos (`ReglaRelanzarTrasAsignar.Relanzar`,
  pura): asignación normal → sí; ya aplicado al MISMO pedido → sí (idempotente: sirve para empujar); REASIGNAR a OTRO pedido (`PedidoAnterior`)
  → NO (lo enlazado con el anterior no se deshace y las reglas verían dos pedidos para la misma orden; mensaje «Al cambiar de pedido no se
  relanzan las reglas sobre otros envíos de este proveedor: revise si alguno se enlazó con el anterior.»); pedido ya recibido (`YaRecibido`,
  fuera del aire) → no; 409/400/404 → nada. Lo que las reglas ya no deciden (otra orden, pedidos distintos, otro proveedor, fuera de plazo)
  se queda como estaba. Tests en `CorreosSeguimientoMismaOrdenProveedorTests` (región «asignar a mano relanza»: el caso real, interruptor
  apagado, fallo, otra orden, reasignar).
  Fechas en envíos parciales (sin cambiar, pendiente de decisión): cada envío pone su fecha a las líneas del pedido que casan con su aviso (o a todas si
  no trae líneas) y PISA la del otro envío vivo del mismo pedido (no hay guarda salvo la del intento fallido); en el caso real las tres líneas quedaron
  al 04/12 aunque el primer envío llegaba el 03/12.

### Fechas de recepción y certeza (NestoAPI#853, 12/11/26)
- Plazo real por proveedor en `dbo.ProveedoresPlazosEntrega` (fuera del EDMX, `Scripts/Issue853_PlazosProveedoresYEnvios.sql`): mediana y P80
  de días (CabPedidoCmp.[Fecha Modificación] → FechaAlbarán, líneas TipoLínea '1', 24 meses, empresas 1+3, negativos fuera), cadencia de
  pedidos del último año y fila genérica '*'. Cálculo puro `CalculoPlazosProveedores`; job `proveedores-plazos-entrega` 3:40 Madrid (cola
  «indicadores»); `GET api/Compras/PlazosProveedores` (Compras/Dirección/Informática), `POST …/Recalcular` (Dirección/Informática, 202).
  Caché de 10 min (`CachePlazosProveedores`). Proveedor habitual de un producto = ProveedoresProducto con menor Orden; si no, el de su última compra.
- Al ENVIAR un pedido de compra (PUT api/PedidosCompra con PathPedido): con ParametrosUsuario «(defecto)» `Compras.FechaRecepcionPorPlazoReal`
  = «1» y plazos, `ReglaFechaRecepcionEstimada` (hoy + P80 propio con ≥5 recepciones, nunca menos que DíasEnServir; si no, DíasEnServir; si
  no, P80 genérico); si no, hoy + DíasEnServir. Nunca rompe el envío. Siempre (con tabla) se apunta en `dbo.PedidosCompraEnvios` (primer envío;
  `FechaModelo` reservada para ML.NET) y `dbo.vPedidosCompraEnviosError` mide el error.
- Certeza en el motor #606 (aditivo en `PartidaFechaEntregaAgenciaDTO`): `Certeza` (Segura, CasiSegura, Aproximada, Orientativa),
  `ConSeguimientoAgencia`/`AgenciaSeguimiento` (correo de #857 aplicado, no descartado, con FechaRecepcionAplicada = la FechaRecepción de
  ahora), `FechaOrientativa` (solo sin fecha: NO entra en ninguna fecha, prometida, promesa en riesgo ni simulación), `PedidoProveedorOrientativo`
  y `FechaPrevistaProveedorOrientativo` (pedido enviado con prevista a >15 días: la regla de los 15 días NO cambia). Orientativa de lo no pedido:
  `ReglaFechaOrientativaSinPedir` (hoy + hasta el próximo pedido según cadencia + P80). Lectura por tanda en `ILectorCertezaFechaEntrega`.
- Textos: UNA pieza pura `TextosCertezaFechaEntrega` para el motivo del motor, el correo (etiqueta «[Prácticamente segura]», «[Aproximada]»,
  «[Orientativa]» al principio de cada bloque) y la promesa en riesgo. Fotos: proveedor con seguimiento → caso `EnTransito`.
- **Modelo ML.NET en sombra** (`PlazosEntrega/ModeloPlazos/`): LightGBM de regresión de log(1 + días hasta el PRIMER albarán), 5 años, un
  ejemplo por pedido recibido (0-120 días). Rasgos puros sin fuga (`ConstructorRasgosPlazos`: solo pedidos enviados ANTES de ese día y plazos
  con albarán ANTES): proveedor (<10 pedidos → «(otros)»), día/mes, líneas, log importe, DíasEnServir, mediana/P80/último de sus 10 últimos
  plazos, días desde su pedido anterior y pedidos en el aire. Prudente = media en log + P80 de los residuos (no hay cuantil público en 4.0.2).
  Job `plazos-proveedores-modelo` 4:10 Madrid (cola «entrenamiento»): valida con los últimos 3 meses (margen calibrado con los 3 anteriores) contra
  la regla «como si» (`ReglaPlazosComoSi`), apunta SIEMPRE las métricas en `dbo.PlazosProveedoresModeloEntrenamientos` y solo cambia el modelo si
  no empeora (`PuertaCalidadPlazos`: % corto +1 punto, error +0,25 días). Modelo en `ModeloLlamadas:Carpeta` (`plazos_proveedores.zip`/`.json`
  con la historia reciente por proveedor). Al enviar rellena `FechaModelo` (3 s como mucho; si falla, NULL). ParametrosUsuario «(defecto)»
  `Compras.FechaRecepcionQuienManda` = «Regla» | «Modelo» (con el interruptor de plazo real a «1»: la del modelo, nunca < hoy + DíasEnServir;
  Origen `Modelo`/`ModeloDiasEnServir`). `GET api/Compras/PlazosProveedores/Comparacion?meses=6` (último entrenamiento + lo real con veredicto,
  ≥50 recibidos) y `POST …/Modelo/Entrenar[?ahora=true]` (Dirección/Informática; L-V 8-20 → a las 21:00).
- **Puerta del modelo de plazos: el activo medido la misma noche (30/11/26, «Sí, corrígelo»)**. Por qué: la puerta comparaba el candidato
  medido en la validación de ESTA noche con las métricas GUARDADAS del activo, medidas en la validación de SU noche. Con ~280 pedidos, uno
  es 0,35 puntos y la cifra baila 2-4 puntos de una noche a otra con los mismos datos; la holgura es 1 punto. El activo se quedó congelado
  en la noche «de suerte» del 21/11 (corto 14,76 %) y del 22 al 30/11 todo salió «empeora: se queda corto más veces (14,76 % → 16-19 %)»:
  un trinquete. Ahora (`IEvaluacionModeloPlazos.MedirActivo` → `MedicionActivoPlazos` → `PuertaCalidadPlazos.Decidir(…, medicion)`), cada
  noche se carga el zip + json guardados y se mide con SU mapa de proveedores, SU margen y `DiasPrudentes` (como al predecir) en los MISMOS
  pedidos que el candidato (validación con regla calculable, mismos rasgos). La fuga: el modelo guardado se entrena con TODO lo recibido
  hasta su fecha, así que en la validación de esta noche (envíos de los últimos 3 meses) jugaría en casa. Como el de llamadas: si el activo
  es posterior al inicio de la validación, solo cuentan los pedidos con primer albarán DESPUÉS del día del activo (`Desde` = su día + 1) y
  enfrente va el mismo proceso de hoy entrenado con lo que se sabía ese día (`EntrenadorModeloPlazos.ComoEstabaEl`: enviados antes y solo
  sus albaranes anteriores; `Evaluar` + modelo final en memoria con su margen); con menos de 30 de esos pedidos no se promueve («pocos
  pedidos que el activo no vio…»), así que tras promover pasan unos 10 días hasta la siguiente comparación. Si el activo es anterior a la
  validación, no vio nada de ella y se compara con el candidato de esta noche en toda. Si no se puede cargar o puntuar (sin json, otra
  `Version`, zip corrupto, esquema distinto, excepción), la comparación de antes con las guardadas y el Motivo lo dice («no se pudo medir
  el activo esta noche: …; comparado con sus métricas guardadas»); el job nunca se rompe por eso. La fila sigue guardando las métricas del
  candidato en su validación; el Motivo añade «activo medido esta noche: corto X %, error Y días, en N pedidos que no vio (primer albarán
  desde el dd/MM/yyyy), frente a un candidato entrenado con lo que se sabía el dd/MM/yyyy» (recortado a los 500 de la columna; sin cambio de
  esquema). Holguras sin tocar (1 punto, 0,25 días): en la comparación pareada desaparece el ruido de la ventana. Qué mide ahora la puerta:
  si el proceso de hoy (código + datos) es al menos tan bueno como el que está en producción sobre lo que este no vio; con el mismo código
  y los mismos datos sale igual y se promueve (el reentreno con los pedidos nuevos), y frena un cambio de rasgos o de datos que empeore.
  Impagados (#896, `PuertaCalidadImpagos`, semanal) y tiempos de parada (#881, `PuertaCalidadTiemposParada`) tenían el mismo patrón: arreglados
  también el 30/11/26 (facturacion-contabilidad.md y reparto-propio.md); lo común está en `Rapports/PuertaActivoMedido.cs` (`MedicionActivoPlazos`
  hereda de `MedicionActivoModelo<MetricasPlazos>`; textos sin cambio).
- `AsignadorPedidosCompra` (#857): un número cuenta como pedido nuestro solo si es token propio (no pegado a letras/guiones) Y lleva etiqueta
  de pedido/referencia delante (30 caracteres) o su proveedor se reconoce por otro criterio.
- **Medir las orientativas de lo no pedido (NestoAPI#861, 13/11/26)**: la regla no cambia. `dbo.FechasOrientativasSinPedir` (fuera del EDMX,
  `Scripts/Issue861_FechasOrientativasSinPedir.sql`, requiere el de #853): una fila por día + empresa + producto con venta pendiente cuya partida del
  motor queda SIN fecha y con orientativa de lo no pedido (`ReglasFechasOrientativas.EsOrientativaSinPedir`: SinStock, sin pedido lejano) y sus
  ingredientes (proveedor habitual, último pedido, cadencia, días desde/hasta, plazo propio/genérico, llegada de la regla y la salida que ve el usuario,
  `YaTocabaPedir`, `PrimeraDelEpisodio` = sin foto el laborable anterior). Job `fechas-orientativas-sin-pedir` 3:50 Madrid (cola «indicadores»): FOTO
  con el mismo motor que `fechas-entrega-fotos-sombra` (sin avisos, nunca en caliente) y RESOLVER por lotes de Id con una consulta: primer pedido
  al MISMO proveedor (empresas 1+3) con el producto enviado desde el día de la foto (`PedidosCompraEnvios.FechaEnvio` o `[Fecha Modificación]`) y
  su primer albarán; errores real − previsto; sin llegar a los 120 días, `Caducada`. Sin tabla, nada (ELMAH una vez). `dbo.vFechasOrientativasError`
  (primeras resueltas por proveedor; Grupo Todas/YaTocaba/NoTocaba). `GET api/Compras/PlazosProveedores/Orientativas?meses=6` (Compras/Dirección/
  Informática; lo mismo en C# con los meses y los totales) y `POST …/Orientativas/Procesar` (Dirección/Informática, 202); 503 sin el script.
- **Packs montables (NestoAPI#606, 18/11/26, caso 44376)**: un producto TITULAR de un kit (tabla Kits, sin materias primas MTP) sin stock propio
  suficiente en Algete se MONTA con sus componentes (origen `Montaje`, después de libres y de desmontar kits y antes que las tiendas). Lo monta almacén a
  mano (`POST api/Productos/MontarKit`, Diario _MontarKit) con el informe de kits de antes del picking (`prdInformeKitsQueSePuedenMontar`, parte «m»): el
  picking NO monta (sin stock del pack no lo reserva). Mismo supuesto que el origen `Kit` (desmontar). LA REGLA (pura, `BolsaMontajeAlgete` en
  `MontajeKitsAlgete.cs`): componente libre = stock Algete − pendientes de otros en Algete − lo que pide suelto el propio pedido − lo que necesitan los packs
  que otros pedidos deben por encima del stock de ese pack; se montan los que permite el componente más escaso → Segura, sale como lo libre. Lo que no se
  puede montar: cada componente que falta se reparte con las reglas de cualquier producto (`ComponentesMontaje`, un solo nivel, sin lo libre de Algete) y el
  pack sale el día del PEOR (`Montaje` con `ComponenteQueFalta`/`NombreComponente`/`OrigenComponente` y la certeza de ese componente) o, si alguno no tiene
  fecha, `SinStock` nombrándolo («para montarlo en Algete falta el componente 40010 …»; su orientativa no se mide en #861). Lectura por tanda:
  `SQL_KITS_MONTAJE` (una consulta) y los componentes entran en la lectura general; `SQL_ESTADOS` trae el nombre. Llega a todo lo que usa el motor
  (prometida, correo, promesa en riesgo, fotos: un pack que se monta ya «sale del stock»; el que espera, se mide como su componente). El modo de servicio
  sugerido (`SugeridorModoServicio`) no lo usa aún; el aviso de Nesto antes del picking solo pregunta por los kits que DESMONTAR.

### Fechas de recepción vencidas: se recalculan (NestoAPI#865, 16/11/26)
- En el job del correo de proveedores vencidos (L-V 8:00, `ProveedoresVencidosJobsService`), ANTES del correo, `ServicioFechasVencidas`
  (`Infraestructure/PedidosCompra/FechasVencidas.cs`) pone fecha nueva a cada línea en el aire (LinPedidoCmp -1/1, Enviado) con FechaRecepción < hoy.
  Regla pura `ReglaFechaVencida`: correo de seguimiento #857 del pedido (envío aplicado, o inequívoco sin descartar ni llegado:
  `CorreosDelPedidoCompra`) con `ReglaFechaRecepcionPorCorreo.DiaDeLlegada` ≥ hoy → ese día; si no («sin noticias»), de las recepciones del
  proveedor (mismo origen que #853, 24 meses, 1+3, `LeerRecepcionesDeProveedores`) que tardaron MÁS de los días que lleva esperando
  (desde CabPedidoCmp.[Fecha Modificación]), el P80 desde ese día; con < 5 casos, hoy + P80 genérico ('*'); sin nada, no se toca. Lo
  estimado nunca antes del siguiente laborable de Algete.
- Escritura (`GuardarFechaRecalculada`, una transacción por línea, solo si sigue en el aire y con la fecha leída): Usuario «Fecha recalculada
  (vencida)», [Fecha Modificación], Modificaciones Tabla `CompraFechaRecalculada` (JSON con Clave «empresa/pedido/orden», antes/después, origen y
  cifras) y promesa en riesgo (#693) por el núcleo común `CambiosCompraPromesaRiesgo.AnotarCambioFecha` (el mismo de la fase 3 de #857).
  Se recalcula cada vez; desde el 2.º vencimiento (filas del rastro de esa línea en 365 días) el correo marca «Hay que llamar al proveedor».
  Correo: columna «Nueva fecha» con `TextosFechaVencida` (de usted). Interruptor ParametrosUsuario «(defecto)» `Compras.RecalcularFechasVencidas`
  (sin fila o «1» encendido; «0»/false/no/off/apagado → el correo de siempre). Script `Scripts/Issue865_ComprasFechasVencidasYReenvio.sql`.
- **La agencia ya lo tiene en camino (caso 220983, Carlos 25/11/26)**: una línea NO está «sin noticias» si su pedido tiene un envío de seguimiento
  VIVO (`CorreosDelPedidoCompra.Envios`, pura: aplicado a ese pedido, o sin aplicar ni descartar con él entre sus candidatos —en un proveedor con
  control de pendientes, solo si no es «de pendientes», #897—; último correo de los últimos `ReglaFechaVencida.DIAS_CORREO_VIVO` (7) días; sin
  llegar). Entonces, si un correo vivo trae entrega estimada futura, esa (origen `CorreoSeguimiento`); si no, origen `AgenciaEnCamino`: hoy si el job
  corre en laborable antes de la hora de corte del picking, si no el siguiente laborable, «DHL lo tiene en camino (expedición 4313144450, aviso del
  24/11): debería llegar hoy.»; NO cuenta para «hay que llamar» (ni esa vez ni en el rastro). Con un aviso de más de 7 días sin llegar, la estadística
  de siempre y el texto empieza por «DHL avisó el 14/11 (expedición …) y no ha llegado; ». Los pedidos en el aire solo se leen si hay un envío por
  asignar con varios candidatos. Sin script.
- Corte 2: en «Clientes esperando», lo que trae una reposición de tienda en camino (PreExtrProducto con NºTraspaso, neto por traspaso y
  producto > 0, en el almacén de destino: lo mismo que el «en camino» del motor) sale aparte con su llegada (siguiente día de reparto
  propio, `GestorFestivos.EsFestivoRepartoPropio`) y NO cuenta como falta (`EsperaClientesProducto.CubiertoPorReposicion`; `Faltan` lo descuenta).
- Corte 3 (TEMPORAL): el job `compras-correos-seguimiento` reenvía a compras@ cada correo que acaba de GUARDAR (`ReenviadorCorreosSeguimiento`,
  `CorreosSeguimiento/ReenvioCorreosSeguimiento.cs`) por el SMTP de siempre: asunto «[Nesto: correo de seguimiento] …», cabecera con lo hecho
  (`AlGuardar` devuelve el desenlace por MensajeId: fecha antes → después y pedido, misma fecha, por asignar, salida nuestra, descartado, ya
  recibido, aplicar apagado, antiguo…; textos `TextosReenvioCorreoSeguimiento`) y debajo el cuerpo que Graph dio en esa pasada (no se guarda;
  Graph sigue solo lectura). Idempotente sin columna (solo lo recién insertado; el INSERT es único por MensajeId). El histórico y Reanalizar no
  reenvían. El analizador ignora los correos con esa marca en el asunto (por si vuelven al buzón). Fallo → ELMAH una vez al día, nunca rompe
  la pasada. Interruptor `Compras.CorreosSeguimientoReenviar`: SOLO «1» = encendido (sin fila, apagado; el script lo crea a «1»).

### Próxima entrada en la ficha del producto (NestoAPI#869, 16/11/26)
- `GET api/Productos/ProximaEntrada?producto=&almacen=ALG&empresa=1` (`ProximaEntradaProductoController`, solo lectura, `[Authorize]`; 404 si no
  existe): (1) la línea en el aire (LinPedidoCmp -1/1 Enviado, 1+3) de FechaRecepción más temprana, Aproximada o CasiSegura por `ReglaSeguimientoAgencia`
  (correo #857 vigente), con `Recalculada` (Usuario de #865) y `PrevistaPasada`; (2) sin pedido, Orientativa = `ReglaFechaOrientativaSinPedir` del
  proveedor habitual + `FechaSiSePidieraHoy` (`ReglaFechaRecepcionEstimada` sin DíasEnServir); (3) `SinDatos` con `Motivo`. `Texto` hecho
  (`TextosProximaEntrada`, calificativos de `TextosCertezaFechaEntrega`). Lee con `LectorCertezaFechaEntregaSql`. Aparte de GET api/Productos (que va por Nesto_sync).

## Correos de agencia sin reconocer (NestoAPI#857j, Carlos 26/11/26; caso SEUR de Iberocel «Identificador de envío: A-2609942»)
- Antes, un correo de la PROPIA agencia (SEUR, UPS, MBE…: la clase dice `EsCorreoPropio`) al que su clase no sacaba ni código ni entrega ni
  estado no se guardaba ni dejaba rastro: un formato nuevo solo se descubría viéndolo en el buzón. Ahora el analizador lo marca
  (`AnalisisCorreoSeguimiento.AgenciaSinReconocer`; `Guardar` sigue false) y el JOB (solo él: ni el histórico ni nada más) lo apunta APARTE,
  en `dbo.ComprasCorreosSinReconocer` (`Scripts/Issue857j_ComprasCorreosSinReconocer.sql`): MensajeId (único, como los demás), Recibido,
  Remitente, Agencia, Asunto, Extracto (los primeros 2.000 caracteres del texto), FechaAlta, ReconocidoEl, CorreoId. Tabla aparte a propósito:
  no sale en «por asignar», no propone proveedor ni pedido, no toca fechas, no se reenvía ni avisa. `ResultadoPasadaCorreosSeguimiento.SinReconocer`.
- LA REGLA (pura) `ReglaCorreoAgenciaSinReconocer` (`CorreosSinReconocer.cs`): solo si no se guarda, no es una confirmación de pedido ni de un
  remitente ignorado; agencia = la primera cuya clase dice que el correo es suyo. NO se apuntan (`MotivoDescarteAgencia`): su publicidad
  («Boletín», el mismo `BoletinComercial` que ya la descartaba; `Seur_PublicidadDeLaAgencia_NoSeGuarda` sigue igual) ni sus encuestas
  («Encuesta»: «tu opinión», «¿qué tal fue…?», «survey»…).
- `GET api/Compras/AgenciasEntrada/Correos/SinReconocer?dias=30` (permisos de esa ruta: Compras, Dirección, Informática; 1..365 días) → los NO
  reconocidos, lo más reciente primero [{Id, MensajeId, Recibido, Remitente, Agencia, Asunto, Extracto, FechaAlta, ReconocidoEl, CorreoId}]; 503
  sin el script. Sin la tabla el job sigue igual (ELMAH informativo una vez; caché de 10 min, sin reiniciar). Apuntar nunca rompe la pasada.
- `Reanalizar` (que relee el buzón por fechas): un apuntado que ahora SÍ se reconoce se guarda como correo normal (lo de siempre, `Insertados`)
  y aquí queda con ReconocidoEl y su CorreoId (`SinReconocerReconocidos`); uno de agencia que sigue sin reconocerse y no estaba, se apunta
  (`SinReconocerApuntados`). Flujo para un formato nuevo: se ve en la lista, se enseña a la clase de su agencia, se publica y se reanaliza.
- Nesto (junto a «Envíos por asignar»): una pestaña o sección «Correos de agencia sin reconocer» que llame al GET (Fecha, Agencia, Remitente,
  Asunto y el Extracto al desplegar); con 503, ocultarla. Solo lectura: no hay que asignar ni descartar (desaparecen al reconocerse).

## Remitente del paquete a mano, pedido ya recibido y remitente recordado sin pedidos (NestoAPI#857, Carlos 27/11/26; caso SEUR Id 38 de Iberocel)
- Caso: correo SEUR Id 38 (26/11 12:55, «tu envío de IBEROCEL - PARAISO será entregado hoy», A-2609942, `RemitentePaquete` «iberocel - paraiso»):
  el proveedor es el 846 (IBEROCELULOSA MADRILEÑA), que no casa solo por el nombre; su pedido 220985 se recibió entero antes de asignar el correo.
  `Asignar` daba 400 («no tiene líneas enviadas y sin recibir»), no había forma de enseñar el remitente y el envío quedaba «por asignar» para siempre.
- **Enseñar a mano**: `POST api/Compras/AgenciasEntrada/RemitentesPaquete` {RemitentePaquete, Empresa (vacía = «1»), Proveedor} (permisos y 503 de
  GET/DELETE vecinos). Normaliza con `ExtractorRemitentePaquete.Normalizar` (la clave de la memoria); 400 si falta algo, empresa > 3, proveedor > 10
  o no existe en `Proveedores` («No existe el proveedor X en la empresa 1.»). Crea o cambia la fila; si ya apuntaba a otro proveedor, lo cambia y lo
  dice (`ProveedorAnterior`, `EmpresaAnterior`, `Mensaje`); si ya era ese, `SinCambios` y no toca nada. Rastro en Modificaciones Tabla
  `ComprasRemitentesPaquete` (como el DELETE; «(nuevo)» o la fila anterior → la nueva con «Origen: A mano»), en una transacción. Devuelve la fila
  (`RespuestaRemitentePaqueteDTO` = `RemitentePaqueteRecordado` + `NombreProveedor`, `Nuevo`, `EmpresaAnterior`, `ProveedorAnterior`, `SinCambios`,
  `Mensaje`). Lógica en `ServicioAplicacionCorreosCompras.EnsenarRemitentePaquete` y LA REGLA (pura) `ReglaEnsenarRemitentePaquete` (`RemitentePaquete.cs`).
  `GET …/RemitentesPaquete` trae ahora también `NombreProveedor` (aditivo). No vuelve a analizar los correos ya guardados (eso es `Reanalizar`).
- **Asignar a un pedido que YA ha llegado**: en `POST …/Correos/{id}/Asignar`, si el pedido no tiene líneas en el aire y el correo no está aplicado,
  LA REGLA (pura) `ReglaPedidoYaRecibido` (`PedidoYaRecibido.cs`, con `LeerEstadoPedido`: líneas en el aire, sin enviar y recibidas, y días de
  albarán, por la clave de LinPedidoCmp) decide: sin líneas → 400 «No existe el pedido de compra N.»; alguna recibida con albarán entre 7 días
  antes del primer correo del envío y 60 después → YA RECIBIDO; recibido fuera de ese plazo (o sin fecha de albarán) → el 400 de siempre + el
  porqué; nada recibido (nunca enviado u otra causa) → el 400 de siempre. Las líneas que queden sin enviar no impiden «ya recibido».
- Ya recibido → 200 SIN tocar ninguna fecha de compras ni marcar el correo como aplicado (`PedidoAplicado` sigue null: no se puso fecha). El correo y
  los demás de su envío sin aplicar, sin descartar y sin pedido real quedan con `EmpresaReal`/`PedidoReal`/`FechaAlbaranReal` (lo MISMO que apunta la
  medición del job; reutilizarlo es lo que menos inventa: `ReglaEnvioYaNoPendiente` ya lo saca de `…/PorAsignar` —«El pedido de compra 220985 ya se ha
  recibido el 26/11/2026.»— y `DecisionEnvio.YaLlego` impide que el job ponga fechas con sus correos). Día de albarán = el primero desde el día del
  correo (como `DecidirReal`) o, si no hay, el último de antes en el margen. Rastro en Modificaciones Tabla `CompraCorreoYaRecibido` (quién; la fila
  real no guarda usuario). Se recuerda el remitente con `RecordarRemitente` y se aprende el origen de la agencia (#857i), como en una asignación normal.
  Respuesta: `YaRecibido` = true, `FechaAlbaran` (y `FechaNueva` = ese día), `LineasPendientes`/`LineasCambiadas` 0, `Mensaje` «El pedido 220985 ya
  estaba recibido: no se ha cambiado ninguna fecha; el envío queda asignado a él.» (+ correos del envío y lo recordado). 409 si el envío ya consta
  recibido con OTRO pedido. Un correo YA aplicado a otro pedido (reasignar) a un pedido recibido sigue con el 400 (no se mezclan aplicado y real).
- **Remitente recordado sin candidatos** (caso «postquam» → 451 sin pedidos en el aire): en `GET …/PorAsignar`, un envío sin candidatos cuyo remitente
  del paquete está en la memoria lleva `ProveedorPropuesto` (el recordado), el nuevo `NombreProveedorPropuesto` y `Explicacion` (si no había otra):
  «Postquam es el proveedor 451 (POSTQUAM COSMETIC, S.L.), pero no tiene ningún pedido de compra enviado y sin recibir.»; si SÍ tiene pedidos en el
  aire (el correo se analizó antes de enseñar el remitente), «… y tiene un pedido de compra enviado y sin recibir, el 220990. El correo se analizó
  antes de saberlo: asígnelo a mano.» No se inventan candidatos. LA REGLA (pura) `ReglaRemitenteRecordadoSinCandidatos` (`RemitentePaquete.cs`).
  `NombreProveedorPropuesto` también se rellena cuando el proveedor propuesto sale de los candidatos. Todo aditivo: ningún campo cambia ni se quita.
- Nesto: (1) en «Envíos por asignar», una acción «Este remitente es del proveedor…» que llame al POST (o el «recordar» al asignar, que ya existía);
  (2) al asignar, si la respuesta trae `YaRecibido`, enseñar el `Mensaje` (no es un error) y quitar el envío de la lista; (3) mostrar
  `NombreProveedorPropuesto` y `Explicacion` cuando no hay candidatos. Sin cambios, Nesto sigue funcionando (todo aditivo).

## Intento de entrega fallido, descarte que se quita, avisos del propio Nesto y GLS en reparto (NestoAPI#857, Carlos 30/11/26; caso SEUR PV26-58844 de Postquam)
- **Intento fallido (solo la clase de SEUR)**: «hemos intentado entregar tu envío el ↵ 27-11-2026 ↵ pero no ha sido posible por ↵ AUSENCIA» (o el
  asunto «no hemos podido entregar tu envío»; vale cualquier motivo, se guarda tal cual, 50). `EstadoEnvioAgencia.IntentoFallido` (nuevo, al final del
  catálogo; el reenvío dice «intento de entrega fallido el 27/11/2026 (AUSENCIA)») con `EntregaAgencia.IntentoFallido` {Dia, Motivo}. Día: el del texto
  (hasta 15 días antes del correo) o el del correo. La clase no sabe el calendario: el servicio (`ReglaIntentoEntregaFallido.Completar`, en
  `FilaAnalizada`) pone como entrega estimada (origen Agencia) el NUEVO INTENTO = el próximo día hábil de Algete (`NuevoIntento` =
  `ReglaDisponibleCompra.Calcular` sin hora: el mismo calendario del disponible). Viernes 27/11 → lunes 30/11 (disponible 01/12).
  Columnas opcionales `IntentoFallidoDia`, `MotivoIntentoFallido` (`Scripts/Issue857k_ComprasCorreosIntentoFallido.sql`; sin ellas, todo igual salvo
  guardar día y motivo), en GET …/Correos. Fichero `IntentoEntregaFallido.cs`.
- **Retraso acotado**: no había ninguna regla de «solo adelantar»: la fase 3 pisa lo que hubiera con la fecha del envío. Lo nuevo es una GUARDA:
  si la fecha del envío sale de un intento fallido (`ReglaFechaRecepcionPorCorreo.Origen` = «IntentoFallido»), en el job y en `Corregir` (no al
  asignar a mano) `PeticionAplicacionFecha.SoloRetrasarFechasDelEnvio` = las `FechaRecepcionAplicada` de los correos del envío aplicados a ese pedido;
  una línea solo se RETRASA si su fecha es una de esas (`QueSePuedenCambiar`; sin fecha o con una posterior, lo de siempre). Las demás (a mano, la
  del envío del pedido…) se respetan: `ResultadoAplicacionFecha.LineasRespetadas`, `LineasRespetadas` y frase en la respuesta, sin promesa en riesgo.
  Pedido ya recibido: como siempre (`DecisionEnvio.YaLlego`, solo líneas en el aire). Rastro `CompraFechaPorCorreo` con `OrigenFecha` «IntentoFallido»
  e `IntentoFallido` {Correo, Dia, Motivo, FechasDelEnvio}.
- **Orden de los correos** (16:57 «no hemos podido» y 17:04 «será entregado hoy»): manda el más reciente (lo de siempre), pero un correo POSTERIOR al
  intento fallido del mismo bulto que da un día ANTERIOR al nuevo intento solo lo corrige si ese día sigue abierto cuando se procesa
  (`ReglaIntentoEntregaFallido.DiaAunAbierto`: hoy, laborable y antes de la hora de corte del picking, el mismo criterio que «la agencia aún
  puede entregar hoy» de #865; `ServicioAplicacionCorreosCompras` tiene `horaCorte` opcional). Sin esa función (vencidas, «por asignar»), nunca.
  Uno que da el nuevo día o uno posterior (reprogramación) sí manda. Si quedara un día pasado, #865 lo recalcula la mañana siguiente.
- **Descarte que se quita (Carlos 30/11/26: «En los casos en los que sea evidente que es ese pedido (porque es el único, por ejemplo), sí, quita
  el descarte.»)**: LA REGLA (pura) `ReglaDescarteEnvio` (`DescarteEnvio.cs`). Antes, `ProcesarEnvio` (ServicioAplicacionCorreosCompras) heredaba el
  descarte siempre (`MismoEnvio.Decidir` marca `Descartado` si alguno lo está y ninguno se aplicó). Ahora, en el job: si el envío es inequívoco con
  el criterio de siempre (`DecisionEnvio.Unico`) y ese pedido sigue en el aire y se CREÓ DESPUÉS del descarte (lo primero de primer envío o
  CabPedidoCmp.[Fecha Modificación]; descarte = el del correo descartado por una persona, no «(automático)») → se aplica a TODOS los correos del
  envío sin aplicar (también los descartados: el marcado pone Descartado = 0), «(automático)», con rastro `CompraCorreoDescarteQuitado` en
  Modificaciones («Estaba descartado desde el 27/11/2026 09:13 por Carlos; el pedido 221026 se creó después…») y la frase en el reenvío. Con el
  interruptor de aplicar apagado, no se aplica pero tampoco se hereda. Varios pedidos nuevos → no se quita ni se hereda: vuelve a «por asignar»
  (`ReglaEnvioYaNoPendiente` ya no lo saca) con `Explicacion` «Se descartó el …; desde entonces hay pedidos de ese proveedor: 221026, 221030.».
  Se respeta: remitente marcado «Ignorar», envío llegado, pedido fuera del aire, pedidos que ya existían, o sin poder leer los pedidos. La campana
  de «por asignar» sigue sin sonar para los envíos con descarte (mínimo viable). Reanalizar no aplica (nunca lo hace): lo hace el job con el siguiente correo.
- **Avisos del propio Nesto (caso Id 46, 30/11 8:00)**: el aviso de fechas vencidas de #865 (de nesto@) cita «DHL lo tiene en camino (expedición
  4313144860…)»; el lector sacó el código, lo juntó con el correo de DHL aplicado al 220993 y le puso el 02/12 (sin entrega estimada en el envío, la
  regla toma el correo MÁS RECIENTE —el 46, sin agencia— + 48 h: 30/11 8:00 → 02/12), pisando el 30/11 del job de vencidas. `CorreoDelSistema`
  (`AnalizadorCorreoSeguimiento.cs`): no se analiza (ni se guarda ni se apunta) lo que manda `REMITENTE` (nesto@nuevavision.es; no había constante
  común: ahora la usan ProveedorVencido y el reenvío), directo o como remitente original del último reenvío, ni lo que lleva el asunto de un aviso
  nuestro (`ASUNTOS`: el de vencidas, también con RE:/RV:/FW:). El dominio nuevavision.es NO (Compras reenvía avisos de agencias). Lo ya guardado
  (el 46) deja de contar: `MismoEnvio.Cuenta` lo saca de los envíos (y de la consulta a agencias) y la certeza (#853, `CertezaFechaEntrega`) no lo cuenta.
- **GLS**: su clase lee «ya está en reparto» / asunto «Hoy prevemos entregar tu envío de …» = entrega el día del correo, `EnReparto` (los horarios
  de los GLS Point no cuentan) y adelanta la recepción como el «será entregado HOY» de SEUR; «está en camino» pone `EnCamino` con la fecha que dé.
- Tras publicar: `POST api/Compras/AgenciasEntrada/Correos/Reanalizar?dias=7` (correos sin aplicar ni descartar: rehace estado y entrega; no aplica).
  Tests: `CorreosSeguimientoIntentoFallidoTests` (textos reales).

## Llegada sin fecha: un correo posterior SIN fecha no vuelve a empujar la recepción (NestoAPI#857, Carlos 30/11/26; caso DHL 4313144860 → 220993)
- Caso: el correo 41 (26/11 19:56, «DHL - Notificación de Entrega», sin entrega estimada) se aplicó con recepción 27/11; #865 la recalculó al
  30/11 a las 8:00; a las 8:00 entró otro correo del mismo envío sin fecha (el 46, un aviso del propio Nesto, ya filtrado) y a las 8:30 la
  recepción pasó al 02/12. Dos causas, dos arreglos:
- **(1) El plazo se cuenta desde el PRIMER correo** (`ReglaFechaRecepcionPorCorreo.LlegadaSinFecha`, pura): si ningún bulto del envío trae
  entrega estimada, por cada bulto (código) su PRIMER correo + el plazo de la agencia (la primera conocida del bulto: un correo sin agencia no
  cambia las 24 h de DHL por las 48 h «sin agencia»); entre bultos, el que llegue más tarde. Antes: el correo MÁS RECIENTE del envío + su
  plazo (cada correo nuevo reiniciaba la cuenta). Sirve a todo lo que usa `DiaDeLlegada`/`Calcular`: job, asignar a mano, `Corregir` y la
  fecha vencida de #865 (que con un día ya pasado sigue yendo a «la agencia lo tiene en camino» o a la estadística). Con fecha en algún
  bulto, nada cambia (`LlegadaDelEnvio`).
- **(2) Un correo sin novedad no vuelve a aplicar** (`ReglaCorreoSinNovedad`, pura, en `ProcesarEnvio` del job): con el envío YA aplicado a
  su pedido, solo se vuelve a poner la fecha si algún correo sin aplicar APORTA: entrega estimada (de la agencia, del proveedor, la consulta, el
  «hoy» del reparto o el nuevo intento de un intento fallido, que se guarda como entrega estimada), intento fallido, entrega confirmada o un
  bulto (código) que los aplicados no tenían. Un estado sin día («EnCamino» tras un «Admitido») NO aporta (decisión por defecto). Si nada
  aporta: no se toca ninguna línea (se respeta lo que tenga: la del envío, la recalculada por #865 o la puesta a mano), sin rastro ni
  promesa en riesgo, el correo se queda SIN aplicar (cuenta en el envío; el siguiente que aporte lo aplica con él) y el reenvío dice
  (desenlace nuevo `SinNovedad`): «Es del pedido de compra N, al que ya se aplicó este envío. El correo no trae fecha de entrega ni ningún
  estado nuevo: se mantiene la fecha que tiene.». Siguen moviendo fechas, como antes: un correo con entrega estimada, un estado con día
  (reparto hoy, intento fallido → siguiente hábil), la consulta a la agencia (`Corregir`) y el recálculo de vencidas (#865).
- Primera aplicación de un envío (nada aplicado aún, o descarte que se quita): lo de siempre. Cuándo puede ser peor que antes: un envío sin
  ninguna fecha que se atasca varios días da «hoy» (suelo) en vez de «último correo + plazo»; la vencida de #865 lo recoge al día siguiente.
  Sin script. Tests: `CorreosSeguimientoSinNovedadTests` (caso real 26/11 19:56 y 30/11 8:00 → no pasa al 02/12).

## Fecha de recepción a mano por la API (NestoAPI#857, Carlos 30/11/26: «Añadir la llamada a la API»; casos 220956 y 220993)
- Hasta hoy la fecha de recepción de las líneas de compra solo la cambiaban los correos (#857 fase 3) y el job de vencidas (#865); el
  `PUT api/PedidosCompra` solo la pone al ENVIAR el pedido (PathPedido) y no hay otro camino en la API (Nesto viejo la tocaba por su cuenta).
- **`PUT api/PedidosCompra/{empresa}/{pedido}/FechaRecepcion`** (`PedidosCompraFechaRecepcionController`, `[Authorize]`; los mismos grupos que
  asignan los correos de compras, `ComprasAgenciasEntradaController.PuedeVer`: Compras, Dirección, Informática; si no, 403 «Solo Compras,
  Dirección o Informática pueden cambiar a mano la fecha de recepción de un pedido de compra.»). Cuerpo `{ "Fecha": "2026-11-30", "Lineas": [1, 2],
  "Motivo": "…", "Ensayo": false }` (`PeticionFechaRecepcionCompraDTO`; `Lineas` = nº de orden, sin ellas o vacía, todas las pendientes).
  Respuesta 200 `RespuestaFechaRecepcionCompraDTO` { Empresa, Pedido, Fecha, Ensayo, LineasCambiadas [{Orden, Producto, FechaAnterior, FechaNueva}],
  LineasNoTocadas [{Orden, Producto, Motivo}], SiguienteLaborable, Mensaje }. 400 (texto de usted): sin cuerpo, sin fecha, sin motivo o de más de
  200, fecha anterior a hoy (Madrid), a más de 365 días, orden ≤ 0. 404 si no existe CabPedidoCmp. Nada que cambiar → 200 con LineasCambiadas vacío y
  «No hay nada que cambiar en el pedido de compra N: …». `Ensayo` = lo que cambiaría, sin escribir ni anotar nada.
- LA REGLA (pura) `ReglaFechaRecepcionManual` (`Infraestructure/PedidosCompra/FechaRecepcionManual.cs`): pendiente = el MISMO criterio que la
  aplicación por correo (`LINEAS_EN_AIRE`: Estado -1/1 y Enviado). Con `Lineas`, las pedidas que no se pueden tocar salen en LineasNoTocadas con
  su motivo («Ya está recibida.», «El pedido aún no se ha enviado al proveedor: la fecha se pone al enviarlo.», «No está pendiente de recibir.»,
  «No existe esa línea en el pedido.»); sin `Lineas`, lo recibido no se nombra. Las pendientes con esa misma fecha: «Ya tenía esa fecha.».
  Día no laborable de Algete (fin de semana o festivo): SE ACEPTA, como las fechas de los correos (el motor #606 ya lo saca en el picking del
  siguiente laborable), con `SiguienteLaborable` y una frase en el Mensaje. Fecha «disparatada»: no había regla para compras; 365 días.
- Escritura (`RepositorioFechaRecepcionManualSql.GuardarFechas`, una transacción): `LinPedidoCmp.FechaRecepción`, `Usuario` = LA PERSONA
  (`UsuarioAuditoriaHelper.Resolver`, 30) y `[Fecha Modificación]`, línea a línea SOLO si sigue pendiente y con la fecha leída (si no, va a
  LineasNoTocadas «Ha cambiado mientras tanto…»); rastro en Modificaciones Tabla **`CompraFechaAMano`** (junto a `CompraFechaPorCorreo` y
  `CompraFechaRecalculada`): Anterior {Empresa, Pedido, Lineas [{NumeroOrden, Producto, FechaRecepcion}]}, Nuevo {…, FechaRecepcion, Ordenes,
  LineasCambiadas, Origen «A mano», Motivo, Usuario}; Usuario de la fila = la persona.
- Efectos (los mismos que el cambio por correo, con la MISMA pieza): si retrasa algo con lo que contaban pedidos de venta, promesa en riesgo
  (#693) con `CambiosCompraPromesaRiesgo.AnotarCambioFecha` («pedido a proveedor N: fecha de recepción puesta a mano»). No hay más: el correo
  no avisa ni sincroniza nada al poner la fecha (el reenvío a Compras es del correo, no del cambio). Sin script.
- **Lo que queda por decidir (no se ha cambiado la política)**: (1) la aplicación automática por correo PISA una fecha puesta a mano si llega un
  correo del envío que aporta (entrega estimada, estado con día, bulto nuevo); uno sin novedad ya no (sección anterior). (2) La guarda del
  intento fallido no RETRASA una fecha a mano anterior al nuevo intento (salvo que coincida con una fecha que puso el envío) pero SÍ adelanta una
  posterior. (3) La certeza (#853) y la vencida (#865) no leen quién puso la fecha: con la fecha a mano distinta de la del correo aplicado, la
  línea pierde el «con seguimiento de la agencia» (Aproximada); cuando la fecha a mano pase, #865 la recalcula como cualquier otra. La marca
  para decidirlo: `LinPedidoCmp.Usuario` (la persona, ≠ «Correo de seguimiento» / «Fecha recalculada (vencida)») y Modificaciones `CompraFechaAMano`.
- Nesto: en el pedido de compra, una acción «Cambiar la fecha de recepción…» (fecha, líneas marcadas o todas, motivo obligatorio) que llame al PUT
  primero con `Ensayo` y enseñe LineasCambiadas/LineasNoTocadas y el Mensaje. Tests: `FechaRecepcionManualTests`.

## Entregado con fecha futura: pasa a hoy, y DHL lee sus estados (Carlos 03/12/26; caso 221028 de Anubis, DHL 0879493413)
- Caso: correo 52 (02/12 06:31, «está en camino», fecha prevista 3/12/2026) → recepción 03/12 a las 8:00; correo 55 (02/12 11:44, «está en
  reparto hoy») → aplicado a las 12:00 SIN adelantar (EstadoEnvio y OrigenEntrega NULL); DHL lo entregó a las 12:26; correo 57 (02/12 20:12,
  «ha sido entregado») → «no se pone ninguna fecha»; la recepción siguió en el 03/12 y el albarán se hizo el 03/12 a las 10:45.
- **Por qué el 55 no adelantó (era un fallo, no una decisión)**: `AgenciaEntradaDhl` no tenía `LeerEntrega` propio y el extractor común solo
  ve fechas («en reparto hoy» no lleva ninguna): sin entrega estimada, el envío se quedaba en recibido + 24 h = 03/12 (el suelo «nunca antes
  de hoy» no tuvo nada que ver). Además, 52 y 55 se guardaron con Codigo NULL: el botón «Ver estado y gestionar entrega» es un enlace de
  seguimiento de DHL SIN el código y, con un enlace, el núcleo ya no mira el texto («con nº de seguimiento 0879493413»); así cada aviso era un
  bulto suelto y el 57 (sin ese botón, con el código del texto) no se juntaba con ellos. Arreglado SOLO en la clase de DHL:
  `LeerEntrega` (asunto primero, luego el cuerpo, texto normalizado): «ha sido entregado»/«se ha entregado» → `Entregado` sin fecha; «está en
  reparto (hoy)»/«out for delivery» → `EnReparto` con entrega = el día del correo, sin tramo (como GLS y el «HOY» de SEUR); «está en camino» →
  `EnCamino` con la fecha que dé el extractor común. `ExtraerSeguimientos`: si ningún enlace da código, el del texto va delante (con el
  primer enlace como Url) y los enlaces detrás. Supuesto sin comprobar: el HTML real de esos avisos (solo se tenía el extracto).
- **Decisión de Carlos (03/12/26, literal)**: «En el caso en que la agencia diga que ya está entregado, pero en Nesto el pedido tenga una fecha
  de recepción futura, sí habría que actualizarla.» LA REGLA (pura) `ReglaEntregaConfirmada` (`EntregaConfirmada.cs`), en el job
  (`ServicioAplicacionCorreosCompras.AdelantarPorEntrega`, donde antes salía el desenlace `Entregado` sin más): con correos nuevos «entregado»
  (`EntregaConfirmadaCorreo.Es`), envío inequívoco (`DecisionEnvio.Unico`) e interruptor `Compras.CorreosSeguimientoAplicar` encendido, las
  líneas del envío en el aire (sin albarán) con fecha de recepción POSTERIOR a hoy pasan a HOY (el día en que se procesa el correo, aunque
  sea fuera de horario o no laborable: la mercancía ya está dentro). Hoy, pasada o sin fecha: no se toca. Solo las del envío: las del aviso
  del proveedor si las hay (`Ordenes`, como siempre); nunca las de OTRO envío vivo del mismo pedido (`OtrosEnviosVivos`: otro grupo de
  `MismoEnvio` aplicado a ese pedido sin entregar; sus `LineasAplicadas` o, si se aplicó a todo el pedido, las líneas con una fecha que
  puso él y no este, `FechasPuestasPorElEnvio`); y nada si OTRO bulto del mismo envío aún no ha llegado (`FaltaOtroBulto`: el día de
  llegada del envío sigue siendo futuro). Ya recibido (`YaLlego`) o sin líneas en el aire: nada, como antes.
- Escritura: el MISMO núcleo (`Aplicar` → `AplicarFecha`, una transacción) con `PeticionAplicacionFecha.EntregaConfirmada`, `FechasDelEnvio`
  y `OtrosEnvios`; el filtro se aplica dentro de la transacción (repositorio de verdad y el de las pruebas) y el UPDATE va siempre por nº de
  orden. Rastro en Modificaciones `CompraFechaPorCorreo` con `OrigenFecha` «Entregado» y `EntregaConfirmada` {Motivo «Entrega confirmada por
  la agencia: la mercancía ya está dentro y la fecha de recepción futura pasa a hoy.», FechasDelEnvio, OtrosEnviosVivos}; Usuario de las
  líneas «Correo de seguimiento»; el correo queda aplicado con FechaRecepcionAplicada = hoy; promesa en riesgo por la pieza común (adelantar
  no anota nada). Si no hay nada que adelantar (`EstadoAplicacionFecha.SinAdelantar`), ni se escribe ni se marca el correo (como antes).
- Reenvío (`TextosReenvioCorreoSeguimiento`, desenlace `Entregado` con `PorQueNoSeAdelanta`/`LineasDeOtroEnvio`): adelantada → «La agencia dice
  que ya está entregado: la fecha de recepción del pedido de compra 221028 pasa del 03/12/2026 a hoy, 02/12/2026, en 78 líneas (la mercancía ya
  está dentro; la recepción la marca el albarán).» (+ «N líneas con fecha posterior son de otro envío que aún no ha llegado: no se tocan.»); si
  no, «La agencia dice que ya está entregado, pero …» + por qué: ya tiene la fecha X, hoy o antes / son de otro envío / otro bulto aún no ha
  llegado (se espera el …) / poner la fecha está apagado / ya no tiene nada enviado y sin recibir / no se sabe (o puede ser de N) pedidos.
  Sin motivo, el texto de siempre. Asignar a mano y `Corregir` no cambian (ya calculaban con «Entregado» = día del correo, con el suelo de hoy).
- En el caso real, con lo de hoy: el 55 habría puesto el 02/12 a las 12:00 y el 57 (que el job, L-V 8:00-18:30, procesa el 03/12 a las
  8:00) ya no tiene nada que adelantar: «… ya tiene la fecha 02/12/2026, hoy (03/12/2026) o antes». Sin script. Tests:
  `CorreosSeguimientoEntregaConfirmadaTests` (los tres textos reales en orden; fecha futura, sábado, hoy, pasada, albarán hecho, ya medido
  como recibido, interruptor apagado, dos envíos del mismo pedido, otro bulto sin llegar); el antiguo
  `Job_UnEntregadoDeLaAgencia_NoPoneFecha_PeroGuardaElEstado` pasa a `…_AdelantaAHoyLaFechaFutura_YGuardaElEstado`.

## Pedidos de compra de más de 6 meses: ya no dan fechas y Compras recibe la lista (Carlos 03/12/26; caso 213727 en el pedido de venta 931890)
- La regla y dónde se aplica en el motor: fechas-entrega.md («No fiarse de los pedidos de compra de más de 6 meses»). `ReglaPedidoCompraViejo`
  (`PedidoCompraViejo.cs`): cabecera anterior a hoy − 6 meses y sin confirmar a mano en los últimos 6 meses.
- **Próxima entrada (#869)**: `ReglaProximaEntrada.Calcular` no usa sus líneas (con solo esas, sale la orientativa de lo no pedido) y lo dice:
  `PedidosViejosSinContar` y al final del `Texto` «No se cuenta el pedido 213727: es de hace más de 6 meses y sigue abierto (Compras debe anularlo o
  confirmarlo).». `SQL_EN_EL_AIRE` trae la fecha de la cabecera.
- **Aviso a Compras, en el correo de vencidas (#865, job L-V 8:00, `ProveedoresVencidosJobsService`)**, sin correo nuevo: sección «Pedidos de compra
  de más de 6 meses que siguen abiertos» (pedido, proveedor, fecha del pedido, líneas de producto sin recibir, uds. y fecha de recepción; el más
  antiguo primero) con «Ya no se usan para dar fechas a los clientes… Anúlelos o confirme la fecha: si sí van a llegar, ponga la fecha de recepción
  a mano…». Asunto: «…, N pedidos de más de 6 meses». El correo sale también si solo hay viejos. Lectura `IRepositorioProveedorVencido.LeerPedidosViejos`
  (`SQL_PEDIDOS_VIEJOS`, enviados con líneas TipoLínea 1 sin recibir); si falla, ELMAH «[Pedido de compra viejo]» y el correo de siempre.
- Las líneas vencidas de un pedido viejo ya NO se recalculan (#865) ni salen en las tablas de vencidas (moverles la fecha no sirve: no dan fechas, y
  era lo que escondía al 213727), y la campana «ProveedorVencido» (#606) no avisa de ellas. Confirmado a mano, vuelve a ser uno más.
- Sin GET: no había ninguno de vencidas al que colgarlo. Sin script ni interruptor. Tests: `PedidoCompraViejoTests`.
- **También lo rehabilita un correo de seguimiento reciente (Carlos 03/12/26)**: un pedido viejo vuelve a contar si en los últimos
  `MESES_UMBRAL` = 6 meses (el MISMO umbral y la misma cuenta que la confirmación a mano: la edad se cuenta desde ese día) se le ha aplicado un correo
  de seguimiento del proveedor o de la agencia (#857): la marca del propio correo en `dbo.ComprasCorreosSeguimiento` (`EmpresaAplicada`,
  `PedidoAplicado`, `AplicadoEl`), que ponen el job y «Asignar» a mano cambie o no la fecha. NO el rastro `CompraFechaPorCorreo` de Modificaciones:
  solo se escribe si cambia alguna fecha y se queda aunque el correo se reasigne a otro pedido. Una sola consulta para todo
  (`ConfirmacionesPedidoCompra.SQL_CONFIRMACIONES`: rastro `CompraFechaAMano` UNION ALL correos aplicados, por `sp_executesql` para no romper
  sin las columnas de `Scripts/Issue857d_ComprasCorreosAplicarFecha.sql`; sin ellas, solo lo de a mano), la misma caché de 10 minutos, que se
  olvida también al aplicar un correo (`RepositorioCorreosSeguimiento`, tras el Commit). La unión, pura: `ConfirmacionesPedidoCompra.Juntar` (por
  empresa + pedido, el día más reciente de los dos caminos). Vale en todos los sitios que ya usaban las confirmaciones: motor #606
  (`AnadirCompras`), próxima entrada (#869) y la lista de Compras del correo de vencidas (#865), cuyo texto dice ahora «… ponga la fecha de
  recepción a mano en el pedido de compra (o asígnele el correo de seguimiento del proveedor o de la agencia) …». El 213727 (sin correo ni fecha
  a mano) sigue fuera. Tests: `PedidoCompraViejoTests` (los dos caminos, correo de hace más de 6 meses, otra empresa, el 213727, `AnadirCompras`).

## Facturas de Meta Ads a partir de su PDF y adjuntos de los pedidos de compra (Carlos 09/12/26)

**Qué hace.** `POST api/FacturasProveedor/Meta` (multipart, uno o varios PDF en el campo «fichero», como mucho 20, 10 MB cada uno; solo
PDF) lee cada factura de Meta Ads (proveedor **1252**, empresa 1) y crea el pedido de compra como lo hace Administración a mano: UNA línea de
cuenta contable (TipoLinea 2) a la **62700003**, IVA de la línea **EX**, IVA de la cabecera el del proveedor (G21), **TAR / CONTADO**,
**ALG / VAR / CA, departamento ADM** (como las 10 que registró Administración desde 08/2025; corregido el 09/12/26), texto «Publicidad Meta » + la campaña principal (la línea de detalle de más importe que no es comisión) cortado a 50,
fecha = la de la factura (también FechaRecepcion y PrimerVencimiento). El número FBADS-… va a NºDocumentoProv (char 20: si no cabe, sus
últimos 20 caracteres) y entero en Comentarios (con el id de la transacción y la cuenta publicitaria) y en el adjunto. Lo factura y lo
deja **pendiente de pago** (CrearPago = false): lo paga después el cuadre de banco con el cargo de PayPal.

- **Ensayo por defecto** (`?ensayo=` o campo «Ensayo» del formulario; sin valor o null = true): devuelve lo leído, lo encontrado, la
  decisión y el plan del pedido, sin tocar nada.
- **De verdad** solo con el interruptor `Compras.FacturasMeta` = «1» en ParametrosUsuario «(defecto)» de la empresa 1 (sin fila: 409
  REGISTRO_APAGADO) y con la tabla (sin ella: 503 SIN_TABLA). Datos por dato, con los de código si no hay fila:
  `Compras.FacturasMeta.Proveedor` (1252), `.Cuenta` (62700003), `.Delegacion` (ALG), `.FormaVenta` (VAR), `.CentroCoste` (CA), `.Departamento` (ADM).
- **Permisos**: Administración, Dirección e Informática (403 a los demás).
- **Por el camino de siempre**: `CreadorFacturaCompra.CrearUnaVez`, el cuerpo de `api/PedidosCompra/CrearAlbaranYFactura` sacado del
  controlador (mismo prdCrearAlbaránCmp / prdCrearFacturaCmp, mismo ComprobadorFechaFacturaCompra, mismo reintento por deadlock),
  con dos ganchos dentro de la transacción: al empezar, `sp_getapplock` «FacturaMeta:{número}» y otra vez «sin repetir»; antes de
  confirmar, el PDF en `dbo.PedidosCompraAdjuntos` y el rastro en Modificaciones (Tabla «FacturaMeta»). Todo o nada.
- **Sin repetir**: por el número entero o la huella SHA-256 del PDF en los adjuntos, y por proveedor + NºDocumentoProv en CabFacturaCmp y
  CabPedidoCmp (además de la guarda YaExistia de CrearAlbaranYFactura). El mismo PDF dos veces en la petición cuenta una. Resultado
  FACTURA_YA_REGISTRADA con el pedido donde está; si TODAS lo están, 409 con el pedido.
- **Fecha cerrada**: FECHA_NO_PERMITIDA en esa factura con la fecha propuesta; NO se mueve sola (decisión pendiente de Carlos).

**Cuándo se registra sola** (`ReglaFacturaMeta`, pura): número FBADS, fecha, importe > 0, EUR, emisor Meta Platforms Ireland con IVA
IE9692928F, cliente A78368255 (con o sin ES), sin IVA repercutido, con la mención de inversión del sujeto pasivo (art. 196 de la Directiva
2006/112/CE) y, si hay detalle, que sume el total. Si no: «No se registra sola, revísela Administración: …» con los motivos. El lector
(`ExtractorFacturaMeta`, puro, sobre el texto de PdfPig) se construyó con los datos de la factura FBADS-588-106997973, NO con el texto
literal de un PDF de Meta: el primer ensayo con PDF reales es la prueba de verdad.

**Adjuntos de los pedidos de compra** (cualquier proveedor; tabla `dbo.PedidosCompraAdjuntos` fuera del EDMX,
`Scripts/PedidosCompraAdjuntos_FacturasMeta.sql`, ya lanzado; sin ella, 503 SIN_TABLA; desde el 10/12/26 son los documentos de proveedor de la sección siguiente: ámbitos, blob y borrado lógico): `GET api/PedidosCompra/{empresa}/{pedido}/Adjuntos`
(sin contenido), `GET …/Adjuntos/{id}` (descarga), `POST …/Adjuntos` (PDF o imagen, 10 MB, las reglas de los adjuntos de novedades; 404
si el pedido no existe), `DELETE …/Adjuntos/{id}` (desde el 10/12/26, borrado lógico con motivo; rastro en Modificaciones, Tabla
«PedidoCompraAdjunto»). Todos con [Authorize] y cerrados a los clientes de la tienda.

**El pago, para el cuadre de banco**: `GET api/Bancos/PagoMetaPendiente?importe=&fecha=` (solo lectura, una consulta): la cartera
pendiente (ExtractoProveedor TipoApunte 2) del 1252 con ese importe exacto (con cualquier signo) y fecha a ±5 días; la más cercana, o
todas en Candidatas con `Dudoso` si hay varias igual de cercanas; con su NºOrden. Lado de Nesto: sin hacer.

Medición nocturna «u» y «u1».

## Documentos de proveedor en el blob, corte 1 (Carlos 10/12/26)

**Qué cambia.** `dbo.PedidosCompraAdjuntos` (que se queda con su nombre: hay código y filas) pasa a ser LA TABLA DE DOCUMENTOS DE
PROVEEDOR. El documento es la factura del proveedor (o rectificativa, albarán, otro), anclado por **Empresa + Proveedor +
NumeroDocumentoProv** (el número ENTERO del proveedor, nvarchar(50)); encima, enlaces opcionales a Pedido (ya NULL-able: una factura de
acreedor sin pedido también cabe), FacturaCmp y Asiento. Los PDF **no van en la base de datos**: van al blob, contenedor PRIVADO
`documentos-proveedor` de la cuenta de siempre (cadena `Almacen:FotosBultosConexion`), ruta por contenido `{empresa}/{yyyy}/{huella}.{ext}`
(sin datos del proveedor). La tabla se queda con los metadatos. El blob se sube ANTES de la transacción (en ella solo van los metadatos;
si la transacción falla, el blob se queda sin fila y no estorba: al repetir se sube al mismo sitio) y nunca en ensayo. Descarga SIEMPRE
por la API con permisos: nunca un enlace firmado hacia fuera. La API nunca borra un blob ni una fila.

**Quién ve cada documento: su ÁMBITO** (texto libre, sin CHECK; `ReglaAmbitoDocumento`, pura):
- Administración, Dirección e Informática ven TODOS los ámbitos, siempre. Compras ve «Compras». Almacén y Vendedores, ninguno (un
  parámetro que los nombre como GRUPO no les da nada; un usuario suyo nombrado por su login, sí). Clientes de la tienda: 403
  (`[CerradoAClientesTienda]`).
- Lo demás, por parámetro: ParametrosUsuario empresa 1, usuario «(defecto)», clave **`Compras.Documentos.Ambito.{Ambito}`** (p. ej.
  `Compras.Documentos.Ambito.Profesores`), valor = lista de grupos o usuarios separados por comas o punto y coma, con o sin dominio. Añade
  lectores a los de las reglas fijas. Un ámbito sin fila lo ven solo los tres de siempre (y Compras, si es «Compras»). Un ámbito nuevo con
  fila (p. ej. `Compras.Documentos.Ambito.Acreedores`) aparece solo en la lista de ámbitos sin tocar código. Caché de 5 minutos
  (`LectorAmbitosDocumentosSql`). Ninguna fila se crea por script: «Profesores» empieza vacío (solo los tres).
- Ámbitos de partida: «Compras» (lo que llega a compras@ o sube Compras), «Administracion» (acreedores, lo que sube Administración y las
  facturas de Meta; las filas que ya había pasan aquí) y «Profesores» (las facturas de los profesores de los cursos).
- Al subir a mano, el ámbito por defecto: Administración → «Administracion», Compras → «Compras», el resto el primero que vea (Dirección e
  Informática: «Compras»). Solo se puede elegir uno que se vea (403). Comparación sin tildes ni mayúsculas («Administración» = «Administracion»).
- El listado de un pedido devuelve solo lo que el usuario ve, sin decir que hay más. 403 solo si no ve ningún ámbito. Un documento que no
  ve, al descargarlo o quitarlo: 404, como si no existiera.
- **Quitar = borrado LÓGICO** (son facturas con obligación de conservación): `Borrado`, `BorradoPor`, `FechaBorrado`, `MotivoBorrado`
  (obligatorio) y rastro en Modificaciones (Tabla «PedidoCompraAdjunto»). Pueden quitar quien ve el ámbito y es Administración, Dirección o
  Informática, cualquiera; Compras (Carlos 10/12/26), CUALQUIER documento del ámbito «Compras», lo subiera quien lo subiera o llegara por
  correo, y en otro ámbito que vea por parámetro, solo lo que subió él (Usuario de la fila = su login). Siempre con motivo y rastro. Quien
  solo ve por parámetro y no es de Compras, no quita. El script quita además el DELETE a la cuenta de la API.

**Endpoints** (todos con `[Authorize]` y `[CerradoAClientesTienda]`; `PedidosCompraAdjuntosController` → `ServicioDocumentosProveedor`):
- `GET api/PedidosCompra/Adjuntos/PuedeGestionar` → `{ PuedeVer, Ambitos[], AmbitoPorDefecto, PuedeSubir, PuedeQuitar, Estado }` (Nesto
  enseña la sección solo con PuedeVer).
- `GET api/PedidosCompra/{empresa}/{pedido}/Adjuntos` → la misma forma de antes más, aditivos, `Ambito`, `Proveedor`,
  `NumeroDocumentoProv`, `Tipo`, `FacturaCmp`, `Asiento`, `PuedeQuitar` (`Pedido` pasa a admitir null). Nunca el contenido ni la ruta.
- `GET …/Adjuntos/{id}` → el fichero (de la columna o del blob), `Cache-Control: private, no-store`.
- `POST …/Adjuntos` multipart: «fichero» (PDF o imagen, 10 MB, las reglas de Novedades) y opcionales «ambito», «numeroDocumentoProv»
  (hasta 50) y «tipo» (Factura, Rectificativa, Albaran, Otro; texto libre). 201. El Proveedor sale del pedido.
- `DELETE …/Adjuntos/{id}?motivo=` → 204 (borrado lógico); 400 sin motivo.
- `GET api/Proveedores/{empresa}/{proveedor}/Documentos?numero=` → por la clave de anclaje (número opcional), solo lo que ve; y
  `GET api/Proveedores/{empresa}/{proveedor}/Documentos/{id}` (la descarga, aunque no tenga pedido). Solo con el script A (antes, 503 SIN_SCRIPT).
- `POST api/PedidosCompra/Adjuntos/Migrar?aplicar=false&maximo=25` (Dirección e Informática; fuera de horario), calcado del de las capturas
  de Novedades: sin aplicar solo mira (pendientes, contenedor); con aplicar, de uno en uno: comprueba la huella, sube, vuelve a bajar,
  compara byte a byte y solo entonces, con UPDLOCK/HOLDLOCK y la misma huella, fija Contenedor/RutaBlob y vacía Contenido. Idempotente;
  hasta 200 por pasada. Al llegar a 0 lo dice.

**Antes y después de cada script** (detectado con OBJECT_ID y COL_LENGTH, caché de 5 minutos; `EstadoTablaDocumentos`):
- *Sin tabla*: 503 SIN_TABLA (como antes).
- *Original* (antes del script A): como hoy, el PDF en la columna; todas las filas cuentan como «Administracion»; subir a mano solo en ese
  ámbito (otro: 503 SIN_SCRIPT, para que no quede un documento que su dueño no vea); quitar y buscar por proveedor, 503 SIN_SCRIPT (nunca
  se borra). Meta registra como siempre.
- *ConBlob* (después del A): lo nuevo al blob; sin cadena o sin contenedor, las subidas y el registro de Meta dan 503 SIN_BLOB (el ensayo
  de Meta lo avisa) y lo que siga en la columna se descarga igual.
- *SinContenido* (después del B): igual, sin la columna.

**Meta** (`RepositorioFacturasMetaSql.Registrar`): sube el PDF antes de `CreadorFacturaCompra.CrearUnaVez` y graba el documento con ámbito
«Administracion», tipo Factura, Proveedor, NumeroDocumentoProv = el número entero FBADS-…, FacturaCmp y Asiento de la factura creada
(`DocumentoFacturaMeta.Nuevo`, puro). «Sin repetir» busca también por NumeroDocumentoProv (y sigue contando los quitados: la factura sigue
registrada).

**Núcleo de blob** `Infraestructure/AlmacenBlob/AlmacenBlobAzure.cs` (`IAlmacenBlob`: Subir, Descargar, ExisteContenedor; SIN Borrar;
firmas SAS de 5 minutos a mano con `SasBlobAzure`, recuerda el contenedor ya visto). `IAlmacenDocumentosProveedor` /
`AlmacenDocumentosProveedorAzure` encima. Los otros cuatro almacenes (fotos de bultos, capturas y vídeos de Novedades, firmas de
entrega) NO se han migrado al núcleo todavía. `PreparadorContenidoDocumento` es el punto común del manual y de Meta: decide columna o blob
y sube.

**Pasos de Carlos, en este orden:**
1. Publicar la API (funciona igual que hoy hasta el script A).
2. Crear en la cuenta de almacenamiento el contenedor **privado** `documentos-proveedor`.
3. Lanzar `Scripts/DocumentosProveedor_Blob.sql` (script A, sa en NV; idempotente, marca la columna RutaBlob): columnas nuevas, Contenido
   y Pedido NULL-able, CHECK Contenido o RutaBlob, CHECK borrado con motivo, índices (Empresa, Proveedor, NumeroDocumentoProv) y Huella,
   GRANT UPDATE y REVOKE DELETE, y rellena Proveedor (desde su pedido), NumeroDocumentoProv (desde NumeroFacturaProveedor), Tipo y
   FacturaCmp de las de Meta. Las filas existentes quedan en «Administracion».
4. `POST api/PedidosCompra/Adjuntos/Migrar` sin aplicar: comprobar Estado «ConBlob», contenedor y cuántos quedan.
5. `POST api/PedidosCompra/Adjuntos/Migrar?aplicar=true` hasta «quedan 0».
6. Lanzar `Scripts/DocumentosProveedor_QuitarContenido.sql` (script B): si queda alguna fila con contenido lo dice y no hace nada; si no,
   quita la columna Contenido (y su CHECK) y pone CHECK RutaBlob IS NOT NULL.
7. Si se quiere dar «Profesores» a alguien: fila `Compras.Documentos.Ambito.Profesores` en ParametrosUsuario «(defecto)» con su login o
   su grupo (caché de 5 minutos).

Nesto: sección «Adjuntos» en el detalle del pedido de compra (ver el commit de Nesto del 10/12/26). Medición nocturna «x» y «x1».
Tests: `DocumentosProveedorTests` y los de Meta en `FacturasMetaTests`.

## Documentos de proveedor, corte 2: facturas del buzón en sombra (Carlos 10/12/26)

**Qué hace.** Lee el buzón de Compras y reconoce, adjunto por adjunto, si parece una factura de proveedor y qué se propondría con ella.
SOLO apunta en una tabla de sombra: no adjunta, no sube nada al blob, no toca `dbo.PedidosCompraAdjuntos` ni nada de negocio.

- **Buzón y lector**: el MISMO de los correos de seguimiento (#857): `LectorBuzonComprasGraph` con las claves `ComprasBuzon*` de
  secretos.config (sin ellas, no hace nada: estado `SinBuzon`). Como el buzón es el mismo, no hay parámetro de buzón propio. Lee POR
  FECHAS (`LeerPagina`, como el histórico), nunca con el delta del job de seguimiento, para no cambiar ese camino: Graph se consulta dos
  veces, pero solo se descargan los PDF de los adjuntos que aún no están en la sombra (`LeerAdjuntos` + `LeerPdfs`, 5 PDF de 5 MB por
  correo, en memoria) y el texto lo saca el mismo `LectorTextoPdfPig` de Meta y de los avisos de salida.
- **La regla** (`ReglaFacturaCorreo`, pura, `Infraestructure/PedidosCompra/FacturasCorreo/`): por adjunto, certeza `Segura` / `Probable` /
  `Dudosa` / `NoEsFactura` / `YaEsta` con sus motivos legibles.
  - *NoEsFactura*: imágenes (las incrustadas de la firma ni se apuntan: solo se cuentan), ficheros que no son PDF, boletines
    (`BoletinComercial`), y lo que el nombre del fichero o el título del PDF (sus 800 primeros caracteres; manda la palabra que aparece
    antes) dice que es albarán, pedido (confirmación de pedido, purchase order…), presupuesto o proforma (proforma siempre gana). Un PDF que
    no dice «factura» en ningún sitio, salvo que tenga número, total y NIF (entonces Dudosa).
  - *Dudosa*: XML (puede ser Facturae: este corte no lo lee), PDF sin texto, ilegible, grande o no descargado (con el proveedor del
    remitente si lo hay), título que mezcla albarán y factura, sin proveedor, NIF y remitente de proveedores distintos, NIF de varios
    proveedores, sin número o sin total, varios pedidos que cuadran.
  - *YaEsta*: la huella SHA-256 del PDF ya está en `dbo.PedidosCompraAdjuntos`.
  - Proveedor: por el NIF del PDF contra `Proveedores.[CIF/NIF]` (sin guiones, puntos ni «ES»; los NIF de `Empresas` nunca cuentan: son el
    cliente de la factura), y si no, por el remitente: dirección exacta de un contacto (`PersonasContactoProveedor.CorreoElectrónico`) o su
    dominio (contactos o `Proveedores.Web`; nunca gratuitos ni nuestros, `AsignadorPedidosCompra`). Un correo reenviado desde nuestro dominio
    usa los «De:» del reenvío.
  - Número («Nº factura», «Factura nº», «Invoice number», «Factura X»…; nunca una fecha, un NIF o un importe), fecha («Fecha de factura…»,
    el lector de Meta), base, IVA y total solo si cada etiqueta da UN valor (con varios tipos de IVA, nada); base + IVA ≠ total = nunca Segura.
  - Destino: la factura (`CabFacturaCmp`) o el pedido (`CabPedidoCmp`) del proveedor con ese `NºDocumentoProv` (entero o sus últimos 20); si
    no, el ÚNICO pedido con líneas sin facturar (Estado -1, 1 o 2) cuyo total (suma de `LinPedidoCmp.Total`) cuadra a ±0,02 €.
  - *Segura* = factura clara + proveedor por NIF sin contradicción + número + total + destino único + importes que cuadran. *Probable* =
    lo mismo sin NIF o sin destino. Lo demás, Dudosa.
- **Tabla de sombra** `dbo.ComprasFacturasCorreoSombra` (fuera del EDMX; `Scripts/DocumentosProveedor_FacturasCorreoSombra.sql`, SIN
  LANZAR, idempotente, GRANT SELECT e INSERT): por adjunto, Message-ID, fecha, remitente, asunto recortado, nombre (el segundo con el mismo
  nombre, «nombre (2)»), tipo, tamaño, huella, certeza, tipo de documento, proveedor y por qué, número, fecha, importes, pedido, factura
  registrada, candidatos y motivos. Única por Message-ID + nombre del adjunto (idempotente). Sin la tabla, ni el job ni el POST leen nada
  (estado `SinTabla`) y el GET contesta 200 con Estado «SinTabla».
- **Job** `compras-facturas-correo-sombra` (`FacturasCorreoSombraJobsService`): L-V 9:45 y 12:45 Madrid (el de seguimiento va en :00 y :30),
  los últimos 4 días, sin reintentos ni concurrencia. **APAGADO** salvo ParametrosUsuario empresa 1 «(defecto)»
  **`Compras.FacturasCorreoSombra` = «1»** (sin fila = apagado). Un correo que falla (Graph no da adjuntos o PDF) no se apunta y se
  reintenta en la siguiente pasada; los demás siguen. ELMAH «[Facturas de compras en sombra] N adjunto(s) nuevo(s)…: 1 Segura, 2 Dudosa…»
  solo si hay algo nuevo, fallos o el buzón ha fallado.
- **Endpoints** (`FacturasProveedorController`, `[Authorize]` y `[CerradoAClientesTienda]`; Compras, Administración, Dirección e Informática
  = los que ven el ámbito «Compras» por las reglas fijas de `ReglaAmbitoDocumento`; los demás, 403):
  - `GET api/FacturasProveedor/Correo/Sombra?dias=7&certeza=Segura,Probable` → `{ Estado, Mensaje, Encendido, Dias, Total, PorCerteza, Filas }`
    (1-60 días; certeza desconocida, 400).
  - `POST api/FacturasProveedor/Correo/Sombra/Leer?dias=7` → 202 `{ JobId, Dias, Mensaje }`: encola en Hangfire UNA lectura de 1-30 días,
    AUNQUE el job esté apagado (es una petición explícita y solo apunta en la sombra).
- Medición nocturna «x2» (la sombra de 60 días) y «x3» (los datos para reconocer un adjunto, con valores que no existen).

**Qué NO hace**: adjuntar de verdad (desde el 23/12/26 lo hace el corte 3, en su sección). Tras mirar una o dos semanas de sombra con Compras (GET con `certeza=Segura,Probable` y
las `Dudosa` para ver qué falla), el corte 3 subirá el PDF al blob y lo apuntará en `dbo.PedidosCompraAdjuntos` (ámbito «Compras», tipo
Factura, Proveedor + NumeroDocumentoProv, pedido o FacturaCmp) por `PreparadorContenidoDocumento`, solo las Seguras y con el interruptor
`Compras.FacturasCorreoAdjuntar`. Tampoco lee XML (Facturae) ni PDF escaneados (sin OCR).

Tests: `FacturasCorreoSombraTests`.

### Siete facturas reales que no salían «Segura» (Carlos 16/12/26)

Uniuso, Maystar, Cosmética Cabinas, Perfect Beauty, Santex, Anubis y PostQuam. Reglas generales (ninguna atada a un proveedor), todo
sigue EN SOMBRA (no adjunta ni contabiliza; ningún interruptor cambia):

- **Remitente por dominio que nunca casaba**: `PersonasContactoProveedor.CorreoElectrónico` es char (relleno de espacios) y el parámetro
  nvarchar; con LIKE los espacios del final cuentan, así que `LIKE '%@dominio'` no casaba nunca. Y hay contactos con un salto de línea
  pegado (el de Anubis), que ni el igual ni el RTRIM quitan. Ahora la consulta compara `CORREO_NORMALIZADO` (sin CR, LF ni tabuladores y
  con LTRIM/RTRIM) en el igual, en el LIKE y en lo que devuelve; y en C# `ReglaFacturaCorreo.NormalizarCorreo` (sin espacios ni saltos, en
  minúsculas) en los dos lados.
- **El mismo dominio en dos fichas** (perfectbeauty.es en 689 Perfect Beauty y 72 Italorca): desempata el nombre del proveedor si sale en
  el PDF o en el asunto (todas sus palabras de 3 letras o más, sin la forma social, y 5 letras como poco; `ProveedoresPorNombre`); si sale
  uno solo, `PorQueProveedor` = «Dominio+Nombre» (o «Correo+Nombre»). Si no, ambigua como antes (Dudosa).
- **Importes por columnas** (`BuscarTerna`), cuando las etiquetas no dan base + IVA = total: en UNA línea la base, el tipo (21, 10 o 4,
  escrito aparte: el mismo «21,00» no vale de tipo y de cuota) y la cuota = base × tipo al céntimo; y en cualquier sitio el total = base +
  cuota. Decimales con coma o con punto («327.55 21.00% 68.79»). Con varios tipos (uno por tipo), la suma de bases y cuotas tiene que estar
  en el documento. Varias que cuadran: la de total mayor. Una etiqueta «total» que da OTRO importe manda (la terna sería casualidad), salvo
  que dé la base de la terna («SUMA TOTAL 605,27» de Santex y Anubis). El 0 % nunca por columnas (con 0 cuadra todo).
- **Número del asunto o del fichero** confirmado en el PDF: primero el que sigue a «Factura», «Factura venta», «Factura número»… del
  asunto y del fichero; luego la etiqueta del PDF (que ya no acepta lo que empieza por una fecha: «11/12/2026Fecha»); luego cualquier otro
  código del asunto o del fichero (no un 6 cifras suelto: suele ser nuestro pedido). Tiene que estar en el PDF con cualquier separador
  («F1/260765» = «F1-260765», «FA151997» = «FA-151997») y se guarda en la forma del PDF; por la derecha puede ir pegado a una fecha
  («2026/00775114/12/2026»). Nunca una fecha (también «11122026» con año de este siglo) ni un NIF. Mínimo 5 letras o cifras.
- **Fecha**: la pegada al número (detrás, o delante en su línea), luego la de la etiqueta de siempre, luego la pegada delante de «Fecha»
  («11/12/2026Fecha:»). En Santex gana la del número (04/12) a la del albarán citado (02/12).
- **Factura que cita sus albaranes antes que su título** (Santex: «Albarán SC/162780 de fecha…» … «TOTAL FACTURA»): si todas las veces que
  dice «albarán» es para citar uno (seguido de un código con cifras) y el documento tiene una señal fuerte de factura en cualquier parte
  («TOTAL FACTURA», «Nº/Número/Fecha factura», «Factura de venta», una línea «FACTURA»), es factura. Un «ALBARÁN VALORADO» o «ALBARÁN DE
  ENTREGA» sigue siendo albarán. El nombre del fichero «FAC_…», «FRA-…» también dice factura.
- **NIF con guion** («B-61905519»): se lee también.
- **Nuestro pedido citado** (6 cifras en el texto que son un pedido pendiente de ESE proveedor; los de otro no cuentan): si varios cuadran
  por el total y uno está citado, ese (destino único). Citado que no cuadra (portes, parte servida): se propone en `PedidoCompra` con su
  motivo, pero no es destino seguro (Probable). Varios citados: en `Candidatos`, diciendo si entre todos cuadran.
- **Factura a cero** (la cesta de Navidad de PostQuam): dice «total» y todos sus importes son 0,00 → total 0,00 reconocido; con total 0 no
  se busca pedido por el importe.
- **Factura ya registrada con otros separadores**: `NºDocumentoProv` se compara sin - / . _ ni espacios (`NUMERO_NORMALIZADO` en SQL,
  `ClaveNumero`/`ClavesNumero` en C#).

Resultado con la situación de ese día: Segura Uniuso 26-109788 (registrada 89206), Maystar FAC-00126-03408 (89212) y Santex FA-151997
(89205); Probable Cabinas NAC26-00527 (221170 no cuadra), Perfect Beauty 2026/007751 (221085 no cuadra: portes), Anubis F1-260765 (sin su
NIF en el PDF; 221178 no cuadra) y PostQuam FVC26-060549 a 0,00. Tests: `FacturasCorreoSombraFacturasRealesTests` (una por factura, texto
recortado, y las trampas).

### Segunda pasada: 30 días de correos reales (Carlos 16/12/26)

Prueba de Carlos con 30 días: 130 adjuntos, 22 Seguras (todas bien), 14 Probables, 27 Dudosas, 67 NoEsFactura. Reglas generales, todo
sigue EN SOMBRA (no adjunta ni contabiliza; ningún interruptor cambia). Tests: `FacturasCorreoSombraSegundaPasadaTests`.

- **Registrada con un número fiable = Segura** (aunque no se lea el total ni el NIF): proveedor sin dudas por cualquier vía (NIF, correo,
  dominio), factura clara, un número leído en el PDF que ya está registrado como factura de compra DE ESE proveedor. Número fiable
  (`MotivoNumeroNoFiable`): 4 cifras significativas como poco (sin los ceros de delante: «000411» no), ni un año, ni una fecha, ni un código
  postal (5 cifras seguidas de la población en mayúsculas o tras «C.P.»), ni un teléfono (9 cifras que empiezan por 6-9 o tras «Tel./Fax»),
  ni nuestro NIF, ni uno de nuestros pedidos (pendiente o citado tras «Pedido/Referencia»). Si no es fiable, sigue el camino de antes y se
  dice por qué. **El total registrado** se compara con el leído: si no coincide, Probable con los dos importes en el motivo.
  - De dónde sale (fuente comprobada por Carlos): `SUM(Importe)` de `ExtractoProveedor` con `Empresa`, `[Número]` = proveedor,
    `[NºDocumento]` = la factura de compra y `TipoApunte = '1'` (`RepositorioFacturasCorreoSombraSql.TOTAL_REGISTRADO`, columna `Total`
    de `SQL_REGISTRADOS`; null en los pedidos y si no hay apunte). Un abono, en negativo.
- **Totales mal leídos**: un total de etiqueta que no puede ser el total (menor que la base de la terna o igual al tipo: «Total €46,38»
  con base 452,38 en Mirplay, «Total:\n21,00» en Dduueett) no gana a una terna que cuadra; tampoco si otra etiqueta «total» da el de la
  terna. Una etiqueta MAYOR (un recargo, «Total factura 126,20» con base 100 + 21) sigue mandando (`TernaGanaALasEtiquetas`).
- **Terna en la zona del IVA** (`BuscarTernaZona`, si no está en una línea): en como mucho 12 líneas no vacías, la base, el tipo escrito
  (21/10/4 con «%» o «,00»; 21 o 10 sueltos, «EUROS21 0» de Fama Fabré), la cuota = base × tipo al céntimo y el total = base + cuota, cada uno
  en un sitio distinto; y «IVA»/«I.V.A.»/«Impuesto» en la zona o en las 6 líneas de encima. Sin esa palabra, nada (una línea de descuento
  de 21,00 no es un IVA).
- **Importes pegados** (`SepararImportesPegados`): «225,64186,48» → «225,64 186,48», «3.230,9721,00» → «3.230,97 21,00»; solo para leer
  importes (no el número ni la fecha). Un precio de 4 decimales («0,2598») no se parte.
- **Fecha**: nunca posterior a la fecha del correo (un día de margen; `Leer(texto, asunto, fichero, recibido)`; sin la fecha del correo,
  como antes). La etiquetada «Fecha»/«Fecha factura» antes que ninguna; nunca la de «Vto.», «Vencimiento» ni «Fecha de entrega/albarán/
  pedido/pago…» (la etiqueta más cercana por delante, hasta 60 caracteres). Sin etiqueta, la última sin etiqueta de vencimiento en los 120
  días antes del correo. Formatos «18. noviembre 2026», «18 / Noviembre / 2026», «23 de Noviembre de 2026», «07/12/26», «04-12-2026» y
  pegada por la izquierda («2810407/12/26»). Lector propio (`FECHA_FACTURA`): el de Meta (`ExtractorFacturaMeta`) no se toca.
- **Números**: con espacios alrededor del separador («FACTURA  2026 / 289» → «2026/289», «Núm: FAC - 949» → «FAC-949»); nunca un año
  solo («2026»); del fichero, también un tramo del código («FAC-A-2606297-17030720» → «A/2606297» si está en el PDF; `Tramos`).
- **Proforma citada** («DOCUMENTO ORIGEN\nProforma 2026/162 de…» en Lashbrow): no hace proforma a una factura (`ProformaComoTitulo`:
  citada = precedida de «documento origen/origen/referencia/según/s/» y seguida de un número). «FACTURA PROFORMA», «PROFORMA Nº 77» siguen
  siendo proformas.
- **XML de la misma factura que el PDF del mismo correo** (Weelko «*_ubl_bis3.xml»): NoEsFactura, tipo Xml, «Es la copia electrónica (XML)
  de la factura N…» (`MarcarCopiasElectronicas`: el número del PDF dentro del nombre del XML). Un XML solo, o con otro número, sigue Dudosa.
- **Ruido**: «Aviso de pago» / «Relación de facturas» / «Payments.PDF» = tipo `AvisoPago`; el fichero «Pedido_…», «Pedido de cliente…»,
  «Ped-…» = Pedido. NoEsFactura.
- **Abonos**: con el TÍTULO de abono o rectificativa al principio de una línea de la cabecera o en el nombre del fichero («Nota abono
  venta», «Factura rectificativa», «Nota de crédito», «Abono nº…»), rectificativa con base, IVA y total en negativo (REC26-0037: −7,26 como
  en contabilidad). Citar un abono («Según abono nº 12») no lo hace abono; lo que ya viene en negativo no se da la vuelta.

Antes y después con la regla pura sobre los 45 textos que hay (38 del mes y los 7 de antes; fuera del repo, fichas y registradas
simuladas desde el resultado de la prueba de Carlos): de 3 Seguras, 14 Probables, 20 Dudosas y 8 NoEsFactura a 17 Seguras, 18 Probables, 0 Dudosas y 10
NoEsFactura (avisos de pago y pedidos). Ninguna de las 7 de antes empeora. Las Seguras del mes sin texto guardado (Weelko, Maystar…)
no se han podido repasar.


## Documentos de proveedor, corte 3: adjuntar las facturas del buzón de Compras (Carlos 23/12/26, «Corte 3. Adelante»)

**Qué hace.** Las facturas que la sombra (corte 2) reconoce como **«Segura»** se guardan solas como documentos de proveedor: el PDF al blob
y su fila en `dbo.PedidosCompraAdjuntos`. Las `Probable` y `Dudosa`, NUNCA solas: las confirma Compras a mano. No registra ni contabiliza
facturas, no toca el pedido y no contesta a nadie.

- **Interruptor** `Compras.FacturasCorreoAdjuntar` (ParametrosUsuario empresa 1 «(defecto)»;
  `Scripts/OneShot_20261223_FacturasCorreoAdjuntar_Interruptor.sql`, SIN LANZAR, deja «Ensayo»). Gobierna SOLO el job:
  - sin fila, vacío o cualquier otro valor (también «1»): **Apagado**;
  - **Ensayo**: a ELMAH qué adjuntaría, sin escribir ni bajar nada (solo si la lectura trae alguna Segura nueva, para no repetirse);
  - **Encendido**: las adjunta. ELMAH «[Facturas de compras del correo] N factura(s) guardada(s)…» si guarda alguna o falla alguna.
- **Dónde corre**: dentro del job `compras-facturas-correo-sombra`, tras clasificar y solo si la lectura ha ido bien
  (`FacturasCorreoSombraJobsService.LeerYAdjuntar`). Mira las Segura de los últimos 4 días que falten: lo que falló se reintenta solo en la
  siguiente pasada, y al encender NO se adjunta lo más antiguo (eso, a mano). `POST …/Sombra/Leer` sigue sin adjuntar nada.
- **El PDF se vuelve a bajar del correo** (la sombra no lo guarda): por la hora de recepción y el Message-ID, y se elige por la HUELLA, no
  por el nombre. Si el correo ya no está en la bandeja de entrada (Compras lo ha movido), CORREO_NO_ENCONTRADO; si ningún PDF tiene esa
  huella, PDF_DISTINTO. En los dos casos hay que subirlo desde los adjuntos del pedido.
- Carlos 28/12/26: Compras NO mueve los correos a carpetas, se quedan en la bandeja de entrada. CORREO_NO_ENCONTRADO será raro (un correo
  borrado) y no hace falta leer otras carpetas.
- **El pedido de una factura ya registrada (Carlos 23/12/26)**: si la fila trae FacturaCmp y no trae pedido, al guardar se busca en las líneas
  de esa factura (`LeerPedidosDeFactura`, `LinPedidoCmp` por Empresa, NºProveedor y NºFactura; una lectura corta, no en ensayo) y se
  rellena SI es uno solo; con varios o ninguno, sin pedido (`ReglaAdjuntarFacturaCorreo.PedidoUnico`). Si la lectura falla, se guarda sin
  pedido y queda en ELMAH. Así el adjunto sale en Nesto, que lista por pedido. Consulta sin medir.
- **La fila**: Empresa + Proveedor + NumeroDocumentoProv, Pedido y FacturaCmp si la regla los dio (o el de la factura), Tipo Factura o Rectificativa, ámbito
  «Compras», Origen **«CorreoCompras»**, CorreoMensajeId y Usuario «Sistema (correo de Compras)» (o quien la adjunta a mano).
- **La regla** (`ReglaAdjuntarFacturaCorreo`, pura), por este orden:
  1. El mismo PDF (huella, o correo + nombre) ya está → YA_ADJUNTADA. Si alguien lo QUITÓ → YA_QUITADA: no vuelve, ni solo ni por aquí.
  2. NO_ES_FACTURA; sola y no Segura → NO_SEGURA; sin proveedor o número → FALTAN_DATOS; sin huella o sin ser PDF → SIN_PDF.
  3. De Meta (proveedor 1252 o FBADS-…) sin registrar → FACTURA_META: `POST api/FacturasProveedor/Meta` busca en estos documentos y, si ya
     estuviera su PDF, la daría por registrada sin estarlo.
  4. Ya hay OTRO documento de la misma factura (mismo proveedor y número, no quitado ni albarán) → sola no
     (OTRO_DOCUMENTO_DE_LA_FACTURA); a mano, sí, con aviso.
- **Sin repetir**: además, al grabar, `RepositorioAdjuntarFacturasCorreoSql.CrearSiNoEsta` va por `UnidadDeTrabajo.TodoONada` con
  `sp_getapplock` por la huella y vuelve a mirar si está. El job y una persona a la vez dan un solo documento.
- **Nada a medias**: primero el blob y después la fila. Si la fila falla, no queda fila; el blob se queda suelto y no estorba (ruta por
  contenido: al repetir va al mismo sitio). Una que falla no para a las demás ni al job.
- **Rastro, sin columna nueva**: la tabla de la sombra NO cambia (sigue con solo SELECT e INSERT). Si una fila se adjuntó y con qué Id se
  saca de `PedidosCompraAdjuntos` (huella o correo + nombre), que es la única verdad: también cuenta lo que alguien subió a mano.
- **Núcleo común** `NucleoGuardarDocumento.Guardar`: lo usan la subida a mano (`ServicioDocumentosProveedor.Subir`) y el correo. Meta sigue
  con `PreparadorContenidoDocumento` directamente (su fila va dentro de la transacción de la factura).

**Endpoints** (`FacturasProveedorController`; quien ve los documentos del ámbito «Compras»: Compras, Administración, Dirección, Informática y
lo que diga `Compras.Documentos.Ambito.Compras`; los demás, 403):
- `GET api/FacturasProveedor/Correo/Adjuntar?dias=7&todas=false` → `{ Estado, Mensaje, Modo, Dias, Adjuntadas, SeAdjuntarian, SoloAMano,
  Filas[] }`; cada fila con `Adjuntada`, `DocumentoId` (y su origen, usuario y fecha), `SeAdjuntariaSola`, `PuedeAdjuntarseAMano`, `Codigo` y
  `Mensaje`. 1-60 días; `todas=true` añade lo que no es factura. Estado «SinTabla» o «SinDocumentos» sin las tablas.
- `POST api/FacturasProveedor/Correo/Sombra/{id}/Adjuntar?ensayo=true` → UNA fila, a mano; ensayo por defecto. **No depende del
  interruptor** (es lo mismo que subir el PDF a mano) y admite también las «Dudosa» que tengan proveedor y número: las dos cosas,
  confirmadas por Carlos el 23/12/26. Siempre el mismo cuerpo `{ Ensayo, Adjuntada, Codigo, Mensaje, Avisos, Factura,
  Documento }`: 200 en ensayo (aunque no se pueda: lo dice `Codigo`), 201 guardada, 409 si ya está o no se puede, 404, 403 y 503.

**Lo que hay que saber**: la sección «Adjuntos» de Nesto lista por PEDIDO: una factura registrada con líneas de varios pedidos (o de ninguno)
se guarda sin pedido y solo sale en `GET api/Proveedores/{empresa}/{proveedor}/Documentos`. Sin medición nocturna todavía.

Tests: `FacturasCorreoAdjuntarTests`.

## Crear solo el albarán de un pedido de compra que ya existe (Carlos 11/12/26; pedido 221022 de Santiago)

### Crear albarán con ensayo y 409 de stock (11/12/26)

Caso: el 221022 tenía una línea de −20 de un producto con 16 en ALG. El único camino de la API creaba albarán **y** factura (y además el
pedido: `api/PedidosCompra/CrearAlbaranYFactura` NO sirve para un pedido existente) y el procedimiento contestaba «Se quedaría un stock
negativo» sin decir qué producto ni cuánto faltaba. No había endpoint equivalente, así que es nuevo; el albarán lo sigue haciendo
`prdCrearAlbaránCmp` por **su único punto de llamada**, `PedidosCompraService.CrearAlbaran` (el de CrearAlbaranYFactura y el de «Terminar
recepción» de Ariadna), que gana un parámetro opcional `empresa` (null = la 1, como siempre).

**`POST api/PedidosCompra/{empresa}/{pedido}/Albaran`** (`PedidosCompraAlbaranController`, `[Authorize]`; desde el 11/12/26 solo Compras,
Administración, Dirección e Informática: ver «Permisos» abajo). Cuerpo (todo opcional; sin cuerpo = ensayo de todas las pendientes):
`{ "Ensayo": true, "Lineas": [NºOrden…], "Fecha": "2026-12-11", "NumeroDocumentoProv": "A-77" }`.
- `Ensayo` = **true por defecto**: lee sin bloquear y no escribe nada.
- `Lineas` vacío = todas las pendientes. Pendiente = lo que coge el procedimiento: Estado 1, VistoBueno y FechaRecepción ≤ el corte.
- `Fecha` = el corte (la `@FechaRecepción` del procedimiento; null = ahora). El procedimiento fecha el albarán con GETDATE() según la copia
  de `Scripts/prdCrearAlbaranCmp_EntradaNetaEstado2.sql`: la fecha NO cambia la del albarán, solo qué líneas entran.
- `NumeroDocumentoProv` (≤ 50): se guarda en `CabPedidoCmp.NºDocumentoProv` en la misma transacción; el procedimiento lo copia al albarán.

Respuesta 200 (`ResultadoAlbaranCompraDTO`): `Ensayo, Empresa, Pedido, Proveedor, Albaran (null en ensayo), FechaCorte,
NumeroDocumentoProv, Lineas [{Id, Producto, Texto, Almacen, Cantidad, FechaRecepcion, BaseImponible, Total}], LineasNoEntran [{Id,
Producto, Motivo}] (informativo: en curso pero con fecha posterior, sin visto bueno o no pedidas), LineasRechazadas (pedidas en Lineas que
no se pueden), AvisosStock [{Linea, Producto, Texto, Almacen, Pedido, Cantidad, Stock, NetoAlbaran, StockDespues, Falta, AdmiteNegativo,
Ficticio, Mensaje}], BaseImponible, Total, PuedeCrearse, Mensaje`.

Errores (cuerpo del filtro global `{ error: { code, message, details: { empresa, pedido, lineas } } }`):
- 404 `PEDIDO_COMPRA_NO_EXISTE`.
- 409 `PEDIDO_SIN_LINEAS_PENDIENTES` (en ensayo y en real) si no hay nada que albaranar.
- 400 `LINEAS_NO_ALBARANABLES` (solo la real; el ensayo las lista en LineasRechazadas) con `details.lineas` = [{Id, Producto, Motivo}].
- 409 `STOCK_INSUFICIENTE_DEVOLUCION` (solo la real; el ensayo lo dice en AvisosStock con Falta > 0 y PuedeCrearse = false) con
  `details.lineas` = los avisos con falta (producto, almacén, pedido, stock, falta…). No se crea nada.
- 400 `PETICION_ALBARAN_COMPRA_INVALIDA` (líneas no positivas, documento largo). Otro error del procedimiento (nº de serie, ubicación…)
  viaja como hasta ahora (500, con «[Todo o nada]» en ELMAH).

**La regla** (`ReglaAlbaranCompra`, pura): avisos por cada línea de producto (TipoLínea 1) con cantidad negativa; stock = suma de
ExtractoProducto del producto en su almacén, en **ALG empresas 1 y 3 juntas** (la 3 vende del mismo stock físico; resto de almacenes,
solo la del pedido); lo que falta se calcula con el **neto** del albarán en ese producto y almacén (una entrada del mismo albarán compensa);
almacén con `PermitirNegativo` o producto `Ficticio`: nunca falta. Una consulta para todos los pares (`RepositorioAlbaranCompraSql.SQL_STOCKS`,
`VALUES`), sin N+1.

**Todo o nada** (`UnidadDeTrabajo.TodoONadaAsync`): primero se calcula sin bloquear (el 409 previsible no abre transacción ni llena
ELMAH); dentro se vuelve a leer con UPDLOCK (líneas y extracto) y se decide con eso; NºDocumentoProv; si se pidieron solo unas líneas, las
demás pendientes se **apartan** poniendo VistoBueno = 0 (el procedimiento no admite lista de líneas) y se devuelven a 1 tras el
procedimiento, en la misma transacción; postcondición: las que entran, en Estado 2 con ese albarán, y las apartadas, en Estado 1 con visto
bueno. Red de seguridad: si aun así el procedimiento dice «stock negativo», 409 `STOCK_INSUFICIENTE_DEVOLUCION` con los avisos calculados.

**Para el botón de Nesto**: 1) POST con `{}` (o con `Lineas`) → enseñar Lineas, importes, LineasNoEntran y AvisosStock (resaltar Falta >
0); si `PuedeCrearse` es false, no ofrecer «Crear». 2) Confirmado, el mismo cuerpo con `"Ensayo": false` → `Albaran`. 3) Ante 409/400,
enseñar `error.message` y, si hay, `error.details.lineas`.

Sin script SQL. Tests: `AlbaranPedidoCompraTests`.

### Permisos: solo Compras, Administración, Dirección e Informática (11/12/26)

Decisión de Carlos: el POST (ensayo **y** real) solo lo pueden hacer Compras, Administración, Dirección e Informática
(`PedidosCompraAlbaranController.PuedeCrear`, con `IsInRoleSinDominio`). Sin sesión, 401 como antes; identificado sin esos grupos, **403**
con el texto «El albarán de un pedido de compra solo lo pueden crear Compras, Administración y Dirección.» y no se lee nada. La recepción de
Ariadna y `CrearAlbaranYFactura` no cambian.

**`GET api/PedidosCompra/Albaran/PuedeCrear`** (`[Authorize]`) → `true`/`false` para quien llama: Nesto lo pide al abrir el pedido de compra y
oculta o deshabilita el botón «Crear albarán» si es false. Tests en `AlbaranPedidoCompraTests` (región «Controlador y permisos»).

## DHL Express internacional y «S.R.L.» (Carlos 16/12/26; caso Faby, correo 82, DHL 1100332225 → 221194)
- Quedó por asignar aunque FABY LINE, S.R.L. (839) solo tenía un pedido en el aire y el cuerpo decía «FABY LINE»: `NombreSinSociedad` quitaba la
  forma societaria letra a letra y con «S.R.L.» se paraba en la R («FABY LINE S R»). Ahora junta primero 3 o 4 letras sueltas («S.R.L.», «S.P.A.»,
  «S.A.R.L.»). Afectaba a todos los proveedores extranjeros con esas siglas con puntos.
- `AgenciaEntradaDhl` lee el aviso de DHL Express en inglés: «AWB Number:» (código), «Pieces:» (bultos) y el estado de «event group "…"» (Picked up →
  EnCamino, Out for delivery → EnReparto hoy, Delivered → Entregado; los nombres de los dos últimos son supuestos, solo se ha visto «Picked up»).
- Sin fecha de DHL y recogido en otro país (el de «Cust. Ref: {AWB}{país}{fecha}»), la llegada son 4 laborables
  (`LABORABLES_DESDE_EL_EXTRANJERO`), no 24 h. Origen `Calculada` (`OrigenEntregaCorreo`, prioridad 0): cualquier fecha de la agencia o del
  proveedor le gana, y el reenvío lo dice («calculada por Nesto»).

## Factura de proveedor (épica Nesto#660, Carlos 17/12/26)

### El total del pedido de compra, como la factura (NestoAPI#933)
`PedidoCompraDTO.Total` ya no es la suma del total de cada línea: es `ReglaIvaPorTipoCompra` (pura): bases agrupadas por (% IVA, % recargo),
IVA y recargo redondeados a 2 POR TIPO y suma de los tipos, que es como factura el procedimiento. Con un tipo da lo mismo que antes; con
varios podía salir un céntimo distinto. Aditivo: `ImportesPorTipoIva` [{PorcentajeIva, PorcentajeRecargo, BaseImponible, ImporteIva,
ImporteRecargo, Total}] en el GET. `PedidoBase.Total` pasa a `virtual` (el de venta no cambia). La lista (`GetPedidosCompra`) sigue sumando
el Total de las líneas guardadas. Nesto calcula lo mismo en su `PedidoCompraDTO`. Tests: `PedidoCompraDTOTests` (región #933).

**IRPF (17/12/26, tras contrastar con `prdCrearFacturaCmp` y líneas reales).** `LinPedidoCmp.Total` YA resta el IRPF (base 2.625, IVA 0,
[% IRPF] 0,15 → Total 2.231,25). El total del pedido también: `ReglaIvaPorTipoCompra.Total` = bases + IVA por tipo − `Irpf`, con
`Irpf` = round(sum(base × % IRPF) agrupado por porcentaje, 2), como el procedimiento. Antes NO lo restaba (ni el #933 ni la suma de antes
en la API; en Nesto, la suma de los totales de línea de la API, que tampoco lo restaban): un pedido con IRPF salía por el total sin retener.
Aditivos: `LineaPedidoCompraDTO.PorcentajeIrpf` (el [% IRPF] de la línea, en el GET) e `ImporteIrpf`, y `PedidoCompraDTO.ImporteIrpf`.
`ToCabPedidoCmp` guarda el [% IRPF] de cada línea (antes el POST lo dejaba a 0). En el `PUT …/Cambios` (#932) el [% IRPF] de una línea
guardada **no se toca** (un Nesto que no lo mande no lo borra) y su Total se recalcula restándolo; el PUT de siempre solo toca la cabecera.

### Ensayo de CrearAlbaranYFactura (NestoAPI#930)
`CrearFacturaCmpRequest` gana `Ensayo` (opcional, **false por defecto**: la conciliación del banco y las facturas de Amazon y de Meta no lo
mandan y siguen EXACTAMENTE igual) y `TotalEsperado` (opcional). Con `Ensayo: true` no se escribe nada ni se abre transacción
(`CreadorFacturaCompra.Ensayar`): las mismas comprobaciones previas que la real (factura ya registrada por proveedor + nº, fecha de compras
con su propuesta) y la respuesta de siempre con `Ensayo = true`, `Exito = false`, `ImporteFactura` = el total previsto y
`Previsualizacion` (aditivo):
- `Lineas` con la cuenta de cada una: TipoLínea 2 = la que lleva; 1 = `GruposProducto.CtaCompras` de su grupo (sin ella, aviso SIN_CUENTA
  que no bloquea); 3 (inmovilizado), la pone el procedimiento; 0 (texto) no cuenta. El pedido se toma como lo grabaría CrearPedido (sin
  productos a cantidad 0 y con el pronto pago del plazo si no lo trae).
- `ImportesPorTipoIva`, `BaseImponible`, `Total` (#933); `Vencimientos` con el plazo (primero = el de la cabecera si no es anterior a la
  factura; si no, fecha + días y meses del primer plazo; reparto como la venta, el resto en el último); `Asiento` PREVISTO (gasto o
  compra al Debe por cuenta, IVA soportado por tipo con `ParametrosIVA.CtaSoportado`/`CtaRecargoSoportado`, el proveedor al Haber; al
  revés si es negativo). Contrastado el 17/12/26 con `prdCrearFacturaCmp` y dos asientos reales (ver «Previsión contra el procedimiento»).
- `Avisos` [{Codigo, Mensaje, Bloquea}]: CUENTA_NO_EXISTE y CUENTA_ANULADA (`PlanCuentas.Estado` < 0; de las líneas y del IVA),
  FACTURA_YA_REGISTRADA, FECHA_COMPRAS_CERRADA (con `FechaPropuesta`) y SIN_LINEAS bloquean; TOTAL_DISTINTO, SIN_CUENTA y PLAZO_NO_EXISTE
  solo avisan. `PuedeContabilizarse` = ninguno bloquea.
LA REGLA: `ReglaPrevisualizacionFacturaCompra` (pura), con `PrevisualizadorFacturaCompra` + `LectorDatosFacturaCompraSql` (una consulta por
tabla: plazo, grupos, ParametrosIVA, PlanCuentas). Tests: `PrevisualizacionFacturaCompraTests`.

### Previsión contra el procedimiento: IRPF, descuentos y lo que rechaza (17/12/26)
Contrastada la previsión de #930/#929 con `prdCrearFacturaCmp` (copia leída fuera del repo) y dos asientos reales:
- **IRPF.** `Total` = lo que se debe al proveedor (después del IRPF); aditivos `TotalAntesIrpf` e `ImporteIrpf`. Apunte del IRPF al
  proveedor de IRPF de la empresa (`Empresas.ProveedorIRPF`/`ContactoProveedorIRPF`) al Haber (al Debe si es negativo) y el proveedor por
  lo que se le debe; los vencimientos, por ese importe. Real: base 2.625,00, IVA 0, IRPF 15 % → 2.625,00 Debe, 393,75 Haber IRPF,
  2.231,25 Haber proveedor y efecto 2.231,25. `TotalEsperado` (y el 409 TOTAL_NO_COINCIDE de #929) vale con cualquiera de los dos totales
  (`CoincideTotal`): las facturas de profesionales dicen los dos.
- **Descuentos.** Las líneas de producto van con su BRUTO (round por línea) a `GruposProducto.CtaCompras` por cuenta (las negativas al
  Haber en `CtaAbonosCmp`), el descuento de producto al Haber en `GruposProducto.CtaDescuentosCmp` y el de compra y el de pronto pago en
  `Empresas.CtaDescuentoCmp` / `CtaDtoPPCmp`, con las mismas fórmulas en cadena del procedimiento. Real: 850,80 Debe 60000000, 531,75 Haber
  60000100, portes 8,50 Debe 62400000, IVA 68,79 y proveedor 396,34. **El descuento de proveedor no se reproduce**: el procedimiento lo
  cuenta también dentro del de compra; con alguna línea con `DescuentoProveedor` ≠ 0 no se prevén esos dos apuntes y sale el aviso
  DESCUENTO_PROVEEDOR_SIN_PREVER, que no bloquea. Las líneas de cuenta van una a una (como el procedimiento).
- **Lo que el procedimiento rechaza, como avisos que bloquean**: INMOVILIZADO_CON_DESCUENTOS, RECARGO_EN_COMPRAS (IVA con cuenta o
  % de recargo), IVA_SIN_CUENTA (% ≠ 0 sin cuenta de soportado) e IRPF_SIN_PROVEEDOR. «Proveedor sin condiciones de pago» está en un
  bloque comentado del procedimiento: no se comprueba.
- Lo que sigue sin reproducirse: `prdAjustarDíasPagoProveedor` en los vencimientos y los asientos de regularización de los albaranes de
  otro mes (cuenta transitoria). El lector lee además `GruposProducto` (tres cuentas) y `Empresas` (cuentas y proveedor de IRPF). Las
  líneas de #929 traen Bruto, descuentos y [% IRPF] (`SQL_LINEAS`).

### Facturar un pedido de compra que ya tiene albarán (NestoAPI#929)
**`POST api/PedidosCompra/{empresa}/{pedido}/Factura`** (`PedidosCompraFacturaController`, `[Authorize]` + `[CerradoAClientesTienda]`; los
mismos permisos que el albarán: Compras, Administración, Dirección e Informática, 403 de usted a los demás) y **`GET
api/PedidosCompra/Factura/PuedeCrear`** para el botón. Cuerpo: `{ "Ensayo": true, "NumeroFactura": "F-77", "Fecha": "2026-12-17",
"TotalEsperado": 121.00 }`; `Ensayo` **true por defecto**, `NumeroFactura` obligatorio (≤ 20, el ancho de NºDocumentoProv), `Fecha` null = hoy.
- Entran las líneas con albarán (estado 2) sin factura; las que no tienen albarán se quedan (`LineasSinAlbaran`, informativo).
- Respuesta (`ResultadoFacturaCompraDTO`): Ensayo, Empresa, Pedido, Proveedor, NumeroFactura, Fecha, Factura/Asiento (null en el ensayo),
  ImporteFactura, `Previsualizacion` (la de #930), LineasSinAlbaran, PuedeCrearse, Mensaje.
- Errores (filtro global `{ error: { code, message, details } }`): 400 PETICION_FACTURA_COMPRA_INVALIDA; 404 PEDIDO_COMPRA_NO_EXISTE; 409
  PEDIDO_SIN_LINEAS_ALBARANADAS (también en ensayo: «cree antes el albarán»); solo la real: 409 FACTURA_YA_REGISTRADA (proveedor + nº en
  CabFacturaCmp de esa empresa), FECHA_COMPRAS_CERRADA (`details.fechaPropuesta`, como el 409 de CrearAlbaranYFactura; el ensayo la da en
  `Previsualizacion.FechaPropuesta`), TOTAL_NO_COINCIDE (solo si se manda TotalEsperado) y FACTURA_COMPRA_NO_CONTABILIZABLE (cuentas que no
  existen o anuladas).
- **Todo o nada** (`UnidadDeTrabajo.TodoONadaAsync`): primero sin bloquear; dentro se vuelve a leer con UPDLOCK y a decidir; NºDocumentoProv
  en la cabecera (si cambia); la factura por `CreadorFacturaCompra.FacturarPedidoExistente` → `PedidosCompraService.CrearFactura` (EL
  único sitio que llama a prdCrearFacturaCmp; gana `empresa` opcional, null = la 1, y la cabecera de la factura se busca ya con la empresa);
  postcondición: las líneas que entraban, con ese NºFactura; tras confirmar, el recálculo del precio medio (#547), como CrearAlbaranYFactura.
- `BuscarFacturaExistente` gana `empresa` opcional (null = la 1). Sin script SQL. Tests: `FacturaPedidoCompraTests`.

### Guardar los cambios de cabecera y líneas (NestoAPI#932)
El PUT de siempre (`PUT api/PedidosCompra`, el que usa el Nesto publicado con su DTO para enviar el pedido) **no cambia**: con su contrato no
se distingue al Nesto viejo del nuevo, así que el guardado va por un endpoint NUEVO:
**`PUT api/PedidosCompra/{empresa}/{pedido}/Cambios`** con `{ "Pedido": {el DTO del GET}, "Version": "la del GET" }`.
- `Version` (aditivo en el GET de `api/PedidosCompra?empresa=&pedido=`): `HuellaPedidoCompra`, SHA-256 de lo editable de la cabecera y de
  cada línea (también estado e importes). Obligatoria; si el pedido no está igual, 409 `PEDIDO_COMPRA_CAMBIADO` («vuelva a cargarlo»).
  Se comprueba antes sin transacción y otra vez dentro con el pedido bloqueado (UPDLOCK). La respuesta trae la `Version` nueva, leída
  de la BD tras los desencadenadores.
- Cabecera: NºDocumentoProv (≤ 20), fecha, forma y plazos de pago, primer vencimiento y comentarios, solo si cambian (forma y plazos
  vacíos no borran). Líneas por NºOrden (`Id`): Id ≤ 0 = nueva, como la crea el POST (`ToCabPedidoCmp`, regalo incluido); la que está y
  cambia algo editable se reescribe (importes incluidos, los recalcula la BD); la que no viene se borra; la de producto a 0 unidades se
  borra. Las de estado ≥ 2 (albarán o factura) **no se tocan** y van a `LineasNoModificables` [{Id, Producto, Motivo}] si se querían
  cambiar o borrar; las que no cambian, ni se mencionan.
- Todo o nada (`UnidadDeTrabajo.TodoONadaAsync`); usuario = el del token. Si llega `PathPedido` y no estaba enviado, lo mismo que el PUT de
  siempre (`AplicarEnvio`, compartido: fecha de recepción #853 y su registro) y, después, el aviso de pedidos de venta que se retrasan
  (#693). Respuesta `ResultadoGuardarPedidoCompraDTO` {Empresa, Pedido, Version, CabeceraCambiada, LineasNuevas, LineasCambiadas,
  LineasBorradas, LineasNoModificables, Mensaje}. Errores: 400 `PETICION_GUARDAR_PEDIDO_COMPRA_INVALIDA`, 404, 409.
- LA REGLA: `ReglaGuardarPedidoCompra.Aplicar` (pura, sobre las entidades). Tests: `GuardarPedidoCompraTests` (la parte de EF del
  controlador no tiene prueba sin BD: probarla con un pedido de prueba antes de usarla en Nesto).

### Facturas anteriores de un proveedor y propuesta (NestoAPI#931)
**`GET api/PedidosCompra/{empresa}/Proveedores/{proveedor}/FacturasAnteriores?maximo=5`** (en `PedidosCompraFacturaController`; los mismos
permisos que crear la factura, 403 a los demás; `maximo` 5 por defecto, hasta 20). Devuelve `Facturas` (de la más reciente: Factura, Fecha,
NumeroDocumentoProv, FormaPago, PlazosPago, CodigoIvaProveedor, Asiento, Pedidos, BaseImponible, Total y Lineas con cuenta/producto, texto,
IVA, delegación, forma de venta, departamento y centro de coste), `PedidosSinFacturar` (pedidos con líneas en estado −1 a 2, importes y nº
de líneas) y `Propuesta` (`ReglaPropuestaFacturaProveedor`, pura): de la ÚLTIMA factura, sus líneas de tipo 2 o 3 y su forma y plazos de
pago, `DeLaFactura`/`DeLaFacturaProveedor`/`DeFecha`, `AnterioresCoinciden` y `Diferencias` (de usted, una por factura que no lleva las
mismas cuentas, IVA, delegación, forma de venta, departamento, centro de coste o forma y plazos; el texto y los importes no cuentan). Si la
última es de mercancía, solo forma y plazos. Tests: `FacturasAnterioresProveedorTests`.

**Consultas sin medir** (no se pueden probar contra la base real desde aquí; que las mida Carlos con un proveedor con muchas facturas, p. ej.
el 1252): `RepositorioFacturasAnterioresProveedorSql.SQL_FACTURAS` (TOP N de CabFacturaCmp por Empresa + NºProveedor ordenado por fecha;
LinPedidoCmp por Empresa + NºProveedor + NºFactura solo de esas facturas; asiento de ExtractoProveedor por Empresa + Número + TipoApunte 1
+ NºDocumento) y `SQL_PEDIDOS` (CabPedidoCmp por Empresa + NºProveedor con sus líneas sin facturar). Si LinPedidoCmp no tiene índice por
NºProveedor o NºFactura, la primera puede recorrer la tabla: mirar el plan antes de usarla en Nesto.

### Pedido de compra nuevo, en blanco (Nesto#661)
**`GET api/PedidosCompra/{empresa}/Nuevo?proveedor=1252&contacto=0`** (`PedidosCompraNuevoController`, `[Authorize]` +
`[CerradoAClientesTienda]`; cualquier empleado, como el POST de siempre; `contacto` opcional = el principal): el pedido con Id 0 y sin líneas,
con los datos que pone `prdCrearPedidoCmpAuto` (contrastado con su copia): forma y plazos de pago de **CondPagoProveedores** (fuera del EDMX,
SQL parametrizado char(3)/char(10)/char(3)) en su fila de **importe mínimo 0**; IVA, periodo de facturación, días en servir, nombre y
dirección de Proveedores; primer vencimiento de **`prdCalcularFechaPrimerVtoProveedor`** (parámetro de salida); y además, como el GET de un
pedido, el pronto pago del plazo, ParametrosIva y el correo de recepción de pedidos. **No graba nada**: Nesto lo enseña en el detalle y lo
guarda por el POST de siempre (`api/PedidosCompra`, `CrearPedido`) cuando tiene al menos una línea.
- 400 sin proveedor; 404 PROVEEDOR_NO_EXISTE; 409 **PROVEEDOR_SIN_CONDICIONES_PAGO** (sin fila de importe mínimo 0: no se inventan plazos;
  el detalle no deja elegirlos a mano, así que hay que ponérselos en la ficha) y PRIMER_VENCIMIENTO_NO_CALCULADO.
- LA REGLA: `ReglaPedidoCompraNuevo` + `ServicioPedidoCompraNuevo` + `LectorPedidoCompraNuevoSql`. Tests: `PedidoCompraNuevoTests`.
- **Sin probar contra la base real**: `SQL_CONDICIONES` (nombres de columna `[NºProveedor]`, `[ImporteMínimo]`, como en el procedimiento) y
  la llamada `EXEC prdCalcularFechaPrimerVtoProveedor @p0…@p5 OUTPUT` (por posición: empresa, proveedor, contacto, fecha, plazos y la
  fecha de salida, como en `prdCrearPedidoCmpAuto`).

## Una llegada prevista nunca cae en un día que Algete no recibe (Carlos 22/12/26; Tevian → 221050)

- Caso: correo de Tevian del 22/12/26 («lo recibirá a partir de mañana») → Nesto puso el 24/12, Nochebuena, festivo de EMPRESA en
  `Festivos`: el almacén está cerrado y hasta el lunes 28 no se puede recibir. Carlos: «hay que poner esa variante en el cálculo».
- LA regla: `ReglaFechaRecepcionPorCorreo.DiaQueSeRecibe(dia, esFestivo)` (pura): sábado, domingo o festivo de Algete (los de empresa
  incluidos) → el siguiente laborable. Se aplica en los DOS puntos por los que pasa todo: `DiaDeLlegada(envio…)` (job de correos,
  asignación a mano, fechas vencidas #865) y `Calcular(envio…)` (también tras el suelo de «hoy»). Lo diga quien lo diga: la agencia,
  el proveedor o el plazo en horas.
- Lo ENTREGADO no se mueve (origen `Entregado`: es un hecho, no una previsión).
- Sin `esFestivo` (llamadas que no lo pasan), solo fines de semana. Cambia lo de antes: «24 h» recibidas un viernes daban sábado y
  ahora dan lunes (tests de `CorreosSeguimientoSinNovedadTests` actualizados).
- NO cambia: la fecha puesta A MANO (`PUT …/FechaRecepcion`) sigue aceptando un día no laborable con su aviso `SiguienteLaborable`
  (la persona sabe lo que pone), y `ReglaFechaRecepcionPorCorreo.Calcular(fila…)` de una sola fila.
- Tests: `LlegadaPrevistaEnDiaCerrado_PasaAlSiguienteLaborableDeAlgete`.

## Plazo de pago a proveedores: el indicador (#923, 23/12/26)
Épica NestoAPI#919 (Ley 3/2004 y art. 13.3 bis de la Ley General de Subvenciones: 60 días en el 90 % de las facturas). Aquí solo está el
indicador, de SOLO LECTURA: la ventana de remesas, la regla que fuerza el plazo y el KPI con su correo NO están empezados. El repo es
público: ni cifras reales ni nombres de proveedores en código, tests ni documentación.
- **`GET api/Proveedores/PlazoPago?empresa=&desde=&hasta=&detalle=&criterio=`** (`ProveedoresPlazoPagoController`): Dirección, Administración
  e Informática (403 de usted a los demás). Sin fechas, lo que va del año; sin empresa, la 1; como mucho 36 meses (400 de usted).
- **Factura** = `ExtractoProveedor` TipoApunte 1 con importe positivo. **Efectos** = TipoApunte 2 del mismo proveedor y NºDocumento.
  **Pago** = el TipoApunte 3 con el que `LiquidacionesProveedores` liquida cada efecto (tabla fuera del EDMX). Es el script de control de Carlos.
- **El periodo es el del PAGO** (decisión de Carlos del 10/12/26), no el de la factura como en el script: los dos números no coinciden.
- **Pagada** solo si lo está ENTERA, y cuenta el ÚLTIMO pago: mientras un efecto siga pendiente la factura es «Pendiente» (el script la daba
  ya por pagada). Un resto de hasta 5 céntimos es redondeo. Pagada después del periodo = pendiente a la fecha de corte.
- **Pendientes**: no entran en el porcentaje; se cuentan aparte las que ya han superado los 60 días a la fecha de corte (`hasta`, u hoy si
  el periodo no ha terminado), sean de cuando sean.
- **Días** naturales, sin horas: el 60 está en plazo y el 61 fuera. Tramos de las tardías: 61-65, 66-75, 76-90, 91-120 y >120.
- **Cuatro criterios**, cada uno igual para todas las facturas: `FacturaTodos`, `FacturaSinExtranjeros`, `AlbaranTodos` y
  `AlbaranSinExtranjeros`. Mejor = mayor porcentaje por NÚMERO sin redondear; a igualdad, el primero de esa lista (el que menos excluye).
  - Fecha de factura = `FechaProveedor`; si no la hay, la contable. Fecha de albarán = la del ÚLTIMO albarán de `LinPedidoCmp` con ese
    `NºFactura`; una factura sin albarán (gastos, servicios) se cuenta desde la factura y sale en `SinAlbaran`.
  - Extranjero = IVA «IN» o «EX» en la ficha del proveedor, SALVO el «EX» de Canarias, Ceuta o Melilla (Carlos 28/12/26: la ley se les
    aplica igual). La ficha no tiene país: código postal 35, 38, 51 o 52 de cinco cifras y NIF de forma española (`EsExtranjero`,
    `EsTerritorioEspanolSinIva`, `TieneNifEspanol`); ante la duda, extranjero. El 28/12/26 había 28 proveedores «EX» y uno canario.
- **Exclusiones**, siempre con su motivo, su número y su importe: abono, proveedor no comercial (grupos IRE, IRI, IRP e IRC), sin efectos en el
  extracto, liquidada sin un pago (abono, regularización o traspaso) y, en los criterios sin extranjeros, proveedor extranjero.
- `CumpleObjetivo` y `FaltanParaObjetivo` se calculan sin redondear (un 89,996 % se lee «90,00» y no cumple).
- Con `detalle=true`: `Facturas` (la lista entera con el criterio elegido, también las excluidas) y `Proveedores` (tardías, media de días y
  `EurosPorDiaDeMas` = Σ importe × días por encima de 60; entre 365 es la tesorería media anual que costaría).
- **Avisos**: documentos repetidos del mismo proveedor (sus pagos no se pueden separar) y desde qué fecha se han leído las facturas (36 meses
  antes del periodo).
- Código en `Infraestructure/PedidosCompra/PlazoLegalPago`: `ReglaPlazoPagoProveedores` (pura), `LectorPlazoPagoProveedoresSql` (una consulta,
  NOLOCK) y `ServicioPlazoPagoProveedores`. Tests en `PlazoPagoProveedoresTests`, con la consulta contra LocalDB.
- **SIN MEDIR** contra la base real: está en la medición nocturna («am»).
- **Abierto**: si con confirming cuenta el día en que se contabiliza la remesa o el del cobro del proveedor, y si se pueden excluir los
  extranjeros. Con varios albaranes cuenta el ÚLTIMO (decidido por Carlos el 28/12/26). Falta la simulación «si las de menos de X € fueran a 60 días» que pide la issue.

## Guardar un pedido de compra ya no borra la imputación de las líneas (29/12/26)

Encontrado al hacer Nesto#663. `GET api/PedidosCompra?empresa=&pedido=` no devolvía `Delegacion`, `FormaVenta`, `Departamento` ni `CentroCoste`
de las líneas, y `PUT …/Cambios` (#932) sí los compara y los escribe: quien guardaba con lo que le dio el GET (Nesto desde el 18/12/26), aunque
solo cambiara un comentario, dejaba las líneas sin albarán en ALG/VAR, sin departamento ni centro de coste.

- El GET devuelve los cuatro (con Trim).
- `ReglaGuardarPedidoCompra.ConservarImputacionQueNoViene`: en una línea que ya existe, el dato que NO viene (null) se queda como está; cadena
  vacía quita el departamento o el centro de coste (se guardan a null); delegación y forma de venta vacías se conservan. Así un cliente que no los conoce (Nesto 1.10.86) deja de borrarlos en cuanto se publica la API.
- Daño real: sin demostrar. No hay rastro del valor anterior; en las líneas modificadas desde el 18/12 no se ve ninguna claramente vaciada.
- Tests: `GuardarPedidoCompraTests` (`Regresion_ImputacionQueNoViene_NoSeBorraAlGuardar`, `ImputacionQueVieneVacia_SiSeQuita_YLaQueVieneSeGuarda`).

## Factura de proveedor pagada por banco o liquidada con un pago ya contabilizado (NestoAPI#939, 29/12/26)

Al crear la factura se puede dejar además **pagada por banco** o **liquidada** con un movimiento que ya está en el extracto del proveedor, en el
mismo paso, todo o nada y con ensayo. Campos opcionales; sin ellos todo va igual que antes.

- **Dónde**: `POST api/PedidosCompra/CrearAlbaranYFactura` (`CreadorFacturaCompra`) y `POST api/PedidosCompra/{empresa}/{pedido}/Factura`
  (`ServicioFacturaPedidoCompra`). En las facturas de Meta NO se exponen: quedan pendientes a propósito y las paga el cuadre de banco.
- **Petición**: `Banco` (Bancos.Número) + `FechaApunte`, o `LiquidarConOrden` (nº de orden de ExtractoProveedor). Las dos a la vez, una a medias
  o junto con `CrearPago` = 400 `PAGO_FACTURA_COMPRA_INVALIDO`.
- **Ensayo**: `Previsualizacion.Pago` (`PagoFacturaCompraDTO`: asiento del pago, o lo que se liquida y lo que queda pendiente en cada lado) y sus
  avisos. De verdad: `Pago` en la respuesta, con `AsientoPago` si es por banco.
- **Bloquea** (en el ensayo, aviso con `Bloquea`; de verdad, 409 `PAGO_FACTURA_COMPRA_NO_POSIBLE`, o `FACTURA_COMPRA_NO_CONTABILIZABLE` si se ve
  antes de facturar por `…/Factura`): banco que no existe, sin cuenta contable o con la cuenta anulada o fuera del plan; movimiento que no existe
  en la empresa de la factura, de otro proveedor, sin pendiente, del mismo signo, con un estado que bloquea la liquidación o de tipo distinto de
  2 y 3; factura sin importe.
- **Pago que no coincide** (decidido aquí): se liquida hasta donde llegue y se dice, sin bloquear. Menor (`PAGO_MENOR_QUE_FACTURA`): la factura
  conserva la diferencia; mayor (`PAGO_MAYOR_QUE_FACTURA`): la conserva el movimiento. Con varios vencimientos, por fecha.
- **Por banco con varios vencimientos**: un solo apunte por el total (así cuadra con el del banco), que liquida el primero con `Liquidado`; lo
  demás, con `prdLiquidarProv`.
- **Ya registrada**: si se pide pago y la factura ya existe, 409 `FACTURA_YA_REGISTRADA` en vez de `YaExistia`: devolver éxito haría creer que se
  ha pagado.
- **Todo o nada**: pedido, albarán, factura, pago y liquidación van en la misma transacción. `ServicioPagoFacturaCompra.Aplicar` vuelve a leer el
  movimiento con UPDLOCK y comprueba dentro que los pendientes han quedado como se esperaba; si no, lanza y no queda nada.
- **`prdLiquidarProv`**: único sitio, `ProcedimientoLiquidarProveedor`. Devuelve 0 si va bien y −1 si no, y varios rechazos (mismo signo, estado
  bloqueado) van con severidad 1 y no llegan como excepción: se comprueban antes, se mira el valor devuelto y se comprueba el pendiente después.
  Con tipos 0 y 1 contabiliza un asiento `_LIQ` sin usuario: por eso no se admiten.
- **`ReglaApuntePagoProveedor`** (Infraestructure/Contabilidad, pura): EL apunte de un pago a proveedor, igual campo a campo que
  `ReglaPagoProveedor.CrearLineaPago` de Nesto (diario `_ConcBanco`, transferencia, «N/Pago S/Fra.…»), con test de paridad contra una
  transcripción. El cuadre de banco pasará a usarla en otra issue. `PedidosCompraService.CrearPagoFactura` (`CrearPago`) sigue aparte.
- **No se sabe en el ensayo** si la fecha del apunte está abierta para `prdContabilizar`; si no lo está, no se crea nada. `prdContabilizar`
  contabiliza todo lo que haya en `_ConcBanco`, igual que en el cuadre.
- **SIN MEDIR**: `RepositorioPagoFacturaCompraSql.SQL_BANCO`, `SQL_MOVIMIENTO` y `SQL_DE_LA_FACTURA` (en la medición nocturna, «ap»).
- **Tests**: `PagoFacturaCompraTests` y `PagoFacturaCompraLocalDbTests` (LocalDB con el `prdLiquidarProv` de producción; crear albarán, crear
  factura y contabilizar son dobles, así que lo que hagan los de verdad por dentro no está probado).

## Movimientos pendientes del extracto de un proveedor (Nesto#668 y NestoAPI#939, 29/12/26)

`GET api/ExtractoProveedores/Pendientes?proveedor=&empresa=`: los movimientos de ExtractoProveedor con importe pendiente, por fecha y nº de orden
(`[]` si no hay; sin proveedor, 400). Lo consume la ventana de extracto de proveedor de Nesto, también para elegir el movimiento con el que se
liquida una factura.

- Sin `empresa`, los de la 1 y la 3 (`EmpresasDeLaDeuda.SQL_LISTA`); con ella, solo los de esa.
- `Id` es el nº de orden: el `LiquidarConOrden` de la sección anterior. `prdLiquidarProv` recibe UNA empresa, así que el movimiento tiene que ser
  de la empresa de la factura; quien elija para liquidar debe pedir la lista con `empresa`.
- La ruta es propia (atributo): «Pendientes» no entra como `{id}`; hay un test con el enrutado de verdad.
- `MovimientoPendienteProveedorDTO` lleva los nombres que lee Nesto (`MovimientoExtractoProveedor`): no cambiarlos.
- Una consulta con NOLOCK (`LectorPendientesProveedorSql`), **SIN MEDIR** (en la medición nocturna, «ao»).

## Leer la factura de un PDF suelto (NestoAPI#935, épica Nesto#660, 29/12/26)

`POST api/FacturasProveedor/Leer`, multipart con UN PDF en el campo «fichero» (10 MB). Devuelve la propuesta para la ventana «Factura de proveedor» de Nesto. **Solo lectura: no guarda el PDF** (se guarda al contabilizar, NestoAPI#934). Compras, Administración, Dirección e Informática (403 al resto); 400 de usted si no llega exactamente un PDF; 200 siempre que haya uno, aunque no se lea nada.

- **El mismo lector que el buzón**: `ServicioLeerFacturaPdf` llama a `ReglaFacturaCorreo.DecidirAdjunto` con un «correo» sin remitente ni asunto recibido ahora (así la fecha no puede ser futura) y con las mismas consultas (`RepositorioFacturasCorreoSombraSql.LeerDatos`: ninguna nueva). Lo que se mejore del lector mejora los dos.
- `Estado`: «Leida», «NoEsFactura» (albarán, presupuesto…) o «SinLeer» (escaneada, protegida). Solo «Leida» trae datos. `Mensaje` = lo que hay que decir al usuario.
- **Lo seguro que es cada dato**: `Proveedor`, `NumeroFactura`, `Fecha` y `Total` son `{ Valor, Seguridad, Motivo }` con «Seguro», «Dudoso» o «NoLeido» (`ReglaPropuestaFacturaPdf`). Proveedor seguro = su NIF en el PDF, y solo el suyo; número dudoso si parece un año, un teléfono, un código postal, uno de nuestros pedidos o tiene menos de 4 cifras; fecha dudosa si el PDF no dice que sea la de la factura; total dudoso si base + IVA no lo da o si no se leen base e IVA para contrastarlo.
- `ImportesPorTipoIva` (0,21 = 21 %): vacía si el reparto no está claro. Un abono, en negativo.
- `FacturaRegistrada`/`EmpresaFacturaRegistrada`; `PedidoCompra` con `PedidoCuadra` (pendiente de facturar y el total cuadra) o `PedidosCandidatos`; `YaGuardado` = ese PDF ya está entre los documentos (en el buzón eso sería «YaEsta»; aquí se propone igual, porque puede estar guardado y sin contabilizar).
- Aditivo en `ReglaFacturaCorreo` (no cambia lo que decide el buzón): `FacturaCorreoLeida.ImportesPorTipo` y `OrigenFecha`, `PropuestaFacturaCorreo.PedidoCuadra` y `Leida`, `RazonNumeroNoFiable`.
- Límites: sin remitente, un proveedor que no pone su NIF (o cuyo NIF no está en su ficha) no se reconoce; las facturas escaneadas no se leen (no hay OCR).

## El PDF de la factura, unido a la factura de compra y a su asiento (NestoAPI#934, épica Nesto#660, 29/12/26)

`Infraestructure/PedidosCompra/DocumentosFacturaCompra.cs`. Siempre DESPUÉS de confirmar la factura: **la factura no se deshace nunca por el
documento**. No hay cola de pendientes: se dice que falta y se vuelve a intentar.

1. **Lo que ya estaba guardado** (el buzón de Compras, alguien a mano): al crear la factura (`CrearAlbaranYFactura`, `…/{pedido}/Factura` y las de
   Meta) se rellenan `FacturaCmp`, `Asiento` y `Pedido` de los documentos vivos con ese proveedor y número y sin factura
   (`RepositorioDocumentosFacturaCompraSql.EnlazarTrasFacturar`). Los albaranes no. Nunca lanza: a ELMAH «[Documentos de proveedor]». 10 s como mucho.
2. **El PDF que se tiene delante**: `POST api/PedidosCompra/{empresa}/Facturas/{factura}/Documentos`, multipart con UN PDF en «fichero». `factura` =
   `CrearFacturaCmpResponse.Factura`. El proveedor, su número, el asiento y el pedido (si es uno) los pone la API de la factura, no quien llama.
   201 guardado; 200 si el mismo PDF ya estaba (por la huella) sin factura o con esta: se enlaza y queda rastro en Modificaciones, no se repite.
   400 sin PDF, 403 quien no puede subir documentos, 404 si no existe la factura, 503 `{ Codigo, Mensaje }` sin tabla, script o blob. Repetirlo es inocuo.
3. **Encontrarlo**: `GET api/PedidosCompra/{empresa}/Facturas/{factura}/Documentos` y `GET api/PedidosCompra/{empresa}/Asientos/{asiento}/Documentos`:
   los que ve cada uno por su ámbito. Se descargan por `api/Proveedores/{empresa}/{proveedor}/Documentos/{id}`, como siempre.

El ámbito del documento nuevo es el de quien lo sube (`ReglaAmbitoDocumento.PorDefecto`). Mismo `sp_getapplock` por huella que el job del buzón.
Hace falta `Scripts/DocumentosProveedor_Blob.sql` (sin él: 503 en los tres y nada en el 1). SQL probado en LocalDB; **SIN MEDIR** contra la base real:
`SQL_FACTURA`, `SQL_POR_FACTURA`, `SQL_POR_ASIENTO` (estas dos sin índice por FacturaCmp ni Asiento: recorren los documentos de la empresa),
`SQL_POR_HUELLA`, `SQL_ENLAZAR` y `SQL_PONER_ENLACE`. Las lecturas están en la medición nocturna («aq»).

## Quién ve la ventana «Factura de proveedor» de Nesto (Nesto#660, 29/12/26)

`GET api/FacturasProveedor/PuedeUsar` → bool: solo quien tenga su fila PROPIA de `Compras.UsarFacturaProveedor` = «1» (de momento, Carlos;
`Scripts/Nesto660_FacturaProveedor_Permiso.sql`, sin lanzar). Mismo núcleo que el Diario: `Infraestructure/Seguridad/PermisoPorFilaPropia`. Solo decide
quién VE la ventana: `CrearAlbaranYFactura`, `…/Nuevo`, `FacturasAnteriores`, `FacturasProveedor/Leer` y los documentos siguen con sus permisos.

## Pedido en blanco con el vencimiento contado desde la fecha de la factura (Nesto#660, 29/12/26)

`GET api/PedidosCompra/{empresa}/Nuevo?proveedor=&contacto=&fecha=2026-12-01`: `fecha` es opcional y aditiva. La ventana «Factura de proveedor»
manda la de la factura: sin ella el primer vencimiento se cuenta desde hoy, y una factura de hace un mes vencería un mes tarde. Sin `fecha`, como siempre.
