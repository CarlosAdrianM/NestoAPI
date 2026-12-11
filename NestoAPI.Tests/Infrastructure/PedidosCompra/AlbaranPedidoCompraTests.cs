using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Controllers;
using NestoAPI.Infraestructure.Exceptions;
using NestoAPI.Infraestructure.PedidosCompra;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Security.Principal;
using System.Threading.Tasks;
using System.Web.Http;
using System.Web.Http.Results;

namespace NestoAPI.Tests.Infrastructure.PedidosCompra
{
    /// <summary>
    /// Carlos 11/12/26: POST api/PedidosCompra/{empresa}/{pedido}/Albaran. Caso: el 221022 de Santiago, una línea de −20 de un producto con
    /// 16 en ALG, y el único camino respondía «Se quedaría un stock negativo» sin más.
    /// </summary>
    [TestClass]
    public class AlbaranPedidoCompraTests
    {
        private const int PEDIDO = 221022;
        private static readonly DateTime AHORA = new DateTime(2026, 12, 11, 10, 0, 0);
        private static readonly DateTime HOY = AHORA.Date;

        private RepositorioEnMemoria repo;

        [TestInitialize]
        public void Preparar()
        {
            repo = new RepositorioEnMemoria();
        }

        private class RepositorioEnMemoria : IRepositorioAlbaranCompra
        {
            public CabeceraPedidoCompraAlbaran Cabecera = new CabeceraPedidoCompraAlbaran { Pedido = PEDIDO, Proveedor = "1234" };
            public List<LineaPedidoCompraAlbaran> Lineas = new List<LineaPedidoCompraAlbaran>();
            public List<StockAlmacenProducto> Stocks = new List<StockAlmacenProducto>();
            public List<string> Llamadas = new List<string>();
            public bool Confirmado;
            public bool Deshecho;
            public Exception FalloAlCrear;
            public int SiguienteAlbaran = 125900;
            public string DocumentoGuardado;
            public string UsuarioProcedimiento;
            public DateTime? CorteProcedimiento;
            public List<(string Almacen, string Producto)> ParesLeidos = new List<(string, string)>();
            public List<bool> LecturasBloqueando = new List<bool>();

            public Task<CabeceraPedidoCompraAlbaran> LeerPedido(string empresa, int pedido)
                => Task.FromResult(pedido == Cabecera?.Pedido ? Cabecera : null);

            public Task<List<LineaPedidoCompraAlbaran>> LeerLineas(string empresa, int pedido, bool bloqueando)
            {
                LecturasBloqueando.Add(bloqueando);
                return Task.FromResult(Lineas.Select(Copia).ToList());
            }

            public Task<List<StockAlmacenProducto>> LeerStocks(string empresa, IReadOnlyCollection<(string Almacen, string Producto)> pares, bool bloqueando)
            {
                ParesLeidos.AddRange(pares);
                return Task.FromResult(Stocks.Where(s => pares.Any(p => p.Almacen == s.Almacen && p.Producto == s.Producto)).ToList());
            }

            public async Task<T> TodoONada<T>(string operacion, Func<Task<T>> cuerpo, Func<Task<string>> postcondicion)
            {
                List<LineaPedidoCompraAlbaran> foto = Lineas.Select(Copia).ToList();
                string documento = Cabecera.NumeroDocumentoProv;
                try
                {
                    T r = await cuerpo();
                    string motivo = await postcondicion();
                    if (motivo != null)
                    {
                        throw new NestoAPI.Infraestructure.PostcondicionIncumplidaException(operacion, motivo);
                    }
                    Confirmado = true;
                    return r;
                }
                catch
                {
                    Lineas = foto;
                    Cabecera.NumeroDocumentoProv = documento;
                    Deshecho = true;
                    throw;
                }
            }

            public Task FijarNumeroDocumentoProv(string empresa, int pedido, string numeroDocumentoProv)
            {
                Llamadas.Add("Documento");
                Cabecera.NumeroDocumentoProv = numeroDocumentoProv;
                DocumentoGuardado = numeroDocumentoProv;
                return Task.CompletedTask;
            }

            public Task Apartar(string empresa, int pedido, IReadOnlyCollection<int> lineas)
            {
                Llamadas.Add("Apartar " + string.Join(",", lineas));
                foreach (LineaPedidoCompraAlbaran l in Lineas.Where(x => lineas.Contains(x.Id)))
                {
                    l.VistoBueno = false;
                }
                return Task.CompletedTask;
            }

            public Task Restaurar(string empresa, int pedido, IReadOnlyCollection<int> lineas)
            {
                Llamadas.Add("Restaurar " + string.Join(",", lineas));
                foreach (LineaPedidoCompraAlbaran l in Lineas.Where(x => lineas.Contains(x.Id)))
                {
                    l.VistoBueno = true;
                }
                return Task.CompletedTask;
            }

            // Lo que hace prdCrearAlbaránCmp con las líneas: Estado 1, VistoBueno y FechaRecepción <= corte pasan a 2 con el albarán
            public Task<int> CrearAlbaran(string empresa, int pedido, string usuario, DateTime corte)
            {
                Llamadas.Add("Procedimiento");
                UsuarioProcedimiento = usuario;
                CorteProcedimiento = corte;
                if (FalloAlCrear != null)
                {
                    throw FalloAlCrear;
                }
                int albaran = SiguienteAlbaran;
                foreach (LineaPedidoCompraAlbaran l in Lineas.Where(x => x.Estado == 1 && x.VistoBueno && x.FechaRecepcion <= corte))
                {
                    l.Estado = 2;
                    l.Albaran = albaran;
                }
                return Task.FromResult(albaran);
            }

            public Task<string> Comprobar(string empresa, int pedido, int albaran, IReadOnlyCollection<int> entran, IReadOnlyCollection<int> apartadas)
            {
                if (Lineas.Any(l => entran.Contains(l.Id) && !(l.Estado == 2 && l.Albaran == albaran)))
                {
                    return Task.FromResult("no han quedado albaranadas");
                }
                if (Lineas.Any(l => apartadas.Contains(l.Id) && !(l.Estado == 1 && l.VistoBueno)))
                {
                    return Task.FromResult("las apartadas no están como estaban");
                }
                return Task.FromResult<string>(null);
            }

            private static LineaPedidoCompraAlbaran Copia(LineaPedidoCompraAlbaran l) => new LineaPedidoCompraAlbaran
            {
                Id = l.Id, Producto = l.Producto, Texto = l.Texto, Almacen = l.Almacen, TipoLinea = l.TipoLinea, Cantidad = l.Cantidad,
                Estado = l.Estado, VistoBueno = l.VistoBueno, FechaRecepcion = l.FechaRecepcion, BaseImponible = l.BaseImponible,
                Total = l.Total, Albaran = l.Albaran
            };
        }

        private static LineaPedidoCompraAlbaran Linea(int id, string producto, int cantidad, decimal baseImponible = 10M, short estado = 1,
            bool vistoBueno = true, DateTime? fecha = null, string almacen = "ALG", string tipo = "1") => new LineaPedidoCompraAlbaran
            {
                Id = id, Producto = producto, Texto = "Producto " + producto, Almacen = almacen, TipoLinea = tipo, Cantidad = cantidad,
                Estado = estado, VistoBueno = vistoBueno, FechaRecepcion = fecha ?? HOY, BaseImponible = baseImponible,
                Total = Math.Round(baseImponible * 1.21M, 2)
            };

        private ServicioAlbaranCompra Servicio() => new ServicioAlbaranCompra(repo, () => AHORA);

        private static async Task<NestoBusinessException> Lanza(Func<Task> accion)
        {
            try
            {
                await accion();
            }
            catch (NestoBusinessException ex)
            {
                return ex;
            }
            Assert.Fail("Tenía que lanzar NestoBusinessException.");
            return null;
        }

        #region Ensayo

        [TestMethod]
        public async Task Ensayo_PorDefecto_DiceLineasImportesYAvisosSinEscribirNada()
        {
            repo.Lineas.Add(Linea(1, "40001", 5, 50M));
            repo.Lineas.Add(Linea(2, "37215", -20, -100M));
            repo.Stocks.Add(new StockAlmacenProducto { Almacen = "ALG", Producto = "37215", Stock = 16 });

            ResultadoAlbaranCompraDTO r = await Servicio().Crear("1", PEDIDO, null, "Santiago");

            Assert.IsTrue(r.Ensayo);
            Assert.IsNull(r.Albaran);
            CollectionAssert.AreEqual(new[] { 1, 2 }, r.Lineas.Select(l => l.Id).ToArray());
            Assert.AreEqual(-50M, r.BaseImponible);
            Assert.AreEqual(1, r.AvisosStock.Count);
            AvisoStockDevolucionDTO aviso = r.AvisosStock.Single();
            Assert.AreEqual(2, aviso.Linea);
            Assert.AreEqual("37215", aviso.Producto);
            Assert.AreEqual("ALG", aviso.Almacen);
            Assert.AreEqual(PEDIDO, aviso.Pedido);
            Assert.AreEqual(16, aviso.Stock);
            Assert.AreEqual(4, aviso.Falta);
            Assert.IsFalse(r.PuedeCrearse);
            Assert.AreEqual(0, repo.Llamadas.Count, "el ensayo no escribe nada");
            Assert.IsFalse(repo.Confirmado);
            Assert.IsTrue(repo.LecturasBloqueando.All(b => !b), "el ensayo no bloquea");
        }

        [TestMethod]
        public async Task Ensayo_SoloLeeElStockDeLasDevoluciones()
        {
            repo.Lineas.Add(Linea(1, "40001", 5));
            repo.Lineas.Add(Linea(2, "37215", -2));
            repo.Lineas.Add(Linea(3, "37215", -1));

            await Servicio().Crear("1", PEDIDO, new PeticionAlbaranCompraDTO(), "Santiago");

            Assert.AreEqual(1, repo.ParesLeidos.Count, "una lectura para todos los pares, sin repetidos");
            Assert.AreEqual(("ALG", "37215"), repo.ParesLeidos.Single());
        }

        [TestMethod]
        public async Task Ensayo_LaEntradaDelMismoProductoEnElAlbaranCompensaLaDevolucion()
        {
            repo.Lineas.Add(Linea(1, "37215", 10));
            repo.Lineas.Add(Linea(2, "37215", -20));
            repo.Stocks.Add(new StockAlmacenProducto { Almacen = "ALG", Producto = "37215", Stock = 16 });

            ResultadoAlbaranCompraDTO r = await Servicio().Crear("1", PEDIDO, new PeticionAlbaranCompraDTO(), "Santiago");

            AvisoStockDevolucionDTO aviso = r.AvisosStock.Single();
            Assert.AreEqual(-10, aviso.NetoAlbaran);
            Assert.AreEqual(6, aviso.StockDespues);
            Assert.AreEqual(0, aviso.Falta);
            Assert.IsTrue(r.PuedeCrearse);
        }

        [TestMethod]
        public async Task Ensayo_AlmacenQueAdmiteNegativosOFicticio_NuncaFalta()
        {
            repo.Lineas.Add(Linea(1, "11111", -5, almacen: "REI"));
            repo.Lineas.Add(Linea(2, "22222", -5));
            repo.Stocks.Add(new StockAlmacenProducto { Almacen = "REI", Producto = "11111", Stock = 0, AdmiteNegativo = true });
            repo.Stocks.Add(new StockAlmacenProducto { Almacen = "ALG", Producto = "22222", Stock = 0, Ficticio = true });

            ResultadoAlbaranCompraDTO r = await Servicio().Crear("1", PEDIDO, new PeticionAlbaranCompraDTO(), "Santiago");

            Assert.IsTrue(r.AvisosStock.All(a => a.Falta == 0));
            Assert.IsTrue(r.PuedeCrearse);
        }

        [TestMethod]
        public async Task Ensayo_LasEnCursoQueNoEntranSeDicenConSuMotivo()
        {
            repo.Lineas.Add(Linea(1, "40001", 5));
            repo.Lineas.Add(Linea(2, "40002", 5, fecha: HOY.AddDays(3)));
            repo.Lineas.Add(Linea(3, "40003", 5, vistoBueno: false));
            repo.Lineas.Add(Linea(4, "40004", 5, estado: 2));

            ResultadoAlbaranCompraDTO r = await Servicio().Crear("1", PEDIDO, new PeticionAlbaranCompraDTO(), "Santiago");

            CollectionAssert.AreEqual(new[] { 1 }, r.Lineas.Select(l => l.Id).ToArray());
            CollectionAssert.AreEqual(new[] { 2, 3 }, r.LineasNoEntran.Select(l => l.Id).ToArray());
            StringAssert.Contains(r.LineasNoEntran[0].Motivo, "posterior");
            Assert.AreEqual(ReglaAlbaranCompra.SIN_VISTO_BUENO, r.LineasNoEntran[1].Motivo);
        }

        [TestMethod]
        public async Task Ensayo_ConFecha_EsElCorte()
        {
            repo.Lineas.Add(Linea(1, "40001", 5, fecha: HOY.AddDays(3)));

            ResultadoAlbaranCompraDTO r = await Servicio().Crear("1", PEDIDO, new PeticionAlbaranCompraDTO { Fecha = HOY.AddDays(3) }, "Santiago");

            Assert.AreEqual(1, r.Lineas.Count);
            Assert.AreEqual(HOY.AddDays(3), r.FechaCorte);
        }

        [TestMethod]
        public async Task Ensayo_LineaPedidaQueNoSePuede_SeRechazaYNoPuedeCrearse()
        {
            repo.Lineas.Add(Linea(1, "40001", 5));
            repo.Lineas.Add(Linea(2, "40002", 5, estado: 2));

            ResultadoAlbaranCompraDTO r = await Servicio().Crear("1", PEDIDO, new PeticionAlbaranCompraDTO { Lineas = new List<int> { 1, 2, 99 } }, "Santiago");

            CollectionAssert.AreEqual(new[] { 2, 99 }, r.LineasRechazadas.Select(l => l.Id).ToArray());
            Assert.AreEqual(ReglaAlbaranCompra.NO_EXISTE_EN_EL_PEDIDO, r.LineasRechazadas[1].Motivo);
            Assert.IsFalse(r.PuedeCrearse);
        }

        #endregion

        #region Errores

        [TestMethod]
        public async Task PedidoQueNoExiste_404()
        {
            NestoBusinessException ex = await Lanza(() => Servicio().Crear("1", 999, new PeticionAlbaranCompraDTO(), "Santiago"));
            Assert.AreEqual(HttpStatusCode.NotFound, ex.StatusCode);
            Assert.AreEqual(ReglaAlbaranCompra.CODIGO_PEDIDO_NO_EXISTE, ex.GetErrorCode());
        }

        [TestMethod]
        public async Task SinLineasPendientes_409_EnEnsayoYEnReal()
        {
            repo.Lineas.Add(Linea(1, "40001", 5, estado: 2));
            repo.Lineas.Add(Linea(2, "40002", 5, estado: -1));

            NestoBusinessException ensayo = await Lanza(() => Servicio().Crear("1", PEDIDO, new PeticionAlbaranCompraDTO(), "Santiago"));
            NestoBusinessException real = await Lanza(() => Servicio().Crear("1", PEDIDO, new PeticionAlbaranCompraDTO { Ensayo = false }, "Santiago"));

            foreach (NestoBusinessException ex in new[] { ensayo, real })
            {
                Assert.AreEqual(HttpStatusCode.Conflict, ex.StatusCode);
                Assert.AreEqual(ReglaAlbaranCompra.CODIGO_SIN_LINEAS, ex.GetErrorCode());
            }
            Assert.AreEqual(0, repo.Llamadas.Count);
        }

        [TestMethod]
        public async Task Real_StockInsuficiente_409ConDetalleYSinCrearNada()
        {
            repo.Lineas.Add(Linea(1, "40001", 5));
            repo.Lineas.Add(Linea(2, "37215", -20));
            repo.Stocks.Add(new StockAlmacenProducto { Almacen = "ALG", Producto = "37215", Stock = 16 });

            NestoBusinessException ex = await Lanza(() => Servicio().Crear("1", PEDIDO, new PeticionAlbaranCompraDTO { Ensayo = false }, "Santiago"));

            Assert.AreEqual(HttpStatusCode.Conflict, ex.StatusCode);
            Assert.AreEqual(ReglaAlbaranCompra.CODIGO_STOCK, ex.GetErrorCode());
            StringAssert.Contains(ex.Message, "37215 en ALG: hay 16, faltan 4");
            var detalle = (List<AvisoStockDevolucionDTO>)ex.Context.AdditionalData["lineas"];
            AvisoStockDevolucionDTO linea = detalle.Single();
            Assert.AreEqual(("37215", "ALG", PEDIDO, 16, 4), (linea.Producto, linea.Almacen, linea.Pedido, linea.Stock, linea.Falta));
            Assert.AreEqual(0, repo.Llamadas.Count, "ni transacción ni procedimiento");
            Assert.IsTrue(repo.Lineas.All(l => l.Estado == 1));
        }

        [TestMethod]
        public async Task Real_LineaRechazada_400SinCrearNada()
        {
            repo.Lineas.Add(Linea(1, "40001", 5));
            repo.Lineas.Add(Linea(2, "40002", 5, vistoBueno: false));

            NestoBusinessException ex = await Lanza(() => Servicio().Crear("1", PEDIDO,
                new PeticionAlbaranCompraDTO { Ensayo = false, Lineas = new List<int> { 1, 2 } }, "Santiago"));

            Assert.AreEqual(HttpStatusCode.BadRequest, ex.StatusCode);
            Assert.AreEqual(ReglaAlbaranCompra.CODIGO_LINEAS_RECHAZADAS, ex.GetErrorCode());
            Assert.AreEqual(0, repo.Llamadas.Count);
        }

        [TestMethod]
        public async Task Real_ElProcedimientoDiceStockNegativo_409ConElCodigoYTodoDeshecho()
        {
            repo.Lineas.Add(Linea(1, "37215", -5));
            repo.Stocks.Add(new StockAlmacenProducto { Almacen = "ALG", Producto = "37215", Stock = 16 });
            repo.FalloAlCrear = new Exception("Error al contabilizar el diario",
                new Exception("No se puede realizar la acción. Se quedaría un stock negativo. "));

            NestoBusinessException ex = await Lanza(() => Servicio().Crear("1", PEDIDO,
                new PeticionAlbaranCompraDTO { Ensayo = false, NumeroDocumentoProv = "A-77" }, "Santiago"));

            Assert.AreEqual(HttpStatusCode.Conflict, ex.StatusCode);
            Assert.AreEqual(ReglaAlbaranCompra.CODIGO_STOCK, ex.GetErrorCode());
            Assert.IsTrue(repo.Deshecho);
            Assert.IsNull(repo.Cabecera.NumeroDocumentoProv, "el documento se deshace con lo demás");
        }

        [TestMethod]
        public async Task Real_OtroErrorDelProcedimiento_ViajaTalCualYSeDeshace()
        {
            repo.Lineas.Add(Linea(1, "40001", 5));
            repo.FalloAlCrear = new Exception("Hay productos que necesitan el número de serie ");

            try
            {
                await Servicio().Crear("1", PEDIDO, new PeticionAlbaranCompraDTO { Ensayo = false }, "Santiago");
                Assert.Fail("Tenía que lanzar.");
            }
            catch (NestoBusinessException)
            {
                Assert.Fail("No es de stock: no se disfraza de 409.");
            }
            catch (Exception ex)
            {
                StringAssert.Contains(ex.Message, "número de serie");
            }
            Assert.IsTrue(repo.Deshecho);
        }

        [TestMethod]
        public void Validar_LineasNoPositivasODocumentoLargo_400()
        {
            Assert.IsNull(ReglaAlbaranCompra.Validar(null));
            Assert.IsNotNull(ReglaAlbaranCompra.Validar(new PeticionAlbaranCompraDTO { Lineas = new List<int> { 0 } }));
            Assert.IsNotNull(ReglaAlbaranCompra.Validar(new PeticionAlbaranCompraDTO { NumeroDocumentoProv = new string('X', 51) }));
        }

        [TestMethod]
        public void Sql_EnAlgSumaLaEmpresaEspejoYLasListasSoloLlevanEnteros()
        {
            Assert.IsTrue(ReglaAlbaranCompra.SumaEmpresaEspejo(" alg "));
            Assert.IsFalse(ReglaAlbaranCompra.SumaEmpresaEspejo("REI"));
            Assert.AreEqual("3,5", RepositorioAlbaranCompraSql.Lista(new[] { 3, 5, 3 }));
            Assert.AreEqual("-1", RepositorioAlbaranCompraSql.Lista(new int[0]));
            StringAssert.Contains(RepositorioAlbaranCompraSql.SQL_STOCKS, "v.ConEspejo = 1 AND e.Empresa = @p1");
            StringAssert.Contains(RepositorioAlbaranCompraSql.SQL_APARTAR, "Estado = 1 AND VistoBueno = 1");
        }

        #endregion

        #region Camino feliz

        [TestMethod]
        public async Task Real_TodasLasPendientes_CreaElAlbaranConUsuarioYCorte()
        {
            repo.Lineas.Add(Linea(1, "40001", 5, 50M));
            repo.Lineas.Add(Linea(2, "37215", -10, -100M));
            repo.Stocks.Add(new StockAlmacenProducto { Almacen = "ALG", Producto = "37215", Stock = 16 });

            ResultadoAlbaranCompraDTO r = await Servicio().Crear("1", PEDIDO,
                new PeticionAlbaranCompraDTO { Ensayo = false, NumeroDocumentoProv = " A-77 " }, @"NUEVAVISION\Santiago");

            Assert.IsFalse(r.Ensayo);
            Assert.AreEqual(125900, r.Albaran);
            Assert.IsTrue(repo.Confirmado);
            Assert.IsTrue(repo.Lineas.All(l => l.Estado == 2 && l.Albaran == 125900));
            Assert.AreEqual("A-77", repo.DocumentoGuardado);
            Assert.AreEqual("A-77", r.NumeroDocumentoProv);
            Assert.AreEqual(@"NUEVAVISION\Santiago", repo.UsuarioProcedimiento);
            Assert.AreEqual(AHORA, repo.CorteProcedimiento);
            CollectionAssert.AreEqual(new[] { "Documento", "Procedimiento" }, repo.Llamadas);
            Assert.IsTrue(repo.LecturasBloqueando.Contains(true), "dentro de la transacción se vuelve a leer bloqueando");
        }

        [TestMethod]
        public async Task Real_SoloUnasLineas_ApartaLasDemasYLasDejaComoEstaban()
        {
            repo.Lineas.Add(Linea(1, "40001", 5));
            repo.Lineas.Add(Linea(2, "40002", 5));
            repo.Lineas.Add(Linea(3, "40003", 5, vistoBueno: false));

            ResultadoAlbaranCompraDTO r = await Servicio().Crear("1", PEDIDO,
                new PeticionAlbaranCompraDTO { Ensayo = false, Lineas = new List<int> { 1 } }, "Santiago");

            CollectionAssert.AreEqual(new[] { 1 }, r.Lineas.Select(l => l.Id).ToArray());
            CollectionAssert.AreEqual(new[] { "Apartar 2", "Procedimiento", "Restaurar 2" }, repo.Llamadas);
            LineaPedidoCompraAlbaran dos = repo.Lineas.Single(l => l.Id == 2);
            Assert.AreEqual((short)1, dos.Estado);
            Assert.IsTrue(dos.VistoBueno);
            Assert.IsFalse(repo.Lineas.Single(l => l.Id == 3).VistoBueno, "la que no tenía visto bueno no se toca");
            Assert.AreEqual((short)2, repo.Lineas.Single(l => l.Id == 1).Estado);
        }

        [TestMethod]
        public async Task Real_ProcedimientoSinAlbaran_SeDeshace()
        {
            repo.Lineas.Add(Linea(1, "40001", 5));
            repo.SiguienteAlbaran = 0; // el procedimiento no crea nada

            try
            {
                await Servicio().Crear("1", PEDIDO, new PeticionAlbaranCompraDTO { Ensayo = false }, "Santiago");
                Assert.Fail("Tenía que lanzar.");
            }
            catch (InvalidOperationException)
            {
            }
            Assert.IsTrue(repo.Deshecho);
            Assert.IsFalse(repo.Confirmado);
        }

        #endregion

        #region Controlador y permisos

        private PedidosCompraAlbaranController Controlador(IPrincipal usuario) => new PedidosCompraAlbaranController(Servicio) { User = usuario };

        [TestMethod]
        public async Task Controlador_SinSesion_401YNoLlegaAlServicio()
        {
            repo.Lineas.Add(Linea(1, "40001", 5));
            var anonimo = new GenericPrincipal(new GenericIdentity(string.Empty), new string[0]);

            IHttpActionResult r = await Controlador(anonimo).PostAlbaran("1", PEDIDO, new PeticionAlbaranCompraDTO());

            var contenido = r as NegotiatedContentResult<string>;
            Assert.IsNotNull(contenido);
            Assert.AreEqual(HttpStatusCode.Unauthorized, contenido.StatusCode);
            Assert.AreEqual(0, repo.LecturasBloqueando.Count);
        }

        [TestMethod]
        public async Task Controlador_Identificado_200ConElEnsayo()
        {
            repo.Lineas.Add(Linea(1, "40001", 5));
            var usuario = new GenericPrincipal(new GenericIdentity(@"NUEVAVISION\Santiago", "Bearer"), new[] { @"NUEVAVISION\Compras" });

            IHttpActionResult r = await Controlador(usuario).PostAlbaran("1", PEDIDO, null);

            var ok = r as OkNegotiatedContentResult<ResultadoAlbaranCompraDTO>;
            Assert.IsNotNull(ok);
            Assert.IsTrue(ok.Content.Ensayo);
            Assert.AreEqual(1, ok.Content.Lineas.Count);
        }

        [TestMethod]
        public async Task Controlador_IdentificadoSinGrupo_403DeUstedYNoLlegaAlServicio()
        {
            repo.Lineas.Add(Linea(1, "40001", 5));
            var usuario = new GenericPrincipal(new GenericIdentity(@"NUEVAVISION\Ana", "Bearer"), new[] { "Vendedores", "Almacén" });

            IHttpActionResult r = await Controlador(usuario).PostAlbaran("1", PEDIDO, new PeticionAlbaranCompraDTO { Ensayo = true });

            var contenido = r as NegotiatedContentResult<string>;
            Assert.IsNotNull(contenido);
            Assert.AreEqual(HttpStatusCode.Forbidden, contenido.StatusCode);
            Assert.AreEqual(PedidosCompraAlbaranController.MENSAJE_SIN_PERMISO, contenido.Content);
            Assert.AreEqual(0, repo.LecturasBloqueando.Count);
        }

        [DataTestMethod]
        [DataRow("Compras", true)]
        [DataRow(@"NUEVAVISION\Administración", true)]
        [DataRow("Dirección", true)]
        [DataRow("Informática", true)]
        [DataRow("Almacén", false)]
        [DataRow("Vendedores", false)]
        [DataRow("Facturación", false)]
        public void PuedeCrear_SoloComprasAdministracionDireccionEInformatica(string grupo, bool esperado)
        {
            var usuario = new GenericPrincipal(new GenericIdentity("Alguien", "Bearer"), new[] { grupo });

            Assert.AreEqual(esperado, PedidosCompraAlbaranController.PuedeCrear(usuario));
        }

        [TestMethod]
        public void PuedeCrear_SinSesion_False()
        {
            var anonimo = new GenericPrincipal(new GenericIdentity(string.Empty), new[] { "Compras" });

            Assert.IsFalse(PedidosCompraAlbaranController.PuedeCrear(anonimo));
        }

        [TestMethod]
        public void GetPuedeCrear_DevuelveElBoolDeQuienLlama()
        {
            var compras = new GenericPrincipal(new GenericIdentity("Santiago", "Bearer"), new[] { "Compras" });
            var vendedora = new GenericPrincipal(new GenericIdentity("Ana", "Bearer"), new[] { "Vendedores" });

            Assert.IsTrue(((OkNegotiatedContentResult<bool>)Controlador(compras).GetPuedeCrear()).Content);
            Assert.IsFalse(((OkNegotiatedContentResult<bool>)Controlador(vendedora).GetPuedeCrear()).Content);
            System.Reflection.MethodInfo metodo = typeof(PedidosCompraAlbaranController).GetMethod(nameof(PedidosCompraAlbaranController.GetPuedeCrear));
            Assert.IsTrue(metodo.GetCustomAttributes(typeof(AuthorizeAttribute), true).Any());
            Assert.AreEqual("api/PedidosCompra/Albaran/PuedeCrear", ((RouteAttribute)metodo.GetCustomAttributes(typeof(RouteAttribute), true).Single()).Template);
        }

        [TestMethod]
        public void Controlador_LlevaAuthorizeYSuRuta()
        {
            System.Reflection.MethodInfo metodo = typeof(PedidosCompraAlbaranController).GetMethod(nameof(PedidosCompraAlbaranController.PostAlbaran));
            Assert.IsTrue(metodo.GetCustomAttributes(typeof(AuthorizeAttribute), true).Any());
            var ruta = (RouteAttribute)metodo.GetCustomAttributes(typeof(RouteAttribute), true).Single();
            Assert.AreEqual("api/PedidosCompra/{empresa}/{pedido:int}/Albaran", ruta.Template);
        }

        #endregion
    }
}
