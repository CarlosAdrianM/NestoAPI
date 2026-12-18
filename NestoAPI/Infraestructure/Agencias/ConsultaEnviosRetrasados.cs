using NestoAPI.Models;
using NestoAPI.Models.Agencias;
using System;
using System.Collections.Generic;
using System.Data.Entity;
using System.Linq;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.Agencias
{
    /// <summary>
    /// NestoAPI#173 / sugerencia 1329: LA consulta de los envíos retrasados (tramitados con la agencia, sin entregar, incidentar ni devolver,
    /// entre <c>diasUmbral</c> y <c>diasMaximo</c> días naturales desde la salida y solo de agencias con seguimiento automático). Un único punto:
    /// la usan <c>GET api/EnviosAgencias/Retrasados</c> y los avisos de retraso al cliente (18/12/26). Los perdidos los quita quien llama (con
    /// su lectura de <see cref="Perdidos.IRepositorioEnviosPerdidos.PerdidosDeAsync"/>).
    /// </summary>
    public static class ConsultaEnviosRetrasados
    {
        public static async Task<List<EnvioRetrasadoDTO>> LeerAsync(NVEntities db, ICollection<int> agenciasConSeguimiento, DateTime hoy,
            int diasUmbral, int diasMaximo, int? agencia = null, string vendedor = null)
        {
            DateTime salidaMasReciente = hoy.Date.AddDays(-diasUmbral);
            DateTime salidaMasAntigua = hoy.Date.AddDays(-diasMaximo);
            List<int> conSeguimiento = (agenciasConSeguimiento ?? new List<int>()).ToList();

            IQueryable<EnviosAgencia> query = db.EnviosAgencias
                .Where(e => e.Estado == Constantes.Agencias.ESTADO_TRAMITADO
                            && e.Fecha <= salidaMasReciente
                            && e.Fecha >= salidaMasAntigua
                            && conSeguimiento.Contains(e.Agencia));
            if (agencia.HasValue)
            {
                query = query.Where(e => e.Agencia == agencia.Value);
            }
            if (!string.IsNullOrWhiteSpace(vendedor))
            {
                query = query.Where(e => e.Vendedor == vendedor);
            }

            List<EnvioRetrasadoDTO> envios = await query
                .OrderBy(e => e.Fecha)
                .Select(e => new EnvioRetrasadoDTO
                {
                    Numero = e.Numero,
                    Empresa = e.Empresa,
                    Pedido = e.Pedido,
                    Cliente = e.Cliente,
                    Contacto = e.Contacto,
                    Nombre = e.Nombre,
                    Agencia = e.Agencia,
                    NombreAgencia = e.AgenciasTransporte != null ? e.AgenciasTransporte.Nombre.Trim() : null,
                    CodigoBarras = e.CodigoBarras,
                    Fecha = e.Fecha,
                    DetalleEstado = e.DetalleEstado,
                    Poblacion = e.Poblacion,
                    CodPostal = e.CodPostal,
                    Telefono = e.Telefono,
                    Movil = e.Movil,
                    Email = e.Email,
                    Observaciones = e.Observaciones,
                    Vendedor = e.Vendedor,
                    Pais = e.Pais
                })
                .ToListAsync().ConfigureAwait(false);

            // Los días se calculan aquí y no en la consulta: DbFunctions.DiffDays traduce a SQL,
            // pero deja el DTO atado al proveedor de EF y no se puede probar sin base de datos.
            foreach (EnvioRetrasadoDTO envio in envios)
            {
                envio.DiasTranscurridos = DiasDesde(envio.Fecha, hoy);
            }
            return envios;
        }

        /// <summary>Días naturales transcurridos desde la salida.</summary>
        public static int DiasDesde(DateTime? fecha, DateTime hoy)
        {
            return fecha.HasValue ? (int)(hoy.Date - fecha.Value.Date).TotalDays : 0;
        }
    }
}
