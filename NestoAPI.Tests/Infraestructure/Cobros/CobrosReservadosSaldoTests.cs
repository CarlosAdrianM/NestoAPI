using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Infraestructure.Cobros.EfectosLiquidados;
using NestoAPI.Infraestructure.Diagnostico.Invariantes;
using NestoAPI.Models;
using NestoAPI.Models.Picking;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace NestoAPI.Tests.Infraestructure.Cobros
{
    [TestClass]
    public class CobrosReservadosSaldoTests
    {
        private static ExtractoClienteDTO Saldo(int id, decimal pendiente, string documento, string concepto = "")
            => new ExtractoClienteDTO { id = id, importePendiente = pendiente, documento = documento, concepto = concepto };

        private static CobroReservadoSaldo Reserva(int numOrden, string documento = "NV2619417")
            => new CobroReservadoSaldo { Empresa = "1", Cliente = "39346", NumOrdenCobro = numOrden, Documento = documento, Referencia = documento + "/1" };

        [TestMethod]
        public void Clasificar_CobroReservadoVivo_EsEnteroDeSuEfecto_NiLibreNiCubrePedidos()
        {
            // El concepto nombra el pedido 932837, pero el cobro está reservado al recibo: manda la reserva
            ExtractoClienteDTO cobro = Saldo(900, -124M, "NV2619417", "Pago recibo NV2619417/1 pdte devol. pedido 932837");
            ExtractoClienteDTO libre = Saldo(901, -50M, "A CUENTA");
            var extractos = new List<ExtractoClienteDTO> { cobro, libre };

            ClasificadorSaldoAFavor.Clasificar(extractos, new Dictionary<int, decimal> { [932837] = 200M }, new List<string>(), new[] { Reserva(900) });

            Assert.AreEqual("NV2619417/1", cobro.reservadoA);
            Assert.IsNull(cobro.PedidoReservado);
            Assert.AreEqual(124M, ClasificadorSaldoAFavor.ParteReservada(cobro));
            Assert.AreEqual(0M, ClasificadorSaldoAFavor.ReservadoA(extractos, 932837));
            Assert.AreEqual(50M, ClasificadorSaldoAFavor.Libre(extractos));
        }

        [TestMethod]
        public void Clasificar_ReservaLiberada_NoViene_YElCobroVuelveASerLibre()
        {
            ExtractoClienteDTO cobro = Saldo(900, -124M, "NV2619417");
            var extractos = new List<ExtractoClienteDTO> { cobro };
            ClasificadorSaldoAFavor.Clasificar(extractos, new Dictionary<int, decimal>(), new List<string>(), new CobroReservadoSaldo[0]);
            Assert.IsNull(cobro.reservadoA);
            Assert.AreEqual(124M, ClasificadorSaldoAFavor.Libre(extractos));
        }

        [TestMethod]
        public void Clasificar_SinReservas_ComoAntes()
        {
            ExtractoClienteDTO cobro = Saldo(900, -124M, "NV2619417", "pedido 932837");
            var extractos = new List<ExtractoClienteDTO> { cobro };
            ClasificadorSaldoAFavor.Clasificar(extractos, new Dictionary<int, decimal> { [932837] = 200M }, new List<string>());
            Assert.AreEqual(932837, cobro.PedidoReservado);
            Assert.IsNull(cobro.reservadoA);
        }

        [TestMethod]
        public void EsEste_MismoNumOrdenPeroOtroDocumentoOEmpresa_NoEs()
        {
            Assert.IsTrue(Reserva(900).EsEste(Saldo(900, -1M, "NV2619417 ")));
            Assert.IsFalse(Reserva(900).EsEste(Saldo(900, -1M, "NV2619999")));
            ExtractoClienteDTO deLa3 = Saldo(900, -1M, "NV2619417");
            deLa3.empresa = "3";
            Assert.IsFalse(Reserva(900).EsEste(deLa3));
        }

        [TestMethod]
        public void Lector_UnaConsultaConUnParametroPorCliente_YSinTablaConjuntoVacio()
        {
            string sql = LectorCobrosReservadosSaldo.Sql(2);
            StringAssert.Contains(sql, "Cliente IN (@c0, @c1)");
            StringAssert.Contains(sql, "IF OBJECT_ID(N'dbo.CobrosReservados', N'U') IS NULL");
            StringAssert.Contains(sql, "Estado IN ('Reservado', 'Avisado')");
            Assert.AreEqual(0, LectorCobrosReservadosSaldo.Leer(null, new[] { "1" }).Count);
        }

        // ---------- Invariantes ----------

        [TestMethod]
        public void Invariantes_LasDosDeCobrosReservados_EnElCatalogo()
        {
            List<Invariante> catalogo = CatalogoInvariantes.Crear();
            foreach (string clave in new[] { "cobro-reservado-sin-pendiente", "impagado-con-reserva-sin-liquidar" })
            {
                Invariante i = catalogo.Single(x => x.Clave == clave);
                Assert.AreEqual(AreasInvariante.COBROS, i.Area);
                Assert.AreEqual(new DateTime(2026, 12, 11), i.Desde);
                Assert.IsNotNull(i.Medir, "Con Medir: sin la tabla dan 0 filas, no «no se pudo medir»");
            }
        }

        [DataTestMethod]
        [DataRow("sin-pendiente")]
        [DataRow("impagado")]
        public void Invariantes_SqlDeSoloLecturaConNolockYLaFormaDeSiempre(string cual)
        {
            string sql = cual == "impagado" ? CatalogoInvariantes.SQL_IMPAGADO_CON_RESERVA : CatalogoInvariantes.SQL_COBRO_RESERVADO_SIN_PENDIENTE;
            Assert.IsFalse(Regex.IsMatch(sql, @"\b(INSERT|UPDATE|DELETE|MERGE|EXEC|DROP|ALTER|CREATE|TRUNCATE)\b", RegexOptions.IgnoreCase));
            Assert.AreEqual(Regex.Matches(sql, @"\bdbo\.\w+").Count, Regex.Matches(sql, @"WITH \(NOLOCK\)").Count);
            StringAssert.StartsWith(sql, "SELECT TOP (@Tope) COUNT(*) OVER () AS Total,");
            StringAssert.Contains(sql, "AS Referencia");
            StringAssert.Contains(sql, "AS Detalle");
            StringAssert.Contains(sql, "@Desde");
            StringAssert.Contains(sql, "cr.Estado IN ('Reservado', 'Avisado')");
        }
    }
}
