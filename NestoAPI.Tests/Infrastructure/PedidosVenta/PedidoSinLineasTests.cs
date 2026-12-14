using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Controllers;
using NestoAPI.Infraestructure.Cupones;
using NestoAPI.Infraestructure.Eventos;
using NestoAPI.Infraestructure.Exceptions;
using NestoAPI.Infraestructure.Facturas.Agrupacion;
using NestoAPI.Infraestructure.PedidosVenta;
using NestoAPI.Models;
using NestoAPI.Models.PedidosVenta;
using NestoAPI.Tests.Helpers;
using System;
using System.Collections.Generic;
using System.Data.Entity;
using System.Data.Entity.Infrastructure;
using System.Linq;
using System.Net;
using System.Security.Claims;
using System.Security.Principal;
using System.Threading.Tasks;
using System.Web.Http;
using System.Web.Http.Controllers;
using System.Web.Http.Results;

namespace NestoAPI.Tests.Infrastructure.PedidosVenta
{
    /// <summary>
    /// NestoAPI#538 (Carlos 11/12/26): el pedido que se queda sin líneas al modificarlo. Regla pura, el 409 PEDIDO_SIN_LINEAS del PUT, el
    /// borrado por el camino común del DELETE con SiQuedaSinLineas = «Borrar» y el borrado de la cabecera vacía al unir y al agrupar.
    /// </summary>
    [TestClass]
    public class PedidoSinLineasTests
    {
        private const int PEDIDO = 932900;

        private static LinPedidoVta Linea(int orden, string producto = "17404", short estado = -1, short cantidad = 1, int tipo = 1, string texto = null) =>
            new LinPedidoVta { Empresa = "1", Número = PEDIDO, Nº_Orden = orden, Producto = producto, Estado = estado, Cantidad = cantidad, TipoLinea = (byte)tipo, Texto = texto, Picking = 0 };

        private static LinPedidoVta Portes(int orden) => Linea(orden, "62400003", -1, 1, Constantes.TiposLineaVenta.CUENTA_CONTABLE, "Portes");
        private static LinPedidoVta Reembolso(int orden) => Linea(orden, "62400003", -1, 1, Constantes.TiposLineaVenta.CUENTA_CONTABLE, "Comisión contra reembolso");

        private static LineaPedidoVentaDTO Dto(LinPedidoVta l, int cantidad) =>
            new LineaPedidoVentaDTO { id = l.Nº_Orden, Producto = l.Producto, Cantidad = cantidad, estado = l.Estado, tipoLinea = l.TipoLinea, texto = l.Texto };

        private static PedidoVentaDTO Put(params LineaPedidoVentaDTO[] lineas) =>
            new PedidoVentaDTO { empresa = "1", numero = PEDIDO, cliente = "15191", contacto = "0", Usuario = "NUEVAVISION\\Jesus", Lineas = lineas.ToList() };

        private static bool QuedaVacio(PedidoVentaDTO put, List<LinPedidoVta> grabadas, bool nota = false) =>
            ReglaPedidoSinLineas.SeQuedaSinLineas(grabadas.Select(LineaPedidoSinLineas.De), ReglaPedidoSinLineas.QuedanTrasElPut(put, grabadas), nota, put.PermitirQuedarSinLineas);

        // ---------------- Regla pura ----------------

        [TestMethod]
        public void Regla_TeniaLineasYNoQuedaNinguna_SeQuedaSinLineas()
        {
            var grabadas = new List<LinPedidoVta> { Linea(1), Linea(2, "17405") };
            Assert.IsTrue(QuedaVacio(Put(Dto(grabadas[0], 0), Dto(grabadas[1], 0)), grabadas));
            // y si no vienen, también se borran
            Assert.IsTrue(QuedaVacio(Put(), grabadas));
        }

        [TestMethod]
        public void Regla_SoloQuedanPortesYReembolso_EsVacio()
        {
            var grabadas = new List<LinPedidoVta> { Linea(1), Portes(2), Reembolso(3) };
            Assert.IsTrue(QuedaVacio(Put(Dto(grabadas[0], 0), Dto(grabadas[1], 1), Dto(grabadas[2], 1)), grabadas));
        }

        [TestMethod]
        public void Regla_YaEstabaVacia_NoPregunta()
        {
            Assert.IsFalse(QuedaVacio(Put(), new List<LinPedidoVta>()));
            // con solo una línea de portes tampoco «tenía» líneas
            var soloPortes = new List<LinPedidoVta> { Portes(1) };
            Assert.IsFalse(QuedaVacio(Put(), soloPortes));
        }

        [TestMethod]
        public void Regla_NotaDeEntrega_NoAplica()
        {
            var grabadas = new List<LinPedidoVta> { Linea(1) };
            Assert.IsFalse(QuedaVacio(Put(Dto(grabadas[0], 0)), grabadas, nota: true));
        }

        [TestMethod]
        public void Regla_QuedaUnaEnAlbaranQueNoViene_NoEsVacio()
        {
            var grabadas = new List<LinPedidoVta> { Linea(1), Linea(2, "17405", Constantes.EstadosLineaVenta.ALBARAN) };
            Assert.IsFalse(QuedaVacio(Put(Dto(grabadas[0], 0)), grabadas));
        }

        [TestMethod]
        public void Regla_TextosYPresupuestos_CuentanComoLineas()
        {
            var texto = new List<LinPedidoVta> { Linea(1), Linea(2, null, -1, 0, Constantes.TiposLineaVenta.TEXTO, "Entregar por la tarde") };
            Assert.IsFalse(QuedaVacio(Put(Dto(texto[0], 0), Dto(texto[1], 0)), texto), "una línea de texto a 0 que ya estaba a 0 se queda");
            var presupuesto = new List<LinPedidoVta> { Linea(1, "17404", Constantes.EstadosLineaVenta.PRESUPUESTO) };
            Assert.IsTrue(QuedaVacio(Put(Dto(presupuesto[0], 0)), presupuesto));
        }

        [TestMethod]
        public void Regla_LineaNueva_NoEsVacio()
        {
            var grabadas = new List<LinPedidoVta> { Linea(1) };
            Assert.IsFalse(QuedaVacio(Put(Dto(grabadas[0], 0), new LineaPedidoVentaDTO { id = 0, Producto = "17406", Cantidad = 1, tipoLinea = 1 }), grabadas));
        }

        [TestMethod]
        public void Regla_LlamadaInterna_NoAplica()
        {
            var grabadas = new List<LinPedidoVta> { Linea(1) };
            PedidoVentaDTO put = Put(Dto(grabadas[0], 0));
            put.PermitirQuedarSinLineas = true;
            Assert.IsFalse(QuedaVacio(put, grabadas));
        }

        [TestMethod]
        public void Regla_PideBorrar_SinDistinguirMayusculas()
        {
            Assert.IsTrue(ReglaPedidoSinLineas.PideBorrar(new PedidoVentaDTO { SiQuedaSinLineas = " borrar " }));
            Assert.IsFalse(ReglaPedidoSinLineas.PideBorrar(new PedidoVentaDTO()));
            Assert.IsFalse(ReglaPedidoSinLineas.PideBorrar(new PedidoVentaDTO { SiQuedaSinLineas = "Otra" }));
        }

        [TestMethod]
        public void Error_SePuedeBorrar_MensajeYDetalles()
        {
            NestoBusinessException ex = ReglaPedidoSinLineas.Error("1  ", PEDIDO, null);

            Assert.AreEqual(HttpStatusCode.Conflict, ex.StatusCode);
            Assert.AreEqual("PEDIDO_SIN_LINEAS", ex.GetErrorCode());
            Assert.AreEqual($"El pedido {PEDIDO} se quedaría sin ninguna línea y no se ha guardado. Si quiere anularlo, bórrelo; si no, deje al menos una línea.", ex.Message);
            Assert.AreEqual(true, ex.Context.AdditionalData["puedeBorrarse"]);
            Assert.IsFalse(ex.Context.AdditionalData.ContainsKey("motivo"));
        }

        [TestMethod]
        public void Error_NoSePuedeBorrar_DiceElMotivoDeLaReglaDeBorrar()
        {
            string causas = ReglaBorrarPedidoVenta.CausasYQueHacer(new DatosBorrarPedidoVenta { NumeroPrepagos = 1, ImportePrepagos = 84.80M });
            NestoBusinessException ex = ReglaPedidoSinLineas.Error("1", PEDIDO, causas);

            Assert.AreEqual($"El pedido {PEDIDO} se quedaría sin ninguna línea y no se ha guardado. Tampoco se puede borrar: tiene un prepago de 84,80 €. " +
                "Devuélvalo o páselo a otro pedido antes.", ex.Message);
            Assert.AreEqual(false, ex.Context.AdditionalData["puedeBorrarse"]);
            Assert.AreEqual(causas, ex.Context.AdditionalData["motivo"]);
        }

        [TestMethod]
        public void ReglaBorrar_ElMensajeDeSiempreNoCambia()
        {
            Assert.AreEqual($"El pedido {PEDIDO} no se puede borrar: tiene un prepago de 84,80 €. Devuélvalo o páselo a otro pedido antes.",
                ReglaBorrarPedidoVenta.MotivoNoSePuedeBorrar(PEDIDO, new DatosBorrarPedidoVenta { NumeroPrepagos = 1, ImportePrepagos = 84.80M }));
            Assert.IsNull(ReglaBorrarPedidoVenta.CausasYQueHacer(new DatosBorrarPedidoVenta()));
        }

        // ---------------- PUT (ComprobarPedidoSinLineas) ----------------

        private NVEntities db;
        private readonly List<int> borrados = new List<int>();
        private int soltados;

        private static IPrincipal Usuario(string nombre, params string[] grupos)
        {
            var claims = new List<Claim> { new Claim(ClaimTypes.Name, nombre) };
            claims.AddRange(grupos.Select(g => new Claim(ClaimTypes.Role, "NUEVAVISION\\" + g)));
            return new ClaimsPrincipal(new ClaimsIdentity(claims, "prueba"));
        }

        private PedidosVentaController Controller(CabPedidoVta cab, DatosBorrarPedidoVenta datosBorrar = null)
        {
            db = A.Fake<NVEntities>();
            var lector = A.Fake<ILectorBorrarPedidoVenta>();
            A.CallTo(() => lector.Leer(A<string>._, A<int>._)).Returns(Task.FromResult(datosBorrar ?? new DatosBorrarPedidoVenta()));
            A.CallTo(() => db.CabPedidoVtas).Returns(Crear(new List<CabPedidoVta> { cab }));
            A.CallTo(() => db.EnviosAgencias).Returns(Crear(new List<EnviosAgencia>()));
            A.CallTo(() => db.LinPedidoVtas).Returns(Crear(cab.LinPedidoVtas.ToList()));
            var guardian = A.Fake<IInscripcionesPorCompraEventos>();
            A.CallTo(() => guardian.AfectadasAlBorrar(A<string>._, A<int>._)).Returns(Task.FromResult(new List<InscripcionAfectadaPedidoDTO>()));
            return new PedidosVentaController(db)
            {
                InscripcionesPorCompra = guardian,
                ServicioCanje = A.Fake<NestoAPI.Infraestructure.ChequesRegalo.IServicioCanjeChequesRegalo>(),
                ServicioCupones = A.Fake<IServicioCanjeCupones>(),
                ServicioPagoAPlazos = A.Fake<NestoAPI.Infraestructure.Pagos.PagoAPlazos.IServicioPagoAPlazos>(),
                LectorBorrar = lector,
                BorrarPedidoConLineas = c => { borrados.Add(c.Número); _ = db.CabPedidoVtas.Remove(c); return db.SaveChangesAsync(); },
                SoltarContextoAntesDeBorrar = () => soltados++,
                RequestContext = new HttpRequestContext { Principal = Usuario("NUEVAVISION\\Jesus", "Ventas") }
            };
        }

        private static CabPedidoVta Cabecera(params LinPedidoVta[] lineas) =>
            new CabPedidoVta { Empresa = "1", Número = PEDIDO, Nº_Cliente = "15191", Contacto = "0", LinPedidoVtas = lineas.ToList() };

        [TestMethod]
        public async Task Put_SeQuedaSinLineasSinElCampo_409PreguntandoYSinGuardarNada()
        {
            CabPedidoVta cab = Cabecera(Linea(1));
            PedidosVentaController controller = Controller(cab);

            var ex = await Assert.ThrowsExceptionAsync<NestoBusinessException>(() => controller.ComprobarPedidoSinLineas(Put(Dto(cab.LinPedidoVtas.First(), 0)), cab));

            Assert.AreEqual(HttpStatusCode.Conflict, ex.StatusCode);
            Assert.AreEqual(ReglaPedidoSinLineas.ERROR_CODE, ex.GetErrorCode());
            Assert.AreEqual(true, ex.Context.AdditionalData["puedeBorrarse"]);
            A.CallTo(() => db.SaveChanges()).MustNotHaveHappened();
            A.CallTo(() => db.SaveChangesAsync()).MustNotHaveHappened();
            Assert.AreEqual(0, borrados.Count);
            A.CallTo(() => controller.ServicioPagoAPlazos.CancelarPorPedidoBorrado(A<string>._, A<int>._, A<string>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task Put_SeQuedaSinLineasConPrepago_409ConElMotivoDeNoBorrar()
        {
            CabPedidoVta cab = Cabecera(Linea(1));
            PedidosVentaController controller = Controller(cab, new DatosBorrarPedidoVenta { NumeroPrepagos = 1, ImportePrepagos = 95.59M });

            var ex = await Assert.ThrowsExceptionAsync<NestoBusinessException>(() => controller.ComprobarPedidoSinLineas(Put(Dto(cab.LinPedidoVtas.First(), 0)), cab));

            Assert.AreEqual(ReglaPedidoSinLineas.ERROR_CODE, ex.GetErrorCode());
            Assert.AreEqual(false, ex.Context.AdditionalData["puedeBorrarse"]);
            StringAssert.Contains(ex.Message, "Tampoco se puede borrar: tiene un prepago de 95,59 €");
        }

        // Carlos 14/12/26 (927599/927600: se vaciaron con un PUT después de cobrar los enlaces): con un enlace cobrado o pendiente, el PUT
        // que deja el pedido sin líneas dice que tampoco se puede borrar, con el motivo de cada caso.
        [TestMethod]
        public async Task Put_SeQuedaSinLineasConEnlaceCobradoOPendiente_409ConSuMotivo()
        {
            CabPedidoVta cab = Cabecera(Linea(1));
            PedidosVentaController cobrado = Controller(cab, new DatosBorrarPedidoVenta { CobradoPorEnlaces = 95.59M });

            var exCobrado = await Assert.ThrowsExceptionAsync<NestoBusinessException>(() => cobrado.ComprobarPedidoSinLineas(Put(Dto(cab.LinPedidoVtas.First(), 0)), cab));

            Assert.AreEqual(ReglaPedidoSinLineas.ERROR_CODE, exCobrado.GetErrorCode());
            Assert.AreEqual(false, exCobrado.Context.AdditionalData["puedeBorrarse"]);
            StringAssert.Contains(exCobrado.Message, "tiene un cobro por enlace de pago de 95,59 €");

            CabPedidoVta cab2 = Cabecera(Linea(1));
            PedidosVentaController pendiente = Controller(cab2, new DatosBorrarPedidoVenta { EnlacesPendientes = 1, ImporteEnlacesPendientes = 40M });

            var exPendiente = await Assert.ThrowsExceptionAsync<NestoBusinessException>(() => pendiente.ComprobarPedidoSinLineas(Put(Dto(cab2.LinPedidoVtas.First(), 0)), cab2));

            Assert.AreEqual(false, exPendiente.Context.AdditionalData["puedeBorrarse"]);
            StringAssert.Contains(exPendiente.Message, "tiene un enlace de pago pendiente de 40,00 €. Anúlelo antes.");
        }

        [TestMethod]
        public async Task Put_ConBorrarYEnlacePendiente_409NoSePuedeBorrar()
        {
            CabPedidoVta cab = Cabecera(Linea(1));
            PedidosVentaController controller = Controller(cab, new DatosBorrarPedidoVenta { EnlacesPendientes = 1, ImporteEnlacesPendientes = 40M });
            PedidoVentaDTO put = Put(Dto(cab.LinPedidoVtas.First(), 0));
            put.SiQuedaSinLineas = "Borrar";

            var ex = await Assert.ThrowsExceptionAsync<NestoBusinessException>(() => controller.ComprobarPedidoSinLineas(put, cab));

            Assert.AreEqual(ReglaBorrarPedidoVenta.ERROR_CODE, ex.GetErrorCode());
            StringAssert.Contains(ex.Message, "enlace de pago pendiente");
            Assert.AreEqual(0, borrados.Count);
        }

        [TestMethod]
        public async Task Put_ConBorrar_BorraPorElCaminoDelDelete()
        {
            CabPedidoVta cab = Cabecera(Linea(1), Portes(2));
            PedidosVentaController controller = Controller(cab);
            PedidoVentaDTO put = Put(Dto(cab.LinPedidoVtas.First(), 0), Dto(cab.LinPedidoVtas.Last(), 1));
            put.SiQuedaSinLineas = "Borrar";

            IHttpActionResult resultado = await controller.ComprobarPedidoSinLineas(put, cab);

            var ok = resultado as OkNegotiatedContentResult<RespuestaModificacionPedidoDTO>;
            Assert.IsNotNull(ok, $"Tenía que ser un 200 y ha sido {resultado?.GetType().Name}");
            Assert.AreEqual(true, ok.Content.PedidoBorrado);
            CollectionAssert.AreEqual(new List<int> { PEDIDO }, borrados);
            Assert.AreEqual(1, soltados, "el contexto del PUT se suelta antes de borrar");
            // lo mismo que hace el DELETE después de borrar
            A.CallTo(() => controller.ServicioPagoAPlazos.CancelarPorPedidoBorrado("1", PEDIDO, A<string>._)).MustHaveHappenedOnceExactly();
            A.CallTo(() => controller.ServicioCanje.LiberarPedido(PEDIDO, A<string>._)).MustHaveHappenedOnceExactly();
            A.CallTo(() => controller.ServicioCupones.LiberarPedido(PEDIDO, A<string>._)).MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public async Task Put_ConBorrarYPrepago_409NoSePuedeBorrarYNoSeToca()
        {
            CabPedidoVta cab = Cabecera(Linea(1));
            PedidosVentaController controller = Controller(cab, new DatosBorrarPedidoVenta { NumeroPrepagos = 1, ImportePrepagos = 25.82M });
            PedidoVentaDTO put = Put(Dto(cab.LinPedidoVtas.First(), 0));
            put.SiQuedaSinLineas = "Borrar";

            var ex = await Assert.ThrowsExceptionAsync<NestoBusinessException>(() => controller.ComprobarPedidoSinLineas(put, cab));

            Assert.AreEqual(ReglaBorrarPedidoVenta.ERROR_CODE, ex.GetErrorCode());
            Assert.AreEqual(0, borrados.Count);
            A.CallTo(() => db.CabPedidoVtas.Remove(A<CabPedidoVta>._)).MustNotHaveHappened();
            Assert.AreEqual(1, cab.LinPedidoVtas.Count, "las líneas siguen ahí");
            Assert.AreEqual(0, soltados, "no se suelta nada si no se puede borrar");
        }

        [TestMethod]
        public async Task Put_ConBorrarYEnlaceCobrado_409NoSePuedeBorrar()
        {
            CabPedidoVta cab = Cabecera(Linea(1));
            PedidosVentaController controller = Controller(cab, new DatosBorrarPedidoVenta { CobradoPorEnlaces = 95.59M });
            PedidoVentaDTO put = Put(Dto(cab.LinPedidoVtas.First(), 0));
            put.SiQuedaSinLineas = "Borrar";

            var ex = await Assert.ThrowsExceptionAsync<NestoBusinessException>(() => controller.ComprobarPedidoSinLineas(put, cab));

            Assert.AreEqual(ReglaBorrarPedidoVenta.ERROR_CODE, ex.GetErrorCode());
            StringAssert.Contains(ex.Message, "tiene un cobro por enlace de pago de 95,59 €");
            Assert.AreEqual(0, borrados.Count);
        }

        [TestMethod]
        public async Task Put_LlamadaInterna_NoDisparaNada()
        {
            CabPedidoVta cab = Cabecera(Linea(1));
            PedidosVentaController controller = Controller(cab);
            PedidoVentaDTO put = Put(Dto(cab.LinPedidoVtas.First(), 0));
            put.PermitirQuedarSinLineas = true;

            Assert.IsNull(await controller.ComprobarPedidoSinLineas(put, cab));
            A.CallTo(() => controller.LectorBorrar.Leer(A<string>._, A<int>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task Put_QuedaAlgunaLinea_SigueComoSiempre()
        {
            CabPedidoVta cab = Cabecera(Linea(1), Linea(2, "17405"));
            PedidosVentaController controller = Controller(cab);

            Assert.IsNull(await controller.ComprobarPedidoSinLineas(Put(Dto(cab.LinPedidoVtas.First(), 0), Dto(cab.LinPedidoVtas.Last(), 1)), cab));
            A.CallTo(() => controller.LectorBorrar.Leer(A<string>._, A<int>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public void Put_LaComprobacionVaAntesDeTocarNadaYHayGuardiaFinal()
        {
            string codigo = System.IO.File.ReadAllText(System.IO.Path.GetFullPath(System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory,
                @"..\..\..\NestoAPI\Controllers\PedidosVentaController.cs")));
            int put = codigo.IndexOf("public async Task<IHttpActionResult> PutPedidoVenta(", StringComparison.Ordinal);
            int comprobar = codigo.IndexOf("await ComprobarPedidoSinLineas(pedido, cabPedidoVta)", put, StringComparison.Ordinal);
            int inscripciones = codigo.IndexOf("InscripcionesPorCompra.AfectadasAlModificar", put, StringComparison.Ordinal);
            int bucleLineas = codigo.IndexOf("foreach (LinPedidoVta linea in cabPedidoVta.LinPedidoVtas.ToList())", put, StringComparison.Ordinal);
            int guardiaFinal = codigo.IndexOf("ReglaPedidoSinLineas.SeQuedaSinLineas(lineasAntesSinLineas", put, StringComparison.Ordinal);
            int guardar = codigo.IndexOf("await GuardarConChequeRegalo(planChequeRegalo, planCupon)", put, StringComparison.Ordinal);

            Assert.IsTrue(comprobar > put && comprobar < inscripciones && inscripciones < bucleLineas, "antes de la pregunta de las inscripciones y de tocar líneas");
            Assert.IsTrue(guardiaFinal > bucleLineas && guardiaFinal < guardar, "guardia final antes de guardar");
        }

        [TestMethod]
        public void Post_SinLineas_SigueSiendoUn400()
        {
            // Regresión: el POST ya rechazaba un pedido sin líneas (NestoAPI#434); #538 no lo toca
            var pedido = new PedidoVentaDTO
            {
                empresa = "1", cliente = "15191", contacto = "0", Usuario = "NUEVAVISION\\Jesus", fecha = DateTime.Today,
                formaPago = "EFC", plazosPago = "CONTADO", Lineas = new List<LineaPedidoVentaDTO>()
            };
            Assert.AreEqual("El pedido tiene que llevar alguna línea", PedidosVentaController.ValidarDatosObligatoriosPedido(pedido));
        }

        // ---------------- Unir y agrupar (B3) ----------------

        [TestMethod]
        public async Task Unir_ElPutDeLaAmpliacionNoPreguntaPorQuedarseVacia()
        {
            var guardados = new List<PedidoVentaDTO>();
            var original = new PedidoVentaDTO { empresa = "1", numero = 1 };
            var ampliacion = new PedidoVentaDTO { empresa = "1", numero = 2 };

            await GestorPedidosVenta.PersistirUnionCon(p => { guardados.Add(p); return Task.FromResult<IHttpActionResult>(new OkResult(new System.Net.Http.HttpRequestMessage())); },
                original, ampliacion);

            Assert.IsTrue(guardados.Single(p => p.numero == 2).PermitirQuedarSinLineas);
            Assert.IsFalse(guardados.Single(p => p.numero == 1).PermitirQuedarSinLineas);
        }

        private ServicioBorrarPedidoVenta ServicioVacio(int lineas, DatosBorrarPedidoVenta datos, List<int> borradasEnBd)
        {
            var lector = A.Fake<ILectorBorrarPedidoVenta>();
            A.CallTo(() => lector.Leer(A<string>._, A<int>._)).Returns(Task.FromResult(datos ?? new DatosBorrarPedidoVenta()));
            return new ServicioBorrarPedidoVenta(A.Fake<NVEntities>(), lector)
            {
                ContarLineas = (e, n) => Task.FromResult(lineas),
                BorrarCabeceraVaciaEnBd = (e, n, o) => { borradasEnBd.Add(n); return Task.FromResult(1); }
            };
        }

        [TestMethod]
        public async Task Unir_LaAmpliacionVaciaSeBorra()
        {
            var borradas = new List<int>();
            bool borrada = await GestorPedidosVenta.BorrarAmpliacionSiQuedaVacia(ServicioVacio(0, null, borradas),
                new PedidoVentaDTO { empresa = "1", numero = 1 }, new PedidoVentaDTO { empresa = "1  ", numero = 2 });

            Assert.IsTrue(borrada);
            CollectionAssert.AreEqual(new List<int> { 2 }, borradas);
        }

        [TestMethod]
        public async Task Unir_ConPrepagoOEnlaceOConLineas_SeQueda()
        {
            var borradas = new List<int>();
            var original = new PedidoVentaDTO { empresa = "1", numero = 1 };
            var ampliacion = new PedidoVentaDTO { empresa = "1", numero = 2 };

            Assert.IsFalse(await GestorPedidosVenta.BorrarAmpliacionSiQuedaVacia(ServicioVacio(0, new DatosBorrarPedidoVenta { NumeroPrepagos = 1, ImportePrepagos = 10 }, borradas), original, ampliacion));
            Assert.IsFalse(await GestorPedidosVenta.BorrarAmpliacionSiQuedaVacia(ServicioVacio(0, new DatosBorrarPedidoVenta { CobradoPorEnlaces = 10 }, borradas), original, ampliacion));
            // Carlos 14/12/26: un enlace pendiente que no ha seguido a las líneas (sin el pedido guardado) tampoco deja borrarla
            Assert.IsFalse(await GestorPedidosVenta.BorrarAmpliacionSiQuedaVacia(ServicioVacio(0, new DatosBorrarPedidoVenta { EnlacesPendientes = 1, ImporteEnlacesPendientes = 10 }, borradas), original, ampliacion));
            Assert.IsFalse(await GestorPedidosVenta.BorrarAmpliacionSiQuedaVacia(ServicioVacio(1, null, borradas), original, ampliacion));
            Assert.IsFalse(await GestorPedidosVenta.BorrarAmpliacionSiQuedaVacia(ServicioVacio(0, null, borradas), original, new PedidoVentaDTO { empresa = "1", numero = 0 }));
            Assert.IsFalse(await GestorPedidosVenta.BorrarAmpliacionSiQuedaVacia(ServicioVacio(0, null, borradas), original, new PedidoVentaDTO { empresa = "3", numero = 2 }));
            Assert.AreEqual(0, borradas.Count);
        }

        [TestMethod]
        public async Task BorrarCabeceraVacia_SiFallaElBorrado_NoRompeYSeQueda()
        {
            var lector = A.Fake<ILectorBorrarPedidoVenta>();
            A.CallTo(() => lector.Leer(A<string>._, A<int>._)).Returns(Task.FromResult(new DatosBorrarPedidoVenta()));
            var servicio = new ServicioBorrarPedidoVenta(A.Fake<NVEntities>(), lector)
            {
                ContarLineas = (e, n) => Task.FromResult(0),
                BorrarCabeceraVaciaEnBd = (e, n, o) => throw new InvalidOperationException("FK")
            };

            Assert.IsFalse(await servicio.BorrarCabeceraVacia("1", 2, "Prueba"));
        }

        [TestMethod]
        public void Agrupar_LosOrigenesVaciosSeBorranYElDestinoNunca()
        {
            var borradas = new List<int>();
            var lector = A.Fake<ILectorBorrarPedidoVenta>();
            A.CallTo(() => lector.Leer("1", 11)).Returns(Task.FromResult(new DatosBorrarPedidoVenta()));
            A.CallTo(() => lector.Leer("1", 12)).Returns(Task.FromResult(new DatosBorrarPedidoVenta { NumeroPrepagos = 1, ImportePrepagos = 5 }));
            var servicio = new ServicioBorrarPedidoVenta(A.Fake<NVEntities>(), lector)
            {
                ContarLineas = (e, n) => Task.FromResult(0),
                BorrarCabeceraVaciaEnBd = (e, n, o) => { borradas.Add(n); return Task.FromResult(1); }
            };

            List<int> resultado = PersistenciaMovimientoLineasSql.BorrarOrigenesVacios(servicio, "1", 10, new[] { 11, 12, 10, 11 });

            CollectionAssert.AreEqual(new List<int> { 11 }, resultado);
            CollectionAssert.AreEqual(new List<int> { 11 }, borradas);
        }

        private static DbSet<T> Crear<T>(List<T> datos) where T : class
        {
            DbSet<T> fake = A.Fake<DbSet<T>>(o => o.Implements<IQueryable<T>>().Implements<IDbAsyncEnumerable<T>>());
            A.CallTo(() => ((IDbAsyncEnumerable<T>)fake).GetAsyncEnumerator())
                .ReturnsLazily(() => new TestDbAsyncEnumerator<T>(datos.ToList().GetEnumerator()));
            A.CallTo(() => ((IQueryable<T>)fake).Provider)
                .ReturnsLazily(() => new TestDbAsyncQueryProvider<T>(datos.AsQueryable().Provider));
            A.CallTo(() => ((IQueryable<T>)fake).Expression).ReturnsLazily(() => datos.AsQueryable().Expression);
            A.CallTo(() => ((IQueryable<T>)fake).ElementType).Returns(typeof(T));
            A.CallTo(() => ((IQueryable<T>)fake).GetEnumerator()).ReturnsLazily(() => datos.ToList().GetEnumerator());
            return fake;
        }
    }
}
