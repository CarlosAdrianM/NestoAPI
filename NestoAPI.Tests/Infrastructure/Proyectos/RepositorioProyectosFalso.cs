using NestoAPI.Infraestructure.Proyectos;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace NestoAPI.Tests.Infrastructure.Proyectos
{
    /// <summary>NestoAPI#901: repositorio en memoria que aplica las decisiones igual que el de SQL.</summary>
    internal class RepositorioProyectosFalso : IRepositorioProyectos
    {
        public bool HayTablas { get; set; } = true;
        public List<FilaProyecto> Proyectos { get; } = new List<FilaProyecto>();
        public List<FilaImputacion> Imputaciones { get; } = new List<FilaImputacion>();
        public List<FilaApunteContable> Apuntes { get; } = new List<FilaApunteContable>();
        public List<Tuple<string, string, string>> Rastro { get; } = new List<Tuple<string, string, string>>();
        public FiltroApuntesProyecto UltimoFiltroApuntes { get; private set; }
        public bool ApunteOcupado { get; set; }
        private int siguienteProyecto = 1;
        private int siguienteImputacion = 1;

        public FilaProyecto Proyecto(string codigo, string estado = ReglasProyectos.ESTADO_ABIERTO, string producto = null, string empresa = "1",
            DateTime? desde = null, DateTime? hasta = null)
        {
            var p = new FilaProyecto
            {
                Id = siguienteProyecto++,
                Empresa = empresa,
                Codigo = codigo,
                Nombre = "Proyecto " + codigo,
                Tipo = "CursoSEPE",
                FechaDesde = desde ?? new DateTime(2026, 1, 1),
                FechaHasta = hasta,
                Estado = estado,
                Producto = producto,
                Usuario = "Carlos",
                FechaAlta = new DateTime(2026, 1, 1)
            };
            Proyectos.Add(p);
            return p;
        }

        public FilaApunteContable Apunte(int orden, string cuenta, decimal debe, decimal haber, string empresa = "1", DateTime? fecha = null)
        {
            var a = new FilaApunteContable
            {
                Empresa = empresa,
                NumeroOrden = orden,
                Cuenta = cuenta,
                NombreCuenta = "Cuenta " + cuenta,
                Fecha = fecha ?? new DateTime(2026, 3, 10),
                Concepto = "Concepto " + orden,
                Documento = "F" + orden,
                Asiento = orden * 10,
                Debe = debe,
                Haber = haber,
                Tercero = "1234",
                TipoTercero = "Proveedor",
                NombreTercero = "LIBRERÍA"
            };
            Apuntes.Add(a);
            return a;
        }

        public FilaImputacion Imputar(FilaProyecto proyecto, FilaApunteContable apunte, decimal importe, string comentario = null)
        {
            FilaImputacion f = ReglasProyectos.Foto(apunte);
            f.Id = siguienteImputacion++;
            f.ProyectoId = proyecto.Id;
            f.Importe = importe;
            f.Comentario = comentario;
            f.Usuario = "Ana";
            f.Fecha = new DateTime(2026, 3, 11);
            f.CodigoProyecto = proyecto.Codigo;
            f.NombreProyecto = proyecto.Nombre;
            f.EstadoProyecto = proyecto.Estado;
            Imputaciones.Add(f);
            return f;
        }

        public Task<bool> TablasExisten() => Task.FromResult(HayTablas);

        public Task<List<FilaProyecto>> LeerProyectos(FiltroProyectos filtro) => Task.FromResult(Proyectos
            .Where(p => p.Empresa == filtro.Empresa)
            .Where(p => !filtro.SoloAbiertos || !p.EstaCerrado)
            .Where(p => filtro.Tipo == null || p.Tipo == filtro.Tipo)
            .Where(p => string.IsNullOrEmpty(filtro.Filtro) || p.Codigo.Contains(filtro.Filtro) || p.Nombre.Contains(filtro.Filtro))
            .Where(p => string.IsNullOrEmpty(filtro.Producto) || p.Producto == filtro.Producto)
            .Where(p => filtro.Ids == null || filtro.Ids.Contains(p.Id))
            .Select(p => p.Copia()).ToList());

        public Task<FilaProyecto> LeerProyecto(int id) => Task.FromResult(Proyectos.FirstOrDefault(p => p.Id == id)?.Copia());

        public Task<List<ResumenImputacionesProyecto>> LeerResumen(IList<int> ids) => Task.FromResult(Imputaciones
            .Where(i => ids.Contains(i.ProyectoId))
            .GroupBy(i => new { i.ProyectoId, i.Cuenta, Lado = i.Debe >= i.Haber ? 1 : -1 })
            .Select(g => new ResumenImputacionesProyecto { ProyectoId = g.Key.ProyectoId, Cuenta = g.Key.Cuenta, Lado = g.Key.Lado, Importe = g.Sum(i => i.Importe), Numero = g.Count() })
            .ToList());

        public Task<List<FilaImputacion>> LeerImputacionesDeProyectos(IList<int> ids) =>
            Task.FromResult(Imputaciones.Where(i => ids.Contains(i.ProyectoId)).ToList());

        public Task<ResultadoCrearProyecto> Crear(FilaProyecto proyecto, string usuario)
        {
            if (Proyectos.Any(p => p.Empresa == proyecto.Empresa && p.Codigo == proyecto.Codigo))
            {
                return Task.FromResult(new ResultadoCrearProyecto { CodigoRepetido = true });
            }
            FilaProyecto nuevo = proyecto.Copia();
            nuevo.Id = siguienteProyecto++;
            nuevo.Usuario = usuario;
            nuevo.FechaAlta = DateTime.Now;
            Proyectos.Add(nuevo);
            Rastro.Add(Tuple.Create(RepositorioProyectos.TABLA_RASTRO_PROYECTO, "(nuevo)", nuevo.Codigo));
            return Task.FromResult(new ResultadoCrearProyecto { Proyecto = nuevo.Copia() });
        }

        public Task<ResultadoCambioProyecto> Cambiar(int id, Func<FilaProyecto, int, DecisionCambioProyecto> decidir, string usuario)
        {
            FilaProyecto actual = Proyectos.FirstOrDefault(p => p.Id == id);
            DecisionCambioProyecto decision = decidir(actual?.Copia(), Imputaciones.Count(i => i.ProyectoId == id));
            if (decision.Error != null || decision.SinCambios)
            {
                if (decision.Nuevo == null && decision.Error == null)
                {
                    decision.Nuevo = actual?.Copia();
                }
                return Task.FromResult(new ResultadoCambioProyecto { Decision = decision });
            }
            if (decision.Borrar)
            {
                Proyectos.Remove(actual);
                Rastro.Add(Tuple.Create(RepositorioProyectos.TABLA_RASTRO_PROYECTO, actual.Codigo, "(borrado)"));
                return Task.FromResult(new ResultadoCambioProyecto { Decision = decision });
            }
            if (Proyectos.Any(p => p.Id != id && p.Empresa == decision.Nuevo.Empresa && p.Codigo == decision.Nuevo.Codigo))
            {
                return Task.FromResult(new ResultadoCambioProyecto { CodigoRepetido = true });
            }
            decision.Nuevo.UsuarioModificacion = usuario;
            Proyectos[Proyectos.IndexOf(actual)] = decision.Nuevo.Copia();
            Rastro.Add(Tuple.Create(RepositorioProyectos.TABLA_RASTRO_PROYECTO, actual.Estado + " " + actual.Codigo, decision.Nuevo.Estado + " " + decision.Nuevo.Codigo));
            return Task.FromResult(new ResultadoCambioProyecto { Decision = decision });
        }

        public Task<LecturaApuntesProyecto> LeerApuntesPorImputar(FiltroApuntesProyecto filtro)
        {
            UltimoFiltroApuntes = filtro;
            List<FilaApunteContable> apuntes = Apuntes.Where(a => a.Empresa == filtro.Empresa).OrderByDescending(a => a.Fecha).ThenByDescending(a => a.NumeroOrden).ToList();
            foreach (FilaApunteContable a in apuntes)
            {
                a.Imputado = Imputaciones.Where(i => i.NumeroOrdenApunte == a.NumeroOrden).Sum(i => i.Importe);
            }
            if (filtro.SoloPendientes)
            {
                apuntes = apuntes.Where(a => ReglasProyectos.ImporteApunte(a.Debe, a.Haber) - a.Imputado > 0.01M).ToList();
            }
            var lectura = new LecturaApuntesProyecto
            {
                Apuntes = apuntes.Skip(filtro.Pagina * filtro.Tope).Take(filtro.Tope).ToList(),
                HayMas = apuntes.Count > (filtro.Pagina + 1) * filtro.Tope
            };
            lectura.Imputaciones = Imputaciones.Where(i => lectura.Apuntes.Any(a => a.NumeroOrden == i.NumeroOrdenApunte)).ToList();
            return Task.FromResult(lectura);
        }

        public Task<Tuple<FilaApunteContable, List<FilaImputacion>>> LeerApunte(string empresa, int numeroOrden) => Task.FromResult(Tuple.Create(
            Apuntes.FirstOrDefault(a => a.Empresa == empresa && a.NumeroOrden == numeroOrden),
            Imputaciones.Where(i => i.Empresa == empresa && i.NumeroOrdenApunte == numeroOrden).ToList()));

        public Task<DecisionImputaciones> SustituirImputaciones(string empresa, int numeroOrden, IList<int> proyectosPedidos,
            Func<ContextoImputacionApunte, DecisionImputaciones> decidir, string usuario)
        {
            if (ApunteOcupado)
            {
                throw new ApunteOcupadoException(numeroOrden);
            }
            var contexto = new ContextoImputacionApunte
            {
                Apunte = Apuntes.FirstOrDefault(a => a.Empresa == empresa && a.NumeroOrden == numeroOrden),
                Actuales = Imputaciones.Where(i => i.Empresa == empresa && i.NumeroOrdenApunte == numeroOrden).ToList()
            };
            foreach (int id in contexto.Actuales.Select(a => a.ProyectoId).Concat(proyectosPedidos).Distinct())
            {
                FilaProyecto p = Proyectos.FirstOrDefault(x => x.Id == id);
                if (p != null)
                {
                    contexto.Proyectos[id] = p;
                }
            }
            DecisionImputaciones decision = decidir(contexto);
            if (decision.Error != null || decision.SinCambios)
            {
                return Task.FromResult(decision);
            }
            Imputaciones.RemoveAll(i => decision.IdsABorrar.Contains(i.Id));
            foreach (FilaImputacion f in decision.Insertar)
            {
                f.Id = siguienteImputacion++;
                Imputaciones.Add(f);
            }
            Rastro.Add(Tuple.Create(RepositorioProyectos.TABLA_RASTRO_IMPUTACION,
                RepositorioProyectos.TextoRastroReparto(empresa, numeroOrden, contexto.Actuales),
                RepositorioProyectos.TextoRastroReparto(empresa, numeroOrden, decision.Resultado)));
            return Task.FromResult(decision);
        }

        // ---- Corte 2a: ejecuciones

        public bool HayEjecuciones { get; set; } = true;
        public bool ProyectoOcupado { get; set; }
        public bool FallaCompletar { get; set; }
        public List<FilaEjecucion> Ejecuciones { get; } = new List<FilaEjecucion>();
        private int siguienteEjecucion = 1;

        /// <summary>Lo que hace prdContabilizar en el falso: el asiento que «da» el servicio de contabilidad mete aquí su apunte de la 74000005.</summary>
        public FilaApunteContable ApunteDelAsiento(int numeroOrden, int asiento, decimal importe, DateTime fecha, string empresa = "1")
        {
            FilaApunteContable a = Apunte(numeroOrden, ReglaEjecucionProyecto.CUENTA_INGRESO_SUBVENCION, 0, importe, empresa, fecha);
            a.Asiento = asiento;
            return a;
        }

        public Task<bool> EjecucionesExisten() => Task.FromResult(HayTablas && HayEjecuciones);

        public Task<List<FilaEjecucion>> LeerEjecuciones(IList<int> ids) =>
            Task.FromResult(HayEjecuciones ? Ejecuciones.Where(e => ids.Contains(e.ProyectoId)).ToList() : new List<FilaEjecucion>());

        private ContextoEjecucion Contexto(int proyectoId) => new ContextoEjecucion
        {
            Proyecto = Proyectos.FirstOrDefault(p => p.Id == proyectoId)?.Copia(),
            Ejecuciones = Ejecuciones.Where(e => e.ProyectoId == proyectoId).ToList()
        };

        private DecisionEjecucion Insertar(ContextoEjecucion contexto, Func<ContextoEjecucion, DecisionEjecucion> decidir)
        {
            if (ProyectoOcupado)
            {
                throw new ProyectoOcupadoException(contexto.Proyecto?.Id ?? 0);
            }
            DecisionEjecucion decision = decidir(contexto);
            if (decision.Error != null || decision.Nueva == null)
            {
                return decision;
            }
            decision.Nueva.Id = siguienteEjecucion++;
            Ejecuciones.Add(decision.Nueva);
            Rastro.Add(Tuple.Create(RepositorioProyectos.TABLA_RASTRO_EJECUCION, "(nueva)", decision.Nueva.Id.ToString()));
            return decision;
        }

        public Task<DecisionEjecucion> ReservarEjecucion(int proyectoId, Func<ContextoEjecucion, DecisionEjecucion> decidir, string usuario) =>
            Task.FromResult(Insertar(Contexto(proyectoId), decidir));

        public Task<DecisionEjecucion> AdoptarEjecucion(int proyectoId, int numeroOrden, Func<ContextoEjecucion, DecisionEjecucion> decidir, string usuario)
        {
            ContextoEjecucion contexto = Contexto(proyectoId);
            string empresa = contexto.Proyecto?.Empresa;
            contexto.Apunte = Apuntes.FirstOrDefault(a => a.Empresa == empresa && a.NumeroOrden == numeroOrden);
            contexto.EjecucionDelApunte = Ejecuciones.FirstOrDefault(e => e.Empresa == empresa && e.NumeroOrdenApunteIngreso == numeroOrden);
            return Task.FromResult(Insertar(contexto, decidir));
        }

        public Task BorrarReservaEjecucion(int ejecucionId, string motivo, string usuario)
        {
            Ejecuciones.RemoveAll(e => e.Id == ejecucionId && !e.Asiento.HasValue);
            Rastro.Add(Tuple.Create(RepositorioProyectos.TABLA_RASTRO_EJECUCION, ejecucionId.ToString(), "(borrada: " + motivo + ")"));
            return Task.CompletedTask;
        }

        public Task<int?> CompletarEjecucion(int ejecucionId, int asiento, string usuario)
        {
            if (FallaCompletar)
            {
                throw new InvalidOperationException("Se ha caído la conexión");
            }
            FilaEjecucion fila = Ejecuciones.Single(e => e.Id == ejecucionId);
            FilaApunteContable apunte = Apuntes.FirstOrDefault(a => a.Empresa == fila.Empresa && a.Asiento == asiento
                && a.Cuenta == ReglaEjecucionProyecto.CUENTA_INGRESO_SUBVENCION && a.Haber == fila.Importe);
            fila.Asiento = asiento;
            fila.NumeroOrdenApunteIngreso = apunte?.NumeroOrden;
            return Task.FromResult(fila.NumeroOrdenApunteIngreso);
        }

        // ---- Corte 2b: concesión

        public bool HayConcesiones { get; set; } = true;
        public bool FallaCompletarConcesion { get; set; }
        public List<FilaConcesion> Concesiones { get; } = new List<FilaConcesion>();
        public DateTime? UltimoDesdeApuntes { get; private set; }
        private int siguienteConcesion = 1;

        public Task<bool> ConcesionesExisten() => Task.FromResult(HayTablas && HayEjecuciones && HayConcesiones);

        public Task<List<FilaConcesion>> LeerConcesiones(IList<int> ids) =>
            Task.FromResult(HayConcesiones ? Concesiones.Where(c => ids.Contains(c.ProyectoId)).Select(c => c.Copia()).ToList() : new List<FilaConcesion>());

        public Task<List<FilaCobroConcesion>> LeerCobrosConcesion(string empresa, IList<string> expedientes) => Task.FromResult(Apuntes
            .Where(a => a.Empresa == empresa && a.Cuenta == ReglaConcesionProyecto.CUENTA_DEUDA && expedientes.Contains(a.Documento))
            .Select(a => new FilaCobroConcesion { Expediente = a.Documento, Fecha = a.Fecha, Debe = a.Debe, Haber = a.Haber, Concepto = a.Concepto, Asiento = a.Asiento })
            .ToList());

        private ContextoConcesion ContextoConcesion(int proyectoId, DateTime desdeApuntes)
        {
            UltimoDesdeApuntes = desdeApuntes;
            FilaProyecto p = Proyectos.FirstOrDefault(x => x.Id == proyectoId)?.Copia();
            var contexto = new ContextoConcesion { Proyecto = p };
            if (p == null)
            {
                return contexto;
            }
            contexto.Ejecuciones = Ejecuciones.Where(e => e.ProyectoId == proyectoId).ToList();
            contexto.ConcesionesEmpresa = Concesiones.Where(c => c.Empresa == p.Empresa).Select(c => c.Copia()).ToList();
            contexto.ApuntesDeuda = Apuntes.Where(a => a.Empresa == p.Empresa && a.Cuenta == ReglaConcesionProyecto.CUENTA_DEUDA && a.Debe > 0 && a.Fecha >= desdeApuntes).ToList();
            return contexto;
        }

        public Task<ContextoConcesion> LeerContextoConcesion(int proyectoId, DateTime desdeApuntes) => Task.FromResult(ContextoConcesion(proyectoId, desdeApuntes));

        private DecisionConcesion InsertarConcesion(ContextoConcesion contexto, Func<ContextoConcesion, DecisionConcesion> decidir)
        {
            if (ProyectoOcupado)
            {
                throw new ProyectoOcupadoException(contexto.Proyecto?.Id ?? 0);
            }
            DecisionConcesion decision = decidir(contexto);
            if (decision.Error != null || decision.Nueva == null)
            {
                return decision;
            }
            if (decision.CambiaProyecto)
            {
                int i = Proyectos.FindIndex(p => p.Id == decision.Proyecto.Id);
                Proyectos[i] = decision.Proyecto.Copia();
                Rastro.Add(Tuple.Create(RepositorioProyectos.TABLA_RASTRO_PROYECTO, contexto.Proyecto.Codigo, decision.Proyecto.Codigo));
            }
            decision.Nueva.Id = siguienteConcesion++;
            Concesiones.Add(decision.Nueva.Copia());
            Rastro.Add(Tuple.Create(RepositorioProyectos.TABLA_RASTRO_CONCESION, "(nueva)", decision.Nueva.Id.ToString()));
            return decision;
        }

        public Task<DecisionConcesion> ReservarConcesion(int proyectoId, DateTime desdeApuntes, Func<ContextoConcesion, DecisionConcesion> decidir, string usuario) =>
            Task.FromResult(InsertarConcesion(ContextoConcesion(proyectoId, desdeApuntes), decidir));

        public Task<DecisionConcesion> AdoptarConcesion(int proyectoId, int numeroOrden, Func<ContextoConcesion, DecisionConcesion> decidir, string usuario)
        {
            ContextoConcesion contexto = ContextoConcesion(proyectoId, DateTime.Today);
            contexto.Apunte = Apuntes.FirstOrDefault(a => a.Empresa == contexto.Proyecto?.Empresa && a.NumeroOrden == numeroOrden);
            return Task.FromResult(InsertarConcesion(contexto, decidir));
        }

        public Task BorrarReservaConcesion(int concesionId, string motivo, string usuario)
        {
            Concesiones.RemoveAll(c => c.Id == concesionId && !c.Asiento.HasValue);
            Rastro.Add(Tuple.Create(RepositorioProyectos.TABLA_RASTRO_CONCESION, concesionId.ToString(), "(borrada: " + motivo + ")"));
            return Task.CompletedTask;
        }

        public Task<int?> CompletarConcesion(int concesionId, int asiento, string usuario)
        {
            if (FallaCompletarConcesion)
            {
                throw new InvalidOperationException("Se ha caído la conexión");
            }
            FilaConcesion fila = Concesiones.Single(c => c.Id == concesionId);
            FilaApunteContable apunte = Apuntes.FirstOrDefault(a => a.Empresa == fila.Empresa && a.Asiento == asiento
                && a.Cuenta == ReglaConcesionProyecto.CUENTA_DEUDA && a.Debe == fila.Importe);
            fila.Asiento = asiento;
            fila.NumeroOrdenApunteDeuda = apunte?.NumeroOrden;
            return Task.FromResult(fila.NumeroOrdenApunteDeuda);
        }

        // ---- Corte 2c: coste de la profesora

        public bool HayCostesProfesora { get; set; } = true;
        public bool CosteOcupado { get; set; }
        public List<FilaCosteProfesora> CostesProfesora { get; } = new List<FilaCosteProfesora>();
        public int LecturasContextoCoste { get; private set; }
        private int siguienteCoste = 1;

        /// <summary>Un apunte de nóminas (documento NOMINA) con su delegación, al Debe.</summary>
        public FilaApunteContable ApunteNomina(int orden, string cuenta, decimal debe, string concepto, string delegacion = "ALC", DateTime? fecha = null, string documento = "NOMINA")
        {
            FilaApunteContable a = Apunte(orden, cuenta, debe, 0, "1", fecha ?? new DateTime(2026, 10, 26));
            a.Concepto = concepto;
            a.Documento = documento;
            a.Delegacion = delegacion;
            a.Tercero = null;
            a.TipoTercero = null;
            a.NombreTercero = null;
            return a;
        }

        public Task<bool> CostesProfesoraExisten() => Task.FromResult(HayTablas && HayEjecuciones && HayCostesProfesora);

        public Task<List<FilaCosteProfesora>> LeerCostesProfesora(IList<int> ids) =>
            Task.FromResult(HayCostesProfesora ? CostesProfesora.Where(c => ids.Contains(c.ProyectoId)).Select(c => c.Copia()).ToList() : new List<FilaCosteProfesora>());

        private ContextoCosteProfesora ContextoCoste(string empresa, DateTime mes, IList<int> proyectos, IList<int> ordenesAMano)
        {
            LecturasContextoCoste++;
            DateTime desde = ReglaCosteProfesora.PrimerDiaMes(mes);
            var contexto = new ContextoCosteProfesora();
            contexto.Apuntes = Apuntes.Where(a => a.Empresa == empresa && (
                (a.Fecha >= desde && a.Fecha < desde.AddMonths(1) && (a.Cuenta == ReglaCosteProfesora.CUENTA_SUELDOS || a.Cuenta == ReglaCosteProfesora.CUENTA_SEGURIDAD_SOCIAL)
                    && a.Documento == ReglaCosteProfesora.DOCUMENTO_NOMINA)
                || ordenesAMano.Contains(a.NumeroOrden))).OrderBy(a => a.NumeroOrden).ToList();
            contexto.Imputaciones = Imputaciones.Where(i => i.Empresa == empresa && contexto.Apuntes.Any(a => a.NumeroOrden == i.NumeroOrdenApunte)).ToList();
            foreach (int id in proyectos.Concat(contexto.Imputaciones.Select(i => i.ProyectoId)).Distinct())
            {
                FilaProyecto p = Proyectos.FirstOrDefault(x => x.Id == id);
                if (p != null)
                {
                    contexto.Proyectos[id] = p.Copia();
                }
            }
            contexto.Ejecuciones = Ejecuciones.Where(e => proyectos.Contains(e.ProyectoId)).ToList();
            contexto.Costes = CostesProfesora.Where(c => c.Empresa == empresa && c.Mes == desde).ToList();
            foreach (FilaCosteProfesora c in contexto.Costes)
            {
                c.CodigoProyecto = Proyectos.FirstOrDefault(p => p.Id == c.ProyectoId)?.Codigo;
            }
            return contexto;
        }

        public Task<ContextoCosteProfesora> LeerContextoCosteProfesora(string empresa, DateTime mes, IList<int> proyectos, IList<int> ordenesAMano) =>
            Task.FromResult(ContextoCoste(empresa, mes, proyectos, ordenesAMano));

        public Task<DecisionCosteProfesora> ImputarCostesProfesora(string empresa, DateTime mes, IList<int> proyectos, IList<int> ordenesAMano,
            Func<ContextoCosteProfesora, DecisionCosteProfesora> decidir, string usuario)
        {
            if (CosteOcupado)
            {
                throw new CosteProfesoraOcupadoException(mes);
            }
            ContextoCosteProfesora contexto = ContextoCoste(empresa, mes, proyectos, ordenesAMano);
            DecisionCosteProfesora decision = decidir(contexto);
            if (decision.Error != null)
            {
                return Task.FromResult(decision);
            }
            foreach (KeyValuePair<int, DecisionImputaciones> reparto in decision.Repartos)
            {
                List<FilaImputacion> actuales = contexto.Imputaciones.Where(i => i.NumeroOrdenApunte == reparto.Key).ToList();
                Imputaciones.RemoveAll(i => reparto.Value.IdsABorrar.Contains(i.Id));
                foreach (FilaImputacion f in reparto.Value.Insertar)
                {
                    f.Id = siguienteImputacion++;
                    Imputaciones.Add(f);
                }
                Rastro.Add(Tuple.Create(RepositorioProyectos.TABLA_RASTRO_IMPUTACION,
                    RepositorioProyectos.TextoRastroReparto(empresa, reparto.Key, actuales),
                    RepositorioProyectos.TextoRastroReparto(empresa, reparto.Key, reparto.Value.Resultado)));
            }
            foreach (FilaCosteProfesora viejo in decision.Sustituidos)
            {
                CostesProfesora.RemoveAll(c => c.Id == viejo.Id);
                Rastro.Add(Tuple.Create(ReglaCosteProfesora.TABLA_RASTRO, viejo.Id.ToString(), "(sustituido)"));
            }
            foreach (FilaCosteProfesora nuevo in decision.Nuevos)
            {
                nuevo.Id = siguienteCoste++;
                CostesProfesora.Add(nuevo.Copia());
                Rastro.Add(Tuple.Create(ReglaCosteProfesora.TABLA_RASTRO, "(nuevo)", nuevo.Id.ToString()));
            }
            return Task.FromResult(decision);
        }
    }
}
