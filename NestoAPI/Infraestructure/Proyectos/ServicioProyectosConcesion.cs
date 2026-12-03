using NestoAPI.Models;
using NestoAPI.Models.Proyectos;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.Proyectos
{
    /// <summary>
    /// NestoAPI#901 corte 2b (Carlos 03/12/26): la concesión de un curso subvencionado. Mismos pasos que las ejecuciones, cada uno en su
    /// conexión y sin transacción ambiente (MSDTC deshabilitado): 1) reservar la concesión (y cambiar el proyecto) con el proyecto
    /// bloqueado, 2) contabilizar el asiento (IContabilidadService, su contexto y su transacción), 3) completar la reserva con el asiento.
    /// Si 2 falla, se borra la reserva; si 3 falla, el asiento se queda y se avisa.
    /// </summary>
    public partial class ServicioProyectos
    {
        public const string MENSAJE_SIN_TABLA_CONCESIONES = "Todavía no existen las concesiones de los proyectos: hay que lanzar Scripts/Issue901c_ProyectosConcesiones.sql.";

        private static ErrorProyecto SinTablaConcesiones() =>
            new ErrorProyecto { Tipo = TipoErrorProyecto.SinTabla, Codigo = "SIN_TABLA", Mensaje = MENSAJE_SIN_TABLA_CONCESIONES };

        /// <summary>Las concesiones a mano se buscan desde el 1 de enero del año anterior al de la concesión.</summary>
        internal static DateTime DesdeApuntesConcesion(DateTime? fecha, DateTime ahora) => new DateTime((fecha ?? ahora).Year - 1, 1, 1);

        /// <summary>Las concesiones y sus cobros de esos proyectos (vacío sin el script). Una consulta de cobros por empresa con concesiones.</summary>
        private async Task<Tuple<List<FilaConcesion>, List<FilaCobroConcesion>>> LeerConcesionesYCobros(IList<int> ids)
        {
            List<FilaConcesion> concesiones = ids.Count == 0 ? new List<FilaConcesion>() : await repositorio.LeerConcesiones(ids).ConfigureAwait(false);
            var cobros = new List<FilaCobroConcesion>();
            foreach (IGrouping<string, FilaConcesion> empresa in concesiones.GroupBy(c => c.Empresa?.Trim()))
            {
                cobros.AddRange(await repositorio.LeerCobrosConcesion(empresa.Key, empresa.Select(c => c.Expediente).ToList()).ConfigureAwait(false));
            }
            return Tuple.Create(concesiones, cobros);
        }

        // GET api/Proyectos/{id}/Concesion
        public async Task<ResultadoProyectos<ConcesionProyectoDTO>> Concesion(int id)
        {
            if (!await repositorio.ConcesionesExisten().ConfigureAwait(false))
            {
                return ResultadoProyectos<ConcesionProyectoDTO>.Mal(SinTablaConcesiones());
            }
            FilaProyecto proyecto = await repositorio.LeerProyecto(id).ConfigureAwait(false);
            if (proyecto == null)
            {
                return ResultadoProyectos<ConcesionProyectoDTO>.Mal(ErrorProyecto.NoExiste($"No existe el proyecto {id}."));
            }
            List<FilaEjecucion> ejecuciones = await repositorio.LeerEjecuciones(new List<int> { id }).ConfigureAwait(false);
            Tuple<List<FilaConcesion>, List<FilaCobroConcesion>> lectura = await LeerConcesionesYCobros(new List<int> { id }).ConfigureAwait(false);
            return ResultadoProyectos<ConcesionProyectoDTO>.Bien(ReglaConcesionProyecto.Dto(proyecto, lectura.Item1.FirstOrDefault(), ejecuciones, lectura.Item2));
        }

        // POST api/Proyectos/{id}/Concesion
        public async Task<ResultadoProyectos<ResultadoConcesionProyectoDTO>> RegistrarConcesion(int id, PeticionConcesionProyectoDTO peticion, string usuario)
        {
            if (peticion == null)
            {
                return ResultadoProyectos<ResultadoConcesionProyectoDTO>.Mal(ErrorProyecto.Invalido("Faltan el expediente, la fecha y el importe de la concesión."));
            }
            if (!await repositorio.ConcesionesExisten().ConfigureAwait(false))
            {
                return ResultadoProyectos<ResultadoConcesionProyectoDTO>.Mal(SinTablaConcesiones());
            }
            var pedida = new PeticionConcesion
            {
                Expediente = peticion.Expediente,
                Fecha = peticion.Fecha,
                Importe = peticion.Importe,
                HorasTotales = peticion.HorasTotales,
                SesionesTotales = peticion.SesionesTotales,
                FechaDesde = peticion.FechaDesde,
                FechaHasta = peticion.FechaHasta,
                Curso = peticion.Curso,
                Concepto = peticion.Concepto,
                Confirmar = peticion.Confirmar == true
            };
            DateTime momento = ahora();
            DateTime desdeApuntes = DesdeApuntesConcesion(peticion.Fecha, momento);

            if (peticion.Ensayo != false)
            {
                ContextoConcesion contexto = await repositorio.LeerContextoConcesion(id, desdeApuntes).ConfigureAwait(false);
                DecisionConcesion ensayo = ReglaConcesionProyecto.Decidir(contexto, id, pedida, usuario, momento);
                if (ensayo.Error != null)
                {
                    return ResultadoProyectos<ResultadoConcesionProyectoDTO>.Mal(ensayo.Error);
                }
                ResultadoConcesionProyectoDTO previa = ReglaConcesionProyecto.Resultado(ensayo, true, ReglaEjecucionProyecto.Delegacion(ensayo.Proyecto), usuario, momento);
                previa.Mensaje = ensayo.Repetida != null
                    ? MensajeYaRegistrada(ensayo.Repetida)
                    : $"Ensayo: se contabilizaría la concesión del expediente {previa.Expediente} por {ReglasProyectos.Euros(previa.Importe)} con fecha {previa.Fecha:dd/MM/yyyy}: " +
                      $"{previa.CuentaDebe} al Debe y {previa.CuentaHaber} al Haber, documento {previa.Documento}. No se ha escrito nada.";
                return ResultadoProyectos<ResultadoConcesionProyectoDTO>.Bien(previa);
            }

            // 1. Reservar (decide con el proyecto bloqueado, cambia el proyecto e inserta la concesión sin asiento).
            DecisionConcesion decision;
            try
            {
                decision = await repositorio.ReservarConcesion(id, desdeApuntes,
                    contexto => ReglaConcesionProyecto.Decidir(contexto, id, pedida, usuario, momento), usuario).ConfigureAwait(false);
            }
            catch (ProyectoOcupadoException ex)
            {
                return ResultadoProyectos<ResultadoConcesionProyectoDTO>.Mal(ErrorProyecto.Conflicto("PROYECTO_OCUPADO", ex.Message));
            }
            if (decision.Error != null)
            {
                return ResultadoProyectos<ResultadoConcesionProyectoDTO>.Mal(decision.Error);
            }
            string delegacion = ReglaEjecucionProyecto.Delegacion(decision.Proyecto);
            if (decision.Repetida != null)
            {
                ResultadoConcesionProyectoDTO repetida = ReglaConcesionProyecto.Resultado(decision, false, delegacion, usuario, momento);
                repetida.Mensaje = MensajeYaRegistrada(decision.Repetida);
                return ResultadoProyectos<ResultadoConcesionProyectoDTO>.Bien(repetida);
            }
            FilaConcesion concesion = decision.Nueva;
            List<string> avisos = decision.Avisos;

            // 2. Contabilizar (su propio contexto y su transacción; aquí no hay ninguna abierta).
            int asiento;
            try
            {
                List<PreContabilidad> lineas = ReglaConcesionProyecto.Lineas(concesion, delegacion, usuario, momento);
                asiento = await Contabilidad.CrearLineasYContabilizarDiario(lineas).ConfigureAwait(false);
                if (asiento <= 0)
                {
                    throw new InvalidOperationException($"prdContabilizar no ha dado asiento (ha devuelto {asiento}).");
                }
            }
            catch (Exception ex)
            {
                registrarError(new Exception($"[Proyectos #901] No se ha contabilizado la concesión {concesion.Id} del proyecto {id} (expediente {concesion.Expediente}, {concesion.Importe} €)", ex));
                string mensaje = $"No se ha podido contabilizar el asiento de la concesión: {MensajeDe(ex)}";
                try
                {
                    await repositorio.BorrarReservaConcesion(concesion.Id, "no se ha podido contabilizar: " + MensajeDe(ex), usuario).ConfigureAwait(false);
                    mensaje += " No se ha registrado la concesión" + (decision.CambiaProyecto ? " (los datos del proyecto sí se han guardado)" : string.Empty) +
                        ": corrija el problema y vuelva a intentarlo.";
                }
                catch (Exception ex2)
                {
                    registrarError(new Exception($"[Proyectos #901] No se ha podido borrar la reserva de la concesión {concesion.Id} sin asiento", ex2));
                    mensaje += $" Además, la concesión {concesion.Id} se ha quedado reservada sin asiento: avise a Informática antes de volver a intentarlo.";
                }
                return ResultadoProyectos<ResultadoConcesionProyectoDTO>.Mal(ErrorProyecto.Conflicto("CONTABILIZACION_FALLIDA", mensaje));
            }
            concesion.Asiento = asiento;

            // 3. Completar la reserva con el asiento (y el nº de orden del apunte de la 47080001).
            try
            {
                int? numeroOrden = await repositorio.CompletarConcesion(concesion.Id, asiento, usuario).ConfigureAwait(false);
                concesion.NumeroOrdenApunteDeuda = numeroOrden;
                if (!numeroOrden.HasValue)
                {
                    avisos.Add($"Contabilizado en el asiento {asiento}, pero no encuentro su apunte de la {ReglaConcesionProyecto.CUENTA_DEUDA}: avise a Informática.");
                }
            }
            catch (Exception ex)
            {
                registrarError(new Exception($"[Proyectos #901] Asiento {asiento} contabilizado, pero no se ha podido completar la concesión {concesion.Id} del proyecto {id}", ex));
                avisos.Add($"El asiento {asiento} está contabilizado, pero no se ha podido apuntar en la concesión {concesion.Id}: avise a Informática y NO lo vuelva a contabilizar.");
            }

            ResultadoConcesionProyectoDTO resultado = ReglaConcesionProyecto.Resultado(decision, false, delegacion, usuario, momento);
            resultado.Avisos = avisos.ToList();
            resultado.Mensaje = $"Contabilizado el asiento {asiento}: concesión del expediente {concesion.Expediente} del proyecto {decision.Proyecto.Codigo} " +
                $"por {ReglasProyectos.Euros(concesion.Importe)} ({ReglaConcesionProyecto.CUENTA_DEUDA} al Debe y {ReglaConcesionProyecto.CUENTA_SUBVENCION_PENDIENTE} al Haber).";
            return ResultadoProyectos<ResultadoConcesionProyectoDTO>.Bien(resultado);
        }

        private static string MensajeYaRegistrada(FilaConcesion c) =>
            $"La concesión del expediente {c.Expediente} por {ReglasProyectos.Euros(c.Importe)} ya estaba registrada" +
            $"{(c.Asiento.HasValue ? $" (asiento {c.Asiento})" : string.Empty)}: no se ha contabilizado nada.";

        // POST api/Proyectos/{id}/Concesion/Adoptar
        public async Task<ResultadoProyectos<ResultadoConcesionProyectoDTO>> AdoptarConcesion(int id, PeticionAdoptarConcesionDTO peticion, string usuario)
        {
            if (peticion == null || peticion.NumeroOrdenApunte <= 0)
            {
                return ResultadoProyectos<ResultadoConcesionProyectoDTO>.Mal(ErrorProyecto.Invalido(
                    $"Falta el número de orden del apunte de la {ReglaConcesionProyecto.CUENTA_DEUDA} que se adopta."));
            }
            if (!await repositorio.ConcesionesExisten().ConfigureAwait(false))
            {
                return ResultadoProyectos<ResultadoConcesionProyectoDTO>.Mal(SinTablaConcesiones());
            }
            DateTime momento = ahora();
            DecisionConcesion decision;
            try
            {
                decision = await repositorio.AdoptarConcesion(id, peticion.NumeroOrdenApunte,
                    contexto => ReglaConcesionProyecto.DecidirAdopcion(contexto, id, peticion.NumeroOrdenApunte, peticion.Expediente, usuario, momento), usuario).ConfigureAwait(false);
            }
            catch (ProyectoOcupadoException ex)
            {
                return ResultadoProyectos<ResultadoConcesionProyectoDTO>.Mal(ErrorProyecto.Conflicto("PROYECTO_OCUPADO", ex.Message));
            }
            if (decision.Error != null)
            {
                return ResultadoProyectos<ResultadoConcesionProyectoDTO>.Mal(decision.Error);
            }
            ResultadoConcesionProyectoDTO resultado = ReglaConcesionProyecto.Resultado(decision, false, ReglaEjecucionProyecto.Delegacion(decision.Proyecto), usuario, momento);
            resultado.Mensaje = decision.Repetida != null
                ? MensajeYaRegistrada(decision.Repetida)
                : $"Adoptado el apunte {peticion.NumeroOrdenApunte} (asiento {decision.Nueva.Asiento}) como concesión del expediente {decision.Nueva.Expediente}: " +
                  $"{ReglasProyectos.Euros(decision.Nueva.Importe)}. No se ha contabilizado nada.";
            return ResultadoProyectos<ResultadoConcesionProyectoDTO>.Bien(resultado);
        }
    }
}
