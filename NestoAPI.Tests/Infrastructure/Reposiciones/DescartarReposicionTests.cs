using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Controllers;
using NestoAPI.Infraestructure.Exceptions;
using NestoAPI.Infraestructure.Reposiciones;
using NestoAPI.Infraestructure.Ubicaciones;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Claims;
using System.Security.Principal;
using System.Threading.Tasks;
using System.Web.Http;
using System.Web.Http.Results;

namespace NestoAPI.Tests.Infrastructure.Reposiciones
{
    /// <summary>
    /// 02/12/26 (Carlos): descartar una reposición en preparación. Caso real: la especial de Alcobendas a Algete (169 líneas) que la
    /// tienda dejó para otro día y que, mientras existió, no dejaba hacer la puntual; hubo que borrarla con un script.
    /// </summary>
    [TestClass]
    public class DescartarReposicionTests
    {
        private static readonly DateTime AHORA = new DateTime(2026, 12, 2, 10, 15, 0);

        private RepositorioDescarteEnMemoria repositorio;
        private IUbicacionesReposicion huecos;
        private IUbicacionesReposicion huecosAlgete;

        [TestInitialize]
        public void Inicializar()
        {
            repositorio = new RepositorioDescarteEnMemoria();
            huecos = new SinControlUbicaciones();
            huecosAlgete = A.Fake<IUbicacionesReposicion>();
        }

        private ServicioPreparacionReposicion Servicio()
        {
            var almacenes = new Dictionary<string, string> { ["Paloma"] = "ALC", ["Patricia"] = "REI" };
            return new ServicioPreparacionReposicion(repositorio,
                (e, o, d, c) => Task.FromResult(new List<LineaPropuestaReposicionDTO>()),
                (origen, control) => control ? huecosAlgete : huecos,
                (empresa, usuario) => almacenes.TryGetValue(usuario, out string a) ? a : null,
                () => AHORA);
        }

        private static IPrincipal Usuario(string nombre, params string[] grupos)
        {
            var claims = new List<Claim> { new Claim(ClaimTypes.Name, nombre) };
            claims.AddRange(grupos.Select(g => new Claim(ClaimTypes.Role, "NUEVAVISION\\" + g)));
            return new ClaimsPrincipal(new ClaimsIdentity(claims, "prueba"));
        }

        private static IPrincipal Paloma => Usuario("NUEVAVISION\\Paloma", "Tiendas");
        private static IPrincipal Patricia => Usuario("NUEVAVISION\\Patricia", "Tiendas");
        private static IPrincipal Carlos => Usuario("NUEVAVISION\\Carlos", "Informática");
        private static IPrincipal Andre => Usuario("Andre", "Almacén");

        private void ConLineas(int cuantas, int cantidad = 2, int aCero = 0)
        {
            for (int i = 0; i < cuantas; i++)
            {
                repositorio.Lineas.Add(new FilaReposicionEnPreparacion
                {
                    NumeroOrden = 561480000 + i,
                    Producto = (40000 + i).ToString(),
                    Nombre = "Esmalte " + i,
                    Cantidad = i < aCero ? 0 : cantidad,
                    Almacen = "ALG",
                    Fecha = new DateTime(2026, 12, 2),
                    Usuario = "NUEVAVISION\\Carlos"
                });
            }
        }

        private static PeticionDescartarReposicionDTO Peticion(bool confirmar = false, int productosLeidos = 0, int unidadesLeidas = 0, string motivo = "La tienda la deja para otro día")
            => new PeticionDescartarReposicionDTO { Motivo = motivo, ConfirmarAMedias = confirmar, ProductosLeidos = productosLeidos, UnidadesLeidas = unidadesLeidas };

        // ------------------------------------------------------------ LA REGLA

        [TestMethod]
        public void Regla_SinLeerNiBajar_NoEstaAMedias()
        {
            EvaluacionDescarteReposicion e = ReglaDescartarReposicion.Evaluar(new[] { Fila(3), Fila(1) }, 0, 0);

            Assert.IsFalse(e.AMedias);
            Assert.IsNull(e.Resumen);
            Assert.AreEqual(2, e.Lineas);
            Assert.AreEqual(4, e.Unidades);
        }

        [TestMethod]
        public void Regla_LaPantallaMandaLoLeido_EstaAMediasConElResumen()
        {
            List<FilaReposicionEnPreparacion> filas = Enumerable.Range(0, 169).Select(i => Fila(2)).ToList();

            EvaluacionDescarteReposicion e = ReglaDescartarReposicion.Evaluar(filas, 12, 37);

            Assert.IsTrue(e.AMedias);
            Assert.AreEqual("Tiene 12 de 169 productos ya leídos (37 unidades).", e.Resumen);
            Assert.AreEqual("Esta reposición está a medio preparar: tiene 12 de 169 productos ya leídos (37 unidades). " +
                "Si la descarta, se pierde lo leído. Confírmelo expresamente.", ReglaDescartarReposicion.MensajeAMedias(e));
        }

        [TestMethod]
        public void Regla_CualquierValorLeidoMayorQueCero_EstaAMedias()
        {
            Assert.AreEqual("Tiene 1 unidad ya leída.", ReglaDescartarReposicion.Evaluar(new[] { Fila(2) }, 0, 1).Resumen);
            Assert.AreEqual("Tiene 5 unidades ya leídas.", ReglaDescartarReposicion.Evaluar(new[] { Fila(2) }, 0, 5).Resumen);
            Assert.AreEqual("Tiene 1 de 1 productos ya leídos.", ReglaDescartarReposicion.Evaluar(new[] { Fila(2) }, 1, 0).Resumen);
        }

        [TestMethod]
        public void Regla_LineasBajadasACero_EstaAMediasAunqueLaPantallaNoMandeNada()
        {
            EvaluacionDescarteReposicion e = ReglaDescartarReposicion.Evaluar(new[] { Fila(0), Fila(2), Fila(2) }, 0, 0);

            Assert.IsTrue(e.AMedias);
            Assert.AreEqual(1, e.LineasBajadas);
            Assert.AreEqual("1 de 3 líneas ya está bajada a 0.", e.Resumen);
            StringAssert.Contains(ReglaDescartarReposicion.MensajeAMedias(e), "se pierde lo ya preparado");
        }

        [TestMethod]
        public void Regla_LeidoYBajadas_SeJuntanLasDos()
        {
            EvaluacionDescarteReposicion e = ReglaDescartarReposicion.Evaluar(new[] { Fila(0), Fila(0), Fila(2) }, 1, 2);

            Assert.AreEqual("Tiene 1 de 3 productos ya leídos (2 unidades) y 2 de 3 líneas ya están bajadas a 0.", e.Resumen);
        }

        [TestMethod]
        public void Regla_TextoOmitida_NoPasaDeLaColumna()
        {
            string texto = ReglaDescartarReposicion.TextoOmitida("Paloma", AHORA, new string('x', 600));

            Assert.AreEqual(ReglaDescartarReposicion.LARGO_OMITIDA, texto.Length);
            StringAssert.StartsWith(texto, "Descartada por Paloma el 02/12 10:15: ");
        }

        private static FilaReposicionEnPreparacion Fila(int cantidad) => new FilaReposicionEnPreparacion
        {
            NumeroOrden = 1, Producto = "1", Cantidad = cantidad, Almacen = "ALG", Fecha = new DateTime(2026, 12, 2)
        };

        // ------------------------------------------------------------ SQL

        [TestMethod]
        public void Sql_BorrarUsaExactamenteElFiltroDeLasLineasEnPreparacion()
        {
            string lectura = RepositorioPreparacionReposicionSql.SQL_LINEAS_EN_PREPARACION;
            string where = lectura.Substring(lectura.IndexOf("WHERE p.", StringComparison.Ordinal));
            where = where.Substring(0, where.IndexOf("ORDER BY", StringComparison.Ordinal)).Trim();

            StringAssert.EndsWith(RepositorioPreparacionReposicionSql.SQL_BORRAR_EN_PREPARACION.Trim(), where);
            StringAssert.Contains(where, "ISNULL(p.[NºTraspaso], 0) = 0");
        }

        [TestMethod]
        public void Sql_CerrarCabeceras_SoloLasAbiertasDeLaRutaYConOmitida()
        {
            string sql = RepositorioPreparacionReposicionSql.SQL_CERRAR_CABECERAS_ABIERTAS;

            StringAssert.Contains(sql, "SET Omitida = @motivo");
            StringAssert.Contains(sql, "NumTraspaso IS NULL AND FechaPreparada IS NULL");
            StringAssert.Contains(sql, "Omitida IS NULL AND FechaCreacion >= @desde");
        }

        // ------------------------------------------------------------ Servicio

        [TestMethod]
        public async Task Descartar_CasoAlcobendas_BorraLasLineasCierraLaCabeceraYDejaRastro()
        {
            ConLineas(169);

            ResultadoDescartarReposicionDTO r = await Servicio().Descartar("1", "alc", Peticion(), Paloma);

            Assert.AreEqual(169, r.LineasBorradas);
            Assert.AreEqual(338, r.Unidades);
            Assert.AreEqual("ALG", r.Destino);
            Assert.IsFalse(r.AMedias);
            Assert.AreEqual(1, r.CabecerasCerradas);
            Assert.AreEqual("Reposición de Alcobendas a Algete descartada: 169 líneas, 338 unidades.", r.Mensaje);
            Assert.AreEqual(0, repositorio.Lineas.Count);
            Assert.AreEqual("1|ALC|ALG|2026-12-02|Descartada por NUEVAVISION\\Paloma el 02/12 10:15: La tienda la deja para otro día",
                repositorio.CabecerasCerradas.Single());
            (string tabla, string anterior, string nuevo, string usuario) = repositorio.Modificaciones.Single();
            Assert.AreEqual("ReposicionDescartada", tabla);
            Assert.AreEqual("Reposicion ALC->ALG 2026-12-02 10:15", anterior);
            Assert.AreEqual("NUEVAVISION\\Paloma", usuario);
            StringAssert.Contains(nuevo, "\"Motivo\":\"La tienda la deja para otro día\"");
            StringAssert.Contains(nuevo, "\"Lineas\":169");
            StringAssert.Contains(nuevo, "{\"Producto\":\"40000\",\"Cantidad\":2,\"Destino\":\"ALG\"}");
            Assert.IsTrue(repositorio.EnTransaccionUsada);
        }

        [TestMethod]
        public async Task Descartar_SinMotivo_400YNoBorraNada()
        {
            ConLineas(3);

            var ex = await Assert.ThrowsExceptionAsync<NestoBusinessException>(() => Servicio().Descartar("1", "ALC", Peticion(motivo: "  "), Paloma));

            Assert.AreNotEqual(HttpStatusCode.Conflict, ex.StatusCode);
            StringAssert.Contains(ex.Message, "motivo es obligatorio");
            Assert.AreEqual(3, repositorio.Lineas.Count);
        }

        [TestMethod]
        public async Task Descartar_OtraTienda_403()
        {
            ConLineas(3);

            await Assert.ThrowsExceptionAsync<UnauthorizedAccessException>(() => Servicio().Descartar("1", "ALC", Peticion(), Patricia));

            Assert.AreEqual(3, repositorio.Lineas.Count);
        }

        [TestMethod]
        public async Task Descartar_InformaticaYAlmacen_Pueden()
        {
            ConLineas(2);
            await Servicio().Descartar("1", "ALC", Peticion(), Carlos);
            ConLineas(2);
            await Servicio().Descartar("1", "ALC", Peticion(), Andre);

            Assert.AreEqual(2, repositorio.Modificaciones.Count);
        }

        [TestMethod]
        public async Task PuedeDescartar_LaTiendaAlmacenEInformaticaSi_OtraTiendaNo()
        {
            ServicioPreparacionReposicion servicio = Servicio();

            Assert.IsTrue(await servicio.PuedeDescartar(Paloma, "1", "ALC"));
            Assert.IsTrue(await servicio.PuedeDescartar(Andre, "1", "ALC"));
            Assert.IsTrue(await servicio.PuedeDescartar(Carlos, "1", "ALC"));
            Assert.IsFalse(await servicio.PuedeDescartar(Patricia, "1", "ALC"));
            Assert.IsFalse(await servicio.PuedeDescartar(Paloma, "1", "ALG"));
        }

        [TestMethod]
        public async Task Descartar_SinNingunaEnPreparacion_404()
        {
            var ex = await Assert.ThrowsExceptionAsync<NestoBusinessException>(() => Servicio().Descartar("1", "ALC", Peticion(), Paloma));

            Assert.AreEqual(HttpStatusCode.NotFound, ex.StatusCode);
            Assert.AreEqual(0, repositorio.Modificaciones.Count);
        }

        [TestMethod]
        public async Task Descartar_AMediasSinConfirmar_409YNoBorraNada()
        {
            ConLineas(169);

            var ex = await Assert.ThrowsExceptionAsync<ReposicionAMediasException>(() =>
                Servicio().Descartar("1", "ALC", Peticion(productosLeidos: 12, unidadesLeidas: 37), Paloma));

            Assert.AreEqual(HttpStatusCode.Conflict, ex.StatusCode);
            Assert.AreEqual("REPOSICION_A_MEDIAS", ex.Conflicto.Codigo);
            Assert.AreEqual("Tiene 12 de 169 productos ya leídos (37 unidades).", ex.Conflicto.Resumen);
            StringAssert.Contains(ex.Conflicto.Message, "Confírmelo expresamente.");
            Assert.AreEqual(169, repositorio.Lineas.Count);
            Assert.AreEqual(0, repositorio.CabecerasCerradas.Count);
            Assert.AreEqual(0, repositorio.Modificaciones.Count);
        }

        [TestMethod]
        public async Task Descartar_ConLineasBajadasYSinConfirmar_409AunqueLaPantallaNoMandeLeidas()
        {
            ConLineas(5, aCero: 2);

            var ex = await Assert.ThrowsExceptionAsync<ReposicionAMediasException>(() => Servicio().Descartar("1", "ALC", Peticion(), Paloma));

            Assert.AreEqual(2, ex.Conflicto.LineasBajadas);
            Assert.AreEqual(5, repositorio.Lineas.Count);
        }

        [TestMethod]
        public async Task Descartar_AMediasConfirmada_BorraYLoApuntaEnElRastro()
        {
            ConLineas(169);

            ResultadoDescartarReposicionDTO r = await Servicio().Descartar("1", "ALC", Peticion(confirmar: true, productosLeidos: 12, unidadesLeidas: 37), Paloma);

            Assert.IsTrue(r.AMedias);
            Assert.AreEqual("Tiene 12 de 169 productos ya leídos (37 unidades).", r.ResumenAMedias);
            Assert.AreEqual(0, repositorio.Lineas.Count);
            string nuevo = repositorio.Modificaciones.Single().Nuevo;
            StringAssert.Contains(nuevo, "\"AMedias\":true");
            StringAssert.Contains(nuevo, "\"ConfirmadaAMedias\":true");
        }

        [TestMethod]
        public async Task Descartar_SiCambiaMientrasTanto_409YNoApuntaNada()
        {
            ConLineas(3);
            repositorio.BorradasDeMas = 1; // el job le ha sumado una línea entre la lectura y el borrado

            var ex = await Assert.ThrowsExceptionAsync<NestoBusinessException>(() => Servicio().Descartar("1", "ALC", Peticion(), Paloma));

            Assert.AreEqual(HttpStatusCode.Conflict, ex.StatusCode);
            Assert.AreEqual(0, repositorio.Modificaciones.Count);
        }

        [TestMethod]
        public async Task Descartar_OrigenConUbicaciones_DevuelveLoReservadoAlHueco()
        {
            ConLineas(2, cantidad: 4);
            foreach (FilaReposicionEnPreparacion f in repositorio.Lineas)
            {
                f.Almacen = "ALC";
            }

            await Servicio().Descartar("1", "ALG", Peticion(), Andre);

            A.CallTo(() => huecosAlgete.DevolverSobrante("1", "ALG", 561480000, "40000", 0, A<string>._)).MustHaveHappenedOnceExactly();
            A.CallTo(() => huecosAlgete.DevolverSobrante("1", "ALG", 561480001, "40001", 0, A<string>._)).MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public async Task LeerEnPreparacion_ConLineasBajadas_AMediasConSuResumen()
        {
            ConLineas(3, aCero: 1);

            ReposicionEnPreparacionDTO r = await Servicio().LeerEnPreparacion("1", "ALC");

            Assert.IsTrue(r.AMedias);
            Assert.AreEqual("1 de 3 líneas ya está bajada a 0.", r.ResumenAMedias);
        }

        // ------------------------------------------------------------ Controlador

        private static ReposicionesController Controlador(IServicioPreparacionReposicion servicio, IPrincipal usuario)
        {
            return new ReposicionesController(null, servicio)
            {
                Request = new HttpRequestMessage(),
                Configuration = new HttpConfiguration(),
                User = usuario
            };
        }

        [TestMethod]
        public async Task Controlador_AMedias_409ConElCodigo()
        {
            IServicioPreparacionReposicion servicio = A.Fake<IServicioPreparacionReposicion>();
            var conflicto = new ConflictoReposicionAMediasDTO { Message = "Esta reposición está a medio preparar…", Resumen = "Tiene 1 de 2 productos ya leídos." };
            A.CallTo(() => servicio.Descartar("1", "ALC", A<PeticionDescartarReposicionDTO>._, A<IPrincipal>._))
                .ThrowsAsync(new ReposicionAMediasException(conflicto));

            IHttpActionResult resultado = await Controlador(servicio, Paloma).DeleteEnPreparacion("ALC", Peticion(productosLeidos: 1));

            var contenido = resultado as NegotiatedContentResult<ConflictoReposicionAMediasDTO>;
            Assert.IsNotNull(contenido);
            Assert.AreEqual(HttpStatusCode.Conflict, contenido.StatusCode);
            Assert.AreEqual("REPOSICION_A_MEDIAS", contenido.Content.Codigo);
        }

        [TestMethod]
        public async Task Controlador_SinPermiso_403()
        {
            IServicioPreparacionReposicion servicio = A.Fake<IServicioPreparacionReposicion>();
            A.CallTo(() => servicio.Descartar(A<string>._, A<string>._, A<PeticionDescartarReposicionDTO>._, A<IPrincipal>._))
                .ThrowsAsync(new UnauthorizedAccessException("No."));

            IHttpActionResult resultado = await Controlador(servicio, Patricia).DeleteEnPreparacion("ALC", Peticion());
            HttpResponseMessage respuesta = await resultado.ExecuteAsync(default);

            Assert.AreEqual(HttpStatusCode.Forbidden, respuesta.StatusCode);
        }

        [TestMethod]
        public async Task Controlador_Descartada_200YSinCuerpoUsaPeticionVacia()
        {
            IServicioPreparacionReposicion servicio = A.Fake<IServicioPreparacionReposicion>();
            A.CallTo(() => servicio.Descartar("1", "ALC", A<PeticionDescartarReposicionDTO>.That.IsNotNull(), A<IPrincipal>._))
                .Returns(new ResultadoDescartarReposicionDTO { Origen = "ALC", LineasBorradas = 3 });

            IHttpActionResult resultado = await Controlador(servicio, Paloma).DeleteEnPreparacion("ALC", null);

            Assert.AreEqual(3, ((OkNegotiatedContentResult<ResultadoDescartarReposicionDTO>)resultado).Content.LineasBorradas);
        }

        [TestMethod]
        public async Task Controlador_GetEnPreparacion_LlevaPuedeDescartar()
        {
            IServicioPreparacionReposicion servicio = A.Fake<IServicioPreparacionReposicion>();
            A.CallTo(() => servicio.LeerEnPreparacion("1", "ALC")).Returns(new ReposicionEnPreparacionDTO { Empresa = "1", Origen = "ALC" });
            A.CallTo(() => servicio.PuedeDescartar(A<IPrincipal>._, "1", "ALC")).Returns(true);

            IHttpActionResult resultado = await Controlador(servicio, Paloma).GetEnPreparacion("ALC");

            Assert.IsTrue(((OkNegotiatedContentResult<ReposicionEnPreparacionDTO>)resultado).Content.PuedeDescartar);
        }

        // ------------------------------------------------------------ Repositorio de memoria

        private class RepositorioDescarteEnMemoria : IRepositorioPreparacionReposicion, IRepositorioDescartarReposicion
        {
            public readonly List<FilaReposicionEnPreparacion> Lineas = new List<FilaReposicionEnPreparacion>();
            public readonly List<string> CabecerasCerradas = new List<string>();
            public readonly List<(string Tabla, string Anterior, string Nuevo, string Usuario)> Modificaciones = new List<(string, string, string, string)>();
            public int BorradasDeMas;
            public bool EnTransaccionUsada;

            private readonly Dictionary<string, DatosAlmacenReposicion> almacenes = new Dictionary<string, DatosAlmacenReposicion>
            {
                ["ALG"] = new DatosAlmacenReposicion { Numero = "ALG", ControlUbicaciones = true, DiarioEntradaRep = "PendRepo2", DiarioSalidaRep = "General" },
                ["REI"] = new DatosAlmacenReposicion { Numero = "REI", ControlUbicaciones = false, DiarioEntradaRep = "PendRepo", DiarioSalidaRep = "Repo2" },
                ["ALC"] = new DatosAlmacenReposicion { Numero = "ALC", ControlUbicaciones = false, DiarioEntradaRep = "RepoAlgAlc", DiarioSalidaRep = "RepoAlcAlg" }
            };

            private static readonly Dictionary<string, string> Nombres = new Dictionary<string, string> { ["ALG"] = "Algete", ["REI"] = "Reina", ["ALC"] = "Alcobendas" };

            public Task<DatosAlmacenReposicion> LeerAlmacen(string empresa, string almacen)
                => Task.FromResult(almacenes.TryGetValue(almacen, out DatosAlmacenReposicion d) ? d : null);

            public Task<string> LeerNombreAlmacen(string empresa, string almacen)
                => Task.FromResult(almacen != null && Nombres.TryGetValue(almacen, out string n) ? n : null);

            public Task<List<FilaReposicionEnPreparacion>> LeerLineasEnPreparacion(string empresa, string diario, string origen)
                => Task.FromResult(Lineas.Where(l => l.Almacen != origen).ToList());

            public Task<int> BorrarLineasEnPreparacion(string empresa, string diario, string origen)
            {
                int borradas = Lineas.RemoveAll(l => l.Almacen != origen);
                return Task.FromResult(borradas + BorradasDeMas);
            }

            public Task<int> CerrarCabecerasAbiertas(string empresa, string origen, string destino, DateTime desde, string motivo)
            {
                CabecerasCerradas.Add($"{empresa}|{origen}|{destino}|{desde:yyyy-MM-dd}|{motivo}");
                return Task.FromResult(1);
            }

            private readonly List<(string, string, string, string)> pendientes = new List<(string, string, string, string)>();

            public Task ApuntarModificacion(string tabla, string anterior, string nuevo, string usuario)
            {
                pendientes.Add((tabla, anterior, nuevo, usuario));
                return Task.CompletedTask;
            }

            public async Task<T> EnTransaccion<T>(Func<Task<T>> trabajo)
            {
                EnTransaccionUsada = true;
                List<FilaReposicionEnPreparacion> copia = Lineas.ToList();
                int cabeceras = CabecerasCerradas.Count;
                pendientes.Clear();
                try
                {
                    T resultado = await trabajo().ConfigureAwait(false);
                    Modificaciones.AddRange(pendientes);
                    return resultado;
                }
                catch
                {
                    Lineas.Clear();
                    Lineas.AddRange(copia);
                    CabecerasCerradas.RemoveRange(cabeceras, CabecerasCerradas.Count - cabeceras);
                    throw;
                }
            }

            public Task<bool> HayInventarioEnCurso(string empresa, string almacen) => Task.FromResult(false);
            public Task<int> ContarLineasDeOtroAlmacen(string empresa, string diario, string destino, bool soloSinTraspaso) => throw new NotImplementedException();
            public Task<int> InsertarLineaPreparacion(string empresa, string diario, string origen, string destino, string producto, int cantidad,
                DateTime fecha, string texto, string vendedor, string usuario) => throw new NotImplementedException();
            public Task<int> CambiarCantidad(string empresa, string diario, int numeroOrden, int cantidad) => throw new NotImplementedException();
            public Task<int> SumarCantidad(string empresa, string diario, int numeroOrden, int unidades) => throw new NotImplementedException();
            public Task<int> BorrarLineasACero(string empresa, string diario, string destino) => throw new NotImplementedException();
            public Task<int> AsignarTraspaso(string empresa, string diario, string destino, int numeroTraspaso, DateTime fecha) => throw new NotImplementedException();
            public Task<int> ActualizarPedidosEspeciales(string empresa, string diario, string destino) => throw new NotImplementedException();
            public Task<int> InsertarSalida(string empresa, string diario, string origen, string destino, DateTime fecha, string usuario) => throw new NotImplementedException();
            public Task<int> MoverEntradaADiario(string empresa, string diario, string destino, string diarioEntrada) => throw new NotImplementedException();
            public Task Contabilizar(string empresa, string diario, string usuario) => throw new NotImplementedException();
            public Task<int> MarcarRestoEstado1(string empresa, string diario) => throw new NotImplementedException();
            public Task<int> NuevoNumeroTraspaso() => throw new NotImplementedException();
            public Task<List<FilaTraspasoReposicion>> LeerTraspaso(string empresa, int numeroTraspaso) => throw new NotImplementedException();
            public Task<bool> TraspasoContabilizado(string empresa, int numeroTraspaso) => throw new NotImplementedException();
            public Task<int> ContarLecturas(string empresa, int numeroTraspaso) => throw new NotImplementedException();
            public Task<int> BorrarTraspaso(string empresa, int numeroTraspaso) => throw new NotImplementedException();
            public Task<int> QuitarTraspasoDePedidosEspeciales(int numeroTraspaso) => throw new NotImplementedException();
            public Task<List<NestoAPI.Infraestructure.Inventarios.FilaInventarioSinContabilizar>> LeerInventarioPendiente(IEnumerable<string> almacenes)
                => throw new NotImplementedException();
        }
    }
}
