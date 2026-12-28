using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Infraestructure.Agencias;
using NestoAPI.Infraestructure.Agencias.RepartoPropio;
using NestoAPI.Models;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace NestoAPI.Tests.Infrastructure.Agencias.RepartoPropio
{
    /// <summary>Sugerencia 1773 (envío 252439, pedido 933064): tramitar por Reparto propio un pedido de otra ruta se avisa y se deja seguir.</summary>
    [TestClass]
    public class ReglaRepartoPropioRutaAjenaTests
    {
        private const int PROPIO = Constantes.Agencias.AGENCIA_REPARTO_PROPIO;

        [TestMethod]
        public void Sugerencia1773_RutaPropia_Sigue()
        {
            Assert.AreEqual(DecisionRutaAjena.Seguir, ReglaRepartoPropioRutaAjena.Decidir(PROPIO, "AT ", avisa: true, confirmar: false));
            Assert.AreEqual(DecisionRutaAjena.Seguir, ReglaRepartoPropioRutaAjena.Decidir(PROPIO, "16", avisa: true, confirmar: false));
        }

        [TestMethod]
        public void Sugerencia1773_RutaAjenaSinAvisa_SigueComoSiempre()
            => Assert.AreEqual(DecisionRutaAjena.Seguir, ReglaRepartoPropioRutaAjena.Decidir(PROPIO, "00", avisa: false, confirmar: false));

        [TestMethod]
        public void Sugerencia1773_RutaAjenaConAvisa_Pregunta()
            => Assert.AreEqual(DecisionRutaAjena.Preguntar, ReglaRepartoPropioRutaAjena.Decidir(PROPIO, "00", avisa: true, confirmar: false));

        [TestMethod]
        public void Sugerencia1773_RutaAjenaConfirmada_Sigue()
        {
            Assert.AreEqual(DecisionRutaAjena.Seguir, ReglaRepartoPropioRutaAjena.Decidir(PROPIO, "00", avisa: true, confirmar: true));
            Assert.AreEqual(DecisionRutaAjena.Seguir, ReglaRepartoPropioRutaAjena.Decidir(PROPIO, "00", avisa: false, confirmar: true));
        }

        [TestMethod]
        public void Sugerencia1773_OtraAgencia_Sigue()
            => Assert.AreEqual(DecisionRutaAjena.Seguir, ReglaRepartoPropioRutaAjena.Decidir(Constantes.Agencias.AGENCIA_CTT, "00", avisa: true, confirmar: false));

        [TestMethod]
        public void Sugerencia1773_SinRuta_Sigue()
        {
            Assert.AreEqual(DecisionRutaAjena.Seguir, ReglaRepartoPropioRutaAjena.Decidir(PROPIO, null, avisa: true, confirmar: false));
            Assert.AreEqual(DecisionRutaAjena.Seguir, ReglaRepartoPropioRutaAjena.Decidir(PROPIO, "  ", avisa: true, confirmar: false));
        }

        [TestMethod]
        public void Sugerencia1773_El409_ElSobreDeLosConflictosConCodigo()
        {
            JObject json = JObject.Parse(JsonConvert.SerializeObject(ReglaRepartoPropioRutaAjena.Conflicto(252439, 933064, "00 ")));

            const string MENSAJE = "El pedido 933064 va por la ruta 00, que no es del reparto propio. Si lo tramita por Reparto propio lo tendrá que " +
                "cargar el repartidor en la furgoneta. ¿Quiere seguir?";
            Assert.AreEqual("REPARTO_PROPIO_RUTA_AJENA", (string)json["Codigo"]);
            Assert.AreEqual("REPARTO_PROPIO_RUTA_AJENA", (string)json["error"]["code"]);
            Assert.AreEqual(MENSAJE, (string)json["Message"]);
            Assert.AreEqual(MENSAJE, (string)json["error"]["message"]);
            Assert.IsTrue((bool)json["error"]["details"]["puedeConfirmar"]);
            Assert.AreEqual(933064, (int)json["Detalles"]["Pedido"]);
            Assert.AreEqual("00", (string)json["Detalles"]["Ruta"]);
            Assert.AreEqual(252439, (int)json["Detalles"]["Envio"]);
        }

        [TestMethod]
        public void Sugerencia1773_Rastro_PedidoYRuta()
            => Assert.AreEqual("{\"Pedido\":933064,\"Ruta\":\"00\"}", ReglaRepartoPropioRutaAjena.RastroJson(933064, "00 "));
    }
}
