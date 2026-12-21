# Correos posventa: recordatorio de reposición (#532, #736)

El job `recordatorio-reposicion-semanal` (jueves 9:00, `RecordatorioReposicionJobsService.Procesar`) calcula a quién le toca reponer un
consumible, escribe (en Activo) a los clientes de los vendedores de `RecordatorioReposicionVendedores` y deja un grupo de control (mismos
vendedores) al que no se escribe. Cada producto recordado o apuntado como control queda en `dbo.RecordatoriosReposicionEnvios` (Enviado /
Control). El resumen va al equipo interno (hoy solo `Constantes.Correos.INFORMATICA`, `DestinatariosSombra`). La conversión (¿lo vuelve a
pedir en 30 días?) está en `InformeConversionRecordatorioReposicion` y en `GET api/CorreosPostCompra/Reposicion/Conversion` (Dirección e
Informática).

## Veredicto, datos para un modelo propio y el aviso aparte (Carlos, 10/12/26)

Carlos no lo abre a más vendedores hasta tener datos: cuando haya «una pequeña tendencia positiva que pueda defender ante los vendedores» lo
abrirá a tres más. El sistema le avisa SOLO cuando hay algo que contar.

- **`ReglaVeredictoRecordatorioReposicion`** (pura) sobre el Total de ventana cerrada (productos y recompras de Enviado y de Control):
  test exacto de Fisher (hipergeométrica con logaritmos de factoriales; bilateral como R) e intervalo del 95 % de la diferencia de Newcombe
  (Wilson). Estados (`EstadosVeredictoReposicion`), en este orden:
  - `SinDatos`: menos de 30 productos en Enviado o en Control (`MINIMO_PRODUCTOS`).
  - `MejoraClara`: Enviado > Control y p bilateral < 0,05 (`P_CLARO`).
  - `Contraproducente`: Enviado < Control y p bilateral < 0,05.
  - `SinEfecto`: al menos 150 en cada grupo (`MINIMO_PRODUCTOS_SIN_EFECTO`) y el techo del intervalo por debajo de +5 puntos.
  - `TendenciaPositiva`: diferencia ≥ +5 puntos (`DIFERENCIA_MINIMA_PUNTOS`) y p unilateral ≤ 0,15 (`P_TENDENCIA`): lo defendible, no
    demostrado.
  - `SinConcluir`: lo demás.
  Además `FaltanControlParaConcluir`: con la varianza conjunta y el ritmo actual de enviados por cada uno de control, cuántos productos de
  control más harían falta para que la diferencia observada, si se mantuviera exactamente, saliera justo significativa (z = 1,96).
  Estimación gruesa (potencia del 50 %); null si no hay diferencia; 0 si ya está concluido.
- **OJO con la certeza**: la unidad son productos, no clientes, y un cliente puede tener varios (hasta 3 por correo y en semanas distintas):
  no son independientes y el p-valor sale optimista. El texto del veredicto lo dice salvo en `SinDatos`. Tampoco se corrige por mirar cada
  semana: un `MejoraClara` que aparece y desaparece no es una prueba.
- **`ReglaDatosParaModeloReposicion`** (pura): hay datos para entrenar un modelo propio de respuesta al recordatorio con al menos 500 filas
  de ventana cerrada (Enviado + Control), 75 recompras y 100 de control; dice cuánto falta de cada cosa.
- **Se ve siempre**: `InformeConversionReposicionDTO.Veredicto` y `.DatosModelo` (aditivos) en el GET de la conversión y debajo de la tabla
  «¿Convierte?» del resumen de los jueves.
- **El aviso** (`AvisosRecordatorioReposicion.Avisar`, dentro del mismo job, después del resumen; protegido: si falla, a ELMAH y el job
  sigue). Correo aparte, corto, a los mismos destinatarios del resumen, cuando el veredicto CAMBIA a `TendenciaPositiva`, `MejoraClara`,
  `Contraproducente` o `SinEfecto`, y cuando los datos para el modelo pasan a sí. Rastro en `dbo.Modificaciones`, Tabla
  `RecordatorioReposicionAviso` (`ReglaAvisosRecordatorioReposicion`): se apunta cada cambio de estado (Anterior = «Veredicto X» o
  «DatosModelo Si/No», Nuevo = «Avisado: asunto» o «Sin aviso: motivo»). Si el estado vuelve atrás y regresa se avisa otra vez, pero no si
  ya se avisó de ese mismo estado hace menos de 30 días (`DIAS_SIN_REPETIR`). Un aviso que no sale no se apunta (se intenta la semana
  siguiente). Se leen dos años de rastro. El `POST …/Reposicion/EnviarSombra` a mano no avisa (no pasa `RastroAvisos`).
- **Ventana**: la conversión por defecto (job y GET) pasa de 6 a 24 meses (`MESES_POR_DEFECTO`) para que el veredicto use todo lo acumulado.
- **Datos del 10/12/26**: Enviado 13 de 64 (20,3 %), Control 1 de 13 (7,7 %), +12,6 puntos, p = 0,4418 bilateral (0,2603 unilateral) →
  `SinDatos`; faltan unos 31 productos de control si la diferencia se mantuviera.

## Porcentaje del grupo de control por parámetro (Carlos, 10/12/26)

`RecordatorioReposicionPorcentajeControl` en «(defecto)», empresa 1 (`ParametrosRecordatorioReposicion.LeerPorcentajeControl`): entero de 0 a
50 (admite «15 %»); sin fila, ilegible o fuera de rango = 10 (`CalculadoraReposicion.PORCENTAJE_GRUPO_CONTROL`, el de siempre; Carlos aún
no ha decidido subirlo, no hay fila). Lo usan el job y los endpoints `GET …/Reposicion` y `POST …/EnviarSombra`; la push sigue sin grupo de
control. El reparto es `FNV-1a(cliente) % 100 < porcentaje`: estable, y al subirlo nadie sale del control (solo entran clientes que hasta
entonces recibían el correo, que ya no lo recibirán). `ResultadoRecordatorioReposicionDTO.PorcentajeGrupoControl` dice con cuál se calculó.

## El correo post-compra es solo de productos: cursos y ficticios fuera (correo de un curso, 21/12/26)

Una clienta recibió el correo post-compra semanal (`CorreosPostCompraJobsService.ProcesarCorreosSemanales`, núcleo
`ServicioRecomendacionesPostCompra.ObtenerCorreosSemana`) con «Productos que compraste: 11/01/27. CURSO DE ESPECIALIZACIÓN EN PLASMA», su
vídeo y tres recomendados (producto 90054: grupo `CUR`, subgrupo `PER`, ficticio, línea de tipo 1). Carlos: «No tiene sentido para cursos,
esto debería ser solo para productos».

- **LA regla**: `ReglaProductoPostCompra.EsProductoParaCorreo(grupoProducto, ficticio, grupoLinea)`: fuera el grupo de cursos
  (`Constantes.Productos.GRUPO_CURSOS`, en la ficha o en la línea) y cualquier ficticio (cursos, cheques, servicios); sin datos de la ficha,
  como antes. Se aplica en los dos sitios donde se eligen productos: `SeleccionarTopProductos` (lo comprado: un pedido solo de cursos no da
  correo; en uno mixto el curso no sale ni es base de familias ni de puntuación) y `SeleccionarProductosRecomendados` (un curso no se
  recomienda). El registro de recomendaciones (`RegistroRecomendacionesPostCompra`) y el grupo de control (`GrupoControlPostCompra`) se
  construyen con el correo ya elegido, así que tampoco lo apuntan.
- Datos: la consulta de líneas trae `LinPedidoVta.Grupo` y, por subconsulta, `Productos.Grupo` y `Productos.Ficticio` de la empresa; la de
  productos de los vídeos, `Productos.Grupo` y `Productos.Ficticio` (mismo patrón que la `Familia` que ya leía). Sin consultas nuevas.
- El recordatorio de reposición no se toca: `CalculadoraReposicion` ya deja fuera los ficticios (`MotivoExclusion`, `Habituales`) y solo
  mira consumibles (`ConsumiblesReposicion`).
- Tests en `ServicioRecomendacionesPostCompraTests` (región «Cursos y ficticios fuera»): la regla, pedido solo de cursos, pedido mixto y
  curso o ficticio como candidato a recomendado.
