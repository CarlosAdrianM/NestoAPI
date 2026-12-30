# Buscador asesor («Modo IA»)

Aparte de `GET api/buscador` (Lucene, público, lo usan tres clientes), que NO cambia.

## Asesor del buscador, corte 1: la API (17/12/26)

Port a C# de un prototipo en Python. Las instrucciones al modelo, las fichas y los criterios viven en tablas y se importan: **nada de
eso va en el repositorio** (es público).

### Piezas (`Infraestructure/Buscador/Asesor/`)

| Pieza | Qué hace |
|---|---|
| `BuscadorAsesor` | Núcleo PURO: puntuación (media de los dos productos escalares + 0,12 · BM25, ajustes por uso, exclusivo, aparato, estado 4, necesidades, piel, fuerza, muestras), casa/cabina, 30 candidatos, 10 criterios + 5 de personas, 8 preguntas de cursos y el mensaje para ELEGIR. |
| `TextoPython` | Los detalles de Python que cambian el texto: `str(None)`, `json.dumps(ensure_ascii=False)`, cortes por punto de código, «verdad», `sin_null`, tokenizador del léxico (NFD, `[a-z0-9]{3,}`, plurales). |
| `ReglaRespuestaAsesor` | Reglas puras tras el modelo: solo refs de los candidatos, sin el mismo producto repetido (familia + 3 primeras palabras), máximo 3, nota de familias de zona, pregunta clave solo si cambia el producto y tope 4 por charla, avisos (el del modelo solo con «cuidado»), visita a tienda para aparatos de PVP ≥ 800, cortes por embarazo/lactancia (por programa, lo diga o no el modelo) y fuera de tema. |
| `ClienteIaAsesorOpenAI` | Chat JSON (temperatura 0) y embeddings; HttpClient estático, TLS 1.2, sin proxy, 60 s, reintentos solo con 429/5xx; nunca registra la clave. No toca `ServicioOpenAI`. |
| `ServicioAsesorBuscador` | Orquestación: SIGUE (con charla) ‖ ENTENDER, vectores, buscar, ELEGIR, REPASO (solo con pregunta clave). Fallo o JSON inválido de OpenAI → 503 y ELMAH. |
| `ProveedorCatalogoAsesor` | Catálogo inmutable en memoria: un cargador a la vez, caduca a la hora al usarlo, se invalida al importar o recalcular; si una recarga falla sigue con el anterior (ELMAH, reintento a los 5 min). Nombre, grupo, subgrupo, familia, PVP, estado, exclusivo y tamaño se leen EN VIVO; producto anulado o inexistente, fuera. |
| `RepositorioAsesorSql`, `ImportadorAsesorSql` | ADO.NET; la importación, todo o nada con `UnidadDeTrabajo.TodoONadaAsync`. |
| `ServicioVectoresAsesor` + `AsesorJobsService` | Recalcula por Hangfire, en tandas de 100, solo lo que falta o cuya huella (SHA-256 del texto) ha cambiado; sin dos a la vez. |

Paridad con el prototipo: `ParidadBuscadorAsesorTests` (variable `BUSCADOR_ASESOR_PARIDAD`, Inconclusive sin la carpeta). Los productos
escalares se hacen en doble y se redondean a float32, como numpy.

### Tablas (`Scripts/BuscadorAsesor.sql`)

`BuscadorAsesorFichas`, `BuscadorAsesorCriterios`, `BuscadorAsesorTextos` (por versiones), `BuscadorAsesorVectores`,
`BuscadorAsesorCharlas`, `BuscadorAsesorMensajes` (tokens, coste en USD, ms por paso, versiones de textos y modelo) y
`BuscadorAsesorValoraciones`. Sin ellas: 503 `BUSCADOR_ASESOR_SIN_TABLAS`. Sin datos o sin textos: 503 `BUSCADOR_ASESOR_SIN_DATOS`.

### Endpoints (`BuscadorAsesorController`, `[Authorize]`, `[CerradoAClientesTienda]`)

- `POST api/Buscador/Asesor/Preguntar` {Charla?, Pregunta} → {Charla, Mensaje, EsContinuacion, PreguntaClave, SegunRespuesta, Opciones
  (con Disponible por `ReglaDisponiblesProductos`, null si falla), Aviso, Milisegundos, Detalle (solo Dirección e Informática)}. 400
  vacía o > 1.000; 404 charla ajena; 429 topes; 503 OpenAI.
- `POST …/Mensajes/{id}/Valoracion` (quien preguntó o gestión; repetir la cambia) · `GET …/Mensajes?desde=&hasta=&nota=&pagina=&tamano=` (gestión).
- `GET …/Puede` {Puede, Motivo} · `GET …/Estado` (gestión).
- `POST …/Importar` {Ensayo = true, Fichas?, Criterios?, Textos?, DesactivarLasQueNoVengan = false} (gestión): cuerpo leído tal cual
  (sin convertir fechas), límite de 16 MB SOLO para esta ruta en Web.config; se puede importar por partes.
- `POST …/Vectores/Recalcular` {Ensayo = true} (gestión): ensayo = cuántos faltan; si no, 202 con el trabajo de Hangfire.

### Interruptores (ParametrosUsuario, empresa 1, «(defecto)»)

| Clave | Sin fila | Valores |
|---|---|---|
| `Buscador.Asesor` | Gestion (Dirección e Informática) | `Gestion`, `Empleados`, `Apagado` |
| `Buscador.Asesor.PreguntasDia` | 200 por usuario | entero |
| `Buscador.Asesor.GastoDiaUsd` | 5 (global) | decimal |
| `Buscador.Asesor.Modelo` | `gpt-4.1-mini` | nombre del modelo de chat |

Embeddings: `text-embedding-3-large`. Clave: `OpenAIKey` de appSettings.

### Puesta en marcha, en orden

1. Lanzar `Scripts/BuscadorAsesor.sql` como sa.
2. Publicar la API.
3. `POST …/Importar` con `Ensayo: true` y luego `false` (los once textos desde el corte 4, criterios y fichas, de `importar_v4`; por
   partes si hace falta). Sin uno de los once textos, 503 `BUSCADOR_ASESOR_SIN_DATOS`.
4. `POST …/Vectores/Recalcular` con `Ensayo: true` (cuántos) y luego `false`; esperar a que `GET …/Estado` diga 0 pendientes.
5. Probar con Dirección/Informática (sin fila del interruptor) y revisar `GET …/Mensajes`.
6. Abrir a empleados con `Buscador.Asesor` = `Empleados` cuando se decida.

## Asesor, corte 2: seguridad, referencias y dudas (versión 3 del prototipo, 17/12/26)

Todo aditivo sobre el corte 1. Paridad: `ParidadBuscadorAsesorTests` contra `paridad_v3` (16 casos de recomendar y de duda, más los
cortes por medicación y la limpieza); los criterios y los textos, de `importar_v3`.

- **Textos nuevos** (en `BuscadorAsesorTextos`, nada en el repositorio): `CLASE`, `DUDA`, `JUEZ`, `DUDA_REPASO` (con `{0}` donde va lo
  que se pregunta; la importación lo exige) y `MEDICACION` (la expresión regular del corte, un dato importable; la importación comprueba
  que compila). `ENTENDER` y `ELEGIR` cambian de versión al importar los nuevos. `TextosAsesor.TODOS` son ahora los nueve.
- **Cortes por programa, antes de llamar al modelo:** medicación o enfermedad (`MEDICACION`) sobre TODA la charla (lo anterior y el
  mensaje nuevo) y embarazo sobre el mensaje; después, fuera de tema y embarazo con lo que entendió el modelo, también en las dudas.
- **Avisos y contraindicaciones en ELEGIR:** los 14 criterios con `seguridad` o sentido «evitar» más parecidos a la pregunta, en un bloque
  delante de los criterios (`BuscadorAsesor.Avisos`, `CatalogoAsesor.IndicesAvisos`). El texto de cada criterio lleva `[con marca
  referencia]` y `SEGURIDAD: …` (`TextoCriterio`). Los filtros de lo que no se usa hasta que lo mire Formación se aplican al exportar.
- **Referencias arregladas** (`ReglaRespuestaAsesor.ArreglarReferencias`): si el modelo pone el nombre (o «referencia nombre») en
  `ref`, se busca entre los productos del mensaje, en opciones y en «según la respuesta».
- **Limpieza** (`Limpiar`): ningún «por qué» ni respuesta promete «sin contraindicaciones», «sin riesgos», «apto para embarazadas»… Si no
  queda ninguna opción ni aviso, `AVISO_NO_ENCONTRADO` (`Final`).
- **Respuesta directa** (`DudaAsesor`, `ReglaDudaAsesor`): CLASE va en paralelo con ENTENDER (y con SIGUE). Si dice «duda»: vectores de
  la pregunta y de «producto + pregunta», 8 fichas (primero las nombradas por referencia), 22 criterios y hasta 6 avisos; DUDA; el JUEZ
  solo si dice que sabe «si» y es un «¿se puede?»; si la frase no lo dice, DUDA otra vez con `DUDA_REPASO` y «sabe» pasa a «parte» (o
  «no»).
- **Respuesta aditiva** en `POST …/Preguntar`: `Tipo` («recomendar» | «duda»), `Respuesta`, `Sabe` y `Nombrados` (con Disponible). En el
  detalle: `Clase`, `AvisosUsados`, `Cita`, `Juez` y `Corregida`. Pasos nuevos: `CLASE`, `DUDA`, `JUEZ`, `DUDA (repaso)`.
- **Constantes en código** (mensajes al usuario, no instrucciones): `AVISO_MEDICACION`, `AVISO_NO_ENCONTRADO` y la expresión de las
  promesas de seguridad.

## Asesor, corte 3: clientes de la tienda con límites según el nivel del club (17/12/26)

Números aprobados por Carlos. Regla pura `ReglaLimitesClientesAsesor` (`LimitesClientesAsesor.cs`).

- **Siguen cerrados:** `Puede`, `Preguntar` y `Valoracion` llevan `[AbiertoAClientesTienda]`, pero con un token de cliente contestan el
  MISMO 403 que el filtro mientras `Buscador.Asesor.Clientes` no esté encendido (sin fila = cerrado; `Encendido`/`1` = abierto). No cambia
  con `Buscador.Asesor` = `Empleados`; `Apagado` apaga también a los clientes. La gestión (Estado, Mensajes, Importar, Vectores) sigue
  cerrada siempre. El cliente es SIEMPRE el del claim «cliente» del token.
- **Nivel:** `IServicioClub.NivelVigente` por `NivelClubLogin.Leer` (1,5 s como mucho, nunca lanza). Club apagado o antes de la fecha
  (no `Sabido`), suspendida, sin nivel o sin saberse = el resto.
- **Límites por nivel** (resto / Oro / Platino): preguntas nuevas al día (conversaciones que empiezan, contadas en `BuscadorAsesorCharlas`
  por cliente) 5 / 20 / 50; mensajes en una conversación 6 / 15 / sin tope propio; conversación que se puede retomar desde su último
  mensaje 7 / 90 / 365 días. Solo se limita lo que se pregunta o se retoma: no se borra nada.
- **Gasto:** `Buscador.Asesor.GastoDiaUsd` sigue siendo el de los empleados (mensajes sin cliente); el de los clientes va aparte,
  `Buscador.Asesor.Clientes.GastoDiaUsd` (5), y se corta por orden: el resto al 70 %, Oro al 90 % y Platino al 100 %.
- **Respuestas:** aditivos `PreguntasRestantes`, `TopeDia` y `NivelClub` («», «Oro», «Platino»; null para empleados, que también
  reciben su tope y lo que les queda). Topes: 429 `BUSCADOR_ASESOR_TOPE` (día), `…_TOPE_CONVERSACION` y `…_TOPE_GASTO`; 409
  `BUSCADOR_ASESOR_CONVERSACION_CADUCADA`. Mensajes de usted; al resto se le menciona el club solo si está en vigor (y no a una socia
  suspendida).
- **La seguridad no depende del nivel** (embarazo, medicación, avisos): es la misma regla para todos.
- **Tablas:** `Cliente` en `BuscadorAsesorCharlas` y `BuscadorAsesorMensajes` (en el CREATE y con `ALTER … ADD` si ya existieran),
  índice `IX_BuscadorAsesorCharlas_ClienteCreada`; el estado da `GastoHoyClientesUsd`, `ClientesAbiertos` y `TopeGastoDiaClientesUsd`.

| Parámetro («(defecto)», empresa 1) | Sin fila |
|---|---|
| `Buscador.Asesor.Clientes` | cerrado |
| `Buscador.Asesor.Clientes.GastoDiaUsd` | 5 |
| `Buscador.Asesor.Clientes.PreguntasDia.Resto` / `.Oro` / `.Platino` | 5 / 20 / 50 |
| `Buscador.Asesor.Clientes.MensajesConversacion.Resto` / `.Oro` / `.Platino` | 6 / 15 / sin tope («0» = sin tope) |
| `Buscador.Asesor.Clientes.DiasRetomar.Resto` / `.Oro` / `.Platino` | 7 / 90 / 365 |
| `Buscador.Asesor.Clientes.UmbralGasto.Resto` / `.Oro` / `.Platino` | 0,70 / 0,90 / 1,00 (admite «70») |

Sin hacer: no hay una lista de «mis conversaciones» para el cliente (lo que se enseña); cuando la haya, con el mismo plazo de
`DiasRetomar`.

## Asesor, corte 4: «sin X» y «ya tengo el aparato» por programa (versión 4 del prototipo, 17/12/26)

Regla pura `ReglaFiltrosAsesor` (`FiltrosAsesor.cs`), solo en el camino de recomendar. Paridad: `ParidadBuscadorAsesorTests` contra
`paridad_v4` (22 casos, 14 con productos quitados, y por separado lleva/confirma, familias y frases quitadas); textos de `importar_v4`.

- **ENTENDER** (texto importado) devuelve además `sin` (ingredientes que no quiere), `busca` (`producto` / `aparato` / null) y
  `con_aparato`. `TOKENS_ENTENDER` pasa a 400.
- **Antes de buscar:** fuera los productos cuya ficha (nombre, texto y activos del resumen) dice que llevan lo de `sin` o algo de su
  familia, sin contar lo que va detrás de «sin», «libre de», «no contiene/lleva/incluye» o «exento de»; si `busca` = `producto`, los de
  grupo APA; y con `con_aparato`, el uso pasa a cabina (sale así en el ENTENDIDO de ELEGIR). El BM25 se calcula SOLO con los que quedan,
  como el prototipo, pero sobre el índice ya hecho (`LexicoAsesor.Puntuar(consulta, dentro)`): los filtros cuestan ~7 ms por pregunta y
  la búsqueda tarda lo mismo con ellos que sin ellos (medido en la paridad).
- **ELEGIR** lleva al final la nota `NOTA_SIN` (texto importado, `{0}` = los ingredientes) si hay `sin`.
- **Después de elegir** (tras `Final`): si la ficha de una opción no dice expresamente que no lo lleva, se quita el trozo del porqué que lo
  afirma y se añade «(Su ficha no confirma que no lleve X: mire la composición en el envase.)»; con `cuidado`, se quita lo que el porqué
  diga de enfermedades (`ReglaFiltrosAsesor.SALUD`, en código como la de las promesas).
- **Textos nuevos:** `NOTA_SIN` y `FAMILIAS_INGREDIENTES` (JSON «ingrediente» → [su familia], un dato; la importación comprueba el
  marcador y el JSON; si aun así no vale, sin familias y a ELMAH). Detalle: `Sin` y `Quitados` aditivos.
- **Token de la tienda sin cliente:** `Puede`, `Preguntar` y `Valoracion` contestan el 403 de siempre a un token de la tienda (claim
  «cliente» o «nif») cuyo «cliente» venga vacío, antes de llamar al servicio: si no, contaría como un empleado.

## Asesor, front office y juego: tarjetas, puntos, reto, marcador y conversaciones (18/12/26)

Para la pantalla nueva de Nesto (la barra «tipo Google»). Contrato con ejemplos en
`C:\Users\Carlos\Documents\Buscador\frontoffice\CONTRATO_FINAL.md` y desviaciones en `CAMBIOS_CONTRATO.md`. Todo ADITIVO; lo nuevo,
cerrado a los clientes de la tienda (el filtro de la clase) salvo las tarjetas, que a ellos les llegan como antes.

**Tarjetas** (`TarjetasAsesor`, el único sitio): `Precio` (PVP del catálogo con 2 decimales; 0 = null), `UrlFoto` (`FotosProductoAlmacen`,
la caché de 12 h de Ariadna), `Tamano` y `UnidadMedida` (nueva columna del catálogo, `Productos.UnidadMedida`) en `Opciones`,
`SegunRespuesta` (también `Disponible`) y `Nombrados`. Sin consulta por opción: el disponible en UNA lectura y las fotos en paralelo; si
algo falla, la tarjeta sale sin ello (a ELMAH) y la pregunta no falla. Se rellenan antes de guardar el mensaje: lo guardado ya las lleva.

**Pasos en vivo** (`PasosVivosAsesor`): con `IdPeticion` en `Preguntar` (100 caracteres como mucho), el hub de siempre (`AvisosHub`) manda
`asesorPaso {IdPeticion, Paso, Texto}` al grupo del usuario: ENTENDER, DUDA, JUEZ, BUSCAR («Buscando entre 2.453 productos…»), ELEGIR y
REPASO. Avisar nunca hace fallar la pregunta (a ELMAH). Sin `IdPeticion`, como antes.

**Puntos** (`ReglaPuntosAsesor`, pura): el libro `dbo.BuscadorAsesorPuntos` tiene una fila por usuario (SIN dominio) y clave
(«M128|Juzgar|12345»). Los de una valoración son FUNCIÓN de lo guardado: al valorar se recalculan en la misma transacción (los suyos y las
coincidencias de los demás en ese mensaje) y lo que deja de valer se queda a 0; repetir no acumula, nunca se borra.

| Concepto | Puntos | Cuándo |
|---|---|---|
| Preguntar | 1 | pregunta nueva de un empleado, no seguida ni «Fuera», de 15 caracteres y dos palabras (30/12/26), 10 al día como mucho (`Preguntar` devuelve `Puntos {Ganados, Total}`) |
| Juzgar | 2 | por opción juzgada (Recomendaria o NoEncaja: lo mismo, para no premiar decir que sí) |
| Motivo | 3 | por NoEncaja con un motivo de verdad (15 caracteres, letras, no «aaaa») |
| Orden | 2 | si ordena al menos dos opciones de otra forma |
| EchaEnFalta / MotivoFalta | 5 / 3 | las 2 primeras referencias que no estaban, con su motivo; refs que no existen o anuladas = 400 |
| FaltaPreguntar / Dano | 4 / 5 | con texto de verdad / marcado |
| Reto | 3 | valorar con juicio la pregunta de otro compañero (`PuntosPosibles` = 2 × opciones + 3) |
| Confirmado | 5 | por cada «echa en falta» o «no encaja» que dice otra persona en el mismo mensaje, a las dos |
| Criterio / Ajuste | 50 / ± | a mano: `POST …/Puntos` (Dirección e Informática, `Ensayo` por defecto) |

La valoración de un empleado: `Nota` opcional (si no viene se DEDUCE, `ReglaNotaAsesor`: el CHECK de la tabla no admite otra cosa),
`Opciones [{Producto, Juicio, Motivo}]` y `MotivosEchaEnFalta`; responde `{Mensaje, Puntos {Ganados, Antes, Total, Desglose}}`. La de un
cliente de la tienda, exactamente la de antes.

**Reto** (`ReglaRetoAsesor`): pregunta de otro, nueva, de recomendar, con 2 opciones o más, sin corte, de 15 a 300 caracteres y sin datos
personales (correo, teléfono, NIF/NIE/CIF, 5 cifras seguidas, «cliente 123»); nunca de la tienda ni dice de quién es. Del día y estable
(`dbo.BuscadorAsesorRetosVistos`), primero los menos valorados y desempate por un hash del usuario y el día; opciones barajadas por
usuario. `?otro=true` da uno que no haya visto hoy; 204 si no hay. `POST …/Mensajes/{id}/Reto {Apto}` (gestión): sí, nunca o la regla
(`dbo.BuscadorAsesorRetos`). El filtro va en C#: NV está en compatibilidad 100, sin funciones JSON; la consulta trae 200 como mucho.

**Marcador** (`ReglaMarcadorAsesor`): total y semana (desde el lunes) con nombres, empates con el mismo puesto (1, 1, 3), 100 filas,
`Yo` siempre (puesto null sin puntos). Fuera las cuentas de `Buscador.Asesor.Juego.FueraDelMarcador` (lista con comas; sin fila,
ninguna). Una consulta.

**Conversaciones**: `GET …/Charlas?pagina=&tamano=` (solo las suyas de empleado, 100 por página como mucho) y `GET …/Charlas/{charla}`
(404 si no es suya; Dirección e Informática, todas y con el detalle), con su valoración y las tarjetas con el disponible de AHORA.

**Sin el script** (`Scripts/BuscadorAsesorJuego.sql`, sin lanzar): la valoración se guarda como antes y `Puntos` = null; reto, marcador y
puntos a mano, 503 `BUSCADOR_ASESOR_JUEGO_SIN_TABLAS` (errores 208 y 207); las conversaciones solo leen las tablas del asesor y funcionan
(sin el índice `IX_BuscadorAsesorCharlas_UsuarioCreada` del script, más lentas). Nunca un 500.

## Porqués pulidos tras los recortes (18/12/26)

`ReglaPulidoAsesor` va DESPUÉS de `ReglaRespuestaAsesor.Final` y `ReglaFiltrosAsesor.Aplicar` (las dos del prototipo, con paridad; no se tocan) y solo actúa en un «por qué» al que esas reglas le quitaron texto: quita el «Además,»/«También,» con que empieza si ya no hay frase delante, el final colgado «…, por lo que si su cabello está dañado.» y la frase «no se especifica si contiene X» cuando detrás va el aviso «Su ficha no confirma que no lleve X». Un porqué sin recortes sale tal cual. Casos reales: mensajes de prueba 1-5 del 17/12/26. El prototipo de Python no lo lleva: si se hace una versión 5 de la paridad, este paso queda fuera de ella a propósito.

## Asesor: los criterios los deciden los jugadores con sus votos, el trivial de la espera y la supervisión (18/12/26)

Decisión de Carlos: que una aportación se convierta en criterio NO depende de un gestor, es AUTOMÁTICO por votos. Si hace falta una
persona, que sean varios jugadores. La directora técnica (`Buscador.Asesor.Juego.DirectoraTecnica`, lista; hoy Yolanda) vale más que
todos juntos. Contrato para Nesto: `C:\Users\Carlos\Documents\Buscador\frontoffice\CONTRATO_GESTION_FINAL.md`; desviaciones en
`CAMBIOS_CONTRATO_GESTION.md`, en la misma carpeta.

**Cómo nace una propuesta.** Al valorar un mensaje con el juego, el controlador encola por Hangfire
`GestionAsesorJobsService.ProponerYRedactar`; si no se puede encolar, la valoración sigue igual.
- `ReglaAportacionesAsesor.De` saca las aportaciones de la valoración: «puede hacer daño» siempre; «echa en falta» de un producto que no
  estaba entre las opciones; «no encaja» y «la recomendaría» con un motivo de 15 caracteres o más; «faltó preguntar» con 10 o más.
- Las que dicen lo mismo de un mensaje (mismo tipo y producto, el `Grupo`) forman UNA propuesta, y sus autores son coautores.
- El job la redacta con el modelo y el texto `CRITERIO`, que vive en la tabla de textos y se importa como los demás
  (`TextosAsesor.IMPORTABLES`). No está en `TODOS`, así que el asesor no lo exige, y el repo no lleva su contenido.
- Sin el texto, si el modelo falla o con el tope de gasto del día alcanzado, se queda `SinRedactar`: nadie la ve y el jugador no recibe
  ningún error.
- El repaso `buscador-asesor-propuestas` (cada hora, de lunes a sábado de 8 a 20) crea lo que falte de los últimos 3 días y reintenta
  las que siguen `SinRedactar` (hasta 20 por pasada y 10 intentos por propuesta).
- El gasto de redactar y probar va a `dbo.BuscadorAsesorGastos` y cuenta en el tope del día de empleados (`SQL_GASTO_HOY`).

**Votar.** La carta es NEUTRA y ANÓNIMA (Carlos, 13:45): «¿Está de acuerdo con esta afirmación?», nunca «un compañero propone».
- Ni la carta ni la respuesta del voto dicen quién aportó, cuántos votos hay, qué votaron los demás ni si votó la directora. Eso solo
  se ve en la supervisión.
- Sí / No / No lo sé, con un motivo opcional. Un voto por persona, que se puede cambiar mientras la propuesta está en votación.
- Los autores no votan (400) y cada uno cuenta como un Sí.

**`ReglaVotacionCriterio`** (pura):
- La directora técnica decide al momento, aunque todos digan lo contrario, y puede dar la vuelta a una propuesta ya decidida. Cuenta su
  último voto que no sea «No lo sé».
- Se acepta con Sí ≥ `VotosParaAceptar` (sin fila, 3) y Sí − No ≥ 2.
- Se rechaza con No ≥ 2 y No − Sí ≥ 2. «No lo sé» no cuenta.
- Las de seguridad («puede hacer daño», marcadas así, o que hablan de embarazo, lactancia, medicación o enfermedad) solo las decide la
  directora (`SeguridadSoloDirectoraTecnica`, sin fila = 1). Los votos de los demás se guardan igual. Carlos confirmó esta salvaguarda.

**EL núcleo**: `ReglaDecisionPropuestaAsesor.Planificar` (puro) + `RepositorioGestionAsesorSql.DecidirAsync` (una transacción ADO.NET
como la valoración del juego; en ensayo, rollback). Lo usan el voto, el trivial y el «forzar» de Dirección e Informática.
- Al aceptar, todo o nada:
  - el criterio `J{n}` activo con Origen «Juego», con `Datos` en la MISMA forma que un criterio de persona (`quien`…; la pregunta va en
    `pregunta_juego`, nunca en `pregunta`). Entra por el mismo camino que los demás: las reglas con paridad no se tocan;
  - 50 puntos `Criterio` a cada autor (`P{id}|Criterio`, solo si no existen);
  - 2 de `Validar` por voto Sí/No (`V{id}|Validar`, hasta 10 votos al día que puntúan);
  - 3 de `Acierto` a quien votó lo que salió (`V{id}|Acierto`, recalculado si la decisión cambia).
- Tras confirmar se calcula su vector y se recarga el catálogo. Si falla o hay otro cálculo en marcha, va a Hangfire
  `RecalcularVectoresConReintento`, con 5 reintentos.
- Al rechazar, el criterio se desactiva y nadie pierde sus 50 puntos.
- Si se vuelve a aceptar, se reactiva el mismo J{n}.
- Rastro en Modificaciones (Tabla `BuscadorAsesorPropuesta`) al forzar.
- La importación no pisa ni desactiva los criterios del juego.

**El trivial de la espera** (Carlos, 14:00; «como el dinosaurio de Google»). Nesto llama a `GET …/Trivial?idPeticion=` a la vez que
pregunta.
- Sale en 1 de cada `TrivialCadaPreguntas` (3) preguntas. Se cuenta con los mensajes de hoy ya guardados: sale cuando lleva 2, 5, 8…
- Como mucho `TrivialMaximoDia` (5) al día. Nunca afirmaciones de seguridad, nunca a clientes de la tienda.
- Tras `TrivialSaltadasSeguidas` (3) saltadas seguidas, el siguiente es `Obligatorio`. Un trivial sin contestar cuenta como saltado.
- 1 de cada `ControlCada` (6) es «de control»: una afirmación ya decidida. Su voto no cambia nada ni da acierto, pero sí los puntos de
  validar.
- `ReglaFiabilidadVotante`: con `ControlMinimo` (5) contestadas de control o más y menos del `ControlAciertoMinimo` (60) % de aciertos,
  los votos de esa persona se guardan pero no cuentan en la regla. Ella no lo nota.
- La respuesta del voto desde el trivial lleva `Estado = null` siempre, para no delatar las de control.
- La fiabilidad se ve en la supervisión (`Fiabilidad` en cada voto y `GET …/Votantes`).
- Aditivo (decisión de Carlos, 18/12/26): `Productos: [{Producto, Nombre, Sentido}]` en el trivial, los de la redacción guardada (los
  mismos de la carta, sin precio ni nada más, sin lectura nueva: `ServicioGestionAsesor.ProductosTrivial`), para que Nesto abra su ficha
  en otra pestaña; y `Antes` en cada fila de `GET …/Propuestas` (antes solo iba `EsContinuacion` y Nesto lo pintaba vacío), con el
  formato de la carta y en el MISMO lote (`SQL_HISTORIAL_PROPUESTAS` al final de `SQL_PROPUESTAS`; `TextoAntes`/`Anteriores` compartidos
  con la carta).
- Sin el script, 204.

**Supervisión** (Dirección e Informática; 403 el resto; cerrado a clientes de la tienda):
- `GET …/Propuestas`;
- `POST …/Propuestas/{id}/Forzar` (ensayo por defecto, con corrección opcional);
- `POST …/Propuestas/{id}/Redactar`, que es «volver a redactar»;
- `PUT …/Propuestas/{id}/Criterio`;
- `GET …/Votantes`;
- `GET …/Criterios?origen=Juego`;
- `POST …/Criterios/{clave}/Activo` y `PUT …/Criterios/{clave}` (solo los de Origen Juego, 400 los demás);
- `POST …/Aportaciones/Probar`: rehace la pregunta con el catálogo de ahora, sin guardar mensaje, sin puntos y sin contar en sus
  preguntas; su coste sí cuenta en el gasto;
- `GET …/Retos?estado=`;
- `GET/PUT …/Juego/FueraDelMarcador`, que escribe el parámetro «(defecto)» con rastro y funciona sin el script;
- `GET …/Gestion/Resumen`.

Además, `EsGestor` (aditivo) en `GET …/Puede`.

**Sin el script** `Scripts/BuscadorAsesorGestion.sql` (sin lanzar; va después de los dos del asesor y del juego):
- 503 `BUSCADOR_ASESOR_GESTION_SIN_TABLAS`;
- el trivial y el contador contestan «nada»;
- los jobs no hacen nada;
- la valoración, como antes.

Tablas del script:
- `BuscadorAsesorPropuestas`, `…Aportaciones`, `…Votos` (con `Origen`), `…PropuestasVistas`, `…Trivial` y `…Gastos`;
- índice `IX_BuscadorAsesorValoraciones_Fecha`;
- GRANT sin DELETE. Es idempotente.

Parámetros, todos en «(defecto)» y con su valor por defecto sin fila: `Buscador.Asesor.Juego.DirectoraTecnica`, `.VotosParaAceptar`,
`.SeguridadSoloDirectoraTecnica`, `.TrivialCadaPreguntas`, `.TrivialMaximoDia`, `.TrivialSaltadasSeguidas`, `.ControlCada`,
`.ControlMinimo` y `.ControlAciertoMinimo`.

**SQL nuevo para medir en producción.** Todo en `RepositorioGestionAsesorSql`, con lecturas en `WITH (NOLOCK)` y sin JSON en SQL (la
BD está en compatibilidad 100):
- `SQL_CANDIDATAS` (carta y trivial);
- `SQL_SITUACION_TRIVIAL` (en cada pregunta de quien tiene el trivial);
- `SQL_CUANTAS`;
- `SQL_LEER_PARA_DECIDIR` (10 resultados en un lote);
- `SQL_PROPUESTAS` (una página con aportaciones, votos, criterios y control en un lote);
- `SQL_RESUMEN` y `SQL_VOTANTES`;
- `SQL_MENSAJES_VALORADOS`, que usa el índice nuevo;
- y en `RepositorioAsesorSql`, `SQL_GASTO_HOY` y `SQL_ESTADO`, que suman `BuscadorAsesorGastos` si existe.

**Pruebas:**
- `GestionAsesorTests`: las reglas puras, el núcleo y los endpoints (403, 503, 400, 409, ensayo que no guarda ni recarga).
- `GestionAsesorLocalDbTests`: los tres scripts reales en LocalDB y el camino entero. Cubre propuesta, carta anónima, aceptada con sus
  50 puntos una sola vez, forzar, trivial, supervisión, seguridad solo por la directora y el 503 sin el script.

## Asesor abierto poco a poco: modo «Usuarios» con una lista (18/12/26)

Carlos quiere que, de momento, el asesor lo vea solo él y se vaya abriendo usuario a usuario.
- Interruptor `Buscador.Asesor` = «Usuarios» (ParametrosUsuario empresa 1, «(defecto)») → `ModoAsesor.Usuarios`: solo entran los
  usuarios de `Buscador.Asesor.Usuarios` (misma fila «(defecto)»). Van separados por coma o punto y coma, sin dominio, y se comparan sin
  mayúsculas ni espacios con el usuario del token sin «NUEVAVISION\» (`ReglaPuntosAsesor.UsuarioLibro`, la misma lista que la de la
  directora técnica: `ReglaParametrosVotacionAsesor.Lista`). Lista vacía o sin fila = nadie.
- En este modo Dirección e Informática NO entran por serlo: solo si están en la lista.
- Motivo del 403 y de `GET …/Puede`: «El asesor se está abriendo poco a poco: todavía no está disponible para su usuario.»
- Los demás modos no cambian (sin fila sigue siendo «Gestion»). Los clientes de la tienda, como siempre: solo con su interruptor.
- LA regla es `ReglaPermisosAsesor.Puede` y el único sitio del controlador que la llama es `Puede()`: Preguntar, Puede, Valoracion,
  juego, reto, marcador, conversaciones, validaciones y trivial pasan por ahí. La supervisión (Propuestas, Forzar, Criterios, Importar,
  Estado, Mensajes…) sigue siendo solo Dirección e Informática. En Valoracion, Dirección e Informática siguen pudiendo valorar sin
  «Puede», como con «Apagado» (supervisión).
- La lista se lee con la misma caché de un minuto que los demás parámetros y solo con el modo «Usuarios»: ninguna consulta nueva.
- `GET …/Estado`: `Modo` = «Usuarios» y `UsuariosEnLaLista` (aditivo).
- Nesto no cambia: le basta `GET …/Puede`.
- Pruebas: `BuscadorAsesorControllerTests.ModoUsuarios_*` y `LosOtrosModos_NoMiranLaLista`.

## Las cuentas de prueba no cuentan en la votación (Carlos 22/12/26)

Las propuestas 1, 2 y 4 se aceptaron con dos personas (Carlos, autor, y Lidia) porque la cuenta `Asesor` de las pruebas del 18/12 figuraba
como autora y sumó el tercer «Sí». Desde hoy las cuentas de `Buscador.Asesor.Juego.FueraDelMarcador` («las cuentas de prueba») no cuentan ni
como autoras ni como votantes: `ParametrosVotacionAsesor.CuentasDePrueba`, `ReglaVotacionCriterio.AutoresQueCuentan` y el filtro en `Decidir`
(los dos sitios que deciden: `DecisionPropuestaAsesor` y la supervisión de `ServicioGestionAsesor`). Lo ya aceptado no se toca. El orden de
las candidatas de la carta (`Faltan` con el recuento de SQL) sigue contando a todas: solo ordena.

## Desactivar un criterio de cualquier origen: los que nombran un producto anulado (Carlos 28/12/26)
- Carlos: «no se puede recomendar un producto que no vamos a poder vender». El 28/12/26, 152 de los 2.118 criterios activos con
  referencia tenían TODAS sus referencias anuladas (`Productos.Estado < 0`), todos de Origen «Protocolo».
- `POST api/Buscador/Asesor/Criterios/{clave}/Activo` {Activo, Motivo} ya no exige que el criterio sea del juego: activa o desactiva el de
  cualquier origen (Dirección e Informática, motivo obligatorio al desactivar, rastro en Modificaciones «BuscadorAsesorCriterio»).
  `PUT …/Criterios/{clave}` (corregir el texto) sigue siendo solo para los del juego (`SQL_CAMBIAR_CRITERIO`: «Origen = 'Juego' OR @datos IS NULL»).
- La revisión es de la rutina de cada sesión (cuaderno `Documents\Buscador\AL_DIA.md`): criterios activos cuya referencia (todas, si son
  varias) es de un producto anulado → desactivarlos con el motivo «Producto anulado: {referencia}». Sin job.
- Test: `GestionAsesorTests.ActivoCriterio_DeOtroOrigen_SeDesactivaPeroNoSeCorrige`.

## Dudas técnicas para formadoras (29/12/26)

Cuando dos criterios se contradicen (o no se sabe si uno vale), la supervisión crea una **duda** dirigida solo a las formadoras, y lo que
contesten decide. Es una carta aparte de «Validar», distinta a propósito: su respuesta puede anular un criterio.

- **Quién**: `Buscador.Asesor.Dudas.Formadoras` (usuarios sin dominio, con comas; vacía o sin fila = apagado para todos) y
  `Buscador.Asesor.Dudas.Decide` (la decisión final). La directora técnica (`Buscador.Asesor.Juego.DirectoraTecnica`) también contesta y
  también decide. Con `Buscador.Asesor` = «Usuarios», las formadoras tienen que estar además en `Buscador.Asesor.Usuarios`.
- **Tablas**: `Scripts/BuscadorAsesorDudas.sql`, **sin lanzar** (`dbo.BuscadorAsesorDudas` y `dbo.BuscadorAsesorDudasRespuestas`; los
  parámetros van comentados al final). Sin él, 503 `BUSCADOR_ASESOR_DUDAS_SIN_TABLAS` y lo demás igual.
- **Respuestas**: `ValeA`, `ValeB`, `NingunaDeLasDos`, `NoEsContradiccion`. Las dos últimas exigen explicación (400). No hay «no lo sé»: en
  Nesto, «Ahora no» la deja pendiente. Con un solo criterio, `ValeB` da 400 y Nesto rotula «Es correcta / No es correcta / Depende del caso».
- **Quién decide** (`ReglaDudaTecnica`, pura): la primera que contesta decide y se aplica. Si es quien decide, es la definitiva (`EsFinal`).
  Si no, la duda sigue saliéndoles a las demás: igual = solo se registra; distinta = `EnDesacuerdo`, no se cambia nada y campana a quien
  decide (sin nadie en `Decide`, a la directora técnica; sin ella, a quien creó la duda). Lo que conteste quien decide manda y deshace lo
  anterior si es otra cosa. Tras la definitiva, una respuesta distinta solo se registra y se le avisa a quien la dio. Contestar dos veces,
  409 `DUDA_YA_CONTESTADA`, salvo quien decide con la duda en desacuerdo.
- **Efecto**, todo en una transacción con bloqueo (`RepositorioDudasAsesorSql.ContestarAsync`, como `DecidirAsync`; no
  `TodoONadaAsync`, que pide un `DbContext` y esto es ADO.NET): el que pierde se desactiva con el mismo rastro en `Modificaciones` que
  `POST …/Criterios/{clave}/Activo` («Duda N: lo decide X»). Al deshacer solo se reactiva lo que desactivó ESA duda (`DesactivadoA/B`) y que
  ninguna otra dé por malo.
- **«No es una contradicción»** crea el criterio `D{duda}`, Origen «Persona», con la explicación **tal cual** en `que` (no se llama a ningún
  modelo) y las dos versiones en `condiciones`. Lleva `origen_duda: true`, y por eso una importación no lo pisa ni lo desactiva.
- **Puntos**, en el libro de siempre: `D{duda}|Duda` = +20 a quien decide (`…Dudas.PuntosResolver`) y `D{duda}|DudaCorreccion|{criterio}` =
  −2 a cada autor del criterio que pierde (`…Dudas.PuntosCorreccion`), con un motivo que dice qué decía su criterio, qué ha contestado la
  formadora y cuánto se resta. Solo criterios del juego, o de persona si `quien` es un usuario que ya está en el libro; nunca a la propia
  formadora, a una cuenta de prueba, ni por un vídeo o un curso. Una decisión deshecha deja sus apuntes a 0. Si quien decide confirma lo
  aplicado tras un desacuerdo, gana sus puntos y la primera conserva los suyos.
- **Negativos**: el marcador quitaba los totales ≤ 0 (`ReglaMarcadorAsesor`); ahora solo los que son 0. `GET …/Puntos/Mios` da los últimos 50
  apuntes, los negativos siempre, con el motivo solo en los de las dudas (el de un ajuste a mano es de Dirección).
- **Avisos**: campana de Nesto por Hangfire (`DudasAsesorJobsService`), una por persona y después de confirmar; si falla, la respuesta vale.
- **Endpoints** (`api/Buscador/Asesor/…`): `POST Dudas` {CriterioA, CriterioB?, Pregunta} y `GET Dudas?estado=` solo Dirección e Informática
  (409 `DUDA_YA_EXISTE` si esa pareja tiene una sin decidir; 400 si un criterio ya está desactivado; 404 si no existe); `GET Dudas/Pendientes`
  y `POST Dudas/{id}/Respuesta` {Respuesta, Explicacion} solo formadoras (403); `GET Dudas/SoyFormadora` a cualquiera que use el asesor.
- **Nesto**: la carta sale antes que el reto y «Validar» en la pantalla principal y al pulsar «Validar»; los apuntes, en «Clasificación».

**Sin construir**: detectar solas las contradicciones (las crea la supervisión, y de momento por la API: no hay pantalla para crearlas) y el
encargo de corregir el dosier o el vídeo de donde salió el criterio equivocado, que se hará cuando haya algo que mandar y llevará Laura
Villacieros. Ojo: si se vuelve a importar un fichero que trae un criterio desactivado, la importación lo reactiva (ya pasaba con los de
productos anulados): hay que quitarlo también del fichero.

## Un código no es una pregunta, el punto por preguntar y los ejemplos del buscador (Carlos 30/12/26)

De las 7 primeras preguntas de los usuarios, 6 no lo eran: «cajas», «tiendas», «reposición» (buscaban una pantalla), «24344» (un producto
anulado, que el buscador de productos no encuentra), «escribir correctamtne» y «chatgpt». Los puntos ya dados se dejan.

- **Un número o una referencia** (`ReglaCodigoAsesor`: lleva alguna cifra y es una sola palabra, o no lleva ninguna letra) no llega al modelo,
  no se guarda como mensaje, no cuenta en los topes ni da puntos. `Preguntar` contesta lo de siempre con `Tipo` = «noEsPregunta», `Mensaje`
  null, `Aviso` y `ProductoBuscado {Producto, Nombre, Anulado}` (null si no hay ningún producto con esa referencia en la empresa 1). `Charla`
  es la que vino o la vacía (`00000000-…`), y una vacía en la petición es «sin charla». **Excepción**: si el último mensaje de la charla
  terminó en una pregunta del asesor, un número puede ser la contestación («55») y sigue su camino. «Probar» no lo aplica.
- **Un cliente viejo** pinta un tipo que no conoce como una recomendación sin tarjetas y enseña el `Aviso`: no se rompe.
- **El punto por preguntar** (`ReglaPuntosAsesor.MotivoNoPuntua`): el largo mínimo de los retos (`ReglaRetoAsesor.EsCorta`, 15), dos palabras
  con letras, no es un código y no se ha cortado por «Fuera». Que el asesor no lo sepa (`Sabe` «no») no lo quita. `Puntos.Motivo` (aditivo) lo
  explica cuando no suma; null en una continuación o por el tope del día.
- **Ejemplos** para el texto de fondo: `GET api/Buscador/Asesor/Ejemplos?maximo=20` (1 a 50) → `{Ejemplos: [...]}`. Siempre 200: vacía si no
  puede usar el asesor, si es un cliente de la tienda, sin tablas o si falla la lectura. `ReglaEjemplosAsesor`: la privacidad de los retos,
  el punto de arriba, 90 caracteres como mucho, sin repetidas (sin mayúsculas, tildes ni signos) y contestadas (recomendación con alguna opción,
  o duda con `Sabe` distinto de «no»: una que no supo no anima a preguntar). Las cuentas de prueba sí valen. Las últimas 300 candidatas en una
  consulta, 15 minutos en memoria y la muestra al azar en cada llamada. Consulta SIN MEDIR (medición «ax»).

## Verificar jugando las respuestas a las dudas (Carlos 30/12/26)

«¿Cómo sabemos si la respuesta que le dimos era la correcta?» Las dudas («¿se puede usar aceite con la mesoterapia?») no salen en los retos porque
no recomiendan nada. Ahora se juegan aparte: la pregunta, lo que contestó el asesor y «¿Es correcta esta respuesta?». Las cifras y las decisiones,
en UNA regla pura, `ReglaVerificacionDuda` (`VerificacionDudaAsesor.cs`).

- **Votos**: `Si`, `No`, `EnParte`, `NoLoSe`. `No` y `EnParte` exigen un motivo (15 caracteres; 500 como mucho). `NoLoSe` no cuenta para nada
  salvo para no volver a preguntárselo. Una contestación por persona y respuesta, y no se cambia (clave única).
- **Estados**: `SinVerificar`; `VerificadaPorCompaneros` (3 «Sí» que cuentan y ventaja de 2 sobre No + En parte; no es una certeza); `Confirmada` e
  `Incorrecta` (SOLO la directora técnica, que decide sola y en el acto, también sobre lo que habían dicho los compañeros); `EnRevision` (2 en contra, o
  5 votos sin acuerdo). Fuera de `SinVerificar` ya no se pregunta a los compañeros: aunque 30 fueran a decir que sí, se para en 3. Los compañeros nunca la dejan
  como incorrecta.
- **Quién cuenta los votos** es `ReglaVotacionCriterio.Decidir`, la de los criterios (fiabilidad con las de control, cuentas de prueba, ventaja y
  mínimo de «No»); aquí solo se traduce. Directora técnica: los de `Buscador.Asesor.Dudas.Decide` y `Buscador.Asesor.Juego.DirectoraTecnica`,
  aunque las dudas técnicas estén apagadas.
- **Qué se juega** (`MotivoNoVerificable`): dudas contestadas de empleados, con la privacidad de los retos, sin cortar por programa, ni continuaciones, ni
  retiradas, ni la suya. También las de `Sabe` «no». Las de seguridad (embarazo, lactancia, medicación, enfermedad en la pregunta o en la
  respuesta) solo las ve la directora técnica, que tiene primero las que están en revisión. Los demás, la más cercana a decidirse.
- **Con los textos de ahora**: solo las contestadas con la versión actual de DUDA, DUDA_REPASO y JUEZ. **Límite conocido**: un cambio de CRITERIOS no se
  detecta (el mensaje no guarda su versión), así que una respuesta puede quedar verificada y contestarse hoy de otra manera. Al importar textos nuevos se
  dejan de preguntar las que ya había.
- **Puntos** (libro de siempre, claves `R{mensaje}|…`): 2 por Sí, No o En parte; 2 por «No lo sé» hasta 3 al día; +3 a los que dijeron lo mismo que
  se decide (a la directora técnica no). Nunca restan ni se quitan. En «Qué da puntos» solo con esto encendido.
- **Endpoints** (`api/Buscador/Asesor/Verificaciones`): GET `…/Siguiente` (204 si no hay; `mezcla=true` = solo si le toca entre los retos de hoy, una
  de cada 3; `salvo=` para pasar), POST `…/{mensaje}/Votar`, GET `…/Resumen` (Dirección e Informática), GET `…/EnRevision?estado=` (además, las
  formadoras). El reto del día no cambia. 409 `VERIFICACION_YA_VOTADA`, `VERIFICACION_CERRADA`, `VERIFICACIONES_APAGADAS`.
- **Tablas**: `Scripts/BuscadorAsesorVerificaciones.sql` (`BuscadorAsesorVerificaciones` y `…VerificacionesVotos`), **sin lanzar**; sin él, 503
  `BUSCADOR_ASESOR_VERIFICACIONES_SIN_TABLAS` solo aquí. Al lanzarlo queda encendido; se apaga con `Buscador.Asesor.Verificaciones` = 0.
- **Sin hacer**: convertir una que está en revisión en propuesta de criterio. Las aportaciones que hay nacen de valorar productos recomendados y
  habría que forzarlas: de momento, solo la lista con sus motivos.
- El resumen mira las últimas 500 dudas abiertas. Consultas SIN MEDIR (medición «ay»).

## Los nombres de los bloques no salen en las respuestas (Carlos 30/12/26)

Caso real: «Además, en LO QUE SABEMOS se señala que se deben evitar aceites y cremas…». Son los nombres de los bloques del mensaje que se le manda
al modelo. `ReglaNombresInternosAsesor.Quitar`, por programa y detrás de `ReglaRespuestaAsesor.Limpiar` (que es la del prototipo y no cambia), quita
la cita («en LO QUE SABEMOS se señala que», «los avisos indican que», «según la información disponible,») y deja la frase entera: «Además, se deben
evitar aceites y cremas…». La negación no se pierde («los avisos no indican que» → «no consta que») y lo que quede suelto deja de parecer una
etiqueta («nuestra información», «avisos»). No toca «la ficha del producto indica…» ni «los avisos de la etiqueta». Solo en las dudas; las
guardadas de antes no se cambian, pero se limpian al enseñarlas para verificar. Los textos del modelo no se han tocado: que `Sabe` diga «no» y luego
conteste es cosa del texto DUDA.
