using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace NestoAPI.Tests.Infraestructure
{
    /// <summary>
    /// Incidencia 1629, capa 2 (Carlos 10/12/26): el TRINQUETE de la red de seguridad contra datos a medias. Test de arquitectura por texto
    /// del código fuente (al estilo de ServicioExtractoProductoTests.SoloElServicio_LanzaPrdExtrProducto) con dos listas base CONGELADAS que
    /// solo pueden MENGUAR:
    /// <list type="number">
    /// <item>ficheros que abren su propia transacción con <c>Database.BeginTransaction(</c> fuera del núcleo <c>UnidadDeTrabajo</c>;</item>
    /// <item>ficheros con un <c>catch (… ex)</c> que devuelve el mensaje de la excepción tal cual (<c>BadRequest(ex.Message)</c>,
    ///   <c>BadRequest(ex.InnerException.Message)</c>, <c>Content(HttpStatusCode.BadRequest, ex.Message)</c>).</item>
    /// </list>
    /// Un fichero NUEVO que lo haga → falla diciendo qué usar. Un fichero de la lista que ya NO lo haga → falla pidiendo quitarlo de la lista
    /// (así la lista nunca vuelve a crecer). Rutas relativas a la carpeta del proyecto NestoAPI con «/»; los comentarios «//» no cuentan.
    /// </summary>
    [TestClass]
    public class ArquitecturaTransaccionesTests
    {
        private const string NUCLEO = "Infraestructure/UnidadDeTrabajo.cs";

        /// <summary>CONGELADA el 10/12/26 (74 ficheros). Solo se quitan líneas, nunca se añaden.</summary>
        private static readonly string[] BASE_BEGIN_TRANSACTION =
        {
                "Controllers/EnviosAgenciasController.cs",
                "Controllers/PedidosVentaController.cs",
                "Controllers/SeguimientosClientesController.cs",
                "Infraestructure/Agencias/RepartoPropio/BultosPendientesReparto.cs",
                "Infraestructure/Agencias/RepartoPropio/CargaFurgoneta.cs",
                "Infraestructure/Agencias/RepartoPropio/CierreCajaReparto.cs",
                "Infraestructure/Agencias/RepartoPropio/CobroDeudaReparto.cs",
                "Infraestructure/Agencias/RepartoPropio/EnviosInternosReparto.cs",
                "Infraestructure/Agencias/RepartoPropio/FurgonetaBultos.cs",
                "Infraestructure/Agencias/RepartoPropio/ParadasReparto.cs",
                "Infraestructure/Agencias/RepartoPropio/ParadasReposicion.cs",
                "Infraestructure/Agencias/RepartoPropio/RecogidasParadaReparto.cs",
                "Infraestructure/Agencias/RepartoPropio/RepositorioRepartoPropio.cs",
                "Infraestructure/Agencias/RepartoPropio/ServicioTecnicoReparto.cs",
                "Infraestructure/Agencias/TramitacionEnviosService.cs",
                "Infraestructure/AlmacenesFicticios/RepositorioAlmacenesFicticiosSql.cs",
                "Infraestructure/Aparatos/EscritorEnlacesInmovilizadoSql.cs",
                "Infraestructure/Clientes/ContactoDefectoCliente.cs",
                "Infraestructure/Clientes/DireccionFacturacionCliente.cs",
                "Infraestructure/Clientes/Embudo/RepositorioClientesEmbudo.cs",
                "Infraestructure/Clientes/ServicioHorarioPreferible.cs",
                "Infraestructure/Contabilidad/ContabilidadService.cs",
                "Infraestructure/Eventos/CobroSenalCaja.cs",
                "Infraestructure/Eventos/CursoACuponSql.cs",
                "Infraestructure/Eventos/CursosPlantilla.cs",
                "Infraestructure/Eventos/FacturacionCursoEvento.cs",
                "Infraestructure/Eventos/ServicioEventos.cs",
                "Infraestructure/ExtractosProducto/ServicioExtractoProducto.cs",
                "Infraestructure/Facturas/Agrupacion/PersistenciaMovimientoLineasSql.cs",
                "Infraestructure/GestorClientes.cs",
                "Infraestructure/IndicadoresStock/RepositorioIndicadoresStock.cs",
                "Infraestructure/Kits/UbicacionService.cs",
                "Infraestructure/NotasEntrega/BajaStockNotaEntrega.cs",
                "Infraestructure/NotasEntrega/NotasCobro.cs",
                "Infraestructure/NotasEntrega/RepositorioAbonosRecogida.cs",
                "Infraestructure/NotasEntrega/RepositorioNotasEntregaCabecera.cs",
                "Infraestructure/NotasEntrega/RepositorioParadasNotaEntrega.cs",
                "Infraestructure/NotasEntrega/RepositorioRecogidasSolicitadas.cs",
                "Infraestructure/Novedades/ServicioAdjuntosNovedades.cs",
                "Infraestructure/Novedades/ServicioCapturasNovedades.cs",
                "Infraestructure/Pagos/AnulacionEnlacesPago.cs",
                "Infraestructure/PedidosCompra/AdjuntosPedidosCompra.cs",
                "Infraestructure/PedidosCompra/CorreosSeguimiento/RepositorioCorreosSeguimiento.cs",
                "Infraestructure/PedidosCompra/CreadorFacturaCompra.cs",
                "Infraestructure/PedidosCompra/FechaRecepcionManual.cs",
                "Infraestructure/PedidosVenta/PagarTodoYServirLoQueFalta.cs",
                "Infraestructure/PreparacionAlmacen/AvisosFichaProducto.cs",
                "Infraestructure/PreparacionAlmacen/BultosReposicion.cs",
                "Infraestructure/PreparacionAlmacen/CambioHuecoPicking.cs",
                "Infraestructure/PreparacionAlmacen/CambioHuecoReposicion.cs",
                "Infraestructure/PreparacionAlmacen/CierreReposiciones.cs",
                "Infraestructure/PreparacionAlmacen/CorreccionLecturasSalida.cs",
                "Infraestructure/PreparacionAlmacen/EscriturasSalida.cs",
                "Infraestructure/PreparacionAlmacen/LecturasRecepcionEnCurso.cs",
                "Infraestructure/PreparacionAlmacen/MantenimientoRecorrido.cs",
                "Infraestructure/PreparacionAlmacen/NoEstaSalidaSql.cs",
                "Infraestructure/PreparacionAlmacen/OtraReposicionRecepcion.cs",
                "Infraestructure/PreparacionAlmacen/QuitarPickingPedido.cs",
                "Infraestructure/PreparacionAlmacen/RecepcionComprasAlmacen.cs",
                "Infraestructure/PreparacionAlmacen/RetencionTodoJunto.cs",
                "Infraestructure/PreparacionAlmacen/SinEtiquetaRecepcion.cs",
                "Infraestructure/Productos/CodigosBarrasProductos.cs",
                "Infraestructure/Productos/RepositorioEstadoProductos.cs",
                "Infraestructure/ProductosIncompletos/RepositorioProductosIncompletosSql.cs",
                "Infraestructure/Rapports/RegistroSugerenciasContacto.cs",
                "Infraestructure/Remesas/CrearRemesaService.cs",
                "Infraestructure/Reposiciones/DiferenciasReposicionSql.cs",
                "Infraestructure/Reposiciones/DiscusionesDiferenciasReposicionSql.cs",
                "Infraestructure/Reposiciones/PreparacionReposicion.cs",
                "Infraestructure/ServicioGestorClientes.cs",
                "Infraestructure/Sincronizacion/OfertasTienda/RepositorioAudienciaOferta.cs",
                "Infraestructure/Stocks/Tendencias/RepositorioDecisionesPropuestasStockSql.cs",
                "Infraestructure/Traspasos/ServicioTraspasoEmpresa.cs",
                "Infraestructure/ValidadoresPedido/RepositorioAcumulaPrecioEspecial.cs",
        };

        /// <summary>CONGELADA el 10/12/26 (33 ficheros). Solo se quitan líneas, nunca se añaden.</summary>
        private static readonly string[] BASE_BADREQUEST_EX_MESSAGE =
        {
                "Controllers/AlmacenController.cs",
                "Controllers/CalidadTableroController.cs",
                "Controllers/ClientesController.cs",
                "Controllers/ClientesController.Embudo.cs",
                "Controllers/ClientesController.ImportarLeads.cs",
                "Controllers/ContabilidadesController.cs",
                "Controllers/DireccionesController.cs",
                "Controllers/DocumentosController.cs",
                "Controllers/EnvioDocumentosCorreoController.cs",
                "Controllers/EnviosAgenciasController.cs",
                "Controllers/EnviosAgenciasController.GestionEnTransito.cs",
                "Controllers/EtiquetasImpresorasController.cs",
                "Controllers/EtiquetasProductoController.cs",
                "Controllers/FacturacionRutasController.cs",
                "Controllers/FacturasAmazonController.cs",
                "Controllers/FacturasController.cs",
                "Controllers/LecturasAlmacenController.cs",
                "Controllers/MuestrasController.cs",
                "Controllers/NotificacionesController.cs",
                "Controllers/OfertasAutorizadasController.cs",
                "Controllers/PagosController.cs",
                "Controllers/ParametrosUsuarioController.cs",
                "Controllers/PedidosClienteController.cs",
                "Controllers/PedidosVentaController.cs",
                "Controllers/PreContabilidadesController.cs",
                "Controllers/ProductosCodigosBarrasController.cs",
                "Controllers/ProductosController.cs",
                "Controllers/RecepcionesController.cs",
                "Controllers/RemesasController.cs",
                "Controllers/SugerenciasProductosController.cs",
                "Controllers/TraspasosController.cs",
                "Controllers/UbicacionesController.cs",
                "Infraestructure/PreparacionAlmacen/BultosReposicion.cs",
        };

        private static readonly Regex BEGIN_TRANSACTION = new Regex(@"\.Database\s*\.\s*BeginTransaction\s*\(");
        private static readonly Regex VARIABLE_CATCH = new Regex(@"catch\s*\(\s*[\w\.]*Exception\s+(\w+)\s*\)");
        private static readonly Regex COMENTARIO = new Regex(@"//[^\r\n]*");

        private static Dictionary<string, string> codigo;

        /// <summary>Todos los .cs de NestoAPI (sin bin ni obj), por ruta relativa con «/», sin comentarios «//». Se lee una vez.</summary>
        private static Dictionary<string, string> Codigo()
        {
            if (codigo != null)
            {
                return codigo;
            }
            string carpeta = null;
            for (DirectoryInfo d = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory); d != null; d = d.Parent)
            {
                if (File.Exists(Path.Combine(d.FullName, "NestoAPI.sln")))
                {
                    carpeta = Path.Combine(d.FullName, "NestoAPI");
                    break;
                }
            }
            if (carpeta == null || !Directory.Exists(carpeta))
            {
                Assert.Inconclusive("No se encuentra el código fuente de NestoAPI.");
            }
            string raiz = Path.GetFullPath(carpeta).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            codigo = Directory.GetFiles(carpeta, "*.cs", SearchOption.AllDirectories)
                .Select(f => Path.GetFullPath(f))
                .Select(f => new { Ruta = f.Substring(raiz.Length).Replace(Path.DirectorySeparatorChar, '/'), Fichero = f })
                .Where(x => !x.Ruta.Split('/').Any(p => p.Equals("bin", StringComparison.OrdinalIgnoreCase) || p.Equals("obj", StringComparison.OrdinalIgnoreCase)))
                .ToDictionary(x => x.Ruta, x => COMENTARIO.Replace(File.ReadAllText(x.Fichero), string.Empty), StringComparer.OrdinalIgnoreCase);
            return codigo;
        }

        internal static bool AbreSuTransaccion(string texto) => BEGIN_TRANSACTION.IsMatch(texto);

        internal static bool DevuelveElMensajeDeLaExcepcion(string texto)
        {
            foreach (string variable in VARIABLE_CATCH.Matches(texto).Cast<Match>().Select(m => m.Groups[1].Value).Distinct())
            {
                string mensaje = Regex.Escape(variable) + @"(\s*\.\s*InnerException\s*\??)*\s*\.\s*Message\b";
                if (Regex.IsMatch(texto, @"BadRequest\s*\(\s*" + mensaje) || Regex.IsMatch(texto, @"HttpStatusCode\.BadRequest\s*,\s*" + mensaje))
                {
                    return true;
                }
            }
            return false;
        }

        private static void Comprobar(string[] baseCongelada, Func<string, bool> cumple, string queHacer, string que, params string[] exentos)
        {
            List<string> ahora = Codigo().Where(c => !exentos.Contains(c.Key, StringComparer.OrdinalIgnoreCase) && cumple(c.Value))
                .Select(c => c.Key).OrderBy(k => k, StringComparer.OrdinalIgnoreCase).ToList();
            var lista = new HashSet<string>(baseCongelada, StringComparer.OrdinalIgnoreCase);
            List<string> nuevos = ahora.Where(f => !lista.Contains(f)).ToList();
            List<string> yaNo = baseCongelada.Where(f => !ahora.Contains(f, StringComparer.OrdinalIgnoreCase)).ToList();

            Assert.AreEqual(0, nuevos.Count, $"Fichero(s) nuevo(s) que {que}: {string.Join(", ", nuevos)}. {queHacer}");
            Assert.AreEqual(0, yaNo.Count, $"¡Bien! Ya no {que}: {string.Join(", ", yaNo)}. Quítelo(s) de la lista congelada de este test para que no vuelva a pasar.");
        }

        [TestMethod]
        public void Trinquete_NadieNuevoAbreSuPropiaTransaccion()
        {
            Comprobar(BASE_BEGIN_TRANSACTION, AbreSuTransaccion,
                "En vez de Database.BeginTransaction, use UnidadDeTrabajo.TodoONadaAsync(db, \"operación\", cuerpo, postcondicion) " +
                "(Infraestructure/UnidadDeTrabajo.cs): se une a la transacción que ya haya, deshace todo ante cualquier error, lo deja en ELMAH y " +
                "solo lanza los efectos (SignalR, Hangfire, correos) con AlConfirmar después de confirmar. Ver docs/claude/plataforma-avisos.md.",
                "abre su propia transacción con Database.BeginTransaction", NUCLEO);
        }

        [TestMethod]
        public void Trinquete_NadieNuevoDevuelveElMensajeDeLaExcepcionTalCual()
        {
            Comprobar(BASE_BADREQUEST_EX_MESSAGE, DevuelveElMensajeDeLaExcepcion,
                "No devuelva BadRequest(ex.Message): para lo que es culpa del usuario, una regla que diga el motivo DE USTED (400 con un mensaje " +
                "pensado) antes de escribir nada; para lo inesperado, deje el error en ELMAH (ElmahHelper.Log) y devuelva un 500/503 de usted. Si " +
                "la operación escribe, hágala con UnidadDeTrabajo.TodoONadaAsync para que no quede nada a medias.",
                "devuelve el mensaje de la excepción tal cual en un 400");
        }

        [TestMethod]
        public void ListasCongeladas_SinRepetidosNiRutasAbsolutas()
        {
            foreach (string[] lista in new[] { BASE_BEGIN_TRANSACTION, BASE_BADREQUEST_EX_MESSAGE })
            {
                Assert.AreEqual(lista.Length, lista.Distinct(StringComparer.OrdinalIgnoreCase).Count());
                Assert.IsTrue(lista.All(f => !f.Contains(":") && !f.Contains("\\") && !f.StartsWith("/") && f.EndsWith(".cs")));
            }
        }

        [DataTestMethod]
        [DataRow("using (var t = db.Database.BeginTransaction())", true)]
        [DataRow("using (var t = _db.Database\r\n    .BeginTransaction(IsolationLevel.Serializable))", true)]
        [DataRow("// db.Database.BeginTransaction() en un comentario", false)]
        [DataRow("db.Database.CurrentTransaction", false)]
        public void Patron_BeginTransaction(string texto, bool cumple)
        {
            Assert.AreEqual(cumple, AbreSuTransaccion(COMENTARIO.Replace(texto, string.Empty)));
        }

        [DataTestMethod]
        [DataRow("catch (Exception ex) { return BadRequest(ex.Message); }", true)]
        [DataRow("catch (DbUpdateException e)\n{\n    return BadRequest(e.InnerException?.InnerException.Message);\n}", true)]
        [DataRow("catch (Exception ex) { return Content(HttpStatusCode.BadRequest, ex.Message); }", true)]
        [DataRow("catch (Exception ex) { ElmahHelper.Log(ex); return BadRequest(MENSAJE); }", false)]
        [DataRow("return BadRequest(resultado.Message);", false)]
        public void Patron_BadRequestConElMensajeDeLaExcepcion(string texto, bool cumple)
        {
            Assert.AreEqual(cumple, DevuelveElMensajeDeLaExcepcion(texto));
        }
    }
}
