using NestoAPI.Models;
using NestoAPI.Models.Clientes;
using System.Collections.Generic;
using System.Data.Entity;
using System.Net.Http;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure
{
    public interface IGestorClientes
    {
        Task<RespuestaNifNombreCliente> ComprobarNifNombre(string nif, string nombre);
        // pais (Nesto#436): ISO-2 del país de la DIRECCIÓN; para país != ES no se valida contra la
        // tabla española de CPs ni se pasa por el geocoding de España.
        Task<RespuestaDatosGeneralesClientes> ComprobarDatosGenerales(string direccion, string codigoPostal, string telefono, bool direccionVerificada = false, string pais = null, string poblacion = null, string provincia = null, string numero = null);
        RespuestaDatosBancoCliente ComprobarDatosBanco(string formaPago, string plazosPago, string iban);
        Task<ClienteCrear> ConstruirClienteCrear(string empresa, string cliente, string contacto);
        Task<List<PersonaContactoDTO>> LeerPersonasContacto(string empresa, string cliente, string contacto);
        Task<List<EstadoCCCDTO>> LeerEstadosCCC(string empresa);
        Task<GuardarCCCsRespuesta> GuardarCCCs(NVEntities db, GuardarCCCsRequest peticion, string usuario);
        Task<Cliente> PrepararClienteCrear(ClienteCrear clienteCrear, NVEntities db);
        Task<Cliente> PrepararClienteModificar(ClienteCrear clienteModificar, NVEntities db);
        Task<List<Cliente>> DejarDeVisitar(NVEntities db, ClienteCrear cliente);
        /// <summary>
        /// Sugerencia 752: igual, pero el texto del seguimiento («solo estética», «pasar a nulo»…) se lee del contacto
        /// <paramref name="contactoSeguimiento"/> (el del rapport) y no del propio contacto: al quitar otros contactos de la ficha, el
        /// vendedor lo ha escrito en el rapport de uno solo.
        /// </summary>
        Task<List<Cliente>> DejarDeVisitar(NVEntities db, ClienteCrear cliente, string contactoSeguimiento);
        Task<List<ClienteProbabilidadVenta>> BuscarClientesPorProbabilidadVenta(string vendedor, int numeroClientes, string tipoInteraccion, string subgrupo = "");
        Task<Cliente> ModificarCliente(ClienteCrear clienteCrear, NVEntities db);
        Task<Cliente> CrearCliente(ClienteCrear clienteCrear, NVEntities db);
        Task<Mandato> LeerMandato(string empresa, string cliente, string contacto, string ccc);
        ByteArrayContent MandatoEnPDF(List<Mandato> mandatos);
        Task<ClienteTelefonoLookup> BuscarClientePorEmail(string email);
        Task<ClienteDTO> BuscarClientePorEmailNif(string email, string nif);
        Task<ResultadoCopiaDatosPrincipal> CopiarDatosDelPrincipal(string empresa, string cliente, string contactoDestino, string usuario);
        Task<List<ClienteDTO>> BuscarClientesPorTelefono(string telefono);
        Task<List<ClienteDTO>> BuscarClientesPorNif(string nif);
        /// <summary>NestoAPI#614: el casamiento de CanalesExternos entero (DNI de la dirección de la tienda → limpiar → PorNif).</summary>
        Task<List<ClienteDTO>> BuscarClientesPorDniTiendaOnline(string dni);
        Task PublicarClienteSincronizar(Cliente cliente, string source = "Nesto", string usuario = null);
        Task PublicarClienteSincronizar(Cliente cliente, Sincronizacion.FechasComprasCliente fechasCompras, string source = "Nesto", string usuario = null);
        /// <summary>Lo mismo, con campos opcionales añadidos al mensaje antes de publicarlo (NestoAPI#623, embudo de Odoo).</summary>
        Task PublicarClienteSincronizar(Cliente cliente, Sincronizacion.FechasComprasCliente fechasCompras, string source, string usuario,
            System.Action<Models.Sincronizacion.ClienteSyncMessage> completar);
        Task<Dictionary<string, Sincronizacion.FechasComprasCliente>> LeerFechasCompras(IEnumerable<string> clientes);
        /// <summary>NestoAPI#623 corte 4: publica a Odoo el cliente con su origen y el consentimiento del lead.</summary>
        Task PublicarClienteConOrigenSincronizar(string empresa, string cliente, string origen, System.DateTime fechaOrigen, bool aceptaComunicaciones, string usuario);
    }
}
