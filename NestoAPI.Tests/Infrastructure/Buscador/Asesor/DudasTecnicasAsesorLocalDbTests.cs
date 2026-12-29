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
    /// Las dudas técnicas (29/12/26) contra un SQL Server DE VERDAD (LocalDB; sin ella, Inconclusive): el script dos veces, crear, contestar, el
    /// desacuerdo, la decisión final que deshace lo anterior, el criterio nuevo, el libro con negativos y el todo o nada.
    /// </summary>
    [TestClass]
    public class DudasTecnicasAsesorLocalDbTests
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
                baseDatos = "NestoApiTest_AsesorDudas_" + sufijo;
                baseSinScript = "NestoApiTest_AsesorSinDudas_" + sufijo;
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
                }
                Script(baseDatos, "BuscadorAsesorDudas.sql");
                Script(baseDatos, "BuscadorAsesorDudas.sql"); // idempotente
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

        private static async Task<T> Lanza<T>(Func<Task> accion) where T : Exception
        {
            try
            {
                await accion();
            }
            catch (T ex)
            {
                return ex;
            }
            Assert.Fail("Se esperaba " + typeof(T).Name);
            return null;
        }

        private static RepositorioDudasAsesorSql Repo() => new RepositorioDudasAsesorSql(Cadena(baseDatos));

        private static void Criterio(CriterioLeidoAsesor c) => Ejecutar(baseDatos,
            $"INSERT dbo.BuscadorAsesorCriterios (Clave, Origen, Datos, Activo, Usuario) VALUES ('{c.Clave}', '{c.Origen}', N'{c.Datos.Replace("'", "''")}', 1, 'prueba')");

        private static async Task<int> Crear(string a, string b) => (await Repo().CrearAsync(new DudaTecnicaNueva
        {
            ClaveA = a, ClaveB = b, Pregunta = "¿Cuál vale?", OrigenA = "Juego", FuenteA = "f", AutorA = "ana", UsuarioAlta = "Carlos"
        })) ?? throw new AssertFailedException("No se ha creado");

        private static Task<ResultadoEscrituraDudaTecnica> Contesta(int id, string usuario, string respuesta, string explicacion = null) =>
            Repo().ContestarAsync(id, usuario, e => DatosDudas.Contesta(e, usuario, respuesta, explicacion));

        private static bool Activo(string clave) => Convert.ToBoolean(Valor($"SELECT Activo FROM dbo.BuscadorAsesorCriterios WHERE Clave = '{clave}'"));

        private static int Puntos(string usuario, int duda) =>
            Convert.ToInt32(Valor($"SELECT ISNULL(SUM(Puntos), 0) FROM dbo.BuscadorAsesorPuntos WHERE Usuario = '{usuario}' AND Clave LIKE 'D{duda}|%'"));

        [TestMethod]
        public async Task CaminoEntero_DecideOtraFormadora_Desacuerdo_YDecisionFinalQueDeshace()
        {
            Preparado();
            Criterio(DatosDudas.Juego("J100", "uno", "ana"));
            Criterio(DatosDudas.Video("V-100"));
            int id = await Crear("J100", "V-100");
            Assert.IsNull(await Repo().CrearAsync(new DudaTecnicaNueva { ClaveA = "V-100", ClaveB = "J100", Pregunta = "Al revés", UsuarioAlta = "Carlos" }), "La misma pareja, sin decidir");

            ResultadoEscrituraDudaTecnica r = await Contesta(id, "Eva", "ValeB");
            Assert.AreEqual(20, r.Plan.PuntosGanados);
            Assert.IsFalse(Activo("J100"));
            Assert.AreEqual(-2, Puntos("ana", id));
            Assert.AreEqual($"Criterio J100: desactivado. Duda {id}: lo decide Eva",
                Valor("SELECT TOP 1 Nuevo FROM dbo.Modificaciones WHERE Tabla = 'BuscadorAsesorCriterio' AND Nuevo LIKE '%J100%' ORDER BY Id DESC").ToString().Trim());

            await Contesta(id, "Marta", "ValeA");
            Assert.IsFalse(Activo("J100"), "En desacuerdo no se cambia nada");
            Assert.AreEqual("EnDesacuerdo", (await Repo().LeerAsync(true, null, 500)).Single(d => d.Id == id).Estado);

            await Contesta(id, "Pilar", "NoEsContradiccion", "Una de día y otra de noche");
            Assert.IsTrue(Activo("J100") && Activo("V-100") && Activo("D" + id));
            Assert.AreEqual("Persona", Valor($"SELECT Origen FROM dbo.BuscadorAsesorCriterios WHERE Clave = 'D{id}'").ToString().Trim());
            Assert.AreEqual(0, Puntos("ana", id));
            Assert.AreEqual(0, Puntos("Eva", id));
            Assert.AreEqual(20, Puntos("Pilar", id));
            Assert.IsFalse((await Repo().LeerAsync(true, null, 500)).Any(d => d.Id == id), "Final: ya no está abierta");
            DudaTecnicaLeida leida = (await Repo().LeerAsync(false, "Decidida", 500)).Single(d => d.Id == id);
            Assert.AreEqual(3, leida.Respuestas.Count);
            Assert.AreEqual("V-100", leida.B.Clave);
            await Lanza<AsesorConflictoException>(() => Contesta(id, "Eva", "ValeA"));
        }

        [TestMethod]
        public async Task LosNegativosSumanEnElTotal_ElMarcadorYMisApuntes()
        {
            Preparado();
            Criterio(DatosDudas.Juego("J200", "uno", "berta"));
            int id = await Crear("J200", null);
            await Contesta(id, "Eva", "NingunaDeLasDos", "No es correcta");
            RepositorioJuegoAsesorSql juego = new RepositorioJuegoAsesorSql(Cadena(baseDatos));
            Assert.AreEqual(-2, await juego.TotalAsync("berta"));
            Assert.AreEqual(-2, (await juego.LeerPuntosUsuariosAsync(DateTime.Today.AddDays(-6), DateTime.Today)).Single(f => f.Usuario.Trim() == "berta").Puntos);
            ApuntePuntosAsesorDTO a = (await juego.LeerApuntesAsync("berta", 50)).Single();
            Assert.AreEqual(-2, a.Puntos);
            StringAssert.Contains(a.Motivo, "Una formadora (Eva) ha revisado su criterio «uno»");
        }

        [TestMethod]
        public async Task SiFallaUnaEscritura_NoQuedaNada()
        {
            Preparado();
            Criterio(DatosDudas.Juego("J300", "uno", "carla"));
            Criterio(DatosDudas.Video("V-300"));
            int id = await Crear("J300", "V-300");
            await Lanza<SqlException>(() => Repo().ContestarAsync(id, "Eva", e =>
            {
                PlanDudaTecnica p = DatosDudas.Contesta(e, "Eva", "ValeB");
                p.Duda.Estado = "Imposible";
                return p;
            }));
            Assert.IsTrue(Activo("J300"));
            Assert.AreEqual(0, Puntos("carla", id));
            Assert.AreEqual(0, Convert.ToInt32(Valor($"SELECT COUNT(*) FROM dbo.BuscadorAsesorDudasRespuestas WHERE Duda = {id}")));
        }

        [TestMethod]
        public async Task SinElScript_503_YDudaInexistente_404()
        {
            Preparado();
            RepositorioDudasAsesorSql sin = new RepositorioDudasAsesorSql(Cadena(baseSinScript));
            await Lanza<AsesorDudasSinTablasException>(() => sin.LeerAsync(false, null, 10));
            await Lanza<AsesorDudasSinTablasException>(() => sin.CrearAsync(new DudaTecnicaNueva { ClaveA = "x", Pregunta = "x", UsuarioAlta = "x" }));
            await Lanza<AsesorDudasSinTablasException>(() => sin.ContestarAsync(1, "Eva", e => null));
            await Lanza<AsesorNoEncontradoException>(() => Contesta(99999, "Eva", "ValeA"));
        }
    }
}
