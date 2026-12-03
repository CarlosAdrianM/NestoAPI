using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Infraestructure;
using NestoAPI.Infraestructure.Notificaciones;
using NestoAPI.Infraestructure.PedidosCompra;
using NestoAPI.Infraestructure.PedidosCompra.PlazosEntrega;
using NestoAPI.Infraestructure.PedidosVenta;
using NestoAPI.Models;
using NestoAPI.Models.PedidosVenta;
using NestoAPI.Tests.Infrastructure.Stocks;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Mail;
using System.Threading.Tasks;

namespace NestoAPI.Tests.Infrastructure.PedidosCompra
{
    /// <summary>
    /// Decisión de Carlos (03/12/26, pedido de venta 931890 del cliente 36925, todo de Cazcarra, proveedor 1154): un pedido de compra de más de 6
    /// meses no da fechas a los clientes (cuenta como «sin pedido») y Compras recibe la lista. El correo decía que el 42890 («el pedido a
    /// proveedor 213727 está previsto para el jueves 07/01/2027; … viernes 08/01/2027») salía DESPUÉS que lo que aún no estaba pedido
    /// (42506, 43418, 43883: «… sobre el lunes 14/12/2026»). El 213727 es del 05/11/2024 y su fecha de recepción se había ido corriendo.
    /// </summary>
    [TestClass]
    public class PedidoCompraViejoTests
    {
        // Jueves 03/12/2026 a las 10:30 (antes del corte de las 11:00). Solo cierran sábados y domingos.
        private static readonly DateTime AHORA = new DateTime(2026, 12, 3, 10, 30, 0);
        private static readonly DateTime HOY = AHORA.Date;
        private const int PEDIDO = 931890;
        private const string CAZCARRA = "1154";
        private static readonly string[] PRODUCTOS = { "42506", "43418", "43883", "42890" };

        #region La regla

        [TestMethod]
        public void Regla_LosTresDeProduccion()
        {
            Assert.IsTrue(ReglaPedidoCompraViejo.EsViejo(new DateTime(2024, 11, 5), null, HOY), "213727, del 05/11/2024");
            Assert.IsTrue(ReglaPedidoCompraViejo.EsViejo(new DateTime(2026, 5, 28), null, HOY), "219276, del 28/05/2026");
            Assert.IsFalse(ReglaPedidoCompraViejo.EsViejo(new DateTime(2026, 8, 20), null, HOY), "220093, del 20/08/2026: aún no llega a 6 meses");
        }

        [TestMethod]
        public void Regla_JustoSeisMeses_NoEsViejo_UnDiaMas_Si()
        {
            Assert.AreEqual(new DateTime(2026, 6, 3), ReglaPedidoCompraViejo.Limite(HOY));
            Assert.IsFalse(ReglaPedidoCompraViejo.EsViejo(new DateTime(2026, 6, 3), null, HOY));
            Assert.IsTrue(ReglaPedidoCompraViejo.EsViejo(new DateTime(2026, 6, 2), null, HOY));
        }

        [TestMethod]
        public void Regla_SinFechaDeCabecera_SeFia()
        {
            Assert.IsFalse(ReglaPedidoCompraViejo.EsViejo(null, null, HOY));
        }

        [TestMethod]
        public void Regla_ConfirmadoAManoHacePoco_VuelveAContar()
        {
            Assert.IsFalse(ReglaPedidoCompraViejo.EsViejo(new DateTime(2024, 11, 5), new DateTime(2026, 11, 20), HOY));
            Assert.IsTrue(ReglaPedidoCompraViejo.EsViejo(new DateTime(2024, 11, 5), new DateTime(2026, 5, 1), HOY), "Una confirmación de hace más de 6 meses ya no vale");
        }

        [TestMethod]
        public void Regla_LasConfirmacionesSoloSeLeenSiHayAlgunoViejo()
        {
            int lecturas = 0;
            IReadOnlyDictionary<string, DateTime> Leer() { lecturas++; return new Dictionary<string, DateTime>(); }

            Assert.IsTrue(ReglaPedidoCompraViejo.CuentaParaFechas("1", 220093, new DateTime(2026, 8, 20), HOY, Leer));
            Assert.AreEqual(0, lecturas);
            Assert.IsFalse(ReglaPedidoCompraViejo.CuentaParaFechas("1", 213727, new DateTime(2024, 11, 5), HOY, Leer));
            Assert.AreEqual(1, lecturas);
        }

        [TestMethod]
        public void Confirmaciones_DesdeElRastroAMano_LaMasReciente_YLoIlegibleNoCuenta()
        {
            Dictionary<string, DateTime> confirmaciones = ConfirmacionesPedidoCompra.DesdeRastro(new[]
            {
                new KeyValuePair<string, DateTime>(ReglaFechaRecepcionManual.RastroNuevo("1", 213727, new DateTime(2026, 12, 20), new[] { 1, 2 }, "Confirmado con Cazcarra", "Carlos"),
                    new DateTime(2026, 11, 2)),
                new KeyValuePair<string, DateTime>(ReglaFechaRecepcionManual.RastroNuevo("1", 213727, new DateTime(2026, 12, 22), new[] { 3 }, "Otra", "Carlos"),
                    new DateTime(2026, 11, 25)),
                new KeyValuePair<string, DateTime>("esto no es JSON", new DateTime(2026, 11, 25)),
                new KeyValuePair<string, DateTime>("{\"Pedido\": 1}", new DateTime(2026, 11, 25))
            });

            Assert.AreEqual(1, confirmaciones.Count);
            Assert.AreEqual(new DateTime(2026, 11, 25), confirmaciones["1/213727"]);
            Assert.IsTrue(ReglaPedidoCompraViejo.CuentaParaFechas("1 ", 213727, new DateTime(2024, 11, 5), HOY, () => confirmaciones));
        }

        // ---------------------------------------------- Carlos 03/12/26: también lo rehabilita un correo de seguimiento reciente

        private static KeyValuePair<string, DateTime> AMano(int pedido, DateTime el) =>
            new KeyValuePair<string, DateTime>(ReglaFechaRecepcionManual.RastroNuevo("1", pedido, new DateTime(2026, 12, 20), new[] { 1 }, "Confirmado", "Carlos"), el);

        private static ConfirmacionesPedidoCompra.CorreoAplicado Correo(int pedido, DateTime el, string empresa = "1") =>
            new ConfirmacionesPedidoCompra.CorreoAplicado { Empresa = empresa, Pedido = pedido, AplicadoEl = el };

        [TestMethod]
        public void Juntar_CorreoDeSeguimientoReciente_RehabilitaElPedidoViejo()
        {
            Dictionary<string, DateTime> vivos = ConfirmacionesPedidoCompra.Juntar(null, new[] { Correo(219276, new DateTime(2026, 11, 30, 10, 12, 0)) });

            Assert.IsTrue(ReglaPedidoCompraViejo.CuentaParaFechas("1", 219276, new DateTime(2026, 5, 28), HOY, () => vivos), "219276 con un correo de la agencia del 30/11");
        }

        [TestMethod]
        public void Juntar_CorreoDeHaceMasDeSeisMeses_NoRehabilita()
        {
            Dictionary<string, DateTime> vivos = ConfirmacionesPedidoCompra.Juntar(null, new[] { Correo(219276, new DateTime(2026, 6, 2)) });

            Assert.IsFalse(ReglaPedidoCompraViejo.CuentaParaFechas("1", 219276, new DateTime(2026, 5, 28), HOY, () => vivos));
        }

        [TestMethod]
        public void Juntar_LosDosCaminos_ManaLaMasReciente_PorPedidoYEmpresa()
        {
            Dictionary<string, DateTime> vivos = ConfirmacionesPedidoCompra.Juntar(
                new[] { AMano(219276, new DateTime(2026, 5, 1)), AMano(220001, new DateTime(2026, 11, 20)) },
                new[]
                {
                    Correo(219276, new DateTime(2026, 11, 28)),
                    Correo(220001, new DateTime(2026, 10, 1)),
                    Correo(219276, new DateTime(2026, 12, 1), empresa: "3  "),
                    Correo(219999, new DateTime(2026, 12, 1), empresa: " "),
                    null
                });

            Assert.AreEqual(3, vivos.Count);
            Assert.AreEqual(new DateTime(2026, 11, 28), vivos["1/219276"], "el correo, más reciente que la confirmación a mano");
            Assert.AreEqual(new DateTime(2026, 11, 20), vivos["1/220001"], "la confirmación a mano, más reciente que el correo");
            Assert.AreEqual(new DateTime(2026, 12, 1), vivos["3/219276"], "otra empresa, otro pedido");
            Assert.IsTrue(ReglaPedidoCompraViejo.CuentaParaFechas("1", 219276, new DateTime(2026, 5, 28), HOY, () => vivos));
        }

        [TestMethod]
        public void Caso213727_SinCorreoNiFechaAMano_SigueFuera()
        {
            Dictionary<string, DateTime> vivos = ConfirmacionesPedidoCompra.Juntar(
                new[] { AMano(220001, new DateTime(2026, 11, 20)) },
                new[] { Correo(219276, new DateTime(2026, 11, 28)), Correo(213727, new DateTime(2026, 11, 28), empresa: "3") });

            Assert.IsFalse(ReglaPedidoCompraViejo.CuentaParaFechas("1", 213727, new DateTime(2024, 11, 5), HOY, () => vivos),
                "el correo es de otra empresa: el 1/213727 no tiene ni correo ni fecha a mano");
            var datos = new DatosSombraModoServicio();
            RepositorioSombraModoServicioSql.AnadirCompras(datos, new[] { Fila213727(new DateTime(2024, 11, 5)) }, HOY, () => vivos);
            Assert.AreEqual(0, datos.PendienteRecibir.Count);
            Assert.AreEqual(0, datos.FechaPrevista.Count);
        }

        [TestMethod]
        public void AnadirCompras_ElPedidoViejoConCorreoReciente_DaSuFecha()
        {
            var datos = new DatosSombraModoServicio();
            Dictionary<string, DateTime> vivos = ConfirmacionesPedidoCompra.Juntar(null, new[] { Correo(213727, new DateTime(2026, 12, 2)) });

            RepositorioSombraModoServicioSql.AnadirCompras(datos, new[] { Fila213727(new DateTime(2024, 11, 5)) }, HOY, () => vivos);

            string clave = ResumenStocksProductos.Clave("42890", "ALG");
            Assert.AreEqual(new DateTime(2027, 1, 7), datos.FechaPrevista[clave]);
            Assert.AreEqual(213727, datos.PedidoCompraPrevisto[clave]);
        }

        [TestMethod]
        public void Consulta_UnaSola_ConLosDosCaminos_YSinLasColumnasSoloAMano()
        {
            StringAssert.Contains(ConfirmacionesPedidoCompra.SQL_CONFIRMACIONES, "UNION ALL");
            StringAssert.Contains(ConfirmacionesPedidoCompra.SQL_CONFIRMACIONES, "dbo.ComprasCorreosSeguimiento c WITH (NOLOCK) WHERE c.PedidoAplicado IS NOT NULL AND c.AplicadoEl >= @desde");
            StringAssert.Contains(ConfirmacionesPedidoCompra.SQL_CONFIRMACIONES, "COL_LENGTH('dbo.ComprasCorreosSeguimiento', 'PedidoAplicado') IS NOT NULL");
        }

        #endregion

        #region Donde lee el motor las compras

        private static FilaCompraEnElAire Fila213727(DateTime fechaPedido) => new FilaCompraEnElAire
        {
            Producto = "42890", Almacen = "ALG", Cantidad = 6, FechaRecepcion = new DateTime(2027, 1, 7), Pedido = 213727, Empresa = "1", FechaPedido = fechaPedido
        };

        [TestMethod]
        public void AnadirCompras_ElPedidoViejo_NiUnidadesNiFecha()
        {
            var datos = new DatosSombraModoServicio();

            RepositorioSombraModoServicioSql.AnadirCompras(datos, new[] { Fila213727(new DateTime(2024, 11, 5)) }, HOY, () => new Dictionary<string, DateTime>());

            Assert.AreEqual(0, datos.PendienteRecibir.Count);
            Assert.AreEqual(0, datos.FechaPrevista.Count);
            Assert.AreEqual(0, datos.PedidoCompraPrevisto.Count);
        }

        [TestMethod]
        public void AnadirCompras_ConUnoNuevoYOtroViejo_SoloElNuevo_AunqueElViejoTengaFechaAntes()
        {
            var datos = new DatosSombraModoServicio();
            FilaCompraEnElAire viejo = Fila213727(new DateTime(2024, 11, 5));
            viejo.FechaRecepcion = new DateTime(2026, 12, 10);
            var nuevo = new FilaCompraEnElAire
            {
                Producto = "42890", Almacen = "ALG", Cantidad = 4, FechaRecepcion = new DateTime(2026, 12, 18), Pedido = 221040, Empresa = "1", FechaPedido = new DateTime(2026, 12, 1)
            };

            RepositorioSombraModoServicioSql.AnadirCompras(datos, new[] { viejo, nuevo }, HOY, null);

            string clave = ResumenStocksProductos.Clave("42890", "ALG");
            Assert.AreEqual(4, datos.PendienteRecibir[clave]);
            Assert.AreEqual(new DateTime(2026, 12, 18), datos.FechaPrevista[clave]);
            Assert.AreEqual(221040, datos.PedidoCompraPrevisto[clave]);
        }

        [TestMethod]
        public void AnadirCompras_ElViejoConfirmadoAMano_Cuenta()
        {
            var datos = new DatosSombraModoServicio();

            RepositorioSombraModoServicioSql.AnadirCompras(datos, new[] { Fila213727(new DateTime(2024, 11, 5)) }, HOY,
                () => new Dictionary<string, DateTime> { ["1/213727"] = new DateTime(2026, 11, 30) });

            Assert.AreEqual(213727, datos.PedidoCompraPrevisto[ResumenStocksProductos.Clave("42890", "ALG")]);
        }

        #endregion

        #region El caso del pedido 931890 con el motor de verdad

        private IRepositorioFechaEntregaAgencia repositorio;
        private ILectorCertezaFechaEntrega lector;
        private ServicioFechaEntregaAgencia servicio;

        private static bool EsFestivo(DateTime dia, string almacen) => dia.DayOfWeek == DayOfWeek.Saturday || dia.DayOfWeek == DayOfWeek.Sunday;

        private void PrepararMotor(DateTime fechaPedido213727)
        {
            ServicioFechaEntregaAgencia.OlvidarAvisos();
            repositorio = A.Fake<IRepositorioFechaEntregaAgencia>();
            lector = A.Fake<ILectorCertezaFechaEntrega>();
            A.CallTo(() => lector.CorreosAplicados(A<IEnumerable<int>>._)).Returns(new List<CorreoAplicadoPedidoCompra>());
            // Cazcarra: pide cada 7 días (el último hace 3) y tarda 4 (P80) → el próximo pedido el lunes 07/12, llega el viernes 11/12 y sale el lunes 14/12
            A.CallTo(() => lector.Plazos(A<string>._)).Returns(new PlazosProveedores(new[]
            {
                new PlazoProveedor { Empresa = "1", Proveedor = CAZCARRA, Recepciones = 40, DiasMediana = 3, DiasP80 = 4, IntervaloPedidosMediano = 7, UltimoPedido = HOY.AddDays(-3) },
                new PlazoProveedor { Empresa = "1", Proveedor = CalculoPlazosProveedores.PROVEEDOR_GENERICO, Recepciones = 2748, DiasMediana = 4, DiasP80 = 11 }
            }));
            A.CallTo(() => lector.ProveedorHabitual(A<string>._, A<IEnumerable<string>>._))
                .Returns(PRODUCTOS.ToDictionary(p => p, p => CAZCARRA, StringComparer.OrdinalIgnoreCase));
            A.CallTo(() => repositorio.LeerCalendario(A<string>._)).Returns(Task.FromResult(new List<ReposicionCalendario>()));
            A.CallTo(() => repositorio.LeerHoraCorte(A<string>._)).Returns(new TimeSpan(11, 0, 0));
            A.CallTo(() => repositorio.LeerStock(A<string>._, A<int?>._, A<IEnumerable<string>>._)).ReturnsLazily(() =>
            {
                // Lo que lee SQL_COMPRAS: solo el 213727 con el 42890, y pasa por el mismo sitio que en producción
                var datos = new DatosSombraModoServicio();
                RepositorioSombraModoServicioSql.AnadirCompras(datos, new[] { Fila213727(fechaPedido213727) }, HOY, () => new Dictionary<string, DateTime>());
                return datos;
            });
            var pedido = new PedidoFechaEntregaAgencia
            {
                Empresa = "1",
                Numero = PEDIDO,
                Ruta = "FW",
                ModoServicio = 1,
                ServirJunto = true,
                Lineas = PRODUCTOS.Select(p => new LineaPedidoFechaEntregaAgencia { Producto = p, Almacen = "ALG", Cantidad = 1, BaseImponible = 10 }).ToList()
            };
            A.CallTo(() => repositorio.LeerPedido("1", PEDIDO)).Returns(Task.FromResult(pedido));
            servicio = new ServicioFechaEntregaAgencia(repositorio, () => AHORA, EsFestivo, _ => { },
                repartoStock: RepartoStockFalso.DesdeSombra(repositorio), lectorCerteza: lector);
        }

        private static string Html(FechaEntregaAgenciaDTO fecha) =>
            GestorPresupuestos.GenerarHtmlFechaEntregaAgencia(fecha, false, false, PRODUCTOS
                .Select(p => new LineaPedidoVentaDTO { Producto = p, texto = "Producto " + p, tipoLinea = 1 }).ToList(), 6);

        [TestMethod]
        public async Task Pedido931890_El42890SaleConElMismoTextoYFechaQueLosOtrosTresDeCazcarra()
        {
            PrepararMotor(new DateTime(2024, 11, 5));

            FechaEntregaAgenciaDTO fecha = await servicio.CalcularPedido("1", PEDIDO);

            List<PartidaFechaEntregaAgenciaDTO> partidas = PRODUCTOS.Select(p => fecha.Desglose.Single(d => d.Producto == p)).ToList();
            foreach (PartidaFechaEntregaAgenciaDTO partida in partidas)
            {
                Assert.AreEqual(new DateTime(2026, 12, 14), partida.FechaOrientativa, partida.Producto);
                Assert.IsNull(partida.PedidoProveedorOrientativo, partida.Producto);
                Assert.IsNull(partida.FechaPrevistaProveedorOrientativo, partida.Producto);
                Assert.AreEqual(PartidaFechaEntregaAgenciaDTO.CERTEZA_ORIENTATIVA, partida.Certeza, partida.Producto);
            }
            string html = Html(fecha);
            Assert.IsFalse(html.Contains("213727"), "El pedido viejo ya no sale en el correo");
            Assert.IsFalse(html.Contains("07/01/2027"));
            // Los cuatro con la misma causa y fecha: el correo los junta en una sola frase
            StringAssert.Contains(html, "<li><b>[Orientativa]</b> Todo el pedido: sin fecha todavía: aún no hay pedido al proveedor que lo cubra; " +
                "estimamos que podría salir sobre el lunes 14/12/2026 (orientativo, no es un compromiso).</li>");
            Assert.IsFalse(html.Contains("está previsto para"));
        }

        [TestMethod]
        public async Task Pedido931890_ConUnPedidoDeMenosDeSeisMeses_ComoAntes()
        {
            // El control: el mismo 213727 con fecha de hace 3 meses sí cuenta, y el texto es el del correo de producción
            PrepararMotor(new DateTime(2026, 9, 1));

            FechaEntregaAgenciaDTO fecha = await servicio.CalcularPedido("1", PEDIDO);

            PartidaFechaEntregaAgenciaDTO p42890 = fecha.Desglose.Single(d => d.Producto == "42890");
            Assert.AreEqual(213727, p42890.PedidoProveedorOrientativo);
            StringAssert.Contains(Html(fecha), "el pedido a proveedor 213727 está previsto para el jueves 07/01/2027; estimamos que podría salir sobre el viernes 08/01/2027");
        }

        #endregion

        #region Próxima entrada (#869)

        [TestMethod]
        public void ProximaEntrada_SoloElViejo_OrientativaYLoDice()
        {
            ProximaEntradaProductoDTO r = ReglaProximaEntrada.Calcular(HOY, "42890", "ALG", new[]
            {
                new LineaCompraEnElAire { Empresa = "1", Pedido = 213727, Proveedor = CAZCARRA, FechaRecepcion = new DateTime(2027, 1, 7), Cantidad = 6, FechaPedido = new DateTime(2024, 11, 5) }
            }, null, new PlazosProveedores(new[]
            {
                new PlazoProveedor { Empresa = "1", Proveedor = CAZCARRA, Recepciones = 40, DiasMediana = 3, DiasP80 = 4, IntervaloPedidosMediano = 7, UltimoPedido = HOY.AddDays(-3) },
                new PlazoProveedor { Empresa = "1", Proveedor = CalculoPlazosProveedores.PROVEEDOR_GENERICO, Recepciones = 2748, DiasMediana = 4, DiasP80 = 11 }
            }), CAZCARRA, new Dictionary<string, string>(), () => new Dictionary<string, DateTime>());

            Assert.AreEqual(ProximaEntradaProductoDTO.TIPO_ORIENTATIVA, r.Tipo);
            Assert.IsNull(r.Pedido);
            CollectionAssert.AreEqual(new[] { 213727 }, r.PedidosViejosSinContar);
            StringAssert.StartsWith(r.Texto, "Orientativa: no hay pedido");
            StringAssert.EndsWith(r.Texto, "No se cuenta el pedido 213727: es de hace más de 6 meses y sigue abierto (Compras debe anularlo o confirmarlo).");
        }

        [TestMethod]
        public void ProximaEntrada_SinPedidosViejos_ElTextoDeSiempre()
        {
            ProximaEntradaProductoDTO r = ReglaProximaEntrada.Calcular(HOY, "42890", "ALG", new[]
            {
                new LineaCompraEnElAire { Empresa = "1", Pedido = 221040, Proveedor = CAZCARRA, FechaRecepcion = new DateTime(2026, 12, 18), Cantidad = 6, FechaPedido = new DateTime(2026, 12, 1) }
            }, null, null, CAZCARRA, new Dictionary<string, string>());

            Assert.AreEqual(221040, r.Pedido);
            Assert.AreEqual(0, r.PedidosViejosSinContar.Count);
            Assert.AreEqual("Pedido 221040: 18/12 (fecha aproximada, aún sin seguimiento de la agencia)", r.Texto);
        }

        #endregion

        #region Aviso a Compras (correo de vencidas, #865)

        private static LineaCompraVencida Vencida(int pedido, DateTime? fechaCabecera) => new LineaCompraVencida
        {
            Empresa = "1", Pedido = pedido, Orden = 1, Proveedor = CAZCARRA, NombreProveedor = "CAZCARRA IMAGE GROUP, S.L.", Producto = "42890",
            Descripcion = "Crema", Almacen = "ALG", Cantidad = 3, FechaPrevista = new DateTime(2026, 12, 1), FechaCabecera = fechaCabecera
        };

        private static PedidoCompraViejo Viejo(int pedido, DateTime fecha, int lineas, DateTime recepcion) => new PedidoCompraViejo
        {
            Empresa = "1", Pedido = pedido, Proveedor = CAZCARRA, NombreProveedor = "CAZCARRA IMAGE GROUP, S.L.", FechaPedido = fecha, Lineas = lineas,
            Unidades = lineas * 3, PrimeraFechaRecepcion = recepcion, UltimaFechaRecepcion = recepcion
        };

        private static bool Procesar(IRepositorioProveedorVencido repositorio, Func<IReadOnlyDictionary<string, DateTime>> confirmaciones, out MailMessage correo)
        {
            MailMessage enviado = null;
            IServicioCorreoElectronico servicioCorreo = A.Fake<IServicioCorreoElectronico>();
            A.CallTo(() => servicioCorreo.EnviarCorreoSMTP(A<MailMessage>._)).Invokes((MailMessage m) => enviado = new MailMessage { Subject = m.Subject, Body = m.Body })
                .Returns(true);
            bool resultado = ProveedoresVencidosJobsService.Procesar(new DependenciasProveedoresVencidos
            {
                Repositorio = repositorio,
                Correo = servicioCorreo,
                Ahora = AHORA,
                Confirmaciones = confirmaciones
            });
            correo = enviado;
            return resultado;
        }

        [TestMethod]
        public void Correo_SoloPedidosViejos_SeMandaConSuSeccion()
        {
            IRepositorioProveedorVencido repositorio = A.Fake<IRepositorioProveedorVencido>();
            A.CallTo(() => repositorio.LeerLineasVencidas(A<string>._, null, HOY)).Returns(new List<LineaCompraVencida>());
            A.CallTo(() => repositorio.LeerPedidosViejos("1", new DateTime(2026, 6, 3))).Returns(new List<PedidoCompraViejo>
            {
                Viejo(219276, new DateTime(2026, 5, 28), 4, new DateTime(2026, 12, 30)),
                Viejo(213727, new DateTime(2024, 11, 5), 15, new DateTime(2027, 1, 7))
            });

            Assert.IsTrue(Procesar(repositorio, null, out MailMessage correo));

            StringAssert.EndsWith(correo.Subject, ", 2 pedidos de más de 6 meses");
            StringAssert.Contains(correo.Body, "Pedidos de compra de más de 6 meses que siguen abiertos");
            StringAssert.Contains(correo.Body, "Ya no se usan para dar fechas a los clientes");
            StringAssert.Contains(correo.Body, "Anúlelos o confirme la fecha");
            // El más antiguo primero
            Assert.IsTrue(correo.Body.IndexOf("<td>213727</td>") < correo.Body.IndexOf("<td>219276</td>"));
            StringAssert.Contains(correo.Body, "<td>213727</td><td>CAZCARRA IMAGE GROUP, S.L. (1154)</td><td>05/11/2024</td><td style='text-align:right'>15</td>" +
                "<td style='text-align:right'>45</td><td>07/01/2027</td>");
        }

        [TestMethod]
        public void Correo_LaLineaVencidaDeUnPedidoViejo_NoSeRecalculaNiSaleComoVencida()
        {
            IRepositorioProveedorVencido repositorio = A.Fake<IRepositorioProveedorVencido>();
            A.CallTo(() => repositorio.LeerLineasVencidas(A<string>._, null, HOY)).Returns(new List<LineaCompraVencida>
            {
                Vencida(219276, new DateTime(2026, 5, 28)),
                Vencida(221000, new DateTime(2026, 11, 20))
            });
            A.CallTo(() => repositorio.LeerPedidosViejos(A<string>._, A<DateTime>._)).Returns(new List<PedidoCompraViejo>
            {
                Viejo(219276, new DateTime(2026, 5, 28), 4, new DateTime(2026, 12, 1))
            });

            Assert.IsTrue(Procesar(repositorio, null, out MailMessage correo));

            StringAssert.Contains(correo.Subject, ": 1 pedido,");
            StringAssert.Contains(correo.Body, "<td>221000</td>");
            Assert.AreEqual(1, System.Text.RegularExpressions.Regex.Matches(correo.Body, "<td>219276</td>").Count, "Solo en su sección");
        }

        [TestMethod]
        public void Correo_PedidoViejoConfirmadoAMano_EsUnoMas()
        {
            IRepositorioProveedorVencido repositorio = A.Fake<IRepositorioProveedorVencido>();
            A.CallTo(() => repositorio.LeerLineasVencidas(A<string>._, null, HOY)).Returns(new List<LineaCompraVencida> { Vencida(219276, new DateTime(2026, 5, 28)) });
            A.CallTo(() => repositorio.LeerPedidosViejos(A<string>._, A<DateTime>._)).Returns(new List<PedidoCompraViejo>
            {
                Viejo(219276, new DateTime(2026, 5, 28), 4, new DateTime(2026, 12, 1))
            });

            Assert.IsTrue(Procesar(repositorio, () => new Dictionary<string, DateTime> { ["1/219276"] = new DateTime(2026, 11, 30) }, out MailMessage correo));

            Assert.IsFalse(correo.Body.Contains("más de 6 meses que siguen abiertos"));
            StringAssert.Contains(correo.Body, "<td>219276</td>");
            Assert.IsFalse(correo.Subject.Contains("de más de 6 meses"));
        }

        [TestMethod]
        public void Correo_SiNoSePuedenLeerLosViejos_ElDeSiempre()
        {
            IRepositorioProveedorVencido repositorio = A.Fake<IRepositorioProveedorVencido>();
            A.CallTo(() => repositorio.LeerLineasVencidas(A<string>._, null, HOY)).Returns(new List<LineaCompraVencida> { Vencida(221000, new DateTime(2026, 11, 20)) });
            A.CallTo(() => repositorio.LeerPedidosViejos(A<string>._, A<DateTime>._)).Throws(new InvalidOperationException("caída"));

            Assert.IsTrue(Procesar(repositorio, null, out MailMessage correo));

            StringAssert.Contains(correo.Body, "<td>221000</td>");
        }

        [TestMethod]
        public async Task Campana_UnaLineaVencidaDeUnPedidoViejo_NoAvisa()
        {
            AvisadorProveedorVencido.OlvidarProductosMirados();
            IRepositorioProveedorVencido repositorio = A.Fake<IRepositorioProveedorVencido>();
            IServicioNotificacionesPush notificaciones = A.Fake<IServicioNotificacionesPush>();
            A.CallTo(() => repositorio.LeerDestinatarios()).Returns(new List<string> { "Santiago" });
            A.CallTo(() => repositorio.LeerLineasVencidas(A<string>._, A<IEnumerable<string>>._, A<DateTime>._))
                .Returns(new List<LineaCompraVencida> { Vencida(219276, new DateTime(2026, 5, 28)) });
            var avisador = new AvisadorProveedorVencido(() => repositorio, notificaciones, () => AHORA, _ => { });

            await avisador.Avisar("1", new[] { new ProveedorVencidoFechaEntregaAgencia { Producto = "42890" } }, "el pedido 931890");

            A.CallTo(() => notificaciones.GuardarEnBuzonDeUsuario(A<string>._, A<string>._, A<NotificacionPushDTO>._)).MustNotHaveHappened();
        }

        #endregion
    }
}
