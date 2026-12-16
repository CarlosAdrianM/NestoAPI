using NestoAPI.Infraestructure;
using System.Linq.Expressions;
using System.Configuration;
using NestoAPI.Infraestructure.Buscador;
using NestoAPI.Infraestructure.Clientes;
using NestoAPI.Infraestructure.Exceptions;
using NestoAPI.Infraestructure.Remesas;
using NestoAPI.Infraestructure.Seguridad;
using NestoAPI.Infraestructure.Sincronizacion;
using NestoAPI.Infraestructure.Vendedores;
using NestoAPI.Models;
using NestoAPI.Models.Clientes;
using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Data;
using System.Data.Entity;
using System.Data.Entity.Infrastructure;
using NestoAPI.Infrastructure;
using System.Data.SqlClient;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading.Tasks;
using System.Web.Http;
using System.Web.Http.Description;

namespace NestoAPI.Controllers
{

    public partial class ClientesController : ApiController
    {
        private IServicioVendedores servicioVendedores { get; }
        private readonly NVEntities db;
        private readonly IGestorClientes _gestorClientes;
        private readonly IGestorSincronizacion _gestorSincronizacion;
        // Carlos 06/07/15: lo pongo para desactivar el Lazy Loading
        public ClientesController(IGestorClientes gestorClientes, IServicioVendedores servicioVendedores, IGestorSincronizacion gestorSincronizacion = null,
            Infraestructure.Clientes.IServicioValidacionNif servicioValidacionNif = null, NVEntities dbInyectada = null,
            IServicioVendedoresVisibles vendedoresVisibles = null)
        {
            // NestoAPI#473: inyectable para los tests que necesitan que SaveChanges falle como falla
            // un trigger; en producción sigue siendo el contexto propio del controller.
            db = dbInyectada ?? new NVEntities();
            db.Configuration.LazyLoadingEnabled = false;
            this.servicioVendedores = servicioVendedores;
            _gestorClientes = gestorClientes;
            _gestorSincronizacion = gestorSincronizacion ?? new GestorSincronizacion(db);
            // NestoAPI#327: inyectable para tests; por defecto usa el db del controller
            _servicioValidacionNif = servicioValidacionNif ?? new Infraestructure.Clientes.ServicioValidacionNif(db);
            // Nesto#521: la misma regla que GET api/Clientes/SugerenciasContacto, para GetClientesProbabilidadVenta.
            _vendedoresVisibles = vendedoresVisibles ?? new ServicioVendedoresVisibles(db, servicioVendedores);
        }

        private readonly IServicioVendedoresVisibles _vendedoresVisibles;

        private readonly Infraestructure.Clientes.IServicioValidacionNif _servicioValidacionNif;

        //public ClientesController() : this(null, null)
        //{
        //}

        // POST: api/Clientes/CorregirNif
        // NestoAPI#327 / Nesto#417: "ponerlo en un sitio y se arregla todo". Valida el NIF
        // nuevo contra el censo de la AEAT y, solo si es correcto, lo escribe en TODOS los
        // contactos del cliente, registra la validación (facturar deja de avisar/bloquear) y
        // audita el cambio. Si la AEAT lo rechaza, no se toca nada y se devuelve el motivo.
        [System.Web.Http.Authorize]
        [System.Web.Http.HttpPost]
        [System.Web.Http.Route("api/Clientes/CorregirNif")]
        public async Task<IHttpActionResult> CorregirNif([FromBody] CorregirNifRequest peticion)
        {
            if (peticion == null || string.IsNullOrWhiteSpace(peticion.Cliente) || string.IsNullOrWhiteSpace(peticion.Nif))
            {
                return BadRequest("Hay que indicar el cliente y el NIF nuevo.");
            }

            string usuario = UsuarioAuditoriaHelper.Resolver(User, null);
            Infraestructure.Clientes.ResultadoCorreccionNif resultado =
                await _servicioValidacionNif.CorregirNif(peticion.Cliente, peticion.Nif, usuario);

            if (!resultado.Corregido)
            {
                return BadRequest(resultado.Motivo);
            }
            // Retención por NIF incorrecto (16/12/26): sus pedidos retenidos por el NIF se liberan ya (por Hangfire; nunca lanza)
            Infraestructure.PedidosVenta.Retencion.RetencionNifJobsService.EncolarLiberacion(peticion.Cliente);
            return Ok(resultado);
        }

        public class CorregirNifRequest
        {
            public string Cliente { get; set; }
            public string Nif { get; set; }
        }

        // POST: api/Clientes/MarcarIdentificacionExtranjera
        // NestoAPI#339: pasaportes y demás identificaciones extranjeras — dejan de validarse
        // contra el censo (no aplica) y las facturas se declaran a Verifactu con IDOtro.
        [System.Web.Http.Authorize]
        [System.Web.Http.HttpPost]
        [System.Web.Http.Route("api/Clientes/MarcarIdentificacionExtranjera")]
        public async Task<IHttpActionResult> MarcarIdentificacionExtranjera([FromBody] MarcarIdentificacionExtranjeraRequest peticion)
        {
            if (peticion == null || string.IsNullOrWhiteSpace(peticion.Cliente))
            {
                return BadRequest("Hay que indicar el cliente, el tipo de identificación y el país.");
            }
            string usuario = UsuarioAuditoriaHelper.Resolver(User, null);
            Infraestructure.Clientes.ResultadoCorreccionNif resultado = await _servicioValidacionNif
                .MarcarIdentificacionExtranjera(peticion.Cliente, peticion.TipoIdentificacion, peticion.Pais, usuario, peticion.Nif);
            if (!resultado.Corregido)
            {
                return BadRequest(resultado.Motivo);
            }
            // Retención por NIF incorrecto (16/12/26): sus pedidos retenidos por el NIF se liberan ya (por Hangfire; nunca lanza)
            Infraestructure.PedidosVenta.Retencion.RetencionNifJobsService.EncolarLiberacion(peticion.Cliente);
            return Ok(resultado);
        }

        public class MarcarIdentificacionExtranjeraRequest
        {
            public string Cliente { get; set; }
            /// <summary>Catálogo L7 AEAT: 02 NIF-IVA, 03 pasaporte, 04 doc. del país,
            /// 05 cert. residencia, 06 otro, 07 no censado.</summary>
            public string TipoIdentificacion { get; set; }
            /// <summary>ISO 3166-1 alfa-2 (FR, MA, GB...).</summary>
            public string Pais { get; set; }
            /// <summary>NestoAPI#356/#354: NIF-IVA extranjero COMPLETO (opcional). Si se indica, se
            /// propaga a las fichas y facturas sin declarar (el char(9) antiguo lo truncaba).</summary>
            public string Nif { get; set; }
        }

        // GET: api/Clientes/NifIncorrectos?vendedor=
        // NestoAPI#327: listado para las pantallas de corrección (Nesto#417 / NestoApp#157).
        // Fichas cuya validación vigente es INCORRECTA, priorizando las que tienen pedido
        // pendiente de servir o facturar. El filtro por vendedor lo aplican los clientes
        // según el rol (administración/dirección sin filtro; vendedor con el suyo). Si el
        // vendedor es JEFE DE EQUIPO, el servidor lo expande a él + su equipo (EquiposVenta),
        // sin que el cliente tenga que saberlo.
        [System.Web.Http.Authorize]
        [System.Web.Http.HttpGet]
        [System.Web.Http.Route("api/Clientes/NifIncorrectos")]
        public async Task<IHttpActionResult> GetNifIncorrectos(string vendedor = null)
        {
            List<string> vendedores = null;
            if (!string.IsNullOrWhiteSpace(vendedor))
            {
                List<string> equipo = await servicioVendedores.VendedoresEquipoString(
                    Constantes.Empresas.EMPRESA_POR_DEFECTO, vendedor);
                vendedores = (equipo ?? new List<string>())
                    .Concat(new[] { vendedor })
                    .Where(v => !string.IsNullOrWhiteSpace(v))
                    .Select(v => v.Trim())
                    .Distinct()
                    .ToList();
            }
            var lista = await _servicioValidacionNif.ListarNifIncorrectos(vendedores);
            return Ok(lista);
        }

        // GET: api/Clientes
        // contactoTelefonicoPrimero (sugerencia 582): lo pide el selector de Rapports de Nesto; si el
        // vendedor es telefónico, dentro de cada cliente van primero los contactos en estado 9.
        // vendedorTelefonico (opcional, Carlos 27/11/26): si viene, es él quien decide si quien busca es telefónico
        // y «vendedor» queda solo como filtro (vacío = todos los vendedores): así la centralita con
        // PermitirVerClientesTodosLosVendedores encuentra clientes de otros sin perder la prioridad. Sin él,
        // decide «vendedor», como siempre (Nesto ya publicado, NestoApp).
        // incluirNulos (sugerencia 1691, 15/12/26, aditivo): con true, al final de la lista van también los contactos anulados
        // (Estado = -1) que coinciden con el filtro y con el vendedor, para poder encontrarlos y recuperarlos desde la ficha. Sin él,
        // exactamente lo de siempre. Un token de cliente de la tienda no lo puede usar (se ignora).
        public async Task<IQueryable<ClienteDTO>> GetClientes(string empresa, string vendedor, string filtro, bool contactoTelefonicoPrimero = false, string vendedorTelefonico = null, bool incluirNulos = false)
        {
            if ((filtro == null) || ((filtro.Length < 4) && (!filtro.All(c => char.IsDigit(c)))))
            {
                throw new NestoBusinessException("Por favor, utilice un filtro de al menos 4 caracteres");
            }
            List<string> vendedoresLista;
            if (string.IsNullOrWhiteSpace(vendedor))
            {
                vendedoresLista = new List<string>();
            }
            else
            {
                //// Crear una instancia del controlador VendedoresController
                //VendedoresController vendedoresController = new VendedoresController();

                //// Llamar al método GetVendedores con los parámetros deseados
                //var resultado = await vendedoresController.GetVendedores(empresa, vendedor).ConfigureAwait(false);
                List<VendedorDTO> listaVendedores;
                listaVendedores = await servicioVendedores.VendedoresEquipo(empresa, vendedor).ConfigureAwait(false);
                //// Puedes procesar el resultado y devolver la respuesta adecuada
                //if (resultado is OkNegotiatedContentResult<List<VendedorDTO>>)
                //{
                //    listaVendedores = ((OkNegotiatedContentResult<List<VendedorDTO>>)resultado).Content;
                //}
                //else //(resultado is BadRequestErrorMessageResult)
                //{
                //    var mensajeError = ((BadRequestErrorMessageResult)resultado).Message;
                //    // Manejar el error de acuerdo a tus necesidades
                //    throw new Exception(mensajeError);
                //}
                vendedoresLista = listaVendedores.Select(v => v.vendedor).ToList();

            }
            IQueryable<Cliente> clientesVendedor = from c in db.Clientes
                                                   join v in db.VendedoresClientesGruposProductos

                                                   //This is how you join by multiple values
                                                   on new { empresa = c.Empresa, cliente = c.Nº_Cliente, contacto = c.Contacto } equals new { empresa = v.Empresa, cliente = v.Cliente, contacto = v.Contacto }
                                                   into jointData

                                                   //This is how you actually turn the join into a left-join
                                                   from jointRecord in jointData.DefaultIfEmpty()

                                                       //where vendedor == "" || vendedor == null || (c.Empresa == empresa && (c.Vendedor == vendedor || jointRecord.Vendedor == vendedor))
                                                   where vendedor == "" || vendedor == null || vendedoresLista.Contains(c.Vendedor) || (jointRecord != null && vendedoresLista.Contains(jointRecord.Vendedor))
                                                   select c;

            IQueryable<Cliente> clientesTabla = db.Clientes
                .Where(c =>
                c.Empresa == empresa && c.Estado >= 0 &&
                (
                    c.Nº_Cliente.Equals(filtro) ||
                    c.Nombre.Contains(filtro) ||
                    c.Dirección.Contains(filtro) ||
                    c.Teléfono.Contains(filtro) ||
                    c.CIF_NIF.Contains(filtro) ||
                    c.Población.Contains(filtro) ||
                    c.Comentarios.Contains(filtro)
                ))
                .Select(c => c);

            IQueryable<ClienteDTO> clientes = from c in clientesTabla
                                                  //where c.Clientes1.Any(s => clientesVendedor.Contains(s))
                                              where clientesVendedor.Contains(c)
                                              select new ClienteDTO
                                              {
                                                  albaranValorado = c.AlbaranValorado,
                                                  cadena = c.Cadena.Trim(),
                                                  ccc = c.CCC.Trim(),
                                                  cifNif = c.CIF_NIF.Trim(),
                                                  cliente = c.Nº_Cliente.Trim(),
                                                  clientePrincipal = c.ClientePrincipal,
                                                  codigoPostal = c.CodPostal.Trim(),
                                                  comentarioPicking = c.ComentarioPicking.Trim(),
                                                  comentarioRuta = c.ComentarioRuta.Trim(),
                                                  comentarios = c.Comentarios,
                                                  contacto = c.Contacto.Trim(),
                                                  copiasAlbaran = c.NºCopiasAlbarán,
                                                  copiasFactura = c.NºCopiasFactura,
                                                  direccion = c.Dirección.Trim(),
                                                  empresa = c.Empresa.Trim(),
                                                  estado = c.Estado,
                                                  grupo = c.Grupo.Trim(),
                                                  iva = c.IVA.Trim(),
                                                  mantenerJunto = c.MantenerJunto,
                                                  noComisiona = c.NoComisiona,
                                                  nombre = c.Nombre.Trim(),
                                                  periodoFacturacion = c.PeriodoFacturación.Trim(),
                                                  poblacion = c.Población.Trim(),
                                                  provincia = c.Provincia.Trim(),
                                                  ruta = c.Ruta.Trim(),
                                                  servirJunto = c.ServirJunto,
                                                  telefono = c.Teléfono.Trim(),
                                                  vendedor = c.Vendedor.Trim(),
                                                  web = c.Web.Trim(),
                                                  empleados = c.Empleados,
                                                  empleadosFecha = c.EmpleadosFecha
                                              };

            List<ClienteDTO> lista = clientes.OrderByDescending(o => o.cliente.Equals(filtro)).ToList();

            // NestoAPI#544 (f): sin resultados y con formato de factura, el cliente de esa factura
            // (respetando el filtro por vendedor: clientesVendedor ya lo lleva)
            if (!lista.Any())
            {
                IQueryable<Cliente> porFactura = Infraestructure.Clientes.BuscadorClientesPorFactura
                    .ClienteDeLaFactura(db, clientesVendedor, empresa, filtro);
                if (porFactura != null)
                {
                    lista = porFactura.Select(PROYECCION_CLIENTE).ToList();
                }
            }
            string quienBusca = string.IsNullOrWhiteSpace(vendedorTelefonico) ? vendedor : vendedorTelefonico;
            if (contactoTelefonicoPrimero && ContactoTelefonicoPrimero.EsVendedorTelefonico(db.Vendedores, empresa, quienBusca))
            {
                lista = ContactoTelefonicoPrimero.Ordenar(lista);
            }
            // Sugerencia 1691: los anulados, después de todos los activos (y sin tocar la consulta de siempre)
            if (BuscaNulos(incluirNulos, User))
            {
                lista = AnadirNulosAlFinal(lista, LeerNulosSeguro(clientesVendedor, empresa, filtro));
            }
            // NestoAPI#879: la dirección completa (con la Dirección 2) de toda la lista, en una consulta
            DireccionCompletaCliente.Rellenar(db, lista);
            // Nesto#656 / NestoApp#303: el nombre del estado, en memoria después de materializar (sin JOIN; caché por empresa)
            NombresEstadoCliente.Rellenar(lista);
            return lista.AsQueryable();
        }

        /// <summary>Sugerencia 1691: como mucho estos contactos anulados en una búsqueda con <c>incluirNulos</c>.</summary>
        internal const int MAXIMO_NULOS_BUSQUEDA = 50;

        /// <summary>
        /// Sugerencia 1691: ¿se buscan también los anulados? Solo si se piden y quien llama no es un cliente de la tienda (con su token,
        /// <c>incluirNulos</c> se ignora: ve lo mismo que antes).
        /// </summary>
        internal static bool BuscaNulos(bool incluirNulos, System.Security.Principal.IPrincipal usuario)
        {
            return incluirNulos && !ValidadorAccesoCliente.EsClienteTienda(usuario);
        }

        /// <summary>
        /// Sugerencia 1691: los contactos ANULADOS (Estado = -1) de la empresa que coinciden con el filtro (los mismos campos que la búsqueda
        /// de siempre) y con el vendedor (<paramref name="clientesVendedor"/>, la misma condición). Primero el número exacto y como mucho
        /// <see cref="MAXIMO_NULOS_BUSQUEDA"/>. Consulta aparte, por SQL: el índice de Lucene no los tiene y la de siempre no se toca.
        /// </summary>
        internal static IQueryable<ClienteDTO> ConsultaNulos(IQueryable<Cliente> clientes, IQueryable<Cliente> clientesVendedor, string empresa, string filtro)
        {
            short nulo = Constantes.Clientes.Estados.NULO;
            return clientes
                .Where(c => c.Empresa == empresa && c.Estado == nulo &&
                (
                    c.Nº_Cliente.Equals(filtro) ||
                    c.Nombre.Contains(filtro) ||
                    c.Dirección.Contains(filtro) ||
                    c.Teléfono.Contains(filtro) ||
                    c.CIF_NIF.Contains(filtro) ||
                    c.Población.Contains(filtro) ||
                    c.Comentarios.Contains(filtro)
                ))
                .Where(c => clientesVendedor.Contains(c))
                .OrderByDescending(c => c.Nº_Cliente == filtro)
                .ThenBy(c => c.Nº_Cliente)
                .ThenBy(c => c.Contacto)
                .Take(MAXIMO_NULOS_BUSQUEDA)
                .Select(PROYECCION_CLIENTE);
        }

        /// <summary>Sugerencia 1691: si la lectura de los anulados falla, la búsqueda sale con los activos (y queda en ELMAH).</summary>
        private List<ClienteDTO> LeerNulosSeguro(IQueryable<Cliente> clientesVendedor, string empresa, string filtro)
        {
            try
            {
                return ConsultaNulos(db.Clientes, clientesVendedor, empresa, filtro).ToList();
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception(
                    $"[Buscador] No se han podido buscar los contactos anulados para '{filtro}' (sale la búsqueda sin ellos): {ex.Message}", ex));
                return new List<ClienteDTO>();
            }
        }

        /// <summary>
        /// Sugerencia 1691: los anulados van DETRÁS de todos los activos, en su orden; uno que ya estuviera en la lista (la factura de un
        /// cliente de baja, NestoAPI#544) no se repite.
        /// </summary>
        internal static List<ClienteDTO> AnadirNulosAlFinal(List<ClienteDTO> activos, IEnumerable<ClienteDTO> nulos)
        {
            string Clave(ClienteDTO c) => $"{c.empresa?.Trim()}|{c.cliente?.Trim()}|{c.contacto?.Trim()}";
            List<ClienteDTO> resultado = (activos ?? new List<ClienteDTO>()).ToList();
            var yaEstan = new HashSet<string>(resultado.Select(Clave));
            resultado.AddRange((nulos ?? Enumerable.Empty<ClienteDTO>()).Where(c => c != null && yaEstan.Add(Clave(c))));
            return resultado;
        }

        // GET: api/Clientes

        /// <summary>
        /// NestoAPI#455: la proyección estaba repetida en cada búsqueda; ahora es una sola, para
        /// que el camino por índice y el de siempre devuelvan EXACTAMENTE el mismo DTO.
        /// </summary>
        private static readonly Expression<Func<Cliente, ClienteDTO>> PROYECCION_CLIENTE =
            clienteEncontrado => new ClienteDTO
            {
                albaranValorado = clienteEncontrado.AlbaranValorado,
                cadena = clienteEncontrado.Cadena.Trim(),
                ccc = clienteEncontrado.CCC.Trim(),
                cifNif = clienteEncontrado.CIF_NIF.Trim(),
                cliente = clienteEncontrado.Nº_Cliente.Trim(),
                clientePrincipal = clienteEncontrado.ClientePrincipal,
                codigoPostal = clienteEncontrado.CodPostal.Trim(),
                comentarioPicking = clienteEncontrado.ComentarioPicking.Trim(),
                comentarioRuta = clienteEncontrado.ComentarioRuta.Trim(),
                comentarios = clienteEncontrado.Comentarios,
                contacto = clienteEncontrado.Contacto.Trim(),
                copiasAlbaran = clienteEncontrado.NºCopiasAlbarán,
                copiasFactura = clienteEncontrado.NºCopiasFactura,
                direccion = clienteEncontrado.Dirección.Trim(),
                empresa = clienteEncontrado.Empresa.Trim(),
                estado = clienteEncontrado.Estado,
                grupo = clienteEncontrado.Grupo.Trim(),
                iva = clienteEncontrado.IVA.Trim(),
                mantenerJunto = clienteEncontrado.MantenerJunto,
                noComisiona = clienteEncontrado.NoComisiona,
                nombre = clienteEncontrado.Nombre.Trim(),
                periodoFacturacion = clienteEncontrado.PeriodoFacturación.Trim(),
                poblacion = clienteEncontrado.Población.Trim(),
                provincia = clienteEncontrado.Provincia.Trim(),
                ruta = clienteEncontrado.Ruta.Trim(),
                servirJunto = clienteEncontrado.ServirJunto,
                telefono = clienteEncontrado.Teléfono.Trim(),
                vendedor = clienteEncontrado.Vendedor.Trim(),
                web = clienteEncontrado.Web.Trim(),
                empleados = clienteEncontrado.Empleados,
                empleadosFecha = clienteEncontrado.EmpleadosFecha
            };

        public IQueryable<ClienteDTO> GetClientes(string empresa, string filtro)
        {
            // filtro puede llegar como null (p.ej. NestoApp manda ?filtro= al limpiar la búsqueda):
            // se trata como filtro inválido en vez de lanzar NullReferenceException.
            if (string.IsNullOrEmpty(filtro) || (filtro.Length < 4 && !filtro.All(c => char.IsDigit(c))))
            {
                throw new NestoBusinessException("Por favor, utilice un filtro de al menos 4 caracteres");
            }

            // NestoAPI#455: con el índice activado, el orden lo decide el buscador (número exacto
            // primero y después por lo que compra cada uno). Si está apagado, si el índice todavía
            // no se ha construido o si no encuentra nada, se sigue por el camino de siempre: nadie
            // se queda sin buscar clientes por culpa del buscador.
            List<ClienteDTO> porIndice = BuscarPorIndice(empresa, filtro);
            if (porIndice != null)
            {
                // NestoAPI#566: el índice se reconstruye por las noches, así que un cliente creado
                // (o recuperado, o al que le han cambiado el nombre) hoy no está en él. Antes, si el
                // índice devolvía CUALQUIER otra cosa, el nuevo no salía ni buscando su número.
                List<ClienteDTO> mezclados = MezclarConLosQueNoConoceElIndice(porIndice, BuscarTocadosDesdeElIndice(empresa, filtro), filtro);
                DireccionCompletaCliente.Rellenar(db, mezclados); // NestoAPI#879
                NombresEstadoCliente.Rellenar(mezclados); // Nesto#656 / NestoApp#303
                return mezclados.AsQueryable();
            }

            List<ClienteDTO> clientes = db.Clientes
                .Where(FiltroDeSiempre(empresa, filtro))
                .Select(PROYECCION_CLIENTE)
                .OrderByDescending(o => o.cliente.Equals(filtro))
                .ToList();

            // NestoAPI#544 (f): sin resultados y con formato de factura (NV2615541), el cliente de
            // esa factura, para contabilizar la transferencia yendo directo a la ficha
            if (!clientes.Any())
            {
                IQueryable<Cliente> porFactura = Infraestructure.Clientes.BuscadorClientesPorFactura
                    .ClienteDeLaFactura(db, db.Clientes, empresa, filtro);
                if (porFactura != null)
                {
                    clientes = porFactura.Select(PROYECCION_CLIENTE).ToList();
                }
            }

            DireccionCompletaCliente.Rellenar(db, clientes); // NestoAPI#879
            NombresEstadoCliente.Rellenar(clientes); // Nesto#656 / NestoApp#303
            return clientes.AsQueryable();
        }

        /// <summary>La búsqueda de siempre, campo a campo, sobre los clientes en activo.</summary>
        private static Expression<Func<Cliente, bool>> FiltroDeSiempre(string empresa, string filtro)
        {
            return c => c.Empresa == empresa && c.Estado >= 0 &&
                (
                    c.Nº_Cliente.Equals(filtro) ||
                    c.Nombre.Contains(filtro) ||
                    c.Dirección.Contains(filtro) ||
                    c.Teléfono.Contains(filtro) ||
                    c.CIF_NIF.Contains(filtro) ||
                    c.Población.Contains(filtro) ||
                    c.Comentarios.Contains(filtro)
                );
        }

        /// <summary>Holgura por si el reloj del servidor de la API y el de la base de datos no van a la par.</summary>
        private const int MINUTOS_HOLGURA_INDICE = 10;

        /// <summary>
        /// NestoAPI#566: lo que el índice puede no conocer y coincide con la búsqueda de siempre:
        /// los clientes dados de alta desde que se construyó y, siempre, el del número exacto.
        ///
        /// <para>«Fecha Modificación» es en la práctica la fecha de ALTA: las modificaciones no la
        /// tocan (30/09/26: la ficha 3072, recuperada de baja el día antes, seguía con fecha de
        /// 2002). Por eso una ficha recuperada o renombrada hoy solo está garantizada por su número;
        /// por nombre sale mañana, con el índice nuevo.</para>
        ///
        /// <para>Mira la base de datos y no quién dio el alta, así que vale para cualquier origen
        /// (Nesto, la app, Nesto viejo). Si falla, lista vacía: la búsqueda por índice no se
        /// pierde por esto.</para>
        /// </summary>
        private List<ClienteDTO> BuscarTocadosDesdeElIndice(string empresa, string filtro)
        {
            try
            {
                // Un índice de antes de guardar su fecha: se construye cada noche, con ayer sobra
                DateTime desde = (BuscadorClientes.FechaConstruccion() ?? DateTime.Today.AddDays(-1))
                    .AddMinutes(-MINUTOS_HOLGURA_INDICE);
                return ConsultaDeLosQueNoConoceElIndice(db.Clientes, empresa, filtro, desde).ToList();
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception(
                    $"[Buscador] No se han podido buscar los clientes posteriores al índice para '{filtro}': {ex.Message}", ex));
                return new List<ClienteDTO>();
            }
        }

        /// <summary>La consulta, aparte, para poder probarla contra una base de datos de verdad.</summary>
        internal static IQueryable<ClienteDTO> ConsultaDeLosQueNoConoceElIndice(
            IQueryable<Cliente> clientes, string empresa, string filtro, DateTime desde)
        {
            return clientes
                .Where(FiltroDeSiempre(empresa, filtro))
                .Where(c => c.Fecha_Modificación >= desde || c.Nº_Cliente == filtro)
                .Select(PROYECCION_CLIENTE);
        }

        /// <summary>
        /// NestoAPI#566: a lo que encuentra el índice se le añaden, delante, los clientes tocados
        /// después de construirlo que el índice no ha devuelto. El número de cliente exacto va
        /// siempre el primero, venga de donde venga; el resto del índice conserva su orden.
        /// </summary>
        internal static List<ClienteDTO> MezclarConLosQueNoConoceElIndice(
            List<ClienteDTO> delIndice, List<ClienteDTO> tocadosDespues, string filtro)
        {
            string Clave(ClienteDTO c) => $"{c.cliente?.Trim()}|{c.contacto?.Trim()}";

            delIndice = delIndice ?? new List<ClienteDTO>();
            var yaEstan = new HashSet<string>(delIndice.Select(Clave));
            List<ClienteDTO> nuevos = (tocadosDespues ?? new List<ClienteDTO>())
                .Where(c => yaEstan.Add(Clave(c)))
                .ToList();

            // OrderBy es estable: dentro de cada grupo se respeta el orden de llegada
            return nuevos.Concat(delIndice)
                .OrderByDescending(c => c.cliente?.Trim() == filtro?.Trim())
                .ToList();
        }

        /// <summary>
        /// NestoAPI#455: apagado mientras se rueda. Con "true" en el appSettings, las búsquedas de
        /// clientes salen del índice Lucene en vez de los LIKE de siempre.
        /// </summary>
        internal const string CLAVE_BUSCADOR_CLIENTES = "Buscador:ClientesPorIndice";

        internal static bool BuscadorPorIndiceActivo(string valor)
        {
            return string.Equals(valor?.Trim(), "true", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Los clientes que encuentra el índice, en su orden. Devuelve null cuando no se puede o no
        /// hay nada, que para el que llama significa "sigue por el camino de siempre".
        /// </summary>
        private List<ClienteDTO> BuscarPorIndice(string empresa, string filtro)
        {
            if (!BuscadorPorIndiceActivo(ConfigurationManager.AppSettings[CLAVE_BUSCADOR_CLIENTES]))
            {
                return null;
            }

            try
            {
                List<ClaveCliente> claves = BuscadorClientes.Buscar(empresa, filtro, 100);
                if (!claves.Any())
                {
                    return null;
                }

                List<string> numeros = claves.Select(c => c.Cliente).Distinct().ToList();
                List<ClienteDTO> encontrados = db.Clientes
                    .Where(c => c.Empresa == empresa && c.Estado >= 0 && numeros.Contains(c.Nº_Cliente))
                    .Select(PROYECCION_CLIENTE)
                    .ToList();

                // El orden lo manda el buscador, no la base de datos
                Dictionary<string, int> orden = numeros
                    .Select((numero, posicion) => new { numero, posicion })
                    .ToDictionary(x => x.numero, x => x.posicion);

                return encontrados
                    .OrderBy(c => orden.TryGetValue(c.cliente, out int posicion) ? posicion : int.MaxValue)
                    .ToList();
            }
            catch (Exception ex)
            {
                // Un índice corrupto o a medio construir no puede dejar sin buscar a nadie
                ElmahHelper.Log(new Exception(
                    $"[Buscador] No se ha podido buscar el cliente '{filtro}' por índice, " +
                    $"se usa la búsqueda de siempre: {ex.Message}", ex));
                return null;
            }
        }

        // GET: api/Clientes
        public IQueryable<ClienteDTO> GetClientes(string filtro)
        {

            if (filtro.Length < 4)
            {
                throw new NestoBusinessException("Por favor, utilice un filtro de al menos 4 caracteres");
            }

            List<ClienteDTO> clientes = db.Clientes
                .Where(c => c.Estado >= 0 &&
                (
                    c.Nombre.Contains(filtro) ||
                    c.Dirección.Contains(filtro) ||
                    c.Teléfono.Contains(filtro) ||
                    c.CIF_NIF.Contains(filtro) ||
                    c.Población.Contains(filtro) ||
                    c.Comentarios.Contains(filtro)
                ))
                .Select(clienteEncontrado => new ClienteDTO
                {
                    albaranValorado = clienteEncontrado.AlbaranValorado,
                    cadena = clienteEncontrado.Cadena.Trim(),
                    ccc = clienteEncontrado.CCC.Trim(),
                    cifNif = clienteEncontrado.CIF_NIF.Trim(),
                    cliente = clienteEncontrado.Nº_Cliente.Trim(),
                    clientePrincipal = clienteEncontrado.ClientePrincipal,
                    codigoPostal = clienteEncontrado.CodPostal.Trim(),
                    comentarioPicking = clienteEncontrado.ComentarioPicking.Trim(),
                    comentarioRuta = clienteEncontrado.ComentarioRuta.Trim(),
                    comentarios = clienteEncontrado.Comentarios,
                    contacto = clienteEncontrado.Contacto.Trim(),
                    copiasAlbaran = clienteEncontrado.NºCopiasAlbarán,
                    copiasFactura = clienteEncontrado.NºCopiasFactura,
                    direccion = clienteEncontrado.Dirección.Trim(),
                    empresa = clienteEncontrado.Empresa.Trim(),
                    estado = clienteEncontrado.Estado,
                    grupo = clienteEncontrado.Grupo.Trim(),
                    iva = clienteEncontrado.IVA.Trim(),
                    mantenerJunto = clienteEncontrado.MantenerJunto,
                    noComisiona = clienteEncontrado.NoComisiona,
                    nombre = clienteEncontrado.Nombre.Trim(),
                    periodoFacturacion = clienteEncontrado.PeriodoFacturación.Trim(),
                    poblacion = clienteEncontrado.Población.Trim(),
                    provincia = clienteEncontrado.Provincia.Trim(),
                    ruta = clienteEncontrado.Ruta.Trim(),
                    servirJunto = clienteEncontrado.ServirJunto,
                    telefono = clienteEncontrado.Teléfono.Trim(),
                    vendedor = clienteEncontrado.Vendedor.Trim(),
                    web = clienteEncontrado.Web.Trim(),
                    empleados = clienteEncontrado.Empleados,
                    empleadosFecha = clienteEncontrado.EmpleadosFecha
                }).ToList();

            DireccionCompletaCliente.Rellenar(db, clientes); // NestoAPI#879 (puede mezclar empresas: una consulta por empresa)
            NombresEstadoCliente.Rellenar(clientes); // Nesto#656 / NestoApp#303 (una lectura por empresa, cacheada)
            return clientes.AsQueryable();
        }

        [HttpGet]
        [Route("api/Clientes/GetClientesProbabilidadVenta")]
        // GET: http://localhost:53364/api/Clientes/GetClientesProbabilidadVenta?vendedor=CAM&numeroClientes=10
        [ResponseType(typeof(List<ClienteProbabilidadVenta>))]
        public async Task<IHttpActionResult> GetClientesProbabilidadVenta(string vendedor, int numeroClientes = 20, string tipoInteraccion = "", string grupoSubgrupo = "")
        {
            // Nesto#521: el propio, los de su equipo (jefes de ventas) o cualquiera (Dirección). Sin vendedor se deja como
            // estaba: no hay de quién comprobar nada.
            if (!string.IsNullOrWhiteSpace(vendedor)
                && !await _vendedoresVisibles.PuedeVer(User, Constantes.Empresas.EMPRESA_POR_DEFECTO, vendedor).ConfigureAwait(false))
            {
                return ResponseMessage(Request.CreateErrorResponse(HttpStatusCode.Forbidden, ServicioVendedoresVisibles.MENSAJE_SIN_PERMISO));
            }
            List<ClienteProbabilidadVenta> respuesta = await _gestorClientes.BuscarClientesPorProbabilidadVenta(vendedor, numeroClientes, tipoInteraccion, grupoSubgrupo);

            return Ok(respuesta);
        }


        /// <summary>
        /// Nesto#340 (slice A3): "¿existe este cliente en esta empresa?", tal y como lo pregunta
        /// el modulo de Agencias antes de contabilizar un reembolso. Devuelve un booleano pelado.
        ///
        /// NO se reutiliza GET api/Clientes (que con el contacto vacio ya devuelve el principal)
        /// por una diferencia que NO es cosmetica: aquel NO filtra por estado y este SI. Agencias
        /// exige Estado >= 0, o sea cliente de alta. Contestar que si con un cliente dado de baja
        /// dejaria contabilizar un reembolso contra el, que es justo lo que la comprobacion
        /// pretende evitar. Y como el llamante solo mira si hay cliente o no, la diferencia
        /// pasaria inadvertida.
        ///
        /// Devuelve 200 con true/false, nunca 404: "no existe" es una respuesta, no un error.
        /// </summary>
        [HttpGet]
        [Route("api/Clientes/ExistePrincipalActivo")]
        [ResponseType(typeof(bool))]
        public async Task<IHttpActionResult> GetExistePrincipalActivo(string empresa, string cliente)
        {
            if (string.IsNullOrWhiteSpace(empresa) || string.IsNullOrWhiteSpace(cliente))
            {
                return BadRequest("Hay que indicar 'empresa' y 'cliente'.");
            }

            bool existe = await PrincipalesActivos(db.Clientes, empresa, cliente)
                .AnyAsync().ConfigureAwait(false);
            return Ok(existe);
        }

        /// <summary>
        /// El criterio de "cliente principal de alta", aparte para poder probarlo: el endpoint que
        /// lo usa consulta la base de datos directamente y no se puede falsear.
        ///
        /// Lo que hay que dejar clavado es el filtro de estado. Sin el, el endpoint contesta que si
        /// con un cliente dado de baja y Agencias contabiliza el reembolso contra el, que es
        /// exactamente lo que la comprobacion existe para impedir. Y no se notaria: el llamante
        /// solo mira si hay cliente o no.
        /// </summary>
        internal static IQueryable<Cliente> PrincipalesActivos(IQueryable<Cliente> clientes,
            string empresa, string cliente)
        {
            return clientes.Where(c => c.Empresa == empresa
                                    && c.Nº_Cliente == cliente
                                    && c.ClientePrincipal
                                    && c.Estado >= Constantes.Clientes.Estados.VISITA_PRESENCIAL);
        }

        // GET: api/Clientes/5
        [ResponseType(typeof(ClienteDTO))]
        // vendedorTelefonico (sugerencia 582): lo manda el selector de Rapports de Nesto. Sin contacto
        // y con un vendedor telefónico, se devuelve el contacto en estado 9 en vez del principal.
        public async Task<IHttpActionResult> GetCliente(string empresa, string cliente, string contacto, string vendedorTelefonico = null)
        {
            // Sin contacto se busca el principal, y ahí hay que elegir: la ficha del cliente NO
            // garantiza un único ClientePrincipal. Hoy hay 79 clientes con más de uno, casi siempre
            // porque al anular un contacto se le deja la marca puesta y se crea otro (el 34154:
            // contacto "0" anulado y contacto "1" de alta, los dos principales). Con
            // SingleOrDefaultAsync eso era un 500 -"Sequence contains more than one element"- y el
            // usuario no podía ni abrir la ficha.
            //
            // NO sirve reutilizar PrincipalesActivos (el de ExisteClientePrincipalActivo): añade
            // Estado >= 0, y hay 19.405 clientes cuyo único principal está anulado. Filtrarlos
            // convertiría en 404 la ficha de todos los clientes dados de baja, que SÍ se consultan.
            //
            // Se ordena en su lugar: primero los que no están anulados y, a igualdad, el contacto más
            // bajo. Determinista, no deja fuera a nadie y devuelve el contacto vivo cuando lo hay.
            Cliente clienteEncontrado = null;
            bool sinContacto = contacto == null || contacto.Trim() == "";
            if (sinContacto && ContactoTelefonicoPrimero.EsVendedorTelefonico(db.Vendedores, empresa, vendedorTelefonico))
            {
                clienteEncontrado = await ContactoTelefonicoPrimero
                    .ContactosTelefonicos(db.Clientes, empresa, cliente, vendedorTelefonico)
                    .FirstOrDefaultAsync();
            }
            clienteEncontrado = clienteEncontrado ?? (!sinContacto
                ? await (from c in db.Clientes where c.Empresa == empresa && c.Nº_Cliente == cliente && c.Contacto == contacto select c).SingleOrDefaultAsync()
                : await (from c in db.Clientes
                         where c.Empresa == empresa && c.Nº_Cliente == cliente && c.ClientePrincipal
                         orderby c.Estado >= Constantes.Clientes.Estados.VISITA_PRESENCIAL descending, c.Contacto
                         select c).FirstOrDefaultAsync());
            if (clienteEncontrado == null)
            {
                return NotFound();
            }

            List<VendedorGrupoProductoDTO> vendedoresGrupoProducto = db.VendedoresClientesGruposProductos.Where(v => v.Empresa == clienteEncontrado.Empresa && v.Cliente == clienteEncontrado.Nº_Cliente && v.Contacto == clienteEncontrado.Contacto)
                .Select(v => new VendedorGrupoProductoDTO
                {
                    vendedor = v.Vendedor,
                    estado = v.Estado,
                    grupoProducto = v.GrupoProducto
                })
                .ToList();

            ClienteDTO clienteDTO = new ClienteDTO
            {
                suPedidoObligatorio = ClienteExigeSuPedido(clienteEncontrado.Empresa, clienteEncontrado.Nº_Cliente), // NestoAPI#723
                albaranValorado = clienteEncontrado.AlbaranValorado,
                cadena = clienteEncontrado.Cadena,
                ccc = clienteEncontrado.CCC,
                cifNif = clienteEncontrado.CIF_NIF,
                cliente = clienteEncontrado.Nº_Cliente.Trim(),
                clientePrincipal = clienteEncontrado.ClientePrincipal,
                codigoPostal = clienteEncontrado.CodPostal,
                comentarioPicking = clienteEncontrado.ComentarioPicking,
                comentarioRuta = clienteEncontrado.ComentarioRuta,
                comentarios = clienteEncontrado.Comentarios,
                contacto = clienteEncontrado.Contacto.Trim(),
                copiasAlbaran = clienteEncontrado.NºCopiasAlbarán,
                copiasFactura = clienteEncontrado.NºCopiasFactura,
                direccion = clienteEncontrado.Dirección,
                empresa = clienteEncontrado.Empresa.Trim(),
                estado = clienteEncontrado.Estado,
                grupo = clienteEncontrado.Grupo,
                iva = clienteEncontrado.IVA,
                mantenerJunto = clienteEncontrado.MantenerJunto,
                noComisiona = clienteEncontrado.NoComisiona,
                nombre = clienteEncontrado.Nombre,
                periodoFacturacion = clienteEncontrado.PeriodoFacturación,
                poblacion = clienteEncontrado.Población,
                provincia = clienteEncontrado.Provincia,
                ruta = RutaQueValeContacto(clienteEncontrado), // NestoAPI#830
                servirJunto = clienteEncontrado.ServirJunto,
                telefono = clienteEncontrado.Teléfono,
                vendedor = clienteEncontrado.Vendedor,
                web = clienteEncontrado.Web,
                empleados = clienteEncontrado.Empleados,
                empleadosFecha = clienteEncontrado.EmpleadosFecha,
                diasEnServir = clienteEncontrado.DiasEnServir?.Trim(),
                pais = clienteEncontrado.Pais?.Trim(),
                VendedoresGrupoProducto = vendedoresGrupoProducto,
                // Nesto#340 (1C.8, slice 4): la ficha comercial de Nesto necesita las personas de
                // contacto (grid + correo de agencia) sin cargar la entidad EF en el cliente.
                PersonasContacto = await _gestorClientes.LeerPersonasContacto(
                    clienteEncontrado.Empresa, clienteEncontrado.Nº_Cliente, clienteEncontrado.Contacto)
            };
            // NestoAPI#623: el origen del cliente (tabla ClientesOrigen); sin origen o sin tabla, null.
            Infraestructure.Clientes.Origenes.OrigenAsignadoCliente origenCliente = await LeerOrigenSeguro(clienteEncontrado.Empresa, clienteEncontrado.Nº_Cliente);
            clienteDTO.Origen = origenCliente?.Origen?.Trim();
            clienteDTO.OrigenDescripcion = origenCliente?.Descripcion;
            // NestoAPI#876: el número que tenía antes del cambio de forma fiscal (sin tabla o sin enlace, null)
            clienteDTO.ClienteAnterior = await LeerClienteAnteriorSeguro(clienteEncontrado.Empresa, clienteEncontrado.Nº_Cliente);
            // NestoAPI#879: lo que pintan la ficha, el selector de clientes y la cabecera del pedido (Dirección + Dirección 2)
            DireccionCompletaCliente.Rellenar(db, clienteDTO);
            NombresEstadoCliente.Rellenar(clienteDTO); // Nesto#656 / NestoApp#303

            return Ok(clienteDTO);
        }

        /// <summary>
        /// NestoAPI#830: la ruta que se propone para el pedido. En la empresa 1, la de la ficha (tal cual, como siempre); fuera de
        /// ella, la que vale (la de la ficha de la empresa 1 si la tiene). Nunca lanza.
        /// </summary>
        internal string RutaQueValeContacto(Cliente ficha)
        {
            if (Infraestructure.PedidosVenta.RutaQueVale.EsEmpresaQueManda(ficha.Empresa))
            {
                return ficha.Ruta;
            }
            try
            {
                string rutaEmpresa1 = Infraestructure.PedidosVenta.RutaQueVale.RutasEmpresa1DelCliente(db, ficha.Nº_Cliente)
                    .TryGetValue(ficha.Contacto?.Trim() ?? string.Empty, out string ruta) ? ruta : null;
                return Infraestructure.PedidosVenta.RutaQueVale.Elegir(ficha.Empresa, ficha.Ruta, rutaEmpresa1);
            }
            catch (Exception)
            {
                return ficha.Ruta;
            }
        }

        /// <summary>NestoAPI#723: (empresa, cliente) → si exige el P.O. (sustituible en los tests).</summary>
        internal Func<string, string, bool> ClienteExigeSuPedido { get; set; } = (empresa, cliente) => new Infraestructure.Clientes.RepositorioSuPedidoObligatorio().ExigeSincronoSeguro(empresa, cliente);
        /// <summary>NestoAPI#723: (empresa, cliente, exige, usuario) → guarda la marca (sustituible en los tests).</summary>
        internal Func<string, string, bool, string, Task> PonerSuPedidoObligatorio { get; set; } = (empresa, cliente, exige, usuario) => new Infraestructure.Clientes.RepositorioSuPedidoObligatorio().Poner(empresa, cliente, exige, usuario);

        public const string MOTIVO_SIN_PERMISO_SUPEDIDO = "Solo Administración, Dirección o Informática pueden cambiar si un cliente exige el P.O.";

        // PUT api/Clientes/1/12345/SuPedidoObligatorio   { "Exige": true }
        /// <summary>NestoAPI#723: marca (o quita) que el cliente exige el P.O. en todos sus pedidos. Vale para todos sus contactos.</summary>
        [HttpPut]
        [Authorize]
        [Route("api/Clientes/{empresa}/{cliente}/SuPedidoObligatorio")]
        public async Task<IHttpActionResult> PutSuPedidoObligatorio(string empresa, string cliente, [FromBody] SuPedidoObligatorioDTO peticion)
        {
            var principal = User as System.Security.Claims.ClaimsPrincipal;
            if (principal == null || !(principal.IsInRoleSinDominio(Constantes.GruposSeguridad.ADMINISTRACION) || principal.IsInRoleSinDominio(Constantes.GruposSeguridad.DIRECCION)
                || principal.IsInRoleSinDominio(Constantes.GruposSeguridad.INFORMATICA)))
            {
                return Content(HttpStatusCode.Forbidden, MOTIVO_SIN_PERMISO_SUPEDIDO);
            }
            if (peticion == null || string.IsNullOrWhiteSpace(cliente))
            {
                return BadRequest("Falta el cliente o si exige el P.O.");
            }
            try
            {
                await PonerSuPedidoObligatorio(empresa, cliente, peticion.Exige, User.Identity?.Name).ConfigureAwait(false);
                return Ok(new SuPedidoObligatorioDTO { Empresa = empresa, Cliente = cliente?.Trim(), Exige = peticion.Exige });
            }
            catch (Infraestructure.Exceptions.NestoBusinessException ex)
            {
                return Content(ex.StatusCode, ex.Message);
            }
        }

        [HttpGet]
        [Route("api/Clientes/GetClienteCrear")]
        // GET: api/Clientes/5
        [ResponseType(typeof(ClienteCrear))]
        public async Task<IHttpActionResult> GetClienteCrear(string empresa, string cliente, string contacto)
        {
            // ELMAH 03/12/26 («No existe el cliente 1/41223/», Nesto 1.10.72.0 al proponer el correo del cobro con tarjeta antes de tener
            // contacto): como GetCCCs, sin contacto es un 400 y un cliente/contacto que no existe un 404 con el motivo (#283). Antes, la
            // NotFoundException salía como 500 y a ELMAH. No se resuelve al contacto principal: esta ficha es la de UN contacto (su
            // dirección, sus personas, su CCC) y la plantilla y la modificación del cliente la guardan como tal.
            if (string.IsNullOrWhiteSpace(empresa) || string.IsNullOrWhiteSpace(cliente) || string.IsNullOrWhiteSpace(contacto))
            {
                return BadRequest("Los parámetros 'empresa', 'cliente' y 'contacto' son obligatorios");
            }
            ClienteCrear respuesta;
            try
            {
                respuesta = await _gestorClientes.ConstruirClienteCrear(empresa, cliente, contacto);
            }
            catch (NotFoundException ex)
            {
                return Content(HttpStatusCode.NotFound, ex.Message);
            }
            // NestoAPI#623: el origen del cliente, para que la modificación lo enseñe (null si no tiene o no se puede leer).
            if (respuesta != null)
            {
                respuesta.Origen = (await LeerOrigenSeguro(empresa, cliente))?.Origen?.Trim();
                respuesta.ClienteAnterior = await LeerClienteAnteriorSeguro(empresa, cliente); // NestoAPI#876
            }

            return Ok(respuesta);
        }


        [HttpGet]
        [Route("api/Clientes/CCCs")]
        // GET: api/Clientes/CCCs?empresa=1&cliente=10&contacto=0
        // Carlos 20/11/24: Endpoint para obtener los CCCs de un cliente/contacto para el SelectorCCC
        // Carlos 26/11/24: Modificado para obtener nombre de entidad desde tabla Entidades
        [ResponseType(typeof(List<CCCDTO>))]
        public async Task<IHttpActionResult> GetCCCs(string empresa, string cliente, string contacto)
        {
            if (string.IsNullOrWhiteSpace(empresa))
            {
                return BadRequest("El parámetro 'empresa' es obligatorio");
            }

            if (string.IsNullOrWhiteSpace(cliente))
            {
                return BadRequest("El parámetro 'cliente' es obligatorio");
            }

            if (string.IsNullOrWhiteSpace(contacto))
            {
                return BadRequest("El parámetro 'contacto' es obligatorio");
            }

            // Obtener CCCs completos para poder componer el IBAN
            var cccsDB = await db.CCCs
                .Where(c => c.Empresa == empresa && c.Cliente == cliente && c.Contacto == contacto)
                .OrderByDescending(c => c.Estado)
                .ThenBy(c => c.Número)
                .ToListAsync();

            // Obtener códigos de entidad únicos
            var codigosEntidad = cccsDB
                .Where(c => !string.IsNullOrWhiteSpace(c.Entidad))
                .Select(c => c.Entidad.Trim())
                .Distinct()
                .ToList();

            // Nesto#486: la cuenta de la ficha del contacto, que es la que acaba en el pedido
            string cccFicha = await db.Clientes
                .Where(c => c.Empresa == empresa && c.Nº_Cliente == cliente && c.Contacto == contacto)
                .Select(c => c.CCC)
                .FirstOrDefaultAsync();

            // Buscar nombres de entidades en la tabla Entidades
            var nombresEntidades = await db.Entidades
                .Where(e => codigosEntidad.Contains(e.Número))
                .ToDictionaryAsync(e => e.Número.Trim(), e => e.Descripción != null ? e.Descripción.Trim() : null);

            // Convertir a DTOs y generar IBAN formateado
            List<CCCDTO> cccs = cccsDB.Select(c =>
            {
                string ibanFormateado = null;
                try
                {
                    // Componer el IBAN a partir de los campos del CCC
                    string ibanCompleto = Models.Clientes.Iban.ComponerIban(c);
                    if (!string.IsNullOrWhiteSpace(ibanCompleto))
                    {
                        var iban = new Models.Clientes.Iban(ibanCompleto);
                        ibanFormateado = iban.Formateado;
                    }
                }
                catch
                {
                    // Si falla la validación del IBAN, dejarlo null
                }

                string codigoEntidad = c.Entidad != null ? c.Entidad.Trim() : null;
                string nombreEntidad = null;
                if (codigoEntidad != null && nombresEntidades.TryGetValue(codigoEntidad, out var nombre))
                {
                    nombreEntidad = nombre;
                }

                CCCDTO dto = new CCCDTO
                {
                    empresa = c.Empresa.Trim(),
                    cliente = c.Cliente.Trim(),
                    contacto = c.Contacto.Trim(),
                    numero = c.Número.Trim(),
                    pais = c.Pais != null ? c.Pais.Trim() : null,
                    entidad = codigoEntidad,
                    oficina = c.Oficina != null ? c.Oficina.Trim() : null,
                    bic = c.BIC != null ? c.BIC.Trim() : null,
                    estado = c.Estado,
                    tipoMandato = c.TipoMandato,
                    fechaMandato = c.FechaMandato,
                    ibanFormateado = ibanFormateado,
                    nombreEntidad = nombreEntidad,
                    dcIban = c.DC_IBAN?.Trim(),
                    dc = c.DC?.Trim(),
                    numeroCuenta = c.Nº_Cuenta?.Trim(),
                    secuencia = c.Secuencia?.Trim()
                };
                MarcarValidezParaRecibo(dto, c, cccFicha);
                return dto;
            }).ToList();

            return Ok(cccs);
        }

        /// <summary>
        /// Nesto#486 / NestoApp#189: marca si la cuenta vale para mandar el recibo al banco, con la
        /// regla de la remesa (SelectorEfectosCobrables.MotivoRetencionIban: no de baja, IBAN
        /// completo y válido), y si es la de la ficha del contacto. Pura para testear sin BD.
        /// </summary>
        internal static void MarcarValidezParaRecibo(CCCDTO dto, CCC ficha, string cccFicha)
        {
            dto.motivoNoValido = SelectorEfectosCobrables.MotivoRetencionIban(ficha, dto.numero);
            dto.validoParaRecibo = dto.motivoNoValido == null;
            dto.esDeLaFicha = !string.IsNullOrWhiteSpace(cccFicha)
                && string.Equals(cccFicha.Trim(), dto.numero?.Trim(), StringComparison.OrdinalIgnoreCase);
        }

        [HttpGet]
        [Route("api/Clientes/EstadosCCC")]
        // GET: api/Clientes/EstadosCCC?empresa=1
        // 1C.8 slice 5: catálogo de estados de CCC para el combo de la ficha de clientes
        [ResponseType(typeof(List<EstadoCCCDTO>))]
        public async Task<IHttpActionResult> GetEstadosCCC(string empresa)
        {
            if (string.IsNullOrWhiteSpace(empresa))
            {
                return BadRequest("El parámetro 'empresa' es obligatorio");
            }

            List<EstadoCCCDTO> estados = await _gestorClientes.LeerEstadosCCC(empresa);
            return Ok(estados);
        }

        [HttpPut]
        [Route("api/Clientes/CCCs")]
        // PUT: api/Clientes/CCCs
        // 1C.8 slice 5: guardado del CRUD de CCCs de la ficha de clientes (upsert). Devuelve
        // los efectos pendientes y pedidos abiertos que apuntan a un CCC distinto del activo,
        // para que el cliente muestre los avisos que antes calculaba con EF.
        // Carlos 17/11/26: con establecerComoCuentaDelCliente = true, cccActivo pasa además a ser la cuenta de la ficha
        // (Clientes.CCC) en el mismo SaveChanges (cccs puede ir vacío); cuenta inexistente o anulada → 400 con el motivo.
        [ResponseType(typeof(GuardarCCCsRespuesta))]
        public async Task<IHttpActionResult> PutCCCs(GuardarCCCsRequest peticion)
        {
            if (!ModelState.IsValid)
            {
                return BadRequest(ModelState);
            }

            string usuario = UsuarioAuditoriaHelper.Resolver(User, null);
            GuardarCCCsRespuesta respuesta;
            try
            {
                respuesta = await _gestorClientes.GuardarCCCs(db, peticion, usuario);
            }
            catch (ArgumentException ex)
            {
                return BadRequest(ex.Message);
            }

            try
            {
                _ = await db.SaveChangesAsync();
            }
            // NestoAPI#473: el trigger del IBAN corta con un texto que dice el CCC, el cliente y el
            // contacto; era un 500 y el usuario reintentaba a ciegas. Ahora es un 400 con el motivo.
            catch (DbUpdateException ex) when (ErroresTriggerSql.MensajeDeValidacion(ex) != null)
            {
                return BadRequest(ErroresTriggerSql.MensajeDeValidacion(ex));
            }
            // Incidente 13/10/26 (Laura Magán): GuardarCCCs ya valida lo que falta en cada cuenta; si
            // aun así EF rechaza algo, que sea un 400 con su motivo y no un 500 sin explicación.
            catch (System.Data.Entity.Validation.DbEntityValidationException ex)
            {
                List<string> motivos = ex.EntityValidationErrors
                    .SelectMany(r => r.ValidationErrors)
                    .Select(e => e.ErrorMessage)
                    .ToList();
                return BadRequest("No se han podido guardar las cuentas: " +
                    (motivos.Any() ? string.Join("; ", motivos) : ex.Message));
            }

            return Ok(respuesta);
        }

        [HttpGet]
        [Route("api/Clientes/ComprobarNifNombre")]
        // GET: api/Clientes/5
        [ResponseType(typeof(RespuestaNifNombreCliente))]
        public async Task<IHttpActionResult> ComprobarNifNombre(string nif, string nombre)
        {
            RespuestaNifNombreCliente respuesta = await _gestorClientes.ComprobarNifNombre(nif, nombre);

            return Ok(respuesta);
        }

        [HttpGet]
        [Route("api/Clientes/ComprobarDatosGenerales")]
        // GET: api/Clientes/5
        [ResponseType(typeof(RespuestaDatosGeneralesClientes))]
        // NestoAPI#306: direccionVerificada=true cuando dirección y CP vienen del combo de Places
        // (ya son consistentes) → se salta el geocoding y solo normaliza para la BD.
        // NestoAPI#821: poblacion/provincia (opcionales) = las que dio Google; si el CP aún no está en la
        // tabla, se devuelven tal cual (se dará de alta al guardar el cliente).
        // NestoAPI#874: numero (opcional) = el que se teclea cuando Google dio la calle sin él (cifras o «S/N»); con
        // direccionVerificada se comprueba con Google (calle + número + CP) y vuelve dentro de DireccionFormateada.
        public async Task<IHttpActionResult> ComprobarDatosGenerales(string direccion, string codigoPostal, string telefono, bool direccionVerificada = false, string pais = null, string poblacion = null, string provincia = null, string numero = null)
        {
            try
            {
                RespuestaDatosGeneralesClientes respuesta = await _gestorClientes.ComprobarDatosGenerales(direccion, codigoPostal, telefono, direccionVerificada, pais, poblacion, provincia, numero);

                return Ok(respuesta);
            }
            catch (ArgumentException ex)
            {
                // Validaciones de datos del gestor ("La dirección no puede estar en blanco",
                // "El código postal X es incorrecto"...): 400 con el motivo, no un 500 que
                // ensucia ELMAH (triage 11/08/26). Los clientes ya parsean el Message del body.
                return BadRequest(ex.Message);
            }
        }

        [HttpGet]
        [Route("api/Clientes/GetClientePorEmail")]
        // GET: api/Clientes/5
        [ResponseType(typeof(ClienteTelefonoLookup))]
        public async Task<IHttpActionResult> GetClientePorEmail(string email)
        {
            ClienteTelefonoLookup respuesta = await _gestorClientes.BuscarClientePorEmail(email);

            return Ok(respuesta);
        }

        [HttpGet]
        [Route("api/Clientes/GetClientePorEmailNif")]
        // GET: api/Clientes/5
        [ResponseType(typeof(Infraestructure.Club.ClienteLoginDTO))]
        public async Task<IHttpActionResult> GetClientePorEmailNif(string email, string nif)
        {
            ClienteDTO respuesta = await _gestorClientes.BuscarClientePorEmailNif(email, nif);

            // NestoAPI#918: aditivo, el nivel del club SIEMPRE presente: null = no se sabe (apagado, antes de la entrada en vigor, sin
            // tablas, error o sin contestar a tiempo, sin cliente), "" = sabido y sin nivel. Nunca hace fallar ni esperar al login.
            Infraestructure.Club.ClienteLoginDTO conClub = Infraestructure.Club.ClienteLoginDTO.Desde(respuesta);
            if (conClub != null && !string.IsNullOrWhiteSpace(conClub.cliente))
            {
                Infraestructure.Club.NivelVigenteClub nivel = await Infraestructure.Club.NivelClubLogin
                    .Leer(ServicioClubLogin, Constantes.Empresas.EMPRESA_POR_DEFECTO, conClub.cliente).ConfigureAwait(false);
                Infraestructure.Club.ReglaNivelClubTienda.Aplicar(conClub, nivel);
            }

            return Ok(conClub);
        }

        private Infraestructure.Club.IServicioClub _servicioClubLogin;

        /// <summary>NestoAPI#918: el nivel del club para el login de la tienda (sustituible en los tests).</summary>
        internal Infraestructure.Club.IServicioClub ServicioClubLogin
        {
            get => _servicioClubLogin ?? (_servicioClubLogin = new Infraestructure.Club.ServicioClub());
            set => _servicioClubLogin = value;
        }

        /// <summary>
        /// NestoAPI#438: copia las personas de contacto y los CCC del contacto principal al
        /// contacto indicado. Es la pregunta que Nesto y NestoApp hacen al crear un contacto
        /// ("¿Desea copiar las personas de contacto y los CCC del contacto principal?"): lo que
        /// antes se pedía a administración por correo y se copiaba a mano. Idempotente: lo que el
        /// destino ya tiene (misma persona, misma cuenta) no se duplica.
        /// </summary>
        [System.Web.Http.Authorize]
        [HttpPost]
        [Route("api/Clientes/CopiarDatosDelPrincipal")]
        [ResponseType(typeof(ResultadoCopiaDatosPrincipal))]
        public async Task<IHttpActionResult> CopiarDatosDelPrincipal([FromBody] CopiaDatosPrincipalRequest peticion)
        {
            if (peticion == null || string.IsNullOrWhiteSpace(peticion.Cliente) || string.IsNullOrWhiteSpace(peticion.Contacto))
            {
                return BadRequest("Hay que indicar el cliente y el contacto de destino");
            }

            string usuario = UsuarioAuditoriaHelper.Resolver(User, null);
            ResultadoCopiaDatosPrincipal resultado = await _gestorClientes
                .CopiarDatosDelPrincipal(peticion.Empresa, peticion.Cliente, peticion.Contacto, usuario);

            return resultado.Error != null ? BadRequest(resultado.Error) : (IHttpActionResult)Ok(resultado);
        }

        // GET: api/Clientes/PorTelefono
        // Nesto#340: clientes activos cuyo teléfono contiene el buscado, para que los pedidos
        // de canales externos (Amazon) no necesiten EF en el cliente de escritorio
        [HttpGet]
        [Route("api/Clientes/PorTelefono")]
        [ResponseType(typeof(List<ClienteDTO>))]
        public async Task<IHttpActionResult> GetClientesPorTelefono(string telefono)
        {
            List<ClienteDTO> respuesta = await _gestorClientes.BuscarClientesPorTelefono(telefono);
            NombresEstadoCliente.Rellenar(respuesta); // Nesto#656 / NestoApp#303

            return Ok(respuesta);
        }

        // GET: api/Clientes/PorNif
        // Nesto#340: clientes principales activos por NIF (exacto y, si no hay, Contains),
        // para que los pedidos de Prestashop no necesiten EF en el cliente de escritorio
        [HttpGet]
        [Route("api/Clientes/PorNif")]
        [ResponseType(typeof(List<ClienteDTO>))]
        public async Task<IHttpActionResult> GetClientesPorNif(string nif)
        {
            List<ClienteDTO> respuesta = await _gestorClientes.BuscarClientesPorNif(nif);

            return Ok(respuesta);
        }

        // GET: api/Clientes/PorDniTiendaOnline?dni=B-01234567
        // NestoAPI#614: el casamiento de CanalesExternos entero (limpia el DNI de la dirección del pedido de PrestaShop: solo
        // letras y cifras, sin ceros a la izquierda; y busca como PorNif). El primero es el cliente; vacía = el genérico de la
        // tienda online. Es el mismo que usa la API para buscar la cuenta de la tienda de un cliente (cupones): Nesto debería
        // llamar a este en vez de limpiar el DNI él y llamar a PorNif.
        [HttpGet]
        [Route("api/Clientes/PorDniTiendaOnline")]
        [ResponseType(typeof(List<ClienteDTO>))]
        public async Task<IHttpActionResult> GetClientesPorDniTiendaOnline(string dni)
        {
            return Ok(await _gestorClientes.BuscarClientesPorDniTiendaOnline(dni).ConfigureAwait(false));
        }

        [HttpGet]
        [Route("api/Clientes/ComprobarDatosBanco")]
        // GET: api/Clientes/5
        [ResponseType(typeof(RespuestaDatosBancoCliente))]
        public IHttpActionResult ComprobarDatosBanco(string formaPago, string plazosPago, string iban)
        {
            RespuestaDatosBancoCliente respuesta = _gestorClientes.ComprobarDatosBanco(formaPago, plazosPago, iban);

            return Ok(respuesta);
        }

        // Nesto#458: [Authorize] auditado — el único llamante es la ventana de ClientesComercial
        // de Nesto, que ya manda el JWT por IClienteApiFactory (NestoApp y TiendasNuevaVision no
        // llaman a este endpoint: comprobado en sus repos el 01/09/26).
        [System.Web.Http.Authorize]
        [HttpPut]
        [Route("api/Clientes/ClienteComercial")]
        // PUT: api/Clientes/5
        [ResponseType(typeof(void))]
        public async Task<IHttpActionResult> PutCliente(ClienteDTO cliente)
        {
            if (!ModelState.IsValid)
            {
                return BadRequest(ModelState);
            }

            Cliente clienteDB = db.Clientes.SingleOrDefault(c => c.Empresa == cliente.empresa && c.Nº_Cliente == cliente.cliente && c.Contacto == cliente.contacto);


            if (clienteDB == null || cliente == null)
            {
                return BadRequest();
            }

            // Nesto#458: la garantía vive aquí, no en el combo de la ventana. Un jefe de ventas
            // solo mueve clientes dentro de su equipo; la oficina sigue como siempre.
            ResultadoPermisoClienteComercial permiso = await ValidadorCambioClienteComercial.EvaluarAsync(
                User, db, clienteDB, cliente, servicioVendedores, new ServicioUsuarioVendedor());
            if (!permiso.Permitido)
            {
                return Content(HttpStatusCode.Forbidden, permiso.Motivo);
            }

            // Nesto#644 (5): copia vieja. Si lo que el PUT cambia ya no vale lo que había al abrir la ficha, 409 sin tocar nada.
            if (cliente.original != null)
            {
                VendedorClienteGrupoProducto filaGrupo = db.VendedoresClientesGruposProductos
                    .Where(v => v.Empresa == clienteDB.Empresa && v.Cliente == clienteDB.Nº_Cliente && v.Contacto == clienteDB.Contacto)
                    .FirstOrDefault();
                ConflictoClienteComercial conflicto = ReglaClienteComercialCambiado.Evaluar(
                    GuardadoClienteComercial.De(clienteDB, filaGrupo), cliente, DateTime.Now);
                if (conflicto != null)
                {
                    return Content<object>(HttpStatusCode.Conflict, new
                    {
                        Message = conflicto.Mensaje,
                        Codigo = ReglaClienteComercialCambiado.CODIGO,
                        details = new
                        {
                            campos = conflicto.Campos,
                            usuario = conflicto.Usuario,
                            fecha = conflicto.Fecha
                        }
                    });
                }
            }

            // NestoAPI#476: anular (pasar a un estado negativo) solo si no hay productos pendientes
            // ni deuda. Todos los motivos de una vez, como las validaciones del pedido.
            if (GuardiaAnulacionCliente.EsAnulacion(cliente.estado, clienteDB.Estado))
            {
                List<string> motivos = await GuardiaAnulacionCliente.MotivosParaNoAnular(db, clienteDB.Empresa, clienteDB.Nº_Cliente);
                if (motivos.Any())
                {
                    return BadRequest(string.Join(" ", motivos));
                }
            }

            // Nesto#429: el país fiscal llega del SelectorPais (códigos de api/Paises). Un valor que no
            // sea ISO-2 se rechaza con motivo en vez de acabar en un error de clave foránea.
            if (!string.IsNullOrWhiteSpace(cliente.pais) && !EsCodigoPaisValido(cliente.pais))
            {
                return BadRequest($"El país fiscal '{cliente.pais}' no es un código ISO de dos letras.");
            }

            // NestoAPI#716: el motivo del cambio de estado es un catálogo cerrado; fuera de él, 400 antes de tocar nada.
            string motivoCambioEstado = MotivoCambioEstadoCliente.MotivoParaNoGuardar(cliente.motivoCambioEstado, cliente.comentarioCambioEstado);
            if (motivoCambioEstado != null)
            {
                return BadRequest(motivoCambioEstado);
            }
            short? estadoAnterior = clienteDB.Estado;
            // Nesto#644 (15): el usuario de auditoría es el del token (el del DTO solo si no hay otro)
            string usuarioAuditoria = UsuarioAuditoriaHelper.Resolver(User, cliente.usuario);

            AplicarCambiosClienteComercial(clienteDB, cliente, usuarioAuditoria);

            // Nesto#644 (15): ya no se marca toda la fila como modificada (db.Entry(...).State = Modified escribía TODAS las
            // columnas con lo leído y pisaba lo que otro cambiara entre medias): la entidad está seguida y EF solo escribe lo cambiado.

            // Carlos 02/03/17: gestionamos el vendedor por grupo de producto
            // Sugerencia 1691: al anular, también las filas de peluquería del contacto a NV (sin crear ninguna)
            GestorComisiones.ActualizarVendedorClienteGrupoProducto(db, clienteDB, cliente, usuarioAuditoria,
                ReglaVendedorContactoAnulado.SeAnula(estadoAnterior, cliente.estado));

            try
            {
                _ = await db.SaveChangesAsync();
            }
            catch (DbUpdateConcurrencyException)
            {
                if (!ClienteExists(cliente.empresa, cliente.cliente, cliente.contacto))
                {
                    return NotFound();
                }
                else
                {
                    throw;
                }
            }
            catch (Exception ex)
            {
                throw new Exception("No se ha podido actualizar el cliente", ex);
            }

            // NestoAPI#716: el trigger acaba de apuntar el cambio en SeguimientoCambiosEstadoCliente; le ponemos el porqué.
            if (clienteDB.Estado.HasValue && clienteDB.Estado != estadoAnterior)
            {
                _ = RegistroMotivoCambioEstado.Anotar(db, clienteDB.Empresa, clienteDB.Nº_Cliente, clienteDB.Contacto, clienteDB.Estado.Value,
                    cliente.motivoCambioEstado, cliente.comentarioCambioEstado, usuarioAuditoria);
            }

            return StatusCode(HttpStatusCode.NoContent);
        }

        /// <summary>
        /// NestoAPI#393: cambios que aplica el PUT de ClienteComercial (Vendedores → Clientes).
        /// El ESTADO se actualiza con independencia del vendedor — antes su asignación vivía
        /// DENTRO del if del cambio de vendedor, y cambiar solo el estado se descartaba EN
        /// SILENCIO (204 + "guardado correctamente" en Nesto, pero sin cambiar nada).
        /// Pura y estática para testear sin BD.
        /// </summary>
        internal static void AplicarCambiosClienteComercial(Cliente clienteDB, ClienteDTO cliente)
        {
            AplicarCambiosClienteComercial(clienteDB, cliente, null);
        }

        /// <param name="usuarioAuditoria">Nesto#644 (15): el del token (<see cref="UsuarioAuditoriaHelper.Resolver"/>); null = el del DTO.</param>
        internal static void AplicarCambiosClienteComercial(Cliente clienteDB, ClienteDTO cliente, string usuarioAuditoria)
        {
            string usuario = UsuarioAuditoriaHelper.ParaAuditoria(string.IsNullOrWhiteSpace(usuarioAuditoria) ? cliente.usuario : usuarioAuditoria);
            short? estadoAnterior = clienteDB.Estado;
            // estado es nullable en el DTO: un llamante que no lo envíe no debe machacarlo
            if (cliente.estado != null && clienteDB.Estado != cliente.estado)
            {
                clienteDB.Estado = cliente.estado;
                clienteDB.Usuario = usuario;
            }

            // Sugerencia 1691: al anular el contacto, el vendedor genérico, mande lo que mande el DTO (también si la ficha no tenía vendedor)
            bool seAnula = ReglaVendedorContactoAnulado.SeAnula(estadoAnterior, cliente.estado);
            string vendedorNuevo = ReglaVendedorContactoAnulado.VendedorQueQueda(estadoAnterior, cliente.estado, cliente.vendedor);
            if ((clienteDB.Vendedor != null || seAnula) && vendedorNuevo != null && clienteDB.Vendedor?.Trim() != vendedorNuevo.Trim())
            {
                clienteDB.Vendedor = vendedorNuevo;
                clienteDB.Usuario = usuario;
            }

            // Nesto#429: país fiscal desde la ficha comercial. Null o vacío = no tocar (el Nesto y la
            // NestoApp que aún no lo mandan no deben dejarlo en blanco).
            if (!string.IsNullOrWhiteSpace(cliente.pais)
                && !string.Equals(clienteDB.Pais?.Trim(), cliente.pais.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                clienteDB.Pais = cliente.pais.Trim().ToUpperInvariant();
                clienteDB.Usuario = usuario;
            }
        }

        /// <summary>Nesto#429: dos letras, como los códigos de la tabla Paises.</summary>
        internal static bool EsCodigoPaisValido(string pais)
        {
            string codigo = pais?.Trim();
            return codigo != null && codigo.Length == 2 && codigo.All(char.IsLetter);
        }

        [HttpPut]
        [Route("api/Clientes/DejarDeVisitar")]
        // PUT: api/Clientes/5
        [ResponseType(typeof(void))]
        public async Task<IHttpActionResult> DejarDeVisitar(ClienteCrear cliente)
        {
            if (!ModelState.IsValid)
            {
                return BadRequest(ModelState);
            }
            // NestoAPI#716: motivo opcional del catálogo; fuera de él, 400 antes de tocar nada.
            string motivoCambioEstado = MotivoCambioEstadoCliente.MotivoParaNoGuardar(cliente.MotivoCambioEstado, cliente.ComentarioCambioEstado);
            if (motivoCambioEstado != null)
            {
                return BadRequest(motivoCambioEstado);
            }

            try
            {
                List<Cliente> clientesDB;
                if (PideOtrosContactos(cliente))
                {
                    // Sugerencia 752: el usuario ha confirmado quitar también otros contactos de la ficha: validación, mismo tratamiento y
                    // todo o nada en el servicio (ClientesController.DejarDeVisitar.cs).
                    clientesDB = await ServicioDejarDeVisitar.DejarDeVisitarConOtros(cliente);
                }
                else
                {
                    clientesDB = await _gestorClientes.DejarDeVisitar(db, cliente);
                    foreach (Cliente clienteDB in clientesDB)
                    {
                        db.Entry(clienteDB).State = System.Data.Entity.EntityState.Modified;
                    }

                    _ = await db.SaveChangesAsync();
                }

                // NestoAPI#716: solo casa con las fichas cuyo estado acaba de cambiar (fila reciente del trigger).
                _ = RegistroMotivoCambioEstado.AnotarVarios(db, clientesDB,
                    cliente.MotivoCambioEstado ?? MotivoCambioEstadoCliente.DEJAR_DE_VISITAR, cliente.ComentarioCambioEstado,
                    UsuarioAuditoriaHelper.Resolver(User, cliente.Usuario));
            }
            // NestoAPI#476: DejarDeVisitar puede acabar en NULO; si el cliente tiene pendientes o
            // deuda, la guardia lo corta y el motivo llega a la pantalla.
            catch (ValidationException ex)
            {
                return BadRequest(ex.Message);
            }
            catch (NotFoundException ex)
            {
                // Issue #283: cliente/contacto inexistente -> 404 con mensaje claro (antes era
                // un 500 'Sequence contains no elements' del SingleAsync).
                return Content(HttpStatusCode.NotFound, ex.Message);
            }
            catch (DbUpdateConcurrencyException)
            {
                if (!ClienteExists(cliente.Empresa, cliente.Cliente, cliente.Contacto))
                {
                    return NotFound();
                }
                else
                {
                    throw;
                }
            }

            return StatusCode(HttpStatusCode.NoContent);
        }

        // PUT: api/Clientes/5
        [ResponseType(typeof(Cliente))]
        public async Task<IHttpActionResult> PutCliente(ClienteCrear clienteCrear)
        {
            IHttpActionResult invalido = NormalizarYValidar(clienteCrear);
            if (invalido != null)
            {
                return invalido;
            }

            // NestoAPI#623: el origen (opcional), antes de tocar nada. Si es el que ya tenía (Nesto lo reenvía tal cual lo leyó
            // de GetClienteCrear), no se valida: un origen que ya no está activo no puede impedir modificar el cliente.
            string errorOrigen = await ValidarOrigenAlModificar(clienteCrear.Empresa, clienteCrear.Cliente, clienteCrear.Origen);
            if (errorOrigen != null)
            {
                return BadRequest(errorOrigen);
            }

            try
            {
                Cliente cliente = await _gestorClientes.ModificarCliente(clienteCrear, db);
                await GuardarOrigenTrasGuardarCliente(cliente.Empresa, cliente.Nº_Cliente, clienteCrear.Origen, esAlta: false);
                return CreatedAtRoute("DefaultApi",
                    new { cliente.Empresa, cliente.Nº_Cliente, cliente.Contacto },
                    cliente);
            }
            catch (NotFoundException)
            {
                return NotFound();
            }
            // NestoAPI#388: el POST ya devolvía el motivo al usuario; el PUT lo convertía en un
            // 500 (y en un error de ELMAH). La guarda del nombre fiscal necesita que el mensaje
            // llegue a la pantalla para que el usuario sepa qué corregir.
            catch (ValidationException ex)
            {
                return BadRequest(ex.Message);
            }
            // NestoAPI#821: «No existe el código postal X. Elija la dirección en el buscador de Google...».
            catch (Infraestructure.Clientes.CodigoPostalNoExisteException ex)
            {
                return BadRequest(ex.Message);
            }
            // NestoAPI#473: "Ya existe un cliente con ese CIF/NIF" lo dice un trigger; que llegue
            // a la pantalla como motivo, no como error del servidor.
            catch (DbUpdateException ex) when (ErroresTriggerSql.MensajeDeValidacion(ex) != null)
            {
                return BadRequest(ErroresTriggerSql.MensajeDeValidacion(ex));
            }
        }


        /// <summary>
        /// NestoAPI#819 (sugerencia 1049, Alfredo 05/11/26): un correo con espacios al final pasaba de 50 caracteres y el
        /// alta devolvía «La solicitud no es válida» sin decir qué campo. Ahora se recortan los textos ANTES de validar
        /// y, si sigue sin pasar, el 400 dice en castellano qué campo y cuál es el límite. Null = todo bien.
        /// Los atributos se vuelven a comprobar sobre el objeto ya recortado (MensajesValidacionCliente), porque el ModelState
        /// del binding se calculó con los espacios; de ese ModelState solo cuentan los datos que no se pudieron leer.
        /// </summary>
        private IHttpActionResult NormalizarYValidar(ClienteCrear clienteCrear)
        {
            if (clienteCrear == null)
            {
                return BadRequest(MensajesValidacionCliente.SIN_DATOS);
            }
            NormalizadorClienteCrear.Normalizar(clienteCrear);
            string mensaje = MensajesValidacionCliente.Desde(clienteCrear) ?? MensajesValidacionCliente.DatosIlegibles(ModelState);
            return mensaje == null ? null : BadRequest(mensaje);
        }


        // POST: api/Clientes
        [ResponseType(typeof(Cliente))]
        public async Task<IHttpActionResult> PostCliente(ClienteCrear clienteCrear)
        {
            IHttpActionResult invalido = NormalizarYValidar(clienteCrear);
            if (invalido != null)
            {
                return invalido;
            }

            // NestoAPI#623: el origen (opcional), antes de dar de alta.
            string errorOrigen = await ValidarOrigen(string.IsNullOrWhiteSpace(clienteCrear.Origen) ? null : clienteCrear.Origen.Trim().ToUpperInvariant());
            if (errorOrigen != null)
            {
                return BadRequest(errorOrigen);
            }
            // NestoAPI#876: con origen CAMBIO-FISCAL, el número de cliente anterior (obligatorio, existe y no es él mismo)
            ValidacionClienteAnterior clienteAnterior = await ValidarClienteAnteriorAlta(clienteCrear);
            if (clienteAnterior.Error != null)
            {
                return BadRequest(clienteAnterior.Error);
            }

            try
            {
                // NestoAPI#716: desde qué aplicación se da de alta (Clientes.AplicacionAlta); si no lo manda, se deduce del token.
                clienteCrear.AplicacionAlta = DatosAltaCliente.DeducirAplicacion(User, clienteCrear.AplicacionAlta);
                Cliente cliente = await _gestorClientes.CrearCliente(clienteCrear, db);
                await GuardarOrigenTrasGuardarCliente(cliente.Empresa, cliente.Nº_Cliente, clienteCrear.Origen, esAlta: true);
                await TrasAltaCambioFiscal(cliente, clienteCrear, clienteAnterior);
                return CreatedAtRoute("DefaultApi",
                    new { cliente.Empresa, cliente.Nº_Cliente, cliente.Contacto },
                    cliente);
            }
            catch (ConflictException)
            {
                return Conflict();
            }
            catch (ValidationException ex)
            {
                return BadRequest(ex.Message);
            }
            // NestoAPI#821: «No existe el código postal X. Elija la dirección en el buscador de Google...».
            catch (Infraestructure.Clientes.CodigoPostalNoExisteException ex)
            {
                return BadRequest(ex.Message);
            }
            catch (DbUpdateException ex) when (ErroresTriggerSql.MensajeDeValidacion(ex) != null)
            {
                return BadRequest(ErroresTriggerSql.MensajeDeValidacion(ex));
            }
        }

        //// POST: api/Clientes
        //[ResponseType(typeof(Cliente))]
        //public async Task<IHttpActionResult> PostCliente(Cliente cliente)
        //{
        //    if (!ModelState.IsValid)
        //    {
        //        return BadRequest(ModelState);
        //    }

        //    db.Clientes.Add(cliente);

        //    try
        //    {
        //        await db.SaveChangesAsync();
        //    }
        //    catch (DbUpdateException)
        //    {
        //        if (ClienteExists(cliente.Empresa, cliente.Nº_Cliente, cliente.Contacto))
        //        {
        //            return Conflict();
        //        }
        //        else
        //        {
        //            throw;
        //        }
        //    }

        //    return CreatedAtRoute("DefaultApi", new { cliente.Empresa, cliente.Nº_Cliente, cliente.Contacto }, cliente);
        //}

        //// DELETE: api/Clientes/5
        //[ResponseType(typeof(Cliente))]
        //public async Task<IHttpActionResult> DeleteCliente(string id)
        //{
        //    Cliente cliente = await db.Clientes.FindAsync(id);
        //    if (cliente == null)
        //    {
        //        return NotFound();
        //    }

        //    db.Clientes.Remove(cliente);
        //    await db.SaveChangesAsync();

        //    return Ok(cliente);
        //}

        [HttpGet]
        [Route("api/Clientes/MandatoPDF")]
        //http://localhost:53364/api/Clientes/MandatoPDF?empresa=1&cliente=1&contacto=1&ccc=1  (NestoAPI#735: siempre QuestPDF; el «&motor=» que manda Nesto se ignora)
        public async Task<HttpResponseMessage> GetMandato(string empresa, string cliente, string contacto, string ccc)
        {
            Mandato mandato = await _gestorClientes.LeerMandato(empresa, cliente, contacto, ccc).ConfigureAwait(true);
            if (!mandato.Iban.EsValido)
            {
                throw new Exception($"El IBAN {mandato.Iban.Formateado} no es válido");
            }
            List<Mandato> mandatos = new List<Mandato> { mandato };

            HttpResponseMessage result = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = _gestorClientes.MandatoEnPDF(mandatos)
            };
            //result.Content.Headers.ContentDisposition =
            //    new ContentDispositionHeaderValue("attachment")
            //    {
            //        FileName = factura.Item2 + ".pdf"
            //    };
            result.Content.Headers.ContentType =
                new MediaTypeHeaderValue("application/pdf");

            return result;
        }


        [HttpGet]
        [Route("api/Clientes/Sync")]
        [ResponseType(typeof(bool))]
        public async Task<IHttpActionResult> GetClientesSync(string vendedor)
        {
            List<Cliente> clientes = await db.Clientes
                .Where(c => c.Empresa == Constantes.Empresas.EMPRESA_POR_DEFECTO && c.Vendedor == vendedor && c.Estado >= Constantes.Clientes.Estados.VISITA_PRESENCIAL)
                .OrderBy(c => c.Nº_Cliente)
                .ThenByDescending(c => c.ClientePrincipal)
                .ThenBy(c => c.Contacto)
                // El publicador lee PersonasContactoClientes, no la «1» (las dos cuelgan de la misma FK duplicada; con el lazy
                // loading apagado, solo el arreglo de relaciones de EF podía rellenarla). Mismo Include que el job (NestoAPI#504).
                .Include(c => c.PersonasContactoClientes)
                .Include(c => c.VendedoresClienteGrupoProductoes)
                .ToListAsync();

            // NestoAPI#498: esta es la carga inicial de las fechas de compras en Odoo. Se calculan
            // para todos los clientes del vendedor con una sola consulta agrupada (por lotes), no
            // tres por cliente.
            Dictionary<string, FechasComprasCliente> fechasCompras =
                await _gestorClientes.LeerFechasCompras(clientes.Select(c => c.Nº_Cliente));

            bool todosOK = true;
            int batchSize = 50; // Tamaño del lote
            int totalClientes = clientes.Count;
            int delayMs = 5000; // Pausa de 5 segundos entre lotes

            // Procesar por lotes de 50
            for (int i = 0; i < totalClientes; i += batchSize)
            {
                List<Cliente> lote = clientes.Skip(i).Take(batchSize).ToList();

                foreach (Cliente cliente in lote)
                {
                    try
                    {
                        await _gestorClientes.PublicarClienteSincronizar(cliente,
                            CalculoFechasComprasCliente.Buscar(fechasCompras, cliente.Nº_Cliente), "Nesto viejo");
                    }
                    catch
                    {
                        todosOK = false;
                    }
                }

                // Esperar antes de procesar el siguiente lote (si no es el último)
                if (i + batchSize < totalClientes)
                {
                    await Task.Delay(delayMs);
                }
            }

            return Ok(todosOK);
        }

        [HttpGet]
        [Route("api/Clientes/Sync")]
        [ResponseType(typeof(bool))]
        public async Task<IHttpActionResult> GetClientesSync()
        {
            // Lo mismo que SincronizacionJobsService.SincronizarClientes (fechas de compras una vez por cliente, NestoAPI#498, y
            // los campos del embudo de Odoo si el cliente tiene un bloque pendiente). Antes incluía PersonasContactoClientes1 y el
            // publicador lee PersonasContactoClientes (NestoAPI#504).
            var pasada = Infraestructure.Clientes.Embudo.PasadaSincronizacionClientes.DeProduccion(db, _gestorClientes);

            bool resultado = await _gestorSincronizacion.ProcesarTabla<Cliente>(
                tabla: "Clientes",
                obtenerEntidades: pasada.ObtenerEntidades,
                publicarEntidad: pasada.Publicar
            );

            return Ok(resultado);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                db.Dispose();
            }
            base.Dispose(disposing);
        }


        private bool ClienteExists(string empresa, string numCliente, string contacto)
        {
            return db.Clientes.Count(e => e.Empresa == empresa && e.Nº_Cliente == numCliente && e.Contacto == contacto) > 0;
        }
    }

    /// <summary>NestoAPI#438: petición de copia de datos del principal. Empresa opcional (por
    /// defecto la 1); Contacto es el DESTINO de la copia.</summary>
    public class CopiaDatosPrincipalRequest
    {
        public string Empresa { get; set; }
        public string Cliente { get; set; }
        public string Contacto { get; set; }
    }
}