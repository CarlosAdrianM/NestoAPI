using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Controllers;
using NestoAPI.Infraestructure;
using NestoAPI.Infraestructure.Clientes;
using NestoAPI.Infraestructure.Sincronizacion;
using NestoAPI.Infraestructure.Vendedores;
using NestoAPI.Models;
using NestoAPI.Models.Clientes;
using NestoAPI.Models.Sincronizacion;
using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Threading.Tasks;
using System.Web.Http;
using System.Web.Http.Results;

namespace NestoAPI.Tests.Infrastructure.Clientes
{
    /// <summary>
    /// Sugerencia 752 y caso del 39617 (11/12/26; Carlos 14/12/26): «Quitar de mi listado» con más contactos de la misma ficha. Se pregunta
    /// (GET …/DejarDeVisitar/OtrosContactos) y, si el usuario dice que sí, el PUT los quita con el mismo tratamiento, todo o nada.
    /// </summary>
    [TestClass]
    public class DejarDeVisitarOtrosContactosTests
    {
        private const string EMPRESA = "1";
        private const string CLIENTE = "39617";
        private const string DANIEL = "DLO";
        private const string TELEFONICO = "TEL";

        private static FichaContactoDejarDeVisitar Ficha(string contacto, string vendedor, string peluqueria = null, short? estado = 0)
        {
            return new FichaContactoDejarDeVisitar
            {
                Contacto = contacto,
                Nombre = "Centro " + contacto.Trim(),
                Direccion = "Calle " + contacto.Trim(),
                Poblacion = "Madrid",
                Estado = estado,
                Vendedor = vendedor,
                VendedorPeluqueria = peluqueria
            };
        }

        private static ClienteCrear Peticion(string contacto = "1", bool estetica = true, bool peluqueria = false, params string[] otros)
        {
            return new ClienteCrear
            {
                Empresa = EMPRESA,
                Cliente = CLIENTE,
                Contacto = contacto,
                Usuario = "dlopez",
                VendedorEstetica = estetica ? Constantes.Vendedores.VENDEDOR_GENERAL : null,
                VendedorPeluqueria = peluqueria ? Constantes.Vendedores.VENDEDOR_GENERAL : null,
                OtrosContactos = otros?.ToList()
            };
        }

        // ---------- Regla: qué otros contactos lleva el vendedor ----------

        [TestMethod]
        public void OtrosDelVendedor_LosQueLlevaEnLaFichaOEnPeluqueria_SinElDelRapportNiLosDeOtros()
        {
            var fichas = new List<FichaContactoDejarDeVisitar>
            {
                Ficha("0  ", DANIEL + "  "),
                Ficha("1  ", DANIEL),
                Ficha("2  ", "OTRO", peluqueria: DANIEL),
                Ficha("3  ", "OTRO", peluqueria: "OTRO"),
            };

            List<string> otros = ReglaOtrosContactosDejarDeVisitar.OtrosDelVendedor(fichas, "1", DANIEL).Select(f => f.Contacto.Trim()).ToList();

            CollectionAssert.AreEqual(new[] { "0", "2" }, otros);
        }

        [TestMethod]
        public void OtrosDelVendedor_SinAnulados_YConLosDeEstado7()
        {
            var fichas = new List<FichaContactoDejarDeVisitar>
            {
                Ficha("0", DANIEL, estado: -1),
                Ficha("1", DANIEL),
                Ficha("2", DANIEL, estado: Constantes.Clientes.Estados.COMISIONA_SIN_VISITA),
                Ficha("3", DANIEL, estado: Constantes.Clientes.Estados.VISITA_TELEFONICA),
                Ficha("4", DANIEL, estado: null),
            };

            List<string> otros = ReglaOtrosContactosDejarDeVisitar.OtrosDelVendedor(fichas, "1", DANIEL).Select(f => f.Contacto).ToList();

            // Carlos 14/12/26: los de estado 7 sí se ofrecen (solo con el cambio de vendedor); los anulados y sin estado, no.
            CollectionAssert.AreEqual(new[] { "2", "3" }, otros);
        }

        [TestMethod]
        public void OtrosDelVendedor_SiNoLlevaElDelRapportONoEsNadie_NoHayNadaQuePreguntar()
        {
            var fichas = new List<FichaContactoDejarDeVisitar> { Ficha("0", DANIEL), Ficha("1", "OTRO") };

            Assert.AreEqual(0, ReglaOtrosContactosDejarDeVisitar.OtrosDelVendedor(fichas, "1", DANIEL).Count, "el PUT no quitaría nada");
            Assert.AreEqual(0, ReglaOtrosContactosDejarDeVisitar.OtrosDelVendedor(fichas, "0", Constantes.Vendedores.VENDEDOR_GENERAL).Count);
            Assert.AreEqual(0, ReglaOtrosContactosDejarDeVisitar.OtrosDelVendedor(fichas, "0", " ").Count);
            Assert.AreEqual(0, ReglaOtrosContactosDejarDeVisitar.OtrosDelVendedor(fichas, "9", DANIEL).Count, "contacto del rapport que no existe");
        }

        [TestMethod]
        public void VendedorQueSeLoQuita_SaleDelContactoDelRapportSegunLaMarca()
        {
            FichaContactoDejarDeVisitar rapport = Ficha("1", DANIEL + " ", peluqueria: "PEL");

            Assert.AreEqual(DANIEL, ReglaOtrosContactosDejarDeVisitar.VendedorQueSeLoQuita(rapport, Peticion(estetica: true)));
            Assert.AreEqual("PEL", ReglaOtrosContactosDejarDeVisitar.VendedorQueSeLoQuita(rapport, Peticion(estetica: false, peluqueria: true)));
            Assert.IsNull(ReglaOtrosContactosDejarDeVisitar.VendedorQueSeLoQuita(rapport, Peticion(estetica: false)));
            Assert.IsNull(ReglaOtrosContactosDejarDeVisitar.VendedorQueSeLoQuita(Ficha("1", "NV"), Peticion(estetica: true)), "de NV no se quita nadie");
        }

        [TestMethod]
        public void MotivoNoSePuede_TodosSuyos_Null_YSinOtros_Null()
        {
            var fichas = new List<FichaContactoDejarDeVisitar> { Ficha("0", DANIEL), Ficha("1", DANIEL), Ficha("2", "OTRO", peluqueria: DANIEL) };

            Assert.IsNull(ReglaOtrosContactosDejarDeVisitar.MotivoNoSePuede(fichas, Peticion(), new[] { "0", " 2 ", "0", "", null, "1" }));
            Assert.IsNull(ReglaOtrosContactosDejarDeVisitar.MotivoNoSePuede(fichas, Peticion(), null));
        }

        [TestMethod]
        public void MotivoNoSePuede_ContactoDeOtroVendedorOInexistente_DiceCualesDeUsted()
        {
            var fichas = new List<FichaContactoDejarDeVisitar> { Ficha("0", DANIEL), Ficha("1", DANIEL), Ficha("2", "OTRO") };

            string uno = ReglaOtrosContactosDejarDeVisitar.MotivoNoSePuede(fichas, Peticion(), new[] { "0", "2" });
            string dos = ReglaOtrosContactosDejarDeVisitar.MotivoNoSePuede(fichas, Peticion(), new[] { "2", "7" });

            StringAssert.Contains(uno, "El contacto 2 del cliente 39617");
            StringAssert.Contains(uno, DANIEL);
            StringAssert.Contains(uno, "No se ha quitado nada");
            StringAssert.Contains(dos, "Los contactos 2, 7");
        }

        [TestMethod]
        public void MotivoNoSePuede_ContactoEnEstado7DelMismoVendedor_SePuede_YAnulado_No()
        {
            var fichas = new List<FichaContactoDejarDeVisitar>
            {
                Ficha("0", DANIEL, estado: Constantes.Clientes.Estados.COMISIONA_SIN_VISITA),
                Ficha("1", DANIEL),
                Ficha("2", DANIEL, estado: -1)
            };

            Assert.IsNull(ReglaOtrosContactosDejarDeVisitar.MotivoNoSePuede(fichas, Peticion(), new[] { "0" }));
            string anulado = ReglaOtrosContactosDejarDeVisitar.MotivoNoSePuede(fichas, Peticion(), new[] { "2" });
            StringAssert.Contains(anulado, "está anulado");
            Assert.IsFalse(anulado.Contains("estado 7"), anulado);
        }

        [TestMethod]
        public void MotivoNoSePuede_PeticionQueNoQuitaANadie_400()
        {
            var fichas = new List<FichaContactoDejarDeVisitar> { Ficha("0", DANIEL), Ficha("1", DANIEL) };

            StringAssert.Contains(ReglaOtrosContactosDejarDeVisitar.MotivoNoSePuede(fichas, Peticion(estetica: false), new[] { "0" }), "no se quita a ningún vendedor");
        }

        [TestMethod]
        public void PeticionParaContacto_LaMarcaSoloDondeEseContactoLoLleva_YConElMismoMotivo()
        {
            ClienteCrear original = Peticion();
            original.MotivoCambioEstado = "Cierre";
            original.ComentarioCambioEstado = "cerró";

            ClienteCrear soloPeluqueria = ReglaOtrosContactosDejarDeVisitar.PeticionParaContacto(original, Ficha("2", "OTRO", peluqueria: DANIEL), DANIEL);
            ClienteCrear ambas = ReglaOtrosContactosDejarDeVisitar.PeticionParaContacto(original, Ficha("0", DANIEL, peluqueria: DANIEL), DANIEL);

            Assert.AreEqual("2", soloPeluqueria.Contacto);
            Assert.IsNull(soloPeluqueria.VendedorEstetica);
            Assert.AreEqual("NV", soloPeluqueria.VendedorPeluqueria);
            Assert.AreEqual("NV", ambas.VendedorEstetica);
            Assert.AreEqual("NV", ambas.VendedorPeluqueria);
            Assert.AreEqual("Cierre", ambas.MotivoCambioEstado);
            Assert.AreEqual("cerró", ambas.ComentarioCambioEstado);
            Assert.AreEqual("dlopez", ambas.Usuario);
            Assert.IsNull(ambas.OtrosContactos, "la de cada contacto no arrastra la lista");
            Assert.IsNull(ReglaOtrosContactosDejarDeVisitar.PeticionParaContacto(original, Ficha("0", TELEFONICO), DANIEL), "ya no es suyo: nada que quitar");
        }

        [TestMethod]
        public void ADto_DireccionCorta()
        {
            OtroContactoDejarDeVisitarDTO dto = ReglaOtrosContactosDejarDeVisitar.ADto(Ficha("0  ", DANIEL));
            Assert.AreEqual("0", dto.Contacto);
            Assert.AreEqual("Centro 0", dto.Nombre);
            Assert.AreEqual("Calle 0, Madrid", dto.Direccion);
            Assert.IsFalse(dto.SoloVendedor);
            Assert.AreEqual(ReglaOtrosContactosDejarDeVisitar.TEXTO_MISMO_TRATAMIENTO, dto.QueSeHara);
            Assert.AreEqual("Madrid", ReglaOtrosContactosDejarDeVisitar.DireccionCorta(new FichaContactoDejarDeVisitar { Poblacion = " Madrid " }));
        }

        [TestMethod]
        public void ADto_Estado7_SoloVendedorYQueSeHara()
        {
            OtroContactoDejarDeVisitarDTO dto = ReglaOtrosContactosDejarDeVisitar.ADto(Ficha("0", DANIEL, estado: Constantes.Clientes.Estados.COMISIONA_SIN_VISITA));

            Assert.IsTrue(dto.SoloVendedor);
            StringAssert.Contains(dto.QueSeHara, "solo se le cambia el vendedor");
            StringAssert.Contains(dto.QueSeHara, "su estado no se toca");
        }

        private static Cliente Entidad(string contacto, string vendedor, short estado, string peluqueria = null)
        {
            var cliente = new Cliente { Empresa = EMPRESA, Nº_Cliente = CLIENTE, Contacto = contacto, Vendedor = vendedor, Estado = estado, Usuario = "antes",
                VendedoresClienteGrupoProductoes = new List<VendedorClienteGrupoProducto>() };
            if (peluqueria != null)
            {
                cliente.VendedoresClienteGrupoProductoes.Add(new VendedorClienteGrupoProducto { GrupoProducto = Constantes.Productos.GRUPO_PELUQUERIA, Vendedor = peluqueria, Estado = 3, Usuario = "antes" });
            }
            return cliente;
        }

        [TestMethod]
        public void AplicarSoloVendedor_Estetica_ElVendedorDelRapportYNadaMas()
        {
            Cliente contacto7 = Entidad("0", DANIEL, Constantes.Clientes.Estados.COMISIONA_SIN_VISITA);
            Cliente rapport = Entidad("1", TELEFONICO, Constantes.Clientes.Estados.VISITA_TELEFONICA);

            Assert.IsTrue(ReglaOtrosContactosDejarDeVisitar.AplicarSoloVendedor(contacto7, rapport, DANIEL, "dlopez"));

            Assert.AreEqual(TELEFONICO, contacto7.Vendedor);
            Assert.AreEqual(Constantes.Clientes.Estados.COMISIONA_SIN_VISITA, contacto7.Estado, "el estado no se toca");
            Assert.AreEqual("dlopez", contacto7.Usuario);
            Assert.AreEqual(0, contacto7.VendedoresClienteGrupoProductoes.Count, "no se crea la fila de peluquería");
        }

        [TestMethod]
        public void AplicarSoloVendedor_Peluqueria_LaFilaPELConElDelRapport_SinTocarSuEstado()
        {
            Cliente contacto7 = Entidad("2", "OTRO", Constantes.Clientes.Estados.COMISIONA_SIN_VISITA, peluqueria: DANIEL);
            Cliente rapport = Entidad("1", "OTRO", 0, peluqueria: Constantes.Vendedores.VENDEDOR_GENERAL);

            Assert.IsTrue(ReglaOtrosContactosDejarDeVisitar.AplicarSoloVendedor(contacto7, rapport, DANIEL, "dlopez"));

            Assert.AreEqual("OTRO", contacto7.Vendedor, "la ficha la lleva otro: no se toca");
            VendedorClienteGrupoProducto pel = contacto7.VendedoresClienteGrupoProductoes.Single();
            Assert.AreEqual(Constantes.Vendedores.VENDEDOR_GENERAL, pel.Vendedor);
            Assert.AreEqual((short)3, pel.Estado);
            Assert.AreEqual(Constantes.Clientes.Estados.COMISIONA_SIN_VISITA, contacto7.Estado);
        }

        [TestMethod]
        public void AplicarSoloVendedor_QueYaNoEsSuyoOElMismoVendedor_NoCambiaNada()
        {
            Cliente deOtro = Entidad("0", "OTRO", Constantes.Clientes.Estados.COMISIONA_SIN_VISITA);
            Cliente rapportQueSigueConDaniel = Entidad("1", DANIEL, Constantes.Clientes.Estados.VISITA_TELEFONICA);
            Cliente suyo = Entidad("0", DANIEL, Constantes.Clientes.Estados.COMISIONA_SIN_VISITA);

            Assert.IsFalse(ReglaOtrosContactosDejarDeVisitar.AplicarSoloVendedor(deOtro, Entidad("1", TELEFONICO, 9), DANIEL, "dlopez"));
            Assert.IsFalse(ReglaOtrosContactosDejarDeVisitar.AplicarSoloVendedor(suyo, rapportQueSigueConDaniel, DANIEL, "dlopez"));
            Assert.IsFalse(ReglaOtrosContactosDejarDeVisitar.AplicarSoloVendedor(suyo, null, DANIEL, "dlopez"));
            Assert.AreEqual("antes", suyo.Usuario);
            Assert.AreEqual("OTRO", deOtro.Vendedor);
        }

        // ---------- Servicio ----------

        private static (ServicioDejarDeVisitar servicio, IGestorClientes gestor, List<List<Cliente>> guardados) CrearServicio(
            List<FichaContactoDejarDeVisitar> fichas, IGestorClientes gestor = null)
        {
            gestor = gestor ?? A.Fake<IGestorClientes>();
            var guardados = new List<List<Cliente>>();
            var servicio = new ServicioDejarDeVisitar(A.Fake<NVEntities>(), gestor)
            {
                LeerFichas = (e, c) => Task.FromResult(fichas),
                BuscarSeguido = (e, c, k) => null,
                Cargar = (e, c, k) => Task.FromResult<Cliente>(null),
                Guardar = (operacion, modificados) => { guardados.Add(modificados.ToList()); return Task.CompletedTask; }
            };
            return (servicio, gestor, guardados);
        }

        [TestMethod]
        public async Task Servicio_ConUnOtro_ElDelRapportPrimeroYLuegoElOtro_ConElSeguimientoDelRapport_YUnSoloGuardado()
        {
            var fichas = new List<FichaContactoDejarDeVisitar> { Ficha("0", DANIEL), Ficha("1", DANIEL) };
            var (servicio, gestor, guardados) = CrearServicio(fichas);
            var llamadas = new List<string>();
            A.CallTo(() => gestor.DejarDeVisitar(A<NVEntities>._, A<ClienteCrear>._, A<string>._))
                .ReturnsLazily((NVEntities db, ClienteCrear c, string seguimiento) =>
                {
                    llamadas.Add($"{c.Contacto}|{c.VendedorEstetica}|{c.VendedorPeluqueria}|{seguimiento}");
                    return Task.FromResult(new List<Cliente> { new Cliente { Empresa = EMPRESA, Nº_Cliente = CLIENTE, Contacto = c.Contacto, Vendedor = TELEFONICO } });
                });

            List<Cliente> modificados = await servicio.DejarDeVisitarConOtros(Peticion(otros: "0"));

            CollectionAssert.AreEqual(new[] { "1|NV||1", "0|NV||1" }, llamadas);
            Assert.AreEqual(1, guardados.Count, "todo en una escritura");
            CollectionAssert.AreEqual(new[] { "1", "0" }, guardados[0].Select(c => c.Contacto).ToList());
            Assert.AreEqual(2, modificados.Count);
        }

        [TestMethod]
        public async Task Servicio_ContactoQueYaMovioElTratamientoAnterior_NoSeTrataDosVeces()
        {
            var fichas = new List<FichaContactoDejarDeVisitar> { Ficha("0", DANIEL), Ficha("1", DANIEL) };
            var (servicio, gestor, guardados) = CrearServicio(fichas);
            // El tratamiento del rapport ya ha movido el 0 (p. ej. estado 7 del telefónico): ya no es suyo.
            A.CallTo(() => gestor.DejarDeVisitar(A<NVEntities>._, A<ClienteCrear>.That.Matches(c => c.Contacto == "1"), A<string>._))
                .Returns(Task.FromResult(new List<Cliente>
                {
                    new Cliente { Contacto = "0", Vendedor = TELEFONICO },
                    new Cliente { Contacto = "1", Vendedor = TELEFONICO }
                }));

            _ = await servicio.DejarDeVisitarConOtros(Peticion(otros: "0"));

            A.CallTo(() => gestor.DejarDeVisitar(A<NVEntities>._, A<ClienteCrear>.That.Matches(c => c.Contacto == "0"), A<string>._)).MustNotHaveHappened();
            Assert.AreEqual(1, guardados.Count);
        }

        [TestMethod]
        public async Task Servicio_ContactoQueNoEsSuyo_400SinTratarNiGuardarNada()
        {
            var fichas = new List<FichaContactoDejarDeVisitar> { Ficha("0", DANIEL), Ficha("1", DANIEL), Ficha("2", "OTRO") };
            var (servicio, gestor, guardados) = CrearServicio(fichas);

            ValidationException ex = await Assert.ThrowsExceptionAsync<ValidationException>(() => servicio.DejarDeVisitarConOtros(Peticion(otros: new[] { "0", "2" })));

            StringAssert.Contains(ex.Message, "contacto 2");
            A.CallTo(() => gestor.DejarDeVisitar(A<NVEntities>._, A<ClienteCrear>._, A<string>._)).MustNotHaveHappened();
            A.CallTo(() => gestor.DejarDeVisitar(A<NVEntities>._, A<ClienteCrear>._)).MustNotHaveHappened();
            Assert.AreEqual(0, guardados.Count);
        }

        [TestMethod]
        public async Task Servicio_SiFallaElTratamientoDeUnOtro_NoSeGuardaNada()
        {
            var fichas = new List<FichaContactoDejarDeVisitar> { Ficha("0", DANIEL), Ficha("1", DANIEL) };
            var (servicio, gestor, guardados) = CrearServicio(fichas);
            A.CallTo(() => gestor.DejarDeVisitar(A<NVEntities>._, A<ClienteCrear>.That.Matches(c => c.Contacto == "0"), A<string>._))
                .Throws(new ValidationException("El cliente tiene pedidos pendientes"));

            _ = await Assert.ThrowsExceptionAsync<ValidationException>(() => servicio.DejarDeVisitarConOtros(Peticion(otros: "0")));

            Assert.AreEqual(0, guardados.Count, "todo o nada: tampoco el del rapport");
        }

        [TestMethod]
        public async Task Servicio_ContactoDelRapportQueNoExiste_404()
        {
            var (servicio, _, _) = CrearServicio(new List<FichaContactoDejarDeVisitar> { Ficha("0", DANIEL) });

            _ = await Assert.ThrowsExceptionAsync<NotFoundException>(() => servicio.DejarDeVisitarConOtros(Peticion(otros: "0")));
            Assert.IsNull(await servicio.OtrosContactos(EMPRESA, CLIENTE, "1", DANIEL));
        }

        [TestMethod]
        public async Task Servicio_OtrosContactos_ContactoNombreYDireccion()
        {
            var (servicio, _, _) = CrearServicio(new List<FichaContactoDejarDeVisitar> { Ficha("0  ", DANIEL), Ficha("1  ", DANIEL) });

            List<OtroContactoDejarDeVisitarDTO> otros = await servicio.OtrosContactos(EMPRESA, CLIENTE, "1", DANIEL);

            Assert.AreEqual(1, otros.Count);
            Assert.AreEqual("0", otros[0].Contacto);
            Assert.AreEqual("Centro 0", otros[0].Nombre);
            Assert.AreEqual("Calle 0, Madrid", otros[0].Direccion);
        }

        [TestMethod]
        public async Task Servicio_ContactoEnEstado7_SoloElVendedorDelRapport_SinPasarloPorElTratamiento()
        {
            var fichas = new List<FichaContactoDejarDeVisitar> { Ficha("0", DANIEL, estado: Constantes.Clientes.Estados.COMISIONA_SIN_VISITA), Ficha("1", DANIEL), Ficha("2", DANIEL) };
            var (servicio, gestor, guardados) = CrearServicio(fichas);
            Cliente contacto0 = Entidad("0", DANIEL, Constantes.Clientes.Estados.COMISIONA_SIN_VISITA);
            servicio.BuscarSeguido = (e, c, k) => k == "0" ? contacto0 : null;
            A.CallTo(() => gestor.DejarDeVisitar(A<NVEntities>._, A<ClienteCrear>._, A<string>._))
                .ReturnsLazily((NVEntities db, ClienteCrear c, string seguimiento) =>
                    Task.FromResult(new List<Cliente> { Entidad(c.Contacto, TELEFONICO, Constantes.Clientes.Estados.VISITA_TELEFONICA) }));

            List<Cliente> modificados = await servicio.DejarDeVisitarConOtros(Peticion(otros: new[] { "0", "2" }));

            A.CallTo(() => gestor.DejarDeVisitar(A<NVEntities>._, A<ClienteCrear>.That.Matches(c => c.Contacto == "0"), A<string>._)).MustNotHaveHappened();
            A.CallTo(() => gestor.DejarDeVisitar(A<NVEntities>._, A<ClienteCrear>.That.Matches(c => c.Contacto == "2"), A<string>._)).MustHaveHappenedOnceExactly();
            Assert.AreEqual(TELEFONICO, contacto0.Vendedor);
            Assert.AreEqual(Constantes.Clientes.Estados.COMISIONA_SIN_VISITA, contacto0.Estado);
            Assert.AreEqual(1, guardados.Count, "todo en una escritura");
            CollectionAssert.AreEqual(new[] { "1", "0", "2" }, guardados[0].Select(c => c.Contacto).ToList());
            Assert.AreEqual(3, modificados.Count);
        }

        [TestMethod]
        public async Task Servicio_ContactoEnEstado7QueNoSigueElContexto_SeCarga()
        {
            var fichas = new List<FichaContactoDejarDeVisitar> { Ficha("0", DANIEL, estado: Constantes.Clientes.Estados.COMISIONA_SIN_VISITA), Ficha("1", DANIEL) };
            var (servicio, gestor, guardados) = CrearServicio(fichas);
            Cliente contacto0 = Entidad("0", DANIEL, Constantes.Clientes.Estados.COMISIONA_SIN_VISITA);
            servicio.Cargar = (e, c, k) => Task.FromResult(k == "0" ? contacto0 : null);
            A.CallTo(() => gestor.DejarDeVisitar(A<NVEntities>._, A<ClienteCrear>._, A<string>._))
                .Returns(Task.FromResult(new List<Cliente> { Entidad("1", TELEFONICO, Constantes.Clientes.Estados.VISITA_TELEFONICA) }));

            _ = await servicio.DejarDeVisitarConOtros(Peticion(otros: "0"));

            Assert.AreEqual(TELEFONICO, contacto0.Vendedor);
            Assert.IsTrue(guardados[0].Contains(contacto0));
        }

        // ---------- Regresión del caso 39617: el gestor de verdad ----------

        [TestMethod]
        public async Task Caso39617_DanielQuitaElContacto1_YConfirmaElContacto0EnEstado7_LosDosDejanDeSerSuyos()
        {
            // El caso real: el 0 estaba en estado 7 (comisiona sin visita) con Daniel (presencial). DejarDeVisitar no lo mueve.
            var contacto0 = new Cliente { Empresa = EMPRESA, Nº_Cliente = CLIENTE, Contacto = "0", Vendedor = DANIEL, Estado = Constantes.Clientes.Estados.COMISIONA_SIN_VISITA, VendedoresClienteGrupoProductoes = new List<VendedorClienteGrupoProducto>() };
            var contacto1 = new Cliente { Empresa = EMPRESA, Nº_Cliente = CLIENTE, Contacto = "1", Vendedor = DANIEL, Estado = 0, VendedoresClienteGrupoProductoes = new List<VendedorClienteGrupoProducto>() };
            IServicioGestorClientes servicioGestor = A.Fake<IServicioGestorClientes>();
            A.CallTo(() => servicioGestor.Hoy()).Returns(new DateTime(2026, 12, 11, 10, 0, 0));
            A.CallTo(() => servicioGestor.VendedoresQueRecibenClientes()).Returns(new List<string> { TELEFONICO });
            A.CallTo(() => servicioGestor.VendedoresPresenciales()).Returns(new List<string> { DANIEL });
            A.CallTo(() => servicioGestor.BuscarCliente(A<NVEntities>._, A<string>._, A<string>._, "0")).Returns(contacto0);
            A.CallTo(() => servicioGestor.BuscarCliente(A<NVEntities>._, A<string>._, A<string>._, "1")).Returns(contacto1);
            A.CallTo(() => servicioGestor.BuscarContactos(A<NVEntities>._, A<string>._, A<string>._, "0")).Returns(new List<Cliente> { contacto1 });
            A.CallTo(() => servicioGestor.BuscarContactos(A<NVEntities>._, A<string>._, A<string>._, "1")).Returns(new List<Cliente> { contacto0 });
            var gestor = new GestorClientes(servicioGestor, A.Fake<IServicioAgencias>(), new SincronizacionEventWrapper(A.Fake<ISincronizacionEventPublisher>()));
            var fichas = new List<FichaContactoDejarDeVisitar> { ReglaOtrosContactosDejarDeVisitar.FichaDe(contacto0), ReglaOtrosContactosDejarDeVisitar.FichaDe(contacto1) };

            // Hoy (sin OtrosContactos): solo el del rapport; el 0 se queda con Daniel.
            List<Cliente> soloElDelRapport = await gestor.DejarDeVisitar(A.Fake<NVEntities>(), Peticion());
            Assert.AreEqual(DANIEL, contacto0.Vendedor, "el caso del 11/12/26");
            Assert.IsFalse(soloElDelRapport.Contains(contacto0));

            // Lo que Nesto le pregunta y lo que manda si dice que sí.
            contacto1.Vendedor = DANIEL;
            contacto1.Estado = 0;
            var (servicio, _, guardados) = CrearServicio(fichas, gestor);
            servicio.BuscarSeguido = (e, c, k) => k == "0" ? contacto0 : null; // DejarDeVisitar ya lo ha cargado (BuscarContactos)
            List<OtroContactoDejarDeVisitarDTO> preguntados = await servicio.OtrosContactos(EMPRESA, CLIENTE, "1", DANIEL);
            CollectionAssert.AreEqual(new[] { "0" }, preguntados.Select(p => p.Contacto).ToList(), "Carlos 14/12/26: ahora SÍ se pregunta por el 0");
            Assert.IsTrue(preguntados[0].SoloVendedor);

            _ = await servicio.DejarDeVisitarConOtros(Peticion(otros: "0"));

            Assert.AreEqual(TELEFONICO, contacto1.Vendedor);
            Assert.AreEqual(TELEFONICO, contacto0.Vendedor, "el mismo vendedor que le queda al del rapport");
            Assert.AreEqual(Constantes.Clientes.Estados.COMISIONA_SIN_VISITA, contacto0.Estado, "solo el vendedor: sigue en 7");
            Assert.AreEqual("dlopez", contacto0.Usuario);
            Assert.AreEqual(1, guardados.Count);
            Assert.IsTrue(guardados[0].Contains(contacto0) && guardados[0].Contains(contacto1));
        }

        // ---------- Controller ----------

        private static (ClientesController controller, IGestorClientes gestor, IServicioDejarDeVisitar servicio, NVEntities db) CrearController()
        {
            NVEntities db = A.Fake<NVEntities>();
            A.CallTo(() => db.SaveChangesAsync()).Returns(Task.FromResult(0));
            IGestorClientes gestor = A.Fake<IGestorClientes>();
            A.CallTo(() => gestor.DejarDeVisitar(A<NVEntities>._, A<ClienteCrear>._)).Returns(Task.FromResult(new List<Cliente>()));
            IServicioDejarDeVisitar servicio = A.Fake<IServicioDejarDeVisitar>();
            A.CallTo(() => servicio.DejarDeVisitarConOtros(A<ClienteCrear>._)).Returns(Task.FromResult(new List<Cliente>()));
            var controller = new ClientesController(gestor, A.Fake<IServicioVendedores>(), A.Fake<IGestorSincronizacion>(), null, db)
            {
                ServicioDejarDeVisitar = servicio
            };
            return (controller, gestor, servicio, db);
        }

        [TestMethod]
        public async Task Put_SinOtrosContactos_ElCaminoDeSiempre()
        {
            var (controller, gestor, servicio, db) = CrearController();

            IHttpActionResult resultado = await controller.DejarDeVisitar(Peticion());

            Assert.AreEqual(HttpStatusCode.NoContent, ((StatusCodeResult)resultado).StatusCode);
            A.CallTo(() => gestor.DejarDeVisitar(A<NVEntities>._, A<ClienteCrear>._)).MustHaveHappenedOnceExactly();
            A.CallTo(() => db.SaveChangesAsync()).MustHaveHappenedOnceExactly();
            A.CallTo(() => servicio.DejarDeVisitarConOtros(A<ClienteCrear>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task Put_ConOtrosContactosVacios_ElCaminoDeSiempre()
        {
            var (controller, gestor, servicio, _) = CrearController();

            _ = await controller.DejarDeVisitar(Peticion(otros: new[] { " ", null }));

            A.CallTo(() => gestor.DejarDeVisitar(A<NVEntities>._, A<ClienteCrear>._)).MustHaveHappenedOnceExactly();
            A.CallTo(() => servicio.DejarDeVisitarConOtros(A<ClienteCrear>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task Put_ConUnoOVariosOtros_PorElServicio_204()
        {
            var (controller, gestor, servicio, db) = CrearController();

            IHttpActionResult uno = await controller.DejarDeVisitar(Peticion(otros: "0"));
            IHttpActionResult varios = await controller.DejarDeVisitar(Peticion(otros: new[] { "0", "2" }));

            Assert.AreEqual(HttpStatusCode.NoContent, ((StatusCodeResult)uno).StatusCode);
            Assert.AreEqual(HttpStatusCode.NoContent, ((StatusCodeResult)varios).StatusCode);
            A.CallTo(() => servicio.DejarDeVisitarConOtros(A<ClienteCrear>.That.Matches(c => c.OtrosContactos.Count == 1))).MustHaveHappenedOnceExactly();
            A.CallTo(() => servicio.DejarDeVisitarConOtros(A<ClienteCrear>.That.Matches(c => c.OtrosContactos.Count == 2))).MustHaveHappenedOnceExactly();
            A.CallTo(() => gestor.DejarDeVisitar(A<NVEntities>._, A<ClienteCrear>._)).MustNotHaveHappened();
            A.CallTo(() => db.SaveChangesAsync()).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task Put_ContactoQueNoEsSuyo_400ConElMotivo()
        {
            var (controller, _, servicio, _) = CrearController();
            A.CallTo(() => servicio.DejarDeVisitarConOtros(A<ClienteCrear>._)).Throws(new ValidationException("El contacto 2 del cliente 39617 no se puede quitar a la vez"));

            var resultado = await controller.DejarDeVisitar(Peticion(otros: "2")) as BadRequestErrorMessageResult;

            Assert.IsNotNull(resultado);
            StringAssert.Contains(resultado.Message, "contacto 2");
        }

        [TestMethod]
        public async Task Get_FaltaElVendedor_400_NoExiste_404_YLaLista()
        {
            var (controller, _, servicio, _) = CrearController();
            A.CallTo(() => servicio.OtrosContactos(EMPRESA, CLIENTE, "9", DANIEL)).Returns(Task.FromResult<List<OtroContactoDejarDeVisitarDTO>>(null));
            A.CallTo(() => servicio.OtrosContactos(EMPRESA, CLIENTE, "1", DANIEL)).Returns(Task.FromResult(new List<OtroContactoDejarDeVisitarDTO>
            {
                new OtroContactoDejarDeVisitarDTO { Contacto = "0", Nombre = "Centro 0", Direccion = "Calle 0, Madrid" }
            }));

            Assert.IsInstanceOfType(await controller.GetOtrosContactosDejarDeVisitar(EMPRESA, CLIENTE, "1", null), typeof(BadRequestErrorMessageResult));
            var noExiste = await controller.GetOtrosContactosDejarDeVisitar(EMPRESA, CLIENTE, "9", DANIEL) as NegotiatedContentResult<string>;
            var lista = await controller.GetOtrosContactosDejarDeVisitar(EMPRESA, CLIENTE, " 1 ", DANIEL) as OkNegotiatedContentResult<List<OtroContactoDejarDeVisitarDTO>>;

            Assert.AreEqual(HttpStatusCode.NotFound, noExiste.StatusCode);
            Assert.AreEqual("0", lista.Content.Single().Contacto);
        }

        [TestMethod]
        public void Get_ConToken_YElPutDeSiempreSinCambiarDeAtributos()
        {
            MethodInfo get = typeof(ClientesController).GetMethod(nameof(ClientesController.GetOtrosContactosDejarDeVisitar));
            Assert.IsNotNull(get.GetCustomAttribute<AuthorizeAttribute>());
            Assert.AreEqual("api/Clientes/DejarDeVisitar/OtrosContactos", get.GetCustomAttribute<RouteAttribute>().Template);
            MethodInfo put = typeof(ClientesController).GetMethod(nameof(ClientesController.DejarDeVisitar));
            Assert.IsNull(put.GetCustomAttribute<AuthorizeAttribute>(), "el PUT sigue como estaba (NestoApp y Nesto lo llaman igual)");
        }

        [TestMethod]
        public void ClienteCrear_SinOtrosContactos_Null()
        {
            Assert.IsNull(new ClienteCrear().OtrosContactos);
            Assert.IsFalse(ClientesController.PideOtrosContactos(new ClienteCrear()));
            Assert.IsFalse(ClientesController.PideOtrosContactos(new ClienteCrear { OtrosContactos = new List<string>() }));
            Assert.IsTrue(ClientesController.PideOtrosContactos(new ClienteCrear { OtrosContactos = new List<string> { "0" } }));
        }
    }
}
