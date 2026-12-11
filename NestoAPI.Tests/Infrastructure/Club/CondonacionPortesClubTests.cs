using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Infraestructure.Club;
using NestoAPI.Infraestructure.PedidosVenta;
using NestoAPI.Models;
using NestoAPI.Models.PedidosVenta;
using System;
using System.Collections.Generic;
using System.Linq;

namespace NestoAPI.Tests.Infrastructure.Club
{
    /// <summary>
    /// NestoAPI#918 corte 2 (Carlos 11/12/26): la línea de condonación de portes del club (Platino 100 %, Oro 50 %, solo península) en el
    /// POST, el PUT y el carrito de la app; las tres llaves que la tienen apagada; que no se confunde con la línea de portes; y el reconocedor
    /// nocturno que la apunta en el registro de beneficios sin contar dos veces. Datos inventados.
    /// </summary>
    [TestClass]
    public class CondonacionPortesClubTests
    {
        private const string CP_MADRID = "28001";
        private const string RUTA = "FW";
        /// <summary>Con el club en vigor: los portes estándar de Madrid son 5 € (provincial desde el 01/10/26).</summary>
        private static readonly DateTime FECHA = new DateTime(2027, 1, 12);

        [TestInitialize]
        public void Inicializar()
        {
            ServicioClub.Invalidar();
            CondonacionPortesClub.Reiniciar();
            CondonacionPortesClub.Registrador = ex => { };
            CondonacionPortesClub.Hoy = () => FECHA;
        }

        [TestCleanup]
        public void Limpiar()
        {
            ServicioClub.Invalidar();
            CondonacionPortesClub.Reiniciar();
        }

        // ------------------------------------------------------------------ ayudas

        private sealed class ClubFijo : IServicioClub
        {
            public NivelVigenteClub Respuesta = NivelVigenteClub.Sin("No es miembro del club Oro y Platino.");
            public int Llamadas;

            public NivelVigenteClub NivelVigente(string empresa, string cliente)
            {
                Llamadas++;
                return Respuesta;
            }
        }

        private static NivelVigenteClub Miembro(NivelClub nivel, bool suspendido = false) =>
            new NivelVigenteClub { Nivel = nivel, Suspendido = suspendido, Sabido = true, Titular = "1000" };

        private static ClubFijo Encender(NivelVigenteClub nivel, bool interruptor = true)
        {
            var club = new ClubFijo { Respuesta = nivel };
            CondonacionPortesClub.Servicio = () => club;
            CondonacionPortesClub.Encendida = _ => interruptor;
            return club;
        }

        private static LineaPedidoVentaDTO LineaPortesDto(decimal importe = 5m) => new LineaPedidoVentaDTO
        {
            tipoLinea = Constantes.TiposLineaVenta.CUENTA_CONTABLE,
            Producto = Constantes.Cuentas.CUENTA_PORTES_CEX,
            Cantidad = 1,
            PrecioUnitario = importe,
            texto = "Portes",
            almacen = Constantes.Almacenes.ALGETE,
            delegacion = "ALG",
            formaVenta = "VAR",
            estado = Constantes.EstadosLineaVenta.EN_CURSO,
            iva = "G21",
            usuario = "NV\\Vendedora",
            fechaEntrega = new DateTime(2027, 1, 12),
            PorcentajeIva = 0.21m
        };

        private static LineaPedidoVentaDTO LineaProductoDto() => new LineaPedidoVentaDTO
        {
            tipoLinea = Constantes.TiposLineaVenta.PRODUCTO,
            Producto = "12345",
            Cantidad = 2,
            PrecioUnitario = 20m,
            almacen = Constantes.Almacenes.ALGETE,
            estado = Constantes.EstadosLineaVenta.EN_CURSO
        };

        private static PedidoVentaDTO Pedido(params LineaPedidoVentaDTO[] lineas) => new PedidoVentaDTO
        {
            empresa = "1",
            cliente = "1000",
            contacto = "0",
            iva = "G21",
            ruta = RUTA,
            fecha = FECHA,
            Lineas = lineas.ToList()
        };

        private static LinPedidoVta Fila(int orden, string producto, string texto, decimal baseImponible, short estado = 1, int picking = 0) => new LinPedidoVta
        {
            Empresa = "1",
            Número = 930001,
            Nº_Orden = orden,
            TipoLinea = Constantes.TiposLineaVenta.CUENTA_CONTABLE,
            Producto = producto,
            Texto = texto,
            Cantidad = (short)(baseImponible < 0 ? -1 : 1),
            Precio = Math.Abs(baseImponible),
            Base_Imponible = baseImponible,
            Estado = estado,
            Picking = picking,
            Almacén = Constantes.Almacenes.ALGETE,
            Delegación = "ALG",
            Forma_Venta = "VAR",
            IVA = "G21",
            Usuario = "NV\\Vendedora",
            Fecha_Entrega = new DateTime(2027, 1, 12)
        };

        // ------------------------------------------------------------------ la regla

        [TestMethod]
        public void Regla_Platino100_Oro50_Redondeo()
        {
            Assert.AreEqual(9m, ReglaCondonacionPortesClub.ImporteCondonado(9m, NivelClub.Platino));
            Assert.AreEqual(4.5m, ReglaCondonacionPortesClub.ImporteCondonado(9m, NivelClub.Oro));
            Assert.AreEqual(3.13m, ReglaCondonacionPortesClub.ImporteCondonado(6.25m, NivelClub.Oro), "3,125 → 3,13 (AwayFromZero)");
            Assert.AreEqual(0m, ReglaCondonacionPortesClub.ImporteCondonado(9m, NivelClub.Ninguno));
        }

        [TestMethod]
        public void Regla_SoloPeninsula()
        {
            Assert.IsTrue(ReglaCondonacionPortesClub.EsPeninsula("28001"));
            Assert.IsTrue(ReglaCondonacionPortesClub.EsPeninsula("8001"), "Barcelona sin el cero");
            Assert.IsFalse(ReglaCondonacionPortesClub.EsPeninsula("07001"), "Baleares");
            Assert.IsFalse(ReglaCondonacionPortesClub.EsPeninsula("35001"), "Canarias");
            Assert.IsFalse(ReglaCondonacionPortesClub.EsPeninsula("38001"), "Canarias");
            Assert.IsFalse(ReglaCondonacionPortesClub.EsPeninsula("51001"), "Ceuta");
            Assert.IsFalse(ReglaCondonacionPortesClub.EsPeninsula("52001"), "Melilla");
            Assert.IsFalse(ReglaCondonacionPortesClub.EsPeninsula("4480-670"), "Portugal");
            Assert.IsFalse(ReglaCondonacionPortesClub.EsPeninsula(""));
        }

        [TestMethod]
        public void Regla_Decidir_LasLlaves()
        {
            Assert.IsFalse(ReglaCondonacionPortesClub.Decidir(false, Miembro(NivelClub.Platino), CP_MADRID, 9m, true).Condona, "interruptor apagado");
            Assert.IsFalse(ReglaCondonacionPortesClub.Decidir(true, NivelVigenteClub.Sin("apagado"), CP_MADRID, 9m, true).Condona, "club apagado o antes de la fecha");
            Assert.IsFalse(ReglaCondonacionPortesClub.Decidir(true, Miembro(NivelClub.Oro, suspendido: true), CP_MADRID, 9m, true).Condona, "suspendida");
            Assert.IsFalse(ReglaCondonacionPortesClub.Decidir(true, Miembro(NivelClub.Oro), "35001", 9m, true).Condona, "Canarias");
            Assert.IsFalse(ReglaCondonacionPortesClub.Decidir(true, Miembro(NivelClub.Oro), CP_MADRID, 0m, true).Condona, "sin portes");
            DecisionCondonacionPortes oro = ReglaCondonacionPortesClub.Decidir(true, Miembro(NivelClub.Oro), CP_MADRID, 9m, true);
            Assert.IsTrue(oro.Condona);
            Assert.AreEqual(4.5m, oro.Importe);
            Assert.AreEqual(ReglaCondonacionPortesClub.TEXTO_ORO, oro.Texto);
        }

        [TestMethod]
        public void Regla_TextoYNivel_IdaYVuelta_YCabeEnLaColumna()
        {
            Assert.AreEqual(NivelClub.Platino, ReglaCondonacionPortesClub.NivelDeTexto(ReglaCondonacionPortesClub.TEXTO_PLATINO + "   "));
            Assert.AreEqual(NivelClub.Oro, ReglaCondonacionPortesClub.NivelDeTexto(ReglaCondonacionPortesClub.TEXTO_ORO));
            Assert.AreEqual(NivelClub.Oro, ReglaCondonacionPortesClub.NivelDeTexto("CONDONACION PORTES - CLUB ORO 50 %"), "sin la tilde");
            Assert.AreEqual(NivelClub.Ninguno, ReglaCondonacionPortesClub.NivelDeTexto("Portes"));
            Assert.AreEqual(NivelClub.Ninguno, ReglaCondonacionPortesClub.NivelDeTexto("GASTOS DE TRANSPORTE - CLUB PLATINO"), "el de la tienda no es este");
            Assert.IsTrue(ReglaCondonacionPortesClub.TEXTO_PLATINO.Length <= 50 && ReglaCondonacionPortesClub.TEXTO_ORO.Length <= 50, "LinPedidoVta.Texto es char(50)");
        }

        // ------------------------------------------------------------------ no se confunde con la línea de portes

        [TestMethod]
        public void GestorPortes_LaCondonacionNoEsLineaDePortes()
        {
            LinPedidoVta condonacion = Fila(2, Constantes.Cuentas.CUENTA_PORTES_CEX, ReglaCondonacionPortesClub.TEXTO_PLATINO, -9m);
            LinPedidoVta portes = Fila(1, Constantes.Cuentas.CUENTA_PORTES_CEX, "Portes", 9m);
            Assert.IsFalse(GestorPortes.EsLineaPortesViva(condonacion));
            Assert.IsTrue(GestorPortes.EsLineaPortesViva(portes));
            Assert.IsFalse(GestorPortes.LlevaPortesVivos(new[] { condonacion }, null), "solo con la condonación, el PUT repone los portes");

            LineaPedidoVentaDTO dto = LineaPortesDto();
            dto.texto = ReglaCondonacionPortesClub.TEXTO_ORO;
            Assert.IsFalse(GestorPortes.EsLineaPortesDto(dto));
            Assert.IsTrue(ReglaCondonacionPortesClub.EsLineaCondonacion(dto));
        }

        [TestMethod]
        public void GestorPortes_GestionarLineasPortes_ConSoloLaCondonacion_AnadeLosPortes()
        {
            LineaPedidoVentaDTO condonacion = LineaPortesDto();
            condonacion.texto = ReglaCondonacionPortesClub.TEXTO_PLATINO;
            condonacion.Cantidad = -1;
            var lineas = new List<LineaPedidoVentaDTO> { LineaProductoDto(), condonacion };
            var resultado = new ResultadoPortes { ImportePortes = 9m, CuentaPortes = Constantes.Cuentas.CUENTA_PORTES_CEX };

            ResultadoGestionPortes gestion = GestorPortes.GestionarLineasPortes(lineas, resultado, "G21", null);

            Assert.IsTrue(gestion.Modificado, "la condonación no cuenta como «ya lleva portes»");
            Assert.AreEqual(1, lineas.Count(GestorPortes.EsLineaPortesDto));
        }

        // ------------------------------------------------------------------ POST y carrito

        [TestMethod]
        public void PedidoNuevo_Apagado_NoPreguntaAlClubNiCambiaNada()
        {
            ClubFijo club = Encender(Miembro(NivelClub.Platino), interruptor: false);
            PedidoVentaDTO pedido = Pedido(LineaProductoDto(), LineaPortesDto());

            Assert.IsNull(CondonacionPortesClub.AnadirEnPedidoNuevo(pedido, CP_MADRID));

            Assert.AreEqual(2, pedido.Lineas.Count);
            Assert.AreEqual(0, club.Llamadas, "con el interruptor apagado ni se lee el nivel");
        }

        [TestMethod]
        public void PedidoNuevo_ClubSinVigor_NoCambiaNada()
        {
            // NivelVigente con Club.Activo apagado o antes de Club.FechaVigor devuelve «sin nivel»: hoy nada cambia aunque el interruptor esté a 1
            Encender(NivelVigenteClub.Sin(ReglaVigenciaClub.MOTIVO_APAGADO));
            PedidoVentaDTO pedido = Pedido(LineaProductoDto(), LineaPortesDto());

            Assert.IsNull(CondonacionPortesClub.AnadirEnPedidoNuevo(pedido, CP_MADRID));
            Assert.AreEqual(2, pedido.Lineas.Count);
        }

        [TestMethod]
        public void PedidoNuevo_Platino_AnadeLaLineaNegativa_YNoTocaLaDePortes()
        {
            Encender(Miembro(NivelClub.Platino));
            LineaPedidoVentaDTO portes = LineaPortesDto(5m);
            PedidoVentaDTO pedido = Pedido(LineaProductoDto(), portes);

            LineaPedidoVentaDTO linea = CondonacionPortesClub.AnadirEnPedidoNuevo(pedido, CP_MADRID);

            Assert.IsNotNull(linea);
            Assert.AreEqual(3, pedido.Lineas.Count);
            Assert.AreEqual(Constantes.Cuentas.CUENTA_PORTES_CEX, linea.Producto, "la misma cuenta que los portes");
            Assert.AreEqual(-1, linea.Cantidad);
            Assert.AreEqual(5m, linea.PrecioUnitario);
            Assert.AreEqual(-5m, linea.BaseImponible);
            Assert.AreEqual(ReglaCondonacionPortesClub.TEXTO_PLATINO, linea.texto);
            Assert.AreEqual(portes.almacen, linea.almacen);
            Assert.AreEqual(portes.estado, linea.estado);
            Assert.AreEqual(portes.fechaEntrega, linea.fechaEntrega);
            Assert.AreEqual(portes.PorcentajeIva, linea.PorcentajeIva);
            Assert.AreEqual(5m, portes.PrecioUnitario, "la línea de portes no se toca");
            Assert.AreEqual(0m, pedido.Lineas.Sum(l => l.BaseImponible) - LineaProductoDto().BaseImponible, "portes − condonación = 0");
        }

        [TestMethod]
        public void PedidoNuevo_Oro_LaMitad()
        {
            Encender(Miembro(NivelClub.Oro));
            PedidoVentaDTO pedido = Pedido(LineaProductoDto(), LineaPortesDto(5m));

            LineaPedidoVentaDTO linea = CondonacionPortesClub.AnadirEnPedidoNuevo(pedido, CP_MADRID);

            Assert.AreEqual(-2.5m, linea.BaseImponible);
            Assert.AreEqual(ReglaCondonacionPortesClub.TEXTO_ORO, linea.texto);
        }

        [TestMethod]
        public void PedidoNuevo_YaTraeLaCondonacion_NoAnadeOtra()
        {
            // El carrito de la app la añade al calcular lo que se cobra; el POST del mismo pedido no pone otra
            Encender(Miembro(NivelClub.Platino));
            PedidoVentaDTO pedido = Pedido(LineaProductoDto(), LineaPortesDto(5m));
            Assert.IsNotNull(CondonacionPortesClub.AnadirEnPedidoNuevo(pedido, CP_MADRID));

            Assert.IsNull(CondonacionPortesClub.AnadirEnPedidoNuevo(pedido, CP_MADRID));
            Assert.AreEqual(1, pedido.Lineas.Count(ReglaCondonacionPortesClub.EsLineaCondonacion));
        }

        [TestMethod]
        public void PedidoNuevo_SinPortes_NiPregunta()
        {
            ClubFijo club = Encender(Miembro(NivelClub.Platino));
            PedidoVentaDTO pedido = Pedido(LineaProductoDto());

            Assert.IsNull(CondonacionPortesClub.AnadirEnPedidoNuevo(pedido, CP_MADRID));
            Assert.AreEqual(0, club.Llamadas);
        }

        [TestMethod]
        public void PedidoNuevo_FueraDePeninsula_NoCondona()
        {
            Encender(Miembro(NivelClub.Platino));
            PedidoVentaDTO pedido = Pedido(LineaProductoDto(), LineaPortesDto(5m));

            Assert.IsNull(CondonacionPortesClub.AnadirEnPedidoNuevo(pedido, "07001"));
            Assert.AreEqual(2, pedido.Lineas.Count);
        }

        [TestMethod]
        public void PedidoNuevo_SiElClubFalla_ElPedidoSigueSinCondonacion()
        {
            var errores = new List<Exception>();
            CondonacionPortesClub.Registrador = errores.Add;
            CondonacionPortesClub.Encendida = _ => true;
            CondonacionPortesClub.Servicio = () => throw new InvalidOperationException("sin conexión");
            PedidoVentaDTO pedido = Pedido(LineaProductoDto(), LineaPortesDto(5m));

            Assert.IsNull(CondonacionPortesClub.AnadirEnPedidoNuevo(pedido, CP_MADRID));

            Assert.AreEqual(2, pedido.Lineas.Count);
            Assert.AreEqual(1, errores.Count, "a ELMAH");
        }

        // ------------------------------------------------------------------ PUT

        [TestMethod]
        public void PedidoModificado_Apagado_Nada()
        {
            ClubFijo club = Encender(Miembro(NivelClub.Platino), interruptor: false);
            var lineas = new List<LinPedidoVta> { Fila(1, Constantes.Cuentas.CUENTA_PORTES_CEX, "Portes", 5m) };

            Assert.IsNull(CondonacionPortesClub.PlanPedidoModificado("1", "1000", CP_MADRID, RUTA, FECHA, lineas));
            Assert.AreEqual(0, club.Llamadas);
        }

        [TestMethod]
        public void PedidoModificado_ConPortesSinCondonacion_LaAnade()
        {
            Encender(Miembro(NivelClub.Oro));
            var lineas = new List<LinPedidoVta> { Fila(1, Constantes.Cuentas.CUENTA_PORTES_ONTIME, "Portes", 5m) };

            PlanCondonacionPut plan = CondonacionPortesClub.PlanPedidoModificado("1", "1000", CP_MADRID, RUTA, FECHA, lineas);

            Assert.IsNotNull(plan);
            Assert.AreEqual(0, plan.Quitar.Count);
            Assert.AreEqual(Constantes.Cuentas.CUENTA_PORTES_ONTIME, plan.Anadir.Producto);
            Assert.AreEqual(-2.5m, plan.Anadir.BaseImponible);
        }

        [TestMethod]
        public void PedidoModificado_YaEstaLaQueToca_Nada()
        {
            Encender(Miembro(NivelClub.Platino));
            var lineas = new List<LinPedidoVta>
            {
                Fila(1, Constantes.Cuentas.CUENTA_PORTES_CEX, "Portes", 5m),
                Fila(2, Constantes.Cuentas.CUENTA_PORTES_CEX, ReglaCondonacionPortesClub.TEXTO_PLATINO, -5m)
            };

            Assert.IsNull(CondonacionPortesClub.PlanPedidoModificado("1", "1000", CP_MADRID, RUTA, FECHA, lineas));
        }

        [TestMethod]
        public void PedidoModificado_SeQuitanLosPortes_SeQuitaLaCondonacion_SinPreguntarAlClub()
        {
            ClubFijo club = Encender(Miembro(NivelClub.Platino));
            LinPedidoVta condonacion = Fila(2, Constantes.Cuentas.CUENTA_PORTES_CEX, ReglaCondonacionPortesClub.TEXTO_PLATINO, -5m);

            PlanCondonacionPut plan = CondonacionPortesClub.PlanPedidoModificado("1", "1000", CP_MADRID, RUTA, FECHA, new List<LinPedidoVta> { condonacion });

            CollectionAssert.AreEqual(new[] { condonacion }, plan.Quitar);
            Assert.IsNull(plan.Anadir);
            Assert.AreEqual(0, club.Llamadas);
        }

        [TestMethod]
        public void PedidoModificado_HaCambiadoElImporte_SeRehace()
        {
            // Un vendedor le cambió el precio a la condonación (o pasó de Oro a Platino): se quita y se pone la que toca
            Encender(Miembro(NivelClub.Platino));
            LinPedidoVta condonacion = Fila(2, Constantes.Cuentas.CUENTA_PORTES_CEX, ReglaCondonacionPortesClub.TEXTO_ORO, -2.5m);
            var lineas = new List<LinPedidoVta> { Fila(1, Constantes.Cuentas.CUENTA_PORTES_CEX, "Portes", 5m), condonacion };

            PlanCondonacionPut plan = CondonacionPortesClub.PlanPedidoModificado("1", "1000", CP_MADRID, RUTA, FECHA, lineas);

            CollectionAssert.AreEqual(new[] { condonacion }, plan.Quitar);
            Assert.AreEqual(-5m, plan.Anadir.BaseImponible);
            Assert.AreEqual(ReglaCondonacionPortesClub.TEXTO_PLATINO, plan.Anadir.texto);
        }

        [TestMethod]
        public void PedidoModificado_SuspendidaOSinNivel_SeQuita()
        {
            Encender(Miembro(NivelClub.Platino, suspendido: true));
            LinPedidoVta condonacion = Fila(2, Constantes.Cuentas.CUENTA_PORTES_CEX, ReglaCondonacionPortesClub.TEXTO_PLATINO, -5m);
            var lineas = new List<LinPedidoVta> { Fila(1, Constantes.Cuentas.CUENTA_PORTES_CEX, "Portes", 5m), condonacion };

            PlanCondonacionPut plan = CondonacionPortesClub.PlanPedidoModificado("1", "1000", CP_MADRID, RUTA, FECHA, lineas);

            CollectionAssert.AreEqual(new[] { condonacion }, plan.Quitar);
            Assert.IsNull(plan.Anadir);
        }

        [TestMethod]
        public void PedidoModificado_CondonacionEnPicking_NoSeToca()
        {
            Encender(Miembro(NivelClub.Platino, suspendido: true));
            var lineas = new List<LinPedidoVta>
            {
                Fila(1, Constantes.Cuentas.CUENTA_PORTES_CEX, "Portes", 5m, picking: 77),
                Fila(2, Constantes.Cuentas.CUENTA_PORTES_CEX, ReglaCondonacionPortesClub.TEXTO_PLATINO, -5m, picking: 77)
            };

            Assert.IsNull(CondonacionPortesClub.PlanPedidoModificado("1", "1000", CP_MADRID, RUTA, FECHA, lineas));
        }

        [TestMethod]
        public void PedidoModificado_CondonacionYaServida_NoCuentaComoViva()
        {
            Encender(Miembro(NivelClub.Platino));
            var lineas = new List<LinPedidoVta>
            {
                Fila(2, Constantes.Cuentas.CUENTA_PORTES_CEX, ReglaCondonacionPortesClub.TEXTO_PLATINO, -5m, estado: Constantes.EstadosLineaVenta.ALBARAN)
            };

            Assert.IsNull(CondonacionPortesClub.PlanPedidoModificado("1", "1000", CP_MADRID, RUTA, FECHA, lineas), "lo servido no se toca");
        }

        // ------------------------------------------------------------------ decisiones del 11/12/26

        [TestMethod]
        public void Regla_SoloServicioEstandar_ConLaFuenteDeGestorPortes()
        {
            Assert.AreEqual(5m, GestorPortes.ImportePortesEstandar(CP_MADRID, FECHA));
            Assert.AreEqual(Constantes.Portes.PENINSULAR, GestorPortes.ImportePortesEstandar("08001", FECHA));
            Assert.IsTrue(ReglaCondonacionPortesClub.EsServicioEstandar("FW", CP_MADRID, FECHA, new[] { 5m }));
            Assert.IsTrue(ReglaCondonacionPortesClub.EsServicioEstandar(null, "08001", FECHA, new[] { Constantes.Portes.PENINSULAR }), "sin ruta, como GestorPortes");
            Assert.IsTrue(ReglaCondonacionPortesClub.EsServicioEstandar("AT", CP_MADRID, FECHA, new[] { 5m, 5m }), "dos portes estándar");
            Assert.IsFalse(ReglaCondonacionPortesClub.EsServicioEstandar("FW", CP_MADRID, FECHA, new[] { 12m }), "portes subidos (urgente o especial)");
            Assert.IsFalse(ReglaCondonacionPortesClub.EsServicioEstandar("FW", CP_MADRID, FECHA, new[] { 5m, 12m }), "una línea no estándar basta");
            Assert.IsFalse(ReglaCondonacionPortesClub.EsServicioEstandar(Constantes.Pedidos.RUTA_GLOVO, CP_MADRID, FECHA, new[] { 5m }), "Glovo");
            Assert.IsFalse(ReglaCondonacionPortesClub.EsServicioEstandar("AM", CP_MADRID, FECHA, new[] { 5m }), "recogida en tienda");
            Assert.IsFalse(ReglaCondonacionPortesClub.EsServicioEstandar("FW", CP_MADRID, FECHA, new decimal[0]), "sin portes");

            DecisionCondonacionPortes d = ReglaCondonacionPortesClub.Decidir(true, Miembro(NivelClub.Platino), CP_MADRID, 12m, false);
            Assert.IsFalse(d.Condona);
            Assert.AreEqual(ReglaCondonacionPortesClub.MOTIVO_NO_ESTANDAR, d.Motivo);
        }

        [TestMethod]
        public void PedidoNuevo_PortesNoEstandar_NoCondona()
        {
            Encender(Miembro(NivelClub.Platino));
            PedidoVentaDTO pedido = Pedido(LineaProductoDto(), LineaPortesDto(12m));

            Assert.IsNull(CondonacionPortesClub.AnadirEnPedidoNuevo(pedido, CP_MADRID));
            Assert.AreEqual(2, pedido.Lineas.Count);
        }

        [TestMethod]
        public void PedidoModificado_AlmacenOComprasLaQuitan_NoSeRepone_YSePideElRastro()
        {
            Encender(Miembro(NivelClub.Platino));
            var lineas = new List<LinPedidoVta> { Fila(1, Constantes.Cuentas.CUENTA_PORTES_CEX, "Portes", 5m) };

            PlanCondonacionPut plan = CondonacionPortesClub.PlanPedidoModificado("1", "1000", CP_MADRID, RUTA, FECHA, lineas, quitadaAhoraPorQuienPuede: true);

            Assert.IsNotNull(plan);
            Assert.IsNull(plan.Anadir);
            Assert.AreEqual(0, plan.Quitar.Count);
            Assert.IsTrue(plan.ApuntarRastroQuitada);
        }

        [TestMethod]
        public void PedidoModificado_LaQuitaOtroUsuario_SeReponeComoHoy()
        {
            Encender(Miembro(NivelClub.Platino));
            var lineas = new List<LinPedidoVta> { Fila(1, Constantes.Cuentas.CUENTA_PORTES_CEX, "Portes", 5m) };

            PlanCondonacionPut plan = CondonacionPortesClub.PlanPedidoModificado("1", "1000", CP_MADRID, RUTA, FECHA, lineas, quitadaAhoraPorQuienPuede: false,
                quitadaAntesAProposito: () => false);

            Assert.AreEqual(-5m, plan.Anadir.BaseImponible);
            Assert.IsFalse(plan.ApuntarRastroQuitada);
        }

        [TestMethod]
        public void PedidoModificado_ConRastroDeQuitadaAProposito_NoSeRepone_AunqueGuardeOtro()
        {
            Encender(Miembro(NivelClub.Platino));
            var lineas = new List<LinPedidoVta> { Fila(1, Constantes.Cuentas.CUENTA_PORTES_CEX, "Portes", 5m) };
            int lecturas = 0;

            Assert.IsNull(CondonacionPortesClub.PlanPedidoModificado("1", "1000", CP_MADRID, RUTA, FECHA, lineas, false, () => { lecturas++; return true; }));
            Assert.AreEqual(1, lecturas);
        }

        [TestMethod]
        public void PedidoModificado_ElRastroSoloSeLeeSiIbaAPonerla()
        {
            Encender(Miembro(NivelClub.Platino));
            var lineas = new List<LinPedidoVta>
            {
                Fila(1, Constantes.Cuentas.CUENTA_PORTES_CEX, "Portes", 5m),
                Fila(2, Constantes.Cuentas.CUENTA_PORTES_CEX, ReglaCondonacionPortesClub.TEXTO_PLATINO, -5m)
            };
            int lecturas = 0;

            Assert.IsNull(CondonacionPortesClub.PlanPedidoModificado("1", "1000", CP_MADRID, RUTA, FECHA, lineas, false, () => { lecturas++; return true; }));
            Assert.AreEqual(0, lecturas, "ya estaba la que toca: ni se lee");
        }

        [TestMethod]
        public void RastroQuitada_TablaYClaveDelPedido()
        {
            Modificacion m = CondonacionPortesClub.RastroQuitada("1  ", 930001, "NV\\Almacen",
                new[] { Fila(2, Constantes.Cuentas.CUENTA_PORTES_CEX, ReglaCondonacionPortesClub.TEXTO_PLATINO, -5m) });

            Assert.AreEqual(ReglaCondonacionPortesClub.TABLA_RASTRO_QUITADA, m.Tabla);
            Assert.AreEqual("1/930001", m.Anterior);
            StringAssert.Contains(m.Nuevo, "5.00");
            Assert.AreEqual("NV\\Almacen", m.Usuario);
        }

        // ------------------------------------------------------------------ el picking (entregas parciales)

        [TestMethod]
        public void Picking_Apagado_NiPreguntaAlClub()
        {
            ClubFijo club = Encender(Miembro(NivelClub.Platino), interruptor: false);
            Assert.IsNull(CondonacionPortesClub.DecidirPortesDelPicking("1", "1000", CP_MADRID, RUTA, FECHA, 5m, () => false));
            Assert.AreEqual(0, club.Llamadas);
        }

        [TestMethod]
        public void Picking_Oro_LaMitadDeLosPortesQueAnade()
        {
            Encender(Miembro(NivelClub.Oro));
            DecisionCondonacionPortes d = CondonacionPortesClub.DecidirPortesDelPicking("1", "1000", CP_MADRID, RUTA, FECHA, 5m, () => false);

            Assert.AreEqual(2.5m, d.Importe);
            Assert.AreEqual(ReglaCondonacionPortesClub.TEXTO_ORO, d.Texto);
            NestoAPI.Models.Picking.LineaPedidoPicking linea = ReglaCondonacionPortesClub.LineaPicking(d, Constantes.Cuentas.CUENTA_PORTES_ONTIME, FECHA);
            Assert.AreEqual(-1, linea.Cantidad);
            Assert.AreEqual(-1, linea.CantidadReservada);
            Assert.AreEqual(-2.5m, linea.BaseImponible);
            Assert.AreEqual(Constantes.Cuentas.CUENTA_PORTES_ONTIME, linea.Producto);
            Assert.AreEqual(ReglaCondonacionPortesClub.TEXTO_ORO, linea.Texto);
        }

        [TestMethod]
        public void Picking_NoSocia_FueraDePeninsula_QuitadaAProposito_NoCondona()
        {
            Encender(NivelVigenteClub.Sin("No es miembro del club Oro y Platino."));
            Assert.IsNull(CondonacionPortesClub.DecidirPortesDelPicking("1", "1000", CP_MADRID, RUTA, FECHA, 5m, () => false));

            Encender(Miembro(NivelClub.Platino));
            Assert.IsNull(CondonacionPortesClub.DecidirPortesDelPicking("1", "1000", "07001", RUTA, FECHA, 20m, () => false), "Baleares");
            Assert.IsNull(CondonacionPortesClub.DecidirPortesDelPicking("1", "1000", CP_MADRID, RUTA, FECHA, 5m, () => true), "quitada a propósito");
            Assert.IsNull(ReglaCondonacionPortesClub.LineaPicking(null, Constantes.Cuentas.CUENTA_PORTES_CEX, FECHA));
        }

        [TestMethod]
        public void Picking_SiElClubFalla_PortesSinCondonarYElmah()
        {
            var errores = new List<Exception>();
            CondonacionPortesClub.Registrador = errores.Add;
            CondonacionPortesClub.Encendida = _ => true;
            CondonacionPortesClub.Servicio = () => throw new InvalidOperationException("sin conexión");

            Assert.IsNull(CondonacionPortesClub.DecidirPortesDelPicking("1", "1000", CP_MADRID, RUTA, FECHA, 5m, () => false));
            Assert.AreEqual(1, errores.Count);
        }

        [TestMethod]
        public void Picking_LlevaPortes_LaCondonacionNoCuenta_ElReembolsoComoAntes()
        {
            NestoAPI.Models.Picking.LineaPedidoPicking Linea(string cuenta, string texto) => new NestoAPI.Models.Picking.LineaPedidoPicking
            {
                TipoLinea = Constantes.TiposLineaVenta.CUENTA_CONTABLE,
                Producto = cuenta,
                Texto = texto
            };
            var soloCondonacion = new NestoAPI.Models.Picking.PedidoPicking(null) { Lineas = { Linea(Constantes.Cuentas.CUENTA_PORTES_CEX, ReglaCondonacionPortesClub.TEXTO_PLATINO) } };
            var conPortes = new NestoAPI.Models.Picking.PedidoPicking(null) { Lineas = { Linea(Constantes.Cuentas.CUENTA_PORTES_CEX, "Portes") } };
            var conReembolso = new NestoAPI.Models.Picking.PedidoPicking(null) { Lineas = { Linea(Constantes.Cuentas.CUENTA_PORTES_VENTA_GENERAL, Constantes.Portes.TEXTO_COMISION_REEMBOLSO) } };

            Assert.IsFalse(soloCondonacion.LlevaPortes(), "solo la condonación: no lleva portes");
            Assert.IsTrue(conPortes.LlevaPortes());
            Assert.IsTrue(conReembolso.LlevaPortes(), "la comisión contra reembolso sigue contando como antes");
            Assert.IsFalse(GestorPortes.EsCuentaPortesSinCondonacion(Constantes.TiposLineaVenta.CUENTA_CONTABLE, Constantes.Cuentas.CUENTA_PORTES_CEX, "CONDONACION PORTES - CLUB ORO 50 %"));
        }

        [TestMethod]
        public void Picking_AsignarLaPasada_LaCondonacionNoCaeEnLaFilaDeLosPortes()
        {
            var pedido = new NestoAPI.Models.Picking.PedidoPicking(null) { Empresa = "1", Id = 930001 };
            LinPedidoVta portes = Fila(0, Constantes.Cuentas.CUENTA_PORTES_CEX, "Portes", 5m);
            LinPedidoVta condonacion = Fila(0, Constantes.Cuentas.CUENTA_PORTES_CEX, ReglaCondonacionPortesClub.TEXTO_PLATINO, -5m);
            portes.Picking = null;
            condonacion.Picking = null;
            var local = new List<LinPedidoVta> { portes, condonacion };
            var lineaPicking = new NestoAPI.Models.Picking.LineaPedidoPicking { TipoLinea = Constantes.TiposLineaVenta.CUENTA_CONTABLE, Producto = Constantes.Cuentas.CUENTA_PORTES_CEX };

            Assert.AreSame(portes, NestoAPI.Models.Picking.AsignadorPicking.LineaNuevaDeLaPasada(local, pedido, lineaPicking, 555));
            portes.Picking = 555;
            Assert.AreSame(condonacion, NestoAPI.Models.Picking.AsignadorPicking.LineaNuevaDeLaPasada(local, pedido, lineaPicking, 555));
            condonacion.Picking = 555;
            Assert.AreSame(portes, NestoAPI.Models.Picking.AsignadorPicking.LineaNuevaDeLaPasada(local, pedido, lineaPicking, 555), "todas asignadas: como antes");
        }

        // ------------------------------------------------------------------ el reconocedor nocturno

        private sealed class LectorFijo : ILectorCondonacionesPortesClub
        {
            public List<CondonacionPortesServida> Filas = new List<CondonacionPortesServida>();
            public DateTime? Desde;
            public int Lecturas;

            public List<CondonacionPortesServida> Leer(string empresa, DateTime desde, DateTime hasta)
            {
                Lecturas++;
                Desde = desde;
                return Filas;
            }
        }

        private static ServicioClub Club(Dictionary<string, string> parametros, DateTime hoy)
        {
            IRepositorioClub repo = A.Fake<IRepositorioClub>();
            A.CallTo(() => repo.LeerParametros(A<string>._)).Returns(parametros);
            A.CallTo(() => repo.ExistenTablas()).Returns(true);
            A.CallTo(() => repo.LeerMiembros(A<string>._)).Returns(new List<MiembroClub>());
            A.CallTo(() => repo.LeerUltimaFoto(A<string>._)).Returns(null);
            return new ServicioClub(() => repo, _ => new Dictionary<string, string>(), () => hoy, _ => { });
        }

        private static Dictionary<string, string> Parametros(string activo, string condonacion, string vigor = "2027-01-01") =>
            new Dictionary<string, string>
            {
                [ParametrosClub.CLAVE_ACTIVO] = activo,
                [ParametrosClub.CLAVE_CONDONACION_PORTES] = condonacion,
                [ParametrosClub.CLAVE_FECHA_VIGOR] = vigor
            };

        [TestMethod]
        public void Reconocedor_ApagadoOAntesDeLaFecha_NoLeeNada()
        {
            var hoy = new DateTime(2027, 2, 10);
            var lector = new LectorFijo();
            var apuntes = new List<ApunteBeneficioClub>();
            Func<ApunteBeneficioClub, ResultadoApunteRegistroClub> apuntar = a => { apuntes.Add(a); return new ResultadoApunteRegistroClub { Hecho = true }; };

            new ReconocedorCondonacionPortesClub(Club(Parametros("0", "1"), hoy), lector, apuntar).Reconocer("1", hoy);
            ServicioClub.Invalidar();
            new ReconocedorCondonacionPortesClub(Club(Parametros("1", "0"), hoy), lector, apuntar).Reconocer("1", hoy);
            ServicioClub.Invalidar();
            new ReconocedorCondonacionPortesClub(Club(Parametros("1", "1"), new DateTime(2026, 12, 11)), lector, apuntar).Reconocer("1", new DateTime(2026, 12, 11));

            Assert.AreEqual(0, lector.Lecturas);
            Assert.AreEqual(0, apuntes.Count);
        }

        [TestMethod]
        public void Reconocedor_ApuntaCadaPedidoConSuReferencia_YNoAntesDeLaFechaDeVigor()
        {
            var hoy = new DateTime(2027, 1, 20);
            var lector = new LectorFijo
            {
                Filas =
                {
                    new CondonacionPortesServida { Empresa = "1", Pedido = 940001, Cliente = "1000", Texto = ReglaCondonacionPortesClub.TEXTO_PLATINO, Fecha = hoy.AddDays(-2), Importe = 9m },
                    new CondonacionPortesServida { Empresa = "3", Pedido = 940002, Cliente = "1001", Texto = ReglaCondonacionPortesClub.TEXTO_ORO, Fecha = hoy.AddDays(-1), Importe = 4.5m },
                    new CondonacionPortesServida { Empresa = "1", Pedido = 940003, Cliente = "1002", Texto = "Portes raros", Fecha = hoy, Importe = 3m }
                }
            };
            var apuntes = new List<ApunteBeneficioClub>();
            ResultadoReconocimientoPortesClub r = new ReconocedorCondonacionPortesClub(Club(Parametros("1", "1"), hoy), lector,
                a => { apuntes.Add(a); return new ResultadoApunteRegistroClub { Hecho = apuntes.Count == 1, YaEstaba = apuntes.Count == 2 }; })
                .Reconocer("1", hoy);

            Assert.AreEqual(new DateTime(2027, 1, 1), lector.Desde, "nunca antes de la entrada en vigor");
            Assert.AreEqual(2, apuntes.Count, "la de texto que no es del club no se apunta");
            Assert.AreEqual("Pedido 940001", apuntes[0].Referencia, "la misma referencia que a mano: no se cuenta dos veces");
            Assert.AreEqual(ClavesBeneficioClub.PORTES, apuntes[0].Clave);
            Assert.AreEqual("Platino", apuntes[0].Nivel);
            Assert.AreEqual(9m, apuntes[0].Importe);
            Assert.AreEqual(940001, apuntes[0].Pedido);
            Assert.AreEqual("Pedido 3/940002", apuntes[1].Referencia, "la empresa espejo, aparte");
            Assert.AreEqual("Oro", apuntes[1].Nivel);
            Assert.AreEqual(3, r.Leidas);
            Assert.AreEqual(1, r.Apuntadas);
            Assert.AreEqual(1, r.YaEstaban);
            Assert.AreEqual(1, r.Fallidas);
        }

        [TestMethod]
        public void Reconocedor_LaVentanaEsDe35Dias()
        {
            var hoy = new DateTime(2027, 6, 30);
            var lector = new LectorFijo();
            new ReconocedorCondonacionPortesClub(Club(Parametros("1", "1"), hoy), lector, a => null).Reconocer("1", hoy);
            Assert.AreEqual(hoy.AddDays(-ReconocedorCondonacionPortesClub.DIAS_ATRAS), lector.Desde);
        }

        [TestMethod]
        public void Sql_DelReconocedor_SoloLineasServidasDeCuentaConElTextoDelClub()
        {
            string sql = LectorCondonacionesPortesClubSql.SQL;
            StringAssert.Contains(sql, "l.TipoLinea = 2");
            StringAssert.Contains(sql, "l.Estado >= 2");
            StringAssert.Contains(sql, "l.Producto LIKE '624%'");
            StringAssert.Contains(sql, "WITH (NOLOCK)");
            StringAssert.Contains(sql, "l.Empresa IN (@empresa, @espejo)");
            StringAssert.Contains(sql, "-SUM(l.[Base Imponible])");
            Assert.IsFalse(LectorMiClubSql.SQL_PORTES.Contains("CONDONACI"), "las líneas de condonación no las lee SQL_PORTES: solo el registro (sin contar dos veces)");
            Assert.IsFalse(BeneficioPortesClub.PREFIJO_TEXTO.StartsWith(ReglaCondonacionPortesClub.PREFIJO_TEXTO.Substring(0, 10)));
        }

        [TestMethod]
        public void Parametros_ElInterruptorSinFilaEstaApagado()
        {
            Assert.IsFalse(ParametrosClub.Desde(new Dictionary<string, string>()).CondonacionPortes);
            Assert.IsFalse(ParametrosClub.Desde(new Dictionary<string, string> { [ParametrosClub.CLAVE_CONDONACION_PORTES] = "si" }).CondonacionPortes);
            Assert.IsTrue(ParametrosClub.Desde(new Dictionary<string, string> { [ParametrosClub.CLAVE_CONDONACION_PORTES] = "1" }).CondonacionPortes);
            CollectionAssert.Contains(ParametrosClub.Claves.ToList(), ParametrosClub.CLAVE_CONDONACION_PORTES);
        }
    }
}
