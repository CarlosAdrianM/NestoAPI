using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;
using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Controllers;
using NestoAPI.Infraestructure.Club;
using NestoAPI.Infraestructure.Vendedores;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Security.Principal;
using System.Threading.Tasks;
using System.Web.Http;
using System.Web.Http.Results;

namespace NestoAPI.Tests.Infrastructure.Club
{
    /// <summary>NestoAPI#918 (14/12/26): lo que necesita la pantalla «Club Oro y Platino» de Nesto. Todo aditivo.</summary>
    public partial class ClubTests
    {
        // ------------------------------------------------------------------ 1. quién puede aprobar (LA MISMA regla)

        private static ParametrosClub ConAprobadores(string calle = "Alberto", string telefono = "Manuel") =>
            ParametrosClub.Desde(new Dictionary<string, string> { ["Club.AprobadoresCalle"] = calle, ["Club.AprobadoresTelefono"] = telefono });

        [TestMethod]
        public void PuedeAprobar_PorEquipo_DireccionTodo_InformaticaYVendedorNo()
        {
            ParametrosClub p = ConAprobadores();

            Assert.IsTrue(ReglaPermisosClub.PuedeAprobar("NUEVAVISION\\Alberto", false, AprobadoresClub.CALLE, p));
            Assert.IsFalse(ReglaPermisosClub.PuedeAprobar("NUEVAVISION\\Alberto", false, AprobadoresClub.TELEFONO, p));
            Assert.IsTrue(ReglaPermisosClub.PuedeAprobar("Manuel", false, AprobadoresClub.TELEFONO, p));
            Assert.IsTrue(ReglaPermisosClub.PuedeAprobar("Carlos", true, AprobadoresClub.TELEFONO, p), "Dirección, cualquiera");

            PermisoAprobarClubDTO alberto = ReglaPermisosClub.Permiso("NUEVAVISION\\Alberto", false, false, p);
            Assert.IsTrue(alberto.PuedeAprobar);
            CollectionAssert.AreEqual(new[] { "Calle" }, alberto.Equipos);
            Assert.IsNull(alberto.Motivo);

            PermisoAprobarClubDTO manuel = ReglaPermisosClub.Permiso("Manuel", false, false, p);
            CollectionAssert.AreEqual(new[] { "Telefono" }, manuel.Equipos);

            PermisoAprobarClubDTO direccion = ReglaPermisosClub.Permiso("Carlos", true, true, p);
            CollectionAssert.AreEqual(new[] { "Calle", "Telefono" }, direccion.Equipos);
            Assert.IsTrue(direccion.EsDireccionOInformatica);

            PermisoAprobarClubDTO informatica = ReglaPermisosClub.Permiso("Ana", false, true, p);
            Assert.IsFalse(informatica.PuedeAprobar);
            Assert.IsTrue(informatica.EsDireccionOInformatica);
            Assert.AreEqual(0, informatica.Equipos.Count);
            StringAssert.StartsWith(informatica.Motivo, "Informática ve el club, pero no da el visto bueno");
            StringAssert.Contains(informatica.Motivo, "Alberto (clientas de vendedores de calle), Manuel (clientas de vendedor telefónico) y Dirección");

            PermisoAprobarClubDTO vendedor = ReglaPermisosClub.Permiso("Javier", false, false, p);
            Assert.IsFalse(vendedor.PuedeAprobar);
            Assert.IsFalse(vendedor.EsDireccionOInformatica);
            StringAssert.StartsWith(vendedor.Motivo, "Usted no puede dar el visto bueno");

            PermisoAprobarClubDTO sinListas = ReglaPermisosClub.Permiso("Javier", false, false, new ParametrosClub());
            StringAssert.Contains(sinListas.Motivo, "todavía no hay nadie en las listas");
        }

        [TestMethod]
        public void PuedeVerPantalla_AntesDeEntrarEnVigorSoloQuienApruebaYDireccionEInformatica_DespuesTodos()
        {
            // Sugerencia 1765 (Sancho): «todo el mundo tiene acceso a la pestaña platino y oro y no saben qué es»
            var p = new ParametrosClub { Activo = true, FechaVigor = new DateTime(2027, 1, 1) };
            p.AprobadoresCalle.Add("Alberto");
            DateTime antes = new DateTime(2026, 12, 23);
            DateTime elDia = new DateTime(2027, 1, 1);

            Assert.IsFalse(ReglaPermisosClub.Permiso("Javier", false, false, p, antes).PuedeVerPantalla, "un vendedor, todavía no");
            Assert.IsTrue(ReglaPermisosClub.Permiso("Alberto", false, false, p, antes).PuedeVerPantalla, "quien aprueba");
            Assert.IsTrue(ReglaPermisosClub.Permiso("Ana", false, true, p, antes).PuedeVerPantalla, "Informática, aunque no apruebe");
            Assert.IsTrue(ReglaPermisosClub.Permiso("Carlos", true, true, p, antes).PuedeVerPantalla, "Dirección");

            Assert.IsTrue(ReglaPermisosClub.Permiso("Javier", false, false, p, elDia).PuedeVerPantalla, "el día que entra en vigor, todos");

            p.Activo = false;
            Assert.IsFalse(ReglaPermisosClub.Permiso("Javier", false, false, p, elDia).PuedeVerPantalla, "con el club apagado, tampoco después");
        }

        [TestMethod]
        public void PuedeAprobar_EsLaMismaReglaQueAprobar_InformaticaFueraDeLaLista403()
        {
            var repo = new RepoFalso
            {
                Propuestas =
                {
                    new PropuestaClub { Id = 6, Empresa = "1", Cliente = "2", Tipo = TiposPropuestaClub.ALTA, NivelPropuesto = NivelClub.Oro,
                        Aprobador = AprobadoresClub.CALLE, Estado = EstadosPropuestaClub.PENDIENTE }
                }
            };
            ServicioClub servicio = Servicio(repo);

            Assert.AreEqual(403, servicio.Aprobar(6, "NUEVAVISION\\Ana", true).Http, "Informática fuera de la lista no aprueba");
            Assert.IsFalse(ReglaPermisosClub.Permiso("NUEVAVISION\\Ana", false, true, servicio.Parametros("1")).PuedeAprobar);
            Assert.AreEqual(200, servicio.Aprobar(6, "NUEVAVISION\\Alberto", true).Http);
            Assert.IsTrue(ReglaPermisosClub.Permiso("NUEVAVISION\\Alberto", false, false, servicio.Parametros("1")).PuedeAprobar);
        }

        [TestMethod]
        public void Controlador_PuedeAprobar_PorElToken()
        {
            var (alberto, _, _) = Controlador(Usuario("Alberto"));
            var r = alberto.GetPuedeAprobar() as OkNegotiatedContentResult<PermisoAprobarClubDTO>;
            Assert.IsTrue(r.Content.PuedeAprobar);
            CollectionAssert.AreEqual(new[] { "Calle" }, r.Content.Equipos);

            var (carlos, _, _) = Controlador(Usuario("Carlos", "Dirección"));
            var d = carlos.GetPuedeAprobar() as OkNegotiatedContentResult<PermisoAprobarClubDTO>;
            Assert.AreEqual(2, d.Content.Equipos.Count);
            Assert.IsTrue(d.Content.EsDireccionOInformatica);

            var (javier, _, _) = Controlador(Usuario("Javier"));
            var v = javier.GetPuedeAprobar() as OkNegotiatedContentResult<PermisoAprobarClubDTO>;
            Assert.IsFalse(v.Content.PuedeAprobar);
            Assert.IsNotNull(v.Content.Motivo);

            var (tienda, _, _) = Controlador(ClienteTienda("42178"));
            Assert.AreEqual(HttpStatusCode.Forbidden, (tienda.GetPuedeAprobar() as NegotiatedContentResult<string>).StatusCode);
        }

        [TestMethod]
        public void Controlador_PuedeAprobar_ConElClubApagadoYSinTablas_NoRompe()
        {
            var repo = new RepoFalso { Tablas = false };
            repo.Parametros["Club.Activo"] = "0";
            var (alberto, _, _) = Controlador(Usuario("Alberto"), repo);

            var r = alberto.GetPuedeAprobar() as OkNegotiatedContentResult<PermisoAprobarClubDTO>;

            Assert.IsTrue(r.Content.PuedeAprobar, "la lista inicial se aprueba antes de encender el club");
        }

        // ------------------------------------------------------------------ 1-3. propuestas: PuedeAprobarla, población, vendedor y vigencia

        private static RepoFalso RepoConPropuestas()
        {
            var repo = new RepoFalso
            {
                Propuestas =
                {
                    new PropuestaClub { Id = 5, Empresa = "1", Cliente = "1", Tipo = TiposPropuestaClub.ALTA, NivelPropuesto = NivelClub.Oro, Vendedor = "TEL",
                        Aprobador = AprobadoresClub.TELEFONO, Estado = EstadosPropuestaClub.PENDIENTE, Compras12Meses = 2600m, Minimo = 2500m },
                    new PropuestaClub { Id = 6, Empresa = "1", Cliente = "2", Tipo = TiposPropuestaClub.ALTA, NivelPropuesto = NivelClub.Oro, Vendedor = "JGP",
                        Aprobador = AprobadoresClub.CALLE, Estado = EstadosPropuestaClub.PENDIENTE, Compras12Meses = 2700m, Minimo = 2500m },
                    new PropuestaClub { Id = 7, Empresa = "1", Cliente = "3", Tipo = TiposPropuestaClub.ALTA, NivelPropuesto = NivelClub.Oro, Vendedor = "NUE",
                        Aprobador = AprobadoresClub.CALLE, Estado = EstadosPropuestaClub.PENDIENTE, Compras12Meses = 2800m, Minimo = 2500m }
                },
                Foto = Foto(HOY.Date,
                    new FotoClientaClub { Cliente = "1", Compras12Meses = 2600m, Vendedor = "TEL", NombreVendedor = "Teléfono Uno", Aprobador = AprobadoresClub.TELEFONO },
                    new FotoClientaClub { Cliente = "2", Compras12Meses = 2700m, Vendedor = "JGP", NombreVendedor = "Javier", Aprobador = AprobadoresClub.CALLE },
                    // la 3 cambió de vendedor: el de la foto no vale para la propuesta
                    new FotoClientaClub { Cliente = "3", Compras12Meses = 2800m, Vendedor = "OTR", NombreVendedor = "Otro", Aprobador = AprobadoresClub.CALLE },
                    new FotoClientaClub { Cliente = "4", Compras12Meses = 2100m, Vendedor = "JGP", NombreVendedor = "Javier", Aprobador = AprobadoresClub.CALLE }),
                Datos = new DatosClientasClub
                {
                    Poblaciones = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["1"] = "ALGETE", ["2"] = "MADRID", ["3"] = "TOLEDO", ["4"] = "GETAFE" },
                    NombresVendedor = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["NUE"] = "Nueva vendedora" }
                }
            };
            repo.Parametros["Club.AprobadoresTelefono"] = "Manuel";
            return repo;
        }

        [TestMethod]
        public void Propuestas_PuedeAprobarla_PorFila_SinConsultasPorFila()
        {
            RepoFalso repo = RepoConPropuestas();
            ServicioClub servicio = Servicio(repo);

            ListadoPropuestasClubDTO alberto = servicio.Propuestas("1", null, null, "NUEVAVISION\\Alberto");
            Assert.IsFalse(alberto.Pendientes.Single(x => x.Id == 5).PuedeAprobarla, "teléfono: Manuel");
            Assert.IsTrue(alberto.Pendientes.Single(x => x.Id == 6).PuedeAprobarla);

            ListadoPropuestasClubDTO direccion = servicio.Propuestas("1", null, null, "NUEVAVISION\\Carlos", esDireccion: true);
            Assert.IsTrue(direccion.Pendientes.All(x => x.PuedeAprobarla));

            ListadoPropuestasClubDTO sinUsuario = servicio.Propuestas("1", null, null);
            Assert.IsTrue(sinUsuario.Pendientes.All(x => !x.PuedeAprobarla), "sin usuario, nadie");
            Assert.AreEqual(0, repo.LecturasDatos, "el servicio no lee datos: eso es CompletarDatos, una vez por llamada");
        }

        [TestMethod]
        public async Task Controlador_Propuestas_PoblacionYNombreVendedor_UnaLecturaPorLlamada_YVigencia()
        {
            RepoFalso repo = RepoConPropuestas();
            var (controlador, _, _) = Controlador(Usuario("Alberto"), repo);

            var r = await controlador.GetPropuestas() as OkNegotiatedContentResult<ListadoPropuestasClubDTO>;

            Assert.AreEqual(1, repo.LecturasDatos, "una lectura para todas las filas");
            PropuestaClubDTO tel = r.Content.Pendientes.Single(x => x.Id == 5);
            Assert.AreEqual("Teléfono Uno", tel.NombreVendedor, "de la foto, mismo vendedor");
            Assert.AreEqual("ALGETE", tel.Poblacion);
            Assert.IsFalse(tel.PuedeAprobarla);
            Assert.IsTrue(r.Content.Pendientes.Single(x => x.Id == 6).PuedeAprobarla);
            PropuestaClubDTO cambio = r.Content.Pendientes.Single(x => x.Id == 7);
            Assert.AreEqual("Nueva vendedora", cambio.NombreVendedor, "otro vendedor que el de la foto: de la lectura");
            Assert.AreEqual("TOLEDO", cambio.Poblacion);
            CollectionAssert.AreEquivalent(new[] { "NUE" }, repo.VendedoresLeidos, "solo se leen los nombres que faltan");
            Assert.AreEqual("GETAFE", r.Content.CercaDeOro.Single().Poblacion, "las candidatas y «cerca de Oro» también");

            Assert.IsTrue(r.Content.Vigente);
            Assert.IsNull(r.Content.MotivoNoVigente);
            Assert.AreEqual(new DateTime(2027, 1, 1), r.Content.VigenteDesde);
        }

        [TestMethod]
        public async Task Controlador_Propuestas_ConElClubApagado_VigenteFalseConMotivo_YSinTablasNoLee()
        {
            RepoFalso repo = RepoConPropuestas();
            repo.Parametros["Club.Activo"] = "0";
            var (controlador, _, _) = Controlador(Usuario("Alberto"), repo);

            var r = await controlador.GetPropuestas() as OkNegotiatedContentResult<ListadoPropuestasClubDTO>;

            Assert.IsFalse(r.Content.Vigente);
            Assert.AreEqual(ReglaVigenciaClub.MOTIVO_APAGADO, r.Content.MotivoNoVigente);
            Assert.AreEqual(3, r.Content.Pendientes.Count, "las propuestas se ven y se aprueban antes de encenderlo (lista inicial)");

            ServicioClub.Invalidar();
            var sinTablas = new RepoFalso { Tablas = false };
            var (otro, _, _) = Controlador(Usuario("Alberto"), sinTablas);
            var vacio = await otro.GetPropuestas() as OkNegotiatedContentResult<ListadoPropuestasClubDTO>;
            Assert.AreEqual(ServicioClub.MENSAJE_SIN_TABLAS, vacio.Content.Aviso);
            Assert.AreEqual(0, sinTablas.LecturasDatos, "sin filas no se lee nada");
        }

        [TestMethod]
        public async Task Controlador_Miembros_ConPoblacion_YSiFallaLaLecturaSaleIgual()
        {
            var errores = new List<Exception>();
            var repo = new RepoFalso
            {
                Miembros = { Miembro("1", NivelClub.Oro), Miembro("2", NivelClub.Platino) },
                Foto = Foto(HOY.Date,
                    new FotoClientaClub { Cliente = "1", Compras12Meses = 2600m, Vendedor = "JGP", NombreVendedor = "Javier" },
                    new FotoClientaClub { Cliente = "2", Compras12Meses = 6000m, Vendedor = "JGP", NombreVendedor = "Javier" }),
                Datos = new DatosClientasClub { Poblaciones = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["1"] = "ALGETE" } }
            };
            var (controlador, _, _) = Controlador(Usuario("Carlos", "Dirección"), repo);

            var r = await controlador.GetMiembros() as OkNegotiatedContentResult<ListadoMiembrosClubDTO>;

            Assert.AreEqual(1, repo.LecturasDatos);
            Assert.AreEqual("ALGETE", r.Content.Miembros.Single(m => m.Cliente == "1").Poblacion);
            Assert.IsNull(r.Content.Miembros.Single(m => m.Cliente == "2").Poblacion);
            Assert.AreEqual(0, repo.VendedoresLeidos.Count, "el nombre del vendedor ya viene de la foto");
            Assert.AreEqual(new DateTime(2027, 1, 1), r.Content.VigenteDesde);

            ServicioClub.Invalidar();
            repo.LanzarAlLeerDatos = true;
            var controlador2 = new ClubController(Servicio(repo, errores: errores), A.Fake<IServicioVendedoresVisibles>(), A.Fake<IServicioVendedores>(),
                ahoraMadrid: () => HOY)
            { Request = new HttpRequestMessage(), Configuration = new HttpConfiguration(), User = Usuario("Carlos", "Dirección") };
            var sinPoblacion = await controlador2.GetMiembros() as OkNegotiatedContentResult<ListadoMiembrosClubDTO>;
            Assert.AreEqual(2, sinPoblacion.Content.Miembros.Count, "el listado no se rompe");
            Assert.IsTrue(sinPoblacion.Content.Miembros.All(m => m.Poblacion == null));
            Assert.AreEqual(2, repo.LecturasDatos, "lo ha intentado (a ELMAH como mucho cada 10 minutos, como el resto del club)");
            Assert.IsTrue(errores.Count <= 1);
        }

        [TestMethod]
        public void Dtos_LosCamposNuevosSonAditivos()
        {
            // Lo que ya estaba sigue (nombre y tipo); lo nuevo se suma.
            AssertPropiedad<PropuestaClubDTO>("Id", typeof(int));
            AssertPropiedad<PropuestaClubDTO>("Texto", typeof(string));
            AssertPropiedad<PropuestaClubDTO>("Vendedor", typeof(string));
            AssertPropiedad<PropuestaClubDTO>("PuedeAprobarla", typeof(bool));
            AssertPropiedad<PropuestaClubDTO>("NombreVendedor", typeof(string));
            AssertPropiedad<PropuestaClubDTO>("Poblacion", typeof(string));
            AssertPropiedad<MiembroClubDTO>("Poblacion", typeof(string));
            AssertPropiedad<MiembroClubDTO>("NombreVendedor", typeof(string));
            AssertPropiedad<ListadoPropuestasClubDTO>("Pendientes", typeof(List<PropuestaClubDTO>));
            AssertPropiedad<ListadoPropuestasClubDTO>("Vigente", typeof(bool));
            AssertPropiedad<ListadoPropuestasClubDTO>("MotivoNoVigente", typeof(string));
            AssertPropiedad<ListadoPropuestasClubDTO>("VigenteDesde", typeof(DateTime));
            AssertPropiedad<ListadoMiembrosClubDTO>("Vigente", typeof(bool));
            AssertPropiedad<ListadoMiembrosClubDTO>("VigenteDesde", typeof(DateTime));
            AssertPropiedad<ResultadoCambioClubDTO>("Mensaje", typeof(string));
        }

        private static void AssertPropiedad<T>(string nombre, Type tipo)
        {
            PropertyInfo p = typeof(T).GetProperty(nombre);
            Assert.IsNotNull(p, $"{typeof(T).Name}.{nombre}");
            Assert.AreEqual(tipo, p.PropertyType, $"{typeof(T).Name}.{nombre}");
        }

        [TestMethod]
        public void SqlDatosClientas_UnaIdaConLoQueHaya()
        {
            string ambos = RepositorioClubSql.SqlDatosClientas(2, 1);
            StringAssert.Contains(ambos, "(VALUES (@c0), (@c1))");
            StringAssert.Contains(ambos, "[Número] IN (@v0)");
            StringAssert.Contains(ambos, "ORDER BY cl.ClientePrincipal DESC, cl.Contacto");
            Assert.IsFalse(RepositorioClubSql.SqlDatosClientas(2, 0).Contains("Vendedores"));
            Assert.IsFalse(RepositorioClubSql.SqlDatosClientas(0, 3).Contains("VALUES"));
        }

        // ------------------------------------------------------------------ 4. desglose de compras (el mismo núcleo que la foto)

        [TestMethod]
        public void Desglose_LasDefinicionesSonLasDeLaFoto()
        {
            StringAssert.Contains(RepositorioClubSql.SQL_CIFRAS, RepositorioClubSql.FILTRO_LINEAS_COMPRAS);
            StringAssert.Contains(RepositorioClubSql.SQL_CIFRAS, RepositorioClubSql.NO_ES_APARATO);
            StringAssert.Contains(RepositorioClubSql.SQL_CIFRAS, RepositorioClubSql.FILTRO_IMPAGADOS);
            string desglose = RepositorioClubSql.SqlDesglose(2);
            StringAssert.Contains(desglose, RepositorioClubSql.FILTRO_LINEAS_COMPRAS);
            StringAssert.Contains(desglose, RepositorioClubSql.NO_ES_APARATO);
            StringAssert.Contains(desglose, RepositorioClubSql.FILTRO_IMPAGADOS);
            StringAssert.Contains(desglose, "l.[Nº Cliente] IN (@f0, @f1)");
            StringAssert.Contains(desglose, "e.[Número] IN (@f0, @f1)");
            // La foto sigue igual: producto, facturado, sin aparatos, empresa y espejo
            StringAssert.Contains(RepositorioClubSql.SQL_CIFRAS, "l.Estado >= 4 AND l.TipoLinea = 1");
            StringAssert.Contains(RepositorioClubSql.SQL_CIFRAS, "AND (l.Grupo IS NULL OR l.Grupo <> @grupoAparatos)");
        }

        [TestMethod]
        public void Desglose_PeriodoDeLaFoto_PorMesYPorFicha_AparatosAparte_EImpagados()
        {
            var repo = new RepoFalso
            {
                Miembros = { Miembro("37283", NivelClub.Oro) },
                Foto = Foto(HOY.Date, new FotoClientaClub { Cliente = "37283", Fichas = new List<string> { "37283", "42178" }, Compras12Meses = 2950m,
                    Nombre = "PELUQUERÍA ANA", Vendedor = "JGP", NombreVendedor = "Javier", Aprobador = AprobadoresClub.CALLE }),
                Desglose = new DesgloseComprasClub
                {
                    Existe = true,
                    Poblacion = "ALGETE",
                    Compras =
                    {
                        new CompraMesFichaClub { Cliente = "37283", Anio = 2026, Mes = 3, Compras = 1000m, Aparatos = 0m },
                        new CompraMesFichaClub { Cliente = "42178", Anio = 2026, Mes = 3, Compras = 500m, Aparatos = 3000m },
                        new CompraMesFichaClub { Cliente = "42178", Anio = 2027, Mes = 1, Compras = 1500m, Aparatos = 0m },
                        new CompraMesFichaClub { Cliente = "37283", Anio = 2027, Mes = 2, Compras = -50m, Aparatos = 0m }
                    },
                    Impagados =
                    {
                        new ImpagadoClubDTO { Cliente = "42178", Fecha = new DateTime(2026, 5, 4), Importe = 100m, Pendiente = 0m },
                        new ImpagadoClubDTO { Cliente = "37283", Fecha = new DateTime(2027, 1, 20), Importe = 80m, Pendiente = 80m, SinLiquidar = true }
                    }
                }
            };

            ComprasClientaClubDTO r = Servicio(repo).Compras("1", "42178", null);

            Assert.AreEqual(200, r.Http);
            CollectionAssert.AreEqual(new[] { "37283", "42178" }, repo.FichasDesglose, "las fichas de la foto, la titular primero");
            Assert.AreEqual((new DateTime(2026, 2, 10), new DateTime(2025, 2, 10), new DateTime(2027, 2, 10)), repo.PeriodoDesglose,
                "12 meses hasta ayer y 24 de impagados, como la foto");
            Assert.AreEqual("37283", r.Titular);
            Assert.AreEqual("42178", r.Cliente);
            Assert.AreEqual("PELUQUERÍA ANA", r.Nombre);
            Assert.AreEqual("ALGETE", r.Poblacion);
            Assert.AreEqual(2950m, r.Compras12Meses);
            Assert.AreEqual(3000m, r.AparatosExcluidos);
            Assert.AreEqual(2950m, r.FotoCompras12Meses);
            Assert.AreEqual("Oro", r.NivelActual);
            Assert.AreEqual("Oro", r.NivelPorCompras);
            Assert.AreEqual(new DateTime(2026, 2, 10), r.Desde);
            Assert.AreEqual(new DateTime(2027, 2, 9), r.Hasta);
            Assert.AreEqual(13, r.Meses.Count, "de febrero de 2026 (parcial) a febrero de 2027 (parcial)");
            Assert.IsTrue(r.Meses.First().Parcial);
            Assert.IsTrue(r.Meses.Last().Parcial);
            Assert.IsFalse(r.Meses[1].Parcial);
            MesComprasClubDTO marzo = r.Meses.Single(m => m.Anio == 2026 && m.Mes == 3);
            Assert.AreEqual(1500m, marzo.Compras);
            Assert.AreEqual(3000m, marzo.Aparatos);
            Assert.AreEqual(-50m, r.Meses.Last().Compras, "un abono resta");
            Assert.AreEqual(r.Compras12Meses, r.Meses.Sum(m => m.Compras));
            Assert.AreEqual(950m, r.Fichas.Single(f => f.Cliente == "37283").Compras);
            Assert.IsTrue(r.Fichas.Single(f => f.Cliente == "37283").EsTitular);
            Assert.AreEqual(2000m, r.Fichas.Single(f => f.Cliente == "42178").Compras);
            Assert.AreEqual(1, r.Fichas.Single(f => f.Cliente == "42178").Impagados);
            Assert.AreEqual(2, r.Impagados.Count);
            Assert.AreEqual(new DateTime(2027, 1, 20), r.Impagados[0].Fecha, "del más reciente al más antiguo");
            Assert.AreEqual(1, r.ImpagadosSinLiquidar);
            Assert.AreEqual(24, r.MesesImpagados);
            Assert.AreEqual(6, r.ImpagadosSalida);
            Assert.IsTrue(r.Vigente);
        }

        [TestMethod]
        public void Desglose_ClientaSinFoto_SumaSusEquivalentes_YConElClubApagado()
        {
            var repo = new RepoFalso { Tablas = false, Desglose = new DesgloseComprasClub { Existe = true, Vendedor = "JGP", EstadoVendedor = 9 } };
            repo.Parametros["Club.Activo"] = "0";

            ComprasClientaClubDTO r = Servicio(repo).Compras("1", "42178", null);

            Assert.AreEqual(200, r.Http);
            Assert.AreEqual("37283", r.Titular, "la más antigua del grupo de equivalentes");
            CollectionAssert.AreEquivalent(new[] { "37283", "42178" }, repo.FichasDesglose);
            Assert.AreEqual(AprobadoresClub.TELEFONO, r.Aprobador, "vendedor en estado 9");
            Assert.IsFalse(r.Vigente);
            Assert.IsNull(r.FotoCompras12Meses);
            StringAssert.Contains(r.Aviso, "Faltan las tablas del club");
        }

        [TestMethod]
        public void Desglose_400_404_403_503()
        {
            var repo = new RepoFalso();
            Assert.AreEqual(400, Servicio(repo).Compras("1", " ", null).Http);
            Assert.AreEqual(400, Servicio(repo).Compras("1", NestoAPI.Models.Constantes.ClientesEspeciales.EL_EDEN, null).Http);
            Assert.AreEqual(0, repo.LecturasDesglose);

            repo.Desglose = new DesgloseComprasClub { Existe = false };
            ComprasClientaClubDTO noExiste = Servicio(repo).Compras("1", "999999", null);
            Assert.AreEqual(404, noExiste.Http);
            Assert.AreEqual("No existe el cliente 999999.", noExiste.Aviso);

            repo.Desglose = new DesgloseComprasClub { Existe = true, Vendedor = "OTR" };
            ComprasClientaClubDTO ajena = Servicio(repo).Compras("1", "500", v => v == "JGP");
            Assert.AreEqual(403, ajena.Http);
            Assert.AreEqual(0m, ajena.Compras12Meses, "un 403 no lleva cifras");
            Assert.AreEqual(0, ajena.Meses.Count);

            var errores = new List<Exception>();
            repo.LanzarAlLeerDesglose = true;
            Assert.AreEqual(503, Servicio(repo, errores: errores).Compras("1", "500", null).Http);
            Assert.AreEqual(1, errores.Count);
        }

        [TestMethod]
        public async Task Controlador_Compras_VendedorSoloSusClientas_DireccionTodas_Tienda403()
        {
            var repo = new RepoFalso
            {
                Foto = Foto(HOY.Date,
                    new FotoClientaClub { Cliente = "1", Fichas = new List<string> { "1" }, Vendedor = "JGP" },
                    new FotoClientaClub { Cliente = "2", Fichas = new List<string> { "2" }, Vendedor = "OTR" })
            };
            var (javier, visibles, _) = Controlador(Usuario("Javier"), repo);
            A.CallTo(() => visibles.LeerVisibles(A<IPrincipal>._, "1")).Returns(Task.FromResult(new List<VendedorVisibleDTO> { new VendedorVisibleDTO { Vendedor = "JGP" } }));

            Assert.IsInstanceOfType(await javier.GetComprasCliente("1", "1"), typeof(OkNegotiatedContentResult<ComprasClientaClubDTO>));
            var ajena = await javier.GetComprasCliente("1", "2") as NegotiatedContentResult<string>;
            Assert.AreEqual(HttpStatusCode.Forbidden, ajena.StatusCode);
            Assert.AreEqual(ServicioClub.MENSAJE_COMPRAS_SIN_PERMISO, ajena.Content);

            var (carlos, _, _) = Controlador(Usuario("Carlos", "Dirección"), repo);
            Assert.IsInstanceOfType(await carlos.GetComprasCliente("1", "2"), typeof(OkNegotiatedContentResult<ComprasClientaClubDTO>));

            repo.Desglose = new DesgloseComprasClub { Existe = false };
            var noExiste = await carlos.GetComprasCliente("1", "777") as NegotiatedContentResult<string>;
            Assert.AreEqual(HttpStatusCode.NotFound, noExiste.StatusCode);

            var (tienda, _, _) = Controlador(ClienteTienda("1"), repo);
            Assert.AreEqual(HttpStatusCode.Forbidden, (await tienda.GetComprasCliente("1", "1") as NegotiatedContentResult<string>).StatusCode);
        }

        // ------------------------------------------------------------------ 5. aprobar o rechazar varias

        private static RepoFalso RepoLote()
        {
            var repo = new RepoFalso();
            for (int id = 1; id <= 3; id++)
            {
                repo.Propuestas.Add(new PropuestaClub { Id = id, Empresa = "1", Cliente = id.ToString(), Tipo = TiposPropuestaClub.ALTA,
                    NivelPropuesto = NivelClub.Oro, Aprobador = AprobadoresClub.CALLE, Estado = EstadosPropuestaClub.PENDIENTE });
            }
            repo.Propuestas.Add(new PropuestaClub { Id = 4, Empresa = "1", Cliente = "4", Tipo = TiposPropuestaClub.ALTA, NivelPropuesto = NivelClub.Oro,
                Aprobador = AprobadoresClub.TELEFONO, Estado = EstadosPropuestaClub.PENDIENTE });
            return repo;
        }

        [TestMethod]
        public void Lote_EnsayoPorDefecto_UnaQueFallaNoImpideLasDemas()
        {
            RepoFalso repo = RepoLote();
            repo.LanzarEnPropuesta = 2;
            var (alberto, _, _) = Controlador(Usuario("Alberto"), repo);

            var r = alberto.PostAprobarVarias(new PeticionLoteClubDTO { Ids = new List<int> { 1, 2, 4, 99, 3, 1 } }) as OkNegotiatedContentResult<ResultadoLoteClubDTO>;

            Assert.IsTrue(r.Content.Ensayo, "sin «Ensayo», ensayo");
            Assert.AreEqual(5, r.Content.Total, "los repetidos, una vez");
            Assert.AreEqual(2, r.Content.Correctas);
            Assert.AreEqual(3, r.Content.Fallidas);
            CollectionAssert.AreEqual(new[] { 1, 2, 4, 99, 3 }, r.Content.Resultados.Select(x => x.Id).ToList());
            Assert.IsTrue(r.Content.Resultados.All(x => !x.Hecho), "en ensayo nada se hace");
            Assert.IsTrue(repo.Cambios.All(c => c.Ensayo));
            ResultadoLotePropuestaClubDTO caida = r.Content.Resultados.Single(x => x.Id == 2);
            Assert.AreEqual(ResultadoLoteClubDTO.ERROR, caida.Codigo);
            StringAssert.Contains(caida.Mensaje, "No se ha podido aprobar la propuesta 2");
            Assert.AreEqual(403, r.Content.Resultados.Single(x => x.Id == 4).Http, "teléfono: no es de Alberto");
            Assert.AreEqual(ResultadoCambioClubDTO.SIN_PERMISO, r.Content.Resultados.Single(x => x.Id == 4).Codigo);
            Assert.AreEqual(404, r.Content.Resultados.Single(x => x.Id == 99).Http);
            Assert.IsTrue(r.Content.Resultados.Single(x => x.Id == 3).Correcto);
            StringAssert.StartsWith(r.Content.Mensaje, "Ensayo: no se ha guardado nada. Se podrían aprobar 2 de 5 propuestas; 3 no");
        }

        [TestMethod]
        public void Lote_DeVerdad_PorElMismoCaminoQueLaIndividual_YDireccionTodas()
        {
            RepoFalso repo = RepoLote();
            var (carlos, _, _) = Controlador(Usuario("Carlos", "Dirección"), repo);

            var r = carlos.PostAprobarVarias(new PeticionLoteClubDTO { Ids = new List<int> { 1, 4 }, Ensayo = false }) as OkNegotiatedContentResult<ResultadoLoteClubDTO>;

            Assert.AreEqual(2, r.Content.Correctas);
            Assert.IsTrue(r.Content.Resultados.All(x => x.Hecho && x.Http == 200 && x.NivelNuevo == "Oro"));
            Assert.AreEqual(2, repo.Cambios.Count);
            Assert.IsTrue(repo.Cambios.All(c => !c.Ensayo && c.EstadoPropuesta == EstadosPropuestaClub.APROBADA && c.Usuario == "NUEVAVISION\\Carlos"));
            Assert.AreEqual("Se han aprobado 2 de 2 propuestas.", r.Content.Mensaje);
        }

        [TestMethod]
        public void Lote_Rechazar_ConMotivo_YLoQueDevuelveElRepositorio()
        {
            RepoFalso repo = RepoLote();
            repo.RespuestaCambio = new ResultadoCambioClub { Codigo = ResultadoCambioClub.YA_RESUELTA, Mensaje = "La propuesta ya no está pendiente (Aprobada)." };
            var (alberto, _, _) = Controlador(Usuario("Alberto"), repo);

            var r = alberto.PostRechazarVarias(new PeticionLoteClubDTO { Ids = new List<int> { 1, 3 }, Motivo = "Ya no compra", Ensayo = false })
                as OkNegotiatedContentResult<ResultadoLoteClubDTO>;

            Assert.AreEqual(ReglaLoteClub.RECHAZAR, r.Content.Accion);
            Assert.AreEqual(0, r.Content.Correctas);
            Assert.IsTrue(r.Content.Resultados.All(x => x.Http == 409 && x.Codigo == ResultadoCambioClub.YA_RESUELTA));
            Assert.IsTrue(repo.Cambios.All(c => c.EstadoPropuesta == EstadosPropuestaClub.RECHAZADA && c.MotivoPropuesta == "Ya no compra"));
            StringAssert.Contains(r.Content.Mensaje, "2 no se han podido rechazar");
        }

        [TestMethod]
        public void Lote_400_Tope_Vacio_SinMotivo_Y403Tienda()
        {
            var (alberto, _, _) = Controlador(Usuario("Alberto"), RepoLote());

            var tope = alberto.PostAprobarVarias(new PeticionLoteClubDTO { Ids = Enumerable.Range(1, 201).ToList() }) as BadRequestErrorMessageResult;
            Assert.AreEqual("Como mucho 200 propuestas por llamada (ha mandado 201).", tope.Message);
            Assert.IsInstanceOfType(alberto.PostAprobarVarias(new PeticionLoteClubDTO { Ids = Enumerable.Range(1, 200).ToList() }),
                typeof(OkNegotiatedContentResult<ResultadoLoteClubDTO>), "200 sí");
            Assert.IsInstanceOfType(alberto.PostAprobarVarias(null), typeof(BadRequestErrorMessageResult));
            Assert.IsInstanceOfType(alberto.PostAprobarVarias(new PeticionLoteClubDTO()), typeof(BadRequestErrorMessageResult));
            Assert.IsInstanceOfType(alberto.PostAprobarVarias(new PeticionLoteClubDTO { Ids = new List<int> { 0 } }), typeof(BadRequestErrorMessageResult));
            var sinMotivo = alberto.PostRechazarVarias(new PeticionLoteClubDTO { Ids = new List<int> { 1 } }) as BadRequestErrorMessageResult;
            Assert.AreEqual("Para rechazar propuestas escriba el motivo.", sinMotivo.Message);

            var (tienda, _, _) = Controlador(ClienteTienda("1"), RepoLote());
            Assert.AreEqual(HttpStatusCode.Forbidden, (tienda.PostAprobarVarias(new PeticionLoteClubDTO { Ids = new List<int> { 1 } }) as NegotiatedContentResult<string>).StatusCode);
        }

        [TestMethod]
        public void Lote_SinTablas_CadaUna503()
        {
            var (alberto, _, _) = Controlador(Usuario("Alberto"), new RepoFalso { Tablas = false });

            var r = alberto.PostAprobarVarias(new PeticionLoteClubDTO { Ids = new List<int> { 1, 2 } }) as OkNegotiatedContentResult<ResultadoLoteClubDTO>;

            Assert.IsTrue(r.Content.Resultados.All(x => x.Http == 503 && x.Codigo == ResultadoCambioClubDTO.SIN_TABLAS));
        }

        // ------------------------------------------------------------------ 6. Excel de miembros

        [TestMethod]
        public async Task Excel_MismosFiltrosYPermisos_ConPoblacion()
        {
            var repo = new RepoFalso
            {
                Miembros = { Miembro("1", NivelClub.Oro), Miembro("2", NivelClub.Platino) },
                Foto = Foto(HOY.Date,
                    new FotoClientaClub { Cliente = "1", Fichas = new List<string> { "1", "9" }, Nombre = "ANA", Compras12Meses = 2400m, Vendedor = "JGP", Aprobador = AprobadoresClub.CALLE },
                    new FotoClientaClub { Cliente = "2", Nombre = "LUISA", Compras12Meses = 6000m, Vendedor = "TEL", Aprobador = AprobadoresClub.TELEFONO }),
                Datos = new DatosClientasClub { Poblaciones = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["1"] = "ALGETE" } }
            };
            var (carlos, _, _) = Controlador(Usuario("Carlos", "Dirección"), repo);

            HttpResponseMessage r = await carlos.GetMiembrosExcel(aprobador: "Calle");

            Assert.AreEqual(HttpStatusCode.OK, r.StatusCode);
            Assert.AreEqual(GeneradorExcelMiembrosClub.CONTENT_TYPE, r.Content.Headers.ContentType.MediaType);
            Assert.AreEqual("ClubOroPlatino_Miembros_20270210.xlsx", r.Content.Headers.ContentDisposition.FileName);
            byte[] bytes = await r.Content.ReadAsByteArrayAsync();
            Dictionary<string, string> miembros = Celdas(bytes, "Miembros");
            Assert.AreEqual("Población", miembros["D1"]);
            Assert.AreEqual("1", miembros["A2"], "solo las de calle");
            Assert.AreEqual("1, 9", miembros["B2"]);
            Assert.AreEqual("ALGETE", miembros["D2"]);
            Assert.AreEqual(2400m, decimal.Parse(miembros["M2"], System.Globalization.CultureInfo.InvariantCulture));
            Assert.IsFalse(miembros.ContainsKey("A3") && !string.IsNullOrEmpty(miembros["A3"]), "una fila");
            Assert.AreEqual("Sí", Celdas(bytes, "Resumen")["B2"], "en vigor");

            var (javier, visibles, _) = Controlador(Usuario("Javier"), repo);
            A.CallTo(() => visibles.PuedeVer(A<IPrincipal>._, "1", "OTR")).Returns(Task.FromResult(false));
            HttpResponseMessage prohibido = await javier.GetMiembrosExcel(vendedor: "OTR");
            Assert.AreEqual(HttpStatusCode.Forbidden, prohibido.StatusCode);
            Assert.AreEqual(ClubController.MENSAJE_SIN_PERMISO, await prohibido.Content.ReadAsStringAsync());

            var (tienda, _, _) = Controlador(ClienteTienda("1"), repo);
            Assert.AreEqual(HttpStatusCode.Forbidden, (await tienda.GetMiembrosExcel()).StatusCode);
        }

        /// <summary>Referencia de celda → texto de una hoja (con las cadenas compartidas resueltas).</summary>
        private static Dictionary<string, string> Celdas(byte[] bytes, string hoja)
        {
            using (var ms = new MemoryStream(bytes))
            using (SpreadsheetDocument doc = SpreadsheetDocument.Open(ms, false))
            {
                List<string> sst = doc.WorkbookPart.SharedStringTablePart?.SharedStringTable.Elements<SharedStringItem>().Select(i => i.InnerText).ToList()
                    ?? new List<string>();
                Sheet sheet = doc.WorkbookPart.Workbook.Descendants<Sheet>().Single(x => x.Name == hoja);
                var parte = (WorksheetPart)doc.WorkbookPart.GetPartById(sheet.Id);
                return parte.Worksheet.Descendants<Cell>().ToDictionary(c => c.CellReference.Value,
                    c => c.DataType?.Value == CellValues.SharedString ? sst[int.Parse(c.CellValue.Text)] : c.CellValue?.Text ?? c.InnerText);
            }
        }

        [TestMethod]
        public void Excel_ListadoVacioOConNulos_NoRompe()
        {
            byte[] vacio = new GeneradorExcelMiembrosClub().GenerarBytes(null);
            byte[] nulos = new GeneradorExcelMiembrosClub().GenerarBytes(new ListadoMiembrosClubDTO { Miembros = { new MiembroClubDTO() } });

            Assert.IsTrue(vacio.Length > 0);
            Assert.IsTrue(nulos.Length > 0);
        }
    }
}
