using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Controllers;
using NestoAPI.Infraestructure.Proyectos;
using NestoAPI.Models.Proyectos;
using NestoAPI.Tests.Infrastructure.Proyectos;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Security.Claims;
using System.Security.Principal;
using System.Threading.Tasks;
using System.Web.Http;
using System.Web.Http.Results;

namespace NestoAPI.Tests.Controllers
{
    /// <summary>NestoAPI#901: api/Proyectos (permisos y códigos de estado).</summary>
    [TestClass]
    public class ProyectosControllerTests
    {
        private RepositorioProyectosFalso repositorio;

        [TestInitialize]
        public void Preparar()
        {
            repositorio = new RepositorioProyectosFalso();
        }

        private ProyectosController Controlador(params string[] roles) => Controlador(new GenericPrincipal(new GenericIdentity(@"NUEVAVISION\Carlos", "Bearer"), roles));

        private ProyectosController Controlador(IPrincipal usuario) =>
            new ProyectosController(new ServicioProyectos(repositorio, () => new DateTime(2026, 11, 25)))
            {
                User = usuario,
                Request = new HttpRequestMessage(),
                Configuration = new HttpConfiguration()
            };

        private static HttpStatusCode Estado(IHttpActionResult resultado) =>
            resultado.ExecuteAsync(System.Threading.CancellationToken.None).Result.StatusCode;

        private static T Cuerpo<T>(IHttpActionResult resultado) =>
            resultado.ExecuteAsync(System.Threading.CancellationToken.None).Result.Content.ReadAsAsync<T>().Result;

        [TestMethod]
        public void Controlador_PideToken()
        {
            Assert.IsNotNull(typeof(ProyectosController).GetCustomAttribute<AuthorizeAttribute>());
        }

        [DataTestMethod]
        [DataRow("Administración")]
        [DataRow("Dirección")]
        [DataRow("Informática")]
        public async Task Grupos_PuedenVer(string grupo)
        {
            Assert.AreEqual(HttpStatusCode.OK, Estado(await Controlador(grupo).GetProyectos()));
        }

        [TestMethod]
        public async Task OtroGrupo_403EnTodo()
        {
            ProyectosController c = Controlador("Almacén");
            Assert.AreEqual(HttpStatusCode.Forbidden, Estado(await c.GetProyectos()));
            Assert.AreEqual(HttpStatusCode.Forbidden, Estado(await c.GetProyecto(1)));
            Assert.AreEqual(HttpStatusCode.Forbidden, Estado(await c.PostProyecto(new ProyectoDTO())));
            Assert.AreEqual(HttpStatusCode.Forbidden, Estado(await c.PutProyecto(1, new ProyectoDTO())));
            Assert.AreEqual(HttpStatusCode.Forbidden, Estado(await c.PostCerrar(1)));
            Assert.AreEqual(HttpStatusCode.Forbidden, Estado(await c.DeleteProyecto(1)));
            Assert.AreEqual(HttpStatusCode.Forbidden, Estado(await c.GetApuntesPorImputar()));
            Assert.AreEqual(HttpStatusCode.Forbidden, Estado(await c.GetImputacionesApunte(1)));
            Assert.AreEqual(HttpStatusCode.Forbidden, Estado(await c.PutImputacionesApunte(1, new PeticionImputacionesApunteDTO())));
            Assert.AreEqual(HttpStatusCode.Forbidden, Estado(await c.GetCuentaExplotacion(1)));
            Assert.AreEqual(HttpStatusCode.Forbidden, Estado(await c.GetCuentaExplotacionExcel(1)));
            Assert.AreEqual(HttpStatusCode.Forbidden, Estado(await c.GetComparativa("1")));
        }

        [TestMethod]
        public async Task ClienteDeLaTienda_403AunqueTengaElGrupo()
        {
            var identidad = new ClaimsIdentity(new[] { new Claim(ClaimTypes.Name, "cliente@x.es"), new Claim("cliente", "15191"), new Claim(ClaimTypes.Role, "Dirección") }, "Bearer");
            Assert.AreEqual(HttpStatusCode.Forbidden, Estado(await Controlador(new ClaimsPrincipal(identidad)).GetProyectos()));
        }

        [TestMethod]
        public async Task Reabrir_SoloDireccion()
        {
            FilaProyecto p = repositorio.Proyecto("IMPE0210-2025-1", ReglasProyectos.ESTADO_CERRADO);
            IHttpActionResult administracion = await Controlador("Administración").PostReabrir(p.Id);
            Assert.AreEqual(HttpStatusCode.Forbidden, Estado(administracion));
            Assert.AreEqual(ProyectosController.MENSAJE_SOLO_DIRECCION, Cuerpo<RespuestaErrorProyectoDTO>(administracion).Message);
            Assert.AreEqual(HttpStatusCode.OK, Estado(await Controlador("Dirección").PostReabrir(p.Id)));
            Assert.AreEqual(ReglasProyectos.ESTADO_ABIERTO, repositorio.Proyectos.Single().Estado);
        }

        [TestMethod]
        public async Task SinTablas_503()
        {
            repositorio.HayTablas = false;
            IHttpActionResult r = await Controlador("Dirección").GetProyectos();
            Assert.AreEqual(HttpStatusCode.ServiceUnavailable, Estado(r));
            Assert.AreEqual("SIN_TABLA", Cuerpo<RespuestaErrorProyectoDTO>(r).Codigo);
        }

        [TestMethod]
        public async Task Post_Crea201_DatosMalos400_Repetido409()
        {
            ProyectosController c = Controlador("Administración");
            var dto = new ProyectoDTO { Codigo = "IMPE0210-2026-1", Nombre = "Primera", Tipo = "CursoSEPE", FechaDesde = new DateTime(2026, 2, 1) };
            IHttpActionResult creado = await c.PostProyecto(dto);
            Assert.AreEqual(HttpStatusCode.Created, Estado(creado));
            Assert.AreEqual("IMPE0210-2026-1", Cuerpo<ProyectoDTO>(creado).Codigo);
            Assert.AreEqual(HttpStatusCode.Conflict, Estado(await c.PostProyecto(dto)));
            Assert.AreEqual(HttpStatusCode.BadRequest, Estado(await c.PostProyecto(new ProyectoDTO { Codigo = "X" })));
            Assert.AreEqual(HttpStatusCode.BadRequest, Estado(await c.PostProyecto(null)));
        }

        [TestMethod]
        public async Task Get_NoExiste404()
        {
            Assert.AreEqual(HttpStatusCode.NotFound, Estado(await Controlador("Dirección").GetProyecto(42)));
            Assert.AreEqual(HttpStatusCode.NotFound, Estado(await Controlador("Dirección").GetCuentaExplotacion(42)));
            Assert.AreEqual(HttpStatusCode.NotFound, Estado(await Controlador("Dirección").GetImputacionesApunte(42)));
        }

        [TestMethod]
        public async Task Put_Cerrado409_Delete204YConImputaciones409()
        {
            FilaProyecto cerrado = repositorio.Proyecto("CERRADO", ReglasProyectos.ESTADO_CERRADO);
            FilaProyecto con = repositorio.Proyecto("CON");
            FilaProyecto sin = repositorio.Proyecto("SIN");
            repositorio.Imputar(con, repositorio.Apunte(1, "6230000", 100, 0), 10);
            ProyectosController c = Controlador("Informática");

            IHttpActionResult put = await c.PutProyecto(cerrado.Id, new ProyectoDTO { Codigo = "CERRADO", Nombre = "X", Tipo = "Otro", FechaDesde = new DateTime(2026, 1, 1) });
            Assert.AreEqual(HttpStatusCode.Conflict, Estado(put));
            Assert.AreEqual("PROYECTO_CERRADO", Cuerpo<RespuestaErrorProyectoDTO>(put).Codigo);
            Assert.AreEqual(HttpStatusCode.Conflict, Estado(await c.DeleteProyecto(con.Id)));
            Assert.AreEqual(HttpStatusCode.NoContent, Estado(await c.DeleteProyecto(sin.Id)));
        }

        [TestMethod]
        public async Task PutImputaciones_ApunteCambiado409_PasaDelApunte400_Bien200()
        {
            FilaProyecto p = repositorio.Proyecto("IMPE0210-2026-1");
            repositorio.Apunte(555, "6230000", 120, 0);
            ProyectosController c = Controlador("Administración");

            IHttpActionResult cambiado = await c.PutImputacionesApunte(555, new PeticionImputacionesApunteDTO
            {
                ImporteApunte = 100,
                Imputaciones = new List<ImputacionPedidaDTO> { new ImputacionPedidaDTO { ProyectoId = p.Id, Importe = 50 } }
            });
            Assert.AreEqual(HttpStatusCode.Conflict, Estado(cambiado));
            Assert.AreEqual("APUNTE_CAMBIADO", Cuerpo<RespuestaErrorProyectoDTO>(cambiado).Codigo);

            Assert.AreEqual(HttpStatusCode.BadRequest, Estado(await c.PutImputacionesApunte(555, new PeticionImputacionesApunteDTO
            {
                Imputaciones = new List<ImputacionPedidaDTO> { new ImputacionPedidaDTO { ProyectoId = p.Id, Importe = 130 } }
            })));
            Assert.AreEqual(HttpStatusCode.Conflict, Estado(await c.PutImputacionesApunte(999, new PeticionImputacionesApunteDTO
            {
                Imputaciones = new List<ImputacionPedidaDTO> { new ImputacionPedidaDTO { ProyectoId = p.Id, Importe = 10 } }
            })));

            IHttpActionResult bien = await c.PutImputacionesApunte(555, new PeticionImputacionesApunteDTO
            {
                ImporteApunte = 120,
                Imputaciones = new List<ImputacionPedidaDTO> { new ImputacionPedidaDTO { ProyectoId = p.Id, Importe = 120 } }
            });
            Assert.AreEqual(HttpStatusCode.OK, Estado(bien));
            Assert.IsTrue(Cuerpo<ImputacionesApunteDTO>(bien).Cambiado);
        }

        [TestMethod]
        public async Task ApuntesPorImputar_CuentaMala400()
        {
            Assert.AreEqual(HttpStatusCode.BadRequest, Estado(await Controlador("Dirección").GetApuntesPorImputar(cuenta: "430")));
            Assert.AreEqual(HttpStatusCode.OK, Estado(await Controlador("Dirección").GetApuntesPorImputar(cuenta: "623")));
        }

        [TestMethod]
        public async Task Excel_DevuelveElFichero()
        {
            FilaProyecto p = repositorio.Proyecto("IMPE0210-2026-1");
            HttpResponseMessage respuesta = await (await Controlador("Dirección").GetCuentaExplotacionExcel(p.Id)).ExecuteAsync(System.Threading.CancellationToken.None);
            Assert.AreEqual(HttpStatusCode.OK, respuesta.StatusCode);
            Assert.AreEqual(GeneradorExcelCuentaExplotacionProyecto.CONTENT_TYPE, respuesta.Content.Headers.ContentType.MediaType);
            Assert.AreEqual("CuentaExplotacion_IMPE0210-2026-1.xlsx", respuesta.Content.Headers.ContentDisposition.FileName);
        }

        [TestMethod]
        public async Task Ejecuciones_Permisos403_ClienteTienda403_SinScript503()
        {
            FilaProyecto p = repositorio.Proyecto("IMPP0108-9545");
            ProyectosController almacen = Controlador("Almacén");
            Assert.AreEqual(HttpStatusCode.Forbidden, Estado(await almacen.GetEjecuciones(p.Id)));
            Assert.AreEqual(HttpStatusCode.Forbidden, Estado(await almacen.PostEjecucion(p.Id, new PeticionEjecucionProyectoDTO())));
            Assert.AreEqual(HttpStatusCode.Forbidden, Estado(await almacen.PostAdoptarEjecucion(p.Id, new PeticionAdoptarEjecucionDTO())));
            var identidad = new ClaimsIdentity(new[] { new Claim(ClaimTypes.Name, "cliente@x.es"), new Claim("cliente", "15191"), new Claim(ClaimTypes.Role, "Dirección") }, "Bearer");
            Assert.AreEqual(HttpStatusCode.Forbidden, Estado(await Controlador(new ClaimsPrincipal(identidad)).GetEjecuciones(p.Id)));

            repositorio.HayEjecuciones = false;
            IHttpActionResult sin = await Controlador("Administración").GetEjecuciones(p.Id);
            Assert.AreEqual(HttpStatusCode.ServiceUnavailable, Estado(sin));
            Assert.AreEqual("SIN_TABLA", Cuerpo<RespuestaErrorProyectoDTO>(sin).Codigo);
            Assert.AreEqual(HttpStatusCode.OK, Estado(await Controlador("Administración").GetProyecto(p.Id)));
        }

        [TestMethod]
        public async Task Ejecuciones_SinPresupuesto409_Ensayo200()
        {
            FilaProyecto p = repositorio.Proyecto("IMPP0108-9545");
            ProyectosController c = Controlador("Dirección");
            var peticion = new PeticionEjecucionProyectoDTO { Fecha = new DateTime(2026, 10, 31), Horas = 20 };
            IHttpActionResult sinPresupuesto = await c.PostEjecucion(p.Id, peticion);
            Assert.AreEqual(HttpStatusCode.Conflict, Estado(sinPresupuesto));
            Assert.AreEqual("SIN_PRESUPUESTO_U_HORAS", Cuerpo<RespuestaErrorProyectoDTO>(sinPresupuesto).Codigo);
            p.PresupuestoIngresos = 45954M;
            p.HorasTotales = 360;
            IHttpActionResult ensayo = await c.PostEjecucion(p.Id, peticion);
            Assert.AreEqual(HttpStatusCode.OK, Estado(ensayo));
            Assert.AreEqual(2553.00M, Cuerpo<ResultadoEjecucionProyectoDTO>(ensayo).Importe);
            Assert.AreEqual(HttpStatusCode.OK, Estado(await c.GetEjecuciones(p.Id)));
            Assert.AreEqual(HttpStatusCode.NotFound, Estado(await c.GetEjecuciones(99)));
        }

        [TestMethod]
        public async Task Concesion_Permisos403_ClienteTienda403_SinScript503()
        {
            FilaProyecto p = repositorio.Proyecto("IMPE0210-9547", producto: "IMPE0210");
            ProyectosController almacen = Controlador("Almacén");
            Assert.AreEqual(HttpStatusCode.Forbidden, Estado(await almacen.GetConcesion(p.Id)));
            Assert.AreEqual(HttpStatusCode.Forbidden, Estado(await almacen.PostConcesion(p.Id, new PeticionConcesionProyectoDTO())));
            Assert.AreEqual(HttpStatusCode.Forbidden, Estado(await almacen.PostAdoptarConcesion(p.Id, new PeticionAdoptarConcesionDTO())));
            var identidad = new ClaimsIdentity(new[] { new Claim(ClaimTypes.Name, "cliente@x.es"), new Claim("cliente", "15191"), new Claim(ClaimTypes.Role, "Dirección") }, "Bearer");
            Assert.AreEqual(HttpStatusCode.Forbidden, Estado(await Controlador(new ClaimsPrincipal(identidad)).PostConcesion(p.Id, new PeticionConcesionProyectoDTO())));

            repositorio.HayConcesiones = false;
            IHttpActionResult sin = await Controlador("Administración").PostConcesion(p.Id, new PeticionConcesionProyectoDTO { Expediente = "2026/9547" });
            Assert.AreEqual(HttpStatusCode.ServiceUnavailable, Estado(sin));
            RespuestaErrorProyectoDTO cuerpo = Cuerpo<RespuestaErrorProyectoDTO>(sin);
            Assert.AreEqual("SIN_TABLA", cuerpo.Codigo);
            StringAssert.Contains(cuerpo.Message, "Issue901c_ProyectosConcesiones.sql");
            Assert.AreEqual(HttpStatusCode.OK, Estado(await Controlador("Administración").GetProyecto(p.Id)));
        }

        [TestMethod]
        public async Task Concesion_Ensayo200_Validaciones400_Repetida409_404()
        {
            FilaProyecto p = repositorio.Proyecto("IMPE0210-9547", producto: "IMPE0210");
            ProyectosController c = Controlador("Administración");
            var peticion = new PeticionConcesionProyectoDTO { Expediente = "2026/9547", Fecha = new DateTime(2026, 11, 20), Importe = 81315M, HorasTotales = 650 };

            IHttpActionResult ensayo = await c.PostConcesion(p.Id, peticion);
            Assert.AreEqual(HttpStatusCode.OK, Estado(ensayo));
            ResultadoConcesionProyectoDTO r = Cuerpo<ResultadoConcesionProyectoDTO>(ensayo);
            Assert.IsTrue(r.Ensayo);
            Assert.AreEqual("47080001", r.CuentaDebe);
            Assert.AreEqual("52200000", r.CuentaHaber);
            Assert.AreEqual(2, r.Lineas.Count);

            IHttpActionResult sinExpediente = await c.PostConcesion(p.Id, new PeticionConcesionProyectoDTO { Fecha = new DateTime(2026, 11, 20), Importe = 1 });
            Assert.AreEqual(HttpStatusCode.BadRequest, Estado(sinExpediente));
            Assert.AreEqual("EXPEDIENTE_NO_VALIDO", Cuerpo<RespuestaErrorProyectoDTO>(sinExpediente).Codigo);

            repositorio.Concesiones.Add(new FilaConcesion { Id = 1, ProyectoId = p.Id, Empresa = "1", Expediente = "2026/9547", Importe = 80000M, Asiento = 1 });
            IHttpActionResult otra = await c.PostConcesion(p.Id, peticion);
            Assert.AreEqual(HttpStatusCode.Conflict, Estado(otra));
            Assert.AreEqual("CONCESION_YA_REGISTRADA", Cuerpo<RespuestaErrorProyectoDTO>(otra).Codigo);

            Assert.AreEqual(HttpStatusCode.OK, Estado(await c.GetConcesion(p.Id)));
            Assert.AreEqual(HttpStatusCode.NotFound, Estado(await c.GetConcesion(99)));
            Assert.AreEqual(HttpStatusCode.NotFound, Estado(await c.PostConcesion(99, peticion)));
        }

        [TestMethod]
        public async Task Concesion_AMano409_LlevaElNumeroDeOrdenComoDato_YLosDemasErroresNo()
        {
            // 03/12/26: Nesto sacaba el nº de orden del texto con una expresión regular; ahora va en NumeroOrdenApunte.
            FilaProyecto p = repositorio.Proyecto("IMPE0210-9547", producto: "IMPE0210");
            FilaApunteContable aMano = repositorio.Apunte(7100001, "47080001", 81315.00M, 0, "1", new DateTime(2026, 7, 15));
            aMano.Documento = "MPE0210";
            aMano.Asiento = 1100001;
            ProyectosController c = Controlador("Administración");
            var peticion = new PeticionConcesionProyectoDTO { Expediente = "2026/9547", Fecha = new DateTime(2026, 11, 20), Importe = 81315M, HorasTotales = 650 };

            IHttpActionResult aManoSinAdoptar = await c.PostConcesion(p.Id, peticion);

            Assert.AreEqual(HttpStatusCode.Conflict, Estado(aManoSinAdoptar));
            RespuestaErrorProyectoDTO cuerpo = Cuerpo<RespuestaErrorProyectoDTO>(aManoSinAdoptar);
            Assert.AreEqual("CONCESION_A_MANO", cuerpo.Codigo);
            Assert.AreEqual(7100001, cuerpo.NumeroOrdenApunte);
            StringAssert.Contains(cuerpo.Message, "nº de orden 7100001", "el texto sigue igual para quien no lea el campo");
            StringAssert.Contains(Newtonsoft.Json.JsonConvert.SerializeObject(cuerpo), "\"NumeroOrdenApunte\":7100001");

            IHttpActionResult sinExpediente = await c.PostConcesion(p.Id, new PeticionConcesionProyectoDTO { Fecha = new DateTime(2026, 11, 20), Importe = 1 });
            RespuestaErrorProyectoDTO otro = Cuerpo<RespuestaErrorProyectoDTO>(sinExpediente);
            Assert.IsNull(otro.NumeroOrdenApunte);
            Assert.IsFalse(Newtonsoft.Json.JsonConvert.SerializeObject(otro).Contains("NumeroOrdenApunte"), "en los demás errores ni aparece");
        }

        // ---------------------------------------------------------------- Corte 2c: coste de la profesora

        private FilaProyecto CursoConNomina()
        {
            FilaProyecto p = repositorio.Proyecto("IMPP0108-9545", producto: "IMPP0108", desde: new DateTime(2026, 9, 1));
            p.Profesora = "Eva";
            repositorio.Ejecuciones.Add(new FilaEjecucion { Id = 1, ProyectoId = p.Id, Empresa = "1", Fecha = new DateTime(2026, 10, 31), Horas = 20, Importe = 2553M });
            repositorio.ApunteNomina(7154634, "64000000", 6074.82M, "Haberes del Personal (Alcobendas)");
            repositorio.ApunteNomina(7154646, "64000000", 1082.01M, "Prorrata Mes s (Alcobendas)");
            repositorio.ApunteNomina(7154636, "64200000", 761.30M, "Coste SS empresa (Alcobendas)");
            return p;
        }

        private static PeticionCosteProfesoraDTO NominaOctubre() => new PeticionCosteProfesoraDTO
        {
            Mes = new DateTime(2026, 10, 1),
            CosteCargoEmpresa = 2153.51M,
            CosteSSEmpresa = 587.41M,
            Prorrata = 261.02M,
            HorasTrabajadas = 143
        };

        [TestMethod]
        public async Task CostesProfesora_Permisos403_ClienteTienda403_SinScript503()
        {
            FilaProyecto p = CursoConNomina();
            ProyectosController almacen = Controlador("Almacén");
            Assert.AreEqual(HttpStatusCode.Forbidden, Estado(await almacen.GetCostesProfesora(p.Id)));
            Assert.AreEqual(HttpStatusCode.Forbidden, Estado(await almacen.PostCostesProfesora(NominaOctubre())));
            Assert.AreEqual(HttpStatusCode.Forbidden, Estado(await almacen.PostCostesProfesoraProyecto(p.Id, NominaOctubre())));
            var identidad = new ClaimsIdentity(new[] { new Claim(ClaimTypes.Name, "cliente@x.es"), new Claim("cliente", "15191"), new Claim(ClaimTypes.Role, "Dirección") }, "Bearer");
            Assert.AreEqual(HttpStatusCode.Forbidden, Estado(await Controlador(new ClaimsPrincipal(identidad)).PostCostesProfesoraProyecto(p.Id, NominaOctubre())));

            repositorio.HayCostesProfesora = false;
            IHttpActionResult sin = await Controlador("Administración").PostCostesProfesoraProyecto(p.Id, NominaOctubre());
            Assert.AreEqual(HttpStatusCode.ServiceUnavailable, Estado(sin));
            StringAssert.Contains(Cuerpo<RespuestaErrorProyectoDTO>(sin).Message, "Issue901d_ProyectosCostesProfesora.sql");
            Assert.AreEqual(HttpStatusCode.ServiceUnavailable, Estado(await Controlador("Administración").GetCostesProfesora(p.Id)));
            Assert.AreEqual(HttpStatusCode.OK, Estado(await Controlador("Administración").GetProyecto(p.Id)), "Lo demás, igual");
        }

        [TestMethod]
        public async Task CostesProfesora_Ensayo200_Get200_404_Repetido409()
        {
            FilaProyecto p = CursoConNomina();
            ProyectosController c = Controlador("Dirección");

            IHttpActionResult ensayo = await c.PostCostesProfesoraProyecto(p.Id, NominaOctubre());
            Assert.AreEqual(HttpStatusCode.OK, Estado(ensayo));
            ResultadoCosteProfesoraDTO r = Cuerpo<ResultadoCosteProfesoraDTO>(ensayo);
            Assert.IsTrue(r.Ensayo);
            Assert.AreEqual(337.70M, r.Total);
            Assert.AreEqual(0, repositorio.Imputaciones.Count);

            PeticionCosteProfesoraDTO deVerdad = NominaOctubre();
            deVerdad.Ensayo = false;
            deVerdad.Proyectos.Add(new ProyectoCosteProfesoraPedidoDTO { ProyectoId = p.Id, HorasCurso = 20 });
            Assert.AreEqual(HttpStatusCode.OK, Estado(await c.PostCostesProfesora(deVerdad)));
            IHttpActionResult repetido = await c.PostCostesProfesora(deVerdad);
            Assert.AreEqual(HttpStatusCode.Conflict, Estado(repetido));
            Assert.AreEqual("COSTE_YA_IMPUTADO", Cuerpo<RespuestaErrorProyectoDTO>(repetido).Codigo);

            Assert.AreEqual(HttpStatusCode.OK, Estado(await c.GetCostesProfesora(p.Id)));
            Assert.AreEqual(HttpStatusCode.NotFound, Estado(await c.GetCostesProfesora(99)));
            Assert.AreEqual(HttpStatusCode.NotFound, Estado(await c.PostCostesProfesoraProyecto(99, NominaOctubre())));
        }

        [TestMethod]
        public async Task CostesProfesora_Dudosos409_LlevaLosCandidatosComoDato_YLosDemasErroresNo()
        {
            FilaProyecto p = CursoConNomina();
            repositorio.ApunteNomina(7154650, "64000000", 300M, "Haberes del Personal (Alcobendas)");
            ProyectosController c = Controlador("Administración");

            IHttpActionResult dudoso = await c.PostCostesProfesoraProyecto(p.Id, NominaOctubre());

            Assert.AreEqual(HttpStatusCode.Conflict, Estado(dudoso));
            RespuestaErrorProyectoDTO cuerpo = Cuerpo<RespuestaErrorProyectoDTO>(dudoso);
            Assert.AreEqual("APUNTES_NOMINA_DUDOSOS", cuerpo.Codigo);
            CollectionAssert.AreEquivalent(new[] { 7154634, 7154650 }, cuerpo.Candidatos.Select(x => x.NumeroOrden).ToList());

            PeticionCosteProfesoraDTO mal = NominaOctubre();
            mal.HorasTrabajadas = 0;
            RespuestaErrorProyectoDTO otro = Cuerpo<RespuestaErrorProyectoDTO>(await c.PostCostesProfesoraProyecto(p.Id, mal));
            Assert.IsNull(otro.Candidatos);
            Assert.IsFalse(Newtonsoft.Json.JsonConvert.SerializeObject(otro).Contains("Candidatos"));
        }

        [TestMethod]
        public async Task PutProyecto_SinProfesora_NoLaBorra()
        {
            FilaProyecto p = CursoConNomina();
            ProyectosController c = Controlador("Administración");
            var dto = new ProyectoDTO { Codigo = p.Codigo, Nombre = "Otro nombre", Tipo = "CursoSEPE", FechaDesde = p.FechaDesde };

            IHttpActionResult r = await c.PutProyecto(p.Id, dto);

            Assert.AreEqual(HttpStatusCode.OK, Estado(r));
            Assert.AreEqual("Eva", Cuerpo<ProyectoDTO>(r).Profesora);
            dto.Profesora = "Lucía";
            Assert.AreEqual("Lucía", Cuerpo<ProyectoDTO>(await c.PutProyecto(p.Id, dto)).Profesora);
        }

        [TestMethod]
        public async Task Comparativa_SinNada400()
        {
            Assert.AreEqual(HttpStatusCode.BadRequest, Estado(await Controlador("Dirección").GetComparativa()));
        }
    }
}
