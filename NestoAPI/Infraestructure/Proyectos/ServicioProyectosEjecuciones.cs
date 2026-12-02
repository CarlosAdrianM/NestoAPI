using NestoAPI.Infraestructure.Contabilidad;
using NestoAPI.Models;
using NestoAPI.Models.Proyectos;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.Proyectos
{
    /// <summary>
    /// NestoAPI#901 corte 2a (Carlos 02/12/26): ingreso reconocido por horas ejecutadas. Pasos encadenados, cada uno en su conexión y sin
    /// transacción ambiente (MSDTC deshabilitado en producción): 1) reservar la ejecución con el proyecto bloqueado (sp_getapplock),
    /// 2) contabilizar el asiento (IContabilidadService abre SU contexto y SU transacción), 3) completar la reserva con el asiento,
    /// 4) imputar el apunte de la 74000005 al proyecto. Si 2 falla, se borra la reserva; si 3 o 4 fallan, el asiento se queda y se avisa.
    /// </summary>
    public partial class ServicioProyectos
    {
        public const string MENSAJE_SIN_TABLA_EJECUCIONES = "Todavía no existen las horas de los proyectos: hay que lanzar Scripts/Issue901b_ProyectosEjecucion.sql.";

        private static ErrorProyecto SinTablaEjecuciones() =>
            new ErrorProyecto { Tipo = TipoErrorProyecto.SinTabla, Codigo = "SIN_TABLA", Mensaje = MENSAJE_SIN_TABLA_EJECUCIONES };

        private static void RegistrarEnElmah(Exception ex)
        {
            try
            {
                Elmah.ErrorLog.GetDefault(null)?.Log(new Elmah.Error(ex));
            }
            catch
            {
                // Sin ELMAH (tests o sin contexto): no se para nada por no poder registrarlo.
            }
        }

        private IContabilidadService Contabilidad => contabilidad ?? new ContabilidadService();

        /// <summary>El mensaje de verdad de una excepción (el más interno, que es el de prdContabilizar).</summary>
        internal static string MensajeDe(Exception ex)
        {
            var mensajes = new List<string>();
            for (Exception e = ex; e != null; e = e.InnerException)
            {
                if (!string.IsNullOrWhiteSpace(e.Message) && !mensajes.Contains(e.Message.Trim()))
                {
                    mensajes.Add(e.Message.Trim());
                }
            }
            return mensajes.Count == 0 ? "error desconocido" : mensajes.Last();
        }

        // GET api/Proyectos/{id}/Ejecuciones
        public async Task<ResultadoProyectos<EjecucionesProyectoDTO>> Ejecuciones(int id)
        {
            if (!await repositorio.EjecucionesExisten().ConfigureAwait(false))
            {
                return ResultadoProyectos<EjecucionesProyectoDTO>.Mal(SinTablaEjecuciones());
            }
            FilaProyecto proyecto = await repositorio.LeerProyecto(id).ConfigureAwait(false);
            if (proyecto == null)
            {
                return ResultadoProyectos<EjecucionesProyectoDTO>.Mal(ErrorProyecto.NoExiste($"No existe el proyecto {id}."));
            }
            List<FilaEjecucion> ejecuciones = await repositorio.LeerEjecuciones(new List<int> { id }).ConfigureAwait(false);
            return ResultadoProyectos<EjecucionesProyectoDTO>.Bien(ReglaEjecucionProyecto.Resumen(proyecto, ejecuciones));
        }

        // POST api/Proyectos/{id}/Ejecuciones
        public async Task<ResultadoProyectos<ResultadoEjecucionProyectoDTO>> ContabilizarEjecucion(int id, PeticionEjecucionProyectoDTO peticion, string usuario)
        {
            if (peticion == null)
            {
                return ResultadoProyectos<ResultadoEjecucionProyectoDTO>.Mal(ErrorProyecto.Invalido("Faltan la fecha y las horas."));
            }
            if (!await repositorio.EjecucionesExisten().ConfigureAwait(false))
            {
                return ResultadoProyectos<ResultadoEjecucionProyectoDTO>.Mal(SinTablaEjecuciones());
            }
            var pedida = new PeticionEjecucion
            {
                Fecha = peticion.Fecha,
                Horas = peticion.Horas,
                Sesiones = peticion.Sesiones,
                Concepto = peticion.Concepto,
                Documento = peticion.Documento,
                Confirmar = peticion.Confirmar == true
            };
            DateTime momento = ahora();

            if (peticion.Ensayo != false)
            {
                var contexto = new ContextoEjecucion { Proyecto = await repositorio.LeerProyecto(id).ConfigureAwait(false) };
                if (contexto.Proyecto != null)
                {
                    contexto.Ejecuciones = await repositorio.LeerEjecuciones(new List<int> { id }).ConfigureAwait(false);
                }
                DecisionEjecucion ensayo = ReglaEjecucionProyecto.Decidir(contexto, id, pedida, usuario, momento);
                if (ensayo.Error != null)
                {
                    return ResultadoProyectos<ResultadoEjecucionProyectoDTO>.Mal(ensayo.Error);
                }
                ResultadoEjecucionProyectoDTO previa = ReglaEjecucionProyecto.Resultado(contexto.Proyecto, ensayo, true);
                previa.Mensaje = $"Ensayo: se contabilizarían {ReglasProyectos.Euros(previa.Importe)} ({ReglaEjecucionProyecto.Horas(previa.Horas)} horas, " +
                    $"{previa.PorcentajeEjecutado:0.##} % del curso acumulado) con fecha {previa.Fecha:dd/MM/yyyy}: {previa.CuentaDebe} al Debe y {previa.CuentaHaber} al Haber. No se ha escrito nada.";
                return ResultadoProyectos<ResultadoEjecucionProyectoDTO>.Bien(previa);
            }

            // 1. Reservar (decide con el proyecto bloqueado e inserta la ejecución sin asiento).
            FilaProyecto proyecto = null;
            DecisionEjecucion decision;
            try
            {
                decision = await repositorio.ReservarEjecucion(id, contexto =>
                {
                    proyecto = contexto.Proyecto;
                    return ReglaEjecucionProyecto.Decidir(contexto, id, pedida, usuario, momento);
                }, usuario).ConfigureAwait(false);
            }
            catch (ProyectoOcupadoException ex)
            {
                return ResultadoProyectos<ResultadoEjecucionProyectoDTO>.Mal(ErrorProyecto.Conflicto("PROYECTO_OCUPADO", ex.Message));
            }
            if (decision.Error != null)
            {
                return ResultadoProyectos<ResultadoEjecucionProyectoDTO>.Mal(decision.Error);
            }
            FilaEjecucion ejecucion = decision.Nueva;
            List<string> avisos = decision.Avisos;

            // 2. Contabilizar (su propio contexto y su transacción; aquí no hay ninguna abierta).
            int asiento;
            try
            {
                List<PreContabilidad> lineas = ReglaEjecucionProyecto.Lineas(ejecucion, ReglaEjecucionProyecto.Delegacion(proyecto), usuario, momento);
                asiento = await Contabilidad.CrearLineasYContabilizarDiario(lineas).ConfigureAwait(false);
                if (asiento <= 0)
                {
                    throw new InvalidOperationException($"prdContabilizar no ha dado asiento (ha devuelto {asiento}).");
                }
            }
            catch (Exception ex)
            {
                registrarError(new Exception($"[Proyectos #901] No se ha contabilizado la ejecución {ejecucion.Id} del proyecto {id} ({ejecucion.Horas} h, {ejecucion.Importe} €)", ex));
                string mensaje = $"No se ha podido contabilizar el asiento: {MensajeDe(ex)}";
                try
                {
                    await repositorio.BorrarReservaEjecucion(ejecucion.Id, "no se ha podido contabilizar: " + MensajeDe(ex), usuario).ConfigureAwait(false);
                    mensaje += " No se ha guardado nada: corrija el problema y vuelva a intentarlo.";
                }
                catch (Exception ex2)
                {
                    registrarError(new Exception($"[Proyectos #901] No se ha podido borrar la reserva {ejecucion.Id} sin asiento", ex2));
                    mensaje += $" Además, la ejecución {ejecucion.Id} se ha quedado reservada sin asiento: avise a Informática antes de volver a intentarlo.";
                }
                return ResultadoProyectos<ResultadoEjecucionProyectoDTO>.Mal(ErrorProyecto.Conflicto("CONTABILIZACION_FALLIDA", mensaje));
            }
            ejecucion.Asiento = asiento;

            // 3. Completar la reserva con el asiento (y el nº de orden del apunte de ingreso).
            int? numeroOrden = null;
            bool completada = false;
            try
            {
                numeroOrden = await repositorio.CompletarEjecucion(ejecucion.Id, asiento, usuario).ConfigureAwait(false);
                completada = true;
                if (!numeroOrden.HasValue)
                {
                    avisos.Add($"Contabilizado en el asiento {asiento}, pero no encuentro su apunte de la {ReglaEjecucionProyecto.CUENTA_INGRESO_SUBVENCION}: impútelo al proyecto a mano.");
                }
            }
            catch (Exception ex)
            {
                registrarError(new Exception($"[Proyectos #901] Asiento {asiento} contabilizado, pero no se ha podido completar la ejecución {ejecucion.Id} del proyecto {id}", ex));
                avisos.Add($"El asiento {asiento} está contabilizado, pero no se ha podido apuntar en la ejecución {ejecucion.Id}: avise a Informática y NO lo vuelva a contabilizar.");
            }

            // 4. Imputar el apunte de ingreso al proyecto (si falla, el asiento se queda: aviso).
            if (completada && numeroOrden.HasValue)
            {
                await ImputarIngreso(proyecto, ejecucion, numeroOrden.Value, usuario, momento, avisos).ConfigureAwait(false);
            }

            ResultadoEjecucionProyectoDTO resultado = ReglaEjecucionProyecto.Resultado(proyecto, decision, false);
            resultado.Avisos = avisos.ToList();
            resultado.Mensaje = $"Contabilizado el asiento {asiento}: {ReglasProyectos.Euros(ejecucion.Importe)} de {proyecto.Codigo} " +
                $"({ReglaEjecucionProyecto.Horas(ejecucion.Horas)} horas; reconocido {ReglasProyectos.Euros(decision.ImporteAcumulado)} de {ReglasProyectos.Euros(proyecto.PresupuestoIngresos ?? 0)}).";
            return ResultadoProyectos<ResultadoEjecucionProyectoDTO>.Bien(resultado);
        }

        // POST api/Proyectos/{id}/Ejecuciones/Adoptar
        public async Task<ResultadoProyectos<ResultadoEjecucionProyectoDTO>> AdoptarEjecucion(int id, PeticionAdoptarEjecucionDTO peticion, string usuario)
        {
            if (peticion == null || peticion.NumeroOrdenApunte <= 0)
            {
                return ResultadoProyectos<ResultadoEjecucionProyectoDTO>.Mal(ErrorProyecto.Invalido("Falta el número de orden del apunte de la 74000005 que se adopta."));
            }
            if (!await repositorio.EjecucionesExisten().ConfigureAwait(false))
            {
                return ResultadoProyectos<ResultadoEjecucionProyectoDTO>.Mal(SinTablaEjecuciones());
            }
            DateTime momento = ahora();
            FilaProyecto proyecto = null;
            DecisionEjecucion decision;
            try
            {
                decision = await repositorio.AdoptarEjecucion(id, peticion.NumeroOrdenApunte, contexto =>
                {
                    proyecto = contexto.Proyecto;
                    return ReglaEjecucionProyecto.DecidirAdopcion(contexto, id, peticion.NumeroOrdenApunte, peticion.Horas, peticion.Sesiones, usuario, momento);
                }, usuario).ConfigureAwait(false);
            }
            catch (ProyectoOcupadoException ex)
            {
                return ResultadoProyectos<ResultadoEjecucionProyectoDTO>.Mal(ErrorProyecto.Conflicto("PROYECTO_OCUPADO", ex.Message));
            }
            if (decision.Error != null)
            {
                return ResultadoProyectos<ResultadoEjecucionProyectoDTO>.Mal(decision.Error);
            }
            List<string> avisos = decision.Avisos;
            await ImputarIngreso(proyecto, decision.Nueva, peticion.NumeroOrdenApunte, usuario, momento, avisos).ConfigureAwait(false);
            ResultadoEjecucionProyectoDTO resultado = ReglaEjecucionProyecto.Resultado(proyecto, decision, false);
            resultado.Avisos = avisos.ToList();
            resultado.Mensaje = $"Adoptado el apunte {peticion.NumeroOrdenApunte} (asiento {decision.Nueva.Asiento}) como ejecución {decision.Nueva.Id}: " +
                $"{ReglasProyectos.Euros(decision.Nueva.Importe)} por {ReglaEjecucionProyecto.Horas(decision.Nueva.Horas)} horas. No se ha contabilizado nada.";
            return ResultadoProyectos<ResultadoEjecucionProyectoDTO>.Bien(resultado);
        }

        /// <summary>
        /// Imputa el apunte de ingreso al proyecto por el camino de las imputaciones (mismo bloqueo y mismas reglas): lo que tenga
        /// imputado a otros proyectos se queda y a este va el resto. Si ya está imputado a este proyecto, nada. Nunca lanza: avisa.
        /// </summary>
        private async Task ImputarIngreso(FilaProyecto proyecto, FilaEjecucion ejecucion, int numeroOrden, string usuario, DateTime momento, List<string> avisos)
        {
            string empresa = ejecucion.Empresa?.Trim() ?? proyecto.Empresa?.Trim();
            try
            {
                DecisionImputaciones imputacion = await repositorio.SustituirImputaciones(empresa, numeroOrden, new List<int> { proyecto.Id },
                    contexto => DecidirImputacionIngreso(contexto, proyecto.Id, numeroOrden, ReglaEjecucionProyecto.ComentarioImputacion(ejecucion), usuario, momento),
                    usuario).ConfigureAwait(false);
                if (imputacion.Error != null)
                {
                    avisos.Add($"No se ha imputado el apunte {numeroOrden} al proyecto: {imputacion.Error.Mensaje} Impútelo a mano.");
                }
            }
            catch (Exception ex)
            {
                registrarError(new Exception($"[Proyectos #901] No se ha imputado el apunte {numeroOrden} al proyecto {proyecto.Id}", ex));
                avisos.Add($"No se ha imputado el apunte {numeroOrden} al proyecto ({MensajeDe(ex)}): impútelo a mano.");
            }
        }

        /// <summary>Lo de otros proyectos se queda igual y a este proyecto va lo que falte del apunte. Pura.</summary>
        internal static DecisionImputaciones DecidirImputacionIngreso(ContextoImputacionApunte contexto, int proyectoId, int numeroOrden, string comentario,
            string usuario, DateTime momento)
        {
            List<FilaImputacion> actuales = contexto?.Actuales ?? new List<FilaImputacion>();
            if (actuales.Any(a => a.ProyectoId == proyectoId))
            {
                return new DecisionImputaciones { SinCambios = true, Resultado = actuales.ToList() };
            }
            if (contexto?.Apunte == null)
            {
                return new DecisionImputaciones { Error = ErrorProyecto.Conflicto("APUNTE_NO_EXISTE", $"el apunte {numeroOrden} no está en la contabilidad.") };
            }
            decimal resto = ReglasProyectos.ImporteApunte(contexto.Apunte.Debe, contexto.Apunte.Haber) - actuales.Sum(a => a.Importe);
            if (resto <= 0)
            {
                return new DecisionImputaciones { Error = ErrorProyecto.Conflicto("APUNTE_YA_IMPUTADO", $"el apunte {numeroOrden} ya está imputado entero a otros proyectos.") };
            }
            List<ImputacionPedida> pedidas = actuales
                .Select(a => new ImputacionPedida { ProyectoId = a.ProyectoId, Importe = a.Importe, Comentario = a.Comentario })
                .Concat(new[] { new ImputacionPedida { ProyectoId = proyectoId, Importe = resto, Comentario = comentario } })
                .ToList();
            return ReglasProyectos.DecidirReparto(contexto, numeroOrden, null, pedidas, usuario, momento);
        }
    }
}
