using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Infraestructure.CorreosPostCompra;
using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Linq;

namespace NestoAPI.Tests.Infrastructure.CorreosPostCompra
{
    [TestClass]
    public class ServicioRecomendacionesPostCompraTests
    {
        #region FiltrarClientesValidos

        [TestMethod]
        public void FiltrarClientesValidos_ClienteConEmailYEstadoActivo_LoIncluye()
        {
            var clientes = new List<DatosClienteCorreo>
            {
                CrearCliente("00001", "Cliente Activo", "cliente@test.com", estado: 0, codPostal: "28001")
            };

            var resultado = ServicioRecomendacionesPostCompra.FiltrarClientesValidos(clientes);

            Assert.AreEqual(1, resultado.Count);
        }

        [TestMethod]
        public void FiltrarClientesValidos_ClienteEstado8_LoExcluye()
        {
            var clientes = new List<DatosClienteCorreo>
            {
                CrearCliente("00001", "Cliente Baja", "cliente@test.com", estado: 8, codPostal: "28001")
            };

            var resultado = ServicioRecomendacionesPostCompra.FiltrarClientesValidos(clientes);

            Assert.AreEqual(0, resultado.Count);
        }

        [TestMethod]
        public void FiltrarClientesValidos_ClienteSinEmail_LoExcluye()
        {
            var clientes = new List<DatosClienteCorreo>
            {
                CrearCliente("00001", "Sin Email", null, estado: 0, codPostal: "28001")
            };

            var resultado = ServicioRecomendacionesPostCompra.FiltrarClientesValidos(clientes);

            Assert.AreEqual(0, resultado.Count);
        }

        [TestMethod]
        public void FiltrarClientesValidos_ClienteEmailVacio_LoExcluye()
        {
            var clientes = new List<DatosClienteCorreo>
            {
                CrearCliente("00001", "Email Vacío", "  ", estado: 0, codPostal: "28001")
            };

            var resultado = ServicioRecomendacionesPostCompra.FiltrarClientesValidos(clientes);

            Assert.AreEqual(0, resultado.Count);
        }

        [TestMethod]
        public void FiltrarClientesValidos_CualquierCP_LoIncluye()
        {
            // El filtro geográfico ya no se aplica aquí, sino por cliente según productos
            var clientes = new List<DatosClienteCorreo>
            {
                CrearCliente("00001", "Barcelona", "c@test.com", estado: 0, codPostal: "08001"),
                CrearCliente("00002", "Madrid", "m@test.com", estado: 0, codPostal: "28001"),
                CrearCliente("00003", "Sevilla", "s@test.com", estado: 0, codPostal: "41001")
            };

            var resultado = ServicioRecomendacionesPostCompra.FiltrarClientesValidos(clientes);

            Assert.AreEqual(3, resultado.Count);
        }

        #endregion

        #region SeleccionarTopProductos

        [TestMethod]
        public void SeleccionarTopProductos_DevuelveMaximo3Productos()
        {
            var lineas = new List<LineaAlbaranConVideo>
            {
                CrearLineaConVideo("PROD1", 100m),
                CrearLineaConVideo("PROD2", 90m),
                CrearLineaConVideo("PROD3", 80m),
                CrearLineaConVideo("PROD4", 70m)
            };

            var resultado = ServicioRecomendacionesPostCompra.SeleccionarTopProductos(lineas);

            Assert.AreEqual(3, resultado.Count);
        }

        [TestMethod]
        public void SeleccionarTopProductos_OrdenaPorBaseImponibleDescendente()
        {
            var lineas = new List<LineaAlbaranConVideo>
            {
                CrearLineaConVideo("PROD_BARATO", 10m),
                CrearLineaConVideo("PROD_CARO", 100m),
                CrearLineaConVideo("PROD_MEDIO", 50m)
            };

            var resultado = ServicioRecomendacionesPostCompra.SeleccionarTopProductos(lineas);

            Assert.AreEqual("PROD_CARO", resultado[0].ProductoId);
            Assert.AreEqual("PROD_MEDIO", resultado[1].ProductoId);
            Assert.AreEqual("PROD_BARATO", resultado[2].ProductoId);
        }

        [TestMethod]
        public void SeleccionarTopProductos_AgrupaLineasDelMismoProducto()
        {
            var lineas = new List<LineaAlbaranConVideo>
            {
                CrearLineaConVideo("PROD1", 50m),
                CrearLineaConVideo("PROD1", 30m),
                CrearLineaConVideo("PROD2", 70m)
            };

            var resultado = ServicioRecomendacionesPostCompra.SeleccionarTopProductos(lineas);

            Assert.AreEqual(2, resultado.Count);
            Assert.AreEqual("PROD1", resultado[0].ProductoId);
            Assert.AreEqual(80m, resultado[0].BaseImponibleTotal);
        }

        [TestMethod]
        public void SeleccionarTopProductos_SinLineas_DevuelveListaVacia()
        {
            var lineas = new List<LineaAlbaranConVideo>();

            var resultado = ServicioRecomendacionesPostCompra.SeleccionarTopProductos(lineas);

            Assert.AreEqual(0, resultado.Count);
        }

        #endregion

        #region SeleccionarVideoMasReciente

        [TestMethod]
        public void SeleccionarVideoMasReciente_DevuelveElMasRecientePorFechaPublicacion()
        {
            var videos = new List<DatosVideoProducto>
            {
                new DatosVideoProducto { VideoYoutubeId = "viejo", VideoTitulo = "Video Viejo", FechaPublicacion = new DateTime(2025, 1, 1), EnlaceVideo = "link1" },
                new DatosVideoProducto { VideoYoutubeId = "nuevo", VideoTitulo = "Video Nuevo", FechaPublicacion = new DateTime(2026, 3, 1), EnlaceVideo = "link2" },
                new DatosVideoProducto { VideoYoutubeId = "medio", VideoTitulo = "Video Medio", FechaPublicacion = new DateTime(2025, 6, 1), EnlaceVideo = "link3" }
            };

            var resultado = ServicioRecomendacionesPostCompra.SeleccionarVideoMasReciente(videos);

            Assert.AreEqual("nuevo", resultado.VideoYoutubeId);
            Assert.AreEqual("link2", resultado.EnlaceVideo);
        }

        [TestMethod]
        public void SeleccionarVideoMasReciente_SinVideos_DevuelveNull()
        {
            var videos = new List<DatosVideoProducto>();

            var resultado = ServicioRecomendacionesPostCompra.SeleccionarVideoMasReciente(videos);

            Assert.IsNull(resultado);
        }

        [TestMethod]
        public void SeleccionarVideoMasReciente_VideoSinFecha_LoConsideraUltimo()
        {
            var videos = new List<DatosVideoProducto>
            {
                new DatosVideoProducto { VideoYoutubeId = "sinFecha", VideoTitulo = "Sin Fecha", FechaPublicacion = null, EnlaceVideo = "link1" },
                new DatosVideoProducto { VideoYoutubeId = "conFecha", VideoTitulo = "Con Fecha", FechaPublicacion = new DateTime(2025, 1, 1), EnlaceVideo = "link2" }
            };

            var resultado = ServicioRecomendacionesPostCompra.SeleccionarVideoMasReciente(videos);

            Assert.AreEqual("conFecha", resultado.VideoYoutubeId);
        }

        #endregion

        #region SeleccionarProductosRecomendados

        [TestMethod]
        public void SeleccionarProductosRecomendados_ExcluyeProductosYaComprados()
        {
            var productosEnVideos = new List<DatosProductoEnVideo>
            {
                new DatosProductoEnVideo { ProductoId = "COMPRADO1", NombreProducto = "Ya Comprado", VideoYoutubeId = "v1", VideoTitulo = "V1", EnlaceVideo = "link1" },
                new DatosProductoEnVideo { ProductoId = "NUEVO1", NombreProducto = "Producto Nuevo", VideoYoutubeId = "v1", VideoTitulo = "V1", EnlaceVideo = "link2" }
            };
            var productosCompradosHistorico = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "COMPRADO1" };
            var productosPrincipales = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            var resultado = ServicioRecomendacionesPostCompra.SeleccionarProductosRecomendados(
                productosEnVideos, productosCompradosHistorico, productosPrincipales,
                new HashSet<string>(StringComparer.OrdinalIgnoreCase));

            Assert.AreEqual(1, resultado.Count);
            Assert.AreEqual("NUEVO1", resultado[0].ProductoId);
        }

        [TestMethod]
        public void SeleccionarProductosRecomendados_ExcluyeProductosPrincipales()
        {
            var productosEnVideos = new List<DatosProductoEnVideo>
            {
                new DatosProductoEnVideo { ProductoId = "PRINCIPAL1", NombreProducto = "Principal", VideoYoutubeId = "v1", VideoTitulo = "V1", EnlaceVideo = "link1" },
                new DatosProductoEnVideo { ProductoId = "OTRO1", NombreProducto = "Otro", VideoYoutubeId = "v1", VideoTitulo = "V1", EnlaceVideo = "link2" }
            };
            var productosCompradosHistorico = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var productosPrincipales = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "PRINCIPAL1" };

            var resultado = ServicioRecomendacionesPostCompra.SeleccionarProductosRecomendados(
                productosEnVideos, productosCompradosHistorico, productosPrincipales,
                new HashSet<string>(StringComparer.OrdinalIgnoreCase));

            Assert.AreEqual(1, resultado.Count);
            Assert.AreEqual("OTRO1", resultado[0].ProductoId);
        }

        [TestMethod]
        public void SeleccionarProductosRecomendados_DevuelveMaximo4()
        {
            var productosEnVideos = new List<DatosProductoEnVideo>();
            for (int i = 1; i <= 6; i++)
            {
                productosEnVideos.Add(new DatosProductoEnVideo
                {
                    ProductoId = $"PROD{i}",
                    NombreProducto = $"Producto {i}",
                    VideoYoutubeId = "v1",
                    VideoTitulo = "V1",
                    EnlaceVideo = $"link{i}"
                });
            }
            var productosCompradosHistorico = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var productosPrincipales = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            var resultado = ServicioRecomendacionesPostCompra.SeleccionarProductosRecomendados(
                productosEnVideos, productosCompradosHistorico, productosPrincipales,
                new HashSet<string>(StringComparer.OrdinalIgnoreCase));

            Assert.AreEqual(4, resultado.Count);
        }

        [TestMethod]
        public void SeleccionarProductosRecomendados_NoDuplicaProductosDeVariosVideos()
        {
            var productosEnVideos = new List<DatosProductoEnVideo>
            {
                new DatosProductoEnVideo { ProductoId = "PROD1", NombreProducto = "Producto 1", VideoYoutubeId = "v1", VideoTitulo = "V1", EnlaceVideo = "link1" },
                new DatosProductoEnVideo { ProductoId = "PROD1", NombreProducto = "Producto 1", VideoYoutubeId = "v2", VideoTitulo = "V2", EnlaceVideo = "link2" },
                new DatosProductoEnVideo { ProductoId = "PROD2", NombreProducto = "Producto 2", VideoYoutubeId = "v1", VideoTitulo = "V1", EnlaceVideo = "link3" }
            };
            var productosCompradosHistorico = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var productosPrincipales = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            var resultado = ServicioRecomendacionesPostCompra.SeleccionarProductosRecomendados(
                productosEnVideos, productosCompradosHistorico, productosPrincipales,
                new HashSet<string>(StringComparer.OrdinalIgnoreCase));

            Assert.AreEqual(2, resultado.Count);
        }

        [TestMethod]
        public void SeleccionarProductosRecomendados_ProductoIdNullOVacio_LoExcluye()
        {
            var productosEnVideos = new List<DatosProductoEnVideo>
            {
                new DatosProductoEnVideo { ProductoId = null, NombreProducto = "Sin ID", VideoYoutubeId = "v1", VideoTitulo = "V1", EnlaceVideo = "link1" },
                new DatosProductoEnVideo { ProductoId = "  ", NombreProducto = "ID Vacío", VideoYoutubeId = "v1", VideoTitulo = "V1", EnlaceVideo = "link2" },
                new DatosProductoEnVideo { ProductoId = "VALIDO", NombreProducto = "Válido", VideoYoutubeId = "v1", VideoTitulo = "V1", EnlaceVideo = "link3" }
            };
            var productosCompradosHistorico = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var productosPrincipales = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            var resultado = ServicioRecomendacionesPostCompra.SeleccionarProductosRecomendados(
                productosEnVideos, productosCompradosHistorico, productosPrincipales,
                new HashSet<string>(StringComparer.OrdinalIgnoreCase));

            Assert.AreEqual(1, resultado.Count);
            Assert.AreEqual("VALIDO", resultado[0].ProductoId);
        }

        #endregion

        #region RequiereFiltroGeografico y EstaEnZonaExclusivaMadrid

        [TestMethod]
        public void RequiereFiltroGeografico_ProductoConMAD_SiRequiere()
        {
            var productos = new List<DatosProductoEnVideo>
            {
                new DatosProductoEnVideo { ProductoId = "P1", TipoExclusiva = "PRP" },
                new DatosProductoEnVideo { ProductoId = "P2", TipoExclusiva = "MAD" }
            };

            Assert.IsTrue(ServicioRecomendacionesPostCompra.RequiereFiltroGeografico(productos));
        }

        [TestMethod]
        public void RequiereFiltroGeografico_SinProductosMAD_NoRequiere()
        {
            var productos = new List<DatosProductoEnVideo>
            {
                new DatosProductoEnVideo { ProductoId = "P1", TipoExclusiva = "PRP" },
                new DatosProductoEnVideo { ProductoId = "P2", TipoExclusiva = "NAC" }
            };

            Assert.IsFalse(ServicioRecomendacionesPostCompra.RequiereFiltroGeografico(productos));
        }

        [TestMethod]
        public void RequiereFiltroGeografico_ListaVacia_NoRequiere()
        {
            Assert.IsFalse(ServicioRecomendacionesPostCompra.RequiereFiltroGeografico(
                new List<DatosProductoEnVideo>()));
        }

        [TestMethod]
        public void EstaEnZonaExclusivaMadrid_Madrid28_SiEsta()
        {
            Assert.IsTrue(ServicioRecomendacionesPostCompra.EstaEnZonaExclusivaMadrid("28001"));
        }

        [TestMethod]
        public void EstaEnZonaExclusivaMadrid_Toledo45_SiEsta()
        {
            Assert.IsTrue(ServicioRecomendacionesPostCompra.EstaEnZonaExclusivaMadrid("45100"));
        }

        [TestMethod]
        public void EstaEnZonaExclusivaMadrid_Guadalajara19_SiEsta()
        {
            Assert.IsTrue(ServicioRecomendacionesPostCompra.EstaEnZonaExclusivaMadrid("19001"));
        }

        [TestMethod]
        public void EstaEnZonaExclusivaMadrid_Barcelona08_NoEsta()
        {
            Assert.IsFalse(ServicioRecomendacionesPostCompra.EstaEnZonaExclusivaMadrid("08001"));
        }

        [TestMethod]
        public void EstaEnZonaExclusivaMadrid_ConEspacios_SiEsta()
        {
            Assert.IsTrue(ServicioRecomendacionesPostCompra.EstaEnZonaExclusivaMadrid("  28001  "));
        }

        [TestMethod]
        public void EstaEnZonaExclusivaMadrid_Null_NoEsta()
        {
            Assert.IsFalse(ServicioRecomendacionesPostCompra.EstaEnZonaExclusivaMadrid(null));
        }

        #endregion

        #region AsignarTipoExclusiva

        [TestMethod]
        public void AsignarTipoExclusiva_UsaDatosEmpresa1_NoEmpresa3()
        {
            // Arrange: Dos empresas con la misma familia pero TipoExclusiva diferente.
            // Empresa "1" tiene ANUBIS con TipoExclusiva = "MAD"
            // Empresa "3" tiene ANUBIS con TipoExclusiva = "NAC"
            // El mapa debe construirse SOLO con datos de empresa "1".

            // Simulamos productos de venta de empresa "3" (familia ANUBIS)
            var productos = new List<DatosProductoEnVideo>
            {
                new DatosProductoEnVideo
                {
                    ProductoId = "PROD1", NombreProducto = "Crema Anubis",
                    Familia = "ANUBIS", VideoYoutubeId = "v1", VideoTitulo = "V1", EnlaceVideo = "link1"
                },
                new DatosProductoEnVideo
                {
                    ProductoId = "PROD2", NombreProducto = "Sérum Eva",
                    Familia = "EVA", VideoYoutubeId = "v1", VideoTitulo = "V1", EnlaceVideo = "link2"
                }
            };

            // Mapa de empresa "1": ANUBIS=MAD, EVA=PRP
            var mapaEmpresa1 = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                { "ANUBIS", "MAD" },
                { "EVA", "PRP" }
            };

            // Mapa hipotético de empresa "3": ANUBIS=NAC, EVA=NAC (datos incorrectos/desactualizados)
            var mapaEmpresa3 = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                { "ANUBIS", "NAC" },
                { "EVA", "NAC" }
            };

            // Act: Asignar usando mapa de empresa "1" (correcto)
            ServicioRecomendacionesPostCompra.AsignarTipoExclusiva(productos, mapaEmpresa1);

            // Assert: TipoExclusiva debe ser el de empresa "1", no el de empresa "3"
            Assert.AreEqual("MAD", productos[0].TipoExclusiva); // ANUBIS = MAD en empresa "1"
            Assert.AreEqual("PRP", productos[1].TipoExclusiva); // EVA = PRP en empresa "1"

            // Verificación adicional: si hubiéramos usado empresa "3", sería incorrecto
            Assert.AreNotEqual("NAC", productos[0].TipoExclusiva); // No es NAC (empresa "3")
        }

        [TestMethod]
        public void AsignarTipoExclusiva_VentaEmpresa3_FamiliaEmpresa1_FiltraCorrectamente()
        {
            // Arrange: Escenario completo end-to-end
            // Cliente compra productos de empresa "3", familias ANUBIS y MAX2
            // Empresa "1" tiene: ANUBIS=MAD, MAX2=NAC, MAYSTAR=MAD, EVA=PRP
            // Producto recomendado de MAYSTAR (MAD, familia distinta) NO debe pasar el filtro

            var productosEnVideos = new List<DatosProductoEnVideo>
            {
                // Producto de ANUBIS (misma familia que comprado)
                new DatosProductoEnVideo { ProductoId = "P1", NombreProducto = "Otro Anubis", Familia = "ANUBIS",
                    VideoYoutubeId = "v1", VideoTitulo = "V1", EnlaceVideo = "link1" },
                // Producto de EVA (PRP → permitido)
                new DatosProductoEnVideo { ProductoId = "P2", NombreProducto = "Eva Sérum", Familia = "EVA",
                    VideoYoutubeId = "v1", VideoTitulo = "V1", EnlaceVideo = "link2" },
                // Producto de MAYSTAR (MAD, familia distinta → NO permitido)
                new DatosProductoEnVideo { ProductoId = "P3", NombreProducto = "Maystar Gel", Familia = "MAYSTAR",
                    VideoYoutubeId = "v1", VideoTitulo = "V1", EnlaceVideo = "link3" },
                // Producto de MAX2 (NAC → permitido)
                new DatosProductoEnVideo { ProductoId = "P4", NombreProducto = "Max2 Color", Familia = "MAX2",
                    VideoYoutubeId = "v1", VideoTitulo = "V1", EnlaceVideo = "link4" }
            };

            // Mapa de TipoExclusiva de empresa "1"
            var mapaEmpresa1 = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                { "ANUBIS", "MAD" },
                { "EVA", "PRP" },
                { "MAYSTAR", "MAD" },
                { "MAX2", "NAC" }
            };

            // Act: Asignar TipoExclusiva desde empresa "1"
            ServicioRecomendacionesPostCompra.AsignarTipoExclusiva(productosEnVideos, mapaEmpresa1);

            // Familias compradas (cliente compró ANUBIS en empresa "3")
            var familiasCompradas = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "ANUBIS" };
            var comprados = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var principales = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            var resultado = ServicioRecomendacionesPostCompra.SeleccionarProductosRecomendados(
                productosEnVideos, comprados, principales, familiasCompradas);

            // Assert: P1 (ANUBIS=misma familia), P2 (EVA=PRP), P4 (MAX2=NAC) pasan
            //         P3 (MAYSTAR=MAD, familia distinta) NO pasa
            Assert.AreEqual(3, resultado.Count);
            Assert.IsTrue(resultado.Any(r => r.ProductoId == "P1"));
            Assert.IsTrue(resultado.Any(r => r.ProductoId == "P2"));
            Assert.IsTrue(resultado.Any(r => r.ProductoId == "P4"));
            Assert.IsFalse(resultado.Any(r => r.ProductoId == "P3"));
        }

        [TestMethod]
        public void AsignarTipoExclusiva_ProductosSinFamilia_NoFalla()
        {
            var productos = new List<DatosProductoEnVideo>
            {
                new DatosProductoEnVideo { ProductoId = "P1", Familia = null },
                new DatosProductoEnVideo { ProductoId = "P2", Familia = "  " }
            };

            var mapa = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                { "ANUBIS", "MAD" }
            };

            ServicioRecomendacionesPostCompra.AsignarTipoExclusiva(productos, mapa);

            Assert.IsNull(productos[0].TipoExclusiva);
            Assert.IsNull(productos[1].TipoExclusiva);
        }

        #endregion

        #region EsProductoRecomendable

        [TestMethod]
        public void EsProductoRecomendable_MismaFamiliaQueComprado_SiEsRecomendable()
        {
            var producto = new DatosProductoEnVideo { Familia = "ANUBIS", TipoExclusiva = "MAD" };
            var familiasCompradas = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "ANUBIS" };

            Assert.IsTrue(ServicioRecomendacionesPostCompra.EsProductoRecomendable(producto, familiasCompradas));
        }

        [TestMethod]
        public void EsProductoRecomendable_FamiliaPRP_SiEsRecomendable()
        {
            var producto = new DatosProductoEnVideo { Familia = "EVA_VISNU", TipoExclusiva = "PRP" };
            var familiasCompradas = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "ANUBIS" };

            Assert.IsTrue(ServicioRecomendacionesPostCompra.EsProductoRecomendable(producto, familiasCompradas));
        }

        [TestMethod]
        public void EsProductoRecomendable_FamiliaNAC_SiEsRecomendable()
        {
            var producto = new DatosProductoEnVideo { Familia = "MAX2", TipoExclusiva = "NAC" };
            var familiasCompradas = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "ANUBIS" };

            Assert.IsTrue(ServicioRecomendacionesPostCompra.EsProductoRecomendable(producto, familiasCompradas));
        }

        [TestMethod]
        public void EsProductoRecomendable_FamiliaMADDistinta_NoEsRecomendable()
        {
            var producto = new DatosProductoEnVideo { Familia = "MAYSTAR", TipoExclusiva = "MAD" };
            var familiasCompradas = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "ANUBIS" };

            Assert.IsFalse(ServicioRecomendacionesPostCompra.EsProductoRecomendable(producto, familiasCompradas));
        }

        [TestMethod]
        public void EsProductoRecomendable_FamiliaNIG_NoEsRecomendable()
        {
            var producto = new DatosProductoEnVideo { Familia = "FAMAFAHRE", TipoExclusiva = "NIG" };
            var familiasCompradas = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "ANUBIS" };

            Assert.IsFalse(ServicioRecomendacionesPostCompra.EsProductoRecomendable(producto, familiasCompradas));
        }

        [TestMethod]
        public void EsProductoRecomendable_SinFamiliasCompradas_SiEsRecomendable()
        {
            var producto = new DatosProductoEnVideo { Familia = "MAYSTAR", TipoExclusiva = "MAD" };
            var familiasCompradas = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            Assert.IsTrue(ServicioRecomendacionesPostCompra.EsProductoRecomendable(producto, familiasCompradas));
        }

        [TestMethod]
        public void EsProductoRecomendable_SinTipoExclusivaNiFamilia_NoEsRecomendable()
        {
            var producto = new DatosProductoEnVideo { Familia = null, TipoExclusiva = null };
            var familiasCompradas = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "ANUBIS" };

            Assert.IsFalse(ServicioRecomendacionesPostCompra.EsProductoRecomendable(producto, familiasCompradas));
        }

        [TestMethod]
        public void SeleccionarProductosRecomendados_ConFiltroExclusiva_SoloIncluyePermitidos()
        {
            var productosEnVideos = new List<DatosProductoEnVideo>
            {
                new DatosProductoEnVideo { ProductoId = "P1", NombreProducto = "Misma Familia", VideoYoutubeId = "v1", VideoTitulo = "V1", EnlaceVideo = "link1", Familia = "ANUBIS", TipoExclusiva = "MAD" },
                new DatosProductoEnVideo { ProductoId = "P2", NombreProducto = "Propia", VideoYoutubeId = "v1", VideoTitulo = "V1", EnlaceVideo = "link2", Familia = "EVA", TipoExclusiva = "PRP" },
                new DatosProductoEnVideo { ProductoId = "P3", NombreProducto = "Nacional", VideoYoutubeId = "v1", VideoTitulo = "V1", EnlaceVideo = "link3", Familia = "MAX2", TipoExclusiva = "NAC" },
                new DatosProductoEnVideo { ProductoId = "P4", NombreProducto = "Exclusiva MAD", VideoYoutubeId = "v1", VideoTitulo = "V1", EnlaceVideo = "link4", Familia = "MAYSTAR", TipoExclusiva = "MAD" },
                new DatosProductoEnVideo { ProductoId = "P5", NombreProducto = "Exclusiva NIG", VideoYoutubeId = "v1", VideoTitulo = "V1", EnlaceVideo = "link5", Familia = "FAMA", TipoExclusiva = "NIG" }
            };
            var comprados = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var principales = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var familiasCompradas = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "ANUBIS" };

            var resultado = ServicioRecomendacionesPostCompra.SeleccionarProductosRecomendados(
                productosEnVideos, comprados, principales, familiasCompradas);

            Assert.AreEqual(3, resultado.Count);
            Assert.IsTrue(resultado.Any(r => r.ProductoId == "P1")); // Misma familia
            Assert.IsTrue(resultado.Any(r => r.ProductoId == "P2")); // PRP
            Assert.IsTrue(resultado.Any(r => r.ProductoId == "P3")); // NAC
        }

        #endregion

        #region LimpiarParametrosUtm

        [TestMethod]
        public void LimpiarParametrosUtm_UrlConUtm_LosElimina()
        {
            var url = "https://tienda.com/producto.html?utm_source=nuevavision&utm_medium=email&utm_campaign=postcompra";

            var resultado = ServicioRecomendacionesPostCompra.LimpiarParametrosUtm(url);

            Assert.AreEqual("https://tienda.com/producto.html", resultado);
        }

        [TestMethod]
        public void LimpiarParametrosUtm_UrlConUtmYOtrosParametros_SoloEliminaUtm()
        {
            var url = "https://tienda.com/producto.html?id=123&utm_source=nuevavision&color=rojo&utm_medium=email";

            var resultado = ServicioRecomendacionesPostCompra.LimpiarParametrosUtm(url);

            Assert.AreEqual("https://tienda.com/producto.html?id=123&color=rojo", resultado);
        }

        [TestMethod]
        public void LimpiarParametrosUtm_UrlSinUtm_DevuelveIgual()
        {
            var url = "https://tienda.com/producto.html?id=123";

            var resultado = ServicioRecomendacionesPostCompra.LimpiarParametrosUtm(url);

            Assert.AreEqual("https://tienda.com/producto.html?id=123", resultado);
        }

        [TestMethod]
        public void LimpiarParametrosUtm_UrlSinQueryString_DevuelveIgual()
        {
            var url = "https://tienda.com/producto.html";

            var resultado = ServicioRecomendacionesPostCompra.LimpiarParametrosUtm(url);

            Assert.AreEqual("https://tienda.com/producto.html", resultado);
        }

        [TestMethod]
        public void LimpiarParametrosUtm_UrlNull_DevuelveNull()
        {
            var resultado = ServicioRecomendacionesPostCompra.LimpiarParametrosUtm(null);

            Assert.IsNull(resultado);
        }

        [TestMethod]
        public void LimpiarParametrosUtm_UrlVacia_DevuelveVacia()
        {
            var resultado = ServicioRecomendacionesPostCompra.LimpiarParametrosUtm("");

            Assert.AreEqual("", resultado);
        }

        #endregion

        #region GenerarUrlBusquedaTienda

        [TestMethod]
        public void GenerarUrlBusquedaTienda_NombreProducto_DevuelveUrlBusqueda()
        {
            var resultado = ServicioRecomendacionesPostCompra.GenerarUrlBusquedaTienda("Crema Hidratante Anubis");

            Assert.IsTrue(resultado.StartsWith("https://www.productosdeesteticaypeluqueriaprofesional.com/buscar?controller=search&s="));
            Assert.IsTrue(resultado.Contains("Crema"));
        }

        [TestMethod]
        public void GenerarUrlBusquedaTienda_NombreNull_DevuelveNull()
        {
            var resultado = ServicioRecomendacionesPostCompra.GenerarUrlBusquedaTienda(null);

            Assert.IsNull(resultado);
        }

        [TestMethod]
        public void GenerarUrlBusquedaTienda_NombreVacio_DevuelveNull()
        {
            var resultado = ServicioRecomendacionesPostCompra.GenerarUrlBusquedaTienda("   ");

            Assert.IsNull(resultado);
        }

        [TestMethod]
        public void GenerarUrlBusquedaTienda_NombreConEspacios_LosCodea()
        {
            var resultado = ServicioRecomendacionesPostCompra.GenerarUrlBusquedaTienda("Crema Facial");

            Assert.IsTrue(resultado.Contains("Crema%20Facial"));
        }

        #endregion

        #region Helpers

        private DatosClienteCorreo CrearCliente(string clienteId, string nombre, string email, int estado, string codPostal)
        {
            return new DatosClienteCorreo
            {
                ClienteId = clienteId,
                Nombre = nombre,
                Email = email,
                Estado = estado,
                CodPostal = codPostal
            };
        }

        private LineaAlbaranConVideo CrearLineaConVideo(string productoId, decimal baseImponible)
        {
            return new LineaAlbaranConVideo
            {
                ProductoId = productoId,
                NombreProducto = $"Producto {productoId}",
                BaseImponible = baseImponible
            };
        }

        #endregion

        #region Cursos y ficticios fuera (correo post-compra de un curso, 21/12/26)

        [TestMethod]
        public void ReglaProductoPostCompra_CursoYFicticioNoSonProductos()
        {
            Assert.IsFalse(ReglaProductoPostCompra.EsProductoParaCorreo("CUR", true), "el 90054: grupo CUR y ficticio");
            Assert.IsFalse(ReglaProductoPostCompra.EsProductoParaCorreo("CUR ", false), "un curso aunque no sea ficticio");
            Assert.IsFalse(ReglaProductoPostCompra.EsProductoParaCorreo("COS", true), "cualquier ficticio");
            Assert.IsFalse(ReglaProductoPostCompra.EsProductoParaCorreo(null, null, "CUR"), "el grupo de la línea basta");
            Assert.IsTrue(ReglaProductoPostCompra.EsProductoParaCorreo("COS", false, "COS"));
            Assert.IsTrue(ReglaProductoPostCompra.EsProductoParaCorreo(null, null), "sin datos de la ficha, como antes");
        }

        [TestMethod]
        public void SeleccionarTopProductos_PedidoSoloDeCursos_NoDaCorreo()
        {
            var lineas = new List<LineaAlbaranConVideo>
            {
                new LineaAlbaranConVideo { ProductoId = "90054", NombreProducto = "11/01/27. CURSO DE ESPECIALIZACIÓN EN PLASMA", BaseImponible = 300m,
                    GrupoLinea = "CUR", GrupoProducto = "CUR", Ficticio = true }
            };

            var resultado = ServicioRecomendacionesPostCompra.SeleccionarTopProductos(lineas);

            Assert.AreEqual(0, resultado.Count);
        }

        [TestMethod]
        public void SeleccionarTopProductos_PedidoMixto_SoloSalenLosProductos()
        {
            var lineas = new List<LineaAlbaranConVideo>
            {
                new LineaAlbaranConVideo { ProductoId = "90054", NombreProducto = "CURSO", BaseImponible = 300m, GrupoLinea = "CUR", GrupoProducto = "CUR", Ficticio = true },
                new LineaAlbaranConVideo { ProductoId = "FICT1", NombreProducto = "Servicio", BaseImponible = 200m, GrupoProducto = "COS", Ficticio = true },
                new LineaAlbaranConVideo { ProductoId = "P1", NombreProducto = "Gel", BaseImponible = 40m, GrupoLinea = "COS", GrupoProducto = "COS", Ficticio = false }
            };

            var resultado = ServicioRecomendacionesPostCompra.SeleccionarTopProductos(lineas);

            Assert.AreEqual(1, resultado.Count);
            Assert.AreEqual("P1", resultado[0].ProductoId);
        }

        [TestMethod]
        public void SeleccionarProductosRecomendados_UnCursoOUnFicticioNoSeRecomienda()
        {
            var productosEnVideos = new List<DatosProductoEnVideo>
            {
                new DatosProductoEnVideo { ProductoId = "90054", NombreProducto = "CURSO", VideoYoutubeId = "v1", EnlaceVideo = "l1", Grupo = "CUR", Ficticio = true },
                new DatosProductoEnVideo { ProductoId = "CUR2", NombreProducto = "Otro curso", VideoYoutubeId = "v1", EnlaceVideo = "l2", Grupo = "CUR", Ficticio = false },
                new DatosProductoEnVideo { ProductoId = "FICT1", NombreProducto = "Ficticio", VideoYoutubeId = "v1", EnlaceVideo = "l3", Grupo = "COS", Ficticio = true },
                new DatosProductoEnVideo { ProductoId = "P2", NombreProducto = "Aceite", VideoYoutubeId = "v1", EnlaceVideo = "l4", Grupo = "COS", Ficticio = false }
            };

            var resultado = ServicioRecomendacionesPostCompra.SeleccionarProductosRecomendados(
                productosEnVideos, new HashSet<string>(StringComparer.OrdinalIgnoreCase), new HashSet<string>(StringComparer.OrdinalIgnoreCase),
                new HashSet<string>(StringComparer.OrdinalIgnoreCase));

            CollectionAssert.AreEqual(new[] { "P2" }, resultado.Select(r => r.ProductoId).ToArray());
        }

        #endregion
    }
}
