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
    /// <summary>NestoAPI#901 corte 2b: registrar, contabilizar y adoptar la concesión con el repositorio en memoria y la contabilidad falsa.</summary>
    [TestClass]
    public class ServicioProyectosConcesionTests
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
            servicio = new ServicioProyectos(repositorio, () => new DateTime(2026, 12, 3, 10, 0, 0), contabilidad, errores.Add);
            curso = repositorio.Proyecto("IMPE0210-9547", producto: "IMPE0210", desde: new DateTime(2027, 1, 11), hasta: new DateTime(2027, 6, 30));
            // prdContabilizar: da el asiento 1300000 y deja su apunte de la 47080001 en la contabilidad.
            A.CallTo(() => contabilidad.CrearLineasYContabilizarDiario(A<List<PreContabilidad>>._)).ReturnsLazily((List<PreContabilidad> lineas) =>
            {
                lineasContabilizadas = lineas;
                PreContabilidad deuda = lineas.Single(l => l.Nº_Cuenta == ReglaConcesionProyecto.CUENTA_DEUDA);
                FilaApunteContable a = repositorio.Apunte(7200001, deuda.Nº_Cuenta, deuda.Debe, 0, "1", deuda.Fecha);
                a.Asiento = 1300000;
                a.Documento = deuda.Nº_Documento;
                a.Concepto = deuda.Concepto;
                return Task.FromResult(1300000);
            });
        }

        private static PeticionConcesionProyectoDTO Peticion(bool? ensayo, decimal importe = 81315.00M) => new PeticionConcesionProyectoDTO
        {
            Expediente = "2026/9547",
            Fecha = new DateTime(2026, 12, 3),
            Importe = importe,
            HorasTotales = 650,
            SesionesTotales = 130,
            Ensayo = ensayo
        };

        [TestMethod]
        public async Task Ensayo_DevuelveElAsientoSinEscribirNada()
        {
            ResultadoProyectos<ResultadoConcesionProyectoDTO> r = await servicio.RegistrarConcesion(curso.Id, Peticion(true), "Carlos");

            Assert.IsTrue(r.Ok, r.Error?.Mensaje);
            Assert.IsTrue(r.Valor.Ensayo);
            Assert.IsNull(r.Valor.Asiento);
            Assert.IsNull(r.Valor.ConcesionId);
            Assert.AreEqual(2, r.Valor.Lineas.Count);
            Assert.AreEqual("47080001", r.Valor.Lineas[0].Cuenta);
            Assert.AreEqual(81315.00M, r.Valor.Lineas[0].Debe);
            Assert.AreEqual("52200000", r.Valor.Lineas[1].Cuenta);
            Assert.AreEqual(81315.00M, r.Valor.Lineas[1].Haber);
            Assert.AreEqual("MPE0210", r.Valor.Documento);
            Assert.AreEqual("ALC", r.Valor.Delegacion);
            Assert.IsTrue(r.Valor.CambiaProyecto);
            StringAssert.Contains(r.Valor.Mensaje, "No se ha escrito nada");
            Assert.AreEqual(0, repositorio.Concesiones.Count);
            Assert.AreEqual(0, repositorio.Rastro.Count);
            Assert.IsNull(repositorio.Proyectos.Single().PresupuestoIngresos);
            Assert.AreEqual(new DateTime(2025, 1, 1), repositorio.UltimoDesdeApuntes);
            A.CallTo(() => contabilidad.CrearLineasYContabilizarDiario(A<List<PreContabilidad>>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task EnsayoNull_EsEnsayo()
        {
            ResultadoProyectos<ResultadoConcesionProyectoDTO> r = await servicio.RegistrarConcesion(curso.Id, Peticion(null), "Carlos");
            Assert.IsTrue(r.Valor.Ensayo);
            Assert.AreEqual(0, repositorio.Concesiones.Count);
            PeticionConcesionProyectoDTO p = JsonConvert.DeserializeObject<PeticionConcesionProyectoDTO>("{\"Expediente\":\"2026/9547\",\"Ensayo\":null,\"Confirmar\":null}");
            Assert.IsNull(p.Ensayo);
            Assert.IsNull(p.Confirmar);
        }

        [TestMethod]
        public async Task DeVerdad_ContabilizaGuardaYCambiaElProyecto()
        {
            ResultadoProyectos<ResultadoConcesionProyectoDTO> r = await servicio.RegistrarConcesion(curso.Id, Peticion(false), @"NUEVAVISION\Carlos");

            Assert.IsTrue(r.Ok, r.Error?.Mensaje);
            Assert.IsFalse(r.Valor.Ensayo);
            Assert.AreEqual(1300000, r.Valor.Asiento);
            Assert.IsFalse(r.Valor.Avisos.Any(a => a.Contains("Informática")), string.Join(" | ", r.Valor.Avisos));

            FilaConcesion c = repositorio.Concesiones.Single();
            Assert.AreEqual(c.Id, r.Valor.ConcesionId);
            Assert.AreEqual(1300000, c.Asiento);
            Assert.AreEqual(7200001, c.NumeroOrdenApunteDeuda);
            Assert.AreEqual("2026/9547", c.Expediente);

            Assert.AreEqual(2, lineasContabilizadas.Count);
            Assert.IsTrue(lineasContabilizadas.All(l => l.Usuario == @"NUEVAVISION\Carlos" && l.Diario == ReglaEjecucionProyecto.DIARIO));

            FilaProyecto p = repositorio.Proyectos.Single();
            Assert.AreEqual(81315.00M, p.PresupuestoIngresos);
            Assert.AreEqual(650M, p.HorasTotales);
            Assert.AreEqual(130, p.SesionesTotales);

            // La ficha y el GET de la concesión lo enseñan, con lo que queda por ejecutar y por cobrar.
            ProyectoDTO ficha = (await servicio.Leer(curso.Id)).Valor;
            Assert.AreEqual("2026/9547", ficha.Expediente);
            Assert.AreEqual(81315.00M, ficha.ImporteConcedido);
            Assert.AreEqual(1300000, ficha.AsientoConcesion);
            Assert.AreEqual(81315.00M, ficha.PendienteEjecutar);
            Assert.AreEqual(0M, ficha.Cobrado);
            Assert.AreEqual(81315.00M, ficha.PendienteCobrar);

            // Cobra el anticipo (documento = expediente) y ejecuta unas horas: los pendientes bajan.
            repositorio.Apunte(7200002, "47080001", 0, 20328.75M, "1", new DateTime(2027, 1, 20)).Documento = "2026/9547";
            repositorio.Ejecuciones.Add(new FilaEjecucion { Id = 1, ProyectoId = curso.Id, Empresa = "1", Fecha = new DateTime(2027, 1, 31), Horas = 65, Importe = 8131.50M, Asiento = 2 });
            ConcesionProyectoDTO concesion = (await servicio.Concesion(curso.Id)).Valor;
            Assert.IsTrue(concesion.Registrada);
            Assert.AreEqual(81315.00M - 8131.50M, concesion.PendienteEjecutar);
            Assert.AreEqual(20328.75M, concesion.Cobrado);
            Assert.AreEqual(81315.00M - 20328.75M, concesion.PendienteCobrar);
            Assert.AreEqual(1, concesion.Cobros.Count);
        }

        [TestMethod]
        public async Task Repetida_NoDuplicaElAsiento()
        {
            await servicio.RegistrarConcesion(curso.Id, Peticion(false), "Carlos");
            int rastro = repositorio.Rastro.Count;

            ResultadoProyectos<ResultadoConcesionProyectoDTO> otra = await servicio.RegistrarConcesion(curso.Id, Peticion(false), "Carlos");
            ResultadoProyectos<ResultadoConcesionProyectoDTO> ensayo = await servicio.RegistrarConcesion(curso.Id, Peticion(true), "Carlos");

            Assert.IsTrue(otra.Ok, otra.Error?.Mensaje);
            Assert.IsTrue(otra.Valor.YaRegistrada);
            Assert.AreEqual(1300000, otra.Valor.Asiento);
            Assert.AreEqual(0, otra.Valor.Lineas.Count);
            StringAssert.Contains(otra.Valor.Mensaje, "ya estaba registrada");
            Assert.IsTrue(ensayo.Valor.YaRegistrada);
            Assert.AreEqual(1, repositorio.Concesiones.Count);
            Assert.AreEqual(rastro, repositorio.Rastro.Count);
            A.CallTo(() => contabilidad.CrearLineasYContabilizarDiario(A<List<PreContabilidad>>._)).MustHaveHappenedOnceExactly();

            // Con otro importe ya no es la misma: 409.
            ResultadoProyectos<ResultadoConcesionProyectoDTO> distinta = await servicio.RegistrarConcesion(curso.Id, Peticion(false, 80000M), "Carlos");
            Assert.AreEqual("CONCESION_YA_REGISTRADA", distinta.Error.Codigo);
        }

        [TestMethod]
        public async Task OtroProyectoConElMismoExpediente_409()
        {
            await servicio.RegistrarConcesion(curso.Id, Peticion(false), "Carlos");
            FilaProyecto otro = repositorio.Proyecto("IMPE0210-9548", producto: "IMPE0210");
            ResultadoProyectos<ResultadoConcesionProyectoDTO> r = await servicio.RegistrarConcesion(otro.Id, Peticion(false), "Carlos");
            Assert.AreEqual("EXPEDIENTE_REPETIDO", r.Error.Codigo);
        }

        [TestMethod]
        public async Task SiFallaLaContabilizacion_BorraLaReserva_409()
        {
            A.CallTo(() => contabilidad.CrearLineasYContabilizarDiario(A<List<PreContabilidad>>._))
                .Throws(new InvalidOperationException("La fecha no está dentro del ejercicio"));

            ResultadoProyectos<ResultadoConcesionProyectoDTO> r = await servicio.RegistrarConcesion(curso.Id, Peticion(false), "Carlos");

            Assert.AreEqual("CONTABILIZACION_FALLIDA", r.Error.Codigo);
            StringAssert.Contains(r.Error.Mensaje, "La fecha no está dentro del ejercicio");
            StringAssert.Contains(r.Error.Mensaje, "los datos del proyecto sí se han guardado");
            Assert.AreEqual(0, repositorio.Concesiones.Count);
            Assert.AreEqual(1, errores.Count);
        }

        [TestMethod]
        public async Task SiFallaCompletar_ElAsientoSeQuedaYAvisa()
        {
            repositorio.FallaCompletarConcesion = true;
            ResultadoProyectos<ResultadoConcesionProyectoDTO> r = await servicio.RegistrarConcesion(curso.Id, Peticion(false), "Carlos");
            Assert.IsTrue(r.Ok);
            Assert.AreEqual(1300000, r.Valor.Asiento);
            Assert.IsTrue(r.Valor.Avisos.Any(a => a.Contains("NO lo vuelva a contabilizar")));
            Assert.AreEqual(1, errores.Count);
        }

        [TestMethod]
        public async Task ConcesionAManoSinAdoptar_409_YAdoptarla()
        {
            FilaApunteContable aMano = repositorio.Apunte(7100001, "47080001", 81315.00M, 0, "1", new DateTime(2026, 7, 15));
            aMano.Documento = "MPE0210";
            aMano.Asiento = 1100001;

            ResultadoProyectos<ResultadoConcesionProyectoDTO> r = await servicio.RegistrarConcesion(curso.Id, Peticion(true), "Carlos");
            Assert.AreEqual("CONCESION_A_MANO", r.Error.Codigo);

            ResultadoProyectos<ResultadoConcesionProyectoDTO> adoptada = await servicio.AdoptarConcesion(curso.Id,
                new PeticionAdoptarConcesionDTO { NumeroOrdenApunte = 7100001, Expediente = "2026/9547" }, "Carlos");
            Assert.IsTrue(adoptada.Ok, adoptada.Error?.Mensaje);
            Assert.AreEqual(1100001, adoptada.Valor.Asiento);
            Assert.AreEqual(ReglaConcesionProyecto.ORIGEN_ADOPTADA, adoptada.Valor.Origen);
            Assert.AreEqual(0, adoptada.Valor.Lineas.Count);
            StringAssert.Contains(adoptada.Valor.Mensaje, "No se ha contabilizado nada");
            Assert.AreEqual(7100001, repositorio.Concesiones.Single().NumeroOrdenApunteDeuda);

            ResultadoProyectos<ResultadoConcesionProyectoDTO> otraVez = await servicio.AdoptarConcesion(curso.Id,
                new PeticionAdoptarConcesionDTO { NumeroOrdenApunte = 7100001, Expediente = "2026/9547" }, "Carlos");
            Assert.IsTrue(otraVez.Valor.YaRegistrada);
            Assert.AreEqual(1, repositorio.Concesiones.Count);
            A.CallTo(() => contabilidad.CrearLineasYContabilizarDiario(A<List<PreContabilidad>>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task SinScript_503_YLaFichaSigueIgual()
        {
            repositorio.HayConcesiones = false;
            ResultadoProyectos<ResultadoConcesionProyectoDTO> r = await servicio.RegistrarConcesion(curso.Id, Peticion(true), "Carlos");
            Assert.AreEqual(TipoErrorProyecto.SinTabla, r.Error.Tipo);
            StringAssert.Contains(r.Error.Mensaje, "Issue901c_ProyectosConcesiones.sql");
            Assert.AreEqual(TipoErrorProyecto.SinTabla, (await servicio.Concesion(curso.Id)).Error.Tipo);
            Assert.AreEqual(TipoErrorProyecto.SinTabla, (await servicio.AdoptarConcesion(curso.Id, new PeticionAdoptarConcesionDTO { NumeroOrdenApunte = 1 }, "C")).Error.Tipo);
            ProyectoDTO ficha = (await servicio.Leer(curso.Id)).Valor;
            Assert.IsNull(ficha.Expediente);
            Assert.IsNull(ficha.PendienteCobrar);
        }

        [TestMethod]
        public async Task SinCuerpo_400_YProyectoQueNoExiste_404()
        {
            Assert.AreEqual(TipoErrorProyecto.Invalido, (await servicio.RegistrarConcesion(curso.Id, null, "C")).Error.Tipo);
            Assert.AreEqual(TipoErrorProyecto.NoExiste, (await servicio.RegistrarConcesion(99, Peticion(true), "C")).Error.Tipo);
            Assert.AreEqual(TipoErrorProyecto.NoExiste, (await servicio.Concesion(99)).Error.Tipo);
            Assert.AreEqual(TipoErrorProyecto.Invalido, (await servicio.AdoptarConcesion(curso.Id, null, "C")).Error.Tipo);
        }
    }
}
