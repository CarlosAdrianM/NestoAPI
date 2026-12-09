using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Infraestructure.Sincronizacion.OfertasTienda;
using NestoAPI.Models.Sincronizacion;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using static NestoAPI.Tests.Infrastructure.Sincronizacion.DatosOfertasTienda;

namespace NestoAPI.Tests.Infrastructure.Sincronizacion
{
    /// <summary>
    /// NestoAPI#877 (sugerencia 1618, Carlos 09/12/26): las ofertas N+M de Nesto con audiencia viajan a la tienda online (mensaje «Ofertas»
    /// por sincronizacion-tablas) para que el carrito las pinte. LA REGLA (pura) y el constructor de los mensajes.
    /// </summary>
    [TestClass]
    public class OfertasTiendaTests
    {
        private static readonly DateTime HOY = new DateTime(2026, 12, 9);
        private static readonly DateTime FIN_DE_ANNO = new DateTime(2026, 12, 31);

        // ------------------------------------------------------------------
        // El nombre: la misma etiqueta que la plantilla de venta
        // ------------------------------------------------------------------

        [TestMethod]
        public void Etiqueta_EsLaDeLaPlantilla_NMasM()
        {
            Assert.AreEqual("6+1", ReglaOfertaTienda.Etiqueta(6, 1));
            Assert.AreEqual("12+2", ReglaOfertaTienda.Etiqueta(12, 2));
        }

        // ------------------------------------------------------------------
        // Qué puede ir activa por la fila
        // ------------------------------------------------------------------

        [TestMethod]
        public void MotivoNoActiva_SinAudiencia_NoSePublica()
        {
            Assert.AreEqual(ReglaOfertaTienda.MOTIVO_AUDIENCIA_CERO, ReglaOfertaTienda.MotivoNoActivaPorLaFila(Oferta(1, "44724", audiencia: 0), HOY));
        }

        [TestMethod]
        public void MotivoNoActiva_Denegada_NoSePublica()
        {
            Assert.AreEqual(ReglaOfertaTienda.MOTIVO_DENEGADA, ReglaOfertaTienda.MotivoNoActivaPorLaFila(Oferta(1, "44724", denegar: true), HOY));
        }

        [TestMethod]
        public void MotivoNoActiva_Caducada_DiceElDia()
        {
            StringAssert.Contains(ReglaOfertaTienda.MotivoNoActivaPorLaFila(Oferta(1, "44724", hasta: HOY.AddDays(-1)), HOY), "08/12/2026");
        }

        [TestMethod]
        public void MotivoNoActiva_AcabaHoyOEmpiezaMasTarde_SiPuedeIrActiva()
        {
            Assert.IsNull(ReglaOfertaTienda.MotivoNoActivaPorLaFila(Oferta(1, "44724", hasta: HOY), HOY), "El último día todavía vale");
            Assert.IsNull(ReglaOfertaTienda.MotivoNoActivaPorLaFila(Oferta(1, "44724", desde: HOY.AddDays(5)), HOY),
                "Lo que aún no ha empezado viaja con su FechaDesde: la tienda la aplica ese día");
        }

        // ------------------------------------------------------------------
        // Los productos de la oferta
        // ------------------------------------------------------------------

        [TestMethod]
        public void Productos_OfertaDeProducto_SuProducto()
        {
            ProductosOfertaTienda r = ReglaOfertaTienda.Productos(Oferta(1, "44724"), new[] { Producto("44724") }, null, HOY);

            CollectionAssert.AreEqual(new[] { "44724" }, r.Incluidos);
        }

        [TestMethod]
        public void Productos_ProductoNulo_NoEntra()
        {
            ProductosOfertaTienda r = ReglaOfertaTienda.Productos(Oferta(1, "40144"), new[] { Producto("40144", estado: -1) }, null, HOY);

            Assert.AreEqual(0, r.Incluidos.Count);
            Assert.AreEqual(ReglaOfertaTienda.MOTIVO_NULO, r.Fuera.Single().Motivo);
        }

        [TestMethod]
        public void Productos_QueLaTiendaNoPublica_NoEntran()
        {
            ProductosOfertaTienda r = ReglaOfertaTienda.Productos(Oferta(1, "50001"), new[] { Producto("50001", ficticio: true) }, null, HOY);

            Assert.AreEqual(0, r.Incluidos.Count);
            StringAssert.Contains(r.Fuera.Single().Motivo, "la tienda no lo publica: es un producto ficticio");
        }

        [TestMethod]
        public void Productos_SinPvp_NoEntra()
        {
            ProductoOfertaTienda reservado = Producto("50002");
            reservado.Pvp = null;

            Assert.AreEqual(0, ReglaOfertaTienda.Productos(Oferta(1, "50002"), new[] { reservado }, null, HOY).Incluidos.Count);
        }

        [TestMethod]
        public void Productos_ProductoQueNoExiste_DiceElMotivo()
        {
            ProductosOfertaTienda r = ReglaOfertaTienda.Productos(Oferta(1, "99999"), new ProductoOfertaTienda[0], null, HOY);

            Assert.AreEqual(ReglaOfertaTienda.MOTIVO_NO_EXISTE, r.Fuera.Single().Motivo);
        }

        /// <summary>#904: una oferta de familia lleva la lista de productos que entran (de la familia, con su subgrupo y su filtro), ordenada.</summary>
        [TestMethod]
        public void Productos_OfertaDeFamilia_LosDeLaFamiliaConSubgrupoYFiltro()
        {
            ProductoOfertaTienda[] productos =
            {
                Producto("40400", nombre: "TONICO KERAPLANT"),
                Producto("40396", nombre: "TONICO LISAP"),
                Producto("40401", nombre: "GEL FIJADOR"),
                Producto("40402", nombre: "TONICO DESECHABLE", subGrupo: "DES"),
                Producto("30000", familia: "Otra", nombre: "TONICO OTRA")
            };

            ProductosOfertaTienda r = ReglaOfertaTienda.Productos(Oferta(1, familia: "Lisap", subGrupo: "COS", filtro: "TONICO"), productos, null, HOY);

            CollectionAssert.AreEqual(new[] { "40396", "40400" }, r.Incluidos);
        }

        /// <summary>#564: Genéricos 6+1 y Genéricos + DES 6+1 denegada: los desechables no entran en el 6+1.</summary>
        [TestMethod]
        public void Productos_ConEseNMasMDenegado_NoEntran()
        {
            FilaOfertaTienda autorizada = Oferta(1, familia: "Genericos");
            FilaOfertaTienda denegacion = Oferta(2, familia: "Genericos", subGrupo: "DES", denegar: true, audiencia: 0);
            ProductoOfertaTienda[] productos = { Producto("44700", familia: "Genericos"), Producto("44731", familia: "Genericos", subGrupo: "DES") };

            ProductosOfertaTienda r = ReglaOfertaTienda.Productos(autorizada, productos, new[] { autorizada, denegacion }, HOY);

            CollectionAssert.AreEqual(new[] { "44700" }, r.Incluidos);
            StringAssert.Contains(r.Fuera.Single(f => f.Producto == "44731").Motivo, "denegado");
        }

        [TestMethod]
        public void Productos_DenegacionDeOtroNMasM_OCaducada_NoQuitaNada()
        {
            FilaOfertaTienda autorizada = Oferta(1, "44731", n: 6, m: 1);
            FilaOfertaTienda otraProporcion = Oferta(2, "44731", n: 10, m: 1, denegar: true, audiencia: 0);
            FilaOfertaTienda caducada = Oferta(3, "44731", n: 6, m: 1, denegar: true, audiencia: 0, hasta: HOY.AddDays(-1));

            ProductosOfertaTienda r = ReglaOfertaTienda.Productos(autorizada, new[] { Producto("44731") }, new[] { autorizada, otraProporcion, caducada }, HOY);

            CollectionAssert.AreEqual(new[] { "44731" }, r.Incluidos);
        }

        // ------------------------------------------------------------------
        // Qué se hace tras guardar
        // ------------------------------------------------------------------

        [TestMethod]
        public void Decidir_PuedeIrActiva_Activa()
        {
            Assert.AreEqual(AccionOfertaTienda.Activa, ReglaOfertaTienda.Decidir(Oferta(1, "44724"), 0, null));
        }

        [TestMethod]
        public void Decidir_PasaAAudienciaCero_SeRetira()
        {
            Assert.AreEqual(AccionOfertaTienda.Retirada, ReglaOfertaTienda.Decidir(Oferta(1, "44724", audiencia: 0), 1, ReglaOfertaTienda.MOTIVO_AUDIENCIA_CERO));
        }

        [TestMethod]
        public void Decidir_NuncaPublicadaYConAudienciaCero_NoSeManda()
        {
            Assert.AreEqual(AccionOfertaTienda.Nada, ReglaOfertaTienda.Decidir(Oferta(1, "44724", audiencia: 0), 0, ReglaOfertaTienda.MOTIVO_AUDIENCIA_CERO));
        }

        [TestMethod]
        public void Decidir_Borrada_SeRetiraSoloSiTeniaAudiencia()
        {
            Assert.AreEqual(AccionOfertaTienda.Retirada, ReglaOfertaTienda.Decidir(null, 2, ReglaOfertaTienda.MOTIVO_BORRADA));
            Assert.AreEqual(AccionOfertaTienda.Nada, ReglaOfertaTienda.Decidir(null, 0, ReglaOfertaTienda.MOTIVO_BORRADA));
        }

        [TestMethod]
        public void Decidir_ConAudienciaPeroCaducada_SeRetira()
        {
            Assert.AreEqual(AccionOfertaTienda.Retirada, ReglaOfertaTienda.Decidir(Oferta(1, "44724", hasta: HOY.AddDays(-3)), 1, "caducada"));
        }

        [TestMethod]
        public void HayQueAvisar_SoloSiTeniaOTieneAudiencia()
        {
            Assert.IsFalse(ReglaOfertaTienda.HayQueAvisar(0, 0));
            Assert.IsTrue(ReglaOfertaTienda.HayQueAvisar(0, 1));
            Assert.IsTrue(ReglaOfertaTienda.HayQueAvisar(2, 0));
        }

        // ------------------------------------------------------------------
        // El mensaje
        // ------------------------------------------------------------------

        [TestMethod]
        public void Mensaje_Activa_LlevaTodoLoAcordadoConLaTienda()
        {
            FilaOfertaTienda fila = Oferta(792, "44724", n: 6, m: 1, audiencia: 2, desde: new DateTime(2026, 12, 1), hasta: FIN_DE_ANNO, acumula: true);

            OfertaSyncMessage m = ReglaOfertaTienda.Mensaje("1", 792, fila, AccionOfertaTienda.Activa, new[] { "44724" }, "NUEVAVISION\\Manuel", HOY);

            Assert.AreEqual("Ofertas", m.Tabla);
            Assert.AreEqual("Nesto", m.Source, "El propio API lo reconoce como eco y no lo procesa");
            Assert.AreEqual("1", m.Empresa);
            Assert.AreEqual("NM", m.Tipo);
            Assert.AreEqual(792, m.Id);
            Assert.AreEqual("activa", m.Estado);
            Assert.AreEqual(new DateTime(2026, 12, 1), m.FechaDesde);
            Assert.AreEqual(FIN_DE_ANNO, m.FechaHasta);
            Assert.AreEqual(2, m.Audiencia);
            Assert.AreEqual(6, m.N);
            Assert.AreEqual(1, m.M);
            CollectionAssert.AreEqual(new[] { "44724" }, m.Productos);
            Assert.IsFalse(m.Mezclable);
            Assert.IsTrue(m.AcumulaPrecioEspecial);
            Assert.AreEqual("6+1", m.Nombre);
            Assert.AreEqual(fila.FechaModificacion, m.FechaModificacion);
        }

        [TestMethod]
        public void Mensaje_DeFamilia_EsMezclable()
        {
            OfertaSyncMessage m = ReglaOfertaTienda.Mensaje("1", 41, Oferta(41, familia: "CV", n: 3, m: 1), AccionOfertaTienda.Activa,
                new[] { "40396", "40400" }, null, HOY);

            Assert.IsTrue(m.Mezclable);
            Assert.AreEqual("3+1", m.Nombre);
        }

        [TestMethod]
        public void Mensaje_Retirada_SinProductos()
        {
            OfertaSyncMessage m = ReglaOfertaTienda.Mensaje("1", 792, Oferta(792, "44724", audiencia: 0), AccionOfertaTienda.Retirada,
                new[] { "44724" }, null, HOY);

            Assert.AreEqual("retirada", m.Estado);
            Assert.AreEqual(0, m.Productos.Count);
        }

        [TestMethod]
        public void Mensaje_Borrada_SoloLaClaveYElMomento()
        {
            DateTime ahora = new DateTime(2026, 12, 9, 12, 0, 0);

            OfertaSyncMessage m = ReglaOfertaTienda.Mensaje("1", 792, null, AccionOfertaTienda.Retirada, null, "prueba", ahora);

            Assert.AreEqual("retirada", m.Estado);
            Assert.AreEqual(792, m.Id);
            Assert.AreEqual("1", m.Empresa);
            Assert.AreEqual("NM", m.Tipo);
            Assert.AreEqual(ahora, m.FechaModificacion);
            Assert.AreEqual(0, m.Productos.Count);
        }

        /// <summary>El JSON tal cual lo serializa GooglePubSubEventPublisher (System.Text.Json, sin opciones): el ejemplo para la tienda.</summary>
        [TestMethod]
        public void Mensaje_ElJsonQueViajaPorElBus()
        {
            FilaOfertaTienda fila = Oferta(792, "44724", n: 6, m: 1, audiencia: 1, hasta: FIN_DE_ANNO);
            OfertaSyncMessage m = ReglaOfertaTienda.Mensaje("1", 792, fila, AccionOfertaTienda.Activa, new[] { "44724" }, "NUEVAVISION\\Manuel", HOY);

            string json = JsonSerializer.Serialize((object)m);
            Console.WriteLine(json); // el ejemplo para la tienda (vstest /logger:console;verbosity=detailed)

            StringAssert.Contains(json, "\"Tabla\":\"Ofertas\"");
            StringAssert.Contains(json, "\"Estado\":\"activa\"");
            StringAssert.Contains(json, "\"FechaHasta\":\"2026-12-31T00:00:00\"");
            StringAssert.Contains(json, "\"FechaDesde\":null");
            StringAssert.Contains(json, "\"Productos\":[\"44724\"]");
            StringAssert.Contains(json, "\"Nombre\":\"6\\u002B1\"", "System.Text.Json escapa el + por defecto: la tienda lo lee como 6+1");
        }

        // ------------------------------------------------------------------
        // Carga en bloque y trozos
        // ------------------------------------------------------------------

        [TestMethod]
        public void ParaMarcarEnBloque_VigentesNoDenegadasQueAcabanEseDia()
        {
            FilaOfertaTienda[] filas =
            {
                Oferta(1, "1", hasta: FIN_DE_ANNO, audiencia: 0),
                Oferta(2, familia: "CV", hasta: FIN_DE_ANNO, audiencia: 0),
                Oferta(3, "3", hasta: FIN_DE_ANNO, audiencia: 0, denegar: true),
                Oferta(4, "4", hasta: new DateTime(2026, 12, 30), audiencia: 0),
                Oferta(5, "5", desde: new DateTime(2026, 12, 20), hasta: FIN_DE_ANNO, audiencia: 0),
                Oferta(6, "6", audiencia: 0),
                Oferta(7, "7", hasta: FIN_DE_ANNO, audiencia: 1)
            };

            List<FilaOfertaTienda> elegidas = ReglaOfertaTienda.ParaMarcarEnBloque(filas, FIN_DE_ANNO, HOY);

            CollectionAssert.AreEqual(new[] { 1, 2, 7 }, elegidas.Select(f => f.NOrden).ToList(),
                "Ni denegadas, ni las que acaban otro día, ni las que aún no han empezado, ni las permanentes");
        }

        [TestMethod]
        public void Trocear_EnTrozosDelTamanoPedido()
        {
            List<List<int>> trozos = ReglaOfertaTienda.Trocear(Enumerable.Range(1, 5), 2);

            Assert.AreEqual(3, trozos.Count);
            CollectionAssert.AreEqual(new[] { 5 }, trozos[2]);
            Assert.AreEqual(2, ReglaOfertaTienda.Trocear(new[] { 1, 2 }, 0).Count, "Un tamaño no válido cuenta como trozos de 1");
        }

        // ------------------------------------------------------------------
        // El constructor de los mensajes
        // ------------------------------------------------------------------

        [TestMethod]
        public async Task VistaPrevia_ActivasRetiradasYLasQueNoSeMandan()
        {
            FuenteOfertasTiendaFalsa fuente = new FuenteOfertasTiendaFalsa();
            fuente.Ofertas.AddRange(new[]
            {
                Oferta(1, "44724", hasta: FIN_DE_ANNO),
                Oferta(2, "44725", hasta: HOY.AddDays(-1)),
                Oferta(3, "44726", audiencia: 0),
                Oferta(4, "40144")
            });
            fuente.ProductosEnBD.AddRange(new[] { Producto("44724"), Producto("44725"), Producto("44726"), Producto("40144", estado: -1) });

            VistaPreviaOfertasTiendaDTO vista = await new ConstructorOfertasTienda(fuente).VistaPrevia("1", HOY, "prueba");

            Assert.AreEqual(1, vista.Activas);
            Assert.AreEqual(2, vista.Retiradas, "La caducada y la del producto nulo (tienen audiencia)");
            Assert.AreEqual(ReglaOfertaTienda.MOTIVO_SIN_PRODUCTOS, vista.Mensajes.Single(m => m.Mensaje.Id == 4).Motivo);
            Assert.AreEqual(ReglaOfertaTienda.MOTIVO_NULO, vista.Mensajes.Single(m => m.Mensaje.Id == 4).ProductosFuera.Single().Motivo);
            Assert.AreEqual(3, vista.NoSeMandan.Single().Id, "Audiencia 0: no se sabe si alguna vez se publicó, no se manda");
            CollectionAssert.AreEquivalent(new[] { "44724", "40144" }, fuente.ReferenciasPedidas,
                "Solo se leen los productos de las que pueden ir activas");
        }

        [TestMethod]
        public async Task ParaPublicar_Borrada_RetiradaSoloSiTeniaAudiencia()
        {
            FuenteOfertasTiendaFalsa fuente = new FuenteOfertasTiendaFalsa();
            ConstructorOfertasTienda constructor = new ConstructorOfertasTienda(fuente);

            OfertaSyncMessage retirada = await constructor.ParaPublicar("1", 792, 1, HOY, "prueba");
            OfertaSyncMessage nada = await constructor.ParaPublicar("1", 792, 0, HOY, "prueba");

            Assert.AreEqual("retirada", retirada.Estado);
            Assert.IsNull(nada);
            Assert.AreEqual(0, fuente.LecturasProductos, "Sin oferta no se lee ningún producto");
        }

        [TestMethod]
        public async Task ParaPublicar_ConAudiencia_ActivaConSusProductos()
        {
            FuenteOfertasTiendaFalsa fuente = new FuenteOfertasTiendaFalsa();
            fuente.Ofertas.Add(Oferta(41, familia: "Lisap", n: 3, m: 1));
            fuente.ProductosEnBD.AddRange(new[] { Producto("40400"), Producto("40396"), Producto("40144", estado: -1) });

            OfertaSyncMessage m = await new ConstructorOfertasTienda(fuente).ParaPublicar("1", 41, 0, HOY, "prueba");

            Assert.AreEqual("activa", m.Estado);
            CollectionAssert.AreEqual(new[] { "40396", "40400" }, m.Productos, "Sin el nulo y ordenados");
            Assert.IsTrue(m.Mezclable);
        }

        [TestMethod]
        public async Task ParaPublicar_NuncaPublicadaConAudienciaCero_NoSeManda()
        {
            FuenteOfertasTiendaFalsa fuente = new FuenteOfertasTiendaFalsa();
            fuente.Ofertas.Add(Oferta(792, "44724", audiencia: 0));

            Assert.IsNull(await new ConstructorOfertasTienda(fuente).ParaPublicar("1", 792, 0, HOY, "prueba"));
        }

        // ------------------------------------------------------------------
        // Interruptor
        // ------------------------------------------------------------------

        [TestMethod]
        public void Interruptor_SoloUnoEnciende()
        {
            Assert.IsTrue(InterruptorPublicarOfertasTienda.Interpretar("1"));
            Assert.IsTrue(InterruptorPublicarOfertasTienda.Interpretar(" 1 "));
            Assert.IsFalse(InterruptorPublicarOfertasTienda.Interpretar(null), "Sin fila, apagado");
            Assert.IsFalse(InterruptorPublicarOfertasTienda.Interpretar("0"));
            Assert.IsFalse(InterruptorPublicarOfertasTienda.Interpretar("si"));
        }

        [TestMethod]
        public void SqlOfertas_SinLasColumnas_LasLeeComoCero()
        {
            string sql = FuenteOfertasTiendaSql.SqlOfertas(false, false);

            StringAssert.Contains(sql, "CAST(0 AS tinyint) AS Audiencia");
            StringAssert.Contains(sql, "CAST(0 AS bit) AS AcumulaPrecioEspecial");
            StringAssert.Contains(FuenteOfertasTiendaSql.SqlOfertas(true, true), "Audiencia AS Audiencia");
            StringAssert.Contains(sql, "Cliente IS NULL", "Las de un cliente concreto no viajan");
        }
    }
}
