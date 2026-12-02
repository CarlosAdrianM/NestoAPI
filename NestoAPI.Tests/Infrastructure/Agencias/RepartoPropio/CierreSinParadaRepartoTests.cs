using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Controllers;
using NestoAPI.Infraestructure.Agencias.RepartoPropio;
using NestoAPI.Infraestructure.Calidad;
using NestoAPI.Models;
using NestoAPI.Models.Agencias;
using NestoAPI.Models.PedidosVenta;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Http;

namespace NestoAPI.Tests.Infrastructure.Agencias.RepartoPropio
{
    /// <summary>
    /// Sugerencia 1560 (02/12/26): en Agencias › Retrasados (reparto propio) salían todos los días cuatro envíos que nadie cerró en la parada.
    /// <list type="bullet">
    /// <item>251436 y 251530: RECOGIDAS con su NR «Recogido» y «Descargado», pero el envío en Estado 1: Recoger y Descargar solo apuntan el
    /// bulto; la parada solo la cerraba Entregar («Recogido» en la parada), que el repartidor no pulsó.</item>
    /// <item>251511 y 251512: entregados sin leer nada; desde la oficina no había forma de dejarlos entregados.</item>
    /// </list>
    /// </summary>
    public partial class FurgonetaBultosTests
    {
        private const int ENVIO_RECOGIDA = 251501;

        private static async Task<T> ConCalidad<T>(Func<Task<T>> accion, List<EventoCalidad> eventos)
        {
            Func<IEscritorEventosCalidad> escritorAntes = RegistroCalidad.Escritor;
            Action<Action> segundoPlanoAntes = RegistroCalidad.EnSegundoPlano;
            try
            {
                IEscritorEventosCalidad escritor = A.Fake<IEscritorEventosCalidad>();
                A.CallTo(() => escritor.Escribir(A<EventoCalidad>._)).Invokes((EventoCalidad e) => eventos.Add(e));
                RegistroCalidad.Escritor = () => escritor;
                RegistroCalidad.EnSegundoPlano = trabajo => trabajo();
                return await accion();
            }
            finally
            {
                RegistroCalidad.Escritor = escritorAntes;
                RegistroCalidad.EnSegundoPlano = segundoPlanoAntes;
            }
        }

        private ServicioRepartoPropioTests.Registro UnicaPrueba(int envio)
            => repositorio.Registros.Single(r => r.Prueba.EnvioId == envio && r.Prueba.Tipo == PruebaEntregaReparto.TIPO_ENTREGA);

        // ================================================================ LAS REGLAS

        [TestMethod]
        public void Regla_CerrarRecogidaAlDescargar_SoloRecogidasEnRepartoYNoPendientesDeDecidir()
        {
            EnviosAgencia tramitado = ServicioRepartoPropioTests.Envio(1);
            EnviosAgencia incidentado = ServicioRepartoPropioTests.Envio(2, Constantes.Agencias.ESTADO_INCIDENTADO);
            EnviosAgencia pendienteDecidir = ServicioRepartoPropioTests.Envio(3, Constantes.Agencias.ESTADO_INCIDENTADO);
            pendienteDecidir.FechaEntrega = FechaRepartoPropio.FECHA_PENDIENTE_DECIDIR;
            EnviosAgencia entregado = ServicioRepartoPropioTests.Envio(4, Constantes.Agencias.ESTADO_ENTREGADO);
            EnviosAgencia otraAgencia = ServicioRepartoPropioTests.Envio(5, agencia: 8);

            Assert.IsTrue(ReglasCierreSinParada.CerrarRecogidaAlDescargar(tramitado, true));
            Assert.IsTrue(ReglasCierreSinParada.CerrarRecogidaAlDescargar(incidentado, true));
            Assert.IsFalse(ReglasCierreSinParada.CerrarRecogidaAlDescargar(tramitado, false), "Un envío normal no se cierra al descargar");
            Assert.IsFalse(ReglasCierreSinParada.CerrarRecogidaAlDescargar(pendienteDecidir, true), "«No recogida»: decide Almacén");
            Assert.IsFalse(ReglasCierreSinParada.CerrarRecogidaAlDescargar(entregado, true));
            Assert.IsFalse(ReglasCierreSinParada.CerrarRecogidaAlDescargar(otraAgencia, true));
        }

        [TestMethod]
        public void Regla_DarPorEntregado_LosMotivosParaNo()
        {
            var furgo = new BultosEnFurgoneta { Repartidor = "Miguel", Desde = AHORA.AddHours(-1), Codigos = new List<string> { "RP1-1" } };

            Assert.IsNull(ReglasCierreSinParada.MotivoNoDarPorEntregado(ServicioRepartoPropioTests.Envio(1), false, false, null, AHORA));
            StringAssert.Contains(ReglasCierreSinParada.MotivoNoDarPorEntregado(ServicioRepartoPropioTests.Envio(1, Constantes.Agencias.ESTADO_ENTREGADO), false, false, null, AHORA).Value.Mensaje, "ya está entregado");
            Assert.AreEqual(ReglasCierreSinParada.CODIGO_CON_REEMBOLSO, ReglasCierreSinParada.MotivoNoDarPorEntregado(ServicioRepartoPropioTests.Envio(1, reembolso: 120m), false, false, null, AHORA).Value.Codigo);
            Assert.AreEqual(CandadoFurgonetaEnvio.CODIGO_EN_FURGONETA, ReglasCierreSinParada.MotivoNoDarPorEntregado(ServicioRepartoPropioTests.Envio(1), false, false, furgo, AHORA).Value.Codigo);
            StringAssert.Contains(ReglasCierreSinParada.MotivoNoDarPorEntregado(ServicioRepartoPropioTests.Envio(1), false, true, null, AHORA).Value.Mensaje, "nota de cobro");
            StringAssert.Contains(ReglasCierreSinParada.MotivoNoDarPorEntregado(ServicioRepartoPropioTests.Envio(1, Constantes.Agencias.ESTADO_CERRADO_A_MANO), false, false, null, AHORA).Value.Mensaje, "no está en reparto");
        }

        // ================================================================ (a) la recogida se cierra al descargar su NR

        [TestMethod]
        public async Task Descargar_LaNRDeUnaRecogidaSinMarcar_CierraLaParadaComoRecogida()
        {
            ConNotaRecogida();
            DateTime recogida = AHORA.AddHours(2);
            _ = await servicio.Recoger(Lectura($"NR{NOTA_RECOGIDA}-1", null, recogida), MIGUEL);
            ahora = AHORA.AddHours(6);
            var eventos = new List<EventoCalidad>();

            var r = await ConCalidad(() => servicio.Descargar(Lectura($"NR{NOTA_RECOGIDA}-1"), "Alfredo"), eventos);

            Assert.AreEqual(TipoResultadoReparto.Ok, r.Tipo, r.Mensaje);
            StringAssert.Contains(r.Contenido.Mensaje, $"La recogida {NOTA_RECOGIDA} queda hecha (envío {ENVIO_RECOGIDA})");
            EnviosAgencia envio = repositorio.Envios[ENVIO_RECOGIDA];
            Assert.AreEqual(Constantes.Agencias.ESTADO_ENTREGADO, envio.Estado, "Deja de salir en Retrasados y en el manifiesto");
            ServicioRepartoPropioTests.Registro prueba = UnicaPrueba(ENVIO_RECOGIDA);
            Assert.AreEqual(MIGUEL, prueba.Usuario, "A nombre de quien la recogió");
            Assert.AreEqual(recogida, prueba.Prueba.FechaHora, "Con la hora de la recogida");
            Assert.AreEqual((short?)1, prueba.Prueba.BultosRecogidos);
            Assert.IsTrue(prueba.Historia.Any(h => h.Campo == "Estado" && h.Observaciones.StartsWith("Reparto propio: recogido")), "La misma historia que «Recogido»");
            StringAssert.Contains(prueba.Historia.Single(h => h.Campo == "Nota").Observaciones, "no la marcó «Recogido» en la parada");
            EventoCalidad evento = eventos.Single();
            Assert.AreEqual(TiposEventoCalidad.RECOGIDA_SIN_MARCAR, evento.Tipo);
            Assert.AreEqual("Miguel", evento.Imputado);
            Assert.AreEqual($"Envio {ENVIO_RECOGIDA}", evento.Documento);
        }

        [TestMethod]
        public async Task Descargar_CasoReal251436_LaNRYaDescargada_VolverALeerlaCierraLaRecogida()
        {
            ConNotaRecogida();
            Fila($"NR{NOTA_RECOGIDA}-1", TiposMovimientoBulto.RECOGIDO, MIGUEL, AHORA.AddHours(2), ENVIO_RECOGIDA, NOTA_RECOGIDA);
            Fila($"NR{NOTA_RECOGIDA}-1", TiposMovimientoBulto.DESCARGADO, MIGUEL, AHORA.AddHours(5), ENVIO_RECOGIDA, NOTA_RECOGIDA);
            Guid clave = Guid.NewGuid();

            var r = await servicio.Descargar(Lectura($"NR{NOTA_RECOGIDA}-1", clave), "Alfredo");
            var otraVez = await servicio.Descargar(Lectura($"NR{NOTA_RECOGIDA}-1"), "Alfredo");

            Assert.AreEqual(TipoResultadoReparto.Ok, r.Tipo, r.Mensaje);
            Assert.IsTrue(r.Contenido.YaEstaba);
            StringAssert.Contains(r.Contenido.Mensaje, "queda hecha");
            Assert.AreEqual(Constantes.Agencias.ESTADO_ENTREGADO, repositorio.Envios[ENVIO_RECOGIDA].Estado);
            Assert.AreEqual(1, repositorio.Registros.Count, "Una sola prueba aunque se vuelva a leer");
            Assert.IsFalse(otraVez.Contenido.Mensaje.Contains("queda hecha"));
        }

        [TestMethod]
        public async Task Descargar_LaNRDeUnaRecogidaYaMarcadaRecogido_NoApuntaOtraEntrega()
        {
            ConNotaRecogida();
            _ = await servicio.Recoger(Lectura($"NR{NOTA_RECOGIDA}-1"), MIGUEL);
            var marcada = await servicio.Entregar(ENVIO_RECOGIDA, Entrega(), MIGUEL);
            Assert.AreEqual(TipoResultadoReparto.Ok, marcada.Tipo, marcada.Mensaje);

            var r = await servicio.Descargar(Lectura($"NR{NOTA_RECOGIDA}-1"), MIGUEL);

            Assert.AreEqual(TipoResultadoReparto.Ok, r.Tipo, r.Mensaje);
            Assert.AreEqual(1, repositorio.Registros.Count);
            Assert.IsFalse(r.Contenido.Mensaje.Contains("queda hecha"));
        }

        [TestMethod]
        public async Task Descargar_LaNRDeUnaRecogidaPendienteDeDecidir_NoLaCierra()
        {
            ConNotaRecogida();
            EnviosAgencia envio = repositorio.Envios[ENVIO_RECOGIDA];
            envio.Estado = Constantes.Agencias.ESTADO_INCIDENTADO;
            envio.FechaEntrega = FechaRepartoPropio.FECHA_PENDIENTE_DECIDIR;
            _ = await servicio.Recoger(Lectura($"NR{NOTA_RECOGIDA}-1"), MIGUEL);

            _ = await servicio.Descargar(Lectura($"NR{NOTA_RECOGIDA}-1"), MIGUEL);

            Assert.AreEqual(Constantes.Agencias.ESTADO_INCIDENTADO, envio.Estado);
            Assert.AreEqual(0, repositorio.Registros.Count);
        }

        [TestMethod]
        public async Task Descargar_UnRPDeUnEnvioNormal_NoCierraNada()
        {
            Envio(bultos: 1);
            _ = await servicio.Cargar(Carga("RP251300-1"), MIGUEL);

            _ = await servicio.Descargar(Lectura("RP251300-1"), MIGUEL);

            Assert.AreEqual(Constantes.Agencias.ESTADO_TRAMITADO, repositorio.Envios[251300].Estado);
            Assert.AreEqual(0, repositorio.Registros.Count);
        }

        // ================================================================ (c) dar por entregado desde la oficina

        private static DarPorEntregadoRepartoDTO Oficina(string motivo = "Lo entregó Miguel el 27/11 sin leer los bultos", Guid? clave = null, DateTime? fecha = null)
            => new DarPorEntregadoRepartoDTO { Motivo = motivo, ClaveIdempotencia = clave, FechaEntrega = fecha };

        [TestMethod]
        public async Task DarPorEntregado_CasoReal251511_EntregadoSinLecturas_QuedaComoUnaEntrega()
        {
            Envio(251511, 931647, bultos: 2);
            Guid clave = Guid.NewGuid();
            DateTime cuando = AHORA.AddHours(-2);
            ahora = AHORA.AddDays(2); // lo da por entregado la oficina dos días después, con la hora a la que se entregó
            var eventos = new List<EventoCalidad>();

            var r = await ConCalidad(() => servicio.DarPorEntregado(251511, Oficina(clave: clave, fecha: cuando), "NUEVAVISION\\Alfredo"), eventos);
            var reintento = await servicio.DarPorEntregado(251511, Oficina(clave: clave), "NUEVAVISION\\Alfredo");

            Assert.AreEqual(TipoResultadoReparto.Ok, r.Tipo, r.Mensaje);
            Assert.AreEqual(Constantes.Agencias.ESTADO_ENTREGADO, repositorio.Envios[251511].Estado);
            ServicioRepartoPropioTests.Registro prueba = UnicaPrueba(251511);
            Assert.AreEqual(cuando, prueba.Prueba.FechaHora);
            StringAssert.Contains(prueba.Prueba.Texto, "Dado por entregado desde la oficina: Lo entregó Miguel");
            Assert.IsTrue(prueba.Historia.Any(h => h.Campo == "Estado" && h.Observaciones.StartsWith("Reparto propio: entregado")));
            Assert.AreEqual("Dado por entregado desde la oficina por Alfredo: Lo entregó Miguel el 27/11 sin leer los bultos",
                prueba.Historia.Single(h => h.Campo == "Nota").Observaciones);
            Assert.AreEqual(TiposEventoCalidad.ENTREGA_REPARTO_DESDE_OFICINA, eventos.Single().Tipo);
            Assert.AreEqual(TipoResultadoReparto.Ok, reintento.Tipo, "Misma clave: la misma respuesta");
            Assert.AreEqual(1, repositorio.Registros.Count);
        }

        [TestMethod]
        public async Task DarPorEntregado_LaRecogidaYaDescargada_TambienSeCierraDesdeLaOficina()
        {
            ConNotaRecogida();
            Fila($"NR{NOTA_RECOGIDA}-1", TiposMovimientoBulto.RECOGIDO, MIGUEL, AHORA.AddHours(2), ENVIO_RECOGIDA, NOTA_RECOGIDA);
            Fila($"NR{NOTA_RECOGIDA}-1", TiposMovimientoBulto.DESCARGADO, MIGUEL, AHORA.AddHours(5), ENVIO_RECOGIDA, NOTA_RECOGIDA);

            var r = await servicio.DarPorEntregado(ENVIO_RECOGIDA, Oficina("Recogido el 26/11 y descargado"), "Alfredo");

            Assert.AreEqual(TipoResultadoReparto.Ok, r.Tipo, r.Mensaje);
            Assert.AreEqual((short?)1, UnicaPrueba(ENVIO_RECOGIDA).Prueba.BultosRecogidos);
        }

        [TestMethod]
        public async Task DarPorEntregado_ConUnBultoEnLaFurgoneta_409EnFurgoneta()
        {
            Envio(bultos: 1);
            _ = await servicio.Cargar(Carga("RP251300-1"), MIGUEL);

            var r = await servicio.DarPorEntregado(251300, Oficina(), "Alfredo");

            Assert.AreEqual(TipoResultadoReparto.Conflicto, r.Tipo);
            Assert.AreEqual(CandadoFurgonetaEnvio.CODIGO_EN_FURGONETA, r.Codigo);
            Assert.AreEqual(Constantes.Agencias.ESTADO_TRAMITADO, repositorio.Envios[251300].Estado);
        }

        [TestMethod]
        public async Task DarPorEntregado_ConReembolso_409()
        {
            Envio().Reembolso = 45m;

            var r = await servicio.DarPorEntregado(251300, Oficina(), "Alfredo");

            Assert.AreEqual(ReglasCierreSinParada.CODIGO_CON_REEMBOLSO, r.Codigo);
            Assert.AreEqual(0, repositorio.Registros.Count);
        }

        [TestMethod]
        public async Task DarPorEntregado_SinMotivoOConFechaFutura_400()
        {
            Envio();

            Assert.AreEqual(TipoResultadoReparto.Invalido, (await servicio.DarPorEntregado(251300, Oficina("  "), "Alfredo")).Tipo);
            Assert.AreEqual(TipoResultadoReparto.Invalido, (await servicio.DarPorEntregado(251300, Oficina(fecha: AHORA.AddDays(1)), "Alfredo")).Tipo);
            Assert.AreEqual(TipoResultadoReparto.NoEncontrado, (await servicio.DarPorEntregado(999999, Oficina(), "Alfredo")).Tipo);
            Assert.AreEqual(0, repositorio.Registros.Count);
        }

        [TestMethod]
        public async Task DarPorEntregado_UnaNotaDeCobro_409()
        {
            Envio(251700, 930900);
            notas.Filas.Add(new NotaParadaReparto { Pedido = 930900, Tipo = TiposNotaEntrega.COBRO, NumeroNota = 5700 });

            var r = await servicio.DarPorEntregado(251700, Oficina(), "Alfredo");

            Assert.AreEqual(TipoResultadoReparto.Conflicto, r.Tipo);
            StringAssert.Contains(r.Mensaje, "nota de cobro");
        }

        private RepartoPropioController Controlador(params string[] grupos)
        {
            var claims = new List<Claim> { new Claim(ClaimTypes.Name, "NUEVAVISION\\Alfredo") };
            claims.AddRange(grupos.Select(g => new Claim(ClaimTypes.Role, g)));
            return new RepartoPropioController(null, servicio)
            {
                Request = new HttpRequestMessage(),
                Configuration = new HttpConfiguration(),
                User = new ClaimsPrincipal(new ClaimsIdentity(claims, "prueba"))
            };
        }

        [TestMethod]
        public async Task Controlador_DarPorEntregado_AdministracionNo_AlmacenSi()
        {
            Envio();

            HttpResponseMessage prohibido = await (await Controlador(Constantes.GruposSeguridad.ADMINISTRACION).DarPorEntregado(251300, Oficina()))
                .ExecuteAsync(CancellationToken.None);
            HttpResponseMessage bien = await (await Controlador(Constantes.GruposSeguridad.ALMACEN).DarPorEntregado(251300, Oficina()))
                .ExecuteAsync(CancellationToken.None);

            Assert.AreEqual(HttpStatusCode.Forbidden, prohibido.StatusCode);
            StringAssert.Contains(await prohibido.Content.ReadAsStringAsync(), "Almacén, Dirección e Informática");
            Assert.AreEqual(HttpStatusCode.OK, bien.StatusCode);
        }
    }
}
