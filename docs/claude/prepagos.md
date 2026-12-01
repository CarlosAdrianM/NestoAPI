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
    y el asiento son de la empresa de origen). Si el origen se queda sin líneas borra la cabecera: si un prepago lo impide o queda colgando,
    lo verá el vigilante (medida 2). Pendiente de decidir con Administración.
  - **Nesto viejo** y los procedimientos de la BD (`prdAgruparAlbaranesVta` del fin de mes de Nesto viejo, capado #898) mueven líneas sin
    pasar por la API: los cubre solo el vigilante (medida 2).
- Tests: `PrepagosSiguenLineasTests`.
