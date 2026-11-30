using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Controllers;
using NestoAPI.Infraestructure.Exceptions;
using NestoAPI.Infraestructure.PedidosVenta;
using NestoAPI.Models;
using NestoAPI.Models.PedidosVenta;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Http;
using System.Web.Http.Results;

namespace NestoAPI.Tests.Infraestructure.PedidosVenta
{
    /// <summary>
    /// Pedidos 932041 y 932042 (30/11/26): Carlos creó desde la plantilla de Nesto un pedido de 16 líneas para el cliente 24236 y salieron
    /// dos idénticos. Dos POST del mismo usuario; el segundo, ~5 s después del primero, mientras el primero aún no había contestado (12 s).
    /// </summary>
    [TestClass]
    public class GuardaPedidoDuplicadoTests
    {
        private const string USUARIO = "NUEVAVISION\\Carlos";
        private DateTime reloj;
        private GuardaPedidoDuplicado guarda;
        private List<string> trazas;

        [TestInitialize]
        public void Preparar()
        {
            reloj = new DateTime(2026, 11, 30, 9, 59, 27);
            guarda = new GuardaPedidoDuplicado(() => reloj);
            trazas = new List<string>();
        }

        private sealed class ControladorFalso : ApiController
        {
        }

        private static PedidoVentaDTO Pedido(int lineas = 16)
        {
            var pedido = new PedidoVentaDTO
            {
                empresa = "1",
                cliente = "24236",
                contacto = "0",
                Usuario = USUARIO,
                formaPago = "RCB",
                plazosPago = "1/30",
                ruta = "FW",
                fecha = new DateTime(2026, 11, 30),
                comentarios = "Bellsur"
            };
            for (int i = 0; i < lineas; i++)
            {
                pedido.Lineas.Add(new LineaPedidoVentaDTO
                {
                    tipoLinea = 1,
                    Producto = (40000 + i).ToString(),
                    Cantidad = 1 + i % 3,
                    PrecioUnitario = 10.5M + i,
                    DescuentoLinea = i % 2 == 0 ? 0.1M : 0M,
                    almacen = "ALG",
                    fechaEntrega = new DateTime(2026, 11, 30)
                });
            }
            return pedido;
        }

        private static IHttpActionResult Creado(int numero)
        {
            var dto = Pedido();
            dto.numero = numero;
            return new CreatedAtRouteNegotiatedContentResult<PedidoVentaDTO>("DefaultApi", new Dictionary<string, object> { { "id", numero } },
                dto, new ControladorFalso());
        }

        private IHttpActionResult Repetir(PedidoVentaDTO pedido) => new OkNegotiatedContentResult<PedidoVentaDTO>(pedido, new ControladorFalso());

        private static int NumeroDe(IHttpActionResult resultado)
            => resultado is CreatedAtRouteNegotiatedContentResult<PedidoVentaDTO> c ? c.Content.numero
                : resultado is OkNegotiatedContentResult<PedidoVentaDTO> o ? o.Content.numero : -1;

        private Task<IHttpActionResult> Ejecutar(PedidoVentaDTO pedido, Func<Task<IHttpActionResult>> crear, string usuario = USUARIO, TimeSpan? espera = null)
            => guarda.Ejecutar(GuardaPedidoDuplicado.Huella(pedido, usuario), crear, Repetir, trazas.Add, espera);

        // ---- Huella ----

        [TestMethod]
        public void Huella_ElMismoPedido_DaLaMismaHuella()
        {
            Assert.AreEqual(GuardaPedidoDuplicado.Huella(Pedido(), USUARIO), GuardaPedidoDuplicado.Huella(Pedido(), USUARIO));
        }

        [TestMethod]
        public void Huella_ElOrdenDeLasLineasNoCuenta_NiLosEspaciosDeRelleno()
        {
            PedidoVentaDTO otro = Pedido();
            List<LineaPedidoVentaDTO> lineas = otro.Lineas.Reverse().ToList();
            otro.Lineas.Clear();
            lineas.ForEach(otro.Lineas.Add);
            otro.cliente = "24236     ";
            Assert.AreEqual(GuardaPedidoDuplicado.Huella(Pedido(), USUARIO), GuardaPedidoDuplicado.Huella(otro, USUARIO));
        }

        [TestMethod]
        public void Huella_CualquierDiferencia_DaOtraHuella()
        {
            string base_ = GuardaPedidoDuplicado.Huella(Pedido(), USUARIO);
            var cambios = new List<Action<PedidoVentaDTO>>
            {
                p => p.Lineas.First().Cantidad += 1,
                p => p.Lineas.First().PrecioUnitario += 0.01M,
                p => p.Lineas.First().DescuentoLinea = 0.05M,
                p => p.Lineas.First().DescuentoProducto = 0.05M,
                p => p.Lineas.First().AplicarDescuento = false,
                p => p.Lineas.First().Producto = "99999",
                p => p.Lineas.First().tipoLinea = 2,
                p => p.Lineas.First().almacen = "REI",
                p => p.Lineas.First().texto = "otro texto",
                p => p.Lineas.Remove(p.Lineas.Last()),
                p => p.suPedido = "PO-1",
                p => p.comentarios = "otro",
                p => p.EsPresupuesto = true,
                p => p.contacto = "1",
                p => p.cliente = "15191",
                p => p.empresa = "3",
                p => p.notaEntrega = true,
                p => p.Prepagos.Add(new PrepagoDTO { Importe = 100 })
            };
            foreach (Action<PedidoVentaDTO> cambio in cambios)
            {
                PedidoVentaDTO otro = Pedido();
                cambio(otro);
                Assert.AreNotEqual(base_, GuardaPedidoDuplicado.Huella(otro, USUARIO));
            }
        }

        [TestMethod]
        public void Huella_OtroUsuario_DaOtraHuella()
        {
            Assert.AreNotEqual(GuardaPedidoDuplicado.Huella(Pedido(), USUARIO), GuardaPedidoDuplicado.Huella(Pedido(), "NUEVAVISION\\Laura"));
        }

        [TestMethod]
        public void Huella_SinPedidoOSinUsuario_EsNull()
        {
            Assert.IsNull(GuardaPedidoDuplicado.Huella(null, USUARIO));
            Assert.IsNull(GuardaPedidoDuplicado.Huella(Pedido(), " "));
        }

        // ---- Guarda ----

        [TestMethod]
        public async Task SegundoMientrasElPrimeroSigueEnCurso_EsperaYDevuelveElMismoPedido()
        {
            var primeroPuedeTerminar = new TaskCompletionSource<bool>();
            int creados = 0;
            Func<Task<IHttpActionResult>> crear = async () =>
            {
                int n = Interlocked.Increment(ref creados);
                await primeroPuedeTerminar.Task.ConfigureAwait(false);
                return Creado(932040 + n);
            };

            Task<IHttpActionResult> primero = Ejecutar(Pedido(), crear);
            reloj = reloj.AddSeconds(5);
            Task<IHttpActionResult> segundo = Ejecutar(Pedido(), crear);
            Assert.IsFalse(segundo.IsCompleted, "el segundo espera al primero");

            primeroPuedeTerminar.SetResult(true);
            IHttpActionResult r1 = await primero;
            IHttpActionResult r2 = await segundo;

            Assert.AreEqual(1, creados, "solo se crea un pedido");
            Assert.AreEqual(932041, NumeroDe(r1));
            Assert.AreEqual(932041, NumeroDe(r2));
            Assert.AreEqual(1, trazas.Count);
            StringAssert.Contains(trazas[0], "[Pedido duplicado]");
            StringAssert.Contains(trazas[0], "932041");
            StringAssert.Contains(trazas[0], "en curso");
        }

        [TestMethod]
        public async Task SegundoTrasTerminarElPrimero_DentroDeLaVentana_DevuelveElMismoPedido()
        {
            int creados = 0;
            Func<Task<IHttpActionResult>> crear = () => Task.FromResult(Creado(932040 + Interlocked.Increment(ref creados)));

            IHttpActionResult r1 = await Ejecutar(Pedido(), crear);
            reloj = reloj.AddSeconds(30);
            IHttpActionResult r2 = await Ejecutar(Pedido(), crear);

            Assert.AreEqual(1, creados);
            Assert.AreEqual(932041, NumeroDe(r2));
            Assert.IsInstanceOfType(r1, typeof(CreatedAtRouteNegotiatedContentResult<PedidoVentaDTO>));
            Assert.AreEqual(1, trazas.Count);
        }

        [TestMethod]
        public async Task SegundoFueraDeLaVentana_CreaOtroPedido()
        {
            int creados = 0;
            Func<Task<IHttpActionResult>> crear = () => Task.FromResult(Creado(932040 + Interlocked.Increment(ref creados)));

            _ = await Ejecutar(Pedido(), crear);
            reloj = reloj.Add(GuardaPedidoDuplicado.VENTANA).AddSeconds(1);
            IHttpActionResult r2 = await Ejecutar(Pedido(), crear);

            Assert.AreEqual(2, creados);
            Assert.AreEqual(932042, NumeroDe(r2));
            Assert.AreEqual(0, trazas.Count);
        }

        [TestMethod]
        public async Task PrimeroFallaConExcepcion_ElSegundoPasaConNormalidad()
        {
            var primeroPuedeTerminar = new TaskCompletionSource<bool>();
            int llamadas = 0;
            Func<Task<IHttpActionResult>> crear = async () =>
            {
                if (Interlocked.Increment(ref llamadas) == 1)
                {
                    await primeroPuedeTerminar.Task.ConfigureAwait(false);
                    throw new InvalidOperationException("no pasa la validación");
                }
                return Creado(932042);
            };

            Task<IHttpActionResult> primero = Ejecutar(Pedido(), crear);
            Task<IHttpActionResult> segundo = Ejecutar(Pedido(), crear);
            primeroPuedeTerminar.SetResult(true);

            _ = await Assert.ThrowsExceptionAsync<InvalidOperationException>(() => primero);
            Assert.AreEqual(932042, NumeroDe(await segundo));
            Assert.AreEqual(2, llamadas);
            Assert.AreEqual(0, trazas.Count);
        }

        [TestMethod]
        public async Task PrimeroDevuelveUnError_ElSiguienteVuelveACrear()
        {
            int llamadas = 0;
            Func<Task<IHttpActionResult>> crear = () => Task.FromResult<IHttpActionResult>(
                Interlocked.Increment(ref llamadas) == 1 ? new BadRequestErrorMessageResult("falta el P.O.", new ControladorFalso()) : Creado(932042));

            Assert.IsInstanceOfType(await Ejecutar(Pedido(), crear), typeof(BadRequestErrorMessageResult));
            Assert.AreEqual(932042, NumeroDe(await Ejecutar(Pedido(), crear)));
            Assert.AreEqual(2, llamadas);
        }

        [TestMethod]
        public async Task OtroUsuarioConElMismoPedido_CreaElSuyo()
        {
            int creados = 0;
            Func<Task<IHttpActionResult>> crear = () => Task.FromResult(Creado(932040 + Interlocked.Increment(ref creados)));

            _ = await Ejecutar(Pedido(), crear);
            IHttpActionResult r2 = await Ejecutar(Pedido(), crear, usuario: "NUEVAVISION\\Laura");

            Assert.AreEqual(2, creados);
            Assert.AreEqual(932042, NumeroDe(r2));
        }

        [TestMethod]
        public async Task PedidoDistinto_NoSeConfundeConElPrimero()
        {
            int creados = 0;
            Func<Task<IHttpActionResult>> crear = () => Task.FromResult(Creado(932040 + Interlocked.Increment(ref creados)));
            PedidoVentaDTO otro = Pedido();
            otro.Lineas.First().Cantidad = 7;

            _ = await Ejecutar(Pedido(), crear);
            _ = await Ejecutar(otro, crear);

            Assert.AreEqual(2, creados);
        }

        [TestMethod]
        public async Task PrimeroQueNoTerminaNunca_ElSegundoRecibe409SinCrearOtro()
        {
            var nunca = new TaskCompletionSource<IHttpActionResult>();
            int llamadas = 0;
            Func<Task<IHttpActionResult>> crear = () =>
            {
                _ = Interlocked.Increment(ref llamadas);
                return nunca.Task;
            };

            _ = Ejecutar(Pedido(), crear);
            NestoBusinessException ex = await Assert.ThrowsExceptionAsync<NestoBusinessException>(
                () => Ejecutar(Pedido(), crear, espera: TimeSpan.FromMilliseconds(50)));

            Assert.AreEqual(HttpStatusCode.Conflict, ex.StatusCode);
            Assert.AreEqual(GuardaPedidoDuplicado.CODIGO_DUPLICADO, ex.Context.ErrorCode);
            Assert.AreEqual(1, llamadas);
            nunca.SetResult(Creado(932041));
        }

        [TestMethod]
        public async Task Concurrencia_DiezALaVez_SoloSeCreaUno()
        {
            var puedeTerminar = new TaskCompletionSource<bool>();
            int creados = 0;
            Func<Task<IHttpActionResult>> crear = async () =>
            {
                int n = Interlocked.Increment(ref creados);
                await puedeTerminar.Task.ConfigureAwait(false);
                return Creado(932040 + n);
            };
            var huella = GuardaPedidoDuplicado.Huella(Pedido(), USUARIO);
            var trazasConcurrentes = new System.Collections.Concurrent.ConcurrentBag<string>();

            Task<IHttpActionResult>[] tareas = Enumerable.Range(0, 10)
                .Select(_ => Task.Run(() => guarda.Ejecutar(huella, crear, Repetir, trazasConcurrentes.Add)))
                .ToArray();
            await Task.Delay(100);
            puedeTerminar.SetResult(true);
            IHttpActionResult[] resultados = await Task.WhenAll(tareas);

            Assert.AreEqual(1, creados);
            Assert.IsTrue(resultados.All(r => NumeroDe(r) == 932041));
            Assert.AreEqual(9, trazasConcurrentes.Count);
        }

        [TestMethod]
        public async Task Limpiar_QuitaLasTerminadasFueraDeLaVentana()
        {
            _ = await Ejecutar(Pedido(), () => Task.FromResult(Creado(932041)));
            Assert.AreEqual(1, guarda.Count);
            reloj = reloj.Add(GuardaPedidoDuplicado.VENTANA).AddSeconds(1);
            guarda.Limpiar();
            Assert.AreEqual(0, guarda.Count);
        }

        // ---- El endpoint ----

        [TestMethod]
        public void Endpoint_ElPostHttpEsElDeLaGuarda_YElNucleoNoEsUnaAccion()
        {
            MethodInfo nucleo = typeof(PedidosVentaController).GetMethod(nameof(PedidosVentaController.PostPedidoVenta));
            MethodInfo endpoint = typeof(PedidosVentaController).GetMethod(nameof(PedidosVentaController.PostPedidoVentaUnaVez));
            Assert.IsNotNull(nucleo.GetCustomAttribute<NonActionAttribute>(), "los caminos internos llaman al núcleo sin guarda");
            Assert.IsNotNull(endpoint.GetCustomAttribute<HttpPostAttribute>());
            Assert.IsNull(endpoint.GetCustomAttribute<RouteAttribute>(), "POST api/PedidosVenta sigue por la ruta por defecto");
        }
    }

    [TestClass]
    public class CorreoPedidoFotosALaVezTests
    {
        [TestMethod]
        public async Task PorProductoALaVez_UnaVezPorProducto_SoloLineasDeProducto_YTodasALaVez()
        {
            var lineas = new List<LineaPedidoVentaDTO>
            {
                new LineaPedidoVentaDTO { tipoLinea = Constantes.TiposLineaVenta.PRODUCTO, Producto = "40001" },
                new LineaPedidoVentaDTO { tipoLinea = Constantes.TiposLineaVenta.PRODUCTO, Producto = "40002" },
                new LineaPedidoVentaDTO { tipoLinea = Constantes.TiposLineaVenta.PRODUCTO, Producto = "40001" },
                new LineaPedidoVentaDTO { tipoLinea = Constantes.TiposLineaVenta.CUENTA_CONTABLE, Producto = "62400002" }
            };
            var pedidos = new System.Collections.Concurrent.ConcurrentBag<string>();
            var soltar = new TaskCompletionSource<bool>();
            Task<IReadOnlyDictionary<string, string>> tarea = NestoAPI.Infraestructure.GestorPresupuestos.PorProductoALaVez(lineas, async p =>
            {
                pedidos.Add(p);
                await soltar.Task.ConfigureAwait(false);
                return "img/" + p;
            });
            Assert.AreEqual(2, pedidos.Count, "las dos peticiones salen sin esperar a la primera");
            soltar.SetResult(true);
            IReadOnlyDictionary<string, string> rutas = await tarea;

            Assert.AreEqual(2, rutas.Count);
            Assert.AreEqual("img/40001", rutas["40001"]);
            Assert.AreEqual("img/40002", rutas["40002"]);
        }
    }

    [TestClass]
    public class CronometroFasesPedidoTests
    {
        [TestMethod]
        public void PorDebajoDelUmbral_NoDiceNada()
        {
            TimeSpan t = TimeSpan.Zero;
            var crono = new CronometroFasesPedido(() => t);
            t = TimeSpan.FromSeconds(1);
            crono.Marcar("líneas");
            Assert.IsNull(crono.MensajeSiLento(932041, "24236", "0", 16, "Carlos"));
        }

        [TestMethod]
        public void PorEncimaDelUmbral_DaElDesgloseYLaFaseMasLenta()
        {
            TimeSpan t = TimeSpan.Zero;
            var crono = new CronometroFasesPedido(() => t);
            t = TimeSpan.FromSeconds(1);
            crono.Marcar("líneas");
            t = TimeSpan.FromSeconds(9);
            crono.Marcar("correo del pedido");
            t = TimeSpan.FromSeconds(12);
            crono.Marcar("NIF (AEAT)");

            string mensaje = crono.MensajeSiLento(932041, "24236   ", "0  ", 16, "NUEVAVISION\\Carlos");

            StringAssert.StartsWith(mensaje, CronometroFasesPedido.PREFIJO_TRAZA);
            StringAssert.Contains(mensaje, "Pedido 932041 del cliente 24236/0 (16 líneas");
            StringAssert.Contains(mensaje, "12,00 s en crearse");
            StringAssert.Contains(mensaje, "lo más lento, correo del pedido (8,00 s)");
            StringAssert.Contains(mensaje, "líneas 1,00 s · correo del pedido 8,00 s · NIF (AEAT) 3,00 s");
        }

        [TestMethod]
        public void LaMismaFaseDosVeces_SeSuma()
        {
            TimeSpan t = TimeSpan.Zero;
            var crono = new CronometroFasesPedido(() => t);
            t = TimeSpan.FromSeconds(2);
            crono.Marcar("portes");
            t = TimeSpan.FromSeconds(3);
            crono.Marcar("otra");
            t = TimeSpan.FromSeconds(6);
            crono.Marcar("portes");
            Assert.AreEqual(TimeSpan.FromSeconds(5), crono.Fases.Single(f => f.Key == "portes").Value);
        }
    }
}
