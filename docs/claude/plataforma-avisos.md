# Plataforma: avisos, correos y ELMAH

Documentación de NestoAPI para Claude, por temas (el índice está en `CLAUDE.md`). Notificaciones urgentes, remitente de los correos, novedades, usuario y credenciales en ELMAH.
Lo nuevo de este tema se apunta aquí, en su sección o en una nueva; en `CLAUDE.md` solo se toca su línea del índice.

### Notificaciones urgentes (NestoAPI#775, 31/10/26)
- La urgencia va **por tipo**, en código: lista blanca `NotificacionesUrgentes.TIPOS` (`Infraestructure/Notificaciones/NotificacionesUrgentes.cs`).
  Hoy solo `AutorizacionReembolsoReparto` (#773). Al guardarse en el buzón de Nesto, además de `hayNotificacionesNuevas` se manda
  `hayNotificacionUrgente` (AvisosHub) y Nesto abre una ventana roja con pitido. Datos["referencia"] identifica lo que hay que contestar.
- Al contestarse: `notificacionResuelta` {Tipo, Referencia, Respondio, Resultado} a todos los destinatarios → se cierra en todos los Nesto.
- `GET api/Notificaciones/Urgentes`: las urgentes del buzón del usuario (24 h) que siguen pendientes (cada tipo con su
  `IComprobadorUrgentesPendientes`). Nesto lo pide al arrancar y en cada (re)conexión; sin sondeo.
- Autorización de reembolso: el primer aviso va SOLO a Administración; a los 2 min (`BackgroundJob.Schedule`,
  `EscaladoAutorizacionesReembolsoJobs`) si sigue Pendiente va también a Dirección (menos los que ya son de Administración) y vuelve a sonar
  en Administración. La revisión de las telefónicas sigue yendo a las dos. `POST …/Envios/{id}/Autorizacion` devuelve `Conectados`
  (Administración con Nesto abierto, `UsuariosConectadosNesto.Conectados`) y `ConectadosNombres`.

### Correos mandados a mano a nombre de quien los manda (sugerencia 1167, 11/11/26)
- Pedido, presupuesto y mandato (`GestorEnvioDocumentosCorreo`) y facturas A MANO (`GestorFacturas.EnviarFacturasACorreo`, vía
  `RemitenteDelUsuario`, que solo pone `FacturasController`): From con la MISMA dirección de la serie (Office 365 autenticado rechaza
  otra) y nombre «{Nombre} - Nueva Visión»; Reply-To y copia a su CorreoDefecto; firma con su nombre, el teléfono de la firma de la
  serie y su correo. Nombre = `Vendedores.Descripción` del vendedor (claim «Vendedor» o ParametrosUsuario «Vendedor»), si no, el usuario.
  El envío diario y la factura de Verifactu no cambian.

### Correos y WhatsApp a nombre de quien los manda: flecos (NestoAPI#854, NestoApp#272, 11/11/26)
- `ServicioCorreoElectronico.EnviarCorreoSMTP` apunta en ELMAH el correo que el SMTP rechaza tras el reintento (asunto, From, To, motivo).
- `ProveedorDocumentosCorreo.NombreVendedorDelUsuario` (claim «Vendedor» o parámetro «Vendedor»; null si no se conoce, SIN caer al usuario):
  firma del WhatsApp (`GestorEnlacesDescarga.Firma`, `EnlaceDescargaDTO.Remitente`). `FacturasController` pasa ya el claim al remitente.

### Novedades por Id (NestoAPI#495, 11/11/26)
- `GET api/Novedades?ambitos=NestoApp,NestoAPI&desdeId=n` (`ambitos` manda sobre `ambito`; sigue el filtro por perfiles). Parámetros
  `UltimaNovedadVistaApp`/`UltimaNovedadVista` por ParametrosUsuario (`Scripts/Issue495_UltimaNovedadVista.sql`). Una sugerencia implementada
  conserva su Id antiguo: con `desdeId` no sale. NestoApp ya lo usa (2.28.0); el lado Nesto, pendiente.

### Novedades de una versión por la API, sin scripts de sa (NestoAPI#890, 26/11/26)
- En vez de `Scripts/Novedades_X_Y_Z_R.sql`: `Scripts/PublicarNovedades.ps1 -Version 1.10.68.0 -Fichero novedades.json` (ensayo, pregunta y carga;
  token de Windows). Todo Dirección/Informática (403 de usted), errores {Message} con su estado. `ServicioNovedadesVersion` + LAS REGLAS (puras)
  `ReglasNovedadesVersion` (`Infraestructure/Novedades/NovedadesVersion.cs`), SQL en `RepositorioNovedadesVersionSql`.
- `POST api/Novedades/Version?ensayo=false` {Version, Fecha? (hoy), Ambito Nesto|NestoAPI|NestoApp|Ariadna (1.x escritorio, 2.x apps: si no
  cuadra, 400), Novedades [{Categoria Nuevo|Mejorado|Corregido, Titulo ≤200, Descripcion ≤1000, Perfiles?, SugerenciaId?}] (1..100, títulos sin
  repetir)} → {Version, Ambito, Fecha, Ensayo, Creadas, YaEstaban, SugerenciasImplementadas [{Id, SugerenciaId, Categoria, Titulo}], Mensaje}. Todo se
  valida antes de escribir; idempotente por Versión + Ámbito + Título (INSERT … WHERE NOT EXISTS, applock `NovedadesVersion:{ámbito}:{versión}`, una
  transacción y UNA fila en Modificaciones, Tabla `Novedades`, Anterior «NovedadesVersion|ámbito|versión»). Con `SugerenciaId` no crea otra: la pasa a
  Implementada por el MISMO camino que `PUT api/Novedades/Sugerencias/{id}` (y sus perfiles si vienen; rastro «SugerenciaImplementada|id»); ya
  implementada en esta versión = YaEstaban; en otra, 409; no existe o no es sugerencia, 400.
- `GET api/Novedades/Version?version=&ambito=` (la versión va en la consulta: con puntos en la ruta IIS no la sirve) → [{Id, Version, Fecha,
  Categoria, Titulo, Descripcion, Ambito, Publicada, Perfiles, EsSugerencia}]. `PUT api/Novedades/{id}` {Titulo?, Descripcion?, Categoria?, Perfiles?,
  Publicada?} (null = no tocar; solo filas con versión: una sugerencia sin implementar → 409, va por su PUT; título repetido en la versión → 409) →
  la fila. `DELETE api/Novedades/{id}` → 204; nunca una sugerencia ni una con comentarios o votos (409: despublíquela); con adjuntos/capturas/vídeo
  (FK) también 409. Rastro en Modificaciones (antes y después). `Scripts/Issue890_NovedadesGrants.sql` (sa): el DELETE en dbo.Novedades.

### Endpoints que no llevaban [Authorize] (auditoría de seguridad, 26/11/26)
- Cerrados (`[Authorize]`), porque todos sus llamantes conocidos mandan token: `GET api/ExtractosCliente/DeudaVencida` (Nesto, ficha de cliente, por
  `ClienteApiFactory`) y `GET api/AlbaranesVenta` (Nesto, `PedidoVentaService.CargarAlbaran`). El 27/11/26, `api/Clientes/CambioFiscal/Previa`,
  `…/Copiar` y `…/PasarPedidos` (#876; Nesto, `CambioFiscalService`, con token); los de `…/Iva`, `…/DescuentosPactados` y `…/Equivalentes` ya nacieron con él.
- SIN cerrar a propósito: `GET api/ExtractosCliente/EnviarCorreoDomiciliacionDia` (ningún repositorio ni job lo llama: será una tarea programada de
  fuera, quizá sin token) y `PUT api/ParametrosUsuario` (Nesto guarda sus preferencias con `Configuracion.GuardarParametro`/`GuardarParametroSync`, un
  HttpClient SIN token; NestoApp sí lo manda). En el PUT, LA REGLA (pura) `ReglaCambioParametroUsuario` (`Infraestructure/ParametrosUsuario/`): las claves
  de permiso (`PermitirCrearPedidoConErroresValidacion`, `InventarioBorrarFilas` y las que empiezan por `Permitir`, `Cupones.`, `NestoViejo_`,
  `Validacion.`) y la fila «(defecto)» solo Dirección/Informática con token; un usuario identificado solo SUS filas; sin token, lo de siempre (sus
  preferencias) salvo esas → 403 de usted. Para cerrarlo del todo: que Nesto guarde por `ClienteApiFactory` y entonces `[Authorize]`.
- **El PUT ya no da 404 a un parámetro con «(defecto)» (incidencia 1481, Lidia 26/11/26)**: la casilla de los borradores de Nesto decía «No se ha
  podido guardar su preferencia» porque el PUT solo MODIFICABA y el usuario aún no tenía su fila de `PlantillaBorradorActualizarCargado` (tampoco había
  «(defecto)»: la crea el script del commit 998a7ad9). Ahora, DESPUÉS de la regla de permisos, LA REGLA (pura) `ReglaGuardarParametroUsuario.Decidir`
  (`Infraestructure/ParametrosUsuario/GuardadoParametroUsuario.cs`): fila del usuario → se modifica (como siempre); sin ella pero con la «(defecto)» de la
  clave → se CREA la del usuario con el valor pedido (Usuario2 = el enviado o el usuario; fecha = la enviada o ahora), 204; sin ninguna → 404 de usted
  «El parámetro X no está dado de alta: avise a Informática.» y una línea en ELMAH por empresa + clave y día (en memoria, `AvisoParametroNoDadoDeAlta`).
  Núcleo `ServicioGuardarParametroUsuario` sobre `IAlmacenParametrosUsuario` (EF en producción; `AlmacenParametros` sustituible en los tests).

### ELMAH User Sync (05/12/25)
ELMAH no mostraba el usuario en los errores porque OWIN/JWT no sincroniza automáticamente el usuario con `HttpContext.Current.User`.

**Solución implementada**:
1. **`UserSyncHandler.cs`**: DelegatingHandler que copia `request.GetRequestContext().Principal` a `HttpContext.Current.User`
2. **`WebApiConfig.cs`**: Registra el handler con `config.MessageHandlers.Add(new UserSyncHandler())`

**IMPORTANTE - NO usar TokenValidationParameters (09/12/25)**:
El commit c4cbbd1 añadió `TokenValidationParameters` a `JwtBearerAuthenticationOptions`, pero esto causaba
que OWIN ignorara `AllowedAudiences` e `IssuerSecurityKeyProviders`, rechazando todos los tokens JWT.
Ver `StartupJwtConfigurationTests.cs` para detalles del bug y su documentación.

**Flujos de autenticación soportados**:
| Aplicación | Endpoint | Usuario en ELMAH |
|------------|----------|------------------|
| NestoApp (vendedores) | `/oauth/token` | `UserName` de Identity |
| Nesto (empleados) | `/api/auth/windows-token` | `DOMINIO\Usuario` |
| TiendasNuevaVision (clientes) | `/api/auth/token` | `email` |

**ELMAH sin credenciales (25/11/26)**: el `errorLog` del Web.config es `NestoAPI.Infraestructure.ErrorLogSinCredenciales, NestoAPI` (hereda de
`SqlErrorLog`; volver atrás = `type="Elmah.SqlErrorLog, Elmah"`). Antes de guardar, LA REGLA (pura) `ReglaElmahSinCredenciales` (`Infraestructure/
ElmahSinCredenciales.cs`) oculta en una COPIA del error las variables, campos del formulario y parámetros cuyo nombre contiene AUTHORIZATION, COOKIE, TOKEN,
SECRET, PASSWORD o APIKEY («(oculto)»; Authorization conserva el esquema: «Bearer (oculto)»), esas líneas dentro de ALL_HTTP/ALL_RAW, los parámetros sensibles de
QUERY_STRING y el Referer, y todas las cookies. Nunca lanza (si falla, se guarda tal cual). Los errores ya guardados no se tocan.

Related files:
- `Infraestructure/UserSyncHandler.cs` - DelegatingHandler para sincronizar usuario
- `App_Start/WebApiConfig.cs` - Registro del handler
- `StartupJwtConfigurationTests.cs` - Documentación del bug de TokenValidationParameters

### Endpoints que aún aceptan llamadas sin token: rastro antes de cerrarlos (26/11/26)
- `GET api/ExtractosCliente/EnviarCorreoDomiciliacionDia` y `PUT api/ParametrosUsuario` siguen SIN `[Authorize]` (no se cierran todavía). Cuando llegan sin
  token, `RastroLlamadasSinToken.Apuntar` (`Infraestructure/RastroLlamadasSinToken.cs`) deja en ELMAH «[Sin token] {ruta} desde {IP}, User-Agent {…}» como mucho
  UNA vez al día natural por endpoint e IP (`MemoriaRastroSinToken`, en memoria: tras reiniciar el sitio se vuelve a apuntar). IP: X-Forwarded-For o
  UserHostAddress. La respuesta no cambia; nunca lanza. Para cerrarlos: buscar «[Sin token]» en ELMAH unos días y avisar a quien salga.
- **`PlantillaVentasController` entero: CERRADO con `[Authorize]` en la clase (OK de Carlos 15/12/26)**. Del 02/12/26 al 15/12/26 llevó el
  filtro `[RastroSinToken]` (`RastroSinTokenAttribute`, en `Infraestructure/RastroLlamadasSinToken.cs`: «[Sin token] GET api/PlantillaVentas/…»
  en ELMAH una vez al día por endpoint e IP, con la plantilla de la ruta y el nombre de la acción). Solo vio llamadas sin token de pruebas manuales
  de Carlos (14/12, curl y Python): ningún cliente real. Comprobado leyendo el código: Nesto (`ClienteApiFactory` + `AuthTokenHandler`), NestoApp
  (`auth.interceptor.ts` global sobre `URL_SERVIDOR`) y TiendasNuevaVision (cliente «MyHttpClient» con `AuthHeaderHandler`) mandan el token en
  todas sus llamadas a `api/PlantillaVentas`; nada interno de la API la llama por HTTP. Única salvedad en Nesto: `ServicioDireccionesEntrega` con
  el constructor de un argumento crea un `HttpClient` sin token, pero en producción el contenedor usa el de dos (con la fábrica); solo lo usan
  tests. Ninguna acción lleva `[AllowAnonymous]` (test `PlantillaVentasController_ExigeTokenYSinRastroNiAllowAnonymous`). El atributo
  `RastroSinTokenAttribute` se quedó en el código (por si hacía falta para otro controlador; desde el 17/12/26, en los GET de `api/ExtractosCliente`, abajo); `RastroLlamadasSinToken.Apuntar` sigue
  en uso en los dos endpoints de arriba. Los filtros `[CerradoAClientesTienda]`/`[AbiertoAClientesTienda]` no cambian: los clientes de la tienda
  traen token y siguen con su 403. Las acciones `Get/Put/Post/DeleteLinPedidoVta` del final del controlador están COMENTADAS (`/* … */`): no
  existen y ningún cliente las llama.
- **Los GET de `api/ExtractosCliente` sin `[Authorize]`: rastro, SIN cerrar (Carlos 17/12/26: «registrar y luego cerrar»)**. Las cuatro acciones
  `GetExtractosCliente(cliente…)`, `GetExtractosCliente(empresa, cliente, tipoApunte, fechas…)`, `GetExtractoCliente(id)` y
  `GetExtractoCliente(empresa, asiento)` llevan `[RastroSinToken]`: «[Sin token] GET api/ExtractosCliente (acción) desde {IP}, User-Agent {…}».
  Además, `RastroLlamadasSinToken.ApuntarSiOtroCliente` apunta «[Otro cliente] …» cuando un token de cliente de la tienda (claim «cliente») pide
  OTRO cliente: el atributo lo mira en el argumento `cliente`; por id y por asiento, la acción con los clientes que ha leído. Sin números de
  cliente en el texto, el mismo tope (una vez al día por endpoint e IP, clave aparte) y la respuesta no cambia. Test
  `ExtractosClienteController_LosGetSinAuthorizeLlevanElRastro`. Quién los llama (leyendo el código): Nesto (Cajas: `?cliente=`, `?empresa&asiento`;
  `SelectorFacturas`: `?empresa&cliente&tipoApunte`), NestoApp (`extracto-cliente.service.ts`) y TiendasNuevaVision (`EstadoPagosService`,
  `FacturasService`, con el cliente de su token). **Para cerrarlo falta**: unos días de ELMAH sin «[Sin token] GET api/ExtractosCliente» de
  clientes reales (o avisar a quien salga) y sin «[Otro cliente]»; entonces `[Authorize]` en las cuatro, 403 `MENSAJE_OTRO_CLIENTE`
  (`ValidadorAccesoCliente.PuedeVerDatosDeCliente`) en las dos con `cliente` y `[CerradoAClientesTienda]` en las de id y asiento (la tienda no
  las usa), quitar el rastro y su test pasa a exigir `[Authorize]`.

### Medir de noche las consultas nuevas del día (POST api/Diagnostico/MedirConsultas, 01/12/26)
- Carlos: «que las lance el servidor de noche». Las consultas nuevas que no se han podido medir contra datos reales (en horario no se recorren tablas
  grandes) las mide Hangfire fuera de horario. `DiagnosticoController` (Dirección e Informática, `CalidadPedidoPerfectoController.PuedeVer`):
  `POST api/Diagnostico/MedirConsultas?hora=&ensayo=` programa UN trabajo (`BackgroundJob.Schedule`, cola «indicadores», sin reintentos). Sin `hora`,
  las 22:30 de hoy (Madrid) o, si ya han pasado, a los 5 minutos; con `hora`, ni pasada, ni en horario (L-V 8-20), ni a más de 7 días. `ensayo=true`
  no programa nada y devuelve la lista. `GET api/Diagnostico/MedirConsultas/Ultima`: la última guardada (404 si no hay en 30 días).
- El trabajo (`Infraestructure/Diagnostico/MedicionConsultas.cs`) ejecuta UNA detrás de otra las consultas de `CatalogoMedicionConsultas` por su
  camino real, cada una con su contexto a 120 s y SIN SaveChanges (nada de avisos, correos, campana ni rastro): albaranes sin facturar del mes anterior
  (empresas 1 y 3), «ya avisado» de ese aviso, prepagos huérfanos y sus posibles destinos, estado del último cobro TPV autorizado, resumen de ventas
  con Unión Láser aparte (mes anterior y año, solo facturas) contrastado con el oficial, vista previa del fin de mes (1 y 3), cambio de plazos de un
  grupo en ENSAYO y autorizaciones pendientes. Mide con `Stopwatch`, cuenta filas y apunta el error de cada una sin parar las demás.
- Resultado: UNA entrada en ELMAH «[Medición de consultas dd/MM/yy]», con la fecha del día (usuario «Sistema (medición de consultas)»), y lo mismo en
  `Modificaciones` (Tabla «MedicionConsultas», JSON en Nuevo). Tras la cabecera, lo que hay que leer cada mañana: «HAN FALLADO (n): …» y «MÁS DE 2 S (n): …»,
  de más a menos; después, una línea por consulta.
- **Todas las madrugadas a las 4:30** (Carlos 30/12/26): job de Hangfire `diagnostico-medir-consultas` (`MedirDeMadrugada`), el mismo trabajo. Hasta entonces solo
  se medía si alguien llamaba al POST, y desde el 01/12 no lo había hecho nadie. Interruptor `Diagnostico.MedirConsultas` en ParametrosUsuario «(defecto)»: sin fila =
  encendido; «0» o «Apagado» lo para. El POST sigue igual. Va por la cola «indicadores», de un solo trabajador: lo que esa cola tenga a las 4:40, 4:45 o 5:00 espera a que acabe.
- **NORMA: una consulta nueva «SIN MEDIR» se añade al catálogo en el MISMO commit** (`MedicionConsultasRecientes.cs`, por su camino real, solo lectura, sin
  SaveChanges ni avisos) y el doc de su tema dice su letra. Los parámetros salen de `MuestraMedicion` (el cliente, proveedor, aparato… con más movimiento, buscados en
  el momento), nunca de un dato fijo. La última es siempre «z1» (los invariantes, que entran solos).
- Añadidas el 30/12/26, «aa» a «aw»: pendientes del picking (ab), aviso de envío de hoy (ac), lista del picking por tandas y «Sale hoy» (ad, ae), deuda en anomalías
  (af), envíos y retornos de los recibos retenidos (ag, ah), Rapports (ai), abandono (aj), informe de clientes (ak), fichas sin contactar (al), plazo de pago (am), facturas
  anteriores (an), pendientes (ao), pago (ap) y documentos (aq) de proveedor, aparatos (ar, as, at), maestros (au), Diario (av) y kits de Amazon (aw).
- **Fuera del catálogo**, por escribir o bloquear: contabilizar el Diario (`SQL_LINEAS_BLOQUEANDO`), el movimiento bloqueado al liquidar con un proveedor, `LeerPago` (solo vale
  dentro de la transacción que lo crea), enlazar documentos (`SQL_ENLAZAR`, `SQL_PONER_ENLACE`), congelar la lista y «Sale hoy» (`SQL_SALE_HOY`), y las dos lecturas de la vuelta de una diferencia de reposición.

### Clientes de la tienda (TNV) en PedidosVenta y PlantillaVentas (NestoAPI#190, 01/12/26)
- El token de la app de clientes (`/api/auth/token`, `/api/auth/prestashop-login`; claim «cliente», `ValidadorAccesoCliente.EsClienteTienda`)
  entraba en TODO `PedidosVentaController` (solo exige `[Authorize]`): listar los pedidos de cualquier vendedor o cliente, leer importes, guardar,
  borrar, retener, unir, cambiar el cliente, documentos de impresión, facturas… Y en `PlantillaVentasController` (entonces SIN `[Authorize]`; con él desde el 15/12/26) los datos de
  cualquier cliente por parámetro. Lo primero se cerró en f6f77a1a (`GetPedidoVenta` y `GetVersionPedido`, 404 al ajeno); esto es el resto.
- UNA pieza: `[CerradoAClientesTienda]` (`Infraestructure/Seguridad/CerradoAClientesTiendaAttribute.cs`, filtro de autorización). Con token de
  cliente de la tienda → 403 «Esta operación no está disponible para clientes de la tienda. Si necesita algo de un pedido, póngase en contacto con
  nosotros.» (`MENSAJE_OPERACION_INTERNA`) sin ejecutar la acción. LA REGLA (pura) `SeCierra(usuario, abierta)`. Empleados (Nesto), vendedores
  (NestoApp) y llamadas sin token: el filtro deja pasar SIEMPRE; no se ha añadido ningún `[Authorize]`.
- En `PedidosVentaController` va EN LA CLASE: toda acción nueva nace cerrada a los clientes. Se abren con `[AbiertoAClientesTienda]` (y la acción
  comprueba que sea lo suyo con `ValidadorAccesoCliente.PuedeVerDatosDeCliente`/`PuedeVerPedidoDe`). Abrir otra es una decisión: el test
  `PedidosVenta_SoloSuPedidoSuVersionYLosPortesEstanAbiertos` lo recuerda.
- Solo actúa en el pipeline HTTP: `PedidosClienteController` (#436, el carrito de TNV) sigue creando pedidos llamando a `PostPedidoVenta` en
  directo, sin pasar por el filtro.
- Qué usa TNV (repositorio, 01/12/26): `POST api/PedidosVenta/CalcularPortes` (PortesService) y `GET api/PlantillaVentas?empresa&cliente`
  (Productos comprados, con SU cliente). Sus pedidos van por `api/Pedidos/Cliente…` (PedidosClienteController), que no se ha tocado.

| Acción (ruta) | Con token de cliente de la tienda, antes | Ahora |
|---|---|---|
| `GET api/PedidosVenta?empresa&numero` (GetPedidoVenta) | cualquier pedido | solo los suyos; ajeno → 404 (f6f77a1a) |
| `GET api/PedidosVenta/{empresa}/{numero}/Version` | cualquier pedido | solo los suyos; ajeno → 404 (f6f77a1a) |
| `POST api/PedidosVenta/CalcularPortes` | cálculo puro (CP y base) | igual: abierto, lo usa TNV |
| `GET api/PedidosVenta` (sin parámetros, `?vendedor`, `?vendedor&cliente`, `?vendedor&estado`) | pedidos, importes y direcciones de cualquier vendedor/cliente | 403 |
| `GET …/ParaAgencia`, `…/ParaAgencia/SituacionLineas`, `GET/POST …/ParaPlantilla`, `GET …/PendientesEntregar(/Excel)`, `GET …/{empresa}/{pedido}/NotasEntregaSinFecha`, `GET/POST …/FechaEntregaAgencia`, `GET …/{empresa}/{numero}/Retencion`, `GET …/Retenidos`, `GET …/ImporteReembolso`, `…/AvisoReembolso`, `…/PrepagosPendientes`, `…/PorReferenciaCanal`, `…/PorCanalExterno`, `GET …/CalcularPortes?empresa&pedido`, `…/{empresa}/{numeroPedido}/DocumentosImpresion`, `…/ClientePorFactura`, `…/BuscarLineas`, `…/Almacenes`, `…/Series`, `…/GruposProducto`, `…/FechaAjustada`, `…/DebeImprimirDocumento`, `GET …/PonerDescuentoTodasLasLineas` (devuelve las líneas de un pedido con el descuento, no guarda) | leer pedidos, líneas, importes, datos de envío o de facturas de cualquier cliente (y listas internas) | 403 |
| `POST …/ModoServicioSugerido`, `…/ModoFacturacionSugerido`, `…/OpcionesModos`, `…/OfertasSugeridas`, `…/SePuedeServirPorAgencia` | simulaciones con un pedido inventado o ajeno | 403 |
| `POST api/PedidosVenta` (PostPedidoVentaUnaVez), `PUT api/PedidosVenta`, `DELETE api/PedidosVenta` | crear, modificar o borrar cualquier pedido | 403 (TNV crea por `api/Pedidos/Cliente`) |
| `POST …/{empresa}/{nota}/FechaEntrega`, `…/ServirPendienteAlHaberStock`, `…/CambiarCliente`, `…/Retener`, `…/Liberar`, `…/AvisarLogisticaAplazamiento`, `…/UnirPedidos`, `…/CopiarFactura` | modificar pedidos ajenos, avisar a logística, copiar facturas | 403 |
| `GET api/PlantillaVentas?empresa&cliente` | la plantilla (lo comprado) de cualquier cliente | solo la suya; otro → 403 «Solo puede consultar los datos de su propio cliente.» (`MENSAJE_OTRO_CLIENTE`) |
| `GET api/PlantillaVentas` direcciones (`clienteDirecciones`), últimas ventas (`clienteUltimasVentas`), `GetCargarPrecio` (`cliente`), pedidos pendientes (`clientePendientes`), `…/PedidosPendientesDetalle` | direcciones, precios y pedidos de cualquier cliente | 403 (por acción; la app no los usa) |
| Resto de PlantillaVentas (buscar producto, stock, condiciones, PonerStock, ProductosBonificables) | datos de producto, no de un cliente | sin tocar |

- Pendiente / dudas: los módulos de PrestaShop reciben el MISMO token (prestashop-login) y no hay clon local para comprobar qué llaman; si alguno usa
  un endpoint de PedidosVenta distinto de CalcularPortes, ahora recibe 403 (buscar 403 de clientes en los registros de IIS). `PlantillaVentasController`
  sigue SIN `[Authorize]`: sin token se lee todo (no se ha tocado: cerrarlo afecta a NestoApp y Nesto y es otra decisión). Si una cuenta de Identity de un empleado tuviera un
  claim «cliente» en AspNetUserClaims, se la trataría como cliente de la tienda (mismo criterio que el resto de `EsClienteTienda`).

## Bloque único de la app en los correos a clientes (09/12/26)

Un solo bloque para todos los correos que invitan a la app de clientes (`Infraestructure/Clientes/AccesoApp/BloqueAppCorreo.cs`; detalle en
`docs/claude/clientes.md`, «Más clientes dentro de la app»). Quien monte un correo nuevo a clientes con la app llama a
`BloqueAppCorreo.Html(CorreoConBloqueApp.X, empresa, cliente, para)` y lo pone tras el contenido y antes de la firma; para un tipo nuevo, su
valor del enum con su utm_source y su ventaja en `PlantillaBloqueApp`. No se duplica el HTML del bloque en ningún correo.

## Red de seguridad contra datos a medias, capa 1: «[Escritura a medias]» (incidencia 1629, 10/12/26)

El 10/12 una petición guardó (líneas de una nota como entregadas y filas en `PreExtrProducto`), después falló el procedimiento de stock, devolvió
400 y NADA llegó a ELMAH: el dato se quedó a medias sin que nadie se enterase (detalle en `docs/claude/pedidos-venta.md`). Carlos quiere una red
transversal. Esta capa **SOLO REGISTRA**: no cambia ninguna respuesta ni ningún job y nunca lanza (todo en try/catch; ante la duda, no hace nada).

- **Qué registra**: petición que termina en **≥ 400 o con excepción** (o job de Hangfire que FALLA) habiendo dejado escrituras **CONFIRMADAS** que
  cuentan → UNA entrada en ELMAH, Type `EscrituraAMedias`, mensaje «[Escritura a medias] POST api/PedidosVenta/1/931675/EntregarAhora → 400:
  LinPedidoVta U×3, PreExtrProducto I×3, EXEC prdExtrProducto ✗» (ruta sin la query). En el detalle: plantilla de la ruta, usuario, lo guardado que
  cuenta, lo que falló, lo guardado que no cuenta, lo deshecho, lo que quedó sin confirmar, el mensaje real del error SQL de cada comando fallido
  (hasta 5, recortados), el cuerpo del error devuelto (el objeto del `ObjectContent` en JSON, 1000 caracteres) y la excepción. NUNCA valores de
  parámetros. Topes: 60 tablas/procedimientos por petición, 2000 escrituras pendientes, 500 caracteres de mensaje y 8000 de detalle.
- **Cómo** (`Infraestructure/Diagnostico/EscriturasAMedias/`): `EscrituraAMediasHandler` (DelegatingHandler, en `WebApiConfig` DESPUÉS de
  `UserSyncHandler`) abre un `ContextoEscrituras` por petición en un `AsyncLocal` (`DetectorEscriturasAMedias.Actual`, el patrón de
  `UsuarioAuditoriaHelper.FijarNombreDelToken`) y lo cierra al terminar. `InterceptorEscriturasAMedias` (`IDbCommandInterceptor` +
  `IDbTransactionInterceptor`, en `Global.asax` junto al de CONTEXT_INFO) clasifica cada comando de EF con `ClasificadorComandosSql` (sin regex: el
  SELECT de EF se descarta leyendo la primera palabra; INSERT/UPDATE/DELETE/MERGE/TRUNCATE/EXEC, también tras SET/DECLARE de una línea, con
  `EXEC @r = prd…`, procedimientos de función importada, `sp_executesql N'…'` por dentro, alias de `UPDATE l … FROM Tabla l`; lo que empieza por IF/BEGIN
  se recorre como mucho 8000 caracteres; tablas `#t`/`@t` no cuentan). Al EMPEZAR guarda el contexto, la transacción de EF y la ambiente; al TERMINAR:
  fuera de transacción = confirmada; dentro, pendiente hasta el `Committed` de ESA transacción de EF y/o el `TransactionCompleted` de la ambiente
  (por su LocalIdentifier); `RolledBack` o `Disposed` sin commit = descartada; el comando que falla guarda su mensaje. Sin contexto no hace nada.
- **Comprobado contra SQL de verdad** (LocalDB, `EscriturasAMediasLocalDbTests`, EF en un AppDomain aparte): la transacción interna de
  `SaveChanges`/`SaveChangesAsync` y de `ExecuteSqlCommand` pasa por `Committed`; `BeginTransaction` + Rollback, Dispose sin commit y `TransactionScope`
  sin Complete descartan; el caso real (SaveChanges y después un procedimiento con RAISERROR 16) se registra con el mensaje del RAISERROR.
- **Lo que NO cuenta** (`ExclusionesEscrituraAMedias.Nombres`, la lista en un solo sitio): rastro y contadores (`Modificaciones`, `ELMAH_Error`,
  `PedidosVentaCreadores`, `ContadoresGlobales`, `Nesto_sync`), señales y mediciones (`CalidadEventos`, `CalidadLecturasDeMas`,
  `RemesasModeloEntrenamientos`, `PlazosProveedoresModeloEntrenamientos`), sombra y lo enseñado (`ModoServicioSombra`, `PreciosMediosSombra`,
  `SugerenciasProductosSombra`, `SugerenciasProductosMostradas`, `SugerenciasProductosSesiones`, `OfertasClienteMostradas`, `NestoViejoSombra`,
  `GlobosVistos`, `NovedadesVideoReproducciones`) y procedimientos que no escriben datos (`sp_getapplock`, `sp_releaseapplock`,
  `sp_set_session_context`, `prdFechaEsVálida`, `prdProductosAlquilerLista`, `prdUbicacionesParaInventario`, `prdAjustarDíasPagoCliente`). Para
  ampliarla, añadir el nombre.
  - `prdAjustarDíasPagoCliente` (11/12/26): falso positivo del 10/12/26 17:16, un POST api/PedidosVenta con 400 PEDIDO_VALIDACION_FALLO salía
    como «Ha quedado guardado (cuenta): EXEC prdAjustarDíasPagoCliente». Es un cálculo puro: lee DíasPagoClientes y devuelve @FechaOut, no
    escribe nada (test de regresión `Contexto_PrdAjustarDiasPagoCliente_NoCuenta`).
- **`[EscrituraParcialEsperada("motivo")]`** (filtro de acción): la acción cuyo 4xx deja rastro A PROPÓSITO fuera de esas tablas no se registra. Hoy
  no lo lleva ninguna: el 409/201 del pedido duplicado y los topes del acceso a la app guardan en memoria, y el resto del rastro va a tablas excluidas.
- **Jobs de Hangfire**: `FiltroEscrituraAMediasHangfire` (`IServerFilter` en `GlobalJobFilters`, en `Startup.ConfigureHangfire`): «[Escritura a
  medias] Hangfire Clase.Metodo (job N) → falló: …», usuario «Sistema (Hangfire)». Los jobs que se tragan su error no se ven. Cada reintento que falle
  con escrituras es una entrada.
- **Interruptor**: ParametrosUsuario empresa 1 «(defecto)» `Diagnostico.EscrituraAMedias`: sin fila o cualquier valor = encendido (solo registra);
  «0» = apagado. Caché de 5 minutos; si no se puede leer, encendido. `Scripts/Incidencia1629_EscrituraAMedias_Interruptor.sql` (SIN LANZAR) crea la fila
  con «1» para poder apagarlo por `PUT api/ParametrosUsuario` sin script.
- **Consulta**: `GET api/Diagnostico/EscriturasAMedias?dias=7` (1 a 31; Dirección e Informática; las 200 más recientes: ErrorId, FechaUtc, Usuario,
  Mensaje; el detalle, en ELMAH por su ErrorId). Una consulta a `ELMAH_Error` por Application + TimeUtc + Type, NOLOCK y fuera de la transacción.
  Medición nocturna «z». Los avisos, solo a Informática (por ELMAH); nada a los usuarios.
- **Límites**: no ve lo que no pasa por EF (ADO.NET propio con `new SqlConnection`, `db.Database.Connection.CreateCommand()`, ELMAH, Hangfire);
  una transacción `SqlTransaction` propia confirmada fuera de EF se queda «sin confirmar» (no cuenta: falso negativo, nunca falso positivo); lo que
  haga una tarea suelta después de cerrarse la petición no cuenta; una acción que escribe y devuelve 4xx a propósito saldrá hasta que lleve el atributo.
- **Arreglos puntuales del estudio**: `UbicacionService.PersistirMontarKit` ya no se traga el error en `Console.WriteLine`: ELMAH «[Montar kit] …»
  (sigue devolviendo 0; desde el 11/12/26 va por el núcleo de la capa 2 y la entrada es «[Todo o nada] Montar kit deshecho: traspaso N: …»).
  `GestorFacturacionRutas` (catch de nota de entrega, albarán y traspaso por pedido) NO se ha tocado: la nota ya olvida lo suyo
  desde b0fa3bee, y en albarán/traspaso `LimpiarContextoDespuesDeError` tiraría el ExtractoRuta del albarán ya creado (al reintentar se reutiliza el
  albarán y no se vuelve a insertar). Lo apuntará el detector si pasa.
- **Capas siguientes (aprobadas por Carlos)**: capa 3, vigilante nocturno de invariantes (sección siguiente); capa 2, núcleo «todo o nada».
- Tests: `EscriturasAMediasTests` (clasificador con SQL real de EF, ciclo de transacciones, interceptor con fakes, regla, texto, interruptor, nunca
  lanza, extremo a extremo por el handler y Hangfire) y `EscriturasAMediasLocalDbTests`.

## Red de seguridad contra datos a medias, capa 3: vigilante nocturno de invariantes (incidencia 1629, 10/12/26)

La capa 1 ve la petición que falla a medias; esta ve el DATO que se quedó mal, venga de donde venga (la API, Nesto viejo, un script, un
job que se tragó su error). Cada noche se comprueban reglas que SIEMPRE deben cumplirse («invariantes»); EN SOMBRA: una semana mirando ELMAH
antes de pasar a Avisos.

- **Catálogo** (`Infraestructure/Diagnostico/Invariantes/CatalogoInvariantes.cs`, puro): cada invariante = clave, nombre, área (Stock, Pedidos,
  Facturas, Contabilidad, Cobros), fecha de arranque (`Desde`: lo anterior se ignora para no avisar del histórico), una consulta de SOLO LECTURA
  que debe devolver 0 filas (`SELECT TOP (@Tope) COUNT(*) OVER () AS Total, Referencia, Detalle …`, `WITH (NOLOCK)` en CADA tabla, parámetros
  @Desde/@Ahora/@Tope) y «qué hacer». `Referencia` identifica la fila (huella «clave|referencia» para no avisar dos veces). Tope de 20 ejemplos.
  Un test por texto exige NOLOCK en cada FROM/JOIN y ninguna palabra de escritura (INSERT/UPDATE/DELETE/MERGE/EXEC…).

| Clave | Área | Desde | Regla (resumen del SQL) |
|---|---|---|---|
| `preextr-pendiente` | Stock | 01/12/26 | PreExtrProducto de un diario que la API contabiliza en el acto (LISTA BLANCA `DIARIOS_PRODUCTO_AL_MOMENTO`: `_EntregFac`, `_MontarKit`, `_Ficticio`, `_SacaPieza`, `_BajaIncom`, `_ErrRepo`) con `[Fecha Modificación]` de hace más de 15 min. General, PendRepo, PendRepo2, RepoAlgAlc, plantillas y `_RegInvent` no cuentan |
| `nota-facturada-sin-extracto` | Stock | 01/12/26 | LinPedidoVta Estado −2, YaFacturado, TipoLinea 1, Cantidad ≠ 0, sin ExtractoProducto (Empresa, `[Número]` = Producto, LinPedido = `[Nº Orden]`, Diario `_EntregFac`). El caso de la 1629 |
| `stock-alg-descuadrado-con-ubicaciones` | Stock | 18/12/26 | Productos de la empresa 1 con Ubicar ≠ 0 y no ficticios cuyo stock de ALG (ExtractoProducto, empresas 1 + 3) ≠ suma de sus Ubicaciones de ALG con Estado ≥ 0. Es la consulta de descuadres que Carlos lanzaba cada mañana (18/12/26); foto del momento, sin histórico; 1,6 s |
| `nota-sin-notasentrega` | Pedidos | 01/12/26 | LinPedidoVta Estado −2 sin fila en NotasEntrega (`NºOrden`) |
| `linea-facturada-sin-factura` | Facturas | 01/12/26 | Estado 4 sin `[Nº Factura]` o con una que no está en CabFacturaVta |
| `linea-albaran-sin-albaran` | Pedidos | 01/12/26 | Estado 2 o 4, TipoLinea 1 (producto), sin `[Nº Albarán]` o con uno que no está en CabAlbaránVta (cuenta contable/portes sin albarán: fuera) |
| `recoger-fuera-de-rango` | Pedidos | 10/12/26 | TipoLinea 1, Cantidad > 0 y Recoger < 0 o > Cantidad (los abonos no se miran) |
| `asiento-descuadrado` | Contabilidad | 10/12/26 | Asientos con algún apunte de los últimos 7 días y ABS(ΣDebe − ΣHaber) ≥ 0,005 por Empresa y Asiento (suma de los apuntes de hasta 60 días antes) |
| `rectificativa-sin-vinculacion` | Facturas | 10/12/26 | CabFacturaVta serie RV o RC sin ninguna fila en LinFacturaVtaRectificacion (30 min de margen) |
| `factura-sin-datos-fiscales` | Facturas | 10/12/26 | Factura de la empresa 1 sin NombreFiscal o CifNif (30 min de margen; `PersistirDatosFiscalesFactura`; se arregla con POST api/Verifactu/CompletarDatosFiscales) |
| `cobro-tpv-rendido` | Cobros | 10/12/26 | Rastro del reintento de cobro TPV con «Se rinde» en Modificaciones (Tabla PagosTPV) de los últimos 30 días. Sigue saliendo aunque alguien lo apunte a mano (no se puede saber sin repetir la regla de `ReglaReintentoCobroTPV.Resolver`) |
| ~~`pedido-sin-lineas`~~ | Pedidos | RETIRADO el 30/12/26 | Carlos: las cabeceras vacías sin dinero a su nombre NO son un fallo; se quedan como rastro de lo que le fue pasando al pedido y se aceptan. Ni se borran ni se miden. Las que tienen prepago o enlace cobrado siguen en `pedido-vacio-con-cobro` |
| `prepagos-huerfanos` | Cobros | 01/11/26 | REUTILIZA `ConsultaPrepagosHuerfanos` (no SQL propio, no se duplica); el aviso sigue siendo el del job de las 7:20 |
| `pedido-vacio-con-cobro` | Pedidos | 01/09/26 | CabPedidoVta sin LinPedidoVta, tocada hace más de 2 h, con alguna fila en Prepagos (Empresa, Pedido) sin Factura o un enlace de PagosTPV (EmpresaPedido, Pedido) con Estado «Autorizado»; el detalle da los importes y el NumeroOrden. Novedad 1658 (11/12/26). Desde el 14/12/26 el enlace cobrado NO sale si su apunte «Pago TPV» (ExtractoCliente, TipoApunte 3, [Nº Documento] = RIGHT(RTRIM(NumeroOrden), 10)) está liquidado o si su cobro es un prepago (orden en el concepto); con pendiente dice «cobro contabilizado sin liquidar: X €» y sin nada «sin contabilizar». Desde el 30/12/26 tampoco sale el contabilizado a mano («TPV {orden}» en Contabilidad) |
| `inmovilizado-serie-repetida` | Contabilidad | 01/12/26 | Dos Inmovilizados vivos (Estado ≥ 0) de la misma empresa con el mismo producto y serie, por las columnas o por «ref.X … n/s Y» de la descripción (CHARINDEX/SUBSTRING). Es la foto de hoy, no lo creado desde esa fecha. Caso 1822 y 1828 (NestoAPI#913, 30/12/26). SIN MEDIR |
| `rectificativa-pendiente-sin-vincular` | Facturas | 01/12/26 | RectificativaPendiente cuya línea de LinPedidoVta ya está facturada (estado 4, factura desde el arranque, 30 min de margen): `VincularRectificativaPendiente` no pasó la vinculación o no borró la pendiente (el detalle dice cuál). Las copias facturan en NV y `rectificativa-sin-vinculacion` (RV/RC) no las ve. Capa 2, 11/12/26; `InvariantesLocalDbTests` la ejecuta contra LocalDB |
| `extracto-tienda-con-pendiente` | Cobros | 13/11/26 | ExtractoCliente del cliente genérico de la tienda online (`Constantes.ClientesEspeciales.TIENDA_ONLINE`, 31517) con ImportePdte ≠ 0 y `[Fecha Modificación]` de hace más de un día; arranca con #860. Novedad 1659 (11/12/26): ver «El céntimo del prepago» en facturacion-contabilidad.md. Desde el 30/12/26 no sale el cobro de un pedido sin facturar del todo (apartado siguiente) |

### Invariante «extracto-tienda-con-pendiente»: el cobro que espera a su factura no sale (pedido 930634, 30/12/26)
- Caso: apunte 3076986 del 31517 (TipoApunte 3, documento «930634», −11,03 €). Es un prepago que se pasó al extracto («Pasar al extracto»,
  docs/claude/prepagos.md) y su pedido sigue sin facturar: es legítimo, el cobro espera a la factura.
- No sale un apunte de cobro (TipoApunte 3, Importe < 0) cuyo `[Nº Documento]` es el número de un pedido de ESE cliente y empresa con alguna
  línea sin facturar (Estado de −1 a 2). Con el pedido facturado entero, sin líneas vivas o inexistente, sale como siempre. La comparación es
  de texto (la BD no tiene TRY_CONVERT). Test: `InvariantesLocalDbTests.ExtractoTiendaConPendiente_*`. SIN MEDIR contra la BD real.

### Invariante «pedido-vacio-con-cobro» (novedad 1658, 11/12/26)
- Una cabecera sin líneas con dinero a su nombre (prepago sin facturar o enlace de pago cobrado): el caso del 931624, cuyo pago TPV hizo
  retener el 932837 en el picking. Arranca el 01/09/2026 para que salgan los cuatro conocidos (926042, 927599, 927600 y 931624).
- Se solapa a propósito con `prepagos-huerfanos` en el caso «SinLineas» con prepago (aquel arranca el 01/11 y avisa por su job); esta añade los
  enlaces de PagosTPV cobrados y mira desde septiembre. Las cabeceras vacías SIN prepago ya no se miden (retirado `pedido-sin-lineas` el 30/12/26).
- Las columnas `PagosTPV.EmpresaPedido`/`Pedido` están fuera del EDMX (#849): si en una BD no existen, la invariante sale «NO SE PUDO MEDIR» y
  las demás siguen. Entra sola en la medición nocturna «z1» (mide todo el catálogo).
- **Afinada el 14/12/26 (Carlos)**: los cuatro casos que sacaba (927599 y 927600, 926042, 931624) eran falsas alarmas: el cobro estaba
  contabilizado («Pago TPV …» en ExtractoCliente) y, en tres, liquidado. Ahora, por cada enlace «Autorizado» de la cabecera vacía:
  - apunte en ExtractoCliente de la MISMA empresa y cliente del pago (`e.Empresa = t.Empresa AND e.[Número] = t.Cliente`), `TipoApunte = '3'`
    y `[Nº Documento] = RIGHT(RTRIM(t.NumeroOrden), 10)` (lo que escribe `ServicioPagos.ContabilizarCobro`) con todo su `ImportePdte` a 0
    (`SUM(ABS(...)) = 0`) → NO sale;
  - prepago con la orden en el `ConceptoAdicional` (el cobro fue al prepago, #849; si está en esta cabecera ya sale como prepago, y si está en
    otro pedido es que siguió a las líneas) → NO sale (decisión tomada al implementarlo: es el mismo dinero, ya contado donde están las líneas);
  - apunte con pendiente → sale con «cobro contabilizado sin liquidar: X €» (X = el valor absoluto del pendiente);
  - ni apunte ni prepago → sale con «sin contabilizar».
- **Contabilizado a mano (pedido 933660, Carlos 30/12/26)**: el cobro de 48,34 € (orden 4C4AF0C41858) se apuntó a mano y en el extracto quedó
  en dos apuntes («NV2620409» y «A CUENTA»), que no casan con la orden. Un enlace sin apunte «Pago TPV» tampoco sale si en `dbo.Contabilidad`
  hay un apunte de la MISMA empresa del pago con `Debe > 0` y «TPV {NumeroOrden}» en el `Concepto` («Pago c/41858/0 Efecto NV2620409/1 TPV
  4C4AF0C41858»), de entre un día antes de la `FechaCreacion` del enlace y 90 después (`DIAS_COBRO_A_MANO`). Con el apunte automático pendiente
  sigue mandando «cobro contabilizado sin liquidar». Ojo: ese concepto ocupa justo los 50 caracteres de la columna; si el texto de delante es
  más largo (contacto de dos cifras), la orden queda cortada y el pedido seguirá saliendo «sin contabilizar». SIN MEDIR contra la BD real.
  La regla de borrar un pedido (`SQL_ENLACES_YA_APLICADOS`, incidencia 1748) NO usa este criterio: sigue impidiendo borrar ese pedido.
  El prepago sin facturar de la cabecera vacía sigue saliendo igual. Probada contra LocalDB con las tablas del SSDL
  (`InvariantesLocalDbTests.PedidoVacioConCobro_*`). Lo que la cierra por delante: docs/claude/prepagos.md, «Cobro de un enlace en un pedido
  vacío: cómo se cierra».

- **Fuera, por no poder calibrarlas sin datos**: albarán de ruta propia sin ExtractoRuta (depende del tipo de ruta, de si es FDM o NRM —el
  ExtractoRuta va por albarán o por factura— y de si es agencia; sin ver datos daría falsos positivos). Candidatas para cuando se pueda mirar
  la BD: esa, «_RegInvent» si se confirma que se contabiliza al momento y `pedido-sin-lineas` acotado por origen si da ruido al unir pedidos.
- **Vigilante** (`VigilanteInvariantes.cs`): una consulta detrás de otra, cada una con su contexto a 120 s; el fallo de una se apunta como «NO
  SE PUDO MEDIR» y las demás siguen. Nunca lanza. Resultado: UNA entrada en ELMAH «[Invariantes dd/MM/yy] N invariantes … modo Sombra: X con
  filas …» con una línea por invariante (usuario «Sistema (invariantes)») y la pasada en `Modificaciones` (Tabla `Invariantes`, JSON en Nuevo),
  la misma técnica que la medición nocturna.
- **Interruptor** ParametrosUsuario empresa 1 «(defecto)» `Diagnostico.Invariantes`: `Apagado`/`0` (el job no hace nada), `Sombra` (SIN FILA o
  cualquier otro valor) o `Avisos`/`2`. En Avisos, además, correo a `Diagnostico.Invariantes.Correo` (separados por «;»; vacío = no se envía)
  con SOLO las filas nuevas: huella «clave|referencia» en Modificaciones (Tabla `InvariantesAvisados`, 180 días), se apunta después de mandar
  (si el correo falla, se repite la noche siguiente). Si no se puede leer, Sombra. `Scripts/Incidencia1629_Invariantes_Parametros.sql` (SIN
  LANZAR) crea las dos filas (Sombra y vacío).
- **Job** `invariantes-vigilante`, todos los días a las **0:50** de Madrid (ningún otro job nocturno a esa hora), cola de la medición, sin
  reintentos, sin concurrencia. Con Hangfire apagado en DEBUG no corre en local.
- **Endpoints** (`DiagnosticoInvariantesController`, Dirección e Informática; 403 de usted): `GET api/Diagnostico/Invariantes` → {Modo,
  UltimaPasada, Invariantes [{Clave, Nombre, Area, Desde, QueHacer, Cuando, Total, Ejemplos [{Referencia, Detalle}], Nuevos, Milisegundos,
  Error}]}: por cada invariante del catálogo, su medida más reciente de las pasadas de 30 días (Total null = nunca medida o no se pudo; 503 si
  no se puede leer). `POST api/Diagnostico/Invariantes/Medir?clave=&enHorario=false` → 202 {JobId, Clave, Invariantes, Mensaje}: encola YA en
  Hangfire una (por clave, sin distinguir mayúsculas; 400 con la lista si no existe) o todas, SIEMPRE en sombra (nunca correo, aunque el
  interruptor diga Avisos; también con Apagado). En horario (L-V 8-20) 400 salvo `enHorario=true`.
- **Medición nocturna «z1»**: todas las consultas del catálogo, sin guardar ni avisar (para medir lo que tardan contra datos reales).
- **Plan**: una semana en Sombra mirando «[Invariantes» en ELMAH y el GET; ajustar la fecha de arranque o la regla de las que den ruido; luego
  poner el correo de Informática y `Avisos`. Para añadir una invariante: una entrada en `CatalogoInvariantes.Crear` (el test del catálogo la
  revisa).
- Tests: `InvariantesTests` (catálogo por texto, configuración, medidor con un ejecutor falso, sombra, apagado, avisos solo lo nuevo,
  idempotencia, correo que falla, nunca lanza, estado del GET) y `DiagnosticoInvariantesControllerTests`.

## Red de seguridad contra datos a medias, capa 2: núcleo «todo o nada» y trinquete (incidencia 1629, 10/12/26)

Hecho: el NÚCLEO y el TRINQUETE; desde el 11/12/26, los cinco primeros caminos (tabla «camino → estado» más abajo). El resto, PENDIENTE.

- **Núcleo** `UnidadDeTrabajo` (`Infraestructure/UnidadDeTrabajo.cs`): `await UnidadDeTrabajo.TodoONadaAsync(db, "Entregar la nota 931675", async u => { … },
  postcondicion: async () => motivo o null)` (también con resultado `TodoONadaAsync<T>` y síncronas `TodoONada` / `TodoONada<T>`). Sobre cualquier
  `DbContext` (NVEntities incluido).
  - Si el contexto YA tiene transacción (`db.Database.CurrentTransaction != null`) o hay una ambiente (`TransactionScope`), se UNE y NO confirma
    (confirma quien la abrió; `u.EsPropia` = false). Así es compatible con `AmbitoTransaccionDb` (TramitacionEnviosService), `IBdNotaEntrega` con
    `AmbitoDelLlamante`/`AmbitoPropio` (b0fa3bee) y los ternarios `CurrentTransaction == null`: si los llama algo con su transacción, se une.
  - Si no, abre una, ejecuta el cuerpo, evalúa la postcondición DENTRO (ve lo escrito; un motivo → `PostcondicionIncumplidaException`
    «{operación}: {motivo} No se ha guardado nada.»), comprueba que la transacción sigue viva (conexión de la transacción y `SELECT @@TRANCOUNT` > 0;
    si un procedimiento hizo ROLLBACK sin lanzar → `TransaccionPerdidaException`) y confirma.
  - Ante cualquier excepción (siendo propia): `TransaccionesSeguras.RollbackSeguro`, Added/Modified/Deleted del contexto → Detached (un
    SaveChanges posterior no lo graba), ELMAH «[Todo o nada] {operación} deshecho: {mensaje} (N cambios pendientes descartados del contexto)» y
    RELANZA la excepción ORIGINAL. Unida a una de fuera: no deshace ni toca el contexto (es de quien la abrió); si la de fuera es otra «todo o
    nada», registra ella (una sola entrada); si es de otro código, se registra «… ha fallado dentro de una transacción de fuera …».
  - `u.AlConfirmar(Action)` / `u.AlConfirmar(Func<Task>)`: efectos que solo deben ocurrir tras el commit (SignalR, encolar en Hangfire, correos).
    Se ejecutan DESPUÉS de confirmar, en orden, cada uno en su try/catch (su fallo va a ELMAH «… confirmado, pero ha fallado un efecto posterior»
    y no deshace nada). Unida: a otra «todo o nada» del mismo contexto → se pasan a la de fuera; a una transacción de EF de otro código → cuando
    EF avisa de su Committed (`EfectosTrasConfirmar`, un `IDbTransactionInterceptor` que se registra la primera vez que hace falta y solo mira las
    transacciones con efectos apuntados); a una ambiente → en su `TransactionCompleted` con estado Committed. Si la de fuera se deshace o se libera
    sin confirmar, se descartan. Límite: en esos dos últimos casos el efecto corre DENTRO del Commit del otro código (bloqueando, por `Task.Run`).
  - `UnidadDeTrabajo.TrasConfirmar(db, operación, efecto)` (11/12/26): lo mismo que `AlConfirmar` para quien NO tiene la unidad a mano (un
    servicio que lo llaman caminos con su `BeginTransaction`, caminos por el núcleo y caminos sin transacción). Transacción de una «todo o nada»
    de ese contexto → con sus efectos; otra transacción de EF → `EfectosTrasConfirmar` (Committed); ambiente → `TransactionCompleted` Committed;
    sin transacción → AL MOMENTO, como antes. Primer uso: el evento de promesa en riesgo de `ServicioExtractoProducto.ContabilizarDiario`
    (NestoAPI#693), que antes se programaba en Hangfire DENTRO de la transacción y avisaba aunque se deshiciera (ver `fechas-entrega.md`).
- **Trinquete** (`ArquitecturaTransaccionesTests`, por texto del código, sin comentarios `//`, rutas relativas con «/»): dos listas CONGELADAS el
  10/12/26 que solo pueden menguar: (1) 74 ficheros con `Database.BeginTransaction(` fuera del núcleo; (2) 33 ficheros con un `catch (… ex)` que
  devuelve `BadRequest(ex.Message)` / `BadRequest(ex.InnerException….Message)` / `Content(HttpStatusCode.BadRequest, ex.Message)`. Un fichero NUEVO
  → falla diciendo qué usar (`UnidadDeTrabajo.TodoONadaAsync`; un 400 de usted desde una regla o ELMAH + 500/503). Uno de la lista que ya no lo
  haga → falla pidiendo quitarlo de la lista.
- **Migración de caminos (EN MARCHA, priorizada por el estudio de Carlos)**: (1) notas de entrega — YA hecho a su manera en b0fa3bee
  (`IBdNotaEntrega`); (2) Facturar rutas y su `ExtractoRuta` (`GestorFacturacionRutas`); (3) rectificativas y sus vinculaciones
  (`GestorCopiaPedidos.GuardarVinculacionesRectificativa`, hoy un SaveChanges aparte tras facturar); (4) datos fiscales de la factura
  (`ServicioFacturas.PersistirDatosFiscalesFactura`, otro SaveChanges tras `prdCrearFacturaVta`); (5) paradas del reparto que abren su propia
  transacción (`Infraestructure/Agencias/RepartoPropio/`). **Decisión de Carlos**: la facturación que encadena varios procedimientos NO va en una
  transacción única: va por PASOS REANUDABLES (cada paso idempotente y que se pueda retomar) + el vigilante de la capa 3, que avisa de lo que se
  quede a medias. Al migrar un fichero: quitarlo de la lista del trinquete.
- **Camino → estado** (inventario del 11/12/26; A = una sola unidad sin procedimientos que confirmen o deshagan por su cuenta, o con su cuerpo
  en `Scripts/`; B = migrable con cuidado; C = no cabe en una transacción: pasos reanudables + vigilante). Ninguno se ha ensayado contra la BD
  real: tras publicar, una vez cada uno a mano y mirar «[Todo o nada]» en ELMAH.

| Camino | Fichero (en `Infraestructure/`) | Clase | Estado |
|---|---|---|---|
| Entrega por defecto del cliente | `Clientes/ContactoDefectoCliente.cs` | A | MIGRADO (f375c53d); postcondición: ninguna principal sin el contacto nuevo |
| Dirección de facturación y copiar el NIF | `Clientes/DireccionFacturacionCliente.cs` | A | MIGRADO (7e539287); la postcondición sale como el 409 CLIENTE_CAMBIADO |
| Copiar los datos del principal (NestoAPI#438) | `ServicioGestorClientes.cs` | A | MIGRADO (d2e622e0); los dos SaveChanges en una |
| Crear y contabilizar un diario con su contexto | `ExtractosProducto/ServicioExtractoProducto.cs` | B: prdExtrProducto hace su ROLLBACK y llama a procedimientos que no están en el repo | MIGRADO (9a8dc26b); hoy sin llamadas en la API |
| Montar kit | `Kits/UbicacionService.cs` | B: lo mismo | MIGRADO (c5bc8a12); el número de traspaso se reserva dentro y no se consume al deshacer |
| Modificar la ficha del cliente y el alta sencilla | `GestorClientes.cs` | B: dos SaveChanges sin transacción con Odoo y correo en medio; sigue en la lista por el alta con dirección | NO |
| Almacenes ficticios, productos incompletos | `RepositorioAlmacenesFicticiosSql`, `RepositorioProductosIncompletosSql` | B: lanzan sus 409 de negocio dentro (el núcleo los apuntaría en ELMAH) | NO |
| Diferencias, preparación y cierre de reposiciones, salidas, recepción de compras, baja de stock de la nota | `Reposiciones/`, `PreparacionAlmacen/`, `NotasEntrega/` | B: ya transaccionales, con prdExtrProducto | NO |
| Traspaso a la empresa espejo | `Traspasos/ServicioTraspasoEmpresa.cs` | C: prdCopiarProducto hace COMMIT dentro | NO |
| Facturar rutas (albarán, ExtractoRuta, traspaso, factura, PDF) | `Facturas/GestorFacturacionRutas.cs` | C | NO |
| Crear factura (prdCrearFacturaVta, datos fiscales, vinculaciones, Verifactu, correos, cheques) | `Facturas/ServicioFacturas.cs` | C | NO; vigilado por `factura-sin-datos-fiscales` y `rectificativa-pendiente-sin-vincular` |
| Rectificativas (albarán + factura + vinculaciones + datos fiscales + Verifactu) | `Rectificativas/GestorCopiaPedidos.cs` | C | NO; vigilado por `rectificativa-sin-vinculacion` |

  Pruebas de los migrados: `CaminosTodoONadaLocalDbTests` (LocalDB con el NVEntities de verdad; tablas creadas desde el SSDL del EDMX por
  `EsquemaDesdeSsdl`, fallos provocados por disparadores de prueba con la tabla `FallosProvocados` y un doble de prdExtrProducto que al fallar
  hace RAISERROR + ROLLBACK + RETURN −1 como el de verdad) y `ReglasPostcondicionCaminosTests` (las postcondiciones puras).
- Tests: `UnidadDeTrabajoTests` (sin BD: argumentos, mensajes, efectos que fallan) y `UnidadDeTrabajoLocalDbTests` (LocalDB, el arnés de
  `EscriturasAMediasLocalDbTests` en un AppDomain aparte: confirma y después los efectos; error a mitad → deshace, registra y relanza la original;
  postcondición dentro; procedimiento que hace ROLLBACK; ROLLBACK sin lanzar en el lote → `TransaccionPerdidaException`; detach; unida a una de
  fuera que confirma o se deshace; anidadas; ambiente con y sin Complete; síncrona).

## Compras y contabilidad piden identificarse (17/12/26)

`[Authorize]` en la clase (decisión de Carlos): `PedidosCompra`, `Contabilidades`, `PreContabilidades`, `PlanCuentas`, `Proveedores`,
`ExtractoProveedores` y `ParametrosIva`. Todos menos `ParametrosIva` llevan además `[CerradoAClientesTienda]`.

Comprobado antes con los registros de IIS (columna `cs-username`, que trae el usuario del token) del 01/10 al 17/12/26: salvo pruebas nuestras, todas
las lecturas y escrituras que funcionaron llegaban identificadas. Las usa Nesto, y `ParametrosIva` también NestoApp. Ese es el método para cerrar lo que queda: contar por ruta
las llamadas con `cs-username` = «-», quitando las `OPTIONS` (el preflight de NestoApp nunca lleva token y no pasa por `[Authorize]`).

Test: `SeguridadEndpointsSinAuthorizeTests.ComprasYContabilidad_TodoElControlador_PideToken`.

## Dejar de recibir un tipo de aviso (novedad 1797, 28/12/26)

- Un empleado puede no querer un aviso que va a todo su grupo. Parámetro de usuario `Avisos.NoRecibir` (empresa 1), con los tipos separados por coma o punto
  y coma, sin distinguir mayúsculas; sin fila o vacío = los recibe todos. No se cambian ni el grupo ni las listas de correo: esto es solo la campana (Nesto,
  Ariadna y NestoApp comparten buzón) y la push de esos avisos, no los correos.
- Lista cerrada (`ReglaAvisosSilenciados.TIPOS_SILENCIABLES`): `SinEtiquetaReposicion`, `RecepcionReposicion` y `RecordatorioDiferenciasReposicion`. Cualquier otro
  tipo se ignora aunque esté en el parámetro. Para añadir uno: que sea informativo y vaya a un grupo; los tres caben en los 162 caracteres del valor.
- Nunca se quita el que le llega por su nombre: quien avisa lo dice en `NotificacionPushDTO.PorSuNombre` (hoy, quien preparó la reposición).
- Se mira en `ServicioNotificacionesPush.GuardarEnBuzon`, el único sitio que graba el buzón; la push va solo a los que quedan. Una lectura por persona y
  envío, y solo con los tipos de la lista. Si no se puede leer, lo recibe.
- Se pone con `PUT api/ParametrosUsuario` (cada uno el suyo; Dirección e Informática, el de cualquiera). El PUT necesita la fila «(defecto)», vacía:
  `Scripts/Novedad1797_AvisosNoRecibir.sql`, sin lanzar. Sin pantalla.
- Tests: `AvisosSilenciadosTests`.

## Invitados a una sugerencia privada de Novedades (NestoAPI#936, 29/12/26)

Una privada (#650) la veían solo quien la envió y Dirección / Informática. Ahora se puede invitar a otros usuarios, al crearla o después: la ven, la
comentan y se les puede mencionar.

- UNA regla: `PrivacidadNovedades` (`PuedeVer`, `PuedeRecibirAviso`, `EstoyInvitado`, `PuedeCambiarInvitados`), leída una vez por petición con
  `LectorPrivacidadNovedades`, el mismo que usa el job de los recordatorios. Los endpoints no miran la lista por su cuenta.
- Tabla `dbo.NovedadesInvitados`, fuera del EDMX (`Scripts/NovedadesInvitados.sql`, sin lanzar). Sin ella todo sigue como antes: no hay a quién invitar,
  y mandar invitados da un 400 claro. Si no se puede leer, cerrado: solo el autor y Dirección / Informática.
- Aditivo: `Invitados` en `POST api/Novedades/Sugerencias` (claves, solo con `Privada`; se graban en la misma transacción), `Invitados` y
  `PuedeCambiarInvitados` en la sugerencia, `GET api/Novedades/Invitables?ambito=` y `PUT api/Novedades/{id}/Invitados` con la lista COMPLETA.
- Cambian la lista solo su autor y Dirección / Informática (403 a los invitados, 404 a quien no la ve). Como mucho 20. El autor nunca es invitado y un
  cliente de la tienda tampoco. Se reconoce al invitado por su clave o por su usuario sin el dominio (Nesto y NestoApp tienen claves distintas).
- Avisos: al nuevo invitado, que le han invitado; y en una privada CON invitados, cada comentario avisa a los demás invitados y a su autor (un aviso por
  persona y comentario). Sin invitados, los avisos de siempre. Los recordatorios de respuesta dejan de esperar a quien ya no la ve (`DejarDeEsperar`).
- Si se hace pública, los invitados se quedan guardados pero no cuentan. Quien está invitado la sigue viendo cerrada o descartada, como su autor.
- Tests: `NovedadesInvitadosTests`.

## Hangfire nunca guarda un job dentro de la transacción de quien lo encola (pedido 934283, 30/12/26)

**Qué pasó.** El 29/12/26 María José no pudo unir el pedido 934306 al 934283 (cuatro intentos, 18:47 y 19:10; lo movió Alfredo a mano al día
siguiente). «Unir pedidos» va dentro de un `TransactionScope`; al recalcular la fecha de entrega, la sombra de la adjudicación por antigüedad
(incidencia 1750, `SombraAdjudicacionJobs.Encolar`) encoló un job. Hangfire guarda el job con SU conexión, que se alistó en la transacción
ambiente, escaló a MSDTC (deshabilitado) y la transacción entera quedó anulada: «La operación no es válida para el estado de la transacción»
en todo lo que vino después y «Se anuló la transacción» al cerrar. Es el mismo fallo del 01/12/26 con el correo del pedido
(`GestorPresupuestos`), que entonces se arregló solo en ese sitio.

**La red general.** `FiltroEncolarFueraDeTransaccion` (`IClientFilter`, en `GlobalJobFilters` desde `Startup`): mientras Hangfire crea
cualquier job, aparta la transacción ambiente (`TransactionScope` `Suppress`) y la devuelve al terminar, falle o no la creación. Vale para
todos los `BackgroundJob.Enqueue`/`Schedule`, existentes y futuros. Con `BeginTransaction` de EF no hay transacción ambiente y no actúa.
Nunca lanza.

**Lo que NO hace.** No espera al commit: el job sale aunque la transacción se deshaga después, y puede empezar antes de que se confirme.
Quien necesite «solo si se confirma» sigue con `UnidadDeTrabajo.TrasConfirmar` / `AlConfirmar`. Por eso, cada vez que el filtro actúa lo
dice en ELMAH: «[Hangfire dentro de una transacción] Clase.Metodo se ha encolado dentro de una transacción ambiente…». Ese aviso es la
lista de sitios por revisar (para la sombra de la adjudicación da igual: es informativa).

Tests: `FiltroEncolarFueraDeTransaccionTests`.

## Globos de Nesto que apuntan a la campana (Carlos 30/12/26)

Hay compañeras que no abren nunca la campana. Nesto les saca un globo apuntando a ella; **en la API no se ha añadido nada**, solo el script
del parámetro. El detalle, en el CLAUDE.md de Nesto («Globos que apuntan a la campana»).

- **Avisos sin leer de esta semana** (creados en los últimos 7 días): se cuentan en Nesto con `GET api/Notificaciones/Buzon?soloNoLeidas=true`,
  que la campana ya leía al arrancar. Con `GET …/Buzon/NoLeidas` no basta: es un número a secas, con las antiguas.
- **Dudas técnicas del asesor**: con `GET api/Buscador/Asesor/Dudas/SoyFormadora` (`Pendientes`), que Nesto ya pedía al enseñar la pantalla de
  la barra. Solo se pide a quien puede usar el asesor: una formadora que no esté en `Buscador.Asesor.Usuarios` no ve el globo.
- **Parámetro de usuario** `GloboAvisosSinLeerVisto` («2026-12-30|1234|1»: día, última notificación, veces ese día), para no repetirlo al
  reabrir Nesto. Fila «(defecto)» vacía: `Scripts/GloboAvisosSinLeer_Parametro.sql`, **sin lanzar**. Sin ella el globo sale igual, pero otra vez
  en cada arranque, y el PUT da 404.
