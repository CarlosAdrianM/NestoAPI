using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Controllers;
using NestoAPI.Infraestructure.Club;
using NestoAPI.Infraestructure.Vendedores;
using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Claims;
using System.Security.Principal;
using System.Web.Http;
using System.Web.Http.Results;

namespace NestoAPI.Tests.Infrastructure.Club
{
    /// <summary>
    /// NestoAPI#918 (Carlos 10/12/26): el registro único de beneficios del club (dbo.ClubBeneficios): la regla de validación, el apunte
    /// idempotente, la anulación, los permisos, «Mi club» sin contar dos veces los portes y el resumen por los niveles y claves que haya en
    /// los datos (también un nivel «Plata» inventado). Datos inventados.
    /// </summary>
    [TestClass]
    public class BeneficiosClubTests
    {
        private static readonly DateTime HOY = new DateTime(2027, 2, 10, 9, 0, 0);

        [TestInitialize]
        public void Inicializar()
        {
            ServicioClub.Invalidar();
            ServicioMiClub.Invalidar();
            RegistroBeneficiosClub.Reiniciar();
            RegistroBeneficiosClub.Ahora = () => HOY;
            RegistroBeneficiosClub.Registrador = ex => { };
        }

        [TestCleanup]
        public void Limpiar()
        {
            ServicioClub.Invalidar();
            ServicioMiClub.Invalidar();
            RegistroBeneficiosClub.Reiniciar();
        }

        // ------------------------------------------------------------------ ayudas

        /// <summary>dbo.ClubBeneficios en memoria, con el mismo índice único y la misma anulación que el SQL.</summary>
        private sealed class RegistroEnMemoria : IRepositorioBeneficiosClub
        {
            public readonly List<BeneficioClubRegistrado> Filas = new List<BeneficioClubRegistrado>();
            public bool Tabla = true;
            public int LecturasMiClub;
            public Dictionary<string, (decimal Importe, int Pedidos)> PortesTienda = new Dictionary<string, (decimal, int)>();

            public bool ExisteTabla() => Tabla;

            public (int Id, bool YaEstaba) Insertar(BeneficioClubRegistrado b)
            {
                BeneficioClubRegistrado ya = Filas.FirstOrDefault(f => f.Empresa == b.Empresa && f.Clave == b.Clave && f.ReferenciaUnica == b.ReferenciaUnica);
                if (ya != null)
                {
                    return (ya.Id, true);
                }
                b.Id = Filas.Count + 1;
                Filas.Add(b);
                return (b.Id, false);
            }

            public BeneficioClubRegistrado Leer(int id) => Filas.FirstOrDefault(f => f.Id == id);

            public BeneficioClubRegistrado BuscarPorReferencia(string empresa, string clave, string referencia) =>
                Filas.FirstOrDefault(f => f.Empresa == empresa && f.Clave == clave && f.ReferenciaUnica == referencia && !f.Anulado);

            public bool Anular(int id, string usuario, string motivo, DateTime cuando)
            {
                BeneficioClubRegistrado b = Leer(id);
                if (b == null || b.Anulado)
                {
                    return false;
                }
                b.Anulado = true;
                b.MotivoAnulacion = motivo;
                b.AnuladoPor = usuario;
                b.AnuladoEl = cuando;
                b.ReferenciaUnica = b.ReferenciaUnica + "#A" + id;
                return true;
            }

            public List<BeneficioClubRegistrado> Listar(string empresa, IReadOnlyCollection<string> clientes, DateTime desde, DateTime hasta, bool incluirAnulados) =>
                Filas.Where(f => f.Empresa == empresa && f.Fecha >= desde && f.Fecha < hasta && (incluirAnulados || !f.Anulado)
                    && (clientes == null || clientes.Count == 0 || clientes.Contains(f.Cliente) || clientes.Contains(f.Titular)))
                    .OrderByDescending(f => f.Fecha).ToList();

            public List<AgregadoBeneficioClub> LeerMiClub(string empresa, IReadOnlyCollection<string> fichas, DateTime desde, DateTime hasta)
            {
                LecturasMiClub++;
                return Filas.Where(f => f.Empresa == empresa && !f.Anulado && f.Fecha >= desde && f.Fecha < hasta
                        && (fichas.Contains(f.Titular) || fichas.Contains(f.Cliente)))
                    .GroupBy(f => f.Clave)
                    .Select(g => new AgregadoBeneficioClub
                    {
                        Clave = g.Key,
                        Veces = g.Count(),
                        ConImporte = g.Count(f => f.Importe.HasValue),
                        Importe = g.Any(f => f.Importe.HasValue) ? g.Sum(f => f.Importe ?? 0m) : (decimal?)null
                    }).ToList();
            }

            public List<FilaResumenBeneficioClub> LeerResumen(string empresa, DateTime desde, DateTime hasta) =>
                Filas.Where(f => f.Empresa == empresa && !f.Anulado && f.Fecha >= desde && f.Fecha < hasta)
                    .GroupBy(f => new { f.Titular, f.Nivel, f.Clave })
                    .Select(g => new FilaResumenBeneficioClub
                    {
                        Titular = g.Key.Titular,
                        Nivel = g.Key.Nivel,
                        Clave = g.Key.Clave,
                        Veces = g.Count(),
                        ConImporte = g.Count(f => f.Importe.HasValue),
                        Importe = g.Any(f => f.Importe.HasValue) ? g.Sum(f => f.Importe ?? 0m) : (decimal?)null,
                        ConCoste = g.Count(f => f.Coste.HasValue),
                        Coste = g.Any(f => f.Coste.HasValue) ? g.Sum(f => f.Coste ?? 0m) : (decimal?)null
                    }).ToList();

            public Dictionary<string, (decimal Importe, int Pedidos)> LeerPortesTiendaPorFicha(string empresa, IReadOnlyCollection<string> fichas, DateTime desde, DateTime hasta) =>
                PortesTienda.Where(kv => fichas.Contains(kv.Key)).ToDictionary(kv => kv.Key, kv => kv.Value);
        }

        private static ClientaMiClub Socia(NivelClub nivel = NivelClub.Platino, bool suspendida = false) => new ClientaMiClub
        {
            Empresa = "1",
            Hoy = HOY.Date,
            Vigente = true,
            Sabido = true,
            Nivel = nivel,
            Suspendido = suspendida,
            Titular = "37283",
            Fichas = new List<string> { "37283", "42178" },
            MiembroDesde = new DateTime(2026, 12, 18),
            Parametros = new ParametrosClub()
        };

        private static PeticionBeneficioClubDTO Peticion(string clave = ClavesBeneficioClub.PRESTAMO_APARATO, decimal? importe = 120m, string referencia = null) =>
            new PeticionBeneficioClubDTO
            {
                Cliente = "42178",
                Clave = clave,
                Fecha = new DateTime(2027, 2, 3),
                Importe = importe,
                Coste = 15m,
                Detalle = "Préstamo del aparato del 3 al 9 de febrero",
                Referencia = referencia
            };

        private static IRepositorioClub RepoClub(string aprobadoresCalle = null)
        {
            IRepositorioClub repo = A.Fake<IRepositorioClub>();
            A.CallTo(() => repo.ExistenTablas()).Returns(true);
            var parametros = new Dictionary<string, string> { ["Club.Activo"] = "1" };
            if (aprobadoresCalle != null)
            {
                parametros["Club.AprobadoresCalle"] = aprobadoresCalle;
            }
            A.CallTo(() => repo.LeerParametros(A<string>._)).Returns(parametros);
            A.CallTo(() => repo.LeerMiembros(A<string>._)).Returns(new List<MiembroClub>
            {
                new MiembroClub { Empresa = "1", Cliente = "37283", Nivel = NivelClub.Platino, Desde = new DateTime(2026, 12, 18) },
                new MiembroClub { Empresa = "1", Cliente = "50001", Nivel = NivelClub.Oro, Desde = new DateTime(2026, 12, 18) }
            });
            A.CallTo(() => repo.LeerUltimaFoto(A<string>._)).Returns(new FotoClub
            {
                Id = 1,
                Empresa = "1",
                Fecha = HOY.Date,
                Filas = new List<FotoClientaClub>
                {
                    new FotoClientaClub { Cliente = "37283", Fichas = new List<string> { "37283", "42178" }, Compras12Meses = 6000m, Vendedor = "JGP" },
                    new FotoClientaClub { Cliente = "50001", Fichas = new List<string> { "50001" }, Compras12Meses = 3000m, Vendedor = "TEL" }
                }
            });
            return repo;
        }

        private static ServicioClub Club(IRepositorioClub repo) => new ServicioClub(() => repo, e => new Dictionary<string, string>(), () => HOY, ex => { });

        private static IFuenteMiClub Fuente(ClientaMiClub clienta)
        {
            IFuenteMiClub fuente = A.Fake<IFuenteMiClub>();
            A.CallTo(() => fuente.LeerClientaMiClub(A<string>._, A<string>._)).Returns(clienta);
            return fuente;
        }

        private static ServicioBeneficiosClub Servicio(RegistroEnMemoria registro, ClientaMiClub clienta = null, ServicioClub club = null)
        {
            RegistroBeneficiosClub.Repositorio = () => registro;
            return new ServicioBeneficiosClub(club ?? Club(RepoClub()), () => registro, () => HOY, Fuente(clienta ?? Socia()));
        }

        // ------------------------------------------------------------------ catálogo

        [TestMethod]
        public void Catalogo_NormalizaSinMayusculasYEnsenaLoDesconocidoConSuNombre()
        {
            Assert.AreEqual(ClavesBeneficioClub.MOODLE, ClavesBeneficioClub.Normalizar(" moodle "));
            Assert.IsNull(ClavesBeneficioClub.Normalizar("Masajes"));
            Assert.AreEqual("Masajes", ClavesBeneficioClub.Nombre("Masajes"), "una clave de una versión más nueva sale con su nombre");
            CollectionAssert.IsSubsetOf(new[] { "Portes", "Moodle", "DescuentoCursos", "Eventos" }, ClavesBeneficioClub.Todas.ToList(),
                "las claves que la app ya conoce para el icono");
        }

        // ------------------------------------------------------------------ regla de validación

        [TestMethod]
        public void Regla_SociaConTodoBien_EsValido()
        {
            Assert.IsNull(ReglaBeneficioClub.Validar(Peticion(), Socia(), HOY));
        }

        [TestMethod]
        public void Regla_DatosQueFaltanOMal_400DeUsted()
        {
            Assert.AreEqual(400, ReglaBeneficioClub.Validar(null, Socia(), HOY).Http);
            PeticionBeneficioClubDTO p = Peticion("Masajes");
            StringAssert.Contains(ReglaBeneficioClub.Validar(p, Socia(), HOY).Mensaje, "no es un beneficio del club");
            p = Peticion();
            p.Detalle = "  ";
            StringAssert.Contains(ReglaBeneficioClub.Validar(p, Socia(), HOY).Mensaje, "Escriba el detalle");
            Assert.AreEqual(400, ReglaBeneficioClub.Validar(Peticion(importe: -1m), Socia(), HOY).Http);
            p = Peticion();
            p.Coste = -3m;
            Assert.AreEqual(400, ReglaBeneficioClub.Validar(p, Socia(), HOY).Http);
            p = Peticion();
            p.Fecha = HOY.AddDays(1);
            StringAssert.Contains(ReglaBeneficioClub.Validar(p, Socia(), HOY).Mensaje, "fecha futura");
            p = Peticion(referencia: new string('x', 51));
            Assert.AreEqual(400, ReglaBeneficioClub.Validar(p, Socia(), HOY).Http);
        }

        [TestMethod]
        public void Regla_ImporteCeroOVacio_EsValido()
        {
            Assert.IsNull(ReglaBeneficioClub.Validar(Peticion(importe: 0m), Socia(), HOY));
            Assert.IsNull(ReglaBeneficioClub.Validar(Peticion(ClavesBeneficioClub.EVENTOS, importe: null), Socia(), HOY));
        }

        [TestMethod]
        public void Regla_NoSociaOClubSinVigor_409()
        {
            ResultadoBeneficioClubDTO r = ReglaBeneficioClub.Validar(Peticion(), Socia(NivelClub.Ninguno), HOY);
            Assert.AreEqual(409, r.Http);
            Assert.AreEqual(ResultadoBeneficioClubDTO.NO_ES_SOCIA, r.Codigo);

            ClientaMiClub apagado = Socia();
            apagado.Vigente = false;
            Assert.AreEqual(ResultadoBeneficioClubDTO.CLUB_NO_VIGENTE, ReglaBeneficioClub.Validar(Peticion(), apagado, HOY).Codigo);
            ClientaMiClub sinSaber = Socia();
            sinSaber.Sabido = false;
            Assert.AreEqual(ResultadoBeneficioClubDTO.CLUB_NO_VIGENTE, ReglaBeneficioClub.Validar(Peticion(), sinSaber, HOY).Codigo);
        }

        [TestMethod]
        public void Regla_FechaAntesDeLaVigorODeSuNivel_400()
        {
            PeticionBeneficioClubDTO p = Peticion();
            p.Fecha = new DateTime(2026, 12, 20);
            StringAssert.Contains(ReglaBeneficioClub.Validar(p, Socia(), HOY).Mensaje, "entró en vigor el 01/01/2027");

            ClientaMiClub subio = Socia();
            subio.MiembroDesde = new DateTime(2027, 2, 5);
            ResultadoBeneficioClubDTO r = ReglaBeneficioClub.Validar(Peticion(), subio, HOY);
            Assert.AreEqual(400, r.Http);
            StringAssert.Contains(r.Mensaje, "05/02/2027");
        }

        [TestMethod]
        public void Regla_Avisos_PausaSinImporteYPortes()
        {
            List<string> avisos = ReglaBeneficioClub.Avisos(Peticion(ClavesBeneficioClub.PORTES, importe: null), Socia(suspendida: true));
            Assert.AreEqual(3, avisos.Count);
            Assert.IsTrue(avisos.Any(a => a.Contains("en pausa")));
            Assert.IsTrue(avisos.Any(a => a.Contains("sin sumar")));
            Assert.IsTrue(avisos.Any(a => a.Contains("GASTOS DE TRANSPORTE - CLUB")));
            Assert.AreEqual(0, ReglaBeneficioClub.Avisos(Peticion(), Socia()).Count);
        }

        // ------------------------------------------------------------------ EL punto de apunte

        [TestMethod]
        public void Apuntar_ConLaMismaReferencia_NoDuplica()
        {
            var registro = new RegistroEnMemoria();
            RegistroBeneficiosClub.Repositorio = () => registro;
            var apunte = new ApunteBeneficioClub { Empresa = "1", Cliente = "42178", Titular = "37283", Nivel = "Oro", Clave = "moodle", Fecha = HOY,
                Importe = 90m, Detalle = "Curso online", Referencia = "Inscripcion 55", Usuario = "NUEVAVISION\\Carlos" };

            ResultadoApunteRegistroClub primero = RegistroBeneficiosClub.Apuntar(apunte);
            ResultadoApunteRegistroClub segundo = RegistroBeneficiosClub.Apuntar(apunte);

            Assert.IsTrue(primero.Hecho);
            Assert.IsFalse(segundo.Hecho);
            Assert.IsTrue(segundo.YaEstaba);
            Assert.AreEqual(primero.Id, segundo.Id);
            Assert.AreEqual(1, registro.Filas.Count);
            Assert.AreEqual("Moodle", registro.Filas[0].Clave, "la clave del catálogo");
            Assert.AreEqual("Carlos", registro.Filas[0].Usuario, "sin dominio");
            Assert.AreEqual(OrigenesBeneficioClub.AUTOMATICO, registro.Filas[0].Origen);
        }

        [TestMethod]
        public void Apuntar_SinReferencia_CadaUnoEsUnoDistinto()
        {
            var registro = new RegistroEnMemoria();
            RegistroBeneficiosClub.Repositorio = () => registro;
            var apunte = new ApunteBeneficioClub { Cliente = "42178", Nivel = "Oro", Clave = ClavesBeneficioClub.EVENTOS, Fecha = HOY, Detalle = "Evento" };

            RegistroBeneficiosClub.Apuntar(apunte);
            RegistroBeneficiosClub.Apuntar(apunte);

            Assert.AreEqual(2, registro.Filas.Count);
            Assert.AreNotEqual(registro.Filas[0].ReferenciaUnica, registro.Filas[1].ReferenciaUnica);
            Assert.AreEqual("42178", registro.Filas[0].Titular, "sin titular, la propia ficha");
            Assert.AreEqual("1", registro.Filas[0].Empresa);
        }

        [TestMethod]
        public void Apuntar_NuncaLanza_NiSinTablaNiConFallosNiConDatosMal()
        {
            var errores = new List<Exception>();
            RegistroBeneficiosClub.Registrador = errores.Add;
            var apunte = new ApunteBeneficioClub { Cliente = "42178", Nivel = "Oro", Clave = ClavesBeneficioClub.EVENTOS, Fecha = HOY, Detalle = "Evento" };

            RegistroBeneficiosClub.Repositorio = () => null;
            Assert.IsTrue(RegistroBeneficiosClub.Apuntar(apunte).SinTabla);

            IRepositorioBeneficiosClub roto = A.Fake<IRepositorioBeneficiosClub>();
            A.CallTo(() => roto.Insertar(A<BeneficioClubRegistrado>._)).Throws(new InvalidOperationException("caído"));
            RegistroBeneficiosClub.Repositorio = () => roto;
            ResultadoApunteRegistroClub r = RegistroBeneficiosClub.Apuntar(apunte);
            Assert.IsFalse(r.Hecho);
            Assert.AreEqual("caído", r.Error);

            Assert.IsFalse(RegistroBeneficiosClub.Apuntar(new ApunteBeneficioClub { Cliente = "1", Nivel = "Oro", Clave = "Masajes", Detalle = "x" }).Hecho);
            Assert.IsFalse(RegistroBeneficiosClub.Apuntar(null).Hecho);
            Assert.AreEqual(3, errores.Count, "fallo, clave fuera del catálogo y apunte vacío, a ELMAH");
        }

        [TestMethod]
        public void Construir_RecortaYRedondea()
        {
            BeneficioClubRegistrado b = RegistroBeneficiosClub.Construir(new ApunteBeneficioClub
            {
                Cliente = " 42178 ",
                Nivel = "Platino",
                Clave = ClavesBeneficioClub.DESCUENTO_CURSOS,
                Importe = 8.165m,
                Detalle = new string('d', 300),
                Referencia = new string('r', 70)
            }, HOY);

            Assert.AreEqual("42178", b.Cliente);
            Assert.AreEqual(8.17m, b.Importe);
            Assert.AreEqual(RegistroBeneficiosClub.LONGITUD_DETALLE, b.Detalle.Length);
            Assert.AreEqual(RegistroBeneficiosClub.LONGITUD_REFERENCIA, b.Referencia.Length);
            Assert.AreEqual(b.Referencia, b.ReferenciaUnica);
            Assert.AreEqual(HOY, b.Fecha, "sin fecha, la de ahora");
            Assert.IsNull(RegistroBeneficiosClub.Construir(new ApunteBeneficioClub { Cliente = "1", Nivel = "Oro", Clave = "Moodle", Detalle = "x", Importe = -1m }, HOY));
        }

        // ------------------------------------------------------------------ servicio: apuntar y anular

        [TestMethod]
        public void Servicio_EnsayoPorDefecto_NoGuardaNada()
        {
            var registro = new RegistroEnMemoria();

            ResultadoBeneficioClubDTO r = Servicio(registro).Apuntar(Peticion(), "NUEVAVISION\\Alberto", ensayo: true, verCoste: false);

            Assert.AreEqual(200, r.Http);
            Assert.IsTrue(r.Ensayo);
            Assert.IsFalse(r.Hecho);
            Assert.AreEqual(0, registro.Filas.Count);
            Assert.AreEqual("37283", r.Beneficio.Titular);
            Assert.AreEqual("Platino", r.Beneficio.Nivel);
            Assert.IsNull(r.Beneficio.Coste, "el coste solo para Dirección e Informática");
            StringAssert.Contains(r.Mensaje, "Ensayo");
        }

        [TestMethod]
        public void Servicio_Apuntar_GuardaManualConElNivelDeEseMomento()
        {
            var registro = new RegistroEnMemoria();

            ResultadoBeneficioClubDTO r = Servicio(registro).Apuntar(Peticion(referencia: "Prestamo HIDRA 7"), "NUEVAVISION\\Carlos", ensayo: false, verCoste: true);

            Assert.IsTrue(r.Hecho);
            Assert.AreEqual(1, registro.Filas.Count);
            BeneficioClubRegistrado b = registro.Filas[0];
            Assert.AreEqual(OrigenesBeneficioClub.MANUAL, b.Origen);
            Assert.AreEqual("Platino", b.Nivel);
            Assert.AreEqual("42178", b.Cliente);
            Assert.AreEqual("37283", b.Titular);
            Assert.AreEqual(new DateTime(2027, 2, 3), b.Fecha);
            Assert.AreEqual(15m, r.Beneficio.Coste);
        }

        [TestMethod]
        public void Servicio_ApuntarDosVecesLaMismaReferencia_YaRegistradoSinDuplicar()
        {
            var registro = new RegistroEnMemoria();
            ServicioBeneficiosClub servicio = Servicio(registro);

            servicio.Apuntar(Peticion(referencia: "Prestamo HIDRA 7"), "Carlos", false, true);
            ResultadoBeneficioClubDTO otraVez = servicio.Apuntar(Peticion(referencia: "Prestamo HIDRA 7"), "Carlos", false, true);
            ResultadoBeneficioClubDTO ensayo = servicio.Apuntar(Peticion(referencia: "Prestamo HIDRA 7"), "Carlos", true, true);

            Assert.AreEqual(1, registro.Filas.Count);
            Assert.IsTrue(otraVez.YaRegistrado);
            Assert.IsFalse(otraVez.Hecho);
            Assert.AreEqual(200, otraVez.Http);
            Assert.IsTrue(ensayo.YaRegistrado, "el ensayo también lo dice");
        }

        [TestMethod]
        public void Servicio_SinTablaONoSocia()
        {
            var sinTabla = new RegistroEnMemoria { Tabla = false };
            Assert.AreEqual(503, Servicio(sinTabla).Apuntar(Peticion(), "Carlos", false, true).Http);
            Assert.AreEqual(503, Servicio(sinTabla).Anular(1, "motivo", "Carlos", true).Http);
            Assert.IsNull(Servicio(sinTabla).Listar("1", null, null, null, false, true));
            Assert.IsNull(Servicio(sinTabla).Resumen("1", null, null));

            var registro = new RegistroEnMemoria();
            ResultadoBeneficioClubDTO r = Servicio(registro, Socia(NivelClub.Ninguno)).Apuntar(Peticion(), "Carlos", false, true);
            Assert.AreEqual(409, r.Http);
            Assert.AreEqual(0, registro.Filas.Count);
        }

        [TestMethod]
        public void Servicio_Anular_ConMotivoUnaVezYLiberaLaReferencia()
        {
            var registro = new RegistroEnMemoria();
            ServicioBeneficiosClub servicio = Servicio(registro);
            servicio.Apuntar(Peticion(referencia: "Prestamo HIDRA 7"), "Carlos", false, true);

            Assert.AreEqual(400, servicio.Anular(1, " ", "Carlos", true).Http);
            Assert.AreEqual(404, servicio.Anular(99, "error", "Carlos", true).Http);
            ResultadoBeneficioClubDTO anulado = servicio.Anular(1, "Apuntado por error", "NUEVAVISION\\Carlos", true);
            Assert.IsTrue(anulado.Hecho);
            Assert.IsTrue(anulado.Beneficio.Anulado);
            Assert.AreEqual("Apuntado por error", registro.Filas[0].MotivoAnulacion);
            Assert.AreEqual("Carlos", registro.Filas[0].AnuladoPor);
            Assert.AreEqual(1, registro.Filas.Count, "anula, no borra");
            ResultadoBeneficioClubDTO otraVez = servicio.Anular(1, "otra vez", "Carlos", true);
            Assert.AreEqual(409, otraVez.Http);
            Assert.AreEqual(ResultadoBeneficioClubDTO.YA_ANULADO, otraVez.Codigo);

            ResultadoBeneficioClubDTO nuevo = servicio.Apuntar(Peticion(referencia: "Prestamo HIDRA 7"), "Carlos", false, true);
            Assert.IsTrue(nuevo.Hecho, "la referencia de un anulado queda libre");
            Assert.AreEqual(2, registro.Filas.Count);
        }

        [TestMethod]
        public void Servicio_Listar_ElAnioDeLaClientaSinAnuladosYConTotal()
        {
            var registro = new RegistroEnMemoria();
            ServicioBeneficiosClub servicio = Servicio(registro);
            servicio.Apuntar(Peticion(), "Carlos", false, true);
            servicio.Apuntar(Peticion(ClavesBeneficioClub.MOODLE, 90m), "Carlos", false, true);
            servicio.Anular(2, "error", "Carlos", true);

            ListadoBeneficiosClubDTO l = servicio.Listar("1", "42178", null, null, false, verCoste: false);

            Assert.AreEqual(new DateTime(2027, 1, 1), l.Desde);
            Assert.AreEqual(HOY.Date, l.Hasta);
            Assert.AreEqual("37283", l.Titular);
            Assert.AreEqual(1, l.Beneficios.Count);
            Assert.AreEqual(120m, l.Total);
            Assert.IsNull(l.Beneficios[0].Coste);
            Assert.AreEqual(2, servicio.Listar("1", "42178", null, null, true, true).Beneficios.Count);
        }

        // ------------------------------------------------------------------ «Mi club»

        private static ContextoBeneficiosClub Contexto() => new ContextoBeneficiosClub
        {
            Empresa = "1",
            Titular = "37283",
            Fichas = new List<string> { "37283", "42178" },
            Desde = new DateTime(2027, 1, 1),
            Hasta = HOY.Date.AddDays(1),
            Anio = 2027
        };

        [TestMethod]
        public void MiClub_UnoPorClave_PortesJuntosYSinContarDosVeces_UnaSolaLectura()
        {
            var registro = new RegistroEnMemoria();
            RegistroBeneficiosClub.Repositorio = () => registro;
            void Apunte(string clave, decimal? importe, string cliente = "42178") => RegistroBeneficiosClub.Apuntar(new ApunteBeneficioClub
            {
                Empresa = "1", Cliente = cliente, Titular = "37283", Nivel = "Platino", Clave = clave, Fecha = new DateTime(2027, 2, 1), Importe = importe, Detalle = "x"
            });
            Apunte(ClavesBeneficioClub.MOODLE, 90m);
            Apunte(ClavesBeneficioClub.MOODLE, 90m, "37283");
            Apunte(ClavesBeneficioClub.EVENTOS, null);
            Apunte(ClavesBeneficioClub.PORTES, 20m);
            ILectorMiClub lector = A.Fake<ILectorMiClub>();
            A.CallTo(() => lector.LeerPortesCondonados(A<string>._, A<IReadOnlyCollection<string>>._, A<DateTime>._, A<DateTime>._)).Returns((84m, 7));

            NucleoBeneficiosClub.Resultado r = NucleoBeneficiosClub.Calcular(ServicioMiClub.Beneficios(lector, registro), Contexto(), ex => Assert.Fail(ex.Message));

            Assert.AreEqual(1, registro.LecturasMiClub, "una sola consulta del registro para todas las estrategias");
            Assert.AreEqual(1, r.Beneficios.Count(b => b.Clave == "Portes"), "un solo «Portes»");
            BeneficioMiClubDTO portes = r.Beneficios.Single(b => b.Clave == "Portes");
            Assert.AreEqual(104m, portes.Importe, "84 de las líneas de la tienda + 20 apuntados");
            Assert.AreEqual("En 8 pedidos (importes sin IVA).", portes.Detalle);
            BeneficioMiClubDTO moodle = r.Beneficios.Single(b => b.Clave == "Moodle");
            Assert.AreEqual(180m, moodle.Importe, "las dos fichas de la clienta");
            Assert.AreEqual("Ha hecho sin coste cursos online valorados en 180,00 €", moodle.Texto);
            BeneficioMiClubDTO eventos = r.Beneficios.Single(b => b.Clave == "Eventos");
            Assert.IsNull(eventos.Importe);
            StringAssert.Contains(eventos.Texto, "1 evento");
            Assert.AreEqual(284m, r.Total, "los eventos no suman");
        }

        [TestMethod]
        public void MiClub_AnuladosNoCuentan_YUnaClaveDesconocidaSaleConSuNombre()
        {
            var registro = new RegistroEnMemoria();
            registro.Filas.Add(new BeneficioClubRegistrado { Id = 1, Empresa = "1", Cliente = "37283", Titular = "37283", Nivel = "Platino", Clave = "Masajes",
                Fecha = new DateTime(2027, 2, 1), Importe = 30m, ReferenciaUnica = "#1" });
            registro.Filas.Add(new BeneficioClubRegistrado { Id = 2, Empresa = "1", Cliente = "37283", Titular = "37283", Nivel = "Platino", Clave = "Moodle",
                Fecha = new DateTime(2027, 2, 1), Importe = 90m, ReferenciaUnica = "#2", Anulado = true });

            IReadOnlyList<BeneficioMiClubDTO> lista = new BeneficiosRegistradosClub(registro).CalcularVarios(Contexto());

            Assert.AreEqual(1, lista.Count);
            Assert.AreEqual("Masajes", lista[0].Clave);
            Assert.AreEqual("Masajes: 30,00 €", lista[0].Texto);
            Assert.AreEqual(30m, lista[0].Importe);
        }

        [TestMethod]
        public void MiClub_ElRegistroFalla_PortesDeLaTiendaSiguenYElFalloVaAElmah()
        {
            ILectorBeneficiosRegistradosClub roto = A.Fake<ILectorBeneficiosRegistradosClub>();
            A.CallTo(() => roto.LeerMiClub(A<string>._, A<IReadOnlyCollection<string>>._, A<DateTime>._, A<DateTime>._)).Throws(new InvalidOperationException("caído"));
            ILectorMiClub lector = A.Fake<ILectorMiClub>();
            A.CallTo(() => lector.LeerPortesCondonados(A<string>._, A<IReadOnlyCollection<string>>._, A<DateTime>._, A<DateTime>._)).Returns((84m, 7));
            var errores = new List<Exception>();

            NucleoBeneficiosClub.Resultado r = NucleoBeneficiosClub.Calcular(ServicioMiClub.Beneficios(lector, roto), Contexto(), errores.Add);

            Assert.AreEqual(84m, r.Total);
            Assert.AreEqual("En 7 pedidos de la tienda online (importes sin IVA).", r.Beneficios.Single().Detalle, "como antes");
            Assert.IsTrue(r.ConFallos);
            Assert.AreEqual(1, errores.Count);
            A.CallTo(() => roto.LeerMiClub(A<string>._, A<IReadOnlyCollection<string>>._, A<DateTime>._, A<DateTime>._)).MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public void MiClub_ServicioEntero_ConElRegistro()
        {
            var registro = new RegistroEnMemoria();
            RegistroBeneficiosClub.Repositorio = () => registro;
            RegistroBeneficiosClub.Apuntar(new ApunteBeneficioClub { Empresa = "1", Cliente = "42178", Titular = "37283", Nivel = "Platino",
                Clave = ClavesBeneficioClub.PRESTAMO_APARATO, Fecha = new DateTime(2027, 2, 3), Importe = 120m, Coste = 15m, Detalle = "x" });
            ILectorMiClub lector = A.Fake<ILectorMiClub>();
            var servicio = new ServicioMiClub(Fuente(Socia()), lector, ServicioMiClub.Beneficios(lector, registro), ex => Assert.Fail(ex.Message));

            MiClubDTO dto = servicio.Leer("1", "42178");

            BeneficioMiClubDTO prestamo = dto.Beneficios.Single();
            Assert.AreEqual("PrestamoAparato", prestamo.Clave);
            Assert.AreEqual("Se ha ahorrado 120,00 € en el alquiler de aparatos", prestamo.Texto);
            Assert.AreEqual(120m, dto.TotalBeneficios, "el coste nunca sale hacia la app");
        }

        [TestMethod]
        public void Textos_CadaClaveConYSinImporte()
        {
            Assert.AreEqual("Ha tenido descuentos en cursos por 81,60 €",
                TextosBeneficiosClub.Beneficio(new AgregadoBeneficioClub { Clave = "DescuentoCursos", Veces = 3, Importe = 81.6m, ConImporte = 3 }).Texto);
            Assert.AreEqual("Ha tenido 1 aparato en préstamo",
                TextosBeneficiosClub.Beneficio(new AgregadoBeneficioClub { Clave = "PrestamoAparato", Veces = 1 }).Texto);
            Assert.AreEqual("Ha reservado 2 cursos sin adelantar la señal",
                TextosBeneficiosClub.Beneficio(new AgregadoBeneficioClub { Clave = "ReservaCursos", Veces = 2 }).Texto);
            Assert.IsNull(TextosBeneficiosClub.Beneficio(new AgregadoBeneficioClub { Clave = "Eventos", Veces = 0 }));
            Assert.IsNull(TextosBeneficiosClub.Beneficio(new AgregadoBeneficioClub { Clave = "Moodle", Veces = 2, Importe = 0m, ConImporte = 2 }).Importe,
                "importe 0 apuntado: sale como número de veces, no se oculta");
        }

        // ------------------------------------------------------------------ resumen

        [TestMethod]
        public void Resumen_PorNivelYBeneficio_ConPortesDeLaTiendaYCompras()
        {
            var registro = new RegistroEnMemoria();
            registro.PortesTienda["42178"] = (40m, 4);
            registro.PortesTienda["50001"] = (10m, 2);
            ServicioBeneficiosClub servicio = Servicio(registro);
            servicio.Apuntar(Peticion(), "Carlos", false, true);

            ResumenBeneficiosClubDTO r = servicio.Resumen("1", null, null);

            ResumenBeneficioNivelDTO platino = r.Niveles.Single(n => n.Nivel == "Platino");
            Assert.AreEqual(1, platino.Miembros);
            Assert.AreEqual(1, platino.SociasConBeneficio);
            Assert.AreEqual(160m, platino.Importe, "120 del préstamo + 40 de portes de la tienda de su otra ficha");
            Assert.AreEqual(15m, platino.Coste);
            Assert.AreEqual(6000m, platino.ComprasUltimos12MesesFoto);
            Assert.AreEqual(2.67m, platino.PorcentajeSobreCompras);
            ResumenBeneficioClaveDTO portes = platino.Beneficios.Single(b => b.Clave == "Portes");
            Assert.AreEqual(4, portes.Veces);
            Assert.AreEqual(ReglaResumenBeneficiosClub.FUENTE_LINEAS, portes.Fuente);
            ResumenBeneficioNivelDTO oro = r.Niveles.Single(n => n.Nivel == "Oro");
            Assert.AreEqual(10m, oro.Importe);
            Assert.AreEqual(170m, r.Total.Importe);
            Assert.AreEqual(2, r.Total.Miembros);
            Assert.AreEqual(85m, r.Total.ImportePorMiembro);
            Assert.AreEqual(new DateTime(2027, 1, 1), r.Desde);
            Assert.IsTrue(r.Notas.Any(n => n.Contains("no la venta del periodo")));
        }

        [TestMethod]
        public void Resumen_UnNivelPlataInventado_SeApuntaYSeResumeConSuNombre()
        {
            var registro = new RegistroEnMemoria();
            RegistroBeneficiosClub.Repositorio = () => registro;
            ResultadoApunteRegistroClub apunte = RegistroBeneficiosClub.Apuntar(new ApunteBeneficioClub
            {
                Empresa = "1", Cliente = "60001", Titular = "60001", Nivel = "Plata", Clave = ClavesBeneficioClub.MOODLE,
                Fecha = new DateTime(2027, 2, 1), Importe = 45m, Detalle = "Curso online"
            });
            registro.Filas.Add(new BeneficioClubRegistrado { Id = 99, Empresa = "1", Cliente = "60001", Titular = "60001", Nivel = "Plata", Clave = "Masajes",
                Fecha = new DateTime(2027, 2, 2), Importe = 10m, ReferenciaUnica = "#99" });

            ResumenBeneficiosClubDTO r = Servicio(registro).Resumen("1", null, null);

            Assert.IsTrue(apunte.Hecho);
            Assert.AreEqual("Plata", registro.Filas[0].Nivel, "el nivel se guarda tal cual, sin lista cerrada");
            ResumenBeneficioNivelDTO plata = r.Niveles.Single(n => n.Nivel == "Plata");
            Assert.IsNull(plata.Miembros, "no hay miembros de hoy con ese nivel");
            Assert.AreEqual(1, plata.SociasConBeneficio);
            Assert.AreEqual(55m, plata.Importe);
            Assert.AreEqual(55m, plata.ImportePorSociaConBeneficio);
            Assert.AreEqual("Masajes", plata.Beneficios.Single(b => b.Clave == "Masajes").Nombre, "una clave desconocida, con su nombre");
            Assert.AreEqual("Cursos online sin coste", plata.Beneficios.Single(b => b.Clave == "Moodle").Nombre);
            CollectionAssert.AreEquivalent(new[] { "Plata", "Platino", "Oro" }, r.Niveles.Select(n => n.Nivel).ToList(), "los de los datos y los de los miembros");
            Assert.AreEqual(55m, r.Total.Importe);
        }

        [TestMethod]
        public void Sql_SinNivelesNiClavesAFuego_YSinContarDosVecesLosPortes()
        {
            foreach (string sql in new[] { RepositorioBeneficiosClubSql.SQL_RESUMEN, RepositorioBeneficiosClubSql.SqlMiClub(2) })
            {
                Assert.IsFalse(sql.Contains("'Oro'") || sql.Contains("'Platino'") || sql.Contains("'Portes'"), "ni niveles ni claves escritos en el SQL");
                StringAssert.Contains(sql, "b.Anulado = 0");
                StringAssert.Contains(sql, "NOT (b.Clave = @portes AND b.Pedido IS NOT NULL AND EXISTS");
                StringAssert.Contains(sql, "l.Texto LIKE @texto");
            }
            StringAssert.Contains(RepositorioBeneficiosClubSql.SQL_RESUMEN, "GROUP BY b.Titular, b.Nivel, b.Clave");
            StringAssert.Contains(RepositorioBeneficiosClubSql.SqlMiClub(2), "(b.Titular IN (@f0, @f1) OR b.Cliente IN (@f0, @f1))");
            Assert.IsFalse(RepositorioBeneficiosClubSql.SqlMiClub(2).Contains("Coste"), "el coste nunca hacia la app");
            StringAssert.Contains(RepositorioBeneficiosClubSql.SqlPortesPorFicha(1), "l.[Nº Cliente] IN (@f0)");
            StringAssert.Contains(RepositorioBeneficiosClubSql.SQL_INSERTAR, "WITH (UPDLOCK, HOLDLOCK)");
            StringAssert.Contains(RepositorioBeneficiosClubSql.SQL_ANULAR, "WHERE Id = @id AND Anulado = 0");
            StringAssert.Contains(RepositorioBeneficiosClubSql.SqlListar(1, false), "AND Anulado = 0");
            Assert.IsFalse(RepositorioBeneficiosClubSql.SqlListar(0, true).Contains("Anulado = 0"));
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

        private static ClubController Controlador(IPrincipal usuario, RegistroEnMemoria registro)
        {
            ServicioClub club = Club(RepoClub(aprobadoresCalle: "Alberto"));
            RegistroBeneficiosClub.Repositorio = () => registro;
            return new ClubController(club, A.Fake<IServicioVendedoresVisibles>(), A.Fake<IServicioVendedores>(),
                beneficios: () => new ServicioBeneficiosClub(club, () => registro, () => HOY, Fuente(Socia())))
            {
                Request = new HttpRequestMessage(),
                Configuration = new HttpConfiguration(),
                User = usuario
            };
        }

        private static HttpStatusCode Codigo(IHttpActionResult r) =>
            r is NegotiatedContentResult<string> texto ? texto.StatusCode
            : r is NegotiatedContentResult<ResultadoBeneficioClubDTO> res ? res.StatusCode
            : r is OkNegotiatedContentResult<ListadoBeneficiosClubDTO> || r is OkNegotiatedContentResult<ResumenBeneficiosClubDTO> ? HttpStatusCode.OK
            : r is BadRequestErrorMessageResult ? HttpStatusCode.BadRequest
            : (HttpStatusCode)0;

        [TestMethod]
        public void Controlador_VendedorYClienteDeLaTienda_403EnTodo()
        {
            foreach (IPrincipal quien in new[] { Empleado("Vendedora", "Vendedores"), ClienteTienda("37283") })
            {
                var registro = new RegistroEnMemoria();
                ClubController c = Controlador(quien, registro);
                Assert.AreEqual(HttpStatusCode.Forbidden, Codigo(c.PostBeneficio(Peticion(), ensayo: false)));
                Assert.AreEqual(HttpStatusCode.Forbidden, Codigo(c.GetBeneficios()));
                Assert.AreEqual(HttpStatusCode.Forbidden, Codigo(c.DeleteBeneficio(1, "x")));
                Assert.AreEqual(HttpStatusCode.Forbidden, Codigo(c.GetResumenBeneficios()));
                Assert.AreEqual(0, registro.Filas.Count);
            }
        }

        [TestMethod]
        public void Controlador_Aprobador_ApuntaYConsultaSinCoste_PeroSinResumen()
        {
            var registro = new RegistroEnMemoria();
            ClubController c = Controlador(Empleado("Alberto", "Vendedores"), registro);

            var post = (NegotiatedContentResult<ResultadoBeneficioClubDTO>)c.PostBeneficio(Peticion(), ensayo: false);
            var get = (OkNegotiatedContentResult<ListadoBeneficiosClubDTO>)c.GetBeneficios("42178");

            Assert.AreEqual(HttpStatusCode.OK, post.StatusCode);
            Assert.IsTrue(post.Content.Hecho);
            Assert.IsNull(post.Content.Beneficio.Coste);
            Assert.AreEqual(1, get.Content.Beneficios.Count);
            Assert.IsNull(get.Content.Beneficios[0].Coste, "el coste no sale a quien aprueba");
            Assert.AreEqual(15m, registro.Filas[0].Coste, "pero se guarda");
            Assert.AreEqual(HttpStatusCode.Forbidden, Codigo(c.GetResumenBeneficios()));
            Assert.AreEqual(HttpStatusCode.OK, Codigo(c.DeleteBeneficio(1, "error")));
        }

        [TestMethod]
        public void Controlador_Informatica_EnsayoPorDefectoCosteYResumen()
        {
            var registro = new RegistroEnMemoria();
            ClubController c = Controlador(Empleado("Carlos", Constantes.GruposSeguridad.INFORMATICA), registro);

            var ensayo = (NegotiatedContentResult<ResultadoBeneficioClubDTO>)c.PostBeneficio(Peticion());
            Assert.IsTrue(ensayo.Content.Ensayo);
            Assert.AreEqual(0, registro.Filas.Count);
            Assert.AreEqual(15m, ensayo.Content.Beneficio.Coste);

            c.PostBeneficio(Peticion(), ensayo: false);
            var resumen = c.GetResumenBeneficios() as OkNegotiatedContentResult<ResumenBeneficiosClubDTO>;
            Assert.IsNotNull(resumen);
            Assert.AreEqual(15m, resumen.Content.Total.Coste);
            Assert.AreEqual(HttpStatusCode.BadRequest, Codigo(c.GetResumenBeneficios(new DateTime(2027, 2, 1), new DateTime(2027, 1, 1))));
            Assert.AreEqual(HttpStatusCode.BadRequest, Codigo(c.DeleteBeneficio(1)), "sin motivo");
        }

        [TestMethod]
        public void Controlador_SinTabla_503()
        {
            ClubController c = Controlador(Empleado("Carlos", Constantes.GruposSeguridad.DIRECCION), new RegistroEnMemoria { Tabla = false });

            Assert.AreEqual(HttpStatusCode.ServiceUnavailable, Codigo(c.PostBeneficio(Peticion(), ensayo: false)));
            Assert.AreEqual(HttpStatusCode.ServiceUnavailable, Codigo(c.GetBeneficios()));
            Assert.AreEqual(HttpStatusCode.ServiceUnavailable, Codigo(c.GetResumenBeneficios()));
        }
    }
}
