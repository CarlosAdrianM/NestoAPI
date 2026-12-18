using NestoAPI.Infraestructure.Agencias.Perdidos;
using NestoAPI.Models;
using NestoAPI.Models.Agencias;
using System;
using System.Collections.Generic;
using System.Data.Entity;
using System.Linq;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.Agencias.AvisosRetraso
{
    /// <summary>Lo que los avisos de retraso leen (solo lectura).</summary>
    public interface IDatosAvisosRetraso
    {
        /// <summary>LA lista de Retrasados (<see cref="ConsultaEnviosRetrasados"/>), con los perdidos marcados (Perdido = true).</summary>
        Task<List<EnvioRetrasadoDTO>> LeerRetrasadosAsync(DateTime hoy);
        /// <summary>Correo de cada vendedor (empresa por defecto). Una consulta.</summary>
        Task<Dictionary<string, string>> CorreosVendedoresAsync(IEnumerable<string> vendedores);
        /// <summary>Nombre e identificador de cada agencia (para el enlace de seguimiento). Una consulta.</summary>
        Task<Dictionary<int, AgenciaAvisoRetraso>> AgenciasAsync();
    }

    public class DatosAvisosRetrasoSql : IDatosAvisosRetraso
    {
        /// <summary>
        /// Días naturales de la ventana que se lee: desde 3 (no hay 3 laborables en menos) hasta 21 (el umbral más largo, 5 en las islas,
        /// más los 2 de recuperar, con fines de semana y festivos de por medio, cabe de sobra). Lo de fuera nunca se avisa.
        /// </summary>
        public const int DIAS_MINIMO = ReglaAvisoRetrasoEnvio.DIAS_UMBRAL;
        public const int DIAS_MAXIMO = 21;

        private readonly NVEntities db;
        private readonly IRepositorioEnviosPerdidos perdidos;

        public DatosAvisosRetrasoSql(NVEntities db)
        {
            this.db = db ?? throw new ArgumentNullException(nameof(db));
            perdidos = new RepositorioEnviosPerdidos(db);
        }

        public async Task<List<EnvioRetrasadoDTO>> LeerRetrasadosAsync(DateTime hoy)
        {
            ISet<int> conSeguimiento = ReglaSeguimientoAutomaticoAgencia.AgenciasConSeguimientoAutomatico(
                new FabricaAgenciasRemotas(db).AgenciasConSeguimiento, ReglaSeguimientoAutomaticoAgencia.AgenciasConEstadosPropios);
            List<EnvioRetrasadoDTO> envios = await ConsultaEnviosRetrasados.LeerAsync(db, conSeguimiento.ToList(), hoy, DIAS_MINIMO, DIAS_MAXIMO)
                .ConfigureAwait(false);
            if (envios.Count > 0)
            {
                HashSet<int> perdidosDe = await perdidos.PerdidosDeAsync(envios.Select(e => e.Numero)).ConfigureAwait(false);
                foreach (EnvioRetrasadoDTO envio in envios.Where(e => perdidosDe.Contains(e.Numero)))
                {
                    envio.Perdido = true;
                }
            }
            return envios;
        }

        public async Task<Dictionary<string, string>> CorreosVendedoresAsync(IEnumerable<string> vendedores)
        {
            List<string> codigos = (vendedores ?? Enumerable.Empty<string>()).Where(v => !string.IsNullOrWhiteSpace(v))
                .Select(v => v.Trim()).Distinct().ToList();
            if (codigos.Count == 0)
            {
                return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            }
            var filas = await db.Vendedores
                .Where(v => v.Empresa == Constantes.Empresas.EMPRESA_POR_DEFECTO && codigos.Contains(v.Número))
                .Select(v => new { v.Número, v.Mail })
                .ToListAsync().ConfigureAwait(false);
            var correos = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var f in filas.Where(f => !string.IsNullOrWhiteSpace(f.Mail)))
            {
                correos[f.Número.Trim()] = f.Mail.Trim();
            }
            return correos;
        }

        public async Task<Dictionary<int, AgenciaAvisoRetraso>> AgenciasAsync()
        {
            List<AgenciaAvisoRetraso> agencias = await db.AgenciasTransportes
                .Select(a => new AgenciaAvisoRetraso { Numero = a.Numero, Nombre = a.Nombre, Identificador = a.Identificador })
                .ToListAsync().ConfigureAwait(false);
            var porNumero = new Dictionary<int, AgenciaAvisoRetraso>();
            foreach (AgenciaAvisoRetraso a in agencias)
            {
                porNumero[a.Numero] = a;
            }
            return porNumero;
        }
    }
}
