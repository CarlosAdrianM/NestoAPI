using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Infraestructure.Proyectos;
using NestoAPI.Models.Proyectos;
using System;
using System.Collections.Generic;
using System.Linq;

namespace NestoAPI.Tests.Infrastructure.Proyectos
{
    /// <summary>NestoAPI#901 corte 2c: LA REGLA del coste de la profesora (cálculo, apuntes, repetidos y reparto).</summary>
    [TestClass]
    public class ReglaCosteProfesoraTests
    {
        private static readonly DateTime AHORA = new DateTime(2026, 12, 9, 10, 0, 0);
        private RepositorioProyectosFalso repositorio;
        private FilaProyecto curso;
        private FilaApunteContable sueldo;
        private FilaApunteContable prorrata;
        private FilaApunteContable ss;

        [TestInitialize]
        public void Preparar()
        {
            repositorio = new RepositorioProyectosFalso();
            curso = repositorio.Proyecto("IMPP0108-9545", producto: "IMPP0108", desde: new DateTime(2026, 9, 1), hasta: new DateTime(2027, 3, 31));
            curso.Profesora = "Eva";
            curso.Delegacion = "ALC";
            curso.HorasTotales = 360;
            repositorio.Ejecuciones.Add(new FilaEjecucion { Id = 1, ProyectoId = curso.Id, Empresa = "1", Fecha = new DateTime(2026, 10, 31), Horas = 20, Importe = 2553M, Asiento = 1207400 });
            // Los de octubre de 2026 en ALC, como los de verdad.
            sueldo = repositorio.ApunteNomina(7154634, "64000000", 6074.82M, "Haberes del Personal (Alcobendas)");
            prorrata = repositorio.ApunteNomina(7154646, "64000000", 1082.01M, "Prorrata Mes s (Alcobendas)");
            ss = repositorio.ApunteNomina(7154636, "64200000", 761.30M, "Coste SS empresa (Alcobendas)");
            // Los de Algete, que no se tocan.
            repositorio.ApunteNomina(7154700, "64000000", 9000M, "Haberes del Personal (Algete)", "ALG");
            repositorio.ApunteNomina(7154701, "64200000", 2500M, "Coste SS empresa (Algete)", "ALG");
        }

        private static PeticionCosteProfesora Octubre(int proyectoId, decimal? horas = null) => new PeticionCosteProfesora
        {
            Mes = new DateTime(2026, 10, 15),
            CosteCargoEmpresa = 2153.51M,
            CosteSSEmpresa = 587.41M,
            Prorrata = 261.02M,
            HorasTrabajadas = 143,
            Proyectos = new List<ProyectoCostePedido> { new ProyectoCostePedido { ProyectoId = proyectoId, HorasCurso = horas } }
        };

        private DecisionCosteProfesora Decidir(PeticionCosteProfesora p, bool ensayo = false)
        {
            ContextoCosteProfesora contexto = repositorio.LeerContextoCosteProfesora("1", p.Mes ?? AHORA, p.Proyectos.Select(x => x.ProyectoId).ToList(), p.OrdenesAMano()).Result;
            return ReglaCosteProfesora.Decidir(contexto, p, "Carlos", AHORA, ensayo);
        }

        // ---------------------------------------------------------------- Cálculo

        [TestMethod]
        public void Repartir_Octubre_20HorasDe143_Son337con70()
        {
            RepartoCalculado r = ReglaCosteProfesora.Repartir(2153.51M, 587.41M, 261.02M, 143, 20);
            Assert.AreEqual(219.03M, r.Sueldo);
            Assert.AreEqual(36.51M, r.Prorrata);
            Assert.AreEqual(82.16M, r.SS);
            Assert.AreEqual(337.70M, r.Total);
        }

        [TestMethod]
        public void Repartir_Noviembre_60HorasDe132_Son1097con51()
        {
            RepartoCalculado r = ReglaCosteProfesora.Repartir(2153.51M, 587.41M, 261.02M, 132, 60);
            Assert.AreEqual(711.86M, r.Sueldo);
            Assert.AreEqual(118.65M, r.Prorrata);
            Assert.AreEqual(267.00M, r.SS);
            Assert.AreEqual(1097.51M, r.Total);
        }

        [TestMethod]
        public void Repartir_PorHorasSinProrrata_TodasLasHorasAlCurso()
        {
            RepartoCalculado r = ReglaCosteProfesora.Repartir(2200.28M, 550.28M, 0, 55, 55);
            Assert.AreEqual(1650.00M, r.Sueldo);
            Assert.AreEqual(0M, r.Prorrata);
            Assert.AreEqual(550.28M, r.SS);
            Assert.AreEqual(2200.28M, r.Total);
        }

        [TestMethod]
        public void Repartir_ElCentimoQueFaltaVaAlSueldo_YLaSumaEsElTotalRedondeado()
        {
            // 100/3 de cada: 33,33 + 33,33 + 33,33 = 99,99, pero el total es ROUND(300/3) = 100,00.
            RepartoCalculado r = ReglaCosteProfesora.Repartir(200M, 100M, 100M, 3, 1);
            Assert.AreEqual(100.00M, r.Total);
            Assert.AreEqual(33.34M, r.Sueldo);
            Assert.AreEqual(33.33M, r.Prorrata);
            Assert.AreEqual(33.33M, r.SS);
        }

        [DataTestMethod]
        [DataRow("64000000", "Haberes del Personal (Alcobendas)", ParteNomina.Sueldo)]
        [DataRow("64000000", "Prorrata Mes s (Alcobendas)", ParteNomina.Prorrata)]
        [DataRow("64000000", "  PRORRATA mes s (Algete)", ParteNomina.Prorrata)]
        [DataRow("64200000", "Coste SS empresa (Alcobendas)", ParteNomina.SS)]
        public void Clasificar_PorCuentaYConcepto(string cuenta, string concepto, ParteNomina parte)
        {
            Assert.AreEqual(parte, ReglaCosteProfesora.Clasificar(new FilaApunteContable { Cuenta = cuenta, Concepto = concepto }));
        }

        [TestMethod]
        public void Clasificar_OtraCuenta_Null()
        {
            Assert.IsNull(ReglaCosteProfesora.Clasificar(new FilaApunteContable { Cuenta = "62900000", Concepto = "Prorrata" }));
        }

        [TestMethod]
        public void Comentario_DiceProfesoraMesYHorasDeLaNomina()
        {
            Assert.AreEqual("Eva, octubre 2026: 20 h de 143 (coste del mes 2.414,53 €)",
                ReglaCosteProfesora.Comentario("Eva", new DateTime(2026, 10, 1), 20, 143, 2414.53M));
        }

        // ---------------------------------------------------------------- La regla

        [TestMethod]
        public void Octubre_EncuentraLosTresApuntesDeALC_YAnadeLaParteDelCurso()
        {
            DecisionCosteProfesora d = Decidir(Octubre(curso.Id));

            Assert.IsNull(d.Error, d.Error?.Mensaje);
            ResultadoCosteProfesoraDTO r = d.Resultado;
            Assert.AreEqual(new DateTime(2026, 10, 1), r.Mes);
            Assert.AreEqual("Eva", r.Profesora);
            Assert.AreEqual("ALC", r.DelegacionProfesora);
            Assert.AreEqual(2414.53M, r.CosteMes);
            Assert.AreEqual(16.8848M, r.CosteHora);
            Assert.AreEqual(337.70M, r.Total);
            RepartoCosteProfesoraDTO alCurso = r.Proyectos.Single();
            Assert.AreEqual(20M, alCurso.HorasCurso, "Las horas, de las ejecuciones de octubre");
            Assert.AreEqual(219.03M, alCurso.ImporteSueldo);
            Assert.AreEqual(36.51M, alCurso.ImporteProrrata);
            Assert.AreEqual(82.16M, alCurso.ImporteSS);
            CollectionAssert.AreEquivalent(new[] { 7154634, 7154646, 7154636 }, d.Repartos.Keys.ToList());
            Assert.AreEqual(219.03M, d.Repartos[7154634].Insertar.Single().Importe);
            Assert.AreEqual(36.51M, d.Repartos[7154646].Insertar.Single().Importe);
            Assert.AreEqual(82.16M, d.Repartos[7154636].Insertar.Single().Importe);
            Assert.AreEqual("Eva, octubre 2026: 20 h de 143 (coste del mes 2.414,53 €)", d.Repartos[7154634].Insertar.Single().Comentario);
            Assert.AreEqual("Sueldo", r.Apuntes.Single(a => a.NumeroOrden == 7154634).Parte);
            Assert.AreEqual(6074.82M - 219.03M, r.Apuntes.Single(a => a.NumeroOrden == 7154634).PendienteDespues);
            FilaCosteProfesora nuevo = d.Nuevos.Single();
            Assert.AreEqual(new DateTime(2026, 10, 1), nuevo.Mes);
            Assert.AreEqual(7154634, nuevo.NumeroOrdenSueldo);
            Assert.AreEqual(7154646, nuevo.NumeroOrdenProrrata);
            Assert.AreEqual(7154636, nuevo.NumeroOrdenSS);
            Assert.AreEqual(143M, nuevo.HorasTrabajadas);
            Assert.AreEqual(337.70M, nuevo.Importe);
        }

        [TestMethod]
        public void LoImputadoAOtrosProyectosSeQueda()
        {
            FilaProyecto otro = repositorio.Proyecto("FERIA-2026");
            otro.Tipo = "Feria";
            repositorio.Imputar(otro, sueldo, 1000M, "Personal de la feria");

            DecisionCosteProfesora d = Decidir(Octubre(curso.Id));

            Assert.IsNull(d.Error, d.Error?.Mensaje);
            DecisionImputaciones reparto = d.Repartos[7154634];
            Assert.AreEqual(2, reparto.Resultado.Count);
            Assert.AreEqual(1000M, reparto.Resultado.Single(i => i.ProyectoId == otro.Id).Importe);
            Assert.AreEqual("Personal de la feria", reparto.Resultado.Single(i => i.ProyectoId == otro.Id).Comentario);
            Assert.AreEqual(219.03M, reparto.Resultado.Single(i => i.ProyectoId == curso.Id).Importe);
            Assert.AreEqual(1000M, d.Resultado.Apuntes.Single(a => a.NumeroOrden == 7154634).ImputadoAntes);
        }

        [TestMethod]
        public void SinProrrata_NoBuscaElApunteDeProrrata()
        {
            repositorio.Apuntes.Remove(prorrata);
            PeticionCosteProfesora p = Octubre(curso.Id);
            p.Prorrata = 0;

            DecisionCosteProfesora d = Decidir(p);

            Assert.IsNull(d.Error, d.Error?.Mensaje);
            Assert.AreEqual(2, d.Repartos.Count);
            Assert.IsNull(d.Nuevos.Single().NumeroOrdenProrrata);
        }

        [TestMethod]
        public void DosApuntesDeSueldo_409ConLosCandidatos_YConElNumeroAManoVale()
        {
            repositorio.ApunteNomina(7154650, "64000000", 300M, "Haberes del Personal (Alcobendas) atrasos");

            DecisionCosteProfesora d = Decidir(Octubre(curso.Id));

            Assert.AreEqual("APUNTES_NOMINA_DUDOSOS", d.Error?.Codigo);
            Assert.AreEqual(TipoErrorProyecto.Conflicto, d.Error.Tipo);
            CollectionAssert.AreEquivalent(new[] { 7154634, 7154650 }, d.Error.Candidatos.Select(c => c.NumeroOrden).ToList());
            Assert.IsTrue(d.Error.Candidatos.All(c => c.Parte == "Sueldo"));
            StringAssert.Contains(d.Error.Mensaje, "7154650");

            PeticionCosteProfesora aMano = Octubre(curso.Id);
            aMano.NumeroOrdenSueldo = 7154650;
            DecisionCosteProfesora bien = Decidir(aMano);
            Assert.IsNull(bien.Error, bien.Error?.Mensaje);
            Assert.AreEqual(7154650, bien.Nuevos.Single().NumeroOrdenSueldo);
            Assert.IsTrue(bien.Repartos.ContainsKey(7154650));
        }

        [TestMethod]
        public void NingunoEnLaDelegacion_409ConLosDeOtrasDelegaciones()
        {
            curso.DelegacionProfesora = "REI";

            DecisionCosteProfesora d = Decidir(Octubre(curso.Id));

            Assert.AreEqual("APUNTES_NOMINA_DUDOSOS", d.Error?.Codigo);
            StringAssert.Contains(d.Error.Mensaje, "REI");
            Assert.IsTrue(d.Error.Candidatos.Any(c => c.NumeroOrden == 7154700 && c.Delegacion == "ALG"));
            Assert.IsTrue(d.Error.Candidatos.Any(c => c.NumeroOrden == 7154634 && c.Delegacion == "ALC"));
        }

        [TestMethod]
        public void ApunteAManoDeOtraCuenta_400()
        {
            repositorio.Apunte(7154999, "62300000", 500M, 0, "1", new DateTime(2026, 10, 26));
            PeticionCosteProfesora p = Octubre(curso.Id);
            p.NumeroOrdenSS = 7154999;

            DecisionCosteProfesora d = Decidir(p);

            Assert.AreEqual("APUNTE_NO_ES_DE_NOMINA", d.Error?.Codigo);
            Assert.AreEqual(TipoErrorProyecto.Invalido, d.Error.Tipo);
        }

        [TestMethod]
        public void ApunteAManoQueNoExiste_404()
        {
            PeticionCosteProfesora p = Octubre(curso.Id);
            p.NumeroOrdenSueldo = 1;
            Assert.AreEqual(TipoErrorProyecto.NoExiste, Decidir(p).Error?.Tipo);
        }

        [TestMethod]
        public void YaImputadoEseMes_409_YConSustituirLoReemplaza()
        {
            repositorio.CostesProfesora.Add(new FilaCosteProfesora
            {
                Id = 7, ProyectoId = curso.Id, Empresa = "1", Mes = new DateTime(2026, 10, 1), Profesora = "eva", DelegacionProfesora = "ALC",
                CosteCargoEmpresa = 2153.51M, CosteSSEmpresa = 587.41M, Prorrata = 261.02M, HorasTrabajadas = 143, HorasCurso = 10,
                ImporteSueldo = 109.52M, ImporteProrrata = 18.25M, ImporteSS = 41.08M,
                NumeroOrdenSueldo = 7154634, NumeroOrdenProrrata = 7154646, NumeroOrdenSS = 7154636, Usuario = "Alfredo", FechaAlta = new DateTime(2026, 11, 5)
            });
            repositorio.Imputar(curso, sueldo, 109.52M, "Eva, octubre 2026: 10 h de 143");
            repositorio.Imputar(curso, prorrata, 18.25M, "Eva, octubre 2026: 10 h de 143");
            repositorio.Imputar(curso, ss, 41.08M, "Eva, octubre 2026: 10 h de 143");

            DecisionCosteProfesora repetido = Decidir(Octubre(curso.Id));
            Assert.AreEqual("COSTE_YA_IMPUTADO", repetido.Error?.Codigo);
            StringAssert.Contains(repetido.Error.Mensaje, "Alfredo");

            PeticionCosteProfesora sustituir = Octubre(curso.Id);
            sustituir.Sustituir = true;
            DecisionCosteProfesora d = Decidir(sustituir);

            Assert.IsNull(d.Error, d.Error?.Mensaje);
            Assert.AreEqual(7, d.Sustituidos.Single().Id);
            Assert.AreEqual(219.03M, d.Repartos[7154634].Resultado.Single().Importe, "Lo de antes se quita y va lo nuevo, no se suma");
            Assert.AreEqual(82.16M, d.Repartos[7154636].Resultado.Single().Importe);
            Assert.IsTrue(d.Resultado.Proyectos.Single().Sustituye);
        }

        [TestMethod]
        public void ApunteConImputacionAMano_409_YConConfirmarSeSuma()
        {
            // La de octubre de Eva que se hizo a mano en el proyecto 1.
            repositorio.Imputar(curso, sueldo, 219.03M, "Eva, octubre: 20 h de 143 (coste del mes 2.414,53)");
            repositorio.Imputar(curso, prorrata, 36.51M, "Eva, octubre: 20 h de 143 (coste del mes 2.414,53)");
            repositorio.Imputar(curso, ss, 82.16M, "Eva, octubre: 20 h de 143 (coste del mes 2.414,53)");

            DecisionCosteProfesora d = Decidir(Octubre(curso.Id), ensayo: true);
            Assert.AreEqual("APUNTE_YA_IMPUTADO_AL_PROYECTO", d.Error?.Codigo, "También en ensayo");
            StringAssert.Contains(d.Error.Mensaje, "7154634");
            StringAssert.Contains(d.Error.Mensaje, "Eva, octubre: 20 h de 143");

            PeticionCosteProfesora confirmar = Octubre(curso.Id);
            confirmar.Confirmar = true;
            DecisionCosteProfesora sumado = Decidir(confirmar);
            Assert.IsNull(sumado.Error, sumado.Error?.Mensaje);
            FilaImputacion fila = sumado.Repartos[7154634].Resultado.Single();
            Assert.AreEqual(438.06M, fila.Importe);
            StringAssert.StartsWith(fila.Comentario, "Eva, octubre: 20 h de 143 (coste del mes 2.414,53) | Eva, octubre 2026");
        }

        [TestMethod]
        public void OtroCosteRegistradoDelMismoCursoEnElApunte_NoEsImputacionAMano()
        {
            // Otra profesora del mismo curso, el mismo mes y la misma delegación: su parte está registrada y no hace saltar el aviso.
            repositorio.CostesProfesora.Add(new FilaCosteProfesora
            {
                Id = 3, ProyectoId = curso.Id, Empresa = "1", Mes = new DateTime(2026, 10, 1), Profesora = "Lucía", DelegacionProfesora = "ALC",
                CosteCargoEmpresa = 1000M, CosteSSEmpresa = 250M, Prorrata = 0, HorasTrabajadas = 100, HorasCurso = 10,
                ImporteSueldo = 75M, ImporteSS = 25M, NumeroOrdenSueldo = 7154634, NumeroOrdenSS = 7154636, Usuario = "Carlos"
            });
            repositorio.Imputar(curso, sueldo, 75M, "Lucía, octubre 2026: 10 h de 100");
            repositorio.Imputar(curso, ss, 25M, "Lucía, octubre 2026: 10 h de 100");

            DecisionCosteProfesora d = Decidir(Octubre(curso.Id));

            Assert.IsNull(d.Error, d.Error?.Mensaje);
            Assert.AreEqual(75M + 219.03M, d.Repartos[7154634].Resultado.Single().Importe);
            Assert.AreEqual(25M + 82.16M, d.Repartos[7154636].Resultado.Single().Importe);
            Assert.AreEqual(36.51M, d.Repartos[7154646].Resultado.Single().Importe);
        }

        [TestMethod]
        public void NoCabeEnElPendienteDelApunte_409()
        {
            FilaProyecto otro = repositorio.Proyecto("FERIA-2026");
            repositorio.Imputar(otro, ss, 700M);

            DecisionCosteProfesora d = Decidir(Octubre(curso.Id));

            Assert.AreEqual("PASA_DEL_PENDIENTE", d.Error?.Codigo);
            StringAssert.Contains(d.Error.Mensaje, "7154636");
            StringAssert.Contains(d.Error.Mensaje, "61,30 €");
        }

        [TestMethod]
        public void MasHorasDeCursoQueTrabajadas_409()
        {
            Assert.AreEqual("HORAS_DE_MAS", Decidir(Octubre(curso.Id, 150)).Error?.Codigo);
        }

        [TestMethod]
        public void HorasDeMas_ContandoLasDeOtroCursoDeLaMismaProfesoraYaRegistradas()
        {
            FilaProyecto otro = repositorio.Proyecto("IMPE0210-9543", producto: "IMPE0210");
            repositorio.CostesProfesora.Add(new FilaCosteProfesora
            {
                Id = 4, ProyectoId = otro.Id, Empresa = "1", Mes = new DateTime(2026, 10, 1), Profesora = "Eva", DelegacionProfesora = "ALC",
                CosteCargoEmpresa = 2153.51M, CosteSSEmpresa = 587.41M, Prorrata = 261.02M, HorasTrabajadas = 143, HorasCurso = 130, Usuario = "Carlos"
            });

            DecisionCosteProfesora d = Decidir(Octubre(curso.Id));

            Assert.AreEqual("HORAS_DE_MAS", d.Error?.Codigo);
            StringAssert.Contains(d.Error.Mensaje, "IMPE0210-9543");
        }

        [TestMethod]
        public void DosCursosDeLaMismaProfesora_UnaPeticion_CadaUnoLoSuyo()
        {
            FilaProyecto otro = repositorio.Proyecto("IMPE0210-9543", producto: "IMPE0210", desde: new DateTime(2026, 9, 1));
            otro.Profesora = "Eva";
            PeticionCosteProfesora p = Octubre(curso.Id);
            p.Proyectos.Add(new ProyectoCostePedido { ProyectoId = otro.Id, HorasCurso = 40 });

            DecisionCosteProfesora d = Decidir(p);

            Assert.IsNull(d.Error, d.Error?.Mensaje);
            Assert.AreEqual(2, d.Nuevos.Count);
            Assert.AreEqual(337.70M, d.Nuevos.Single(n => n.ProyectoId == curso.Id).Importe);
            Assert.AreEqual(ReglaCosteProfesora.Repartir(2153.51M, 587.41M, 261.02M, 143, 40).Total, d.Nuevos.Single(n => n.ProyectoId == otro.Id).Importe);
            Assert.AreEqual(2, d.Repartos[7154634].Insertar.Count);
            Assert.IsTrue(d.Resultado.Avisos.Any(a => a.Contains("IMPE0210-9543") && a.Contains("no tiene horas ejecutadas")));
        }

        [TestMethod]
        public void NoEsCursoSubvencionado_409_Cerrado_409()
        {
            FilaProyecto feria = repositorio.Proyecto("FERIA-2026");
            feria.Tipo = "Feria";
            feria.Profesora = "Eva";
            Assert.AreEqual("NO_ES_CURSO_SUBVENCIONADO", Decidir(Octubre(feria.Id, 10)).Error?.Codigo);

            curso.Estado = ReglasProyectos.ESTADO_CERRADO;
            Assert.AreEqual("PROYECTO_CERRADO", Decidir(Octubre(curso.Id)).Error?.Codigo);
        }

        [TestMethod]
        public void SinProfesoraNiEnLaFicha_400_YLaDeLaPeticionMandaConAviso()
        {
            curso.Profesora = null;
            Assert.AreEqual("FALTA_PROFESORA", Decidir(Octubre(curso.Id)).Error?.Codigo);

            curso.Profesora = "Eva";
            PeticionCosteProfesora otra = Octubre(curso.Id);
            otra.Profesora = "  María   José ";
            DecisionCosteProfesora d = Decidir(otra);
            Assert.IsNull(d.Error, d.Error?.Mensaje);
            Assert.AreEqual("María José", d.Resultado.Profesora);
            Assert.IsTrue(d.Resultado.Avisos.Any(a => a.Contains("la profesora es Eva")));
        }

        [TestMethod]
        public void CifrasMal_400()
        {
            PeticionCosteProfesora p = Octubre(curso.Id);
            p.CosteSSEmpresa = 3000M;
            p.HorasTrabajadas = 0;
            p.Prorrata = -1;
            DecisionCosteProfesora d = Decidir(p);
            Assert.AreEqual(TipoErrorProyecto.Invalido, d.Error?.Tipo);
            StringAssert.Contains(d.Error.Mensaje, "Coste SS Emp");
            StringAssert.Contains(d.Error.Mensaje, "horas trabajadas");
            StringAssert.Contains(d.Error.Mensaje, "prorrata");
        }

        [TestMethod]
        public void SinHorasDeCurso_EnsayoConAviso_YDeVerdad400()
        {
            repositorio.Ejecuciones.Clear();

            DecisionCosteProfesora ensayo = Decidir(Octubre(curso.Id), ensayo: true);
            Assert.IsNull(ensayo.Error, ensayo.Error?.Mensaje);
            Assert.AreEqual(0M, ensayo.Resultado.Total);
            Assert.IsTrue(ensayo.Resultado.Avisos.Any(a => a.Contains("no tiene horas registradas")));
            Assert.AreEqual(0, ensayo.Repartos.Count);

            Assert.AreEqual("SIN_HORAS_CURSO", Decidir(Octubre(curso.Id)).Error?.Codigo);
        }

        [TestMethod]
        public void HorasDistintasDeLasEjecuciones_Aviso()
        {
            DecisionCosteProfesora d = Decidir(Octubre(curso.Id, 18));
            Assert.IsNull(d.Error, d.Error?.Mensaje);
            Assert.AreEqual(18M, d.Nuevos.Single().HorasCurso);
            Assert.IsTrue(d.Resultado.Avisos.Any(a => a.Contains("tiene registradas 20 h")));
        }

        // ---------------------------------------------------------------- La consulta

        [TestMethod]
        public void SqlDelContexto_FechasPorParametro_UnaIda_YBloqueaSoloDeVerdad()
        {
            string ensayo = RepositorioProyectos.SqlContextoCosteProfesora(new List<int> { 1, 2 }, new List<int> { 7154650 }, false);
            string deVerdad = RepositorioProyectos.SqlContextoCosteProfesora(new List<int> { 1 }, new List<int>(), true);

            StringAssert.Contains(ensayo, "c.Fecha >= @desde AND c.Fecha < @hasta");
            StringAssert.Contains(ensayo, "cp.Mes = @mes");
            Assert.IsFalse(System.Text.RegularExpressions.Regex.IsMatch(ensayo, @"'\d{4}-\d{2}-\d{2}'"), "Ninguna fecha escrita en el SQL");
            StringAssert.Contains(ensayo, "IN (7154650)");
            StringAssert.Contains(ensayo, "p.Id IN (1,2)");
            Assert.IsFalse(ensayo.Contains("UPDLOCK"));
            StringAssert.Contains(deVerdad, "WITH (UPDLOCK, HOLDLOCK)");
            Assert.IsFalse(deVerdad.Contains("NOT EXISTS (SELECT 1 FROM #a"), "Sin números a mano, no hay segunda lectura de apuntes");
        }

        // ---------------------------------------------------------------- Ficha del proyecto

        [TestMethod]
        public void Modificar_ProfesoraNullNoTocaYVaciaLaQuita()
        {
            FilaProyecto actual = curso.Copia();
            actual.DelegacionProfesora = "ALG";
            var datos = new DatosProyecto { Codigo = "IMPP0108-9545", Nombre = "Curso", Tipo = "CursoSEPE", FechaDesde = new DateTime(2026, 9, 1) };

            ReglasProyectos.Validar(datos, out FilaProyecto sinTocar);
            DecisionCambioProyecto igual = ReglasProyectos.DecidirModificacion(actual, sinTocar);
            Assert.AreEqual("Eva", igual.Nuevo.Profesora);
            Assert.AreEqual("ALG", igual.Nuevo.DelegacionProfesora);

            datos.Profesora = "";
            datos.DelegacionProfesora = "";
            ReglasProyectos.Validar(datos, out FilaProyecto quitar);
            DecisionCambioProyecto quitada = ReglasProyectos.DecidirModificacion(actual, quitar);
            Assert.IsNull(quitada.Nuevo.Profesora);
            Assert.IsNull(quitada.Nuevo.DelegacionProfesora);

            datos.Profesora = " Ana  Belén ";
            datos.DelegacionProfesora = "rei";
            ReglasProyectos.Validar(datos, out FilaProyecto otra);
            DecisionCambioProyecto cambiada = ReglasProyectos.DecidirModificacion(actual, otra);
            Assert.AreEqual("Ana Belén", cambiada.Nuevo.Profesora);
            Assert.AreEqual("REI", cambiada.Nuevo.DelegacionProfesora);
            Assert.IsFalse(cambiada.SinCambios);
        }

        [TestMethod]
        public void Validar_ProfesoraDemasiadoLarga_400()
        {
            var datos = new DatosProyecto { Codigo = "X", Nombre = "Curso", Tipo = "CursoSEPE", FechaDesde = new DateTime(2026, 9, 1), Profesora = new string('a', 51) };
            Assert.IsTrue(ReglasProyectos.Validar(datos, out _).Any(f => f.Contains("profesora")));
        }
    }
}
