using NestoAPI.Infraestructure;
using NestoAPI.Infraestructure.Clientes;
using NestoAPI.Infraestructure.Clientes.Embudo;
using NestoAPI.Infraestructure.Novedades;
using NestoAPI.Infraestructure.PedidosVenta.Retencion;
using NestoAPI.Infraestructure.Seguridad;
using System;
using System.Net;
using System.Security.Principal;
using System.Threading.Tasks;
using System.Web.Http;
using System.Web.Http.Description;

namespace NestoAPI.Controllers
{
    /// <summary>
    /// Retención por NIF incorrecto (Carlos 16/12/26): el estado del NIF de un cliente para avisar al elegirlo (J) y el interruptor que
    /// quita o pone el freno en ejecución, sin publicar (F). Controlador propio para no engordar PedidosVentaController ni ClientesController.
    /// </summary>
    [Authorize]
    [CerradoAClientesTienda]
    public class RetencionNifController : ApiController
    {
        internal Func<ILectorEstadoNifClientes> CrearLector { get; set; } = () => new LectorEstadoNifClientes { SinGuardarIncorrecto = true };
        internal Func<IParametrosEmbudoDiario> CrearParametros { get; set; } = () => new ParametrosEmbudoDiarioEF();
        internal Func<bool> Interruptor { get; set; } = InterruptorRetencionNif.Encendido;
        internal Action<string> EncolarLiberacion { get; set; } = RetencionNifJobsService.EncolarLiberacion;
        internal Func<IPrincipal, bool> PuedeCambiar { get; set; } = ReglasPerfilesNovedades.EsDireccionOInformatica;

        // GET api/Clientes/12345/EstadoNif
        /// <summary>
        /// El estado del NIF del cliente (de su ficha principal) y si sus pedidos se van a retener, con el texto para avisar al elegirlo.
        /// Solo pregunta a la AEAT si el NIF aún no se ha validado (si sale correcto queda guardado; si sale
        /// incorrecto, lo guarda el pedido, que es quien avisa al vendedor). Ligero: para la plantilla y el detalle del pedido.
        /// </summary>
        [HttpGet]
        [Route("api/Clientes/{cliente}/EstadoNif")]
        [ResponseType(typeof(EstadoNifClienteDTO))]
        public async Task<IHttpActionResult> GetEstadoNif(string cliente)
        {
            if (string.IsNullOrWhiteSpace(cliente))
            {
                return BadRequest("Falta el cliente.");
            }
            ResultadoValidacionNif estado = await CrearLector().Leer(cliente, validarSiHaceFalta: true).ConfigureAwait(false);
            return Ok(EstadoNifClienteDTO.Crear(cliente, estado, Interruptor()));
        }

        // GET api/Clientes/RetenerNifIncorrecto
        /// <summary>Si la retención por NIF incorrecto está encendida y si quien pregunta la puede cambiar.</summary>
        [HttpGet]
        [Route("api/Clientes/RetenerNifIncorrecto")]
        [ResponseType(typeof(InterruptorRetencionNifDTO))]
        public IHttpActionResult GetInterruptor()
        {
            return Ok(new InterruptorRetencionNifDTO { Encendido = Interruptor(), PuedeCambiar = PuedeCambiar(User) });
        }

        // PUT api/Clientes/RetenerNifIncorrecto   { "Encendido": false, "Motivo": "..." }
        /// <summary>
        /// Enciende o apaga la retención por NIF incorrecto (fila «(defecto)» de ParametrosUsuario, con rastro en Modificaciones). Solo
        /// Dirección e Informática (403). Al apagarla, los pedidos retenidos por el NIF vuelven a su modo de servicio (por Hangfire, ya).
        /// </summary>
        [HttpPut]
        [Route("api/Clientes/RetenerNifIncorrecto")]
        [ResponseType(typeof(InterruptorRetencionNifDTO))]
        public async Task<IHttpActionResult> PutInterruptor([FromBody] CambiarInterruptorRetencionNifDTO peticion)
        {
            if (!PuedeCambiar(User))
            {
                return Content(HttpStatusCode.Forbidden, new { Message = "Solo Dirección e Informática pueden encender o apagar la retención de pedidos por NIF incorrecto." });
            }
            if (peticion == null)
            {
                return BadRequest("Indique si se enciende o se apaga (Encendido).");
            }
            string usuario = UsuarioAuditoriaHelper.Resolver(User, null);
            await CrearParametros().Escribir(InterruptorRetencionNif.CLAVE,
                peticion.Encendido ? InterruptorRetencionNif.VALOR_ENCENDIDO : InterruptorRetencionNif.VALOR_APAGADO, usuario,
                string.IsNullOrWhiteSpace(peticion.Motivo) ? null : peticion.Motivo.Trim()).ConfigureAwait(false);
            if (!peticion.Encendido)
            {
                EncolarLiberacion(null);
            }
            return Ok(new InterruptorRetencionNifDTO { Encendido = peticion.Encendido, PuedeCambiar = true });
        }
    }

    /// <summary>GET api/Clientes/{cliente}/EstadoNif.</summary>
    public class EstadoNifClienteDTO
    {
        public string Cliente { get; set; }
        public string Nif { get; set; }
        /// <summary>SinValidar, Correcto, Incorrecto, Excluido o Extranjero.</summary>
        public string Estado { get; set; }
        public string ResultadoAeat { get; set; }
        /// <summary>Sus pedidos se guardan pero quedan RETENIDOS (interruptor encendido y NIF incorrecto).</summary>
        public bool RetienePedidos { get; set; }
        public bool RetencionEncendida { get; set; }
        /// <summary>El aviso para el usuario al elegir el cliente; null si no hay nada que decir.</summary>
        public string Texto { get; set; }

        /// <summary>PURA: lo que se contesta.</summary>
        public static EstadoNifClienteDTO Crear(string cliente, ResultadoValidacionNif estado, bool encendido)
        {
            EstadoValidacionNif valor = estado?.Estado ?? EstadoValidacionNif.SinValidar;
            bool retiene = encendido && valor == EstadoValidacionNif.Incorrecto
                && !Models.Constantes.ClientesEspeciales.EsClienteFacturaSimplificada(cliente);
            return new EstadoNifClienteDTO
            {
                Cliente = cliente?.Trim(),
                Nif = estado?.Nif?.Trim(),
                Estado = valor.ToString(),
                ResultadoAeat = estado?.ResultadoAeat,
                RetienePedidos = retiene,
                RetencionEncendida = encendido,
                Texto = ReglaRetencionNif.TextoAlElegirCliente(cliente, estado?.Nif, retiene, valor)
            };
        }
    }

    public class InterruptorRetencionNifDTO
    {
        public bool Encendido { get; set; }
        public bool PuedeCambiar { get; set; }
    }

    public class CambiarInterruptorRetencionNifDTO
    {
        public bool Encendido { get; set; }
        public string Motivo { get; set; }
    }
}
