using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Controllers;
using NestoAPI.Infraestructure.PedidosCompra;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Security.Principal;
using System.Threading.Tasks;
using System.Web.Http.Results;

namespace NestoAPI.Tests.Infrastructure.PedidosCompra
{
    /// <summary>
    /// NestoAPI#857 (Carlos 30/11/26: «Añadir la llamada a la API»): PUT api/PedidosCompra/{empresa}/{pedido}/FechaRecepcion. Caso: se quiso
    /// poner el 30/11 en el 220956 y no había cómo.
    /// </summary>
    [TestClass]
    public class FechaRecepcionManualTests
    {
        private const int PEDIDO = 220956;
        private static readonly DateTime HOY = new DateTime(2026, 11, 30);
        private static readonly DateTime DIA_27 = new DateTime(2026, 11, 27);
        private static readonly DateTime DIA_02 = new DateTime(2026, 12, 2);

        private RepositorioEnMemoria repositorio;
        private List<Tuple<string, List<string>, string>> promesas;
        private List<Exception> errores;

        /// <summary>LinPedidoCmp en memoria, con el rastro de Modificaciones.</summary>
        private class RepositorioEnMemoria : IRepositorioFechaRecepcionManual
        {
            public Dictionary<int, List<LineaPedidoCompraFecha>> Pedidos { get; } = new Dictionary<int, List<LineaPedidoCompraFecha>>();
            public List<(string Empresa, int Pedido, List<int> Ordenes, DateTime Fecha, string Usuario, string Motivo)> Rastros { get; } =
                new List<(string, int, List<int>, DateTime, string, string)>();
            public Dictionary<int, string> UsuarioLinea { get; } = new Dictionary<int, string>();
            public int Escrituras { get; private set; }
            /// <summary>Líneas que «cambian mientras tanto» (el UPDATE no las encuentra como se leyeron).</summary>
            public HashSet<int> CambianMientras { get; } = new HashSet<int>();

            public Task<List<LineaPedidoCompraFecha>> LeerLineas(string empresa, int pedido) =>
                Task.FromResult(Pedidos.TryGetValue(pedido, out var l) ? l.Select(Copia).ToList() : null);

            public Task<List<int>> GuardarFechas(string empresa, int pedido, List<LineaPedidoCompraFecha> cambian, DateTime fecha, string usuario, string motivo)
            {
                Escrituras++;
                var hechas = new List<int>();
                foreach (LineaPedidoCompraFecha c in cambian)
                {
                    LineaPedidoCompraFecha linea = Pedidos[pedido].Single(l => l.NumeroOrden == c.NumeroOrden);
                    if (CambianMientras.Contains(c.NumeroOrden) || !linea.EsPendiente() || linea.FechaRecepcion?.Date != c.FechaRecepcion?.Date)
                    {
                        continue;
                    }
                    linea.FechaRecepcion = fecha;
                    UsuarioLinea[c.NumeroOrden] = usuario;
                    hechas.Add(c.NumeroOrden);
                }
                if (hechas.Any())
                {
                    Rastros.Add((empresa, pedido, hechas, fecha, usuario, motivo));
                }
                return Task.FromResult(hechas);
            }

            private static LineaPedidoCompraFecha Copia(LineaPedidoCompraFecha l) => new LineaPedidoCompraFecha
            {
                NumeroOrden = l.NumeroOrden, Producto = l.Producto, Estado = l.Estado, Enviado = l.Enviado, Cantidad = l.Cantidad, FechaRecepcion = l.FechaRecepcion
            };
        }

        [TestInitialize]
        public void Preparar()
        {
            repositorio = new RepositorioEnMemoria();
            promesas = new List<Tuple<string, List<string>, string>>();
            errores = new List<Exception>();
            // El 220956: 1 y 2 pendientes al 27/11 (vencidas), 3 ya recibida, 4 pendiente con el 30/11, 5 sin enviar
            repositorio.Pedidos[PEDIDO] = new List<LineaPedidoCompraFecha>
            {
                Linea(1, "17404", 1, true, DIA_27),
                Linea(2, "32831", -1, true, DIA_27),
                Linea(3, "40695", 2, true, DIA_27),
                Linea(4, "41001", 1, true, HOY),
                Linea(5, "41002", -1, false, null)
            };
        }

        private static LineaPedidoCompraFecha Linea(int orden, string producto, short estado, bool enviado, DateTime? fecha) => new LineaPedidoCompraFecha
        {
            NumeroOrden = orden, Producto = producto, Estado = estado, Enviado = enviado, Cantidad = 2, FechaRecepcion = fecha
        };

        private ServicioFechaRecepcionManual Servicio(Func<DateTime, bool> festivo = null) => new ServicioFechaRecepcionManual(repositorio, () => HOY,
            festivo ?? (_ => false), (empresa, productos, descripcion, causas) => promesas.Add(Tuple.Create(empresa, productos.ToList(), descripcion)), errores.Add);

        private static PeticionFechaRecepcionCompraDTO Peticion(DateTime? fecha, string motivo = "Llamado el proveedor: llega hoy", List<int> lineas = null, bool ensayo = false) =>
            new PeticionFechaRecepcionCompraDTO { Fecha = fecha, Motivo = motivo, Lineas = lineas, Ensayo = ensayo };

        private PedidosCompraFechaRecepcionController Controlador(params string[] grupos) => new PedidosCompraFechaRecepcionController(() => Servicio())
        {
            User = new GenericPrincipal(new GenericIdentity(@"NUEVAVISION\Prueba", "Bearer"), grupos)
        };

        #region La regla

        [TestMethod]
        public void Validar_FaltaFechaOMotivo_FechaPasadaOLejana_400()
        {
            Assert.IsNotNull(ReglaFechaRecepcionManual.Validar(null, HOY));
            StringAssert.Contains(ReglaFechaRecepcionManual.Validar(Peticion(null), HOY), "Falta la fecha");
            StringAssert.Contains(ReglaFechaRecepcionManual.Validar(Peticion(HOY, "  "), HOY), "motivo");
            StringAssert.Contains(ReglaFechaRecepcionManual.Validar(Peticion(HOY, new string('x', 201)), HOY), "demasiado largo");
            StringAssert.Contains(ReglaFechaRecepcionManual.Validar(Peticion(HOY.AddDays(-1)), HOY), "anterior a hoy (30/11/2026)");
            StringAssert.Contains(ReglaFechaRecepcionManual.Validar(Peticion(HOY.AddDays(366)), HOY), "más de un año");
            StringAssert.Contains(ReglaFechaRecepcionManual.Validar(Peticion(HOY, lineas: new List<int> { 0 }), HOY), "positivos");
            Assert.IsNull(ReglaFechaRecepcionManual.Validar(Peticion(HOY), HOY), "Hoy vale");
            Assert.IsNull(ReglaFechaRecepcionManual.Validar(Peticion(HOY.AddDays(365).AddHours(20)), HOY), "Un año justo vale (la hora no cuenta)");
        }

        [TestMethod]
        public void Decidir_SinLineas_TodasLasPendientes_YLasQueYaTienenEsaFecha()
        {
            (List<LineaPedidoCompraFecha> cambian, List<LineaFechaRecepcionNoTocadaDTO> noTocadas) =
                ReglaFechaRecepcionManual.Decidir(repositorio.Pedidos[PEDIDO], null, HOY);

            CollectionAssert.AreEqual(new[] { 1, 2 }, cambian.Select(l => l.NumeroOrden).ToArray());
            Assert.AreEqual(1, noTocadas.Count, "Lo recibido y lo sin enviar no se nombra si no se pide");
            Assert.AreEqual(4, noTocadas[0].Orden);
            Assert.AreEqual(ReglaFechaRecepcionManual.MISMA_FECHA, noTocadas[0].Motivo);
        }

        [TestMethod]
        public void Decidir_ConLineas_LasPedidasQueNoSePuedenTocar_ConSuMotivo()
        {
            (List<LineaPedidoCompraFecha> cambian, List<LineaFechaRecepcionNoTocadaDTO> noTocadas) =
                ReglaFechaRecepcionManual.Decidir(repositorio.Pedidos[PEDIDO], new List<int> { 2, 3, 5, 9, 2 }, HOY);

            CollectionAssert.AreEqual(new[] { 2 }, cambian.Select(l => l.NumeroOrden).ToArray());
            Assert.AreEqual(ReglaFechaRecepcionManual.YA_RECIBIDA, noTocadas.Single(n => n.Orden == 3).Motivo);
            Assert.AreEqual(ReglaFechaRecepcionManual.SIN_ENVIAR, noTocadas.Single(n => n.Orden == 5).Motivo);
            Assert.AreEqual(ReglaFechaRecepcionManual.NO_EXISTE_EN_EL_PEDIDO, noTocadas.Single(n => n.Orden == 9).Motivo);
            Assert.AreEqual(3, noTocadas.Count);
        }

        [TestMethod]
        public void NoLaborable_SeAcepta_YDiceElSiguiente()
        {
            Assert.IsNull(ReglaFechaRecepcionManual.SiguienteLaborableSiNoLoEs(HOY, _ => false), "Lunes");
            Assert.AreEqual(new DateTime(2026, 12, 7), ReglaFechaRecepcionManual.SiguienteLaborableSiNoLoEs(new DateTime(2026, 12, 5), _ => false), "Sábado → lunes");
            Assert.AreEqual(new DateTime(2026, 12, 9), ReglaFechaRecepcionManual.SiguienteLaborableSiNoLoEs(new DateTime(2026, 12, 8), d => d.Day == 8), "Inmaculada → miércoles");
        }

        /// <summary>
        /// La guarda del intento fallido (30/11/26) con una fecha puesta a mano: no la RETRASA (no la puso el envío) salvo que coincida con una
        /// fecha que puso el envío; si la de a mano es posterior al nuevo intento, la ADELANTA (no es retrasar). Así queda hoy; sin cambiar.
        /// </summary>
        [TestMethod]
        public void IntentoFallido_ConUnaFechaAMano_ComoQuedaHoy()
        {
            var delEnvio = new[] { DIA_27 };
            var aManoAntes = new NestoAPI.Infraestructure.PedidosCompra.CorreosSeguimiento.LineaCompraCorreo { NumeroOrden = 1, FechaRecepcion = HOY };
            var aManoDespues = new NestoAPI.Infraestructure.PedidosCompra.CorreosSeguimiento.LineaCompraCorreo { NumeroOrden = 2, FechaRecepcion = new DateTime(2026, 12, 4) };
            DateTime nuevoIntento = new DateTime(2026, 12, 1);

            var cambian = NestoAPI.Infraestructure.PedidosCompra.CorreosSeguimiento.ReglaIntentoEntregaFallido.QueSePuedenCambiar(
                new[] { aManoAntes, aManoDespues }, nuevoIntento, delEnvio);

            CollectionAssert.AreEqual(new[] { 2 }, cambian.Select(l => l.NumeroOrden).ToArray(),
                "La de a mano del 30/11 se respeta (no se retrasa); la del 04/12 se adelanta al 01/12");
        }

        #endregion

        #region El servicio

        [TestMethod]
        public async Task Caso220956_PonerEl30_CambiaLasPendientes_ConRastroUsuarioYPromesa()
        {
            ResultadoFechaRecepcionManual r = await Servicio().Cambiar("1", PEDIDO, Peticion(HOY), @"NUEVAVISION\Carlos");

            Assert.AreEqual(CodigoFechaRecepcionManual.Ok, r.Codigo);
            Assert.AreEqual(2, r.Respuesta.LineasCambiadas.Count);
            Assert.IsTrue(r.Respuesta.LineasCambiadas.All(l => l.FechaAnterior == DIA_27 && l.FechaNueva == HOY));
            Assert.IsTrue(repositorio.Pedidos[PEDIDO].Where(l => l.NumeroOrden <= 2).All(l => l.FechaRecepcion == HOY));
            Assert.AreEqual(DIA_27, repositorio.Pedidos[PEDIDO].Single(l => l.NumeroOrden == 3).FechaRecepcion, "La recibida, intacta");
            Assert.AreEqual(@"NUEVAVISION\Carlos", repositorio.UsuarioLinea[1], "LinPedidoCmp.Usuario = la persona");
            var rastro = repositorio.Rastros.Single();
            CollectionAssert.AreEqual(new[] { 1, 2 }, rastro.Ordenes);
            Assert.AreEqual("Llamado el proveedor: llega hoy", rastro.Motivo);
            Assert.AreEqual(@"NUEVAVISION\Carlos", rastro.Usuario);
            Assert.AreEqual(1, promesas.Count, "Del 27/11 al 30/11 retrasa: promesa en riesgo de los dos productos");
            CollectionAssert.AreEquivalent(new[] { "17404", "32831" }, promesas[0].Item2);
            Assert.AreEqual("Puesta la fecha de recepción 30/11/2026 en 2 líneas del pedido de compra 220956.", r.Respuesta.Mensaje);
            Assert.IsFalse(r.Respuesta.Ensayo);
        }

        [TestMethod]
        public async Task Retrasar_AnotaLaPromesaEnRiesgo_ConLaMismaPieza_YAdelantarNo()
        {
            ResultadoFechaRecepcionManual r = await Servicio().Cambiar("1", PEDIDO, Peticion(DIA_02, lineas: new List<int> { 4 }), "Carlos");

            Assert.AreEqual(1, r.Respuesta.LineasCambiadas.Count);
            Assert.AreEqual(1, promesas.Count);
            CollectionAssert.AreEqual(new[] { "41001" }, promesas[0].Item2);
            StringAssert.Contains(promesas[0].Item3, "fecha de recepción puesta a mano");
            Assert.AreEqual(0, errores.Count);

            // Del 02/12 al 01/12: adelanta, no se anota nada
            _ = await Servicio().Cambiar("1", PEDIDO, Peticion(new DateTime(2026, 12, 1), lineas: new List<int> { 4 }), "Carlos");
            Assert.AreEqual(1, promesas.Count);
            Assert.AreEqual(new DateTime(2026, 12, 1), repositorio.Pedidos[PEDIDO].Single(l => l.NumeroOrden == 4).FechaRecepcion);
        }

        [TestMethod]
        public async Task Ensayo_NoEscribeNiAnota()
        {
            ResultadoFechaRecepcionManual r = await Servicio().Cambiar("1", PEDIDO, Peticion(DIA_02, ensayo: true), "Carlos");

            Assert.AreEqual(3, r.Respuesta.LineasCambiadas.Count, "Las que cambiarían: 1, 2 y 4");
            Assert.AreEqual(0, repositorio.Escrituras);
            Assert.AreEqual(0, repositorio.Rastros.Count);
            Assert.AreEqual(0, promesas.Count);
            Assert.IsTrue(r.Respuesta.Ensayo);
            StringAssert.StartsWith(r.Respuesta.Mensaje, "Ensayo: se pondría la fecha de recepción 02/12/2026 en 3 líneas");
            Assert.AreEqual(DIA_27, repositorio.Pedidos[PEDIDO][0].FechaRecepcion);
        }

        [TestMethod]
        public async Task NadaQueCambiar_200ConMensajeClaro()
        {
            ResultadoFechaRecepcionManual r = await Servicio().Cambiar("1", PEDIDO, Peticion(HOY, lineas: new List<int> { 3, 4 }), "Carlos");

            Assert.AreEqual(CodigoFechaRecepcionManual.Ok, r.Codigo);
            Assert.AreEqual(0, r.Respuesta.LineasCambiadas.Count);
            Assert.AreEqual(2, r.Respuesta.LineasNoTocadas.Count);
            Assert.AreEqual(0, repositorio.Escrituras, "Sin nada que cambiar ni se escribe");
            StringAssert.StartsWith(r.Respuesta.Mensaje, "No hay nada que cambiar en el pedido de compra 220956");

            repositorio.Pedidos[777] = new List<LineaPedidoCompraFecha> { Linea(1, "17404", 2, true, DIA_27) };
            ResultadoFechaRecepcionManual recibido = await Servicio().Cambiar("1", 777, Peticion(HOY), "Carlos");
            StringAssert.Contains(recibido.Respuesta.Mensaje, "no tiene ninguna línea pendiente de recibir");
        }

        [TestMethod]
        public async Task LineaQueCambiaMientras_NoSeCuenta_YLoDice()
        {
            repositorio.CambianMientras.Add(2);

            ResultadoFechaRecepcionManual r = await Servicio().Cambiar("1", PEDIDO, Peticion(HOY), "Carlos");

            CollectionAssert.AreEqual(new[] { 1 }, r.Respuesta.LineasCambiadas.Select(l => l.Orden).ToArray());
            Assert.AreEqual(ReglaFechaRecepcionManual.CAMBIADA_MIENTRAS, r.Respuesta.LineasNoTocadas.Single(n => n.Orden == 2).Motivo);
            StringAssert.Contains(r.Respuesta.Mensaje, "en 1 línea del pedido");
        }

        [TestMethod]
        public async Task NoLaborable_SeAceptaYLoDice()
        {
            ResultadoFechaRecepcionManual r = await Servicio().Cambiar("1", PEDIDO, Peticion(new DateTime(2026, 12, 5)), "Carlos");

            Assert.AreEqual(CodigoFechaRecepcionManual.Ok, r.Codigo);
            Assert.AreEqual(3, r.Respuesta.LineasCambiadas.Count);
            Assert.AreEqual(new DateTime(2026, 12, 7), r.Respuesta.SiguienteLaborable);
            StringAssert.Contains(r.Respuesta.Mensaje, "El 05/12/2026 no es laborable en Algete: se acepta igual");
        }

        [TestMethod]
        public async Task PedidoQueNoExiste_NoExiste_YFechaPasada_Invalida()
        {
            Assert.AreEqual(CodigoFechaRecepcionManual.NoExiste, (await Servicio().Cambiar("1", 999999, Peticion(HOY), "Carlos")).Codigo);
            ResultadoFechaRecepcionManual pasada = await Servicio().Cambiar("1", PEDIDO, Peticion(DIA_27), "Carlos");
            Assert.AreEqual(CodigoFechaRecepcionManual.Invalida, pasada.Codigo);
            Assert.AreEqual(0, repositorio.Escrituras);
        }

        #endregion

        #region El controlador

        [TestMethod]
        public async Task Controlador_SinPermiso_403()
        {
            var r = await Controlador("Almacén").PutFechaRecepcion("1", PEDIDO, Peticion(HOY)) as NegotiatedContentResult<string>;
            Assert.AreEqual(HttpStatusCode.Forbidden, r.StatusCode);
            Assert.AreEqual(PedidosCompraFechaRecepcionController.MENSAJE_SIN_PERMISO, r.Content);
            Assert.AreEqual(0, repositorio.Escrituras);
        }

        [DataTestMethod]
        [DataRow("Compras")]
        [DataRow("Dirección")]
        [DataRow("Informática")]
        public async Task Controlador_LosDeComprasDireccionEInformatica_200(string grupo)
        {
            var r = await Controlador(grupo).PutFechaRecepcion("1", PEDIDO, Peticion(HOY)) as OkNegotiatedContentResult<RespuestaFechaRecepcionCompraDTO>;
            Assert.IsNotNull(r, grupo);
            Assert.AreEqual(2, r.Content.LineasCambiadas.Count);
            Assert.AreEqual(@"NUEVAVISION\Prueba", repositorio.Rastros.Single().Usuario);
        }

        [TestMethod]
        public async Task Controlador_Validacion400_NoExiste404()
        {
            var sinMotivo = await Controlador("Compras").PutFechaRecepcion("1", PEDIDO, Peticion(HOY, motivo: null)) as NegotiatedContentResult<string>;
            Assert.AreEqual(HttpStatusCode.BadRequest, sinMotivo.StatusCode);
            StringAssert.Contains(sinMotivo.Content, "motivo");

            var sinCuerpo = await Controlador("Compras").PutFechaRecepcion("1", PEDIDO, null) as NegotiatedContentResult<string>;
            Assert.AreEqual(HttpStatusCode.BadRequest, sinCuerpo.StatusCode);

            var noExiste = await Controlador("Compras").PutFechaRecepcion("1", 999999, Peticion(HOY)) as NegotiatedContentResult<string>;
            Assert.AreEqual(HttpStatusCode.NotFound, noExiste.StatusCode);
            Assert.AreEqual("No existe el pedido de compra 999999 en la empresa 1.", noExiste.Content);
        }

        #endregion
    }
}
