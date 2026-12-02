using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Infraestructure.PedidosVenta.Permisos;
using System.Security.Claims;
using System.Security.Principal;

namespace NestoAPI.Tests.Infraestructure.PedidosVenta
{
    /// <summary>Permisos de los pedidos (Carlos 02/12/26), corte 1: quién creó el pedido.</summary>
    [TestClass]
    public class CreadoresPedidoVentaTests
    {
        private static IPrincipal Token(string usuario)
            => new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim(ClaimTypes.Name, usuario) }, "Bearer"));

        private static IPrincipal SinToken() => new GenericPrincipal(new GenericIdentity(string.Empty), new string[0]);

        [TestMethod]
        public void Decidir_ConToken_ApuntaElUsuarioDelTokenSinDominioYNoElDelCuerpo()
        {
            CreadorAApuntar creador = RegistroCreadorPedido.Decidir(null, Token("NUEVAVISION\\mjose"), "NUEVAVISION\\david", "/api/PedidosVenta");

            Assert.AreEqual("mjose", creador.Usuario);
            Assert.AreEqual("Token /api/PedidosVenta", creador.Origen);
        }

        [TestMethod]
        public void Decidir_Autorizacion_ApuntaAlSolicitanteYNoAQuienAutoriza()
        {
            CreadorAApuntar creador = RegistroCreadorPedido.Decidir("NUEVAVISION\\mjose", Token("NUEVAVISION\\carlos"), "mjose", null);

            Assert.AreEqual("mjose", creador.Usuario);
            Assert.AreEqual(RegistroCreadorPedido.ORIGEN_SOLICITANTE, creador.Origen);
        }

        [TestMethod]
        public void Decidir_SinToken_UsaElUsuarioDeLaCabecera()
        {
            CreadorAApuntar creador = RegistroCreadorPedido.Decidir(null, SinToken(), "NUEVAVISION\\repartidor ", null);

            Assert.AreEqual("repartidor", creador.Usuario);
            Assert.AreEqual(RegistroCreadorPedido.ORIGEN_CABECERA, creador.Origen);
        }

        [TestMethod]
        public void Decidir_SinNadie_NoApuntaNada()
        {
            Assert.IsNull(RegistroCreadorPedido.Decidir(null, null, "  ", null));
        }

        [TestMethod]
        public void Insertar_NoEntraSinLaTablaYNoDuplica()
        {
            StringAssert.StartsWith(RegistroCreadorPedido.SQL_INSERTAR, "IF OBJECT_ID(N'dbo.PedidosVentaCreadores', N'U') IS NOT NULL");
            StringAssert.Contains(RegistroCreadorPedido.SQL_INSERTAR, "NOT EXISTS");
        }

        [TestMethod]
        public void Creador_PorLaTabla_ManaLaTabla()
        {
            CreadorPedido creador = ReglaCreadorPedido.Resolver("mjose", "NUEVAVISION\\david");

            Assert.AreEqual("mjose", creador.Usuario);
            Assert.AreEqual(FuenteCreadorPedido.Tabla, creador.Fuente);
        }

        [TestMethod]
        public void Creador_SinFilaEnLaTabla_ElDeLaPrimeraLinea()
        {
            CreadorPedido creador = ReglaCreadorPedido.Resolver(null, "NUEVAVISION\\David  ");

            Assert.AreEqual("David", creador.Usuario);
            Assert.AreEqual(FuenteCreadorPedido.PrimeraLinea, creador.Fuente);
            Assert.IsTrue(ReglaCreadorPedido.EsElCreador(creador, "NUEVAVISION\\david"));
        }

        [TestMethod]
        public void Creador_SinTablaNiLineas_Desconocido()
        {
            CreadorPedido creador = ReglaCreadorPedido.Resolver(null, " ");

            Assert.IsFalse(creador.Conocido);
            Assert.AreEqual(FuenteCreadorPedido.Desconocido, creador.Fuente);
            Assert.IsFalse(ReglaCreadorPedido.EsElCreador(creador, "mjose"));
        }

        [TestMethod]
        public void LecturaDelCreador_SinLaTablaNoLaToca_YOrdenaLasLineasPorFechaDeCreacion()
        {
            StringAssert.Contains(LectorCreadorPedido.SQL, "IF OBJECT_ID(N'dbo.PedidosVentaCreadores', N'U') IS NOT NULL");
            StringAssert.Contains(LectorCreadorPedido.SQL, "ORDER BY CASE WHEN l.FechaCreacion IS NULL THEN 1 ELSE 0 END, l.FechaCreacion, l.[Nº Orden]");
        }
    }
}
