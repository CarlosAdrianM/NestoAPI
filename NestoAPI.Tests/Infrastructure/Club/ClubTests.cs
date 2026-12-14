using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Controllers;
using NestoAPI.Infraestructure.Club;
using NestoAPI.Infraestructure.Notificaciones;
using NestoAPI.Infraestructure.Vendedores;
using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Claims;
using System.Security.Principal;
using System.Threading.Tasks;
using System.Web.Http;
using System.Web.Http.Results;

namespace NestoAPI.Tests.Infrastructure.Club
{
    /// <summary>NestoAPI#918: club Oro y Platino, corte 1 (base) y corte 4 (avisos).</summary>
    [TestClass]
    public partial class ClubTests
    {
        private static readonly ParametrosClub P = new ParametrosClub { Activo = true };

        [TestInitialize]
        public void Inicializar() => ServicioClub.Invalidar();

        [TestCleanup]
        public void Limpiar() => ServicioClub.Invalidar();

        // ------------------------------------------------------------------ parámetros

        [TestMethod]
        public void Parametros_SinFilas_PorDefectoYApagado()
        {
            ParametrosClub p = ParametrosClub.Desde(null);

            Assert.IsFalse(p.Activo);
            Assert.AreEqual(new DateTime(2027, 1, 1), p.FechaVigor);
            Assert.AreEqual(5000m, p.MinimoPlatino);
            Assert.AreEqual(2500m, p.MinimoOro);
            Assert.AreEqual(15m, p.PorcentajeSalida);
            Assert.AreEqual(2000m, p.CercaDeOro);
            Assert.AreEqual(10m, p.TopeExcepciones);
            Assert.AreEqual(6, p.ImpagadosSalida);
            Assert.AreEqual(24, p.MesesImpagados);
            Assert.AreEqual(30, p.DiasSuspension);
            Assert.AreEqual(20, p.DiasAvisoImpagado);
            Assert.AreEqual(0, p.AprobadoresCalle.Count);
        }

        [TestMethod]
        public void Parametros_LeeLosDatos_ConComaYSinDominio()
        {
            ParametrosClub p = ParametrosClub.Desde(new Dictionary<string, string>
            {
                ["Club.Activo"] = "1",
                ["Club.FechaVigor"] = "2027-02-01",
                ["Club.MinimoPlatino"] = "5150,50",
                ["Club.MinimoOro"] = "2575",
                ["Club.AprobadoresCalle"] = "NUEVAVISION\\Alberto; sancho",
                ["Club.AprobadoresTelefono"] = "Manuel"
            });

            Assert.IsTrue(p.Activo);
            Assert.AreEqual(new DateTime(2027, 2, 1), p.FechaVigor);
            Assert.AreEqual(5150.50m, p.MinimoPlatino);
            Assert.AreEqual(2575m, p.MinimoOro);
            CollectionAssert.AreEqual(new[] { "Alberto", "sancho" }, p.AprobadoresCalle);
            CollectionAssert.AreEqual(new[] { "Manuel" }, p.AprobadoresTelefono);
        }

        [TestMethod]
        public void Parametros_InterruptorSoloConUno_YDatosIncoherentesPorDefecto()
        {
            ParametrosClub p = ParametrosClub.Desde(new Dictionary<string, string>
            {
                ["Club.Activo"] = "si",
                ["Club.MinimoPlatino"] = "2000",
                ["Club.MinimoOro"] = "3000",
                ["Club.DiasSuspension"] = "30",
                ["Club.DiasAvisoImpagado"] = "45",
                ["Club.ImpagadosSalida"] = "muchos"
            });

            Assert.IsFalse(p.Activo);
            Assert.AreEqual(5000m, p.MinimoPlatino);
            Assert.AreEqual(2500m, p.MinimoOro);
            Assert.AreEqual(29, p.DiasAvisoImpagado, "el aviso es siempre antes de suspender");
            Assert.AreEqual(6, p.ImpagadosSalida);
        }

        [TestMethod]
        public void Parametros_UmbralDeSalida_El85PorCiento()
        {
            Assert.AreEqual(4250m, P.UmbralSalida(NivelClub.Platino));
            Assert.AreEqual(2125m, P.UmbralSalida(NivelClub.Oro));
        }

        // ------------------------------------------------------------------ nivel, zona de aviso, cerca de Oro, impagos

        [TestMethod]
        public void Nivel_PorCompras_Fronteras()
        {
            Assert.AreEqual(NivelClub.Platino, ReglaNivelClub.PorCompras(5000m, P));
            Assert.AreEqual(NivelClub.Oro, ReglaNivelClub.PorCompras(4999.99m, P));
            Assert.AreEqual(NivelClub.Oro, ReglaNivelClub.PorCompras(2500m, P));
            Assert.AreEqual(NivelClub.Ninguno, ReglaNivelClub.PorCompras(2499.99m, P));
        }

        [TestMethod]
        public void Nivel_ZonaDeAviso_EntreElUmbralYElMinimo()
        {
            Assert.IsFalse(ReglaNivelClub.EnZonaAviso(NivelClub.Oro, 2500m, P));
            Assert.IsTrue(ReglaNivelClub.EnZonaAviso(NivelClub.Oro, 2499.99m, P));
            Assert.IsTrue(ReglaNivelClub.EnZonaAviso(NivelClub.Oro, 2125m, P));
            Assert.IsFalse(ReglaNivelClub.EnZonaAviso(NivelClub.Oro, 2124.99m, P));
            Assert.IsTrue(ReglaNivelClub.BajoUmbralSalida(NivelClub.Oro, 2124.99m, P));
            Assert.IsTrue(ReglaNivelClub.EnZonaAviso(NivelClub.Platino, 4250m, P));
            Assert.IsFalse(ReglaNivelClub.EnZonaAviso(NivelClub.Ninguno, 100m, P));
        }

        [TestMethod]
        public void Nivel_CercaDeOro_Desde2000SinLlegarYSoloNoMiembros()
        {
            Assert.IsTrue(ReglaNivelClub.CercaDeOro(NivelClub.Ninguno, 2000m, P));
            Assert.IsFalse(ReglaNivelClub.CercaDeOro(NivelClub.Ninguno, 1999.99m, P));
            Assert.IsFalse(ReglaNivelClub.CercaDeOro(NivelClub.Ninguno, 2500m, P));
            Assert.IsFalse(ReglaNivelClub.CercaDeOro(NivelClub.Oro, 2100m, P));
        }

        [TestMethod]
        public void Nivel_SuspendidoConMasDe30Dias_YAvisoAntes()
        {
            var hoy = new DateTime(2027, 3, 31);
            Assert.IsFalse(ReglaNivelClub.Suspendido(null, hoy, P));
            Assert.IsFalse(ReglaNivelClub.Suspendido(hoy.AddDays(-30), hoy, P));
            Assert.IsTrue(ReglaNivelClub.Suspendido(hoy.AddDays(-31), hoy, P));

            Assert.IsFalse(ReglaNivelClub.AvisarImpagado(hoy.AddDays(-19), hoy, P));
            Assert.IsTrue(ReglaNivelClub.AvisarImpagado(hoy.AddDays(-20), hoy, P));
            Assert.IsTrue(ReglaNivelClub.AvisarImpagado(hoy.AddDays(-30), hoy, P));
            Assert.IsFalse(ReglaNivelClub.AvisarImpagado(hoy.AddDays(-31), hoy, P), "ya está suspendida");
        }

        [TestMethod]
        public void Nivel_FaltaYPorcentajes()
        {
            Assert.AreEqual(600m, ReglaNivelClub.Falta(1900m, 2500m));
            Assert.AreEqual(0m, ReglaNivelClub.Falta(2600m, 2500m));
            Assert.AreEqual(24m, ReglaNivelClub.PorcentajeFalta(1900m, 2500m));
            Assert.AreEqual(76m, ReglaNivelClub.Porcentaje(1900m, 2500m));
        }

        [TestMethod]
        public void Vigencia_ApagadoOAntesDeLaFecha_NoVigente()
        {
            Assert.IsFalse(ReglaVigenciaClub.Vigente(new ParametrosClub(), new DateTime(2027, 6, 1)));
            Assert.IsFalse(ReglaVigenciaClub.Vigente(P, new DateTime(2026, 12, 31)));
            Assert.IsTrue(ReglaVigenciaClub.Vigente(P, new DateTime(2027, 1, 1)));
            StringAssert.Contains(ReglaVigenciaClub.MotivoNoVigente(P, new DateTime(2026, 12, 9)), "01/01/2027");
        }

        // ------------------------------------------------------------------ quién aprueba, titular y agrupación

        [TestMethod]
        public void Aprobador_Estado9EsTelefono_ElRestoCalle()
        {
            Assert.AreEqual(AprobadoresClub.TELEFONO, ReglaAprobadorClub.De(9));
            Assert.AreEqual(AprobadoresClub.CALLE, ReglaAprobadorClub.De(0));
            Assert.AreEqual(AprobadoresClub.CALLE, ReglaAprobadorClub.De(4));
            Assert.AreEqual(AprobadoresClub.CALLE, ReglaAprobadorClub.De(null));
        }

        [TestMethod]
        public void Permisos_SoloQuienEstaEnLaListaDeSuGrupo()
        {
            var p = new ParametrosClub { AprobadoresCalle = new List<string> { "Alberto" }, AprobadoresTelefono = new List<string> { "Manuel" } };

            Assert.IsTrue(ReglaPermisosClub.EsAprobador("NUEVAVISION\\alberto", AprobadoresClub.CALLE, p));
            Assert.IsFalse(ReglaPermisosClub.EsAprobador("NUEVAVISION\\Alberto", AprobadoresClub.TELEFONO, p));
            Assert.IsTrue(ReglaPermisosClub.EsAprobador("Manuel", AprobadoresClub.TELEFONO, p));
            Assert.IsFalse(ReglaPermisosClub.EsAprobador("Carlos", AprobadoresClub.CALLE, p));
            StringAssert.Contains(ReglaPermisosClub.MensajeSinAprobador(AprobadoresClub.TELEFONO, new ParametrosClub()), "Club.AprobadoresTelefono");
        }

        [TestMethod]
        public void Titular_LaFichaMasAntigua_OLaQueYaEsMiembro()
        {
            Assert.AreEqual("8244", ReglaTitularClub.Elegir(new[] { "26815", "8244" }, null));
            Assert.AreEqual("26815", ReglaTitularClub.Elegir(new[] { "8244", "26815" }, new List<string> { "26815" }));
        }

        [TestMethod]
        public void Agrupar_SumaLasFichasEquivalentes_YQuitaLosEspeciales()
        {
            var enlaces = new Dictionary<string, string> { ["42178"] = "37283" };
            var cifras = new List<CifraFichaClub>
            {
                new CifraFichaClub { Cliente = "37283", Compras = 1500m, Impagados = 1, EstadoCliente = -1, Vendedor = "JGP", Nombre = "VIEJA" },
                new CifraFichaClub { Cliente = "42178", Compras = 1200m, Impagados = 2, ImpagadosSinLiquidar = 1, ImpagadoMasAntiguo = new DateTime(2027, 1, 5),
                    EstadoCliente = 0, Vendedor = "TEL", EstadoVendedor = 9, Nombre = "NUEVA" },
                new CifraFichaClub { Cliente = Constantes.ClientesEspeciales.EL_EDEN, Compras = 90000m },
                new CifraFichaClub { Cliente = "31517", Compras = 80000m },
                new CifraFichaClub { Cliente = "500", Compras = 3000m, EstadoCliente = 0, Vendedor = "ASH" }
            };

            List<FotoClientaClub> filas = ReglaAgrupacionClub.Agrupar(cifras, enlaces, new List<string>());

            Assert.AreEqual(2, filas.Count);
            FotoClientaClub juntas = filas.Single(f => f.Cliente == "37283");
            Assert.AreEqual(2700m, juntas.Compras12Meses);
            Assert.AreEqual(3, juntas.Impagados);
            Assert.AreEqual(1, juntas.ImpagadosSinLiquidar);
            CollectionAssert.AreEqual(new[] { "37283", "42178" }, juntas.Fichas);
            Assert.AreEqual("NUEVA", juntas.Nombre, "da nombre y vendedor la ficha viva");
            Assert.AreEqual(AprobadoresClub.TELEFONO, juntas.Aprobador);
            Assert.AreEqual(new DateTime(2027, 1, 5), juntas.ImpagadoMasAntiguo);
        }

        // ------------------------------------------------------------------ propuestas

        private static FotoClientaClub Clienta(string cliente, decimal compras, int impagados = 0) =>
            new FotoClientaClub { Cliente = cliente, Compras12Meses = compras, Impagados = impagados, Vendedor = "JGP", Aprobador = AprobadoresClub.CALLE };

        private static MiembroClub Miembro(string cliente, NivelClub nivel, DateTime? desde = null) =>
            new MiembroClub { Empresa = "1", Cliente = cliente, Nivel = nivel, Desde = desde ?? new DateTime(2027, 3, 1) };

        private static readonly DateTime ABRIL_2027 = new DateTime(2027, 4, 1);
        private static readonly DateTime ENERO_2028 = new DateTime(2028, 1, 3);

        [TestMethod]
        public void Proponer_AltaOroYPlatino_YNadaSinLlegar()
        {
            PropuestaClub oro = ReglaPropuestasClub.Proponer(Clienta("1", 2500m), null, RevisionesClub.TRIMESTRAL, ABRIL_2027, P);
            PropuestaClub platino = ReglaPropuestasClub.Proponer(Clienta("2", 5000m), null, RevisionesClub.TRIMESTRAL, ABRIL_2027, P);

            Assert.AreEqual(TiposPropuestaClub.ALTA, oro.Tipo);
            Assert.AreEqual(NivelClub.Oro, oro.NivelPropuesto);
            Assert.AreEqual(2500m, oro.Minimo);
            Assert.AreEqual("2027-04", oro.Periodo);
            Assert.AreEqual(NivelClub.Platino, platino.NivelPropuesto);
            Assert.IsNull(ReglaPropuestasClub.Proponer(Clienta("3", 2499.99m), null, RevisionesClub.TRIMESTRAL, ABRIL_2027, P));
        }

        [TestMethod]
        public void Proponer_SubidaEnCualquierRevision_BajadaSoloAlCierre()
        {
            PropuestaClub subida = ReglaPropuestasClub.Proponer(Clienta("1", 5100m), Miembro("1", NivelClub.Oro), RevisionesClub.TRIMESTRAL, ABRIL_2027, P);
            Assert.AreEqual(TiposPropuestaClub.SUBIDA, subida.Tipo);
            Assert.AreEqual(NivelClub.Platino, subida.NivelPropuesto);

            Assert.IsNull(ReglaPropuestasClub.Proponer(Clienta("2", 1000m), Miembro("2", NivelClub.Platino), RevisionesClub.TRIMESTRAL, ABRIL_2027, P),
                "en una revisión trimestral nunca se baja");
        }

        [TestMethod]
        public void Proponer_CierreDelAnio_PlatinoPasaAOroOSale()
        {
            PropuestaClub aOro = ReglaPropuestasClub.Proponer(Clienta("1", 4249.99m), Miembro("1", NivelClub.Platino), RevisionesClub.CIERRE_ANIO, ENERO_2028, P);
            PropuestaClub zona = ReglaPropuestasClub.Proponer(Clienta("2", 4250m), Miembro("2", NivelClub.Platino), RevisionesClub.CIERRE_ANIO, ENERO_2028, P);
            PropuestaClub fuera = ReglaPropuestasClub.Proponer(Clienta("3", 2124.99m), Miembro("3", NivelClub.Platino), RevisionesClub.CIERRE_ANIO, ENERO_2028, P);
            PropuestaClub aOroPorLosPelos = ReglaPropuestasClub.Proponer(Clienta("4", 2125m), Miembro("4", NivelClub.Platino), RevisionesClub.CIERRE_ANIO, ENERO_2028, P);
            PropuestaClub oroFuera = ReglaPropuestasClub.Proponer(Clienta("5", 2124.99m), Miembro("5", NivelClub.Oro), RevisionesClub.CIERRE_ANIO, ENERO_2028, P);

            Assert.AreEqual(TiposPropuestaClub.BAJADA, aOro.Tipo);
            Assert.AreEqual(NivelClub.Oro, aOro.NivelPropuesto);
            Assert.AreEqual(5000m, aOro.Minimo);
            Assert.IsNull(zona, "zona de aviso: no se propone bajar");
            Assert.AreEqual(TiposPropuestaClub.SALIDA, fuera.Tipo);
            Assert.AreEqual(TiposPropuestaClub.BAJADA, aOroPorLosPelos.Tipo);
            Assert.AreEqual(TiposPropuestaClub.SALIDA, oroFuera.Tipo);
        }

        [TestMethod]
        public void Proponer_CierreDelAnio_LaListaInicialNoSeRevisaEnEnero2027()
        {
            var enero2027 = new DateTime(2027, 1, 4);
            MiembroClub inicial = Miembro("1", NivelClub.Oro, new DateTime(2026, 12, 20));

            Assert.IsNull(ReglaPropuestasClub.Proponer(Clienta("1", 1000m), inicial, RevisionesClub.CIERRE_ANIO, enero2027, P));
            Assert.IsNotNull(ReglaPropuestasClub.Proponer(Clienta("1", 1000m), inicial, RevisionesClub.CIERRE_ANIO, new DateTime(2028, 1, 3), P));
        }

        [TestMethod]
        public void Proponer_SeisImpagados_SalidaDelMiembroYNadaAlQueNoLoEs()
        {
            PropuestaClub salida = ReglaPropuestasClub.Proponer(Clienta("1", 9000m, impagados: 6), Miembro("1", NivelClub.Platino), RevisionesClub.TRIMESTRAL, ABRIL_2027, P);

            Assert.AreEqual(TiposPropuestaClub.SALIDA, salida.Tipo);
            Assert.AreEqual(CausasPropuestaClub.IMPAGADOS, salida.Causa);
            Assert.IsNull(ReglaPropuestasClub.Proponer(Clienta("1", 9000m, impagados: 5), Miembro("1", NivelClub.Platino), RevisionesClub.TRIMESTRAL, ABRIL_2027, P));
            Assert.IsNull(ReglaPropuestasClub.Proponer(Clienta("2", 9000m, impagados: 6), null, RevisionesClub.TRIMESTRAL, ABRIL_2027, P));
        }

        [TestMethod]
        public void Planificar_NoDuplica_CaducaLoQueYaNoVale_YGuardaLasBajadasEnTrimestral()
        {
            var foto = new List<FotoClientaClub> { Clienta("1", 2600m), Clienta("2", 5200m), Clienta("3", 1000m), Clienta("4", 1000m) };
            var miembros = new List<MiembroClub> { Miembro("2", NivelClub.Oro), Miembro("4", NivelClub.Platino) };
            var pendientes = new List<PropuestaClub>
            {
                new PropuestaClub { Id = 10, Cliente = "1", Tipo = TiposPropuestaClub.ALTA, NivelPropuesto = NivelClub.Oro, Causa = CausasPropuestaClub.COMPRAS, Estado = EstadosPropuestaClub.PENDIENTE },
                new PropuestaClub { Id = 11, Cliente = "3", Tipo = TiposPropuestaClub.ALTA, NivelPropuesto = NivelClub.Oro, Causa = CausasPropuestaClub.COMPRAS, Estado = EstadosPropuestaClub.PENDIENTE },
                new PropuestaClub { Id = 12, Cliente = "4", Tipo = TiposPropuestaClub.SALIDA, NivelActual = NivelClub.Platino, Causa = CausasPropuestaClub.COMPRAS, Estado = EstadosPropuestaClub.PENDIENTE },
                new PropuestaClub { Id = 13, Cliente = "99", Tipo = TiposPropuestaClub.ALTA, NivelPropuesto = NivelClub.Oro, Causa = CausasPropuestaClub.COMPRAS, Estado = EstadosPropuestaClub.PENDIENTE }
            };

            ReglaPropuestasClub.PlanRevision plan = ReglaPropuestasClub.Planificar(foto, miembros, pendientes, RevisionesClub.TRIMESTRAL, ABRIL_2027, P);

            Assert.AreEqual(1, plan.Nuevas.Count);
            Assert.AreEqual("2", plan.Nuevas[0].Cliente);
            Assert.AreEqual(TiposPropuestaClub.SUBIDA, plan.Nuevas[0].Tipo);
            CollectionAssert.AreEquivalent(new[] { 10, 12 }, plan.Siguen.Select(x => x.Id).ToList());
            CollectionAssert.AreEquivalent(new[] { 11, 13 }, plan.Caducan.Select(x => x.Id).ToList());
        }

        // ------------------------------------------------------------------ excepciones y revisión automática

        [TestMethod]
        public void Excepciones_TopeDel10PorCientoContandoALaNueva()
        {
            Assert.AreEqual(2, ReglaExcepcionesClub.Tope(21, 10m));
            Assert.IsTrue(ReglaExcepcionesClub.Cabe(21, 2, 10m));
            Assert.IsFalse(ReglaExcepcionesClub.Cabe(21, 3, 10m));
            Assert.IsFalse(ReglaExcepcionesClub.Cabe(9, 1, 10m), "con menos de 10 miembros no cabe ninguna");
            Assert.IsTrue(ReglaExcepcionesClub.Cabe(10, 1, 10m));
            StringAssert.Contains(ReglaExcepcionesClub.MensajeTope(NivelClub.Oro, 21, 3, 10m), "el tope es el 10 % (2)");
        }

        [TestMethod]
        public void RevisionAutomatica_EneroCierre_TrimestresSube_UnaVez()
        {
            Assert.AreEqual(RevisionesClub.CIERRE_ANIO, ReglaRevisionAutomaticaClub.Toca(new DateTime(2028, 1, 2), P, false));
            Assert.AreEqual(RevisionesClub.TRIMESTRAL, ReglaRevisionAutomaticaClub.Toca(new DateTime(2027, 4, 1), P, false));
            Assert.AreEqual(RevisionesClub.TRIMESTRAL, ReglaRevisionAutomaticaClub.Toca(new DateTime(2027, 10, 1), P, false));
            Assert.IsNull(ReglaRevisionAutomaticaClub.Toca(new DateTime(2027, 2, 1), P, false));
            Assert.IsNull(ReglaRevisionAutomaticaClub.Toca(new DateTime(2027, 4, 2), P, true));
            Assert.IsNull(ReglaRevisionAutomaticaClub.Toca(new DateTime(2026, 10, 1), P, false), "antes de la vigencia");
            Assert.IsNull(ReglaRevisionAutomaticaClub.Toca(new DateTime(2027, 4, 1), new ParametrosClub(), false), "apagado");
            Assert.AreEqual("Revisión 2027-04", ReglaRevisionAutomaticaClub.Clave(new DateTime(2027, 4, 1)));
        }

        [TestMethod]
        public void VistoBueno_AprobarYRechazar()
        {
            var p = new ParametrosClub();
            var alta = new PropuestaClub { Id = 1, Empresa = "1", Cliente = "5", Tipo = TiposPropuestaClub.ALTA, NivelPropuesto = NivelClub.Oro, Compras12Meses = 2600m };
            var bajada = new PropuestaClub { Id = 2, Empresa = "1", Cliente = "6", Tipo = TiposPropuestaClub.BAJADA, Causa = CausasPropuestaClub.COMPRAS,
                NivelActual = NivelClub.Platino, NivelPropuesto = NivelClub.Oro, Compras12Meses = 4000m };
            var salidaImpagos = new PropuestaClub { Id = 3, Empresa = "1", Cliente = "7", Tipo = TiposPropuestaClub.SALIDA, Causa = CausasPropuestaClub.IMPAGADOS,
                NivelActual = NivelClub.Oro, Compras12Meses = 3000m };

            CambioClub aprobada = ReglaVistoBuenoClub.Cambio(alta, true, null, p);
            Assert.IsTrue(aprobada.CambiaMiembro);
            Assert.AreEqual(NivelClub.Oro, aprobada.NivelNuevo);
            Assert.IsFalse(aprobada.Excepcion);

            Assert.IsFalse(ReglaVistoBuenoClub.Cambio(alta, false, "No", p).CambiaMiembro, "rechazar un alta no cambia nada");

            CambioClub mantenida = ReglaVistoBuenoClub.Cambio(bajada, false, "Clienta histórica", p);
            Assert.IsTrue(mantenida.CambiaMiembro);
            Assert.IsTrue(mantenida.Excepcion, "sigue sin llegar al mínimo: excepción, con tope");
            Assert.AreEqual(NivelClub.Platino, mantenida.NivelNuevo);
            Assert.AreEqual("Clienta histórica", mantenida.MotivoExcepcion);
            Assert.AreEqual(TiposHistorialClub.MANTENIDA, mantenida.TipoHistorial);

            Assert.IsFalse(ReglaVistoBuenoClub.Cambio(salidaImpagos, false, "Ya pagó", p).CambiaMiembro, "llega al mínimo: no es excepción");

            Assert.IsNull(ReglaVistoBuenoClub.MotivoNoExcepcion(NivelClub.Ninguno, NivelClub.Oro, 1800m, p));
            StringAssert.Contains(ReglaVistoBuenoClub.MotivoNoExcepcion(NivelClub.Ninguno, NivelClub.Oro, 2600m, p), "no es una excepción");
            StringAssert.Contains(ReglaVistoBuenoClub.MotivoNoExcepcion(NivelClub.Oro, NivelClub.Oro, 1800m, p), "Ya es miembro");
        }

        // ------------------------------------------------------------------ servicio (con un repositorio falso)

        private sealed class RepoFalso : IRepositorioClub
        {
            public bool Tablas = true;
            public Dictionary<string, string> Parametros = new Dictionary<string, string> { ["Club.Activo"] = "1", ["Club.AprobadoresCalle"] = "Alberto" };
            public FotoClub Foto;
            public List<MiembroClub> Miembros = new List<MiembroClub>();
            public List<PropuestaClub> Propuestas = new List<PropuestaClub>();
            public List<CifraFichaClub> Cifras = new List<CifraFichaClub>();
            public DateTime? Impagado;
            public bool LanzarAlLeerMiembros;
            public int LecturasCifras, LecturasImpagado, Revisiones;
            public FotoClub FotoGuardada;
            public CambioClub UltimoCambio;
            public ResultadoCambioClub RespuestaCambio = new ResultadoCambioClub { Hecho = true, Codigo = ResultadoCambioClub.HECHO };
            public List<(string Tabla, string Clave)> Apuntes = new List<(string, string)>();
            public List<string> Rastros = new List<string>();

            public bool ExistenTablas() => Tablas;
            public Dictionary<string, string> LeerParametros(string empresa) => Parametros;
            public List<CifraFichaClub> LeerCifras(string empresa, DateTime desdeCompras, DateTime desdeImpagados, DateTime hasta) { LecturasCifras++; return Cifras; }
            public int GuardarFoto(FotoClub foto, string usuario, int fotosQueSeGuardan) { FotoGuardada = foto; Foto = foto; return 7; }
            public FotoClub LeerUltimaFoto(string empresa) => Foto;
            public List<MiembroClub> LeerMiembros(string empresa) => LanzarAlLeerMiembros ? throw new InvalidOperationException("sin BD") : Miembros;
            public List<PropuestaClub> LeerPropuestas(string empresa, string estado, DateTime? desde) => Propuestas.Where(x => estado == null || x.Estado == estado).ToList();
            public PropuestaClub LeerPropuesta(int id) => Propuestas.FirstOrDefault(x => x.Id == id);
            public void GuardarRevision(string empresa, ReglaPropuestasClub.PlanRevision plan, int? fotoId, string claveRastro, string usuario) => Revisiones++;
            public bool HayRastro(string tabla, string clave) => Rastros.Contains(clave);
            public List<string> LeerRastros(string tabla, DateTime desde) => Rastros;
            public void Apuntar(string tabla, string clave, string detalle, string usuario) => Apuntes.Add((tabla, clave));
            public DateTime? LeerImpagadoSinLiquidar(string empresa, IEnumerable<string> fichas, DateTime desde) { LecturasImpagado++; return Impagado; }
            public int? LanzarEnPropuesta;
            public List<CambioClub> Cambios = new List<CambioClub>();
            public ResultadoCambioClub AplicarCambio(CambioClub cambio)
            {
                if (LanzarEnPropuesta.HasValue && cambio.PropuestaId == LanzarEnPropuesta)
                {
                    throw new InvalidOperationException("Se ha caído la conexión");
                }
                UltimoCambio = cambio;
                Cambios.Add(cambio);
                return RespuestaCambio;
            }

            // 14/12/26: la pantalla de Nesto
            public DatosClientasClub Datos = new DatosClientasClub();
            public bool LanzarAlLeerDatos;
            public int LecturasDatos;
            public List<string> ClientesLeidos = new List<string>();
            public List<string> VendedoresLeidos = new List<string>();
            public DesgloseComprasClub Desglose = new DesgloseComprasClub { Existe = true };
            public bool LanzarAlLeerDesglose;
            public int LecturasDesglose;
            public List<string> FichasDesglose;
            public (DateTime Desde, DateTime DesdeImpagados, DateTime Hasta) PeriodoDesglose;

            public DatosClientasClub LeerDatosClientas(string empresa, IReadOnlyCollection<string> clientes, IReadOnlyCollection<string> vendedores)
            {
                LecturasDatos++;
                ClientesLeidos = clientes.ToList();
                VendedoresLeidos = vendedores.ToList();
                return LanzarAlLeerDatos ? throw new InvalidOperationException("sin BD") : Datos;
            }

            public DesgloseComprasClub LeerDesgloseCompras(string empresa, string cliente, IReadOnlyCollection<string> fichas, DateTime desdeCompras,
                DateTime desdeImpagados, DateTime hasta)
            {
                LecturasDesglose++;
                FichasDesglose = fichas.ToList();
                PeriodoDesglose = (desdeCompras, desdeImpagados, hasta);
                return LanzarAlLeerDesglose ? throw new InvalidOperationException("sin BD") : Desglose;
            }
        }

        private static readonly DateTime HOY = new DateTime(2027, 2, 10, 9, 0, 0);

        private static ServicioClub Servicio(RepoFalso repo, DateTime? ahora = null, List<Exception> errores = null) =>
            new ServicioClub(() => repo, e => new Dictionary<string, string> { ["42178"] = "37283" }, () => ahora ?? HOY, ex => errores?.Add(ex));

        private static FotoClub Foto(DateTime fecha, params FotoClientaClub[] filas) => new FotoClub { Id = 3, Empresa = "1", Fecha = fecha, Filas = filas.ToList() };

        [TestMethod]
        public void NivelVigente_ApagadoOAntesDeLaFecha_NadieEsMiembro()
        {
            var repo = new RepoFalso { Miembros = { Miembro("37283", NivelClub.Platino) } };
            repo.Parametros["Club.Activo"] = "0";
            Assert.AreEqual(NivelClub.Ninguno, Servicio(repo).NivelVigente("1", "37283").Nivel);

            ServicioClub.Invalidar();
            repo.Parametros["Club.Activo"] = "1";
            Assert.AreEqual(NivelClub.Ninguno, Servicio(repo, new DateTime(2026, 12, 31)).NivelVigente("1", "37283").Nivel);
            Assert.AreEqual(0, repo.LecturasImpagado);
        }

        [TestMethod]
        public void NivelVigente_PorCualquierFichaEquivalente_ConCacheYSuspension()
        {
            var repo = new RepoFalso
            {
                Miembros = { Miembro("37283", NivelClub.Oro) },
                Foto = Foto(HOY.Date, new FotoClientaClub { Cliente = "37283", Fichas = new List<string> { "37283", "42178" }, Compras12Meses = 3000m })
            };
            ServicioClub servicio = Servicio(repo);

            NivelVigenteClub nivel = servicio.NivelVigente("1", "42178 ");
            Assert.AreEqual(NivelClub.Oro, nivel.Nivel);
            Assert.AreEqual("37283", nivel.Titular);
            Assert.IsFalse(nivel.Suspendido);
            Assert.IsTrue(nivel.ConBeneficios);
            _ = servicio.NivelVigente("1", "37283");
            Assert.AreEqual(1, repo.LecturasImpagado, "el impagado se lee una vez y se guarda en caché");

            ServicioClub.Invalidar();
            repo.Impagado = HOY.Date.AddDays(-31);
            NivelVigenteClub suspendida = Servicio(repo).NivelVigente("1", "42178");
            Assert.AreEqual(NivelClub.Oro, suspendida.Nivel, "no pierde el nivel");
            Assert.IsTrue(suspendida.Suspendido);
            Assert.IsFalse(suspendida.ConBeneficios);
            StringAssert.Contains(suspendida.Motivo, "suspendidos");
        }

        [TestMethod]
        public void NivelVigente_SiFallaLaBd_NoEsMiembroYNoLanza()
        {
            var errores = new List<Exception>();
            var repo = new RepoFalso { LanzarAlLeerMiembros = true };

            NivelVigenteClub nivel = Servicio(repo, errores: errores).NivelVigente("1", "123");

            Assert.AreEqual(NivelClub.Ninguno, nivel.Nivel);
            Assert.AreEqual(1, errores.Count);
        }

        [TestMethod]
        public void ProcesarNoche_ApagadoNoHaceLaConsultaPesada()
        {
            var repo = new RepoFalso();
            repo.Parametros["Club.Activo"] = "0";

            _ = Servicio(repo).ProcesarNoche("1");

            Assert.AreEqual(0, repo.LecturasCifras);
            Assert.IsNull(repo.FotoGuardada);
        }

        [TestMethod]
        public void ProcesarNoche_EncendidoCalculaLaFoto_YRevisaLaPrimeraNocheDelTrimestre()
        {
            var repo = new RepoFalso
            {
                Cifras =
                {
                    new CifraFichaClub { Cliente = "37283", Compras = 2000m, EstadoCliente = 0 },
                    new CifraFichaClub { Cliente = "42178", Compras = 1000m, EstadoCliente = 0 },
                    new CifraFichaClub { Cliente = "9", Compras = 100m }
                }
            };

            ResultadoFotoClubDTO r = Servicio(repo, new DateTime(2027, 4, 1, 3, 35, 0)).ProcesarNoche("1");

            Assert.AreEqual(7, r.FotoId);
            Assert.AreEqual(2, repo.FotoGuardada.Filas.Count);
            Assert.AreEqual(3000m, repo.FotoGuardada.Filas.Single(f => f.Cliente == "37283").Compras12Meses);
            Assert.AreEqual(1, r.AlcanzanOro);
            Assert.AreEqual(1, repo.Revisiones);

            ServicioClub.Invalidar();
            repo.Rastros.Add("Revisión 2027-04");
            _ = Servicio(repo, new DateTime(2027, 4, 2, 3, 35, 0)).ProcesarNoche("1");
            Assert.AreEqual(1, repo.Revisiones, "una revisión por trimestre");
        }

        [TestMethod]
        public void Revisar_EnsayoNoEscribe_YSinFotoOVieja409()
        {
            var repo = new RepoFalso();
            ServicioClub servicio = Servicio(repo);

            Assert.AreEqual(409, servicio.Revisar("1", RevisionesClub.TRIMESTRAL, "Carlos", true).Http);
            repo.Foto = Foto(HOY.Date.AddDays(-4), Clienta("1", 3000m));
            Assert.AreEqual(409, servicio.Revisar("1", RevisionesClub.TRIMESTRAL, "Carlos", true).Http);
            Assert.AreEqual(400, servicio.Revisar("1", "Semestral", "Carlos", true).Http);

            repo.Foto = Foto(HOY.Date, Clienta("1", 3000m));
            ResultadoRevisionClubDTO ensayo = servicio.Revisar("1", RevisionesClub.TRIMESTRAL, "Carlos", true);
            Assert.AreEqual(200, ensayo.Http);
            Assert.AreEqual(1, ensayo.Nuevas.Count);
            Assert.AreEqual(0, repo.Revisiones);
            _ = servicio.Revisar("1", RevisionesClub.TRIMESTRAL, "Carlos", false);
            Assert.AreEqual(1, repo.Revisiones);
        }

        [TestMethod]
        public void Aprobar_SoloQuienApruebaSuGrupo()
        {
            var repo = new RepoFalso
            {
                Propuestas =
                {
                    new PropuestaClub { Id = 5, Empresa = "1", Cliente = "1", Tipo = TiposPropuestaClub.ALTA, NivelPropuesto = NivelClub.Oro,
                        Aprobador = AprobadoresClub.TELEFONO, Estado = EstadosPropuestaClub.PENDIENTE },
                    new PropuestaClub { Id = 6, Empresa = "1", Cliente = "2", Tipo = TiposPropuestaClub.ALTA, NivelPropuesto = NivelClub.Oro,
                        Aprobador = AprobadoresClub.CALLE, Estado = EstadosPropuestaClub.PENDIENTE }
                }
            };
            ServicioClub servicio = Servicio(repo);

            Assert.AreEqual(403, servicio.Aprobar(5, "NUEVAVISION\\Alberto", false).Http);
            Assert.AreEqual(404, servicio.Aprobar(99, "NUEVAVISION\\Alberto", false).Http);
            Assert.IsNull(repo.UltimoCambio);
            // Carlos, 09/12/26: Dirección aprueba aunque no esté en la lista del grupo (en ensayo, para no cambiar nada)
            Assert.AreNotEqual(403, servicio.Aprobar(5, "NUEVAVISION\\Alberto", true, esDireccion: true).Http);

            ResultadoCambioClubDTO r = servicio.Aprobar(6, "NUEVAVISION\\Alberto", false);
            Assert.AreEqual(200, r.Http);
            Assert.IsTrue(r.Hecho);
            Assert.AreEqual("Oro", r.NivelNuevo);
            Assert.AreEqual("NUEVAVISION\\Alberto", repo.UltimoCambio.Usuario);
            Assert.AreEqual(6, repo.UltimoCambio.PropuestaId);

            Assert.AreEqual(400, servicio.Rechazar(6, "NUEVAVISION\\Alberto", " ", false).Http, "rechazar exige el motivo");
        }

        [TestMethod]
        public void Aprobar_ElTopeSeComprueba_EnElRepositorio_Y409()
        {
            var repo = new RepoFalso
            {
                Propuestas =
                {
                    new PropuestaClub { Id = 6, Empresa = "1", Cliente = "2", Tipo = TiposPropuestaClub.SALIDA, Causa = CausasPropuestaClub.COMPRAS,
                        NivelActual = NivelClub.Oro, Compras12Meses = 1000m, Aprobador = AprobadoresClub.CALLE, Estado = EstadosPropuestaClub.PENDIENTE }
                },
                RespuestaCambio = new ResultadoCambioClub { Codigo = ResultadoCambioClub.TOPE_EXCEPCIONES, Mensaje = "No se puede: …" }
            };

            ResultadoCambioClubDTO r = Servicio(repo).Rechazar(6, "Alberto", "Es de la casa", false);

            Assert.AreEqual(409, r.Http);
            Assert.AreEqual(ResultadoCambioClub.TOPE_EXCEPCIONES, r.Codigo);
            Assert.IsTrue(repo.UltimoCambio.Excepcion);
            Assert.AreEqual(10m, repo.UltimoCambio.TopeExcepciones);
        }

        [TestMethod]
        public void Excepcion_MotivoObligatorio_SoloSiNoLlega_YConEnsayo()
        {
            var repo = new RepoFalso
            {
                Foto = Foto(HOY.Date,
                    new FotoClientaClub { Cliente = "37283", Fichas = new List<string> { "37283", "42178" }, Compras12Meses = 1800m, Aprobador = AprobadoresClub.CALLE },
                    new FotoClientaClub { Cliente = "500", Fichas = new List<string> { "500" }, Compras12Meses = 2600m, Aprobador = AprobadoresClub.CALLE })
            };
            ServicioClub servicio = Servicio(repo);

            Assert.AreEqual(400, servicio.Excepcion(new PeticionExcepcionClubDTO { Cliente = "42178", Nivel = "Oro" }, "Alberto", true).Http);
            Assert.AreEqual(400, servicio.Excepcion(new PeticionExcepcionClubDTO { Cliente = "42178", Nivel = "Bronce", Motivo = "x" }, "Alberto", true).Http);
            Assert.AreEqual(409, servicio.Excepcion(new PeticionExcepcionClubDTO { Cliente = "500", Nivel = "Oro", Motivo = "x" }, "Alberto", true).Http);
            Assert.AreEqual(409, servicio.Excepcion(new PeticionExcepcionClubDTO { Cliente = "777", Nivel = "Oro", Motivo = "x" }, "Alberto", true).Http);
            Assert.AreEqual(403, servicio.Excepcion(new PeticionExcepcionClubDTO { Cliente = "42178", Nivel = "Oro", Motivo = "x" }, "Manuel", true).Http);

            ResultadoCambioClubDTO r = servicio.Excepcion(new PeticionExcepcionClubDTO { Cliente = "42178", Nivel = "Oro", Motivo = "Abre su segundo centro" }, "Alberto", true);
            Assert.AreEqual(200, r.Http);
            Assert.IsTrue(r.Ensayo);
            Assert.IsFalse(r.Hecho);
            Assert.AreEqual("37283", repo.UltimoCambio.Cliente, "se registra con el titular");
            Assert.IsTrue(repo.UltimoCambio.Excepcion);
            Assert.IsTrue(repo.UltimoCambio.Ensayo);
            Assert.AreEqual("Abre su segundo centro", repo.UltimoCambio.MotivoExcepcion);
        }

        [TestMethod]
        public void NivelCliente_AntesDeLaVigencia_SinCifras_YDespuesLoQueLeFalta()
        {
            var repo = new RepoFalso
            {
                Miembros = { Miembro("37283", NivelClub.Oro) },
                Foto = Foto(HOY.Date, new FotoClientaClub { Cliente = "37283", Fichas = new List<string> { "37283", "42178" }, Compras12Meses = 2300m },
                    new FotoClientaClub { Cliente = "8", Fichas = new List<string> { "8" }, Compras12Meses = 2100m })
            };

            NivelClienteClubDTO antes = Servicio(repo, new DateTime(2026, 12, 20)).NivelCliente("1", "42178");
            Assert.IsFalse(antes.Vigente);
            Assert.IsNull(antes.Nivel);
            Assert.IsNull(antes.Compras12Meses);

            ServicioClub.Invalidar();
            NivelClienteClubDTO miembro = Servicio(repo).NivelCliente("1", "42178");
            Assert.AreEqual("Oro", miembro.Nivel);
            Assert.AreEqual(200m, miembro.FaltaParaMantener);
            Assert.IsTrue(miembro.ZonaAviso);
            Assert.AreEqual("Platino", miembro.SiguienteNivel);
            Assert.AreEqual(2700m, miembro.FaltaParaSubir);

            NivelClienteClubDTO cerca = Servicio(repo).NivelCliente("1", "8");
            Assert.IsNull(cerca.Nivel);
            Assert.IsTrue(cerca.CercaDeOro);
            Assert.AreEqual(400m, cerca.FaltaParaOro);
        }

        [TestMethod]
        public void Listados_FiltranPorVendedorYAprobador()
        {
            var repo = new RepoFalso
            {
                Miembros = { Miembro("1", NivelClub.Oro), Miembro("2", NivelClub.Platino) },
                Foto = Foto(HOY.Date,
                    new FotoClientaClub { Cliente = "1", Compras12Meses = 2400m, Vendedor = "JGP", Aprobador = AprobadoresClub.CALLE },
                    new FotoClientaClub { Cliente = "2", Compras12Meses = 6000m, Vendedor = "TEL", Aprobador = AprobadoresClub.TELEFONO },
                    new FotoClientaClub { Cliente = "3", Compras12Meses = 2600m, Vendedor = "JGP", Aprobador = AprobadoresClub.CALLE },
                    new FotoClientaClub { Cliente = "4", Compras12Meses = 2050m, Vendedor = "TEL", Aprobador = AprobadoresClub.TELEFONO })
            };
            ServicioClub servicio = Servicio(repo);

            ListadoMiembrosClubDTO todos = servicio.Miembros("1", null, null);
            Assert.AreEqual(2, todos.Miembros.Count);
            Assert.AreEqual("2", todos.Miembros[0].Cliente, "Platino primero");
            Assert.IsTrue(todos.Miembros[1].ZonaAviso);
            Assert.AreEqual(1, servicio.Miembros("1", v => v == "JGP", null).Miembros.Count);
            Assert.AreEqual(1, servicio.Miembros("1", null, "telefono").Miembros.Count);

            ListadoPropuestasClubDTO propuestas = servicio.Propuestas("1", null, null);
            Assert.AreEqual("3", propuestas.Candidatas.Single().Cliente);
            Assert.AreEqual("4", propuestas.CercaDeOro.Single().Cliente);
            Assert.AreEqual(0, servicio.Propuestas("1", v => v == "JGP", null).CercaDeOro.Count);
        }

        // ------------------------------------------------------------------ controlador

        private static IPrincipal Usuario(string nombre, params string[] grupos)
        {
            var claims = new List<Claim> { new Claim(ClaimTypes.Name, "NUEVAVISION\\" + nombre) };
            claims.AddRange(grupos.Select(g => new Claim(ClaimTypes.Role, "NUEVAVISION\\" + g)));
            return new ClaimsPrincipal(new ClaimsIdentity(claims, "prueba"));
        }

        private static IPrincipal ClienteTienda(string cliente) =>
            new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim(ClaimTypes.Name, "cliente@correo.es"), new Claim("cliente", cliente) }, "prueba"));

        private static (ClubController Controlador, IServicioVendedoresVisibles Visibles, IProgramadorClub Programador) Controlador(IPrincipal usuario,
            RepoFalso repo = null, DateTime? ahoraMadrid = null)
        {
            IServicioVendedoresVisibles visibles = A.Fake<IServicioVendedoresVisibles>();
            IServicioVendedores vendedores = A.Fake<IServicioVendedores>();
            IProgramadorClub programador = A.Fake<IProgramadorClub>();
            A.CallTo(() => programador.Programar(A<DateTime>._, A<string>._)).Returns("p1");
            A.CallTo(() => programador.Encolar(A<string>._)).Returns("e1");
            var controlador = new ClubController(Servicio(repo ?? new RepoFalso()), visibles, vendedores, programador, () => ahoraMadrid ?? HOY)
            {
                Request = new HttpRequestMessage(),
                Configuration = new HttpConfiguration(),
                User = usuario
            };
            return (controlador, visibles, programador);
        }

        [TestMethod]
        public void Controlador_ClienteDeLaTienda_SoloSuNivel()
        {
            var (controlador, _, _) = Controlador(ClienteTienda("42178"));

            Assert.IsInstanceOfType(controlador.GetNivelCliente("42178"), typeof(OkNegotiatedContentResult<NivelClienteClubDTO>));
            var otro = controlador.GetNivelCliente("500") as NegotiatedContentResult<string>;
            Assert.AreEqual(HttpStatusCode.Forbidden, otro.StatusCode);
            var aprobar = controlador.PostAprobar(1) as NegotiatedContentResult<string>;
            Assert.AreEqual(HttpStatusCode.Forbidden, aprobar.StatusCode);
        }

        [TestMethod]
        public async Task Controlador_VendedorAjeno403_YVendedorSinVigenciaNoVeMiembros()
        {
            var repo = new RepoFalso { Miembros = { Miembro("1", NivelClub.Oro) }, Foto = Foto(HOY.Date, new FotoClientaClub { Cliente = "1", Vendedor = "JGP" }) };
            repo.Parametros["Club.FechaVigor"] = "2027-06-01";
            var (controlador, visibles, _) = Controlador(Usuario("Javier"), repo);
            A.CallTo(() => visibles.PuedeVer(A<IPrincipal>._, "1", "OTR")).Returns(Task.FromResult(false));
            A.CallTo(() => visibles.LeerVisibles(A<IPrincipal>._, "1")).Returns(Task.FromResult(new List<VendedorVisibleDTO> { new VendedorVisibleDTO { Vendedor = "JGP" } }));

            var prohibido = await controlador.GetVendedor("OTR") as NegotiatedContentResult<string>;
            Assert.AreEqual(HttpStatusCode.Forbidden, prohibido.StatusCode);

            var miembros = await controlador.GetMiembros() as OkNegotiatedContentResult<ListadoMiembrosClubDTO>;
            Assert.AreEqual(0, miembros.Content.Miembros.Count, "antes de la vigencia el vendedor no ve a nadie como miembro");
        }

        [TestMethod]
        public async Task Controlador_DireccionVeTodo()
        {
            var repo = new RepoFalso { Miembros = { Miembro("1", NivelClub.Oro) }, Foto = Foto(HOY.Date, new FotoClientaClub { Cliente = "1", Vendedor = "JGP" }) };
            var (controlador, visibles, _) = Controlador(Usuario("Carlos", "Dirección"), repo);

            var miembros = await controlador.GetMiembros() as OkNegotiatedContentResult<ListadoMiembrosClubDTO>;

            Assert.AreEqual(1, miembros.Content.Miembros.Count);
            A.CallTo(() => visibles.LeerVisibles(A<IPrincipal>._, A<string>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public void Controlador_FotoYRevision_SoloGestion_YEnHorarioSeProgramaALas21()
        {
            var (vendedor, _, _) = Controlador(Usuario("Javier"));
            Assert.AreEqual(HttpStatusCode.Forbidden, (vendedor.PostCalcularFoto() as NegotiatedContentResult<string>).StatusCode);
            Assert.AreEqual(HttpStatusCode.Forbidden, (vendedor.PostRevision() as NegotiatedContentResult<string>).StatusCode);

            var (gestor, _, programador) = Controlador(Usuario("Carlos", "Informática"));
            var r = gestor.PostCalcularFoto() as NegotiatedContentResult<LanzamientoFotoClubDTO>;
            Assert.AreEqual(HttpStatusCode.Accepted, r.StatusCode);
            Assert.IsTrue(r.Content.Programado);
            A.CallTo(() => programador.Programar(new DateTime(2027, 2, 10, 21, 0, 0), A<string>._)).MustHaveHappenedOnceExactly();

            var ahora = gestor.PostCalcularFoto(ahora: true) as NegotiatedContentResult<LanzamientoFotoClubDTO>;
            Assert.IsFalse(ahora.Content.Programado);
        }

        // ------------------------------------------------------------------ corte 4: avisos

        [TestMethod]
        public void Avisos_CuandoTocaLaLista()
        {
            Assert.IsTrue(ReglaAvisosClub.TocaListaZona(new DateTime(2027, 2, 1)), "primer lunes de febrero");
            Assert.IsFalse(ReglaAvisosClub.TocaListaZona(new DateTime(2027, 2, 8)), "segundo lunes de febrero");
            Assert.IsTrue(ReglaAvisosClub.TocaListaZona(new DateTime(2027, 3, 15)), "cualquier lunes del último mes del trimestre");
            Assert.IsFalse(ReglaAvisosClub.TocaListaZona(new DateTime(2027, 3, 18)));
            Assert.IsTrue(ReglaAvisosClub.TocaListaZona(new DateTime(2027, 12, 16)), "jueves de diciembre");
        }

        private static MiembroClubDTO MiembroDTO(string cliente, decimal compras, string vendedor = "JGP", int? diasImpagado = null) =>
            ServicioClub_Miembro(Miembro(cliente, NivelClub.Oro), new FotoClientaClub { Cliente = cliente, Vendedor = vendedor, Compras12Meses = compras,
                ImpagadoMasAntiguo = diasImpagado.HasValue ? HOY.Date.AddDays(-diasImpagado.Value) : (DateTime?)null });

        private static MiembroClubDTO ServicioClub_Miembro(MiembroClub m, FotoClientaClub f)
        {
            var repo = new RepoFalso { Miembros = { m }, Foto = Foto(HOY.Date, f) };
            ServicioClub.Invalidar();
            return Servicio(repo).Miembros("1", null, null).Miembros.Single();
        }

        [TestMethod]
        public void Avisos_ListaDeZona_UnaPorVendedor_SinRepetir()
        {
            var lunes = new DateTime(2027, 3, 15);
            var miembros = new List<MiembroClubDTO> { MiembroDTO("1", 2300m), MiembroDTO("2", 1000m), MiembroDTO("3", 2600m), MiembroDTO("4", 2400m, "TEL") };

            List<AvisoClubDTO> avisos = ReglaAvisosClub.ListaZona(miembros, lunes, P, new List<string>());
            Assert.AreEqual(2, avisos.Count);
            AvisoClubDTO jgp = avisos.Single(a => a.Para == "JGP");
            StringAssert.StartsWith(jgp.Cuerpo, "2 ", "primero la que más le falta");
            StringAssert.Contains(jgp.Cuerpo, "al cierre del año se propondría bajarla");
            Assert.AreEqual(3, jgp.Cuerpo.Split(new[] { Environment.NewLine }, StringSplitOptions.None).Length, "dos que no llegan y el pie; la que llega no sale");

            Assert.AreEqual(1, ReglaAvisosClub.ListaZona(miembros, lunes, P, new[] { ReglaAvisosClub.ClaveZona("JGP", lunes) }).Count);
            Assert.AreEqual(0, ReglaAvisosClub.ListaZona(miembros, lunes.AddDays(1), P, new List<string>()).Count);
        }

        [TestMethod]
        public void Avisos_ImpagadoAntesDeSuspender_UnaVezPorImpagado()
        {
            var miembros = new List<MiembroClubDTO> { MiembroDTO("1", 3000m, diasImpagado: 22), MiembroDTO("2", 3000m, diasImpagado: 10), MiembroDTO("3", 3000m, diasImpagado: 40) };

            List<AvisoClubDTO> avisos = ReglaAvisosClub.Impagados(miembros, HOY.Date, P, new List<string>());

            Assert.AreEqual(1, avisos.Count);
            StringAssert.Contains(avisos[0].Cuerpo, "dentro de 8");
            Assert.AreEqual(0, ReglaAvisosClub.Impagados(miembros, HOY.Date, P, avisos[0].Claves).Count);
        }

        [TestMethod]
        public void Avisos_Enviar_ApuntaLasClaves_YApagadoNoHaceNada()
        {
            var repo = new RepoFalso
            {
                Propuestas =
                {
                    new PropuestaClub { Id = 8, Empresa = "1", Cliente = "5", Tipo = TiposPropuestaClub.ALTA, NivelPropuesto = NivelClub.Oro,
                        Aprobador = AprobadoresClub.CALLE, Estado = EstadosPropuestaClub.PENDIENTE, Compras12Meses = 2600m, Minimo = 2500m },
                    new PropuestaClub { Id = 9, Empresa = "1", Cliente = "6", Tipo = TiposPropuestaClub.ALTA, NivelPropuesto = NivelClub.Oro,
                        Aprobador = AprobadoresClub.TELEFONO, Estado = EstadosPropuestaClub.PENDIENTE }
                }
            };
            IServicioNotificacionesPush push = A.Fake<IServicioNotificacionesPush>();
            var errores = new List<Exception>();
            var servicio = new ServicioAvisosClub(Servicio(repo), () => repo, (e, v) => new List<string>(), push, () => HOY);

            ResultadoAvisosClubDTO r = servicio.Enviar("1", errores.Add);

            Assert.IsTrue(r.Enviado);
            A.CallTo(() => push.GuardarEnBuzonDeUsuario("NUEVAVISION\\Alberto", Constantes.Aplicaciones.NESTO, A<NotificacionPushDTO>._)).MustHaveHappenedOnceExactly();
            CollectionAssert.AreEqual(new[] { "Propuesta 8" }, repo.Apuntes.Select(a => a.Clave).ToList());
            Assert.AreEqual(1, errores.Count, "el grupo de teléfono no tiene a quién avisar: no se apunta");

            ServicioClub.Invalidar();
            repo.Parametros["Club.Activo"] = "0";
            repo.Apuntes.Clear();
            ResultadoAvisosClubDTO apagado = new ServicioAvisosClub(Servicio(repo), () => repo, null, push, () => HOY).Enviar("1", null);
            Assert.AreEqual(0, apagado.Avisos.Count);
            Assert.AreEqual(0, repo.Apuntes.Count);
        }

        // ------------------------------------------------------------------ la tienda: nivel en el login y carga inicial

        private sealed class ServicioClubFijo : IServicioClub
        {
            public Func<NivelVigenteClub> Respuesta = () => NivelVigenteClub.Sin("No es miembro");
            public int Llamadas;
            public string UltimoCliente;

            public NivelVigenteClub NivelVigente(string empresa, string cliente)
            {
                Llamadas++;
                UltimoCliente = cliente;
                return Respuesta();
            }
        }

        private static ClientesController ControladorLogin(NestoAPI.Infraestructure.IGestorClientes gestor, IServicioClub club) =>
            new ClientesController(gestor, A.Fake<IServicioVendedores>(), A.Fake<NestoAPI.Infraestructure.IGestorSincronizacion>())
            {
                Request = new HttpRequestMessage(),
                Configuration = new HttpConfiguration(),
                ServicioClubLogin = club
            };

        [TestMethod]
        public void NivelClubTienda_Texto_YAplicar()
        {
            Assert.AreEqual("", ReglaNivelClubTienda.Texto(NivelClub.Ninguno));
            Assert.AreEqual("Oro", ReglaNivelClubTienda.Texto(NivelClub.Oro));
            Assert.AreEqual("Platino", ReglaNivelClubTienda.Texto(NivelClub.Platino));

            var dto = new ClienteLoginDTO();
            ReglaNivelClubTienda.Aplicar(dto, new NivelVigenteClub { Nivel = NivelClub.Platino, Suspendido = true, Sabido = true });
            Assert.AreEqual("Platino", dto.nivelClub);
            Assert.IsTrue(dto.clubSuspendido);

            ReglaNivelClubTienda.Aplicar(dto, null);
            Assert.IsNull(dto.nivelClub, "null = no se sabe: la tienda no toca nada");
            Assert.IsFalse(dto.clubSuspendido);

            ReglaNivelClubTienda.Aplicar(dto, new NivelVigenteClub { Nivel = NivelClub.Ninguno, Suspendido = true, Sabido = true });
            Assert.AreEqual("", dto.nivelClub, "\"\" solo cuando se sabe que no tiene nivel");
            Assert.IsFalse(dto.clubSuspendido, "sin nivel nunca sale suspendido");

            ReglaNivelClubTienda.Aplicar(dto, NivelVigenteClub.Sin("apagado"));
            Assert.IsNull(dto.nivelClub, "Ninguno sin saberlo = null");
            Assert.IsFalse(dto.clubSuspendido);
        }

        [TestMethod]
        public void NivelVigente_Sabido_SoloEnVigorConTablasYSinFallos()
        {
            var repo = new RepoFalso { Miembros = { Miembro("37283", NivelClub.Oro) } };
            ServicioClub.Invalidar();
            Assert.IsTrue(Servicio(repo).NivelVigente("1", "37283").Sabido, "miembro");
            NivelVigenteClub noMiembro = Servicio(repo).NivelVigente("1", "15191");
            Assert.AreEqual(NivelClub.Ninguno, noMiembro.Nivel);
            Assert.IsTrue(noMiembro.Sabido, "no es miembro de verdad");

            ServicioClub.Invalidar();
            repo.Tablas = false;
            NivelVigenteClub sinTablas = Servicio(repo).NivelVigente("1", "15191");
            Assert.AreEqual(NivelClub.Ninguno, sinTablas.Nivel, "los demás consumidores, igual que siempre");
            Assert.IsFalse(sinTablas.Sabido, "sin tablas");

            ServicioClub.Invalidar();
            repo.Tablas = true;
            repo.Parametros["Club.Activo"] = "0";
            Assert.IsFalse(Servicio(repo).NivelVigente("1", "37283").Sabido, "apagado");

            ServicioClub.Invalidar();
            repo.Parametros["Club.Activo"] = "1";
            Assert.IsFalse(Servicio(repo, new DateTime(2026, 12, 31)).NivelVigente("1", "37283").Sabido, "antes de la entrada en vigor");

            ServicioClub.Invalidar();
            repo.LanzarAlLeerMiembros = true;
            Assert.IsFalse(Servicio(repo).NivelVigente("1", "37283").Sabido, "la BD falla");
            ServicioClub.Invalidar();
        }

        [TestMethod]
        public void ClienteLoginDTO_CopiaTodoElDtoDeSiempre_YNaceSinNivel()
        {
            var origen = new ClienteDTO
            {
                cliente = "15191",
                contacto = "0",
                nombre = "Peluquería Ana",
                cifNif = "B12345678",
                estado = 5,
                direccionCompleta = "Calle Mayor, 1",
                PersonasContacto = new List<PersonaContactoDTO> { new PersonaContactoDTO { CorreoElectronico = "ana@peluqueria.es", FacturacionElectronica = true } }
            };

            ClienteLoginDTO copia = ClienteLoginDTO.Desde(origen);

            foreach (System.Reflection.PropertyInfo p in typeof(ClienteDTO).GetProperties().Where(x => x.CanRead && x.CanWrite))
            {
                Assert.AreEqual(p.GetValue(origen), p.GetValue(copia), p.Name);
            }
            Assert.IsNull(copia.nivelClub, "nace sin saberse");
            Assert.IsFalse(copia.clubSuspendido);
            Assert.IsNull(ClienteLoginDTO.Desde(null));
        }

        [TestMethod]
        public void ClienteLoginDTO_SeSerializaConLosDosCamposSiempre_EnCamelCase_NullExplicito()
        {
            var ignorarNulos = new Newtonsoft.Json.JsonSerializerSettings { NullValueHandling = Newtonsoft.Json.NullValueHandling.Ignore };
            string json = Newtonsoft.Json.JsonConvert.SerializeObject(new ClienteLoginDTO(), ignorarNulos);
            StringAssert.Contains(json, "\"nivelClub\":null", "aunque el serializador omita los nulos");
            StringAssert.Contains(json, "\"clubSuspendido\":false");

            string sinNivel = Newtonsoft.Json.JsonConvert.SerializeObject(new ClienteLoginDTO { nivelClub = "" }, ignorarNulos);
            StringAssert.Contains(sinNivel, "\"nivelClub\":\"\"");

            // El formateador JSON de Web API (WebApiConfig no toca NullValueHandling)
            string api = Newtonsoft.Json.JsonConvert.SerializeObject(new ClienteLoginDTO(), new HttpConfiguration().Formatters.JsonFormatter.SerializerSettings);
            StringAssert.Contains(api, "\"nivelClub\":null");
        }

        [TestMethod]
        public async Task GetClientePorEmailNif_Miembro_TraeNivelYSuspension()
        {
            NestoAPI.Infraestructure.IGestorClientes gestor = A.Fake<NestoAPI.Infraestructure.IGestorClientes>();
            A.CallTo(() => gestor.BuscarClientePorEmailNif("ana@peluqueria.es", "B12345678"))
                .Returns(new ClienteDTO { cliente = "15191", nombre = "Peluquería Ana", estado = 5, cifNif = "B12345678" });
            var club = new ServicioClubFijo { Respuesta = () => new NivelVigenteClub { Nivel = NivelClub.Oro, Suspendido = true, Sabido = true } };

            var r = await ControladorLogin(gestor, club).GetClientePorEmailNif("ana@peluqueria.es", "B12345678") as OkNegotiatedContentResult<ClienteLoginDTO>;

            Assert.AreEqual("15191", r.Content.cliente);
            Assert.AreEqual("Peluquería Ana", r.Content.nombre);
            Assert.AreEqual("Oro", r.Content.nivelClub);
            Assert.IsTrue(r.Content.clubSuspendido);
            Assert.AreEqual("15191", club.UltimoCliente);
        }

        [TestMethod]
        public async Task GetClientePorEmailNif_NoEncontrado_SinNivelYSinPreguntarAlClub()
        {
            NestoAPI.Infraestructure.IGestorClientes gestor = A.Fake<NestoAPI.Infraestructure.IGestorClientes>();
            A.CallTo(() => gestor.BuscarClientePorEmailNif(A<string>._, A<string>._)).Returns(new ClienteDTO());
            var club = new ServicioClubFijo();

            var r = await ControladorLogin(gestor, club).GetClientePorEmailNif("x@y.es", "1") as OkNegotiatedContentResult<ClienteLoginDTO>;

            Assert.IsNull(r.Content.nivelClub, "sin cliente no se sabe");
            Assert.IsFalse(r.Content.clubSuspendido);
            Assert.AreEqual(0, club.Llamadas);
        }

        [TestMethod]
        public async Task GetClientePorEmailNif_EnVigorYSinNivelDeVerdad_CadenaVacia()
        {
            var repo = new RepoFalso { Miembros = { Miembro("37283", NivelClub.Platino) } };
            ServicioClub.Invalidar();
            NestoAPI.Infraestructure.IGestorClientes gestor = A.Fake<NestoAPI.Infraestructure.IGestorClientes>();
            A.CallTo(() => gestor.BuscarClientePorEmailNif(A<string>._, A<string>._)).Returns(new ClienteDTO { cliente = "15191" });

            var r = await ControladorLogin(gestor, Servicio(repo)).GetClientePorEmailNif("a@b.es", "B1") as OkNegotiatedContentResult<ClienteLoginDTO>;
            ServicioClub.Invalidar();

            Assert.AreEqual("", r.Content.nivelClub);
            Assert.IsFalse(r.Content.clubSuspendido);
        }

        [TestMethod]
        public async Task GetClientePorEmailNif_SinTablasOAntesDeLaFecha_Null()
        {
            NestoAPI.Infraestructure.IGestorClientes gestor = A.Fake<NestoAPI.Infraestructure.IGestorClientes>();
            A.CallTo(() => gestor.BuscarClientePorEmailNif(A<string>._, A<string>._)).Returns(new ClienteDTO { cliente = "15191" });

            var sinTablas = new RepoFalso { Tablas = false };
            ServicioClub.Invalidar();
            var r = await ControladorLogin(gestor, Servicio(sinTablas)).GetClientePorEmailNif("a@b.es", "B1") as OkNegotiatedContentResult<ClienteLoginDTO>;
            Assert.IsNull(r.Content.nivelClub, "sin tablas");

            var antes = new RepoFalso { Miembros = { Miembro("15191", NivelClub.Oro) } };
            ServicioClub.Invalidar();
            r = await ControladorLogin(gestor, Servicio(antes, new DateTime(2026, 12, 31))).GetClientePorEmailNif("a@b.es", "B1") as OkNegotiatedContentResult<ClienteLoginDTO>;
            ServicioClub.Invalidar();
            Assert.IsNull(r.Content.nivelClub, "antes de Club.FechaVigor");
            Assert.IsFalse(r.Content.clubSuspendido);
        }

        [TestMethod]
        public async Task GetClientePorEmailNif_ElClubFallaOTarda_ElLoginSigueSinNivel()
        {
            NestoAPI.Infraestructure.IGestorClientes gestor = A.Fake<NestoAPI.Infraestructure.IGestorClientes>();
            A.CallTo(() => gestor.BuscarClientePorEmailNif(A<string>._, A<string>._)).Returns(new ClienteDTO { cliente = "15191" });

            var falla = new ServicioClubFijo { Respuesta = () => throw new InvalidOperationException("sin BD") };
            var r = await ControladorLogin(gestor, falla).GetClientePorEmailNif("a@b.es", "B1") as OkNegotiatedContentResult<ClienteLoginDTO>;
            Assert.AreEqual("15191", r.Content.cliente);
            Assert.IsNull(r.Content.nivelClub, "si falla, no se sabe");
            Assert.IsFalse(r.Content.clubSuspendido);

            var lento = new ServicioClubFijo { Respuesta = () => { System.Threading.Thread.Sleep(3000); return new NivelVigenteClub { Nivel = NivelClub.Platino }; } };
            var reloj = System.Diagnostics.Stopwatch.StartNew();
            NivelVigenteClub nivel = await NivelClubLogin.Leer(lento, "1", "15191", TimeSpan.FromMilliseconds(100));
            reloj.Stop();
            Assert.IsNull(nivel, "sin contestar a tiempo, sin nivel");
            Assert.IsTrue(reloj.ElapsedMilliseconds < 2000, "no espera al club");
            var dto = new ClienteLoginDTO { nivelClub = "" };
            ReglaNivelClubTienda.Aplicar(dto, nivel);
            Assert.IsNull(dto.nivelClub, "tarde = no se sabe");
        }

        [TestMethod]
        public async Task GetClientePorEmailNif_ClubApagadoDeVerdad_SinNivel()
        {
            var repo = new RepoFalso { Miembros = { Miembro("15191", NivelClub.Platino) } };
            repo.Parametros["Club.Activo"] = "0";
            ServicioClub.Invalidar();
            NestoAPI.Infraestructure.IGestorClientes gestor = A.Fake<NestoAPI.Infraestructure.IGestorClientes>();
            A.CallTo(() => gestor.BuscarClientePorEmailNif(A<string>._, A<string>._)).Returns(new ClienteDTO { cliente = "15191" });

            var r = await ControladorLogin(gestor, Servicio(repo)).GetClientePorEmailNif("a@b.es", "B1") as OkNegotiatedContentResult<ClienteLoginDTO>;
            ServicioClub.Invalidar();

            Assert.IsNull(r.Content.nivelClub, "apagado = no se sabe");
            Assert.IsFalse(r.Content.clubSuspendido);
        }

        [TestMethod]
        public void CargaInicialTienda_UnaFilaPorFichaYNif_ConEquivalentesYSinNifAparte()
        {
            var listado = new ListadoMiembrosClubDTO
            {
                Empresa = "1",
                Vigente = true,
                Miembros =
                {
                    new MiembroClubDTO { Cliente = "37283", Fichas = new List<string> { "37283", "42178" }, Nivel = "Platino", Suspendido = true },
                    new MiembroClubDTO { Cliente = "500", Fichas = new List<string> { "500" }, Nivel = "Oro" },
                    new MiembroClubDTO { Cliente = "600", Nivel = "Ninguno" }
                }
            };
            var nifs = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase)
            {
                ["37283"] = new List<string> { "12.345.678-z", "12345678Z" },
                ["42178"] = new List<string> { "B/87654321" }
            };

            CargaInicialTiendaClubDTO carga = ReglaCargaInicialTiendaClub.Construir(listado, nifs, new DateTime(2027, 1, 1));

            Assert.AreEqual(2, carga.Miembros);
            Assert.AreEqual(3, carga.Fichas);
            Assert.AreEqual(2, carga.Filas.Count, "los dos NIF de la 37283 son el mismo normalizado");
            MiembroTiendaClubDTO equivalente = carga.Filas.Single(f => f.Cliente == "42178");
            Assert.AreEqual("37283", equivalente.Titular);
            Assert.AreEqual("B87654321", equivalente.Nif);
            Assert.AreEqual("Platino", equivalente.NivelClub);
            Assert.IsTrue(equivalente.Suspendido);
            Assert.AreEqual("12345678Z", carga.Filas.Single(f => f.Cliente == "37283").Nif);
            CollectionAssert.AreEqual(new[] { "500" }, carga.FichasSinNif);
            Assert.IsTrue(carga.Vigente);
            Assert.AreEqual(new DateTime(2027, 1, 1), carga.VigenteDesde);
        }

        [TestMethod]
        public void CargaInicialTienda_SqlUnParametroPorFicha()
        {
            string sql = LectorNifsClubSql.Sql(3);
            StringAssert.EndsWith(sql, "IN (@c0, @c1, @c2)");
            StringAssert.Contains(sql, "Estado >= 0");
            Assert.AreEqual(500, LectorNifsClubSql.TROZO);
        }

        [TestMethod]
        public void GetMiembrosTienda_SoloDireccionEInformatica_YClienteDeLaTienda403()
        {
            var (vendedor, _, _) = Controlador(Usuario("Javier"));
            Assert.AreEqual(HttpStatusCode.Forbidden, ((NegotiatedContentResult<string>)vendedor.GetMiembrosTienda()).StatusCode);

            var (tienda, _, _) = Controlador(ClienteTienda("42178"));
            Assert.AreEqual(HttpStatusCode.Forbidden, ((NegotiatedContentResult<string>)tienda.GetMiembrosTienda()).StatusCode);
        }

        [TestMethod]
        public void GetMiembrosTienda_Direccion_LeeLosNifDeTitularesYEquivalentesDeUnaVez()
        {
            ServicioClub.Invalidar();
            var repo = new RepoFalso
            {
                Miembros = { Miembro("37283", NivelClub.Oro) },
                Foto = Foto(HOY.Date, new FotoClientaClub { Cliente = "37283", Fichas = new List<string> { "37283", "42178" } })
            };
            ILectorNifsClub lector = A.Fake<ILectorNifsClub>();
            IReadOnlyCollection<string> pedidas = null;
            A.CallTo(() => lector.LeerNifs("1", A<IReadOnlyCollection<string>>._))
                .Invokes((string e, IReadOnlyCollection<string> f) => pedidas = f)
                .Returns(new Dictionary<string, List<string>> { ["37283"] = new List<string> { "B12345678" }, ["42178"] = new List<string> { "B87654321" } });
            var controlador = new ClubController(Servicio(repo), A.Fake<IServicioVendedoresVisibles>(), A.Fake<IServicioVendedores>(), lectorNifs: () => lector)
            {
                Request = new HttpRequestMessage(),
                Configuration = new HttpConfiguration(),
                User = Usuario("Carlos", Constantes.GruposSeguridad.DIRECCION)
            };

            var r = controlador.GetMiembrosTienda() as OkNegotiatedContentResult<CargaInicialTiendaClubDTO>;
            ServicioClub.Invalidar();

            CollectionAssert.AreEquivalent(new[] { "37283", "42178" }, pedidas.ToList());
            A.CallTo(() => lector.LeerNifs(A<string>._, A<IReadOnlyCollection<string>>._)).MustHaveHappenedOnceExactly();
            Assert.AreEqual(2, r.Content.Filas.Count);
            Assert.IsTrue(r.Content.Filas.All(f => f.NivelClub == "Oro" && f.Titular == "37283"));
        }

        [TestMethod]
        public void GetMiembrosTienda_FallaLaLecturaDeNifs_503()
        {
            ServicioClub.Invalidar();
            var repo = new RepoFalso { Miembros = { Miembro("37283", NivelClub.Oro) } };
            var controlador = new ClubController(Servicio(repo), A.Fake<IServicioVendedoresVisibles>(), A.Fake<IServicioVendedores>(),
                lectorNifs: () => throw new InvalidOperationException("sin BD"))
            {
                Request = new HttpRequestMessage(),
                Configuration = new HttpConfiguration(),
                User = Usuario("Carlos", Constantes.GruposSeguridad.INFORMATICA)
            };

            var r = controlador.GetMiembrosTienda() as NegotiatedContentResult<string>;
            ServicioClub.Invalidar();

            Assert.AreEqual(HttpStatusCode.ServiceUnavailable, r.StatusCode);
        }
    }
}
