# Prepagos: que no se pierdan ni se toquen

Tabla `dbo.Prepagos` (Id, Empresa, Pedido, Importe, Factura NULL hasta facturar, CuentaContable, ConceptoAdicional, Usuario,
FechaModificacion, FechaCobro #860 fuera del EDMX). Un prepago es dinero YA cobrado que cuelga de un PEDIDO y se contabiliza cuando ese
pedido se factura (`prdCrearFacturaVta`, asiento propio con `FechaCobro` y `CuentaContable`).

## El prepago sigue a las líneas (medida 1, Carlos/Dirección 01/12/26)
- Caso: el 01/12/26 había 34 prepagos sin facturar en pedidos sin ninguna línea viva (16 de cobros propios, 5.513 €): al unir o agrupar,
  las líneas se fueron a otro número y el prepago se quedó en una cabecera muerta, sin contabilizarse nunca. Los anteriores al 01/11/26 los
  borra `Scripts/OneShot_20261201_Prepagos_BorrarHuerfanosAnterioresNov26.sql` (repo principal; banco cuadrado hasta el 31/10).
- LA REGLA (pura, `ReglaPrepagosSiguenLineas`, `Infraestructure/PedidosVenta/PrepagosSiguenLineas.cs`): si la operación deja el pedido de
  ORIGEN sin ninguna línea viva (estados −1 a 2) y tiene prepagos sin facturar (Factura NULL, Importe ≠ 0; un negativo también es dinero),
  pasan ENTEROS al pedido de DESTINO. Si el origen conserva alguna línea viva, se quedan. Con varios destinos (`ElegirDestino`): al que se
  lleva más importe, a igualdad el de número menor; nunca se parte un prepago (hoy ningún camino tiene varios destinos, ver abajo).
- Mover (`TrasladoPrepagos.SiQuedaSinLineas`, SQL con el contexto de quien llama, DENTRO de su transacción) = `UPDATE Prepagos SET Pedido`,
  nunca la Empresa, y el CONCEPTO NO se toca (lleva el pedido original, y la idempotencia de #849/#436/#864 busca por él). Rastro en
  `Modificaciones` (Tabla «Prepagos»: Anterior = Id, empresa, pedido, importe, cuenta, concepto; Nuevo = pedido destino y motivo; Usuario).
- Idempotencia de los cobros, ahora por empresa + concepto en CUALQUIER pedido (`ServicioPagos.ApuntarPrepago`, app #436 y enlace #849;
  `RepositorioPagoAPlazos.AnadirPrepago`, #864): si el prepago ya siguió a las líneas, un reintento de Redsys o de la financiera no lo
  duplica en el pedido viejo.
- Caminos que mueven líneas y qué hacen con el prepago:
  - **Unir pedidos** (`POST api/PedidosVenta/UnirPedidos` con dos pedidos que existen): la ampliación se guarda sin sus líneas pendientes/en
    curso; si se queda sin líneas vivas (las de albarán no se mueven y la mantienen viva), sus prepagos pasan al original tras los dos PUT,
    en el MISMO TransactionScope (`GestorPedidosVenta.TrasladarPrepagosAlUnir`, contexto del controlador). ANTES: se quedaban en la
    ampliación vacía (el caso de los huérfanos).
  - **Unir con una ampliación nueva** (la plantilla, número 0): la ampliación nunca se guarda; sus prepagos, si trae, se perdían. Ahora
    pasan al DTO del original sin repetir concepto (`MoverPrepagosAmpliacionNueva`) y los guarda su PUT.
  - **Motor de agrupación** (P.O. y fin de mes, `MotorAgrupacionPedidos` → `PersistenciaMovimientoLineasSql.Mover`): cada pedido del grupo
    que aporta líneas, si se queda sin líneas vivas, pasa sus prepagos al destino en la misma transacción que las líneas. ANTES: se quedaban
    en el origen vacío. PELIGRO que queda: si el origen conserva líneas pendientes, el prepago se queda allí y la factura del destino sale
    por el total aunque esas líneas ya estaban pagadas (el prepago se aplica más tarde, con la factura de lo pendiente: el banco cuadra,
    pero el cliente ve una factura «sin pagar»).
  - **Separar / pedido nuevo de una ampliación en preparación** (`ServicioAmpliacionPedidoEnPreparacion.Separar`, el «No» de Almacén y el
    vencimiento): solo se lleva lo añadido; el original conserva las líneas del picking, así que nunca se queda sin líneas vivas. Sin cambio.
  - **Cambio de cliente y paso de pedidos de #876** (`CambioClientePedido`, `ServicioCambioFiscal.PasarPedidos`): el pedido cambia de cliente
    con su mismo número: el prepago va con él. Sin cambio.
  - **Copiar pedido / copiar factura / rectificativas / abonos** (`GestorCopiaPedidos`, `CopiarFacturaLineasController`): COPIAN líneas a un
    pedido nuevo, no las quitan del origen. Sin cambio.
  - **Traspaso a la empresa espejo** (`ServicioTraspasoEmpresa.TraspasarPedidoAEmpresa`): NO se mueve el prepago (no es seguro: la cuenta
    y el asiento son de la empresa de origen). ANTES: si el origen se quedaba sin líneas, BORRABA su cabecera y, por la FK de Prepagos a
    CabPedidoVta con ON DELETE CASCADE, sus prepagos desaparecían SIN RASTRO. AHORA (Carlos 01/12/26, regla pura
    `ReglaTraspasoConPrepagos.SePuedeBorrarLaCabecera`, `Infraestructure/Traspasos/ReglaTraspasoConPrepagos.cs`): si la cabecera de origen
    tiene prepagos sin facturar (Factura NULL, Importe ≠ 0, la consulta de `TrasladoPrepagos`), NO se borra: se queda vacía con su
    prepago, en la misma transacción del traspaso, que sigue igual en todo lo demás (las líneas y el albarán van a la espejo y se factura
    allí, sin aplicar ese prepago). Rastro en `Modificaciones` por prepago (Tabla «Prepagos», como la medida 1: Anterior = el prepago;
    Nuevo = mismo pedido, `LineasTraspasadasAEmpresa` y motivo; Usuario = quien traspasa). Aviso de usted a quien factura: «El pedido
    {n} tenía un cobro por adelantado de {importe} € que no se ha traspasado a la otra empresa: se queda en el pedido original. Avise a
    Administración.» (el traspaso devuelve ahora `ResultadoTraspasoEmpresa.Avisos`; en la facturación de rutas va como aviso —Warning,
    tipo «Traspaso»— en `PedidosConErrores`; en `CrearFactura`, en `CrearFacturaResponseDTO.Avisos`; contratos HTTP sin cambios). Y
    Administración lo ve al día siguiente en el vigilante (medida 2) como «SinLineas»: OJO, sus «posibles destinos» son de la misma
    empresa, así que el pedido traspasado (en la espejo) no sale ahí. Con el disparador opcional de la medida 3, el traspaso ya no falla
    por un prepago automático sin facturar (no se borra). PENDIENTE de decidir con Administración: mover el prepago a la espejo (cuenta y
    asiento) o aplicarlo de otra forma. Desde el 14/12/26, lo mismo con un enlace de pago «Pendiente» o «Autorizado» del pedido (cierre 6
    de «Cobro de un enlace en un pedido vacío», abajo). Tests: `ReglaTraspasoConPrepagosTests`.
  - **Nesto viejo** y los procedimientos de la BD (`prdAgruparAlbaranesVta` del fin de mes de Nesto viejo, capado #898) mueven líneas sin
    pasar por la API: los cubre solo el vigilante (medida 2).
- Tests: `PrepagosSiguenLineasTests`.

## Vigilante diario de prepagos huérfanos (medida 2, Carlos/Dirección 01/12/26)
- Job de Hangfire `prepagos-huerfanos` (`Infraestructure/Pagos/PrepagosHuerfanos.cs`, `VigilantePrepagosHuerfanosJobsService`), de lunes a
  viernes a las 7:20 y solo los laborables (festivos #779, Algete). Sin reintentos de Hangfire (un reintento duplicaría el correo).
- LA REGLA (pura, `ReglaPrepagosHuerfanos.Clasificar`): prepago sin facturar, importe ≠ 0, con FechaModificacion o FechaCobro desde el
  01/11/2026, tocado hace más de 2 horas, y: el pedido NO EXISTE («PedidoNoExiste»; con la FK en cascada casi no puede darse: borrar el
  pedido borra el prepago), o existe sin ninguna línea viva (−1 a 2) ni de
  presupuesto: con alguna facturada es «PedidoFacturado» (el pedido está facturado y este prepago no se aplicó, dicho aparte) y si no,
  «SinLineas». No hay momento real de «pedido recién creado sin líneas»: el POST guarda líneas y prepagos en el mismo SaveChanges y los
  cobros (app, enlace, financiera) exigen que el pedido exista; las 2 horas son solo prudencia. Un pedido con solo presupuesto (−3) no
  cuenta (puede convertirse).
- Consulta barata (`LectorPrepagosHuerfanosSql.SqlLeer`): parte de `Prepagos` sin facturar, LEFT JOIN a su cabecera y OUTER APPLY a las
  líneas DE ESE pedido por (Empresa, Número), el principio de la clave de LinPedidoVta; sin la columna FechaCobro, solo por
  FechaModificacion. Posibles destinos (solo de los huérfanos, no de los facturados): hasta 3 pedidos del mismo cliente con líneas vivas, los
  copiados del huérfano (`PedidoOrigen`) primero y luego los de número más cercano (en «Unir» el destino es el original, normalmente cercano).
- Aviso UNA vez por prepago (rastro por prepago en `Modificaciones`, Tabla «PrepagosHuerfanos», Anterior «Id:n», Nuevo el resumen): correo a
  `administracion@` (`Constantes.Correos.CORREO_ADMON`) con pedido, cliente, importe, cuenta, concepto, fecha de cobro (o del apunte),
  factura del pedido, posibles destinos y QUÉ HACER por caso; y campana a los miembros del grupo Administración del dominio. Sin ninguno
  nuevo, nada. Si un huérfano se arregla y vuelve a quedarse huérfano, no se repite el aviso (está en el GET).
- A demanda, solo lectura: `GET api/Prepagos/Huerfanos` (`PrepagosController`, [Authorize]; Administración, Dirección o Informática; 403
  de usted si no) devuelve TODOS los huérfanos, avisados o no.
- Tests: `PrepagosHuerfanosTests`.

## El prepago automático no se toca (medida 3, Carlos/Dirección 01/12/26)
- Por qué (Carlos): «cuando el prepago es automático (un cobro de un enlace de TPV, CanalesExternos…) no debería poder modificarse: lo
  que viene de ahí es lo que realmente hay en el banco y el cuadre es exacto (fecha, importe y cuenta)».
- `Prepagos.Origen` varchar(20) NULL, fuera del EDMX (`Scripts/Prepagos_Origen.sql`; patrón de `FechaCobro`: `RepositorioOrigenPrepagos`,
  `ColumnasOpcionales`; sin la columna todo funciona como hoy y nada es automático). NULL = a mano. Valores (`OrigenesPrepago`):
  - `APP`: cobro de la app/TNV con tarjeta o Aplázame (`ServicioPagos.ApuntarPrepago` sin fecha de cobro, #436/#663);
  - `ENLACE_TPV`: cobro de un enlace de un pedido sin facturar (`ServicioPagos.ApuntarPrepago` con fecha, `AnadirPrepagoDelEnlace`, #849);
  - `PAGO_PLAZOS`: financiera (`RepositorioPagoAPlazos.AnadirPrepago`, #864);
  - `CANAL_EXTERNO`: Amazon, Miravia, la tienda online. Esos pedidos los crea NESTO (`CanalesExternos/CanalExternoPedidos*.cs`) por el
    POST con `Prepagos`: la API marca el que llegue con `PrepagoDTO.Origen` conocido. PENDIENTE en Nesto: mandar `Origen = "CANAL_EXTERNO"`
    (hasta entonces esos prepagos se quedan NULL, como hoy). En la API no hay importador propio de PrestaShop que cree prepagos.
- El origen se pone al CREAR el prepago (después de su FechaCobro) y nunca se cambia (`SQL_MARCAR ... AND Origen IS NULL`); un valor
  desconocido = a mano. Al leer el pedido, `PrepagoDTO.Origen` dice si es automático (aditivo: Nesto y NestoApp lo ignoran hasta usarlo).
- Qué se rechaza (400 de usted, ANTES de tocar nada, `MotivoPrepagoAutomaticoAlModificar` → regla pura `ReglaPrepagoAutomatico
  .MotivoAlGuardarPedido`): en el PUT del pedido, un prepago automático emparejado por concepto (como `AplicarPrepagosAlModificar`) que
  cambia el importe, la cuenta (sin contar espacios de relleno) o la fecha de cobro (solo si el PUT trae fecha y es otro día); y quitar
  prepagos (PUT sin prepagos con la Version comprobada, #873) si alguno es automático. Mensaje por origen, p. ej. «Este prepago viene de un
  cobro con tarjeta y no se puede modificar: es lo que hay en el banco. Si hay que devolver el dinero, haga la devolución del cobro.». El
  concepto no se compara (es la clave del emparejamiento y de la idempotencia). Borrar el pedido ya lo impedía la API con prepagos (suma ≠ 0).
- Lo que sí: facturarlo (`prdCrearFacturaVta` pone `Factura`), moverlo de pedido (medida 1), y que su propio camino lo corrija: el pago a
  plazos cancelado (`QuitarPrepago`) o ajustado a lo servido (`AjustarPrepago`), que van con el permiso de sesión
  (`PermisoPrepagosAutomaticos.ConPermisoAsync`, `sp_set_session_context 'NestoAPI.PrepagoAutomatico'` en la misma conexión) para el
  disparador opcional.
- DEVOLUCIONES: `ServicioPagos.DevolverCobro` (Redsys; Aplázame cancela) marca el PagoTPV como DEVUELTO pero NO toca el prepago: sirve para
  los cobros del carrito que no llegan a pedido. Para un prepago `APP` o `ENLACE_TPV` ya apuntado NO hay camino de devolución que lo anule o
  ajuste (hoy tampoco: se hacía a mano); `CANAL_EXTERNO` tampoco (la devolución va por el canal y una rectificativa). Pendiente de decidir.
- Tests: `OrigenPrepagosTests`.

## Disparador opcional trgPrepagosProteger (medida 3, en la BD; SIN LANZAR, lo revisa Carlos)
- `Scripts/Prepagos_Disparador_Proteger.sql` (vuelta atrás: `Prepagos_Disparador_Proteger_VueltaAtras.sql`), porque Nesto viejo y los
  scripts escriben directo en la BD. AFTER UPDATE, DELETE con ROLLBACK + THROW 50051, solo para prepagos con `Origen` no nulo y sin facturar:
  no cambia Importe, CuentaContable, FechaCobro (salvo poner la primera), ni Origen; no se borran con importe ≠ 0 (tampoco por la cascada
  al borrar su pedido). Los prepagos a mano no se tocan (se corrigen a mano a diario; alcance mínimo de «no dejar borrar un prepago con
  cobro real sin pasar por una devolución»).
- Pasa siempre: INSERT, facturar y deshacer la factura (`prdCrearFacturaVta`/`prdDeshacerFacturaVta` solo cambian Factura), mover de
  pedido (medida 1), poner el origen por primera vez. La API, para lo que su camino automático sí puede (cancelar/ajustar un pago a
  plazos), pone `SESSION_CONTEXT(N'NestoAPI.PrepagoAutomatico') = 1` en su propia conexión (`PermisoPrepagosAutomaticos`). Un sa lo salta con
  `DISABLE TRIGGER` (limpiezas como la del 01/12/26, que va ANTES; repuntes de cuentas como Issue390).
- Riesgos: error técnico en Nesto viejo al tocar uno automático; borrar en Nesto viejo un pedido con prepago automático sin facturar falla;
  (el traspaso a la empresa espejo ya no borra una cabecera con prepagos sin facturar, 01/12/26); la API sin la medida 3
  publicada no podría cancelar/ajustar el prepago de un pago a plazos.
- Orden de los scripts: 1) `OneShot_20261201_Prepagos_BorrarHuerfanosAnterioresNov26.sql` (repo principal); 2) `Prepagos_Origen.sql`;
  3) publicar la API; 4) opcional, el disparador.

## Borrar un pedido con prepagos: nunca, aunque sumen 0 (Carlos, 02/12/26)
- `DELETE api/PedidosVenta` (`ReglaBorrarPedidoVenta`) ya no mira la SUMA: con CUALQUIER fila de Prepagos del pedido (también +X y −X) contesta 409
  `PEDIDO_NO_SE_PUEDE_BORRAR` diciendo cuántos cobros tiene apuntados y cuánto suman. Detalle en `docs/claude/pedidos-venta.md` («Borrar un pedido»).

### Un pedido con cobro no se queda sin líneas, y rastro de quién borra líneas (novedad 1658, 11/12/26)
- `Scripts/Novedad1658_LinPedidoVta_BorradoLineas.sql`, SIN LANZAR (Carlos como sa; requiere `Issue590_fnEsNestoViejo.sql` y las columnas
  `PagosTPV.EmpresaPedido/Pedido` de #849). Caso: el 931624 se quedó vacío con un pago TPV de 95,59 € y nadie sabe quién le quitó las líneas.
- (a) `dbo.LinPedidoVtaBorradas`: una fila por cada línea borrada, venga de donde venga (empresa, pedido, nº de orden, cliente, producto,
  texto, cantidad, precio, total, estado, picking, albarán, factura, usuario y fecha de la línea; SUSER_SNAME, ORIGINAL_LOGIN, APP_NAME,
  HOST_NAME, el principio del lote y la fecha). Sin IDENTITY ni FK; TRY/CATCH con `SET XACT_ABORT OFF` (como #818/#872): el rastro nunca hace
  fallar el borrado.
- (b) `trgLinPedidoVtaBorradas` (AFTER DELETE): si tras el borrado el pedido no tiene NINGUNA línea y tiene un prepago sin factura o un enlace
  de PagosTPV «Autorizado», marca el caso en `Resultado`. Solo se BLOQUEA a Nesto viejo (`fnEsNestoViejo`, sentencia del cliente), con el
  modo de `NestoViejo_BorrarLineasConCobro_Modo` (empieza en Sombra; Bloqueo = RAISERROR de usted + ROLLBACK y rastro «Bloqueado»; excepción
  por usuario `NestoViejo_BorrarLineasConCobro`). Todo lo demás (la API, SSMS, procedimientos) queda «FueraDeAlcance»: se apunta, nunca se
  bloquea.
- Por qué no se bloquea a la API (decisión tomada al estudiar el código): borrar el pedido entero (`BorrarCabeceraConSusLineas`: líneas y
  cabecera en la misma transacción, con la cabecera aún viva al borrar las líneas) y unir pedidos (el PUT de la ampliación borra sus líneas y
  `TrasladoPrepagos.SiQuedaSinLineas` mueve los prepagos DESPUÉS) dejarían al disparador ver «pedido vacío con cobro» en caminos legítimos.
  Agrupar y el traspaso a la espejo mueven con UPDATE y no le afectan. Marcar esos caminos con SESSION_CONTEXT obligaría a abrir la conexión de
  EF a mano en cada uno y a no olvidar ninguno; la API no cambia. Si salen casos «FueraDeAlcance» de la API, se arreglan con una regla en la API.
- Seguimiento: `SELECT … FROM dbo.LinPedidoVtaBorradas WHERE Resultado IS NOT NULL ORDER BY Fecha DESC` (consultas en el pie del script). Los
  casos ya existentes los busca la invariante `pedido-vacio-con-cobro` del vigilante nocturno (docs/claude/plataforma-avisos.md).
- Probado en LocalDB con una copia mínima de las tablas (idempotencia, rastro, FueraDeAlcance, Sombra, Bloqueo con su rastro); en
  producción, sin comprobar si la tabla ya existe (si existe con otras columnas, el script para).

## Prepago en euros de cada pedido de Amazon, para la diferencia de cambio (Carlos/Dirección 03/12/26)
- Para qué: Nesto (`ReglaDiferenciaCambioAmazon`, ventana de pagos de canales externos, `OnContabilizarPago`) ajusta contra 66800001 /
  76800000 la diferencia entre el prepago en € (al cambio del día del pedido) y lo que liquida Amazon en otra divisa; le faltaba el
  prepago de cada AmazonOrderId.
- `POST api/Prepagos/CanalExterno/Buscar` (`PrepagosController.BuscarPrepagosCanalExterno`; SOLO LECTURA; [Authorize], cerrado a los
  clientes de la tienda con [CerradoAClientesTienda] en la clase, y el permiso de `GET …/Huerfanos`: Administración, Dirección o
  Informática, 403 de usted si no). POST por ser cientos de ids.
  - Cuerpo: `{ "Empresa": "1", "AmazonOrderIds": ["406-1234567-1234567", "FBA 171-…"], "Meses": 12 }` (`Meses` opcional, 1-36, 12 por
    defecto). Los ids se limpian (espacios, «FBA » delante, repetidos) y solo se admiten letras, cifras y guiones (5-40); como mucho 500
    por llamada (`ReglaPrepagosCanalExterno.MAXIMO_IDS`). Si no, 400 de usted.
  - Respuesta (`RespuestaPrepagosCanalExternoDTO`): `{ Prepagos: [{ AmazonOrderId, Importe, CuentaContable, Pedido, Facturado,
    NumeroPrepagos, Detalle: [{ Id, Pedido, Importe, CuentaContable, Concepto, Factura, FechaModificacion }] }], NoEncontrados: [ids],
    ConVariosPrepagos: [ids], Desde }`. `Importe` = suma de `Prepagos.Importe` cuyo `ConceptoAdicional` contiene el OrderId (el concepto
    es «{Market} {OrderId}» o «{Market} FBA {OrderId}»); NO se filtra por `Origen` (los anteriores al 01/12/26 no lo llevan).
    `CuentaContable`/`Pedido` solo si todos los prepagos del id coinciden (si no, null); `Facturado` = todos con Factura. Con más de un
    prepago, el id va también en `ConVariosPrepagos` para que Nesto avise en vez de ajustar a ciegas.
- Rendimiento (`LectorPrepagosCanalExternoSql`): UNA consulta para toda la lista: los ids como parámetros en una tabla `VALUES` cruzada
  con Prepagos por `LIKE N'%' + id + N'%'`. Ese LIKE no puede usar índice (y no hay índice conocido en el concepto), así que se acota por
  `Empresa` y `FechaModificacion >= hoy − Meses` (los pagos de Amazon liquidan pedidos de las últimas semanas; 12 meses es margen). La
  fecha es la del último cambio del prepago (computada en la BD): facturarlo o moverlo la sube, nunca la baja.
- Tests: `PrepagosCanalExternoTests`.

## La fecha de cobro en el Detalle del pedido de Nesto, y cambiarla en los prepagos a mano (Carlos 04/12/26)
- Por qué (Carlos): «en Pago, en los prepagos, no se ve la fecha. Debería mostrarse y cuando son cobros manuales, como los que mete Aida de
  las transferencias, debería poder modificarse para poner exactamente la fecha que tiene en el banco y que luego cuadre todo al conciliar».
- Lo que ya había en la API (#860 y medida 3, sin cambios): `PrepagoDTO.FechaCobro` se lee en el GET y se guarda en el POST/PUT (null = no
  se toca lo guardado; solo cuenta el día); posterior a hoy → 400 (`ReglasFechaCobroPrepago.MotivoRechazo`); en un automático, otro día → 400
  (`ReglaPrepagoAutomatico.MotivoNoSeModifica`). Lo que faltaba era Nesto: su `PrepagoDTO` no tenía `FechaCobro`, así que ni se veía ni se
  mandaba.
- NUEVO en la API: la fecha de un prepago FACTURADO (ya contabilizado) tampoco se cambia. Antes el PUT los ignoraba en silencio (solo mira
  los de Factura NULL); ahora, si el guardado trae uno facturado (emparejado por factura y concepto) con una fecha de OTRO día que la
  guardada (también ponérsela a uno que no la tenía), 400 de usted «Este prepago ya está facturado (factura X): su cobro ya está
  contabilizado y la fecha de cobro no se puede cambiar.» (`ReglasFechaCobroPrepago.MotivoFacturado`, en el PUT tras el de los
  automáticos: `PedidosVentaController.MotivoFechaCobroPrepagoFacturadoAlModificar`, que solo lee las fechas si el guardado trae algún
  facturado con fecha; si no se pueden leer, como antes y ELMAH). Sin fecha en el guardado (NestoApp, TNV, Nesto antiguo) no se compara.
- Nesto (`Nesto.Models/PedidoVenta/PrepagoDTO.vb`): `FechaCobro As Date?` (viaja en el JSON, ida y vuelta: el PUT reenvía la misma y la
  API no hace nada si es el mismo día) y `PuedeCambiarFechaCobro` (JsonIgnore) = a mano (sin origen conocido) y sin factura. Columna
  «Fecha cobro» SIEMPRE visible en la rejilla de prepagos de la pestaña Pago (`DetallePedidoView.xaml`): dd/MM/yyyy y, al editar, un
  DatePicker habilitado solo si `PuedeCambiarFechaCobro`, con DisplayDateEnd = hoy. El prepago nuevo a mano nace con la fecha de hoy
  (`PedidoVentaWrapper.RellenarPrepagoPorDefecto`, que solo actúa sobre los que se añaden en la rejilla: los que vienen del servidor sin
  fecha NO se rellenan, para no cambiar su contabilización). Guardar con una copia vieja (#873, `FusionCambiosPedido.FusionarPrepagos`): la
  fecha que cambió el usuario se fusiona como el importe (si el otro no la tocó se lleva la suya; si puso otra, conflicto «la fecha de
  cobro del prepago …»); el prepago nuevo del usuario conserva su fecha.
- PREGUNTAS abiertas para Carlos (NO implementado, no se inventa): ¿un límite hacia atrás (ejercicio cerrado, `FechasPermitidas`, mes ya
  conciliado)? Hoy solo se impide el futuro. ¿Y el importe de un prepago facturado? La rejilla sigue dejando escribirlo (el PUT lo ignora
  en silencio, como siempre); no se ha tocado.
- Tests: `FechaCobroPrepagosTests` (MotivoFacturado y MotivoFechaCobroPrepagoFacturadoAlModificar) en la API; `PrepagoFechaCobroTests`
  (PedidoVentaTests) en Nesto.

## Cobro de un enlace en un pedido vacío: cómo se cierra (Carlos 14/12/26)
- Por qué (Carlos): que NO pueda volver a quedar un cobro colgado de un pedido vacío. La invariante `pedido-vacio-con-cobro` sacaba cuatro
  cabeceras sin líneas con un enlace de pago (PagosTPV) «Autorizado». Qué pasó en cada una:
  - **927599 y 927600** (02/10): la vendedora cobró los dos enlaces, creó otro pedido (927619) con las líneas y vació los dos anteriores con
    un PUT de la API (`Lineas: []`).
  - **926042** (11/09): las líneas se pasaron al 926037 a las 13:27 y a las 13:33 otra persona CREÓ el enlace nombrando el 926042, ya vacío;
    se cobró a las 14:12.
  - **931624** (25/11): cobrado el enlace, alguien borró las líneas fuera de la API (Nesto viejo, deducción; el rastro de borrados existe solo
    desde el 11/12, ver «Un pedido con cobro no se queda sin líneas» arriba).
  En los cuatro el cobro SÍ está contabilizado (apunte «Pago TPV …» en ExtractoCliente, TipoApunte 3, Nº Documento = los 10 últimos del
  NumeroOrden) y en tres liquidado: falsas alarmas. Desde el 04/12/26 los enlaces con pedido van al prepago del pedido (#849).
- Los cierres (1-5 el 14/12/26 por la mañana; 6 y 7, el segundo corte del mismo día):
  1. **No se crea un enlace a nombre de un pedido vacío** (caso 926042): `POST api/Pagos` con `PedidoRelacionado` de un pedido que no existe
     o no tiene NINGUNA línea (de ningún estado) → 400 de usted ANTES de crear nada: «El pedido N no tiene líneas: no se puede crear un
     enlace de pago a su nombre. Compruebe si sus líneas se han pasado a otro pedido.» (o «… no existe …»). Regla pura
     `ReglaEnlacePedidoSinLineas` (`Infraestructure/Pagos/EnlacesPagoPedido.cs`) y UNA lectura (la cabecera con el recuento de sus líneas,
     `ServicioPagos.LineasPedidoEnlace`). Sin `PedidoRelacionado` (el pedido solo en el concepto), en los cobros de la app (`Pedido`/carrito)
     y en el enlace de un recibo ya liquidado (`EfectoLiquidado`, A6) no cambia nada. OJO, cambio de comportamiento: un `PedidoRelacionado`
     que NO EXISTE antes creaba el enlace con el aviso `PEDIDO_NO_GUARDADO`; ahora es 400. El de otro cliente con líneas sigue igual (aviso).
  2. **El enlace PENDIENTE sigue a las líneas** (como el prepago, medida 1): `TrasladoPrepagos.SiQuedaSinLineas` (unir pedidos y motor de
     agrupación de P.O./fin de mes, los únicos que lo llaman) pasa también al destino los enlaces de PagosTPV de TPV virtual en estado
     «Pendiente» con el pedido guardado (`EmpresaPedido`/`Pedido`, #849, fuera del EDMX: sin las columnas, nada) cuando el origen se queda
     sin líneas vivas. Regla pura `ReglaEnlacesSiguenLineas`. Solo cambia `PagosTPV.Pedido` (la Descripcion y la empresa no se tocan) y solo si
     sigue pendiente; rastro en `Modificaciones` (Tabla «PagosTPV»: Anterior = id, orden, pedido, importe, descripción; Nuevo = destino y
     motivo) en la MISMA transacción. Cuando el cliente lo paga, el cobro lee el pedido guardado, que ya es el destino, y va a su prepago con
     el concepto «Enlace pago pedido {destino} {orden}» (la idempotencia por empresa + concepto no cambia: la orden lo hace único). Los
     enlaces sin el pedido guardado (anteriores a #849) no se mueven: se quedan, y el cierre 3 impide borrar esa cabecera.
  3. **Ni borrar el pedido ni dejarlo sin líneas con un enlace** (casos 927599/927600): LA MISMA `ReglaBorrarPedidoVenta` (DELETE, 409
     `PEDIDO_SIN_LINEAS` del PUT con `puedeBorrarse`/`motivo`, y la cabecera vacía al unir o agrupar) impide ya con un enlace «Autorizado»
     («tiene un cobro por enlace de pago de X €. Devuélvalo o páselo a otro pedido antes.») y AHORA también con uno «Pendiente» («tiene un
     enlace de pago pendiente de X €. Anúlelo antes.»). Los dos salen de la MISMA lectura de los enlaces del pedido
     (`LectorEnlacesPagoPedido.Leer`), sin consulta nueva. Datos aditivos en el 409: `enlacesPendientes`, `importeEnlacesPendientes`.
  4. **Aviso el mismo día si un cobro llega a un pedido vacío** (caso 931624): al contabilizarse el cobro de un enlace con pedido guardado que
     existe sin NINGUNA línea, «[Cobro de pedido vacío]» en ELMAH con pedido, cliente, importe y orden (`ReglaCobroPedidoVacio`,
     `ServicioPagos.AvisarSiCobroDePedidoVacio`). La contabilización NO cambia (va a cuenta del cliente: «nada por facturar») y el aviso nunca
     rompe el cobro (try/catch propio). Solo con el interruptor `Pagos.EnlacesPedidoAlPrepago` en Sombra o encendido (lo está, «1»): apagado no
     se lee el pedido. Un pedido que ya NO EXISTE no avisa (decisión tomada al implementarlo: «vacío» = la cabecera sigue ahí).
  5. **La invariante solo saca lo que de verdad está mal**: el enlace con su apunte «Pago TPV» liquidado o con su prepago ya no sale; con el
     apunte pendiente sale «cobro contabilizado sin liquidar: X €» y sin nada, «sin contabilizar» (detalle en docs/claude/plataforma-avisos.md).
     Desde el 30/12/26 tampoco sale el contabilizado a mano, con «TPV {orden}» en un apunte de Contabilidad (pedido 933660).
  6. **El traspaso a la empresa espejo no borra una cabecera con enlace** (Carlos 14/12/26, segundo corte): `ServicioTraspasoEmpresa`, cuando
     el origen se queda sin líneas, lee sus enlaces con LA lectura de siempre (`LectorEnlacesPagoPedido.Leer`: pedido guardado y concepto,
     con el contexto y la transacción del traspaso) y `ReglaTraspasoConPrepagos.SePuedeBorrarLaCabecera(lineas, prepagos, enlaces)` no deja
     borrarla con un enlace «Pendiente» ni con uno «Autorizado» (anulados o denegados, sí). Igual que el prepago: la cabecera se queda VACÍA
     con su enlace, que NO se mueve a la espejo (mismo criterio y misma decisión pendiente con Administración); rastro en `Modificaciones`
     por enlace (Tabla «PagosTPV», Anterior = id, empresa, pedido, importe, estado, descripción; Nuevo = mismo pedido,
     `LineasTraspasadasAEmpresa` y `MOTIVO_ENLACE`) y aviso de usted en `ResultadoTraspasoEmpresa.Avisos`, p. ej. «El pedido 930000 tenía un
     enlace de pago pendiente de 95,59 € que no se ha traspasado a la otra empresa: el pedido original se conserva vacío con él. Si el
     cliente paga el enlace, el cobro irá a ese pedido vacío, no al traspasado. Avise a Administración.» (con prepagos y cobros juntos, «…
     un cobro por adelantado de 50,00 € y un cobro por enlace de pago de 30,00 € que no se han traspasado…»; solo prepagos, el texto de
     siempre). Si el enlace pendiente se paga después, el cobro va al prepago de ese pedido vacío (#849): lo ven el aviso «[Cobro de pedido
     vacío]» (4), el vigilante de huérfanos y la invariante. Si los enlaces no se pueden leer, la cabecera se CONSERVA (vacía no hace daño;
     borrada, sí) y va a ELMAH «[Traspaso a la empresa espejo] …». Decisión tomada al implementarlo: un enlace cobrado hace tiempo (antes
     de #849, a cuenta) también conserva la cabecera, como pidió Carlos; esas cabeceras vacías las saca la invariante solo si el cobro no
     está liquidado.
  7. **Enlace sin `PedidoRelacionado`: la misma comprobación con el pedido del concepto** (Carlos 14/12/26, segundo corte): `POST api/Pagos`
     de un enlace (TPV virtual; no los cobros de la app, no `EfectoLiquidado`) sin `PedidoRelacionado` saca el pedido del concepto con
     `EnlacesPagoPedido.PedidoDelConcepto` (el mismo que luego guarda `GuardarPedidoDelEnlace`) y, SOLO si ese pedido existe, es DEL MISMO
     CLIENTE del enlace y no tiene NINGUNA línea, 400 de usted antes de crear nada: «El pedido N del concepto no tiene líneas: no se puede
     crear un enlace de pago a su nombre. Compruebe si sus líneas se han pasado a otro pedido y ponga ese número en el concepto.»
     (`ReglaEnlacePedidoSinLineas.MotivoPedidoDelConcepto`). Si no existe o es de otro cliente, NO se bloquea (el número puede ser cualquier
     otro escrito en el texto) y, a diferencia del cierre 1, tampoco hay 400 por «no existe». UNA consulta (`LeerLineasDelCliente`: la
     cabecera de ese cliente con el recuento de sus líneas); si falla, ELMAH y no se bloquea. Sin pedido en el concepto, nada cambia.
- Huecos que quedan (sin cerrar, a decidir):
  - **Nesto viejo y SQL directo** pueden seguir vaciando un pedido cobrado: lo cubre el disparador `trgLinPedidoVtaBorradas` (novedad 1658,
    en Sombra hasta que se ponga en Bloqueo) y la invariante.
  - **Mover el prepago o el enlace a la empresa espejo** en el traspaso: sigue pendiente de decidir con Administración (cuenta y asiento de la
    otra empresa); hoy se quedan en la cabecera vacía del origen (cierre 6).
  - Enlaces muy antiguos sin el pedido en la columna (sin relleno): solo los ven el cierre 3 y el 6 (leen también por el concepto).
- Tests: `EnlacePagoPedidoVacioTests` (1, 4 y 7), `PrepagosSiguenLineasTests` (Enlaces_*) y `CaminosTodoONadaLocalDbTests.EnlacePendiente_*` contra
  LocalDB (2), `ReglaBorrarPedidoVentaTests` y `PedidoSinLineasTests` (3), `InvariantesTests` e `InvariantesLocalDbTests` (5),
  `ReglaTraspasoConPrepagosTests` (6: la regla, el aviso, el rastro y, sobre el fuente, que el servicio lee los enlaces antes del DELETE; el
  traspaso entero no se puede probar sin la BD real).

## Un prepago no se guarda con una cuenta anulada o que no existe (Carlos 17/12/26)

Caso: la 55500049 (Amazon UK) de la empresa 1 se anuló el 17/12/26 (`PlanCuentas.Estado` = −1) y nada impedía poner un prepago en ella: al
facturar, el cobro iría a una cuenta muerta. Anulada = `PlanCuentas.Estado < Constantes.Cuentas.ESTADO_ACTIVA` (0), como en
`api/PlanCuentas`.

- **Dónde**: en el POST y el PUT de `api/PedidosVenta`, antes de tocar nada (en el PUT, junto a las otras reglas de los prepagos, tras
  `MotivoPrepagoAutomaticoAlModificar` y `MotivoFechaCobroPrepagoFacturadoAlModificar`). 400 de usted:
  «La cuenta 55500049 (Amazon UK) del prepago «Transferencia» está anulada en el plan de cuentas: elija otra cuenta para el prepago.» o
  «La cuenta 5720001 del prepago «…» no existe en el plan de cuentas de la empresa 1: elija otra cuenta para el prepago.» (sin concepto,
  «del prepago de 1.234,50 €»; si hay varios, todos en el mismo mensaje).
- **Qué se mira** (`ReglaCuentaPrepago.AComprobar`, pura): solo lo que cambia. Un prepago NUEVO (sin factura y sin otro guardado sin
  factura con su concepto, que es como los casa `AplicarPrepagosAlModificar`) o uno guardado sin factura al que le cambia la cuenta. Lo
  guardado que no cambia NO se mira: los pedidos viejos con un prepago en una cuenta ya anulada se siguen guardando. Los facturados y los
  que vienen sin cuenta, como antes.
- **Cobros automáticos** (`ReglaPrepagoAutomatico.EsAutomatico`: `CANAL_EXTERNO`, `APP`, `ENLACE_TPV`, `PAGO_PLAZOS`): NUNCA se pierden.
  Si llega uno con la cuenta anulada o que no existe, se guarda igual y se apunta en ELMAH «[Prepago con cuenta anulada] Pedido N
  (empresa 1), prepago automático (CANAL_EXTERNO): La cuenta … Se ha guardado igual para no perder el cobro: corrija la cuenta (o
  reactívela) antes de facturar.». Por el POST solo pasan los de canal externo (Amazon, Miravia, la tienda online, que manda Nesto
  CanalesExternos con su cuenta fija): **si se anula la cuenta fija de un canal, los pedidos entran y avisan**. Los enlaces de pago, la
  app y la financiera crean su prepago fuera de este camino (`ServicioPagos`, `RepositorioPagoAPlazos`) y no se comprueban; un PUT
  posterior del pedido los trae sin cambios y tampoco. Cambiarle la cuenta a uno automático ya lo impide la medida 3.
- **Una consulta** (`ComprobacionCuentasPrepago.DesdeBd`: `PlanCuentas` de la empresa del pedido con las cuentas a mirar), y solo si hay
  algún prepago que mirar. Si la lectura falla, se guarda como antes y se apunta en ELMAH: no se bloquea un pedido por no poder
  comprobarlo. Se mira el plan de la empresa del pedido (en la 3 el suyo).
- Lo que no se toca: unir pedidos (el traslado de prepagos va por entidades, `TrasladoPrepagos`), el cambio de cliente (el PUT trae los
  prepagos sin cambios) y el traspaso a la empresa espejo.
- **Nesto**: el mensaje de la API llega tal cual al guardar («Error al modificar el pedido: La cuenta …»). La casilla de la cuenta del
  prepago (y la de las líneas de cuenta contable) ya se ponía en rojo con una anulada porque `api/PlanCuentas/Buscar` no las devuelve;
  ahora su aviso dice «La cuenta no existe o está anulada en el plan de cuentas» (`CuentaContableBehavior.MENSAJE_CUENTA_NO_ENCONTRADA`).
  No se bloquea antes de guardar en Nesto (haría falta otra llamada por prepago; el 400 ya lo para).
- Tests: `CuentaPrepagoTests` (regla, servicio con lector falso: sin nada que mirar ni se consulta, una consulta sin repetir cuentas,
  fallo de lectura, canal externo a ELMAH, el automático no tapa al puesto a mano, y el POST da 400 sin guardar) y en Nesto
  `CuentaContableHelperTests.CuentaNoEncontrada_DiceQuePuedeEstarAnulada`.

## Un pedido con cobro no se queda sin líneas tampoco MOVIENDO la línea (pedido 933660, 21/12/26)

Caso: 18/12/26 Paloma crea el 933660 (cliente 41858) por la API con un producto y portes y su enlace de pago; la clienta paga
48,34 € (prepago 118555, Origen ENLACE_TPV); Alfredo borra la línea de portes desde Nesto viejo (rastro en
`LinPedidoVtaBorradas`, Resultado NULL: aún quedaba otra línea); después la línea del producto (Nº Orden 331541700) aparece en el 933643
de la misma clienta y se factura con él, sin cambiar su Fecha Modificación ni su Usuario y sin rastro en la API: un UPDATE de
`LinPedidoVta.Número` desde Nesto viejo. El 933660 quedó vacío con el prepago. `trgLinPedidoVtaBorradas` solo mira DELETE.

- **El cierre, en la BD** (`Scripts/Pedido933660_LinPedidoVta_MoverLineasConCobro.sql`, SIN LANZAR; requiere `Issue590_fnEsNestoViejo.sql`
  y las columnas de #849 de PagosTPV): `trgLinPedidoVtaMovidas`, AFTER UPDATE en LinPedidoVta. Sale al instante si la sentencia no
  actualiza `Empresa` ni `Número` (IF NOT UPDATE … RETURN) y si ninguna línea cambia de verdad de pedido (inserted contra deleted por
  `[Nº Orden]`). Rastro SIEMPRE en una tabla propia, `dbo.LinPedidoVtaMovidas` (origen y destino, la línea, quién, programa, equipo, el
  principio del lote y `Resultado`), y no en `LinPedidoVtaBorradas`: una línea movida no está borrada y tiene dos pedidos; mezclarlas
  ensuciaría las consultas de lo borrado (las dos tablas se juntan con UNION ALL; consulta en el pie del script). Si el pedido de ORIGEN
  se queda sin ninguna línea con un prepago sin factura o un enlace «Autorizado» (las MISMAS condiciones que los borrados):
  Nesto viejo con SU clave `NestoViejo_MoverLineasConCobro_Modo` (EMPIEZA en Sombra; Bloqueo = RAISERROR de usted + ROLLBACK y rastro
  «Bloqueado»; excepción por usuario `NestoViejo_MoverLineasConCobro`); todo lo demás «FueraDeAlcance» (nunca se bloquea).
- **Por qué no se bloquea a la API**: el motor de agrupación (`PersistenciaMovimientoLineasSql`) y el traspaso a la espejo mueven con UPDATE
  y DESPUÉS, en otra sentencia de la misma transacción, trasladan el cobro (`TrasladoPrepagos.SiQuedaSinLineas`) o dejan la cabecera vacía
  con aviso (`ReglaTraspasoConPrepagos`). La agrupación saldrá como «FueraDeAlcance» siempre que el origen tenga prepago: es rastro, no
  alarma (la alarma es la invariante `pedido-vacio-con-cobro`, que no cambia).
- **Probado en LocalDB** (21/12/26; detalle en la cabecera del script): idempotente, el caso 933660, UPDATE sin mover, Sombra, Bloqueo
  (también dentro de una transacción del cliente), prepago facturado y excepción del usuario. OJO: un UPDATE envuelto en TRY/CATCH salta
  a su CATCH sin dejar el rastro «Bloqueado» (la sentencia igualmente no se aplica); Nesto viejo no usa TRY/CATCH. Sin comprobar en
  producción: que `[Nº Orden]` sea único.
- Antes de pasar a Bloqueo: mirar unos días las filas «Sombra» y su `PedidoPor`. Si Nesto viejo mueve con un procedimiento que traslada el
  prepago DESPUÉS (como la API), en Bloqueo se pararía: comprobar en el SEGUIMIENTO que el prepago acabó en el destino.
- Test que vigila el fuente del script: `ScriptsCierreNestoViejoTests`.

### Repaso de los caminos de la API que quitan o mueven líneas (21/12/26)

| Camino | ¿Puede quedar un pedido con cobro sin líneas y sin que el dinero las siga? |
|---|---|
| PUT del pedido (borrar líneas) | No: 409 `PEDIDO_SIN_LINEAS` (portes y reembolso no cuentan) con `ReglaBorrarPedidoVenta`, que mira prepagos y enlaces «Autorizado» y «Pendiente». |
| DELETE del pedido | No: `ReglaBorrarPedidoVenta`. |
| Unir pedidos | No: `TrasladoPrepagos.SiQuedaSinLineas` (prepago y enlace pendiente) en la misma transacción; la cabecera vacía solo se borra si la regla de borrar lo permite. |
| Agrupación (P.O., fin de mes) | No queda vacío con el cobro (lo traslada el motor). Si el origen conserva líneas pendientes, el prepago se queda con ellas (peligro ya documentado en la medida 1). |
| Ampliar un pedido en preparación (`ServicioAmpliacionPedidoEnPreparacion.Separar`, `LineasQuePasanAPedidoNuevo`) | No: solo se lleva lo añadido; el original conserva las líneas del picking. |
| Cambio de cliente / paso de pedidos (#876) | No: el pedido cambia de cliente con su número; el cobro va con él. |
| Traspaso a la empresa espejo | Sí, A PROPÓSITO: la cabecera se queda vacía con su prepago o enlace, con aviso y rastro (decisión pendiente con Administración: mover el cobro a la espejo). Sigue abierto. |
| Picking: muestras sin stock (`EscritorMuestrasSinStock`) y muestra dada por falta (`EscriturasSalida.QuitarDelPedido`) | No visto: solo quitan muestras cuando el resto del pedido sale (`saleSinLasMuestras`) o al terminar un picking que ya sale; revisado en el código, sin probar el caso de un pedido solo de muestras con cobro. |
| «Pagar todo y servir lo que falta» y la nota automática | No: escribe `Recoger` y la nota es un pedido nuevo; no quita líneas del original. |
| Copias, rectificativas, abonos | No: copian, no quitan. |

**Decidido el 22/12/26: opción (3), ver «Cobro por encima del total al modificar» más abajo.** Lo que se escribió el 21/12/26: en la API, un PUT puede quitar líneas de un pedido cuyo enlace ya está
cobrado (o con prepago) dejando el cobro POR ENCIMA del total, mientras quede alguna línea (su importe de portes solo lo cambian Almacén
y Compras; qué hace exactamente el PUT al quitar la línea de portes no se ha vuelto a mirar en este repaso), y cualquier producto. No hay ninguna
regla que compare prepagos y enlaces cobrados con el total del pedido: el exceso se queda como saldo del cliente al facturar. En el caso
933660 el exceso nació en Nesto viejo (borró los portes). Opciones: (1) dejarlo como hoy; (2) aviso de usted al
guardar («el pedido queda en X € y tiene Y € cobrados: devuelva la diferencia o déjela a cuenta»); (3) 409 confirmable como
`PRODUCTOS_REPETIDOS`. Lo mismo en Nesto viejo (otra clave de sombra) si se quiere.

## «Pasar al extracto» un prepago sin facturar (Carlos/Dirección, 21/12/26)

Por qué (Carlos): un pedido que tarda mucho en entregarse no se factura y su prepago no se contabiliza nunca (el 930634 llevaba más de
un mes). Para cuadrar el banco prefiere el cobro en el extracto del cliente que colgando del pedido.

- **`POST api/Prepagos/{id}/PasarAlExtracto`** (`PrepagosController.PasarAlExtracto`; [Authorize], cerrado a los clientes de la tienda,
  solo Administración, Dirección e Informática, 403 de usted). Cuerpo `{ "Ensayo": true }`; **sin cuerpo o sin `Ensayo` = ensayo**.
  Respuesta `ResultadoPrepagoAlExtractoDTO`: prepago, pedido, cliente/contacto, importe, cuenta y su nombre, fecha, diario, concepto,
  documento, `Lineas` (las del asiento), `Avisos`, `Mensaje` (la frase de la confirmación o la del resultado) y `Asiento` (null en el
  ensayo). Los «no», con `{ codigo, mensaje, Message }`: 404 `PREPAGO_NO_EXISTE` (también el segundo clic: «si acaba de pasarlo al
  extracto, ya está hecho») y `PEDIDO_NO_EXISTE`; 409 `PREPAGO_FACTURADO`, `PREPAGO_CUENTA_ANULADA` (el texto de `ReglaCuentaPrepago`),
  `PEDIDO_SIN_LINEAS` (sin líneas no se sabe la forma de venta ni la delegación) y `DIARIO_CON_LINEAS_PENDIENTES`; 400
  `PREPAGO_IMPORTE_CERO`, `PREPAGO_SIN_CUENTA` y `PREPAGO_AL_EXTRACTO_ERROR` (lo que diga prdContabilizar, p. ej. periodo cerrado, sin
  el ruido de transacciones; todo deshecho y a ELMAH «[Prepago al extracto]»).
- **El asiento** (`ReglaPrepagoAlExtracto.Lineas`, pura), en el diario `_CobrosTPV` (el de los cobros con tarjeta: ya existe en
  dbo.Diarios y se contabiliza al momento, así que no hace falta script), fecha = `FechaCobro` del prepago (sin ella o futura, hoy, con
  aviso en el ensayo), `Nº Documento` = el pedido y concepto «S/Pago pedido {pedido} {ConceptoAdicional}» recortado a 50:
  - Debe: la `CuentaContable` del prepago (cuenta contable, tipo de apunte 3) por el importe;
  - Haber: el CLIENTE del pedido con su contacto, tipo de apunte 3 (pago), forma de pago TAR si el cobro vino de un enlace o de la app y
    si no la del pedido, forma de venta y delegación de la primera línea del pedido, vendedor y ruta del pedido.
  - Un importe negativo va al revés. Es el mismo asiento que hace Cajas para un cobro a cuenta; la factura, al no llevar ya el prepago,
    deja su deuda en el cliente y el cobro la liquida como cualquier pago a cuenta.
- **El cobro sigue reservado a SU pedido**: el concepto empieza por el pedido y el documento es el pedido, la convención del reembolso
  de las agencias («S/Pago pedido N a … c/cliente»). `ClasificadorSaldoAFavor.Clasificar` (Models/Picking/ClasificadorSaldoAFavor.cs,
  el primer número del concepto o del documento que sea un pedido del cliente) lo marca `PedidoReservado` = N: el picking ve el pedido
  pagado (hasta lo que le falta por cubrir, novedad 1676) y ese saldo no paga otro pedido del cliente. Test con el clasificador real:
  `ElCobroContabilizado_ElClasificadorLoReservaASuPedido_YNoCubreOtro` (con otro pedido del cliente en el concepto adicional).
- **Todo o nada** (`ServicioPrepagoAlExtracto` + `RepositorioPrepagoAlExtractoSql` sobre `UnidadDeTrabajo.TodoONadaAsync`, UN contexto y
  UNA transacción): 1) relee el prepago con UPDLOCK (el segundo clic espera aquí y luego ya no lo encuentra: 404, nunca dos asientos);
  2) cuenta las líneas que haya en `_CobrosTPV` de esa empresa con UPDLOCK/HOLDLOCK y, si hay alguna, 409 (contabilizar el diario se
  las llevaría); 3) `ContabilidadService.CrearLineasYContabilizarDiario(lineas, db)` (prdContabilizar en la misma conexión); 4) borra el
  prepago (`Factura IS NULL`, exactamente una fila) y, si es automático, con `SESSION_CONTEXT 'NestoAPI.PrepagoAutomatico'` en la misma
  sesión (`PermisoPrepagosAutomaticos.SQL_PERMITIR/SQL_QUITAR`, para `trgPrepagosProteger`); 5) rastro en `Modificaciones` (Tabla
  «Prepagos», Anterior = Id, empresa, pedido, importe, cuenta, concepto, origen y fecha de cobro; Nuevo = «PasadoAlExtracto: asiento N
  del dd/MM/yyyy en _CobrosTPV, cliente, «concepto»», Usuario). Cualquier fallo deshace los cinco pasos: el dinero nunca queda en el
  extracto Y en el pedido ni en ninguno de los dos.
- **Cobros automáticos** (enlace, app, financiera, canal externo): se pueden pasar (el dinero va entero al extracto; el ensayo lo avisa).
- **Nesto**: `PrepagoDTO.Id` y `PrepagoDTO.PuedePasarAlExtracto` ADITIVOS en el GET del pedido (`GestorPedidosVenta.LeerPedido` pone el
  Id; `GetPedidoVenta` marca el botón con `ReglaPrepagoAlExtracto.MarcarPuedePasar`: sin factura, importe ≠ 0 y el permiso del token,
  sin consultas nuevas). El PUT los ignora (los prepagos se emparejan por concepto). En la pestaña Pago, botón «Pasar al extracto» por
  fila; con cambios sin guardar pide guardar antes; ensayo, confirmación con la frase y los avisos («Cancelar» por defecto), real y
  recarga del pedido (`DetallePedidoViewModel.PrepagoAlExtracto.vb`, `ControlesUsuario/Services/ServicioPrepagoAlExtracto.cs`).
- **Cliente genérico de la tienda (31517)**: mientras el pedido tenga líneas sin facturar, este cobro no sale en el invariante nocturno
  `extracto-tienda-con-pendiente` (30/12/26, pedido 930634); si se factura y sigue pendiente, sí (docs/claude/plataforma-avisos.md).
- Sin comprobar: contra la BD real (FechasPermitidas con una fecha de cobro de un periodo cerrado: lo dirá prdContabilizar y no se hace
  nada), ni con el pedido 930634.
- Tests: `PrepagoAlExtractoTests` (API) y `PrepagoAlExtractoDetalleTests` (Nesto, PedidoVentaTests).

## Borrar un pedido cuyo enlace cobrado ya está contabilizado y liquidado (incidencia 1748, 22/12/26)

Caso: María José no podía borrar el presupuesto 933023 («tiene un cobro por enlace de pago de 225,00 €»). El enlace (PagosTPV 1233, orden
044D06C42231) se cobró, se contabilizó el 18/12 en el extracto de la clienta 42231 (apunte «Pago TPV», TipoApunte 3, Nº Documento
4D06C42231) y quedó liquidado con la factura CV2600884 de OTRO pedido (933767). El dinero ya estaba aplicado; la regla no lo miraba.

- `LectorBorrarPedidoVentaSql.Leer`: de los enlaces «Autorizado» del pedido, los que tienen su apunte «Pago TPV» en el extracto y NINGUNO
  con pendiente (`SQL_ENLACES_YA_APLICADOS`, el mismo criterio que la invariante `pedido-vacio-con-cobro` del 14/12/26: TipoApunte 3 y
  Nº Documento = `RIGHT(RTRIM(NumeroOrden), 10)`; NO el cobro a mano que la invariante acepta desde el 30/12/26) dejan de contar en `DatosBorrarPedidoVenta.CobradoPorEnlaces` y pasan a
  `CobradoPorEnlacesYaAplicado` (informativo). `CobradoEnMarcha` es la parte pura. Una consulta más, solo si hay enlaces cobrados.
- Sigue impidiendo borrar (y vaciar, y traspasar: es la misma regla): el enlace cobrado SIN contabilizar, el contabilizado con pendiente
  (dinero a cuenta del cliente) y el «Pendiente». Si la lectura falla, todo cuenta, como antes.
- La regla `ReglaBorrarPedidoVenta` no cambia. Tests en `ReglaBorrarPedidoVentaTests`. La consulta se probó a mano con el 1233.

## Cobro por encima del total al modificar un pedido: 409 COBRO_SUPERA_TOTAL confirmable (Carlos 21/12/26, confirmado 22/12/26)

Caso: en el 933660 se quitaron líneas después de cobrarlo y el cliente se quedó con 8,47 € pagados de más sin que nadie se enterara.
Decisión: la opción (3) del repaso de arriba, como `PRODUCTOS_REPETIDOS`.

- **Cuándo**: en el PUT de `api/PedidosVenta`, si el cliente manda `AvisaCobroSuperaTotal = true` (el Nesto nuevo, siempre), el total del
  pedido BAJA con este cambio (quitar o vaciar líneas, bajar cantidad, precio o descuento, quitar portes…) y lo cobrado pasa a superar el
  total nuevo, o a superarlo en más que antes. Si ya sobraba y el cambio no lo empeora, no se pregunta; menos de un céntimo no cuenta.
  El Edén nunca. Sin el campo (NestoApp, TiendasNuevaVision, Nesto viejo, llamadas internas como unir pedidos) se guarda como siempre.
- **Total** = suma de `Total` de las líneas pendientes, en curso y en albarán (Estado −1..3; ni presupuestos, ni notas procesadas, ni
  facturadas: lo facturado ya no tiene prepago sin facturar), antes de tocar las líneas y con las líneas tal como se van a guardar
  (portes repuestos o quitados, cupón, cheque e IVA de la cabecera incluidos), justo antes de cambiar la fecha en la agencia y de guardar.
- **Cobrado** = prepagos sin facturar del pedido tal como quedan tras el PUT (los que el propio PUT quita no cuentan) + enlaces de pago
  «Autorizado» del pedido (LA lectura `LectorEnlacesPagoPedido.Leer`: pedido guardado o concepto) cuyo cobro NO es ya un prepago (#849:
  algún prepago de la empresa lleva su `NumeroOrden` en `ConceptoAdicional`, el mismo criterio que la invariante `pedido-vacio-con-cobro`),
  para no contarlo dos veces. Los enlaces solo se leen si el cliente avisa y el total baja; si la lectura falla, cuentan solo los prepagos
  (ELMAH «[Cobro supera el total]»).
- **El 409** (nada guardado): `error.code` = `COBRO_SUPERA_TOTAL`, `error.message` = «Con este cambio sobran 8,47 € de lo que el cliente
  ya ha pagado. ¿Quiere guardar igualmente? Se avisará a Administración.» y `error.details` = `{ cobrado, totalAnterior, totalNuevo,
  sobra, sobraAntes, puedeConfirmar: true }`. Sí → el mismo PUT con `ConfirmarCobroSuperaTotal = true`.
- **Guardado con la confirmación**: rastro en `Modificaciones` en el mismo SaveChanges (Tabla `CobroSuperaTotal`; Anterior = empresa/pedido,
  cliente, total anterior, cobrado y lo que ya sobraba; Nuevo = total nuevo y lo que sobra; Usuario = el de auditoría), aviso
  `CobroSuperaTotal` en la respuesta y en el correo de la modificación («El pedido N se queda en X € y el cliente ya ha pagado Y €: sobran
  Z €. Se ha avisado a Administración.») y, ya guardado, campana a cada miembro del grupo Administración del dominio por Hangfire
  (`ServicioCobroSuperaTotal.AvisarAdministracion`, sin reintentos; título «Cobro de más en el pedido N», cuerpo con el cliente y su nombre,
  el total, lo cobrado, lo que sobra, «Devuélvalos o déjelos a cuenta.» y quién lo guardó; Tipo `CobroSuperaTotal`). Nadie avisado = ELMAH.
- **Código**: `Infraestructure/PedidosVenta/ReglaCobroSuperaTotal.cs` (regla pura, `ILectorCobroPedido`/`LectorCobroPedidoSql`,
  `ServicioCobroSuperaTotal`); en el controller solo el total de antes, la llamada a `Comprobar`, el rastro y el aviso (sustituibles en tests:
  `LectorCobroPedido`, `EncoladorAvisoCobroSuperaTotal`). Tests: `CobroSuperaTotalTests` (API) y en Nesto `CobroSuperaTotalDetalleTests` y
  `CobroSuperaTotalPlantillaTests`.
- **Nesto** (detalle y plantilla, por `GuardadoPedidoConAvisos`): `CobroSuperaTotalException` en Nesto.Models; manda siempre el aviso,
  pregunta con «No» como botón por defecto (`ShowConfirmationAnswer(…, porDefectoNo: True)`, parámetro `preguntarPorDefectoNo`) y reenvía
  confirmando; la confirmación vale para los reintentos del mismo guardado y se olvida en el siguiente. NestoApp: issue aparte con el contrato.
- **Lo que NO cubre** (no se ha tocado): Nesto viejo (el 933660 nació ahí: borró los portes); el traspaso a la empresa espejo, que deja la
  cabecera vacía con su cobro a propósito; la agrupación (P.O., fin de mes) si el prepago se queda con menos líneas; los PUT de NestoApp y
  TiendasNuevaVision mientras no manden el campo; y un cobro que llega por encima del total (un enlace por más importe que el pedido), que no
  es un cambio del pedido.
