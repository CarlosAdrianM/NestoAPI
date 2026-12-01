using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Infraestructure.Exceptions;
using NestoAPI.Infraestructure.PreparacionAlmacen;
using NestoAPI.Models.PreparacionAlmacen;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Security.Claims;
using System.Security.Principal;
using System.Threading.Tasks;

namespace NestoAPI.Tests.Infrastructure.PreparacionAlmacen
{
    // NestoAPI#645 corte 2 (decisión 4 de Carlos, 15/10/26): Paloma metió los dos productos de la reposición PUNTUAL dentro de la caja de la
    // AUTOMÁTICA (ALC→ALG) y Andre se equivocó al darla de entrada en Algete. Al recibir, un producto que no es de la reposición que se recibe
    // pero sí de otra pendiente del mismo origen: «Este producto es de la reposición puntual 81011; ¿lo cuento en esa?».
    [TestClass]
    public class OtraReposicionRecepcionTests
    {
        private const string AUTOMATICA = "81010";
        private const int PUNTUAL = 81011;

        private static IPrincipal Usuario(string nombre) => new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim(ClaimTypes.Name, nombre) }, "prueba"));
        private static readonly IPrincipal ANDRE = Usuario("NUEVAVISION\\Andre");

        private static CandidataOtraReposicion Candidata(int traspaso, string producto, int enviado, int leido = 0, string herramienta = "Puntual", int dia = 30) =>
            new CandidataOtraReposicion
            {
                Traspaso = traspaso, Producto = producto, Origen = "ALC", Destino = "ALG", Enviado = enviado, LeidoEnCurso = leido,
                Herramienta = herramienta, Fecha = new DateTime(2026, 11, dia, 10, 0, 0)
            };

        // ---------- LA REGLA: qué otra reposición ----------

        [TestMethod]
        public void Elegir_VariasConElProducto_LaMasAntiguaConPendiente()
        {
            var candidatas = new[]
            {
                Candidata(81020, "41899", 1, dia: 30),
                Candidata(81011, "41899", 2, dia: 29),
                Candidata(81005, "41899", 1, leido: 1, dia: 28), // ya leído entero en su recepción: no
                Candidata(81001, "17404", 5, dia: 27) // otro producto
            };

            CandidataOtraReposicion elegida = ReglaOtraReposicion.Elegir(candidatas, " 41899 ");

            Assert.AreEqual(81011, elegida.Traspaso);
            Assert.AreEqual(2, ReglaOtraReposicion.Pendiente(elegida));
        }

        [TestMethod]
        public void Elegir_AMismaFecha_ElTraspasoMenor()
        {
            Assert.AreEqual(81011, ReglaOtraReposicion.Elegir(new[] { Candidata(81012, "41899", 1), Candidata(81011, "41899", 1) }, "41899").Traspaso);
        }

        [TestMethod]
        public void Elegir_SinCandidataConPendiente_Null()
        {
            Assert.IsNull(ReglaOtraReposicion.Elegir(new[] { Candidata(81011, "41899", 2, leido: 2) }, "41899"));
            Assert.IsNull(ReglaOtraReposicion.Elegir(new CandidataOtraReposicion[0], "41899"));
            Assert.IsNull(ReglaOtraReposicion.Elegir(null, "41899"));
            Assert.IsNull(ReglaOtraReposicion.Elegir(new[] { Candidata(81011, "41899", 2) }, null));
        }

        [TestMethod]
        public void Texto_SegunElTipo()
        {
            Assert.AreEqual("Este producto es de la reposición puntual 81011; ¿lo cuento en esa?", ReglaOtraReposicion.Texto(ReglaOtraReposicion.Tipo("Puntual"), PUNTUAL));
            Assert.AreEqual("Este producto es de la reposición automática 81010; ¿lo cuento en esa?", ReglaOtraReposicion.Texto(ReglaOtraReposicion.Tipo("Automatico "), 81010));
            Assert.AreEqual("Este producto es de la reposición 81009; ¿lo cuento en esa?", ReglaOtraReposicion.Texto(ReglaOtraReposicion.Tipo(null), 81009));
        }

        [TestMethod]
        public void Construir_TodoElContrato()
        {
            Guid id = Guid.NewGuid();
            OtraReposicionDTO dto = ReglaOtraReposicion.Construir(Candidata(PUNTUAL, "41899 ", 3, leido: 1), id);

            Assert.AreEqual("81011", dto.Documento);
            Assert.AreEqual("Puntual", dto.Tipo);
            Assert.IsTrue(dto.EsPuntual);
            Assert.AreEqual("ALC", dto.Origen);
            Assert.AreEqual("ALG", dto.Destino);
            Assert.AreEqual("41899", dto.Producto);
            Assert.AreEqual(2, dto.CantidadPendiente);
            Assert.AreEqual(id, dto.IdCliente);
            Assert.AreEqual("Este producto es de la reposición puntual 81011; ¿lo cuento en esa?", dto.Texto);
        }

        // ---------- LA REGLA: mover ----------

        private static LecturaAMover Original(string documento = AUTOMATICA, string estado = "EnCurso", string producto = "41899", int cantidad = 1) => new LecturaAMover
        {
            Id = 7, IdRecepcion = Guid.NewGuid(), Documento = documento, Estado = estado, Producto = producto, Cantidad = cantidad,
            Usuario = "NUEVAVISION\\Andre", Dispositivo = "PDA-03", Fecha = new DateTime(2026, 12, 1, 9, 15, 0)
        };

        private static HttpStatusCode Codigo(Action accion)
        {
            try
            {
                accion();
            }
            catch (NestoBusinessException ex)
            {
                return ex.StatusCode;
            }
            Assert.Fail("Tenía que lanzar");
            return HttpStatusCode.OK;
        }

        [TestMethod]
        public void Decidir_EnCursoYConLoLeido_Mueve()
        {
            Assert.AreEqual(ReglaMoverLectura.Decision.Mover, ReglaMoverLectura.Decidir(Original(), AUTOMATICA, false, 1));
        }

        [TestMethod]
        public void Decidir_Reintento_YaMovidaSinTocarNada_AunqueLaRecepcionSeHayaTerminado()
        {
            Assert.AreEqual(ReglaMoverLectura.Decision.YaMovida, ReglaMoverLectura.Decidir(Original(), AUTOMATICA, true, 0));
            Assert.AreEqual(ReglaMoverLectura.Decision.YaMovida, ReglaMoverLectura.Decidir(Original(estado: "Terminada"), AUTOMATICA, true, 0));
        }

        [TestMethod]
        public void Decidir_LosNoes()
        {
            Assert.AreEqual(HttpStatusCode.NotFound, Codigo(() => ReglaMoverLectura.Decidir(null, AUTOMATICA, false, 0)));
            Assert.AreEqual(HttpStatusCode.BadRequest, Codigo(() => ReglaMoverLectura.Decidir(Original(producto: null), AUTOMATICA, false, 1)), "una etiqueta de bulto no se mueve");
            Assert.AreEqual(HttpStatusCode.BadRequest, Codigo(() => ReglaMoverLectura.Decidir(Original(cantidad: -1), AUTOMATICA, false, 1)), "un apunte que quita no se mueve");
            Assert.AreEqual(HttpStatusCode.Conflict, Codigo(() => ReglaMoverLectura.Decidir(Original(documento: "81020"), AUTOMATICA, false, 1)));
            Assert.AreEqual(HttpStatusCode.Conflict, Codigo(() => ReglaMoverLectura.Decidir(Original(estado: "Descartada"), AUTOMATICA, false, 1)));
            Assert.AreEqual(HttpStatusCode.Conflict, Codigo(() => ReglaMoverLectura.Decidir(Original(), AUTOMATICA, false, 0)), "ya se quitó a mano");
        }

        [TestMethod]
        public void Apuntes_QuitarDeEstaYPonerEnLaOtra_ConIdsDerivadosYEstables()
        {
            Guid id = Guid.NewGuid();
            LecturaAMover original = Original(cantidad: 2);
            DateTime ahora = new DateTime(2026, 12, 1, 9, 20, 0);

            LecturaRecepcionEnCursoNueva quitar = ReglaMoverLectura.Quitar(id, original, "NESTO-RDS", ahora);
            LecturaRecepcionEnCursoNueva poner = ReglaMoverLectura.Poner(id, original);

            Assert.AreEqual(-2, quitar.Cantidad);
            Assert.AreEqual(ahora, quitar.Fecha);
            Assert.AreEqual("NESTO-RDS", quitar.Dispositivo);
            Assert.AreEqual(2, poner.Cantidad);
            Assert.AreEqual(original.Fecha, poner.Fecha, "la lectura es la de entonces");
            Assert.AreEqual("PDA-03", poner.Dispositivo);
            Assert.AreEqual("41899", poner.Producto);
            Assert.AreEqual(ReglaMoverLectura.IdQuitar(id), quitar.IdCliente);
            Assert.AreEqual(ReglaMoverLectura.IdPoner(id), poner.IdCliente);
            Assert.AreEqual(ReglaMoverLectura.IdPoner(id), ReglaMoverLectura.IdPoner(id), "un reintento da el mismo IdCliente: el índice único no lo repite");
            Assert.AreNotEqual(quitar.IdCliente, poner.IdCliente);
            Assert.AreNotEqual(id, poner.IdCliente);
        }

        // ---------- El servicio: aviso en el POST …/Lecturas ----------

        private IOrigenRecepcion reposiciones;
        private IOrigenRecepcion compras;
        private IRepositorioLecturasRecepcion lecturas;
        private IRepositorioOtraReposicion otras;
        private List<(string Tipo, string Documento, object Detalle)> senales;

        [TestInitialize]
        public void Inicializar()
        {
            reposiciones = A.Fake<IOrigenRecepcion>();
            A.CallTo(() => reposiciones.Tipo).Returns("REPO");
            A.CallTo(() => reposiciones.PuedeTerminar(A<IPrincipal>.Ignored, "1", "ALG")).Returns(true);
            compras = A.Fake<IOrigenRecepcion>();
            A.CallTo(() => compras.Tipo).Returns("COMP");
            A.CallTo(() => compras.PuedeTerminar(A<IPrincipal>.Ignored, "1", "ALG")).Returns(true);
            lecturas = A.Fake<IRepositorioLecturasRecepcion>();
            A.CallTo(() => lecturas.TablaExiste()).Returns(true);
            A.CallTo(() => lecturas.Anotar(A<ClaveRecepcionEnCurso>.Ignored, A<string>.Ignored, A<IReadOnlyCollection<LecturaRecepcionEnCursoNueva>>.Ignored))
                .ReturnsLazily((ClaveRecepcionEnCurso c, string u, IReadOnlyCollection<LecturaRecepcionEnCursoNueva> l) => Task.FromResult(l.Select((x, i) =>
                    new FilaLecturaRecepcionEnCurso { Id = i + 1, IdCliente = x.IdCliente, Producto = x.Producto, Cantidad = x.Cantidad, Usuario = u, Fecha = x.Fecha }).ToList()));
            otras = A.Fake<IRepositorioOtraReposicion>();
            senales = new List<(string, string, object)>();
        }

        private ServicioLecturasRecepcion Servicio(bool conOtras = true)
        {
            var servicio = new ServicioLecturasRecepcion(new[] { reposiciones, compras }, lecturas, () => new DateTime(2026, 12, 1, 9, 20, 0), null,
                conOtras ? otras : null);
            servicio.ApuntarCalidad = (tipo, usuario, empresa, documento, detalle) => senales.Add((tipo, documento, detalle));
            return servicio;
        }

        private static LecturaRecepcionEnCursoDTO Lectura(string producto, int cantidad = 1, Guid? id = null) =>
            new LecturaRecepcionEnCursoDTO { IdCliente = id ?? Guid.NewGuid(), Producto = producto, Cantidad = cantidad, Dispositivo = "PDA-03" };

        [TestMethod]
        public async Task Anotar_SinRepositorioDeOtras_ComoHoy()
        {
            LecturasRecepcionEnCursoDTO enCurso = await Servicio(conOtras: false).Anotar("REPO", "1", "ALG", AUTOMATICA, new[] { Lectura("41899") }, ANDRE);

            Assert.IsNull(enCurso.OtraReposicion);
            Assert.AreEqual(1, enCurso.Lecturas.Single().Cantidad, "la lectura se apunta igual (también la del producto ajeno)");
        }

        [TestMethod]
        public async Task Anotar_SinOtraReposicion_NullYLaLecturaApuntada()
        {
            A.CallTo(() => otras.Buscar("1", "ALG", 81010, A<IReadOnlyCollection<string>>.Ignored)).Returns(new List<CandidataOtraReposicion>());

            LecturasRecepcionEnCursoDTO enCurso = await Servicio().Anotar("REPO", "1", "ALG", AUTOMATICA, new[] { Lectura("41899") }, ANDRE);

            Assert.IsNull(enCurso.OtraReposicion);
            Assert.AreEqual("41899", enCurso.Lecturas.Single().Producto);
        }

        [TestMethod]
        public async Task Anotar_ProductoDeOtraPendienteDelMismoOrigen_AvisaConElIdClienteDeEsaLectura()
        {
            Guid id = Guid.NewGuid();
            A.CallTo(() => otras.Buscar("1", "ALG", 81010, A<IReadOnlyCollection<string>>.That.Matches(p => p.Count == 2)))
                .Returns(new List<CandidataOtraReposicion> { Candidata(PUNTUAL, "41899", 1) });

            LecturasRecepcionEnCursoDTO enCurso = await Servicio().Anotar("REPO", "1", "ALG", AUTOMATICA,
                new[] { Lectura("17404"), Lectura("41899", id: id), Lectura("41899", -1) }, ANDRE);

            Assert.IsNotNull(enCurso.OtraReposicion);
            Assert.AreEqual("81011", enCurso.OtraReposicion.Documento);
            Assert.AreEqual(id, enCurso.OtraReposicion.IdCliente);
            Assert.AreEqual("Este producto es de la reposición puntual 81011; ¿lo cuento en esa?", enCurso.OtraReposicion.Texto);
            A.CallTo(() => otras.Buscar(A<string>.Ignored, A<string>.Ignored, A<int>.Ignored, A<IReadOnlyCollection<string>>.Ignored))
                .MustHaveHappenedOnceExactly(); // una consulta para todo el POST
        }

        [TestMethod]
        public async Task Anotar_QuitarOEtiquetaOCompras_NiSeMira()
        {
            _ = await Servicio().Anotar("REPO", "1", "ALG", AUTOMATICA, new[] { Lectura("41899", -1) }, ANDRE);
            _ = await Servicio().Anotar("REPO", "1", "ALG", AUTOMATICA,
                new[] { new LecturaRecepcionEnCursoDTO { IdCliente = Guid.NewGuid(), CodigoBulto = "R81010-1", Cantidad = 1 } }, ANDRE);
            _ = await Servicio().Anotar("COMP", "1", "ALG", "45", new[] { Lectura("41899") }, ANDRE);

            A.CallTo(() => otras.Buscar(A<string>.Ignored, A<string>.Ignored, A<int>.Ignored, A<IReadOnlyCollection<string>>.Ignored)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task Anotar_SiFallaLaConsulta_LaLecturaSeQuedaYSinAviso()
        {
            A.CallTo(() => otras.Buscar(A<string>.Ignored, A<string>.Ignored, A<int>.Ignored, A<IReadOnlyCollection<string>>.Ignored))
                .Throws(new InvalidOperationException("caída"));

            LecturasRecepcionEnCursoDTO enCurso = await Servicio().Anotar("REPO", "1", "ALG", AUTOMATICA, new[] { Lectura("41899") }, ANDRE);

            Assert.IsNull(enCurso.OtraReposicion);
            Assert.AreEqual(1, enCurso.Lecturas.Count);
        }

        // ---------- El servicio: mover ----------

        private void LoEnCursoDeLaAutomatica(Guid id, string producto = "41899")
        {
            A.CallTo(() => lecturas.Abrir(A<ClaveRecepcionEnCurso>.That.Matches(c => c.Documento == AUTOMATICA), A<string>.Ignored, A<string>.Ignored))
                .Returns(new List<FilaLecturaRecepcionEnCurso>
                {
                    new FilaLecturaRecepcionEnCurso { Id = 1, IdCliente = Guid.NewGuid(), CodigoBulto = "R81010-1", Cantidad = 1 },
                    new FilaLecturaRecepcionEnCurso { Id = 2, IdCliente = id, Producto = producto, Cantidad = 1 }
                });
        }

        private void MoverDevuelve(ReglaMoverLectura.Decision decision)
        {
            A.CallTo(() => otras.Mover(A<ClaveRecepcionEnCurso>.Ignored, A<ClaveRecepcionEnCurso>.Ignored, A<Guid>.Ignored, A<string>.Ignored, A<string>.Ignored, A<DateTime>.Ignored))
                .Returns(new ResultadoMoverLecturaRepositorio
                {
                    Decision = decision,
                    Original = Original(),
                    FilasDocumento = new List<FilaLecturaRecepcionEnCurso>
                    {
                        new FilaLecturaRecepcionEnCurso { Id = 2, Producto = "41899", Cantidad = 1 },
                        new FilaLecturaRecepcionEnCurso { Id = 3, Producto = "41899", Cantidad = -1 }
                    },
                    FilasOtra = new List<FilaLecturaRecepcionEnCurso> { new FilaLecturaRecepcionEnCurso { Id = 4, Producto = "41899", Cantidad = 1 } }
                });
        }

        [TestMethod]
        public async Task Mover_ALaOtra_QuitaDeEstaPoneEnLaOtraYApuntaLaSenal()
        {
            Guid id = Guid.NewGuid();
            LoEnCursoDeLaAutomatica(id);
            A.CallTo(() => otras.Buscar("1", "ALG", 81010, A<IReadOnlyCollection<string>>.Ignored)).Returns(new List<CandidataOtraReposicion> { Candidata(PUNTUAL, "41899", 1) });
            MoverDevuelve(ReglaMoverLectura.Decision.Mover);

            ResultadoMoverLecturaRecepcionDTO resultado = await Servicio().Mover("REPO", "1", "ALG", AUTOMATICA,
                new MoverLecturaRecepcionDTO { IdCliente = id, Documento = " 81011 " }, ANDRE, "PDA-03");

            Assert.IsTrue(resultado.Movida);
            Assert.AreEqual("81011", resultado.Documento);
            Assert.AreEqual("Contado en la reposición puntual 81011.", resultado.Texto);
            Assert.AreEqual(0, resultado.Lecturas.Lecturas.Count, "en la automática ya no cuenta");
            Assert.AreEqual(1, resultado.LecturasOtra.Lecturas.Single().Cantidad);
            A.CallTo(() => otras.Mover(A<ClaveRecepcionEnCurso>.That.Matches(c => c.Documento == AUTOMATICA && c.Almacen == "ALG"),
                A<ClaveRecepcionEnCurso>.That.Matches(c => c.Documento == "81011" && c.Almacen == "ALG" && c.Tipo == "REPO"), id,
                A<string>.Ignored, "PDA-03", A<DateTime>.Ignored)).MustHaveHappenedOnceExactly();
            Assert.AreEqual(1, senales.Count);
            Assert.AreEqual("ProductoDeOtraReposicion", senales[0].Tipo);
            Assert.AreEqual("Traspaso 81010", senales[0].Documento);
        }

        [TestMethod]
        public async Task Mover_Reintento_NoApuntaOtraVezLaSenal()
        {
            Guid id = Guid.NewGuid();
            LoEnCursoDeLaAutomatica(id);
            A.CallTo(() => otras.Buscar("1", "ALG", 81010, A<IReadOnlyCollection<string>>.Ignored)).Returns(new List<CandidataOtraReposicion> { Candidata(PUNTUAL, "41899", 1) });
            MoverDevuelve(ReglaMoverLectura.Decision.YaMovida);

            ResultadoMoverLecturaRecepcionDTO resultado = await Servicio().Mover("REPO", "1", "ALG", AUTOMATICA,
                new MoverLecturaRecepcionDTO { IdCliente = id, Documento = "81011" }, ANDRE, null);

            Assert.IsFalse(resultado.Movida);
            StringAssert.StartsWith(resultado.Texto, "Ya estaba contado en la reposición puntual 81011");
            Assert.AreEqual(0, senales.Count);
        }

        [TestMethod]
        public async Task Mover_AUnaQueNoLoTienePendiente_400SinTocarNada()
        {
            Guid id = Guid.NewGuid();
            LoEnCursoDeLaAutomatica(id);
            A.CallTo(() => otras.Buscar("1", "ALG", 81010, A<IReadOnlyCollection<string>>.Ignored)).Returns(new List<CandidataOtraReposicion> { Candidata(81020, "41899", 1) });

            NestoBusinessException ex = await Assert.ThrowsExceptionAsync<NestoBusinessException>(() => Servicio().Mover("REPO", "1", "ALG", AUTOMATICA,
                new MoverLecturaRecepcionDTO { IdCliente = id, Documento = "81011" }, ANDRE, null));

            Assert.AreEqual(HttpStatusCode.BadRequest, ex.StatusCode);
            A.CallTo(() => otras.Mover(A<ClaveRecepcionEnCurso>.Ignored, A<ClaveRecepcionEnCurso>.Ignored, A<Guid>.Ignored, A<string>.Ignored, A<string>.Ignored, A<DateTime>.Ignored))
                .MustNotHaveHappened();
        }

        [TestMethod]
        public async Task Mover_PeticionesNoValidas()
        {
            ServicioLecturasRecepcion servicio = Servicio();
            _ = await Assert.ThrowsExceptionAsync<NestoBusinessException>(() => servicio.Mover("COMP", "1", "ALG", "45",
                new MoverLecturaRecepcionDTO { IdCliente = Guid.NewGuid(), Documento = "46" }, ANDRE, null));
            _ = await Assert.ThrowsExceptionAsync<NestoBusinessException>(() => servicio.Mover("REPO", "1", "ALG", AUTOMATICA,
                new MoverLecturaRecepcionDTO { Documento = "81011" }, ANDRE, null));
            _ = await Assert.ThrowsExceptionAsync<NestoBusinessException>(() => servicio.Mover("REPO", "1", "ALG", AUTOMATICA,
                new MoverLecturaRecepcionDTO { IdCliente = Guid.NewGuid(), Documento = AUTOMATICA }, ANDRE, null));
            _ = await Assert.ThrowsExceptionAsync<NestoBusinessException>(() => servicio.Mover("REPO", "1", "ALG", AUTOMATICA,
                new MoverLecturaRecepcionDTO { IdCliente = Guid.NewGuid(), Documento = "R81011-1" }, ANDRE, null));
            _ = await Assert.ThrowsExceptionAsync<NestoBusinessException>(() => Servicio(conOtras: false).Mover("REPO", "1", "ALG", AUTOMATICA,
                new MoverLecturaRecepcionDTO { IdCliente = Guid.NewGuid(), Documento = "81011" }, ANDRE, null));
        }

        [TestMethod]
        public async Task Mover_SinPermisoEnEseAlmacen_403()
        {
            _ = await Assert.ThrowsExceptionAsync<UnauthorizedAccessException>(() => Servicio().Mover("REPO", "1", "REI", AUTOMATICA,
                new MoverLecturaRecepcionDTO { IdCliente = Guid.NewGuid(), Documento = "81011" }, ANDRE, null));
        }

        [TestMethod]
        public void SqlCandidatas_FiltraPorDestinoOrigenDiarioYProductos_ExcluyeLasDeEsta()
        {
            string sql = RepositorioOtraReposicionSql.SQL_CANDIDATAS;
            StringAssert.Contains(sql, "p.[Almacén] = @Almacen");
            StringAssert.Contains(sql, "p.[Delegación] = @Origen");
            StringAssert.Contains(sql, "a.DiarioEntradaRep = p.Diario");
            StringAssert.Contains(sql, "p.[NºTraspaso] <> @Traspaso");
            StringAssert.Contains(sql, "p.[Número] IN ({0})");
            StringAssert.Contains(sql, "s.Cantidad < 0"); // ya ha salido del origen
            StringAssert.Contains(sql, "c.[NºTraspaso] = @Traspaso AND c.[Número] = p.[Número]"); // no es de esta
            StringAssert.Contains(sql, "e.NumeroOrigen = @Traspaso"); // ni lo ya recibido en parte de esta
        }
    }
}
