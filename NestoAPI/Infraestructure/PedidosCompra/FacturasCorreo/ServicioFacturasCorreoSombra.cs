using NestoAPI.Infraestructure.PedidosCompra.CorreosSeguimiento;
using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Configuration;
using System.Linq;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.PedidosCompra.FacturasCorreo
{
    /// <summary>Cómo ha ido una lectura.</summary>
    public static class EstadosLecturaFacturasCorreo
    {
        public const string LEIDO = "Leido";
        public const string APAGADO = "Apagado";
        public const string SIN_BUZON = "SinBuzon";
        public const string SIN_TABLA = "SinTabla";
        public const string ERROR_BUZON = "ErrorBuzon";
    }

    public class ResultadoLecturaFacturasCorreo
    {
        public string Estado { get; set; }
        public string Mensaje { get; set; }
        public int Dias { get; set; }
        public int CorreosLeidos { get; set; }
        public int CorreosConAdjuntos { get; set; }
        public int AdjuntosNuevos { get; set; }
        public int AdjuntosYaVistos { get; set; }
        /// <summary>Imágenes incrustadas (firmas): se reconocen como NoEsFactura y no se apuntan.</summary>
        public int Incrustados { get; set; }
        public int CorreosFallidos { get; set; }
        public Dictionary<string, int> NuevosPorCerteza { get; set; } = new Dictionary<string, int>();
        public List<string> Errores { get; set; } = new List<string>();
    }

    /// <summary>Respuesta de GET api/FacturasProveedor/Correo/Sombra.</summary>
    public class RespuestaFacturasCorreoSombraDTO
    {
        /// <summary>«Ok» o «SinTabla».</summary>
        public string Estado { get; set; }
        public string Mensaje { get; set; }
        /// <summary>El job está encendido (Compras.FacturasCorreoSombra = «1»).</summary>
        public bool Encendido { get; set; }
        public int Dias { get; set; }
        public int Total { get; set; }
        public Dictionary<string, int> PorCerteza { get; set; } = new Dictionary<string, int>();
        public List<FilaFacturaCorreoSombra> Filas { get; set; } = new List<FilaFacturaCorreoSombra>();
    }

    /// <summary>
    /// Documentos de proveedor, corte 2 (Carlos 10/12/26): lee el buzón de Compras (el MISMO lector de Graph y las mismas claves que los
    /// correos de seguimiento #857, por fechas y sin tocar su delta), reconoce cada adjunto con <see cref="ReglaFacturaCorreo"/> y lo apunta
    /// en dbo.ComprasFacturasCorreoSombra. Esta clase no adjunta (eso es <see cref="ServicioAdjuntarFacturasCorreo"/>, corte 3), no sube al blob, no toca PedidosCompraAdjuntos ni nada de negocio. Nunca lanza.
    /// </summary>
    public class ServicioFacturasCorreoSombra
    {
        public const string CLAVE_INTERRUPTOR = "Compras.FacturasCorreoSombra";
        public const string USUARIO_DEFECTO = "(defecto)";
        public const string ETIQUETA = "[Facturas de compras en sombra]";
        public const int MAXIMO_PAGINAS = 40;
        public const int MAXIMO_PDFS = 5;
        public const int LONGITUD_ASUNTO = 200;
        public const int LONGITUD_MOTIVOS = 2000;
        public const string MENSAJE_SIN_TABLA = "Falta dbo.ComprasFacturasCorreoSombra (Scripts/DocumentosProveedor_FacturasCorreoSombra.sql): no se lee nada.";

        private readonly ILectorBuzonCompras lector;
        private readonly ILectorTextoPdf lectorPdf;
        private readonly IRepositorioFacturasCorreoSombra repositorio;
        private readonly Func<string> leerInterruptor;
        private readonly Action<Exception> registrar;
        private readonly Func<DateTime> ahora;

        public ServicioFacturasCorreoSombra(ILectorBuzonCompras lector, ILectorTextoPdf lectorPdf, IRepositorioFacturasCorreoSombra repositorio,
            Func<string> leerInterruptor, Action<Exception> registrar = null, Func<DateTime> ahora = null)
        {
            this.lector = lector;
            this.lectorPdf = lectorPdf ?? new LectorTextoPdfPig();
            this.repositorio = repositorio ?? throw new ArgumentNullException(nameof(repositorio));
            this.leerInterruptor = leerInterruptor ?? (() => null);
            this.registrar = registrar ?? (_ => { });
            this.ahora = ahora ?? (() => DateTime.Now);
        }

        /// <summary>Compras, Administración, Dirección e Informática (los que ven el ámbito «Compras» por las reglas fijas).</summary>
        public static bool PuedeVer(IPrincipal principal) =>
            principal != null && ReglaAmbitoDocumento.PuedeVer(UsuarioDocumentos.Desde(principal), AmbitosDocumento.COMPRAS, null);

        /// <summary>Solo «1» enciende el job; sin fila o si no se puede leer, apagado.</summary>
        public bool Encendido()
        {
            try
            {
                return string.Equals(leerInterruptor()?.Trim(), "1", StringComparison.Ordinal);
            }
            catch (Exception)
            {
                return false;
            }
        }

        public RespuestaFacturasCorreoSombraDTO Consultar(int dias, ICollection<CertezaFacturaCorreo> certezas, int maximo = 1000)
        {
            var r = new RespuestaFacturasCorreoSombraDTO { Dias = dias, Encendido = Encendido() };
            if (!repositorio.ExisteTabla())
            {
                r.Estado = EstadosLecturaFacturasCorreo.SIN_TABLA;
                r.Mensaje = MENSAJE_SIN_TABLA;
                return r;
            }
            List<FilaFacturaCorreoSombra> filas = repositorio.Leer(ahora().Date.AddDays(-dias), maximo);
            r.PorCerteza = filas.GroupBy(f => f.Certeza ?? string.Empty).ToDictionary(g => g.Key, g => g.Count());
            r.Filas = certezas == null || certezas.Count == 0 ? filas
                : filas.Where(f => Enum.TryParse(f.Certeza, out CertezaFacturaCorreo c) && certezas.Contains(c)).ToList();
            r.Total = r.Filas.Count;
            r.Estado = "Ok";
            return r;
        }

        /// <summary>
        /// Lee los correos de los últimos <paramref name="dias"/> días. Con <paramref name="aMano"/> (POST …/Leer) lee aunque el interruptor esté
        /// apagado; el job, no. Nunca lanza.
        /// </summary>
        public async Task<ResultadoLecturaFacturasCorreo> Leer(int dias, bool aMano)
        {
            var r = new ResultadoLecturaFacturasCorreo { Dias = dias };
            try
            {
                if (!aMano && !Encendido())
                {
                    r.Estado = EstadosLecturaFacturasCorreo.APAGADO;
                    r.Mensaje = $"Apagado: ParametrosUsuario «{USUARIO_DEFECTO}» {CLAVE_INTERRUPTOR} distinto de «1».";
                    return r;
                }
                if (lector == null)
                {
                    r.Estado = EstadosLecturaFacturasCorreo.SIN_BUZON;
                    r.Mensaje = "Faltan las claves del buzón de Compras (ComprasBuzon* en secretos.config): no se lee nada.";
                    return r;
                }
                if (!repositorio.ExisteTabla())
                {
                    r.Estado = EstadosLecturaFacturasCorreo.SIN_TABLA;
                    r.Mensaje = MENSAJE_SIN_TABLA;
                    return r;
                }

                DateTime hasta = ahora();
                DateTime desde = hasta.Date.AddDays(-Math.Max(1, dias));
                HashSet<string> guardadas = repositorio.ClavesGuardadas(desde.AddDays(-1));
                string enlace = null;
                for (int pagina = 0; pagina < MAXIMO_PAGINAS; pagina++)
                {
                    LecturaBuzonCompras lectura = await lector.LeerPagina(enlace, desde, hasta.AddMinutes(1)).ConfigureAwait(false);
                    if (lectura.Error != null)
                    {
                        r.Estado = EstadosLecturaFacturasCorreo.ERROR_BUZON;
                        r.Errores.Add(lectura.Error);
                        break;
                    }
                    foreach (CorreoCompras correo in lectura.Correos)
                    {
                        r.CorreosLeidos++;
                        if (!correo.TieneAdjuntos)
                        {
                            continue;
                        }
                        r.CorreosConAdjuntos++;
                        try
                        {
                            await ProcesarCorreo(correo, guardadas, r).ConfigureAwait(false);
                        }
                        catch (Exception ex)
                        {
                            r.CorreosFallidos++;
                            r.Errores.Add($"{TextoCorreo.Recortar(correo.Asunto, 60)}: {ex.Message}");
                        }
                    }
                    enlace = lectura.SiguienteEnlace;
                    if (string.IsNullOrEmpty(enlace))
                    {
                        break;
                    }
                }
                r.Estado = r.Estado ?? EstadosLecturaFacturasCorreo.LEIDO;
                r.Mensaje = Resumen(r);
                if (r.AdjuntosNuevos > 0 || r.CorreosFallidos > 0 || r.Estado == EstadosLecturaFacturasCorreo.ERROR_BUZON)
                {
                    registrar(new Exception(r.Mensaje));
                }
            }
            catch (Exception ex)
            {
                r.Estado = EstadosLecturaFacturasCorreo.ERROR_BUZON;
                r.Errores.Add(ex.Message);
                r.Mensaje = $"{ETIQUETA} La lectura ha fallado: {ex.Message}";
                registrar(new Exception(r.Mensaje, ex));
            }
            return r;
        }

        private async Task ProcesarCorreo(CorreoCompras correo, HashSet<string> guardadas, ResultadoLecturaFacturasCorreo r)
        {
            string clave = correo.Clave();
            if (clave == null)
            {
                return;
            }
            List<AdjuntoCorreo> lista = await lector.LeerAdjuntos(correo.Id).ConfigureAwait(false);
            if (lista == null)
            {
                throw new InvalidOperationException("Graph no ha dado los adjuntos.");
            }
            r.Incrustados += lista.Count(a => a != null && a.EnLinea);
            List<(AdjuntoCorreo Adjunto, string Nombre)> reales = NombresUnicos(lista.Where(a => a != null && !a.EnLinea));
            List<(AdjuntoCorreo Adjunto, string Nombre)> pendientes = reales.Where(x => !guardadas.Contains(clave + "|" + x.Nombre)).ToList();
            r.AdjuntosYaVistos += reales.Count - pendientes.Count;
            if (pendientes.Count == 0)
            {
                return;
            }

            List<PdfAdjunto> pdfs = new List<PdfAdjunto>();
            if (pendientes.Any(x => LimitesPdfAdjuntos.EsPdf(x.Adjunto.Nombre, x.Adjunto.Tipo)))
            {
                pdfs = await lector.LeerPdfs(correo.Id, MAXIMO_PDFS, LimitesPdfAdjuntos.MAXIMO_BYTES).ConfigureAwait(false);
                if (pdfs == null)
                {
                    // Se reintenta en la siguiente pasada (no se apunta nada de este correo)
                    throw new InvalidOperationException("Graph no ha dado los PDF.");
                }
            }

            var adjuntos = new List<AdjuntoFacturaCorreo>();
            var usados = new HashSet<PdfAdjunto>();
            foreach ((AdjuntoCorreo a, string nombre) in pendientes)
            {
                var adjunto = new AdjuntoFacturaCorreo { Nombre = nombre, Tipo = a.Tipo, Tamano = a.Tamano };
                if (LimitesPdfAdjuntos.EsPdf(a.Nombre, a.Tipo))
                {
                    PdfAdjunto pdf = pdfs.FirstOrDefault(x => !usados.Contains(x) && string.Equals(x.Nombre, a.Nombre, StringComparison.Ordinal));
                    if (pdf == null)
                    {
                        adjunto.EstadoPdf = EstadoPdfAdjunto.NoDescargado;
                    }
                    else
                    {
                        _ = usados.Add(pdf);
                        if (pdf.Contenido == null)
                        {
                            adjunto.EstadoPdf = pdf.Tamano > LimitesPdfAdjuntos.MAXIMO_BYTES ? EstadoPdfAdjunto.Grande : EstadoPdfAdjunto.NoDescargado;
                        }
                        else
                        {
                            adjunto.Huella = Huella(pdf.Contenido);
                            ResultadoTextoPdf texto = lectorPdf.Leer(pdf.Contenido, LimitesPdfAdjuntos.MAXIMO_PAGINAS);
                            adjunto.EstadoPdf = texto.Estado;
                            adjunto.TextoPdf = texto.Texto;
                        }
                    }
                }
                adjuntos.Add(adjunto);
            }

            var peticion = new PeticionDatosFacturasCorreo
            {
                Direcciones = ReglaFacturaCorreo.DireccionesRemitente(correo),
                Dominios = ReglaFacturaCorreo.DominiosRemitente(correo),
                Huellas = adjuntos.Where(x => x.Huella != null).Select(x => x.Huella).ToList()
            };
            foreach (AdjuntoFacturaCorreo x in adjuntos.Where(x => x.EstadoPdf == EstadoPdfAdjunto.Leido))
            {
                // Con el asunto y el nombre del fichero: el número puede salir de ahí (confirmado en el PDF), igual que en la regla
                FacturaCorreoLeida leida = ReglaFacturaCorreo.Leer(x.TextoPdf, correo.Asunto, x.Nombre);
                peticion.Nifs.AddRange(leida.Nifs);
                if (leida.NumeroFactura != null)
                {
                    peticion.Numeros.Add(leida.NumeroFactura);
                }
            }
            DatosFacturasCorreo datos = repositorio.LeerDatos(peticion);

            foreach (PropuestaFacturaCorreo p in ReglaFacturaCorreo.Decidir(correo, adjuntos, datos))
            {
                FilaFacturaCorreoSombra fila = Fila(correo, clave, p);
                if (repositorio.Guardar(fila))
                {
                    r.AdjuntosNuevos++;
                    string certeza = p.Certeza.ToString();
                    r.NuevosPorCerteza[certeza] = r.NuevosPorCerteza.TryGetValue(certeza, out int n) ? n + 1 : 1;
                }
                else
                {
                    r.AdjuntosYaVistos++;
                }
                _ = guardadas.Add(clave + "|" + fila.NombreAdjunto);
            }
        }

        /// <summary>Dos adjuntos con el mismo nombre en un correo: el segundo pasa a «nombre (2)» (la clave es mensaje + nombre).</summary>
        internal static List<(AdjuntoCorreo Adjunto, string Nombre)> NombresUnicos(IEnumerable<AdjuntoCorreo> adjuntos)
        {
            var lista = new List<(AdjuntoCorreo, string)>();
            var vistos = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (AdjuntoCorreo a in adjuntos)
            {
                string nombre = TextoCorreo.Recortar(string.IsNullOrWhiteSpace(a.Nombre) ? "(sin nombre)" : a.Nombre, 190);
                if (vistos.TryGetValue(nombre, out int veces))
                {
                    vistos[nombre] = veces + 1;
                    nombre = $"{nombre} ({veces + 1})";
                }
                else
                {
                    vistos[nombre] = 1;
                }
                lista.Add((a, nombre));
            }
            return lista;
        }

        internal static FilaFacturaCorreoSombra Fila(CorreoCompras correo, string clave, PropuestaFacturaCorreo p) => new FilaFacturaCorreoSombra
        {
            MensajeId = clave,
            Recibido = correo.Recibido,
            Remitente = TextoCorreo.Recortar(correo.RemitenteDireccion, 320),
            Asunto = TextoCorreo.Recortar(correo.Asunto, LONGITUD_ASUNTO),
            NombreAdjunto = p.NombreAdjunto,
            TipoAdjunto = TextoCorreo.Recortar(p.TipoAdjunto, 100),
            Tamano = p.Tamano,
            Huella = p.Huella,
            Certeza = p.Certeza.ToString(),
            TipoDocumento = p.TipoDocumento,
            Empresa = p.Empresa,
            Proveedor = p.Proveedor,
            NombreProveedor = TextoCorreo.Recortar(p.NombreProveedor, 100),
            PorQueProveedor = p.PorQueProveedor,
            NumeroFactura = TextoCorreo.Recortar(p.NumeroFactura, 50),
            FechaFactura = p.Fecha,
            BaseImponible = p.BaseImponible,
            ImporteIva = p.ImporteIva,
            Total = p.Total,
            PedidoCompra = p.PedidoCompra,
            FacturaRegistrada = p.FacturaRegistrada,
            Candidatos = p.Candidatos.Count == 0 ? null : TextoCorreo.Recortar(string.Join(", ", p.Candidatos), 400),
            Motivos = TextoCorreo.Recortar(string.Join(" | ", p.Motivos), LONGITUD_MOTIVOS)
        };

        public static string Huella(byte[] contenido)
        {
            using (SHA256 sha = SHA256.Create())
            {
                return string.Concat(sha.ComputeHash(contenido).Select(b => b.ToString("x2")));
            }
        }

        internal static string Resumen(ResultadoLecturaFacturasCorreo r)
        {
            string porCerteza = string.Join(", ", r.NuevosPorCerteza.OrderBy(k => k.Key).Select(k => $"{k.Value} {k.Key}"));
            string texto = $"{ETIQUETA} {r.AdjuntosNuevos} adjunto(s) nuevo(s) de {r.CorreosConAdjuntos} correo(s) con adjuntos en {r.Dias} día(s)" +
                (porCerteza.Length > 0 ? $": {porCerteza}." : ".");
            if (r.CorreosFallidos > 0)
            {
                texto += $" {r.CorreosFallidos} correo(s) no se han podido leer (se reintentan en la siguiente pasada): " +
                    string.Join("; ", r.Errores.Take(5)) + ".";
            }
            else if (r.Estado == EstadosLecturaFacturasCorreo.ERROR_BUZON && r.Errores.Count > 0)
            {
                texto += " El buzón ha fallado: " + r.Errores[0];
            }
            return texto;
        }
    }

    /// <summary>
    /// El job de Hangfire «compras-facturas-correo-sombra» (L-V 9:45 y 12:45, hora de Madrid; los correos de seguimiento van en :00 y :30).
    /// Apagado salvo Compras.FacturasCorreoSombra = «1». Sin reintentos ni concurrencia. Nunca lanza.
    /// </summary>
    public static class FacturasCorreoSombraJobsService
    {
        public const string JOB_ID = "compras-facturas-correo-sombra";
        public const string CRON = "45 9,12 * * 1-5";
        /// <summary>Lo que mira cada pasada del job (cubre el fin de semana del lunes; lo ya apuntado no se vuelve a descargar).</summary>
        public const int DIAS_JOB = 4;
        private const string USUARIO_ELMAH = "Sistema (facturas de compras en sombra)";

        public static ServicioFacturasCorreoSombra Crear()
        {
            return new ServicioFacturasCorreoSombra(CrearLector(), new LectorTextoPdfPig(), new RepositorioFacturasCorreoSombraSql(), LeerInterruptor,
                ex => ElmahHelper.Log(ex, USUARIO_ELMAH));
        }

        /// <summary>El lector del buzón, o null sin las claves ComprasBuzon* (el mismo para adjuntar, corte 3).</summary>
        internal static ILectorBuzonCompras CrearLector()
        {
            ConfiguracionBuzonCompras configuracion = ConfiguracionBuzonCompras.Leer(clave => ConfigurationManager.AppSettings[clave]);
            return configuracion == null ? null : new LectorBuzonComprasGraph(configuracion);
        }

        internal static string LeerInterruptor() => new LectorParametrosUsuario().LeerParametroSinDefecto(
            Constantes.Empresas.EMPRESA_POR_DEFECTO, ServicioFacturasCorreoSombra.USUARIO_DEFECTO, ServicioFacturasCorreoSombra.CLAVE_INTERRUPTOR);

        [Hangfire.AutomaticRetry(Attempts = 0)]
        [Hangfire.DisableConcurrentExecution(15 * 60)]
        public static async Task Pasada()
        {
            try
            {
                _ = await LeerYAdjuntar(Crear(), ServicioAdjuntarFacturasCorreo.Crear()).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"{ServicioFacturasCorreoSombra.ETIQUETA} Error en la pasada: {ex.Message}", ex), USUARIO_ELMAH);
            }
        }

        /// <summary>
        /// Clasifica y, solo si la lectura ha ido bien, adjunta las Seguras según Compras.FacturasCorreoAdjuntar (corte 3, 23/12/26; sin fila,
        /// apagado). Null si no se ha llegado a adjuntar.
        /// </summary>
        internal static async Task<ResultadoPasadaAdjuntar> LeerYAdjuntar(ServicioFacturasCorreoSombra sombra, ServicioAdjuntarFacturasCorreo adjuntar)
        {
            ResultadoLecturaFacturasCorreo lectura = await sombra.Leer(DIAS_JOB, aMano: false).ConfigureAwait(false);
            return lectura.Estado != EstadosLecturaFacturasCorreo.LEIDO ? null
                : await adjuntar.AdjuntarSeguras(DIAS_JOB, lectura.NuevosPorCerteza.ContainsKey(nameof(CertezaFacturaCorreo.Segura))).ConfigureAwait(false);
        }

        /// <summary>La lectura pedida con POST api/FacturasProveedor/Correo/Sombra/Leer (aunque el interruptor esté apagado). Solo clasifica: nunca adjunta.</summary>
        [Hangfire.AutomaticRetry(Attempts = 0)]
        [Hangfire.DisableConcurrentExecution(15 * 60)]
        public static async Task LeerAMano(int dias, string usuario)
        {
            try
            {
                _ = await Crear().Leer(dias, aMano: true).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"{ServicioFacturasCorreoSombra.ETIQUETA} Error en la lectura pedida por {usuario}: {ex.Message}", ex), USUARIO_ELMAH);
            }
        }
    }
}
