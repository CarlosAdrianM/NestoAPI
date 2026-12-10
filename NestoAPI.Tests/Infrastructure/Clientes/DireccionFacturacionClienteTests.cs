using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Controllers;
using NestoAPI.Infraestructure;
using NestoAPI.Infraestructure.Clientes;
using NestoAPI.Infraestructure.Vendedores;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Security.Claims;
using System.Threading.Tasks;
using System.Web.Http;
using System.Web.Http.Results;

namespace NestoAPI.Tests.Infrastructure.Clientes
{
    /// <summary>
    /// Sugerencia 1518 (Carlos 10/12/26): cambiar la dirección de facturación (ClientePrincipal) de un cliente. Solo una ficha principal por
    /// cliente; la elegida pasa a serlo y la que lo era deja de serlo. Solo Administración, Dirección e Informática.
    /// </summary>
    [TestClass]
    public class DireccionFacturacionClienteTests
    {
        private IRepositorioDireccionFacturacion repo;
        private List<string> publicados;

        private static ClaimsPrincipal Usuario(params string[] grupos)
        {
            var claims = new List<Claim> { new Claim(ClaimTypes.Name, "NUEVAVISION\\Carlos") };
            claims.AddRange(grupos.Select(g => new Claim(ClaimTypes.Role, "NUEVAVISION\\" + g)));
            return new ClaimsPrincipal(new ClaimsIdentity(claims, "prueba"));
        }

        private static readonly ClaimsPrincipal ADMINISTRACION = Usuario("Administración");
        private static readonly ClaimsPrincipal DIRECCION = Usuario("Dirección");
        private static readonly ClaimsPrincipal VENDEDOR = Usuario("Vendedores");

        private static FichaDireccionFacturacion Ficha(string contacto, bool principal = false, short? estado = 0, string entrega = null, string nif = "B12345678",
            string direccion = null) => new FichaDireccionFacturacion
            {
                Contacto = contacto + "  ",
                ClientePrincipal = principal,
                Estado = estado,
                ContactoDefecto = entrega,
                Nombre = "PELUQUERÍA DE PRUEBA",
                Direccion = direccion ?? "CALLE " + contacto,
                CodigoPostal = "28001",
                Poblacion = "MADRID",
                Nif = nif
            };

        private static List<FichaDireccionFacturacion> DosContactos() => new List<FichaDireccionFacturacion>
        {
            Ficha("0", principal: true, entrega: "0"),
            Ficha("1")
        };

        [TestInitialize]
        public void Preparar()
        {
            publicados = new List<string>();
            repo = A.Fake<IRepositorioDireccionFacturacion>();
            A.CallTo(() => repo.LeerFichas("1", "99001")).Returns(DosContactos());
            A.CallTo(() => repo.LeerFichas("1", "99999")).Returns(new List<FichaDireccionFacturacion>());
        }

        private Task Publicar(string empresa, string cliente)
        {
            publicados.Add(empresa + "/" + cliente);
            return Task.CompletedTask;
        }

        private ServicioDireccionFacturacion Servicio() => new ServicioDireccionFacturacion(repo);

        private static PeticionDireccionFacturacionDTO Contacto(string c) => new PeticionDireccionFacturacionDTO { Contacto = c };

        // ---------- Regla ----------

        [TestMethod]
        public void Regla_Intercambio_QuitaLaPrincipalYCopiaLaEntregaPorDefecto()
        {
            DecisionDireccionFacturacion d = ReglaDireccionFacturacion.Decidir(DosContactos(), "99001", " 1 ");

            Assert.AreEqual(200, d.Estado);
            Assert.IsTrue(d.HayCambios);
            Assert.AreEqual("1", d.Elegida.Contacto.Trim());
            CollectionAssert.AreEqual(new[] { "0" }, d.Quitar.Select(f => f.Contacto.Trim()).ToList());
            Assert.AreEqual("0", d.ContactoEntrega);
            Assert.AreEqual("0", d.ContactoDefectoACopiar, "La entrega por defecto vive en la principal: se copia para que no cambie");
            Assert.AreEqual(0, d.Avisos.Count);
        }

        [TestMethod]
        public void Regla_SinEntregaPorDefecto_NoCopiaNada()
        {
            var fichas = new List<FichaDireccionFacturacion> { Ficha("0", principal: true), Ficha("1") };
            DecisionDireccionFacturacion d = ReglaDireccionFacturacion.Decidir(fichas, "99001", "1");
            Assert.IsNull(d.ContactoEntrega);
            Assert.IsNull(d.ContactoDefectoACopiar);
        }

        [TestMethod]
        public void Regla_MismoContactoQueYaEsLaPrincipal_NadaQueHacerSinError()
        {
            DecisionDireccionFacturacion d = ReglaDireccionFacturacion.Decidir(DosContactos(), "99001", "0");

            Assert.AreEqual(200, d.Estado);
            Assert.IsFalse(d.HayCambios);
            Assert.AreEqual(0, d.Quitar.Count);
            StringAssert.Contains(d.Motivo, "ya es la dirección de facturación");
        }

        [TestMethod]
        public void Regla_VariasPrincipales_SeArreglaDejandoSoloLaElegida()
        {
            var fichas = new List<FichaDireccionFacturacion> { Ficha("0", principal: true), Ficha("1", principal: true), Ficha("2", principal: true) };

            DecisionDireccionFacturacion d = ReglaDireccionFacturacion.Decidir(fichas, "99001", "1");

            Assert.IsTrue(d.HayCambios, "Aunque la elegida ya fuera principal, hay que quitar las otras");
            CollectionAssert.AreEqual(new[] { "0", "2" }, d.Quitar.Select(f => f.Contacto.Trim()).ToList());
            StringAssert.Contains(d.Avisos.Single(), "tenía 3 contactos");
        }

        [TestMethod]
        public void Regla_ContactoQueNoExiste_404()
        {
            DecisionDireccionFacturacion d = ReglaDireccionFacturacion.Decidir(DosContactos(), "99001", "7");
            Assert.AreEqual(404, d.Estado);
            Assert.AreEqual("El contacto 7 no es del cliente 99001.", d.Motivo);
        }

        [TestMethod]
        public void Regla_ClienteSinFichas_404()
        {
            Assert.AreEqual(404, ReglaDireccionFacturacion.Decidir(new List<FichaDireccionFacturacion>(), "99999", "0").Estado);
        }

        [TestMethod]
        public void Regla_SinContacto_400()
        {
            Assert.AreEqual(400, ReglaDireccionFacturacion.Decidir(DosContactos(), "99001", "  ").Estado);
        }

        [TestMethod]
        public void Regla_ContactoAnulado_400()
        {
            var fichas = new List<FichaDireccionFacturacion> { Ficha("0", principal: true), Ficha("1", estado: -1), Ficha("2", estado: null) };

            DecisionDireccionFacturacion d = ReglaDireccionFacturacion.Decidir(fichas, "99001", "1");
            Assert.AreEqual(400, d.Estado);
            StringAssert.Contains(d.Motivo, "está anulado");
            Assert.AreEqual(400, ReglaDireccionFacturacion.Decidir(fichas, "99001", "2").Estado, "Sin estado tampoco (como la entrega por defecto)");
        }

        [TestMethod]
        public void Regla_OtroEstadoNoNegativo_Vale()
        {
            var fichas = new List<FichaDireccionFacturacion> { Ficha("0", principal: true), Ficha("1", estado: 9) };
            Assert.AreEqual(200, ReglaDireccionFacturacion.Decidir(fichas, "99001", "1").Estado);
        }

        [TestMethod]
        public void Regla_NifDistintoBloqueaYVacioAvisa()
        {
            var distinto = new List<FichaDireccionFacturacion> { Ficha("0", principal: true, nif: "B12345678"), Ficha("1", nif: "b-87654321") };
            DecisionDireccionFacturacion d = ReglaDireccionFacturacion.Decidir(distinto, "99001", "1");
            Assert.AreEqual(400, d.Estado, "Carlos 10/12/26: todos los contactos llevan el mismo NIF; distinto no se cambia");
            StringAssert.Contains(d.Motivo, "B87654321");
            StringAssert.Contains(d.Motivo, "mismo NIF");

            // Carlos 10/12/26: sin NIF y los demás con el mismo → se copia a los que no lo tienen
            var vacio = new List<FichaDireccionFacturacion> { Ficha("0", principal: true), Ficha("1", nif: " "), Ficha("2", nif: null), Ficha("3", nif: "b-12345678") };
            DecisionDireccionFacturacion copia = ReglaDireccionFacturacion.Decidir(vacio, "99001", "1");
            Assert.AreEqual(200, copia.Estado);
            Assert.AreEqual("B12345678", copia.NifAPropagar);
            CollectionAssert.AreEqual(new[] { "1", "2" }, copia.ContactosSinNif);
            StringAssert.Contains(copia.Avisos.Single(), "Se copiará el NIF B12345678");

            var nadie = new List<FichaDireccionFacturacion> { Ficha("0", principal: true, nif: null), Ficha("1", nif: " ") };
            DecisionDireccionFacturacion sinNif = ReglaDireccionFacturacion.Decidir(nadie, "99001", "1");
            Assert.IsNull(sinNif.NifAPropagar);
            StringAssert.Contains(sinNif.Avisos.Single(), "no tiene NIF");

            var revuelto = new List<FichaDireccionFacturacion> { Ficha("0", principal: true, nif: "B12345678"), Ficha("1", nif: null), Ficha("2", nif: "B87654321") };
            Assert.AreEqual(400, ReglaDireccionFacturacion.Decidir(revuelto, "99001", "1").Estado, "Sin NIF y los demás distintos: no se sabe cuál copiar");

            var igual = new List<FichaDireccionFacturacion> { Ficha("0", principal: true, nif: "B12345678"), Ficha("1", nif: "b 12345678") };
            Assert.AreEqual(0, ReglaDireccionFacturacion.Decidir(igual, "99001", "1").Avisos.Count);
        }

        [TestMethod]
        public void Regla_SinPrincipal_LaElegidaPasaASerlo()
        {
            var fichas = new List<FichaDireccionFacturacion> { Ficha("0"), Ficha("1") };
            DecisionDireccionFacturacion d = ReglaDireccionFacturacion.Decidir(fichas, "99001", "1");
            Assert.IsTrue(d.HayCambios);
            Assert.AreEqual(0, d.Quitar.Count);
            StringAssert.StartsWith(ReglaDireccionFacturacion.Mensaje("99001", d, ensayo: true), "El cliente 99001 no tiene dirección de facturación");
        }

        [TestMethod]
        public void Regla_TextosDeUsted()
        {
            DecisionDireccionFacturacion d = ReglaDireccionFacturacion.Decidir(DosContactos(), "99001", "1");

            Assert.AreEqual("La dirección de facturación del cliente 99001 dejará de ser la del contacto 0 (CALLE 0, 28001 MADRID) y pasará a ser la del "
                + "contacto 1 (CALLE 1, 28001 MADRID). Las facturas nuevas saldrán con esta dirección; las ya emitidas no cambian. "
                + "La dirección de entrega por defecto no cambia (contacto 0).", ReglaDireccionFacturacion.Mensaje("99001", d, ensayo: true));
            StringAssert.StartsWith(ReglaDireccionFacturacion.Mensaje("99001", d, ensayo: false), "La dirección de facturación del cliente 99001 es ahora la del contacto 1");
            Assert.AreEqual("Empresa 1 · cliente 99001 · facturación: contacto 0", ReglaDireccionFacturacion.TextoRastro("1", "99001", new[] { "0 " }));
            Assert.AreEqual("Empresa 1 · cliente 99001 · facturación: contactos 0, 2", ReglaDireccionFacturacion.TextoRastro("1", "99001", new[] { "0", "2" }));
            Assert.AreEqual("Empresa 1 · cliente 99001 · facturación: sin contacto", ReglaDireccionFacturacion.TextoRastro("1", "99001", new string[0]));
        }

        [TestMethod]
        public void Regla_Permisos()
        {
            Assert.IsTrue(ReglaDireccionFacturacion.PuedeCambiar(ADMINISTRACION));
            Assert.IsTrue(ReglaDireccionFacturacion.PuedeCambiar(DIRECCION));
            Assert.IsTrue(ReglaDireccionFacturacion.PuedeCambiar(Usuario("Informática")));
            Assert.IsFalse(ReglaDireccionFacturacion.PuedeCambiar(VENDEDOR));
            Assert.IsFalse(ReglaDireccionFacturacion.PuedeCambiar(null));
            var tienda = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim(ClaimTypes.Role, "Administración"), new Claim("cliente", "99001") }, "prueba"));
            Assert.IsFalse(ReglaDireccionFacturacion.PuedeCambiar(tienda), "Un cliente de la tienda nunca");
        }

        [TestMethod]
        public void Repositorio_SqlSoloTocaUnaFichaYQuitaAntesDePoner()
        {
            StringAssert.Contains(RepositorioDireccionFacturacion.SQL_QUITAR, "ClientePrincipal = 0");
            StringAssert.Contains(RepositorioDireccionFacturacion.SQL_PONER, "ClientePrincipal = 1");
            StringAssert.Contains(RepositorioDireccionFacturacion.SQL_PONER_CON_ENTREGA, "ContactoDefecto = @p4");
            foreach (string sql in new[] { RepositorioDireccionFacturacion.SQL_QUITAR, RepositorioDireccionFacturacion.SQL_PONER, RepositorioDireccionFacturacion.SQL_PONER_CON_ENTREGA })
            {
                StringAssert.Contains(sql, "[Nº Cliente] = @p1 AND Contacto = @p2");
            }
        }

        // ---------- Servicio ----------

        [TestMethod]
        public async Task Servicio_Ensayo_DiceLoQueCambiariaSinEscribir()
        {
            var r = await Servicio().Cambiar("1", "99001", Contacto("1"), ensayo: true, ADMINISTRACION, Publicar);

            Assert.AreEqual(200, r.Estado, r.Motivo);
            Assert.IsTrue(r.Datos.Ensayo);
            Assert.IsTrue(r.Datos.HayCambios);
            Assert.IsFalse(r.Datos.Cambiado);
            Assert.AreEqual("1", r.Datos.Contacto);
            CollectionAssert.AreEqual(new[] { "0" }, r.Datos.ContactosAnteriores);
            Assert.AreEqual("contacto 1 (CALLE 1, 28001 MADRID)", r.Datos.DireccionNueva);
            Assert.AreEqual("contacto 0 (CALLE 0, 28001 MADRID)", r.Datos.DireccionesAnteriores.Single());
            StringAssert.Contains(r.Datos.Mensaje, "Las facturas nuevas saldrán con esta dirección");
            A.CallTo(() => repo.Guardar(A<string>._, A<string>._, A<IEnumerable<string>>._, A<string>._, A<string>._, A<string>._, A<string>._, A<string>._))
                .MustNotHaveHappened();
            Assert.AreEqual(0, publicados.Count);
        }

        [TestMethod]
        public async Task Servicio_DeVerdad_IntercambiaConRastroYPublica()
        {
            var r = await Servicio().Cambiar(" 1 ", " 99001 ", Contacto("1"), ensayo: false, ADMINISTRACION, Publicar);

            Assert.AreEqual(200, r.Estado, r.Motivo);
            Assert.IsTrue(r.Datos.Cambiado);
            A.CallTo(() => repo.Guardar("1", "99001", A<IEnumerable<string>>.That.IsSameSequenceAs(new[] { "0" }), "1", "0", "NUEVAVISION\\Carlos",
                    "Empresa 1 · cliente 99001 · facturación: contacto 0", "Empresa 1 · cliente 99001 · facturación: contacto 1"))
                .MustHaveHappenedOnceExactly();
            CollectionAssert.AreEqual(new[] { "1/99001" }, publicados);
        }

        [TestMethod]
        public async Task Servicio_SinNifPropagar_NoLlamaAPropagarNif()
        {
            var r = await Servicio().Cambiar("1", "99001", Contacto("1"), ensayo: false, ADMINISTRACION, Publicar);

            Assert.AreEqual(200, r.Estado, r.Motivo);
            A.CallTo(() => repo.PropagarNif(A<string>._, A<string>._, A<IEnumerable<string>>._, A<string>._, A<string>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task Servicio_ContactoSinNif_CopiaElDeLosDemasAntesDeCambiar()
        {
            // Carlos 10/12/26: el NIF que comparten los demás contactos se copia a los que no lo tienen
            A.CallTo(() => repo.LeerFichas("1", "99001")).Returns(new List<FichaDireccionFacturacion>
            {
                Ficha("0", principal: true, nif: "B12345678"), Ficha("1", nif: null)
            });

            var ensayo = await Servicio().Cambiar("1", "99001", Contacto("1"), ensayo: true, ADMINISTRACION, Publicar);
            StringAssert.Contains(ensayo.Datos.Avisos.Single(), "Se copiará el NIF");
            A.CallTo(() => repo.PropagarNif(A<string>._, A<string>._, A<IEnumerable<string>>._, A<string>._, A<string>._)).MustNotHaveHappened();

            var r = await Servicio().Cambiar("1", "99001", Contacto("1"), ensayo: false, ADMINISTRACION, Publicar);
            Assert.AreEqual(200, r.Estado, r.Motivo);
            A.CallTo(() => repo.PropagarNif("1", "99001", A<IEnumerable<string>>.That.IsSameSequenceAs(new[] { "1" }), "B12345678", "NUEVAVISION\\Carlos"))
                .MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public async Task Servicio_MismoContacto_200SinEscribir()
        {
            var r = await Servicio().Cambiar("1", "99001", Contacto("0"), ensayo: false, ADMINISTRACION, Publicar);

            Assert.AreEqual(200, r.Estado);
            Assert.IsFalse(r.Datos.HayCambios);
            Assert.IsFalse(r.Datos.Cambiado);
            StringAssert.Contains(r.Datos.Mensaje, "no hay nada que cambiar");
            A.CallTo(() => repo.Guardar(A<string>._, A<string>._, A<IEnumerable<string>>._, A<string>._, A<string>._, A<string>._, A<string>._, A<string>._))
                .MustNotHaveHappened();
            Assert.AreEqual(0, publicados.Count);
        }

        [TestMethod]
        public async Task Servicio_Vendedor_403SinLeerNada()
        {
            var r = await Servicio().Cambiar("1", "99001", Contacto("1"), ensayo: true, VENDEDOR, Publicar);

            Assert.AreEqual(403, r.Estado);
            Assert.AreEqual(ReglaDireccionFacturacion.MOTIVO_SIN_PERMISO, r.Motivo);
            A.CallTo(() => repo.LeerFichas(A<string>._, A<string>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task Servicio_ClienteQueNoExiste_404()
        {
            var r = await Servicio().Cambiar("1", "99999", Contacto("0"), ensayo: true, ADMINISTRACION, Publicar);
            Assert.AreEqual(404, r.Estado);
        }

        [TestMethod]
        public async Task Servicio_FallaOdoo_QuedaCambiadoConAviso()
        {
            var r = await Servicio().Cambiar("1", "99001", Contacto("1"), ensayo: false, ADMINISTRACION, (e, c) => throw new Exception("Odoo caído"));

            Assert.AreEqual(200, r.Estado);
            Assert.IsTrue(r.Datos.Cambiado);
            StringAssert.Contains(r.Datos.Avisos.Single(), "no se ha podido mandar a Odoo");
        }

        [TestMethod]
        public async Task Servicio_ElContactoDesapareceAlEscribir_409()
        {
            A.CallTo(() => repo.Guardar(A<string>._, A<string>._, A<IEnumerable<string>>._, A<string>._, A<string>._, A<string>._, A<string>._, A<string>._))
                .Throws(new InvalidOperationException("El contacto 1 del cliente 99001 ya no existe. Recargue y vuelva a intentarlo."));

            var r = await Servicio().Cambiar("1", "99001", Contacto("1"), ensayo: false, ADMINISTRACION, Publicar);

            Assert.AreEqual(409, r.Estado);
            Assert.AreEqual(0, publicados.Count);
        }

        // ---------- Controlador ----------

        private ClientesController Controlador(ClaimsPrincipal usuario) => new ClientesController(A.Fake<IGestorClientes>(), A.Fake<IServicioVendedores>())
        {
            RepositorioDireccionFacturacion = repo,
            PublicarCliente = Publicar,
            User = usuario
        };

        private static HttpStatusCode Estado(IHttpActionResult r)
        {
            if (r is OkNegotiatedContentResult<ResultadoDireccionFacturacionDTO>)
            {
                return HttpStatusCode.OK;
            }
            return (HttpStatusCode)r.GetType().GetProperty("StatusCode").GetValue(r);
        }

        [TestMethod]
        public async Task Controlador_Vendedor_403()
        {
            IHttpActionResult r = await Controlador(VENDEDOR).PostDireccionFacturacion("1", "99001", Contacto("1"));
            Assert.AreEqual(HttpStatusCode.Forbidden, Estado(r));
        }

        [TestMethod]
        public async Task Controlador_PorDefectoEsEnsayo()
        {
            IHttpActionResult r = await Controlador(ADMINISTRACION).PostDireccionFacturacion("1", "99001", Contacto("1"));

            var ok = r as OkNegotiatedContentResult<ResultadoDireccionFacturacionDTO>;
            Assert.IsNotNull(ok);
            Assert.IsTrue(ok.Content.Ensayo);
            A.CallTo(() => repo.Guardar(A<string>._, A<string>._, A<IEnumerable<string>>._, A<string>._, A<string>._, A<string>._, A<string>._, A<string>._))
                .MustNotHaveHappened();
        }

        [TestMethod]
        public async Task Controlador_DeVerdad_Intercambia()
        {
            IHttpActionResult r = await Controlador(ADMINISTRACION).PostDireccionFacturacion("1", "99001", Contacto("1"), ensayo: false);

            Assert.IsTrue(((OkNegotiatedContentResult<ResultadoDireccionFacturacionDTO>)r).Content.Cambiado);
            A.CallTo(() => repo.Guardar("1", "99001", A<IEnumerable<string>>._, "1", "0", A<string>._, A<string>._, A<string>._)).MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public async Task Controlador_MismoContacto_200()
        {
            IHttpActionResult r = await Controlador(ADMINISTRACION).PostDireccionFacturacion("1", "99001", Contacto("0"), ensayo: false);
            Assert.IsFalse(((OkNegotiatedContentResult<ResultadoDireccionFacturacionDTO>)r).Content.HayCambios);
        }

        [TestMethod]
        public async Task Controlador_ContactoQueNoExiste_404()
        {
            IHttpActionResult r = await Controlador(ADMINISTRACION).PostDireccionFacturacion("1", "99001", Contacto("7"), ensayo: false);
            Assert.AreEqual(HttpStatusCode.NotFound, Estado(r));
        }

        [TestMethod]
        public void Controlador_PuedeCambiar_SegunElUsuario()
        {
            var admin = (OkNegotiatedContentResult<PermisoDireccionFacturacionDTO>)Controlador(ADMINISTRACION).GetPuedeCambiarDireccionFacturacion();
            Assert.IsTrue(admin.Content.PuedeCambiar);
            Assert.IsNull(admin.Content.Motivo);

            var vendedor = (OkNegotiatedContentResult<PermisoDireccionFacturacionDTO>)Controlador(VENDEDOR).GetPuedeCambiarDireccionFacturacion();
            Assert.IsFalse(vendedor.Content.PuedeCambiar);
            StringAssert.Contains(vendedor.Content.Motivo, "Administración");
        }
    }
}
