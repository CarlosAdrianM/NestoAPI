using NestoAPI.Infraestructure;
using NestoAPI.Infraestructure.Agencias;
using NestoAPI.Infraestructure.Agencias.Perdidos;
using NestoAPI.Infraestructure.Seguridad;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Threading.Tasks;
using System.Web.Http;
using System.Web.Http.Description;

namespace NestoAPI.Controllers
{
    /// <summary>
    /// Envíos que pierde la agencia (Carlos 17/12/26): registrar el envío perdido (reponer con una nota de entrega ya facturada y el coste al
    /// gasto de la agencia; las agencias no pagan, así que no se reclama) y apuntar que ha aparecido. Todo en <see cref="ServicioEnviosPerdidos"/>;
    /// aquí solo los permisos y las respuestas ({ Message, Codigo }). Cerrado a los clientes de la tienda; leer, cualquier empleado; escribir,
    /// Administración, Almacén, Dirección e Informática (403). El COSTE solo lo ven Dirección, Informática y Compras (VeCoste): a los demás, null.
    /// </summary>
    public partial class EnviosAgenciasController
    {
        private ServicioEnviosPerdidos servicioPerdidos;

        /// <summary>Envíos perdidos (perezoso e inyectable para los tests).</summary>
        internal ServicioEnviosPerdidos ServicioPerdidos
        {
            get => servicioPerdidos ?? (servicioPerdidos = new ServicioEnviosPerdidos(new DatosEnviosPerdidosSql(db), new EscrituraEnviosPerdidosSql(db),
                new AvisosEnviosPerdidos(db))
            {
                AnularReenvioPendiente = async (origen, nuevo, usuario, observaciones) =>
                    await new RepositorioReenviosEnvio(db).AnularReenvioPorCambioAsync(origen, nuevo, DecisionesReenvio.SIN_DECIDIR, usuario, observaciones)
                        .ConfigureAwait(false) == ResultadoAnulacionReenvio.Anulado
            });
            set => servicioPerdidos = value;
        }

        private IRepositorioEnviosPerdidos repositorioPerdidos;

        /// <summary>Para quitar los perdidos de Retrasados, Incidentados y Devueltos (inyectable para los tests).</summary>
        internal IRepositorioEnviosPerdidos RepositorioPerdidos
        {
            get => repositorioPerdidos ?? (repositorioPerdidos = new RepositorioEnviosPerdidos(db));
            set => repositorioPerdidos = value;
        }

        private IHttpActionResult SinPermisoPerdidos()
            => Content(HttpStatusCode.Forbidden, new { Message = ServicioEnviosPerdidos.MENSAJE_SIN_PERMISO, Codigo = (string)null });

        /// <summary>
        /// Lo que hace falta para decidir: si se puede (y por qué no), las líneas que salieron con su coste y disponible, el máximo legal,
        /// las facturas, los recibos que se retendrían, la cuenta de gasto, los avisos y, si ya está registrado, su fila. 404 si no existe.
        /// </summary>
        [HttpGet]
        [Route("api/EnviosAgencias/{id:int}/Perdido")]
        [ResponseType(typeof(EnvioPerdidoPreparacionDTO))]
        public async Task<IHttpActionResult> GetEnvioPerdido(int id)
        {
            if (ValidadorAccesoCliente.EsClienteTienda(User))
            {
                return SoloInterno();
            }
            ResultadoCircuito<EnvioPerdidoPreparacionDTO> resultado = await ServicioPerdidos.PrepararAsync(id);
            if (resultado.Contenido != null)
            {
                resultado.Contenido.PuedeGestionar = ServicioEnviosPerdidos.PuedeGestionar(User);
                ReglasEnvioPerdido.Ocultar(resultado.Contenido, ReglasEnvioPerdido.VeCoste(User));
            }
            return RespuestaCircuito(resultado);
        }

        /// <summary>
        /// Da el envío por perdido. «Reponer»: nota de entrega con las líneas (todas o las de <c>Lineas</c>), coste al gasto de la agencia y,
        /// con <c>RetenerRecibo</c> (por defecto), sus recibos retenidos hasta que llegue. <c>Ensayo</c> (por defecto true) solo dice lo que haría.
        /// «Abonar»: 409 ABONAR_PENDIENTE. 400 PETICION_INVALIDA / LINEAS_INVALIDAS; 403; 404; 409 con el código del motivo (YA_REGISTRADO,
        /// REPARTO_PROPIO, ESTADO_ENVIO, CON_REEMBOLSO, SIN_LINEAS, SIN_CUENTA…); 503 SIN_SCRIPT (sin ensayo).
        /// </summary>
        [HttpPost]
        [Route("api/EnviosAgencias/{id:int}/Perdido")]
        [ResponseType(typeof(EnvioPerdidoResultadoDTO))]
        public async Task<IHttpActionResult> PostEnvioPerdido(int id, EnvioPerdidoPeticionDTO peticion)
        {
            if (ValidadorAccesoCliente.EsClienteTienda(User))
            {
                return SoloInterno();
            }
            if (!ServicioEnviosPerdidos.PuedeGestionar(User))
            {
                return SinPermisoPerdidos();
            }
            return RespuestaResultadoPerdido(await ServicioPerdidos.RegistrarAsync(id, peticion, UsuarioAuditoriaHelper.Resolver(User, "NestoAPI")));
        }

        /// <summary>Los envíos perdidos: con <paramref name="soloAbiertos"/> (por defecto), aquellos cuya reposición aún no se ha entregado; sin él, el último año. Sin el script, vacía.</summary>
        [HttpGet]
        [Route("api/EnviosAgencias/Perdidos")]
        [ResponseType(typeof(List<EnvioPerdidoDTO>))]
        public async Task<IHttpActionResult> GetEnviosPerdidos(bool soloAbiertos = true)
        {
            if (ValidadorAccesoCliente.EsClienteTienda(User))
            {
                return SoloInterno();
            }
            bool veCoste = ReglasEnvioPerdido.VeCoste(User);
            return Ok((await ServicioPerdidos.ListarAsync(soloAbiertos)).Select(f => ReglasEnvioPerdido.Ocultar(f, veCoste)).ToList());
        }

        /// <summary>
        /// Lo que se pierde por agencia y producto entre <paramref name="desde"/> y <paramref name="hasta"/> (fecha del ENVÍO perdido; por
        /// defecto, el último año), de una <paramref name="agencia"/> o de todas. Sin los que aparecieron antes de reponer. Coste solo para
        /// Dirección, Informática y Compras. 400 si las fechas están al revés.
        /// </summary>
        [HttpGet]
        [Route("api/EnviosAgencias/Perdidos/Productos")]
        [ResponseType(typeof(List<EnvioPerdidoProductoDTO>))]
        public async Task<IHttpActionResult> GetEnviosPerdidosProductos(System.DateTime? desde = null, System.DateTime? hasta = null, int? agencia = null)
        {
            if (ValidadorAccesoCliente.EsClienteTienda(User))
            {
                return SoloInterno();
            }
            System.DateTime fin = (hasta ?? System.DateTime.Today).Date;
            System.DateTime inicio = (desde ?? fin.AddYears(-1)).Date;
            if (inicio > fin)
            {
                return Content(HttpStatusCode.BadRequest, new { Message = "La fecha «desde» no puede ser posterior a «hasta».", Codigo = CodigosEnvioPerdido.PETICION_INVALIDA });
            }
            return Ok(ReglasEnvioPerdido.Ocultar(await ServicioPerdidos.ProductosAsync(inicio, fin, agencia), ReglasEnvioPerdido.VeCoste(User)));
        }

        /// <summary>
        /// Ha aparecido: «AntesDeReponer» (borra la nota sin picking, deshace el coste y devuelve los recibos; la fila queda Anulada),
        /// «Entregado» (se apunta y se avisa: el cliente tiene dos) o «HaVuelto» (la caja entera vuelve: entra el stock por el diario de productos _PerdAgen y se deshace el coste; 400 si no son todas las líneas, 503 sin el diario). <c>Ensayo</c> por defecto.
        /// </summary>
        [HttpPost]
        [Route("api/EnviosAgencias/{id:int}/Perdido/Aparecido")]
        [ResponseType(typeof(EnvioPerdidoResultadoDTO))]
        public async Task<IHttpActionResult> PostEnvioPerdidoAparecido(int id, EnvioPerdidoAparecidoDTO peticion)
        {
            if (ValidadorAccesoCliente.EsClienteTienda(User))
            {
                return SoloInterno();
            }
            if (!ServicioEnviosPerdidos.PuedeGestionar(User))
            {
                return SinPermisoPerdidos();
            }
            return RespuestaResultadoPerdido(await ServicioPerdidos.AparecidoAsync(id, peticion, UsuarioAuditoriaHelper.Resolver(User, "NestoAPI")));
        }

        private IHttpActionResult RespuestaResultadoPerdido(ResultadoCircuito<EnvioPerdidoResultadoDTO> resultado)
        {
            if (resultado?.Contenido != null)
            {
                ReglasEnvioPerdido.Ocultar(resultado.Contenido, ReglasEnvioPerdido.VeCoste(User));
            }
            return RespuestaCircuito(resultado);
        }

        /// <summary>
        /// Envíos perdidos: de una lista ya leída, quita los dados por perdidos (o, con <paramref name="incluir"/>, los marca). Una consulta a la
        /// tabla de perdidos para toda la lista; sin la tabla, la lista tal cual.
        /// </summary>
        internal async Task<List<T>> FiltrarPerdidos<T>(List<T> lista, System.Func<T, int> numero, System.Action<T> marcar, bool incluir)
        {
            if (lista == null || lista.Count == 0)
            {
                return lista;
            }
            HashSet<int> perdidos;
            try
            {
                perdidos = await RepositorioPerdidos.PerdidosDeAsync(lista.Select(numero));
            }
            catch (System.Exception ex)
            {
                ElmahHelper.Log(new System.Exception($"[Envío perdido] No se ha podido mirar qué envíos están perdidos: {ex.Message}", ex));
                return lista;
            }
            if (perdidos == null || perdidos.Count == 0)
            {
                return lista;
            }
            if (!incluir)
            {
                return lista.Where(e => !perdidos.Contains(numero(e))).ToList();
            }
            foreach (T e in lista.Where(e => perdidos.Contains(numero(e))))
            {
                marcar(e);
            }
            return lista;
        }
    }
}
