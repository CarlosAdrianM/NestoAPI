using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Controllers;
using NestoAPI.Infraestructure.Calidad.Almacen;
using System;
using System.Data;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Principal;
using System.Web.Http.Results;

namespace NestoAPI.Tests.Controllers
{
    /// <summary>NestoAPI#914 (30/11/26): GET api/Calidad/Almacen/LecturasDeMas y POST …/Medir (Dirección e Informática).</summary>
    [TestClass]
    public class CalidadAlmacenLecturasDeMasControllerTests
    {
        private static readonly DateTime HOY = new DateTime(2026, 11, 30);
        private IServicioLecturasDeMas servicio;
        private IProgramadorLecturasDeMas programador;
        private DateTime ahora;

        [TestInitialize]
        public void Preparar()
        {
            servicio = A.Fake<IServicioLecturasDeMas>();
            A.CallTo(() => servicio.Consultar(A<string>._, A<DateTime>._, A<DateTime>._)).Returns(new LecturasDeMasMedidasDTO());
            programador = A.Fake<IProgramadorLecturasDeMas>();
            A.CallTo(() => programador.Programar(A<DateTime>._, A<string>._, A<DateTime>._, A<DateTime>._, A<string>._)).Returns("77");
            A.CallTo(() => programador.Encolar(A<string>._, A<DateTime>._, A<DateTime>._, A<string>._)).Returns("78");
            ahora = new DateTime(2026, 11, 30, 11, 0, 0); // lunes, en horario
        }

        private CalidadAlmacenController Controller(params string[] roles) =>
            new CalidadAlmacenController(() => A.Fake<IServicioCalidadAlmacen>(), () => HOY, () => servicio, programador, () => ahora)
            {
                User = new GenericPrincipal(new GenericIdentity(@"NUEVAVISION\Carlos", "Bearer"), roles),
                Request = new HttpRequestMessage()
            };

        [DataTestMethod]
        [DataRow("Almacén")]
        [DataRow("Administración")]
        public void SinGrupo_403DeUstedEnLosDos(string rol)
        {
            var get = (NegotiatedContentResult<string>)Controller(rol).GetLecturasDeMas();
            var post = (NegotiatedContentResult<string>)Controller(rol).PostMedirLecturasDeMas();

            Assert.AreEqual(HttpStatusCode.Forbidden, get.StatusCode);
            Assert.AreEqual(HttpStatusCode.Forbidden, post.StatusCode);
            Assert.AreEqual(CalidadAlmacenController.MENSAJE_SIN_PERMISO_LECTURAS_DE_MAS, post.Content);
            A.CallTo(() => programador.Programar(A<DateTime>._, A<string>._, A<DateTime>._, A<DateTime>._, A<string>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public void Get_SinFechas_DesdeEl1DeOctubreHastaManana()
        {
            Assert.IsInstanceOfType(Controller("Informática").GetLecturasDeMas(), typeof(OkNegotiatedContentResult<LecturasDeMasMedidasDTO>));
            A.CallTo(() => servicio.Consultar("1", new DateTime(2026, 10, 1), new DateTime(2026, 12, 1))).MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public void Get_SiFalla_503DeUsted()
        {
            A.CallTo(() => servicio.Consultar(A<string>._, A<DateTime>._, A<DateTime>._)).Throws(new InvalidOperationException("caída"));

            var r = (NegotiatedContentResult<string>)Controller("Dirección").GetLecturasDeMas();

            Assert.AreEqual(HttpStatusCode.ServiceUnavailable, r.StatusCode);
        }

        [TestMethod]
        public void Medir_EnHorario_SeProgramaParaLas22DeHoy()
        {
            var r = (NegotiatedContentResult<LanzamientoLecturasDeMasDTO>)Controller("Dirección").PostMedirLecturasDeMas(desde: new DateTime(2026, 10, 1));

            Assert.AreEqual(HttpStatusCode.Accepted, r.StatusCode);
            Assert.AreEqual("77", r.Content.JobId);
            Assert.AreEqual(new DateTime(2026, 11, 30, 22, 0, 0), r.Content.Programado);
            StringAssert.Contains(r.Content.Mensaje, "22:00");
            A.CallTo(() => programador.Programar(new DateTime(2026, 11, 30, 22, 0, 0), "1", new DateTime(2026, 10, 1), new DateTime(2026, 12, 1), @"NUEVAVISION\Carlos"))
                .MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public void Medir_DeNoche_SeEncolaYa()
        {
            ahora = new DateTime(2026, 11, 30, 23, 0, 0);

            var r = (NegotiatedContentResult<LanzamientoLecturasDeMasDTO>)Controller("Dirección").PostMedirLecturasDeMas();

            Assert.AreEqual("78", r.Content.JobId);
        }

        [TestMethod]
        public void Medir_ConCuando_FueraDeHorario()
        {
            var r = (NegotiatedContentResult<LanzamientoLecturasDeMasDTO>)Controller("Dirección").PostMedirLecturasDeMas(cuando: new DateTime(2026, 11, 30, 23, 30, 0));

            Assert.AreEqual(new DateTime(2026, 11, 30, 23, 30, 0), r.Content.Programado);
        }

        [TestMethod]
        public void Medir_CuandoMalo_400()
        {
            Assert.IsInstanceOfType(Controller("Dirección").PostMedirLecturasDeMas(cuando: new DateTime(2026, 11, 30, 12, 0, 0)), typeof(BadRequestErrorMessageResult), "En horario");
            Assert.IsInstanceOfType(Controller("Dirección").PostMedirLecturasDeMas(cuando: new DateTime(2026, 11, 29, 23, 0, 0)), typeof(BadRequestErrorMessageResult), "Pasado");
            Assert.IsInstanceOfType(Controller("Dirección").PostMedirLecturasDeMas(cuando: new DateTime(2026, 12, 20, 23, 0, 0)), typeof(BadRequestErrorMessageResult), "Lejos");
            Assert.IsInstanceOfType(Controller("Dirección").PostMedirLecturasDeMas(desde: new DateTime(2026, 12, 2)), typeof(BadRequestErrorMessageResult), "Desde después de hasta");
        }

        // ============================================================ Lectores con resultados simulados

        [TestMethod]
        public void LeerLecturasDeMas_LasUnidadesDelDetalle()
        {
            var ds = new DataSet();
            DataTable eventos = ds.Tables.Add();
            eventos.Columns.Add("Usuario", typeof(string));
            eventos.Columns.Add("Detalle", typeof(string));
            eventos.Rows.Add("Andre", "{\"Tipo\":\"PICK\",\"Unidades\":2,\"LoHabiaCogido\":\"Pedro\"}");
            eventos.Rows.Add("Pedro", "{\"Unidades\":"); // recortado: cuenta 1
            DataTable primera = ds.Tables.Add();
            primera.Columns.Add("Fecha", typeof(DateTime));
            primera.Rows.Add(new DateTime(2026, 11, 30, 10, 0, 0));
            var lectura = new LecturaCalidadAlmacen();

            using (DataTableReader r = ds.CreateDataReader())
            {
                LectorCalidadAlmacenSql.LeerLecturasDeMas(r, lectura);
            }

            Assert.AreEqual(2, lectura.LecturasDeMas[0].Unidades);
            Assert.AreEqual("Pedro", lectura.LecturasDeMas[0].LoHabiaCogido);
            Assert.AreEqual(1, lectura.LecturasDeMas[1].Unidades);
            Assert.AreEqual(new DateTime(2026, 11, 30, 10, 0, 0), lectura.PrimeraLecturaDeMas);
        }

        [TestMethod]
        public void LeerTandaMedicion_LosCuatroResultados()
        {
            var ds = new DataSet();
            DataTable s = ds.Tables.Add();
            foreach (string c in new[] { "Tipo", "Numero", "Producto", "Descripcion", "Cogidas", "Faltas", "Esperado", "Servido", "AlLeer", "Fecha" })
            {
                s.Columns.Add(c, c == "Fecha" ? typeof(DateTime) : c == "Tipo" || c == "Producto" || c == "Descripcion" ? typeof(string) : typeof(int));
            }
            s.Rows.Add("PICK", 100100, "A", "VIALES", 3, 0, 2, DBNull.Value, DBNull.Value, new DateTime(2026, 11, 12));
            DataTable l = ds.Tables.Add();
            foreach (string c in new[] { "Tipo", "Numero", "Producto", "Usuario", "Dispositivo", "Cantidad", "FechaEscaneo", "FechaRegistro" })
            {
                l.Columns.Add(c, c.StartsWith("Fecha") ? typeof(DateTime) : c == "Numero" || c == "Cantidad" ? typeof(int) : typeof(string));
            }
            l.Rows.Add("PICK", 100100, "A", "Pedro", "PDA-1", 2, new DateTime(2026, 11, 12, 9, 0, 0), new DateTime(2026, 11, 12, 9, 0, 1));
            DataTable p = ds.Tables.Add();
            p.Columns.Add("Picking", typeof(int)); p.Columns.Add("Producto", typeof(string)); p.Columns.Add("Metidas", typeof(int)); p.Columns.Add("Faltas", typeof(int));
            p.Rows.Add(100100, "A", 2, 0);
            DataTable d = ds.Tables.Add();
            d.Columns.Add("Traspaso", typeof(int)); d.Columns.Add("Producto", typeof(string)); d.Columns.Add("Diferencia", typeof(int)); d.Columns.Add("Resolucion", typeof(string));
            d.Rows.Add(81200, "B", 1, DBNull.Value);
            var lectura = new LecturaMedicionLecturasDeMas();

            using (DataTableReader r = ds.CreateDataReader())
            {
                LectorLecturasDeMasSql.LeerTanda(r, true, lectura);
            }

            Assert.AreEqual(2, lectura.Sospechosos.Single().Esperado);
            Assert.IsNull(lectura.Sospechosos.Single().EsperadoAlLeer);
            Assert.AreEqual("PDA-1", lectura.Lecturas.Single().Dispositivo);
            Assert.AreEqual(2, lectura.Packing.Single().Metidas);
            Assert.AreEqual(1, lectura.Diferencias.Single().Diferencia);
        }

        [TestMethod]
        public void LoteMedicion_SinLasColumnasOpcionales_SinTotalParadaNiDiferencias()
        {
            string lote = LectorLecturasDeMasSql.Lote(false, false);

            StringAssert.Contains(lote, "CAST(NULL AS int) AS EsperadoAlLeer");
            Assert.IsFalse(lote.Contains("DiferenciasReposiciones"));
            StringAssert.Contains(lote, "WITH (NOLOCK)");
            StringAssert.Contains(lote, "READ UNCOMMITTED");
            StringAssert.Contains(LectorLecturasDeMasSql.Lote(true, true), "dbo.DiferenciasReposiciones");
        }
    }
}
