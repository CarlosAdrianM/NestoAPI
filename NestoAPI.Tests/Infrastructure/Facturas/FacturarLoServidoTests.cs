using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Controllers;
using NestoAPI.Infraestructure.Exceptions;
using NestoAPI.Infraestructure.Facturas;
using NestoAPI.Infraestructure.Facturas.Agrupacion;
using NestoAPI.Infraestructure.Facturas.FacturarLoServido;
using NestoAPI.Models;
using NestoAPI.Models.Facturas;
using System;
using System.Collections.Generic;
using System.Data.Entity;
using System.Linq;
using System.Net;
using System.Threading.Tasks;
using System.Web.Http.Results;
using static NestoAPI.Tests.Infrastructure.Facturas.Agrupacion.EstrategiaAgrupacionFinDeMesTests;

namespace NestoAPI.Tests.Infrastructure.Facturas
{
    /// <summary>
    /// Carlos 01/12/26: «Facturar lo servido». Un pedido «Al completar el pedido» (o con plazos distintos de la ficha) con mercancía ya en
    /// albarán y líneas pendientes: quien tiene el permiso factura lo servido, avisado antes (ensayo) de qué entra, qué se queda y el plazo
    /// legal de pago. Mismo mecanismo que el fin de mes (quitar y volver a poner MantenerJunto).
    /// </summary>
    [TestClass]
    public class FacturarLoServidoTests
    {
        private static readonly DateTime HOY = new DateTime(2026, 11, 30);

        private NVEntities db;
        private IServicioFacturas servicioFacturas;
        private List<CabPedidoVta> pedidos;
        private List<Modificacion> modificaciones;
        private bool? mantenerJuntoAlFacturar;

        [TestInitialize]
        public void Setup()
        {
            db = A.Fake<NVEntities>();
            servicioFacturas = A.Fake<IServicioFacturas>();
            pedidos = new List<CabPedidoVta>();
            modificaciones = new List<Modificacion>();
            ConfigurarDbSet(s =>
            {
                A.CallTo(() => s.Include(A<string>._)).Returns(s);
                A.CallTo(() => db.CabPedidoVtas).Returns(s);
            }, pedidos);
            ConfigurarDbSet(s => A.CallTo(() => db.Modificaciones).Returns(s), modificaciones);
            A.CallTo(() => servicioFacturas.CrearFactura(A<string>._, A<int>._, A<string>._, A<string>._, A<OpcionesPlazoLegalFactura>._))
                .ReturnsLazily((string e, int p, string u, string ua, OpcionesPlazoLegalFactura o) =>
                {
                    mantenerJuntoAlFacturar = pedidos.Single(x => x.Número == p).MantenerJunto;
                    return Task.FromResult(new CrearFacturaResponseDTO { Empresa = e, NumeroPedido = p, NumeroFactura = "NV2620001" });
                });
        }

        private ServicioFacturarLoServido Servicio()
        {
            ILectorPlazoLegalPedido lector = A.Fake<ILectorPlazoLegalPedido>();
            var datos = new DatosPlazoLegalFinDeMes();
            datos.Plazos.Add("60D", new DatosPlazosPago { Numero = "60D", NumeroPlazos = 1, DiasPrimerPlazo = 60 });
            datos.Plazos.Add("30D", new DatosPlazosPago { Numero = "30D", NumeroPlazos = 1, DiasPrimerPlazo = 30 });
            A.CallTo(() => lector.Leer(A<string>._, A<string>._, A<string>._, A<int>._)).Returns(new DatosPlazoLegalPedido { Datos = datos });
            return new ServicioFacturarLoServido(db, servicioFacturas)
            {
                Hoy = () => HOY,
                LectorPlazoLegal = lector,
                POSoloEntera = () => true,
                LectorPOEntera = (e, p) => Task.FromResult<DatosPOEnteraPedido>(null)
            };
        }

        /// <summary>Pedido 931412 «al completar», 60 días: dos albaranes (03/11 y 10/11) y una línea pendiente.</summary>
        private CabPedidoVta PedidoAlCompletar(string plazos = "60D", string suPedido = null)
        {
            var pedido = new CabPedidoVta
            {
                Empresa = "1",
                Número = 931412,
                Nº_Cliente = "12345",
                Contacto = "0",
                IVA = "G21",
                Periodo_Facturacion = "NRM",
                PlazosPago = plazos,
                Forma_Pago = "RCB",
                MantenerJunto = true,
                ModoFacturacion = Constantes.Pedidos.ModosFacturacion.AL_COMPLETAR,
                SuPedido = suPedido,
                LinPedidoVtas = new List<LinPedidoVta>
                {
                    Linea(1, Constantes.EstadosLineaVenta.ALBARAN, 732380, new DateTime(2026, 11, 3), 100m),
                    Linea(2, Constantes.EstadosLineaVenta.ALBARAN, 732390, new DateTime(2026, 11, 10), 50m),
                    Linea(3, Constantes.EstadosLineaVenta.PENDIENTE, null, null, 30m)
                }
            };
            pedidos.Add(pedido);
            return pedido;
        }

        private static LinPedidoVta Linea(int orden, short estado, int? albaran, DateTime? fecha, decimal baseImponible) => new LinPedidoVta
        {
            Empresa = "1",
            Número = 931412,
            Nº_Orden = orden,
            Producto = "P" + orden,
            Texto = "Producto " + orden,
            Cantidad = 1,
            Estado = estado,
            Nº_Albarán = albaran,
            Fecha_Albarán = fecha,
            Base_Imponible = baseImponible,
            Total = baseImponible * 1.21m
        };

        private static FacturarLoServidoRequestDTO Peticion(bool ensayo, bool? aceptado = null)
            => new FacturarLoServidoRequestDTO { Empresa = "1", Pedido = 931412, Ensayo = ensayo, PlazoLegalAceptado = aceptado };

        [TestMethod]
        public async Task Ensayo_DiceQueEntraQueSeQuedaYElPlazoLegal_SinEscribirNada()
        {
            PedidoAlCompletar();

            FacturarLoServidoDTO r = await Servicio().Ejecutar(Peticion(ensayo: true), "NUEVAVISION\\Alfredo");

            Assert.IsTrue(r.Ensayo);
            Assert.IsTrue(r.SePuedeFacturar);
            Assert.IsNull(r.Motivo);
            Assert.AreEqual("Al completar el pedido", r.ModoFacturacion);
            CollectionAssert.AreEqual(new int?[] { 732380, 732390 }, r.Albaranes.Select(a => a.Albaran).ToArray());
            Assert.AreEqual(150m, r.BaseImponible);
            Assert.AreEqual(3, r.LineasPendientes.Single().Linea);
            Assert.AreEqual(30m, r.BaseImponiblePendiente);
            Assert.AreEqual("60D", r.PlazosPago);
            Assert.AreEqual("RCB", r.FormaPago);
            // 30/11 + 60 = 29/01/2027; desde el 03/11 son 87 días: supera en 27.
            CollectionAssert.AreEqual(new[] { new DateTime(2027, 1, 29) }, r.Vencimientos.ToArray());
            Assert.IsTrue(r.PlazoLegal.Supera);
            Assert.AreEqual(27, r.PlazoLegal.DiasDeExceso);
            Assert.IsTrue(r.Avisos.Any(a => a.Contains("se queda en el pedido 931412, que sigue en modo de facturación «Al completar el pedido»")));
            Assert.IsNull(r.NumeroFactura);
            Assert.AreEqual(0, modificaciones.Count);
            Assert.IsTrue(pedidos.Single().MantenerJunto);
            A.CallTo(() => servicioFacturas.CrearFactura(A<string>._, A<int>._, A<string>._, A<string>._, A<OpcionesPlazoLegalFactura>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task Facturar_QuitaMantenerJuntoParaLaFacturaYLoVuelveAPoner_ConRastro()
        {
            PedidoAlCompletar(plazos: "30D");

            FacturarLoServidoDTO r = await Servicio().Ejecutar(Peticion(ensayo: false), "NUEVAVISION\\Alfredo");

            Assert.AreEqual("NV2620001", r.NumeroFactura);
            Assert.AreEqual("1", r.EmpresaFactura);
            Assert.AreEqual(false, mantenerJuntoAlFacturar, "el procedimiento no ve la marca");
            Assert.IsTrue(pedidos.Single().MantenerJunto, "lo que queda sigue «al completar»");
            Modificacion rastro = modificaciones.Single();
            Assert.AreEqual("Pedidos", rastro.Tabla);
            Assert.AreEqual("NUEVAVISION\\Alfredo", rastro.Usuario);
            StringAssert.Contains(rastro.Nuevo, "Facturar lo servido");
            StringAssert.Contains(rastro.Nuevo, "\"LineasFacturadas\":[1,2]");
            StringAssert.Contains(rastro.Anterior, "\"LineasPendientes\":[3]");
            Assert.IsFalse(r.PlazoLegal.Supera, "30 días: 30/12, a 57 días del 03/11");
        }

        [TestMethod]
        public async Task Facturar_SuperaElPlazoLegalYNoLoAcepta_409SinTocarNada()
        {
            PedidoAlCompletar();

            FacturacionException ex = await Assert.ThrowsExceptionAsync<FacturacionException>(
                () => Servicio().Ejecutar(Peticion(ensayo: false, aceptado: false), "NUEVAVISION\\Alfredo"));

            Assert.AreEqual(ReglaPlazoLegalPago.CODIGO_SIN_ACEPTAR, ex.GetErrorCode());
            Assert.AreEqual(HttpStatusCode.Conflict, ex.StatusCode);
            Assert.IsTrue(((PlazoLegalPago)ex.Context.AdditionalData["PlazoLegal"]).Supera);
            StringAssert.Contains(ex.Message, "supera en 27 días");
            Assert.AreEqual(0, modificaciones.Count);
            Assert.IsTrue(pedidos.Single().MantenerJunto);
            A.CallTo(() => servicioFacturas.CrearFactura(A<string>._, A<int>._, A<string>._, A<string>._, A<OpcionesPlazoLegalFactura>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task Facturar_SuperaYLoAcepta_Factura_ConstaEnElRastro()
        {
            PedidoAlCompletar();

            FacturarLoServidoDTO r = await Servicio().Ejecutar(Peticion(ensayo: false, aceptado: true), "NUEVAVISION\\Alfredo");

            Assert.AreEqual("NV2620001", r.NumeroFactura);
            StringAssert.Contains(modificaciones.Single().Nuevo, "Aceptado por el usuario");
        }

        [TestMethod]
        public async Task ConPO_YLoPendiente_NoSaltaLaReglaDeLaPO()
        {
            PedidoAlCompletar(suPedido: "PO00474329");

            FacturarLoServidoDTO ensayo = await Servicio().Ejecutar(Peticion(ensayo: true), "NUEVAVISION\\Alfredo");
            Assert.IsFalse(ensayo.SePuedeFacturar);
            StringAssert.Contains(ensayo.Motivo, "una P.O. va en una sola factura");

            FacturacionException ex = await Assert.ThrowsExceptionAsync<FacturacionException>(
                () => Servicio().Ejecutar(Peticion(ensayo: false, aceptado: true), "NUEVAVISION\\Alfredo"));
            Assert.AreEqual(ReglaPOEntera.CODIGO, ex.GetErrorCode());
            Assert.AreEqual(0, modificaciones.Count);
        }

        [TestMethod]
        public async Task SinNadaEnAlbaran_NoSePuede()
        {
            CabPedidoVta pedido = PedidoAlCompletar();
            foreach (LinPedidoVta l in pedido.LinPedidoVtas)
            {
                l.Estado = Constantes.EstadosLineaVenta.PENDIENTE;
            }

            FacturarLoServidoDTO r = await Servicio().Ejecutar(Peticion(ensayo: true), "NUEVAVISION\\Alfredo");

            Assert.IsFalse(r.SePuedeFacturar);
            StringAssert.Contains(r.Motivo, "no tiene nada en albarán");
            Assert.IsNull(r.PlazoLegal);
        }

        [TestMethod]
        public async Task LaFacturaFalla_SeVuelveAPonerMantenerJunto_YSeLanza()
        {
            PedidoAlCompletar(plazos: "30D");
            A.CallTo(() => servicioFacturas.CrearFactura(A<string>._, A<int>._, A<string>._, A<string>._, A<OpcionesPlazoLegalFactura>._))
                .Throws(new FacturacionException("No hay IVA", "FACTURACION_IVA_FALTANTE"));

            _ = await Assert.ThrowsExceptionAsync<FacturacionException>(
                () => Servicio().Ejecutar(Peticion(ensayo: false), "NUEVAVISION\\Alfredo"));

            Assert.IsTrue(pedidos.Single().MantenerJunto);
        }

        [TestMethod]
        public void Motivo_FinDeMesNotaDeEntregaYSinIva()
        {
            Assert.IsNotNull(ReglaFacturarLoServido.Motivo(new CabPedidoVta { Número = 1, NotaEntrega = true }, null));
            StringAssert.Contains(ReglaFacturarLoServido.Motivo(new CabPedidoVta { Número = 1, Periodo_Facturacion = "FDM", IVA = "G21" }, null), "fin de mes");
        }

        // ----- El endpoint -----

        [TestMethod]
        public async Task Endpoint_SinPermiso_403DeUsted()
        {
            var controller = new FacturasController(A.Fake<IServicioFacturas>(), A.Fake<IGestorFacturas>())
            {
                TienePermisoFacturarLoServido = u => false,
                EjecutarFacturarLoServido = (p, u) => throw new AssertFailedException("no debe llamarse")
            };

            var resultado = await controller.FacturarLoServido(Peticion(ensayo: true)) as NegotiatedContentResult<string>;

            Assert.AreEqual(HttpStatusCode.Forbidden, resultado.StatusCode);
            StringAssert.Contains(resultado.Content, "pídaselo a Facturación");
        }

        [TestMethod]
        public async Task Endpoint_ConPermiso_DevuelveLoDelServicio()
        {
            var esperado = new FacturarLoServidoDTO { Pedido = 931412, Ensayo = true };
            var controller = new FacturasController(A.Fake<IServicioFacturas>(), A.Fake<IGestorFacturas>())
            {
                TienePermisoFacturarLoServido = u => true,
                EjecutarFacturarLoServido = (p, u) => Task.FromResult(esperado)
            };

            var resultado = await controller.FacturarLoServido(Peticion(ensayo: true)) as OkNegotiatedContentResult<FacturarLoServidoDTO>;

            Assert.AreSame(esperado, resultado.Content);
        }

        // ----- El mensaje de #915 con el camino real -----

        [TestMethod]
        public void MensajeBloqueo_ConPermiso_FacturarLoServido_PlazosDistintos_SinPorEntregas()
        {
            var servicio = new ServicioFacturas(db) { PermisoFacturarLoServido = u => true, PlazosSonDeLaFicha = p => false };
            CabPedidoVta pedido = PedidoAlCompletar();

            string mensaje = servicio.MensajeBloqueoAlCompletar(pedido, "NUEVAVISION\\Alfredo");

            StringAssert.Contains(mensaje, "le queda 1 línea sin albarán");
            Assert.IsTrue(mensaje.EndsWith("puede usar «Facturar lo servido»."));
        }

        [TestMethod]
        public void MensajeBloqueo_SinPermiso_PlazosDeLaFicha_PorEntregasOPedirloAFacturacion()
        {
            var servicio = new ServicioFacturas(db) { PermisoFacturarLoServido = u => false, PlazosSonDeLaFicha = p => true };

            string mensaje = servicio.MensajeBloqueoAlCompletar(PedidoAlCompletar(), "NUEVAVISION\\Pedro");

            Assert.IsTrue(mensaje.EndsWith("cambie el modo de facturación a «Por entregas» o pídaselo a Facturación («Facturar lo servido»)."));
        }
    }
}
