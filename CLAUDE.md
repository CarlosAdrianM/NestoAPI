# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## Project Overview

NestoAPI is an ASP.NET Web API project built with .NET Framework 4.8 using Entity Framework 6.x for data access. The application provides a REST API for managing sales orders (pedidos de venta), customer management, invoicing, inventory, commissions, and various business operations for a distribution company.

### Estrategia de migración progresiva: Nesto (VB.NET) → NestoAPI (C#)

Siempre que sea conveniente o necesario, se debe extraer lógica de negocio del cliente de escritorio Nesto (VB.NET) y moverla a NestoAPI (C#). Esto persigue dos objetivos:
1. **Eliminar progresivamente el legacy VB.NET**, consolidando la lógica en el backend
2. **Hacer la funcionalidad accesible a todos los clientes** (Nesto, NestoApp, TiendasNuevaVision) a través de la API, en vez de tenerla atrapada en un solo cliente

Al implementar funcionalidad nueva en NestoAPI que ya exista en Nesto, revisar si el código VB.NET correspondiente puede eliminarse y sustituirse por una llamada a la API.

## Related Repositories (Ecosistema Nesto)

El usuario Carlos tiene varios repositorios relacionados que forman el ecosistema completo:

### Nesto (Cliente de escritorio)
- **URL**: https://github.com/CarlosAdrianM/Nesto
- **Tecnologías**: C# (48%), Visual Basic .NET (46%), WPF
- **Descripción**: Aplicación de escritorio para gestión empresarial (pedidos, productos, contratos)
- **Arquitectura**: Modular con carpetas por dominio (Producto, PedidoCompra, CanalesExternos, Contratos)
- **Ruta local típica**: `C:\Users\Carlos\source\repos\Nesto`

### NestoApp (App móvil)
- **URL**: https://github.com/CarlosAdrianM/NestoApp
- **Tecnologías**: TypeScript (78%), Angular, Ionic
- **Descripción**: Aplicación móvil multiplataforma para vendedores
- **Autenticación**: Usa `/oauth/token` de NestoAPI
- **Ruta local típica**: `C:\Users\Carlos\source\repos\NestoApp`

### TiendasNuevaVision (Tienda online)
- **URL**: https://github.com/CarlosAdrianM/TiendasNuevaVision
- **Tecnologías**: (repositorio privado - verificar acceso)
- **Descripción**: Tienda online para clientes finales
- **Autenticación**: Usa `/api/auth/token` de NestoAPI
- **Ruta local típica**: `C:\Users\Carlos\source\repos\TiendasNuevaVision`

### NVIA (Gestión de vídeo-protocolos)
- **URL**: https://github.com/CarlosAdrianM/NVIA
- **Tecnologías**: C#, Blazor Server, .NET 8
- **Descripción**: Descarga transcripciones de YouTube, genera protocolos con OpenAI, inserta en tabla Videos de NestoAPI y envía push notifications de nuevos protocolos
- **Ruta local**: `C:\Users\Carlos\source\repos\ConsolaNVIA`
- **Relación con NestoAPI**: Llama a `POST /api/Notificaciones/NuevoProtocolo` para push de nuevos protocolos. Inserta directamente en las tablas Videos y VideosProductos de la BD de NestoAPI.
- **Proyectos Firebase**: Usa proyecto `NestoTiendas` (distinto de `nestoapp-c9c4c` que usa NestoApp)

### odoo-custom-addons (Integración Odoo)
- **URL**: https://github.com/CarlosAdrianM/odoo-custom-addons
- **Tecnologías**: Python (97%), TSQL
- **Descripción**: Módulos personalizados para Odoo
- **Módulos**: `helpdesk_custom_machine`, `nesto_sync` (sincronización con Nesto)
- **Ruta local típica**: `C:\Users\Carlos\source\repos\odoo-custom-addons`

### Relaciones entre repositorios
```
┌─────────────────┐     ┌─────────────────┐
│     Nesto       │────▶│    NestoAPI     │◀────┌─────────────────┐
│   (Escritorio)  │     │   (Backend)     │     │    NestoApp     │
│   WPF/VB.NET    │     │  ASP.NET 4.8    │     │  Angular/Ionic  │
└─────────────────┘     └────────┬────────┘     └─────────────────┘
                                 │ ▲
                                 ▼ │
┌─────────────────┐     ┌────────┴────────┐
│ TiendasNueva    │     │      NVIA       │
│    Vision       │     │ (Protocolos     │
│ (Tienda online) │     │  YouTube+OpenAI)│
└─────────────────┘     └─────────────────┘
```

## Solution Structure

- **NestoAPI**: Main Web API project
- **NestoAPI.Tests**: Unit tests using MSTest and FakeItEasy for mocking
- (LibreriaInformes, el proyecto del RDLC del mandato, se quitó en NestoAPI#735)

## Building and Testing

### Build
**IMPORTANT**: This project uses .NET Framework 4.8 and requires MSBuild (Visual Studio). **DO NOT** use `dotnet build` as it will fail with error MSB4019 (missing WebApplication.targets).

```bash
# CORRECT: Use MSBuild (requires Visual Studio installed)
msbuild NestoAPI.sln /t:Build /p:Configuration=Debug

# INCORRECT: Do NOT use dotnet CLI - it will fail
# dotnet build NestoAPI.sln  # ❌ This will NOT work
```

**For Claude Code users**: Since MSBuild is typically not available in the Claude Code environment, assume code changes are syntactically correct after making them. The project must be built in Visual Studio by the user.

### Running Tests
Tests can be run using the .NET CLI:
```bash
# Run all tests
dotnet test NestoAPI.Tests/NestoAPI.Tests.csproj

# Run tests with detailed output
dotnet test NestoAPI.Tests/NestoAPI.Tests.csproj --logger "console;verbosity=detailed"

# Run a specific test
dotnet test --filter "FullyQualifiedName~GestorPreciosTests"
```

## Architecture

### Data Access Layer
- **NVEntities**: Main Entity Framework DbContext generated from `NestoEntities.edmx` (Database-First approach)
- **ApplicationDbContext**: ASP.NET Identity context for authentication/authorization (connection string: "NVIdentity")
- Configuration: `LazyLoadingEnabled = false` and `ProxyCreationEnabled = false` throughout the codebase

### Business Logic Layer (Infraestructure/)
The business logic follows a Service/Manager pattern:

- **Gestores (Managers)**: Core business logic classes
  - `GestorPrecios`: Price and discount calculation engine with validation pipeline
  - `GestorPedidosVenta`: Sales order management
  - `GestorFacturas`: Invoice generation and management
  - `GestorClientes`: Customer management
  - `GestorStocks`: Inventory management
  - `GestorComisiones`: Commission calculations
  - `GestorKits`: Kit assembly management
  - `GestorUbicaciones`: Location/picking management

- **Servicios (Services)**: Orchestration layer between controllers and managers
  - Pattern: `IServicioX` interface → `ServicioX` implementation
  - Examples: `IServicioPedidosVenta`, `IServicioFacturas`, `IServicioVendedores`

### Validation Pipeline Architecture
The pricing and discount validation system uses a multi-stage validation pipeline:

1. **Price Conditions** (`ICondicionPrecioDescuento`): Basic pricing rules
   - Located in `Infraestructure/CondicionesPrecio/`
   - Examples: `OtrosAparatosNoPuedeLlevarDescuento`, `RamasonNoPuedeLlevarNingunDescuento`

2. **Denial Validators** (`IValidadorDenegacion`): Check for invalid orders
   - `ValidadorOfertasPermitidas`: Ensures only permitted offers are applied
   - `ValidadorDescuentosPermitidos`: Validates allowed discounts
   - `ValidadorOtrosAparatosSiempreSinDescuento`: Special product rules
   - Located in `Infraestructure/ValidadoresPedido/`

3. **Acceptance Validators** (`IValidadorAceptacion`): Override denials with exceptions
   - `ValidadorOfertasCombinadas`: Combined offers that bypass restrictions
   - `ValidadorMuestrasYMaterialPromocional`: Sample products (100% discount)
   - `ValidadorRegalosTiendaOnline`: Online store gifts
   - `ValidadorRegaloPorImportePedido`: Gifts based on order amount

The validation flow in `GestorPrecios.EsPedidoValido()`:
1. Run all denial validators on the order
2. For each validation failure, check acceptance validators
3. Accumulate errors that don't have valid exceptions
4. Return consolidated validation response

### Controllers Layer
- Inherit from `BaseApiController` which provides:
  - `ApplicationUserManager` and `ApplicationRoleManager` via OWIN
  - `TheModelFactory` for DTO creation
  - `GetErrorResult()` helper for Identity errors

- Key Controllers:
  - `PedidosVentaController`: Sales orders (GET, POST, PUT, DELETE)
  - `ClientesController`: Customer management
  - `FacturasController`: Invoice operations
  - `ProductosController`: Product catalog
  - `ComisionesController`: Commission calculations
  - `PickingController`: Warehouse picking operations

### Constants
All business constants are centralized in `Models/Constantes.cs`:
- `Empresas.EMPRESA_POR_DEFECTO = "1"`
- `Almacenes`: ALG (Algete), REI (Reina), ALC (Alcobendas)
- `EstadosLineaVenta`: PRESUPUESTO (-3), PENDIENTE (-1), EN_CURSO (1), ALBARAN (2), FACTURA (4)
- `Productos.SUBGRUPO_MUESTRAS`: Samples get 100% discount
- Email addresses, account codes, and other business rules

### Models and DTOs
- Entity Framework models in `Models/` (auto-generated from EDMX)
- DTOs typically named with `DTO` suffix (e.g., `PedidoVentaDTO`, `ClienteDTO`)
- Complex models organized in subdirectories:
  - `Models/Facturas/`: Invoice-related models and series implementations
  - `Models/PedidosVenta/`: Sales order DTOs and parameters
  - `Models/Picking/`: Warehouse picking models
  - `Models/RecursosHumanos/`: HR models (employees, vacations, actions)
  - `Models/Comisiones/`: Commission calculation models

## Important Patterns and Conventions

### Dependency Injection Pattern
- Constructor injection used for testing: Controllers accept `NVEntities` parameter
- Services use interfaces for testability
- `InternalsVisibleTo` attribute exposes internals to test project

### String Handling
- Database strings often padded with spaces (legacy system)
- Use `.Trim()` extensively when working with entity properties
- Client numbers, vendors, products use fixed-length string keys

### Price Calculation
The `GestorPrecios.calcularDescuentoProducto()` method:
1. Checks if discounts apply (`aplicarDescuento` flag, product family rules)
2. Calculates special prices from `DescuentosProductoes` table
3. Calculates discounts by product, family, group hierarchy
4. Applies business rules (samples = 100% discount)
5. Returns both `precioCalculado` and `descuentoCalculado`

### Error Handling
- Controllers return standard Web API responses (`Ok()`, `BadRequest()`, `NotFound()`)
- Business logic throws exceptions for invalid operations
- `RespuestaValidacion` class provides structured validation responses with:
  - `ValidacionSuperada`: Boolean success flag
  - `Motivos`: List of error messages
  - `Errores`: Detailed error list with product IDs
  - `AutorizadaDenegadaExpresamente`: Flag for explicitly denied operations

## Key Business Rules

### Sales Order Validation
- El Edén client (`Constantes.ClientesEspeciales.EL_EDEN`) bypasses all validations
- Orders validate through denial then acceptance validator pipeline
- Each product line validated individually with specific product ID tracking
- Material promocional (subgroup = "Muestras") always gets 100% discount

### Commission System
Recent refactoring consolidated commission calculations into `GestorComisiones`:
- Handles annual commissions by vendor
- Commission details and monthly summaries
- Tramo (tier) based calculations

### Inventory and Picking
- Multi-warehouse system (Algete, Reina, Alcobendas)
- Kit assembly tracked through `GestorKits`
- Picking system with location management (`GestorUbicaciones`)
- Stock tracking across warehouses via `GestorStocks`

## Documentación por temas (`docs/claude/`)

El detalle de cada funcionalidad (reglas, endpoints, tablas fuera del EDMX, scripts, interruptores y decisiones con su fecha) NO está en
este fichero: está en `docs/claude/<tema>.md`. **Antes de tocar un área, lee su fichero** (o busca en la carpeta con Grep el número de
issue, el endpoint, la tabla o la clase): ahí están las decisiones de Carlos y los casos que las motivaron.

Al documentar algo nuevo: va al fichero de su tema (una sección `## Título (issue, fecha)`), no aquí. Aquí solo se añade su gancho a la
línea del índice. Si no encaja en ningún tema, se crea un fichero nuevo y su línea.

- **[Pedidos de venta](docs/claude/pedidos-venta.md)** (guardar, validar, autorizar, modos de servicio, picking y faltas, pago a plazos): Nota de entrega (cambios solo de cabecera) y borrar un pedido (nunca con prepagos, aunque sumen 0, 02/12/26) · Pedir autorización de un pedido que no pasa la validación (PuedeAutorizar/PuedeAnular #909; push al resolver también a quien la pidió) · Recoge en tienda #571 (por defecto «Según vaya entrando», caso 931728) · Versión del pedido y 409 al guardar con copia vieja #873 (Pickings y HuellaContenido; «pedidoCambiado» al sacar o quitar el picking; solo se nombra a quien cambió después de cargar: UltimaModificacion en el pedido y SoloSiEsPosterior en el 409, nunca «Carlos ha modificado» al propio Carlos, 04/12/26) · Ampliar un pedido en preparación · Qué modos de servicio se ofrecen · Muestras o regalos sin stock en un pedido de TIENDA · Modo de servicio 6, «Junto con lo pendiente del cliente» · Faltas al terminar el picking · «Todo junto» con falta de pago #858 · Saldo a favor y pedidos de prepago en el picking · Pago a plazos de un pedido ya creado, con cualquier financiera #864 · Formación sin evento en la plantilla de venta · Cambiar el cliente de un pedido con picking (solo si no cambia nada) y ensayo #876 · Modificar con la plantilla: DescuentoProducto de cada línea (incidencia 1504) · Pedido duplicado en el POST: huella y ventana de 60 s, el repetido recibe el mismo 201 (GuardaPedidoDuplicado, PostPedidoVentaUnaVez; pedidos 932041/932042) y «[Pedido lento]» en ELMAH con el desglose por fases; el correo del pedido por Hangfire (fotos y SMTP fuera de la petición, interruptor PedidoVenta.CorreoPorHangfire, CorreoPedidoJobs) · Portes vaciados o borrados al modificar: el correo pinta solo los que quedan y el PUT los repone (pedido 932043, QuitarLineasPortesQueNoQuedan); su importe solo lo cambian Almacén y Compras (RestaurarImporteLineasPortesGuardadas, AplicarImportePortesDeLaApi) · El cupón no hace pagar portes: UNA regla para el mínimo de portes en guardado, detalle y picking (ReglaBasePortes; Cupones.ReduceBasePortes por tipo, incidencia 1537, pedido 931694) · «Todo ahora» elegido con el albarán ya hecho: aviso en OpcionesModos (Facturacion.AvisoTodoAhora), no se factura lo pendiente fuera del picking (por qué, 01/12/26) · Pedido con precios a un cliente «sin valorar» solo al correo de facturación (cargo 22) y con confirmación (POST …/EnviarValoradoAFacturacion, incidencia 1534; la descarga sigue sin precios) · Autorizaciones que no se quedan olvidadas (Nesto#657: recordatorio L-V 9:20 a más de un día laborable, las pendientes no caducan en el listado, aviso «AutorizacionPedidoCerrada» a los demás al resolver) · Quién puede ver, buscar y modificar un pedido (02/12/26: creador en dbo.PedidosVentaCreadores desde NVEntities.SaveChanges; ReglaAccesoPedido en PUT/DELETE/cambio de cliente EN SOMBRA, interruptor PedidoVenta.PermisosModificar «1» = 403 PEDIDO_AJENO, «[Permiso de pedido en sombra]» en ELMAH; PuedeModificar en el GET; listas con los que creó; GET api/PedidosVenta/Buscar con alcance por token) · «Estado» y «Salió» en la lista de pedidos de la ficha del cliente (sugerencia 1551: textoEstado/textoSalio en GET api/PedidosVenta?cliente=, EstadoLineasListaPedidos, 02/12/26) · Petición de autorización duplicada: PosibleDuplicadaDe en el listado y 409 AUTORIZACION_POSIBLE_DUPLICADA al autorizar sin ConfirmarDuplicada (ReglaAutorizacionDuplicada, incidencia 1556, 02/12/26) · Nesto viejo ya no mete líneas de producto positivas (#590: Scripts/Issue590_LinPedidoVta_BloqueoNestoViejo.sql, sin lanzar; NestoViejo_LineasPedido_Modo empieza en Bloqueo; abonos, textos y portes pasan; riesgos de los prd… en la cabecera, 03/12/26) · IVA del pedido = el del contacto (ReglaIvaContacto, 929498) salvo «IM»/«EX» con un prepago Origen CANAL_EXTERNO (Amazon recauda el impuesto; líneas al 0 % o 400 claro si falta la combinación en ParametrosIVA, 03/12/26) · Regalo de bienvenida en el primer pedido del cliente #912: PROPUESTA que Nesto y NestoApp leen de GET api/PedidosVenta/RegaloPrimerPedido (204 si no aplica o sin DISPONIBLE en el almacén, el mismo que #529, Carlos 03/12/26), producto por dato PedidoVenta.ProductoBienvenida (vacío = apagado; 39322), una unidad de regalo exenta del 5 % de material promocional solo en el primero de verdad (cualquier contacto y fichas equivalentes; ValidadorRegaloPrimerPedido); sin disponible no se propone, así que nunca choca con el validador de regalos sin stock (03/12/26) · «Entregar ahora» una nota de entrega que se da en mano (POST api/PedidosVenta/{empresa}/{nota}/EntregarAhora: fecha de hoy y proceso de la nota en el mismo SaveChanges, ReglaEntregarNotaAhora sin picking, sin envío ni reparto propio; botón en Nesto con impresión; NE931675, sugerencia 1608, 04/12/26) · «Solo mi cartera» en la lista de pedidos de Nesto (GET api/PedidosVenta?vendedor=&soloCartera=true, también con estado: sin los que solo salen por haberlos creado; sin el parámetro, igual; FiltroPedidosDelUsuario.CreadosSegunCartera; sugerencia 1606, 04/12/26) · «Pagar todo y servir lo que falta» en una tienda (POST api/PedidosVenta/{empresa}/{pedido}/PagarTodoYServirLoQueFalta con Entrega Ruta/RecogeEnTienda y ensayo; ReglaRecogerTienda escribe Recoger con el disponible de ColorStock, 400 si hay stock para todo; la nota automática nace en ALG con fecha y todo junto o se queda en la tienda con la próxima reposición ALG→tienda, que ya la cuenta; Recoger a mano en Nesto viejo solo Alfredo y Santiago y medido: Scripts/Issue1564_LinPedidoVta_RecogerNestoViejo.sql sin lanzar, GET api/PedidosVenta/RecogerNestoViejo; novedad 1564, 10/12/26)
- **[Fechas de entrega del pedido](docs/claude/fechas-entrega.md)** (motor #606 de cara al cliente: promesa en riesgo, correo del pedido, dónde está lo que falta): «Dónde está lo que falta» · Correo de un pedido ya servido: estado de cada línea y sin bloque de entrega (929421) · Color de las líneas del correo del pedido · Pie del correo · Promesa en riesgo #693 · Esperar a la reposición de hoy o del siguiente laborable antes de avisar (ReglaEsperarReposicion, interruptor Pedidos:AvisoPromesaRiesgo:EsperarReposicion, 01/12/26) · Solo es culpable lo que retiene la salida: en un pedido que no va todo junto, lo que sale más tarde por su cuenta va aparte en la frase y no impide esperar a la reposición (TextosPromesaRiesgo.RetieneLaSalida/VanAparte, pedido 932041, 03/12/26) · «Solo mis pedidos» en los avisos de promesa en riesgo, aparte del canal: parámetro AvisosPedidosEnRiesgoAlcance Todos/SoloMios (jefe de equipo y Dirección dejan de recibir los ajenos; campana, correo resumen y «ya sale»; Alcance en GET/PUT …/PromesaEnRiesgo/Avisos; sugerencia 1585, 03/12/26) · Pedidos de compra de más de 6 meses: no dan fechas, como si no hubiera pedido (ReglaPedidoCompraViejo en RepositorioSombraModoServicioSql.AnadirCompras; confirmar = fecha a mano; pedido 931890 con el 213727, 03/12/26) · Reposición de camino terminada antes de hoy: llega hoy con el viaje del calendario y se compara con el corte; con más de 3 laborables sin leerse, como antes (ReglaReposicionDeCamino, ReposicionEnCaminoAlgete.Terminada; pedido 932041, 03/12/26) · Correo resumen de la promesa en riesgo L-V a las 10:00 y 15:00 (el de la mañana era a las 9:00; CRON_CORREO, 03/12/26) · Hora de llegada de las reposiciones aprendida de las lecturas reales: P80 de FechaRecibida en 60 días por ruta, al cuarto de hora hacia arriba, (a) mismo día / (b) día posterior, menos de 8 lecturas = calendario, límites (ReglaHoraLlegadaReposicion, HorasLlegadaReposiciones; interruptor FechasEntrega.HoraLlegadaReposicionAprendida, sin fila encendido; GET api/Reposiciones/HorasLlegada, 03/12/26) · Pagado y en preparación no piden nada a la vendedora: «compruebe que está pagado» solo si los prepagos sin facturar no cubren lo pendiente (CausasSinSalir.PrepagoCubierto, «Está pagado (el viernes 04/12)»), y lo que está todo en el picking no se avisa ni se observa: se resuelve sin ruido (ReglaPedidoEnPreparacion, RESUELTO_EN_PREPARACION, sin consulta nueva; pedido 932460, novedad 1616, 09/12/26)
- **[Precios, ofertas y campañas](docs/claude/precios-campanas.md)** (vigencias de la tienda, N+M, campañas en bloque, descuentos autorizados, «Ofertas para ti» y su push): Pedidos de la tienda: ofertas vigentes el día del pedido · Oferta N+M que además admite el precio especial #589 (la casilla por la API: AcumulaPrecioEspecial en api/OfertasPermitidasProducto, null en el PUT = no tocar, corte 2 01/12/26; solo la cambian Compras y Dirección, 403 y GET …/PuedeMarcarAcumulable, 02/12/26) · Guardar ofertas (producto, familia, combinadas, escalonadas) solo Compras y Dirección: PermisoOfertas, un único punto, 403 y GET api/OfertasPermitidasProducto/PuedeGuardar (02/12/26) · Sugerencias de ofertas nunca de un producto nulo (EsProductoNulo; regalo por importe, N+M, combinadas, escalonadas; la validación no cambia; 40144 cerrado con Scripts/OneShot_20261202_RegaloImportePedido_40144.sql, sugerencia 1567, 02/12/26) · Oferta N+M mezclando productos de la misma familia #904 (ReglaOfertaMezclada; se regala el de menor PVP) · Campaña en bloque (distribuidores, filas que autorizan y criterios estrictos, solo en stock #889) · «Ofertas para ti» (ranking, push de campaña con momento Arranque/Recordatorio/Cierre sin repetir lo anunciado, registro en sombra) · Descuentos pactados de un cliente por la API (…/DescuentosPactados) · De dónde sale el descuento que pone la API: MotivoDescuento/OrigenDescuento «por Outlet» o «de la campaña X» en CargarPrecio y api/Productos (ReglaMotivoDescuento, caso Cazcarra COS/OUM, 01/12/26)
- **[Clientes](docs/claude/clientes.md)** (alta y direcciones, origen, embudo de Odoo, sugerencias de llamadas, app de clientes (TNV)): Dirección 2 y número propio en el alta #874 (pedidos web: address2/company, Direccion2PedidoTienda #878) · Cliente que cambia de forma fiscal #876 (cliente anterior, clientes equivalentes, copiar sus condiciones por bloques y pasar sus pedidos) · Fichas duplicadas y equivalentes por la API (POST/GET/DELETE …/Equivalentes; extracto y rapports con incluirEquivalentes) · Origen del cliente #848 · Embudo de Odoo · Sugerencias de llamadas y ofertas vigentes #866 · App de clientes (TNV): lector y refresco del token · Ficha comercial: auditoría Nesto#644 en la API (409 CLIENTE_CAMBIADO, permisos de país y peluquería) · El IVA de la ficha por la API (PUT …/Iva) · Búsqueda con el contacto telefónico delante sin filtrar por vendedor (vendedorTelefonico) · El nombre del estado en la búsqueda (ClienteDTO.nombreEstado, tabla EstadosCliente en caché, Nesto#656/NestoApp#303) · CP de Google que no existe: se contrasta con CartoCiudad y se usa el bueno (ReglaCodigoPostalGoogle, IResolvedorCodigoPostal; CodigoPostalGoogle en Detalle/DesdeCoordenadas; caso 28949 → 28049, incidencia 1540, 02/12/26) · Leads de Meta: la ficha nueva nace con vendedor ASH siempre, con o sin CP; los que ya eran clientes conservan el suyo (Constantes.Vendedores.VENDEDOR_LEADS; trgClientesUpd sin «Cambio de Vendedor» para Usuario LeadsMeta; lead 42197, 02/12/26) · Correo de bienvenida que explica la app #911, solo plantilla y ensayo (GET …/{cliente}/CorreoBienvenida en HTML y POST …/CorreoBienvenida/Ensayo a una dirección @nuevavision.es, Dirección e Informática; PuedeEntrar con la búsqueda del login; sin job ni envío a clientes, 03/12/26) · Más clientes dentro de la app (09/12/26): request-code con el correo solo (NIF opcional, 409 NIF_NECESARIO), validate-code con nif, topes por correo e IP (429 DEMASIADAS_PETICIONES) y el código cae a los 5 fallos; pase de acceso de un solo uso en el enlace de Google Play (nv_pase, POST api/auth/pase, dbo.PasesAccesoApp con la huella, Scripts/AppClientes_PasesAccesoApp.sql, interruptor Clientes.PasesAccesoApp, aviso al cliente al usarlo); «No consigo entrar» (POST api/auth/ayuda-acceso al vendedor o a Clientes.AyudaAccesoAppCorreo, sin repetir); bloque único de la app en los correos (BloqueAppCorreo, solo si no tiene la app, antes de la firma) · Dirección de facturación: cambiar el contacto principal (sugerencia 1518, 10/12/26: POST api/Clientes/{empresa}/{cliente}/DireccionFacturacion con ensayo por defecto y GET …/DireccionFacturacion/PuedeCambiar; solo Administración, Dirección e Informática; una sola ClientePrincipal, la entrega por defecto se copia a la nueva, rastro ClienteDireccionFacturacion y a Odoo; ReglaDireccionFacturacion) · Solicitud de alta desde la app de quien ya es cliente: se dice a Tienda Online con el número y se le explica por correo cómo entrar, sin repetir en 24 h (POST api/SolicitudAltaCliente, 10/12/26)
- **[Eventos, inscripciones y cupones](docs/claude/eventos-cupones.md)** (inscripciones, señal, asistencia, paso a gratuito, cupones de evento): Candidatos a invitar en sombra #850 · Teléfono de la ficha en los inscritos · Evento de pago que pasa a gratuito · Lista de asistencia #908 · La señal de un evento se cobra en Cajas · Datos de la transferencia de una inscripción #887 · Enlace de la reunión y dosier en PDF en un correo, dos días antes #895 · Cupón de evento adelantado por excepción #885 (quién lo adelantó y aviso si no asiste #910) · Un cupón nunca supera al pedido: mínimo efectivo = el mayor entre el guardado y su importe (caso 931694, 27/11/26) · Cupones pendientes por vendedor para la pestaña «Cupones» de Rapports, calcando la de cheques (GET api/Cupones/Resumen y /Pendientes, sugerencia 1539, 01/12/26) · Pasar el curso a cupón con IVA: rectificativa RC del curso + factura NV del cupón liquidadas entre sí, el cupón no se toca (POST …/Inscripciones/{id}/PasarCursoACupon con ensayo, dbo.EventosCursoACupon, 100 € al 21 % sale por 99,99 € y el céntimo se regulariza como redondeo en el mismo paso, 65900004/75900004 como #824, Extracto.Regularizado, 02/12/26)
- **[Reparto propio (agencia 14)](docs/claude/reparto-propio.md)** (furgoneta y bultos, paradas, recogidas, notas de cobro, envíos internos, fin de ruta, día de reparto): Furgoneta bulto a bulto #772 (entrega incompleta #880 y sus bultos pendientes, corte 2) · Envíos que nadie cerró en la parada: la recogida se cierra al descargar su NR y «Dar por entregado» desde la oficina (POST …/Envios/{id}/DarPorEntregado, sugerencia 1560, 02/12/26) · Manda el bulto · Envíos internos entre sedes · Fin previsto de ruta del reparto propio #881 (informe por repartidor y km por mapa, corte 5; puerta del modelo de tiempos con el activo medido la misma noche, 30/11/26) · Día de reparto de nuestra ruta #764 · Nota de cobro #786 · Cobrar una deuda: cobro repetido o entero a cuenta (409 COBRO_REPETIDO / COBRO_TODO_A_CUENTA) · Reembolso entero o autorizado y cobro de más con confirmación (409 COBRO_DE_MAS) · Recogida solicitada por el vendedor #855 · Recogida imprevista del repartidor #859 · Parada de una nota de recogida (y «Anular» de la marcada «Recogido» por error, caso 930553)
- **[Agencias y envíos](docs/claude/agencias-envios.md)** (seguimiento, retrasados, devueltos y reenvíos, prueba de entrega, picking de cada envío): Seguimiento automático, retrasados, reenvío que sobra y devueltos · Prueba de entrega de cualquier agencia · Reenvíos #870 · Qué picking lleva cada envío · Devueltos solo lo que vuelve: marca «vuelve» del incidentado (POST/DELETE …/{id}/Vuelve, dbo.EnviosAgenciaVuelve), Devueltos?soloVuelven=true, Incidentados/Decisiones, decisión apuntada antes de que llegue con Reenviar/Abonar y Administración decide (sugerencia 1552, 02/12/26; el diseño de la pestaña Devueltos lo decide Aida) · Circuito completo de devoluciones (02/12/26): «Abonar» resuelto solo con el abono apuntado (dbo.EnviosAgenciaAbonos, AbonoHecho/NoProcedeAbonar, Scripts/Issue1552b), abonar escaneando (GET …/{id}/LineasParaAbonar y POST …/{id}/Abono con Ensayo, por el mismo CopiarFactura), CambiarDecision mientras la caja no llega, «Abonar» que la agencia entrega (aviso; urgente a Administración si ya estaba abonado), Devueltos sin límite para lo pendiente y la etiqueta del reenvío al leer la caja (HaVuelto?imprimirEtiqueta=true, QueHacer) · Al vendedor solo se le pregunta lo que ya se ha decidido que vuelva: Devueltos filtra SIEMPRE (venga o no soloVuelven; NestoApp 2.30.0) y 409 DEVOLUCION_NO_SOLICITADA al Reenviar/Abonar un incidentado sin «vuelve» si solo es el vendedor o quien hizo el pedido (ReglasVuelve.DevolucionSinSolicitar, 03/12/26) · Cambiar el reembolso de un envío sin tramitar (pendiente o en curso, aunque tenga etiqueta en la agencia) no contabiliza nada: ni Deshago ni Rehago (SinTramitarNoHayReembolsoContabilizado con el estado anterior; envío 251932, 04/12/26) · Pasar a tramitado a mano (PUT o «Modificar datos») un envío con reembolso: 400, que se tramite por el camino normal (ReglaTramitarAManoConReembolso; no la 14, 04/12/26)
- **[Almacén: códigos de barras, etiquetas y recorrido](docs/claude/almacen-etiquetas.md)** (código interno, muestras, impresoras de etiquetas, inmovilizados, calles del recorrido, avisos de ficha): Código de barras interno y recibir escaneando #762 (muestras #797/#884, impresora de etiquetas por almacén, lectura obligatoria en el picking) · Etiquetas de inmovilizado · Mantenimiento de calles del recorrido #642 («primero la escalera» por almacén #888) · Aviso de ficha desde Ariadna #868 (tamaño de las fotos del correo para Outlook) · Etiqueta del packing con el packing incompleto: 409 PACKING_INCOMPLETO y confirmar (#914, Ariadna 2.48) · El hueco de cada lectura del recorrido (EscaneoAlmacenDTO.Hueco, PreparacionEscaneos.Hueco, Scripts/Issue914c) · Lecturas de más con varias PDA (Excesos en POST Escaneos bajo sp_getapplock por recogida, DeMas en el GET de la recogida, AvisoDeMas al terminar sin bloquear, 30/11/26)
- **[Inventario y stock](docs/claude/inventario-stock.md)** (inventarios, rellenado, stock de la web, altas y bajas, pérdida desconocida, almacenes ficticios, productos incompletos): Inventario por huecos en almacenes con ubicaciones · Inventario pendiente de otro día, el picking y enviar una reposición · Rellenar y deshacer el rellenado del inventario de una tienda · Stock de la web al momento #818 · Altas y bajas de stock de las tiendas #886 · Pérdida desconocida por almacén, acumulada desde el 1 de enero #893 · Almacenes ficticios de vendedores #894 · Productos incompletos: sacar una pieza sin que sea un inventario #902 (almacén INC; no se inventaría ni sale en ficticios ni en los almacenes de pedidos) · Fecha de inventario por almacén y aviso de las reposiciones de la víspera #883 (víspera = el laborable anterior; corte 2: recordatorio la víspera y comprobación de solo lectura la mañana del inventario, job inventario-fechas-dia a las 7:00 y GET api/Inventarios/Fechas/Comprobacion) · Teórico de una fila nueva en tienda lo pone la API #856 (corte 1)
- **[Reposiciones de tienda y calendario](docs/claude/reposiciones-festivos.md)** (diferencias de reposición, excepciones del calendario, festivos y días sin reparto): Resolver una diferencia sin stock en el origen: 400 claro antes de prdExtrProducto («elija Sobraba»; LeerStockSiNoAdmiteNegativo, MensajeSinStockEnOrigen, novedad 1619, 09/12/26) · El motor de fechas ya no usa la hora de llegada del calendario sino la aprendida (GET api/Reposiciones/HorasLlegada, 03/12/26) · Reimprimir las etiquetas de bulto, una o todas y en otra impresora, sin crear bultos (cuerpo opcional {Bulto, Impresora} en POST …/{n}/Bultos/Reimprimir, GET …/Bultos/Impresoras, ReglaReimpresionBultos, rastro «ReposicionBultosReimpresos» en Modificaciones; novedades 1535/1581/1583, 03/12/26) · Descartar una reposición en preparación (DELETE api/Reposiciones/EnPreparacion con motivo; 409 REPOSICION_A_MEDIAS y confirmarAMedias; lo leído al preparar no está en la API; cabecera abierta Omitida y rastro «ReposicionDescartada», 02/12/26) · Recordatorio de diferencias sin resolver a los N días laborables (#634, job reposiciones-diferencias-sin-resolver L-V 8:50, un aviso por persona, GET …/Diferencias/Recordatorio, 01/12/26) · Reposición del exceso de una tienda (sugerencia 1429; filtros por nombre, stock, sin ventas y «dejar N») · Bultos de una reposición: no se cambian si alguno va en una furgoneta · Producto de otra reposición al recibir: «¿lo cuento en esa?» (#645 corte 2: `OtraReposicion` en el POST …/Lecturas y POST …/Lecturas/Mover, señal ProductoDeOtraReposicion; 01/12/26; la que se quedó sin caja física se termina sin etiqueta: `SinCajaFisica` en el GET, rastro en Modificaciones «ReposicionSinCajaFisica», 02/12/26) · Diferencias de reposición «En discusión» y quién pierde #906 (foto por bulto al enviar) · Excepciones del calendario de reposiciones #867 · Festivos en tabla #779 · Años disparatados en el calendario
- **[Compras](docs/claude/compras.md)** (correos de seguimiento (#857), plazos y fechas de recepción, certeza, próxima entrada): Correos de seguimiento de compras #857 (correos de agencia sin reconocer #857j; enseñar un remitente del paquete a mano y asignar a un pedido ya recibido, 27/11/26) · Intento de entrega fallido de SEUR (retrasa al próximo hábil solo lo que puso el envío), descarte que se quita si el pedido es evidente y nuevo, avisos de Nesto ignorados y GLS en reparto (30/11/26) · Llegada sin fecha: plazo desde el primer correo y un correo sin novedad no mueve la fecha (SinNovedad, 30/11/26) · Fecha de recepción a mano (PUT api/PedidosCompra/{empresa}/{pedido}/FechaRecepcion, rastro CompraFechaAMano, 30/11/26) · Fechas de recepción y certeza #853 (puerta del modelo de plazos con el activo medido la misma noche, 30/11/26) · Fechas de recepción vencidas #865 · Próxima entrada en la ficha del producto #869 · El albarán del aviso de salida dentro de la referencia de la agencia → ese pedido, criterio fuerte (ReglaReferenciaContieneAlbaran, motivo AlbaranEnReferencia, los dos órdenes de llegada; caso TXT 300-8519123 → 221012, 02/12/26) · La misma orden del proveedor que otro envío ya asignado → ese pedido, criterio fuerte por debajo del albarán (ReglaMismaOrdenProveedor, motivo MismaOrdenProveedor; orden = lo de delante del albarán o prefijo común largo en la misma agencia; caso TXT 300-8519168 → 221012, 02/12/26; asignar a mano relanza las dos reglas sobre los envíos que esperaban y los aplica con el interruptor del job, OtrosEnviosEnlazados, salvo al reasignar a otro pedido) · «Entregado» con fecha de recepción futura → pasa a hoy, solo las líneas de ese envío (ReglaEntregaConfirmada, AdelantarPorEntrega, rastro CompraFechaPorCorreo con origen Entregado; reenvío que dice de cuál a cuál o por qué no) y DHL lee «en reparto hoy»/«entregado» y el código del texto (caso 221028, DHL 0879493413, 03/12/26) · Pedidos de compra de más de 6 meses: fuera de «Próxima entrada» y sección propia en el correo de vencidas, sin recalcularlos (ReglaPedidoCompraViejo, LeerPedidosViejos, 03/12/26); vuelve a contar con la fecha a mano o con un correo de seguimiento aplicado en los últimos 6 meses (ConfirmacionesPedidoCompra.Juntar, una consulta, 03/12/26) · Facturas de Meta Ads a partir de su PDF (POST api/FacturasProveedor/Meta, ensayo por defecto, interruptor Compras.FacturasMeta; pedido del 1252 a la 62700003 facturado y pendiente de pago por CreadorFacturaCompra, el camino de CrearAlbaranYFactura; ExtractorFacturaMeta/ReglaFacturaMeta; 409 FACTURA_YA_REGISTRADA) y adjuntos de los pedidos de compra (api/PedidosCompra/{empresa}/{pedido}/Adjuntos, dbo.PedidosCompraAdjuntos con Scripts/PedidosCompraAdjuntos_FacturasMeta.sql, sin lanzar); el pago para el cuadre de banco: GET api/Bancos/PagoMetaPendiente (09/12/26) · Documentos de proveedor en el blob, corte 1 (10/12/26): dbo.PedidosCompraAdjuntos = la tabla de documentos de proveedor (anclados por Empresa + Proveedor + NumeroDocumentoProv; Pedido, FacturaCmp y Asiento opcionales), el PDF al contenedor privado documentos-proveedor por EL núcleo AlmacenBlobAzure (ruta {empresa}/{yyyy}/{huella}.{ext}, subido antes de la transacción, descarga solo por la API), quién ve cada uno por su ámbito (ReglaAmbitoDocumento: Administración, Dirección e Informática todo, Compras «Compras», el resto por Compras.Documentos.Ambito.{Ambito}), borrado lógico, GET …/Adjuntos/PuedeGestionar, GET api/Proveedores/{empresa}/{proveedor}/Documentos, POST …/Adjuntos/Migrar; Scripts/DocumentosProveedor_Blob.sql y …_QuitarContenido.sql sin lanzar, y el orden de los pasos
- **[Aparatos: registro por producto y número de serie](docs/claude/aparatos.md)** (la ventana de Alquileres, su historia y sus descuadres): Historia del aparato y descuadres por número de serie #913 (corte 1, solo lectura; comprado sin registro y serie escrita de dos formas) · Inmovilizados #913 corte 2 (propuesta de enlace por la serie escrita, enlace con ensayo en CabAlquileres.Inmovilizado, script opcional Issue913b)
- **[Productos: la ficha](docs/claude/productos.md)** (lo que pinta la ficha de producto de Nesto): Referencia anterior y siguiente (GET api/Productos/Vecinos; la BD no tiene TRY_CONVERT) · Referencia del proveedor y extracto del producto (sugerencia 1482: …/ReferenciasProveedor, …/Extracto) · Disponible de varios productos de una vez para la pestaña «Kit» (GET api/Productos/Disponibles, una consulta; sugerencia 1555)
- **[Canales externos: Amazon](docs/claude/canales-amazon.md)** (stock de los listados de envío propio, #917): Stock de Amazon al momento, corte 1: las 16 reglas de la consulta que se sube a mano cada día (`##ProdPS` con TiempoEntrega, copia en Scripts/Legacy_ConsultaAmazonStock.sql; la plantilla solo lleva SKU, canal, cantidad y días, sin SKU con sufijo), con la recomendación de cada una (03/12/26) · Corte 2 en sombra y de solo lectura: ReglaStockAmazon (disponible de #818, kits, tiendas con 3 días, duplicados repartidos por defecto y packs entre N, FBA no se toca), informe GET_MERCHANT_LISTINGS_ALL_DATA (AmazonInformesGateway, núcleo ClienteSpApiVendedor), GET api/CanalesExternos/Amazon/Stock/Sombra y job amazon-stock-sombra 6:40 con «[Stock Amazon en sombra]» en ELMAH; interruptor CanalesExternos.Amazon.StockSombra (03/12/26) · Respuestas de Enrique al corte 2 («ante la duda, enseñar más stock», 03/12/26): duplicados «/N» con el disponible entero (DuplicadosCompartidos, la única), pack N = floor(disponible/N) y el suelto todo, kit y componente cada uno lo suyo sin reservas, reglas 3-7 fuera por el informe de listados; los SKU «/N» de Staleks que pone a mano salen todos en ConSufijo del GET de la sombra y en el Resumen · Correo diario de la sombra para Enrique tras el job de las 6:40 (diferencias de mayor a menor con motivo legible, bloque de sufijos siempre, tope 200 y CSV; destinatarios en CanalesExternos.Amazon.StockSombraCorreo, vacío = apagado; laborables, uno al día por Modificaciones; ensayo POST …/Stock/Sombra/Correo, 03/12/26)
- **[Canales externos: la tienda online](docs/claude/canales-tienda.md)** (puerta de publicación #432, mensaje de producto y precios hacia PrestaShop): Dónde está cada cosa (PuertaPublicacionTienda, ProductoDTO.ConstruirParaPublicar, GestorProductos.ConstruirMensaje; de dónde salen PrecioProfesional y PrecioPublicoFinal) · Cursos simples por lista explícita: un ficticio de grupo CUR solo pasa si está en Tienda.CursosPublicables (ParametrosUsuario «(defecto)», vacía = ninguno), exento y con precio; los dos precios iguales al del curso, sin IVA ni descuentos (ReglaPrecioCursoTienda); aviso «no se publica en la tienda: motivo» en el PUT de PrestashopProductos (NestoAPI#700 corte 1, sugerencia 1586, 03/12/26) · Sincronización sin repetidos (09/12/26): huella SHA-256 de lo último enviado de cada producto sin Usuario ni Source (con el detalle de Stocks) en el punto único PublicadorProductosTienda (cola, Sync con el candado del job, ficha de la tienda en línea y forzada, Publicar/PublicarTodos forzados, Republicar marca ForzarEnvio), red de seguridad 7 días / 3 si baja o con stock, interruptor Tienda.HuellaProductos Apagado/Sombra (sin fila)/Encendido, contador diario y GET api/ProductosPublicados/Resumen; ofertas con dbo.OfertasTiendaEnviadas y repaso nocturno ofertas-tienda-repaso 1:15 que solo manda lo distinto y retira lo borrado (GET api/OfertasTienda/Repaso); Scripts/Sync_ProductosPublicados.sql sin lanzar · Ofertas N+M en el carrito de la tienda (NestoAPI#877, sugerencia 1618, 09/12/26): OfertasPermitidas.Audiencia 0/1/2 fuera del EDMX (Scripts/Issue877_OfertasPermitidas_Audiencia.sql, sin lanzar; en api/OfertasPermitidasProducto y …Familia, PermisoOfertas), mensaje «Ofertas» por sincronizacion-tablas (ReglaOfertaTienda, Nombre «6+1» = etiqueta de la plantilla), Hangfire al guardar, interruptor Tienda.PublicarOfertas apagado; GET api/OfertasTienda/VistaPrevia, POST …/Reenviar y …/Audiencia/Bloque con ensayo; Odoo debe ignorar la tabla antes de encender
- **[Facturación, cobros y contabilidad](docs/claude/facturacion-contabilidad.md)** (redondeo, documentos que no salen, Facturae, rectificativas, abonos, proyectos, informes de tienda): Rounding System #242 · Recálculo de líneas antes de facturar: a ELMAH solo el desvío real, el Total con 2 decimales es cosmético (ReglaDesvioLineasFactura) y sombra de quién lo redondea (Scripts/Sombra_LinPedidoVta_TotalRedondeado.sql, 02/12/26) · Una factura por P.O. (ReglaPOAgrupacion) #898 · Documentos que no salen · Facturae para FACe por B2Brouter #903 · Rectificativa de una rectificativa #892 · Copiar o abonar solo unos albaranes o unas líneas #899/#863 (códigos de barras en el GET …/CopiarFactura/Lineas, 01/12/26) · Abonar solo lo comprado #891 · Proyectos: imputación y cuenta de explotación #901 (ingreso de los cursos por horas ejecutadas, corte 2a: …/{id}/Ejecuciones con Ensayo y …/Adoptar, ReglaEjecucionProyecto, 52200000/74000005, Scripts/Issue901b, 02/12/26; concesión del curso, corte 2b: POST …/{id}/Concesion con Ensayo y …/Concesion/Adoptar, 47080001 al Debe / 52200000 al Haber con el curso en el documento, ReglaConcesionProyecto, dbo.ProyectosConcesiones con Scripts/Issue901c, pendiente de ejecutar y de cobrar en la ficha, 03/12/26; coste de la profesora en nómina, corte 2c: POST api/Proyectos/{id}/CostesProfesora con Ensayo, CCE + prorrata entre horas trabajadas por horas de curso repartido en los apuntes NOMINA 64000000/64200000 de su delegación, 409 APUNTES_NOMINA_DUDOSOS con Candidatos y COSTE_YA_IMPUTADO salvo Sustituir, dbo.ProyectosCostesProfesora con Scripts/Issue901d, 09/12/26) · Efectos del extracto (PUT api/ExtractosCliente) #644 · Facturado en tienda #719 · Alquileres · Fin de mes de Nesto viejo capado y P.O. entera o nada #898 (por pedido; también en la API, ReglaPOEntera) · Remesas: probabilidad de devolución de cada recibo, en sombra (modelo de impagados) #896 (puerta con el activo medido la misma noche, 30/11/26; riesgo antes de girar con qué hacer con cada recibo —Llamar/WhatsApp/Correo, ReglaAccionImpago— y abierto a Administración, 01/12/26; gestión hecha de verdad con cada recibo —POST …/Gestiones, tipo test— y grupo de control al 50 % para que el modelo no aprenda de lo que evitan las llamadas, ReglaControlImpago, Scripts/Issue896g, 02/12/26) · Enlaces de pago con su pedido guardado (PedidoRelacionado en POST api/Pagos) y cobro de un pedido sin facturar al prepago, en sombra (Pagos.EnlacesPedidoAlPrepago, #849) · Correo interno «Cobro NestoPago»: fila «Contabilizado» (extracto a cuenta / prepago del pedido / sin contabilizar con o sin reintento; ReglaTextoContabilizacionCobro, 02/12/26) · Fin de mes: una factura por contacto o juntando (dbo.ClientesFinDeMes, GET/PUT …/FinDeMes/Clientes), ClientesExcluidos y vista previa (POST …/FinDeMes/Previa, GruposConfirmados con huella), sugerencia 1522 · Fin de mes: plazo legal de pago de 60 días desde la entrega (Ley 3/2004; PlazoLegal en la previa, PlazoLegalAceptado y PLAZO_LEGAL_SIN_ACEPTAR al facturar, un aviso a Administración por correo y campana; 01/12/26; vencimientos contrastados con los procedimientos reales: meses antes que días, señal, días de pago paso a paso) · Facturar «Al completar el pedido» con líneas sin albarán: el mensaje habla del modo de facturación, no de «servir junto» (ReglaBloqueoModoFacturacion, #915; ofrece el camino real: «Facturar lo servido» o pedírselo a Facturación, «Por entregas» solo si está permitido) · Facturar lo servido (POST api/Facturas/FacturarLoServido con Ensayo, permiso PermitirFacturarLoServido, MantenerJuntoTemporal común con el fin de mes, núcleo CalculoPlazoLegalPedido; 01/12/26) · Plazo legal de 60 días también en el pedido suelto, rutas y «Facturar lo servido» (PlazoLegalAceptado en CrearFactura, 409 PLAZO_LEGAL_SIN_ACEPTAR, apunte en Modificaciones «PlazoLegalFactura» y resumen del día a Administración a las 19:00, job facturas-plazo-legal-resumen-dia; 01/12/26) · Fin de mes, previa: «Al completar» sin completar (SinCompletar, GruposSinCompletar), AlbaranesDetalle con fecha y una llamada por empresa (la 1 y la 3), 01/12/26 · Fin de mes: cambiar forma y plazos de pago de un grupo desde la previa (PUT …/FinDeMes/Grupos/Plazos con Huella y Ensayo, a todos sus pedidos; la huella lleva los plazos), 01/12/26 · Fin de mes: clientes retenidos con tope el día 15 (dbo.RetencionesFinDeMes, GET/PUT/DELETE …/FinDeMes/Retenciones, Retenidos en la previa y RETENIDO en Saltados) y job fin-de-mes-albaranes-pendientes (laborables del 8 al 15; GET …/AlbaranesMesAnteriorSinFacturar), RD 1619/2012, 01/12/26 · Cobro con tarjeta que no se contabiliza: reintentos por Hangfire a los 5, 15 y 60 min sin apuntarlo dos veces (ReglaReintentoCobroTPV, caso F32B71C40222), 01/12/26 · Resumen de ventas con Unión Láser aparte (separarUnionLaser, sugerencia 1533; resta sobre el oficial, GestorResumenVentasUnionLaser) · Cuenta de explotación por sedes en una sola consulta (Infraestructure/Informes/CuentaExplotacionSedes.sql, la fuente de verdad: tabla #Regla cuenta → concepto, cuadre y cuentas sin clasificar; @SepararCursos para los cursos subvencionados, 01/12/26; desde el 09/12/26 el bloque de cursos va tras el resultado de explotación y fuera del umbral, sin «margen de contribución») y en la API para Nesto (GET api/Informes/CuentaExplotacionSedes, el mismo SQL en un lote por ADO.NET, EsTotal por las MAYÚSCULAS; permiso del balance: Dirección, Informática y la fila propia Informes.VerContabilidad = 1 (Alfredo), …/PuedeVer; 02/12/26) · Cuadre de banco: datos para la regla de subvenciones de cursos de la Comunidad de Madrid (GET api/Bancos/SubvencionExpediente, ReglaPagoSubvencionCurso: solo el 25 % y el 35 %, el final a mano; 47080001 por expediente, 02/12/26) · Fichero de tarjetas que no se carga dos veces: fecha de captura + terminal, sp_getapplock y 400 (ReglaFicheroTarjetasRepetido, 04/12/26)
- **[Prepagos](docs/claude/prepagos.md)** (que no se pierdan ni se toquen, 01/12/26): El prepago sigue a las líneas al unir y al agrupar (ReglaPrepagosSiguenLineas, TrasladoPrepagos; idempotencia de los cobros por empresa + concepto en cualquier pedido; el traspaso a la empresa espejo ya no borra la cabecera con prepagos sin facturar: se queda vacía con rastro y aviso, ReglaTraspasoConPrepagos; moverlo a la espejo, pendiente) · Vigilante diario de prepagos huérfanos (job prepagos-huerfanos L-V 7:20, GET api/Prepagos/Huerfanos; #849 no se enciende sin las medidas 1 y 2) · El prepago automático no se toca (Prepagos.Origen fuera del EDMX, Scripts/Prepagos_Origen.sql, 400 en el PUT; Nesto CanalesExternos debe mandar Origen) · Disparador opcional trgPrepagosProteger (sin lanzar; SESSION_CONTEXT para la API, orden de scripts) · Prepago en euros de cada pedido de Amazon para la diferencia de cambio (POST api/Prepagos/CanalExterno/Buscar, solo lectura, una consulta, hasta 500 ids y ventana de 12 meses, NoEncontrados/ConVariosPrepagos, 03/12/26) · Fecha de cobro en el Detalle del pedido de Nesto: siempre visible, editable solo a mano y sin facturar, el nuevo con la de hoy; la de un facturado, 400 en el PUT (ReglasFechaCobroPrepago.MotivoFacturado, PrepagoDTO.PuedeCambiarFechaCobro, 04/12/26)
- **[Correos posventa: recordatorio de reposición](docs/claude/correos-posventa.md)** (#532/#736: job de los jueves, grupo de control, conversión): Veredicto de la conversión y aviso aparte solo cuando hay algo que contar (ReglaVeredictoRecordatorioReposicion con Fisher exacto: SinDatos/TendenciaPositiva/MejoraClara/Contraproducente/SinEfecto/SinConcluir; ReglaDatosParaModeloReposicion 500/75/100; en el resumen y en GET …/Reposicion/Conversion; correo aparte al cambiar de estado, rastro en Modificaciones Tabla RecordatorioReposicionAviso, sin repetir en 30 días; conversión por defecto de 24 meses, 10/12/26) · % del grupo de control por parámetro RecordatorioReposicionPorcentajeControl (0-50, sin fila = 10; hash estable, subirlo no saca a nadie del control, 10/12/26)
- **[Plataforma: avisos, correos y ELMAH](docs/claude/plataforma-avisos.md)** (notificaciones urgentes, remitente de los correos, novedades, usuario y credenciales en ELMAH): Notificaciones urgentes #775 · Correos mandados a mano a nombre de quien los manda · Correos y WhatsApp a nombre de quien los manda #854 · Novedades por Id #495 · Novedades de una versión por la API, sin scripts de sa #890 (Scripts/PublicarNovedades.ps1) · Endpoints que no llevaban [Authorize] (PUT ParametrosUsuario y sus claves de permiso; crea la fila desde «(defecto)», incidencia 1481) · ELMAH: usuario (UserSyncHandler) y sin credenciales · Rastro de llamadas sin token (EnviarCorreoDomiciliacionDia, PUT ParametrosUsuario; PlantillaVentasController entero con [RastroSinToken], 02/12/26) · Medir de noche las consultas nuevas del día (POST api/Diagnostico/MedirConsultas con ensayo, GET …/Ultima; ELMAH «[Medición de consultas 01/12/26]», 01/12/26) · Clientes de la tienda (TNV) en PedidosVenta y PlantillaVentas: 403 salvo su pedido, su versión, CalcularPortes y su plantilla (filtro [CerradoAClientesTienda] / [AbiertoAClientesTienda], tabla acción por acción, NestoAPI#190, 01/12/26) · Bloque único de la app en los correos a clientes (BloqueAppCorreo, 09/12/26)
- **[Calidad: KPI del pedido perfecto](docs/claude/calidad-kpi.md)** (épica #914: definiciones de referencia, motivos y desde cuándo se evalúan, señales de calidad en dbo.CalidadEventos): Pedido perfecto, corte 1 (GET api/Calidad/PedidoPerfecto/Resumen y /Pedidos, solo lectura y en sombra) · Rectificativa, nota de entrega y copia partidos en EntregaIncompleta, FacturaRectificadaEntera/EnParte y TieneCopia (sin TieneRectificativaOAbono, 27/11/26) · Almacén, corte 2: indicadores por preparador de Ariadna (GET api/Calidad/Almacen/Resumen y /Detalle; FaltaEnPacking, paradas y lo que queda sin rastro) · Error de envío reclamado (ReenviadoSinCoste, CambiadoPorOtro, AbonadoSinReposicion; Calidad.DiasReclamacionEnvio; los dos indicadores oficiales por preparador y motivo 17 del pedido perfecto, 27/11/26) · Etiquetas con el packing incompleto por empaquetador · FaltaQueSiEstaba con el hueco de cada lectura (Issue914c) · Señales de calidad (RegistroCalidad.Apuntar, TiposEventoCalidad y dónde se apunta cada uno; NoEstabaEnSuHueco al cambiar de hueco) · Encuestas a clientes, corte E1 en sombra (gobernador, candidatas por evento, GET api/Calidad/Encuestas/Simulacion con comparar=30,45,60 y /Sombra; no envía nada) · Tablero de KPI con nota semanal (api/Calidad/Tablero: Mios, evolución, umbrales con histórico; job de los lunes; dbo.CalidadKpiSemanas/CalidadKpiUmbrales, Issue914t; semanas provisionales sin nota y entregas solo de Algete, EntregasIncompletas por vendedor y BultosDeMenosReparto, 30/11/26) · Correo semanal de calidad (solo al destinatario de Calidad.CorreoResumenSemanal, lunes 7:30, idempotente por Modificaciones; POST api/Calidad/ResumenSemanal/Enviar con ensayo; Issue914r) · Lecturas de más (señal LecturaDeMas informativa en el resumen de Almacén; medición nocturna por Hangfire de lo pasado: GET api/Calidad/Almacen/LecturasDeMas y POST …/Medir, dbo.CalidadLecturasDeMas con Scripts/Issue914l, domingos 1:10, 30/11/26) · Mediana del resto en la evolución (MedianaResto/DuenosResto en {kpi}/Semanas, ReglaMedianaResto, null con menos de 2 compañeros, sin consulta nueva, 03/12/26) · Encuestas, 04/12/26: intervalo según si contestó (60/30, freno de 90 tras 4 sin contestar; Calidad.EncuestasDiasEntreSinRespuesta), tope diario con motivo TopeDiario (Calidad.EncuestasTopeDiario, 150, mínimo 70) y cambio de vendedor a los 30 días y solo con contacto del nuevo (ReglaDiaCambioVendedor); nota obligatoria y comentario opcional para E2 · KPI de reparto por repartidor, no por almacén (tipo de dueño Repartidor, Scripts/Issue914u; 04/12/26) · Notas en español Mal/Regular/Bien/Excelente (NotaTexto/NotaProvisionalTexto aditivos, la clave POOR…FANTASTIC sigue; tira «M R B ★»; umbrales aprobados el 09/12/26) y KPI de códigos de barras por usuario de Ariadna (CodigosBarrasFabricante, CodigosBarrasInternos y CodigosBarrasProblemas a 28 días; «Dar de baja» ya no pisa Usuario/Fecha, rastro CodigoBarrasBaja en Modificaciones; «lectura de producto equivocado» en CodigosBarrasProblemas: LecturasNoCasadasAlmacen con el código dado de baja, un problema por código, activas solo en el Detalle, 09/12/26) · Encuestas, corte E2 sin enviar a nadie (09/12/26): enlace firmado sobre el núcleo del pase de la app (EnlaceFirmado), correo y push con una pregunta y Mal/Regular/Bien/Excelente, página pública /encuesta/{enlace} (nota idempotente, «contestada» = no dudosa), job calidad-encuestas-envio APAGADO (Calidad.EncuestasEnvio, push aparte con Calidad.EncuestasEnvioPush), ensayo a @nuevavision.es y GET api/Calidad/Encuestas/Resultados; Scripts/Issue914v sin lanzar
- **[Club de clientas Oro y Platino](docs/claude/club-oro-platino.md)** (épica #918, en vigor el 01/01/2027; nada automático, propone y aprueban Alberto o Manuel): Corte 1, la base APAGADA (09/12/26): compras de 12 meses sin aparatos (grupo APA, solo líneas de producto, empresas 1 y 3) sumando fichas equivalentes con titular estable, impagados (6 en 24 meses = propuesta de salida; uno sin liquidar más de 30 días = suspendida al momento), tablas dbo.Club* con Scripts/Issue918_ClubOroPlatino.sql (sin lanzar), parámetros Club.* en «(defecto)» (Club.Activo sin fila = apagado, Club.FechaVigor, Club.AprobadoresCalle/Telefono), EL punto de consulta IServicioClub.NivelVigente (caché, nunca lanza), job club-calculo 3:35 con foto y revisión trimestral/cierre, api/Club (Miembros, Propuestas, Aprobar/Rechazar, Excepciones con tope del 10 % y 409, Clientes, Vendedores, Foto/Calcular, Revision) · Corte 4, avisos de la API (job club-avisos L-V 9:10, zona de aviso, impagado antes de suspender, propuestas y cerca de Oro a quien aprueba; sin repetir por Modificaciones «ClubAviso»; GET api/Club/Avisos) · Login de la tienda: `nivelClub` null = no se sabe (apagado, antes de la fecha, sin tablas, fallo o más de 1,5 s, sin cliente) y "" solo sabido sin nivel (NivelVigenteClub.Sabido, 09/12/26) · La tienda (09/12/26): nivelClub ("" | "Oro" | "Platino") y clubSuspendido SIEMPRE presentes en GET api/Clientes/GetClientePorEmailNif (ClienteLoginDTO aditivo, NivelVigente con 1,5 s como mucho: si falla o tarda, sin nivel) y carga inicial GET api/Club/Tienda/Miembros (Dirección e Informática: ficha, titular, NIF normalizado, nivel y suspendida según la foto, con equivalentes; Vigente/VigenteDesde; medición «t») · Registro único de beneficios (10/12/26): dbo.ClubBeneficios sin CHECK de nivel ni de clave (vale para cualquier nivel futuro; Scripts/Issue918_ClubBeneficios.sql, sin lanzar), RegistroBeneficiosClub.Apuntar (idempotente por referencia, nunca lanza), POST/DELETE/GET api/Club/Beneficios (a mano, ensayo por defecto; Dirección, Informática y aprobadores; coste solo Dirección e Informática) y GET …/Beneficios/Resumen; «Mi club» un beneficio por clave sin contar dos veces los portes; tabla beneficio → dónde se concede → qué falta · «Mi club» de la app TNV (10/12/26): GET api/Club/MiClub con el cliente del token (Dirección/Informática con ?cliente=), lo que YA ha disfrutado en el año con total (núcleo NucleoBeneficiosClub + una ICalculoBeneficioClub por beneficio; hoy solo Portes de la tienda por el texto «GASTOS DE TRANSPORTE - CLUB …», el resto sin rastro y lo que haría falta), AvisoImpagado de usted, sin club = 200 EnVigor false, medición «v»

## Testing Notes

- Tests use FakeItEasy for mocking
- `InternalsVisibleTo` exposes internal classes to test assembly
- Test pattern: `[TestClass]` with `[TestMethod]` attributes
- Recent test additions: `GestorPreciosTests` for validation pipeline
- Controllers can be instantiated with mock `NVEntities` for testing

## Configuration

- Web API configuration in `App_Start/WebApiConfig.cs`:
  - JSON-only responses (XML removed)
  - Reference loop handling enabled
  - CORS commented out but available

- Connection strings in `Web.config`:
  - Main database connection (Entity Framework)
  - "NVIdentity" for ASP.NET Identity

Redondeo (`RoundingHelper`, AwayFromZero; `BaseImponible = ROUND(Bruto, 2) - ImporteDto`): ver `docs/claude/facturacion-contabilidad.md`.
Usuario de ELMAH con OWIN/JWT (`UserSyncHandler`; NO usar `TokenValidationParameters`) y ELMAH sin credenciales: ver `docs/claude/plataforma-avisos.md`.
