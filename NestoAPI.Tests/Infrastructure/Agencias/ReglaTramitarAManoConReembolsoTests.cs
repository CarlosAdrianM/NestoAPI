using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Infraestructure.Agencias;
using NestoAPI.Models;

namespace NestoAPI.Tests.Infrastructure.Agencias
{
    /// <summary>
    /// Carlos 04/12/26: pasar a tramitado (o más) a mano un envío con reembolso, por el PUT o por «Modificar datos», no: el
    /// reembolso solo se contabiliza en el camino normal de tramitar, y así no se contabilizaría nunca.
    /// </summary>
    [TestClass]
    public class ReglaTramitarAManoConReembolsoTests
    {
        private const short PENDIENTE = (short)Constantes.Agencias.ESTADO_PENDIENTE;
        private const short EN_CURSO = (short)Constantes.Agencias.ESTADO_EN_CURSO;

        [DataTestMethod]
        [DataRow(EN_CURSO, Constantes.Agencias.ESTADO_TRAMITADO)]
        [DataRow(PENDIENTE, Constantes.Agencias.ESTADO_TRAMITADO)]
        [DataRow(EN_CURSO, Constantes.Agencias.ESTADO_ENTREGADO)]
        [DataRow(EN_CURSO, Constantes.Agencias.ESTADO_INCIDENTADO)]
        [DataRow(EN_CURSO, Constantes.Agencias.ESTADO_CERRADO_A_MANO)]
        public void SinTramitarATramitadoOMas_ConReembolso_Bloquea(short anterior, short nuevo)
        {
            string motivo = ReglaTramitarAManoConReembolso.Motivo(251932, anterior, nuevo, 645.06M, Constantes.Agencias.AGENCIA_CTT);

            Assert.IsNotNull(motivo);
            StringAssert.Contains(motivo, "251932");
            StringAssert.Contains(motivo, "645,06");
            StringAssert.Contains(motivo, "Tramítelo por el camino normal");
        }

        [TestMethod]
        public void SinReembolso_SePuede()
        {
            Assert.IsNull(ReglaTramitarAManoConReembolso.Motivo(1, EN_CURSO, Constantes.Agencias.ESTADO_TRAMITADO, 0M, Constantes.Agencias.AGENCIA_CTT));
        }

        [TestMethod]
        public void ReembolsoNoCobrar_SePuede()
        {
            Assert.IsNull(ReglaTramitarAManoConReembolso.Motivo(1, PENDIENTE, Constantes.Agencias.ESTADO_TRAMITADO,
                Constantes.Agencias.REEMBOLSO_NO_COBRAR, Constantes.Agencias.AGENCIA_CTT));
        }

        [DataTestMethod]
        [DataRow(Constantes.Agencias.ESTADO_TRAMITADO, Constantes.Agencias.ESTADO_TRAMITADO)]
        [DataRow(Constantes.Agencias.ESTADO_TRAMITADO, Constantes.Agencias.ESTADO_ENTREGADO)]
        [DataRow(Constantes.Agencias.ESTADO_INCIDENTADO, Constantes.Agencias.ESTADO_ENTREGADO)]
        public void YaTramitado_NoBloquea(short anterior, short nuevo)
        {
            Assert.IsNull(ReglaTramitarAManoConReembolso.Motivo(1, anterior, nuevo, 100M, Constantes.Agencias.AGENCIA_CTT));
        }

        [DataTestMethod]
        [DataRow(PENDIENTE, EN_CURSO)]
        [DataRow(EN_CURSO, EN_CURSO)]
        public void SinLlegarATramitado_NoBloquea(short anterior, short nuevo)
        {
            Assert.IsNull(ReglaTramitarAManoConReembolso.Motivo(1, anterior, nuevo, 100M, Constantes.Agencias.AGENCIA_CTT));
        }

        [TestMethod]
        public void RepartoPropio_NoBloquea_PorqueContabilizaAlEntregar()
        {
            Assert.IsNull(ReglaTramitarAManoConReembolso.Motivo(1, EN_CURSO, Constantes.Agencias.ESTADO_TRAMITADO, 100M,
                Constantes.Agencias.AGENCIA_REPARTO_PROPIO));
        }
    }
}
