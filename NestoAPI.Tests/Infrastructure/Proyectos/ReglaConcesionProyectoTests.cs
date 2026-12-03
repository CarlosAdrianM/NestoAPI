using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Infraestructure.Contabilidad;
using NestoAPI.Infraestructure.Proyectos;
using NestoAPI.Models;
using NestoAPI.Models.Proyectos;
using System;
using System.Collections.Generic;
using System.Linq;

namespace NestoAPI.Tests.Infrastructure.Proyectos
{
    /// <summary>NestoAPI#901 corte 2b (Carlos 03/12/26): LA REGLA de la concesión de un curso subvencionado.</summary>
    [TestClass]
    public class ReglaConcesionProyectoTests
    {
        private static readonly DateTime AHORA = new DateTime(2026, 12, 3, 10, 0, 0);

        private static FilaProyecto Curso(string codigo = "IMPE0210-9547", string producto = "IMPE0210", decimal? presupuesto = null) => new FilaProyecto
        {
            Id = 7,
            Empresa = "1",
            Codigo = codigo,
            Nombre = "MPE0210 convocatoria 9547",
            Tipo = "CursoSEPE",
            FechaDesde = new DateTime(2027, 1, 11),
            FechaHasta = new DateTime(2027, 6, 30),
            Estado = ReglasProyectos.ESTADO_ABIERTO,
            Producto = producto,
            PresupuestoIngresos = presupuesto,
            Delegacion = "ALC"
        };

        private static PeticionConcesion Peticion(string expediente = "2026/9547", decimal? importe = 81315.00M, bool confirmar = false) => new PeticionConcesion
        {
            Expediente = expediente,
            Fecha = new DateTime(2026, 12, 3),
            Importe = importe,
            HorasTotales = 650,
            SesionesTotales = 130,
            Confirmar = confirmar
        };

        private static ContextoConcesion Contexto(FilaProyecto proyecto) => new ContextoConcesion { Proyecto = proyecto };

        /// <summary>Una concesión de la 47080001 hecha a mano como las de 2026.</summary>
        private static FilaApunteContable ConcesionAMano(int orden, decimal importe, string documento = "MPE0210") => new FilaApunteContable
        {
            Empresa = "1",
            NumeroOrden = orden,
            Cuenta = "47080001",
            Fecha = new DateTime(2026, 7, 15),
            Concepto = "Subvención MPE0210 2026 Compromiso contratación",
            Documento = documento,
            Asiento = 1100000 + orden,
            Debe = importe
        };

        [TestMethod]
        public void CursoNuevo_AsientoCalcadoDeLasConcesionesDe2026()
        {
            DecisionConcesion d = ReglaConcesionProyecto.Decidir(Contexto(Curso()), 7, Peticion(), "Carlos", AHORA);

            Assert.IsNull(d.Error, d.Error?.Mensaje);
            Assert.AreEqual("2026/9547", d.Nueva.Expediente);
            Assert.AreEqual("MPE0210", d.Nueva.Curso);
            Assert.AreEqual("MPE0210", d.Nueva.Documento);
            Assert.AreEqual("Subvención MPE0210 2026", d.Nueva.Concepto);
            Assert.AreEqual(81315.00M, d.Nueva.Importe);
            Assert.AreEqual(ReglaConcesionProyecto.ORIGEN_CONTABILIZADA, d.Nueva.Origen);
            Assert.IsNull(d.Nueva.Asiento);
            Assert.IsTrue(d.CambiaProyecto);
            Assert.AreEqual(81315.00M, d.Proyecto.PresupuestoIngresos);
            Assert.AreEqual(650M, d.Proyecto.HorasTotales);
            Assert.AreEqual(130, d.Proyecto.SesionesTotales);
            Assert.IsTrue(d.Avisos.Any(a => a.Contains("MPE0210") && a.Contains("sin la «I»")), string.Join(" | ", d.Avisos));

            List<PreContabilidad> lineas = ReglaConcesionProyecto.Lineas(d.Nueva, "ALC", @"NUEVAVISION\Carlos", AHORA);
            Assert.AreEqual(2, lineas.Count);
            Assert.AreEqual("47080001", lineas[0].Nº_Cuenta);
            Assert.AreEqual(81315.00M, lineas[0].Debe);
            Assert.AreEqual(0M, lineas[0].Haber);
            Assert.AreEqual("52200000", lineas[1].Nº_Cuenta);
            Assert.AreEqual(0M, lineas[1].Debe);
            Assert.AreEqual(81315.00M, lineas[1].Haber);
            Assert.IsTrue(lineas.All(l => l.Nº_Documento == "MPE0210" && l.Delegación == "ALC" && l.FormaVenta == "VAR" && l.Diario == ReglaEjecucionProyecto.DIARIO
                && l.Fecha == new DateTime(2026, 12, 3) && l.Usuario == @"NUEVAVISION\Carlos" && l.Empresa == "1"));
        }

        [TestMethod]
        public void LaConcesionQueDeja_LaReconoceElCuadreDeBancoEnElPrimerPago()
        {
            DecisionConcesion d = ReglaConcesionProyecto.Decidir(Contexto(Curso()), 7, Peticion(), "Carlos", AHORA);
            PreContabilidad deuda = ReglaConcesionProyecto.Lineas(d.Nueva, "ALC", "Carlos", AHORA)[0];
            var apunte = new ApunteSubvencionCurso { NumOrden = 1, Fecha = deuda.Fecha, Debe = deuda.Debe, Documento = deuda.Nº_Documento, Concepto = deuda.Concepto, Asiento = 1300000 };

            SubvencionExpedienteDTO pago = ReglaPagoSubvencionCurso.Decidir("FCCC/2026/9547 - L1 - NUEVA VISION", 20328.75M, new[] { apunte });

            Assert.IsTrue(pago.Contabilizable, pago.MotivoNoContabilizable);
            Assert.AreEqual("MPE0210", pago.Curso);
            Assert.AreEqual(81315.00M, pago.ImporteSubvencion);
            Assert.AreEqual("Pago 25% anticipo curso MPE0210 2026", pago.ConceptoPropuesto);
        }

        [TestMethod]
        public void ImporteNull_UsaElPresupuestoDelProyecto_YConceptoYCursoAMano()
        {
            PeticionConcesion p = Peticion(importe: null);
            p.Curso = "mpp 0108";
            p.Concepto = "Subvención MPP0108 2026 Compromiso contratación";
            DecisionConcesion d = ReglaConcesionProyecto.Decidir(Contexto(Curso("IMPP0108-9545", "IMPP0108", 45954M)), 7, p, "Carlos", AHORA);

            Assert.IsNull(d.Error, d.Error?.Mensaje);
            Assert.AreEqual(45954M, d.Nueva.Importe);
            Assert.AreEqual("MPP0108", d.Nueva.Curso);
            Assert.AreEqual("Subvención MPP0108 2026 Compromiso contratación", d.Nueva.Concepto);
            Assert.IsTrue(d.Avisos.Any(a => a.Contains("termina en 9545") && a.Contains("2026/9547")), string.Join(" | ", d.Avisos));
            Assert.IsFalse(d.Avisos.Any(a => a.Contains("presupuesto de ingresos del proyecto pasa")));
        }

        [TestMethod]
        public void ImporteDistintoDelPresupuesto_LoCambiaYAvisa()
        {
            DecisionConcesion d = ReglaConcesionProyecto.Decidir(Contexto(Curso(presupuesto: 80000M)), 7, Peticion(), "Carlos", AHORA);
            Assert.IsNull(d.Error);
            Assert.AreEqual(81315.00M, d.Proyecto.PresupuestoIngresos);
            Assert.IsTrue(d.Avisos.Any(a => a.Contains("pasa de 80.000,00 € a 81.315,00 €")), string.Join(" | ", d.Avisos));
        }

        [TestMethod]
        public void ExpedienteConElTextoDelBanco_SeNormaliza()
        {
            DecisionConcesion d = ReglaConcesionProyecto.Decidir(Contexto(Curso()), 7, Peticion("FCCC/2026/9547 - L2"), "Carlos", AHORA);
            Assert.IsNull(d.Error);
            Assert.AreEqual("2026/9547", d.Nueva.Expediente);
        }

        [DataTestMethod]
        [DataRow(null)]
        [DataRow("")]
        [DataRow("9547")]
        [DataRow("2026/123456789")]
        public void ExpedienteNoValido_400(string expediente)
        {
            DecisionConcesion d = ReglaConcesionProyecto.Decidir(Contexto(Curso()), 7, Peticion(expediente), "Carlos", AHORA);
            Assert.AreEqual(TipoErrorProyecto.Invalido, d.Error.Tipo);
            Assert.AreEqual("EXPEDIENTE_NO_VALIDO", d.Error.Codigo);
        }

        [TestMethod]
        public void ImporteCeroONegativoOSinPresupuesto_400()
        {
            Assert.AreEqual("IMPORTE_NO_POSITIVO", ReglaConcesionProyecto.Decidir(Contexto(Curso()), 7, Peticion(importe: 0), "C", AHORA).Error.Codigo);
            Assert.AreEqual("IMPORTE_NO_POSITIVO", ReglaConcesionProyecto.Decidir(Contexto(Curso()), 7, Peticion(importe: -5), "C", AHORA).Error.Codigo);
            Assert.AreEqual("IMPORTE_NO_POSITIVO", ReglaConcesionProyecto.Decidir(Contexto(Curso()), 7, Peticion(importe: 10.001M), "C", AHORA).Error.Codigo);
            Assert.AreEqual("IMPORTE_NO_POSITIVO", ReglaConcesionProyecto.Decidir(Contexto(Curso()), 7, Peticion(importe: null), "C", AHORA).Error.Codigo);
        }

        [TestMethod]
        public void FechasIncoherentes_400_YFechaFutura_400_YSinFecha_400()
        {
            PeticionConcesion p = Peticion();
            p.FechaDesde = new DateTime(2027, 2, 1);
            p.FechaHasta = new DateTime(2027, 1, 1);
            Assert.AreEqual(TipoErrorProyecto.Invalido, ReglaConcesionProyecto.Decidir(Contexto(Curso()), 7, p, "C", AHORA).Error.Tipo);

            p = Peticion();
            p.Fecha = AHORA.Date.AddDays(8);
            Assert.AreEqual("FECHA_FUTURA", ReglaConcesionProyecto.Decidir(Contexto(Curso()), 7, p, "C", AHORA).Error.Codigo);

            p = Peticion();
            p.Fecha = null;
            Assert.AreEqual(TipoErrorProyecto.Invalido, ReglaConcesionProyecto.Decidir(Contexto(Curso()), 7, p, "C", AHORA).Error.Tipo);

            p = Peticion();
            p.HorasTotales = 0;
            Assert.AreEqual(TipoErrorProyecto.Invalido, ReglaConcesionProyecto.Decidir(Contexto(Curso()), 7, p, "C", AHORA).Error.Tipo);
        }

        [TestMethod]
        public void FechaDeOtroAnno_Avisa()
        {
            PeticionConcesion p = Peticion("2027/0012");
            DecisionConcesion d = ReglaConcesionProyecto.Decidir(Contexto(Curso("IMPE0210-27A")), 7, p, "C", AHORA);
            Assert.IsNull(d.Error);
            Assert.IsTrue(d.Avisos.Any(a => a.Contains("otro año")), string.Join(" | ", d.Avisos));
        }

        [TestMethod]
        public void ProyectoQueNoEsCursoCerradoOQueNoExiste()
        {
            FilaProyecto evento = Curso();
            evento.Tipo = "Evento";
            Assert.AreEqual("NO_ES_CURSO_SUBVENCIONADO", ReglaConcesionProyecto.Decidir(Contexto(evento), 7, Peticion(), "C", AHORA).Error.Codigo);
            FilaProyecto cerrado = Curso();
            cerrado.Estado = ReglasProyectos.ESTADO_CERRADO;
            Assert.AreEqual("PROYECTO_CERRADO", ReglaConcesionProyecto.Decidir(Contexto(cerrado), 7, Peticion(), "C", AHORA).Error.Codigo);
            Assert.AreEqual(TipoErrorProyecto.NoExiste, ReglaConcesionProyecto.Decidir(Contexto(null), 7, Peticion(), "C", AHORA).Error.Tipo);
        }

        [TestMethod]
        public void CursoNoValido_400()
        {
            PeticionConcesion p = Peticion();
            p.Curso = "2026/9547";
            Assert.AreEqual("CURSO_NO_VALIDO", ReglaConcesionProyecto.Decidir(Contexto(Curso()), 7, p, "C", AHORA).Error.Codigo);
            // Proyecto sin producto y con un código que no es de curso.
            Assert.AreEqual("CURSO_NO_VALIDO", ReglaConcesionProyecto.Decidir(Contexto(Curso("FERIA-2026", null)), 7, Peticion(), "C", AHORA).Error.Codigo);
        }

        [TestMethod]
        public void YaRegistradaIgual_EsRepetida_SinNadaNuevo()
        {
            ContextoConcesion c = Contexto(Curso());
            c.ConcesionesEmpresa.Add(new FilaConcesion { Id = 3, ProyectoId = 7, Empresa = "1", Expediente = "2026/9547", Importe = 81315.00M, Asiento = 1300000 });

            DecisionConcesion d = ReglaConcesionProyecto.Decidir(c, 7, Peticion(), "C", AHORA);

            Assert.IsNull(d.Error);
            Assert.IsNull(d.Nueva);
            Assert.AreEqual(3, d.Repetida.Id);
        }

        [TestMethod]
        public void YaRegistradaDistinta_409_YAMedias_409()
        {
            ContextoConcesion c = Contexto(Curso());
            c.ConcesionesEmpresa.Add(new FilaConcesion { Id = 3, ProyectoId = 7, Empresa = "1", Expediente = "2026/9547", Importe = 80000M, Asiento = 1300000 });
            Assert.AreEqual("CONCESION_YA_REGISTRADA", ReglaConcesionProyecto.Decidir(c, 7, Peticion(), "C", AHORA).Error.Codigo);

            c.ConcesionesEmpresa[0].Importe = 81315.00M;
            c.ConcesionesEmpresa[0].Asiento = null;
            Assert.AreEqual("CONCESION_A_MEDIAS", ReglaConcesionProyecto.Decidir(c, 7, Peticion(), "C", AHORA).Error.Codigo);
        }

        [TestMethod]
        public void ExpedienteDeOtroProyecto_409()
        {
            ContextoConcesion c = Contexto(Curso());
            c.ConcesionesEmpresa.Add(new FilaConcesion { Id = 3, ProyectoId = 8, Empresa = "1", Expediente = "2026/9547", Importe = 81315.00M, Asiento = 1, CodigoProyecto = "IMPE0210-9548" });
            ErrorProyecto e = ReglaConcesionProyecto.Decidir(c, 7, Peticion(), "C", AHORA).Error;
            Assert.AreEqual("EXPEDIENTE_REPETIDO", e.Codigo);
            StringAssert.Contains(e.Mensaje, "IMPE0210-9548");
        }

        [TestMethod]
        public void ConcesionAManoSinAdoptar_409_SalvoConfirmar_YLaAdoptadaNoCuenta()
        {
            ContextoConcesion c = Contexto(Curso());
            c.ApuntesDeuda.Add(ConcesionAMano(501, 81315.00M));
            c.ApuntesDeuda.Add(ConcesionAMano(502, 45954.00M, "MPP0108"));      // otro curso
            c.ApuntesDeuda.Add(ConcesionAMano(503, 81315.00M, "2026/9543"));    // un cobro de 81.315 no es concesión

            ErrorProyecto e = ReglaConcesionProyecto.Decidir(c, 7, Peticion(), "C", AHORA).Error;
            Assert.AreEqual("CONCESION_A_MANO", e.Codigo);
            StringAssert.Contains(e.Mensaje, "nº de orden 501");
            Assert.AreEqual(501, e.NumeroOrdenApunte, "03/12/26: también como dato, para que Nesto no lo saque del texto");

            DecisionConcesion confirmada = ReglaConcesionProyecto.Decidir(c, 7, Peticion(confirmar: true), "C", AHORA);
            Assert.IsNull(confirmada.Error);
            Assert.IsTrue(confirmada.Avisos.Any(a => a.StartsWith("Confirmado")));

            c.ConcesionesEmpresa.Add(new FilaConcesion { Id = 1, ProyectoId = 9, Empresa = "1", Expediente = "2026/9543", Importe = 81315.00M, Asiento = 1100501, NumeroOrdenApunteDeuda = 501 });
            Assert.IsNull(ReglaConcesionProyecto.Decidir(c, 7, Peticion(), "C", AHORA).Error);
        }

        [TestMethod]
        public void ConEjecuciones_NoCambiaImporteNiHoras()
        {
            FilaProyecto p = Curso(presupuesto: 81315.00M);
            p.HorasTotales = 650;
            ContextoConcesion c = Contexto(p);
            c.Ejecuciones.Add(new FilaEjecucion { Id = 1, ProyectoId = 7, Horas = 20, Importe = 2502M, Asiento = 1 });

            Assert.IsNull(ReglaConcesionProyecto.Decidir(c, 7, Peticion(), "C", AHORA).Error);
            Assert.AreEqual("PROYECTO_CON_EJECUCIONES", ReglaConcesionProyecto.Decidir(c, 7, Peticion(importe: 80000M), "C", AHORA).Error.Codigo);
            PeticionConcesion otrasHoras = Peticion();
            otrasHoras.HorasTotales = 600;
            Assert.AreEqual("PROYECTO_CON_EJECUCIONES", ReglaConcesionProyecto.Decidir(c, 7, otrasHoras, "C", AHORA).Error.Codigo);
        }

        // ---------------------------------------------------------------- Adoptar

        [TestMethod]
        public void Adoptar_LaConcesionHechaAMano()
        {
            ContextoConcesion c = Contexto(Curso("IMPE0210-9543", presupuesto: 81315.00M));
            c.Apunte = ConcesionAMano(501, 81315.00M);

            DecisionConcesion d = ReglaConcesionProyecto.DecidirAdopcion(c, 7, 501, "2026/9543", "Carlos", AHORA);

            Assert.IsNull(d.Error, d.Error?.Mensaje);
            Assert.AreEqual(ReglaConcesionProyecto.ORIGEN_ADOPTADA, d.Nueva.Origen);
            Assert.AreEqual(1100501, d.Nueva.Asiento);
            Assert.AreEqual(501, d.Nueva.NumeroOrdenApunteDeuda);
            Assert.AreEqual("MPE0210", d.Nueva.Curso);
            Assert.AreEqual(81315.00M, d.Nueva.Importe);
            Assert.IsFalse(d.CambiaProyecto);
            Assert.AreEqual(0, d.Avisos.Count, string.Join(" | ", d.Avisos));
        }

        [TestMethod]
        public void Adoptar_ApunteQueNoEsConcesion()
        {
            ContextoConcesion c = Contexto(Curso());
            Assert.AreEqual("APUNTE_NO_EXISTE", ReglaConcesionProyecto.DecidirAdopcion(c, 7, 501, "2026/9543", "C", AHORA).Error.Codigo);

            c.Apunte = ConcesionAMano(501, 81315.00M);
            c.Apunte.Cuenta = "52200000";
            Assert.AreEqual("CUENTA_NO_ES_CONCESION", ReglaConcesionProyecto.DecidirAdopcion(c, 7, 501, "2026/9543", "C", AHORA).Error.Codigo);

            c.Apunte = ConcesionAMano(501, 81315.00M, "2026/9543");
            Assert.AreEqual("APUNTE_NO_ES_CONCESION", ReglaConcesionProyecto.DecidirAdopcion(c, 7, 501, "2026/9543", "C", AHORA).Error.Codigo);

            c.Apunte = ConcesionAMano(501, 0);
            c.Apunte.Haber = 81315.00M;
            Assert.AreEqual("APUNTE_NO_ES_CONCESION", ReglaConcesionProyecto.DecidirAdopcion(c, 7, 501, "2026/9543", "C", AHORA).Error.Codigo);

            Assert.AreEqual("EXPEDIENTE_NO_VALIDO", ReglaConcesionProyecto.DecidirAdopcion(c, 7, 501, null, "C", AHORA).Error.Codigo);
        }

        [TestMethod]
        public void Adoptar_ApunteDeOtroProyecto_409_YRepetida_SinNada()
        {
            ContextoConcesion c = Contexto(Curso());
            c.Apunte = ConcesionAMano(501, 81315.00M);
            c.ConcesionesEmpresa.Add(new FilaConcesion { Id = 1, ProyectoId = 9, Empresa = "1", Expediente = "2026/9544", Importe = 81315.00M, Asiento = 1100501, NumeroOrdenApunteDeuda = 501, CodigoProyecto = "IMPE0210-9544" });
            Assert.AreEqual("APUNTE_YA_ADOPTADO", ReglaConcesionProyecto.DecidirAdopcion(c, 7, 501, "2026/9543", "C", AHORA).Error.Codigo);

            c.ConcesionesEmpresa[0].ProyectoId = 7;
            c.ConcesionesEmpresa[0].Expediente = "2026/9543";
            DecisionConcesion d = ReglaConcesionProyecto.DecidirAdopcion(c, 7, 501, "2026/9543", "C", AHORA);
            Assert.IsNull(d.Error);
            Assert.IsNull(d.Nueva);
            Assert.IsNotNull(d.Repetida);
        }

        [TestMethod]
        public void Adoptar_ImporteDistintoDelPresupuesto_Avisa()
        {
            ContextoConcesion c = Contexto(Curso(presupuesto: 80000M));
            c.Apunte = ConcesionAMano(501, 81315.00M);
            DecisionConcesion d = ReglaConcesionProyecto.DecidirAdopcion(c, 7, 501, "2026/9543", "C", AHORA);
            Assert.IsNull(d.Error);
            Assert.AreEqual(1, d.Avisos.Count);
        }

        // ---------------------------------------------------------------- Lectura

        [TestMethod]
        public void Dto_PendienteDeEjecutarYDeCobrar()
        {
            FilaProyecto p = Curso("IMPE0210-9543", presupuesto: 81315.00M);
            var concesion = new FilaConcesion { Id = 1, ProyectoId = 7, Empresa = "1", Expediente = "2026/9543", Curso = "MPE0210", Fecha = new DateTime(2026, 7, 15), Importe = 81315.00M, Asiento = 1100501, Origen = "Adoptada" };
            var ejecuciones = new[] { new FilaEjecucion { Horas = 20, Importe = 2502.00M, Asiento = 2 } };
            var cobros = new[]
            {
                new FilaCobroConcesion { Expediente = "2026/9543", Fecha = new DateTime(2026, 8, 1), Haber = 20328.75M, Concepto = "Pago 25% anticipo curso MPE0210 2026", Asiento = 3 },
                new FilaCobroConcesion { Expediente = "2026/9543", Fecha = new DateTime(2026, 10, 1), Haber = 28460.25M, Asiento = 4 },
                new FilaCobroConcesion { Expediente = "2026/9544", Fecha = new DateTime(2026, 8, 1), Haber = 20328.75M, Asiento = 5 }
            };

            ConcesionProyectoDTO dto = ReglaConcesionProyecto.Dto(p, concesion, ejecuciones, cobros);

            Assert.IsTrue(dto.Registrada);
            Assert.AreEqual(2502.00M, dto.ImporteReconocido);
            Assert.AreEqual(81315.00M - 2502.00M, dto.PendienteEjecutar);
            Assert.AreEqual(48789.00M, dto.Cobrado);
            Assert.AreEqual(81315.00M - 48789.00M, dto.PendienteCobrar);
            Assert.AreEqual(2, dto.Cobros.Count);
            Assert.AreEqual(0, dto.Avisos.Count);

            var ficha = new ProyectoDTO { ImporteReconocido = 2502.00M };
            ReglaConcesionProyecto.PonerConcesion(ficha, concesion, cobros);
            Assert.AreEqual("2026/9543", ficha.Expediente);
            Assert.AreEqual(1100501, ficha.AsientoConcesion);
            Assert.AreEqual(78813.00M, ficha.PendienteEjecutar);
            Assert.AreEqual(32526.00M, ficha.PendienteCobrar);

            ConcesionProyectoDTO sin = ReglaConcesionProyecto.Dto(p, null, ejecuciones, cobros);
            Assert.IsFalse(sin.Registrada);
            Assert.IsNull(sin.PendienteCobrar);
        }
    }
}
