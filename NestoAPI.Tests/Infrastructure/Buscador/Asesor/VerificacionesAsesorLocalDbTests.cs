using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Infraestructure.Buscador.Asesor;
using NestoAPI.Tests.Infraestructure;
using System;
using System.Collections.Generic;
using System.Data.SqlClient;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Xml.Linq;

namespace NestoAPI.Tests.Infrastructure.Buscador.Asesor
{
    /// <summary>
    /// Las verificaciones de las dudas y las consultas nuevas del 30/12/26 contra un SQL Server DE VERDAD (LocalDB; sin ella, Inconclusive): el
    /// script dos veces, votar hasta decidirse, el libro, una sola contestación por persona y todo o nada.
    /// </summary>
    [TestClass]
    public class VerificacionesAsesorLocalDbTests
    {
        private const string SERVIDOR = @"Data Source=(localdb)\MSSQLLocalDB;Integrated Security=True;Connect Timeout=30";
        private static string baseDatos;
        private static string baseSinScript;
        private static string motivoSinProbar;
        private static Exception errorAlPreparar;

        [ClassInitialize]
        public static void CrearBase(TestContext contexto)
        {
            string sufijo = Guid.NewGuid().ToString("N").Substring(0, 8);
            try
            {
                baseDatos = "NestoApiTest_AsesorVerif_" + sufijo;
                baseSinScript = "NestoApiTest_AsesorSinVerif_" + sufijo;
                Ejecutar("master", $"CREATE DATABASE [{baseDatos}]");
                Ejecutar("master", $"CREATE DATABASE [{baseSinScript}]");
            }
            catch (Exception ex)
            {
                motivoSinProbar = "Sin LocalDB ((localdb)\\MSSQLLocalDB) no se puede probar contra SQL de verdad: " + ex.Message;
                baseDatos = null;
                return;
            }
            try
            {
                XDocument ssdl = EsquemaDesdeSsdl.Leer();
                foreach (string b in new[] { baseDatos, baseSinScript })
                {
                    Ejecutar(b, EsquemaDesdeSsdl.CrearTabla(ssdl, "Productos"));
                    Ejecutar(b, EsquemaDesdeSsdl.CrearTabla(ssdl, "Modificaciones"));
                    Script(b, "BuscadorAsesor.sql");
                    Script(b, "BuscadorAsesorJuego.sql");
                    Script(b, "BuscadorAsesorGestion.sql");
                }
                Script(baseDatos, "BuscadorAsesorVerificaciones.sql");
                Script(baseDatos, "BuscadorAsesorVerificaciones.sql"); // idempotente
            }
            catch (Exception ex)
            {
                errorAlPreparar = ex;
            }
        }

        [ClassCleanup]
        public static void BorrarBase()
        {
            foreach (string b in new[] { baseDatos, baseSinScript }.Where(x => x != null))
            {
                try
                {
                    Ejecutar("master", $"ALTER DATABASE [{b}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{b}]");
                }
                catch (Exception)
                {
                    // la base temporal se queda: no es un fallo de la prueba
                }
            }
        }

        private static string Cadena(string b) => SERVIDOR + ";Initial Catalog=" + b;

        private static void Ejecutar(string b, string sql)
        {
            using (SqlConnection c = new SqlConnection(Cadena(b)))
            {
                c.Open();
                using (SqlCommand cmd = new SqlCommand(sql, c) { CommandTimeout = 120 })
                {
                    cmd.ExecuteNonQuery();
                }
            }
        }

        private static object Valor(string sql)
        {
            using (SqlConnection c = new SqlConnection(Cadena(baseDatos)))
            {
                c.Open();
                using (SqlCommand cmd = new SqlCommand(sql, c))
                {
                    return cmd.ExecuteScalar();
                }
            }
        }

        private static string RutaScripts()
        {
            DirectoryInfo d = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
            while (d != null && !Directory.Exists(Path.Combine(d.FullName, "Scripts")))
            {
                d = d.Parent;
            }
            return d == null ? null : Path.Combine(d.FullName, "Scripts");
        }

        /// <summary>El script tal cual, por lotes (GO), sin el «USE NV» y sin los GRANT (el usuario de la API no existe aquí).</summary>
        private static void Script(string b, string fichero)
        {
            string texto = File.ReadAllText(Path.Combine(RutaScripts() ?? throw new InvalidOperationException("No se encuentra la carpeta Scripts."), fichero));
            foreach (string lote in Regex.Split(texto, @"^\s*GO\s*$", RegexOptions.Multiline | RegexOptions.IgnoreCase))
            {
                string l = Regex.Replace(lote, @"^\s*USE\s+NV\s*;?\s*$", string.Empty, RegexOptions.Multiline | RegexOptions.IgnoreCase);
                l = Regex.Replace(l, @"^\s*GRANT .*$", string.Empty, RegexOptions.Multiline | RegexOptions.IgnoreCase);
                if (!string.IsNullOrWhiteSpace(l))
                {
                    Ejecutar(b, l);
                }
            }
        }

        private static void Preparado()
        {
            if (baseDatos == null)
            {
                Assert.Inconclusive(motivoSinProbar);
            }
            if (errorAlPreparar != null)
            {
                throw new AssertFailedException("No se ha podido preparar la base: " + errorAlPreparar.Message, errorAlPreparar);
            }
        }

        private static RepositorioVerificacionesAsesorSql Repo(string b = null) => new RepositorioVerificacionesAsesorSql(Cadena(b ?? baseDatos));

        private static async Task<int> Duda(string pregunta, string usuario = "NUEVAVISION\\Lidia") => await new RepositorioAsesorSql(Cadena(baseDatos)).GuardarMensajeAsync(new MensajeAsesorNuevo
        {
            Charla = Guid.NewGuid(),
            Usuario = usuario,
            Pregunta = pregunta,
            Respuesta = DatosVerificaciones.Duda(pregunta: pregunta).Respuesta,
            Detalle = "{\"Corte\":null}",
            VersionesTextos = "DUDA:1;DUDA_REPASO:1;JUEZ:1",
            Modelo = "prueba"
        });

        private static Task<ResultadoVerificacionAsesor> Votar(int mensaje, string usuario, string voto, string motivo = null) =>
            Repo().VotarAsync(mensaje, usuario, DateTime.Today, false, "DUDA:1", e => ReglaVerificacionDuda.Planificar(mensaje, e,
                DatosVerificaciones.Voto(usuario, voto, motivo), false, DatosVerificaciones.Parametros(), DatosVerificaciones.DIRECTORAS));

        private static int Puntos(string usuario, int mensaje) =>
            Convert.ToInt32(Valor($"SELECT ISNULL(SUM(Puntos), 0) FROM dbo.BuscadorAsesorPuntos WHERE Usuario = '{usuario}' AND Clave LIKE 'R{mensaje}|%'"));

        [TestMethod]
        public async Task TresSi_LaVerifican_YLaDirectoraTecnicaLaCierra()
        {
            Preparado();
            int id = await Duda("¿Se puede usar aceite con la mesoterapia?");
            Assert.IsTrue((await Repo().LeerCandidatasAsync("ana", false)).Any(c => c.Mensaje.Id == id && c.Estado == null));
            Assert.AreEqual(2, (await Votar(id, "ana", "Si")).TotalDespues);
            Assert.IsFalse((await Repo().LeerCandidatasAsync("ana", false)).Any(c => c.Mensaje.Id == id), "Nunca dos veces a la misma persona");
            Assert.AreEqual(1, (await Repo().LeerCandidatasAsync("eva", false)).Single(c => c.Mensaje.Id == id).Votos);
            await Votar(id, "eva", "NoLoSe");
            await Votar(id, "mar", "Si");
            Assert.AreEqual("VerificadaPorCompaneros", (await Votar(id, "sol", "Si")).Plan.Estado);
            Assert.AreEqual(5, Puntos("ana", id));
            Assert.AreEqual(2, Puntos("eva", id));
            Assert.IsFalse((await Repo().LeerCandidatasAsync("luz", false)).Any(c => c.Mensaje.Id == id));

            try
            {
                await Votar(id, "luz", "No", "llega tarde a votar");
                Assert.Fail("Está cerrada para los compañeros");
            }
            catch (AsesorConflictoException ex)
            {
                Assert.AreEqual("VERIFICACION_CERRADA", ex.Codigo);
            }
            Assert.AreEqual(4, Convert.ToInt32(Valor($"SELECT COUNT(*) FROM dbo.BuscadorAsesorVerificacionesVotos WHERE Mensaje = {id}")));

            await Votar(id, "Pilar", "No", "No se debe usar aceite");
            VerificacionLeidaAsesor v = (await Repo().LeerAsync("Incorrecta", 50)).Single(x => x.Mensaje.Id == id);
            Assert.AreEqual("DirectoraTecnica:Pilar", v.DecididaPor);
            Assert.AreEqual("No se debe usar aceite", v.Votos.Last().Motivo);
            Assert.AreEqual(5, Puntos("ana", id), "Lo ganado no se quita");
        }

        [TestMethod]
        public async Task DosEnContra_ARevision_SoloLaVeLaDirectora()
        {
            Preparado();
            int id = await Duda("¿Se puede mezclar el tinte con la mascarilla?");
            await Votar(id, "ana", "No", "se estropea el color");
            await Votar(id, "eva", "EnParte", "depende de la mascarilla");
            Assert.IsFalse((await Repo().LeerCandidatasAsync("mar", false)).Any(c => c.Mensaje.Id == id));
            Assert.AreEqual("EnRevision", (await Repo().LeerCandidatasAsync("Pilar", true)).Single(c => c.Mensaje.Id == id).Estado);
            Assert.IsTrue((await Repo().ContarAsync())["EnRevision"] >= 1);
        }

        [TestMethod]
        public async Task SiElPlanFalla_NoSeGuardaNada_YSinElScript503()
        {
            Preparado();
            int id = await Duda("¿Se puede usar el peeling en verano?");
            try
            {
                await Repo().VotarAsync(id, "ana", DateTime.Today, false, null, e => throw new InvalidOperationException("prueba"));
                Assert.Fail("Tenía que fallar");
            }
            catch (InvalidOperationException)
            {
            }
            Assert.AreEqual(0, Convert.ToInt32(Valor($"SELECT COUNT(*) FROM dbo.BuscadorAsesorVerificaciones WHERE Mensaje = {id}")));
            await Assert.ThrowsExceptionAsync<AsesorVerificacionesSinTablasException>(() => Repo(baseSinScript).LeerCandidatasAsync("ana", false));
            await Assert.ThrowsExceptionAsync<AsesorVerificacionesSinTablasException>(() => Repo(baseSinScript).ContarAsync());
        }

        [TestMethod]
        public async Task CartasDeHoy_RetosVistosYVerificaciones()
        {
            Preparado();
            int id = await Duda("¿Se puede depilar una piel muy sensible?");
            await new RepositorioJuegoAsesorSql(Cadena(baseDatos)).MarcarRetoVistoAsync("cartas", DateTime.Today, id);
            await Votar(id, "cartas", "Si");
            Tuple<int, int> hoy = await Repo().CartasDeHoyAsync("cartas", DateTime.Today);
            Assert.AreEqual(Tuple.Create(1, 1), hoy);
        }

        [TestMethod]
        public async Task ProductoDeUnaReferencia_YCandidatosDeEjemplo()
        {
            Preparado();
            RepositorioAsesorSql asesor = new RepositorioAsesorSql(Cadena(baseDatos));
            Assert.IsNull(await asesor.LeerProductoAsync("24344"));
            int id = await Duda("¿Cada cuánto se hace un peeling suave?");
            int corta = await Duda("cajas");
            List<MensajeJuegoAsesor> candidatos = await new RepositorioJuegoAsesorSql(Cadena(baseDatos)).LeerCandidatosEjemplosAsync();
            Assert.IsTrue(candidatos.Any(m => m.Id == id));
            Assert.IsFalse(candidatos.Any(m => m.Id == corta));
        }
    }
}
