using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Controllers;
using NestoAPI.Infraestructure;
using NestoAPI.Infraestructure.ExtractosCliente;
using NestoAPI.Infraestructure.Rapports;
using NestoAPI.Infraestructure.Remesas;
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

        private const string CON_RETORNO = "NV2620003";
        private string[] clientesConNegativos = new string[0];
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
        }, (empresa, facturas) =>
        {
            CollectionAssert.DoesNotContain(facturas.ToList(), RETENIDA, "El retorno solo se mira en lo que la entrega deja pasar");
            return new Dictionary<string, DateTime?> { [CON_RETORNO] = null };
        }, (empresa, clientes) => clientesConNegativos, () => new CondicionesRetencionRemesa());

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

            Assert.AreEqual(ReglaReciboRetenidoPorEntrega.TEXTO, ReglaReciboRetenidoPorEntrega.Motivo(Efecto(), Constantes.Agencias.ESTADO_TRAMITADO, false));
            Assert.AreEqual(ReglaReciboRetenidoPorEntrega.TEXTO, ReglaReciboRetenidoPorEntrega.Motivo(Efecto(), Constantes.Agencias.ESTADO_INCIDENTADO, false));
            Assert.IsNull(ReglaReciboRetenidoPorEntrega.Motivo(Efecto(), Constantes.Agencias.ESTADO_DEVUELTO, false), "Devuelto: cuenta");
            Assert.IsNull(ReglaReciboRetenidoPorEntrega.Motivo(Efecto(), null, false), "Entregado o sin envío: cuenta");
            Assert.IsNull(ReglaReciboRetenidoPorEntrega.Motivo(Efecto(formaPago: "TRN"), Constantes.Agencias.ESTADO_TRAMITADO, false));
            Assert.IsNull(ReglaReciboRetenidoPorEntrega.Motivo(Efecto(tipo: "4"), Constantes.Agencias.ESTADO_TRAMITADO, false), "Un impagado ya se giró");
            Assert.IsNull(ReglaReciboRetenidoPorEntrega.Motivo(Efecto(documento: "  "), Constantes.Agencias.ESTADO_TRAMITADO, false));
            Assert.IsNull(ReglaReciboRetenidoPorEntrega.Motivo(Efecto(pendiente: -10m), Constantes.Agencias.ESTADO_TRAMITADO, false), "A favor: no se toca");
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

        [TestMethod]
        public void Regla_RetornoPendiente_TampocoCuenta_PeroLaEntregaManda()
        {
            var efecto = new EfectoVencido { Empresa = "1", Documento = "NV1", FormaPago = "RCB", TipoApunte = "2", ImportePendiente = 10m };

            Assert.AreEqual(ReglaReciboRetenidoPorEntrega.TEXTO_RETORNO, ReglaReciboRetenidoPorEntrega.Motivo(efecto, null, true));
            Assert.AreEqual(ReglaReciboRetenidoPorEntrega.TEXTO, ReglaReciboRetenidoPorEntrega.Motivo(efecto, Constantes.Agencias.ESTADO_TRAMITADO, true));
            Assert.IsNull(ReglaReciboRetenidoPorEntrega.Motivo(efecto, Constantes.Agencias.ESTADO_DEVUELTO, true), "Devuelto: cuenta, como en la remesa");
            efecto.TipoApunte = "4";
            Assert.IsNull(ReglaReciboRetenidoPorEntrega.Motivo(efecto, null, true), "Un impagado ya se giró");
            efecto.TipoApunte = "2";
            efecto.FormaPago = "TRN";
            Assert.IsNull(ReglaReciboRetenidoPorEntrega.Motivo(efecto, null, true));
        }

        [TestMethod]
        public void Regla_RetornoPendiente_HastaElTopeOLaRectificativa_ComoLaRemesa()
        {
            Assert.AreEqual(0, Regla().SinRetenidos(new[] { Apunte(CON_RETORNO) }).Count);
            Assert.AreEqual(1, Regla().SinRetenidos(new[] { Apunte(CON_RETORNO, diasVencido: 15) }).Count, "Pasado el tope la remesa lo gira");
            clientesConNegativos = new[] { CLIENTE };
            Assert.AreEqual(1, Regla().SinRetenidos(new[] { Apunte(CON_RETORNO) }).Count, "Con la rectificativa hecha ya no se espera");
        }

        [TestMethod]
        public void Regla_SiFallaElRetorno_LaEntregaSigueReteniendo()
        {
            var falla = new RecibosRetenidosPorEntrega(null, (e, f) => new Dictionary<string, short> { [RETENIDA] = Constantes.Agencias.ESTADO_TRAMITADO },
                (e, f) => throw new InvalidOperationException("sin BD"));

            CollectionAssert.AreEqual(new[] { CON_RETORNO }, falla.SinRetenidos(new[] { Apunte(RETENIDA), Apunte(CON_RETORNO) }).Select(e => e.Nº_Documento).ToList());
        }

        [TestMethod]
        public void GatingRetorno_LosLimitesDeLaConsulta_LosMismosDiasQueMotivoRetencion()
        {
            for (DateTime hoy = new DateTime(2026, 12, 21); hoy < new DateTime(2027, 1, 4); hoy = hoy.AddDays(1))
            {
                for (int atras = 0; atras < 25; atras++)
                {
                    DateTime dia = hoy.AddDays(-atras);
                    Assert.AreEqual(GatingRetornoFacturas.MotivoRetencion(dia, hoy, hoy, false, 3, 15) != null,
                        dia >= GatingRetornoFacturas.RetieneSiRecibidoDesde(hoy, 3), $"Recibido el {dia:dd/MM}, hoy {hoy:dd/MM}");
                    Assert.AreEqual(GatingRetornoFacturas.MotivoRetencion(null, dia, hoy, false, 3, 15) != null,
                        dia >= GatingRetornoFacturas.RetieneSiVenceDesde(hoy, 15), $"Vencido el {dia:dd/MM}, hoy {hoy:dd/MM}");
                }
            }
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
                Apunte(RETENIDA, 8m, tipo: "4"), Apunte(RETENIDA, 16m, diasVencido: -10), Apunte(CON_RETORNO, 32m));

            List<ExtractoClienteDTO> lista = controlador.GetExtractosCliente(CLIENTE).ToList();

            Assert.AreEqual(6, lista.Count, "Es lo pendiente: no desaparece nada");
            Assert.AreEqual("Retenido por el retorno pendiente del pedido: no se ha girado todavía.", lista.Single(e => e.importePendiente == 32m).retenidoPorEntrega);
            ExtractoClienteDTO retenido = lista.Single(e => e.retenidoPorEntrega != null && e.importePendiente != 32m);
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

            PedidoPicking conRetorno = PedidoPrepagoPagado(ReglaReciboRetenidoPorEntrega.TEXTO_RETORNO);
            Assert.IsTrue(conRetorno.CubiertoPorPrepago());
            StringAssert.Contains(PedidoPicking.TextoReembolsosPendientesDeEntrega(conRetorno.ExtractosPendientes), "porque el pedido tiene un retorno pendiente: no cuenta");
        }
    }
}
