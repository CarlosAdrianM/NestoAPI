using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Infraestructure;
using NestoAPI.Infraestructure.Exceptions;
using NestoAPI.Infraestructure.NotasEntrega;
using NestoAPI.Infraestructure.PedidosVenta;
using NestoAPI.Infraestructure.PedidosVenta.Permisos;
using NestoAPI.Models;
using NestoAPI.Models.PedidosVenta;
using NestoAPI.Models.Picking;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Security.Principal;
using System.Threading.Tasks;
using S = NestoAPI.Models.Constantes.Pedidos.ModosServicio;

namespace NestoAPI.Tests.Infrastructure.NotasEntrega
{
    /// <summary>
    /// Incidencia 1790 (Carlos 29/12/26): cambiar la entrega de una nota de entrega de «recoge en tienda» a envío. Caso real: la clienta paga todo en
    /// Alcobendas, lo que falta queda en una nota y luego pide que se lo manden; al desmarcar «Recoge en tienda» y pasar las líneas a ALG el PUT decía
    /// «No se puede ampliar una nota de entrega».
    /// </summary>
    [TestClass]
    public class CambioEntregaNotaTests
    {
        private const int NOTA = 933900;
        private const int PORTES = 934001;
        private static readonly DateTime HOY = new DateTime(2026, 12, 29);
        private static readonly DateTime SALIDA = new DateTime(2026, 12, 30);

        private static CabPedidoVta Nota(decimal precio = 20m, string almacen = "ALC", string ruta = "ALC", short estado = Constantes.EstadosLineaVenta.PENDIENTE)
            => new CabPedidoVta
            {
                Empresa = "1",
                Número = NOTA,
                NotaEntrega = true,
                PedidoOrigen = 933800,
                AlbaranOrigen = 750001,
                Nº_Cliente = "15339",
                Contacto = "0",
                IVA = "G21",
                Vendedor = "DV ",
                Forma_Pago = "EFC",
                PlazosPago = "CONTADO",
                Periodo_Facturacion = "NRM",
                Serie = "NV",
                Ruta = ruta,
                ModoServicio = S.SEGUN_VAYA_ENTRANDO,
                ServirJunto = false,
                Comentarios = "NOTA DE ENTREGA: pendiente de entregar del pedido 933800 (albarán 750001)\r\n" + CreadorNotaEntregaPendiente.AVISO_SIN_FECHA,
                LinPedidoVtas = new List<LinPedidoVta>
                {
                    Linea(1, "17404", precio, almacen, estado),
                    Linea(2, "45929", precio, almacen, estado)
                }
            };

        private static LinPedidoVta Linea(int id, string producto, decimal precio, string almacen, short estado) => new LinPedidoVta
        {
            Nº_Orden = id, TipoLinea = Constantes.TiposLineaVenta.PRODUCTO, Estado = estado, Producto = producto + "   ", Texto = "LÍNEA " + id, Cantidad = 1,
            Precio = precio, Base_Imponible = precio, Fecha_Entrega = CreadorNotaEntregaPendiente.FECHA_ENTREGA_SIN_DETERMINAR, Almacén = almacen, Picking = 0,
            Delegación = "ALC", Forma_Venta = "TIE", YaFacturado = true
        };

        private static PedidoVentaDTO Espejo(CabPedidoVta cab)
        {
            var dto = new PedidoVentaDTO
            {
                empresa = cab.Empresa, numero = cab.Número, notaEntrega = true, cliente = "15339", contacto = "0", iva = "G21", ruta = cab.Ruta, vendedor = "DV",
                comentarios = cab.Comentarios, modoServicio = cab.ModoServicio, servirJunto = cab.ServirJunto, formaPago = "EFC", plazosPago = "CONTADO"
            };
            dto.RecogeEnTienda = TiendasRecogida.EsRutaDeRecogida(cab.Ruta);
            foreach (LinPedidoVta l in cab.LinPedidoVtas)
            {
                dto.Lineas.Add(new LineaPedidoVentaDTO
                {
                    id = l.Nº_Orden, tipoLinea = l.TipoLinea, estado = l.Estado, Producto = l.Producto.Trim(), texto = l.Texto, Cantidad = l.Cantidad ?? 0,
                    PrecioUnitario = l.Precio ?? 0, AplicarDescuento = l.Aplicar_Dto, fechaEntrega = l.Fecha_Entrega, almacen = l.Almacén.Trim(),
                    delegacion = l.Delegación, formaVenta = l.Forma_Venta
                });
            }
            return dto;
        }

        /// <summary>Lo que hizo el usuario: desmarcar «Recoge en tienda» y pasar las líneas a ALG.</summary>
        private static PedidoVentaDTO AEnviar(CabPedidoVta cab, bool? avisa = true, string opcion = null)
        {
            PedidoVentaDTO dto = Espejo(cab);
            dto.RecogeEnTienda = false;
            dto.AvisaPortesNota = avisa;
            dto.PortesNota = opcion;
            foreach (LineaPedidoVentaDTO l in dto.Lineas) { l.almacen = "ALG"; }
            return dto;
        }

        private static IPrincipal Con(params string[] grupos) => new GenericPrincipal(new GenericIdentity("NUEVAVISION\\Paloma"), grupos);

        private readonly List<string[]> rastros = new List<string[]>();
        private readonly NVEntities db = A.Fake<NVEntities>();

        private ServicioCambioEntregaNota Servicio(UsuarioAccesoPedido usuario = null)
            => new ServicioCambioEntregaNota(db, null)
            {
                LeerUsuario = p => Task.FromResult(usuario ?? new UsuarioAccesoPedido { Usuario = "Paloma" }),
                LeerPickingEnCurso = (e, n) => Task.FromResult<int?>(null),
                LeerAlmacenes = e => Task.FromResult(new List<AlmacenDTO> { new AlmacenDTO { Codigo = "ALG" }, new AlmacenDTO { Codigo = "ALC" },
                    new AlmacenDTO { Codigo = "REI" }, new AlmacenDTO { Codigo = "NUE" }, new AlmacenDTO { Codigo = "FIC", EsFicticio = true } }),
                BasePortes = (n, vivas) => vivas.Sum(l => l.Base_Imponible),
                LeerTipo = (e, n) => Task.FromResult<string>(null),
                LeerEnvios = (e, n) => new List<EnviosAgencia>(),
                RutaFicha = c => "FW ",
                LeerVendedoresGrupo = (e, n) => new List<string> { "PEL" },
                FechaEntrega = (f, ruta, almacen, cp, c) => f == HOY ? SALIDA : f,
                ProximaLlegadaReposicion = (o, d) => Task.FromResult<DateTime?>(new DateTime(2026, 12, 31)),
                ModoJuntoAdmitido = () => true,
                CondonacionClub = (p, cp) => null,
                SiguienteNumeroPedido = () => PORTES,
                PrimerVencimiento = (c, hoy) => hoy,
                CrearLinea = (l, c, v) => new LinPedidoVta { Número = c.Número, TipoLinea = l.tipoLinea, Producto = l.Producto, Precio = l.PrecioUnitario,
                    Cantidad = (short)l.Cantidad, Almacén = l.almacen, Texto = l.texto, Estado = l.estado },
                VendedorCuentaContable = p => "DV",
                CrearVendedoresGrupo = (c, u) => { },
                GuardarRastro = (t, a, n, u) => { rastros.Add(new[] { t, a, n, u }); return Task.CompletedTask; },
                Hoy = () => HOY
            };

        private static readonly Cliente FICHA = new Cliente { CodPostal = "28001", Vendedor = "LV" };

        private Task<CambioEntregaNotaPreparado> Preparar(CabPedidoVta nota, PedidoVentaDTO dto, ServicioCambioEntregaNota servicio = null, IPrincipal principal = null)
            => (servicio ?? Servicio()).Preparar(nota, dto, FICHA, principal ?? Con("Tiendas"), "NUEVAVISION\\Paloma");

        private async Task<NestoBusinessException> Rechaza(CabPedidoVta nota, PedidoVentaDTO dto, ServicioCambioEntregaNota servicio = null, IPrincipal principal = null)
        {
            string almacen = nota.LinPedidoVtas.First().Almacén;
            string ruta = nota.Ruta;
            var ex = await Assert.ThrowsExceptionAsync<NestoBusinessException>(() => Preparar(nota, dto, servicio, principal));
            Assert.AreEqual(almacen, nota.LinPedidoVtas.First().Almacén, "no se ha tocado nada");
            Assert.AreEqual(ruta, nota.Ruta);
            Assert.AreEqual(0, rastros.Count);
            return ex;
        }

        // ---------- El caso real ----------

        [TestMethod]
        public async Task DeAlcobendasAEnvio_LlegaAlMinimo_SeGuardaSinPreguntar()
        {
            CabPedidoVta nota = Nota(precio: 200m);
            PedidoVentaDTO dto = AEnviar(nota, avisa: null);

            CambioEntregaNotaPreparado cambio = await Preparar(nota, dto);

            Assert.IsNull(cambio.PedidoPortes);
            Assert.IsTrue(cambio.ServirPendienteAlHaberStock);
            Assert.AreEqual("FW", nota.Ruta, "la de la ficha");
            Assert.AreEqual("FW", dto.ruta);
            Assert.AreEqual(S.TODO_JUNTO, nota.ModoServicio);
            Assert.IsTrue(nota.ServirJunto);
            Assert.AreEqual(S.TODO_JUNTO, dto.modoServicio);
            Assert.IsTrue(dto.servirJunto);
            Assert.IsTrue(nota.LinPedidoVtas.All(l => l.Almacén == "ALG" && l.Fecha_Entrega == SALIDA));
            Assert.IsTrue(ReglaCambioEntregaNota.CambioNoAdmitido(nota, dto, toleraEntrega: false) == null, "el resto del PUT lo ve como solo cabecera");
            StringAssert.Contains(nota.Comentarios, "CAMBIO DE ENTREGA (29/12/2026, Paloma): SE ENVÍA POR RUTA DESDE ALGETE: es lo que faltaba en la tienda de Alcobendas.");
            Assert.IsFalse(nota.Comentarios.Contains("SIN FECHA DE ENTREGA"));
            Assert.AreEqual(nota.Comentarios, dto.comentarios);
            StringAssert.Contains(cambio.Aviso.Mensaje, "se envía desde Algete por la ruta FW, todo junto");
        }

        [TestMethod]
        public async Task AlGuardar_DejaElRastroYLaMarcaDeTodoJunto_DetrasDelPasoPrevio()
        {
            CabPedidoVta nota = Nota(precio: 200m);
            CambioEntregaNotaPreparado cambio = await Preparar(nota, AEnviar(nota));
            Assert.AreEqual(0, rastros.Count, "preparar no escribe nada");
            bool previoAntes = false;

            await cambio.AlGuardar(NOTA, new PasoTrasGuardarPedido { Ejecutar = () => { previoAntes = rastros.Count == 0; return Task.CompletedTask; } }).Ejecutar();

            Assert.IsTrue(previoAntes);
            Assert.AreEqual(2, rastros.Count);
            Assert.AreEqual(ReglaCambioEntregaNota.TABLA_RASTRO, rastros[0][0]);
            StringAssert.Contains(rastros[0][1], "almacén ALC, ruta ALC, entrega 31/12/2099");
            Assert.AreEqual("Almacén ALG, ruta FW, entrega 30/12/2026, todo junto", rastros[0][2]);
            StringAssert.Contains(rastros[0][3], "Paloma");
            Assert.AreEqual(ReglaNotaRutaTodoJunto.TABLA_MARCA, rastros[1][0]);
            // Con esa marca, el PUT posterior no la deja partir
            var marca = new FilaRastroNotaRuta { Id = 1, Tabla = rastros[1][0], Anterior = rastros[1][1], Nuevo = rastros[1][2] };
            bool esRuta = ReglaNotaRutaTodoJunto.EsNotaRuta(new[] { marca }, ReglaNotaRutaTodoJunto.Clave("1", NOTA), null);
            Assert.IsTrue(esRuta);
            string motivo = await GuardaNotaRutaTodoJunto.MotivoCambioModo(nota, S.TODO_JUNTO, S.SEGUN_VAYA_ENTRANDO, (e, n, o) => Task.FromResult(esRuta));
            StringAssert.Contains(motivo, "nunca por partes");
        }

        // ---------- Los portes ----------

        [TestMethod]
        public async Task SinLlegarAlMinimo_409ConLasOpciones_YNoTocaNada()
        {
            CabPedidoVta nota = Nota();

            NestoBusinessException ex = await Rechaza(nota, AEnviar(nota));

            Assert.AreEqual(HttpStatusCode.Conflict, ex.StatusCode);
            Assert.AreEqual("NOTA_ENVIO_SIN_PORTES", ex.Context.ErrorCode);
            // La nota es en efectivo contra reembolso: los portes y la comisión de reembolso (Carlos 29/12/26)
            decimal portes = GestorPortes.ImportePortesEstandar("28001", HOY) + Constantes.Portes.INCREMENTO_REEMBOLSO;
            Assert.AreEqual(portes, ex.Context.AdditionalData["portes"]);
            Assert.AreEqual(40m, ex.Context.AdditionalData["base"]);
            decimal minimo = (decimal)ex.Context.AdditionalData["minimo"];
            Assert.IsTrue(minimo > 40m);
            Assert.AreEqual(minimo - 40m, ex.Context.AdditionalData["falta"]);
            Assert.AreEqual(true, ex.Context.AdditionalData["puedeConfirmar"]);
            var opciones = (List<OpcionPortesNota>)ex.Context.AdditionalData["opciones"];
            Assert.AreEqual("FacturaSoloPortes", opciones.Single().Codigo, "el abono con factura nueva no se ofrece");
        }

        [TestMethod]
        public async Task SinLlegarAlMinimo_ClienteQueNoSabePreguntar_400YNoSeGuarda()
        {
            CabPedidoVta nota = Nota();
            NestoBusinessException ex = await Rechaza(nota, AEnviar(nota, avisa: null));
            Assert.AreEqual(HttpStatusCode.BadRequest, ex.StatusCode);
            StringAssert.Contains(ex.Message, "actualice Nesto");
        }

        [TestMethod]
        public async Task QuitarLaCasillaDePortes_NoLosEvita()
        {
            CabPedidoVta nota = Nota();
            PedidoVentaDTO dto = AEnviar(nota);
            dto.AnadirPortes = false;
            NestoBusinessException ex = await Rechaza(nota, dto, principal: Con("Almacén"));
            Assert.AreEqual("NOTA_ENVIO_SIN_PORTES", ex.Context.ErrorCode);
        }

        [TestMethod]
        public async Task SinLlegarAlMinimo_SoloCambiandoLaRutaEnAlgete_TambienPregunta()
        {
            // Antes, pasar la ruta de AM a una de envío se guardaba sin portes como un cambio de cabecera
            CabPedidoVta nota = Nota(almacen: "ALG", ruta: "AM");
            PedidoVentaDTO dto = Espejo(nota);
            dto.ruta = "FW";
            dto.RecogeEnTienda = null;
            dto.AvisaPortesNota = true;
            Assert.AreEqual(HttpStatusCode.Conflict, (await Rechaza(nota, dto)).StatusCode);
        }

        [TestMethod]
        public async Task FacturaSoloPortes_CreaUnPedidoNormalEnModo6_EnlazadoConLaNota()
        {
            CabPedidoVta nota = Nota();
            nota.Forma_Pago = "RCB"; // a plazos: los portes no heredan la forma de pago de la nota
            nota.PlazosPago = "30/60";
            CambioEntregaNotaPreparado cambio = await Preparar(nota, AEnviar(nota, opcion: "FacturaSoloPortes"));

            CabPedidoVta pedido = cambio.PedidoPortes;
            Assert.AreEqual(PORTES, pedido.Número);
            Assert.IsFalse(pedido.NotaEntrega);
            Assert.IsNull(pedido.PedidoOrigen);
            Assert.IsNull(pedido.AlbaranOrigen);
            Assert.AreEqual(S.JUNTO_CON_LO_PENDIENTE, pedido.ModoServicio);
            Assert.IsTrue(pedido.ServirJunto);
            Assert.AreEqual("15339", pedido.Nº_Cliente);
            Assert.AreEqual("FW", pedido.Ruta);
            // Carlos 29/12/26: si la nota no es en efectivo, nunca su forma de pago: tarjeta y prepago
            Assert.AreEqual(Constantes.FormasPago.TARJETA, pedido.Forma_Pago);
            Assert.AreEqual(Constantes.PlazosPago.PREPAGO, pedido.PlazosPago);
            Assert.IsNull(pedido.CCC);
            Assert.AreEqual($"Portes del envío de la nota de entrega {NOTA}", pedido.Comentarios);
            LinPedidoVta linea = cambio.LineasPortes.Single();
            Assert.AreEqual((byte?)Constantes.TiposLineaVenta.CUENTA_CONTABLE, linea.TipoLinea);
            StringAssert.StartsWith(linea.Producto, "624");
            Assert.AreEqual(GestorPortes.ImportePortesEstandar("28001", HOY), linea.Precio);
            Assert.AreEqual("ALG", linea.Almacén);
            Assert.AreEqual(SALIDA, linea.Fecha_Entrega, "la misma fecha que la nota");
            StringAssert.Contains(nota.Comentarios, $"Los portes van en el pedido {PORTES}.");
            Assert.AreEqual(2, nota.LinPedidoVtas.Count, "la nota nunca lleva portes");
            StringAssert.Contains(cambio.Aviso.Mensaje, "va con tarjeta y prepago, no con la forma de pago de la nota: acuerde con el cliente cómo los paga");

            A.CallTo(() => db.CabPedidoVtas.Add(A<CabPedidoVta>._)).MustNotHaveHappened();
            await cambio.AlGuardar(NOTA, null).Ejecutar();
            A.CallTo(() => db.CabPedidoVtas.Add(pedido)).MustHaveHappenedOnceExactly();
            A.CallTo(() => db.LinPedidoVtas.Add(linea)).MustHaveHappenedOnceExactly();
            StringAssert.Contains(rastros[0][2], $"en el pedido {PORTES}");
        }

        // Carlos 29/12/26: con la nota en efectivo, el reembolso es el pedido, más los portes, más la comisión
        [TestMethod]
        public async Task FacturaSoloPortes_NotaEnEfectivo_VaContraReembolsoComoLaNotaYConSuComision()
        {
            CabPedidoVta nota = Nota(); // EFC, CONTADO
            CambioEntregaNotaPreparado cambio = await Preparar(nota, AEnviar(nota, opcion: "FacturaSoloPortes"));

            Assert.AreEqual("EFC", cambio.PedidoPortes.Forma_Pago?.Trim());
            Assert.AreEqual("CONTADO", cambio.PedidoPortes.PlazosPago?.Trim());
            Assert.AreEqual(2, cambio.LineasPortes.Count, "los portes y la comisión de reembolso");
            Assert.AreEqual(GestorPortes.ImportePortesEstandar("28001", HOY), cambio.LineasPortes[0].Precio);
            Assert.AreEqual(Constantes.Portes.INCREMENTO_REEMBOLSO, cambio.LineasPortes[1].Precio);
            Assert.AreEqual(Constantes.Portes.TEXTO_COMISION_REEMBOLSO, cambio.LineasPortes[1].Texto?.Trim());
            StringAssert.Contains(cambio.Aviso.Mensaje, "va en efectivo contra reembolso, como la nota");
        }

        [TestMethod]
        public void PortesContraReembolso_SoloConLaNotaEnEfectivoQueSeCobraríaContraReembolso()
        {
            Assert.IsTrue(ReglaCambioEntregaNota.PortesContraReembolso("EFC", "CONTADO", null, "NRM"));
            Assert.IsFalse(ReglaCambioEntregaNota.PortesContraReembolso("EFC", "PRE", null, "NRM"), "prepago");
            Assert.IsFalse(ReglaCambioEntregaNota.PortesContraReembolso("TAR", "CONTADO", null, "NRM"));
            Assert.IsFalse(ReglaCambioEntregaNota.PortesContraReembolso("TRN", "CONTADO", null, "NRM"));
            Assert.IsFalse(ReglaCambioEntregaNota.PortesContraReembolso("RCB", "30", null, "NRM"), "recibo sin cuenta: tampoco, serían unos euros");
            Assert.IsFalse(ReglaCambioEntregaNota.PortesContraReembolso("EFC", "CONTADO", null, Constantes.Pedidos.PERIODO_FACTURACION_FIN_DE_MES));
        }

        [TestMethod]
        public async Task ClubQueCondonaTodosLosPortes_NoPregunta()
        {
            CabPedidoVta nota = Nota();
            ServicioCambioEntregaNota servicio = Servicio();
            servicio.CondonacionClub = (p, cp) =>
            {
                var linea = new LineaPedidoVentaDTO { Cantidad = -1, PrecioUnitario = p.Lineas.First().PrecioUnitario };
                p.Lineas.Add(linea);
                return linea;
            };
            Assert.IsNull((await Preparar(nota, AEnviar(nota, avisa: null), servicio)).PedidoPortes);
        }

        [TestMethod]
        public async Task HacenFaltaPortesYNoSePuedeCrearSuPedido_400ConElMotivo()
        {
            CabPedidoVta nota = Nota();
            ServicioCambioEntregaNota servicio = Servicio();
            servicio.ModoJuntoAdmitido = () => false;
            StringAssert.Contains((await Rechaza(nota, AEnviar(nota, opcion: "FacturaSoloPortes"), servicio)).Message, "preparar la base de datos");

            PedidoVentaDTO otro = AEnviar(nota);
            foreach (LineaPedidoVentaDTO l in otro.Lineas) { l.almacen = "NUE"; }
            StringAssert.Contains((await Rechaza(nota, otro)).Message, "desde Algete (ALG)");
        }

        [TestMethod]
        public void ElPedidoSoloDePortes_SaleEnElPickingConLaNota_YSinEllaEspera()
        {
            PedidoPicking Picking(int id, byte modo, byte tipo, string producto) => new PedidoPicking(A.Fake<IRellenadorPrepagosService>())
            {
                Empresa = "1", Id = id, Cliente = "15339", Contacto = "0", ModoServicio = modo, ServirJunto = true, Ruta = "FW", Iva = "G21",
                Lineas = new List<LineaPedidoPicking> { new LineaPedidoPicking { Id = id, NumeroPedido = id, TipoLinea = tipo, Producto = producto, Almacen = "ALG",
                    Cantidad = 1, BaseImponible = 7, Total = 8.47m, FechaEntrega = SALIDA } }
            };
            PedidoPicking nota = Picking(NOTA, S.TODO_JUNTO, Constantes.TiposLineaVenta.PRODUCTO, "17404");
            nota.Lineas[0].CantidadReservada = 1;
            PedidoPicking portes = Picking(PORTES, S.JUNTO_CON_LO_PENDIENTE, Constantes.TiposLineaVenta.CUENTA_CONTABLE, "62400003");
            nota.EsProductoYaFacturado = true;
            portes.JuntoCon = ReglaJuntoConPendiente.ConLoQueSeJunta(new[] { new PendienteDelCliente { Empresa = "1", Pedido = NOTA, Cliente = "15339", Contacto = "0",
                EsNotaEntrega = true, ModoServicio = S.TODO_JUNTO, ServirJunto = true, Lineas = new List<LineaPendienteDelCliente> {
                    new LineaPendienteDelCliente { Producto = "17404", Cantidad = 1 } } } }, "1", PORTES, "15339", "0");
            Assert.AreEqual(1, portes.JuntoCon.Count);
            var candidatos = new List<PedidoPicking> { nota, portes };

            GestorReservasStock.Reservar(new List<StockProducto>(), candidatos, new List<LineaPedidoPicking>());
            GestorReservasStock.BorrarLineasQueNoDebenSalir(candidatos, SALIDA);
            JuntoConPendientePicking.MarcarEsperasIniciales(candidatos);
            JuntoConPendientePicking.MarcarEsperasFinales(portes, candidatos);
            Assert.IsTrue(portes.saleEnPicking(), portes.MotivoNoSale.ToString());
            Assert.IsFalse(portes.hayQueSumarPortes(), "ya los lleva");

            nota.Borrar = true;
            JuntoConPendientePicking.MarcarEsperasFinales(portes, candidatos);
            Assert.IsFalse(portes.saleEnPicking(), "si la nota no sale, los portes la esperan");
        }

        // ---------- Lo que no se admite ----------

        [TestMethod]
        public async Task CambioDeEntregaYAdemasDeCantidadOProducto_SeRechazaDiciendoQue()
        {
            CabPedidoVta nota = Nota(200m);
            PedidoVentaDTO dto = AEnviar(nota);
            dto.Lineas.First().Cantidad = 3;
            NestoBusinessException ex = await Rechaza(nota, dto);
            StringAssert.Contains(ex.Message, "la cantidad del producto 17404");
            StringAssert.Contains(ex.Message, "«Recoge en tienda»");

            dto = AEnviar(nota);
            dto.Lineas.First().Producto = "38697";
            StringAssert.Contains((await Rechaza(nota, dto)).Message, "el producto 17404 por el 38697");

            dto = AEnviar(nota);
            dto.Lineas.Add(new LineaPedidoVentaDTO { id = 0, Producto = "38697", almacen = "ALG", Cantidad = 1 });
            StringAssert.Contains((await Rechaza(nota, dto)).Message, "se ha añadido el producto 38697");
        }

        [TestMethod]
        public async Task ConPicking_EnUnPickingEnCurso_ConEtiqueta_ORetenida_NoSePuede()
        {
            CabPedidoVta nota = Nota(200m);
            nota.LinPedidoVtas.Last().Picking = 99999;
            StringAssert.Contains((await Rechaza(nota, AEnviar(nota))).Message, "ya tiene picking (99999)");

            nota = Nota(200m);
            ServicioCambioEntregaNota servicio = Servicio();
            servicio.LeerPickingEnCurso = (e, n) => Task.FromResult<int?>(100001);
            StringAssert.Contains((await Rechaza(nota, AEnviar(nota), servicio)).Message, "picking 100001");

            servicio = Servicio();
            servicio.LeerEnvios = (e, n) => new List<EnviosAgencia> { new EnviosAgencia { CodigoBarras = "ABC", Estado = Constantes.Agencias.ESTADO_EN_CURSO } };
            StringAssert.Contains((await Rechaza(nota, AEnviar(nota), servicio)).Message, "etiqueta de agencia");

            nota.ModoServicio = S.RETENIDO;
            StringAssert.Contains((await Rechaza(nota, AEnviar(nota))).Message, "retenida");
        }

        [TestMethod]
        public async Task NotaYaEntregadaEntera_NoSePuede()
        {
            CabPedidoVta nota = Nota(200m, estado: Constantes.EstadosLineaVenta.NOTA_ENTREGA);
            StringAssert.Contains((await Rechaza(nota, AEnviar(nota))).Message, "nada por entregar");
        }

        [TestMethod]
        public async Task LineasYaEntregadas_SeQuedanEnSuAlmacen_YNoSeMezclanAlmacenes()
        {
            CabPedidoVta nota = Nota(200m);
            nota.LinPedidoVtas.First().Estado = Constantes.EstadosLineaVenta.NOTA_ENTREGA;
            PedidoVentaDTO dto = AEnviar(nota); // la pantalla cambia el almacén de todas

            _ = await Preparar(nota, dto);

            Assert.AreEqual("ALC", nota.LinPedidoVtas.First().Almacén);
            Assert.AreEqual("ALC", dto.Lineas.First().almacen);
            Assert.AreEqual("ALG", nota.LinPedidoVtas.Last().Almacén);
            Assert.IsFalse(ReglaCambioEntregaNota.MezclaAlmacenes(dto.Lineas, esNota: true));
            Assert.IsTrue(ReglaCambioEntregaNota.MezclaAlmacenes(dto.Lineas, esNota: false), "en un pedido normal, como siempre");
        }

        [TestMethod]
        public async Task AlmacenYRuta_TienenQueCuadrar()
        {
            CabPedidoVta nota = Nota(200m);
            PedidoVentaDTO dto = Espejo(nota);
            dto.RecogeEnTienda = false; // sin cambiar el almacén
            NestoBusinessException ex = await Rechaza(nota, dto);
            StringAssert.Contains(ex.Message, "Alcobendas");
            StringAssert.Contains(ex.Message, "cambie también el almacén");

            dto = AEnviar(nota);
            dto.Lineas.First().almacen = "ALC";
            StringAssert.Contains((await Rechaza(nota, dto)).Message, "varios almacenes (ALC, ALG)");

            dto = AEnviar(nota);
            foreach (LineaPedidoVentaDTO l in dto.Lineas) { l.almacen = "FIC"; }
            StringAssert.Contains((await Rechaza(nota, dto)).Message, "el almacén FIC no existe o no se puede elegir");

            ServicioCambioEntregaNota servicio = Servicio();
            servicio.RutaFicha = c => null;
            StringAssert.Contains((await Rechaza(nota, AEnviar(nota), servicio)).Message, "Elija la ruta");
            servicio.RutaFicha = c => "AM";
            StringAssert.Contains((await Rechaza(nota, AEnviar(nota), servicio)).Message, "la ruta AM es de recogida");

            dto = AEnviar(nota);
            dto.ruta = "16";
            _ = await Preparar(nota, dto, servicio);
            Assert.AreEqual("16", nota.Ruta, "la ruta que elige el usuario manda sobre la de la ficha");
        }

        // ---------- Al revés, y entre tiendas ----------

        [TestMethod]
        public async Task CambiarElAlmacenSinDesmarcar_SeRecogeEnElAlmacenNuevo()
        {
            CabPedidoVta nota = Nota();
            PedidoVentaDTO dto = Espejo(nota);
            foreach (LineaPedidoVentaDTO l in dto.Lineas) { l.almacen = "REI"; }
            CambioEntregaNotaPreparado cambio = await Preparar(nota, dto);
            Assert.AreEqual("REI", nota.Ruta);
            Assert.AreEqual(new DateTime(2026, 12, 31), nota.LinPedidoVtas.First().Fecha_Entrega, "la próxima reposición");
            Assert.IsFalse(cambio.ServirPendienteAlHaberStock);
            StringAssert.Contains(nota.Comentarios, "SE RECOGE EN LA TIENDA DE REINA");
            await cambio.AlGuardar(NOTA, null).Ejecutar();
            Assert.AreEqual(1, rastros.Count, "sin la marca de «todo junto»");

            dto = Espejo(nota);
            foreach (LineaPedidoVentaDTO l in dto.Lineas) { l.almacen = "ALG"; }
            _ = await Preparar(nota, dto);
            Assert.AreEqual("AM", nota.Ruta);
            StringAssert.Contains(nota.Comentarios, "SE RECOGE EN ALGETE.");
        }

        [TestMethod]
        public async Task DeEnvioATienda_SinReposicionConocida_SinFecha()
        {
            CabPedidoVta nota = Nota(almacen: "ALG", ruta: "FW");
            PedidoVentaDTO dto = Espejo(nota);
            dto.RecogeEnTienda = true;
            foreach (LineaPedidoVentaDTO l in dto.Lineas) { l.almacen = "ALC"; }
            ServicioCambioEntregaNota servicio = Servicio();
            servicio.ProximaLlegadaReposicion = (o, d) => Task.FromResult<DateTime?>(null);
            CambioEntregaNotaPreparado cambio = await Preparar(nota, dto, servicio);
            Assert.AreEqual("ALC", nota.Ruta);
            Assert.AreEqual(CreadorNotaEntregaPendiente.FECHA_ENTREGA_SIN_DETERMINAR, nota.LinPedidoVtas.First().Fecha_Entrega);
            StringAssert.Contains(cambio.Aviso.Mensaje, "sin fecha de entrega");
        }

        // ---------- Lo de siempre ----------

        [TestMethod]
        public async Task SoloCabecera_OtraRutaDeEnvio_OPedidoNormal_NoEsUnCambioDeEntrega()
        {
            CabPedidoVta nota = Nota();
            PedidoVentaDTO dto = Espejo(nota);
            dto.comentarios = "Recoger el sillón viejo";
            Assert.IsNull(await Preparar(nota, dto, principal: Con()));

            nota = Nota(almacen: "ALG", ruta: "FW");
            dto = Espejo(nota);
            dto.ruta = "16";
            Assert.IsNull(await Preparar(nota, dto, principal: Con()));

            nota = Nota();
            nota.NotaEntrega = false;
            Assert.IsNull(await Preparar(nota, AEnviar(nota), principal: Con()));
        }

        [TestMethod]
        public async Task NotaDeRecogida_LaRutaComoSiempre_SinPortes_YElAlmacenNo()
        {
            ServicioCambioEntregaNota servicio = Servicio();
            servicio.LeerTipo = (e, n) => Task.FromResult("Recogida");
            CabPedidoVta nota = Nota(almacen: "ALG", ruta: "AM");
            PedidoVentaDTO dto = Espejo(nota);
            dto.ruta = "FW";
            dto.RecogeEnTienda = null;
            Assert.IsNull(await Preparar(nota, dto, servicio));

            nota = Nota();
            StringAssert.Contains((await Rechaza(nota, AEnviar(nota), servicio)).Message, "nota de recogida");
        }

        // ---------- Quién ----------

        [TestMethod]
        public async Task ElVendedorDelClienteYSuJefePueden_OtroVendedorYLaTiendaOnlineNo()
        {
            async Task<bool> Puede(UsuarioAccesoPedido usuario, params string[] grupos)
            {
                CabPedidoVta nota = Nota(200m);
                try
                {
                    return await Preparar(nota, AEnviar(nota), Servicio(usuario), Con(grupos)) != null;
                }
                catch (NestoBusinessException ex)
                {
                    Assert.AreEqual(HttpStatusCode.Forbidden, ex.StatusCode);
                    return false;
                }
            }
            Assert.IsTrue(await Puede(new UsuarioAccesoPedido { Usuario = "u", Vendedor = "DV" }, "Vendedores"), "el de la nota");
            Assert.IsTrue(await Puede(new UsuarioAccesoPedido { Usuario = "u", Vendedor = "LV" }, "Vendedores"), "el de la ficha");
            Assert.IsTrue(await Puede(new UsuarioAccesoPedido { Usuario = "u", Vendedor = "PEL" }, "Vendedores"), "el de peluquería");
            Assert.IsTrue(await Puede(new UsuarioAccesoPedido { Usuario = "u", Vendedor = "JE", Equipo = new List<string> { "JE", "DV" } }, "Vendedores"), "su jefe");
            Assert.IsFalse(await Puede(new UsuarioAccesoPedido { Usuario = "u", Vendedor = "OT" }, "Vendedores"));
            Assert.IsFalse(await Puede(new UsuarioAccesoPedido { Usuario = "u" }, "Compras"));
            foreach (string grupo in new[] { "Tiendas", "Almacén", "Administración", "Dirección", "Informática" })
            {
                Assert.IsTrue(await Puede(new UsuarioAccesoPedido { Usuario = "u" }, grupo), grupo);
            }
            Assert.IsFalse(await Puede(new UsuarioAccesoPedido { Usuario = "u", Vendedor = "DV", EsClienteTienda = true }, "Tiendas"));
        }

        // ---------- El PUT (no se puede montar entero con fakes: se guarda el orden en el código) ----------

        [TestMethod]
        public void Put_PreparaAntesDeComprobarSiSePuedeModificar_YCreaElPedidoDePortesEnElMismoGuardado()
        {
            string codigo = System.IO.File.ReadAllText(System.IO.Path.GetFullPath(System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory,
                @"..\..\..\NestoAPI\Controllers\PedidosVentaController.cs")));
            int put = codigo.IndexOf("public async Task<IHttpActionResult> PutPedidoVenta(", StringComparison.Ordinal);
            int Donde(string texto) => codigo.IndexOf(texto, put, StringComparison.Ordinal);
            int preparar = Donde("await ServicioDelCambioEntregaNota()");
            int seCargan = Donde("db.CabPedidoVtas.Include(l => l.LinPedidoVtas)");
            int modificable = Donde("if (!PuedeModificarsePedido(cabPedidoVta, pedido))");
            int modoAnterior = Donde("byte modoEfectivoAnterior =");
            int casilla = Donde("servirPendienteAGuardar = cambioEntregaNota?.ServirPendienteAlHaberStock");
            int resuelta = Donde("string servirPendienteInvalido = ResolverServirPendiente(");
            int foto = Donde("var lineasVivasTrasElPut = db.ChangeTracker");
            int alGuardar = Donde("cambioEntregaNota.AlGuardar(pedido.numero, trasGuardar)");
            Assert.IsTrue(put > 0 && seCargan < preparar && preparar < modificable && modificable < modoAnterior);
            Assert.IsTrue(resuelta < casilla);
            Assert.IsTrue(foto > 0 && foto < alGuardar, "las líneas del pedido de portes no entran en la foto de las líneas de la nota");
        }
    }
}
