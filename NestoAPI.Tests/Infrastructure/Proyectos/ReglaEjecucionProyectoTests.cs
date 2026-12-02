using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Infraestructure;
using NestoAPI.Infraestructure.Proyectos;
using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Linq;

namespace NestoAPI.Tests.Infrastructure.Proyectos
{
    /// <summary>NestoAPI#901 corte 2a: la regla (pura) del ingreso reconocido por horas ejecutadas.</summary>
    [TestClass]
    public class ReglaEjecucionProyectoTests
    {
        private static readonly DateTime HOY = new DateTime(2026, 12, 2, 10, 0, 0);

        private static FilaProyecto Curso(decimal presupuesto = 45954.00M, decimal horas = 360, string codigo = "IMPP0108-9545", string producto = null) => new FilaProyecto
        {
            Id = 1,
            Empresa = "1",
            Codigo = codigo,
            Nombre = "Curso " + codigo,
            Tipo = "CursoSEPE",
            FechaDesde = new DateTime(2026, 10, 1),
            FechaHasta = new DateTime(2027, 3, 15),
            Estado = ReglasProyectos.ESTADO_ABIERTO,
            Producto = producto,
            PresupuestoIngresos = presupuesto,
            HorasTotales = horas,
            SesionesTotales = 72,
            Delegacion = "ALC"
        };

        private static FilaEjecucion Hecha(int id, DateTime fecha, decimal horas, decimal importe, int? asiento = 1) => new FilaEjecucion
        {
            Id = id, ProyectoId = 1, Empresa = "1", Fecha = fecha, Horas = horas, Importe = importe, Asiento = asiento,
            Origen = ReglaEjecucionProyecto.ORIGEN_CONTABILIZADA
        };

        private static DecisionEjecucion Decidir(FilaProyecto p, IEnumerable<FilaEjecucion> hechas, DateTime fecha, decimal horas, int? sesiones = null,
            bool confirmar = false, string concepto = null) =>
            ReglaEjecucionProyecto.Decidir(new ContextoEjecucion { Proyecto = p, Ejecuciones = hechas?.ToList() ?? new List<FilaEjecucion>() }, 1,
                new PeticionEjecucion { Fecha = fecha, Horas = horas, Sesiones = sesiones, Confirmar = confirmar, Concepto = concepto }, "Carlos", HOY);

        // ------------------------------------------------------------ Cálculo

        [TestMethod]
        public void CasoReal_Octubre20Horas_2553()
        {
            // 45.954 × 20 / 360 = 2.553,00 (el asiento 1207400 hecho a mano)
            DecisionEjecucion d = Decidir(Curso(), null, new DateTime(2026, 10, 31), 20, 4);
            Assert.IsNull(d.Error);
            Assert.AreEqual(2553.00M, d.Nueva.Importe);
            Assert.AreEqual("SUBV_1026", d.Nueva.Documento);
            Assert.AreEqual("IMPP0108 31/10/26 4 sesiones (20 horas)", d.Nueva.Concepto);
            Assert.AreEqual(20M, d.HorasAcumuladas);
            Assert.AreEqual(2553.00M, d.ImporteAcumulado);
            Assert.AreEqual(0, d.Avisos.Count, string.Join(" | ", d.Avisos));
        }

        [TestMethod]
        public void Noviembre_SeCalculaSobreLoAcumulado_YLaUltimaCierraElPresupuesto()
        {
            var hechas = new List<FilaEjecucion> { Hecha(1, new DateTime(2026, 10, 31), 20, 2553.00M) };
            DecisionEjecucion noviembre = Decidir(Curso(), hechas, new DateTime(2026, 11, 30), 40);
            Assert.AreEqual(5106.00M, noviembre.Nueva.Importe); // 45.954 × 60 / 360 = 7.659 − 2.553
            hechas.Add(Hecha(2, new DateTime(2026, 11, 30), 40, noviembre.Nueva.Importe));

            DecisionEjecucion ultima = Decidir(Curso(), hechas, new DateTime(2026, 11, 30), 300, confirmar: true);
            Assert.IsNull(ultima.Error);
            Assert.AreEqual(45954.00M - 2553.00M - 5106.00M, ultima.Nueva.Importe);
            Assert.AreEqual(45954.00M, ultima.ImporteAcumulado);
        }

        [TestMethod]
        public void HorasConDecimalesPeriodicos_LaSumaEsElPresupuestoExacto()
        {
            // 650 h y 81.315 €: 125,10 €/h, con horas de dos decimales salen tres decimales y hay que redondear cada mes.
            FilaProyecto p = Curso(81315.00M, 650, "IMPE0210-9543");
            decimal[] horasPorMes = { 0.05M, 0.05M, 7.25M, 13.33M, 21.17M, 33.5M, 0.01M, 44.44M, 61.11M, 99.99M, 120.01M, 3.33M, 66.67M, 55.55M };
            var hechas = new List<FilaEjecucion>();
            DateTime fecha = new DateTime(2026, 1, 31);
            bool algunoDistintoDelIngenuo = false;
            foreach (decimal h in horasPorMes.Concat(new[] { 650M - horasPorMes.Sum() }))
            {
                DecisionEjecucion d = Decidir(p, hechas, fecha, h, confirmar: true);
                Assert.IsNull(d.Error, d.Error?.Mensaje);
                if (d.Nueva.Importe != RoundingHelper.DosDecimalesRound(81315.00M * h / 650M))
                {
                    algunoDistintoDelIngenuo = true;
                }
                hechas.Add(Hecha(hechas.Count + 1, fecha, h, d.Nueva.Importe));
                fecha = fecha.AddDays(1);
            }
            Assert.AreEqual(650M, hechas.Sum(e => e.Horas));
            Assert.AreEqual(81315.00M, hechas.Sum(e => e.Importe));
            Assert.IsTrue(algunoDistintoDelIngenuo, "El acumulado tiene que compensar algún redondeo");
        }

        [TestMethod]
        public void TresTercios_UnoSeLlevaElCentimo()
        {
            FilaProyecto p = Curso(1000M, 3);
            var hechas = new List<FilaEjecucion>();
            for (int i = 0; i < 3; i++)
            {
                DecisionEjecucion d = Decidir(p, hechas, new DateTime(2026, 9 + i, 28), 1, confirmar: true);
                hechas.Add(Hecha(i + 1, d.Nueva.Fecha, 1, d.Nueva.Importe));
            }
            CollectionAssert.AreEqual(new[] { 333.33M, 333.34M, 333.33M }, hechas.Select(e => e.Importe).ToArray());
            Assert.AreEqual(1000M, hechas.Sum(e => e.Importe));
        }

        // ------------------------------------------------------------ Validaciones

        [TestMethod]
        public void ProyectoCerrado_409()
        {
            FilaProyecto p = Curso();
            p.Estado = ReglasProyectos.ESTADO_CERRADO;
            Assert.AreEqual("PROYECTO_CERRADO", Decidir(p, null, new DateTime(2026, 11, 30), 20).Error.Codigo);
        }

        [TestMethod]
        public void SinPresupuestoOSinHoras_409ConElMensaje()
        {
            FilaProyecto sinPresupuesto = Curso();
            sinPresupuesto.PresupuestoIngresos = null;
            FilaProyecto sinHoras = Curso();
            sinHoras.HorasTotales = null;
            foreach (FilaProyecto p in new[] { sinPresupuesto, sinHoras })
            {
                ErrorProyecto e = Decidir(p, null, new DateTime(2026, 11, 30), 20).Error;
                Assert.AreEqual("SIN_PRESUPUESTO_U_HORAS", e.Codigo);
                Assert.AreEqual(TipoErrorProyecto.Conflicto, e.Tipo);
                Assert.AreEqual("Ponga en el proyecto el presupuesto de ingresos y las horas totales antes de contabilizar horas.", e.Mensaje);
            }
        }

        [TestMethod]
        public void ProyectoQueNoExiste_404()
        {
            Assert.AreEqual(TipoErrorProyecto.NoExiste, Decidir(null, null, new DateTime(2026, 11, 30), 20).Error.Tipo);
        }

        [DataTestMethod]
        [DataRow(0)]
        [DataRow(-5)]
        [DataRow(2.345)]
        public void HorasMalas_400(double horas)
        {
            Assert.AreEqual(TipoErrorProyecto.Invalido, Decidir(Curso(), null, new DateTime(2026, 11, 30), (decimal)horas).Error.Tipo);
        }

        [TestMethod]
        public void HorasDeMas_409DiciendoCuantasQuedan()
        {
            var hechas = new List<FilaEjecucion> { Hecha(1, new DateTime(2026, 10, 31), 350, 44677.50M) };
            ErrorProyecto e = Decidir(Curso(), hechas, new DateTime(2026, 11, 30), 20).Error;
            Assert.AreEqual("HORAS_DE_MAS", e.Codigo);
            StringAssert.Contains(e.Mensaje, "quedan 10 horas");
        }

        [TestMethod]
        public void SinFecha_400_YFechaMuyAdelantada_400()
        {
            DecisionEjecucion sinFecha = ReglaEjecucionProyecto.Decidir(new ContextoEjecucion { Proyecto = Curso() }, 1,
                new PeticionEjecucion { Horas = 20 }, "Carlos", HOY);
            Assert.AreEqual(TipoErrorProyecto.Invalido, sinFecha.Error.Tipo);
            Assert.AreEqual("FECHA_FUTURA", Decidir(Curso(), null, new DateTime(2026, 12, 31), 20).Error.Codigo);
            Assert.IsNull(Decidir(Curso(), null, HOY.Date.AddDays(ReglaEjecucionProyecto.DIAS_ADELANTO_MAXIMO), 20).Error);
        }

        [TestMethod]
        public void FechaQueNoEsFinDeMes_YFueraDelProyecto_SoloAvisan()
        {
            DecisionEjecucion d = Decidir(Curso(), null, new DateTime(2026, 9, 15), 20);
            Assert.IsNull(d.Error);
            Assert.IsTrue(d.Avisos.Any(a => a.Contains("no es fin de mes")));
            Assert.IsTrue(d.Avisos.Any(a => a.Contains("fuera de las fechas")));
        }

        [TestMethod]
        public void OtraDelMismoMes_Avisa_YLaIdentica409SalvoConfirmar()
        {
            var hechas = new List<FilaEjecucion> { Hecha(1, new DateTime(2026, 10, 31), 20, 2553.00M) };
            DecisionEjecucion otra = Decidir(Curso(), hechas, new DateTime(2026, 10, 31), 15);
            Assert.IsNull(otra.Error);
            Assert.IsTrue(otra.Avisos.Any(a => a.Contains("octubre de 2026")), string.Join(" | ", otra.Avisos));

            Assert.AreEqual("EJECUCION_REPETIDA", Decidir(Curso(), hechas, new DateTime(2026, 10, 31), 20).Error.Codigo);
            DecisionEjecucion confirmada = Decidir(Curso(), hechas, new DateTime(2026, 10, 31), 20, confirmar: true);
            Assert.IsNull(confirmada.Error);
            Assert.AreEqual(2553.00M, confirmada.Nueva.Importe);
        }

        [TestMethod]
        public void UnaSinAsiento_Avisa()
        {
            var hechas = new List<FilaEjecucion> { Hecha(7, new DateTime(2026, 10, 31), 20, 2553.00M, asiento: null) };
            DecisionEjecucion d = Decidir(Curso(), hechas, new DateTime(2026, 11, 30), 20);
            Assert.IsTrue(d.Avisos.Any(a => a.Contains("ejecución 7") && a.Contains("no tiene asiento")));
        }

        [TestMethod]
        public void Concepto_PorDefectoConProductoOSinSesiones_YElPropioComoMucho50()
        {
            Assert.AreEqual("IMPE0210 30/11/26 (12,5 horas)",
                ReglaEjecucionProyecto.ConceptoPorDefecto(Curso(codigo: "X-1", producto: "IMPE0210"), new DateTime(2026, 11, 30), 12.5M, null));
            Assert.AreEqual("IMPP0108 30/11/26 1 sesión (1 hora)",
                ReglaEjecucionProyecto.ConceptoPorDefecto(Curso(), new DateTime(2026, 11, 30), 1, 1));
            Assert.AreEqual(TipoErrorProyecto.Invalido, Decidir(Curso(), null, new DateTime(2026, 11, 30), 20, concepto: new string('x', 51)).Error.Tipo);
            Assert.AreEqual("Mi concepto", Decidir(Curso(), null, new DateTime(2026, 11, 30), 20, concepto: "  Mi concepto ").Nueva.Concepto);
        }

        [TestMethod]
        public void Lineas_CalcanElAsientoDeOctubre()
        {
            FilaEjecucion e = Decidir(Curso(), null, new DateTime(2026, 10, 31), 20, 4).Nueva;
            List<PreContabilidad> lineas = ReglaEjecucionProyecto.Lineas(e, "ALC", @"NUEVAVISION\Carlos", HOY);
            Assert.AreEqual(2, lineas.Count);
            PreContabilidad debe = lineas[0], haber = lineas[1];
            Assert.AreEqual("52200000", debe.Nº_Cuenta);
            Assert.AreEqual(2553.00M, debe.Debe);
            Assert.AreEqual(0M, debe.Haber);
            Assert.AreEqual("74000005", haber.Nº_Cuenta);
            Assert.AreEqual(2553.00M, haber.Haber);
            Assert.AreEqual(0M, haber.Debe);
            foreach (PreContabilidad l in lineas)
            {
                Assert.AreEqual("1", l.Empresa);
                Assert.AreEqual(new DateTime(2026, 10, 31), l.Fecha);
                Assert.AreEqual("SUBV_1026", l.Nº_Documento);
                Assert.AreEqual("IMPP0108 31/10/26 4 sesiones (20 horas)", l.Concepto);
                Assert.AreEqual("ALC", l.Delegación);
                Assert.AreEqual("VAR", l.FormaVenta);
                Assert.IsNull(l.Departamento);
                Assert.IsNull(l.CentroCoste);
                Assert.AreEqual(Constantes.TiposExtractoCliente.SIN_ESPECIFICAR, l.TipoApunte);
                Assert.AreEqual(Constantes.Contabilidad.TiposCuenta.CUENTA_CONTABLE, l.TipoCuenta);
                Assert.AreEqual(ReglaEjecucionProyecto.DIARIO, l.Diario);
                Assert.AreEqual(@"NUEVAVISION\Carlos", l.Usuario);
            }
            Assert.AreEqual(lineas.Sum(l => l.Debe), lineas.Sum(l => l.Haber));
        }

        [TestMethod]
        public void Delegacion_LaDelProyectoOALC()
        {
            FilaProyecto p = Curso();
            p.Delegacion = null;
            Assert.AreEqual("ALC", ReglaEjecucionProyecto.Delegacion(p));
            p.Delegacion = "rei";
            Assert.AreEqual("REI", ReglaEjecucionProyecto.Delegacion(p));
        }

        // ------------------------------------------------------------ Adoptar

        private static FilaApunteContable ApunteOctubre(string cuenta = "74000005", decimal debe = 0, decimal haber = 2553.00M) => new FilaApunteContable
        {
            Empresa = "1", NumeroOrden = 7147718, Cuenta = cuenta, Fecha = new DateTime(2026, 10, 31), Asiento = 1207400,
            Documento = "SUBV_1026", Concepto = "IMPP0108 21/10/26 4 sesiones (20 horas)", Debe = debe, Haber = haber
        };

        private static DecisionEjecucion Adoptar(FilaApunteContable apunte, decimal horas = 20, FilaEjecucion yaAdoptado = null, FilaProyecto p = null) =>
            ReglaEjecucionProyecto.DecidirAdopcion(new ContextoEjecucion { Proyecto = p ?? Curso(), Apunte = apunte, EjecucionDelApunte = yaAdoptado },
                1, 7147718, horas, 4, "Carlos", HOY);

        [TestMethod]
        public void Adoptar_ElDeOctubre()
        {
            DecisionEjecucion d = Adoptar(ApunteOctubre());
            Assert.IsNull(d.Error);
            Assert.AreEqual(0, d.Avisos.Count, string.Join(" | ", d.Avisos));
            Assert.AreEqual(ReglaEjecucionProyecto.ORIGEN_ADOPTADA, d.Nueva.Origen);
            Assert.AreEqual(2553.00M, d.Nueva.Importe);
            Assert.AreEqual(1207400, d.Nueva.Asiento);
            Assert.AreEqual(7147718, d.Nueva.NumeroOrdenApunteIngreso);
            Assert.AreEqual(new DateTime(2026, 10, 31), d.Nueva.Fecha);
        }

        [TestMethod]
        public void Adoptar_ConOtroImporte_Avisa()
        {
            DecisionEjecucion d = Adoptar(ApunteOctubre(haber: 2500M));
            Assert.IsNull(d.Error);
            Assert.IsTrue(d.Avisos.Any(a => a.Contains("2.553,00 €")), string.Join(" | ", d.Avisos));
        }

        [TestMethod]
        public void Adoptar_Errores()
        {
            Assert.AreEqual("APUNTE_NO_EXISTE", Adoptar(null).Error.Codigo);
            Assert.AreEqual("CUENTA_NO_ES_SUBVENCION", Adoptar(ApunteOctubre(cuenta: "74000001")).Error.Codigo);
            Assert.AreEqual("APUNTE_NO_AL_HABER", Adoptar(ApunteOctubre(debe: 2553M, haber: 0)).Error.Codigo);
            Assert.AreEqual("APUNTE_YA_ADOPTADO", Adoptar(ApunteOctubre(), yaAdoptado: Hecha(3, new DateTime(2026, 10, 31), 20, 2553M)).Error.Codigo);
            Assert.AreEqual("HORAS_DE_MAS", Adoptar(ApunteOctubre(), horas: 361).Error.Codigo);
        }
    }
}
