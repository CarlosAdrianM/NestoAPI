using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Controllers;
using NestoAPI.Infraestructure.Exceptions;
using NestoAPI.Infraestructure.PedidosCompra;
using NestoAPI.Infraestructure.Seguridad;
using NestoAPI.Models.PedidosCompra;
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
    /// <summary>NestoAPI#929: POST api/PedidosCompra/{empresa}/{pedido}/Factura (facturar un pedido de compra que ya tiene albarán).</summary>
    [TestClass]
    public class FacturaPedidoCompraTests
    {
        private const int PEDIDO = 221022;
        private static readonly DateTime HOY = new DateTime(2026, 12, 17);

        private Repositorio repo;

        [TestInitialize]
        public void Preparar()
        {
            repo = new Repositorio();
            repo.Lineas.Add(new LineaPedidoCompraFactura { Id = 1, TipoLinea = "2", Producto = "62900000", Texto = "Mantenimiento", Cantidad = 1, Estado = 2, BaseImponible = 100M, Iva = "G21" });
        }

        private class Lector : ILectorDatosFacturaCompra
        {
            public List<CuentaPlanCompra> Cuentas = new List<CuentaPlanCompra>
            {
                new CuentaPlanCompra { Cuenta = "62900000", Nombre = "Otros servicios" },
                new CuentaPlanCompra { Cuenta = "47200021", Nombre = "IVA" }
            };

            public Task<PlazoPagoCompra> LeerPlazo(string empresa, string plazo) => Task.FromResult(new PlazoPagoCompra { Plazo = plazo, NumeroPlazos = 1 });
            public Task<List<CuentasGrupoCompra>> LeerCuentasGrupos(string empresa, IReadOnlyCollection<string> grupos)
                => Task.FromResult(new List<CuentasGrupoCompra>());
            public CuentasEmpresaCompra CuentasEmpresa = new CuentasEmpresaCompra { ProveedorIrpf = "IRPF", ContactoProveedorIrpf = "0" };
            public Task<CuentasEmpresaCompra> LeerCuentasEmpresa(string empresa) => Task.FromResult(CuentasEmpresa);
            public Task<List<ParametroIvaCompra>> LeerParametrosIva(string empresa, string ivaCabecera)
                => Task.FromResult(new List<ParametroIvaCompra> { new ParametroIvaCompra { CodigoIva = "G21", PorcentajeIva = 0.21M, CuentaSoportado = "47200021" } });
            public Task<List<CuentaPlanCompra>> LeerCuentas(string empresa, IReadOnlyCollection<string> cuentas)
                => Task.FromResult(Cuentas.Where(c => cuentas.Contains(c.Cuenta)).ToList());
        }

        private class Repositorio : IRepositorioFacturaPedidoCompra
        {
            public CabeceraPedidoCompraFactura Cabecera = new CabeceraPedidoCompraFactura { Pedido = PEDIDO, Proveedor = "1234", Iva = "G21", FormaPago = "TRN", PlazosPago = "CONTADO" };
            public List<LineaPedidoCompraFactura> Lineas = new List<LineaPedidoCompraFactura>();
            public CrearFacturaCmpResponse YaRegistrada;
            public ComprobacionFechaCompra Fecha = new ComprobacionFechaCompra { EsValida = true };
            public List<string> Llamadas = new List<string>();
            public List<bool> Lecturas = new List<bool>();
            public bool Confirmado;
            public bool Deshecho;
            public string Documento;
            public DateTime? FechaProcedimiento;
            public bool MarcarFactura = true;
            public List<Action> TrasConfirmar = new List<Action>();

            public ILectorDatosFacturaCompra Lector { get; } = new Lector();
            public IRepositorioPagoFacturaCompra Pago { get; set; }
            public string UsuarioContable(string usuario) => usuario;

            public Task<CabeceraPedidoCompraFactura> LeerPedido(string empresa, int pedido) => Task.FromResult(pedido == PEDIDO ? Cabecera : null);

            public Task<List<LineaPedidoCompraFactura>> LeerLineas(string empresa, int pedido, bool bloqueando)
            {
                Lecturas.Add(bloqueando);
                return Task.FromResult(Lineas.ToList());
            }

            public Task<CrearFacturaCmpResponse> BuscarFacturaExistente(string empresa, string proveedor, string numero) => Task.FromResult(YaRegistrada);

            public Task<ComprobacionFechaCompra> ComprobarFecha(string empresa, DateTime fecha, string usuario) => Task.FromResult(Fecha);

            public async Task<T> TodoONada<T>(string operacion, Func<Action<Action>, Task<T>> cuerpo, Func<Task<string>> postcondicion)
            {
                var efectos = new List<Action>();
                try
                {
                    T r = await cuerpo(efectos.Add);
                    string motivo = await postcondicion();
                    if (motivo != null)
                    {
                        throw new NestoAPI.Infraestructure.PostcondicionIncumplidaException(operacion, motivo);
                    }
                    Confirmado = true;
                    efectos.ForEach(e => e());
                    return r;
                }
                catch
                {
                    Deshecho = true;
                    throw;
                }
            }

            public Task FijarNumeroDocumentoProv(string empresa, int pedido, string numero)
            {
                Llamadas.Add("Documento");
                Documento = numero;
                return Task.CompletedTask;
            }

            public Task<CrearFacturaCmpResponse> CrearFactura(string empresa, int pedido, DateTime fecha, string usuario)
            {
                Llamadas.Add("Procedimiento");
                FechaProcedimiento = fecha;
                if (MarcarFactura)
                {
                    foreach (LineaPedidoCompraFactura l in Lineas.Where(x => x.Estado == 2))
                    {
                        l.Estado = 4;
                        l.Factura = "900";
                    }
                }
                return Task.FromResult(new CrearFacturaCmpResponse { Exito = true, Factura = 900, AsientoFactura = 77, ImporteFactura = 121M });
            }

            public Task<string> Comprobar(string empresa, int pedido, int factura, IReadOnlyCollection<int> entran)
                => Task.FromResult(Lineas.Any(l => entran.Contains(l.Id) && l.Factura != factura.ToString()) ? "no han quedado en la factura" : null);

            public void TrasFacturar(string empresa, int pedido) => Llamadas.Add("PrecioMedio");
            public FacturaCompraDocumento Enlazada;
            public void EnlazarDocumentos(FacturaCompraDocumento factura) => Enlazada = factura;
        }

        private ServicioFacturaPedidoCompra Servicio() => new ServicioFacturaPedidoCompra(repo, () => HOY);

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

        [TestMethod]
        public async Task Ensayo_PorDefecto_NoEscribeYDaLaPrevision()
        {
            ResultadoFacturaCompraDTO r = await Servicio().Crear("1", PEDIDO, new PeticionFacturaCompraDTO { NumeroFactura = "F-77" }, "Carlos");

            Assert.IsTrue(r.Ensayo);
            Assert.IsNull(r.Factura);
            Assert.AreEqual(121M, r.ImporteFactura);
            Assert.AreEqual(HOY, r.Fecha);
            Assert.AreEqual("62900000", r.Previsualizacion.Lineas.Single().Cuenta);
            Assert.IsTrue(r.PuedeCrearse);
            Assert.AreEqual(0, repo.Llamadas.Count);
            Assert.IsFalse(repo.Lecturas.Any(b => b), "El ensayo no bloquea");
        }

        [TestMethod]
        public async Task Ensayo_LineasSinAlbaran_NoEntranYSeCuentan()
        {
            repo.Lineas.Add(new LineaPedidoCompraFactura { Id = 2, TipoLinea = "2", Producto = "62900000", Estado = 1, BaseImponible = 50M, Iva = "G21" });
            repo.Lineas.Add(new LineaPedidoCompraFactura { Id = 3, TipoLinea = "2", Producto = "62900000", Estado = 4, Factura = "800", BaseImponible = 70M, Iva = "G21" });

            ResultadoFacturaCompraDTO r = await Servicio().Crear("1", PEDIDO, new PeticionFacturaCompraDTO { NumeroFactura = "F-77" }, "Carlos");

            Assert.AreEqual(1, r.Previsualizacion.Lineas.Count);
            Assert.AreEqual(1, r.LineasSinAlbaran);
            Assert.AreEqual(121M, r.ImporteFactura);
        }

        [TestMethod]
        public async Task SinNumeroDeFactura_400()
        {
            NestoBusinessException ex = await Lanza(() => Servicio().Crear("1", PEDIDO, new PeticionFacturaCompraDTO(), "Carlos"));

            Assert.AreEqual(HttpStatusCode.BadRequest, ex.StatusCode);
            Assert.AreEqual(ReglaFacturaPedidoCompra.CODIGO_PETICION, ex.Context.ErrorCode);
        }

        [TestMethod]
        public async Task NumeroDeMasDe20_400()
        {
            NestoBusinessException ex = await Lanza(() => Servicio().Crear("1", PEDIDO, new PeticionFacturaCompraDTO { NumeroFactura = new string('9', 21) }, "Carlos"));

            Assert.AreEqual(HttpStatusCode.BadRequest, ex.StatusCode);
        }

        [TestMethod]
        public async Task PedidoQueNoExiste_404()
        {
            NestoBusinessException ex = await Lanza(() => Servicio().Crear("1", 1, new PeticionFacturaCompraDTO { NumeroFactura = "F" }, "Carlos"));

            Assert.AreEqual(HttpStatusCode.NotFound, ex.StatusCode);
        }

        [TestMethod]
        public async Task SinLineasConAlbaran_409QuePideElAlbaran()
        {
            repo.Lineas[0].Estado = 1;

            NestoBusinessException ex = await Lanza(() => Servicio().Crear("1", PEDIDO, new PeticionFacturaCompraDTO { NumeroFactura = "F" }, "Carlos"));

            Assert.AreEqual(HttpStatusCode.Conflict, ex.StatusCode);
            Assert.AreEqual(ReglaFacturaPedidoCompra.CODIGO_SIN_ALBARAN, ex.Context.ErrorCode);
            StringAssert.Contains(ex.Message, "cree antes el albarán");
        }

        [TestMethod]
        public async Task Real_FacturaYaRegistrada_409YNoCreaNada()
        {
            repo.YaRegistrada = new CrearFacturaCmpResponse { Factura = 500 };

            NestoBusinessException ex = await Lanza(() => Servicio().Crear("1", PEDIDO, new PeticionFacturaCompraDTO { Ensayo = false, NumeroFactura = "F" }, "Carlos"));

            Assert.AreEqual(HttpStatusCode.Conflict, ex.StatusCode);
            Assert.AreEqual(ReglaFacturaPedidoCompra.CODIGO_YA_REGISTRADA, ex.Context.ErrorCode);
            Assert.AreEqual(0, repo.Llamadas.Count);
        }

        [TestMethod]
        public async Task Real_FechaDeComprasCerrada_409ConLaPropuesta()
        {
            repo.Fecha = new ComprobacionFechaCompra { EsValida = false, FechaPropuesta = new DateTime(2027, 1, 1) };

            NestoBusinessException ex = await Lanza(() => Servicio().Crear("1", PEDIDO, new PeticionFacturaCompraDTO { Ensayo = false, NumeroFactura = "F" }, "Carlos"));

            Assert.AreEqual(ReglaFacturaPedidoCompra.CODIGO_FECHA, ex.Context.ErrorCode);
            Assert.AreEqual(new DateTime(2027, 1, 1), ex.Context.AdditionalData["fechaPropuesta"]);
            Assert.AreEqual(0, repo.Llamadas.Count);
        }

        [TestMethod]
        public async Task Ensayo_FechaDeComprasCerrada_DaLaPropuestaSinLanzar()
        {
            repo.Fecha = new ComprobacionFechaCompra { EsValida = false, FechaPropuesta = new DateTime(2027, 1, 1) };

            ResultadoFacturaCompraDTO r = await Servicio().Crear("1", PEDIDO, new PeticionFacturaCompraDTO { NumeroFactura = "F" }, "Carlos");

            Assert.IsFalse(r.PuedeCrearse);
            Assert.AreEqual(new DateTime(2027, 1, 1), r.Previsualizacion.FechaPropuesta);
        }

        [TestMethod]
        public async Task Real_TotalQueNoCoincide_409()
        {
            NestoBusinessException ex = await Lanza(() => Servicio().Crear("1", PEDIDO, new PeticionFacturaCompraDTO { Ensayo = false, NumeroFactura = "F", TotalEsperado = 120M }, "Carlos"));

            Assert.AreEqual(ReglaFacturaPedidoCompra.CODIGO_TOTAL, ex.Context.ErrorCode);
            Assert.AreEqual(0, repo.Llamadas.Count);
        }

        [TestMethod]
        public async Task Real_CuentaAnulada_409()
        {
            ((Lector)repo.Lector).Cuentas[0].Estado = -1;

            NestoBusinessException ex = await Lanza(() => Servicio().Crear("1", PEDIDO, new PeticionFacturaCompraDTO { Ensayo = false, NumeroFactura = "F" }, "Carlos"));

            Assert.AreEqual(ReglaFacturaPedidoCompra.CODIGO_NO_CONTABILIZABLE, ex.Context.ErrorCode);
            StringAssert.Contains(ex.Message, "62900000");
        }

        [TestMethod]
        public async Task Real_CreaLaFacturaConElNumeroYLaFechaYEncolaElPrecioMedio()
        {
            ResultadoFacturaCompraDTO r = await Servicio().Crear("1", PEDIDO,
                new PeticionFacturaCompraDTO { Ensayo = false, NumeroFactura = " F-77 ", Fecha = new DateTime(2026, 12, 10), TotalEsperado = 121M }, "Carlos");

            Assert.IsFalse(r.Ensayo);
            Assert.AreEqual(900, r.Factura);
            Assert.AreEqual(77, r.Asiento);
            Assert.AreEqual("F-77", repo.Documento);
            Assert.AreEqual(new DateTime(2026, 12, 10), repo.FechaProcedimiento);
            CollectionAssert.AreEqual(new[] { "Documento", "Procedimiento", "PrecioMedio" }, repo.Llamadas);
            Assert.AreEqual("F-77|900|77|" + PEDIDO, $"{repo.Enlazada.NumeroDocumentoProv}|{repo.Enlazada.Factura}|{repo.Enlazada.Asiento}|{repo.Enlazada.Pedido}", "NestoAPI#934");
            Assert.IsTrue(repo.Confirmado);
            Assert.IsTrue(repo.Lecturas.Last(), "Dentro de la transacción se lee bloqueando");
            StringAssert.Contains(r.Mensaje, "900");
        }

        [TestMethod]
        public async Task Real_ElNumeroYaEstabaEnElPedido_NoLoReescribe()
        {
            repo.Cabecera.NumeroDocumentoProv = "F-77";

            await Servicio().Crear("1", PEDIDO, new PeticionFacturaCompraDTO { Ensayo = false, NumeroFactura = "F-77" }, "Carlos");

            CollectionAssert.AreEqual(new[] { "Procedimiento", "PrecioMedio" }, repo.Llamadas);
        }

        [TestMethod]
        public async Task Real_ElProcedimientoNoFacturaLasLineas_SeDeshaceTodo()
        {
            repo.MarcarFactura = false;

            await Assert.ThrowsExceptionAsync<NestoAPI.Infraestructure.PostcondicionIncumplidaException>(
                () => Servicio().Crear("1", PEDIDO, new PeticionFacturaCompraDTO { Ensayo = false, NumeroFactura = "F" }, "Carlos"));

            Assert.IsTrue(repo.Deshecho);
            Assert.IsFalse(repo.Llamadas.Contains("PrecioMedio"), "Lo de después de confirmar no se hace");
            Assert.IsNull(repo.Enlazada);
        }

        #region Controlador y permisos

        private PedidosCompraFacturaController Controlador(IPrincipal usuario) => new PedidosCompraFacturaController(Servicio) { User = usuario };

        [TestMethod]
        public async Task Controlador_IdentificadoSinGrupo_403()
        {
            var usuario = new GenericPrincipal(new GenericIdentity("Ana", "Bearer"), new[] { "Vendedores" });

            IHttpActionResult r = await Controlador(usuario).PostFactura("1", PEDIDO, new PeticionFacturaCompraDTO { NumeroFactura = "F" });

            var contenido = r as NegotiatedContentResult<string>;
            Assert.AreEqual(HttpStatusCode.Forbidden, contenido.StatusCode);
            Assert.AreEqual(0, repo.Lecturas.Count);
        }

        [TestMethod]
        public async Task Controlador_Compras_200ConElEnsayo()
        {
            var usuario = new GenericPrincipal(new GenericIdentity("Santiago", "Bearer"), new[] { "Compras" });

            IHttpActionResult r = await Controlador(usuario).PostFactura("1", PEDIDO, new PeticionFacturaCompraDTO { NumeroFactura = "F" });

            Assert.IsTrue(((OkNegotiatedContentResult<ResultadoFacturaCompraDTO>)r).Content.Ensayo);
        }

        [TestMethod]
        public void Controlador_CerradoYConLasRutas()
        {
            Type tipo = typeof(PedidosCompraFacturaController);
            Assert.IsTrue(tipo.GetCustomAttributes(typeof(AuthorizeAttribute), true).Any());
            Assert.IsTrue(tipo.GetCustomAttributes(typeof(CerradoAClientesTiendaAttribute), true).Any());
            Assert.AreEqual("api/PedidosCompra/Factura/PuedeCrear",
                ((RouteAttribute)tipo.GetMethod(nameof(PedidosCompraFacturaController.GetPuedeCrear)).GetCustomAttributes(typeof(RouteAttribute), true).Single()).Template);
            var compras = new GenericPrincipal(new GenericIdentity("Santiago", "Bearer"), new[] { "Compras" });
            Assert.IsTrue(((OkNegotiatedContentResult<bool>)Controlador(compras).GetPuedeCrear()).Content);
        }

        #endregion
    }
}
