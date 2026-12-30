using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Infraestructure;
using NestoAPI.Infraestructure.Diagnostico.Invariantes;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Mail;
using System.Text.RegularExpressions;

namespace NestoAPI.Tests.Infraestructure.Diagnostico
{
    /// <summary>Incidencia 1629, capa 3 (Carlos 10/12/26): el vigilante nocturno de invariantes.</summary>
    [TestClass]
    public class InvariantesTests
    {
        private static readonly DateTime AHORA = new DateTime(2026, 12, 11, 0, 50, 0);

        #region Catálogo

        [TestMethod]
        public void Catalogo_ClavesUnicasYCompletas_YNoTocaLaBdAlCrearse()
        {
            List<Invariante> catalogo = CatalogoInvariantes.Crear();

            Assert.IsTrue(catalogo.Count >= 13);
            Assert.AreEqual(catalogo.Count, catalogo.Select(i => i.Clave).Distinct(StringComparer.OrdinalIgnoreCase).Count(), "Claves repetidas");
            var areas = new[] { AreasInvariante.STOCK, AreasInvariante.PEDIDOS, AreasInvariante.FACTURAS, AreasInvariante.CONTABILIDAD, AreasInvariante.COBROS };
            foreach (Invariante i in catalogo)
            {
                Assert.IsTrue(Regex.IsMatch(i.Clave, "^[a-z0-9]+(-[a-z0-9]+)*$"), i.Clave);
                Assert.IsFalse(string.IsNullOrWhiteSpace(i.Nombre), i.Clave);
                Assert.IsFalse(string.IsNullOrWhiteSpace(i.QueHacer), i.Clave);
                CollectionAssert.Contains(areas, i.Area, i.Clave);
                Assert.IsTrue(i.Desde >= new DateTime(2026, 9, 1), $"{i.Clave}: sin fecha de arranque");
                Assert.IsTrue((i.Sql != null) ^ (i.Medir != null), $"{i.Clave}: o SQL o Medir, una de las dos");
            }
            CollectionAssert.IsSubsetOf(new[] { "preextr-pendiente", "nota-facturada-sin-extracto", "nota-sin-notasentrega", "linea-facturada-sin-factura",
                "linea-albaran-sin-albaran", "prepagos-huerfanos", "pedido-vacio-con-cobro" }, catalogo.Select(i => i.Clave).ToList());
        }

        // Novedad 1658 (Carlos 11/12/26): cabecera vacía con dinero a su nombre; desde el 01/09 para que salgan 926042, 927599, 927600 y 931624.
        [TestMethod]
        public void Catalogo_PedidoVacioConCobro_PrepagoSinFacturarOEnlaceAutorizadoDesdeSeptiembre()
        {
            Invariante i = CatalogoInvariantes.Crear().Single(x => x.Clave == "pedido-vacio-con-cobro");

            Assert.AreEqual(AreasInvariante.PEDIDOS, i.Area);
            Assert.AreEqual(new DateTime(2026, 9, 1), i.Desde);
            StringAssert.Contains(i.Sql, "NOT EXISTS (SELECT 1 FROM dbo.LinPedidoVta l WITH (NOLOCK) WHERE l.Empresa = c.Empresa AND l.[Número] = c.[Número])");
            StringAssert.Contains(i.Sql, "p.Empresa = c.Empresa AND p.Pedido = c.[Número] AND p.Factura IS NULL");
            StringAssert.Contains(i.Sql, "t.EmpresaPedido = c.Empresa AND t.Pedido = c.[Número] AND t.Estado = 'Autorizado'");
            StringAssert.Contains(i.Sql, "(pp.Filas IS NOT NULL OR tpv.Enlaces IS NOT NULL)");
            StringAssert.Contains(i.Sql, "c.Fecha >= @Desde");
        }

        // Carlos 14/12/26: los cuatro casos de la invariante eran falsas alarmas (cobro contabilizado y, en tres, liquidado). El enlace cobrado
        // sale solo si su apunte «Pago TPV» tiene pendiente o si no hay ni apunte ni prepago de su orden. Contra SQL: InvariantesLocalDbTests.
        [TestMethod]
        public void Catalogo_PedidoVacioConCobro_ElEnlaceConApunteLiquidadoNoSale()
        {
            Invariante i = CatalogoInvariantes.Crear().Single(x => x.Clave == "pedido-vacio-con-cobro");

            StringAssert.Contains(i.Sql, "FROM dbo.ExtractoCliente e WITH (NOLOCK)");
            StringAssert.Contains(i.Sql, "e.Empresa = t.Empresa AND e.[Número] = t.Cliente AND e.TipoApunte = '3'");
            StringAssert.Contains(i.Sql, "e.[Nº Documento] = RIGHT(RTRIM(t.NumeroOrden), 10)");
            StringAssert.Contains(i.Sql, "AND NOT (ex.Apuntes IS NOT NULL AND ex.PendienteAbs = 0)");
            StringAssert.Contains(i.Sql, "FROM dbo.Prepagos p2 WITH (NOLOCK)");
            StringAssert.Contains(i.Sql, "cobro contabilizado sin liquidar: ");
            StringAssert.Contains(i.Sql, "sin contabilizar");
        }

        // Incidencia 1629, capa 2 (11/12/26): el «a medias» de la vinculación de una copia facturada después (no va en una transacción).
        [TestMethod]
        public void Catalogo_RectificativaPendienteSinVincular_LineaFacturadaConSuFilaPendiente()
        {
            Invariante i = CatalogoInvariantes.Crear().Single(x => x.Clave == "rectificativa-pendiente-sin-vincular");

            Assert.AreEqual(AreasInvariante.FACTURAS, i.Area);
            Assert.AreEqual(new DateTime(2026, 12, 1), i.Desde);
            StringAssert.Contains(i.Sql, "FROM dbo.RectificativaPendiente rp WITH (NOLOCK)");
            StringAssert.Contains(i.Sql, "l.Empresa = rp.Empresa AND l.[Número] = rp.NumeroPedido AND l.[Nº Orden] = rp.NumeroLinea");
            StringAssert.Contains(i.Sql, "WHERE l.Estado = 4");
            StringAssert.Contains(i.Sql, "f.Fecha >= @Desde");
            StringAssert.Contains(i.Sql, "DATEADD(minute, -30, @Ahora)", "Con el margen de las facturas: el paso va justo detrás de prdCrearFacturaVta");
            StringAssert.Contains(i.Sql, "falta borrar la pendiente");
        }

        [TestMethod]
        public void Catalogo_TodasLasConsultasSonDeSoloLecturaYConNolockEnCadaTabla()
        {
            var escritura = new Regex(@"\b(INSERT|UPDATE|DELETE|MERGE|EXEC|EXECUTE|TRUNCATE|DROP|ALTER|CREATE|GRANT|sp_executesql)\b", RegexOptions.IgnoreCase);
            var tabla = new Regex(@"\b(FROM|JOIN)\s+dbo\.", RegexOptions.IgnoreCase);
            foreach (Invariante i in CatalogoInvariantes.Crear().Where(x => x.Sql != null))
            {
                Assert.IsFalse(escritura.IsMatch(i.Sql), $"{i.Clave}: palabra de escritura «{escritura.Match(i.Sql).Value}»");
                int tablas = tabla.Matches(i.Sql).Count;
                int nolock = Regex.Matches(i.Sql, @"WITH \(NOLOCK\)").Count;
                Assert.IsTrue(tablas > 0, i.Clave);
                Assert.AreEqual(tablas, nolock, $"{i.Clave}: cada tabla con WITH (NOLOCK)");
                Assert.AreEqual(Regex.Matches(i.Sql, @"\b(FROM|JOIN)\b", RegexOptions.IgnoreCase).Count, tablas, $"{i.Clave}: toda tabla con dbo. (y así con su NOLOCK)");
                StringAssert.StartsWith(i.Sql.TrimStart(), "SELECT TOP (@Tope) COUNT(*) OVER () AS Total,", i.Clave);
                StringAssert.Contains(i.Sql, "AS Referencia", i.Clave);
                StringAssert.Contains(i.Sql, "AS Detalle", i.Clave);
                StringAssert.Contains(i.Sql, "@Desde", $"{i.Clave}: acotada por su fecha de arranque");
            }
        }

        [TestMethod]
        public void Catalogo_StockAlgDescuadradoConUbicaciones_LaConsultaDeCadaMananaDeCarlos()
        {
            Invariante i = CatalogoInvariantes.Crear().Single(x => x.Clave == "stock-alg-descuadrado-con-ubicaciones");
            Assert.AreEqual(AreasInvariante.STOCK, i.Area);
            Assert.IsFalse(i.SinCorreo, "tiene que salir en el correo de invariantes");
            StringAssert.Contains(i.Sql, "x.Empresa IN ('1', '3') AND x.[Número] = p.[Número] AND x.[Almacén] = 'ALG'");
            StringAssert.Contains(i.Sql, "b.[Almacén] = 'ALG' AND b.Estado >= 0");
            StringAssert.Contains(i.Sql, "p.Ubicar <> 0 AND p.Ficticio = 0 AND s.Stock <> u.Ubicado");
        }

        [TestMethod]
        public void Catalogo_SuplidosSaldoDescuadrado_SaldoDeLaCuentaSupContraLasLineasSupSinFacturar()
        {
            // Carlos 22/12/26: la cuenta de suplidos es de saldo cero; su saldo tiene que ser lo pagado y aún sin facturar.
            Invariante i = CatalogoInvariantes.Crear().Single(x => x.Clave == "suplidos-saldo-descuadrado");
            Assert.AreEqual(AreasInvariante.CONTABILIDAD, i.Area);
            Assert.IsFalse(i.SinCorreo, "tiene que salir en el correo de invariantes");
            StringAssert.Contains(i.Sql, "p.IVA = 'SUP'", "la cuenta no va escrita: es la que tenga IVA SUP en el plan de cuentas");
            StringAssert.Contains(i.Sql, "l.IVA = 'SUP'");
            StringAssert.Contains(i.Sql, "l.Estado BETWEEN -1 AND 2", "pendientes y en albarán: lo facturado ya ha bajado de la cuenta");
            StringAssert.Contains(i.Sql, "SUM(c.Debe - c.Haber)");
            StringAssert.Contains(i.Sql, "ROUND(s.Saldo - q.Pendiente, 2) <> 0");
            StringAssert.Contains(i.Sql, "WHERE EXISTS (SELECT 1 FROM dbo.PlanCuentas p2", "sin cuenta de suplidos en la empresa no hay nada que cuadrar");
            Assert.IsFalse(i.Sql.Contains("44000004"), "el número de la cuenta no se repite en el código");
        }

        [TestMethod]
        public void Catalogo_DiariosVigilados_ListaBlancaSinLosQueSeDejanPendientesAProposito()
        {
            CollectionAssert.Contains(CatalogoInvariantes.DIARIOS_PRODUCTO_AL_MOMENTO, "_EntregFac");
            foreach (string pendienteAProposito in new[] { "General", "PendRepo", "PendRepo2", "RepoAlgAlc", "_RegInvent" })
            {
                CollectionAssert.DoesNotContain(CatalogoInvariantes.DIARIOS_PRODUCTO_AL_MOMENTO, pendienteAProposito);
            }
            string sql = CatalogoInvariantes.Crear().Single(i => i.Clave == "preextr-pendiente").Sql;
            StringAssert.Contains(sql, "p.Diario IN ('_EntregFac', '_MontarKit', '_Ficticio', '_SacaPieza', '_BajaIncom', '_ErrRepo', '_PerdAgen')");
            StringAssert.Contains(sql, "DATEADD(minute, -15, @Ahora)");
        }

        [TestMethod]
        public void Catalogo_LasDeLaIncidencia1629ArrancanEl1DeDiciembre_LasDemasHoy()
        {
            List<Invariante> catalogo = CatalogoInvariantes.Crear();
            Assert.AreEqual(new DateTime(2026, 12, 1), catalogo.Single(i => i.Clave == "nota-facturada-sin-extracto").Desde);
            Assert.AreEqual(new DateTime(2026, 12, 10), catalogo.Single(i => i.Clave == "asiento-descuadrado").Desde);
            StringAssert.Contains(catalogo.Single(i => i.Clave == "nota-facturada-sin-extracto").Sql, "x.Diario = '_EntregFac'");
        }

        #endregion

        #region Configuración

        [DataTestMethod]
        [DataRow(null, ModoInvariantes.Sombra)]
        [DataRow("", ModoInvariantes.Sombra)]
        [DataRow("Sombra", ModoInvariantes.Sombra)]
        [DataRow("cualquier cosa", ModoInvariantes.Sombra)]
        [DataRow("apagado", ModoInvariantes.Apagado)]
        [DataRow("0", ModoInvariantes.Apagado)]
        [DataRow(" Avisos ", ModoInvariantes.Avisos)]
        [DataRow("2", ModoInvariantes.Avisos)]
        public void Modo_SinFilaOValorRaro_EsSombra(string valor, ModoInvariantes esperado)
        {
            Assert.AreEqual(esperado, ConfiguracionInvariantes.InterpretarModo(valor));
        }

        [TestMethod]
        public void Modo_SiNoSePuedeLeer_Sombra()
        {
            var lector = A.Fake<ILectorParametrosUsuario>();
            A.CallTo(() => lector.LeerParametroSinDefecto(A<string>._, A<string>._, A<string>._)).Throws(new Exception("sin BD"));

            Assert.AreEqual(ModoInvariantes.Sombra, ConfiguracionInvariantes.LeerModo(lector));
            Assert.AreEqual(0, ConfiguracionInvariantes.LeerCorreos(lector).Count);
        }

        [TestMethod]
        public void Correos_SeparadosPorPuntoYComaOComa_SinRepetirNiBasura()
        {
            CollectionAssert.AreEqual(new[] { "a@x.es", "b@x.es" }, ConfiguracionInvariantes.InterpretarCorreos(" a@x.es; b@x.es ,A@x.es; nada ;"));
            Assert.AreEqual(0, ConfiguracionInvariantes.InterpretarCorreos(null).Count);
        }

        #endregion

        #region Medidor y vigilante

        private static Invariante Inv(string clave) => new Invariante
        {
            Clave = clave,
            Nombre = "Regla " + clave,
            Area = AreasInvariante.STOCK,
            Desde = new DateTime(2026, 12, 10),
            Sql = "SELECT 1",
            QueHacer = "Hacer algo con " + clave
        };

        private static List<FilaInvariante> Filas(int total, params string[] referencias) =>
            referencias.Select(r => new FilaInvariante { Total = total, Referencia = r + " ", Detalle = "Detalle " + r }).ToList();

        private class EjecutorFalso : IEjecutorInvariantes
        {
            public Dictionary<string, Func<List<FilaInvariante>>> Respuestas { get; } = new Dictionary<string, Func<List<FilaInvariante>>>();
            public List<string> Llamadas { get; } = new List<string>();

            public List<FilaInvariante> Ejecutar(Invariante invariante, DateTime ahora, int tope)
            {
                Llamadas.Add(invariante.Clave);
                return Respuestas.TryGetValue(invariante.Clave, out Func<List<FilaInvariante>> r) ? r() : new List<FilaInvariante>();
            }
        }

        private EjecutorFalso ejecutor;
        private IServicioCorreoElectronico correo;
        private List<Exception> registradas;
        private List<PasadaInvariantesDTO> guardadas;
        private HashSet<string> avisados;
        private ModoInvariantes modo;
        private List<string> destinatarios;
        private List<MailMessage> enviados;

        [TestInitialize]
        public void Preparar()
        {
            ejecutor = new EjecutorFalso();
            ejecutor.Respuestas["a"] = () => Filas(3, "1", "2");
            ejecutor.Respuestas["b"] = () => throw new InvalidOperationException("Tiempo de espera agotado");
            ejecutor.Respuestas["c"] = () => new List<FilaInvariante>();
            correo = A.Fake<IServicioCorreoElectronico>();
            enviados = new List<MailMessage>();
            A.CallTo(() => correo.EnviarCorreoSMTP(A<MailMessage>._)).Invokes((MailMessage m) => enviados.Add(m)).Returns(true);
            registradas = new List<Exception>();
            guardadas = new List<PasadaInvariantesDTO>();
            avisados = new HashSet<string>();
            modo = ModoInvariantes.Sombra;
            destinatarios = new List<string> { "informatica@ejemplo.es" };
        }

        private VigilanteInvariantes Vigilante() => new VigilanteInvariantes(ejecutor, () => AHORA, () => modo, () => destinatarios,
            () => new HashSet<string>(avisados), huellas => { foreach (string h in huellas) { _ = avisados.Add(h); } }, correo, registradas.Add, guardadas.Add);

        private static List<Invariante> Tres() => new List<Invariante> { Inv("a"), Inv("b"), Inv("c") };

        [TestMethod]
        public void Medidor_UnaFalla_LasDemasSiguenYSeApuntaComoNoSePudoMedir()
        {
            List<ResultadoInvarianteDTO> r = MedidorInvariantes.Medir(Tres(), ejecutor, () => AHORA, 20);

            CollectionAssert.AreEqual(new[] { "a", "b", "c" }, ejecutor.Llamadas);
            Assert.AreEqual(3, r[0].Total);
            Assert.AreEqual(2, r[0].Ejemplos.Count);
            Assert.AreEqual("1", r[0].Ejemplos[0].Referencia);
            Assert.IsTrue(r[1].NoSePudoMedir);
            Assert.IsNull(r[1].Total);
            StringAssert.Contains(r[1].Error, "Tiempo de espera agotado");
            Assert.AreEqual(0, r[2].Total);
            Assert.AreEqual(AHORA, r[2].Cuando);
            StringAssert.Contains(MedidorInvariantes.Linea(r[1]), "NO SE PUDO MEDIR");
        }

        [TestMethod]
        public void Sombra_RegistraElResumenYGuardaPeroNoEnvia()
        {
            destinatarios = new List<string> { "informatica@ejemplo.es" };

            PasadaInvariantesDTO p = Vigilante().Ejecutar(Tres(), true, null, null);

            Assert.IsNotNull(p);
            Assert.AreEqual("Sombra", p.Modo);
            A.CallTo(() => correo.EnviarCorreoSMTP(A<MailMessage>._)).MustNotHaveHappened();
            Assert.AreEqual(0, avisados.Count);
            Assert.AreEqual(1, registradas.Count);
            StringAssert.StartsWith(registradas[0].Message, "[Invariantes 11/12/26] 3 invariantes");
            StringAssert.Contains(registradas[0].Message, "1 con filas (3 en total), 1 sin poder medir.");
            StringAssert.Contains(registradas[0].Message, "- a (Stock): 3 en");
            Assert.AreEqual(1, guardadas.Count);
            Assert.AreSame(p, guardadas[0]);
        }

        [TestMethod]
        public void Apagado_ElJobNoHaceNada_AManoMideEnSombra()
        {
            modo = ModoInvariantes.Apagado;

            Assert.IsNull(Vigilante().Ejecutar(Tres(), true, null, null));
            Assert.AreEqual(0, ejecutor.Llamadas.Count);
            Assert.AreEqual(0, registradas.Count);

            PasadaInvariantesDTO aMano = Vigilante().Ejecutar(new List<Invariante> { Inv("a") }, false, @"NUEVAVISION\Carlos", "a");
            Assert.AreEqual("Sombra", aMano.Modo);
            Assert.AreEqual("a", aMano.Clave);
            StringAssert.Contains(registradas.Single().Message, @"lanzada por NUEVAVISION\Carlos");
        }

        [TestMethod]
        public void AMano_ConModoAvisos_NuncaEnvia()
        {
            modo = ModoInvariantes.Avisos;

            _ = Vigilante().Ejecutar(Tres(), false, "Carlos", null);

            A.CallTo(() => correo.EnviarCorreoSMTP(A<MailMessage>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public void Avisos_SoloLoNuevo_YDejaLaHuella()
        {
            modo = ModoInvariantes.Avisos;
            avisados.Add("a|1");

            PasadaInvariantesDTO p = Vigilante().Ejecutar(Tres(), true, null, null);

            Assert.AreEqual(1, enviados.Count);
            MailMessage m = enviados[0];
            Assert.AreEqual("informatica@ejemplo.es", m.To.Single().Address);
            StringAssert.StartsWith(m.Subject, "[Invariantes 11/12/26] 1 dato a medias nuevo en 1 regla");
            StringAssert.Contains(m.Body, "Detalle 2");
            Assert.IsFalse(m.Body.Contains("Detalle 1"), "Lo ya avisado no se repite");
            StringAssert.Contains(m.Body, "No se pudieron medir:</b> b");
            Assert.AreEqual(1, p.Resultados[0].Nuevos);
            CollectionAssert.AreEquivalent(new[] { "a|1", "a|2" }, avisados.ToList());
            CollectionAssert.AreEqual(new[] { "informatica@ejemplo.es" }, p.CorreoA);
            StringAssert.Contains(registradas.Single().Message, "Correo con lo nuevo a informatica@ejemplo.es.");
        }

        /// <summary>Carlos 17/12/26: lo que se ha decidido dejar como está se mide, pero no va al correo.</summary>
        [TestMethod]
        public void Avisos_SinCorreo_SeMidePeroNoSeAvisa()
        {
            modo = ModoInvariantes.Avisos;
            ejecutor.Respuestas["c"] = () => Filas(1, "9");
            List<Invariante> reglas = Tres();
            reglas[0].SinCorreo = true;

            PasadaInvariantesDTO p = Vigilante().Ejecutar(reglas, true, null, null);

            Assert.AreEqual(3, p.Resultados[0].Total);
            StringAssert.Contains(registradas.Single().Message, "- a (Stock): 3 en");
            Assert.IsFalse(enviados.Single().Body.Contains("Regla a"));
            StringAssert.Contains(enviados.Single().Body, "Detalle 9");
            CollectionAssert.AreEqual(new[] { "c|9" }, avisados.ToList());

            ejecutor.Respuestas["c"] = () => new List<FilaInvariante>();
            _ = Vigilante().Ejecutar(reglas, true, null, null);
            Assert.AreEqual(1, enviados.Count, "Si solo hay filas de una regla sin correo, no se manda nada");
        }

        [TestMethod]
        public void Catalogo_LasCabecerasVaciasSinDineroYaNoSonUnInvariante_YNingunoVaSinCorreo()
        {
            // Carlos 30/12/26: las cabeceras vacías se aceptan (son rastro de lo que le pasó al pedido); con dinero a su nombre, sí
            List<string> claves = CatalogoInvariantes.Crear().Select(i => i.Clave).ToList();
            CollectionAssert.DoesNotContain(claves, "pedido-sin-lineas");
            CollectionAssert.Contains(claves, "pedido-vacio-con-cobro");
            Assert.AreEqual(0, CatalogoInvariantes.Crear().Count(i => i.SinCorreo));
        }

        [TestMethod]
        public void Avisos_Idempotente_LaSegundaPasadaNoVuelveAEnviar()
        {
            modo = ModoInvariantes.Avisos;

            _ = Vigilante().Ejecutar(Tres(), true, null, null);
            _ = Vigilante().Ejecutar(Tres(), true, null, null);

            Assert.AreEqual(1, enviados.Count);
            Assert.AreEqual(2, guardadas.Count);
        }

        [TestMethod]
        public void Avisos_SinDestinatarios_NoEnviaNiApunta()
        {
            modo = ModoInvariantes.Avisos;
            destinatarios = new List<string>();

            _ = Vigilante().Ejecutar(Tres(), true, null, null);

            A.CallTo(() => correo.EnviarCorreoSMTP(A<MailMessage>._)).MustNotHaveHappened();
            Assert.AreEqual(0, avisados.Count);
        }

        [TestMethod]
        public void Avisos_SiElCorreoFalla_NoSeApuntaYSeReintentaLaProximaNoche()
        {
            modo = ModoInvariantes.Avisos;
            A.CallTo(() => correo.EnviarCorreoSMTP(A<MailMessage>._)).Returns(false);

            PasadaInvariantesDTO p = Vigilante().Ejecutar(Tres(), true, null, null);

            Assert.AreEqual(0, avisados.Count);
            Assert.AreEqual(0, p.CorreoA.Count);
            Assert.IsTrue(registradas.Any(e => e.Message.Contains("No se ha podido mandar el correo")));
        }

        [TestMethod]
        public void NuncaLanza_NiSiFallaGuardarNiSiFallaElModo()
        {
            var v = new VigilanteInvariantes(ejecutor, () => AHORA, () => ModoInvariantes.Sombra, null, null, null, correo, registradas.Add,
                _ => throw new Exception("sin Modificaciones"));
            Assert.IsNotNull(v.Ejecutar(Tres(), true, null, null));
            StringAssert.Contains(registradas.Last().Message, "No se ha podido guardar la pasada");

            var roto = new VigilanteInvariantes(ejecutor, () => AHORA, () => throw new Exception("modo roto"), null, null, null, correo, registradas.Add, null);
            Assert.IsNull(roto.Ejecutar(Tres(), true, null, null));
            StringAssert.Contains(registradas.Last().Message, "El vigilante ha fallado: modo roto");
        }

        #endregion

        #region Estado (GET) y filtro

        [TestMethod]
        public void Estado_LoMasRecienteDeCadaUna_YLasNuncaMedidasConTotalNulo()
        {
            var catalogo = new List<Invariante> { Inv("a"), Inv("b"), Inv("c") };
            var vieja = new PasadaInvariantesDTO
            {
                Inicio = AHORA.AddDays(-1),
                Resultados = new List<ResultadoInvarianteDTO>
                {
                    new ResultadoInvarianteDTO { Clave = "a", Total = 5, Cuando = AHORA.AddDays(-1) },
                    new ResultadoInvarianteDTO { Clave = "b", Total = 2, Cuando = AHORA.AddDays(-1) }
                }
            };
            var deUna = new PasadaInvariantesDTO
            {
                Inicio = AHORA,
                Clave = "a",
                Resultados = new List<ResultadoInvarianteDTO> { new ResultadoInvarianteDTO { Clave = "a", Total = 0, Cuando = AHORA, Nombre = "nombre viejo" } }
            };

            EstadoInvariantesDTO e = InvariantesJobsService.Estado(catalogo, new[] { deUna, vieja }, ModoInvariantes.Sombra);

            Assert.AreEqual("Sombra", e.Modo);
            Assert.AreEqual(AHORA, e.UltimaPasada);
            Assert.AreEqual(0, e.Invariantes[0].Total);
            Assert.AreEqual("Regla a", e.Invariantes[0].Nombre);
            Assert.AreEqual(2, e.Invariantes[1].Total);
            Assert.IsNull(e.Invariantes[2].Total);
            Assert.IsNull(e.Invariantes[2].Cuando);
            Assert.AreEqual("Hacer algo con c", e.Invariantes[2].QueHacer);
        }

        [TestMethod]
        public void Filtrar_PorClaveSinDistinguirMayusculas_OTodas()
        {
            List<Invariante> todas = Tres();
            Assert.AreEqual(3, InvariantesJobsService.Filtrar(todas, null).Count);
            Assert.AreEqual("b", InvariantesJobsService.Filtrar(todas, " B ").Single().Clave);
            Assert.AreEqual(0, InvariantesJobsService.Filtrar(todas, "zz").Count);
        }

        [TestMethod]
        public void Job_CronYCola()
        {
            Assert.AreEqual("invariantes-vigilante", InvariantesJobsService.JOB_ID);
            Assert.AreEqual("50 0 * * *", InvariantesJobsService.CRON);
        }

        #endregion
    }
}
