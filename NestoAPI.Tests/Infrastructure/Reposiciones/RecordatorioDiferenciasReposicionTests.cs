using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Infraestructure.Notificaciones;
using NestoAPI.Infraestructure.Reposiciones;
using NestoAPI.Models;
using NestoAPI.Models.PreparacionAlmacen;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Security.Principal;
using System.Threading.Tasks;

namespace NestoAPI.Tests.Infrastructure.Reposiciones
{
    /// <summary>
    /// NestoAPI#634 (01/12/26): el recordatorio de las diferencias de reposición que nadie resuelve. Caso de la issue: la 80915
    /// (Algete → Alcobendas, 38631) se quedó con el aviso sin leer y nadie supo que Algete tenía una unidad menos hasta el inventario.
    /// </summary>
    [TestClass]
    public class RecordatorioDiferenciasReposicionTests
    {
        private static readonly DateTime LUNES_30_11 = new DateTime(2026, 11, 30, 15, 19, 0);
        private static readonly DateTime MIERCOLES_2_12 = new DateTime(2026, 12, 2, 8, 50, 0);
        private static readonly DateTime JUEVES_3_12 = new DateTime(2026, 12, 3, 8, 50, 0);

        private static bool SinFestivos(DateTime dia) => false;

        private static DiferenciaReposicionDTO Caso80915(DateTime recepcion)
        {
            return new DiferenciaReposicionDTO
            {
                Id = 1, Empresa = "1", Traspaso = 80915, Origen = "ALG", Destino = "ALC", Producto = "38631", Descripcion = "CONTORNO DE OJOS",
                Enviado = 1, Leido = 0, Diferencia = -1, Estado = EstadosDiferenciaReposicion.PENDIENTE, FechaRecepcion = recepcion,
                Preparador = "NUEVAVISION\\Andre"
            };
        }

        private static DiferenciaReposicionDTO Caso81296(DateTime recepcion)
        {
            return new DiferenciaReposicionDTO
            {
                Id = 2, Empresa = "1", Traspaso = 81296, Origen = "ALC", Destino = "ALG", Producto = "18863",
                Enviado = 1, Leido = 0, Diferencia = -1, Estado = EstadosDiferenciaReposicion.PENDIENTE, FechaRecepcion = recepcion,
                Preparador = "ReposicionAutomatica"
            };
        }

        // ---------------------------------------------------------------- LA REGLA: días laborables

        [TestMethod]
        public void DiasLaborables_RecibidaElLunes_ElMiercolesUnoYElJuevesDos()
        {
            Assert.AreEqual(1, ReglaRecordatorioDiferenciasReposicion.DiasLaborablesSinResolver(LUNES_30_11, MIERCOLES_2_12, SinFestivos));
            Assert.AreEqual(2, ReglaRecordatorioDiferenciasReposicion.DiasLaborablesSinResolver(LUNES_30_11, JUEVES_3_12, SinFestivos));
            Assert.AreEqual(0, ReglaRecordatorioDiferenciasReposicion.DiasLaborablesSinResolver(LUNES_30_11, LUNES_30_11.AddHours(2), SinFestivos));
        }

        [TestMethod]
        public void DiasLaborables_NoCuentanNiElFinDeSemanaNiLosFestivos()
        {
            // Recibida el viernes 4/12; el martes 8/12 es festivo: el miércoles 9/12 solo ha pasado el lunes 7
            Func<DateTime, bool> festivo = d => d.Date == new DateTime(2026, 12, 8);
            Assert.AreEqual(1, ReglaRecordatorioDiferenciasReposicion.DiasLaborablesSinResolver(new DateTime(2026, 12, 4, 12, 0, 0),
                new DateTime(2026, 12, 9, 8, 50, 0), festivo));
        }

        [TestMethod]
        public void Dias_DelParametro_SinValorOMalEscrito_DosPorDefecto()
        {
            Assert.AreEqual(2, ReglaRecordatorioDiferenciasReposicion.Dias(null));
            Assert.AreEqual(2, ReglaRecordatorioDiferenciasReposicion.Dias("abc"));
            Assert.AreEqual(2, ReglaRecordatorioDiferenciasReposicion.Dias("0"));
            Assert.AreEqual(2, ReglaRecordatorioDiferenciasReposicion.Dias("31"));
            Assert.AreEqual(3, ReglaRecordatorioDiferenciasReposicion.Dias(" 3 "));
        }

        // ---------------------------------------------------------------- LA REGLA: qué entra

        [TestMethod]
        public void ARecordar_SoloPendientesConLosDiasCumplidosSinDiscusionAbiertaNiRecordadasHoy()
        {
            DiferenciaReposicionDTO vencida = Caso80915(LUNES_30_11);
            DiferenciaReposicionDTO reciente = Caso81296(new DateTime(2026, 12, 2, 10, 0, 0));
            DiferenciaReposicionDTO resuelta = Caso80915(LUNES_30_11);
            resuelta.Id = 3;
            resuelta.Estado = EstadosDiferenciaReposicion.RESUELTA;
            DiferenciaReposicionDTO enDiscusion = Caso80915(LUNES_30_11);
            enDiscusion.Id = 4;
            enDiscusion.EstadoDiscusion = EstadosDiscusionDiferencia.ABIERTA;
            DiferenciaReposicionDTO yaRecordada = Caso80915(LUNES_30_11);
            yaRecordada.Id = 5;

            List<DiferenciaARecordar> lista = ReglaRecordatorioDiferenciasReposicion.ARecordar(
                new[] { reciente, vencida, resuelta, enDiscusion, yaRecordada }, JUEVES_3_12, 2, SinFestivos,
                new[] { "Diferencia 5 2026-12-03", "Diferencia 1 2026-12-02" });

            CollectionAssert.AreEqual(new[] { 1 }, lista.Select(d => d.Fila.Id).ToList());
            Assert.AreEqual(2, lista[0].DiasLaborables);
        }

        [TestMethod]
        public void ARecordar_ElDiaSiguienteSeVuelveARecordar()
        {
            // Como el recordatorio de autorizaciones (Nesto#657): una vez por día mientras siga pendiente
            List<DiferenciaARecordar> lista = ReglaRecordatorioDiferenciasReposicion.ARecordar(new[] { Caso80915(LUNES_30_11) },
                JUEVES_3_12.AddDays(1), 2, SinFestivos, new[] { ReglaRecordatorioDiferenciasReposicion.Clave(1, JUEVES_3_12) });

            Assert.AreEqual(1, lista.Count);
            Assert.AreEqual(3, lista[0].DiasLaborables);
        }

        // ---------------------------------------------------------------- LA REGLA: a quién y qué

        [TestMethod]
        public void Destinatarios_OrigenAlgete_QuienLaPreparoYAlmacen_SinLaTienda()
        {
            List<string> quienes = ReglaRecordatorioDiferenciasReposicion.Destinatarios(Caso80915(LUNES_30_11),
                new[] { "Pedro", "NUEVAVISION\\andre" }, new[] { "Paloma" });

            CollectionAssert.AreEqual(new[] { "NUEVAVISION\\Andre", "NUEVAVISION\\Pedro" }, quienes);
        }

        [TestMethod]
        public void Destinatarios_OrigenTienda_TambienSuGente_YNadaQueEmpieceConParentesis()
        {
            DiferenciaReposicionDTO fila = Caso81296(LUNES_30_11);
            fila.Preparador = "(desconocido)";

            List<string> quienes = ReglaRecordatorioDiferenciasReposicion.Destinatarios(fila, new[] { "Pedro" }, new[] { "Paloma", "Pedro" });

            CollectionAssert.AreEqual(new[] { "NUEVAVISION\\Pedro", "NUEVAVISION\\Paloma" }, quienes);
        }

        [TestMethod]
        public void Avisos_UnoPorPersonaConTodasLasSuyas()
        {
            var lista = new List<DiferenciaARecordar>
            {
                new DiferenciaARecordar { Fila = Caso80915(LUNES_30_11), DiasLaborables = 2 },
                new DiferenciaARecordar { Fila = Caso81296(LUNES_30_11), DiasLaborables = 2 }
            };

            List<AvisoRecordatorioDiferenciasDTO> avisos = ReglaRecordatorioDiferenciasReposicion.Avisos(lista, new[] { "Pedro" },
                t => t == "ALC" ? new[] { "Paloma" } : null, 2, out Dictionary<int, List<string>> porDiferencia);

            AvisoRecordatorioDiferenciasDTO pedro = avisos.Single(a => a.Usuario == "NUEVAVISION\\Pedro");
            CollectionAssert.AreEqual(new[] { 1, 2 }, pedro.Diferencias);
            Assert.AreEqual("Tiene 2 diferencias de reposición sin resolver desde hace 2 días laborables o más", pedro.Titulo);
            AvisoRecordatorioDiferenciasDTO paloma = avisos.Single(a => a.Usuario == "NUEVAVISION\\Paloma");
            CollectionAssert.AreEqual(new[] { 2 }, paloma.Diferencias);
            Assert.AreEqual("Tiene 1 diferencia de reposición sin resolver desde hace 2 días laborables o más", paloma.Titulo);
            Assert.IsTrue(paloma.Cuerpo.EndsWith(ReglaRecordatorioDiferenciasReposicion.PIE));
            Assert.AreEqual(1, avisos.Count(a => a.Usuario == "NUEVAVISION\\Andre"));
            Assert.AreEqual(4, avisos.Count); // Andre, Pedro, ReposicionAutomatica (como el aviso de la recepción) y Paloma
            CollectionAssert.AreEqual(new[] { "NUEVAVISION\\ReposicionAutomatica", "NUEVAVISION\\Pedro", "NUEVAVISION\\Paloma" }, porDiferencia[2]);
        }

        [TestMethod]
        public void Linea_DeUsted_ConLaReposicionElProductoYLosDias()
        {
            string linea = ReglaRecordatorioDiferenciasReposicion.Linea(new DiferenciaARecordar { Fila = Caso80915(new DateTime(2026, 10, 8, 12, 7, 0)), DiasLaborables = 5 });

            Assert.AreEqual("Reposición 80915 de Algete a Alcobendas, CONTORNO DE OJOS 38631: se recibieron 0 de 1 el 08/10/26 (falta 1 ud.). " +
                "Lleva 5 días laborables sin resolver; se comprueba en Algete.", linea);
        }

        // ---------------------------------------------------------------- el servicio

        private class RepositorioFalso : IRepositorioDiferenciasReposicion
        {
            public List<DiferenciaReposicionDTO> Filas { get; } = new List<DiferenciaReposicionDTO>();
            public string UltimoOrigen { get; private set; } = "sin llamar";

            public Task<T> EnTransaccion<T>(Func<ITransaccionDiferenciasReposicion, Task<T>> trabajo) => throw new NotSupportedException();

            public Task<List<DiferenciaReposicionDTO>> Listar(string empresa, string estado, string origen)
            {
                UltimoOrigen = origen;
                return Task.FromResult(Filas.Where(f => (estado == null || f.Estado == estado) && (origen == null || f.Origen == origen)).ToList());
            }

            public Task<DiferenciaReposicionDTO> Leer(string empresa, int id) => Task.FromResult(Filas.FirstOrDefault(f => f.Id == id));

            public Task<int> ContarPendientes(string empresa, string origen) => Task.FromResult(0);
        }

        private class RastrosFalsos : IRastrosRecordatorioDiferencias
        {
            public List<string> Claves { get; } = new List<string>();
            public Task<List<string>> Desde(DateTime desde) => Task.FromResult(Claves.ToList());
            public Task Apuntar(string clave, string detalle, string usuario)
            {
                Claves.Add(clave);
                return Task.CompletedTask;
            }
        }

        private RepositorioFalso repositorio;
        private RastrosFalsos rastros;
        private IServicioNotificacionesPush notificaciones;

        [TestInitialize]
        public void Inicializar()
        {
            repositorio = new RepositorioFalso();
            repositorio.Filas.Add(Caso80915(LUNES_30_11));
            repositorio.Filas.Add(Caso81296(LUNES_30_11));
            rastros = new RastrosFalsos();
            notificaciones = A.Fake<IServicioNotificacionesPush>();
        }

        private ServicioRecordatorioDiferenciasReposicion Servicio()
        {
            var almacenes = new Dictionary<string, string> { ["Paloma"] = "ALC" };
            var permisos = new ServicioDiferenciasReposicion(repositorio, () => true, (e, u) => almacenes.TryGetValue(u, out string a) ? a : null);
            return new ServicioRecordatorioDiferenciasReposicion(repositorio, null, () => new List<string> { "Pedro" },
                (e, t) => Task.FromResult(t == "ALC" ? new List<string> { "Paloma" } : new List<string>()),
                notificaciones, rastros, SinFestivos, () => 2, permisos);
        }

        private static IPrincipal Usuario(string nombre, params string[] grupos)
        {
            var claims = new List<Claim> { new Claim(ClaimTypes.Name, nombre) };
            claims.AddRange(grupos.Select(g => new Claim(ClaimTypes.Role, "NUEVAVISION\\" + g)));
            return new ClaimsPrincipal(new ClaimsIdentity(claims, "prueba"));
        }

        [TestMethod]
        public async Task Enviar_UnAvisoPorPersonaANestoYAriadna_YElRastroDeCadaDiferencia()
        {
            RecordatorioDiferenciasReposicionDTO resultado = await Servicio().Enviar("1", JUEVES_3_12, null);

            Assert.IsTrue(resultado.Enviado);
            Assert.AreEqual(2, resultado.Diferencias.Count);
            A.CallTo(() => notificaciones.GuardarEnBuzonDeUsuario("NUEVAVISION\\Pedro", Constantes.Aplicaciones.NESTO,
                A<NotificacionPushDTO>.That.Matches(n => n.Tipo == ReglaRecordatorioDiferenciasReposicion.TIPO_NOTIFICACION &&
                    n.Datos["vista"] == "DiferenciasReposicion" && n.Titulo.StartsWith("Tiene 2 diferencias")))).MustHaveHappenedOnceExactly();
            A.CallTo(() => notificaciones.GuardarEnBuzonDeUsuario("Pedro", Constantes.Aplicaciones.ARIADNA, A<NotificacionPushDTO>._)).MustHaveHappenedOnceExactly();
            A.CallTo(() => notificaciones.GuardarEnBuzonDeUsuario("NUEVAVISION\\Paloma", Constantes.Aplicaciones.NESTO, A<NotificacionPushDTO>._)).MustHaveHappenedOnceExactly();
            CollectionAssert.AreEquivalent(new[] { "Diferencia 1 2026-12-03", "Diferencia 2 2026-12-03" }, rastros.Claves);
        }

        [TestMethod]
        public async Task Enviar_DosVecesElMismoDia_LaSegundaNoMandaNada()
        {
            _ = await Servicio().Enviar("1", JUEVES_3_12, null);
            Fake.ClearRecordedCalls(notificaciones);

            RecordatorioDiferenciasReposicionDTO segunda = await Servicio().Enviar("1", JUEVES_3_12.AddHours(2), null);

            Assert.AreEqual(0, segunda.Diferencias.Count);
            Assert.AreEqual(2, segunda.YaRecordadasHoy);
            A.CallTo(() => notificaciones.GuardarEnBuzonDeUsuario(A<string>._, A<string>._, A<NotificacionPushDTO>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task Enviar_AntesDeLosDias_NoMandaNada()
        {
            RecordatorioDiferenciasReposicionDTO resultado = await Servicio().Enviar("1", MIERCOLES_2_12, null);

            Assert.AreEqual(0, resultado.Diferencias.Count);
            A.CallTo(() => notificaciones.GuardarEnBuzonDeUsuario(A<string>._, A<string>._, A<NotificacionPushDTO>._)).MustNotHaveHappened();
            Assert.AreEqual(0, rastros.Claves.Count);
        }

        [TestMethod]
        public async Task Enviar_SiFallaUnAviso_SigueYApuntaElRastro()
        {
            A.CallTo(() => notificaciones.GuardarEnBuzonDeUsuario("NUEVAVISION\\Andre", A<string>._, A<NotificacionPushDTO>._))
                .Throws(new Exception("buzón caído"));
            var errores = new List<Exception>();

            _ = await Servicio().Enviar("1", JUEVES_3_12, errores.Add);

            Assert.AreEqual(1, errores.Count);
            A.CallTo(() => notificaciones.GuardarEnBuzonDeUsuario("NUEVAVISION\\Pedro", Constantes.Aplicaciones.NESTO, A<NotificacionPushDTO>._)).MustHaveHappenedOnceExactly();
            Assert.AreEqual(2, rastros.Claves.Count);
        }

        [TestMethod]
        public async Task Enviar_EnDiscusion_NoEntra()
        {
            var servicio = new ServicioRecordatorioDiferenciasReposicion(repositorio,
                (e, filas) => { foreach (var f in filas.Where(f => f.Id == 2)) { f.EstadoDiscusion = EstadosDiscusionDiferencia.ABIERTA; } return Task.CompletedTask; },
                () => new List<string> { "Pedro" }, null, notificaciones, rastros, SinFestivos, () => 2, null);

            RecordatorioDiferenciasReposicionDTO resultado = await servicio.Enviar("1", JUEVES_3_12, null);

            CollectionAssert.AreEqual(new[] { 1 }, resultado.Diferencias.Select(d => d.Id).ToList());
            Assert.AreEqual(1, resultado.EnDiscusion);
        }

        [TestMethod]
        public async Task Consultar_SoloLeeYConLosPermisosDeLaLista()
        {
            RecordatorioDiferenciasReposicionDTO almacen = await Servicio().Consultar("1", null, Usuario("Pedro", Constantes.GruposSeguridad.ALMACEN), JUEVES_3_12);
            Assert.AreEqual(2, almacen.Diferencias.Count);
            Assert.IsFalse(almacen.Enviado);

            RecordatorioDiferenciasReposicionDTO tienda = await Servicio().Consultar("1", null, Usuario("Paloma"), JUEVES_3_12);
            Assert.AreEqual("ALC", repositorio.UltimoOrigen);
            CollectionAssert.AreEqual(new[] { 2 }, tienda.Diferencias.Select(d => d.Id).ToList());

            _ = await Assert.ThrowsExceptionAsync<UnauthorizedAccessException>(() => Servicio().Consultar("1", "ALG", Usuario("Paloma"), JUEVES_3_12));
            A.CallTo(() => notificaciones.GuardarEnBuzonDeUsuario(A<string>._, A<string>._, A<NotificacionPushDTO>._)).MustNotHaveHappened();
            Assert.AreEqual(0, rastros.Claves.Count);
        }
    }
}
