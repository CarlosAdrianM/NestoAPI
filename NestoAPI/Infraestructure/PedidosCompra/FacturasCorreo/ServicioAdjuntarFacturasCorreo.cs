using NestoAPI.Infraestructure.PedidosCompra.CorreosSeguimiento;
using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Configuration;
using System.Linq;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.PedidosCompra.FacturasCorreo
{
    /// <summary>Una fila de la sombra con lo que se ha hecho o se haría con ella.</summary>
    public class FacturaCorreoAdjuntarDTO
    {
        /// <summary>El Id de la fila de la sombra (el de POST api/FacturasProveedor/Correo/Sombra/{id}/Adjuntar).</summary>
        public int Id { get; set; }
        public DateTime Recibido { get; set; }
        public string Remitente { get; set; }
        public string Asunto { get; set; }
        public string NombreAdjunto { get; set; }
        public string Certeza { get; set; }
        public string TipoDocumento { get; set; }
        public string Empresa { get; set; }
        public string Proveedor { get; set; }
        public string NombreProveedor { get; set; }
        public string NumeroFactura { get; set; }
        public DateTime? FechaFactura { get; set; }
        public decimal? Total { get; set; }
        public int? PedidoCompra { get; set; }
        public string FacturaRegistrada { get; set; }
        /// <summary>Por qué se reconoció así (de la sombra).</summary>
        public string Motivos { get; set; }

        /// <summary>El mismo PDF está guardado (y no quitado).</summary>
        public bool Adjuntada { get; set; }
        /// <summary>El documento de proveedor (el mismo PDF, aunque esté quitado; o el otro de la misma factura).</summary>
        public int? DocumentoId { get; set; }
        /// <summary>«CorreoCompras», «Manual» o «FacturaMeta».</summary>
        public string DocumentoOrigen { get; set; }
        public string DocumentoUsuario { get; set; }
        public DateTime? DocumentoFecha { get; set; }
        /// <summary>El job la adjuntaría sola (si está encendido y su correo es de los últimos días).</summary>
        public bool SeAdjuntariaSola { get; set; }
        public bool PuedeAdjuntarseAMano { get; set; }
        /// <summary>ADJUNTAR, YA_ADJUNTADA, YA_QUITADA, OTRO_DOCUMENTO_DE_LA_FACTURA, NO_SEGURA, FALTAN_DATOS, SIN_PDF, FACTURA_META o NO_ES_FACTURA.</summary>
        public string Codigo { get; set; }
        public string Mensaje { get; set; }

        internal static FacturaCorreoAdjuntarDTO De(FilaFacturaCorreoSombra f, DecisionAdjuntarFactura d) => new FacturaCorreoAdjuntarDTO
        {
            Id = f.Id,
            Recibido = f.Recibido,
            Remitente = f.Remitente,
            Asunto = f.Asunto,
            NombreAdjunto = f.NombreAdjunto,
            Certeza = f.Certeza,
            TipoDocumento = f.TipoDocumento,
            Empresa = f.Empresa?.Trim(),
            Proveedor = f.Proveedor?.Trim(),
            NombreProveedor = f.NombreProveedor,
            NumeroFactura = f.NumeroFactura,
            FechaFactura = f.FechaFactura,
            Total = f.Total,
            PedidoCompra = f.PedidoCompra,
            FacturaRegistrada = f.FacturaRegistrada?.Trim(),
            Motivos = f.Motivos,
            Adjuntada = d.Codigo == ReglaAdjuntarFacturaCorreo.YA_ADJUNTADA && d.Documento != null,
            DocumentoId = d.Documento?.Id,
            DocumentoOrigen = d.Documento?.Origen?.Trim(),
            DocumentoUsuario = d.Documento?.Usuario,
            DocumentoFecha = d.Documento?.Fecha,
            Codigo = d.Codigo,
            Mensaje = d.Motivo
        };
    }

    /// <summary>Respuesta de GET api/FacturasProveedor/Correo/Adjuntar.</summary>
    public class RespuestaAdjuntarFacturasCorreoDTO
    {
        /// <summary>«Ok», «SinTabla» (de la sombra) o «SinDocumentos» (falta la tabla de documentos o sus columnas).</summary>
        public string Estado { get; set; }
        public string Mensaje { get; set; }
        /// <summary>Apagado, Ensayo o Encendido (Compras.FacturasCorreoAdjuntar): lo que hace el job.</summary>
        public string Modo { get; set; }
        public int Dias { get; set; }
        public int Adjuntadas { get; set; }
        /// <summary>Las que el job adjuntaría solas.</summary>
        public int SeAdjuntarian { get; set; }
        /// <summary>Las que solo se pueden adjuntar a mano.</summary>
        public int SoloAMano { get; set; }
        public List<FacturaCorreoAdjuntarDTO> Filas { get; set; } = new List<FacturaCorreoAdjuntarDTO>();
    }

    /// <summary>Respuesta de POST api/FacturasProveedor/Correo/Sombra/{id}/Adjuntar (con cualquier código HTTP).</summary>
    public class ResultadoAdjuntarFacturaCorreoDTO
    {
        public bool Ensayo { get; set; }
        /// <summary>Se ha guardado ahora (nunca en ensayo).</summary>
        public bool Adjuntada { get; set; }
        public string Codigo { get; set; }
        public string Mensaje { get; set; }
        public List<string> Avisos { get; set; } = new List<string>();
        public FacturaCorreoAdjuntarDTO Factura { get; set; }
        /// <summary>El documento guardado ahora.</summary>
        public AdjuntoPedidoCompraDTO Documento { get; set; }
    }

    /// <summary>Cómo ha ido la pasada del job.</summary>
    public class ResultadoPasadaAdjuntar
    {
        public ModoAdjuntarFacturasCorreo Modo { get; set; }
        public int Seguras { get; set; }
        public int Adjuntadas { get; set; }
        /// <summary>En ensayo: las que se adjuntarían.</summary>
        public int SeAdjuntarian { get; set; }
        public int YaEstaban { get; set; }
        public int Fallidas { get; set; }
        public List<string> Detalle { get; set; } = new List<string>();
        public string Mensaje { get; set; }
    }

    /// <summary>
    /// Documentos de proveedor, corte 3 (Carlos 23/12/26): guarda como documento de proveedor (ámbito «Compras») las facturas que la sombra ha
    /// reconocido en el buzón de Compras. La sombra no guarda el PDF: se vuelve a bajar del correo y se comprueba que es el mismo (huella). El
    /// job, solo las «Segura» y según el interruptor; a mano, también las que Compras confirme.
    /// </summary>
    public class ServicioAdjuntarFacturasCorreo
    {
        public const string CLAVE_INTERRUPTOR = "Compras.FacturasCorreoAdjuntar";
        public const string ETIQUETA = "[Facturas de compras del correo]";
        public const string USUARIO_JOB = "Sistema (correo de Compras)";
        public const string CODIGO_NO_EXISTE = "NO_EXISTE";
        public const string CODIGO_SIN_BUZON = "SIN_BUZON";
        public const string CODIGO_ERROR_BUZON = "ERROR_BUZON";
        public const string CODIGO_CORREO_NO_ENCONTRADO = "CORREO_NO_ENCONTRADO";
        public const string CODIGO_PDF_DISTINTO = "PDF_DISTINTO";
        public const string CODIGO_NO_GUARDADA = "NO_GUARDADA";
        private const int MAXIMO_FILAS = 1000;
        private const int MAXIMO_PAGINAS = 5;
        private const int MAXIMO_DETALLE = 15;

        private readonly IRepositorioFacturasCorreoSombra sombra;
        private readonly IRepositorioAdjuntarFacturasCorreo repositorio;
        private readonly IAlmacenDocumentosProveedor almacen;
        private readonly ILectorBuzonCompras lector;
        private readonly ILectorAmbitosDocumentos ambitos;
        private readonly Func<string> leerInterruptor;
        private readonly Action<Exception> registrar;
        private readonly Func<DateTime> ahora;

        public ServicioAdjuntarFacturasCorreo(IRepositorioFacturasCorreoSombra sombra, IRepositorioAdjuntarFacturasCorreo repositorio,
            IAlmacenDocumentosProveedor almacen, ILectorBuzonCompras lector, ILectorAmbitosDocumentos ambitos, Func<string> leerInterruptor,
            Action<Exception> registrar = null, Func<DateTime> ahora = null)
        {
            this.sombra = sombra ?? throw new ArgumentNullException(nameof(sombra));
            this.repositorio = repositorio ?? throw new ArgumentNullException(nameof(repositorio));
            this.almacen = almacen;
            this.lector = lector;
            this.ambitos = ambitos;
            this.leerInterruptor = leerInterruptor ?? (() => null);
            this.registrar = registrar ?? (_ => { });
            this.ahora = ahora ?? (() => DateTime.Now);
        }

        public static ServicioAdjuntarFacturasCorreo Crear() => new ServicioAdjuntarFacturasCorreo(
            new RepositorioFacturasCorreoSombraSql(), new RepositorioAdjuntarFacturasCorreoSql(), new AlmacenDocumentosProveedorAzure(),
            FacturasCorreoSombraJobsService.CrearLector(), new LectorAmbitosDocumentosSql(),
            () => new LectorParametrosUsuario().LeerParametroSinDefecto(Constantes.Empresas.EMPRESA_POR_DEFECTO, ServicioFacturasCorreoSombra.USUARIO_DEFECTO, CLAVE_INTERRUPTOR),
            ex => ElmahHelper.Log(ex, USUARIO_JOB));

        /// <summary>El permiso de los documentos de siempre: quien ve (y por tanto sube) los del ámbito «Compras».</summary>
        public bool PuedeAdjuntar(UsuarioDocumentos u) => ReglaAmbitoDocumento.PuedeVer(u, AmbitosDocumento.COMPRAS, ambitos?.Leer());

        /// <summary>Si no se puede leer, apagado.</summary>
        public ModoAdjuntarFacturasCorreo Modo()
        {
            try
            {
                return ReglaAdjuntarFacturaCorreo.Modo(leerInterruptor());
            }
            catch (Exception)
            {
                return ModoAdjuntarFacturasCorreo.Apagado;
            }
        }

        /// <summary>null si se puede guardar en la tabla de documentos con ámbito; si no, el código y el mensaje.</summary>
        private (string Codigo, string Mensaje)? FaltaTabla()
        {
            EstadoTablaDocumentos estado = repositorio.Estado();
            if (estado == EstadoTablaDocumentos.SinTabla)
            {
                return (ServicioDocumentosProveedor.CODIGO_SIN_TABLA, PreparadorContenidoDocumento.MENSAJE_SIN_TABLA);
            }
            // Antes del script A todo es «Administracion»: Compras no vería lo suyo
            return EstadosTablaDocumentos.ConColumnasNuevas(estado) ? ((string, string)?)null
                : (ServicioDocumentosProveedor.CODIGO_SIN_SCRIPT, ServicioDocumentosProveedor.MENSAJE_SIN_SCRIPT);
        }

        // ------------------------------------------------------------------ consultar

        /// <summary>Lo recibido en los últimos <paramref name="dias"/> días y qué se ha hecho o se haría. Sin <paramref name="todas"/>, no salen las que no son facturas. Solo lectura.</summary>
        public RespuestaAdjuntarFacturasCorreoDTO Consultar(int dias, bool todas)
        {
            var r = new RespuestaAdjuntarFacturasCorreoDTO { Dias = dias, Modo = Modo().ToString() };
            if (!sombra.ExisteTabla())
            {
                r.Estado = EstadosLecturaFacturasCorreo.SIN_TABLA;
                r.Mensaje = ServicioFacturasCorreoSombra.MENSAJE_SIN_TABLA;
                return r;
            }
            (string Codigo, string Mensaje)? falta = FaltaTabla();
            if (falta.HasValue)
            {
                r.Estado = "SinDocumentos";
                r.Mensaje = falta.Value.Mensaje;
                return r;
            }
            List<FilaFacturaCorreoSombra> filas = sombra.Leer(ahora().Date.AddDays(-dias), MAXIMO_FILAS);
            List<DocumentoYaGuardado> guardados = repositorio.LeerGuardados(filas);
            foreach (FilaFacturaCorreoSombra f in filas)
            {
                FacturaCorreoAdjuntarDTO dto = Describir(f, guardados);
                if (todas || dto.Codigo != ReglaAdjuntarFacturaCorreo.NO_ES_FACTURA)
                {
                    r.Filas.Add(dto);
                }
            }
            r.Estado = "Ok";
            r.Adjuntadas = r.Filas.Count(f => f.Adjuntada);
            r.SeAdjuntarian = r.Filas.Count(f => f.SeAdjuntariaSola);
            r.SoloAMano = r.Filas.Count(f => !f.SeAdjuntariaSola && f.PuedeAdjuntarseAMano);
            return r;
        }

        private static FacturaCorreoAdjuntarDTO Describir(FilaFacturaCorreoSombra f, List<DocumentoYaGuardado> guardados)
        {
            DecisionAdjuntarFactura sola = ReglaAdjuntarFacturaCorreo.Decidir(f, guardados, aMano: false);
            FacturaCorreoAdjuntarDTO dto = FacturaCorreoAdjuntarDTO.De(f, sola);
            dto.SeAdjuntariaSola = sola.Adjuntar;
            dto.PuedeAdjuntarseAMano = ReglaAdjuntarFacturaCorreo.Decidir(f, guardados, aMano: true).Adjuntar;
            return dto;
        }

        // ------------------------------------------------------------------ el job

        /// <summary>
        /// Tras clasificar: con Ensayo dice qué adjuntaría; con Encendido, adjunta las «Segura» de los últimos <paramref name="dias"/> días que
        /// falten (lo que falló en otra pasada se reintenta solo). Una que falla no para a las demás. Nunca lanza.
        /// </summary>
        /// <param name="haySegurasNuevas">En ensayo solo avisa si la lectura ha traído alguna Segura nueva (para no repetir lo mismo en cada pasada).</param>
        public async Task<ResultadoPasadaAdjuntar> AdjuntarSeguras(int dias, bool haySegurasNuevas)
        {
            var r = new ResultadoPasadaAdjuntar();
            try
            {
                r.Modo = Modo();
                if (r.Modo == ModoAdjuntarFacturasCorreo.Apagado)
                {
                    r.Mensaje = $"Apagado: ParametrosUsuario «{ServicioFacturasCorreoSombra.USUARIO_DEFECTO}» {CLAVE_INTERRUPTOR} distinto de «Ensayo» y de «Encendido».";
                    return r;
                }
                if (!sombra.ExisteTabla())
                {
                    r.Mensaje = ServicioFacturasCorreoSombra.MENSAJE_SIN_TABLA;
                    return r;
                }
                List<FilaFacturaCorreoSombra> seguras = sombra.Leer(ahora().Date.AddDays(-Math.Max(1, dias)), MAXIMO_FILAS)
                    .Where(f => f.Certeza == nameof(CertezaFacturaCorreo.Segura)).OrderBy(f => f.Recibido).ThenBy(f => f.Id).ToList();
                r.Seguras = seguras.Count;
                if (seguras.Count == 0)
                {
                    r.Mensaje = "No hay facturas seguras.";
                    return r;
                }
                (string Codigo, string Mensaje)? falta = FaltaTabla();
                if (falta.HasValue)
                {
                    r.Mensaje = $"{ETIQUETA} No se adjunta nada: {falta.Value.Mensaje}";
                    registrar(new Exception(r.Mensaje));
                    return r;
                }
                foreach (FilaFacturaCorreoSombra f in seguras)
                {
                    await Una(f, r).ConfigureAwait(false);
                }
                r.Mensaje = Resumen(r);
                if (r.Adjuntadas > 0 || r.Fallidas > 0 || (r.SeAdjuntarian > 0 && haySegurasNuevas))
                {
                    registrar(new Exception(r.Mensaje));
                }
            }
            catch (Exception ex)
            {
                r.Mensaje = $"{ETIQUETA} La pasada ha fallado: {ex.Message}";
                registrar(new Exception(r.Mensaje, ex));
            }
            return r;
        }

        private async Task Una(FilaFacturaCorreoSombra f, ResultadoPasadaAdjuntar r)
        {
            string quien = $"{f.NombreProveedor?.Trim() ?? f.Proveedor?.Trim()} {f.NumeroFactura?.Trim()} (fila {f.Id})";
            try
            {
                // Se lee en cada una, no una vez para todas: así la segunda de la misma factura ve la que se acaba de guardar
                DecisionAdjuntarFactura d = ReglaAdjuntarFacturaCorreo.Decidir(f, repositorio.LeerGuardados(new[] { f }), aMano: false);
                if (!d.Adjuntar)
                {
                    if (d.Codigo == ReglaAdjuntarFacturaCorreo.YA_ADJUNTADA)
                    {
                        r.YaEstaban++;
                    }
                    else
                    {
                        r.Detalle.Add($"{quien}: {d.Motivo}");
                    }
                    return;
                }
                if (r.Modo != ModoAdjuntarFacturasCorreo.Encendido)
                {
                    r.SeAdjuntarian++;
                    r.Detalle.Add($"{quien}: se adjuntaría. {d.Motivo}");
                    return;
                }
                (string codigo, string mensaje, FilaDocumentoProveedor fila, bool creada) = await Guardar(f, USUARIO_JOB).ConfigureAwait(false);
                if (codigo != null)
                {
                    r.Fallidas++;
                    r.Detalle.Add($"{quien}: {mensaje}");
                }
                else if (creada)
                {
                    r.Adjuntadas++;
                    r.Detalle.Add($"{quien}: guardada, documento {fila.Id}.");
                }
                else
                {
                    r.YaEstaban++;
                }
            }
            catch (Exception ex)
            {
                // El blob puede haber subido: sin fila no estorba, y la siguiente pasada lo repite en la misma ruta
                r.Fallidas++;
                r.Detalle.Add($"{quien}: {ex.Message}");
            }
        }

        internal static string Resumen(ResultadoPasadaAdjuntar r)
        {
            string texto = r.Modo == ModoAdjuntarFacturasCorreo.Encendido
                ? $"{ETIQUETA} {r.Adjuntadas} factura(s) guardada(s) como documento de proveedor"
                : $"{ETIQUETA} ENSAYO: se adjuntaría(n) {r.SeAdjuntarian} factura(s); no se ha escrito nada";
            texto += $". {r.YaEstaban} ya estaba(n).";
            if (r.Fallidas > 0)
            {
                texto += $" {r.Fallidas} no se ha(n) podido guardar (se reintentan en la siguiente pasada).";
            }
            return r.Detalle.Count == 0 ? texto
                : texto + " " + string.Join(" | ", r.Detalle.Take(MAXIMO_DETALLE)) + (r.Detalle.Count > MAXIMO_DETALLE ? $" | y {r.Detalle.Count - MAXIMO_DETALLE} más" : string.Empty);
        }

        // ------------------------------------------------------------------ a mano

        /// <summary>
        /// Una fila concreta, que Compras ha comprobado. No depende del interruptor (que gobierna el job): es lo mismo que subir el PDF a mano.
        /// Ensayo: solo dice lo que haría, sin bajar el correo. Los fallos, con su código y sin nada a medias.
        /// </summary>
        public async Task<ResultadoDocumentos<ResultadoAdjuntarFacturaCorreoDTO>> AdjuntarAMano(UsuarioDocumentos u, string usuarioAuditoria, int id, bool ensayo)
        {
            var dto = new ResultadoAdjuntarFacturaCorreoDTO { Ensayo = ensayo };
            if (!PuedeAdjuntar(u))
            {
                return Responder(403, dto, ServicioDocumentosProveedor.CODIGO_SIN_PERMISO, "Usted no puede guardar documentos de Compras.");
            }
            if (!sombra.ExisteTabla())
            {
                return Responder(503, dto, ServicioDocumentosProveedor.CODIGO_SIN_TABLA, ServicioFacturasCorreoSombra.MENSAJE_SIN_TABLA);
            }
            (string Codigo, string Mensaje)? falta = FaltaTabla();
            if (falta.HasValue)
            {
                return Responder(503, dto, falta.Value.Codigo, falta.Value.Mensaje);
            }
            FilaFacturaCorreoSombra f = repositorio.LeerFila(id);
            if (f == null)
            {
                return Responder(404, dto, CODIGO_NO_EXISTE, $"No existe el adjunto {id} entre los reconocidos en el buzón de Compras.");
            }
            List<DocumentoYaGuardado> guardados = repositorio.LeerGuardados(new[] { f });
            DecisionAdjuntarFactura d = ReglaAdjuntarFacturaCorreo.Decidir(f, guardados, aMano: true);
            dto.Factura = Describir(f, guardados);
            dto.Avisos = d.Avisos;
            if (!d.Adjuntar)
            {
                return Responder(ensayo ? 200 : 409, dto, d.Codigo, d.Motivo);
            }
            if (ensayo)
            {
                return Responder(200, dto, d.Codigo, $"Ensayo, no se ha guardado nada. Se guardaría: {d.Motivo}");
            }
            try
            {
                (string codigo, string mensaje, FilaDocumentoProveedor fila, bool creada) = await Guardar(f, usuarioAuditoria).ConfigureAwait(false);
                if (codigo != null)
                {
                    return Responder(codigo == CODIGO_CORREO_NO_ENCONTRADO || codigo == CODIGO_PDF_DISTINTO ? 409 : 503, dto, codigo, mensaje);
                }
                if (!creada)
                {
                    return Responder(409, dto, ReglaAdjuntarFacturaCorreo.YA_ADJUNTADA, $"Ya está guardada: documento {fila.Id}.");
                }
                dto.Adjuntada = true;
                dto.Documento = AdjuntoPedidoCompraDTO.De(fila);
                dto.Documento.PuedeQuitar = ReglaAmbitoDocumento.PuedeQuitar(u, dto.Documento.Ambito, dto.Documento.Usuario, ambitos?.Leer());
                dto.Factura = Describir(f, repositorio.LeerGuardados(new[] { f }));
                return Responder(201, dto, null, $"Guardada: documento {fila.Id}. {d.Motivo}");
            }
            catch (Exception ex)
            {
                registrar(new Exception($"{ETIQUETA} No se ha podido guardar la fila {id} pedida por {usuarioAuditoria}: {ex.Message}", ex));
                return Responder(503, dto, CODIGO_NO_GUARDADA, "No se ha podido guardar la factura y no ha quedado nada a medias. Inténtelo de nuevo en unos minutos.");
            }
        }

        private static ResultadoDocumentos<ResultadoAdjuntarFacturaCorreoDTO> Responder(int http, ResultadoAdjuntarFacturaCorreoDTO dto, string codigo, string mensaje)
        {
            dto.Codigo = codigo;
            dto.Mensaje = mensaje;
            return new ResultadoDocumentos<ResultadoAdjuntarFacturaCorreoDTO> { Http = http, Codigo = codigo, Mensaje = mensaje, Datos = dto };
        }

        // ------------------------------------------------------------------ el camino común del job y de a mano

        private async Task<(string Codigo, string Mensaje, FilaDocumentoProveedor Fila, bool Creada)> Guardar(FilaFacturaCorreoSombra f, string usuario)
        {
            (byte[] pdf, string codigo, string mensaje) = await BajarPdf(f).ConfigureAwait(false);
            if (pdf == null)
            {
                return (codigo, mensaje, null, false);
            }
            AdjuntoPedidoCompraNuevo nuevo = ReglaAdjuntarFacturaCorreo.Documento(f, pdf, usuario);
            nuevo.Pedido = nuevo.Pedido ?? PedidoDeLaFactura(f);
            bool creada = false;
            DocumentoGuardado guardado = await NucleoGuardarDocumento.Guardar(repositorio.Estado(), almacen, ahora(),
                nuevo, documento =>
                {
                    (FilaDocumentoProveedor fila, bool nueva) = repositorio.CrearSiNoEsta(documento);
                    creada = nueva;
                    return fila;
                }).ConfigureAwait(false);
            return (guardado.Codigo, guardado.Mensaje, guardado.Fila, creada);
        }

        /// <summary>
        /// Una factura ya registrada suele venir sin pedido y Nesto lista los adjuntos por pedido: se saca de las líneas de la factura, si es uno
        /// solo. Si no se puede leer, el documento se guarda igual, sin pedido.
        /// </summary>
        private int? PedidoDeLaFactura(FilaFacturaCorreoSombra f)
        {
            if (!ReglaAdjuntarFacturaCorreo.FaltaElPedido(f))
            {
                return null;
            }
            try
            {
                return ReglaAdjuntarFacturaCorreo.PedidoUnico(repositorio.LeerPedidosDeFactura(f.Empresa, f.Proveedor, f.FacturaRegistrada));
            }
            catch (Exception ex)
            {
                registrar(new Exception($"{ETIQUETA} No se ha podido leer el pedido de la factura {f.FacturaRegistrada?.Trim()} (fila {f.Id}): se guarda sin pedido. {ex.Message}", ex));
                return null;
            }
        }

        /// <summary>
        /// Vuelve a buscar el correo (por su hora y su Message-ID, solo lectura) y baja el PDF. Tiene que ser EXACTAMENTE el que se reconoció:
        /// se busca por la huella, no por el nombre.
        /// </summary>
        private async Task<(byte[] Pdf, string Codigo, string Mensaje)> BajarPdf(FilaFacturaCorreoSombra f)
        {
            if (lector == null)
            {
                return (null, CODIGO_SIN_BUZON, "Faltan las claves del buzón de Compras (ComprasBuzon* en secretos.config).");
            }
            CorreoCompras correo = null;
            string enlace = null;
            for (int pagina = 0; pagina < MAXIMO_PAGINAS && correo == null; pagina++)
            {
                LecturaBuzonCompras lectura = await lector.LeerPagina(enlace, f.Recibido.AddMinutes(-2), f.Recibido.AddMinutes(2)).ConfigureAwait(false);
                if (lectura.Error != null)
                {
                    return (null, CODIGO_ERROR_BUZON, "No se ha podido leer el buzón de Compras. Inténtelo de nuevo en unos minutos. " + lectura.Error);
                }
                correo = lectura.Correos.FirstOrDefault(c => string.Equals(c.Clave(), f.MensajeId?.Trim(), StringComparison.Ordinal));
                enlace = lectura.SiguienteEnlace;
                if (string.IsNullOrEmpty(enlace))
                {
                    break;
                }
            }
            if (correo == null)
            {
                return (null, CODIGO_CORREO_NO_ENCONTRADO,
                    "El correo ya no está en la bandeja de entrada de Compras (se ha movido o borrado): suba usted el PDF desde los adjuntos del pedido.");
            }
            List<PdfAdjunto> pdfs = await lector.LeerPdfs(correo.Id, ServicioFacturasCorreoSombra.MAXIMO_PDFS, LimitesPdfAdjuntos.MAXIMO_BYTES).ConfigureAwait(false);
            if (pdfs == null)
            {
                return (null, CODIGO_ERROR_BUZON, "No se han podido bajar los PDF del correo. Inténtelo de nuevo en unos minutos.");
            }
            PdfAdjunto pdf = pdfs.FirstOrDefault(p => p.Contenido != null
                && string.Equals(HuellaAdjunto.Calcular(p.Contenido), f.Huella?.Trim(), StringComparison.OrdinalIgnoreCase));
            return pdf == null
                ? (null, CODIGO_PDF_DISTINTO, "El PDF del correo no es el que se reconoció: no se guarda. Súbalo usted desde los adjuntos del pedido.")
                : (pdf.Contenido, (string)null, (string)null);
        }
    }
}
