using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Infraestructure.Calidad;
using NestoAPI.Infraestructure.Exceptions;
using NestoAPI.Infraestructure.PreparacionAlmacen;
using NestoAPI.Infraestructure.Reposiciones;
using NestoAPI.Models.PreparacionAlmacen;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace NestoAPI.Tests.Infrastructure.PreparacionAlmacen
{
    /// <summary>
    /// NestoAPI#645 (decisión de Carlos, 02/12/26): una reposición cuyo contenido llegó ENTERO en la caja de otra (las lecturas se movieron con
    /// …/Lecturas/Mover) se queda sin caja física: se puede terminar sin leer su etiqueta. Solo en ese caso exacto; en los demás, «manda el bulto».
    /// </summary>
    [TestClass]
    public class SinCajaFisicaRecepcionTests
    {
        private static long id;

        /// <summary>Una lectura original leída en la caja de <paramref name="documento"/> y su apunte «poner» en la reposición que se recibe.</summary>
        private static (OrigenLecturaMovida Original, FilaLecturaRecepcionEnCurso Puesta) Movida(string producto, int cantidad, string documento = "81011")
        {
            Guid original = Guid.NewGuid();
            return (new OrigenLecturaMovida { IdCliente = original, Documento = documento },
                Fila(producto, cantidad, ReglaMoverLectura.IdPoner(original)));
        }

        private static FilaLecturaRecepcionEnCurso Fila(string producto, int cantidad, Guid? idCliente = null, string bulto = null) => new FilaLecturaRecepcionEnCurso
        {
            Id = ++id,
            IdCliente = idCliente ?? Guid.NewGuid(),
            Producto = producto,
            CodigoBulto = bulto,
            Cantidad = cantidad,
            Usuario = "NUEVAVISION\\Andre",
            Fecha = new DateTime(2026, 12, 2, 10, 0, 0)
        };

        private static FilaLecturaRecepcionEnCurso Apertura() => new FilaLecturaRecepcionEnCurso { Id = ++id, IdCliente = Guid.NewGuid() };

        private static ContenidoSinCajaFisica Contenido(IEnumerable<(OrigenLecturaMovida Original, FilaLecturaRecepcionEnCurso Puesta)> movidas,
            params FilaLecturaRecepcionEnCurso[] otras)
        {
            var lista = movidas.ToList();
            return new ContenidoSinCajaFisica
            {
                Filas = new[] { Apertura() }.Concat(lista.Select(m => m.Puesta)).Concat(otras).ToList(),
                Originales = lista.Select(m => m.Original).ToList()
            };
        }

        // ---------------------------------------------------------------- la regla

        [TestMethod]
        public void Evaluar_TodoLlegoMovidoYSinEtiqueta_SinCajaFisica()
        {
            ResultadoSinCajaFisica r = ReglaSinCajaFisica.Evaluar(1, Contenido(new[] { Movida("A", 2), Movida("B", 1) }));

            Assert.IsTrue(r.SinCajaFisica);
            CollectionAssert.AreEqual(new[] { "81011" }, r.Reposiciones);
            Assert.AreEqual("todo su contenido llegó en la caja de la reposición 81011", r.Motivo);
        }

        [TestMethod]
        public void Evaluar_DeVariasCajas_LasNombraTodas()
        {
            ResultadoSinCajaFisica r = ReglaSinCajaFisica.Evaluar(1, Contenido(new[] { Movida("A", 2, "81012"), Movida("B", 1, "81011") }));

            CollectionAssert.AreEqual(new[] { "81011", "81012" }, r.Reposiciones);
            Assert.AreEqual("todo su contenido llegó en las cajas de las reposiciones 81011 y 81012", r.Motivo);
        }

        [TestMethod]
        public void Evaluar_AlgoLeidoDeSuPropiaCaja_NoEsElCaso()
        {
            Assert.IsFalse(ReglaSinCajaFisica.Evaluar(1, Contenido(new[] { Movida("A", 2) }, Fila("B", 1))).SinCajaFisica);
        }

        [TestMethod]
        public void Evaluar_UnaUnidadPropiaDeMasDelMismoProducto_NoEsElCaso()
        {
            Assert.IsFalse(ReglaSinCajaFisica.Evaluar(1, Contenido(new[] { Movida("A", 2) }, Fila("A", 1))).SinCajaFisica);
        }

        [TestMethod]
        public void Evaluar_LoPropioLeidoYQuitado_NoCuenta()
        {
            Assert.IsTrue(ReglaSinCajaFisica.Evaluar(1, Contenido(new[] { Movida("A", 2) }, Fila("B", 1), Fila("B", -1))).SinCajaFisica);
        }

        [TestMethod]
        public void Evaluar_ConUnaEtiquetaLeida_NoEsElCaso()
        {
            Assert.IsFalse(ReglaSinCajaFisica.Evaluar(1, Contenido(new[] { Movida("A", 2) }, Fila(null, 1, bulto: "R81010-1"))).SinCajaFisica);
        }

        [TestMethod]
        public void Evaluar_SinNadaMovido_NoEsElCaso()
        {
            Assert.IsFalse(ReglaSinCajaFisica.Evaluar(1, Contenido(new (OrigenLecturaMovida, FilaLecturaRecepcionEnCurso)[0], Fila("A", 2))).SinCajaFisica);
            Assert.IsFalse(ReglaSinCajaFisica.Evaluar(1, Contenido(new (OrigenLecturaMovida, FilaLecturaRecepcionEnCurso)[0])).SinCajaFisica);
        }

        /// <summary>Una fila con el mismo producto, cantidad y fecha no basta: el IdCliente tiene que ser el «poner» de la original.</summary>
        [TestMethod]
        public void Evaluar_LaOriginalNoCasaConElHash_NoEsElCaso()
        {
            var contenido = new ContenidoSinCajaFisica
            {
                Filas = new List<FilaLecturaRecepcionEnCurso> { Fila("A", 2) },
                Originales = new List<OrigenLecturaMovida> { new OrigenLecturaMovida { IdCliente = Guid.NewGuid(), Documento = "81011" } }
            };

            Assert.IsFalse(ReglaSinCajaFisica.Evaluar(1, contenido).SinCajaFisica);
        }

        [TestMethod]
        public void Evaluar_SinBultos_NoEsElCaso()
        {
            Assert.IsFalse(ReglaSinCajaFisica.Evaluar(0, Contenido(new[] { Movida("A", 2) })).SinCajaFisica);
        }

        [TestMethod]
        public void Evaluar_MovidoYDespuesQuitadoEntero_NoQuedaNada_NoEsElCaso()
        {
            Assert.IsFalse(ReglaSinCajaFisica.Evaluar(1, Contenido(new[] { Movida("A", 2) }, Fila("A", -2))).SinCajaFisica);
        }

        [TestMethod]
        public void Evaluar_AlTerminarConAlgoQueNoLlegoMovido_NoEsElCaso()
        {
            ContenidoSinCajaFisica contenido = Contenido(new[] { Movida("A", 2) });

            Assert.IsTrue(ReglaSinCajaFisica.Evaluar(1, contenido, new Dictionary<string, int> { ["A"] = 2 }).SinCajaFisica);
            Assert.IsFalse(ReglaSinCajaFisica.Evaluar(1, contenido, new Dictionary<string, int> { ["A"] = 3 }).SinCajaFisica);
            Assert.IsFalse(ReglaSinCajaFisica.Evaluar(1, contenido, new Dictionary<string, int> { ["A"] = 2, ["B"] = 1 }).SinCajaFisica);
        }

        // ---------------------------------------------------------------- terminar

        private static (IRepositorioCierreReposiciones Cierre, ITransaccionCierreReposicion Transaccion) Cierre(ContenidoSinCajaFisica contenido)
        {
            var cierre = A.Fake<IRepositorioCierreReposiciones>();
            var transaccion = A.Fake<ITransaccionCierreReposicion>();
            A.CallTo(() => cierre.EnTransaccion(A<Func<ITransaccionCierreReposicion, Task<ResultadoTerminarRecepcionDTO>>>.Ignored, A<bool>.Ignored))
                .ReturnsLazily((Func<ITransaccionCierreReposicion, Task<ResultadoTerminarRecepcionDTO>> t, bool deshacer) => t(transaccion));
            A.CallTo(() => transaccion.YaRegistrada(A<string>.Ignored, A<IEnumerable<Guid>>.Ignored)).Returns(false);
            A.CallTo(() => transaccion.DiarioDeEntrada("1", "ALG")).Returns("PendRepo");
            A.CallTo(() => transaccion.TraspasosEnDiario("1", "ALG", "PendRepo")).Returns(new List<int> { 81010 });
            A.CallTo(() => transaccion.LeerLineas("1", "ALG", 81010)).Returns(new List<FilaReposicion>
            {
                new FilaReposicion { Producto = "A", Descripcion = "Producto A", Cantidad = 2 }
            });
            A.CallTo(() => transaccion.LeerBultos("1", 81010)).Returns(new List<FilaBultoReposicion>
            {
                new FilaBultoReposicion { Traspaso = 81010, Bulto = 1, Total = 1, Codigo = "R81010-1" }
            });
            A.CallTo(() => transaccion.LeerBulto("1", A<string>._)).Returns((FilaBultoReposicion)null);
            A.CallTo(() => transaccion.LeerContenidoSinCajaFisica(A<ClaveRecepcionEnCurso>._, A<Guid>._)).Returns(contenido);
            return (cierre, transaccion);
        }

        private static OrigenRecepcionReposiciones Origen(IRepositorioCierreReposiciones cierre, List<string> senales = null)
        {
            return new OrigenRecepcionReposiciones(A.Fake<IServicioRecepcionReposiciones>(), cierre, A.Fake<IAvisadorReposiciones>(), (e, u) => "ALG",
                A.Fake<IServicioDiferenciasReposicion>(), A.Fake<IRepositorioBultosReposicion>())
            {
                ApuntarCalidad = (tipo, usuario, empresa, documento, detalle) => senales?.Add($"{tipo}|{usuario}|{documento}")
            };
        }

        private static SolicitudTerminarRecepcion Solicitud() => new SolicitudTerminarRecepcion
        {
            Empresa = "1", Almacen = "ALG", Documento = "81010", IdRecepcion = Guid.NewGuid(),
            Lecturas = new Dictionary<string, int> { ["A"] = 2 }, Usuario = "NUEVAVISION\\Andre"
        };

        [TestMethod]
        public async Task Terminar_SinCajaFisica_RecibeSinEtiquetaYDejaRastro()
        {
            var (cierre, transaccion) = Cierre(Contenido(new[] { Movida("A", 2) }));
            var senales = new List<string>();

            ResultadoTerminarRecepcionDTO resultado = await Origen(cierre, senales).Terminar(Solicitud());

            Assert.IsTrue(resultado.SinCajaFisica);
            CollectionAssert.Contains(resultado.Avisos, "Terminada sin leer su etiqueta: todo su contenido llegó en la caja de la reposición 81011.");
            A.CallTo(() => transaccion.Contabilizar("1", "PendRepo", "NUEVAVISION\\Andre")).MustHaveHappenedOnceExactly();
            A.CallTo(() => transaccion.ApuntarSinCajaFisica(81010, "NUEVAVISION\\Andre",
                A<string>.That.Contains("todo su contenido llegó en la caja de la reposición 81011"))).MustHaveHappenedOnceExactly();
            A.CallTo(() => transaccion.MarcarBultosLeidos(A<string>._, A<IEnumerable<string>>._, A<string>._)).MustNotHaveHappened();
            CollectionAssert.AreEqual(new[] { $"{TiposEventoCalidad.REPOSICION_SIN_CAJA_FISICA}|NUEVAVISION\\Andre|Traspaso 81010" }, senales);
        }

        /// <summary>En cualquier otro caso, la regla de la etiqueta no cambia («manda el bulto»).</summary>
        [TestMethod]
        public async Task Terminar_ConAlgoLeidoDeSuCaja_SigueExigiendoLaEtiqueta()
        {
            var (cierre, transaccion) = Cierre(Contenido(new[] { Movida("A", 1) }, Fila("A", 1)));

            NestoBusinessException ex = await Assert.ThrowsExceptionAsync<NestoBusinessException>(() => Origen(cierre).Terminar(Solicitud()));

            Assert.AreEqual("Lea la etiqueta del bulto antes de recibir la reposición 81010.", ex.Message);
            A.CallTo(() => transaccion.ApuntarSinCajaFisica(A<int>._, A<string>._, A<string>._)).MustNotHaveHappened();
            A.CallTo(() => transaccion.Contabilizar(A<string>._, A<string>._, A<string>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task Terminar_ConSuEtiqueta_NiMiraSiSeQuedoSinCaja()
        {
            var (cierre, transaccion) = Cierre(Contenido(new[] { Movida("A", 2) }));
            SolicitudTerminarRecepcion solicitud = Solicitud();
            solicitud.CodigosBulto = new List<string> { "R81010-1" };

            ResultadoTerminarRecepcionDTO resultado = await Origen(cierre).Terminar(solicitud);

            Assert.IsFalse(resultado.SinCajaFisica);
            A.CallTo(() => transaccion.LeerContenidoSinCajaFisica(A<ClaveRecepcionEnCurso>._, A<Guid>._)).MustNotHaveHappened();
            A.CallTo(() => transaccion.MarcarBultosLeidos("1", A<IEnumerable<string>>._, "NUEVAVISION\\Andre")).MustHaveHappenedOnceExactly();
        }

        // ---------------------------------------------------------------- el GET

        private static RecepcionDTO Recepcion(bool exigeEtiqueta = true) => new RecepcionDTO
        {
            Tipo = "REPO", Documento = "81010", Empresa = "1", Almacen = "ALG", ExigeEtiqueta = exigeEtiqueta, Bultos = exigeEtiqueta ? 1 : 0
        };

        [TestMethod]
        public async Task CompletarSinCajaFisica_ElGetLoDiceConSuTexto()
        {
            OrigenRecepcionReposiciones origen = Origen(A.Fake<IRepositorioCierreReposiciones>());
            ClaveRecepcionEnCurso leida = null;
            ContenidoSinCajaFisica contenido = Contenido(new[] { Movida("A", 2) });
            origen.LectorSinCajaFisica = clave => { leida = clave; return Task.FromResult(contenido); };
            RecepcionDTO recepcion = Recepcion();

            await origen.CompletarSinCajaFisica(recepcion);

            Assert.IsTrue(recepcion.SinCajaFisica);
            Assert.AreEqual("Esta reposición no tiene caja propia: todo su contenido llegó en la caja de la reposición 81011. Se puede terminar sin leer su etiqueta.",
                recepcion.TextoSinCajaFisica);
            CollectionAssert.AreEqual(new[] { "81011" }, recepcion.ContenidoEnReposiciones);
            Assert.IsTrue(recepcion.ExigeEtiqueta, "Aditivo: ExigeEtiqueta no cambia");
            Assert.AreEqual("REPO|81010|ALG", $"{leida.Tipo}|{leida.Documento}|{leida.Almacen}");
        }

        [TestMethod]
        public async Task CompletarSinCajaFisica_SinEtiquetaQuePedir_NiLee()
        {
            OrigenRecepcionReposiciones origen = Origen(A.Fake<IRepositorioCierreReposiciones>());
            bool leido = false;
            origen.LectorSinCajaFisica = clave => { leido = true; return Task.FromResult(new ContenidoSinCajaFisica()); };
            RecepcionDTO recepcion = Recepcion(exigeEtiqueta: false);

            await origen.CompletarSinCajaFisica(recepcion);

            Assert.IsFalse(leido);
            Assert.IsFalse(recepcion.SinCajaFisica);
        }

        [TestMethod]
        public async Task CompletarSinCajaFisica_SiFallaLaLectura_ComoSiempre()
        {
            OrigenRecepcionReposiciones origen = Origen(A.Fake<IRepositorioCierreReposiciones>());
            origen.LectorSinCajaFisica = clave => throw new InvalidOperationException("BD caída");
            RecepcionDTO recepcion = Recepcion();

            await origen.CompletarSinCajaFisica(recepcion);

            Assert.IsFalse(recepcion.SinCajaFisica);
            Assert.IsNull(recepcion.TextoSinCajaFisica);
        }
    }
}
