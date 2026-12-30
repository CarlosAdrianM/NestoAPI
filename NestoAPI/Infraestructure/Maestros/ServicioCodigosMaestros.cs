using System;
using System.Collections.Generic;
using System.Runtime.Caching;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.Maestros
{
    public interface IServicioCodigosMaestros
    {
        /// <summary>La petición ya validada con <see cref="ReglaCodigosMaestros.MotivoPeticionNoValida"/>.</summary>
        Task<CodigosMaestrosDTO> Leer(string empresa, string campos);
    }

    /// <summary>Nesto#669: junta los campos pedidos, cada uno con su caché de 10 minutos por empresa y campo.</summary>
    public class ServicioCodigosMaestros : IServicioCodigosMaestros
    {
        internal static readonly TimeSpan DURACION_CACHE = TimeSpan.FromMinutes(10);

        private readonly ILectorCodigosMaestros lector;
        private readonly ObjectCache cache;

        public ServicioCodigosMaestros() : this(new LectorCodigosMaestrosSql(), MemoryCache.Default)
        {
        }

        internal ServicioCodigosMaestros(ILectorCodigosMaestros lector, ObjectCache cache)
        {
            this.lector = lector;
            this.cache = cache;
        }

        public async Task<CodigosMaestrosDTO> Leer(string empresa, string campos)
        {
            string codigoEmpresa = empresa?.Trim();
            ReglaCodigosMaestros.Separar(campos, out List<string> conocidos, out List<string> noConocidos);
            var respuesta = new CodigosMaestrosDTO { Empresa = codigoEmpresa, NoConocidos = noConocidos };
            foreach (string campo in conocidos)
            {
                string clave = $"CodigosMaestros|{codigoEmpresa}|{campo}";
                if (!(cache.Get(clave) is List<CodigoMaestroDTO> codigos))
                {
                    codigos = ReglaCodigosMaestros.Preparar(await lector.Leer(codigoEmpresa, campo).ConfigureAwait(false));
                    cache.Set(clave, codigos, DateTimeOffset.Now.Add(DURACION_CACHE));
                }
                respuesta.Campos.Add(new CampoMaestroDTO { Campo = campo, Codigos = codigos });
            }
            return respuesta;
        }
    }
}
