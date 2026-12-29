# Remesas de proveedores (confirming)

Épica NestoAPI#919. Este fichero nace como el estudio de SOLO LECTURA de la issue #920 (29/12/26): cómo las hace hoy Nesto viejo, qué hace
ya NestoAPI con ellas y cómo conviene traerlas. **No hay nada construido.** El repo es público: ni cifras reales ni nombres de proveedores.

Cómo leerlo:
- **[LEÍDO]**: está en el código (procedimientos sacados de producción el 29/12/26, NestoAPI o Nesto).
- **[DEDUCIDO]**: se sigue de lo leído, pero no se ha comprobado con datos ni ejecutando nada.
- **[NO SE SABE]**: depende de la ventana de Nesto viejo (sin código disponible) o de procedimientos que no se han leído:
  `prdContabilizar`, `prdFechaEsVálida` y `prdDeshacerAsientoAutomatico`.

## Lo más importante, en corto
1. **La remesa no adelanta ningún pago.** Cada efecto se contabiliza y se manda al banco con SU vencimiento (`FechaVto`), sea cual sea el
   día en que se hace la remesa. Meter una factura pequeña en «esta» remesa no la paga antes de 60 días: la regla de #922 necesita cambiar
   la fecha del efecto, no solo proponerlo dentro.
2. **Los abonos se compensan por fecha, y pueden retrasar pagos.** Un grupo de efectos con un abono se paga entero en la fecha del efecto que
   deja la suma en positivo. Lo que no llega a compensarse se quita de la remesa **sin avisar**, y puede llevarse por delante facturas.
3. **`prdRemesaConfirming` no sirve tal cual desde la API**: llama a `prdContabilizar` y a `prdFechaEsVálida` sin usuario, recibe las
   condiciones como texto SQL, no valida nada y no protege de la doble pulsación.
4. **Se contabiliza sin comprobar si el fichero del banco se va a poder generar** (falta de cuenta o de correo de confirming). Se descubre
   después, con la remesa ya hecha.
5. **El fichero lo genera NestoAPI, no Nesto**, con un GET sin `[Authorize]`.

## 1. Cómo se crea: `prdRemesaConfirming` [LEÍDO]

`prdRemesaConfirming @Empresa char(3), @NumOrden char(5000), @Banco char(3)` → devuelve el número de remesa, o −1 / −7 si falla.

`@NumOrden` no es un número: es un trozo de `WHERE` ya montado por la ventana, del tipo `(nºorden=1 or nºorden=2 or …)`.

### Paso a paso
1. **Lee los efectos** con `insert into #Confirming … select … from extractoproveedor where <@NumOrden>`: nº de orden, proveedor, contacto,
   pendiente, vencimiento, delegación, forma de venta, documento, documento del proveedor, forma de pago y efecto. `FechaVtoConfirming` nace
   igual a `FechaVto`. Cada fila recibe un `Asiento` provisional distinto (IDENTITY).
2. **Sube la fecha de los abonos**: de la fecha más lejana a la más cercana, cada importe positivo pone su vencimiento a los negativos del
   mismo proveedor y contacto que venzan antes o el mismo día. Resultado: el abono queda en el primer vencimiento positivo posterior o igual.
3. **Compensa** (David Sánchez, 27/03/06), solo en proveedor + contacto con algún negativo: ordena por fecha e importe y va sumando. Cuando
   la suma llega a ≥ 0, pone a TODOS los recorridos la fecha de ese efecto y vuelve a empezar desde 0.
4. **Descarta lo que no compensa**: si al terminar la suma es negativa, borra de la remesa todos los recorridos desde la última puesta a cero.
   Después, por seguridad, borra cualquier grupo proveedor + contacto + fecha con suma negativa.
5. **Busca la contrapartida**: `Bancos.[Cuenta Contable]` de `@Empresa` y `@Banco`.
6. **Abre la transacción** y numera: lee `ContadoresGlobales.Remesa`, suma 1 y lo escribe. Es OTRO contador que el de las remesas de clientes
   (`Remesas`).
7. **Escribe en `PreContabilidad`**, diario `_CNF`, una línea por efecto (tabla de abajo).
8. **Comprueba fechas** solo si `Empresas.FormaPagoPagaré` no es NULL: `prdFechaEsVálida @Empresa, fecha, 7` (7 = pagaré) con el vencimiento
   mínimo y el máximo del diario `_CNF`. Si no valen: «Fecha no permitida en la remesa» y −7.
9. **Contabiliza**: `prdContabilizar @Empresa, '_cnf'`. Menos que 0 = error y se deshace todo.
10. **Graba la cabecera** `CabRemesaPagos` (empresa, número, suma del pendiente, fecha de hoy sin hora, banco) y confirma.

### La línea de `PreContabilidad` de cada efecto
| Columna | Valor |
|---|---|
| TipoApunte / TipoCuenta | 3 (pago) / 3 (proveedor) |
| Nº Cuenta, Contacto | el proveedor y su contacto |
| Debe / Haber | el pendiente al Debe si es positivo; al Haber, con el signo cambiado, si es un abono |
| Contrapartida | la cuenta contable del banco |
| Fecha y FechaVto | las dos, `FechaVtoConfirming` (el vencimiento, NO el día de la remesa) |
| Concepto | `Pago confirming Remesa N` |
| Liquidado | el nº de orden del efecto que se paga |
| Nº Remesa | la remesa |
| Asiento | uno distinto por efecto; Asiento Automático = 1 |
| Documento, documento del proveedor, efecto, delegación, forma de venta y forma de pago | los del efecto |

### Asientos y cuentas
- **[DEDUCIDO]** Un asiento por efecto: **Debe**, la cuenta de cartera del grupo del proveedor (`GruposProveedor.CtaCartera`, que es la que
  `prdLiquidarProv` usa para los tipos 2 y 3); **Haber**, la cuenta del banco. No interviene ninguna cuenta de deuda por confirming salvo que
  la propia ficha del banco apunte a una.
- **[DEDUCIDO]** Van con fecha futura: el banco baja en contabilidad el día del vencimiento, que es cuando el banco cargará.
- La financiación o el aplazamiento posteriores se contabilizan aparte en Nesto, al cuadrar el banco: ver el apartado 5.

### Por qué estados pasa un efecto
No hay un campo «remesado» en el efecto [LEÍDO]. Lo que cambia es:

| Momento | Efecto (TipoApunte 2) | Pago (TipoApunte 3) |
|---|---|---|
| Antes | `ImportePdte` ≠ 0, `Remesa` vacía | no existe |
| Remesa creada [DEDUCIDO] | `ImportePdte` = 0 | nace con `Remesa` = N, importe de signo contrario y `Fecha` = vencimiento |
| Remesa deshecha [DEDUCIDO] | recupera su pendiente | desaparece |

- `prdLiquidarProv` tiene **comentada** la copia de la remesa al efecto: a diferencia de clientes, **el nº de remesa solo queda en el pago**.
  Para saber en qué remesa se pagó un efecto hay que pasar por `LiquidacionesProveedores`.
- `ExtractoProveedor.Estado` es otra cosa: si `EstadosExtracto.BloquearLiquidación` = 1, no se puede liquidar. `prdRemesaConfirming` no lo mira.

## 2. Los otros procedimientos [LEÍDO]

### `prdLiquidarProv @Empresa, @Origen, @Destino`
Liquida dos apuntes del mismo proveedor y de signo contrario. Lo llama `prdContabilizar` por el `Liquidado` de la línea [DEDUCIDO: es lo que
hace en clientes con `prdLiquidar`].
1. Exige mismo proveedor, signos distintos y que ningún estado bloquee la liquidación.
2. El menor queda a 0 y el mayor, con la diferencia: admite liquidación parcial.
3. Cuenta de cada apunte: tipos 2 y 3 → `CtaCartera`; tipos 0 y 1 → `CtaCompras`; cualquier otro, error.
4. Si las dos cuentas son distintas, asiento de dos líneas en el diario `_LIQ` («Liquidación Prov.…») con la fecha mayor de los dos apuntes.
   En una remesa de efectos (2) contra pagos (3) la cuenta es la misma y no hay asiento `_LIQ`.
5. Dos filas en `LiquidacionesProveedores`: (origen, destino, x) y (destino, origen, −x), con el asiento si lo hubo.

Ojo: varios errores («Importes con mismo signo o importe 0», «Estado bloqueado») salen con severidad 1, o sea, **no llegan a quien llama**;
solo se nota en el −1 que devuelve. **[NO SE SABE]** si `prdContabilizar` mira ese −1.

### `prdDesliquidarProv @Empresa, @NumOrden`
Busca UNA liquidación del apunte (primero como `Nº Orden`; si no, como `Nº Orden Liq`), devuelve los importes pendientes a los dos, borra sus
dos filas y borra de `Contabilidad` el asiento de la liquidación.
- Si el apunte tiene varias liquidaciones, coge una cualquiera. No impide desliquidar efectos remesados (está comentado).
- El camino de error hace `rollback commit`, como `prdDesliquidar` (ver «Desliquidar» en `facturacion-contabilidad.md`): da un segundo error.
- Los procedimientos de remesas leídos no lo llaman directamente. **[NO SE SABE]** si lo hace `prdDeshacerAsientoAutomatico`.

### `prdDeshacerRemesaConfirming @Empresa, @Remesa`
1. Para cada apunte de `ExtractoProveedor` con esa remesa, `prdDeshacerAsientoAutomatico @empresa, asiento, '_CNF'`.
2. **Borra TODO el diario `_CNF`** de la empresa en `PreContabilidad`, sea de esa remesa o no.
3. Borra la cabecera de `CabRemesaPagos`. Devuelve 1, o −1 si algo falla.

No devuelve el contador (el número se pierde), no deja rastro, no comprueba si el fichero ya se mandó al banco ni si el apunte del banco ya
está punteado, y tiene un `select *` de depuración dentro del bucle que devuelve conjuntos de resultados de más.

### `prdInformeRemesaConfirming @Empresa, @Remesa`
Listado de solo lectura: cabecera, banco con su cuenta, y por cada apunte de la remesa documento, proveedor, contacto, nombre, vencimiento e
importe (con el signo cambiado, así que un pago sale en positivo y un abono en negativo). Ordenado por proveedor, contacto, vencimiento y
factura.

## 3. Tablas y columnas

| Tabla | Para qué | En el EDMX |
|---|---|---|
| `ExtractoProveedor` | efectos (tipo 2), facturas (1) y pagos (3); `ImportePdte`, `FechaVto`, `Remesa`, `Estado`, `FechaProveedor` | sí |
| `LiquidacionesProveedores` | qué pago liquida qué efecto (dos filas por liquidación) | no |
| `CabRemesaPagos` | cabecera: empresa, número, fecha, importe neto, banco, usuario | sí (`CabRemesaPago`) |
| `ContadoresGlobales.Remesa` | numeración de las remesas de pago | sí |
| `PreContabilidad` / `Contabilidad` | diario `_CNF` (y `_LIQ` si hay cambio de cuenta) | sí |
| `Bancos` | `Cuenta Contable` y `CodigoConfirming` (nº de contrato) | sí |
| `Empresas.FormaPagoPagaré` | si es NULL, no se comprueban las fechas | sí |
| `GruposProveedor` | `CtaCompras` y `CtaCartera` | no |
| `EstadosExtracto` | `BloquearLiquidación` | no |
| `CCCProveedores`, `PersonasContactoProveedor` (cargo 15) | cuenta y correo que lleva el fichero | sí |
| `DatosConfirming`, `FormaPagoConfirming` | datos de confirming por proveedor (tipo de documento, forma de pago, envío, idioma, país) | solo la primera |

`DatosConfirming` y `FormaPagoConfirming` **no las usa** ninguno de los cinco procedimientos ni el generador del fichero de NestoAPI. Pueden ser
restos del fichero antiguo de Nesto viejo [DEDUCIDO].

## 4. Qué hacen ya Nesto y NestoAPI [LEÍDO]

**Nesto**: menú Administración › Pagos › «Remesa de pagos» (`Modulos/CarteraPagos`). Una casilla «Remesa», otra «Nº Orden» y un botón «Crear
Fichero de la Remesa». No lee la base de datos: llama a la API, y deja la ruta del fichero en el portapapeles para pegarlo.
- Con remesa: `GET api/CabRemesasPago?remesaId=`. Con nº de orden: `GET api/CabRemesasPago?extractoId=&numeroBanco=`; el banco es el 5, fijo en
  el ViewModel, sin casilla en la vista.
- **[DEDUCIDO]** Los 404 de la API llevan un texto suelto y Nesto lo convierte a `JObject`: es probable que el usuario vea un error de
  conversión en vez de «No existe la remesa…».

**NestoAPI**: `CabRemesasPagoController`. Lee la cabecera, el banco y los apuntes con esa `Remesa` (o sea, los pagos), y escribe un fichero de
texto de 72 caracteres por línea (código de operación 56, entidad destino 2100, el nº de contrato de `Bancos.CodigoConfirming`) en
`\\RDS2016\Unidad_F\Banco\Confirming\E{empresa}R{remesa}.txt`. Devuelve la ruta.
- Cabecera: 4 registros con los datos de la empresa y la fecha de la remesa.
- **Un bloque por apunte**, sin sumar por proveedor: importe y cuenta (010), nombre, domicilio, plaza, factura (016: transferencia, fecha de la
  factura, su número y el vencimiento) y correo (019). Con IBAN de no residente, además 043, 044, 015 y 018.
- Totales: suma de importes, nº de órdenes y nº de líneas.
- El vencimiento del fichero es `Fecha` del pago, que es la `FechaVtoConfirming` de la remesa: el fichero y el asiento van a la misma fecha.
- **Valida**, y si falla lanza una excepción (500): proveedor sin CCC, sin persona de contacto de confirming (cargo 15) o sin correo.

**Lo que no está bien o conviene saber del fichero:**
- El GET **no lleva `[Authorize]`** y escribe un fichero: cualquiera en la red puede lanzarlo.
- **Abono dentro de la remesa** [DEDUCIDO]: su apunte tiene importe positivo y el fichero escribe el importe en negativo relleno con ceros por
  delante (`000000-12345`). El total sí resta. No se sabe si el banco lo acepta o si se corrige a mano.
- Más de una persona con cargo 15 en el proveedor: error (`Single`). `CIF/NIF` vacío en el efecto: error sin explicación.
- El correo se corta a 36 caracteres sin avisar; el número de factura se queda en 15 y pierde guiones y barras.
- Busca la remesa y los apuntes solo por número, sin empresa. Si la misma remesa tuviera cabecera en dos empresas, fallaría.
- El fichero de un movimiento suelto espera el nº de orden del PAGO (tipo 3); con el del efecto saldrían el importe negativo y, como
  vencimiento, la fecha de la factura [DEDUCIDO].

## 5. Lo que hay alrededor
- **Cuadre de banco (Nesto, Cajas)** [LEÍDO]: `ReglaInteresesAplazamientoConfirming` contabiliza en la 62600003 los intereses de un aplazamiento
  (apunte con documento `APLAZO_CNF`, que se crea a mano o en otro sitio) y `ReglaFinanciacionLineaRiesgo` lleva la financiación a la 52000014.
  El cash flow (`Scripts/CashFlow_Consulta.sql`) llama «Confirming y línea de riesgo» a 52000013, 52000014 y 52100017.
- **Plazo de pago (#923, `compras.md`)** [LEÍDO]: el indicador toma como fecha de pago la `Fecha` del apunte de tipo 3. Como la remesa la pone
  en el vencimiento, **hoy ya se cuenta el vencimiento del confirming, no el día en que se hace la remesa**. Falta decidir si es lo correcto,
  pero el dato es ese. Si un abono retrasa la fecha del grupo, el indicador también lo ve.
- **Efectos «pagados» antes de tiempo** [DEDUCIDO]: al hacer la remesa el pendiente queda a 0 aunque el banco pague semanas después. Quien
  mire solo `ImportePdte` cree que ya está pagado.

## 6. Diferencias con las remesas de clientes

| | Clientes (NestoAPI, `CrearRemesaService`) | Proveedores (Nesto viejo) |
|---|---|---|
| Entrada | lista de nº de orden, revalidada en el servidor | trozo de SQL de la ventana |
| Contador / cabecera / diario | `Remesas` / `Remesas` / `_REMESA` | `Remesa` / `CabRemesaPagos` / `_CNF` |
| Fecha del apunte | hoy o el vencimiento, según el modo, con día de valor | siempre el vencimiento (o el del grupo compensado) |
| Banco | una línea de banco por fecha de cargo | contrapartida en cada línea: un apunte de banco por efecto |
| Negativos | puerta de aviso: liquidar antes o aceptar | se compensan solos cambiando fechas; lo que no compensa, fuera |
| Nº de remesa en el efecto | sí, lo propaga `prdLiquidar` | no, solo en el pago |
| Cuenta bancaria y estado bloqueado | se comprueban antes de crear | no se comprueban |
| Doble pulsación | semáforo + revalidación | nada |
| Usuario | el del token hasta `prdContabilizar` | el de la conexión |

**Se reutiliza:**
- `ContabilidadService.CrearLineasYContabilizarDiario(lineas, db)`: el único punto de `prdContabilizar`, con el usuario y dentro de la
  transacción de quien llama. Ya admite líneas de proveedor (sus validaciones de liquidación son solo para clientes, así que las de proveedor
  hay que hacerlas en la regla nueva).
- El esquema de `CrearRemesaUnaVez` (revalidar, contador con `UPDATE … OUTPUT`, cabecera, líneas, contabilizar) y el reintento por deadlock,
  mejor sobre `UnidadDeTrabajo.TodoONadaAsync` con postcondición.
- `ProximaFechaCargo` y `GestorFestivos` si se quieren ajustar vencimientos a laborable; `MotivoRetencionIban` como modelo de «motivo por el
  que un efecto no puede entrar»; el PDF de remesa (`GeneradorPdfRemesa`) como modelo para el informe.

**No se comparte**: el selector (otra tabla, otras reglas), la compensación de abonos, el fichero y el modelo de impagados.

## 7. Casos raros

| Caso | ¿Está en el código? |
|---|---|
| Efectos fraccionados | Sí: cada efecto es una fila con su `Efecto` y su vencimiento, y se paga su `ImportePdte` (una liquidación parcial previa se respeta). Nada obliga a llevar juntos los de una factura. |
| Abonos que compensan | Sí, por proveedor **y contacto**. El abono no se liquida contra la factura: se «paga» al Haber, y los dos van a la misma fecha. Un abono de otro contacto no compensa. |
| Compensación que retrasa | Sí: las facturas recorridas antes de que la suma sea positiva se van a la fecha de la última. |
| Abono mayor que las facturas | Sí: fuera él y las facturas recorridas con él desde la última puesta a cero, sin aviso. |
| Suma exactamente cero | Sí: entra. El banco recibiría órdenes que suman 0 [DEDUCIDO]. |
| Formas de pago distintas | El procedimiento copia la forma de pago, pero no filtra. Si hay filtro, está en la ventana [NO SE SABE]. |
| Proveedores sin confirming | El procedimiento no lo mira. Lo frena el fichero (sin CCC o sin cargo 15), ya con la remesa contabilizada. |
| Fechas de valor, fines de semana y festivos | No se ajustan. Un vencimiento en domingo se manda en domingo. |
| Vencidos | No hay suelo: se contabilizan y se mandan con su fecha pasada, si `prdFechaEsVálida` lo permite. |
| Importe mínimo | No existe en ningún sitio leído. |
| Estado que bloquea la liquidación | No se mira antes; `prdLiquidarProv` se niega en voz baja. |
| Efecto ya pagado | No se comprueba. Con pendiente 0 no genera línea, pero quedaría una cabecera con importe 0 [DEDUCIDO]. |
| Efectos de otra empresa | La lectura no filtra por empresa, y solo se contabiliza `@Empresa`: las líneas de la otra se quedarían en `_CNF` [DEDUCIDO]. |
| No residentes | Solo en el fichero (IBAN y SWIFT). |

## 8. Riesgos

De lo que hay hoy (interesan aunque no se migre):
- **Remesa larga** [DEDUCIDO]: el texto del `INSERT` y la condición comparten 5.000 caracteres; quedan unos 4.670 para la condición, unos 250
  efectos de seis cifras. Si se pasa, el SQL sale cortado, falla y **el procedimiento sigue** (no comprueba el error), con número gastado y sin
  cabecera. Si la ventana no pone paréntesis, podría cortarse un número y colarse otro efecto.
- **Restos en el diario `_CNF`**: crear contabiliza todo lo que haya en el diario de esa empresa, y deshacer lo borra todo.
- **Dos a la vez**: el contador se lee y se escribe en dos pasos, y los efectos se leen fuera de la transacción. Dos personas pueden coger el
  mismo número o el mismo efecto [DEDUCIDO].
- `@Contacto` está declarado `char(2)` y la columna es `char(3)`: con un contacto de tres cifras no compensaría.

De migrarlo:
- **Usuario**: desde la API la conexión es la cuenta de máquina. Sin `@Usuario`, `prdContabilizar` la usa y da «Fecha no permitida», lo mismo
  que pasó con `prdContabilizarImpagadosSepa` (`Scripts/Impagados_prdContabilizarImpagadosSepa_usuario.sql`).
- **Transacciones**: el procedimiento hace `rollback` por su cuenta, lo que rompería la transacción de la API que lo envolviera. Tampoco hay
  forma de pedirle un ensayo.
- **Convivencia**: mientras Nesto viejo siga, los dos deben usar el mismo contador, diario y cabecera para que informe, fichero y «deshacer»
  valgan para las remesas de ambos.
- **Paridad**: es dinero. La compensación debe dar lo mismo, efecto a efecto, que las remesas reales antes de dejar crear ninguna.

## 9. Propuesta de cortes

**Recomendación**: no llamar a `prdRemesaConfirming`, sino montar las mismas líneas en C# y contabilizarlas por `prdContabilizar`, como en
clientes. #921 pide «los mismos procedimientos»: el que contabiliza sí es el mismo; el que se sustituye solo prepara las líneas. La
alternativa (añadirle `@Usuario` y seguir usándolo) es más corta, pero deja sin ensayo, sin validaciones y con el SQL montado a mano.

| Corte | Qué | Riesgo | Necesita |
|---|---|---|---|
| 0 | Arreglos del fichero: `[Authorize]`, 400 de usted en vez de 500, empresa en las búsquedas | Bajo | nada (los clientes ya mandan token; comprobarlo) |
| 1 | Este estudio, más las respuestas y las consultas de abajo | Ninguno | preguntas 1 a 4 |
| 2a | `ReglaCompensacionConfirming` (pura) y `GET` de candidatos con sus motivos: sin CCC, sin correo, estado bloqueado, abono que no compensa, fecha que cambia | Bajo, solo lee | filtros de la ventana |
| 2b | Ensayo de la remesa y **paridad**: recalcular remesas pasadas y comparar fechas e importes con lo contabilizado | Bajo, solo lee | acceso a datos |
| 2c | Crear de verdad: todo o nada, mismo contador, `_CNF` y cabecera; 409 si un efecto ya no está pendiente; interruptor apagado | **Alto** | paridad limpia y OK de Carlos |
| 3 | Ventana en Nesto (Nesto#659) calcada de la vieja, con vista previa, informe y botón del fichero | Medio | captura y pasos |
| 4 | Regla del plazo (#922), **cambiando la fecha** del efecto en la remesa | Medio: mueve tesorería | preguntas 9 a 11 |
| 5 | Deshacer una remesa por la API, solo lo suyo y con rastro | **Alto** | saber cuándo se usa |
| 6 | Capar Nesto viejo | Medio | varias semanas rodado |

Hasta el corte 5 se puede seguir deshaciendo con Nesto viejo, si se respetan diario y cabecera [DEDUCIDO: falta leer
`prdDeshacerAsientoAutomatico`].

## 10. Preguntas para Carlos (o para quien hace las remesas)

La ventana de Nesto viejo:
1. ¿Una captura de la ventana y los pasos, en orden, desde que se abre hasta que el fichero está en el banco?
2. ¿Qué efectos enseña al abrirla? ¿Filtra por forma de pago, fecha de vencimiento, proveedor o banco? ¿Salen marcados o los marca la persona?
3. ¿Enseña ahí los abonos, y avisa de los que se quedan fuera o de las fechas que cambian? ¿O se descubre después?
4. ¿Qué botones hay (crear, deshacer, informe, otros)? ¿El informe se imprime o se guarda?

El uso:
5. ¿Cada cuánto se hace una remesa, para qué vencimientos y con qué banco? ¿Todas son de confirming, o también transferencias normales?
6. ¿Qué pasa con los abonos en el fichero: el banco los admite en negativo, se quitan a mano o no se meten nunca?
7. ¿Con qué frecuencia se deshace una remesa y por qué? ¿Alguna vez con el fichero ya mandado?
8. ¿Para qué se usa el fichero de un movimiento suelto («Nº Orden») y siempre con el banco 5?

Decisiones:
9. Para la regla de los 60 días: ¿la remesa puede adelantar la fecha de pago de un efecto por debajo de lo pactado, o se arregla en el
   vencimiento al registrar la factura? Con lo que hay hoy, meterlo en la remesa no lo paga antes.
10. Cuando un abono retrasa una factura por encima de 60 días, ¿se sigue compensando igual o se paga la factura y el abono espera?
11. ¿Vale como fecha de pago el vencimiento del confirming, que es lo que ya cuenta el indicador?
12. Vencimientos en fin de semana o festivo: ¿se dejan, o se pasan al laborable anterior o al siguiente?
13. ¿Quién puede crear y quién deshacer? Propuesta: Administración, Dirección e Informática.
14. ¿De acuerdo con montar las líneas en C# en vez de seguir llamando a `prdRemesaConfirming`?

## 11. Consultas de solo lectura para confirmar (SIN LANZAR)

Cortas y con NOLOCK. Las que recorren `ExtractoProveedor` por `Remesa` pueden no tener índice: mejor fuera de horario. `@desde` limita a las
remesas recientes.

```sql
-- 1. Los tres procedimientos que faltan por leer
SELECT OBJECT_NAME(m.object_id) AS Nombre, m.definition
FROM sys.sql_modules m WITH (NOLOCK)
WHERE OBJECT_NAME(m.object_id) IN ('prdContabilizar', 'prdFechaEsVálida', 'prdDeshacerAsientoAutomatico');

-- 2. Quién más usa los procedimientos y tablas de confirming
SELECT OBJECT_NAME(m.object_id) AS Nombre
FROM sys.sql_modules m WITH (NOLOCK)
WHERE m.definition LIKE '%RemesaConfirming%' OR m.definition LIKE '%CabRemesaPagos%'
   OR m.definition LIKE '%DatosConfirming%' OR m.definition LIKE '%LiquidarProv%';

-- 3. El asiento de verdad: cuentas, diario y fechas de la última remesa
DECLARE @remesa int = (SELECT MAX(Numero) FROM CabRemesaPagos WITH (NOLOCK) WHERE Empresa = '1');
SELECT TOP 40 c.Asiento, c.Diario, c.[Nº Cuenta], c.Debe, c.Haber, c.Fecha, c.Concepto, c.Usuario
FROM Contabilidad c WITH (NOLOCK)
WHERE c.Empresa = '1' AND c.Asiento IN (SELECT e.Asiento FROM ExtractoProveedor e WITH (NOLOCK)
                                        WHERE e.Empresa = '1' AND e.Remesa = @remesa)
ORDER BY c.Asiento, c.[Nº Orden];

-- 4. Qué apuntes llevan nº de remesa (se espera solo TipoApunte 3) y cuántos son abonos (importe positivo)
DECLARE @desde datetime = DATEADD(MONTH, -12, GETDATE());
SELECT e.TipoApunte, SUM(CASE WHEN e.Importe > 0 THEN 1 ELSE 0 END) AS Abonos, COUNT(*) AS Apuntes
FROM CabRemesaPagos r WITH (NOLOCK)
INNER JOIN ExtractoProveedor e WITH (NOLOCK) ON e.Empresa = r.Empresa AND e.Remesa = r.Numero
WHERE r.Fecha >= @desde
GROUP BY e.TipoApunte;

-- 5. Con qué bancos, quién y cuántas al mes
DECLARE @desde datetime = DATEADD(MONTH, -12, GETDATE());
SELECT r.Empresa, r.Banco, b.[Cuenta Contable], b.CodigoConfirming, r.Usuario,
       CONVERT(char(7), r.Fecha, 120) AS Mes, COUNT(*) AS Remesas
FROM CabRemesaPagos r WITH (NOLOCK)
LEFT JOIN Bancos b WITH (NOLOCK) ON b.Empresa = r.Empresa AND b.[Número] = r.Banco
WHERE r.Fecha >= @desde
GROUP BY r.Empresa, r.Banco, b.[Cuenta Contable], b.CodigoConfirming, r.Usuario, CONVERT(char(7), r.Fecha, 120)
ORDER BY Mes;

-- 6. Formas de pago que entran y con cuánta antelación se remesa (días de la remesa al pago)
DECLARE @desde datetime = DATEADD(MONTH, -12, GETDATE());
SELECT e.FormaPago, COUNT(*) AS Pagos, MIN(DATEDIFF(DAY, r.Fecha, e.Fecha)) AS Minimo,
       AVG(DATEDIFF(DAY, r.Fecha, e.Fecha)) AS Media, MAX(DATEDIFF(DAY, r.Fecha, e.Fecha)) AS Maximo
FROM CabRemesaPagos r WITH (NOLOCK)
INNER JOIN ExtractoProveedor e WITH (NOLOCK) ON e.Empresa = r.Empresa AND e.Remesa = r.Numero AND e.TipoApunte = '3'
WHERE r.Fecha >= @desde
GROUP BY e.FormaPago;

-- 7. Pagos cuya fecha no es el vencimiento del efecto (lo que mueve la compensación)
DECLARE @desde datetime = DATEADD(MONTH, -12, GETDATE());
SELECT COUNT(*) AS Movidos, AVG(DATEDIFF(DAY, ef.FechaVto, p.Fecha)) AS DiasMedia, MAX(DATEDIFF(DAY, ef.FechaVto, p.Fecha)) AS DiasMaximo
FROM CabRemesaPagos r WITH (NOLOCK)
INNER JOIN ExtractoProveedor p WITH (NOLOCK) ON p.Empresa = r.Empresa AND p.Remesa = r.Numero AND p.TipoApunte = '3'
INNER JOIN LiquidacionesProveedores l WITH (NOLOCK) ON l.Empresa = p.Empresa AND l.[Nº Orden Liq] = p.[NºOrden]
INNER JOIN ExtractoProveedor ef WITH (NOLOCK) ON ef.Empresa = l.Empresa AND ef.[NºOrden] = l.[Nº Orden] AND ef.TipoApunte = '2'
WHERE r.Fecha >= @desde AND p.Fecha <> ef.FechaVto;

-- 8. Restos en el diario de confirming (se espera vacío)
SELECT Empresa, COUNT(*) AS Lineas, MIN([Fecha Modificación]) AS Primera
FROM PreContabilidad WITH (NOLOCK) WHERE Diario = '_CNF' GROUP BY Empresa;

-- 9. Cabeceras que no cuadran con sus pagos
DECLARE @desde datetime = DATEADD(MONTH, -12, GETDATE());
SELECT r.Empresa, r.Numero, r.Importe, -SUM(e.Importe) AS Pagos
FROM CabRemesaPagos r WITH (NOLOCK)
LEFT JOIN ExtractoProveedor e WITH (NOLOCK) ON e.Empresa = r.Empresa AND e.Remesa = r.Numero AND e.TipoApunte = '3'
WHERE r.Fecha >= @desde
GROUP BY r.Empresa, r.Numero, r.Importe
HAVING r.Importe <> ISNULL(-SUM(e.Importe), 0);

-- 10. El mismo nº de remesa en dos empresas (rompería el fichero)
SELECT Numero, COUNT(*) AS Cabeceras FROM CabRemesaPagos WITH (NOLOCK) GROUP BY Numero HAVING COUNT(*) > 1;

-- 11. Efectos pendientes cuyo proveedor no podría ir en el fichero, por forma de pago
SELECT e.FormaPago, COUNT(*) AS Efectos,
       SUM(CASE WHEN pr.CCC IS NULL THEN 1 ELSE 0 END) AS SinCuenta,
       SUM(CASE WHEN NOT EXISTS (SELECT 1 FROM PersonasContactoProveedor c WITH (NOLOCK)
                WHERE c.Empresa = pr.Empresa AND c.[NºProveedor] = pr.[Número] AND c.Contacto = pr.Contacto
                  AND c.Cargo = 15 AND c.[CorreoElectrónico] IS NOT NULL) THEN 1 ELSE 0 END) AS SinCorreo
FROM ExtractoProveedor e WITH (NOLOCK)
INNER JOIN Proveedores pr WITH (NOLOCK) ON pr.Empresa = e.Empresa AND pr.[Número] = e.[Número] AND pr.ProveedorPrincipal = 1
WHERE e.Empresa = '1' AND e.TipoApunte = '2' AND e.ImportePdte <> 0
GROUP BY e.FormaPago;

-- 12. ¿Se comprueban las fechas? (NULL = no)  ¿Se usan contactos de tres cifras?
SELECT [Número], [FormaPagoPagaré] FROM Empresas WITH (NOLOCK);
SELECT COUNT(*) AS ContactosDeTresCifras FROM Proveedores WITH (NOLOCK) WHERE LEN(RTRIM(Contacto)) = 3;

-- 13. ¿Hay índice por Remesa en ExtractoProveedor?
SELECT i.name, c.name AS Columna, ic.key_ordinal
FROM sys.indexes i
INNER JOIN sys.index_columns ic ON ic.object_id = i.object_id AND ic.index_id = i.index_id
INNER JOIN sys.columns c ON c.object_id = ic.object_id AND c.column_id = ic.column_id
WHERE i.object_id = OBJECT_ID('dbo.ExtractoProveedor')
ORDER BY i.name, ic.key_ordinal;
```
