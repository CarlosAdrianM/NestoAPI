using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Infraestructure;
using NestoAPI.Infraestructure.Notificaciones;
using NestoAPI.Models;
using NestoAPI.Tests.Helpers;
using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.Data.Entity;
using System.Data.Entity.Infrastructure;
using System.Linq;
using System.Threading.Tasks;

namespace NestoAPI.Tests.Infraestructure.Notificaciones
{
    /// <summary>Novedad 1797 (28/12/26): Avisos.NoRecibir, los tipos de aviso que una persona no quiere recibir.</summary>
    [TestClass]
    public class AvisosSilenciadosTests
    {
        private const string TIPO = "SinEtiquetaReposicion";
        private readonly List<NotificacionBuzon> buzon = new List<NotificacionBuzon>();
        private readonly List<string> leidos = new List<string>();
        private readonly List<IReadOnlyList<string>> pushes = new List<IReadOnlyList<string>>();
        private string valor;
        private ServicioNotificacionesPush servicio;

        [TestInitialize]
        public void Preparar()
        {
            UsuarioAuditoriaHelper.Configurar(g => string.Equals(g, "NUEVAVISION\\Mozo", StringComparison.OrdinalIgnoreCase) ? "NUEVAVISION\\Mozo" : null);
            var db = A.Fake<NVEntities>();
            A.CallTo(() => db.NotificacionesBuzon).Returns(Conjunto(buzon));
            A.CallTo(() => db.DispositivosNotificaciones).Returns(Conjunto(new List<DispositivoNotificacion>
            {
                new DispositivoNotificacion { Usuario = "Mozo", Aplicacion = "Ariadna", Token = "pda", Activo = true }
            }));
            servicio = new ServicioNotificacionesPush(() => db)
            {
                AvisosTiempoReal = A.Fake<IAvisosTiempoReal>(),
                EsDeDireccionOInformatica = _ => false,
                EnviadorDatos = (tokens, datos, aplicacion) => { pushes.Add(tokens); return Task.FromResult(tokens.Count); },
                LectorAvisosQueNoQuiere = u => { leidos.Add(u); return valor; }
            };
        }

        [TestCleanup]
        public void Limpiar() => UsuarioAuditoriaHelper.Reiniciar();

        private static DbSet<T> Conjunto<T>(List<T> datos) where T : class
        {
            var conjunto = A.Fake<DbSet<T>>(o => o.Implements<IQueryable<T>>().Implements<IDbAsyncEnumerable<T>>());
            IQueryable<T> consulta = datos.AsQueryable();
            A.CallTo(() => ((IDbAsyncEnumerable<T>)conjunto).GetAsyncEnumerator()).ReturnsLazily(() => new TestDbAsyncEnumerator<T>(datos.GetEnumerator()));
            A.CallTo(() => ((IQueryable<T>)conjunto).Provider).Returns(new TestDbAsyncQueryProvider<T>(consulta.Provider));
            A.CallTo(() => ((IQueryable<T>)conjunto).Expression).Returns(consulta.Expression);
            A.CallTo(() => ((IQueryable<T>)conjunto).ElementType).Returns(consulta.ElementType);
            A.CallTo(() => ((IQueryable<T>)conjunto).GetEnumerator()).ReturnsLazily(() => datos.GetEnumerator());
            A.CallTo(() => conjunto.Add(A<T>._)).Invokes((T n) => datos.Add(n));
            return conjunto;
        }

        private async Task Enviar(string tipo, params string[] porSuNombre)
        {
            var aviso = new NotificacionPushDTO { Titulo = "t", Cuerpo = Guid.NewGuid().ToString(), Tipo = tipo, PorSuNombre = porSuNombre.ToList() };
            await servicio.GuardarEnBuzonDeUsuario("NUEVAVISION\\Mozo", Constantes.Aplicaciones.NESTO, aviso);
            await servicio.GuardarEnBuzonDeUsuario("Mozo", Constantes.Aplicaciones.ARIADNA, aviso);
        }

        [TestMethod]
        public async Task QuienNoLoQuiere_NiBuzonNiPda_ConUnaSolaLectura()
        {
            valor = "otracosa; sinetiquetareposicion ,";

            await Enviar(TIPO);

            Assert.AreEqual(0, buzon.Count);
            Assert.AreEqual(0, pushes.Count);
            CollectionAssert.AreEqual(new[] { "Mozo" }, leidos, "la persona sin dominio, una vez para Nesto y Ariadna");
        }

        [TestMethod]
        public async Task SinParametroOConOtroTipo_LoRecibe()
        {
            await Enviar(TIPO);
            Assert.AreEqual(1, buzon.Count);
            Assert.AreEqual(1, pushes.Count);

            Preparar();
            valor = "RecepcionReposicion";
            await Enviar(TIPO);
            Assert.AreEqual(2, buzon.Count);
        }

        [TestMethod]
        public async Task ElQueLeLlegaPorSuNombre_LoRecibeSiempre()
        {
            valor = TIPO;
            await Enviar(TIPO, null, "NUEVAVISION\\Otro", "NUEVAVISION\\mozo");
            Assert.AreEqual(1, buzon.Count);
            Assert.AreEqual(0, leidos.Count);
        }

        [TestMethod]
        public async Task UnTipoFueraDeLaLista_LoRecibeAunqueEsteEnElParametro_YNiSeLee()
        {
            valor = "cliente_anulado_sin_deuda,PedidoAutorizacion";
            await Enviar("cliente_anulado_sin_deuda");
            Assert.AreEqual(1, buzon.Count);
            Assert.AreEqual(0, leidos.Count);
        }

        [TestMethod]
        public async Task SiNoSePuedeLeerElParametro_LoRecibe()
        {
            servicio.LectorAvisosQueNoQuiere = _ => throw new InvalidOperationException("sin base de datos");
            await Enviar(TIPO);
            Assert.AreEqual(1, buzon.Count);
        }

        [TestMethod]
        public void LaListaCerrada_CabeEnElParametro_YElNombreNoSaleEnElJson()
        {
            CollectionAssert.AreEqual(new[] { "SinEtiquetaReposicion", "RecepcionReposicion", "RecordatorioDiferenciasReposicion" }, ReglaAvisosSilenciados.TIPOS_SILENCIABLES);
            Assert.IsTrue(string.Join(";", ReglaAvisosSilenciados.TIPOS_SILENCIABLES).Length <= 162, "ParametrosUsuario.Valor es char(162)");
            Assert.IsFalse(ReglaAvisosSilenciados.NoLoQuiere(TIPO + "X", TIPO));
            Assert.IsFalse(JsonConvert.SerializeObject(new NotificacionPushDTO { PorSuNombre = new List<string> { "x" } }).Contains("PorSuNombre"));
        }
    }
}
