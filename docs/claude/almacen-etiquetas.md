# Almacén: códigos de barras, etiquetas y recorrido

Documentación de NestoAPI para Claude, por temas (el índice está en `CLAUDE.md`). Código interno, muestras, impresoras de etiquetas, inmovilizados, calles del recorrido, avisos de ficha.
Lo nuevo de este tema se apunta aquí, en su sección o en una nueva; en `CLAUDE.md` solo se toca su línea del índice.

### Código de barras interno y recibir escaneando (NestoAPI#762, 30/10/26)
- Todo producto sin código de barras recibe uno **interno**: EAN-13 del rango 29 (`CodigoBarrasInterno`): `290` + referencia a 9
  cifras + control (17404 → 2900000174047) o `299` + contador para referencias no numéricas o con choque. Va en
  `ProductosCodigosBarras` (Origen `Almacen`) y **nunca es el principal** (la ficha `Productos.CodBarras` la manda PrestaShop como GTIN).
  Se da en exclusiva (`sp_getapplock` en `RepositorioCodigosBarras.GuardarInternoEnExclusiva`). En la BD nadie usaba el 29.
- Etiqueta 3×2 EAN-13: `POST api/Almacen/EtiquetasProducto/Imprimir`. Desde NestoAPI#791 es la ÚNICA etiqueta de producto
  (`Formato` se acepta y se ignora; ya no hay Code128 con la referencia). Lleva el EAN-13 de la unidad (Cantidad 1) o, si no
  tiene, el interno, que se le da al imprimir (`CodigoBarras`, `CodigoInterno`, `CodigoAsignado` en la respuesta).
  Medidas en `GeneradorEtiquetasProducto.EAN_*`; prueba con `Scripts/Issue762_EtiquetaPrueba.ps1`.
- **Elegir la impresora; por defecto, la del ALMACÉN (Carlos 25/11/26)**: LA REGLA (pura) `ReglaImpresoraEtiquetas` (`PreparacionAlmacen/ImpresoraEtiquetas.cs`):
  (1) la pedida; (2) la del almacén del trabajo (ALG/REI/ALC): ParametrosUsuario empresa 1 «(defecto)» `ImpresoraEtiquetas.{ALG|REI|ALC}` (leído SIN crear
  filas, `LectorDefecto`) o, sin fila, etiquetas2/etiquetasreina/etiquetasalcobendas; (3) sin almacén u otro, la ImpresoraCodBarras del usuario. Devuelve
  `Origen` «Pedida»/«Almacen»/«Usuario». La pedida llega del cliente y acaba en un OpenPrinter: `MotivoNoValida` exige `\\servidor\cola` (sin más barras,
  «..» ni caracteres raros, ≤ 100) en un servidor CONOCIDO (el de alguna impresora de almacén o del usuario; RDS2016 siempre) → 400 de usted.
  Muestras: `Impresora` opcional en la petición; sin ella, la del `Almacen` pedido (antes, la del usuario: Carlos en ALC imprimía en Algete).
  Producto (`Imprimir`): `Impresora` y `Almacen` opcionales; SIN ninguno, la del usuario como siempre (Nesto y Ariadna no notan nada). Las dos respuestas
  traen `Impresora` + `OrigenImpresora`. `GET api/Almacen/EtiquetasProducto/Impresoras` (permisos de imprimir) → [{Almacen, Nombre, Impresora,
  EsLaDelUsuario}]: las tres de almacén y, si es otra, la del usuario (Almacen null, «La suya»). Inmovilizados delega en la común con su clave
  antigua `ImpresoraEtiquetasInmovilizado.{…}`, que gana sobre la general.
- Las REPO se reciben solo escaneando (`RecepcionDTO.SoloEscaneando`); lo que llega sin etiqueta, unidad a unidad con
  `POST api/Almacen/Recepciones/{tipo}/{documento}/SinEtiqueta` (avisa al origen y a Compras; la unidad la cuenta la app).
  Desde el 28/12/26 el aviso es uno por reposición, al terminar de recibirla: `reposiciones-festivos.md`, «Un aviso por reposición…».
  Ariadna#92: si el producto tiene código de envase (ficha o ProductosCodigosBarras activo, sin contar los internos 29), `NoLleva`
  → 400 «léalo del envase» y `NoSeLee`/`Otro` avisan SOLO a Compras (`IAvisadorSinEtiqueta.AvisarACompras`).
- Limpieza: `GET api/Productos/RepuestosSinCodigoBarras?meses=3` (o `Scripts/Issue762_ProductosRepuestosSinCodigo.sql`).
- **Muestras sin código (NestoAPI#797, 03/11/26)**: las muestras (subgrupo MMP) sin código NO se etiquetan. Toda línea con `SinCodigo`
  (recorrido, packing, Ubicar, Recibir COMP/REPO, y Enviar reposición) lleva `SinCodigoAdmitido` = sin código Y MMP (regla única
  `MuestrasSinCodigo.Admitido`; cada consulta trae `Productos.SubGrupo`): se teclea, sin aviso. `SinEtiqueta` de una línea admitida
  cuenta y no llama a `IAvisadorSinEtiqueta`; `RepuestosSinCodigoBarras` y su script excluyen MMP. Imprimir etiqueta de una muestra sigue valiendo.
- **Muestras: etiqueta en el cajón o la gaveta (NestoAPI#884, Carlos 24/11/26)**: la muestra sin código de fabricante NO se etiqueta
  unidad a unidad: UNA etiqueta por referencia en el cajón del mostrador (REI, ALC) o en la gaveta / el hueco (ALG), con el interno del 29.
  Leerla es la vía cómoda, NO obligatoria: `MuestrasSinCodigo.Admitido` mira la ficha (`CodBarras`, donde el interno nunca va), así que
  la muestra cuyo único código es el interno sigue «admitida» (se teclea sin aviso). Todo en `MuestrasContenedor.cs` (reglas puras
  `ReglasMuestras`, lectura en 3 consultas `RepositorioMuestrasSql`) y `MuestrasController`: (a) `POST api/Productos/Muestras/CodigoInterno?ensayo=true`
  (por defecto ensayo: cuántas y cuáles; de verdad, cada una por `AsignarInterno` → `GuardarInternoEnExclusiva`, idempotente, una que
  falla no para las demás; una fila en Modificaciones Tabla `CodigoInternoMuestras`): muestras activas sin NINGÚN GTIN válido activo
  (ficha o tabla, el interno incluido); Almacén, Compras, Dirección, Informática. (b) `POST api/Almacen/EtiquetasProducto/Muestras?ensayo=true`
  {Almacen (ALG/REI/ALC), Familia (código o nombre), SoloConStock, Productos[]}: la MISMA 3×2 y la misma impresora que la de producto,
  con «MUESTRA · Ref. X» en pequeño y el nombre en grande (sin la palabra «MUESTRA»), EAN-13 a 54 puntos (`CONTENEDOR_*`); el código, el
  de la unidad (`CodigoDeLaUnidad`: fabricante, si no el interno); en ALG una por hueco con existencias (Ubicaciones 0/3/4) por
  `OrdenRecorrido` y detrás las sin hueco; en tiendas por familia y nombre; UN trabajo, 500 como mucho; de verdad, a la que no tiene se le
  da el interno DESPUÉS de mirar la impresora. (d) `GET api/Productos/Muestras/Hoja?almacen=&familia=&soloConStock=&conFotos=true` →
  PDF (QuestPDF, `HojaMuestras.cs`): por familia, 3 por fila, foto de la tienda (`IFotosProductoAlmacen` + descarga en paralelo, la que
  no llega no sale), nombre, referencia y EAN-13 dibujado (`Ean13`, como `Code128`); 404 sin muestras. (b) y (d): los permisos de las
  etiquetas de producto (también Tiendas). (c) `PideCantidad` (aditivo, = MMP, `MuestrasSinCodigo.PideCantidad`): un bip de una muestra
  NO es una unidad, la app pide la cantidad. Va en `ProductoPorCodigoBarrasDTO` (PorCodigoBarras y los 409 de candidatos), `Inventario`
  (GET/POST/PUT, `Inventario.Partial.cs`), líneas de recorrido/picking y salida de reposición, packing, Ubicar, Recibir COMP/REPO, Enviar
  reposición y reposición puntual. No en Productos/Buscar ni en la Ficha de Ariadna. Gemelas: Nesto#650, Ariadna#108.
- **Picking: leer la etiqueta de la muestra, obligatorio por almacén (Carlos 25/11/26)**: interruptor por DATO ParametrosUsuario empresa 1 «(defecto)»
  `Muestras.PickingLecturaObligatoria.{ALG|REI|ALC}` (SOLO «1» = encendido; sin fila, apagado y todo como hoy; nace apagado; `InterruptorLecturaMuestras`,
  singleton, caché 2 min, nunca lanza). Solo en el RECORRIDO de recogida (`GET api/Almacen/Recogidas/{PICK|REPO}/{n}` sin `ligero`, y `GET Picking/{n}`),
  después de completar los códigos: LA REGLA (pura) `ReglaLecturaObligatoriaMuestras.Aplicar` (`LecturaObligatoriaMuestras.cs`): muestra con algún GTIN
  válido activo (ficha o tabla, el interno incluido) → `LecturaObligatoria` = true (aditivo), `SinCodigoAdmitido` = false y, sin código en la ficha,
  `CodigoBarras` = su primer código y `SinCodigo` = false; `PideCantidad` sigue. Sin ningún código, como hoy. Packing, Ubicar, Recibir, Enviar reposición
  de tienda (`api/Reposiciones/...`, otro flujo) e inventario: sin cambios. Escape: `POST api/Almacen/Recogidas/{tipo}/{n}/MuestraSinEtiqueta`
  {Producto, Pasillo, Fila, Columna, Motivo NoLleva|NoSeLee|Otro, Comentario} (no cuenta: la unidad la cuenta la app a mano tras el 200; 400 si no es muestra
  o el almacén no lo exige): campana de Nesto `MuestraSinEtiquetaEnHueco` {producto, hueco, almacen, usuario} a Almacén (y la gente de la tienda si es
  REI/ALC), NUNCA a Compras, una por almacén + producto + hueco y día (en memoria). `GET/PUT api/Almacen/Muestras/LecturaObligatoria` (Almacén, Dirección,
  Informática): [{Almacen, Encendido, MuestrasConCodigo, MuestrasSinCodigo}] (con stock allí); PUT {Almacen, Encendido} con rastro en Modificaciones
  (Tabla ParametrosUsuario), invalida la caché y, al encender, `Aviso` con las que siguen sin código. Ariadna necesita usar `LecturaObligatoria`
  (hoy en el recorrido se puede teclear la referencia de cualquier producto con código) y el endpoint de escape.

### Etiquetas de inmovilizado (Carlos 25/11/26; gemela Nesto)
- Máquinas inmovilizadas tras el inventario (demostración, uso propio): etiqueta 3×2 «INMOVILIZADO · NO ES STOCK», «I/1823» en grande con la
  delegación, la descripción en hasta 3 líneas y un Code128 con el texto EXACTO «I/1823» (56 puntos de alto). La descripción, por LA REGLA
  `ReglaDescripcionEtiquetaInmovilizado` (sin cortar palabras): el número de serie («n/s», «s/n», «nº serie», hasta el final) sale SIEMPRE entero;
  si no cabe, se recorta el nombre con «…» y, después, la referencia. LA REGLA `CodigoInmovilizado` (`Infraestructure/Inmovilizados/`):
  `Componer` («I/» + número sin relleno) y `Leer` («I/1823», «i/1823», espacios; solo cifras; el número a secas NO). Tabla Inmovilizados (EDMX), solo lectura.
- `GET api/Inmovilizados?empresa=1&filtro=&delegacion=&soloVivos=true` (`InmovilizadosController`; cliente de la tienda 403; 500 como mucho, los más nuevos
  primero; filtro en número —«I/1823» = ese exacto— y descripción) → [{Empresa, Numero, Codigo, Descripcion, Grupo, Delegacion, Estado, EstadoDescripcion,
  FechaCreacion}]. `POST api/Inmovilizados/Etiquetas/Imprimir` {Empresa?, Numeros 1..50, Copias 1..10, Impresora?} (Administración, Dirección, Almacén,
  Tiendas, Informática; 404 si no existe ninguno) → {Impresas, Etiquetas [{Numero, Codigo, Descripcion, Delegacion, Impresora, Ok, Motivo}]}; un trabajo
  por impresora por `ImpresoraEtiquetasConAjuste` (EPL/ZPL y ajuste, como la de producto). Impresora: `ReglaImpresoraInmovilizado` = la común `ReglaImpresoraEtiquetas` (la pedida; si no, la
  fila «(defecto)» `ImpresoraEtiquetasInmovilizado.{ALG|REI|ALC}`, después la general `ImpresoraEtiquetas.{…}` —sin crear filas— o etiquetas2/etiquetasreina/etiquetasalcobendas; VAR u otra, la
  ImpresoraCodBarras de quien imprime).
- Leerla donde se busca un producto (`ReglasInmovilizados.Reconocer`, solo lee la BD si tiene el formato; nunca casa con el producto 1823): cuerpo
  `EsInmovilizadoDTO` {Codigo «ES_INMOVILIZADO», Message «I/1823 es un inmovilizado (…): no es stock, no se cuenta ni se prepara.» / «… tiene formato de
  inmovilizado, pero no existe.», Inmovilizado, Productos []}. 409 en GET/POST api/Inventarios (sus clientes ya leen Codigo + Message de un 409); 404 en
  GET api/Productos?codigoBarras= (su 409 es una LISTA: la app de clientes y Ariadna la deserializan) y en la ficha de Ariadna (también
  `Productos/I/{numero}/Ficha`, por la barra escapada). PorCodigoBarras y Productos/Buscar (200 con lista) no cambian: dan la lista vacía.

### Mantenimiento de calles del recorrido (NestoAPI#642, corte 4 de #639, para Nesto#528, 12/11/26)
- `GET api/Almacen/Recorrido?almacen=ALG&empresa=1` → `RecorridoAlmacenDTO`: calles (Orden, Sentido A/D, pasillos con Posicion, Nombre y
  Huecos), `PasillosSinCalle` (con huecos en uso o con nombre) y `Tramos` (pasillo+columna+nivel AMano/Escalera de los huecos en uso, con la
  regla única `OrdenRecorrido`). Sin las tablas de `Scripts/Issue641_RecorridoCalles.sql`: `TablasCreadas` false y el orden de siempre.
- `PUT …/Recorrido?almacen=&empresa=&ensayo=` sustituye TODO el recorrido del almacén en una transacción (`RepositorioRecorridoSql.Guardar`):
  el orden de la lista es el de las calles (Orden 10, 20…), el de cada lista de pasillos su Posicion; `FilaAMano` null = no tocar. Permiso: el
  de Etiquetas de hueco (escribir en api/Almacen: Almacén o Dirección). 400 validación, 403, 503 sin tablas. Sin caché: el lector es Scoped.
- **«Primero la escalera», por almacén (NestoAPI#888, sugerencia 1418 de Santiago; Carlos 23/11/26)**: dato `Almacenes.PrimeroEscalera` (bit NULL,
  junto a FilaAMano, fuera del EDMX; `Scripts/Issue888_RecorridoPrimeroEscalera.sql`; sin él, como hoy). `OrdenRecorrido(pasillos, filaAMano,
  primeroEscalera)`: con 1, dentro de cada columna de una calle primero la escalera y después lo de a mano; y las filas de la escalera pasan a
  ASCENDENTES (1, 2, 3: de arriba abajo, para seguir bajando a lo de a mano, que va como siempre); sin calle, nada cambia. Decisión provisional del
  orden de las filas: confirmarla con Santiago. Llega solo a picking, reposiciones, pendiente de ubicar y huecos alternativos (todos por
  `LectorOrdenRecorridoSql`, `SQL_PRIMERO_ESCALERA`). GET/PUT Recorrido: `PrimeroEscalera` (bool en la vista; en el PUT bool?, null = no tocar;
  true sin la columna → 503 `RecorridoSinColumnaPrimeroEscaleraException`). Activarlo en ALG tras publicar.

### Aviso de ficha desde Ariadna: foto del mozo (NestoAPI#868, 16/11/26)
- `POST api/Almacen/AvisosFicha` admite `FotoMozoBase64` (opcional, JPEG, tope 4 MB; `FotoMozoAvisoFicha.Leer`, 400 si no vale): se sube UNA vez al blob de
  bultos (`avisos-ficha/{producto}-{guid}.jpg`) y su ruta va en `AvisosFichaProducto.FotoMozo` (`Scripts/Issue868_AvisosFichaFotoMozo.sql`; sin la columna o
  sin blob, no se guarda pero la foto va igual en el correo). Correo: «La foto de la tienda que ha visto» (cid foto-ficha) y «Lo que tiene el mozo en la
  mano» (cid foto-mozo). Varios informantes: la última foto (sin foto nueva se queda la guardada; el correo solo lleva la del envío).
- **Tamaño de las fotos en el correo (Carlos 27/11/26)**: Outlook de escritorio ignora `max-width` y pintaba la foto del mozo al tamaño de la cámara.
  El ancho va como ATRIBUTO de la imagen (`AvisadorFichaProducto.ESTILO_FOTO_MOZO`: `width="320"` + `max-width:320px;width:100%;height:auto`;
  `ESTILO_FOTO_TIENDA`: `width="240"` + `max-width:240px;height:auto`, en las dos variantes de la de la tienda), sin `height` para no deformarla.
  La del mozo NO lleva enlace a tamaño completo: el blob `bultos` es privado y solo da enlaces de lectura que caducan
  (`IAlmacenFotosBultos.EnlaceDeLectura`), y no hay endpoint que sirva `avisos-ficha/…`. Es el único correo con fotos hechas con el móvil:
  las de bultos y diferencias de reposición (#906) y las del reparto propio no van en correos (se ven con enlaces que caducan).

### Etiqueta del packing con el packing incompleto: avisar y dejar seguir (NestoAPI#914, Carlos 27/11/26; Ariadna 2.48)
- `POST api/Almacen/Pedidos/{pedido}/Etiqueta` (`PeticionEtiquetaPackingDTO`) lleva dos campos OPCIONALES: `AvisarPackingIncompleto` (bool) y
  `ConfirmarPackingIncompleto` (bool). Ariadna 2.48 manda siempre `AvisarPackingIncompleto: true` y `ConfirmarPackingIncompleto: false` (o `true`
  cuando el mozo confirma). Una Ariadna anterior no manda ninguno (los dos false): imprime como siempre.
- «Packing incompleto» (`ReglaPackingIncompleto.SinLeer`, pura): en TODOS los pedidos de la entrega del packing (la etiqueta es de todas sus
  cajas), por pedido y producto, Σ Cantidad − Σ Metidas − Σ Faltas &gt; 0 con las cuentas del progreso del packing (`LeerPacking`; sin las líneas de
  texto). Sin packing en curso (solo bultos) no se sabe y no se avisa.
- Se mira ANTES de grabar el envío: con `AvisarPackingIncompleto` y sin `ConfirmarPackingIncompleto` → 409 sin grabar ni imprimir, con el sobre de
  los 409 con código (como COBRO_DE_MAS / NO_CARGADA) más `Mensaje` y `Detalles` en la raíz:
  `{"error":{"code":"PACKING_INCOMPLETO","message":"…","details":{…}},"Message":"Faltan 2 productos por leer en la mesa (2 unidades). ¿Imprimir la etiqueta igualmente?","Codigo":"PACKING_INCOMPLETO","Mensaje":"…","Detalles":{"Faltan":2,"Unidades":2,"Productos":[{"Producto":"41262","Nombre":"SYNERGY…","Cantidad":1,"Pedido":926940},…]}}`.
  El mensaje NO enumera los productos (la app los pinta debajo con `Detalles`). Con `ConfirmarPackingIncompleto` (o sin aviso) se imprime.
- Siempre que se graba el envío de la etiqueta con el packing incompleto (confirmado o desde una versión que no avisa) se apunta el evento de
  calidad `EtiquetaConPackingIncompleto` (una vez por envío: los reintentos y reimpresiones, con el envío ya en curso, no vuelven a mirar el
  packing ni lo repiten). Nunca rompe la etiqueta. Ver `docs/claude/calidad-kpi.md`.

### El hueco de cada lectura del recorrido (NestoAPI#914, Carlos 27/11/26: «SÍ, con la próxima versión de Ariadna»; Ariadna 2.48)
- `POST api/Almacen/Escaneos?empresa=1` (cuerpo: lista de `EscaneoAlmacenDTO`): cada lectura puede traer `"Hueco": "001/002/004"` (OPCIONAL; el
  hueco de la parada tal como lo pinta el recorrido, mismo formato que el `Motivo` de las faltas). Lo mandan el picking y las demás salidas que
  pasan por el recorrido (también la reposición de Algete); el packing usa el mismo endpoint y NO lo manda. Las faltas, sus deshacer y las
  correcciones en negativo llevan el hueco donde se dio la falta (la corrección de `POST api/Almacen/Escaneos/Corregir` lo pone desde
  `CorregirEscaneoDTO.Hueco`, también en las de LECTURA).
- Se guarda en `dbo.PreparacionEscaneos.Hueco varchar(20) NULL` (`Scripts/Issue914c_PreparacionEscaneosHueco.sql`, sa, idempotente, sin GRANT:
  el verbo INSERT ya lo tenía la API). Recortado a 20. Solo si la columna existe (COL_LENGTH, mismo patrón que PendienteParada/TotalParada de
  #713: el «sí» se recuerda; el «no», se vuelve a mirar a los 5 minutos) Y la lectura lo trae: sin el script o sin el dato, el INSERT de siempre.
  Antes de añadirla se revisó el repo: todos los INSERT en la tabla llevan lista de columnas y no hay SELECT * sobre ella.
  Las compensaciones de `EscriturasSalida` (el INSERT agrupado que deshace las lecturas de un usuario) no copian el hueco: quedan con Hueco NULL.
- Para qué: el indicador `FaltaQueSiEstaba` del corte 2 de calidad (`docs/claude/calidad-kpi.md`). Límite conocido (Ariadna 2.48): en las salidas
  que no cambian la reserva, si el mozo coge el producto de otro hueco la app no lo sabe y manda el de la parada.

### Lecturas de más con varias PDA (NestoAPI#914, Carlos 30/11/26: «Arreglarlo para que no vuelva a pasar, pero medir por la noche»)
- El problema: dos PDA en la misma recogida (picking o reposición) leen las mismas unidades de una parada y una aún no ha subido lo suyo (cola
  sin red, o la ventana de 1-2 s). En local cada una ve la parada completa; la API guardaba todo y lo resuelto se RECORTABA al montarlo
  (`RepartirLoResuelto`: «lo leído de más no se apunta a ninguna»), y Ariadna también lo recortaba (`Math.Min`). Se cogían unidades de más y nadie
  avisaba (en un picking lo paraba, con suerte, el packing; en una reposición llegaba a la tienda como «sobra»).
- **Al subir** (`POST api/Almacen/Escaneos`, `ServicioPreparacionAlmacen.GuardarMirandoLoDeMas`): las lecturas de la fase del recorrido (Fase
  PICK) de cada recogida PICK o REPO en la que alguna es positiva y no es falta se guardan juntas bajo UN cerrojo por recogida
  (`CerrojoRecogidasSql`: `sp_getapplock` «PreparacionEscaneos:{empresa}:{tipo}:{numero}», dueño la transacción, 5 s; el mismo patrón que los
  bultos del packing). Dentro: se lee el recorrido de su estrategia (`ServicioSalidas.LeerRecorridoSinOrden`: lo esperado de cada parada, la MISMA
  fuente que el GET, y lo leído hasta ahora), se insertan y se calcula (`ReglaLecturaDeMas.Calcular`, pura). NUNCA se rechaza nada (lo cogido
  ya está cogido y es la evidencia). Sin cerrojo en 5 s o si falla la lectura: se guarda como siempre, sin mirar, y ELMAH.
- LA REGLA: lo leído NETO del producto por todos (sin faltas: una falta no es mercancía) por encima de lo esperado (la suma de sus paradas). Cada
  lectura positiva nueva solo «sobra» en lo que pasa: `max(0, antes + c − esperado) − max(0, antes − esperado)`; las negativas del mismo lote
  (deshacer) mueven la cuenta. Un producto que ya no está en la recogida (esperado 0, p. ej. un pedido sacado del picking, #590) no se juzga.
- Respuesta (ADITIVA): `ResultadoEscaneosAlmacenDTO.Excesos` = `[{ IdCliente (el del escaneo que se pasa), TipoOrigen, NumeroOrigen, Producto,
  Descripcion, Unidades (las que sobran de ESA lectura), Hueco (el de la lectura o, si no lo trae, el de la primera parada del producto con hueco,
  «004/002/001»), LoHabiaCogido (quien lo había leído antes, sin dominio y sin el que sube; varios, «Alfredo y Pedro»; null si solo él),
  Cuando (FechaEscaneo) }]`. Sin exceso el campo NO viaja (`NullValueHandling.Ignore`): las Ariadna anteriores no ven nada distinto.
- Idempotente: un reenvío (mismo IdCliente) no se inserta (`NOT EXISTS`) y no genera otro exceso ni otra señal. Límite: si se perdió la respuesta
  del primer envío, el reenvío ya no trae Excesos (el exceso sí está en el GET, `DeMas`, y en la señal de calidad).
- **Que se vea**: `GET api/Almacen/Recogidas/{tipo}/{numero}` (el recorrido y «Terminar» de Ariadna) lleva `DeMas` = `[{Producto, Descripcion,
  Esperado, Leido, Unidades, Lectores[], Hueco}]` y cada `Lineas[].DeMas` (en la ÚLTIMA parada del producto; 0 en las demás). Una lectura negativa
  posterior («Ya las he devuelto», el mismo camino que Deshacer) lo deja a cero.
- **Terminar** (`POST …/Terminar`) NO se bloquea: `ResultadoTerminarSalidaDTO.AvisoDeMas` = «Hay 2 unidades de más de VIALES (41262) leídas por
  dos personas (Andre y Pedro): compruebe que se han devuelto a su hueco.» (una frase por producto; una persona: «leída por Pedro… se ha devuelto»),
  `DeMas` (la misma lista) y el aviso también al final de `Mensaje` (lo ven las Ariadna que no conocen el campo). También en el ensayo.
- Señal de calidad `LecturaDeMas` (`docs/claude/calidad-kpi.md`), una por lectura nueva que se pasa; informativa.
- Salidas que cubre: PICK y REPO (las únicas que pasan por `PreparacionEscaneos` con un «esperado»: el CHECK de TipoOrigen solo admite esas dos).
  NO cubre: el packing (Fase PACK: lo esperado sería por pedido y el aviso distinto, «sáquelas de la caja»; propuesto para otro corte), Enviar
  reposición de las tiendas (lo leído vive en el móvil y se manda al final) ni las recepciones.
- Coste: una recogida con alguna lectura positiva del recorrido en el lote lee su recorrido (las mismas dos consultas que el GET) dentro del
  cerrojo. Sin caché a propósito (un esperado viejo daría excesos falsos).

## Leer un producto que ya no está en la reposición (novedades 1719 y 1720, 18/12/26)
- El caso: reposición 81933 (ALG → Reina). Una PDA dio el 42952 por «No está» (24 → 0, la línea salió de la reposición) y, once minutos después,
  otra PDA con la lista ya cargada leyó 3 unidades. Se guardaba sin avisar, «Terminar» daba 409 hablando de «picking» y «pedido» y desde la PDA
  no había forma de quitar la lectura (se arregló a mano con −3 por `POST api/Almacen/Escaneos`). Decisión de Carlos (18/12): avisar al leer,
  hablar de reposición y dar una salida.
- LA REGLA (`ReglaLecturaFueraDeReposicion`, pura), SOLO en REPO: una lectura positiva de un producto sin nada que sacar en la reposición (sin
  paradas o todas a 0) se GUARDA (como las lecturas de más: lo cogido ya está cogido y es la evidencia; rechazada, la PDA la seguiría contando y
  las unidades viajarían a la tienda fuera del traspaso) y vuelve en `Excesos` de `POST api/Almacen/Escaneos` como un exceso de TODA la lectura,
  con dos campos ADITIVOS que solo viajan en este caso: `FueraDeLaRecogida: true` y `Aviso` = «El producto 42952 ya no está en la reposición
  81933 (se ha dado por «No está» o se ha quitado de ella): estas 3 unidades no salen. Devuélvalas a su hueco 001/002/003 y pulse «Ya las he
  devuelto».» (con la descripción si la parada sigue a 0). Se calcula en `ReglaLecturaDeMas.Calcular` (el mismo cerrojo y la misma lectura del
  recorrido que #914: sin consultas nuevas) y apunta la señal `LecturaDeMas` con `FueraDeLaRecogida` en el detalle.
- En los PICKING no cambia nada (NestoAPI#590: lo de un pedido sacado del picking se aparta para ese pedido; ni aviso ni texto nuevos).
- Terminar: el 409 de una reposición con lecturas de productos que ya no están dice «Ha leído 42952, que ya no está en esta reposición (se ha
  dado por «No está» o se ha quitado de ella). Devuelva esas unidades a su hueco y quite su lectura: pulse «Ya las he devuelto» en el aviso de
  unidades de más o, si no le aparece, avise a la oficina para que la quite.» (`TextosTipoSalida.MotivoProductosQueYaNoEstan`, cada tipo el suyo;
  el del picking, el de siempre). Anular lecturas de una reposición ya terminada dice «de la reposición» en vez de «del pedido».
- La salida para quitarla:
  - Con el aviso en la PDA: «Ya las he devuelto» de Ariadna (sube la misma lectura en negativo; ya existía para #914).
  - Sin aviso (lecturas de antes, o subidas por otra PDA): `POST api/Almacen/Escaneos/Corregir` con `Tipo: "LECTURA"` sobre un producto que ya
    no está en la reposición: en vez de 409 «Esa parada ya no está», se quita (en negativo, con el hueco de la petición) si lo leído neto del
    producto sigue siendo `EsperadoCogidas` y como mucho eso; `Orden` no se mira. Respuesta con `FueraDeLaRecogida: true` (aditivo), `Linea`
    null y `Cogidas` = lo que queda leído. Si ha cambiado (otra PDA), 409 sin tocar nada. En los pickings, como siempre.
  - Para que la PDA lo pueda ofrecer: `GET api/Almacen/Recogidas/REPO/{n}` trae `FueraDeLaRecogida` = `[{Producto, Descripcion, Unidades,
    Lectores, Aviso}]` (ADITIVO; no viaja si no hay ninguno ni en los pickings).
- Ariadna (pendiente, no tocada): (1) enseñar `Aviso` del exceso cuando venga (hoy compone su texto: «Estas 3 unidades de 42952 ya estaban
  cogidas: devuélvalas a su hueco 001/002/003.», que lleva a la acción correcta pero con otro motivo); (2) pintar `FueraDeLaRecogida` del GET con
  un botón «Quitar lo leído» que llame a Corregir con `Tipo LECTURA`, `Unidades = EsperadoCogidas = Unidades` y `EsperadoFaltas 0`.
