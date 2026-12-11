using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Controllers;
using NestoAPI.Infraestructure.Vendedores;
using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Data.Entity;
using System.Data.Entity.Infrastructure;
using System.Linq;
using System.Threading.Tasks;

namespace NestoAPI.Tests.Controllers
{
    /// <summary>
    /// NestoAPI#496: GET api/PedidosVenta (listado de la app) y GET api/PedidosVenta?cliente= (ficha
    /// de cliente) sin N+1 y partiendo de las líneas pendientes. Con un contexto falso en memoria se
    /// fija QUÉ se devuelve (solo pedidos con líneas pendientes, sumas sin duplicar por los grupos
    /// de vendedor, tieneFechasFuturas y ultimoSeguimiento correctos) y CUÁNTAS veces se toca cada
    /// tabla (una, no una por pedido).
    /// </summary>
    [TestClass]
    public class PedidosVentaListadoTests
    {
        private NVEntities db;
        private IServicioVendedores servicioVendedores;
        private PedidosVentaController controller;

        private readonly List<CabPedidoVta> cabeceras = new List<CabPedidoVta>();
        private readonly List<LinPedidoVta> lineas = new List<LinPedidoVta>();
        private readonly List<VendedorPedidoGrupoProducto> gruposVendedor = new List<VendedorPedidoGrupoProducto>();
        private readonly List<EnviosAgencia> envios = new List<EnviosAgencia>();
        private readonly List<NotaEntrega> notasEntrega = new List<NotaEntrega>();

        [TestInitialize]
        public void Setup()
        {
            db = A.Fake<NVEntities>();
            servicioVendedores = A.Fake<IServicioVendedores>();
            A.CallTo(() => db.CabPedidoVtas).Returns(FakeDbSet(cabeceras));
            A.CallTo(() => db.LinPedidoVtas).Returns(FakeDbSet(lineas));
            A.CallTo(() => db.VendedoresPedidosGruposProductos).Returns(FakeDbSet(gruposVendedor));
            A.CallTo(() => db.EnviosAgencias).Returns(FakeDbSet(envios));
            A.CallTo(() => db.NotasEntregas).Returns(FakeDbSet(notasEntrega));
            controller = new PedidosVentaController(db, servicioVendedores);
        }

        private static DbSet<T> FakeDbSet<T>(List<T> datos) where T : class
        {
            IQueryable<T> data = datos.AsQueryable();
            DbSet<T> fakeSet = A.Fake<DbSet<T>>(o => o.Implements<IQueryable<T>>().Implements<IDbAsyncEnumerable<T>>());
            A.CallTo(() => ((IQueryable<T>)fakeSet).Provider).Returns(new TestAsyncQueryProvider<T>(data.Provider));
            A.CallTo(() => ((IQueryable<T>)fakeSet).Expression).Returns(data.Expression);
            A.CallTo(() => ((IQueryable<T>)fakeSet).ElementType).Returns(data.ElementType);
            A.CallTo(() => ((IQueryable<T>)fakeSet).GetEnumerator()).ReturnsLazily(() => data.GetEnumerator());
            A.CallTo(() => ((IDbAsyncEnumerable<T>)fakeSet).GetAsyncEnumerator()).ReturnsLazily(() => new TestAsyncEnumerator<T>(data.GetEnumerator()));
            return fakeSet;
        }

        private static readonly DateTime FUTURO = new DateTime(2030, 1, 1);
        private static readonly DateTime PASADO = new DateTime(2000, 1, 1);

        private void Pedido(int numero, string cliente, string vendedor, params (short estado, decimal importe, DateTime entrega)[] lineasPedido)
        {
            cabeceras.Add(new CabPedidoVta
            {
                Empresa = "1  ",
                Número = numero,
                Nº_Cliente = cliente,
                Vendedor = vendedor,
                Ruta = "16 ",
                Cliente = new Cliente { Nombre = "CLIENTE " + cliente, Dirección = "C/ Real 1", CodPostal = "28110", Población = "ALGETE", Provincia = "MADRID" }
            });
            foreach ((short estado, decimal importe, DateTime entrega) l in lineasPedido)
            {
                lineas.Add(new LinPedidoVta
                {
                    Empresa = "1  ",
                    Número = numero,
                    Estado = l.estado,
                    TipoLinea = 1,
                    Picking = 0,
                    Fecha_Entrega = l.entrega,
                    Base_Imponible = l.importe,
                    Total = l.importe * 1.21M
                });
            }
        }

        [TestMethod]
        public async Task GetPedidosVenta_SinVendedor_SoloLosPedidosConLineasPendientesYSusImportes()
        {
            Pedido(925100, "15191     ", "NV ", ((short)-1, 100M, PASADO));                       // pendiente
            Pedido(925101, "15191     ", "NV ", ((short)4, 50M, PASADO));                         // ya facturado: fuera
            Pedido(925102, "29268     ", "ASH", ((short)1, 10M, PASADO), ((short)4, 999M, PASADO)); // en curso + facturada: solo cuenta la pendiente

            List<ResumenPedidoVentaDTO> lista = await controller.GetPedidosVenta("");

            CollectionAssert.AreEqual(new[] { 925102, 925100 }, lista.Select(p => p.numero).ToArray(), "solo los que tienen líneas pendientes, del más nuevo al más viejo");
            ResumenPedidoVentaDTO mixto = lista.Single(p => p.numero == 925102);
            Assert.AreEqual(10M, mixto.baseImponible, "la línea facturada no suma");
            Assert.AreEqual("29268", mixto.cliente, "los char llegan recortados");
            Assert.AreEqual("CLIENTE 29268", mixto.nombre);
            Assert.AreEqual("16", mixto.ruta);
            Assert.IsFalse(mixto.tienePendientes, "en curso (1) no es pendiente (<0)");
            Assert.IsTrue(lista.Single(p => p.numero == 925100).tienePendientes);
        }

        [TestMethod]
        public async Task GetPedidosVenta_DeUnCliente_UnPedidoFacturadoNoSaleConPicking()
        {
            // NestoAPI#11 (2016): el listado de pedidos de un cliente incluye los facturados, y sus líneas
            // conservan el nº de picking: salían «con picking» cuando ya habían salido hace tiempo.
            Pedido(925200, "15191     ", "NV ", ((short)4, 50M, PASADO));
            lineas.Last().Picking = 1234;
            Pedido(925201, "15191     ", "NV ", ((short)1, 20M, PASADO));
            lineas.Last().Picking = 1235;

            List<ResumenPedidoVentaDTO> lista = await controller.GetPedidosVenta("", "15191     ");

            Assert.IsFalse(lista.Single(p => p.numero == 925200).tienePicking, "facturado: ya no tiene picking pendiente");
            Assert.IsTrue(lista.Single(p => p.numero == 925201).tienePicking, "en curso con picking");
        }

        [TestMethod]
        public async Task GetPedidosVenta_TieneFechasFuturas_SoloSiUnaLineaPendienteEntregaMasTarde()
        {
            Pedido(925100, "15191", "NV ", ((short)-1, 100M, FUTURO));
            Pedido(925101, "15191", "NV ", ((short)-1, 100M, PASADO));
            Pedido(925102, "15191", "NV ", ((short)-1, 100M, PASADO), ((short)4, 1M, FUTURO)); // la futura está facturada: no cuenta

            List<ResumenPedidoVentaDTO> lista = await controller.GetPedidosVenta("");

            Assert.IsTrue(lista.Single(p => p.numero == 925100).tieneFechasFuturas);
            Assert.IsFalse(lista.Single(p => p.numero == 925101).tieneFechasFuturas);
            Assert.IsFalse(lista.Single(p => p.numero == 925102).tieneFechasFuturas);
        }

        [TestMethod]
        public async Task GetPedidosVenta_UltimoSeguimiento_EsElDelEnvioMasRecienteYNuloSinEnvios()
        {
            Pedido(925100, "15191", "NV ", ((short)1, 100M, PASADO));
            Pedido(925101, "15191", "NV ", ((short)1, 100M, PASADO));
            envios.Add(new EnviosAgencia { Numero = 1, Pedido = 925100, CodigoBarras = "ANTIGUO" });
            envios.Add(new EnviosAgencia { Numero = 2, Pedido = 925100, CodigoBarras = "RECIENTE" });
            envios.Add(new EnviosAgencia { Numero = 3, Pedido = null, CodigoBarras = "SIN PEDIDO" });

            List<ResumenPedidoVentaDTO> lista = await controller.GetPedidosVenta("");

            Assert.AreEqual("RECIENTE", lista.Single(p => p.numero == 925100).ultimoSeguimiento);
            Assert.IsNull(lista.Single(p => p.numero == 925101).ultimoSeguimiento);
        }

        [TestMethod]
        public async Task GetPedidosVenta_NoConsultaPorPedido_CadaTablaSeTocaUnaVez()
        {
            // El fallo de la issue: 290 pedidos = 580 consultas más. Con el contexto falso se cuenta
            // cuántas veces se pide cada DbSet: una por listado, se devuelvan los pedidos que se devuelvan.
            for (int i = 0; i < 25; i++)
            {
                Pedido(925100 + i, "15191", "NV ", ((short)-1, 10M, PASADO));
                envios.Add(new EnviosAgencia { Numero = i + 1, Pedido = 925100 + i, CodigoBarras = "CB" + i });
            }

            List<ResumenPedidoVentaDTO> lista = await controller.GetPedidosVenta("");

            Assert.AreEqual(25, lista.Count);
            A.CallTo(() => db.LinPedidoVtas).MustHaveHappenedOnceExactly();
            A.CallTo(() => db.EnviosAgencias).MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public async Task GetPedidosVenta_ConVendedor_IncluyeLosDelEquipoYLosDeGruposDeProducto_SinDuplicarSumas()
        {
            A.CallTo(() => servicioVendedores.VendedoresEquipo(Constantes.Empresas.EMPRESA_POR_DEFECTO, "ASH"))
                .Returns(Task.FromResult(new List<VendedorDTO> { new VendedorDTO { vendedor = "ASH" }, new VendedorDTO { vendedor = "VEN1" } }));
            Pedido(925100, "15191", "ASH", ((short)-1, 100M, PASADO));   // suyo
            Pedido(925101, "15191", "NV ", ((short)-1, 100M, PASADO));   // de otro, pero con DOS grupos de producto de su equipo
            gruposVendedor.Add(new VendedorPedidoGrupoProducto { Empresa = "1  ", Pedido = 925101, GrupoProducto = "COS", Vendedor = "VEN1" });
            gruposVendedor.Add(new VendedorPedidoGrupoProducto { Empresa = "1  ", Pedido = 925101, GrupoProducto = "PEL", Vendedor = "ASH" });
            Pedido(925102, "15191", "OTR", ((short)-1, 100M, PASADO));   // de otro equipo: fuera

            List<ResumenPedidoVentaDTO> lista = await controller.GetPedidosVenta("ASH");

            CollectionAssert.AreEqual(new[] { 925101, 925100 }, lista.Select(p => p.numero).ToArray());
            Assert.AreEqual(100M, lista.Single(p => p.numero == 925101).baseImponible, "el left join de antes duplicaba la línea por cada grupo (200)");
        }

        [TestMethod]
        public async Task GetPedidosVenta_ConCliente_DevuelveTambienLosFacturadosPeroLasFechasFuturasSoloDePendientes()
        {
            Pedido(925100, "15191", "NV ", ((short)4, 100M, FUTURO));                             // facturado: en la ficha se ve
            Pedido(925101, "15191", "NV ", ((short)-1, 100M, FUTURO));
            Pedido(925102, "29268", "NV ", ((short)-1, 100M, FUTURO));                             // otro cliente

            List<ResumenPedidoVentaDTO> lista = await controller.GetPedidosVenta("", "15191");

            CollectionAssert.AreEqual(new[] { 925101, 925100 }, lista.Select(p => p.numero).ToArray());
            Assert.IsFalse(lista.Single(p => p.numero == 925100).tieneFechasFuturas, "sin líneas pendientes no hay fechas futuras que valgan");
            Assert.IsTrue(lista.Single(p => p.numero == 925101).tieneFechasFuturas);
            // Sugerencia 1551: la agrupación por pedido y, para «Salió», UNA consulta más para todos los pedidos (nunca una por pedido)
            A.CallTo(() => db.LinPedidoVtas).MustHaveHappenedTwiceExactly();
        }

        private void Linea(int numero, short estado, DateTime? fechaAlbaran, byte tipoLinea = 1, string empresa = "1  ", int nOrden = 0)
            => lineas.Add(new LinPedidoVta
            {
                Empresa = empresa,
                Número = numero,
                Nº_Orden = nOrden,
                Estado = estado,
                TipoLinea = tipoLinea,
                Picking = 0,
                Fecha_Entrega = PASADO,
                Fecha_Albarán = fechaAlbaran,
                Base_Imponible = 10M,
                Total = 12.1M
            });

        [TestMethod]
        public async Task GetPedidosVenta_DeUnCliente_EstadoYSalio_UnaLineaPorPedido()
        {
            // Sugerencia 1551 (Paloma): sin abrir el pedido, el estado de sus líneas y el día en que salió lo servido
            Pedido(925300, "15191", "NV ");
            for (int i = 0; i < 3; i++)
            {
                Linea(925300, 4, new DateTime(2026, 11, 27, 10, 0, 0));
            }
            Linea(925300, 2, new DateTime(2026, 12, 1));
            Linea(925300, 1, null);
            Linea(925300, -1, null);
            Linea(925300, 4, new DateTime(2026, 11, 20), tipoLinea: 0); // texto: no cuenta
            Pedido(925301, "15191", "NV ", ((short)-1, 10M, PASADO), ((short)-1, 10M, PASADO));

            List<ResumenPedidoVentaDTO> lista = await controller.GetPedidosVenta("", "15191");

            ResumenPedidoVentaDTO mezcla = lista.Single(p => p.numero == 925300);
            Assert.AreEqual("Facturado (3) · Albarán (1) · En curso (1) · Pendiente (1)", mezcla.textoEstado);
            Assert.AreEqual("27/11 y 01/12", mezcla.textoSalio);
            Assert.AreEqual("27/11/26: 3 líneas · 01/12/26: 1 línea", mezcla.detalleSalio);
            Assert.AreEqual(3, mezcla.lineasPorEstado.factura);
            Assert.AreEqual(2, mezcla.diasSalida.Count);

            ResumenPedidoVentaDTO pendiente = lista.Single(p => p.numero == 925301);
            Assert.AreEqual("Pendiente", pendiente.textoEstado);
            Assert.AreEqual(string.Empty, pendiente.textoSalio);
            Assert.AreEqual(0, pendiente.diasSalida.Count);
        }

        [TestMethod]
        public async Task GetPedidosVenta_DeUnCliente_SalioDeOtraEmpresaConElMismoNumero_NoSeMezcla()
        {
            Pedido(925400, "15191", "NV ");
            Linea(925400, 4, new DateTime(2026, 11, 27));
            Linea(925400, 4, new DateTime(2026, 11, 30), empresa: "3  "); // otra empresa, sin cabecera de este cliente

            List<ResumenPedidoVentaDTO> lista = await controller.GetPedidosVenta("", "15191");

            Assert.AreEqual("27/11/26", lista.Single(p => p.numero == 925400).textoSalio);
        }

        [TestMethod]
        public async Task GetPedidosVenta_ListaDePendientes_EstadoSinPreguntarLosDiasDeSalida()
        {
            Pedido(925500, "15191", "NV ", ((short)-1, 10M, PASADO), ((short)1, 10M, PASADO));

            List<ResumenPedidoVentaDTO> lista = await controller.GetPedidosVenta("");

            Assert.AreEqual("En curso (1) · Pendiente (1)", lista.Single().textoEstado);
            Assert.AreEqual(string.Empty, lista.Single().textoSalio);
            A.CallTo(() => db.LinPedidoVtas).MustHaveHappenedOnceExactly();
        }

        // Sugerencia 1665 (Paloma, 11/12/26): una nota de entrega no tiene albarán; «Salió» = el día en que se procesó la nota

        [TestMethod]
        public async Task GetPedidosVenta_DeUnCliente_NotaDeEntregaYaSalida_SalioEsElDiaDeLaNota()
        {
            Pedido(925600, "15191", "NV ");
            Linea(925600, Constantes.EstadosLineaVenta.NOTA_ENTREGA, null, nOrden: 7001);
            Linea(925600, Constantes.EstadosLineaVenta.NOTA_ENTREGA, null, nOrden: 7002);
            Linea(925600, Constantes.EstadosLineaVenta.NOTA_ENTREGA, null, tipoLinea: 0, nOrden: 7003); // texto: no cuenta
            notasEntrega.Add(new NotaEntrega { NºOrden = 7001, Numero = 41000, Fecha = new DateTime(2026, 12, 10, 10, 15, 3) });
            notasEntrega.Add(new NotaEntrega { NºOrden = 7002, Numero = 41000, Fecha = new DateTime(2026, 12, 10, 10, 15, 4) });
            notasEntrega.Add(new NotaEntrega { NºOrden = 7003, Numero = 41000, Fecha = new DateTime(2026, 12, 10, 10, 15, 4) });
            notasEntrega.Add(new NotaEntrega { NºOrden = 9999, Numero = 41001, Fecha = new DateTime(2026, 12, 1) }); // de otra línea

            List<ResumenPedidoVentaDTO> lista = await controller.GetPedidosVenta("", "15191");

            ResumenPedidoVentaDTO nota = lista.Single(p => p.numero == 925600);
            Assert.AreEqual("Nota de entrega", nota.textoEstado);
            Assert.AreEqual("10/12/26", nota.textoSalio, "la misma nota con distinta hora es un solo día");
            Assert.AreEqual("10/12/26: 2 líneas", nota.detalleSalio);
            Assert.AreEqual(1, nota.diasSalida.Count);
            // Sin consultas nuevas: la agrupación por pedido y la de los días de salida, como antes
            A.CallTo(() => db.LinPedidoVtas).MustHaveHappenedTwiceExactly();
        }

        [TestMethod]
        public async Task GetPedidosVenta_DeUnCliente_NotaDeEntregaSinSalir_SalioVacio()
        {
            Pedido(925601, "15191", "NV ");
            Linea(925601, Constantes.EstadosLineaVenta.EN_CURSO, null, nOrden: 7101);
            Linea(925601, Constantes.EstadosLineaVenta.PENDIENTE, null, nOrden: 7102);

            List<ResumenPedidoVentaDTO> lista = await controller.GetPedidosVenta("", "15191");

            ResumenPedidoVentaDTO nota = lista.Single(p => p.numero == 925601);
            Assert.AreEqual(string.Empty, nota.textoSalio);
            Assert.AreEqual(string.Empty, nota.detalleSalio);
            Assert.AreEqual(0, nota.diasSalida.Count);
        }

        [TestMethod]
        public async Task GetPedidosVenta_DeUnCliente_NotaProcesadaSinFilaEnNotasEntrega_SalioVacio()
        {
            // Sin el dato fiable no se inventa una fecha
            Pedido(925602, "15191", "NV ");
            Linea(925602, Constantes.EstadosLineaVenta.NOTA_ENTREGA, null, nOrden: 7201);

            List<ResumenPedidoVentaDTO> lista = await controller.GetPedidosVenta("", "15191");

            Assert.AreEqual("Nota de entrega", lista.Single().textoEstado);
            Assert.AreEqual(string.Empty, lista.Single().textoSalio);
        }

        [TestMethod]
        public async Task GetPedidosVenta_DeUnCliente_MezclaFacturadoYNotaSalida_LosDosDias()
        {
            Pedido(925603, "15191", "NV ");
            Linea(925603, Constantes.EstadosLineaVenta.FACTURA, new DateTime(2026, 11, 27), nOrden: 7301);
            Linea(925603, Constantes.EstadosLineaVenta.NOTA_ENTREGA, null, nOrden: 7302);
            Linea(925603, Constantes.EstadosLineaVenta.EN_CURSO, null, nOrden: 7303);
            notasEntrega.Add(new NotaEntrega { NºOrden = 7302, Numero = 41002, Fecha = new DateTime(2026, 12, 10, 18, 0, 0) });
            // Un pedido normal en la misma lista, igual que antes
            Pedido(925604, "15191", "NV ");
            Linea(925604, Constantes.EstadosLineaVenta.ALBARAN, new DateTime(2026, 12, 1), nOrden: 7401);

            List<ResumenPedidoVentaDTO> lista = await controller.GetPedidosVenta("", "15191");

            ResumenPedidoVentaDTO mezcla = lista.Single(p => p.numero == 925603);
            Assert.AreEqual("Facturado (1) · En curso (1) · Nota de entrega (1)", mezcla.textoEstado);
            Assert.AreEqual("27/11 y 10/12", mezcla.textoSalio);
            Assert.AreEqual("27/11/26: 1 línea · 10/12/26: 1 línea", mezcla.detalleSalio);
            Assert.AreEqual("01/12/26", lista.Single(p => p.numero == 925604).textoSalio);
            A.CallTo(() => db.LinPedidoVtas).MustHaveHappenedTwiceExactly();
        }
    }
}
