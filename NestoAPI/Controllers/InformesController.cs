using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading.Tasks;
using System.Web.Http;
using System.Web.Http.Description;
using NestoAPI.Infraestructure;
using NestoAPI.Infraestructure.Exceptions;
using NestoAPI.Infraestructure.Informes;
using NestoAPI.Infraestructure.PedidosCompra;
using NestoAPI.Infrastructure;
using NestoAPI.Models;
using NestoAPI.Models.Informes;
using NestoAPI.Models.Informes.SaldoCuenta555;

namespace NestoAPI.Controllers
{
    [Authorize]
    public partial class InformesController : ApiController
    {
        private readonly IInformesService _servicio;
        private readonly IServicioCorreoElectronico _servicioCorreo;

        public InformesController(IInformesService servicio) : this(servicio, null)
        {
        }

        public InformesController(IInformesService servicio, IServicioCorreoElectronico servicioCorreo)
        {
            _servicio = servicio;
            _servicioCorreo = servicioCorreo ?? new ServicioCorreoElectronico();
        }

        /// <summary>
        /// Sugerencia 648: el CorreoDefecto del usuario (sin dominio), SOLO su fila: sin caer en el de «(defecto)» (que es el buzón
        /// general) ni crearle una, como haría ParametrosUsuarioController.LeerParametro. Null si no tiene. Sustituible en tests.
        /// </summary>
        internal Func<string, string> CorreoDelUsuario { get; set; } = usuario =>
        {
            using (NVEntities db = new NVEntities())
            {
                string valor = db.ParametrosUsuario
                    .Where(p => p.Empresa == Constantes.Empresas.EMPRESA_POR_DEFECTO && p.Usuario == usuario
                        && p.Clave == Parametros.Claves.CorreoDefecto)
                    .Select(p => p.Valor)
                    .FirstOrDefault();
                return string.IsNullOrWhiteSpace(valor) ? null : valor.Trim();
            }
        };

        /// <summary>Reloj del controlador (sustituible en tests), para la semana por defecto de FacturacionTienda.</summary>
        internal Func<DateTime> Ahora { get; set; } = () => DateTime.Now;

        public const string MENSAJE_SIN_PERMISO_FACTURACION_TIENDA =
            "El informe de facturación de tienda solo lo pueden ver Dirección, Administración, Informática y cada tienda el suyo.";

        /// <summary>Sugerencia 648: el AlmacénPedidoVta del usuario (sin dominio); sustituible en tests.</summary>
        internal Func<string, string> AlmacenDelUsuario { get; set; } = usuario =>
            ParametrosUsuarioController.LeerParametro(Constantes.Empresas.EMPRESA_POR_DEFECTO, usuario, GestorFacturacionTienda.CLAVE_ALMACEN_USUARIO);

        /// <summary>
        /// NestoAPI#658 (sugerencia 648 de Paloma): lo facturado en una tienda (REI o ALC) en un periodo, cursos incluidos, factura a
        /// factura y agrupado por cliente, con dirección, comercial, forma de venta e importe (base y total) y los totales al pie. Sin
        /// fechas, la última semana cerrada de lunes a domingo; con solo una, la semana que empieza o acaba en ella.
        /// Dirección, Administración e Informática, cualquier tienda; las tiendas (grupo Tiendas), solo la de su AlmacénPedidoVta
        /// (sin <paramref name="tienda"/>, la suya; otra, 403).
        /// GET api/Informes/FacturacionTienda?tienda=REI&amp;desde=2026-10-12&amp;hasta=2026-10-18
        /// <para>NestoAPI#719: <paramref name="tipo"/> «Semana» (o vacío) es lo de siempre (<see cref="FacturacionTiendaDTO"/>); «Acumulado»
        /// y «Comparativo» devuelven <see cref="FacturacionTiendaAnualDTO"/>: de enero a <paramref name="hasta"/> (sin él, hoy) por mes y,
        /// en el comparativo, el mismo periodo de los <paramref name="anios"/> años anteriores (2 por defecto, de 1 a 10) con la variación.
        /// En esos dos se ignora <paramref name="desde"/>. <paramref name="almacen"/> es otro nombre de <paramref name="tienda"/>.</para>
        /// GET api/Informes/FacturacionTienda?tipo=Comparativo&amp;hasta=2026-11-12&amp;anios=2&amp;almacen=REI
        /// </summary>
        [HttpGet]
        [Route("api/Informes/FacturacionTienda")]
        [ResponseType(typeof(FacturacionTiendaDTO))]
        public async Task<IHttpActionResult> GetFacturacionTienda(string tienda = null, DateTime? desde = null, DateTime? hasta = null,
            string tipo = null, int? anios = null, string almacen = null)
        {
            string tipoNormalizado = GestorFacturacionTienda.NormalizarTipo(tipo);
            if (tipoNormalizado == null)
            {
                return BadRequest(MensajeTipoNoValido(tipo));
            }
            tienda = string.IsNullOrWhiteSpace(tienda) ? almacen : tienda;
            if (tipoNormalizado != GestorFacturacionTienda.TIPO_SEMANA)
            {
                HttpStatusCode? codigoAnual = ValidarFacturacionTiendaAnual(tienda, tipoNormalizado, hasta, anios, out string errorAnual,
                    out string tiendaAnual, out DateTime fechaHastaAnual, out int aniosAnteriores);
                if (codigoAnual.HasValue)
                {
                    return codigoAnual == HttpStatusCode.Forbidden ? Content(HttpStatusCode.Forbidden, errorAnual) : (IHttpActionResult)BadRequest(errorAnual);
                }
                FacturacionTiendaAnualDTO anual = await _servicio
                    .LeerFacturacionTiendaAnualAsync(tiendaAnual, fechaHastaAnual, aniosAnteriores)
                    .ConfigureAwait(false);
                return Ok(anual);
            }

            HttpStatusCode? codigo = ValidarFacturacionTienda(tienda, desde, hasta, out string error, out string tiendaNormalizada,
                out DateTime fechaDesde, out DateTime fechaHasta);
            if (codigo.HasValue)
            {
                return codigo == HttpStatusCode.Forbidden ? Content(HttpStatusCode.Forbidden, error) : (IHttpActionResult)BadRequest(error);
            }
            FacturacionTiendaDTO informe = await _servicio
                .LeerFacturacionTiendaAsync(tiendaNormalizada, fechaDesde, fechaHasta)
                .ConfigureAwait(false);
            return Ok(informe);
        }

        /// <summary>
        /// NestoAPI#658: el mismo informe que <see cref="GetFacturacionTienda"/> en Excel (hojas «Facturas» y «Por cliente»).
        /// NestoAPI#719: con tipo «Acumulado», la hoja «Acumulado»; con «Comparativo», «Acumulado» y «Comparativo». Mismos parámetros.
        /// </summary>
        [HttpGet]
        [Route("api/Informes/FacturacionTienda/Excel")]
        public async Task<HttpResponseMessage> GetFacturacionTiendaExcel(string tienda = null, DateTime? desde = null, DateTime? hasta = null,
            string tipo = null, int? anios = null, string almacen = null)
        {
            string tipoNormalizado = GestorFacturacionTienda.NormalizarTipo(tipo);
            if (tipoNormalizado == null)
            {
                return new HttpResponseMessage(HttpStatusCode.BadRequest) { Content = new StringContent(MensajeTipoNoValido(tipo)) };
            }
            tienda = string.IsNullOrWhiteSpace(tienda) ? almacen : tienda;
            if (tipoNormalizado != GestorFacturacionTienda.TIPO_SEMANA)
            {
                HttpStatusCode? codigoAnual = ValidarFacturacionTiendaAnual(tienda, tipoNormalizado, hasta, anios, out string errorAnual,
                    out string tiendaAnual, out DateTime fechaHastaAnual, out int aniosAnteriores);
                if (codigoAnual.HasValue)
                {
                    return new HttpResponseMessage(codigoAnual.Value) { Content = new StringContent(errorAnual) };
                }
                FacturacionTiendaAnualDTO anual = await _servicio
                    .LeerFacturacionTiendaAnualAsync(tiendaAnual, fechaHastaAnual, aniosAnteriores)
                    .ConfigureAwait(false);
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new GeneradorExcelFacturacionTienda().GenerarExcel(anual)
                };
            }

            HttpStatusCode? codigo = ValidarFacturacionTienda(tienda, desde, hasta, out string error, out string tiendaNormalizada,
                out DateTime fechaDesde, out DateTime fechaHasta);
            if (codigo.HasValue)
            {
                return new HttpResponseMessage(codigo.Value)
                {
                    Content = new StringContent(error)
                };
            }
            FacturacionTiendaDTO informe = await _servicio
                .LeerFacturacionTiendaAsync(tiendaNormalizada, fechaDesde, fechaHasta)
                .ConfigureAwait(false);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new GeneradorExcelFacturacionTienda().GenerarExcel(informe)
            };
        }

        private static string MensajeTipoNoValido(string tipo) =>
            $"«{tipo}» no es un tipo del informe: tiene que ser {GestorFacturacionTienda.TIPO_SEMANA}, " +
            $"{GestorFacturacionTienda.TIPO_ACUMULADO} o {GestorFacturacionTienda.TIPO_COMPARATIVO}.";

        /// <summary>NestoAPI#719: permisos y tienda como la semana; «hasta» por defecto hoy; años del comparativo.</summary>
        private HttpStatusCode? ValidarFacturacionTiendaAnual(string tienda, string tipo, DateTime? hasta, int? anios, out string error,
            out string tiendaNormalizada, out DateTime fechaHasta, out int aniosAnteriores)
        {
            fechaHasta = default;
            aniosAnteriores = 0;
            HttpStatusCode? codigo = ValidarTiendaFacturacion(tienda, out error, out tiendaNormalizada);
            if (codigo.HasValue)
            {
                return codigo;
            }
            error = GestorFacturacionTienda.ResolverAniosAnteriores(tipo, anios, out aniosAnteriores);
            if (error != null)
            {
                return HttpStatusCode.BadRequest;
            }
            fechaHasta = (hasta ?? Ahora()).Date;
            if (fechaHasta.Year - aniosAnteriores < 1900)
            {
                error = "«hasta» no es una fecha válida.";
                return HttpStatusCode.BadRequest;
            }
            return null;
        }

        /// <summary>
        /// Sugerencia 648: el correo al que se manda el Excel si no se dice otro (el CorreoDefecto del usuario; null si no tiene),
        /// para que Nesto lo enseñe. Mismos permisos que el informe.
        /// GET api/Informes/FacturacionTienda/Correo
        /// </summary>
        [HttpGet]
        [Route("api/Informes/FacturacionTienda/Correo")]
        [ResponseType(typeof(CorreoUsuarioFacturacionTiendaDTO))]
        public IHttpActionResult GetCorreoFacturacionTienda()
        {
            if (!PuedeVerCualquierTienda() && !(User != null && User.IsInRoleSinDominio(Constantes.GruposSeguridad.TIENDAS)))
            {
                return Content(HttpStatusCode.Forbidden, MENSAJE_SIN_PERMISO_FACTURACION_TIENDA);
            }
            return Ok(new CorreoUsuarioFacturacionTiendaDTO { Correo = CorreoDelUsuarioActual() });
        }

        /// <summary>
        /// Sugerencia 648: el mismo Excel que <see cref="GetFacturacionTiendaExcel"/>, ADJUNTO en un correo al usuario (Nesto corre en
        /// el escritorio remoto, donde Office no tiene licencia). Mismos permisos y misma semana por defecto. Sin <c>Correo</c> en el
        /// cuerpo, a su CorreoDefecto; con él, a ese (si no es el suyo, solo de @nuevavision.es). Devuelve a qué correo se ha mandado.
        /// POST api/Informes/FacturacionTienda/Correo  { "Tienda": "ALC", "Desde": "2026-10-19", "Hasta": "2026-10-25", "Correo": null }
        /// </summary>
        [HttpPost]
        [Route("api/Informes/FacturacionTienda/Correo")]
        [ResponseType(typeof(CorreoFacturacionTiendaDTO))]
        public async Task<IHttpActionResult> PostCorreoFacturacionTienda([FromBody] PeticionCorreoFacturacionTiendaDTO peticion)
        {
            peticion = peticion ?? new PeticionCorreoFacturacionTiendaDTO();
            HttpStatusCode? codigo = ValidarFacturacionTienda(peticion.Tienda, peticion.Desde, peticion.Hasta, out string error,
                out string tiendaNormalizada, out DateTime fechaDesde, out DateTime fechaHasta);
            if (codigo.HasValue)
            {
                return codigo == HttpStatusCode.Forbidden ? Content(HttpStatusCode.Forbidden, error) : (IHttpActionResult)BadRequest(error);
            }
            string destinatario = CorreoFacturacionTienda.ResolverDestinatario(peticion.Correo, CorreoDelUsuarioActual(), out error);
            if (destinatario == null)
            {
                return BadRequest(error);
            }

            FacturacionTiendaDTO informe = await _servicio
                .LeerFacturacionTiendaAsync(tiendaNormalizada, fechaDesde, fechaHasta)
                .ConfigureAwait(false);
            byte[] excel = new GeneradorExcelFacturacionTienda().GenerarBytes(informe);
            bool enviado;
            using (System.Net.Mail.MailMessage correo = CorreoFacturacionTienda.Construir(informe, excel, destinatario))
            {
                enviado = _servicioCorreo.EnviarCorreoSMTP(correo);
            }
            if (!enviado)
            {
                ElmahHelper.Log(new Exception($"[Facturado en tienda 648] No se ha podido mandar el Excel de {tiendaNormalizada} " +
                    $"({fechaDesde:dd/MM/yyyy}-{fechaHasta:dd/MM/yyyy}) a {destinatario}."));
                return Content(HttpStatusCode.InternalServerError,
                    $"No se ha podido mandar el correo a {destinatario}. Inténtelo de nuevo dentro de un rato.");
            }
            return Ok(new CorreoFacturacionTiendaDTO
            {
                Correo = destinatario,
                Tienda = informe.Tienda,
                Desde = informe.Desde,
                Hasta = informe.Hasta,
                NumeroFacturas = informe.NumeroFacturas,
                TotalBaseImponible = informe.TotalBaseImponible,
                Total = informe.Total
            });
        }

        public const string MENSAJE_SIN_PERMISO_CORREO_ALTAS_BAJAS =
            "El correo de altas y bajas de las tiendas solo lo pueden mandar a mano Dirección, Informática y Compras.";

        /// <summary>
        /// NestoAPI#886: lo dado de alta y de baja en el stock de una tienda (REI, ALC): inventarios y «No está» o diferencias al enviar
        /// una reposición, valorado a PVP (nunca coste). Sin fechas, el mes natural anterior; máximo 366 días. Permisos y tienda: los
        /// MISMOS que <see cref="GetFacturacionTienda"/> (Dirección, Administración e Informática, cualquiera; cada tienda, la suya).
        /// GET api/Informes/AltasBajasTienda?almacen=REI&amp;desde=2026-11-01&amp;hasta=2026-11-30
        /// </summary>
        [HttpGet]
        [Route("api/Informes/AltasBajasTienda")]
        [ResponseType(typeof(AltasBajasTiendaDTO))]
        public async Task<IHttpActionResult> GetAltasBajasTienda(string almacen = null, DateTime? desde = null, DateTime? hasta = null)
        {
            HttpStatusCode? codigo = ValidarAltasBajasTienda(almacen, desde, hasta, out string error, out string tienda,
                out DateTime fechaDesde, out DateTime fechaHasta);
            if (codigo.HasValue)
            {
                return codigo == HttpStatusCode.Forbidden ? Content(HttpStatusCode.Forbidden, error) : (IHttpActionResult)BadRequest(error);
            }
            AltasBajasTiendaDTO informe = await _servicio.LeerAltasBajasTiendaAsync(tienda, fechaDesde, fechaHasta).ConfigureAwait(false);
            return Ok(informe);
        }

        /// <summary>NestoAPI#886: el mismo informe en Excel (hojas «Movimientos», «Aparece y desaparece» y «Resumen»).</summary>
        [HttpGet]
        [Route("api/Informes/AltasBajasTienda/Excel")]
        public async Task<HttpResponseMessage> GetAltasBajasTiendaExcel(string almacen = null, DateTime? desde = null, DateTime? hasta = null)
        {
            HttpStatusCode? codigo = ValidarAltasBajasTienda(almacen, desde, hasta, out string error, out string tienda,
                out DateTime fechaDesde, out DateTime fechaHasta);
            if (codigo.HasValue)
            {
                return new HttpResponseMessage(codigo.Value) { Content = new StringContent(error) };
            }
            AltasBajasTiendaDTO informe = await _servicio.LeerAltasBajasTiendaAsync(tienda, fechaDesde, fechaHasta).ConfigureAwait(false);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new GeneradorExcelAltasBajasTienda().GenerarExcel(informe)
            };
        }

        /// <summary>
        /// NestoAPI#886: manda a mano el correo de altas y bajas de una tienda (el mismo que el job mensual: a la tienda con copia a
        /// Compras). Solo Dirección, Informática y Compras. Sin movimientos no se manda nada (Enviado false y el porqué).
        /// POST api/Informes/AltasBajasTienda/Correo?almacen=REI&amp;desde=2026-11-01&amp;hasta=2026-11-30
        /// </summary>
        [HttpPost]
        [Route("api/Informes/AltasBajasTienda/Correo")]
        [ResponseType(typeof(CorreoAltasBajasTiendaDTO))]
        public async Task<IHttpActionResult> PostCorreoAltasBajasTienda(string almacen = null, DateTime? desde = null, DateTime? hasta = null)
        {
            if (!PuedeMandarCorreoAltasBajas())
            {
                return Content(HttpStatusCode.Forbidden, MENSAJE_SIN_PERMISO_CORREO_ALTAS_BAJAS);
            }
            string tienda = GestorFacturacionTienda.NormalizarTienda(almacen);
            if (tienda == null)
            {
                return BadRequest(string.IsNullOrWhiteSpace(almacen)
                    ? $"Diga la tienda: {string.Join(" o ", GestorFacturacionTienda.TIENDAS)}."
                    : $"«{almacen}» no es una tienda: tiene que ser {string.Join(" o ", GestorFacturacionTienda.TIENDAS)}.");
            }
            string error = GestorAltasBajasTienda.ResolverPeriodo(desde, hasta, Ahora(), out DateTime fechaDesde, out DateTime fechaHasta);
            if (error != null)
            {
                return BadRequest(error);
            }
            CorreoAltasBajasTiendaDTO resultado = await new EnviadorAltasBajasTienda(_servicio, _servicioCorreo)
                .EnviarAsync(tienda, fechaDesde, fechaHasta)
                .ConfigureAwait(false);
            if (resultado.NumeroMovimientos > 0 && !resultado.Enviado)
            {
                ElmahHelper.Log(new Exception($"[Altas y bajas tienda #886] {tienda} {fechaDesde:dd/MM/yyyy}-{fechaHasta:dd/MM/yyyy}: {resultado.Mensaje}"));
                return Content(HttpStatusCode.InternalServerError, resultado.Mensaje);
            }
            return Ok(resultado);
        }

        public const string MENSAJE_SIN_PERMISO_PERDIDA_DESCONOCIDA =
            "El informe de pérdida desconocida va a coste y solo lo pueden ver Dirección e Informática.";

        /// <summary>
        /// NestoAPI#893: la pérdida desconocida de ALG, REI y ALC mes a mes y acumulada desde el 1 de enero, a coste (precio medio de hoy):
        /// lo que falta y lo que sobra por inventario y por reposición, lo que cuadra entre almacenes y la pérdida de verdad, «En tránsito»
        /// aparte (#906) y los diarios a mano sin clasificar. Sin nada, este año hasta hoy; con <paramref name="anio"/> pasado, el año
        /// entero; con <paramref name="hasta"/>, de su 1 de enero a ese día. Solo Dirección e Informática.
        /// GET api/Informes/PerdidaDesconocida?anio=2027  ·  GET api/Informes/PerdidaDesconocida?hasta=2027-03-31
        /// </summary>
        [HttpGet]
        [Route("api/Informes/PerdidaDesconocida")]
        [ResponseType(typeof(PerdidaDesconocidaDTO))]
        public async Task<IHttpActionResult> GetPerdidaDesconocida(int? anio = null, DateTime? hasta = null)
        {
            HttpStatusCode? codigo = ValidarPerdidaDesconocida(anio, hasta, out string error, out DateTime fechaHasta);
            if (codigo.HasValue)
            {
                return codigo == HttpStatusCode.Forbidden ? Content(HttpStatusCode.Forbidden, error) : (IHttpActionResult)BadRequest(error);
            }
            PerdidaDesconocidaDTO informe = await _servicio.LeerPerdidaDesconocidaAsync(fechaHasta).ConfigureAwait(false);
            return Ok(informe);
        }

        /// <summary>NestoAPI#893: el mismo informe en Excel (hojas «Resumen», «Productos», «Diarios sin clasificar» y «Notas»).</summary>
        [HttpGet]
        [Route("api/Informes/PerdidaDesconocida/Excel")]
        public async Task<HttpResponseMessage> GetPerdidaDesconocidaExcel(int? anio = null, DateTime? hasta = null)
        {
            HttpStatusCode? codigo = ValidarPerdidaDesconocida(anio, hasta, out string error, out DateTime fechaHasta);
            if (codigo.HasValue)
            {
                return new HttpResponseMessage(codigo.Value) { Content = new StringContent(error) };
            }
            PerdidaDesconocidaDTO informe = await _servicio.LeerPerdidaDesconocidaAsync(fechaHasta).ConfigureAwait(false);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new GeneradorExcelPerdidaDesconocida().GenerarExcel(informe)
            };
        }

        private HttpStatusCode? ValidarPerdidaDesconocida(int? anio, DateTime? hasta, out string error, out DateTime fechaHasta)
        {
            fechaHasta = default;
            if (User == null || !(User.IsInRoleSinDominio(Constantes.GruposSeguridad.DIRECCION)
                || User.IsInRoleSinDominio(NovedadesController.GRUPO_INFORMATICA)
                || User.IsInRoleSinDominio(Constantes.GruposSeguridad.INFORMATICA)))
            {
                error = MENSAJE_SIN_PERMISO_PERDIDA_DESCONOCIDA;
                return HttpStatusCode.Forbidden;
            }
            error = GestorPerdidaDesconocida.ResolverPeriodo(anio, hasta, Ahora(), out _, out fechaHasta);
            return error == null ? (HttpStatusCode?)null : HttpStatusCode.BadRequest;
        }

        private bool PuedeMandarCorreoAltasBajas()
        {
            return User != null && (User.IsInRoleSinDominio(Constantes.GruposSeguridad.DIRECCION)
                || User.IsInRoleSinDominio(NovedadesController.GRUPO_INFORMATICA)
                || User.IsInRoleSinDominio(Constantes.GruposSeguridad.INFORMATICA)
                || User.IsInRoleSinDominio(Constantes.GruposSeguridad.COMPRAS));
        }

        /// <summary>NestoAPI#886: permisos y tienda como FacturacionTienda; periodo por defecto el mes anterior.</summary>
        private HttpStatusCode? ValidarAltasBajasTienda(string almacen, DateTime? desde, DateTime? hasta, out string error,
            out string tienda, out DateTime fechaDesde, out DateTime fechaHasta)
        {
            fechaDesde = fechaHasta = default;
            HttpStatusCode? codigo = ValidarTiendaFacturacion(almacen, out error, out tienda);
            if (codigo.HasValue)
            {
                return codigo;
            }
            error = GestorAltasBajasTienda.ResolverPeriodo(desde, hasta, Ahora(), out fechaDesde, out fechaHasta);
            return error == null ? (HttpStatusCode?)null : HttpStatusCode.BadRequest;
        }

        private string UsuarioSinDominio()
        {
            string nombre = User?.Identity?.IsAuthenticated == true ? User.Identity.Name : null;
            if (string.IsNullOrWhiteSpace(nombre))
            {
                return null;
            }
            return (nombre.Contains("\\") ? nombre.Substring(nombre.LastIndexOf('\\') + 1) : nombre).Trim();
        }

        private string CorreoDelUsuarioActual()
        {
            string usuario = UsuarioSinDominio();
            return usuario == null ? null : CorreoDelUsuario(usuario)?.Trim();
        }

        private bool PuedeVerCualquierTienda()
        {
            return User != null && (User.IsInRoleSinDominio(Constantes.GruposSeguridad.DIRECCION)
                || User.IsInRoleSinDominio(Constantes.GruposSeguridad.ADMINISTRACION)
                || User.IsInRoleSinDominio(NovedadesController.GRUPO_INFORMATICA));
        }

        private string AlmacenDelUsuarioActual()
        {
            string sinDominio = UsuarioSinDominio();
            return sinDominio == null ? null : AlmacenDelUsuario(sinDominio)?.Trim();
        }

        /// <summary>Null si se puede consultar; si no, 400 o 403 con su mensaje en <paramref name="error"/>.</summary>
        private HttpStatusCode? ValidarFacturacionTienda(string tienda, DateTime? desde, DateTime? hasta, out string error,
            out string tiendaNormalizada, out DateTime fechaDesde, out DateTime fechaHasta)
        {
            fechaDesde = fechaHasta = default;
            HttpStatusCode? codigo = ValidarTiendaFacturacion(tienda, out error, out tiendaNormalizada);
            if (codigo.HasValue)
            {
                return codigo;
            }
            error = GestorFacturacionTienda.ResolverPeriodo(desde, hasta, Ahora(), out fechaDesde, out fechaHasta);
            return error == null ? (HttpStatusCode?)null : HttpStatusCode.BadRequest;
        }

        /// <summary>Permisos y tienda: null si vale; si no, 400 o 403 con su mensaje en <paramref name="error"/>.</summary>
        private HttpStatusCode? ValidarTiendaFacturacion(string tienda, out string error, out string tiendaNormalizada)
        {
            tiendaNormalizada = null;
            bool cualquiera = PuedeVerCualquierTienda();
            bool esTienda = User != null && User.IsInRoleSinDominio(Constantes.GruposSeguridad.TIENDAS);
            if (!cualquiera && !esTienda)
            {
                error = MENSAJE_SIN_PERMISO_FACTURACION_TIENDA;
                return HttpStatusCode.Forbidden;
            }
            string pedida = string.IsNullOrWhiteSpace(tienda) ? null : GestorFacturacionTienda.NormalizarTienda(tienda);
            if (!string.IsNullOrWhiteSpace(tienda) && pedida == null)
            {
                error = $"«{tienda}» no es una tienda: tiene que ser {string.Join(" o ", GestorFacturacionTienda.TIENDAS)}.";
                return HttpStatusCode.BadRequest;
            }
            string suya = pedida == null || !cualquiera ? GestorFacturacionTienda.NormalizarTienda(AlmacenDelUsuarioActual()) : null;
            if (cualquiera)
            {
                tiendaNormalizada = pedida ?? suya;
                if (tiendaNormalizada == null)
                {
                    error = $"Diga la tienda: {string.Join(" o ", GestorFacturacionTienda.TIENDAS)}.";
                    return HttpStatusCode.BadRequest;
                }
            }
            else
            {
                if (suya == null)
                {
                    error = GestorFacturacionTienda.MENSAJE_SIN_TIENDA;
                    return HttpStatusCode.Forbidden;
                }
                if (pedida != null && pedida != suya)
                {
                    error = GestorFacturacionTienda.MENSAJE_SOLO_SU_TIENDA;
                    return HttpStatusCode.Forbidden;
                }
                tiendaNormalizada = suya;
            }
            error = null;
            return null;
        }

        [HttpGet]
        [Route("api/Informes/ResumenVentas")]
        [ResponseType(typeof(List<ResumenVentasDTO>))]
        public async Task<IHttpActionResult> GetResumenVentas(DateTime fechaDesde, DateTime fechaHasta, bool soloFacturas, bool separarUnionLaser = false)
        {
            List<ResumenVentasDTO> lista = await LeerResumenVentasAsync(fechaDesde, fechaHasta, soloFacturas).ConfigureAwait(false);

            if (!separarUnionLaser)
            {
                return Ok(lista);
            }

            // Sugerencia 1533: el oficial tal cual y, al lado, la parte de Unión Láser restada (campos aditivos).
            return Ok(await SepararUnionLaserAsync(lista, fechaDesde, fechaHasta, soloFacturas).ConfigureAwait(false));
        }

        internal const string MENSAJE_UNION_LASER_ANTES_2022 = "El informe con Unión Láser aparte solo está disponible para periodos desde el 01/01/2022.";

        /// <summary>
        /// Sugerencia 1533 (01/12/26): la variante del jefe de ventas. El oficial ya está leído (no cambia ni un céntimo); se lee aparte
        /// solo la parte de Unión Láser y se resta (<see cref="GestorResumenVentasUnionLaser.Separar"/>). Antes de 2022 el procedimiento
        /// devuelve otra cosa (una columna por empresa) y la variante no tiene sentido.
        /// </summary>
        private async Task<List<ResumenVentasUnionLaserDTO>> SepararUnionLaserAsync(List<ResumenVentasDTO> oficial, DateTime fechaDesde, DateTime fechaHasta, bool soloFacturas)
        {
            if (!GeneradorPdfResumenVentas.UsarLayoutComparativo(fechaDesde))
            {
                throw new NestoBusinessException(MENSAJE_UNION_LASER_ANTES_2022) { StatusCode = HttpStatusCode.BadRequest };
            }

            List<VentaUnionLaserDTO> unionLaser;
            try
            {
                unionLaser = await _servicio.LeerResumenVentasUnionLaserAsync(fechaDesde, fechaHasta, soloFacturas).ConfigureAwait(false);
            }
            catch (Exception ex) when (InformesService.EsTiempoDeEspera(ex))
            {
                throw new NestoBusinessException(MENSAJE_INFORME_TARDA, ex)
                {
                    StatusCode = HttpStatusCode.ServiceUnavailable,
                    RegistrarEnLog = true
                };
            }

            return GestorResumenVentasUnionLaser.Separar(oficial, unionLaser);
        }

        internal const string MENSAJE_INFORME_TARDA = "El informe está tardando más de lo normal: vuelva a pedirlo en un momento o acorte el periodo.";

        /// <summary>
        /// ELMAH 30/11/26: con un año entero el procedimiento agotó el tiempo de espera y Nesto recibió un 500 pelado. Ahora, ante un
        /// tiempo de espera, un 503 con un mensaje para el usuario (va a ELMAH igual, con el error de SQL dentro).
        /// </summary>
        private async Task<List<ResumenVentasDTO>> LeerResumenVentasAsync(DateTime fechaDesde, DateTime fechaHasta, bool soloFacturas)
        {
            try
            {
                return await _servicio.LeerResumenVentasAsync(fechaDesde, fechaHasta, soloFacturas).ConfigureAwait(false);
            }
            catch (Exception ex) when (InformesService.EsTiempoDeEspera(ex))
            {
                throw new NestoBusinessException(MENSAJE_INFORME_TARDA, ex)
                {
                    StatusCode = HttpStatusCode.ServiceUnavailable,
                    RegistrarEnLog = true
                };
            }
        }

        /// <summary>
        /// Render del informe Resumen de ventas en PDF (QuestPDF), vista comparativa Año Actual vs.
        /// Año Anterior, para que Nesto lo descargue en vez de renderizar el RDLC en local.
        /// </summary>
        [HttpGet]
        [Route("api/Informes/ResumenVentas/Pdf")]
        public async Task<HttpResponseMessage> GetResumenVentasPdf(DateTime fechaDesde, DateTime fechaHasta, bool soloFacturas, bool separarUnionLaser = false)
        {
            List<ResumenVentasDTO> datos = await LeerResumenVentasAsync(fechaDesde, fechaHasta, soloFacturas).ConfigureAwait(false);

            GeneradorPdfResumenVentas generador = new GeneradorPdfResumenVentas();
            if (separarUnionLaser)
            {
                // Sugerencia 1533: PDF aparte, en horizontal y con el subtítulo «Unión Láser aparte». El oficial no pasa por aquí.
                List<ResumenVentasUnionLaserDTO> filas = await SepararUnionLaserAsync(datos, fechaDesde, fechaHasta, soloFacturas).ConfigureAwait(false);
                HttpResponseMessage variante = new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = generador.GenerarPdfUnionLaserAparte(filas, fechaDesde, fechaHasta, soloFacturas)
                };
                variante.Content.Headers.ContentType = new MediaTypeHeaderValue("application/pdf");
                return variante;
            }

            HttpResponseMessage result = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = generador.GenerarPdf(datos, fechaDesde, fechaHasta, soloFacturas)
            };
            result.Content.Headers.ContentType = new MediaTypeHeaderValue("application/pdf");
            return result;
        }

        [HttpGet]
        [Route("api/Informes/ControlPedidos")]
        [ResponseType(typeof(List<ControlPedidosDTO>))]
        public async Task<IHttpActionResult> GetControlPedidos()
        {
            List<ControlPedidosDTO> lista = await _servicio
                .LeerControlPedidosAsync()
                .ConfigureAwait(false);

            return Ok(lista);
        }

        /// <summary>
        /// Render del informe Control de pedidos en PDF (QuestPDF), para que Nesto lo descargue
        /// en vez de renderizar el RDLC ControlPedidos.rdlc en local.
        /// </summary>
        [HttpGet]
        [Route("api/Informes/ControlPedidos/Pdf")]
        public async Task<HttpResponseMessage> GetControlPedidosPdf()
        {
            List<ControlPedidosDTO> lineas = await _servicio
                .LeerControlPedidosAsync()
                .ConfigureAwait(false);

            GeneradorPdfControlPedidos generador = new GeneradorPdfControlPedidos();
            HttpResponseMessage result = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = generador.GenerarPdf(lineas)
            };
            result.Content.Headers.ContentType = new MediaTypeHeaderValue("application/pdf");
            return result;
        }

        [HttpGet]
        [Route("api/Informes/DetalleRapports")]
        [ResponseType(typeof(List<DetalleRapportsDTO>))]
        public async Task<IHttpActionResult> GetDetalleRapports(DateTime fechaDesde, DateTime fechaHasta, string listaVendedores = "")
        {
            List<DetalleRapportsDTO> lista = await _servicio
                .LeerDetalleRapportsAsync(fechaDesde, fechaHasta, listaVendedores)
                .ConfigureAwait(false);

            return Ok(lista);
        }

        /// <summary>
        /// Render del informe de detalle de rapports en PDF (QuestPDF), para que Nesto lo descargue
        /// en vez de renderizar el RDLC DetalleRapports.rdlc en local (Nesto#340).
        /// </summary>
        [HttpGet]
        [Route("api/Informes/DetalleRapports/Pdf")]
        public async Task<HttpResponseMessage> GetDetalleRapportsPdf(DateTime fechaDesde, DateTime fechaHasta, string listaVendedores = "")
        {
            List<DetalleRapportsDTO> datos = await _servicio
                .LeerDetalleRapportsAsync(fechaDesde, fechaHasta, listaVendedores)
                .ConfigureAwait(false);

            GeneradorPdfDetalleRapports generador = new GeneradorPdfDetalleRapports();
            HttpResponseMessage result = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = generador.GenerarPdf(fechaDesde, fechaHasta, datos)
            };
            result.Content.Headers.ContentType = new MediaTypeHeaderValue("application/pdf");
            return result;
        }

        [HttpGet]
        [Route("api/Informes/ExtractoContable")]
        [ResponseType(typeof(List<ExtractoContableDTO>))]
        public async Task<IHttpActionResult> GetExtractoContable(string empresa, string cuenta, DateTime fechaDesde, DateTime fechaHasta)
        {
            List<ExtractoContableDTO> lista = await _servicio
                .LeerExtractoContableAsync(empresa, cuenta, fechaDesde, fechaHasta)
                .ConfigureAwait(false);

            return Ok(lista);
        }

        /// <summary>
        /// Render del "EXTRACTO CONTABLE" (libro mayor de una cuenta) en PDF (QuestPDF), para que Nesto
        /// lo descargue en vez de renderizar el RDLC ExtractoContable.rdlc en local (Nesto#340, Fase 2).
        /// </summary>
        [HttpGet]
        [Route("api/Informes/ExtractoContable/Pdf")]
        public async Task<HttpResponseMessage> GetExtractoContablePdf(string empresa, string cuenta, DateTime fechaDesde, DateTime fechaHasta)
        {
            List<ExtractoContableDTO> lineas = await _servicio
                .LeerExtractoContableAsync(empresa, cuenta, fechaDesde, fechaHasta)
                .ConfigureAwait(false);

            GeneradorPdfExtractoContable generador = new GeneradorPdfExtractoContable();
            HttpResponseMessage result = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = generador.GenerarPdf(cuenta, fechaDesde, fechaHasta, lineas)
            };
            result.Content.Headers.ContentType = new MediaTypeHeaderValue("application/pdf");
            return result;
        }

        /// <summary>
        /// Issue Nesto#349 Fase 2a: apuntes del extracto contable de un proveedor concreto
        /// (p. ej. 999 = Amazon) en el rango indicado. Pensado para alimentar el Cuadre
        /// Canales Externos en el lado Nesto.
        /// </summary>
        [HttpGet]
        [Route("api/Informes/ExtractoProveedor")]
        [ResponseType(typeof(List<ExtractoProveedorDTO>))]
        public async Task<IHttpActionResult> GetExtractoProveedor(string empresa, string proveedor, DateTime fechaDesde, DateTime fechaHasta)
        {
            List<ExtractoProveedorDTO> lista = await _servicio
                .LeerExtractoProveedorAsync(empresa, proveedor, fechaDesde, fechaHasta)
                .ConfigureAwait(false);

            return Ok(lista);
        }

        /// <summary>
        /// Issue NestoAPI#164 (Nesto#349 Fase 4): saldo acumulado de una cuenta 555 a una
        /// fecha de corte, con identificación de movimientos abiertos (no compensados) y
        /// su antigüedad. Algoritmo en 3 pasadas: AmazonOrderId / NumeroDocumento / FIFO.
        /// </summary>
        [HttpGet]
        [Route("api/Informes/SaldoCuenta555")]
        [ResponseType(typeof(SaldoCuenta555ResultadoDto))]
        public async Task<IHttpActionResult> GetSaldoCuenta555(string empresa, string cuenta, DateTime fechaCorte)
        {
            SaldoCuenta555ResultadoDto resultado = await _servicio
                .LeerSaldoCuenta555Async(empresa, cuenta, fechaCorte)
                .ConfigureAwait(false);

            return Ok(resultado);
        }

        [HttpGet]
        [Route("api/Informes/UbicacionesInventario")]
        [ResponseType(typeof(List<UbicacionesInventarioDTO>))]
        public async Task<IHttpActionResult> GetUbicacionesInventario(string empresa = "1")
        {
            List<UbicacionesInventarioDTO> lista = await _servicio
                .LeerUbicacionesInventarioAsync(empresa)
                .ConfigureAwait(false);

            return Ok(lista);
        }

        [HttpGet]
        [Route("api/Informes/UbicacionesInventario/Pdf")]
        public async Task<HttpResponseMessage> GetUbicacionesInventarioPdf(string empresa = "1")
        {
            List<UbicacionesInventarioDTO> lista = await _servicio
                .LeerUbicacionesInventarioAsync(empresa)
                .ConfigureAwait(false);

            GeneradorPdfUbicacionesInventario generador = new GeneradorPdfUbicacionesInventario();
            HttpResponseMessage result = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = generador.GenerarPdf(lista)
            };
            result.Content.Headers.ContentType = new MediaTypeHeaderValue("application/pdf");
            return result;
        }

        [HttpGet]
        [Route("api/Informes/KitsQueSePuedenMontar")]
        [ResponseType(typeof(List<KitsQueSePuedenMontarDTO>))]
        public async Task<IHttpActionResult> GetKitsQueSePuedenMontar(string empresa, string fecha, string almacen, string filtroRutas)
        {
            List<KitsQueSePuedenMontarDTO> lista = await _servicio
                .LeerKitsQueSePuedenMontarAsync(empresa, fecha, almacen, filtroRutas)
                .ConfigureAwait(false);

            return Ok(lista);
        }

        /// <summary>
        /// Render del informe "Kits que se pueden montar o desmontar" en PDF (QuestPDF), para que
        /// Nesto lo descargue en vez de renderizar el RDLC KitsQueSePuedenMontar.rdlc en local.
        /// </summary>
        [HttpGet]
        [Route("api/Informes/KitsQueSePuedenMontar/Pdf")]
        public async Task<HttpResponseMessage> GetKitsQueSePuedenMontarPdf(string empresa, string fecha, string almacen, string filtroRutas)
        {
            List<KitsQueSePuedenMontarDTO> kits = await _servicio
                .LeerKitsQueSePuedenMontarAsync(empresa, fecha, almacen, filtroRutas)
                .ConfigureAwait(false);

            GeneradorPdfKitsQueSePuedenMontar generador = new GeneradorPdfKitsQueSePuedenMontar();
            HttpResponseMessage result = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = generador.GenerarPdf(kits)
            };
            result.Content.Headers.ContentType = new MediaTypeHeaderValue("application/pdf");
            return result;
        }

        [HttpGet]
        [Route("api/Informes/MontarKitProductos")]
        [ResponseType(typeof(List<MontarKitProductosDTO>))]
        public async Task<IHttpActionResult> GetMontarKitProductos(int traspaso)
        {
            List<MontarKitProductosDTO> lista = await _servicio
                .LeerMontarKitProductosAsync(traspaso)
                .ConfigureAwait(false);

            return Ok(lista);
        }

        /// <summary>
        /// Render del informe "Montar kit" en PDF (QuestPDF), para que Nesto lo descargue en vez
        /// de renderizar el RDLC MontarKitProductos.rdlc en local (Nesto#340).
        /// </summary>
        [HttpGet]
        [Route("api/Informes/MontarKitProductos/Pdf")]
        public async Task<HttpResponseMessage> GetMontarKitProductosPdf(int traspaso)
        {
            List<MontarKitProductosDTO> datos = await _servicio
                .LeerMontarKitProductosAsync(traspaso)
                .ConfigureAwait(false);

            GeneradorPdfMontarKitProductos generador = new GeneradorPdfMontarKitProductos();
            HttpResponseMessage result = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = generador.GenerarPdf(traspaso, datos)
            };
            result.Content.Headers.ContentType = new MediaTypeHeaderValue("application/pdf");
            return result;
        }

        // Nesto#340 (Fase 2): PDF de etiquetas de tienda server-side (QuestPDF), sustituyendo
        // el render RDLC local de ProductoViewModel. etiquetaPrimera = primera posición libre
        // de la hoja (para aprovechar hojas de etiquetas empezadas). El cliente lo consume
        // tras el flag por usuario MotorPdfEtiquetasTienda (papel precortado: validar antes).
        [HttpGet]
        [Route("api/Informes/EtiquetasTienda/Pdf")]
        public async Task<HttpResponseMessage> GetEtiquetasTiendaPdf(string productos, int etiquetaPrimera = 1)
        {
            List<string> lista = (productos ?? string.Empty)
                .Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(p => p.Trim())
                .Where(p => p.Length > 0)
                .ToList();
            List<EtiquetasTiendaDTO> datos = await _servicio
                .LeerEtiquetasTiendaAsync(lista)
                .ConfigureAwait(false);

            GeneradorPdfEtiquetasTienda generador = new GeneradorPdfEtiquetasTienda();
            HttpResponseMessage result = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = await generador.GenerarPdf(datos, etiquetaPrimera).ConfigureAwait(false)
            };
            result.Content.Headers.ContentType = new MediaTypeHeaderValue("application/pdf");
            return result;
        }

        [HttpGet]
        [Route("api/Informes/Picking")]
        [ResponseType(typeof(List<PickingDTO>))]
        public async Task<IHttpActionResult> GetPicking(int picking, string empresa = "1", int personas = 1)
        {
            List<PickingDTO> lista = await _servicio
                .LeerPickingAsync(picking, empresa, personas)
                .ConfigureAwait(false);

            return Ok(lista);
        }

        [HttpGet]
        [Route("api/Informes/UltimoPicking")]
        [ResponseType(typeof(int))]
        public async Task<IHttpActionResult> GetUltimoPicking()
        {
            int ultimo = await _servicio
                .LeerUltimoPickingAsync()
                .ConfigureAwait(false);

            return Ok(ultimo);
        }

        [HttpGet]
        [Route("api/Informes/Packing")]
        [ResponseType(typeof(List<PackingDTO>))]
        public async Task<IHttpActionResult> GetPacking(int picking, int personas = 1)
        {
            List<PackingDTO> lista = await _servicio
                .LeerPackingAsync(picking, personas)
                .ConfigureAwait(false);

            return Ok(lista);
        }

        // Nesto#340 (RDLC -> QuestPDF): el render de Picking/Packing pasa al backend.
        [HttpGet]
        [Route("api/Informes/Picking/Pdf")]
        public async Task<HttpResponseMessage> GetPickingPdf(int picking, string empresa = "1", int personas = 1)
        {
            List<PickingDTO> lista = await _servicio
                .LeerPickingAsync(picking, empresa, personas)
                .ConfigureAwait(false);

            GeneradorPdfPicking generador = new GeneradorPdfPicking();
            HttpResponseMessage result = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = generador.GenerarPdf(picking, lista)
            };
            result.Content.Headers.ContentType = new MediaTypeHeaderValue("application/pdf");
            return result;
        }

        [HttpGet]
        [Route("api/Informes/Packing/Pdf")]
        public async Task<HttpResponseMessage> GetPackingPdf(int picking, int personas = 1)
        {
            List<PackingDTO> lista = await _servicio
                .LeerPackingAsync(picking, personas)
                .ConfigureAwait(false);
            // Sugerencia 1696: «Este comentario ya salió en la entrega del …» junto al comentario de picking
            Dictionary<int, string> avisosComentario = await _servicio
                .LeerAvisosComentarioPackingAsync(picking, lista)
                .ConfigureAwait(false);

            GeneradorPdfPacking generador = new GeneradorPdfPacking();
            HttpResponseMessage result = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = generador.GenerarPdf(picking, lista, avisosComentario)
            };
            result.Content.Headers.ContentType = new MediaTypeHeaderValue("application/pdf");
            return result;
        }

        [HttpGet]
        [Route("api/Informes/ManifiestoAgencia")]
        [ResponseType(typeof(List<ManifiestoAgenciaDTO>))]
        public async Task<IHttpActionResult> GetManifiestoAgencia(string empresa, int agencia, DateTime fecha)
        {
            List<ManifiestoAgenciaDTO> lista = await _servicio
                .LeerManifiestoAgenciaAsync(empresa, agencia, fecha)
                .ConfigureAwait(false);

            return Ok(lista);
        }

        // Nesto#340 (RDLC→QuestPDF): el manifiesto de agencia se renderiza en el backend;
        // Nesto solo descarga el PDF (sustituye al ManifiestoAgencia.rdlc local).
        [HttpGet]
        [Route("api/Informes/ManifiestoAgencia/Pdf")]
        public async Task<HttpResponseMessage> GetManifiestoAgenciaPdf(string empresa, int agencia, DateTime fecha)
        {
            List<ManifiestoAgenciaDTO> lista = await _servicio
                .LeerManifiestoAgenciaAsync(empresa, agencia, fecha)
                .ConfigureAwait(false);
            string nombreAgencia = await _servicio.LeerNombreAgenciaAsync(agencia).ConfigureAwait(false);

            GeneradorPdfManifiestoAgencia generador = new GeneradorPdfManifiestoAgencia();
            HttpResponseMessage result = new HttpResponseMessage(HttpStatusCode.OK)
            {
                // Sugerencia 1257: el reparto propio, un manifiesto por ruta; las demás agencias, como siempre
                Content = generador.GenerarPdf(lista, nombreAgencia, fecha,
                    Infraestructure.Agencias.RepartoPropio.ReembolsoRepartoPropio.EsAgenciaRepartoPropio(agencia))
            };
            result.Content.Headers.ContentType = new MediaTypeHeaderValue("application/pdf");
            return result;
        }

        [HttpGet]
        [Route("api/Informes/Remesa")]
        [ResponseType(typeof(RemesaInformeDTO))]
        public async Task<IHttpActionResult> GetRemesa(string empresa, int numero)
        {
            RemesaInformeDTO remesa = await _servicio
                .LeerRemesaAsync(empresa, numero)
                .ConfigureAwait(false);

            if (remesa == null)
            {
                return NotFound();
            }
            return Ok(remesa);
        }

        // NestoAPI#353: informe de remesa renderizado en el backend (sustituye al informe
        // antiguo de VB6); Nesto lo descarga al crear la remesa o desde el listado.
        [HttpGet]
        [Route("api/Informes/Remesa/Pdf")]
        public async Task<HttpResponseMessage> GetRemesaPdf(string empresa, int numero)
        {
            RemesaInformeDTO remesa = await _servicio
                .LeerRemesaAsync(empresa, numero)
                .ConfigureAwait(false);

            if (remesa == null)
            {
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            }

            GeneradorPdfRemesa generador = new GeneradorPdfRemesa();
            HttpResponseMessage result = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = generador.GenerarPdf(remesa)
            };
            result.Content.Headers.ContentType = new MediaTypeHeaderValue("application/pdf");
            return result;
        }

        // NestoAPI#350: balance o cuenta de resultados (BPY, PGP...) definido en las tablas
        // Balances/LinBalance, calculado para el periodo indicado y su año anterior.
        [HttpGet]
        [Route("api/Informes/Balance")]
        [ResponseType(typeof(BalanceInformeDTO))]
        public async Task<IHttpActionResult> GetBalance(string empresa, string numero, DateTime desde, DateTime hasta)
        {
            BalanceInformeDTO balance = await _servicio
                .LeerBalanceAsync(empresa, numero, desde, hasta)
                .ConfigureAwait(false);

            if (balance == null)
            {
                return NotFound();
            }
            return Ok(balance);
        }

        [HttpGet]
        [Route("api/Informes/Balance/Pdf")]
        public async Task<HttpResponseMessage> GetBalancePdf(string empresa, string numero, DateTime desde, DateTime hasta)
        {
            BalanceInformeDTO balance = await _servicio
                .LeerBalanceAsync(empresa, numero, desde, hasta)
                .ConfigureAwait(false);

            if (balance == null)
            {
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            }

            GeneradorPdfBalance generador = new GeneradorPdfBalance();
            HttpResponseMessage result = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = generador.GenerarPdf(balance)
            };
            result.Content.Headers.ContentType = new MediaTypeHeaderValue("application/pdf");
            return result;
        }

        [HttpGet]
        [Route("api/Informes/PedidoCompra")]
        [ResponseType(typeof(PedidoCompraInformeDTO))]
        public async Task<IHttpActionResult> GetPedidoCompra(string empresa, int pedido)
        {
            PedidoCompraInformeDTO resultado = await _servicio
                .LeerPedidoCompraAsync(empresa, pedido)
                .ConfigureAwait(false);

            if (resultado == null) return NotFound();
            return Ok(resultado);
        }

        /// <summary>
        /// Render de la "ORDEN DE COMPRA" a proveedor en PDF (QuestPDF), para que Nesto lo descargue
        /// en vez de renderizar el RDLC PedidoCompra.rdlc en local (Nesto#340/#386). Lleva el sello
        /// Madrid Excelente (NestoAPI#244). Si el pedido no existe devuelve 404.
        /// </summary>
        [HttpGet]
        [Route("api/Informes/PedidoCompra/Pdf")]
        public async Task<HttpResponseMessage> GetPedidoCompraPdf(string empresa, int pedido)
        {
            PedidoCompraInformeDTO resultado = await _servicio
                .LeerPedidoCompraAsync(empresa, pedido)
                .ConfigureAwait(false);

            if (resultado == null)
            {
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            }

            GeneradorPdfPedidoCompra generador = new GeneradorPdfPedidoCompra();
            HttpResponseMessage result = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = generador.GenerarPdf(resultado)
            };
            result.Content.Headers.ContentType = new MediaTypeHeaderValue("application/pdf");
            return result;
        }

        /// <summary>
        /// Render de la "ORDEN DE COMPRA" a proveedor en Excel (.xlsx, ClosedXML), mismo contenido que
        /// el PDF. Algunos proveedores prefieren el Excel; objetivo: eliminar el RDLC que hoy lo genera.
        /// Si el pedido no existe devuelve 404.
        /// </summary>
        [HttpGet]
        [Route("api/Informes/PedidoCompra/Excel")]
        public async Task<HttpResponseMessage> GetPedidoCompraExcel(string empresa, int pedido)
        {
            PedidoCompraInformeDTO resultado = await _servicio
                .LeerPedidoCompraAsync(empresa, pedido)
                .ConfigureAwait(false);

            if (resultado == null)
            {
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            }

            GeneradorExcelPedidoCompra generador = new GeneradorExcelPedidoCompra();
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = generador.GenerarExcel(resultado)
            };
        }

        [HttpGet]
        [Route("api/Informes/EtiquetasTienda")]
        [ResponseType(typeof(List<EtiquetasTiendaDTO>))]
        public async Task<IHttpActionResult> GetEtiquetasTienda(string productos)
        {
            var lista = (productos ?? string.Empty)
                .Split(',')
                .Select(p => p.Trim())
                .Where(p => !string.IsNullOrEmpty(p))
                .Distinct()
                .ToList();

            List<EtiquetasTiendaDTO> resultado = await _servicio
                .LeerEtiquetasTiendaAsync(lista)
                .ConfigureAwait(false);

            return Ok(resultado);
        }
    }
}
