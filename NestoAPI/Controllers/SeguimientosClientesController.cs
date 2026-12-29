using NestoAPI.Infraestructure;
using NestoAPI.Infraestructure.Calidad.Tablero;
using NestoAPI.Infraestructure.Rapports;
using NestoAPI.Infraestructure.Vendedores;
using NestoAPI.Infraestructure.Clientes;
using NestoAPI.Models;
using NestoAPI.Models.Rapports;
using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.Configuration;
using System.Data;
using System.Data.Entity;
using System.Data.Entity.Infrastructure;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Mail;
using System.Text;
using System.Threading.Tasks;
using System.Web.Http;
using System.Web.Http.Description;

namespace NestoAPI.Controllers
{
    public partial class SeguimientosClientesController : ApiController
    {
        private readonly NVEntities db = new NVEntities();
        private readonly IServicioCorreoElectronico _servicioCorreoElectronico;

        // Carlos 13/03/17: lo pongo para desactivar el Lazy Loading
        public SeguimientosClientesController(IServicioCorreoElectronico servicioCorreoElectronico)
        {
            db.Configuration.LazyLoadingEnabled = false;
            _servicioCorreoElectronico = servicioCorreoElectronico;
        }

        /// <summary>
        /// Carlos 27/11/26 (NestoAPI#876): las fichas equivalentes del cliente (duplicadas o de un cambio de forma fiscal), para
        /// <c>incluirEquivalentes</c>. Solo en lectura. Sustituible en los tests.
        /// </summary>
        internal IClientesEquivalentes ClientesEquivalentes
        {
            get => clientesEquivalentes ?? (clientesEquivalentes = new ClientesEquivalentes());
            set => clientesEquivalentes = value;
        }
        private IClientesEquivalentes clientesEquivalentes;

        /// <summary>
        /// Los rapports del cliente y contacto pedidos y, con <paramref name="otrasFichas"/> (sus equivalentes), los de esas fichas en
        /// TODOS sus contactos: los números de contacto de una ficha duplicada no tienen por qué ser los mismos. Sin otras fichas, el
        /// filtro de siempre.
        /// </summary>
        internal static IQueryable<SeguimientoCliente> DelCliente(IQueryable<SeguimientoCliente> seguimientos, string empresa, string cliente, string contacto,
            IReadOnlyCollection<string> otrasFichas)
        {
            if (otrasFichas == null || otrasFichas.Count == 0)
            {
                return seguimientos.Where(s => s.Empresa == empresa && s.Número == cliente && s.Contacto == contacto);
            }
            List<string> otras = otrasFichas.ToList();
            return seguimientos.Where(s => s.Empresa == empresa && ((s.Número == cliente && s.Contacto == contacto) || otras.Contains(s.Número)));
        }

        private List<string> OtrasFichas(string empresa, string cliente, bool incluirEquivalentes)
            => incluirEquivalentes
                ? ConsultaConEquivalentes.Otras(ConsultaConEquivalentes.Clientes(ClientesEquivalentes, empresa, cliente, true), cliente)
                : new List<string>();

        // GET: api/SeguimientosClientes
        // Carlos 27/11/26 (NestoAPI#876): incluirEquivalentes opcional, false por defecto (Nesto y NestoApp no cambian): con true, también
        // los rapports de sus fichas equivalentes; cada uno dice de qué ficha es en «Cliente».
        public IQueryable<SeguimientoClienteDTO> GetSeguimientosClientes(string empresa, string cliente, string contacto, bool incluirEquivalentes = false)
        {
            DateTime fechaDesde = DateTime.Today.AddYears(-3);
            return ConResultado(DelCliente(db.SeguimientosClientes
                .Include(s => s.Cliente), empresa, cliente, contacto, OtrasFichas(empresa, cliente, incluirEquivalentes))
                .Where(s => s.Fecha >= fechaDesde)
                .Select(s => new SeguimientoClienteDTO
                {
                    Aparatos = s.Aparatos,
                    Aviso = s.Aviso,
                    Cliente = s.Número.Trim(),
                    ClienteNuevo = s.ClienteNuevo,
                    Comentarios = s.Comentarios,
                    Contacto = s.Contacto.Trim(),
                    Direccion = s.Cliente.Dirección,
                    Empresa = s.Empresa.Trim(),
                    Estado = (SeguimientoClienteDTO.EstadoSeguimientoDTO)s.Estado,
                    Fecha = s.Fecha,
                    GestionAparatos = s.GestiónAparatos,
                    Id = s.NºOrden,
                    Nombre = s.Cliente.Nombre,
                    Pedido = s.Pedido,
                    PrimeraVisita = s.PrimeraVisita,
                    Tipo = s.Tipo.Trim(),
                    Usuario = s.Usuario,
                    Vendedor = s.Vendedor
                })
                .OrderByDescending(s => s.Id));
        }

        // GET: api/SeguimientosClientes
        public IQueryable<SeguimientoClienteDTO> GetSeguimientosClientes(string vendedor, DateTime fecha)
        {
            DateTime fechaDesde = new DateTime(fecha.Year, fecha.Month, fecha.Day);
            DateTime fechaHasta = fechaDesde.AddDays(1);

            IQueryable<SeguimientoCliente> seguimientos = vendedor != null
                ? vendedor.Length <= 3
                    ? db.SeguimientosClientes.Where(s => s.Vendedor == vendedor)
                    : db.SeguimientosClientes.Where(s => s.Usuario == vendedor)
                : db.SeguimientosClientes;
            return ConResultado(seguimientos
                .Include(s => s.Cliente)
                .Where(s => s.Fecha >= fechaDesde && s.Fecha < fechaHasta)
                .Select(s => new SeguimientoClienteDTO
                {
                    Aparatos = s.Aparatos,
                    Aviso = s.Aviso,
                    Cliente = s.Número,
                    ClienteNuevo = s.ClienteNuevo,
                    Comentarios = s.Comentarios,
                    Contacto = s.Contacto,
                    Direccion = s.Cliente.Dirección,
                    Empresa = s.Empresa,
                    Estado = (SeguimientoClienteDTO.EstadoSeguimientoDTO)s.Estado,
                    Fecha = s.Fecha,
                    GestionAparatos = s.GestiónAparatos,
                    Id = s.NºOrden,
                    Nombre = s.Cliente.Nombre,
                    Pedido = s.Pedido,
                    PrimeraVisita = s.PrimeraVisita,
                    Tipo = s.Tipo.Trim(),
                    Usuario = s.Usuario,
                    Vendedor = s.Vendedor
                })
                .OrderByDescending(s => s.Id));
        }

        // GET: api/SeguimientosClientes
        public IQueryable<SeguimientoClienteDTO> GetSeguimientosClientes(string vendedor, string filtro)
        {
            DateTime fechaDesde = DateTime.Today.AddYears(-3);
            IQueryable<SeguimientoCliente> resultado = db.SeguimientosClientes
                .Include(s => s.Cliente)
                .Where(s => s.Comentarios.Contains(filtro));

            if (!string.IsNullOrEmpty(vendedor))
            {
                IServicioVendedores _servicioVendedores = new ServicioVendedores(); // habría que inyectarlo
                List<string> listaVendedores = _servicioVendedores.VendedoresEquipo(Constantes.Empresas.EMPRESA_POR_DEFECTO, vendedor).GetAwaiter().GetResult().Select(l => l.vendedor).ToList();
                resultado = resultado.Include(s => s.Cliente).Where(s => listaVendedores.Contains(s.Cliente.Vendedor));
            }

            return resultado.Select(s => new SeguimientoClienteDTO
            {
                Aparatos = s.Aparatos,
                Aviso = s.Aviso,
                Cliente = s.Número,
                ClienteNuevo = s.ClienteNuevo,
                Comentarios = s.Comentarios,
                Contacto = s.Contacto,
                Direccion = s.Cliente.Dirección,
                Empresa = s.Empresa,
                Estado = (SeguimientoClienteDTO.EstadoSeguimientoDTO)s.Estado,
                Fecha = s.Fecha,
                GestionAparatos = s.GestiónAparatos,
                Id = s.NºOrden,
                Nombre = s.Cliente.Nombre,
                Pedido = s.Pedido,
                PrimeraVisita = s.PrimeraVisita,
                Tipo = s.Tipo.Trim(),
                Usuario = s.Usuario,
                Vendedor = s.Vendedor
            }).OrderByDescending(s => s.Id);
        }

        /// <summary>
        /// Sugerencia 1628 (Carlos 10/12/26): la búsqueda de rapports por una palabra con el alcance decidido en el SERVIDOR con el token
        /// (no con el vendedor que mande el cliente). Con <paramref name="todosLosVendedores"/> = false, los rapports de SUS clientes (los de
        /// su equipo, por la ficha o por grupo de productos, aunque los escribiera otro vendedor); con true, los de todos, solo si puede
        /// (<see cref="ReglaRapportsFiltrados.PuedeVerTodos"/>; si no, 403 de usted). Sin el parámetro, la acción de siempre
        /// (<see cref="GetSeguimientosClientes(string, string)"/>): NestoApp y el Nesto ya publicado no notan nada.
        /// GET api/SeguimientosClientes?filtro=presoterapia&amp;todosLosVendedores=false
        /// </summary>
        [Authorize]
        [ResponseType(typeof(List<SeguimientoClienteDTO>))]
        public async Task<IHttpActionResult> GetSeguimientosClientes(string filtro, bool todosLosVendedores)
        {
            ResultadoRapportsFiltrados resultado = await RapportsFiltrados.Buscar(User, filtro, todosLosVendedores,
                db.SeguimientosClientes, db.Clientes, db.VendedoresClientesGruposProductos).ConfigureAwait(false);
            if (resultado.SinPermiso)
            {
                return Content(HttpStatusCode.Forbidden, new { Message = resultado.Motivo });
            }
            return Ok(resultado.Rapports);
        }

        /// <summary>Sugerencia 1628: si el usuario del token puede pedir los rapports de todos los vendedores (Nesto pinta el interruptor).</summary>
        [HttpGet]
        [Authorize]
        [Route("api/SeguimientosClientes/PuedeVerTodosLosVendedores")]
        [ResponseType(typeof(bool))]
        public async Task<IHttpActionResult> GetPuedeVerTodosLosVendedores()
        {
            return Ok(await RapportsFiltrados.PuedeVerTodos(User).ConfigureAwait(false));
        }

        /// <summary>
        /// Sugerencia 1776 (Sancho; Carlos 23/12/26): las fichas de la cartera de cada vendedor con las que NO ha hablado en el mes que
        /// acaba en <paramref name="hasta"/> (por defecto hoy), con el último contacto y las llamadas sin contactar. Cuadra con la
        /// cobertura de cartera del correo diario de rapports: misma cartera, misma ventana y misma definición (las fichas de cada
        /// vendedor son su Cartera − Contactadas). Alcance con el TOKEN: sin <paramref name="vendedor"/>, su equipo (o todos si puede ver
        /// los rapports de todos); con él, solo si es de su equipo o puede ver todos (403 de usted). <paramref name="excel"/> = el .xlsx.
        /// GET api/SeguimientosClientes/SinContactar?vendedor=JE&amp;hasta=2026-12-23&amp;excel=false
        /// </summary>
        [HttpGet]
        [Authorize]
        [Route("api/SeguimientosClientes/SinContactar")]
        [ResponseType(typeof(ListadoSinContactarDTO))]
        public async Task<HttpResponseMessage> GetSinContactar(string vendedor = null, DateTime? hasta = null, bool excel = false,
            string empresa = Constantes.Empresas.EMPRESA_POR_DEFECTO)
        {
            (ListadoSinContactarDTO listado, string motivo) = await FichasSinContactar.Leer(User, empresa, vendedor, hasta).ConfigureAwait(false);
            if (motivo != null)
            {
                return Request.CreateResponse(HttpStatusCode.Forbidden, new { Message = motivo });
            }
            return excel
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new GeneradorExcelFichasSinContactar().GenerarExcel(listado) }
                : Request.CreateResponse(HttpStatusCode.OK, listado);
        }

        /// <summary>
        /// Sugerencia 1776 (Carlos 23/12/26): el mismo Excel que <see cref="GetSinContactar"/>, ADJUNTO en un correo al usuario: Nesto
        /// corre en el escritorio remoto, donde Excel no tiene licencia. Mismo alcance (403 de usted). Va a su CorreoDefecto; sin él, 400
        /// que lo explica. Devuelve a qué correo se ha mandado.
        /// POST api/SeguimientosClientes/SinContactar/Correo?vendedor=&amp;hasta=
        /// </summary>
        [HttpPost]
        [Authorize]
        [Route("api/SeguimientosClientes/SinContactar/Correo")]
        [ResponseType(typeof(CorreoSinContactarDTO))]
        public async Task<HttpResponseMessage> PostSinContactarCorreo(string vendedor = null, DateTime? hasta = null,
            string empresa = Constantes.Empresas.EMPRESA_POR_DEFECTO)
        {
            (ListadoSinContactarDTO listado, string motivo) = await FichasSinContactar.Leer(User, empresa, vendedor, hasta).ConfigureAwait(false);
            if (motivo != null)
            {
                return Request.CreateResponse(HttpStatusCode.Forbidden, new { Message = motivo });
            }
            string destinatario = DestinatarioDelUsuario(out string error);
            if (destinatario == null)
            {
                return Request.CreateResponse(HttpStatusCode.BadRequest, new { Message = error });
            }
            byte[] excel = new GeneradorExcelFichasSinContactar().GenerarBytes(listado);
            bool enviado;
            // Carlos 23/12/26: la cobertura con la nota y el color, como en el correo diario de rapports (los mismos umbrales; sin ellos, sin color)
            UmbralesKpi umbrales = LeerUmbralesCoberturaParaCorreo(RepositorioTableroCobertura, listado.Hasta, ex => ElmahHelper.Log(ex));
            using (MailMessage correo = CorreoFichasSinContactar.Construir(listado, excel, destinatario, umbrales))
            {
                enviado = _servicioCorreoElectronico.EnviarCorreoSMTP(correo);
            }
            if (!enviado)
            {
                ElmahHelper.Log(new Exception($"[Fichas sin contactar 1776] No se ha podido mandar el Excel a {destinatario}."));
                return Request.CreateResponse(HttpStatusCode.InternalServerError,
                    new { Message = $"No se ha podido mandar el correo a {destinatario}. Inténtelo de nuevo dentro de un rato." });
            }
            return Request.CreateResponse(HttpStatusCode.OK, new CorreoSinContactarDTO
            {
                Correo = destinatario,
                Desde = listado.Desde,
                Hasta = listado.Hasta,
                Vendedores = listado.Vendedores.Count,
                Fichas = listado.Fichas.Count
            });
        }

        /// <summary>El correo del usuario del token para mandarle un Excel; null y el motivo (de usted) si no tiene uno válido.</summary>
        private string DestinatarioDelUsuario(out string error)
        {
            string nombre = User?.Identity?.Name ?? "";
            string usuario = (nombre.Contains("\\") ? nombre.Substring(nombre.LastIndexOf('\\') + 1) : nombre).Trim();
            return Infraestructure.Informes.CorreoFacturacionTienda.ResolverDestinatario(null,
                usuario.Length == 0 ? null : CorreoDelUsuario(usuario), out error);
        }

        /// <summary>El CorreoDefecto del usuario (sin dominio), SOLO su fila, como en InformesController. Sustituible en tests.</summary>
        internal Func<string, string> CorreoDelUsuario { get; set; } = usuario =>
        {
            using (NVEntities contexto = new NVEntities())
            {
                string valor = contexto.ParametrosUsuario
                    .Where(p => p.Empresa == Constantes.Empresas.EMPRESA_POR_DEFECTO && p.Usuario == usuario
                        && p.Clave == Parametros.Claves.CorreoDefecto)
                    .Select(p => p.Valor)
                    .FirstOrDefault();
                return string.IsNullOrWhiteSpace(valor) ? null : valor.Trim();
            }
        };

        /// <summary>Sugerencia 1776: la lista de fichas sin contactar (sustituible en los tests).</summary>
        internal ServicioFichasSinContactar FichasSinContactar
        {
            get => fichasSinContactar ?? (fichasSinContactar = new ServicioFichasSinContactar(
                new Infraestructure.PedidosVenta.Permisos.ServicioPermisosPedido(db, new ServicioVendedores()).Usuario,
                (usuario, clave) => new LectorParametrosUsuario().LeerParametro(Constantes.Empresas.EMPRESA_POR_DEFECTO, usuario, clave),
                () => LectorFichasSinContactarSql.DesdeConfiguracion(), LectorCoberturaCartera));
            set => fichasSinContactar = value;
        }
        private ServicioFichasSinContactar fichasSinContactar;

        /// <summary>Sugerencia 1628: la búsqueda con alcance (sustituible en los tests).</summary>
        internal ServicioRapportsFiltrados RapportsFiltrados
        {
            get => rapportsFiltrados ?? (rapportsFiltrados = new ServicioRapportsFiltrados(
                new Infraestructure.PedidosVenta.Permisos.ServicioPermisosPedido(db, new ServicioVendedores()).Usuario,
                (usuario, clave) => new LectorParametrosUsuario().LeerParametro(Constantes.Empresas.EMPRESA_POR_DEFECTO, usuario, clave)));
            set => rapportsFiltrados = value;
        }
        private ServicioRapportsFiltrados rapportsFiltrados;

        [HttpGet]
        [Route("api/SeguimientosClientes/GetCodigosPostalesSinVisitar")]
        // GET: api/Clientes/5
        [ResponseType(typeof(ICollection<CodigoPostalSeguimientoLookup>))]
        public async Task<IHttpActionResult> GetCodigosPostalesSinVisitar(string vendedor, DateTime fechaDesde, DateTime fechaHasta)
        {
            GestorRapports gestor = new GestorRapports();
            ICollection<CodigoPostalSeguimientoLookup> respuesta = await gestor.CodigosPostalesSinVisitar(vendedor, fechaDesde, fechaHasta);
            return Ok(respuesta);
        }


        [HttpGet]
        [Route("api/SeguimientosClientes/GetClientesSinVisitar")]
        // GET: api/Clientes/5
        [ResponseType(typeof(ICollection<ClienteSeguimientoLookup>))]
        public async Task<IHttpActionResult> GetClientesSinVisitar(string vendedor, string codigoPostal, DateTime fechaDesde, DateTime fechaHasta)
        {
            GestorRapports gestor = new GestorRapports();
            ICollection<ClienteSeguimientoLookup> respuesta = await gestor.ClientesSinVisitar(vendedor, codigoPostal, fechaDesde, fechaHasta);
            return Ok(respuesta);
        }

        [HttpGet]
        [Route("api/SeguimientosClientes/Resumen")]
        // Carlos 27/11/26 (NestoAPI#876): con incluirEquivalentes (por defecto false), también los rapports de sus fichas equivalentes.
        public async Task<IHttpActionResult> GetResumenSeguimientosClientes(string empresa, string cliente, string contacto, bool incluirEquivalentes = false)
        {
            // Obtiene los 100 comentarios y fechas de los seguimientos más recientes
            var seguimientos = DelCliente(db.SeguimientosClientes, empresa, cliente, contacto, OtrasFichas(empresa, cliente, incluirEquivalentes))
                .Select(s => new { s.Fecha, s.Comentarios, s.Pedido })
                .OrderByDescending(s => s.Fecha)  // Ordenar por fecha descendente
                .Take(100)                        // Tomar solo los 100 más recientes
                .OrderBy(s => s.Fecha)            // Reordenar por fecha ascendente para mantener el orden cronológico
                .ToList();

            if (!seguimientos.Any())
            {
                return Content(HttpStatusCode.NotFound, $"El cliente {cliente?.Trim()}/{contacto?.Trim()} no tiene rapports que resumir.");
            }
            // Sugerencia 830: por el servicio común de OpenAI (gpt-4o-mini); gpt-3.5-turbo ya no existe y el 500 mudo tiraba Nesto
            try
            {
                string resumen = await Infraestructure.Rapports.ResumenRapportsCliente.Resumir(ServicioOpenAI,
                    seguimientos.Select(s => new Infraestructure.Rapports.RapportParaResumen { Fecha = s.Fecha, Comentarios = s.Comentarios, Pedido = s.Pedido }));
                return string.IsNullOrEmpty(resumen)
                    ? Content(HttpStatusCode.BadGateway, "OpenAI no ha devuelto ningún resumen. Vuelva a intentarlo en un momento.")
                    : (IHttpActionResult)Ok(new { Resumen = resumen });
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"[Resumen de rapports 830] Cliente {cliente?.Trim()}/{contacto?.Trim()}: {ex.Message}", ex));
                return Content(HttpStatusCode.BadGateway, "No se ha podido generar el resumen con OpenAI: " + ex.Message);
            }
        }

        /// <summary>Sugerencia 830: el servicio de OpenAI del resumen de rapports de un cliente (sustituible en los tests).</summary>
        internal Infraestructure.OpenAI.IServicioOpenAI ServicioOpenAI
        {
            get => servicioOpenAI ?? (servicioOpenAI = new Infraestructure.OpenAI.ServicioOpenAI());
            set => servicioOpenAI = value;
        }
        private Infraestructure.OpenAI.IServicioOpenAI servicioOpenAI;
        [HttpGet]
        [Route("api/SeguimientosClientes/Resumen")]
        public async Task<IHttpActionResult> GetResumenSeguimientosClientes(string empresa, DateTime fecha)
        {
            // Cada jefe de ventas recibe el resumen de SU equipo; lo que no es de ningun equipo
            // va a direccion. Con un solo jefe esto manda exactamente los mismos dos correos que
            // cuando su direccion estaba escrita a mano en las constantes.
            List<EquipoDeVentas> equipos = EquiposDeVentas(empresa);
            var resumenes = new List<string>();

            // Cobertura de cartera (Carlos 16/12/26): UNA lectura por petición, la primera vez que un correo la necesite, aunque salgan varios
            var cobertura = new Lazy<LecturaCoberturaCartera>(() => LeerCoberturaParaCorreo(LectorCoberturaCartera, empresa, fecha.Date, ex => ElmahHelper.Log(ex)));
            // Y sus umbrales para la nota y el color (Carlos 16/12/26): otra lectura, también una por petición y solo si hay cobertura
            var umbralesCobertura = new Lazy<UmbralesKpi>(() => cobertura.Value == null ? null
                : LeerUmbralesCoberturaParaCorreo(RepositorioTableroCobertura, fecha.Date, ex => ElmahHelper.Log(ex)));

            foreach (EquipoDeVentas equipo in equipos)
            {
                resumenes.Add(await EnviarCorreoResumenRapportsDia(empresa, fecha, equipo.Vendedores, equipo.Correo, false, cobertura, umbralesCobertura));
            }

            string[] todosLosQueTienenJefe = equipos.SelectMany(e => e.Vendedores).Distinct().ToArray();
            resumenes.Add(await EnviarCorreoResumenRapportsDia(empresa, fecha, todosLosQueTienenJefe, Constantes.Correos.CORREO_DIRECCION, true, cobertura, umbralesCobertura));

            return Ok(new { Resumen = string.Join("\n", resumenes) });
        }

        [HttpGet]
        [Route("api/SeguimientosClientes/ResumenSemanal")]
        public async Task<IHttpActionResult> GetResumenSemanalSeguimientosClientes(string empresa, DateTime fecha)
        {
            DateTime fechaSinHora = new DateTime(fecha.Year, fecha.Month, fecha.Day);
            DateTime fechaSemanaAnterior = fechaSinHora.AddDays(-7);
            Dictionary<string, string> correoDelJefe = CorreoDelJefePorVendedor(empresa);
            string resumenConjunto = string.Empty;
            string[] vendedoresConRapport = db.SeguimientosClientes
                .Where(s => s.Empresa == empresa && s.Fecha >= fechaSemanaAnterior && s.Fecha < fechaSinHora && s.Vendedor != null)
                .Select(s => s.Vendedor.Trim())
                .Distinct()
                .ToArray();

            if (vendedoresConRapport.Length == 0)
            {
                string mensaje = $"ResumenSemanal: No hay vendedores con rapport entre {fechaSemanaAnterior:dd/MM/yyyy} y {fechaSinHora:dd/MM/yyyy}";
                Elmah.ErrorSignal.FromCurrentContext().Raise(new Exception(mensaje));
                return Ok(new { Resumen = mensaje });
            }

            var errores = new List<string>();
            foreach (string vendedor in vendedoresConRapport)
            {
                try
                {
                    var vendedorEntity = db.Vendedores.SingleOrDefault(v => v.Empresa == empresa && v.Número == vendedor);
                    if (vendedorEntity == null || string.IsNullOrWhiteSpace(vendedorEntity.Mail))
                    {
                        string mensajeError = $"ResumenSemanal: Vendedor {vendedor} no tiene email configurado";
                        Elmah.ErrorSignal.FromCurrentContext().Raise(new Exception(mensajeError));
                        errores.Add(mensajeError);
                        continue;
                    }
                    string correo = vendedorEntity.Mail.Trim();
                    // La copia va al jefe de ESE vendedor. Quien no tenga jefe, a direccion.
                    string copia = correoDelJefe.TryGetValue(vendedor, out string correoJefe)
                        ? correoJefe
                        : Constantes.Correos.CORREO_DIRECCION;
                    string resumen = await EnviarCorreoResumenRapportsSemana(empresa, fechaSemanaAnterior, fechaSinHora, vendedor, correo, copia);
                    if (string.IsNullOrEmpty(resumen))
                    {
                        errores.Add($"Vendedor {vendedor}: resumen vacío");
                    }
                    resumenConjunto += resumen + "\n";
                }
                catch (Exception ex)
                {
                    string errorMsg = $"ResumenSemanal: Error procesando vendedor {vendedor}: {ex.Message}";
                    Elmah.ErrorSignal.FromCurrentContext().Raise(new Exception(errorMsg, ex));
                    errores.Add(errorMsg);
                }
            }

            return Ok(new { Resumen = resumenConjunto, Errores = errores, VendedoresConRapport = vendedoresConRapport.Length });
        }

        /// <summary>
        /// Cada jefe de ventas con su equipo y su correo, a dia de hoy y sin nombrar a nadie: el
        /// dato sale de EquiposVenta y de la ficha del vendedor.
        ///
        /// Antes habia dos cosas escritas a mano, "ASH" como jefe y su direccion de correo en
        /// Constantes.Correos.JEFE_VENTAS. Con esto, el dia que haya dos jefes de ventas cada uno
        /// recibe el resumen de SU equipo sin tocar una linea de codigo.
        ///
        /// Se filtra por fecha (FechaDesde/FechaHasta) porque la pertenencia a un equipo tiene
        /// vigencia, igual que hace ServicioVendedores.
        /// </summary>
        private List<EquipoDeVentas> EquiposDeVentas(string empresa)
        {
            DateTime hoy = DateTime.Today;

            var filas = db.EquiposVentas
                .Where(v => v.Empresa == empresa &&
                            (v.FechaDesde == null || v.FechaDesde <= hoy) &&
                            (v.FechaHasta == null || v.FechaHasta >= hoy))
                .Select(v => new { v.Superior, v.Vendedor })
                .ToList()
                .Select(v => new JefeYVendedor { Jefe = v.Superior, Vendedor = v.Vendedor })
                .ToList();

            var correos = db.Vendedores
                .Where(v => v.Empresa == empresa)
                .Select(v => new { v.Número, v.Mail })
                .ToList()
                .GroupBy(v => v.Número.Trim(), StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().Mail, StringComparer.OrdinalIgnoreCase);

            List<EquipoDeVentas> equipos = ConstruirEquipos(filas, correos, Constantes.Correos.CORREO_DIRECCION);

            // Un jefe sin correo en su ficha no puede dejar a su equipo sin informe: el resumen se
            // manda a direccion y se avisa, en vez de perderse en silencio.
            foreach (EquipoDeVentas equipo in equipos.Where(e => e.SinCorreoPropio))
            {
                Elmah.ErrorSignal.FromCurrentContext().Raise(new Exception(
                    $"Resumen de rapports: el jefe de ventas {equipo.Jefe} no tiene correo en su ficha. " +
                    "Su resumen se manda a direccion."));
            }

            return equipos;
        }

        /// <summary>
        /// La parte con reglas, separada de la base de datos para poder probarla: agrupa por jefe,
        /// le pone a cada uno el correo de su ficha y marca al que no lo tenga.
        /// </summary>
        internal static List<EquipoDeVentas> ConstruirEquipos(
            IEnumerable<JefeYVendedor> filas,
            IDictionary<string, string> correosPorVendedor,
            string correoPorDefecto)
        {
            return filas
                .Where(f => !string.IsNullOrWhiteSpace(f.Jefe) && !string.IsNullOrWhiteSpace(f.Vendedor))
                .GroupBy(f => f.Jefe.Trim(), StringComparer.OrdinalIgnoreCase)
                .Select(g =>
                {
                    correosPorVendedor.TryGetValue(g.Key, out string correoJefe);
                    bool sinCorreo = string.IsNullOrWhiteSpace(correoJefe);
                    return new EquipoDeVentas
                    {
                        Jefe = g.Key,
                        Correo = sinCorreo ? correoPorDefecto : correoJefe.Trim(),
                        SinCorreoPropio = sinCorreo,
                        Vendedores = g.Select(f => f.Vendedor.Trim())
                            .Distinct(StringComparer.OrdinalIgnoreCase)
                            .OrderBy(v => v)
                            .ToArray()
                    };
                })
                .OrderBy(e => e.Jefe)
                .ToList();
        }

        /// <summary>Correo del jefe de cada vendedor. Quien no tenga jefe no aparece.</summary>
        private Dictionary<string, string> CorreoDelJefePorVendedor(string empresa)
        {
            var correos = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (EquipoDeVentas equipo in EquiposDeVentas(empresa))
            {
                foreach (string vendedor in equipo.Vendedores)
                {
                    correos[vendedor] = equipo.Correo;
                }
            }
            return correos;
        }

        internal class EquipoDeVentas
        {
            public string Jefe { get; set; }
            public string Correo { get; set; }
            public string[] Vendedores { get; set; }
            /// <summary>El jefe no tenia correo en su ficha: Correo lleva el de direccion.</summary>
            public bool SinCorreoPropio { get; set; }
        }

        internal class JefeYVendedor
        {
            public string Jefe { get; set; }
            public string Vendedor { get; set; }
        }

        /// <summary>
        /// NestoAPI#836: los cambios de Clientes.Vendedor (los apunta trgClientesUpd en LogModificaciones: Numero = cliente,
        /// ValorAntiguo = el vendedor de antes) desde el día del resumen, de los clientes con rapport ese día. Una sola consulta.
        /// </summary>
        internal const string SQL_CAMBIOS_VENDEDOR_DESDE = @"
SELECT RTRIM(l.Numero) AS Cliente, l.Fecha, RTRIM(l.ValorAntiguo) AS VendedorAnterior
FROM LogModificaciones l WITH (NOLOCK)
WHERE l.Empresa = @empresa AND l.Tabla = 'Clientes' AND l.Columna = 'Vendedor' AND l.Fecha >= @desde
  AND l.Numero IN (SELECT s.Número FROM SeguimientoCliente s WITH (NOLOCK)
                   WHERE s.Empresa = @empresa AND s.Fecha >= @desde AND s.Fecha < @hasta AND s.Número IS NOT NULL)";

        internal class DatosResumenDia
        {
            public List<ResumenRapportsDia.Rapport> Rapports { get; set; } = new List<ResumenRapportsDia.Rapport>();
            public IDictionary<string, ResumenRapportsDia.FichaVendedor> Fichas { get; set; }
            public List<string> Esperados { get; set; } = new List<string>();
        }

        /// <summary>
        /// Todo lo que el resumen diario lee de la base de datos, junto y separado del envío para
        /// poder probarlo contra una base de datos de verdad: los rapports del día con el nombre y
        /// el vendedor de cada cliente, las fichas de los vendedores y de quién se esperaba rapport.
        /// </summary>
        /// <param name="resto">False: los rapports de <paramref name="vendedores"/> (un equipo).
        /// True: los de todos los demás.</param>
        internal static DatosResumenDia LeerDatosResumenDia(NVEntities db, string empresa, DateTime dia, string[] vendedores, bool resto)
        {
            DateTime fechaSinHora = dia.Date;
            DateTime fechaDiaSiguiente = fechaSinHora.AddDays(1);
            // Se leen TODOS los del día y se reparten después: los rapports guardados sin vendedor
            // (alguien mete uno de un cliente que no lleva él) solo se sabe de quién son por el
            // usuario que los tecleó, y tienen que ir al correo del equipo de ese vendedor.
            // Vigentes (0) y no contactados (1): estos últimos solo van a su columna de la tabla
            // (sugerencia 520); todo lo demás del correo sigue siendo de los vigentes.
            List<ResumenRapportsDia.Rapport> delDia = db.SeguimientosClientes
                .Where(s => s.Empresa == empresa &&
                            s.Fecha >= fechaSinHora &&
                            s.Fecha < fechaDiaSiguiente &&
                            (s.Estado == ResumenRapportsDia.ESTADO_VIGENTE || s.Estado == ResumenRapportsDia.ESTADO_NO_CONTACTADO) &&
                            s.Número != null)
                .Select(s => new ResumenRapportsDia.Rapport
                {
                    Vendedor = s.Vendedor,
                    Cliente = s.Número,
                    Contacto = s.Contacto,
                    NombreCliente = s.Cliente.Nombre,
                    VendedorCliente = s.Cliente.Vendedor,
                    Tipo = s.Tipo,
                    Comentarios = s.Comentarios,
                    Pedido = s.Pedido,
                    Usuario = s.Usuario,
                    Estado = s.Estado,
                    Fecha = s.Fecha
                })
                .ToList();

            if (delDia.Any(r => string.IsNullOrWhiteSpace(r.Vendedor)))
            {
                Dictionary<string, string> vendedorPorUsuario = db.ParametrosUsuario
                    .Where(p => p.Empresa == empresa && p.Clave == "Vendedor" && p.Valor != null)
                    .Select(p => new { p.Usuario, p.Valor })
                    .ToList()
                    .Where(p => !string.IsNullOrWhiteSpace(p.Usuario) && !string.IsNullOrWhiteSpace(p.Valor))
                    .GroupBy(p => p.Usuario.Trim(), StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(g => g.Key, g => g.First().Valor.Trim(), StringComparer.OrdinalIgnoreCase);
                ResumenRapportsDia.DeducirVendedores(delDia, vendedorPorUsuario);
            }

            // NestoAPI#836: el vendedor que tenía cada cliente al hacer el rapport, si ha cambiado después (una consulta)
            if (delDia.Any())
            {
                try
                {
                    List<ResumenRapportsDia.CambioVendedor> cambios = db.Database
                        .SqlQuery<ResumenRapportsDia.CambioVendedor>(SQL_CAMBIOS_VENDEDOR_DESDE,
                            new System.Data.SqlClient.SqlParameter("@empresa", empresa),
                            new System.Data.SqlClient.SqlParameter("@desde", fechaSinHora),
                            new System.Data.SqlClient.SqlParameter("@hasta", fechaDiaSiguiente))
                        .ToList();
                    ResumenRapportsDia.AplicarCambiosDeVendedor(delDia, cambios);
                }
                catch (Exception ex)
                {
                    // Sin esto el resumen sale como antes (con el vendedor de ahora): no se pierde el correo
                    ElmahHelper.Log(new Exception($"NestoAPI#836: no se han podido leer los cambios de vendedor para el resumen de rapports del {fechaSinHora:dd/MM/yyyy}: {ex.Message}", ex));
                }
            }

            var delEquipo = new HashSet<string>(vendedores.Select(v => v.Trim()), StringComparer.OrdinalIgnoreCase);
            var datos = new DatosResumenDia
            {
                Rapports = delDia
                    .Where(r => delEquipo.Contains(r.Vendedor?.Trim() ?? string.Empty) != resto)
                    .ToList()
            };
            if (!datos.Rapports.Any())
            {
                return datos;
            }

            datos.Fichas = ResumenRapportsDia.IndexarFichas(
                db.Vendedores
                    .Where(v => v.Empresa == empresa)
                    .Select(v => new ResumenRapportsDia.FichaVendedor { Numero = v.Número, Nombre = v.Descripción, Estado = v.Estado })
                    .ToList());

            // De quién se espera rapport, para poder decir quién no ha metido ninguno. En un equipo,
            // sus vendedores en activo. En el resto no hay equipo que lo diga: los que vienen
            // metiendo rapports (alguno en los últimos 30 días).
            List<string> esperados;
            if (resto)
            {
                DateTime haceUnMes = fechaSinHora.AddDays(-30);
                esperados = db.SeguimientosClientes
                    .Where(s => s.Empresa == empresa &&
                                s.Fecha >= haceUnMes &&
                                s.Fecha < fechaDiaSiguiente &&
                                s.Estado == 0 &&
                                s.Vendedor != null &&
                                !vendedores.Contains(s.Vendedor))
                    .Select(s => s.Vendedor)
                    .Distinct()
                    .ToList();
            }
            else
            {
                esperados = vendedores.ToList();
            }
            datos.Esperados = esperados
                .Where(v => v != null && datos.Fichas.TryGetValue(v.Trim(), out ResumenRapportsDia.FichaVendedor ficha) && ficha.Estado >= 0)
                .ToList();
            return datos;
        }

        /// <summary>Cobertura de cartera (Carlos 16/12/26): el lector del correo diario de rapports (sustituible en los tests).</summary>
        internal Func<ILectorCoberturaCartera> LectorCoberturaCartera { get; set; } = () => LectorCoberturaCarteraSql.DesdeConfiguracion();

        /// <summary>
        /// La cobertura de cartera para el correo diario de rapports. Si falla, null (el correo sale igual, sin la columna) y el fallo a ELMAH,
        /// como los cambios de vendedor de NestoAPI#836.
        /// </summary>
        internal static LecturaCoberturaCartera LeerCoberturaParaCorreo(Func<ILectorCoberturaCartera> lector, string empresa, DateTime dia,
            Action<Exception> registrar)
        {
            try
            {
                return lector().Leer(empresa, dia.Date);
            }
            catch (Exception ex)
            {
                registrar?.Invoke(new Exception($"[Cobertura de cartera] No se ha podido leer para el resumen de rapports del {dia:dd/MM/yyyy}; " +
                    $"el correo sale sin la columna: {ex.Message}", ex));
                return null;
            }
        }

        /// <summary>Cobertura de cartera: el repositorio que lee los umbrales del tablero (sustituible en los tests).</summary>
        internal Func<IRepositorioTablero> RepositorioTableroCobertura { get; set; } = () => RepositorioTableroSql.DesdeConfiguracion();

        /// <summary>
        /// Los umbrales de la cobertura de cartera vigentes la semana de <paramref name="dia"/> (Carlos 16/12/26), por EL repositorio del tablero.
        /// Sin umbrales aprobados, null. Sin la tabla (aún sin Scripts/Issue914t), null en silencio; cualquier otro fallo, null y a ELMAH con
        /// «[Cobertura de cartera]»: el correo sale igual, sin nota ni color.
        /// </summary>
        internal static UmbralesKpi LeerUmbralesCoberturaParaCorreo(Func<IRepositorioTablero> repositorio, DateTime dia, Action<Exception> registrar)
        {
            try
            {
                return ReglaCoberturaCartera.UmbralesVigentes(repositorio().LeerUmbrales(KpiCoberturaCartera.CLAVE), dia.Date);
            }
            catch (System.Data.SqlClient.SqlException ex) when (ex.Number == 208)
            {
                return null;
            }
            catch (Exception ex)
            {
                registrar?.Invoke(new Exception($"[Cobertura de cartera] No se han podido leer los umbrales para el resumen de rapports del {dia:dd/MM/yyyy}; " +
                    $"el correo sale sin nota ni color: {ex.Message}", ex));
                return null;
            }
        }

        private async Task<string> EnviarCorreoResumenRapportsDia(string empresa, DateTime fecha, string[] vendedores, string correo, bool resto,
            Lazy<LecturaCoberturaCartera> cobertura = null, Lazy<UmbralesKpi> umbralesCobertura = null)
        {
            // Resto discrimina entre si vendedores[] son los que enviamos o los que no enviamos

            DateTime fechaSinHora = new DateTime(fecha.Year, fecha.Month, fecha.Day);
            DateTime fechaDiaSiguiente = fechaSinHora.AddDays(1);

            DatosResumenDia datos = LeerDatosResumenDia(db, empresa, fechaSinHora, vendedores, resto);
            List<ResumenRapportsDia.Rapport> seguimientos = datos.Rapports;
            if (!seguimientos.Any())
            {
                return string.Empty;
            }
            IDictionary<string, ResumenRapportsDia.FichaVendedor> fichas = datos.Fichas;
            List<string> esperados = datos.Esperados;

            string cabecera = ResumenRapportsDia.CabeceraHtml(fechaSinHora, seguimientos, fichas, esperados, cobertura?.Value, umbralesCobertura?.Value);

            // Si ese día solo hay llamadas no contactadas no hay conversaciones que resumir: no se
            // llama a la IA (sugerencia 520)
            string resumen;
            if (!seguimientos.Any(ResumenRapportsDia.EsVigente))
            {
                resumen = cabecera + "<p>Este día no hay rapports en los que se hablara con la clienta.</p>";
            }
            else
            {
                // Llama a OpenAI para obtener el resumen
                string resumenIA = ResumenRapportsDia.LimpiarHtmlDeIA(
                    await GenerarResumenFechaOpenAIAsync(ResumenRapportsDia.TextoParaIA(fechaSinHora, seguimientos, fichas)));

                // Si la IA falla, la cabecera (quién ha trabajado y quién no) se manda igualmente: antes
                // ese día el jefe de ventas se quedaba sin correo.
                resumen = cabecera + (string.IsNullOrEmpty(resumenIA)
                    ? "<p>Hoy no se ha podido generar el resumen de los comentarios.</p>"
                    : resumenIA);
            }

            string grupo = resto ? "resto" : "presenciales";

            MailMessage mail = new MailMessage
            {
                From = new MailAddress("nesto@nuevavision.es")
            };
            mail.To.Add(correo);
            mail.CC.Add(Constantes.Correos.CORREO_DIRECCION);
            mail.Subject = $"Resumen de seguimientos día {fechaSinHora.ToShortDateString()} ({grupo})";
            mail.Body = resumen;
            mail.IsBodyHtml = true;
            _ = _servicioCorreoElectronico.EnviarCorreoSMTP(mail);

            return resumen;
        }

        private async Task<string> EnviarCorreoResumenRapportsSemana(string empresa, DateTime fechaInicio, DateTime fechaFin, string vendedor, string correo, string copia)
        {
            // Obtenemos los seguimientos
            var seguimientos = db.SeguimientosClientes
                .Where(s => s.Empresa == empresa &&
                            s.Fecha >= fechaInicio &&
                            s.Fecha < fechaFin &&
                            s.Número != null &&
                            s.Vendedor == vendedor)
                .OrderBy(s => s.Vendedor)
                .ThenBy(s => s.Fecha_Modificación)
                .ToList();

            if (!seguimientos.Any())
            {
                return string.Empty;
            }

            // Diccionario para almacenar el último seguimiento de visita presencial de cada vendedor
            var ultimaVisitaPresencial = new Dictionary<string, DateTime>();

            string textoEntrada = $"Resumen de seguimientos del {fechaInicio} al {fechaFin}. Los siguientes son los comentarios:\n\n";

            int contadorComentariosTiempoReal = 0;
            int contadorComentariosNoTiempoReal = 0;

            foreach (var seguimiento in seguimientos.Where(s => s.Comentarios?.Length >= 10))
            {
                bool tiempoReal = true; // Por defecto asumimos que es en tiempo real

                // Solo evaluamos si es visita presencial (tipo "V")
                if (seguimiento.Tipo.Trim() == "V")
                {
                    // Verificamos si ya tenemos una visita presencial anterior del mismo vendedor
                    if (ultimaVisitaPresencial.TryGetValue(seguimiento.Vendedor, out var fechaAnterior))
                    {
                        // Calculamos el tiempo entre esta visita y la anterior
                        TimeSpan tiempoEntreVisitas = seguimiento.Fecha_Modificación - fechaAnterior;

                        // Si hay menos de 20 minutos entre visitas presenciales, marcamos como sospechoso
                        if (tiempoEntreVisitas.TotalMinutes < 5)
                        {
                            tiempoReal = false;
                        }

                        // Si son más de las 20h o antes de las 9h, marcamos como sospechoso
                        if (seguimiento.Fecha_Modificación.Hour < 9 || seguimiento.Fecha_Modificación.Hour > 19)
                        {
                            tiempoReal = false;
                        }
                    }

                    // Actualizamos la última visita presencial de este vendedor
                    ultimaVisitaPresencial[seguimiento.Vendedor] = seguimiento.Fecha_Modificación;
                }

                // Convertimos el tipo de visita a texto completo (compatible con C# 7.3)
                string tipoVisitaCompleto = seguimiento.Tipo.Trim() == "V"
                    ? "Visita"
                    : seguimiento.Tipo.Trim() == "T" ? "Teléfono" : seguimiento.Tipo.Trim() == "W" ? "WhatsApp" : seguimiento.Tipo.Trim();
                textoEntrada += $"Vendedor: {seguimiento.Vendedor}\n" +
                                $"Cliente: {seguimiento.Número.Trim()}/{seguimiento.Contacto.Trim()}\n" +
                                $"Tipo Visita: {tipoVisitaCompleto}\n" +
                                $"Comentario: {seguimiento.Comentarios.Trim()}\n" +
                                $"Fecha y hora: {seguimiento.Fecha_Modificación}\n";
                if (tipoVisitaCompleto == "Visita")
                {
                    if (tiempoReal)
                    {
                        contadorComentariosTiempoReal++;
                    }
                    else
                    {
                        contadorComentariosNoTiempoReal++;
                    }
                }
                textoEntrada += "\n";
            }

            if (contadorComentariosNoTiempoReal > contadorComentariosTiempoReal)
            {
                textoEntrada = "Este vendedor no registra los comentarios en tiempo real.\n" + textoEntrada;
            }
            else
            {
                textoEntrada += "Este vendedor sí registra los comentarios en tiempo real.\n" + textoEntrada;
            }

            // Llama a OpenAI para obtener el resumen
            string resumen = await GenerarResumenSemanaOpenAIAsync(textoEntrada);

            if (string.IsNullOrEmpty(resumen))
            {
                Elmah.ErrorSignal.FromCurrentContext().Raise(new Exception($"ResumenSemanal: OpenAI devolvió vacío para vendedor {vendedor}"));
                return string.Empty;
            }

            MailMessage mail = new MailMessage
            {
                From = new MailAddress("nesto@nuevavision.es")
            };
            mail.To.Add(correo);
            mail.CC.Add(copia);
            if (copia != Constantes.Correos.CORREO_DIRECCION)
            {
                mail.CC.Add(Constantes.Correos.CORREO_DIRECCION);
            }
            mail.Subject = $"Resumen de seguimientos semanal del {fechaInicio.ToShortDateString()} al {fechaFin.ToShortDateString()}";
            mail.Body = resumen;
            mail.IsBodyHtml = true;
            _ = _servicioCorreoElectronico.EnviarCorreoSMTP(mail);

            return resumen;
        }

        private async Task<string> GenerarResumenFechaOpenAIAsync(string textoEntrada)
        {
            string apiKey = ConfigurationManager.AppSettings["OpenAIKey"];
            string endpoint = "https://api.openai.com/v1/chat/completions";




            HttpClientHandler handler = new HttpClientHandler
            {
                UseProxy = false // Cambiar según sea necesario
            };

            using (HttpClient httpClient = new HttpClient(handler))
            {
                httpClient.DefaultRequestHeaders.Add("Authorization", $"Bearer {apiKey}");

                var payload = new
                {
                    // gpt-4o-mini, el mismo del resumen semanal: gpt-3.5-turbo no seguía la
                    // instrucción de nombrar siempre al vendedor ni la de no saltarse a ninguno.
                    model = "gpt-4o-mini",
                    messages = new[]
                    {
                        new {
                            role = "system",
                            content = @"Eres un experto en ventas a nivel mundial, como Og Mandino o Chet Holmes, que analiza los comentarios de clientes (rapports) que los vendedores de una empresa distribuidora de productos de estética y peluquería meten en su sistema informático, para informar y ayudar al jefe de ventas.

Los rapports te llegan agrupados por vendedor. El jefe de ventas no se sabe de memoria los números de cliente ni de qué vendedor es cada uno, así que hay dos reglas que se cumplen SIEMPRE, en todas las secciones:
- Cada vez que menciones a un cliente, di de qué vendedor es el rapport, con su nombre y su código tal como te llegan, por ejemplo «Jesús (JE)».
- Al cliente lo citas con su número y su nombre, tal como te llegan. Asegúrate de que lo que cuentas corresponde a ese cliente y a ese vendedor: no mezcles ni inventes nada.

Devuelve estas secciones, en este orden:
1. «Vendedor por vendedor»: un apartado por CADA vendedor que aparece en los datos, sin saltarte ninguno y en el mismo orden. En cada uno, lo más importante de sus rapports (de dos a cuatro puntos, con el cliente y contando lo que pasó, no solo que hubo pedido). Solo si de verdad ninguno de sus rapports merece la atención del jefe de ventas, dilo expresamente («13 rapports, sin nada destacable») y explica por qué en una frase (por ejemplo, que casi todos son clientes que no contestan o comentarios sin contenido comercial); si vas a citar a ese vendedor en las secciones siguientes, es que sí tenía algo destacable y tiene que salir aquí. Si un rapport lleva una línea que empieza por «OJO», menciónalo en el apartado de ese vendedor.
2. «Ventas que necesitan ayuda»: posibles ventas que necesitan un empujón para cerrarse, con el vendedor, el cliente y qué ayuda haría falta.
3. «Tendencias»: lo que se repite en varios clientes, y los productos, marcas, cursos o eventos que aparecen en rapports de varios vendedores, diciendo de qué vendedores.
4. «Consejos»: consejos para que el jefe de ventas transmita a vendedores concretos, indicando para qué vendedor es cada uno y qué clientes lo han motivado.

No incluyas ninguna tabla con el número de rapports por vendedor: ya va delante de tu texto. Devuelve solo un fragmento de HTML (sin etiquetas html, head ni body y sin bloques de código), visualmente atractivo, que sea una lectura de no menos de dos minutos."
                        },
                        new {
                            role = "user",
                            content = textoEntrada
                        }
                    },
                    max_tokens = 4000,
                    temperature = 0.4
                };



                StringContent content = new StringContent(JsonConvert.SerializeObject(payload), Encoding.UTF8, "application/json");

                HttpResponseMessage response = await httpClient.PostAsync(endpoint, content);

                if (response.IsSuccessStatusCode)
                {
                    string responseString = await response.Content.ReadAsStringAsync();
                    dynamic responseJson = JsonConvert.DeserializeObject<dynamic>(responseString);
                    return responseJson?.choices[0]?.message?.content?.ToString();
                }
                else
                {
                    string errorContent = await response.Content.ReadAsStringAsync();
                    string mensajeError = $"Error OpenAI (GenerarResumenFechaOpenAIAsync): {response.StatusCode} - {errorContent}";
                    Console.WriteLine(mensajeError);
                    Elmah.ErrorSignal.FromCurrentContext().Raise(new Exception(mensajeError));
                }

                return null;
            }
        }
        private async Task<string> GenerarResumenSemanaOpenAIAsync(string textoEntrada)
        {
            string apiKey = ConfigurationManager.AppSettings["OpenAIKey"];
            string endpoint = "https://api.openai.com/v1/chat/completions";




            HttpClientHandler handler = new HttpClientHandler
            {
                UseProxy = false // Cambiar según sea necesario
            };

            using (HttpClient httpClient = new HttpClient(handler))
            {
                httpClient.DefaultRequestHeaders.Add("Authorization", $"Bearer {apiKey}");

                var payload = new
                {
                    model = "gpt-4o-mini",
                    messages = new[]
                    {
        new {
            role = "system",
            content = @"Eres un asistente que analiza los comentarios de clientes que los vendedores de una empresa distribuidora de productos de estética y peluquería registran en su sistema informático inmediatamente después de cada visita o llamada.
Tu tarea es ayudar a identificar:
1. **Tareas pendientes**: Busca en los comentarios acciones que el vendedor menciona como necesarias pero que aún no se han completado (por ejemplo: 'recordar', 'enviar', 'mandar muestras', 'solicitar catálogo'). Excluye aquellas acciones que indican que ya se realizaron (como 'ya ofrecí', 'ya entregué', etc.).
2. **Oportunidades de venta**: Detecta posibles ventas que podrían cerrarse con una acción comercial adicional.

Devuelve el resultado mostrando:
- Una lista de tareas pendientes (asegurándote de mencionar siempre el cliente relacionado).
- Una lista de oportunidades de venta.
- Un resumen adicional con cualquier otra información relevante para el seguimiento semanal.

Además, evalúa la calidad de los comentarios teniendo en cuenta:
- La longitud y el nivel de detalle (se valoran más los comentarios largos y detallados; los comentarios breves, de menos de 30 palabras, se consideran de menor calidad).
- La claridad en la información comercial y la mención de marcas de productos o tratamientos estéticos o de peluquería que realiza. 
- La información detallada sobre futuras oportunidades de venta 
- **La puntualidad en el registro**: antes de los comentarios nos dicen si el vendedor pasa los comentarios en tiempo real. Si el vendedor no registra los comentarios en tiempo real, penaliza mucho la puntuación de calidad.
- Representa la puntuación de calidad con de 1 a 5 iconos de estrellas.
- Añade una breve explicación justificando la puntuación, y explicando al vendedor cómo debería meter los comentarios para mejorar la puntuación en futuros análisis. Sobre registrarlos en tiempo real solo debes comentar algo si no lo hace.

El mensaje resultante es importante que lo devuelvas en HTML para poner en el cuerpo de un correo, con un diseño atractivo"
        },
        new {
            role = "user",
            content = textoEntrada
        }
    },
                    max_tokens = 3000,
                    temperature = 0.4
                };



                /*
                var payload = new
                {
                    model = "gpt-4o-mini",
                    messages = new[]
                    {
                        new {
                            role = "system",
                            content = @"Eres un asistente que analiza los comentarios de clientes que los vendedores de una empresa distribuidora de productos de estética y peluquería meten a su sistema informático. 
                Tu tarea es ayudar a identificar:
                1. **Tareas pendientes**: Busca en los comentarios acciones que el vendedor menciona como necesarias, pero que no indica haber completado aún (por ejemplo: ""recordar"", ""enviar"", ""mandar muestras"", ""solicitar catálogo""). Excluye acciones que claramente ya se han realizado (como ""ya ofrecí"", ""ya entregué"", etc.).
                2. **Oportunidades de venta**: Detecta posibles ventas que podrían cerrarse con una acción comercial adicional.
                Devuelve el resultado mostrando:
                - Una lista de tareas pendientes (asegurándote de mencionar siempre el cliente relacionado).
                - Una lista de oportunidades de venta.               

                Asegúrate de que las tareas y las oportunidades estén claramente separadas y organizadas para que sean fáciles de leer.

                Incluye también cualquier otra información que creas que es suficientemente importante como para aparecer en el resumen semanal. 

                Añade al final una puntuación de la calidad de los comentarios que mete este vendedor, mostrando de 1 a 5 iconos de estrellas (completas o solo contorno), tomando los siguientes criterios para valorar:
                - Valoramos poco los comentarios muy breves o repetitivos y mucho los comentarios largos con información detallada y útil o con bastantes tareas para recordarle. Un valor de referencia podría ser tomar como breve un comentario de menos de 40 palabras.
                - Sube también la puntuación si contiene información comercial detallada y algún recordatorio claro                
                - No penalices en esta puntuación el no poder contactar a los clientes, ya que no suele ser culpa del vendedor.
                - Lo más importante para la puntuación es que el comentario se registre según se acaba la visita o llamada. Si se hace al final del día o al día siguiente, baja la puntuación. Si se hace en el momento, sube la puntuación.
                - La jornada de trabajo es aproximadamente de 9h a 19h.
                - Calcula el tiempo entre el primer y el último comentario del día. Si es menos de una hora, baja la puntuación. Si es más de una hora, sube la puntuación.
                
                Si has puesto 3 estrellas, cámbialo por 2 o por 4 porque 3 queda ambiguo, no se sabe si está bien o mal. 

                Añade una breve explicación de por qué no le has dado más estrellas o como conseguir más con los comentarios de la semana que viene. 
                Si has penalizado por no hacer los comentarios en el momento, añade una explicación que detalle el tiempo medio entre los comentarios.

                El mensaje resultante es importante que lo devuelvas en HTML para poner en el cuerpo de un correo, con un diseño atractivo"
                        },
                        new {
                            role = "user",
                            content = textoEntrada
                        }
                    },
                    max_tokens = 3000,
                    temperature = 0.4 // Menor temperatura para respuestas más precisas
                };
                */



                StringContent content = new StringContent(JsonConvert.SerializeObject(payload), Encoding.UTF8, "application/json");

                HttpResponseMessage response = await httpClient.PostAsync(endpoint, content);

                if (response.IsSuccessStatusCode)
                {
                    string responseString = await response.Content.ReadAsStringAsync();
                    dynamic responseJson = JsonConvert.DeserializeObject<dynamic>(responseString);
                    return responseJson?.choices[0]?.message?.content?.ToString();
                }
                else
                {
                    string errorContent = await response.Content.ReadAsStringAsync();
                    string mensajeError = $"Error OpenAI (GenerarResumenSemanaOpenAIAsync): {response.StatusCode} - {errorContent}";
                    Console.WriteLine(mensajeError);
                    Elmah.ErrorSignal.FromCurrentContext().Raise(new Exception(mensajeError));
                }

                return null;
            }
        }

        /*
        // GET: api/SeguimientosClientes/5
        [ResponseType(typeof(SeguimientoCliente))]
        public async Task<IHttpActionResult> GetSeguimientoCliente(string id)
        {
            SeguimientoCliente seguimientoCliente = await db.SeguimientosClientes.FindAsync(id);
            if (seguimientoCliente == null)
            {
                return NotFound();
            }

            return Ok(seguimientoCliente);
        }
        */

        // PUT: api/SeguimientosClientes/5
        [ResponseType(typeof(void))]
        public async Task<IHttpActionResult> PutSeguimientoCliente(SeguimientoClienteDTO seguimientoClienteDTO)
        {
            if (!ModelState.IsValid)
            {
                return BadRequest(ModelState);
            }

            SeguimientoCliente seguimientoCliente = db.SeguimientosClientes.SingleOrDefault(s => s.NºOrden == seguimientoClienteDTO.Id);

            // NestoAPI#827: la misma persona aunque venga con otra caja («NUEVAVISION\Dlopez» edita lo de «NUEVAVISION\dlopez»);
            // y lo que se toca queda con la grafía canónica.
            if (!UsuarioAuditoriaHelper.MismaPersona(seguimientoCliente.Usuario, seguimientoClienteDTO.Usuario))
            {
                throw new Exception("No se pueden modificar los rapport de otro usuario");
            }
            seguimientoCliente.Usuario = UsuarioAuditoriaHelper.ParaAuditoria(seguimientoCliente.Usuario);

            // NestoAPI#716: el resultado del rapport es un catálogo cerrado; lo que no case es un 400 antes de tocar nada.
            string motivoResultado = ResultadoRapport.MotivoParaNoGuardar(seguimientoClienteDTO.Resultado);
            if (motivoResultado != null)
            {
                return BadRequest(motivoResultado);
            }

            seguimientoCliente.Aparatos = seguimientoClienteDTO.Aparatos;
            seguimientoCliente.Aviso = seguimientoClienteDTO.Aviso;
            seguimientoCliente.ClienteNuevo = seguimientoClienteDTO.ClienteNuevo;
            seguimientoCliente.Comentarios = seguimientoClienteDTO.Comentarios;
            seguimientoCliente.Contacto = seguimientoClienteDTO.Contacto;
            if (seguimientoCliente.Empresa?.Trim() != seguimientoClienteDTO.Empresa?.Trim())
            {
                seguimientoCliente.Empresa = seguimientoClienteDTO.Empresa;
            }
            seguimientoCliente.Estado = (short)seguimientoClienteDTO.Estado;
            seguimientoCliente.Fecha = seguimientoClienteDTO.Fecha;
            seguimientoCliente.GestiónAparatos = seguimientoClienteDTO.GestionAparatos;
            seguimientoCliente.Número = seguimientoClienteDTO.Cliente;
            seguimientoCliente.Pedido = seguimientoClienteDTO.Pedido;
            seguimientoCliente.PrimeraVisita = seguimientoClienteDTO.PrimeraVisita;
            seguimientoCliente.Tipo = seguimientoClienteDTO.Tipo;
            //seguimientoCliente.Vendedor = seguimientoClienteDTO.Vendedor;


            db.Entry(seguimientoCliente).State = EntityState.Modified;
            string motivoEmpleados = PoliticaEmpleadosCliente.MotivoParaNoGuardar(seguimientoClienteDTO.Empleados);
            if (motivoEmpleados != null)
            {
                return BadRequest(motivoEmpleados);
            }
            GuardarEmpleadosEnLaFicha(seguimientoClienteDTO);

            try
            {
                _ = await db.SaveChangesAsync();
            }
            catch (DbUpdateConcurrencyException)
            {
                if (!SeguimientoClienteExists(seguimientoClienteDTO.Id))
                {
                    return NotFound();
                }
                else
                {
                    throw;
                }
            }

            // NestoAPI#716: columnas fuera del EDMX; best-effort tras guardar el rapport.
            _ = DatosExtraRapport.Guardar(db, seguimientoCliente.NºOrden, seguimientoClienteDTO);

            return StatusCode(HttpStatusCode.NoContent);
        }


        /// <summary>
        /// NestoAPI#827 (sugerencia 959; Carlos 05/11/26): el usuario que se graba en un rapport (POST y Copiar): la persona
        /// con su grafía canónica, recortada a la columna (varchar(30)) y nunca vacía.
        /// </summary>
        internal static string UsuarioParaGrabar(string usuario) => UsuarioAuditoriaHelper.ParaAuditoria(usuario);

        // POST: api/SeguimientosClientes
        [ResponseType(typeof(SeguimientoCliente))]
        public async Task<IHttpActionResult> PostSeguimientoCliente(SeguimientoClienteDTO seguimientoClienteDTO)
        {
            if (!ModelState.IsValid || seguimientoClienteDTO == null)
            {
                return BadRequest(ModelState);
            }
            // #294: un DTO sin usuario daba NullReferenceException (500) al evaluar el check.
            if (string.IsNullOrWhiteSpace(seguimientoClienteDTO.Usuario))
            {
                return BadRequest("El seguimiento debe llevar usuario.");
            }
            // NestoAPI#827 (sugerencia 959; Carlos 05/11/26): una sola grafía por persona. Nesto manda el usuario de Windows con
            // la caja con la que se tecleó al iniciar sesión («NUEVAVISION\Dlopez»); se graba la canónica («NUEVAVISION\DLopez»).
            seguimientoClienteDTO.Usuario = UsuarioParaGrabar(seguimientoClienteDTO.Usuario);
            string motivoEmpleados = PoliticaEmpleadosCliente.MotivoParaNoGuardar(seguimientoClienteDTO.Empleados);
            if (motivoEmpleados != null)
            {
                return BadRequest(motivoEmpleados);
            }
            // NestoAPI#716: el resultado del rapport es un catálogo cerrado; lo que no case es un 400 antes de tocar nada.
            string motivoResultado = ResultadoRapport.MotivoParaNoGuardar(seguimientoClienteDTO.Resultado);
            if (motivoResultado != null)
            {
                return BadRequest(motivoResultado);
            }

            DateTime fechaDesde = new DateTime(seguimientoClienteDTO.Fecha.Year, seguimientoClienteDTO.Fecha.Month, seguimientoClienteDTO.Fecha.Day);
            DateTime fechaHasta = fechaDesde.AddDays(1);
            // Gestión administrativa exenta (varias el mismo día son legítimas). Cliente null
            // exento: son avisos sin cliente y el check por igualdad nunca los casaría.
            bool comprobarDuplicado = seguimientoClienteDTO.Estado != SeguimientoClienteDTO.EstadoSeguimientoDTO.Gestion_Administrativa
                && seguimientoClienteDTO.Cliente != null;

            // #294: el check era read-then-insert sin bloqueo y dos POST concurrentes (doble clic
            // con el servidor lento) pasaban ambos el .Any() e insertaban duplicados (~19/mes).
            // El applock serializa check+insert por cliente/contacto/usuario/día dentro de la
            // transacción; el segundo POST espera, ve la fila del primero y recibe 409.
            using (DbContextTransaction transaccion = db.Database.BeginTransaction())
            {
                if (comprobarDuplicado)
                {
                    await BloquearRapportsDelDiaAsync(seguimientoClienteDTO, fechaDesde).ConfigureAwait(false);
                    if (db.SeguimientosClientes.Any(s => s.Fecha >= fechaDesde &&
                        s.Fecha < fechaHasta && s.Número == seguimientoClienteDTO.Cliente &&
                        s.Contacto == seguimientoClienteDTO.Contacto &&
                        s.Usuario.ToLower() == seguimientoClienteDTO.Usuario.ToLower()))
                    {
                        return Content(HttpStatusCode.Conflict, new HttpError(string.Format(
                            "Ya existe un seguimiento del cliente {0}/{1} para el día {2}",
                            seguimientoClienteDTO.Cliente?.Trim(), seguimientoClienteDTO.Contacto?.Trim(), fechaDesde.ToShortDateString())));
                    }
                }

            string vendedorFicha = db.Clientes.SingleOrDefault(c => c.Empresa == seguimientoClienteDTO.Empresa && c.Nº_Cliente == seguimientoClienteDTO.Cliente && c.Contacto == seguimientoClienteDTO.Contacto)?.Vendedor?.Trim();
            string vendedorPeluqueria = db.VendedoresClientesGruposProductos.SingleOrDefault(v => v.Empresa == seguimientoClienteDTO.Empresa && v.Cliente == seguimientoClienteDTO.Cliente && v.Contacto == seguimientoClienteDTO.Contacto && v.GrupoProducto == "PEL")?.Vendedor?.Trim();
            string vendedorUsuario = ParametrosUsuarioController.LeerParametro(seguimientoClienteDTO.Empresa, seguimientoClienteDTO.Usuario, "Vendedor");

            seguimientoClienteDTO.Vendedor = vendedorUsuario;

            SeguimientoCliente seguimientoCliente = new SeguimientoCliente
            {
                Aparatos = seguimientoClienteDTO.Aparatos,
                Aviso = seguimientoClienteDTO.Aviso,
                ClienteNuevo = seguimientoClienteDTO.ClienteNuevo,
                Comentarios = seguimientoClienteDTO.Comentarios,
                Contacto = seguimientoClienteDTO.Contacto,
                Empresa = seguimientoClienteDTO.Empresa,
                Estado = (short)seguimientoClienteDTO.Estado,
                Fecha = seguimientoClienteDTO.Fecha,
                GestiónAparatos = seguimientoClienteDTO.GestionAparatos,
                Número = seguimientoClienteDTO.Cliente,
                Pedido = seguimientoClienteDTO.Pedido,
                PrimeraVisita = seguimientoClienteDTO.PrimeraVisita,
                Tipo = seguimientoClienteDTO.Tipo,
                NumOrdenExtracto = seguimientoClienteDTO.NumOrdenExtracto,
                Usuario = seguimientoClienteDTO.Usuario,
                Vendedor = seguimientoClienteDTO.Vendedor == vendedorFicha || seguimientoClienteDTO.Vendedor == vendedorPeluqueria
                    ? seguimientoClienteDTO.Vendedor
                    : null
            };

            if (seguimientoClienteDTO.TipoCentro == SeguimientoClienteDTO.TiposCentro.SoloPeluqueria && vendedorFicha != vendedorPeluqueria)
            {
                // poner vendedor general en ficha
                Cliente cliente = db.Clientes.SingleOrDefault(c => c.Empresa == seguimientoClienteDTO.Empresa && c.Nº_Cliente == seguimientoClienteDTO.Cliente && c.Contacto == seguimientoClienteDTO.Contacto);
                if (cliente != null && cliente.Vendedor != null && cliente.Vendedor.Trim() != Constantes.Vendedores.VENDEDOR_GENERAL)
                {
                    cliente.Usuario = seguimientoClienteDTO.Usuario;
                    cliente.Vendedor = Constantes.Vendedores.VENDEDOR_GENERAL;
                }
            }

            if (seguimientoClienteDTO.TipoCentro == SeguimientoClienteDTO.TiposCentro.SoloEstetica && vendedorFicha != vendedorPeluqueria)
            {
                // poner vendedor general en peluquería
                VendedorClienteGrupoProducto clienteGrupo = db.VendedoresClientesGruposProductos.SingleOrDefault(c => c.Empresa == seguimientoClienteDTO.Empresa && c.Cliente == seguimientoClienteDTO.Cliente && c.Contacto == seguimientoClienteDTO.Contacto && c.GrupoProducto == "PEL");
                if (clienteGrupo != null && clienteGrupo.Vendedor != null && clienteGrupo.Vendedor.Trim() != Constantes.Vendedores.VENDEDOR_GENERAL)
                {
                    clienteGrupo.Usuario = seguimientoCliente.Usuario;
                    clienteGrupo.Vendedor = Constantes.Vendedores.VENDEDOR_GENERAL;
                }
            }

            _ = db.SeguimientosClientes.Add(seguimientoCliente);
            GuardarEmpleadosEnLaFicha(seguimientoClienteDTO);

            try
            {
                _ = await db.SaveChangesAsync();
                transaccion.Commit();
            }
            catch (DbUpdateException ex)
            {
                // Cinturón del índice único filtrado (Scripts/Issue294): si dos inserts se cuelan
                // por una vía sin applock (p. ej. Copiar), el índice los para y devolvemos 409.
                if (EsViolacionDeIndiceUnico(ex))
                {
                    return Content(HttpStatusCode.Conflict, new HttpError(string.Format(
                        "Ya existe un seguimiento del cliente {0}/{1} para el día {2}",
                        seguimientoClienteDTO.Cliente?.Trim(), seguimientoClienteDTO.Contacto?.Trim(), fechaDesde.ToShortDateString())));
                }
                if (SeguimientoClienteExists(seguimientoCliente.NºOrden))
                {
                    return Conflict();
                }
                else
                {
                    throw;
                }
            }
            catch (Exception ex)
            {
                throw new Exception("No se ha podido guardar el seguimiento", ex);
            }

            GuardarDatosExtraRapport(seguimientoCliente.NºOrden, seguimientoClienteDTO);
            await MarcarSugerenciaAtendidaAsync(seguimientoCliente).ConfigureAwait(false);

            return CreatedAtRoute("DefaultApi", new { id = seguimientoCliente.NºOrden }, seguimientoCliente);
            } // using transaccion
        }

        /// <summary>
        /// NestoAPI#716: Resultado y ProximoContacto (columnas fuera del EDMX) del rapport recién creado. Contexto propio:
        /// el del controller sigue dentro del using de la transacción ya confirmada. Best-effort (ELMAH).
        /// </summary>
        private static void GuardarDatosExtraRapport(int numOrden, SeguimientoClienteDTO dto)
        {
            if (!DatosExtraRapport.HayAlgoQueGuardar(dto))
            {
                return;
            }
            try
            {
                using (var contexto = new NVEntities())
                {
                    _ = DatosExtraRapport.Guardar(contexto, numOrden, dto);
                }
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"[Rapports #716] No se ha podido guardar el resultado del rapport {numOrden}: {ex.Message}", ex));
            }
        }

        /// <summary>NestoAPI#716: completa Resultado y ProximoContacto (fuera del EDMX) en lo que devuelven los GET.</summary>
        private IQueryable<SeguimientoClienteDTO> ConResultado(IQueryable<SeguimientoClienteDTO> consulta)
        {
            return DatosExtraRapport.Completar(db, consulta.ToList()).AsQueryable();
        }

        /// <summary>
        /// NestoAPI#603: si el cliente tenía sugerencia de contacto ese día, queda atendida con este rapport. El rapport ya
        /// está guardado: si esto falla no se deshace nada, se registra en ELMAH (y el GET de sugerencias lo concilia).
        /// NestoAPI#620: con el vendedor del rapport, para no atender la sugerencia del otro vendedor del cliente.
        /// </summary>
        private async Task MarcarSugerenciaAtendidaAsync(SeguimientoCliente rapport)
        {
            try
            {
                // Contexto propio: el del controller sigue dentro del using de la transacción ya confirmada.
                using (var contexto = new NVEntities())
                {
                    _ = await new RegistroSugerenciasContacto(contexto)
                        .MarcarAtendidaPorRapport(rapport.Número, rapport.Contacto, rapport.Fecha, rapport.NºOrden, rapport.Vendedor)
                        .ConfigureAwait(false);
                }
            }
            catch (Exception ex)
            {
                try
                {
                    Elmah.ErrorLog.GetDefault(null)?.Log(new Elmah.Error(new Exception(
                        $"NestoAPI#603: no se pudo marcar como atendida la sugerencia del cliente {rapport.Número?.Trim()}/{rapport.Contacto?.Trim()} (rapport {rapport.NºOrden})", ex)));
                }
                catch
                {
                    // Sin ELMAH: no tumbar el POST de un rapport ya guardado.
                }
            }
        }

        /// <summary>
        /// NestoAPI#464: lo que el vendedor contestó sobre los empleados del centro va a la ficha
        /// del cliente PRINCIPAL (el dato es del centro, no del rapport). Con null no se toca nada.
        /// Se guarda en la misma transacción que el rapport.
        /// </summary>
        private void GuardarEmpleadosEnLaFicha(SeguimientoClienteDTO seguimientoClienteDTO)
        {
            if (!seguimientoClienteDTO.Empleados.HasValue || seguimientoClienteDTO.Cliente == null)
            {
                return;
            }
            Cliente principal = db.Clientes.FirstOrDefault(c => c.Empresa == seguimientoClienteDTO.Empresa
                && c.Nº_Cliente == seguimientoClienteDTO.Cliente && c.ClientePrincipal);
            _ = PoliticaEmpleadosCliente.AplicarAlCliente(principal, seguimientoClienteDTO.Empleados, DateTime.Now, seguimientoClienteDTO.Usuario);
        }

        /// <summary>
        /// #294: serializa los POST concurrentes del mismo cliente/contacto/usuario/día con un
        /// applock ligado a la transacción (se libera solo en commit/rollback). Timeout de 15s:
        /// si el primer POST tarda más (bloqueos tipo #271), el segundo recibe error claro en
        /// vez de colarse.
        /// </summary>
        private async Task BloquearRapportsDelDiaAsync(SeguimientoClienteDTO dto, DateTime dia)
        {
            string recurso = $"SeguimientoCliente:{dto.Cliente?.Trim()}:{dto.Contacto?.Trim()}:{dto.Usuario.Trim().ToLower()}:{dia:yyyyMMdd}";
            _ = await db.Database.ExecuteSqlCommandAsync(
                @"DECLARE @resultado int;
                  EXEC @resultado = sp_getapplock @Resource = @p0, @LockMode = 'Exclusive', @LockOwner = 'Transaction', @LockTimeout = 15000;
                  IF @resultado < 0 RAISERROR('No se pudo obtener el bloqueo de seguimientos del día; reintente en unos segundos.', 16, 1);",
                recurso).ConfigureAwait(false);
        }

        // 2601 (índice único) y 2627 (constraint única) de SQL Server.
        private static bool EsViolacionDeIndiceUnico(DbUpdateException ex)
        {
            Exception raiz = ex.GetBaseException();
            return raiz is System.Data.SqlClient.SqlException sql && (sql.Number == 2601 || sql.Number == 2627);
        }
        /*
        // DELETE: api/SeguimientosClientes/5
        [ResponseType(typeof(SeguimientoCliente))]
        public async Task<IHttpActionResult> DeleteSeguimientoCliente(int id)
        {
            SeguimientoCliente seguimientoCliente = await db.SeguimientosClientes.SingleOrDefaultAsync(s=>s.NºOrden==id);
            if (seguimientoCliente == null)
            {
                return NotFound();
            }

            db.SeguimientosClientes.Remove(seguimientoCliente);
            await db.SaveChangesAsync();

            return Ok(seguimientoCliente);
        }
        */
        // POST: api/SeguimientosClientes/Copiar
        [HttpPost]
        [Route("api/SeguimientosClientes/Copiar")]
        public async Task<IHttpActionResult> CopiarSeguimientos(CopiarSeguimientosRequest request)
        {
            if (request == null)
            {
                return BadRequest("La solicitud no puede ser nula.");
            }

            if (string.IsNullOrWhiteSpace(request.Empresa) ||
                string.IsNullOrWhiteSpace(request.ClienteOrigen) ||
                string.IsNullOrWhiteSpace(request.ClienteDestino))
            {
                return BadRequest("Empresa, ClienteOrigen y ClienteDestino son obligatorios.");
            }

            string usuario = User?.Identity?.Name ?? "API";
            string permitirCopiar = ParametrosUsuarioController.LeerParametro(request.Empresa, usuario, "PermitirCopiarSeguimientos");
            if (permitirCopiar != "1")
            {
                return BadRequest("No tiene permisos para copiar seguimientos. Contacte con el administrador.");
            }

            bool mismoCliente = request.ClienteOrigen.Trim() == request.ClienteDestino.Trim();
            string contactoOrigen = request.ContactoOrigen?.Trim();
            string contactoDestino = request.ContactoDestino?.Trim();

            if (mismoCliente && (string.IsNullOrEmpty(contactoOrigen) || string.IsNullOrEmpty(contactoDestino) || contactoOrigen == contactoDestino))
            {
                return BadRequest("Para el mismo cliente, debe indicar contactos origen y destino distintos.");
            }

            var query = db.SeguimientosClientes
                .Where(s => s.Empresa == request.Empresa && s.Número == request.ClienteOrigen);

            if (!string.IsNullOrEmpty(contactoOrigen))
            {
                query = query.Where(s => s.Contacto == request.ContactoOrigen);
            }

            var seguimientosOrigen = await query.ToListAsync();

            if (!seguimientosOrigen.Any())
            {
                return NotFound();
            }

            string prefijoComentario = string.IsNullOrEmpty(contactoOrigen)
                ? $"[Viene del c/ {request.ClienteOrigen.Trim()}]"
                : $"[Viene del c/ {request.ClienteOrigen.Trim()}/{contactoOrigen}]";

            foreach (var origen in seguimientosOrigen)
            {
                var copia = new SeguimientoCliente
                {
                    Empresa = origen.Empresa,
                    Número = request.ClienteDestino,
                    Contacto = !string.IsNullOrEmpty(contactoDestino) ? request.ContactoDestino : origen.Contacto,
                    Fecha = origen.Fecha,
                    Tipo = origen.Tipo,
                    Vendedor = origen.Vendedor,
                    Pedido = origen.Pedido,
                    ClienteNuevo = origen.ClienteNuevo,
                    Aviso = origen.Aviso,
                    Aparatos = origen.Aparatos,
                    DatosBanco = origen.DatosBanco,
                    GestiónAparatos = origen.GestiónAparatos,
                    PrimeraVisita = origen.PrimeraVisita,
                    Comentarios = $"{prefijoComentario} {origen.Comentarios}",
                    Estado = origen.Estado,
                    NumOrdenExtracto = origen.NumOrdenExtracto,
                    Cosmetica = origen.Cosmetica,
                    PersonaQueDecide = origen.PersonaQueDecide,
                    PosibleVenta = origen.PosibleVenta,
                    Usuario = UsuarioParaGrabar(usuario) // NestoAPI#827
                };
                db.SeguimientosClientes.Add(copia);
            }

            if (request.EliminarOrigen)
            {
                // Issue #267: los seguimientos origen pueden tener marcas de "leído" en
                // SeguimientosLeidos (FK hacia SeguimientoCliente, tabla SIN mapear en el EDMX).
                // Al MOVER hay que borrar esas marcas ANTES que los padres o el DELETE viola la FK
                // y falla todo el movimiento. Se borran (no se reasignan): la copia en el destino
                // es un seguimiento nuevo y debe aparecer como no leída. Todo en una transacción
                // para que la copia y el borrado del origen vayan juntos.
                using (var transaccion = db.Database.BeginTransaction())
                {
                    _ = await db.Database.ExecuteSqlCommandAsync(
                        SqlBorrarMarcasLeidoDeSeguimientos(seguimientosOrigen.Select(s => s.NºOrden)));
                    db.SeguimientosClientes.RemoveRange(seguimientosOrigen);
                    _ = await db.SaveChangesAsync();
                    transaccion.Commit();
                }
            }
            else
            {
                _ = await db.SaveChangesAsync();
            }

            return Ok(seguimientosOrigen.Count);
        }

        // Issue #267: DELETE de las marcas de leído de los seguimientos indicados. Los NºOrden son
        // enteros (PK identity de SeguimientoCliente), así que la interpolación es segura.
        internal static string SqlBorrarMarcasLeidoDeSeguimientos(IEnumerable<int> numerosOrden)
        {
            return $"DELETE FROM SeguimientosLeidos WHERE NºOrden IN ({string.Join(",", numerosOrden)})";
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                db.Dispose();
            }
            base.Dispose(disposing);
        }

        private bool SeguimientoClienteExists(int id)
        {
            return db.SeguimientosClientes.Count(e => e.NºOrden == id) > 0;
        }
    }
}