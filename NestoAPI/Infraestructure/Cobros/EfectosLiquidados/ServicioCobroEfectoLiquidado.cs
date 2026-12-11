using NestoAPI.Infraestructure.Exceptions;
using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.Cobros.EfectosLiquidados
{
    /// <summary>
    /// El núcleo del «Pago de un efecto liquidado» en Cajas (Carlos 11/12/26): la lista de efectos liquidados del cliente (A1) y el
    /// cobro reservado a uno de ellos (A2). Las estrategias (<see cref="IEstrategiaEfectoLiquidado"/>) dicen lo que cambia según cómo se
    /// liquidó el efecto. Ver docs/claude/facturacion-contabilidad.md.
    /// </summary>
    public partial class ServicioCobroEfectoLiquidado
    {
        private readonly IRepositorioEfectosLiquidados repositorio;
        private readonly List<IEstrategiaEfectoLiquidado> estrategias;
        private readonly Func<DateTime> ahora;

        public ServicioCobroEfectoLiquidado(IRepositorioEfectosLiquidados repositorio, IEnumerable<IEstrategiaEfectoLiquidado> estrategias,
            Func<DateTime> ahora = null)
        {
            this.repositorio = repositorio ?? throw new ArgumentNullException(nameof(repositorio));
            this.estrategias = (estrategias ?? SelectorEstrategiaEfectoLiquidado.Crear(ReglasEfectosLiquidados.DIAS_AVISO_POR_DEFECTO, null)).ToList();
            this.ahora = ahora ?? (() => DateTime.Now);
        }

        /// <summary>Con la base de datos de verdad: los días del aviso del parámetro y el calendario de festivos de Algete.</summary>
        public static ServicioCobroEfectoLiquidado Crear(NVEntities db)
        {
            int dias = ReglasEfectosLiquidados.DiasAviso(LeerParametroDefecto(ReglasEfectosLiquidados.PARAMETRO_DIAS_AVISO));
            return new ServicioCobroEfectoLiquidado(new RepositorioEfectosLiquidadosSql(db),
                SelectorEstrategiaEfectoLiquidado.Crear(dias, JobsFestivos.EsFestivoAlgete));
        }

        internal static string LeerParametroDefecto(string clave)
        {
            try
            {
                return new LectorParametrosUsuario().LeerParametroSinDefecto(Constantes.Empresas.EMPRESA_POR_DEFECTO, "(defecto)", clave);
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>503 claro si falta dbo.CobrosReservados.</summary>
        internal async Task ComprobarTabla()
        {
            if (!await repositorio.ExisteTabla().ConfigureAwait(false))
            {
                throw new NestoBusinessException(ReglasEfectosLiquidados.MENSAJE_SIN_TABLA,
                    new ErrorContext { ErrorCode = ReglasEfectosLiquidados.CODIGO_SIN_TABLA })
                { StatusCode = HttpStatusCode.ServiceUnavailable };
            }
        }

        /// <summary>A1: GET api/Cobros/EfectosLiquidados?cliente=&amp;meses=3.</summary>
        public async Task<List<EfectoLiquidadoDTO>> Liquidados(string cliente, int? meses)
        {
            if (string.IsNullOrWhiteSpace(cliente))
            {
                throw new NestoBusinessException("Diga de qué cliente quiere ver los efectos liquidados.");
            }
            await ComprobarTabla().ConfigureAwait(false);
            DateTime desde = ahora().Date.AddMonths(-ReglasEfectosLiquidados.Meses(meses));
            List<EfectoLiquidadoLeido> leidos = await repositorio.LeerLiquidados(cliente.Trim(), desde).ConfigureAwait(false);
            return leidos.Select(e => SelectorEstrategiaEfectoLiquidado.Fila(estrategias, e)).ToList();
        }
    }
}
