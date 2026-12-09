using NestoAPI.Models;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Net.Mail;
using System.Text;
using System.Threading.Tasks;
using System.Web;

namespace NestoAPI.Infraestructure.Clientes.AccesoApp
{
    public enum EstadoNifPorEmail
    {
        NoEncontrado,
        Unico,
        Varios
    }

    public class ResolucionNifPorEmail
    {
        public EstadoNifPorEmail Estado { get; set; }
        /// <summary>Con <see cref="EstadoNifPorEmail.Unico"/>: el NIF tal cual está en la ficha (el que va al JWT).</summary>
        public string Nif { get; set; }
    }

    /// <summary>
    /// App de clientes (09/12/26): POST api/auth/request-code con el correo SOLO. LA REGLA (pura): las fichas vivas de ese correo llevan a UN
    /// NIF (normalizado, como el inicio de sesión) → se manda el código; a varios → hay que pedir el NIF; a ninguno → 401. Las fichas sin NIF
    /// no cuentan (con ellas el inicio de sesión no encuentra nada).
    /// </summary>
    public static class ReglaNifPorEmail
    {
        public const string CODIGO_NIF_NECESARIO = "NIF_NECESARIO";
        public const string MENSAJE_NIF_NECESARIO = "Ese correo está en varias fichas. Escriba también su NIF o CIF.";

        public static ResolucionNifPorEmail Resolver(IEnumerable<FichaAccesoApp> fichas)
        {
            List<FichaAccesoApp> conNif = (fichas ?? Enumerable.Empty<FichaAccesoApp>())
                .Where(f => f != null && ServicioGestorClientes.NormalizarNif(f.Nif).Length > 0).ToList();
            List<string> distintos = conNif.Select(f => ServicioGestorClientes.NormalizarNif(f.Nif)).Distinct().ToList();
            if (distintos.Count == 0)
            {
                return new ResolucionNifPorEmail { Estado = EstadoNifPorEmail.NoEncontrado };
            }
            if (distintos.Count > 1)
            {
                return new ResolucionNifPorEmail { Estado = EstadoNifPorEmail.Varios };
            }
            FichaAccesoApp elegida = conNif.OrderByDescending(f => f.ClientePrincipal).ThenBy(f => f.Cliente).ThenBy(f => f.Contacto).First();
            return new ResolucionNifPorEmail { Estado = EstadoNifPorEmail.Unico, Nif = elegida.Nif.Trim() };
        }
    }

    /// <summary>
    /// App de clientes (09/12/26): tope de peticiones de los endpoints anónimos de acceso (request-code, validate-code, pase, ayuda-acceso).
    /// En memoria y por proceso (si se recicla el pool empieza de cero), ventana deslizante, como <c>LimitadorEnviosFacturasCliente</c>.
    /// Basta para que nadie use la API para mandar correos sin parar ni para probar códigos o pases a ciegas.
    /// </summary>
    public class LimitadorPeticiones
    {
        private const int CLAVES_ANTES_DE_PURGAR = 5000;
        private readonly ConcurrentDictionary<string, Queue<DateTime>> peticiones =
            new ConcurrentDictionary<string, Queue<DateTime>>(StringComparer.OrdinalIgnoreCase);

        public LimitadorPeticiones(int maximo, TimeSpan ventana)
        {
            Maximo = maximo;
            Ventana = ventana;
        }

        public int Maximo { get; }
        public TimeSpan Ventana { get; }

        /// <summary>Para los tests: la hora que se toma como «ahora».</summary>
        internal static Func<DateTime> Ahora { get; set; } = () => DateTime.UtcNow;

        /// <summary>Apunta una petición de esa clave si no ha llegado al tope. False si ya ha llegado (y entonces no la apunta).</summary>
        public bool Permitir(string clave)
        {
            DateTime ahora = Ahora();
            if (peticiones.Count > CLAVES_ANTES_DE_PURGAR)
            {
                Purgar(ahora);
            }
            Queue<DateTime> cola = peticiones.GetOrAdd(clave?.Trim() ?? string.Empty, _ => new Queue<DateTime>());
            lock (cola)
            {
                while (cola.Count > 0 && ahora - cola.Peek() >= Ventana)
                {
                    _ = cola.Dequeue();
                }
                if (cola.Count >= Maximo)
                {
                    return false;
                }
                cola.Enqueue(ahora);
                return true;
            }
        }

        private void Purgar(DateTime ahora)
        {
            foreach (KeyValuePair<string, Queue<DateTime>> par in peticiones)
            {
                lock (par.Value)
                {
                    if (par.Value.Count == 0 || ahora - par.Value.Last() >= Ventana)
                    {
                        _ = peticiones.TryRemove(par.Key, out _);
                    }
                }
            }
        }

        /// <summary>Para los tests.</summary>
        internal void Reiniciar() => peticiones.Clear();
    }

    /// <summary>Los topes de cada endpoint de acceso (una instancia por proceso).</summary>
    public static class LimitesAccesoApp
    {
        public const string CODIGO_DEMASIADAS = "DEMASIADAS_PETICIONES";
        public const string MENSAJE_DEMASIADAS = "Ha hecho demasiados intentos. Espere unos minutos y vuelva a probar.";

        /// <summary>request-code: 5 códigos por correo y hora.</summary>
        public static readonly LimitadorPeticiones CodigoPorEmail = new LimitadorPeticiones(5, TimeSpan.FromHours(1));
        /// <summary>request-code: 30 por IP y hora (una tienda con varios móviles cabe de sobra).</summary>
        public static readonly LimitadorPeticiones CodigoPorIp = new LimitadorPeticiones(30, TimeSpan.FromHours(1));
        /// <summary>validate-code: 60 intentos por IP y hora (además, cada código cae a los 5 fallos).</summary>
        public static readonly LimitadorPeticiones ValidarPorIp = new LimitadorPeticiones(60, TimeSpan.FromHours(1));
        /// <summary>pase: 10 por IP y hora.</summary>
        public static readonly LimitadorPeticiones PasePorIp = new LimitadorPeticiones(10, TimeSpan.FromHours(1));
        /// <summary>ayuda-acceso: 5 por IP y hora.</summary>
        public static readonly LimitadorPeticiones AyudaPorIp = new LimitadorPeticiones(5, TimeSpan.FromHours(1));

        /// <summary>Fallos con un mismo tokenForValidation antes de anularlo (hay que pedir otro código).</summary>
        public const int FALLOS_POR_CODIGO = 5;

        internal static void ReiniciarTodos()
        {
            CodigoPorEmail.Reiniciar();
            CodigoPorIp.Reiniciar();
            ValidarPorIp.Reiniciar();
            PasePorIp.Reiniciar();
            AyudaPorIp.Reiniciar();
            LimitadorPeticiones.Ahora = () => DateTime.UtcNow;
        }

        /// <summary>La IP de quien llama (X-Forwarded-For si lo hay, como RastroLlamadasSinToken). Null si no se sabe.</summary>
        public static string Ip(HttpRequestMessage request)
        {
            if (request == null)
            {
                return null;
            }
            if (request.Properties.TryGetValue("MS_HttpContext", out object contexto) && contexto is HttpContextBase http)
            {
                string reenviada = http.Request?.Headers?["X-Forwarded-For"];
                if (!string.IsNullOrWhiteSpace(reenviada))
                {
                    return reenviada.Split(',').First().Trim();
                }
                return http.Request?.UserHostAddress;
            }
            return null;
        }
    }

    public class ResultadoCanjePase
    {
        public EstadoPase Estado { get; set; }
        public string Email { get; set; }
        public string Nif { get; set; }
        public string Cliente { get; set; }
    }

    /// <summary>POST api/auth/ayuda-acceso: lo que escribió el cliente en la pantalla de «No consigo entrar».</summary>
    public class SolicitudAyudaAccesoApp
    {
        public string Email { get; set; }
        public string NIF { get; set; }
        public string Telefono { get; set; }
        public string Nombre { get; set; }
    }

    /// <summary>Qué se hace con una petición de ayuda: a quién se manda y qué se le dice.</summary>
    public class DiagnosticoAyudaAccesoApp
    {
        /// <summary>La ficha a la que lleva el correo o el NIF (null si ninguna: va a la dirección general).</summary>
        public FichaAccesoApp Ficha { get; set; }
        /// <summary>Qué dato no casa (o que todo casa), para quien lo atiende.</summary>
        public string QueNoCoincide { get; set; }
        /// <summary>La clave con la que no se repite el aviso (dbo.Modificaciones, Tabla AyudaAccesoApp).</summary>
        public string Clave { get; set; }
    }

    /// <summary>App de clientes (09/12/26): ayuda para entrar. LA REGLA (pura): a qué ficha lleva lo escrito y qué dato no coincide.</summary>
    public static class ReglaAyudaAccesoApp
    {
        public const int LARGO_MAXIMO = 100;

        public static string Limpio(string texto)
        {
            if (string.IsNullOrWhiteSpace(texto))
            {
                return null;
            }
            string limpio = new string(texto.Trim().Where(c => !char.IsControl(c)).ToArray());
            return limpio.Length > LARGO_MAXIMO ? limpio.Substring(0, LARGO_MAXIMO) : limpio;
        }

        public static bool TieneAlgo(SolicitudAyudaAccesoApp s)
            => s != null && (Limpio(s.Email) != null || Limpio(s.NIF) != null || Limpio(s.Telefono) != null);

        /// <param name="porEmail">Las fichas vivas con ese correo en una persona de contacto.</param>
        /// <param name="porNif">Las fichas vivas candidatas por NIF (se comparan normalizadas aquí).</param>
        public static DiagnosticoAyudaAccesoApp Diagnosticar(SolicitudAyudaAccesoApp s, IList<FichaAccesoApp> porEmail, IList<FichaAccesoApp> porNif)
        {
            string email = Limpio(s?.Email);
            string nifEscrito = Limpio(s?.NIF);
            string nif = ServicioGestorClientes.NormalizarNif(nifEscrito);
            List<FichaAccesoApp> deEmail = (porEmail ?? new List<FichaAccesoApp>()).Where(f => f != null).ToList();
            List<FichaAccesoApp> deNif = nif.Length == 0
                ? new List<FichaAccesoApp>()
                : (porNif ?? new List<FichaAccesoApp>()).Where(f => f != null && ServicioGestorClientes.NormalizarNif(f.Nif) == nif).ToList();

            var d = new DiagnosticoAyudaAccesoApp
            {
                Clave = string.Join("|", (email ?? string.Empty).ToLowerInvariant(), nif,
                    new string((Limpio(s?.Telefono) ?? string.Empty).Where(char.IsDigit).ToArray()))
            };

            if (deEmail.Any())
            {
                FichaAccesoApp conSuNif = nif.Length == 0 ? null : deEmail.FirstOrDefault(f => ServicioGestorClientes.NormalizarNif(f.Nif) == nif);
                d.Ficha = conSuNif ?? Primera(deEmail);
                if (conSuNif != null)
                {
                    d.QueNoCoincide = $"El correo y el NIF coinciden con la ficha {Nombre(d.Ficha)}: con ellos debería poder entrar. " +
                        "Puede que no le llegue el código (correo no deseado) o que lo escriba mal.";
                }
                else if (nif.Length == 0)
                {
                    d.QueNoCoincide = $"El correo está en la ficha {Nombre(d.Ficha)} (NIF {d.Ficha.Nif}); no ha escrito NIF.";
                }
                else
                {
                    d.QueNoCoincide = $"El correo está en la ficha {Nombre(d.Ficha)}, pero el NIF que ha escrito ({nifEscrito}) no es el de la ficha ({d.Ficha.Nif}).";
                }
            }
            else if (deNif.Any())
            {
                d.Ficha = Primera(deNif);
                string correos = string.IsNullOrWhiteSpace(d.Ficha.Correos) ? "ninguno" : d.Ficha.Correos;
                d.QueNoCoincide = email == null
                    ? $"El NIF es de la ficha {Nombre(d.Ficha)}; no ha escrito correo. Correos de esa ficha: {correos}."
                    : $"El NIF es de la ficha {Nombre(d.Ficha)}, pero el correo que ha escrito ({email}) no está en ninguna persona de contacto de esa ficha. " +
                      $"Correos de la ficha: {correos}.";
            }
            else
            {
                d.QueNoCoincide = "Ni el correo ni el NIF que ha escrito están en ninguna ficha de alta.";
            }
            if (d.Ficha != null)
            {
                d.Clave = d.Ficha.Cliente + "|" + d.Clave;
            }
            return d;
        }

        public static string Asunto(DiagnosticoAyudaAccesoApp d)
            => d.Ficha == null
                ? "Un cliente no consigue entrar en la app (sin ficha)"
                : $"El cliente {d.Ficha.Cliente} no consigue entrar en la app";

        public static string Cuerpo(SolicitudAyudaAccesoApp s, DiagnosticoAyudaAccesoApp d)
        {
            var c = new StringBuilder();
            _ = c.AppendLine("Alguien ha pedido ayuda para entrar en la app de clientes de Nueva Visión.");
            _ = c.AppendLine();
            _ = c.AppendLine("Lo que ha escrito:");
            _ = c.AppendLine("  Nombre: " + (Limpio(s?.Nombre) ?? "(vacío)"));
            _ = c.AppendLine("  Correo: " + (Limpio(s?.Email) ?? "(vacío)"));
            _ = c.AppendLine("  NIF/CIF: " + (Limpio(s?.NIF) ?? "(vacío)"));
            _ = c.AppendLine("  Teléfono: " + (Limpio(s?.Telefono) ?? "(vacío)"));
            _ = c.AppendLine();
            _ = c.AppendLine("Qué no coincide:");
            _ = c.AppendLine("  " + d.QueNoCoincide);
            _ = c.AppendLine();
            _ = c.AppendLine(d.Ficha == null
                ? "Si es cliente, corrija su ficha (correo de una persona de contacto y NIF) o llámele para ayudarle a entrar."
                : $"Ficha: cliente {d.Ficha.Cliente}/{d.Ficha.Contacto}, vendedor {d.Ficha.Vendedor}. Si hay que corregir el correo o el NIF de la ficha, " +
                  "hágalo en Nesto y avísele; si no, llámele para ayudarle a entrar.");
            _ = c.AppendLine("Este aviso no se repite aunque vuelva a pedir ayuda con los mismos datos.");
            return c.ToString();
        }

        private static FichaAccesoApp Primera(IEnumerable<FichaAccesoApp> fichas)
            => fichas.OrderByDescending(f => f.ClientePrincipal).ThenBy(f => f.Cliente).ThenBy(f => f.Contacto).First();

        private static string Nombre(FichaAccesoApp f) => $"{f.Cliente}/{f.Contacto} ({f.Nombre})";
    }

    public interface IServicioAccesoApp
    {
        Task<ResolucionNifPorEmail> ResolverNifPorEmail(string email);
        Task<ResultadoCanjePase> CanjearPase(string pase, string ip);
        /// <summary>Nunca lanza: lo que falle va a ELMAH.</summary>
        Task AyudaAcceso(SolicitudAyudaAccesoApp solicitud);
    }

    /// <summary>App de clientes (09/12/26): el correo solo, el pase de acceso y la ayuda para entrar.</summary>
    public class ServicioAccesoApp : IServicioAccesoApp
    {
        public const string ASUNTO_AVISO_INICIO = "Se ha iniciado sesión en la app de Nueva Visión";
        public const string USUARIO_RASTRO = "App de clientes";
        /// <summary>«Nunca repetir el mismo aviso»: se mira desde siempre.</summary>
        internal static readonly DateTime DESDE_SIEMPRE = new DateTime(2026, 1, 1);

        private readonly IRepositorioAccesoApp repositorio;
        private readonly IGestorClientes gestorClientes;
        private readonly IServicioCorreoElectronico correo;
        private readonly Func<bool> pasesEncendidos;
        private readonly Func<byte[]> secreto;
        private readonly Func<DateTime> ahora;

        public ServicioAccesoApp(IRepositorioAccesoApp repositorio, IGestorClientes gestorClientes, IServicioCorreoElectronico correo,
            Func<bool> pasesEncendidos = null, Func<byte[]> secreto = null, Func<DateTime> ahora = null)
        {
            this.repositorio = repositorio ?? throw new ArgumentNullException(nameof(repositorio));
            this.gestorClientes = gestorClientes;
            this.correo = correo;
            this.pasesEncendidos = pasesEncendidos ?? InterruptorPasesAccesoApp.Encendido;
            this.secreto = secreto ?? PaseAccesoApp.Secreto;
            this.ahora = ahora ?? (() => DateTime.Now);
        }

        public async Task<ResolucionNifPorEmail> ResolverNifPorEmail(string email)
            => ReglaNifPorEmail.Resolver(await repositorio.FichasPorEmail(email).ConfigureAwait(false));

        public async Task<ResultadoCanjePase> CanjearPase(string pase, string ip)
        {
            var noValido = new ResultadoCanjePase { Estado = EstadoPase.NoValido };
            if (!pasesEncendidos() || !PaseAccesoApp.Leer(pase, secreto(), out string huella) || !repositorio.TablaPasesExiste())
            {
                return noValido;
            }
            DateTime momento = ahora();
            PaseGuardado guardado = await repositorio.LeerPase(huella).ConfigureAwait(false);
            EstadoPase estado = ReglaPaseAccesoApp.Evaluar(guardado, momento);
            if (estado != EstadoPase.Valido)
            {
                return new ResultadoCanjePase { Estado = estado };
            }
            // La ficha sigue viva, el correo sigue siendo suyo y el NIF no ha cambiado: la misma búsqueda que el inicio de sesión
            ClienteDTO ficha = await gestorClientes.BuscarClientePorEmailNif(guardado.Correo, guardado.Nif).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(ficha?.cliente) || !string.Equals(ficha.cliente.Trim(), guardado.Cliente?.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                return noValido;
            }
            // Un solo uso: de dos canjes a la vez solo uno marca la fila
            if (!await repositorio.MarcarUsado(huella, momento, ip).ConfigureAwait(false))
            {
                return new ResultadoCanjePase { Estado = EstadoPase.Usado };
            }
            AvisarInicioDeSesion(guardado.Correo, momento);
            return new ResultadoCanjePase { Estado = EstadoPase.Valido, Email = guardado.Correo, Nif = guardado.Nif, Cliente = ficha.cliente.Trim() };
        }

        /// <summary>El correo sobrio al cliente cuando se entra con su enlace (los correos se reenvían: que sepa si no ha sido él).</summary>
        internal static string CuerpoAvisoInicio(DateTime momento)
            => "<p>Estimado cliente:</p>" +
               $"<p>Se ha iniciado sesión en la app de Nueva Visión con su enlace de acceso el {momento:dd/MM/yyyy} a las {momento:HH:mm}.</p>" +
               "<p>Si ha sido usted, no tiene que hacer nada. <strong>Si no ha sido usted, avísenos</strong> respondiendo a este correo.</p>" +
               "<p>Un saludo,<br>Nueva Visión</p>";

        private void AvisarInicioDeSesion(string para, DateTime momento)
        {
            try
            {
                using (var mail = new MailMessage())
                {
                    mail.From = new MailAddress(Constantes.Correos.TIENDA_ONLINE, "Nueva Visión");
                    mail.To.Add(para.Trim());
                    mail.Subject = ASUNTO_AVISO_INICIO;
                    mail.Body = CuerpoAvisoInicio(momento);
                    mail.IsBodyHtml = true;
                    mail.BodyEncoding = Encoding.UTF8;
                    mail.SubjectEncoding = Encoding.UTF8;
                    if (correo?.EnviarCorreoSMTP(mail) != true)
                    {
                        Registrar(new Exception($"[Pase de la app] No ha salido el aviso de inicio de sesión a {para}."));
                    }
                }
            }
            catch (Exception ex)
            {
                Registrar(new Exception($"[Pase de la app] No ha salido el aviso de inicio de sesión a {para}: {ex.Message}", ex));
            }
        }

        public async Task AyudaAcceso(SolicitudAyudaAccesoApp solicitud)
        {
            try
            {
                if (!ReglaAyudaAccesoApp.TieneAlgo(solicitud))
                {
                    return;
                }
                string email = ReglaAyudaAccesoApp.Limpio(solicitud.Email);
                string nif = ServicioGestorClientes.NormalizarNif(ReglaAyudaAccesoApp.Limpio(solicitud.NIF));
                List<FichaAccesoApp> porEmail = email == null ? new List<FichaAccesoApp>() : await repositorio.FichasPorEmail(email).ConfigureAwait(false);
                List<FichaAccesoApp> porNif = nif.Length == 0 ? new List<FichaAccesoApp>() : await repositorio.FichasPorNif(nif).ConfigureAwait(false);
                DiagnosticoAyudaAccesoApp d = ReglaAyudaAccesoApp.Diagnosticar(solicitud, porEmail, porNif);

                if (await repositorio.AvisoAyudaYaEnviado(d.Clave, DESDE_SIEMPRE).ConfigureAwait(false))
                {
                    return; // nunca el mismo aviso dos veces
                }
                string destino = null;
                if (d.Ficha != null)
                {
                    destino = await repositorio.CorreoVendedor(Constantes.Empresas.EMPRESA_POR_DEFECTO, d.Ficha.Vendedor).ConfigureAwait(false);
                }
                if (string.IsNullOrWhiteSpace(destino))
                {
                    destino = repositorio.CorreoAyudaSinFicha();
                }
                if (string.IsNullOrWhiteSpace(destino) || !PlantillaBloqueApp.Direcciones(destino).Any())
                {
                    return; // sin dirección general configurada: no se manda (Clientes.AyudaAccesoAppCorreo vacío)
                }
                using (var mail = new MailMessage())
                {
                    mail.From = new MailAddress(Constantes.Correos.TIENDA_ONLINE, "App de clientes");
                    foreach (string d1 in PlantillaBloqueApp.Direcciones(destino))
                    {
                        mail.To.Add(d1);
                    }
                    if (email != null)
                    {
                        try
                        {
                            mail.ReplyToList.Add(new MailAddress(email));
                        }
                        catch (FormatException)
                        {
                            // mal escrito: sin responder-a
                        }
                    }
                    mail.Subject = ReglaAyudaAccesoApp.Asunto(d);
                    mail.Body = ReglaAyudaAccesoApp.Cuerpo(solicitud, d);
                    mail.IsBodyHtml = false;
                    mail.BodyEncoding = Encoding.UTF8;
                    mail.SubjectEncoding = Encoding.UTF8;
                    if (correo?.EnviarCorreoSMTP(mail) != true)
                    {
                        Registrar(new Exception($"[Ayuda para entrar en la app] No ha salido el aviso a {destino}."));
                        return;
                    }
                }
                await repositorio.ApuntarAvisoAyuda(d.Clave, destino).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Registrar(new Exception("[Ayuda para entrar en la app] " + ex.Message, ex));
            }
        }

        private static void Registrar(Exception ex)
        {
            try
            {
                ElmahHelper.Log(ex);
            }
            catch
            {
                // sin ELMAH (tests): nada
            }
        }
    }
}
