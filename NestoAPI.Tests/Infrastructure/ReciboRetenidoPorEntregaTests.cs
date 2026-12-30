using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Controllers;
using NestoAPI.Infraestructure;
using NestoAPI.Infraestructure.ExtractosCliente;
using NestoAPI.Infraestructure.Rapports;
using NestoAPI.Models;
using NestoAPI.Models.PedidosVenta;
using NestoAPI.Models.Picking;
using NestoAPI.Models.Rapports;
using System;
using System.Collections.Generic;
using System.Data.Entity;
using System.Linq;
using System.Web.Http.Results;

namespace NestoAPI.Tests.Infrastructure
{
    /// <summary>
    /// Pedido 934358 (Carlos 30/12/26): el recibo que la remesa retiene por la entrega no cuenta como deuda vencida en ningún lado. La regla y
    /// los sitios en memoria: ficha del cliente, extracto, rapports y picking. (Plazos de pago, en PlazosPagoControllerTests; las consultas a
    /// mano, en ReciboRetenidoPorEntregaLocalDbTests; los avisos de facturas vencidas ya usaban el gating, SelectorAvisosFacturasVencidasTests.)
    /// </summary>
    [TestClass]
    public class ReciboRetenidoPorEntregaTests
    {
        private const string CLIENTE = "224";
        private const string RETENIDA = "NV2620720";
        private const string ENTREGADA = "NV2620001";
        private const string DEVUELTA = "NV2620002";
        private static readonly DateTime HOY = DateTime.Today;

        private int lecturas;

        [TestInitialize]
        public void Preparar() => lecturas = 0;

        private RecibosRetenidosPorEntrega Regla() => new RecibosRetenidosPorEntrega(null, (empresa, facturas) =>
        {
            lecturas++;
            return new Dictionary<string, short>
            {
                [RETENIDA] = Constantes.Agencias.ESTADO_TRAMITADO,
                [DEVUELTA] = Constantes.Agencias.ESTADO_DEVUELTO
            };
        });

        private static ExtractoCliente Apunte(string factura, decimal pendiente = 10m, string formaPago = "RCB", string tipo = "2", int diasVencido = 5,
            string cliente = CLIENTE, string contacto = "0")
            => new ExtractoCliente
            {
                Empresa = "1",
                Número = cliente,
                Contacto = contacto,
                Nº_Documento = factura,
                FormaPago = formaPago,
                TipoApunte = tipo,
                ImportePdte = pendiente,
                Importe = pendiente,
                Fecha = HOY.AddDays(-diasVencido),
                FechaVto = HOY.AddDays(-diasVencido)
            };

        private static DbSet<T> Set<T>(params T[] datos) where T : class
        {
            IQueryable<T> data = datos.AsQueryable();
            DbSet<T> set = A.Fake<DbSet<T>>(o => o.Implements<IQueryable<T>>());
            A.CallTo(() => ((IQueryable<T>)set).Provider).Returns(data.Provider);
            A.CallTo(() => ((IQueryable<T>)set).Expression).Returns(data.Expression);
            A.CallTo(() => ((IQueryable<T>)set).ElementType).Returns(data.ElementType);
            A.CallTo(() => ((IQueryable<T>)set).GetEnumerator()).ReturnsLazily(() => data.GetEnumerator());
            return set;
        }

        // ----- La regla -----

        [TestMethod]
        public void Regla_SoloElReciboConEnvioSinConfirmarOIncidentado()
        {
            EfectoVencido Efecto(string formaPago = "RCB ", string tipo = "2  ", string documento = "NV1 ", decimal pendiente = 10m)
                => new EfectoVencido { Empresa = "1", Documento = documento, FormaPago = formaPago, TipoApunte = tipo, ImportePendiente = pendiente };

            Assert.IsTrue(ReglaReciboRetenidoPorEntrega.EstaRetenido(Efecto(), Constantes.Agencias.ESTADO_TRAMITADO));
            Assert.IsTrue(ReglaReciboRetenidoPorEntrega.EstaRetenido(Efecto(), Constantes.Agencias.ESTADO_INCIDENTADO));
            Assert.IsFalse(ReglaReciboRetenidoPorEntrega.EstaRetenido(Efecto(), Constantes.Agencias.ESTADO_DEVUELTO), "Devuelto: cuenta");
            Assert.IsFalse(ReglaReciboRetenidoPorEntrega.EstaRetenido(Efecto(), null), "Entregado o sin envío: cuenta");
            Assert.IsFalse(ReglaReciboRetenidoPorEntrega.EstaRetenido(Efecto(formaPago: "TRN"), Constantes.Agencias.ESTADO_TRAMITADO));
            Assert.IsFalse(ReglaReciboRetenidoPorEntrega.EstaRetenido(Efecto(tipo: "4"), Constantes.Agencias.ESTADO_TRAMITADO), "Un impagado ya se giró");
            Assert.IsFalse(ReglaReciboRetenidoPorEntrega.EstaRetenido(Efecto(documento: "  "), Constantes.Agencias.ESTADO_TRAMITADO));
            Assert.IsFalse(ReglaReciboRetenidoPorEntrega.EstaRetenido(Efecto(pendiente: -10m), Constantes.Agencias.ESTADO_TRAMITADO), "A favor: no se toca");
        }

        [TestMethod]
        public void Regla_SinRecibosQueMirar_NiSeLee_YUnaLecturaPorEmpresa()
        {
            _ = Regla().SinRetenidos(new[] { Apunte(RETENIDA, formaPago: "TRN"), Apunte(RETENIDA, tipo: "4") });
            Assert.AreEqual(0, lecturas);

            List<ExtractoCliente> cuentan = Regla().SinRetenidos(new[] { Apunte(RETENIDA), Apunte(ENTREGADA), Apunte(DEVUELTA) });
            Assert.AreEqual(1, lecturas);
            CollectionAssert.AreEqual(new[] { ENTREGADA, DEVUELTA }, cuentan.Select(e => e.Nº_Documento).ToList());
        }

        [TestMethod]
        public void Regla_SiLaLecturaFalla_CuentaComoSiempre()
        {
            var falla = new RecibosRetenidosPorEntrega(null, (e, f) => throw new InvalidOperationException("sin BD"));

            Assert.AreEqual(1, falla.SinRetenidos(new[] { Apunte(RETENIDA) }).Count);
        }

        // ----- Ficha del cliente y extracto -----

        private ExtractosClienteController Extractos(params ExtractoCliente[] apuntes)
        {
            NVEntities db = A.Fake<NVEntities>();
            DbSet<ExtractoCliente> extracto = Set(apuntes);
            DbSet<CabFacturaVta> facturas = Set<CabFacturaVta>();
            A.CallTo(() => db.ExtractosCliente).Returns(extracto);
            A.CallTo(() => db.CabsFacturasVtas).Returns(facturas);
            foreach (ExtractoCliente a in apuntes)
            {
                // La proyección hace Trim de todo
                a.Efecto = a.Concepto = a.Vendedor = a.CCC = a.Ruta = a.Estado = a.Delegación = a.FormaVenta = a.Usuario = string.Empty;
            }
            return new ExtractosClienteController(A.Fake<IServicioCorreoElectronico>(), db) { RecibosRetenidos = Regla() };
        }

        [TestMethod]
        public void DeudaVencida_ElReciboRetenidoNo_ElEntregadoLaTransferenciaYElImpagadoSi()
        {
            ExtractosClienteController controlador = Extractos(Apunte(RETENIDA, 171.94m), Apunte(ENTREGADA, 1m), Apunte(DEVUELTA, 2m),
                Apunte(RETENIDA, 4m, formaPago: "TRN"), Apunte(RETENIDA, 8m, tipo: "4"));

            var respuesta = (OkNegotiatedContentResult<decimal>)controlador.GetDeudaVencida(CLIENTE, "0");

            Assert.AreEqual(15m, respuesta.Content);
        }

        [TestMethod]
        public void ExtractoPendiente_ElReciboRetenidoSigueEnLaListaYLoDice()
        {
            ExtractosClienteController controlador = Extractos(Apunte(RETENIDA, 171.94m), Apunte(ENTREGADA, 1m), Apunte(RETENIDA, 4m, formaPago: "TRN"),
                Apunte(RETENIDA, 8m, tipo: "4"), Apunte(RETENIDA, 16m, diasVencido: -10));

            List<ExtractoClienteDTO> lista = controlador.GetExtractosCliente(CLIENTE).ToList();

            Assert.AreEqual(5, lista.Count, "Es lo pendiente: no desaparece nada");
            ExtractoClienteDTO retenido = lista.Single(e => e.retenidoPorEntrega != null);
            Assert.AreEqual(171.94m, retenido.importePendiente);
            Assert.AreEqual("Retenido por la entrega del envío: no se ha girado todavía.", retenido.retenidoPorEntrega);
        }

        // ----- Rapports -----

        private short NivelRapports(params ExtractoCliente[] apuntes)
        {
            IQueryable<ExtractoCliente> extracto = apuntes.AsQueryable();
            var cliente = new ClienteSeguimientoLookup
            {
                Cliente = CLIENTE,
                Contacto = "0",
                NivelRiesgoPagos = ServicioRapports.NivelRiesgoPagos(false, extracto, CLIENTE, "0", HOY)
            };
            ServicioRapports.QuitarVencidaSiSoloEsReciboRetenido(new[] { cliente }, extracto, Regla(), HOY);
            return cliente.NivelRiesgoPagos;
        }

        [TestMethod]
        public void Rapports_ElReciboRetenidoEsDeudaNoVencida_ElRestoComoSiempre()
        {
            Assert.AreEqual(Constantes.NivelRiesgoPagos.TIENE_DEUDA_NO_VENCIDA, NivelRapports(Apunte(RETENIDA)));
            Assert.AreEqual(Constantes.NivelRiesgoPagos.TIENE_DEUDA_VENCIDA, NivelRapports(Apunte(ENTREGADA)));
            Assert.AreEqual(Constantes.NivelRiesgoPagos.TIENE_DEUDA_VENCIDA, NivelRapports(Apunte(RETENIDA, formaPago: "TRN")));
            Assert.AreEqual(Constantes.NivelRiesgoPagos.TIENE_DEUDA_VENCIDA, NivelRapports(Apunte(RETENIDA), Apunte(ENTREGADA)), "Debe otra vencida");
            Assert.AreEqual(Constantes.NivelRiesgoPagos.TIENE_IMPAGADOS_PENDIENTES, NivelRapports(Apunte(RETENIDA, tipo: "4")));
        }

        [TestMethod]
        public void Rapports_UnaSolaLecturaParaTodaLaLista_YPorContacto()
        {
            IQueryable<ExtractoCliente> extracto = new[]
            {
                Apunte(RETENIDA, cliente: "100"), Apunte(RETENIDA, cliente: "200"), Apunte(ENTREGADA, cliente: "200", contacto: "1")
            }.AsQueryable();
            List<ClienteSeguimientoLookup> lista = new[] { "100/0", "200/0", "200/1" }.Select(c => new ClienteSeguimientoLookup
            {
                Cliente = c.Split('/')[0],
                Contacto = c.Split('/')[1],
                NivelRiesgoPagos = Constantes.NivelRiesgoPagos.TIENE_DEUDA_VENCIDA
            }).ToList();

            ServicioRapports.QuitarVencidaSiSoloEsReciboRetenido(lista, extracto, Regla(), HOY);

            Assert.AreEqual(1, lecturas);
            CollectionAssert.AreEqual(new short[] { Constantes.NivelRiesgoPagos.TIENE_DEUDA_NO_VENCIDA, Constantes.NivelRiesgoPagos.TIENE_DEUDA_NO_VENCIDA,
                Constantes.NivelRiesgoPagos.TIENE_DEUDA_VENCIDA }, lista.Select(c => c.NivelRiesgoPagos).ToArray());
        }

        // ----- Picking: el pedido de prepago pagado no se retiene por un recibo que no hemos girado -----

        private static PedidoPicking PedidoPrepagoPagado(string retenido)
        {
            IRellenadorPrepagosService rellenador = A.Fake<IRellenadorPrepagosService>();
            A.CallTo(() => rellenador.Prepagos(A<int>._)).Returns(new List<PrepagoDTO> { new PrepagoDTO { Importe = 45.30m } });
            A.CallTo(() => rellenador.ExtractosPendientes(A<int>._)).Returns(new List<ExtractoClienteDTO>
            {
                new ExtractoClienteDTO { importePendiente = 171.94m, documento = RETENIDA, vencimiento = HOY.AddDays(-2), retenidoPorEntrega = retenido }
            });
            return new PedidoPicking(rellenador)
            {
                Id = 934358,
                PlazosPago = Constantes.PlazosPago.PREPAGO,
                Lineas = new List<LineaPedidoPicking>
                {
                    new LineaPedidoPicking { Id = 1, TipoLinea = Constantes.TiposLineaVenta.PRODUCTO, Producto = "A", Cantidad = 1, CantidadReservada = 1, Total = 45.30m }
                }
            };
        }

        [TestMethod]
        public void Picking_ElReciboRetenidoNoRetieneElPedidoDePrepago_ElQueCuentaSi()
        {
            PedidoPicking conRetenido = PedidoPrepagoPagado(ReglaReciboRetenidoPorEntrega.TEXTO);
            PedidoPicking conVencido = PedidoPrepagoPagado(null);
            conVencido.RegistrarEnElmah = null;

            Assert.IsTrue(conRetenido.CubiertoPorPrepago());
            Assert.AreEqual(45.30m, conRetenido.ImporteDisponiblePrepago);
            StringAssert.Contains(PedidoPicking.TextoReembolsosPendientesDeEntrega(conRetenido.ExtractosPendientes),
                "El recibo de la NV2620720 no se ha girado porque la agencia no ha confirmado la entrega: no cuenta como deuda.");
            Assert.IsFalse(conVencido.CubiertoPorPrepago());
        }
    }
}
