# Club de clientas Oro y Platino (épica NestoAPI#918)

Documentación de NestoAPI para Claude, por temas (el índice está en `CLAUDE.md`). Decisiones de Carlos del 09/12/26 (reunión con Ignacio y
Eloísa del 30/11 y wizard del 09/12). Documento de referencia para el equipo: https://claude.ai/artifact/GdxzwdNdqswNJh7eMDgrnC. En vigor el
01/01/2027. Lo nuevo de este tema se apunta aquí, en su sección o en una nueva; en `CLAUDE.md` solo se toca su línea del índice.

## Reglas (decididas; no se cambian sin Carlos)
- Niveles Platino y Oro. Mínimos 5.000 € y 2.500 € de COMPRAS (base imponible) en los ÚLTIMOS 12 MESES. Cuenta todo lo facturado menos los
  aparatos, restando abonos y rectificativas; todos los canales (vendedor, tienda online, tiendas, cursos).
- Suma TODA la clienta: todos los contactos del cliente y sus fichas equivalentes (#876). El nivel vale para todos sus contactos y fichas.
- NINGÚN cambio de nivel es automático: el sistema PROPONE; entrar, subir, bajar y salir necesitan el visto bueno EXPRESO de Alberto (clientas
  de vendedores de calle) o de Manuel (clientas de vendedor telefónico, «estado 9»).
- Se sube cada trimestre (revisión la primera noche de enero, abril, julio y octubre); se baja solo al cierre del año (la de enero). Salida
  propuesta por debajo del 85 % del mínimo (4.250 / 2.125 €); entre el 85 % y el mínimo, «zona de aviso», no se propone bajar. Una Platino por
  debajo de 4.250 se propone a Oro; si tampoco llega a 2.125, salida.
- Excepciones (clienta que no llega): las aprueba quien aprueba su grupo, con motivo escrito obligatorio y tope del 10 % de los miembros de
  cada nivel. Queda quién, cuándo y por qué.
- Impagos: uno sin liquidar más de 30 días = beneficios SUSPENDIDOS hasta que pague, sin perder el nivel (estado del momento, no un cambio
  de nivel); 6 o más en 24 meses = se propone la salida. Un impagado suelto liquidado no cuenta.
- «Cerca de Oro»: no miembro desde 2.000 € sin llegar a 2.500.
- Niveles públicos sin difusión: solo por el vendedor o la app.

## Corte 1: la base (NestoAPI#918, 09/12/26) — apagado y sin efectos
Código en `Infraestructure/Club/` y `Controllers/ClubController.cs`; tests en `NestoAPI.Tests/Infrastructure/Club/ClubTests.cs`.

### Interruptor, fecha y parámetros (ParametrosUsuario «(defecto)», empresa 1; sin fila = valor por defecto)
| Clave | Por defecto | Qué |
|---|---|---|
| `Club.Activo` | apagado (solo «1» enciende) | El club entero: nivel vigente, job nocturno y avisos. |
| `Club.FechaVigor` | 2027-01-01 (`yyyy-MM-dd` o `dd/MM/yyyy`) | Antes, nadie es miembro para el resto del código. |
| `Club.MinimoPlatino` / `Club.MinimoOro` | 5000 / 2500 | Suben cada año con el IPC (Oro ≥ Platino → los dos por defecto). |
| `Club.PorcentajeSalida` | 15 | Umbral de salida = mínimo × (100 − 15) %. |
| `Club.CercaDeOro` | 2000 | |
| `Club.TopeExcepciones` | 10 | % de los miembros de cada nivel, contando a la nueva. |
| `Club.ImpagadosSalida` / `Club.MesesImpagados` | 6 / 24 | |
| `Club.DiasSuspension` | 30 | Más de N días sin liquidar = suspendida. |
| `Club.DiasAvisoImpagado` | 20 | Aviso al vendedor desde N días (siempre antes de la suspensión). |
| `Club.AprobadoresCalle` / `Club.AprobadoresTelefono` | vacías = NADIE puede aprobar | Usuarios sin dominio, separados por comas (Alberto / Manuel). |
Los lee `ParametrosClub.Desde` (una consulta `Clave LIKE 'Club.%'`; lo que no se entienda, por defecto).

### Definiciones (de un solo sitio)
- **Compras**: `SUM(LinPedidoVta.[Base Imponible])` de líneas de PRODUCTO (`TipoLinea = 1`) facturadas (`Estado >= 4`, por `[Fecha Factura]`
  en [hoy − 12 meses, hoy)) en la empresa 1 y la espejo (3), sin el grupo de aparatos `Constantes.Productos.GRUPO_APARATOS` («APA», el mismo
  que usan muestras, ruta propia y las encuestas). Abonos y rectificativas son líneas facturadas en negativo: restan solas. Las líneas de
  portes y demás cuentas (TipoLinea 2) NO cuentan (decisión prudente: no son compras).
- **Impagado**: apunte de `ExtractoCliente` TipoApunte 4, Importe > 0, concepto que no empieza por «Gastos Impagado» (el criterio del modelo
  de impagados de remesas #896); en la empresa y la espejo. **Sin liquidar** = `ImportePdte <> 0`.
- **Clientes fuera**: los ficticios de factura simplificada (`Constantes.ClientesEspeciales.EsClienteFacturaSimplificada`: tienda online, Amazon,
  público final, materiales de cursos, pedido tienda) y El Edén (`ReglaExclusionClub`).
- **La clienta y su titular** (`ReglaAgrupacionClub`, `ReglaTitularClub`): cada ficha (número de cliente, con todos sus contactos) se junta con
  su grupo de equivalentes (`ReglaClientesEquivalentes.Grupo`, en los dos sentidos). Titular ESTABLE = la ficha del grupo que ya es miembro;
  si ninguna, la de número más bajo (la más antigua: las fichas nuevas de un cambio fiscal o un duplicado nacen con número mayor). Nombre,
  vendedor y aprobador salen de la ficha «representante»: la viva (contacto principal con estado ≥ 0) donde más compra.
- **«Estado 9»** = `Vendedores.Estado = 9` (`Constantes.Vendedores.ESTADO_VENDEDOR_TELEFONICO`, la venta por teléfono; NO el estado 9 del
  contacto, «En vías de recuperación»). Aprobador (`ReglaAprobadorClub`): vendedor de la ficha representante con estado 9 → `Telefono`
  (Manuel); cualquier otro → `Calle` (Alberto). Quiénes son, por dato (`Club.Aprobadores…`).
- **Jefe de ventas**: como en los avisos de promesa en riesgo: `IServicioVendedoresVisibles` (Dirección todo; el resto, el suyo y su equipo de
  `EquiposVenta`) y `VendedoresEquipoString` cuando se pide un vendedor concreto.

### Tablas (fuera del EDMX; `Scripts/Issue918_ClubOroPlatino.sql`, idempotente, como sa; sin lanzar)
`dbo.ClubMiembros` (PK Empresa+Cliente titular; Nivel, Desde, AprobadoPor, Excepcion + MotivoExcepcion, PropuestaId), `dbo.ClubHistorial`
(cada cambio: antes, después, tipo Alta/Subida/Bajada/Salida/Excepcion/Mantenida, quién, cuándo, motivo, compras), `dbo.ClubPropuestas`
(Tipo, Causa Compras/Impagados, niveles, revisión y periodo, cifras, vendedor, Aprobador, Estado Pendiente/Aprobada/Rechazada/Caducada,
quién y cuándo la resolvió, motivo), `dbo.ClubFotos` + `dbo.ClubFotosClientas` (una foto por cálculo con las cifras de cada clienta; se
guardan las 14 últimas). Cada cambio del registro deja además una fila en `dbo.Modificaciones` (Tabla `ClubMiembros`) y cada revisión otra
(Tabla `ClubRevision`, Anterior «Revisión yyyy-MM»: así el job no la repite). Sin las tablas: nadie es miembro, los listados lo avisan, el
visto bueno da 503 y el job no hace nada.

### EL punto de consulta para los demás cortes
`IServicioClub.NivelVigente(empresa, cliente)` (`ServicioClub`) → `NivelVigenteClub` {Nivel (Ninguno/Oro/Platino), Suspendido, Motivo de
usted, Titular, ConBeneficios}. Cualquier ficha equivalente o contacto vale. Club apagado o antes de `Club.FechaVigor`: siempre Ninguno.
Caché de 5 min (parámetros, miembros y el mapa ficha → titular de la última foto) y 10 min la suspensión, que se lee AL MOMENTO
(`SQL_IMPAGADO_SIN_LIQUIDAR`: el impagado sin liquidar más antiguo de TODAS sus fichas, por el índice de cliente del extracto, sin límite de
antigüedad). NUNCA lanza: si algo falla, «no es miembro» y ELMAH como mucho cada 10 min. `ServicioClub.Invalidar()` tras cada cambio.
Una ficha enlazada como equivalente después de la última foto entra en el mapa con la foto de la noche siguiente.

### Cálculo nocturno y revisión
- Job `club-calculo` (todas las noches a las 3:35, cola «indicadores»): con `Club.Activo` distinto de «1» NO hace nada (ni la consulta).
  Encendido: la foto y, la primera noche de enero (cierre del año), abril, julio y octubre con el club en vigor y sin rastro de esa revisión,
  la revisión.
- LA CONSULTA PESADA (`RepositorioClubSql.SQL_CIFRAS`, un lote, READ UNCOMMITTED + NOLOCK, timeout 15 min): tablas temporales con las
  compras por ficha (LinPedidoVta por `[Fecha Factura]`), los impagados por ficha (ExtractoCliente por TipoApunte y Fecha) y las titulares del
  club; después la ficha principal y su vendedor. Solo de noche o a petición fuera de horario. Medida en la medición nocturna («p» y «p1»).
- LA REGLA (pura) `ReglaPropuestasClub.Proponer` y `Planificar`: 6+ impagados → salida del miembro (cualquier revisión; al no miembro, nada);
  no miembro que llega → alta; miembro que llega al nivel superior → subida (cualquier revisión); SOLO en el cierre del año y solo a quien era
  miembro antes del 1 de enero del año de la revisión (su «desde» nunca antes de `Club.FechaVigor`: la lista inicial de diciembre de 2026 no
  se revisa en enero de 2027) → bajada o salida por debajo del umbral. Una pendiente igual sigue (no se duplica); una distinta o que ya no se
  propone caduca, salvo una bajada o salida por compras en una revisión trimestral (espera al visto bueno).

### Visto bueno, rechazo y excepciones (`ReglaVistoBuenoClub`)
- Solo quien está en la lista del grupo de la clienta (`Club.AprobadoresCalle` o `Club.AprobadoresTelefono`). Dirección e Informática ven y
  lanzan. **Dirección también aprueba, rechaza y hace excepciones de cualquier clienta aunque no esté en la lista** (Carlos, 09/12/26;
  `ReglaPermisosClub.EsDireccion`); Informática no, salvo que esté en la lista.
- Aprobar aplica el cambio de la propuesta. Rechazar exige motivo; rechazar un alta o una subida no cambia nada; rechazar una bajada o salida
  de quien NO llega al mínimo de su nivel la MANTIENE como excepción (tipo Mantenida, con el motivo y dentro del tope); si llega (salida por
  impagos), solo se rechaza.
- Excepción directa: cliente (cualquier ficha) con cifras en la última foto, nivel y motivo; 409 `NO_ES_EXCEPCION` si llega al mínimo (entrará
  por la revisión), 409 `YA_ES` si ya lo es.
- Todo en UNA transacción ADO (`RepositorioClubSql.AplicarCambio`) con `sp_getapplock` «ClubMiembros:{empresa}»: la propuesta tiene que seguir
  pendiente (409 `YA_RESUELTA`), el registro como se propuso (409 `REGISTRO_CAMBIADO`) y el tope de excepciones se cuenta DENTRO (409
  `TOPE_EXCEPCIONES` con «No se puede: el nivel Oro tendría 3 excepciones entre 21 miembros y el tope es el 10 % (2).»). El ensayo hace lo
  mismo y deshace (rollback).

### Endpoints (`ClubController`, `[Authorize]`)
Quién ve: Dirección, Informática y quienes aprueban, todo (filtro `aprobador=Calle|Telefono`); un vendedor, sus clientas; un jefe de ventas,
las de su equipo; con `vendedor=`, ese y su equipo (403 si no puede verlo). Antes de la vigencia, a los vendedores la lista de miembros les
sale vacía. Clientes de la tienda (TNV, claim «cliente»): solo `GET api/Club/Clientes/{el suyo}`; lo demás, 403.
- `GET api/Club/Miembros?empresa=1&aprobador=&vendedor=` → `ListadoMiembrosClubDTO` {FotoFecha, Vigente, MotivoNoVigente, mínimos, cuántos y
  cuántas excepciones por nivel, Miembros [{Cliente, Fichas, Nombre, Vendedor, Aprobador, Nivel, Desde, AprobadoPor, Excepcion, Motivo,
  Compras12Meses, Minimo, Porcentaje, Falta, PorcentajeFalta, UmbralSalida, ZonaAviso, BajoUmbralSalida, Impagados, ImpagadosSinLiquidar,
  DiasImpagado, Suspendido, SiguienteNivel, FaltaParaSubir, SinFoto}], Aviso}.
- `GET api/Club/Propuestas?empresa=1&aprobador=&vendedor=` → {Pendientes [PropuestaClubDTO con Texto de usted], Candidatas (no miembros que
  ya llegan), CercaDeOro, Aviso}.
- `POST api/Club/Propuestas/{id}/Aprobar?ensayo=false` y `POST api/Club/Propuestas/{id}/Rechazar?ensayo=false` {Motivo} →
  `ResultadoCambioClubDTO` {Ensayo, Hecho, Codigo, Mensaje, Cliente, NivelAnterior, NivelNuevo, Excepcion}; 403 si no aprueba ese grupo,
  404, 400 sin motivo, 409 (arriba), 503 sin tablas.
- `POST api/Club/Excepciones?ensayo=true` {Empresa, Cliente, Nivel, Motivo} (ensayo por defecto).
- `GET api/Club/Clientes/{cliente}?empresa=1` → `NivelClienteClubDTO` {Vigente, Nivel, Suspendido, Motivo, Titular, FotoFecha,
  Compras12Meses, Minimo, FaltaParaMantener, PorcentajeFalta, ZonaAviso, SiguienteNivel, FaltaParaSubir, CercaDeOro, FaltaParaOro, Impagados,
  ImpagadosSinLiquidar}. Antes de la vigencia o apagado: solo Vigente = false y el motivo (ni cifras ni «cerca de Oro»).
- `GET api/Club/Vendedores/{vendedor}?empresa=1` → sus miembros con lo que le falta a cada uno (de lo que más a lo que menos); vacío sin vigencia.
- `POST api/Club/Foto/Calcular?ahora=false` (Dirección/Informática; 202): por Hangfire (`ClubJobsService.CalcularFoto`); L-V de 8 a 20, a las
  21:00 salvo `ahora=true`. Funciona con el club apagado (para preparar la lista inicial).
- `POST api/Club/Revision?tipo=Trimestral|CierreAnio&ensayo=true` (Dirección/Informática): propuestas desde la última foto (409 si no hay o
  tiene más de 3 días). Con `ensayo=false` guarda y deja el rastro «Revisión yyyy-MM».

### Lista inicial (antes del 23/12/26)
1. Carlos lanza `Scripts/Issue918_ClubOroPlatino.sql` y pone `Club.AprobadoresCalle` (Alberto) y `Club.AprobadoresTelefono` (Manuel).
2. `POST api/Club/Foto/Calcular` (se hace a las 21:00) y, al día siguiente, `POST api/Club/Revision?tipo=Trimestral&ensayo=true` para ver la
   lista; luego `ensayo=false`.
3. Alberto y Manuel dan el visto bueno (corte 3: pantalla de Nesto; mientras, por la API). `Club.Activo = 1` cuando Carlos lo decida: nada se
   ve antes del 01/01/2027.

## Corte 4: avisos, parte de la API (NestoAPI#918, 09/12/26)
- `Infraestructure/Club/AvisosClub.cs`. LA REGLA `ReglaAvisosClub` (pura) y `ServicioAvisosClub` (Calcular sin escribir / Enviar). Job
  `club-avisos` laborables a las 9:10 (no en festivos de Algete). Todo APAGADO con `Club.Activo`; los de vendedores, además, solo con el club
  en vigor.
- Al vendedor (campana de Nesto de sus usuarios, `LectorComercialesPedido.LeerDeVendedor(...).UsuariosBuzon()`, y la push de NestoApp,
  `EnviarAVendedor`):
  - La lista de sus miembros por debajo del mínimo de su nivel, de lo que más le falta a lo que menos, con euros y % que le faltan (y si ya
    está bajo el umbral de salida): el primer lunes de cada mes; todos los lunes en marzo, junio y septiembre; lunes y jueves en diciembre.
    Rastro «Zona {vendedor} {día}».
  - Impagado de un miembro sin liquidar desde hace `Club.DiasAvisoImpagado` días o más y aún sin suspender: una vez por impagado
    («Impagado {cliente} {fecha}»).
- A quien aprueba (campana de Nesto, usuarios de `Club.Aprobadores…`): las propuestas pendientes nuevas («Propuesta {id}») y las clientas que
  han llegado a «cerca de Oro» (una vez por trimestre cada una, «CercaDeOro {cliente} {año}-T{n}»). Sin aprobador configurado: ELMAH y no se
  apunta (se intenta otro día).
- Sin repetir: claves en `dbo.Modificaciones` (Tabla `ClubAviso`), como el recordatorio de autorizaciones (Nesto#657). Un aviso que no llega
  a nadie no se apunta.
- `GET api/Club/Avisos?empresa=1` (Dirección/Informática): lo que mandaría hoy, sin mandar ni apuntar nada.
- Pendiente (no hecho): correo (solo campana y push), y el lado de Nesto/NestoApp que abra la vista `ClubOroPlatino`.

## La tienda online: nivel en el login y carga inicial (NestoAPI#918, 09/12/26)
- `GET api/Clientes/GetClientePorEmailNif?email=&nif=` (anónimo; lo leen nestologin de PrestaShop en camelCase y `IniciarSesionService` de TNV,
  que deserializa sin distinguir mayúsculas e ignora lo que no conoce) devuelve ahora `ClienteLoginDTO`: el `ClienteDTO` de siempre copiado
  propiedad a propiedad (un campo nuevo viaja solo) MÁS `nivelClub` (`null` | `""` | `"Oro"` | `"Platino"`) y `clubSuspendido` (bool). ADITIVO y
  SIEMPRE presentes (`nivelClub` con null EXPLÍCITO: `[JsonProperty(NullValueHandling = Include)]`, aunque el serializador omita nulos).
  CONTRATO (cambiado el 09/12/26: nestologin con `""` le QUITA el grupo a la clienta; con null no toca nada):
  - `null` (y `false`) = NO SE SABE: club apagado (`Club.Activo`), antes de `Club.FechaVigor` (01/01/2027), faltan las tablas, la consulta
    falla o tarda más de 1,5 s, o no hay cliente.
  - `""` = SOLO con el club en vigor, la consulta bien y la ficha sin nivel.
  - `"Oro"` / `"Platino"`; `clubSuspendido` solo puede ser true con nivel.
  Para distinguirlo, `NivelVigenteClub.Sabido` (aditivo): true en «miembro» y en «no es miembro» con tablas; false en todo lo demás. El
  `Nivel` sigue siendo Ninguno como siempre, así que los demás consumidores (`ConBeneficios`, avisos…) no cambian. Ejemplo (miembro Oro con un impagado de más de 30 días):
  `{"$id":"1","cliente":"15191","contacto":"0","nombre":"PELUQUERÍA ANA","cifNif":"B12345678","estado":5,…,"nivelClub":"Oro","clubSuspendido":true}`
  (el orden de las propiedades no es contrato).
- Se lee de `IServicioClub.NivelVigente` (EL punto de consulta; caché de 5 min el club y 10 min el impagado), por `NivelClubLogin.Leer`: si
  falla o no contesta en 1,5 s (`TIEMPO_MAXIMO`, la primera consulta tras caducar la caché), el login sigue con `nivelClub` null y la consulta termina por
  su cuenta llenando la caché. Solo se pregunta si se ha encontrado el cliente. Regla pura `ReglaNivelClubTienda` (Texto/Aplicar).
- Solo cambia este endpoint: request-code, validate-code, token, prestashop-login y el refresco del token siguen con `BuscarClientePorEmailNif`
  sin nivel (no lo necesitan). Nesto y NestoApp no lo llaman.
- `GET api/Club/Tienda/Miembros?empresa=1` (Dirección e Informática; TNV 403): la carga inicial de la tienda, de solo lectura. Una fila por
  ficha y NIF: `Cliente` (la ficha, titular o equivalente de la foto, las mismas que reconoce `NivelVigente`), `Titular`, `Nif` (normalizado
  con `ServicioGestorClientes.NormalizarNif`, como el login; de los contactos vivos, Estado ≥ 0; si una ficha tiene varios NIF distintos, una
  fila por NIF), `NivelClub` y `Suspendido` (según la FOTO de la noche: el login lo da al momento). Arriba `Vigente`, `MotivoNoVigente` y
  `VigenteDesde`: con `Vigente = false` la tienda no debe aplicar nada todavía (el login da null). `FichasSinNif`: LISTA de números de
  cliente (no un recuento; el recuento de fichas es `Fichas`) sin NIF o anuladas, que la tienda no podría casar. Una ficha con varios
  contactos con el MISMO NIF (normalizado) sale UNA vez; con NIF distintos, una fila por NIF distinto. Los NIF en una consulta por trozos de 500 fichas (`LectorNifsClubSql`, medición nocturna «t»); si falla, 503.
  `GET api/Club/Miembros` sigue igual (no lleva NIF).
- Tests en `ClubTests` (regla, copia del DTO, JSON con los dos campos siempre, login con miembro, sin cliente, club que falla o tarda, club
  apagado de verdad, carga inicial con equivalentes y NIF repetidos, SQL, permisos y 503).

## «Mi club» en la app de clientes: lo que YA ha disfrutado (NestoAPI#918, 10/12/26)
Decisión de Carlos: la pantalla no enseña lo que la socia PODRÍA tener, sino lo que YA ha tenido, en euros si se puede, y el total del año.
Código en `Infraestructure/Club/MiClub.cs`; tests en `NestoAPI.Tests/Infrastructure/Club/MiClubTests.cs`. La app (TNV) ya lo consume:
`NestoTiendas/Models/MiClubModel.cs` (System.Text.Json sin mirar mayúsculas, ignora lo desconocido; tope de 3 s; 403/404/204 = sin club,
401/5xx = «ahora no se sabe» y se queda con lo que tenía).
- `GET api/Club/MiClub` (`ClubController.GetMiClub`). El cliente sale SIEMPRE del claim «cliente» del token de la app; `?cliente=` distinto
  del suyo → 403. Sin token de cliente: solo Dirección e Informática y con `?cliente=` (para probar; sin él, 400); el resto, 403.
- Respuesta `MiClubDTO` (CONTRATO con la app: no renombrar): `EnVigor`, `Nivel` ("" | "Oro" | "Platino"), `CercaDeOro`, `Suspendido`,
  `AvisoImpagado` (texto de usted o null), `MiembroDesde` («yyyy-MM-dd», nunca antes de `Club.FechaVigor`: la lista inicial se aprueba en
  diciembre), `Vendedor` {Nombre, Telefono, Correo}, `Beneficios` [{Clave, Texto, Importe, Detalle}], `TotalBeneficios`, `Anio`.
  - Sin club (apagado, antes de la fecha, sin tablas, `Sabido` false o cualquier fallo): 200 con `EnVigor` false, `Nivel` "", lista vacía,
    total 0 y `Anio` null. Nunca un 500.
  - Sin nivel: `EnVigor` true y solo `CercaDeOro` (con su vendedor si lo es). Ni beneficios ni consultas.
  - Socia: nivel, `Suspendido`, aviso, desde, vendedor, beneficios, total y año. Suspendida, se le siguen enseñando los beneficios ya disfrutados.
- De dónde sale: `ServicioClub.LeerClientaMiClub` (implementa `IFuenteMiClub`) = `NivelVigente` (EL punto de consulta) + la caché del club
  (titular, todas sus fichas de la foto, `Desde` del miembro, vendedor de la foto, «cerca de Oro» con `ReglaNivelClub.CercaDeOro`, impagados
  de 24 meses). Ninguna consulta nueva. `NivelVigenteClub.ImpagadoSinLiquidarDesde` (aditivo): la fecha que ya leía para la suspensión.
- `AvisoImpagado` (`ReglaMiClub.AvisoImpagado`, pura, solo socias; regla de Carlos del 10/12/26, sin consultas nuevas: el impagado sin
  liquidar más antiguo de `NivelVigente` y los impagados de `Club.MesesImpagados` de la foto; un impagado vivo de hoy que la foto de la
  noche aún no cuenta, cuenta como uno):
  - UN impagado vivo (sin liquidar), desde el PRIMER día (ya no a los `Club.DiasAvisoImpagado`, que sigue siendo el plazo del aviso al
    vendedor): aviso grave. Sin pausa: «Tiene un pago pendiente desde el dd/MM/yyyy. Para continuar en el club es necesario resolverlo: si el
    {día de la pausa = impagado + `Club.DiasSuspension` + 1} sigue sin resolverse, los beneficios del club quedarán en pausa hasta que se
    resuelva.» En pausa: «Tiene un pago pendiente desde el … y sus beneficios del club están en pausa. Para continuar en el club es necesario
    resolverlo; en cuanto quede resuelto, volverán a estar activos.» Pagado, el aviso desaparece.
  - Además, más de uno en el periodo (y menos de `Club.ImpagadosSalida` − 1): «Ya lleva N impagados en los últimos 24 meses, y la
    permanencia en el club está vinculada a no tener impagados.»
  - Desde el 5.º (`Club.ImpagadosSalida` − 1) o más: «Ya lleva N impagados en los últimos 24 meses. La permanencia en el club está vinculada
    a no tener impagados: no puede haber ninguno más, o se revisará su permanencia conforme a las normas del club.»
  - Sin impagado vivo: nada por debajo del 5.º; desde el 5.º se mantiene el aviso serio sin la parte del pago: «En los últimos 24 meses ha
    tenido N impagados. La permanencia…» (igual que arriba).
  - Solo el de la pausa termina con «Si tiene cualquier duda, póngase en contacto con su vendedor o con Administración.»: la app
    (`ReglasClub.TextoQueHacerImpagado`) añade su frase de contacto cuando el texto no nombra al vendedor ni a Administración, y el título
    lo pone ella por `Suspendido` («Sus beneficios están en pausa» / «Un pago pendiente»; también en el aviso serio sin pago vivo, que la
    app no distingue: el contrato no cambia).
- Vendedor: nombre y correo de `Vendedores` (`Descripción`, `Mail`; sin nombre, el de la foto); `Telefono` siempre null (la tabla no lo
  guarda). Caché de 1 h.
- Beneficios: núcleo `NucleoBeneficiosClub` + UNA estrategia por beneficio (`ICalculoBeneficioClub`, lista en `ServicioMiClub.Beneficios`).
  Periodo: año natural en curso desde `Club.FechaVigor` (`ReglaMiClub.DesdeBeneficios`) hasta hoy incluido; contexto con TODAS las fichas.
  Importe 0, negativo o sin texto = no sale; importe null = sale sin sumar; una estrategia que lanza va a ELMAH y las demás siguen. Caché de
  15 min por clienta y año (1 min si alguna falló). Claves que la app conoce para el icono: Portes, Moodle, DescuentoCursos, Eventos.
- Hoy se calcula UNO, el único con rastro fiable:
  - **Portes** (`BeneficioPortesClub`, `LectorMiClubSql.SQL_PORTES`, una consulta por el índice de cliente de LinPedidoVta, empresa y espejo,
    hasta 50 fichas): líneas de cuenta (TipoLinea 2) con texto que empieza por «GASTOS DE TRANSPORTE - CLUB » (los tres textos de
    `ReglaOfertasYClubTienda.TextoPortes` del importador de la tienda en Nesto: Platino gratis, Oro 50 % o parcial), servidas (Estado ≥ 2) por
    `[Fecha Albarán]`; ahorro = `ROUND(Bruto × Descuento, 2)` (sin IVA y sin el pronto pago); una rectificativa resta sola. «Se ha ahorrado ya
    84,00 € en portes» / «En 7 pedidos de la tienda online (importes sin IVA).». Medida de noche («v»).
- Lo que NO se calcula (no hay rastro; no se estima) y qué haría falta:
  - Portes en pedidos de vendedor (Nesto, NestoApp, plantilla): desde el 11/12/26 el corte 2 pone una línea de condonación aparte (APAGADA) y
    el reconocedor nocturno la apunta en el registro; «Mi club» la ve por el registro, no por `SQL_PORTES` (ver «Corte 2» más abajo).
  - Moodle gratis (2/1 al año): nada lo registra. Haría falta la inscripción con el curso, la fecha y su precio de tarifa (o la línea del
    pedido a precio de tarifa con 100 % de descuento y un texto o subgrupo fijo del club).
  - Descuento en cursos (10 % / 5 %): haría falta que el descuento del club vaya en su propio campo o línea (p. ej. `DescuentoProducto` con un
    origen «club» o una línea de descuento con texto fijo), no mezclado con otros descuentos.
  - Eventos (plaza reservada 72/48 h antes): sin valor en euros; haría falta guardar en la inscripción que entró en el periodo reservado del
    club (sale como beneficio con Importe null).
  - Préstamo de aparatos (3 aparatos de Alberto): hoy es una nota de entrega de texto («PRESTAMO HIDRA 7») sin cliente-aparato-días ni valor;
    haría falta el préstamo con aparato, cliente, fechas y la cuota de alquiler de referencia por día o mes.

## Registro único de beneficios: lo que damos y si merece la pena (NestoAPI#918, 10/12/26)
Decisión de Carlos: «Necesitamos registrar todos los beneficios que pongamos en el club. Si no sabemos lo que damos, no sabemos si merece la
pena darlo.» Código en `Infraestructure/Club/BeneficiosClub.cs`; tests en `NestoAPI.Tests/Infrastructure/Club/BeneficiosClubTests.cs`.
- **Tabla** `dbo.ClubBeneficios` (fuera del EDMX; `Scripts/Issue918_ClubBeneficios.sql`, SIN LANZAR, después de `Issue918_ClubOroPlatino.sql`;
  marca de «ya aplicado» = la columna `ReferenciaUnica`; GRANT SELECT, INSERT, UPDATE, sin DELETE): Id, Empresa, Cliente (ficha), Titular, Nivel
  (el vigente al apuntar, TEXTO LIBRE sin CHECK), Clave (sin CHECK), Fecha, Importe (lo que se ahorra la clienta, euros SIN IVA; NULL = sin valor
  en euros), Coste (para la empresa si es distinto y se conoce; NUNCA hacia la app ni hacia los vendedores), Detalle (para la clienta),
  Origen (Automatico/Manual), Referencia, ReferenciaUnica, Pedido, Usuario, Creado, Anulado + MotivoAnulacion, AnuladoPor, AnuladoEl.
- **Vale para cualquier nivel o beneficio futuro sin tocar el esquema** (Carlos, 10/12/26): ni CHECK, ni columnas, ni índices, ni lógica por
  nivel o por clave; el catálogo vive en código (`ClavesBeneficioClub`) y se amplía sin script; «Mi club» y el resumen agrupan por lo que haya
  en los datos y lo desconocido sale con su propio nombre (test con un nivel «Plata» inventado).
- **Idempotencia sin índice filtrado**: `ReferenciaUnica` = la referencia o «#guid»; índice ÚNICO Empresa + Clave + ReferenciaUnica. Anular
  pone «…#A{Id}»: la referencia queda libre para volver a apuntarla.
- **EL punto de apunte** `RegistroBeneficiosClub.Apuntar(ApunteBeneficioClub)` (en el acto, devuelve Id/YaEstaba/SinTabla) y
  `ApuntarEnSegundoPlano` (para los enganches: no retrasa a quien llama). Nunca lanza (ELMAH y sigue), no se alista en la transacción de quien
  llama, clave fuera del catálogo o datos incompletos = no apunta y ELMAH; sin la tabla no hace nada (ELMAH una sola vez). Un enganche nuevo
  pasa `Nivel = ReglaNivelClubTienda.Texto(nivelVigente.Nivel)`, `Titular = nivelVigente.Titular` y una `Referencia` estable.
- **Catálogo** (claves que la app conoce para el icono: Portes, Moodle, DescuentoCursos, Eventos; las demás, el genérico):

| Clave | Beneficio | Dónde se concede hoy en el código | Cómo queda registrado | Qué falta |
|---|---|---|---|---|
| `Portes` | Portes condonados (Platino 100 %, Oro 50 %) | Tienda online: el importador de Nesto (`ReglaOfertasYClubTienda`), no la API. Pedidos de vendedor y app de clientes: la línea de condonación del corte 2 (11/12/26, APAGADA con `Club.CondonacionPortes`) | Tienda: AUTOMÁTICO por sus líneas «GASTOS DE TRANSPORTE - CLUB …» (no se copian a la tabla). Vendedor: el reconocedor nocturno apunta cada pedido servido con «Pedido N» (la misma referencia que a mano: no se duplica) | Encender el interruptor cuando Carlos cierre las dudas del corte 2 |
| `Moodle` | Cursos online gratis (2 Platino / 1 Oro al año) | En ningún sitio | A mano (Importe = tarifa del curso sin IVA) | El mecanismo que da el curso (inscripción en Moodle) y su enganche |
| `DescuentoCursos` | 10 % Platino / 5 % Oro en cursos | En ningún sitio | A mano (Importe = descuento en euros) | El corte 6: aplicar el descuento con su propio origen y apuntarlo con la línea como referencia |
| `ReservaCursos` | Platino reserva sin adelantar la señal (gratis y sin cupón) | «Inscribir» de eventos (`ReservaCursosClub`, 11/12/26, APAGADA con `Club.ReservaCursos`) | AUTOMÁTICO al inscribir (sin importe, referencia «Inscripcion {Id}»); también a mano | Encender el interruptor; dudas en la sección «Reserva de cursos de las Platino» |
| `Eventos` | Plaza reservada 72 h Platino / 48 h Oro | En ningún sitio | A mano (sin importe) | El corte 5: guardar que la inscripción entró en el periodo reservado y apuntarlo |
| `PrestamoAparato` | Préstamo de los 3 aparatos de Alberto | Nota de entrega de texto («PRESTAMO HIDRA 7»), sin cliente-aparato-días | A mano (Importe = cuota de alquiler de referencia de esos días) | El préstamo como dato (aparato, cliente, fechas, cuota) y su enganche |
| `ContenidoRedes` | Materiales para redes por mes y familia | La app de clientes por la API (22/12/26, APAGADO con `Club.MaterialesDifusion`; ver «Materiales de difusión») | Cada descarga, una vez por mes y marca (22/12/26) | Crear el permiso de Graph y encender |

  Fuera del catálogo (no son beneficios que se «disfruten» uno a uno): «centro de referencia» y la insignia; los protocolos privados se
  descartaron el 09/12. **Hoy ningún beneficio se concede en código de la API**: no hay enganche automático que conectar; todo lo nuevo, a mano.
- **Endpoints** (`ClubController`, clientes de la tienda 403 en todos):
  - `POST api/Club/Beneficios?ensayo=true` {Empresa, Cliente, Clave, Fecha?, Importe?, Coste?, Detalle, Referencia?, Pedido?} →
    `ResultadoBeneficioClubDTO` {Ensayo, Hecho, YaRegistrado, Codigo, Mensaje, Avisos, Beneficio}. Dirección, Informática y quienes aprueban
    (`Club.Aprobadores…`). `ReglaBeneficioClub`: cliente, clave del catálogo, detalle (≤ 200), importe y coste ≥ 0, referencia ≤ 50, fecha no
    futura (por defecto hoy) → 400; club apagado o «no se sabe» → 409 `CLUB_NO_VIGENTE`; no socia (por `LeerClientaMiClub` = EL punto de
    consulta) → 409 `NO_ES_SOCIA`; fecha antes de `Club.FechaVigor` o del `Desde` de su nivel actual → 400. Avisos (no impiden): en pausa por
    impago, sin importe, portes de la tienda. Misma clave y referencia → 200 con `YaRegistrado` (también en el ensayo). 503 sin tabla.
  - `DELETE api/Club/Beneficios/{id}?motivo=` → anula (no borra); 400 sin motivo, 404, 409 `YA_ANULADO`.
  - `GET api/Club/Beneficios?cliente=&desde=&hasta=&incluirAnulados=false` (los mismos) → `ListadoBeneficiosClubDTO`: por defecto el año en
    curso (`hasta` incluido), la ficha y su titular, hasta 1.000; `Coste` solo para Dirección e Informática.
  - `GET api/Club/Beneficios/Resumen?desde=&hasta=` (solo Dirección e Informática) → `ResumenBeneficiosClubDTO` {Niveles [Nivel, Miembros de
    hoy, SociasConBeneficio, Importe, Coste, ImportePorMiembro, ImportePorSociaConBeneficio, ComprasUltimos12MesesFoto, PorcentajeSobreCompras,
    Beneficios [Clave, Nombre, Socias, Veces, Importe, VecesSinImporte, Coste, VecesConCoste, Fuente]], Total, Notas}. Dos consultas: el
    registro agrupado por titular, nivel y clave, y los portes de la tienda de las fichas de los miembros de HOY (por trozos de 500, con su nivel
    de hoy; los de quien ya no es miembro no salen). Las compras son las de 12 meses de la ÚLTIMA FOTO, no la venta del periodo: no hay forma
    barata de sacarla.
- **«Mi club»**: `BeneficiosRegistradosClub` (UNA consulta, `SQL_MI_CLUB`, compartida en el cálculo por `ContextoBeneficiosClub.Compartido`)
  devuelve un beneficio por clave de los datos (no anulados, del año, de todas las fichas como ficha o titular), con su texto de usted
  (`TextosBeneficiosClub`): «Ha hecho sin coste cursos online valorados en X €», «Se ha ahorrado X € en el alquiler de aparatos», «Ha tenido
  descuentos en cursos por X €», «Ha tenido plaza reservada en N eventos…» (sin importe: sale sin sumar). Portes: `BeneficioPortesClub` suma
  líneas + lo apuntado con clave Portes en UN solo beneficio; el SQL descarta los portes apuntados de un pedido que ya lleva la línea del club
  (sin contar dos veces). Si el registro falla, Portes sigue con las líneas y el fallo va a ELMAH. El contrato con la app NO cambia. Tras
  apuntar o anular, `ServicioMiClub.Invalidar()`.
- Medición nocturna «w» (Mi club) y «w1» (resumen).
- No verificado: las consultas contra la BD real (ni la tabla existe); ver en la medición nocturna tras lanzar el script.

## Corte 2: portes condonados en los pedidos de vendedor (NestoAPI#918, 11/12/26) — APAGADO

### Línea de condonación aparte y reconocedor nocturno (11/12/26)
- **Qué**: en los pedidos de Nesto, NestoApp, la plantilla y el carrito de la app de clientes, a una socia con beneficios se le añade, junto a
  la línea de portes, una LÍNEA DE CONDONACIÓN: la MISMA cuenta 624… que la de portes, cantidad −1, precio = lo condonado (Platino 100 %, Oro
  50 % de la base de la línea de portes, a 2 decimales AwayFromZero), almacén, delegación, forma de venta, estado, IVA y fecha de la de
  portes, y texto fijo «CONDONACIÓN PORTES - CLUB PLATINO» / «CONDONACIÓN PORTES - CLUB ORO 50 %» (el principio
  `ReglaCondonacionPortesClub.PREFIJO_TEXTO` es lo que la reconoce; también sin tilde). **La línea de portes no se toca** (su importe solo lo
  cambian Almacén y Compras) y `ReglaBasePortes` no cambia: la condonación es de cuenta, no cuenta para el mínimo.
- **Tres llaves, las tres apagadas hoy**: `Club.Activo` y `Club.FechaVigor` (las dos dentro de `NivelVigente`, que devuelve «sin nivel») y
  `Club.CondonacionPortes` en ParametrosUsuario «(defecto)» (sin fila o distinto de «1» = apagada; se lee con los demás `Club.%`, caché de
  5 min). Con el interruptor apagado ni se pregunta el nivel. Hoy no cambia nada en ningún pedido.
- **LA regla** `ReglaCondonacionPortesClub` (pura, `Infraestructure/Club/CondonacionPortesClub.cs`): `Decidir(encendida, nivel, cp, basePortes)`
  = condona solo con `NivelVigente(...).ConBeneficios` (miembro y sin suspender), portes > 0 y **península** (CP español que no es 07, 35, 38,
  51 ni 52; Portugal o CP vacío no); `PlanSincronizar` para el PUT.
- **Dónde** (`CondonacionPortesClub`, nunca lanza: si falla, el pedido se guarda sin condonación y «[Condonación de portes]» a ELMAH):
  - POST `PedidosVentaController`: tras `GestionarLineasPortes` (fuera de Glovo y canal externo) `AnadirEnPedidoNuevo(pedido, cp)`; si el
    pedido ya trae una, no añade otra.
  - Carrito de la app (`PedidosClienteController.CalcularTotalDelCarrito`): la misma llamada, para que lo que se cobra sea lo que se graba.
  - PUT: tras quitar o reponer los portes, `PlanPedidoModificado` con las líneas que quedan (y la de portes recién creada): si ya está la que
    toca, nada; si cambian los portes, el nivel (o se suspende) o alguien tocó su precio, se quita y se pone la que toca; sin portes vivos, se
    quita. **Una condonación en un picking no se toca**, ni lo ya servido.
  - Las líneas de condonación NO cuentan como portes: `GestorPortes.EsLineaPortesViva`, `EsLineaPortesDto`, la búsqueda de
    `GestionarLineasPortes` y la del borrado de portes del PUT las excluyen (si no, «ya lleva portes» con solo la condonación, o el PUT
    borraría la condonación en lugar de los portes).
- **El reconocedor** (`ReconocedorCondonacionPortesClub`, al final del job `club-calculo` de las 3:35): con el club vigente y el interruptor
  encendido, UNA consulta (`LectorCondonacionesPortesClubSql`, NOLOCK, empresa y espejo) de las líneas de condonación SERVIDAS (Estado ≥ 2) de
  los últimos 35 días por `[Fecha Albarán]` (nunca antes de la entrada en vigor), agrupadas por pedido, y cada pedido al registro con
  `RegistroBeneficiosClub.Apuntar`: clave Portes, nivel por el texto, importe = −base, `Pedido` y referencia «Pedido N» («Pedido 3/N» en la
  espejo). **Sin contar dos veces**: es la misma referencia que se usa a mano (apunte idempotente: el segundo sale «ya estaba»); `SQL_PORTES`
  de «Mi club» solo lee el texto de la tienda, no este; y `BeneficioPortesClub` ya suma lo apuntado en UN beneficio «Portes». Por eso no hay
  una estrategia nueva en `NucleoBeneficiosClub`: otra que leyera las líneas contaría dos veces. Si apunta algo, `ServicioMiClub.Invalidar()`;
  lo que no apunte, a ELMAH. Medición nocturna «w2».
- Tests en `CondonacionPortesClubTests`.
- No verificado: contra la BD real (la línea aún no se crea; «w2» mide el recorrido); que `prdCrearFacturaVta` y la contabilidad lleven bien
  una línea 624 negativa (sí lo hacen con abonos). El picking quedó resuelto el mismo día (ver «Portes del club: decisiones de Carlos»).
- **Dudas para Carlos (por eso está apagada)**: (1) el texto («CONDONACIÓN PORTES - CLUB …» es una propuesta; una vez encendido, no se cambia
  sin cambiar el reconocedor); (2) la cuenta: la misma de los portes (lo hablado el 09/12) o una propia; (3) «solo servicio estándar»: hoy
  condona los portes que pone la API (los de `GestorPortes`), no Glovo ni canal externo; ¿y si el vendedor elige un servicio urgente?;
  (4) Portugal, Ceuta y Melilla fuera; (5) portes de una entrega parcial que añade el picking; (6) quién puede quitar la condonación (hoy
  el PUT la repone siempre); (7) un abono de la línea de condonación no desanota el registro.

### Portes del club: decisiones de Carlos (11/12/26)
Sigue TODO APAGADO con sus tres llaves (`Club.Activo`, `Club.FechaVigor`, `Club.CondonacionPortes`). Lo decidido y cómo queda:
- **(a) Texto y cuenta**: como estaban («CONDONACIÓN PORTES - CLUB PLATINO» / «… ORO 50 %», la misma cuenta 624… que los portes).
- **(b) Solo península Y solo SERVICIO ESTÁNDAR**. El pedido NO guarda el servicio de la agencia (se elige al hacer el envío en Nesto),
  así que **no hay forma fiable de saber en el pedido si va urgente**. Criterio conservador en un método puro,
  `ReglaCondonacionPortesClub.EsServicioEstandar(ruta, cp, fechaPedido, bases de las líneas de portes)`, con la MISMA fuente que pone los
  portes: la ruta es de las que llevan portes (`GestorImportesMinimos.esRutaConPortes`: FW, 00, 16, AT, OT o sin ruta; ni Glovo ni
  recogida en tienda) y **cada línea de portes vale justo el importe estándar** de ese CP y fecha (`GestorPortes.ImportePortesEstandar`, el
  mismo `AsignarImporteYCuentaPortes` de `CalcularPortes`). Unos portes con otro importe (los que Almacén o Compras suben para un urgente,
  o cambian a mano) no se condonan (`MOTIVO_NO_ESTANDAR`). `Decidir` gana el parámetro `servicioEstandar`. Consecuencia: unos portes
  provinciales de un pedido anterior al 01/10/26 (3,50 €) con fecha de hoy ya no son «estándar»; no afecta (el club arranca en 2027).
- **(c) Entregas parciales del picking**: los portes que añade `GeneradorPortes` también se condonan, con la misma línea (misma cuenta, −1,
  mismo texto) y las mismas llaves: `CondonacionPortesClub.DecidirPortesDelPicking` (nunca lanza) + `ReglaCondonacionPortesClub.LineaPicking`
  (cuenta contable reservada entera, cantidad −1, base negativa); la `LinPedidoVta` con `CrearLineaVta(..., −1, importe)` y el texto fijo.
  Sin N+1: el nivel sale de `IServicioClub.NivelVigente`, que lee la tabla de miembros ENTERA en caché (5 min) y el impagado solo de las
  socias (caché de 10 min); y solo se pregunta cuando el picking acaba de añadir portes. `AsignadorPicking.LineaNuevaDeLaPasada`: las líneas
  nuevas (Id 0) del picking se casan con la primera fila sin asignar en esta pasada (si no, la condonación caía en la fila de los portes,
  misma cuenta, y se quedaba sin picking); si todas están asignadas, como antes.
- **(d) La condonación no cuenta como portes en el picking**: UNA regla, `GestorPortes.EsCuentaPortesSinCondonacion(tipo, cuenta, texto)`,
  que usan `EsLineaPortesViva` y `PedidoPicking.LlevaPortes` (para eso `LineaPedidoPicking.Texto`, que rellena `RellenadorPickingService`).
  `LlevaPortes` sigue contando la comisión contra reembolso como antes (no se ha cambiado). La comprobación «ya tiene portes» de
  `GeneradorPortes` (consulta a la BD) excluye la condonación por su texto fijo. La base para el mínimo (`ReglaBasePortes`) ya dejaba fuera
  todas las 624.
- **(e) Quitarla: Almacén y Compras** (la misma regla que deja cambiar el importe de los portes: `UsuarioPuedeSuprimirPortes`). En el PUT,
  si quien guarda es de esos grupos y en este PUT se ha borrado una línea de condonación (no llega o llega a 0), `PlanPedidoModificado(...,
  quitadaAhoraPorQuienPuede: true)` no la repone y el controlador deja el rastro en Modificaciones en el MISMO SaveChanges del PUT
  (`Tabla = CondonacionPortesClubQuitada`, `Anterior = "empresa/pedido"`, `Nuevo` = las líneas quitadas; `CondonacionPortesClub.RastroQuitada`).
  Para que no vuelva sola en el siguiente guardado de otra persona: con ese rastro (`CondonacionPortesClub.QuitadaAProposito`, UNA lectura
  acotada al pedido por Tabla + Anterior exacto, y solo si el plan iba a poner una) no se repone a nadie, tampoco en el picking. A los
  demás usuarios que la quitan, se les repone como hasta hoy. Sin columna nueva ni script.
- Tests: `CondonacionPortesClubTests` (los de antes con portes estándar: Madrid 5 € con fecha 12/01/2027 y ruta FW; y los nuevos de servicio
  estándar, quitada por Almacén/Compras, rastro, lectura perezosa, picking, `LlevaPortes` y `LineaNuevaDeLaPasada`).
- **No verificado**: el picking real con una entrega parcial de una socia (no hay test de BD de `GeneradorPortes`); que la consulta del
  rastro por Tabla + Anterior en Modificaciones sea rápida (solo se hace con el club encendido y si iba a poner la línea).
- **Dudas que siguen abiertas**: (1) abonar la línea de condonación no desanota el apunte del registro de beneficios (el reconocedor solo
  apunta, nunca resta); (2) si Almacén cambia el IMPORTE de la condonación en vez de quitarla, el PUT la rehace a lo que toca; (3) el rastro
  «quitada a propósito» es para siempre en ese pedido (si Almacén quiere volver a ponerla, a mano); (4) urgente que se cobra con el importe
  estándar (si alguien lo hace así, se condonaría: no hay forma de verlo en el pedido).

## Reserva de cursos de las Platino: sin señal, gratis y sin cupón (NestoAPI#918, 11/12/26) — APAGADO

Decisión de Carlos (10/12/26): «no paga nada, el curso le sale GRATIS y sin cupón; pierde el derecho a la tercera falta».

- **Dónde**: `ServicioInscripcionesEventos.Inscribir` (POST `api/Eventos/{id}/Inscripciones`, desde Nesto, NestoApp y TNV). En un evento de
  pago, si NO entra ya pagada y la clienta es Platino con beneficios, entra como la gratuita: `Inscrita`, modalidad `Gratuita`, sin fecha
  límite, sin enlace de pago, sin factura y sin cupón (todo eso ya lo hace la modalidad gratuita de #690). Las plazas se comprueban igual
  que siempre. La modalidad que pida (Reembolsable/No reembolsable) se ignora. Los demás caminos que crean inscripciones (cobro de la señal,
  plantilla de cursos, PrestaShop, jobs) NO pasan por aquí.
- **EL punto de decisión**: `ReservaCursosClub.Decidir(empresa, cliente)` (nunca lanza): interruptor → `IServicioClub.NivelVigente` → solo si
  es Platino con beneficios, las faltas. Regla pura `ReglaReservaCursosClub.Decidir(encendida, nivel, faltas)`; `FALTAS_PIERDE_DERECHO = 3`
  (con 3 faltas ya no). Si no se pueden contar las faltas (sin tabla, fallo), NO se concede (se reserva como siempre). Oro, suspendida o sin
  club: como siempre.
- **Las faltas**: `LectorFaltasReservaCursosClubSql.SQL_FALTAS`, una lectura: filas de `dbo.ClubBeneficios` con clave `ReservaCursos`, no
  anuladas, del titular o de la ficha, cuya inscripción (`Referencia` = «Inscripcion {Id}») está en «No asistió» (la lista de asistencia de
  #908). Sin tabla nueva: el derecho perdido es un cálculo, no una marca. Cuentan las de siempre (sin ventana de tiempo).
- **Registro**: al crear la inscripción, `RegistroBeneficiosClub.Apuntar` con clave `ReservaCursos`, sin importe, referencia «Inscripcion {Id}»
  (idempotente), detalle «Reserva sin señal de «título» del dd/MM/yy», el titular y el nivel del nivel vigente.
- **Respuesta (aditiva)**: `InscripcionEventoDTO.ReservaClubPlatino` = true (solo sale cuando es true) y el aviso de usted al principio de
  `Avisos` («Reserva del club Platino: no se adelanta la señal; el curso le sale gratis y sin cupón. Si falta 3 veces, pierde este
  derecho.» o cuántas faltas lleva). Si ya lo ha perdido, la inscripción va con señal y el aviso «Ha faltado 3 veces…». Nesto, NestoApp y TNV
  no necesitan cambios para que funcione (enseñan los avisos que ya enseñan; TNV no recibía avisos y ahora puede recibir este).
- **Apagado** por tres llaves: `Club.Activo`, `Club.FechaVigor` (dentro de `NivelVigente`) y la suya, `Club.ReservaCursos` en
  ParametrosUsuario «(defecto)» (sin fila o distinto de «1» = apagada). Sin script.
- Tests: `ReservaCursosClubTests` (regla, llaves, lo que pregunta, fallos, apunte, SQL) y tres en `EventosHorarioModalidadAsistenciaTests`
  (Platino sin señal, con tres faltas paga, evento gratuito no pregunta).

### Prioridad en eventos con aforo (72 h Platino, 48 h Oro): NO construida (11/12/26)

Decidido: Platino 72 h y Oro 48 h antes de abrir al público, y guardar que la inscripción entró en el periodo reservado. Sin construir
porque los eventos NO tienen fecha de apertura de inscripciones (`Evento` no la guarda; se abren al crearlos y se anuncian con
`Eventos/{id}/Anunciar`). Propuesta: una columna `FechaAperturaPublico` (fuera del EDMX, script sin lanzar) y, antes de esa fecha, solo
inscriben Platino desde 72 h antes y Oro desde 48 h antes, apuntando el beneficio `Eventos` con la inscripción de referencia.

### Dudas para Carlos (11/12/26)

- ¿La Platino puede elegir pagar la señal para tener el cupón? Hoy: no, se le aplica siempre (lo decidido es «sin cupón»).
- Faltas: ¿desde siempre o en una ventana (el año del club, 12 meses)? Hoy desde siempre. ¿Se recupera el derecho (al renovar, a mano)? Hoy
  no hay forma salvo anular las filas `ReservaCursos` de esas faltas en api/Club/Beneficios. Propuesta: contar las del año natural.
- ¿«Dijo que no podrá ir» con tiempo cuenta como falta? Hoy solo cuenta «No asistió» de la lista de asistencia.
- Si anula la inscripción, el beneficio queda apuntado (sin importe). Propuesta: anularlo al anular la inscripción.

## La pantalla de Nesto: lo que le faltaba de la API (NestoAPI#918 corte 3, 14/12/26)
Nesto ya tiene la pantalla «Club Oro y Platino» (Nesto 1b37d19a: `Modulos\Cliente\ClubOroPlatinoService.cs` y `ClubOroPlatinoViewModel.cs`).
Todo ADITIVO: ningún campo ni endpoint de antes cambia de forma ni de significado (también los usan la tienda y NestoApp). Funciona con el
club APAGADO y sin tablas, como lo de antes. Código en `Infraestructure/Club/PantallaClub.cs` (reglas puras y el Excel) más
`ServicioClub` (`CompletarDatos`, `Compras`, `ResolverLote`) y `ClubController`; tests en `NestoAPI.Tests/Infrastructure/Club/PantallaClubTests.cs`
(partial de `ClubTests`, con su `RepoFalso`).

- **UNA regla del visto bueno**: `ReglaPermisosClub.PuedeAprobar(usuario, esDireccion, grupo, parámetros)` = Dirección siempre; el resto,
  solo si está en la lista de ese grupo (Informática como cualquiera). La usan Aprobar, Rechazar, Excepciones (antes estaba escrita dos
  veces en `ServicioClub`), los lotes, `GET api/Club/PuedeAprobar` y el `PuedeAprobarla` de cada propuesta.
- **`GET api/Club/PuedeAprobar?empresa=1`** (`[Authorize]`; TNV 403) → `PermisoAprobarClubDTO` {`PuedeAprobar`, `Equipos` (["Calle"],
  ["Telefono"] o los dos para Dirección: los nombres del código, `Telefono` sin tilde), `EsDireccionOInformatica`, `Motivo` (de usted, null
  si puede: «Usted no puede dar el visto bueno a las propuestas del club: solo Alberto (clientas de vendedores de calle), Manuel (clientas
  de vendedor telefónico) y Dirección.»; para Informática fuera de la lista, «Informática ve el club, pero no da el visto bueno salvo que
  esté en la lista: …»; sin listas, «todavía no hay nadie en las listas …, así que solo Dirección»)}. Con los parámetros de la caché del club
  (`ReglaPermisosClub.Permiso`). No mira `Club.Activo`: la lista inicial se aprueba antes de encender.
- **`GET api/Club/Propuestas`**, aditivo: arriba `Vigente`, `MotivoNoVigente` y `VigenteDesde` (como los miembros); en cada pendiente
  `PuedeAprobarla` (bool, la regla de arriba con los parámetros en caché: sin consultas por fila; en el resultado de `POST api/Club/Revision`
  va a false), `NombreVendedor` (de la foto si la clienta tiene allí el MISMO vendedor; si no, de la lectura de abajo) y `Poblacion`. Las
  candidatas y «cerca de Oro» también llevan `Poblacion`.
- **`GET api/Club/Miembros`**, aditivo: `Poblacion` en cada miembro (en `ClientaClubDTO`, así que también en candidatas) y `VigenteDesde`.
- **Población y nombre de vendedor**: UNA lectura por llamada (`ServicioClub.CompletarDatos` → `RepositorioClubSql.LeerDatosClientas`, una ida
  por trozo de 500: `SQL_POBLACIONES` = población del contacto principal de cada titular, `ORDER BY ClientePrincipal DESC, Contacto` como la
  foto, y `SQL_NOMBRES_VENDEDOR` solo para los vendedores cuyo nombre falta). Si falla, el listado sale igual sin población (ELMAH como
  mucho cada 10 min). Solo en los dos GET y el Excel (no en la carga de la tienda ni en los avisos). Medición nocturna «w3».
- **`GET api/Club/Clientes/{empresa}/{cliente}/Compras`** (`[Authorize]`; mismos permisos de ver que el resto: quien ve todo, el vendedor
  sus clientas, el jefe las de su equipo; TNV 403) → `ComprasClientaClubDTO` {`Empresa`, `Cliente` (la ficha pedida), `Titular`, `Nombre`,
  `Poblacion`, `Vendedor`, `NombreVendedor`, `Aprobador`, `Vigente`, `MotivoNoVigente`, `VigenteDesde`, `NivelActual` (el del registro, null si
  no es miembro), `NivelPorCompras`, `MinimoPlatino`, `MinimoOro`, `Desde`, `Hasta` (ayer: hoy no cuenta, como la foto), `Compras12Meses`,
  `AparatosExcluidos`, `Meses` [{`Anio`, `Mes`, `Compras`, `Aparatos`, `Parcial`}] (los 13 meses naturales que toca el periodo, el primero y el
  último parciales), `Fichas` [{`Cliente`, `EsTitular`, `Compras`, `Aparatos`, `Impagados`}], `Impagados` [{`Empresa`, `Cliente`, `Fecha`,
  `Importe`, `Pendiente`, `SinLiquidar`, `Documento`, `Concepto`}] (los de `Club.MesesImpagados`, del más reciente, hasta 500), `MesesImpagados`,
  `ImpagadosSinLiquidar`, `ImpagadosSalida`, `FotoFecha`, `FotoCompras12Meses` (lo que dice la foto de la noche, para comparar), `Aviso`}.
  400 sin cliente o con un cliente que nunca es del club (`ReglaExclusionClub`), 404 «No existe el cliente N.», 403, 503 si falla la lectura.
  - **El MISMO núcleo que la foto**: las condiciones son ahora constantes compartidas de `RepositorioClubSql` (`FILTRO_LINEAS_COMPRAS`,
    `NO_ES_APARATO`, `FILTRO_IMPAGADOS`) con las que se construyen `SQL_CIFRAS` (sin cambiar lo que hace) y `SQL_DESGLOSE`; y el periodo,
    `ReglaPeriodoClub.Compras` (lo usa también `CalcularFoto`). Un test comprueba que los dos SQL llevan los tres trozos.
  - Fichas: las de la clienta en la última foto (titular primero); si no está en la foto, su grupo de equivalentes (`ReglaClientesEquivalentes`,
    una lectura de los enlaces) con el titular de `ReglaTitularClub`. Una ida con tres resultados (contacto principal de la ficha pedida, compras
    y aparatos por ficha y mes, impagados), por el índice de cliente, hasta 50 fichas. Funciona con el club apagado y sin las tablas del club
    (sin foto con que comparar, lo dice `Aviso`). Medición nocturna «w4».
- **`POST api/Club/Propuestas/Aprobar`** {`Ids`, `Ensayo`} y **`POST api/Club/Propuestas/Rechazar`** {`Ids`, `Motivo`, `Ensayo`} (`[Authorize]`;
  TNV 403) → `ResultadoLoteClubDTO` {`Ensayo`, `Accion` (Aprobar/Rechazar), `Total`, `Correctas`, `Fallidas`, `Mensaje`, `Resultados` [{`Id`,
  `Hecho`, `Correcto`, `Http`, `Codigo`, `Mensaje`, `Cliente`, `NivelAnterior`, `NivelNuevo`, `Excepcion`}]}. `Ensayo` por defecto TRUE (sin el
  campo no se guarda nada), como Excepciones y Revisión; las individuales siguen con su `ensayo=false` de siempre. Cada propuesta por
  `ServicioClub.Aprobar`/`Rechazar` (el mismo camino: permisos, transacción, tope y rastro); una que falla, o lanza (código `ERROR`, ELMAH),
  no impide las demás. `Hecho` = guardado (en ensayo siempre false, como la individual); `Correcto` = la individual habría dado 200. Ids
  repetidos, una vez. 400: sin Ids, más de 200 distintos («Como mucho 200 propuestas por llamada (ha mandado 201).»), un id ≤ 0, rechazar sin
  motivo. En ensayo cada una se comprueba sola: dos excepciones que caben por separado pueden no caber juntas (el de verdad da 409
  `TOPE_EXCEPCIONES` a la segunda). Cada propuesta hace sus 3 lecturas y su transacción (no se parte la lógica).
- **`GET api/Club/Miembros/Excel?empresa=1&aprobador=&vendedor=`**: el mismo listado que `GET api/Club/Miembros` (mismos filtros, permisos y
  vaciado antes de la vigencia para los vendedores; el mismo método privado `LeerMiembros`), en .xlsx con ClosedXML como los demás `…/Excel`
  (`GeneradorExcelMiembrosClub`, la forma de `GeneradorExcelPendientesEntregar`): hoja «Miembros» (Cliente, Fichas, Nombre, Población,
  Vendedor, Nombre vendedor, Aprueba, Nivel, Desde, Aprobado por, Excepción, Motivo, Compras 12 meses, Mínimo, %, Falta, % que falta, Umbral de
  salida, Zona de aviso, Bajo el umbral, Impagados, Sin liquidar, Días impagado, Suspendida, Siguiente nivel, Falta para subir, Sin foto) y
  hoja «Resumen»; fichero `ClubOroPlatino_Miembros_yyyyMMdd.xlsx`. 403 con el texto en el cuerpo.

### Para Nesto: lo que la pantalla puede usar ya
1. `GET api/Club/PuedeAprobar` al abrir: enseñar o no los botones de aprobar/rechazar/excepción y, si no puede, el `Motivo`.
2. `PuedeAprobarla` en cada propuesta: habilitar los botones por fila (y filtrar «las mías» sin pedir `aprobador=`).
3. `Poblacion` en propuestas y miembros, y `NombreVendedor` en las propuestas (`PropuestaClubModel` aún no los tiene).
4. `Vigente`/`MotivoNoVigente`/`VigenteDesde` en el GET de propuestas: el aviso de arriba sin pedir también los miembros.
5. `GET api/Club/Clientes/{empresa}/{cliente}/Compras` para el detalle de una clienta (por mes, fichas, aparatos aparte, impagados).
6. `POST api/Club/Propuestas/Aprobar|Rechazar` con selección múltiple: primero con `Ensayo` true para enseñar qué pasaría, luego `false`.
7. `GET api/Club/Miembros/Excel` para el botón «Exportar».

No verificado: las consultas nuevas contra la BD real (las tablas del club aún no existen; las mide la medición nocturna, «w3» y «w4»).

## Asesor del buscador: límites según el nivel (17/12/26)
Las clientas de la tienda, si algún día se les abre el asesor (`Buscador.Asesor.Clientes`, sin fila = cerrado), tienen límites según su
nivel: resto 5 preguntas nuevas al día, 6 mensajes por conversación y 7 días para retomarla; Oro 20, 15 y 3 meses; Platino 50, sin tope y un
año; y en el gasto del día de los clientes se corta antes al resto (70 %) que a Oro (90 %) y a Platino (100 %). El nivel sale de
`IServicioClub.NivelVigente` con el límite de 1,5 s del login (`NivelClubLogin`); apagado, suspendida o sin saberse = el resto. Detalle en
`buscador.md`.

## Materiales de difusión para redes en la app de clientes (NestoAPI#918, 22/12/26) — APAGADO
Decisiones de Carlos del 22/12/26. Dirección Comercial (Alberto) deja en SharePoint los materiales para que las Oro y Platino los publiquen en
sus redes, y la app (TNV) los lista por mes y familia y los descarga POR LA API. Código en `Infraestructure/Club/MaterialesClub.cs` (regla,
servicio, DTO) y `MaterialesClubGraph.cs` (lector); tests en `NestoAPI.Tests/Infrastructure/Club/MaterialesClubTests.cs`.
- **Dónde**: sitio `https://nuevavisionsp.sharepoint.com/sites/comitecoordinacion`, biblioteca de documentos por defecto («Documentos»,
  Shared Documents), carpeta `RRSS Clientas` / `{mes}` / `{marca}` / ficheros. Mes = carpeta que EMPIEZA por `yyyy-MM` («2027-02 Febrero»; lo de
  detrás es libre); marca = carpeta que se llama EXACTAMENTE como la descripción de la familia en Nesto (empresa 1), comparando sin mayúsculas,
  tildes ni espacios de más (`ReglaMaterialesClub.Normalizar`; la BD rellena con espacios). «Todas las marcas» se ofrece a todas. El
  `LEEME.txt` (y cualquier otra cosa) de la raíz se ignora.
- **LA regla (pura)** `ReglaMaterialesClub.Construir(listado plano, familias, hoy, meses)` → meses → marcas → ficheros, más lo que no casa:
  - **Qué meses** (propuesta, no hay decisión de negocio en contra): el EN CURSO y los anteriores hasta `Club.MaterialesMeses` (3 por
    defecto: febrero, enero y diciembre si hoy es febrero), NUNCA un mes futuro (Alberto los prepara antes: solo salen en el diagnóstico).
    Más meses = más llamadas a Graph (una por marca y mes).
  - **Tipos admitidos**: jpg, jpeg, png, gif, webp, heic, mp4, m4v, mov, webm y pdf (por la extensión; el MIME sale de ahí). Lo demás,
    las subcarpetas dentro de una marca (no se baja más) y los ficheros sueltos en la carpeta del mes se ignoran con su motivo.
  - **Carpeta sin familia**: no se ofrece y sale en el diagnóstico con hasta 3 familias de nombre parecido, para renombrar la carpeta.
- **Qué marcas ve cada clienta (decisión de Alberto, 22/12/26, la traslada Carlos)**: «Creo que deberían tener acceso solo a las familias que
  compren. Aquellas familias que en los últimos 12 meses hayan comprado más de 200 €». LA regla pura `ReglaFamiliasVisiblesClub.Ve(marca,
  clienta)` (el listado y la descarga pasan por la misma: la descarga no da nada que el listado no enseñe):
  - «Todas las marcas»: todas, siempre (también si sus compras no se han podido leer).
  - Una marca (carpeta casada con una familia): solo si lo comprado de ESA familia, sumando todas sus fichas, es ESTRICTAMENTE MAYOR que el
    mínimo (200,00 € no; 200,01 € sí).
  - Parámetros en ParametrosUsuario «(defecto)», con los demás `Club.%` (`ParametrosClub`): `Club.MaterialesMinimoFamilia` (sin fila = 200;
    0 o negativo = no se exige compra y se ven todas, como al principio, sin leer nada) y `Club.MaterialesMesesCompras` (sin fila = 12; 1-60).
  - **De dónde salen las compras**: `RepositorioClubSql.SQL_COMPRAS_FAMILIA` (implementa `ILectorComprasFamiliaClub.LeerComprasPorFamilia`),
    UNA consulta por clienta, NOLOCK, por el índice de cliente, con EL MISMO filtro de líneas que las compras del club
    (`FILTRO_LINEAS_COMPRAS`: producto, facturadas, empresa 1 y espejo 3, base imponible sin IVA; abonos y rectificativas restan) pero **CON
    los aparatos** (sin `NO_ES_APARATO`: aquí se mira qué marcas compra, no su nivel; diferencia deliberada). Agrupa por ficha y por la
    familia DE LA LÍNEA (`LinPedidoVta.Familia`, FK a `Familias` por Empresa + Número, con RTRIM; la espejo conserva el número al clonar la
    línea, `ClonarParaEmpresa`), y la regla suma las fichas (`SumarPorFamilia`, sin relleno ni mayúsculas). Fichas: las de la clienta por
    `ServicioClub.FichasDeLaClienta` (EL mismo `FichasDe` del desglose de compras: titular y fichas de la foto o, si no está, su grupo de
    equivalentes), hasta 50. Ventana `ReglaFamiliasVisiblesClub.Ventana`: los últimos N meses HASTA HOY ([hoy − N meses, mañana): lo
    facturado hoy cuenta), no el periodo cerrado del nivel (`ReglaPeriodoClub`), porque aquí no se compara con nadie ni hay foto que cuadrar.
    Solo se leen si en el catálogo visible hay alguna marca que decidir. Caché en memoria por clienta 15 min (2 si falla;
    `CacheMaterialesClub.Compras`): una descarga no vuelve a consultar. Consulta SIN PROBAR contra la base real.
  - **Si la lectura falla** (o no hay lector): nunca un 500; solo «Todas las marcas», ELMAH con «[Club Oro y Platino #918] [Materiales de
    difusión] Compras: …» una vez mientras siga igual, y si no queda nada que enseñar, `NoDisponible` con el mensaje de siempre. Descargar una
    marca que no ve (o con la lectura fallida) = 404 «Ese material ya no está disponible.», como lo que no existe.
  - Con materiales del mes pero ninguno de sus marcas: `Ok`, sin meses, `Motivo` «Todavía no hay materiales de las marcas que usted compra.
    Los verá aquí en cuanto los publiquemos.» (`MENSAJE_SIN_MARCAS_SUYAS`). El contrato con la app no cambia.
  - El beneficio `ContenidoRedes` de la descarga no cambia.
- **Llaves**: `Club.Activo` y `Club.FechaVigor` (dentro de `IServicioClub.NivelVigente`, EL punto de consulta) y la suya,
  `Club.MaterialesDifusion` en ParametrosUsuario «(defecto)» (sin fila o distinto de «1» = apagado; se lee con los demás `Club.%`). Ubicación
  por dato, sin fila = lo de arriba: `Club.MaterialesSitio` (URL), `Club.MaterialesBiblioteca` (vacío = la de por defecto; si no, por nombre o
  por el final de su dirección), `Club.MaterialesCarpeta`, `Club.MaterialesMeses` (1-24). Sin script: no hace falta ninguna fila para que
  esté apagado.
- **Graph** (`LectorMaterialesClubGraph`, HttpClient sin SDK, SOLO lectura): token de aplicación con EL núcleo `Infraestructure/Graph/
  TokenAplicacionGraph.cs` (sacado del lector del buzón de Compras, #857, que ahora lo usa también). Credenciales: `ClubMaterialesTenant`,
  `ClubMaterialesClientId`, `ClubMaterialesSecreto` en secretos.config si están las tres; si no, las de la aplicación del buzón de Compras
  (`ComprasBuzonTenant/ClientId/Secreto`). Pasos: `GET /sites/{host}:/sites/comitecoordinacion`, `GET /sites/{id}/drive` (o `/drives`),
  `GET /drives/{drive}/root:/RRSS Clientas:/children` y, de cada mes que interesa, sus marcas y lo de cada marca (`/items/{id}/children`,
  páginas de 200 con `@odata.nextLink`). Descarga: `GET /drives/{drive}/items/{id}/content` (302 a la URL firmada, que HttpClient sigue sin el
  token) y el flujo se reenvía a la app sin guardarlo.
- **Permiso que falta crear (a mano)**: en la aplicación de Entra que lea (la de Compras si no se ponen claves propias), permiso de
  APLICACIÓN **`Sites.Selected`** de Microsoft Graph con consentimiento de administrador; y luego, un administrador (Graph Explorer con
  Sites.FullControl.All) concede `read` a esa aplicación SOLO sobre el sitio: `GET https://graph.microsoft.com/v1.0/sites/nuevavisionsp.sharepoint.com:/sites/comitecoordinacion`
  para el id, y `POST https://graph.microsoft.com/v1.0/sites/{id}/permissions` con
  `{"roles":["read"],"grantedToIdentities":[{"application":{"id":"{ClientId}","displayName":"NestoAPI"}}]}`. Ni Sites.Read.All ni
  Files.Read.All (darían todo SharePoint).
- **Sin permiso o sin configuración**: nunca un 500. 401/403 = `SinPermiso`, 404 = `NoEncontrado` (sitio, biblioteca o carpeta), sin claves =
  `SinConfiguracion`, lo demás `Error`; para la clienta, «no disponible». A ELMAH («[Club Oro y Platino #918] [Materiales de difusión] …») UNA
  vez cada vez que el problema cambia, no en cada petición.
- **Caché** (en memoria, `CacheMaterialesClub.Global`): la lectura de SharePoint 15 min (2 min si ha fallado; aparte la de la app y la del
  diagnóstico), las familias 1 h, con un cerrojo para que no lean varias peticiones a la vez. Un fichero que Graph ya no encuentra al
  descargarlo vacía la caché.
- **Endpoints** (`ClubController`, `[Authorize]`). La clienta, como en «Mi club»: la del token (claim «cliente»), `?cliente=` distinto = 403;
  sin token de cliente, solo Dirección e Informática y con `?cliente=` (400 sin él); el resto, 403. La cuenta de demostración de Apple los
  tiene en su lista como reales (`Club.GetMateriales`, `Club.GetDescargarMaterial`, `Club.GetMiniaturaMaterial`): no es socia, así que le sale «no disponible».
  - `GET api/Club/Materiales?cliente=&empresa=1` → SIEMPRE 200, `MaterialesClubDTO` (CONTRATO con la app, no renombrar): `Estado` (`Ok`,
    `Apagado`, `SinNivel`, `Suspendida`, `NoDisponible`), `Disponible`, `Motivo` (de usted; con Ok y sin nada este mes: «Todavía no hay
    materiales este mes…»), `Nivel` ("" | "Oro" | "Platino"), `Meses` [{`Mes` «yyyy-MM», `Nombre` «Febrero 2027», `Familias` [{`Familia`
    (número de Nesto; null en «Todas las marcas»), `Nombre` (la carpeta), `TodasLasMarcas`, `Ficheros` [{`Ruta` «mes/marca/fichero», `Nombre`,
    `Tipo` Imagen/Video/Pdf, `Tamano` (bytes), `Modificado`, `Descargar` «api/Club/Materiales/Descargar?ruta=…»}]}]}]. Del mes más reciente al
    más antiguo; «Todas las marcas» primero; solo familias con ficheros y meses con alguna.
  - `GET api/Club/Materiales/Descargar?ruta=&cliente=&empresa=1` → 200 con el fichero (Content-Type por la extensión, `attachment` con
    `filename*` UTF-8 y longitud si Graph la da); 400 si la ruta no es exactamente «mes/marca/fichero» (sin `..`, `\`, `:`, `%`, `~`, control,
    barras al principio o al final, segmentos vacíos o con espacios alrededor); 404 si no está ENTRE LAS SUYAS (se busca en el catálogo que se
    le enseña: nunca se pide a SharePoint una ruta que no salga de él, así que no hay recorrido de directorios); 403 con el motivo si está
    apagado, sin nivel o en pausa; 503 si SharePoint no contesta.
  - `GET api/Club/Materiales/Miniatura?ruta=&tamano=pequena|mediana&cliente=&empresa=1` (Carlos 23/12/26: «con miniaturas») → 200 con la imagen
    (`image/jpeg`, `Cache-Control: private, max-age=900`), la que genera SharePoint para imágenes, vídeos y PDF (`thumbnails` de Graph:
    pequena = «small», 96 píxeles de lado mayor; mediana = «medium», 176; sin `tamano`, pequena; otro, 400). La MISMA ruta y las mismas
    comprobaciones que Descargar (`ServicioMaterialesClub.Buscar`: 400, 403 y 404), pero NO apunta beneficio ni cuenta como descarga. 404
    también si no tiene miniatura o SharePoint falla (nunca 500 ni 503); el fallo, a ELMAH una vez al día por cada fallo distinto. En
    memoria 15 min (2 si ha fallado), como mucho 1.000. El DTO del listado NO dice si hay miniatura: saberlo pediría más a Graph; la app
    la pide y, con 404, enseña el icono del tipo.
  - `GET api/Club/Materiales/Diagnostico?empresa=1&refrescar=false` (Dirección e Informática; TNV 403) → `DiagnosticoMaterialesClubDTO`:
    interruptor y club, ubicación, `MesEnCurso`, `Aplicacion` (client id y qué claves; nunca el secreto), `Estado`/`Motivo`/`Http`/`LeidoEl`,
    `PermisoNecesario`, `MesesEncontrados` (cada carpeta del primer nivel con Visible/Futuro/Anterior/NoEsMes), `CarpetasSinFamilia` (mes,
    carpeta, ficheros, parecidas), `MarcasCasadas`, `Ficheros`, `Ignorados`. Lee el mes en curso, los de la ventana y los FUTUROS. Funciona con
    el interruptor apagado (para preparar). `refrescar=true` salta la caché (también la de las compras). Aditivo (22/12/26): siempre
    `MinimoFamilia` y `MesesCompras` en vigor; con `&cliente=N`, `Clienta` {`Cliente`, `Titular`, `Fichas`, `Desde`, `Hasta` (hoy), `Minimo`,
    `ExigeCompras`, `ComprasLeidas`, `Motivo` (si ha fallado), `Compras` [{`Familia`, `Descripcion`, `Compras`, `SuperaMinimo`}] de la que más a
    la que menos, `Marcas` [{`Mes`, `Carpeta`, `Familia`, `Ficheros`, `Ve`, `Motivo`}] de todo el catálogo leído (también lo futuro)}; sin el
    parámetro, `Clienta` null. No mira si es socia (vale para preparar).
- **Beneficio** (Carlos 22/12/26: «sí, tiene que contar»): cada descarga que sale bien (200) se apunta como `ContenidoRedes` por
  `RegistroBeneficiosClub.Apuntar` (`ServicioMaterialesClub.ApuntarBeneficio`, `ApunteDescarga`): UNA vez por clienta, mes y marca
  (Referencia «Materiales {yyyy-MM} {carpeta de la marca}», idempotente: bajarse veinte ficheros de la misma marca y mes es un
  beneficio), Detalle «Materiales para redes de {mes}: {marca}», Usuario «App», sin importe. Nunca impide la descarga (try/catch;
  el registro ya no lanza). Una descarga que no llega a 200 no apunta nada.
- **Cuándo se enciende** (Carlos 23/12/26): se puede activar en enero, cuando esté claro cómo se va a hacer; la tarjeta de la app NO se oculta
  mientras tanto. El interruptor sigue igual (`Club.MaterialesDifusion`, apagado).
- **No verificado**: nada contra Graph real (no hay permiso todavía): ni la resolución del sitio por ruta con Sites.Selected, ni el nombre
  real de la biblioteca, ni la redirección de la descarga; tampoco la consulta de familias contra la BD (`LectorFamiliasMaterialesClubEf`, una
  lectura de `Familias` por empresa), ni `SQL_COMPRAS_FAMILIA` (ni su tiempo, ni que `LinPedidoVta.Familia` venga relleno en todas las líneas
  de producto). Para probar tras crear el permiso: `GET api/Club/Materiales/Diagnostico?refrescar=true&cliente=N`.
- **Por decidir (Carlos/Alberto)**: si los aparatos deben contar para «compra la marca» (hoy SÍ; una clienta que solo compró un aparato de
  una marca ve sus materiales); si la marca de un aparato debe ser su familia o no dar materiales.

## Pendiente (otros cortes)
2 portes: encender `Club.CondonacionPortes` cuando se cierren sus dudas (hecho el 11/12/26, apagado), 3 Nesto (ficha y pantalla de aprobación), 5
eventos, 6 cursos, 7 TNV, 8 indicadores, 9 febrero. Todos deben preguntar SOLO a `IServicioClub.NivelVigente`.

## A quién se le enseña la pantalla del club en Nesto (sugerencia 1765, 23/12/26)
- Sancho: «todo el mundo tiene acceso a la pestaña platino y oro y no saben qué es». Carlos (22/12/26): hasta el 01/01/27 solo quienes
  aprueban y Dirección e Informática; el resto, desde ese día. Estaba para todos porque el botón de la cinta no tenía condición
  (corte 3: «para todos; quién ve qué lo decide la API»).
- API, ADITIVO: `PuedeVerPantalla` en `GET api/Club/PuedeAprobar` = `ReglaPermisosClub.PuedeVerPantalla` (pura): quien aprueba, o
  Dirección/Informática, o el club en vigor (`ReglaVigenciaClub.Vigente`: Club.Activo y hoy ≥ Club.FechaVigor). Con el club apagado,
  el resto tampoco la ve después de la fecha. Sin consultas nuevas.
- Nesto: el grupo «Club» de la cinta de Clientes (y con él el panel lateral y Ctrl+K, que copian su visibilidad) se enseña con
  `CrearClienteViewModel.PuedeVerClub`, que lee `ClienteMenuBar` UNA vez al montarse. Mientras no se sabe o si la lectura falla, oculto.
  Con una API anterior (sin el campo): solo quien aprueba y Dirección e Informática.
- Solo es lo que se ENSEÑA: los avisos de la campana siguen abriendo la pantalla y los permisos de cada listado no cambian.
