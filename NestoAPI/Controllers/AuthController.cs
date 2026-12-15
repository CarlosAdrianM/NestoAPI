// Usings necesarios
using NestoAPI.Infraestructure.Clientes;
using NestoAPI.Infraestructure.Clientes.AccesoApp;
using Microsoft.AspNet.Identity.Owin;
using Microsoft.Owin.Security;
using NestoAPI.Infraestructure;
using NestoAPI.Infraestructure.Seguridad;
using NestoAPI.Models;
using NestoAPI.Providers;
using System;
using System.Collections.Generic;
using System.Configuration;
using System.IdentityModel.Tokens.Jwt;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Mail;
using System.Runtime.Caching;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Threading.Tasks;
using System.Web;
using System.Web.Http;
using NestoAPI.Infraestructure.Clientes.Demostracion;


public class AuthController : ApiController
{
    private readonly string SecretKey = ConfigurationManager.AppSettings["as:AudienceSecret"];

    private readonly IGestorClientes _gestorClientes;
    private readonly IServicioCorreoElectronico _servicioCorreo;
    private const int ExpirationMinutes = 10;

    /// <summary>NestoAPI#427 (punto 4): antes 2 años.</summary>
    internal const int VENTANA_DIAS_REFRESCO_OAUTH = 30;
    private static readonly MemoryCache cache = MemoryCache.Default;
    private ApplicationUserManager _userManager = null;

    protected ApplicationUserManager UserManager
    {
        get
        {
            return _userManager ?? Request.GetOwinContext().GetUserManager<ApplicationUserManager>();
        }
    }

    public AuthController(IGestorClientes gestorClientes, IServicioCorreoElectronico servicioCorreo)
    {
        _gestorClientes = gestorClientes;
        _servicioCorreo = servicioCorreo;
    }

    // Costuras para los tests (NestoAPI#427): CrearJWTAsync consulta la BD para dos claims
    // (HasRecentPurchases y el nivel de precios). En producción son siempre ClienteHelper.
    internal Func<string, Task<bool>> ComprasRecientesAsync = ClienteHelper.ClienteConComprasRecientesAsync;
    internal Func<string, string, Task<PoliticaPreciosOcultos.NivelPrecios>> NivelPreciosAsync = ClienteHelper.NivelPreciosAsync;

    /// <summary>Reloj inyectable para los tests de la caducidad absoluta (#427).</summary>
    internal Func<DateTime> AhoraUtc = () => DateTime.UtcNow;

    private IServicioAccesoApp _servicioAccesoApp;

    /// <summary>
    /// App de clientes (09/12/26): el correo solo, el pase de acceso y la ayuda para entrar. Propiedad y no parámetro del constructor para no
    /// tocar la inyección (un segundo constructor confunde a la DI); sustituible en los tests.
    /// </summary>
    internal IServicioAccesoApp ServicioAccesoApp
    {
        get => _servicioAccesoApp ?? (_servicioAccesoApp = new ServicioAccesoApp(new RepositorioAccesoApp(), _gestorClientes, _servicioCorreo));
        set => _servicioAccesoApp = value;
    }

    /// <summary>La IP de quien llama (sustituible en los tests).</summary>
    internal Func<string> IpCliente;

    private string Ip() => IpCliente != null ? IpCliente() : LimitesAccesoApp.Ip(Request);

    private IHttpActionResult DemasiadasPeticiones()
        => Content((HttpStatusCode)429, new { Codigo = LimitesAccesoApp.CODIGO_DEMASIADAS, Message = LimitesAccesoApp.MENSAJE_DEMASIADAS });

    /// <summary>
    /// Pide el código de 6 cifras. App de clientes (09/12/26): el NIF pasa a ser OPCIONAL. Con el correo solo: si sus fichas vivas llevan a
    /// un único NIF, se manda el código (200 {tokenForValidation}); si llevan a varios, 409 {Codigo: "NIF_NECESARIO"}; si a ninguno, 401.
    /// Con tope: 5 por correo y hora y 30 por IP y hora (429 {Codigo: "DEMASIADAS_PETICIONES"}).
    /// </summary>
    [HttpPost]
    [Route("api/auth/request-code")]
    public async Task<IHttpActionResult> RequestCodeAsync(ClientValidationRequest request)
    {
        string email = request?.Email?.Trim();
        string nif = request?.NIF?.Trim();

        if (string.IsNullOrEmpty(email))
        {
            return BadRequest("Escriba su correo electrónico.");
        }

        if (!LimitesAccesoApp.CodigoPorIp.Permitir(Ip() ?? "(sin IP)") || !LimitesAccesoApp.CodigoPorEmail.Permitir(email))
        {
            return DemasiadasPeticiones();
        }

        if (string.IsNullOrEmpty(nif))
        {
            ResolucionNifPorEmail resolucion = await ServicioAccesoApp.ResolverNifPorEmail(email);
            if (resolucion.Estado == EstadoNifPorEmail.Varios)
            {
                return Content(HttpStatusCode.Conflict, new { Codigo = ReglaNifPorEmail.CODIGO_NIF_NECESARIO, Message = ReglaNifPorEmail.MENSAJE_NIF_NECESARIO });
            }
            if (resolucion.Estado != EstadoNifPorEmail.Unico)
            {
                return Unauthorized();
            }
            nif = resolucion.Nif;
        }

        // Validar si existe el cliente en la BBDD (con el NIF escrito o con el de su ficha: la misma búsqueda del inicio de sesión)
        string cliente = await BuscarCliente(email, nif);
        if (string.IsNullOrEmpty(cliente))
        {
            return Unauthorized();
        }

        // Cuenta de demostración (revisión de Apple, 15/12/26): el código es el fijo de secretos.config y no se manda ningún correo.
        // Todo lo demás, igual: topes, caducidad, 5 fallos y la comparación en tiempo constante de validate-code.
        bool demostracion = CuentaDemostracion.EsCorreoActivo(email);
        string codigo = demostracion ? CuentaDemostracion.CodigoFijo() : GenerarCodigo();
        if (codigo == null)
        {
            // Se ha apagado entre las dos lecturas: como cualquier otro correo
            demostracion = false;
            codigo = GenerarCodigo();
        }

        // Generar token de validación
        byte[] tokenBytes = new byte[32];
        using (RandomNumberGenerator rng = RandomNumberGenerator.Create())
        {
            rng.GetBytes(tokenBytes);
        }
        string tokenForValidation = Convert.ToBase64String(tokenBytes);

        // Guardar en caché
        var datos = new CodigoValidacionTemporal
        {
            Codigo = codigo,
            Expira = DateTime.UtcNow.AddMinutes(10),
            Email = email,
            NIF = nif
        };

        cache.Set(tokenForValidation, datos, DateTimeOffset.UtcNow.AddMinutes(10));


        if (demostracion)
        {
            return Ok(new
            {
                tokenForValidation
            });
        }

        // Enviar correo (app de clientes, 09/12/26: de usted y con el código en el asunto, que se ve sin abrirlo)
        MailMessage mail = new MailMessage(Constantes.Correos.TIENDA_ONLINE, email)
        {
            Subject = AsuntoCorreoCodigo(codigo),
            Body = CuerpoCorreoCodigo(codigo),
            IsBodyHtml = true,
            BodyEncoding = Encoding.UTF8,
            SubjectEncoding = Encoding.UTF8
        };

        bool enviado = _servicioCorreo.EnviarCorreoSMTP(mail);
        if (!enviado)
        {
            return InternalServerError(new Exception("No se pudo enviar el correo."));
        }

        // Devolver solo el token
        return Ok(new
        {
            tokenForValidation
        });
    }

    internal static string AsuntoCorreoCodigo(string codigo) => $"{codigo} es su código de Nueva Visión";

    internal static string CuerpoCorreoCodigo(string codigo) => $@"<html>
<body style=""font-family:Arial,Helvetica,sans-serif;font-size:15px;line-height:22px;"">
<p>Estimado cliente:</p>
<p>Este es su código para entrar en la app de Nueva Visión:</p>
<p style=""font-size:28px;line-height:36px;font-weight:bold;letter-spacing:4px;margin:16px 0;"">{codigo}</p>
<p>Escríbalo en la app. Caduca en {ExpirationMinutes} minutos.</p>
<p>Si no lo ha pedido usted, no tiene que hacer nada: sin el código nadie puede entrar.</p>
<p>Un saludo,<br>Nueva Visión</p>
</body>
</html>";

    [HttpPost]
    [Route("api/auth/validate-code")]
    public async Task<IHttpActionResult> ValidateCodeAsync([FromBody] CodigoValidacionModel model)
    {
        if (string.IsNullOrWhiteSpace(model.Email) ||
            string.IsNullOrWhiteSpace(model.Token) ||
            string.IsNullOrWhiteSpace(model.Codigo))
        {
            return BadRequest("Faltan datos obligatorios.");
        }

        if (!LimitesAccesoApp.ValidarPorIp.Permitir(Ip() ?? "(sin IP)"))
        {
            return DemasiadasPeticiones();
        }

        // Buscamos por clave el token recibido
        if (!(cache.Get(model.Token) is CodigoValidacionTemporal entry))
        {
            return Unauthorized(); // Token no encontrado o expirado
        }

        // Verificamos que coincidan email y código.
        // NestoAPI#428 (punto 5): el codigo se compara en TIEMPO CONSTANTE. Con Equals, el tiempo
        // de respuesta delata cuantos digitos se han acertado, y adivinarlo pasa de 900.000
        // intentos a unas decenas. El email no es un secreto y se compara normal.
        if (!entry.Email.Equals(model.Email?.Trim(), StringComparison.OrdinalIgnoreCase) ||
            !ComparacionSegura.SonIguales(entry.Codigo, model.Codigo?.Trim()))
        {
            // App de clientes (09/12/26): a los 5 fallos el código cae (hay que pedir otro): con el correo solo, probar códigos a ciegas
            // sería más fácil
            if (System.Threading.Interlocked.Increment(ref entry.Fallos) >= LimitesAccesoApp.FALLOS_POR_CODIGO)
            {
                _ = cache.Remove(model.Token);
            }
            return Unauthorized(); // Datos incorrectos
        }

        // Opcional: eliminar el código para que solo se use una vez
        _ = cache.Remove(model.Token);

        // Recuperamos el NIF del entry y volvemos a buscar el cliente para obtener el valor correcto
        string nif = entry.NIF;
        string cliente = await BuscarCliente(model.Email, nif);
        if (string.IsNullOrEmpty(cliente))
        {
            return Unauthorized();
        }

        // Crear claims del usuario (login nuevo: aquí empieza a contar la caducidad absoluta, #427)
        string tokenJwt = await CrearJWTAsync(entry.Email, nif, cliente, AhoraUtc());

        // App de clientes (09/12/26): «nif» aditivo; con el correo solo es el de la ficha resuelta al pedir el código
        return Ok(new
        {
            token = tokenJwt,
            nif
        });
    }

    /// <summary>
    /// App de clientes (09/12/26): entrar con el PASE de un enlace de correo (el referrer de Google Play, nv_pase). Anónimo. 200 {token, email,
    /// nif} con el MISMO JWT que validate-code; 401 {Codigo: PASE_NO_VALIDO | PASE_CADUCADO | PASE_USADO}. Un solo uso; la ficha tiene que
    /// seguir viva con ese correo y ese NIF; al cliente le llega un aviso de que se ha entrado con su enlace. Tope de 10 por IP y hora (429).
    /// Con el interruptor Clientes.PasesAccesoApp a «0» o sin la tabla, siempre PASE_NO_VALIDO.
    /// </summary>
    [AllowAnonymous]
    [HttpPost]
    [Route("api/auth/pase")]
    public async Task<IHttpActionResult> CanjearPaseAsync([FromBody] PaseAccesoRequest request)
    {
        string ip = Ip();
        if (!LimitesAccesoApp.PasePorIp.Permitir(ip ?? "(sin IP)"))
        {
            return DemasiadasPeticiones();
        }
        ResultadoCanjePase canje = await ServicioAccesoApp.CanjearPase(request?.Pase, ip);
        if (canje.Estado == EstadoPase.Valido && CuentaDemostracion.EsCorreoActivo(canje.Email))
        {
            // Cuenta de demostración: solo con el código fijo, nunca con un pase
            canje = new ResultadoCanjePase { Estado = EstadoPase.NoValido };
        }
        if (canje.Estado != EstadoPase.Valido)
        {
            return Content(HttpStatusCode.Unauthorized, new { Codigo = ReglaPaseAccesoApp.Codigo(canje.Estado), Message = ReglaPaseAccesoApp.Mensaje(canje.Estado) });
        }
        string token = await CrearJWTAsync(canje.Email, canje.Nif, canje.Cliente, AhoraUtc());
        return Ok(new
        {
            token,
            email = canje.Email,
            nif = canje.Nif
        });
    }

    /// <summary>
    /// App de clientes (09/12/26): «No consigo entrar». Anónimo y SIEMPRE 200 (no dice si el correo o el NIF existen). Si lo escrito lleva a una
    /// ficha, avisa a su vendedor de qué dato no coincide; si no, a la dirección de ParametrosUsuario «(defecto)» Clientes.AyudaAccesoAppCorreo
    /// (vacía = no se manda). El mismo aviso no se repite nunca (dbo.Modificaciones, Tabla AyudaAccesoApp). Tope de 5 por IP y hora.
    /// </summary>
    [AllowAnonymous]
    [HttpPost]
    [Route("api/auth/ayuda-acceso")]
    public async Task<IHttpActionResult> AyudaAccesoAsync([FromBody] SolicitudAyudaAccesoApp request)
    {
        // Cuenta de demostración: no se avisa a nadie
        if (!CuentaDemostracion.EsCorreoActivo(request?.Email) && LimitesAccesoApp.AyudaPorIp.Permitir(Ip() ?? "(sin IP)"))
        {
            await ServicioAccesoApp.AyudaAcceso(request);
        }
        return Ok(new { Message = MENSAJE_AYUDA_RECIBIDA });
    }

    internal const string MENSAJE_AYUDA_RECIBIDA = "Gracias. Hemos recibido su consulta y le ayudaremos a entrar lo antes posible.";


    [HttpPost]
    [Route("api/auth/token")]
    public async Task<IHttpActionResult> GetToken(CodigoValidacionRequest request)
    {
        string expectedPayloadPrefix = $"{request.Code}:{request.Email}:{request.NIF}:";

        for (int i = 0; i < ExpirationMinutes; i++)
        {
            long ticks = DateTime.UtcNow.AddMinutes(-i).Ticks;
            string fullPayload = $"{expectedPayloadPrefix}{ticks}";
            string expectedSignature = FirmarConHMAC(fullPayload, SecretKey);

            // NestoAPI#428 (punto 5): en tiempo constante, que esto es una firma HMAC.
            if (ComparacionSegura.SonIguales(expectedSignature, request.TokenForValidation))
            {
                // Recuperamos el cliente para el JWT
                string cliente = await BuscarCliente(request.Email, request.NIF);
                if (string.IsNullOrEmpty(cliente))
                {
                    return Unauthorized();
                }
                string token = await CrearJWTAsync(request.Email, request.NIF, cliente, AhoraUtc());
                return Ok(new { token });
            }
        }

        return Unauthorized();
    }


    /// <summary>
    /// Renueva el JWT de TiendasNuevaVision. La app lo llama con el token YA CADUCADO (es su
    /// mecanismo de renovación), así que la caducidad del token no se valida aquí: se validan
    /// la firma, una ventana desde que caducó de los mismos días que la caducidad absoluta
    /// (<see cref="PoliticaRefrescoToken.VentanaDesdeCaducidadVencida"/>; antes un mes fijo,
    /// cambiado por los registros de IIS de la app de clientes del 25/11/26) y, desde
    /// NestoAPI#427, la caducidad absoluta desde el login original y que la ficha del cliente
    /// siga viva en la BD.
    /// </summary>
    [HttpPost]
    [Route("api/auth/refreshToken")]
    public async Task<IHttpActionResult> RefreshToken()
    {
        if (Request.Headers.Authorization == null || string.IsNullOrEmpty(Request.Headers.Authorization.Parameter))
        {
            return Unauthorized();
        }

        string accessToken = Request.Headers.Authorization.Parameter;
        DateTime ahora = AhoraUtc();

        // NestoAPI#427: antes esto era ReadJwtToken, que SOLO parsea. Cualquiera podia
        // fabricarse un JWT con el cliente que quisiera y canjearlo aqui por uno autentico.
        // ValidarFirmaSinCaducidad comprueba firma, issuer y audiencia — pero NO la caducidad,
        // porque la app manda tokens caducados a proposito (ver el comentario del validador).
        JwtSecurityToken token = ValidadorJwt.ValidarFirmaSinCaducidad(accessToken);
        if (token == null)
        {
            return Unauthorized();
        }
        // Cuenta de demostración: con la cuenta apagada, un token con la marca no se renueva
        if (token.Claims.Any(c => c.Type == CuentaDemostracion.CLAIM) && !CuentaDemostracion.Activa())
        {
            return Unauthorized();
        }

        // Ventana desde que caducó el token: los mismos días que la caducidad absoluta (antes un
        // mes fijo, que echaba a quien no abría la app en un mes aunque su login fuera reciente;
        // app de clientes, registros de IIS 25/11/26).
        int diasMaximos = PoliticaRefrescoToken.DiasMaximos(
            PoliticaRefrescoToken.SETTING_DIAS_TIENDA, PoliticaRefrescoToken.DIAS_TIENDA_POR_DEFECTO);
        if (PoliticaRefrescoToken.VentanaDesdeCaducidadVencida(token.ValidTo, ahora, diasMaximos))
        {
            return Unauthorized();
        }

        string email = token.Claims.FirstOrDefault(c => c.Type == ClaimTypes.Email)?.Value;
        string nif = token.Claims.FirstOrDefault(c => c.Type == "nif")?.Value;
        string clienteDelToken = token.Claims.FirstOrDefault(c => c.Type == "cliente")?.Value;

        if (string.IsNullOrEmpty(email) || string.IsNullOrEmpty(nif) || string.IsNullOrEmpty(clienteDelToken))
        {
            return Unauthorized();
        }

        // NestoAPI#427 (punto 3): caducidad absoluta desde el login original. Un token sin
        // login_utc (emitido antes de este cambio) pasa UNA vez más y sale con login_utc = ahora,
        // para no echar a nadie que tenga la app abierta: ver PoliticaRefrescoToken.
        DateTime? login = PoliticaRefrescoToken.FechaLoginParaRefresco(token, ahora, diasMaximos);
        if (login == null)
        {
            return Unauthorized();
        }

        // NestoAPI#427 (punto 2): el cliente se revalida contra la BD en cada refresco, como en
        // validate-code y token. Una ficha que ya no existe o está anulada (#429) no renueva. Se
        // usa el cliente que dice la BD, como en un login nuevo.
        // Sin try/catch a propósito: si falla la BD es un 500 (y llega a ELMAH), no un 401 que
        // se confunda con una sesión caducada. Para la app nunca es peor que el 401 de antes
        // (cualquier fallo del refresco la lleva, como mucho, a identificarse), y así se ve.
        string cliente = await BuscarCliente(email, nif);
        if (string.IsNullOrEmpty(cliente))
        {
            return Unauthorized();
        }

        string newToken = await CrearJWTAsync(email, nif, cliente, login.Value);
        return Ok(new { token = newToken });
    }

    /// <summary>
    /// Refresca un token OAuth expirado (usado por NestoApp).
    /// Los tokens OAuth son generados por /oauth/token y tienen claims de Identity + vendedor.
    /// Se distinguen de tokens de clientes porque NO tienen claim "cliente".
    /// </summary>
    [HttpPost]
    [Route("api/auth/refreshOAuthToken")]
    public async Task<IHttpActionResult> RefreshOAuthToken()
    {
        if (Request.Headers.Authorization == null || string.IsNullOrEmpty(Request.Headers.Authorization.Parameter))
        {
            return Unauthorized();
        }

        string accessToken = Request.Headers.Authorization.Parameter;
        DateTime ahora = AhoraUtc();

        try
        {
            // NestoAPI#427: mismo agujero que en RefreshToken, y aqui el claim que se creia a
            // ciegas era el userName con el que se busca el usuario en Identity.
            JwtSecurityToken token = ValidadorJwt.ValidarFirmaSinCaducidad(accessToken);
            if (token == null)
            {
                return Unauthorized();
            }

            // NestoAPI#427 (punto 4): la ventana desde que caducó el token baja de 2 años
            // ("temporal") a 30 días. La NestoApp de hoy ya no llama aquí: renueva por
            // /oauth/token con refresh_token (#188); esto queda para versiones antiguas.
            if (token.ValidTo < ahora.AddDays(-VENTANA_DIAS_REFRESCO_OAUTH))
            {
                return Unauthorized();
            }

            // Detectar si es un token OAuth: NO tiene claim "cliente"
            string cliente = token.Claims.FirstOrDefault(c => c.Type == "cliente")?.Value;
            if (!string.IsNullOrEmpty(cliente))
            {
                // Es un token de cliente, no OAuth - redirigir al endpoint correcto
                return BadRequest("Este endpoint es solo para tokens OAuth. Use api/auth/refreshToken para tokens de clientes.");
            }

            // Extraer username del token (puede estar en Name o NameIdentifier)
            string userName = token.Claims.FirstOrDefault(c => c.Type == ClaimTypes.Name)?.Value
                ?? token.Claims.FirstOrDefault(c => c.Type == ClaimTypes.NameIdentifier)?.Value
                ?? token.Claims.FirstOrDefault(c => c.Type == "unique_name")?.Value;

            if (string.IsNullOrEmpty(userName))
            {
                return Unauthorized();
            }

            // NestoAPI#427 (punto 3): caducidad absoluta, con la misma transición que en
            // RefreshToken. Los tokens de /oauth/token no llevan login_utc, así que en estos el
            // reloj empieza en su primer paso por aquí (y como mucho dura los días de la setting).
            int diasMaximos = PoliticaRefrescoToken.DiasMaximos(
                PoliticaRefrescoToken.SETTING_DIAS_OAUTH, PoliticaRefrescoToken.DIAS_OAUTH_POR_DEFECTO);
            DateTime? login = PoliticaRefrescoToken.FechaLoginParaRefresco(token, ahora, diasMaximos);
            if (login == null)
            {
                return Unauthorized();
            }

            // Buscar usuario en Identity
            ApplicationUser user = await UserManager.FindByNameAsync(userName);
            if (user == null)
            {
                return Unauthorized();
            }

            // Regenerar el token con la misma lógica de CustomOAuthProvider
            string newToken = await CrearJWTParaOAuthAsync(user, login.Value);
            return Ok(new { token = newToken });
        }
        catch
        {
            return Unauthorized();
        }
    }

    [HttpPost]
    [Route("api/auth/windows-token")]
    public async Task<IHttpActionResult> GetWindowsToken()
    {
        // Debug para ver qué está pasando
        System.Diagnostics.Debug.WriteLine($"AuthType: {User.Identity.AuthenticationType}");
        System.Diagnostics.Debug.WriteLine($"IsAuthenticated: {User.Identity.IsAuthenticated}");
        System.Diagnostics.Debug.WriteLine($"Name: {User.Identity.Name}");

        // Si no está autenticado, hacer challenge
        if (!User.Identity.IsAuthenticated ||
            (User.Identity.AuthenticationType != "NTLM" && User.Identity.AuthenticationType != "Negotiate"))
        {
            var response = new HttpResponseMessage(HttpStatusCode.Unauthorized);
            response.Headers.Add("WWW-Authenticate", "Negotiate");
            response.Headers.Add("WWW-Authenticate", "NTLM");
            return ResponseMessage(response);
        }

        if (!(User.Identity is WindowsIdentity windowsIdentity))
        {
            return Unauthorized();
        }

        // Opcional: Verificar que pertenezca a un grupo específico de empleados
        var principal = new WindowsPrincipal(windowsIdentity);
        if (!principal.IsInRole("NUEVAVISION\\Usuarios del dominio"))
        {
            // Listar todos los grupos para debug
            foreach (var group in windowsIdentity.Groups)
            {
                try
                {
                    var sid = group.Translate(typeof(NTAccount));
                    System.Diagnostics.Debug.WriteLine($"Grupo: {sid}");
                }
                catch
                {
                    System.Diagnostics.Debug.WriteLine($"Grupo SID: {group}");
                }
            }
            return Unauthorized();
        }

        // Crear JWT para empleado
        string token = await CrearJWTParaEmpleadoAsync(windowsIdentity.Name);
        return Ok(new { token });
    }

    // NestoAPI#429 (punto 1): la validacion de la API key sale del cuerpo del metodo y pasa al
    // atributo, que FALLA EN CERRADO. La comprobacion de antes era `apiKey != _apiKeyPrestashop`
    // con el campo leido de configuracion: si la setting no estaba definida valia null, una
    // peticion sin cabecera dejaba apiKey a null, y null != null es falso — la validacion se
    // superaba y este endpoint, que emite JWT de cliente SALTANDOSE el codigo por correo, quedaba
    // abierto a internet. Como secretos.config no esta en control de versiones, bastaba un
    // despliegue con ese fichero mal copiado.
    /// <summary>
    /// SSO servidor-a-servidor para el módulo de vídeos de PrestaShop (commit b40d1f5, 13/10/25):
    /// emite un JWT de cliente SALTÁNDOSE el código por correo, porque quien llama es PrestaShop,
    /// que ya autenticó al cliente por su cuenta, y se identifica con la API key.
    ///
    /// <para><b>NO es un mecanismo de login de cara al usuario</b>, aunque el nombre lo sugiera:
    /// un login de usuario nuevo (el módulo de login por CIF, por ejemplo) va por
    /// request-code + validate-code, como TiendasNuevaVision. Escrito aquí porque el rodeo ya
    /// se dio una vez (NestoAPI#426).</para>
    ///
    /// <para>NestoAPI#426: devuelve, además del token, lo que el consumidor necesita sin tener
    /// que decodificar el JWT ni inventarse nada: la caducidad REAL (el módulo la hardcodeaba a
    /// 1 hora), el nombre del cliente y las compras recientes como bool. Los tres se leen del
    /// token/ficha recién emitidos, así que si algún día cambia ExpiresUtc en CrearJWTAsync,
    /// esto sigue diciendo la verdad.</para>
    /// </summary>
    [AllowAnonymous]
    [ApiKey("ApiKeyPrestashop", "X-API-KEY")]
    [HttpPost]
    [Route("api/auth/prestashop-login")]
    public async Task<IHttpActionResult> PrestashopLogin([FromBody] PrestashopLoginRequest request)
    {
        if (request == null || string.IsNullOrWhiteSpace(request.Email))
        {
            return BadRequest("Debe especificar el email.");
        }

        // Buscar cliente en base de datos (la ficha entera: el nombre viaja en la respuesta)
        ClienteDTO cliente = await _gestorClientes.BuscarClientePorEmailNif(request.Email, request.Nif);
        if (cliente is null || string.IsNullOrEmpty(cliente.cliente))
        {
            return Unauthorized();
        }

        // Generar el mismo token JWT que en los otros flujos
        string token = await CrearJWTAsync(request.Email, request.Nif, cliente.cliente, AhoraUtc());

        JwtSecurityToken emitido = new JwtSecurityTokenHandler().ReadJwtToken(token);
        return Ok(new
        {
            token,
            expiration = emitido.ValidTo,
            nombre = cliente.nombre,
            hasRecentPurchases = emitido.Claims.Any(c => c.Type == "HasRecentPurchases" && c.Value == "true")
        });
    }


    private async Task<string> BuscarCliente(string email, string nif)
    {
        ClienteDTO cliente = await _gestorClientes.BuscarClientePorEmailNif(email, nif);
        return !(cliente is null) && !string.IsNullOrEmpty(cliente.cliente) ? cliente.cliente : string.Empty;
    }

    /// <summary>
    /// NestoAPI#428 (punto 2): el codigo de 6 digitos que se manda por correo.
    ///
    /// Antes era `new Random().Next(100000, 999999)`. Un `new Random()` sin semilla en .NET
    /// Framework se siembra del reloj del sistema, con resolucion de unos 15 ms: dos codigos
    /// pedidos dentro del mismo tick salian IDENTICOS. Unas lineas mas arriba, en el mismo
    /// metodo, ya se usaba RandomNumberGenerator para el tokenForValidation.
    ///
    /// El bucle es RECHAZO POR SESGO, no un capricho: 2^32 no es multiplo de los 900.000 valores
    /// posibles, asi que un modulo a secas haria unos codigos mas probables que otros y le
    /// regalaria trabajo a quien los adivine. Se descartan los valores del ultimo tramo
    /// incompleto y se vuelve a tirar. Da una vuelta de mas muy de vez en cuando.
    /// </summary>
    private string GenerarCodigo()
    {
        const int minimo = 100000;
        const int total = 900000;   // de 100000 a 999999, ambos incluidos

        using (RandomNumberGenerator rng = RandomNumberGenerator.Create())
        {
            byte[] bytes = new byte[4];
            uint limite = uint.MaxValue - (uint.MaxValue % total);

            while (true)
            {
                rng.GetBytes(bytes);
                uint valor = BitConverter.ToUInt32(bytes, 0);
                if (valor < limite)
                {
                    return (minimo + (int)(valor % total)).ToString();
                }
            }
        }
    }

    private string FirmarConHMAC(string texto, string clave)
    {
        byte[] key = Encoding.UTF8.GetBytes(clave);
        using (HMACSHA256 hmac = new HMACSHA256(key))
        {
            byte[] bytes = Encoding.UTF8.GetBytes(texto);
            byte[] hash = hmac.ComputeHash(bytes);
            return Convert.ToBase64String(hash);
        }
    }

    /// <summary>
    /// Crea un JWT que incluye las claims: Email, NIF, Cliente y, si corresponde, HasRecentPurchases.
    /// </summary>
    /// <param name="email">Email del usuario</param>
    /// <param name="nif">NIF del usuario</param>
    /// <param name="cliente">Identificador o nombre del cliente</param>
    /// <returns>JWT string</returns>
    /// <param name="loginUtc">NestoAPI#427: fecha del login ORIGINAL (ahora en un login nuevo;
    /// la del token entrante en un refresco). Viaja en el claim login_utc.</param>
    private async Task<string> CrearJWTAsync(string email, string nif, string cliente, DateTime loginUtc)
    {
        // Construir claims
        List<Claim> claims = new List<Claim>
    {
        new Claim(ClaimTypes.NameIdentifier, email),
        new Claim(ClaimTypes.Email, email),
        new Claim(ClaimTypes.Name, email),
        new Claim("nif", nif),
        new Claim("cliente", cliente),
        new Claim(PoliticaRefrescoToken.CLAIM_LOGIN_UTC, PoliticaRefrescoToken.Escribir(loginUtc))
    };

        // Cuenta de demostración (revisión de Apple): la marca la pone SIEMPRE el servidor, también en el refresco
        bool demostracion = CuentaDemostracion.EsCorreoActivo(email);
        if (demostracion)
        {
            claims.Add(CuentaDemostracion.Marca());
        }

        // Verificar si tiene compras recientes y añadir el claim correspondiente. Cuenta de demostración: el revisor ve los vídeos reales
        // (diseño aprobado por Carlos 15/12/26), así que lo lleva siempre, sin consultar las compras.
        bool tieneComprasRecientes = demostracion || await ComprasRecientesAsync(cliente);
        if (tieneComprasRecientes)
        {
            claims.Add(new Claim("HasRecentPurchases", "true"));
        }

        // NestoAPI#446: la persona de contacto con cargo "Pedidos sin ver precios" (30) o "sin
        // ver descuentos" (31) lleva su nivel en el JWT; con él el servidor tapa lo que toque y
        // fuerza la forma de pago habitual. Con varios cargos para el mismo correo manda el más
        // restrictivo. Se recalcula en cada refresco: cambiar el cargo en Nesto surte efecto en una hora.
        PoliticaPreciosOcultos.NivelPrecios nivelPrecios = await NivelPreciosAsync(cliente, email);
        if (nivelPrecios != PoliticaPreciosOcultos.NivelPrecios.Completo)
        {
            claims.Add(new Claim(PoliticaPreciosOcultos.CLAIM_NIVEL_PRECIOS, nivelPrecios.ToString()));
        }

        // Crear la identidad especificando el AuthenticationType "JWT"
        ClaimsIdentity identity = new ClaimsIdentity(claims, "JWT");

        // Establecer propiedades de autenticación
        AuthenticationProperties props = new AuthenticationProperties
        {
            IssuedUtc = DateTime.UtcNow,
            ExpiresUtc = DateTime.UtcNow.AddHours(1)
        };

        // Crear el ticket de autenticación
        AuthenticationTicket ticket = new AuthenticationTicket(identity, props);

        // Utilizar el CustomJwtFormat para generar el token (se encarga de formatear el JWT)
        CustomJwtFormat jwtFormat = new CustomJwtFormat(ConfigurationManager.AppSettings["JwtIssuer"]);
        return jwtFormat.Protect(ticket);
    }

    /// <summary>
    /// Crea un JWT específico para empleados autenticados por Windows
    /// </summary>
    /// <param name="windowsUserName">Nombre del usuario de Windows (ej: DOMINIO\usuario)</param>
    /// <returns>JWT string</returns>
    private async Task<string> CrearJWTParaEmpleadoAsync(string windowsUserName)
    {
        try
        {
            var windowsIdentity = HttpContext.Current.User.Identity as WindowsIdentity;
            _ = new WindowsPrincipal(windowsIdentity);

            // Construir claims para empleado
            List<Claim> claims = new List<Claim>
        {
            new Claim(ClaimTypes.NameIdentifier, windowsUserName),
            new Claim(ClaimTypes.Name, windowsUserName),
            new Claim(ClaimTypes.AuthenticationMethod, "Windows"),
            new Claim("IsEmployee", "true"), // Claim específico para identificar empleados
            new Claim("HasRecentPurchases", "true") // Los empleados pueden ver todo
        };

            foreach (var group in windowsIdentity.Groups)
            {
                try
                {
                    var sid = group.Translate(typeof(NTAccount));
                    claims.Add(new Claim(ClaimTypes.Role, sid.ToString()));
                }
                catch { }
            }

            // Crear la identidad especificando el AuthenticationType "JWT"
            ClaimsIdentity identity = new ClaimsIdentity(claims, "JWT");

            // Establecer propiedades de autenticación (token más largo para empleados)
            AuthenticationProperties props = new AuthenticationProperties
            {
                IssuedUtc = DateTime.UtcNow,
                ExpiresUtc = DateTime.UtcNow.AddHours(8) // 8 horas para empleados
            };

            // Crear el ticket de autenticación
            AuthenticationTicket ticket = new AuthenticationTicket(identity, props);

            // Utilizar el CustomJwtFormat existente para generar el token
            CustomJwtFormat jwtFormat = new CustomJwtFormat(ConfigurationManager.AppSettings["JwtIssuer"]);
            return jwtFormat.Protect(ticket);
        }
        catch (Exception)
        {
            throw;
        }
    }

    /// <summary>
    /// Crea un JWT para usuarios OAuth (NestoApp).
    /// Replica la lógica de CustomOAuthProvider.GrantResourceOwnerCredentials.
    /// </summary>
    /// <param name="user">Usuario de Identity</param>
    /// <returns>JWT string</returns>
    private async Task<string> CrearJWTParaOAuthAsync(ApplicationUser user, DateTime loginUtc)
    {
        // Generar la identidad igual que en CustomOAuthProvider
        ClaimsIdentity oAuthIdentity = await user.GenerateUserIdentityAsync(UserManager, "JWT");

        // NestoAPI#427: la fecha del login original, para la caducidad absoluta del refresco
        oAuthIdentity.AddClaim(new Claim(PoliticaRefrescoToken.CLAIM_LOGIN_UTC, PoliticaRefrescoToken.Escribir(loginUtc)));

        // Añadir claims de vendedor si el usuario tiene uno asociado (Issue #70)
        try
        {
            ClaimsVendedorHelper.AñadirClaimsVendedor(oAuthIdentity, user.UserName);
        }
        catch (Exception)
        {
            // Si falla la búsqueda del vendedor, continuamos sin el claim
        }

        // Establecer propiedades de autenticación
        AuthenticationProperties props = new AuthenticationProperties
        {
            IssuedUtc = DateTime.UtcNow,
            ExpiresUtc = DateTime.UtcNow.AddDays(1) // Mismo tiempo que Startup.cs OAuthAuthorizationServerOptions
        };

        // Crear el ticket de autenticación
        AuthenticationTicket ticket = new AuthenticationTicket(oAuthIdentity, props);

        // Utilizar el CustomJwtFormat para generar el token
        CustomJwtFormat jwtFormat = new CustomJwtFormat(ConfigurationManager.AppSettings["JwtIssuer"]);
        return jwtFormat.Protect(ticket);
    }


    private class CodigoValidacionTemporal
    {
        /// <summary>Intentos fallidos con este token (campo para Interlocked).</summary>
        public int Fallos;
        public string Codigo { get; set; }
        public DateTime Expira { get; set; }
        public string Email { get; set; }
        public string NIF { get; set; }
    }

}

public class ClientValidationRequest
{
    public string Email { get; set; }
    public string NIF { get; set; }
}

public class CodigoValidacionRequest
{
    public string Email { get; set; }
    public string NIF { get; set; }
    public string Code { get; set; }
    public string TokenForValidation { get; set; }
}

public class CodigoValidacionModel
{
    public string Email { get; set; }
    public string Token { get; set; }
    public string Codigo { get; set; }
}

/// <summary>App de clientes (09/12/26): POST api/auth/pase.</summary>
public class PaseAccesoRequest
{
    public string Pase { get; set; }
}

public class PrestashopLoginRequest
{
    public string Email { get; set; }
    public string Nif { get; set; }
}