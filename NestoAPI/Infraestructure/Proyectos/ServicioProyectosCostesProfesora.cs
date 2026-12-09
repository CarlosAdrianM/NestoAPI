using NestoAPI.Models.Proyectos;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.Proyectos
{
    /// <summary>
    /// NestoAPI#901 corte 2c (Carlos 09/12/26): imputar a un curso el coste de su profesora en nómina. Sin contabilizar nada: reparte
    /// partes de tres apuntes de nóminas ya contabilizados (sueldo, prorrata y SS) y lo registra en dbo.ProyectosCostesProfesora, todo
    /// en UNA transacción del repositorio.
    /// </summary>
    public partial class ServicioProyectos
    {
        public const string MENSAJE_SIN_TABLA_COSTES_PROFESORA = "Todavía no existe el coste de la profesora de los proyectos: hay que lanzar Scripts/Issue901d_ProyectosCostesProfesora.sql.";

        private static ErrorProyecto SinTablaCostesProfesora() =>
            new ErrorProyecto { Tipo = TipoErrorProyecto.SinTabla, Codigo = "SIN_TABLA", Mensaje = MENSAJE_SIN_TABLA_COSTES_PROFESORA };

        // GET api/Proyectos/{id}/CostesProfesora
        public async Task<ResultadoProyectos<CostesProfesoraProyectoDTO>> CostesProfesora(int id)
        {
            if (!await repositorio.CostesProfesoraExisten().ConfigureAwait(false))
            {
                return ResultadoProyectos<CostesProfesoraProyectoDTO>.Mal(SinTablaCostesProfesora());
            }
            FilaProyecto proyecto = await repositorio.LeerProyecto(id).ConfigureAwait(false);
            if (proyecto == null)
            {
                return ResultadoProyectos<CostesProfesoraProyectoDTO>.Mal(ErrorProyecto.NoExiste($"No existe el proyecto {id}."));
            }
            var ids = new List<int> { id };
            List<FilaCosteProfesora> costes = await repositorio.LeerCostesProfesora(ids).ConfigureAwait(false);
            List<FilaEjecucion> ejecuciones = await repositorio.LeerEjecuciones(ids).ConfigureAwait(false);
            return ResultadoProyectos<CostesProfesoraProyectoDTO>.Bien(ReglaCosteProfesora.Resumen(proyecto, costes, ejecuciones));
        }

        // POST api/Proyectos/CostesProfesora   y   POST api/Proyectos/{id}/CostesProfesora
        public async Task<ResultadoProyectos<ResultadoCosteProfesoraDTO>> ImputarCosteProfesora(PeticionCosteProfesoraDTO peticion, string usuario, int? proyectoDeLaRuta = null)
        {
            if (peticion == null)
            {
                return ResultadoProyectos<ResultadoCosteProfesoraDTO>.Mal(ErrorProyecto.Invalido("Faltan el mes, las cifras de la nómina y el curso."));
            }
            List<ProyectoCostePedido> pedidos = (peticion.Proyectos ?? new List<ProyectoCosteProfesoraPedidoDTO>()).Where(p => p != null)
                .Select(p => new ProyectoCostePedido { ProyectoId = p.ProyectoId, HorasCurso = p.HorasCurso }).ToList();
            if (proyectoDeLaRuta.HasValue)
            {
                if (pedidos.Count == 0)
                {
                    pedidos.Add(new ProyectoCostePedido { ProyectoId = proyectoDeLaRuta.Value });
                }
                else if (pedidos.All(p => p.ProyectoId != proyectoDeLaRuta.Value))
                {
                    return ResultadoProyectos<ResultadoCosteProfesoraDTO>.Mal(ErrorProyecto.Invalido(
                        $"El proyecto {proyectoDeLaRuta.Value} de la dirección no está en la lista de cursos de la petición."));
                }
            }
            if (!peticion.Mes.HasValue)
            {
                return ResultadoProyectos<ResultadoCosteProfesoraDTO>.Mal(ErrorProyecto.Invalido("Falta el mes de la nómina."));
            }
            if (!await repositorio.CostesProfesoraExisten().ConfigureAwait(false))
            {
                return ResultadoProyectos<ResultadoCosteProfesoraDTO>.Mal(SinTablaCostesProfesora());
            }
            var pedida = new PeticionCosteProfesora
            {
                Empresa = Empresa(peticion.Empresa),
                Mes = peticion.Mes,
                Profesora = peticion.Profesora,
                DelegacionProfesora = peticion.DelegacionProfesora,
                CosteCargoEmpresa = peticion.CosteCargoEmpresa,
                CosteSSEmpresa = peticion.CosteSSEmpresa,
                Prorrata = peticion.Prorrata,
                HorasTrabajadas = peticion.HorasTrabajadas,
                Proyectos = pedidos,
                NumeroOrdenSueldo = peticion.NumeroOrdenSueldo,
                NumeroOrdenProrrata = peticion.NumeroOrdenProrrata,
                NumeroOrdenSS = peticion.NumeroOrdenSS,
                Sustituir = peticion.Sustituir == true,
                Confirmar = peticion.Confirmar == true
            };
            DateTime momento = ahora();
            DateTime mes = ReglaCosteProfesora.PrimerDiaMes(peticion.Mes.Value);
            List<int> ids = pedidos.Select(p => p.ProyectoId).Distinct().ToList();
            List<int> ordenes = pedida.OrdenesAMano();

            if (peticion.Ensayo != false)
            {
                ContextoCosteProfesora contexto = await repositorio.LeerContextoCosteProfesora(pedida.Empresa, mes, ids, ordenes).ConfigureAwait(false);
                DecisionCosteProfesora ensayo = ReglaCosteProfesora.Decidir(contexto, pedida, usuario, momento, true);
                if (ensayo.Error != null)
                {
                    return ResultadoProyectos<ResultadoCosteProfesoraDTO>.Mal(ensayo.Error);
                }
                ResultadoCosteProfesoraDTO previa = ensayo.Resultado;
                previa.Ensayo = true;
                previa.Mensaje = previa.Total == 0
                    ? "Ensayo: no hay nada que imputar (faltan las horas de curso). No se ha escrito nada."
                    : $"Ensayo: se imputarían {TextoReparto(previa)}. No se ha escrito nada.";
                return ResultadoProyectos<ResultadoCosteProfesoraDTO>.Bien(previa);
            }

            DecisionCosteProfesora decision;
            try
            {
                decision = await repositorio.ImputarCostesProfesora(pedida.Empresa, mes, ids, ordenes,
                    contexto => ReglaCosteProfesora.Decidir(contexto, pedida, usuario, momento, false), usuario).ConfigureAwait(false);
            }
            catch (CosteProfesoraOcupadoException ex)
            {
                return ResultadoProyectos<ResultadoCosteProfesoraDTO>.Mal(ErrorProyecto.Conflicto("COSTE_OCUPADO", ex.Message));
            }
            catch (ApunteOcupadoException ex)
            {
                return ResultadoProyectos<ResultadoCosteProfesoraDTO>.Mal(ErrorProyecto.Conflicto("APUNTE_OCUPADO", ex.Message));
            }
            if (decision.Error != null)
            {
                return ResultadoProyectos<ResultadoCosteProfesoraDTO>.Mal(decision.Error);
            }
            ResultadoCosteProfesoraDTO resultado = decision.Resultado;
            resultado.Ensayo = false;
            resultado.Mensaje = $"Imputados {TextoReparto(resultado)}" +
                (decision.Sustituidos.Count > 0 ? " (sustituye lo imputado antes)" : string.Empty) + ".";
            return ResultadoProyectos<ResultadoCosteProfesoraDTO>.Bien(resultado);
        }

        /// <summary>«337,70 € del coste de Eva de octubre 2026 (16,8848 €/h) a IMPP0108-9545: 219,03 € al apunte 7154634, …».</summary>
        private static string TextoReparto(ResultadoCosteProfesoraDTO r) =>
            $"{ReglasProyectos.Euros(r.Total)} del coste de {r.Profesora} de {ReglaCosteProfesora.TextoMes(r.Mes)} " +
            $"({r.CosteHora.ToString("#,##0.####", System.Globalization.CultureInfo.GetCultureInfo("es-ES"))} €/h) a " +
            string.Join(", ", r.Proyectos.Where(p => p.Importe > 0).Select(p => p.Codigo)) + ": " +
            string.Join(", ", r.Apuntes.Select(a => $"{ReglasProyectos.Euros(a.Importe)} al apunte {a.NumeroOrden} ({a.Parte})"));
    }
}
