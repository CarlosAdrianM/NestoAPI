using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Controllers;
using NestoAPI.Infraestructure.Agencias;
using NestoAPI.Models;

namespace NestoAPI.Tests.Infrastructure.Agencias
{
    /// <summary>
    /// Circuito de devoluciones, punto 5 (Carlos 02/12/26): Devueltos sin el límite de 60 días para lo pendiente (marcado «vuelve» o con
    /// decisión sin resolver); lo resuelto y los incidentados sin marcar, con su límite de siempre.
    /// </summary>
    [TestClass]
    public class DevueltosSinLimiteTests
    {
        private static readonly DateTime HOY = new DateTime(2026, 12, 2);
        private static readonly DateTime DESDE = HOY.AddDays(-ServicioReenviosEnvio.DIAS_LISTADO);

        [TestMethod]
        public void Sale_LaRegla()
        {
            var viejo = HOY.AddDays(-200);
            Assert.IsTrue(ReglaDevueltosSinLimite.Sale(new EnvioDevueltoDTO { Fecha = HOY.AddDays(-10), Decision = DecisionesReenvio.SIN_DECIDIR }, DESDE), "Dentro de la ventana, todo");
            Assert.IsTrue(ReglaDevueltosSinLimite.Sale(new EnvioDevueltoDTO { Fecha = viejo, Decision = DecisionesReenvio.ABONAR, ConstanciaAbonos = true, HaVuelto = true }, DESDE),
                "Abonar sin abono, aunque la caja haya vuelto");
            Assert.IsFalse(ReglaDevueltosSinLimite.Sale(new EnvioDevueltoDTO { Fecha = viejo, Decision = DecisionesReenvio.ABONAR, ConstanciaAbonos = true, AbonoHecho = true }, DESDE));
            Assert.IsTrue(ReglaDevueltosSinLimite.Sale(new EnvioDevueltoDTO { Fecha = viejo, Decision = DecisionesReenvio.REENVIAR, EnvioNuevoConEtiqueta = true }, DESDE),
                "Reenviado pero la caja no ha vuelto");
            Assert.IsFalse(ReglaDevueltosSinLimite.Sale(new EnvioDevueltoDTO { Fecha = viejo, Decision = DecisionesReenvio.REENVIAR, EnvioNuevoConEtiqueta = true, HaVuelto = true }, DESDE));
            Assert.IsTrue(ReglaDevueltosSinLimite.Sale(new EnvioDevueltoDTO { Fecha = viejo, Decision = DecisionesReenvio.SIN_DECIDIR, Vuelve = true }, DESDE), "Devolución solicitada");
            Assert.IsFalse(ReglaDevueltosSinLimite.Sale(new EnvioDevueltoDTO { Fecha = viejo, Decision = DecisionesReenvio.SIN_DECIDIR }, DESDE), "Incidentado sin marcar: su límite");
            Assert.IsFalse(ReglaDevueltosSinLimite.Sale(new EnvioDevueltoDTO { Fecha = viejo, Decision = DecisionesReenvio.ENTREGADO_POR_LA_AGENCIA }, DESDE));
        }

        [TestMethod]
        public void Sql_SoloLasTablasPequenas_YSinLasQueNoHay()
        {
            string completo = LectorDevueltosPendientes.Sql(true, true, true);
            StringAssert.StartsWith(completo, "SELECT r.EnvioOrigen FROM dbo.EnviosAgenciaReenvios r ");
            StringAssert.Contains(completo, "EnviosAgenciaAbonos");
            StringAssert.Contains(completo, "UNION SELECT v.Envio FROM dbo.EnviosAgenciaVuelve v");
            StringAssert.Contains(completo, "n.Numero = r.EnvioNuevo", "EnviosAgencia solo por su clave, la del reenvío");
            Assert.IsFalse(completo.Contains("FROM dbo.EnviosAgencia e"), "Nunca se recorre EnviosAgencia");

            string sinNada = LectorDevueltosPendientes.Sql(false, false, false);
            Assert.IsFalse(sinNada.Contains("EnviosAgenciaVuelve"));
            Assert.IsFalse(sinNada.Contains("EnviosAgenciaAbonos"));
            Assert.IsFalse(sinNada.Contains("EnviosAgenciaHaVuelto"));
        }

        [TestMethod]
        public async Task LeerDevueltos_LoViejoSoloSiEstaPendiente()
        {
            var datos = A.Fake<IDatosReenviosEnvio>();
            var decisiones = new AbonosEnvioTests.RepoDecisionesFalso();
            A.CallTo(() => datos.Reenvios).Returns(decisiones);
            DateTime viejo = HOY.AddDays(-120);
            A.CallTo(() => datos.LeerDevueltosEIncidentadosAsync("1", DESDE, null)).Returns(Task.FromResult(new List<EnvioAgenciaListadoDTO>
            {
                new EnvioAgenciaListadoDTO { Numero = 1, Fecha = HOY.AddDays(-5), Estado = Constantes.Agencias.ESTADO_INCIDENTADO },
                new EnvioAgenciaListadoDTO { Numero = 2, Fecha = viejo, Estado = Constantes.Agencias.ESTADO_DEVUELTO },   // Abonar sin abono
                new EnvioAgenciaListadoDTO { Numero = 3, Fecha = viejo, Estado = Constantes.Agencias.ESTADO_DEVUELTO },   // Abonar abonado
                new EnvioAgenciaListadoDTO { Numero = 4, Fecha = viejo, Estado = Constantes.Agencias.ESTADO_INCIDENTADO } // marcado «vuelve»
            }));
            A.CallTo(() => datos.LeerEstadosAsync(A<IEnumerable<int>>._)).Returns(Task.FromResult(new Dictionary<int, short>()));
            decisiones.Filas[2] = new RegistroReenvioEnvio { EnvioOrigen = 2, Decision = DecisionesReenvio.ABONAR };
            decisiones.Filas[3] = new RegistroReenvioEnvio { EnvioOrigen = 3, Decision = DecisionesReenvio.ABONAR };
            var abonos = new AbonosEnvioTests.RepoAbonosFalso();
            abonos.Filas.Add(new RegistroAbonoEnvio { Envio = 3, Tipo = TiposAbonoEnvio.CIRCUITO, FacturaAbono = "RV26/1" });
            var marcas = new EnviosVuelvenTests.RepoVuelvenFalso();
            marcas.Filas[4] = new RegistroVuelve { Envio = 4, Usuario = "Aida", Fecha = viejo };
            var servicio = new ServicioReenviosEnvio(datos, new RegistroPlazasAgencias(new IPlazaYCodigoBarrasAgencia[0]), () => HOY,
                vuelven: marcas, abonos: abonos);

            List<EnvioDevueltoDTO> lista = await servicio.LeerDevueltosAsync("1");

            CollectionAssert.AreEquivalent(new[] { 1, 2, 4 }, lista.Select(d => d.Numero).ToArray());
        }
    }
}
