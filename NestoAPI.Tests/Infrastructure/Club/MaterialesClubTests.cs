using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Controllers;
using NestoAPI.Infraestructure.Club;
using NestoAPI.Infraestructure.Graph;
using NestoAPI.Infraestructure.PedidosCompra.CorreosSeguimiento;
using NestoAPI.Infraestructure.Vendedores;
using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Claims;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Http;
using System.Web.Http.Results;

namespace NestoAPI.Tests.Infrastructure.Club
{
    /// <summary>NestoAPI#918 (22/12/26): materiales de difusión del club en SharePoint. Nada sale a Internet: lector y Graph falsos.</summary>
    [TestClass]
    public class MaterialesClubTests
    {
        private static readonly DateTime HOY = new DateTime(2027, 2, 15, 10, 0, 0);

        // ------------------------------------------------------------------ datos de prueba

        private static ElementoMaterialClub Carpeta(string ruta) =>
            new ElementoMaterialClub { Id = "id-" + ruta.GetHashCode().ToString("x"), Ruta = ruta, Nombre = ruta.Split('/').Last(), EsCarpeta = true };

        private static ElementoMaterialClub Fichero(string ruta, long tamano = 1000) =>
            new ElementoMaterialClub { Id = "id-" + ruta.GetHashCode().ToString("x"), Ruta = ruta, Nombre = ruta.Split('/').Last(), Tamano = tamano, Modificado = HOY.AddDays(-1) };

        private static List<FamiliaMaterialesClub> Familias() => new List<FamiliaMaterialesClub>
        {
            new FamiliaMaterialesClub { Numero = "ANU", Descripcion = "ANUBIS BARCELONA                                  " },
            new FamiliaMaterialesClub { Numero = "GER", Descripcion = "Germaine de Capuccini" },
            new FamiliaMaterialesClub { Numero = "UNA", Descripcion = "Uñas Médicas" },
            new FamiliaMaterialesClub { Numero = "EVA", Descripcion = "Eva Visnú" }
        };

        /// <summary>El árbol de SharePoint de un mes con todo lo que puede salir mal.</summary>
        private static List<ElementoMaterialClub> Arbol() => new List<ElementoMaterialClub>
        {
            Fichero("LEEME.txt"),
            Carpeta("Plantillas"),
            Carpeta("2027-03 Marzo"),
            Fichero("2027-03 Marzo/Anubis Barcelona/futuro.jpg"),
            Carpeta("2027-03 Marzo/Anubis Barcelona"),
            Carpeta("2027-03 Marzo/Anubiss"),
            Carpeta("2027-02 Febrero"),
            Carpeta("2027-02 Febrero/Todas las marcas"),
            Fichero("2027-02 Febrero/Todas las marcas/san valentin.mp4", 5000000),
            Carpeta("2027-02 Febrero/anubis  barcelona"),
            Fichero("2027-02 Febrero/anubis  barcelona/b.png"),
            Fichero("2027-02 Febrero/anubis  barcelona/a.JPG"),
            Fichero("2027-02 Febrero/anubis  barcelona/notas.docx"),
            Carpeta("2027-02 Febrero/anubis  barcelona/Originales"),
            Carpeta("2027-02 Febrero/UÑAS MEDICAS"),
            Fichero("2027-02 Febrero/UÑAS MEDICAS/catalogo.pdf"),
            Carpeta("2027-02 Febrero/Germaine"),
            Fichero("2027-02 Febrero/Germaine/x.jpg"),
            Carpeta("2027-02 Febrero/Eva Visnú"),
            Fichero("2027-02 Febrero/suelto.jpg"),
            Carpeta("2027-01 Enero"),
            Carpeta("2027-01 Enero/Todas las marcas"),
            Fichero("2027-01 Enero/Todas las marcas/enero.jpg"),
            Carpeta("2026-11 Noviembre"),
            Carpeta("2026-11 Noviembre/Todas las marcas"),
            Fichero("2026-11 Noviembre/Todas las marcas/viejo.jpg")
        };

        // ------------------------------------------------------------------ LA regla

        [TestMethod]
        public void Normalizar_SinMayusculasTildesNiEspaciosDeMas()
        {
            Assert.AreEqual("ANUBIS BARCELONA", ReglaMaterialesClub.Normalizar("  anubis   Barcelona      "));
            Assert.AreEqual(ReglaMaterialesClub.Normalizar("Uñas Médicas"), ReglaMaterialesClub.Normalizar("UNAS MEDICAS "));
            Assert.AreEqual(string.Empty, ReglaMaterialesClub.Normalizar(null));
            Assert.IsTrue(ReglaMaterialesClub.EsTodasLasMarcas("todas  las MARCAS"));
        }

        [TestMethod]
        public void MesDeCarpeta_EmpiezaPorAnioYMes()
        {
            Assert.AreEqual(new DateTime(2027, 2, 1), ReglaMaterialesClub.MesDeCarpeta("2027-02 Febrero"));
            Assert.AreEqual(new DateTime(2027, 2, 1), ReglaMaterialesClub.MesDeCarpeta("2027-02"));
            Assert.IsNull(ReglaMaterialesClub.MesDeCarpeta("Febrero 2027"));
            Assert.IsNull(ReglaMaterialesClub.MesDeCarpeta("2027-13 Nada"));
            Assert.IsNull(ReglaMaterialesClub.MesDeCarpeta("2027-021"));
            Assert.IsNull(ReglaMaterialesClub.MesDeCarpeta(null));
        }

        [TestMethod]
        public void EstadoMes_ElEnCursoYLosAnterioresDeLaVentana_NuncaLosFuturos()
        {
            Assert.AreEqual(ReglaMaterialesClub.ESTADO_FUTURO, ReglaMaterialesClub.EstadoMes(new DateTime(2027, 3, 1), HOY, 3));
            Assert.AreEqual(ReglaMaterialesClub.ESTADO_VISIBLE, ReglaMaterialesClub.EstadoMes(new DateTime(2027, 2, 1), HOY, 3));
            Assert.AreEqual(ReglaMaterialesClub.ESTADO_VISIBLE, ReglaMaterialesClub.EstadoMes(new DateTime(2026, 12, 1), HOY, 3));
            Assert.AreEqual(ReglaMaterialesClub.ESTADO_ANTERIOR, ReglaMaterialesClub.EstadoMes(new DateTime(2026, 11, 1), HOY, 3));
            Assert.AreEqual(ReglaMaterialesClub.ESTADO_ANTERIOR, ReglaMaterialesClub.EstadoMes(new DateTime(2027, 1, 1), HOY, 1), "con 1, solo el en curso");
            Assert.IsTrue(ReglaMaterialesClub.LeerParaClientas("2027-02 Febrero", HOY, 3));
            Assert.IsFalse(ReglaMaterialesClub.LeerParaClientas("2027-03 Marzo", HOY, 3));
            Assert.IsTrue(ReglaMaterialesClub.LeerParaDiagnostico("2027-03 Marzo", HOY, 3), "el diagnóstico mira también lo que se prepara");
            Assert.IsFalse(ReglaMaterialesClub.LeerParaDiagnostico("2026-11 Noviembre", HOY, 3));
            Assert.IsFalse(ReglaMaterialesClub.LeerParaDiagnostico("LEEME.txt", HOY, 3));
        }

        [TestMethod]
        public void TipoAdmitido_ImagenesVideosYPdf()
        {
            Assert.AreEqual(("Imagen", "image/jpeg"), ReglaMaterialesClub.TipoAdmitido("Foto.JPG").Value);
            Assert.AreEqual(("Video", "video/quicktime"), ReglaMaterialesClub.TipoAdmitido("reel.mov").Value);
            Assert.AreEqual(("Pdf", "application/pdf"), ReglaMaterialesClub.TipoAdmitido("catálogo.pdf").Value);
            Assert.IsNull(ReglaMaterialesClub.TipoAdmitido("notas.docx"));
            Assert.IsNull(ReglaMaterialesClub.TipoAdmitido("sin extension"));
            Assert.IsNull(ReglaMaterialesClub.TipoAdmitido(null));
        }

        [TestMethod]
        public void ValidarRuta_SoloMesMarcaFichero_SinRecorridoDeDirectorios()
        {
            Assert.IsNull(ReglaMaterialesClub.ValidarRuta("2027-02 Febrero/Anubis Barcelona/a.jpg"));
            foreach (string mala in new[] { null, "", "   ", "a/b", "a/b/c/d", "../b/c", "a/../c", "a/b/..", "/a/b/c", "a/b/c/", "a\\b\\c",
                "C:/b/c", "a/%2e%2e/c", "a//c", "a/ b/c", "a/b/c\n", "~/b/c", "a/./c" })
            {
                Assert.IsNotNull(ReglaMaterialesClub.ValidarRuta(mala), "debe rechazar: " + (mala ?? "null"));
            }
        }

        [TestMethod]
        public void Nombres_DelMesYDelFicheroParaLaCabecera()
        {
            Assert.AreEqual("Febrero 2027", ReglaMaterialesClub.NombreMes(new DateTime(2027, 2, 1)));
            Assert.AreEqual("Foton _1_.jpg", ReglaMaterialesClub.NombreAscii("Fotón \"1\".jpg"));
            Assert.AreEqual("material", ReglaMaterialesClub.NombreAscii(" "));
        }

        [TestMethod]
        public void Construir_MesesMarcasYFicheros_ConLoQueNoCasaAparte()
        {
            CatalogoMaterialesClub c = ReglaMaterialesClub.Construir(Arbol(), Familias(), HOY, 3);

            CollectionAssert.AreEqual(new[] { "2027-03 Marzo", "2027-02 Febrero", "2027-01 Enero", "2026-11 Noviembre" }, c.Meses.Select(m => m.Carpeta).ToArray(),
                "de la más reciente a la más antigua");
            CollectionAssert.AreEqual(new[] { false, true, true, false }, c.Meses.Select(m => m.Visible).ToArray());

            MesMaterialesClub febrero = c.Meses[1];
            CollectionAssert.AreEqual(new[] { "Todas las marcas", "anubis  barcelona", "Eva Visnú", "UÑAS MEDICAS" }, febrero.Marcas.Select(m => m.Carpeta).ToArray(),
                "«Todas las marcas» primero, después por nombre; Germaine no casa con «Germaine de Capuccini»");
            Assert.IsTrue(febrero.Marcas[0].TodasLasMarcas);
            Assert.IsNull(febrero.Marcas[0].FamiliaNumero);
            MarcaMaterialesClub anubis = febrero.Marcas[1];
            Assert.AreEqual("ANU", anubis.FamiliaNumero, "la descripción de la BD viene rellena de espacios");
            CollectionAssert.AreEqual(new[] { "a.JPG", "b.png" }, anubis.Ficheros.Select(f => f.Nombre).ToArray(), "el .docx y la subcarpeta, fuera");
            Assert.AreEqual("Imagen", anubis.Ficheros[0].Tipo);
            Assert.AreEqual("image/jpeg", anubis.Ficheros[0].Mime);
            Assert.AreEqual("2027-02 Febrero/anubis  barcelona/a.JPG", anubis.Ficheros[0].Ruta);
            Assert.AreEqual("UNA", febrero.Marcas[3].FamiliaNumero, "sin tildes ni mayúsculas");
            Assert.AreEqual(0, febrero.Marcas[2].Ficheros.Count, "una carpeta vacía casa pero no tiene ficheros");

            Assert.AreEqual(2, c.CarpetasSinFamilia.Count);
            CarpetaSinFamiliaMaterialesClub germaine = c.CarpetasSinFamilia.Single(x => x.Carpeta == "Germaine");
            Assert.AreEqual("2027-02 Febrero", germaine.Mes);
            Assert.AreEqual(1, germaine.Ficheros);
            CollectionAssert.AreEqual(new[] { "Germaine de Capuccini" }, germaine.Parecidas);
            Assert.IsTrue(c.CarpetasSinFamilia.Any(x => x.Carpeta == "Anubiss" && x.Mes == "2027-03 Marzo"), "también en un mes futuro");

            CollectionAssert.AreEquivalent(new[]
            {
                "2027-02 Febrero/anubis  barcelona/notas.docx|" + ReglaMaterialesClub.MOTIVO_TIPO_NO_ADMITIDO,
                "2027-02 Febrero/anubis  barcelona/Originales|" + ReglaMaterialesClub.MOTIVO_SUBCARPETA,
                "2027-02 Febrero/suelto.jpg|" + ReglaMaterialesClub.MOTIVO_SUELTO_EN_MES
            }, c.Ignorados.Select(i => i.Ruta + "|" + i.Motivo).ToArray(), "el LEEME de la raíz ni se menciona");

            CarpetaMesMaterialesClub plantillas = c.CarpetasMes.Single(x => x.Carpeta == "Plantillas");
            Assert.AreEqual(ReglaMaterialesClub.ESTADO_NO_ES_MES, plantillas.Estado);
            Assert.AreEqual(ReglaMaterialesClub.ESTADO_FUTURO, c.CarpetasMes.Single(x => x.Carpeta == "2027-03 Marzo").Estado);
            Assert.IsTrue(c.CarpetasMes.Single(x => x.Carpeta == "2027-02 Febrero").Leida);
        }

        // Alberto 22/12/26: solo las familias de las que ha comprado MÁS de 200 € en los últimos 12 meses
        private static ClientaMaterialesClub ClientaCon(decimal minimo, bool leidas, params (string Familia, decimal Compras)[] compras) =>
            new ClientaMaterialesClub
            {
                Cliente = "1",
                Nivel = NivelClub.Oro,
                Compras = new ComprasFamiliasClienta
                {
                    Minimo = minimo,
                    Leidas = leidas,
                    Desde = new DateTime(2026, 2, 15),
                    PorFamilia = compras.ToDictionary(c => c.Familia, c => c.Compras, StringComparer.OrdinalIgnoreCase)
                }
            };

        [TestMethod]
        public void FamiliasVisibles_SoloMasDelMinimo_200NoY200ConUnCentimoSi()
        {
            var anubis = new MarcaMaterialesClub { Carpeta = "Anubis Barcelona", FamiliaNumero = "ANU" };
            Assert.IsFalse(ReglaFamiliasVisiblesClub.Ve(anubis, ClientaCon(200m, true, ("ANU", 200m))), "justo 200: no (más de 200)");
            Assert.IsTrue(ReglaFamiliasVisiblesClub.Ve(anubis, ClientaCon(200m, true, ("ANU", 200.01m))));
            Assert.IsFalse(ReglaFamiliasVisiblesClub.Ve(anubis, ClientaCon(200m, true, ("UNA", 5000m))), "de otra familia no cuenta");
            Assert.IsTrue(ReglaFamiliasVisiblesClub.Ve(new MarcaMaterialesClub { Carpeta = "ANU", FamiliaNumero = "anu  " },
                ClientaCon(200m, true, ("ANU", 300m))), "el número de familia sin relleno ni mayúsculas");
            StringAssert.StartsWith(ReglaFamiliasVisiblesClub.Motivo(anubis, ClientaCon(200m, true, ("ANU", 200m))), "No la ve:");
            StringAssert.StartsWith(ReglaFamiliasVisiblesClub.Motivo(anubis, ClientaCon(200m, true, ("ANU", 200.01m))), "La ve:");
        }

        [TestMethod]
        public void FamiliasVisibles_TodasLasMarcasSiempre_YMinimoCeroOFalloDeLectura()
        {
            var todas = new MarcaMaterialesClub { Carpeta = "Todas las marcas", TodasLasMarcas = true };
            var anubis = new MarcaMaterialesClub { Carpeta = "Anubis Barcelona", FamiliaNumero = "ANU" };
            Assert.IsTrue(ReglaFamiliasVisiblesClub.Ve(todas, ClientaCon(200m, true)));
            Assert.IsTrue(ReglaFamiliasVisiblesClub.Ve(todas, ClientaCon(200m, false)), "aunque sus compras no se puedan leer");
            Assert.IsTrue(ReglaFamiliasVisiblesClub.Ve(todas, new ClientaMaterialesClub()), "sin compras leídas");
            Assert.IsTrue(ReglaFamiliasVisiblesClub.Ve(anubis, ClientaCon(0m, true)), "mínimo 0: no se exige compra");
            Assert.IsTrue(ReglaFamiliasVisiblesClub.Ve(anubis, ClientaCon(-5m, true)), "mínimo negativo: tampoco");
            Assert.IsFalse(ReglaFamiliasVisiblesClub.Ve(anubis, ClientaCon(200m, false, ("ANU", 5000m))), "lectura fallida: ninguna marca");
            Assert.IsFalse(ReglaFamiliasVisiblesClub.Ve(anubis, new ClientaMaterialesClub()));
            Assert.IsFalse(ReglaFamiliasVisiblesClub.Ve(null, ClientaCon(0m, true)));
        }

        [TestMethod]
        public void FamiliasVisibles_SumaLasFichasEquivalentes_ConAbonosQueRestan()
        {
            Dictionary<string, decimal> suma = ReglaFamiliasVisiblesClub.SumarPorFamilia(new[]
            {
                new CompraFamiliaClub { Cliente = "1000", Familia = "ANU       ", Compras = 120m },
                new CompraFamiliaClub { Cliente = "2000", Familia = "ANU", Compras = 90m },
                new CompraFamiliaClub { Cliente = "2000", Familia = "UNA", Compras = 300m },
                new CompraFamiliaClub { Cliente = "1000", Familia = "UNA", Compras = -150m },
                new CompraFamiliaClub { Cliente = "1000", Familia = null, Compras = 999m },
                null
            });
            Assert.AreEqual(210m, suma["anu"], "120 + 90: ninguna de las dos fichas pasa sola de 200; juntas, sí");
            Assert.AreEqual(150m, suma["UNA"], "el abono resta");
            Assert.AreEqual(2, suma.Count);
            var c = ClientaCon(200m, true);
            c.Compras.PorFamilia = suma;
            Assert.IsTrue(ReglaFamiliasVisiblesClub.Ve(new MarcaMaterialesClub { FamiliaNumero = "ANU" }, c));
            Assert.IsFalse(ReglaFamiliasVisiblesClub.Ve(new MarcaMaterialesClub { FamiliaNumero = "UNA" }, c));
        }

        [TestMethod]
        public void FamiliasVisibles_VentanaDeLosUltimosMesesHastaHoy()
        {
            var (desde, hasta) = ReglaFamiliasVisiblesClub.Ventana(HOY, 12);
            Assert.AreEqual(new DateTime(2026, 2, 15), desde);
            Assert.AreEqual(new DateTime(2027, 2, 16), hasta, "lo facturado hoy cuenta (hasta exclusivo)");
        }

        [TestMethod]
        public void ComprasFamilia_Sql_LasMismasLineasQueElClub_ConAparatos()
        {
            string sql = RepositorioClubSql.SqlComprasFamilia(3);
            StringAssert.Contains(sql, RepositorioClubSql.FILTRO_LINEAS_COMPRAS, "el mismo filtro de líneas que la foto");
            Assert.IsFalse(sql.Contains("@grupoAparatos"), "aquí los aparatos sí cuentan");
            StringAssert.Contains(sql, "l.[Nº Cliente] IN (@f0, @f1, @f2)");
            StringAssert.Contains(sql, "WITH (NOLOCK)");
            StringAssert.Contains(sql, "GROUP BY RTRIM(l.[Nº Cliente]), RTRIM(l.Familia)");
        }

        [TestMethod]
        public void Parametros_PorDefectoYDesdeLasFilas()
        {
            ParametrosClub defecto = ParametrosClub.Desde(new Dictionary<string, string>());
            Assert.IsFalse(defecto.MaterialesDifusion, "sin fila, apagado");
            Assert.AreEqual("https://nuevavisionsp.sharepoint.com/sites/comitecoordinacion", defecto.MaterialesSitio);
            Assert.IsNull(defecto.MaterialesBiblioteca);
            Assert.AreEqual("RRSS Clientas", defecto.MaterialesCarpeta);
            Assert.AreEqual(3, defecto.MaterialesMeses);

            ParametrosClub p = ParametrosClub.Desde(new Dictionary<string, string>
            {
                ["Club.MaterialesDifusion"] = "1",
                ["Club.MaterialesBiblioteca"] = "Documentos",
                ["Club.MaterialesCarpeta"] = "/Otra carpeta/",
                ["Club.MaterialesMeses"] = "99"
            });
            Assert.IsTrue(p.MaterialesDifusion);
            Assert.AreEqual("Documentos", p.MaterialesBiblioteca);
            Assert.AreEqual("Otra carpeta", p.MaterialesCarpeta);
            Assert.AreEqual(3, p.MaterialesMeses, "fuera de rango, por defecto");
            Assert.AreEqual(200m, defecto.MaterialesMinimoFamilia, "sin fila, 200");
            Assert.AreEqual(12, defecto.MaterialesMesesCompras, "sin fila, 12");
            ParametrosClub q = ParametrosClub.Desde(new Dictionary<string, string>
            {
                ["Club.MaterialesMinimoFamilia"] = "150,5",
                ["Club.MaterialesMesesCompras"] = "6"
            });
            Assert.AreEqual(150.5m, q.MaterialesMinimoFamilia);
            Assert.AreEqual(6, q.MaterialesMesesCompras);
            Assert.AreEqual(0m, ParametrosClub.Desde(new Dictionary<string, string> { ["Club.MaterialesMinimoFamilia"] = "0" }).MaterialesMinimoFamilia);
            Assert.AreEqual(-1m, ParametrosClub.Desde(new Dictionary<string, string> { ["Club.MaterialesMinimoFamilia"] = "-1" }).MaterialesMinimoFamilia);
            Assert.AreEqual(12, ParametrosClub.Desde(new Dictionary<string, string> { ["Club.MaterialesMesesCompras"] = "0" }).MaterialesMesesCompras);
            CollectionAssert.Contains(ParametrosClub.Claves.ToList(), "Club.MaterialesMinimoFamilia");
            Assert.IsFalse(ParametrosClub.Desde(new Dictionary<string, string> { ["Club.MaterialesDifusion"] = "si" }).MaterialesDifusion);
        }

        // ------------------------------------------------------------------ el servicio con dobles

        private class LectorFalso : ILectorMaterialesClub
        {
            public Func<LecturaMaterialesClub> Lectura { get; set; }
            public int Lecturas { get; private set; }
            public List<string> MesesPedidos { get; } = new List<string>();
            public List<string> Descargados { get; } = new List<string>();
            public Func<string, DescargaMaterialClub> Descarga { get; set; }

            public string Descripcion => "Aplicación de prueba";

            public Task<LecturaMaterialesClub> Leer(UbicacionMaterialesClub ubicacion, Func<string, bool> leerMes)
            {
                Lecturas++;
                LecturaMaterialesClub l = Lectura();
                if (l.Estado == EstadoLecturaMaterialesClub.Ok)
                {
                    // Como Graph: solo baja a los meses que se piden
                    var pedidos = new HashSet<string>(l.Elementos.Where(e => !e.Ruta.Contains("/") && e.EsCarpeta && leerMes(e.Nombre)).Select(e => e.Nombre));
                    MesesPedidos.Clear();
                    MesesPedidos.AddRange(pedidos.OrderBy(x => x));
                    l = new LecturaMaterialesClub
                    {
                        Estado = l.Estado,
                        DriveId = l.DriveId,
                        LeidoUtc = l.LeidoUtc,
                        Elementos = l.Elementos.Where(e => !e.Ruta.Contains("/") || pedidos.Contains(e.Ruta.Split('/')[0])).ToList()
                    };
                }
                return Task.FromResult(l);
            }

            public List<string> MiniaturasPedidas { get; } = new List<string>();
            public Func<DescargaMaterialClub> Mini { get; set; } = () => new DescargaMaterialClub
            {
                Estado = EstadoLecturaMaterialesClub.Ok, Contenido = new MemoryStream(new byte[] { 7, 8 }), Mime = "image/jpeg"
            };

            public Task<DescargaMaterialClub> Miniatura(string driveId, string id, TamanoMiniaturaClub tamano)
            {
                MiniaturasPedidas.Add($"{driveId}|{id}|{tamano}");
                return Task.FromResult(Mini());
            }

            public Task<DescargaMaterialClub> Descargar(string driveId, string id)
            {
                Descargados.Add(driveId + "|" + id);
                return Task.FromResult(Descarga?.Invoke(id) ?? new DescargaMaterialClub
                {
                    Estado = EstadoLecturaMaterialesClub.Ok,
                    Contenido = new MemoryStream(Encoding.UTF8.GetBytes("contenido")),
                    Tamano = 9,
                    Mime = "application/octet-stream"
                });
            }
        }

        private class ComprasFalsas : ILectorComprasFamiliaClub
        {
            public Func<List<CompraFamiliaClub>> Filas { get; set; } = () => new List<CompraFamiliaClub>
            {
                new CompraFamiliaClub { Cliente = "1000", Familia = "ANU", Compras = 500m },
                new CompraFamiliaClub { Cliente = "1000", Familia = "UNA", Compras = 300m }
            };
            public int Lecturas { get; private set; }
            public List<IReadOnlyCollection<string>> Fichas { get; } = new List<IReadOnlyCollection<string>>();
            public List<(DateTime Desde, DateTime Hasta)> Ventanas { get; } = new List<(DateTime, DateTime)>();

            public List<CompraFamiliaClub> LeerComprasPorFamilia(string empresa, IReadOnlyCollection<string> fichas, DateTime desde, DateTime hasta)
            {
                Lecturas++;
                Fichas.Add(fichas);
                Ventanas.Add((desde, hasta));
                return Filas();
            }
        }

        private static LecturaMaterialesClub LecturaOk() =>
            new LecturaMaterialesClub { Estado = EstadoLecturaMaterialesClub.Ok, DriveId = "b!drive", Elementos = Arbol(), LeidoUtc = DateTime.UtcNow };

        private class Montaje
        {
            public ServicioMaterialesClub Servicio;
            public LectorFalso Lector;
            public IServicioClub Club;
            public ILectorFamiliasMaterialesClub Familias;
            public List<Exception> Errores = new List<Exception>();
            public Dictionary<string, string> Parametros;
            public ComprasFalsas Compras;
        }

        private static Montaje Montar(bool encendido = true, NivelVigenteClub nivel = null, bool conLector = true)
        {
            var m = new Montaje
            {
                Lector = new LectorFalso { Lectura = LecturaOk },
                Club = A.Fake<IServicioClub>(),
                Familias = A.Fake<ILectorFamiliasMaterialesClub>(),
                Parametros = new Dictionary<string, string> { ["Club.Activo"] = "1" },
                Compras = new ComprasFalsas()
            };
            if (encendido)
            {
                m.Parametros["Club.MaterialesDifusion"] = "1";
            }
            A.CallTo(() => m.Club.NivelVigente(A<string>._, A<string>._))
                .Returns(nivel ?? new NivelVigenteClub { Nivel = NivelClub.Oro, Sabido = true, Titular = "1000" });
            A.CallTo(() => m.Familias.Leer(A<string>._)).Returns(Familias());
            m.Servicio = new ServicioMaterialesClub(e => ParametrosClub.Desde(m.Parametros), m.Club, conLector ? m.Lector : null, m.Familias,
                () => HOY, ex => m.Errores.Add(ex), new CacheMaterialesClub(), compras: m.Compras,
                fichas: (e, c) => new FichasClientaClub { Titular = "1000", Fichas = new List<string> { "1000", "2000" } });
            return m;
        }

        [TestMethod]
        public async Task Leer_Apagado_NiPreguntaElNivelNiLeeSharePoint()
        {
            Montaje m = Montar(encendido: false);
            MaterialesClubDTO r = await m.Servicio.Leer("1", "1000");
            Assert.AreEqual("Apagado", r.Estado);
            Assert.IsFalse(r.Disponible);
            Assert.AreEqual(ServicioMaterialesClub.MENSAJE_APAGADO, r.Motivo);
            Assert.AreEqual(0, r.Meses.Count);
            A.CallTo(() => m.Club.NivelVigente(A<string>._, A<string>._)).MustNotHaveHappened();
            Assert.AreEqual(0, m.Lector.Lecturas);
        }

        [TestMethod]
        public async Task Leer_SinNivelNoSabidoOEnPausa_SinMateriales()
        {
            Montaje sin = Montar(nivel: new NivelVigenteClub { Nivel = NivelClub.Ninguno, Sabido = true });
            Assert.AreEqual("SinNivel", (await sin.Servicio.Leer("1", "1000")).Estado);
            Montaje noSabido = Montar(nivel: new NivelVigenteClub { Nivel = NivelClub.Platino, Sabido = false });
            Assert.AreEqual("SinNivel", (await noSabido.Servicio.Leer("1", "1000")).Estado, "club apagado o antes de la fecha: NivelVigente no lo sabe");
            Montaje pausa = Montar(nivel: new NivelVigenteClub { Nivel = NivelClub.Platino, Sabido = true, Suspendido = true });
            MaterialesClubDTO r = await pausa.Servicio.Leer("1", "1000");
            Assert.AreEqual("Suspendida", r.Estado);
            Assert.AreEqual("Platino", r.Nivel);
            Assert.AreEqual(ServicioMaterialesClub.MENSAJE_SUSPENDIDA, r.Motivo);
            Assert.AreEqual(0, sin.Lector.Lecturas + noSabido.Lector.Lecturas + pausa.Lector.Lecturas);
        }

        [TestMethod]
        public async Task Leer_Socia_MesesVisiblesConSusFamiliasYFicheros_YCacheDe15Minutos()
        {
            Montaje m = Montar();
            MaterialesClubDTO r = await m.Servicio.Leer("1", "1000");

            Assert.AreEqual("Ok", r.Estado);
            Assert.IsTrue(r.Disponible);
            Assert.IsNull(r.Motivo);
            Assert.AreEqual("Oro", r.Nivel);
            CollectionAssert.AreEqual(new[] { "2027-01 Enero", "2027-02 Febrero" }, m.Lector.MesesPedidos, "a SharePoint solo se le piden los meses visibles");
            CollectionAssert.AreEqual(new[] { "2027-02", "2027-01" }, r.Meses.Select(x => x.Mes).ToArray(), "ni marzo (futuro) ni noviembre (fuera de la ventana)");
            Assert.AreEqual("Febrero 2027", r.Meses[0].Nombre);
            CollectionAssert.AreEqual(new[] { "Todas las marcas", "anubis  barcelona", "UÑAS MEDICAS" }, r.Meses[0].Familias.Select(f => f.Nombre).ToArray(),
                "sin las carpetas que no casan ni las vacías");
            FamiliaMaterialesClubDTO anubis = r.Meses[0].Familias[1];
            Assert.AreEqual("ANU", anubis.Familia);
            Assert.IsFalse(anubis.TodasLasMarcas);
            FicheroMaterialClubDTO a = anubis.Ficheros[0];
            Assert.AreEqual("2027-02 Febrero/anubis  barcelona/a.JPG", a.Ruta);
            Assert.AreEqual("api/Club/Materiales/Descargar?ruta=2027-02%20Febrero%2Fanubis%20%20barcelona%2Fa.JPG", a.Descargar);
            Assert.AreEqual("Imagen", a.Tipo);

            await m.Servicio.Leer("1", "1001");
            Assert.AreEqual(1, m.Lector.Lecturas, "la segunda petición sale de la caché");
            A.CallTo(() => m.Familias.Leer("1")).MustHaveHappenedOnceExactly();
            Assert.AreEqual(0, m.Errores.Count);
        }

        [TestMethod]
        public async Task Leer_SinMateriales_DisponibleConAviso()
        {
            Montaje m = Montar();
            m.Lector.Lectura = () => new LecturaMaterialesClub { Estado = EstadoLecturaMaterialesClub.Ok, DriveId = "b!d", Elementos = { Carpeta("2027-02 Febrero") } };
            MaterialesClubDTO r = await m.Servicio.Leer("1", "1000");
            Assert.AreEqual("Ok", r.Estado);
            Assert.IsTrue(r.Disponible);
            Assert.AreEqual(ServicioMaterialesClub.MENSAJE_SIN_MATERIALES, r.Motivo);
        }

        [TestMethod]
        public async Task Leer_SinPermisoDeGraph_NoDisponible_YElmahUnaSolaVezMientrasSigaIgual()
        {
            Montaje m = Montar();
            m.Lector.Lectura = () => LecturaMaterialesClub.Fallo(EstadoLecturaMaterialesClub.SinPermiso, "Graph ha contestado 403", 403);

            MaterialesClubDTO r = await m.Servicio.Leer("1", "1000");
            Assert.AreEqual("NoDisponible", r.Estado);
            Assert.AreEqual(ServicioMaterialesClub.MENSAJE_NO_DISPONIBLE, r.Motivo);
            Assert.AreEqual(0, r.Meses.Count);
            await m.Servicio.Leer("1", "1000");
            Assert.AreEqual(1, m.Lector.Lecturas, "el fallo también se guarda (2 minutos)");
            DiagnosticoMaterialesClubDTO d = await m.Servicio.Diagnostico("1", refrescar: true);
            await m.Servicio.Diagnostico("1", refrescar: true);
            Assert.AreEqual(3, m.Lector.Lecturas);
            Assert.AreEqual("SinPermiso", d.Estado);
            Assert.AreEqual(403, d.Http);
            Assert.AreEqual(1, m.Errores.Count, "una sola línea en ELMAH mientras siga igual");
            StringAssert.Contains(m.Errores[0].Message, "[Materiales de difusión]");

            m.Lector.Lectura = LecturaOk;
            Assert.AreEqual("Ok", (await m.Servicio.Diagnostico("1", refrescar: true)).Estado);
            m.Lector.Lectura = () => LecturaMaterialesClub.Fallo(EstadoLecturaMaterialesClub.SinPermiso, "otra vez", 403);
            await m.Servicio.Diagnostico("1", refrescar: true);
            Assert.AreEqual(2, m.Errores.Count, "tras arreglarse, si vuelve a fallar, se apunta otra vez");
        }

        [TestMethod]
        public async Task Leer_SinCredenciales_LectorQueLanzaOFamiliasQueFallan_NuncaRompe()
        {
            Montaje sinLector = Montar(conLector: false);
            Assert.AreEqual("NoDisponible", (await sinLector.Servicio.Leer("1", "1000")).Estado);
            DiagnosticoMaterialesClubDTO d = await sinLector.Servicio.Diagnostico("1", false);
            Assert.AreEqual("SinConfiguracion", d.Estado);
            Assert.IsNull(d.Aplicacion);
            Assert.AreEqual(1, sinLector.Errores.Count);

            Montaje lanza = Montar();
            lanza.Lector.Lectura = () => throw new InvalidOperationException("red caída");
            Assert.AreEqual("NoDisponible", (await lanza.Servicio.Leer("1", "1000")).Estado);

            Montaje familias = Montar();
            A.CallTo(() => familias.Familias.Leer(A<string>._)).Throws(new Exception("BD caída"));
            Assert.AreEqual("NoDisponible", (await familias.Servicio.Leer("1", "1000")).Estado, "sin familias, todo saldría sin casar: mejor nada");
            Assert.AreEqual(1, familias.Errores.Count);
        }

        // Carlos 22/12/26: descargar cuenta como beneficio disfrutado, una vez por mes y marca
        [TestMethod]
        public async Task Descargar_ApuntaElBeneficio_ConLaMismaReferenciaPorMesYMarca_YSoloSiSeDescarga()
        {
            Montaje m = Montar();
            var apuntes = new List<ApunteBeneficioClub>();
            m.Servicio.ApuntarBeneficio = apuntes.Add;

            (await m.Servicio.Descargar("1", "1000", "2027-02 Febrero/anubis  barcelona/a.JPG")).Descarga.Dispose();
            (await m.Servicio.Descargar("1", "1000", "2027-02 FEBRERO/Anubis  Barcelona/A.jpg")).Descarga.Dispose();
            Assert.AreEqual(404, (await m.Servicio.Descargar("1", "1000", "2027-02 Febrero/anubis  barcelona/otra.jpg")).Http);

            Assert.AreEqual(2, apuntes.Count, "solo las descargas hechas");
            Assert.AreEqual(ClavesBeneficioClub.CONTENIDO_REDES, apuntes[0].Clave);
            Assert.AreEqual("1000", apuntes[0].Cliente);
            Assert.AreEqual("1000", apuntes[0].Titular);
            Assert.AreEqual("Oro", apuntes[0].Nivel);
            Assert.AreEqual("Materiales 2027-02 anubis  barcelona", apuntes[0].Referencia);
            Assert.AreEqual(apuntes[0].Referencia, apuntes[1].Referencia, "la referencia hace que el registro no lo duplique");
            StringAssert.Contains(apuntes[0].Detalle, "Febrero 2027");

            m.Servicio.ApuntarBeneficio = a => throw new InvalidOperationException("registro caído");
            ResultadoDescargaMaterialClub aunAsi = await m.Servicio.Descargar("1", "1000", "2027-02 Febrero/anubis  barcelona/a.JPG");
            Assert.AreEqual(200, aunAsi.Http, "si el registro falla, la descarga sale igual");
            aunAsi.Descarga.Dispose();
        }

        [TestMethod]
        public async Task Descargar_PorLaApi_SoloLoQueLaClientaVe()
        {
            Montaje m = Montar();
            ResultadoDescargaMaterialClub ok = await m.Servicio.Descargar("1", "1000", "2027-02 Febrero/anubis  barcelona/a.JPG");
            Assert.AreEqual(200, ok.Http);
            Assert.AreEqual("a.JPG", ok.Nombre);
            Assert.AreEqual("image/jpeg", ok.Descarga.Mime, "application/octet-stream de Graph se cambia por el de la extensión");
            Assert.AreEqual("contenido", new StreamReader(ok.Descarga.Contenido).ReadToEnd());
            Assert.AreEqual("b!drive|" + Arbol().Single(e => e.Ruta == "2027-02 Febrero/anubis  barcelona/a.JPG").Id, m.Lector.Descargados.Single());
            ok.Descarga.Dispose();

            Assert.AreEqual(200, (await m.Servicio.Descargar("1", "1000", "2027-02 FEBRERO/Anubis  Barcelona/A.jpg")).Http, "SharePoint no distingue mayúsculas");

            foreach (string noSuya in new[]
            {
                "2027-03 Marzo/Anubis Barcelona/futuro.jpg",          // mes futuro
                "2026-11 Noviembre/Todas las marcas/viejo.jpg",       // fuera de la ventana
                "2027-02 Febrero/Germaine/x.jpg",                     // carpeta sin familia
                "2027-02 Febrero/anubis  barcelona/notas.docx",       // tipo no admitido
                "2027-02 Febrero/anubis  barcelona/otra.jpg"          // no existe
            })
            {
                ResultadoDescargaMaterialClub r = await m.Servicio.Descargar("1", "1000", noSuya);
                Assert.AreEqual(404, r.Http, noSuya);
                Assert.AreEqual(ServicioMaterialesClub.MENSAJE_NO_ENCONTRADO, r.Mensaje);
            }
            Assert.AreEqual(400, (await m.Servicio.Descargar("1", "1000", "../../web.config/x")).Http);
            Assert.AreEqual(2, m.Lector.Descargados.Count, "nada que no salga del catálogo llega a SharePoint");
        }

        [TestMethod]
        public async Task Descargar_ApagadoSinNivelOSharePointCaido()
        {
            const string ruta = "2027-02 Febrero/anubis  barcelona/a.JPG";
            Assert.AreEqual(403, (await Montar(encendido: false).Servicio.Descargar("1", "1000", ruta)).Http);
            Assert.AreEqual(403, (await Montar(nivel: new NivelVigenteClub { Sabido = true }).Servicio.Descargar("1", "1000", ruta)).Http);

            Montaje caido = Montar();
            caido.Lector.Lectura = () => LecturaMaterialesClub.Fallo(EstadoLecturaMaterialesClub.Error, "500", 500);
            Assert.AreEqual(503, (await caido.Servicio.Descargar("1", "1000", ruta)).Http);

            Montaje borrado = Montar();
            borrado.Lector.Descarga = id => new DescargaMaterialClub { Estado = EstadoLecturaMaterialesClub.NoEncontrado, Http = 404 };
            Assert.AreEqual(404, (await borrado.Servicio.Descargar("1", "1000", ruta)).Http);
            await borrado.Servicio.Leer("1", "1000");
            Assert.AreEqual(2, borrado.Lector.Lecturas, "si lo han quitado de SharePoint, se vuelve a leer");

            Montaje falla = Montar();
            falla.Lector.Descarga = id => new DescargaMaterialClub { Estado = EstadoLecturaMaterialesClub.Error, Http = 500, Motivo = "x" };
            ResultadoDescargaMaterialClub r = await falla.Servicio.Descargar("1", "1000", ruta);
            Assert.AreEqual(503, r.Http);
            Assert.AreEqual(ServicioMaterialesClub.MENSAJE_DESCARGA_FALLA, r.Mensaje);
            Assert.AreEqual(1, falla.Errores.Count);
        }

        [TestMethod]
        public async Task Diagnostico_ConElInterruptorApagado_VeLoQueSePreparaYLoQueNoCasa()
        {
            Montaje m = Montar(encendido: false);
            DiagnosticoMaterialesClubDTO d = await m.Servicio.Diagnostico("1", false);
            Assert.IsFalse(d.Interruptor);
            Assert.IsTrue(d.ClubActivo);
            Assert.AreEqual("Ok", d.Estado);
            Assert.AreEqual("2027-02", d.MesEnCurso);
            Assert.AreEqual("RRSS Clientas", d.Carpeta);
            Assert.AreEqual("Aplicación de prueba", d.Aplicacion);
            CollectionAssert.AreEqual(new[] { "2027-01 Enero", "2027-02 Febrero", "2027-03 Marzo" }, m.Lector.MesesPedidos, "también el futuro");
            CollectionAssert.AreEquivalent(new[] { "Germaine", "Anubiss" }, d.CarpetasSinFamilia.Select(c => c.Carpeta).ToArray());
            Assert.AreEqual(3, d.Ignorados.Count);
            Assert.IsTrue(d.MarcasCasadas.Any(x => x.Contains("familia ANU")));
            Assert.AreEqual(6, d.Ficheros);
            StringAssert.Contains(d.PermisoNecesario, "Sites.Selected");
            A.CallTo(() => m.Club.NivelVigente(A<string>._, A<string>._)).MustNotHaveHappened();
        }

        // ------------------------------------------------------------------ qué marcas ve (Alberto, 22/12/26), con el servicio

        [TestMethod]
        public async Task Leer_SoloLasMarcasQueCompraMasDelMinimo_SumandoSusFichas_YCacheDeSusCompras()
        {
            Montaje m = Montar();
            m.Compras.Filas = () => new List<CompraFamiliaClub>
            {
                new CompraFamiliaClub { Cliente = "1000", Familia = "ANU", Compras = 150m },
                new CompraFamiliaClub { Cliente = "2000", Familia = "ANU", Compras = 50.01m },
                new CompraFamiliaClub { Cliente = "2000", Familia = "UNA", Compras = 200m }
            };
            MaterialesClubDTO r = await m.Servicio.Leer("1", "1000");
            Assert.AreEqual("Ok", r.Estado);
            CollectionAssert.AreEqual(new[] { "Todas las marcas", "anubis  barcelona" }, r.Meses[0].Familias.Select(f => f.Nombre).ToArray(),
                "Anubis: 150 + 50,01 de sus dos fichas; Uñas: justo 200, no");
            CollectionAssert.AreEquivalent(new[] { "1000", "2000" }, m.Compras.Fichas.Single().ToArray(), "todas sus fichas, en una lectura");
            Assert.AreEqual((new DateTime(2026, 2, 15), new DateTime(2027, 2, 16)), m.Compras.Ventanas.Single(), "12 meses hasta hoy");

            await m.Servicio.Leer("1", "1000");
            (await m.Servicio.Descargar("1", "1000", "2027-02 Febrero/anubis  barcelona/a.JPG")).Descarga.Dispose();
            Assert.AreEqual(1, m.Compras.Lecturas, "sus compras salen de la caché (15 minutos)");
            await m.Servicio.Leer("1", "1001");
            Assert.AreEqual(2, m.Compras.Lecturas, "otra clienta, otra lectura");
        }

        [TestMethod]
        public async Task Leer_MinimoCero_TodasLasMarcasSinLeerCompras()
        {
            Montaje m = Montar();
            m.Parametros["Club.MaterialesMinimoFamilia"] = "0";
            m.Compras.Filas = () => new List<CompraFamiliaClub>();
            MaterialesClubDTO r = await m.Servicio.Leer("1", "1000");
            CollectionAssert.AreEqual(new[] { "Todas las marcas", "anubis  barcelona", "UÑAS MEDICAS" }, r.Meses[0].Familias.Select(f => f.Nombre).ToArray());
            Assert.AreEqual(0, m.Compras.Lecturas);
        }

        [TestMethod]
        public async Task Leer_ConMaterialesPeroDeMarcasQueNoCompra_OkSinMesesYMotivo()
        {
            Montaje m = Montar();
            m.Compras.Filas = () => new List<CompraFamiliaClub> { new CompraFamiliaClub { Cliente = "1000", Familia = "EVA", Compras = 900m } };
            m.Lector.Lectura = () => new LecturaMaterialesClub
            {
                Estado = EstadoLecturaMaterialesClub.Ok,
                DriveId = "b!d",
                Elementos = { Carpeta("2027-02 Febrero"), Carpeta("2027-02 Febrero/Anubis Barcelona"), Fichero("2027-02 Febrero/Anubis Barcelona/a.jpg") }
            };
            MaterialesClubDTO r = await m.Servicio.Leer("1", "1000");
            Assert.AreEqual("Ok", r.Estado);
            Assert.IsTrue(r.Disponible);
            Assert.AreEqual(0, r.Meses.Count);
            Assert.AreEqual(ServicioMaterialesClub.MENSAJE_SIN_MARCAS_SUYAS, r.Motivo);
            Assert.AreEqual(404, (await m.Servicio.Descargar("1", "1000", "2027-02 Febrero/Anubis Barcelona/a.jpg")).Http);
        }

        [TestMethod]
        public async Task Leer_ComprasQueFallan_SoloTodasLasMarcas_ONoDisponibleSiNoQuedaNada_NuncaRompe()
        {
            Montaje m = Montar();
            m.Compras.Filas = () => throw new InvalidOperationException("BD caída");
            MaterialesClubDTO r = await m.Servicio.Leer("1", "1000");
            Assert.AreEqual("Ok", r.Estado);
            CollectionAssert.AreEqual(new[] { "Todas las marcas" }, r.Meses[0].Familias.Select(f => f.Nombre).ToArray());
            Assert.AreEqual(1, m.Errores.Count);
            StringAssert.Contains(m.Errores[0].Message, "[Materiales de difusión]");
            StringAssert.Contains(m.Errores[0].Message, "BD caída");
            ResultadoDescargaMaterialClub d = await m.Servicio.Descargar("1", "1000", "2027-02 Febrero/anubis  barcelona/a.JPG");
            Assert.AreEqual(404, d.Http);
            Assert.AreEqual(ServicioMaterialesClub.MENSAJE_NO_ENCONTRADO, d.Mensaje);
            Assert.AreEqual(200, (await m.Servicio.Descargar("1", "1000", "2027-02 Febrero/Todas las marcas/san valentin.mp4")).Http);

            Montaje nada = Montar();
            nada.Compras.Filas = () => throw new InvalidOperationException("BD caída");
            nada.Lector.Lectura = () => new LecturaMaterialesClub
            {
                Estado = EstadoLecturaMaterialesClub.Ok,
                DriveId = "b!d",
                Elementos = { Carpeta("2027-02 Febrero"), Carpeta("2027-02 Febrero/Anubis Barcelona"), Fichero("2027-02 Febrero/Anubis Barcelona/a.jpg") }
            };
            MaterialesClubDTO sin = await nada.Servicio.Leer("1", "1000");
            Assert.AreEqual("NoDisponible", sin.Estado);
            Assert.AreEqual(ServicioMaterialesClub.MENSAJE_NO_DISPONIBLE, sin.Motivo);
            Assert.AreEqual("Oro", sin.Nivel);

            Montaje sinLector = Montar();
            sinLector.Servicio = new ServicioMaterialesClub(e => ParametrosClub.Desde(sinLector.Parametros), sinLector.Club, sinLector.Lector,
                sinLector.Familias, () => HOY, ex => sinLector.Errores.Add(ex), new CacheMaterialesClub());
            CollectionAssert.AreEqual(new[] { "Todas las marcas" }, (await sinLector.Servicio.Leer("1", "1000")).Meses[0].Familias.Select(f => f.Nombre).ToArray(),
                "sin lector de compras, lo mismo que si falla");
        }

        [TestMethod]
        public async Task Diagnostico_ConCliente_SusComprasElMinimoYQueMarcasVe()
        {
            Montaje m = Montar(encendido: false);
            DiagnosticoMaterialesClubDTO sin = await m.Servicio.Diagnostico("1", false);
            Assert.IsNull(sin.Clienta, "sin ?cliente=, como antes");
            Assert.AreEqual(200m, sin.MinimoFamilia);
            Assert.AreEqual(12, sin.MesesCompras);
            Assert.AreEqual(0, m.Compras.Lecturas);

            m.Compras.Filas = () => new List<CompraFamiliaClub>
            {
                new CompraFamiliaClub { Cliente = "1000", Familia = "ANU", Compras = 200m },
                new CompraFamiliaClub { Cliente = "2000", Familia = "UNA", Compras = 450m }
            };
            DiagnosticoMaterialesClubDTO d = await m.Servicio.Diagnostico("1", false, "1000");
            DiagnosticoClientaMaterialesClubDTO c = d.Clienta;
            Assert.IsNotNull(c);
            Assert.AreEqual("1000", c.Titular);
            CollectionAssert.AreEquivalent(new[] { "1000", "2000" }, c.Fichas);
            Assert.AreEqual(new DateTime(2026, 2, 15), c.Desde);
            Assert.AreEqual(new DateTime(2027, 2, 15), c.Hasta, "el último día que cuenta, hoy");
            Assert.AreEqual(200m, c.Minimo);
            Assert.IsTrue(c.ExigeCompras);
            Assert.IsTrue(c.ComprasLeidas);
            CollectionAssert.AreEqual(new[] { "UNA", "ANU" }, c.Compras.Select(x => x.Familia).ToArray(), "de la que más a la que menos");
            Assert.AreEqual("Uñas Médicas", c.Compras[0].Descripcion);
            Assert.IsTrue(c.Compras[0].SuperaMinimo);
            Assert.IsFalse(c.Compras[1].SuperaMinimo, "justo 200, no");
            MarcaDiagnosticoMaterialesClubDTO anubis = c.Marcas.Single(x => x.Mes == "2027-02 Febrero" && x.Familia == "ANU");
            Assert.IsFalse(anubis.Ve);
            StringAssert.StartsWith(anubis.Motivo, "No la ve:");
            Assert.IsTrue(c.Marcas.Single(x => x.Mes == "2027-02 Febrero" && x.Familia == "UNA").Ve);
            Assert.IsTrue(c.Marcas.Where(x => x.Carpeta == "Todas las marcas").All(x => x.Ve));
            Assert.IsTrue(c.Marcas.Any(x => x.Mes == "2027-03 Marzo"), "también lo que se está preparando");
        }

        // ------------------------------------------------------------------ el lector de Graph con un HttpMessageHandler falso

        private class HandlerFalso : HttpMessageHandler
        {
            public readonly List<HttpRequestMessage> Peticiones = new List<HttpRequestMessage>();
            public Func<HttpRequestMessage, HttpResponseMessage> Responder { get; set; }

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                Peticiones.Add(request);
                return Task.FromResult(Responder(request));
            }
        }

        private static HttpResponseMessage Json(string json, HttpStatusCode estado = HttpStatusCode.OK)
            => new HttpResponseMessage(estado) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

        private static string Item(string id, string nombre, bool carpeta, long tamano = 10) =>
            "{\"id\":\"" + id + "\",\"name\":\"" + nombre + "\",\"size\":" + tamano + ",\"lastModifiedDateTime\":\"2027-02-10T08:00:00Z\"," +
            (carpeta ? "\"folder\":{\"childCount\":1}" : "\"file\":{\"mimeType\":\"image/jpeg\"}") + "}";

        private static (LectorMaterialesClubGraph Lector, HandlerFalso Handler) Graph(Func<HttpRequestMessage, HttpResponseMessage> responder)
        {
            var handler = new HandlerFalso { Responder = responder };
            var lector = new LectorMaterialesClubGraph(new CredencialesAppGraph { Tenant = "t", ClientId = "c", Secreto = "s" }, "prueba",
                new HttpClient(handler), () => new DateTime(2027, 2, 15, 9, 0, 0, DateTimeKind.Utc));
            return (lector, handler);
        }

        private static bool EsToken(HttpRequestMessage r) => r.RequestUri.Host == "login.microsoftonline.com";

        private static UbicacionMaterialesClub Ubicacion() => UbicacionMaterialesClub.Desde(new ParametrosClub());

        [TestMethod]
        public async Task Graph_Leer_SitioBibliotecaRaizYSoloLosMesesQueSePiden_ConPaginas()
        {
            var (lector, handler) = Graph(r =>
            {
                if (EsToken(r))
                {
                    return Json("{\"access_token\":\"tok-1\",\"expires_in\":3599}");
                }
                string url = Uri.UnescapeDataString(r.RequestUri.AbsoluteUri);
                if (url.Contains("/sites/nuevavisionsp.sharepoint.com:/sites/comitecoordinacion"))
                {
                    return Json("{\"id\":\"nuevavisionsp.sharepoint.com,1111,2222\"}");
                }
                if (url.Contains("/sites/nuevavisionsp.sharepoint.com,1111,2222/drive?"))
                {
                    return Json("{\"id\":\"b!DRIVE\",\"name\":\"Documentos\"}");
                }
                if (url.Contains("/drives/b!DRIVE/root:/RRSS Clientas:/children") && !url.Contains("skiptoken"))
                {
                    return Json("{\"value\":[" + Item("RAIZ1", "LEEME.txt", false) + "," + Item("MES02", "2027-02 Febrero", true) + "]," +
                        "\"@odata.nextLink\":\"https://graph.microsoft.com/v1.0/drives/b!DRIVE/root:/RRSS%20Clientas:/children?$skiptoken=P2\"}");
                }
                if (url.Contains("skiptoken=P2"))
                {
                    return Json("{\"value\":[" + Item("MES03", "2027-03 Marzo", true) + "]}");
                }
                if (url.Contains("/items/MES02/children"))
                {
                    return Json("{\"value\":[" + Item("MARCA1", "Anubis Barcelona", true) + "]}");
                }
                if (url.Contains("/items/MARCA1/children"))
                {
                    return Json("{\"value\":[" + Item("FICH1", "a.jpg", false, 1234) + "]}");
                }
                return Json("{}", HttpStatusCode.InternalServerError);
            });

            LecturaMaterialesClub l = await lector.Leer(Ubicacion(), mes => mes.StartsWith("2027-02"));

            Assert.AreEqual(EstadoLecturaMaterialesClub.Ok, l.Estado, l.Motivo);
            Assert.AreEqual("b!DRIVE", l.DriveId);
            CollectionAssert.AreEqual(new[] { "LEEME.txt", "2027-02 Febrero", "2027-02 Febrero/Anubis Barcelona", "2027-02 Febrero/Anubis Barcelona/a.jpg", "2027-03 Marzo" },
                l.Elementos.Select(e => e.Ruta).ToArray());
            ElementoMaterialClub fichero = l.Elementos.Single(e => e.Id == "FICH1");
            Assert.IsFalse(fichero.EsCarpeta);
            Assert.AreEqual(1234, fichero.Tamano);
            Assert.IsTrue(l.Elementos.Single(e => e.Id == "MES03").EsCarpeta);
            Assert.IsFalse(handler.Peticiones.Any(r => r.RequestUri.AbsoluteUri.Contains("MES03")), "marzo no se pide");
            Assert.IsTrue(handler.Peticiones.Where(r => !EsToken(r)).All(r => r.Headers.Authorization.Parameter == "tok-1" && r.Method == HttpMethod.Get),
                "solo lectura y con el token de aplicación");
            Assert.IsTrue(handler.Peticiones.Any(r => r.RequestUri.AbsoluteUri.Contains("root:/RRSS%20Clientas:/children")));
            Assert.AreEqual(1, handler.Peticiones.Count(EsToken));
        }

        [TestMethod]
        public async Task Graph_Leer_403EsSinPermiso_404EsNoEncontrado_TokenQueFallaEsError()
        {
            var (prohibido, _) = Graph(r => EsToken(r) ? Json("{\"access_token\":\"t\",\"expires_in\":3599}") : Json("{\"error\":{}}", HttpStatusCode.Forbidden));
            LecturaMaterialesClub l = await prohibido.Leer(Ubicacion(), m => true);
            Assert.AreEqual(EstadoLecturaMaterialesClub.SinPermiso, l.Estado);
            Assert.AreEqual(403, l.Http);
            StringAssert.Contains(l.Motivo, "Sites.Selected");

            var (sinCarpeta, _) = Graph(r =>
            {
                if (EsToken(r))
                {
                    return Json("{\"access_token\":\"t\",\"expires_in\":3599}");
                }
                string url = r.RequestUri.AbsoluteUri;
                return url.Contains("/children") ? Json("{}", HttpStatusCode.NotFound)
                    : url.Contains("/drive?") ? Json("{\"id\":\"b!D\"}") : Json("{\"id\":\"h,1,2\"}");
            });
            l = await sinCarpeta.Leer(Ubicacion(), m => true);
            Assert.AreEqual(EstadoLecturaMaterialesClub.NoEncontrado, l.Estado);
            StringAssert.Contains(l.Motivo, "RRSS Clientas");

            var (sinToken, handler) = Graph(r => Json("{\"error\":\"invalid_client\"}", HttpStatusCode.Unauthorized));
            l = await sinToken.Leer(Ubicacion(), m => true);
            Assert.AreEqual(EstadoLecturaMaterialesClub.Error, l.Estado);
            StringAssert.Contains(l.Motivo, "token");
            Assert.AreEqual(1, handler.Peticiones.Count);
        }

        [TestMethod]
        public async Task Graph_BibliotecaConNombre_SeBuscaPorNombreODireccion()
        {
            var (lector, handler) = Graph(r =>
            {
                if (EsToken(r))
                {
                    return Json("{\"access_token\":\"t\",\"expires_in\":3599}");
                }
                string url = r.RequestUri.AbsoluteUri;
                if (url.Contains("/drives?"))
                {
                    return Json("{\"value\":[{\"id\":\"b!OTRA\",\"name\":\"Otra\",\"webUrl\":\"https://x/sites/y/Otra\"}," +
                        "{\"id\":\"b!DOCS\",\"name\":\"Documentos\",\"webUrl\":\"https://x/sites/y/Shared%20Documents\"}]}");
                }
                return url.Contains("/children") ? Json("{\"value\":[]}") : Json("{\"id\":\"h,1,2\"}");
            });
            var ubicacion = Ubicacion();
            ubicacion.Biblioteca = "Shared Documents";
            LecturaMaterialesClub l = await lector.Leer(ubicacion, m => true);
            Assert.AreEqual("b!DOCS", l.DriveId, l.Motivo);
            ubicacion.Biblioteca = "No existe";
            Assert.AreEqual(EstadoLecturaMaterialesClub.NoEncontrado, (await lector.Leer(ubicacion, m => true)).Estado);
        }

        [TestMethod]
        public async Task Graph_Descargar_ElContenidoYSusErrores()
        {
            var (lector, handler) = Graph(r =>
            {
                if (EsToken(r))
                {
                    return Json("{\"access_token\":\"t\",\"expires_in\":3599}");
                }
                if (r.RequestUri.AbsoluteUri.EndsWith("/drives/b!D/items/FICH1/content"))
                {
                    var bien = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(new byte[] { 1, 2, 3 }) };
                    bien.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("image/jpeg");
                    return bien;
                }
                return Json("{}", HttpStatusCode.NotFound);
            });
            using (DescargaMaterialClub d = await lector.Descargar("b!D", "FICH1"))
            {
                Assert.AreEqual(EstadoLecturaMaterialesClub.Ok, d.Estado);
                Assert.AreEqual("image/jpeg", d.Mime);
                Assert.AreEqual(3, d.Tamano);
                var copia = new MemoryStream();
                d.Contenido.CopyTo(copia);
                CollectionAssert.AreEqual(new byte[] { 1, 2, 3 }, copia.ToArray());
            }
            Assert.AreEqual(EstadoLecturaMaterialesClub.NoEncontrado, (await lector.Descargar("b!D", "BORRADO")).Estado);
            int antes = handler.Peticiones.Count;
            Assert.AreEqual(EstadoLecturaMaterialesClub.NoEncontrado, (await lector.Descargar("b!D", "../../x")).Estado);
            Assert.AreEqual(antes, handler.Peticiones.Count, "un id raro ni se pide");
        }

        [TestMethod]
        public void Graph_Configuracion_PropiaOLaDelBuzonDeCompras()
        {
            Assert.IsNull(LectorMaterialesClubGraph.DesdeConfiguracion(k => null));
            var compras = new Dictionary<string, string>
            {
                [ConfiguracionBuzonCompras.CLAVE_TENANT] = "t1",
                [ConfiguracionBuzonCompras.CLAVE_CLIENT_ID] = "app-compras",
                [ConfiguracionBuzonCompras.CLAVE_SECRETO] = "s1"
            };
            ILectorMaterialesClub l = LectorMaterialesClubGraph.DesdeConfiguracion(k => compras.TryGetValue(k, out string v) ? v : null);
            StringAssert.Contains(l.Descripcion, "app-compras");
            StringAssert.Contains(l.Descripcion, "ComprasBuzon*");
            Assert.IsFalse(l.Descripcion.Contains("s1"), "nunca el secreto");
            compras[LectorMaterialesClubGraph.CLAVE_TENANT] = "t2";
            compras[LectorMaterialesClubGraph.CLAVE_CLIENT_ID] = "app-club";
            compras[LectorMaterialesClubGraph.CLAVE_SECRETO] = "s2";
            StringAssert.Contains(LectorMaterialesClubGraph.DesdeConfiguracion(k => compras.TryGetValue(k, out string v) ? v : null).Descripcion, "app-club");
            Assert.AreEqual(("nuevavisionsp.sharepoint.com", "/sites/comitecoordinacion"),
                LectorMaterialesClubGraph.PartesSitio("nuevavisionsp.sharepoint.com/sites/comitecoordinacion/").Value);
            Assert.IsNull(LectorMaterialesClubGraph.PartesSitio(" "));
        }

        // ------------------------------------------------------------------ controlador y permisos

        private static IPrincipal Empleado(string nombre, params string[] grupos)
        {
            var claims = new List<Claim> { new Claim(ClaimTypes.Name, "NUEVAVISION\\" + nombre) };
            claims.AddRange(grupos.Select(g => new Claim(ClaimTypes.Role, "NUEVAVISION\\" + g)));
            return new ClaimsPrincipal(new ClaimsIdentity(claims, "prueba"));
        }

        private static IPrincipal ClienteTienda(string cliente) =>
            new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim(ClaimTypes.Name, "cliente@correo.es"), new Claim("cliente", cliente) }, "prueba"));

        private static (ClubController Controlador, Montaje Montaje) Controlador(IPrincipal usuario, bool encendido = true)
        {
            Montaje m = Montar(encendido);
            var servicioClub = new ServicioClub(() => A.Fake<IRepositorioClub>(), e => new Dictionary<string, string>(), () => HOY, ex => { });
            var controlador = new ClubController(servicioClub, A.Fake<IServicioVendedoresVisibles>(), A.Fake<IServicioVendedores>(), materiales: () => m.Servicio)
            {
                Request = new HttpRequestMessage(),
                Configuration = new HttpConfiguration(),
                User = usuario
            };
            return (controlador, m);
        }

        [TestMethod]
        public async Task Controlador_Materiales_LaClientaDelToken_YSoloGestionParaProbar()
        {
            var (tienda, m) = Controlador(ClienteTienda("1000"));
            var ok = await tienda.GetMateriales() as OkNegotiatedContentResult<MaterialesClubDTO>;
            Assert.IsNotNull(ok);
            Assert.AreEqual("Ok", ok.Content.Estado);
            A.CallTo(() => m.Club.NivelVigente("1", "1000")).MustHaveHappened();
            Assert.AreEqual(HttpStatusCode.Forbidden, ((NegotiatedContentResult<string>)await tienda.GetMateriales("2000")).StatusCode, "otra clienta, no");

            var (vendedor, _) = Controlador(Empleado("Vendedora", "Vendedores"));
            Assert.AreEqual(HttpStatusCode.Forbidden, ((NegotiatedContentResult<string>)await vendedor.GetMateriales("1000")).StatusCode);
            var (informatica, _) = Controlador(Empleado("Carlos", Constantes.GruposSeguridad.INFORMATICA));
            Assert.IsInstanceOfType(await informatica.GetMateriales(), typeof(BadRequestErrorMessageResult));
            Assert.IsInstanceOfType(await informatica.GetMateriales("1000"), typeof(OkNegotiatedContentResult<MaterialesClubDTO>));

            var (apagado, _) = Controlador(ClienteTienda("1000"), encendido: false);
            var r = await apagado.GetMateriales() as OkNegotiatedContentResult<MaterialesClubDTO>;
            Assert.AreEqual("Apagado", r.Content.Estado, "apagado: 200 con «no disponible», como Mi club");
        }

        [TestMethod]
        public async Task Controlador_Descargar_ElFicheroPasaPorLaApi()
        {
            var (tienda, m) = Controlador(ClienteTienda("1000"));
            var r = await tienda.GetDescargarMaterial("2027-02 Febrero/UÑAS MEDICAS/catalogo.pdf") as ResponseMessageResult;
            Assert.IsNotNull(r);
            Assert.AreEqual(HttpStatusCode.OK, r.Response.StatusCode);
            Assert.AreEqual("application/pdf", r.Response.Content.Headers.ContentType.MediaType);
            Assert.AreEqual("attachment", r.Response.Content.Headers.ContentDisposition.DispositionType);
            Assert.AreEqual("catalogo.pdf", r.Response.Content.Headers.ContentDisposition.FileNameStar);
            Assert.AreEqual("contenido", await r.Response.Content.ReadAsStringAsync());

            var malo = await tienda.GetDescargarMaterial("../../Web.config/x") as NegotiatedContentResult<string>;
            Assert.AreEqual(HttpStatusCode.BadRequest, malo.StatusCode);
            var noSuyo = await tienda.GetDescargarMaterial("2027-03 Marzo/Anubis Barcelona/futuro.jpg") as NegotiatedContentResult<string>;
            Assert.AreEqual(HttpStatusCode.NotFound, noSuyo.StatusCode);
            Assert.AreEqual(HttpStatusCode.Forbidden,
                ((NegotiatedContentResult<string>)await tienda.GetDescargarMaterial("2027-02 Febrero/UÑAS MEDICAS/catalogo.pdf", "2000")).StatusCode);

            var (apagado, _) = Controlador(ClienteTienda("1000"), encendido: false);
            var prohibido = await apagado.GetDescargarMaterial("2027-02 Febrero/UÑAS MEDICAS/catalogo.pdf") as NegotiatedContentResult<string>;
            Assert.AreEqual(HttpStatusCode.Forbidden, prohibido.StatusCode);
            Assert.AreEqual(ServicioMaterialesClub.MENSAJE_APAGADO, prohibido.Content);
        }

        // ------------------------------------------------------------------ miniaturas (Carlos 23/12/26)

        private const string RUTA_VIDEO = "2027-02 Febrero/Todas las marcas/san valentin.mp4";

        [TestMethod]
        public async Task Miniatura_NoCuentaComoDescargaNiComoBeneficio_YSeGuardaEnMemoriaPorTamano()
        {
            Montaje m = Montar();
            var apuntes = new List<ApunteBeneficioClub>();
            m.Servicio.ApuntarBeneficio = apuntes.Add;

            ResultadoMiniaturaMaterialClub r = await m.Servicio.Miniatura("1", "1000", RUTA_VIDEO, null);
            _ = await m.Servicio.Miniatura("1", "1000", RUTA_VIDEO, "pequena");
            Assert.AreEqual(200, r.Http);
            CollectionAssert.AreEqual(new byte[] { 7, 8 }, r.Contenido);
            Assert.AreEqual("image/jpeg", r.Mime);
            Assert.AreEqual(1, m.Lector.MiniaturasPedidas.Count, "la segunda, de memoria");
            _ = await m.Servicio.Miniatura("1", "1000", RUTA_VIDEO, "Mediana");
            StringAssert.EndsWith(m.Lector.MiniaturasPedidas.Last(), "|Mediana");

            Assert.AreEqual(0, apuntes.Count);
            Assert.AreEqual(0, m.Lector.Descargados.Count);
        }

        [TestMethod]
        public async Task Miniatura_LasMismasComprobacionesQueDescargar()
        {
            Montaje m = Montar();
            Assert.AreEqual(404, (await m.Servicio.Miniatura("1", "1000", "2027-03 Marzo/Anubis Barcelona/futuro.jpg", null)).Http);
            Assert.AreEqual(404, (await m.Servicio.Miniatura("1", "1000", "2027-02 Febrero/Germaine/x.jpg", null)).Http);
            Assert.AreEqual(400, (await m.Servicio.Miniatura("1", "1000", "../../web.config/x", null)).Http);
            Assert.AreEqual(400, (await m.Servicio.Miniatura("1", "1000", RUTA_VIDEO, "enorme")).Http);
            Assert.AreEqual(0, m.Lector.MiniaturasPedidas.Count);
            Assert.AreEqual(403, (await Montar(encendido: false).Servicio.Miniatura("1", "1000", RUTA_VIDEO, null)).Http);
            Assert.AreEqual(403, (await Montar(nivel: new NivelVigenteClub { Sabido = true }).Servicio.Miniatura("1", "1000", RUTA_VIDEO, null)).Http);
        }

        [TestMethod]
        public async Task Miniatura_SinEllaOConGraphCaido_404_YElmahUnaVez()
        {
            Montaje sin = Montar();
            sin.Lector.Mini = () => new DescargaMaterialClub { Estado = EstadoLecturaMaterialesClub.NoEncontrado, Http = 404 };
            Assert.AreEqual(404, (await sin.Servicio.Miniatura("1", "1000", RUTA_VIDEO, null)).Http);
            Assert.AreEqual(0, sin.Errores.Count, "no tener miniatura no es un fallo");

            Montaje falla = Montar();
            falla.Lector.Mini = () => new DescargaMaterialClub { Estado = EstadoLecturaMaterialesClub.Error, Http = 500, Motivo = "x" };
            Assert.AreEqual(404, (await falla.Servicio.Miniatura("1", "1000", RUTA_VIDEO, null)).Http);
            Assert.AreEqual(404, (await falla.Servicio.Miniatura("1", "1000", "2027-01 Enero/Todas las marcas/enero.jpg", null)).Http);
            Assert.AreEqual(2, falla.Lector.MiniaturasPedidas.Count);
            Assert.AreEqual(1, falla.Errores.Count);

            Montaje lanza = Montar();
            lanza.Lector.Mini = () => throw new IOException("corte");
            Assert.AreEqual(404, (await lanza.Servicio.Miniatura("1", "1000", RUTA_VIDEO, null)).Http);
            Assert.AreEqual(1, lanza.Errores.Count);

            Montaje caido = Montar();
            caido.Lector.Lectura = () => LecturaMaterialesClub.Fallo(EstadoLecturaMaterialesClub.Error, "500", 500);
            Assert.AreEqual(404, (await caido.Servicio.Miniatura("1", "1000", RUTA_VIDEO, null)).Http);
        }

        [TestMethod]
        public async Task Graph_Miniatura_ElTamanoEnLaUrl_Y404SiNoTiene()
        {
            var (lector, handler) = Graph(r =>
            {
                if (EsToken(r))
                {
                    return Json("{\"access_token\":\"t\",\"expires_in\":3599}");
                }
                return r.RequestUri.AbsoluteUri.EndsWith("/drives/b!D/items/F1/thumbnails/0/medium/content")
                    ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(new byte[] { 1 }) }
                    : Json("{}", HttpStatusCode.NotFound);
            });
            using (DescargaMaterialClub d = await lector.Miniatura("b!D", "F1", TamanoMiniaturaClub.Mediana))
            {
                Assert.AreEqual(EstadoLecturaMaterialesClub.Ok, d.Estado);
            }
            Assert.AreEqual(EstadoLecturaMaterialesClub.NoEncontrado, (await lector.Miniatura("b!D", "F1", TamanoMiniaturaClub.Pequena)).Estado);
            StringAssert.EndsWith(handler.Peticiones.Last().RequestUri.AbsoluteUri, "/thumbnails/0/small/content");
        }

        [TestMethod]
        public async Task Controlador_Miniatura_ImagenConCachePrivada_YOtraClientaNo()
        {
            var (tienda, _) = Controlador(ClienteTienda("1000"));
            var r = await tienda.GetMiniaturaMaterial(RUTA_VIDEO, "mediana") as ResponseMessageResult;
            Assert.AreEqual(HttpStatusCode.OK, r.Response.StatusCode);
            Assert.AreEqual("image/jpeg", r.Response.Content.Headers.ContentType.MediaType);
            Assert.IsTrue(r.Response.Headers.CacheControl.Private);
            Assert.AreEqual(HttpStatusCode.Forbidden, ((NegotiatedContentResult<string>)await tienda.GetMiniaturaMaterial(RUTA_VIDEO, null, "2000")).StatusCode);
        }

        [TestMethod]
        public async Task Controlador_Diagnostico_SoloDireccionEInformatica()
        {
            var (tienda, _) = Controlador(ClienteTienda("1000"));
            Assert.AreEqual(HttpStatusCode.Forbidden, ((NegotiatedContentResult<string>)await tienda.GetDiagnosticoMateriales()).StatusCode);
            var (vendedor, _) = Controlador(Empleado("Vendedora", "Vendedores"));
            Assert.AreEqual(HttpStatusCode.Forbidden, ((NegotiatedContentResult<string>)await vendedor.GetDiagnosticoMateriales()).StatusCode);
            var (direccion, _) = Controlador(Empleado("Alberto", Constantes.GruposSeguridad.DIRECCION), encendido: false);
            var ok = await direccion.GetDiagnosticoMateriales() as OkNegotiatedContentResult<DiagnosticoMaterialesClubDTO>;
            Assert.IsNotNull(ok);
            Assert.AreEqual(2, ok.Content.CarpetasSinFamilia.Count);
            Assert.IsNull(ok.Content.Clienta);
            var conCliente = await direccion.GetDiagnosticoMateriales(cliente: "1000") as OkNegotiatedContentResult<DiagnosticoMaterialesClubDTO>;
            Assert.AreEqual("1000", conCliente.Content.Clienta.Cliente);
        }
    }
}
