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
3. `POST …/Importar` con `Ensayo: true` y luego `false` (los nueve textos, criterios y fichas; por partes si hace falta). Sin uno de los
   nueve textos, 503 `BUSCADOR_ASESOR_SIN_DATOS`.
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
