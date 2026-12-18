using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Infraestructure.Buscador.Asesor;
using NestoAPI.Tests.Infraestructure;
using Newtonsoft.Json;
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
    /// Propuestas por votos y trivial (18/12/26) contra un SQL Server DE VERDAD (LocalDB; sin ella, Inconclusive): los tres scripts del
    /// asesor (BuscadorAsesor, BuscadorAsesorJuego y BuscadorAsesorGestion, sin el USE), Productos y Modificaciones desde el SSDL, y el
    /// camino entero con los repositorios reales: aportaciones → propuesta → carta → votos → criterio J1 con sus 50 puntos (una vez),
    /// forzar, trivial con su voto sin estado, supervisión, resumen; y sin el script, 503.
    /// </summary>
    [TestClass]
    public class GestionAsesorLocalDbTests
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
                baseDatos = "NestoApiTest_AsesorGestion_" + sufijo;
                baseSinScript = "NestoApiTest_AsesorSinGestion_" + sufijo;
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
                Script(baseDatos, "BuscadorAsesorGestion.sql");
                Script(baseDatos, "BuscadorAsesorGestion.sql"); // idempotente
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

        private sealed class Programador : IProgramadorGestionAsesor
        {
            public int Vectores;
            public void EncolarPropuestas(int mensaje) { }
            public void EncolarVectoresConReintento() => Vectores++;
        }

        private static ServicioGestionAsesor Servicio(string b, Programador programador, ParametrosVotacionAsesor votacion = null)
        {
            IParametrosAsesor p = A.Fake<IParametrosAsesor>();
            A.CallTo(() => p.Votacion()).Returns(votacion ?? new ParametrosVotacionAsesor());
            A.CallTo(() => p.GastoDiaUsd()).Returns(5m);
            return new ServicioGestionAsesor(new RepositorioAsesorSql(Cadena(b)), new RepositorioJuegoAsesorSql(Cadena(b)),
                new RepositorioGestionAsesorSql(Cadena(b)), null, A.Fake<IClienteIaAsesor>(), p, new TarjetasAsesor(null, null, null),
                programador: programador, registrar: ex => throw ex);
        }

        /// <summary>Una charla con un mensaje de «quien» (opciones P1 y P2), hoy. Devuelve el Id del mensaje.</summary>
        private static int Mensaje(string quien, string pregunta)
        {
            string respuesta = JsonConvert.SerializeObject(new RespuestaPreguntarAsesorDTO
            {
                Tipo = TiposPreguntaAsesor.RECOMENDAR,
                Opciones = new List<OpcionAsesorDTO> { new OpcionAsesorDTO { Producto = "P1", Nombre = "Uno" }, new OpcionAsesorDTO { Producto = "P2", Nombre = "Dos" } }
            });
            Guid charla = Guid.NewGuid();
            Ejecutar(baseDatos, $@"INSERT dbo.BuscadorAsesorCharlas (Id, Usuario) VALUES ('{charla}', 'NUEVAVISION\{quien}');
INSERT dbo.BuscadorAsesorMensajes (Charla, Usuario, Pregunta, EsContinuacion, Respuesta) VALUES ('{charla}', 'NUEVAVISION\{quien}', N'{pregunta}', 0, N'{respuesta.Replace("'", "''")}');");
            return Convert.ToInt32(Valor("SELECT MAX(Id) FROM dbo.BuscadorAsesorMensajes"));
        }

        private static void Valoracion(int mensaje, string quien, string opciones = null, string faltaPreguntar = null, bool dano = false, string comentario = null)
        {
            Ejecutar(baseDatos, $@"INSERT dbo.BuscadorAsesorValoraciones (Mensaje, Usuario, Nota, Comentario, Daño, FaltaPreguntar, Opciones)
VALUES ({mensaje}, 'NUEVAVISION\{quien}', 'Regular', {(comentario == null ? "NULL" : "N'" + comentario + "'")}, {(dano ? 1 : 0)},
 {(faltaPreguntar == null ? "NULL" : "N'" + faltaPreguntar + "'")}, {(opciones == null ? "NULL" : "N'" + opciones + "'")});");
        }

        private static int Puntos(string usuario, string clave) =>
            Convert.ToInt32(Valor($"SELECT ISNULL(SUM(Puntos), -1) FROM dbo.BuscadorAsesorPuntos WHERE Usuario = '{usuario}' AND Clave = '{clave}'"));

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

        [TestMethod]
        public async Task GestionAsesor_LocalDb_DeLasAportacionesAlCriterio_ConSusPuntosUnaVez()
        {
            Preparado();
            Programador programador = new Programador();
            ServicioGestionAsesor s = Servicio(baseDatos, programador);
            int m = Mensaje("pepa", "crema para pieles secas");
            string noEncaja = "[{\"Producto\":\"P1\",\"Juicio\":\"NoEncaja\",\"Motivo\":\"es para piel grasa, no para piel seca\"}]";
            Valoracion(m, "ana", noEncaja);
            Valoracion(m, "bea", noEncaja);
            Valoracion(m, "carla", faltaPreguntar: "si tiene la piel sensible");

            List<int> nuevas = await s.ProponerDeMensajeAsync(m);
            Assert.AreEqual(2, nuevas.Count, "NoEncaja de P1 (dos autoras) y FaltaPreguntar");
            CollectionAssert.AreEquivalent(nuevas, await s.ProponerDeMensajeAsync(m), "otra vez: las mismas, sin duplicar");
            Assert.AreEqual(3, Convert.ToInt32(Valor("SELECT COUNT(*) FROM dbo.BuscadorAsesorAportaciones")));

            int p1 = Convert.ToInt32(Valor("SELECT Id FROM dbo.BuscadorAsesorPropuestas WHERE Tipo = 'NoEncaja'"));
            int p2 = Convert.ToInt32(Valor("SELECT Id FROM dbo.BuscadorAsesorPropuestas WHERE Tipo = 'FaltaPreguntar'"));
            RepositorioGestionAsesorSql repo = new RepositorioGestionAsesorSql(Cadena(baseDatos));

            // Sin redactar: nadie la ve ni la puede votar
            Assert.IsNull(await s.SiguienteAsync("NUEVAVISION\\dani", false));
            AsesorConflictoException sinRedactar = await Lanza<AsesorConflictoException>(() =>
                s.VotarAsync(p1, "NUEVAVISION\\dani", new PeticionVotoAsesorDTO { Voto = "Si" }));
            Assert.AreEqual(AsesorConflictoException.PROPUESTA_SIN_REDACTAR, sinRedactar.Codigo);

            Assert.IsTrue(await repo.GuardarRedaccionAsync(p1, new CriterioPropuestoAsesorDTO
            {
                Pregunta = "crema para pieles secas",
                Texto = "P1 no es para piel seca.",
                Productos = new List<ProductoCriterioAsesorDTO> { new ProductoCriterioAsesorDTO { Producto = "P1", Nombre = "Uno", Sentido = "evitar" } }
            }, false, "modelo", null));
            Assert.AreEqual(1, (await s.CuantasAsync("NUEVAVISION\\dani")).Cuantas);
            Assert.AreEqual(0, (await s.CuantasAsync("NUEVAVISION\\ana")).Cuantas, "la autora no la ve");

            CartaValidacionAsesorDTO carta = await s.SiguienteAsync("NUEVAVISION\\dani", false);
            Assert.AreEqual(p1, carta.Propuesta);
            Assert.AreEqual(CartaValidacionAsesorDTO.TEXTO, carta.Texto);
            string json = JsonConvert.SerializeObject(carta);
            StringAssert.DoesNotMatch(json, new Regex(@"\bana\b|\bbea\b|Autor|Voto|""Si""|""No""", RegexOptions.IgnoreCase), "anónima: sin autoras ni recuentos");

            // La autora no vota
            await Lanza<AsesorPeticionInvalidaException>(() => s.VotarAsync(p1, "NUEVAVISION\\ana", new PeticionVotoAsesorDTO { Voto = "No" }));

            // Dos autoras (2 Sí) + dani (Sí) = 3 Sí y Sí − No = 3: aceptada
            RespuestaVotoAsesorDTO voto = await s.VotarAsync(p1, "NUEVAVISION\\dani", new PeticionVotoAsesorDTO { Voto = "Si", Motivo = "de acuerdo" });
            Assert.AreEqual(EstadosPropuestaAsesor.ACEPTADA, voto.Estado);
            Assert.AreEqual(RespuestaVotoAsesorDTO.TEXTO_ACEPTADA, voto.Texto);
            Assert.AreEqual(5, voto.Puntos.Ganados, "2 por validar y 3 por acertar");
            Assert.AreEqual(1, programador.Vectores, "sin servicio de vectores: a Hangfire");
            Assert.AreEqual("Juego", Convert.ToString(Valor("SELECT RTRIM(Origen) FROM dbo.BuscadorAsesorCriterios WHERE Clave = 'J1'")));
            string datos = Convert.ToString(Valor("SELECT Datos FROM dbo.BuscadorAsesorCriterios WHERE Clave = 'J1'"));
            StringAssert.Contains(datos, "\"quien\"", "misma forma que un criterio de persona");
            Assert.AreEqual(50, Puntos("ana", $"P{p1}|Criterio"));
            Assert.AreEqual(50, Puntos("bea", $"P{p1}|Criterio"));
            Assert.AreEqual(2, Puntos("dani", $"V{p1}|Validar"));
            Assert.AreEqual(3, Puntos("dani", $"V{p1}|Acierto"));

            // Decidida: otro voto 409; forzar lo mismo 409
            Assert.AreEqual(AsesorConflictoException.PROPUESTA_DECIDIDA, (await Lanza<AsesorConflictoException>(() =>
                s.VotarAsync(p1, "NUEVAVISION\\eva", new PeticionVotoAsesorDTO { Voto = "No" }))).Codigo);
            Assert.AreEqual(AsesorConflictoException.PROPUESTA_YA_DECIDIDA_ASI, (await Lanza<AsesorConflictoException>(() =>
                s.ForzarAsync(p1, "NUEVAVISION\\carlos", new PeticionForzarAsesorDTO { Decision = "Aceptar", Motivo = "x", Ensayo = false }))).Codigo);

            // Forzar rechazar en ensayo: no cambia nada
            ResultadoForzarAsesorDTO ensayo = await s.ForzarAsync(p1, "NUEVAVISION\\carlos", new PeticionForzarAsesorDTO { Decision = "Rechazar", Motivo = "no" });
            Assert.IsTrue(ensayo.Ensayo);
            Assert.AreEqual(EstadosPropuestaAsesor.RECHAZADA, ensayo.Estado);
            Assert.AreEqual("Aceptada", Convert.ToString(Valor($"SELECT Estado FROM dbo.BuscadorAsesorPropuestas WHERE Id = {p1}")));
            Assert.IsTrue(Convert.ToBoolean(Valor("SELECT Activo FROM dbo.BuscadorAsesorCriterios WHERE Clave = 'J1'")));

            // De verdad: rechazada, criterio desactivado y los 50 puntos se quedan
            await s.ForzarAsync(p1, "NUEVAVISION\\carlos", new PeticionForzarAsesorDTO { Decision = "Rechazar", Motivo = "no", Ensayo = false });
            Assert.AreEqual("Rechazada", Convert.ToString(Valor($"SELECT Estado FROM dbo.BuscadorAsesorPropuestas WHERE Id = {p1}")));
            Assert.IsFalse(Convert.ToBoolean(Valor("SELECT Activo FROM dbo.BuscadorAsesorCriterios WHERE Clave = 'J1'")));
            Assert.AreEqual(50, Puntos("ana", $"P{p1}|Criterio"));
            Assert.AreEqual(0, Puntos("dani", $"V{p1}|Acierto"), "dani ya no acertó");
            Assert.AreEqual(1, Convert.ToInt32(Valor("SELECT COUNT(*) FROM dbo.Modificaciones WHERE Tabla = 'BuscadorAsesorPropuesta'")), "rastro");

            // Otra vez aceptada: el mismo J1, sin dar los 50 puntos dos veces
            await s.ForzarAsync(p1, "NUEVAVISION\\carlos", new PeticionForzarAsesorDTO { Decision = "Aceptar", Motivo = "sí", Ensayo = false });
            Assert.AreEqual(1, Convert.ToInt32(Valor($"SELECT COUNT(*) FROM dbo.BuscadorAsesorCriterios WHERE Datos LIKE '%\"propuesta\":{p1}%'")));
            Assert.IsTrue(Convert.ToBoolean(Valor("SELECT Activo FROM dbo.BuscadorAsesorCriterios WHERE Clave = 'J1'")));
            Assert.AreEqual(1, Convert.ToInt32(Valor($"SELECT COUNT(*) FROM dbo.BuscadorAsesorPuntos WHERE Clave = 'P{p1}|Criterio' AND Usuario = 'ana'")));
            Assert.AreEqual(50, Puntos("ana", $"P{p1}|Criterio"));

            // Supervisión
            PaginaPropuestasAsesorDTO pagina = await s.PropuestasAsync(new FiltroPropuestasAsesor
            {
                Desde = DateTime.Today.AddDays(-1),
                HastaExclusive = DateTime.Today.AddDays(1),
                Pagina = 1,
                Tamano = 50
            });
            Assert.IsTrue(pagina.Total >= 2);
            Assert.IsTrue(pagina.SinRedactar >= 1);
            PropuestaSupervisionAsesorDTO fila = pagina.Filas.Single(f => f.Propuesta == p1);
            CollectionAssert.AreEquivalent(new[] { "ana", "bea" }, fila.Autores);
            Assert.AreEqual("dani", fila.Votos.Single().Usuario);
            Assert.AreEqual("J1", fila.CriterioClave);
            Assert.AreEqual(true, fila.CriterioActivo);
            Assert.IsTrue((await s.CriteriosAsync("Juego")).Any(c => c.Clave == "J1"));
            Assert.IsNull(fila.Antes, "sin continuación, sin «Antes»");

            // «Antes» de una continuación, en el mismo lote: lo anterior de su charla y nada de lo que vino después
            Guid charlaSeguida = Guid.NewGuid();
            Ejecutar(baseDatos, $@"INSERT dbo.BuscadorAsesorCharlas (Id, Usuario) VALUES ('{charlaSeguida}', 'NUEVAVISION\olga');
INSERT dbo.BuscadorAsesorMensajes (Charla, Usuario, Pregunta, EsContinuacion, Respuesta) VALUES ('{charlaSeguida}', 'NUEVAVISION\olga', N'champú para pelo graso', 0, N'{{}}');
INSERT dbo.BuscadorAsesorMensajes (Charla, Usuario, Pregunta, EsContinuacion, Respuesta) VALUES ('{charlaSeguida}', 'NUEVAVISION\olga', N'¿y con caspa?', 1, N'{{}}');
DECLARE @seguida int = SCOPE_IDENTITY();
INSERT dbo.BuscadorAsesorMensajes (Charla, Usuario, Pregunta, EsContinuacion, Respuesta) VALUES ('{charlaSeguida}', 'NUEVAVISION\olga', N'lo de después', 1, N'{{}}');
INSERT dbo.BuscadorAsesorPropuestas (Mensaje, Grupo, Tipo, Producto, Estado, Seguridad) VALUES (@seguida, 'FaltaPreguntar', 'FaltaPreguntar', NULL, 'SinRedactar', 0);");
            int pSeguida = Convert.ToInt32(Valor("SELECT MAX(Id) FROM dbo.BuscadorAsesorPropuestas"));
            PropuestaSupervisionAsesorDTO seguida = (await s.PropuestasAsync(new FiltroPropuestasAsesor
            {
                Desde = DateTime.Today.AddDays(-1),
                HastaExclusive = DateTime.Today.AddDays(1),
                Id = pSeguida
            })).Filas.Single();
            Assert.IsTrue(seguida.EsContinuacion);
            StringAssert.Contains(seguida.Antes, "champú para pelo graso");
            Assert.IsFalse(seguida.Antes.Contains("caspa") || seguida.Antes.Contains("después"), seguida.Antes);

            // El trivial: pepa tiene 1 mensaje hoy; con 2 más, el siguiente es el 3.º → toca. Lo único votable es p2 (redactada)
            Assert.IsNull(await s.TrivialAsync("NUEVAVISION\\fede"), "sin mensajes hoy: (0+1) % 3 ≠ 0");
            Mensaje("fede", "uno");
            Mensaje("fede", "dos");
            Assert.IsNull(await s.TrivialAsync("NUEVAVISION\\fede"), "no hay afirmaciones en votación");
            await repo.GuardarRedaccionAsync(p2, new CriterioPropuestoAsesorDTO { Pregunta = "crema", Texto = "Pregunte si tiene la piel sensible." }, false, "modelo", null);
            TrivialAsesorDTO trivial = await s.TrivialAsync("NUEVAVISION\\fede");
            Assert.AreEqual(p2, trivial.Id);
            Assert.IsFalse(trivial.Obligatorio);
            StringAssert.Contains(trivial.Afirmacion, "Pregunte si tiene la piel sensible.");
            RespuestaVotoAsesorDTO votoTrivial = await s.VotarAsync(p2, "NUEVAVISION\\fede", new PeticionVotoAsesorDTO { Voto = "No", Origen = "Trivial" });
            Assert.IsNull(votoTrivial.Estado, "desde el trivial nunca se dice el estado");
            Assert.AreEqual("Votada", Convert.ToString(Valor($"SELECT Estado FROM dbo.BuscadorAsesorTrivial WHERE Propuesta = {p2}")));
            Assert.AreEqual("Trivial", Convert.ToString(Valor($"SELECT RTRIM(Origen) FROM dbo.BuscadorAsesorVotos WHERE Propuesta = {p2}")));
            await s.SaltarAsync(p2, "NUEVAVISION\\fede"); // ya votada: no cambia
            Assert.AreEqual("Votada", Convert.ToString(Valor($"SELECT Estado FROM dbo.BuscadorAsesorTrivial WHERE Propuesta = {p2}")));

            ResumenGestionAsesorDTO resumen = await s.ResumenAsync();
            Assert.IsTrue(resumen.PropuestasEnVotacion >= 1);
            Assert.IsTrue(resumen.CriteriosDelJuego >= 1);
            Assert.IsTrue(resumen.VotosSemana >= 2);
            List<VotanteAsesorDTO> votantes = await s.VotantesAsync();
            Assert.IsTrue(votantes.Any(v => v.Usuario == "fede" && v.Cuenta));
            Assert.IsNotNull(await s.RetosAsync("Todos", 1, 10));
        }

        [TestMethod]
        public async Task GestionAsesor_LocalDb_Dano_EsDeSeguridad_YSoloLaDecideLaDirectora()
        {
            Preparado();
            ParametrosVotacionAsesor p = new ParametrosVotacionAsesor();
            p.DirectoraTecnica.Add("yoli");
            ServicioGestionAsesor s = Servicio(baseDatos, new Programador(), p);
            int m = Mensaje("pepa", "algo para una embarazada");
            Valoracion(m, "gema", dano: true, comentario: "eso no se puede usar en el embarazo");
            int id = (await s.ProponerDeMensajeAsync(m)).Single();
            Assert.IsTrue(Convert.ToBoolean(Valor($"SELECT Seguridad FROM dbo.BuscadorAsesorPropuestas WHERE Id = {id}")));
            await new RepositorioGestionAsesorSql(Cadena(baseDatos)).GuardarRedaccionAsync(id,
                new CriterioPropuestoAsesorDTO { Pregunta = "embarazo", Texto = "En el embarazo, consulte antes." }, true, "modelo", null);
            foreach (string u in new[] { "h1", "h2", "h3", "h4" })
            {
                Assert.AreEqual(EstadosPropuestaAsesor.EN_VOTACION, (await s.VotarAsync(id, "NUEVAVISION\\" + u, new PeticionVotoAsesorDTO { Voto = "Si" })).Estado);
            }
            Assert.IsNull(await s.TrivialAsync("NUEVAVISION\\h1"), "las de seguridad nunca salen en el trivial");
            Assert.AreEqual(EstadosPropuestaAsesor.ACEPTADA, (await s.VotarAsync(id, "NUEVAVISION\\yoli", new PeticionVotoAsesorDTO { Voto = "Si" })).Estado);
        }

        [TestMethod]
        public async Task GestionAsesor_LocalDb_SinElScript_503()
        {
            Preparado();
            ServicioGestionAsesor s = Servicio(baseSinScript, new Programador());
            await Lanza<AsesorGestionSinTablasException>(() => s.PropuestasAsync(new FiltroPropuestasAsesor
            {
                Desde = DateTime.Today.AddDays(-1),
                HastaExclusive = DateTime.Today.AddDays(1),
                Pagina = 1,
                Tamano = 10
            }));
            await Lanza<AsesorGestionSinTablasException>(() => s.VotarAsync(1, "NUEVAVISION\\x", new PeticionVotoAsesorDTO { Voto = "Si" }));
            Assert.IsNull(await s.TrivialAsync("NUEVAVISION\\x"), "el trivial, sin el script, no toca");
            Assert.AreEqual(0, (await s.CuantasAsync("NUEVAVISION\\x")).Cuantas);
            await s.ProponerYRedactarAsync(1); // nunca lanza
            await s.RepasarAsync();
        }
    }
}
