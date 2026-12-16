# Vídeos de YouTube (NVIA dentro de NestoAPI)

## Job «videos-youtube» (Carlos, 16/12/26)

Sustituye a lanzar a mano NVIA (repo ConsolaNVIA, `GestorTranscripciones`). `Infraestructure/Videos/Nvia/`,
`VideosYouTubeJobsService.Procesar`, de lunes a viernes a las 9:00 de Madrid, saltando los festivos de Madrid (`GestorFestivos` con Reina, no los de Algete).

- **Interruptor**: ParametrosUsuario «(defecto)», empresa 1, `Videos.ProcesarYouTube`; solo «1» lo enciende, sin fila = apagado
  (`Scripts/VideosYouTube_Interruptor.sql`, LANZADO el 16/12/26: encendido).
- **Claves** en secretos.config: `YouTube:ClientId`, `YouTube:ClientSecret`, `YouTube:RefreshToken` (y la `OpenAIKey` de siempre). No hay
  fichero de token: el access token se pide en memoria en cada pasada. La app OAuth (proyecto de Google Cloud `nvia-392813`) está en modo
  producción desde el 11/11/26, así que el refresh token no caduca a los 7 días. Si ELMAH dice `invalid_grant`, hay que volver a
  identificarse con NVIA (`/auth/initialize`) y copiar el refresh token nuevo.
- **Cola** «indicadores» (la de los jobs largos, 8 horas para el vigilante). Sin reintentos: la pasada siguiente recoge lo que falte.
- **Qué hace**: recorre el canal entero. Público y nuevo → subtítulos, protocolo y productos con OpenAI, referencias de la tienda, y push
  «Nuevo protocolo» si lo es. Privado → `FechaBaja`. Oculto y #Shorts → nada. Sin emitir → espera.
- **Sin subtítulos**: espera 7 días desde la publicación; después se guarda como `[SIN CAPTIONS DISPONIBLES]` y no se vuelve a mirar. Para
  rehacer un vídeo, borrarlo: la pasada siguiente lo crea como nuevo (Carlos, 30/09/26: sin reintentos por UPDATE).
- **De baja pero público**: NO se reactiva solo, porque `FechaBaja` no distingue privacidad de decisión de Dirección (08/09/26).
- **Errores**: cada vídeo por su cuenta, todo o nada; va a ELMAH con «[Vídeos de YouTube]» y se reintenta en la pasada siguiente. Si OpenAI
  devuelve un JSON ilegible, se guarda sin protocolo (como en NVIA) y se avisa en ELMAH.
- **Resumen** de cada pasada: el resultado del job en el panel de Hangfire.
- **Comprobar al empezar cada sesión** (Carlos, 16/12/26): `Scripts/Consulta_VideosYouTube_Salud.sql` (solo lectura) dice si corrió, cómo acabó y los
  errores de 15 días. Un token caducado da `invalid_grant`, deja el job en «Failed» en Hangfire y va a ELMAH (simulado el 16/12/26).
- **Paquetes nuevos**: `Google.Apis.YouTube.v3` 1.69.0.3707 (misma versión de Google.Apis y Auth que ya había; sin redirects nuevos) y
  `HtmlAgilityPack` 1.12.0.
