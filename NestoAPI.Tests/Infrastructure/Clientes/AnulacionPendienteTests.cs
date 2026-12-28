using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Controllers;
using NestoAPI.Infraestructure;
using NestoAPI.Infraestructure.Clientes;
using NestoAPI.Infraestructure.Notificaciones;
using NestoAPI.Infraestructure.PedidosVenta.Permisos;
using NestoAPI.Infraestructure.Seguridad;
using NestoAPI.Infraestructure.Vendedores;
using NestoAPI.Models;
using NestoAPI.Models.Clientes;
using NestoAPI.Tests.Helpers;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Data.Entity;
using System.Data.Entity.Infrastructure;
using System.Linq;
using System.Net;
using System.Security.Claims;
using System.Threading.Tasks;
using System.Web.Http;
using System.Web.Http.Results;

namespace NestoAPI.Tests.Infrastructure.Clientes
{
    /// <summary>
    /// Carlos 28/12/26: un cliente con deuda no se puede anular, y se apuntaba en un papel para anularlo cuando dejara de deber. La regla, el
    /// servicio, el job y los endpoints con un repositorio de prueba; el SQL y el «todo o nada», en CaminosTodoONadaLocalDbTests.
    /// </summary>
    [TestClass]
    public class AnulacionPendienteTests
    {
        private const string LAURA = "NUEVAVISION\\Laura";

        /// <summary>El repositorio en memoria.</summary>
        private class Repositorio : IRepositorioAnulacionPendiente
        {
            public bool Tabla = true;
            public string Interruptor;
            public readonly Dictionary<string, FichaAnulacionPendiente> Fichas = new Dictionary<string, FichaAnulacionPendiente>();
            public readonly Dictionary<string, List<string>> Impiden = new Dictionary<string, List<string>>();
            public readonly List<AnulacionPendienteFila> Filas = new List<AnulacionPendienteFila>();
            public readonly List<string> FallanAlAnular = new List<string>();
            public List<AnulacionPendienteDTO> Lista = new List<AnulacionPendienteDTO>();

            public bool ExisteTabla() => Tabla;
            public string LeerInterruptor() => Interruptor;
            public string DiasAviso;
            public string LeerDiasAviso() => DiasAviso;
            /// <summary>El rastro: (Id de la petición, día).</summary>
            public readonly List<(int Id, DateTime Dia)> Avisadas = new List<(int Id, DateTime Dia)>();
            public DateTime Hoy = new DateTime(2026, 12, 28);
            public Task<HashSet<int>> AvisadasDesde(DateTime desde) => Task.FromResult(new HashSet<int>(Avisadas.Where(a => a.Dia >= desde).Select(a => a.Id)));
            public Task MarcarAvisadas(IEnumerable<AnulacionPendienteFila> filas)
            {
                Avisadas.AddRange(filas.Select(f => (f.Id, Hoy)));
                return Task.CompletedTask;
            }
            public Task<FichaAnulacionPendiente> LeerFicha(string empresa, string cliente, string contacto)
                => Task.FromResult(Fichas.TryGetValue($"{empresa}/{cliente}/{contacto}", out FichaAnulacionPendiente f) ? f : null);
            public Task<List<string>> MotivosParaNoAnular(string empresa, string cliente)
                => Task.FromResult(Impiden.TryGetValue(cliente, out List<string> m) ? m : new List<string>());
            public Task<AnulacionPendienteFila> Leer(int id) => Task.FromResult(Filas.FirstOrDefault(f => f.Id == id));
            public Task<AnulacionPendienteFila> LeerPendiente(string empresa, string cliente, string contacto) => Task.FromResult(Viva(empresa, cliente, contacto));
            public Task<List<AnulacionPendienteFila>> LeerPendientes() => Task.FromResult(Filas.Where(f => f.Estado == "Pendiente").ToList());
            private AnulacionPendienteFila Viva(string e, string c, string k)
                => Filas.FirstOrDefault(f => f.Empresa == e && f.Cliente == c && f.Contacto == k && f.Estado == "Pendiente");
            public Task<bool> Crear(AnulacionPendienteFila fila)
            {
                if (Viva(fila.Empresa, fila.Cliente, fila.Contacto) != null)
                {
                    return Task.FromResult(false);
                }
                fila.Id = Filas.Count + 1;
                fila.Estado = "Pendiente";
                fila.FechaPeticion = new DateTime(2026, 12, 28);
                Filas.Add(fila);
                return Task.FromResult(true);
            }
            public Task<bool> Cerrar(int id, string estado, string usuario, string detalle)
            {
                AnulacionPendienteFila fila = Filas.FirstOrDefault(f => f.Id == id && f.Estado == "Pendiente");
                if (fila == null)
                {
                    return Task.FromResult(false);
                }
                fila.Estado = estado;
                fila.UsuarioResolucion = usuario;
                fila.Detalle = detalle;
                return Task.FromResult(true);
            }
            public Task<List<AnulacionPendienteDTO>> Listar(string empresa, string cliente, string contacto) => Task.FromResult(Lista);
            public async Task<bool> Anular(AnulacionPendienteFila fila, Func<Task> alConfirmar)
            {
                if (FallanAlAnular.Contains(fila.Cliente))
                {
                    throw new InvalidOperationException("fallo provocado");
                }
                Fichas[$"{fila.Empresa}/{fila.Cliente}/{fila.Contacto}"].Estado = -1;
                _ = await Cerrar(fila.Id, "Anulado", ReglaAnulacionPendiente.USUARIO_SISTEMA, null);
                await alConfirmar();
                return true;
            }
        }

        private static Repositorio ConFicha(string cliente = "10001", short? estado = 0, bool debe = true)
        {
            var r = new Repositorio();
            Anadir(r, cliente, estado, debe);
            return r;
        }

        private static void Anadir(Repositorio r, string cliente, short? estado, bool debe)
        {
            r.Fichas[$"1/{cliente}/0"] = new FichaAnulacionPendiente { Estado = estado, Nombre = "CENTRO DE PRUEBA" };
            if (debe)
            {
                r.Impiden[cliente] = new List<string> { "tiene deuda" };
            }
        }

        private static AnulacionPendienteFila Fila(int id, string cliente)
            => new AnulacionPendienteFila { Id = id, Empresa = "1", Cliente = cliente, Contacto = "0", Usuario = LAURA, Estado = "Pendiente", FechaPeticion = new DateTime(2026, 12, 28) };

        private static Task<string> Puede(string contacto) => Task.FromResult<string>(null);
        private static Task<string> NoPuede(string contacto) => Task.FromResult("El cliente lo lleva otro.");

        private static PeticionAnulacionPendienteDTO Peticion(string motivo = null)
            => new PeticionAnulacionPendienteDTO { Contacto = "0", Motivo = motivo, Comentario = "ahora es otra ficha" };

        // ---------- la regla ----------

        [TestMethod]
        public void Encendido_SinFilaSi_ConCeroNo()
        {
            Assert.IsTrue(ReglaAnulacionPendiente.Encendido(null));
            Assert.IsTrue(ReglaAnulacionPendiente.Encendido("1"));
            Assert.IsFalse(ReglaAnulacionPendiente.Encendido("0"));
        }

        [TestMethod]
        public void QueLoImpide_CadaCaso()
        {
            string Texto(short? estado, decimal deuda, int apuntes, int pedidos) => ReglaAnulacionPendiente.QueLoImpide(
                new AnulacionPendienteDTO { EstadoCliente = estado, Deuda = deuda, ApuntesPendientes = apuntes, PedidosSinServir = pedidos });

            Assert.AreEqual("Debe 1.234,50 € (2 apuntes sin liquidar).", Texto(0, 1234.5m, 2, 0));
            Assert.AreEqual("Tiene 10,00 € a su favor (1 apunte sin liquidar) y tiene 1 pedido con productos sin servir.", Texto(0, -10m, 1, 1));
            Assert.AreEqual("Tiene 2 apuntes sin liquidar que suman cero.", Texto(9, 0m, 2, 0));
            Assert.AreEqual("Tiene 3 pedidos con productos sin servir.", Texto(0, 0m, 0, 3));
            Assert.AreEqual("Ya nada lo impide: se anulará esta noche.", Texto(0, 0m, 0, 0));
            StringAssert.StartsWith(Texto(-1, 5m, 1, 0), "La ficha ya está anulada");
            StringAssert.StartsWith(Texto(null, 0m, 0, 0), "La ficha ya no existe");
        }

        [TestMethod]
        public void Aviso_DeUstedConElClienteYElDia()
        {
            NotificacionPushDTO aviso = ReglaAnulacionPendiente.Aviso(Fila(1, "10001"), "CENTRO DE PRUEBA");

            Assert.AreEqual("El cliente 10001 (CENTRO DE PRUEBA), contacto 0, ya no tiene deuda ni productos sin servir y se ha anulado, como usted pidió el 28/12/26.", aviso.Cuerpo);
            Assert.AreEqual("10001", aviso.Datos["cliente"]);
        }

        // ---------- pedirla ----------

        [TestMethod]
        public async Task Pedir_ConDeuda_LaApunta_YRepetirlaNoCreaOtra()
        {
            Repositorio r = ConFicha();
            var servicio = new ServicioAnulacionPendiente(r);

            var primera = await servicio.Pedir("1  ", "10001     ", Peticion("Duplicado"), LAURA, Puede);
            var segunda = await servicio.Pedir("1", "10001", Peticion(), "NUEVAVISION\\Otra", Puede);

            Assert.AreEqual(200, primera.Estado);
            Assert.IsFalse(primera.Datos.YaEstaba);
            Assert.AreEqual(200, segunda.Estado);
            Assert.IsTrue(segunda.Datos.YaEstaba);
            Assert.AreEqual(primera.Datos.Id, segunda.Datos.Id);
            StringAssert.Contains(segunda.Datos.Mensaje, "Ya estaba pedido por Laura el 28/12/26");
            Assert.AreEqual(1, r.Filas.Count);
            Assert.AreEqual(LAURA, r.Filas[0].Usuario);
            Assert.AreEqual("Duplicado", r.Filas[0].Motivo);
            Assert.AreEqual((short?)0, r.Fichas["1/10001/0"].Estado, "la ficha sigue activa");
        }

        [TestMethod]
        public async Task Pedir_LoQueNoSeAdmite()
        {
            async Task<ResultadoCondicionesCliente<RespuestaAnulacionPendienteDTO>> Pide(Repositorio r, Func<string, Task<string>> permiso = null, string motivo = null, string cliente = "10001")
            {
                var resultado = await new ServicioAnulacionPendiente(r).Pedir("1", cliente, Peticion(motivo), LAURA, permiso ?? Puede);
                Assert.AreEqual(0, r.Filas.Count);
                return resultado;
            }

            var sinTabla = await Pide(new Repositorio { Tabla = false });
            Assert.AreEqual(503, sinTabla.Estado);
            Assert.AreEqual("ANULACION_PENDIENTE_SIN_TABLA", sinTabla.Codigo);
            Assert.AreEqual(404, (await Pide(ConFicha(), cliente: "99999")).Estado);
            Assert.AreEqual(403, (await Pide(ConFicha(), NoPuede)).Estado);
            Assert.AreEqual(400, (await Pide(ConFicha(), motivo: "NoEstaEnElCatalogo")).Estado);
            Assert.AreEqual(400, (await Pide(ConFicha(estado: -1))).Estado);
            Assert.AreEqual("CLIENTE_SE_PUEDE_ANULAR_YA", (await Pide(ConFicha(debe: false))).Codigo);
            Repositorio apagado = ConFicha();
            apagado.Interruptor = "0";
            Assert.AreEqual("ANULACION_PENDIENTE_APAGADA", (await Pide(apagado)).Codigo);
        }

        // ---------- cancelarla ----------

        [TestMethod]
        public async Task Cancelar_QuienLaPidio_AunqueNoTengaPermiso_YDosVecesNoFalla()
        {
            Repositorio r = ConFicha();
            r.Filas.Add(Fila(1, "10001"));
            var servicio = new ServicioAnulacionPendiente(r);

            Assert.AreEqual(200, (await servicio.Cancelar("1", "10001", 1, LAURA, NoPuede)).Estado);
            Assert.AreEqual("Cancelada", r.Filas[0].Estado);
            Assert.AreEqual(LAURA, r.Filas[0].UsuarioResolucion);
            Assert.AreEqual(200, (await servicio.Cancelar("1", "10001", 1, LAURA, NoPuede)).Estado);
        }

        [TestMethod]
        public async Task Cancelar_OtroSinPermiso403_DeOtroCliente404_YaAnulada409_SinTabla503()
        {
            Repositorio r = ConFicha();
            r.Filas.Add(Fila(1, "10001"));
            var servicio = new ServicioAnulacionPendiente(r);

            Assert.AreEqual(403, (await servicio.Cancelar("1", "10001", 1, "NUEVAVISION\\Otra", NoPuede)).Estado);
            Assert.AreEqual(404, (await servicio.Cancelar("1", "10002", 1, LAURA, Puede)).Estado);
            Assert.AreEqual("Pendiente", r.Filas[0].Estado);
            r.Filas[0].Estado = "Anulado";
            Assert.AreEqual(409, (await servicio.Cancelar("1", "10001", 1, LAURA, Puede)).Estado);
            r.Tabla = false;
            Assert.AreEqual(503, (await servicio.Cancelar("1", "10001", 1, LAURA, Puede)).Estado);
        }

        // ---------- el job ----------

        private readonly List<Exception> registradas = new List<Exception>();

        private AnulacionPendienteJobsService Job(Repositorio r, IServicioNotificacionesPush avisos = null)
            => new AnulacionPendienteJobsService(r, () => avisos ?? A.Fake<IServicioNotificacionesPush>(), registradas.Add, () => r.Hoy.AddMinutes(30));

        [TestMethod]
        public async Task Job_SinTablaOApagado_NoHaceNadaNiFalla()
        {
            Repositorio r = ConFicha(debe: false);
            r.Filas.Add(Fila(1, "10001"));
            r.Tabla = false;
            Assert.IsNotNull((await Job(r).EjecutarAsync()).Motivo);
            r.Tabla = true;
            r.Interruptor = "0";
            Assert.IsNotNull((await Job(r).EjecutarAsync()).Motivo);

            Assert.AreEqual("Pendiente", r.Filas[0].Estado);
            Assert.AreEqual(0, registradas.Count);
        }

        [TestMethod]
        public async Task Job_AnulaLaQueYaNoDebe_AvisaAQuienLaPidio_YDejaLaQueDebe()
        {
            Repositorio r = ConFicha(debe: false);
            Anadir(r, "10002", 0, debe: true);
            r.Filas.Add(Fila(1, "10001"));
            r.Filas.Add(Fila(2, "10002"));
            var avisos = A.Fake<IServicioNotificacionesPush>();

            ResultadoAnulacionesPendientes resultado = await Job(r, avisos).EjecutarAsync();

            Assert.AreEqual(1, resultado.Anuladas);
            Assert.AreEqual(1, resultado.Esperando);
            Assert.AreEqual("Anulado", r.Filas[0].Estado);
            Assert.AreEqual("Pendiente", r.Filas[1].Estado);
            Assert.AreEqual((short?)0, r.Fichas["1/10002/0"].Estado);
            A.CallTo(() => avisos.GuardarEnBuzonDeUsuario(LAURA, Constantes.Aplicaciones.NESTO, A<NotificacionPushDTO>.That.Matches(n => n.Datos["cliente"] == "10001")))
                .MustHaveHappenedOnceExactly();
            A.CallTo(avisos).Where(c => c.Method.Name == "GuardarEnBuzonDeUsuario").MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public async Task Job_AnuladaAMano_SeCierraSinAvisar_YLaQueNoExisteSeCancela()
        {
            Repositorio r = ConFicha(estado: -1);
            r.Filas.Add(Fila(1, "10001"));
            r.Filas.Add(Fila(2, "10003"));
            var avisos = A.Fake<IServicioNotificacionesPush>();

            Assert.AreEqual(2, (await Job(r, avisos).EjecutarAsync()).Cerradas);

            Assert.AreEqual("Anulado", r.Filas[0].Estado);
            Assert.AreEqual(ReglaAnulacionPendiente.DETALLE_A_MANO, r.Filas[0].Detalle);
            Assert.AreEqual("Cancelada", r.Filas[1].Estado);
            A.CallTo(avisos).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task Job_SiFallaUna_SigueConLasDemas_YVaAElmah()
        {
            Repositorio r = ConFicha(debe: false);
            Anadir(r, "10002", 0, debe: false);
            r.Filas.Add(Fila(1, "10001"));
            r.Filas.Add(Fila(2, "10002"));
            r.FallanAlAnular.Add("10001");

            ResultadoAnulacionesPendientes resultado = await Job(r).EjecutarAsync();

            Assert.AreEqual(1, resultado.Fallidas);
            Assert.AreEqual(1, resultado.Anuladas);
            Assert.AreEqual("Pendiente", r.Filas[0].Estado, "mañana se reintenta");
            StringAssert.Contains(registradas.Single().Message, "10001");
        }

        [TestMethod]
        public async Task Job_SiFallaElAviso_LaFichaQuedaAnulada()
        {
            Repositorio r = ConFicha(debe: false);
            r.Filas.Add(Fila(1, "10001"));
            var avisos = A.Fake<IServicioNotificacionesPush>();
            A.CallTo(avisos).Where(c => c.Method.Name == "GuardarEnBuzonDeUsuario").Throws(new Exception("sin buzón"));

            Assert.AreEqual(1, (await Job(r, avisos).EjecutarAsync()).Anuladas);
            Assert.AreEqual(1, registradas.Count);
        }

        // ---------- las que llevan mucho esperando ----------

        private static List<(string Usuario, NotificacionPushDTO Aviso)> Capturar(IServicioNotificacionesPush avisos)
        {
            var enviados = new List<(string, NotificacionPushDTO)>();
            A.CallTo(() => avisos.GuardarEnBuzonDeUsuario(A<string>._, Constantes.Aplicaciones.NESTO, A<NotificacionPushDTO>._))
                .Invokes((string u, string _, NotificacionPushDTO n) => enviados.Add((u, n)));
            return enviados;
        }

        [TestMethod]
        public async Task Job_LasQueLlevan30Dias_UnAvisoPorPersonaConTodasLasSuyas()
        {
            Repositorio r = ConFicha();
            Anadir(r, "10002", 0, debe: true);
            Anadir(r, "10003", 0, debe: true);
            Anadir(r, "10004", 0, debe: true);
            r.Filas.AddRange(new[] { Fila(1, "10001"), Fila(2, "10002"), Fila(3, "10003"), Fila(4, "10004") });
            r.Filas[1].Usuario = "laura"; // la misma persona, sin dominio
            r.Filas[2].Usuario = "NUEVAVISION\\Otra";
            r.Filas[3].FechaPeticion = new DateTime(2026, 12, 29); // 29 días: aún no
            r.Hoy = new DateTime(2027, 1, 27);
            var avisos = A.Fake<IServicioNotificacionesPush>();
            var enviados = Capturar(avisos);

            ResultadoAnulacionesPendientes resultado = await Job(r, avisos).EjecutarAsync();

            Assert.AreEqual(4, resultado.Esperando);
            Assert.AreEqual(3, resultado.Recordadas);
            Assert.AreEqual(2, enviados.Count);
            var deLaura = enviados.Single(e => e.Usuario.EndsWith("Laura", StringComparison.OrdinalIgnoreCase)).Aviso;
            Assert.AreEqual("2 clientes siguen sin poderse anular", deLaura.Titulo);
            StringAssert.Contains(deLaura.Cuerpo, "• Cliente 10001 (CENTRO DE PRUEBA), contacto 0, pedido el 28/12/26. tiene deuda");
            StringAssert.Contains(deLaura.Cuerpo, "Cliente 10002");
            Assert.IsFalse(deLaura.Cuerpo.Contains("10003"));
            Assert.AreEqual("El cliente 10003 sigue sin poderse anular", enviados.Single(e => e.Usuario.EndsWith("Otra")).Aviso.Titulo);
            CollectionAssert.AreEquivalent(new[] { 1, 2, 3 }, r.Avisadas.Select(a => a.Id).ToList());
        }

        [TestMethod]
        public async Task Job_LaMismaPeticion_NoSeRepiteHastaPasadosOtrosNDias()
        {
            Repositorio r = ConFicha();
            r.DiasAviso = "10";
            r.Filas.Add(Fila(1, "10001"));
            var avisos = A.Fake<IServicioNotificacionesPush>();
            var enviados = Capturar(avisos);
            var dias = new List<int>();
            for (int d = 0; d <= 31; d++)
            {
                r.Hoy = new DateTime(2026, 12, 28).AddDays(d);
                int antes = enviados.Count;
                _ = await Job(r, avisos).EjecutarAsync();
                if (enviados.Count > antes)
                {
                    dias.Add(d);
                }
            }
            CollectionAssert.AreEqual(new[] { 10, 20, 30 }, dias);
        }

        [TestMethod]
        public async Task Job_ConDiasACero_NoSeRecuerda_YSiFallaElAvisoNoSeApunta()
        {
            Repositorio r = ConFicha();
            r.Filas.Add(Fila(1, "10001"));
            r.Hoy = new DateTime(2027, 6, 1);
            r.DiasAviso = "0";
            var avisos = A.Fake<IServicioNotificacionesPush>();
            _ = await Job(r, avisos).EjecutarAsync();
            A.CallTo(avisos).MustNotHaveHappened();

            r.DiasAviso = null;
            A.CallTo(avisos).Where(c => c.Method.Name == "GuardarEnBuzonDeUsuario").Throws(new Exception("sin buzón"));
            ResultadoAnulacionesPendientes resultado = await Job(r, avisos).EjecutarAsync();
            Assert.AreEqual(0, resultado.Recordadas);
            Assert.AreEqual(1, resultado.Esperando);
            Assert.AreEqual(0, r.Avisadas.Count, "mañana se reintenta");
            Assert.AreEqual(1, registradas.Count);
        }

        [TestMethod]
        public void DiasAviso_SinFilaONoValido30_YElAvisoTieneTope()
        {
            Assert.AreEqual(30, ReglaAnulacionPendiente.DiasAviso(null));
            Assert.AreEqual(30, ReglaAnulacionPendiente.DiasAviso("un mes"));
            Assert.AreEqual(30, ReglaAnulacionPendiente.DiasAviso("-1"));
            Assert.AreEqual(0, ReglaAnulacionPendiente.DiasAviso("0 "));
            Assert.AreEqual(45, ReglaAnulacionPendiente.DiasAviso(" 45"));

            NotificacionPushDTO aviso = ReglaAnulacionPendiente.AvisoEspera(Enumerable.Range(1, 23)
                .Select(i => new AnulacionEsperando { Fila = Fila(i, $"{10000 + i}"), Motivos = new List<string> { "tiene deuda" } }).ToList());
            StringAssert.Contains(aviso.Cuerpo, "… y 3 más");
            Assert.IsFalse(aviso.Cuerpo.Contains("10021"));
        }

        // ---------- los endpoints ----------

        private static DbSet<T> Tabla<T>(params T[] filas) where T : class
        {
            IQueryable<T> datos = filas.AsQueryable();
            DbSet<T> set = A.Fake<DbSet<T>>(o => o.Implements<IQueryable<T>>().Implements<IDbAsyncEnumerable<T>>());
            A.CallTo(() => ((IDbAsyncEnumerable<T>)set).GetAsyncEnumerator()).ReturnsLazily(() => new TestDbAsyncEnumerator<T>(datos.GetEnumerator()));
            A.CallTo(() => ((IQueryable<T>)set).Provider).Returns(new TestDbAsyncQueryProvider<T>(datos.Provider));
            A.CallTo(() => ((IQueryable<T>)set).Expression).Returns(datos.Expression);
            A.CallTo(() => ((IQueryable<T>)set).ElementType).Returns(datos.ElementType);
            A.CallTo(() => ((IQueryable<T>)set).GetEnumerator()).ReturnsLazily(() => datos.GetEnumerator());
            return set;
        }

        private static ClientesController Controlador(Repositorio r, IGestorClientes gestor = null, string vendedor = null, params string[] grupos)
        {
            NVEntities db = A.Fake<NVEntities>();
            DbSet<Cliente> clientes = Tabla(new Cliente { Empresa = "1", Nº_Cliente = "10001", Contacto = "0", Estado = 0, Vendedor = "JE", ClientePrincipal = true });
            DbSet<ExtractoCliente> extracto = Tabla(new ExtractoCliente { Empresa = "1", Número = "10001", Contacto = "0", ImportePdte = 50m });
            DbSet<LinPedidoVta> lineas = Tabla<LinPedidoVta>();
            DbSet<VendedorClienteGrupoProducto> grupo = Tabla<VendedorClienteGrupoProducto>();
            A.CallTo(() => db.Clientes).Returns(clientes);
            A.CallTo(() => db.ExtractosCliente).Returns(extracto);
            A.CallTo(() => db.LinPedidoVtas).Returns(lineas);
            A.CallTo(() => db.VendedoresClientesGruposProductos).Returns(grupo);
            var vendedores = A.Fake<IServicioVendedores>();
            A.CallTo(() => vendedores.VendedoresEquipoString(A<string>._, A<string>._)).Returns(Task.FromResult(new List<string> { vendedor }));
            var identidad = new ClaimsIdentity(new[] { new Claim(ClaimTypes.Name, LAURA) }, "test");
            identidad.AddClaims(grupos.Select(g => new Claim(ClaimTypes.Role, "NUEVAVISION\\" + g)));
            if (vendedor != null)
            {
                identidad.AddClaim(new Claim("Vendedor", vendedor));
            }
            return new ClientesController(gestor ?? A.Fake<IGestorClientes>(), vendedores, A.Fake<IGestorSincronizacion>(), null, db)
            {
                RepositorioAnulacionPendiente = r,
                UsuarioParaAnulaciones = _ => Task.FromResult(new UsuarioAccesoPedido
                {
                    Usuario = "laura", Vendedor = vendedor, Grupos = grupos.ToList(),
                    // JF es la jefa de JE
                    Equipo = vendedor == "JF" ? new List<string> { "JF", "JE" } : vendedor == null ? new List<string>() : new List<string> { vendedor }
                }),
                User = new ClaimsPrincipal(identidad)
            };
        }

        private static (HttpStatusCode Codigo, JObject Cuerpo) Leer(IHttpActionResult resultado)
        {
            var contenido = (NegotiatedContentResult<object>)resultado;
            return (contenido.StatusCode, JObject.FromObject(contenido.Content));
        }

        private static ClienteDTO Anular() => new ClienteDTO { empresa = "1", cliente = "10001", contacto = "0", estado = -1 };

        [TestMethod]
        public async Task Put_AnularConDeuda_SigueSiendo400ConSuMensaje_YOfreceLaDiferida()
        {
            var (codigo, cuerpo) = Leer(await Controlador(ConFicha(), null, "JE").PutCliente(Anular()));

            Assert.AreEqual(HttpStatusCode.BadRequest, codigo);
            StringAssert.Contains((string)cuerpo["Message"], "50,00 € en la empresa 1");
            Assert.AreEqual("CLIENTE_NO_ANULABLE", (string)cuerpo["Codigo"]);
            Assert.IsTrue((bool)cuerpo["details"]["puedeAnularCuandoNoDeba"]);
        }

        [TestMethod]
        public async Task Put_AnularConDeuda_SinTablaOApagado_ElErrorDeSiempre()
        {
            var sinTabla = await Controlador(new Repositorio { Tabla = false }, null, "JE").PutCliente(Anular());
            var apagado = await Controlador(new Repositorio { Interruptor = "0" }, null, "JE").PutCliente(Anular());

            Assert.IsInstanceOfType(sinTabla, typeof(BadRequestErrorMessageResult));
            Assert.IsInstanceOfType(apagado, typeof(BadRequestErrorMessageResult));
        }

        [TestMethod]
        public async Task DejarDeVisitar_PasarANuloConDeuda_TambienOfrece_YLasDemasValidacionesNo()
        {
            var peticion = new ClienteCrear { Empresa = "1", Cliente = "10001", Contacto = "0" };
            var gestor = A.Fake<IGestorClientes>();
            A.CallTo(() => gestor.DejarDeVisitar(A<NVEntities>._, A<ClienteCrear>._)).Throws(new ClienteNoAnulableException("tiene deuda", "2  "));
            var (codigo, cuerpo) = Leer(await Controlador(ConFicha(), gestor).DejarDeVisitar(peticion));
            Assert.AreEqual(HttpStatusCode.BadRequest, codigo);
            Assert.AreEqual("tiene deuda", (string)cuerpo["Message"]);
            Assert.AreEqual("2", (string)cuerpo["details"]["contacto"], "el contacto que se iba a anular");
            Assert.IsTrue((bool)cuerpo["details"]["puedeAnularCuandoNoDeba"]);

            A.CallTo(() => gestor.DejarDeVisitar(A<NVEntities>._, A<ClienteCrear>._)).Throws(new ValidationException("otra cosa"));
            Assert.IsInstanceOfType(await Controlador(ConFicha(), gestor).DejarDeVisitar(peticion), typeof(BadRequestErrorMessageResult));
        }

        [TestMethod]
        public async Task Post_ElMismoPermisoQueAnular()
        {
            Repositorio r = ConFicha();

            var (codigo, _) = Leer(await Controlador(r, null, "OT").PostAnulacionPendiente("1", "10001", Peticion()));
            Assert.AreEqual(HttpStatusCode.Forbidden, codigo, "la ficha la lleva JE");
            Assert.AreEqual(0, r.Filas.Count);

            var bien = await Controlador(r, null, "JE").PostAnulacionPendiente("1", "10001", Peticion());
            Assert.IsInstanceOfType(bien, typeof(OkNegotiatedContentResult<RespuestaAnulacionPendienteDTO>));
            Assert.AreEqual(LAURA, r.Filas.Single().Usuario);
        }

        [TestMethod]
        public async Task Endpoints_SinTabla_503ConSuCodigo()
        {
            ClientesController c = Controlador(new Repositorio { Tabla = false }, null, null, "Administración");
            foreach (IHttpActionResult resultado in new[]
            {
                await c.PostAnulacionPendiente("1", "10001", Peticion()), await c.DeleteAnulacionPendiente("1", "10001", 1), await c.GetAnulacionesPendientes()
            })
            {
                var (codigo, cuerpo) = Leer(resultado);
                Assert.AreEqual(HttpStatusCode.ServiceUnavailable, codigo);
                Assert.AreEqual("ANULACION_PENDIENTE_SIN_TABLA", (string)cuerpo["Codigo"]);
            }
        }

        [TestMethod]
        public async Task Get_CadaPeticionDiceQueLoImpide()
        {
            Repositorio r = ConFicha();
            r.Lista.Add(new AnulacionPendienteDTO { Id = 1, EstadoCliente = 0, Deuda = 50m, ApuntesPendientes = 1 });

            var lista = (OkNegotiatedContentResult<List<AnulacionPendienteDTO>>)await Controlador(r, null, null, "Administración").GetAnulacionesPendientes();

            Assert.AreEqual("Debe 50,00 € (1 apunte sin liquidar).", lista.Content.Single().QueLoImpide);
        }

        private static async Task<string> Ve(string vendedor, params string[] grupos)
        {
            Repositorio r = ConFicha();
            r.Lista.Add(new AnulacionPendienteDTO { Id = 1, Vendedor = "JE" });
            r.Lista.Add(new AnulacionPendienteDTO { Id = 2, Vendedor = "OT", VendedorPeluqueria = "PQ" });
            r.Lista.Add(new AnulacionPendienteDTO { Id = 3, Vendedor = "NV" });
            IHttpActionResult resultado = await Controlador(r, null, vendedor, grupos).GetAnulacionesPendientes();
            if (resultado is OkNegotiatedContentResult<List<AnulacionPendienteDTO>> ok)
            {
                return string.Join(",", ok.Content.Select(a => a.Id));
            }
            var (codigo, cuerpo) = Leer(resultado);
            Assert.AreEqual("ANULACIONES_PENDIENTES_SIN_PERMISO", (string)cuerpo["Codigo"]);
            return ((int)codigo).ToString();
        }

        [TestMethod]
        public async Task Get_QuienVeCadaUna()
        {
            Assert.AreEqual("1", await Ve("JE"), "el vendedor, las de sus fichas");
            Assert.AreEqual("1", await Ve("JF"), "la jefa de ventas, las de su equipo");
            Assert.AreEqual("2", await Ve("PQ"), "el vendedor de peluquería del contacto");
            Assert.AreEqual("", await Ve("ZZ"), "un vendedor sin ninguna, lista vacía");
            Assert.AreEqual("1,2,3", await Ve(null, "Dirección"));
            Assert.AreEqual("1,2,3", await Ve(null, "Administración"));
            Assert.AreEqual("1,2,3", await Ve("JE", "Informática"));
            Assert.AreEqual("403", await Ve(null, "Almacén"));
            Assert.AreEqual("403", await Ve(null, "Tiendas"));
            Assert.AreEqual("403", await Ve(null));
        }

        [TestMethod]
        public async Task Get_DeUnaFicha_LaVeCualquierEmpleado()
        {
            Repositorio r = ConFicha();
            r.Lista.Add(new AnulacionPendienteDTO { Id = 1, Vendedor = "JE" });
            ClientesController c = Controlador(r, null, null, "Almacén");
            c.UsuarioParaAnulaciones = _ => throw new InvalidOperationException("con cliente no hace falta saber quién es");

            var lista = (OkNegotiatedContentResult<List<AnulacionPendienteDTO>>)await c.GetAnulacionesPendientes("1", "10001", "0");

            Assert.AreEqual(1, lista.Content.Single().Id);
        }

        [TestMethod]
        public void Endpoints_PidenTokenYNoSonDeLaTienda()
        {
            foreach (string accion in new[] { nameof(ClientesController.PostAnulacionPendiente), nameof(ClientesController.DeleteAnulacionPendiente), nameof(ClientesController.GetAnulacionesPendientes) })
            {
                object[] atributos = typeof(ClientesController).GetMethod(accion).GetCustomAttributes(true);
                Assert.IsTrue(atributos.OfType<AuthorizeAttribute>().Any(), accion);
                Assert.IsTrue(atributos.OfType<CerradoAClientesTiendaAttribute>().Any(), accion);
            }
        }
    }
}
