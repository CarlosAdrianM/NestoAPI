using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Controllers;
using NestoAPI.Infraestructure.Exceptions;
using NestoAPI.Infraestructure.PedidosVenta;
using NestoAPI.Infraestructure.Picking.Tandas;
using NestoAPI.Models;
using NestoAPI.Models.PedidosVenta;
using NestoAPI.Models.Picking;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Security.Principal;
using System.Threading.Tasks;
using System.Web.Http.Results;

namespace NestoAPI.Tests.Infrastructure.Picking
{
    /// <summary>Picking por tandas con la lista del día, «solo online» y «Sale hoy» (30/12/26): reglas, servicio, permisos e interruptor.</summary>
    [TestClass]
    public class PickingTandasTests
    {
        private static readonly DateTime MARTES = new DateTime(2027, 1, 5);

        [TestCleanup]
        public void Apagar() => Poner(null);

        private static void Poner(string desde, bool tabla = true)
        {
            PickingTandas.LimpiarCache();
            PickingTandas.LectorValor = clave => clave == PickingTandas.CLAVE_DESDE ? desde : null;
            PickingTandas.HayTabla = () => tabla;
        }

        private static FilaListaDia Fila(int pedido, int unidades, bool urgente = false, int? grupo = null, string estado = EstadosListaDia.PENDIENTE, int? orden = null)
            => new FilaListaDia { Id = pedido, Empresa = "1", Pedido = pedido, Orden = orden ?? pedido, Unidades = unidades, Urgente = urgente, Grupo = grupo, Estado = estado };

        private static int[] Tanda(params FilaListaDia[] filas) => ReglasPickingTandas.SiguienteTanda(filas, 350).Select(f => f.Pedido).ToArray();

        // ---------- El interruptor ----------

        [TestMethod]
        public void Interruptor_SinFilaVacioIlegibleOFuturo_Apagado()
        {
            foreach (string valor in new[] { null, "", "  ", "05/01/2027", "sí", "2027-01-06" })
            {
                Assert.IsFalse(PickingTandas.EncendidoCon(valor, MARTES), valor ?? "null");
            }
            Assert.IsFalse(PickingTandas.EncendidoCon("2027-01-05", MARTES.AddDays(-1)), "El lunes 4, como siempre");
            Assert.IsTrue(PickingTandas.EncendidoCon(" 2027-01-05 ", MARTES.AddHours(11)));
            Assert.IsTrue(PickingTandas.EncendidoCon("2027-01-05", MARTES.AddDays(30)));
        }

        [TestMethod]
        public void Interruptor_SinTablaOSinPoderLeer_NoActivo()
        {
            Poner("2020-01-01", tabla: false);
            Assert.IsTrue(PickingTandas.Encendido(MARTES));
            Assert.IsFalse(PickingTandas.Activo(MARTES), "Sin la tabla, el picking de siempre");

            PickingTandas.LimpiarCache();
            PickingTandas.LectorValor = clave => throw new InvalidOperationException("sin BD");
            Assert.IsFalse(PickingTandas.Encendido(MARTES));
            Assert.AreEqual(350, PickingTandas.TopeUnidades);
        }

        [TestMethod]
        public void Parametros_TopeYFormas_PorDefectoSiNoSeEntienden()
        {
            Assert.AreEqual(350, PickingTandas.InterpretarTope("0"));
            Assert.AreEqual(350, PickingTandas.InterpretarTope("muchas"));
            Assert.AreEqual(200, PickingTandas.InterpretarTope(" 200 "));
            CollectionAssert.AreEquivalent(new[] { "WEB", "STK" }, PickingTandas.InterpretarFormas(" , ").ToList());
            CollectionAssert.AreEquivalent(new[] { "WEB", "STK", "QRU" }, PickingTandas.InterpretarFormas("WEB; STK,QRU").ToList());
        }

        // ---------- La tanda ----------

        [TestMethod]
        public void Tanda_LlenaHastaElTope_YElPrimeroQueNoCabeLaCierra()
        {
            CollectionAssert.AreEqual(new[] { 1, 2 }, Tanda(Fila(1, 200), Fila(2, 150), Fila(3, 1)), "Justo el tope cabe");
            CollectionAssert.AreEqual(new[] { 1 }, Tanda(Fila(1, 200), Fila(2, 151), Fila(3, 10)), "El 3 cabría, pero no se salta el 2");
            Assert.AreEqual(0, Tanda().Length);
        }

        [TestMethod]
        public void Tanda_ElQueSoloPasaDelTope_SaleSoloYEntero()
        {
            CollectionAssert.AreEqual(new[] { 1 }, Tanda(Fila(1, 900), Fila(2, 1)));
            CollectionAssert.AreEqual(new[] { 1 }, Tanda(Fila(1, 10), Fila(2, 900)));
        }

        [TestMethod]
        public void Tanda_UrgentesDelante_YSoloLosPendientes()
        {
            CollectionAssert.AreEqual(new[] { 9, 2 }, Tanda(Fila(1, 5, estado: EstadosListaDia.SACADO), Fila(2, 5), Fila(9, 5, urgente: true),
                Fila(3, 5, estado: EstadosListaDia.SIN_SALIR)));
        }

        [TestMethod]
        public void Tanda_ElMismoGrupo_VaJuntoONoVa()
        {
            CollectionAssert.AreEqual(new[] { 1, 3, 2 }, Tanda(Fila(1, 100, grupo: 1), Fila(2, 100), Fila(3, 100, grupo: 1)));
            CollectionAssert.AreEqual(new[] { 1 }, Tanda(Fila(1, 100), Fila(2, 200, grupo: 2), Fila(3, 100, grupo: 2)));
        }

        [TestMethod]
        public void Tanda_ElOrdenNoDependeDeComoSeLean()
        {
            FilaListaDia[] filas = Enumerable.Range(1, 40).Select(n => Fila(n, n % 7 + 1, orden: n % 5)).ToArray();

            CollectionAssert.AreEqual(Tanda(filas), Tanda(filas.Reverse().ToArray()));
        }

        // ---------- La lista y «online» ----------

        [TestMethod]
        public void ConstruirLista_PorLaLineaMasAntigua_ConLasUnidadesQueSalen()
        {
            PedidoPicking Pedido(int id, params int[] horas) => new PedidoPicking
            {
                Empresa = "1  ",
                Id = id,
                Lineas = horas.Select((h, i) => new LineaPedidoPicking { Id = id * 10 + i, TipoLinea = 1, Producto = "A", Cantidad = 5, CantidadReservada = 3, FechaModificacion = MARTES.AddHours(-h) }).ToList()
            };

            List<PedidoParaLista> lista = ReglasPickingTandas.ConstruirLista(new[] { Pedido(1, 5), Pedido(2, 1, 9), Pedido(3, 7) });

            CollectionAssert.AreEqual(new[] { 2, 3, 1 }, lista.Select(p => p.Pedido).ToArray());
            CollectionAssert.AreEqual(new[] { 1, 2, 3 }, lista.Select(p => p.Orden).ToArray());
            Assert.AreEqual(6, lista[0].Unidades, "Lo reservado, no lo pedido");
            Assert.AreEqual("1", lista[0].Empresa);
        }

        [TestMethod]
        public void EsOnline_TodasLasLineasVivasDeProducto()
        {
            LinPedidoVta Linea(string forma, short estado = 1, byte tipo = 1) => new LinPedidoVta { Forma_Venta = forma, Estado = estado, TipoLinea = tipo };
            HashSet<string> online = PickingTandas.InterpretarFormas(null);

            Assert.IsTrue(ReglasPickingTandas.EsOnline(new[] { Linea("WEB"), Linea("STK "), Linea("VAR", tipo: 2) }, online), "Los portes no cuentan");
            Assert.IsTrue(ReglasPickingTandas.EsOnline(new[] { Linea("WEB"), Linea("VAR", estado: 4) }, online), "Lo ya facturado no cuenta");
            Assert.IsFalse(ReglasPickingTandas.EsOnline(new[] { Linea("WEB"), Linea("VAR") }, online), "Mezclado");
            Assert.IsFalse(ReglasPickingTandas.EsOnline(new[] { Linea("WEB"), Linea(null) }, online));
            Assert.IsFalse(ReglasPickingTandas.EsOnline(new LinPedidoVta[0], online));
        }

        [TestMethod]
        public void ModoPorDefecto_OnlineSalvoConListaPendienteTrasElCorte()
        {
            var pendiente = new[] { Fila(1, 1) };
            Assert.AreEqual("General", ReglasPickingTandas.ModoPorDefecto(false, true, pendiente));
            Assert.AreEqual("SoloOnline", ReglasPickingTandas.ModoPorDefecto(true, false, pendiente));
            Assert.AreEqual("SiguienteTanda", ReglasPickingTandas.ModoPorDefecto(true, true, pendiente));
            Assert.AreEqual("SoloOnline", ReglasPickingTandas.ModoPorDefecto(true, true, new[] { Fila(1, 1, estado: EstadosListaDia.SACADO) }));
        }

        // ---------- El servicio (lo que toca SQL de verdad, en PickingTandasLocalDbTests) ----------

        private static IRepositorioPickingListaDia Repositorio(List<FilaListaDia> filas)
        {
            var repositorio = A.Fake<IRepositorioPickingListaDia>();
            void Estado(IEnumerable<int> ids, string estado)
            {
                foreach (FilaListaDia f in filas.Where(f => ids.Contains(f.Id)))
                {
                    f.Estado = estado;
                }
            }
            A.CallTo(() => repositorio.Leer(A<DateTime>._)).ReturnsLazily(() => filas.ToList());
            A.CallTo(() => repositorio.MarcarEnTanda(A<IEnumerable<int>>._, A<int>._, A<DateTime>._)).Invokes((IEnumerable<int> ids, int tanda, DateTime d) =>
            {
                Estado(ids, EstadosListaDia.EN_TANDA);
                filas.Where(f => ids.Contains(f.Id)).ToList().ForEach(f => f.Tanda = tanda);
            });
            A.CallTo(() => repositorio.DevolverAPendiente(A<IEnumerable<int>>._)).Invokes((IEnumerable<int> ids) => Estado(ids, EstadosListaDia.PENDIENTE));
            A.CallTo(() => repositorio.MarcarSacados(A<IEnumerable<int>>._, A<int>._)).Invokes((IEnumerable<int> ids, int p) => Estado(ids.ToList(), EstadosListaDia.SACADO));
            A.CallTo(() => repositorio.MarcarSinSalir(A<int>._, A<string>._)).Invokes((int id, string m) => Estado(new[] { id }, EstadosListaDia.SIN_SALIR));
            return repositorio;
        }

        private static IEjecutorPickingTandas Ejecutor(Func<List<ClavePedido>, PickingDeTanda> sacar)
        {
            var ejecutor = A.Fake<IEjecutorPickingTandas>();
            A.CallTo(() => ejecutor.EnExclusiva(A<Action>._)).Invokes((Action a) => a());
            A.CallTo(() => ejecutor.Sacar(A<List<ClavePedido>>._, A<DateTime>._, A<string>._)).ReturnsLazily((List<ClavePedido> p, DateTime d, string u) => sacar(p));
            return ejecutor;
        }

        private static PickingDeTanda Salen(IEnumerable<ClavePedido> pedidos)
            => new PickingDeTanda { Picking = 77, Pedidos = pedidos.Select(p => new PedidoPicking { Empresa = p.Empresa, Id = p.Pedido, Lineas = new List<LineaPedidoPicking>() }).ToList() };

        [TestMethod]
        public void SiguienteTanda_DosSeguidas_NoRepitenYLuegoNadaPendiente()
        {
            var filas = new List<FilaListaDia> { Fila(1, 300), Fila(2, 100), Fila(3, 100) };
            var servicio = new ServicioPickingTandas(Repositorio(filas), Ejecutor(Salen), () => MARTES.AddHours(12));

            CollectionAssert.AreEqual(new[] { 1 }, servicio.SiguienteTanda("u").Pedidos.Select(p => p.Id).ToArray());
            ResultadoSiguienteTandaDTO segunda = servicio.SiguienteTanda("u");
            CollectionAssert.AreEqual(new[] { 2, 3 }, segunda.Pedidos.Select(p => p.Id).ToArray());
            Assert.AreEqual(2, segunda.Tanda);
            ResultadoSiguienteTandaDTO tercera = servicio.SiguienteTanda("u");
            Assert.AreEqual(0, tercera.Pedidos.Count);
            Assert.AreEqual("No queda nada del picking de hoy.", tercera.Texto);
        }

        [TestMethod]
        public void SiguienteTanda_SiDeUnaNoSaleNada_QuedaConSuMotivoYPruebaLaSiguiente()
        {
            var filas = new List<FilaListaDia> { Fila(1, 300), Fila(2, 100) };
            var servicio = new ServicioPickingTandas(Repositorio(filas), Ejecutor(p => p[0].Pedido == 1
                ? new PickingDeTanda { Motivos = new Dictionary<ClavePedido, string> { [p[0]] = "Retenido" } }
                : Salen(p)), () => MARTES.AddHours(12));

            ResultadoSiguienteTandaDTO r = servicio.SiguienteTanda("u");

            Assert.AreEqual(2, r.Pedidos.Single().Id);
            Assert.AreEqual("Retenido", r.SinSalir.Single().Motivo);
            Assert.AreEqual(EstadosListaDia.SIN_SALIR, filas[0].Estado);
        }

        [TestMethod]
        public void SiguienteTanda_SiElPickingFalla_LosPedidosVuelvenAPendientes()
        {
            var filas = new List<FilaListaDia> { Fila(1, 300) };
            var servicio = new ServicioPickingTandas(Repositorio(filas), Ejecutor(p => throw new InvalidOperationException("ubicación")), () => MARTES);

            _ = Assert.ThrowsException<InvalidOperationException>(() => servicio.SiguienteTanda("u"));
            Assert.AreEqual(EstadosListaDia.PENDIENTE, filas[0].Estado);
        }

        [TestMethod]
        public void Cierre_ConLaListaYaCongelada_NoDecideOtraVez()
        {
            var ejecutor = Ejecutor(Salen);
            IRepositorioPickingListaDia repositorio = Repositorio(new List<FilaListaDia> { Fila(1, 10) });

            _ = new ServicioPickingTandas(repositorio, ejecutor, () => MARTES).Cierre("u");

            A.CallTo(() => ejecutor.Decidir(A<DateTime>._, A<string>._)).MustNotHaveHappened();
            A.CallTo(() => repositorio.Congelar(A<DateTime>._, A<IList<PedidoParaLista>>._, A<string>._, A<DateTime>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public void SinParametros_ConListaPendienteLaTanda_YSinEllaSoloOnline()
        {
            var filas = new List<FilaListaDia> { Fila(1, 10) };
            var ejecutor = Ejecutor(Salen);
            A.CallTo(() => ejecutor.SoloOnline(A<ICollection<string>>._, A<string>._)).Returns(new List<PedidoPicking> { new PedidoPicking { Id = 99 } });
            var servicio = new ServicioPickingTandas(Repositorio(filas), ejecutor, () => MARTES);

            Assert.AreEqual(1, servicio.SinParametros("u").Single().Id);
            Assert.AreEqual(99, servicio.SinParametros("u").Single().Id);
        }

        // ---------- «Sale hoy (urgente)» ----------

        private static IPrincipal Usuario(params string[] grupos) => new GenericPrincipal(new GenericIdentity("alguien"), grupos);

        [TestMethod]
        public void SaleHoy_SoloAlmacenDireccionEInformatica()
        {
            Assert.IsTrue(PickingTandasController.PuedeMarcar(Usuario(Constantes.GruposSeguridad.ALMACEN)));
            Assert.IsTrue(PickingTandasController.PuedeMarcar(Usuario(Constantes.GruposSeguridad.DIRECCION)));
            Assert.IsTrue(PickingTandasController.PuedeMarcar(Usuario(Constantes.GruposSeguridad.INFORMATICA)));
            Assert.IsFalse(PickingTandasController.PuedeMarcar(Usuario(Constantes.GruposSeguridad.ADMINISTRACION, Constantes.GruposSeguridad.COMPRAS)));
            Assert.IsFalse(PickingTandasController.PuedeMarcar(null));

            var controller = new PickingTandasController { User = Usuario("Vendedores"), CrearServicio = () => throw new AssertFailedException("No debe llegar") };
            controller.Request = new System.Net.Http.HttpRequestMessage();
            controller.Configuration = new System.Web.Http.HttpConfiguration();
            Assert.AreEqual(HttpStatusCode.Forbidden, controller.PostSaleHoy("1", 5).ExecuteAsync(default).Result.StatusCode);
        }

        [TestMethod]
        public void SaleHoy_ApagadoOSinNadaPendiente_NoTocaNada()
        {
            var repositorio = A.Fake<IRepositorioPickingListaDia>();
            A.CallTo(() => repositorio.LeerPedido("1", 5, MARTES)).Returns(new PedidoSaleHoy { Empresa = "1", Pedido = 5 });
            var servicio = new ServicioPickingTandas(repositorio, A.Fake<IEjecutorPickingTandas>(), () => MARTES);

            Assert.AreEqual(HttpStatusCode.Conflict, Assert.ThrowsException<NestoBusinessException>(() => servicio.SaleHoy("1", 5, "u")).StatusCode);
            Poner("2027-01-05");
            Assert.AreEqual(HttpStatusCode.BadRequest, Assert.ThrowsException<NestoBusinessException>(() => servicio.SaleHoy("1", 5, "u")).StatusCode);
            A.CallTo(() => repositorio.SaleHoy(null, default, null, default, null)).WithAnyArguments().MustNotHaveHappened();
        }

        // ---------- Apagado, como siempre ----------

        [TestMethod]
        public void Apagado_NiListaNiTandaNiMarca()
        {
            Poner(null);
            var repositorio = A.Fake<IRepositorioPickingListaDia>();
            var servicio = new ServicioPickingTandas(repositorio, A.Fake<IEjecutorPickingTandas>());

            ListaDiaPickingDTO lista = servicio.Lista();

            Assert.AreEqual("General", lista.ModoPorDefecto);
            Assert.IsFalse(lista.Encendido);
            Func<IRepositorioPickingListaDia> crear = MarcaPickingListaDia.CrearRepositorio;
            try
            {
                MarcaPickingListaDia.CrearRepositorio = () => repositorio;
                MarcaPickingListaDia.PickingGrabado(new[] { new PedidoPicking { Empresa = "1", Id = 1 } }, 5);
                A.CallTo(repositorio).MustNotHaveHappened();
                Poner("2020-01-01");
                MarcaPickingListaDia.PickingGrabado(new[] { new PedidoPicking { Empresa = "1", Id = 1 } }, 5);
                A.CallTo(() => repositorio.MarcarSacadosPorPedido(DateTime.Today, A<IEnumerable<ClavePedido>>._, 5, A<DateTime>._)).MustHaveHappenedOnceExactly();
            }
            finally
            {
                MarcaPickingListaDia.CrearRepositorio = crear;
            }
        }

        // ---------- El aviso al crear un pedido ----------

        private static PedidoVentaDTO PedidoNuevo(string almacen = "ALG", string cliente = "15191")
        {
            var pedido = new PedidoVentaDTO { empresa = "1", numero = 10, cliente = cliente, contacto = "0" };
            pedido.Lineas.Add(new LineaPedidoVentaDTO { tipoLinea = 1, Producto = "A", Cantidad = 1, almacen = almacen, estado = 1 });
            return pedido;
        }

        [TestMethod]
        public async Task AvisoEnvioTramitadoHoy_SuTexto_YSoloEncendido()
        {
            Assert.IsNull(await AvisoEnvioTramitadoHoy.Calcular(PedidoNuevo(), MARTES, () => throw new AssertFailedException("Apagado no lee nada")));
            Poner("2027-01-05");

            AvisoPedidoDTO aviso = await AvisoEnvioTramitadoHoy.Calcular(PedidoNuevo(), MARTES, () => Task.FromResult<int?>(934000));

            Assert.AreEqual("Este cliente ya tiene hoy un envío tramitado a la agencia (pedido 934000). Si este pedido no cabe en el mismo bulto, " +
                "saldrá en un envío independiente con coste extra.", aviso.Mensaje);
            Assert.IsNull(await AvisoEnvioTramitadoHoy.Calcular(PedidoNuevo(), MARTES, () => Task.FromResult<int?>(null)));
            Assert.IsNull(await AvisoEnvioTramitadoHoy.Calcular(PedidoNuevo(), MARTES, () => throw new InvalidOperationException("tiempo agotado")), "Nunca impide guardar");
        }

        [TestMethod]
        public void AvisoEnvioTramitadoHoy_NoSeMiraEnTiendasGenericosPresupuestosNiSeparados()
        {
            Assert.IsTrue(AvisoEnvioTramitadoHoy.HayQueMirar(PedidoNuevo("alg ")));
            Assert.IsFalse(AvisoEnvioTramitadoHoy.HayQueMirar(PedidoNuevo("REI")));
            Assert.IsFalse(AvisoEnvioTramitadoHoy.HayQueMirar(PedidoNuevo(cliente: Constantes.ClientesEspeciales.AMAZON)));
            PedidoVentaDTO separado = PedidoNuevo();
            separado.SeparadoDelPedido = 9;
            Assert.IsFalse(AvisoEnvioTramitadoHoy.HayQueMirar(separado));
            PedidoVentaDTO presupuesto = PedidoNuevo();
            presupuesto.Lineas.First().estado = Constantes.EstadosLineaVenta.PRESUPUESTO;
            Assert.IsFalse(AvisoEnvioTramitadoHoy.HayQueMirar(presupuesto));
        }

        [TestMethod]
        public void CorreoDeLaTanda_LlevaElTexto()
        {
            string cuerpo = AvisadorPickingAutomatico.CuerpoTanda("Tanda 1 de la lista de hoy: 2 pedidos", MARTES.AddHours(11));

            StringAssert.Contains(cuerpo, "05/01/2027 11:00");
            StringAssert.Contains(cuerpo, "Tanda 1 de la lista de hoy: 2 pedidos");
        }
    }
}
