# Modelos de IA: puertas, registro, nota real y boletín

Los siete modelos que entrena NestoAPI, cómo decide cada uno si el nuevo sustituye al que está en uso (su «puerta»), dónde queda apuntado
cada entrenamiento, cómo se mide lo que de verdad aciertan y el boletín de los lunes. Lo de cada área sigue en su fichero (impagados en
facturacion-contabilidad.md, plazos en compras.md, tiempos de parada en reparto-propio.md); aquí, lo común.

## Los siete modelos y su puerta (14/12/26)

| Clave (registro) | Modelo | Cuándo entrena | Puerta | Dónde se apunta |
|---|---|---|---|---|
| `llamadas` | Llamadas sugeridas (Rapports) | sábados 2:30, job `reentrenar-modelo-llamadas` | **examen acumulado** (abajo) | dbo.ModelosEntrenamientos |
| `llamadas-subgrupo` | Llamadas sugeridas por subgrupo | el mismo job, después del general | examen acumulado; sin modelo propio, contra el general con el subgrupo pisado y tiene que GANAR | dbo.ModelosEntrenamientos |
| `sugerencias-productos` | Modelo 1 de sugerencias (propensión) | segundo sábado del mes, 2:30 | ganar a reglas-1 (condición mínima) y **examen contra el modelo en uso** con la misma puerta que llamadas (P@3 y NDCG@3; abajo); sin examen suficiente, **la puerta anterior** | dbo.ModelosEntrenamientos |
| `aceptacion-sugerencias` | Modelo 2 (aceptación ✓/✗) | domingos 3:30 | la suya (ProcesoAceptacion), frente al orden de hoy (P1) y al bayesiano | dbo.ModelosEntrenamientos |
| `impagados-remesas` | Probabilidad de devolución (#896) | domingos 4:40 | la suya, con el activo medido la misma noche | dbo.RemesasModeloEntrenamientos |
| `plazos-proveedores` | Plazos de proveedores (#853) | todas las noches 4:10 | la suya, con el activo medido la misma noche | dbo.PlazosProveedoresModeloEntrenamientos |
| `tiempos-parada` | Tiempos de parada del reparto (#881) | todas las noches 4:25 | la suya, con el activo medido la misma noche | dbo.RepartoTiemposModeloEntrenamientos |

Todos entrenan fuera de horario (cola «entrenamiento» de Hangfire, un hilo) y avisan en la campana de Nesto en cada ejecución.

## Puerta del modelo de llamadas: examen acumulado (Carlos, 14/12/26)

Carlos: «cada semana tenemos que conseguir mejores modelos, no peores». Antes el candidato se entrenaba con el MISMO corte que el activo
(veían casi lo mismo: la diferencia era ruido) y se comparaban con una semana; con «el AUC no puede bajar» se rechazaban candidatos
iguales y con 0,005 de tolerancia se aceptaban peores por ruido.

- C = primer día que el activo no vio (sus metadatos, `ContactosHasta`; el del deploy, la fecha del fichero − 8 días). H = fin de la ventana
  (hoy − 8 días, para que las etiquetas de 7 días estén cerradas). [C, H) se parte por la mitad en M (la mitad de más, al examen).
- El **candidato de examen** aprende con todo lo anterior a M (con el hueco de 7 días: `ConstructorDataset.Particion`), así que ha visto
  [C, M), que el activo no vio. Los dos se examinan SOLO con [M, H), que no ha visto ninguno.
- **Examen suficiente** (`PuertaExamen.Suficiencia`): 14 días en cada mitad, y en el examen 300 contactos y 30 positivos. Si no:
  `SinExamen`, el activo sigue y, como su corte no se mueve, el examen se acumula semana a semana. Motivo: «todavía no hay examen suficiente:
  1.500 contactos (60 positivos) desde el 04/12/2026, que el modelo activo no vio; hacen falta 28 días (14 para aprender y 14 para examinar):
  faltan 21 días».
- **Con examen** (`PuertaExamen.Decidir`), en este orden: bajan el AUC y la P@20 a la vez → nunca (`BajanLasDos`); la P@20 baja más de 1
  punto → no (`BajaPrecision`); el AUC sube → se promueve (`Gana`); |ΔAUC| ≤ 0,005 → **empate**: se promueve solo si el activo tiene MÁS
  de 28 días (`EmpateRefresco`: lleva datos más recientes), si no, no (`EmpateActivoReciente`); el AUC baja más de 0,005 → no (`BajaAuc`).
  Sin modelo propio que refrescar (el primer modelo por subgrupo) el empate no basta: tiene que ganar.
- Al promover, el modelo que se guarda es el entrenado con TODO (como siempre), con los mismos metadatos; el anterior queda en
  `modelo_llamadas_anterior.zip` y `simular=true` sigue sin tocar nada.
- Ejemplo con números: activo P@20 45,7 % · candidato 46,7 %; activo AUC 0,717 · candidato 0,714 → ΔAUC −0,003 (dentro de 0,005), P@20
  +1,0 punto: empatan. Con el activo de 35 días se promueve para refrescar; con uno de 7 días, no. Si fuera candidato 45,5 % y 0,716 (bajan
  las dos), nunca.
- El aviso: «Modelo de llamadas: promovido: se promueve porque GANA: …; activo P@20 45,7 % · candidato 46,7 %; activo AUC 0,717 · candidato
  0,714; examen: 1.850 contactos (420 positivos) desde el 18/12/2026». Sin examen: «se queda el que estaba: todavía no hay examen…».
- Calendario con el activo del 12/12/26 (corte 04/12): 19/12 → faltan 21 días; 26/12 → 14; 02/01 → 7; **09/01/2027 primer examen
  posible** ([04/12, 18/12) para aprender, [18/12, 01/01) para examinar), siempre que en esas dos semanas de Navidad haya 300 contactos y
  30 positivos; si no, el 16/01 con lo acumulado.
- Parámetros (appSettings; sin ellos, los del núcleo): `ModeloLlamadas:MaxBajadaAuc` (0,005, ahora la tolerancia del EMPATE),
  `ModeloLlamadas:MaxBajadaPrecision` (1 punto), `ModeloLlamadas:MinContactosExamen` (300), `ModeloLlamadas:MinPositivosExamen` (30),
  `ModeloLlamadas:DiasRefresco` (28). Las mitades de 14 días son constante del núcleo (`PuertaExamen.MIN_DIAS_POR_DEFECTO`).
- Código: `ModeloLlamadaPedido.Nucleo/Evaluacion/PuertaExamen.cs` (puro) y `Reentrenamiento/ExamenAcumulado.cs` (común al general y al de
  subgrupo); `PuertaCalidad` no se toca porque la usa la consola ModeloLlamadaPedido. Tests: `PuertaExamenTests`.

## Puerta del modelo de sugerencias: examen contra el modelo en uso (Carlos, 14/12/26)

El mismo principio que llamadas: el candidato se compara con el modelo EN USO con datos que ninguno de los dos vio, y la misma decisión
(`PuertaExamen.Decidir`, generalizada con los nombres de las métricas en `DescripcionExamen`; los textos de llamadas no cambian). Antes se
comparaba solo con reglas-1 y con «sin las features nuevas» (misma partición): nada decía si el nuevo era mejor que el que estaba.

- **Dónde se parte, sin leer la BD dos veces.** El modelo en uso (el último zip con PasaPuerta) se entrenó con las instantáneas hasta su
  `UltimaInstantanea` (json), con etiquetas hasta el mes siguiente: su corte C es ese mes + 2 (si el json no la tiene, la ventana del día
  que se entrenó por `DatosHasta`/`Fecha`; sin nada, no se promueve a ciegas). El **candidato de examen** es el que el entrenamiento ya
  mide (instantáneas hasta Corte − 2) y el **examen**, su validación de siempre (Corte y los dos meses siguientes, como da el top-3 la API).
  El modelo en uso se carga (`ProcesoEntrenamiento.MedirModeloGuardado`) y se mide en esas mismas sesiones; sale en el informe como «Modelo
  en uso (…)». Partir por la mitad, como llamadas, obligaría a construir otro dataset de 36 meses (el job más pesado, el doble de tiempo y
  memoria) para ganar dos meses: no compensa. El zip que se guarda sigue siendo el entrenado con TODO.
- **Orden** (`PuertaExamenSugerencias`, en la API): (1) la condición mínima de siempre, ganar a reglas-1 por 2 puntos de P@3 con la NDCG@3
  no peor y con historial de estados (si no, nunca); (2) sin modelo en uso, basta con ella: el primero tiene que ganar a las reglas, que es
  lo que se hace hoy; (3) sin corte del modelo en uso, no; (4) **examen suficiente**: el examen no lo vio (Corte ≥ C), el candidato aprendió
  al menos 1 mes que él no vio y hay 1.000 sesiones con algún positivo; si no, decide la **puerta anterior** (abajo); (5) la puerta común con la
  **P@3** de principal (gana si sube; empate si |ΔP@3| ≤ 0,5 puntos) y la **NDCG@3** de secundaria (no puede bajar más de 0,010): gana →
  sí; empate con un modelo en uso de más de 90 días → sí (refresco); empate con uno más nuevo → no; bajan las dos → nunca.
- **«Sin las features nuevas» ya no decide cuando hay examen**: se mide igual y sale en el informe (tabla, «Frente al modelo anterior») y en
  el Detalle del registro, como dato.
- **Mientras no hay examen suficiente, decide la puerta anterior (Carlos, 14/12/26, tarde).** Con los valores por defecto no habría examen
  hasta el 12/06/2027 y ningún modelo nuevo entraría en medio año. En el paso (4), por meses o por sesiones, se promueve o no según la
  puerta que había antes de 05e9574e (`PuertaExamenSugerencias.PuertaAnterior`, exactamente la de antes): la condición mínima del proceso
  (ganar a reglas-1 por 2 puntos de P@3, NDCG@3 no peor, con el historial de estados) y `PuertaCalidad.Decidir` con «sin las features
  nuevas» (no perder más de 0,5 puntos de P@3 frente a él). Queda `Pasaria`/`NoPasaria` con `PorPuertaAnterior` y se dice en todas partes:
  motivo «se promueve por la puerta anterior, sin examen: todavía no hay examen suficiente (… faltan N meses) y, mientras, decide la puerta
  anterior (…), que la cumple: …» (o «no se promueve … que NO la cumple: …»), el mismo motivo en el json (PasaPuerta), README e informe
  (cabecera «**Promovido por la puerta anterior, sin examen**» y la regla), el aviso de la campana y dbo.ModelosEntrenamientos (Resultado
  `Promovido`/`NoPromovido`, sin valores nuevos; en el Detalle `Paso` «puerta anterior, sin examen», `TipoDecision` «PuertaAnteriorSinExamen»,
  `PorPuertaAnterior` y `MotivoSinExamen`). Con examen manda el examen (la anterior no cuenta: «nunca si bajan las dos» sigue); sin corte del
  modelo en uso, sin la condición mínima o sin poder medir el activo, como antes (no). `SinExamen` solo sale si no se le da la puerta
  anterior (no pasa en el job). Solo sugerencias; llamadas no se toca.
- **Calendario con el modelo en uso de hoy.** Se entrena una vez al mes y cada promoción deja un modelo que vio hasta dos meses antes de la
  validación de su ventana, así que el examen tarda: con un modelo en uso entrenado el 12/12/26 (instantáneas hasta 10/2026, C = 12/2026)
  los entrenamientos de enero a mayo de 2027 no tienen examen (deciden por la puerta anterior; el aviso dice cuántos meses faltan) y el
  **primer examen es el del 12/06/2027** (validación 02-04/2027, el candidato aprendió 12/2026). Con `ModeloSugerencias:MinMesesAprendizaje`
  = 0 sería en abril. Por eso el refresco es a 90 días y no a 28: cuando llega el examen el modelo en uso siempre tiene más de 90.
- El aviso: «Modelo de sugerencias: promovido: se promueve porque GANA: … activo NDCG@3 0,175 · candidato 0,180; activo P@3 14,0 % ·
  candidato 15,3 %; examen: 2.400 sesiones (5.000 positivos) desde el 01/07/2026.» Sin examen: «promovido: se promueve por la puerta
  anterior, sin examen: todavía no hay examen suficiente (… faltan 5 meses) y, mientras, decide la puerta anterior (…), que la cumple: …».
  El informe lleva la sección «Examen contra el modelo en uso».
- Parámetros (appSettings; sin ellos, los de `OpcionesExamenSugerencias`): `ModeloSugerencias:MinMesesAprendizaje` (1),
  `ModeloSugerencias:MinSesionesExamen` (1.000: con ella el error típico de la P@3 es de ~1 punto), `ModeloSugerencias:MaxBajadaP3` (0,005,
  la tolerancia del empate, la misma que se toleraba frente a «sin las features nuevas»), `ModeloSugerencias:MaxBajadaNdcg` (0,010),
  `ModeloSugerencias:DiasRefresco` (90).
- La consola ModeloSugerenciasProductos no hace el examen: con el núcleo nuevo su decisión es solo la condición mínima (no se ha tocado ni
  ejecutado). Código: `NestoAPI/Infraestructure/SugerenciasProductos/PuertaExamenSugerencias.cs` (puro) y el job; tests:
  `PuertaExamenSugerenciasTests` (también la puerta anterior: cumple, no cumple, con examen no cuenta, solo sin examen) y
  `ReentrenamientoModeloSugerenciasTests`.

## Registro único: dbo.ModelosEntrenamientos

Una fila por entrenamiento (no las simulaciones) de los cuatro modelos sin tabla propia. Columnas: Fecha, Modelo (clave estable), Origen,
Resultado (`Promovido` / `NoPromovido` / `SinExamen` / `DatosInsuficientes` / `Error`, sin CHECK), Motivo, ModeloActivo (una fila a 1 por
Modelo, en la misma transacción), CorteActivo, CorteExamen, EjemplosEntrenamiento, EjemplosExamen, PositivosExamen, MetricaPrincipal,
ValorActivo, ValorCandidato, MetricaSecundaria, ValorActivo2, ValorCandidato2, ValorReferencia, Version, Segundos y Detalle (JSON).

- Llamadas y subgrupo: AUC y P@20 del examen (activo y candidato); el Detalle lleva el tipo de decisión, las dos mitades y los umbrales.
- Sugerencias: «pasaría» = Promovido (Calcular usa el último zip que pasa); sin examen todavía, `Promovido`/`NoPromovido` por la puerta
  anterior con `TipoDecision` «PuertaAnteriorSinExamen» en el Detalle (`SinExamen` ya no sale del job). P@3 y NDCG@3 del
  candidato; referencia reglas-1. Con examen (desde el 14/12/26), el «activo» es el modelo en uso medido en el MISMO examen, con
  CorteActivo, CorteExamen y PositivosExamen; sin examen, vacío. En el Detalle, el paso y el tipo de decisión, los meses aprendidos, los días
  del modelo en uso, los umbrales, «sin el estado» y la P@3 del anterior en su validación.
- Aceptación: «pasa» = Promovido. AUC del modelo 2 frente al P1 de hoy (el activo de verdad), precisión de la primera, referencia el
  bayesiano.
- `RegistroEntrenamientosModelos.Apuntar` nunca lanza: sin la tabla, ELMAH UNA vez («Todavía no existe dbo.ModelosEntrenamientos») y sigue;
  el aviso de la campana sale igual y en el momento.

## Nota real por semana: dbo.ModelosNotaSemanal

Lo que predijo cada modelo frente a lo que pasó, por semana cerrada (Modelo, Semana = lunes, Metrica, Valor, Casos, Positivos). Job
`modelos-nota-semanal`, lunes 6:50 (Madrid): una consulta por modelo, solo lectura con NOLOCK; idempotente (solo las semanas cerradas que
faltan de las últimas 12; las que no tienen ningún caso se reintentan). Un modelo que falla no para a los demás.

| Modelo | De dónde | Métricas | Madurez |
|---|---|---|---|
| llamadas | SugerenciasContacto atendidas con Probabilidad > 0 y PedidoEn7Dias | AUC, P@20 por vendedor (≥ 20 contactos) | 9 días |
| impagados | RemesasPrediccionesImpago con Probabilidad y Devuelto | AUC | 46 días |
| plazos | vPedidosCompraEnviosError (FechaModelo frente al primer albarán) | error medio en días, % que llega tarde | 1 día |
| sugerencias | SugerenciasProductosMostradas «m1-…» sin exploración, con respuesta o pedido | acierto (añadida o en el pedido), AUC | 7 días |
| aceptación | SugerenciasProductosSombra «m2-…» con respuesta ✓/✗ | AUC | 2 días |

Sin nota real (y qué haría falta):
- **Llamadas por subgrupo**: no se guarda qué subgrupo eligió el vendedor ni la probabilidad del modelo por subgrupo (la de
  SugerenciasContacto puede ser la del subgrupo si se eligió, sin decirlo); haría falta apuntar ambos y si el pedido de los 7 días incluyó
  ese subgrupo.
- **Tiempos de parada**: los minutos previstos que se guardan de cada parada son los de la regla; haría falta guardar también los del modelo.

## Boletín de los lunes

Job `modelos-boletin`, lunes 8:35 (Madrid), una vez por semana (dbo.Modificaciones, Tabla «ModelosBoletin», Anterior «Semana yyyy-MM-dd»):
UN aviso en la campana a `ModeloLlamadas:UsuariosAviso` (por defecto Carlos) y, si ParametrosUsuario «(defecto)» `Modelos.BoletinCorreo`
tiene direcciones (separadas por «;»), un correo desde nesto@. Arriba: «Esta semana: 1 promovido, 4 se quedan como estaban, 2 sin datos
suficientes» (sin datos = SinExamen, DatosInsuficientes o sin nada apuntado; los que no entrenaron esta semana «se quedan como estaban»;
los errores, aparte). Por modelo: último entrenamiento y resultado, el motivo en una frase, desde cuándo está en uso el activo (la última
fila activa; en llamadas, si no hay, la fecha del fichero), lo que falta de examen y la nota real de las últimas 4 semanas con su tendencia
(mejora / empeora / estable; en el error, subir es empeorar). Impagados, plazos y tiempos se leen de sus tablas tal cual (activo =
Promovido, sin métrica = sin datos).

- `GET api/Modelos/Resumen`: lo mismo en JSON. `POST api/Modelos/Boletin/Ensayo?correo=…@nuevavision.es`: solo a quien lo pide (su campana
  y, si lo da, ese correo); no cuenta como el de la semana. Los dos, solo Dirección e Informática (403 «Solo Dirección o Informática pueden
  ver el estado de los modelos.»).

## Script (sin lanzar)

`Scripts/ModelosEntrenamientos.sql`: las dos tablas, sus GRANT a `[NUEVAVISION\RDS2016$]` y `Modelos.BoletinCorreo` = '' en «(defecto)».
Idempotente; da igual antes o después de publicar. Sin él, todo funciona como antes (el registro avisa una vez en ELMAH, la nota no
calcula y el boletín sale con «sin entrenamientos apuntados» en los cuatro modelos nuevos).

## Sugerencias: qué es «sin las features nuevas» (14/12/26)

Las features nuevas son las de la versión 2 (NestoAPI#683): el estado del cliente y cuánto compran los clientes en ese estado
(EstadoCliente, ClientesEstado12Meses, ProporcionEstado12Meses, ProporcionFamiliaEstado12Meses, IndiceEstado, IndiceFamiliaEstado). «Sin las
features nuevas» es el MISMO LightGBM entrenado con las features de la versión 1 en la MISMA partición y medido igual (top 3 con la
diversidad de la API). Es una ablación del día que se añadieron las features, no una comparación con el modelo en uso: no dice si el nuevo
es mejor que el activo. Decisión de Carlos (14/12/26): deja de decidir y queda como dato del informe y del registro; decide el examen contra
el modelo en uso (arriba).
