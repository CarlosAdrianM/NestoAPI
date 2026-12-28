using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Controllers;
using NestoAPI.Infraestructure;
using NestoAPI.Infraestructure.Contabilidad;
using NestoAPI.Infraestructure.Eventos;
using NestoAPI.Infraestructure.Exceptions;
using NestoAPI.Infraestructure.Pagos;
using NestoAPI.Models;
using NestoAPI.Models.Pagos;
using NestoAPI.Tests.Helpers;
using System;
using System.Collections.Generic;
using System.Data.Entity;
using System.Data.Entity.Infrastructure;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Mail;
using System.Security.Claims;
using System.Security.Principal;
using System.Threading.Tasks;
using System.Web.Http.Results;

namespace NestoAPI.Tests.Infrastructure.Eventos
{
    /// <summary>
    /// NestoAPI#611 (cupones, corte 1): inscripciones a eventos sin pedido. Estados y transiciones, enlace de pago opcional,
    /// pago a mano (transferencia/efectivo), caducidad, inscripción desde transferencia sin previa, lista de asistencia (con y
    /// sin pasar), el job y los permisos por tienda.
    /// </summary>
    [TestClass]
    public class InscripcionesEventosTests
    {
        // Miércoles
        private static readonly DateTime HOY = new DateTime(2026, 10, 14, 9, 0, 0);
        private const int EVENTO_REINA = 1;
        private const int EVENTO_ALCOBENDAS = 2;

        private NVEntities db;
        private List<Evento> eventos;
        private List<EventoInscripcion> inscripciones;
        private List<EventoSenal> senales;
        private List<Cliente> clientes;
        private List<PagoTPV> pagosTPV;
        private List<PersonaContactoCliente> personas;
        private DbSet<EventoInscripcion> fakeInscripciones;
        private IServicioPagos pagos;
        private IProcesadorInscripcionPagada procesador;
        private int siguienteId;

        [TestInitialize]
        public void Preparar()
        {
            db = A.Fake<NVEntities>();
            siguienteId = 100;
            eventos = new List<Evento>
            {
                new Evento { Id = EVENTO_REINA, Empresa = "1", Titulo = "Masterclass Cloasma", Fecha = new DateTime(2026, 10, 30), ImporteSenal = 50, Activo = true, Almacen = "REI", Plazas = 2, Usuario = "Reina", FechaModificacion = HOY },
                new Evento { Id = EVENTO_ALCOBENDAS, Empresa = "1", Titulo = "Curso Peeling", Fecha = new DateTime(2026, 10, 16), ImporteSenal = 80, Activo = true, Almacen = "ALC", Usuario = "Paloma", FechaModificacion = HOY }
            };
            inscripciones = new List<EventoInscripcion>();
            senales = new List<EventoSenal>();
            pagosTPV = new List<PagoTPV>();
            clientes = new List<Cliente>
            {
                new Cliente { Empresa = "1", Nº_Cliente = "15191", Contacto = "0  ", Nombre = "CENTRO DE ESTÉTICA LUNA", ClientePrincipal = true, Vendedor = "JE " },
                new Cliente { Empresa = "1", Nº_Cliente = "15191", Contacto = "1  ", Nombre = "LUNA (ALCALÁ)", ClientePrincipal = false, Vendedor = "JE " },
                new Cliente { Empresa = "1", Nº_Cliente = "20000", Contacto = "0  ", Nombre = "OTRA", ClientePrincipal = true, Vendedor = "NV " },
                new Cliente { Empresa = "1", Nº_Cliente = "30000", Contacto = "0  ", Nombre = "TERCERA", ClientePrincipal = true, Vendedor = "NV " }
            };
            A.CallTo(() => db.Eventos).Returns(Crear(eventos));
            fakeInscripciones = Crear(inscripciones);
            A.CallTo(() => fakeInscripciones.Add(A<EventoInscripcion>._)).ReturnsLazily((EventoInscripcion i) =>
            {
                i.Id = siguienteId++;
                inscripciones.Add(i);
                return i;
            });
            A.CallTo(() => fakeInscripciones.Remove(A<EventoInscripcion>._)).ReturnsLazily((EventoInscripcion i) =>
            {
                inscripciones.Remove(i);
                return i;
            });
            A.CallTo(() => db.EventosInscripciones).Returns(fakeInscripciones);
            A.CallTo(() => db.EventosSenales).Returns(Crear(senales));
            A.CallTo(() => db.Clientes).Returns(Crear(clientes));
            A.CallTo(() => db.PagosTPV).Returns(Crear(pagosTPV));
            personas = new List<PersonaContactoCliente>();
            A.CallTo(() => db.PersonasContactoClientes).Returns(Crear(personas));

            pagos = A.Fake<IServicioPagos>();
            A.CallTo(() => pagos.IniciarPago(A<SolicitudPagoTPV>._, A<string>._)).ReturnsLazily((SolicitudPagoTPV s, string u) =>
            {
                var token = Guid.NewGuid();
                pagosTPV.Add(new PagoTPV { Id = 555, TokenAcceso = token });
                return Task.FromResult(new RespuestaIniciarPago { IdPago = 555, TokenAcceso = token, UrlPaginaPago = "https://api.nuevavision.es/pago/" + token });
            });
            procesador = A.Fake<IProcesadorInscripcionPagada>();
        }

        private ServicioInscripcionesEventos Servicio(DateTime? ahora = null) =>
            new ServicioInscripcionesEventos(db, () => ahora ?? HOY, () => pagos, AlmacenDe, procesador);

        /// <summary>Reina mantiene los eventos de REI y Paloma los de ALC (su AlmacénPedidoVta).</summary>
        private static string AlmacenDe(string empresa, string usuario) =>
            usuario == "Reina" ? "REI" : usuario == "Paloma" ? "ALC" : null;

        private static IPrincipal Usuario(string nombre, params string[] grupos)
        {
            var claims = new List<Claim> { new Claim(ClaimTypes.Name, nombre) };
            claims.AddRange(grupos.Select(g => new Claim(ClaimTypes.Role, "NUEVAVISION\\" + g)));
            return new ClaimsPrincipal(new ClaimsIdentity(claims, "prueba"));
        }

        private static IPrincipal ClienteTienda(string cliente) =>
            new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim(ClaimTypes.Name, "luna@example.com"), new Claim("cliente", cliente) }, "prueba"));

        private static readonly IPrincipal VENDEDOR = Usuario("NUEVAVISION\\Jesus", "Ventas");
        private static readonly IPrincipal REINA = Usuario("NUEVAVISION\\Reina", "Tiendas");
        private static readonly IPrincipal PALOMA = Usuario("NUEVAVISION\\Paloma", "Tiendas");
        private static readonly IPrincipal DIRECCION = Usuario("NUEVAVISION\\Carlos", "Dirección");

        private EventoInscripcion Inscripcion(int id, int eventoId, string cliente, EstadoInscripcionEvento estado, DateTime? limite = null, int? pago = null)
        {
            var i = new EventoInscripcion
            {
                Id = id,
                EventoId = eventoId,
                Empresa = "1",
                Cliente = cliente,
                Contacto = "0  ",
                Origen = "NestoApp",
                Estado = estado.ToString(),
                FechaLimitePago = limite,
                PagoTPVId = pago,
                UsuarioCreacion = "NUEVAVISION\\Jesus",
                FechaCreacion = HOY.AddDays(-3),
                Usuario = "NUEVAVISION\\Jesus",
                FechaModificacion = HOY.AddDays(-3)
            };
            inscripciones.Add(i);
            return i;
        }

        // ---------------- Reglas ----------------

        [TestMethod]
        public void Reglas_TransicionesPermitidas()
        {
            Assert.IsTrue(ReglasInscripcionEvento.PuedePasar(EstadoInscripcionEvento.Reservada, EstadoInscripcionEvento.Pagada));
            Assert.IsTrue(ReglasInscripcionEvento.PuedePasar(EstadoInscripcionEvento.Reservada, EstadoInscripcionEvento.Caducada));
            Assert.IsTrue(ReglasInscripcionEvento.PuedePasar(EstadoInscripcionEvento.Reservada, EstadoInscripcionEvento.Anulada));
            Assert.IsTrue(ReglasInscripcionEvento.PuedePasar(EstadoInscripcionEvento.Caducada, EstadoInscripcionEvento.Pagada));
            Assert.IsTrue(ReglasInscripcionEvento.PuedePasar(EstadoInscripcionEvento.Pagada, EstadoInscripcionEvento.Facturada));
            Assert.IsTrue(ReglasInscripcionEvento.PuedePasar(EstadoInscripcionEvento.Pagada, EstadoInscripcionEvento.Asistio));
            Assert.IsTrue(ReglasInscripcionEvento.PuedePasar(EstadoInscripcionEvento.Facturada, EstadoInscripcionEvento.NoAsistio));
            Assert.IsTrue(ReglasInscripcionEvento.PuedePasar(EstadoInscripcionEvento.NoAsistio, EstadoInscripcionEvento.Asistio));
        }

        [TestMethod]
        public void Reglas_TransicionesProhibidas()
        {
            Assert.IsFalse(ReglasInscripcionEvento.PuedePasar(EstadoInscripcionEvento.Reservada, EstadoInscripcionEvento.Asistio));
            Assert.IsFalse(ReglasInscripcionEvento.PuedePasar(EstadoInscripcionEvento.Reservada, EstadoInscripcionEvento.Facturada));
            Assert.IsFalse(ReglasInscripcionEvento.PuedePasar(EstadoInscripcionEvento.Pagada, EstadoInscripcionEvento.Anulada));
            Assert.IsFalse(ReglasInscripcionEvento.PuedePasar(EstadoInscripcionEvento.Pagada, EstadoInscripcionEvento.Caducada));
            Assert.IsFalse(ReglasInscripcionEvento.PuedePasar(EstadoInscripcionEvento.Anulada, EstadoInscripcionEvento.Pagada));
            Assert.IsFalse(ReglasInscripcionEvento.PuedePasar(EstadoInscripcionEvento.Caducada, EstadoInscripcionEvento.Asistio));
            Assert.IsFalse(ReglasInscripcionEvento.PuedePasar(EstadoInscripcionEvento.Asistio, EstadoInscripcionEvento.Pagada));
        }

        [TestMethod]
        public void Reglas_FechaLimite_SieteDiasPeroNuncaDespuesDelEvento()
        {
            Assert.AreEqual(new DateTime(2026, 10, 21), ReglasInscripcionEvento.FechaLimitePago(HOY, new DateTime(2026, 10, 30)));
            Assert.AreEqual(new DateTime(2026, 10, 16), ReglasInscripcionEvento.FechaLimitePago(HOY, new DateTime(2026, 10, 16)));
            Assert.IsFalse(ReglasInscripcionEvento.EstaCaducada(new DateTime(2026, 10, 14), HOY));
            Assert.IsTrue(ReglasInscripcionEvento.EstaCaducada(new DateTime(2026, 10, 13), HOY));
            Assert.IsFalse(ReglasInscripcionEvento.EstaCaducada(null, HOY));
        }

        [TestMethod]
        public void Reglas_TextosConTildes()
        {
            Assert.AreEqual("Asistió", ReglasInscripcionEvento.Texto(EstadoInscripcionEvento.Asistio));
            Assert.AreEqual("No asistió", ReglasInscripcionEvento.Texto(EstadoInscripcionEvento.NoAsistio));
            Assert.AreEqual(OrigenInscripcionEvento.Telefono, ReglasInscripcionEvento.Origen("Teléfono"));
            Assert.IsNull(ReglasInscripcionEvento.Origen("1"));
        }

        [TestMethod]
        public void Reglas_Origen_CobroYElHistoricoTransferencia()
        {
            Assert.AreEqual(OrigenInscripcionEvento.Cobro, ReglasInscripcionEvento.Origen("Cobro"));
            Assert.AreEqual(OrigenInscripcionEvento.Transferencia, ReglasInscripcionEvento.Origen("Transferencia"), "Las antiguas siguen leyéndose");
            Assert.AreEqual("Cobro", ReglasInscripcionEvento.Texto(OrigenInscripcionEvento.Cobro));
        }

        // ---------------- Inscribir ----------------

        [TestMethod]
        public async Task Inscribir_Reservada_ConEnlaceDePagoConElEventoYLaInscripcion()
        {
            InscripcionEventoDTO dto = await Servicio().Inscribir(EVENTO_REINA,
                new InscribirEventoDTO { Cliente = "15191", Origen = "NestoApp", Correo = "luna@example.com" }, VENDEDOR);

            EventoInscripcion guardada = inscripciones.Single();
            Assert.AreEqual("Reservada", guardada.Estado);
            Assert.AreEqual("NestoApp", guardada.Origen);
            Assert.AreEqual("0", guardada.Contacto, "Sin contacto, el principal");
            Assert.AreEqual(new DateTime(2026, 10, 21), guardada.FechaLimitePago);
            Assert.AreEqual(555, guardada.PagoTPVId);
            Assert.AreEqual("Tarjeta", guardada.FormaPago);
            Assert.AreEqual("NUEVAVISION\\Jesus", guardada.UsuarioCreacion);
            A.CallTo(() => pagos.IniciarPago(A<SolicitudPagoTPV>.That.Matches(s =>
                s.Importe == 50 && s.Cliente == "15191" && s.Contacto == "0" && s.Descripcion == "Señal Masterclass Cloasma"
                && s.Documento == "INS" + guardada.Id && s.Correo == "luna@example.com" && s.Vendedor == "JE"), A<string>._))
                .MustHaveHappenedOnceExactly();
            StringAssert.StartsWith(dto.UrlPago, "https://api.nuevavision.es/pago/");
            Assert.AreEqual(EstadoInscripcionEvento.Reservada, dto.Estado);
            A.CallTo(() => procesador.Procesar(A<EventoInscripcion>._, A<Evento>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task Inscribir_EnEfectivo_SinEnlace()
        {
            InscripcionEventoDTO dto = await Servicio().Inscribir(EVENTO_REINA,
                new InscribirEventoDTO { Cliente = "15191", Origen = "Teléfono", FormaPago = "Efectivo" }, VENDEDOR);

            A.CallTo(() => pagos.IniciarPago(A<SolicitudPagoTPV>._, A<string>._)).MustNotHaveHappened();
            Assert.AreEqual("Efectivo", inscripciones.Single().FormaPago);
            Assert.AreEqual("Telefono", inscripciones.Single().Origen);
            Assert.IsNull(dto.UrlPago);
            Assert.AreEqual(EstadoInscripcionEvento.Reservada, dto.Estado);
        }

        [TestMethod]
        public async Task Inscribir_SinGenerarEnlace_SinEnlace()
        {
            await Servicio().Inscribir(EVENTO_REINA,
                new InscribirEventoDTO { Cliente = "15191", Origen = "Nesto", GenerarEnlacePago = false }, VENDEDOR);

            A.CallTo(() => pagos.IniciarPago(A<SolicitudPagoTPV>._, A<string>._)).MustNotHaveHappened();
            Assert.IsNull(inscripciones.Single().PagoTPVId);
        }

        [TestMethod]
        public async Task Inscribir_EventoEnDosDias_LaFechaLimiteEsElDiaDelEvento()
        {
            await Servicio().Inscribir(EVENTO_ALCOBENDAS, new InscribirEventoDTO { Cliente = "15191", Origen = "Nesto" }, VENDEDOR);

            Assert.AreEqual(new DateTime(2026, 10, 16), inscripciones.Single().FechaLimitePago);
        }

        [TestMethod]
        public async Task Inscribir_YaInscrito_400()
        {
            Inscripcion(1, EVENTO_REINA, "15191", EstadoInscripcionEvento.Reservada, HOY.AddDays(2));

            await Assert.ThrowsExceptionAsync<NestoBusinessException>(() => Servicio().Inscribir(EVENTO_REINA,
                new InscribirEventoDTO { Cliente = "15191", Contacto = "0", Origen = "Nesto" }, VENDEDOR));
            Assert.AreEqual(1, inscripciones.Count);
        }

        [TestMethod]
        public async Task Inscribir_LaCaducadaNoCuentaComoInscrito()
        {
            Inscripcion(1, EVENTO_REINA, "15191", EstadoInscripcionEvento.Caducada, HOY.AddDays(-2));

            await Servicio().Inscribir(EVENTO_REINA, new InscribirEventoDTO { Cliente = "15191", Origen = "Nesto" }, VENDEDOR);

            Assert.AreEqual(2, inscripciones.Count);
        }

        [TestMethod]
        public async Task Inscribir_SinPlazas_400()
        {
            Inscripcion(1, EVENTO_REINA, "20000", EstadoInscripcionEvento.Pagada);
            Inscripcion(2, EVENTO_REINA, "30000", EstadoInscripcionEvento.Reservada, HOY.AddDays(2));

            var ex = await Assert.ThrowsExceptionAsync<NestoBusinessException>(() => Servicio().Inscribir(EVENTO_REINA,
                new InscribirEventoDTO { Cliente = "15191", Origen = "Nesto" }, VENDEDOR));
            StringAssert.Contains(ex.Message, "plazas");
        }

        [TestMethod]
        public async Task Inscribir_FallaElEnlace_NoQuedaInscripcionAMedias()
        {
            A.CallTo(() => pagos.IniciarPago(A<SolicitudPagoTPV>._, A<string>._)).Throws(new ArgumentException("Redsys caído"));

            var ex = await Assert.ThrowsExceptionAsync<NestoBusinessException>(() => Servicio().Inscribir(EVENTO_REINA,
                new InscribirEventoDTO { Cliente = "15191", Origen = "Nesto" }, VENDEDOR));

            StringAssert.Contains(ex.Message, "Redsys caído");
            Assert.AreEqual(0, inscripciones.Count);
        }

        [TestMethod]
        public async Task Inscribir_EmpleadoSinOrigen_400()
        {
            await Assert.ThrowsExceptionAsync<NestoBusinessException>(() => Servicio().Inscribir(EVENTO_REINA,
                new InscribirEventoDTO { Cliente = "15191" }, VENDEDOR));
            await Assert.ThrowsExceptionAsync<NestoBusinessException>(() => Servicio().Inscribir(EVENTO_REINA,
                new InscribirEventoDTO { Cliente = "15191", Origen = "Transferencia" }, VENDEDOR));
            await Assert.ThrowsExceptionAsync<NestoBusinessException>(() => Servicio().Inscribir(EVENTO_REINA,
                new InscribirEventoDTO { Cliente = "15191", Origen = "Cobro" }, VENDEDOR), "Cobro solo lo pone la señal");
        }

        [TestMethod]
        public async Task Inscribir_EventoPasado_400()
        {
            await Assert.ThrowsExceptionAsync<NestoBusinessException>(() => Servicio(new DateTime(2026, 10, 17)).Inscribir(EVENTO_ALCOBENDAS,
                new InscribirEventoDTO { Cliente = "15191", Origen = "Nesto" }, VENDEDOR));
        }

        [TestMethod]
        public async Task Inscribir_ClienteDeLaTienda_ASiMismoConOrigenTNV()
        {
            InscripcionEventoDTO dto = await Servicio().Inscribir(EVENTO_REINA,
                new InscribirEventoDTO { Cliente = "15191", Origen = "Nesto" }, ClienteTienda("15191"));

            Assert.AreEqual(OrigenInscripcionEvento.TNV, dto.Origen);
        }

        [TestMethod]
        public async Task Inscribir_ClienteDeLaTiendaSinVerPrecios_EfectivoSinEnlace_ReservadaConPlazoYSinCobro()
        {
            // TNV#82 (commit 74c2be7): con «Pedidos sin ver precios» la plaza se paga en la tienda: Efectivo, sin enlace ni correo
            var servicio = new ServicioInscripcionesEventos(db, () => HOY, () => pagos, AlmacenDe, procesador,
                liberarReservasEncendido: () => true);

            InscripcionEventoDTO dto = await servicio.Inscribir(EVENTO_REINA,
                new InscribirEventoDTO { Cliente = "15191", FormaPago = "Efectivo", GenerarEnlacePago = false }, ClienteTienda("15191"));

            Assert.AreEqual(OrigenInscripcionEvento.TNV, dto.Origen);
            Assert.AreEqual(EstadoInscripcionEvento.Reservada, dto.Estado);
            Assert.AreEqual("Efectivo", dto.FormaPago);
            Assert.IsNull(dto.UrlPago);
            Assert.IsNull(dto.PagoTPVId);
            A.CallTo(() => pagos.IniciarPago(A<SolicitudPagoTPV>._, A<string>._)).MustNotHaveHappened();
            // El plazo de pago del evento (liberación automática encendida): 30/10 − 7 días
            Assert.AreEqual(new DateTime(2026, 10, 23), dto.FechaLimitePago);
        }

        [TestMethod]
        public async Task Inscribir_ClienteDeLaTienda_AOtro_403()
        {
            var ex = await Assert.ThrowsExceptionAsync<NestoBusinessException>(() => Servicio().Inscribir(EVENTO_REINA,
                new InscribirEventoDTO { Cliente = "20000", Origen = "TNV" }, ClienteTienda("15191")));

            Assert.AreEqual(HttpStatusCode.Forbidden, ex.StatusCode);
            Assert.AreEqual(0, inscripciones.Count);
        }

        /// <summary>NestoAPI#741: el servicio de la petición de un usuario, con el comercial JE (Jesus) y sin equipo.</summary>
        private ServicioInscripcionesEventos ServicioAcotado(ILectorVendedoresInscripcion lector)
        {
            ServicioInscripcionesEventos servicio = Servicio();
            servicio.AutorizadorInscripcion = new AutorizadorInscripcionEventos(lector);
            return servicio;
        }

        private static ILectorVendedoresInscripcion LectorDeJesus()
        {
            var lector = A.Fake<ILectorVendedoresInscripcion>();
            A.CallTo(() => lector.VendedorDelUsuario(A<IPrincipal>._)).Returns("JE");
            A.CallTo(() => lector.VendedoresDelEquipo(A<string>._, A<string>._)).Returns(Task.FromResult(new List<string> { "JE" }));
            A.CallTo(() => lector.VendedoresDelCliente("1", "15191", A<string>._)).Returns(Task.FromResult(new List<string> { "JE" }));
            A.CallTo(() => lector.VendedoresDelCliente("1", "20000", A<string>._)).Returns(Task.FromResult(new List<string> { "NV" }));
            return lector;
        }

        [TestMethod]
        public async Task Inscribir_Acotado_ComercialConSuCliente_Inscribe()
        {
            InscripcionEventoDTO dto = await ServicioAcotado(LectorDeJesus()).Inscribir(EVENTO_REINA,
                new InscribirEventoDTO { Cliente = "15191", Origen = "Nesto" }, VENDEDOR);

            Assert.AreEqual(1, inscripciones.Count);
            Assert.AreEqual("15191", dto.Cliente?.Trim());
        }

        [TestMethod]
        public async Task Inscribir_Acotado_ComercialConClienteAjeno_403DeUstedYNoInscribe()
        {
            var ex = await Assert.ThrowsExceptionAsync<NestoBusinessException>(() => ServicioAcotado(LectorDeJesus()).Inscribir(EVENTO_REINA,
                new InscribirEventoDTO { Cliente = "20000", Origen = "Nesto" }, VENDEDOR));

            Assert.AreEqual(HttpStatusCode.Forbidden, ex.StatusCode);
            Assert.AreEqual(PermisosEventos.MENSAJE_SIN_PERMISO_INSCRIBIR, ex.Message);
            Assert.AreEqual(0, inscripciones.Count);
            A.CallTo(() => pagos.IniciarPago(A<SolicitudPagoTPV>._, A<string>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task Inscribir_Acotado_ClienteDeLaTiendaASiMismo_NoPreguntaPorVendedores()
        {
            var lector = LectorDeJesus();
            _ = await ServicioAcotado(lector).Inscribir(EVENTO_REINA, new InscribirEventoDTO { Cliente = "15191", Origen = "TNV" }, ClienteTienda("15191"));

            Assert.AreEqual(1, inscripciones.Count);
            A.CallTo(() => lector.VendedorDelUsuario(A<IPrincipal>._)).MustNotHaveHappened();
        }

        // ---------------- Cobro del enlace ----------------

        [TestMethod]
        public async Task CobroEnlace_ReservadaPasaAPagadaYDisparaElCorte2()
        {
            Inscripcion(1, EVENTO_REINA, "15191", EstadoInscripcionEvento.Reservada, HOY.AddDays(3), pago: 555);

            InscripcionEventoDTO dto = await Servicio().RegistrarCobroEnlace(555, 50);

            Assert.AreEqual(EstadoInscripcionEvento.Pagada, dto.Estado);
            EventoInscripcion i = inscripciones.Single();
            Assert.AreEqual("Tarjeta", i.FormaPago);
            Assert.AreEqual(50, i.ImportePagado);
            Assert.AreEqual(HOY, i.FechaPago);
            Assert.AreEqual("NestoAPI", i.UsuarioPago);
            A.CallTo(() => procesador.Procesar(i, A<Evento>.That.Matches(e => e.Id == EVENTO_REINA))).MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public async Task CobroEnlace_DosNotificaciones_SoloUnaVezAlCorte2()
        {
            Inscripcion(1, EVENTO_REINA, "15191", EstadoInscripcionEvento.Reservada, HOY.AddDays(3), pago: 555);

            await Servicio().RegistrarCobroEnlace(555, 50);
            await Servicio().RegistrarCobroEnlace(555, 50);

            A.CallTo(() => procesador.Procesar(A<EventoInscripcion>._, A<Evento>._)).MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public async Task CobroEnlace_CaducadaQuePagaTarde_PasaAPagada()
        {
            Inscripcion(1, EVENTO_REINA, "15191", EstadoInscripcionEvento.Caducada, HOY.AddDays(-1), pago: 555);

            InscripcionEventoDTO dto = await Servicio().RegistrarCobroEnlace(555, 50);

            Assert.AreEqual(EstadoInscripcionEvento.Pagada, dto.Estado);
        }

        [TestMethod]
        public async Task CobroEnlace_Anulada_SeQuedaAnuladaYNoDisparaNada()
        {
            Inscripcion(1, EVENTO_REINA, "15191", EstadoInscripcionEvento.Anulada, HOY.AddDays(3), pago: 555);

            InscripcionEventoDTO dto = await Servicio().RegistrarCobroEnlace(555, 50);

            Assert.AreEqual(EstadoInscripcionEvento.Anulada, dto.Estado);
            A.CallTo(() => procesador.Procesar(A<EventoInscripcion>._, A<Evento>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task CobroEnlace_SinInscripcion_Null()
        {
            Assert.IsNull(await Servicio().RegistrarCobroEnlace(999, 50));
        }

        [TestMethod]
        public async Task CobroEnlace_SiFallaElCorte2_LaInscripcionSeQuedaPagada()
        {
            Inscripcion(1, EVENTO_REINA, "15191", EstadoInscripcionEvento.Reservada, HOY.AddDays(3), pago: 555);
            A.CallTo(() => procesador.Procesar(A<EventoInscripcion>._, A<Evento>._)).Throws(new InvalidOperationException("sin factura"));

            InscripcionEventoDTO dto = await Servicio().RegistrarCobroEnlace(555, 50);

            Assert.AreEqual(EstadoInscripcionEvento.Pagada, dto.Estado);
        }

        [TestMethod]
        public void ServicioPagos_SoloLosEnlacesDeInscripcion()
        {
            Assert.IsTrue(CobroInscripcionEvento.EsEnlaceDeInscripcion(new PagoTPV { Tipo = Constantes.TiposPagoTPV.TPV_VIRTUAL, Documento = "INS123" }));
            Assert.IsFalse(CobroInscripcionEvento.EsEnlaceDeInscripcion(new PagoTPV { Tipo = Constantes.TiposPagoTPV.TPV_VIRTUAL, Documento = "925607" }));
            Assert.IsFalse(CobroInscripcionEvento.EsEnlaceDeInscripcion(new PagoTPV { Tipo = Constantes.TiposPagoTPV.PEDIDO_APP, Documento = "INS123" }));
        }

        [TestMethod]
        public async Task ServicioPagos_ElCobroDeUnReintentoMarcaLaInscripcionDelEnlaceRaiz()
        {
            var servicioPagos = new ServicioPagos(A.Fake<IRedsysService>(), A.Fake<IContabilidadService>(), A.Fake<ILectorParametrosUsuario>(),
                A.Fake<IServicioCorreoElectronico>(), A.Fake<ILogService>(), A.Fake<ITarjetaClienteStore>());
            var llamadas = new List<(int, decimal)>();
            servicioPagos.RegistrarCobroInscripcion = (id, importe) => { llamadas.Add((id, importe)); return Task.CompletedTask; };

            await servicioPagos.RegistrarCobroInscripcionEvento(new PagoTPV { Id = 560, PagoOriginalId = 555, Tipo = "TPVVirtual", Documento = "INS100", Importe = 50 });
            await servicioPagos.RegistrarCobroInscripcionEvento(new PagoTPV { Id = 561, Tipo = "TPVVirtual", Documento = "123456", Importe = 50 });

            Assert.AreEqual(1, llamadas.Count);
            Assert.AreEqual((555, 50m), llamadas.Single());
        }

        [TestMethod]
        public async Task ServicioPagos_SiFallaLaInscripcion_NoLanza()
        {
            ILogService log = A.Fake<ILogService>();
            var servicioPagos = new ServicioPagos(A.Fake<IRedsysService>(), A.Fake<IContabilidadService>(), A.Fake<ILectorParametrosUsuario>(),
                A.Fake<IServicioCorreoElectronico>(), log, A.Fake<ITarjetaClienteStore>());
            servicioPagos.RegistrarCobroInscripcion = (id, importe) => throw new InvalidOperationException("BD caída");

            await servicioPagos.RegistrarCobroInscripcionEvento(new PagoTPV { Id = 555, Tipo = "TPVVirtual", Documento = "INS100", Importe = 50 });

            A.CallTo(() => log.LogError(A<string>.That.Contains("#611"), A<Exception>._)).MustHaveHappenedOnceExactly();
        }

        // ---------------- Pago a mano ----------------

        [TestMethod]
        public async Task MarcarPagada_TransferenciaAdministracion_PagadaConQuienYCuandoYDisparaElCorte2()
        {
            // Carlos (19/11/26): «Marcar pagada» es solo de Administración (las tiendas cobran la señal en Cajas)
            Inscripcion(1, EVENTO_REINA, "15191", EstadoInscripcionEvento.Reservada, HOY.AddDays(3));

            InscripcionEventoDTO dto = await Servicio().MarcarPagada(1,
                new MarcarPagoInscripcionDTO { FormaPago = "Transferencia", Importe = 50 }, Usuario("NUEVAVISION\\Aida", "Administración"));

            Assert.AreEqual(EstadoInscripcionEvento.Pagada, dto.Estado);
            EventoInscripcion i = inscripciones.Single();
            Assert.AreEqual("Transferencia", i.FormaPago);
            Assert.AreEqual(50, i.ImportePagado);
            Assert.AreEqual("NUEVAVISION\\Aida", i.UsuarioPago);
            Assert.AreEqual(HOY, i.FechaPago);
            A.CallTo(() => procesador.Procesar(i, A<Evento>._)).MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public async Task MarcarPagada_SinImporte_ElDeLaSenalDelEvento()
        {
            Inscripcion(1, EVENTO_REINA, "15191", EstadoInscripcionEvento.Reservada, HOY.AddDays(3));

            await Servicio().MarcarPagada(1, new MarcarPagoInscripcionDTO { FormaPago = "Transferencia", Fecha = HOY.AddDays(-1) }, DIRECCION);

            Assert.AreEqual(50, inscripciones.Single().ImportePagado);
            Assert.AreEqual(HOY.AddDays(-1), inscripciones.Single().FechaPago);
        }

        [TestMethod]
        public async Task MarcarPagada_DeOtraTienda_403()
        {
            Inscripcion(1, EVENTO_REINA, "15191", EstadoInscripcionEvento.Reservada, HOY.AddDays(3));

            var ex = await Assert.ThrowsExceptionAsync<NestoBusinessException>(() => Servicio().MarcarPagada(1,
                new MarcarPagoInscripcionDTO { FormaPago = "Transferencia" }, PALOMA));

            Assert.AreEqual(HttpStatusCode.Forbidden, ex.StatusCode);
            Assert.AreEqual("Reservada", inscripciones.Single().Estado);
        }

        [TestMethod]
        public async Task MarcarPagada_AdministracionEnCualquierTienda_Pagada()
        {
            Inscripcion(1, EVENTO_REINA, "15191", EstadoInscripcionEvento.Reservada, HOY.AddDays(3));
            Inscripcion(2, EVENTO_ALCOBENDAS, "20000", EstadoInscripcionEvento.Reservada, HOY.AddDays(1));
            IPrincipal administracion = Usuario("NUEVAVISION\\Admin", "Administración");

            await Servicio().MarcarPagada(1, new MarcarPagoInscripcionDTO { FormaPago = "Transferencia" }, administracion);
            await Servicio().MarcarPagada(2, new MarcarPagoInscripcionDTO { FormaPago = "Tarjeta" }, administracion);

            Assert.IsTrue(inscripciones.All(i => i.Estado == "Pagada"));
            Assert.AreEqual("NUEVAVISION\\Admin", inscripciones.First().UsuarioPago);
        }

        [TestMethod]
        public async Task Inscribir_EnEfectivo_SeQuedaReservadaHastaQueLaMarquenPagada()
        {
            await Servicio().Inscribir(EVENTO_REINA, new InscribirEventoDTO { Cliente = "15191", Origen = "Nesto", FormaPago = "Efectivo" }, VENDEDOR);

            EventoInscripcion i = inscripciones.Single();
            Assert.AreEqual("Reservada", i.Estado);
            Assert.AreEqual("Efectivo", i.FormaPago);
            Assert.IsNull(i.ImportePagado);
            Assert.IsNotNull(i.FechaLimitePago, "Caduca igual que la de tarjeta sin cobrar");
            A.CallTo(() => procesador.Procesar(A<EventoInscripcion>._, A<Evento>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task MarcarPagada_EnEfectivo_LaTienda403_AdministracionLaPonePagadaSinContabilizarNada()
        {
            // Carlos (15/10/26): «Marcar pagada» no contabiliza nada. Carlos (19/11/26): la tienda ya no la usa (cobra en Cajas).
            await Servicio().Inscribir(EVENTO_REINA, new InscribirEventoDTO { Cliente = "15191", Origen = "Nesto", FormaPago = "Efectivo" }, VENDEDOR);
            int id = inscripciones.Single().Id;
            var tienda = await Assert.ThrowsExceptionAsync<NestoBusinessException>(() => Servicio().MarcarPagada(id,
                new MarcarPagoInscripcionDTO { FormaPago = "Efectivo", Importe = 50 }, REINA));
            Assert.AreEqual(HttpStatusCode.Forbidden, tienda.StatusCode);
            StringAssert.Contains(tienda.Message, "Cajas");

            InscripcionEventoDTO dto = await Servicio().MarcarPagada(id,
                new MarcarPagoInscripcionDTO { FormaPago = "Efectivo", Importe = 50 }, Usuario("NUEVAVISION\\Aida", "Administración"));

            EventoInscripcion i = inscripciones.Single();
            Assert.AreEqual("Pagada", i.Estado);
            Assert.AreEqual(EstadoInscripcionEvento.Pagada, dto.Estado);
            Assert.AreEqual("Efectivo", i.FormaPago);
            Assert.AreEqual(50, i.ImportePagado);
            Assert.AreEqual("NUEVAVISION\\Aida", i.UsuarioPago);
            A.CallTo(() => pagos.IniciarPago(A<SolicitudPagoTPV>._, A<string>._)).MustNotHaveHappened();
            A.CallTo(() => procesador.Procesar(i, A<Evento>._)).MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public async Task MarcarPagada_EnEfectivo_AdministracionTambien()
        {
            Inscripcion(1, EVENTO_ALCOBENDAS, "15191", EstadoInscripcionEvento.Reservada, HOY.AddDays(1)).FormaPago = "Efectivo";

            await Servicio().MarcarPagada(1, new MarcarPagoInscripcionDTO { FormaPago = "Efectivo" },
                Usuario("NUEVAVISION\\Admin", "Administración"));

            Assert.AreEqual("Pagada", inscripciones.Single().Estado);
            Assert.AreEqual(80, inscripciones.Single().ImportePagado);
        }

        [TestMethod]
        public async Task MarcarPagada_SinFormaDePago_400ConLasTres()
        {
            Inscripcion(1, EVENTO_REINA, "15191", EstadoInscripcionEvento.Reservada, HOY.AddDays(3));

            var ex = await Assert.ThrowsExceptionAsync<NestoBusinessException>(() => Servicio().MarcarPagada(1,
                new MarcarPagoInscripcionDTO { FormaPago = "Bizum" }, DIRECCION));

            Assert.AreEqual("Indique cómo ha pagado: Tarjeta, Transferencia o Efectivo.", ex.Message);
            Assert.AreEqual("Reservada", inscripciones.Single().Estado);
        }

        [TestMethod]
        public async Task MarcarPagada_EventoSinTienda_SoloAdministracion()
        {
            // Carlos (19/11/26): ni la tienda ni Tienda online (que mantiene los eventos sin tienda): solo Administración y Dirección
            eventos.Single(e => e.Id == EVENTO_REINA).Almacen = null;
            Inscripcion(1, EVENTO_REINA, "15191", EstadoInscripcionEvento.Reservada, HOY.AddDays(3));

            var ex = await Assert.ThrowsExceptionAsync<NestoBusinessException>(() => Servicio().MarcarPagada(1,
                new MarcarPagoInscripcionDTO { FormaPago = "Transferencia" }, REINA));
            Assert.AreEqual(HttpStatusCode.Forbidden, ex.StatusCode);
            ex = await Assert.ThrowsExceptionAsync<NestoBusinessException>(() => Servicio().MarcarPagada(1,
                new MarcarPagoInscripcionDTO { FormaPago = "Transferencia" }, Usuario("NUEVAVISION\\Laura", "TiendaOnline")));
            Assert.AreEqual(HttpStatusCode.Forbidden, ex.StatusCode);

            await Servicio().MarcarPagada(1, new MarcarPagoInscripcionDTO { FormaPago = "Transferencia" }, Usuario("NUEVAVISION\\Aida", "Administración"));
            Assert.AreEqual("Pagada", inscripciones.Single().Estado);
        }

        [TestMethod]
        public async Task MarcarPagada_Vendedor_403()
        {
            Inscripcion(1, EVENTO_REINA, "15191", EstadoInscripcionEvento.Reservada, HOY.AddDays(3));

            var ex = await Assert.ThrowsExceptionAsync<NestoBusinessException>(() => Servicio().MarcarPagada(1,
                new MarcarPagoInscripcionDTO { FormaPago = "Transferencia" }, VENDEDOR));
            Assert.AreEqual(HttpStatusCode.Forbidden, ex.StatusCode);
        }

        [TestMethod]
        public async Task MarcarPagada_YaPagada_400()
        {
            Inscripcion(1, EVENTO_REINA, "15191", EstadoInscripcionEvento.Pagada);

            await Assert.ThrowsExceptionAsync<NestoBusinessException>(() => Servicio().MarcarPagada(1,
                new MarcarPagoInscripcionDTO { FormaPago = "Transferencia" }, REINA));
            A.CallTo(() => procesador.Procesar(A<EventoInscripcion>._, A<Evento>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task MarcarPagada_SinFormaDePagoOFechaFutura_400()
        {
            Inscripcion(1, EVENTO_REINA, "15191", EstadoInscripcionEvento.Reservada, HOY.AddDays(3));

            await Assert.ThrowsExceptionAsync<NestoBusinessException>(() => Servicio().MarcarPagada(1,
                new MarcarPagoInscripcionDTO { FormaPago = "Bizum" }, REINA));
            await Assert.ThrowsExceptionAsync<NestoBusinessException>(() => Servicio().MarcarPagada(1,
                new MarcarPagoInscripcionDTO { FormaPago = "Transferencia", Fecha = HOY.AddDays(1) }, REINA));
            Assert.AreEqual("Reservada", inscripciones.Single().Estado);
        }

        // ---------------- Transferencia sin inscripción previa ----------------

        [TestMethod]
        public async Task Transferencia_SinInscripcionPrevia_LaCreaPagadaConOrigenCobro()
        {
            senales.Add(new EventoSenal { Id = 7, EventoId = EVENTO_REINA, Empresa = "1", Cliente = "15191", Contacto = "0  ", NumOrdenExtracto = 3054909, Importe = 50 });

            InscripcionEventoDTO dto = await Servicio().InscribirDesdeTransferencia(7, "NUEVAVISION\\Admin");

            EventoInscripcion i = inscripciones.Single();
            Assert.AreEqual("Cobro", i.Origen, "29/10/26: Cobro, no Transferencia (pudo ser un enlace o caja)");
            Assert.AreEqual(OrigenInscripcionEvento.Cobro, dto.Origen);
            Assert.AreEqual("Pagada", i.Estado);
            Assert.AreEqual("Transferencia", i.FormaPago);
            Assert.AreEqual(7, i.EventoSenalId);
            Assert.AreEqual(50, i.ImportePagado);
            Assert.IsNull(i.FechaLimitePago);
            Assert.AreEqual(EstadoInscripcionEvento.Pagada, dto.Estado);
            A.CallTo(() => procesador.Procesar(i, A<Evento>._)).MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public async Task Transferencia_ConInscripcionReservada_PagaEsaYNoCreaOtra()
        {
            Inscripcion(1, EVENTO_REINA, "15191", EstadoInscripcionEvento.Reservada, HOY.AddDays(3));
            senales.Add(new EventoSenal { Id = 7, EventoId = EVENTO_REINA, Empresa = "1", Cliente = "15191", Contacto = "0  ", NumOrdenExtracto = 3054909, Importe = 50 });

            await Servicio().InscribirDesdeTransferencia(7, "NUEVAVISION\\Admin");

            Assert.AreEqual(1, inscripciones.Count);
            Assert.AreEqual("Pagada", inscripciones.Single().Estado);
            Assert.AreEqual("NestoApp", inscripciones.Single().Origen, "Conserva el origen de la inscripción");
            Assert.AreEqual(7, inscripciones.Single().EventoSenalId);
        }

        [TestMethod]
        public async Task Transferencia_YaPagada_SoloApuntaLaSenal()
        {
            Inscripcion(1, EVENTO_REINA, "15191", EstadoInscripcionEvento.Pagada);
            senales.Add(new EventoSenal { Id = 7, EventoId = EVENTO_REINA, Empresa = "1", Cliente = "15191", Contacto = "0  ", NumOrdenExtracto = 3054909, Importe = 50 });

            await Servicio().InscribirDesdeTransferencia(7, "NUEVAVISION\\Admin");

            Assert.AreEqual(7, inscripciones.Single().EventoSenalId);
            A.CallTo(() => procesador.Procesar(A<EventoInscripcion>._, A<Evento>._)).MustNotHaveHappened();
        }

        // ---------------- NestoAPI#614: curso comprado en la tienda PrestaShop ----------------

        private ServicioInscripcionesEventos ServicioTienda(bool encendido = true) =>
            new ServicioInscripcionesEventos(db, () => HOY, () => pagos, AlmacenDe, procesador, null, null, () => encendido);

        private static readonly IPrincipal TIENDA_ONLINE = Usuario("NUEVAVISION\\TiendaOnline", "TiendaOnline");

        private CursoTiendaDTO CompraCurso(string producto = "CURSOCLOASMA", decimal importe = 50) =>
            new CursoTiendaDTO { Empresa = "1", Cliente = "15191", Producto = producto, Importe = importe, Fecha = HOY, ReferenciaTienda = "XKBKNABJK" };

        [TestMethod]
        public async Task CursoTienda_SinInscripcion_LaCreaConOrigenPrestashopPagadaYSigueElCorte2()
        {
            eventos[0].ProductoCurso = "CURSOCLOASMA   ";

            InscripcionEventoDTO dto = await ServicioTienda().InscribirDesdeTienda(CompraCurso(), TIENDA_ONLINE);

            EventoInscripcion i = inscripciones.Single();
            Assert.AreEqual(EVENTO_REINA, i.EventoId);
            Assert.AreEqual("PrestaShop", i.Origen);
            Assert.AreEqual("Pagada", i.Estado);
            Assert.AreEqual("Tarjeta", i.FormaPago);
            Assert.AreEqual(50, i.ImportePagado);
            Assert.AreEqual("0", i.Contacto?.Trim(), "El contacto principal");
            Assert.IsNull(i.PagoTPVId, "Sin enlace: la factura se cobra como los pedidos de la tienda");
            Assert.AreEqual(EstadoInscripcionEvento.Pagada, dto.Estado);
            A.CallTo(() => procesador.Procesar(i, A<Evento>._)).MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public async Task CursoTienda_ConInscripcionReservada_PagaEsa()
        {
            eventos[0].ProductoCurso = "CURSOCLOASMA";
            Inscripcion(1, EVENTO_REINA, "15191", EstadoInscripcionEvento.Reservada, HOY.AddDays(3));

            await ServicioTienda().InscribirDesdeTienda(CompraCurso(), TIENDA_ONLINE);

            Assert.AreEqual(1, inscripciones.Count);
            Assert.AreEqual("Pagada", inscripciones.Single().Estado);
            Assert.AreEqual("NestoApp", inscripciones.Single().Origen);
        }

        [TestMethod]
        public async Task CursoTienda_DosVeces_NoPagaDosVeces()
        {
            eventos[0].ProductoCurso = "CURSOCLOASMA";

            await ServicioTienda().InscribirDesdeTienda(CompraCurso(), TIENDA_ONLINE);
            await ServicioTienda().InscribirDesdeTienda(CompraCurso(), TIENDA_ONLINE);

            Assert.AreEqual(1, inscripciones.Count);
            A.CallTo(() => procesador.Procesar(A<EventoInscripcion>._, A<Evento>._)).MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public async Task CursoTienda_ImporteDistinto_SePagaConLoCobradoYElCorte2DecideNoAutomatizar()
        {
            eventos[0].ProductoCurso = "CURSOCLOASMA";

            await ServicioTienda().InscribirDesdeTienda(CompraCurso(importe: 60), TIENDA_ONLINE);

            Assert.AreEqual(60, inscripciones.Single().ImportePagado);
        }

        [TestMethod]
        public async Task CursoTienda_SinEventoConEsaReferencia_404()
        {
            NestoBusinessException ex = await Assert.ThrowsExceptionAsync<NestoBusinessException>(
                () => ServicioTienda().InscribirDesdeTienda(CompraCurso("NOEXISTE"), TIENDA_ONLINE));

            Assert.AreEqual(HttpStatusCode.NotFound, ex.StatusCode);
            StringAssert.Contains(ex.Message, "XKBKNABJK");
            Assert.IsFalse(inscripciones.Any());
        }

        [TestMethod]
        public async Task CursoTienda_EventoPasado_NoCuenta()
        {
            eventos[1].ProductoCurso = "CURSOPEELING";

            await Assert.ThrowsExceptionAsync<NestoBusinessException>(() => ServicioTienda(true)
                .InscribirDesdeTienda(new CursoTiendaDTO { Cliente = "15191", Producto = "CURSOPEELING", Importe = 80, Fecha = new DateTime(2026, 10, 20) }, TIENDA_ONLINE));
        }

        /// <summary>
        /// Carlos (22/10/26): un producto forzado (un curso que ya existe, p. ej. 90077) lo pueden compartir varios eventos. Antes
        /// era un 400 («cada curso tiene que tener su referencia»); ahora se elige el evento: el de su reserva, si la tiene.
        /// </summary>
        [TestMethod]
        public async Task CursoTienda_ProductoForzadoCompartido_ElEventoDeSuReserva()
        {
            eventos[0].ProductoCurso = "90077";
            eventos[1].ProductoCurso = "90077";
            Inscripcion(1, EVENTO_REINA, "15191", EstadoInscripcionEvento.Reservada, HOY.AddDays(3));

            InscripcionEventoDTO dto = await ServicioTienda().InscribirDesdeTienda(CompraCurso("90077"), TIENDA_ONLINE);

            Assert.AreEqual(EVENTO_REINA, dto.EventoId);
            Assert.AreEqual(1, inscripciones.Count);
            Assert.AreEqual("Pagada", inscripciones.Single().Estado);
        }

        [TestMethod]
        public async Task CursoTienda_ProductoForzadoCompartidoSinReserva_ElMasCercanoOElQueDigaNesto()
        {
            eventos[0].ProductoCurso = "90077"; // 30/10
            eventos[1].ProductoCurso = "90077"; // 16/10

            InscripcionEventoDTO cercano = await ServicioTienda().InscribirDesdeTienda(CompraCurso("90077", 80), TIENDA_ONLINE);
            Assert.AreEqual(EVENTO_ALCOBENDAS, cercano.EventoId);

            CursoTiendaDTO conEvento = CompraCurso("90077");
            conEvento.Cliente = "20000";
            conEvento.EventoId = EVENTO_REINA;
            InscripcionEventoDTO elegido = await ServicioTienda().InscribirDesdeTienda(conEvento, TIENDA_ONLINE);
            Assert.AreEqual(EVENTO_REINA, elegido.EventoId);
        }

        [TestMethod]
        public async Task CursoTienda_ProductoForzado_LaModalidadSaleDeLoPagado()
        {
            eventos[0].ProductoCurso = "90077";
            eventos[0].ImporteSenal = 100;
            eventos[0].ImporteSenalNoReembolsable = 60;

            _ = await ServicioTienda().InscribirDesdeTienda(CompraCurso("90077", 60), TIENDA_ONLINE);
            Assert.AreEqual("NoReembolsable", inscripciones.Single().Modalidad);

            CursoTiendaDTO otra = CompraCurso("90077", 75);
            otra.Cliente = "20000";
            _ = await ServicioTienda().InscribirDesdeTienda(otra, TIENDA_ONLINE);
            Assert.AreEqual("Reembolsable", inscripciones.Single(i => i.Cliente.Trim() == "20000").Modalidad,
                "No coincide con ninguna: reembolsable (y queda en ELMAH)");
        }

        [TestMethod]
        public async Task CursoTienda_CombinacionSinCupon_NoReembolsableAunqueElImporteSeaElDeLaOtra()
        {
            eventos[0].ProductoCurso = "90077";
            eventos[0].ImporteSenal = 100;
            eventos[0].ImporteSenalNoReembolsable = 60;
            CursoTiendaDTO compra = CompraCurso("90077", 100);
            compra.Combinacion = "90077NR";

            InscripcionEventoDTO dto = await ServicioTienda().InscribirDesdeTienda(compra, TIENDA_ONLINE);

            Assert.AreEqual(EVENTO_REINA, dto.EventoId);
            Assert.AreEqual("NoReembolsable", inscripciones.Single().Modalidad);
        }

        [TestMethod]
        public async Task CursoTienda_ProductoDeNestoQueAcabaEnNR_SeReconoceTalCual()
        {
            eventos[0].ProductoCurso = "CURSONR";

            InscripcionEventoDTO dto = await ServicioTienda().InscribirDesdeTienda(CompraCurso("CURSONR", 50), TIENDA_ONLINE);

            Assert.AreEqual(EVENTO_REINA, dto.EventoId);
            Assert.AreEqual("Reembolsable", inscripciones.Single().Modalidad, "Por el importe (50 = la reembolsable)");
        }

        [TestMethod]
        public async Task CursoTienda_ReferenciaDelEvento_LaModalidadSaleDeLaReferenciaNoDelImporte()
        {
            eventos[0].ProductoCurso = "EVENTO00001";
            eventos[0].ImporteSenal = 100;
            eventos[0].ImporteSenalNoReembolsable = 60;
            Inscripcion(1, EVENTO_REINA, "15191", EstadoInscripcionEvento.Reservada, HOY.AddDays(3)).Modalidad = "Reembolsable";

            _ = await ServicioTienda().InscribirDesdeTienda(CompraCurso("EVENTO00001NR", 100), TIENDA_ONLINE);

            EventoInscripcion i = inscripciones.Single();
            Assert.AreEqual("NoReembolsable", i.Modalidad, "La referencia manda (aunque el importe sea el de la reembolsable)");
            Assert.AreEqual("Pagada", i.Estado);
        }

        [TestMethod]
        public async Task CursoTienda_ReferenciaDeOtroEventoOInexistente_400o404()
        {
            CursoTiendaDTO compra = CompraCurso("EVENTO00001");
            compra.EventoId = EVENTO_ALCOBENDAS;
            await Assert.ThrowsExceptionAsync<NestoBusinessException>(() => ServicioTienda().InscribirDesdeTienda(compra, TIENDA_ONLINE));

            NestoBusinessException ex = await Assert.ThrowsExceptionAsync<NestoBusinessException>(
                () => ServicioTienda().InscribirDesdeTienda(CompraCurso("EVENTO00099"), TIENDA_ONLINE));
            Assert.AreEqual(HttpStatusCode.NotFound, ex.StatusCode);
            Assert.IsFalse(inscripciones.Any());
        }

        [TestMethod]
        public async Task CursoTienda_Apagado_400()
        {
            eventos[0].ProductoCurso = "CURSOCLOASMA";

            NestoBusinessException ex = await Assert.ThrowsExceptionAsync<NestoBusinessException>(
                () => ServicioTienda(false).InscribirDesdeTienda(CompraCurso(), TIENDA_ONLINE));

            StringAssert.Contains(ex.Message, InterruptoresEventos.CLAVE_CURSOS_TIENDA);
            Assert.IsFalse(inscripciones.Any());
        }

        [TestMethod]
        public async Task CursoTienda_ClienteDeLaTienda_403()
        {
            eventos[0].ProductoCurso = "CURSOCLOASMA";

            NestoBusinessException ex = await Assert.ThrowsExceptionAsync<NestoBusinessException>(
                () => ServicioTienda().InscribirDesdeTienda(CompraCurso(), ClienteTienda("15191")));

            Assert.AreEqual(HttpStatusCode.Forbidden, ex.StatusCode);
        }

        // ---------------- Anular ----------------

        [TestMethod]
        public async Task Anular_Reservada_Anulada()
        {
            Inscripcion(1, EVENTO_REINA, "15191", EstadoInscripcionEvento.Reservada, HOY.AddDays(3));

            InscripcionEventoDTO dto = await Servicio().Anular(1, VENDEDOR);

            Assert.AreEqual(EstadoInscripcionEvento.Anulada, dto.Estado);
            Assert.AreEqual("NUEVAVISION\\Jesus", inscripciones.Single().Usuario);
        }

        [TestMethod]
        public async Task Anular_Pagada_400()
        {
            Inscripcion(1, EVENTO_REINA, "15191", EstadoInscripcionEvento.Pagada);

            await Assert.ThrowsExceptionAsync<NestoBusinessException>(() => Servicio().Anular(1, DIRECCION));
            Assert.AreEqual("Pagada", inscripciones.Single().Estado);
        }

        [TestMethod]
        public async Task Anular_ClienteDeLaTiendaLaDeOtro_403()
        {
            Inscripcion(1, EVENTO_REINA, "20000", EstadoInscripcionEvento.Reservada, HOY.AddDays(3));

            var ex = await Assert.ThrowsExceptionAsync<NestoBusinessException>(() => Servicio().Anular(1, ClienteTienda("15191")));
            Assert.AreEqual(HttpStatusCode.Forbidden, ex.StatusCode);
        }

        // ---------------- Anular con su enlace de pago (Carlos 16/12/26) ----------------

        private List<Modificacion> modificaciones;
        private int vecesAnularEnlaces;

        /// <summary>El servicio con el UPDATE de los enlaces en memoria (solo pendientes y TPV virtual, como el SQL) y sin transacción real.</summary>
        private ServicioInscripcionesEventos ServicioAnularConEnlace(Action antesDeAnular = null)
        {
            modificaciones = new List<Modificacion>();
            ServicioInscripcionesEventos servicio = Servicio();
            servicio.ApuntarModificacion = (tabla, anterior, nuevo, usuario) =>
            {
                modificaciones.Add(new Modificacion { Tabla = tabla, Anterior = anterior, Nuevo = nuevo, Usuario = usuario });
                return Task.CompletedTask;
            };
            servicio.EnTransaccion = (operacion, trabajo) => trabajo();
            servicio.AnularEnlacesPago = (empresa, ids) =>
            {
                vecesAnularEnlaces++;
                antesDeAnular?.Invoke();
                List<int> hechos = pagosTPV.Where(p => ids.Contains(p.Id) && p.Empresa == empresa && p.Tipo == Constantes.TiposPagoTPV.TPV_VIRTUAL
                    && p.Estado == Constantes.EstadosPagoTPV.PENDIENTE).Select(p => p.Id).ToList();
                foreach (PagoTPV p in pagosTPV.Where(p => hechos.Contains(p.Id)))
                {
                    p.Estado = Constantes.EstadosPagoTPV.CANCELADO;
                }
                return Task.FromResult(hechos);
            };
            return servicio;
        }

        private PagoTPV Enlace(int id, string estado, decimal importe = 120, int? original = null)
        {
            var p = new PagoTPV
            {
                Id = id, Empresa = "1", Tipo = Constantes.TiposPagoTPV.TPV_VIRTUAL, Estado = estado, Importe = importe, Cliente = "15191",
                Descripcion = "Inscripción Masterclass", NumeroOrden = "INS1", PagoOriginalId = original, TokenAcceso = Guid.NewGuid()
            };
            pagosTPV.Add(p);
            return p;
        }

        [TestMethod]
        public async Task AnularConEnlace_ContestaSi_AnulaLasDosCosasConRastro()
        {
            Enlace(700, Constantes.EstadosPagoTPV.PENDIENTE);
            Inscripcion(1, EVENTO_REINA, "15191", EstadoInscripcionEvento.Reservada, HOY.AddDays(3), pago: 700);

            InscripcionEventoDTO dto = await ServicioAnularConEnlace().Anular(1, VENDEDOR, true);

            Assert.AreEqual(EstadoInscripcionEvento.Anulada, dto.Estado);
            Assert.AreEqual(Constantes.EstadosPagoTPV.CANCELADO, pagosTPV.Single().Estado);
            Assert.AreEqual(ResultadoEnlaceAlAnularInscripcion.Anulado, dto.ResultadoEnlacePago);
            StringAssert.Contains(dto.Avisos.Single(), "120,00 €");
            Modificacion rastro = modificaciones.Single();
            Assert.AreEqual("PagosTPV", rastro.Tabla);
            Assert.AreEqual("NUEVAVISION\\Jesus", rastro.Usuario);
            StringAssert.Contains(rastro.Nuevo, "Anulada la inscripción 1");
        }

        [TestMethod]
        public async Task AnularConEnlace_DenegadoConReintentoPendiente_AnulaElReintento()
        {
            Enlace(700, Constantes.EstadosPagoTPV.DENEGADO);
            Enlace(701, Constantes.EstadosPagoTPV.PENDIENTE, original: 700);
            Inscripcion(1, EVENTO_REINA, "15191", EstadoInscripcionEvento.Reservada, HOY.AddDays(3), pago: 700);

            InscripcionEventoDTO dto = await ServicioAnularConEnlace().Anular(1, VENDEDOR, true);

            Assert.AreEqual(ResultadoEnlaceAlAnularInscripcion.Anulado, dto.ResultadoEnlacePago);
            Assert.AreEqual(Constantes.EstadosPagoTPV.DENEGADO, pagosTPV.Single(p => p.Id == 700).Estado);
            Assert.AreEqual(Constantes.EstadosPagoTPV.CANCELADO, pagosTPV.Single(p => p.Id == 701).Estado);
        }

        [TestMethod]
        public async Task AnularConEnlace_ContestaNo_SinParametro_ElEnlaceSiguePendienteComoHoy()
        {
            Enlace(700, Constantes.EstadosPagoTPV.PENDIENTE);
            Inscripcion(1, EVENTO_REINA, "15191", EstadoInscripcionEvento.Reservada, HOY.AddDays(3), pago: 700);

            InscripcionEventoDTO dto = await ServicioAnularConEnlace().Anular(1, VENDEDOR);

            Assert.AreEqual(EstadoInscripcionEvento.Anulada, dto.Estado);
            Assert.AreEqual(Constantes.EstadosPagoTPV.PENDIENTE, pagosTPV.Single().Estado);
            Assert.IsNull(dto.ResultadoEnlacePago);
            Assert.IsNull(dto.Avisos);
            Assert.AreEqual(0, vecesAnularEnlaces);
            Assert.IsFalse(modificaciones.Any());
        }

        [TestMethod]
        public async Task AnularConEnlace_Compartido_SoloLaInscripcionYLoDice()
        {
            Enlace(700, Constantes.EstadosPagoTPV.PENDIENTE, 240);
            Inscripcion(1, EVENTO_REINA, "15191", EstadoInscripcionEvento.Reservada, HOY.AddDays(3), pago: 700);
            Inscripcion(2, EVENTO_ALCOBENDAS, "15191", EstadoInscripcionEvento.Reservada, HOY.AddDays(3), pago: 700);
            Inscripcion(3, EVENTO_ALCOBENDAS, "15191", EstadoInscripcionEvento.Anulada, HOY.AddDays(3), pago: 700);

            InscripcionEventoDTO dto = await ServicioAnularConEnlace().Anular(1, VENDEDOR, true);

            Assert.AreEqual(EstadoInscripcionEvento.Anulada, dto.Estado);
            Assert.AreEqual(Constantes.EstadosPagoTPV.PENDIENTE, pagosTPV.Single().Estado);
            Assert.AreEqual(ResultadoEnlaceAlAnularInscripcion.Compartido, dto.ResultadoEnlacePago);
            CollectionAssert.AreEqual(new List<int> { 2 }, dto.EnlacePagoCompartidoCon);
            StringAssert.Contains(dto.Avisos.Single(), "NO su enlace");
            Assert.AreEqual(0, vecesAnularEnlaces);
        }

        [TestMethod]
        public async Task AnularConEnlace_PagadoAntesDeLeer_409YNadaCambia()
        {
            Enlace(700, Constantes.EstadosPagoTPV.AUTORIZADO);
            Inscripcion(1, EVENTO_REINA, "15191", EstadoInscripcionEvento.Reservada, HOY.AddDays(3), pago: 700);

            var ex = await Assert.ThrowsExceptionAsync<NestoBusinessException>(() => ServicioAnularConEnlace().Anular(1, VENDEDOR, true));

            Assert.AreEqual(HttpStatusCode.Conflict, ex.StatusCode);
            Assert.AreEqual("Reservada", inscripciones.Single().Estado);
            A.CallTo(() => db.SaveChangesAsync()).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task AnularConEnlace_PagadoEntreMedias_409YNadaCambia()
        {
            PagoTPV enlace = Enlace(700, Constantes.EstadosPagoTPV.PENDIENTE);
            Inscripcion(1, EVENTO_REINA, "15191", EstadoInscripcionEvento.Reservada, HOY.AddDays(3), pago: 700);

            var ex = await Assert.ThrowsExceptionAsync<NestoBusinessException>(
                () => ServicioAnularConEnlace(() => enlace.Estado = Constantes.EstadosPagoTPV.AUTORIZADO).Anular(1, VENDEDOR, true));

            Assert.AreEqual(HttpStatusCode.Conflict, ex.StatusCode);
            Assert.AreEqual("Reservada", inscripciones.Single().Estado);
            Assert.AreEqual(Constantes.EstadosPagoTPV.AUTORIZADO, enlace.Estado);
            Assert.IsFalse(modificaciones.Any());
            A.CallTo(() => db.SaveChangesAsync()).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task AnularConEnlace_InscripcionYaPagada_409()
        {
            Enlace(700, Constantes.EstadosPagoTPV.AUTORIZADO);
            Inscripcion(1, EVENTO_REINA, "15191", EstadoInscripcionEvento.Pagada, pago: 700);

            var ex = await Assert.ThrowsExceptionAsync<NestoBusinessException>(() => ServicioAnularConEnlace().Anular(1, VENDEDOR, true));

            Assert.AreEqual(HttpStatusCode.Conflict, ex.StatusCode);
            Assert.AreEqual("Pagada", inscripciones.Single().Estado);
        }

        [TestMethod]
        public async Task AnularConEnlace_DenegadoOAnulado_SoloLaInscripcion()
        {
            Enlace(700, Constantes.EstadosPagoTPV.CANCELADO);
            Inscripcion(1, EVENTO_REINA, "15191", EstadoInscripcionEvento.Reservada, HOY.AddDays(3), pago: 700);

            InscripcionEventoDTO dto = await ServicioAnularConEnlace().Anular(1, VENDEDOR, true);

            Assert.AreEqual(EstadoInscripcionEvento.Anulada, dto.Estado);
            Assert.AreEqual(ResultadoEnlaceAlAnularInscripcion.NoPendiente, dto.ResultadoEnlacePago);
            Assert.AreEqual(0, vecesAnularEnlaces);
        }

        [TestMethod]
        public async Task AnularConEnlace_SinEnlace_SoloLaInscripcion()
        {
            Inscripcion(1, EVENTO_REINA, "15191", EstadoInscripcionEvento.Inscrita);

            InscripcionEventoDTO dto = await ServicioAnularConEnlace().Anular(1, VENDEDOR, true);

            Assert.AreEqual(EstadoInscripcionEvento.Anulada, dto.Estado);
            Assert.AreEqual(ResultadoEnlaceAlAnularInscripcion.SinEnlace, dto.ResultadoEnlacePago);
        }

        [TestMethod]
        public async Task AnularConEnlace_ElClienteDeLaTienda_LaSuya()
        {
            Enlace(700, Constantes.EstadosPagoTPV.PENDIENTE);
            Inscripcion(1, EVENTO_REINA, "15191", EstadoInscripcionEvento.Reservada, HOY.AddDays(3), pago: 700);

            InscripcionEventoDTO dto = await ServicioAnularConEnlace().Anular(1, ClienteTienda("15191"), true);

            Assert.AreEqual(ResultadoEnlaceAlAnularInscripcion.Anulado, dto.ResultadoEnlacePago);
        }

        [TestMethod]
        public async Task AnularConEnlace_LaClientaSinElParametro_TambienSeAnulaSuEnlace()
        {
            // Las versiones de la app ya instaladas no mandan el parámetro
            Enlace(700, Constantes.EstadosPagoTPV.PENDIENTE);
            Inscripcion(1, EVENTO_REINA, "15191", EstadoInscripcionEvento.Reservada, HOY.AddDays(3), pago: 700);

            InscripcionEventoDTO dto = await ServicioAnularConEnlace().Anular(1, ClienteTienda("15191"), false);

            Assert.AreEqual(EstadoInscripcionEvento.Anulada, dto.Estado);
            Assert.AreEqual(Constantes.EstadosPagoTPV.CANCELADO, pagosTPV.Single().Estado);
        }

        [TestMethod]
        public async Task AnularConEnlace_UnEmpleadoSinElParametro_ElEnlaceNoSeToca()
        {
            Enlace(700, Constantes.EstadosPagoTPV.PENDIENTE);
            Inscripcion(1, EVENTO_REINA, "15191", EstadoInscripcionEvento.Reservada, HOY.AddDays(3), pago: 700);

            _ = await ServicioAnularConEnlace().Anular(1, VENDEDOR, false);

            Assert.AreEqual(Constantes.EstadosPagoTPV.PENDIENTE, pagosTPV.Single().Estado);
        }

        [TestMethod]
        public async Task AnularConEnlace_LaClientaConElEnlaceCompartido_SeLoDiceParaElla()
        {
            Enlace(700, Constantes.EstadosPagoTPV.PENDIENTE, 240);
            Inscripcion(1, EVENTO_REINA, "15191", EstadoInscripcionEvento.Reservada, HOY.AddDays(3), pago: 700);
            Inscripcion(2, EVENTO_ALCOBENDAS, "15191", EstadoInscripcionEvento.Reservada, HOY.AddDays(3), pago: 700);

            InscripcionEventoDTO dto = await ServicioAnularConEnlace().Anular(1, ClienteTienda("15191"), false);

            Assert.AreEqual(Constantes.EstadosPagoTPV.PENDIENTE, pagosTPV.Single().Estado);
            StringAssert.Contains(dto.Avisos.Single(), "240,00 €");
            Assert.IsFalse(dto.Avisos.Single().Contains("Administración"));
        }

        // ---------------- Sugerencia 1777: cambiar la forma de pago de una inscripción sin pagar ----------------

        private ServicioInscripcionesEventos ServicioCambiarForma(Action antesDeAnular = null, Func<string> estadoAlBloquear = null)
        {
            ServicioInscripcionesEventos servicio = ServicioAnularConEnlace(antesDeAnular);
            servicio.LeerEstadoBloqueando = id => Task.FromResult(estadoAlBloquear?.Invoke() ?? inscripciones.Single(i => i.Id == id).Estado);
            return servicio;
        }

        private EventoInscripcion ReservadaConForma(string forma, int? pago = null, int id = 1, int evento = EVENTO_REINA)
        {
            EventoInscripcion i = Inscripcion(id, evento, "15191", EstadoInscripcionEvento.Reservada, HOY.AddDays(3), pago);
            i.FormaPago = forma;
            i.Modalidad = "Reembolsable";
            return i;
        }

        private static CambiarFormaPagoInscripcionDTO A_(string forma, bool generar = false, bool ensayo = false, string correo = null) =>
            new CambiarFormaPagoInscripcionDTO { FormaPago = forma, GenerarEnlacePago = generar, Ensayo = ensayo, Correo = correo };

        [TestMethod]
        public async Task Sugerencia1777_TarjetaConEnlacePendienteATransferencia_AnulaElEnlaceYDejaLosDosRastros()
        {
            Enlace(700, Constantes.EstadosPagoTPV.PENDIENTE);
            EventoInscripcion i = ReservadaConForma("Tarjeta", 700);

            InscripcionEventoDTO dto = await ServicioCambiarForma().CambiarFormaPago(1, A_("Transferencia"), VENDEDOR);

            Assert.AreEqual("Transferencia", i.FormaPago);
            Assert.AreEqual("Reservada", i.Estado);
            Assert.AreEqual(HOY.AddDays(3), i.FechaLimitePago, "El último día para pagar no cambia");
            Assert.AreEqual(Constantes.EstadosPagoTPV.CANCELADO, pagosTPV.Single().Estado);
            Assert.AreEqual(ResultadoEnlaceAlAnularInscripcion.Anulado, dto.ResultadoEnlacePago);
            Assert.AreEqual("Transferencia", dto.FormaPago);
            Assert.IsNull(dto.UrlPago);
            Assert.AreEqual("La inscripción ha pasado a transferencia y se ha anulado su enlace de pago de 120,00 €: el cliente ya no puede pagarlo.", dto.Avisos.Single());
            Modificacion delEnlace = modificaciones.Single(m => m.Tabla == "PagosTPV");
            StringAssert.Contains(delEnlace.Nuevo, "Cambiada la forma de pago de la inscripción 1 del evento 1");
            Modificacion delCambio = modificaciones.Single(m => m.Tabla == "InscripcionFormaPago");
            Assert.AreEqual("1: Tarjeta", delCambio.Anterior);
            Assert.AreEqual("Transferencia", delCambio.Nuevo);
            Assert.AreEqual("NUEVAVISION\\Jesus", delCambio.Usuario);
        }

        [TestMethod]
        public async Task CambiarFormaPago_Ensayo_NoCambiaNadaYDiceLoQuePasaria()
        {
            Enlace(700, Constantes.EstadosPagoTPV.PENDIENTE);
            EventoInscripcion i = ReservadaConForma("Tarjeta", 700);

            InscripcionEventoDTO dto = await ServicioCambiarForma().CambiarFormaPago(1, A_("Transferencia", ensayo: true), VENDEDOR);

            Assert.AreEqual("Tarjeta", i.FormaPago);
            Assert.AreEqual(Constantes.EstadosPagoTPV.PENDIENTE, pagosTPV.Single().Estado);
            Assert.AreEqual("La inscripción pasará a transferencia y se anulará su enlace de pago de 120,00 €: el cliente ya no podrá pagarlo.", dto.Avisos.Single());
            Assert.IsFalse(modificaciones.Any());
            A.CallTo(() => db.SaveChangesAsync()).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task CambiarFormaPago_EnsayoATarjetaConEnlace_NoGeneraNada()
        {
            _ = ReservadaConForma("Efectivo");

            InscripcionEventoDTO dto = await ServicioCambiarForma().CambiarFormaPago(1, A_("Tarjeta", generar: true, ensayo: true), VENDEDOR);

            StringAssert.Contains(dto.Avisos.Last(), "Se generará un enlace de pago nuevo de 50,00 €");
            A.CallTo(() => pagos.IniciarPago(A<SolicitudPagoTPV>._, A<string>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task CambiarFormaPago_ATarjetaGenerandoEnlace_ElMismoEnlaceQueInscribir()
        {
            EventoInscripcion i = ReservadaConForma("Transferencia");

            InscripcionEventoDTO dto = await ServicioCambiarForma().CambiarFormaPago(1, A_("Tarjeta", generar: true, correo: " luna@example.com "), VENDEDOR);

            Assert.AreEqual("Tarjeta", i.FormaPago);
            Assert.AreEqual(555, i.PagoTPVId);
            StringAssert.StartsWith(dto.UrlPago, "https://api.nuevavision.es/pago/");
            Assert.AreEqual(50m, dto.ImporteEnlacePago);
            Assert.AreEqual(ResultadoEnlaceAlAnularInscripcion.SinEnlace, dto.ResultadoEnlacePago);
            A.CallTo(() => pagos.IniciarPago(A<SolicitudPagoTPV>.That.Matches(s => s.Empresa == "1" && s.Cliente == "15191" && s.Contacto == "0"
                && s.Importe == 50 && s.Documento == "INS1" && s.Descripcion == "Señal Masterclass Cloasma" && s.Correo == "luna@example.com" && s.Vendedor == "JE"),
                A<string>._)).MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public async Task CambiarFormaPago_FallaElEnlaceNuevo_ElCambioQuedaHechoYSeDice()
        {
            EventoInscripcion i = ReservadaConForma("Transferencia");
            A.CallTo(() => pagos.IniciarPago(A<SolicitudPagoTPV>._, A<string>._)).Throws(new Exception("Redsys no contesta"));

            InscripcionEventoDTO dto = await ServicioCambiarForma().CambiarFormaPago(1, A_("Tarjeta", generar: true), VENDEDOR);

            Assert.AreEqual("Tarjeta", i.FormaPago);
            Assert.IsNull(i.PagoTPVId);
            Assert.IsNull(dto.UrlPago);
            StringAssert.Contains(dto.Avisos.Last(), "No se ha podido generar el enlace de pago, pero la forma de pago sí ha cambiado");
        }

        [TestMethod]
        public async Task CambiarFormaPago_LaMisma_SinCambios()
        {
            Enlace(700, Constantes.EstadosPagoTPV.PENDIENTE);
            _ = ReservadaConForma("Tarjeta", 700);

            InscripcionEventoDTO dto = await ServicioCambiarForma().CambiarFormaPago(1, A_("Tarjeta", generar: true), VENDEDOR);

            Assert.AreEqual("Ya tenía esa forma de pago.", dto.Avisos.Single());
            Assert.AreEqual(Constantes.EstadosPagoTPV.PENDIENTE, pagosTPV.Single().Estado);
            A.CallTo(() => pagos.IniciarPago(A<SolicitudPagoTPV>._, A<string>._)).MustNotHaveHappened();
            A.CallTo(() => db.SaveChangesAsync()).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task CambiarFormaPago_TarjetaSinEnlaceQueSePuedaPagar_GeneraElEnlace()
        {
            Enlace(700, Constantes.EstadosPagoTPV.CANCELADO);
            EventoInscripcion i = ReservadaConForma("Tarjeta", 700);

            InscripcionEventoDTO dto = await ServicioCambiarForma().CambiarFormaPago(1, A_("Tarjeta", generar: true), VENDEDOR);

            Assert.AreEqual(555, i.PagoTPVId);
            Assert.IsNotNull(dto.UrlPago);
            Assert.IsFalse(modificaciones.Any(), "La forma de pago no ha cambiado");
        }

        [TestMethod]
        public async Task CambiarFormaPago_EnlacePagadoAlLeerOEntreMedias_409YNadaCambia()
        {
            PagoTPV enlace = Enlace(700, Constantes.EstadosPagoTPV.AUTORIZADO);
            EventoInscripcion i = ReservadaConForma("Tarjeta", 700);

            var alLeer = await Assert.ThrowsExceptionAsync<NestoBusinessException>(() => ServicioCambiarForma().CambiarFormaPago(1, A_("Efectivo"), VENDEDOR));
            enlace.Estado = Constantes.EstadosPagoTPV.PENDIENTE;
            var entreMedias = await Assert.ThrowsExceptionAsync<NestoBusinessException>(() =>
                ServicioCambiarForma(() => enlace.Estado = Constantes.EstadosPagoTPV.AUTORIZADO).CambiarFormaPago(1, A_("Efectivo"), VENDEDOR));

            foreach (NestoBusinessException ex in new[] { alLeer, entreMedias })
            {
                Assert.AreEqual(HttpStatusCode.Conflict, ex.StatusCode);
                Assert.AreEqual("ENLACE_PAGO_PAGADO", ex.Context.ErrorCode);
            }
            Assert.AreEqual("Tarjeta", i.FormaPago);
            Assert.IsFalse(modificaciones.Any());
            A.CallTo(() => db.SaveChangesAsync()).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task CambiarFormaPago_CobradaEnCajasEntreMedias_409YNadaCambia()
        {
            Enlace(700, Constantes.EstadosPagoTPV.PENDIENTE);
            EventoInscripcion i = ReservadaConForma("Tarjeta", 700);

            var ex = await Assert.ThrowsExceptionAsync<NestoBusinessException>(() =>
                ServicioCambiarForma(estadoAlBloquear: () => "Pagada").CambiarFormaPago(1, A_("Efectivo"), VENDEDOR));

            Assert.AreEqual("INSCRIPCION_YA_PAGADA", ex.Context.ErrorCode);
            Assert.AreEqual("Tarjeta", i.FormaPago);
            Assert.AreEqual(Constantes.EstadosPagoTPV.PENDIENTE, pagosTPV.Single().Estado);
        }

        [TestMethod]
        public async Task CambiarFormaPago_EnlaceCompartido_409YNadaCambia()
        {
            Enlace(700, Constantes.EstadosPagoTPV.PENDIENTE, 240);
            EventoInscripcion i = ReservadaConForma("Tarjeta", 700);
            _ = ReservadaConForma("Tarjeta", 700, 2, EVENTO_ALCOBENDAS);

            var ex = await Assert.ThrowsExceptionAsync<NestoBusinessException>(() => ServicioCambiarForma().CambiarFormaPago(1, A_("Transferencia"), VENDEDOR));

            Assert.AreEqual(HttpStatusCode.Conflict, ex.StatusCode);
            Assert.AreEqual("ENLACE_PAGO_COMPARTIDO", ex.Context.ErrorCode);
            Assert.AreEqual("Esta inscripción se paga con un enlace compartido con la inscripción 2: no se puede cambiar su forma de pago por separado.", ex.Message);
            Assert.AreEqual("Tarjeta", i.FormaPago);
            Assert.AreEqual(Constantes.EstadosPagoTPV.PENDIENTE, pagosTPV.Single().Estado);
        }

        [TestMethod]
        public async Task CambiarFormaPago_ClienteDeLaTienda403_NoExiste404_FormaDesconocida400()
        {
            _ = ReservadaConForma("Tarjeta");

            var tienda = await Assert.ThrowsExceptionAsync<NestoBusinessException>(() => ServicioCambiarForma().CambiarFormaPago(1, A_("Efectivo"), ClienteTienda("15191")));
            var noExiste = await Assert.ThrowsExceptionAsync<NestoBusinessException>(() => ServicioCambiarForma().CambiarFormaPago(99, A_("Efectivo"), VENDEDOR));
            var desconocida = await Assert.ThrowsExceptionAsync<NestoBusinessException>(() => ServicioCambiarForma().CambiarFormaPago(1, A_("Bizum"), VENDEDOR));

            Assert.AreEqual(HttpStatusCode.Forbidden, tienda.StatusCode);
            Assert.AreEqual(HttpStatusCode.NotFound, noExiste.StatusCode);
            Assert.AreEqual(HttpStatusCode.BadRequest, desconocida.StatusCode);
        }

        [TestMethod]
        public void ReglaCambiarFormaPago_SoloReservadaDePago()
        {
            foreach (EstadoInscripcionEvento pagada in new[] { EstadoInscripcionEvento.Pagada, EstadoInscripcionEvento.Facturada, EstadoInscripcionEvento.Asistio, EstadoInscripcionEvento.NoAsistio })
            {
                NestoBusinessException ex = ReglaCambiarFormaPagoInscripcion.ErrorPorEstado(pagada, false);
                Assert.AreEqual(HttpStatusCode.Conflict, ex.StatusCode);
                Assert.AreEqual("INSCRIPCION_YA_PAGADA", ex.Context.ErrorCode);
            }
            StringAssert.Contains(ReglaCambiarFormaPagoInscripcion.ErrorPorEstado(EstadoInscripcionEvento.Anulada, false).Message, "anulada");
            StringAssert.Contains(ReglaCambiarFormaPagoInscripcion.ErrorPorEstado(EstadoInscripcionEvento.Caducada, false).Message, "caducada");
            Assert.AreEqual(HttpStatusCode.BadRequest, ReglaCambiarFormaPagoInscripcion.ErrorPorEstado(EstadoInscripcionEvento.Inscrita, false).StatusCode);
            StringAssert.Contains(ReglaCambiarFormaPagoInscripcion.ErrorPorEstado(EstadoInscripcionEvento.Reservada, true).Message, "gratuita");
            Assert.IsNull(ReglaCambiarFormaPagoInscripcion.ErrorPorEstado(EstadoInscripcionEvento.Reservada, false));
        }

        [TestMethod]
        public async Task CambiarFormaPago_ElAvisoDePagoYLaListaYaNoLlevanElEnlaceAnulado()
        {
            // Denegado con el reintento pendiente: el original sigue «Denegado» tras anular la cadena
            Enlace(700, Constantes.EstadosPagoTPV.DENEGADO);
            Enlace(701, Constantes.EstadosPagoTPV.PENDIENTE, original: 700);
            Enlace(710, Constantes.EstadosPagoTPV.PENDIENTE);
            ReservadaConForma("Tarjeta", 700).FechaLimitePago = HOY.AddDays(1);
            ReservadaConForma("Tarjeta", 710, 2).FechaLimitePago = HOY.AddDays(1);
            ServicioInscripcionesEventos servicio = ServicioCambiarForma();

            _ = await servicio.CambiarFormaPago(1, A_("Transferencia"), VENDEDOR);
            List<AvisoPagoInscripcion> avisos = await servicio.PendientesDeAvisoPago();
            List<InscripcionEventoDTO> lista = await servicio.LeerInscripcionesEvento(EVENTO_REINA, VENDEDOR);

            Assert.IsNull(avisos.Single(a => a.Inscripcion.Id == 1).UrlPago);
            Assert.IsNotNull(avisos.Single(a => a.Inscripcion.Id == 2).UrlPago);
            Assert.IsNull(lista.Single(i => i.Id == 1).UrlPago);
            Assert.IsNotNull(lista.Single(i => i.Id == 2).UrlPago);
        }

        [TestMethod]
        public async Task LeerInscripcionesEvento_ImporteYEnlaceCompartido()
        {
            Enlace(700, Constantes.EstadosPagoTPV.PENDIENTE, 120);
            Enlace(710, Constantes.EstadosPagoTPV.PENDIENTE, 240);
            Inscripcion(1, EVENTO_REINA, "15191", EstadoInscripcionEvento.Reservada, HOY.AddDays(3), pago: 700);
            Inscripcion(2, EVENTO_REINA, "20000", EstadoInscripcionEvento.Reservada, HOY.AddDays(3), pago: 710);
            Inscripcion(3, EVENTO_ALCOBENDAS, "20000", EstadoInscripcionEvento.Reservada, HOY.AddDays(3), pago: 710);

            List<InscripcionEventoDTO> lista = await Servicio().LeerInscripcionesEvento(EVENTO_REINA, VENDEDOR);

            Assert.AreEqual(120m, lista.Single(i => i.Id == 1).ImporteEnlacePago);
            Assert.IsNull(lista.Single(i => i.Id == 1).EnlacePagoCompartidoCon);
            Assert.AreEqual(240m, lista.Single(i => i.Id == 2).ImporteEnlacePago);
            CollectionAssert.AreEqual(new List<int> { 3 }, lista.Single(i => i.Id == 2).EnlacePagoCompartidoCon);
        }

        [TestMethod]
        public void ReglaAnularEnlace_CompartidoSoloConLasNoAnuladas()
        {
            List<int> con = ReglaAnularEnlaceInscripcion.CompartidoCon(new[]
            {
                new KeyValuePair<int, string>(5, "Anulada"), new KeyValuePair<int, string>(4, "Caducada"), new KeyValuePair<int, string>(3, "Reservada")
            });

            CollectionAssert.AreEqual(new List<int> { 3, 4 }, con);
        }

        [TestMethod]
        public void Controlador_DeleteSinParametro_NoAnulaElEnlace()
        {
            var servicio = A.Fake<IServicioInscripcionesEventos>();
            var controlador = new EventosController(db, null, servicio);

            _ = controlador.DeleteInscripcion(7).Result;

            A.CallTo(() => servicio.Anular(7, A<IPrincipal>._, false)).MustHaveHappenedOnceExactly();
        }

        // ---------------- Caducidad ----------------

        [TestMethod]
        public async Task Caducar_SoloLasReservadasConLaFechaLimitePasada()
        {
            Inscripcion(1, EVENTO_REINA, "15191", EstadoInscripcionEvento.Reservada, HOY.Date.AddDays(-1));
            Inscripcion(2, EVENTO_REINA, "20000", EstadoInscripcionEvento.Reservada, HOY.Date);
            Inscripcion(3, EVENTO_REINA, "30000", EstadoInscripcionEvento.Pagada, HOY.Date.AddDays(-5));

            List<InscripcionEventoDTO> caducadas = await Servicio().CaducarVencidas();

            Assert.AreEqual(1, caducadas.Single().Id);
            Assert.AreEqual("Caducada", inscripciones.Single(i => i.Id == 1).Estado);
            Assert.AreEqual("NestoAPI", inscripciones.Single(i => i.Id == 1).Usuario);
            Assert.AreEqual("Reservada", inscripciones.Single(i => i.Id == 2).Estado, "El último día todavía se puede pagar");
            Assert.AreEqual("Pagada", inscripciones.Single(i => i.Id == 3).Estado);
        }

        // ---------------- Lista de asistencia ----------------

        [TestMethod]
        public async Task PasarLista_LosMarcadosAsistenYElRestoDePagadasNo()
        {
            Inscripcion(1, EVENTO_ALCOBENDAS, "15191", EstadoInscripcionEvento.Pagada);
            Inscripcion(2, EVENTO_ALCOBENDAS, "20000", EstadoInscripcionEvento.Facturada);
            Inscripcion(3, EVENTO_ALCOBENDAS, "30000", EstadoInscripcionEvento.Reservada, HOY.Date);
            DateTime diaDelEvento = new DateTime(2026, 10, 16, 19, 0, 0);

            List<InscripcionEventoDTO> lista = await Servicio(diaDelEvento).PasarLista(EVENTO_ALCOBENDAS,
                new AsistenciaEventoDTO { Asistentes = new List<int> { 1 } }, PALOMA);

            Assert.AreEqual("Asistio", inscripciones.Single(i => i.Id == 1).Estado);
            Assert.AreEqual("NoAsistio", inscripciones.Single(i => i.Id == 2).Estado);
            Assert.AreEqual("Reservada", inscripciones.Single(i => i.Id == 3).Estado, "Sin pagar no entra en la lista");
            Assert.AreEqual(diaDelEvento, eventos.Single(e => e.Id == EVENTO_ALCOBENDAS).FechaListaAsistencia);
            Assert.AreEqual(3, lista.Count);
        }

        [TestMethod]
        public async Task PasarLista_SePuedeCorregir()
        {
            Inscripcion(1, EVENTO_ALCOBENDAS, "15191", EstadoInscripcionEvento.NoAsistio);
            Inscripcion(2, EVENTO_ALCOBENDAS, "20000", EstadoInscripcionEvento.Asistio);

            await Servicio(new DateTime(2026, 10, 17)).PasarLista(EVENTO_ALCOBENDAS,
                new AsistenciaEventoDTO { Asistentes = new List<int> { 1, 2 } }, DIRECCION);

            Assert.IsTrue(inscripciones.All(i => i.Estado == "Asistio"));
        }

        [TestMethod]
        public async Task PasarLista_MarcarUnaSinPagar_400SinTocarNada()
        {
            Inscripcion(1, EVENTO_ALCOBENDAS, "15191", EstadoInscripcionEvento.Pagada);
            Inscripcion(3, EVENTO_ALCOBENDAS, "30000", EstadoInscripcionEvento.Reservada, HOY.Date);

            await Assert.ThrowsExceptionAsync<NestoBusinessException>(() => Servicio(new DateTime(2026, 10, 16)).PasarLista(EVENTO_ALCOBENDAS,
                new AsistenciaEventoDTO { Asistentes = new List<int> { 1, 3 } }, PALOMA));

            Assert.AreEqual("Pagada", inscripciones.Single(i => i.Id == 1).Estado);
            Assert.IsNull(eventos.Single(e => e.Id == EVENTO_ALCOBENDAS).FechaListaAsistencia);
        }

        [TestMethod]
        public async Task PasarLista_AntesDelEvento_400()
        {
            Inscripcion(1, EVENTO_ALCOBENDAS, "15191", EstadoInscripcionEvento.Pagada);

            await Assert.ThrowsExceptionAsync<NestoBusinessException>(() => Servicio().PasarLista(EVENTO_ALCOBENDAS,
                new AsistenciaEventoDTO { Asistentes = new List<int> { 1 } }, PALOMA));
        }

        [TestMethod]
        public async Task PasarLista_OtraTienda_403()
        {
            Inscripcion(1, EVENTO_ALCOBENDAS, "15191", EstadoInscripcionEvento.Pagada);

            var ex = await Assert.ThrowsExceptionAsync<NestoBusinessException>(() => Servicio(new DateTime(2026, 10, 16)).PasarLista(EVENTO_ALCOBENDAS,
                new AsistenciaEventoDTO { Asistentes = new List<int> { 1 } }, REINA));

            Assert.AreEqual(HttpStatusCode.Forbidden, ex.StatusCode);
            Assert.AreEqual("Pagada", inscripciones.Single().Estado);
        }

        // ---------------- NestoAPI#908: evento online y lista sin nadie marcado ----------------

        [TestMethod]
        public async Task PasarLista_EventoOnline_400SinTocarNada()
        {
            // Masterclass Rosácea (24/11/26, online): nadie «viene»; el job da por asistidas a las pagadas
            eventos.Single(e => e.Id == EVENTO_ALCOBENDAS).Formato = FormatosEvento.ONLINE;
            Inscripcion(1, EVENTO_ALCOBENDAS, "15191", EstadoInscripcionEvento.Facturada);

            var ex = await Assert.ThrowsExceptionAsync<NestoBusinessException>(() => Servicio(new DateTime(2026, 10, 16, 19, 0, 0)).PasarLista(EVENTO_ALCOBENDAS,
                new AsistenciaEventoDTO(), PALOMA));

            Assert.AreEqual(ReglasListaAsistencia.ERROR_EVENTO_ONLINE, ex.Context.ErrorCode);
            StringAssert.Contains(ex.Message, "es online: no se pasa lista");
            Assert.AreEqual("Facturada", inscripciones.Single().Estado);
            Assert.IsNull(eventos.Single(e => e.Id == EVENTO_ALCOBENDAS).FechaListaAsistencia);
        }

        [TestMethod]
        public async Task PasarLista_SinNadieMarcado_409HastaQueSeConfirma()
        {
            Inscripcion(1, EVENTO_ALCOBENDAS, "15191", EstadoInscripcionEvento.Pagada);
            Inscripcion(2, EVENTO_ALCOBENDAS, "20000", EstadoInscripcionEvento.Facturada);

            var ex = await Assert.ThrowsExceptionAsync<NestoBusinessException>(() => Servicio(new DateTime(2026, 10, 16, 19, 0, 0)).PasarLista(EVENTO_ALCOBENDAS,
                new AsistenciaEventoDTO(), PALOMA));

            Assert.AreEqual(HttpStatusCode.Conflict, ex.StatusCode);
            Assert.AreEqual(ReglasListaAsistencia.ERROR_SIN_ASISTENTES, ex.Context.ErrorCode);
            Assert.AreEqual("No ha marcado a nadie: las 2 inscritas pagadas pasarán a «No asistió» y perderán el cupón. Si es así, vuelva a guardar " +
                "la lista confirmándolo.", ex.Message);
            Assert.IsTrue(inscripciones.All(i => i.Estado != "NoAsistio"), "Nada cambia sin confirmar");

            await Servicio(new DateTime(2026, 10, 16, 19, 5, 0)).PasarLista(EVENTO_ALCOBENDAS, new AsistenciaEventoDTO { Confirmar = true }, PALOMA);

            Assert.IsTrue(inscripciones.All(i => i.Estado == "NoAsistio"), "Con el «confirmo», como antes");
        }

        [TestMethod]
        public void ReglasListaAsistencia_Textos()
        {
            Assert.IsNull(ReglasListaAsistencia.MotivoConfirmar(5, 1, false), "Con alguno marcado no se pregunta");
            Assert.IsNull(ReglasListaAsistencia.MotivoConfirmar(0, 0, false), "Sin pagadas no hay cupones que perder");
            Assert.IsNull(ReglasListaAsistencia.MotivoConfirmar(3, 0, true));
            StringAssert.StartsWith(ReglasListaAsistencia.MotivoConfirmar(1, 0, false), "No ha marcado a nadie: la inscrita pagada pasará a «No asistió» y perderá el cupón.");
            Assert.IsTrue(ReglasListaAsistencia.SePasaLista(new Evento { Formato = FormatosEvento.MIXTO }), "Mixto: sí (vienen las presenciales)");
            Assert.IsFalse(ReglasListaAsistencia.SePasaLista(new Evento { Formato = "online " }));

            var online = new EventoDTO { Formato = FormatosEvento.ONLINE };
            Assert.IsFalse(online.SePasaLista);
            Assert.AreEqual("Evento online: todas las inscritas pagadas se dan por asistidas.", online.TextoListaAsistencia);
            Assert.IsTrue(new EventoDTO { Formato = FormatosEvento.PRESENCIAL }.SePasaLista);
            Assert.IsNull(new EventoDTO().TextoListaAsistencia);
        }

        [TestMethod]
        public async Task SinLista_EventoOnline_AlDiaSiguienteTodasLasPagadasAsisten_YElCorreoNoPideLista()
        {
            eventos.Single(e => e.Id == EVENTO_ALCOBENDAS).Formato = FormatosEvento.ONLINE;
            Inscripcion(1, EVENTO_ALCOBENDAS, "15191", EstadoInscripcionEvento.Facturada);
            Inscripcion(2, EVENTO_ALCOBENDAS, "20000", EstadoInscripcionEvento.Pagada);

            var resultado = await Servicio(new DateTime(2026, 10, 17, 7, 55, 0)).DarPorAsistidosSinLista();

            Assert.IsTrue(inscripciones.All(i => i.Estado == "Asistio"));
            using (MailMessage correo = InscripcionesEventosJobsService.ConstruirCorreoSinLista(resultado.Single().Key, resultado.Single().Value, new List<string> { "paloma@nuevavision.es" }))
            {
                StringAssert.StartsWith(correo.Subject, "Evento online «");
                StringAssert.Contains(correo.Body, "Evento online: no se pasa lista.");
                Assert.IsFalse(correo.Body.Contains("pasen lista"), correo.Body);
            }
        }

        [TestMethod]
        public async Task SinLista_AlDiaSiguienteTodasLasPagadasAsisten()
        {
            Inscripcion(1, EVENTO_ALCOBENDAS, "15191", EstadoInscripcionEvento.Pagada);
            Inscripcion(2, EVENTO_ALCOBENDAS, "20000", EstadoInscripcionEvento.Facturada);
            Inscripcion(3, EVENTO_ALCOBENDAS, "30000", EstadoInscripcionEvento.Caducada, new DateTime(2026, 10, 15));
            DateTime manana = new DateTime(2026, 10, 17, 7, 55, 0);

            var resultado = await Servicio(manana).DarPorAsistidosSinLista();

            Assert.AreEqual(EVENTO_ALCOBENDAS, resultado.Single().Key.Id);
            Assert.AreEqual(2, resultado.Single().Value.Count);
            Assert.AreEqual("Asistio", inscripciones.Single(i => i.Id == 1).Estado);
            Assert.AreEqual("Asistio", inscripciones.Single(i => i.Id == 2).Estado);
            Assert.AreEqual("Caducada", inscripciones.Single(i => i.Id == 3).Estado);
            Assert.AreEqual(manana, eventos.Single(e => e.Id == EVENTO_ALCOBENDAS).FechaListaAsistencia);
        }

        [TestMethod]
        public async Task SinLista_ElMismoDiaDelEventoTodaviaNo()
        {
            Inscripcion(1, EVENTO_ALCOBENDAS, "15191", EstadoInscripcionEvento.Pagada);

            var resultado = await Servicio(new DateTime(2026, 10, 16, 23, 0, 0)).DarPorAsistidosSinLista();

            Assert.AreEqual(0, resultado.Count);
            Assert.AreEqual("Pagada", inscripciones.Single().Estado);
        }

        [TestMethod]
        public async Task SinLista_SiYaSePasoListaNoSeToca()
        {
            eventos.Single(e => e.Id == EVENTO_ALCOBENDAS).FechaListaAsistencia = new DateTime(2026, 10, 16, 20, 0, 0);
            Inscripcion(1, EVENTO_ALCOBENDAS, "15191", EstadoInscripcionEvento.NoAsistio);

            var resultado = await Servicio(new DateTime(2026, 10, 17)).DarPorAsistidosSinLista();

            Assert.AreEqual(0, resultado.Count);
            Assert.AreEqual("NoAsistio", inscripciones.Single().Estado);
        }

        // ---------------- Job ----------------

        [TestMethod]
        public async Task Job_AvisaAQuienCreoLaCaducadaYMandaElCorreoSinListaALaTienda()
        {
            IServicioCorreoElectronico correo = A.Fake<IServicioCorreoElectronico>();
            MailMessage enviado = null;
            A.CallTo(() => correo.EnviarCorreoSMTP(A<MailMessage>._)).ReturnsLazily((MailMessage m) => { enviado = m; return true; });
            var avisos = new List<(string usuario, NotificacionPushDTO notificacion)>();
            var evento = new EventoDTO { Id = 2, Empresa = "1", Titulo = "Curso Peeling", Fecha = new DateTime(2026, 10, 16), Almacen = "ALC" };

            var (caducadas, sinLista) = await InscripcionesEventosJobsService.Procesar(new DependenciasInscripcionesEventos
            {
                CaducarVencidas = () => Task.FromResult(new List<InscripcionEventoDTO>
                {
                    new InscripcionEventoDTO { Id = 5, EventoId = 1, Evento = "Masterclass Cloasma", Cliente = "15191", Contacto = "0", Nombre = "LUNA", UsuarioCreacion = "NUEVAVISION\\Jesus" }
                }),
                DarPorAsistidosSinLista = () => Task.FromResult(new List<KeyValuePair<EventoDTO, List<InscripcionEventoDTO>>>
                {
                    new KeyValuePair<EventoDTO, List<InscripcionEventoDTO>>(evento, new List<InscripcionEventoDTO>
                    {
                        new InscripcionEventoDTO { Id = 1, Cliente = "15191", Contacto = "0", Nombre = "LUNA", ImportePagado = 80, FormaPago = "Tarjeta" }
                    })
                }),
                CorreosTienda = (empresa, almacen) => Task.FromResult(almacen == "ALC" ? new List<string> { "paloma@nuevavision.es" } : new List<string>()),
                Avisar = (usuario, notificacion) => { avisos.Add((usuario, notificacion)); return Task.CompletedTask; },
                Correo = correo
            });

            Assert.AreEqual(1, caducadas);
            Assert.AreEqual(1, sinLista);
            Assert.AreEqual("NUEVAVISION\\Jesus", avisos.Single().usuario);
            StringAssert.Contains(avisos.Single().notificacion.Cuerpo, "ha caducado sin pagar");
            Assert.AreEqual("paloma@nuevavision.es", enviado.To.Single().Address);
            StringAssert.Contains(enviado.Subject, "Nadie ha pasado lista");
            StringAssert.Contains(enviado.Body, "LUNA");
        }

        [TestMethod]
        public async Task Job_SinNadieDeLaTiendaConCorreo_AlBuzonDeLaTienda()
        {
            IServicioCorreoElectronico correo = A.Fake<IServicioCorreoElectronico>();
            MailMessage enviado = null;
            A.CallTo(() => correo.EnviarCorreoSMTP(A<MailMessage>._)).ReturnsLazily((MailMessage m) => { enviado = m; return true; });

            await InscripcionesEventosJobsService.Procesar(new DependenciasInscripcionesEventos
            {
                CaducarVencidas = () => Task.FromResult(new List<InscripcionEventoDTO>()),
                DarPorAsistidosSinLista = () => Task.FromResult(new List<KeyValuePair<EventoDTO, List<InscripcionEventoDTO>>>
                {
                    new KeyValuePair<EventoDTO, List<InscripcionEventoDTO>>(
                        new EventoDTO { Id = 1, Empresa = "1", Titulo = "Masterclass", Fecha = new DateTime(2026, 10, 13), Almacen = "REI" },
                        new List<InscripcionEventoDTO> { new InscripcionEventoDTO { Id = 1, Cliente = "15191" } })
                }),
                CorreosTienda = (empresa, almacen) => Task.FromResult(new List<string>()),
                Avisar = (usuario, notificacion) => Task.CompletedTask,
                Correo = correo
            });

            Assert.AreEqual(Constantes.Correos.TIENDA_REINA, enviado.To.Single().Address);
        }

        [TestMethod]
        public async Task Job_SinNadaQueHacer_NoMandaNada()
        {
            IServicioCorreoElectronico correo = A.Fake<IServicioCorreoElectronico>();

            var (caducadas, sinLista) = await InscripcionesEventosJobsService.Procesar(new DependenciasInscripcionesEventos
            {
                CaducarVencidas = () => Task.FromResult(new List<InscripcionEventoDTO>()),
                DarPorAsistidosSinLista = () => Task.FromResult(new List<KeyValuePair<EventoDTO, List<InscripcionEventoDTO>>>()),
                CorreosTienda = (empresa, almacen) => Task.FromResult(new List<string>()),
                Avisar = (usuario, notificacion) => Task.CompletedTask,
                Correo = correo
            });

            Assert.AreEqual(0, caducadas + sinLista);
            A.CallTo(() => correo.EnviarCorreoSMTP(A<MailMessage>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task CorreosTienda_SoloLosDelGrupoTiendasConEseAlmacen()
        {
            A.CallTo(() => db.ParametrosUsuario).Returns(Crear(new List<ParametroUsuario>
            {
                new ParametroUsuario { Empresa = "1", Usuario = "Paloma", Clave = "AlmacénPedidoVta", Valor = "ALC" },
                new ParametroUsuario { Empresa = "1", Usuario = "Paloma", Clave = "CorreoDefecto", Valor = "paloma@nuevavision.es" },
                new ParametroUsuario { Empresa = "1", Usuario = "Eva", Clave = "AlmacénPedidoVta", Valor = "ALC" },
                new ParametroUsuario { Empresa = "1", Usuario = "Eva", Clave = "CorreoDefecto", Valor = "eva@nuevavision.es" },
                new ParametroUsuario { Empresa = "1", Usuario = "Reina", Clave = "AlmacénPedidoVta", Valor = "REI" },
                new ParametroUsuario { Empresa = "1", Usuario = "Reina", Clave = "CorreoDefecto", Valor = "reina@nuevavision.es" }
            }));

            List<string> correos = await InscripcionesEventosJobsService.CorreosDe(db, "1", "ALC", new List<string> { "Paloma", "Reina" });

            CollectionAssert.AreEqual(new[] { "paloma@nuevavision.es" }, correos);
        }

        // ---------------- Lectura y permisos ----------------

        [TestMethod]
        public async Task LeerInscripcionesEvento_ConNombreYUrlDePagoMientrasSePuedePagar()
        {
            var token = Guid.NewGuid();
            pagosTPV.Add(new PagoTPV { Id = 555, TokenAcceso = token });
            Inscripcion(1, EVENTO_REINA, "15191", EstadoInscripcionEvento.Reservada, HOY.AddDays(3), pago: 555);
            Inscripcion(2, EVENTO_REINA, "20000", EstadoInscripcionEvento.Pagada);

            List<InscripcionEventoDTO> lista = await Servicio().LeerInscripcionesEvento(EVENTO_REINA, VENDEDOR);

            Assert.AreEqual(2, lista.Count);
            InscripcionEventoDTO reservada = lista.Single(i => i.Id == 1);
            Assert.AreEqual("CENTRO DE ESTÉTICA LUNA", reservada.Nombre);
            Assert.AreEqual("https://api.nuevavision.es/pago/" + token, reservada.UrlPago);
            Assert.AreEqual("REI", reservada.Almacen);
            Assert.IsNull(lista.Single(i => i.Id == 2).UrlPago);
        }

        [TestMethod]
        public async Task LeerInscripcionesEvento_UrlPago_SoloSiElPagoTPVSigueSinCobrarNiAnular()
        {
            Guid pendiente = Guid.NewGuid(), autorizado = Guid.NewGuid(), cancelado = Guid.NewGuid(), denegado = Guid.NewGuid();
            pagosTPV.Add(new PagoTPV { Id = 601, TokenAcceso = pendiente, Estado = Constantes.EstadosPagoTPV.PENDIENTE });
            pagosTPV.Add(new PagoTPV { Id = 602, TokenAcceso = autorizado, Estado = Constantes.EstadosPagoTPV.AUTORIZADO });
            pagosTPV.Add(new PagoTPV { Id = 603, TokenAcceso = cancelado, Estado = Constantes.EstadosPagoTPV.CANCELADO });
            pagosTPV.Add(new PagoTPV { Id = 604, TokenAcceso = denegado, Estado = Constantes.EstadosPagoTPV.DENEGADO });
            Inscripcion(1, EVENTO_REINA, "15191", EstadoInscripcionEvento.Reservada, HOY.AddDays(3), pago: 601);
            Inscripcion(2, EVENTO_REINA, "20000", EstadoInscripcionEvento.Reservada, HOY.AddDays(3), pago: 602);
            Inscripcion(3, EVENTO_REINA, "20001", EstadoInscripcionEvento.Reservada, HOY.AddDays(3), pago: 603);
            Inscripcion(4, EVENTO_REINA, "20002", EstadoInscripcionEvento.Reservada, HOY.AddDays(3), pago: 604);
            Inscripcion(5, EVENTO_REINA, "20003", EstadoInscripcionEvento.Anulada, HOY.AddDays(3), pago: 601);

            List<InscripcionEventoDTO> lista = await Servicio().LeerInscripcionesEvento(EVENTO_REINA, VENDEDOR);

            Assert.AreEqual(ServicioPagos.UrlPaginaPago(pendiente), lista.Single(i => i.Id == 1).UrlPago);
            Assert.IsNull(lista.Single(i => i.Id == 2).UrlPago, "Ya cobrado");
            Assert.IsNull(lista.Single(i => i.Id == 3).UrlPago, "Enlace anulado");
            Assert.AreEqual(ServicioPagos.UrlPaginaPago(denegado), lista.Single(i => i.Id == 4).UrlPago, "Denegado: la página lleva al reintento");
            Assert.IsNull(lista.Single(i => i.Id == 5).UrlPago, "Inscripción anulada");
        }

        [TestMethod]
        public async Task LeerInscripcionesCliente_ConUrlPagoDeLaReservadaPendiente()
        {
            var token = Guid.NewGuid();
            pagosTPV.Add(new PagoTPV { Id = 610, TokenAcceso = token, Estado = Constantes.EstadosPagoTPV.PENDIENTE });
            Inscripcion(1, EVENTO_REINA, "15191", EstadoInscripcionEvento.Reservada, HOY.AddDays(3), pago: 610);
            Inscripcion(2, EVENTO_ALCOBENDAS, "15191", EstadoInscripcionEvento.Pagada, pago: 610);

            List<InscripcionEventoDTO> suyas = await Servicio().LeerInscripcionesCliente("1", "15191", null, VENDEDOR);

            Assert.AreEqual("https://api.nuevavision.es/pago/" + token, suyas.Single(i => i.Id == 1).UrlPago);
            Assert.IsNull(suyas.Single(i => i.Id == 2).UrlPago, "Pagada: sin enlace");
        }

        [TestMethod]
        public void EnlaceSePuedePagar_SegunElEstadoDelPagoTPV()
        {
            Assert.IsTrue(ServicioInscripcionesEventos.EnlaceSePuedePagar(Constantes.EstadosPagoTPV.PENDIENTE));
            Assert.IsTrue(ServicioInscripcionesEventos.EnlaceSePuedePagar(null));
            Assert.IsTrue(ServicioInscripcionesEventos.EnlaceSePuedePagar(Constantes.EstadosPagoTPV.DENEGADO));
            Assert.IsFalse(ServicioInscripcionesEventos.EnlaceSePuedePagar("Autorizado "));
            Assert.IsFalse(ServicioInscripcionesEventos.EnlaceSePuedePagar(Constantes.EstadosPagoTPV.CANCELADO));
            Assert.IsFalse(ServicioInscripcionesEventos.EnlaceSePuedePagar(Constantes.EstadosPagoTPV.DEVUELTO));
        }

        [TestMethod]
        public async Task LeerInscripcionesEvento_Acotado_TraeVendedoresYSiEsDeMisClientes()
        {
            // Nesto#619: un comercial ve TODOS los inscritos (la lista es para todos); EsDeMisClientes marca los suyos.
            Inscripcion(1, EVENTO_REINA, "15191", EstadoInscripcionEvento.Pagada);
            Inscripcion(2, EVENTO_REINA, "20000", EstadoInscripcionEvento.Pagada);
            ILectorVendedoresInscripcion lector = LectorDeJesus();
            A.CallTo(() => lector.VendedoresDeLosClientes("1", A<IEnumerable<KeyValuePair<string, string>>>._))
                .Returns(Task.FromResult(new Dictionary<string, List<string>>
                {
                    ["15191/0"] = new List<string> { "JE" },
                    ["20000/0"] = new List<string> { "NV" }
                }));

            List<InscripcionEventoDTO> lista = await ServicioAcotado(lector).LeerInscripcionesEvento(EVENTO_REINA, VENDEDOR);

            Assert.AreEqual(2, lista.Count);
            Assert.AreEqual(true, lista.Single(i => i.Id == 1).EsDeMisClientes);
            Assert.AreEqual(false, lista.Single(i => i.Id == 2).EsDeMisClientes);
            CollectionAssert.AreEqual(new[] { "NV" }, lista.Single(i => i.Id == 2).Vendedores);
        }

        [TestMethod]
        public async Task LeerInscripcionesEvento_Acotado_SiFallanLosVendedores_LaListaSaleIgualSinEllos()
        {
            Inscripcion(1, EVENTO_REINA, "15191", EstadoInscripcionEvento.Pagada);
            ILectorVendedoresInscripcion lector = LectorDeJesus();
            A.CallTo(() => lector.VendedoresDeLosClientes(A<string>._, A<IEnumerable<KeyValuePair<string, string>>>._))
                .ThrowsAsync(new InvalidOperationException("caída"));

            List<InscripcionEventoDTO> lista = await ServicioAcotado(lector).LeerInscripcionesEvento(EVENTO_REINA, VENDEDOR);

            Assert.AreEqual(1, lista.Count);
            Assert.IsNull(lista[0].EsDeMisClientes);
            Assert.IsNull(lista[0].Vendedores);
        }

        [TestMethod]
        public async Task LeerInscripcionesEvento_ClienteDeLaTienda_403()
        {
            var ex = await Assert.ThrowsExceptionAsync<NestoBusinessException>(() => Servicio().LeerInscripcionesEvento(EVENTO_REINA, ClienteTienda("15191")));
            Assert.AreEqual(HttpStatusCode.Forbidden, ex.StatusCode);
        }

        [TestMethod]
        public async Task LeerInscripcionesCliente_LasSuyasYSoloLasSuyas()
        {
            Inscripcion(1, EVENTO_REINA, "15191", EstadoInscripcionEvento.Pagada);
            Inscripcion(2, EVENTO_ALCOBENDAS, "15191", EstadoInscripcionEvento.Caducada, HOY.AddDays(-1));
            Inscripcion(3, EVENTO_REINA, "20000", EstadoInscripcionEvento.Pagada);

            List<InscripcionEventoDTO> suyas = await Servicio().LeerInscripcionesCliente("1", "15191", null, ClienteTienda("15191"));

            CollectionAssert.AreEquivalent(new[] { 1, 2 }, suyas.Select(i => i.Id).ToArray());
            var ex = await Assert.ThrowsExceptionAsync<NestoBusinessException>(() =>
                Servicio().LeerInscripcionesCliente("1", "20000", null, ClienteTienda("15191")));
            Assert.AreEqual(HttpStatusCode.Forbidden, ex.StatusCode);
        }

        [TestMethod]
        public async Task Controlador_PostInscripcion_DevuelveLaInscripcion()
        {
            var controlador = new EventosController(db, new ServicioEventos(db, () => HOY, AlmacenDe), Servicio())
            {
                Request = new HttpRequestMessage(),
                User = VENDEDOR
            };

            var resultado = await controlador.PostInscripcion(EVENTO_REINA, new InscribirEventoDTO { Cliente = "15191", Origen = "NestoApp" })
                as OkNegotiatedContentResult<InscripcionEventoDTO>;

            Assert.IsNotNull(resultado);
            Assert.AreEqual(EstadoInscripcionEvento.Reservada, resultado.Content.Estado);
        }

        // ---------------- Sugerencia 776: avisos de la ficha al inscribir ----------------

        private void TelefonoDeLaFicha(string telefono) => clientes.First(c => c.Nº_Cliente == "15191" && c.ClientePrincipal).Teléfono = telefono;

        private void Persona(string contacto, string telefono = null, string correo = null) => personas.Add(new PersonaContactoCliente
        {
            Empresa = "1",
            NºCliente = "15191",
            Contacto = contacto,
            Número = (personas.Count + 1).ToString(),
            Teléfono = telefono,
            CorreoElectrónico = correo
        });

        private Task<InscripcionEventoDTO> InscribirDesdeNesto() => Servicio().Inscribir(EVENTO_REINA,
            new InscribirEventoDTO { Cliente = "15191", Origen = "Nesto", GenerarEnlacePago = false }, REINA);

        [TestMethod]
        public async Task Inscribir_FichaSinTelefono_AvisaDelTelefonoYSeInscribe()
        {
            TelefonoDeLaFicha("   ");
            Persona("0  ", correo: "luna@example.com ");

            InscripcionEventoDTO dto = await InscribirDesdeNesto();

            Assert.AreEqual(1, inscripciones.Count, "El aviso no bloquea la inscripción");
            CollectionAssert.AreEqual(new List<string> { AvisosFichaInscripcion.FALTA_TELEFONO }, dto.Avisos);
            Assert.AreEqual("A la ficha de la clienta le falta el teléfono: añádalo para poder avisarla del evento.", dto.Avisos[0]);
        }

        [TestMethod]
        public async Task Inscribir_FichaSinCorreo_AvisaDelCorreo()
        {
            TelefonoDeLaFicha("91 123 45 67");
            Persona("0  ", correo: "no es un correo");

            InscripcionEventoDTO dto = await InscribirDesdeNesto();

            CollectionAssert.AreEqual(new List<string> { AvisosFichaInscripcion.FALTA_CORREO }, dto.Avisos);
        }

        [TestMethod]
        public async Task Inscribir_FichaSinTelefonoNiCorreo_UnSoloAvisoConLosDos()
        {
            TelefonoDeLaFicha("123");

            InscripcionEventoDTO dto = await InscribirDesdeNesto();

            Assert.AreEqual(1, inscripciones.Count);
            CollectionAssert.AreEqual(new List<string> { AvisosFichaInscripcion.FALTAN_AMBOS }, dto.Avisos);
        }

        [TestMethod]
        public async Task Inscribir_FichaConTelefonoYCorreo_SinAvisos()
        {
            TelefonoDeLaFicha("912345678/666 11 22 33");
            Persona("0  ", correo: "luna@example.com");

            InscripcionEventoDTO dto = await InscribirDesdeNesto();

            Assert.IsNotNull(dto.Avisos);
            Assert.AreEqual(0, dto.Avisos.Count);
        }

        [TestMethod]
        public async Task Inscribir_TelefonoEnLaPersonaDeContactoYCorreoEnOtraDireccion_SinAvisos()
        {
            Persona("0  ", telefono: "666112233");
            Persona("1  ", correo: "alcala@example.com");

            InscripcionEventoDTO dto = await InscribirDesdeNesto();

            Assert.AreEqual(0, dto.Avisos.Count);
        }

        [TestMethod]
        public async Task Inscribir_TelefonoDeOtraDireccion_NoCuenta()
        {
            Persona("1  ", telefono: "666112233", correo: "luna@example.com");

            InscripcionEventoDTO dto = await InscribirDesdeNesto();

            CollectionAssert.AreEqual(new List<string> { AvisosFichaInscripcion.FALTA_TELEFONO }, dto.Avisos);
        }

        [TestMethod]
        public async Task Inscribir_LaClientaDesdeLaTiendaOnline_SinAvisos()
        {
            InscripcionEventoDTO dto = await Servicio().Inscribir(EVENTO_REINA,
                new InscribirEventoDTO { Cliente = "15191", FormaPago = "Efectivo", GenerarEnlacePago = false }, ClienteTienda("15191"));

            Assert.IsNull(dto.Avisos, "En TNV no se enseña nada");
        }

        [TestMethod]
        public async Task Inscribir_SiFallaLaLecturaDeLasPersonas_SeInscribeSinAvisos()
        {
            A.CallTo(() => db.PersonasContactoClientes).Throws(new InvalidOperationException("caída"));

            InscripcionEventoDTO dto = await InscribirDesdeNesto();

            Assert.AreEqual(1, inscripciones.Count);
            Assert.AreEqual(0, dto.Avisos.Count);
        }

        [TestMethod]
        public void AvisosFicha_TelefonosValidos()
        {
            Assert.IsTrue(AvisosFichaInscripcion.TieneTelefono("912345678"));
            Assert.IsTrue(AvisosFichaInscripcion.TieneTelefono("(91) 234-56-78"));
            Assert.IsTrue(AvisosFichaInscripcion.TieneTelefono("123/666 11 22 33"));
            Assert.IsTrue(AvisosFichaInscripcion.TieneTelefono("+32 474 46 77 17"));
            Assert.IsTrue(AvisosFichaInscripcion.TieneTelefono("0033612345678"));
            Assert.IsFalse(AvisosFichaInscripcion.TieneTelefono(null));
            Assert.IsFalse(AvisosFichaInscripcion.TieneTelefono("   "));
            Assert.IsFalse(AvisosFichaInscripcion.TieneTelefono("12345"));
            Assert.IsFalse(AvisosFichaInscripcion.TieneTelefono("+34 12"));
        }

        [TestMethod]
        public void AvisosFicha_CorreosValidos()
        {
            Assert.IsTrue(AvisosFichaInscripcion.TieneCorreo("luna@example.com"));
            Assert.IsTrue(AvisosFichaInscripcion.TieneCorreo("mal; luna@example.com"));
            Assert.IsFalse(AvisosFichaInscripcion.TieneCorreo(null));
            Assert.IsFalse(AvisosFichaInscripcion.TieneCorreo("  "));
            Assert.IsFalse(AvisosFichaInscripcion.TieneCorreo("luna"));
        }

        private static DbSet<T> Crear<T>(List<T> datos) where T : class
        {
            DbSet<T> fake = A.Fake<DbSet<T>>(o => o.Implements<IQueryable<T>>().Implements<IDbAsyncEnumerable<T>>());
            A.CallTo(() => ((IDbAsyncEnumerable<T>)fake).GetAsyncEnumerator())
                .ReturnsLazily(() => new TestDbAsyncEnumerator<T>(datos.ToList().GetEnumerator()));
            A.CallTo(() => ((IQueryable<T>)fake).Provider)
                .ReturnsLazily(() => new TestDbAsyncQueryProvider<T>(datos.AsQueryable().Provider));
            A.CallTo(() => ((IQueryable<T>)fake).Expression).ReturnsLazily(() => datos.AsQueryable().Expression);
            A.CallTo(() => ((IQueryable<T>)fake).ElementType).Returns(typeof(T));
            A.CallTo(() => ((IQueryable<T>)fake).GetEnumerator()).ReturnsLazily(() => datos.ToList().GetEnumerator());
            return fake;
        }
    }
}
