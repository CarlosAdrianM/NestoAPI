# Aparatos: registro por producto y número de serie

Documentación de NestoAPI para Claude, por temas (el índice está en `CLAUDE.md`). El registro de cada aparato (la ventana de Alquileres de Nesto)
y su historia por número de serie (NestoAPI#913). Lo nuevo de este tema se apunta aquí, en su sección o en una nueva; en `CLAUDE.md` solo se toca
su línea del índice. (Las etiquetas de inmovilizado están en `almacen-etiquetas.md`.)

### Historia del aparato y descuadres por número de serie (NestoAPI#913 corte 1, Carlos 26/11/26; SOLO LECTURA)
- Por qué: la columna «Descuadre» de la ventana (`prdProductosAlquilerLista`: ExtractoProducto 1+3+5 de todos los almacenes − registros de
  `CabAlquileres` sin cliente ni inmovilizado, de los 36 productos de `ProductosAlquiler`) cuenta UNIDADES, no aparatos: una venta sin apuntar y
  una compra sin registrar se compensan. El corte 1 cruza por número de serie con lo que ya hay, sin tocar nada.
- `AparatosController` (`[Authorize]`; Dirección, Informática, Administración, Almacén y Compras —`IsInRoleSinDominio`—; cliente de la tienda 403):
  - `GET api/Aparatos/Historia?producto=&numeroSerie=` (los dos obligatorios → 400) → `HistoriaAparatoDTO` {Producto, Nombre, NumeroSerie,
    Situacion (EnStock | Vendido | Inmovilizado | Alquilado | DevueltoAlProveedor | SinRastro, como texto), TextoSituacion («Vendido al cliente 22709
    (NOMBRE) el 17/11/2026, pedido 930489.»), Registro (la fila de CabAlquileres más reciente, con sus campos y `SituacionSegunRegistro`),
    OtrosRegistros (números si la serie está repetida), EnTablaNumerosSerie, Movimientos [{Fecha, Tipo Compra | DevolucionProveedor | Venta | Abono |
    Inmovilizado | RegistroAlquiler, Documento, Tercero, NombreTercero, Texto}] por fecha}. 404 de usted si no hay rastro en ningún sitio.
  - `GET api/Aparatos/Descuadres?soloListaAlquileres=false` → `InformeDescuadresAparatosDTO` {SoloListaAlquileres, TotalDescuadres, Descuadres
    [{Producto, Nombre, NumeroSerie, Motivo, TextoMotivo, Motivos, SituacionSegunRegistro, SituacionCalculada, TextoSituacion, Registros}] (solo los que
    NO coinciden; 2.000 como mucho y `Aviso`), Productos [{Producto, Nombre, StockContable [{Almacen, Cantidad}], StockContableTotal,
    EnStockSegunRegistro, EnStockSegunMovimientos, Diferencia (registro − movimientos), DiferenciaStockContable (stock − registro: la columna vieja con
    las empresas 1 y 3)}]}. Alcance: con `soloListaAlquileres`, los de `ProductosAlquiler`; si no, también los de `Productos.NecesitaNumSerie` y los
    que tienen algún registro (la lista controlada debe salir de la marca, no de una tabla aparte).
- LA REGLA (pura) `ReglaSituacionAparato` (`Infraestructure/Aparatos/Aparatos.cs`): la situación se CALCULA de los movimientos, nunca del registro.
  Manda el último por fecha (a igual fecha: compra, devolución al proveedor, venta, abono, inmovilizado; sin fecha, al principio). Compra o abono →
  en stock (vendido y después abonado vuelve al stock; la última venta manda); venta → vendido, o alquilado si el registro tiene cuotas y es del
  mismo cliente; inmovilizado VIVO → inmovilizado (uno anulado sale en la historia pero no decide); compra en negativo → devuelto al proveedor; nada →
  sin rastro (el registro solo no cuenta). Lo que dice el registro (`SegunRegistro`): con inmovilizado, inmovilizado; con cliente, alquilado (cuotas >
  0) o vendido; si no, en stock. Series y productos se comparan recortados de los extremos y sin mayúsculas (`Clave`).
- Motivos (`ReglaDescuadresAparatos.Motivos`, en este orden): SerieRepetidaEnElRegistro · RegistroEnStockPeroVendido · RegistroEnStockPeroInmovilizado
  · InmovilizadoSinEnlazar (hay registro sin inmovilizado y un inmovilizado vivo nombra la serie) · RegistroConClienteSinVenta (ninguna venta con la
  serie) · RegistroConClientePeroDevuelto (la última venta se abonó) · VendidoSinRegistro (sin registro, producto con NecesitaNumSerie y vendido)
  · CompradoSinRegistro (sin registro, producto con NecesitaNumSerie O de `ProductosAlquiler`, alguna compra recibida —LinPedidoCmp Estado ≥ 2: las -99
  no cuentan— y en stock según los movimientos; también si se vendió y después se abonó) · SerieEscritaDeDosFormas (al final, ver abajo).
- **Series escritas de dos formas (corte 1 b, 26/11/26)**: LA REGLA (pura) `ReglaSeriesParecidas.Normalizar` = mayúsculas, sin espacios (también
  interiores), guiones ni puntos, O → 0, I → 1 y sin ceros a la izquierda en CADA tramo de cifras (un tramo solo de ceros se queda en «0»):
  «SHE-RFS009-2511111» = «SHE RFS 9.2511111», «A32046» = «A32O46», «0012345» = «12345»; «A10» ≠ «A1». Solo dentro del MISMO producto y entre
  series distintas (por `Clave`). Cada una sale con el motivo (aunque coincida con su registro), `OtrasFormasDeLaSerie` (las demás, tal cual) y
  `GrupoSerie` (la forma común); en el listado salen JUNTAS, en el sitio de la primera del grupo (lo demás, en el orden de siempre). NUNCA se
  unifican solas: «compruebe cuál es la buena». `OtrasFormasDeLaSerie` (lista vacía) y `GrupoSerie` (null) son aditivos en cada descuadre.
- Movimientos (`ConstructorMovimientosAparato`): ventas = LinPedidoVta Estado ≥ 2, Cantidad ≠ 0 y NumSerie (positiva venta, negativa abono; fecha
  `[Fecha Albarán]`; documento pedido · albarán · factura); compras = LinPedidoCmp Estado ≥ 2, Cantidad ≠ 0 y NumSerie (fecha `FechaAlbarán` o, si no,
  `FechaRecepción`; proveedor `NºProveedor` con el nombre de Proveedores por empresa + número + contacto); inmovilizados = la serie ESCRITA en
  `Inmovilizados.Descripción` (`ReglaDescripcionEtiquetaInmovilizado.SerieEscrita`/`ReferenciaEscrita`, la misma lectura que la etiqueta), fecha
  `FechaCreación`: con «ref.» solo de ese producto; sin ella, si la serie es de UN único producto leído. Todas las empresas en ventas, compras,
  registros e inmovilizados; stock contable = ExtractoProducto de las empresas 1 y 3 por almacén (no se puede saber por serie).
- Lectura (`LectorAparatosSql`, ADO por `SqlQuery`, NOLOCK): una consulta por fuente (productos, registros, ventas, compras, inmovilizados,
  NumerosSerie y, en el informe, stock), todas con el mismo alcance; sin N+1. La historia filtra por producto y `UPPER(LTRIM(RTRIM(serie)))`; los
  inmovilizados, por `LIKE` de la serie (en el informe se leen todos, unos 826).
- Sin hacer (cortes siguientes de la issue): registro vendido que los movimientos contradicen en otro sentido. Los inmovilizados, en el corte 2 (abajo).

### Corte 2: inmovilizados — propuesta de enlace, enlace con ensayo y descuadres (NestoAPI#913 corte 2, Carlos 27/11/26)
- Por qué: hoy Santiago, al crear el inmovilizado de una máquina, tiene que ir a la ventana de Alquileres a teclear el número en el
  registro. El enlace sigue viviendo donde siempre, `CabAlquileres.Inmovilizado` (char(10), FK a `Inmovilizados` por Empresa + Número; lo
  mismo que escribe la ventana con `POST api/Alquileres/Cabeceras/Guardar`), pero ahora lo propone y lo escribe la API.
- `GET api/Aparatos/Inmovilizados/Propuestas` (mismos permisos que el corte 1, SOLO LECTURA) → `PropuestasInmovilizadosDTO` {TotalInmovilizados,
  Enlazados (algún registro los pone), Anulados, SinEnlazarConSerie, SinEnlazarSinSerie (no se proponen: mobiliario, informática…),
  ConCertezaAlta, ColumnasEnInmovilizados, Propuestas [{Empresa, Inmovilizado, Codigo «I/1824», Descripcion, FechaCreacion, SerieLeida,
  ReferenciaLeida, OrigenSerie Texto | Columna, Certeza UnaCoincidenciaExacta | VariasCoincidencias | SoloPorParecido | Ninguna, CertezaAlta,
  TextoCerteza, Candidatos [{Producto, Nombre, NumeroSerie, Exacta, Registros, SituacionCalculada, Aplicable, Motivo}], RegistroPropuesto,
  MotivoNoAplicable}], AparatosSinInmovilizado [{Empresa, Registro, Producto, Nombre, NumeroSerie, InmovilizadoDelRegistro, Motivo FichaNoExiste
  | FichaAnulada | FichaConOtraSerie, Texto, InmovilizadoPropuesto}]}. Solo inmovilizados VIVOS y sin enlazar.
- `POST api/Aparatos/Inmovilizados/Enlazar?ensayo=true` (por defecto ENSAYO: dice qué haría; `ensayo=false` escribe) con
  `{ "TodasLasDeCertezaAlta": true }` (en bloque, solo las de certeza alta) y/o `{ "Pares": [{ "Empresa": "1", "Inmovilizado": "I/1824",
  "Registro": 1242 }] }` (uno a uno; sin `Registro`, el de la propuesta solo si es de certeza alta; con él, el par A MANO aunque solo se
  parezca). 400 sin nada o con más de 500 pares. → `ResultadoEnlaceInmovilizadosDTO` {Ensayo, Enlazados, EscribeColumnasEnInmovilizados,
  Filas [{Empresa, Inmovilizado, Codigo, Registro, Producto, NumeroSerie, Origen CertezaAlta | AMano, Ok, Motivo}]}. Un par no se enlaza si el
  inmovilizado no existe, está anulado o ya está en otro registro, o si el registro no existe, es de otra empresa o ya tiene otro; ni un
  inmovilizado ni un registro dos veces en la misma petición (la primera fila manda).
- Escritura (`EscritorEnlacesInmovilizadoSql`), una transacción por enlace: `UPDATE CabAlquileres SET Inmovilizado, Usuario
  (UsuarioAuditoriaHelper.Resolver), FechaModificación` SOLO si el registro sigue como se leyó (mismo producto y serie, sin inmovilizado) y el
  inmovilizado sigue vivo y en ningún otro registro (si no, la fila sale «ha cambiado mientras tanto»); rastro en `Modificaciones` (Tabla
  «CabAlquileres», Anterior/Nuevo en JSON con el registro, el inmovilizado y el aparato); con el script, también `Inmovilizados.Producto` y
  `.NumeroSerie` si están vacías (por `sp_executesql` tras `COL_LENGTH`: sin las columnas el lote compila igual).
- LA REGLA de la serie escrita (pura, `ReglaSerieInmovilizado.Leer`): primero la de la etiqueta (`SerieEscrita`: «n/s», «s/n», «nº serie», «nº de
  serie», «no. serie», etiqueta separada de la serie); si no, una más amplia: la etiqueta pegada («n/s12345», «S/N:AB-1»), «número de serie»,
  «núm. serie», «num serie». Quita «:», «#», «=», «-» de delante y la puntuación final. Con texto detrás («n/s 12345 (demo)») se prueba la
  entera y su PRIMER TRAMO («12345»). «Serie 5000» a secas NO es serie (puede ser el modelo). La referencia, `ReferenciaEscrita` («ref.44276»).
  Con las columnas del script rellenas, mandan ellas (`DeFicha`). El corte 1 (movimientos de la historia) usa la misma lectura.
- LA REGLA de la propuesta (pura, `ReglaPropuestasInmovilizados`): aparatos conocidos = producto + serie de registros, compras, ventas y
  NumerosSerie (un inmovilizado solo no hace aparato). Exacta = `Clave` igual (con referencia escrita, solo ese producto); si no, parecida: la
  referencia escrita es de otro producto, `ReglaSeriesParecidas.Normalizar` igual, o la descripción está llena (50 caracteres, char(50)) y la
  serie de un aparato empieza igual (cortada). Certeza ALTA = una sola exacta, con un solo registro, de la misma empresa, sin inmovilizado, y
  ningún otro inmovilizado vivo propone el mismo registro. Los números de inmovilizado se comparan sin relleno ni ceros a la izquierda.
- Descuadres nuevos en `GET api/Aparatos/Descuadres` (aditivos; `Inmovilizado` «I/1824» nuevo en cada fila, null si no aplica):
  `InmovilizadoSinFicha` (el registro está «inmovilizado» y la ficha no existe o está anulada) y `InmovilizadoSinAparato` (ficha viva, sin
  enlazar, con serie de ningún aparato; al final del listado, por número; solo con `soloListaAlquileres=false`, porque con la lista no se leen
  los demás productos).
- Script OPCIONAL `Scripts/Issue913b_Inmovilizados_ProductoYNumeroSerie.sql` (sa): `Inmovilizados.Producto char(15)` y `.NumeroSerie
  varchar(30)` NULL + GRANT UPDATE en Inmovilizados (verbo nuevo). Sin él todo funciona leyendo el texto. Antes, comprobar que nada inserta en
  Inmovilizados sin lista de columnas. El EDMX NO se toca (se lee y escribe por SQL).
- El enlace AL CREAR el inmovilizado: hecho el 30/12/26 (abajo). Sin hacer: la pantalla de las propuestas en Nesto, y que el Guardar de la
  ventana no pise un enlace puesto por la API desde una copia vieja (con «Pasar a inmovilizado», la misma ventana actualiza su fila).

## Pasar un producto a inmovilizado eligiendo la serie (#913, 30/12/26)
- Por qué: los inmovilizados 1822 y 1828 tienen la misma serie escrita (40252 n/s 101266); el registro 1716 (serie 99236) apunta al 1822 y el 2042
  (101266) al 1828. Hoy, Nesto viejo llama a `prdPasarProductoAInmovilizado` (el único que inserta en Inmovilizados), se teclean a mano la
  referencia y la serie en la descripción, se cambia a mano el grupo y Santiago pone el número en Alquileres. Con el grupo cambiado DESPUÉS, el
  asiento y la amortización inicial se quedan con la cuenta y el coeficiente del 019. El camino antiguo NO se ha quitado.
- Permiso (Carlos: es contable, no de Almacén): `AparatosController.PuedeCrear` = Administración, Dirección e Informática; 403 a los demás y a los
  clientes de la tienda. `GET api/Aparatos/Inmovilizados/PuedeCrear` (bool).
- `GET …/Inmovilizados/Candidatos?producto=&almacen=`: stock por almacén (empresas 1 + 3, `CantidadEmpresa1` aparte porque el procedimiento da de
  baja en la 1, y huecos; `AlmacenPropuesto` solo si no hay otro con stock: el almacén se ELIGE, no se da por hecho Algete, Carlos 30/12/26) y las series en stock, o sin ningún movimiento, que no están en ningún inmovilizado vivo; con situación, entrada, registro y
  aviso (p. ej. el registro ya dice un cliente, lo normal en un alquiler). `AlmacenEntrada` es donde ENTRÓ; puede haberse movido después.
- `GET …/Inmovilizados/Grupos?meses=`: GruposInmovilizado de la empresa 1 sin los antiguos («* …») ni los que no tienen cuenta, coeficiente o
  cuotas; meses = `NºCuotas`. Propuesta (`ReglaGrupoInmovilizado`): 12 → 021, 24 → 020, si no 019 «Herramientas y útiles», que son **40** cuotas, no
  36 (el único de 36 es el 017, programas informáticos, que no se propone; las 40, comprobadas en extractos reales). También delegaciones y
  centros de coste, con `CentroCostePropuesto` = «CA».
- `POST …/Inmovilizados/Crear?ensayo=true` {Producto, NumeroSerie, Almacen, Meses | Grupo, Delegacion (sin ella, la del almacén), CentroCoste (sin él, CA),
  Pasillo/Fila/Columna, Registro, ConfirmarSerieNoConocida}. El ensayo devuelve descripción, grupo, importe (PrecioMedio), hueco, stock antes y después,
  registro, `Pasos` y `Avisos`. Errores: 400 datos; 404 producto; 409 SERIE_EN_OTRO_INMOVILIZADO (con su número; no confirmable), SERIE_NO_EN_STOCK
  (vendida o devuelta; no confirmable), SERIE_NO_CONOCIDA (confirmable), SIN_STOCK_EN_EL_ALMACEN, HUECO_SIN_ELEGIR, REGISTRO_NO_ENLAZABLE,
  PRODUCTO_SIN_PRECIO_MEDIO; 503 ALTA_INMOVILIZADO_SIN_SCRIPT.
- Al crear (`EscritorAltaInmovilizadoSql`, `TodoONadaAsync` con `sp_getapplock`): vuelve a comprobar todo dentro de la transacción; el procedimiento
  (único call site `ProcedimientoAltaInmovilizado`: baja de una unidad, ficha, amortización inicial y asiento); en la ficha, descripción «{nombre}
  ref.{producto} n/s {serie}» (50 caracteres: se recorta el nombre, nunca la serie), Producto y NumeroSerie; el enlace por
  `EscritorEnlacesInmovilizadoSql.EscribirEnTransaccion`; y rastro en Modificaciones, Tabla «InmovilizadoAlta».
- Script LANZADO en producción el 30/12/26, `Scripts/Issue913c_prdPasarProductoAInmovilizado_GrupoYUsuario.sql` (sa): dos parámetros OPCIONALES en el procedimiento, `@Grupo` y
  `@UsuarioApi`, y GRANT EXECUTE. Hace falta porque el grupo es fijo y porque llama a prdContabilizar sin usuario (con la cuenta de la API,
  «Fecha no permitida»). Sin ellos hace lo mismo que antes (`ElScript_NoCambiaNadaParaNestoViejo` compara las filas de los dos). Con el antiguo, el
  ensayo funciona y crear da 503 sin escribir.
- Pruebas: `AltaInmovilizadoTests` y `AltaInmovilizadoLocalDbTests` (el procedimiento, prdContabilizar y su disparador, de producción; dobles de
  prdExtrProducto y prdInsertarInmovilizadoInicial). SUPUESTO de la prueba: PreContabilidad.[Nº Documento] tiene un valor por defecto en producción.
- Vale para cualquier aparato con número de serie, se alquile o no: el de exposición de una tienda se inmoviliza sin registro ni cliente
  (`Crear_DesdeReina_SinRegistroNiCliente`). El stock no se lleva por serie: los almacenes son los del producto y `AlmacenEntrada` solo orienta.
- Imputación del asiento y del extracto (Carlos 30/12/26): `Scripts/Issue913d_prdPasarProductoAInmovilizado_Imputacion.sql` (sa, SIN LANZAR) añade al
  procedimiento `@DelegacionAsiento`, `@CentroCosteAsiento` y `@Departamento`, opcionales: sin ellos (Nesto viejo) deja lo mismo que hoy
  (`ElScript913d_NoCambiaNadaSinSusParametros` compara las filas enteras). La API mira qué parámetros tiene: con el script, los dos llevan la
  delegación del inmovilizado (la del almacén, si no se cambia), CA y el departamento; sin él, la DelegaciónDefecto
  de quien lo pide y nada más, y el ensayo lo avisa (`ImputaElAsiento`). El departamento es SIEMPRE el del
  centro de coste elegido (`CentrosCoste.Departamento`; CA = ADM), aunque no exista en esa delegación (REI no tiene ADM y ya hay apuntes REI/ADM/CA): «vacío no
  debe ir» (Carlos 30/12/26). El indicado en el POST (`Departamento`) se respeta, con aviso si no existe en la delegación. Centro que no existe, anulado, o sin
  departamento en su ficha y sin indicarlo: 400. Grupos devuelve `DepartamentoPropuesto` y el `Departamento` de cada centro. La ficha no tiene departamento. SUPUESTO: prdExtrProducto lleva centro y departamento al extracto (en
  la prueba es un doble). Nesto no manda aún el departamento: va el del centro.
- Consultas SIN MEDIR: las de `LectorAltaInmovilizadoSql` (en la medición nocturna, «ar»).
- Nesto: pestaña «Pasar a inmovilizado» de la ventana de Alquileres, solo si PuedeCrear; delegación y centro de coste propuestos y cambiables.

## Descuadres a la vista en la ventana de Alquileres (#913, 30/12/26)
- `GET api/Aparatos/Avisos?producto=` o `?cliente=` (permisos del corte 1; 400 sin ninguno): [{Empresa, Registro, Avisos [{Motivo, Texto}]}], solo los
  registros con alguno. UNA lectura con el alcance del producto o de los productos del cliente (con todos sus registros, para comparar), sin
  consultas por fila (`ReglaAvisosAparatos`, `IndiceSeriesInmovilizado`). SIN MEDIR el alcance por cliente (`ALCANCE_CLIENTE`; en la medición nocturna, «as» y «at»).
- Motivos nuevos: `SerieRepetidaEnInmovilizado` (otra ficha viva de la empresa y del mismo producto nombra la serie, por columna o por texto),
  `SerieNoCoincideConInmovilizado` (la ficha del registro es de otra serie; manda la columna) e `InmovilizadoSinSerie` (ficha enlazada sin Producto o
  NumeroSerie). Los dos primeros salen también en `Descuadres`; el tercero NO (serían casi todas las fichas antiguas), solo en la ventana. Más los del
  corte 1 de ese aparato. 1822/1828: los dos registros «repetida» y el 1716, además, «no coincide».
- Invariante nocturna `inmovilizado-serie-repetida` (plataforma-avisos.md).
- Nesto: columna «Aviso», fila en color suave, tooltip con los textos y botón «N registros con aviso» que filtra. El filtro solo esconde filas: se
  guarda siempre la relación entera.
