using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Infraestructure.Proyectos;
using NestoAPI.Models.Proyectos;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace NestoAPI.Tests.Infrastructure.Proyectos
{
    /// <summary>NestoAPI#901 corte 2c: el servicio del coste de la profesora con el repositorio en memoria.</summary>
    [TestClass]
    public class ServicioProyectosCostesProfesoraTests
    {
        private RepositorioProyectosFalso repositorio;
        private ServicioProyectos servicio;
        private FilaProyecto curso;

        [TestInitialize]
        public void Preparar()
        {
            repositorio = new RepositorioProyectosFalso();
            servicio = new ServicioProyectos(repositorio, () => new DateTime(2026, 12, 9, 10, 0, 0));
            curso = repositorio.Proyecto("IMPP0108-9545", producto: "IMPP0108", desde: new DateTime(2026, 9, 1));
            curso.Profesora = "Eva";
            repositorio.Ejecuciones.Add(new FilaEjecucion { Id = 1, ProyectoId = curso.Id, Empresa = "1", Fecha = new DateTime(2026, 10, 31), Horas = 20, Importe = 2553M });
            repositorio.Ejecuciones.Add(new FilaEjecucion { Id = 2, ProyectoId = curso.Id, Empresa = "1", Fecha = new DateTime(2026, 11, 30), Horas = 60, Importe = 7659M });
            repositorio.ApunteNomina(7154634, "64000000", 6074.82M, "Haberes del Personal (Alcobendas)");
            repositorio.ApunteNomina(7154646, "64000000", 1082.01M, "Prorrata Mes s (Alcobendas)");
            repositorio.ApunteNomina(7154636, "64200000", 761.30M, "Coste SS empresa (Alcobendas)");
        }

        private PeticionCosteProfesoraDTO Peticion(bool? ensayo) => new PeticionCosteProfesoraDTO
        {
            Mes = new DateTime(2026, 10, 1),
            CosteCargoEmpresa = 2153.51M,
            CosteSSEmpresa = 587.41M,
            Prorrata = 261.02M,
            HorasTrabajadas = 143,
            Proyectos = new List<ProyectoCosteProfesoraPedidoDTO> { new ProyectoCosteProfesoraPedidoDTO { ProyectoId = curso.Id } },
            Ensayo = ensayo
        };

        [TestMethod]
        public async Task Ensayo_PorDefectoYConNull_NoEscribeNada()
        {
            foreach (bool? ensayo in new bool?[] { true, null })
            {
                ResultadoProyectos<ResultadoCosteProfesoraDTO> r = await servicio.ImputarCosteProfesora(Peticion(ensayo), "Carlos");

                Assert.IsTrue(r.Ok, r.Error?.Mensaje);
                Assert.IsTrue(r.Valor.Ensayo);
                Assert.AreEqual(337.70M, r.Valor.Total);
                Assert.AreEqual(3, r.Valor.Apuntes.Count);
                StringAssert.Contains(r.Valor.Mensaje, "No se ha escrito nada");
                StringAssert.Contains(r.Valor.Mensaje, "219,03 € al apunte 7154634 (Sueldo)");
            }
            Assert.IsTrue(new PeticionCosteProfesoraDTO().Ensayo == true, "Sin decir nada, ensayo");
            Assert.AreEqual(0, repositorio.Imputaciones.Count);
            Assert.AreEqual(0, repositorio.CostesProfesora.Count);
            Assert.AreEqual(0, repositorio.Rastro.Count);
        }

        [TestMethod]
        public async Task DeVerdad_ImputaLosTresApuntes_RegistraElCoste_YDejaRastro()
        {
            ResultadoProyectos<ResultadoCosteProfesoraDTO> r = await servicio.ImputarCosteProfesora(Peticion(false), "Carlos");

            Assert.IsTrue(r.Ok, r.Error?.Mensaje);
            Assert.IsFalse(r.Valor.Ensayo);
            StringAssert.StartsWith(r.Valor.Mensaje, "Imputados 337,70 €");
            Assert.AreEqual(3, repositorio.Imputaciones.Count);
            Assert.AreEqual(337.70M, repositorio.Imputaciones.Sum(i => i.Importe));
            Assert.IsTrue(repositorio.Imputaciones.All(i => i.ProyectoId == curso.Id && i.Usuario == "Carlos"));
            FilaCosteProfesora coste = repositorio.CostesProfesora.Single();
            Assert.AreEqual("Eva", coste.Profesora);
            Assert.AreEqual(20M, coste.HorasCurso);
            Assert.AreEqual(3, repositorio.Rastro.Count(t => t.Item1 == RepositorioProyectos.TABLA_RASTRO_IMPUTACION));
            Assert.AreEqual(1, repositorio.Rastro.Count(t => t.Item1 == ReglaCosteProfesora.TABLA_RASTRO));

            // La segunda vez: 409 sin escribir nada más.
            ResultadoProyectos<ResultadoCosteProfesoraDTO> otra = await servicio.ImputarCosteProfesora(Peticion(false), "Carlos");
            Assert.AreEqual("COSTE_YA_IMPUTADO", otra.Error?.Codigo);
            Assert.AreEqual(3, repositorio.Imputaciones.Count);
            Assert.AreEqual(1, repositorio.CostesProfesora.Count);

            // Sustituir con otras horas: la imputación queda con lo nuevo, no suma.
            PeticionCosteProfesoraDTO sustituir = Peticion(false);
            sustituir.Sustituir = true;
            sustituir.Proyectos[0].HorasCurso = 10;
            ResultadoProyectos<ResultadoCosteProfesoraDTO> cambiado = await servicio.ImputarCosteProfesora(sustituir, "Carlos");
            Assert.IsTrue(cambiado.Ok, cambiado.Error?.Mensaje);
            Assert.AreEqual(ReglaCosteProfesora.Repartir(2153.51M, 587.41M, 261.02M, 143, 10).Total, repositorio.Imputaciones.Sum(i => i.Importe));
            Assert.AreEqual(10M, repositorio.CostesProfesora.Single().HorasCurso);
            StringAssert.Contains(cambiado.Valor.Mensaje, "sustituye");
        }

        [TestMethod]
        public async Task Noviembre_ConLaRutaDelProyectoYSinLista_UsaLasHorasDeSusEjecuciones()
        {
            repositorio.ApunteNomina(7160001, "64000000", 6000M, "Haberes del Personal (Alcobendas)", fecha: new DateTime(2026, 11, 26));
            repositorio.ApunteNomina(7160002, "64000000", 1000M, "Prorrata Mes s (Alcobendas)", fecha: new DateTime(2026, 11, 26));
            repositorio.ApunteNomina(7160003, "64200000", 800M, "Coste SS empresa (Alcobendas)", fecha: new DateTime(2026, 11, 26));
            var peticion = new PeticionCosteProfesoraDTO
            {
                Mes = new DateTime(2026, 11, 20),
                CosteCargoEmpresa = 2153.51M,
                CosteSSEmpresa = 587.41M,
                Prorrata = 261.02M,
                HorasTrabajadas = 132,
                Proyectos = null
            };

            ResultadoProyectos<ResultadoCosteProfesoraDTO> r = await servicio.ImputarCosteProfesora(peticion, "Carlos", curso.Id);

            Assert.IsTrue(r.Ok, r.Error?.Mensaje);
            Assert.AreEqual(1097.51M, r.Valor.Total);
            Assert.AreEqual(60M, r.Valor.Proyectos.Single().HorasCurso);
            Assert.AreEqual(711.86M, r.Valor.Apuntes.Single(a => a.Parte == "Sueldo").Importe);
            Assert.AreEqual(118.65M, r.Valor.Apuntes.Single(a => a.Parte == "Prorrata").Importe);
            Assert.AreEqual(267.00M, r.Valor.Apuntes.Single(a => a.Parte == "SS").Importe);
        }

        [TestMethod]
        public async Task RutaConOtroProyectoEnLaLista_400()
        {
            ResultadoProyectos<ResultadoCosteProfesoraDTO> r = await servicio.ImputarCosteProfesora(Peticion(true), "Carlos", 99);
            Assert.AreEqual(TipoErrorProyecto.Invalido, r.Error?.Tipo);
        }

        [TestMethod]
        public async Task SinScript503_SinMes400_SinPeticion400()
        {
            repositorio.HayCostesProfesora = false;
            Assert.AreEqual(TipoErrorProyecto.SinTabla, (await servicio.ImputarCosteProfesora(Peticion(true), "Carlos")).Error?.Tipo);
            Assert.AreEqual(TipoErrorProyecto.SinTabla, (await servicio.CostesProfesora(curso.Id)).Error?.Tipo);
            StringAssert.Contains((await servicio.CostesProfesora(curso.Id)).Error.Mensaje, "Issue901d_ProyectosCostesProfesora.sql");
            repositorio.HayCostesProfesora = true;
            PeticionCosteProfesoraDTO sinMes = Peticion(true);
            sinMes.Mes = null;
            Assert.AreEqual(TipoErrorProyecto.Invalido, (await servicio.ImputarCosteProfesora(sinMes, "Carlos")).Error?.Tipo);
            Assert.AreEqual(TipoErrorProyecto.Invalido, (await servicio.ImputarCosteProfesora(null, "Carlos")).Error?.Tipo);
        }

        [TestMethod]
        public async Task OtraPersonaALaVez_409()
        {
            repositorio.CosteOcupado = true;
            Assert.AreEqual("COSTE_OCUPADO", (await servicio.ImputarCosteProfesora(Peticion(false), "Carlos")).Error?.Codigo);
        }

        [TestMethod]
        public async Task Get_LoRegistradoYLasHorasPorMes()
        {
            await servicio.ImputarCosteProfesora(Peticion(false), "Carlos");

            ResultadoProyectos<CostesProfesoraProyectoDTO> r = await servicio.CostesProfesora(curso.Id);

            Assert.IsTrue(r.Ok, r.Error?.Mensaje);
            Assert.AreEqual("Eva", r.Valor.Profesora);
            Assert.AreEqual("ALC", r.Valor.DelegacionProfesora);
            Assert.AreEqual(337.70M, r.Valor.TotalImputado);
            CosteProfesoraDTO coste = r.Valor.Costes.Single();
            Assert.AreEqual(16.8848M, coste.CosteHora);
            Assert.AreEqual(219.03M, coste.ImporteSueldo);
            CollectionAssert.AreEqual(new[] { new DateTime(2026, 10, 1), new DateTime(2026, 11, 1) }, r.Valor.HorasPorMes.Select(h => h.Mes).ToList());
            CollectionAssert.AreEqual(new[] { 20M, 60M }, r.Valor.HorasPorMes.Select(h => h.Horas).ToList());
            Assert.AreEqual(TipoErrorProyecto.NoExiste, (await servicio.CostesProfesora(99)).Error?.Tipo);
        }

        [TestMethod]
        public async Task ProyectoDTO_LlevaLaProfesora()
        {
            curso.DelegacionProfesora = "ALG";
            ProyectoDTO dto = (await servicio.Leer(curso.Id)).Valor;
            Assert.AreEqual("Eva", dto.Profesora);
            Assert.AreEqual("ALG", dto.DelegacionProfesora);
        }

        [TestMethod]
        public async Task Crear_ConProfesoraVacia_LaDejaSinPoner()
        {
            ResultadoProyectos<ProyectoDTO> r = await servicio.Crear(new DatosProyecto
            {
                Codigo = "IMPE0210-9547",
                Nombre = "Curso",
                Tipo = "CursoSEPE",
                FechaDesde = new DateTime(2027, 1, 11),
                Profesora = "",
                DelegacionProfesora = "alc"
            }, "Carlos");

            Assert.IsTrue(r.Ok, r.Error?.Mensaje);
            Assert.IsNull(r.Valor.Profesora);
            Assert.AreEqual("ALC", r.Valor.DelegacionProfesora);
        }
    }
}
