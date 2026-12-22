using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Infraestructure.Exceptions;
using NestoAPI.Infraestructure.Facturas;
using NestoAPI.Infraestructure.Facturas.Agrupacion;
using NestoAPI.Models;
using static NestoAPI.Tests.Infrastructure.Facturas.Agrupacion.EstrategiaAgrupacionFinDeMesTests;

namespace NestoAPI.Tests.Infrastructure.Facturas.Agrupacion
{
    /// <summary>
    /// Carlos 01/12/26 (Facturación): cambiar la forma y los plazos de pago de un grupo del fin de mes desde la vista previa
    /// (PUT api/FacturacionRutas/FinDeMes/Grupos/Plazos). Estrategia y motor reales contra DbSets falsos.
    /// </summary>
    [TestClass]
    public class FinDeMesCambioPlazosTests
    {
        private static readonly DateTime CORTE = new DateTime(2026, 11, 30);
        private static readonly DateTime HOY = new DateTime(2026, 12, 1);
        private static readonly DateTime ALBARAN = new DateTime(2026, 11, 3);

        private NVEntities db;
        private List<Modificacion> modificaciones;
        private List<CabPedidoVta> pedidos;
        private List<Cliente> clientes;
        private List<EfectoPedidoVenta> efectos;
        private ILectorPlazoLegalFinDeMes lector;

        [TestInitialize]
        public void Setup()
        {
            db = A.Fake<NVEntities>();
            modificaciones = new List<Modificacion>();
            pedidos = new List<CabPedidoVta>();
            efectos = new List<EfectoPedidoVenta>();
            clientes = new List<Cliente>
            {
                new Cliente { Empresa = "1", Nº_Cliente = "2341", Contacto = "0  ", ClientePrincipal = true, CIF_NIF = "B12345678", Nombre = "Centro", IVA = "G21", CCC = "1   " },
                new Cliente { Empresa = "1", Nº_Cliente = "2341", Contacto = "2  ", ClientePrincipal = false, IVA = "G21", CCC = null }
            };
            ConfigurarDbSet(s => A.CallTo(() => db.PedidosEspeciales).Returns(s), new List<PedidosEspeciale>());
            ConfigurarDbSet(s => A.CallTo(() => db.Ubicaciones).Returns(s), new List<Ubicacion>());
            ConfigurarDbSet(s => A.CallTo(() => db.Modificaciones).Returns(s), modificaciones);
            ConfigurarDbSet(s => A.CallTo(() => db.CabPedidoVtas).Returns(s), pedidos);
            ConfigurarDbSet(s => A.CallTo(() => db.Clientes).Returns(s), clientes);
            ConfigurarDbSet(s => A.CallTo(() => db.EfectosPedidosVentas).Returns(s), efectos);
            ConfigurarDbSet(s => A.CallTo(() => db.FormasPago).Returns(s), new List<FormaPago>
            {
                new FormaPago { Empresa = "1", Número = "RCB", CCCObligatorio = true },
                new FormaPago { Empresa = "1", Número = "TRN", CCCObligatorio = false }
            });
            ConfigurarDbSet(s => A.CallTo(() => db.PlazosPago).Returns(s), new List<PlazoPago>
            {
                new PlazoPago { Empresa = "1", Número = "30D", Nº_Plazos = 1, DíasPrimerPlazo = 30 },
                new PlazoPago { Empresa = "1", Número = "90D", Nº_Plazos = 1, DíasPrimerPlazo = 90 }
            });
            lector = A.Fake<ILectorPlazoLegalFinDeMes>();
            A.CallTo(() => lector.Leer(A<string>._, A<ICollection<string>>._, A<ICollection<int>>._)).ReturnsLazily(() => new DatosPlazoLegalFinDeMes
            {
                Plazos = new Dictionary<string, DatosPlazosPago>(StringComparer.OrdinalIgnoreCase)
                {
                    { "30D", new DatosPlazosPago { Numero = "30D", NumeroPlazos = 1, DiasPrimerPlazo = 30 } },
                    { "90D", new DatosPlazosPago { Numero = "90D", NumeroPlazos = 1, DiasPrimerPlazo = 90 } }
                }
            });
        }

        // ----- Regla pura -----

        [TestMethod]
        public void Regla_ClienteDeLaClave()
        {
            Assert.AreEqual("2341", ReglaCambioPlazosFinDeMes.ClienteDeLaClave("1|2341|*|G21"));
            Assert.IsNull(ReglaCambioPlazosFinDeMes.ClienteDeLaClave("1|2341"));
            Assert.IsNull(ReglaCambioPlazosFinDeMes.ClienteDeLaClave(null));
        }

        [TestMethod]
        public void Regla_CccResultante_ComoElPut()
        {
            Assert.IsNull(ReglaCambioPlazosFinDeMes.CccResultante(false, "1", "2"), "si la forma no la exige, ninguna");
            Assert.AreEqual("1", ReglaCambioPlazosFinDeMes.CccResultante(true, "1", "2"), "la del pedido");
            Assert.AreEqual("2", ReglaCambioPlazosFinDeMes.CccResultante(true, " ", "2"), "si no, la de la ficha");
            Assert.IsNull(ReglaCambioPlazosFinDeMes.CccResultante(true, null, ""));
        }

        [TestMethod]
        public void Regla_PrimerVencimiento_ComoAlCrear_SalvoFijado()
        {
            var plazos = new DatosPlazosPago { NumeroPlazos = 1, DiasPrimerPlazo = 30, MesesPrimerPlazo = 1 };
            DateTime? actual = new DateTime(2026, 12, 5);

            Assert.AreEqual(new DateTime(2027, 1, 10), ReglaCambioPlazosFinDeMes.PrimerVencimiento(new DateTime(2026, 11, 3), plazos, new[] { 10, 25 }, false, actual));
            Assert.AreEqual(new DateTime(2026, 12, 5), ReglaCambioPlazosFinDeMes.PrimerVencimiento(new DateTime(2026, 11, 3), plazos, null, true, actual), "fijado: no se toca");
            Assert.AreEqual(actual, ReglaCambioPlazosFinDeMes.PrimerVencimiento(null, plazos, null, false, actual));
        }

        // ----- Servicio -----

        [TestMethod]
        public void Cambiar_AplicaATodosLosPedidosDelGrupo_ConCccDeLaFichaYRastro()
        {
            CabPedidoVta a = PedidoDe(100, "0", "TRN", "30D", ccc: null);
            CabPedidoVta b = PedidoDe(200, "0", "TRN", "30D", ccc: "9");
            pedidos.AddRange(new[] { a, b });
            ServicioFacturarFinDeMes servicio = Servicio();
            GrupoPreviaFinDeMes antes = servicio.Previa(Opciones()).Grupos.Single();

            CambioPlazosGrupoFinDeMes cambio = servicio.CambiarPlazosGrupo(Cambio(antes, "RCB", "90D"), "NUEVAVISION\\Alfredo");

            Assert.IsFalse(cambio.Ensayo);
            Assert.AreEqual("RCB", a.Forma_Pago);
            Assert.AreEqual("90D", a.PlazosPago);
            Assert.AreEqual("1   ", a.CCC, "sin CCC en el pedido: la de la ficha, como el PUT");
            Assert.AreEqual("9", b.CCC, "la del pedido se respeta");
            Assert.AreEqual("90D", b.PlazosPago, "también el que no es destino");
            Assert.AreEqual("NUEVAVISION\\Alfredo", b.Usuario);
            Assert.AreEqual(ALBARAN.AddDays(90), a.Primer_Vencimiento, "fecha del pedido + 90 días (sin días de pago)");
            Assert.AreEqual("90D", cambio.Grupo.PlazosPago);
            Assert.AreNotEqual(antes.Huella, cambio.Grupo.Huella, "la huella lleva los plazos");
            Assert.IsTrue(cambio.Grupo.PlazoLegal.Supera, "a 90 días de la factura pasa de los 60 desde la entrega");
            Assert.AreEqual(2, cambio.Pedidos.Count);
            Assert.AreEqual("30D", cambio.Pedidos.Single(p => p.Pedido == 100).PlazosPagoAnterior);
            Assert.IsTrue(cambio.Pedidos.Single(p => p.Pedido == 100).CccCambiada);
            Modificacion rastro = modificaciones.Single();
            StringAssert.Contains(rastro.Anterior, "30D");
            StringAssert.Contains(rastro.Nuevo, "90D");
            Assert.AreEqual("NUEVAVISION\\Alfredo", rastro.Usuario);
            A.CallTo(() => db.SaveChanges()).MustHaveHappenedOnceExactly();

            // La previa siguiente da la misma huella que devolvió el cambio.
            Assert.AreEqual(cambio.Grupo.Huella, servicio.Previa(Opciones()).Grupos.Single().Huella);
        }

        [TestMethod]
        public void Cambiar_Ensayo_NoEscribeYDiceElPlazoLegal()
        {
            CabPedidoVta a = PedidoDe(100, "0", "TRN", "90D", ccc: null);
            pedidos.Add(a);
            ServicioFacturarFinDeMes servicio = Servicio();
            GrupoPreviaFinDeMes antes = servicio.Previa(Opciones()).Grupos.Single();
            Assert.IsTrue(antes.PlazoLegal.Supera);
            OpcionesCambioPlazosFinDeMes opciones = Cambio(antes, null, "30D");
            opciones.Ensayo = true;

            CambioPlazosGrupoFinDeMes cambio = servicio.CambiarPlazosGrupo(opciones, "usuario");

            Assert.IsTrue(cambio.Ensayo);
            Assert.IsFalse(cambio.Grupo.PlazoLegal.Supera, "con 30 días deja de superar");
            Assert.AreEqual("30D", cambio.Grupo.PlazosPago);
            Assert.AreEqual("90D", a.PlazosPago, "el pedido se queda como estaba");
            Assert.AreEqual("TRN", a.Forma_Pago);
            Assert.AreEqual(0, modificaciones.Count);
            A.CallTo(() => db.SaveChanges()).MustNotHaveHappened();
            Assert.AreEqual(antes.Huella, servicio.Previa(Opciones()).Grupos.Single().Huella);
        }

        [TestMethod]
        public void Cambiar_HuellaDistinta_409()
        {
            pedidos.Add(PedidoDe(100, "0", "TRN", "30D", ccc: null));
            ServicioFacturarFinDeMes servicio = Servicio();
            OpcionesCambioPlazosFinDeMes opciones = Cambio(servicio.Previa(Opciones()).Grupos.Single(), null, "90D");
            opciones.Huella = "otra";

            NestoBusinessException ex = Assert.ThrowsException<NestoBusinessException>(() => servicio.CambiarPlazosGrupo(opciones, "usuario"));

            Assert.AreEqual(HttpStatusCode.Conflict, ex.StatusCode);
            StringAssert.Contains(ex.Message, "actualice la vista previa");
            Assert.AreEqual("30D", pedidos.Single().PlazosPago);
        }

        [TestMethod]
        public void Cambiar_GrupoQueYaNoEsta_409()
        {
            ServicioFacturarFinDeMes servicio = Servicio();

            NestoBusinessException ex = Assert.ThrowsException<NestoBusinessException>(() => servicio.CambiarPlazosGrupo(
                new OpcionesCambioPlazosFinDeMes { Empresa = "1", FechaCorte = CORTE, Clave = "1|2341|0|G21", Huella = "x", PlazosPago = "30D" }, "usuario"));

            Assert.AreEqual(HttpStatusCode.Conflict, ex.StatusCode);
        }

        [TestMethod]
        public void Cambiar_FormaQueExigeCccYNiPedidoNiFichaLaTienen_400DiciendoCual()
        {
            pedidos.Add(PedidoDe(300, "2", "TRN", "30D", ccc: null));
            ServicioFacturarFinDeMes servicio = Servicio();
            OpcionesCambioPlazosFinDeMes opciones = Cambio(servicio.Previa(Opciones()).Grupos.Single(), "RCB", "30D");

            NestoBusinessException ex = Assert.ThrowsException<NestoBusinessException>(() => servicio.CambiarPlazosGrupo(opciones, "usuario"));

            Assert.AreEqual(HttpStatusCode.BadRequest, ex.StatusCode);
            StringAssert.Contains(ex.Message, "RCB");
            StringAssert.Contains(ex.Message, "300");
            Assert.AreEqual("TRN", pedidos.Single().Forma_Pago);
            A.CallTo(() => db.SaveChanges()).MustNotHaveHappened();
        }

        [TestMethod]
        public void Cambiar_ConVencimientosAMano_400()
        {
            pedidos.Add(PedidoDe(100, "0", "TRN", "30D", ccc: null));
            efectos.Add(new EfectoPedidoVenta { Empresa = "1", Pedido = 100, Importe = 10m, FechaVencimiento = new DateTime(2027, 1, 1) });
            ServicioFacturarFinDeMes servicio = Servicio();
            OpcionesCambioPlazosFinDeMes opciones = Cambio(servicio.Previa(Opciones()).Grupos.Single(), null, "90D");

            NestoBusinessException ex = Assert.ThrowsException<NestoBusinessException>(() => servicio.CambiarPlazosGrupo(opciones, "usuario"));

            StringAssert.Contains(ex.Message, "a mano");
        }

        [TestMethod]
        public void Cambiar_PlazosQueNoExisten_400()
        {
            pedidos.Add(PedidoDe(100, "0", "TRN", "30D", ccc: null));
            ServicioFacturarFinDeMes servicio = Servicio();
            OpcionesCambioPlazosFinDeMes opciones = Cambio(servicio.Previa(Opciones()).Grupos.Single(), null, "999D");

            NestoBusinessException ex = Assert.ThrowsException<NestoBusinessException>(() => servicio.CambiarPlazosGrupo(opciones, "usuario"));

            StringAssert.Contains(ex.Message, "999D");
        }

        // ----- helpers -----

        private ServicioFacturarFinDeMes Servicio()
        {
            return new ServicioFacturarFinDeMes(db, new EstrategiaAgrupacionFinDeMes(db, Preferencias()),
                new MotorAgrupacionPedidos(db, A.Fake<IPersistenciaMovimientoLineas>()), A.Fake<IServicioFacturas>())
            {
                ClienteExigeSuPedido = (e, c) => false,
                LectorPlazoLegal = lector,
                Retenciones = RetencionesFinDeMesTests.Ninguna(),
                Hoy = () => HOY,
                ContactosConPlazosEnFicha = (e, c, pl) => fichaConPlazos.Where(f => f.Item1 == pl).Select(f => f.Item2).ToList(),
                LeerModosGuardados = (e, ns) => ns.ToDictionary(n => n, n => modosEnBd.TryGetValue(n, out byte m) ? m
                    : Constantes.Pedidos.ModosFacturacion.Efectivo(pedidos.Single(p => p.Número == n).ModoFacturacion, pedidos.Single(p => p.Número == n).MantenerJunto))
            };
        }

        /// <summary>(plazos, contacto) que están en la ficha (CondPagoClientes) del cliente 2341.</summary>
        private readonly List<Tuple<string, string>> fichaConPlazos = new List<Tuple<string, string>>();
        /// <summary>El modo que «ha dejado el disparador» en la BD; si no está, el de memoria.</summary>
        private readonly Dictionary<int, byte> modosEnBd = new Dictionary<int, byte>();

        // ----- Encargo C de NestoAPI#926: el modo de facturación al cambiar los plazos del grupo -----

        [TestMethod]
        public void Issue926C_AlCompletarConPlazosDeLaFicha_NoSeConservaPeroSeDicePedidoAPedido()
        {
            CabPedidoVta a = PedidoDe(100, "0", "TRN", "30D", ccc: null);
            a.ModoFacturacion = Constantes.Pedidos.ModosFacturacion.AL_COMPLETAR;
            a.MantenerJunto = true;
            pedidos.Add(a);
            fichaConPlazos.Add(Tuple.Create("90D", "0"));
            modosEnBd[100] = Constantes.Pedidos.ModosFacturacion.POR_ENTREGAS; // lo que hace el disparador
            ServicioFacturarFinDeMes servicio = Servicio();
            GrupoPreviaFinDeMes antes = servicio.Previa(Opciones()).Grupos.Single();

            CambioPlazosGrupoFinDeMes cambio = servicio.CambiarPlazosGrupo(Cambio(antes, null, "90D"), "NUEVAVISION\\Alfredo");

            Assert.IsTrue(a.MantenerJunto, "no se reescribe el modo: conservarlo cambiaría qué se factura en la vista previa");
            Assert.IsTrue(cambio.Avisos.Any(x => x == "Pedido 100: La facturación del pedido ha pasado de «Al completar el pedido» a «Por entregas»: "
                + ServicioFacturarFinDeMes.MOTIVO_MODO_FIN_DE_MES + "."), string.Join(" | ", cambio.Avisos));
            Assert.IsFalse(cambio.Avisos.Any(x => x.Contains("como se pidió")), "es lo previsto: la red de seguridad no salta");
        }

        [TestMethod]
        public void Issue926C_Ensayo_DiceLoQuePasaria()
        {
            CabPedidoVta a = PedidoDe(100, "0", "TRN", "30D", ccc: null);
            a.ModoFacturacion = Constantes.Pedidos.ModosFacturacion.AL_COMPLETAR;
            a.MantenerJunto = true;
            pedidos.Add(a);
            fichaConPlazos.Add(Tuple.Create("90D", "0"));
            ServicioFacturarFinDeMes servicio = Servicio();
            GrupoPreviaFinDeMes antes = servicio.Previa(Opciones()).Grupos.Single();
            OpcionesCambioPlazosFinDeMes opciones = Cambio(antes, null, "90D");
            opciones.Ensayo = true;

            CambioPlazosGrupoFinDeMes cambio = servicio.CambiarPlazosGrupo(opciones, "u");

            Assert.IsTrue(cambio.Avisos.Any(x => x.StartsWith("Pedido 100 (si lo cambia): La facturación del pedido ha pasado de «Al completar el pedido» a «Por entregas»")),
                string.Join(" | ", cambio.Avisos));
        }

        [TestMethod]
        public void Issue926C_PlazosQueNoSonDeLaFicha_NoCambiaElModoNiSeDiceNada()
        {
            CabPedidoVta a = PedidoDe(100, "0", "TRN", "30D", ccc: null);
            a.ModoFacturacion = Constantes.Pedidos.ModosFacturacion.AL_COMPLETAR;
            a.MantenerJunto = true;
            pedidos.Add(a);
            ServicioFacturarFinDeMes servicio = Servicio();
            GrupoPreviaFinDeMes antes = servicio.Previa(Opciones()).Grupos.Single();

            CambioPlazosGrupoFinDeMes cambio = servicio.CambiarPlazosGrupo(Cambio(antes, null, "90D"), "u");

            Assert.IsFalse(cambio.Avisos.Any(x => x.Contains("facturación del pedido")), string.Join(" | ", cambio.Avisos));
        }

        [TestMethod]
        public void Issue926C_SiLaBdNoQuedaComoSePrevio_LaRedDeSeguridadAvisa()
        {
            CabPedidoVta a = PedidoDe(100, "0", "TRN", "30D", ccc: null);
            a.ModoFacturacion = Constantes.Pedidos.ModosFacturacion.AL_COMPLETAR;
            a.MantenerJunto = true;
            pedidos.Add(a);
            modosEnBd[100] = Constantes.Pedidos.ModosFacturacion.POR_ENTREGAS; // previsto «al completar» (no es de la ficha)
            ServicioFacturarFinDeMes servicio = Servicio();
            GrupoPreviaFinDeMes antes = servicio.Previa(Opciones()).Grupos.Single();

            CambioPlazosGrupoFinDeMes cambio = servicio.CambiarPlazosGrupo(Cambio(antes, null, "90D"), "u");

            Assert.IsTrue(cambio.Avisos.Any(x => x.StartsWith("Pedido 100: La facturación del pedido ha quedado en «Por entregas», no en «Al completar el pedido»")),
                string.Join(" | ", cambio.Avisos));
        }

        [TestMethod]
        public void Regla_ModoTrasDisparador_ComoElDisparador()
        {
            byte uno = Constantes.Pedidos.ModosFacturacion.POR_ENTREGAS, dos = Constantes.Pedidos.ModosFacturacion.AL_COMPLETAR, tres = Constantes.Pedidos.ModosFacturacion.TODO_AHORA_Y_LO_PENDIENTE_DESPUES;
            Assert.AreEqual(uno, NestoAPI.Infraestructure.PedidosVenta.ReglaPlazosModoFacturacion.ModoTrasDisparador(dos, true, true, true));
            Assert.AreEqual(dos, NestoAPI.Infraestructure.PedidosVenta.ReglaPlazosModoFacturacion.ModoTrasDisparador(dos, false, true, true), "sin cambiar los plazos no actúa");
            Assert.AreEqual(dos, NestoAPI.Infraestructure.PedidosVenta.ReglaPlazosModoFacturacion.ModoTrasDisparador(uno, true, false, false));
            Assert.AreEqual(uno, NestoAPI.Infraestructure.PedidosVenta.ReglaPlazosModoFacturacion.ModoTrasDisparador(uno, true, false, true), "FDM, contado o CR: exento");
            Assert.AreEqual(tres, NestoAPI.Infraestructure.PedidosVenta.ReglaPlazosModoFacturacion.ModoTrasDisparador(tres, true, true, false));
        }

        private static IRepositorioClientesFinDeMes Preferencias()
        {
            IRepositorioClientesFinDeMes preferencias = A.Fake<IRepositorioClientesFinDeMes>();
            A.CallTo(() => preferencias.ClientesQueJuntanContactos(A<string>._)).Returns(new HashSet<string>());
            A.CallTo(() => preferencias.TablaExiste()).Returns(true);
            return preferencias;
        }

        private static OpcionesFinDeMes Opciones() => new OpcionesFinDeMes { Empresa = "1", FechaCorte = CORTE };

        private static OpcionesCambioPlazosFinDeMes Cambio(GrupoPreviaFinDeMes grupo, string forma, string plazos)
            => new OpcionesCambioPlazosFinDeMes { Empresa = "1", FechaCorte = CORTE, Clave = grupo.Clave, Huella = grupo.Huella, FormaPago = forma, PlazosPago = plazos };

        private static CabPedidoVta PedidoDe(int numero, string contacto, string forma, string plazos, string ccc)
        {
            LinPedidoVta linea = Linea(numero, Constantes.EstadosLineaVenta.ALBARAN, ALBARAN);
            linea.Nº_Albarán = numero;
            linea.Base_Imponible = 100m;
            linea.Total = 121m;
            CabPedidoVta pedido = Pedido(numero, "2341", contacto, linea);
            pedido.Fecha = ALBARAN;
            pedido.Forma_Pago = forma;
            pedido.PlazosPago = plazos;
            pedido.CCC = ccc;
            return pedido;
        }
    }
}
