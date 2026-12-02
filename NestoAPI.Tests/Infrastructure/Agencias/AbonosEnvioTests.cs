using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Security.Claims;
using System.Threading.Tasks;
using System.Web.Http;
using System.Web.Http.Results;
using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Controllers;
using NestoAPI.Infraestructure.Agencias;
using NestoAPI.Models;

namespace NestoAPI.Tests.Infrastructure.Agencias
{
    /// <summary>
    /// Circuito de devoluciones, punto 1 (Carlos 02/12/26): un envío «para abonar» no desaparece de Devueltos hasta que consta el abono
    /// (rectificativa del circuito, apuntada a mano o «no procede»). Sin el script Issue1552b, todo como antes.
    /// </summary>
    [TestClass]
    public class AbonosEnvioTests
    {
        private const int ENVIO = 251300;
        private static readonly DateTime HOY = new DateTime(2026, 12, 2, 10, 0, 0);

        // ===== LA REGLA de resuelto =====

        [TestMethod]
        public void Resuelto_SinTablaDeAbonos_AbonarComoAntes_ConLaCajaBasta()
        {
            Assert.IsTrue(ReglaDevueltoResuelto.EstaResuelto(true, DecisionesReenvio.ABONAR, false, false, false));
            Assert.IsFalse(ReglaDevueltoResuelto.EstaResuelto(false, DecisionesReenvio.ABONAR, false, false, false));
            // La sobrecarga de siempre no cambia
            Assert.IsTrue(ReglaDevueltoResuelto.EstaResuelto(true, DecisionesReenvio.ABONAR, false));
        }

        [TestMethod]
        public void Resuelto_ConTabla_AbonarConLaCajaPeroSinAbono_NoEstaResuelto()
        {
            Assert.IsFalse(ReglaDevueltoResuelto.EstaResuelto(true, DecisionesReenvio.ABONAR, false, true, false),
                "Hoy se daba por resuelto en cuanto volvía la caja, aunque nadie hubiera hecho la rectificativa");
        }

        [TestMethod]
        public void Resuelto_ConTabla_AbonarConAbonoHecho_Resuelto_AunqueLaCajaNoConste()
        {
            Assert.IsTrue(ReglaDevueltoResuelto.EstaResuelto(true, DecisionesReenvio.ABONAR, false, true, true));
            Assert.IsTrue(ReglaDevueltoResuelto.EstaResuelto(false, DecisionesReenvio.ABONAR, false, true, true),
                "Abonado forzando antes de que llegue: no queda nada que decidir");
        }

        [TestMethod]
        public void Resuelto_ConTabla_ReenviarYEntregado_NoCambian()
        {
            Assert.IsFalse(ReglaDevueltoResuelto.EstaResuelto(true, DecisionesReenvio.REENVIAR, false, true, false));
            Assert.IsTrue(ReglaDevueltoResuelto.EstaResuelto(true, DecisionesReenvio.REENVIAR, true, true, false));
            Assert.IsTrue(ReglaDevueltoResuelto.EstaResuelto(false, DecisionesReenvio.ENTREGADO_POR_LA_AGENCIA, false, true, false));
            Assert.IsFalse(ReglaDevueltoResuelto.EstaResuelto(true, DecisionesReenvio.SIN_DECIDIR, false, true, true));
        }

        [TestMethod]
        public void Combinar_ConFilasDeAbono_RellenaLaFilaYResuelve()
        {
            var envios = new List<EnvioAgenciaListadoDTO> { new EnvioAgenciaListadoDTO { Numero = ENVIO, Estado = Constantes.Agencias.ESTADO_DEVUELTO, Fecha = HOY } };
            var decisiones = new Dictionary<int, RegistroReenvioEnvio> { [ENVIO] = new RegistroReenvioEnvio { EnvioOrigen = ENVIO, Decision = DecisionesReenvio.ABONAR } };
            var vueltas = new Dictionary<int, RegistroHaVuelto> { [ENVIO] = new RegistroHaVuelto { Envio = ENVIO, Fecha = HOY } };

            EnvioDevueltoDTO sinAbono = ServicioReenviosEnvio.Combinar(envios, decisiones, new Dictionary<int, short>(), vueltas, null,
                new Dictionary<int, List<RegistroAbonoEnvio>>()).Single();
            Assert.IsFalse(sinAbono.Resuelto, "La caja ha vuelto, pero el abono no consta");
            Assert.IsFalse(sinAbono.AbonoHecho);

            var abonos = new Dictionary<int, List<RegistroAbonoEnvio>>
            {
                [ENVIO] = new List<RegistroAbonoEnvio>
                {
                    new RegistroAbonoEnvio { Id = 1, Envio = ENVIO, Tipo = TiposAbonoEnvio.CIRCUITO, PedidoAbono = 932100, FacturaAbono = "RV26/00012", Parcial = true, Usuario = "Andre", Fecha = HOY }
                }
            };
            EnvioDevueltoDTO conAbono = ServicioReenviosEnvio.Combinar(envios, decisiones, new Dictionary<int, short>(), vueltas, null, abonos).Single();
            Assert.IsTrue(conAbono.Resuelto);
            Assert.IsTrue(conAbono.AbonoHecho);
            Assert.IsTrue(conAbono.AbonoParcial);
            CollectionAssert.AreEqual(new List<string> { "RV26/00012" }, conAbono.FacturasAbono);
            CollectionAssert.AreEqual(new List<int> { 932100 }, conAbono.PedidosAbono);
            Assert.AreEqual("Andre", conAbono.UsuarioAbono);
            Assert.AreEqual(HOY, conAbono.FechaAbono);
        }

        [TestMethod]
        public void Combinar_SinTablaDeAbonos_ComoAntes()
        {
            var envios = new List<EnvioAgenciaListadoDTO> { new EnvioAgenciaListadoDTO { Numero = ENVIO, Estado = Constantes.Agencias.ESTADO_DEVUELTO, Fecha = HOY } };
            var decisiones = new Dictionary<int, RegistroReenvioEnvio> { [ENVIO] = new RegistroReenvioEnvio { EnvioOrigen = ENVIO, Decision = DecisionesReenvio.ABONAR } };
            var vueltas = new Dictionary<int, RegistroHaVuelto> { [ENVIO] = new RegistroHaVuelto { Envio = ENVIO, Fecha = HOY } };

            EnvioDevueltoDTO d = ServicioReenviosEnvio.Combinar(envios, decisiones, new Dictionary<int, short>(), vueltas, null).Single();

            Assert.IsTrue(d.Resuelto);
            Assert.IsFalse(d.AbonoHecho);
            Assert.IsNotNull(d.FacturasAbono, "Nunca null en el JSON");
        }

        [TestMethod]
        public void Resumir_NoProcedeYAbonos()
        {
            ResumenAbonoEnvio vacio = ReglasAbonoEnvio.Resumir(null);
            Assert.IsFalse(vacio.Resuelto);

            ResumenAbonoEnvio noProcede = ReglasAbonoEnvio.Resumir(new[]
            {
                new RegistroAbonoEnvio { Id = 1, Tipo = TiposAbonoEnvio.NO_PROCEDE, Motivo = "Lo recoge el cliente en tienda", Usuario = "Aida", Fecha = HOY }
            });
            Assert.IsTrue(noProcede.NoProcede);
            Assert.IsFalse(noProcede.AbonoHecho);
            Assert.IsTrue(noProcede.Resuelto);
            Assert.AreEqual("Lo recoge el cliente en tienda", noProcede.Motivo);

            ResumenAbonoEnvio dos = ReglasAbonoEnvio.Resumir(new[]
            {
                new RegistroAbonoEnvio { Id = 1, Tipo = TiposAbonoEnvio.CIRCUITO, FacturaAbono = "RV26/1", PedidoAbono = 1, Parcial = true, Fecha = HOY },
                new RegistroAbonoEnvio { Id = 2, Tipo = TiposAbonoEnvio.MANUAL, FacturaAbono = "RV26/2", Parcial = false, Usuario = "Laura", Fecha = HOY.AddHours(1) }
            });
            Assert.IsTrue(dos.AbonoHecho);
            Assert.IsFalse(dos.Parcial, "Manda la última");
            CollectionAssert.AreEqual(new List<string> { "RV26/1", "RV26/2" }, dos.Facturas);
            Assert.AreEqual("Laura", dos.Usuario);
        }

        [TestMethod]
        public void TextoHistoria_CadaTipo()
        {
            Assert.AreEqual("No procede abonar: El cliente lo recoge.",
                ReglasAbonoEnvio.TextoHistoria(new RegistroAbonoEnvio { Tipo = TiposAbonoEnvio.NO_PROCEDE, Motivo = "El cliente lo recoge." }));
            Assert.AreEqual("Abonado por fuera del circuito con la factura RV26/7 (en parte).",
                ReglasAbonoEnvio.TextoHistoria(new RegistroAbonoEnvio { Tipo = TiposAbonoEnvio.MANUAL, FacturaAbono = "RV26/7", Parcial = true }));
            Assert.AreEqual("Abonado en parte con la rectificativa RV26/8 (pedido 932100) de la factura NV26/5: 2 unidades.",
                ReglasAbonoEnvio.TextoHistoria(new RegistroAbonoEnvio { Tipo = TiposAbonoEnvio.CIRCUITO, FacturaAbono = "RV26/8", PedidoAbono = 932100, FacturaOriginal = "NV26/5", Parcial = true, Unidades = 2 }));
            Assert.AreEqual("Abonado con el pedido 932100 (sin facturar) de la factura NV26/5.",
                ReglasAbonoEnvio.TextoHistoria(new RegistroAbonoEnvio { Tipo = TiposAbonoEnvio.CIRCUITO, PedidoAbono = 932100, FacturaOriginal = "NV26/5" }));
        }

        [TestMethod]
        public void MotivoNoAdmiteAbono_SegunDecision()
        {
            Assert.IsNull(ReglasAbonoEnvio.MotivoNoAdmiteAbono(ENVIO, null));
            Assert.IsNull(ReglasAbonoEnvio.MotivoNoAdmiteAbono(ENVIO, DecisionesReenvio.SIN_DECIDIR));
            Assert.IsNull(ReglasAbonoEnvio.MotivoNoAdmiteAbono(ENVIO, DecisionesReenvio.ABONAR));
            Assert.AreEqual(CodigosCircuitoDevoluciones.DECISION_REENVIAR, ReglasAbonoEnvio.MotivoNoAdmiteAbono(ENVIO, DecisionesReenvio.REENVIAR).Value.Codigo);
            Assert.AreEqual(CodigosCircuitoDevoluciones.DECISION_FINAL, ReglasAbonoEnvio.MotivoNoAdmiteAbono(ENVIO, DecisionesReenvio.ENTREGADO_POR_LA_AGENCIA).Value.Codigo);
        }

        // ===== El servicio (a mano) =====

        [TestMethod]
        public async Task AbonoHecho_SinFactura_400()
        {
            var datos = new DatosFalsos();
            ResultadoCircuito<EstadoAbonoEnvioDTO> r = await new ServicioAbonosEnvio(datos, null).AbonoHechoAsync(ENVIO, new AbonoHechoEnvioDTO(), "Laura");
            Assert.AreEqual(TipoResultadoCircuito.Invalido, r.Tipo);
            Assert.AreEqual(0, datos.Insertados.Count);
        }

        [TestMethod]
        public async Task AbonoHecho_SinScript_503()
        {
            var datos = new DatosFalsos();
            datos.RepoAbonos.Tabla = false;
            ResultadoCircuito<EstadoAbonoEnvioDTO> r = await new ServicioAbonosEnvio(datos, null).AbonoHechoAsync(ENVIO, new AbonoHechoEnvioDTO { Factura = "RV26/1" }, "Laura");
            Assert.AreEqual(TipoResultadoCircuito.SinScript, r.Tipo);
            Assert.AreEqual(CodigosCircuitoDevoluciones.SIN_SCRIPT, r.Codigo);
        }

        [TestMethod]
        public async Task AbonoHecho_FacturaQueNoExiste_400()
        {
            var datos = new DatosFalsos();
            datos.Decisiones.Filas[ENVIO] = new RegistroReenvioEnvio { EnvioOrigen = ENVIO, Decision = DecisionesReenvio.ABONAR };
            ResultadoCircuito<EstadoAbonoEnvioDTO> r = await new ServicioAbonosEnvio(datos, null).AbonoHechoAsync(ENVIO, new AbonoHechoEnvioDTO { Factura = "RV26/999" }, "Laura");
            Assert.AreEqual(TipoResultadoCircuito.Invalido, r.Tipo);
            Assert.AreEqual(CodigosCircuitoDevoluciones.FACTURA_NO_EXISTE, r.Codigo);
        }

        [TestMethod]
        public async Task AbonoHecho_ConAbonar_ApuntaYDejaRastro()
        {
            var datos = new DatosFalsos();
            datos.Decisiones.Filas[ENVIO] = new RegistroReenvioEnvio { EnvioOrigen = ENVIO, Decision = DecisionesReenvio.ABONAR };
            datos.Facturas.Add(new FacturaExistente { Empresa = "1", Numero = "RV26/00012", Cliente = "15191" });

            ResultadoCircuito<EstadoAbonoEnvioDTO> r = await new ServicioAbonosEnvio(datos, null)
                .AbonoHechoAsync(ENVIO, new AbonoHechoEnvioDTO { Factura = " RV26/00012 ", Parcial = true }, "Laura");

            Assert.AreEqual(TipoResultadoCircuito.Correcto, r.Tipo);
            RegistroAbonoEnvio fila = datos.Insertados.Single();
            Assert.AreEqual(TiposAbonoEnvio.MANUAL, fila.Tipo);
            Assert.AreEqual("RV26/00012", fila.FacturaAbono);
            Assert.AreEqual("1", fila.Empresa);
            Assert.IsTrue(fila.Parcial);
            Assert.AreEqual("Abonado por fuera del circuito con la factura RV26/00012 (en parte).", datos.Historias.Single());
            Assert.IsTrue(r.Contenido.AbonoHecho);
            Assert.IsTrue(r.Contenido.AbonoParcial);
            Assert.IsFalse(r.Contenido.DecisionApuntada);
            StringAssert.Contains(r.Contenido.Mensaje, "Deja de estar pendiente");
        }

        [TestMethod]
        public async Task AbonoHecho_SinDecidir_ApuntaAbonarEnElMismoPaso()
        {
            var datos = new DatosFalsos();
            datos.Facturas.Add(new FacturaExistente { Empresa = "1", Numero = "RV26/00012" });
            string apuntadoPor = null;
            var servicio = new ServicioAbonosEnvio(datos, (envio, usuario) =>
            {
                apuntadoPor = usuario;
                datos.Decisiones.Filas[envio] = new RegistroReenvioEnvio { EnvioOrigen = envio, Decision = DecisionesReenvio.ABONAR, Usuario = usuario };
                return Task.FromResult(ResultadoReenvio.Correcto(new DecisionReenvioDTO { EnvioOrigen = envio, Decision = DecisionesReenvio.ABONAR }));
            });

            ResultadoCircuito<EstadoAbonoEnvioDTO> r = await servicio.AbonoHechoAsync(ENVIO, new AbonoHechoEnvioDTO { Factura = "RV26/00012" }, "Laura");

            Assert.AreEqual(TipoResultadoCircuito.Correcto, r.Tipo);
            Assert.AreEqual("Laura", apuntadoPor);
            Assert.IsTrue(r.Contenido.DecisionApuntada);
            Assert.AreEqual(DecisionesReenvio.ABONAR, r.Contenido.Decision);
            StringAssert.Contains(r.Contenido.Mensaje, "queda apuntado «Abonar»");
        }

        [TestMethod]
        public async Task AbonoHecho_ConReenviar_409SinApuntar()
        {
            var datos = new DatosFalsos();
            datos.Decisiones.Filas[ENVIO] = new RegistroReenvioEnvio { EnvioOrigen = ENVIO, Decision = DecisionesReenvio.REENVIAR, EnvioNuevo = 300000 };
            datos.Facturas.Add(new FacturaExistente { Empresa = "1", Numero = "RV26/00012" });

            ResultadoCircuito<EstadoAbonoEnvioDTO> r = await new ServicioAbonosEnvio(datos, null).AbonoHechoAsync(ENVIO, new AbonoHechoEnvioDTO { Factura = "RV26/00012" }, "Laura");

            Assert.AreEqual(TipoResultadoCircuito.Conflicto, r.Tipo);
            Assert.AreEqual(CodigosCircuitoDevoluciones.DECISION_REENVIAR, r.Codigo);
            Assert.AreEqual(0, datos.Insertados.Count);
        }

        [TestMethod]
        public async Task NoProcede_SinMotivo400_SinAbonar409_ConAbonarApunta()
        {
            var datos = new DatosFalsos();
            var servicio = new ServicioAbonosEnvio(datos, null);

            Assert.AreEqual(TipoResultadoCircuito.Invalido, (await servicio.NoProcedeAbonarAsync(ENVIO, new NoProcedeAbonarEnvioDTO { Motivo = " " }, "Aida")).Tipo);
            ResultadoCircuito<EstadoAbonoEnvioDTO> sinAbonar = await servicio.NoProcedeAbonarAsync(ENVIO, new NoProcedeAbonarEnvioDTO { Motivo = "Lo recoge" }, "Aida");
            Assert.AreEqual(TipoResultadoCircuito.Conflicto, sinAbonar.Tipo);
            Assert.AreEqual(CodigosCircuitoDevoluciones.NO_ES_ABONAR, sinAbonar.Codigo);

            datos.Decisiones.Filas[ENVIO] = new RegistroReenvioEnvio { EnvioOrigen = ENVIO, Decision = DecisionesReenvio.ABONAR };
            ResultadoCircuito<EstadoAbonoEnvioDTO> r = await servicio.NoProcedeAbonarAsync(ENVIO, new NoProcedeAbonarEnvioDTO { Motivo = "Lo recoge" }, "Aida");
            Assert.AreEqual(TipoResultadoCircuito.Correcto, r.Tipo);
            Assert.IsTrue(r.Contenido.AbonoNoProcede);
            Assert.AreEqual("Lo recoge", r.Contenido.MotivoAbono);

            ResultadoCircuito<EstadoAbonoEnvioDTO> otraVez = await servicio.NoProcedeAbonarAsync(ENVIO, new NoProcedeAbonarEnvioDTO { Motivo = "Otra" }, "Aida");
            Assert.AreEqual(CodigosCircuitoDevoluciones.ABONO_HECHO, otraVez.Codigo);
        }

        [TestMethod]
        public async Task EnvioQueNoExiste_404()
        {
            var datos = new DatosFalsos();
            datos.Facturas.Add(new FacturaExistente { Empresa = "1", Numero = "RV26/00012" });
            ResultadoCircuito<EstadoAbonoEnvioDTO> r = await new ServicioAbonosEnvio(datos, null).AbonoHechoAsync(1, new AbonoHechoEnvioDTO { Factura = "RV26/00012" }, "Laura");
            Assert.AreEqual(TipoResultadoCircuito.NoEncontrado, r.Tipo);
        }

        // ===== Permisos y controlador =====

        [DataTestMethod]
        [DataRow(Constantes.GruposSeguridad.ALMACEN, true)]
        [DataRow(Constantes.GruposSeguridad.DIRECCION, true)]
        [DataRow(Constantes.GruposSeguridad.INFORMATICA, true)]
        [DataRow(Constantes.GruposSeguridad.ADMINISTRACION, true)]
        [DataRow(null, false)]
        public void PuedeAbonarEnvio_LosGruposQueDeciden(string grupo, bool puede)
        {
            Assert.AreEqual(puede, PermisosDevueltos.PuedeAbonarEnvio(Usuario("Alguien", grupo)));
        }

        [DataTestMethod]
        [DataRow(Constantes.GruposSeguridad.ALMACEN, true)]
        [DataRow(Constantes.GruposSeguridad.DIRECCION, true)]
        [DataRow(Constantes.GruposSeguridad.INFORMATICA, false)]
        [DataRow(Constantes.GruposSeguridad.ADMINISTRACION, false)]
        public void PuedeForzarAbono_SoloAlmacenYDireccion(string grupo, bool puede)
        {
            Assert.AreEqual(puede, PermisosDevueltos.PuedeForzarAbono(Usuario("Alguien", grupo)));
        }

        [TestMethod]
        public async Task Controlador_AbonoHecho_VendedorSinGrupo403()
        {
            var servicio = A.Fake<IServicioAbonosEnvio>();
            var controller = new EnviosAgenciasController(A.Fake<NVEntities>()) { ServicioAbonos = servicio, User = Usuario("jesus", null) };

            IHttpActionResult r = await controller.AbonoHecho(ENVIO, new AbonoHechoEnvioDTO { Factura = "RV26/1" });

            Assert.AreEqual(HttpStatusCode.Forbidden, Estado(r));
            A.CallTo(() => servicio.AbonoHechoAsync(A<int>._, A<AbonoHechoEnvioDTO>._, A<string>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task Controlador_NoProcede_Conflicto409ConCodigo()
        {
            var servicio = A.Fake<IServicioAbonosEnvio>();
            A.CallTo(() => servicio.NoProcedeAbonarAsync(ENVIO, A<NoProcedeAbonarEnvioDTO>._, A<string>._))
                .Returns(Task.FromResult(ResultadoCircuito<EstadoAbonoEnvioDTO>.Error(TipoResultadoCircuito.Conflicto, CodigosCircuitoDevoluciones.NO_ES_ABONAR, "x")));
            var controller = new EnviosAgenciasController(A.Fake<NVEntities>())
            {
                ServicioAbonos = servicio,
                User = Usuario("Aida", Constantes.GruposSeguridad.ADMINISTRACION)
            };

            IHttpActionResult r = await controller.NoProcedeAbonar(ENVIO, new NoProcedeAbonarEnvioDTO { Motivo = "m" });

            Assert.AreEqual(HttpStatusCode.Conflict, Estado(r));
        }

        [TestMethod]
        public async Task Controlador_AbonoHecho_Correcto200()
        {
            var servicio = A.Fake<IServicioAbonosEnvio>();
            A.CallTo(() => servicio.AbonoHechoAsync(ENVIO, A<AbonoHechoEnvioDTO>._, A<string>._))
                .Returns(Task.FromResult(ResultadoCircuito<EstadoAbonoEnvioDTO>.Correcto(new EstadoAbonoEnvioDTO { Envio = ENVIO, AbonoHecho = true })));
            var controller = new EnviosAgenciasController(A.Fake<NVEntities>())
            {
                ServicioAbonos = servicio,
                User = Usuario("Andre", Constantes.GruposSeguridad.ALMACEN)
            };

            IHttpActionResult r = await controller.AbonoHecho(ENVIO, new AbonoHechoEnvioDTO { Factura = "RV26/1" });

            Assert.IsTrue(((OkNegotiatedContentResult<EstadoAbonoEnvioDTO>)r).Content.AbonoHecho);
        }

        // ===== Ayudas y falsos =====

        internal static ClaimsPrincipal Usuario(string nombre, string grupo)
        {
            var claims = new List<Claim> { new Claim(ClaimTypes.Name, nombre) };
            if (grupo != null)
            {
                claims.Add(new Claim(ClaimTypes.Role, grupo));
            }
            return new ClaimsPrincipal(new ClaimsIdentity(claims, "Bearer"));
        }

        internal static HttpStatusCode Estado(IHttpActionResult r)
            => r.GetType().GetProperty("StatusCode") is System.Reflection.PropertyInfo p ? (HttpStatusCode)p.GetValue(r) : HttpStatusCode.OK;

        internal sealed class RepoAbonosFalso : IRepositorioAbonosEnvio
        {
            public bool Tabla { get; set; } = true;
            public List<RegistroAbonoEnvio> Filas { get; } = new List<RegistroAbonoEnvio>();
            public List<string> Historias { get; } = new List<string>();

            public bool TablaDisponible() => Tabla;

            public Task<List<RegistroAbonoEnvio>> LeerAsync(int envio) => Task.FromResult(Filas.Where(f => f.Envio == envio).ToList());

            public Task<Dictionary<int, List<RegistroAbonoEnvio>>> LeerAsync(IEnumerable<int> envios)
                => Task.FromResult(Filas.Where(f => envios.Contains(f.Envio)).GroupBy(f => f.Envio).ToDictionary(g => g.Key, g => g.ToList()));

            public Task InsertarAsync(RegistroAbonoEnvio registro, string observacionesHistoria)
            {
                registro.Id = Filas.Count + 1;
                registro.Fecha = HOY.AddMinutes(Filas.Count);
                Filas.Add(registro);
                Historias.Add(observacionesHistoria);
                return Task.CompletedTask;
            }
        }

        internal sealed class RepoDecisionesFalso : IRepositorioReenviosEnvio
        {
            public bool Tabla { get; set; } = true;
            public Dictionary<int, RegistroReenvioEnvio> Filas { get; } = new Dictionary<int, RegistroReenvioEnvio>();
            public List<(int Envio, string Campo, string Observaciones)> Historia { get; } = new List<(int, string, string)>();
            public List<int> EnviosBorrados { get; } = new List<int>();
            /// <summary>Los envíos «de la BD», para que la anulación compruebe el estado del reenvío.</summary>
            public Dictionary<int, EnviosAgencia> Envios { get; set; } = new Dictionary<int, EnviosAgencia>();

            public bool TablaDisponible() => Tabla;
            public Task<RegistroReenvioEnvio> LeerAsync(int envioOrigen) => Task.FromResult(Filas.TryGetValue(envioOrigen, out RegistroReenvioEnvio f) ? f : null);
            public Task<Dictionary<int, RegistroReenvioEnvio>> LeerAsync(IEnumerable<int> enviosOrigen)
                => Task.FromResult(enviosOrigen.Where(Filas.ContainsKey).Distinct().ToDictionary(n => n, n => Filas[n]));
            public Task<bool> InsertarAsync(RegistroReenvioEnvio registro)
            {
                if (Filas.ContainsKey(registro.EnvioOrigen))
                {
                    return Task.FromResult(false);
                }
                registro.Fecha = HOY;
                Filas[registro.EnvioOrigen] = registro;
                return Task.FromResult(true);
            }
            public Task<List<int>> LeerOrigenesConDecisionAsync(string decision)
                => Task.FromResult(Filas.Values.Where(f => f.Decision == decision).Select(f => f.EnvioOrigen).ToList());
            public Task<ResultadoAnulacionReenvio> AnularPorEntregaAsync(int envioOrigen, int envioNuevo, string usuario, string observaciones)
                => AnularReenvioAsync(envioOrigen, envioNuevo, DecisionesReenvio.ENTREGADO_POR_LA_AGENCIA, usuario, observaciones, Constantes.Agencias.ESTADO_TRAMITADO);
            public Task<ResultadoAnulacionReenvio> AnularReenvioPorCambioAsync(int envioOrigen, int envioNuevo, string decisionNueva, string usuario, string observaciones)
                => AnularReenvioAsync(envioOrigen, envioNuevo, decisionNueva, usuario, observaciones, Constantes.Agencias.ESTADO_EN_CURSO);
            private Task<ResultadoAnulacionReenvio> AnularReenvioAsync(int envioOrigen, int envioNuevo, string decisionNueva, string usuario, string observaciones, int tope)
            {
                if (!Filas.TryGetValue(envioOrigen, out RegistroReenvioEnvio f) || f.Decision != DecisionesReenvio.REENVIAR || f.EnvioNuevo != envioNuevo)
                {
                    return Task.FromResult(ResultadoAnulacionReenvio.SinReenvioPendiente);
                }
                if (!Envios.TryGetValue(envioNuevo, out EnviosAgencia nuevo) || nuevo.Estado >= tope)
                {
                    return Task.FromResult(ResultadoAnulacionReenvio.YaTramitado);
                }
                if (decisionNueva == DecisionesReenvio.SIN_DECIDIR)
                {
                    Filas.Remove(envioOrigen);
                }
                else
                {
                    f.Decision = decisionNueva;
                    f.EnvioAnulado = envioNuevo;
                    f.EnvioNuevo = null;
                    f.Usuario = usuario;
                }
                Envios.Remove(envioNuevo);
                EnviosBorrados.Add(envioNuevo);
                Historia.Add((envioOrigen, "Reenvio", observaciones));
                return Task.FromResult(ResultadoAnulacionReenvio.Anulado);
            }
            public Task<bool> QuitarDecisionAsync(int envioOrigen, string decisionActual, string usuario, string observaciones)
            {
                if (!Filas.TryGetValue(envioOrigen, out RegistroReenvioEnvio f) || f.Decision != decisionActual)
                {
                    return Task.FromResult(false);
                }
                Filas.Remove(envioOrigen);
                Historia.Add((envioOrigen, "Decision", observaciones));
                return Task.FromResult(true);
            }
            public Task<bool> SustituirPorReenvioAsync(RegistroReenvioEnvio registro, string decisionAnterior)
            {
                if (!Filas.TryGetValue(registro.EnvioOrigen, out RegistroReenvioEnvio f) || f.Decision != decisionAnterior)
                {
                    return Task.FromResult(false);
                }
                registro.Fecha = HOY;
                Filas[registro.EnvioOrigen] = registro;
                return Task.FromResult(true);
            }
            public Task<bool> PasarAEntregadoPorLaAgenciaAsync(int envioOrigen, string decisionActual, string usuario, string observaciones)
            {
                bool existe = Filas.TryGetValue(envioOrigen, out RegistroReenvioEnvio f);
                if (decisionActual == null ? existe : (!existe || f.Decision != decisionActual))
                {
                    return Task.FromResult(false);
                }
                Filas[envioOrigen] = new RegistroReenvioEnvio { EnvioOrigen = envioOrigen, Decision = DecisionesReenvio.ENTREGADO_POR_LA_AGENCIA, Usuario = usuario, Fecha = HOY };
                Historia.Add((envioOrigen, "Decision", observaciones));
                return Task.FromResult(true);
            }
            public Task AnotarHistoriaAsync(int envio, string campo, string valorAnterior, string observaciones, string usuario)
            {
                Historia.Add((envio, campo, observaciones));
                return Task.CompletedTask;
            }
        }

        internal sealed class DatosFalsos : IDatosAbonosEnvio
        {
            public RepoAbonosFalso RepoAbonos { get; } = new RepoAbonosFalso();
            public RepoDecisionesFalso Decisiones { get; } = new RepoDecisionesFalso();
            public List<FacturaExistente> Facturas { get; } = new List<FacturaExistente>();
            public Dictionary<int, EnviosAgencia> Envios { get; } = new Dictionary<int, EnviosAgencia>
            {
                [ENVIO] = new EnviosAgencia { Numero = ENVIO, Empresa = "1", Pedido = 925137, Estado = Constantes.Agencias.ESTADO_DEVUELTO }
            };
            public List<RegistroAbonoEnvio> Insertados => RepoAbonos.Filas;
            public List<string> Historias => RepoAbonos.Historias;

            public IRepositorioAbonosEnvio Abonos => RepoAbonos;
            public IRepositorioReenviosEnvio Reenvios => Decisiones;
            public Task<EnviosAgencia> LeerEnvioAsync(int numero) => Task.FromResult(Envios.TryGetValue(numero, out EnviosAgencia e) ? e : null);
            public Task<List<FacturaExistente>> BuscarFacturaAsync(string numero)
                => Task.FromResult(Facturas.Where(f => f.Numero == numero?.Trim()).ToList());
        }
    }
}
