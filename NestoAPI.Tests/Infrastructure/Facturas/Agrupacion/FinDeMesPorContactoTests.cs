using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Infraestructure.Facturas;
using NestoAPI.Infraestructure.Facturas.Agrupacion;
using NestoAPI.Models;
using NestoAPI.Models.Facturas;
using static NestoAPI.Tests.Infrastructure.Facturas.Agrupacion.EstrategiaAgrupacionFinDeMesTests;

namespace NestoAPI.Tests.Infrastructure.Facturas.Agrupacion
{
    /// <summary>
    /// Sugerencia 1522 (Alfredo y Manuel, Carlos 30/11/26): fin de mes con una factura por contacto (por defecto) o juntando los
    /// contactos (elegible por cliente), clientes excluidos al lanzarlo y vista previa con el MISMO código que la ejecución.
    /// Estrategia y motor reales contra DbSets falsos; solo se simula <see cref="IServicioFacturas"/>.
    /// </summary>
    [TestClass]
    public class FinDeMesPorContactoTests
    {
        private static readonly DateTime CORTE = new DateTime(2026, 11, 30);
        private static readonly DateTime EN_NOVIEMBRE = new DateTime(2026, 11, 10);
        private static readonly DateTime EN_DICIEMBRE = new DateTime(2026, 12, 1);

        private NVEntities db;
        private IServicioFacturas servicioFacturas;
        private List<Modificacion> modificaciones;
        private List<int> facturados;
        private List<CabPedidoVta> pedidos;

        [TestInitialize]
        public void Setup()
        {
            db = A.Fake<NVEntities>();
            servicioFacturas = A.Fake<IServicioFacturas>();
            modificaciones = new List<Modificacion>();
            pedidos = new List<CabPedidoVta>();
            ConfigurarDbSet(s => A.CallTo(() => db.PedidosEspeciales).Returns(s), new List<PedidosEspeciale>());
            ConfigurarDbSet(s => A.CallTo(() => db.Ubicaciones).Returns(s), new List<Ubicacion>());
            ConfigurarDbSet(s => A.CallTo(() => db.Modificaciones).Returns(s), modificaciones);
            ConfigurarDbSet(s => A.CallTo(() => db.CabPedidoVtas).Returns(s), pedidos);
            ConfigurarDbSet(s => A.CallTo(() => db.Clientes).Returns(s), new List<Cliente>
            {
                new Cliente { Empresa = "1", Nº_Cliente = "2341", Contacto = "0  ", ClientePrincipal = true, CIF_NIF = "B12345678", IVA = "G21", Nombre = "Centro 2341", Dirección = "Calle Principal 1", CodPostal = "28001", Población = "Madrid", Provincia = "Madrid" },
                new Cliente { Empresa = "1", Nº_Cliente = "2341", Contacto = "2  ", ClientePrincipal = false, IVA = "G21", Nombre = "Centro 2341 Norte", Dirección = "Calle Norte 2", CodPostal = "28100", Población = "Alcobendas", Provincia = "Madrid" },
                new Cliente { Empresa = "1", Nº_Cliente = "2341", Contacto = "17 ", ClientePrincipal = false, IVA = "G21", Nombre = "Centro 2341 Sur", Dirección = "Calle Sur 17", CodPostal = "28900", Población = "Getafe", Provincia = "Madrid" },
                new Cliente { Empresa = "1", Nº_Cliente = "40183", Contacto = "0", ClientePrincipal = true, CIF_NIF = "B12345678", Nombre = "Centro", IVA = "G21" },
                new Cliente { Empresa = "1", Nº_Cliente = "50000", Contacto = "0", ClientePrincipal = true, CIF_NIF = "B12345678", Nombre = "Centro", IVA = "G21", Dirección = "Principal 50000" },
                new Cliente { Empresa = "1", Nº_Cliente = "50000", Contacto = "3", ClientePrincipal = false, IVA = "G21" }
            });

            facturados = new List<int>();
            A.CallTo(() => servicioFacturas.CrearFactura(A<string>._, A<int>._, A<string>._, A<string>._, A<OpcionesPlazoLegalFactura>._))
                .ReturnsLazily((string e, int p, string u, string ua, OpcionesPlazoLegalFactura o) =>
                {
                    facturados.Add(p);
                    return Task.FromResult(new CrearFacturaResponseDTO { Empresa = e, NumeroPedido = p, NumeroFactura = "NV26" + p });
                });
        }

        // ----- Reglas puras: AgruparPedidos -----

        [TestMethod]
        public void AgruparPedidos_PorDefecto_UnGrupoPorContacto()
        {
            List<GrupoPedidosFinDeMes> grupos = EstrategiaAgrupacionFinDeMes.AgruparPedidos(new[]
            {
                Pedido(100, "2341", "0  ", Linea(1, Constantes.EstadosLineaVenta.ALBARAN, EN_NOVIEMBRE)),
                Pedido(200, "2341", "2", Linea(2, Constantes.EstadosLineaVenta.ALBARAN, EN_NOVIEMBRE)),
                Pedido(300, "2341", "2", Linea(3, Constantes.EstadosLineaVenta.ALBARAN, EN_NOVIEMBRE)),
                Pedido(400, "2341", "17", Linea(4, Constantes.EstadosLineaVenta.ALBARAN, EN_NOVIEMBRE))
            }, new HashSet<string>()).ToList();

            Assert.AreEqual(3, grupos.Count, "una factura por contacto");
            CollectionAssert.AreEqual(new[] { "0", "17", "2" }, grupos.Select(g => g.Contacto).ToArray());
            CollectionAssert.AreEqual(new[] { 200, 300 }, grupos.Single(g => g.Contacto == "2").Pedidos.Select(p => p.Número).ToArray());
            Assert.IsTrue(grupos.All(g => !g.JuntarContactos));
            Assert.AreEqual("1|2341|2|G21", grupos.Single(g => g.Contacto == "2").Clave);
        }

        [TestMethod]
        public void AgruparPedidos_ClienteQueJunta_UnSoloGrupoConTodosLosContactos()
        {
            List<GrupoPedidosFinDeMes> grupos = EstrategiaAgrupacionFinDeMes.AgruparPedidos(new[]
            {
                Pedido(100, "2341", "0", Linea(1, Constantes.EstadosLineaVenta.ALBARAN, EN_NOVIEMBRE)),
                Pedido(200, "2341", "2", Linea(2, Constantes.EstadosLineaVenta.ALBARAN, EN_NOVIEMBRE)),
                Pedido(300, "OTRO", "5", Linea(3, Constantes.EstadosLineaVenta.ALBARAN, EN_NOVIEMBRE)),
                Pedido(400, "OTRO", "6", Linea(4, Constantes.EstadosLineaVenta.ALBARAN, EN_NOVIEMBRE))
            }, new HashSet<string> { " 2341 " }).ToList();

            GrupoPedidosFinDeMes junta = grupos.Single(g => g.Cliente == "2341");
            Assert.IsTrue(junta.JuntarContactos);
            Assert.IsNull(junta.Contacto);
            Assert.AreEqual("1|2341|*|G21", junta.Clave);
            CollectionAssert.AreEqual(new[] { 100, 200 }, junta.Pedidos.Select(p => p.Número).ToArray());
            Assert.AreEqual(2, grupos.Count(g => g.Cliente == "OTRO"), "el otro cliente no junta: uno por contacto");
        }

        [TestMethod]
        public void AgruparPedidos_IVAsDistintos_NuncaJuntos_NiJuntandoContactos()
        {
            CabPedidoVta e52 = Pedido(100, "2341", "0", Linea(1, Constantes.EstadosLineaVenta.ALBARAN, EN_NOVIEMBRE));
            e52.IVA = "E52";
            CabPedidoVta g21 = Pedido(200, "2341", "0", Linea(2, Constantes.EstadosLineaVenta.ALBARAN, EN_NOVIEMBRE));
            CabPedidoVta g21Otro = Pedido(300, "2341", "2", Linea(3, Constantes.EstadosLineaVenta.ALBARAN, EN_NOVIEMBRE));

            List<GrupoPedidosFinDeMes> porContacto = EstrategiaAgrupacionFinDeMes.AgruparPedidos(new[] { e52, g21, g21Otro }, new HashSet<string>()).ToList();
            List<GrupoPedidosFinDeMes> juntando = EstrategiaAgrupacionFinDeMes.AgruparPedidos(new[] { e52, g21, g21Otro }, new HashSet<string> { "2341" }).ToList();

            Assert.AreEqual(3, porContacto.Count, "contacto 0 E52, contacto 0 G21 y contacto 2 G21");
            Assert.AreEqual(2, juntando.Count, "uno por IVA");
            CollectionAssert.AreEqual(new[] { 200, 300 }, juntando.Single(g => g.IVA == "G21").Pedidos.Select(p => p.Número).ToArray());
        }

        [TestMethod]
        public void AgruparPedidos_ContactoConUnSoloPedido_SuGrupo()
        {
            List<GrupoPedidosFinDeMes> grupos = EstrategiaAgrupacionFinDeMes.AgruparPedidos(new[]
            {
                Pedido(100, "2341", "17", Linea(1, Constantes.EstadosLineaVenta.ALBARAN, EN_NOVIEMBRE))
            }, new HashSet<string>()).ToList();

            Assert.AreEqual(1, grupos.Count);
            Assert.AreEqual("17", grupos[0].Contacto);
        }

        [TestMethod]
        public void AgruparPedidos_UnSoloContacto_LosDosModosDanLoMismo()
        {
            CabPedidoVta[] lista =
            {
                Pedido(100, "2341", "0", Linea(1, Constantes.EstadosLineaVenta.ALBARAN, EN_NOVIEMBRE)),
                Pedido(200, "2341", "0", Linea(2, Constantes.EstadosLineaVenta.ALBARAN, EN_NOVIEMBRE))
            };

            var porContacto = EstrategiaAgrupacionFinDeMes.AgruparPedidos(lista, new HashSet<string>()).Single();
            var juntando = EstrategiaAgrupacionFinDeMes.AgruparPedidos(lista, new HashSet<string> { "2341" }).Single();

            CollectionAssert.AreEqual(porContacto.Pedidos.Select(p => p.Número).ToArray(), juntando.Pedidos.Select(p => p.Número).ToArray());
        }

        [TestMethod]
        public void SeleccionarGrupos_PedidosConPO_NoEntranEnNingunModo_YSalenEnPedidosConPO()
        {
            CabPedidoVta conPO = Pedido(100, "2341", "2", Linea(1, Constantes.EstadosLineaVenta.ALBARAN, EN_NOVIEMBRE));
            conPO.SuPedido = "PO123";
            pedidos.AddRange(new[] { conPO, Pedido(200, "2341", "2", Linea(2, Constantes.EstadosLineaVenta.ALBARAN, EN_NOVIEMBRE)) });
            var estrategia = new EstrategiaAgrupacionFinDeMes(db, Preferencias());

            CollectionAssert.AreEqual(new[] { 200 }, estrategia.SeleccionarGrupos("1", CORTE).Single().Pedidos.Select(p => p.Número).ToArray());
            CollectionAssert.AreEqual(new[] { 100 }, estrategia.PedidosConPO("1", CORTE).Select(p => p.Número).ToArray());
        }

        // ----- Destino de cada contacto -----

        [TestMethod]
        public void ElegirDestino_PorContacto_ElMasAntiguoDeEseContacto_SinCambiarContactos()
        {
            var estrategia = new EstrategiaAgrupacionFinDeMes(db, Preferencias());
            var grupo = new GrupoPedidosFinDeMes
            {
                Empresa = "1", Cliente = "2341", IVA = "G21", Contacto = "2",
                Pedidos = new List<CabPedidoVta>
                {
                    Pedido(300, "2341", "2  ", Linea(3, Constantes.EstadosLineaVenta.ALBARAN, EN_NOVIEMBRE)),
                    Pedido(200, "2341", "2  ", Linea(2, Constantes.EstadosLineaVenta.ALBARAN, EN_NOVIEMBRE))
                }
            };

            CabPedidoVta destino = estrategia.ElegirDestino(grupo, CORTE);

            Assert.AreEqual(200, destino.Número);
            Assert.AreEqual("2  ", destino.Contacto, "no se le pone el contacto principal");
        }

        [TestMethod]
        public void ElegirDestino_PorContacto_ElMasAntiguoTieneAlbaranesPosteriores_ElSiguiente()
        {
            var estrategia = new EstrategiaAgrupacionFinDeMes(db, Preferencias());
            var grupo = new GrupoPedidosFinDeMes
            {
                Empresa = "1", Cliente = "2341", IVA = "G21", Contacto = "2",
                Pedidos = new List<CabPedidoVta>
                {
                    Pedido(200, "2341", "2", Linea(2, Constantes.EstadosLineaVenta.ALBARAN, EN_NOVIEMBRE), Linea(5, Constantes.EstadosLineaVenta.ALBARAN, EN_DICIEMBRE)),
                    Pedido(300, "2341", "2", Linea(3, Constantes.EstadosLineaVenta.ALBARAN, EN_NOVIEMBRE))
                }
            };

            Assert.AreEqual(300, estrategia.ElegirDestino(grupo, CORTE).Número);
        }

        // ----- Ejecución -----

        [TestMethod]
        public async Task Facturar_Cliente2341_PorDefecto_UnaFacturaPorContacto()
        {
            // Regresión de NV2619363 (30/11/26): juntó los albaranes de los contactos 2 y 17 a nombre del contacto 0.
            CabPedidoVta c0 = Pedido(100, "2341", "0", Linea(1, Constantes.EstadosLineaVenta.ALBARAN, EN_NOVIEMBRE));
            CabPedidoVta c2a = Pedido(200, "2341", "2", Linea(2, Constantes.EstadosLineaVenta.ALBARAN, EN_NOVIEMBRE));
            CabPedidoVta c2b = Pedido(250, "2341", "2", Linea(3, Constantes.EstadosLineaVenta.ALBARAN, EN_NOVIEMBRE));
            CabPedidoVta c17 = Pedido(300, "2341", "17", Linea(4, Constantes.EstadosLineaVenta.ALBARAN, EN_NOVIEMBRE));
            pedidos.AddRange(new[] { c0, c2a, c2b, c17 });

            ResultadoFacturacionFinDeMes resultado = await Servicio().Facturar("1", CORTE, null, null, "usuario");

            CollectionAssert.AreEquivalent(new[] { 100, 200, 300 }, facturados, "tres facturas: contactos 0, 2 y 17");
            Assert.AreEqual(3, resultado.Facturas.Count);
            CollectionAssert.AreEquivalent(new[] { "0", "2", "17" }, resultado.Facturas.Select(f => f.Contacto).ToArray());
            CollectionAssert.AreEquivalent(new[] { 2, 3 }, c2a.LinPedidoVtas.Select(l => l.Nº_Orden).ToArray(), "el 2 solo con lo del 2");
            CollectionAssert.AreEquivalent(new[] { 1 }, c0.LinPedidoVtas.Select(l => l.Nº_Orden).ToArray(), "al 0 no le llega nada de los otros");
            Assert.AreEqual("2", c2a.Contacto);
            Assert.AreEqual("17", c17.Contacto);
            Assert.AreEqual(0, resultado.Saltados.Count);
        }

        [TestMethod]
        public async Task Facturar_ClienteQueJunta_UnaFacturaALaFichaPrincipal()
        {
            CabPedidoVta c2 = Pedido(100, "2341", "2", Linea(1, Constantes.EstadosLineaVenta.ALBARAN, EN_NOVIEMBRE));
            CabPedidoVta c17 = Pedido(200, "2341", "17", Linea(2, Constantes.EstadosLineaVenta.ALBARAN, EN_NOVIEMBRE));
            pedidos.AddRange(new[] { c2, c17 });

            ResultadoFacturacionFinDeMes resultado = await Servicio("2341").Facturar("1", CORTE, null, null, "usuario");

            CollectionAssert.AreEqual(new[] { 100 }, facturados);
            Assert.AreEqual("0", resultado.Facturas.Single().Contacto, "a nombre del principal");
            CollectionAssert.AreEquivalent(new[] { "2", "17" }, c2.LinPedidoVtas.Select(l => l.Contacto).ToArray(), "las líneas conservan su contacto");
        }

        [TestMethod]
        public async Task Facturar_PorContacto_TodosLosDeUnContactoConAlbaranesPosteriores_SoloSeSaltaEseContacto()
        {
            pedidos.AddRange(new[]
            {
                Pedido(100, "2341", "0", Linea(1, Constantes.EstadosLineaVenta.ALBARAN, EN_NOVIEMBRE)),
                Pedido(200, "2341", "2", Linea(2, Constantes.EstadosLineaVenta.ALBARAN, EN_NOVIEMBRE), Linea(3, Constantes.EstadosLineaVenta.ALBARAN, EN_DICIEMBRE))
            });

            ResultadoFacturacionFinDeMes resultado = await Servicio().Facturar("1", CORTE, null, null, "usuario");

            CollectionAssert.AreEqual(new[] { 100 }, facturados);
            ClienteFinDeMesSaltado saltado = resultado.Saltados.Single();
            Assert.AreEqual("2", saltado.Contacto);
            StringAssert.Contains(saltado.Motivo, "contacto 2");
        }

        [TestMethod]
        public async Task Facturar_ClientesExcluidos_NoSeTocan_YSalenComoSaltados()
        {
            CabPedidoVta excluido = Pedido(100, "40183", "0", Linea(1, Constantes.EstadosLineaVenta.ALBARAN, EN_NOVIEMBRE));
            pedidos.AddRange(new[] { excluido, Pedido(200, "2341", "0", Linea(2, Constantes.EstadosLineaVenta.ALBARAN, EN_NOVIEMBRE)) });

            ResultadoFacturacionFinDeMes resultado = await Servicio().Facturar(Opciones(excluidos: "40183"), "usuario");

            CollectionAssert.AreEqual(new[] { 200 }, facturados);
            ClienteFinDeMesSaltado saltado = resultado.Saltados.Single();
            Assert.AreEqual("40183", saltado.Cliente);
            Assert.AreEqual("Excluido al lanzar el fin de mes", saltado.Motivo);
            Assert.IsFalse(excluido.Agrupada);
            Assert.IsFalse(modificaciones.Any(m => m.Anterior.Contains("40183")));
        }

        [TestMethod]
        public async Task Facturar_SinTablaDePreferencias_PorContactoYConAviso()
        {
            IRepositorioClientesFinDeMes sinTabla = A.Fake<IRepositorioClientesFinDeMes>();
            A.CallTo(() => sinTabla.TablaExiste()).Returns(false);
            A.CallTo(() => sinTabla.ClientesQueJuntanContactos(A<string>._)).Returns(new HashSet<string>());
            pedidos.AddRange(new[]
            {
                Pedido(100, "2341", "0", Linea(1, Constantes.EstadosLineaVenta.ALBARAN, EN_NOVIEMBRE)),
                Pedido(200, "2341", "2", Linea(2, Constantes.EstadosLineaVenta.ALBARAN, EN_NOVIEMBRE))
            });
            var servicio = new ServicioFacturarFinDeMes(db, new EstrategiaAgrupacionFinDeMes(db, sinTabla),
                new MotorAgrupacionPedidos(db, A.Fake<IPersistenciaMovimientoLineas>()), servicioFacturas)
            { ClienteExigeSuPedido = (e, c) => false, LectorPlazoLegal = A.Fake<ILectorPlazoLegalFinDeMes>(), Retenciones = RetencionesFinDeMesTests.Ninguna() };

            ResultadoFacturacionFinDeMes resultado = await servicio.Facturar("1", CORTE, null, null, "usuario");

            Assert.AreEqual(2, resultado.Facturas.Count);
            StringAssert.Contains(resultado.Avisos.Single(), "ClientesFinDeMes");
        }

        // ----- Vista previa -----

        [TestMethod]
        public void Previa_NoEscribeNada_NiCambiaElContactoDelDestino()
        {
            // El 50000 junta: el destino (contacto 3) llevaría el contacto principal 0 en la factura.
            CabPedidoVta c3 = Pedido(100, "50000", "3", Linea(1, Constantes.EstadosLineaVenta.ALBARAN, EN_NOVIEMBRE));
            CabPedidoVta otro3 = Pedido(200, "50000", "3", Linea(2, Constantes.EstadosLineaVenta.ALBARAN, EN_NOVIEMBRE));
            pedidos.AddRange(new[] { c3, otro3 });

            PreviaFinDeMes previa = Servicio("50000").Previa(Opciones());

            GrupoPreviaFinDeMes grupo = previa.Grupos.Single();
            Assert.AreEqual("0", grupo.Contacto, "la factura saldría a nombre del principal");
            Assert.AreEqual("Principal 50000", grupo.Direccion);
            StringAssert.Contains(grupo.Aviso, "ficha principal");
            Assert.AreEqual("3", c3.Contacto, "la previa no cambia el contacto del pedido");
            Assert.AreEqual(1, c3.LinPedidoVtas.Count, "no se mueve ninguna línea");
            Assert.IsFalse(c3.Agrupada);
            Assert.AreEqual(0, facturados.Count);
            Assert.AreEqual(0, modificaciones.Count);
            A.CallTo(() => db.SaveChanges()).MustNotHaveHappened();
        }

        [TestMethod]
        public void Previa_Cliente2341_DetallePorContacto()
        {
            CabPedidoVta c2a = Pedido(200, "2341", "2", LineaConImporte(2, Constantes.EstadosLineaVenta.ALBARAN, EN_NOVIEMBRE, 10m, 12.1m, 5001));
            c2a.Forma_Pago = "RCB";
            c2a.PlazosPago = "30D";
            CabPedidoVta c2b = Pedido(250, "2341", "2",
                LineaConImporte(3, Constantes.EstadosLineaVenta.ALBARAN, EN_NOVIEMBRE, 20m, 24.2m, 5002),
                LineaConImporte(6, Constantes.EstadosLineaVenta.PENDIENTE, null, 99m, 99m, null));
            CabPedidoVta c17 = Pedido(300, "2341", "17", LineaConImporte(4, Constantes.EstadosLineaVenta.ALBARAN, EN_NOVIEMBRE, 5m, 6.05m, 5003));
            CabPedidoVta conPO = Pedido(400, "2341", "0", Linea(5, Constantes.EstadosLineaVenta.ALBARAN, EN_NOVIEMBRE));
            conPO.SuPedido = "PO777";
            pedidos.AddRange(new[] { c2a, c2b, c17, conPO });

            PreviaFinDeMes previa = Servicio().Previa(Opciones());

            Assert.AreEqual(2, previa.Grupos.Count);
            GrupoPreviaFinDeMes g2 = previa.Grupos.Single(g => g.Contacto == "2");
            Assert.AreEqual(200, g2.PedidoDestino);
            Assert.IsFalse(g2.JuntarContactos);
            CollectionAssert.AreEqual(new[] { "2" }, g2.ContactosIncluidos.ToArray());
            Assert.AreEqual(30m, g2.BaseImponible, "la línea pendiente no entra");
            Assert.AreEqual(36.3m, g2.Total);
            Assert.AreEqual("G21", g2.IVA);
            Assert.AreEqual("RCB", g2.FormaPago);
            Assert.AreEqual("30D", g2.PlazosPago);
            Assert.AreEqual("Calle Norte 2", g2.Direccion);
            Assert.AreEqual("Alcobendas", g2.Poblacion);
            CollectionAssert.AreEqual(new[] { 5002 }, g2.Pedidos.Single(p => p.Pedido == 250).Albaranes.ToArray());
            Assert.AreEqual("Calle Sur 17", previa.Grupos.Single(g => g.Contacto == "17").Direccion);
            Assert.AreEqual(35m, previa.BaseImponible);
            ClienteFinDeMesSaltado po = previa.Saltados.Single();
            CollectionAssert.AreEqual(new[] { 400 }, po.Pedidos.ToArray());
            StringAssert.Contains(po.Motivo, "PO777");
        }

        [TestMethod]
        public void Previa_ExcluidosYPOObligatorio_EnSaltados()
        {
            pedidos.AddRange(new[]
            {
                Pedido(100, "40183", "0", Linea(1, Constantes.EstadosLineaVenta.ALBARAN, EN_NOVIEMBRE)),
                Pedido(200, "2341", "0", Linea(2, Constantes.EstadosLineaVenta.ALBARAN, EN_NOVIEMBRE))
            });
            ServicioFacturarFinDeMes servicio = Servicio();
            servicio.ClienteExigeSuPedido = (e, c) => c == "2341";

            PreviaFinDeMes previa = servicio.Previa(Opciones(excluidos: "40183"));

            Assert.AreEqual(0, previa.Grupos.Count);
            Assert.AreEqual("Excluido al lanzar el fin de mes", previa.Saltados.Single(s => s.Cliente == "40183").Motivo);
            StringAssert.Contains(previa.Saltados.Single(s => s.Cliente == "2341").Motivo, "P.O.");
        }

        [TestMethod]
        public async Task Previa_IgualALaEjecucion_MismosGruposYDestinos()
        {
            pedidos.AddRange(new[]
            {
                Pedido(100, "2341", "0", Linea(1, Constantes.EstadosLineaVenta.ALBARAN, EN_NOVIEMBRE)),
                Pedido(200, "2341", "2", Linea(2, Constantes.EstadosLineaVenta.ALBARAN, EN_NOVIEMBRE)),
                Pedido(250, "2341", "2", Linea(3, Constantes.EstadosLineaVenta.ALBARAN, EN_NOVIEMBRE)),
                Pedido(300, "50000", "3", Linea(4, Constantes.EstadosLineaVenta.ALBARAN, EN_NOVIEMBRE)),
                Pedido(400, "50000", "0", Linea(5, Constantes.EstadosLineaVenta.ALBARAN, EN_NOVIEMBRE)),
                Pedido(500, "40183", "0", Linea(6, Constantes.EstadosLineaVenta.ALBARAN, EN_NOVIEMBRE))
            });
            ServicioFacturarFinDeMes servicio = Servicio("50000");

            PreviaFinDeMes previa = servicio.Previa(Opciones(excluidos: "40183"));
            ResultadoFacturacionFinDeMes resultado = await servicio.Facturar(Opciones(excluidos: "40183"), "usuario");

            CollectionAssert.AreEquivalent(previa.Grupos.Select(g => g.Clave + "→" + g.PedidoDestino + "/" + g.Contacto).ToArray(),
                resultado.Facturas.Select(f => f.Clave + "→" + f.PedidoDestino + "/" + f.Contacto).ToArray());
            CollectionAssert.AreEquivalent(previa.Saltados.Select(s => s.Clave + s.Motivo).ToArray(),
                resultado.Saltados.Select(s => s.Clave + s.Motivo).ToArray());
        }

        [TestMethod]
        public async Task Facturar_ConGruposConfirmados_SoloLosConfirmadosYSinCambios()
        {
            CabPedidoVta c0 = Pedido(100, "2341", "0", Linea(1, Constantes.EstadosLineaVenta.ALBARAN, EN_NOVIEMBRE));
            CabPedidoVta c2 = Pedido(200, "2341", "2", LineaConImporte(2, Constantes.EstadosLineaVenta.ALBARAN, EN_NOVIEMBRE, 10m, 12.1m, 1));
            CabPedidoVta c17 = Pedido(300, "2341", "17", Linea(3, Constantes.EstadosLineaVenta.ALBARAN, EN_NOVIEMBRE));
            pedidos.AddRange(new[] { c0, c2, c17 });
            ServicioFacturarFinDeMes servicio = Servicio();
            PreviaFinDeMes previa = servicio.Previa(Opciones());

            // Confirma el 0 y el 2 (no el 17) y, entre la previa y la ejecución, alguien cambia el importe de una línea del 2.
            List<GrupoConfirmadoFinDeMesDTO> confirmados = previa.Grupos
                .Where(g => g.Contacto != "17")
                .Select(g => new GrupoConfirmadoFinDeMesDTO { Clave = g.Clave, Huella = g.Huella })
                .ToList();
            confirmados.Add(new GrupoConfirmadoFinDeMesDTO { Clave = "1|9999|0|G21", Huella = "x" });
            c2.LinPedidoVtas.Single().Base_Imponible = 15m;
            OpcionesFinDeMes opciones = Opciones();
            opciones.GruposConfirmados = confirmados;

            ResultadoFacturacionFinDeMes resultado = await servicio.Facturar(opciones, "usuario");

            CollectionAssert.AreEqual(new[] { 100 }, facturados, "solo el confirmado y sin cambios");
            Assert.AreEqual(ServicioFacturarFinDeMes.MOTIVO_CAMBIADO, resultado.Saltados.Single(s => s.Contacto == "2").Motivo);
            Assert.AreEqual(ServicioFacturarFinDeMes.MOTIVO_NO_CONFIRMADO, resultado.Saltados.Single(s => s.Contacto == "17").Motivo);
            StringAssert.Contains(resultado.Avisos.Single(), "1|9999|0|G21");
            Assert.IsFalse(c2.Agrupada);
        }

        [TestMethod]
        public async Task Facturar_ConfirmadoDeUnClienteQueJunta_SinFacturar_NoLeCambiaElContacto()
        {
            CabPedidoVta c3 = Pedido(100, "50000", "3", Linea(1, Constantes.EstadosLineaVenta.ALBARAN, EN_NOVIEMBRE));
            pedidos.Add(c3);
            OpcionesFinDeMes opciones = Opciones();
            opciones.GruposConfirmados = new List<GrupoConfirmadoFinDeMesDTO> { new GrupoConfirmadoFinDeMesDTO { Clave = "1|50000|*|G21", Huella = "otra" } };

            ResultadoFacturacionFinDeMes resultado = await Servicio("50000").Facturar(opciones, "usuario");

            Assert.AreEqual(0, facturados.Count);
            Assert.AreEqual(ServicioFacturarFinDeMes.MOTIVO_CAMBIADO, resultado.Saltados.Single().Motivo);
            Assert.AreEqual("3", c3.Contacto, "se deshace el contacto principal que le puso ElegirDestino");
        }

        [TestMethod]
        public void Huella_CambiaSiCambiaUnaLineaOElDestino()
        {
            CabPedidoVta pedido = Pedido(100, "2341", "2", LineaConImporte(1, Constantes.EstadosLineaVenta.ALBARAN, EN_NOVIEMBRE, 10m, 12.1m, 1));
            var grupo = new GrupoPedidosFinDeMes { Empresa = "1", Cliente = "2341", IVA = "G21", Contacto = "2", Pedidos = new List<CabPedidoVta> { pedido } };

            string antes = ServicioFacturarFinDeMes.CalcularHuella(grupo, pedido, CORTE);
            string igual = ServicioFacturarFinDeMes.CalcularHuella(grupo, pedido, CORTE);
            pedido.LinPedidoVtas.Add(Linea(2, Constantes.EstadosLineaVenta.ALBARAN, EN_NOVIEMBRE));
            string conOtraLinea = ServicioFacturarFinDeMes.CalcularHuella(grupo, pedido, CORTE);

            Assert.AreEqual(antes, igual);
            Assert.AreNotEqual(antes, conOtraLinea);
        }

        // ----- Carlos 01/12/26: «Al completar» sin completar y fecha de cada albarán -----

        [TestMethod]
        public void ReglaSinCompletar_SoloAlCompletarConPendientesOEnCurso()
        {
            CabPedidoVta alCompletar = Pedido(100, "2341", "0",
                Linea(1, Constantes.EstadosLineaVenta.ALBARAN, EN_NOVIEMBRE),
                Linea(2, Constantes.EstadosLineaVenta.PENDIENTE, null),
                Linea(3, Constantes.EstadosLineaVenta.EN_CURSO, null),
                Linea(4, Constantes.EstadosLineaVenta.PRESUPUESTO, null));
            alCompletar.MantenerJunto = true;
            CabPedidoVta alCompletarServido = Pedido(200, "2341", "0", Linea(5, Constantes.EstadosLineaVenta.ALBARAN, EN_NOVIEMBRE));
            alCompletarServido.MantenerJunto = true;
            CabPedidoVta porEntregas = Pedido(300, "2341", "0", Linea(6, Constantes.EstadosLineaVenta.PENDIENTE, null));

            List<PedidoSinCompletarFinDeMes> sinCompletar = ReglaSinCompletarFinDeMes.PedidosSinCompletar(new[] { porEntregas, alCompletarServido, alCompletar, null });

            Assert.AreEqual(1, sinCompletar.Count);
            Assert.AreEqual(100, sinCompletar[0].Pedido);
            Assert.AreEqual(2, sinCompletar[0].LineasPendientes, "pendiente y en curso; el presupuesto no cuenta");
        }

        [TestMethod]
        public void Previa_AlCompletarConParteServida_MarcaElGrupoYLoResume()
        {
            CabPedidoVta destino = Pedido(100, "2341", "0", LineaConImporte(1, Constantes.EstadosLineaVenta.ALBARAN, EN_NOVIEMBRE, 10m, 12.1m, 7001));
            CabPedidoVta alCompletar = Pedido(200, "2341", "0",
                LineaConImporte(2, Constantes.EstadosLineaVenta.ALBARAN, new DateTime(2026, 11, 3), 5m, 6.05m, 7002),
                LineaConImporte(3, Constantes.EstadosLineaVenta.ALBARAN, new DateTime(2026, 11, 2), 5m, 6.05m, 7002),
                LineaConImporte(4, Constantes.EstadosLineaVenta.PENDIENTE, null, 9m, 9m, null));
            alCompletar.MantenerJunto = true;
            CabPedidoVta otroContacto = Pedido(300, "2341", "2", Linea(5, Constantes.EstadosLineaVenta.ALBARAN, EN_NOVIEMBRE));
            pedidos.AddRange(new[] { destino, alCompletar, otroContacto });

            PreviaFinDeMes previa = Servicio().Previa(Opciones());

            GrupoPreviaFinDeMes g0 = previa.Grupos.Single(g => g.Contacto == "0");
            Assert.IsTrue(g0.SinCompletar);
            Assert.AreEqual(200, g0.PedidosSinCompletar.Single().Pedido);
            Assert.AreEqual(1, g0.PedidosSinCompletar.Single().LineasPendientes);
            Assert.IsFalse(previa.Grupos.Single(g => g.Contacto == "2").SinCompletar);
            Assert.AreEqual(0, previa.Grupos.Single(g => g.Contacto == "2").PedidosSinCompletar.Count);
            Assert.AreEqual(1, previa.GruposSinCompletar.Cantidad);
            CollectionAssert.AreEqual(new[] { g0.Clave }, previa.GruposSinCompletar.Claves.ToArray());

            PedidoPreviaFinDeMes p200 = g0.Pedidos.Single(p => p.Pedido == 200);
            CollectionAssert.AreEqual(new[] { 7002 }, p200.Albaranes.ToArray(), "Albaranes sigue igual");
            Assert.AreEqual(7002, p200.AlbaranesDetalle.Single().Numero);
            Assert.AreEqual(new DateTime(2026, 11, 2), p200.AlbaranesDetalle.Single().Fecha, "la fecha más antigua de sus líneas");
        }

        [TestMethod]
        public async Task Facturar_SinConfirmar_AlCompletarConParteServida_SeFacturaComoAntes()
        {
            CabPedidoVta alCompletar = Pedido(100, "2341", "0",
                Linea(1, Constantes.EstadosLineaVenta.ALBARAN, EN_NOVIEMBRE),
                Linea(2, Constantes.EstadosLineaVenta.PENDIENTE, null));
            alCompletar.MantenerJunto = true;
            pedidos.Add(alCompletar);

            ResultadoFacturacionFinDeMes resultado = await Servicio().Facturar(Opciones(), "usuario");

            CollectionAssert.AreEqual(new[] { 100 }, facturados, "Nesto 1.10.70.0: sin GruposConfirmados, se factura lo servido como hasta ahora");
            Assert.AreEqual(0, resultado.Saltados.Count);
        }

        [TestMethod]
        public void ClavesDeGrupo_NoChocanEntreEmpresas()
        {
            var en1 = new GrupoPedidosFinDeMes { Empresa = "1", Cliente = "2341", Contacto = "0", IVA = "G21" };
            var en3 = new GrupoPedidosFinDeMes { Empresa = "3", Cliente = "2341", Contacto = "0", IVA = "G21" };

            Assert.AreNotEqual(en1.Clave, en3.Clave, "la clave empieza por la empresa: la 1 y la 3 se pueden lanzar seguidas");
        }

        // ----- helpers -----

        private ServicioFacturarFinDeMes Servicio(params string[] clientesQueJuntan)
        {
            return new ServicioFacturarFinDeMes(db, new EstrategiaAgrupacionFinDeMes(db, Preferencias(clientesQueJuntan)),
                new MotorAgrupacionPedidos(db, A.Fake<IPersistenciaMovimientoLineas>()), servicioFacturas)
            {
                ClienteExigeSuPedido = (e, c) => false,
                // Carlos 01/12/26: sin plazos de pago leídos (el plazo legal no es calculable y no bloquea); se prueba en FinDeMesPlazoLegalTests.
                LectorPlazoLegal = A.Fake<ILectorPlazoLegalFinDeMes>(),
                Retenciones = RetencionesFinDeMesTests.Ninguna()
            };
        }

        private static OpcionesFinDeMes Opciones(params string[] excluidos)
        {
            return new OpcionesFinDeMes { Empresa = "1", FechaCorte = CORTE, ClientesExcluidos = excluidos.ToList() };
        }

        private static OpcionesFinDeMes Opciones(string excluidos)
        {
            return Opciones(new[] { excluidos });
        }

        private static LinPedidoVta LineaConImporte(int orden, int estado, DateTime? fechaAlbaran, decimal baseImponible, decimal total, int? albaran)
        {
            LinPedidoVta linea = Linea(orden, estado, fechaAlbaran);
            linea.Base_Imponible = baseImponible;
            linea.Total = total;
            linea.Nº_Albarán = albaran;
            return linea;
        }
    }
}
