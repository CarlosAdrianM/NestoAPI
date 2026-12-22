# Fechas de entrega del pedido

Documentación de NestoAPI para Claude, por temas (el índice está en `CLAUDE.md`). Motor #606 de cara al cliente: promesa en riesgo, correo del pedido, dónde está lo que falta.
Lo nuevo de este tema se apunta aquí, en su sección o en una nueva; en `CLAUDE.md` solo se toca su línea del índice.

### «Dónde está lo que falta» (pedido 930942, 19/11/26)
- `GET api/PedidosVenta/{empresa}/{pedido}/DondeEstaLoQueFalta` (`DondeEstaLoQueFaltaController`, aparte de PedidosVentaController; `[Authorize]`, el
  cliente de la tienda con claim «cliente» → 403; 404 sin pedido). Por cada producto NO listo en Algete (la regla de la promesa en riesgo: todo lo
  que no es Picking ni Algete) su frase y datos (`DondeEstaLoQueFaltaDTO` → `Productos[].Texto/Situaciones[]`). Sale del motor #606
  (`CalcularPedido`, una sola verdad) y, para lo EnCamino, del seguimiento #772 por TANDA (`ServicioSeguimientoReposiciones.SeguimientosTanda`:
  cabeceras, bultos y movimientos en tres consultas para todos los traspasos; sin las cargas antiguas de las paradas). Si el seguimiento falla:
  ELMAH y la frase sin el detalle del repartidor. Todo en Algete: lista vacía y `Mensaje` con el picking. Textos puros en
  `ReglasDondeEstaLoQueFalta` («… (1 ud.): viene en la reposición 81463 de Alcobendas, recogida por Miguel el miércoles 18/11 a las 12:53; pendiente
  de recibir en Algete.»). Nesto: sección plegable en el detalle del pedido y «Dónde está» en «Pedidos con la fecha en riesgo».

### Correo de un pedido ya servido: estado de cada línea y sin bloque de entrega (pedido 929421, Carlos 27/11/26)
- Caso: se borra la única línea pendiente (el proveedor no la iba a mandar) y todo lo demás está facturado; el «Modificación Pedido» pintaba las
  líneas como las de un pedido cualquiera y llevaba «Modo de entrega… Fecha de entrega: 28/10/2026 ⚠ Cambia la fecha de entrega a la agencia.
  Antes: miércoles 28/10/2026 → Ahora: sin fecha» («sobra entero, no hay nada pendiente de entregar»). LA REGLA (pura):
  `ReglaEstadoLineasCorreo` (`Infraestructure/PedidosVenta/`), aplicada en el generador común `GestorPresupuestos.GenerarTablaHTML` (el mismo
  del pedido nuevo, presupuesto y modificación; autorizaciones y pedidos de la app de clientes van por el POST, UnirPedidos y la ampliación
  «PedidoNuevo» por el PUT/POST: no hay otro correo con este generador).
- Servida = estado −2 (nota de entrega procesada), 2 (albarán) o 4 (factura); lo demás (−3, −1, 1 y el 0 de un DTO sin estado) es pendiente.
  «Queda algo por entregar» se mira en las líneas de PRODUCTO con cantidad (los portes o una cuenta contable no son mercancía; si el pedido no
  tiene ninguna de producto, todas las que tienen cantidad). Un presupuesto (−3) cuenta como por entregar: su correo no cambia.
- Marca bajo el texto de la línea (celda de la descripción, `<small>` gris; el color de la fila NO cambia, sigue siendo el de la sección de abajo):
  «Entregada: albarán 732939 del 28/10/2026», «Entregada (nota de entrega)», «Facturada: factura NV26/012345 del 28/10/2026». Lo pendiente,
  sin marca, salvo en un pedido a medias: «Pendiente de entregar» (o «… (ya facturada)», #542), con el color de su fila.
- Sin nada por entregar: frase arriba, bajo los avisos (`GenerarHtmlTodoServido`: «Este pedido ya está entregado y facturado; el cambio no afecta
  a ninguna entrega.», o «ya está entregado», o «entregado y facturado en parte»), y `GenerarHtmlBloqueEntrega` no pinta modo de entrega ni de
  facturación, «Fecha de entrega» ni la fecha de entrega a la agencia (ni su «⚠ Cambia la fecha»): solo el «Retorno: …» si hay un envío
  pendiente o en curso (es del envío, no de la entrega). A medias: primero «Parte del pedido ya está entregada. Lo que sigue (modo de entrega y
  fechas) es solo para lo que queda por entregar: N líneas marcadas «Pendiente de entregar».», y la fecha común y la columna F. Entrega salen
  solo de lo pendiente (`LineasParaFechas`). Sin nada servido, el correo es idéntico al de antes (test).
- El estado sale de la BD, no del DTO: el PUT, justo antes del correo, copia a cada línea (por Nº de orden) estado, albarán, factura y sus
  fechas (`CopiarSituacionGuardada` → `LineaPedidoVentaDTO.SituacionGuardada`, JsonIgnore; el DTO no se toca). Las servidas que no vienen
  en el PUT (la plantilla no las carga) siguen sin salir en el correo, como antes.
- El «cambio de fecha» no dispara nada fuera del correo en este caso: `ServicioFechaEntregaAgencia.CalcularPedidoParaCorreo` solo anota para la
  promesa en riesgo los productos de líneas −1/1 (`AnotarPedidoGrabado`; sin ninguna, nada), los candidatos de la promesa en riesgo
  (`RepositorioPromesaRiesgo.SQL_CANDIDATOS`) exigen líneas −1/1, `AdelantarPrometida` no toca la prometida sin fecha nueva y el cambio de fecha
  en la agencia del PUT (#722) solo sale de líneas con picking aplazadas.

### Color de las líneas del correo del pedido: el mismo motor que el pie (pedido 925901, 18/11/26)
- El correo pintaba cada línea con `GestorStocks.ColorStock` (stock − TODOS los pendientes) y el pie con el motor #606: un pedido a 31/12/2099
  ponía en rojo una línea que el pie daba «con stock en Algete». LA REGLA (pura): `ReglaColorLineaCorreo` (`Infraestructure/PedidosVenta/`): de
  las partidas del producto en `FechaEntregaAgencia.Desglose`, la PEOR: Picking/Algete → verde; Kit/Montaje sin componente que falte → rosa (no
  cuenta como «tiene que venir»: ni reserva ni parte el pedido); Tienda/EnCamino (o pack que espera un componente de tienda) → rosa «tiene que
  venir»; Proveedor/SinStock (o pack que espera eso) → rojo. `GestorPresupuestos.StockDeLinea` + `ResumenStock`: de ahí salen `faltaStockDeAlgo`
  (#507, «¡¡¡ ATENCIÓN !!!») y `tieneQueVenirAlgunProducto`. Reservas a tiendas y su copia (`CalcularReservasDesdeMotor`, `ObtenerAlmacenesConReservas`):
  lo que el motor trae de cada tienda (Tienda + Unidades).
- Respaldo `ColorStock` (como siempre) para lo que el motor no calcula: presupuestos, líneas que no son de Algete, servidas (≥ 2) o sin cantidad,
  producto que no está en el desglose, origen desconocido, o el motor falló (FechaEntregaAgencia null). El «antes» del «✓ LIBERAR» y su copia a
  tiendas siguen con la cuenta de siempre (no hay motor del pedido anterior). Sugeridor de modo de servicio y portes no cambian.

### Pie del correo: cuando manda la fecha de entrega del pedido (pedido 931105, 19/11/26)
- Si la fecha que se da es posterior a la que daría la mercancía SOLO por la fecha de entrega de las líneas, el motor lo dice: el mismo cálculo con las
  fechas de las líneas a «hoy» (en memoria, se restauran) sale antes → `ResultadoFechaEntregaAgencia.NoAntesDeFechaEntrega` / `FechaEntregaAgenciaDTO.NoAntesDeFechaEntrega`
  y la frase única `TextosCertezaFechaEntrega.FechaEntregaDelPedido` («No sale antes del jueves 26/11/2026, que es la fecha de entrega del pedido.») en el
  Motivo, en el pie del correo y en el Mensaje de «Dónde está lo que falta». Ninguna fecha cambia. La promesa en riesgo no la usa.

### Promesa en riesgo: frase corta, causa original y buena noticia (NestoAPI#693, Carlos 18/11/26)
- `TextosPromesaRiesgo.Motivo` (campana, pantalla de Nesto, que pinta `Motivo` tal cual, y correo): QUÉ FALTA, CUÁNDO LLEGA y CUÁNDO SALE, nada
  de lo que está en Algete. Agrupa misma causa y fecha («Faltan 45949 JABON CARBON ACTIVO y 5 productos más (50 uds.): llegan hoy del proveedor.
  Sale el jueves 19/11 (aproximado). Va todo junto.»); nombre a 30 letras por palabra; fechas SIEMPRE «el jueves 19/11» (nunca «hoy» ni
  «mañana»: la frase se guarda y se lee días después; año solo si es otro);
  certeza en una palabra (`TextosCertezaFechaEntrega.CalificativoCorto`: Segura y CasiSegura → seguro, Aproximada, Orientativa). Ya no lleva la
  causa del evento («Reina mandó 1 de 3…»: queda en `Evento`) ni «todo está listo en Algete, pero no salió…».
- Regla (`EvaluadorPromesaRiesgo.MereceAviso`): se avisa en el acto lo que tiene culpables (no listo en Algete) o fecha de entrega posterior.
  Registrado y ya sin culpables → `YaLlego`: «Faltaba X; llegó el martes 17/11. Sale el martes 17/11.», se resuelve con «Ha llegado lo que
  faltaba», campana UNA vez solo si se avisó la mala, y en el correo resumen en una línea solo si la mala salió en un correo (`LeerYaSalenSinCorreo`, 7 días).
- Todo en Algete y va tarde (sin registrar, o tras la buena noticia) → fila «en observación» (`EnObservacion` = 1, `TodoListoDesde`): sin
  aviso, fuera del listado y del correo; sigue siendo candidato. Si sale, se resuelve sin ruido. Si termina entero el primer día laborable de
  Algete posterior (`ObservacionVencida`, fines de semana y festivos) y sigue sin salir → `SigueSinSalir`: pasa a aviso normal («Está todo en
  Algete desde el lunes 16/11 y sigue sin salir. Es de prepago: compruebe que está pagado. Revise el pedido.»; causas baratas: prepago PRE,
  retenido por falta #858, fecha de entrega posterior, ruta propia; si no, «Revise el pedido (retenido, pendiente de prepago, fecha de
  entrega…).»). Una vez: que su fecha se corra un día cada día no es «empeorar»; si aparece un culpable, riesgo normal.
- Columnas opcionales `CausaOriginal` (JSON de lo que faltaba; se suma, nunca se pierde), `TodoListoDesde` y `EnObservacion`
  (`Scripts/PromesaRiesgo_CausaOriginal.sql`; la API las usa solo si están las tres; caché + ELMAH una vez). Sin ellas: textos nuevos, buena
  noticia «Ya está todo en Algete: sale en el próximo picking.» y sin aviso de los que lo tienen todo en Algete (como antes).
- **Lo que ya viene de camino va antes que lo libre de las tiendas (pedido 930942, 19/11/26)**: el repartidor del motor #606 daba lo que
  falta a lo LIBRE de una tienda antes que a la reposición ya terminada que viene a Algete (Alcobendas mandó la unidad en la 81463 y el aviso
  dijo «tiene que venir de Reina… lunes 23/11»). Ahora `RepartidorStockFechaEntregaAgencia.TomarEnCaminoAAlgete` (puro) coge primero lo de
  camino (`DatosSombraModoServicio.EnCaminoAAlgete`, `SQL_EN_CAMINO_A_ALGETE`: PreExtrProducto neto por empresa+traspaso+producto > 0 con la
  entrada en ALG y la tienda de su Delegación), descontando lo que ya deben en Algete los demás pedidos (la reposición más antigua es suya).
  La partida `EnCamino` lleva `TraspasoEnCamino`/`TiendaEnCamino` (NO `Tienda`: no se reserva nada en ella) y los textos dicen «viene de
  camino en la reposición 81463 de Alcobendas» (`CalculadoraFechaEntregaAgencia.DeCamino`). Correo resumen: solo va lo recalculado sin
  error en `RevisarAntesDelCorreo` (`PedidosRevisados`) o lo detectado después de empezar (`ReglaCorreoPromesaRiesgo.PuedeIr`); lo demás
  espera al siguiente correo, nunca sale el porqué de hace horas.

### Promesa en riesgo: esperar a la reposición (NestoAPI#693, Carlos 01/12/26)
- Caso: del 19/11 al 01/12, 110 avisos por la campana, 42 resueltos solos en menos de 4 h y 54 con «Vuelve a cumplir la fecha prometida».
  Pedido 932144 (prometido el miércoles 02/12), martes 01/12 a las 09:14: «Faltan 2 productos: 37569 viene de Alcobendas (miércoles 02/12) y
  37582 viene de Reina (miércoles 02/12). Sale el jueves 03/12 (seguro). Va todo junto.» → campana; a las 11:15 se resolvió solo. Pedido
  932183, igual, resuelto a las 11:29 al contabilizarse la reposición 81742. Nadie tenía que hacer nada.
- LA REGLA (pura, `ReglaEsperarReposicion.SoloFaltaLaReposicion`, en `EvaluadorPromesaRiesgo.cs`): el pedido va tarde, tiene fecha nueva, no
  lo retiene su fecha de entrega ni lo pendiente del cliente (modo 6), y TODOS los culpables (`TextosPromesaRiesgo.Culpables`) son, con
  certeza Segura o CasiSegura (nunca Aproximada ni Orientativa) y con `PuedeSalirEl`: `Tienda` cuya reposición llega a Algete
  (`LlegaAAlgete`, la PRÓXIMA del calendario #867 que ya elige el motor) HOY o el siguiente laborable de Algete (fines de semana y festivos);
  `EnCamino` (ya viene en una reposición terminada); o un pack `Montaje` que solo espera un componente de una de esas dos. Ejemplo: martes
  01/12 → límite miércoles 02/12: «viene de Alcobendas (miércoles 02/12)» calla; «viene de Reina (jueves 03/12)» avisa. Viernes → vale la del
  lunes (o la del martes con el lunes festivo). Falta algo del proveedor, sin stock, sin fecha o sin calendario → se avisa en el acto.
- Se reutiliza la observación de «todo en Algete» (`EnObservacion` = 1, fuera del listado de Nesto, del correo resumen y de la revisión de
  antes del correo), pero SIN `TodoListoDesde`: eso distingue «espera la reposición» (`EvaluadorPromesaRiesgo.EsperaReposicion`) de la
  observación de siempre. Acción `EsperarReposicion`: inserta la fila con la frase de siempre (`Motivo`), la fecha nueva y la causa original
  (lo que falta), sin campana (`ResultadoPromesaRiesgo.EsperandoReposicion`).
- Al recalcular (los EVENTOS que ya recalculan: reposición terminada o contabilizada, pedido grabado, movimientos; la revisión de antes del
  correo no la ve; y la pasada nocturna; sin temporizadores): cumple → se resuelve sin ruido (ni buena noticia ni campana, no cuenta en
  `Resueltos`); todo en Algete pero sigue tarde → «Llegó la reposición que se esperaba» y pasa a la observación de siempre (la que avisa si
  vence el día laborable); sigue solo esperando la reposición y sin empeorar → `Actualizar` en silencio; si no
  (`EmpeoraLoEsperado`: fecha posterior a la observada o sin fecha, un producto que no faltaba al empezar a esperar; o ya no es solo la
  reposición: mandaron menos y lo que queda viene más tarde, del proveedor…; o el interruptor apagado) → se resuelve con «Fin de la espera a
  la reposición: no basta con ella» y se registra y avisa como un riesgo normal, con el texto de siempre. «Debería haber llegado» sale solo:
  si la reposición no sale, el motor pasa a la del siguiente día y la fecha se corre → empeora (en el siguiente evento o, como tarde, en la
  pasada nocturna).
- Lo que ya se había avisado no cambia (las filas avisadas siguen como hasta ahora). La observación de «todo en Algete» a la que le aparece
  un culpable sigue avisando en el acto, como antes.
- Interruptor: `Pedidos:AvisoPromesaRiesgo:EsperarReposicion` del Web.config (`InterruptorAvisoPromesaRiesgo.EsperarReposicion`). Sin clave,
  ENCENDIDO; «No», «Apagado», «False» o «0» → como antes (las filas que esperaban avisan en su siguiente recálculo). Ojo: el Web.config del
  servidor se pisa al publicar (vuelve a encendido). Sin las columnas de `Scripts/PromesaRiesgo_CausaOriginal.sql`, como antes.
- Tests: `PromesaRiesgoEsperarReposicionTests` (los dos ejemplos, mandan menos, proveedor, orientativa, empeora, interruptor).

### Promesa en riesgo: solo es culpable lo que retiene la salida (pedido 932041, Carlos 03/12/26)
- Caso: pedido 932041 (cliente 24236, «Tras reponer de tiendas», el modo por defecto; prometido el jueves 03/12). Fila 381, pasada nocturna del
  03/12 a las 05:40, fecha nueva viernes 04/12: «Faltan 2 productos: 38409 viene de camino en la reposición 81764 de Reina (viernes 04/12) y 42276
  del proveedor (lunes 21/12). Sin fecha segura (orientativo: martes 22/12).» → correo de las 9:00; a las 9:05 se lee la caja de la 81764 y a las
  9:06 «Vuelve a cumplir la fecha prometida»; a las 9:16 picking con todo menos 11 del 42276. Carlos: «¿por qué sale en este listado?».
- CAUSA: el motor da en los modos que no van todo junto la fecha de la PRIMERA entrega (`FechaEntregaAgencia` con `Aplica` = «Primera»); en el
  modo 3 esa entrega espera a lo de las tiendas (el 38409), no al proveedor: el 42276 que falta saldría después en otra entrega. Pero
  `TextosPromesaRiesgo.Culpables` tomaba TODO lo que sale después de la prometida, así que el 42276 era culpable y `ReglaEsperarReposicion`
  veía «falta algo del proveedor → se avisa en el acto»; y la frase mezclaba «Ahora: viernes 04/12» con «Sin fecha segura (orientativo: 22/12)».
- LA REGLA (pura, `TextosPromesaRiesgo.RetieneLaSalida`): con `Aplica` = «Completa» («Todo junto» y modo 6) o sin fecha en el pedido, todo retiene
  (como siempre). En el resto, retiene la salida lo que puede salir ese día o antes (lo que el motor esperó para sacarla); lo que sale después o sin
  fecha va en otra entrega y NO es culpable (`TextosPromesaRiesgo.VanAparte`). Afecta a todo lo que usa `Culpables`: `MereceAviso`,
  `SoloFaltaLaReposicion`, `EmpeoraLoEsperado`, la causa original (`Faltas`) y la frase.
- Frase: lo que va aparte, al final y en una frase propia, sin fecha de salida del pedido: «Falta 38409 (1 ud.): viene de camino en la reposición
  81764 de Reina. Sale el viernes 04/12 (seguro). Va aparte, más tarde, y no retrasa el pedido: 42276 (12 uds.) del proveedor (lunes 21/12).»
  El 932041 de las 05:40 ya no avisa ni va al correo: solo faltaba la reposición, espera en silencio y a las 9:06 se resuelve sin ruido. El del
  día antes (fila 365, miércoles 02/12 a las 09:14, el 38409 aún en Reina con su reposición el viernes y fecha 09/12) SÍ avisa, pero solo por el
  38409 (la de Reina llegaba pasado mañana, no «la siguiente»).
- «Todo junto» no cambia. Hora del correo resumen: la de la mañana pasó de las 9:00 a las 10:00 ese mismo día (ver «Correo resumen de la
  mañana a las 10:00» aquí abajo).
- De paso: lo que viene «de camino» (`ORIGEN_EN_CAMINO`) se daba SIEMPRE por llegado el laborable siguiente a HOY, sin mirar cuándo se terminó
  la reposición ni el calendario: la 81764, terminada el 02/12, daba el jueves 03/12 ese día y el viernes 04/12 en la pasada nocturna del 03/12
  (llegó el 03/12 a las 9:05). Corregido el mismo día: ver «Reposiciones de camino: la terminada antes de hoy llega hoy» aquí abajo.
- Tests: `PromesaRiesgoRetieneLaSalidaTests` (con el motor de verdad: los dos días del 932041, todo junto con lo mismo, retenedor del proveedor,
  solo la reposición de hoy, sin fecha, y el servicio de la pasada a la lectura de la caja).

### Reposiciones de camino: la terminada antes de hoy llega hoy (pedido 932041, Carlos 03/12/26)
- Caso: Bellsur, 932041. La 81764 de Reina se terminó el miércoles 02/12; la pasada del jueves 03/12 a las 05:40 dio «viernes 04/12» y el correo
  de las 9:00 lo dijo; la caja se leyó a las 9:05. Lo de camino iba SIEMPRE al laborable siguiente a hoy, así que se corría un día cada noche
  hasta que alguien leía la caja. Carlos: «Sí, corregir».
- LA REGLA (pura, `ReglaReposicionDeCamino.SaleEl`, `Infraestructure/PedidosVenta/ReglaReposicionDeCamino.cs`; la usa
  `CalculadoraFechaEntregaAgencia.SaleDeCamino` para cada reposición de `EnCaminoReposiciones`):
  - Terminada HOY o sin fecha de terminación: como siempre (el laborable siguiente a hoy).
  - Terminada ANTES de hoy: llega el día de llegada (hoy si es laborable en Algete; si no, el siguiente laborable) con el PRIMER viaje de su
    ruta (tienda → ALG, misma empresa) que tenga ese día el calendario (`CalculadoraFechaReposicion.CortesQueLleganElDia`: excepciones #867,
    días sin furgoneta #841). Si llega ANTES de la hora de corte del picking, sale ese día (como cualquier entrada de hoy).
  - Sin viaje de esa ruta ese día, sin tienda conocida, o llegada a la hora de corte o después: como siempre. La regla solo ADELANTA, nunca da
    una fecha posterior a la de antes (el sábado sigue dando el lunes).
  - Más de `LABORABLES_MAXIMOS_DE_CAMINO` = 3 laborables de Algete de camino (desde el día siguiente a la terminación hasta el de llegada,
    ambos incluidos: terminada el viernes y hoy lunes = 1) sin leerse: NO se da por llegada hoy. Hoy el motor, en ese caso, daba (y sigue
    dando) el laborable siguiente a hoy, cada día uno más. Se deja así a propósito: ese corrimiento es lo que hace que la promesa en riesgo
    «empeore» y avise (`EmpeoraLoEsperado`); dar «hoy» cada mañana la dejaría esperando en silencio con una caja perdida.
  - Pasado el corte, la línea ya no entra en el picking de hoy (su `Elegible` es mañana), así que «llega hoy» no adelanta nada de más.
- Dato nuevo: `ReposicionEnCaminoAlgete.Terminada` = `MAX(PreExtrProducto.Fecha)` de la entrada en Algete (`SQL_EN_CAMINO_A_ALGETE`, misma
  consulta; la Fecha la pone Terminar en `SQL_ASIGNAR_TRASPASO` y Nesto viejo). Lo de camino sin reposición conocida, como siempre.
- Afecta a todo lo que sale del motor: correo del pedido, promesa en riesgo (el 932041 de las 05:40 ya daba el jueves), «Dónde está lo que falta».
- Tests: `ReglaReposicionDeCaminoTests` (Bellsur, hoy, sin fecha, después del corte, sin viaje, fin de semana, puente del 07-08/12, 3 y 4
  laborables, y el motor de verdad). Supuesto sin comprobar: el viaje de Reina del jueves llega antes de las 11:00.
- La hora de llegada que usa ya no es la fija del calendario: es la (b) aprendida de las lecturas (ver la sección siguiente).
- La puntual de un día sin viaje llega hoy (sugerencia 1760, Carlos 22/12/26): ver la sección del mismo nombre aquí abajo.

### La puntual de un día sin viaje llega hoy (sugerencia 1760, Carlos 22/12/26)
- Carlos: «en cuanto Reina o Alcobendas rellenan la reposición para dar al repartidor, aunque no sea su día de ruta, tenemos que empezar a
  tener en cuenta esos productos […] porque llegarán a Algete antes de lo previsto». La puntual en un día sin viaje solo se hace si el
  repartidor pasa hoy por la tienda o la lleva un compañero (`reposiciones-festivos.md`).
- Dato: `SQL_EN_CAMINO_A_ALGETE` (MISMA consulta, sin consultas nuevas por pedido) trae una 7.ª columna: si el traspaso tiene cabecera
  `ReposicionesTraspasos` con Herramienta «Puntual» → `ReposicionEnCaminoAlgete.Puntual`.
- LA REGLA (`ReglaReposicionDeCamino.SaleEl`, parámetro opcional `HoraPuntual`; null = lo de siempre), solo para puntuales:
  - Terminada HOY, hoy laborable en Algete y SIN viaje de su ruta en el calendario: llega hoy a la hora (a) de su ruta; antes del corte del
    picking sale hoy; si no, como siempre (el laborable siguiente). Con viaje hoy, como siempre: la del día con viaje NO cambia.
  - Terminada ANTES de hoy y sin viaje de su ruta el día de llegada: ya salió de la tienda, llega con la hora (b) de su ruta en vez de esperar
    al siguiente viaje del calendario. El tope de 3 laborables de camino, igual.
- La hora (`CalculadoraFechaEntregaAgencia.HoraPuntual`): ese día no hay fila del calendario, así que la base es la hora de llegada MÁS TARDÍA
  de las filas activas de su ruta (la prudente) y encima la aprendida (a)/(b) con sus límites de siempre (`HorasLlegadaReposiciones.MismoDia`
  nuevo y `DiaPosterior`). Sin filas de su ruta, como siempre. Con la (a) aprendida de Reina y Alcobendas (≈14:30-15:00) y un corte por la
  mañana, en la práctica la puntual de hoy suele seguir dando «mañana» (lo que ya daba antes: lo de camino sale el laborable siguiente);
  la diferencia está en las de días anteriores sin leer y en cortes más tardíos.
- Tests: `ReglaReposicionDeCaminoTests` (Puntual_… y Motor_Puntual…, los de siempre sin tocar).

### Hora de llegada de las reposiciones aprendida de las lecturas reales (Carlos 03/12/26)
- Por qué: el calendario dice 13:30 en ALC→ALG y REI→ALG, pero de verdad (dbo.ReposicionesTraspasos desde el 13/10/26, 156 reposiciones,
  medido por el coordinador) se leen el mismo día el 69-74 % con mediana 14:34-15:02 (p90 15:51/15:23) y el resto al día siguiente con
  mediana 8:24-8:51. FechaRecibida es la hora en que se LEE la caja, no la de la furgoneta.
- LA REGLA (pura, `ReglaHoraLlegadaReposicion`, `Infraestructure/Reposiciones/HorasLlegadaReposiciones.cs`): por ruta (origen → destino,
  sin la empresa: la furgoneta es la misma), con las reposiciones de los últimos `DIAS_VENTANA` = 60 días naturales por FechaRecibida
  (Omitida NULL, con FechaPreparada y FechaRecibida; se descartan las leídas antes de prepararse), dos grupos:
  - (a) leídas el MISMO día en que se prepararon; (b) leídas un día POSTERIOR (la hora de lectura de ese día).
  - De cada grupo, el percentil 80 interpolado (como PERCENTILE_CONT, que la BD no tiene: se traen las filas y se calcula en C#),
    redondeado HACIA ARRIBA al cuarto de hora (14:30 se queda; 14:30:01 → 14:45).
  - Con menos de `LECTURAS_MINIMAS` = 8 lecturas en el grupo: la del calendario (valor inicial y respaldo).
  - Límites: nunca después de las 19:00 (`HORA_CIERRE_ALMACEN`, supuesto; salvo que el calendario ya diga más tarde). (a) nunca más de 1 hora
    antes que el calendario (`MARGEN_ANTES_CALENDARIO`: adelantar una promesa es lo arriesgado). (b) nunca antes de las 8:00
    (`HORA_APERTURA_ALMACEN`): es la lectura de la mañana de lo que llegó tarde o vino en otro viaje y no tiene que ver con la hora de la
    tarde del calendario; un suelo «calendario menos X» la anularía.
- Dónde se engancha (una lectura por cálculo, `HorasLlegadaReposiciones` en `EntradaFechaEntregaAgencia.HorasLlegada`):
  - Lo que está en una tienda (`CalculadoraFechaReposicion.Calcular` desde el motor y `TiendasPorOrden`): el calendario con la hora aprendida
    en cada fila (`HorasLlegadaReposiciones.Aplicar`, copias; el calendario leído no se toca). Las filas que cierran el mismo día de la llegada
    (LaborablesAntelacionCierre 0, las de tienda → ALG) llevan la (a); las que cierran antes llevan la (b), porque su caja se prepara un día
    anterior. Las excepciones extra con hora propia (#867) mantienen su hora.
  - Lo terminado antes de hoy que llega hoy (`SaleDeCamino`, sección anterior): la (b) en lugar de la hora del viaje del calendario; sigue
    haciendo falta que el calendario tenga viaje de esa ruta ese día.
  - Lecturas con caché de 10 minutos (`CacheLecturasReposicion`): una consulta a la BD como mucho cada 10 minutos, por muchos pedidos que
    calcule la pasada de promesa en riesgo. Si la lectura falla: ELMAH «[Hora de llegada de las reposiciones]» y el calendario. Lo usan
    el constructor público de `ServicioFechaEntregaAgencia` y los de promesa en riesgo, fotos de fechas y fechas orientativas de compras;
    los tests de siempre no pasan `horasLlegada` y siguen con el calendario.
- Interruptor: ParametrosUsuario empresa 1, «(defecto)», `FechasEntrega.HoraLlegadaReposicionAprendida` (`InterruptorHoraLlegadaAprendida`,
  caché de 5 minutos). SIN FILA = ENCENDIDO (lo pidió encendido; con los límites y el respaldo del calendario lo peor que hace es dar la hora
  del calendario); «0» = la hora fija del calendario. Script opcional `Scripts/HoraLlegadaReposicionAprendida_Interruptor.sql` (deja la fila
  a la vista con '1', no pisa un '0').
- GET api/Reposiciones/HorasLlegada?empresa=1 ([Authorize], cerrado a los clientes de la tienda), solo lectura: por ruta del calendario
  (filas activas) o con lecturas, `HoraCalendario` (la más temprana de sus filas), `HoraMismoDia`/`HoraDiaPosterior` efectivas (con los
  límites), si están aprendidas, cuántas lecturas, `Desde` (inicio de la ventana), `PrimeraLectura` y `Encendido`.
- Efecto esperado: lo de tienda casi no cambia de día (13:30 y ~15:00-15:45 están las dos después del corte de las 11:00); lo terminado
  antes de hoy que llega con un viaje de la tarde pasa a salir HOY si el P80 de las lecturas de la mañana (b) queda antes del corte (las
  medianas son 8:24-8:51; el P80 no se ha medido).
- Tests: `HorasLlegadaReposicionesTests` (percentil, redondeo, pocas lecturas → calendario, los dos grupos, ventana de 60 días, límites,
  Aplicar, motor con (a) y (b), interruptor, fallo de lectura, una lectura por cálculo, listado y controlador).

### Correo resumen de la mañana a las 10:00 (NestoAPI#693, Carlos 03/12/26)
- El correo resumen de los pedidos con la fecha en riesgo (job `promesa-riesgo-correo`, `PromesaRiesgoJobsService.CRON_CORREO`) pasa de
  `0 9,15 * * 1-5` a `0 10,15 * * 1-5`: L-V a las 10:00 y a las 15:00 (hora local del servidor). Solo cambia el de la mañana. Tras el caso
  932041 (el de las 9:00 llevó un riesgo que se resolvió a las 9:06 al leer la caja).
- Hangfire lo recoge al arrancar la API publicada (`RecurringJob.AddOrUpdate` con el mismo Id). No cambian la pasada nocturna (5:40), el
  recordatorio de autorizaciones (9:20) ni ningún otro job. Los textos del correo no citan la hora; sí la citaban comentarios y esta
  documentación (puestos al día). Los scripts viejos de #693 y las novedades ya publicadas (1.10.50.0) dicen «9:00» y no se tocan.

### Promesa en riesgo: «solo mis pedidos», aparte del canal (sugerencia 1585, Alberto Sancho, Carlos 03/12/26)
- Alberto (jefe de equipo): «Los avisos de pedidos que se retrasan o de "ya sale", no es necesario que me lleguen los de todos los vendedores».
  Le llegan porque `AvisadorPromesaRiesgo.Destinatarios` = comerciales del pedido + su jefe de equipo + Dirección. Carlos: «Añade la opción».
- Preferencia NUEVA e independiente del canal: parámetro de usuario `AvisosPedidosEnRiesgoAlcance` (`Parametros.Claves.AvisosPedidosEnRiesgoAlcance`,
  clase `AlcanceAvisosPromesaRiesgo`): `Todos` (lo de siempre) | `SoloMios`. Fila «(defecto)» = `Todos` con
  `Scripts/Sugerencia1585_ParametroAvisosPedidosEnRiesgoAlcance.sql` (sin la fila ni el script, también Todos).
- Con `SoloMios` el usuario solo recibe los pedidos en los que es comercial real o que grabó (`AvisadorPromesaRiesgo.UsuariosPropios`), y no los
  que le tocan solo por ser jefe de equipo o Dirección. Vale para la campana, el correo resumen de las 10:00/15:00 y los «ya sale»: todo pasa por
  `Destinatarios` → `AplicarPreferencias(destinatarios, canal, soloMios, propios)` (pura). Se suma al canal (`AvisosPedidosEnRiesgo`): para
  recibir algo hay que quererlo por los dos. Un correo compartido por varios usuarios se queda mientras alguno lo quiera; sin dueño conocido, no
  se filtra. La ventana de pedidos en riesgo no cambia.
- API: `GET api/PedidosVenta/PromesaEnRiesgo/Avisos` trae además `Alcance`, `TextoAlcance` y `OpcionesAlcance`; el `PUT` acepta `Valor` y/o
  `Alcance` (el que no viene no se toca; Nesto hoy solo manda `Valor` y sigue igual). Pendiente: la casilla en la ventana de pedidos en riesgo de
  Nesto (`ServicioPedidosPromesaRiesgo.LeerAvisos/GuardarAvisos`, `PedidosPromesaRiesgoViewModel`).

### Promesa en riesgo: pagado y en preparación no piden nada a la vendedora (novedad 1616, María José, Carlos 09/12/26)
- Caso: pedido 932460, de prepago (PRE), prometido el jueves 03/12 y pagado por enlace el viernes 04/12 a las 14:05 (prepago de 178,20 €,
  Origen ENLACE_TPV). La pasada del sábado 05/12 lo pasó a «Está todo en Algete desde el jueves 03/12 y sigue sin salir. Es de prepago:
  compruebe que está pagado. Revise el pedido.» y el miércoles 09/12 (primer laborable tras el puente), con todas sus líneas ya en el picking
  de la mañana, el correo de las 10:00 se lo mandó. La fecha prometida (03/12) era buena: el pedido se creó ese día.
- (a) `TextosPromesaRiesgo.CausasSinSalir` trae además `ImportePrepagos` (prepagos sin facturar), `ImportePendiente` (Total de las líneas
  −1 a 1) y `PagadoEl` (MAX de FechaCobro si existe la columna #860, si no FechaModificacion), en la MISMA consulta `SQL_CAUSAS_SIN_SALIR`.
  `PrepagoCubierto` (puro): PRE, prepagos > 0 y prepagos ≥ pendiente − 0,25 € (el descuadre del picking; el saldo a favor no se mira).
  Cubierto → no se pide comprobar nada: «… y sigue sin salir. Está pagado (el viernes 04/12). Revise el pedido (retenido, fecha de entrega…).»
  (el paréntesis genérico ya no nombra el prepago). Sin cubrir, como antes.
- (b) `ReglaPedidoEnPreparacion.EstaEnPreparacion(calculo)` (pura, en `EvaluadorPromesaRiesgo.cs`): TODO el desglose del motor está en un
  picking (`ORIGEN_PICKING`, las líneas con Picking ≠ 0). Sin consulta nueva: es el mismo cálculo que ya se hace en el evento, la pasada
  nocturna y la revisión de antes del correo (campana y correo pasan por ahí). Decisión (`EvaluadorPromesaRiesgo.Decidir`):
  - sin fila → Nada (no se observa un pedido que está en el picking);
  - fila en observación (de «todo en Algete» o esperando reposición) o aviso de «sigue sin salir» (`TodoListoDesde`) → se RESUELVE sin ruido
    con «En preparación: ya está todo en el picking» (`RESUELTO_EN_PREPARACION`): sin campana, fuera del correo y del listado;
  - riesgo normal (faltaba algo) que ya está en el picking → su buena noticia de siempre (`YaLlego`), pero sin quedarse en observación.
  - Si queda algo sin picking (una falta del picking, la falta de un retenido #858, lo que va aparte) NO cuenta como en preparación: ahí puede
    haber algo que hacer. Si se quita el picking, el pedido vuelve a ser candidato y empieza su observación desde ese momento.
- Por qué resolver y no conservar con otro texto: la vendedora no tiene nada que hacer y la regla de siempre es «si sale, se resuelve sin
  ruido»; un aviso que diga «ya está en preparación» seguiría siendo un aviso.
- Tests: `PromesaRiesgoEnPreparacionTests` (el 932460 de punta a punta: observación del jueves, pasada del sábado con el texto de pagado y el
  correo del miércoles sin él; cubierto o no con el descuadre; retenido por falta; picking a medias; buena noticia sin observar).

### Promesa en riesgo: el evento del movimiento de stock solo tras confirmar (NestoAPI#693, incidencia 1629, Carlos 11/12/26)
- Antes: `ServicioExtractoProducto.ContabilizarDiario` programaba el job (`EventosPromesaRiesgo.Anotar` → Hangfire a 60 s) DENTRO de la
  transacción del llamante (reposiciones, recepción de compras, notas de entrega, montar kit, salidas…). Si luego se deshacía, el job quedaba
  programado y avisaba de un movimiento que no había ocurrido.
- Ahora: `UnidadDeTrabajo.TrasConfirmar(db, …)` (ver `plataforma-avisos.md`, capa 2) lo aplaza al Commit de la transacción en la que esté el
  contexto (la del núcleo, un `BeginTransaction` del llamante o un `TransactionScope`); deshecha o liberada sin confirmar, no se programa. Sin
  transacción, al momento, como antes. Qué se anota (productos del diario y «movimiento de stock (diario X)») no cambia, ni el retraso de 60 s.
  En la reposición, el Commit va dentro del `EventosPromesaRiesgo.Ambito()`: sigue siendo UN solo evento con la causa de la tienda.
- Todos los caminos que llaman a `ContabilizarDiario` usan transacciones de EF o el núcleo, así que todos quedan enganchados. Fuera del alcance:
  las otras llamadas directas a `Anotar` (PUT de PedidosCompra, fechas de compras, pedido grabado), que no van dentro de `ContabilizarDiario`.
- Tests: `CaminosTodoONadaLocalDbTests.PromesaRiesgo_*` (LocalDB: transacción del llamante deshecha/confirmada, sin transacción, núcleo que
  confirma o que deshace por la postcondición, ambiente con y sin Complete).

### No fiarse de los pedidos de compra de más de 6 meses (pedido 931890, Carlos 03/12/26)
- Caso: pedido 931890 (cliente 36925, todo de Cazcarra, proveedor 1154). El correo decía «42506, 43418, 43883: aún no hay pedido al proveedor que
  lo cubra; estimamos que podría salir sobre el lunes 14/12/2026» y «42890: el pedido a proveedor 213727 está previsto para el jueves 07/01/2027;
  … viernes 08/01/2027»: lo NO pedido salía antes que lo «pedido». El 213727 es del 05/11/2024, sigue abierto con 15 líneas y su fecha de
  recepción se había ido corriendo (#865 la recalcula cada vez que vence). En producción hay dos así (213727 y 219276 del 28/05/2026).
- Decisión de Carlos: «No fiarse y avisar a Compras». LA REGLA (pura, `ReglaPedidoCompraViejo` en `Infraestructure/PedidosCompra/PedidoCompraViejo.cs`,
  `MESES_UMBRAL` = 6): un pedido de compra cuya cabecera (`CabPedidoCmp.Fecha`, o `[Fecha Modificación]` si no tiene) es anterior a hoy − 6 meses
  NO cuenta para las fechas (justo 6 meses aún cuenta; sin fecha, se fía). Se aplica en UN sitio del motor: `RepositorioSombraModoServicioSql.AnadirCompras`
  (lo que lee `SQL_COMPRAS`, que ahora trae la fecha de la cabecera): sus líneas no entran ni en `PendienteRecibir` ni en `FechaPrevista`, así que
  todo lo que viene detrás (repartidor, «pedido a más de 15 días», orientativa de lo no pedido de #853, certeza, correo, promesa en riesgo, «Dónde
  está lo que falta», fotos y #861) lo trata EXACTAMENTE como si no hubiera pedido: mismo texto y misma estimación. Ese lector también da los
  datos al sugeridor del modo de servicio y a su sombra (#563): misma fuente, misma regla.
- Confirmar (Compras, si sí va a llegar): poner la fecha a mano (`PUT api/PedidosCompra/{empresa}/{pedido}/FechaRecepcion`, rastro `CompraFechaAMano`):
  la edad se cuenta desde la última confirmación (`ConfirmacionesPedidoCompra`: Modificaciones de los últimos 6 meses, caché de 10 min que el PUT olvida).
  Las confirmaciones solo se leen si hay algún pedido viejo por fecha (el cálculo normal no lee nada de más).
  Carlos 03/12/26: también cuenta como confirmación un correo de seguimiento del proveedor o de la agencia (#857) aplicado a ese pedido en los
  últimos 6 meses (la marca del correo, `AplicadoEl`; misma consulta, `ConfirmacionesPedidoCompra.Juntar`). Detalle en compras.md.
- Dónde NO: lo pendiente de recibir en cantidades (ficha, plantilla, cálculo de compras, recepción); `ProductoService.FechaEstimadaRecepcion` (GET
  api/Productos: va junto a `PendienteRecibir` y Nesto pinta la fecha siempre que hay pendiente, así que quitarla dejaría 31/12/9999; pregunta para
  Carlos) y la «Próxima compra» del picking (`GestorPicking.ComprasPendientes`, interna de almacén). Sí en «Próxima entrada» (#869, compras.md) y en
  los avisos de vencidas (#865). Tests: `PedidoCompraViejoTests` (el 931890 con el motor de verdad: los cuatro juntos «Todo el pedido: … lunes
  14/12/2026»; el control con el 213727 de hace 3 meses da el texto de producción).

### Lo que va de camino A una tienda no «viene de camino» (incidencia 1688, pedido 933092, 15/12/26)
- Caso: lunes 14/12 a las 10:18, del 38172 había 1 ud. en Algete reservada para el 933086 y las reposiciones 81866 Algete → Reina y 81865
  Algete → Alcobendas cargadas y sin recibir. `RepartidorStockFechaEntregaAgencia.Repartir` daba el resto (`enCamino`, lo que cuenta en el
  disponible de las sedes por `PendienteReposicion` y no está libre en ninguna tienda) por «ya viene de camino» y el motor le ponía el laborable
  siguiente: el correo prometió el martes 15 «prácticamente segura». De verdad llegó a Reina a las 13:12 y salió el jueves 17.
- `ORIGEN_EN_CAMINO` solo con una reposición CONOCIDA hacia Algete (`EnCaminoReposiciones`). La lectura es la MISMA consulta
  (`SQL_EN_CAMINO_A_ALGETE`): ya no filtra la entrada en ALG y devuelve el almacén de la entrada; `RepositorioSombraModoServicioSql.AnadirEnCamino`
  (pura) reparte: ALG (o sin almacén) → `EnCaminoAAlgete`, REI/ALC → `EnCaminoATiendas` (`ReposicionHaciaTienda`: traspaso, origen, tienda,
  unidades, terminada), otro almacén → a ninguna. Mide lo de siempre: neto de PreExtrProducto por empresa + traspaso + producto > 0 (reposición
  terminada y sin recibir), ahora para cualquier destino. Una fila más por cada traspaso hacia una tienda; ninguna consulta nueva.
- Lo que va hacia una tienda (`RepartidorStockFechaEntregaAgencia.TomarHaciaTiendas`, pura, tras las libres de las tiendas y en el mismo orden de
  tiendas): solo lo que la tienda NO necesita = max(0, stock + lo que le llega − sus pendientes) − sus libres de antes. Va en
  `LineaFechaEntregaAgencia.HaciaTiendas` y el motor lo pinta como `ORIGEN_TIENDA` de esa tienda con `TraspasoHaciaTienda` y `LlegaATienda`
  (aditivos en la partida; `VaHaciaTienda` = Tienda + traspaso, sin serializar):
  - Llegada a la tienda (`CalculadoraFechaEntregaAgencia.LlegadaATienda`): el primer viaje de su ruta (origen → tienda, misma empresa, con
    `CortesQueLleganElDia`: horas aprendidas, excepciones #867 y días sin furgoneta) que llega DESPUÉS de su terminación; nunca antes de ahora.
    Sin terminación, sin origen o sin viaje en 14 días: ahora.
  - Vuelta: `CalculadoraFechaReposicion.Calcular(tienda → ALG, ahora = llegada a la tienda)`, la primera reposición cuyo cierre es posterior a la
    llegada (la de ese día que ya cerró no la lleva). Sin calendario: sin fecha con el motivo.
  - Certeza «Aproximada» (no «Prácticamente segura»: son dos viajes y la tienda tiene que recibirla a tiempo); calificativo
    `TEXTO_HACIA_TIENDA` y frase única `TextosCertezaFechaEntrega.HaciaTienda`: «va camino de Reina en la reposición 81866 y tiene que volver a
    Algete con la siguiente reposición». La usan el motivo del motor, el correo del pedido (bloque propio «Va camino de Reina … y tiene que volver a
    Algete», nunca «ya está en nuestras tiendas»), la promesa en riesgo (`FraseLarga`; `FraseCorta` «va camino de Reina y vuelve (16/12)»),
    «Dónde está lo que falta» y el componente de un pack (`MontajeKits.LlegadaComponente`). Por ser aproximada, `VieneEnLaReposicion` no espera
    por ella antes de avisar. Color de la línea (`TieneQueVenir`), fotos (`INTERNO`) y la reserva en la tienda (`ReservasEnTiendas`) la tratan como
    cualquier partida de esa tienda: es allí donde hay que guardarla.
- Lo que no se sabe situar (sigue contando en el disponible pero no viene a Algete ni va libre a una tienda: un traspaso a un almacén que no es de
  las sedes, o datos que no cuadran) ya NO tiene fecha inventada: partida `ORIGEN_SIN_STOCK` con `MOTIVO_TRASPASO_SIN_SITUAR` («está en un
  traspaso entre almacenes que no sabemos situar»), sin orientativa; la promesa en riesgo lo trata como cualquier falta sin fecha (avisa). Lo mismo si
  alguien pasa `EnCaminoDeTiendas` sin `EnCaminoReposiciones` (solo tests).
- Tests: `Incidencia1688HaciaTiendaTests` (el caso de punta a punta con el calendario de Scripts/Issue577_CalendarioRutasAlgeteTiendas.sql y cierre
  de las tiendas a las 9:00 → jueves 17/12; sin el arreglo, «martes 15/12 (fecha prácticamente segura)», comprobado), Alcobendas libre → miércoles,
  lo que la tienda necesita no es libre, traspaso a otro almacén sin fecha, lectura repartida y textos. Supuestos del caso en el test: la 81866 se
  terminó el viernes 11/12 por la tarde y la de Alcobendas era para un pedido de Alcobendas (si no, Alcobendas, que vuelve cada día, daría el
  miércoles). `CalculadoraFechaEntregaAgenciaTests`: el «en camino» sin reposición conocida pasa a sin fecha; la puntual de la sugerencia 581
  lleva su fila de camino.

## «Recoge en tienda» y «Se entrega a la agencia» a la vez (novedad 1745 de Sancho, 21/12/26)

Caso: detalle de un pedido de Algete con «Recoge en tienda» marcada y, debajo de la fecha de entrega, «Se entrega a la agencia hoy».
El texto lo redacta Nesto (`TextosFechaEntregaAgencia.Texto`, Infrastructure, el mismo para la plantilla y el detalle) con las fechas
del motor; el motor no decía a dónde iba el pedido, y el motivo del tooltip también decía «Sale entero a la agencia».

- **API, aditivo**: `Destino` («Agencia», «NuestraRuta» o «Recogida») y `AlmacenRecogida` (ALG, ALC, REI) en FechaEntregaAgenciaDTO, de
  LA REGLA `ReglaDestinoFechaEntrega` (ruta de recogida = `TiendasRecogida.EsRutaDeRecogida`; nuestra ruta = el criterio del motor,
  `CalculadoraFechaEntregaAgencia.PorNuestraRuta`). El motivo con ruta de recogida dice «Se recoge en Algete: estará listo entero el …»
  (sin «agencia»). En la plantilla (POST …/FechaEntregaAgencia) con la casilla marcada (`RecogeEnTienda` = true) se calcula con la ruta
  de recogida del almacén, como quedará al grabar (`ReglaDestinoFechaEntrega.RutaParaCalcular`). Las fechas no cambian de significado:
  con recogida es el día en que está preparado en la tienda.
- **Nesto**: con recogida, «Listo para recoger en Algete hoy» / «… el jueves 15/10» (y «· completo …» si va en partes). Manda la casilla
  de la PANTALLA (marcada o desmarcada sin guardar: `FechaEntregaAgenciaVista.CambiarRecogida`, sin volver a preguntar a la API); sin
  casilla, el `Destino` de la API; con una API anterior, como siempre. «Prometida: …» no cambia.
- **No cambia**: «Por nuestra ruta» sigue diciendo «Se entrega a la agencia» en el pie (la API ya manda `Destino` = «NuestraRuta»;
  cambiar ese texto queda para Carlos). NestoApp redacta su propio texto (fecha-entrega-agencia.model.ts): issue propuesta.
- Tests: `ReglaDestinoFechaEntregaTests`, `CalculadoraFechaEntregaAgenciaTests.RecogeEnTiendaDeAlgete_ElMotivoNoHablaDeAgencia`; en Nesto
  `FechaEntregaAgenciaTests` (Infrastructure.Tests) y `FechaEntregaAgenciaDetalleTests`.

## Adjudicación por antigüedad fuera de Algete: tiendas y compras (incidencia 1750, cortes 0 y 1, 22/12/26)

Caso (Lidia): dos pedidos de Algete del mismo producto y UNA unidad libre fuera de Algete, en una tienda. El motor de fechas se la
prometía a los dos (o a ninguno): para tiendas y compras usaba el «disponible de todas las sedes» (`DisponibleTodos` = stock de las sedes −
lo pendiente de TODOS los demás + reposiciones), sin mirar quién iba antes; el picking la da al más antiguo. Carlos: «debería adjudicarlo al
más antiguo… no me gusta tener dos códigos que hagan la misma función». El tramo de Algete ya era común desde NestoAPI#730; esto es el
siguiente. El mismo error, en compras: dos pedidos esperando una compra de 1 → los dos «sin fecha» (la deuda era la de todos los demás).

- **Corte 0, el núcleo** (`Infraestructure/Stocks/AdjudicacionPorAntiguedad`, puro): el orden (Fecha_Modificación y luego Nº_Orden:
  `Ordenar`, `EsAnterior`), lo pendiente que va delante de una línea (`Delante`: mismo producto, de producto, cantidad > 0, de cualquier
  almacén y pedido, también del suyo), el montón (`Pool` = Algete + tiendas + en camino, la lectura del picking) y lo que le corresponde
  (`MeCorrespondeDelPool` = min(cantidad, max(0, montón − delante))) y la deuda de las anteriores (`DeudaAnteriores` = max(0, delante −
  montón): lo primero que llegue del proveedor es para ellas). Lo usan `GestorReservasStock`, `GestorReposicionTiendas` (modo 3),
  `LectorRepartoStock` y `RepartoStockPorAntiguedad`. Sin cambio de comportamiento.
- **Corte 1**: `IRepartoStockPorAntiguedad.Adjudicar` (aditivo; `UnidadesReservadas` es su `EnAlgete`) da por línea, con la MISMA lectura y
  sin consultas nuevas, `EnAlgete`, `Pool`, `Delante`, `DelPool`, `FueraDeAlgete` y `DeudaAnteriores`. El repartidor
  (`RepartidorStockFechaEntregaAgencia.Repartir`, parámetro `adjudicacion`) lo traduce al clasificador de siempre con un disponible
  equivalente (`AdjudicacionGrupo.DisponibleTodosEquivalente`: libres + lo de fuera que le corresponde; o −deuda de las anteriores; o las
  libres), así que tiendas, `PrevistaLejana` y proveedor salen por antigüedad. Lo que queda sin fecha porque se lo llevan pedidos anteriores
  lleva `MotivoSinFecha` = `MOTIVO_PARA_PEDIDOS_ANTERIORES` («lo que hay y lo que viene ya es para pedidos anteriores») y la promesa en
  riesgo lo dice así (`TextosPromesaRiesgo.FraseLarga`/`FraseCorta`) en vez de «no hay stock ni pedido al proveedor», que era falso.
- **Interruptor** `FechasEntrega.AdjudicacionPorAntiguedad` (ParametrosUsuario empresa 1, «(defecto)»; `InterruptorAdjudicacionPorAntiguedad`,
  caché de 5 minutos): **sin fila = Sombra**; «Apagado»/«0» = ni se calcula ni se apunta; «Encendido»/«1» = la fecha sale por antigüedad y se
  sigue apuntando la diferencia. En Sombra y Apagado lo que ve el usuario y los textos NO cambian (`MOTIVO_PARA_PEDIDOS_ANTERIORES` solo
  sale con el reparto nuevo). Para encenderlo: fila con «Encendido» (sin deploy; tarda hasta 5 minutos).
- **La sombra**: en cada cálculo de un pedido GRABADO (con número; la plantilla de un pedido nuevo no) se reparte también con la regla
  nueva (pura, en memoria); si el reparto no coincide línea a línea (`ReglaSombraAdjudicacion.Comparar`), se calcula la fecha que no se
  ha usado (su certeza se lee SOLO entonces) y la fila va a Hangfire (`SombraAdjudicacionJobs.Encolar` → `Apuntar`, sin reintentos) a
  `dbo.FechasEntregaAdjudicacionSombra` (Scripts/Incidencia1750_FechasEntregaAdjudicacionSombra.sql, **SIN LANZAR**; sin la tabla, nada se
  apunta y ELMAH lo dice una vez al día). Una fila por pedido, día y huella de la diferencia. Nunca rompe ni cambia la fecha.
- **Cómo leerla**: `GET api/PedidosVenta/FechasEntrega/AdjudicacionSombra?desde=&hasta=&pedido=` (por defecto los últimos 7 días, como
  mucho 92; solo Dirección e Informática, `FechasEntregaErrorController.PuedeVer`): `Modo`, `TablaDisponible`, `Filas`, `PedidosDistintos`,
  `CambianFecha`, `Adelantan` (con la nueva sale antes: el más antiguo gana lo que le corresponde) y `Retrasan` (el posterior deja de
  contar con lo de otro), y cada fila con `Diferencias` («X x1: tiendas 0 → REI 1, sin fecha 1 → 0»), los dos repartos, las dos fechas y
  sus motivos. Lo esperado: pares de pedidos del mismo producto, uno que adelanta y otro que retrasa. Avisos de la promesa en riesgo al
  encender: al más antiguo le puede desaparecer y al posterior aparecer antes.
- **Decisión de Carlos del 22/12/26 (para el corte 2)**: ante un pedido más antiguo, la unidad que está en una tienda es ANTES para el
  pedido que se metió antes (el «de ruta»/Algete más antiguo), no para la línea posterior de esa tienda: «En principio es siempre para el
  cliente que antes metió el pedido». Es antigüedad pura, la que ya hace el núcleo (y lo CONTRARIO de lo que proponía el estudio, «cada
  línea primero de su sede»). **Puerta pendiente, sin implementar**: si la unidad sigue en la estantería de la tienda (no se ha retirado
  para la reposición) y una clienta la coge y está en caja, la venta no se bloquea del todo. El núcleo no la cierra: hoy el picking sigue
  reservando a la línea de tienda su stock de tienda (`GestorReservasStock`, sin tocar), y el motor de fechas solo reparte líneas de Algete.
- **Qué queda igual en el corte 1** (corte 2): el reparto entre Reina y Alcobendas sigue por las libres de cada tienda (stock − SUS
  pendientes), así que con antigüedad pura puede tocar una unidad que «no se sabe situar» (sale como `MOTIVO_TRASPASO_SIN_SITUAR`, como
  antes con el disponible a 0); `TomarEnCaminoAAlgete` (los demás de Algete van primero), los kits (`BolsaKitsAlgete`), los componentes de
  un pack (`RepartirComponentes`) y el sugeridor de modo de servicio (#563) siguen con la regla de antes. La deuda del grupo es la de su
  línea más antigua (si otro pedido tiene líneas entre dos del mismo pedido y producto, no se separa).
- **Lecturas distintas** (corte 3): el montón sale de la lectura del picking (`LectorRepartoStock`: ExtractoProducto de todas las empresas,
  líneas −1/1 de las empresas 1 y 3, Cantidad − Recoger, en camino = PreExtrProducto con traspaso sin filtrar empresa) y el resto del motor de
  `RepositorioSombraModoServicioSql`; con la sombra se verá si eso da diferencias.
- **Cortes siguientes**: 2 = reparto por sede, en camino a Algete y kits por antigüedad, la puerta de la tienda y el modo 3 del picking sobre
  el núcleo en sombra; 3 = una sola lectura y caché por pasada para la promesa en riesgo; 4 = colores, sugeridor y correo como vista del
  núcleo; 5 (opcional) = comparar `prdRellenarReposicionStock2` con el núcleo.
- Tests: `AdjudicacionPorAntiguedadTests` (núcleo), `AdjudicacionPorAntiguedadFechaEntregaTests` (1750 de punta a punta en Apagado, Sombra
  y Encendido; gemelo de compras; textos; propiedad «nunca más de lo que hay, ninguna posterior antes que una anterior corta y orden
  estable» con 500 casos; GET y resumen). Los de siempre (`GestorReservasStockTest`, `RepartoStockPorAntiguedadTests`,
  `GestorReposicionTiendasTest`, `RepartidorStockFechaEntregaAgenciaTests`, `ClasificadorCausasModoServicioTests`…) sin tocar: el
  constructor de tests del servicio deja el interruptor en Apagado.
