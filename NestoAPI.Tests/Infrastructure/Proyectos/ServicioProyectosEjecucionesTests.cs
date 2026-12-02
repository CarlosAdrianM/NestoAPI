using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Infraestructure.Contabilidad;
using NestoAPI.Infraestructure.Proyectos;
using NestoAPI.Models;
using NestoAPI.Models.Proyectos;
using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace NestoAPI.Tests.Infrastructure.Proyectos
{
    /// <summary>NestoAPI#901 corte 2a: contabilizar y adoptar horas ejecutadas con el repositorio en memoria y la contabilidad falsa.</summary>
    [TestClass]
    public class ServicioProyectosEjecucionesTests
    {
        private RepositorioProyectosFalso repositorio;
        private IContabilidadService contabilidad;
        private List<Exception> errores;
        private ServicioProyectos servicio;
        private FilaProyecto curso;
        private List<PreContabilidad> lineasContabilizadas;

        [TestInitialize]
        public void Preparar()
        {
            repositorio = new RepositorioProyectosFalso();
            contabilidad = A.Fake<IContabilidadService>();
            errores = new List<Exception>();
            lineasContabilizadas = null;
            servicio = new ServicioProyectos(repositorio, () => new DateTime(2026, 12, 2, 10, 0, 0), contabilidad, errores.Add);
            curso = repositorio.Proyecto("IMPP0108-9545", desde: new DateTime(2026, 10, 1), hasta: new DateTime(2027, 3, 15));
            curso.PresupuestoIngresos = 45954.00M;
            curso.HorasTotales = 360;
            curso.SesionesTotales = 72;
            curso.Delegacion = "ALC";
            // prdContabilizar: da el asiento 1207400 y deja su apunte de la 74000005 en la contabilidad.
            A.CallTo(() => contabilidad.CrearLineasYContabilizarDiario(A<List<PreContabilidad>>._)).ReturnsLazily((List<PreContabilidad> lineas) =>
            {
                lineasContabilizadas = lineas;
                PreContabilidad ingreso = lineas.Single(l => l.Nº_Cuenta == ReglaEjecucionProyecto.CUENTA_INGRESO_SUBVENCION);
                repositorio.ApunteDelAsiento(7147718, 1207400, ingreso.Haber, ingreso.Fecha);
                return Task.FromResult(1207400);
            });
        }

        private static PeticionEjecucionProyectoDTO Peticion(bool? ensayo, decimal horas = 20, DateTime? fecha = null, bool? confirmar = null) => new PeticionEjecucionProyectoDTO
        {
            Fecha = fecha ?? new DateTime(2026, 10, 31), Horas = horas, Sesiones = 4, Ensayo = ensayo, Confirmar = confirmar
        };

        [TestMethod]
        public async Task Ensayo_NoEscribeNiContabiliza()
        {
            ResultadoProyectos<ResultadoEjecucionProyectoDTO> r = await servicio.ContabilizarEjecucion(curso.Id, Peticion(true), "Carlos");
            Assert.IsTrue(r.Ok, r.Error?.Mensaje);
            Assert.IsTrue(r.Valor.Ensayo);
            Assert.AreEqual(2553.00M, r.Valor.Importe);
            Assert.IsNull(r.Valor.Asiento);
            Assert.IsNull(r.Valor.EjecucionId);
            Assert.AreEqual("52200000", r.Valor.CuentaDebe);
            Assert.AreEqual("74000005", r.Valor.CuentaHaber);
            Assert.AreEqual("ALC", r.Valor.Delegacion);
            Assert.AreEqual(5.56M, r.Valor.PorcentajeEjecutado);
            Assert.AreEqual(45954.00M - 2553.00M, r.Valor.ImportePendiente);
            Assert.AreEqual(0, repositorio.Ejecuciones.Count);
            Assert.AreEqual(0, repositorio.Rastro.Count);
            A.CallTo(() => contabilidad.CrearLineasYContabilizarDiario(A<List<PreContabilidad>>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task EnsayoNull_EsEnsayo()
        {
            ResultadoProyectos<ResultadoEjecucionProyectoDTO> r = await servicio.ContabilizarEjecucion(curso.Id, Peticion(null), "Carlos");
            Assert.IsTrue(r.Valor.Ensayo);
            Assert.AreEqual(0, repositorio.Ejecuciones.Count);
        }

        [TestMethod]
        public void Json_ConfirmarYEnsayoNull_SeLeen()
        {
            PeticionEjecucionProyectoDTO p = JsonConvert.DeserializeObject<PeticionEjecucionProyectoDTO>(
                "{\"Fecha\":\"2026-11-30T00:00:00\",\"Horas\":40,\"Sesiones\":null,\"Concepto\":null,\"Documento\":null,\"Ensayo\":null,\"Confirmar\":null}");
            Assert.IsNull(p.Confirmar);
            Assert.IsNull(p.Ensayo);
            Assert.AreEqual(40M, p.Horas);
        }

        [TestMethod]
        public async Task DeVerdad_ContabilizaGuardaEImputa()
        {
            ResultadoProyectos<ResultadoEjecucionProyectoDTO> r = await servicio.ContabilizarEjecucion(curso.Id, Peticion(false), @"NUEVAVISION\Carlos");
            Assert.IsTrue(r.Ok, r.Error?.Mensaje);
            Assert.IsFalse(r.Valor.Ensayo);
            Assert.AreEqual(1207400, r.Valor.Asiento);
            Assert.AreEqual(0, r.Valor.Avisos.Count, string.Join(" | ", r.Valor.Avisos));

            FilaEjecucion e = repositorio.Ejecuciones.Single();
            Assert.AreEqual(e.Id, r.Valor.EjecucionId);
            Assert.AreEqual(1207400, e.Asiento);
            Assert.AreEqual(7147718, e.NumeroOrdenApunteIngreso);
            Assert.AreEqual(2553.00M, e.Importe);
            Assert.AreEqual(ReglaEjecucionProyecto.ORIGEN_CONTABILIZADA, e.Origen);

            Assert.AreEqual(2, lineasContabilizadas.Count);
            Assert.AreEqual("SUBV_1026", lineasContabilizadas[0].Nº_Documento);

            FilaImputacion imputacion = repositorio.Imputaciones.Single();
            Assert.AreEqual(curso.Id, imputacion.ProyectoId);
            Assert.AreEqual(7147718, imputacion.NumeroOrdenApunte);
            Assert.AreEqual(2553.00M, imputacion.Importe);

            // La ficha del proyecto ya lo cuenta.
            ProyectoDTO ficha = (await servicio.Leer(curso.Id)).Valor;
            Assert.AreEqual(20M, ficha.HorasEjecutadas);
            Assert.AreEqual(2553.00M, ficha.ImporteReconocido);
            Assert.AreEqual(5.56M, ficha.PorcentajeEjecutado);
            Assert.AreEqual(2553.00M, ficha.TotalIngresos);
        }

        [TestMethod]
        public async Task LaContabilizacionFalla_SeBorraLaReserva409()
        {
            A.CallTo(() => contabilidad.CrearLineasYContabilizarDiario(A<List<PreContabilidad>>._))
                .Throws(new Exception("Error al contabilizar el diario", new Exception("Fecha 31/10/2026 no permitida para NUEVAVISION\\Carlos")));
            ResultadoProyectos<ResultadoEjecucionProyectoDTO> r = await servicio.ContabilizarEjecucion(curso.Id, Peticion(false), "Carlos");
            Assert.AreEqual("CONTABILIZACION_FALLIDA", r.Error.Codigo);
            StringAssert.Contains(r.Error.Mensaje, "no permitida");
            Assert.AreEqual(0, repositorio.Ejecuciones.Count);
            Assert.AreEqual(0, repositorio.Imputaciones.Count);
            Assert.AreEqual(1, errores.Count);
        }

        [TestMethod]
        public async Task ContabilidadSinAsiento_TambienSeBorraLaReserva()
        {
            A.CallTo(() => contabilidad.CrearLineasYContabilizarDiario(A<List<PreContabilidad>>._)).Returns(Task.FromResult(0));
            ResultadoProyectos<ResultadoEjecucionProyectoDTO> r = await servicio.ContabilizarEjecucion(curso.Id, Peticion(false), "Carlos");
            Assert.AreEqual("CONTABILIZACION_FALLIDA", r.Error.Codigo);
            Assert.AreEqual(0, repositorio.Ejecuciones.Count);
        }

        [TestMethod]
        public async Task NoSePuedeCompletar_ElAsientoSeQuedaYSeAvisa()
        {
            repositorio.FallaCompletar = true;
            ResultadoProyectos<ResultadoEjecucionProyectoDTO> r = await servicio.ContabilizarEjecucion(curso.Id, Peticion(false), "Carlos");
            Assert.IsTrue(r.Ok);
            Assert.AreEqual(1207400, r.Valor.Asiento);
            Assert.IsTrue(r.Valor.Avisos.Any(a => a.Contains("1207400") && a.Contains("NO lo vuelva a contabilizar")));
            Assert.AreEqual(1, errores.Count);
            Assert.AreEqual(1, repositorio.Ejecuciones.Count, "La reserva no se borra: el asiento existe");
        }

        [TestMethod]
        public async Task Repetida_409_YConfirmada_Pasa()
        {
            Assert.IsTrue((await servicio.ContabilizarEjecucion(curso.Id, Peticion(false), "Carlos")).Ok);
            ResultadoProyectos<ResultadoEjecucionProyectoDTO> repetida = await servicio.ContabilizarEjecucion(curso.Id, Peticion(false), "Carlos");
            Assert.AreEqual("EJECUCION_REPETIDA", repetida.Error.Codigo);
            Assert.AreEqual(1, repositorio.Ejecuciones.Count);
            ResultadoProyectos<ResultadoEjecucionProyectoDTO> ensayoRepetido = await servicio.ContabilizarEjecucion(curso.Id, Peticion(true), "Carlos");
            Assert.AreEqual("EJECUCION_REPETIDA", ensayoRepetido.Error.Codigo);
        }

        [TestMethod]
        public async Task ProyectoOcupado_409()
        {
            repositorio.ProyectoOcupado = true;
            Assert.AreEqual("PROYECTO_OCUPADO", (await servicio.ContabilizarEjecucion(curso.Id, Peticion(false), "Carlos")).Error.Codigo);
        }

        [TestMethod]
        public async Task Adoptar_ElDeOctubre_SinContabilizar_EImputandolo()
        {
            repositorio.ApunteDelAsiento(7147718, 1207400, 2553.00M, new DateTime(2026, 10, 31));
            ResultadoProyectos<ResultadoEjecucionProyectoDTO> r = await servicio.AdoptarEjecucion(curso.Id,
                new PeticionAdoptarEjecucionDTO { NumeroOrdenApunte = 7147718, Horas = 20, Sesiones = 4 }, "Carlos");
            Assert.IsTrue(r.Ok, r.Error?.Mensaje);
            Assert.IsFalse(string.IsNullOrEmpty(r.Valor.Mensaje));
            Assert.AreEqual(0, r.Valor.Avisos.Count, string.Join(" | ", r.Valor.Avisos));
            FilaEjecucion e = repositorio.Ejecuciones.Single();
            Assert.AreEqual(ReglaEjecucionProyecto.ORIGEN_ADOPTADA, e.Origen);
            Assert.AreEqual(1207400, e.Asiento);
            Assert.AreEqual(2553.00M, repositorio.Imputaciones.Single().Importe);
            A.CallTo(() => contabilidad.CrearLineasYContabilizarDiario(A<List<PreContabilidad>>._)).MustNotHaveHappened();

            ResultadoProyectos<ResultadoEjecucionProyectoDTO> otraVez = await servicio.AdoptarEjecucion(curso.Id,
                new PeticionAdoptarEjecucionDTO { NumeroOrdenApunte = 7147718, Horas = 20 }, "Carlos");
            Assert.AreEqual("APUNTE_YA_ADOPTADO", otraVez.Error.Codigo);

            // Noviembre sigue sobre lo adoptado.
            ResultadoProyectos<ResultadoEjecucionProyectoDTO> noviembre = await servicio.ContabilizarEjecucion(curso.Id,
                Peticion(true, 40, new DateTime(2026, 11, 30)), "Carlos");
            Assert.AreEqual(5106.00M, noviembre.Value().Importe);
            Assert.AreEqual(60M, noviembre.Value().HorasAcumuladas);
        }

        [TestMethod]
        public async Task Adoptar_YaImputadoAEsteProyecto_NoDuplica()
        {
            FilaApunteContable apunte = repositorio.ApunteDelAsiento(7147718, 1207400, 2553.00M, new DateTime(2026, 10, 31));
            repositorio.Imputar(curso, apunte, 2553.00M);
            ResultadoProyectos<ResultadoEjecucionProyectoDTO> r = await servicio.AdoptarEjecucion(curso.Id,
                new PeticionAdoptarEjecucionDTO { NumeroOrdenApunte = 7147718, Horas = 20 }, "Carlos");
            Assert.IsTrue(r.Ok);
            Assert.AreEqual(1, repositorio.Imputaciones.Count);
        }

        [TestMethod]
        public async Task Ejecuciones_ElResumen()
        {
            await servicio.ContabilizarEjecucion(curso.Id, Peticion(false), "Carlos");
            EjecucionesProyectoDTO r = (await servicio.Ejecuciones(curso.Id)).Valor;
            Assert.AreEqual("IMPP0108-9545", r.Codigo);
            Assert.AreEqual(20M, r.HorasEjecutadas);
            Assert.AreEqual(340M, r.HorasPendientes);
            Assert.AreEqual(2553.00M, r.ImporteReconocido);
            Assert.AreEqual(43401.00M, r.ImportePendiente);
            Assert.AreEqual(1207400, r.Ejecuciones.Single().Asiento);
            Assert.AreEqual(TipoErrorProyecto.NoExiste, (await servicio.Ejecuciones(99)).Error.Tipo);
        }

        [TestMethod]
        public async Task SinElScript_503EnLoNuevo_YLoDemasIgual()
        {
            repositorio.HayEjecuciones = false;
            Assert.AreEqual("SIN_TABLA", (await servicio.Ejecuciones(curso.Id)).Error.Codigo);
            Assert.AreEqual(ServicioProyectos.MENSAJE_SIN_TABLA_EJECUCIONES, (await servicio.ContabilizarEjecucion(curso.Id, Peticion(true), "C")).Error.Mensaje);
            Assert.AreEqual(TipoErrorProyecto.SinTabla, (await servicio.AdoptarEjecucion(curso.Id, new PeticionAdoptarEjecucionDTO { NumeroOrdenApunte = 1, Horas = 1 }, "C")).Error.Tipo);
            Assert.IsTrue((await servicio.Listar("1", true, null, null)).Ok);
            ProyectoDTO ficha = (await servicio.Leer(curso.Id)).Valor;
            Assert.AreEqual(0M, ficha.HorasEjecutadas);
            Assert.IsTrue((await servicio.Crear(new DatosProyecto { Codigo = "OTRO", Nombre = "Otro", Tipo = "Otro", FechaDesde = new DateTime(2026, 1, 1) }, "C")).Ok);
        }

        [TestMethod]
        public async Task Put_HorasNullNoBorra_YLosDeSoloLecturaSeIgnoran()
        {
            // El PUT de Nesto manda también lo de solo lectura (y campos suyos que no existen aquí): se ignoran.
            ProyectoDTO dto = JsonConvert.DeserializeObject<ProyectoDTO>(
                "{\"Codigo\":\"IMPP0108-9545\",\"Nombre\":\"Curso\",\"Tipo\":\"CursoSEPE\",\"FechaDesde\":\"2026-10-01T00:00:00\"," +
                "\"PresupuestoIngresos\":45954,\"HorasTotales\":null,\"SesionesTotales\":null,\"Delegacion\":null," +
                "\"HorasEjecutadas\":999,\"ImporteReconocido\":999,\"PorcentajeEjecutado\":50,\"TextoEjecutado\":\"x\",\"TieneHoras\":true}");
            var datos = new DatosProyecto
            {
                Codigo = dto.Codigo, Nombre = dto.Nombre, Tipo = dto.Tipo, FechaDesde = dto.FechaDesde, PresupuestoIngresos = dto.PresupuestoIngresos,
                HorasTotales = dto.HorasTotales, SesionesTotales = dto.SesionesTotales, Delegacion = dto.Delegacion
            };
            ResultadoProyectos<ProyectoDTO> r = await servicio.Modificar(curso.Id, datos, "Carlos");
            Assert.IsTrue(r.Ok, r.Error?.Mensaje);
            Assert.AreEqual(360M, r.Valor.HorasTotales);
            Assert.AreEqual(72, r.Valor.SesionesTotales);
            Assert.AreEqual("ALC", r.Valor.Delegacion);
            Assert.AreEqual(0M, r.Valor.HorasEjecutadas);

            datos.HorasTotales = 400;
            datos.Delegacion = "rei";
            ResultadoProyectos<ProyectoDTO> cambiado = await servicio.Modificar(curso.Id, datos, "Carlos");
            Assert.AreEqual(400M, cambiado.Valor.HorasTotales);
            Assert.AreEqual("REI", cambiado.Valor.Delegacion);
        }

        [TestMethod]
        public async Task Crear_HorasYDelegacionMalas_400()
        {
            var datos = new DatosProyecto { Codigo = "N1", Nombre = "N", Tipo = "CursoSEPE", FechaDesde = new DateTime(2026, 1, 1), HorasTotales = 0, Delegacion = "ALCA" };
            ResultadoProyectos<ProyectoDTO> r = await servicio.Crear(datos, "C");
            Assert.AreEqual(TipoErrorProyecto.Invalido, r.Error.Tipo);
            StringAssert.Contains(r.Error.Mensaje, "horas totales");
            StringAssert.Contains(r.Error.Mensaje, "delegación");
        }

        [TestMethod]
        public async Task DocumentoLargo_400()
        {
            PeticionEjecucionProyectoDTO p = Peticion(true);
            p.Documento = "SUBV_10261X";
            Assert.AreEqual(TipoErrorProyecto.Invalido, (await servicio.ContabilizarEjecucion(curso.Id, p, "C")).Error.Tipo);
        }
    }

    internal static class ResultadoProyectosExtensiones
    {
        public static T Value<T>(this ResultadoProyectos<T> r)
        {
            Assert.IsTrue(r.Ok, r.Error?.Mensaje);
            return r.Valor;
        }
    }
}
