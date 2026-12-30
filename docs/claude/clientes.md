# Clientes

Documentación de NestoAPI para Claude, por temas (el índice está en `CLAUDE.md`). Alta y direcciones, origen, embudo de Odoo, sugerencias de llamadas, app de clientes (TNV).
Lo nuevo de este tema se apunta aquí, en su sección o en una nueva; en `CLAUDE.md` solo se toca su línea del índice.

### Dirección 2 y número propio en el alta (NestoAPI#874 corte 1, Nesto#643, 17/11/26)
- `Clientes.Dirección` sigue siendo calle y número (50). Lo que necesita el repartidor va en `Clientes.Direccion2` (nvarchar(100)) +
  `TipoLugar` (Piso/Local/Casa/Nave/Otro, CHECK `CK_Clientes_TipoLugar`), fuera del EDMX (`Scripts/Issue874_ClientesDireccion2.sql`;
  `Direccion2ClienteSql`, sin columnas: no guarda ni lee y ELMAH una vez).
- LA REGLA (pura): `Direccion2Cliente.Componer` / `ParaDireccion(clienteCrear, exigir)`: Piso = piso y puerta («1º D»); Local = nº opcional
  + RÓTULO obligatorio sin valor por defecto («LOCAL 6 · RÓTULO: EL EDÉN»); Casa («CASA»); Nave = nº («NAVE 4»); Otro = texto. Mayúsculas.
  En el alta (`ClienteCrear.TipoLugar`, `Piso`, `Puerta`, `NumeroLocal`, `Rotulo`, `NumeroNave`, `OtroTexto`): con dirección y sin tipo → 400
  solo con ParametrosUsuario «(defecto)» `ExigirDireccion2Alta` = «1» (nace a «0» hasta NestoApp#286); con tipo se valida siempre.
  Pensada para que la use también la modificación cuando CAMBIE la dirección (Carlos 17/11/26; pendiente, corte 2).
- Número propio: si Places da la calle sin número, `ComprobarDatosGenerales(..., numero)` lo comprueba con Google (geocodificación calle +
  número + CP, `IServicioDireccionesGoogle.Geocodificar`; `NumeroPropioDireccion.Confirmado`: mismo portal y mismo CP) y lo devuelve en
  `DireccionFormateada`; «S/N» no se pregunta. En «Número» SOLO va el portal (cifras + letra/BIS opcionales, o S/N): «Nº 99», «99 local 6»,
  texto → 400 siempre. Válido que Google no encuentra (Carlos 17/11/26): no bloquea; la respuesta trae `NumeroSinConfirmarPorGoogle` +
  `AvisoNumero` (la pregunta) y el alta (`ClienteCrear.Numero`, que se vuelve a comprobar) solo sigue con `NumeroConfirmadoSinGoogle`
  (si no, 400 con la pregunta); entonces apunta una fila en Modificaciones (Tabla `ClienteNumeroSinGoogle`). Google caído en el alta → sigue.
- Envío: `DireccionEnvioCliente.Componer` (pura): Dirección + «, » + Dirección 2 si cabe en 80; si no, delante de las Observaciones (80) sin
  quitar nada; si tampoco, aviso. Núcleo: `GestorPedidoParaAgencia` (GET ParaAgencia de Nesto, propuesta del servidor, DesdePedido y packing;
  el aviso sale en `PropuestaEnvioDTO.AvisoDireccion2` y en los avisos de DesdePedido) + etiqueta pendiente y ActualizarDireccionEtiqueta.
- **A Odoo (corte 3, 18/11/26), SOLO de ida**: el mensaje de clientes (`ClienteSyncMessage`, uno por contacto) lleva `Direccion2` y `TipoLugar` al
  lado de `Direccion`, ausentes (WhenWritingNull) si el contacto no tiene, si están en blanco o sin el script; nunca "". Se leen en UNA consulta
  por cliente (`Direccion2ClienteSql.LeerDeClientes`, vía `IServicioGestorClientes.LeerDireccion2Clientes`; el gestor guarda las filas del último
  cliente para sus contactos seguidos y la publicación suelta las vuelve a leer). Cuándo viajan: en cualquier publicación del cliente; el alta
  escribe la Dirección 2 ANTES de publicar, así que su mensaje ya la lleva. `trgClientesUpd` NO encola por Direccion2/TipoLugar (hoy solo las
  escribe el alta). De Odoo a Nesto se ignoran: ni `ClienteChangeDetector` ni `BarreraClientesExternos` las miran.
- **En los correos del disparador (19/11/26, caso 42154/0)**: «Cambio de Vendedor» y «Cambio de Dirección» pintan «Dirección, Dirección 2»
  (`Scripts/Issue874_trgClientesUpd_Direccion2.sql`, vuelta atrás `…_ROLLBACK.sql`). En el alta la columna aún es NULL en el INSERT: antes de
  guardar la ficha, `Clientes.Direccion2EnSesion.Poner` (vía `GestorClientes.PonerDireccion2EnSesion`) deja la Dirección 2 en el contexto de la
  sesión (`sp_set_session_context`, clave `Direccion2Alta:{empresa}|{cliente}|{contacto}`) con la conexión abierta a mano (misma sesión que el
  INSERT; en el alta con entrega, la de la transacción) y la borra al acabar; el disparador usa esa clave antes que `i.Direccion2`. Nunca
  rompe el alta (ELMAH una vez). Para la modificación (corte 2) vale el mismo mecanismo: poner la nueva antes del SaveChanges.
- **Dirección de entrega distinta en la misma alta (19/11/26, Carlos)**: `ClienteCrear.DireccionEntrega` (`DireccionEntregaCrear`, opcional; sin
  él, el alta de siempre): Direccion, DireccionVerificada, Numero, NumeroConfirmadoSinGoogle, TipoLugar + sus campos, CodigoPostal, Poblacion,
  Provincia, Ruta, Telefono, ComentariosRuta, ComentariosPicking. Solo en un cliente NUEVO con dirección fiscal (`AltaConDireccionEntrega.MotivoNoAdmitida`:
  con EsContacto, sin dirección, sin CP → 400). La segunda dirección pasa por el MISMO núcleo que la fiscal (`GestorClientes.ValidarDireccionAlta`:
  #499, «¿Qué es?» y número propio) y su 400 empieza por «Dirección de entrega: ». El contacto de entrega es un alta de contacto de las de siempre
  (`AltaConDireccionEntrega.ContactoDeEntrega` + `PrepararClienteCrear` con el contacto siguiente reservado): hereda NIF, nombre, estado, forma y
  plazos, IBAN (CCC), vendedores, días de servir y las MISMAS personas de contacto (comunes); no los Comentarios generales ni el origen. En UNA
  transacción (`AbrirTransaccionAlta`; lo que lee por otra conexión se lee antes del primer guardado): principal, entrega y `ContactoDefecto` del
  principal = el de entrega (ContactoCobro/Bonificacion siguen en el principal). Se publican los dos a Odoo (primero el principal), cada uno con su
  Dirección 2. Respuesta: la ficha del principal + `ContactoEntrega` (solo si se creó). Un CP nuevo compartido por las dos se crea una vez.
  Nesto: casilla «La entrega es en otra dirección» en «Datos generales» (`BloqueDireccionAlta`, el mismo bloque que la fiscal). NestoApp: issue gemela.
- **CP del alta solo de Google (19/11/26)**: en Nesto, al CREAR, el código postal no se teclea nunca salvo que Google no lo dé (novedad 482); en la
  modificación sigue como estaba. La API NO comprueba en el POST que el CP case con la dirección de Google (solo la pantalla; NestoApp sin cambios).
- **Dirección completa visible (NestoAPI#879, novedad 1320, 19/11/26)**: LA REGLA (pura) `DireccionCompletaCliente.Componer` = Dirección + «, » +
  Dirección 2 (sin ella, la Dirección; SIN truncar: es para pantalla; la de la etiqueta sigue siendo `DireccionEnvioCliente`). Campo aditivo
  `direccionCompleta` (solo lectura, el PUT lo ignora; `direccion` no cambia) en `ClienteDTO` de GET api/Clientes (las tres búsquedas y el cliente
  por empresa/cliente/contacto) y en `DireccionesEntregaClienteDTO` de GET PlantillaVentas/DireccionesEntrega. Las listas leen la Dirección 2 en
  UNA consulta por empresa (`Direccion2ClienteSql.LeerDeClientes`, IN por lotes de 500); sin columnas o si falla, = Dirección. Nesto la pinta en
  el selector de clientes (y su selector de entrega), la cabecera del detalle del pedido y la lista de la ficha (`DireccionParaMostrar`).
- **Entrega por defecto de un cliente que ya existe (NestoAPI#879 corte 3)**: facturación = ficha con ClientePrincipal; entrega por defecto =
  `ContactoDefecto` de la principal (`ReglaContactoDefecto`, pura). `GET api/Clientes/ContactoDefecto?empresa=&cliente=` → { Empresa, Cliente,
  ContactoFacturacion, ContactoDefecto } (404 sin cliente). `PUT api/Clientes/ContactoDefecto` { Empresa, Cliente, Contacto } (`[Authorize]`, sin
  grupo, como PUT api/Clientes): contacto del cliente y activo (400 de usted si no; 404 sin cliente), escribe ContactoDefecto (+Usuario) en las
  principales ACTIVAS y una fila en Modificaciones (Tabla `ClienteContactoDefecto`) en una transacción; si ya lo era, 200 con `Cambiado` false y
  nada escrito. No cambia la principal. Nesto: pestaña «Direcciones» de la ficha (ClienteComercial). OJO: hoy Nesto NO propone ese contacto al
  elegir cliente para un pedido (el selector pide el principal); cambiarlo está pendiente de decisión.
- **Dirección 2 en todos los destinos (19/11/26, Carlos «adelante con todo»)**: etiquetas y envíos = `DireccionEnvioCliente` (paradas de notas
  de entrega y de cobro de la 14 —`ServicioParadasNotaEntrega.ConstruirEnvio`, `DestinoNotaEntrega.Direccion2`—, etiqueta de recogida sin parada);
  pantallas, correos y PDF = `DireccionCompletaCliente` (packing de Ariadna y en PDF —el SP no se toca: la API completa por empresa del pedido—,
  correo de pedido/presupuesto, dirección de ENTREGA de factura/albarán/pedido/nota/ticket vía `IServicioFacturas.LeerDireccion2Cliente`, inscritos,
  correo de clientes nuevos, facturación de tienda, aviso de cambio de contacto). Aditivos: `RecogidaSolicitadaDTO.Direccion2/DireccionCompleta`,
  `ComprobacionRecogidaImprevistaDTO.DireccionCompleta`, `AlquilerCabeceraDTO.Direccion2Cliente`, `ResumenPedidoVentaDTO.direccionCompleta` (+contacto).
  Listas: `DireccionCompletaCliente.RellenarPorEmpresa` (una lectura por empresa). Sin columnas o sin Dirección 2, lo de siempre.
- **Corte 2: al MODIFICAR (19/11/26)**: GET GetClienteCrear trae `TipoLugar` y sus campos descompuestos (`Direccion2Cliente.Descomponer`, la inversa
  de Componer; lo que no casa, «Otro» con el texto) + `Direccion2` (solo lectura). PUT: `Direccion2Cliente.ParaModificar` —con tipo, Componer (la
  regla del alta, se valida siempre); `QuitarDireccion2` = borrar; sin nada = NO TOCAR (NestoApp y Nesto viejos); se exige solo si la Dirección
  CAMBIA y `ExigirDireccion2Alta` = 1—. La nueva va a la sesión (`Direccion2EnSesion`) antes del SaveChanges (correo del disparador) y se escribe
  antes de publicar a Odoo (la modificación publica siempre). Nesto: «¿Qué es?» también al modificar (sin tipo elegido, ni aviso ni envío).
- **Portal, bloque o escalera en un piso (sugerencia 1716, Reina; Carlos 17/12/26: en Nesto, API y NestoApp)**: campo OPCIONAL `Portal`
  (null = no hay) en `ClienteCrear`, `DireccionEntregaCrear` (y su copia en `AltaConDireccionEntrega.ContactoDeEntrega`) y `CamposDireccion2`
  (GetClienteCrear lo trae descompuesto). Solo con «Piso»; con otro tipo se ignora. `Direccion2Cliente.Componer(…, portal)` (parámetro
  opcional al final, `TextoPortal`): «PORTAL 2, 1º D» si es solo un número o una letra; si lleva texto, tal cual en mayúsculas («ESC. B, 1º D»,
  «BQ 3 ESC A, 1º D»; sin comas ni «;» al final). Sin portal, EXACTAMENTE lo de antes; máximo 100 en total, como siempre. `Descomponer`
  (`DescomponerPisoConPortal`): prueba cada «, » desde la ÚLTIMA y vale la primera que recompone el mismo texto; «PORTAL 2» vuelve como «2»;
  ningún trozo de delante puede empezar como un piso («1º D, ENTRADA POR DETRÁS» sigue siendo piso y puerta). Ambigüedad que queda: una
  Dirección 2 de piso guardada ANTES con una coma y delante algo que no empieza como un piso numérico («BAJO A, ESCALERA 2») se lee con portal «BAJO A»; al
  guardar sin tocar sale el mismo texto. Sin columnas nuevas ni scripts. Casos de test (los MISMOS en el espejo de Nesto):
  `Direccion2ModificarTests.Portal_*`. Odoo, etiquetas y correos no cambian: siguen leyendo la Dirección 2 compuesta.
- **Fiscal (bloque 4a, Carlos 19/11/26)**: `DireccionCompletaCliente.ParaFiscal` = la completa si cabe ENTERA en 200 (CabFacturaVta.DireccionFiscal);
  si no, la Dirección sola. Solo en facturas que se emiten desde hoy (`ServicioFacturas` al guardar los datos fiscales); una factura emitida no
  cambia (la guardada se pinta tal cual; la antigua sin datos guardados, de la ficha SIN Dirección 2). También en pedido/albarán/proforma (fiscal
  de la ficha), PDF del 347 y mandato SEPA (DireccionDeudor). Verifactu no manda dirección (solo NIF y nombre). Rectificativas copian la de la original.
- **Tienda online y Aplázame (bloque 4b, 19/11/26)**: aditivos `DireccionCompleta` en GET api/Pedidos/Cliente/Direcciones
  (`DireccionEntregaClienteDTO`) y `direccionCompleta` en el ClienteDTO del login de la tienda (`direccion` no cambia en ninguno). Checkout de
  Aplázame (app #663 y pago a plazos #864): la calle (`street`) = `ConstructorCheckoutAplazame.Calle`, con la Dirección 2 si cabe ENTERA en 100
  (`LONGITUD_CALLE`, tope prudente: el código no tenía ninguno); si no, la Dirección sola.
- **Devueltos (seguridad, 19/11/26)**: GET Devueltos, Reenviar, Abonar y HaVuelto dan 403 a un token de cliente de la tienda
  (`ValidadorAccesoCliente.EsClienteTienda`). Empleados y vendedores, como antes.
- **Pedidos de la tienda online: `address2` y `company` (NestoAPI#878, parte del importador, Carlos 26/11/26)**: el importador de pedidos web está en
  NESTO (`CanalesExternos/CanalExternoPedidosPrestashop.TransformarPedido`), no en la API: hoy mete `address2` como una línea suelta en los comentarios
  y lo pega a la calle de la etiqueta (`pedidoExterno.Direccion = address1 + " " + address2`, que «Crear etiqueta» copia tal cual al envío pendiente);
  `company` no se usa. NADIE en la API lee la dirección de los comentarios. En la API: LA REGLA (pura) `Direccion2PedidoTienda`
  (`Infraestructure/Clientes/Direccion2PedidoTienda.cs`): `Componer(address2, company)` → {Direccion2 en mayúsculas, ≤ 100; con company no contenida
  en address2 (sin tildes ni mayúsculas) «… · RÓTULO: COMPANY» o, sin address2, «LOCAL · RÓTULO: COMPANY»; TipoLugar «Local» con company, si no null:
  nunca «Piso»}; `LineaComentario` («DIRECCIÓN 2: …») y `LeerDeComentarios` (tolerante: tildes, mayúsculas, espacios; la primera no vacía). GET
  ParaAgencia (`GestorPedidoParaAgencia.Montar`) trae aditivos `Direccion2Pedido` y `TipoLugarPedido` de esa línea, APARTE de la ficha (la del 31517 no
  es la dirección de entrega: no se mezcla con `ClienteFicha.Direccion`). «TOTAL PEDIDO:» no cambia.
  Falta en Nesto (CanalesExternos): (1) en los comentarios, sustituir la línea suelta de `address2` por la línea «DIRECCIÓN 2: …» con lo compuesto
  (gemela C# de `Componer`, o la misma regla copiada con sus pruebas); (2) `pedidoExterno.Direccion` = solo `address1` y la Dirección 2 al envío con la
  regla de `DireccionEnvioCliente.Componer` (Dirección + «, » + Dirección 2 si cabe en 80; si no, delante de las Observaciones); (3) opcional: que
  Agencias pinte `Direccion2Pedido` del DTO al abrir un pedido web.

### Cliente que cambia de forma fiscal: su número anterior y los «clientes equivalentes» (NestoAPI#876 cortes 1 y 2, 26/11/26)
- Origen `CAMBIO-FISCAL` (OneShot del 17/11, EsLead 0): cliente que ya lo era y factura con otra razón social o NIF; número nuevo. Fiscalmente otro
  cliente; comercialmente el mismo. NADA fiscal ni contable se hereda (facturas, extracto, deuda, remesas, 347, Verifactu, riesgo).
- Dato: `dbo.ClientesAnteriores` (Empresa, Cliente, ClienteAnterior, Fecha, Usuario; PK Empresa+Cliente, CHECK distinto; fuera del EDMX,
  `Scripts/Issue876_ClientesAnteriores.sql`). Sin la tabla: el alta no lo pide ni guarda nada, la ficha da null (como antes).
- Alta (`POST api/Clientes`, `ClientesController.ClienteAnterior.cs`): `ClienteCrear.ClienteAnterior`. LA REGLA (pura) `ReglaClienteAnterior`
  (`Infraestructure/Clientes/ClientesAnteriores.cs`): con CAMBIO-FISCAL es obligatorio (400 «Con el origen «Cambio de forma fiscal» indique el número de
  cliente que tenía antes…»), tiene que existir en la empresa (400 «No existe el cliente 99999 en la empresa 1…») y no puede ser él mismo (alta de un
  contacto: 400); sin ese origen, 400. Mismo NIF: solo aviso. Se guarda DESPUÉS del alta (como el origen; si falla, ELMAH y el cliente queda), con
  fila en Modificaciones (Tabla `ClientesAnteriores`). Respuesta: `Cliente.ClienteAnterior` y `AvisoClienteAnterior` (NotMapped, solo si hay).
  Ficha: `ClienteDTO.ClienteAnterior` en GET api/Clientes (un cliente) y `ClienteCrear.ClienteAnterior` en GetClienteCrear. El PUT no lo toca.
- Pieza única (corte 2) `IClientesEquivalentes.De(empresa, cliente)` → el cliente y sus anteriores en cadena, del más reciente al más antiguo, sin
  relleno (`ClientesEquivalentes`: todos los enlaces de la empresa en una lectura, caché de 5 min, `Invalidar()` al guardar; sin tabla o si falla,
  solo el cliente, ELMAH una vez; LA REGLA `ReglaClientesEquivalentes.Cadena`: sin ciclos, tope 20 saltos). SIN CONECTAR todavía: plantilla de venta y
  rapports (corte 3) y sugerencias de llamadas, fechas de compras y embudo (corte 4) la usarán; nunca lo fiscal.

### Cliente que cambia de forma fiscal: copiar sus condiciones y pasar sus pedidos (NestoAPI#876, corte nuevo, Carlos 26/11/26)
- Va ENCIMA de los cortes 1 y 2 (sección anterior): la misma `dbo.ClientesAnteriores` (una fila por cliente nuevo; el script, que ya enlaza
  42178 ← 37283, también pasa a la forma definitiva una tabla creada con la forma provisional de la mañana del 26/11) y un solo acceso a ella,
  `RepositorioClientesAnterioresSql` (la copia usa su SQL dentro de su transacción; `ServicioCambioFiscal` mira la tabla y guarda el enlace de
  PasarPedidos por él). Las consultas comerciales siguen sin heredar nada.
- Carlos: «al crear un cliente porque otro ha cambiado los datos, se copian todos los datos; así, aunque se recalcule un pedido al pasarlo al cliente nuevo,
  no cambia nada… Si algún dato el usuario pide no copiarlo, al recalcular sí que va a cambiar». LA REGLA (pura) `ReglaCopiaCambioFiscal.Planificar`
  (`Infraestructure/Clientes/CambioFiscal/CopiaCambioFiscal.cs`), por bloques (`BloquesCambioFiscal`): `Comercial` (estado —no si el anterior está de baja—,
  vendedor y VendedoresClienteGrupoProducto), `Fiscalidad` (SOLO Clientes.IVA; uno sin IVA no se copia: iría a la empresa espejo), `CondicionesPago`
  (CondPagoClientes: se quitan las del nuevo que el anterior no tiene y se ponen las suyas; aviso si la forma necesita cuenta y el nuevo no tiene CCC: el
  IBAN y el mandato NUNCA se copian), `Descuentos` (filas de DescuentosProducto del cliente, sin las caducadas; misma clave —producto, familia, grupo,
  subgrupo, filtro, proveedor, contacto, cantidad mínima— ya en el nuevo: no se duplica y, si vale distinto, no se toca y se avisa), `Ofertas`
  (OfertasPermitidas propias, sin caducadas ni repetidas) y `Ficha` (comentarios solo si el nuevo no tiene, días de servir, ruta, periodo de
  facturación, NoComisiona, MantenerJunto). Cada ficha viva del nuevo copia de la del MISMO contacto en el anterior o, si no la hay, de su principal;
  descuentos y ofertas con contacto NULL siguen NULL y los de un contacto que el nuevo no tiene, no. Idempotente (una segunda pasada no hace nada).
- Enlace (`ReglaCopiaCambioFiscal.DecidirEnlace`): vale si consta en ClientesAnteriores; si no consta nada y el nuevo tiene origen CAMBIO-FISCAL
  (ClientesOrigen), se crea al copiar o pasar pedidos; si no, o si consta con OTRO anterior, 409 `{Message, Codigo: "NO_ES_CAMBIO_FISCAL"}`. Permisos
  (`MotivoSinPermiso`): Administración, Dirección, Informática y el vendedor del anterior o su jefe de equipo (`VendedoresEquipoString`); cliente de la tienda 403.
  Los tres (Previa, Copiar, PasarPedidos) llevan `[Authorize]` desde el 27/11/26 (sin token, 401): el único llamante es Nesto
  (`Modulos/Cliente/CambioFiscalService.cs`, siempre con `ConfigurarAutorizacion`); NestoApp y TNV no los llaman. Los permisos de dentro, igual.
- `GET api/Clientes/CambioFiscal/Previa?empresa=&clienteAnterior=&clienteNuevo=` (solo lectura) → `CopiaCambioFiscalDTO` {Enlazados, SeEnlazaAlCopiar,
  MotivoNoSePuedeCopiar, Bloques [{Bloque, Nombre, Anterior[], Nuevo[], Cambios[], Avisos[], HayCambios}], PedidosPendientes [{Pedido, Contacto, Fecha,
  Importe (base de lo pendiente), Total, Lineas, TienePicking, Pickings, NotaEntrega, SePuedePasar, Motivo}], Mensaje}. Pendiente = líneas -1..1 con
  cantidad y sin albarán; «se puede» con la regla de CambiarCliente con el picking admitido (envío de agencia, efectos o tarjeta lo paran).
- `POST api/Clientes/CambioFiscal/Copiar?ensayo=true` {Empresa, ClienteAnterior, ClienteNuevo, Bloques? (null = todos)}: ensayo por defecto. De verdad,
  en UNA transacción ADO (`RepositorioCambioFiscalSql`, applock `ClienteCambioFiscal:{empresa}:{nuevo}`, datos releídos dentro; otro a la vez → 409
  `OCUPADO`): enlace si falta, el plan y UNA fila en Modificaciones (Tabla `ClienteCambioFiscal`, Anterior «empresa|anterior → nuevo», Nuevo = JSON
  con bloques y cambios). Sin nada que copiar ni enlace que crear, no escribe nada. Si cambia la ficha, publica cada contacto a Odoo
  (`PublicarClienteSincronizar`, como el PUT); si Odoo falla, queda copiado y lo dice en Avisos. Sin la tabla, 503.
- Alta (`POST api/Clientes`): `ClienteCrear.ClienteAnterior` con las validaciones de los cortes 1-2 (`ReglaClienteAnterior`: con CAMBIO-FISCAL,
  obligatorio; existe; no es él mismo; sin ese origen, 400; mismo NIF, solo aviso) y, además, `CopiarDelAnterior` (lista de bloques; vacía = todos;
  null = no copiar, como hoy; sin ClienteAnterior o con un bloque que no existe, 400). Tras crear: el enlace (`GuardarClienteAnteriorTrasAlta`) y, si
  se pide, el MISMO Copiar (`TrasAltaCambioFiscal`). Nunca rompe el alta: la respuesta (Cliente) trae `ClienteAnterior`, `AvisoClienteAnterior`,
  `CopiadoDelAnterior` (lo copiado) y `AvisoCopiaClienteAnterior` (por qué no se copió, o los avisos de la copia). OJO: la ficha que devuelve el alta es
  la de antes de copiar (relean el cliente).
- `POST api/Clientes/CambioFiscal/PasarPedidos?ensayo=true` {Empresa, ClienteAnterior, ClienteNuevo, Pedidos[], CreadoSinPasarValidacion?}: mismo enlace y
  permisos; pedido a pedido por el `CambiarCliente` de SIEMPRE (`PedidosVentaController.CambiarClienteDelPedido`, un controller y un contexto por pedido),
  al mismo contacto si el nuevo lo tiene o a su principal → {Ensayo, Pedidos [{Pedido, Pasado, TeniaPicking, SinCambiosDeImportes, Codigo
  (NO_EXISTE, NO_ES_DEL_CLIENTE_ANTERIOR, CAMBIO_CLIENTE_CON_PICKING_CAMBIA, NO_SE_PUEDE, ERROR), Mensaje, Cambios, Avisos}], Pasados, Rechazados}.
  Con picking, la regla nueva de `docs/claude/pedidos-venta.md` (solo si no cambia nada).
- Nesto (pendiente): en el asistente del alta con origen «Cambio de forma fiscal», pedir el cliente anterior, llamar a la Previa y enseñar una casilla
  por bloque (marcadas) con Anterior/Nuevo/Cambios/Avisos → `CopiarDelAnterior`; después, la lista de pedidos pendientes con casillas (ensayo primero
  para enseñar qué cambiaría; los de picking que cambiarían, sin casilla y con el porqué) → PasarPedidos. En la ficha, botón «Copiar del cliente
  anterior» (Previa + Copiar con los bloques marcados). NestoApp: lo mismo en su alta de cliente (issue gemela); sin pantalla nueva en la ficha.

### Fichas duplicadas y clientes equivalentes por la API; el extracto y los rapports juntos (NestoAPI#876, Carlos 27/11/26)
- Caso: personas dadas de alta dos veces (mismo NIF; las destapó el control de NIF de Verifactu). El 26/11 se dejó una ficha viva por persona (la
  otra, Estado -1 y motivo «Duplicado») y `Scripts/OneShot_20261126_ClientesDuplicados_Enlazar.sql` enlazó 9 pares en `dbo.ClientesAnteriores` (la
  viva apunta a la duplicada; tres fichas, encadenadas: 39570 → 14315 → 5868). Desde hoy, sin script: la MISMA tabla, «Duplicado» o «CambioFiscal».
- Motivo y comentario: `Scripts/Issue876_ClientesAnteriores_Motivo.sql` (columnas `Motivo varchar(20)` con DEFAULT 'CambioFiscal' —el alta y la copia
  de #876 no lo mandan— y `Comentario nvarchar(255)`; rellena las de antes: Usuario «Duplicado…» → Duplicado, el resto CambioFiscal). Sin el script
  todo funciona igual: el motivo y el comentario solo quedan en Modificaciones y el GET los da null.
- LA REGLA (pura) `ReglaEnlaceEquivalentes.Decidir` (`Infraestructure/Clientes/EquivalenciasClientes.cs`): 400 si falta alguno, son el mismo o el
  motivo no es ninguno de los dos (tolera «duplicado», «Cambio fiscal», «CAMBIO-FISCAL»); 404 si no existe alguna; 200 `YaEstaba` (sin escribir) si
  la otra ya está en la cadena del cliente; 409 `CICLO` si la cadena de la otra llega a la del cliente (al revés, o las dos a una misma ficha) o la
  del cliente no termina; si el cliente ya tiene anterior, ENCADENA (A → B y se pide A → C: B → C), como el script. Avisos sin impedir: con
  Duplicado, NIF distintos (normalizados) o la otra aún de alta; con CambioFiscal, el mismo NIF; si la otra ya era el anterior de otra ficha (rama).
- `POST api/Clientes/Equivalentes` {Empresa?, Cliente (la que queda), ClienteAnterior (la otra), Motivo, Comentario?} → `ResultadoEnlaceEquivalenteDTO`
  {Empresa, Cliente, ClienteAnterior, Motivo, Cambiado, YaEstaba, EnlaceCliente, EnlaceClienteAnterior, Encadenado, Mensaje, Avisos[], Fichas[]};
  errores `{Message}` (409 con `Codigo` CICLO u OCUPADO —otro enlazó el mismo cliente a la vez—; 503 sin la tabla). Escribe en UNA transacción ADO
  la fila (solo si el cliente aún no tiene anterior) y la de Modificaciones (Tabla `ClientesAnteriores`, «26815: sin anterior» → «26815: 8244
  (Duplicado; comentario)»), e invalida la caché de `ClientesEquivalentes`.
- `GET api/Clientes/{empresa}/{cliente}/Equivalentes` → `ClientesEquivalentesDTO` {Empresa, Cliente, Fichas [{Cliente, Nombre, Estado (de la
  principal), Activa (algún contacto con Estado ≥ 0), Nif, EsLaConsultada, ClienteAnterior, Motivo, Comentario, Usuario, Fecha}]}: el GRUPO entero
  en los dos sentidos (`ReglaClientesEquivalentes.Grupo`: el consultado primero y luego desde la ficha más reciente; tope 50). 404 si no existe;
  sin la tabla, solo la ficha.
- `DELETE api/Clientes/{empresa}/{cliente}/Equivalentes/{clienteAnterior}`: deshace SOLO esa fila (404 si no es exactamente ese enlace), con rastro.
- Permisos (los de #876, `MotivoSinPermisoCambioFiscal`): POST y DELETE, Administración, Dirección, Informática y el vendedor de la otra ficha
  (ClienteAnterior) o su jefe de equipo; el GET, cualquier usuario de dentro. Cliente de la tienda, 403 en los tres. `[Authorize]` en los tres.
- `IClientesEquivalentes.Todas` (nuevo, junto a `De`): el grupo en los dos sentidos. Conectado SOLO EN LECTURA y solo si se pide
  (`incluirEquivalentes=true`, por defecto false: Nesto, NestoApp y TNV no cambian; `ConsultaConEquivalentes`, si falla, solo el cliente):
  `GET api/ExtractosCliente?cliente=` (lo pendiente) y `?empresa&cliente&tipoApunte&fechaDesde&fechaHasta` (movimientos; cada uno dice su ficha en
  `cliente`); `GET api/SeguimientosClientes?empresa&cliente&contacto` y `GET api/SeguimientosClientes/Resumen?empresa&cliente&contacto` (de las
  otras fichas, TODOS sus contactos: los números de contacto de una duplicada no tienen por qué coincidir). NO lo miran: DeudaVencida, SaldoAFavor,
  liquidar, cobros, remesas, riesgo ni el 347.
- 347: por número de cliente, no por NIF (`ExtractosClienteController.MovimientosModelo347`: `e.Número == cliente`, en la empresa pedida); el NIF
  solo se comprueba en GetModelo347. Dos fichas duplicadas con el mismo NIF salen como dos certificados. Sin cambiar (decisión pendiente de Carlos).
- En Nesto ya está (bef1d68d, 27/11/26, versión 1.10.69.0): pestaña «Fichas equivalentes» en la ficha para verlas y enlazarlas, y la casilla «Incluir fichas equivalentes» en Extracto y Rapports.

### Origen del cliente: campaña (lead) o canal (NestoAPI#848, 09/11/26)
- `dbo.OrigenesCliente.EsLead` (DEFAULT 1): 1 = campaña (META-HARMONIA-0926…: hay que llamarlo), 0 = canal (WEB, AMAZON, TIENDA-REINA,
  TIENDA-ALCOBENDAS, CURSOS: solo un dato para medir). `Scripts/Issue848_OrigenesCanal.sql` ANTES de la API (la API lee la columna).
- Los de canal NO son leads: `SQL_LEADS` filtra `o.EsLead = 1` y `ReglasLeadsCampana.PendienteDeLlamar` los descarta (job
  `leads-sin-llamar`, sugerencias de contacto); `POST api/Clientes/Origenes/ImportarLeads` con uno de canal → 400. A Odoo
  (`nesto_sync`) el origen solo viaja desde el importador de leads, así que los de canal no llegan.
- Propuesto por usuario (dato, no código): ParametrosUsuario «OrigenClientePorDefecto» (empresa 1; fila del usuario o «(defecto)»,
  vacía = sin propuesta; no se crea fila al leer). `GET api/Clientes/Origenes` marca `PropuestoParaElUsuario`; Nesto lo preselecciona en el alta.
- **Leads de Meta: la ficha nueva nace con vendedor ASH (Carlos 02/12/26, lead 42197 «S/V → MRM»)**: «Todos los clientes de LeadsMeta tienen que
  crearse con vendedor ASH. Así el vendedor no recibe correo, no tiene que hacer nada.» `ImportadorLeadsMeta.PrepararAlta` (núcleo común del
  fichero y de Graph, `ImportadorLeadsMetaGraph`) pone SIEMPRE `VendedorEstetica = Constantes.Vendedores.VENDEDOR_LEADS` («ASH», Alberto Sancho),
  con CP válido, sin CP o con un CP que no existe; el CP sigue dando población, provincia y ruta. «Estos clientes no tienen peluquería»: nacen
  con `Estetica` = true, `Peluqueria` = false y `VendedorPeluqueria` = null (el del CP ya no se copia), así que el alta no crea fila en
  VendedoresClienteGrupoProducto (`GestorClientes.CrearCliente` solo la crea con Peluqueria). `trgClientesUpd` (según
  `Scripts/Issue874_trgClientesUpd_Direccion2.sql`) solo rellena esa tabla desde VendedoresCodigoPostalGrupoProducto cuando CAMBIA el CP de
  una ficha existente (join con `deleted`), no en el alta; si alguien corrige luego el CP de un lead, el disparador sí le pondrá el vendedor
  de peluquería de ese CP. Sin CP el motivo ya no habla del vendedor
  general («se da de alta sin código postal»). Los leads que YA eran clientes (parecido por teléfono/correo, repetidos, ya importados)
  conservan su vendedor. Consecuencia: el aviso de lead nuevo, el recordatorio de `leads-sin-llamar`, las sugerencias de contacto (cartera
  por `Clientes.Vendedor`) y el vendedor que viaja a Odoo pasan a ser los de Alberto para TODAS las provincias (fuera de Madrid, Toledo y
  Guadalajara, el vendedor de la zona ya no se entera del lead nuevo; Dirección en copia solo en zona centro o, en el de 24 h, si ASH no tiene
  jefe en EquiposVentas). Además, el disparador `trgClientesUpd` no manda el correo «Cambio de Vendedor» cuando el Usuario de la ficha es
  «LeadsMeta» (`Scripts/OneShot_20261202_trgClientesUpd_SinCorreoLeadsMeta.sql`, lanzado el 02/12/26).

### Embudo de Odoo: bloque diario (11/11/26)
- Job `embudo-bloque-diario` TODOS los días (también fines de semana y festivos, a propósito) a las 7:00 de Madrid
  (`EmbudoBloqueDiarioJobsService`): el siguiente bloque NV-AAAA-MM-NN (NN vuelve a 01 cada mes) de 50 por `ServicioEmbudoClientes.Republicar`
  (el mismo camino que `POST api/Clientes/Sync/Republicar`: ensayo y, si llena el bloque, de verdad). Si hoy ya hay un bloque, no lanza.
  Sin tabla o si falla la consulta o el lanzamiento → no lanza, ELMAH y campana a Dirección. Menos de 50 pero alguno → lanza con
  los que haya, sin aviso (agotada la cola entran unos 45 al mes); ninguno → no lanza, solo ELMAH. Interruptor: ParametrosUsuario «(defecto)»
  `EmbudoBloqueDiario` = 1 (sin la fila, apagado) y tamaño `EmbudoTamanoBloque` (sin fila o no válido, 50; tope 100 por Office 365, se recorta y se
  registra); los crea `Scripts/EmbudoBloqueDiario_Interruptor.sql` (encendido, 50). Se ven y cambian con GET/PUT
  `api/Clientes/Embudo/Configuracion` (Dirección/Informática; Usuario2 + fila en Modificaciones). El lanzamiento a mano sigue topado en 50. Orden (manual y job, el mismo `SqlCandidatos`, 11/11/26): los más
  recientes primero (último pedido DESC; luego los que nunca compraron por FechaAlta DESC), los antiguos al final (rebotan más).
  **Solo dormidos (Carlos 17/11/26)**: entran únicamente los que nunca han comprado o con último pedido de hace más de
  `RepositorioClientesEmbudoSql.ANIOS_SIN_COMPRAR` (2) años (`@dormidoDesde`), también los de origen AMAZON/WEB. Sin ese filtro los bloques
  NV-2026-11-03..08 metieron 325 clientes vivos; Carlos los saca de `ClientesEmbudo` con `Scripts/OneShot_20261117_Embudo_SacarClientesVivos.sql`.
- **Numeración (18/11/26)**: un número ya usado no se repite aunque el bloque se borre de `ClientesEmbudo` (Odoo agrupa por el nombre, también lo archivado): el job apunta el último
  lanzado en ParametrosUsuario «(defecto)» `EmbudoUltimoBloque` (sin rastro en Modificaciones; sin fila, solo el registro) y `SiguienteBloque` nunca numera por debajo.
  `BLOQUES_QUEMADOS` = NV-2026-11-08 (el 17/11 se borraron 03-08 y el del 18/11 repitió el 03; desde el 19/11 sigue en el 09).
- Job `embudo-ajuste-ritmo` 6:45 Madrid (**APAGADO desde el 17/11/26**: solo actúa con ParametrosUsuario «(defecto)» `EmbudoAjusteRitmo` = «1»; sin fila, nada. Se apagó al pasar a solo dormidos: la recomendación de Odoo se calculó con clientes vivos; Odoo tampoco calcula. Encender con ~5 tandas de dormidos) (Odoo calcula a las 4:30 UTC; 404 = sin cálculo aún: nada, sin aviso) (`EmbudoAjusteRitmoJobsService`): GET {OdooEmbudoRitmoUrl}/nv/embudo/recomendacion con cabecera
  `X-NV-Clave` = OdooEmbudoRitmoClave (las dos en secretos.config; sin ellas, nada ni aviso). Reglas puras `ReglasRitmoEmbudo`: escalones
  50 → 75 → 100 (tope 100); «subir» un escalón si hace 7 días del último cambio (`EmbudoTamanoBloqueFecha`, también el PUT) y el dato
  (calculadoEl) tiene menos de 8, sin pasar de escalonRecomendado; «bajar» un escalón en el acto; «parar» apaga el interruptor;
  dato viejo/ilegible/403/red → nada y aviso a Dirección una vez al día (`EmbudoRitmoUltimoAvisoFallo`). Cada cambio: Modificaciones
  con motivo y cifras de Odoo + campana. La última recomendación (`EmbudoRecomendacion*`) sale en GET Configuracion. «subir» exige además el DKIM de Office 365
  publicado (`IComprobadorDkim`, DNS de selector1._domainkey.nuevavision.es; hoy NO existe): si no, no sube y avisa como mucho 1 vez/semana.
- **Orígenes AMAZON y WEB (Carlos 16/11/26)**: además de los del vendedor NV, `SqlCandidatos` añade los clientes con origen de
  `ServicioEmbudoClientes.ORIGENES_QUE_ENTRAN` (AMAZON, WEB; constante en código, EsLead = 0) sea cual sea su vendedor y su estado (algún contacto
  ≥ 0), SIEMPRE con alguna persona con correo y boletín (`EntraPorOrigen`; también con SoloConCorreo = false) y sin estar en `ClientesEmbudo`.
  Mismo orden y tope. Por SQL dinámico (sin ClientesOrigen o sin EsLead, como antes). La respuesta trae `Origenes` (cliente → origen) e `IncluidosPorOrigen`.

### Sugerencias de llamadas y ofertas vigentes (NestoAPI#866, 16/11/26)
- Siempre hay ofertas (bimestrales, de marca, campañas; Carlos 16/11/26): impulso SIEMPRE encendido salvo ParametrosUsuario empresa 1
  «(defecto)» `Rapports.ImpulsoOfertas` = 0/false/no/off/apagado (sin fila = encendido). Regla pura `ReglasImpulsoOfertasContacto`, después del
  modelo como el del cheque. Oferta = fila global de DescuentosProducto desde 1 unidad que «parece campaña» (fechas, audiencia o Campana, como
  `api/Campanas?soloCampanas`) o N+M de OfertasPermitidas con fechas, vigente con la regla única `Vigencia`, o SIN fechas y con `FechaModificación`
  de los últimos 90 días (`ReglasImpulsoOfertasContacto.DIAS_NM_SIN_FECHAS`, `CuentaOfertaNm`, 18/11/26: las bimestrales suelen cargarse sin fechas;
  su fecha de entrada, `FechaEntrada`, es esa FechaModificación y no tienen fin); de cada producto, la de más descuento
  (precio especial = 1 − precio/PVP; N+M = M/(N+M)). Caché 10 min; compras de la cartera en UNA consulta por vendedor (`ImpulsoOfertasContactoSql`,
  misma asignación que la cartera). Producto habitual = ≥ 2 días con compra en 12 meses; ciclo = mediana entre compras; puntuación: le toca > descuento > peso.
- Suben como mucho 5 al día detrás del cheque (Origen «Ofertas», prefijo «Compra el »), solo si su mejor producto ya le toca y no se habló con él
  desde que entró la oferta (en 14 días), ni intento < 2 días ni pedido < 6. Motivo: «Compra el 45929 (NOMBRE) cada 45 días y lleva 64 sin comprarlo; hoy
  tiene un 20 % de descuento (hasta el 30/11). No hablamos con él desde el 02/10.» («solo hasta» si caduca en ≤ 7 días, «oferta nueva» si entró hace ≤ 7).
- Motivo explicado (corte 2): las de Origen Probabilidad llevan detrás «Sobre todo porque …» con las 2 causas de más contribución positiva del LightGBM
  (`ExplicacionModeloContacto`, CalculateFeatureContribution de ML.NET 4.0.2; one-hot sumado por rasgo, plantilla por rasgo). Solo modelo general; si falla, sin ella.
- Datos (corte 3, `Scripts/Issue866_SugerenciasContactoOfertas.sql`, columnas opcionales fuera del EDMX): Origen, ProductosOferta (JSON de los 3 mejores en
  TODAS las sugerencias con alguno: grupo de control), y job `sugerencias-contacto-resultado` 3:25 Madrid: PedidoEn7Dias, PedidoConOferta, ImportePedido7Dias
  de las de hace 8-60 días (un UPDATE). Para decidir si se añaden rasgos de ofertas al modelo.

### App de clientes (TNV): lector y refresco del token (registros de IIS 25/11/26)
- Lector: `GetProducto(codigoBarras)` (solo ese; `BuscarPorCodigoBarras` y los flujos de almacén siguen preguntando siempre) descarta las
  fichas anuladas (Estado < 0 o null) si queda alguna viva (`ProductosController.CoincidenciasAConsiderarLector`, pura): una viva → esa, sin 409;
  varias vivas → 409 solo con ellas; todas anuladas → 409 con todas (8436538394380: 44967 anulado / 45931 vivo).
- Refresco: `api/auth/refreshToken` ya no corta a un mes de caducado el token: la ventana desde la caducidad son los mismos días que la
  absoluta desde el login (`Auth:DiasMaximosSesionTienda`, 90; `PoliticaRefrescoToken.VentanaDesdeCaducidadVencida`). 15 de 26 clientes
  echados tras un mes sin abrir la app no volvieron a entrar. Firma, absoluta y revalidación del cliente, igual; `refreshOAuthToken` no cambia.

### Ficha comercial: lo que la auditoría Nesto#644 dejó para la API (26/11/26)
- `PUT api/Clientes/ClienteComercial` (solo lo llama Nesto, ventana ClienteComercial; NestoApp usa `PUT api/Clientes`, no este). (15) Ya no hace
  `db.Entry(clienteDB).State = Modified` (escribía TODAS las columnas con lo leído): la entidad está seguida y EF solo escribe lo cambiado. El usuario
  de auditoría (ficha, fila de peluquería y motivo #716) = `UsuarioAuditoriaHelper.Resolver(User, cliente.usuario)` (el del DTO solo sin token), vía
  `AplicarCambiosClienteComercial(clienteDB, dto, usuarioAuditoria)` (con `ParaAuditoria`: nunca vacío).
- (7) Permisos (`ValidadorCambioClienteComercial`): `DatosPermisoClienteComercial.CambiaPais` (`CambiaElPais`: no vacío y distinto, sin relleno ni
  mayúsculas), `CambiaEstadoGrupo` (`CambiaElEstadoDelGrupo`: fila con estado distinto o la fila no existe) y `CreaFilaGrupo` (sin fila y llega vendedor:
  el destino también se comprueba contra el equipo) entran en la condición de `Evaluar`. Antes un vendedor raso cambiaba el país o el estado de
  peluquería de un cliente de fuera.
- (6) `VendedorGrupoProductoDTO.estado` pasa a `short?` (no viaja en el JSON si es null: los vendedores del pedido no lo tienen y Nesto lo lee como
  Short). `GestorComisiones.AplicarVendedorGrupo`: vendedor null = no tocar el vendedor; estado null = no tocar el estado. Al CREAR la fila, el estado que
  viene (sin él, VISITA_PRESENCIAL): el segundo PUT de Nesto (`PayloadEstadoPeluqueria`) ya sobra (inofensivo).
- (5) Copia vieja: `ClienteDTO.original` {estado, vendedor, pais, vendedorPeluqueria, estadoPeluqueria} (opcional, solo de entrada; `OriginalClienteComercialDTO`).
  LA REGLA (pura) `ReglaClienteComercialCambiado.Evaluar` (`Infraestructure/Clientes/ClienteComercialCambiado.cs`): por cada campo que el PUT CAMBIA (mismo
  criterio que al aplicarlo), si en la BD ya no vale lo de `original` → 409 `{ Message, Codigo: "CLIENTE_CAMBIADO", details: { campos, usuario, fecha } }`
  («La ficha del cliente 40445 la ha cambiado Aida a las 15:14 desde que usted la abrió (estado). Recárguela y vuelva a hacer los cambios.»; «el dd/MM a las…»
  si no es de hoy), después del 403 y antes de escribir nada. Lo que el PUT no cambia no cuenta. Textos null = vacío; estados de `original` a null no se
  comparan; sin fila de peluquería coincide con un original sin vendedor de peluquería. Quién y cuándo: `Clientes.Usuario`/`Fecha_Modificación` o los de la
  fila de peluquería, lo más reciente de lo que choca. Sin `original`, como antes. Nesto: mandar `original` con lo cargado (`ValoresComercialesFicha`) y tratar el 409.

### El IVA de la ficha por la API (Carlos 26/11/26; caso 42178, hasta hoy por script de sa)
- `PUT api/Clientes/{empresa}/{cliente}/Iva` {Iva} (`ClientesController.Condiciones.cs`, `ServicioCondicionesCliente`): solo un IVA que exista en
  ParametrosIVA de la empresa (`IVA_Cliente_Prov`; se guarda con sus mayúsculas; vacío —la empresa espejo— no vale aquí) → 400 de usted con los que hay.
  TODOS los contactos del cliente en una transacción con UNA fila en Modificaciones (Tabla `ClienteIva`, Anterior «1|42178: 0=G21, 1=G21», Nuevo
  «1|42178: E52»), y después cada contacto a Odoo como cualquier cambio de ficha (si falla, queda cambiado y lo dice en Avisos). Respuesta {Empresa,
  Cliente, Iva, Cambiado, Cambios [«Contacto 0: G21 → E52»], Avisos}; si ya lo tenían todos, Cambiado false y nada escrito. Administración, Dirección e
  Informática (403 de usted; cliente de la tienda, 403); 404 sin cliente. Los pedidos ya hechos no cambian (el IVA del pedido se recalcula al cambiarlo
  de cliente o al modificarlo). Los descuentos pactados del cliente: `docs/claude/precios-campanas.md`.

### Búsqueda de clientes: el contacto telefónico delante sin filtrar por vendedor (sugerencia 582 + PermitirVerClientesTodosLosVendedores, Carlos 27/11/26)

- `GET api/Clientes?empresa=&vendedor=&filtro=&contactoTelefonicoPrimero=true&vendedorTelefonico=` (opcional): si viene `vendedorTelefonico`, decide él si quien busca es telefónico (Vendedores.Estado 9) y se adelanta el contacto en estado 9; `vendedor` queda solo como filtro (vacío = todos). Sin él (o vacío), decide `vendedor`, como antes (Nesto ya publicado, NestoApp). Lo manda el SelectorCliente de Nesto en Rapports; el enrutado de las sobrecargas de `GetClientes`/`GetCliente` está probado en `ClientesControllerVendedorTelefonicoTests`.

### Búsqueda de clientes: el nombre del estado de cada dirección (Nesto#656 / NestoApp#303, sugerencia 1516 de Paloma, 30/11/26)

- Carlos 30/11/26: «Sí, en Nesto y en NestoApp, pero de forma discreta, en pequeño, que no ocupe mucho lugar». Con varias direcciones de un cliente, el
  estado solo se distinguía por el color del borde.
- `ClienteDTO.nombreEstado` (texto, ADITIVO; junto a `estado`, que sigue igual): el nombre del estado («Visita de comercial», «Escuela»…) de la tabla
  `dbo.EstadosCliente` (Empresa, Número, Descripción char(50) con relleno; fuera del EDMX). null si el estado no tiene fila (o la tiene en blanco) o si
  la tabla no se puede leer. Viaja en todos los caminos de `GET api/Clientes` (con vendedor, sin vendedor y `vendedorTelefonico`, `?empresa=&filtro=`
  —el de NestoApp y el del índice Lucene—, `?filtro=`, el cliente de la factura #544), en `GET api/Clientes?empresa=&cliente=&contacto=` (la carga de
  uno) y en `GET api/Clientes/PorTelefono`. La plantilla de NestoApp busca con el mismo `GET api/Clientes`.
- `Infraestructure/Clientes/NombresEstadoCliente.cs` (patrón de `ClientesDistribuidores`: lector que configura `Startup` con su propio contexto y
  `SqlQuery`, caché por empresa de 10 minutos): UNA lectura por empresa, con `.Trim()`. Se resuelve en memoria DESPUÉS de materializar la búsqueda,
  sin JOIN, para no tocar el plan de la consulta principal. Si la lectura falla, null, la búsqueda sale igual y ELMAH una vez por empresa y ventana de
  caché (el fallo también se cachea). Sin lector (las pruebas), null. Tests: `NombresEstadoClienteTests`, `ClientesControllerNombreEstadoTests`.
- Nesto: lo pinta en pequeño y gris el `SelectorCliente` a la derecha del número de cliente, colapsado si no llega (API antigua). El color del borde
  no cambia. NestoApp#303: leer `nombreEstado` del mismo JSON.

## Código postal de Google que no existe (incidencia 1540, 02/12/26)
- **El caso (01/12/26)**: alta en la avenida de Montecarmelo (Madrid). Google Places dio el **28949**, que no existe (es el **28049**); Nesto lo
  mandó tal cual (desde el 19/11 el CP del alta solo sale de Google) y `AsegurarCodigoPostal` (#821) lo CREÓ con ruta 00 y vendedor NV.
- **Decisión de Carlos**: no vale avisar y que el usuario corrija («va a dar a lo primero que vea si tiene prisa»): se crea con el CP bueno; si
  el de Google no existe, se mira en Correos. Correos no tiene API pública gratuita: la segunda fuente es **CartoCiudad** (IGN/CNIG, oficial,
  gratuito, sin clave, con los CP de Correos; CC BY 4.0). `reverseGeocode?lon=&lat=` → objeto con `postalCode` (204 sin cuerpo si nada);
  `candidates?q=dirección, población&limit=10` → lista (con `postalCode` y `provinceCode`; `[]` si nada). OJO: con el CP en el texto no encuentra nada.
- **LA REGLA (pura)** `ReglaCodigoPostalGoogle`: se contrasta solo si Google da CP, la dirección es de España (país vacío o ES) y el CP NO está
  en `CodigosPostales` (empresa por defecto). Segunda fuente da otro que SÍ tenemos y de la MISMA provincia (dos primeras cifras) → `Corregido`
  (se usa ese); el mismo → `ConfirmadoNuevo` (CP nuevo de verdad: como hoy); otro que no tenemos, de otra provincia, nada o no contesta →
  `SinContrastar` (como hoy, con rastro). Fuera de España, como hoy.
- **Núcleo único** `IResolvedorCodigoPostal` / `ResolvedorCodigoPostal` (nunca lanza; 3,5 s por pregunta y `HttpClient` de 3 s): primero por
  coordenadas si las hay, si no dan nada por la dirección (solo candidatos de la provincia del CP de Google). Fuente: `IFuenteCodigoPostal`
  (`FuenteCodigoPostalCartoCiudad`). Rastro en ELMAH: «[CP de Google corregido] 28949 → 28049, dirección «…» (según CartoCiudad…)» y
  «[CP de Google sin contrastar] 28949, dirección «…»: <motivo>. Se sigue con el de Google; revíselo a mano.» (el confirmado no deja rastro).
- **En el origen**: `GET api/Direcciones/Detalle` (Places pide ahora también `geometry`, datos básicos, misma tarifa) y `DesdeCoordenadas` (con
  las coordenadas del móvil) devuelven ya el CP bueno en `CodigoPostal` (y en `DireccionFormateada`) y, ADITIVO, `CodigoPostalGoogle` = el de
  Google cuando se ha corregido (null si no). Latitud/Longitud del DTO no salen en el JSON. Nesto, NestoApp y TNV no cambian.
- **La red** (mismo núcleo, por la dirección): `ComprobarDatosGenerales` con dirección verificada y CP inexistente (si se corrige, los datos —
  población, ruta, vendedor— salen del CP bueno; `RespuestaDatosGeneralesClientes.CodigoPostalGoogle`, aditivo) y `AsegurarCodigoPostal` (alta
  y modificación, y la dirección de entrega del alta): antes de crear un CP español verificado, se contrasta; si se corrige devuelve la fila
  existente (`EsNuevo` false, no se inserta) y la ficha se guarda con ese CP. En la red, la ruta y el vendedor del ALTA siguen siendo los que
  manda el cliente (los saca de `ComprobarDatosGenerales`, que ya corrige).
- Tests: `CodigoPostalGoogleTests` (regla, servicio con la fuente simulada —corrige, confirma, no contesta, tiempo agotado—, controlador, alta,
  modificación y regresión 28949 → 28049). Los tests antiguos de `GestorClientes` usan `ResolvedorCodigoPostal.Ninguno` (sin red).

### GetClienteCrear sin contacto o de un cliente que no existe: 400 y 404, no 500 (ELMAH 03/12/26)
- «No existe el cliente 1/41223/» y «1/4272/» (3 veces cada uno, Alfredo): Nesto 1.10.72.0 pide la ficha para proponer el móvil y el correo del
  cobro con tarjeta (sugerencia 1554, `PedidoVentaService.LeerContactoCobroTarjeta`) con el contacto del pedido todavía vacío. La
  `NotFoundException` de `GestorClientes.ConstruirClienteCrear` salía como 500 y a ELMAH. Ahora, como `GetCCCs`: sin empresa, cliente o contacto
  → 400 «Los parámetros 'empresa', 'cliente' y 'contacto' son obligatorios» (sin consultar); si no existe → 404 con el motivo (#283). No se
  resuelve al contacto principal: es la ficha de UN contacto (dirección, personas, CCC) que la plantilla y la modificación guardan como tal.
  Nesto ya trata cualquier no-200 como «sin datos». Tests `GetClienteCrear_*` en `ClientesControllerTests`.

## Correo de bienvenida que explica la app (NestoAPI#911, 03/12/26): SOLO PLANTILLA Y ENSAYO
Objetivo de la issue: que todo cliente nuevo se descargue la app (el 25/11 la tenían 58 de 1.695 clientes con pedido en 90 días). Hoy NO se manda
a ningún cliente: no hay job, ni disparador, ni interruptor.
- **Plantilla** `PlantillaCorreoBienvenida` (pura, `Infraestructure/Clientes/Bienvenida/CorreoBienvenidaCliente.cs`): tablas con estilos en línea
  (Outlook), modo claro y oscuro (`color-scheme`, `@media (prefers-color-scheme: dark)` y `[data-ogsc]` para Outlook.com), de usted, con tildes y
  sin precios ni el NIF. Cuenta cómo entrar tal y como funciona la app: correo + NIF/CIF + código de 6 cifras por correo (`api/auth/request-code`),
  sin contraseña; las ventajas de la issue; botón a Google Play con `EnlacesTienda.GooglePlay("correo_bienvenida")` (referrer UTM para Play
  Console); pie como el de los correos de vídeos (responder para la baja; los avisos de pedidos y facturas siguen). Texto prudente hasta que lo
  dé Marketing.
- **`GET api/Clientes/{empresa}/{cliente}/CorreoBienvenida?contacto=`** → el HTML (text/html) con el correo de la primera persona de contacto
  de la ficha (la principal si no se dice contacto). 403 si no es Dirección ni Informática; 404 si no existe.
- **`POST api/Clientes/{empresa}/{cliente}/CorreoBienvenida/Ensayo`** `{Para, Contacto}` → lo manda SOLO a `Para`, que tiene que ser una
  dirección `@nuevavision.es` (400 si falta, no es un correo, son varias o es de fuera), con «[ENSAYO]» en el asunto, sin copias ni CCO.
  Remitente `Constantes.Correos.TIENDA_ONLINE`, «El equipo de Nueva Visión». Devuelve `CorreoBienvenidaEnsayoDTO`: `Enviado`, `Para`, `Asunto`,
  `Cliente`, `Contacto`, `NombreCliente`, `EmailCliente`, `PuedeEntrar` (con la MISMA búsqueda del inicio de sesión,
  `ServicioGestorClientes.BuscarClientePorEmailNif`: ¿ese correo y el NIF de la ficha llevan a este cliente?) y `MotivoNoPuedeEntrar`,
  `DeBajaDeTodo` (baja general de `CorreosPostCompraBajas`, Tipo NULL, #532), `AceptaBoletin` (`EnviarBoletin` de la persona) y `Avisos`.
  Las comprobaciones son informativas: en un ensayo no frenan el envío. 403 / 404 como el GET. Los dos, `[Authorize]` y cerrados a clientes
  de la tienda.
- **Preferencias**: no se ha creado un tipo nuevo en `TiposCorreoCliente` (saldría en las preferencias de la app): el envío de verdad deberá
  saltarse a quien tenga la baja general. #845 (listas por tipo) sigue abierta.
- **El envío de verdad (NO construido; describirlo es lo pedido)**: un job de Hangfire diario detrás de un interruptor APAGADO (p. ej.
  `Clientes.CorreoBienvenida` en ParametrosUsuario «(defecto)»), que elija los clientes nuevos según lo que decida Carlos, se salte los de baja
  general y los que no puedan entrar (avisando a quien los dio de alta), apunte en `Modificaciones` cada envío para no repetirlo y mida en
  Analytics instalaciones e inicios de sesión de esos clientes.
- **Decisiones abiertas** (comentadas en la issue): cuándo se manda y quién cuenta como nuevo (al alta, tras el primer pedido, con el correo del
  pedido); remitente; el texto del paso 4 del embudo de Odoo dice «entra con tu correo… He olvidado mi contraseña», que no es como se entra hoy
  (correo + NIF + código: se ha seguido la issue y la app); el enlace de iOS cuando TNV esté en la App Store; si se marca como tipo propio en
  las preferencias (#845); avisar a quien dio de alta si no puede entrar; texto y diseño con Marketing; cómo medirlo.
- Tests: `CorreoBienvenidaClienteTests` (16).

## Más clientes dentro de la app: el correo solo, el pase de acceso, la ayuda para entrar y el bloque único de los correos (09/12/26)

Carlos lo aprobó el 09/12/26; la app (TNV) cambia contra este contrato en otra sesión. Código en `Infraestructure/Clientes/AccesoApp/`
(`PaseAccesoApp`, `RepositorioAccesoApp`, `ServicioAccesoApp`, `BloqueAppCorreo`) y en `AuthController`. Tests: `AccesoAppTests.cs`.

- **`POST api/auth/request-code` {Email, NIF}: el NIF es OPCIONAL.** Con el correo solo, `ReglaNifPorEmail` mira las fichas vivas (Estado >= 0)
  con ese correo en una persona de contacto (SQL a mano, una consulta): un único NIF (normalizado como el inicio de sesión; las fichas sin NIF
  no cuentan) → se manda el código y 200 {tokenForValidation}; varios → 409 {Codigo: "NIF_NECESARIO", Message}; ninguno → 401. Luego la MISMA
  búsqueda de siempre (`BuscarClientePorEmailNif`) con el NIF de la ficha. Con NIF, como antes.
- **Topes (antes no había ninguno; issue #50 de la app)**: `LimitesAccesoApp`, en memoria y por proceso, ventana deslizante de 1 hora:
  request-code 5 por correo y 30 por IP; validate-code 60 por IP; pase 10 por IP; ayuda-acceso 5 por IP. Pasado el tope, 429 {Codigo:
  "DEMASIADAS_PETICIONES"} (ayuda-acceso siempre 200). Además, cada código cae a los **5 fallos** (con el correo solo, probar códigos a ciegas
  sería más fácil). La IP es la de `X-Forwarded-For` si viene (como `RastroLlamadasSinToken`): falsificable, por eso el tope que manda es el del correo.
- **`POST api/auth/validate-code`** → {token, **nif**} (aditivo). Con el correo solo, el NIF es el de la ficha resuelta al pedir el código.
- **Correo del código**: asunto «NNNNNN es su código de Nueva Visión», de usted, caduca en 10 minutos, «si no lo ha pedido usted, no tiene que
  hacer nada»; remitente el de siempre (`Constantes.Correos.TIENDA_ONLINE`).
- **Pase de acceso** (`PaseAccesoApp`): 32 caracteres base64url = 12 bytes aleatorios + los 12 primeros de HMAC-SHA256(secreto, aleatorios).
  No lleva NADA del cliente. El secreto: `Auth:SecretoPaseApp` en secretos.config si está; si no, derivado de `as:AudienceSecret`
  (HMAC con una etiqueta: otra clave, un pase nunca firma un JWT). Sin secreto, no hay pases. La firma se comprueba en tiempo constante
  (`ComparacionSegura`) ANTES de tocar la BD. En `dbo.PasesAccesoApp` va la HUELLA (SHA-256 del aleatorio), nunca el pase, con cliente,
  contacto, correo, NIF, origen (utm_source), creado, caduca (30 días), usado e IP. Un solo uso con `UPDATE … WHERE Usado IS NULL AND Caduca >= @ahora`
  (de dos canjes a la vez gana uno).
  - **`POST api/auth/pase` {Pase}**, anónimo: 200 {token, email, nif} con el mismo JWT que validate-code; 401 {Codigo: PASE_NO_VALIDO |
    PASE_CADUCADO | PASE_USADO}. Antes de canjearlo, `BuscarClientePorEmailNif(correo, NIF)` tiene que dar EL MISMO cliente: la ficha sigue viva,
    el correo sigue siendo de una persona de contacto suya y el NIF no ha cambiado. Al canjearlo, correo sobrio al cliente «Se ha iniciado
    sesión en la app de Nueva Visión con su enlace… si no ha sido usted, avísenos» (los correos se reenvían, p. ej. a la gestoría).
  - **Enlace**: `EnlacesTienda.GooglePlay(origen, pase)` → `…&referrer=utm_source%3D<origen>%26utm_medium%3Demail%26nv_pase%3D<pase>`; sin pase,
    idéntico a antes (tests de #706 intactos). Solo funciona al INSTALAR desde Google Play (es el referrer de instalación).
  - **Cuándo lleva pase un correo** (`ReglaBloqueApp.PuedeLlevarPase`): no es el del pedido (interno), los pases están encendidos, el «Para» es
    UNA sola dirección y esa dirección es de una persona de contacto de una ficha viva del cliente. Los que manda una persona a mano (facturas
    a mano desde la ficha, que pueden ir a la gestoría) van sin pase. Las copias internas (BCC de facturas a Carlos y Laura, CC de Administración
    en el pago denegado) SÍ ven el pase: decisión a revisar si molesta (un pase gastado por error solo obliga al cliente a entrar con su correo).
  - Interruptor `Clientes.PasesAccesoApp` (ParametrosUsuario «(defecto)», empresa 1): sin fila = encendido, «0» = los enlaces salen sin pase y
    no se canjea ninguno (caché de 5 min). Sin la tabla (`Scripts/AppClientes_PasesAccesoApp.sql`), todo como antes: enlaces sin pase y PASE_NO_VALIDO.
- **`POST api/auth/ayuda-acceso` {Email, NIF, Telefono, Nombre}**, anónimo y SIEMPRE 200. `ReglaAyudaAccesoApp.Diagnosticar`: si el correo o el
  NIF llevan a una ficha viva, aviso en texto plano a su vendedor (`Vendedores.Mail`) con lo que escribió y QUÉ dato no coincide (el NIF no es
  el de la ficha, el correo no está en sus personas de contacto —con los que sí están—, o todo casa y será el código); si no, a la dirección de
  `Clientes.AyudaAccesoAppCorreo` («(defecto)», vacía = no se manda; el script la crea vacía). Responder-a, el cliente. El mismo aviso
  (cliente + correo + NIF + teléfono) no se repite NUNCA: `dbo.Modificaciones`, Tabla `AyudaAccesoApp`, se apunta solo si el correo sale.
- **Bloque único de la app en los correos** (`BloqueAppCorreo.Html(correo, empresa, cliente, para)`, plantilla pura `PlantillaBloqueApp`):
  sale solo si el cliente NO tiene la app (DispositivosNotificaciones activo de NestoTiendas, como `RepositorioPagoAPlazos`; misma consulta
  que lee la ficha del correo de destino), va tras el contenido y ANTES de la firma, dice una ventaja concreta de ese correo, una línea de cómo
  se entra («con este enlace entra directamente, sin contraseña…» con pase, «con su correo» sin él), Google Play con el pase y la UTM de
  siempre, «Disponible para móviles Android» y el enlace en texto por si Outlook bloquea la imagen. Nunca lanza: si falla la BD, el bloque de
  siempre sin pase. Sustituye a los sueltos de: entrega a la agencia (con el último videoprotocolo dentro; ahora antes de la firma), vídeos
  post-compra, facturas del día y del trimestre (`FacturaCorreo.Cliente` nuevo), domiciliación, enlace de pago y pago denegado (fila antes del
  pie; se quita el distintivo del pie). Se AÑADE al correo del pedido (`GestorPresupuestos.GenerarTablaHTML`, UTM `correo_pedido`): es interno
  (vendedor y copias), así que nunca lleva pase y la ventaja habla «del cliente», para reenviárselo.
- **Correo de bienvenida (#911)**: `DatosCorreoBienvenida.Pase`; con pase, «Cómo entrar» dice que el enlace le deja dentro sin contraseña (y
  el código por correo si ya tenía la app o caducó); sin pase, entra con su correo y el NIF solo si su correo está en varias fichas. La vista
  previa y el ensayo (los ve la casa) llevan un pase de MUESTRA que no deja entrar (`PASE_DE_MUESTRA`, aviso en el ensayo); el envío de verdad,
  cuando exista, creará uno con `BloqueAppCorreo.Servicio.CrearPase`.
- WhatsApp de documentos y PDF del 347: sin tocar.

## Dirección de facturación: cambiar el contacto principal (sugerencia 1518, 10/12/26)

- Hasta hoy solo lo hacía el icono de los contactos de Nesto viejo. «ClientePrincipal» = «dirección de facturación»: UNA ficha por cliente
  (Empresa + Nº Cliente). La elegida pasa a 1 y TODAS las que lo tenían a 0 (si había varias, dato roto, se arregla dejando solo la elegida y
  lo dice en Avisos).
- `GET api/Clientes/DireccionFacturacion/PuedeCambiar` → {PuedeCambiar, Motivo}: Nesto enseña el botón según esto, no según los grupos.
- `POST api/Clientes/{empresa}/{cliente}/DireccionFacturacion?ensayo=true` {Contacto} (`ClientesController.DireccionFacturacion.cs`,
  `Infraestructure/Clientes/DireccionFacturacionCliente.cs`): `ensayo` por defecto true (no escribe). Respuesta {Empresa, Cliente, Contacto,
  DireccionNueva, ContactosAnteriores, DireccionesAnteriores, ContactoEntregaPorDefecto, Ensayo, HayCambios, Cambiado, Mensaje, Avisos}; el
  `Mensaje` es el texto de usted para la confirmación («…dejará de ser la del contacto 0 (…) y pasará a ser la del contacto 1 (…). Las facturas
  nuevas saldrán con esta dirección; las ya emitidas no cambian.»).
- LA REGLA (pura) `ReglaDireccionFacturacion.Decidir`: sin contacto 400; cliente sin fichas o contacto que no es suyo 404; contacto anulado
  (Estado < 0 o null, el mismo criterio que la entrega por defecto) 400; ya era la única principal → 200 con HayCambios false y nada escrito.
  NIF de la elegida distinto del de la principal de hoy → 400 (Carlos 10/12/26: todos los contactos de un cliente llevan el mismo NIF; se corrige la ficha antes); vacío: si los contactos que tienen NIF llevan todos el mismo, se copia a los que no lo tienen (antes del cambio, `PropagarNif`, rastro «ClienteNifPropagado» en Modificaciones, aviso en el ensayo); si no coinciden entre sí, 400; si ninguno tiene, solo aviso. La entrega por defecto se conserva (confirmado por Carlos; luego se cambia con «Usar como entrega por defecto»). Las facturas ya emitidas no cambian: imprimen los datos fiscales guardados en CabFacturaVta.
- Permisos: Administración, Dirección e Informática (`ReglasCondicionesCliente.EsDeAlgunGrupo`, nunca un cliente de la tienda); un vendedor,
  403 «…solo la cambian Administración, Dirección e Informática. Pídaselo a Administración.».
- Escritura (`RepositorioDireccionFacturacion.Guardar`): en UNA transacción, primero ClientePrincipal = 0 en las que lo eran, luego 1 en la
  elegida (si esa fila ya no existe, 409 CLIENTE_CAMBIADO y nada a medias) y UNA fila en Modificaciones (Tabla `ClienteDireccionFacturacion`,
  Anterior/Nuevo «Empresa 1 · cliente N · facturación: contacto 0»), Usuario = el del token. Después cada contacto a Odoo con
  `PublicarClienteTrasCopia`, como el IVA (si falla, queda cambiado y lo dice en Avisos). trgClientesUpd también encola Nesto_sync por
  ClientePrincipal (salvo con SYSTEM_USER RDS2016$).
- La entrega por defecto vive en el `ContactoDefecto` de la principal (`ReglaContactoDefecto`): al cambiar la principal se COPIA a la nueva para
  que la entrega por defecto no cambie sin querer (pregunta abierta a Carlos si Nesto viejo hacía lo mismo).
- Quién lee ClientePrincipal: la factura (`ServicioFacturas` exige exactamente una principal en la empresa 1; `GestorFacturas` toma de ella la
  razón social), `DestinoAgrupacion` (fin de mes / P.O.), `ConsultasClientePrincipal` (plantilla, formas y plazos de pago, extracto),
  `GestorClientes` (EsContacto), el mensaje a Odoo (`ClienteSyncMessage`). Las facturas ya emitidas no cambian.
- Nesto: pestaña «Direcciones» de la ficha, botón «Usar como dirección de facturación» (confirmación con el ensayo, luego de verdad y recarga).

## Solicitud de alta desde la app de quien ya es cliente (10/12/26)

Caso: una clienta con su correo en dos contactos de su ficha abrió la app y fue directa a «solicitar alta», sin probar a identificarse
(en los registros de IIS no hay ningún `request-code` suyo). Tienda Online no sabía que ya era cliente.

`POST api/SolicitudAltaCliente` (anónimo) busca el correo con la misma consulta que el acceso por correo (`IRepositorioAccesoApp.FichasPorEmail`,
fichas vivas de cualquier contacto). Si está en alguna:

- El correo a Tienda Online empieza por «YA ES CLIENTE (n.º X): puede entrar en la app con este mismo correo…» (o la lista de fichas si son varias).
- A ese correo se le manda «Ya es cliente de Nueva Visión: cómo entrar en la app», de usted, sin ningún dato de la ficha. Como mucho uno cada
  24 horas por dirección (`SolicitudAltaClienteController.AvisoYaEsCliente`, en memoria), porque el endpoint es anónimo.
- La respuesta a la app es la misma en los dos casos (200): no dice si el correo es de un cliente.
- Si la búsqueda falla, la solicitud sale como siempre (a ELMAH y sigue).

## Rapports: la búsqueda por una palabra, solo de sus clientes (sugerencia 1628, 10/12/26)

Caso: en «Lista de Rapports» de Nesto, escribir «presoterapia» arriba traía los rapports de TODOS los vendedores (Nesto mandaba el
vendedor vacío a quien tenía `PermitirVerClientesTodosLosVendedores`, y la API se fiaba del vendedor que le mandaran). Decisión de Carlos
(10/12/26): por defecto, solo los rapports de LOS CLIENTES de quien busca; quien puede ver los de todos tiene un interruptor «Ver rapports
de todos los vendedores», que se recuerda por usuario.

- **API**: `GET api/SeguimientosClientes?filtro=…&todosLosVendedores=false|true` (acción nueva, `[Authorize]`; sin el parámetro, la de
  siempre `?vendedor=&filtro=`, que NestoApp y el Nesto ya publicado siguen usando sin cambios; enrutado probado con el selector real de
  Web API). El alcance lo decide la API con el TOKEN, nunca con un vendedor que mande el cliente (`ServicioPermisosPedido.Usuario`: claim
  «Vendedor» de NestoApp o parámetro «Vendedor» propio de Nesto, y su equipo con `VendedoresEquipoString`, en caché 5 min).
  `GET api/SeguimientosClientes/PuedeVerTodosLosVendedores` → bool, para pintar el interruptor.
- **«Sus clientes»** (`ReglaRapportsFiltrados.Filtrar`, la regla de `ClientesDelVendedor`): el rapport es de un cliente que tiene de
  vendedor a alguien de su EQUIPO (él y, si es jefe, los suyos; `ReglaAccesoPedido.EquipoCompleto`, el de la lista y la búsqueda de
  pedidos) en CUALQUIER contacto de la ficha (`Clientes`) o como vendedor de un grupo de productos (`VendedoresClientesGruposProductos`, el
  de peluquería). Cuenta el vendedor de la ficha HOY, no quién escribió el rapport: si el cliente es ahora suyo, ve también los del vendedor
  anterior. Una sola consulta con dos EXISTS (antes, la búsqueda de un vendedor solo miraba el vendedor del contacto del rapport).
- **«Todos»** (`ReglaRapportsFiltrados.PuedeVerTodos`): la regla de «ver clientes de todos los vendedores» que ya usaba Nesto en esta misma
  pantalla y en el selector de clientes (Administración, Dirección o `PermitirVerClientesTodosLosVendedores` = «1»/«true»), más la de la
  API (`PermitirVerTodosLosPedidos` = «1», `ClientesDelVendedor.PARAMETRO_VER_TODOS`) e Informática. Pedir «todos» sin permiso = 403 de
  usted («No tiene permiso para ver los rapports de todos los vendedores. Busque en los de sus clientes.»); cliente de la tienda, 403.
- **Casos límite**: sin vendedor ni equipo y sin «todos», lista vacía (antes el vendedor vacío traía todos); sin texto, lista vacía
  (antes traía TODOS los rapports) y Nesto vuelve a la lista del día o del cliente; el contacto no importa (un rapport del contacto 1
  de un cliente cuyo contacto 0 es suyo, sale). Sin límite de fechas, como la búsqueda de siempre.
- **Nesto**: casilla «Ver rapports de todos los vendedores» junto a la búsqueda, visible solo si la API dice que puede (se pregunta una vez
  al abrir la pantalla). Su posición se guarda en el parámetro `RapportsVerTodosLosVendedores` («1» = todos; no empieza por «Permitir»
  porque no es un permiso, lo decide la API); fila «(defecto)» = «0» con `Scripts/Sugerencia1628_RapportsVerTodosLosVendedores.sql`
  (SIN LANZAR; sin la fila sale desmarcado). Al cambiarla se vuelve a buscar. Con la API anterior (o si no se puede saber), como antes.
- Medición nocturna «y» (`CatalogoMedicionConsultas`). Tests: `RapportsFiltradosTests` (API) y `RapportsFiltradosAlcanceTests` (Nesto).

## «Quitar de mi listado» con más contactos de la misma ficha (sugerencia 752, 14/12/26)

Caso: el 11/12/26 Daniel marcó «Quitar de mi listado» en un rapport del contacto 1 del 39617; `PUT api/Clientes/DejarDeVisitar` solo
quita el CONTACTO del rapport y el contacto 0 se quedó con él (después el resumen de rapports decía «rapport a un cliente de otro
vendedor»). Decisión de Carlos (14/12/26): los demás contactos NO se quitan solos; se PREGUNTA y lo confirma el usuario. El resumen de
rapports no se toca.

- **Quién es «suyo»**: lo mismo que deciden Nesto y NestoApp para el contacto del rapport: el vendedor de la ficha (estética) o el del
  grupo de peluquería (`VendedoresClienteGrupoProducto`, PEL). En el PUT eso llega como `VendedorEstetica`/`VendedorPeluqueria` = «NV»
  (marca quién se lo quita), así que la API deduce el vendedor del contacto del rapport (`ReglaOtrosContactosDejarDeVisitar.VendedorQueSeLoQuita`).
  No se ofrecen los anulados. Si el vendedor no lleva el del rapport, lista vacía (el PUT no quitaría nada).
- **Estado 7 (comisiona sin visita), SÍ se ofrece, solo con el vendedor (Carlos 14/12/26)**: el 0 del 39617 estaba en 7 con Daniel y no
  se preguntaba. Un 7 no está en ningún listado de visitas; pasarlo por `DejarDeVisitar` lo volvería visitable (9 telefónico) o le
  cambiaría el estado según el texto del seguimiento, así que al confirmarlo SOLO se le cambia el vendedor
  (`ReglaOtrosContactosDejarDeVisitar.AplicarSoloVendedor`): donde lo lleva en la ficha, el vendedor que le ha quedado al del rapport tras su
  tratamiento; donde lo lleva en peluquería (y tiene la fila PEL), el de peluquería que le ha quedado al del rapport. Ni su estado, ni el de
  su fila PEL, ni nada más (el `Usuario`, sí); no se crea la fila PEL si no la tiene; si ya no es suyo o el vendedor no cambia, nada.
  Es coherente con lo que ya hace `GestorClientes.DejarDeVisitar` con los 7: al quitar estética cambia el `Vendedor` (y `Usuario`) de los
  otros contactos en 7 sin tocar su estado. **Pero** ese bucle compara `c.Vendedor == clienteDB.Vendedor` DESPUÉS de haber puesto el
  vendedor nuevo en `clienteDB`, así que con un vendedor presencial nunca mueve los 7 que llevaba (solo los de vendedores no presenciales):
  por eso el 0 del 39617 se quedó con Daniel. No se ha tocado (cambiaría «Quitar de mi listado» para todos sin preguntar); lo decide Carlos.
  El 7 se aplica en el mismo `DejarDeVisitarConOtros`, después del del rapport, y entra en el mismo guardado todo o nada; si el tratamiento
  del rapport ya lo movió, no se toca dos veces. La entidad sale del contexto (la cargó `BuscarContactos` del tratamiento) o, si no, se carga.
- **API (aditivo)**:
  - `GET api/Clientes/DejarDeVisitar/OtrosContactos?empresa=&cliente=&contacto=&vendedor=` (`[Authorize]`) → 200
    `[{ Contacto, Nombre, Direccion, SoloVendedor, QueSeHara }]` («Dirección, Población»), en orden de contacto; vacía si no hay más.
    `SoloVendedor` (aditivo, 14/12/26) = está en 7 y solo se le cambiará el vendedor; `QueSeHara` = el texto de usted para enseñarlo
    («Se quita de su listado, como el contacto del rapport.» / «Está en estado 7 (comisiona sin visita): solo se le cambia el vendedor,
    como al del rapport; su estado no se toca.»). 400 si falta un parámetro,
    404 si el contacto del rapport no existe.
  - `PUT api/Clientes/DejarDeVisitar` acepta `OtrosContactos: ["0", …]` en el `ClienteCrear`. Sin él (o vacía, o solo blancos), el
    camino de siempre, línea a línea igual (NestoApp, TNV y el Nesto publicado no cambian; el PUT sigue sin `[Authorize]`, como estaba).
    Con él, `ServicioDejarDeVisitar.DejarDeVisitarConOtros`: valida con la ficha tal como la vio el usuario (cada contacto pedido tiene
    que ser del mismo cliente, no anulado y llevarlo el mismo vendedor; si no, 400 de usted que dice cuáles, «No se ha
    quitado nada»), aplica EL tratamiento de siempre (`GestorClientes.DejarDeVisitar`) primero al del rapport y luego a cada otro con
    «NV» solo donde ESE contacto lo lleva (lo que calcularía Nesto si el rapport fuese suyo), con la ficha como esté en ese momento
    (si el tratamiento anterior ya lo movió, no se trata dos veces), y guarda todo en UNA unidad de trabajo
    (`UnidadDeTrabajo.TodoONadaAsync`): todo o nada. El texto del seguimiento («solo estética», «pasar a nulo»…) se lee del rapport
    (`IGestorClientes.DejarDeVisitar(db, cliente, contactoSeguimiento)`), no del último rapport de cada otro contacto. 204 como siempre;
    el motivo de #716 se anota en todas las fichas cuyo estado cambia.
- **Nesto** (`RapportViewModel.PreguntarOtrosContactosAsync`): al guardar con «Quitar de mi listado», tras el motivo, consulta el GET
  con el vendedor del usuario; si hay más contactos, los lista («Contacto 0 · Nombre (Dirección)») y pregunta de usted, con «No» por
  defecto. «Sí» → `QuitarDeMiListadoConOtrosContactos` con la lista; «No», sin más contactos o si la consulta falla (o la API publicada
  no lo tiene) → como hoy, sin avisar. Con los 7 funciona sin cambios (salen en la lista y se mandan igual), pero la pregunta dice
  «¿Quiere quitarlos también de su listado?»: para que diga qué se hará con cada uno, Nesto debería leer `SoloVendedor`/`QueSeHara` en
  `OtroContactoDejarDeVisitar` y añadirlo a `Descripcion` (hecho en Nesto el 14/12/26: « — {QueSeHara}» al final de los que tienen
  `SoloVendedor`).
- **NestoApp** tiene la misma casilla («Quitar de mi listado» en `rapport.component`) y sigue quitando solo el contacto del rapport: si
  se quiere lo mismo allí, issue en NestoApp (lo decide Carlos).
- Tests: `DejarDeVisitarOtrosContactosTests` (regla, servicio, controller, el 7 solo con el vendedor y regresión del 39617 con el gestor
  de verdad y el 0 en estado 7, como era) y
  `QuitarOtrosContactosTests` (Nesto). Sin prueba contra LocalDB del guardado (un solo SaveChanges dentro del núcleo).

## Rapports: el contacto de trabajo al registrar (sugerencia 1610, 14/12/26)

Caso: el jefe de ventas cuenta que los vendedores abren la ficha o el rapport desde un contacto cualquiera del cliente (el de facturación,
por ejemplo) y el rapport se queda en ese contacto, no en el que de verdad trabajan (el mismo caso del 39617: rapport en el 1, el que
llevaba el vendedor era el 0). Decisión de Carlos (04/12/26): al REGISTRAR un rapport nuevo, antes de guardar, se buscan los contactos
«de trabajo» y se propone, se pregunta o se avisa. Nunca se cambia solo.

- **«De trabajo»** (`ReglaContactoDeTrabajo`, pura): depende del VENDEDOR del usuario del token (`ServicioPermisosPedido.Usuario`: claim
  «Vendedor» de NestoApp o parámetro «Vendedor» propio de Nesto) y de su `Vendedores.Estado`, lo mismo que ya usaba la sugerencia 582
  (`ContactoTelefonicoPrimero.EsVendedorTelefonico`): 0 (presencial, el equipo de calle) → contactos en estado 0 (`VISITA_PRESENCIAL`);
  9 (telefónico) → contactos en estado 9 (`VISITA_TELEFONICA`). Sin vendedor (Administración, Dirección…), «NV», peluquería (4), mini (2)
  u otro → **Nada**, se guarda donde esté, como antes. No se mira EquiposVenta: el estado del vendedor ya dice calle o teléfono. Los
  contactos con estado negativo (anulados) nunca se ofrecen. Todos los contactos de ese estado de la ficha, sea cual sea su vendedor.
- **Qué se hace**: el actual ya es de trabajo (o uno de ellos) → `Nada`; uno solo y distinto → `Proponer` («Este rapport se va a
  registrar en el contacto 0 — NOMBRE, Dirección, Población. ¿Es correcto?»); varios → `Elegir`; ninguno → `Avisar` («Este cliente no
  tiene ningún contacto en estado 0 (visita presencial). ¿Quiere registrar el rapport en el contacto 1 — … (estado 7), desde el que ha
  empezado?»).
- **Sin ningún contacto de trabajo ya no se pregunta (sugerencia 1749, Sancho; decisión de Carlos 22/12/26)**: no hay otro contacto
  donde ponerlo y la pregunta solo costaba un clic. `Decidir` devuelve `Nada` (sin mensaje) y el rapport se guarda donde se empezó;
  `Avisar` ya no se devuelve (la constante se queda: Nesto la conoce). Cambio solo de API. Se pierde la única señal de «cliente
  trabajado sin contacto de visita»; si se echa de menos, un listado aparte (opción que Carlos no eligió).
- **API (aditivo, solo lectura)**: `GET api/SeguimientosClientes/ContactoDeTrabajo?empresa=&cliente=&contacto=` (`[Authorize]`) → 200
  `{ Accion: "Nada"|"Proponer"|"Elegir"|"Avisar", Contactos: [{ Contacto, Nombre, Direccion, Estado, Vendedor }], ContactoActual,
  EstadoDeTrabajo, Mensaje }` (`Direccion` = «Dirección, Población»; `Vendedor` el de la ficha de ese contacto, para que Nesto haga bien
  «Quitar de mi listado» si el rapport cambia de contacto). 400 si falta un parámetro; 404 si el cliente o el contacto no existen (solo
  se sabe si el usuario es vendedor de calle o teléfono: si no, `Nada` sin ir a la BD). UNA consulta: los contactos del cliente con el
  estado del vendedor en una subconsulta (`ServicioContactoDeTrabajo.LeerDeBD`). El guardado del rapport NO cambia: Nesto manda el
  contacto elegido como siempre. Acción en `SeguimientosClientesController.ContactoDeTrabajo.cs` (el controller pasa a `partial`).
- **Nesto** (`RapportViewModel.ElegirContactoDeTrabajoAsync`, solo con `Id = 0`): Proponer → «¿Es correcto?» (Sí = al propuesto; No =
  «¿Quiere registrarlo en el contacto 1, desde el que ha empezado?», con No por defecto: No = no se guarda); Elegir → lista
  «Contacto 0 · Nombre (Dirección)» y se escribe el número (con el primero propuesto; el actual también vale; cancelar no guarda; uno
  que no está en la lista, error y no se guarda); Avisar → Sí guarda en el actual, No no guarda. No guardar no pierde lo escrito. Si la
  API falla, tarda más de 5 s o es la publicada antes (no lo tiene) → se guarda como hoy, sin mensaje, y el fallo va a ELMAH
  («[Rapport: contacto de trabajo, sugerencia 1610]»). Si ya se ha preguntado por el contacto, no se repite la pregunta del estado 7
  (Nesto#548). Al cambiar de contacto: `rapport.Contacto` (que ahora avisa del cambio, para que el selector lo enseñe), el vendedor de
  estética = el del contacto elegido y el de peluquería vacío (no se sabe hasta que el selector relea la ficha; vacío no toca peluquería).
  Rapports ya guardados, automáticos o de otros caminos: no se pregunta.
- **NestoApp** registra rapports con su propio formulario y no pregunta: si se quiere lo mismo allí, issue en NestoApp (lo decide Carlos).
- Tests: `ContactoDeTrabajoTests` (API: regla calle/teléfono/no vendedor, uno, varios, ninguno, ya es de trabajo, anulados; servicio con
  el usuario del token; controller 400/404/[Authorize]/enrutado) y `ContactoDeTrabajoTests` de RapportsTests (Nesto). La consulta de
  `LeerDeBD` no tiene prueba contra la BD.

## Personas de contacto al modificar la ficha: número, borrado y filas en blanco (sugerencia 1687, 15/12/26)
- Por qué: Nesto va a llevar a más gente a la ventana de modificar cliente. Tres fallos de `GestorClientes.PrepararClienteModificar`:
  1. **Número de la persona nueva**: `int.Parse(Max(p => p.Número))` comparaba TEXTO («9» gana a «10»): con 10 personas o más la nueva
     recibía un número que ya existía y el guardado fallaba (172 contactos en esa situación). Ahora `ReglaPersonasContactoModificar.SiguienteNumero`
     (pura): el máximo NUMÉRICO + 1, sin contar los que no son número; sin ninguna, la 1, como el alta (`PrepararClienteCrear` numera desde 1;
     antes salía la 2 y no hay nada en la API que dependa de ese 2). Los números de TODAS las que había (también las que se borran en esa
     misma petición) cuentan, para no reutilizar el de una que se borra (choque de clave), y cada nueva suma el suyo (varias en un guardado).
  2. **Borrado**: el bucle quitaba por índice mientras recorría y se saltaba la siguiente. Ahora sobre una copia
     (`ReglaPersonasContactoModificar.ABorrar`): se borran SOLO las que la ventana enseña y no vuelven en la petición. `BuscarPersonasContacto`
     (lo que carga la ventana) NO filtra por estado: trae todas las del contacto, así que ninguna se borra por no enseñarse. Las de un
     `Número` que no es número no se borran nunca: `LeerPersonasContacto` las manda como «1» y no pueden volver con el suyo.
  3. **Filas en blanco** (sin nombre ni correo): no se crean, como en el alta. Las que ya existen y vuelven vacías se actualizan como antes.
- `PersonasContacto` null en la petición: no se toca ninguna persona (antes daba un error si había personas).
- NO se cambia que «Facturación Electrónica» sustituya al cargo (cargo 22 ↔ el de por defecto): lo decide Carlos.
- Duda abierta: si un contacto tiene una persona con número no numérico Y otra con el «1», la ventana enseña dos «1»; al guardar, los
  cambios de la segunda pisan a la primera real. No se ha tocado.
- Tests: `PersonasContactoModificarTests` (10 personas → la 11; dos nuevas; quitar dos seguidas; no reutilizar el número que se borra; fila
  en blanco; sin ninguna → 1; número no numérico; la regla).

## Cuenta de demostración de la app de clientes para la revisión de Apple (15/12/26)

Apple rechazó la beta por la guía 2.1(a): la app entra con correo + código de 6 cifras y el revisor no tiene cómo recibirlo. OK de Carlos
(15/12/26) a una cuenta de demostración sin tocar la app. Todo en `Infraestructure/Clientes/Demostracion/`.

- **Encendido** (tres cosas, si falta una = apagada):
  - appSettings `Clientes.CuentaDemostracion.Correo` y `Clientes.CuentaDemostracion.Codigo` (exactamente 6 cifras) en **secretos.config**
    (en `.gitignore`; se publica con el deploy). Los valores los pone Carlos: nunca en el código, los tests ni la documentación.
  - ParametrosUsuario empresa 1, «(defecto)», `Clientes.CuentaDemostracion` = «1». Sin fila, otro valor o error al leer: APAGADA
    (al revés que `InterruptorCacheado`). Caché de 1 minuto.
- **Inicio de sesión** (`AuthController`): para ese correo, request-code guarda el código fijo y NO manda correo; todo lo demás igual
  (topes, 10 minutos, 5 fallos, comparación en tiempo constante). El pase (`api/auth/pase`) no vale para ese correo y la ayuda de acceso no avisa
  a nadie. `CrearJWTAsync` pone el claim `demostracion` = «1» (también al renovar). Con la cuenta apagada, un token con la marca: 401 en el
  refresco y en cualquier llamada.
  Con la marca, `HasRecentPurchases` = true sin consultar las compras: el revisor ve los vídeos reales (diseño aprobado por Carlos); a
  cualquier otro cliente, como siempre.
- **EL punto** (`FiltroCuentaDemostracion`, filtro de autorización global en WebApiConfig): con la marca, solo lo de la lista cerrada de
  `ReglaCuentaDemostracion`; lo demás, 403 «Estás en la cuenta de demostración: esto no se guarda.» (también los GET: una acción nueva nace
  cerrada; `CuentaDemostracionTests` lo comprueba recorriendo todas las acciones y obliga a tocar el test para ampliar la lista).
  - Real (catálogo, precios, ofertas, vídeos, eventos, club, la propia ficha, portes, Ganavisiones): en la ruta o la consulta, `cliente` tiene
    que ser el del token y, en `GetClientePorEmailNif`, `email` el de la demostración (403 si no).
  - Crear pedido (`POST api/Pedidos/Cliente`): se prepara y valida de verdad y se corta tras la validación del cheque y del cupón, ANTES de
    la tarjeta, el cobro y `PostPedidoVenta`: respuesta de siempre con portes, número 990004, `RequierePago` false y avisos «no se ha
    guardado» (y «no se cobra» si iba a la pasarela). Nada en la BD, sin correo, sin origen push, sin cupón ni cheque gastado.
  - Cobros (carrito con Redsys o Aplázame, alta de tarjeta, enlaces de pago, pago de inscripción): 403 «no se cobra nada».
  - Ejemplos (`EjemplosCuentaDemostracion`, la única clase): pedidos (entregado, enviado, en preparación), habituales, extracto (pendiente,
    facturas, pagos), PDF de factura y del 347 con «SIN VALOR» (solo las DEMO-000N; otra factura: 404), productos comprados, buzón y no leídas.
    Productos REALES (6 de cosmética activos con precio, una consulta al día) con fechas relativas a hoy.
  - Simulados (200 sin escribir): registrar/quitar el dispositivo, marcar leído o borrar avisos, analítica de ofertas. Sin dispositivo, a
    la cuenta no le llega ninguna push (campañas, eventos, encuestas).
- **Creada el 15/12/26: 42246/0** (desde ese día con forma de pago TRN y plazos CONTADO, para que la app ofrezca la transferencia), por la API, con vendedor NV (decisión de Carlos), estado 22 y cargo 22; el boletín se quita con
  `Scripts/OneShot_20261215_CuentaDemostracion_SinBoletin.sql` (sin boletín no entra en el embudo ni en candidatos de eventos). Encendida ese día.
- **La ficha** (la crea Carlos en Nesto): nombre «Cliente de demostración», el CIF de la empresa, una persona de contacto con el correo de
  la demostración. Para que nada la cuente ni la contacte: estado 22 (sin acción comercial: fuera de sugerencias, cartera y modelos), vendedor
  que no sea NV ni cartera de nadie (NV la mete en el embudo de Odoo y en candidatos de eventos) y `EnviarBoletin` = 0 en la persona. Sin
  ventas, nada de lo que sale de pedidos, facturas o deuda la ve. Huecos sin regla: la sincronización con Odoo/PrestaShop (Pub/Sub) la publica
  igual; un pedido web o un alta con el CIF de la empresa pueden casar con esta ficha.
- Tests: `CuentaDemostracionTests`, `AuthControllerCuentaDemostracionTests` y `FiltroCuentaDemostracionServidorTests` (HttpServer en
  memoria con rutas por atributo: el cliente de la ruta y de la consulta llega al filtro como en producción).

## Contactos anulados: al vendedor genérico y se pueden buscar (sugerencia 1691 de Manuel, 15/12/26)

Caso: el 17377/1 se anuló y se quedó a nombre de su vendedor (en vez de NV), y en el buscador de la ficha no salía, así que no se podía
recuperar. Medido el 15/12/26: 45 contactos nulos de la empresa 1 con vendedor distinto de NV; la mayoría de las anulaciones se hacen aún
desde Nesto viejo (Aida: 19 en diciembre y 45 en noviembre; la API, 3 y 2).

- **LA regla** (`ReglaVendedorContactoAnulado`, pura): al PASAR a nulo (`Estados.NULO`, -1; de cualquier otro estado, también sin estado)
  el contacto se queda en `VENDEDOR_GENERAL` (NV), mande lo que mande el DTO y aunque la ficha no tuviera vendedor. Un contacto que ya era
  nulo y se guarda sin cambiar de estado conserva su vendedor; al recuperarlo (de -1 a otro estado) manda el que elige el usuario. Solo el
  -1 (`GuardiaAnulacionCliente.EsAnulacion` mira cualquier negativo; en la práctica solo existe el -1).
- **Caminos de la API que anulan** (los dos que hay): PUT `api/Clientes/ClienteComercial` (`AplicarCambiosClienteComercial`) y «Dejar de
  visitar» con «pasar a nulo» en el seguimiento (`GestorClientes.DejarDeVisitar`, también por `ServicioDejarDeVisitar` para los otros
  contactos). Revisados y que NO anulan: PUT `api/Clientes` (`PrepararClienteModificar`), cambio de forma fiscal (no copia estados
  negativos), sincronización de Odoo (`ClientesSyncHandler`: cambia el vendedor, nunca el estado; puede ponerle vendedor a un nulo y eso no se
  toca).
- **Permisos**: la regla se aplica después de `ValidadorCambioClienteComercial`, y el validador, cuando el PUT anula, NO cuenta el vendedor
  del DTO como un cambio del usuario (lo pone la regla): un vendedor raso puede anular su contacto aunque Nesto mande NV (el NV no está en su
  conjunto). Recuperar un nulo en NV: Administración, Dirección e Informática siempre; un jefe de ventas también (NV está en su conjunto); un
  raso no (como hasta ahora: el NV no es suyo).
- **El vendedor de peluquería** (`VendedoresClienteGrupoProducto`), decidido el 15/12/26 (Manuel: «sí, todos a NV»): al anular, TODAS
  las filas de grupo del contacto que haya pasan a NV (`ReglaVendedorContactoAnulado.AplicarAGrupos`). Solo el vendedor (y el usuario de
  auditoría): el estado de la fila se queda como esté o como lo mande el DTO, como siempre; no se crea ninguna fila. En el PUT,
  `GestorComisiones.ActualizarVendedorClienteGrupoProducto(..., seAnula)` aplica primero lo del DTO a la fila y luego la regla, y al anular
  no crea fila aunque el DTO traiga vendedor; en «Dejar de visitar», después de lo de siempre. Permisos: al anular, el validador toma como
  destino de la fila el vendedor que ya tiene y no cuenta la creación (un raso que anula su contacto no recibe 403 por ese NV); si la fila
  la lleva alguien de fuera de su conjunto, sigue el 403 de hoy.
- **Nesto viejo** (escribe directo en la tabla): `Scripts/Sugerencia1691_trgClientesUpd_NuloAlGenerico.sql` (SIN lanzar; vuelta atrás en
  `..._VueltaAtras.sql`) amplía en `trgClientesUpd` la única condición del UPDATE que ya pone NV a los que pasan a estado 2: también al pasar
  a -1, comparando con `deleted` (update(estado) salta aunque el estado no cambie, porque se guarda la fila entera); el estado 2 queda igual.
  Ese UPDATE de dentro no vuelve a disparar `trgClientesUpd` (RECURSIVE_TRIGGERS en OFF: sin correo ni fila de «Vendedor» en
  logmodificaciones, como con el estado 2) y `trgClientesNestoViejoVendedor` sale por `TRIGGER_NESTLEVEL() > 1`. Anular con saldo: el
  disparador hace ROLLBACK antes y, tras él, `inserted` queda vacía, así que el vendedor no cambia. Comprobado en LocalDB con la definición
  de producción del 15/12/26 (Nesto viejo con la fila entera, ya nulo, estado 2, con saldo, bloqueo del vendedor encendido, varias filas, la
  vuelta atrás deja el texto idéntico). Justo detrás, un UPDATE nuevo pasa a NV las filas de `VendedoresClienteGrupoProducto` de los que
  PASAN a -1 (solo el vendedor, sin crear filas). Ese sí dispara `trgVendedoresClienteGrupoProducto` (el único de esa tabla): apunte en
  logmodificaciones y UN correo «Cambio de Vendedor por Grupo de Producto» por sentencia a los vendedores con correo y de alta, copia a
  Carlos y Manuel: CADA anulación de un contacto con vendedor de peluquería distinto de NV lo manda (por la API también, una sola vez). Su
  «más de 10 minutos» mira la `[Fecha Modificación]` de la ficha del VENDEDOR (la tabla de grupos no tiene esa columna; se resuelve contra
  Vendedores), así que en la práctica sale siempre. Si `sp_send_dbmail` falla al encolar, la anulación falla con él, igual que hoy
  cualquier cambio de vendedor de peluquería (comprobado en LocalDB con el correo apagado: aborta y no cambia nada). De hoy y sin tocar:
  ese disparador cruza inserted/deleted sin el grupo, así que un contacto con dos filas deja apuntes repetidos.
- **Limpieza** de los que ya están mal: `Scripts/Sugerencia1691_Clientes_NulosAlGenerico_Limpieza.sql` (SIN lanzar; como sa en NV): enseña
  lo que cambia, guarda el vendedor anterior en `dbo.Sugerencia1691_VendedorAnteriorNulos`, tope de 60 y UNA sentencia UPDATE (un solo
  correo «Cambio de Vendedor» con la tabla entera a los vendedores afectados, Carlos y Manuel; los 45 van a Odoo por Nesto_sync). Los de
  vendedor vacío no se tocan. Bloque de deshacer comentado al final. SEGUNDA PARTE, independiente (su transacción, su tope de 140 y su
  copia `dbo.Sugerencia1691_VendedorAnteriorGruposNulos` con el Id de la fila): las filas de grupo de contactos de la empresa 1 con
  Estado = -1 y vendedor de grupo distinto de NV y no vacío (117 el 15/12/26: IF 66, PI 14, KCP 7…), UNA sentencia = un correo «Cambio
  de Vendedor por Grupo de Producto». Dos correos en total, uno por parte. Comprobado en LocalDB (tope, segunda vez sin cambios, deshacer).
- **Buscar los nulos** (aditivo): `GET api/Clientes?empresa=&vendedor=&filtro=&incluirNulos=true` añade, DETRÁS de todos los activos, los
  contactos con Estado = -1 de la empresa que coinciden con el filtro (los mismos campos) y con el vendedor (la misma condición: cabecera o
  grupo de producto), el número exacto primero y como mucho `MAXIMO_NULOS_BUSQUEDA` (50). Consulta aparte por SQL (`ConsultaNulos`; el
  índice de Lucene no los tiene y la consulta de siempre no se toca); si falla, la búsqueda sale sin ellos y queda en ELMAH. Sin el
  parámetro, exactamente lo de siempre (Nesto, NestoApp y TNV). `estado` y `nombreEstado` («Nulo», de `EstadosCliente`) van rellenos.
  Con `vendedor` informado y los nulos ya en NV, un nulo no sale por su antiguo vendedor: es lo correcto. Un token de cliente de la tienda
  no puede usarlo (se ignora). Solo en la acción con `vendedor` (Nesto manda `vendedor=` vacío para todos); `empresa&filtro&incluirNulos`
  sin `vendedor` va a la otra acción y lo ignora. `GET api/Clientes?empresa=&cliente=&contacto=` ya devolvía un nulo (no filtra estado).
- Tests: `VendedorContactoAnulado1691Tests` (regla, PUT entero con raso/jefe/oficina, «Dejar de visitar», búsqueda, regresión 17377/1),
  `BusquedaNulosLocalDbTests` (la búsqueda contra LocalDB con el EDMX de verdad) y el enrutado en `ClientesControllerVendedorTelefonicoTests`.
- Pendiente de decidir: el correo «Cambio de Vendedor» sale en las anulaciones de la API (el disparador
  lo manda por el cambio a NV) pero no en las de Nesto viejo (UPDATE de dentro del disparador).

## Cobertura de cartera en el correo diario de rapports: nota y color (16/12/26)
La columna «Cobertura de cartera» y lo de «Sin ningún rapport» llevan, cuando haya umbrales aprobados de `CoberturaCartera`/Vendedor, la nota
escrita y su color («158 de 196 (81 %) · Regular»), y debajo de la tabla una línea con los cortes. Previstos 75 / 85 / 95, se aprueban por
`PUT api/Calidad/Tablero/Umbrales` tras publicar; hasta entonces el correo sale como antes. Detalle (regla, lectura y fallos) en
docs/claude/calidad-kpi.md, «Cobertura de cartera» y «Colores de las notas».

## País de la dirección distinto del fiscal al guardar la ficha (incidencia 1762, 23/12/26)
- Caso: cliente 39292, ficha con país ES y dirección nueva en Berlín (CP 13156). Nesto solo mandaba el país fiscal (`Pais`) y la API
  trataba el código postal como español: «No existe el código postal…».
- `ClienteCrear.PaisDireccion` (ADITIVO, ISO de 2 letras): Nesto manda el país que se elige junto a la dirección
  (`CrearClienteViewModel.ClientePaisDireccion`). `ReglaPaisDireccion.Decidir(paisDireccion, paisFicha)` (pura): manda el de la dirección
  si viene; si no, el de la ficha, como siempre.
- Se usa SOLO para el código postal (canónico, alta en la tabla si es extranjero, población y provincia del DTO), al MODIFICAR
  (`GestorClientes`, modificación) y en el ALTA (`paisDireccionAlta`). El país fiscal de la ficha (`Clientes.Pais`) no cambia: decisión
  de Carlos (22/12/26). La validación del NIF sigue con el país fiscal.
- NestoApp y la tienda no mandan `PaisDireccion`: para ellas no cambia nada.

## Fichas sin contactar por vendedor (sugerencia 1776, 23/12/26)
- Sancho: «¿cómo puedo sacar el listado de las no contactadas por cada vendedor de calle? … existen muchas fichas llamadas y NO
  contactadas». Carlos: sí, y «que cuadre con la cobertura de la zona que ponemos en el correo diario de rapports».
- `GET api/SeguimientosClientes/SinContactar?vendedor=&hasta=&excel=false` (`[Authorize]`, solo lectura): las fichas de la cartera de
  cada vendedor SIN ningún rapport vigente (Estado 0) de ese vendedor en el mes que acaba en `hasta` (por defecto hoy), con nombre,
  dirección, teléfono, `UltimoContacto` (de cualquiera), `UltimoIntento` y `IntentosSinContactar` (llamadas «no contactado» de ese
  vendedor en la ventana), primero las que tienen intentos. `Vendedores` = el resumen con los MISMOS números del correo
  (`Cartera`, `Contactadas`, `SinContactar`, `Cobertura` «138 de 198 (70 %)») y `LlamadasSinContactar`. `excel=true` = .xlsx con las
  hojas «Sin contactar» y «Resumen» (`GeneradorExcelFichasSinContactar`).
- Cuadra por construcción: misma cartera (`LectorCoberturaCarteraSql.SQL_CARTERA`, extraída de `SQL_COBERTURA_CARTERA` para compartirla),
  misma ventana (`ReglaCoberturaCartera.Desde/Hasta`) y mismos parámetros (`AnadirParametros`). Las fichas de un vendedor son su
  Cartera − Contactadas; lo comprueba `CoberturaCarteraLocalDbTests.FichasSinContactar_…` contra LocalDB. Contrastado con producción el
  23/12/26 (ventana 24/11-23/12): JE 198 − 138 = 60 fichas; MRM 145 − 128 = 17. Por eso NO se puede elegir otro periodo (dejaría de cuadrar).
- Alcance con el TOKEN (`ReglaFichasSinContactar.Alcance`): sin `vendedor`, su equipo (él y, si es jefe, los suyos); quien puede ver los
  rapports de todos (`ReglaRapportsFiltrados.PuedeVerTodos`), todos. Con `vendedor`, solo si es de su equipo o puede ver todos: si no,
  403 de usted. Clientes de la tienda, nunca.
- UNA consulta (`LectorFichasSinContactarSql`, NOLOCK, vendedores por parámetro; 95 ms con dos vendedores) más la de la cobertura.
- Nesto: botón «Fichas sin contactar» en la cinta de Rapports (y en el panel lateral, Ventas → Vendedores). Sin pantalla propia.
- **El Excel va por correo, no se abre en Nesto (Carlos, 23/12/26, a la hora de publicarlo)**: Nesto corre en el escritorio remoto y allí
  Excel no tiene licencia. `POST api/SeguimientosClientes/SinContactar/Correo?vendedor=&hasta=` (mismo alcance y 403) lo manda ADJUNTO al
  `CorreoDefecto` del usuario (solo su fila; sin él, 400 que lo explica: `CorreoFacturacionTienda.ResolverDestinatario`, la regla de
  «Facturado en tienda», sugerencia 648), con el resumen por vendedor en el cuerpo (`CorreoFichasSinContactar`), y devuelve
  `{Correo, Desde, Hasta, Vendedores, Fichas}`. El botón de Nesto llama a ese POST y dice a qué correo ha ido. Cualquier Excel nuevo que
  pida un usuario de Nesto va así: nunca `Process.Start` de un .xlsx en el remoto.
- En ese correo (Carlos 23/12/26): la cobertura va con la nota y el color de sus umbrales, igual que en el correo diario de rapports
  (`ReglaCoberturaCartera.Nota/TextoConNota` y `ColoresNotaKpi`; los umbrales, con `LeerUmbralesCoberturaParaCorreo`; sin ellos, el texto
  solo), y la frase «Son las mismas fichas que faltan en la cobertura… del correo diario de rapports» solo se le pone a quien ve más
  carteras que la suya (`ListadoSinContactarDTO.VeMasQueSuCartera`, fuera del JSON): un vendedor no recibe ese correo.

## Código postal nuevo al modificar una ficha: la causa real de la incidencia 1762 (23/12/26)
- Caso 39292 (Laura Camacho, 22 y 23/12/26): ficha española, dirección en Berlín, CP 13156 que no está en `CódigosPostales`. El PUT daba
  500 «An error occurred while updating the entries» = `FK_Clientes_CódigosPostales`. El país de la dirección (sección de arriba) hacía
  falta pero NO era la causa: falló igual después de publicarlo.
- Causa: `AsegurarCodigoPostal` crea el código postal en el mismo contexto, pero con la empresa del DTO («1»); la ficha leída la trae
  con su relleno («1  », char(3)). Entity Framework compara las claves carácter a carácter, no relaciona la ficha con su código postal
  nuevo, no ordena las escrituras y manda antes el UPDATE de la ficha. Pasaba con CUALQUIER código postal nuevo al modificar (español
  verificado o extranjero); en el alta no, porque ficha y código postal nacen con la misma empresa.
- Arreglo: al modificar, el código postal nace con la empresa TAL COMO la tiene la ficha leída
  (`GestorClientes.EmpresaParaCodigoPostalNuevo`). Pruebas contra LocalDB con la clave ajena de producción:
  `CaminosTodoONadaLocalDbTests.CodigoPostalNuevoAlModificar_…` (una guarda bien; la otra deja escrito por qué fallaba: con «1» la clave
  ajena lo rechaza). Lección: un 500 de usuario se mira en ELMAH ANTES de arreglar nada; el mensaje de ayer ya decía la clave ajena.

## Anular una ficha cuando deje de tener deuda (28/12/26)
- Carlos: un cliente con deuda no se puede anular, y los casos de «ahora es otro cliente y se factura ahí, quiero anular esta ficha» se
  apuntaban en un papel para revisarlos. Como el estado 4 de los productos (los anula un proceso nocturno al quedarse sin stock), ahora se
  pide y la ficha se anula sola.
- **Tabla aparte, no un estado nuevo**: `dbo.ClientesAnulacionPendiente` (fuera del EDMX, `Scripts/ClientesAnulacionPendiente.sql`,
  lanzado el 28/12/26). Un estado nuevo lo tendrían que entender Nesto viejo, las carteras, los informes y Odoo. Mientras está `Pendiente` la ficha es
  una ficha activa cualquiera: se le vende, se le factura y se le cobra. La petición es de UN contacto, porque anular es por contacto; lo
  que lo impide se mira en toda la cuenta (`GuardiaAnulacionCliente`: deuda en la 1 y la 3 y líneas sin servir).
- Sin la tabla: los endpoints nuevos, 503 `ANULACION_PENDIENTE_SIN_TABLA`; el error al anular, el de siempre; el job no hace nada.
  Interruptor `Clientes.AnulacionPendiente` en ParametrosUsuario «(defecto)» (sin fila = encendido; `0` = no se ofrece, no se admiten
  nuevas y el job no anula; las apuntadas se quedan esperando).
- **Se ofrece** en el 400 de la guardia (PUT de ClienteComercial y «Dejar de visitar» con «pasar a nulo»), aditivo: `{ Message, Codigo:
  "CLIENTE_NO_ANULABLE", details: { puedeAnularCuandoNoDeba: true, contacto } }`. `Message` no cambia. `contacto` es el que se iba a anular:
  en «Dejar de visitar» con otros contactos puede no ser el del rapport, y la petición es de uno.
- `POST api/Clientes/{empresa}/{cliente}/AnulacionPendiente` `{ Contacto, Motivo, Comentario }` → `{ Id, Usuario, FechaPeticion, YaEstaba,
  Mensaje }`. Idempotente (una sola fila viva por ficha: INSERT con UPDLOCK, HOLDLOCK). Mismo permiso que anular a mano
  (`ValidadorCambioClienteComercial`). 400 ya anulada o motivo fuera del catálogo, 403, 404, 409 `CLIENTE_SE_PUEDE_ANULAR_YA` o
  `ANULACION_PENDIENTE_APAGADA`.
- `DELETE …/AnulacionPendiente/{id}`: la cancela quien la pidió o quien podría anular la ficha; repetirlo no es un error; 409
  `ANULACION_PENDIENTE_YA_RESUELTA` si ya se ha anulado.
- `GET api/Clientes/AnulacionesPendientes?empresa=&cliente=&contacto=` (filtros opcionales): las vivas con nombre, `Deuda`,
  `ApuntesPendientes`, `PedidosSinServir` y `QueLoImpide`, en UNA consulta. Es para enseñarlo: la que decide es la guardia.
- **Quién ve la lista** (Carlos 28/12/26: «solo su vendedor, el jefe de ventas, dirección o administración»;
  `ReglaVerAnulacionesPendientes`): sin `cliente`, el vendedor ve las de los contactos que llevan su vendedor HOY (el de la ficha o el de
  peluquería), el jefe de ventas las de su equipo, y Administración, Dirección e Informática todas. Un vendedor sin ninguna, lista vacía;
  quien no tiene vendedor ni es de esos grupos, 403 `ANULACIONES_PENDIENTES_SIN_PERMISO` (el patrón de «Fichas sin contactar»). Los
  parámetros de «ver clientes de todos los vendedores» aquí no cuentan. Con `cliente`, cualquier empleado: es la marca de la ficha abierta.
- **EL camino de anular** es `CambioClienteComercial.AplicarYGuardarAsync` (extraído del PUT de ClienteComercial, que ahora lo usa): estado,
  vendedor a NV, filas de peluquería, guardar y motivo del cambio de estado. El job no tiene otro.
- **Job** `clientes-anulacion-pendiente`, todos los días a las 0:30 (`AnulacionPendienteJobsService`), ficha a ficha: con motivos sigue
  esperando; ya anulada a mano → `Anulado` con ese detalle; ficha inexistente → `Cancelada`; si no, cerrar la petición, volver a mirar la
  guardia, anular y rastro en Modificaciones (Tabla `ClienteAnulacionPendiente`, con el usuario que la pidió), todo o nada. Si una falla,
  ELMAH «[Anulación pendiente]», sigue con las demás y mañana se reintenta. Al confirmar, aviso en la campana a quien la pidió.
- **Las que llevan mucho esperando** (el mismo job, al final): un saldo a favor o unos apuntes que suman cero no se resuelven solos. A los
  `Clientes.AnulacionPendiente.DiasAviso` días de pedirla (ParametrosUsuario «(defecto)», sin fila o no válido = 30; `0` = no se avisa), UN
  aviso en la campana a quien la pidió con todas las suyas y lo que las impide hoy (hasta 20 y «… y K más»). La misma petición no se repite
  hasta otros N días: rastro en Modificaciones, Tabla `ClienteAnulacionEspera`, Anterior = Id. Si el aviso falla, no se apunta y se
  reintenta mañana.
- Al anular a mano se cierra su petición: si la ficha se recupera ese mismo día, por la noche no se vuelve a anular.
- Nesto: la ficha comercial pregunta y enseña «Se anulará cuando deje de tener deuda…» con «Cancelar». «Quitar
  de mi listado» de los rapports hace la misma pregunta y el mismo POST (`AnulacionCuandoNoDeba`, común). Sin pantalla de lista: para eso está el GET.
- Tests: `AnulacionPendienteTests` y `CaminosTodoONadaLocalDbTests.AnulacionPendiente_…` (LocalDB, con la tabla creada por el propio script).

## «Quitar de mi listado» con contactos que se apuntan uno a otro (cliente 41035, 29/12/26)

Daniel López, 28/12/26: «Circular relationships with referential integrity constraints detected» al quitar los contactos 2, 3 y 4 del 41035.
El contacto 0 tiene como entrega por defecto el 2 y el 2 tiene el 0; como Empresa y Nº Cliente son a la vez clave y clave ajena de
`ContactoDefecto`/`ContactoCobro`/`ContactoBonificacion`, Entity Framework no admite dos fichas así en el MISMO `SaveChanges`.
`ServicioDejarDeVisitar.GuardarTodoONada` escribe las fichas de una en una dentro de la misma transacción (sigue siendo todo o nada).
Ojo: pasar una entidad de Modified a Unchanged con `DbContext` le devuelve los valores leídos; por eso se guardan antes sus valores
(`CurrentValues.Clone()`) y se le vuelven a poner. Tests contra LocalDB: `DejarDeVisitar_ContactosQueSeApuntanUnoAOtro_SeGuardanTodos` y
`DejarDeVisitar_FallaUnaFichaAMitad_NoQuedaNinguna`. Cualquier otro camino que guarde dos contactos cruzados a la vez fallará igual.

## Lead de Meta de quien ya era cliente: no se le pone el origen de la campaña (29/12/26)

Caso: ficha 35670, cliente desde abril de 2021 (un pedido y visitas en 2021-2022), que el 24/12/26 rellenó el formulario de Harmonia. El
importador la reconoció por el teléfono, pero como no tenía ningún origen apuntado (es anterior a que existiera el dato) le puso
META-HARMONIA-0926, y pasaba a contar como «captada por la campaña». Carlos: «su origen no es ese». Lo mismo con la 14046 (la prueba de Laura).

- **La regla** (`ImportadorLeadsMeta.YaExistente`): si la ficha que ya existía NO tiene origen y ya era cliente, no se le pone. «Ya era cliente» =
  alguna línea de pedido (empresa de la ficha o la 3) o algún rapport de más de `DIAS_CLIENTE_ANTERIOR` (30) días antes del formulario
  (`IRepositorioLeadsMeta.EsClienteAnterior`, `SQL_ES_CLIENTE_ANTERIOR`). Con los datos del 29/12/26 separa justo las dos fichas (35670 y 14046) de
  las otras 17. Una ficha creada a mano unos días antes del formulario (el lead que llamó primero) sigue recibiendo el origen, como antes.
- **Se le atiende igual**: su vendedor recibe el mismo aviso de lead, UNA vez. Para no repetirlo, el lead queda en `Modificaciones` (Tabla
  `ClientesLeadMeta`, Anterior = id del lead, Nuevo = «cliente: ya era cliente; pide información por ORIGEN»; `ApuntarLeadDeClienteAnterior`), y
  `ClienteDelLead` lo busca ahí después de `ClientesOrigen.LeadExternoId`. No se publica a Odoo con origen ni se toca el boletín.
- Motivo en la rejilla: «Ya era cliente antes de la campaña: no se le pone el origen.» (`MOTIVO_CLIENTE_ANTERIOR`), también en ensayo (sin apuntar).
- **Sin probar contra la BD**: `SQL_APUNTAR_LEAD_CLIENTE_ANTERIOR` (escribe). Las dos consultas de lectura sí se han lanzado contra producción.
- Quitar el origen ya puesto: `PUT api/Clientes/1/{cliente}/Origen` con Origen null, DESPUÉS de publicar (con el importador viejo, la siguiente
  pasada se lo volvería a poner). Al quitarlo se pierde su `LeadExternoId`, así que la siguiente pasada que relea ese lead lo apuntará y avisará
  una vez más a su vendedor.

## Informe completo de clientes (sugerencia 1795, 29/12/26)
La pide Sancho (jefe de ventas de calle); decisiones de Carlos del 28/12/26. Calcado de «Fichas sin contactar» (sugerencia 1776).
- **Qué es**: un Excel con una fila por contacto de cada ficha de la cartera. `POST api/SeguimientosClientes/InformeClientes/Correo?vendedor=&desde=&hasta=`
  (fechas yyyy-MM-dd; por defecto, del 1 de enero del año de «hasta» a hoy) contesta **202** `{JobId, Correo, Desde, Hasta, Mensaje}` y encola
  `InformeClientesJobsService.Enviar` (Hangfire, cola «indicadores», de uno en uno y sin reintentos), que lo manda ADJUNTO al CorreoDefecto del
  usuario. Si falla: ELMAH «[Informe de clientes 1795]», correo de aviso a quien lo pidió y el job queda como fallido. 400 de usted: fecha que no vale,
  desde > hasta, desde futuro, más de 5 años o usuario sin correo; 403 fuera de su alcance.
- **Alcance** (`ServicioFichasSinContactar.Alcance`, el de las fichas sin contactar): su equipo, o todos si puede ver los rapports de todos
  (`ReglaRapportsFiltrados.PuedeVerTodos`). «Todos» son los vendedores de calle (`Vendedores.Estado` 0) y el de peluquería (4, Israel), sin NV. Un jefe
  de equipo sin el permiso de «todos» recibe SU equipo: para que le salga Israel tiene que estar en su equipo o tener el permiso.
- **Qué fichas entran (Sancho, 29/12/26): solo los clientes activos, con todos sus contactos.** Un cliente es activo si tiene al menos un
  contacto sin anular (Estado >= 0); de él salen todos sus contactos, también los anulados, con la columna «Estado». El que tiene todos los
  contactos anulados no sale. Un único sitio: `ReglaInformeClientes.ClientesQueEntran`. Ojo: un contacto anulado que ya ha pasado al vendedor
  NV no es de ningún vendedor de calle y no sale.
- **Filas**: una por contacto con el vendedor de su ficha y otra por cada vendedor que lleve algún grupo de producto de ese contacto
  (`VendedoresClienteGrupoProducto`; así salen todas las de Israel, compartidas o no). El estado de esa fila es el de su asignación, como en la
  cobertura de cartera (si la ficha está anulada, anulada).
- **Cada cifra va a UNA fila**, así que la suma de una columna es el total real de esas carteras: al contacto de la línea o del rapport; si ese
  contacto ya no existe en la ficha, al principal. Ventas y pedidos de un grupo de producto que lleva otro vendedor (la peluquería) son de ese
  vendedor, y lo demás, del de la ficha. Un pedido con parte de los dos reparte el importe y se cuenta una vez, en la fila que más lleva (empate:
  la de la ficha). Los rapports son del vendedor de grupo si los escribió él; los de cualquier otra persona, de la fila de la ficha.
- **Ventas**: base imponible con los MISMOS filtros del resumen de ventas (`GestorResumenVentasUnionLaser.FILTRO_FACTURAS`, `FILTRO_ALBARANES`,
  `ES_UNION_LASER`, constantes compartidas): facturas por su fecha y, además, albaranes de fin de mes sin facturar (en las anuales, solo los del año en
  curso). Los años son los tres anteriores y el vigente, sin depender del periodo. Se atribuyen por la cartera de HOY, no por el vendedor que tenía
  la línea al venderse: por eso el total de un vendedor no tiene por qué ser el de su resumen de ventas.
- **Unión Láser, cursos (grupo CUR) y cosmética (COS)** son totales aparte de las columnas de familia: no se suman a ellas. Las celdas de una familia
  sin venta van vacías; las demás cifras, a 0.
- **Actividad**: rapports vigentes (0) y no contactados (1); visitas V; llamadas T y W (WhatsApp). Efectivo = Estado 0 y con comentario; no se
  interpreta el texto.
- **Pedidos**: por la fecha del pedido, sin notas de entrega, rectificativas, líneas en presupuesto ni pedidos sin ninguna unidad en positivo. Uno
  repartido entre las empresas 1 y 3 se cuenta una vez (por su número). Importe medio = total de la fila / número; 0 sin pedidos.
- **Fecha de creación** = `Clientes.FechaAlta` (Scripts/Issue716_DatosParaModelos.sql): en las fichas antiguas es APROXIMADA (primer pedido o rapport).
- **SQL SIN MEDIR** (`LectorInformeClientesSql`; en la medición nocturna, «ak»): ocho lecturas agregadas con NOLOCK sobre `#cli` (los clientes de esos vendedores), ninguna por fila.
- Tests: `InformeClientesTests` (reglas, Excel, correo, trabajo y endpoint) e `InformeClientesLocalDbTests` (las consultas contra SQL de verdad).
