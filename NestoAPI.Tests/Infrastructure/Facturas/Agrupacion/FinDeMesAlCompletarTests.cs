using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Mail;
using System.Security.Claims;
using System.Threading.Tasks;
using System.Web.Http.Results;
using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Controllers;
using NestoAPI.Infraestructure;
using NestoAPI.Infraestructure.Exceptions;
using NestoAPI.Infraestructure.Facturas;
using NestoAPI.Infraestructure.Facturas.Agrupacion;
using NestoAPI.Infraestructure.Notificaciones;
using NestoAPI.Infraestructure.Pedidos;
using NestoAPI.Models;
using NestoAPI.Models.Facturas;
using Newtonsoft.Json;
using static NestoAPI.Tests.Infrastructure.Facturas.Agrupacion.EstrategiaAgrupacionFinDeMesTests;
using Regla = NestoAPI.Infraestructure.Facturas.Agrupacion.ReglaAlCompletarConLimite;

namespace NestoAPI.Tests.Infrastructure.Facturas.Agrupacion
{
    /// <summary>
    /// Novedad 1811 (Carlos 30/12/26): los pedidos «Al completar el pedido» sin completar, con límite de tiempo en el fin de mes. Estrategia y
    /// motor reales contra DbSets falsos; se simulan IServicioFacturas y la tabla de validaciones.
    /// </summary>
    [TestClass]
    public class FinDeMesAlCompletarTests
    {
        private static readonly DateTime CORTE = new DateTime(2027, 3, 31);
        private static readonly DateTime MARZO = new DateTime(2027, 3, 1);

        private NVEntities db;
        private IServicioFacturas servicioFacturas;
        private IRepositorioAlCompletarFinDeMes validaciones;
        private ILectorPlazoLegalFinDeMes plazoLegal;
        private IRepositorioRetencionesFinDeMes retenciones;
        private List<ValidacionAlCompletar> guardadas;
        private List<Modificacion> modificaciones;
        private List<int> facturados;
        private List<CabPedidoVta> pedidos;

        [TestInitialize]
        public void Setup()
        {
            Interruptor("Encendido");
            db = A.Fake<NVEntities>();
            servicioFacturas = A.Fake<IServicioFacturas>();
            modificaciones = new List<Modificacion>();
            pedidos = new List<CabPedidoVta>();
            facturados = new List<int>();
            ConfigurarDbSet(s => A.CallTo(() => db.PedidosEspeciales).Returns(s), new List<PedidosEspeciale>());
            ConfigurarDbSet(s => A.CallTo(() => db.Ubicaciones).Returns(s), new List<Ubicacion>());
            ConfigurarDbSet(s => A.CallTo(() => db.Modificaciones).Returns(s), modificaciones);
            ConfigurarDbSet(s =>
            {
                A.CallTo(() => s.Include(A<string>._)).Returns(s);
                A.CallTo(() => db.CabPedidoVtas).Returns(s);
            }, pedidos);
            ConfigurarDbSet(s => A.CallTo(() => db.Clientes).Returns(s), new List<Cliente>
            {
                new Cliente { Empresa = "1", Nº_Cliente = "2341", Contacto = "0", ClientePrincipal = true, CIF_NIF = "B12345678", IVA = "G21", Nombre = "Centro" }
            });
            A.CallTo(() => servicioFacturas.CrearFactura(A<string>._, A<int>._, A<string>._, A<string>._, A<OpcionesPlazoLegalFactura>._))
                .ReturnsLazily((string e, int p, string u, string ua, OpcionesPlazoLegalFactura o) =>
                {
                    facturados.Add(p);
                    return Task.FromResult(new CrearFacturaResponseDTO { Empresa = e, NumeroPedido = p, NumeroFactura = "NV27" + p });
                });
            guardadas = new List<ValidacionAlCompletar>();
            validaciones = A.Fake<IRepositorioAlCompletarFinDeMes>();
            A.CallTo(() => validaciones.TablaExiste()).Returns(true);
            A.CallTo(() => validaciones.Leer(A<string>._, MARZO)).ReturnsLazily(() => guardadas.ToList());
            A.CallTo(() => validaciones.Guardar(A<string>._, A<int>._, A<DateTime>._, A<string>._)).Invokes((string e, int p, DateTime c, string u) =>
                guardadas.Add(new ValidacionAlCompletar { Pedido = p, Usuario = u, Fecha = new DateTime(2027, 3, 31) }));
            plazoLegal = A.Fake<ILectorPlazoLegalFinDeMes>();
            retenciones = RetencionesFinDeMesTests.Ninguna();
        }

        [TestCleanup]
        public void Cleanup() => Interruptor(null);

        private static void Interruptor(string valor) => InterruptorAlCompletarConLimite.LectorValor = () => valor;

        // ----- Regla pura -----

        [TestMethod]
        public void Meses_NaturalesDesdeElPrimerAlbaran_TambienConCambioDeAnio()
        {
            var enero = new DateTime(2027, 1, 1);
            Assert.AreEqual(1, Regla.Meses(new[] { new DateTime(2027, 1, 31) }, enero));
            Assert.AreEqual(2, Regla.Meses(new[] { new DateTime(2026, 12, 31) }, enero), "diciembre → enero, aunque sea un día");
            Assert.AreEqual(3, Regla.Meses(new[] { new DateTime(2026, 11, 30) }, enero));
            Assert.AreEqual(14, Regla.Meses(new[] { new DateTime(2025, 12, 1) }, enero));
            Assert.AreEqual(3, Regla.Meses(new[] { new DateTime(2027, 1, 5), new DateTime(2026, 11, 2), new DateTime(2026, 12, 2) }, enero), "manda el más antiguo");
            Assert.AreEqual(1, Regla.Meses(new[] { new DateTime(2027, 2, 1) }, enero), "posterior al cierre: nunca menos de 1");
            Assert.IsNull(Regla.Meses(new DateTime[0], enero));
        }

        [DataTestMethod]
        [DataRow(1, Regla.TRAMO_MES_DEL_PEDIDO)]
        [DataRow(2, Regla.TRAMO_NECESITA_DECISION)]
        [DataRow(3, Regla.TRAMO_SE_FACTURA)]
        [DataRow(9, Regla.TRAMO_SE_FACTURA)]
        public void Tramo_SegunElMes(int meses, string tramo) => Assert.AreEqual(tramo, Regla.Tramo(meses));

        [TestMethod]
        public void CierreDe_HastaElDia15EsElMesAnterior()
        {
            Assert.AreEqual(MARZO, Regla.CierreDe(CORTE));
            Assert.AreEqual(MARZO, Regla.CierreDe(new DateTime(2027, 4, 3)), "repasar marzo en abril no hace los pedidos un mes más viejos");
            Assert.AreEqual(new DateTime(2026, 12, 1), Regla.CierreDe(new DateTime(2027, 1, 5)));
        }

        [TestMethod]
        public void Interruptor_Valores()
        {
            Assert.AreEqual(ModoAlCompletarConLimite.Encendido, InterruptorAlCompletarConLimite.Interpretar("1  "));
            Assert.AreEqual(ModoAlCompletarConLimite.Encendido, InterruptorAlCompletarConLimite.Interpretar("encendido"));
            Assert.AreEqual(ModoAlCompletarConLimite.Sombra, InterruptorAlCompletarConLimite.Interpretar(" SOMBRA "));
            foreach (string valor in new[] { null, "", "0", "Apagado", "cualquiera" })
            {
                Assert.AreEqual(ModoAlCompletarConLimite.Apagado, InterruptorAlCompletarConLimite.Interpretar(valor));
            }
        }

        // ----- Vista previa -----

        [TestMethod]
        public void Previa_Encendido_CadaPedidoEnSuTramoYFueraDelGrupoDelCliente()
        {
            pedidos.AddRange(new[] { Normal(100), SinCompletar(201, 3), SinCompletar(202, 2), SinCompletar(203, 1) });

            PreviaFinDeMes previa = Servicio().Previa(Opciones());

            Assert.AreEqual("Encendido", previa.AlCompletar.Modo);
            Assert.IsTrue(previa.AlCompletar.Aplica);
            Assert.AreEqual("2027-03", previa.AlCompletar.Cierre);
            Assert.AreEqual(1, previa.AlCompletar.PendientesDeDecidir);

            PedidoSinCompletarFinDeMes mes1 = Pedido(previa, 201), mes2 = Pedido(previa, 202), mes3 = Pedido(previa, 203);
            Assert.AreEqual(1, mes1.MesesSinCompletar);
            Assert.AreEqual(Regla.TRAMO_MES_DEL_PEDIDO, mes1.Tramo);
            Assert.IsFalse(mes1.SeFactura || mes1.PendienteDeDecidir);
            Assert.IsNull(mes1.Clave);
            Assert.AreEqual(Regla.TRAMO_NECESITA_DECISION, mes2.Tramo);
            Assert.IsTrue(mes2.PendienteDeDecidir);
            Assert.IsNull(mes2.Decision);
            Assert.AreEqual(100m, mes2.BaseImponibleServida);
            Assert.AreEqual(121m, mes2.TotalServido, "solo lo servido");
            Assert.AreEqual("1|2341|0|G21|202", mes2.Clave, "para confirmarlo si se decide facturar");
            Assert.IsNotNull(mes2.Huella);
            Assert.IsTrue(mes3.SeFactura && mes3.Obligatorio);

            CollectionAssert.AreEquivalent(new[] { "1|2341|0|G21", "1|2341|0|G21|203" }, previa.Grupos.Select(g => g.Clave).ToArray());
            CollectionAssert.AreEqual(new[] { 100 }, previa.Grupos.Single(g => g.PedidoAlCompletar == 0).Pedidos.Select(p => p.Pedido).ToArray());
            GrupoPreviaFinDeMes propio = previa.Grupos.Single(g => g.PedidoAlCompletar == 203);
            Assert.IsFalse(propio.SinCompletar, "ya está decidido: Nesto no lo deja sin marcar");
            StringAssert.Contains(propio.Aviso, "tercer cierre");
            Assert.AreEqual(0, previa.GruposSinCompletar.Cantidad);
            CollectionAssert.AreEquivalent(new[] { Regla.CODIGO_ESPERA, Regla.CODIGO_PENDIENTE }, previa.Saltados.Select(s => s.Codigo).ToArray());
        }

        [TestMethod]
        public void Previa_Apagado_ComoSiempre()
        {
            Interruptor(null);
            pedidos.AddRange(new[] { Normal(100), SinCompletar(203, 1) });

            PreviaFinDeMes previa = Servicio().Previa(Opciones());

            GrupoPreviaFinDeMes grupo = previa.Grupos.Single();
            Assert.AreEqual("1|2341|0|G21", grupo.Clave);
            Assert.IsTrue(grupo.SinCompletar);
            Assert.IsNull(grupo.PedidosSinCompletar.Single().Tramo);
            Assert.AreEqual(0, previa.Saltados.Count);
            Assert.AreEqual("Apagado", previa.AlCompletar.Modo);
            Assert.IsFalse(previa.AlCompletar.Aplica);
            Assert.AreEqual(0, previa.AlCompletar.Pedidos.Count);
            A.CallTo(() => validaciones.TablaExiste()).MustNotHaveHappened();
        }

        [TestMethod]
        public void Previa_Sombra_EnsenaLoQuePasariaSinCambiarLosGrupos()
        {
            pedidos.AddRange(new[] { Normal(100), SinCompletar(202, 2), SinCompletar(203, 1) });
            Interruptor(null);
            string huellaApagado = Servicio().Previa(Opciones()).Grupos.Single().Huella;
            Interruptor("Sombra");

            PreviaFinDeMes previa = Servicio().Previa(Opciones());

            GrupoPreviaFinDeMes grupo = previa.Grupos.Single();
            Assert.AreEqual(huellaApagado, grupo.Huella, "lo que se factura no cambia");
            Assert.IsTrue(grupo.SinCompletar);
            Assert.IsFalse(previa.AlCompletar.Aplica);
            Assert.AreEqual(2, previa.AlCompletar.Pedidos.Count);
            Assert.AreEqual(Regla.TRAMO_SE_FACTURA, Pedido(previa, 203).Tramo);
            StringAssert.StartsWith(Pedido(previa, 203).Texto, ServicioFacturarFinDeMes.PREFIJO_NO_APLICA);
            Assert.IsNull(Pedido(previa, 203).Clave, "no tiene grupo propio que confirmar");
        }

        [TestMethod]
        public void Previa_EncendidoSinLaTabla_ComoSiempreYLoDice()
        {
            A.CallTo(() => validaciones.TablaExiste()).Returns(false);
            pedidos.AddRange(new[] { Normal(100), SinCompletar(203, 1) });

            PreviaFinDeMes previa = Servicio().Previa(Opciones());

            Assert.AreEqual(1, previa.Grupos.Count);
            Assert.IsTrue(previa.AlCompletar.FaltaTabla);
            Assert.IsFalse(previa.AlCompletar.Aplica);
            CollectionAssert.Contains(previa.Avisos.ToList(), RepositorioAlCompletarFinDeMesSql.MOTIVO_SIN_TABLA);
            A.CallTo(() => validaciones.Leer(A<string>._, A<DateTime>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public void Previa_EncendidoAntesDeEnero2027_NoAplica()
        {
            pedidos.AddRange(new[] { SinCompletar(203, 9, 2026) });

            PreviaFinDeMes diciembre = Servicio().Previa(new OpcionesFinDeMes { Empresa = "1", FechaCorte = new DateTime(2026, 12, 31) });
            PreviaFinDeMes enero = Servicio().Previa(new OpcionesFinDeMes { Empresa = "1", FechaCorte = new DateTime(2027, 1, 31) });

            Assert.IsFalse(diciembre.AlCompletar.Aplica);
            Assert.AreEqual("1|2341|0|G21", diciembre.Grupos.Single().Clave);
            Assert.IsTrue(enero.AlCompletar.Aplica);
            Assert.AreEqual("1|2341|0|G21|203", enero.Grupos.Single().Clave);
        }

        [TestMethod]
        public void Previa_PedidoYaCompletado_LaReglaNoLeAplica()
        {
            CabPedidoVta completado = Con(204, L(1, Constantes.EstadosLineaVenta.ALBARAN, new DateTime(2027, 1, 5)), L(2, Constantes.EstadosLineaVenta.ALBARAN, new DateTime(2027, 3, 5)));
            pedidos.AddRange(new[] { Normal(100), completado });

            PreviaFinDeMes previa = Servicio().Previa(Opciones());

            Assert.AreEqual(0, previa.AlCompletar.Pedidos.Count);
            CollectionAssert.AreEqual(new[] { 100, 204 }, previa.Grupos.Single().Pedidos.Select(p => p.Pedido).ToArray(), "con los demás del cliente");
        }

        [TestMethod]
        public void Previa_Retenido_MandaLaRetencion()
        {
            retenciones = RetencionesFinDeMesTests.Ninguna(new RetencionFinDeMes { Empresa = "1", Cliente = "2341", Mes = MARZO, Usuario = "Manuel", Motivo = "x", Fecha = CORTE });
            pedidos.AddRange(new[] { SinCompletar(202, 2), SinCompletar(203, 1) });

            PreviaFinDeMes previa = Servicio(new DateTime(2027, 3, 31)).Previa(Opciones());

            Assert.AreEqual(0, previa.Grupos.Count);
            Assert.AreEqual(0, previa.AlCompletar.PendientesDeDecidir);
            Assert.IsTrue(previa.AlCompletar.Pedidos.All(p => p.MotivoNoSeFactura != null && !p.SeFactura));
            Assert.IsTrue(previa.Saltados.All(s => s.Codigo == ServicioFacturarFinDeMes.CODIGO_RETENIDO));
        }

        // ----- Facturar -----

        [TestMethod]
        public async Task Facturar_Encendido_SoloLoObligatorioYLosDemasDelCliente()
        {
            pedidos.AddRange(new[] { Normal(100), Normal(101), SinCompletar(201, 3), SinCompletar(202, 2), SinCompletar(203, 1) });

            ResultadoFacturacionFinDeMes r = await Servicio().Facturar(Opciones(), "usuario");

            CollectionAssert.AreEquivalent(new[] { 100, 203 }, facturados, "el 101 va con el 100; el 203, en factura propia");
            Assert.AreEqual(203, r.AlCompletar.Facturados.Single().Pedido);
            Assert.AreEqual("NV27203", r.AlCompletar.Facturados.Single().NumeroFactura);
            StringAssert.Contains(r.AlCompletar.Facturados.Single().Texto, "tercer cierre");
            Assert.AreEqual(202, r.AlCompletar.PendientesDeDecidir.Single().Pedido);
            Assert.AreEqual(201, r.AlCompletar.SeQuedan.Single().Pedido);
            Assert.IsTrue(r.Avisos.Any(a => a.Contains("no está terminado") && a.Contains("202")));
            CabPedidoVta mes3 = pedidos.Single(p => p.Número == 203);
            Assert.IsTrue(mes3.MantenerJunto, "sigue «Al completar» para lo que falta");
            Assert.IsFalse(mes3.Agrupada);
            Assert.AreEqual(Constantes.EstadosLineaVenta.PENDIENTE, mes3.LinPedidoVtas.Last().Estado, "lo no servido sigue en el pedido");
        }

        [TestMethod]
        public async Task Facturar_ApagadoYSombra_LoMismoDeSiempre()
        {
            foreach (string valor in new[] { null, "Sombra" })
            {
                Interruptor(valor);
                facturados.Clear();
                pedidos.Clear();
                pedidos.AddRange(new[] { Normal(100), SinCompletar(202, 2) });

                ResultadoFacturacionFinDeMes r = await Servicio().Facturar(Opciones(), "usuario");

                CollectionAssert.AreEqual(new[] { 100 }, facturados, "lo servido del 202 va en la factura del cliente, como hasta ahora");
                CollectionAssert.AreEqual(new[] { 100, 202 }, r.Facturas.Single().PedidosReunidos.OrderBy(p => p).ToArray());
                Assert.AreEqual(0, r.Saltados.Count);
                Assert.AreEqual(0, r.AlCompletar.PendientesDeDecidir.Count + r.AlCompletar.SeQuedan.Count + r.AlCompletar.Facturados.Count);
            }
        }

        [TestMethod]
        public async Task Facturar_Mes2_FacturarLoServidoDe_ConLaClaveDeLaPrevia()
        {
            pedidos.AddRange(new[] { Normal(100), SinCompletar(202, 2) });
            OpcionesFinDeMes opciones = Opciones();
            opciones.FacturarLoServidoDe = new List<int> { 202 };
            PreviaFinDeMes previa = Servicio().Previa(opciones);
            GrupoPreviaFinDeMes propio = previa.Grupos.Single(g => g.PedidoAlCompletar == 202);
            Assert.AreEqual(Regla.DECISION_FACTURAR, Pedido(previa, 202).Decision.Tipo);
            Assert.AreEqual(0, previa.AlCompletar.PendientesDeDecidir);

            opciones.GruposConfirmados = new List<GrupoConfirmadoFinDeMesDTO> { new GrupoConfirmadoFinDeMesDTO { Clave = propio.Clave, Huella = propio.Huella } };
            ResultadoFacturacionFinDeMes r = await Servicio().Facturar(opciones, "usuario");

            CollectionAssert.AreEqual(new[] { 202 }, facturados);
            Assert.AreEqual(202, r.AlCompletar.Facturados.Single().Pedido);
        }

        [TestMethod]
        public async Task Facturar_Mes2_LaClaveDelPendienteValeSinRepetirLaPrevia()
        {
            pedidos.Add(SinCompletar(202, 2));
            PedidoSinCompletarFinDeMes pendiente = Pedido(Servicio().Previa(Opciones()), 202);
            OpcionesFinDeMes opciones = Opciones();
            opciones.FacturarLoServidoDe = new List<int> { 202 };
            opciones.GruposConfirmados = new List<GrupoConfirmadoFinDeMesDTO> { new GrupoConfirmadoFinDeMesDTO { Clave = pendiente.Clave, Huella = pendiente.Huella } };

            _ = await Servicio().Facturar(opciones, "usuario");

            CollectionAssert.AreEqual(new[] { 202 }, facturados);
        }

        [TestMethod]
        public async Task Facturar_Mes2Validado_SeQueda_YMandaSobreFacturarLoServido()
        {
            guardadas.Add(new ValidacionAlCompletar { Pedido = 202, Usuario = "NUEVAVISION\\Laura", Fecha = new DateTime(2027, 3, 30) });
            pedidos.Add(SinCompletar(202, 2));
            OpcionesFinDeMes opciones = Opciones();
            opciones.FacturarLoServidoDe = new List<int> { 202 };

            ResultadoFacturacionFinDeMes r = await Servicio().Facturar(opciones, "usuario");

            Assert.AreEqual(0, facturados.Count);
            DecisionAlCompletar decision = r.AlCompletar.SeQuedan.Single().Decision;
            Assert.AreEqual(Regla.DECISION_SE_QUEDA, decision.Tipo);
            Assert.AreEqual("NUEVAVISION\\Laura", decision.Usuario);
            Assert.AreEqual(new DateTime(2027, 3, 30), decision.Fecha);
            Assert.AreEqual(Regla.CODIGO_SE_QUEDA, r.Saltados.Single().Codigo);
            Assert.IsTrue(r.Avisos.Any(a => a.Contains("quite antes esa validación")));
        }

        [TestMethod]
        public async Task Facturar_FacturarLoServidoDe_SinEfecto_LoDice()
        {
            pedidos.Add(SinCompletar(201, 3));
            OpcionesFinDeMes opciones = Opciones();
            opciones.FacturarLoServidoDe = new List<int> { 201, 999 };

            ResultadoFacturacionFinDeMes r = await Servicio().Facturar(opciones, "usuario");

            Assert.AreEqual(0, facturados.Count);
            Assert.IsTrue(r.Avisos.Any(a => a.Contains("201") && a.Contains("primer cierre")));
            Assert.IsTrue(r.Avisos.Any(a => a.Contains("999")));

            Interruptor(null);
            Assert.IsTrue((await Servicio().Facturar(opciones, "usuario")).Avisos.Any(a => a.Contains("no se aplica en este cierre")));
        }

        [TestMethod]
        public async Task Facturar_Mes3_AunqueNoEsteConfirmado_PeroSiLoEstaSuHuellaTieneQueCoincidir()
        {
            pedidos.AddRange(new[] { Normal(100), SinCompletar(203, 1) });
            GrupoPreviaFinDeMes normal = Servicio().Previa(Opciones()).Grupos.Single(g => g.PedidoAlCompletar == 0);
            OpcionesFinDeMes opciones = Opciones();
            opciones.GruposConfirmados = new List<GrupoConfirmadoFinDeMesDTO>
            {
                new GrupoConfirmadoFinDeMesDTO { Clave = normal.Clave, Huella = normal.Huella },
                new GrupoConfirmadoFinDeMesDTO { Clave = "1|2341|0|G21|203", Huella = "otra" }
            };
            _ = await Servicio().Facturar(opciones, "usuario");
            CollectionAssert.AreEqual(new[] { 100 }, facturados, "ha cambiado desde la vista previa");

            facturados.Clear();
            opciones.GruposConfirmados = new List<GrupoConfirmadoFinDeMesDTO> { new GrupoConfirmadoFinDeMesDTO { Clave = "1|OTRO|0|G21", Huella = "x" } };
            _ = await Servicio().Facturar(opciones, "usuario");
            CollectionAssert.Contains(facturados, 203, "sí o sí");
            CollectionAssert.DoesNotContain(facturados, 100);
        }

        [TestMethod]
        public async Task Facturar_NoSePuedenLeerLasValidaciones_SoloLoObligatorio()
        {
            A.CallTo(() => validaciones.Leer(A<string>._, A<DateTime>._)).Throws(new InvalidOperationException("sin BD"));
            pedidos.AddRange(new[] { SinCompletar(202, 2), SinCompletar(203, 1) });
            OpcionesFinDeMes opciones = Opciones();
            opciones.FacturarLoServidoDe = new List<int> { 202 };

            ResultadoFacturacionFinDeMes r = await Servicio().Facturar(opciones, "usuario");

            CollectionAssert.AreEqual(new[] { 203 }, facturados);
            Assert.AreEqual(202, r.AlCompletar.PendientesDeDecidir.Single().Pedido);
            CollectionAssert.Contains(r.Avisos.ToList(), ServicioFacturarFinDeMes.AVISO_VALIDACIONES_NO_LEIDAS);
        }

        [TestMethod]
        public async Task Facturar_NoSePuedeLeerElInterruptor_ComoSiempreYLoDice()
        {
            InterruptorAlCompletarConLimite.LectorValor = () => throw new InvalidOperationException("sin BD");
            pedidos.AddRange(new[] { Normal(100), SinCompletar(202, 2) });

            ResultadoFacturacionFinDeMes r = await Servicio().Facturar(Opciones(), "usuario");

            CollectionAssert.AreEqual(new[] { 100 }, facturados);
            CollectionAssert.Contains(r.Avisos.ToList(), ServicioFacturarFinDeMes.AVISO_INTERRUPTOR_NO_LEIDO);
        }

        // ----- «Se queda otro mes» -----

        [TestMethod]
        public async Task SeQueda_Mes2_GuardaYDevuelveQuienYCuando()
        {
            pedidos.Add(SinCompletar(202, 2));

            PedidoSinCompletarFinDeMes r = await Validador().SeQuedaOtroMes("1", 202, MARZO, "NUEVAVISION\\Laura");

            A.CallTo(() => validaciones.Guardar("1", 202, MARZO, "NUEVAVISION\\Laura")).MustHaveHappenedOnceExactly();
            Assert.AreEqual("NUEVAVISION\\Laura", r.Decision.Usuario);
            Assert.IsFalse(r.PendienteDeDecidir || r.SeFactura);
            Assert.AreEqual(0, Servicio().Previa(Opciones()).AlCompletar.PendientesDeDecidir);
        }

        [DataTestMethod]
        [DataRow(1, ServicioAlCompletarFinDeMes.CODIGO_OBLIGATORIO, "no puede quedarse otro mes")]
        [DataRow(3, ServicioAlCompletarFinDeMes.CODIGO_PRIMER_CIERRE, "No hace falta")]
        public async Task SeQueda_FueraDelSegundoCierre_409(int mesAlbaran, string codigo, string texto)
        {
            pedidos.Add(SinCompletar(202, mesAlbaran));

            NestoBusinessException ex = await Assert.ThrowsExceptionAsync<NestoBusinessException>(() => Validador().SeQuedaOtroMes("1", 202, MARZO, "u"));

            Assert.AreEqual(HttpStatusCode.Conflict, ex.StatusCode);
            Assert.AreEqual(codigo, ex.Context.ErrorCode);
            StringAssert.Contains(ex.Message, texto);
            A.CallTo(() => validaciones.Guardar(A<string>._, A<int>._, A<DateTime>._, A<string>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task SeQueda_DemasRechazos()
        {
            CabPedidoVta conPO = SinCompletar(205, 2);
            conPO.SuPedido = "PO-1";
            pedidos.AddRange(new[] { Normal(100), SinCompletar(202, 2), conPO });
            async Task<NestoBusinessException> Rechazo(int pedido, DateTime cierre) =>
                await Assert.ThrowsExceptionAsync<NestoBusinessException>(() => Validador().SeQuedaOtroMes("1", pedido, cierre, "u"));

            Assert.AreEqual(ServicioAlCompletarFinDeMes.CODIGO_NO_SIN_COMPLETAR, (await Rechazo(100, MARZO)).Context.ErrorCode);
            Assert.AreEqual(ServicioAlCompletarFinDeMes.CODIGO_NO_SIN_COMPLETAR, (await Rechazo(205, MARZO)).Context.ErrorCode, "los que tienen P.O. van por su camino");
            Assert.AreEqual(HttpStatusCode.NotFound, (await Rechazo(999, MARZO)).StatusCode);
            Assert.AreEqual(HttpStatusCode.BadRequest, (await Rechazo(202, new DateTime(2027, 4, 1))).StatusCode, "cierre futuro");
            Interruptor("Sombra");
            Assert.AreEqual(ServicioAlCompletarFinDeMes.CODIGO_NO_APLICA, (await Rechazo(202, MARZO)).Context.ErrorCode);
            A.CallTo(() => validaciones.TablaExiste()).Returns(false);
            NestoBusinessException sinTabla = await Rechazo(202, MARZO);
            Assert.AreEqual(HttpStatusCode.ServiceUnavailable, sinTabla.StatusCode);
            Assert.AreEqual(RepositorioAlCompletarFinDeMesSql.CODIGO_SIN_TABLA, sinTabla.Context.ErrorCode);
        }

        [TestMethod]
        public async Task Quitar_404SiNoEstaba()
        {
            A.CallTo(() => validaciones.Quitar("1", 202, MARZO, "u")).Returns(Task.FromResult(true));
            await Validador().Quitar("1", 202, MARZO, "u");

            NestoBusinessException ex = await Assert.ThrowsExceptionAsync<NestoBusinessException>(() => Validador().Quitar("1", 203, MARZO, "u"));
            Assert.AreEqual(HttpStatusCode.NotFound, ex.StatusCode);
        }

        [TestMethod]
        public async Task Controlador_PermisosYCierrePorDefecto()
        {
            pedidos.Add(SinCompletar(202, 2));

            Assert.AreEqual(HttpStatusCode.Forbidden, ((StatusCodeResult)await Controlador(Constantes.GruposSeguridad.ALMACEN).PutSeQuedaOtroMes("1", 202, null)).StatusCode);
            Assert.AreEqual(HttpStatusCode.Forbidden, ((StatusCodeResult)await Controlador(Constantes.GruposSeguridad.ALMACEN).DeleteSeQuedaOtroMes("1", 202)).StatusCode);
            Assert.IsInstanceOfType(await Controlador(Constantes.GruposSeguridad.FACTURACION).PutSeQuedaOtroMes("1", 202, new SeQuedaOtroMesRequestDTO { Cierre = "marzo" }),
                typeof(BadRequestErrorMessageResult));
            var ok = await Controlador(Constantes.GruposSeguridad.FACTURACION).PutSeQuedaOtroMes("1", 202, null) as OkNegotiatedContentResult<PedidoSinCompletarFinDeMes>;
            Assert.AreEqual("2027-03", ok.Content.Cierre);
            A.CallTo(() => validaciones.Guardar("1", 202, MARZO, "NUEVAVISION\\Test")).MustHaveHappenedOnceExactly();
        }

        // ----- Aviso de los días 8 al 15 -----

        [TestMethod]
        public void ParaAviso_PendientesDeDecidirYLoDelSiguienteCierre()
        {
            guardadas.Add(new ValidacionAlCompletar { Pedido = 204, Usuario = "Laura", Fecha = CORTE });
            pedidos.AddRange(new[] { Normal(100), SinCompletar(201, 3), SinCompletar(202, 2), SinCompletar(203, 1), SinCompletar(204, 2) });

            AvisoAlCompletarFinDeMes aviso = Validador().ParaAviso(new[] { "1" }, MARZO);

            CollectionAssert.AreEqual(new[] { 202 }, aviso.PendientesDeDecidir.Select(p => p.Pedido).ToArray());
            CollectionAssert.AreEquivalent(new[] { 203, 204 }, aviso.SeFacturanElSiguiente.Select(p => p.Pedido).ToArray());
            CollectionAssert.AreEqual(new[] { 201 }, aviso.HabraQueDecidir.Select(p => p.Pedido).ToArray());

            Interruptor("Sombra");
            Assert.IsNull(Validador().ParaAviso(new[] { "1" }, MARZO));
        }

        [TestMethod]
        public void ParaAviso_EnEneroDe2027_PreparaElPrimerCierre_SinPendientesDeDiciembre()
        {
            pedidos.AddRange(new[] { SinCompletar(201, 12, 2026), SinCompletar(202, 11, 2026) });

            AvisoAlCompletarFinDeMes aviso = Validador().ParaAviso(new[] { "1" }, new DateTime(2026, 12, 1));

            Assert.AreEqual(0, aviso.PendientesDeDecidir.Count, "en diciembre todavía no se aplica");
            Assert.AreEqual(202, aviso.SeFacturanElSiguiente.Single().Pedido);
            Assert.AreEqual(201, aviso.HabraQueDecidir.Single().Pedido);
            Assert.IsNull(Validador().ParaAviso(new[] { "1" }, new DateTime(2026, 11, 1)));
        }

        [TestMethod]
        public async Task Job_SinAlbaranesPeroConPedidosSinCompletar_AvisaAFacturacion()
        {
            var aviso = new AvisoAlCompletarFinDeMes { Cierre = MARZO };
            aviso.PendientesDeDecidir.Add(new PedidoSinCompletarFinDeMes { Empresa = "1", Pedido = 202, Cliente = "2341", Contacto = "0", FechaPrimerAlbaran = new DateTime(2027, 2, 3), TotalServido = 121m });

            (ResultadoAvisoAlbaranesSinFacturar r, List<MailMessage> correos) = await Avisar(_ => aviso);

            Assert.IsTrue(r.Avisado);
            StringAssert.Contains(correos.Single().Subject, "1 sin decidir en el cierre de marzo de 2027");
            StringAssert.Contains(correos.Single().Body, "202");
            StringAssert.Contains(correos.Single().Body, "abril de 2027");
            Assert.IsFalse(JsonConvert.SerializeObject(r.Informe).Contains("AlCompletar"), "el GET del informe no cambia");
        }

        [TestMethod]
        public async Task Job_SiNoSePuedenLeer_ONoHayNinguno_ComoSiempre()
        {
            Assert.IsFalse((await Avisar(_ => throw new InvalidOperationException("sin BD"))).Resultado.Avisado);
            Assert.IsFalse((await Avisar(_ => new AvisoAlCompletarFinDeMes { Cierre = MARZO })).Resultado.Avisado);
        }

        // ----- helpers -----

        private static async Task<(ResultadoAvisoAlbaranesSinFacturar Resultado, List<MailMessage> Correos)> Avisar(Func<DateTime, AvisoAlCompletarFinDeMes> alCompletar)
        {
            ILectorAlbaranesSinFacturar lector = A.Fake<ILectorAlbaranesSinFacturar>();
            A.CallTo(() => lector.Leer(A<string>._, A<DateTime>._)).Returns(new List<AlbaranSinFacturar>());
            A.CallTo(() => lector.Nombres(A<string>._, A<IEnumerable<string>>._)).Returns(new Dictionary<string, string>());
            IServicioCorreoElectronico correo = A.Fake<IServicioCorreoElectronico>();
            var correos = new List<MailMessage>();
            A.CallTo(() => correo.EnviarCorreoSMTP(A<MailMessage>._)).Invokes((MailMessage m) => correos.Add(m)).Returns(true);
            var job = new AvisoAlbaranesSinFacturarJobsService(new ConsultaAlbaranesSinFacturar(lector, RetencionesFinDeMesTests.Ninguna()), _ => true, _ => false, null,
                correo, A.Fake<IServicioNotificacionesPush>(), () => new List<string>(), _ => null, alCompletar);
            return (await job.AvisarAsync(new DateTime(2027, 4, 9)), correos);
        }

        private static PedidoSinCompletarFinDeMes Pedido(PreviaFinDeMes previa, int numero) => previa.AlCompletar.Pedidos.Single(p => p.Pedido == numero);

        private static CabPedidoVta Normal(int numero)
            => EstrategiaAgrupacionFinDeMesTests.Pedido(numero, "2341", "0", L(numero * 10, Constantes.EstadosLineaVenta.ALBARAN, new DateTime(2027, 3, 10)));

        /// <summary>«Al completar», con una línea servida el día 5 de ese mes (121 €) y otra por servir (9 €).</summary>
        private static CabPedidoVta SinCompletar(int numero, int mes, int anio = 2027)
        {
            LinPedidoVta pendiente = L((numero * 10) + 1, Constantes.EstadosLineaVenta.PENDIENTE, null);
            pendiente.Total = 9m;
            return Con(numero, L(numero * 10, Constantes.EstadosLineaVenta.ALBARAN, new DateTime(anio, mes, 5)), pendiente);
        }

        private static CabPedidoVta Con(int numero, params LinPedidoVta[] lineas)
        {
            CabPedidoVta pedido = EstrategiaAgrupacionFinDeMesTests.Pedido(numero, "2341", "0", lineas);
            pedido.MantenerJunto = true;
            return pedido;
        }

        private static LinPedidoVta L(int orden, int estado, DateTime? albaran)
        {
            LinPedidoVta linea = Linea(orden, estado, albaran);
            linea.Base_Imponible = 100m;
            linea.Total = 121m;
            return linea;
        }

        private ServicioFacturarFinDeMes Servicio(DateTime? hoy = null)
        {
            var servicio = new ServicioFacturarFinDeMes(db, new EstrategiaAgrupacionFinDeMes(db, Preferencias()),
                new MotorAgrupacionPedidos(db, A.Fake<IPersistenciaMovimientoLineas>()), servicioFacturas)
            {
                ClienteExigeSuPedido = (e, c) => false,
                LectorPlazoLegal = plazoLegal,
                Retenciones = retenciones,
                ValidacionesAlCompletar = validaciones
            };
            if (hoy != null)
            {
                servicio.Hoy = () => hoy.Value;
            }
            return servicio;
        }

        private ServicioAlCompletarFinDeMes Validador() => new ServicioAlCompletarFinDeMes(db, validaciones, () => CORTE);

        private static OpcionesFinDeMes Opciones() => new OpcionesFinDeMes { Empresa = "1", FechaCorte = CORTE };

        private FacturacionRutasController Controlador(string grupo)
        {
            var controller = new FacturacionRutasController(db, A.Fake<IServicioPedidosParaFacturacion>(), A.Fake<IServicioAgruparPorPO>(), null,
                A.Fake<IServicioFacturarFinDeMes>())
            {
                FinDeMesPorApi = () => true,
                Hoy = () => CORTE,
                ValidacionesAlCompletar = validaciones
            };
            var identity = new ClaimsIdentity("TestAuth");
            identity.AddClaim(new Claim(ClaimTypes.Role, grupo));
            identity.AddClaim(new Claim(ClaimTypes.Name, "NUEVAVISION\\Test"));
            controller.User = new ClaimsPrincipal(identity);
            return controller;
        }
    }
}
