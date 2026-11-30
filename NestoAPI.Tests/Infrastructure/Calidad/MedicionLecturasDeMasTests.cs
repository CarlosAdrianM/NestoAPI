using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Infraestructure.Calidad.Almacen;
using System;
using System.Collections.Generic;
using System.Linq;

namespace NestoAPI.Tests.Infrastructure.Calidad
{
    /// <summary>NestoAPI#914 (Carlos 30/11/26): la medición nocturna de las lecturas de más, con datos en memoria.</summary>
    [TestClass]
    public class MedicionLecturasDeMasTests
    {
        private static readonly DateTime MEDIDO = new DateTime(2026, 11, 30, 22, 5, 0);
        private static readonly DateTime DIA = new DateTime(2026, 11, 12, 9, 0, 0);

        private static SospechosoLecturaDeMas Sospechoso(string tipo, int numero, string producto, int cogidas, int? esperado, int? alLeer = null,
            int? servido = null) =>
            new SospechosoLecturaDeMas
            {
                TipoOrigen = tipo,
                NumeroOrigen = numero,
                Producto = producto,
                Descripcion = "PRODUCTO " + producto,
                Cogidas = cogidas,
                Esperado = esperado,
                EsperadoAlLeer = alLeer,
                Servido = servido,
                FechaPrimeraLectura = DIA
            };

        private static LecturaSospechosaDeMas Lectura(string tipo, int numero, string producto, string usuario, string dispositivo, int cantidad,
            int segundo, int retraso = 1) =>
            new LecturaSospechosaDeMas
            {
                TipoOrigen = tipo,
                NumeroOrigen = numero,
                Producto = producto,
                Usuario = usuario,
                Dispositivo = dispositivo,
                Cantidad = cantidad,
                FechaEscaneo = DIA.AddSeconds(segundo),
                FechaRegistro = DIA.AddSeconds(segundo + retraso)
            };

        [TestMethod]
        public void Clasificar_DosPdaConElPackingQueLoCorrige_CarreraCorregida()
        {
            var lectura = new LecturaMedicionLecturasDeMas
            {
                Sospechosos = { Sospechoso("PICK", 100100, "41262", 4, 2) },
                Lecturas =
                {
                    Lectura("PICK", 100100, "41262", @"NUEVAVISION\Pedro", "PDA-1", 2, 0),
                    Lectura("PICK", 100100, "41262", "Andre", "PDA-2", 2, 3, retraso: 95)
                },
                Packing = { new PackingSospechosoDeMas { Picking = 100100, Producto = "41262", Metidas = 2 } }
            };

            CasoLecturaDeMasDTO caso = ReglaMedicionLecturasDeMas.Clasificar("1", lectura, MEDIDO).Single();

            Assert.AreEqual(ClasesLecturaDeMas.CARRERA, caso.Clase);
            Assert.AreEqual(2, caso.DeMas);
            Assert.AreEqual("Andre y Pedro", caso.Usuarios);
            Assert.AreEqual(2, caso.Personas);
            Assert.AreEqual(2, caso.Dispositivos);
            Assert.AreEqual(95, caso.RetrasoMaximoSegundos, "La huella: Andre subió 95 s tarde");
            Assert.AreEqual("Andre", caso.SubioTarde);
            Assert.AreEqual(3, caso.SegundosEntreLecturas);
            Assert.AreEqual(DespuesLecturaDeMas.CORREGIDO_EN_PACKING, caso.Despues);
            Assert.AreEqual(MEDIDO, caso.MedidoEl);
        }

        [TestMethod]
        public void Clasificar_ElPackingMetioDeMas_SalioDeMas()
        {
            var lectura = new LecturaMedicionLecturasDeMas
            {
                Sospechosos = { Sospechoso("PICK", 100100, "A", 3, 2, servido: 2) },
                Lecturas = { Lectura("PICK", 100100, "A", "Pedro", "PDA-1", 2, 0), Lectura("PICK", 100100, "A", "Andre", "PDA-2", 1, 2) },
                Packing = { new PackingSospechosoDeMas { Picking = 100100, Producto = "A", Metidas = 3 } }
            };

            CasoLecturaDeMasDTO caso = ReglaMedicionLecturasDeMas.Clasificar("1", lectura, MEDIDO).Single();

            Assert.AreEqual(DespuesLecturaDeMas.SALIO_DE_MAS, caso.Despues);
            Assert.AreEqual(1, caso.UnidadesDespues);
        }

        [TestMethod]
        public void Clasificar_SinPackingConAriadna_NoSeSabe()
        {
            var lectura = new LecturaMedicionLecturasDeMas
            {
                Sospechosos = { Sospechoso("PICK", 100100, "A", 3, 2) },
                Lecturas = { Lectura("PICK", 100100, "A", "Pedro", "PDA-1", 2, 0), Lectura("PICK", 100100, "A", "Andre", "PDA-2", 1, 2) }
            };

            Assert.AreEqual(DespuesLecturaDeMas.SIN_PACKING, ReglaMedicionLecturasDeMas.Clasificar("1", lectura, MEDIDO).Single().Despues);
        }

        [TestMethod]
        public void Clasificar_UnSoloDispositivo_OtraCausaAparte()
        {
            var lectura = new LecturaMedicionLecturasDeMas
            {
                Sospechosos = { Sospechoso("PICK", 100100, "A", 2, 1) },
                Lecturas = { Lectura("PICK", 100100, "A", "Pedro", "PDA-1", 1, 0), Lectura("PICK", 100100, "A", "Pedro", "PDA-1", 1, 2) }
            };

            CasoLecturaDeMasDTO caso = ReglaMedicionLecturasDeMas.Clasificar("1", lectura, MEDIDO).Single();

            Assert.AreEqual(ClasesLecturaDeMas.UN_SOLO_DISPOSITIVO, caso.Clase);
            Assert.IsNull(caso.SegundosEntreLecturas);
        }

        [TestMethod]
        public void Clasificar_ElMismoUsuarioEnDosPda_EsCarrera()
        {
            var lectura = new LecturaMedicionLecturasDeMas
            {
                Sospechosos = { Sospechoso("PICK", 100100, "A", 2, 1) },
                Lecturas = { Lectura("PICK", 100100, "A", "Pedro", "PDA-1", 1, 0), Lectura("PICK", 100100, "A", "Pedro", "PDA-2", 1, 5) }
            };

            Assert.AreEqual(ClasesLecturaDeMas.CARRERA, ReglaMedicionLecturasDeMas.Clasificar("1", lectura, MEDIDO).Single().Clase);
        }

        [TestMethod]
        public void Clasificar_PedidoSacadoDelPicking_Descartado()
        {
            var lectura = new LecturaMedicionLecturasDeMas { Sospechosos = { Sospechoso("PICK", 100033, "12485", 2, null) } };

            CasoLecturaDeMasDTO caso = ReglaMedicionLecturasDeMas.Clasificar("1", lectura, MEDIDO).Single();

            Assert.AreEqual(ClasesLecturaDeMas.DESCARTADO, caso.Clase);
            Assert.AreEqual(MotivosDescarteLecturaDeMas.FUERA_DEL_PICKING, caso.MotivoDescarte);
        }

        [TestMethod]
        public void Clasificar_LineasCambiadasDespuesDeLeer_Descartado()
        {
            // Cuando se leyó, las paradas pedían 4 (TotalParada); hoy el picking solo tiene 2 (se cambió la línea o se sacó un pedido)
            var lectura = new LecturaMedicionLecturasDeMas
            {
                Sospechosos = { Sospechoso("PICK", 100100, "A", 4, 2, alLeer: 4) },
                Lecturas = { Lectura("PICK", 100100, "A", "Pedro", "PDA-1", 2, 0), Lectura("PICK", 100100, "A", "Andre", "PDA-2", 2, 2) }
            };

            CasoLecturaDeMasDTO caso = ReglaMedicionLecturasDeMas.Clasificar("1", lectura, MEDIDO).Single();

            Assert.AreEqual(ClasesLecturaDeMas.DESCARTADO, caso.Clase);
            Assert.AreEqual(MotivosDescarteLecturaDeMas.ESPERADO_CAMBIADO, caso.MotivoDescarte);
        }

        [TestMethod]
        public void Clasificar_LineasCambiadasPeroAunAsiDeMas_CuentaSobreLoDeEntonces()
        {
            var lectura = new LecturaMedicionLecturasDeMas
            {
                Sospechosos = { Sospechoso("PICK", 100100, "A", 5, 2, alLeer: 4) },
                Lecturas = { Lectura("PICK", 100100, "A", "Pedro", "PDA-1", 4, 0), Lectura("PICK", 100100, "A", "Andre", "PDA-2", 1, 2) }
            };

            CasoLecturaDeMasDTO caso = ReglaMedicionLecturasDeMas.Clasificar("1", lectura, MEDIDO).Single();

            Assert.AreEqual(ClasesLecturaDeMas.CARRERA, caso.Clase);
            Assert.AreEqual(1, caso.DeMas);
        }

        [TestMethod]
        public void Clasificar_ReposicionConSobraEnLaTienda()
        {
            var lectura = new LecturaMedicionLecturasDeMas
            {
                Sospechosos = { Sospechoso("REPO", 81200, "B", 3, 2), Sospechoso("REPO", 81201, "C", 2, 1) },
                Lecturas =
                {
                    Lectura("REPO", 81200, "B", "Pedro", "PDA-1", 2, 0), Lectura("REPO", 81200, "B", "Andre", "PDA-2", 1, 1),
                    Lectura("REPO", 81201, "C", "Pedro", "PDA-1", 1, 0), Lectura("REPO", 81201, "C", "Andre", "PDA-2", 1, 1)
                },
                Diferencias = { new DiferenciaReposicionDeMas { Traspaso = 81200, Producto = "B", Diferencia = 1 } }
            };

            List<CasoLecturaDeMasDTO> casos = ReglaMedicionLecturasDeMas.Clasificar("1", lectura, MEDIDO);

            Assert.AreEqual(DespuesLecturaDeMas.SOBRA_EN_TIENDA, casos.Single(c => c.NumeroOrigen == 81200).Despues);
            Assert.AreEqual(1, casos.Single(c => c.NumeroOrigen == 81200).UnidadesDespues);
            Assert.AreEqual(DespuesLecturaDeMas.SIN_SOBRA_APUNTADA, casos.Single(c => c.NumeroOrigen == 81201).Despues);
        }

        [TestMethod]
        public void Clasificar_ReposicionSinLaTablaDeDiferencias_NoSeSabe()
        {
            var lectura = new LecturaMedicionLecturasDeMas
            {
                HayDiferencias = false,
                Sospechosos = { Sospechoso("REPO", 81200, "B", 3, 2) },
                Lecturas = { Lectura("REPO", 81200, "B", "Pedro", "PDA-1", 3, 0) }
            };

            Assert.AreEqual(DespuesLecturaDeMas.SIN_DATOS_TIENDA, ReglaMedicionLecturasDeMas.Clasificar("1", lectura, MEDIDO).Single().Despues);
        }

        [TestMethod]
        public void Resumir_SeparaCarrerasUnSoloDispositivoYDescartados()
        {
            var casos = new List<CasoLecturaDeMasDTO>
            {
                new CasoLecturaDeMasDTO { Clase = ClasesLecturaDeMas.CARRERA, TipoOrigen = "PICK", NumeroOrigen = 1, DeMas = 2, Despues = DespuesLecturaDeMas.SALIO_DE_MAS },
                new CasoLecturaDeMasDTO { Clase = ClasesLecturaDeMas.CARRERA, TipoOrigen = "REPO", NumeroOrigen = 2, DeMas = 1, Despues = DespuesLecturaDeMas.SOBRA_EN_TIENDA },
                new CasoLecturaDeMasDTO { Clase = ClasesLecturaDeMas.UN_SOLO_DISPOSITIVO, TipoOrigen = "PICK", NumeroOrigen = 3, DeMas = 1 },
                new CasoLecturaDeMasDTO { Clase = ClasesLecturaDeMas.DESCARTADO, MotivoDescarte = MotivosDescarteLecturaDeMas.FUERA_DEL_PICKING }
            };

            ResumenLecturasDeMasDTO r = ReglaMedicionLecturasDeMas.Resumir(casos);

            Assert.AreEqual(2, r.Carrera.Casos);
            Assert.AreEqual(3, r.Carrera.Unidades);
            Assert.AreEqual(1, r.Carrera.Pickings);
            Assert.AreEqual(1, r.Carrera.Reposiciones);
            Assert.AreEqual(1, r.UnSoloDispositivo.Casos);
            Assert.AreEqual(1, r.Descartados);
            Assert.AreEqual(1, r.DescartadosPorMotivo[MotivosDescarteLecturaDeMas.FUERA_DEL_PICKING]);
            StringAssert.Contains(ReglaMedicionLecturasDeMas.Frase(r), "Carreras de dos PDA: 2 (3 unidades; 1 salieron de más en el packing; 1 llegaron de más a la tienda)");
        }

        // ============================================================ Servicio y job

        [TestMethod]
        public void Medir_ConLaTabla_GuardaElPeriodo()
        {
            ILectorLecturasDeMas lector = A.Fake<ILectorLecturasDeMas>();
            IRepositorioLecturasDeMas repo = A.Fake<IRepositorioLecturasDeMas>();
            A.CallTo(() => repo.TablaExiste()).Returns(true);
            A.CallTo(() => lector.Leer("1", new DateTime(2026, 10, 1), new DateTime(2026, 12, 1))).Returns(new LecturaMedicionLecturasDeMas
            {
                Sospechosos = { Sospechoso("PICK", 100100, "A", 2, 1) },
                Lecturas = { Lectura("PICK", 100100, "A", "Pedro", "PDA-1", 1, 0), Lectura("PICK", 100100, "A", "Andre", "PDA-2", 1, 2) }
            });
            var servicio = new ServicioLecturasDeMas(() => lector, () => repo, () => MEDIDO);

            LecturasDeMasMedidasDTO r = servicio.Medir("1", new DateTime(2026, 10, 1), new DateTime(2026, 12, 1));

            Assert.AreEqual(1, r.Resumen.Carrera.Casos);
            Assert.IsNull(r.Aviso);
            A.CallTo(() => repo.Guardar("1", new DateTime(2026, 10, 1), new DateTime(2026, 12, 1),
                A<IReadOnlyCollection<CasoLecturaDeMasDTO>>.That.Matches(c => c.Count == 1))).MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public void Job_SinLaTabla_NoGuardaYDejaElResumenEnElmah()
        {
            ILectorLecturasDeMas lector = A.Fake<ILectorLecturasDeMas>();
            IRepositorioLecturasDeMas repo = A.Fake<IRepositorioLecturasDeMas>();
            A.CallTo(() => repo.TablaExiste()).Returns(false);
            A.CallTo(() => lector.Leer(A<string>._, A<DateTime>._, A<DateTime>._)).Returns(new LecturaMedicionLecturasDeMas());
            var registrados = new List<Exception>();

            LecturasDeMasMedidasDTO r = LecturasDeMasJobsService.Ejecutar("1", new DateTime(2026, 10, 1), new DateTime(2026, 12, 1), "Carlos",
                new ServicioLecturasDeMas(() => lector, () => repo, () => MEDIDO), registrados.Add);

            Assert.IsNotNull(r);
            A.CallTo(() => repo.Guardar(A<string>._, A<DateTime>._, A<DateTime>._, A<IReadOnlyCollection<CasoLecturaDeMasDTO>>._)).MustNotHaveHappened();
            StringAssert.Contains(registrados.Single().Message, "Issue914l");
            StringAssert.Contains(registrados.Single().Message, "Carreras de dos PDA: 0");
        }

        [TestMethod]
        public void Job_SiFalla_ElmahYNoRompe()
        {
            ILectorLecturasDeMas lector = A.Fake<ILectorLecturasDeMas>();
            A.CallTo(() => lector.Leer(A<string>._, A<DateTime>._, A<DateTime>._)).Throws(new InvalidOperationException("timeout"));
            var registrados = new List<Exception>();

            Assert.IsNull(LecturasDeMasJobsService.Ejecutar("1", new DateTime(2026, 10, 1), new DateTime(2026, 12, 1), null,
                new ServicioLecturasDeMas(() => lector, () => A.Fake<IRepositorioLecturasDeMas>(), () => MEDIDO), registrados.Add));
            StringAssert.Contains(registrados.Single().Message, "ha fallado");
        }

        [DataTestMethod]
        [DataRow("2026-11-30 10:00", "2026-11-30 22:00")] // lunes en horario → las 22:00 de hoy
        [DataRow("2026-11-30 21:30", "2026-11-30 22:00")] // lunes después de las 20 → las 22:00 igual
        [DataRow("2026-11-30 22:30", "2026-11-30 22:30")] // ya es de noche → ya
        [DataRow("2026-12-05 11:00", "2026-12-05 11:00")] // sábado → ya
        public void ProximaFranja(string ahora, string esperado)
        {
            Assert.AreEqual(DateTime.Parse(esperado), LecturasDeMasJobsService.ProximaFranja(DateTime.Parse(ahora)));
        }

        [TestMethod]
        public void Consultar_SinLaTabla_AvisoConElScript()
        {
            IRepositorioLecturasDeMas repo = A.Fake<IRepositorioLecturasDeMas>();
            A.CallTo(() => repo.TablaExiste()).Returns(false);

            LecturasDeMasMedidasDTO r = new ServicioLecturasDeMas(() => A.Fake<ILectorLecturasDeMas>(), () => repo).Consultar("1", new DateTime(2026, 10, 1), new DateTime(2026, 12, 1));

            StringAssert.Contains(r.Aviso, "Scripts/Issue914l_CalidadLecturasDeMas.sql");
            Assert.AreEqual(0, r.Casos.Count);
        }

        [TestMethod]
        public void Consultar_PrimeroLasCarreras()
        {
            IRepositorioLecturasDeMas repo = A.Fake<IRepositorioLecturasDeMas>();
            A.CallTo(() => repo.TablaExiste()).Returns(true);
            A.CallTo(() => repo.Leer(A<string>._, A<DateTime>._, A<DateTime>._)).Returns(new List<CasoLecturaDeMasDTO>
            {
                new CasoLecturaDeMasDTO { Clase = ClasesLecturaDeMas.DESCARTADO, FechaPrimeraLectura = DIA, MedidoEl = MEDIDO },
                new CasoLecturaDeMasDTO { Clase = ClasesLecturaDeMas.CARRERA, FechaPrimeraLectura = DIA.AddDays(-3), DeMas = 2, MedidoEl = MEDIDO.AddDays(-1) }
            });

            LecturasDeMasMedidasDTO r = new ServicioLecturasDeMas(() => A.Fake<ILectorLecturasDeMas>(), () => repo).Consultar("1", new DateTime(2026, 10, 1), new DateTime(2026, 12, 1));

            Assert.AreEqual(ClasesLecturaDeMas.CARRERA, r.Casos[0].Clase);
            Assert.AreEqual(MEDIDO, r.MedidoEl);
            Assert.AreEqual(2, r.Resumen.Carrera.Unidades);
        }

        // ============================================================ Resumen de Almacén (señal informativa)

        [TestMethod]
        public void ResumenAlmacen_LasLecturasDeMasVanAparteYPorQuienSubioTarde()
        {
            var lectura = new LecturaCalidadAlmacen();
            lectura.LecturasDeMas.Add(new LecturaDeMasEventoAlmacen { Usuario = @"NUEVAVISION\Andre", Unidades = 2 });
            lectura.LecturasDeMas.Add(new LecturaDeMasEventoAlmacen { Usuario = "Andre", Unidades = 1 });
            lectura.LecturasDeMas.Add(new LecturaDeMasEventoAlmacen { Usuario = "Pedro", Unidades = 1 });
            lectura.PrimeraLecturaDeMas = DIA;

            ResumenCalidadAlmacenDTO r = ServicioCalidadAlmacen.Resumir(new CalculoCalidadAlmacen { Empresa = "1", Lectura = lectura });

            Assert.AreEqual(3, r.LecturasDeMas.Total.Veces);
            Assert.AreEqual(4, r.LecturasDeMas.Total.Unidades);
            Assert.AreEqual("Andre", r.LecturasDeMas.PorUsuario[0].Usuario);
            Assert.AreEqual(3, r.LecturasDeMas.PorUsuario[0].Unidades);
            Assert.AreEqual(DIA, r.LecturasDeMas.EvaluadoDesde);
            Assert.IsFalse(r.IndicadoresOficiales.Contains("LecturaDeMas"), "No cuenta en los oficiales del preparador");
        }
    }
}
