using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Controllers;
using NestoAPI.Infraestructure;
using NestoAPI.Infraestructure.PedidosVenta;
using NestoAPI.Infraestructure.Stocks;
using NestoAPI.Models;
using NestoAPI.Models.PedidosVenta;
using NestoAPI.Models.Picking;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Principal;
using System.Threading.Tasks;
using System.Web.Http.Results;

namespace NestoAPI.Tests.Infrastructure.PedidosVenta
{
    /// <summary>
    /// Incidencia 1750 (Lidia, Carlos 22/12/26), corte 1: dos pedidos de Algete del mismo producto y UNA unidad fuera de Algete (en una tienda). El
    /// motor de fechas se la prometía a los dos (o a ninguno), porque restaba lo pendiente de TODOS sin orden; el picking la da al más antiguo.
    /// Con la adjudicación por antigüedad, la del más antiguo. Y el gemelo de compras: dos pedidos esperando una compra de 1.
    /// </summary>
    [TestClass]
    public class AdjudicacionPorAntiguedadFechaEntregaTests
    {
        // Martes 13/10/2026 a las 10:30 (antes del corte de las 11:00).
        private static readonly DateTime AHORA = new DateTime(2026, 10, 13, 10, 30, 0);
        private static readonly DateTime T1 = new DateTime(2026, 10, 1, 9, 0, 0);
        private static readonly DateTime T2 = new DateTime(2026, 10, 2, 9, 0, 0);
        private const int PEDIDO_A = 933001;
        private const int PEDIDO_B = 933002;

        private ILectorRepartoStock lector;
        private List<StockProducto> stocks;
        private List<LineaPedidoPicking> pendientes;

        [TestInitialize]
        public void Preparar()
        {
            ServicioFechaEntregaAgencia.OlvidarAvisos();
            lector = A.Fake<ILectorRepartoStock>();
            stocks = new List<StockProducto>();
            pendientes = new List<LineaPedidoPicking>
            {
                Pendiente(PEDIDO_A, 1, 1, T1),
                Pendiente(PEDIDO_B, 2, 1, T2)
            };
            A.CallTo(() => lector.LeerStocks(A<IEnumerable<string>>._)).ReturnsLazily(() => stocks.Select(s => s.Clonar()).ToList());
            A.CallTo(() => lector.LeerLineasPendientes(A<IEnumerable<string>>._)).ReturnsLazily(() => pendientes
                .Select(l => Pendiente(l.NumeroPedido, l.Id, l.Cantidad, l.FechaModificacion, l.Almacen))
                .OrderBy(l => l.FechaModificacion).ThenBy(l => l.Id)
                .ToList());
        }

        private static LineaPedidoPicking Pendiente(int pedido, int id, int cantidad, DateTime fecha, string almacen = "ALG") => new LineaPedidoPicking
        {
            Id = id,
            Empresa = "1",
            NumeroPedido = pedido,
            TipoLinea = Constantes.TiposLineaVenta.PRODUCTO,
            Producto = "X",
            Almacen = almacen,
            Cantidad = cantidad,
            FechaModificacion = fecha
        };

        private AdjudicacionLineaStock AdjudicarLinea(int pedido, int id, DateTime fecha)
        {
            return new RepartoStockPorAntiguedad(lector).Adjudicar("1", pedido,
                new List<LineaRepartoStock> { new LineaRepartoStock { Id = id, Producto = "X", Almacen = "ALG", Cantidad = 1, FechaModificacion = fecha } },
                AHORA).Single();
        }

        // ---------- El núcleo con la lectura del picking ----------

        [TestMethod]
        public void Adjudicar_1750_LaUnidadDeLaTiendaEsDelMasAntiguo()
        {
            stocks.Add(new StockProducto { Producto = "X", StockDisponible = 0, StockTienda = 1 });

            AdjudicacionLineaStock a = AdjudicarLinea(PEDIDO_A, 1, T1);
            AdjudicacionLineaStock b = AdjudicarLinea(PEDIDO_B, 2, T2);

            Assert.AreEqual(0, a.EnAlgete);
            Assert.AreEqual(1, a.FueraDeAlgete, "Al más antiguo le corresponde la de la tienda");
            Assert.AreEqual(0, a.DeudaAnteriores);
            Assert.AreEqual(0, b.FueraDeAlgete, "Al posterior ya no le queda nada");
            Assert.AreEqual(0, b.DeudaAnteriores, "Lo que necesita el anterior lo cubre la tienda");
        }

        [TestMethod]
        public void Adjudicar_GemeloCompras_ElPosteriorTieneDeudaDelAnterior()
        {
            stocks.Add(new StockProducto { Producto = "X" });

            Assert.AreEqual(0, AdjudicarLinea(PEDIDO_A, 1, T1).DeudaAnteriores);
            Assert.AreEqual(1, AdjudicarLinea(PEDIDO_B, 2, T2).DeudaAnteriores, "Lo primero que llegue del proveedor es del anterior");
        }

        [TestMethod]
        public void UnidadesReservadas_EsLaMismaQueAdjudicarEnAlgete()
        {
            stocks.Add(new StockProducto { Producto = "X", StockDisponible = 1, StockTienda = 3 });
            var reparto = new RepartoStockPorAntiguedad(lector);
            var lineas = new List<LineaRepartoStock> { new LineaRepartoStock { Id = 2, Producto = "X", Almacen = "ALG", Cantidad = 1, FechaModificacion = T2 } };

            CollectionAssert.AreEqual(reparto.Adjudicar("1", PEDIDO_B, lineas, AHORA).Select(a => a.EnAlgete).ToArray(),
                reparto.UnidadesReservadas("1", PEDIDO_B, lineas, AHORA));
        }

        // ---------- El repartidor del motor de fechas ----------

        /// <summary>Los datos de la sombra para un pedido: una unidad en Reina y la otra línea pendiente (la del otro pedido) en Algete.</summary>
        private static DatosSombraModoServicio DatosConUnaEnReina(int pendienteRecibir = 0)
        {
            var datos = new DatosSombraModoServicio();
            ResumenStocksProductos.Sumar(datos.Resumen.StockAlmacen, ResumenStocksProductos.Clave("X", "REI"), pendienteRecibir > 0 ? 0 : 1);
            ResumenStocksProductos.Sumar(datos.Resumen.StockSedes, ResumenStocksProductos.Clave("X"), pendienteRecibir > 0 ? 0 : 1);
            ResumenStocksProductos.Sumar(datos.Resumen.PendienteEntregarAlmacen, ResumenStocksProductos.Clave("X", "ALG"), 1);
            ResumenStocksProductos.Sumar(datos.Resumen.PendienteEntregarTotal, ResumenStocksProductos.Clave("X"), 1);
            if (pendienteRecibir > 0)
            {
                datos.PendienteRecibir[ResumenStocksProductos.Clave("X", "ALG")] = pendienteRecibir;
                datos.FechaPrevista[ResumenStocksProductos.Clave("X", "ALG")] = AHORA.Date.AddDays(3);
                datos.PedidoCompraPrevisto[ResumenStocksProductos.Clave("X", "ALG")] = 221050;
            }
            return datos;
        }

        private static LineaFechaEntregaAgencia Repartir(DatosSombraModoServicio datos, AdjudicacionLineaStock adjudicacion)
        {
            var linea = new LineaPedidoFechaEntregaAgencia { Producto = "X", Almacen = "ALG", Cantidad = 1, BaseImponible = 10 };
            var enAlgete = new Dictionary<LineaPedidoFechaEntregaAgencia, int> { [linea] = adjudicacion?.EnAlgete ?? 0 };
            Dictionary<LineaPedidoFechaEntregaAgencia, AdjudicacionLineaStock> adjudicadas = adjudicacion == null
                ? null
                : new Dictionary<LineaPedidoFechaEntregaAgencia, AdjudicacionLineaStock> { [linea] = adjudicacion };
            return RepartidorStockFechaEntregaAgencia.Repartir(new[] { linea }, datos, new[] { "REI", "ALC" }, AHORA.Date, enAlgete, adjudicadas).Single();
        }

        [TestMethod]
        public void Repartir_1750_SinAdjudicacion_ComoAntes_NingunoCuentaConLaTienda()
        {
            LineaFechaEntregaAgencia linea = Repartir(DatosConUnaEnReina(), null);

            Assert.AreEqual(0, linea.EnTiendas.Values.Sum(), "La regla de antes resta lo pendiente de todos: 1 − 1 = 0");
            Assert.IsNull(linea.MotivoSinFecha);
        }

        [TestMethod]
        public void Repartir_1750_ConAdjudicacion_ElAntiguoDeReinaYElPosteriorSinFechaPorLosAnteriores()
        {
            stocks.Add(new StockProducto { Producto = "X", StockTienda = 1 });

            LineaFechaEntregaAgencia a = Repartir(DatosConUnaEnReina(), AdjudicarLinea(PEDIDO_A, 1, T1));
            LineaFechaEntregaAgencia b = Repartir(DatosConUnaEnReina(), AdjudicarLinea(PEDIDO_B, 2, T2));

            Assert.AreEqual(1, a.EnTiendas.TryGetValue("REI", out int deReina) ? deReina : 0, "La unidad de Reina es del más antiguo");
            Assert.AreEqual(0, CertezaFechaEntrega.SinStock(a));
            Assert.AreEqual(0, b.EnTiendas.Values.Sum());
            Assert.AreEqual(1, CertezaFechaEntrega.SinStock(b));
            Assert.AreEqual(RepartidorStockFechaEntregaAgencia.MOTIVO_PARA_PEDIDOS_ANTERIORES, b.MotivoSinFecha);
        }

        [TestMethod]
        public void Repartir_GemeloCompras_SinAdjudicacion_NingunoCuentaConLaCompra()
        {
            LineaFechaEntregaAgencia linea = Repartir(DatosConUnaEnReina(pendienteRecibir: 1), null);

            Assert.AreEqual(0, linea.DelProveedor, "La regla de antes: −1 de disponible se come la compra de 1, también al más antiguo");
        }

        [TestMethod]
        public void Repartir_GemeloCompras_ConAdjudicacion_LaCompraEsDelMasAntiguo()
        {
            stocks.Add(new StockProducto { Producto = "X" });

            LineaFechaEntregaAgencia a = Repartir(DatosConUnaEnReina(pendienteRecibir: 1), AdjudicarLinea(PEDIDO_A, 1, T1));
            LineaFechaEntregaAgencia b = Repartir(DatosConUnaEnReina(pendienteRecibir: 1), AdjudicarLinea(PEDIDO_B, 2, T2));

            Assert.AreEqual(1, a.DelProveedor);
            Assert.AreEqual(221050, a.PedidoProveedor);
            Assert.AreEqual(0, b.DelProveedor);
            Assert.AreEqual(RepartidorStockFechaEntregaAgencia.MOTIVO_PARA_PEDIDOS_ANTERIORES, b.MotivoSinFecha);
        }

        // ---------- De punta a punta, con el interruptor ----------

        private ServicioFechaEntregaAgencia Servicio(ModoAdjudicacionPorAntiguedad? modo, List<FilaSombraAdjudicacionDTO> apuntadas)
        {
            IRepositorioFechaEntregaAgencia repositorio = A.Fake<IRepositorioFechaEntregaAgencia>();
            A.CallTo(() => repositorio.LeerCalendario(A<string>._)).Returns(Task.FromResult(new List<ReposicionCalendario>()));
            A.CallTo(() => repositorio.LeerHoraCorte(A<string>._)).Returns(new TimeSpan(11, 0, 0));
            A.CallTo(() => repositorio.LeerStock(A<string>._, A<int?>._, A<IEnumerable<string>>._)).ReturnsLazily(() => DatosConUnaEnReina());
            foreach (LineaPedidoPicking pendiente in pendientes)
            {
                A.CallTo(() => repositorio.LeerPedido("1", pendiente.NumeroPedido)).Returns(Task.FromResult(new PedidoFechaEntregaAgencia
                {
                    Empresa = "1",
                    Numero = pendiente.NumeroPedido,
                    Ruta = "FW",
                    ModoServicio = 1,
                    ServirJunto = true,
                    Lineas = new List<LineaPedidoFechaEntregaAgencia>
                    {
                        new LineaPedidoFechaEntregaAgencia
                        {
                            Id = pendiente.Id, Producto = "X", Almacen = "ALG", Cantidad = 1, BaseImponible = 10, FechaModificacion = pendiente.FechaModificacion
                        }
                    }
                }));
            }
            return new ServicioFechaEntregaAgencia(repositorio, () => AHORA, (d, _) => d.DayOfWeek == DayOfWeek.Saturday || d.DayOfWeek == DayOfWeek.Sunday,
                _ => { }, repartoStock: new RepartoStockPorAntiguedad(lector),
                modoAdjudicacion: modo.HasValue ? () => modo.Value : (Func<ModoAdjudicacionPorAntiguedad>)null,
                apuntarSombraAdjudicacion: apuntadas.Add);
        }

        private static List<string> Origenes(FechaEntregaAgenciaDTO fecha) =>
            (fecha?.Desglose ?? new List<PartidaFechaEntregaAgenciaDTO>()).Select(p => p.Origen).Distinct().ToList();

        [TestMethod]
        public async Task Servicio_1750_Apagado_ComoAntesYNoApuntaNada()
        {
            stocks.Add(new StockProducto { Producto = "X", StockTienda = 1 });
            var apuntadas = new List<FilaSombraAdjudicacionDTO>();

            FechaEntregaAgenciaDTO a = await Servicio(ModoAdjudicacionPorAntiguedad.Apagado, apuntadas).CalcularPedido("1", PEDIDO_A);

            CollectionAssert.DoesNotContain(Origenes(a), PartidaFechaEntregaAgenciaDTO.ORIGEN_TIENDA);
            Assert.AreEqual(0, apuntadas.Count);
        }

        [TestMethod]
        public async Task Servicio_1750_Sombra_ElUsuarioVeLoDeAntesYSeApuntaLaDiferencia()
        {
            stocks.Add(new StockProducto { Producto = "X", StockTienda = 1 });
            var apuntadas = new List<FilaSombraAdjudicacionDTO>();
            FechaEntregaAgenciaDTO antes = await Servicio(null, new List<FilaSombraAdjudicacionDTO>()).CalcularPedido("1", PEDIDO_A);

            FechaEntregaAgenciaDTO a = await Servicio(ModoAdjudicacionPorAntiguedad.Sombra, apuntadas).CalcularPedido("1", PEDIDO_A);

            Assert.AreEqual(antes.FechaEntregaAgencia, a.FechaEntregaAgencia);
            Assert.AreEqual(antes.Motivo, a.Motivo);
            CollectionAssert.AreEqual(Origenes(antes), Origenes(a));
            FilaSombraAdjudicacionDTO fila = apuntadas.Single();
            Assert.AreEqual(PEDIDO_A, fila.Pedido);
            Assert.AreEqual("Sombra", fila.Modo);
            Assert.AreEqual("X", fila.Productos);
            StringAssert.Contains(fila.Diferencias, "tiendas 0 → REI 1");
            Assert.AreEqual(antes.FechaEntregaAgencia?.Date, fila.FechaAntes);
            Assert.IsFalse(string.IsNullOrEmpty(fila.Huella));
        }

        [TestMethod]
        public async Task Servicio_1750_Encendido_ElAntiguoDeLaTiendaYElPosteriorNo()
        {
            stocks.Add(new StockProducto { Producto = "X", StockTienda = 1 });
            var apuntadas = new List<FilaSombraAdjudicacionDTO>();

            FechaEntregaAgenciaDTO a = await Servicio(ModoAdjudicacionPorAntiguedad.Encendido, apuntadas).CalcularPedido("1", PEDIDO_A);
            FechaEntregaAgenciaDTO b = await Servicio(ModoAdjudicacionPorAntiguedad.Encendido, apuntadas).CalcularPedido("1", PEDIDO_B);

            CollectionAssert.Contains(Origenes(a), PartidaFechaEntregaAgenciaDTO.ORIGEN_TIENDA, "A (el más antiguo) la tiene en Reina");
            CollectionAssert.DoesNotContain(Origenes(b), PartidaFechaEntregaAgenciaDTO.ORIGEN_TIENDA, "B (el posterior) no");
            PartidaFechaEntregaAgenciaDTO sinStock = b.Desglose.Single(p => p.Origen == PartidaFechaEntregaAgenciaDTO.ORIGEN_SIN_STOCK);
            Assert.AreEqual(RepartidorStockFechaEntregaAgencia.MOTIVO_PARA_PEDIDOS_ANTERIORES, sinStock.MotivoSinFecha);
            Assert.IsTrue(apuntadas.All(f => f.Modo == "Encendido"));
        }

        [TestMethod]
        public async Task Servicio_SinNumeroDePedido_NoSeApunta()
        {
            stocks.Add(new StockProducto { Producto = "X", StockTienda = 1 });
            var apuntadas = new List<FilaSombraAdjudicacionDTO>();

            _ = await Servicio(ModoAdjudicacionPorAntiguedad.Sombra, apuntadas).CalcularPlantilla(new PedidoVentaDTO
            {
                empresa = "1",
                ruta = "FW",
                Lineas = new List<LineaPedidoVentaDTO> { new LineaPedidoVentaDTO { Producto = "X", almacen = "ALG", Cantidad = 1, PrecioUnitario = 10 } }
            });

            Assert.AreEqual(0, apuntadas.Count, "La plantilla de un pedido nuevo no se apunta: solo pedidos grabados");
        }

        // ---------- Textos ----------

        [TestMethod]
        public void Textos_ParaPedidosAnteriores_NoDiceQueNoHayStock()
        {
            var partida = new PartidaFechaEntregaAgenciaDTO
            {
                Origen = PartidaFechaEntregaAgenciaDTO.ORIGEN_SIN_STOCK,
                MotivoSinFecha = RepartidorStockFechaEntregaAgencia.MOTIVO_PARA_PEDIDOS_ANTERIORES
            };

            Assert.AreEqual("lo que hay y lo que viene ya es para pedidos anteriores, sin fecha", TextosPromesaRiesgo.FraseLarga(partida, false, AHORA));
            Assert.AreEqual("para pedidos anteriores, sin fecha", TextosPromesaRiesgo.FraseCorta(partida, false, AHORA));
        }

        // ---------- Propiedad del núcleo ----------

        /// <summary>
        /// Para cualquier montón, entradas y líneas: lo adjudicado del montón nunca supera el montón, lo de las entradas nunca las supera, ninguna
        /// línea recibe algo mientras una anterior se queda corta, y el resultado no depende del orden en que lleguen las líneas.
        /// </summary>
        [TestMethod]
        public void Propiedad_NuncaMasDeLoQueHayYPorOrdenEstable()
        {
            var azar = new Random(1750);
            for (int caso = 0; caso < 500; caso++)
            {
                int pool = azar.Next(0, 8);
                int entradas = azar.Next(0, 6);
                List<LineaPedidoPicking> lineas = Enumerable.Range(1, azar.Next(1, 8))
                    .Select(i => Pendiente(900 + i, azar.Next(1, 1000), azar.Next(1, 4), T1.AddHours(azar.Next(0, 4))))
                    .GroupBy(l => l.Id).Select(g => g.First())
                    .ToList();

                Dictionary<int, (int DelPool, int DeEntradas)> Adjudicar(IEnumerable<LineaPedidoPicking> entrada)
                {
                    List<LineaPedidoPicking> todas = entrada.ToList();
                    return todas.ToDictionary(l => l.Id, l =>
                    {
                        int delante = AdjudicacionPorAntiguedad.Delante(l, todas);
                        int delPool = AdjudicacionPorAntiguedad.MeCorrespondeDelPool(l.Cantidad, pool, delante);
                        int deuda = AdjudicacionPorAntiguedad.DeudaAnteriores(pool, delante);
                        return (delPool, Math.Min(l.Cantidad - delPool, Math.Max(0, entradas - deuda)));
                    });
                }

                Dictionary<int, (int DelPool, int DeEntradas)> resultado = Adjudicar(lineas);
                Assert.IsTrue(resultado.Values.Sum(r => r.DelPool) <= pool, $"Caso {caso}: más del montón");
                Assert.IsTrue(resultado.Values.Sum(r => r.DeEntradas) <= entradas, $"Caso {caso}: más de las entradas");
                Assert.AreEqual(Math.Min(pool + entradas, lineas.Sum(l => l.Cantidad)), resultado.Values.Sum(r => r.DelPool + r.DeEntradas),
                    $"Caso {caso}: se reparte todo lo que hay mientras alguien lo necesite");

                List<LineaPedidoPicking> enOrden = AdjudicacionPorAntiguedad.Ordenar(lineas).ToList();
                for (int i = 0; i < enOrden.Count; i++)
                {
                    int recibe = resultado[enOrden[i].Id].DelPool + resultado[enOrden[i].Id].DeEntradas;
                    bool algunaAnteriorCorta = enOrden.Take(i).Any(o => resultado[o.Id].DelPool + resultado[o.Id].DeEntradas < o.Cantidad);
                    Assert.IsFalse(algunaAnteriorCorta && recibe > 0, $"Caso {caso}: una posterior recibe mientras una anterior se queda corta");
                }

                Dictionary<int, (int DelPool, int DeEntradas)> barajado = Adjudicar(lineas.OrderBy(_ => azar.Next()));
                CollectionAssert.AreEquivalent(resultado.ToList(), barajado.ToList(), $"Caso {caso}: depende del orden de entrada");
            }
        }

        // ---------- El GET de la sombra ----------

        [TestMethod]
        public async Task GetSombra_SoloDireccionEInformatica()
        {
            var controlador = new FechasEntregaAdjudicacionSombraController(A.Fake<IRepositorioSombraAdjudicacion>(), () => ModoAdjudicacionPorAntiguedad.Sombra)
            {
                User = new GenericPrincipal(new GenericIdentity("vendedora"), new[] { "Ventas" })
            };

            var respuesta = await controlador.GetSombra() as NegotiatedContentResult<string>;

            Assert.IsNotNull(respuesta);
            Assert.AreEqual(System.Net.HttpStatusCode.Forbidden, respuesta.StatusCode);
        }

        [TestMethod]
        public async Task GetSombra_SinTabla_VacioYLoDice()
        {
            IRepositorioSombraAdjudicacion repositorio = A.Fake<IRepositorioSombraAdjudicacion>();
            A.CallTo(() => repositorio.TablaDisponible()).Returns(false);
            var controlador = new FechasEntregaAdjudicacionSombraController(repositorio, () => ModoAdjudicacionPorAntiguedad.Sombra)
            {
                User = new GenericPrincipal(new GenericIdentity("carlos"), new[] { Constantes.GruposSeguridad.INFORMATICA })
            };

            var respuesta = await controlador.GetSombra() as OkNegotiatedContentResult<SombraAdjudicacionDTO>;

            Assert.IsNotNull(respuesta);
            Assert.IsFalse(respuesta.Content.TablaDisponible);
            Assert.AreEqual("Sombra", respuesta.Content.Modo);
            Assert.AreEqual(0, respuesta.Content.Filas);
            A.CallTo(() => repositorio.ListarAsync(A<DateTime>._, A<DateTime>._, A<int?>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public void Resumir_CuentaLasQueAdelantanYLasQueRetrasan()
        {
            var filas = new List<FilaSombraAdjudicacionDTO>
            {
                new FilaSombraAdjudicacionDTO { Empresa = "1", Pedido = PEDIDO_A, FechaAntes = null, FechaNueva = AHORA.Date.AddDays(2), CambiaFecha = true },
                new FilaSombraAdjudicacionDTO { Empresa = "1", Pedido = PEDIDO_B, FechaAntes = AHORA.Date.AddDays(2), FechaNueva = null, CambiaFecha = true },
                new FilaSombraAdjudicacionDTO { Empresa = "1", Pedido = PEDIDO_B, FechaAntes = AHORA.Date, FechaNueva = AHORA.Date }
            };

            SombraAdjudicacionDTO resumen = ReglaSombraAdjudicacion.Resumir(filas, ModoAdjudicacionPorAntiguedad.Sombra, true, AHORA.Date, AHORA.Date);

            Assert.AreEqual(3, resumen.Filas);
            Assert.AreEqual(2, resumen.PedidosDistintos);
            Assert.AreEqual(2, resumen.CambianFecha);
            Assert.AreEqual(1, resumen.Adelantan);
            Assert.AreEqual(1, resumen.Retrasan);
        }

        [TestMethod]
        public void Interruptor_SinFilaEsSombra()
        {
            Assert.AreEqual(ModoAdjudicacionPorAntiguedad.Sombra, InterruptorAdjudicacionPorAntiguedad.Interpretar(null));
            Assert.AreEqual(ModoAdjudicacionPorAntiguedad.Sombra, InterruptorAdjudicacionPorAntiguedad.Interpretar("lo que sea"));
            Assert.AreEqual(ModoAdjudicacionPorAntiguedad.Apagado, InterruptorAdjudicacionPorAntiguedad.Interpretar("Apagado"));
            Assert.AreEqual(ModoAdjudicacionPorAntiguedad.Apagado, InterruptorAdjudicacionPorAntiguedad.Interpretar("0"));
            Assert.AreEqual(ModoAdjudicacionPorAntiguedad.Encendido, InterruptorAdjudicacionPorAntiguedad.Interpretar(" encendido "));
        }
    }
}
