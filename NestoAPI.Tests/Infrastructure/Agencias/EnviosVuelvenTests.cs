using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Controllers;
using NestoAPI.Infraestructure.Agencias;
using NestoAPI.Infraestructure.PedidosVenta;
using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Security.Claims;
using System.Threading.Tasks;
using System.Web.Http;
using System.Web.Http.Results;

namespace NestoAPI.Tests.Infrastructure.Agencias
{
    /// <summary>
    /// Sugerencia 1552 (Aida, Carlos 02/12/26): Logística marca que un envío INCIDENTADO «vuelve» (la agencia lo trae de vuelta) y
    /// sale en Agencias › Devueltos sin esperar a que la agencia lo ponga en devuelto; lo que se hará al llegar se apunta antes con
    /// Reenviar o Abonar. Quién y cuándo, en EnviosAgenciaVuelve y en la historia del envío.
    /// </summary>
    [TestClass]
    public class EnviosVuelvenTests
    {
        private const int ENVIO = 251400;
        private const string USUARIO = @"NUEVAVISION\Aida";

        private DatosFalsos datos;
        private ServicioEnviosVuelven servicio;

        [TestInitialize]
        public void Setup()
        {
            datos = new DatosFalsos();
            servicio = new ServicioEnviosVuelven(datos);
        }

        private static EnviosAgencia Envio(short estado = Constantes.Agencias.ESTADO_INCIDENTADO) => new EnviosAgencia
        {
            Numero = ENVIO,
            Empresa = "1  ",
            Pedido = 925200,
            Estado = estado
        };

        // ===== La regla de qué sale en Devueltos =====

        [DataTestMethod]
        [DataRow(Constantes.Agencias.ESTADO_DEVUELTO, false, false, null, true, DisplayName = "Devuelto: siempre")]
        [DataRow(Constantes.Agencias.ESTADO_INCIDENTADO, false, false, null, false, DisplayName = "Incidentado sin marcar: no")]
        [DataRow(Constantes.Agencias.ESTADO_INCIDENTADO, false, false, DecisionesReenvio.ABONAR, false, DisplayName = "Incidentado con decisión pero sin marcar: no")]
        [DataRow(Constantes.Agencias.ESTADO_INCIDENTADO, true, false, null, true, DisplayName = "Incidentado marcado «vuelve»: sí")]
        [DataRow(Constantes.Agencias.ESTADO_INCIDENTADO, false, true, null, true, DisplayName = "Incidentado cuya caja ya ha vuelto: sí")]
        [DataRow(Constantes.Agencias.ESTADO_ENTREGADO, false, false, DecisionesReenvio.ENTREGADO_POR_LA_AGENCIA, true, DisplayName = "Entregado por la agencia tras reenviar: como siempre")]
        [DataRow(Constantes.Agencias.ESTADO_ENTREGADO, true, false, null, false, DisplayName = "Marcado pero acabó entregado: no")]
        public void SaleEnDevueltos(short estado, bool vuelve, bool haVuelto, string decision, bool esperado)
        {
            Assert.AreEqual(esperado, ReglasVuelve.SaleEnDevueltos(estado, vuelve, haVuelto, decision));
        }

        [DataTestMethod]
        [DataRow(DecisionesReenvio.SIN_DECIDIR, "Apunte ya qué hacer cuando llegue")]
        [DataRow(DecisionesReenvio.ABONAR, "Al llegar se abonará")]
        [DataRow(DecisionesReenvio.REENVIAR, "su reenvío es el envío 300000")]
        public void TextoDecision_DiceLoApuntado(string decision, string esperado)
        {
            StringAssert.Contains(ReglasVuelve.TextoDecision(decision, decision == DecisionesReenvio.REENVIAR ? 300000 : (int?)null), esperado);
        }

        // ===== Marcar =====

        [TestMethod]
        public async Task Marcar_Incidentado_GuardaQuienYCuandoYLaHistoria()
        {
            datos.Envios[ENVIO] = Envio();

            ResultadoVuelve r = await servicio.MarcarAsync(ENVIO, USUARIO);

            Assert.AreEqual(TipoResultadoVuelve.Correcto, r.Tipo, r.Mensaje);
            Assert.IsTrue(r.Envio.Vuelve);
            Assert.IsFalse(r.Envio.SinCambios);
            Assert.AreEqual(USUARIO, r.Envio.UsuarioVuelve);
            Assert.IsNotNull(r.Envio.FechaVuelve);
            Assert.AreEqual(925200, r.Envio.Pedido);
            Assert.AreEqual(DecisionesReenvio.SIN_DECIDIR, r.Envio.Decision);
            Assert.AreEqual(USUARIO, datos.Repo.Filas[ENVIO].Usuario);
            Assert.AreEqual(ReglasVuelve.HISTORIA_MARCAR, datos.Repo.Historia.Single());
            Assert.AreEqual($"Envío {ENVIO} marcado: solicitada la devolución a origen. Ya sale en Agencias › Devueltos. " +
                "Apunte ya qué hacer cuando llegue: volver a enviarlo o abonarlo.", r.Mensaje);
        }

        [TestMethod]
        public async Task Marcar_ConLaDecisionYaApuntada_LaDice()
        {
            datos.Envios[ENVIO] = Envio();
            datos.Reenvios.Filas[ENVIO] = new RegistroReenvioEnvio { EnvioOrigen = ENVIO, Decision = DecisionesReenvio.ABONAR, Usuario = "Santi" };

            ResultadoVuelve r = await servicio.MarcarAsync(ENVIO, USUARIO);

            Assert.AreEqual(DecisionesReenvio.ABONAR, r.Envio.Decision);
            StringAssert.Contains(r.Mensaje, "Al llegar se abonará");
        }

        [TestMethod]
        public async Task Marcar_DosVeces_Idempotente_ConLaMarcaOriginal()
        {
            datos.Envios[ENVIO] = Envio();
            await servicio.MarcarAsync(ENVIO, "Laura");

            ResultadoVuelve r = await servicio.MarcarAsync(ENVIO, USUARIO);

            Assert.AreEqual(TipoResultadoVuelve.Correcto, r.Tipo);
            Assert.IsTrue(r.Envio.SinCambios);
            Assert.AreEqual("Laura", r.Envio.UsuarioVuelve, "la marca original");
            Assert.AreEqual(1, datos.Repo.Historia.Count, "una sola línea de historia");
            StringAssert.Contains(r.Mensaje, $"El envío {ENVIO} ya tenía solicitada la devolución a origen (Laura, ");
        }

        [TestMethod]
        public async Task Marcar_Devuelto_409YaDevuelto()
        {
            datos.Envios[ENVIO] = Envio(Constantes.Agencias.ESTADO_DEVUELTO);

            ResultadoVuelve r = await servicio.MarcarAsync(ENVIO, USUARIO);

            Assert.AreEqual(TipoResultadoVuelve.Conflicto, r.Tipo);
            Assert.AreEqual(ResultadoVuelve.CODIGO_YA_DEVUELTO, r.Codigo);
            Assert.AreEqual(0, datos.Repo.Filas.Count);
        }

        [DataTestMethod]
        [DataRow(Constantes.Agencias.ESTADO_TRAMITADO)]
        [DataRow(Constantes.Agencias.ESTADO_ENTREGADO)]
        [DataRow(Constantes.Agencias.ESTADO_EN_CURSO)]
        public async Task Marcar_NoIncidentado_409(int estado)
        {
            datos.Envios[ENVIO] = Envio((short)estado);

            ResultadoVuelve r = await servicio.MarcarAsync(ENVIO, USUARIO);

            Assert.AreEqual(ResultadoVuelve.CODIGO_NO_INCIDENTADO, r.Codigo);
            Assert.AreEqual(0, datos.Repo.Filas.Count);
            Assert.AreEqual($"El envío {ENVIO} no está incidentado: solo se solicita la devolución a origen de un envío incidentado.", r.Mensaje);
        }

        [TestMethod]
        public async Task Marcar_NoExiste_404()
        {
            Assert.AreEqual(TipoResultadoVuelve.NoEncontrado, (await servicio.MarcarAsync(9, USUARIO)).Tipo);
        }

        [TestMethod]
        public async Task SinScript_503EnMarcarYDesmarcar()
        {
            datos.Repo.Tabla = false;
            datos.Envios[ENVIO] = Envio();

            ResultadoVuelve marcar = await servicio.MarcarAsync(ENVIO, USUARIO);
            ResultadoVuelve desmarcar = await servicio.DesmarcarAsync(ENVIO, USUARIO);

            Assert.AreEqual(TipoResultadoVuelve.SinTabla, marcar.Tipo);
            Assert.AreEqual(TipoResultadoVuelve.SinTabla, desmarcar.Tipo);
            StringAssert.Contains(marcar.Mensaje, "Issue1552_EnviosAgenciaVuelve.sql");
        }

        // ===== Quitar la marca =====

        [TestMethod]
        public async Task Desmarcar_QuitaLaFilaYDejaRastroDeQuienLaPuso()
        {
            datos.Envios[ENVIO] = Envio();
            await servicio.MarcarAsync(ENVIO, "Laura");

            ResultadoVuelve r = await servicio.DesmarcarAsync(ENVIO, USUARIO);

            Assert.AreEqual(TipoResultadoVuelve.Correcto, r.Tipo);
            Assert.IsFalse(r.Envio.Vuelve);
            Assert.IsFalse(r.Envio.SinCambios);
            Assert.IsFalse(datos.Repo.Filas.ContainsKey(ENVIO));
            Assert.AreEqual(USUARIO, datos.Repo.UsuarioDesmarca);
            StringAssert.Contains(datos.Repo.Historia.Last(), "Se quita la devolución a origen solicitada del envío incidentado (solicitada por Laura");
            StringAssert.Contains(r.Mensaje, $"Quitada la devolución solicitada del envío {ENVIO}");
            StringAssert.Contains(r.Mensaje, "lo apuntado para cuando llegue se mantiene");
        }

        [TestMethod]
        public async Task Desmarcar_SinMarca_SinCambios()
        {
            datos.Envios[ENVIO] = Envio();

            ResultadoVuelve r = await servicio.DesmarcarAsync(ENVIO, USUARIO);

            Assert.AreEqual(TipoResultadoVuelve.Correcto, r.Tipo);
            Assert.IsTrue(r.Envio.SinCambios);
            Assert.AreEqual(0, datos.Repo.Historia.Count);
            Assert.AreEqual($"El envío {ENVIO} no tenía solicitada la devolución a origen.", r.Mensaje);
        }

        // ===== El controlador =====

        private static ClaimsPrincipal Usuario(string nombre, string grupo = null, string vendedor = null)
        {
            var claims = new List<Claim> { new Claim(ClaimTypes.Name, nombre) };
            if (grupo != null)
            {
                claims.Add(new Claim(ClaimTypes.Role, grupo));
            }
            if (vendedor != null)
            {
                claims.Add(new Claim("Vendedor", vendedor));
            }
            return new ClaimsPrincipal(new ClaimsIdentity(claims, "Bearer"));
        }

        private EnviosAgenciasController ControladorDe(ClaimsPrincipal usuario) => new EnviosAgenciasController(A.Fake<NVEntities>())
        {
            ServicioVuelven = servicio,
            User = usuario,
            ComercialesDelEnvio = id => Task.FromResult(new ComercialesPedido
            {
                UsuarioPedido = "Pilar",
                Comerciales = new List<ComercialPedido> { new ComercialPedido { Vendedor = "JE", Usuarios = new List<string> { @"NUEVAVISION\Jesus" } } }
            })
        };

        private static int Estado(IHttpActionResult r)
            => r.GetType().GetProperty("StatusCode") is System.Reflection.PropertyInfo p ? (int)(HttpStatusCode)p.GetValue(r) : 200;

        private static string Contenido(IHttpActionResult r) => r.GetType().GetProperty("Content")?.GetValue(r)?.ToString();

        [DataTestMethod]
        [DataRow("Aida", Constantes.GruposSeguridad.ADMINISTRACION, null, 200, DisplayName = "Logística (Administración)")]
        [DataRow("Andre", Constantes.GruposSeguridad.ALMACEN, null, 200, DisplayName = "Almacén")]
        [DataRow("Carlos", Constantes.GruposSeguridad.DIRECCION, null, 200, DisplayName = "Dirección")]
        [DataRow(@"NUEVAVISION\Pilar", null, null, 200, DisplayName = "Quien hizo el pedido")]
        [DataRow("jesus", null, "JE", 200, DisplayName = "Su vendedor")]
        [DataRow("otro", null, "XX", 403, DisplayName = "Otro vendedor no")]
        public async Task Controlador_QuienPuedeMarcarVuelve(string nombre, string grupo, string vendedor, int esperado)
        {
            datos.Envios[ENVIO] = Envio();
            EnviosAgenciasController c = ControladorDe(Usuario(nombre, grupo, vendedor));

            IHttpActionResult marcar = await c.MarcarVuelve(ENVIO);
            IHttpActionResult desmarcar = await c.DesmarcarVuelve(ENVIO);

            Assert.AreEqual(esperado, Estado(marcar));
            Assert.AreEqual(esperado, Estado(desmarcar));
            if (esperado == 403)
            {
                StringAssert.Contains(Contenido(marcar), "Solo pueden solicitar la devolución a origen de un envío incidentado");
                Assert.AreEqual(0, datos.Repo.Historia.Count);
            }
        }

        [TestMethod]
        public async Task Controlador_Codigos_404_409_503()
        {
            EnviosAgenciasController c = ControladorDe(Usuario("Aida", Constantes.GruposSeguridad.ADMINISTRACION));

            Assert.AreEqual(404, Estado(await c.MarcarVuelve(9)));
            datos.Envios[ENVIO] = Envio(Constantes.Agencias.ESTADO_DEVUELTO);
            IHttpActionResult conflicto = await c.MarcarVuelve(ENVIO);
            Assert.AreEqual(409, Estado(conflicto));
            StringAssert.Contains(Contenido(conflicto), ResultadoVuelve.CODIGO_YA_DEVUELTO);
            datos.Repo.Tabla = false;
            Assert.AreEqual(503, Estado(await c.MarcarVuelve(ENVIO)));
            Assert.AreEqual(503, Estado(await c.DesmarcarVuelve(ENVIO)));
        }

        [TestMethod]
        public async Task Controlador_Correcto_DevuelveElDTOConElUsuarioDelToken()
        {
            datos.Envios[ENVIO] = Envio();

            var r = await ControladorDe(Usuario(USUARIO, Constantes.GruposSeguridad.ADMINISTRACION)).MarcarVuelve(ENVIO)
                as OkNegotiatedContentResult<EnvioVuelveDTO>;

            Assert.IsNotNull(r);
            Assert.IsTrue(r.Content.Vuelve);
            Assert.AreEqual(USUARIO, datos.Repo.Filas[ENVIO].Usuario);
        }

        [TestMethod]
        public async Task Controlador_TokenDeClienteDeLaTienda_403()
        {
            var c = new EnviosAgenciasController(A.Fake<NVEntities>())
            {
                ServicioVuelven = servicio,
                User = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim("cliente", "15191") }, "Bearer"))
            };

            Assert.AreEqual(403, Estado(await c.MarcarVuelve(ENVIO)));
            Assert.AreEqual(403, Estado(await c.DesmarcarVuelve(ENVIO)));
            Assert.AreEqual(403, Estado(await c.GetIncidentadosConDecision("1")));
        }

        // ===== Falsos =====

        internal sealed class RepoVuelvenFalso : IRepositorioEnviosVuelven
        {
            public bool Tabla { get; set; } = true;
            public Dictionary<int, RegistroVuelve> Filas { get; } = new Dictionary<int, RegistroVuelve>();
            public List<string> Historia { get; } = new List<string>();
            public string UsuarioDesmarca { get; private set; }

            public bool TablaDisponible() => Tabla;

            public Task<RegistroVuelve> LeerAsync(int envio) => Task.FromResult(Filas.TryGetValue(envio, out RegistroVuelve r) ? r : null);

            public Task<Dictionary<int, RegistroVuelve>> LeerAsync(IEnumerable<int> envios)
                => Task.FromResult(envios.Where(Filas.ContainsKey).Distinct().ToDictionary(n => n, n => Filas[n]));

            public Task<bool> MarcarAsync(RegistroVuelve registro, string observacionesHistoria)
            {
                if (Filas.ContainsKey(registro.Envio))
                {
                    return Task.FromResult(false);
                }
                Filas[registro.Envio] = new RegistroVuelve { Envio = registro.Envio, Usuario = registro.Usuario, Fecha = new DateTime(2026, 12, 2, 10, 0, 0) };
                Historia.Add(observacionesHistoria);
                return Task.FromResult(true);
            }

            public Task<bool> DesmarcarAsync(int envio, string usuario, string observacionesHistoria)
            {
                if (!Filas.Remove(envio))
                {
                    return Task.FromResult(false);
                }
                UsuarioDesmarca = usuario;
                Historia.Add(observacionesHistoria);
                return Task.FromResult(true);
            }
        }

        private sealed class ReenviosFalso : IRepositorioReenviosEnvio
        {
            public Dictionary<int, RegistroReenvioEnvio> Filas { get; } = new Dictionary<int, RegistroReenvioEnvio>();
            public bool TablaDisponible() => true;
            public Task<RegistroReenvioEnvio> LeerAsync(int envioOrigen) => Task.FromResult(Filas.TryGetValue(envioOrigen, out RegistroReenvioEnvio f) ? f : null);
            public Task<Dictionary<int, RegistroReenvioEnvio>> LeerAsync(IEnumerable<int> enviosOrigen)
                => Task.FromResult(enviosOrigen.Where(Filas.ContainsKey).ToDictionary(n => n, n => Filas[n]));
            public Task<bool> InsertarAsync(RegistroReenvioEnvio registro) => Task.FromResult(false);
            public Task<List<int>> LeerOrigenesConDecisionAsync(string decision) => Task.FromResult(new List<int>());
            public Task<ResultadoAnulacionReenvio> AnularPorEntregaAsync(int envioOrigen, int envioNuevo, string usuario, string observaciones)
                => Task.FromResult(ResultadoAnulacionReenvio.SinReenvioPendiente);
            public Task<ResultadoAnulacionReenvio> AnularReenvioPorCambioAsync(int envioOrigen, int envioNuevo, string decisionNueva, string usuario, string observaciones)
                => Task.FromResult(ResultadoAnulacionReenvio.SinReenvioPendiente);
            public Task<bool> QuitarDecisionAsync(int envioOrigen, string decisionActual, string usuario, string observaciones) => Task.FromResult(false);
            public Task<bool> SustituirPorReenvioAsync(RegistroReenvioEnvio registro, string decisionAnterior) => Task.FromResult(false);
            public Task<bool> PasarAEntregadoPorLaAgenciaAsync(int envioOrigen, string decisionActual, string usuario, string observaciones) => Task.FromResult(false);
        }

        private sealed class DatosFalsos : IDatosEnviosVuelven
        {
            public RepoVuelvenFalso Repo { get; } = new RepoVuelvenFalso();
            public ReenviosFalso Reenvios { get; } = new ReenviosFalso();
            public Dictionary<int, EnviosAgencia> Envios { get; } = new Dictionary<int, EnviosAgencia>();
            IRepositorioEnviosVuelven IDatosEnviosVuelven.Vuelven => Repo;
            IRepositorioReenviosEnvio IDatosEnviosVuelven.Reenvios => Reenvios;
            public Task<EnviosAgencia> LeerEnvioAsync(int numero) => Task.FromResult(Envios.TryGetValue(numero, out EnviosAgencia e) ? e : null);
        }
    }
}
