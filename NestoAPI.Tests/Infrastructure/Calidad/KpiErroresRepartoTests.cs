using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Controllers;
using NestoAPI.Infraestructure.Agencias.RepartoPropio;
using NestoAPI.Infraestructure.Calidad;
using NestoAPI.Infraestructure.Calidad.Tablero;
using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Claims;
using System.Security.Principal;
using System.Threading.Tasks;
using System.Web.Http.Results;

namespace NestoAPI.Tests.Infrastructure.Calidad
{
    /// <summary>NestoAPI#914 (decisiones de Carlos del 04/12/26): los errores del reparto y a quién se imputa cada uno.</summary>
    [TestClass]
    public class KpiErroresRepartoTests
    {
        private static readonly DateTime LUNES = new DateTime(2026, 12, 7);
        private static readonly DateTime COBRO = new DateTime(2026, 12, 8, 11, 30, 0);
        private const string CAJA = "57000020";

        private static CargaDeOtroKpi Carga(string llevaba, string carga, int diasAntes = 1, string cliente = "1000", string codigo = "RP251300-1") => new CargaDeOtroKpi
        {
            Fecha = LUNES.AddDays(1).AddHours(8), Codigo = codigo, Pedido = 932041, Cliente = cliente, LoLlevaba = llevaba, CargadoPor = carga,
            LoLlevabaDesde = LUNES.AddDays(1 - diasAntes).AddHours(7)
        };

        private static SenalRepartoKpi Repetido(string motivo = ReglaCobroRepetidoReparto.CODIGO_REPETIDO) => new SenalRepartoKpi
        {
            Fecha = COBRO, Tipo = TiposEventoCalidad.COBRO_REPETIDO_CONFIRMADO, Usuario = "Miguel", Cliente = "1000", Documento = "Asiento 555",
            Importe = 100m, Detalle = "{\"Motivo\":\"" + motivo + "\"}"
        };

        private static CobroRepartoKpi Cobro() => new CobroRepartoKpi { Fecha = COBRO, Asiento = 555, Cliente = "1000", Caja = CAJA, Importe = 100m };

        private static ApunteCajaRepartoKpi Apunte(int asiento, decimal debe, decimal haber, int dias = 0, double horas = 0, string documento = "", string cuenta = CAJA) =>
            new ApunteCajaRepartoKpi { Cuenta = cuenta, Asiento = asiento, Debe = debe, Haber = haber, Fecha = COBRO.Date.AddDays(dias), Grabado = COBRO.AddDays(dias).AddHours(horas), Documento = documento };

        private static LecturaErroresReparto Lectura(params string[] repartidores) => new LecturaErroresReparto { Disponible = true, Repartidores = repartidores.ToList() };

        private static ErrorRepartoDTO HechoCobro(SenalRepartoKpi senal, params ApunteCajaRepartoKpi[] apuntes) =>
            ReglaErroresReparto.DeSenal(senal, new[] { Cobro() }, apuntes);

        // ---------------------------------------------------------------- Bultos

        [TestMethod]
        public void BultoQueLlevabaOtro_SeImputaAlQueNoLoDescargo_NuncaAlQueCarga()
        {
            LecturaErroresReparto l = Lectura("Andre", "Miguel");
            l.CargasDeOtro.Add(Carga(@"NUEVAVISION\Miguel", "Andre"));

            List<ValorKpi> v = new KpiErroresReparto().Calcular(new PeriodoKpi(LUNES), new FuentesKpiFalsas { Errores = l });

            Assert.AreEqual(1m, v.Single(x => x.Dueno == "MIGUEL").Valor);
            Assert.AreEqual(0m, v.Single(x => x.Dueno == "ANDRE").Valor, "Al que está cargando no se le puede imputar error alguno");
            Assert.AreEqual(1m, v.Single(x => x.TipoDueno == TipoDuenoKpi.Empresa).Valor);
            StringAssert.Contains(v.Single(x => x.Dueno == "MIGUEL").Detalle, "1 bulto sin descargar que cargó otro");
            Assert.AreEqual("Sin errores.", v.Single(x => x.Dueno == "ANDRE").Detalle);
        }

        [TestMethod]
        public void BultoQueCambiaDeFurgonetaElMismoDia_EsUnCambioDeReparto_NoUnError()
        {
            ErrorRepartoDTO h = ReglaErroresReparto.DeCarga(Carga("Miguel", "Andre", 0));

            Assert.IsFalse(h.EsError);
            Assert.IsNull(h.Imputado);
            Assert.AreEqual("MIGUEL", h.Repartidor);
            Assert.AreEqual(TiposErrorReparto.CAMBIO_DE_REPARTO, h.Tipo);
            Assert.IsTrue(h.MismoDia);
            LecturaErroresReparto l = Lectura();
            l.CargasDeOtro.Add(Carga("Miguel", "Andre", 0));
            Assert.AreEqual(0m, ReglaErroresReparto.Valores(l).First().Valor);
        }

        [TestMethod]
        public void BultoCargadoPorOtroAlDiaSiguiente_AunqueSeaPocasHorasDespues_EsError()
        {
            CargaDeOtroKpi c = Carga("Miguel", "Andre");
            c.LoLlevabaDesde = c.Fecha.Date.AddMinutes(-5);
            c.Fecha = c.Fecha.Date.AddMinutes(5);

            ErrorRepartoDTO h = ReglaErroresReparto.DeCarga(c);

            Assert.IsTrue(h.EsError);
            Assert.IsFalse(h.MismoDia);
            Assert.AreEqual(TiposErrorReparto.BULTO_SIN_DESCARGAR, h.Tipo);
        }

        [TestMethod]
        public void BultoDeLaMismaPersonaConOtroNombre_NoEsError()
        {
            Assert.IsNull(ReglaErroresReparto.DeCarga(Carga(@"NUEVAVISION\andre", "Andre ")));
            Assert.IsNull(ReglaErroresReparto.DeCarga(Carga(" ", "Andre")));
        }

        [TestMethod]
        public void BultoQuePasaPorTres_CadaUnoRespondeDelSuyo()
        {
            LecturaErroresReparto l = Lectura("Miguel", "Andre", "Luis");
            l.CargasDeOtro.Add(Carga("Miguel", "Andre"));
            l.CargasDeOtro.Add(Carga("Andre", "Luis"));

            ErroresRepartoDTO s = ReglaErroresReparto.Seccion(l, LUNES, LUNES.AddDays(6));

            Assert.AreEqual(2, s.Errores);
            CollectionAssert.AreEqual(new[] { "ANDRE", "MIGUEL", "LUIS" }, s.Repartidores.Select(r => r.Repartidor).ToList(), "El que más errores, primero");
            CollectionAssert.AreEqual(new[] { 1, 1, 0 }, s.Repartidores.Select(r => r.Errores).ToList());
        }

        [TestMethod]
        public void ElEden_NoCuenta()
        {
            LecturaErroresReparto l = Lectura("Miguel");
            l.CargasDeOtro.Add(Carga("Miguel", "Andre", 1, Constantes.ClientesEspeciales.EL_EDEN + "  "));

            Assert.AreEqual(0, ReglaErroresReparto.Hechos(l).Count);
        }

        // ---------------------------------------------------------------- Cobros

        [TestMethod]
        public void CobroRepetido_SinTocarDespues_Informativo()
        {
            ErrorRepartoDTO h = HechoCobro(Repetido(), Apunte(555, 100m, 0m));

            Assert.IsFalse(h.EsError);
            Assert.IsNull(h.Imputado);
            Assert.AreEqual("MIGUEL", h.Repartidor);
            Assert.AreEqual(TiposErrorReparto.COBRO_REPETIDO, h.Tipo);
        }

        [TestMethod]
        public void CobroRepetido_AsientoDeshecho_ErrorDeQuienCobro()
        {
            ErrorRepartoDTO h = HechoCobro(Repetido(), Apunte(556, 40m, 0m));

            Assert.IsTrue(h.EsError);
            Assert.AreEqual("MIGUEL", h.Imputado);
            Assert.AreEqual(TiposErrorReparto.COBRO_REPETIDO_REGULARIZADO, h.Tipo);
            StringAssert.Contains(h.Texto, "deshizo el asiento");
        }

        [TestMethod]
        public void CobroRepetido_RegularizadoEnSuCaja_Error_TambienConDebeNegativo()
        {
            Assert.IsTrue(HechoCobro(Repetido(), Apunte(555, 100m, 0m), Apunte(600, 0m, 100m, 2)).EsError);
            Assert.IsTrue(HechoCobro(Repetido(), Apunte(555, 100m, 0m), Apunte(600, -100m, 0m, 0, 1)).EsError);
        }

        [TestMethod]
        public void CobroRepetido_LoQueNoEsUnaRegularizacion()
        {
            ApunteCajaRepartoKpi suyo = Apunte(555, 100m, 0m);

            Assert.IsFalse(HechoCobro(Repetido(), suyo, Apunte(600, 0m, 100m, 0, 8, ConstructorApuntesCierreCaja.DOCUMENTO)).EsError, "El cierre de caja");
            Assert.IsFalse(HechoCobro(Repetido(), suyo, Apunte(600, 0m, 99.99m, 1)).EsError, "Otro importe");
            Assert.IsFalse(HechoCobro(Repetido(), suyo, Apunte(600, 0m, 100m, 0, -1)).EsError, "Anterior al cobro");
            Assert.IsFalse(HechoCobro(Repetido(), suyo, Apunte(600, 0m, 100m, 1, 0, "", "57000099")).EsError, "Otra caja");
            Assert.IsFalse(HechoCobro(Repetido(), suyo, Apunte(600, 0m, 100m, ReglaErroresReparto.DIAS_REGULARIZACION + 1)).EsError, "Fuera de plazo");
            Assert.IsTrue(HechoCobro(Repetido(), suyo, Apunte(600, 0m, 100m, ReglaErroresReparto.DIAS_REGULARIZACION)).EsError, "El último día sí");
        }

        [TestMethod]
        public void CobroRepetido_SinPoderComprobar_NoSeImputa()
        {
            ErrorRepartoDTO sinCobro = ReglaErroresReparto.DeSenal(Repetido(), new List<CobroRepartoKpi>(), new List<ApunteCajaRepartoKpi>());
            Assert.IsFalse(sinCobro.EsError);
            StringAssert.Contains(sinCobro.Texto, "No se ha podido comprobar");

            CobroRepartoKpi sinCaja = Cobro();
            sinCaja.Caja = " ";
            Assert.AreEqual(DestinoCobroRepetido.SinComprobar, ReglaErroresReparto.Destino(sinCaja, null));

            CobroRepartoKpi deOtroCliente = Cobro();
            deOtroCliente.Cliente = "2000";
            Assert.IsNull(ReglaErroresReparto.CobroDe(Repetido(), new[] { deOtroCliente }));
        }

        [TestMethod]
        public void TodoACuenta_AunqueSeDeshaga_Informativo()
        {
            ErrorRepartoDTO h = HechoCobro(Repetido(ReglaCobroRepetidoReparto.CODIGO_TODO_A_CUENTA));

            Assert.IsFalse(h.EsError);
            Assert.AreEqual(TiposErrorReparto.COBRO_TODO_A_CUENTA, h.Tipo);
        }

        // ---------------------------------------------------------------- Informativos

        [TestMethod]
        public void JornadaConBultos_RecogidaSinMarcar_YEntregaDesdeOficina_ErrorDelRepartidor()
        {
            LecturaErroresReparto l = Lectura("Miguel", "Andre");
            l.Jornadas.Add(new JornadaConBultosKpi { Fecha = COBRO, Repartidor = @"NUEVAVISION\Miguel", Bultos = 2 });
            l.Senales.Add(Recogida("{\"Recogido\":\"2026-12-08T10:00:00\"}"));
            l.Senales.Add(DesdeOficina("{\"Repartidor\":\"Miguel\"}"));

            ErroresRepartoDTO s = ReglaErroresReparto.Seccion(l, LUNES, LUNES.AddDays(6));

            Assert.AreEqual(3, s.Repartidores.Single(r => r.Repartidor == "MIGUEL").Errores);
            Assert.AreEqual(0, s.Repartidores.Single(r => r.Repartidor == "ANDRE").Errores);
            Assert.IsTrue(s.Repartidores[0].Hechos.All(h => h.EsError && h.Imputado == "MIGUEL"));
            Assert.AreEqual("1 jornada terminada con bultos en la furgoneta, 1 recogida sin marcar y 1 entrega que cerró la oficina.",
                ReglaErroresReparto.Valores(l).Single(v => v.Dueno == "MIGUEL").Detalle);
        }

        [TestMethod]
        public void SinSaberQuienEra_Informativo_SinImputarANadie()
        {
            LecturaErroresReparto l = Lectura("Miguel");
            // Sin lectura «Recogido», el Imputado de la señal es quien descargó
            l.Senales.Add(Recogida("{\"Recogido\":null,\"RecogidoPor\":\"Miguel\"}"));
            l.Senales.Add(DesdeOficina("{\"Repartidor\":null}"));
            l.Senales.Add(DesdeOficina("no es json"));

            ErroresRepartoDTO s = ReglaErroresReparto.Seccion(l, LUNES, LUNES.AddDays(6));

            Assert.AreEqual(0, s.Errores);
            Assert.AreEqual(3, s.SinRepartidor.Count);
            Assert.IsTrue(s.SinRepartidor.All(h => !h.EsError && h.Imputado == null));
        }

        [TestMethod]
        public void JornadaTerminadaDosVecesElMismoDia_CuentaComoQuedoLaUltima()
        {
            LecturaErroresReparto l = Lectura("Miguel");
            l.Jornadas.Add(new JornadaConBultosKpi { Fecha = COBRO, Repartidor = "Miguel", Bultos = 2 });
            l.Jornadas.Add(new JornadaConBultosKpi { Fecha = COBRO.AddMinutes(20), Repartidor = "Miguel", Bultos = 0 });
            Assert.AreEqual(0, ReglaErroresReparto.Hechos(l).Count, "Descargó y volvió a terminar");

            l.Jornadas.Add(new JornadaConBultosKpi { Fecha = COBRO.AddDays(1), Repartidor = "Miguel", Bultos = 1 });
            l.Jornadas.Add(new JornadaConBultosKpi { Fecha = COBRO.AddDays(1).AddMinutes(5), Repartidor = "Miguel", Bultos = 1 });
            Assert.AreEqual(1, ReglaErroresReparto.Hechos(l).Count, "Una por día");
        }

        private static SenalRepartoKpi Recogida(string detalle) =>
            new SenalRepartoKpi { Fecha = COBRO, Tipo = TiposEventoCalidad.RECOGIDA_SIN_MARCAR, Usuario = "Almacenero", Imputado = "Miguel", Detalle = detalle };

        private static SenalRepartoKpi DesdeOficina(string detalle) =>
            new SenalRepartoKpi { Fecha = COBRO, Tipo = TiposEventoCalidad.ENTREGA_REPARTO_DESDE_OFICINA, Usuario = "Oficina", Detalle = detalle };

        [TestMethod]
        public void LoInformativo_SaleEnSuRepartidor_SinImputarYSinSumar()
        {
            LecturaErroresReparto l = Lectura("Miguel");
            l.Senales.Add(new SenalRepartoKpi { Fecha = COBRO, Tipo = TiposEventoCalidad.COBRO_DE_MAS_CONFIRMADO, Usuario = "Miguel", Importe = 5m, Documento = "Envio 1" });
            foreach (string situacion in new[] { nameof(SituacionBultoEntrega.LoLlevaOtro), nameof(SituacionBultoEntrega.VolvioAlAlmacen), nameof(SituacionBultoEntrega.NoSeCargo), nameof(SituacionBultoEntrega.NoLeidoSeQueda) })
            {
                l.BultosDeMenos.Add(new BultoDeMenosKpi { Fecha = COBRO, Codigo = "RP1-1", Situacion = situacion, Repartidor = "Miguel" });
            }

            ErroresRepartoDTO s = ReglaErroresReparto.Seccion(l, LUNES, LUNES.AddDays(6));

            Assert.AreEqual(0, s.Errores);
            Assert.AreEqual(5, s.Repartidores.Single().Informativos);
            Assert.IsTrue(s.Repartidores.Single().Hechos.All(h => h.Imputado == null));
            Assert.AreEqual(4, s.Repartidores.Single().Hechos.Where(h => h.Tipo == TiposErrorReparto.BULTO_DE_MENOS).Select(h => h.Texto).Distinct().Count());
            ValorKpi v = ReglaErroresReparto.Valores(l).First();
            Assert.AreEqual(0m, v.Valor);
            StringAssert.Contains(v.Detalle, "5 avisos informativos que no cuentan");
        }

        // ---------------------------------------------------------------- KPI, lector y SQL

        [TestMethod]
        public void SinTablas_OSinReparto_NingunaFila()
        {
            Assert.AreEqual(0, ReglaErroresReparto.Valores(new LecturaErroresReparto()).Count);
            Assert.AreEqual(0, ReglaErroresReparto.Valores(Lectura()).Count);
            Assert.AreEqual(0, ReglaErroresReparto.Valores(null).Count);
        }

        [TestMethod]
        public void Catalogo_PorRepartidorYEmpresa_MenosEsMejor()
        {
            IKpiTablero kpi = CatalogoKpiTablero.Buscar(KpiErroresReparto.CLAVE);

            Assert.IsNotNull(kpi);
            CollectionAssert.AreEqual(new[] { TipoDuenoKpi.Repartidor, TipoDuenoKpi.Empresa }, kpi.TiposDueno.ToList());
            Assert.AreEqual(SentidoKpi.MenosEsMejor, kpi.Sentido);
            Assert.AreEqual(ReglaErroresReparto.DIAS_REGULARIZACION, kpi.DiasMaduracion);
        }

        [TestMethod]
        public void Lector_ElCobroDelJsonDeModificaciones()
        {
            string json = Newtonsoft.Json.JsonConvert.SerializeObject(new AuditoriaCobroDeuda { Asiento = 555, Importe = 100m, Caja = CAJA + " ", Cliente = "1000 ", Usuario = "Miguel" });

            CobroRepartoKpi c = LectorErroresRepartoSql.LeerCobro(COBRO, json);

            Assert.AreEqual(555, c.Asiento);
            Assert.AreEqual(CAJA, c.Caja);
            Assert.AreEqual("1000", c.Cliente);
            Assert.IsNull(LectorErroresRepartoSql.LeerCobro(COBRO, "{roto"));
            Assert.IsNull(LectorErroresRepartoSql.LeerCobro(COBRO, null));
        }

        [TestMethod]
        public void Sql_SoloLecturaConNolock_YElAnteriorDelMismoBulto()
        {
            string[] todas =
            {
                LectorErroresRepartoSql.SQL_REPARTIDORES, LectorErroresRepartoSql.SQL_CARGAS_DE_OTRO, LectorErroresRepartoSql.SQL_SENALES,
                LectorErroresRepartoSql.SQL_BULTOS_DE_MENOS, LectorErroresRepartoSql.SQL_JORNADAS, LectorErroresRepartoSql.SQL_COBROS, LectorErroresRepartoSql.SQL_APUNTES_CAJA
            };
            foreach (string sql in todas)
            {
                StringAssert.StartsWith(sql.Trim(), "SELECT");
                Assert.AreEqual(System.Text.RegularExpressions.Regex.Matches(sql, "dbo\\.").Count, System.Text.RegularExpressions.Regex.Matches(sql, "WITH \\(NOLOCK\\)").Count, sql);
            }
            StringAssert.Contains(LectorErroresRepartoSql.SQL_CARGAS_DE_OTRO, "a.Tipo IN ('Cargado', 'Recogido')");
            StringAssert.Contains(LectorErroresRepartoSql.SQL_CARGAS_DE_OTRO, "ORDER BY x.FechaHora DESC, x.Id DESC");
            StringAssert.Contains(LectorErroresRepartoSql.SQL_APUNTES_CAJA, "c.Empresa IN ('1', '3')");
        }

        // ---------------------------------------------------------------- Controlador

        private static CalidadTableroController Controlador(LecturaErroresReparto lectura, IPrincipal usuario) =>
            new CalidadTableroController(() => new RepositorioTableroEnMemoria(), () => new FuentesKpiFalsas { Errores = lectura }, A.Fake<IProgramadorTablero>(),
                () => new DateTime(2026, 12, 23, 10, 0, 0), u => Task.FromResult(new IdentidadTablero { Usuario = "X" }))
            {
                User = usuario,
                Request = new HttpRequestMessage()
            };

        private static IPrincipal Usuario(string nombre, params string[] roles) => new GenericPrincipal(new GenericIdentity(nombre, "Bearer"), roles);

        // Carlos 28/12/26: Andrey está en Almacén y en reparto; quien reparte ve solo los suyos
        [TestMethod]
        public void Endpoint_DeAlmacenQueAdemasReparte_SoloVeLosSuyos()
        {
            LecturaErroresReparto l = Lectura("Andre", "Miguel");
            l.CargasDeOtro.Add(Carga("Miguel", "Andre"));

            var andre = (OkNegotiatedContentResult<ErroresRepartoDTO>)Controlador(l, Usuario(@"NUEVAVISION\Andre", Constantes.GruposSeguridad.ALMACEN)).GetErroresReparto();
            var alfredo = (OkNegotiatedContentResult<ErroresRepartoDTO>)Controlador(l, Usuario(@"NUEVAVISION\Alfredo", Constantes.GruposSeguridad.ALMACEN)).GetErroresReparto();
            var direccion = (OkNegotiatedContentResult<ErroresRepartoDTO>)Controlador(l, Usuario(@"NUEVAVISION\Andre", Constantes.GruposSeguridad.DIRECCION)).GetErroresReparto();

            Assert.AreEqual("ANDRE", andre.Content.Repartidores.Single().Repartidor);
            Assert.AreEqual(0, andre.Content.SinRepartidor.Count);
            Assert.AreEqual(2, alfredo.Content.Repartidores.Count, "Quien es de Almacén y no reparte sigue viendo a todos");
            Assert.AreEqual(2, direccion.Content.Repartidores.Count, "Dirección lo ve todo aunque reparta");
        }

        [TestMethod]
        public void Endpoint_DireccionYAlmacenLosVenTodos_LosDemasSoloLosSuyos()
        {
            LecturaErroresReparto l = Lectura("Andre", "Miguel");
            l.CargasDeOtro.Add(Carga("Miguel", "Andre"));

            var todos = (OkNegotiatedContentResult<ErroresRepartoDTO>)Controlador(l, Usuario("Jefe", Constantes.GruposSeguridad.DIRECCION)).GetErroresReparto();
            var andre = (OkNegotiatedContentResult<ErroresRepartoDTO>)Controlador(l, Usuario(@"NUEVAVISION\Andre")).GetErroresReparto();
            var almacen = (OkNegotiatedContentResult<ErroresRepartoDTO>)Controlador(l, Usuario("Alfredo", Constantes.GruposSeguridad.ALMACEN)).GetErroresReparto();
            var otro = (OkNegotiatedContentResult<ErroresRepartoDTO>)Controlador(l, Usuario("Vendedor")).GetErroresReparto();

            Assert.AreEqual(2, todos.Content.Repartidores.Count);
            Assert.AreEqual(1, todos.Content.Errores);
            Assert.AreEqual(2, almacen.Content.Repartidores.Count, "Almacén también (Carlos 23/12/26)");
            Assert.AreEqual(new DateTime(2026, 11, 26), todos.Content.Desde, "28 días, hoy incluido");
            Assert.AreEqual("ANDRE", andre.Content.Repartidores.Single().Repartidor);
            Assert.AreEqual(0, andre.Content.Errores);
            Assert.AreEqual(0, otro.Content.Repartidores.Count);
        }

        [TestMethod]
        public void Endpoint_SinTablas503_Fechas400_ClienteTienda403()
        {
            IPrincipal jefe = Usuario("Jefe", Constantes.GruposSeguridad.DIRECCION);
            var sin = (NegotiatedContentResult<string>)Controlador(new LecturaErroresReparto(), jefe).GetErroresReparto();
            Assert.AreEqual(HttpStatusCode.ServiceUnavailable, sin.StatusCode);

            Assert.IsInstanceOfType(Controlador(Lectura(), jefe).GetErroresReparto(new DateTime(2026, 12, 2), new DateTime(2026, 12, 1)), typeof(BadRequestErrorMessageResult));
            Assert.IsInstanceOfType(Controlador(Lectura(), jefe).GetErroresReparto(new DateTime(2026, 1, 1), new DateTime(2026, 12, 1)), typeof(BadRequestErrorMessageResult));

            var tienda = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim(ClaimTypes.Name, "tienda"), new Claim("cliente", "1000") }, "Bearer"));
            Assert.AreEqual(HttpStatusCode.Forbidden, ((NegotiatedContentResult<string>)Controlador(Lectura(), tienda).GetErroresReparto()).StatusCode);
        }
    }
}
