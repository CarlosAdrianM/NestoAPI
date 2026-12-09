using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Controllers;
using NestoAPI.Infraestructure;
using NestoAPI.Infraestructure.Sincronizacion.ProductosPublicados;
using NestoAPI.Models;
using NestoAPI.Models.Sincronizacion;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Security.Claims;
using System.Threading.Tasks;
using System.Web.Http;
using System.Web.Http.Results;

namespace NestoAPI.Tests.Infrastructure.Sincronizacion
{
    /// <summary>La huella de lo último enviado de cada producto en memoria.</summary>
    internal class RepositorioProductosPublicadosFalso : IRepositorioProductosPublicados
    {
        public bool Tablas { get; set; } = true;
        public bool FallaLeer { get; set; }
        public Dictionary<string, ProductoPublicadoRegistrado> Filas { get; } = new Dictionary<string, ProductoPublicadoRegistrado>();
        public List<Tuple<string, string, bool, MotivoEnvioProducto, string>> Guardados { get; } = new List<Tuple<string, string, bool, MotivoEnvioProducto, string>>();
        public List<string> Forzados { get; } = new List<string>();
        public List<FilaResumenEnviosProductos> Resumen { get; } = new List<FilaResumenEnviosProductos>();
        public Dictionary<string, string> Parametros { get; } = new Dictionary<string, string>();

        public bool HayTablas() => Tablas;

        public Dictionary<string, string> LeerParametros(string empresa) => new Dictionary<string, string>(Parametros);

        public Task<ProductoPublicadoRegistrado> Leer(string empresa, string producto)
        {
            if (FallaLeer)
            {
                throw new InvalidOperationException("BD caída");
            }
            return Task.FromResult(Filas.TryGetValue(producto, out ProductoPublicadoRegistrado r) ? r : null);
        }

        public Task Guardar(string empresa, string producto, string huella, DateTime ahora, bool cuentaComoEnvio, MotivoEnvioProducto motivo, string source)
        {
            Guardados.Add(Tuple.Create(producto, huella, cuentaComoEnvio, motivo, source));
            Filas.TryGetValue(producto, out ProductoPublicadoRegistrado anterior);
            Filas[producto] = new ProductoPublicadoRegistrado
            {
                Huella = huella,
                FechaEnvio = cuentaComoEnvio ? ahora : anterior?.FechaEnvio,
                ForzarEnvio = false
            };
            return Task.CompletedTask;
        }

        public Task<int> MarcarForzar(string empresa, IEnumerable<string> productos)
        {
            Forzados.AddRange(productos);
            return Task.FromResult(productos.Count());
        }

        public Task SumarResumen(IEnumerable<FilaResumenEnviosProductos> filas)
        {
            Resumen.AddRange(filas);
            return Task.CompletedTask;
        }

        public Task<List<FilaResumenEnviosProductos>> LeerResumen(DateTime desde, DateTime hasta)
            => Task.FromResult(Resumen.Where(f => f.Fecha >= desde && f.Fecha <= hasta).ToList());
    }

    /// <summary>
    /// Sincronización sin repetidos (Carlos 09/12/26): la huella de los mensajes de producto, la regla que decide si se mandan (con la red
    /// de seguridad que piden la tienda y Odoo), el punto único de publicación con el interruptor de tres estados y el resumen diario.
    /// </summary>
    [TestClass]
    public class ProductosPublicadosTests
    {
        private static readonly DateTime AHORA = new DateTime(2026, 12, 9, 10, 0, 0);

        private IGestorProductos envio;
        private RepositorioProductosPublicadosFalso repo;
        private ConfiguracionHuellaProductos config;
        private List<Exception> logs;

        [TestInitialize]
        public void Inicializar()
        {
            envio = A.Fake<IGestorProductos>();
            repo = new RepositorioProductosPublicadosFalso();
            config = ConfiguracionHuellaProductos.PorDefecto();
            logs = new List<Exception>();
            ContadorEnviosProductos.Vaciar();
        }

        [TestCleanup]
        public void Limpiar() => ContadorEnviosProductos.Vaciar();

        private PublicadorProductosTienda Publicador(DateTime? ahora = null)
            => new PublicadorProductosTienda(envio, repo, () => config, () => ahora ?? AHORA, ex => logs.Add(ex));

        private static ProductoDTO Dto(string producto = "17404", int stockAlg = 0, int stockRei = 0, short estado = 0)
        {
            ProductoDTO dto = new ProductoDTO
            {
                Producto = producto,
                Nombre = "CHAMPU " + producto,
                PrecioProfesional = 10m,
                PrecioPublicoFinal = 17.29m,
                Estado = estado
            };
            dto.Stocks.Add(new ProductoDTO.StockProducto { Almacen = "ALG", Stock = stockAlg, FechaEstimadaRecepcion = DateTime.MaxValue });
            dto.Stocks.Add(new ProductoDTO.StockProducto { Almacen = "REI", Stock = stockRei, FechaEstimadaRecepcion = DateTime.MaxValue });
            return dto;
        }

        private static string Huella(ProductoDTO dto, string source = "Nesto viejo", string usuario = "Carlos")
            => ReglaEnvioProducto.Huella(GestorProductos.ConstruirMensaje(dto, source, usuario));

        // ------------------------------------------------------------------
        // La huella
        // ------------------------------------------------------------------

        [TestMethod]
        public void Huella_SinUsuarioNiSource_DosMensajesQueSoloCambianEnQuienLosMandaSonIguales()
        {
            // Lo que vio la tienda: entre dos mensajes «sin cambios» casi siempre difiere el Usuario.
            Assert.AreEqual(Huella(Dto(), "Nesto viejo", "Carlos"), Huella(Dto(), "PublicarTodos", "Sistema (stocks nocturno)"));
            Assert.AreEqual(HuellaMensajeSync.LONGITUD, Huella(Dto()).Length);
        }

        [TestMethod]
        public void Huella_CambiaConElDetalleDeStockAunqueNoCambieElTotal()
        {
            // La tienda usa el stock: el detalle por almacén entra en la huella (solo se quita lo que es ruido).
            string a = Huella(Dto(stockAlg: 2, stockRei: 0));
            string b = Huella(Dto(stockAlg: 0, stockRei: 2));
            Assert.AreNotEqual(a, b);
        }

        [TestMethod]
        public void Huella_ElOrdenDeLosAlmacenesYDelKitNoImporta()
        {
            ProductoDTO uno = Dto(stockAlg: 1, stockRei: 2);
            ProductoDTO otro = Dto(stockAlg: 1, stockRei: 2);
            List<ProductoDTO.StockProducto> alReves = otro.Stocks.Reverse().ToList();
            otro.Stocks.Clear();
            alReves.ForEach(otro.Stocks.Add);
            uno.ProductosKit = new List<ProductoKit> { new ProductoKit { ProductoId = "A", Cantidad = 1 }, new ProductoKit { ProductoId = "B", Cantidad = 2 } };
            otro.ProductosKit = new List<ProductoKit> { new ProductoKit { ProductoId = "B", Cantidad = 2 }, new ProductoKit { ProductoId = "A", Cantidad = 1 } };
            Assert.AreEqual(Huella(uno), Huella(otro));
        }

        [TestMethod]
        public void Huella_ElOrdenDeLasCategoriasSecundariasSiImporta()
        {
            // #414: el orden de la pantalla es parte del contrato.
            ProductoDTO uno = Dto();
            ProductoDTO otro = Dto();
            uno.CategoriasSecundarias = new List<CategoriaSecundariaDTO> { new CategoriaSecundariaDTO { Grupo = "COS", Subgrupo = "A" }, new CategoriaSecundariaDTO { Grupo = "COS", Subgrupo = "B" } };
            otro.CategoriasSecundarias = new List<CategoriaSecundariaDTO> { new CategoriaSecundariaDTO { Grupo = "COS", Subgrupo = "B" }, new CategoriaSecundariaDTO { Grupo = "COS", Subgrupo = "A" } };
            Assert.AreNotEqual(Huella(uno), Huella(otro));
        }

        [TestMethod]
        public void Huella_CualquierDatoDelProductoLaCambia()
        {
            ProductoDTO otroPrecio = Dto();
            otroPrecio.PrecioPublicoFinal = 17.30m;
            ProductoDTO otroTexto = Dto();
            otroTexto.DescripcionBreve = "Nueva";
            Assert.AreNotEqual(Huella(Dto()), Huella(otroPrecio));
            Assert.AreNotEqual(Huella(Dto()), Huella(otroTexto));
        }

        [TestMethod]
        public void Huella_NoTocaElMensajeQueSeVaAMandar()
        {
            ProductoSyncMessage mensaje = GestorProductos.ConstruirMensaje(Dto(), "Nesto", "Carlos");
            _ = ReglaEnvioProducto.Huella(mensaje);
            Assert.AreEqual("Carlos", mensaje.Usuario);
            Assert.AreEqual("Nesto", mensaje.Source);
            Assert.AreEqual("Productos", mensaje.Tabla);
        }

        // ------------------------------------------------------------------
        // LA REGLA
        // ------------------------------------------------------------------

        private static ProductoPublicadoRegistrado Registrado(string huella, DateTime? enviado, bool forzar = false)
            => new ProductoPublicadoRegistrado { Huella = huella, FechaEnvio = enviado, ForzarEnvio = forzar };

        [TestMethod]
        public void Regla_SinHuellaGuardada_SeMandaComoNuevo()
        {
            DecisionEnvioProducto d = ReglaEnvioProducto.Decidir("H", null, false, AHORA, null, false);
            Assert.IsTrue(d.Mandar);
            Assert.AreEqual(MotivoEnvioProducto.Nuevo, d.Motivo);
        }

        [TestMethod]
        public void Regla_HuellaDistinta_SeMandaPorCambio()
        {
            DecisionEnvioProducto d = ReglaEnvioProducto.Decidir("NUEVA", Registrado("VIEJA", AHORA.AddMinutes(-5)), false, AHORA, null, false);
            Assert.IsTrue(d.Mandar);
            Assert.AreEqual(MotivoEnvioProducto.Cambio, d.Motivo);
        }

        [TestMethod]
        public void Regla_IdenticaYReciente_NoSeManda()
        {
            DecisionEnvioProducto d = ReglaEnvioProducto.Decidir("h", Registrado("H", AHORA.AddDays(-6)), false, AHORA, null, false);
            Assert.IsFalse(d.Mandar);
            Assert.AreEqual(MotivoEnvioProducto.Identico, d.Motivo);
        }

        [TestMethod]
        public void Regla_IdenticaPeroHaceSieteDias_SeMandaPorLaRedDeSeguridad()
        {
            DecisionEnvioProducto d = ReglaEnvioProducto.Decidir("H", Registrado("H", AHORA.AddDays(-7)), false, AHORA, null, false);
            Assert.IsTrue(d.Mandar);
            Assert.AreEqual(MotivoEnvioProducto.RedSeguridad, d.Motivo);
            Assert.AreEqual(7, d.DiasRedSeguridad);
        }

        [TestMethod]
        public void Regla_DadoDeBajaOConStock_LaRedDeSeguridadEsDeTresDias()
        {
            DecisionEnvioProducto conStock = ReglaEnvioProducto.Decidir("H", Registrado("H", AHORA.AddDays(-3)), false, AHORA, null, true);
            DecisionEnvioProducto sinStock = ReglaEnvioProducto.Decidir("H", Registrado("H", AHORA.AddDays(-3)), false, AHORA, null, false);
            Assert.AreEqual(MotivoEnvioProducto.RedSeguridad, conStock.Motivo);
            Assert.AreEqual(3, conStock.DiasRedSeguridad);
            Assert.AreEqual(MotivoEnvioProducto.Identico, sinStock.Motivo);
        }

        [TestMethod]
        public void Regla_LosDiasDeLaRedSonParametrizables()
        {
            ConfiguracionHuellaProductos c = new ConfiguracionHuellaProductos { DiasRedSeguridad = 2, DiasRedSeguridadBajaOStock = 1 };
            Assert.AreEqual(MotivoEnvioProducto.RedSeguridad, ReglaEnvioProducto.Decidir("H", Registrado("H", AHORA.AddDays(-2)), false, AHORA, c, false).Motivo);
            Assert.AreEqual(MotivoEnvioProducto.RedSeguridad, ReglaEnvioProducto.Decidir("H", Registrado("H", AHORA.AddDays(-1)), false, AHORA, c, true).Motivo);
        }

        [TestMethod]
        public void Regla_ForzadoOMarcadoPorRepublicar_SeMandaAunqueSeaIdentico()
        {
            Assert.AreEqual(MotivoEnvioProducto.Forzado, ReglaEnvioProducto.Decidir("H", Registrado("H", AHORA), true, AHORA, null, false).Motivo);
            DecisionEnvioProducto marcado = ReglaEnvioProducto.Decidir("H", Registrado("H", AHORA, forzar: true), false, AHORA, null, false);
            Assert.IsTrue(marcado.Mandar);
            Assert.AreEqual(MotivoEnvioProducto.Forzado, marcado.Motivo);
        }

        [TestMethod]
        public void EsBajaOConStock_EstadoNegativoOStockEnAlgunAlmacen()
        {
            Assert.IsTrue(ReglaEnvioProducto.EsBajaOConStock(GestorProductos.ConstruirMensaje(Dto(estado: -1), "N", null)));
            Assert.IsTrue(ReglaEnvioProducto.EsBajaOConStock(GestorProductos.ConstruirMensaje(Dto(stockRei: 1), "N", null)));
            Assert.IsFalse(ReglaEnvioProducto.EsBajaOConStock(GestorProductos.ConstruirMensaje(Dto(), "N", null)));
            ProductoDTO kit = Dto();
            kit.Stocks.First().CantidadMontable = 4;
            Assert.IsTrue(ReglaEnvioProducto.EsBajaOConStock(GestorProductos.ConstruirMensaje(kit, "N", null)));
        }

        // ------------------------------------------------------------------
        // La configuración
        // ------------------------------------------------------------------

        [TestMethod]
        public void Configuracion_SinFilas_SombraConSieteYTresDias()
        {
            ConfiguracionHuellaProductos c = ConfiguracionHuellaProductos.Desde(new Dictionary<string, string>());
            Assert.AreEqual(ModoHuellaProductos.Sombra, c.Modo);
            Assert.AreEqual(7, c.DiasRedSeguridad);
            Assert.AreEqual(3, c.DiasRedSeguridadBajaOStock);
        }

        [TestMethod]
        public void Configuracion_LeeLosTresEstadosYLosDias_YLoQueNoEntiendeEsSombraOPorDefecto()
        {
            Assert.AreEqual(ModoHuellaProductos.Apagado, ConfiguracionHuellaProductos.InterpretarModo("apagado"));
            Assert.AreEqual(ModoHuellaProductos.Encendido, ConfiguracionHuellaProductos.InterpretarModo(" Encendido "));
            Assert.AreEqual(ModoHuellaProductos.Sombra, ConfiguracionHuellaProductos.InterpretarModo("1"));
            Assert.AreEqual(ModoHuellaProductos.Sombra, ConfiguracionHuellaProductos.InterpretarModo(null));
            ConfiguracionHuellaProductos c = ConfiguracionHuellaProductos.Desde(new Dictionary<string, string>
            {
                [ConfiguracionHuellaProductos.CLAVE_MODO] = "Encendido",
                [ConfiguracionHuellaProductos.CLAVE_DIAS_RED] = "10",
                [ConfiguracionHuellaProductos.CLAVE_DIAS_RED_BAJA_O_STOCK] = "0"
            });
            Assert.AreEqual(ModoHuellaProductos.Encendido, c.Modo);
            Assert.AreEqual(10, c.DiasRedSeguridad);
            Assert.AreEqual(3, c.DiasRedSeguridadBajaOStock, "0 no vale: el de por defecto");
        }

        // ------------------------------------------------------------------
        // El punto único
        // ------------------------------------------------------------------

        [TestMethod]
        public async Task Publicador_Apagado_MandaComoAntesSinLeerNiGuardarNada()
        {
            config.Modo = ModoHuellaProductos.Apagado;
            ResultadoEnvioProducto r = await Publicador().Publicar(Dto(), "Nesto viejo", "Carlos", false);
            Assert.IsTrue(r.Enviado);
            Assert.IsNull(r.Motivo);
            A.CallTo(() => envio.PublicarProductoSincronizar(A<ProductoDTO>._, "Nesto viejo", "Carlos")).MustHaveHappenedOnceExactly();
            Assert.AreEqual(0, repo.Guardados.Count);
            Assert.AreEqual(0, ContadorEnviosProductos.Pendientes().Count);
        }

        [TestMethod]
        public async Task Publicador_SinTablas_ComoAntes()
        {
            repo.Tablas = false;
            config.Modo = ModoHuellaProductos.Encendido;
            repo.Filas["17404"] = Registrado(Huella(Dto()), AHORA);
            ResultadoEnvioProducto r = await Publicador().Publicar(Dto(), "Nesto viejo", "Carlos", false);
            Assert.IsTrue(r.Enviado);
            A.CallTo(() => envio.PublicarProductoSincronizar(A<ProductoDTO>._, A<string>._, A<string>._)).MustHaveHappenedOnceExactly();
            Assert.AreEqual(0, repo.Guardados.Count);
        }

        [TestMethod]
        public async Task Publicador_Sombra_MandaElIdenticoPeroNoCuentaParaLaRedYLoApuntaComoAhorrable()
        {
            DateTime enviadoHaceDosDias = AHORA.AddDays(-2);
            repo.Filas["17404"] = Registrado(Huella(Dto()), enviadoHaceDosDias);
            ResultadoEnvioProducto r = await Publicador().Publicar(Dto(), "Nesto viejo", "Otra persona", false);

            Assert.IsTrue(r.Enviado, "En sombra se manda TODO como antes");
            Assert.AreEqual(MotivoEnvioProducto.Identico, r.Motivo);
            A.CallTo(() => envio.PublicarProductoSincronizar(A<ProductoDTO>._, A<string>._, A<string>._)).MustHaveHappenedOnceExactly();
            Assert.IsFalse(repo.Guardados.Single().Item3, "Un idéntico en sombra no reinicia la red de seguridad");
            Assert.AreEqual(enviadoHaceDosDias, repo.Filas["17404"].FechaEnvio);
            FilaResumenEnviosProductos contado = ContadorEnviosProductos.Pendientes().Single();
            Assert.AreEqual("Identico", contado.Motivo);
            Assert.AreEqual(1, contado.Enviados);
        }

        [TestMethod]
        public async Task Publicador_Encendido_ElIdenticoNoSeMandaNiSeEscribe()
        {
            config.Modo = ModoHuellaProductos.Encendido;
            repo.Filas["17404"] = Registrado(Huella(Dto()), AHORA.AddHours(-1));
            ResultadoEnvioProducto r = await Publicador().Publicar(Dto(), "Nesto viejo", "Carlos", false);

            Assert.IsFalse(r.Enviado);
            Assert.AreEqual(MotivoEnvioProducto.Identico, r.Motivo);
            A.CallTo(() => envio.PublicarProductoSincronizar(A<ProductoDTO>._, A<string>._, A<string>._)).MustNotHaveHappened();
            Assert.AreEqual(0, repo.Guardados.Count);
            Assert.AreEqual(1, ContadorEnviosProductos.Pendientes().Single().Omitidos);
        }

        [TestMethod]
        public async Task Publicador_Encendido_UnCambioSeMandaYGuardaLaHuellaNueva()
        {
            config.Modo = ModoHuellaProductos.Encendido;
            repo.Filas["17404"] = Registrado(Huella(Dto()), AHORA.AddHours(-1));
            ResultadoEnvioProducto r = await Publicador().Publicar(Dto(stockAlg: 5), "Nesto viejo", "Carlos", false);

            Assert.IsTrue(r.Enviado);
            Assert.AreEqual(MotivoEnvioProducto.Cambio, r.Motivo);
            Assert.AreEqual(Huella(Dto(stockAlg: 5)), repo.Filas["17404"].Huella);
            Assert.AreEqual(AHORA, repo.Filas["17404"].FechaEnvio);
        }

        [TestMethod]
        public async Task Publicador_Encendido_ForzadoSeMandaAunqueSeaIdentico()
        {
            config.Modo = ModoHuellaProductos.Encendido;
            repo.Filas["17404"] = Registrado(Huella(Dto()), AHORA.AddHours(-1));
            await Publicador().PublicarForzado(Dto(), "Test manual", "PRUEBA");

            A.CallTo(() => envio.PublicarProductoSincronizar(A<ProductoDTO>._, "Test manual", "PRUEBA")).MustHaveHappenedOnceExactly();
            Assert.AreEqual(MotivoEnvioProducto.Forzado, repo.Guardados.Single().Item4);
        }

        [TestMethod]
        public async Task Publicador_Encendido_MarcadoPorRepublicar_SeMandaYQuitaLaMarca()
        {
            config.Modo = ModoHuellaProductos.Encendido;
            repo.Filas["17404"] = Registrado(Huella(Dto()), AHORA.AddHours(-1), forzar: true);
            ResultadoEnvioProducto r = await Publicador().Publicar(Dto(), "Nesto viejo", "Republicar (Odoo)", false);
            Assert.IsTrue(r.Enviado);
            Assert.AreEqual(MotivoEnvioProducto.Forzado, r.Motivo);
            Assert.IsFalse(repo.Filas["17404"].ForzarEnvio);
        }

        [TestMethod]
        public async Task Publicador_SiPubSubFalla_LanzaYNoGuardaLaHuella()
        {
            config.Modo = ModoHuellaProductos.Encendido;
            A.CallTo(() => envio.PublicarProductoSincronizar(A<ProductoDTO>._, A<string>._, A<string>._)).Throws(new TimeoutException("DeadlineExceeded"));

            _ = await Assert.ThrowsExceptionAsync<TimeoutException>(() => Publicador().Publicar(Dto(), "Nesto viejo", "Carlos", false));
            Assert.AreEqual(0, repo.Guardados.Count);
            Assert.AreEqual(0, ContadorEnviosProductos.Pendientes().Count);
        }

        [TestMethod]
        public async Task Publicador_SiNoSePuedeLeerLaHuella_SeMandaIgual()
        {
            config.Modo = ModoHuellaProductos.Encendido;
            repo.FallaLeer = true;
            ResultadoEnvioProducto r = await Publicador().Publicar(Dto(), "Nesto viejo", "Carlos", false);
            Assert.IsTrue(r.Enviado);
            A.CallTo(() => envio.PublicarProductoSincronizar(A<ProductoDTO>._, A<string>._, A<string>._)).MustHaveHappenedOnceExactly();
            Assert.AreEqual(1, logs.Count);
        }

        [TestMethod]
        public async Task Publicador_ComoIGestorProductos_NoFuerza()
        {
            config.Modo = ModoHuellaProductos.Encendido;
            repo.Filas["17404"] = Registrado(Huella(Dto()), AHORA.AddHours(-1));
            IGestorProductos comoGestor = Publicador();
            await comoGestor.PublicarProductoSincronizar(Dto(), "Nesto viejo", "Carlos");
            A.CallTo(() => envio.PublicarProductoSincronizar(A<ProductoDTO>._, A<string>._, A<string>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task PublicarForzado_ConUnGestorCualquiera_PublicaComoSiempre()
        {
            await envio.PublicarForzado(Dto(), "PublicarTodos", "Carlos");
            A.CallTo(() => envio.PublicarProductoSincronizar(A<ProductoDTO>._, "PublicarTodos", "Carlos")).MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public async Task Publicador_Volcar_SumaElContadorEnLaBDYLoDejaACero()
        {
            config.Modo = ModoHuellaProductos.Encendido;
            PublicadorProductosTienda p = Publicador();
            _ = await p.Publicar(Dto("1"), "Nesto viejo", "Carlos", false);
            _ = await p.Publicar(Dto("2"), "Nesto viejo", "Carlos", false);
            await p.Volcar();

            Assert.AreEqual(0, ContadorEnviosProductos.Pendientes().Count);
            FilaResumenEnviosProductos fila = repo.Resumen.Single();
            Assert.AreEqual("Nuevo", fila.Motivo);
            Assert.AreEqual(2, fila.Enviados);
            Assert.AreEqual(AHORA.Date, fila.Fecha);
        }

        // ------------------------------------------------------------------
        // El resumen y su GET
        // ------------------------------------------------------------------

        [TestMethod]
        public void Resumen_SumaLoVolcadoYLoDeMemoria_PorDiaYSource()
        {
            DateTime dia = AHORA.Date;
            List<FilaResumenEnviosProductos> volcadas = new List<FilaResumenEnviosProductos>
            {
                new FilaResumenEnviosProductos { Fecha = dia, Source = "Nesto viejo", Motivo = "Identico", Enviados = 85 },
                new FilaResumenEnviosProductos { Fecha = dia, Source = "Nesto viejo", Motivo = "Cambio", Enviados = 10 }
            };
            List<FilaResumenEnviosProductos> memoria = new List<FilaResumenEnviosProductos>
            {
                new FilaResumenEnviosProductos { Fecha = dia, Source = "Nesto", Motivo = "Forzado", Enviados = 5 }
            };
            ResumenEnviosProductosDTO r = ResumenEnviosProductos.Construir(volcadas, memoria, ConfiguracionHuellaProductos.PorDefecto(), true, dia.AddDays(-1), dia);

            DiaEnviosProductosDTO d = r.Dias.Single();
            Assert.AreEqual(100, d.Mensajes);
            Assert.AreEqual(85, d.Identicos);
            Assert.AreEqual(85.0m, d.PorcentajeIdenticos);
            Assert.AreEqual(5, d.Forzados);
            Assert.AreEqual("Nesto viejo", d.PorSource.First().Clave);
            Assert.AreEqual(5, r.SinVolcar);
            Assert.AreEqual("Sombra", r.Modo);
            Assert.IsNull(r.Aviso);
        }

        private static ClaimsPrincipal Usuario(string grupo)
        {
            ClaimsIdentity identidad = new ClaimsIdentity(new[] { new Claim(ClaimTypes.Name, "prueba") }, "Test");
            if (grupo != null)
            {
                identidad.AddClaim(new Claim(ClaimTypes.Role, "NUEVAVISION\\" + grupo));
            }
            return new ClaimsPrincipal(identidad);
        }

        private ProductosPublicadosController Controlador(string grupo)
            => new ProductosPublicadosController(repo, () => config) { User = Usuario(grupo), Hoy = () => AHORA.Date };

        [TestMethod]
        public async Task GetResumen_SoloDireccionEInformatica()
        {
            IHttpActionResult r = await Controlador(Constantes.GruposSeguridad.ALMACEN).GetResumen();
            Assert.AreEqual(HttpStatusCode.Forbidden, ((NegotiatedContentResult<string>)r).StatusCode);
        }

        [TestMethod]
        public async Task GetResumen_LosUltimosCatorceDias()
        {
            repo.Resumen.Add(new FilaResumenEnviosProductos { Fecha = AHORA.Date.AddDays(-3), Source = "Nesto viejo", Motivo = "Identico", Omitidos = 7 });
            repo.Resumen.Add(new FilaResumenEnviosProductos { Fecha = AHORA.Date.AddDays(-20), Source = "Nesto viejo", Motivo = "Identico", Omitidos = 9 });
            IHttpActionResult r = await Controlador(Constantes.GruposSeguridad.INFORMATICA).GetResumen();
            ResumenEnviosProductosDTO resumen = ((OkNegotiatedContentResult<ResumenEnviosProductosDTO>)r).Content;
            Assert.AreEqual(AHORA.Date.AddDays(-13), resumen.Desde);
            Assert.AreEqual(7, resumen.Omitidos);
            Assert.IsTrue(resumen.HayTablas);
        }

        [TestMethod]
        public async Task GetResumen_SinTablas_VacioConAviso_YFechasAlRevesBadRequest()
        {
            repo.Tablas = false;
            IHttpActionResult r = await Controlador(Constantes.GruposSeguridad.DIRECCION).GetResumen();
            ResumenEnviosProductosDTO resumen = ((OkNegotiatedContentResult<ResumenEnviosProductosDTO>)r).Content;
            Assert.AreEqual(ResumenEnviosProductos.AVISO_SIN_TABLAS, resumen.Aviso);
            Assert.IsInstanceOfType(await Controlador(Constantes.GruposSeguridad.DIRECCION).GetResumen(AHORA, AHORA.AddDays(-1)), typeof(BadRequestErrorMessageResult));
        }

        // ------------------------------------------------------------------
        // Los endpoints de ProductosController
        // ------------------------------------------------------------------

        [TestMethod]
        public async Task PostRepublicar_MarcaParaForzarAntesDeEncolar()
        {
            NVEntities db = A.Fake<NVEntities>();
            A.CallTo(() => db.EncolarProductosSync(A<IEnumerable<string>>._, A<string>._)).Returns(Task.FromResult(2));
            ProductosController controller = new ProductosController(db, productosPublicados: repo);

            _ = await controller.PostRepublicar(new List<string> { "44605", " 44604 " });

            CollectionAssert.AreEquivalent(new[] { "44605", "44604" }, repo.Forzados);
        }

        [TestMethod]
        public async Task GetProductosSync_ConLaPasadaDelJobEnMarcha_409YNoProcesaNada()
        {
            NVEntities db = A.Fake<NVEntities>();
            IGestorSincronizacion gestor = A.Fake<IGestorSincronizacion>();
            ProductosController controller = new ProductosController(db, gestor);
            Assert.IsTrue(SincronizacionJobsService.IntentarEmpezar(SincronizacionJobsService.JOB_PRODUCTOS));
            try
            {
                IHttpActionResult r = await controller.GetProductosSync();
                Assert.AreEqual(HttpStatusCode.Conflict, ((NegotiatedContentResult<string>)r).StatusCode);
                A.CallTo(gestor).MustNotHaveHappened();
            }
            finally
            {
                SincronizacionJobsService.Terminar(SincronizacionJobsService.JOB_PRODUCTOS);
            }
        }

        [TestMethod]
        public async Task GetProductosSync_SinOtraPasada_ProcesaYSueltaElCandado()
        {
            NVEntities db = A.Fake<NVEntities>();
            IGestorSincronizacion gestor = A.Fake<IGestorSincronizacion>();
            A.CallTo(() => gestor.ProcesarTabla(A<string>._, A<Func<NestoSyncRecord, Task<List<ProductoDTO>>>>._,
                A<Func<ProductoDTO, string, Task>>._, A<int>._, A<int>._, A<TimeSpan?>._)).Returns(Task.FromResult(true));
            ProductosController controller = new ProductosController(db, gestor, A.Fake<IGestorProductos>());

            IHttpActionResult r = await controller.GetProductosSync();

            Assert.IsTrue(((OkNegotiatedContentResult<bool>)r).Content);
            Assert.IsTrue(SincronizacionJobsService.IntentarEmpezar(SincronizacionJobsService.JOB_PRODUCTOS), "El candado queda libre");
            SincronizacionJobsService.Terminar(SincronizacionJobsService.JOB_PRODUCTOS);
        }
    }
}
