using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Infraestructure.Notificaciones;
using NestoAPI.Infraestructure.PreparacionAlmacen;
using NestoAPI.Models;
using NestoAPI.Models.PreparacionAlmacen;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace NestoAPI.Tests.Infrastructure.PreparacionAlmacen
{
    /// <summary>Novedad 1797 (28/12/26): lo que llega sin etiqueta a una reposición se avisa una vez, al terminar de recibirla.</summary>
    [TestClass]
    public class SinEtiquetaAgrupadoTests
    {
        private class PorAvisar : IRepositorioSinEtiquetaPorAvisar
        {
            public bool Encendido = true;
            public bool Falla;
            public readonly List<ApunteSinEtiqueta> Apuntes = new List<ApunteSinEtiqueta>();
            public bool Agrupado() => Encendido;
            public Task Apuntar(string empresa, string almacen, int traspaso, ApunteSinEtiqueta apunte)
            {
                if (Falla)
                {
                    throw new InvalidOperationException("sin base de datos");
                }
                Assert.AreEqual("1|REI|100", $"{empresa}|{almacen}|{traspaso}");
                Apuntes.Add(apunte);
                return Task.CompletedTask;
            }
            public Task<List<ApunteSinEtiqueta>> Leer(string empresa, string almacen, int traspaso) => Task.FromResult(Apuntes.ToList());
        }

        private readonly PorAvisar porAvisar = new PorAvisar();
        private readonly IServicioNotificacionesPush push = A.Fake<IServicioNotificacionesPush>();
        private readonly List<(string Usuario, NotificacionPushDTO Aviso)> enNesto = new List<(string, NotificacionPushDTO)>();
        private List<string> almacen = new List<string> { "Alfa", "Beta" };
        private List<string> compras = new List<string> { "Compradora" };
        private readonly List<Exception> registradas = new List<Exception>();
        private IRepositorioLecturasRecepcion lecturas;

        private AvisadorSinEtiqueta Avisador()
        {
            A.CallTo(() => push.GuardarEnBuzonDeUsuario(A<string>._, Constantes.Aplicaciones.NESTO, A<NotificacionPushDTO>._))
                .Invokes((string u, string _, NotificacionPushDTO n) => enNesto.Add((u.Substring(u.LastIndexOf('\\') + 1), n)));
            return new AvisadorSinEtiqueta(push, g => g == Constantes.GruposSeguridad.COMPRAS ? compras : almacen, (e, a) => Task.FromResult(new List<string> { "Tienda" }));
        }

        private ServicioSinEtiquetaRecepcion Servicio(IAvisadorSinEtiqueta avisador)
        {
            var reposiciones = A.Fake<IServicioRecepcionReposiciones>();
            A.CallTo(() => reposiciones.LeerRecepcion("1", "REI", 100)).Returns(new RecepcionReposicionDTO
            {
                Empresa = "1", Almacen = "REI", Traspaso = 100,
                Lineas = new List<LineaReposicionDTO>
                {
                    new LineaReposicionDTO { Producto = "A1", Descripcion = "SIN CODIGO", Cantidad = 5 },
                    new LineaReposicionDTO { Producto = "B2", Descripcion = "CON CODIGO", Cantidad = 5, CodigoBarras = "8436042870615" },
                    new LineaReposicionDTO { Producto = "M3", Descripcion = "MUESTRA", Cantidad = 5, SinCodigo = true, SinCodigoAdmitido = true }
                }
            });
            A.CallTo(() => reposiciones.LeerPendientes("1", "REI")).Returns(new List<ReposicionPendienteDTO>
            {
                new ReposicionPendienteDTO { Traspaso = 100, Origen = "ALG", NombreOrigen = "Algete", Usuario = "NUEVAVISION\\Preparador" }
            });
            return new ServicioSinEtiquetaRecepcion(reposiciones, avisador, null, null, lecturas, porAvisar);
        }

        private static Task<ResultadoSinEtiquetaRecepcionDTO> Apuntar(ServicioSinEtiquetaRecepcion servicio, string producto, string motivo, int unidades = 1, string comentario = null)
            => servicio.Apuntar("REPO", "1", "REI", "100", new SinEtiquetaRecepcionDTO { Producto = producto, Motivo = motivo, Unidades = unidades, Comentario = comentario }, "NUEVAVISION\\Receptora");

        private AvisosSinEtiquetaAlTerminar AlTerminar(IAvisadorSinEtiqueta avisador) => new AvisosSinEtiquetaAlTerminar(porAvisar, avisador, registradas.Add);

        [TestMethod]
        public async Task AlLeer_NoSeAvisaANadie_YLoDice()
        {
            ServicioSinEtiquetaRecepcion servicio = Servicio(Avisador());

            ResultadoSinEtiquetaRecepcionDTO sinCodigo = await Apuntar(servicio, "A1", "NoLleva", 2);
            ResultadoSinEtiquetaRecepcionDTO conCodigo = await Apuntar(servicio, "B2", "NoSeLee");
            ResultadoSinEtiquetaRecepcionDTO muestra = await Apuntar(servicio, "M3", "NoLleva");

            Assert.AreEqual("Apuntadas 2 unidades sin etiqueta del A1: se avisará a Algete y a Compras al terminar la recepción.", sinCodigo.Mensaje);
            CollectionAssert.AreEqual(new[] { "Algete", "Compras" }, sinCodigo.Avisados);
            Assert.AreEqual("Apuntada 1 unidad sin etiqueta del B2: se avisará a Compras al terminar la recepción.", conCodigo.Mensaje);
            Assert.AreEqual(0, muestra.Avisados.Count);
            CollectionAssert.AreEqual(new[] { "A1", "B2" }, porAvisar.Apuntes.Select(a => a.Producto).ToList(), "la muestra no avisa a nadie: no se apunta");
            A.CallTo(push).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task AlTerminar_UnAvisoPorPersona_CadaGrupoConLoSuyo()
        {
            AvisadorSinEtiqueta avisador = Avisador();
            ServicioSinEtiquetaRecepcion servicio = Servicio(avisador);
            _ = await Apuntar(servicio, "A1", "NoLleva", 2);
            _ = await Apuntar(servicio, "A1", "NoLleva");
            _ = await Apuntar(servicio, "B2", "NoSeLee");

            await AlTerminar(avisador).Avisar("1", "REI", 100);

            CollectionAssert.AreEquivalent(new[] { "Preparador", "Alfa", "Beta", "Compradora" }, enNesto.Select(e => e.Usuario).ToList());
            NotificacionPushDTO origen = enNesto.Single(e => e.Usuario == "Alfa").Aviso;
            Assert.AreEqual("Reposición 100 (ALG → REI): 1 producto llegó sin etiqueta o con un código que no se lee", origen.Titulo);
            StringAssert.Contains(origen.Cuerpo, "• A1 SIN CODIGO (3 ud.): no lleva etiqueta.");
            Assert.IsFalse(origen.Cuerpo.Contains("B2"), "lo que tiene código es cosa de Compras");
            NotificacionPushDTO paraCompras = enNesto.Single(e => e.Usuario == "Compradora").Aviso;
            Assert.AreEqual("Reposición 100 (ALG → REI): 2 productos llegaron sin etiqueta o con un código que no se lee", paraCompras.Titulo);
            StringAssert.Contains(paraCompras.Cuerpo, "A1");
            StringAssert.Contains(paraCompras.Cuerpo, "• B2 CON CODIGO (1 ud.): el código no se lee (el de la ficha es 8436042870615).");
            StringAssert.Contains(paraCompras.Cuerpo, "Lo ha recibido Receptora.");
            Assert.AreEqual(AvisadorSinEtiqueta.TIPO_NOTIFICACION, paraCompras.Tipo);
            CollectionAssert.Contains(origen.PorSuNombre, "NUEVAVISION\\Preparador");
            A.CallTo(() => push.GuardarEnBuzonDeUsuario("Alfa", Constantes.Aplicaciones.ARIADNA, A<NotificacionPushDTO>._)).MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public async Task AlTerminar_QuienEsDeLosDosGrupos_SoloElDeCompras()
        {
            compras = new List<string> { "Compradora", "Alfa" };
            AvisadorSinEtiqueta avisador = Avisador();
            _ = await Apuntar(Servicio(avisador), "A1", "NoLleva");

            await AlTerminar(avisador).Avisar("1", "REI", 100);

            Assert.AreEqual(1, enNesto.Count(e => e.Usuario == "Alfa"));
            StringAssert.Contains(enNesto.Single(e => e.Usuario == "Alfa").Aviso.Cuerpo, "Compras:");
        }

        [TestMethod]
        public async Task AlTerminar_SoloCodigosQueNoSeLeen_AlOrigenNada()
        {
            AvisadorSinEtiqueta avisador = Avisador();
            _ = await Apuntar(Servicio(avisador), "B2", "Otro", comentario: "no coincide");

            await AlTerminar(avisador).Avisar("1", "REI", 100);

            Assert.AreEqual("Compradora", enNesto.Single().Usuario);
            StringAssert.Contains(enNesto.Single().Aviso.Cuerpo, "otro motivo: no coincide (el de la ficha es 8436042870615)");
        }

        [TestMethod]
        public async Task AlTerminar_SinNadaApuntado_NoSeAvisa_YSiFallaNoLanza()
        {
            AvisadorSinEtiqueta avisador = Avisador();
            await AlTerminar(avisador).Avisar("1", "REI", 100);
            Assert.AreEqual(0, enNesto.Count);

            _ = await Apuntar(Servicio(avisador), "A1", "NoLleva");
            var roto = A.Fake<IAvisadorSinEtiqueta>();
            A.CallTo(() => roto.AvisarAlTerminar(A<string>._, A<string>._, A<string>._, A<AvisoSinEtiqueta>._, A<AvisoSinEtiqueta>._)).Throws(new Exception("sin buzón"));
            await AlTerminar(roto).Avisar("1", "REI", 100);
            Assert.AreEqual(1, registradas.Count);
        }

        [TestMethod]
        public async Task ApagadoOSiNoSePuedeApuntar_AlMomentoComoAntes()
        {
            AvisadorSinEtiqueta avisador = Avisador();
            porAvisar.Encendido = false;
            ResultadoSinEtiquetaRecepcionDTO apagado = await Apuntar(Servicio(avisador), "B2", "NoSeLee");
            Assert.AreEqual("Apuntada 1 unidad sin etiqueta del B2: se ha avisado a Compras.", apagado.Mensaje);
            Assert.AreEqual("Reposición 100 (ALG → REI): el código del B2 no se lee o no coincide", enNesto.Single().Aviso.Titulo);

            porAvisar.Encendido = true;
            porAvisar.Falla = true;
            StringAssert.Contains((await Apuntar(Servicio(avisador), "B2", "NoSeLee")).Mensaje, "se ha avisado a Compras");
            Assert.AreEqual(2, enNesto.Count);
        }

        [TestMethod]
        public async Task SeApuntaConElIdRecepcionEnCurso()
        {
            Guid id = Guid.NewGuid();
            lecturas = A.Fake<IRepositorioLecturasRecepcion>();
            A.CallTo(() => lecturas.TablaExiste()).Returns(true);
            A.CallTo(() => lecturas.LeerSinAbrir(A<ClaveRecepcionEnCurso>.That.Matches(c => c.Documento == "100" && c.Almacen == "REI")))
                .Returns(new List<FilaLecturaRecepcionEnCurso> { new FilaLecturaRecepcionEnCurso { IdRecepcion = id } });

            _ = await Apuntar(Servicio(Avisador()), "A1", "NoLleva");

            Assert.AreEqual(id, porAvisar.Apuntes.Single().IdRecepcion);
        }

        [TestMethod]
        public void Redactar_ConMuchos_TieneTope()
        {
            AvisoSinEtiqueta aviso = ReglaAvisoSinEtiquetaAgrupado.Redactar(100, null, "REI",
                Enumerable.Range(1, 28).Select(i => new ApunteSinEtiqueta { Producto = "P" + i, Unidades = 1, Motivo = "NoLleva" }), true);

            Assert.AreEqual("Reposición 100 (¿? → REI): 28 productos llegaron sin etiqueta o con un código que no se lee", aviso.Titulo);
            Assert.AreEqual(25, aviso.Lineas.Count(l => l.StartsWith("•")));
            CollectionAssert.Contains(aviso.Lineas, "… y 3 más");
        }
    }
}
