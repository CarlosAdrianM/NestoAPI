using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Infraestructure;
using NestoAPI.Infraestructure.Exceptions;
using NestoAPI.Infraestructure.Facturas;
using NestoAPI.Infraestructure.Facturas.Agrupacion;
using NestoAPI.Infraestructure.Facturas.RestoAlContado;
using NestoAPI.Models;
using NestoAPI.Models.Facturas;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Threading.Tasks;
using static NestoAPI.Tests.Infrastructure.Facturas.Agrupacion.EstrategiaAgrupacionFinDeMesTests;
using M = NestoAPI.Models.Constantes.Pedidos.ModosFacturacion;

namespace NestoAPI.Tests.Infrastructure.Facturas
{
    /// <summary>
    /// Carlos 15/12/26: «El resto al contado, pero avisando antes al usuario y que lo acepte explícitamente». Pedido «Por entregas» de 1.000 € a
    /// 3/30 (la ficha del 2858 los admite desde 301 €): se facturan 990 € y quedan 10 €, que con la aceptación guardada salen al contado.
    /// </summary>
    [TestClass]
    public class RestoAlContadoTests
    {
        private const string PLAZOS = "3/30";
        private const decimal MINIMO = 301m;

        private static AceptacionRestoAlContado Aceptacion(string plazos = PLAZOS, decimal minimo = MINIMO) => new AceptacionRestoAlContado
        {
            Empresa = "1",
            Pedido = 933300,
            PlazosPago = plazos,
            ImporteMinimo = minimo,
            Usuario = "NUEVAVISION\\Marta",
            Fecha = new DateTime(2026, 12, 15)
        };

        private static SituacionPedidoRestoAlContado Situacion(decimal seFactura, decimal pendiente, bool facturadoAntes, bool efectosAMano = false)
            => new SituacionPedidoRestoAlContado
            {
                TotalQueSeFactura = seFactura,
                TotalPendiente = pendiente,
                HayFacturadoAntes = facturadoAntes,
                HayEfectosAMano = efectosAMano
            };

        private static DecisionRestoAlContado Decidir(SituacionPedidoRestoAlContado situacion, AceptacionRestoAlContado aceptacion = null,
            string plazos = PLAZOS, byte modo = M.POR_ENTREGAS, bool fijarVto = false, string formaPago = "RCB", string empresa = "1")
            => ReglaRestoAlContado.DecidirAlFacturar(aceptacion ?? Aceptacion(), plazos, modo, situacion, fijarVto, formaPago, empresa);

        // ---------------------------------------------------------------- LA REGLA al facturar

        [TestMethod]
        public void Facturar_990Y10_ElRestoDe10VaAlContado()
        {
            DecisionRestoAlContado d = Decidir(Situacion(seFactura: 10m, pendiente: 0m, facturadoAntes: true));

            Assert.IsTrue(d.AlContado);
            Assert.AreEqual(10m, d.ImporteQueQuedaba);
            Assert.AreEqual(MINIMO, d.ImporteMinimo);
            Assert.AreEqual(PLAZOS, d.PlazosPedido);
            Assert.IsNull(d.AvisoNoSePuede);
        }

        [TestMethod]
        public void Facturar_LaPrimeraFacturaDe990_SigueConSusPlazos()
        {
            DecisionRestoAlContado d = Decidir(Situacion(seFactura: 990m, pendiente: 10m, facturadoAntes: false));

            Assert.IsFalse(d.AlContado);
        }

        [TestMethod]
        public void Facturar_RestoPorEncimaDelMinimo_SigueConSusPlazos()
        {
            // 1.000 € = 600 + 400: el resto de 400 € llega a los 301 €.
            DecisionRestoAlContado d = Decidir(Situacion(seFactura: 400m, pendiente: 0m, facturadoAntes: true));

            Assert.IsFalse(d.AlContado);
            StringAssert.Contains(d.Motivo, "llega al mínimo");
        }

        [TestMethod]
        public void Facturar_SinAceptacion_SigueConSusPlazos()
        {
            DecisionRestoAlContado d = ReglaRestoAlContado.DecidirAlFacturar(null, PLAZOS, M.POR_ENTREGAS,
                Situacion(10m, 0m, true), false, "RCB", "1");

            Assert.IsFalse(d.AlContado);
            Assert.IsNull(d.AvisoNoSePuede);
        }

        [TestMethod]
        public void Facturar_AceptadoParaOtrosPlazos_SigueConSusPlazos()
        {
            DecisionRestoAlContado d = Decidir(Situacion(10m, 0m, true), Aceptacion(plazos: "2/30"));

            Assert.IsFalse(d.AlContado);
        }

        [TestMethod]
        public void Facturar_PlazosIgualesSalvoEspaciosYMayusculas_VaAlContado()
        {
            DecisionRestoAlContado d = Decidir(Situacion(10m, 0m, true), Aceptacion(plazos: "3/30      "), plazos: " 3/30");

            Assert.IsTrue(d.AlContado);
        }

        [TestMethod]
        public void Facturar_RestoEnMedio_990Mas5Mas5_ElSegundoVaAlContado()
        {
            // Lo que le queda al pedido (5 € ahora y 5 € pendientes) no llega al mínimo: las tres lecturas de «el resto» coinciden.
            DecisionRestoAlContado d = Decidir(Situacion(seFactura: 5m, pendiente: 5m, facturadoAntes: true));

            Assert.IsTrue(d.AlContado);
            Assert.AreEqual(10m, d.ImporteQueQuedaba);
        }

        [TestMethod]
        public void Facturar_FacturaPequenaConMuchoPendiente_SigueConSusPlazos()
        {
            // 990 facturados, ahora 5 € y quedan 500 € pendientes: lo que le queda al pedido (505 €) llega al mínimo.
            DecisionRestoAlContado d = Decidir(Situacion(seFactura: 5m, pendiente: 500m, facturadoAntes: true));

            Assert.IsFalse(d.AlContado);
        }

        [TestMethod]
        public void Facturar_PedidoQueYaNoEstaPorEntregas_SigueConSusPlazos()
        {
            DecisionRestoAlContado d = Decidir(Situacion(10m, 0m, true), modo: M.TODO_AHORA_Y_LO_PENDIENTE_DESPUES);

            Assert.IsFalse(d.AlContado);
        }

        [TestMethod]
        public void Facturar_Abono_SigueConSusPlazos()
        {
            DecisionRestoAlContado d = Decidir(Situacion(-10m, 0m, true));

            Assert.IsFalse(d.AlContado);
        }

        [TestMethod]
        public void Facturar_ConVencimientosAMano_NoVaAlContadoYSeDice()
        {
            DecisionRestoAlContado d = Decidir(Situacion(10m, 0m, true, efectosAMano: true));

            Assert.IsFalse(d.AlContado);
            Assert.AreEqual("Lo que le quedaba por facturar al pedido (10,00 €) no llega a los 301,00 € que la ficha exige para los plazos 3/30, " +
                "pero se ha facturado con esos plazos porque tiene vencimientos puestos a mano.", d.AvisoNoSePuede);
        }

        [TestMethod]
        public void Facturar_ConPrimerVencimientoFijado_NoVaAlContadoYSeDice()
        {
            DecisionRestoAlContado d = Decidir(Situacion(10m, 0m, true), fijarVto: true);

            Assert.IsFalse(d.AlContado);
            StringAssert.Contains(d.AvisoNoSePuede, "tiene fijado el primer vencimiento");
        }

        [TestMethod]
        public void Facturar_EfectivoDeMilEurosOMas_NoVaAlContado_ElProcedimientoLoRechazaria()
        {
            DecisionRestoAlContado d = Decidir(Situacion(1500m, 0m, true), Aceptacion(minimo: 2000m), formaPago: "EFC");

            Assert.IsFalse(d.AlContado);
            StringAssert.Contains(d.AvisoNoSePuede, "1.000 €");
        }

        [TestMethod]
        public void Facturar_EfectivoDeMilEnLaEspejo_SiVaAlContado()
        {
            DecisionRestoAlContado d = Decidir(Situacion(1500m, 0m, true), Aceptacion(minimo: 2000m), formaPago: "EFC", empresa: "3");

            Assert.IsTrue(d.AlContado);
        }

        [TestMethod]
        public void TextoFactura_DiceQuienLoAceptoYQueElPedidoConservaSusPlazos()
        {
            DecisionRestoAlContado d = Decidir(Situacion(10m, 0m, true));

            Assert.AreEqual("Factura NV2600123: lo que le quedaba por facturar al pedido 933300 (10,00 €) no llega a los 301,00 € que la ficha exige " +
                "para los plazos 3/30: se ha facturado al contado, como aceptó Marta el 15/12/2026. El pedido conserva sus plazos.",
                ReglaRestoAlContado.TextoFactura("NV2600123 ", 933300, d));
        }

        // ---------------------------------------------------------------- LA REGLA al guardar

        private static CondicionRestoAlContado Condicion(int plazos = 3, decimal? minimo = MINIMO) => new CondicionRestoAlContado { NumeroPlazos = plazos, ImporteMinimo = minimo };

        [TestMethod]
        public void ImporteMinimo_ElMenorDeLasFilasDeEsosPlazos_NullSiNoEstan()
        {
            var ficha = new List<CondicionPlazosFicha>
            {
                new CondicionPlazosFicha { PlazosPago = "1/30      ", ImporteMinimo = 0m },
                new CondicionPlazosFicha { PlazosPago = "3/30      ", ImporteMinimo = 500m },
                new CondicionPlazosFicha { PlazosPago = "3/30", ImporteMinimo = 301m }
            };

            Assert.AreEqual(301m, ReglaRestoAlContado.ImporteMinimo(ficha, "3/30"));
            Assert.AreEqual(0m, ReglaRestoAlContado.ImporteMinimo(ficha, "1/30"));
            Assert.IsNull(ReglaRestoAlContado.ImporteMinimo(ficha, "2/30"));
            Assert.IsNull(ReglaRestoAlContado.ImporteMinimo(null, "3/30"));
        }

        [TestMethod]
        public void HayQuePreguntar_PasaAPorEntregasConPlazosPartidosDesdeUnImporte()
        {
            Assert.IsTrue(ReglaRestoAlContado.HayQuePreguntar(M.AL_COMPLETAR, PLAZOS, M.POR_ENTREGAS, PLAZOS, Condicion(), false));
            Assert.IsTrue(ReglaRestoAlContado.HayQuePreguntar(null, null, M.POR_ENTREGAS, PLAZOS, Condicion(), false), "al crear");
            Assert.IsTrue(ReglaRestoAlContado.HayQuePreguntar(M.POR_ENTREGAS, "1/30", M.POR_ENTREGAS, PLAZOS, Condicion(), false), "cambian los plazos");
        }

        [TestMethod]
        public void HayQuePreguntar_No_SiYaEstabaAsiOSiNoAplica()
        {
            Assert.IsFalse(ReglaRestoAlContado.HayQuePreguntar(M.POR_ENTREGAS, "3/30   ", M.POR_ENTREGAS, PLAZOS, Condicion(), false), "ya estaba así");
            Assert.IsFalse(ReglaRestoAlContado.HayQuePreguntar(null, null, M.AL_COMPLETAR, PLAZOS, Condicion(), false), "al completar");
            Assert.IsFalse(ReglaRestoAlContado.HayQuePreguntar(null, null, M.TODO_AHORA_Y_LO_PENDIENTE_DESPUES, PLAZOS, Condicion(), false), "todo ahora");
            Assert.IsFalse(ReglaRestoAlContado.HayQuePreguntar(null, null, M.POR_ENTREGAS, "1/30", Condicion(plazos: 1), false), "un plazo");
            Assert.IsFalse(ReglaRestoAlContado.HayQuePreguntar(null, null, M.POR_ENTREGAS, PLAZOS, Condicion(minimo: 0m), false), "desde 0 €");
            Assert.IsFalse(ReglaRestoAlContado.HayQuePreguntar(null, null, M.POR_ENTREGAS, PLAZOS, Condicion(minimo: null), false), "no está en la ficha");
            Assert.IsFalse(ReglaRestoAlContado.HayQuePreguntar(null, null, M.POR_ENTREGAS, PLAZOS, Condicion(), true), "nota de entrega");
        }

        [TestMethod]
        public void Error_409ConCodigoDetallesYLaPregunta()
        {
            NestoBusinessException ex = ReglaRestoAlContado.Error("1  ", 933300, "3/30      ", 301m);

            Assert.AreEqual(HttpStatusCode.Conflict, ex.StatusCode);
            Assert.AreEqual(ReglaRestoAlContado.CODIGO, ex.GetErrorCode());
            Assert.AreEqual("RESTO_AL_CONTADO_SIN_ACEPTAR", ReglaRestoAlContado.CODIGO);
            Assert.AreEqual("3/30", ex.Context.AdditionalData["plazosPago"]);
            Assert.AreEqual(301m, ex.Context.AdditionalData["importeMinimo"]);
            Assert.AreEqual(true, ex.Context.AdditionalData["puedeConfirmar"]);
            Assert.AreEqual("El pedido 933300 va «Por entregas» con los plazos 3/30, que la ficha del cliente solo admite a partir de 301,00 €. " +
                "Si, después de la primera factura, lo que le quede por facturar al pedido no llega a 301,00 €, ese resto se facturará al contado " +
                "(con la misma forma de pago) y no a 3/30. ¿Lo acepta?", ex.Message);
        }

        // ---------------------------------------------------------------- El servicio (repositorio falso)

        private IRepositorioRestoAlContado repositorio;

        [TestInitialize]
        public void Preparar()
        {
            repositorio = A.Fake<IRepositorioRestoAlContado>();
            A.CallTo(() => repositorio.InterruptorEncendido()).Returns(true);
            A.CallTo(() => repositorio.PuedeGuardarAceptaciones()).Returns(true);
            A.CallTo(() => repositorio.LeerCondicion(A<string>._, A<string>._, A<string>._, A<string>._)).Returns(Condicion());
            ServicioRestoAlContado.Registrador = e => { };
            pedidos = new List<CabPedidoVta>();
            db = A.Fake<NVEntities>();
            ConfigurarDbSet(s =>
            {
                A.CallTo(() => s.Include(A<string>._)).Returns(s);
                A.CallTo(() => db.CabPedidoVtas).Returns(s);
            }, pedidos);
        }

        [TestCleanup]
        public void Limpiar() => ServicioRestoAlContado.Registrador = e => ElmahHelper.Log(e);

        private ResultadoRestoAlContadoAlGuardar AlGuardar(bool? avisa, bool? acepta, byte? modoAntes = M.AL_COMPLETAR)
            => new ServicioRestoAlContado(repositorio).AlGuardar("1", 933300, "2858", "0", "0", modoAntes, PLAZOS, M.POR_ENTREGAS, PLAZOS, false,
                avisa, acepta, "NUEVAVISION\\Marta");

        [TestMethod]
        public void AlGuardar_ClienteQueSabePreguntar_409SinGuardarNada()
        {
            NestoBusinessException ex = Assert.ThrowsException<NestoBusinessException>(() => AlGuardar(avisa: true, acepta: null));

            Assert.AreEqual(ReglaRestoAlContado.CODIGO, ex.GetErrorCode());
            A.CallTo(() => repositorio.GuardarAceptacion(A<AceptacionRestoAlContado>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public void AlGuardar_Aceptado_DevuelveLaAceptacionConUsuarioPlazosYMinimo()
        {
            ResultadoRestoAlContadoAlGuardar r = AlGuardar(avisa: true, acepta: true);

            Assert.IsNull(r.Aviso);
            Assert.AreEqual("3/30", r.AGuardar.PlazosPago);
            Assert.AreEqual(301m, r.AGuardar.ImporteMinimo);
            Assert.AreEqual("NUEVAVISION\\Marta", r.AGuardar.Usuario);
        }

        [TestMethod]
        public void AlGuardar_ClienteQueNoSabePreguntar_GuardaComoHoyConElAviso()
        {
            ResultadoRestoAlContadoAlGuardar r = AlGuardar(avisa: null, acepta: null);

            Assert.IsNull(r.AGuardar, "sin aceptación: el resto se factura con sus plazos");
            Assert.AreEqual(ReglaRestoAlContado.TIPO_AVISO_SIN_ACEPTAR, r.Aviso.Tipo);
            Assert.AreEqual("El pedido va «Por entregas» con los plazos 3/30, que la ficha del cliente solo admite a partir de 301,00 €. Lo que le " +
                "quede al final por facturar, aunque no llegue a ese importe, se facturará también a 3/30: para facturarlo al contado hay que " +
                "aceptarlo desde una versión del programa que lo pregunte.", r.Aviso.Mensaje);
        }

        [TestMethod]
        public void AlGuardar_ApagadoOSinTabla_NadaYSinLeerLaFicha()
        {
            A.CallTo(() => repositorio.InterruptorEncendido()).Returns(false);
            Assert.IsNull(AlGuardar(avisa: true, acepta: null));

            A.CallTo(() => repositorio.InterruptorEncendido()).Returns(true);
            A.CallTo(() => repositorio.PuedeGuardarAceptaciones()).Returns(false);
            Assert.IsNull(AlGuardar(avisa: true, acepta: null));

            A.CallTo(() => repositorio.LeerCondicion(A<string>._, A<string>._, A<string>._, A<string>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public void AlGuardar_YaEstabaPorEntregasConEsosPlazos_NoPreguntaNiLee()
        {
            Assert.IsNull(AlGuardar(avisa: true, acepta: null, modoAntes: M.POR_ENTREGAS));
            A.CallTo(() => repositorio.InterruptorEncendido()).MustNotHaveHappened();
        }

        [TestMethod]
        public void AlGuardar_NoSePuedeLeerLaFicha_GuardaComoHoy()
        {
            A.CallTo(() => repositorio.LeerCondicion(A<string>._, A<string>._, A<string>._, A<string>._)).Throws(new InvalidOperationException("BD caída"));

            Assert.IsNull(AlGuardar(avisa: true, acepta: null));
        }

        [TestMethod]
        public void GuardarAceptacion_ConElNumeroDelPedido_YAvisoAceptado()
        {
            var servicio = new ServicioRestoAlContado(repositorio);
            ResultadoRestoAlContadoAlGuardar r = servicio.AlGuardar("1", null, "2858", "0", null, null, null, M.POR_ENTREGAS, PLAZOS, false, null, true, "NUEVAVISION\\Marta");

            AvisoPedidoDTO aviso = servicio.GuardarAceptacion(r, 933301);

            A.CallTo(() => repositorio.GuardarAceptacion(A<AceptacionRestoAlContado>.That.Matches(a => a.Pedido == 933301 && a.PlazosPago == "3/30"
                && a.ImporteMinimo == 301m && a.Usuario == "NUEVAVISION\\Marta"))).MustHaveHappenedOnceExactly();
            Assert.AreEqual(ReglaRestoAlContado.TIPO_AVISO_ACEPTADO, aviso.Tipo);
        }

        [TestMethod]
        public void GuardarAceptacion_FallaLaEscritura_AvisoYNoLanza()
        {
            A.CallTo(() => repositorio.GuardarAceptacion(A<AceptacionRestoAlContado>._)).Throws(new InvalidOperationException("sin permiso"));
            var servicio = new ServicioRestoAlContado(repositorio);

            AvisoPedidoDTO aviso = servicio.GuardarAceptacion(AlGuardar(null, true), 933300);

            Assert.AreEqual(ReglaRestoAlContado.TIPO_AVISO_NO_GUARDADO, aviso.Tipo);
        }

        [TestMethod]
        public void GuardarAceptacion_SinNadaQueGuardar_Null()
        {
            Assert.IsNull(new ServicioRestoAlContado(repositorio).GuardarAceptacion(null, 1));
            Assert.IsNull(new ServicioRestoAlContado(repositorio).GuardarAceptacion(new ResultadoRestoAlContadoAlGuardar(), 1));
        }

        // ---------------------------------------------------------------- Crear factura (el único sitio de prdCrearFacturaVta)

        private static readonly DateTime HOY = new DateTime(2026, 11, 30);
        private NVEntities db;
        private List<CabPedidoVta> pedidos;

        /// <summary>Pedido 933300 «Por entregas» a 3/30 con 990 € ya facturados y 10 € en albarán (del 03/11).</summary>
        private CabPedidoVta PedidoConResto(decimal enAlbaran = 10m)
        {
            var pedido = new CabPedidoVta
            {
                Empresa = "1",
                Número = 933300,
                Nº_Cliente = "2858",
                Contacto = "0",
                Vendedor = "NV",
                IVA = "G21",
                Periodo_Facturacion = Constantes.Pedidos.PERIODO_FACTURACION_NORMAL,
                PlazosPago = PLAZOS,
                Forma_Pago = "RCB",
                ModoFacturacion = M.POR_ENTREGAS,
                MantenerJunto = false,
                LinPedidoVtas = new List<LinPedidoVta>
                {
                    new LinPedidoVta { Empresa = "1", Número = 933300, Nº_Orden = 1, Estado = Constantes.EstadosLineaVenta.FACTURA, VtoBueno = true, Total = 990m },
                    new LinPedidoVta { Empresa = "1", Número = 933300, Nº_Orden = 2, Estado = Constantes.EstadosLineaVenta.ALBARAN, VtoBueno = true,
                        Nº_Albarán = 733000, Fecha_Albarán = new DateTime(2026, 11, 3), Base_Imponible = enAlbaran / 1.21m, Total = enAlbaran }
                }
            };
            pedidos.Add(pedido);
            return pedido;
        }

        private ServicioFacturas ServicioFacturas(List<string> pasos, bool falla = false, bool? aceptada = true, decimal enAlbaran = 10m)
        {
            A.CallTo(() => repositorio.LeerAceptacion(A<string>._, 933300)).Returns(aceptada == true ? Aceptacion() : null);
            A.CallTo(() => repositorio.LeerSituacion(A<string>._, 933300)).Returns(Situacion(enAlbaran, 0m, true));
            A.CallTo(() => repositorio.CambiarPlazosConservandoModo(A<string>._, A<int>._, A<string>._))
                .Invokes((string e, int p, string plazos) => pasos.Add("plazos " + plazos));
            ILectorPlazoLegalPedido lector = A.Fake<ILectorPlazoLegalPedido>();
            var datos = new DatosPlazoLegalFinDeMes();
            datos.Plazos.Add(PLAZOS, new DatosPlazosPago { Numero = PLAZOS, NumeroPlazos = 3, DiasPrimerPlazo = 30, DiasEntrePlazos = 30 });
            datos.Plazos.Add(Constantes.PlazosPago.CONTADO, new DatosPlazosPago { Numero = Constantes.PlazosPago.CONTADO, NumeroPlazos = 1 });
            A.CallTo(() => lector.Leer(A<string>._, A<string>._, A<string>._, A<int>._)).Returns(new DatosPlazoLegalPedido { Datos = datos });
            return new ServicioFacturas(db)
            {
                ServicioRestoAlContado = new ServicioRestoAlContado(repositorio),
                LectorPlazoLegal = lector,
                Hoy = () => HOY,
                ApuntarPlazoLegal = (fila, usuario) => { },
                ClienteExigeSuPedido = (e, c) => false,
                BloqueoAlCompletarEnBd = (e, p) => false,
                RecalculoPreventivoLineas = _ => Task.FromResult(false),
                ProcedimientoCrearFacturaVta = (e, p, u) =>
                {
                    pasos.Add("procedimiento");
                    return falla ? throw new InvalidOperationException("SP falso") : Task.FromResult("NV2600123");
                }
            };
        }

        /// <summary>
        /// Factura con los falsos: lo de después del procedimiento (Verifactu) necesita un contexto de verdad y puede fallar, como en
        /// PlazoLegalPedidoSueltoTests; lo que importa es el orden de los pasos alrededor del procedimiento. La respuesta, con AnotarRestoAlContado.
        /// </summary>
        private static async Task Facturar(ServicioFacturas servicio, OpcionesPlazoLegalFactura opciones = null)
        {
            try
            {
                _ = await servicio.CrearFactura("1", 933300, "NUEVAVISION\\Alfredo", "NUEVAVISION\\Alfredo", opciones);
            }
            catch (FacturacionException ex) when (ex.GetErrorCode() != ReglaPlazoLegalPago.CODIGO_SIN_ACEPTAR)
            {
            }
        }

        [TestMethod]
        public async Task CrearFactura_990Y10_PoneContadoSoloParaLaFacturaYDevuelveLosPlazos()
        {
            PedidoConResto();
            var pasos = new List<string>();

            await Facturar(ServicioFacturas(pasos));

            CollectionAssert.AreEqual(new[] { "plazos CONTADO", "procedimiento", "plazos 3/30" }, pasos);
        }

        [TestMethod]
        public async Task CrearFactura_RestoPorEncimaDelMinimo_NoTocaLosPlazos()
        {
            PedidoConResto(enAlbaran: 400m);
            var pasos = new List<string>();

            await Facturar(ServicioFacturas(pasos, enAlbaran: 400m));

            CollectionAssert.AreEqual(new[] { "procedimiento" }, pasos);
        }

        [TestMethod]
        public async Task CrearFactura_SinAceptacion_FacturaComoHoy()
        {
            PedidoConResto();
            var pasos = new List<string>();

            await Facturar(ServicioFacturas(pasos, aceptada: false));

            CollectionAssert.AreEqual(new[] { "procedimiento" }, pasos);
            A.CallTo(() => repositorio.LeerSituacion(A<string>._, A<int>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task CrearFactura_InterruptorApagado_NiLeeLaAceptacion()
        {
            PedidoConResto();
            A.CallTo(() => repositorio.InterruptorEncendido()).Returns(false);
            var pasos = new List<string>();

            await Facturar(ServicioFacturas(pasos));

            CollectionAssert.AreEqual(new[] { "procedimiento" }, pasos);
            A.CallTo(() => repositorio.LeerAceptacion(A<string>._, A<int>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task CrearFactura_FallaElProcedimiento_DevuelveIgualLosPlazosDelPedido()
        {
            PedidoConResto();
            var pasos = new List<string>();

            _ = await Assert.ThrowsExceptionAsync<FacturacionException>(() => ServicioFacturas(pasos, falla: true).CrearFactura("1", 933300, "NUEVAVISION\\Alfredo"));

            CollectionAssert.AreEqual(new[] { "plazos CONTADO", "procedimiento", "plazos 3/30" }, pasos);
        }

        [TestMethod]
        public async Task CrearFactura_NoSePuedenPonerLosPlazos_FacturaConLosSuyos()
        {
            PedidoConResto();
            var pasos = new List<string>();
            ServicioFacturas servicio = ServicioFacturas(pasos);
            A.CallTo(() => repositorio.CambiarPlazosConservandoModo(A<string>._, A<int>._, Constantes.PlazosPago.CONTADO)).Throws(new InvalidOperationException("bloqueo"));

            await Facturar(servicio);

            CollectionAssert.AreEqual(new[] { "procedimiento" }, pasos, "ni se intentan devolver unos plazos que no se cambiaron");
        }

        [TestMethod]
        public async Task CrearFactura_PlazoLegal_SeMiraConLosPlazosDeLaFactura()
        {
            // Con 3/30 el último vencimiento pasa de 60 días desde el albarán del 03/11 y PlazoLegalAceptado = false daría 409; al contado
            // vence hoy (27 días): se factura.
            PedidoConResto();
            var pasos = new List<string>();

            await Facturar(ServicioFacturas(pasos), OpcionesPlazoLegalFactura.De(OrigenesPlazoLegal.PEDIDO_SUELTO, false));

            CollectionAssert.AreEqual(new[] { "plazos CONTADO", "procedimiento", "plazos 3/30" }, pasos);
        }

        [TestMethod]
        public async Task CrearFactura_PlazoLegalSinRestoAlContado_SigueDando409()
        {
            // Control del anterior: sin aceptación, los 3/30 superan los 60 días.
            PedidoConResto();
            var pasos = new List<string>();

            FacturacionException ex = await Assert.ThrowsExceptionAsync<FacturacionException>(() => ServicioFacturas(pasos, aceptada: false)
                .CrearFactura("1", 933300, "NUEVAVISION\\Alfredo", "NUEVAVISION\\Alfredo", OpcionesPlazoLegalFactura.De(OrigenesPlazoLegal.PEDIDO_SUELTO, false)));

            Assert.AreEqual(ReglaPlazoLegalPago.CODIGO_SIN_ACEPTAR, ex.GetErrorCode());
            Assert.AreEqual(0, pasos.Count);
        }

        [TestMethod]
        public void AnotarRestoAlContado_AlContado_BloqueYAviso()
        {
            var r = new CrearFacturaResponseDTO { NumeroFactura = "NV2600123", NumeroPedido = 933300 };
            DecisionRestoAlContado d = Decidir(Situacion(10m, 0m, true));

            NestoAPI.Infraestructure.Facturas.ServicioFacturas.AnotarRestoAlContado(r, d, true, null, null);

            Assert.AreEqual("CONTADO", r.RestoAlContado.PlazosFactura);
            Assert.AreEqual("3/30", r.RestoAlContado.PlazosPedido);
            Assert.AreEqual(10m, r.RestoAlContado.ImporteQueQuedaba);
            Assert.AreEqual("NUEVAVISION\\Marta", r.RestoAlContado.AceptadoPor);
            StringAssert.StartsWith(r.Avisos.Single(), "Factura NV2600123: lo que le quedaba por facturar al pedido 933300 (10,00 €)");
            CollectionAssert.AreEqual(r.Avisos, r.AvisosRestoAlContado, "para el fin de mes");
        }

        [TestMethod]
        public void AnotarRestoAlContado_NoSePuede_SoloElAviso()
        {
            var r = new CrearFacturaResponseDTO { NumeroFactura = "NV2600124", NumeroPedido = 933300 };
            DecisionRestoAlContado d = Decidir(Situacion(10m, 0m, true, efectosAMano: true));

            NestoAPI.Infraestructure.Facturas.ServicioFacturas.AnotarRestoAlContado(r, d, false, null, null);

            Assert.IsNull(r.RestoAlContado);
            Assert.AreEqual(1, r.Avisos.Count);
            StringAssert.StartsWith(r.Avisos[0], "Factura NV2600124: Lo que le quedaba por facturar");
            CollectionAssert.AreEqual(r.Avisos, r.AvisosRestoAlContado);
        }

        // ---------------------------------------------------------------- Dónde va en PedidosVenta (PUT y POST)

        private static string CodigoControlador() => File.ReadAllText(Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,
            @"..\..\..\NestoAPI\Controllers\PedidosVentaController.cs")));

        [TestMethod]
        public void Put_SePreguntaAntesDeGuardarYLaAceptacionSeGuardaDespues()
        {
            string codigo = CodigoControlador();
            int put = codigo.IndexOf("public async Task<IHttpActionResult> PutPedidoVenta(", StringComparison.Ordinal);
            int decision = codigo.IndexOf("ReglaPlazosModoFacturacion.Decidir(plazosPagoGuardados", put, StringComparison.Ordinal);
            int pregunta = codigo.IndexOf("ServicioDelRestoAlContado().AlGuardar(", put, StringComparison.Ordinal);
            int guardar = codigo.IndexOf("await GuardarConChequeRegalo(", put, StringComparison.Ordinal);
            int aceptacion = codigo.IndexOf("ServicioDelRestoAlContado().GuardarAceptacion(restoAlContado, pedido.numero)", put, StringComparison.Ordinal);
            Assert.IsTrue(decision > put && pregunta > decision, "con el modo final de la regla de los plazos");
            Assert.IsTrue(pregunta < guardar, "el 409 antes de guardar nada");
            Assert.IsTrue(aceptacion > guardar, "la aceptación, ya guardado el pedido");
        }

        [TestMethod]
        public void Post_SePreguntaAntesDeReservarElNumeroYLaAceptacionSeGuardaConElNumero()
        {
            string codigo = CodigoControlador();
            int crear = codigo.IndexOf("private async Task<IHttpActionResult> CrearPedidoVenta(", StringComparison.Ordinal);
            int pregunta = codigo.IndexOf("ResultadoRestoAlContadoAlGuardar restoAlContadoAlCrear", crear, StringComparison.Ordinal);
            int numero = codigo.IndexOf("pedido.numero = db.TomarSiguienteNumeroPedido();", crear, StringComparison.Ordinal);
            int aceptacion = codigo.IndexOf("GuardarAceptacion(restoAlContadoAlCrear, pedido.numero)", crear, StringComparison.Ordinal);
            Assert.IsTrue(pregunta > crear && pregunta < numero);
            Assert.IsTrue(aceptacion > numero);
        }
    }
}
