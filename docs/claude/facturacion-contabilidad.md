# Facturación, cobros y contabilidad

Documentación de NestoAPI para Claude, por temas (el índice está en `CLAUDE.md`). Redondeo, documentos que no salen, Facturae, rectificativas, abonos, proyectos, informes de tienda.
Lo nuevo de este tema se apunta aquí, en su sección o en una nueva; en `CLAUDE.md` solo se toca su línea del índice.

### Rounding System (Issues #242/#243)
The application uses `RoundingHelper` for all decimal rounding operations:
- **Location**: `Infraestructure/RoundingHelper.cs`
- **Default mode**: `AwayFromZero` (commercial rounding, compliant with Spanish legislation)
- **Rollback**: Set `RoundingHelper.UsarAwayFromZero = false` to revert to VB6-style `ToEven` rounding
- **SQL Server**: Uses `ROUND()` which is already AwayFromZero - no changes needed
- **Auto-fix preventivo**: `ServicioFacturas.CrearFactura()` recalcula las líneas del pedido ANTES de llamar al stored procedure de facturación. Esto previene errores de descuadre causados por diferencias de redondeo entre C# y el SP `prdCrearFacturaVta`. Desde el 02/12/26 solo el desvío REAL se apunta en ELMAH (ver «Recálculo de líneas antes de facturar» abajo).
- **Restricción BD (CK_LinPedidoVta_5)**: `([bruto]=[precio]*[cantidad] OR [tipolinea]<>(1))` - Esta restricción impide modificar Bruto sin modificar también Precio. Por eso el auto-fix NO puede cambiar Bruto.
- **CLAVE PARA EL ASIENTO CONTABLE (02/12/25)**: El SP `prdCrearFacturaVta` construye el asiento usando:
  - HABER Ventas (700): `SUM(ROUND(Bruto, 2))`
  - DEBE Descuentos (665): `SUM(ROUND(Bruto * Dto, 2))`
  - La diferencia (Ventas - Descuentos) debe coincidir con `SUM(BaseImponible)`
- **Cálculo correcto de líneas (coherente con el asiento contable)**:
  - `Bruto = Cantidad * Precio` - **NO se puede redondear** por restricción `CK_LinPedidoVta_5`
  - `ImporteDto = ROUND(Bruto * SumaDescuentos, 2)` - Se redondea el descuento ANTES de restar
  - `BaseImponible = ROUND(Bruto, 2) - ImporteDto` - **USAR ROUND(Bruto, 2)** para que cuadre el asiento
  - `ImporteIVA = BaseImponible * PorcentajeIVA / 100` - Sin redondear (precisión completa)
  - `ImporteRE = BaseImponible * PorcentajeRE` - Sin redondear (precisión completa)
  - `Total = BaseImponible + ImporteIVA + ImporteRE` - Sin redondear (precisión completa)
- **Por qué ROUND(Bruto, 2) en BaseImponible**: Si Bruto tiene más de 2 decimales (ej: 67.4325 de CanalesExternos), la diferencia con ROUND(Bruto,2) (ej: 67.43) se acumula en múltiples líneas y descuadra el asiento. El SP usa ROUND(Bruto,2) para Ventas, así que BaseImponible debe calcularse igual.

Related files:
- `RoundingHelper.cs` - Rounding logic with configurable mode
- `ValidadorDescuentoPP.cs` - Validates early payment discount calculations
- `ServicioFacturas.cs` - Auto-fix preventivo en `CrearFactura()` y `RecalcularLineasPedido()`
- `GestorFacturacionRutas.cs` - Logs detailed diagnostics on mismatch errors
- `GestorPedidosVenta.cs` - `CalcularImportesLinea()` calcula Bruto, ImporteDto, BaseImponible con redondeo correcto
- `RoundingHelperTests.cs` - Tests documentando el comportamiento de redondeo y cálculo de líneas

### Recálculo de líneas antes de facturar: a ELMAH solo el desvío real (Carlos 02/12/26)
- El recálculo preventivo (`ServicioFacturas.RecalcularLineasPedido`, antes de `prdCrearFacturaVta`) se hace IGUAL que antes (mismo UPDATE,
  misma tolerancia 0,0001). Lo que cambia es qué se apunta: ELMAH decía «AUTO-FIX DE DESCUADRE… Se detectó un error de descuadre… se
  reintentó la factura… el usuario NO vio ningún error», que era FALSO (resto del diseño reactivo antiguo: no hay error ni reintento).
- LA REGLA (pura) `ReglaDesvioLineasFactura` (`Infraestructure/Facturas/ReglaDesvioLineasFactura.cs`) sobre TODAS las líneas que se facturan
  (`LeerLineasRecalculadasAsync`: actual y nuevo de BI, Dto, %IVA, %RE, IVA, RE y Total):
  - COSMÉTICO: solo cambian el Total y/o el ImporteIVA/ImporteRE de alguna línea en menos de un céntimo y la suma de los Total por
    (%IVA, %RE), redondeada a 2 como el SP, no se mueve. Caso de varias veces al día: el Total guardado con 2 decimales (50,64 frente a
    50,6385). Va a `Debug`/`Trace`, no a ELMAH.
  - REAL: cambia la BI, el ImporteDto, el %IVA o el %RE de alguna línea, un Total/IVA/RE en un céntimo o más, o la suma de un tipo de IVA
    se mueve (por tipo, sin compensar entre tipos: el SP factura por tipo). Va a ELMAH con título veraz «Líneas del pedido 1/N recalculadas
    antes de facturar: cambia la base imponible de 2 líneas; …» y el detalle por línea (solo las columnas que cambian). Se mantiene
    `Data["TipoError"] = "AUTO_FIX_DESCUADRE"` para las búsquedas de siempre, y `Data["Desvio"] = "Real"`.
- ¿Quién redondea el Total? Sombra en la BD: `Scripts/Sombra_LinPedidoVta_TotalRedondeado.sql` (lo lanza Carlos como sa): tabla
  `dbo.LinPedidoVtaTotalRedondeadoSombra` y desencadenador `trgLinPedidoVtaTotalRedondeadoSombra` (AFTER INSERT, UPDATE) que SOLO apunta
  (programa, equipo, login, usuario de la línea, si es Nesto viejo, nivel de desencadenador) las filas con estado -1..2, `Total = ROUND(Total,2)`
  y `Total` distinto de BI+IVA+RE en más de 0,0001, nuevas o con el Total cambiado. Sale en la primera línea si no hay ninguna, TRY/CATCH sin
  relanzar y XACT_ABORT OFF. La consulta para leerlo y el DROP para quitarlo, al final del script. Tests: `ReglaDesvioLineasFacturaTests`
  (el caso real de 9 líneas, base 381,43 y total 461,53: cosmético).

### Documentos que no salen: empresa espejo, serie GB y pedidos sin IVA (Carlos 25/11/26)
- LA REGLA (pura) `ReglaDocumentoNoDescargable` (`Infraestructure/Facturas/DocumentoNoDescargable.cs`): no sale hacia fuera (a) nada de la empresa
  espejo (3), (b) una factura de una serie sin descarga (`CorreoDesdeFactura` null: GB, lo de siempre) ni (c) el pedido, albarán, proforma,
  presupuesto o nota de un pedido que va a la espejo (`ServicioTraspasoEmpresa.VaAEmpresaEspejo(cab.IVA)`: IVA NULL o en blanco). 403 con un
  único texto «El documento {número} no se puede descargar.». `ComprobadorDocumentoDescargable` lee la cabecera (pedido o albarán que no
  existe: sigue y da su «no existe»).
- Salidas: GET api/Facturas (PDF; número entero = pedido) y api/Facturas/FacturaJson, GET api/AlbaranesVenta, POST api/Facturas/EnviarPorCorreo
  (empresa 3), enlace de descarga/WhatsApp (`ProveedorDocumentosEnlace`: ni se crea ni se sirve; un enlace antiguo da la página de «no
  encontrado»), correo del pedido (`ProveedorDocumentosCorreo.PdfPedido`), envío diario y trimestral (fuera la empresa 3) y adjuntos de las
  domiciliaciones (ni espejo ni GB). El correo de agencias ya lo hacía desde 2020 (`GestorEnviosAgencia`, IVA null o pedido en la 3).
- NO pasa por aquí (interno, a propósito: la regla no está dentro de `GestorFacturas.LeerPedido/LeerAlbaran`): Facturar rutas y su impresión,
  documento de la nota de entrega/recogida, packing (`PasosDocumentosEnPapelApi`, que llama al gestor y no al endpoint), etiquetas, correo
  interno del pedido, prueba de entrega.
- **Las cuatro que quedaban (Carlos 25/11/26)**: (1) «No se puede imprimir en ningún caso»: `GET api/PedidosVenta/{empresa}/{pedido}/DocumentosImpresion`
  (Cajas de Nesto tras cobrar) con empresa espejo, pedido sin IVA o factura que no se sirve → 200 con las tres listas vacías y `Mensaje` = el único
  (LA REGLA `ReglaDocumentoNoDescargable.DocumentoQueNoSeImprime`, que elige el documento como el gestor: factura salvo FDM, albarán o nota): el cobro
  sigue, solo no se imprime (Nesto, sin cambios: sin bytes nuevos se queda con los de CrearFactura). Y `CrearFactura` en papel (`DocumentoFacturaDetalle`):
  una factura de la espejo o de serie sin descarga no lleva PDF ni se imprime en el servidor (Nesto no imprime sin `DatosImpresion`). `DebeImprimirDocumento`
  solo mira comentarios: sin cambios. (2) `GET api/Facturas/Facturae` (también `comprobar=true`): 403 texto con el mensaje único, antes de leer nada
  (después del 403 de permisos). (3) 347 (`ExtractosClienteController.GetModelo347` y `Modelo347Pdf`): con la empresa espejo, 403 «El documento Modelo 347
  no se puede descargar.»; con la 1 nunca mezcló empresas (filtro `Empresa == empresa`, ahora en `MovimientosModelo347`, mismas cifras). (4)
  `ServicioFacturasAmazon.FacturarYSubirAsync`: pedido sin IVA o de la espejo (antes de preguntar a Amazon ni facturar) o factura resultante que no se
  sirve (antes del PDF) → no sube, ELMAH «[Amazon] factura no descargable omitida: …» y respuesta Estado OMITIDA con el mensaje en Avisos.

### Facturae para FACe por B2Brouter (NestoAPI#903, 24/11/26; gemela Nesto)
- Cinco o seis facturas al año a organismos públicos: la API genera el fichero Facturae 3.2.2 SIN firmar de una factura YA emitida y Carlos lo
  importa en b2brouter.net («importar factura emitida»), que lo firma y lo manda a FACe. Nada de certificados, firma ni envío. Solo LECTURA.
- `GET api/Facturas/Facturae?empresa=1&factura=NV26…` (`FacturaeController`; Administración, Dirección, Informática; cliente de la tienda 403) →
  `application/xml` UTF-8 «Facturae_{número}.xml»; 404 sin factura; 400 de usted con TODO lo que falta. Opcionales que GANAN sobre lo guardado:
  `oficinaContable`, `organoGestor`, `unidadTramitadora`, `organoProponente`, `suPedido`, `expediente`, `contrato`. `comprobar=true` → JSON
  `ComprobacionFacturaeDTO` (Listo, Faltas, Avisos, centros, referencias, base, impuestos, total, vencimientos con PaymentMeans e IBAN).
- Datos (`ServicioFacturae`, sin lecturas nuevas de facturación): la factura del PDF (`GestorFacturas.LeerFactura`: datos fiscales guardados, NIF,
  totales, vencimientos e IBAN de la empresa), sus líneas (`CargarCabFactura`: IVA y RE por línea), el NIF de la empresa (`CargarEmpresa`), las
  originales de una rectificativa (`ServicioFacturas.CargarFacturasRectificadas`, la de Verifactu, ahora internal) y los DIR3. Emisor = dirección
  «Empresa» del PDF; receptor = la «Fiscal»; los centros llevan la dirección fiscal del cliente. ReceiverTransactionReference de cada línea (Carlos
  25/11/26, «si tenemos PO lo ponemos; si no, ponemos el nuestro»): el parámetro `suPedido` > `CabFacturaVta.SuPedido` (#723) > el número de
  NUESTRO pedido de esa línea (`LinPedidoVta.Número`; una factura de varios pedidos lleva el suyo en cada línea) con el aviso «No consta el pedido
  del organismo: se pone nuestro número de pedido (931472) como referencia.» (ya no el de «falta la referencia»). `comprobar=true`: `SuPedido` = lo
  que sale (varios, separados por coma) y `OrigenSuPedido` «Parametro» | «Factura» | «NuestroPedido». Expediente (FileReference) y contrato solo
  por parámetro (TextMax20: más largo = falta; un P.O. de más de 20 es falta, no se cambia por el nuestro).
- LA REGLA (pura) `ConstructorModeloFacturae` + escritor `GeneradorFacturae` (`Infraestructure/Facturas/Facturae/`): cabecera por (IVA, RE) como el
  PDF y Verifactu (base = suma; cuota = ROUND(suma ImporteIVA, 2); RE = ROUND(suma RE × base, 2)); línea: TotalCost = Bruto, Discount = ImporteDto
  (con DiscountRate), el redondeo ROUND(Bruto,2) − Bruto como Charge (sube) o Discount (baja) «Redondeo a céntimos», GrossAmount = la base; cuotas de
  línea a 2 y la línea mayor de cada tipo se lleva el céntimo. Si el total no es el de la factura o los vencimientos no lo suman: falta. Número SIN serie
  (`NumeroSinSerie`) + InvoiceSeriesCode; BatchIdentifier = NIF + número + serie. Rectificativa: OR + Corrective (ReasonCode 16, CorrectionMethod 02
  «por diferencias», la «I» de Verifactu; varias originales: la primera y las demás en el texto adicional; sin vinculación: falta). Pago: TRN y CNF →
  04 con el PRIMER IBAN de la empresa (aviso si hay varios), RCB 02, EFC 01, TAR 19; otra (CHC…) → falta. Hijos sin espacio de nombres (unqualified).
- DIR3: `dbo.ClientesFacturaElectronica` (Empresa, Cliente, Contacto; OficinaContable, OrganoGestor, UnidadTramitadora, OrganoProponente NULL y
  sus nombres; fuera del EDMX, `Scripts/Issue903_ClientesFacturaElectronica.sql`). `GET/PUT api/Clientes/FacturaElectronica` (mismos grupos; PUT: los
  tres obligatorios, `ReglasDir3`: 9, letra + al menos 5 cifras; los tres vacíos = quitar; rastro en Modificaciones; sin tabla 503, el GET vacío).
  Lectura: la del contacto o, si el cliente tiene UNA sola fila, esa. Siguiente corte (si hace falta): subirlo por la API de B2Brouter.

### Rectificativa de una rectificativa (NestoAPI#892, caso RV2600189, Carlos 24/11/26: se permite y se declara bien)
- Invertir una RV con destino en serie rectificativa (añadir a su propio pedido RV) = `ReglaRectificativaDeRectificativa.EsRectificarRectificativa`
  (`Infraestructure/Rectificativas/RectificativaDeRectificativa.cs`): se vinculan las líneas POSITIVAS a la línea de la RV de origen (`SeVincula`), al facturar
  en el acto (`GuardarVinculacionesRectificativa`) o en `RectificativaPendiente`; se envía como R por diferencias de esa RV (el mapeador no mira el signo).
  Con pedido nuevo sigue siendo deshacer el abono en NV (`EsDeshacerAbono`, 11/11/26). Lo de siempre (vincular las negativas) no cambia.
  Un abono no se deshace dos veces (Carlos 24/11/26): `MotivoNoSePuedeAbonar` + `ReglasAbonoCopiaFactura.MotivoYaCorregida` (todo o nada, como la de ventas)
  paran invertir una RV con alguna línea negativa ya vinculada o pendiente («La rectificativa RV2600186 ya está corregida por la RV2600189…»), vaya a RV o a NV;
  lo deshecho por el camino NV deja desde NestoAPI#907 (25/11/26) su rastro en Modificaciones (Tabla `AbonoDeshecho`, Anterior «empresa|RV», Nuevo = JSON
  con el pedido nuevo y las líneas negativas deshechas; `AbonosDeshechos.cs`, sin script) y `MotivoNoSePuedeAbonar` lo suma a las correcciones: solo
  las líneas que siguen en el pedido nuevo (borrado = ya no bloquea), con su factura o «el pedido N (sin facturar)». Si el rastro no se puede leer o
  escribir, ELMAH y como antes. Lo deshecho por NV antes del 25/11/26 no tiene rastro.
- Auto-curado del job (`ServicioFacturas.GenerarVinculacionesRectificativaDeRectificativa`, tras el LIFO de #38 si este no hace nada): RV/RC sin
  vinculaciones, sin ninguna línea negativa, todas las positivas con producto. LA REGLA (pura) `Casar`: todas casan una a una (producto, cantidad exactamente
  contraria) con UNA rectificativa anterior del mismo cliente (no una NV con negativa), sin lo ya corregido (vinculaciones o pendientes); gana la del mismo
  pedido, si no la más reciente; dos del mismo día sin la del mismo pedido → no cura. Si no cura, el correo del job dice «rectificativa en positivo» (no «devolución»).

### Copiar o abonar solo unos albaranes o unas líneas de una factura (NestoAPI#899 y #863, Carlos 24/11/26)
- Por qué: para dejar una factura por P.O. (27593, NV2616046) hubo que copiar facturas ENTERAS y borrar líneas con un script, porque la API no
  dejaba elegir y el PUT del pedido copiado recalculaba los portes; y una devolución PARCIAL de la agencia (#863) obligaba a abonar y rehacer todo.
- `POST api/PedidosVenta/CopiarFactura` admite, opcionales y aditivos: `Albaranes` [Nº Albarán] y `Lineas` [{NumeroOrden (alias de entrada
  `NumeroLinea`), Pedido? (solo si la factura agrupa pedidos y ese Nº Orden está en varios), Cantidad? (1..|la de la línea|; sin ella, entera)}],
  y `LineasNoVendibles` [Nº Orden] (#863 corte 1: solo un comentario «[Vuelve estropeado, no vendible: … Hay que regularizar el stock a mano]» en el
  abono). Sin ellos, todo como siempre. LA REGLA (pura) `ReglaSeleccionCopiaFactura.Elegir` (`Infraestructure/Rectificativas/SeleccionCopiaFactura.cs`):
  entran las de los albaranes (SIN las de cuenta contable: portes y comisión solo si se piden como línea) más las líneas pedidas (manda su cantidad,
  con el signo de la línea); todos los errores juntos y de usted (albarán o línea que no es de la factura, repetida, cantidad 0 o de más, Nº Orden
  ambiguo, nada que copiar) → 400 y nada creado. Solo con UNA factura (`MotivoVariasFacturas`, 400 `COPIA_FACTURA_SELECCION_VARIAS_FACTURAS`).
- Copia FIEL: con selección se copian precio, descuentos y DescuentoPP de la factura aunque haya cambio de cliente y `MantenerCondicionesOriginales`
  = false (decisión: «no recalcula portes ni precios»); la copia nunca pasó por el PUT, así que no se añaden portes. La línea origen no se toca
  (las cantidades elegidas van aparte, en memoria). Comentario «[Copia parcial de factura X: albaranes 101, 104; líneas 1 (2 unidades de 5)]»
  o «[Rectificativa parcial de …]»; en el rehecho, «… [Solo: …]».
- No abonar dos veces, por unidades: `ReglasAbonoCopiaFactura.LineaVendida.CantidadQueSeAbona` (null = entera, como antes): `MotivoYaAbonado` deja si
  ya abonado (rectificativas + RectificativaPendiente) + lo de ahora ≤ lo vendido («17404 (4 de 5 ya abonadas: quedan 1 y se piden 2)»);
  `MotivoYaCorregida` igual para deshacer una parte de una línea negativa. Con la línea entera, lo de siempre (cualquier abono anterior la bloquea).
  Vinculaciones (`LinFacturaVtaRectificacion`, al facturar o en RectificativaPendiente) y rastro de #907 (`ReglaAbonoDeshecho.Construir`, ahora con la
  cantidad COPIADA): solo de lo copiado.
- Los tres modos: abono, abono + rehacer (#699: abono y pedido nuevo con lo mismo; sin `IncluirPortes` el rehecho lleva además los gastos de envío de
  la factura a 0 € aunque no se elijan, `GestorCopiaPedidos.LineasDelPedidoRehecho`, para que el picking no los cobre otra vez) y abono + cargo (los
  dos con la misma selección). Respuesta: `UnidadesCopiadas` y `ImporteCopiado` (aditivos, de `LineasCopiadas`).
- `GET api/PedidosVenta/CopiarFactura/Lineas?empresa=&factura=` (`CopiarFacturaLineasController`, cualquier empleado; cliente de la tienda 403; 400 sin
  datos; 404 sin factura; vale el número de pedido de una sola factura) → {Empresa, Factura, Albaranes, Lineas [{Pedido, NumeroOrden, Albaran,
  FechaAlbaran, TipoLinea, EsCuentaContable, EsGastosEnvio, Producto, Texto, Cantidad, YaAbonada, QuedanPorAbonar, Precio, BaseImponible,
  CodigosBarras}]}.
- **Códigos de barras en el GET de líneas (#863, 01/12/26)**: `CodigosBarras` [string] en cada línea (aditivo, nunca null): todos los activos del
  producto (ProductosCodigosBarras activos + `Productos.CodBarras`), el principal el primero y solo GTIN válidos, para marcar la línea leyendo con la
  pistola. Con el núcleo de Ariadna (`CompletadorCodigosBarras` + `RepositorioCodigosBarras.CodigosActivos`): UNA lectura para todos los productos de
  la respuesta (en tandas de 500). Las de cuenta contable (portes, comisión) van vacías y ni se buscan. Si la lectura falla: ELMAH y la lista sin
  códigos (no se pierde el GET). Lo hace `CopiarFacturaLineasController.CompletarCodigos`, no el gestor. El corte 2 de `LineasNoVendibles` sigue igual.
- Gemela en Nesto (#638): en «Copiar factura», marcar albaranes o líneas y cantidad, con lo ya abonado (el GET) y la casilla «no vendible».

### Abonar solo lo comprado (NestoAPI#891, Carlos 24/11/26; EN SOMBRA, no frena nada)
- LA REGLA (pura, lo decidido) `ReglaAbonoSoloLoComprado` (`Infraestructure/PedidosVenta/AbonoSoloLoComprado.cs`): una línea de abono (producto, cantidad < 0,
  -1..2; sin cupón ni cheque regalo, que son descuentos) cabe si facturadas − abonadas en factura − abonadas en OTROS pedidos sin facturar ≥ lo que abona, sin
  límite de tiempo; texto «Del 41752 este cliente tiene facturadas 3 y ya abonadas 3: no se puede abonar 1 unidad.». Lectura en UNA consulta
  (`LectorCompradoParaAbonoSql`, LinPedidoVta Estado 4, NOLOCK). Copiar factura ya frena por línea (`ReglasAbonoCopiaFactura`, #892/#907): no se toca.
- Sombra: tras guardar (POST y PUT de PedidosVenta), si alguna no cabe, una línea en ELMAH «[Abono de lo no comprado #891, sombra]» (cliente entero,
  empresas 1 y 3: solo lo que no cabría de ninguna manera). Sin líneas de abono no lee nada; nunca lanza. POR DECIDIR (issue): dónde frena, cliente o
  contacto, empresas, otros caminos (recogidas #757, devueltos, Nesto viejo), descuentos en negativo y quién se la salta.

### Proyectos: imputar ingresos y gastos y cuenta de explotación (NestoAPI#901 corte 1, Carlos 25/11/26)
- Cada convocatoria de un curso del SEPE (IMPE0210-2026-1), feria, evento o campaña es un PROYECTO. Se imputan DESPUÉS de contabilizar apuntes de
  Contabilidad (cuentas 6 y 7) por IMPORTE (se enseña el porcentaje); la contabilidad ni sus SP se tocan. `dbo.Proyectos` + `dbo.ProyectosImputaciones`
  (fuera del EDMX, `Scripts/Issue901_Proyectos.sql`; sin ellas, 503 «SIN_TABLA»). Cada imputación guarda una FOTO del apunte (cuenta, fecha, concepto,
  documento, asiento, debe, haber, tercero del asiento por ExtractoProveedor/ExtractoCliente).
- CONVENCIÓN DE SIGNOS (una sola, `ReglasProyectos`): importe del apunte = |Debe − Haber|; la imputación SIEMPRE positiva; 6xx = Gasto, 7xx = Ingreso; en
  su lado natural (gasto al Debe, ingreso al Haber) suma y al contrario (abono) RESTA (`Signo`, `Efecto`). Resultado = ingresos − gastos; margen sobre ingresos.
- LAS REGLAS (puras): `ReglasProyectos` (código ≤ 20, A-Z/cifras/- _ . /, mayúsculas, único por empresa → 409 CODIGO_REPETIDO; tipos CursoSEPE/Evento/Feria/
  Campana/Otro; cerrado = sin cambios ni imputaciones nuevas, PROYECTO_CERRADO; borrar solo abierto y sin imputaciones; `DecidirReparto`: el PUT SUSTITUYE
  el reparto de un apunte, todo o nada, misma empresa, importes > 0, un proyecto una vez, suma ≤ apunte + 1 céntimo, 409 APUNTE_NO_EXISTE/APUNTE_CAMBIADO,
  aviso si el apunte cae fuera de las fechas del proyecto) y `CalculoCuentaExplotacionProyecto` (cuenta de explotación, totales y comparativa).
- `RepositorioProyectos` (ADO, NestoConnection): el reparto va en una transacción con `sp_getapplock` «ProyectoImputacionApunte:{empresa}:{nº orden}» (otro
  a la vez → 409 APUNTE_OCUPADO) y los proyectos leídos con UPDLOCK (cerrar espera); rastro en Modificaciones (Tablas `Proyecto` y `ProyectoImputacion`, JSON
  antes/después). Apuntes por imputar: UNA ida (página topada a 500 + sus imputaciones), NOLOCK.
- `ProyectosController` (Administración, Dirección, Informática; cliente de la tienda 403; Reabrir solo Dirección): `GET/POST api/Proyectos`, `GET/PUT/DELETE
  api/Proyectos/{id}`, `POST …/{id}/Cerrar|Reabrir`, `GET api/Proyectos/ApuntesPorImputar`, `GET/PUT api/Proyectos/Apuntes/{nº orden}/Imputaciones`,
  `GET …/{id}/CuentaExplotacion[/Excel]` (hojas «Resumen» y «Detalle»), `GET api/Proyectos/Comparativa?ids=|producto=`. Errores {Message, Codigo}.
- Segundo corte (sin hacer): cuentas obligatorias con control «sin imputar» y aviso a Administración, reglas que proponen (proveedor + cuenta → proyecto),
  horas de personal propio (coste interno sin apunte), y propuesta de las facturas de las inscripciones del evento. La pantalla gemela de Nesto ya está (Contabilidad › Proyectos, commit f9468c83 de Nesto).

### Proyectos: reconocer el ingreso por horas ejecutadas (corte 2a, Carlos 02/12/26)
- Los cursos del SEPE son proyectos `CursoSEPE` con `PresupuestoIngresos` = subvención concedida y `HorasTotales`. Cada mes se reconoce como
  ingreso la parte que corresponde a las HORAS impartidas, ACUMULADO (`ReglaEjecucionProyecto`, pura): importe = ROUND(P × (horas ya + horas) / T,
  2, lejos del cero) − importe ya reconocido; así los redondeos no se arrastran y la última cierra el presupuesto exacto. Caso real: IMPP0108,
  360 h y 45.954 €, 20 h de octubre = 2.553,00 € (asiento 1207400 hecho a mano, apunte 7147718).
- Asiento calcado del de octubre: 52200000 al Debe / 74000005 al Haber (`CUENTA_CONTRAPARTIDA_SUBVENCION`, `CUENTA_INGRESO_SUBVENCION`), documento
  `SUBV_MMAA`, concepto por defecto «{producto o código hasta el guion} dd/MM/yy N sesiones (H horas)» (≤ 50), delegación la del proyecto o ALC,
  forma de venta VAR, sin departamento ni centro de coste, tipo de apunte 0, por `IContabilidadService.CrearLineasYContabilizarDiario` en el diario
  `_CobrosTPV` (`ReglaEjecucionProyecto.DIARIO`, un único sitio: ya existe y solo lo llena la API en la misma transacción en que contabiliza; no se
  estrenó diario por no saber si prdContabilizar exige que exista). La fecha tiene que estar permitida para el usuario (prdFechaEsVálida).
- `Scripts/Issue901b_ProyectosEjecucion.sql`: `dbo.Proyectos` + HorasTotales, SesionesTotales, Delegacion; `dbo.ProyectosEjecuciones` (Asiento NULL =
  reservada; Origen Contabilizada/Adoptada; un apunte en una sola ejecución); rellena los 4 cursos (IMPP0108-9545 360/72, IMPP0208-9546 640/128,
  IMPE0210-9543 y -9544 650/130, ALC). Sin él: lo nuevo da 503 SIN_TABLA y lo demás igual (el repositorio detecta las columnas con COL_LENGTH).
- `ProyectoDTO` (aditivo): HorasTotales, SesionesTotales, Delegacion (en el PUT, null = NO TOCAR, para que un Nesto sin estos campos no los
  borre); solo lectura HorasEjecutadas, ImporteReconocido, PorcentajeEjecutado (null sin horas totales).
- `GET api/Proyectos/{id}/Ejecuciones`; `POST api/Proyectos/{id}/Ejecuciones` { Fecha, Horas, Sesiones?, Concepto?, Documento?, Ensayo (por defecto y
  con null, TRUE), Confirmar? }; `POST …/Ejecuciones/Adoptar` { NumeroOrdenApunte, Horas, Sesiones? } (registra un apunte de la 74000005 al Haber ya
  contabilizado a mano, sin contabilizar; avisa si no casa con la regla de tres). Permisos de `ProyectosController`.
- Errores: 404 proyecto; 409 PROYECTO_CERRADO, SIN_PRESUPUESTO_U_HORAS, HORAS_DE_MAS (dice cuántas quedan), EJECUCION_REPETIDA (misma fecha y
  horas, salvo Confirmar; también en ensayo), PROYECTO_OCUPADO, CONTABILIZACION_FALLIDA, APUNTE_YA_ADOPTADO; 400 horas ≤ 0 o con más de 2
  decimales, FECHA_FUTURA (más de 7 días después de hoy), IMPORTE_NO_POSITIVO, concepto > 50, documento > 10, CUENTA_NO_ES_SUBVENCION,
  APUNTE_NO_AL_HABER. Avisos (no bloquean): fecha que no es fin de mes, fuera de las fechas del proyecto, otra ejecución del mismo mes, alguna sin asiento.
- Pasos encadenados, cada uno en su conexión, sin TransactionScope (MSDTC deshabilitado): 1) reservar con `sp_getapplock`
  «ProyectoEjecucion:{id}» y el proyecto con UPDLOCK (decide e inserta la fila sin asiento); 2) contabilizar (su contexto y su transacción); si
  falla, se BORRA la reserva y 409 con el motivo de prdContabilizar; 3) completar la fila con el asiento y el nº de orden de su apunte de la
  74000005 (si falla: ELMAH y aviso con el asiento, «no lo vuelva a contabilizar»); 4) imputar ese apunte al proyecto por `SustituirImputaciones`
  (lo de otros proyectos se queda; si falla, aviso). Rastro en Modificaciones, Tabla «ProyectoEjecucion».
- SIN anular ni borrar ejecuciones en este corte: una equivocada se corrige con un contraasiento a mano (y quitando su fila de
  dbo.ProyectosEjecuciones). Una fila sin asiento que se queda así (caída entre 1 y 3) cuenta como ejecutada y sale en los avisos.

### Proyectos: la concesión de un curso subvencionado, datos iniciales y asiento 47080001/52200000 (corte 2b, Carlos 03/12/26)
- Carlos: «No tengo claro qué cuentas tienen que imputarse siempre, de momento lo dejamos [el control "sin imputar"]. Sí necesito poder meter los
  datos iniciales en la 522, en la del grupo 4, etc. cuando nos conceden un nuevo curso». Hasta ahora la concesión se metía a mano.
- EL ASIENTO, calcado de las concesiones de 2026 hechas a mano (las que ya lee el cuadre de banco): **47080001 al DEBE / 52200000 al HABER** por lo
  concedido, «Nº Documento» = CÓDIGO DEL CURSO (MPE0210), NO el expediente: `ReglaPagoSubvencionCurso.EsConcesion` reconoce la concesión precisamente
  porque su documento no es un expediente (el expediente va en el documento de los COBROS, 47080001 al Haber). Concepto por defecto «Subvención MPE0210
  2026» (año del expediente; las de 2026 añadían «Compromiso contratación»: se puede mandar en `Concepto`). Delegación la del proyecto o ALC, forma de
  venta VAR, diario `_CobrosTPV`, usuario del token, por `IContabilidadService.CrearLineasYContabilizarDiario` (el mismo camino y la misma línea,
  `ReglaEjecucionProyecto.LineaAsiento`, que las ejecuciones). Curso por defecto: el producto o el código hasta el guion SIN la «I» del certificado
  del SEPE (IMPE0210 → MPE0210, como las tres de 2026; avisa); tiene que ser letras + cifras o 400 CURSO_NO_VALIDO. Test que lo ata: la concesión que
  deja la API la reconoce `ReglaPagoSubvencionCurso.Decidir` en el primer pago (25 %).
- Así: concedido − ingreso reconocido = lo que queda en la 52200000 del curso (`PendienteEjecutar`) y concedido − cobrado (Haber − Debe de la
  47080001 con el expediente en el documento) = lo que queda en la 47080001 (`PendienteCobrar`).
- LA REGLA (pura) `ReglaConcesionProyecto` (`Infraestructure/Proyectos/ReglaConcesionProyecto.cs`): proyecto `CursoSEPE` (409 NO_ES_CURSO_SUBVENCIONADO)
  abierto (409 PROYECTO_CERRADO); expediente «AAAA/NNNN» ≤ 10 (también «FCCC/2026/9543…»; 400 EXPEDIENTE_NO_VALIDO) que no sea de otro proyecto (409
  EXPEDIENTE_REPETIDO); importe = el pedido o el presupuesto de ingresos, > 0 y 2 decimales (400 IMPORTE_NO_POSITIVO); fecha (la de la resolución)
  obligatoria y no más de 7 días después de hoy (400 FECHA_FUTURA); horas y sesiones > 0; fin ≥ inicio. Lo concedido PASA A SER el presupuesto de
  ingresos, y horas, sesiones y fechas se ponen en el proyecto si llegan (null = no tocar); con ejecuciones, ni importe ni horas cambian (409
  PROYECTO_CON_EJECUCIONES). Una concesión por proyecto: IDÉNTICA (mismo expediente e importe) → 200 con `YaRegistrada` y sin escribir ni contabilizar
  (idempotente); distinta → 409 CONCESION_YA_REGISTRADA; reservada sin asiento → 409 CONCESION_A_MEDIAS. Si en la 47080001 hay una concesión A MANO
  (al Debe, con el curso en el documento) del mismo curso e importe, desde el 1 de enero del año anterior, que no está en ningún proyecto → 409
  CONCESION_A_MANO con su nº de orden (lo normal es ADOPTARLA) salvo `Confirmar` (también en ensayo); el nº de orden (el de la primera, si hay
  varias) va además como dato en el cuerpo del error, `NumeroOrdenApunte` (junto a `Message` y `Codigo`; es el que se manda a `…/Concesion/Adoptar`;
  Nesto no tiene que sacarlo del texto, que sigue igual; en los demás errores no aparece, `ErrorProyecto.NumeroOrdenApunte`). Avisos: el presupuesto cambia, sin horas
  totales, fecha de otro año que el expediente, código del proyecto que termina en otro número de expediente, el documento sin la «I».
- `Scripts/Issue901c_ProyectosConcesiones.sql`: `dbo.ProyectosConcesiones` (una por proyecto; expediente único por empresa; Asiento NULL = reservada;
  Origen Contabilizada/Adoptada; un apunte de la 47080001 en una sola). Sin él: lo nuevo da 503 SIN_TABLA y lo demás igual. NO rellena nada: las
  cuatro de 2026 se ADOPTAN.
- `GET api/Proyectos/{id}/Concesion` → `ConcesionProyectoDTO` (Registrada, Expediente, Curso, Fecha, Importe, Asiento, Origen, ImporteReconocido,
  PendienteEjecutar, Cobros [{Fecha, Importe, Concepto, Asiento}], Cobrado, PendienteCobrar, Avisos). `POST api/Proyectos/{id}/Concesion` { Expediente,
  Fecha, Importe?, HorasTotales?, SesionesTotales?, FechaDesde?, FechaHasta?, Curso?, Concepto?, Ensayo (por defecto y con null, TRUE), Confirmar? } →
  `ResultadoConcesionProyectoDTO` con las `Lineas` del asiento (en ensayo, las que haría). `POST …/Concesion/Adoptar` { NumeroOrdenApunte, Expediente }:
  registra la concesión hecha a mano sin contabilizar ni tocar el proyecto (404 APUNTE_NO_EXISTE, 400 CUENTA_NO_ES_CONCESION / APUNTE_NO_ES_CONCESION,
  409 APUNTE_YA_ADOPTADO; repetida → YaRegistrada). Permisos de `ProyectosController`. `ProyectoDTO` (aditivo, solo lectura, null sin concesión):
  Expediente, ImporteConcedido, FechaConcesion, AsientoConcesion, PendienteEjecutar, Cobrado, PendienteCobrar (lista y detalle; los cobros, una
  consulta por empresa con concesiones).
- Pasos como las ejecuciones (sin TransactionScope): 1) reservar con el `sp_getapplock` «ProyectoEjecucion:{id}» (el mismo: concesión y horas del
  mismo proyecto no se cruzan), proyecto con UPDLOCK y concesiones de la empresa con HOLDLOCK; cambia el proyecto (rastro «Proyecto») e inserta la
  concesión sin asiento (rastro «ProyectoConcesion»); 2) contabilizar; si falla, se borra la reserva y 409 CONTABILIZACION_FALLIDA (los datos del
  proyecto se quedan, y lo dice); 3) completar con el asiento y el nº de orden del apunte de la 47080001 (si falla: ELMAH y aviso «NO lo vuelva a
  contabilizar»). Sin imputación (la 4708 y la 522 no son 6/7). Sin anular: una concesión equivocada, contraasiento a mano y quitar su fila.
- Medición nocturna: consulta «m» de `CatalogoMedicionConsultas` (la 47080001 al Debe desde el 1 de enero del año anterior y los cobros del último
  expediente). Abierto (preguntas a Carlos): si todas llevan «Compromiso contratación»; si alguna concesión se parte en anualidades o va a otra
  cuenta del grupo 4 (hoy, una sola 47080001); si la delegación de la concesión es la del curso (ALC).

### Proyectos: el coste de la profesora en nómina (corte 2c, Carlos 09/12/26)

Cada mes, a cada curso subvencionado se le imputa la parte de la nómina de su profesora por las horas de curso. Se escriben las cifras del
«Resumen Nómina» de la profesora y la API reparte; no se contabiliza nada (los apuntes de nómina ya están), solo se imputan.

- Cálculo (regla pura `ReglaCosteProfesora`): coste del mes = Coste Cargo E + Prorrata Mes; coste hora = coste del mes / Hor. Trabajada; al curso =
  coste hora × horas de curso. Se parte en tres: sueldo (CCE − SS) a la 64000000 «Haberes del Personal (…)», prorrata a la 64000000 «Prorrata Mes s
  (…)» y SS a la 64200000 «Coste SS empresa (…)». Cada parte con 2 decimales AwayFromZero y el céntimo que falte o sobre va al sueldo para que sumen
  el total redondeado. Casos de los tests: octubre (2153,51 / 587,41 / 261,02, 143 h, 20 h) = 219,03 + 36,51 + 82,16 = 337,70; noviembre (132 h, 60 h)
  = 711,86 + 118,65 + 267,00 = 1.097,51; por horas sin prorrata (2200,28 / 550,28 / 0, 55 h de 55) = 1.650,00 + 0 + 550,28.
- Los apuntes: los de la empresa con documento «NOMINA» del mes, de la cuenta y la delegación de la profesora, con Debe > Haber; la prorrata es la
  de la 64000000 cuyo concepto empieza por «Prorrata». Tiene que haber exactamente UNO de cada parte necesaria (sin prorrata no se busca la suya):
  si no, nunca se adivina, 409 APUNTES_NOMINA_DUDOSOS con `Candidatos` en el cuerpo (los de esa delegación o, si no hay ninguno, los de las otras).
  Se pueden dar a mano (NumeroOrdenSueldo/Prorrata/SS): 404 si no existe, 400 APUNTE_NO_ES_DE_NOMINA si no es de la cuenta, aviso si es de otro
  mes, delegación o documento.
- Delegación de la profesora: la de la petición, la de la ficha (`DelegacionProfesora`) o la del proyecto (ALC si no hay). Profesora: la de la
  petición o la de la ficha (400 FALTA_PROFESORA; aviso si son distintas).
- Horas de curso: por defecto, las de `ProyectosEjecuciones` del curso en ese mes; se pueden cambiar (aviso si no coinciden; sin ninguna, aviso en
  el ensayo y 400 SIN_HORAS_CURSO de verdad). Varios cursos de la misma profesora en una petición; 409 HORAS_DE_MAS si las horas de curso (con las
  de sus otros cursos ya registrados ese mes) pasan de las trabajadas.
- Imputación: por el mismo camino que el reparto a mano (`ReglasProyectos.DecidirReparto` y el `AplicarReparto` común con `SustituirImputaciones`):
  se suma la parte de este curso y lo de los demás proyectos se queda igual; 409 PASA_DEL_PENDIENTE si no cabe en el apunte. Comentario «Eva,
  octubre 2026: 20 h de 143 (coste del mes 2.414,53 €)» (si el curso ya tenía comentario en ese apunte, se encadena con « | »).
- Sin repetir: `dbo.ProyectosCostesProfesora` (índice único proyecto + mes + profesora) guarda las cifras escritas, las horas, las tres partes y sus
  nº de orden. Repetido → 409 COSTE_YA_IMPUTADO salvo `Sustituir` (resta lo anterior por los nº de orden guardados y pone lo nuevo). Si el apunte
  ya tiene algo imputado a ese curso que no sale de esta tabla (una imputación a mano, como la de octubre del proyecto 1 en 7154634/7154646/7154636,
  «Eva, octubre: 20 h de 143…»), 409 APUNTE_YA_IMPUTADO_AL_PROYECTO también en el ensayo: o se quita a mano antes, o `Confirmar` (se suma). La
  imputación a mano de octubre NO se adopta.
- Endpoints (permisos de `ProyectosController`): `GET api/Proyectos/{id}/CostesProfesora` → `CostesProfesoraProyectoDTO` (Profesora,
  DelegacionProfesora por defecto, Costes registrados, HorasPorMes de las ejecuciones, TotalImputado). `POST api/Proyectos/CostesProfesora` y
  `POST api/Proyectos/{id}/CostesProfesora` (este pone el curso si la lista viene vacía; 400 si la lista trae otros) con `PeticionCosteProfesoraDTO`
  { Empresa, Mes, Profesora?, DelegacionProfesora?, CosteCargoEmpresa, CosteSSEmpresa, Prorrata, HorasTrabajadas, Proyectos [{ProyectoId,
  HorasCurso?}], NumeroOrdenSueldo?, NumeroOrdenProrrata?, NumeroOrdenSS?, Sustituir?, Confirmar?, Ensayo (por defecto y con null, TRUE) } →
  `ResultadoCosteProfesoraDTO` (CosteMes, Sueldo, CosteHora con 4 decimales, Apuntes con ImputadoAntes/Importe/PendienteDespues, Proyectos con
  ImporteSueldo/Prorrata/SS, Total, Avisos, Mensaje). `RespuestaErrorProyectoDTO.Candidatos` (aditivo, solo en APUNTES_NOMINA_DUDOSOS).
  `ProyectoDTO` lleva `Profesora` y `DelegacionProfesora` (aditivos; en el PUT null = no tocar, "" = quitarla).
- De verdad, en una transacción sin TransactionScope: `sp_getapplock` «ProyectoCosteProfesora:{empresa}:{yyyyMM}» y, en orden, el de cada apunte
  «ProyectoImputacionApunte:{empresa}:{orden}» (el mismo del reparto a mano), relectura con UPDLOCK, decidir y aplicar; 409 COSTE_OCUPADO /
  APUNTE_OCUPADO si otra persona está a la vez. Rastro en Modificaciones: «ProyectoImputacion» por apunte y «ProyectoCosteProfesora» (nuevo /
  sustituido).
- `Scripts/Issue901d_ProyectosCostesProfesora.sql` (idempotente, SIN lanzar): columnas `Proyectos.Profesora` nvarchar(50) y `DelegacionProfesora`
  nvarchar(3) y la tabla. Sin él: los endpoints nuevos dan 503 SIN_TABLA y lo demás sigue igual (las columnas se miran con COL_LENGTH).
- Una consulta por operación (apuntes NOMINA del mes de las dos cuentas, imputaciones, proyectos, ejecuciones y costes de la empresa y mes, en
  una ida); medición nocturna «r» de `CatalogoMedicionConsultas` (el mes anterior).
- Nesto: botón «Imputar el coste de la profesora…» en Proyectos (solo cursos del SEPE abiertos), diálogo `CosteProfesoraProyectoDialog` con «Ver el
  reparto» (ensayo) e «Imputar»; Profesora y su delegación en la ficha.
- Abierto (preguntas a Carlos): si el documento es siempre exactamente «NOMINA»; si alguna nómina sale al Haber (hoy no se busca); con varias
  profesoras en el mismo apunte, el comentario se encadena y al sustituir no se reescribe la parte de texto de la anterior.

### Cuenta de explotación por sedes: una sola consulta (Carlos 01/12/26)
- `NestoAPI/Infraestructure/Informes/CuentaExplotacionSedes.sql` (antes `Scripts/Consulta_CuentaExplotacionSedes.sql`, que queda como nota; solo
  lectura, tablas temporales; Carlos la lanza en SSMS y pega la rejilla 1 en su Excel). Sustituye a las
  dos consultas que lanzaba seguidas (la de `##CuentaResultadosSede` y la de `#CResultadosSede`, que solo vivían en sus ficheros: los SP
  `prdInformeCuentaResultadosTablaGlobal`/`Dos` de la BD son la versión por EMPRESAS, otra cosa).
- Lee Contabilidad UNA vez (`#Saldo`: grupos 6 y 7 por cuenta y sede; lo que no es REI ni ALC va a ALG) y clasifica con la tabla `#Regla` (Tipo, Concepto,
  Partida, Patron, Excluir). CUENTA NUEVA = una línea en `#Regla`. Rejilla 2: cuadre con la contabilidad; 3: cuentas con saldo sin clasificar; 4: cuentas en
  más de un concepto.
- Se conserva A PROPÓSITO una rareza: «% s/ ventas netas ajustadas» de Algete se calcula antes de sumarle los almacenes que no son sede (AMZ, SDC).
- **Cursos fuera de la explotación (Ignacio y Carlos, 04/12/26; hecho el 09/12/26)**: el bloque ya NO va tras el margen neto ni existe «MARGEN DE CONTRIBUCION». Va después de
  «BENEFICIO(PERDIDA) EXPLOTACION» (Ord 442-446) con los títulos «Subvenciones por cursos», «Gastos de la actividad» y «RESULTADO CURSOS SUBVENCIONADOS».
  El umbral de rentabilidad y el resultado de explotación NO cuentan los cursos (se alejan de la actividad comercial); sí entran en el resultado antes de
  impuestos. Lo de abajo sobre el margen de contribución y el umbral queda sustituido por esto.
- `@SepararCursos = 1` (por defecto; con 0 sale como antes): bloque de cursos subvencionados tras el margen neto. Decidido por Carlos el 01/12/26: el INGRESO
  es la cuenta 74000005 entera (`@CuentaSubvencionCursos`, Subvenciones Comunidad de Madrid; antes iba en «Gastos diversos»), los GASTOS son lo imputado a
  proyectos de tipo `CursoSEPE`; el margen se llama «MARGEN DE CONTRIBUCION» y el umbral de rentabilidad descuenta el resultado de los cursos (van aparte de
  las ventas). La 74000001 (Fundae) sigue en Sueldos y salarios.

### Cuenta de explotación por sedes en la API, para Nesto (Carlos 02/12/26)
- Carlos: «que salga como un informe en Nesto, como el balance y la cuenta de explotación, con los mismos permisos y las mismas fechas; las líneas en
  MAYÚSCULAS, en negrita». `GET api/Informes/CuentaExplotacionSedes?desde=AAAA-MM-DD&hasta=AAAA-MM-DD[&separarCursos=false]` (fechas `desde`/`hasta`
  como `api/Informes/Balance`; `separarCursos` true por defecto). `InformesController.CuentaExplotacionSedes.cs` → `ServicioCuentaExplotacionSedes`
  (`Infraestructure/Informes/CuentaExplotacionSedes.cs`) → `ILectorCuentaExplotacionSedes` (`LectorCuentaExplotacionSedesSql`).
- EL SQL ES LA FUENTE DE VERDAD: no hay cálculo en C# ni procedimiento. El fichero es un recurso incrustado (`NestoAPI.Informes.CuentaExplotacionSedes.sql`)
  y la API lo ejecuta como UN lote por ADO.NET (una conexión `NestoConnection`, 120 s, `@FechaDesde`, `@FechaHasta`, `@SepararCursos`,
  `@CuentaSubvencionCursos` = '74000005' como parámetros de verdad) y lee las cuatro rejillas con `NextResult`. `CuentaExplotacionSedesSql.Preparar` quita
  el bloque entre `-- <parametros-manuales>` y `-- </parametros-manuales>` (los DECLARE/SET para SSMS) y deja el resto igual carácter a carácter; falla
  si queda un `GO`, un `USE` o un DECLARE de los cuatro parámetros. CUENTA NUEVA = una línea en `#Regla` de ESE fichero (vale para SSMS y para la API;
  hay que publicar la API). Columnas nuevas o renombradas en las rejillas: el mapeo va por nombre y falla diciendo cuál falta.
- Permisos: `[Authorize]`, cerrado a clientes de la tienda. **«Los mismos permisos que el balance» (Carlos 02/12/26)**: en Nesto el grupo
  «Contabilidad» de la cinta de Informes (Balance Pymes, PyG Pymes) lo ve Dirección y UN usuario, Alfredo (no es de Dirección ni de
  Administración: Tiendas, Facturación, Comerciales y Almacén). Así que lo ven los grupos **Dirección e Informática** (las dos grafías) y
  quien tenga en ParametrosUsuario su fila PROPIA (no «(defecto)») de **`Informes.VerContabilidad` = «1»**; **Administración deja de verlo**.
  LA REGLA: `PermisoVerContabilidad.PuedeVer` (`Infraestructure/Informes/PermisoVerContabilidad.cs`; calca `PermisoFacturarLoServido`: lee
  con `LeerParametroSinDefecto`, que no crea fila; caché de 2 minutos por usuario; si la lectura falla, sin permiso y a ELMAH; el grupo se
  mira antes y Dirección no lee el parámetro). La clave está en `ReglaCambioParametroUsuario.CLAVES_PERMISO` (solo Dirección o Informática
  la cambian por PUT api/ParametrosUsuario: nadie se la da a sí mismo). Script `Scripts/Informes_VerContabilidad_Permiso.sql` (idempotente,
  «(defecto)» = 0 y Alfredo = 1; sin él, solo Dirección e Informática). 403 de usted: «La cuenta de explotación por sedes solo la puede ver
  Dirección.». Un único punto de permiso para el JSON, el PDF y **`GET api/Informes/CuentaExplotacionSedes/PuedeVer` → bool** (para que Nesto
  decida si enseña el botón; el cliente de la tienda, false). El balance de la API (`api/Informes/Balance`) sigue sin comprobar grupo.
  Fechas: 400 sin alguna, desde > hasta o más de 3 años.
- Respuesta `CuentaExplotacionSedesDTO`: `FechaDesde`, `FechaHasta`, `SepararCursos`, `Sedes` (Algete, Reina, Alcobendas), `Filas` (Orden 1..n, Concepto,
  `EsTotal`, `EsPorcentaje`, Algete, Reina, Alcobendas, Total), `Cuadre` (Cuadra, ResultadoInforme, ResultadoContabilidad, Diferencia, Texto),
  `CuentasSinClasificar`, `CuentasRepetidas`, `Avisos` (frases de usted: no cuadra, cuentas sin clasificar —hasta 10 y «y N más»—, cuentas repetidas) y
  `MilisegundosConsulta`. `EsTotal` (`ReglaFilaCuentaExplotacion`, por el texto): todas las palabras de 2 o más letras en mayúsculas (las abreviaturas de
  una letra no cuentan: «BENEFICIO/(PERDIDA) a/i» es total; «I.A.E.» no). `EsPorcentaje`: empieza por «%» (importes en tanto por uno).
- Medición nocturna: consulta «k» de `CatalogoMedicionConsultas` (del 1 de enero al fin del mes anterior).
- EN UNA SOLA PÁGINA (Carlos 03/12/26: «¿se podría meter en una sola página?»): con 62 filas salía en dos. Hasta `GeneradorPdfCuentaExplotacionSedes.MAXIMO_FILAS_EN_UNA_PAGINA` (90) filas, el informe (avisos, tabla y línea del cuadre) va dentro de un
  `ScaleToFit` de QuestPDF, que lo encoge lo justo para caber en una página (letra base 8, márgenes verticales de 1 cm); el detalle de los avisos,
  si lo hay, va aparte tras un salto de página. Con más filas fluye en varias como antes. `CrearDocumento` (internal) para contar páginas en
  las pruebas con `GenerateImages()`.
- EL PDF, para el botón de Nesto (02/12/26): `GET api/Informes/CuentaExplotacionSedes/Pdf?desde=&hasta=[&separarCursos=false]` → `application/pdf`
  (como `Balance/Pdf`: solo `Content-Type`, sin nombre de fichero). Permiso, 403 y 400 IDÉNTICOS al JSON: los dos pasan por
  `InformesController.LeerCuentaExplotacionSedes` (único punto). `GeneradorPdfCuentaExplotacionSedes` (QuestPDF, calca `GeneradorPdfBalance`) pinta
  el DTO sin volver a consultar: A4 VERTICAL (con los conceptos más largos del SQL, 41 caracteres, cabe sin partir), cabecera «Nueva Visión» +
  título + periodo («del 01/01/2026 al 31/10/2026») + «Con los cursos subvencionados separados del margen.» si `SepararCursos`; pie con
  página y «Generado el …». Tabla Concepto | Algete | Reina | Alcobendas | Total con la cabecera repetida en cada página. `EsTotal` en negrita y
  raya superior continua; `EsPorcentaje` en cursiva gris, tanto por uno → «12,3 %» (null o 0, en blanco); importes N2 es-ES + « €» con signo
  menos (como el balance), y como el balance los ceros de las líneas de detalle en blanco y los de las importantes «0,00 €»; null, vacío.
  Con `Avisos`: recuadro rojo ARRIBA, antes de la tabla, con cada frase, y al final «Detalle de los avisos» (cuadre: resultado del informe, de
  la contabilidad y diferencia; tablas de cuentas sin clasificar y repetidas). Sin avisos: una línea discreta bajo la tabla «Cuadra con la
  contabilidad (resultado: X €).». Reglas puras en `FormatearValor`/`FormatearImporte`/`FormatearPorcentaje`.

### Cuadre de banco: datos para la regla de subvenciones de cursos de la Comunidad de Madrid (Carlos 02/12/26)
- La Comunidad de Madrid paga cada subvención de un curso en tres pagos: 25 % de anticipo, 35 % al empezar y el resto al final. En la
  empresa 1: la CONCESIÓN es un asiento con la **47080001** al DEBE por el total y la 52200000 al haber, «Nº Documento» = código del curso
  («MPE0210»), concepto «Subvención MPE0210 2026 Compromiso contratación»; cada COBRO, banco (572…) al debe y 47080001 al HABER, «Nº
  Documento» = EXPEDIENTE («2026/9543»), delegación ALC, concepto «Pago 25% anticipo curso MPE0210 2026». El banco trae «ADMÓN.COMUNIDAD DE
  MADRID … EST FCCC/2026/9543 - L2 - NUEVA VISION, S.A. …» (el expediente tras «FCCC/»; «L2» parece el número de pago: NO se usa). El
  código del curso no viene en el banco. Datos reales (tests): 2026/9543 y 2026/9544 (MPE0210, 81.315,00 €), 2026/9545 (MPP0108, 45.954,00)
  y 2026/9546 (MPP0208, 79.392,00); los segundos pagos (28.460,25, 16.083,90 y 27.787,20) son justo el 35 % (= anticipo × 1,4).
- La regla de contabilización vive en Nesto (cuadre de banco, C#); la API le da los datos, SOLO LECTURA:
  **`GET api/Bancos/SubvencionExpediente?empresa=1&expediente=2026/9543&importe=28460.25`** (`[Authorize]` y `[CerradoAClientesTienda]` en el
  método: `BancosController` no lleva `[Authorize]` de clase y no se ha tocado; el expediente se acepta también con el texto del banco, «FCCC/2026/9543…»;
  400 si no hay «AAAA/NNNN» o importe ≤ 0) → `SubvencionExpedienteDTO { Expediente, Encontrado, Curso, CuentaSubvencion («47080001»), Delegacion
  (la del último pago; ALC por defecto), ImporteSubvencion (anticipo / 0,25), PagosAnteriores [{Fecha, Importe, Concepto, Asiento}], NumeroPago
  (el siguiente), Porcentaje (0,25 | 0,35 | null), ConceptoPropuesto («Pago 35% inicio curso MPE0210 2026», calcando el de agosto con el año
  del expediente), PendienteExpediente, Contabilizable, MotivoNoContabilizable, Concesion (primer pago: la propuesta), Aviso }`.
- LA REGLA (pura) `ReglaPagoSubvencionCurso.Decidir` (`Infraestructure/Contabilidad/SubvencionesCurso.cs`), tolerancia 1 céntimo. **Solo se
  automatizan el pago 1 (25 %) y el 2 (35 %); el final (40 % menos descuentos), SIEMPRE a mano** (decisión de Carlos). Con pagos anteriores:
  curso del concepto de un pago («curso XXXXNNNN», tolerante a mayúsculas y espacios), subvención = primer pago / 0,25, contrastada con la
  concesión del curso si todas las del curso dicen el mismo importe (si no coincide, a mano). Motivos de usted: «Ese importe ya está
  contabilizado en el asiento N.», «El importe no es el 25 % ni el 35 % de la subvención (X €): es el pago final o lleva descuentos;
  contabilícelo a mano.», «Ya hay N pago(s)… este sería el pago N+1, que no es el 35 % de inicio…», sin curso en el concepto. PRIMER PAGO
  (sin pagos del expediente): se casa por importe = 25 % de una concesión (47080001 al debe) del ejercicio sin pagos todavía (las «ocupadas»
  se cuentan por curso e importe con los anticipos de los demás expedientes); una → esa (`Concesion`, `Aviso`); varias iguales del mismo
  curso e importe (9543 y 9544) → la primera libre, «equivalentes; se propone una cualquiera de ellas.»; de cursos distintos o ninguna → a
  mano («No hay ningún pago anterior del expediente 2026/9999 en la cuenta 47080001: contabilícelo a mano.»). Un 35 % sin anticipo, a mano.
- Lector `LectorSubvencionesCursoSql` (inyectable, `ILectorSubvencionesCurso`): UNA consulta parametrizada sobre `dbo.Contabilidad`
  (empresa, cuenta, `Fecha >= 1 de enero del año del expediente OR [Nº Documento] = @Expediente`; parámetros char como las columnas).
  Medición nocturna: consulta «l» de `CatalogoMedicionConsultas` (con el último expediente cobrado en la 47080001). Sin script. Tests:
  `SubvencionesCursoTests` (los datos reales).

### Fichero de tarjetas cargado dos veces (POST api/Bancos/CargarFicheroTarjetas, Carlos 04/12/26)

- Caso: el mismo fichero de Caixa (8 movimientos, FechaCaptura 03/12/26) se cargó tres veces en 46 s → 24 filas en `MovimientoTPV` y tres
  asientos de comisiones iguales. El control antiguo comparaba la `FechaOperacion` del primer movimiento (con HORA, y a veces del día
  anterior) con `FechaCaptura` (sin hora): no saltaba nunca. Este cambio no limpia las filas ni los asientos repetidos de ese día.
- LA REGLA (pura) `ReglaFicheroTarjetasRepetido` (`Infraestructure/Contabilidad/FicheroTarjetasRepetido.cs`): «ya cargado» = algún
  movimiento del fichero con la misma **fecha de captura (sin hora) + terminal** que uno guardado. No solo la fecha: el fichero trae todos los
  terminales (web, Paygold, Bizum, datáfonos) y, si el banco mandara otro comercio aparte el mismo día, no se bloquea.
- `GestorContabilidad.CargarMovimientosTPV`, dentro del `TransactionScope` del controller: `IContabilidadService.BloquearYLeerMovimientosTPVCargados`
  toma el `sp_getapplock` «FicheroTarjetas» (dueño la transacción, 30 s: un doble clic espera y luego ve la primera carga) y lee lo guardado
  de esas fechas; si está repetido → `NestoBusinessException` (400) «El fichero de tarjetas del día dd/MM/yy ya está cargado: no se vuelve a
  cargar ni a contabilizar.», sin guardar ni contabilizar. Nesto lo enseña con `ErroresApiCajas.Mensaje`. Tests: `FicheroTarjetasRepetidoTests`.

### Auditoría de seguridad: efectos del extracto (Nesto#644, hallazgos 8 y 2, 17/11/26)
- `PUT api/ExtractosCliente` (solo lo llama Nesto, ficha de cliente, con el token de Windows): `[Authorize]` + Administración/Dirección/Informática
  (`ExtractosClienteController.PuedeModificarEfecto`; 403 de usted). Escribe solo lo que cambia (textos sin relleno ni mayúsculas, null = vacío;
  vencimiento sin FechaVto = Fecha); sin cambios, 400 (antes 500). `IniciarPago` (`POST api/Pagos` y los cobros internos) rechaza con 400 un efecto que
  no existe o es de otro cliente (`ServicioPagos.MotivoEfectosDeOtroCliente`; no mira empresa ni contacto del cobro: 1/3 y varios contactos valen) y
  pone a cada efecto el contacto de su apunte.

### Facturado en tienda: acumulado del año y comparativo (NestoAPI#719, gemela de Nesto#559, 12/11/26)
- `GET api/Informes/FacturacionTienda` (y `/Excel`) con `tipo=Semana|Acumulado|Comparativo` (vacío = Semana, lo de siempre),
  `hasta` (sin él, hoy), `anios` (Comparativo: 2 por defecto, 1-10) y `almacen` (alias de `tienda`); mismos permisos y tienda que la semana.
- Acumulado/Comparativo → `FacturacionTiendaAnualDTO` (meses de enero al de `hasta` + `Total`; cada mes con `Anteriores` y variación € y %
  del año de `hasta` respecto a cada año). Una consulta agregada por año y mes (`SQL_FACTURACION_TIENDA_ANUAL`), del 1 de enero al mismo
  día y mes de cada año. Excel: hoja «Acumulado» y, en el comparativo, también «Comparativo». El correo (POST …/Correo) sigue siendo de la semana.

### Alquileres: equipo y nombre del cliente en la relación (Novedades 1181, 12/11/26)
- `GET api/Alquileres/Cabeceras` y `…/Cabeceras/PorCliente` traen además (solo lectura, `AlquilerCabeceraDTO`) `ProductoNombre` (ficha de
  Productos; si no, la copia `CabAlquileres.NombreProducto`) y `ClienteNombre` (contacto del alquiler o, si falta o no casa, el principal), con
  una consulta por tabla (sin N+1). `NombreCliente` sigue siendo solo el del contacto exacto (etiqueta). El guardado los ignora y Nesto no los manda.

### Una factura por P.O.: nunca se juntan pedidos de P.O. distintas (NestoAPI#898, caso 27593 / NV2616046, Carlos 26/11/26)
- La P.O. es `CabPedidoVta.SuPedido` (#195/#723; `PedidoVentaDTO.suPedido`), no el comentario. LA REGLA (pura) `ReglaPOAgrupacion`
  (`Infraestructure/Facturas/Agrupacion/ReglaPOAgrupacion.cs`): dos pedidos solo van juntos con la MISMA P.O. (`Clave`: sin relleno ni
  mayúsculas; NULL o en blanco = «sin P.O.», que solo va con otros sin P.O.). `MotivoNoSePuedenJuntar` / `MotivoNoSePuedenUnir` dan la frase.
- Dónde se junta en la API y cómo la aplica: (1) agrupación por P.O. (`EstrategiaAgrupacionPO`: Facturar rutas y `POST api/FacturacionRutas/AgruparPorPO`)
  agrupa por empresa + cliente + `Clave` + IVA (antes por la P.O. recortada CON mayúsculas: «po1» y «PO1» daban dos facturas; `GrupoPedidosPO.SuPedido`
  = la del pedido de menor número, tal cual); (2) fin de mes (`EstrategiaAgrupacionFinDeMes`, `POST api/FacturacionRutas/FinDeMes`): solo pedidos SIN
  P.O. (ya era así desde #727; la clave lleva la P.O. por explícita); (3) `MotorAgrupacionPedidos.Agrupar`, ÚLTIMA BARRERA: con P.O. distintas lanza
  `InvalidOperationException` con el motivo ANTES de mover nada (los dos servicios lo recogen por grupo y siguen); (4) «Unir pedidos»
  (`GestorPedidosVenta.ComprobarPOAlUnir`, antes de mover líneas): 400 `NestoBusinessException` código `PEDIDOS_PO_DISTINTAS` «No se pueden unir: el
  pedido 926287 es de la P.O. PO00474329 y el 927198 es de la P.O. PO00481139. Cada P.O. va en su propia factura: …»; con P.O. y sin P.O. tampoco. Una
  ampliación NUEVA de la plantilla (número 0) sin P.O. se une como siempre (toma la del original); con otra P.O., 400.
- La factura conserva la P.O. del destino (prdCrearFacturaVta copia `SuPedido` a `CabFacturaVta.SuPedido`): sin cambios. El motor no toca el
  `Contacto` de las líneas (cada tienda sigue en su línea). Facturar rutas factura pedido a pedido: no junta.
- FUERA de la API (no se ha tocado): el fin de mes de Nesto viejo = `prdAgruparAlbaranesVta` (por cliente+contacto; desde
  `Scripts/Issue727_prdAgruparAlbaranesVta_PO.sql` no mezcla P.O. ni con/sin P.O.) + la reunión de TODOS los contactos en un pedido nuevo que hace
  el VB6 SIN mirar la P.O. y poniendo contacto 0 a las líneas: así salió la NV2616046 (927473). Con `Facturacion:FinDeMesPorApi` encendido el fin de
  mes debe hacerse por la API. La P.O. escrita solo en el comentario («P.O. 00474329») no la ve nadie: hay que ponerla en «Su pedido».

### Remesas: probabilidad de devolución de cada recibo, EN SOMBRA (NestoAPI#896, 26/11/26)
- Decisión de Carlos (24/11/26): se hace YA el modelo, el entrenamiento programado y la sombra (predicción guardada y su resultado) y NO se enseña
  nada en Nesto ni en NestoApp (ni porcentaje ni marcas) hasta que la sombra diga que es fiable. `GET api/Remesas/EfectosCandidatos` NO cambia.
  Interruptor de ENSEÑAR: ParametrosUsuario «(defecto)» `Remesas.ModeloImpagadosEnsenar` (solo «1»; nace a «0»; leerlo no crea fila;
  `InterruptorEnsenarImpagos`): hoy solo sale en la comparación, ese corte (candidatos, extracto, ficha) está SIN hacer.
- Todo en `Infraestructure/Remesas/ModeloImpagados/` (patrón de ModeloPlazos #853). Fuente: `ExtractoCliente`. Recibo girado = cartera (TipoApunte 2)
  con `Remesa` (para entrenar, FormaPago RCB); impagado = TipoApunte 4 cuyo Concepto es el motivo (el de «Gastos Impagado…» no cuenta), enlazado por
  empresa + cliente + Nº Documento + Efecto al ÚLTIMO giro anterior sin impagado (`EnlazadorImpagados`, puro). OJO: la `Fecha` de la cartera es la
  de la FACTURA; el día del GIRO es el de la remesa (`Remesas.Fecha`; sin fila, el vencimiento; `ReglaFechaGiro`). Etiqueta: devuelto en los 45 días
  siguientes al giro (`ConstructorRasgosImpagos.DIAS_ETIQUETA`); los giros de los últimos 45 días no entrenan.
- Rasgos SIN FUGA (`ConstructorRasgosImpagos.Rasgos`, puro: solo recibos del cliente girados ANTES de ese día y devoluciones con impagado ANTERIOR a ese
  día): días desde la última devolución y su motivo (Saldo/Mandato/Cuenta/Disconforme/Otro), devoluciones en 3 y 12 meses y totales, recibos
  anteriores y en 12 meses, tasa del cliente, antigüedad, recibos girados en los últimos 45 días (aún pueden volver), importe y su relación con el
  habitual (mediana), regiro (ese documento y efecto ya volvió), primer giro a esa ficha bancaria, nº de efecto, días de la factura al giro, día del
  mes, mes, día de la semana, nivel general de 14 y 30 días (`NivelGeneralImpagos`: impagados de todos / recibos girados 8 días antes o más), forma de
  venta, vendedor y entidad de la ficha CCC (las poco frecuentes, «(otros)»; `MapaCategoriasImpagos`). Fuera a propósito: deuda vencida e impagados
  pendientes (ImportePdte es el de HOY) y antigüedad del mandato (CCC.FechaMandato se cambia tras una devolución: sería fuga).
- LA REGLA simple (`ReglaImpagos`, pura; la del análisis, prueba_modelo.py): 7 rasgos por tramos (última devolución, devoluciones 12 meses, recibos
  anteriores, importe, nivel general, día del mes, recibos en 45 días); peso = log-odds de la tasa suavizada (+20) menos el de la base; probabilidad =
  sigmoide(base + 0,6 × suma). Los pesos se AJUSTAN en cada entrenamiento (no van en el código) y se guardan SIEMPRE (`impagos_remesas_regla.json`):
  es el respaldo y la vara de medir.
- Modelo: LightGBM binario (ML.NET 4.0.2) + calibración de Platt propia (`CalibradorPlatt`, ajustada con recibos que el árbol no ha visto).
  `EntrenadorModeloImpagos`: validación = últimos 6 meses de giros resueltos, calibración = los 6 anteriores. Métricas (`CalculoMetricasImpagos`): AUC,
  % de devoluciones recogidas en el 5 % y el 10 % más arriesgado, tramos de Carlos (< 5 %, 5-15 %, 15-30 %, ≥ 30 %) previsto/real y calibración de los
  altos (≥ 15 %: reales / previstos). `PuertaCalidadImpagos`: no promueve si ordena peor que LA REGLA (AUC −0,01) ni si empeora al guardado (AUC −0,01,
  captado 10 % −3 puntos); ≥ 30 devoluciones en validación. Modelo en `ModeloLlamadas:Carpeta` (`impagos_remesas.zip` + `.json`).
- Job `remesas-impagos-modelo` (DOMINGOS 4:40 Madrid, cola «entrenamiento»; lee 8 años con NOLOCK, el primero solo da historia): apunta SIEMPRE en
  `dbo.RemesasModeloEntrenamientos` (métricas de modelo y regla, tramos en JSON, Platt, ModeloActivo, Motivo). `POST api/Remesas/ModeloImpagados/Entrenar
  [?ahora=true]` (Dirección/Informática; 202; L-V 8-20 → a las 21:00).
- **Puerta: el activo medido la misma noche (30/11/26, Carlos: «aplicar a los modelos de impagados de remesas y de tiempos de parada el mismo
  arreglo»; el de plazos #853 está en compras.md)**. Por qué: la puerta comparaba el candidato en la validación de ESTE domingo con las métricas
  GUARDADAS del activo (las de la validación de SU domingo): con ~145 devoluciones la AUC baila y el activo podía quedarse congelado en un domingo
  de suerte (trinquete; los tres entrenamientos reales, 0,881 → 0,881 → 0,884, aún no lo habían notado). Ahora (`IEvaluacionModeloImpagos.MedirActivo`
  → `MedicionActivoImpagos` → `PuertaCalidadImpagos.Decidir(…, regla, medicion)`) se carga `impagos_remesas.zip` + `.json` y se mide con SUS
  categorías y SU Platt (como al predecir) en los MISMOS recibos que el candidato. Qué vio el activo, con la etiqueta que madura: el modelo final se
  entrena con todos los giros que ya tenían resultado su día (`Fecha` del json; girados hasta ese día − 45, `UltimoGiroConResultado`) y su Platt sale de
  recibos aún más antiguos; así que «no vio» = girados desde ese día − 44 (`Desde`), y de ellos solo cuentan los que ESTA noche ya tienen resultado
  (los de la validación: girados hasta hoy − 45). Las devoluciones de 46-56 días (el reembolso SEPA de 8 semanas) no son «devuelto» por definición de
  la etiqueta, ni antes ni ahora. Si el activo es posterior al inicio de la validación, enfrente va el mismo proceso de hoy entrenado con lo que se
  sabía ese día (`EntrenadorModeloImpagos.ComoEstabaEl`: girados hasta ese día − 45 y, como devueltos, solo los que su impagado llegó ANTES de ese día;
  `Evaluar` con ese día para su Platt + modelo final en memoria). Si es anterior a la validación (más de ~6 meses), no vio nada de ella: contra el
  candidato de esta noche en toda. Hacen falta 30 devoluciones no vistas (`MINIMO_DEVUELTOS`); si no, «pocas devoluciones que el activo no vio para
  compararlo (6 en 165 recibos girados desde el …)» y no se promueve, sin gastar el entrenamiento extra. OJO, consecuencia: con ~5-6 devoluciones
  por semana, tras promover pasan unas 6 semanas hasta la siguiente comparación (el modelo se renueva cada ~6 semanas en vez de cada domingo).
  Lo de siempre se sigue exigiendo en la validación de esta noche: ≥ 30 devoluciones y no ordenar peor que LA REGLA (AUC −0,01). Holguras: AUC 0,01
  igual; captado en el 10 % −3 puntos, pero en la comparación pareada nunca menos de UNA devolución (100 / devoluciones: con 30, 3,33 puntos; con
  la holgura de 3 una sola devolución de diferencia ya era «empeora»). Si no se puede cargar o puntuar (sin json, otra `Version`, sin fecha, zip
  corrupto, sin datos para el candidato al corte, excepción), la comparación de antes con las guardadas y el Motivo lo dice («… (no se pudo medir el
  activo esta noche: …; comparado con sus métricas guardadas)»); el job nunca se rompe. La fila sigue con las métricas del candidato; el Motivo:
  «no empeora (AUC a → c); activo medido esta noche: AUC X, recoge el Y % en el 10 % más arriesgado, en N recibos (D devueltos) que no vio (girados
  desde el dd/MM/yyyy), frente a un candidato entrenado con lo que se sabía el dd/MM/yyyy; no es peor que la regla (AUC c frente a r en toda la
  validación). modelo: …» (recortado a los 1000 de la columna con «…»; sin cambio de esquema). Común con plazos y tiempos de parada:
  `Rapports/PuertaActivoMedido.cs`. Tiempo extra del job: con pocas no vistas, solo leer el json y cargar el zip (nada); al comparar, un `Evaluar`
  (2 LightGBM) + un final (1) al corte del activo, más o menos lo mismo que el propio entrenamiento: el job tarda el doble esos domingos.
- Sombra: punto ÚNICO `RemesasService.CrearRemesaAsync` → `SombraImpagosRemesa.AlCrearRemesa` (solo ENCOLA en Hangfire, cola «indicadores»; nunca lanza,
  ELMAH una vez): el trabajo lee los efectos ya girados (cartera con ese nº de remesa), la historia de SUS clientes (2 consultas por tanda de 500) y el
  nivel general (2 agregadas entrando por las remesas recientes) y apunta en `dbo.RemesasPrediccionesImpago` una fila por efecto: VersionModelo,
  Probabilidad (NULL sin modelo guardado), ProbabilidadRegla, Rasgos (JSON) y MotivosRiesgo (2 causas: contribución por rasgo del árbol,
  `ExplicacionModeloContacto.ContribucionesDe`; si no, los pesos de la regla; frases de `TextosRiesgoImpago`). Idempotente (empresa + remesa + Nº orden).
  Sin regla ni modelo guardados (antes del primer entrenamiento) no apunta nada. Las remesas hechas fuera de la API (Nesto viejo) no pasan por aquí.
- Job `remesas-impagos-resultado` (todos los días 3:55, cola «indicadores», lotes de 500 Id, idempotente): Devuelto = 1 + fecha y motivo en cuanto hay
  impagado del mismo cliente, documento y efecto en los 45 días siguientes; Devuelto = 0 al cumplirlos.
- `GET api/Remesas/ModeloImpagados/Comparacion?semanas=12` (Dirección/Informática; 1-104; 503 sin script): UltimoEntrenamiento, Sombra (Predicciones,
  Pendientes, Modelo y Regla por tramos previsto/real), Fiable, FiableDesde, SemanasSeguidasCumpliendo, Veredicto y SemanasEvaluadas. «Fiable»
  (`ReglaFiabilidadImpagos`, pura): cada semana CERRADA (su domingo + 45 días ya pasó) se mide con la ventana de las 12 semanas que acaban en ella
  (una semana sola trae ~15 devoluciones): AUC ≥ 0,80, calibración de los tramos altos dentro de ±25 %, ≥ 30 devoluciones y ≥ 30 recibos altos; 4
  semanas seguidas → fiable.
- RIESGO ANTES DE GIRAR (Carlos, 27/11/26): `GET api/Remesas/ModeloImpagados/Candidatos?empresa=1[&hasta=AAAA-MM-DD]` (Dirección/Informática, 403
  de usted; 503 sin script como `Comparacion`; NO mira el interruptor de enseñar; solo lee, no apunta predicciones ni rastro). Mismos parámetros y
  MISMOS candidatos que `GET api/Remesas/EfectosCandidatos` (`IRemesasService.LeerEfectosCandidatosSepaAsync`, que no cambia), todos, también los
  retenidos (`Preseleccionado` y `MotivoRetencion` en cada efecto; los totales los incluyen). Para cada uno, lo que apuntaría la sombra si la remesa se
  creara hoy: NÚCLEO COMÚN `CalculoRiesgoImpagos.Calcular` (`RiesgoImpagosEfectos.cs`; historia de sus clientes por tandas, enlace, nivel general,
  rasgos al día de `FechaGiro` de cada efecto, modelo + Platt, regla y motivos), que usa también `SombraImpagosRemesa` (sin cambio observable). Los
  efectos se leen por Nº de orden (`LeerEfectosCartera`, sin filtro de remesa, con el nombre del cliente) y se ponen «como si se giraran hoy»
  (`ReglaFechaGiro` con hoy, sin remesa). El propio efecto no está en la historia (no está girado) y en la sombra se excluye por ser del mismo día:
  «recibos en 45 días» y «regiro» salen iguales (test `Nucleo_ElCandidatoDaLoMismoQueEseEfectoYaGiradoHoyEnLaSombra`). Rasgos con el Importe de la
  cartera (como la sombra); lo que se enseña y suma es el ImportePendiente del candidato. Respuesta: Fecha, VersionModelo, ConModelo, Mensaje, Total
  (Recibos, Importe, DevolucionesEsperadas, ImporteEnRiesgo), Tramos (los cuatro de `CalculoMetricasImpagos`) y Efectos de mayor a menor probabilidad
  (Probabilidad = la del modelo; sin él, la de la regla con ConModelo false; sin regla ni modelo, null y Mensaje).
- **Qué hacer con cada recibo y Administración lo ve (Carlos, 01/12/26)**: «abrimos a las de administración para que vean el riesgo… con el mínimo
  número de llamadas eviten el mayor importe de impagado… A todos los clientes se les manda un email. Y a los intermedios quizá un WhatsApp con
  confirmación de lectura.» Permiso: `Candidatos` lo ve también el grupo Administración (`PuedeVerCandidatos`; 403 de usted
  `MENSAJE_SIN_PERMISO_CANDIDATOS`); `Comparacion`, `Entrenar` y lo demás siguen siendo de Dirección e Informática (`PuedeVer`). Regla PURA
  `ReglaAccionImpago` (`Infraestructure/Remesas/ModeloImpagados/ReglaAccionImpago.cs`, TODAS las constantes ahí): **Llamar** («Llamar antes de
  girar») con probabilidad ≥ 30 % (`LLAMAR_DESDE`) O recibo ≥ 1.000 € (`IMPORTE_GRANDE`) con ≥ 10 % (`LLAMAR_IMPORTE_GRANDE_DESDE`; MotivoAccion
  «recibo de 1.384,12 € con un 11,6 % de riesgo», caso real: 160 € en riesgo, más que casi todos los altos); **WhatsApp** («WhatsApp con
  confirmación de lectura») con ≥ 5 % (`WHATSAPP_DESDE`) y que no sea de llamar; **Correo** («Solo el correo de siempre», que se manda a todos) el
  resto. De dónde salen (validación del 29/11, 6 meses): < 5 % 3.855 recibos / 49 devueltos; 5-15 % 238 / 21; 15-30 % 119 / 30; ≥ 30 % 96 / 45
  → llamar los ≥ 30 % son ~4 llamadas por semana que recogen el 31 % de las devoluciones; WhatsApp de 5 a 30 %, ~14 por semana, otro 35 %. Son un
  PUNTO DE PARTIDA: revisarlos en enero con los resultados reales. Respuesta ADITIVA (Nesto 1.10.70.0 la lee y no cambia nada; orden igual, de
  mayor a menor probabilidad): en cada efecto `Accion` ("Llamar" | "WhatsApp" | "Correo"), `TextoAccion`, `MotivoAccion` (null salvo llamada por
  importe) e `ImporteEnRiesgo` (probabilidad × importe pendiente a céntimos); en `Total`, `Llamadas`, `WhatsApps` e `ImporteEnRiesgoLlamadas`
  (suma sin redondear y redondeada al final, como `Total.ImporteEnRiesgo`); bloque `Umbrales` { LlamarDesde 0.30, WhatsAppDesde 0.05,
  ImporteGrande 1000, LlamarImporteGrandeDesde 0.10 } siempre, para que la pantalla y el globo digan los números sin copiarlos. Sin modelo
  (`ConModelo` false, aunque haya regla): acciones null y recuentos a 0. El interruptor de enseñar, la sombra y el entrenamiento no cambian.
- **Corte gestiones: lo que se hace DE VERDAD con cada recibo y grupo de control (Carlos, 02/12/26; commit ea4c7577, Nesto d36264f4)**. Por
  qué: si se llama a un cliente del 60 %, paga y se reentrena, el modelo aprende que «se equivocó» (predicción performativa: la predicción
  provoca la acción que la desmiente) y la puerta de fiabilidad vería caer el acierto justo cuando mejor funciona. Dos cimientos, script
  `Scripts/Issue896g_GestionesImpago.sql` (después de `Issue896_…`; sin él todo sigue como antes y el POST da 503):
  - GESTIONES: `POST api/Remesas/ModeloImpagados/Gestiones` (permiso de Candidatos) `{ Empresa, Canal, Resultado, Nota, VersionModelo,
    Efectos: [{ NumOrden, Cliente, Contacto, Documento, Efecto, Importe, Probabilidad, AccionRecomendada, GrupoControl }] }` → una fila por
    efecto en `dbo.RemesasGestionesImpago` (una llamada vale para todos los recibos del cliente; varias del mismo efecto = historial) con lo
    que ENSEÑABA la pantalla. Tipo test (`ReglaGestionImpago`, pura, todos los textos ahí): canal Llamada/WhatsApp/Correo; resultado
    NoContesta, LeidoSinRespuesta (no en llamada), HabraSaldo, PagaOtroMedio, PideAplazar, Disconforme, Otro (nota obligatoria). Candidatos
    trae en cada efecto `Gestion` (la última) y `Gestiones`, y en la raíz `OpcionesGestion` (la pantalla no copia textos).
  - CONTROL (`ReglaControlImpago`, pura): unidad = CLIENTE; SHA-256 de «empresa|cliente|yyyyMM|impagos-control-v1» (estable el mes, rota
    cada mes) contra `Remesas.ImpagosControlPorcentaje` (ParametrosUsuario «(defecto)», 0-50, leerlo no crea fila). Si el cliente tiene algún
    efecto de Llamar o WhatsApp, cae en control y la suma de sus candidatos es < `IMPORTE_GRANDE` (los grandes nunca), esos efectos pasan a
    `Accion` «Correo» con `GrupoControl` true, `AccionSinControl` y el texto «grupo de control: no llamar ni escribir». Administración LO VE
    (decisión de Carlos; si alguien llama igualmente, se apunta la gestión). `Total.Control`, `Umbrales.ControlPorcentaje`. La sombra guarda
    `GrupoControl` y `AccionRecomendada` (la final) si existen las columnas.
  - Porcentaje: nace al 50 % («empezar alto, sacar conclusiones pronto e ir reduciéndolo»): hasta ~40 recibos de llamar resueltos en cada
    grupo (abril-mayo de 2027), luego 20 % y fijo al 10 % (ese no se quita nunca: mantiene honesto al modelo).
  - PENDIENTE (siguiente corte, antes de mediados de enero, que es cuando maduran los recibos de hoy): entrenar, validar y medir «fiable»
    SOLO con recibos de control o sin gestionar (los de control de los tramos altos, ponderados por la inversa del porcentaje); enseñar en
    Comparacion la tasa de devolución de control frente a gestionados por tramo (¿llamar sirve?). Las gestiones del 02/12, hechas antes de
    publicar, NO se apuntaron (Carlos: «se pierden»): excluir a bulto del entrenamiento los recibos de Llamar/WhatsApp de la remesa de ese día.
- `Scripts/Issue896_RemesasModeloImpagos.sql` (sa; las dos tablas, índices, GRANT y el interruptor a «0»). Sin él: remesas igual, jobs sin hacer nada
  (ELMAH una vez), endpoints 503. Tras lanzarlo hay que entrenar una vez (domingo o POST Entrenar) para que la sombra empiece a apuntar.

## Impagados: cómo se avisó al cliente antes de girar (Nesto#666, Carlos 18/12/26)
- **También en la tarea de Planner (Carlos 23/12/26):** `GET api/Remesas/…TareasImpagado` devuelve en cada `TareaImpagadoDTO` el `Id`
  (Nº de orden) y el mismo `Aviso` (ADITIVOS; `RemesasService.AnadirAvisos` para tareas, misma lectura y misma regla; si la lectura
  falla, null y la tarea sale como siempre). Nesto lo escribe al final de la descripción de la tarea
  (`TareaImpagadoModel.TextoAvisoTarea` / `DescripcionConAviso`: recibo, aviso y una línea por gestión con su nota); si la tarea del
  cliente ya existía, se añade a su descripción sin repetirlo. El correo lo manda Planner: no se ha comprobado que incluya la descripción.
- Qué pidió: en Remesas › Impagados, en cada recibo devuelto, si se le llamó, si se le avisó por WhatsApp o si solo tuvo el correo estándar, y la
  nota de esa gestión. Regla de Carlos: «el correo estándar se supone que se manda a todos, así que si no hay nada registrado, damos por hecho
  que se mandó el correo» (no se busca rastro del correo).
- ADITIVO en `GET api/Remesas/Impagados/Movimientos?empresa=&asiento=` (la rejilla derecha de la pestaña): cada movimiento lleva `Aviso { Tipo
  ("CorreoEstandar" | "Correo" | "WhatsApp" | "Llamada"), Texto («Correo estándar», «Correo», «WhatsApp», «Llamada»), Usuario, Fecha,
  Resultado, TextoResultado, Nota, Gestiones [ { Tipo, Texto, Usuario, Fecha, Resultado, TextoResultado, Nota } ] }`. `MovimientoRemesaDTO.Aviso`
  es null en `GET api/Remesas/{remesa}/Movimientos` (no cambia), en el apunte «Gastos Impagado…» (no es un recibo) y si la lectura de las
  gestiones falla (ELMAH «[Aviso de impagados]»; la lista sale igual, nunca 500, y no se dice «Correo estándar» sin saberlo).
- De dónde sale: `dbo.RemesasGestionesImpago` (las gestiones de #896, script Issue896g). La gestión guarda el Nº de orden de la CARTERA, no el del
  impagado, así que se casa como la sombra casa la devolución con su recibo (`SQL_RESOLVER`): empresa, cliente, Nº documento y efecto, con la
  gestión apuntada entre 60 días antes de la devolución y ese mismo día (`ReglaAvisoImpagado.DIAS_VENTANA`: la gestión es antes de girar y la
  devolución llega en los 45 días siguientes; el margen cubre candidatos mirados unos días antes de la remesa). Sin la tabla, todo «Correo estándar».
- Cuál manda (`ReglaAvisoImpagado`, pura, `Infraestructure/Remesas/ModeloImpagados/ReglaAvisoImpagado.cs`): la más fuerte, Llamada > WhatsApp >
  Correo apuntado; en el mismo canal, la más reciente. Usuario, Fecha y Resultado son los suyos; la nota, la suya y, si no tiene, la última escrita
  en otra. `Gestiones` las lleva todas por fecha. Un canal desconocido no cuenta. «Llamada» con «No contesta» sigue siendo Llamada (se intentó).
- UNA lectura por asiento (`LectorAvisosImpagado`, ADO.NET, `WITH (NOLOCK)`, guarda `IF OBJECT_ID(...)` y red con el error 208);
  `RemesasService.AnadirAvisos` la llama solo si hay movimientos. Tests: `AvisoImpagadoTests`. Nesto: columnas «Aviso» y «Nota» con tooltip.

## Fin de mes de Nesto viejo capado y P.O. entera o nada (NestoAPI#898, Carlos 26/11/26, urgente)
- `Scripts/Issue898_FinDeMesNestoViejo_y_POEntera.sql` (sa; lee la definición del servidor e inserta un bloque en cada procedimiento, con marca
  «NestoAPI#898-…»; si la cabecera o el punto de inserción no cuadran, no cambia nada): (1) `prdAgruparAlbaranesVta` llamado desde Nesto viejo
  (`fnEsNestoViejo`) → error «…hágalo en Nesto (Facturar rutas, «Fin de mes»)…» y no agrupa nada (mecanismo de #590: ParametrosUsuario
  `NestoViejo_FinDeMes_Modo` «(defecto)» = Bloqueo | Sombra y `NestoViejo_FinDeMes` = 1 por usuario; rastro en `NestoViejoSombra`). También corta el
  «agrupar albaranes» de un cliente en Nesto viejo. El fin de mes va por la API (`POST api/FacturacionRutas/FinDeMes`, en uso desde el 30/10/26).
  (2) `prdCrearFacturaVta` (por él factura todo): un pedido con «Su pedido» (P.O.) NO se factura si le queda alguna línea -1..1 con cantidad, ni si
  otro pedido del mismo cliente y la misma P.O. (recortada de los extremos, nada más) tiene líneas -1..2 (hay que agrupar por P.O. antes): «una P.O. va
  en una sola factura». Carlos: «o se factura todo y se recoge lo no entregado, o no se factura nada hasta que esté todo albaraneado». POR PEDIDO desde
  `Scripts/Issue898b_POEntera_PorPedido.sql` (26/11/26): cualquier pedido con «Su pedido», no solo los clientes de `ClientesSuPedidoObligatorio`;
  también el texto libre («ENSEÑAR A SANTY», 3 de 37 en 90 días): ese pedido tampoco se factura a medias (si hace falta, se vacía el campo).
  Interruptor «(defecto)» `Facturacion.POSoloEntera` (sin fila o ≠ «0» = encendido).
- La MISMA regla en la API, antes del procedimiento y con mensaje propio: LA REGLA (pura) `ReglaPOEntera` (`Infraestructure/Facturas/POEntera.cs`;
  la P.O. con `ReglaPOAgrupacion`), interruptor `InterruptorPOSoloEntera` (la misma fila, sin crear filas, caché 1 min; solo «0» apaga, como el
  procedimiento) y la lectura `LectorPOEnteraSql` (UNA consulta por tanda y empresa, solo los pedidos con P.O.). `ServicioFacturas.CrearFactura`
  (`ComprobarPOEntera`, tras el «FDM sin agrupar» y ANTES de traspasar a la espejo) → `FacturacionException` `FACTURACION_PO_NO_ENTERA` (400):
  «El pedido N es de la P.O. X y no está todo entregado: una P.O. va en una sola factura. Entregue lo que falta, o quítelo del pedido, y vuelva a
  facturar.» / «La P.O. X tiene más pedidos sin facturar (el N, por ejemplo): agrúpelos antes por P.O. cuando estén todos entregados.». Si la lectura
  falla, sigue (ELMAH): el procedimiento es la última barrera. Facturar rutas (`GestorFacturacionRutas`): la (b) se lee al empezar para toda la tanda
  (`LeerPOEnteraTanda`) y la (a) en memoria con las líneas recargadas DESPUÉS del albarán (`MotivoPOEntera`); el albarán se hace, la factura se salta
  con el motivo en `PedidosConErrores` (TipoError «Factura», Warning, como el «al completar») y sale el papel del albarán si toca; los demás siguen.
  Fin de mes por la API: no coge pedidos con P.O. (van por «Agrupar por P.O.»); si alguno llegara, CrearFactura lo rechaza y va a `Errores`.

### Fin de mes: una factura por contacto, clientes excluidos y vista previa (sugerencia 1522, 30/11/26)
- Por qué (fin de mes del 30/11/26, Alfredo y Manuel, Facturación): (1) la NV2619363 del 2341 (cuatro contactos, cada uno con su dirección) juntó los
  albaranes de los contactos 2 y 17 a nombre del 0; hasta septiembre (Nesto viejo) salía UNA FACTURA POR CONTACTO; (2) unos clientes (este mes 40183,
  40186, 40199 y 40211) se facturan cuando lo diga Dirección y hubo que cambiar a mano el periodo de sus pedidos; (3) Alfredo quiere revisar antes.
- Decisión de Carlos (Dirección): ELEGIBLE POR CLIENTE y por defecto UNA POR CONTACTO. Tabla `dbo.ClientesFinDeMes (Empresa, Cliente, JuntarContactos
  bit, Usuario, Fecha)` fuera del EDMX (`Scripts/Issue1522_ClientesFinDeMes.sql`, sa; GRANT SELECT/INSERT/UPDATE): sin fila o 0 = una factura por
  contacto (destino: el pedido más antiguo DE ESE CONTACTO sin albaranes fuera del corte; sale a su nombre, con su dirección y su forma y plazos de
  pago; no se cambia el contacto de nadie); 1 = como desde #727 (todos en el del cliente principal, con el contacto principal si tiene el IVA del
  grupo; las líneas conservan su contacto). Siempre además por IVA de cabecera (#792) y solo pedidos sin P.O. (#898): con un solo contacto los dos
  modos dan lo mismo. Sin la tabla, todo una por contacto, ELMAH una vez y el aviso en `Avisos` (`RepositorioClientesFinDeMesSql`, caché de 5 min de
  si existe). Código: `EstrategiaAgrupacionFinDeMes.AgruparPedidos` (pura) + `ElegirDestino` (rama por contacto).
- Endpoints (permiso: el del fin de mes, Administración, Facturación, Dirección e Informática): `GET api/FacturacionRutas/FinDeMes/Clientes?empresa=`
  (las filas), `GET …/FinDeMes/Clientes/{cliente}?empresa=` (`PreferenciaClienteFinDeMes`; `PorDefecto` = sin fila; 404 si no existe el cliente) y
  `PUT …/FinDeMes/Clientes/{cliente}` `{Empresa, JuntarContactos}` (400 si falta la tabla).
- Excluidos: `FacturarFinDeMesRequestDTO.ClientesExcluidos` (aditivo): no se tocan y salen en `Saltados` con «Excluido al lanzar el fin de mes».
  Si alguno no existe en la empresa, 400 con todos en un mensaje.
- Vista previa: `POST api/FacturacionRutas/FinDeMes/Previa` (mismo body, permisos e interruptor) → `PreviaFinDeMes`, SIN escribir: por grupo (clave
  «empresa|cliente|contacto o *|IVA»), huella, contacto de la factura, contactos incluidos, IVA, destino, pedidos con albaranes, líneas, base y
  total, forma y plazos de pago, nombre y dirección de la ficha y aviso; más saltados (excluidos, P.O. obligatorio, sin IVA, albaranes posteriores,
  y — solo en la previa — los pedidos con P.O. que van por «Agrupar por P.O.») y avisos. MISMO código que la ejecución
  (`ServicioFacturarFinDeMes.Planificar`); el contacto principal que `ElegirDestino` pone en memoria se deshace. Al facturar, `GruposConfirmados`
  `[{Clave, Huella}]` (opcional): solo se facturan esos y si la huella (destino, contacto y cada línea con su base) no coincide, se salta con «Ha
  cambiado desde la vista previa…»; los que no están, «No estaba entre los grupos confirmados…»; los confirmados que ya no existen, en `Avisos`;
  lista vacía = 400. Sin `GruposConfirmados`, como antes.
- Respuesta (aditivo): `Facturas/Saltados/Errores` llevan `Contacto` y `Clave`; `Avisos`. Nesto 1.10.69.0 sigue funcionando sin cambios (con el
  nuevo defecto). Pendiente la gemela de Nesto (previa en «Facturar fin de mes», casilla en la ficha, lista de excluidos).

### Fin de mes: plazo legal de pago de 60 días desde la entrega (Ley 3/2004, Carlos 01/12/26)
- **OJO, desde el 30/12/26 es SOLO INFORMATIVO** (novedad 1810, sección al final): se factura igual, `PlazoLegalAceptado` se ignora y nadie sale en `Saltados`
  con `PLAZO_LEGAL_SIN_ACEPTAR`. Lo que sigue sobre pedir y aceptar en el fin de mes es historia.
- Por qué: la Ley 3/2004 de morosidad (art. 4) no deja pasar de 60 días naturales desde la entrega, ni por acuerdo. El fin de mes junta
  albaranes de todo el mes y admite cualquier plazo de pago pactado. Carlos: se sigue permitiendo, pero hay que calcular el máximo legal y, si se
  supera, que el usuario lo confirme y que Administración sepa (correo y campana) que financiamos por encima del límite.
- LA REGLA (pura) `ReglaPlazoLegalPago.Evaluar` (`Infraestructure/Facturas/ReglaPlazoLegalPago.cs`; `DIAS_MAXIMOS_LEGALES = 60`): CRITERIO
  PRUDENTE, del albarán MÁS ANTIGUO de la factura (las líneas que entran, `Fecha_Albarán`) al ÚLTIMO vencimiento. La ley, para facturas
  agrupadas en periodos de hasta 15 días, cuenta desde la mitad del periodo, pero el fin de mes agrupa un mes entero. `Dias` = días naturales,
  `Supera` = Dias > 60 (60 justo no), `DiasDeExceso` = Dias − 60. Contado (`CONTADO`, `CR`, `PRE`) y vencimientos que no pasan de la fecha de
  la factura nunca superan. Sin albaranes con fecha o sin vencimientos calculables: `Calculable` = false, no supera (no bloquea). Texto: «El
  cliente 12345/0 pagaría a 78 días de la entrega más antigua (albarán 732380 del 03/11/2026, último vencimiento 20/01/2027): supera en 18 días
  el máximo legal de 60 días desde la entrega (Ley 3/2004).».
- Vencimientos previstos SIN crear la factura: `CalculadoraVencimientosPrevistos` (mismo fichero, pura) REIMPLEMENTA lo que hace
  `prdCrearFacturaVta` (en C# no había equivalente: `GestorFacturas.CalcularVencimientos` es el de la proforma, sin días de pago):
  (1) efectos a mano del pedido destino (`EfectosPedidoVenta`) si suman el total de lo que entra; (2) si no, primer vencimiento: con
  `FijarPrimerVto` o en las empresas 2, 5 y 6, el «Primer vencimiento» del pedido; si no, fecha de la factura (HOY: CrearFactura pasa
  `DateTime.Today`) + DíasPrimerPlazo + MesesPrimerPlazo ajustado a los días de pago (como `PedidosVentaController` al crear el pedido; el
  procedimiento usa `prdCalcularFechaPrimerVto`, cuyo código no está en el repo); los siguientes, sumando MesesEntrePlazos y luego
  DíasEntrePlazos al anterior (con «señal», el segundo en la fecha del primero) y ajustando cada uno a los días de pago del contacto de cobro
  (`DíasPagoClientes`: el primer día de pago no anterior en el mes, si no el primero del siguiente; un 31 en un mes de 30 = el último;
  reimplementa `prdAjustarDíasPagoCliente`, tampoco en el repo). RIESGO: si esos dos procedimientos hacen algo más (orden días/meses del primer
  plazo, vacaciones…), la fecha prevista puede diferir unos días de la real.
- **Contrastada con los procedimientos reales (01/12/26)**: con las definiciones de producción de `prdCrearFacturaVta`,
  `prdCalcularFechaPrimerVto` y `prdAjustarDíasPagoCliente` se corrigió lo que difería: (1) el primer plazo suma PRIMERO los meses y DESPUÉS
  los días (31/01 + 1 mes + 30 días = 30/03, no 02/04); (2) con «señal» el primer vencimiento es la fecha de la factura, SIN sumar el primer
  plazo NI ajustar a los días de pago; (3) un primer vencimiento anterior a la fecha de la factura (el fijado en el pedido) pasa a ser esa
  fecha (`if @PrimerVto < @Fecha`); (4) `AjustarDiasPago` reproduce el procedimiento paso a paso: solo el PRIMER día de pago se recorta al
  último día del mes (30 en febrero = 28/02); un día posterior que el mes no tiene (días 15 y 31, el 20/11) NO da el 30/11 sino el 15/12; y
  después del último día de pago se avanza hasta el primero SIN recortar (día 30 y el 31/01 → 30/03, saltando febrero). Además
  `Calcular(…, diasPagoPrimerVencimiento)`: el procedimiento ajusta el primero con los días del contacto de cobro de la FICHA
  (`Clientes.ContactoCobro`) y los demás con los del contacto de cobro del PEDIDO; el fin de mes pasa los del pedido para los dos (suelen
  coincidir). Sin vacaciones ni nada más: no hay más reglas en los tres procedimientos. Tests en `ReglaPlazoLegalPagoTests` («Contraste…»).
- Lecturas agrupadas (`LectorPlazoLegalFinDeMesEf`, sin seguimiento): UNA vez por fin de mes, plazos de pago de la empresa, días de pago de los
  clientes de todos los grupos y efectos a mano de todos los pedidos (en trozos de 500). Si fallan: ELMAH, ningún grupo se comprueba y aviso
  «No se ha podido comprobar el plazo legal de pago…» en `Avisos`.
- Contrato para la pantalla de Nesto (todo ADITIVO; Nesto 1.10.70.0 sigue igual):
  - `POST …/FinDeMes/Previa` → cada `Grupos[i].PlazoLegal` {Calculable, Supera, DiasMaximos, AlbaranMasAntiguo, FechaEntregaMasAntigua,
    UltimoVencimiento, Dias, DiasDeExceso, Vencimientos[], FormaPago, PlazosPago, Texto} (si supera, el Texto también va en `Aviso`) y
    `GruposQueSuperanPlazoLegal` {Cantidad, Claves[], DiasMaximos}. La pantalla debe pedir confirmación de esos grupos (enseñando el Texto).
  - `POST …/FinDeMes` con `GruposConfirmados` y `PlazoLegalAceptado` = [Clave…] (las mismas claves): un grupo que supera y NO está en
    `PlazoLegalAceptado` no se factura y sale en `Saltados` con `Codigo` = `PLAZO_LEGAL_SIN_ACEPTAR`, `PlazoLegal` y Motivo = Texto + «No se ha
    facturado: para facturarlo igualmente, acéptelo al confirmar la vista previa.»; el resto se factura. Los aceptados se facturan normal.
  - SIN `GruposConfirmados` (Nesto 1.10.70.0, que no puede confirmar): se factura como antes; por cada factura que supera, un aviso en `Avisos`
    «Factura X: {Texto} Facturado sin confirmación (versión de Nesto anterior); se ha avisado a Administración.» y entra en el aviso.
    Sin `GruposConfirmados`, `PlazoLegalAceptado` se ignora.
  - `Facturas[i].PlazoLegal` con el mismo bloque (o null).
- Aviso a Administración: si se ha facturado algo por encima, UN aviso resumen encolado con Hangfire (`AvisadorPlazoLegalFinDeMes.Enviar`, sin
  reintentos): correo de `nesto@nuevavision.es` («Nesto - Nueva Visión», remitente de los avisos internos) a `Constantes.Correos.CORREO_ADMON`,
  asunto «Fin de mes: N facturas por encima del plazo legal de pago (60 días)», tabla con cliente/contacto, nombre, factura, albarán más antiguo
  y fecha, último vencimiento, días, exceso, plazos (y forma) de pago, quién lo aceptó y cuándo (o «facturado sin confirmación»); y la campana
  de Nesto (`GuardarEnBuzonDeUsuario`, tipo `FinDeMesPlazoLegal`) a cada miembro directo del grupo Administración del dominio
  (`MiembrosGrupoDominio`). Un fallo al encolar o al avisar va a ELMAH y no rompe la facturación.
- Rastro: en la fila de `Modificaciones` del fin de mes (Tabla «Pedidos»), `Nuevo.PlazoLegal` {Dias, DiasDeExceso, AlbaranMasAntiguo,
  FechaEntregaMasAntigua, UltimoVencimiento, PlazosPago, Aceptado «Aceptado en la vista previa» | «Sin confirmación (versión de Nesto
  anterior)»} (null si no supera). Sin tablas ni scripts nuevos.

### Plazo legal de 60 días también al facturar un pedido suelto, Facturar rutas y «Facturar lo servido» (Carlos 01/12/26)
- Por qué: la regla de la Ley 3/2004 solo actuaba en el fin de mes. Carlos: también en pedidos sueltos, con confirmación y aviso a
  Administración, pero NO un correo por factura: UN resumen al día.
- `IServicioFacturas`/`IGestorFacturas.CrearFactura(empresa, pedido, usuario, usuarioAutenticado, OpcionesPlazoLegalFactura)` (overload
  nuevo; el de 4 argumentos = este con `PorDefecto()`: origen «Pedido suelto», sin confirmación). `OpcionesPlazoLegalFactura`
  (`PlazoLegalFacturas.cs`): `Aceptado` (bool?), `Origen` (`OrigenesPlazoLegal`: «Fin de mes», «Pedido suelto», «Facturar rutas», «Facturar
  lo servido») y `Comprobar` (false = no se mira: el fin de mes, que lo hace por grupo y avisa él). Quién pasa qué: «Crear factura» (POST
  api/Facturas/CrearFactura) el `PlazoLegalAceptado` del cuerpo (si no viene, el overload viejo, idéntico a antes); Facturar rutas y
  «Agrupar por P.O.» origen «Facturar rutas» y null (nunca bloquean); «Facturar lo servido» su `PlazoLegalAceptado`; el fin de mes
  `SinComprobar`; Amazon, eventos, copias/rectificativas: el de 4 argumentos (pedido suelto, null).
- En `ServicioFacturas.CrearFactura`, `ComprobarPlazoLegal` justo después de la P.O. entera y ANTES de escribir nada (traspaso a la espejo,
  serie, visto bueno…): las líneas en albarán (estado 2), con el núcleo `CalculoPlazoLegalPedido.CalcularParaPedido` (y los vencimientos
  de la calculadora contrastada). No se mira: abonos (total ≤ 0), sin nada en albarán, o «al completar» con líneas sin albarán (el
  procedimiento lo va a rechazar). `Aceptado` = false y supera → 409 `PLAZO_LEGAL_SIN_ACEPTAR` (FacturacionException Warning, sobre de
  GlobalExceptionFilter, `error.details.PlazoLegal` = el bloque, mensaje = Texto + «No se ha facturado: para facturarlo igualmente,
  acéptelo y vuelva a facturar.»; `ReglaPlazoLegalPago.SinAceptar`). null o true: factura y `AnotarPlazoLegal`: `CrearFacturaResponseDTO.PlazoLegal`
  (aditivo; null si no supera), un aviso en `Avisos` («Factura X: {Texto} Facturado sin confirmación: Administración lo verá en el resumen
  del día.» / «… Lo ha aceptado usted: …») y el apunte para el resumen.
- Apunte (sin tablas nuevas ni scripts): `dbo.Modificaciones` Tabla «PlazoLegalFactura», Anterior «empresa/factura», Nuevo = la
  `FilaAvisoPlazoLegal` en JSON (con `Origen`, `Pedido`, nombre del cliente, `Confirmado`, `AceptadoPor`, `AceptadoEl`), por
  `RegistroPlazoLegalFacturasSql` (conexión propia «NestoAPI (plazo legal de pago)»). Si falla: ELMAH, la factura no se toca.
- Resumen del día: job `facturas-plazo-legal-resumen-dia` (Hangfire, L-V 19:00 Madrid, cola «indicadores», sin reintentos,
  `ResumenPlazoLegalJobsService` → `ServicioResumenPlazoLegal`): lee los apuntes de los últimos 10 días (`DIAS_VENTANA`) que no están en
  ninguna marca Tabla «PlazoLegalAvisado» (Nuevo `{"Ids":[…]}`), manda UN aviso con `AvisadorPlazoLegalFinDeMes` (generalizado, el nombre
  se queda por los trabajos ya encolados: `AvisoPlazoLegalFinDeMes.ResumenDelDia`; asunto «Resumen del dd/MM/yyyy: N facturas por encima del
  plazo legal de pago (60 días)», columna nueva «Origen (pedido N)» también en el del fin de mes, campana «Plazo legal de pago: resumen del
  día» con el mismo tipo `FinDeMesPlazoLegal` y `datos.resumenDelDia`) y, SOLO si el correo ha salido (`Avisar` devuelve si salió), marca
  los Ids. Nada pendiente → nada. Correo caído → mañana sale. Un festivo entre semana corre igual (si no se ha facturado, no manda nada).
- El aviso inmediato del fin de mes se queda como estaba (ahora con Origen «Fin de mes» y el pedido destino).
- Contrato para Nesto (todo aditivo; Nesto 1.10.70.0 sigue igual): `POST api/Facturas/CrearFactura` admite `PlazoLegalAceptado` (bool,
  opcional). Flujo propuesto: mandar `false`; si vuelve 409 `PLAZO_LEGAL_SIN_ACEPTAR`, enseñar `error.message` (o
  `error.details.PlazoLegal.Texto`) y, si el usuario acepta, repetir con `true`. La respuesta trae `PlazoLegal` cuando supera.

### El correo de las facturas a más de 60 días es solo informativo y lo dice (Carlos 15/12/26)
- Decisión de Carlos: «es un correo meramente informativo; dejamos todo como estaba, salvo el texto del correo, que debe ser más claro».
  NO cambia cuándo sale (resumen L-V 19:00 y el aviso inmediato del fin de mes), a quién (`CORREO_ADMON` y la campana de Administración)
  ni qué facturas entran. Se descartó, también el 15/12/26, bloquear «Facturar rutas» por encima de 60 días: todo como estaba.
- Texto (`AvisadorPlazoLegalFinDeMes`, `PlazoLegalFinDeMes.cs`): asunto «Solo informativo, resumen del dd/MM/yyyy: N facturas con el
  último cobro a más de 60 días de la entrega» (fin de mes: «Solo informativo, fin de mes: …»). Primera frase en negrita «Este correo es
  solo informativo: no tiene que hacer nada.» (`NO_HAY_QUE_HACER_NADA`), luego qué son (las facturas de hoy fuera del fin de mes, o las
  del fin de mes con empresa, corte y quién lo lanzó), que se han hecho con los plazos de pago que tenía el pedido y que con ellos el
  último cobro cae más de 60 días después de la entrega, el límite legal, y «Las facturas se han hecho como siempre: no se han hecho por
  pasar de 60 días ni se ha cambiado ningún plazo de pago.» (`NI_BLOQUEADAS_NI_CAMBIADAS`). Fuera «estamos financiando…».
- Columnas: Cliente/contacto, Nombre, Factura, Origen (pedido N), **Vendedor** (nuevo), Albarán más antiguo, Fecha de entrega, Último
  vencimiento, «Días desde la entrega hasta el último cobro» (antes «Días»), «Días por encima de 60» (antes «Exceso»), Plazos de pago,
  «Facturado por» (antes «Aceptado por») y «Facturada el» (antes «Cuándo»). «Facturado por» (`FacturadoPor`): «usuario (lo aceptó al
  facturar)»; sin aceptar, «(en «Facturar rutas» el programa no pregunta)», «(no se le preguntó: versión de Nesto anterior)» en el fin de
  mes y «(el programa no le preguntó)» en los demás. Ya no sale «facturado sin confirmación».
- Vendedor: `FilaAvisoPlazoLegal.Vendedor`/`NombreVendedor` (aditivos en el JSON de Modificaciones). El código se pone al apuntar, de la
  cabecera que ya está en memoria (`AnotarPlazoLegal` y el destino del fin de mes); el nombre (y el código de las filas apuntadas antes)
  con UNA lectura corta por clave justo antes de mandar (`LectorVendedoresPlazoLegalSql.Completar`: CabPedidoVta por empresa y pedido +
  Vendedores, NOLOCK, 10 s, trozos de 500). Si falla: ELMAH «[Plazo legal] No se ha podido leer el vendedor…» y el correo sale sin él.
- Campana: «Facturas a más de 60 días: resumen del día (informativo)» / «Fin de mes: facturas a más de 60 días (informativo)», cuerpo
  «Solo informativo: no tiene que hacer nada. …No se ha cambiado ningún plazo.». Mismo `Tipo` `FinDeMesPlazoLegal` y mismos datos.
- Los avisos a quien factura (`Avisos` de CrearFactura y del fin de mes) no cambian.

### Facturar «Al completar el pedido» con líneas sin albarán: el mensaje habla del modo de facturación (NestoAPI#915, 01/12/26)
- prdCrearFacturaVta no factura un pedido con `MantenerJunto` = 1 (modo de facturación 2, «Al completar el pedido») con líneas en estado < 2 y lo
  dice con «[WARNING] No se puede facturar porque tiene marcado el servir junto y hay líneas que no tienen el albarán creado». Engañoso: «Servir
  junto» es el modo de SERVICIO; lo que bloquea es el de FACTURACIÓN. El procedimiento no se ha tocado.
- La API lo traduce con `ReglaBloqueoModoFacturacion` (pura): «No se puede facturar todavía: el pedido está en modo de facturación «Al completar el
  pedido» y le quedan N líneas sin albarán. Para facturar solo lo servido, cambie el modo de facturación a «Por entregas».» (nombres de
  `Constantes.Pedidos.ModosFacturacion.Nombre`; N sale de las líneas ya cargadas, sin consultas nuevas).
- `ServicioFacturas.CrearFactura`: en el `catch (SqlException)` se reconoce la frase y se lanza `FacturacionException` con código
  `FACTURACION_AL_COMPLETAR_CON_PENDIENTES`, marcada `AsWarning`, sin el SqlException dentro (el texto original va en
  `Data["MensajeProcedimiento"]`) y con registro en ELMAH como antes.
- Facturar rutas: su comprobación previa (`PuedeFacturarPedido`) usa el mismo texto (`GestorFacturacionRutas.MotivoFacturaPendiente`, ya no
  «MantenerJunto=1 y hay N línea(s)»; si lo que falta es el P.O. que exige el cliente o es otro pedido de la misma P.O., lo dice así). Si llega por
  CrearFactura, `DetectarSeveridad` trata la `NestoBusinessException` con `IsWarning` como Warning (no va a ELMAH como Error).
- **El camino real (01/12/26)**: el texto acababa en «cambie el modo de facturación a «Por entregas»», que con plazos distintos de la ficha NO
  está permitido (`ModosFacturacionPermitidos`). Ahora (`ReglaBloqueoModoFacturacion.Mensaje(n, puedeFacturarLoServido, porEntregasPermitido)`):
  con el permiso `PermitirFacturarLoServido` «Para facturar solo lo servido, puede usar «Facturar lo servido»[ o cambiar el modo de facturación a
  «Por entregas»].»; sin él «…pídaselo a Facturación («Facturar lo servido»).» (o «cambie … a «Por entregas» o pídaselo a Facturación…»).
  «Por entregas» solo se recomienda si está permitido (`PorEntregasPermitido`: contado, CR o fin de mes, o plazos de la ficha). En CrearFactura
  (`MensajeBloqueoAlCompletar`, solo en el camino del error) se lee el permiso de quien factura y una consulta a CondPagoClientes; si fallan, ni
  permiso ni «Por entregas». Facturar rutas lee el permiso una vez por tanda y no consulta los plazos (no recomienda «Por entregas»).
- **Sin escribir nada antes (Nesto#658, 03/12/26)**: el procedimiento rechazaba DESPUÉS de que `CrearFactura` hubiera escrito en el pedido
  (serie del abono puro, CCC en blanco, visto bueno #338 y el recálculo preventivo de líneas): la RowVersion de las líneas cambiaba (Version
  de #873) sin cambiar Usuario/Fecha ni `HuellaContenido`, y Nesto decía «lo ha modificado <el último que lo editó>» y daba 409 al guardar
  (pedido 931867). Ahora `ComprobarBloqueoAlCompletarSinEscribir`, justo después de `ValidarLineasParaFacturar` y del IVA y antes de la
  primera escritura, mira LO MISMO que el procedimiento EN LA BD (`MantenerJunto` de la cabecera y alguna línea con `Estado < 2`; no la
  memoria, que con el contexto compartido de rutas puede ser de antes de albaranar) y lanza el mismo error de arriba (código, mensaje,
  `AsWarning`, ELMAH; `Data["Comprobacion"]`). Si la lectura falla, ELMAH y sigue: el procedimiento es la última barrera (el `catch` de
  #915 se queda). El recálculo y el visto bueno siguen igual cuando la factura sí se intenta. Tests `…_Nesto658` en
  `ServicioFacturasCrearFacturaTests`. Queda fuera: el traspaso a la empresa espejo (pedidos sin IVA) va ANTES de esta comprobación (no se
  ha movido: no está claro que el pedido de origen y el traspasado tengan las mismas líneas), y los OTROS rechazos del procedimiento siguen
  dejando escrito lo de antes (deshacerlo exigiría una transacción alrededor de un procedimiento que abre y deshace la suya, #276/#291).

### Facturar lo servido (Carlos 01/12/26, Dirección)
- Por qué: un pedido «Al completar el pedido» (MantenerJunto = 1), o con plazos de pago distintos de los de la ficha (los triggers lo dejan
  «al completar»: regla «una sola factura»), no se factura hasta completarlo y hay pedidos meses con mercancía entregada sin facturar. Es
  ilegal: hay que facturar antes del día 16 del mes siguiente a la entrega. Alfredo y Santiago (Facturación/Almacén) facturan lo que ya está en
  albarán, avisados antes de qué entra y qué queda.
- Permiso: ParametrosUsuario `PermitirFacturarLoServido` (`Constantes.ParametrosUsuario.PERMITIR_FACTURAR_LO_SERVIDO`), SOLO la fila del propio
  usuario («1»; leer no crea filas; la de «(defecto)» = 0 no da permiso). Empieza por «Permitir»: solo Dirección/Informática lo cambian por la API.
  `Scripts/FacturarLoServido_Permiso.sql` (idempotente; «(defecto)» = 0, Alfredo y Santiago = 1). Sin el script nadie lo tiene (403).
- `POST api/Facturas/FacturarLoServido` `[Authorize]` `{ Empresa, Pedido, Ensayo, PlazoLegalAceptado (bool?) }` → `FacturarLoServidoDTO`
  { Empresa, Pedido, Ensayo, Cliente, Contacto, ModoFacturacion (nombre), SePuedeFacturar, Motivo, Albaranes [{ Albaran, Fecha, BaseImponible,
  Total, Lineas [{ Linea, Producto, Descripcion, Cantidad, BaseImponible, Total, Estado, Picking }] }], BaseImponible, Total, LineasPendientes
  [mismas líneas], BaseImponiblePendiente, TotalPendiente, FormaPago, PlazosPago, Vencimientos [fechas], PlazoLegal (el bloque de los 60 días o
  null), NumeroFactura y EmpresaFactura (null en el ensayo), Avisos }. Errores (sobre de GlobalExceptionFilter `{ error: { code, message,
  details } }`): 403 texto «No tiene permiso para facturar lo servido de un pedido sin completar: pídaselo a Facturación.»; 400 sin empresa o
  pedido; 404 si no existe; 400 `FACTURAR_LO_SERVIDO_NO_SE_PUEDE` (nota de entrega; fin de mes sin agrupar: «lo servido se factura en el fin
  de mes»; sin IVA, va a la empresa espejo: «Facture el pedido desde Nesto»; nada en albarán); 400 `FACTURACION_PO_NO_ENTERA` (la regla de la
  P.O., NO se salta: con P.O. y algo pendiente, el texto de `ReglaPOEntera`); 409 `PLAZO_LEGAL_SIN_ACEPTAR` con `PlazoLegalAceptado` = false
  y por encima de 60 días (`error.details.PlazoLegal`, texto + «No se ha facturado: para facturarlo igualmente, acéptelo y vuelva a
  facturar.»); y los de «Crear factura».
- `Ensayo` = true: no escribe nada; con `SePuedeFacturar` = false da el `Motivo` en vez de error. Sin ensayo: `MantenerJuntoTemporal.Quitar`
  (la pieza común con el fin de mes, extraída de `ServicioFacturarFinDeMes`), rastro en `Modificaciones` (Tabla «Pedidos»; Anterior: Proceso
  «Facturar lo servido», pedido, modo, MantenerJunto, LineasPendientes; Nuevo: albaranes, LineasFacturadas, importes,
  MantenerJuntoQuitadoYRepuesto y PlazoLegal si supera con «Aceptado por el usuario» | «Sin confirmación»; Usuario = quien llama),
  `CrearFactura` con el MISMO contexto (como el fin de mes) y `MantenerJuntoTemporal.Restaurar` (también si la factura falla; si no se puede, un
  aviso «póngaselo a mano»). Lo que queda sigue en el pedido con su modo tal como estaba (trgCabPedidoVtaModoFacturacion acompaña el bit: 2 → 1 →
  2). Un pedido «Por entregas» o «Todo ahora» también vale: factura lo que haya en albarán, como «Crear factura».
- El plazo legal (vencimientos previstos y los 60 días) sale del NÚCLEO COMÚN `CalculoPlazoLegalPedido` (también lo usa ya el fin de mes):
  `Calcular(empresa, cliente, pedido, líneas que entran, datos, hoy, contactoCobroFicha)` y, para un pedido, `CalcularParaPedido` con
  `LectorPlazoLegalPedidoEf` (las tres lecturas del fin de mes para ese cliente y pedido + Clientes.ContactoCobro de la ficha). Abonos (total
  ≤ 0) y pedidos sin nada en albarán: PlazoLegal null. Si falla la lectura: ELMAH y «no calculable» (no bloquea).
- Pendiente: la gemela de Nesto (botón «Facturar lo servido» en el pedido con el ensayo delante y la confirmación del plazo legal).

### Interbloqueo al crear líneas de contabilidad (ELMAH 30/11/26)
- `ContabilidadService.CrearLineas(List)` y `CrearLineasYContabilizarDiario(List)` abren su contexto (y su transacción) en cada intento y se
  reintentan 3 veces ante un 1205 (#273), ahora con espera al azar (`aleatorio`, como #646). Agotados los intentos, `ReintentarSiDeadlockYDecirlo`
  lanza «No se ha podido contabilizar: otro proceso estaba usando las mismas tablas… (interbloqueo); diario X de la empresa Y (n líneas, asiento,
  usuario, fecha, primera cuenta)…» con el 1205 dentro; el error de `CrearLineas(db, …)` también dice qué se contabilizaba (`DescribirLineas`).
- Los overloads con `NVEntities` NO reintentan: la transacción es del llamador (cierre de caja y cobro de deuda del reparto, señal de evento en
  caja, tramitar/pagar/modificar reembolsos y el reembolso al entregar, recepción de compras, remesas). El reintento, si hace falta, va en él.

### Resumen de ventas con un año entero: tiempo de espera propio (ELMAH 30/11/26)
- `prdInformeResumenVentas` (GET api/Informes/ResumenVentas y …/Pdf) con 01/01-30/11/2026 agotó los 30 s de EF (500); repetida, 5,5 s.
  `InformesService.LeerResumenVentasAsync` le da 120 s (`TIEMPO_ESPERA_RESUMEN_VENTAS`, `ConTiempoDeEsperaAsync` lo restaura después; no
  baja uno mayor). Si aun así se agota (`EsTiempoDeEspera`: SqlException -2 o Win32Exception 258), el controlador da 503 «El informe está
  tardando más de lo normal: vuelva a pedirlo en un momento o acorte el periodo.» (NestoBusinessException con RegistrarEnLog).
- Mismo riesgo, sin tocar: DetalleRapports (prdInformeRapportEstado9), extracto contable, facturación de tienda anual, altas y bajas y
  pérdida desconocida (rangos largos con los 30 s por defecto).

### Fin de mes: «Al completar» sin completar, fecha de cada albarán y las dos empresas (Facturación, Carlos 01/12/26)
- Por qué: el fin de mes factura lo servido de los pedidos «Al completar el pedido» (`MantenerJunto`; al destino se le quita y se le repone)
  y solo lo decía en el `Aviso` del grupo. Facturación quiere verlos y decidir uno a uno.
- LA REGLA (pura) `ReglaSinCompletarFinDeMes` (`Infraestructure/Facturas/Agrupacion/ReglaSinCompletarFinDeMes.cs`): un pedido del grupo
  (destino o no) con `MantenerJunto` y líneas en estado -1..1 (pendiente / en curso; el presupuesto no cuenta).
- Contrato (aditivo) de `POST …/FinDeMes/Previa`: cada `Grupos[i]` lleva `SinCompletar` (bool) y `PedidosSinCompletar`
  [{Pedido, LineasPendientes}] (vacía si no hay); la respuesta, `GruposSinCompletar` {Cantidad, Claves[]}. Cada `Grupos[i].Pedidos[j]`
  lleva además `AlbaranesDetalle` [{Numero, Fecha}] (la fecha más antigua de las líneas de ese albarán que entran); `Albaranes` (enteros)
  sigue igual.
- Al facturar no cambia nada: con `GruposConfirmados` solo se factura lo confirmado (la pantalla de Nesto deja sin marcar los grupos de
  `GruposSinCompletar`); sin `GruposConfirmados` (Nesto 1.10.70.0) se factura lo servido como hasta ahora.
- Las dos empresas: `Empresa` vacía sigue siendo la 1. Para la 1 y la 3 (espejo) el cliente hace UNA LLAMADA POR EMPRESA, seguidas (así lo hace
  Nesto). Nada lo impide: no hay estado estático por empresa y la clave del grupo empieza por la empresa («empresa|cliente|contacto|IVA»), así
  que la 1 y la 3 no chocan en `GruposConfirmados`. OJO: en cualquier empresa, un pedido con IVA de cabecera vacío se salta («no tienen IVA (van
  a la empresa espejo): facture estos pedidos desde Nesto»); en la 3 los pedidos traspasados llevan IVA (el traspaso pone `IVA_POR_DEFECTO`).

### Fin de mes: cambiar forma y plazos de pago de un grupo desde la vista previa (Facturación, Carlos 01/12/26)
- Por qué: Facturación quiere «ver los pedidos agrupados antes de facturar, para cambiar plazos de pago»; hasta ahora había que abrir cada pedido.
- `PUT api/FacturacionRutas/FinDeMes/Grupos/Plazos` (permisos e interruptor del fin de mes) con `{ Empresa?, FechaCorte? (yyyy-MM-dd, LA
  MISMA de la previa; vacía = hoy, como la previa), Clave, Huella, FormaPago? (null/vacía = no cambia), PlazosPago, Ensayo }` →
  `{ Ensayo, Grupo (el `GrupoPreviaFinDeMes` recalculado, con su Huella nueva y su PlazoLegal), Pedidos [{Pedido, FormaPagoAnterior,
  PlazosPagoAnterior, PrimerVencimientoAnterior, FormaPago, PlazosPago, PrimerVencimiento, CccCambiada}], Avisos }`.
  400 (texto): sin Clave o sin PlazosPago, clave que no es «empresa|cliente|contacto|IVA», forma o plazos que no existen en la empresa,
  forma que exige CCC y pedidos sin él ni en el pedido ni en la ficha de su contacto (los dice todos), pedidos con vencimientos a mano
  (`EfectosPedidoVenta`: mandan sobre los plazos al facturar, así que el cambio no serviría; se cambian o quitan en el pedido).
  409 (texto): el grupo ya no está en el fin de mes, ya no se facturaría (excluido, retenido, P.O. obligatorio…) o la `Huella` no coincide
  («…actualice la vista previa y vuelva a intentarlo.»).
- Qué hace (`ServicioFacturarFinDeMes.CambiarPlazosGrupo`, partial `ServicioFacturarFinDeMes.Plazos.cs`; regla pura
  `ReglaCambioPlazosFinDeMes`): a TODOS los pedidos del grupo (no solo al destino, para que la factura salga con esos plazos sea cual sea el
  destino) lo mínimo del PUT del pedido con esos campos: `Forma_Pago` (si viene) y `CCC` como el PUT (si la forma lo exige, el del pedido o
  el de la ficha de su contacto; si no, ninguno), `PlazosPago`, `Primer_Vencimiento` recalculado como al crear el pedido (fecha del pedido +
  días + meses del primer plazo, ajustado a los días de pago del contacto de cobro; con `FijarPrimerVto` no se toca y se avisa), `Usuario` y
  `Fecha_Modificación`. NO manda correos, no toca líneas ni `vtoBuenoPlazosPago`. El disparador `trgCabPedidoVtaUpd` pone MantenerJunto = 1
  si los plazos no son de la ficha salvo contado, CR y periodo FDM, pero con plazos de la ficha pone MantenerJunto = 0 SIN mirar FDM: un pedido
  «Al completar el pedido» pasa a «Por entregas». NO se conserva (cambiaría qué se factura: ver «Los otros caminos que escriben PlazosPago» en
  pedidos-venta.md, NestoAPI#926 encargo C, 15/12/26); se avisa pedido a pedido en `Avisos`, en el ensayo y al guardar, con red de seguridad.
  «Contado con Mantener junto» (#686) se rechaza como en el PUT (con FDM no se da).
- La `Huella` del grupo lleva desde hoy también la forma y los plazos del destino: si alguien los cambia después de la previa (aquí o en el
  pedido), el grupo confirmado no se factura («Ha cambiado desde la vista previa…»), porque el plazo legal aceptado ya no valdría.
- `Ensayo` = true: se aplica en memoria, se recalcula el grupo (sobre todo el `PlazoLegal`) y se deja todo como estaba; no graba nada.
- Rastro: una fila en `Modificaciones` (Tabla «Pedidos», Proceso «Fin de mes: forma y plazos de pago del grupo desde la vista previa»,
  Anterior = clave y por pedido forma/plazos/primer vencimiento; Nuevo = lo nuevo, CccCambiada, huella y plazo legal; Usuario).

### Fin de mes: clientes retenidos con tope el día 15 y aviso de albaranes del mes anterior sin facturar (Carlos 01/12/26)
- Por qué (BOE): lo entregado a un profesional se factura antes del día 16 del mes siguiente (RD 1619/2012, art. 11) y una factura que agrupa
  albaranes solo junta los de un mismo mes natural (art. 13). El jefe de ventas aparta cada mes clientes del fin de mes por motivos comerciales
  (albarán a 0 €, resto pequeño, espera al siguiente pedido); hasta ahora cambiando a mano el periodo de los pedidos. Decisión de Carlos: se
  puede, con nombre y con tope el día 15 del mes siguiente; al acercarse el tope SE AVISA (no se factura solo).
- Tabla `dbo.RetencionesFinDeMes (Id, Empresa, Cliente, Mes date = día 1, Motivo, Usuario, Fecha, UsuarioFin, FechaFin)` fuera del EDMX
  (`Scripts/Issue1522c_RetencionesFinDeMes.sql`, sa, idempotente; índice único filtrado: una viva por empresa/cliente/mes; GRANT SELECT,
  INSERT, UPDATE). Viva = sin FechaFin. `RepositorioRetencionesFinDeMesSql` (caché de 5 min de si existe; sin tabla, ninguna, ELMAH una vez y
  aviso en `Avisos` del fin de mes).
- LA REGLA (pura) `ReglaRetencionFinDeMes` (`RetencionesFinDeMes.cs`): `FechaTope(mes)` = día 15 del mes siguiente; `DiasHastaTope`;
  `MesPorDefecto` (hasta el 15, el anterior; después, el actual); `MotivoNoSePuedeRetener` (sin motivo, mes futuro o tope pasado → 400);
  `PuedeRetener` (Facturación, Administración, Dirección, Informática, el vendedor de alguno de los contactos del cliente o su jefe de ventas:
  alguien de su equipo de `EquiposVenta` lleva el cliente, como Nesto#458; el vendedor del usuario sale del claim «Vendedor» o de
  ParametrosUsuario); `RetencionQueAplica` (una viva del cliente para el mes de ALGUNO de los albaranes que entran: el fin de mes de
  noviembre lanzado el 1 de diciembre sigue respetando la de noviembre); `TocaAvisar` (laborables del 8 al 15).
- Endpoints: `GET api/FacturacionRutas/FinDeMes/Retenciones?empresa=&mes=yyyy-MM` (permisos del fin de mes o tener vendedor) →
  [{Empresa, Cliente, Nombre, Mes, Motivo, Usuario, Fecha, FechaTope, DiasHastaTope, Albaranes [{Empresa, Cliente, Numero, Fecha, Pedido,
  Base, BaseCero}], Base}]; `PUT …/FinDeMes/Retenciones/{cliente}` {Empresa?, Mes? (yyyy-MM, por defecto `MesPorDefecto`), Motivo} (crea o
  actualiza la viva; devuelve la misma fila del GET; 403 texto si no es suyo, 404 si el cliente no existe, 400 sin motivo / mes futuro /
  tope pasado / sin tabla); `DELETE …/FinDeMes/Retenciones/{cliente}?empresa=&mes=` (la levanta; 404 si no había). `GET
  api/FacturacionRutas/AlbaranesMesAnteriorSinFacturar?empresa=&mes=` (permisos del fin de mes; empresa vacía = la 1 y la 3; mes por defecto
  el anterior) → `InformeAlbaranesSinFacturar` {Mes, FechaTope, DiasHastaTope, Texto, Retenidos[], NoRetenidos[] (cada uno {Empresa,
  Cliente, Nombre, Albaranes[], Base, Motivo, Usuario, FechaRetencion, Retenido}), AlbaranesBaseCero[], Albaranes, Base}.
- Albaranes sin facturar de un mes (`LectorAlbaranesSinFacturarEf`, LINQ con proyección): líneas en estado albarán (2) con fecha de albarán
  en el mes, de pedidos que no son nota de entrega (sin mirar el periodo: también los «normales» que se quedaron sin facturar); por albarán,
  la fecha más antigua, el pedido y la base.
- En el fin de mes (los dos flujos, también Nesto 1.10.70.0): el grupo retenido no se factura, sale en `Saltados` con `Codigo` = `RETENIDO` y
  Motivo «Retenido por manuel hasta el 15/12: motivo», y la previa lo devuelve en `Retenidos` [{Empresa, Cliente, Nombre, Mes, Motivo,
  Usuario, FechaTope, Albaranes [{Numero, Fecha, Pedido, Base, BaseCero}], Base}].
- Job `fin-de-mes-albaranes-pendientes` (`AvisoAlbaranesSinFacturarJobsService`, 8:00 diario; solo actúa los laborables del 8 al 15 según
  `EsLaborableOficina` = festivos de Algete, #779): albaranes del MES ANTERIOR sin facturar de las empresas 1 y 3. Correo de
  nesto@ a `administracion@` con copia a `alfredo@` (`JEFE_ALMACEN`: no hay buzón de Facturación y Alfredo lanza el fin de mes) con
  retenidos (quién y motivo), sin retener y aparte los de 0 €; campana (tipo `FinDeMesAlbaranesPendientes`) a los miembros de los grupos del
  dominio Facturación y Administración; y a cada usuario que retuvo, solo lo suyo (campana y correo a su `CorreoDefecto` si lo tiene). Dice
  cuántos días quedan; el 15, «ÚLTIMO DÍA». Una vez por día (fila en `Modificaciones`, Tabla «AvisoAlbaranesSinFacturar», Anterior =
  yyyy-MM-dd). Sin nada pendiente no manda nada. Un fallo va a ELMAH y no rompe nada; sin reintentos de Hangfire.

### Cobro con tarjeta que no se contabiliza: reintentos idempotentes (PagoTPV F32B71C40222, Carlos 01/12/26)
- Caso (30/11/26, ELMAH): notificación de Redsys de un cobro autorizado (orden F32B71C40222, cliente 40222, 197,31 €). `ProcesarNotificacion`
  → `ContabilizarCobro` → `ContabilidadService.CrearLineasYContabilizarDiario` falló por interbloqueo (1205) tras sus 3 reintentos. El cobro
  quedó en el banco y SIN apuntar; solo salió el correo post-cobro con el error y alguien puso a mano un prepago en el pedido 932185
  (Prepagos.Importe 197,31, «por TARJETA pedido 932185»).
- Ahora (`ServicioPagos.AplicarCobroSegunDestino`, el MISMO camino para la notificación y el reintento): si falla, además del correo de
  siempre, `ReintentoContabilizacionCobroTPV.Encolar(pago, 1)` (Hangfire `Schedule`) a los 5 minutos; si vuelve a fallar, a los 15 y a los
  60; después se rinde: correo a `administracion@` «ERROR: cobro con tarjeta X SIN contabilizar: hágalo a mano» («No se ha podido
  contabilizar tras 4 intentos…», con el último error). Solo para los destinos que apuntan dinero (`PrepagoPedido` y `ContabilizarCobro`);
  el alta de tarjeta (0 €) y el carrito sin pedido no se reintentan (no fallan: no apuntan nada). El job no tiene reintentos de Hangfire.
- IDEMPOTENCIA (LA REGLA, pura: `ReglaReintentoCobroTPV.Resolver`), antes de cada reintento. OJO: `PagoTPV.ExtractoClienteId` NO es una
  marca de contabilizado (es el efecto que paga el enlace) y la contabilización no deja marca en `PagosTPV`: la fuente de verdad es el
  extracto. No apunta si: (1) el pedido de la app ya tiene el prepago de la API (su concepto lleva la orden); (2) hay apuntes de pago del
  cliente desde el día del cobro con el concepto que pone `ContabilizarCobro` («Pago TPV …», `ConceptoContabilizacion`) que suman el importe
  (lo hizo la API); (3) hay un apunte de pago por el mismo importe desde el día del cobro con la orden (entera o los 10 últimos caracteres,
  como el Nº de documento que pone la API) o el documento del cobro en el concepto o en el documento (a mano); (4) alguien ha puesto un
  prepago por el mismo importe en un pedido del cliente DESPUÉS del cobro (el caso real); (5) los efectos que pagaba el enlace ya no tienen
  pendiente (dudoso). En todos: no apunta, rastro y correo a Administración («…ya estaba apuntado» o «…lo da por resuelto a mano», con el
  motivo). Si contabiliza en un reintento, también lo dice («…contabilizado en el reintento N. No hay que hacer nada.»).
- Lecturas (`LectorEstadoCobroTPVEf`): apuntes de pago (TipoApunte 3) del cliente desde el día del cobro, prepagos de sus pedidos desde ese
  día (y los del pedido de la app), y el pendiente de sus efectos. Rastro: `Modificaciones` (Tabla «PagosTPV», Anterior = pago, orden, cliente,
  importe e intento; Nuevo = resultado y detalle). Sin tablas ni scripts nuevos.
- Lo que NO cambia: el apunte del reintento lleva la fecha del día en que se hace (como la notificación: `DateTime.Today`); una notificación
  repetida de Redsys que vuelva a fallar encola otra cadena de reintentos (cada uno comprueba antes de apuntar).

### Enlaces de pago: el pedido guardado en el enlace y el cobro de un pedido sin facturar al prepago (NestoAPI#849, Carlos 01/12/26; encendido, ver la corrección del 11/12/26)
- Ya estaba (corte 1, 11/11/26, commits 1674663e y 5e3de768): columnas `PagosTPV.EmpresaPedido` (nvarchar(2)) y `PagosTPV.Pedido` (int),
  fuera del EDMX (`Scripts/Issue849_PagosTPV_Pedido.sql`, ya lanzado: se ven en producción), `ColumnaPedidoPagosTPV` (SQL plano; sin la
  columna, todo por el concepto), relleno hacia atrás de 12 meses y, al crear un enlace TPV virtual (o el cobro de un pedido de la app),
  se guarda el pedido de la solicitud o el del concepto si existe y es del mismo cliente; `LectorEnlacesPagoPedido` (consulta de reembolso
  #734, propuesta de envío #824, borrar pedido, pago a plazos…) ya miraba primero la columna.
- Lo que faltaba y se hace ahora:
  - **Contrato aditivo** `SolicitudPagoTPV.PedidoRelacionado` (int?, en `POST api/Pagos`): el pedido que paga el enlace, de la empresa de
    la solicitud. A diferencia de `Pedido` (que el controlador anula: convertiría el enlace en un cobro de la app), NO cambia el Tipo: sigue
    siendo TPVVirtual (correo previo, reintentos…). Se guarda solo si existe y es del cliente; si no, el enlace se crea igual, sin pedido
    (NO cae al concepto) y la respuesta trae el aviso `PedidoNoGuardado` («No se ha podido asociar el pedido N al enlace (no existe o no es
    de este cliente): el enlace se ha creado igual, sin pedido.»). Sin él, como siempre (concepto). Con él, el concepto puede ser libre.
    **Desde el 14/12/26** un `PedidoRelacionado` que NO EXISTE o SIN NINGUNA LÍNEA es 400 y no se crea el enlace (`ReglaEnlacePedidoSinLineas`,
    caso 926042); el aviso `PedidoNoGuardado` queda para el pedido de otro cliente. Ver docs/claude/prepagos.md, «Cobro de un enlace en un
    pedido vacío: cómo se cierra».
  - El enlace que se regenera tras un pago denegado hereda el pedido del original (`ColumnaPedidoPagosTPV.CopiarDe`).
  - Miran primero la columna (el concepto, de respaldo): los avisos al crear el enlace (#679), el aviso de cobro con el envío en reparto
    con reembolso (`AvisarSiElEnvioVaContraReembolso` y `AvisoCobroEnlaceConReembolso.LeerDeBd`), la factura que liquida el enlace de un
    pedido ya facturado (`EfectosDelEnlaceDePedido`, #824; `LeerPedidoGuardadoEnlace`) y la auditoría (`GET api/Pagos/Auditoria` devuelve
    `Pedido`, para la pantalla de enlaces de Nesto).
- **Corte 2: el cobro de un pedido sin facturar va a su prepago** (`Infraestructure/Pagos/CobroEnlaceAlPrepago.cs`), dentro de
  `ServicioPagos.AplicarCobroSegunDestino` (el MISMO camino de la notificación y del reintento), solo en el destino ContabilizarCobro de un
  enlace TPV virtual. LA REGLA (pura) `ReglaCobroEnlaceAlPrepago.Decidir`: al prepago SOLO si el enlace tiene el pedido GUARDADO (nunca
  adivinado del concepto al cobrar), no paga efectos, el pedido existe y es del mismo cliente, no tiene ninguna línea facturada, tiene algo
  pendiente/en curso/en albarán y el cobro no pasa de lo que queda (total sin facturar − prepagos sin facturar, +1 céntimo). Si no, como
  siempre (a cuenta o liquidando la factura del pedido, #824).
  - Prepago: concepto `Enlace pago pedido {pedido} {orden}` (lleva la orden de Redsys: idempotente como el de la app), cuenta = la del
    parámetro `CuentaBancoTarjeta` (la misma en la que hoy se apunta el cobro del enlace; sin él, 57200013), `Prepagos.FechaCobro` = día del
    cobro (#860; sin la columna, nada), Usuario = quien creó el enlace. Núcleo común con el de la app: `ApuntarPrepago` (pedido que no existe
    → lanza y se reintenta; mismo concepto ya apuntado → no se duplica; aviso #873). Rastro en Modificaciones (Tabla «PagosTPV»).
  - Un cobro nunca se apunta dos veces: `ReglaReintentoCobroTPV.Resolver` da por resuelto (por la API) un cobro si algún prepago del cliente
    tiene su orden en el concepto y su importe; el reintento sigue mirando también el extracto (`Pago TPV …`).
  - **Interruptor** ParametrosUsuario «(defecto)» `Pagos.EnlacesPedidoAlPrepago`: SIN FILA = SOMBRA (el dinero va como siempre y deja una
    fila en Modificaciones, Tabla «PagosTPV», «Sombra: habría ido al prepago del pedido…»); «1» = activo; «0» = apagado (ni lee ni deja
    rastro). Por qué en sombra: la issue pedía estudiarlo antes con Administración (pegas: el prepago se borra con el pedido —la API ya no
    deja borrar un pedido con prepagos, Nesto viejo sí—, y la fecha del banco: ahora va en `FechaCobro`, falta comprobar que
    `prdCrearFacturaVta` la use). Sin script.
    **ENCENDIDO (corrección del 11/12/26): `Pagos.EnlacesPedidoAlPrepago` = 1 en producción**; desde el 04/12/26 estos cobros nacen como
    prepagos con `Origen` `ENLACE_TPV` (ver `docs/claude/prepagos.md`). Lo de «sombra» y «NO ENCENDER» de aquí abajo es la historia del 01/12.
    **NO ENCENDER (Carlos 01/12/26) hasta que estén publicadas las medidas 1 y 2 de `docs/claude/prepagos.md`** (el prepago sigue a las
    líneas al unir/agrupar y el vigilante diario de prepagos huérfanos): con el interruptor encendido el cobro del enlace deja de ir al
    extracto y pasa a depender de que el pedido se facture con su prepago.
- Para Nesto y NestoApp (no cambia nada si no lo mandan): al crear un enlace de pago desde un pedido o eligiendo un pedido, mandar
  `"PedidoRelacionado": 932185` en el cuerpo de `POST api/Pagos` (y enseñar el aviso `PedidoNoGuardado` si vuelve). Nesto hoy manda
  Empresa, Cliente, Importe, Descripcion «Pago pedido N de Nueva Visión», Correo y Movil (`PedidoVentaService.EnviarCobroTarjeta`).
- Pendiente: que Nesto/NestoApp manden el campo; la pantalla de enlaces de Nesto con la columna Pedido; lo del corte 2 de la issue que no se ha hecho (cuenta de anticipos separada y aplicar el anticipo en la
  factura con su fecha, efecto en remesas/Verifactu/cuadre de bancos). Tests: `CobroEnlaceAlPrepago849Tests`, `PedidoEnlacePago849Tests`.
- **Fila «Contabilizado» en el correo interno «Cobro NestoPago realizado» (Carlos 02/12/26)**: el que va a `administracion@` (con copia a
  quien creó el enlace) dice dónde ha quedado el dinero; el correo del cliente, el asunto y las demás filas no cambian. El correo ya salía
  DESPUÉS de contabilizar (`ProcesarNotificacion`: `AplicarCobroSegunDestino` en su try/catch, luego `EnviarCorreoPostCobro`, que nunca
  lanza), así que el texto sale de lo que devuelve la contabilización (`ResultadoContabilizacionCobro`: Donde, PedidoPrepago,
  PedidoRelacionado), sin consultas nuevas. LA REGLA (pura) `ReglaTextoContabilizacionCobro.Texto` (`Infraestructure/Pagos/ContabilizacionCobroTPV.cs`):
  «En el extracto del cliente, como cobro a cuenta» (+ « (a cuenta del pedido N)» si el enlace tiene pedido: el guardado o, en los enlaces
  antiguos, el del concepto), «En el extracto del cliente, liquidando los efectos cobrados» (enlace de efectos o factura del pedido, #824),
  «Como prepago del pedido N», «Todavía sin contabilizar: se reintentará automáticamente (a los 5, 15 y 60 minutos)» (falló y quedó
  programado el reintento) y «Sin contabilizar: revíselo a mano» (falló sin reintento, no se sabe, o `ContabilizarCobro` no apuntó nada
  por no tener cliente o el parámetro `CuentaBancoTarjeta`, que antes pasaba en silencio). Sin dinero que apuntar, sin fila.
  Si el apunte entra en un reintento NO se manda otro «Cobro NestoPago» (pendiente de decidir; el reintento ya manda su «…contabilizado en
  el reintento N»): añadirlo es llamar a `EnviarCorreoPostCobro(pago, null, ReglaTextoContabilizacionCobro.Texto(resultado, false, false))`
  con lo que devuelve `AplicarCobroSegunDestino` en `ReintentoContabilizacionCobroTPV.CrearPorDefecto`. Tests: `ContabilizacionCobroTPVTests`.

### Resumen de ventas con Unión Láser aparte (sugerencia 1533 del jefe de ventas, Carlos 01/12/26)
- Por qué: el jefe de ventas quiere ver las ventas de cada vendedor SIN los aparatos de Unión Láser y, al lado, los de Unión Láser. El
  informe oficial (`prdInformeResumenVentas` → `prdInformeResumenVentas2022`) es EL INFORME OFICIAL DE VENTAS: no se toca ni un céntimo ni
  el procedimiento.
- Contrato (aditivo): `GET api/Informes/ResumenVentas/Pdf` y `GET api/Informes/ResumenVentas` con `separarUnionLaser` opcional (bool, por
  defecto false = el oficial, igual que siempre). Con true: el PDF va en horizontal con el subtítulo «Unión Láser aparte» y las columnas
  Año Actual, Año Anterior, Diferencia (€), Diferencia (%) (todas SIN Unión Láser) y UL actual, UL año anterior, Diferencia UL; el JSON
  devuelve `ResumenVentasUnionLaserDTO` (los campos oficiales VtaNV/VtaCV/VtaVC/VtaUL/VtaTotal sin tocar, más AnnoActual, AnnoAnterior,
  DiferenciaEuros, DiferenciaPorcentaje sin UL y UnionLaserActual, UnionLaserAnterior, UnionLaserDiferencia). Antes de 2022: 400 «El
  informe con Unión Láser aparte solo está disponible para periodos desde el 01/01/2022.» (el procedimiento antiguo da una columna por
  empresa). Tiempo de espera agotado: el mismo 503 que el oficial.
- Cuadra por construcción: se llama al procedimiento oficial como siempre y aparte `GestorResumenVentasUnionLaser.SQL_UNION_LASER` (SQL
  parametrizado fuera del EDMX, 120 s como el oficial) calcula SOLO la parte de Unión Láser con las mismas reglas del procedimiento (mismas
  tablas y uniones, clientes excluidos 3433/11736/11948, empresa 1 y la 3 con origen 1 en facturas, solo la 1 en albaranes FDM en estado 2,
  día completo y el año anterior con DATEADD(yy, -1), año anterior solo facturas, suma por documento a money). Las columnas sin UL se
  obtienen RESTANDO (`Separar`, regla pura con tests): (sin UL) + (UL) = oficial en año actual, anterior y diferencia. El % sin UL usa
  `CalcularDiferenciaPorcentaje` del oficial (anterior 0: +100 % / -100 % / 0 %).
- «Unión Láser» = el criterio de las comisiones (`EtiquetaUnionLaser.PredicadoFiltro`) sobre la misma vista `vstLinPedidoVtaComisiones`
  (EXISTS por `Nº Orden`): `LOWER(Familia) = 'unionlaser'` y grupo distinto de «otros aparatos» (grupo NULL cuenta, como EF6). SIN el
  renting al 75 % de las comisiones: solo base imponible facturada (y albaranada si `soloFacturas` = false).
- Rareza del procedimiento que se respeta: la fila del año anterior de FAC no se crea si el vendedor ya tiene otra fila (p. ej. este año solo
  ALB; `v2.Grupo = v2.Grupo`). Esa parte de UL no tiene fila oficial y `Separar` la descarta para que siga cuadrando.
- PENDIENTE (Carlos): medir la consulta en producción y contrastar un mes real contra el oficial (sin UL + UL = oficial por vendedor).

## Pago de un efecto ya liquidado en Cajas (cobros reservados, Carlos 11/12/26)

Caso: un cliente paga (en una tienda, en Administración o con un enlace de pago) un recibo que ya está girado al banco y que sabe que va a
venir devuelto. Hasta ahora ese cobro quedaba «a cuenta» como saldo libre: el picking lo usaba para cubrir pedidos y, cuando llegaba la
devolución, nadie lo casaba con el impagado. Ahora el cobro se contabiliza como un pago normal del cliente (tipo 3, HABER) con el documento y
el efecto del recibo, SIN liquidarlo con nada, y una fila de `dbo.CobrosReservados` lo RESERVA a ese recibo hasta que llega la devolución.

- Código en `Infraestructure/Cobros/EfectosLiquidados/`, controlador `CobrosEfectosLiquidadosController` (`[Authorize]`, cerrado a los
  clientes de la tienda). La lista y el cobro: cualquier empleado autenticado (como la ventana de Cajas, que no tiene más permiso que
  entrar); las reservas (ver, liberar, liquidar a mano): Administración, Dirección e Informática (403 de usted).
- Tabla `dbo.CobrosReservados`, fuera del EDMX, con `Scripts/CobrosReservados.sql` (SIN LANZAR; idempotente, GRANT SELECT/INSERT/UPDATE a
  `[NUEVAVISION\RDS2016$]`; sin CHECK de estado ni de estrategia a propósito; índice único filtrado `UX_CobrosReservados_EfectoVivo` =
  una reserva viva por efecto). Estados: `Reservado` y `Avisado` (vivas), `Liquidado`, `LiquidadoEnParte`, `Liberado`. Sin la tabla, todos
  los endpoints contestan **503 `COBROS_RESERVADOS_SIN_TABLA`** (sin ELMAH) y lo demás sigue como hoy. Orden de publicación: da igual; el
  script antes de que Cajas ofrezca la opción.
- Estrategias (`IEstrategiaEfectoLiquidado`: `Aplica`, `GastosPrevistos`, `FechaLimiteAviso`, `Planear`), elegidas por
  `SelectorEstrategiaEfectoLiquidado` (la primera que aplica):
  - `ReciboGirado`: tipo 2, forma de pago RCB, con remesa y SIN impagado de ese documento y efecto. Gastos previstos 3,00 € (los de
    `prdContabilizarImpagadosSepa`). Fecha límite = giro (fecha de la remesa) + N días laborables (`Cobros.EfectoLiquidado.DiasAviso` en
    ParametrosUsuario «(defecto)», 10 sin fila; sábados, domingos y festivos de Algete fuera).
  - `Defecto`: cualquier otro (pagado, compensado, ya devuelto…): sin gastos ni fecha límite. Hasta el 18/12/26 el cobro se reservaba
    igual a su documento; desde NestoAPI#937 NO se reserva: queda como saldo a favor libre (ver «Solo se reserva el recibo girado» más abajo).

### Corte A1: la lista de efectos liquidados del cliente (11/12/26)

- **GET `api/Cobros/EfectosLiquidados?cliente=&meses=3`** (meses de 1 a 24; otro valor, 3). UNA consulta
  (`RepositorioEfectosLiquidadosSql.SQL_LIQUIDADOS`): ExtractoCliente tipo 1 y 2, empresas 1 y 3, `ImportePdte = 0`, importe positivo,
  fecha desde hace N meses, con la fecha de su remesa, si ya hay impagado (tipo 4, sin «Gastos Impagado …», de la fecha del efecto en
  adelante) y si tiene reserva viva. Más recientes primero.
- Cada fila (`EfectoLiquidadoDTO`): `Id` (Nº Orden), `Empresa`, `Contacto`, `Documento`, `Efecto`, `Importe`, `Fecha`, `Vencimiento`,
  `FormaPago`, `Remesa`, `FechaGiro`, `Estrategia` («ReciboGirado» | «Defecto»), `YaDevuelto`, `ReservaViva`, `GastosPrevistos` (3,00 en un
  recibo girado sin devolver, 0 en los demás) y `FechaLimiteDevolucion` (solo recibo girado: giro + N laborables).
- Tests: `EfectosLiquidadosTests` (estrategias, laborables, parámetro, meses, servicio con doble, 503, permisos, la consulta).

### Corte A2: el cobro reservado a un efecto liquidado (11/12/26)

- **POST `api/Cobros/EfectoLiquidado`** (cualquier empleado autenticado, como Cajas). Cuerpo `CobroEfectoLiquidadoDTO`: `Empresa` (opcional:
  si no viene se busca el Nº Orden en la 1 y luego en la 3), `Cliente` (si viene y no es el del efecto, 400), `Contacto` (no se usa: manda el
  del efecto), `NumOrdenEfecto`, `Importe`, `FechaCobro` (hoy si no viene), `FormaPago` (EFC/TAR/TRN o Efectivo/Tarjeta/Transferencia;
  efectivo si no viene), `CuentaCobro`, `Diario`, `Delegacion`, `FormaVenta` (opcionales), `ConceptoAdicional`, `Clave` (Guid,
  obligatoria), `Confirmar`, `Ensayo` (**true por defecto**).
- La caja, con LA MISMA regla que el cobro de la señal (`ReglasCobroSenalCaja.CajaDelUsuario`, extraída de `CobroSenalCaja` para
  compartirla): cuenta de la petición o, si no viene, `CajaDefecto` en efectivo y `CuentaBancoTarjeta` con tarjeta o transferencia; tiene
  que empezar por 57 (400 «no es de tesorería»). Diario de la petición o, si no viene, `_Caja` en Administración y Dirección y el parámetro
  `DiarioCaja` en los demás (400 si no tiene). Delegación y forma de venta de la petición, de los parámetros del usuario o, si no, las del
  efecto. «… a Reina» en los conceptos de las tiendas, como Cajas. OJO: el cobro normal de Cajas (POST api/PreContabilidades) no valida
  nada de esto en la API (lo hace la ventana); estas son las validaciones que ya tenía la API para cobrar en Cajas (la señal).
- Apuntes (`ConstructorApuntesEfectoLiquidado`): HABER al cliente, tipo 3, en la empresa del efecto, con SU documento y efecto, sin
  `Liquidado` (queda pendiente −importe); DEBE a la cuenta de cobro. Conceptos ≤ 50: «Pago recibo NV2619417/1 pdte devol. (+3,00 gtos)»
  (recibo girado) o «Pago NV2619417/1 ya liquidado (reservado)» (por defecto); el texto largo va a `CobrosReservados.Detalle`.
- Gastos = cobrado − efecto. 409 (formato de error de siempre, `details.puedeConfirmar`): `EFECTO_NO_LIQUIDADO` (tiene pendiente: cobro
  normal), `EFECTO_YA_DEVUELTO` (no confirmable: cobrar el impagado), `COBRO_YA_RESERVADO` (ya hay reserva viva; también si otra persona
  graba a la vez), `COBRO_IMPORTE_NO_CUADRA` (menos que el efecto: no confirmable; más que efecto + gastos previstos: confirmable),
  `COBRO_REPETIDO` (mismo cliente e importe en 30 minutos con otra clave; confirmable). 404 si no existe el efecto. Un cobro paga UN efecto.
- De verdad (`Ensayo = false`): `RepositorioEfectosLiquidadosSql.Registrar` en `UnidadDeTrabajo.TodoONadaAsync` con `sp_getapplock` por
  efecto, clave repetida → devuelve el cobro de antes (`YaEstaba = true`), contabiliza con el núcleo de siempre (CrearLineas +
  prdContabilizar por empresa y diario), busca el apunte de pago del asiento e inserta la reserva; postcondición: el apunte tiene pendiente
  −importe y la reserva existe.
- Respuesta `ResultadoCobroEfectoLiquidadoDTO`: `Ensayo`, `Estrategia`, `Concepto`, `Documento`, `Efecto`, `ImporteEfecto`, `ImporteGastos`,
  `Lineas[]` (Empresa, TipoCuenta, Cuenta, Contacto, Concepto, Debe, Haber, Documento, Efecto, Diario, FormaPago), `Asiento`,
  `NumOrdenCobro`, `ReservaId`, `FechaLimiteAviso`, `YaEstaba`, `Mensaje` (de usted).
- La estrategia por defecto, al grabar de verdad, deja en ELMAH «[Efecto liquidado sin estrategia]» con cliente, documento, efecto, forma
  de pago y tipo del efecto, importe, forma de cobro y usuario (para ver qué casos hay). No se «adoptan» cobros a cuenta ya hechos.
- Tests: `EfectosLiquidadosCobroTests` (apuntes que cuadran y conceptos ≤ 50, ensayo, de verdad, tarjeta y diarios de tienda y
  Administración, cuenta no de tesorería, idempotencia y clave a la vez, cada 409, ELMAH de la de por defecto).

### Corte A3: liquidar el cobro reservado cuando llega la devolución (11/12/26)

- `ServicioLiquidarCobrosReservados`: por cada reserva viva de un recibo girado (`Estrategia = ReciboGirado`) con su impagado pendiente
  (tipo 4 del mismo cliente, documento y efecto, sin «Gastos Impagado …») liquida, con `ServicioLiquidarEfectos` (el único call site de
  prdLiquidar), el cobro contra el impagado y, si queda cobro, contra los «Gastos Impagado …» de ese documento y efecto. Cada reserva en
  su propia `UnidadDeTrabajo.TodoONadaAsync`; un fallo deja esa reserva como estaba, va a ELMAH «[Cobros reservados]» y sigue con las demás.
- Estado (LA regla pura `ReglaLiquidacionReserva`): `Liquidado` si cobro, impagado y gastos quedan a 0; si sobra cobro o faltan gastos,
  `LiquidadoEnParte` (lo que queda lo resuelve Administración; el sobrante es saldo libre). Se apuntan `NumOrdenImpagado`,
  `NumOrdenGastos`, `FechaResolucion` y una línea más en `Detalle`.
- Cuándo: por Hangfire justo después de contabilizar el fichero de impagados (`RemesasService.ContabilizarImpagadosAsync` encola
  `ServicioLiquidarCobrosReservados.EjecutarJob`; sin la tabla no hace nada; encolar nunca tumba la contabilización), en el job diario de A4
  y a mano: **POST `api/Cobros/Reservados/Liquidar?ensayo=true`** (ensayo por defecto; Administración, Dirección e Informática) →
  `ResultadoLiquidarReservasDTO` { `Ensayo`, `Reservas[]` (ReservaId, Cliente, Documento, Efecto, NumOrdenCobro, NumOrdenImpagado,
  NumOrdenGastos, PendienteCobro/Impagado/Gastos después, Estado, Error), `Mensaje` }.
- Sin verificar contra la BD: que los «Gastos Impagado …» de prdContabilizarImpagadosSepa lleven el mismo Nº Documento y Efecto que el
  recibo (si no, la reserva queda `LiquidadoEnParte` con los gastos pendientes y se ve en el ensayo).
- Tests: `CobrosReservadosLiquidarTests` (exacto, sobra, faltan gastos, sin gastos, ensayo, un fallo no para las demás, permisos).

### Corte A4: aviso de la devolución que no llega, lista y liberar (11/12/26)

- Job Hangfire **`cobros-reservados`**, L-V 8:40 (hora del servidor, como los demás) y solo laborables (festivos de Algete):
  `AvisoCobrosReservadosJobsService`. Primero liquida lo ya devuelto (A3); después, LA regla `ReglaAvisoCobrosReservados.ParaAvisar`:
  reservas `ReciboGirado` todavía `Reservado` con `FechaLimiteAviso` ≤ hoy → correo a `administracion@` (tabla con reserva, cliente,
  recibo, remesa, giro, cobro, importe, asiento, límite y quién) y campana de Nesto a los del grupo Administración (tipo
  `CobrosReservados`); pasan a `Avisado` (una vez). Si el correo no sale, no se marcan y se reintenta al día siguiente. Sin la tabla, nada.
- **GET `api/Cobros/Reservados?estado=`** (uno de los cinco estados, sin distinguir mayúsculas; 400 si no existe; sin estado, todas: las
  vivas primero, como mucho 500) → `CobroReservadoDTO[]` (las columnas de la tabla).
- **POST `api/Cobros/Reservados/{id}/Liberar?ensayo=true&motivo=`** (ensayo por defecto): la reserva viva pasa a `Liberado` con quién y
  por qué en `Detalle`; el cobro sigue en el extracto y pasa a saldo libre del cliente (Administración lo devuelve o lo aplica). 404 si no
  existe, 409 `RESERVA_NO_VIVA` si ya no está viva. No toca la contabilidad.
- Las dos, solo Administración, Dirección e Informática (403 de usted).
- Tests: `CobrosReservadosAvisoTests` (qué se avisa, una vez, sin correo no se marca, festivo y sin tabla, liquida antes, cron, liberar en
  ensayo y de verdad, 409 y 404, estados, permisos).

### Corte A5: el cobro reservado no es saldo libre (picking y extracto) y dos invariantes (11/12/26)

- `LectorCobrosReservadosSaldo.Leer(db, clientes)`: las reservas VIVAS de esos clientes en UNA consulta (un parámetro por cliente: la BD no
  tiene STRING_SPLIT); sin la tabla, un conjunto vacío (rama `IF OBJECT_ID … IS NULL`), y si falla, ninguna y ELMAH «[Cobros reservados]».
- Picking (`RellenadorPrepagosService.ExtractosPendientes`): si hay saldos a favor, lee las reservas del cliente y
  `ClasificadorSaldoAFavor.Clasificar(…, cobrosReservados)` marca el apunte del cobro como reservado ENTERO a su efecto (`FacturaReservada`
  y `reservadoA` = «NV2619417/1»): no cubre pedidos ni cuenta como libre, aunque su concepto nombre un pedido. Liberada (o liquidada) la
  reserva, ya no viene y el cobro vuelve a ser libre. El apunte se reconoce por Nº Orden + documento (+ empresa y cliente si los trae).
- **GET `api/ExtractosCliente?cliente=`** (lo pendiente): campo nuevo y aditivo **`reservadoA`** (null si no) en los apuntes negativos con
  reserva viva; una lectura para los clientes del extracto (también con `incluirEquivalentes`), solo si hay algún negativo.
- Invariantes nuevas en `CatalogoInvariantes` (área Cobros, desde el 11/12/26, con `Medir`: sin la tabla dan 0 filas, no «no se pudo
  medir»): `cobro-reservado-sin-pendiente` (reserva viva cuyo apunte de cobro ya no tiene pendiente o no existe: alguien lo liquidó a mano)
  e `impagado-con-reserva-sin-liquidar` (impagado de un recibo con reserva viva, pendiente desde hace más de un día).
- **Remesas (sin cambiar aquí; cambiado el mismo día, ver «Remesas: el cobro reservado no es un negativo» más abajo)**: `SelectorEfectosCobrables.CandidatosSepa` marca `ClienteConNegativos` a todo cliente
  con algún apunte de ImportePdte < 0 en la empresa, y un cobro reservado lo es (−importe) hasta que llega el impagado. Efectos:
  (1) `CrearRemesaService` rechaza la remesa con esos clientes salvo `aceptarClientesConNegativos` («Estos clientes tienen movimientos
  negativos pendientes de revisar…»); (2) `GatingRetornoFacturas.MotivoRetencion` recibe ese mismo indicador. Es razonable que se revise a
  mano (el cliente tiene dinero nuestro reservado a un recibo), pero si molesta, el arreglo sería excluir de `clientesConNegativos` los
  apuntes con reserva viva (una lectura más con `LectorCobrosReservadosSaldo`).
- Tests: `CobrosReservadosSaldoTests` (reserva viva entera de su efecto aunque nombre un pedido, liberada libre, sin reservas como antes,
  reconocer el apunte, la consulta, las dos invariantes) y dos en `ExtractosClienteControllerTests` (reservadoA, y sin negativos ni se mira).

### Remesas: el cobro reservado no es un negativo (11/12/26)

Decisión de Carlos (11/12/26): un cobro reservado a un recibo girado es dinero apartado para la devolución que llegará, no un abono ni un
pago a cuenta que haya que revisar antes de remesar.

- `SelectorEfectosCobrables.CandidatosSepa`: la puerta de neteo (#332) lee los negativos pendientes con su Nº Orden y
  `ClientesConNegativos(empresa, negativos)` quita los que tienen reserva VIVA (`Reservado`/`Avisado`) en `dbo.CobrosReservados` de esa
  misma empresa (por cliente + Nº Orden del cobro). Un cliente cuyo único negativo es el cobro reservado ya no sale `ClienteConNegativos`;
  si además tiene otro negativo (un abono), sí.
- Lo lee EL lector de A5 (`LectorCobrosReservadosSaldo.Leer`, inyectable en el constructor), solo de los clientes que tienen algún negativo
  (sin negativos no se lee) y en tandas de 200 clientes (el lector no admite más parámetros: normalmente una sola consulta). Sin la tabla o
  si falla la lectura (el lector nunca lanza y deja ELMAH), ninguna reserva: todo como antes.
- Afecta por igual a sus dos consumidores, que leen el mismo indicador: `CrearRemesaService.ValidarSeleccion` (ya no pide
  `aceptarClientesConNegativos` por un cobro reservado) y `GatingRetornoFacturas.MotivoRetencion`.
- Tests: `SelectorEfectosCobrablesTests` (`CandidatosSepa_SoloNegativoConReservaViva_…`, `…_ReservaYOtroNegativo_…`,
  `…_ReservaDeOtraEmpresaOOtroApunte_…`, `…_SinNegativos_NoLeeLasReservas`, `…_UnaLecturaDeReservasSoloDeEsosClientes`,
  `ClientesConNegativos_MasDe200Clientes_…`, `ClientesConNegativos_LaLecturaNoDevuelveNada_ComoAntes`).

### Corte A6: el enlace de pago de un recibo ya liquidado (11/12/26)

Caso: el cliente llama a su vendedora y esta le manda un enlace de pago con tarjeta para un recibo girado que sabe que vendrá devuelto.

- **`POST api/Pagos`**: campo nuevo, opcional y aditivo **`EfectoLiquidado`** (int, el Nº Orden del recibo en ExtractoCliente). NO se
  reutiliza `ExtractoClienteId`: ese acaba en `Liquidado` del apunte (prdContabilizar intentaría liquidar un efecto sin pendiente) y la
  regla del prepago (#849), el reintento y la auditoría lo leen como «paga efectos». Se guarda en la columna nueva
  `PagosTPV.EfectoLiquidado` (fuera del EDMX, `Scripts/CobrosReservados_PagosTPV.sql`, SIN LANZAR, después de `CobrosReservados.sql`;
  `ColumnaEfectoLiquidadoPagosTPV`), y el enlace que se regenera tras un pago denegado lo hereda.
- Al crear el enlace: 400 si no lleva cliente, es un cobro de la app o lleva además `Efectos`/`ExtractoClienteId`; 503
  `COBROS_RESERVADOS_SIN_TABLA` sin la columna o sin la tabla; y lo comprueba EL núcleo de Cajas en ensayo (`CobrarConCaja` con
  `Confirmar = true`): sus 404/409 tal cual (`EFECTO_NO_LIQUIDADO`, `EFECTO_YA_DEVUELTO` —entonces el enlace es del impagado, como
  siempre—, `COBRO_YA_RESERVADO`, `COBRO_IMPORTE_NO_CUADRA` por debajo del efecto). Por encima del efecto (con gastos) se admite. Con el
  concepto vacío o genérico, la descripción pasa a ser «Pago recibo NV2619417/1»; `Documento`/`Efecto` del PagoTPV son los del recibo.
- Al cobrar (`ServicioPagos.AplicarCobroSegunDestino`, el mismo camino de la notificación y del reintento, antes del prepago #849 y del «a
  cuenta»): `CobrarEnlaceEfectoLiquidado` llama a EL núcleo (`ServicioCobroEfectoLiquidado.CobrarConCaja`, misma estrategia, reserva y
  ELMAH por defecto) con la cuenta `CuentaBancoTarjeta`, diario `_CobrosTPV`, forma TAR, usuario = quien creó el enlace y **clave =
  MD5("PagoTPV:{Id}:{NumeroOrden}")** (`ReglaEnlaceEfectoLiquidado.Clave`): la notificación y los reintentos dan la misma y devuelve lo de
  antes. Si el recibo ya se había devuelto al pagar, el núcleo (con `admitirYaDevuelto`) reserva igual, `YaDevuelto = true` y se encola
  por Hangfire la liquidación de A3 contra el impagado y sus gastos. Si el núcleo no lo admite (409 de negocio: ya no está liquidado, otra
  reserva viva…) → ELMAH «[Cobros reservados] El enlace …» y a cuenta como siempre; un fallo que no es de negocio lanza (reintento).
- Correo «Cobro NestoPago realizado», fila «Contabilizado»: `DondeContabilizadoCobro.ReservadoEfecto` → «En el extracto del cliente,
  reservado al recibo NV2619417/1 (ya liquidado; se liquidará cuando llegue su devolución)» o «…, que ya se había devuelto: se liquida con
  el impagado y sus gastos».
- Tests: `EnlaceEfectoLiquidadoTests` (núcleo con su clave y caja, sin «a cuenta»; clave determinista; ya devuelto encola; el núcleo dice
  que no → ELMAH y a cuenta; fallo técnico lanza; sin el campo como siempre; al crear: ensayo, 400, 503, 409) y
  `CobrarConCaja_AdmitiendoYaDevuelto_ElEnlace_SeReservaIgualYLoDice`.
- Para Nesto y NestoApp: en el enlace de pago, si la vendedora elige un recibo ya liquidado de `GET api/Cobros/EfectosLiquidados`, mandar
  `"EfectoLiquidado": <id>` (sin `Efectos` ni `ExtractoClienteId`) y el importe del recibo (o con los gastos).

#### Importe de más en el enlace de un recibo ya liquidado: confirmar (11/12/26)

Decisión de Carlos: hasta hoy, al crear el enlace se llamaba al núcleo con `Confirmar = true` y un importe por encima del recibo más los
gastos previstos se creaba sin preguntar. Ahora:
- **`POST api/Pagos`** con `EfectoLiquidado` y un importe > recibo + gastos previstos, **sin** confirmación → **409 `COBRO_IMPORTE_NO_CUADRA`**
  (el filtro global: `{ error: { code, message, details: { puedeConfirmar: true, importeRecibo, gastosPrevistos, importe, maximo } } }`,
  `maximo` = recibo + gastos previstos, `importe` = el pedido). No se crea nada.
- Campo nuevo aditivo en `SolicitudPagoTPV`: **`Confirmar`** (bool, por defecto false), el MISMO nombre que el núcleo de Cajas
  (`CobroEfectoLiquidadoDTO.Confirmar`). Con `"Confirmar": true` se crea. Solo actúa con `EfectoLiquidado`; en los demás enlaces no hace nada.
- Por debajo del recibo sigue siendo 409 `COBRO_IMPORTE_NO_CUADRA` con `puedeConfirmar = false` (también confirmando). Ahora lleva el mismo
  desglose.
- Cómo: `CobroEfectoLiquidadoDTO.ConfirmarImporte` (interno, `JsonIgnore`): si tiene valor decide el importe de más en lugar de `Confirmar`.
  El enlace sigue mandando `Confirmar = true` (el `COBRO_REPETIDO` no aplica al enlace: la idempotencia va por la clave del pago) y
  `ConfirmarImporte = SolicitudPagoTPV.Confirmar` al crear (`ReglaEnlaceEfectoLiquidado.Peticion(..., confirmarImporte)`); al COBRAR
  (Redsys ya lo cobró) siempre true. El POST de Cajas no cambia (no manda `ConfirmarImporte`), salvo que su 409 lleva también el desglose.
- Solo NestoPago (enlace TPV virtual); los cobros de tarjeta del fichero (Paygold) no se tocan.
- **Para Nesto**: ante 409 `COBRO_IMPORTE_NO_CUADRA` con `details.puedeConfirmar = true`, enseñar `error.message` (de usted, ya dice
  «Si es correcto, confírmelo») y el desglose; si acepta, repetir el mismo POST con `"Confirmar": true`.
- Tests: `EnlaceEfectoLiquidadoTests` (`Crear_SinConfirmar_…`, `Crear_ConConfirmar_…`, `Crear_ImporteDeMasSinConfirmar_409ConfirmableDelNucleo`)
  y `EfectosLiquidadosCobroTests` (`…El409LlevaElDesglose`, `CobrarConCaja_ConfirmarSinConfirmarImporte_…`, `…PorDebajoDelReciboSigueSinSerConfirmable`).

### Solo se reserva el recibo girado: lo demás, saldo a favor libre (NestoAPI#937, 18/12/26)

Caso real (18/12/26): una factura con forma de pago TAR (no domiciliada) se cobró el mismo día dos veces, en efectivo (contabilizado) y
con el datáfono, y el segundo cobro se metió en Cajas como «pago de un efecto ya liquidado». Nació una reserva `Defecto` VIVA PARA
SIEMPRE: no espera ninguna devolución (ni fecha límite ni aviso), el picking no usaba ese saldo y la remesa no marcaba al cliente «con
negativos», así que su siguiente recibo se giraría entero sin avisar. Hubo que liberarla a mano.

- LA regla `ReglasEfectosLiquidados.SeReserva(estrategia)`: solo `ReciboGirado` (hay una devolución que esperar y con la que liquidarlo).
  Con `Defecto` el cobro se contabiliza IGUAL (mismo asiento: HABER al cliente con el documento y el efecto, sin liquidar; DEBE a la caja)
  con el concepto «Pago NV2619500/1 ya liquidado» (sin «(reservado)») y queda como saldo a favor libre (pendiente −importe en el extracto).
- Rastro: la fila de `dbo.CobrosReservados` se crea igual, pero nace ya **`Liberado`** con `FechaResolucion` = el momento del cobro y
  `Detalle` «No se reserva: el efecto no es un recibo girado que pueda venir devuelto (pago duplicado o ya liquidado por otro lado)…».
  Elegido frente a no crear fila porque: no hay CHECK de estado (el script lo dejó abierto a propósito), el índice único filtrado solo mira
  las vivas, y la fila mantiene la idempotencia por `Clave` (la misma clave devuelve el cobro de antes) y la protección contra el segundo
  cobro. El INSERT lleva ahora `FechaResolucion` (columna que ya existía; null en las reservas de verdad). Sin script nuevo.
- Lecturas que no cambian y por qué no dan falsos positivos: picking y extracto (`LectorCobrosReservadosSaldo`), remesas
  (`SelectorEfectosCobrables.ClientesConNegativos`), las invariantes `cobro-reservado-sin-pendiente` e `impagado-con-reserva-sin-liquidar`,
  la liquidación de A3 y el aviso de A4 leen SOLO reservas vivas (`Reservado`/`Avisado`; A3 y A4 además solo `ReciboGirado`): una fila
  nacida `Liberado` no la ve ninguna, y el cobro es un negativo libre como cualquier pago a cuenta (el picking lo usa; la remesa marca al
  cliente «con negativos», que es justo lo que se quería: revisar antes de girarle otro recibo). «Liberar» de una fila así: 409
  `RESERVA_NO_VIVA`, como cualquier liberada. ELMAH «[Efecto liquidado sin estrategia]» sigue saliendo con `Defecto`.
- Que no se meta dos veces (sin reserva viva, `COBRO_YA_RESERVADO` ya no lo frena): sin `Confirmar`, si el efecto ya tiene alguna fila en
  `dbo.CobrosReservados` (cualquier estado, otra clave) → **409 `COBRO_REPETIDO` confirmable** «El NV…/1 ya se pagó como efecto
  liquidado el dd/MM/yyyy a las HH:mm (X €, asiento N). Si es otro cobro distinto, confírmelo.» También en el ensayo y también con un
  recibo girado cuya reserva se liberó. Lectura nueva `RepositorioEfectosLiquidadosSql.SQL_DEL_EFECTO` (solo en el cobro, sin
  `Confirmar`). Los demás 409 no cambian. Lo de los 30 minutos (mismo cliente e importe) sigue igual.
- Respuesta de `POST api/Cobros/EfectoLiquidado` (ensayo y real), campos ADITIVOS: **`Reservado`** (bool) y **`TextoReserva`** (de usted):
  «El NV…/1 no es un recibo domiciliado que pueda venir devuelto: el cobro queda como saldo a favor del cliente, libre para descontar de
  otros efectos o pedidos.» / «El NV…/1 es un recibo domiciliado ya girado al banco que puede venir devuelto: el cobro queda reservado a ese
  recibo hasta que llegue su devolución, y entonces se liquidan uno con otro.» `Mensaje` lo lleva dentro («Ensayo: se cobrarían X € del
  NV…/1. {texto} No se ha grabado nada.» / «Cobrados X € del NV…/1 (asiento N). {texto}»). Con `Reservado = false`, `ReservaId` es la fila
  de rastro (ya liberada). La clave repetida (`YaEstaba`) también dice `Reservado` según la estrategia.
- Enlace de pago (A6), por EL mismo núcleo: si el núcleo dice `Reservado = false`, el correo interno dice «En el extracto del cliente,
  como saldo a favor libre (pagaba el NV…/1, que ya estaba liquidado y no es un recibo que pueda venir devuelto: no se reserva)»
  (`DondeContabilizadoCobro.SaldoAFavorEfectoLiquidado`, valor nuevo al final del enum) y no se encola la liquidación.
- Arreglado de paso (A6): el recibo girado que ya se había devuelto cuando se cobra el enlace caía en `Defecto` (`ReciboGirado.Aplica` exige
  «sin devolver») y A3 solo liquida `ReciboGirado`: su reserva no se liquidaba nunca. Ahora `SelectorEstrategiaEfectoLiquidado.ElegirParaCobrar`
  (solo con `admitirYaDevuelto`, es decir, el cobro del enlace) lo trata como `ReciboGirado`: se reserva, concepto «Pago recibo NV…/1
  devuelto», y A3 lo liquida enseguida con el impagado y sus gastos (fecha límite la de siempre, ya pasada: si la liquidación no sale, el
  job de las 8:40 avisa). La lista (A1) sigue enseñando `Defecto` en los ya devueltos y Cajas sigue con 409 `EFECTO_YA_DEVUELTO`.
- Las reservas `Defecto` vivas que haya de antes NO se tocan (se liberan a mano en Cajas › «Cobros reservados», como el caso del 18/12).
- Nesto (Cajas): la confirmación del ensayo empieza por `TextoReserva` y el aviso final dice «Creado el asiento N. {texto}» cuando no se
  reserva; con una API anterior (sin los campos), como antes.
- Tests: `EfectosLiquidadosCobroTests` (`SeReserva_SoloElReciboGirado`, `Cobrar_ReciboGirado_SeReservaYLoDice`,
  `Cobrar_FacturaTarYaPagadaEnEfectivo_CobroConTarjeta_SaldoLibreSinReservaViva_MismoAsiento`, `Cobrar_DefectoDosVeces_…`,
  `Cobrar_ReciboGiradoConUnaReservaYaLiberada_TambienPregunta`, `Cobrar_MismaClaveDeUnCobroNoReservado_…`, SQL y `ElegirParaCobrar_…`;
  `CobrarConCaja_AdmitiendoYaDevuelto_…` ahora comprueba `ReciboGirado`), `EnlaceEfectoLiquidadoTests`
  (`Cobro_EfectoQueNoEsReciboGirado_SaldoAFavorLibre_…`) y en Nesto `CajasEfectoLiquidadoTests` (pregunta y aviso, API anterior, JSON).

### El céntimo del prepago y el extracto de la tienda siempre a cero (novedad 1659, 11/12/26)

El 31517 (`Constantes.ClientesEspeciales.TIENDA_ONLINE`) es el cliente de las facturas simplificadas de la tienda: todo al contado, nunca
debe nada ni tiene nada a favor. Desde el 19/11/26 acumulaba 34 apuntes de ±0,01 €. Causa: desde #860 (13/11/26) `prdCrearFacturaVta`
contabiliza el cobro del prepago en un asiento aparte POR SU IMPORTE y lo liquida contra el efecto; si la factura (redondeo línea a línea)
sale un céntimo distinta de lo cobrado en la tienda, queda +0,01 en el efecto (NV2619913: efecto 37,95, prepago −37,94) o −0,01 en el pago
(NV2619916: efecto 47,31, prepago −47,32). Antes de #860 el prepago iba en el asiento de la factura y no quedaban restos. Pasa igual con
clientes con ficha propia que compran en la tienda.

- **Al facturar, en C# y no en el procedimiento** (decisión con el código delante): tras `EXEC prdCrearFacturaVta` (su único call site,
  `ServicioFacturas.CrearFactura`), `ServicioRegularizacionCentimos.RegularizarCentimoPrepago`. Por qué no dentro del SP: allí la
  regularización iría en la transacción de la factura, y un `prdContabilizar` que falla hace ROLLBACK de todo (se llevaría la factura): el
  requisito era que nunca impida facturar. En C#, va después, en un contexto aparte, y si falla la factura queda como hoy. No hay script de
  SQL: el procedimiento no cambia (el cuerpo de producción volcado el 11/12/26 coincide en el tramo de prepagos con
  `Scripts/Issue860_Prepagos_AsientoAparte.sql`).
- LA regla pura `ReglaCentimoPrepagoFactura.QueRegularizar`: con prepagos facturados en esa factura (`Prepagos.Factura`), total de los
  efectos (tipo 2, en positivo) − prepagos = ±0,01 (distinto de 0; tope `MAXIMA` = 0,01, no la tolerancia de 0,05 de #824; desde #928, hasta 0,10 con prepagos de la tienda online, ver abajo) y, de los
  efectos y pagos (tipo 3) del documento, UNO solo con pendiente y justo esa diferencia. Si no, nada (más de un céntimo, pagada en parte,
  abono, dos apuntes con pendiente…).
- Cómo (EL núcleo de los redondeos, `RegularizacionRedondeoExtracto.Lineas`, el mismo de #824 y de «Pasar el curso a cupón», que ahora lo
  usa también: `EfectoPendienteCursoACupon` hereda de `ApunteRedondeo`): línea del cliente tipo 3 que LIQUIDA el apunte (`Liquidado` = su
  Nº Orden) y la de regularización al lado contrario: Debe de **65900004** si le faltaba el céntimo (efecto), Haber de **75900004** si lo
  tenía a favor (pago). Concepto «Redondeo prepago NV2619913». Diario **`_FRAVTA`** (no `_CobrosTPV`): así `prdDeshacerFacturaVta` (su
  tramo de #860: asientos con un pago tipo 3 del documento y Contabilidad del diario `_FRAVTA`) lo deshace junto con el cobro del prepago.
- Escritura: `RepositorioRegularizacionCentimosSql.Regularizar` en `UnidadDeTrabajo.TodoONadaAsync` con `sp_getapplock`
  («Centimos:{empresa}:{cliente}»), vuelve a leer los pendientes (solo los que siguen igual), `CrearLineasYContabilizarDiario(lineas, db)`,
  rastro en Modificaciones (Tabla `ExtractoClienteCentimoPrepago`, Anterior = los apuntes en JSON, Nuevo = asiento, diario, neto y
  cuentas); postcondición: todos a 0. NUNCA lanza: si no aplica no hace nada; si el contexto de la facturación o el ambiente tienen una
  transacción abierta, no lo toca y lo deja en ELMAH; si falla, ELMAH «[Céntimo del extracto] …» y la factura sigue como hoy.
- **Limpieza de lo que ya hay: POST `api/ExtractosCliente/RegularizarCentimos`** (Administración, Dirección e Informática; 403 de usted).
  Cuerpo `{ Empresa, Cliente, Ensayo }` (**Ensayo = true por defecto**). Cada apunte del cliente con pendiente de ±0,01 € (tope FIJO por
  apunte, en valor absoluto; los de más no se tocan), los positivos y los negativos, con SU contrapartida (no se compensan entre sí: es la
  forma del núcleo), todos en UN asiento del diario `_CobrosTPV` (el de #824), concepto «Redondeo céntimo NV…», todo o nada, mismo
  bloqueo, rastro en Modificaciones (Tabla `ExtractoClienteCentimos`). Idempotente: lo regularizado ya no tiene pendiente (repetirlo dice
  que no hay nada). Como mucho 500 de una vez (`QuedanMas`). Respuesta `ResultadoRegularizarCentimosDTO` { `Ensayo`, `Empresa`, `Cliente`,
  `Apuntes[]` (Empresa, NumOrden, TipoApunte, Documento, Efecto, Fecha, Concepto, ImportePendiente, CuentaRegularizacion), `Neto` (suma de
  los pendientes: positivo = gasto, negativo = ingreso), `Asiento`, `QuedanMas`, `Mensaje` }. 409 si otra persona lo está haciendo a la
  vez; 500 de usted (y ELMAH) si falla, sin cambiar nada.
- Invariante `extracto-tienda-con-pendiente` (Cobros, desde el 13/11/26) en `CatalogoInvariantes`: apuntes del 31517 con pendiente y
  modificados hace más de un día (ver docs/claude/plataforma-avisos.md).
- Constantes de clientes genéricos que ya había en `Constantes.ClientesEspeciales`: `EL_EDEN` 15191, `TIENDA_ONLINE` 31517, `AMAZON`
  32624, `PUBLICO_FINAL` 10458, `MATERIALES_CURSOS` 31794, `PEDIDO_TIENDA` 9500 (las de factura simplificada, `EsClienteFacturaSimplificada`).
- Tests: `RegularizacionCentimosTests` (los dos casos reales, fuera del céntimo, dos pendientes, abono, líneas y cuentas, el núcleo de
  CursoACupon, servicio con transacción abierta y con fallo, limpieza en ensayo y de verdad, más de un céntimo, idempotencia, más de 500,
  permisos del endpoint, la llamada tras el procedimiento y la invariante).
- Sin verificar contra la BD: que `prdContabilizar` acepte 65900004 sin centro de coste en `_FRAVTA` (en `_CobrosTPV` ya lo hacen #824 y el
  curso a cupón) y la forma real de los apuntes del 31517 que se van a limpiar (hacer primero el ensayo).

### Hasta 0,10 € de redondeo en las facturas de la tienda online (NestoAPI#928, 17/12/26)

PrestaShop (`round_type 1`) redondea el precio CON IVA de cada unidad; Nesto calcula el IVA sobre la base de la línea. La base cuadra, pero
el total puede diferir varios céntimos, más cuantas más unidades (tienda de pruebas: 30 unidades a 4,40 € y un cheque de 50 €, cobrado
99,15 € y facturado 99,22 €). Desde octubre, 38 facturas de la tienda con 2 céntimos o más (la mayor, 7) se quedaban pendientes.

- **Tolerancia** (`ReglaCentimoPrepagoFactura.Tolerancia`, pura): `min(0,10, max(0,01, 0,005 × unidades))`, redondeada HACIA ABAJO al
  céntimo (3 unidades = 0,015 → 0,01; 5 → 0,02; 20 o más → 0,10). Constantes `MAXIMA` (0,01, la de siempre y el mínimo),
  `TOLERANCIA_POR_UNIDAD` (0,005) y `TOLERANCIA_MAXIMA_TIENDA` (0,10). `QueRegularizar(apuntes, prepagos, tolerancia)` nunca pasa de 0,10
  aunque se le pida más.
- **Unidades**: suma de |Cantidad| de las líneas de PRODUCTO (`LinPedidoVta.TipoLinea` = `TiposLineaVenta.PRODUCTO`) de la factura
  (`[Nº Factura]`) con `Total` distinto de cero (un regalo a 0 no redondea nada).
- **Solo si TODOS los prepagos de la factura son de la tienda online** (`ReglaCentimoPrepagoFactura.EsPrepagoTiendaOnline`, la única
  función que lo reconoce): `Prepagos.Origen` = `CANAL_EXTERNO` (`OrigenesPrepago`) **y** `ConceptoAdicional` que empieza por «Tienda
  Online» (`PREFIJO_CONCEPTO_TIENDA`; lo pone Nesto en `TiendaPrestashop.ConceptoPrepago`: «Tienda Online PayPal», «Tienda Online Card via
  Stripe», «Tienda Online Eva Visnú …»). El origen solo no basta: Amazon también lleva `CANAL_EXTERNO` (medido en producción el 17/12/26);
  su concepto empieza por «Amazon.». Enlace de pago, transferencia, Amazon, mezcla u Origen nulo: el 0,01 de siempre.
- **Sin consultas de más**: la lectura nueva (`IRepositorioRegularizacionCentimos.DatosToleranciaFactura`, `SQL_DATOS_TOLERANCIA`: una fila
  por prepago con origen y concepto, y las unidades en cada fila por un `CROSS JOIN`) solo se lanza si la diferencia pasa de 0,01 y no de
  0,10 (`NecesitaDatosTienda`). Con el céntimo de siempre no se lee nada nuevo. Si la lectura falla, ELMAH «[Céntimo del extracto] … se
  sigue con la tolerancia de un céntimo» y la factura sigue como hoy: nunca lanza ni se pierde el céntimo.
- **Lo demás no cambia**: un solo apunte pendiente y exactamente igual a la diferencia, mismo asiento (65900004 a cobrar / 75900004 a
  favor, diario `_FRAVTA`), mismo concepto «Redondeo prepago NV…» y mismo rastro (`ExtractoClienteCentimoPrepago`), nunca impide facturar.
  Una diferencia mayor sigue a la vista en el extracto.
- **La limpieza `POST api/ExtractosCliente/RegularizarCentimos` NO cambia** (`ReglaCentimosExtracto.TOPE` = 0,01): trabaja apunte a
  apunte del extracto y no sabe de unidades ni de prepagos. Lo que ya quedó pendiente de más de un céntimo antes de #928 se mira a mano.
- Tests: `RegularizacionCentimosTests` (`Tienda_*`: tolerancia por unidades, orígenes, 1/7/10 céntimos sí, 11 y 7 con 5 unidades no,
  Amazon/enlace/mezcla/Origen nulo no, los dos sentidos, fallo de la lectura) y `RegularizacionCentimosLocalDbTests` (la consulta contra
  LocalDB con tablas del SSDL: regalos a 0, cuentas contables, texto, otra empresa y abonos en valor absoluto).

## Ningún cobro en una ficha de cliente anulada (Carlos 28/12/26)
- **Caso**: en Cajas se tecleó mal el número y un cobro con tarjeta a cuenta quedó como saldo a favor de una ficha anulada y sin nombre.
- **Decisión de Carlos**: a un anulado no se le apunta NINGÚN cobro, liquide o no una deuda. Un cliente con deuda no se puede anular
  (`GuardiaAnulacionCliente`); si está anulado y debe algo, primero se recupera la ficha, se cobra y se vuelve a anular.
- **`POST api/PreContabilidades`** (contabilice o no): `ReglaCobroClienteAnulado` en `GestorContabilidad`, antes de escribir. Línea de cobro =
  `TipoCuenta` cliente, `TipoApunte` de pago y `Haber > Debe`. Si la ficha de ESE cliente y contacto tiene `Estado < 0` → 400 «El cliente N,
  contacto C (NOMBRE), está anulado: no se le puede apuntar un cobro…» y se rechaza el lote entero. Las devoluciones (al debe), facturas,
  proveedores y cuentas no se miran. Manda la ficha de la empresa 1 (la de la espejo es una copia); si no está, la de la línea; sin ficha,
  como antes. Una consulta (`LeerEstadoFichasCliente`), y solo si hay algún cobro de cliente.
- Va por contacto: una deuda que está en un contacto anulado de un cliente vivo también pide recuperar ese contacto.
- NO pasan por aquí los demás caminos que apuntan cobros con `CrearLineas…` (reparto propio, reembolsos, enlaces de pago, señal de un evento,
  efecto ya liquidado, prepago al extracto, remesas): sin cambiar hasta que Carlos decida.
- Nesto: `SelectorCliente.PermitirClientesNulos="False"` en Cobros de Cajas y la misma guarda en `CajasViewModel`.
- Tests: `CobroClienteAnuladoTests`.

## La deuda del cliente: solo empresas 1 y 3, y la 3 cuenta como la 1 (Carlos 11/12/26)

Regla: la deuda de un cliente (lo que debe, lo vencido, los impagados, lo que tiene a favor) se mira SOLO en las empresas 1 y 3 (la espejo),
y lo de la 3 cuenta igual que lo de la 1. Lo de cualquier otra empresa (la 4, por ejemplo) NO es deuda del cliente para estas decisiones.
UNA regla, `Infraestructure/ExtractosCliente/EmpresasDeLaDeuda.cs`:

- `Todas` = { `EMPRESA_POR_DEFECTO`, `EMPRESA_ESPEJO_POR_DEFECTO` } (para `Contains` en LINQ, se traduce a `IN`).
- `SQL_LISTA` = «'1', '3'» (construida con las constantes; para el SQL a mano: `e.Empresa IN (" + SQL_LISTA + ")`).
- `Cuenta(empresa)` (con Trim): true para la 1 y la 3.
- `QueCuentan(empresa)`: para un sitio que hasta ahora miraba SOLO la empresa del pedido o del job: si es la 1 o la 3 (o vacía) → {1, 3};
  si es otra → solo esa (una empresa que no es la 1 ni la 3 sigue mirando lo suyo, como antes).
- Ojo en los tests con fake DbSets: comparan cadenas tal cual, «1  » (con relleno) no casa con «1» en memoria aunque SQL Server sí lo
  haría; los datos de prueba de estos caminos van sin relleno.

| Sitio | Antes | Ahora |
| --- | --- | --- |
| `PlazosPagoController` (impagados, «tuvo impagados», recibos y antigüedad suficientes, `ObtenerInfoDeuda`, cartera vencida) | Todas las empresas | 1 y 3 (`Todas`). Se llama en cada pedido: sin consulta nueva, solo un `IN` más en las mismas. |
| `ExtractosClienteController.GetExtractosCliente(cliente)` (cartera pendiente) y `DeudaVencida`/`SaldoAFavor` | Todas (la cartera) | 1 y 3. El extracto por tipo y fechas con `filtrarPorEmpresa` NO se toca. |
| `CobroDeudaReparto.LeerEmpresaUltimaPendiente` (reparto propio) | Todas | 1 y 3 |
| `EmpresaDelCobroReparto` (envío y a cuenta) y `ReembolsoDesfasadoRepartoPropio` (regla pura y detector) | Todas | 1 y 3; a cuenta, si la última pendiente no es 1/3, la 1 |
| `ServicioRapports` nivel de riesgo de pagos (extraído a `ServicioRapports.NivelRiesgoPagos`, interno y probado) | Todas | 1 y 3, las mismas consultas |
| Avisos de facturas vencidas (`SelectorAvisosFacturasVencidas`: clientes con negativos y `ApuntesNegativos`) | Solo la empresa del job | `QueCuentan(empresa)`: un negativo o abono en la 3 hace que no se le reclame. Los efectos que se reclaman siguen siendo solo los de la empresa del job. |
| Riesgo de abandono (`RepositorioRiesgoAbandonoSql.SQL_CARTERA`, sección 6) | `e.Empresa = '1'` | `IN (SQL_LISTA)`. Es un calculador por reglas, no un modelo entrenado. |
| Encuestas (`LectorEncuestasSql.SQL_IMPAGOS`) | `= @empresa` | `IN (SQL_LISTA)` (el parámetro se sigue pasando, sin uso) |
| Anomalías del pedido (`RepositorioAnomaliasPedidoSql.SQL_DEUDA`) | `= @empresa` | `IN (SQL_LISTA)` |
| `GuardiaAnulacionCliente` (anular un cliente) | Solo la empresa de la ficha | `QueCuentan`; el mensaje dice cuánto en cada empresa: «… 100,00 € en la empresa 1 (2 apuntes) y 25,50 € en la empresa 3 (1 apunte): hay que liquidarlos antes de anular al cliente.» |
| Enlaces de pago de un pedido (`LectorEnlacesPagoPedido.PedidosPagados`) | Apuntes de la empresa del pedido | `QueCuentan`; las líneas siguen en la empresa del pedido |
| `ServicioPedidosVenta.PendienteEfectivoDeFacturas` (extraído a un estático interno probado) | La empresa del pedido | `QueCuentan` |
| Picking (`RellenadorPrepagosService`) e invariante `extracto-tienda` | Ya era 1 y 3 | Usan la regla (mismo comportamiento) |

Avisos de facturas vencidas, qué había y qué se ha hecho: el job YA saltaba a los clientes con negativos en la empresa del job
(`MOTIVO_CLIENTE_CON_NEGATIVOS`) y los ponía en una tabla para Administración en el resumen (en sombra y en activo). Ahora cuentan también
los negativos de la 3 (y no los de la 4); la tabla del resumen lleva una columna «Empresa» al final (`ApunteNegativoClienteDTO.Empresa`,
aditivo). No hace falta correo nuevo: Administración ya se entera por ese resumen.

Lo que NO se ha tocado, y por qué:

- `RepositorioModeloImpagos` (variables del modelo de impagados #896): cambiarlas cambia el modelo; pendiente de decidir al reentrenarlo.
- `ServicioPagos.LeerEfectosPendientesFacturaPedido`: el cobro se contabiliza en la empresa del pago y liquida efectos con líneas en esa
  misma empresa (`ConstruirLineasCobro`); con la 3 liquidaría entre empresas. Hoy, si el efecto está en la otra, el cobro va a cuenta (seguro).
- `GestorClientes` (~1106, extracto con otro CCC): el CCC es de la ficha de cada empresa; es una operación de esa empresa.
- Club (`RepositorioClubSql`): ya usa la empresa y la espejo. Remesas (`SelectorEfectosCobrables`): se gira por empresa.
- Tests: en cada sitio, uno con un apunte en la 4 que NO cuenta y otro en la 3 que SÍ (`EmpresasDeLaDeudaTests`, `PlazosPagoControllerTests`,
  `ExtractosClienteControllerTests`, `SelectorAvisosFacturasVencidasTests`, `GuardiaAnulacionClienteTests`).

## El recibo que la remesa retiene por la entrega no es deuda vencida (pedido 934358, 30/12/26)

Caso: pedido 934358 (cliente 224), «Solo se permiten formas de pago al contado» por el recibo de la NV2620720 (171,94 €) vencido. La remesa no lo
giraba: «Retenido: el pedido tiene envíos de agencia sin confirmar la entrega (#172)». Carlos (30/12/26): «No es culpa del cliente, no lo hemos
girado nosotros. Ese recibo no tiene que contar como deuda vencida en ningún lado.» Sigue siendo dinero pendiente: no desaparece de las listas.

UNA regla, `Infraestructure/ExtractosCliente/ReciboRetenidoPorEntrega.cs`:

- `ReglaReciboRetenidoPorEntrega` (pura): no cuenta si es un recibo bancario (RCB) con número de factura, a deber, que no es un impagado, y el
  gating de la remesa lo retiene con un estado que se puede forzar (`GatingEntregaFacturas.EsForzable`: sin confirmar o incidentado). El envío
  DEVUELTO, la transferencia y el impagado siguen contando, y un saldo a favor no se toca.
- Segundo motivo (Carlos 30/12/26): el recibo que la remesa retiene por el RETORNO pendiente del pedido (`GatingRetornoFacturas`, #550) tampoco
  cuenta, mientras la remesa lo retenga: hasta que el cliente tenga la rectificativa (un negativo que no sea un cobro reservado), hasta N
  laborables después de recibir el retorno o hasta el tope tras el vencimiento (`RemesaRetornoDiasLaborables` y `RemesaRetornoDiasTope`, 3 y 15).
  La entrega manda: con el envío DEVUELTO cuenta aunque haya retorno. El nombre de las clases («PorEntrega») se queda corto; no se renombran.
- En memoria, `RecibosRetenidosPorEntrega(db).SinRetenidos(vencidos)` o `.Retenidos(…)`: usa `GatingEntregaFacturas` y
  `GatingRetornoFacturas`, una lectura de cada uno por empresa y solo si hay algún recibo que mirar; los negativos, solo si hay algún retorno. Se le pasan los efectos YA vencidos: cada sitio conserva su criterio de vencimiento.
- En una consulta a mano, `SqlReciboRetenidoPorEntrega`: `FROM ExtractoCliente e" + Apply("e", "e.FechaVto < @hoy")`, la condición `CUENTA` donde se
  suma lo vencido y `Parametros(condiciones, hoy)` (agencias con seguimiento, `SeguimientoEnviosJobsService.FECHA_CORTE`, las dos
  fechas límite del retorno y los cobros reservados vivos). Va con `OUTER APPLY` porque
  SQL Server no admite una subconsulta dentro de un `SUM`.
- `CondicionesRetencionRemesa`: las agencias con seguimiento, los días del retorno y los cobros reservados vivos, recordados 10 minutos.
- Si algo no se puede leer, ELMAH («[Recibos retenidos por la entrega]») y el recibo cuenta como antes: un fallo nunca regala plazos.
- Si cambia alguno de los dos gatings de la remesa hay que cambiar el SQL: `ReciboRetenidoPorEntregaLocalDbTests` compara las dos formas sobre los mismos datos.

| Sitio | Qué mira | Qué se ha hecho |
| --- | --- | --- |
| `PlazosPagoController.CarteraVencida` (plazos, formas de pago, condiciones, info de deuda, pedidos de la app) | Vencida | Cambiado, en memoria |
| `GET api/ExtractosCliente/DeudaVencida` | Vencida | Cambiado, en memoria |
| `GET api/ExtractosCliente?cliente=` | Lista de lo pendiente | No se quita nada; `retenidoPorEntrega` (aditivo) = «Retenido por la entrega del envío: no se ha girado todavía.» o «Retenido por el retorno pendiente del pedido: no se ha girado todavía.» |
| Picking (`RellenadorPrepagosService.SQL_PENDIENTES`, `PedidoPicking.EsDeudaVencidaQueCuenta`) | Vencida | Cambiado; la misma consulta por pedido, ahora a mano, dice si está retenido, y el motivo de la retención lo nombra |
| Riesgo de pagos de Rapports (`ServicioRapports.QuitarVencidaSiSoloEsReciboRetenido`) | Vencida | Cambiado: queda «tiene deuda no vencida»; una lectura para toda la lista |
| Anomalías del pedido (`SQL_DEUDA`: `DeudaVencida`, `DiasVencidoMasAntiguo`) | Vencida | Cambiado en la consulta; `DeudaTotal` igual |
| Riesgo de abandono (`SQL_IMPAGOS_Y_VENCIDO`: `ImporteVencido`) | Vencida (solo se guarda, no decide) | Cambiado en la consulta; `ImportePendiente` igual |
| Avisos de facturas vencidas | Vencida | Sin cambios: solo reclama transferencias y ya usaba el mismo gating |
| Encuestas, pedido perfecto y club | Solo impagados | Sin cambios |
| Anular un cliente, anulación pendiente, `PendienteEfectivoDeFacturas`, `PedidosPagados`, saldo a favor | Si debe algo | Sin cambios |
| Reparto propio (`CobroDeudaReparto`, `EmpresaDelCobroReparto`, notas de cobro), reembolsos, enlaces de pago, efectos liquidados, liquidar y desliquidar | Qué liquida un cobro | Sin cambios |
| Remesas, modelo de impagados, domiciliaciones, invariantes, Diario, CCC, extracto de proveedores | Circuito de cobro o contabilidad | Sin cambios |

- El recibo que no se gira porque la ficha no tiene CCC sigue contando (Carlos 30/12/26).
- NestoApp pinta lo vencido del extracto con la fecha, por su cuenta: tiene que mirar `retenidoPorEntrega` (NestoApp#325).
- Consultas SIN MEDIR: `RellenadorPrepagosService.SQL_PENDIENTES`, `RepositorioAnomaliasPedidoSql.SQL_DEUDA`,
  `RepositorioRiesgoAbandonoSql.SQL_IMPAGOS_Y_VENCIDO`, la lectura de vencidos de `QuitarVencidaSiSoloEsReciboRetenido` y
  `PeorEstadoSinEntregarPorFactura` y `RetornosPorFactura` en el uso interactivo, y la de los negativos de `RecibosRetenidosPorEntrega`: en la medición nocturna, «ab», «af», «aj», «ai», «ag» y «ah».
- Tests: `ReciboRetenidoPorEntregaTests`, `ReciboRetenidoPorEntregaLocalDbTests` y `PlazosPagoControllerTests`.

## Comisiones: abono de un renting y cuotas de curso sin grupo (14/12/26)

Salió al cuadrar el estudio de comisiones (dic-25 a nov-26) con la venta facturada, vendedor a vendedor. Solo hacia delante: Carlos
decidió no regularizar nada de lo pasado.

- **Renting** (`EtiquetaUnionLaser`): las facturas de `RentingFacturas` comisionan el 75 % del precio de tarifa de cada línea, no la
  base. No miraba el signo y un abono sumaba (DV: Hidra 7 en NV2602585, abonada en NV2603660, refacturada en NV2603951: tres veces).
  Regla pura `VentaRentingDeLaLinea(precioTarifa, cantidad)`: cantidad negativa resta; la cantidad solo da el signo. Las líneas
  regaladas a 0 € dentro de un renting siguen comisionando sobre su tarifa (sin decidir).
- **Cuotas de curso** (cuenta 70500001): la vista `vstLinPedidoVtaComisiones` hace INNER JOIN con `GruposProducto`, así que una línea
  sin grupo no existe para las comisiones. `prdCrearFacturaVta` ponía la familia «Cursos» (10/04/26) solo si ya traía el grupo CUR.
  `Scripts/Comisiones_CuotasCursoSinGrupo_prdCrearFacturaVta.sql` (lanzado el 14/12/26): sin grupo y con vendedor distinto de NV →
  CUR / Cursos. Las de vendedor NV (cursos subvencionados) no se tocan.
- Lo demás del descuadre es por diseño: renting al 75 % de tarifa, familias que no comisionan (EstadoFamilia ≠ 0), y portes y
  comisiones de reembolso (sin grupo).

## El resto al contado de un pedido «Por entregas» con plazos partidos (Carlos 15/12/26)

**Problema.** Un cliente con plazos PARTIDOS en la ficha (más de un plazo; CondPagoClientes con ImporteMínimo, p. ej. el 2858: 3/30
desde 301 €) puede llevar un pedido «Por entregas». Pedido de 1.000 € a 3/30: se facturan 990 € y quedan 10 €, que hasta ahora se
facturaban también a 30/60/90 porque nadie vuelve a mirar el mínimo de la ficha.

**Decisión de Carlos:** «El resto al contado, pero avisando antes al usuario y que lo acepte explícitamente.»

**Interruptor:** `Facturacion.RestoAlContado` en ParametrosUsuario, empresa 1, «(defecto)»; «1» = encendido, sin fila = APAGADO (caché
de 1 minuto). **Tabla:** `dbo.PedidosVentaRestoAlContado` (Empresa, Pedido, PlazosPago, ImporteMinimo, Usuario, Fecha; una por pedido,
la última manda), fuera del EDMX, con `Scripts/RestoAlContado_PedidosVentaRestoAlContado.sql` (SIN LANZAR; el interruptor va comentado
al final). Sin tabla o apagado: ni se pregunta ni se factura nada al contado, todo como antes.

**Al guardar (PUT y POST de api/PedidosVenta).** Si el guardado deja el pedido «Por entregas» (modo EFECTIVO, el que deja
ReglaPlazosModoFacturacion) con plazos partidos que la ficha del contacto de cobro admite desde un importe > 0, y eso es NUEVO (antes no
estaba «Por entregas» con esos mismos plazos; al crear siempre es nuevo; nota de entrega y pedido sin IVA no):
- `AvisaRestoAlContado = true` y sin `AceptaRestoAlContado` → **409 `RESTO_AL_CONTADO_SIN_ACEPTAR`** sin guardar nada (en el PUT antes de
  tocar nada; en el POST antes de reservar el número), con `error.details.plazosPago`, `error.details.importeMinimo` y
  `error.details.puedeConfirmar = true`, y el mensaje «El pedido N va «Por entregas» con los plazos 3/30, que la ficha del cliente solo
  admite a partir de 301,00 €. Si, después de la primera factura, lo que le quede por facturar al pedido no llega a 301,00 €, ese resto
  se facturará al contado (con la misma forma de pago) y no a 3/30. ¿Lo acepta?». Se reenvía con `AceptaRestoAlContado = true`.
- `AceptaRestoAlContado = true` → se guarda el pedido y, después, la aceptación con usuario y fecha (aviso `RestoAlContadoAceptado`; si
  no se puede escribir, aviso `RestoAlContadoNoGuardado` y ELMAH, el pedido sí se guarda).
- Clientes que no mandan nada (NestoApp, versiones viejas de Nesto): se guarda como siempre, SIN aceptación, con el aviso
  `RestoAlContadoSinAceptar` (Datos PlazosPago e ImporteMinimo) en los avisos del PUT y en `AvisosGrabacion` del POST.
- Pedidos que ya estaban así antes del encendido no se preguntan: se facturan como hoy.

**Al facturar: el ÚNICO punto es `ServicioFacturas.CrearFactura`** (el único call site de prdCrearFacturaVta; por él pasan Crear
factura, rutas, fin de mes, P.O., «Facturar lo servido», copias, Amazon, cursos). `ReglaRestoAlContado.DecidirAlFacturar` (pura) decide
AL CONTADO solo si: hay aceptación para LOS MISMOS plazos del pedido, el modo efectivo es «Por entregas», la factura es positiva, el pedido
YA tiene algo facturado (no es la primera factura) y lo que le queda (lo que se factura ahora + lo pendiente) no llega al mínimo
aceptado. Entonces, por SQL directo y solo alrededor del procedimiento, la cabecera pasa a `CONTADO` conservando MantenerJunto y
ModoFacturacion (los disparadores de los plazos los tocarían) y en un `finally` recupera sus plazos (también si el procedimiento falla).
El pedido conserva sus plazos; la factura sale al contado con la MISMA forma de pago (RCB → un recibo; no hay contra reembolso: el
reembolso no depende de los plazos). El plazo legal de 60 días se mira con los plazos con los que sale la factura.
Respuesta: `CrearFacturaResponseDTO.RestoAlContado` (aditivo: Pedido, PlazosPedido, PlazosFactura, ImporteMinimo, ImporteQueQuedaba,
AceptadoPor, AceptadoEl, Texto) y el texto en `Avisos`; el fin de mes lo pasa a sus avisos.
No se hace (y se dice en los avisos): vencimientos puestos a mano (EfectosPedidoVenta), primer vencimiento fijado, efectivo de 1.000 € o
más fuera de la espejo (el procedimiento lo rechazaría). Si no se pueden poner los plazos, sale con los suyos (aviso y ELMAH); si no se
pueden devolver, aviso «póngaselos a mano» y ELMAH «[Resto al contado]».

**Decidido el 16/12/26 (Carlos):** la PRIMERA factura parcial por debajo del mínimo (p. ej. 100 € de un pedido de 1.000 €) sigue a plazos,
como está: es lo pactado con el vendedor y alguien ya lo autorizó al meterlo en el sistema. La primera entrega está autorizada; el resto de
después es un «accidente» y ese es el que va al contado.

**Dudas abiertas para Carlos:** una factura intermedia pequeña con mucho pendiente sigue con sus plazos (solo se implementa «el resto», lo
que coincide en todas las lecturas);
el mínimo se compara con el Total con IVA de las líneas; la aceptación sigue valiendo si se cambia de modo y se vuelve a «Por entregas»
con los mismos plazos. Ficheros: `Infraestructure/Facturas/RestoAlContado/` (ReglaRestoAlContado, RepositorioRestoAlContado,
ServicioRestoAlContado); tests en `NestoAPI.Tests/Infrastructure/Facturas/RestoAlContadoTests.cs`.

## Cuadre de banco: el proveedor por el nombre que escribe el banco (Carlos 16/12/26)
- Caso: pago de 3.589,34 € a «DECORA OFICINA DISENO INTEGRAL, S.L.L.» (1258, «DISEÑO»): «Contabilizar apunte» apagado. La BD es CI_AI, pero en
  `Modern_Spanish` la Ñ es otra letra.
- `GET api/Bancos/LeerProveedorPorNombre`: primero como siempre (el nombre contiene el texto tal cual y solo hay uno) y, si no,
  `ReglaNombreProveedorBanco`: solo letras y cifras, sin tildes, Ñ = N, y un carácter ilegible del fichero (U+FFFD, «DISE�O») vale por
  cualquiera. Mínimo 8 letras. Con varios: el de nombre igual entero, luego el único que no esté a nulo y, si no, ninguno (antes, con varios, 500).

## Cuadre de banco: el embargo de nómina con el formato nuevo del banco (Carlos 21/12/26)
- Caso: «Contabilizar apunte» apagado con el embargo de nómina de un empleado (11,69 € el 26/11/2026). Hasta octubre llegaba como
  transferencia al Juzgado (04/002 o 99/067 con «3202-0000-05-0233-20» o «EXP.2300000533» en el tercer registro de concepto); desde
  noviembre, como pago de tributos al Ayuntamiento: 17/016, «01: TRIBUTOS» y «05: 01600054DIS / TRIBUTOS», Referencia1/2 vacías, sin nombre
  ni expediente. **«01600054DIS» NO lo identifica**: lo llevan también 25 tributos municipales de la empresa (IAE, IBI, basuras, plusvalía).
- Lo que lo distingue es la contabilidad: la nómina deja cada mes en la **46500004** un apunte al Haber «Embargo …» (documento «NOMINA»,
  p. ej. «Embargo Miguel (Ayto. Torrejón)») y el cargo del banco lo salda con un Debe del mismo importe (_ConcBanco).
- **`GET api/Bancos/EmbargoNominaPendiente?importe=&fecha=&empresa=`** (`[Authorize]`, `[CerradoAClientesTienda]`, solo lectura, UNA consulta
  sobre `dbo.Contabilidad` por empresa, `[Nº Cuenta]`, ventana y `Debe = @Importe OR Haber = @Importe`; importe 0 = 400). Regla pura
  `ReglaEmbargoNominaPendiente` (`Infraestructure/Contabilidad/EmbargoNominaPendiente.cs`):
  - Ventana: **desde 60 días antes hasta 5 días después** del cargo, los dos incluidos. 60 cubren el embargo del mes y el del anterior sin
    llegar a meses cuyo Debe pueda haber quedado fuera; los 5 de después, por si la nómina se contabiliza días después del cargo (y para ver
    un Debe ya hecho con fecha posterior).
  - Pendiente = más apuntes al Haber con concepto que empieza por «Embargo» de ese importe que apuntes al Debe de ese importe. Sin
    ninguno o ya saldados: `Encontrado = false` (es un tributo, a mano).
  - Cada Debe se casa primero con una nómina del mismo concepto (sin mayúsculas ni espacios de más: el que pone la regla nueva); si queda
    algún Debe sin casar (formato antiguo, «Embargo {juzgado}», o a mano) cuentan todas las nóminas que quedan. Si esas son de conceptos
    distintos (dos empleados con el mismo importe): `Dudoso`, a mano. Si son de un solo empleado: `Encontrado`, con `Concepto`,
    `Documento` y `FechaNomina` del más reciente.
- Nesto (`Modulos/Cajas/Models/ReglasContabilizacion/ReglaEmbargo.cs`): núcleo común (la línea) y dos formas. La antigua, sin cambios (solo
  por el texto, y sigue exigiendo algún apunte de contabilidad seleccionado, como siempre). La nueva: un único movimiento, cargo, 17/016
  y «01600054DIS» en algún registro (sin espacios); solo entonces llama a la API, síncrona dentro de `EsContabilizable` como
  `ReglaSubvencionComunidadMadrid`, y reutiliza la respuesta en `ApuntesContabilizar`. Asiento: 46500004 al Debe por el cargo, contra el
  banco, _ConcBanco, ALG, concepto = el del apunte de nómina (el banco no trae nombre) y **documento = el del apunte de nómina («NOMINA»)**,
  o «NOMINA» si no viene (Referencia2 viene vacía; un documento vacío la API lo aceptaría, pero no diría nada).
- Si la API no responde: al evaluar la selección el ViewModel se traga la excepción y el botón queda gris (como un tributo); al pulsarlo
  enseña el error y no contabiliza nada.
- Tests: `NestoAPI.Tests/Infrastructure/Contabilidad/EmbargoNominaPendienteTests.cs` y `Nesto/Modulos/CajasTests/ReglaEmbargoTests.cs`.

## Desliquidar en el Extracto de Cliente (sugerencia 1714, 17/12/26)

Laura: en el Extracto de Cliente de Nesto faltaba «Desliquidar», que sí está en Nesto viejo: deshacer el cruce entre dos movimientos para
que los dos vuelvan a quedar pendientes. Decidido por Carlos: por la API, con el procedimiento que ya existe (prdDesliquidar), enseñando
antes qué se va a deshacer, con rastro de quién lo hizo y los mismos permisos que Liquidar.

- **POST `api/ExtractosCliente/Desliquidar`** `{Empresa, Movimiento, Con (opcional), Ensayo (true por defecto)}`. `[Authorize]` (cualquier
  empleado, como Liquidar) y `[CerradoAClientesTienda]` (un token de cliente de la tienda, 403). Respuesta `ResultadoDesliquidarDTO`:
  `Liquidaciones[]` (una por cada otro movimiento con el que está liquidado: `Con`, su documento, concepto y fecha, `Fecha` de la
  liquidación, `Importe` que vuelve al pendiente del movimiento, pendientes antes y después de los dos, `Asiento`, `ApuntesAsiento`,
  `ImporteAsiento`, `SePuede`, `Motivos`/`Motivo` y `Resumen` de usted), `Elegida`, `HayQueElegir`, `Hecho` y `Mensaje`. Sin `Con` y con
  una sola liquidación, esa; con varias, hay que elegir. De verdad deshace UNA. 404 si el movimiento no existe; 409
  `{Message, Codigo}` (`MOVIMIENTO_NO_LIQUIDADO`, `DESLIQUIDAR_HAY_QUE_ELEGIR`, `DESLIQUIDAR_NO_LIQUIDADO_CON`, `DESLIQUIDAR_NO_SE_PUEDE`,
  `DESLIQUIDAR_HA_CAMBIADO`); 500 si la postcondición no se cumple (deshecho entero).
- **Liquidar** (`POST api/ExtractosCliente/Liquidar`) también lleva `[CerradoAClientesTienda]` desde el 17/12/26 (Carlos): antes solo
  `[Authorize]` y un token de cliente de la tienda lo pasaba; los empleados, igual (TNV no lo llama).
- Código: `Infraestructure/ExtractosCliente/` — `ReglaDesliquidar` (pura), `ServicioDesliquidarEfectos`, `RepositorioDesliquidarSql` y
  `ProcedimientoDesliquidar`, **el único call site de prdDesliquidar** (también lo usa la modificación del reembolso de un envío,
  `ProcedimientosExtractoCliente.DesliquidarAsync`, sin cambiar su comportamiento; test `SoloElNucleo_LanzaPrdDesliquidar`).
- Lo que hace prdDesliquidar: coge UNA fila de LiquidacionesClientes (la tabla SÍ está en el EDMX, `LiquidacionCliente`) buscando primero
  por `[Nº Orden]` y, si no hay, por `[Nº Orden Liq]`; devuelve su importe a los dos pendientes; borra las filas de la pareja en los dos
  sentidos y, si la fila tiene `Asiento`, **todo ese asiento** de Contabilidad. prdLiquidar deja siempre dos filas, (A, B, x) y (B, A, −x),
  y el asiento solo cuando las cuentas de los dos tipos de apunte son distintas (diario `_LIQ`, dos apuntes, fecha de hoy).
- Lo que se comprueba antes, liquidación por liquidación (`ReglaDesliquidar.Analizar`), cada «no» con su motivo de usted:
  1. **Ambigüedad**: el procedimiento se llama por el extremo que la resuelve SIN duda (`PuedeLlamarsePor`: por `[Nº Orden]` tiene que haber
     una sola fila y ser de la pareja; sin ninguna, una sola por `[Nº Orden Liq]`). Una factura pagada con dos cobros se deshace llamando
     por el cobro. Si ningún extremo es inequívoco, no. Filas repetidas de la misma pareja (el procedimiento sumaría una y borraría todas) o
     las dos filas que no cuadran (importe o asiento distintos): no.
  2. **Asiento**: solo si es SOLO de esta liquidación: como mucho dos apuntes, todos del diario `_LIQ` y cada uno por el importe
     (|Debe − Haber|), ninguna otra pareja de LiquidacionesClientes con ese asiento, y del año de hoy (otro ejercicio = cerrado). Si el
     asiento ya no está en Contabilidad, se sigue (no borra nada). El ensayo dice el nº de asiento, los apuntes y el importe.
  3. **Remesas**: ninguno de los DOS puede tener `Remesa` (el procedimiento solo mira el que se le pasa y deja pasar a un usuario).
  4. **Cobros reservados**: no si alguno de los dos es el efecto o el cobro de una reserva viva (Reservado/Avisado: quedaría descolgada;
     que la libere Administración), ni si la pareja es el cobro con su impagado o sus gastos de una reserva ya liquidada (seguiría
     «Liquidado»). Sin la tabla `dbo.CobrosReservados`, ninguna.
  5. **Pendientes**: el otro movimiento tiene que existir y ninguno de los dos puede quedar con más pendiente que su importe en valor
     absoluto ni con el signo cambiado.
- De verdad: `UnidadDeTrabajo.TodoONadaAsync` con `sp_getapplock` por cada Nº Orden, se VUELVE a leer y analizar con el bloqueo (si algo ha
  cambiado desde el ensayo, 409 `DESLIQUIDAR_HA_CAMBIADO`), EXEC por el núcleo y rastro en `Modificaciones` (Tabla `LiquidacionDeshecha`,
  JSON con empresa, los dos Nº Orden, fecha, importe, asiento y pendientes antes/después, usuario de `UsuarioAuditoriaHelper`) en la
  misma transacción. Postcondición: la pareja ya no está, los dos pendientes han cambiado EXACTAMENTE en el importe y ninguno se pasa de
  su importe ni cambia de signo. El «rollback commit» del procedimiento (deshace también la transacción de fuera y suelta un 3902) lo
  recoge el núcleo; el mensaje, sin el ruido (`MensajesErrorSql.EsRuido`): «No se ha podido desliquidar: … No se ha cambiado nada.».
- Nesto (Extracto de Cliente): botón **«Desliquidar»** junto a «Liquidar seleccionados». Con un movimiento marcado (o, sin marcas, la
  fila seleccionada; nunca de otra ficha): ensayo; sin liquidaciones lo dice; si ninguna se puede, los motivos; si no, el diálogo
  `DesliquidarDialog` con cada liquidación (las que no se pueden, en gris con el motivo) y lo que se desharía; el botón «Desliquidar» es
  la confirmación (Cancelar es el botón por defecto). Después recarga y avisa a Remesas como al liquidar.
- ~~Limitación~~ resuelta el mismo día con «Ver también los liquidados» (sección siguiente).
- Tests: `DesliquidarEfectosTests` (regla, servicio con repositorio en memoria, controlador y permisos, único call site) y
  `DesliquidarLocalDbTests` (LocalDB con el procedimiento real copiado: feliz con asiento, ensayo, dos cobros, fallo del rastro, fallo
  del procedimiento con su «rollback commit», remesado y la modificación del reembolso por el núcleo).

### «Ver también los liquidados» en el Extracto de Cliente (sugerencia 1714, 17/12/26)

Para desliquidar un movimiento que ha quedado a 0 hay que poder verlo. Aprobado por Carlos: casilla DESMARCADA por defecto con límite de
fechas (por defecto, los últimos 3 meses, editable), solo lectura y sin consultas pesadas.

- **API**: el GET de siempre, `GET api/ExtractosCliente?cliente=` (el que usan Nesto, NestoApp y TNV), con dos parámetros ADITIVOS:
  `incluirLiquidados` (false por defecto: sin él, la respuesta de siempre) y `liquidadosDesde` (opcional). Con `incluirLiquidados=true`,
  detrás de lo pendiente (igual que siempre), los movimientos con `ImportePdte = 0` desde esa fecha, con los mismos filtros que lo
  pendiente (empresas de la deuda 1 y 3, sin la deuda vencida «DVD», `incluirEquivalentes` igual) y la misma proyección (`tieneFactura`).
  `ReglaExtractoLiquidados` (pura): sin fecha, hoy − 3 meses; como mucho 24 meses atrás (una fecha anterior se sube); nunca después de
  hoy; como mucho los **500** liquidados más recientes (`Fecha` y `Nº Orden` descendentes). Se reutilizó este GET (no el de
  `empresa/tipoApunte/fechaDesde/fechaHasta`, que es por tipo de apunte y sin los filtros de la cartera) porque Nesto ya lo usa.
- **Quién**: solo un empleado identificado (`PuedeVerLiquidados`). Un token de cliente de la tienda (claim «cliente») o una llamada sin
  token reciben lo de siempre aunque manden `incluirLiquidados=true` (este GET no lleva `[Authorize]`, de antes; no se ha tocado).
- **Nesto**: casilla «Ver también los liquidados desde» con un `DatePicker` (hace 3 meses) junto a «Incluir fichas equivalentes»; marcarla
  o cambiar la fecha con ella marcada recarga. Debajo: «N movimientos liquidados desde el dd/MM/yyyy (en gris). Como mucho se ven los 500
  más recientes y hasta 24 meses atrás.» o, en el tope, «Se ven los 500 liquidados más recientes desde el …; hay más. Acerque la fecha
  para ver los demás.». Las filas liquidadas (`ExtractoClienteModel.EsLiquidado` = pendiente 0) van en gris y cursiva con el motivo
  «Movimiento liquidado: solo para consultar o para deshacer su liquidación con «Desliquidar». No se puede liquidar ni marcar como
  señal.»; no suman en «Total pendiente», no se marcan para liquidar (`Seleccionado`, `SePuedeTocar`, `CanLiquidar`), no se marcan ni se
  quitan como señal de evento; sí se abre su factura y se desliquidan con la fila seleccionada. El mensaje a Remesas
  (`ClienteSigueConNegativos`) solo mira pendientes negativos, así que no cambia. La nota de cobro (`NotaCobroDialogViewModel`) sigue
  pidiendo solo lo pendiente.
- Tests: `ExtractosClienteControllerTests` (sin el parámetro igual, por defecto 3 meses, desde la fecha, cliente de la tienda y sin token
  igual que siempre, la regla) y en Nesto `ExtractoClienteViewModelTests` (casilla desmarcada = la llamada de siempre, total sin
  liquidados, no se marcan, se desliquidan, textos y URL).

## No se factura a una ficha principal sin nombre ni una factura completa sin NIF (factura CV2600877, 21/12/26 y 22/12/26)

Caso: factura CV2600877 (18/12/26, Aida, pedido 933700, un curso de 500 €, cliente 17159). La ficha principal del 17159 tiene el
Nombre a NULL desde 2010; `prdCrearFacturaVta` creó la factura, `PersistirDatosFiscalesFactura` (que va DESPUÉS) copió el nombre vacío
y Verifactu la rechazó dos segundos después («el campo nombre es obligatorio»). La avisó de noche el invariante
`factura-sin-datos-fiscales`. Hay 883 fichas principales sin nombre en la empresa 1 (776 en estado -1, el resto antiguas, sin tocar desde
antes de 2020): no se tocan; el alta ya exige el nombre.

- **`ReglaDatosFiscalesParaFacturar`** (pura, `Infraestructure/Facturas`): con las fichas principales del cliente (empresa 1, también si la
  factura va a la espejo) dice si se puede facturar. Ninguna o varias: los mismos códigos y mensajes que daba
  `PersistirDatosFiscalesFactura` (`FACTURACION_CLIENTE_PRINCIPAL_NO_ENCONTRADO`, `FACTURACION_MULTIPLES_CLIENTES_PRINCIPALES`), ahora
  ANTES de crear la factura. Sin nombre (o con el relleno «UNDEFINED» del censo): 400 **`FACTURACION_FICHA_SIN_DATOS_FISCALES`**,
  «No se puede facturar al cliente 17159: su ficha principal (contacto 0) no tiene nombre fiscal… Escríbalo en la ficha del cliente y
  vuelva a facturar.» Los clientes de facturas simplificadas (`EsClienteFacturaSimplificada`: van sin destinatario) quedan fuera.
- **Sin NIF, una factura COMPLETA no sale** (Carlos 21/12/26, confirmado el 22/12/26): el mismo 400 **`FACTURACION_FICHA_SIN_DATOS_FISCALES`**
  (mismo código y misma forma que el bloqueo del nombre, para no tocar a Nesto, NestoApp ni TNV), «No se puede facturar
  al cliente 17159: su ficha principal (contacto 0) no tiene NIF, y una factura completa tiene que llevarlo (Verifactu la rechaza sin él).
  Escríbalo en la ficha del cliente y vuelva a facturar.» Sin nombre ni NIF sigue diciendo «no tiene ni nombre fiscal ni NIF».
  - **Simplificada = el criterio que ya había**: `Constantes.ClientesEspeciales.EsClienteFacturaSimplificada` (Amazon 32624, tienda
    online 31517, público final 10458, materiales de cursos 31794, pedido tienda 9500), el mismo que usa Verifactu
    (`MapeadorFacturaVerifactu.EsFacturaSimplificada`: F2 sin destinatario). Esas salen sin NIF ni nombre como siempre. No hay serie ni
    importe que marque una simplificada (el límite de 400 € de `LIMITE_FACTURA_SIMPLIFICADA` es solo el tope para declararla simplificada a mano en #392 y un aviso de Verifactu; pregunta abierta para Carlos: si una factura de hasta 400 € sin NIF debería poder salir para declararla después como simplificada).
  - **Lo dudoso no se bloquea** (`ReglaDatosFiscalesParaFacturar.ExigeNif(empresa, iva, esRectificativa)`): sin NIF se factura y se avisa
    como antes (`Avisos` y «[Factura sin NIF]» en ELMAH) si es una **rectificativa** (serie RV/RC) o un **abono puro** que va a pasar a
    su serie rectificativa (`SerieRectificativaParaAbono`), porque puede heredar la marca «declarar como simplificada» (#392) de la factura
    que rectifica e ir como R5 sin destinatario, y la vinculación se hace después de crearla; y si va a la **empresa espejo** (empresa
    distinta de la 1 o pedido sin IVA: serie GB, que no va a Verifactu ni se valida en el censo, como la validación del NIF de #327).
  - **La marca de #392** (POST api/Verifactu/DeclararSimplificada) se pone DESPUÉS de crear la factura: no sirve para decidir aquí. Con el
    bloqueo, una factura completa a un cliente sin NIF ya no llega a crearse, así que ese camino queda para las facturas que ya existen o
    cuyo NIF está mal escrito (no vacío; eso lo sigue llevando la retención por NIF).
- **Dónde se mira**: `ServicioFacturas.ComprobarDatosFiscales`, en `CrearFactura` justo tras la P.O. entera y antes de traspasar o
  escribir nada. Como `CrearFactura` es el único sitio que llama a `prdCrearFacturaVta`, cubre todos los caminos de la API: pedido suelto
  (FacturasController), rutas (`GestorFacturacionRutas`: el error va a la lista de errores por pedido, el lote sigue), fin de mes,
  agrupación por P.O. (`ServicioAgruparPorPO`), «Facturar lo servido», copias y rectificativas (`GestorCopiaPedidos`), cursos y eventos
  (`FacturacionCursoEvento`, `ConfirmadorSenalEvento`, curso a cupón) y Amazon (`ServicioFacturasAmazon`). Si no se puede leer la ficha,
  sigue (ELMAH) y `PersistirDatosFiscalesFactura` sigue siendo la última barrera de lo de las fichas principales.
- **Fin de mes**: `Planificar` salta al cliente (en `Saltados`, también en la vista previa) ANTES de reunir sus albaranes
  (`ReglaDatosFiscalesParaFacturar.MotivoSaltoFinDeMes`, lectura `LeerSeguro` que nunca lanza; si no se puede leer, decide `CrearFactura`).
  Antes se habrían quedado reunidos y sin factura. Desde el 22/12/26 también sin NIF, con `ExigeNif(grupo.Empresa, grupo.IVA, false)`: en
  la 3 o sin IVA no se salta por el NIF. Un grupo del fin de mes que fuera solo un abono también se saltaría (raro; el motivo dice qué
  hacer).
- **Que no se quede sin nombre**: `ReglaNombreFichaPrincipal` en `GestorClientes.PrepararClienteModificar` (PUT api/Clientes): la ficha
  PRINCIPAL no se guarda con el nombre vacío (400 de usted). Las demás fichas, como antes. El PUT de ClienteComercial no toca el nombre.
  Lo que no se ha cerrado: cambiar la dirección de facturación (`ReglaDireccionFacturacion`) a un contacto sin nombre no se comprueba
  (su lectura no trae el nombre); al facturar se pararía igual.
- **Nesto viejo**: `Scripts/FacturaCV2600877_CabFacturaVta_SinNombreFiscalNestoViejo.sql` (SIN LANZAR; requiere Issue590_fnEsNestoViejo.sql):
  `trgCabFacturaVtaSinNombreFiscalNestoViejo`, AFTER INSERT en CabFacturaVta, solo Nesto viejo, clave
  `NestoViejo_FacturaSinNombreFiscal_Modo` que EMPIEZA en Sombra (rastro en `NestoViejoSombra`, Operacion `FacturaSinNombreFiscal`); en
  Bloqueo, RAISERROR y ROLLBACK de la transacción de `prdCrearFacturaVta`, como `trgCabFacturaVtaNestoViejo` (#590), que si ya está en
  Bloqueo deja a este sin nada que hacer.
- El invariante `factura-sin-datos-fiscales` no cambia de consulta; solo su «Qué hacer» dice de dónde puede venir ya y cómo se arregla.
- Tests: `ReglaDatosFiscalesParaFacturarTests` (regla, `ExigeNif`, CrearFactura sin llamar al SP sin nombre o completa sin NIF,
  rectificativa y cliente de simplificadas sin NIF llegan al SP, sin poder leer sigue, la ficha principal sin nombre no se guarda),
  `ServicioFacturarFinDeMesTests.Facturar_FichaPrincipalSinNombre_…` y `…SinNif_…`, y `GestorClientesTests.…FichaPrincipalSinNombre_400…`.
  Los fixtures del fin de mes llevan ya nombre y NIF en sus fichas principales.

## Completar los datos fiscales de una factura que se creó sin ellos (CV2600877, 30/12/26)
- Caso: CV2600877 (cliente 17159, 18/12/26), creada antes de la regla de arriba con `NombreFiscal` vacío: «SinDatosFiscales», que ni el job ni
  «Reintentar» tocan, y todas las noches en el invariante. No había cómo arreglarla sin tocar la tabla.
- `POST api/Verifactu/CompletarDatosFiscales {Empresa, Numero, Ensayo}` (sin `Ensayo` = ensayo). Administración, Dirección e Informática
  (`PuedeGestionar`; «Declarar como simplificada» sigue siendo solo de Administración y Dirección, decisión del 29/09/26).
- Solo una factura SIN registro (sin UUID) a la que le falte el nombre o el NIF. Lee la ficha principal con el mismo código que al facturar
  (`DatosFiscalesFactura`, sacado de `PersistirDatosFiscalesFactura`: qué campo de la ficha va a cuál de la factura) y le exige lo mismo que
  `ReglaDatosFiscalesParaFacturar` (una sola principal y con nombre; el NIF, solo si a la factura le falta y tiene que llevarlo). Rellena SOLO los
  campos vacíos (nombre, NIF, dirección, CP, población y provincia), nunca pisa uno guardado; pone a null `VerifactuEstado` y
  `VerifactuUltimoError` y deja rastro en Modificaciones («CabFacturaVta», antes y después, con el usuario). Todo o nada.
- Después de confirmar, la manda por el mismo camino que «Reintentar» (una de hace más de un día va por la subsanación con rechazo previo X).
  Si Verifactu no la acepta: 200 con `DatosCompletados` true, `Exitoso` false y el motivo; los datos quedan puestos y la reintenta el job.
- Respuesta: `ResultadoReintentoVerifactuDTO` con `Ensayo`, `DatosCompletados` y `Cambios` [{Campo, Antes, Despues}] aditivos. 404 con cuerpo si
  no existe; 400 si ya está registrada, no le falta nada o la ficha no lo tiene (dice qué escribir en ella).
- Orden para la CV2600877: escribir el nombre fiscal REAL en la ficha principal del 17159, ensayo, y sin ensayo.
- Tests: `ServicioFacturasPendientesVerifactuTests.CompletarDatosFiscales_*` y `Controlador_CompletarDatosFiscales_*`;
  `CaminosTodoONadaLocalDbTests.CompletarDatosFiscales_*` (LocalDB: confirmado antes de enviar; si falla el rastro, nada).

## Suplidos en la factura y en el Facturae (22/12/26)
- Por qué: aparatos vendidos a un organismo público de Canarias (cliente 40736, IVA «EX»). La agencia de aduanas exige el IGIC de importación
  y el organismo solo paga por FACe (más de 1.000 €). Nueva Visión paga el IGIC en nombre y por cuenta del organismo (suplido, art. 78.Tres.3º
  LIVA: fuera de la base imponible y sin IVA) y se lo cobra en una factura electrónica. Hará falta más veces.
- Qué es un suplido (decisión de Carlos, 22/12/26: LÍNEA A LÍNEA, no por un parámetro con la cuenta):
  una línea cuyo TIPO DE IVA (`LinPedidoVta.IVA`, char(3), sin espacios ni mayúsculas) es
  «SUP» (`Constantes.Empresas.IVA_SUPLIDO`). UNA regla pura, `ReglaSuplidoFactura` (`Infraestructure/Facturas/`): `EsSuplido` no mira el
  tipo de línea ni la cuenta; `MotivoNoValido`: una línea «SUP» con cuota de IVA o recargo es falta (la fila «SUP» del IVA del cliente no está
  al 0 %). Sin columnas nuevas; el primer commit (`ad59a472`, parámetro `Facturacion.CuentaSuplidos`) quedó sustituido y el parámetro no existe.
- De dónde sale el «SUP» de la línea: NO se escribe a mano. En Nesto, `CuentaContableBehavior` pone a la línea de cuenta contable el IVA de su
  cuenta y la rejilla de propiedades de la línea es de solo lectura; en la API, `GestorPedidosVenta.CrearLineaVta` lo vuelve a poner desde
  `PlanCuentas.IVA` (o `Producto.IVA_Repercutido`) siempre que el pedido lleva IVA, y el POST completa con `CompletarIvaLineasDeCuenta` la que
  llega sin él. El PUT no cambia el IVA de las líneas que ya existen (solo recalcula importes). Por eso basta con que la cuenta puente tenga
  IVA «SUP» en el plan de cuentas.
- Lo que hace falta ANTES (`Scripts/Suplidos_TipoIvaSUP.sql`, SIN LANZAR, idempotente):
  (a) filas de ParámetrosIVA `[IVA Producto]` = «SUP» al 0 % y RE 0 para cada `[IVA Cliente/Prov]` de las empresas 1 y 3 (cuentas y país de la
  fila «EX» del mismo IVA de cliente, o 47700000/47200000). Sin ellas, el POST de pedidos (`ValidarIvaLineas`) da 400 «tiene el Tipo de IVA
  SUP, que no existe para el IVA de este cliente»; el PUT y `CalcularImportesLinea` no fallan (sin fila = 0 %), y `prdCrearFacturaVta` (copia
  del repo) tampoco: al 0 % sin cuenta de IVA no exige nada, y el total del 430 sale de `vstContabilizarFacturaVta`, que no se toca.
  (b) la cuenta puente, una cuenta NUEVA de balance con IVA «SUP» («Suplidos por cuenta de clientes»; el número lo decide Carlos, por variable): no hace
  falta que sea 555 (Carlos 22/12/26): vale cualquiera que `prdInformeCuadreIvaBaseImponible` no sume (no de los grupos 2, 6 o 7), p. ej. una 440 de deudores; la 55500000 «Abonos Cargos Clientes» (IVA GN) no se usa.
  (c) `vstLibroIVA`, el libro de IVA repercutido del que bebe `prdLibroIVAResumido`: hoy suma todas las líneas facturadas (tipolinea <> 0)
  por PorcentajeIVA y el IVA de la CABECERA sin mirar el de la línea, así que el suplido engordaría la base del 0 % (exentas). Se añade en la
  rama «R» `AND ISNULL(l.IVA, '') <> 'SUP'` leyendo la definición con OBJECT_DEFINITION y cambiando solo «(tipolinea > 0 OR tipolinea < 0)»
  si aparece una vez, en la parte de LinPedidoVta, con CREATE … VIEW y sin índices; si no, no toca nada. Por defecto ENSAYO (`@Aplicar = 0`).
  El libro deja de llevar el suplido en la base y en su «Total» (la factura sí): confirmarlo con el asesor.
- Cómo se factura la línea (sin cambiar nada): `prdCrearFacturaVta` marca aparte las de tipo 2 y apunta su `ROUND(Bruto, 2)` al HABER de su
  cuenta (la cuenta puente), y el cliente (430) carga el total entero; el pago del IGIC va al Debe de esa cuenta: el asiento cancela el suplido.
- Facturae (`ConstructorModeloFacturae`): las líneas «SUP» NO van en Items, ni en la base, ni en TaxesOutputs; van en
  `InvoiceTotals/ReimbursableExpenses` (uno por línea: `ReimbursableExpensesSellerParty` = NIF de la empresa, `…BuyerParty` = NIF del
  cliente, `ReimbursableExpensesAmount` = la base de la línea; IssueDate/InvoiceNumber/InvoiceSeriesCode existen en el modelo pero hoy no se
  rellenan). InvoiceTotal y TotalOutstandingAmount SIN suplidos; `TotalExecutableAmount` (cabecera y lote) = InvoiceTotal +
  `TotalReimbursableExpenses`. El total a ejecutar tiene que ser el de la factura y los vencimientos lo tienen que sumar; si no, falta.
  Orden del esquema: … InvoiceTotal, ReimbursableExpenses, TotalOutstandingAmount, TotalExecutableAmount, TotalReimbursableExpenses.
- Factura SOLO de suplidos: el esquema exige al menos una InvoiceLine y un Tax, así que va una línea informativa de 0,00 € al 0 % («Suplidos
  pagados en nombre y por cuenta del cliente: …», con la referencia de pedido) y un Tax al 0 % con base 0. Aviso `AVISO_SOLO_SUPLIDOS`:
  comprobar en B2Brouter que la acepta (FACe no se ha probado con una factura de total 0).
- `comprobar=true` (aditivo): `Suplidos` [{Linea, Descripcion, Cuenta (informativa: la de la línea), Importe}], `TotalSuplidos` y
  `TotalAEjecutar` (= Total + TotalSuplidos = total de la factura). `Total` sigue siendo InvoiceTotal; sin suplidos, TotalAEjecutar = Total.
- Validado contra el XSD oficial de Facturae 3.2.2 (copia de OCA/l10n-spain, idéntica a la de B2Brouter salvo sus extensiones, con
  xmldsig-core-schema.xsd del W3C) el 22/12/26: sin suplidos, productos + suplido, productos al 21 % + suplido y solo suplido, todos válidos
  (y un control negativo con el orden cambiado, inválido). El XSD no está en el repo; la validación se hizo aparte, no es un test.
- PRIMER CASO REAL (23/12/26): IGIC de importación de la NV2619157 (cliente 40736), 1.027,54 €. Receta: (1) pagar a la agencia de
  aduanas su factura y pedirle la carta de pago del modelo 032 a nombre del organismo; (2) pedido al cliente por la API (POST
  api/PedidosVenta copiando la cabecera del pedido original: serie NV, TRN, CONTADO, `AnadirPortes` false) con UNA línea `tipoLinea` 2,
  `Producto` 44000004, cantidad 1, precio = el suplido, `iva` «SUP», sin grupo, y en comentarios la factura original, el DUA y el
  justificante; ojo: la línea nace con fecha de entrega del siguiente reparto y `CrearAlbaran` da 409 «no hay nada que albaranear»: PUT
  con la fecha de hoy; (3) `CrearAlbaran` y `CrearFactura` (pedido 934027, albarán 736283, factura NV2620677; asiento: 430 al Debe,
  44000004 al Haber); (4) `GET api/Facturas/Facturae?…&comprobar=true` (Listo, TotalSuplidos y TotalAEjecutar = el suplido, InvoiceTotal 0)
  y el XML a B2Brouter (Importar, sin casillas): borrador VALIDADA con total 1.027,54 € y transporte PeFAC; Carlos pulsa «Emitir y
  enviar» y a los segundos queda ENVIADA y REGISTRADA: **PeFAC admite la factura solo de suplidos** con la línea informativa a 0. El DUA
  y la carta de pago no van adjuntos (el borrador importado no ofrece adjuntar sin editarlo): se mandan por correo al organismo. La
  factura se registra en Verifactu con una línea «no sujeta» (30/12/26, ver (b) más abajo). (5) La factura de la agencia de aduanas (28/12/26), por
  `POST api/PedidosCompra/CrearAlbaranYFactura` con ensayo antes: dos líneas `TipoLinea` 2 con IVA «EX», sus honorarios con su IGIC (no
  deducible) a la 62400000 y el IGIC de importación a la 44000004, que queda a cero; `Pedido.Usuario` tiene que ir relleno (sin él la
  fecha de compras sale «cerrada») y el PDF se adjunta al pedido con `…/Adjuntos`.
- Sin líneas «SUP», el fichero es el de siempre: el generador solo escribe algo nuevo si hay suplidos, y los tests de siempre siguen sin tocar.
- PDF y Verifactu (23/12/26, encargo de Carlos del 22/12/26: «mañana terminas Verifactu y PDF»). UN punto separa las líneas para los
  tres (PDF, Verifactu y Facturae): `ReglaSuplidoFactura.Separar` → `LineasSeparadasSuplidos` (`Normales`, `Suplidos`, `ConImpuestos`,
  `SuplidosValidos`, `TotalSuplidos`, `SoloSuplidos`). `ConImpuestos` = lo que va en bases e impuestos: las normales y, por prudencia, la
  «SUP» CON IVA o recargo (mal configurada), que sigue como hoy con su cuota para no declarar ni cobrar menos impuesto del facturado. Sin
  ningún suplido con importe, `ConImpuestos` son TODAS las líneas en el mismo orden (también una «SUP» a cero): la factura de siempre.
  `SoloSuplidos` = hay suplidos con importe y ninguna otra línea tiene base, IVA ni recargo (las de texto no cuentan).
  - PDF (`GestorFacturas.LeerFactura` + `GeneradorPdfFacturasQuestPdf.ComponerTotales`): las bases se agrupan sobre `ConImpuestos`; los
    suplidos van en `Factura.Suplidos` (concepto = texto de la línea, importe = su base) y `Factura.TotalSuplidos`, aditivos (null y 0 sin
    suplidos), y el PDF pinta bajo las bases una fila de título («Suplidos (pagados en nombre y por cuenta del cliente; no forman parte de
    la base imponible ni llevan IVA)») y una fila por suplido. `ImporteTotal` = bases + cuotas + suplidos, redondeado al final como antes:
    el total, los vencimientos y su cuadre no cambian. La línea se sigue viendo en el detalle. El tipo de documento mira bases + suplidos
    (una factura solo de suplidos es FACTURA). El pronto pago (#243) suma los suplidos a la base para salir igual que antes. Solo de
    suplidos: sin filas de base, el bloque y TOTAL = los suplidos. El ticket (formato simplificado) no tiene desglose: no cambia. Pedido,
    albarán y proforma (`LeerPedido` y el del albarán) NO se han tocado: siguen sumando la línea en la base al 0 %.
  - Verifactu (`MapeadorFacturaVerifactu`): el desglose se agrupa sobre `ConImpuestos`, así que el suplido sale del desglose. Lo fiscal
    está en UNA regla pura, `ReglaSuplidosVerifactu` (`Infraestructure/Verifactu/`):
    (a) ¿`importe_total` incluye los suplidos? `IMPORTE_TOTAL_INCLUYE_SUPLIDOS = false` desde el 23/12/26 (antes true, publicado unas
    horas sin ninguna factura con venta y suplido): NO. Criterio de la AEAT (preguntas frecuentes de los sistemas de facturación, a
    27/11/2026): los suplidos «no son importes propios del registro de facturación»; incluirlos en el importe total es voluntario y
    entonces hay que consignarlos también en el desglose como no sujetos o al 0 %. Como van fuera del desglose, el total del registro
    es el del desglose y cuadra consigo mismo (el QR sale de ese importe); el PDF y el cobro, con el total de la factura. Pendiente de
    confirmar con Verifacti (pregunta de Carlos); SIN PUBLICAR hasta entonces.
    (b) Factura SOLO de suplidos (NV2620677; Carlos 30/12/26, antes se quedaba sin enviar «pendiente del asesor»): UNA línea de
    desglose «no sujeta» (`CALIFICACION_SOLO_SUPLIDOS` = «N1», la única constante) por el total de los suplidos, sin tipo ni cuota, e
    `importe_total` = ese total (`LineaSoloSuplidos`; las líneas de texto no añaden grupo). La AEAT exige al menos una línea, y su FAQ admite
    los suplidos «como importe no sujeto». Formato comprobado en la OpenAPI pública de Verifacti (openapi/verifactu.yaml, ejemplo «Operación
    no sujeta»): `{"base_imponible": "200", "calificacion_operacion": "N1"}` e `importe_total` "200"; N1 = «no sujeta (art. 7, 14, otros)»,
    N2 solo localización (OSS). NO probado contra su API real. La que estaba retenida se manda sola en la siguiente pasada del job (o con
    «Reintentar»); si es de hace más de un día, por la subsanación con rechazo previo X, como cualquier otra sin registro. Retirados el
    motivo, la situación «Solo suplidos: pendiente del asesor» y su «qué hacer».
  - Facturae: el mismo `Separar` (`Normales` y `Suplidos`); el fichero no cambia. `AVISO_SUPLIDOS_VERIFACTU` dice ahora lo que hacen el
    PDF y Verifactu (fuera de la base; y fuera del importe total del registro) y, solo de suplidos,
    `AVISO_SOLO_SUPLIDOS_VERIFACTU` dice que se registra con una única línea «no sujeta».
  - QUÉ PREGUNTAR AL ASESOR FISCAL: ¿los suplidos cuentan en la prorrata? (punto siguiente).
- Prorrata y consultas de IVA: no hay ningún objeto en la BD con la prorrata (se hace a mano); por revisar con Carlos este trimestre. En
  principio las líneas «SUP» no deberían contar en la prorrata (no son entregas ni servicios de Nueva Visión): confirmarlo con el asesor.
- Cómo se usa: 1) lanzar el script (a, b con el número de la cuenta y c con `@Aplicar = 1` tras el ensayo); 2) contabilizar el pago del IGIC
  al Debe de la 555; 3) en el pedido del cliente, una línea de cuenta contable con la 555, cantidad 1 y precio = el IGIC pagado (texto con el
  DUA); 4) facturar como siempre; 5) `GET api/Facturas/Facturae?…&comprobar=true` y descargar el fichero para B2Brouter.
- Tests: `FacturaeSuplidosTests` (regla por el tipo de IVA, sin «SUP» el mismo fichero, la misma línea con «EX» como hoy, productos +
  suplido, 21 % + suplido, solo suplido, falta con IVA, vencimientos y total, comprobación y servicio).
- Tests de PDF y Verifactu: `SuplidosPdfVerifactuTests` (la separación; Verifactu con productos + suplido, exento + suplido, solo
  suplidos, la «SUP» con IVA y una factura sin suplidos igual campo a campo; la situación de la ventana; el modelo de `LeerFactura` en
  los mismos casos; el PDF con suplidos, solo suplidos y pronto pago).

### El cuadre de la cuenta de suplidos (Carlos 22/12/26)

La cuenta puente es la **44000004 «Suplidos por cuenta de clientes»** (una 440 de deudores, la primera libre en todas las empresas; la crea
el script con IVA «SUP»). Es de saldo cero y no hay que puntearla desde el principio: su saldo tiene que ser SIEMPRE **lo pagado por cuenta
de clientes y aún sin facturar**, que está en los pedidos: las líneas con IVA «SUP» en estado -1 a 2. Al pagar a la agencia, Debe de la
cuenta y EN ESE MOMENTO la línea «SUP» en el pedido del cliente con el importe exacto; al facturar, Haber de la cuenta por lo mismo.

Lo vigila la invariante `suplidos-saldo-descuadrado` (área Contabilidad, `CatalogoInvariantes.SQL_SUPLIDOS_SALDO_DESCUADRADO`): por empresa
con alguna cuenta de IVA «SUP» en el plan, saldo de esas cuentas menos la suma de la base de las líneas «SUP» sin facturar; una fila si no
es cero, con la diferencia en la referencia (si cambia, vuelve a avisar). La cuenta no va escrita en el código: es la que tenga IVA «SUP».
Sin cuenta creada no devuelve nada. Medida el 22/12/26 con «EX» de sustituto (69 cuentas): 85 ms.

## Envío diario de facturas: un correo mal escrito no tumba el día, y repetir un día (28/12/26)
- **Caso**: el 23/12/26 no salió por correo NINGUNA factura (70). La ficha del 14040 tenía dos correos del cargo 22 separados por un
  salto de línea: `new MailMessage(de, para)` lanzaba y el asunto de reserva «[ERROR: {correo}] Facturación nº» llevaba el salto dentro,
  así que el `catch` volvía a lanzar (`ArgumentException`, «no tiene la forma necesaria para un asunto») y `GET api/Facturas/EnviarFacturasDia`
  acababa en 500 antes de mandar nada. En ELMAH también como «[Escritura a medias]» (los pases de la app ya creados).
- **Ahora** (`GestorFacturas.ConstruirCorreosFacturasDia`): `CorreosSinSaltos` trata el salto de línea y el tabulador como separador (sin
  trozos vacíos ni repetidos; lo demás no se toca) antes de crear el correo; si aun así la dirección no vale, el correo de reserva es uno
  NUEVO a Administración (antes heredaba destinatarios y adjuntos del cliente anterior) con el asunto en una línea. Los demás clientes salen.
- **Repetir un día**: `POST api/Facturas/EnviarFacturasDia/Reenviar?dia=2026-12-23&ensayo=true` (Dirección e Informática, 403 a los demás).
  Ensayo por defecto: devuelve las facturas y los correos sin mandar nada. Solo un día ya pasado y de los últimos 15 (400 de usted).
  NO sabe si ese día ya salió: repetir un día bueno manda las facturas dos veces. El envío de cada noche sigue siendo el GET sin token.
- Hay 53 filas de `PersonasContactoCliente` con saltos de línea en el correo (consulta del 28/12/26); con el arreglo ya no rompen nada.
- Tests: `GestorFacturasTests` (`ConstruirCorreosFacturasDia_CorreoConSaltoDeLinea…`, `…CorreoQueNoVale…`) y `FacturasControllerEnvioCorreoTests` (`ReenviarFacturasDia_…`).

## Aviso diario de domiciliaciones: un correo malo ya no tumba el día, y reenvío de un día pasado (29/12/26)

El 28/12/26 no salió NINGÚN aviso de domiciliación (24 clientes de la remesa 11008): la ficha del 14040 tiene dos correos pegados con un
salto de línea, el destinatario no valía, el `catch` metía ese mismo texto en el asunto y el asunto con un salto de línea lanzaba
(`GestorDomiciliaciones.EnviarCorreoDomiciliacion`). Es el mismo caso que tumbó las facturas del 23/12.

- `GestorDomiciliaciones.ConstruirCorreo`: los correos pasan por `GestorFacturas.CorreosSinSaltos` (el salto cuenta como separador, sin
  repetidos); si aun así no valen, el correo va a Administración con «[ERROR …]» en un mensaje nuevo. Un cliente cuyo correo no se puede
  montar se apunta en ELMAH («[Correo de domiciliación sin enviar]») y los demás salen.
- `POST api/ExtractosCliente/EnviarCorreoDomiciliacionDia/Reenviar?dia=&ensayo=` (Dirección e Informática, ensayo por defecto, solo un día
  pasado de los últimos 15): repite el aviso de las remesas de ese día. No sabe si ya salió: repetir un día bueno avisa dos veces.
- La causa en la ficha: al guardar personas de contacto (`GestorClientes`, alta y modificación) el correo se guarda ya sin saltos de línea.

## Diario: asientos manuales (Nesto#669, 29/12/26)

La ventana «Diario» de Nesto (sustituye a «Diario Contable» de Nesto viejo) trabaja sobre `PreContabilidad` con `api/DiarioContable`
(`DiarioContableController`, `Infraestructure/Contabilidad/Diario/`). `api/PreContabilidades` no cambia.

- **Quién**: de momento SOLO Carlos. La fila PROPIA de `Contabilidad.UsarDiario` = «1» en ParametrosUsuario (`PermisoDiarioContable`); ni
  Dirección ni Informática por el grupo. `Scripts/Nesto669_DiarioContable_Permiso.sql`, sin lanzar. Sin permiso, 403; `GET …/PuedeUsar`, true o false.
- `GET …/Diarios?empresa=` (sin anulados, con Predefinido, Caja y Sistema), `GET …/Lineas?empresa=&diario=`, `POST …/Lineas`,
  `PUT …/Lineas/{numeroOrden}`, `DELETE …/Lineas/{numeroOrden}?empresa=` y `POST …/Cuentas` (nombre y estado de varias cuentas, clientes o proveedores).
- **De una en una**: `trgPreContUpd` está escrito para UNA fila (calcula ImporteIVA e ImporteApunte). Cada petición escribe una línea y devuelve lo
  que ha calculado. Nunca guardar varias en una instrucción.
- **Version**: huella del contenido de la línea. El PUT con una vieja, 409 `LINEA_DIARIO_CAMBIADA`; sin Version, pisa.
- **Sin fecha**: `Fecha` null = 01/01/1753 en la tabla, que es como `prdContabilizar` deja las de un diario predefinido. Se puede guardar así, pero no contabilizar.
- **Contrapartida vacía a NULL**: con blancos, `prdContabilizar` dice «cuenta de mayor». Las que dejó en blanco Nesto viejo se arreglan al contabilizar.
- `POST …/Contabilizar` { Empresa, Diario, Ensayo (true por defecto), Lineas: [{ NumeroOrden, Version }] }: las líneas son las que el usuario tiene en
  pantalla. Si hay otras, faltan o han cambiado, `DIARIO_CAMBIADO` y no se contabiliza, **no se puede confirmar**. El ensayo es siempre 200 con Errores y
  Avisos por línea; de verdad, 409 con el mismo cuerpo (`DIARIO_CAMBIADO`, `DIARIO_CON_ERRORES`, `DIARIO_SIN_LINEAS`).
- **Qué se valida** (`ReglasDiarioContable.Validar`): el asiento cuadra por ImporteApunte (con IVA) sin contar las líneas con contrapartida, una sola fecha
  por asiento, cuentas que existen, no anuladas y no de mayor, contacto, tipo de apunte, forma de pago de los clientes, delegación y forma de venta de los
  proveedores, el concepto que no puede ser el nombre de la ficha y los gastos sin centro de coste. Una línea SIN IMPORTE es un error: el procedimiento no la
  contabiliza pero borra el diario entero, así que se perdería (en un predefinido, solo aviso si es de cuenta). En un diario de caja solo cuentan las de CajaLiquidada.
  Lo que NO se adelanta y sigue diciendo el procedimiento: las fechas permitidas del usuario, el centro de coste anulado y `prdCuentaEsVálida`.
- Se contabiliza por `ContabilidadService.ContabilizarDiario` (el único sitio de `prdContabilizar`) en una «todo o nada», con `sp_getapplock` por diario
  (exclusivo; el que escribe una línea lo pide compartido), las líneas releídas con UPDLOCK y postcondición. Nesto viejo no pide ese bloqueo: contra él
  protegen el UPDLOCK de las líneas existentes y la comparación, pero una línea que inserte justo mientras se contabiliza entraría.
- En las empresas que no son la 1, `CopiarClienteSiEsDeOtraEmpresa` (extraído de `CrearLineas`) antes de contabilizar.
- `DiarioContableLocalDbTests` prueba todo esto con `prdContabilizar` y el disparador de producción copiados tal cual (29/12/26). Las consultas, SIN MEDIR (las lecturas, en la medición nocturna, «av»).

## Series de facturas: el cambio de año se hace solo (Carlos 30/12/26)

Hasta 2026 Carlos lanzaba a mano cada 1 de enero `update series set [factura inicial] = '2700000'` (los dos dígitos del año y cinco ceros). El disparador
`trgSeriesUpdateFacturaInicial` sube el `Contador` a la factura inicial donde está por debajo.

- **Job de Hangfire `series-cambio-anio`**: 1 de enero a las 0:05 de Madrid, aunque sea fiesta. **Repaso `series-cambio-anio-repaso`**: cada día de enero a las
  6:00, por si el servidor estaba parado o falló. Los dos llaman a lo mismo (`CambioAnioSeriesJobsService`, `ServicioCambioAnioSeries`), sin reintentos.
- **Regla** (`ReglaCambioAnioSeries`): todas las empresas, solo las series cuya factura inicial está por debajo de la del año (o vacía). Nunca baja un valor.
  La que no sea un número de hasta siete cifras no se toca y sale en los avisos. Todo o nada; si no hay nada que cambiar, ni escribe ni manda correo.
- Rastro en `Modificaciones` (Tabla `SeriesCambioAnio`: anterior y nuevo) y correo a Dirección e Informática con cada serie. **Si falla**, ELMAH
  «[Series: cambio de año]» y correo «ATENCIÓN…» con el UPDATE para hacerlo a mano antes de la primera factura.
- `POST api/Facturas/Series/CambioDeAnio?ensayo=true&anio=` (Dirección e Informática, ensayo por defecto): de verdad solo el año en curso; el siguiente, solo en
  ensayo. Dice `TienePermiso` (si la cuenta de la API puede escribir en `dbo.Series`) y `Automatico` (el interruptor).
- Interruptor `Facturacion.SeriesCambioDeAnio` en ParametrosUsuario «(defecto)»: sin fila = encendido; «0» o «Apagado» lo para.
- **Permiso**: `Scripts/CambioAnioSeries_Permiso.sql` (GRANT SELECT, UPDATE; sa, SIN LANZAR el 30/12/26). No consta que la API lo tuviera: sin él puede fallar.
- `dbo.Series` no está en el EDMX. Probado en LocalDB contra el UPDATE de siempre con un disparador que imita al de producción (`SeriesCambioDeAnio_*`).

## Fin de mes: «Al completar» sin completar, con límite de tiempo (novedad 1811, Carlos 30/12/26)

Carlos (Dirección): «Mejor que no se agrupen, pero con un límite de tiempo […] no quiero que se convierta en un pozo que se llena de pedidos que nunca se facturan».
**De dónde se parte**: el fin de mes ya facturaba lo servido de estos pedidos, junto con los demás del cliente, si se confirmaba el grupo (o sin
`GruposConfirmados`); es la pantalla de Nesto la que deja esos grupos sin marcar. Con el límite apagado, en sombra o sin la tabla, sigue exactamente así.

- **La regla** (pura, `ReglaAlCompletarConLimite`). Pedido `MantenerJunto` de fin de mes (FDM, sin P.O.), con algo en albarán sin facturar y algo por servir:
  - Primer cierre: no se factura ni se agrupa. No se puede facturar desde el fin de mes ni pidiéndolo.
  - Segundo (`MES_DE_DECIDIR`): alguien decide «Se queda otro mes» (con quién y cuándo, vale solo para ese cierre) o «Facturar lo servido». Sin decisión no se
    factura, sale como pendiente de decidir y el resultado avisa de que el fin de mes no está terminado; lo demás sigue adelante.
  - Tercero o posterior (`MES_OBLIGATORIO`): se factura lo servido, aunque no esté en `GruposConfirmados`. Lo que falta sigue en el pedido, que sigue «Al completar».
- **Desde cuándo se cuenta**: el mes natural del PRIMER ALBARÁN SIN FACTURAR, que es lo entregado que la ley manda facturar. Al facturar lo servido la cuenta
  empieza de nuevo con el siguiente albarán. Alternativa descartada: la fecha del pedido; uno servido tarde nacería ya en el segundo o tercer cierre y, pasado
  el tercero, cada entrega parcial se facturaría suelta. Se cambia en un solo sitio (`DescribirSinCompletar` y `LeerSinCompletar` pasan las fechas a `Meses`).
- **Qué mes se cierra** (`CierreDe`): con el corte hasta el día 15, el anterior; después, el de la fecha (como las retenciones). Repasar enero el 3 de febrero no
  envejece los pedidos un mes.
- **Una factura propia por pedido** (`ServicioFacturarFinDeMes.AlCompletar.cs`): cada uno sale de su grupo y forma el suyo, con clave
  «empresa|cliente|contacto o *|IVA|pedido». Pasa por el mismo `Planificar` (excluidos, retenidos, P.O. obligatorio, datos fiscales, IVA) y se factura por el
  mismo bucle (`MantenerJuntoTemporal` y `CrearFactura`). No se llama a «Facturar lo servido» porque rechaza los de fin de mes sin agrupar. La retención del mes
  que se cierra también le vale, aunque sus albaranes sean anteriores.
- **Plazo legal de 60 días**: solo informativo, como en todo el fin de mes (novedad 1810).
- Si tiene un albarán POSTERIOR al corte no se factura ni en el tercer cierre (prdCrearFacturaVta se lo llevaría): sale en Saltados con el motivo de siempre.
- **Interruptor** `Facturacion.FinDeMes.AlCompletarConLimite` («(defecto)»): sin fila = `Apagado`; `Sombra`, la previa enseña qué pasaría; `Encendido` (o `1`), se
  aplica desde el cierre de enero de 2027 (`PRIMER_CIERRE`; antes, como sombra). Si no se puede leer, apagado y aviso. Si no se pueden leer las validaciones, solo
  se factura lo obligatorio.
- **Tabla** `dbo.FinDeMesAlCompletarValidaciones` (fuera del EDMX): `Scripts/Novedad1811_FinDeMesAlCompletarValidaciones.sql`, SIN LANZAR. Sin ella, como hasta ahora y
  la previa lo dice. Rastro de poner y quitar en Modificaciones (Tabla «Pedidos»).

Contrato (aditivo):
- `POST …/FinDeMes/Previa` → `AlCompletar { Modo, Aplica, Cierre (yyyy-MM), FaltaTabla, PendientesDeDecidir (número), Pedidos[] }`. Cada pedido (el mismo tipo que
  `Grupos[].PedidosSinCompletar`, donde lo nuevo va sin rellenar): Pedido, LineasPendientes, Empresa, Cliente, Contacto, Cierre, FechaPrimerAlbaran, MesesSinCompletar,
  Tramo (`MesDelPedido`, `NecesitaDecision`, `SeFacturaLoServido`), Decision `{ Tipo: SeQuedaOtroMes | FacturarLoServido, Usuario, Fecha }`, PendienteDeDecidir, SeFactura,
  Obligatorio, BaseImponibleServida, TotalServido, Clave, Huella, SuperaPlazoLegal, TextoPlazoLegal, MotivoNoSeFactura, Texto. Los grupos propios llevan
  `PedidoAlCompletar` (0 en los demás), `SinCompletar` false y el texto en `Aviso`. En Saltados: `AL_COMPLETAR_ESPERA`, `AL_COMPLETAR_SE_QUEDA_OTRO_MES`,
  `AL_COMPLETAR_PENDIENTE_DE_DECIDIR`.
- `FacturarLoServidoDe: [pedidos]` en la petición de la previa y de facturar. Con `GruposConfirmados`, su Clave y Huella tienen que ir también ahí (vale la de `Pedidos[]`).
  Una validación «Se queda otro mes» manda sobre ella: hay que quitarla antes. Si no tiene efecto, lo dice en `Avisos`.
- `POST …/FinDeMes` → `AlCompletar { Modo, Aplica, Cierre, PendientesDeDecidir[], SeQuedan[], Facturados[] }` (estos con NumeroFactura y el motivo en Texto).
- `PUT …/FinDeMes/AlCompletar/{empresa}/{pedido}/SeQuedaOtroMes` `{ Cierre? }` → 200 con el pedido; `DELETE …?cierre=` → 200. Permisos del fin de mes (403).
  400 cierre mal escrito o futuro; 404 si no existe el pedido o la validación; 409 `AL_COMPLETAR_YA_SE_FACTURA` (tercer cierre o más), `AL_COMPLETAR_NO_HACE_FALTA`
  (el primero), `AL_COMPLETAR_NO_ESTA_SIN_COMPLETAR`, `AL_COMPLETAR_LIMITE_NO_APLICA`; 503 `AL_COMPLETAR_SIN_TABLA`.

**Aviso**: el job `fin-de-mes-albaranes-pendientes` (días 8 al 15) dice a Facturación los que quedaron sin decidir, los que se facturarán y los que habrá que decidir en
el cierre siguiente, aunque no quede ningún albarán (`ServicioAlCompletarFinDeMes.ParaAviso`; solo encendido y con la tabla). La consulta, SIN MEDIR (medición nocturna, «ba»).
**Fuera de la regla**: los «Al completar» que no son de fin de mes (NRM) y los que llevan P.O. no pasan por aquí.

## Fin de mes: los 60 días son solo informativos (novedad 1810, Carlos 30/12/26)

Carlos: «lo de los 60 días que solo informe». Un grupo que supera los 60 días desde la entrega (Ley 3/2004) se factura con los demás, como en «Facturar rutas»
desde el 15/12/26. Antes, confirmado y sin aceptar, se quedaba sin facturar con sus albaranes sueltos.

- `PlazoLegalAceptado` se sigue admitiendo (Nesto 1.10.87.0 lo manda) y se ignora. Nadie sale en `Saltados` con `PLAZO_LEGAL_SIN_ACEPTAR`; `Saltados[].PlazoLegal` va null.
- Se conserva lo informativo: `Grupos[].PlazoLegal` y `GruposQueSuperanPlazoLegal` en la previa (el `Aviso` añade «Es solo informativo: se factura igual…»), `Facturas[].PlazoLegal`,
  una línea por factura en `Avisos`, el rastro en Modificaciones (`Aceptado` = «Solo informativo (no se pregunta)») y el correo y la campana a Administración, que ya
  decían «Este correo es solo informativo: no tiene que hacer nada.». En «Facturado por», en el fin de mes, solo el usuario.
- **OJO con Nesto**: la pantalla deja SIN MARCAR los grupos que superan y solo manda los marcados en `GruposConfirmados`. Hasta que se cambie, el que no se marque sigue
  sin facturarse, ahora por no estar confirmado.
- **Siguen pidiendo aceptación** (409 `PLAZO_LEGAL_SIN_ACEPTAR` si llega `PlazoLegalAceptado` = false), pendientes de que Carlos decida: «Crear factura» de un pedido
  suelto (`POST api/Facturas/CrearFactura`) y «Facturar lo servido» (`POST api/Facturas/FacturarLoServido`). Sin el campo, facturan y avisan.
