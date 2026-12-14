using System;
using System.Collections.Generic;
using System.Data.Entity;
using System.Linq;
using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Infraestructure.Agencias;
using NestoAPI.Models;

namespace NestoAPI.Tests.Infrastructure.Agencias
{
    /// <summary>
    /// Job que rellena ComparativaAgenciaSombra. Se fakea NVEntities con DbSets en memoria (sync).
    /// Usa las tarifas reales (GLS vs CTT sombra): en Peninsular CTT es más barata, así que la sombra
    /// gana. No se asignan importes exactos; se valida la mecánica (fila correcta, idempotencia, filtros).
    /// </summary>
    [TestClass]
    public class ComparativaAgenciaSombraJobsServiceTests
    {
        private NVEntities db;
        private List<AgenciaTransporte> agencias;
        private List<EnviosAgencia> envios;
        private List<ComparativaAgenciaSombra> comparativas;

        [TestInitialize]
        public void Setup()
        {
            db = A.Fake<NVEntities>();
            agencias = new List<AgenciaTransporte>
            {
                new AgenciaTransporte { Numero = 1, Empresa = "1  ", Nombre = "GLS", RecargoCombustible = 0.1055m, EsSombra = false },
                new AgenciaTransporte { Numero = 13, Empresa = "1  ", Nombre = "CTT", RecargoCombustible = 0m, EsSombra = true }
            };
            envios = new List<EnviosAgencia>();
            comparativas = new List<ComparativaAgenciaSombra>();

            A.CallTo(() => db.AgenciasTransportes).Returns(FakeSet(agencias));
            A.CallTo(() => db.EnviosAgencias).Returns(FakeSet(envios));
            A.CallTo(() => db.ComparativaAgenciaSombras).Returns(FakeSet(comparativas));
            A.CallTo(() => db.SaveChanges()).Returns(1);
        }

        private EnviosAgencia EnvioPeninsular(int numero, short estado, decimal peso, decimal reembolso = 0m, int agencia = 1)
            => new EnviosAgencia
            {
                Numero = numero,
                Empresa = "1  ",
                Pedido = 90000 + numero,
                Agencia = agencia,
                Estado = estado,
                Peso = peso,
                Reembolso = reembolso,
                CodPostal = "08001", // Barcelona -> Peninsular
                Fecha = DateTime.Today
            };

        [TestMethod]
        public void RegistrarComparativas_EnvioPeninsular_RegistraLaSombraComoGanadora()
        {
            envios.Add(EnvioPeninsular(100, Constantes.Agencias.ESTADO_EN_CURSO, peso: 3m));

            int insertados = new ComparativaAgenciaSombraJobsService(db).RegistrarComparativas(30);

            Assert.AreEqual(1, insertados);
            Assert.AreEqual(1, comparativas.Count);
            var fila = comparativas.Single();
            Assert.AreEqual(100, fila.NumeroEnvio);
            Assert.AreEqual(1, fila.AgenciaRealId);
            Assert.AreEqual(13, fila.AgenciaSombraId);             // CTT
            Assert.IsTrue(fila.SombraGana, "En Peninsular CTT es más barata que GLS.");
            Assert.IsTrue(fila.Ahorro > 0);
            Assert.AreEqual("Peninsular", fila.Zona);
        }

        [TestMethod]
        public void RegistrarComparativas_SaltaPendientesYSinPeso()
        {
            envios.Add(EnvioPeninsular(101, Constantes.Agencias.ESTADO_PENDIENTE, peso: 3m)); // pendiente
            envios.Add(EnvioPeninsular(102, Constantes.Agencias.ESTADO_EN_CURSO, peso: 0m));   // sin peso

            int insertados = new ComparativaAgenciaSombraJobsService(db).RegistrarComparativas(30);

            Assert.AreEqual(0, insertados);
            Assert.AreEqual(0, comparativas.Count);
        }

        [TestMethod]
        public void RegistrarComparativas_EsIdempotente()
        {
            envios.Add(EnvioPeninsular(100, Constantes.Agencias.ESTADO_EN_CURSO, peso: 3m));
            comparativas.Add(new ComparativaAgenciaSombra { NumeroEnvio = 100 }); // ya registrado

            int insertados = new ComparativaAgenciaSombraJobsService(db).RegistrarComparativas(30);

            Assert.AreEqual(0, insertados, "Un envío ya registrado no se vuelve a insertar.");
            Assert.AreEqual(1, comparativas.Count);
        }

        [TestMethod]
        public void RegistrarComparativas_SinAgenciasSombra_NoHaceNada()
        {
            agencias.Single(a => a.Numero == 13).EsSombra = false; // ninguna sombra
            envios.Add(EnvioPeninsular(100, Constantes.Agencias.ESTADO_EN_CURSO, peso: 3m));

            int insertados = new ComparativaAgenciaSombraJobsService(db).RegistrarComparativas(30);

            Assert.AreEqual(0, insertados);
            Assert.AreEqual(0, comparativas.Count);
        }

        [TestMethod]
        public void RegistrarComparativas_ConAgenciasEnCuarentena_SigueMidiendoLaSombraYElCosteReal()
        {
            // NestoAPI#607: la cuarentena solo afecta a la SELECCIÓN. La comparativa mide el potencial
            // completo: la sombra en cuarentena compite y la agencia real conserva su coste.
            var parametros = new List<ParametroUsuario>
            {
                new ParametroUsuario
                {
                    Empresa = Constantes.Empresas.EMPRESA_POR_DEFECTO,
                    Usuario = CuarentenaAgencias.USUARIO_GENERAL,
                    Clave = CuarentenaAgencias.CLAVE,
                    Valor = "CTT, GLS"
                }
            };
            A.CallTo(() => db.ParametrosUsuario).Returns(FakeSet(parametros));
            envios.Add(EnvioPeninsular(100, Constantes.Agencias.ESTADO_EN_CURSO, peso: 3m));

            int insertados = new ComparativaAgenciaSombraJobsService(db).RegistrarComparativas(30);

            Assert.AreEqual(1, insertados);
            var fila = comparativas.Single();
            Assert.AreEqual(13, fila.AgenciaSombraId, "CTT en cuarentena se sigue midiendo");
            Assert.IsNotNull(fila.CosteReal, "GLS en cuarentena conserva su coste real");
            Assert.IsNotNull(fila.CosteSombra);
        }

        // Carlos 14/12/26: el job diario corría en vacío desde octubre (ya no hay agencias sombra). Se retira de Hangfire en el arranque
        // (RemoveIfExists, para que desaparezca del servidor), pero el servicio y el backfill bajo demanda se quedan.
        [TestMethod]
        public void Startup_ElJobDiarioSeRetira_YElServicioSeQueda()
        {
            string carpeta = AppDomain.CurrentDomain.BaseDirectory;
            string startup = null;
            while (!string.IsNullOrEmpty(carpeta) && startup == null)
            {
                string candidato = System.IO.Path.Combine(carpeta, "NestoAPI", "Startup.cs");
                startup = System.IO.File.Exists(candidato) ? candidato : null;
                carpeta = System.IO.Path.GetDirectoryName(carpeta);
            }
            if (startup == null)
            {
                Assert.Inconclusive("No se encuentra Startup.cs desde la carpeta de los tests");
            }
            string fuente = System.IO.File.ReadAllText(startup);

            StringAssert.Contains(fuente, "RecurringJob.RemoveIfExists(\"comparativa-agencia-sombra\")");
            Assert.IsFalse(System.Text.RegularExpressions.Regex.IsMatch(fuente, @"AddOrUpdate\(\s*""comparativa-agencia-sombra"""),
                "El job ya no se da de alta");
            Assert.IsFalse(fuente.Contains("ComparativaAgenciaSombraJobsService.ProcesarComparativaDiaria"), "Nadie lo programa");
            Assert.IsNotNull(typeof(ComparativaAgenciaSombraJobsService).GetMethod(nameof(ComparativaAgenciaSombraJobsService.RegistrarComparativas)));
        }

        // Fake de DbSet en memoria, solo síncrono (el job no usa async), con enumeración perezosa
        // para soportar múltiples recorridos y reflejar los Add.
        private static DbSet<T> FakeSet<T>(List<T> data) where T : class
        {
            var set = A.Fake<DbSet<T>>(o => o.Implements<IQueryable<T>>());
            A.CallTo(() => ((IQueryable<T>)set).Provider).ReturnsLazily(() => data.AsQueryable().Provider);
            A.CallTo(() => ((IQueryable<T>)set).Expression).ReturnsLazily(() => data.AsQueryable().Expression);
            A.CallTo(() => ((IQueryable<T>)set).ElementType).Returns(typeof(T));
            A.CallTo(() => ((IQueryable<T>)set).GetEnumerator()).ReturnsLazily(() => data.GetEnumerator());
            A.CallTo(() => set.Add(A<T>._)).Invokes((T x) => data.Add(x)).ReturnsLazily((T x) => x);
            return set;
        }
    }
}
