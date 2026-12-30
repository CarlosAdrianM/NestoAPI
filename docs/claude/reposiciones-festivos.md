# Reposiciones de tienda y calendario

Documentación de NestoAPI para Claude, por temas (el índice está en `CLAUDE.md`). Diferencias de reposición, excepciones del calendario, festivos y días sin reparto.
Lo nuevo de este tema se apunta aquí, en su sección o en una nueva; en `CLAUDE.md` solo se toca su línea del índice.

### Reposición puntual en un día sin viaje del calendario (sugerencia 1760, Carlos 22/12/26)
- Laura Camacho (Reina): «poder hacer una reposición puntual cualquier día de la semana». Carlos: «La API sabe cuándo el repartidor va a ir a
  Reina o a Alcobendas, porque tiene la parada apuntada en su ruta. Si esa parada existe, se puede preparar una reposición y entregársela
  cuando llegue». Hasta ahora la puntual (`POST api/Reposiciones/Puntual`) solo se podía los días con viaje tienda → Algete en el calendario
  (Reina L, X y V; Alcobendas L-V) y daba 409 «Hoy no hay viaje de Reina a Algete.».
- Días CON viaje del calendario: nada cambia (ni se lee el reparto).
- Días SIN viaje y Algete cerrado (sábado, domingo o festivo de ALG, `CalculadoraFechaReposicion.EsLaborableAlmacen`): lo de siempre, 409
  «Hoy no hay viaje… (: es festivo).» (nadie la recibe).
- Días SIN viaje con Algete abierto (también festivo solo en la tienda): `ReglasReposicionPuntual.CalcularSinViaje` (pura), en orden:
  1. El repartidor ya se ha llevado hoy una puntual de la tienda (FechaRecogida de una cabecera «Puntual» de hoy sin LaLleva) → `Recogida`,
     solo con compañero (#814), como en un día con viaje.
  2. Una reposición en preparación → `SinEnviar`, «Primero envíe la reposición que tiene en preparación.» (no hay «la de hoy»).
  3. Parada PENDIENTE del repartidor en la tienda → `Abierta`, SePuede, PuedeMarcarRecogida; aditivos `SinViajeCalendario` = true,
     `ParadaRepartoHoy` = true y `Aviso` «Hoy no hay viaje de Reina a Algete, pero el repartidor tiene parada hoy en Reina (una reposición de
     Algete): se la llevará al pasar.». CierreHoy = null.
  4. Ya hizo hoy su parada → `RepartidorYaPaso` (valor NUEVO de Situacion): SePuede solo con compañero (SoloConCompanero), `RepartidorPasoHoy`
     con la hora, Motivo «Hoy no hay viaje a Algete en el calendario y el repartidor ya ha pasado por Reina (a las 12:40). Si la lleva un
     compañero, indique quién.». PuedeMarcarRecogida (ver abajo).
  5. No pasa hoy → `SinViaje` como antes pero SePuede = true solo con compañero (SoloConCompanero) y Motivo «Hoy no hay viaje de Reina a
     Algete y el repartidor no tiene hoy ninguna parada en Reina. Si la lleva un compañero, indique quién.». Sin `LaLleva` en el POST, 409 con
     ese texto. Sin la columna LaLleva (script #814 sin lanzar), SePuede = false y el texto sin la frase del compañero.
  Inventario en curso, stock, «lo necesitan sus pedidos» y permisos, igual que siempre. «Todavía no se ha rellenado la de hoy» no aplica.
- QUÉ CUENTA como parada en la tienda (LA REGLA pura `ReglaParadaRepartoTienda`, `Infraestructure/Reposiciones/ParadaRepartoTienda.cs`):
  - Parada «Reposición {tienda}» de HOY sin entregar (`RepartoParadasReposicion`, Fecha = hoy, EnReparto). OJO: nace cuando el repartidor
    CARGA en Algete el primer bulto de una reposición Algete → tienda; antes de cargar no hay parada (por la mañana temprano puede decir «no
    pasa» y a media mañana «sí»: Nesto lo relee).
  - Envío interno vivo con ENTREGA en la tienda y algún bulto ya en una furgoneta (último movimiento Cargado o Recogido).
  - Envío interno vivo con RECOGIDA en la tienda dado de alta HOY y con algún bulto aún allí.
- QUÉ NO CUENTA (decisiones a confirmar con Carlos): el calendario Algete → tienda; una reposición Algete → tienda terminada pero sin cargar;
  paradas de reposición de días anteriores sin entregar; envíos internos de días anteriores sin ningún bulto en una furgoneta; envíos de la
  agencia 14 y notas de recogida o cobro a la dirección de la tienda (no se puede saber sin casar direcciones).
- YA HA PASADO = sin parada pendiente, la última parada hecha hoy en la tienda: reposición entregada, envío interno entregado o último bulto de
  envío interno recogido allí. Con una pendiente, manda la pendiente.
- Lector: `LectorParadasTiendaSql`, UNA consulta de solo lectura (NOLOCK; tablas y columnas opcionales comprobadas, lo que nombra columnas
  opcionales por sp_executesql) que solo se hace en un día sin viaje y con Algete abierto. Si falla: ELMAH «[Puntual sin viaje]» y «sin parada».
- La recogida en un día sin viaje: bultos y etiquetas no dependían del calendario (R{traspaso}-{n}, `Recoger` en Ariadna) y siguen igual.
  `MarcarRecogida` (POST Reposiciones/Recogida y el último bulto en Ariadna) se acepta en `Abierta` y, sin viaje, también en
  `RepartidorYaPaso` (entrega primero y recoge después en la misma visita); marca las puntuales de hoy (el día de corte es hoy: sin viaje no hay
  cabecera del job). Dentro del bloqueo de la puntual se vuelve a mirar el estado (si el repartidor hace su parada mientras tanto, 409).
- Fechas de entrega: ver «La puntual de un día sin viaje llega hoy» en `fechas-entrega.md`.
- Nesto (hipótesis, sin probar): `EnviarReposicionViewModel` habilita el botón con SePuede y obliga al compañero con SoloConCompanero, así
  que ya funciona; pero con SePuede y SoloConCompanero sin FechaRecogida NO enseña el Motivo (solo lo pinta si está bloqueada o en `Recogida`)
  ni el `Aviso`. Ariadna no lee este estado.
- Tests: `ServicioPreparacionReposicionTests` (SinViaje_…, ReglaParada_…, SqlParadasTienda_…) y los 409 «sin viaje» de siempre con su texto nuevo.

### La reposición que sale de una tienda, por casa (sugerencia 1698, 16/12/26)

Paloma: en «De Alcobendas a Algete» (Ariadna, Enviar reposición) las líneas salían por subgrupo y producto y las casas se mezclaban. Desde
16/12/26 (SÍ de Carlos), **solo cuando el origen no tiene control de ubicaciones** (una tienda), `ServicioPreparacionReposicion.LeerEnPreparacion`
ordena con `ReglaOrdenLineasReposicion.Ordenar` (pura, con tests): por el nombre visible de la familia (`Familias.Descripción`, el mismo que
pinta Ariadna vía `FichasProductoAlmacen`), sin distinguir mayúsculas ni tildes (es-ES, `IgnoreCase | IgnoreNonSpace`), las que no tienen
familia (o la tienen en blanco) al final; dentro de cada casa, por subgrupo (vacío primero) y producto, como el ORDER BY de antes.
- `SQL_LINEAS_EN_PREPARACION` trae `Familia` con un LEFT JOIN a `Familias`; su **ORDER BY no cambia** (`pr.SubGrupo, p.[Número]`): Algete
  (con ubicaciones) reserva huecos y cierra en ese orden y lo que devuelve `Crear` desde Algete sale tal cual. El WHERE sigue siendo el de
  `SQL_BORRAR_EN_PREPARACION` (test).
- Pasan por ahí el GET `EnPreparacion`, lo que devuelve `Crear` desde una tienda y `CambiarCantidad`. Terminar, Descartar y el job leen las
  filas sin reordenar (no les importa el orden).
- Nada dependía del orden: Ariadna pinta las líneas en el orden en que llegan y su borrador usa `{origen}-{Nº Orden mínimo}` (no depende del
  orden); Nesto busca cada línea por su Nº Orden; el listado (`ListadoReposicion`) tiene su propia consulta y no se toca.

### Lo leído en curso de una recepción: leer no exige permiso de recibir (11/12/26)

`GET api/Almacen/Recepciones/{tipo}/{documento}/Lecturas` (Ariadna#51 corte 2; `RecepcionesController.GetLecturas`,
`ServicioLecturasRecepcion.Leer`) daba 403 a quien no podía terminar ese tipo en ese almacén: 175 veces en un mes desde Ariadna, ruido en
ELMAH. Decisión de Carlos, como ya decía el comentario del controlador («Leer y comparar basta con estar identificado»):
- **Leer** basta con estar identificado (sin identificar, 401/403 como antes). Quien puede recibir (`IOrigenRecepcion.PuedeTerminar`) abre
  la recepción como siempre (IdRecepcion compartido); quien no, **solo lee y no escribe nada**: `IRepositorioLecturasRecepcion.LeerSinAbrir`
  (`LecturasRecepcionEnCursoSql.SQL_LEER_SIN_ABRIR`, el IdRecepcion en curso más antiguo, sin bloquear). Sin recepción en curso: listas
  vacías e `IdRecepcion` = Guid vacío. Sin la tabla, 404 como siempre.
- **Escribir lecturas (POST …/Lecturas), mover, descartar (DELETE) y terminar** siguen exigiendo `PuedeTerminar` (403 con el motivo).
- Tests (regresión): `LecturasRecepcionEnCursoTests.Regresion_SinPermisoParaRecibir_LeeLoEnCurso_SinAbrirNiEscribir`,
  `SinPermisoParaRecibirEnEseAlmacen_NoApuntaNiDescarta`, `SinPermiso_SinTabla_404ComoSiempre`.

### Resolver una diferencia cuando el origen no tiene stock: mensaje claro (novedad 1619, 09/12/26)
- Caso: «Confirmada / comprobada, cuadra» de una SOBRA cuyo ajuste al recibir no se hizo (Ajuste «Fallido» porque ya entonces el origen se
  habría quedado en negativo, o «Apagado»): `Planificar` pide sacar la diferencia del origen y prdExtrProducto fallaba con el RAISERROR de
  prdComprobarStockNegativo («Se quedaría un stock negativo»), que no dice qué hacer. Lo mismo puede pasar con «NoEstaba» de una falta ajustada.
- No cambia qué opciones hay ni cuándo se mueve stock. Antes de una SALIDA en el origen (`plan.Origen < 0`, interruptor encendido),
  `ITransaccionDiferenciasReposicion.LeerStockSiNoAdmiteNegativo` lee el stock del producto en el origen dentro de la transacción (UPDLOCK,
  la misma consulta que StockACeroNoEsta; null si `Almacenes.PermitirNegativo`, y entonces no se comprueba). Si no llega: 400 (NestoBusinessException,
  el patrón del endpoint) con `MensajeSinStockEnOrigen`: «En Alcobendas no hay stock de Champú reparador (39631): no se puede descontar de allí.
  Si la unidad no salió de Alcobendas, elija «Sobraba (alta por inventario)».» (con algo de stock: «solo hay N ud. … y habría que descontar M»;
  en «NoEstaba» u otra, «Revise el stock de {origen} antes de resolverla.»). Red de seguridad: si aun así prdExtrProducto da un error con
  «negativ», se traduce al mismo mensaje. No se guarda la resolución ni se mueve nada.

### Diferencias de reposición: la vuelta no mete en Ubicaciones lo que nunca se quitó (producto 38139, 30/12/26)
- Caso: reposición 81961 ALG → ALC. En ALC se leyó una unidad del 38139 que no iba en ella; el ajuste automático bajó 1 de ALG pero no quitó
  nada de Ubicaciones (el producto está en dos huecos, ninguno el del traspaso, y no se elige uno a ciegas: `UnidadesSinHueco` = 1, y eso NO
  cambia). Al resolverla como «error al recibir», la vuelta subió el stock y ADEMÁS metió 1 en Ubicaciones: stock 6, ubicaciones 7 (lo sacó
  el invariante `stock-alg-descuadrado-con-ubicaciones`).
- Arreglo en `TransaccionDiferenciasReposicionSql.Mover`, para toda ENTRADA (ajuste al recibir de menos, resolución y desacuerdo) en un almacén
  con control de ubicaciones: solo entra lo que falta para llegar al stock, `min(cantidad, max(0, stock − ubicado))`
  (`ReglaEntradaDiferenciaUbicaciones`, pura). Stock = ExtractoProducto con el movimiento ya contabilizado
  (`LectorStockAlmacenSql.LeerStockConEspejo`); ubicado = Ubicaciones con Estado ≥ 0 (`IPuertaUbicaciones.LeerUbicado`); los dos de las
  empresas 1 y 3 y en la misma transacción. La salida no se toca.
- ¿Se puede descuadrar entre una operación y otra? (Carlos 30/12/26) No: apunte de stock, lecturas de stock y de ubicado, y escritura en
  Ubicaciones van en UNA transacción, la de `RepositorioDiferenciasReposicionSql.EnTransaccion`, que es la de los cuatro caminos (ajuste al
  recibir, resolución, desacuerdo y «No está» a cero). Las dos lecturas bloquean el producto en el almacén (UPDLOCK, HOLDLOCK) hasta
  confirmar: otro movimiento del mismo producto espera. `Mover` sin transacción lanza `InvalidOperationException` y no toca nada.
- Lo que no se mete va en `ResultadoMovimientoStock.UnidadesQueNoSeUbican` y el mensaje lo dice: «No se han añadido a las ubicaciones de ALG
  1 ud.: ya estaban contadas en sus huecos.».
- El producto 38139 se cuadra con `Scripts/OneShot_20261230_Ubicaciones_38139.sql` (lanzado por Carlos el 30/12/26: stock 6, ubicaciones 6). Las dos lecturas nuevas, SIN MEDIR.
- Tests: `DiferenciasReposicionTests.EntradaEnUbicaciones_*` y los mensajes; `CaminosTodoONadaLocalDbTests.DiferenciaReposicion_LaVuelta*`.

### La hora de llegada del calendario ya no es la que usa el motor de fechas (Carlos 03/12/26)
- `ReposicionesCalendario.HoraLlegadaHabitual` sigue siendo la del calendario (la que se edita en PUT api/Reposiciones/Calendario, el valor
  inicial y el respaldo), pero el motor de fechas de entrega (#606) usa la aprendida de las lecturas reales de cada ruta
  (`ReglaHoraLlegadaReposicion`: percentil 80 de FechaRecibida de los últimos 60 días, al cuarto de hora hacia arriba, separando las leídas
  el mismo día de su preparación y las leídas un día después; con menos de 8 lecturas, la del calendario). Detalle completo, límites e
  interruptor (`FechasEntrega.HoraLlegadaReposicionAprendida`, sin fila = encendido) en `fechas-entrega.md`, «Hora de llegada de las
  reposiciones aprendida de las lecturas reales».
- Para verlo por ruta: GET api/Reposiciones/HorasLlegada?empresa=1 (hora del calendario, (a) mismo día, (b) día posterior, lecturas, desde).
- Nada más cambia: el cierre, la preparación, la recogida, el job de rellenado y la ventana del calendario siguen con la hora del calendario.
  Si la hora real cambia de verdad (otro horario de la furgoneta), el motor la recoge solo a medida que entran lecturas nuevas en la ventana.
  Cambiar el calendario solo mueve los límites (la (a) no baja de calendario − 1 h); para volver en el acto a la hora del calendario, el
  interruptor a «0».

### Reimprimir las etiquetas de bulto: una o todas, en otra impresora, sin crear bultos (03/12/26)
- Caso: tres «no sale la etiqueta de bulto» en cuatro días (novedades 1535, 1581, 1583). En la del 03/12 la API mandó la etiqueta 5 veces a
  «Alcobendas - Zebra» del servidor y el spooler las dio por impresas (155 bytes cada una), pero no salió nada: falló la impresora. La API NO
  puede saber si el papel sale; lo que faltaba era volver a mandarla limpio, sin Informática.
- YA EXISTÍA (NestoAPI#645/#685) `POST api/Reposiciones/{n}/Bultos/Reimprimir?empresa=1`: Nesto «Enviar reposición» (`ServicioEnvioReposiciones`,
  también sobre las de GET `Enviadas`) y Ariadna (`ReimprimirBultosAsync`: F5 tras un 502 y «Reimprimir etiquetas de bulto» F4 en Salidas,
  sugerencia 733) ya lo llaman. Solo leía ReposicionesBultos e imprimía todas en la ImpresoraCodBarras del usuario. Se completa, sin duplicar:
  - Cuerpo OPCIONAL `ReimprimirBultosReposicionDTO` {`Bulto`? (solo ese), `Impresora`? (otra)}. Sin cuerpo, como siempre (los clientes de hoy
    no cambian). La impresora elegida se valida con LA REGLA común `ReglaImpresoraEtiquetas.Elegir`/`MotivoNoValida` (ruta \\servidor\cola en un
    servidor de impresión conocido): si no vale, 400 «… Elíjala de la lista.».
  - LA REGLA pura `ReglaReimpresionBultos` (`PreparacionAlmacen/ReimpresionBultosReposicion.cs`): `Elegir` (todas por orden o la del bulto; 404
    «La reposición 81797 no tiene etiquetas de bulto.» / «… no tiene el bulto 4: tiene 3 bultos.»), `Mensaje` (200: «3 etiquetas mandadas a
    \\RDS2016\etiquetas2. Si no sale ninguna, revise la impresora (papel, cinta, luz roja) o elija otra y vuelva a reimprimir.»), `MensajeFallo`
    (502 «No se han podido reimprimir las etiquetas de la reposición 81797 en X: motivo. Pruebe otra vez o elija otra impresora.»; ya no dice
    «están creados») y `MensajeSinImpresora` (502 «… el usuario Y no tiene impresora de etiquetas (parámetro ImpresoraCodBarras). Elija una
    impresora de la lista y vuelva a reimprimir.»).
  - Nunca crea, renumera ni borra bultos ni toca FechaLectura (no llama a `Reemplazar`; un test con el repositorio estricto lo vigila). Cada
    etiqueta sale con su «bulto 2/3» de siempre.
  - Rastro en Modificaciones (`RastroReimpresionBultosSql`): Tabla «ReposicionBultosReimpresos», Anterior = número de traspaso, Usuario = quien
    reimprime, Nuevo = JSON {Empresa, Traspaso, Bultos ["R81797-2"], Impresora, ImpresoraElegida, Impresa, Error}; también cuando Windows no
    acepta el trabajo. Si el rastro falla: ELMAH y la etiqueta sale igual. Sin script de BD.
- `GET api/Reposiciones/Bultos/Impresoras?empresa=1` → [{Almacen «ALG»|«REI»|«ALC»|null, Nombre, Impresora, EsLaDelUsuario}]: la misma lista que
  GET api/Almacen/EtiquetasProducto/Impresoras (`ReglaImpresoraEtiquetas.Lista`) pero para cualquiera identificado (las tiendas reimprimen sus
  bultos; aquella pide Almacén/Dirección). Literal antes que `Bultos/{codigo}` en el enrutado.
- Gemelas: Nesto y Ariadna, «Reimprimir» con desplegable de impresora (por defecto la suya) y, opcional, el número de bulto; enseñar `Mensaje`.
- NestoAPI#847 («reimprimir no debe crear otro envío»): es del reparto propio (etiqueta RP), no de estos bultos, y su parte 1 ya está hecha
  (930f5bf1 409 ENVIO_REPARTO_PROPIO_REPETIDO en POST/DesdePedido; 2f4daf14 en el PUT de un pendiente; d428d815 sin etiqueta RP en recogidas y
  cobros). Queda abierta por la parte 2 (la Zebra de la primera etiqueta del día: registro de impresión del servidor), que no es de código.

### Descartar una reposición en preparación (Carlos, 02/12/26)
- Caso: la reposición especial de Faby de Alcobendas a Algete (169 líneas, POST …/Exceso) que la tienda dejó para otro día. Mientras existió,
  la puntual daba «Primero envía la de hoy.» (se bloquea con CUALQUIER línea en preparación, aunque esté a 0) y la API no tenía cómo quitarla:
  se borró con `Scripts/OneShot_20261202_ReposicionFabyALC_Borrar.sql`. Decisión de Carlos: «Descartar esta reposición» para la tienda,
  Almacén y Dirección, «pero comprobar si está a medias; en ese caso que lo confirmen bien».
- `DELETE api/Reposiciones/EnPreparacion?origen=ALC&empresa=1&motivo=…&confirmarAMedias=false&productosLeidos=12&unidadesLeidas=37`
  (todo por la query string, como los demás DELETE de la API; `[FromUri] PeticionDescartarReposicionDTO`). → 200 `ResultadoDescartarReposicionDTO`
  {Empresa, Origen, Destino, LineasBorradas, Unidades, AMedias, ResumenAMedias, CabecerasCerradas, Mensaje «Reposición de Alcobendas a Algete
  descartada: 169 líneas, 359 unidades.»} y «haCambiado» al grupo Reposiciones:{tienda}. 400 sin motivo (≤ 500) o con leídos negativos; 403 de
  usted si no es de la tienda (AlmacénPedidoVta = origen; desde un origen con ubicaciones, no), Almacén, Dirección o Informática (`PuedeEscribir` +
  Informática); 404 si no hay ninguna; 409 si cambia mientras tanto.
- **A medias** (LA REGLA pura `ReglaDescartarReposicion`, `Reposiciones/DescartarReposicion.cs`): la pantalla manda cualquier `ProductosLeidos` o
  `UnidadesLeidas` > 0, o alguna línea está bajada a 0 (lo único que la API ve: las líneas nacen con cantidad; una bajada sin llegar a 0 no deja
  rastro). Sin `ConfirmarAMedias`: 409 `ConflictoReposicionAMediasDTO` {Codigo «REPOSICION_A_MEDIAS», Message/Mensaje «Esta reposición está a medio
  preparar: tiene 12 de 169 productos ya leídos (37 unidades). Si la descarta, se pierde lo leído. Confírmelo expresamente.», Resumen, Origen,
  Destino, Lineas, Unidades, LineasBajadas, ProductosLeidos, UnidadesLeidas} y no borra nada.
- **Dónde están las lecturas al preparar una reposición de tienda: NO en la API.** Nesto las tiene en memoria (`_leidasPorLinea`, «Leídas 0 de 1»,
  «Faltan N unidades por leer») y Ariadna en un borrador de la PDA (`recepciones-sin-terminar.json`, tipo «ENVIO-REPO2», documento
  «{origen}-{NºOrden mínimo}»). `PreparacionEscaneos` solo recibe lecturas de traspasos con número (recoger en Algete, recibir); los bultos R{n}
  y sus fotos piden número; las etiquetas de producto no quedan enlazadas a la reposición. Por eso la pantalla manda lo que lleva leído.
- De verdad, en UNA transacción (el contexto del repositorio): (1) origen con ubicaciones: `DevolverSobrante(…, 0)` de cada línea (como bajarla a
  0); (2) DELETE con EXACTAMENTE el WHERE de `SQL_LINEAS_EN_PREPARACION` (un test lo compara; nunca nada con NºTraspaso) y 409 si no borra las
  mismas que leyó; (3) la cabecera abierta de `ReposicionesTraspasos` de la ruta (sin número, sin preparar, sin Omitida, creada desde la fecha de
  la línea más antigua): Omitida = «Descartada por X el 02/12 10:15: motivo» (sin la columna, se borra); así no la numera el siguiente Terminar,
  no «cubre» el viaje y, si era del job, el job da el día por tratado (se puede relanzar a mano); (4) Modificaciones Tabla «ReposicionDescartada»,
  Anterior «Reposicion ALC->ALG 2026-12-02 10:15», Nuevo = JSON {Motivo, Lineas, Unidades, AMedias, ResumenAMedias, ConfirmadaAMedias,
  ProductosLeidos, UnidadesLeidas, CreadaPor, CreadaDesde, Cabeceras, Productos [{Producto, Cantidad, Destino}]} para poder rehacerla. No toca
  stock: en preparación nada se ha contabilizado (solo Terminar llama a prdExtrProducto). Sin script de BD.
- `GET api/Reposiciones/EnPreparacion`, ADITIVO: `PuedeDescartar` (para quien llama), `AMedias` y `ResumenAMedias` (lo que la API ve: líneas a 0).
  El job y `Puntual/Estado` no cambian: sin líneas, la puntual queda libre.
- El script del 02/12 dejó ABIERTA la cabecera de la de Faby (no tocó ReposicionesTraspasos). Efecto: la siguiente de la ruta creada por la API trae
  la suya, más reciente, y es la que se numera; el job solo la tomaría como «cubierta» para cortes anteriores a su creación. Se cierra con
  `Scripts/OneShot_20261202_ReposicionFabyALC_CabeceraHuerfana.sql` (solo si ALC no tiene nada en preparación).
- Gemelas: Nesto y Ariadna («Enviar reposición»): botón «Descartar esta reposición» si `PuedeDescartar`, pedir el motivo, mandar lo leído y, con el
  409, enseñar `Mensaje` y repetir con `confirmarAMedias=true`. Ariadna puede borrar su borrador «ENVIO-REPO2» de esa reposición.

### Reposición del exceso de una tienda (sugerencia 1429, Manuel, 26/11/26)
- Una tienda (REI, ALC) devuelve a Algete lo que le sobra de una familia sin ir producto a producto (caso: esmaltes de Faby en Alcobendas).
  `POST api/Reposiciones/Exceso?ensayo=true` (ensayo por defecto: solo calcula) {Empresa, Origen REI|ALC, Destino? (ALG; distinto del origen),
  Familia (código o nombre, sin mayúsculas ni relleno), Grupo, Subgrupo, Productos[] (≤ 1000)}; sin ningún filtro → 400 (nunca «todo el almacén»).
  → {Ensayo, Origen, Destino, Lineas [{Producto, Nombre, Familia, NombreFamilia, Stock, EnOtraReposicion, Pendiente, StockMaximo, SinMaximo, Exceso}],
  NumeroLineas, TotalUnidades, LineasSinMaximo, Reposicion, Mensaje «Se mandarían 418 unidades de 183 referencias de Alcobendas a Algete. De ellas, N sin
  máximo puesto en la tienda, que se devuelven enteras.»}.
- LA REGLA (pura) `ReglaExcesoReposicion` (`Infraestructure/Reposiciones/ExcesoReposicion.cs`): exceso = min(Stock − StockMaximo, Stock − Pendiente), solo
  si > 0. Máximo = el «Stock Máximo (actual)» de la ficha (`ControlesStock.StockMáximo` de la empresa y el ORIGEN; no el sugerido); SIN fila = máximo 0
  (Carlos 26/11/26): entra con todo lo disponible y `SinMaximo` = true. Ficticios fuera; lo anulado (Estado < 0) NO se excluye (es lo que conviene
  devolver). Orden familia y nombre; más de 500 líneas → 400 de usted con cuántas salen y «acote el filtro».
- Lectura: UNA consulta NOLOCK (`LectorExcesoReposicionSql`) con el MISMO criterio que prdRellenarReposicionStock2 (su bloque «forzar envío de excedentes de
  una familia», `Scripts/Issue577_PropuestaReposicionSinBloqueo.sql`): Stock = ExtractoProducto del origen (empresa, su espejo y la 4) − lo comprometido
  para salir sin contabilizar (en preparación en el DiarioSalidaRep del origen o salida numerada; sale aparte en `EnOtraReposicion`); Pendiente =
  LinPedidoVta -1..1 del origen (empresa y espejo, sin el pedido 724488). Solo productos con Stock > 0.
- Permisos (también en el ensayo): cliente de la tienda online 403; `PermisoRellenarReposicionManual` («UsuariosRellenarReposicionManual») y
  `IServicioPreparacionReposicion.PuedeEscribir` (la gente de la tienda por AlmacénPedidoVta, Almacén o Dirección), los de POST api/Reposiciones.
  De verdad: `IServicioPreparacionReposicion.Crear` con las líneas calculadas (el mismo camino; sus 409 tal cual: otra en preparación, inventario en
  curso); queda en preparación en la tienda hasta Terminar. Sin exceso: 200 con Lineas vacía, «No hay exceso…», nada creado.
- **Filtros flexibles (Manuel 26/11/26: «solo los esmaltes tradicionales», «más de X unidades», «sin ventas en el último año»)**: opcionales y
  combinables (Y) con los de siempre: `TextoNombre` (el nombre lleva TODAS sus palabras, sin mayúsculas; también es filtro de selección),
  `TextoNombreExcluir` (fuera si lleva CUALQUIERA de sus palabras: «PERMANENTE»), `StockMinimo` (Stock > N, el de la línea), `SinVentasEnMeses` 1..60
  (ninguna línea de venta Estado ≥ 2 y Cantidad > 0 de ese producto en la TIENDA de origen, empresas del stock 1/espejo/4, con `[Fecha Albarán]` en esos
  meses; nunca vendida = entra) y `DejarEnTienda` (sustituye al máximo de la ficha: exceso = min(Stock − Dejar, Stock − Pendiente); entonces
  `LineasSinMaximo` = 0). Sigue haciendo falta un filtro de selección (familia, grupo, subgrupo, productos o TextoNombre); como mucho 10 palabras.
  Respuesta: `Filtros` («Filtros: familia FABY; el nombre lleva «ESMALTE»; el nombre no lleva «PERMANENTE»; más de 3 unidades en la tienda; sin ventas
  en Alcobendas en los últimos 12 meses; se dejan 2 unidades de cada referencia en la tienda.») y, si se pidió `SinVentasEnMeses`, `UltimaVenta` en cada
  línea (null = no consta). Todo en LA REGLA (`PasaFiltros`, `TextoFiltros`) y, para no leer de más, también en la MISMA consulta (LIKE con ESCAPE '!',
  `@stockMinimo`; la CTE `ventas` solo si se pide).

### Recordatorio de las diferencias de reposición sin resolver (NestoAPI#634, lo último de la issue, 01/12/26)
- La issue: «Si pasan N días sin resolver, recordatorio (configurable)»; no dice N. Job `reposiciones-diferencias-sin-resolver`
  (`RecordatorioDiferenciasReposicionJobsService`, L-V 8:50 hora local; en festivo de Algete no hace nada, `JobsFestivos.SaltarSiFestivo`).
- LA REGLA (pura) `ReglaRecordatorioDiferenciasReposicion` (`Reposiciones/RecordatorioDiferenciasReposicion.cs`): entran las Pendientes SIN discusión
  abierta (las «En discusión» de #906 no: tienen su plazo, su recordatorio y la decisión automática; salen aparte en `EnDiscusion`) con N o más días
  laborables ENTEROS desde la recepción (sin contar ni el de la recepción ni hoy; sin fines de semana ni festivos de Algete: recibida el lunes, con N = 2
  sale el jueves). N = ParametrosUsuario «(defecto)», empresa 1, `Reposiciones.DiferenciasRecordatorioDias` (1..30; sin fila o mal escrito, 2).
- A quién: los mismos que el aviso de la recepción (`AvisadorReposiciones`): quien la preparó, el grupo Almacén y, si el origen es una tienda, su gente
  (AlmacénPedidoVta); con dominio, sin repetir, sin los «(…)». UN aviso por persona con todas las suyas (título «Tiene 3 diferencias de reposición sin
  resolver desde hace 2 días laborables o más», una línea por diferencia y el pie «Compruébelas en el almacén de origen y resuélvalas en la lista
  «Diferencias de reposición» de Nesto o de Ariadna.»), a la campana de Nesto y al buzón de Ariadna (sin dominio), Tipo
  `RecordatorioDiferenciasReposicion`, `Datos["vista"] = "DiferenciasReposicion"` (abre la lista, como el aviso de la recepción).
- Repetición, calcada de `autorizaciones-pedido-pendientes` (Nesto#657): cada diferencia UNA vez por día mientras siga pendiente; rastro en
  Modificaciones (Tabla `DiferenciaReposicionRecordada`, Anterior «Diferencia 12 2026-12-03», Nuevo = JSON con los avisados). Un aviso que falla va a
  ELMAH y no frena el resto ni el rastro. Sin script ni tabla nuevos.
- `GET api/Reposiciones/Diferencias/Recordatorio?almacen=&empresa=1` (solo lectura: no manda ni apunta) → {Fecha, DiasLaborables, EsLaborable,
  Diferencias [{Id, Traspaso, Origen, Destino, Producto, Descripcion, Enviado, Leido, Diferencia, FechaRecepcion, Preparador, DiasLaborablesSinResolver,
  Linea, Destinatarios}], Avisos [{Usuario, Titulo, Cuerpo, Diferencias}], YaRecordadasHoy, EnDiscusion, Enviado=false}. Permisos de la lista
  (Almacén y Dirección, todas o las de un almacén; los demás, solo las de su AlmacénPedidoVta; otro, 403).

### Bultos de una reposición: no se cambian si alguno va en una furgoneta (NestoAPI#645, Carlos 26/11/26)
- `POST api/Reposiciones/{n}/Bultos` (`ServicioBultosReposicion.Crear`, `PreparacionAlmacen/BultosReposicion.cs`) rehace los bultos R{n}-{b}: 409 si alguno
  se ha leído al recibir (como siempre) y, además, si alguno tiene como último movimiento Cargado o Recogido en RepartoBultosMovimientos (LA REGLA
  `ReglaBultosReposicionEnFurgoneta`, sobre el núcleo `CandadoFurgonetaEnvio.EnFurgoneta`; lectura `LectorFurgonetaReposicionSql` por NumTraspaso y TipoCodigo
  R): 409 {Message «No se puede cambiar el número de bultos: la reposición 81010 la lleva Andre en la furgoneta desde las 9:42 (R81010-1). Que la descargue
  o la entregue primero.»} antes de tocar nada ni imprimir. Sin el script de #772 o si la lectura falla (ELMAH), como antes.

### Producto de otra reposición al recibir: «¿lo cuento en esa?» (NestoAPI#645 corte 2, decisión 4 de Carlos del 15/10/26; hecho el 01/12/26)
- Caso: Paloma metió los dos productos de la reposición PUNTUAL dentro de la caja de la AUTOMÁTICA (ALC→ALG) y Andre se equivocó al darla de entrada.
- **Hoy (sin cambios por defecto)**: `POST api/Almacen/Recepciones/REPO/{traspaso}/Lecturas` apunta CUALQUIER producto (no valida contra lo enviado);
  al Terminar, lo que no venía es «Ajeno»: entra en el destino como lo leído y queda como diferencia (#634) avisando al origen. Eso sigue igual.
- **Aviso, ADITIVO**: la respuesta de ese POST (`LecturasRecepcionEnCursoDTO`) lleva `OtraReposicion` (null si no hay; solo en el POST, no en GET ni
  DELETE; solo REPO). Salta con la PRIMERA lectura del POST (en orden; producto y cantidad > 0) cuyo producto (ya traducido de su EAN) NO es de la
  reposición que se recibe (ni pendiente en su diario ni dado de alta en una recepción en parte suya) y SÍ está pendiente en otra con el MISMO origen
  (Delegación de las filas de entrada) y destino, ya salida (`SalidaReposicionSql.YA_HA_SALIDO`) y con pendiente = lo que sigue en el diario − lo ya
  leído en SU recepción en curso > 0. Varias: la más antigua (fecha de envío y traspaso menor). Conservador (decisión 01/12/26): un producto que SÍ es
  de esta reposición y se lee de más NO salta (lo normal es haberlo contado dos veces; sigue siendo la diferencia «de más» de siempre).
  UNA consulta por POST (`RepositorioOtraReposicionSql.SQL_CANDIDATAS`, ≤ 20 productos; PreExtrProducto es pequeña, lo demás por clave). Si falla:
  ELMAH y null (la lectura ya está apuntada). LA REGLA pura: `ReglaOtraReposicion` (`PreparacionAlmacen/OtraReposicionRecepcion.cs`).
  `OtraReposicion` = {`Documento` «81011», `Tipo` «Puntual»|«Automatica»|otra herramienta|null (sin cabecera ReposicionesTraspasos), `EsPuntual`,
  `Origen` «ALC», `Destino` «ALG», `Producto`, `CantidadPendiente`, `IdCliente` (el de la lectura que lo hizo saltar), `Texto` «Este producto es de la
  reposición puntual 81011; ¿lo cuento en esa?» (automática: «…de la reposición automática 81010…»; sin tipo: «…de la reposición 81009…»)}.
- **Mover («cuéntalo en esa»)**: `POST api/Almacen/Recepciones/REPO/{traspaso}/Lecturas/Mover?almacen=ALG&empresa=1` {`IdCliente` (el de
  OtraReposicion), `Documento` «81011», `Dispositivo`? (si no, cabecera X-Dispositivo)} → 200 `ResultadoMoverLecturaRecepcionDTO` {`Movida`
  (false = reintento, no se ha movido nada otra vez), `Producto`, `Cantidad`, `Documento`, `Texto` «Contado en la reposición puntual 81011.» / «Ya estaba
  contado en…», `Lecturas` (lo en curso de ESTA, como el GET), `LecturasOtra` (lo en curso de la OTRA)}. Con `Movida`, SignalR «ha cambiado» a los
  equipos de las DOS recepciones. Errores: 400 (no es REPO, falta IdCliente, Documento no numérico o el mismo, la otra no lo tiene pendiente del mismo
  origen —la misma consulta que el aviso—, la lectura es una etiqueta o un apunte que quita); 403 sin permiso de recibir en ese almacén (los mismos
  que …/Lecturas: AlmacénPedidoVta = el destino); 404 sin la tabla o si esa lectura no está en este almacén; 409 si es de otra reposición, ya no está
  en curso (terminada o descartada) o ya se quitó a mano.
- Cómo mueve (la tabla es de apuntes y no se borra ni se reescribe: es la constancia de lo leído): en UNA transacción, un apunte −cantidad en ESTA
  (quien lo mueve, ahora) y +cantidad en la OTRA (abriendo su recepción en curso si no la tiene, como un GET; con el usuario, el dispositivo y la fecha
  de la lectura original). Los dos con IdCliente DERIVADO del de la lectura (`ReglaMoverLectura.IdQuitar/IdPoner`, MD5): un reintento lo ve hecho y
  el índice único lo garantiza también con dos peticiones a la vez. La lectura original se lee con UPDLOCK; LA REGLA pura `ReglaMoverLectura.Decidir`.
- **Etiqueta del bulto (corte 1) — decisión 01/12/26**: mover NO toca la regla de la etiqueta. La reposición que se recibe sigue exigiendo su etiqueta
  al terminar (el producto venía DENTRO de su caja, cuya etiqueta se leyó), y la OTRA también la suya cuando se termine: no hay ningún camino nuevo para
  terminar una reposición sin leer su bulto. (La duda de la otra reposición sin caja física la resolvió Carlos el 02/12/26: ver la viñeta siguiente.)
- **Sin caja física: terminarla SIN etiqueta (decisión de Carlos, 02/12/26)**. SOLO este caso exacto; en cualquier otro, «manda el bulto» como siempre.
  LA REGLA pura `ReglaSinCajaFisica.Evaluar` (`PreparacionAlmacen/SinCajaFisicaRecepcion.cs`): la reposición tiene bultos, no hay ninguna etiqueta
  vigente leída (suma > 0) y TODO lo leído vigente llegó MOVIDO desde otra reposición: por producto, la suma de los apuntes no pasa de lo que llegó
  movido (lo propio leído y quitado, neto 0, no cuenta; una unidad propia de más, sí), queda algo y, al terminar, cada producto de `Lecturas` está
  cubierto por lo movido. «Movido» = apunte con IdCliente = `ReglaMoverLectura.IdPoner(original)`: la consulta (`SinCajaFisicaSql.SQL_ORIGINALES`)
  trae como candidatas las lecturas de OTRAS reposiciones del mismo almacén con el mismo producto, cantidad y fecha (el «poner» las copia) y la regla
  lo confirma con el hash. Lo en curso: el IdRecepcion de la solicitud o, si no tiene lecturas, el en curso. Solo se consulta lo original si puede
  ser el caso (sin etiqueta y con algo leído).
  - **GET** `api/Almacen/Recepciones/REPO/{traspaso}` (`RecepcionDTO`, ADITIVO; `ExigeEtiqueta` sigue a true): `SinCajaFisica` (bool),
    `TextoSinCajaFisica` «Esta reposición no tiene caja propia: todo su contenido llegó en la caja de la reposición 81011. Se puede terminar sin leer
    su etiqueta.» (varias: «…en las cajas de las reposiciones 81011 y 81012…»; null si no) y `ContenidoEnReposiciones` ["81011"] (null si no). Solo
    se mira con `ExigeEtiqueta` (interfaz `ICompletaSinCajaFisica`, en `ServicioRecepciones.LeerEsperado`; no en las demás llamadas a LeerEsperado).
    Si falla la lectura: ELMAH y false.
  - **Terminar** (`POST api/Almacen/Recepciones/REPO/{traspaso}/Terminar` de siempre, `CodigosBulto` vacío): en vez del 400 «Lea la etiqueta…», recibe; en la MISMA transacción apunta en
    `Modificaciones` Tabla «ReposicionSinCajaFisica», Anterior = traspaso, Usuario = quien termina (Fecha la de la BD), Nuevo = JSON {Traspaso,
    Motivo «todo su contenido llegó en la caja de la reposición 81011», Reposiciones, Bultos, Almacen, IdRecepcion, Dispositivo, Parcial}. No marca
    bultos leídos (no se leyó ninguno). `ResultadoTerminarRecepcionDTO.SinCajaFisica` = true y en `Avisos` «Terminada sin leer su etiqueta: todo su
    contenido llegó en la caja de la reposición 81011.». Después de confirmar (no en ensayo ni reintento), señal de calidad INFORMATIVA
    `ReposicionSinCajaFisica` (`docs/claude/calidad-kpi.md`). Sin script de BD.
  - Nesto y Ariadna: con `SinCajaFisica` en el GET, no pedir la etiqueta y enseñar `TextoSinCajaFisica`; terminar como siempre sin `CodigosBulto`.
- Señal de calidad: `ProductoDeOtraReposicion` en dbo.CalidadEventos (`docs/claude/calidad-kpi.md`), una por lectura movida (el reintento no). Sin script.
- Nesto («Recibir reposición», `ServicioRecepcionReposiciones.GuardarLecturas`) y Ariadna (Recibir) ya llaman al POST …/Lecturas: el campo nuevo se
  ignora hasta que lo pinten. Gemelas: preguntar con `Texto` al recibir `OtraReposicion` != null y, si dice que sí, llamar a …/Lecturas/Mover y pintar
  `Lecturas` (y avisar si `Movida` es false). Sin script de BD.

### Diferencias de reposición «En discusión» y quién pierde (NestoAPI#906, sugerencia 1433, Carlos 25/11/26: decide el sistema, no Dirección)
- Solo FALTAS pendientes: el ORIGEN (permiso de resolver) abre `POST api/Reposiciones/Diferencias/{id}/Discusion` {Comentario obligatorio}; campana al
  destino (tipo `DiscusionDiferenciaReposicion`); plazo ParametrosUsuario «(defecto)» `Reposiciones.DiscusionPlazoHoras` (48), recordatorio 24 h antes.
  El destino (su gente, Almacén, Dirección) contesta `…/Discusion/Respuesta` {Respuesta LoHeEncontrado|NoEsta, Comentario?}: «Lo he encontrado» = la
  resolución ErrorRecepcion de siempre (error RECONOCIDO del destino); «No está» o plazo vencido (job `reposiciones-discusiones-diferencias`, cada hora 8-21)
  → decide LA REGLA (pura) `ReglaImputacionDesacuerdo` (`DesacuerdoDiferenciasReposicion.cs`), por unidad (nunca se parte): 1) prueba: lo no leído por
  ESCÁNER al preparar (PreparacionEscaneos REPO PICK/PACK SCAN; lo tecleado no cuenta) → origen; lo leído con TODOS los bultos R{t}-{n} leídos al recibir
  (ReposicionesBultos.FechaLectura) o «Entregado» (RepartoBultosMovimientos) → destino; 2) si no, peor indicador de errores demostrados (12 meses); 3)
  empate o sin datos: alternancia por pareja (la primera, al origen). Resolución nueva «Desacuerdo» (no elegible en Resolver) y la baja por el cauce de
  siempre (_ErrRepo, `PlanStockDesacuerdo`: textos «Desacuerdo de reposición N (pérdida|llegó|no vuelve|vuelve)») en el almacén imputado; interruptor de
  ajuste apagado = no toca stock. Si el origen resuelve como siempre con la discusión abierta: Acordada (Confirmada/NoEstaba = error reconocido del origen).
- Errores demostrados (`ReglaIndicadorErrores`): ErrorRecepcion y Sobraba → destino; Confirmada y NoEstaba → origen; en desacuerdos solo el paso Prueba o la
  verdad. `GET …/Diferencias/Indicador?meses=12` (Dirección, Informática, Almacén; también por usuario). `GET …/Diferencias/Discusiones?almacen=&soloAbiertas=`.
- Datos para un modelo (en sombra): `dbo.DiferenciasReposicionDiscusiones` + `dbo.DiferenciasReposicionImputaciones` (una fila por unidad con rasgos, decisión
  y verdad; `Scripts/Issue906_DiferenciasReposicionDiscusiones.sql`, amplía la CHECK de Resolucion; sin él, 503 y todo como antes). Job `reposiciones-desacuerdos-verdad`
  3:35 (cola «indicadores»): inventario contabilizado posterior con sobrante ≥ unidades en origen O destino (`ReglaVerdadInventario`: cada fila gasta una vez;
  en los dos, no decide; no pisa) → ErrorDemostradoDe/Inventario, ReglaAcerto; si contradice, campana a Dirección, sin deshacer. `GET …/Diferencias/Verdad?meses=24`
  (Dirección/Informática). Modelo preparado sin implementar (`ModeloImputacionDesacuerdo`, interruptor `Reposiciones.DesacuerdoQuienManda`, hoy siempre la regla).
- **Foto por bulto al ENVIAR (Carlos 24 y 26/11/26, «evitará disputas»)**: `POST api/Reposiciones/{traspaso}/Bultos/{bulto}/Foto?empresa=1` {FotoBase64}
  (JPEG, 4 MB, la regla de `FotoMozoAvisoFicha.Leer`) → 200 {Bulto «R81463-2», Ruta, Fecha, Usuario}; sustituye a la anterior (las viejas siguen en el blob
  «bultos», `reposiciones/{empresa}/{traspaso}/bulto-{n}-{guid}.jpg`). Quien prepara la reposición (`PuedeEscribir` del origen: su gente, Almacén, Dirección);
  400 sin foto o no JPEG; 403; 404 si el bulto no existe; 503 sin el script o sin el blob. `GET …/Foto[?soloEnlace=true]`: redirige al enlace de 15 min (o
  {Url}); el origen, el destino, Almacén, Dirección e Informática; 404 sin foto. `dbo.ReposicionesBultosFotos` (una fila por bulto,
  `Scripts/Issue906_ReposicionesBultosFotos.sql`; aparte de ReposicionesBultos porque esa se rehace: una foto anterior a la creación del bulto no cuenta).
  `TieneFoto` en los bultos de `GET …/{traspaso}/Seguimiento` y `Bultos` [{Codigo, Bulto, TieneFoto}] en cada `DiscusionDiferenciaDTO` (GET Discusiones, abrir y
  responder; una lectura para todas). `ServicioFotosBultosReposicion` (`Reposiciones/FotosBultosReposicion.cs`). La regla de quién pierde NO la usa todavía;
  sin interruptor de obligatoria (la issue propone empezar opcional). Gemelas: Ariadna y Nesto («Enviar reposición»: foto antes de cerrar cada bulto; ver fotos en
  Diferencias y Recibir).

### Excepciones del calendario de reposiciones (NestoAPI#867, 16/11/26)
- `dbo.ReposicionesCalendarioExcepciones` (fuera del EDMX, `Scripts/Issue867_ReposicionesCalendarioExcepciones.sql`; sin ella todo como antes y los
  endpoints 503): una fila por empresa + origen + destino + día de LLEGADA, Tipo `SinReposicion` (quita ese día) o `ReposicionExtra` (añade uno, con
  HoraCierre/LaborablesAntelacionCierre/HoraLlegadaHabitual). LA REGLA: `ReglaCalendarioReposiciones.ViajesDelDia` (pura); la usa
  `CalculadoraFechaReposicion` (próxima llegada, fechas de entrega, cortes del job: un día quitado ni se rellena ni avisa «fuera de plazo»). Una extra
  solo cuenta en una ruta con alguna fila activa; festivos y días sin reparto propio siguen mandando. Caché `ExcepcionesCalendarioReposiciones`
  (5 min, `Invalidar` al escribir; la calculadora la lee sola si no se le inyectan).
- `GET/POST api/Reposiciones/Calendario/Excepciones` (de hoy en adelante; POST = crear o cambiar por la clave) y `DELETE …/{id}`, con el permiso de
  PUT Calendario. 400: fecha pasada, quitar un día que el calendario no tiene (o festivo), extra en un día que sí tiene o con otra antelación; 409 si
  la hora de cierre del viaje afectado ya ha pasado. Rastro en Modificaciones. Nesto: sección «Excepciones» en la ventana del calendario.

### Festivos en tabla (NestoAPI#779, 04/11/26)
- `GestorFestivos.EsFestivo` (remesas, fechas de entrega, picking, `JobsFestivos`, avisos…) lee los festivos del año de
  `CalendarioFestivos.DelAnio`: tabla `dbo.Festivos` (Fecha, Tipo, Descripcion, Usuario, FechaModificacion; fuera del EDMX;
  `Scripts/Issue779_Festivos.sql`), caché de 10 min, `Invalidar` al escribir. Tipos = enum `TipoFestivo`; las reglas por delegación no cambian.
- Por qué «Algete» NO cuenta para ALG (Carlos 04/11/26): en Algete unos empleados cogen las fiestas de Algete y otros las de Madrid, pero el
  almacén abre; Algete solo cierra en nacionales y autonómicas. Reina cierra en las locales de Madrid y Alcobendas en las de Alcobendas.
- Respaldo: sin tabla → la lista del código (`FiestasDelCodigo`, sin ELMAH); tabla sin filas del año → ELMAH una vez por año y la
  lista del código de ese año (o nada). La lista del código se quita cuando la tabla esté en producción.
- `GET api/Festivos?anio=`, `POST api/Festivos`, `DELETE api/Festivos/{fecha}/{tipo}` (escribir: Administración/Dirección/Informática).
  Job `festivos-sin-cargar` (día 1 de cada mes; en diciembre mira el año siguiente) avisa a Dirección (campana + correo).
- **Día sin reparto propio (NestoAPI#841, 09/11/26)**: tipo `RepartoPropio` (no sale la furgoneta). NO es festivo de ningún almacén
  (`EsFestivo(fecha, ALG/REI/ALC)` lo ignora); `GestorFestivos.EsDiaSinRepartoPropio` y LA REGLA del reparto propio
  `GestorFestivos.EsFestivoRepartoPropio` (= `EsFestivo(fecha, GestorFestivos.REPARTO_PROPIO)`: festivo de Algete o sin reparto).
  Frena AT/16 (fecha de entrega, picking de rutas internas, RP, paradas), las llegadas de reposición (`CalculadoraFechaReposicion`) y el
  aviso de las 22:00 de la furgoneta. Lo dan de alta también Almacén (solo ese tipo; no hay grupo «Logística» en el dominio, Carlos 09/11/26). Requiere `Scripts/Issue841_FestivosRepartoPropio.sql` (CHECK).

### Años disparatados en el calendario (12/11/26)
- `CalendarioFestivos.DelAnio` de un año anterior a 2000 o de más de 5 por delante del actual (`EsAnioDisparatado`: las centinela 31/12/2099,
  2100…) → sin festivos, sin ELMAH y sin leer la tabla (los fines de semana siguen contando). El aviso del año que viene sin cargar no cambia.
  Las fotos de `fechas-entrega-fotos-sombra` guardan esas fechas como «sin fecha» (`ReglasFotosFechaEntrega.SinFecha`).

### Un aviso por reposición de lo que llega sin etiqueta (novedad 1797, 28/12/26)
- Antes, cada «Sin etiqueta» avisaba al momento, producto a producto. Ahora se apunta y sale UN aviso al terminar de recibir la reposición, en el
  mismo punto que «lo recibido no coincide con lo enviado» (`OrigenRecepcionReposiciones.Terminar`, después de confirmar): «Reposición N (ALG → REI): 3
  productos llegaron sin etiqueta o con un código que no se lee», una línea por producto y caso (hasta 25 y «… y K más»). Ni en una recepción en parte (sale
  todo al terminar la entera), ni en un ensayo, ni si ya estaba terminada. Si no se termina nunca desde la API, no hay aviso.
- Dónde se apunta: Modificaciones, Tabla `SinEtiquetaPorAvisar`, Anterior = `empresa|ALMACÉN|REPO|traspaso`, Nuevo = el apunte en JSON
  (`RepositorioSinEtiquetaPorAvisarSql`; se leen los de 90 días). Sin tabla nueva. Los de una lectura descartada («Descartar lo leído») no cuentan, por su
  IdRecepcion. Si no se puede apuntar, se avisa al momento, como antes.
- A quién, igual que antes: al origen y a quien la preparó, solo lo que no tiene código; al grupo Compras, todo. A cada persona, un aviso: quien es de los
  dos recibe el de Compras (`IAvisadorSinEtiqueta.AvisarAlTerminar`). Las muestras (MMP) siguen sin avisar a nadie.
- La respuesta del POST dice «se avisará a Algete y a Compras al terminar la recepción»; `Avisados` son los que se avisarán.
- Interruptor ParametrosUsuario «(defecto)» `Reposiciones.AvisoSinEtiquetaAgrupado`: sin fila = encendido; `0` = al momento y por producto. Lo ya apuntado
  se avisa al terminar aunque se apague después.
- Para no recibir estos avisos sin salir del grupo: `Avisos.NoRecibir` (`plataforma-avisos.md`).
- Tests: `SinEtiquetaAgrupadoTests`, `OrigenesRecepcionTests` y `CaminosTodoONadaLocalDbTests.SinEtiquetaPorAvisar_…`.
