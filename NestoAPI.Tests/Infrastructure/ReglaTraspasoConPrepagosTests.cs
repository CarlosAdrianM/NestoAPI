using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Infraestructure.PedidosVenta;
using NestoAPI.Infraestructure.Traspasos;
using NestoAPI.Models;
using NestoAPI.Models.Pagos;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace NestoAPI.Tests.Infrastructure
{
    /// <summary>
    /// Carlos (Dirección) 01/12/26: el traspaso a la empresa espejo no puede llevarse por la cascada un prepago sin facturar.
    /// </summary>
    [TestClass]
    public class ReglaTraspasoConPrepagosTests
    {
        private static PrepagoPendientePedido Prepago(decimal importe, string factura = null, int id = 1) =>
            new PrepagoPendientePedido { Id = id, Empresa = "1", Pedido = 930000, Importe = importe, Factura = factura, CuentaContable = "57200013", ConceptoAdicional = "Pedido 930000" };

        [TestMethod]
        public void SePuedeBorrarLaCabecera_SinLineasNiPrepagos_Si()
        {
            Assert.IsTrue(ReglaTraspasoConPrepagos.SePuedeBorrarLaCabecera(0, new List<PrepagoPendientePedido>()));
            Assert.IsTrue(ReglaTraspasoConPrepagos.SePuedeBorrarLaCabecera(0, null));
        }

        [TestMethod]
        public void SePuedeBorrarLaCabecera_ConPrepagoSinFacturar_No()
        {
            Assert.IsFalse(ReglaTraspasoConPrepagos.SePuedeBorrarLaCabecera(0, new[] { Prepago(50m) }));
        }

        [TestMethod]
        public void SePuedeBorrarLaCabecera_ConPrepagoNegativoSinFacturar_No()
        {
            // Un negativo también es dinero (misma definición que el vigilante y la medida 1).
            Assert.IsFalse(ReglaTraspasoConPrepagos.SePuedeBorrarLaCabecera(0, new[] { Prepago(-20m) }));
        }

        [TestMethod]
        public void SePuedeBorrarLaCabecera_ConPrepagoYaFacturadoOImporteCero_Si()
        {
            Assert.IsTrue(ReglaTraspasoConPrepagos.SePuedeBorrarLaCabecera(0, new[] { Prepago(50m, "NV2600001"), Prepago(0m, id: 2) }));
        }

        [TestMethod]
        public void SePuedeBorrarLaCabecera_ConLineasRestantes_No()
        {
            Assert.IsFalse(ReglaTraspasoConPrepagos.SePuedeBorrarLaCabecera(2, null));
        }

        [TestMethod]
        public void Aviso_UnPrepago_DeUstedConPedidoEImporte()
        {
            string aviso = ReglaTraspasoConPrepagos.Aviso(930000, new[] { Prepago(1234.5m) });
            Assert.AreEqual("El pedido 930000 tenía un cobro por adelantado de 1.234,50 € que no se ha traspasado a la otra empresa: " +
                "se queda en el pedido original. Avise a Administración.", aviso);
        }

        [TestMethod]
        public void Aviso_VariosPrepagos_SumaSoloLosPendientes()
        {
            string aviso = ReglaTraspasoConPrepagos.Aviso(930000, new[] { Prepago(30m), Prepago(20m, id: 2), Prepago(99m, "NV2600001", 3) });
            StringAssert.Contains(aviso, "cobros por adelantado de 50,00 €");
        }

        [TestMethod]
        public void Aviso_SinPrepagosPendientes_Null()
        {
            Assert.IsNull(ReglaTraspasoConPrepagos.Aviso(930000, new[] { Prepago(50m, "NV2600001") }));
        }

        [TestMethod]
        public void Rastro_LlevaElPrepagoYLaEmpresaDestino()
        {
            string anterior = ReglaTraspasoConPrepagos.RastroAnterior(Prepago(50m, id: 77));
            StringAssert.Contains(anterior, "\"Id\":77");
            StringAssert.Contains(anterior, "\"Importe\":50");
            StringAssert.Contains(anterior, "57200013");
            string nuevo = ReglaTraspasoConPrepagos.RastroNuevo(930000, "3 ");
            StringAssert.Contains(nuevo, "\"Pedido\":930000");
            StringAssert.Contains(nuevo, "\"LineasTraspasadasAEmpresa\":\"3\"");
        }

        [TestMethod]
        public void ServicioTraspaso_NoBorraLaCabeceraSinPasarPorLaRegla()
        {
            // El servicio no se puede probar sin BD (SqlCommand sobre la conexión real, ver NestoAPI#313 en ServicioTraspasoEmpresaTests):
            // al menos, el DELETE de la cabecera va DESPUÉS de comprobar la regla y en su rama «se puede borrar».
            string ruta = BuscarFuente();
            string fuente = System.IO.File.ReadAllText(ruta);
            int regla = fuente.IndexOf("ReglaTraspasoConPrepagos.SePuedeBorrarLaCabecera(");
            int delete = fuente.IndexOf("DELETE FROM CabPedidoVta");
            Assert.IsTrue(regla > 0, "El traspaso debe consultar ReglaTraspasoConPrepagos.SePuedeBorrarLaCabecera");
            Assert.IsTrue(delete > regla, "El DELETE de la cabecera debe ir después de la regla");
            Assert.AreEqual(1, System.Text.RegularExpressions.Regex.Matches(fuente, "DELETE FROM CabPedidoVta").Count);
            StringAssert.Contains(fuente, "TrasladoPrepagos.SQL_PREPAGOS_PENDIENTES");
        }

        // ---------- Carlos 14/12/26: enlaces de pago (hueco del traspaso) ----------

        private static EnlacePagoPedido Enlace(string estado, decimal importe, int id = 10) =>
            new EnlacePagoPedido { Id = id, Estado = estado, Importe = importe, Pedido = 930000, Descripcion = "PAGO PEDIDO 930000", FechaCreacion = new DateTime(2026, 12, 10) };

        [TestMethod]
        public void SePuedeBorrarLaCabecera_SinPrepagosNiEnlaces_Si()
        {
            Assert.IsTrue(ReglaTraspasoConPrepagos.SePuedeBorrarLaCabecera(0, null, null));
            Assert.IsTrue(ReglaTraspasoConPrepagos.SePuedeBorrarLaCabecera(0, null, new List<EnlacePagoPedido>()));
        }

        [TestMethod]
        public void SePuedeBorrarLaCabecera_ConEnlacePendiente_No()
        {
            // Antes se borraba: si el cliente pagaba después, el cobro iba a cuenta de un pedido que ya no existía, sin aviso.
            Assert.IsFalse(ReglaTraspasoConPrepagos.SePuedeBorrarLaCabecera(0, null, new[] { Enlace(Constantes.EstadosPagoTPV.PENDIENTE, 95.59m) }));
        }

        [TestMethod]
        public void SePuedeBorrarLaCabecera_ConEnlaceCobrado_No()
        {
            Assert.IsFalse(ReglaTraspasoConPrepagos.SePuedeBorrarLaCabecera(0, null, new[] { Enlace(Constantes.EstadosPagoTPV.AUTORIZADO, 95.59m) }));
        }

        [TestMethod]
        public void SePuedeBorrarLaCabecera_ConEnlaceAnulado_Si()
        {
            Assert.IsTrue(ReglaTraspasoConPrepagos.SePuedeBorrarLaCabecera(0, null, new[] { Enlace(Constantes.EstadosPagoTPV.CANCELADO, 95.59m) }));
        }

        [TestMethod]
        public void Aviso_EnlacePendiente_DiceAdondeIraElCobro()
        {
            string aviso = ReglaTraspasoConPrepagos.Aviso(930000, null, new[] { Enlace(Constantes.EstadosPagoTPV.PENDIENTE, 95.59m) });
            Assert.AreEqual("El pedido 930000 tenía un enlace de pago pendiente de 95,59 € que no se ha traspasado a la otra empresa: " +
                "el pedido original se conserva vacío con él. Si el cliente paga el enlace, el cobro irá a ese pedido vacío, no al traspasado. " +
                "Avise a Administración.", aviso);
        }

        [TestMethod]
        public void Aviso_EnlaceCobradoYPrepago_LosDiceLosDos()
        {
            string aviso = ReglaTraspasoConPrepagos.Aviso(930000, new[] { Prepago(50m) }, new[] { Enlace(Constantes.EstadosPagoTPV.AUTORIZADO, 30m) });
            Assert.AreEqual("El pedido 930000 tenía un cobro por adelantado de 50,00 € y un cobro por enlace de pago de 30,00 € que no se han " +
                "traspasado a la otra empresa: el pedido original se conserva vacío con ellos. Avise a Administración.", aviso);
        }

        [TestMethod]
        public void Aviso_SoloPrepagos_ElTextoDeSiempre()
        {
            Assert.AreEqual(ReglaTraspasoConPrepagos.Aviso(930000, new[] { Prepago(1234.5m) }),
                ReglaTraspasoConPrepagos.Aviso(930000, new[] { Prepago(1234.5m) }, new[] { Enlace(Constantes.EstadosPagoTPV.CANCELADO, 1m) }));
        }

        [TestMethod]
        public void RastroEnlace_LlevaElEnlaceYLaEmpresaDestino()
        {
            string anterior = ReglaTraspasoConPrepagos.RastroAnteriorEnlace(Enlace(Constantes.EstadosPagoTPV.PENDIENTE, 95.59m, 8001), "1 ", 930000);
            StringAssert.Contains(anterior, "\"Id\":8001");
            StringAssert.Contains(anterior, "\"Estado\":\"Pendiente\"");
            StringAssert.Contains(anterior, "\"Empresa\":\"1\"");
            string nuevo = ReglaTraspasoConPrepagos.RastroNuevoEnlace(930000, "3");
            StringAssert.Contains(nuevo, "\"LineasTraspasadasAEmpresa\":\"3\"");
            StringAssert.Contains(nuevo, ReglaTraspasoConPrepagos.MOTIVO_ENLACE);
        }

        [TestMethod]
        public void ServicioTraspaso_MiraLosEnlacesConLaLecturaDeSiempreAntesDeBorrar()
        {
            string fuente = System.IO.File.ReadAllText(BuscarFuente());
            int lectura = fuente.IndexOf("LectorEnlacesPagoPedido.Leer(db,");
            int regla = fuente.IndexOf("ReglaTraspasoConPrepagos.SePuedeBorrarLaCabecera(lineasRestantesOrigen, prepagosOrigen, enlacesOrigen)");
            int delete = fuente.IndexOf("DELETE FROM CabPedidoVta");
            Assert.IsTrue(lectura > 0, "lee los enlaces con LectorEnlacesPagoPedido.Leer");
            Assert.IsTrue(regla > lectura, "la regla recibe los enlaces");
            Assert.IsTrue(delete > regla, "el DELETE va después de la regla con los enlaces");
            StringAssert.Contains(fuente, "ReglaTraspasoConPrepagos.Aviso(numeroPedido, prepagosOrigen, enlacesOrigen)");
        }

        [TestMethod]
        public async Task GestorFacturacionRutas_FakeDelTraspaso_NoRompeConElResultado()
        {
            // El contrato pasa de Task a Task<ResultadoTraspasoEmpresa>: un fake sin configurar devuelve un resultado sin avisos.
            IServicioTraspasoEmpresa fake = A.Fake<IServicioTraspasoEmpresa>();
            ResultadoTraspasoEmpresa resultado = await fake.TraspasarPedidoAEmpresa(null, "1", "3", "u");
            Assert.IsTrue(resultado == null || resultado.Avisos == null || resultado.Avisos.Count == 0);
        }

        private static string BuscarFuente()
        {
            string carpeta = System.AppDomain.CurrentDomain.BaseDirectory;
            while (!string.IsNullOrEmpty(carpeta))
            {
                string candidato = System.IO.Path.Combine(carpeta, "NestoAPI", "Infraestructure", "Traspasos", "ServicioTraspasoEmpresa.cs");
                if (System.IO.File.Exists(candidato))
                {
                    return candidato;
                }
                carpeta = System.IO.Path.GetDirectoryName(carpeta);
            }
            Assert.Inconclusive("No se encuentra ServicioTraspasoEmpresa.cs desde la carpeta de los tests");
            return null;
        }
    }
}
