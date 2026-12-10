using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Controllers;
using NestoAPI.Infraestructure.AlmacenBlob;
using NestoAPI.Infraestructure.PedidosCompra;
using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Http;
using System.Web.Http.Results;

namespace NestoAPI.Tests.Infrastructure.PedidosCompra
{
    /// <summary>
    /// Documentos de proveedor en el blob, corte 1 (Carlos 10/12/26): la regla de los ámbitos con todas sus combinaciones, el estado de la
    /// tabla antes y después de cada script, la ruta por contenido, el núcleo que sube antes de grabar, el servicio (listar sin revelar lo
    /// ajeno, descargar, subir, quitar con borrado lógico, buscar por la clave de anclaje, migrar comprobando byte a byte), el controlador y
    /// el núcleo de blob con un HttpClient de mentira. Ningún dato real de proveedores.
    /// </summary>
    [TestClass]
    public class DocumentosProveedorTests
    {
        private const string ADM = Constantes.GruposSeguridad.ADMINISTRACION;
        private const string COM = Constantes.GruposSeguridad.COMPRAS;
        private const string DIR = Constantes.GruposSeguridad.DIRECCION;
        private const string INF = Constantes.GruposSeguridad.INFORMATICA;
        private const string ALM = Constantes.GruposSeguridad.ALMACEN;
        private const string VEN = Constantes.GruposSeguridad.VENDEDORES;
        private const string TIE = Constantes.GruposSeguridad.TIENDAS;

        private static UsuarioDocumentos U(string login, params string[] grupos) =>
            new UsuarioDocumentos("NUEVAVISION\\" + login, grupos.Select(g => "NUEVAVISION\\" + g));

        private static ParametrosAmbitosDocumentos P(params (string Ambito, string Valor)[] filas) =>
            ParametrosAmbitosDocumentos.Desde(filas.ToDictionary(f => AmbitosDocumento.PREFIJO_PARAMETRO + f.Ambito, f => f.Valor));

        // ================================================================== la regla de los ámbitos

        [TestMethod]
        public void Regla_AdministracionDireccionEInformatica_VenTodosLosAmbitos_InclusoUnoSinFila()
        {
            var p = new ParametrosAmbitosDocumentos();
            foreach (string grupo in new[] { ADM, DIR, INF })
            {
                UsuarioDocumentos u = U("prueba", grupo);
                foreach (string ambito in new[] { AmbitosDocumento.COMPRAS, AmbitosDocumento.ADMINISTRACION, AmbitosDocumento.PROFESORES, "Acreedores" })
                {
                    Assert.IsTrue(ReglaAmbitoDocumento.PuedeVer(u, ambito, p), grupo + " ve " + ambito);
                }
                CollectionAssert.AreEqual(new[] { "Compras", "Administracion", "Profesores" }, ReglaAmbitoDocumento.Visibles(u, p));
            }
        }

        [TestMethod]
        public void Regla_Compras_SoloCompras()
        {
            UsuarioDocumentos u = U("prueba", COM);
            var p = new ParametrosAmbitosDocumentos();

            Assert.IsTrue(ReglaAmbitoDocumento.PuedeVer(u, "Compras", p));
            Assert.IsTrue(ReglaAmbitoDocumento.PuedeVer(u, " compras ", p));
            Assert.IsFalse(ReglaAmbitoDocumento.PuedeVer(u, "Administracion", p));
            Assert.IsFalse(ReglaAmbitoDocumento.PuedeVer(u, "Profesores", p));
            Assert.IsFalse(ReglaAmbitoDocumento.PuedeVer(u, "Acreedores", p));
            CollectionAssert.AreEqual(new[] { "Compras" }, ReglaAmbitoDocumento.Visibles(u, p));
        }

        [TestMethod]
        public void Regla_AlmacenVendedoresYTiendas_Ninguno()
        {
            var p = new ParametrosAmbitosDocumentos();
            foreach (string grupo in new[] { ALM, VEN, TIE })
            {
                Assert.AreEqual(0, ReglaAmbitoDocumento.Visibles(U("prueba", grupo), p).Count, grupo);
            }
            Assert.AreEqual(0, ReglaAmbitoDocumento.Visibles(U("prueba"), p).Count, "sin grupos");
            Assert.IsFalse(ReglaAmbitoDocumento.PuedeVer(null, "Compras", p));
        }

        [TestMethod]
        public void Regla_ProfesoresSinFila_SoloLosTresDeSiempre()
        {
            var p = new ParametrosAmbitosDocumentos();

            Assert.IsFalse(ReglaAmbitoDocumento.PuedeVer(U("profesora", TIE), "Profesores", p));
            Assert.IsFalse(ReglaAmbitoDocumento.PuedeVer(U("compradora", COM), "Profesores", p));
            Assert.IsTrue(ReglaAmbitoDocumento.PuedeVer(U("jefa", DIR), "Profesores", p));
        }

        [TestMethod]
        public void Regla_ElParametroDaElAmbitoAUnUsuarioPorSuLogin_ConOSinDominio()
        {
            ParametrosAmbitosDocumentos p = P(("Profesores", "DOMINIO\\UsuarioPrueba; otra"));

            Assert.IsTrue(ReglaAmbitoDocumento.PuedeVer(U("usuarioprueba", TIE), "Profesores", p));
            Assert.IsTrue(ReglaAmbitoDocumento.PuedeVer(U("OTRA"), "profesores", p));
            Assert.IsFalse(ReglaAmbitoDocumento.PuedeVer(U("tercera", TIE), "Profesores", p));
            CollectionAssert.AreEqual(new[] { "Profesores" }, ReglaAmbitoDocumento.Visibles(U("usuarioprueba", TIE), p));
        }

        [TestMethod]
        public void Regla_ElParametroDaElAmbitoAUnGrupo_SalvoAlmacenYVendedores()
        {
            ParametrosAmbitosDocumentos p = P(("Profesores", "Tiendas, Almacén, Vendedores"));

            Assert.IsTrue(ReglaAmbitoDocumento.PuedeVer(U("x", TIE), "Profesores", p));
            Assert.IsFalse(ReglaAmbitoDocumento.PuedeVer(U("x", ALM), "Profesores", p), "Almacén nunca por grupo");
            Assert.IsFalse(ReglaAmbitoDocumento.PuedeVer(U("x", VEN), "Profesores", p), "Vendedores nunca por grupo");
        }

        [TestMethod]
        public void Regla_UnUsuarioDeAlmacenNombradoPorSuLogin_SiLoVe()
        {
            ParametrosAmbitosDocumentos p = P(("Profesores", "mozo1"));

            Assert.IsTrue(ReglaAmbitoDocumento.PuedeVer(U("mozo1", ALM), "Profesores", p));
        }

        [TestMethod]
        public void Regla_UnAmbitoNuevoConFila_SeVeYSeOfrece()
        {
            ParametrosAmbitosDocumentos p = P(("Acreedores", "Facturación"));

            Assert.IsTrue(ReglaAmbitoDocumento.PuedeVer(U("x", Constantes.GruposSeguridad.FACTURACION), "Acreedores", p));
            CollectionAssert.AreEqual(new[] { "Compras", "Administracion", "Profesores", "Acreedores" }, p.Ambitos());
            CollectionAssert.AreEqual(new[] { "Acreedores" }, ReglaAmbitoDocumento.Visibles(U("x", Constantes.GruposSeguridad.FACTURACION), p));
        }

        [TestMethod]
        public void Regla_ElParametroDeComprasAnadeLectores_YComprasSigueViendolo()
        {
            ParametrosAmbitosDocumentos p = P(("Compras", "Facturación"));

            Assert.IsTrue(ReglaAmbitoDocumento.PuedeVer(U("x", Constantes.GruposSeguridad.FACTURACION), "Compras", p));
            Assert.IsTrue(ReglaAmbitoDocumento.PuedeVer(U("y", COM), "Compras", p));
        }

        [TestMethod]
        public void Regla_UnaFilaVacia_SoloLosDeSiempre()
        {
            ParametrosAmbitosDocumentos p = P(("Profesores", "  "));

            Assert.IsFalse(ReglaAmbitoDocumento.PuedeVer(U("x", TIE), "Profesores", p));
            Assert.IsTrue(ReglaAmbitoDocumento.PuedeVer(U("x", ADM), "Profesores", p));
        }

        [TestMethod]
        public void Regla_AmbitoPorDefecto()
        {
            var p = new ParametrosAmbitosDocumentos();

            Assert.AreEqual("Administracion", ReglaAmbitoDocumento.PorDefecto(U("x", ADM), p));
            Assert.AreEqual("Administracion", ReglaAmbitoDocumento.PorDefecto(U("x", ADM, COM), p));
            Assert.AreEqual("Compras", ReglaAmbitoDocumento.PorDefecto(U("x", COM), p));
            Assert.AreEqual("Compras", ReglaAmbitoDocumento.PorDefecto(U("x", DIR), p));
            Assert.AreEqual("Compras", ReglaAmbitoDocumento.PorDefecto(U("x", INF), p));
            Assert.AreEqual("Profesores", ReglaAmbitoDocumento.PorDefecto(U("pilarprueba", TIE), P(("Profesores", "pilarprueba"))));
            Assert.IsNull(ReglaAmbitoDocumento.PorDefecto(U("x", ALM), p));
            Assert.IsNull(ReglaAmbitoDocumento.PorDefecto(U("x", VEN), p));
        }

        [TestMethod]
        public void Regla_Quitar()
        {
            var p = new ParametrosAmbitosDocumentos();
            ParametrosAmbitosDocumentos conProfesores = P(("Profesores", "lectora"));

            Assert.IsTrue(ReglaAmbitoDocumento.PuedeQuitar(U("a", ADM), "Profesores", "otro", p));
            Assert.IsTrue(ReglaAmbitoDocumento.PuedeQuitar(U("d", DIR), "Compras", "otro", p));
            Assert.IsTrue(ReglaAmbitoDocumento.PuedeQuitar(U("i", INF), "Administracion", "otro", p));
            Assert.IsTrue(ReglaAmbitoDocumento.PuedeQuitar(U("compradora", COM), "Compras", "NUEVAVISION\\Compradora", p), "Compras, lo suyo");
            Assert.IsTrue(ReglaAmbitoDocumento.PuedeQuitar(U("compradora", COM), "Compras", "otra", p), "Compras, lo que subió otro (Carlos 10/12/26)");
            Assert.IsTrue(ReglaAmbitoDocumento.PuedeQuitar(U("compradora", COM), "compras", null, p), "Compras, lo que llegó por correo sin usuario");
            Assert.IsFalse(ReglaAmbitoDocumento.PuedeQuitar(U("compradora", COM), "Administracion", "compradora", p), "ni lo que no ve");
            ParametrosAmbitosDocumentos comprasVeProfesores = P(("Profesores", "compradora"));
            Assert.IsTrue(ReglaAmbitoDocumento.PuedeQuitar(U("compradora", COM), "Profesores", "compradora", comprasVeProfesores), "en otro ámbito que ve, lo suyo");
            Assert.IsFalse(ReglaAmbitoDocumento.PuedeQuitar(U("compradora", COM), "Profesores", "otra", comprasVeProfesores), "en otro ámbito, lo de otro no");
            Assert.IsFalse(ReglaAmbitoDocumento.PuedeQuitar(U("lectora", TIE), "Profesores", "lectora", conProfesores), "quien solo ve por parámetro, no quita");
            Assert.IsFalse(ReglaAmbitoDocumento.PuedeQuitar(U("v", VEN), "Compras", "v", p));
        }

        [TestMethod]
        public void Ambitos_Normalizar()
        {
            Assert.AreEqual("Administracion", AmbitosDocumento.Normalizar("administración"));
            Assert.AreEqual("Compras", AmbitosDocumento.Normalizar("  COMPRAS "));
            Assert.AreEqual("Acreedores", AmbitosDocumento.Normalizar("Acreedores"));
            Assert.AreEqual("Acreedores", AmbitosDocumento.Normalizar("acreedores", new[] { "Acreedores" }));
            Assert.IsNull(AmbitosDocumento.Normalizar(" "));
            Assert.IsNull(AmbitosDocumento.Normalizar(new string('x', 31)));
        }

        [TestMethod]
        public void Parametros_LeenSoloSuPrefijo_SinDominioYSinRepetir()
        {
            ParametrosAmbitosDocumentos p = ParametrosAmbitosDocumentos.Desde(new Dictionary<string, string>
            {
                ["Compras.Documentos.Ambito.Profesores"] = "DOM\\uno, uno;dos",
                ["Compras.FacturasMeta"] = "1",
                ["Compras.Documentos.Ambito."] = "nadie"
            });

            CollectionAssert.AreEqual(new[] { "uno", "dos" }, p.De("profesores"));
            Assert.AreEqual(1, p.Lectores.Count);
        }

        [TestMethod]
        public void Usuario_DesdeElToken_SinDominio()
        {
            var principal = new ClaimsPrincipal(new ClaimsIdentity(new[]
            {
                new Claim(ClaimTypes.Name, "NUEVAVISION\\Prueba"),
                new Claim(ClaimTypes.Role, "NUEVAVISION\\Compras")
            }, "Bearer"));

            UsuarioDocumentos u = UsuarioDocumentos.Desde(principal);

            Assert.AreEqual("Prueba", u.Login);
            Assert.IsTrue(u.EnGrupo("compras"));
        }

        // ================================================================== estado de la tabla y SQL según el script

        [TestMethod]
        public void Estado_AntesYDespuesDeCadaScript()
        {
            Assert.AreEqual(EstadoTablaDocumentos.SinTabla, EstadosTablaDocumentos.Desde(false, false, false));
            Assert.AreEqual(EstadoTablaDocumentos.Original, EstadosTablaDocumentos.Desde(true, false, true));
            Assert.AreEqual(EstadoTablaDocumentos.ConBlob, EstadosTablaDocumentos.Desde(true, true, true));
            Assert.AreEqual(EstadoTablaDocumentos.SinContenido, EstadosTablaDocumentos.Desde(true, true, false));
        }

        [TestMethod]
        public void Sql_AntesDelScriptA_ComoSiempre_TodoAdministracionYSinBorrado()
        {
            string listar = RepositorioAdjuntosPedidosCompraSql.SqlListar(EstadoTablaDocumentos.Original);
            string insertar = RepositorioAdjuntosPedidosCompraSql.SqlInsertar(EstadoTablaDocumentos.Original);

            StringAssert.Contains(listar, "'Administracion'");
            Assert.IsFalse(listar.Contains("Borrado"));
            Assert.IsFalse(listar.Contains(" RutaBlob,") && !listar.Contains("AS RutaBlob"));
            StringAssert.Contains(insertar, "@contenido");
            Assert.IsFalse(insertar.Contains("@ruta"));
            Assert.IsFalse(insertar.Contains("@ambito"));
            StringAssert.Contains(RepositorioAdjuntosPedidosCompraSql.SqlLeer(EstadoTablaDocumentos.Original), ", Contenido FROM");
        }

        [TestMethod]
        public void Sql_ConElScriptA_SinQuitadosConAmbitoYBlob_YElContenidoTodavia()
        {
            string listar = RepositorioAdjuntosPedidosCompraSql.SqlListar(EstadoTablaDocumentos.ConBlob);
            string insertar = RepositorioAdjuntosPedidosCompraSql.SqlInsertar(EstadoTablaDocumentos.ConBlob);

            StringAssert.Contains(listar, "Borrado = 0");
            StringAssert.Contains(listar, "ISNULL(Ambito");
            StringAssert.Contains(insertar, "@contenido");
            StringAssert.Contains(insertar, "@ruta");
            StringAssert.Contains(insertar, "@ambito");
            StringAssert.Contains(insertar, "[NºProveedor]");
            StringAssert.Contains(RepositorioAdjuntosPedidosCompraSql.SqlBuscarFactura(EstadoTablaDocumentos.ConBlob), "NumeroDocumentoProv = @factura");
        }

        [TestMethod]
        public void Sql_ConElScriptB_SinLaColumnaContenido()
        {
            string insertar = RepositorioAdjuntosPedidosCompraSql.SqlInsertar(EstadoTablaDocumentos.SinContenido);
            string leer = RepositorioAdjuntosPedidosCompraSql.SqlLeer(EstadoTablaDocumentos.SinContenido);

            Assert.IsFalse(insertar.Contains("@contenido"));
            Assert.IsFalse(insertar.Contains("Huella, Contenido"));
            StringAssert.Contains(RepositorioAdjuntosPedidosCompraSql.SqlInsertar(EstadoTablaDocumentos.ConBlob), "Huella, Contenido");
            StringAssert.Contains(insertar, "@ruta");
            StringAssert.Contains(leer, "CAST(NULL AS varbinary(max)) AS Contenido");
            StringAssert.Contains(leer, "Borrado = 0");
        }

        [TestMethod]
        public void Sql_ElBorradoEsUnUpdate_NuncaUnDelete()
        {
            StringAssert.StartsWith(RepositorioAdjuntosPedidosCompraSql.SQL_QUITAR, "UPDATE dbo.PedidosCompraAdjuntos");
            Assert.IsFalse(RepositorioAdjuntosPedidosCompraSql.SQL_QUITAR.Contains("DELETE"));
            Assert.IsNull(typeof(IRepositorioAdjuntosPedidosCompra).GetMethod("Borrar"));
        }

        [TestMethod]
        public void Sql_LaMigracionBloqueaYComprueba()
        {
            StringAssert.Contains(RepositorioAdjuntosPedidosCompraSql.SQL_SIGUE_PENDIENTE, "UPDLOCK, HOLDLOCK");
            StringAssert.Contains(RepositorioAdjuntosPedidosCompraSql.SQL_SIGUE_PENDIENTE, "Huella = @huella");
            StringAssert.Contains(RepositorioAdjuntosPedidosCompraSql.SQL_MIGRADO, "Contenido = NULL");
        }

        // ================================================================== ruta por contenido

        [TestMethod]
        public void Ruta_PorContenido_SinDatosDelProveedor()
        {
            string huella = HuellaAdjunto.Calcular(new byte[] { 1, 2, 3 });

            Assert.AreEqual("1/2026/" + huella + ".pdf", ReglaRutaDocumento.Ruta("1  ", new DateTime(2026, 12, 10), huella.ToUpperInvariant(), "application/pdf", "Factura proveedor.pdf"));
            Assert.AreEqual("jpg", ReglaRutaDocumento.Extension("image/jpeg", null));
            Assert.AreEqual("png", ReglaRutaDocumento.Extension(null, "captura.PNG"));
            Assert.AreEqual("bin", ReglaRutaDocumento.Extension(null, "sin extension"));
            Assert.AreEqual("bin", ReglaRutaDocumento.Extension("application/x-raro", "malo.p d f"));
        }

        // ================================================================== el núcleo que sube antes de grabar

        private static IAlmacenDocumentosProveedor Almacen(bool configurado = true, bool contenedor = true)
        {
            IAlmacenDocumentosProveedor a = A.Fake<IAlmacenDocumentosProveedor>();
            A.CallTo(() => a.Configurado).Returns(configurado);
            A.CallTo(() => a.Contenedor).Returns(AlmacenDocumentosProveedorAzure.CONTENEDOR);
            A.CallTo(() => a.ExisteContenedor()).Returns(contenedor);
            return a;
        }

        [TestMethod]
        public async Task Preparador_SinTabla_SinScriptA_SinBlob_YConBlob()
        {
            IAlmacenDocumentosProveedor almacen = Almacen();
            byte[] pdf = { 1, 2, 3 };

            ContenidoDocumentoPreparado sinTabla = await PreparadorContenidoDocumento.Preparar(EstadoTablaDocumentos.SinTabla, almacen, "1", DateTime.Today, pdf, "application/pdf", "f.pdf");
            ContenidoDocumentoPreparado original = await PreparadorContenidoDocumento.Preparar(EstadoTablaDocumentos.Original, almacen, "1", DateTime.Today, pdf, "application/pdf", "f.pdf");
            A.CallTo(() => almacen.Subir(A<string>._, A<byte[]>._, A<string>._)).MustNotHaveHappened();

            ContenidoDocumentoPreparado blob = await PreparadorContenidoDocumento.Preparar(EstadoTablaDocumentos.SinContenido, almacen, "1", new DateTime(2026, 12, 10), pdf, "application/pdf", "f.pdf");

            Assert.AreEqual(PreparadorContenidoDocumento.CODIGO_SIN_TABLA, sinTabla.Codigo);
            Assert.IsTrue(original.Correcto && original.EnColumna);
            Assert.IsTrue(blob.Correcto && !blob.EnColumna);
            Assert.AreEqual("1/2026/" + HuellaAdjunto.Calcular(pdf) + ".pdf", blob.RutaBlob);
            Assert.AreEqual("documentos-proveedor", blob.Contenedor);
            A.CallTo(() => almacen.Subir(blob.RutaBlob, pdf, "application/pdf")).MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public async Task Preparador_SinCadenaOSinContenedor_503YNoSube()
        {
            IAlmacenDocumentosProveedor sinCadena = Almacen(configurado: false);
            IAlmacenDocumentosProveedor sinContenedor = Almacen(contenedor: false);

            ContenidoDocumentoPreparado a = await PreparadorContenidoDocumento.Preparar(EstadoTablaDocumentos.ConBlob, sinCadena, "1", DateTime.Today, new byte[] { 1 }, "application/pdf", "f.pdf");
            ContenidoDocumentoPreparado b = await PreparadorContenidoDocumento.Preparar(EstadoTablaDocumentos.ConBlob, sinContenedor, "1", DateTime.Today, new byte[] { 1 }, "application/pdf", "f.pdf");

            Assert.AreEqual(PreparadorContenidoDocumento.CODIGO_SIN_BLOB, a.Codigo);
            StringAssert.Contains(a.Mensaje, "cadena de conexión");
            Assert.AreEqual(PreparadorContenidoDocumento.CODIGO_SIN_BLOB, b.Codigo);
            StringAssert.Contains(b.Mensaje, "documentos-proveedor");
            A.CallTo(() => sinCadena.Subir(A<string>._, A<byte[]>._, A<string>._)).MustNotHaveHappened();
            A.CallTo(() => sinContenedor.Subir(A<string>._, A<byte[]>._, A<string>._)).MustNotHaveHappened();
        }

        // ================================================================== el servicio

        private IRepositorioAdjuntosPedidosCompra repo;
        private IAlmacenDocumentosProveedor almacen;
        private ILectorAmbitosDocumentos lector;
        private ParametrosAmbitosDocumentos parametros;

        [TestInitialize]
        public void Inicializar()
        {
            repo = A.Fake<IRepositorioAdjuntosPedidosCompra>();
            A.CallTo(() => repo.Estado()).Returns(EstadoTablaDocumentos.ConBlob);
            A.CallTo(() => repo.ExisteTabla()).Returns(true);
            A.CallTo(() => repo.ExistePedido(A<string>._, A<int>._)).Returns(true);
            A.CallTo(() => repo.Crear(A<AdjuntoPedidoCompraNuevo>._)).ReturnsLazily((AdjuntoPedidoCompraNuevo a) => new FilaDocumentoProveedor
            {
                Id = 1, Empresa = a.Empresa, Pedido = a.Pedido, Nombre = a.Nombre, TipoContenido = a.TipoContenido, Tamano = a.Contenido.Length,
                Origen = a.Origen, Usuario = a.Usuario, Ambito = a.Ambito, NumeroDocumentoProv = a.NumeroDocumentoProv, Tipo = a.Tipo, RutaBlob = a.RutaBlob
            });
            almacen = Almacen();
            parametros = new ParametrosAmbitosDocumentos();
            lector = A.Fake<ILectorAmbitosDocumentos>();
            A.CallTo(() => lector.Leer()).ReturnsLazily(() => parametros);
        }

        private ServicioDocumentosProveedor Servicio() => new ServicioDocumentosProveedor(repo, almacen, lector, () => new DateTime(2026, 12, 10, 9, 0, 0));

        private static FilaDocumentoProveedor Fila(int id, string ambito, string usuario = "NUEVAVISION\\otra", int? pedido = 221500, string proveedor = "9999") =>
            new FilaDocumentoProveedor { Id = id, Empresa = "1", Pedido = pedido, Nombre = "doc" + id + ".pdf", TipoContenido = "application/pdf", Ambito = ambito, Usuario = usuario, Proveedor = proveedor, Fecha = new DateTime(2026, 12, 1) };

        private static List<FicheroDocumento> UnPdf() => new List<FicheroDocumento> { new FicheroDocumento { Nombre = "f.pdf", Tipo = "application/pdf", Contenido = new byte[] { 7, 8, 9 } } };

        [TestMethod]
        public void Listar_SoloLoQueVe_SinRevelarLoAjeno()
        {
            A.CallTo(() => repo.Listar("1", 221500)).Returns(new List<FilaDocumentoProveedor>
            {
                Fila(1, "Compras", "NUEVAVISION\\compradora"), Fila(2, "Administracion"), Fila(3, "Profesores"), Fila(4, null)
            });

            ResultadoDocumentos<List<AdjuntoPedidoCompraDTO>> compras = Servicio().Listar(U("compradora", COM), "1", 221500);
            ResultadoDocumentos<List<AdjuntoPedidoCompraDTO>> admin = Servicio().Listar(U("a", ADM), "1", 221500);

            Assert.AreEqual(200, compras.Http);
            CollectionAssert.AreEqual(new[] { 1 }, compras.Datos.Select(d => d.Id).ToList());
            Assert.IsTrue(compras.Datos[0].PuedeQuitar);
            CollectionAssert.AreEqual(new[] { 1, 2, 3, 4 }, admin.Datos.Select(d => d.Id).ToList());
            Assert.AreEqual("Administracion", admin.Datos[3].Ambito, "sin ámbito en la fila = Administracion");
            Assert.IsTrue(admin.Datos.All(d => d.PuedeQuitar));
        }

        [TestMethod]
        public void Listar_QuienNoVeNingunAmbito_403SinMirarLaTabla()
        {
            ResultadoDocumentos<List<AdjuntoPedidoCompraDTO>> r = Servicio().Listar(U("v", VEN), "1", 221500);

            Assert.AreEqual(403, r.Http);
            A.CallTo(() => repo.Listar(A<string>._, A<int>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public void Listar_SinTabla_503()
        {
            A.CallTo(() => repo.Estado()).Returns(EstadoTablaDocumentos.SinTabla);

            Assert.AreEqual(503, Servicio().Listar(U("a", ADM), "1", 221500).Http);
        }

        [TestMethod]
        public async Task Descargar_DeLaColumna_SinTocarElBlob()
        {
            var fila = new AdjuntoPedidoCompraContenido { Id = 5, Empresa = "1", Pedido = 221500, Nombre = "f.pdf", TipoContenido = "application/pdf", Ambito = "Compras", Contenido = new byte[] { 1, 2 } };
            A.CallTo(() => repo.Leer(5)).Returns(fila);

            ResultadoDocumentos<DescargaDocumento> r = await Servicio().Descargar(U("c", COM), "1", 221500, null, 5);

            Assert.AreEqual(200, r.Http);
            CollectionAssert.AreEqual(new byte[] { 1, 2 }, r.Datos.Contenido);
            A.CallTo(() => almacen.Descargar(A<string>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task Descargar_DelBlob_LoBajaLaApi()
        {
            A.CallTo(() => repo.Leer(5)).Returns(new AdjuntoPedidoCompraContenido { Id = 5, Empresa = "1", Pedido = 221500, Nombre = "f.pdf", TipoContenido = "application/pdf", Ambito = "Compras", Contenedor = "documentos-proveedor", RutaBlob = "1/2026/x.pdf" });
            A.CallTo(() => almacen.Descargar("1/2026/x.pdf")).Returns(new byte[] { 9 });

            ResultadoDocumentos<DescargaDocumento> r = await Servicio().Descargar(U("c", COM), "1", 221500, null, 5);

            Assert.AreEqual(200, r.Http);
            CollectionAssert.AreEqual(new byte[] { 9 }, r.Datos.Contenido);
        }

        [TestMethod]
        public async Task Descargar_LoQueNoVe_OEsDeOtroPedido_404ComoSiNoExistiera()
        {
            A.CallTo(() => repo.Leer(5)).Returns(new AdjuntoPedidoCompraContenido { Id = 5, Empresa = "1", Pedido = 221500, Ambito = "Administracion", RutaBlob = "1/2026/x.pdf" });

            ResultadoDocumentos<DescargaDocumento> ajeno = await Servicio().Descargar(U("c", COM), "1", 221500, null, 5);
            ResultadoDocumentos<DescargaDocumento> otroPedido = await Servicio().Descargar(U("a", ADM), "1", 221501, null, 5);
            ResultadoDocumentos<DescargaDocumento> otroProveedor = await Servicio().Descargar(U("a", ADM), "1", null, "8888", 5);

            Assert.AreEqual(404, ajeno.Http);
            Assert.AreEqual(404, otroPedido.Http);
            Assert.AreEqual(404, otroProveedor.Http);
            A.CallTo(() => almacen.Descargar(A<string>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task Descargar_DelBlobSinCadena_503()
        {
            almacen = Almacen(configurado: false);
            A.CallTo(() => repo.Leer(5)).Returns(new AdjuntoPedidoCompraContenido { Id = 5, Empresa = "1", Pedido = 221500, Ambito = "Compras", RutaBlob = "1/2026/x.pdf" });

            Assert.AreEqual(503, (await Servicio().Descargar(U("a", ADM), "1", 221500, null, 5)).Http);
        }

        [TestMethod]
        public async Task Subir_Compras_PorDefectoCompras_SubeAlBlobAntesDeGrabar()
        {
            ResultadoDocumentos<List<AdjuntoPedidoCompraDTO>> r = await Servicio().Subir(U("compradora", COM), "NUEVAVISION\\compradora", "1", 221500, UnPdf(), null, " ABC-1 ", "factura");

            Assert.AreEqual(201, r.Http);
            Assert.AreEqual("Compras", r.Datos.Single().Ambito);
            Assert.IsTrue(r.Datos.Single().PuedeQuitar);
            string ruta = "1/2026/" + HuellaAdjunto.Calcular(new byte[] { 7, 8, 9 }) + ".pdf";
            A.CallTo(() => almacen.Subir(ruta, A<byte[]>._, "application/pdf")).MustHaveHappenedOnceExactly()
                .Then(A.CallTo(() => repo.Crear(A<AdjuntoPedidoCompraNuevo>.That.Matches(a => a.RutaBlob == ruta && a.Contenedor == "documentos-proveedor"
                    && a.Ambito == "Compras" && a.NumeroDocumentoProv == "ABC-1" && a.Tipo == "Factura" && a.Origen == OrigenesAdjuntoPedidoCompra.MANUAL))).MustHaveHappenedOnceExactly());
        }

        [TestMethod]
        public async Task Subir_Administracion_PorDefectoAdministracion()
        {
            ResultadoDocumentos<List<AdjuntoPedidoCompraDTO>> r = await Servicio().Subir(U("a", ADM), "a", "1", 221500, UnPdf(), null, null, null);

            Assert.AreEqual("Administracion", r.Datos.Single().Ambito);
        }

        [TestMethod]
        public async Task Subir_AUnAmbitoQueNoVe_403YNadaSubido()
        {
            ResultadoDocumentos<List<AdjuntoPedidoCompraDTO>> r = await Servicio().Subir(U("c", COM), "c", "1", 221500, UnPdf(), "Administración", null, null);

            Assert.AreEqual(403, r.Http);
            A.CallTo(() => almacen.Subir(A<string>._, A<byte[]>._, A<string>._)).MustNotHaveHappened();
            A.CallTo(() => repo.Crear(A<AdjuntoPedidoCompraNuevo>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task Subir_QuienNoVeNada_403()
        {
            Assert.AreEqual(403, (await Servicio().Subir(U("m", ALM), "m", "1", 221500, UnPdf(), null, null, null)).Http);
            A.CallTo(() => repo.Crear(A<AdjuntoPedidoCompraNuevo>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task Subir_AntesDelScriptA_Administracion_ALaColumnaSinBlob()
        {
            A.CallTo(() => repo.Estado()).Returns(EstadoTablaDocumentos.Original);

            ResultadoDocumentos<List<AdjuntoPedidoCompraDTO>> r = await Servicio().Subir(U("a", ADM), "a", "1", 221500, UnPdf(), null, null, null);

            Assert.AreEqual(201, r.Http);
            A.CallTo(() => almacen.Subir(A<string>._, A<byte[]>._, A<string>._)).MustNotHaveHappened();
            A.CallTo(() => almacen.ExisteContenedor()).MustNotHaveHappened();
            A.CallTo(() => repo.Crear(A<AdjuntoPedidoCompraNuevo>.That.Matches(a => a.RutaBlob == null && a.Contenido.Length == 3))).MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public async Task Subir_AntesDelScriptA_OtroAmbito_503SinScript()
        {
            A.CallTo(() => repo.Estado()).Returns(EstadoTablaDocumentos.Original);

            ResultadoDocumentos<List<AdjuntoPedidoCompraDTO>> r = await Servicio().Subir(U("c", COM), "c", "1", 221500, UnPdf(), null, null, null);

            Assert.AreEqual(503, r.Http);
            Assert.AreEqual(ServicioDocumentosProveedor.CODIGO_SIN_SCRIPT, r.Codigo);
            A.CallTo(() => repo.Crear(A<AdjuntoPedidoCompraNuevo>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task Subir_ConScriptASinContenedor_503SinBlobYNadaGrabado()
        {
            almacen = Almacen(contenedor: false);

            ResultadoDocumentos<List<AdjuntoPedidoCompraDTO>> r = await Servicio().Subir(U("a", ADM), "a", "1", 221500, UnPdf(), null, null, null);

            Assert.AreEqual(503, r.Http);
            Assert.AreEqual(ServicioDocumentosProveedor.CODIGO_SIN_BLOB, r.Codigo);
            A.CallTo(() => repo.Crear(A<AdjuntoPedidoCompraNuevo>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task Subir_ElPedidoNoExiste_404()
        {
            A.CallTo(() => repo.ExistePedido("1", 1)).Returns(false);

            Assert.AreEqual(404, (await Servicio().Subir(U("a", ADM), "a", "1", 1, UnPdf(), null, null, null)).Http);
        }

        [TestMethod]
        public async Task Subir_ProfesoresPorParametro_PuedeSubirASuAmbito()
        {
            parametros = P(("Profesores", "lectora"));

            ResultadoDocumentos<List<AdjuntoPedidoCompraDTO>> r = await Servicio().Subir(U("lectora", TIE), "lectora", "1", 221500, UnPdf(), null, null, null);

            Assert.AreEqual(201, r.Http);
            Assert.AreEqual("Profesores", r.Datos.Single().Ambito);
            Assert.IsFalse(r.Datos.Single().PuedeQuitar);
        }

        [TestMethod]
        public void Quitar_EsLogico_ConMotivoYSoloQuienPuede()
        {
            A.CallTo(() => repo.Leer(5)).Returns(new AdjuntoPedidoCompraContenido { Id = 5, Empresa = "1", Pedido = 221500, Ambito = "Compras", Usuario = "NUEVAVISION\\otra" });
            A.CallTo(() => repo.Quitar(5, A<string>._, A<string>._)).Returns(Fila(5, "Compras"));

            Assert.AreEqual(400, Servicio().Quitar(U("a", ADM), "a", "1", 221500, 5, " ").Http, "sin motivo");
            Assert.AreEqual(403, Servicio().Quitar(U("v", VEN), "v", "1", 221500, 5, "x").Http);
            Assert.AreEqual(400, Servicio().Quitar(U("compradora", COM), "compradora", "1", 221500, 5, "  ").Http, "Compras, sin motivo tampoco");
            Assert.AreEqual(404, Servicio().Quitar(U("a", ADM), "a", "1", 221999, 5, "x").Http, "de otro pedido");
            A.CallTo(() => repo.Quitar(A<int>._, A<string>._, A<string>._)).MustNotHaveHappened();

            Assert.AreEqual(204, Servicio().Quitar(U("a", ADM), "NUEVAVISION\\a", "1", 221500, 5, " duplicado ").Http);
            A.CallTo(() => repo.Quitar(5, "NUEVAVISION\\a", "duplicado")).MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public void Quitar_ComprasLoSuyo_204_YLoQueNoVe_404()
        {
            A.CallTo(() => repo.Leer(5)).Returns(new AdjuntoPedidoCompraContenido { Id = 5, Empresa = "1", Pedido = 221500, Ambito = "Compras", Usuario = "NUEVAVISION\\compradora" });
            A.CallTo(() => repo.Leer(6)).Returns(new AdjuntoPedidoCompraContenido { Id = 6, Empresa = "1", Pedido = 221500, Ambito = "Administracion", Usuario = "NUEVAVISION\\compradora" });
            A.CallTo(() => repo.Quitar(5, A<string>._, A<string>._)).Returns(Fila(5, "Compras"));

            Assert.AreEqual(204, Servicio().Quitar(U("compradora", COM), "compradora", "1", 221500, 5, "repetido").Http);
            Assert.AreEqual(404, Servicio().Quitar(U("compradora", COM), "compradora", "1", 221500, 6, "repetido").Http);
        }

        [TestMethod]
        public void Quitar_ComprasCualquieraDelAmbitoCompras_LoSubieraQuienLoSubiera_204ConMotivo()
        {
            // Carlos 10/12/26: cualquier miembro de Compras quita cualquier documento del ámbito Compras (de otra persona o llegado por correo).
            A.CallTo(() => repo.Leer(5)).Returns(new AdjuntoPedidoCompraContenido { Id = 5, Empresa = "1", Pedido = 221500, Ambito = "Compras", Usuario = "NUEVAVISION\\otra" });
            A.CallTo(() => repo.Leer(7)).Returns(new AdjuntoPedidoCompraContenido { Id = 7, Empresa = "1", Pedido = 221500, Ambito = "Compras", Usuario = null });
            A.CallTo(() => repo.Quitar(5, A<string>._, A<string>._)).Returns(Fila(5, "Compras"));
            A.CallTo(() => repo.Quitar(7, A<string>._, A<string>._)).Returns(Fila(7, "Compras"));

            Assert.AreEqual(204, Servicio().Quitar(U("compradora", COM), "NUEVAVISION\\compradora", "1", 221500, 5, "repetido").Http);
            Assert.AreEqual(204, Servicio().Quitar(U("compradora", COM), "NUEVAVISION\\compradora", "1", 221500, 7, "no es de este pedido").Http);
            A.CallTo(() => repo.Quitar(5, "NUEVAVISION\\compradora", "repetido")).MustHaveHappenedOnceExactly();
            A.CallTo(() => repo.Quitar(7, "NUEVAVISION\\compradora", "no es de este pedido")).MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public void Quitar_ComprasEnOtroAmbitoQueVe_SoloLoSuyo()
        {
            parametros = P(("Profesores", "compradora"));
            A.CallTo(() => repo.Leer(8)).Returns(new AdjuntoPedidoCompraContenido { Id = 8, Empresa = "1", Pedido = 221500, Ambito = "Profesores", Usuario = "NUEVAVISION\\otra" });

            Assert.AreEqual(403, Servicio().Quitar(U("compradora", COM), "compradora", "1", 221500, 8, "x").Http);
            A.CallTo(() => repo.Quitar(A<int>._, A<string>._, A<string>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public void Quitar_AntesDelScriptA_503_NuncaSeBorra()
        {
            A.CallTo(() => repo.Estado()).Returns(EstadoTablaDocumentos.Original);

            ResultadoDocumentos<AdjuntoPedidoCompraDTO> r = Servicio().Quitar(U("a", ADM), "a", "1", 221500, 5, "x");

            Assert.AreEqual(503, r.Http);
            Assert.AreEqual(ServicioDocumentosProveedor.CODIGO_SIN_SCRIPT, r.Codigo);
            A.CallTo(() => repo.Quitar(A<int>._, A<string>._, A<string>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public void Buscar_PorLaClaveDeAnclaje_SoloLoQueVe_YAntesDelScriptA_503()
        {
            A.CallTo(() => repo.BuscarPorDocumento("1", "9999", "ABC-1")).Returns(new List<FilaDocumentoProveedor> { Fila(1, "Compras", pedido: null), Fila(2, "Profesores") });

            ResultadoDocumentos<List<AdjuntoPedidoCompraDTO>> compras = Servicio().Buscar(U("c", COM), " 1 ", " 9999 ", " ABC-1 ");
            Assert.AreEqual(200, compras.Http);
            CollectionAssert.AreEqual(new[] { 1 }, compras.Datos.Select(d => d.Id).ToList());
            Assert.IsNull(compras.Datos[0].Pedido, "una factura sin pedido también cabe");
            Assert.AreEqual(400, Servicio().Buscar(U("c", COM), "1", " ", null).Http);

            A.CallTo(() => repo.Estado()).Returns(EstadoTablaDocumentos.Original);
            Assert.AreEqual(503, Servicio().Buscar(U("a", ADM), "1", "9999", null).Http);
        }

        [TestMethod]
        public void Permisos_LoQueNestoNecesita()
        {
            PermisosDocumentosProveedorDTO compras = Servicio().Permisos(U("c", COM));
            PermisosDocumentosProveedorDTO almacenero = Servicio().Permisos(U("m", ALM));
            PermisosDocumentosProveedorDTO admin = Servicio().Permisos(U("a", ADM));

            Assert.IsTrue(compras.PuedeVer && compras.PuedeSubir && compras.PuedeQuitar);
            CollectionAssert.AreEqual(new[] { "Compras" }, compras.Ambitos);
            Assert.AreEqual("Compras", compras.AmbitoPorDefecto);
            Assert.IsFalse(almacenero.PuedeVer || almacenero.PuedeSubir || almacenero.PuedeQuitar);
            Assert.AreEqual(3, admin.Ambitos.Count);
            Assert.AreEqual("Administracion", admin.AmbitoPorDefecto);
            Assert.AreEqual("ConBlob", admin.Estado);
        }

        // ------------------------------------------------------------------ migración

        private static AdjuntoPedidoCompraContenido Pendiente(int id, byte[] contenido, string huella = null) => new AdjuntoPedidoCompraContenido
        {
            Id = id, Empresa = "1", Pedido = 221500, Nombre = "f.pdf", TipoContenido = "application/pdf", Fecha = new DateTime(2026, 12, 9),
            Contenido = contenido, Huella = huella ?? HuellaAdjunto.Calcular(contenido)
        };

        [TestMethod]
        public async Task Migrar_SinAplicar_SoloMira()
        {
            A.CallTo(() => repo.ContarPendientes()).Returns(new ResumenDocumentosPendientes { Documentos = 13, Bytes = 1000 });

            MigracionDocumentosProveedorDTO r = await Servicio().Migrar(false, null);

            Assert.AreEqual(13, r.PendientesAntes.Documentos);
            Assert.IsTrue(r.ContenedorExiste.Value);
            StringAssert.Contains(r.Mensaje, "Modo mirar");
            A.CallTo(() => repo.LeerPendientes(A<int>._)).MustNotHaveHappened();
            A.CallTo(() => almacen.Subir(A<string>._, A<byte[]>._, A<string>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task Migrar_DeVerdad_SubeBajaComparaYSoloEntoncesVaciaLaColumna()
        {
            byte[] bueno = { 1, 2, 3 }, malo = { 4, 5, 6 }, huellaMala = { 7 };
            A.CallTo(() => repo.LeerPendientes(25)).Returns(new List<AdjuntoPedidoCompraContenido> { Pendiente(1, bueno), Pendiente(2, malo), Pendiente(3, huellaMala, new string('0', 64)) });
            string rutaBuena = "1/2026/" + HuellaAdjunto.Calcular(bueno) + ".pdf";
            string rutaMala = "1/2026/" + HuellaAdjunto.Calcular(malo) + ".pdf";
            A.CallTo(() => almacen.Descargar(rutaBuena)).Returns(new byte[] { 1, 2, 3 });
            A.CallTo(() => almacen.Descargar(rutaMala)).Returns(new byte[] { 4, 5, 0 });
            A.CallTo(() => repo.RegistrarMigrado(A<int>._, A<string>._, A<string>._, A<string>._)).Returns(true);
            A.CallTo(() => repo.ContarPendientes()).Returns(new ResumenDocumentosPendientes { Documentos = 2 });

            MigracionDocumentosProveedorDTO r = await Servicio().Migrar(true, null);

            CollectionAssert.AreEqual(new[] { 1 }, r.Migrados.Select(m => m.Id).ToList());
            Assert.AreEqual(rutaBuena, r.Migrados[0].Ruta);
            Assert.AreEqual(2, r.Errores.Count);
            A.CallTo(() => almacen.Subir(rutaBuena, bueno, "application/pdf")).MustHaveHappenedOnceExactly()
                .Then(A.CallTo(() => almacen.Descargar(rutaBuena)).MustHaveHappenedOnceExactly())
                .Then(A.CallTo(() => repo.RegistrarMigrado(1, HuellaAdjunto.Calcular(bueno), "documentos-proveedor", rutaBuena)).MustHaveHappenedOnceExactly());
            A.CallTo(() => repo.RegistrarMigrado(2, A<string>._, A<string>._, A<string>._)).MustNotHaveHappened();
            A.CallTo(() => repo.RegistrarMigrado(3, A<string>._, A<string>._, A<string>._)).MustNotHaveHappened();
            A.CallTo(() => almacen.Subir(A<string>._, A<byte[]>._, A<string>._)).MustHaveHappenedTwiceExactly(); // el de la huella que no casa, ni se sube
        }

        [TestMethod]
        public async Task Migrar_AntesDelScriptA_DespuesDelB_YSinContenedor_NoHaceNada()
        {
            A.CallTo(() => repo.Estado()).Returns(EstadoTablaDocumentos.Original);
            StringAssert.Contains((await Servicio().Migrar(true, null)).Mensaje, "DocumentosProveedor_Blob.sql");

            A.CallTo(() => repo.Estado()).Returns(EstadoTablaDocumentos.SinContenido);
            StringAssert.Contains((await Servicio().Migrar(true, null)).Mensaje, "no queda nada");

            A.CallTo(() => repo.Estado()).Returns(EstadoTablaDocumentos.ConBlob);
            almacen = Almacen(contenedor: false);
            MigracionDocumentosProveedorDTO sinContenedor = await Servicio().Migrar(true, null);
            StringAssert.Contains(sinContenedor.Mensaje, "documentos-proveedor");

            A.CallTo(() => repo.LeerPendientes(A<int>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public void Migrar_PorPasada()
        {
            Assert.AreEqual(25, ServicioDocumentosProveedor.PorPasada(null));
            Assert.AreEqual(25, ServicioDocumentosProveedor.PorPasada(0));
            Assert.AreEqual(10, ServicioDocumentosProveedor.PorPasada(10));
            Assert.AreEqual(200, ServicioDocumentosProveedor.PorPasada(5000));
        }

        // ================================================================== el controlador

        private static ClaimsPrincipal Principal(params string[] grupos)
        {
            var claims = new List<Claim> { new Claim(ClaimTypes.Name, "NUEVAVISION\\Prueba") };
            claims.AddRange(grupos.Select(g => new Claim(ClaimTypes.Role, "NUEVAVISION\\" + g)));
            return new ClaimsPrincipal(new ClaimsIdentity(claims, "Bearer"));
        }

        private PedidosCompraAdjuntosController Controlador(ClaimsPrincipal usuario, MultipartFormDataContent contenido = null)
        {
            var c = new PedidosCompraAdjuntosController
            {
                Repositorio = repo,
                Almacen = almacen,
                Ambitos = lector,
                Ahora = () => new DateTime(2026, 12, 10),
                User = usuario,
                Configuration = new HttpConfiguration()
            };
            c.Request = contenido == null ? new HttpRequestMessage() : new HttpRequestMessage(HttpMethod.Post, "http://localhost/api/PedidosCompra/1/221500/Adjuntos") { Content = contenido };
            c.Request.SetConfiguration(c.Configuration);
            return c;
        }

        private static MultipartFormDataContent Formulario(string ambito = null, params (string Nombre, string Tipo, byte[] Contenido)[] ficheros)
        {
            var multipart = new MultipartFormDataContent();
            foreach ((string nombre, string tipo, byte[] contenido) in ficheros)
            {
                var parte = new ByteArrayContent(contenido);
                parte.Headers.ContentType = new MediaTypeHeaderValue(tipo);
                multipart.Add(parte, "fichero", nombre);
            }
            if (ambito != null)
            {
                multipart.Add(new StringContent(ambito), PedidosCompraAdjuntosController.CAMPO_AMBITO);
                multipart.Add(new StringContent("ABC-9"), PedidosCompraAdjuntosController.CAMPO_NUMERO);
                multipart.Add(new StringContent("Albaran"), PedidosCompraAdjuntosController.CAMPO_TIPO);
            }
            return multipart;
        }

        private static int Codigo(IHttpActionResult r) => (int)(HttpStatusCode)r.GetType().GetProperty("StatusCode").GetValue(r);

        [TestMethod]
        public void Controlador_PuedeGestionar()
        {
            var r = (OkNegotiatedContentResult<PermisosDocumentosProveedorDTO>)Controlador(Principal(COM)).GetPuedeGestionar();

            Assert.IsTrue(r.Content.PuedeVer);
            CollectionAssert.AreEqual(new[] { "Compras" }, r.Content.Ambitos);
        }

        [TestMethod]
        public void Controlador_Listar_FiltradoY403()
        {
            A.CallTo(() => repo.Listar("1", 221500)).Returns(new List<FilaDocumentoProveedor> { Fila(1, "Compras"), Fila(2, "Administracion") });

            var compras = (OkNegotiatedContentResult<List<AdjuntoPedidoCompraDTO>>)Controlador(Principal(COM)).GetAdjuntos("1", 221500);
            IHttpActionResult vendedor = Controlador(Principal(VEN)).GetAdjuntos("1", 221500);

            Assert.AreEqual(1, compras.Content.Count);
            Assert.AreEqual(403, Codigo(vendedor));
        }

        [TestMethod]
        public async Task Controlador_SubirConAmbitoNumeroYTipo_201()
        {
            IHttpActionResult r = await Controlador(Principal(ADM), Formulario("Compras", ("factura.pdf", "application/pdf", new byte[] { 1, 2 }))).PostAdjuntos("1", 221500);

            Assert.AreEqual(201, Codigo(r));
            A.CallTo(() => repo.Crear(A<AdjuntoPedidoCompraNuevo>.That.Matches(a => a.Ambito == "Compras" && a.NumeroDocumentoProv == "ABC-9" && a.Tipo == "Albaran"
                && a.Usuario == "NUEVAVISION\\Prueba" && a.RutaBlob != null))).MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public async Task Controlador_SubirSinPoderVer_403_YTipoNoPermitido_415()
        {
            IHttpActionResult almacenero = await Controlador(Principal(ALM), Formulario(null, ("f.pdf", "application/pdf", new byte[] { 1 }))).PostAdjuntos("1", 221500);
            IHttpActionResult hoja = await Controlador(Principal(ADM), Formulario(null, ("hoja.xlsx", "application/vnd.ms-excel", new byte[] { 1 }))).PostAdjuntos("1", 221500);

            Assert.AreEqual(403, Codigo(almacenero));
            Assert.AreEqual(415, Codigo(hoja));
            A.CallTo(() => repo.Crear(A<AdjuntoPedidoCompraNuevo>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public void Controlador_Quitar_204ConMotivo()
        {
            A.CallTo(() => repo.Leer(5)).Returns(new AdjuntoPedidoCompraContenido { Id = 5, Empresa = "1", Pedido = 221500, Ambito = "Compras" });
            A.CallTo(() => repo.Quitar(5, A<string>._, A<string>._)).Returns(Fila(5, "Compras"));

            IHttpActionResult r = Controlador(Principal(DIR)).DeleteAdjunto("1", 221500, 5, "subido dos veces");

            Assert.AreEqual(HttpStatusCode.NoContent, ((StatusCodeResult)r).StatusCode);
            A.CallTo(() => repo.Quitar(5, "NUEVAVISION\\Prueba", "subido dos veces")).MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public async Task Controlador_Descargar_DelBlob()
        {
            A.CallTo(() => repo.Leer(5)).Returns(new AdjuntoPedidoCompraContenido { Id = 5, Empresa = "1", Pedido = 221500, Nombre = "fáctura.pdf", TipoContenido = "application/pdf", Ambito = "Compras", RutaBlob = "1/2026/x.pdf" });
            A.CallTo(() => almacen.Descargar("1/2026/x.pdf")).Returns(new byte[] { 3, 4 });

            HttpResponseMessage r = await Controlador(Principal(COM)).GetAdjunto("1", 221500, 5);
            HttpResponseMessage ajeno = await Controlador(Principal(VEN)).GetAdjunto("1", 221500, 5);

            Assert.AreEqual(HttpStatusCode.OK, r.StatusCode);
            CollectionAssert.AreEqual(new byte[] { 3, 4 }, await r.Content.ReadAsByteArrayAsync());
            Assert.AreEqual("application/pdf", r.Content.Headers.ContentType.MediaType);
            Assert.IsTrue(r.Headers.CacheControl.NoStore);
            Assert.AreEqual(HttpStatusCode.Forbidden, ajeno.StatusCode);
        }

        [TestMethod]
        public async Task Controlador_Migrar_SoloDireccionEInformatica()
        {
            IHttpActionResult compras = await Controlador(Principal(COM)).PostMigrar();
            IHttpActionResult admin = await Controlador(Principal(ADM)).PostMigrar();
            IHttpActionResult informatica = await Controlador(Principal(INF)).PostMigrar();

            Assert.AreEqual(403, Codigo(compras));
            Assert.AreEqual(403, Codigo(admin));
            Assert.IsInstanceOfType(informatica, typeof(OkNegotiatedContentResult<MigracionDocumentosProveedorDTO>));
        }

        [TestMethod]
        public void Controlador_BuscarPorProveedor()
        {
            A.CallTo(() => repo.BuscarPorDocumento("1", "9999", null)).Returns(new List<FilaDocumentoProveedor> { Fila(1, "Administracion") });

            var r = (OkNegotiatedContentResult<List<AdjuntoPedidoCompraDTO>>)Controlador(Principal(ADM)).GetDocumentosProveedor("1", "9999");

            Assert.AreEqual(1, r.Content.Count);
        }

        [TestMethod]
        public void Dto_ElListadoNoLlevaContenidoNiRuta()
        {
            Assert.IsNull(typeof(AdjuntoPedidoCompraDTO).GetProperty("Contenido"));
            Assert.IsNull(typeof(AdjuntoPedidoCompraDTO).GetProperty("RutaBlob"));
            string json = Newtonsoft.Json.JsonConvert.SerializeObject(new AdjuntoPedidoCompraDTO { Id = 1, Nombre = "f.pdf" });
            Assert.IsFalse(json.Contains("\"Contenido\""));
            StringAssert.Contains(json, "\"Ambito\"");
        }

        // ================================================================== el núcleo de blob, con un HttpClient de mentira

        private class Respuestas : HttpMessageHandler
        {
            public List<HttpRequestMessage> Peticiones { get; } = new List<HttpRequestMessage>();
            public Func<HttpRequestMessage, HttpResponseMessage> Responder { get; set; } = _ => new HttpResponseMessage(HttpStatusCode.Created);

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                Peticiones.Add(request);
                return Task.FromResult(Responder(request));
            }
        }

        private static string Cadena(string cuenta) => $"DefaultEndpointsProtocol=https;AccountName={cuenta};AccountKey={Convert.ToBase64String(new byte[32])};EndpointSuffix=core.windows.net";

        [TestMethod]
        public async Task Blob_SubeConPutAlContenedorYLaRuta_SinBorrar()
        {
            var h = new Respuestas();
            var blob = new AlmacenBlobAzure("documentos-proveedor", Cadena("cuentaprueba1"), new HttpClient(h), () => new DateTime(2026, 12, 10, 9, 0, 0, DateTimeKind.Utc));

            await blob.Subir("1/2026/abc.pdf", new byte[] { 1 }, "application/pdf");

            Assert.AreEqual(HttpMethod.Put, h.Peticiones[0].Method);
            StringAssert.StartsWith(h.Peticiones[0].RequestUri.AbsoluteUri, "https://cuentaprueba1.blob.core.windows.net/documentos-proveedor/1/2026/abc.pdf?");
            Assert.AreEqual("BlockBlob", h.Peticiones[0].Headers.GetValues("x-ms-blob-type").Single());
            Assert.IsNull(typeof(IAlmacenBlob).GetMethod("Borrar"));
        }

        [TestMethod]
        public async Task Blob_DescargarLoQueNoExiste_Null_YElContenedorQueNoExiste_False()
        {
            var h = new Respuestas
            {
                Responder = _ =>
                {
                    var r = new HttpResponseMessage(HttpStatusCode.NotFound);
                    r.Headers.Add("x-ms-error-code", "ContainerNotFound");
                    return r;
                }
            };
            var blob = new AlmacenBlobAzure("documentos-proveedor", Cadena("cuentaprueba2"), new HttpClient(h), () => DateTime.UtcNow);

            Assert.IsNull(await blob.Descargar("1/2026/no.pdf"));
            Assert.IsFalse(await blob.ExisteContenedor());
        }

        [TestMethod]
        public async Task Blob_SinCadena_NoConfigurado_YNoSaleAAzure()
        {
            var h = new Respuestas();
            var blob = new AlmacenBlobAzure("documentos-proveedor", null, new HttpClient(h), () => DateTime.UtcNow);

            Assert.IsFalse(blob.Configurado);
            await Assert.ThrowsExceptionAsync<InvalidOperationException>(() => blob.Subir("x", new byte[] { 1 }, "application/pdf"));
            Assert.AreEqual(0, h.Peticiones.Count);
        }
    }
}
