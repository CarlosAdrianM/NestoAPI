using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Infraestructure;
using NestoAPI.Infraestructure.Cupones;
using NestoAPI.Infraestructure.Eventos;
using NestoAPI.Infraestructure.Exceptions;
using NestoAPI.Models;
using NestoAPI.Infraestructure.Pagos;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Security.Claims;
using System.Security.Principal;
using System.Threading.Tasks;

namespace NestoAPI.Tests.Infrastructure.Eventos
{
    /// <summary>
    /// Carlos (02/12/26): «pasar el curso a cupón con IVA». Rectificativa de la factura exenta del curso + factura en NV del cupón en
    /// positivo, liquidadas entre sí; el cupón no se toca; ensayo que no escribe; idempotente y que sigue desde donde se quedó.
    /// </summary>
    [TestClass]
    public class CursoACuponTests
    {
        private static readonly DateTime HOY = new DateTime(2026, 12, 2, 10, 0, 0);

        private static IPrincipal Usuario(string nombre, params string[] grupos)
        {
            var claims = new List<Claim> { new Claim(ClaimTypes.Name, nombre) };
            claims.AddRange(grupos.Select(g => new Claim(ClaimTypes.Role, "NUEVAVISION\\" + g)));
            return new ClaimsPrincipal(new ClaimsIdentity(claims, "prueba"));
        }

        private static readonly IPrincipal ALMACEN = Usuario("NUEVAVISION\\Alfredo", "Almacén");
        private static readonly IPrincipal FACTURACION = Usuario("NUEVAVISION\\Alfredo", "Facturación");
        private static readonly IPrincipal ADMINISTRACION = Usuario("NUEVAVISION\\Aida", "Administración");
        private static readonly IPrincipal DIRECCION = Usuario("NUEVAVISION\\Carlos", "Dirección");
        private static readonly IPrincipal INFORMATICA = Usuario("NUEVAVISION\\Informatica", "Informática");
        private static readonly IPrincipal TIENDA = Usuario("NUEVAVISION\\Reina", "Tiendas");
        private static readonly IPrincipal VENDEDOR = Usuario("NUEVAVISION\\Jesus", "Vendedores");
        private static readonly IPrincipal CLIENTA = new ClaimsPrincipal(new ClaimsIdentity(
            new[] { new Claim(ClaimTypes.Name, "luna@example.com"), new Claim("cliente", "33895"), new Claim(ClaimTypes.Role, "NUEVAVISION\\Dirección") }, "prueba"));

        private ILectorCursoACupon lector;
        private IPasosCursoACupon pasos;
        private IRepositorioCupones cupones;
        private IAvisadorFacturacionCurso avisador;
        private DatosCursoACupon datos;
        private CuponLeido cupon;
        private List<CursoACuponFila> guardadas;

        [TestInitialize]
        public void Preparar()
        {
            lector = A.Fake<ILectorCursoACupon>();
            pasos = A.Fake<IPasosCursoACupon>();
            cupones = A.Fake<IRepositorioCupones>();
            avisador = A.Fake<IAvisadorFacturacionCurso>();
            guardadas = new List<CursoACuponFila>();
            datos = Datos(100m);
            cupon = Cupon(100m, EstadosCupon.ACTIVO);
            A.CallTo(() => lector.HayTabla()).Returns(true);
            A.CallTo(() => lector.Leer(7)).ReturnsLazily(() => datos);
            A.CallTo(() => cupones.LeerDeInscripcion(7)).ReturnsLazily(() => cupon);
            A.CallTo(() => cupones.LeerProductos(A<string>._, A<IEnumerable<string>>._))
                .Returns(new Dictionary<string, ProductoParaCupon>(StringComparer.OrdinalIgnoreCase)
                {
                    [ReglasCupon.ProductoCupon] = new ProductoParaCupon { Numero = ReglasCupon.ProductoCupon, IvaRepercutido = "G21" }
                });
            A.CallTo(() => cupones.LeerPorcentajesIva(A<string>._, A<string>._, A<string>._))
                .Returns(new PorcentajesIvaCupon { Iva = 21, RecargoEquivalencia = 0 });
            A.CallTo(() => pasos.Reclamar(7, A<string>._, A<string>._, A<string>._)).Returns(true);
            A.CallTo(() => pasos.Guardar(A<CursoACuponFila>._)).Invokes((CursoACuponFila f) => guardadas.Add(Copia(f)));
            A.CallTo(() => pasos.HacerRectificativa(A<DatosCursoACupon>._, A<string>._))
                .Returns(new RectificativaCursoACupon { Empresa = "1", Pedido = 940001, Factura = "RC2600010" });
            A.CallTo(() => pasos.CrearPedidoCupon(A<DatosCursoACupon>._, A<CuponLeido>._, A<CalculoFacturaCupon>._, A<string>._)).Returns(940002);
            A.CallTo(() => pasos.Facturar(A<string>._, 940002, A<string>._))
                .Returns(new FacturaCursoCreada { EmpresaPedido = "1", EmpresaFactura = "1", Factura = "NV2617001" });
            A.CallTo(() => pasos.Liquidar(A<DatosCursoACupon>._, A<CursoACuponFila>._, A<string>._))
                .Returns(new LiquidacionCursoACuponResultado { Estado = LiquidacionCursoACupon.LIQUIDADA, NumOrdenRectificativa = 11, NumOrdenFacturaCupon = 12 });
            A.CallTo(() => pasos.Regularizar(A<DatosCursoACupon>._, A<CursoACuponFila>._, A<decimal>._, A<string>._))
                .ReturnsLazily((DatosCursoACupon d, CursoACuponFila f, decimal dif, string u) => new RegularizacionCursoACupon
                {
                    Hecha = true, Importe = Math.Abs(dif), Cuenta = ReglasCursoACupon.CuentaRegularizacion(dif), Asiento = 777,
                    Mensaje = ReglasCursoACupon.MensajeRegularizado(dif, ReglasCursoACupon.CuentaRegularizacion(dif), 777)
                });
        }

        private ServicioCursoACupon Servicio() => new ServicioCursoACupon(lector, pasos, cupones, avisador, () => HOY);

        private static DatosCursoACupon Datos(decimal importe, CursoACuponFila fila = null) => new DatosCursoACupon
        {
            Inscripcion = new EventoInscripcion { Id = 7, EventoId = 3, Empresa = "1  ", Cliente = "33895", Contacto = "0", Estado = "Facturada" },
            Evento = "Masterclass Rosácea",
            Facturacion = new FacturacionCursoInscripcion { InscripcionId = 7, Estado = EstadosFacturacionCurso.FACTURADA, EmpresaFactura = "1", Factura = "CV2600123", Pedido = 930001 },
            FacturaCurso = new FacturaCursoLeida
            {
                Empresa = "1", Numero = "CV2600123", Fecha = new DateTime(2026, 11, 20), Serie = "CV", Cliente = "33895", Contacto = "0",
                Pedido = 930001, Importe = importe, FormaPago = "TAR", Almacen = "REI", Delegacion = "REI", FormaVenta = "TIE"
            },
            Ficha = new FichaCursoACupon { Iva = "G21", PeriodoFacturacion = "NRM" },
            Fila = fila
        };

        private static CuponLeido Cupon(decimal importe, string estado, int? usadoEnPedido = null) => new CuponLeido
        {
            Id = 50,
            Codigo = "EV-2611-WGMB",
            Empresa = "1",
            Cliente = "33895",
            Importe = importe,
            Origen = OrigenesCupon.EVENTO,
            EventoInscripcionId = 7,
            ValidoDesde = new DateTime(2026, 11, 24),
            Caducidad = new DateTime(2027, 5, 24),
            Estado = estado,
            UsadoEnPedido = usadoEnPedido,
            PedidoUsoTieneLaLinea = usadoEnPedido.HasValue
        };

        private static CursoACuponFila Copia(CursoACuponFila f) => (CursoACuponFila)typeof(object)
            .GetMethod("MemberwiseClone", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).Invoke(f, null);

        private void CuponIntacto()
        {
            // Solo lecturas: nada que anule, reserve, suelte, use, adelante ni cambie el cupón
            A.CallTo(cupones).Where(c => !c.Method.Name.StartsWith("Leer")).MustNotHaveHappened();
        }

        // ---------------- La factura del cupón: cuadre al céntimo ----------------

        [TestMethod]
        public void FacturaCupon_50Euros_CuadraAlCentimo()
        {
            CalculoFacturaCupon c = ReglasCursoACupon.FacturaCupon(50m, new PorcentajesIvaCupon { Iva = 21 });
            Assert.AreEqual(41.32m, c.Base);
            Assert.AreEqual(8.68m, c.Iva);
            Assert.AreEqual(50.00m, c.Total);
            Assert.AreEqual(0m, c.Diferencia);
        }

        [TestMethod]
        public void FacturaCupon_60Euros_CuadraAlCentimo()
        {
            CalculoFacturaCupon c = ReglasCursoACupon.FacturaCupon(60m, new PorcentajesIvaCupon { Iva = 21 });
            Assert.AreEqual(49.59m, c.Base);
            Assert.AreEqual(10.41m, c.Iva);
            Assert.AreEqual(60.00m, c.Total);
            Assert.AreEqual(0m, c.Diferencia);
        }

        [TestMethod]
        public void FacturaCupon_100Euros_NingunaBaseDa100AlVeintiunoPorCiento_LaDelCuponYQuedaUnCentimoAFavor()
        {
            // 82,64 + 17,35 = 99,99 y 82,65 + 17,36 = 100,01: con el 21 % no hay base que dé 100,00. La del cupón (la que descuenta hoy).
            CalculoFacturaCupon c = ReglasCursoACupon.FacturaCupon(100m, new PorcentajesIvaCupon { Iva = 21 });
            Assert.AreEqual(82.64m, c.Base);
            Assert.AreEqual(RoundingHelper.DosDecimalesRound(ReglasCupon.PrecioLinea(100m)), c.Base, "la misma base que la línea del cupón");
            Assert.AreEqual(17.35m, c.Iva);
            Assert.AreEqual(99.99m, c.Total);
            Assert.AreEqual(-0.01m, c.Diferencia);
            Assert.AreEqual(-0.01m, ReglasCursoACupon.QuedaPendiente(100m, c.Total));
            StringAssert.Contains(ReglasCursoACupon.TextoExtracto(100m, c, LiquidacionCursoACupon.LIQUIDADA, "RC2600010", "NV2617001"),
                "Queda 0,01 € a favor de la clienta");
        }

        [TestMethod]
        public void FacturaCupon_150Euros_CuadraAlCentimo()
        {
            CalculoFacturaCupon c = ReglasCursoACupon.FacturaCupon(150m, new PorcentajesIvaCupon { Iva = 21 });
            Assert.AreEqual(123.97m, c.Base);
            Assert.AreEqual(26.03m, c.Iva);
            Assert.AreEqual(150.00m, c.Total);
        }

        /// <summary>
        /// Carlos 02/12/26 («¿metiendo más decimales en el precio se ajustarían la base y el total?»): NO. La factura (prdCrearFacturaVta,
        /// el PDF y Verifactu) totaliza ROUND(Σbase, 2) + ROUND(Σbase × 21 %, 2) y la base de cada línea es ROUND(Bruto, 2) − ImporteDto
        /// (también el auto-fix de ServicioFacturas antes del SP): con el precio que sea, la base es de céntimos y ninguna da 100,00.
        /// </summary>
        [TestMethod]
        public void FacturaCupon_100EurosAl21_NingunaBaseDeCentimosDaElTotalExacto()
        {
            for (decimal b = 82.50m; b <= 82.80m; b += 0.01m)
            {
                decimal total = b + RoundingHelper.DosDecimalesRound(b * 0.21m);
                Assert.AreNotEqual(100.00m, total, $"base {b}");
            }
            // Con 4 decimales en el precio la base sigue siendo la misma: ROUND(82,6446, 2) = 82,64
            Assert.AreEqual(82.64m, RoundingHelper.DosDecimalesRound(ReglasCupon.PrecioLinea(100m)));
        }

        [TestMethod]
        public void FacturaCupon_ConRecargo_50Y150Cuadran_60NoCuadraConNingunaBase()
        {
            var re = new PorcentajesIvaCupon { Iva = 21, RecargoEquivalencia = 5.2m };
            Assert.AreEqual(50.00m, ReglasCursoACupon.FacturaCupon(50m, re).Total);   // 39,62 + 8,32 + 2,06
            Assert.AreEqual(150.00m, ReglasCursoACupon.FacturaCupon(150m, re).Total); // 118,86 + 24,96 + 6,18
            // 47,54 → 59,99; 47,55 → 60,01; 47,53 → 59,98: la del cupón y un céntimo a favor de la clienta
            CalculoFacturaCupon c60 = ReglasCursoACupon.FacturaCupon(60m, re);
            Assert.AreEqual(47.54m, c60.Base);
            Assert.AreEqual(59.99m, c60.Total);
            Assert.AreEqual(-0.01m, c60.Diferencia);
        }

        [TestMethod]
        public void FacturaCupon_ConRecargoDeEquivalencia_100Euros_Cuadra()
        {
            CalculoFacturaCupon c = ReglasCursoACupon.FacturaCupon(100m, new PorcentajesIvaCupon { Iva = 21, RecargoEquivalencia = 5.2m });
            Assert.AreEqual(79.24m, c.Base);
            Assert.AreEqual(16.64m, c.Iva);
            Assert.AreEqual(4.12m, c.Recargo);
            Assert.AreEqual(100.00m, c.Total);
            StringAssert.Contains(ReglasCursoACupon.Aviso(c), "recargo de equivalencia");
        }

        [TestMethod]
        public void TextoExtracto_QueCuadra_DiceQueQuedaACero()
        {
            CalculoFacturaCupon c = ReglasCursoACupon.FacturaCupon(50m, new PorcentajesIvaCupon { Iva = 21 });
            StringAssert.Contains(ReglasCursoACupon.TextoExtracto(50m, c, LiquidacionCursoACupon.LIQUIDADA, "RC2600010", "NV2617001"), "El extracto queda a cero.");
        }

        [TestMethod]
        public void Aviso_DiceElIvaQueIngresaNuevaVision()
        {
            CalculoFacturaCupon c = ReglasCursoACupon.FacturaCupon(100m, new PorcentajesIvaCupon { Iva = 21 });
            Assert.AreEqual("El curso deja de facturarse exento y pasa a llevar IVA: Nueva Visión ingresa 17,35 € de IVA que antes no ingresaba.",
                ReglasCursoACupon.Aviso(c));
        }

        [TestMethod]
        public void TextoLinea_CabeEnLos50Caracteres()
        {
            string texto = ReglasCursoACupon.TextoLinea("EV-2611-WGMB", "CV2600123");
            Assert.AreEqual("Cupón EV-2611-WGMB (sustituye a CV2600123)", texto);
            Assert.IsTrue(ReglasCursoACupon.TextoLinea("EV-2611-WGMB-MUY-LARGO-DE-VERDAD", "CV2600123456789").Length <= 50);
        }

        // ---------------- Permisos ----------------

        [TestMethod]
        public void PuedePasar_FacturacionAlmacenAdministracionDireccionEInformatica()
        {
            Assert.IsTrue(ReglasCursoACupon.PuedePasar(ALMACEN));
            Assert.IsTrue(ReglasCursoACupon.PuedePasar(FACTURACION));
            Assert.IsTrue(ReglasCursoACupon.PuedePasar(ADMINISTRACION));
            Assert.IsTrue(ReglasCursoACupon.PuedePasar(DIRECCION));
            Assert.IsTrue(ReglasCursoACupon.PuedePasar(INFORMATICA));
            Assert.IsFalse(ReglasCursoACupon.PuedePasar(TIENDA));
            Assert.IsFalse(ReglasCursoACupon.PuedePasar(VENDEDOR));
            Assert.IsFalse(ReglasCursoACupon.PuedePasar(CLIENTA), "el cliente de la tienda nunca");
            Assert.IsFalse(ReglasCursoACupon.PuedePasar(null));
        }

        [TestMethod]
        public async Task Pasar_SinPermiso_403SinLeerNada()
        {
            NestoBusinessException ex = await Assert.ThrowsExceptionAsync<NestoBusinessException>(() => Servicio().Pasar(7, true, TIENDA));
            Assert.AreEqual(HttpStatusCode.Forbidden, ex.StatusCode);
            Assert.AreEqual(ReglasCursoACupon.MENSAJE_SIN_PERMISO, ex.Message);
            A.CallTo(() => lector.Leer(A<int>._)).MustNotHaveHappened();
        }

        // ---------------- Comprobaciones ----------------

        [TestMethod]
        public void MotivoNoProcede_TodoEnOrden_Null()
        {
            Assert.IsNull(ReglasCursoACupon.MotivoNoProcede(datos, cupon, HOY));
            Assert.IsNull(ReglasCursoACupon.MotivoNoProcede(datos, Cupon(100m, EstadosCupon.USADO, 931694), HOY), "canjeado también");
            Assert.IsNull(ReglasCursoACupon.MotivoNoProcede(datos, Cupon(100m, EstadosCupon.EMITIDO), HOY), "aún sin valer también");
        }

        [TestMethod]
        public void MotivoNoProcede_SinFacturaDelCurso()
        {
            datos.Facturacion.Estado = EstadosFacturacionCurso.ERROR;
            Assert.AreEqual(ReglasCursoACupon.ERROR_SIN_FACTURA, ReglasCursoACupon.MotivoNoProcede(datos, cupon, HOY).Context.ErrorCode);
            datos.Facturacion = null;
            Assert.AreEqual(ReglasCursoACupon.ERROR_SIN_FACTURA, ReglasCursoACupon.MotivoNoProcede(datos, cupon, HOY).Context.ErrorCode);
        }

        [TestMethod]
        public void MotivoNoProcede_SinCupon_NoReembolsableOGratuita()
        {
            NestoBusinessException ex = ReglasCursoACupon.MotivoNoProcede(datos, null, HOY);
            Assert.AreEqual(ReglasCursoACupon.ERROR_SIN_CUPON, ex.Context.ErrorCode);
            Assert.AreEqual(HttpStatusCode.Conflict, ex.StatusCode);
        }

        // ---------------- El estado del cupón (Carlos 02/12/26: se permite siempre, una sola vez) ----------------

        [TestMethod]
        public void MotivoNoProcede_CuponYaCanjeado_SePermite_EsElCasoNormal()
        {
            CuponLeido canjeado = Cupon(100m, EstadosCupon.USADO, 931694);
            canjeado.FacturaUso = "NV2616999";
            Assert.AreEqual(EstadosCupon.USADO, ReglasCupon.EstadoEfectivo(canjeado, HOY));
            Assert.IsNull(ReglasCursoACupon.MotivoNoProcede(datos, canjeado, HOY));
            // Canjeado y con la caducidad ya pasada: sigue siendo «usado», no «caducado»
            canjeado.Caducidad = new DateTime(2026, 11, 30);
            Assert.IsNull(ReglasCursoACupon.MotivoNoProcede(datos, canjeado, HOY));
        }

        [TestMethod]
        public void MotivoNoProcede_CuponAnuladoOCaducado_YaNoSeRechaza()
        {
            Assert.IsNull(ReglasCursoACupon.MotivoNoProcede(datos, Cupon(100m, EstadosCupon.ANULADO), HOY));
            CuponLeido caducado = Cupon(100m, EstadosCupon.ACTIVO);
            caducado.Caducidad = new DateTime(2026, 11, 30);
            Assert.IsNull(ReglasCursoACupon.MotivoNoProcede(datos, caducado, HOY));
            Assert.IsNull(ReglasCursoACupon.MotivoNoProcede(datos, Cupon(100m, EstadosCupon.CADUCADO), HOY));
        }

        [TestMethod]
        public void AvisoCupon_SoloSiNoEstaCanjeado()
        {
            Assert.IsNull(ReglasCursoACupon.AvisoCupon(EstadosCupon.USADO));
            Assert.AreEqual("El cupón todavía no se ha usado: el cargo se compensará cuando lo use.", ReglasCursoACupon.AvisoCupon(EstadosCupon.ACTIVO));
            Assert.AreEqual("El cupón todavía no se ha usado: el cargo se compensará cuando lo use.", ReglasCursoACupon.AvisoCupon(EstadosCupon.EMITIDO));
            Assert.AreEqual("El cupón está caducado: el cargo no se compensará con ningún descuento.", ReglasCursoACupon.AvisoCupon(EstadosCupon.CADUCADO));
            Assert.AreEqual("El cupón está anulado: el cargo no se compensará con ningún descuento.", ReglasCursoACupon.AvisoCupon(EstadosCupon.ANULADO));
        }

        [TestMethod]
        public async Task Pasar_Ensayo_CuponYaCanjeado_SePermiteSinAvisoDelCupon()
        {
            cupon = Cupon(100m, EstadosCupon.USADO, 931694);

            ResultadoCursoACuponDTO r = await Servicio().Pasar(7, true, ALMACEN);

            Assert.AreEqual(EstadosCupon.USADO, r.Cupon.Estado);
            Assert.IsNull(r.Cupon.Aviso);
            Assert.IsFalse(r.Mensaje.Contains("El cupón"));
            A.CallTo(pasos).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task Pasar_Ensayo_CuponSinUsar_AvisaQueSeCompensaraCuandoLoUse()
        {
            ResultadoCursoACuponDTO r = await Servicio().Pasar(7, true, ALMACEN);

            Assert.AreEqual(EstadosCupon.ACTIVO, r.Cupon.Estado);
            Assert.AreEqual("El cupón todavía no se ha usado: el cargo se compensará cuando lo use.", r.Cupon.Aviso);
            StringAssert.Contains(r.Mensaje, "El cupón todavía no se ha usado: el cargo se compensará cuando lo use.");
        }

        [TestMethod]
        public async Task Pasar_Ensayo_CuponCaducadoOAnulado_SePermiteYAvisaQueNoSeCompensara()
        {
            CuponLeido caducado = Cupon(100m, EstadosCupon.ACTIVO);
            caducado.Caducidad = new DateTime(2026, 11, 30);
            cupon = caducado;
            ResultadoCursoACuponDTO r = await Servicio().Pasar(7, true, ALMACEN);
            Assert.AreEqual(EstadosCupon.CADUCADO, r.Cupon.Estado);
            StringAssert.Contains(r.Mensaje, "El cupón está caducado: el cargo no se compensará con ningún descuento.");

            cupon = Cupon(100m, EstadosCupon.ANULADO);
            r = await Servicio().Pasar(7, true, ALMACEN);
            Assert.AreEqual(EstadosCupon.ANULADO, r.Cupon.Estado);
            StringAssert.Contains(r.Mensaje, "El cupón está anulado: el cargo no se compensará con ningún descuento.");
        }

        [TestMethod]
        public async Task Pasar_DeVerdad_CuponAnulado_SeHaceYElCuponNoSeToca()
        {
            cupon = Cupon(100m, EstadosCupon.ANULADO);

            ResultadoCursoACuponDTO r = await Servicio().Pasar(7, false, ADMINISTRACION);

            Assert.AreEqual(EstadosCursoACupon.HECHO, r.Estado);
            CuponIntacto();
            Assert.AreEqual(EstadosCupon.ANULADO, cupon.Estado);
        }

        [TestMethod]
        public async Task Pasar_CuponCanjeado_UnaSolaVez_LaSegundaDevuelveLoHechoSinRepetir()
        {
            cupon = Cupon(100m, EstadosCupon.USADO, 931694);
            ResultadoCursoACuponDTO primera = await Servicio().Pasar(7, false, ADMINISTRACION);
            Assert.AreEqual(EstadosCursoACupon.HECHO, primera.Estado);
            A.CallTo(() => pasos.HacerRectificativa(A<DatosCursoACupon>._, A<string>._)).MustHaveHappenedOnceExactly();

            // La segunda vez la fila ya está Hecha: nada se repite
            datos = Datos(100m, new CursoACuponFila
            {
                InscripcionId = 7, Estado = EstadosCursoACupon.HECHO, FacturaCurso = "CV2600123", EmpresaRectificativa = "1", PedidoRectificativa = 940001,
                FacturaRectificativa = "RC2600010", EmpresaFacturaCupon = "1", PedidoCupon = 940002, FacturaCupon = "NV2617001",
                BaseCupon = 82.64m, IvaCupon = 17.35m, RecargoCupon = 0, TotalCupon = 99.99m, EstadoLiquidacion = LiquidacionCursoACupon.LIQUIDADA
            });
            datos.Correcciones.Add("RC2600010");
            Fake.ClearRecordedCalls(pasos);

            ResultadoCursoACuponDTO segunda = await Servicio().Pasar(7, false, ADMINISTRACION);

            Assert.IsTrue(segunda.YaHecho);
            A.CallTo(pasos).MustNotHaveHappened();
            CuponIntacto();
        }

        [TestMethod]
        public void MotivoNoProcede_FacturaYaRectificada_SalvoQueSeaLaNuestraAlRetomar()
        {
            datos.Correcciones.Add("RC2600009");
            NestoBusinessException ex = ReglasCursoACupon.MotivoNoProcede(datos, cupon, HOY);
            Assert.AreEqual(ReglasCursoACupon.ERROR_YA_CORREGIDA, ex.Context.ErrorCode);
            StringAssert.Contains(ex.Message, "RC2600009");
            datos.Fila = new CursoACuponFila { InscripcionId = 7, Estado = EstadosCursoACupon.ERROR };
            Assert.IsNull(ReglasCursoACupon.MotivoNoProcede(datos, cupon, HOY));
        }

        [TestMethod]
        public void MotivoNoProcede_ImportesDistintos_ClienteSinIva()
        {
            Assert.AreEqual(ReglasCursoACupon.ERROR_IMPORTES, ReglasCursoACupon.MotivoNoProcede(datos, Cupon(50m, EstadosCupon.ACTIVO), HOY).Context.ErrorCode);
            datos.Ficha.Iva = null;
            Assert.AreEqual(ReglasCursoACupon.ERROR_SIN_IVA, ReglasCursoACupon.MotivoNoProcede(datos, cupon, HOY).Context.ErrorCode);
        }

        // ---------------- Cliente de fin de mes (Carlos 02/12/26: se permite, las dos facturas salen hoy) ----------------

        [TestMethod]
        public void MotivoNoProcede_ClienteDeFinDeMes_SePermite()
        {
            datos.Ficha.PeriodoFacturacion = Constantes.Pedidos.PERIODO_FACTURACION_FIN_DE_MES;
            Assert.IsNull(ReglasCursoACupon.MotivoNoProcede(datos, cupon, HOY));
        }

        [TestMethod]
        public void AvisoFinDeMes_SoloConLaFichaDeFinDeMes()
        {
            Assert.AreEqual("El cliente factura a fin de mes: estas dos facturas saldrán hoy.",
                ReglasCursoACupon.AvisoFinDeMes(new FichaCursoACupon { PeriodoFacturacion = "FDM" }));
            Assert.IsNull(ReglasCursoACupon.AvisoFinDeMes(new FichaCursoACupon { PeriodoFacturacion = "NRM" }));
            Assert.IsNull(ReglasCursoACupon.AvisoFinDeMes(null));
        }

        [TestMethod]
        public async Task Pasar_Ensayo_ClienteDeFinDeMes_AvisaQueLasDosFacturasSaldranHoy()
        {
            datos.Ficha.PeriodoFacturacion = Constantes.Pedidos.PERIODO_FACTURACION_FIN_DE_MES;

            ResultadoCursoACuponDTO r = await Servicio().Pasar(7, true, ALMACEN);

            A.CallTo(pasos).MustNotHaveHappened();
            Assert.AreEqual(ReglasCursoACupon.AVISO_FIN_DE_MES, r.AvisoFinDeMes);
            StringAssert.Contains(r.Mensaje, "El cliente factura a fin de mes: estas dos facturas saldrán hoy.");
            StringAssert.Contains(r.Mensaje, "No se ha hecho nada");
        }

        [TestMethod]
        public async Task Pasar_Ensayo_ClienteNormal_SinAvisoDeFinDeMes()
        {
            ResultadoCursoACuponDTO r = await Servicio().Pasar(7, true, ALMACEN);
            Assert.IsNull(r.AvisoFinDeMes);
            Assert.IsFalse(r.Mensaje.Contains("fin de mes"));
        }

        [TestMethod]
        public async Task Pasar_DeVerdad_ClienteDeFinDeMes_HaceLaRectificativaYLaFacturaDelCupon()
        {
            datos.Ficha.PeriodoFacturacion = Constantes.Pedidos.PERIODO_FACTURACION_FIN_DE_MES;

            ResultadoCursoACuponDTO r = await Servicio().Pasar(7, false, ADMINISTRACION);

            Assert.AreEqual(EstadosCursoACupon.HECHO, r.Estado);
            Assert.AreEqual("RC2600010", r.Rectificativa.Numero);
            Assert.AreEqual("NV2617001", r.FacturaCupon.Numero);
            A.CallTo(() => pasos.HacerRectificativa(datos, A<string>._)).MustHaveHappenedOnceExactly();
            A.CallTo(() => pasos.Facturar("1", 940002, A<string>._)).MustHaveHappenedOnceExactly();
            Assert.AreEqual("FDM", datos.Ficha.PeriodoFacturacion, "la ficha no se toca");
        }

        [TestMethod]
        public async Task Pasar_SinScript_503YNadaMas()
        {
            A.CallTo(() => lector.HayTabla()).Returns(false);
            NestoBusinessException ex = await Assert.ThrowsExceptionAsync<NestoBusinessException>(() => Servicio().Pasar(7, false, ADMINISTRACION));
            Assert.AreEqual(HttpStatusCode.ServiceUnavailable, ex.StatusCode);
            Assert.AreEqual(ReglasCursoACupon.ERROR_SIN_SCRIPT, ex.Context.ErrorCode);
            A.CallTo(pasos).MustNotHaveHappened();
            A.CallTo(() => lector.Leer(A<int>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task Pasar_SinInscripcion_404()
        {
            datos = null;
            NestoBusinessException ex = await Assert.ThrowsExceptionAsync<NestoBusinessException>(() => Servicio().Pasar(7, true, ADMINISTRACION));
            Assert.AreEqual(HttpStatusCode.NotFound, ex.StatusCode);
        }

        // ---------------- Ensayo ----------------

        [TestMethod]
        public async Task Pasar_Ensayo_NoEscribeNadaYDiceLoQueHaria()
        {
            ResultadoCursoACuponDTO r = await Servicio().Pasar(7, true, ALMACEN);

            A.CallTo(pasos).MustNotHaveHappened();
            CuponIntacto();
            Assert.IsTrue(r.Ensayo);
            Assert.IsNull(r.Estado);
            Assert.AreEqual("CV2600123", r.FacturaCurso.Numero);
            Assert.AreEqual(100m, r.FacturaCurso.Importe);
            Assert.AreEqual(new DateTime(2026, 11, 20), r.FacturaCurso.Fecha);
            Assert.AreEqual("RC", r.Rectificativa.Serie);
            Assert.IsNull(r.Rectificativa.Numero);
            Assert.AreEqual(-100m, r.Rectificativa.Importe);
            Assert.AreEqual("NV", r.FacturaCupon.Serie);
            Assert.AreEqual(82.64m, r.FacturaCupon.Base);
            Assert.AreEqual(17.35m, r.FacturaCupon.Iva);
            Assert.AreEqual(99.99m, r.FacturaCupon.Total);
            Assert.AreEqual(0m, r.Extracto.QuedaPendiente, "el céntimo se regulariza (Carlos 02/12/26)");
            Assert.AreEqual(0.01m, r.Extracto.Regularizado);
            Assert.AreEqual(LiquidacionCursoACupon.PENDIENTE, r.Extracto.EstadoLiquidacion);
            Assert.AreEqual(EstadosCupon.ACTIVO, r.Cupon.Estado);
            Assert.AreEqual("El curso deja de facturarse exento y pasa a llevar IVA: Nueva Visión ingresa 17,35 € de IVA que antes no ingresaba.", r.Aviso);
            StringAssert.Contains(r.Mensaje, "No se ha hecho nada");
        }

        [TestMethod]
        public async Task Pasar_Ensayo_QueNoProcede_DaElMismo409()
        {
            cupon = null;
            NestoBusinessException ex = await Assert.ThrowsExceptionAsync<NestoBusinessException>(() => Servicio().Pasar(7, true, ADMINISTRACION));
            Assert.AreEqual(ReglasCursoACupon.ERROR_SIN_CUPON, ex.Context.ErrorCode);
            A.CallTo(pasos).MustNotHaveHappened();
        }

        // ---------------- De verdad ----------------

        [TestMethod]
        public async Task Pasar_DeVerdad_RectificativaFacturaDelCuponLiquidacionYRastro_CuponSinCanjearIntacto()
        {
            ResultadoCursoACuponDTO r = await Servicio().Pasar(7, false, ADMINISTRACION);

            Assert.AreEqual(EstadosCursoACupon.HECHO, r.Estado);
            Assert.IsFalse(r.YaHecho);
            Assert.AreEqual("RC2600010", r.Rectificativa.Numero);
            Assert.AreEqual("NV2617001", r.FacturaCupon.Numero);
            Assert.AreEqual(940002, r.FacturaCupon.Pedido);
            Assert.AreEqual(LiquidacionCursoACupon.LIQUIDADA, r.Extracto.EstadoLiquidacion);
            A.CallTo(() => pasos.HacerRectificativa(datos, A<string>._)).MustHaveHappenedOnceExactly()
                .Then(A.CallTo(() => pasos.CrearPedidoCupon(datos, cupon, A<CalculoFacturaCupon>.That.Matches(c => c.Base == 82.64m), A<string>._)).MustHaveHappenedOnceExactly())
                .Then(A.CallTo(() => pasos.Facturar("1", 940002, A<string>._)).MustHaveHappenedOnceExactly())
                .Then(A.CallTo(() => pasos.Liquidar(datos, A<CursoACuponFila>._, A<string>._)).MustHaveHappenedOnceExactly())
                .Then(A.CallTo(() => pasos.Terminar(A<CursoACuponFila>.That.Matches(f => f.Estado == EstadosCursoACupon.HECHO
                        && f.FacturaRectificativa == "RC2600010" && f.FacturaCupon == "NV2617001" && f.TotalCupon == 99.99m),
                    "INS7|1|CV2600123", A<string>.That.Contains("\"Rectificativa\":\"RC2600010\""), A<string>._)).MustHaveHappenedOnceExactly())
                .Then(A.CallTo(() => pasos.Soltar(7)).MustHaveHappenedOnceExactly());
            CuponIntacto();
            Assert.AreEqual(EstadosCupon.ACTIVO, cupon.Estado);
            Assert.AreEqual(100m, cupon.Importe);
            Assert.AreEqual(EstadosCupon.ACTIVO, r.Cupon.Estado);
            A.CallTo(() => avisador.Avisar(A<string>._, A<string>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task Pasar_DeVerdad_CuponYaCanjeado_SeQuedaComoEstaba()
        {
            cupon = Cupon(100m, EstadosCupon.USADO, 931694);
            cupon.FacturaUso = "NV2616999";

            ResultadoCursoACuponDTO r = await Servicio().Pasar(7, false, DIRECCION);

            Assert.AreEqual(EstadosCursoACupon.HECHO, r.Estado);
            CuponIntacto();
            Assert.AreEqual(EstadosCupon.USADO, r.Cupon.Estado);
            Assert.AreEqual(931694, r.Cupon.UsadoEnPedido);
            Assert.AreEqual("NV2616999", r.Cupon.FacturaUso);
            StringAssert.Contains(r.Cupon.Texto, "no se toca");
        }

        [TestMethod]
        public async Task Pasar_50Euros_LaFacturaDelCuponEsDe50Exactos()
        {
            datos = Datos(50m);
            cupon = Cupon(50m, EstadosCupon.ACTIVO);

            ResultadoCursoACuponDTO r = await Servicio().Pasar(7, false, ADMINISTRACION);

            Assert.AreEqual(50m, r.FacturaCupon.Total);
            Assert.AreEqual(0m, r.Extracto.QuedaPendiente);
            A.CallTo(() => pasos.CrearPedidoCupon(A<DatosCursoACupon>._, A<CuponLeido>._,
                A<CalculoFacturaCupon>.That.Matches(c => c.Base == 41.32m && c.Total == 50m), A<string>._)).MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public async Task Pasar_YaHecho_DevuelveLoHechoSinRepetirNada()
        {
            datos = Datos(100m, new CursoACuponFila
            {
                InscripcionId = 7, Estado = EstadosCursoACupon.HECHO, FacturaCurso = "CV2600123", EmpresaRectificativa = "1", PedidoRectificativa = 940001,
                FacturaRectificativa = "RC2600010", EmpresaFacturaCupon = "1", PedidoCupon = 940002, FacturaCupon = "NV2617001",
                BaseCupon = 82.64m, IvaCupon = 17.35m, RecargoCupon = 0, TotalCupon = 99.99m, EstadoLiquidacion = LiquidacionCursoACupon.LIQUIDADA
            });
            datos.Correcciones.Add("RC2600010");

            ResultadoCursoACuponDTO r = await Servicio().Pasar(7, false, ADMINISTRACION);

            Assert.IsTrue(r.YaHecho);
            Assert.AreEqual("RC2600010", r.Rectificativa.Numero);
            Assert.AreEqual("NV2617001", r.FacturaCupon.Numero);
            Assert.AreEqual(17.35m, r.FacturaCupon.Iva);
            A.CallTo(pasos).MustNotHaveHappened();
            CuponIntacto();
        }

        [TestMethod]
        public async Task Pasar_OtroProcesoALaVez_409YNadaMas()
        {
            A.CallTo(() => pasos.Reclamar(7, A<string>._, A<string>._, A<string>._)).Returns(false);
            NestoBusinessException ex = await Assert.ThrowsExceptionAsync<NestoBusinessException>(() => Servicio().Pasar(7, false, ADMINISTRACION));
            Assert.AreEqual(HttpStatusCode.Conflict, ex.StatusCode);
            Assert.AreEqual(ReglasCursoACupon.ERROR_OCUPADA, ex.Context.ErrorCode);
            A.CallTo(() => pasos.HacerRectificativa(A<DatosCursoACupon>._, A<string>._)).MustNotHaveHappened();
            A.CallTo(() => pasos.Soltar(A<int>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task Pasar_FallaLaFacturaDelCupon_ErrorAvisoYAlRepetirSigueSinRepetirLaRectificativa()
        {
            A.CallTo(() => pasos.Facturar(A<string>._, 940002, A<string>._)).Throws(new InvalidOperationException("Fecha no permitida"));

            NestoBusinessException ex = await Assert.ThrowsExceptionAsync<NestoBusinessException>(() => Servicio().Pasar(7, false, ADMINISTRACION));

            Assert.AreEqual(ReglasCursoACupon.ERROR_FALLO, ex.Context.ErrorCode);
            StringAssert.Contains(ex.Message, "Fecha no permitida");
            CursoACuponFila ultima = guardadas.Last();
            Assert.AreEqual(EstadosCursoACupon.ERROR, ultima.Estado);
            Assert.AreEqual(1, ultima.Intentos);
            Assert.AreEqual("RC2600010", ultima.FacturaRectificativa);
            Assert.AreEqual(940002, ultima.PedidoCupon);
            A.CallTo(() => avisador.Avisar(A<string>._, A<string>._)).MustHaveHappenedOnceExactly();
            A.CallTo(() => pasos.Soltar(7)).MustHaveHappenedOnceExactly();
            A.CallTo(() => pasos.Terminar(A<CursoACuponFila>._, A<string>._, A<string>._, A<string>._)).MustNotHaveHappened();

            // Segundo intento: la fila ya tiene la rectificativa y el pedido del cupón
            datos = Datos(100m, ultima);
            datos.Correcciones.Add("RC2600010");
            Fake.ClearRecordedCalls(pasos);
            A.CallTo(() => pasos.Facturar(A<string>._, 940002, A<string>._))
                .Returns(new FacturaCursoCreada { EmpresaPedido = "1", EmpresaFactura = "1", Factura = "NV2617001" });

            ResultadoCursoACuponDTO r = await Servicio().Pasar(7, false, ADMINISTRACION);

            Assert.AreEqual(EstadosCursoACupon.HECHO, r.Estado);
            A.CallTo(() => pasos.HacerRectificativa(A<DatosCursoACupon>._, A<string>._)).MustNotHaveHappened();
            A.CallTo(() => pasos.RectificativaYaHecha(A<DatosCursoACupon>._)).MustNotHaveHappened();
            A.CallTo(() => pasos.CrearPedidoCupon(A<DatosCursoACupon>._, A<CuponLeido>._, A<CalculoFacturaCupon>._, A<string>._)).MustNotHaveHappened();
            A.CallTo(() => pasos.Facturar("1", 940002, A<string>._)).MustHaveHappenedOnceExactly();
            CuponIntacto();
        }

        [TestMethod]
        public async Task Pasar_RetomandoSinRectificativaApuntada_AdoptaLaQueYaSeHizo()
        {
            datos = Datos(100m, new CursoACuponFila { InscripcionId = 7, Estado = EstadosCursoACupon.ERROR, Intentos = 1, FacturaCurso = "CV2600123" });
            datos.Correcciones.Add("RC2600010");
            A.CallTo(() => pasos.RectificativaYaHecha(A<DatosCursoACupon>._))
                .Returns(new RectificativaCursoACupon { Empresa = "1", Pedido = 940001, Factura = "RC2600010" });

            ResultadoCursoACuponDTO r = await Servicio().Pasar(7, false, ADMINISTRACION);

            Assert.AreEqual("RC2600010", r.Rectificativa.Numero);
            A.CallTo(() => pasos.HacerRectificativa(A<DatosCursoACupon>._, A<string>._)).MustNotHaveHappened();
            A.CallTo(() => pasos.CrearPedidoCupon(A<DatosCursoACupon>._, A<CuponLeido>._, A<CalculoFacturaCupon>._, A<string>._)).MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public async Task Pasar_RetomandoConLaRectificativaAMedias_409SinAbonarDosVeces()
        {
            datos = Datos(100m, new CursoACuponFila { InscripcionId = 7, Estado = EstadosCursoACupon.ERROR, Intentos = 1, FacturaCurso = "CV2600123" });
            A.CallTo(() => pasos.RectificativaYaHecha(A<DatosCursoACupon>._)).Returns((RectificativaCursoACupon)null);
            A.CallTo(() => pasos.PedidoRectificativaAMedias(A<DatosCursoACupon>._)).Returns(940001);

            NestoBusinessException ex = await Assert.ThrowsExceptionAsync<NestoBusinessException>(() => Servicio().Pasar(7, false, ADMINISTRACION));

            Assert.AreEqual(ReglasCursoACupon.ERROR_A_MEDIAS, ex.Context.ErrorCode);
            Assert.AreEqual(HttpStatusCode.Conflict, ex.StatusCode);
            StringAssert.Contains(ex.Message, "940001");
            A.CallTo(() => pasos.HacerRectificativa(A<DatosCursoACupon>._, A<string>._)).MustNotHaveHappened();
            A.CallTo(() => pasos.Soltar(7)).MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public async Task Pasar_SinEfectosQueLiquidar_HechoYAvisoAAdministracion()
        {
            A.CallTo(() => pasos.Liquidar(A<DatosCursoACupon>._, A<CursoACuponFila>._, A<string>._))
                .Returns(new LiquidacionCursoACuponResultado { Estado = LiquidacionCursoACupon.SIN_LIQUIDAR, Mensaje = "No se encuentra el efecto" });

            ResultadoCursoACuponDTO r = await Servicio().Pasar(7, false, ADMINISTRACION);

            Assert.AreEqual(EstadosCursoACupon.HECHO, r.Estado);
            Assert.AreEqual(LiquidacionCursoACupon.SIN_LIQUIDAR, r.Extracto.EstadoLiquidacion);
            StringAssert.Contains(r.Extracto.Texto, "Administración");
            A.CallTo(() => avisador.Avisar(A<string>.That.Contains("falta liquidar"), A<string>._)).MustHaveHappenedOnceExactly();
        }

        // ---------------- La lista de inscripciones ----------------

        [TestMethod]
        public void SePuede_FacturadaConCuponSinCorregirNiHacer()
        {
            var m = new MarcaCursoACupon { InscripcionId = 7, EstadoFacturacion = "Facturada", FacturaCurso = "CV2600123", TieneCupon = true };
            Assert.IsTrue(ReglasCursoACupon.SePuede(m));
            Assert.IsFalse(ReglasCursoACupon.SePuede(new MarcaCursoACupon { EstadoFacturacion = "Facturada", FacturaCurso = "CV2600123", TieneCupon = false }),
                "sin cupón (no reembolsable o gratuita), no");
            Assert.IsFalse(ReglasCursoACupon.SePuede(new MarcaCursoACupon { EstadoFacturacion = "Facturada", FacturaCurso = "CV2600123", TieneCupon = true, FacturaCorregida = true }));
            Assert.IsFalse(ReglasCursoACupon.SePuede(new MarcaCursoACupon { EstadoFacturacion = "Error", FacturaCurso = "CV2600123", TieneCupon = true }));
            var hecha = new MarcaCursoACupon { EstadoFacturacion = "Facturada", FacturaCurso = "CV2600123", TieneCupon = true, Estado = "Hecho" };
            Assert.IsFalse(ReglasCursoACupon.SePuede(hecha));
            Assert.IsTrue(ReglasCursoACupon.Hecho(hecha));
        }

        [TestMethod]
        public async Task Lista_MarcaLoHechoYElBotonSoloConPermiso()
        {
            var servicio = new ServicioInscripcionesEventos(A.Fake<NVEntities>(), () => HOY, () => A.Fake<IServicioPagos>())
            {
                MarcasCursoACupon = lector
            };
            A.CallTo(() => lector.LeerMarcas(A<IEnumerable<int>>._)).Returns(new Dictionary<int, MarcaCursoACupon>
            {
                [7] = new MarcaCursoACupon { InscripcionId = 7, EstadoFacturacion = "Facturada", FacturaCurso = "CV2600123", TieneCupon = true },
                [8] = new MarcaCursoACupon { InscripcionId = 8, EstadoFacturacion = "Facturada", FacturaCurso = "CV2600124", TieneCupon = true, Estado = "Hecho",
                    FacturaRectificativa = "RC2600010", FacturaCupon = "NV2617001" }
            });
            List<InscripcionEventoDTO> Lista() => new List<InscripcionEventoDTO>
            {
                new InscripcionEventoDTO { Id = 7, Facturacion = new FacturacionCursoDTO { Factura = "CV2600123" } },
                new InscripcionEventoDTO { Id = 8, Facturacion = new FacturacionCursoDTO { Factura = "CV2600124" } },
                new InscripcionEventoDTO { Id = 9 }
            };

            List<InscripcionEventoDTO> deAlmacen = Lista();
            await servicio.MarcarCursoACuponSinFallar(deAlmacen, ALMACEN);
            Assert.IsTrue(deAlmacen[0].PuedePasarCursoACupon);
            Assert.IsFalse(deAlmacen[0].CursoPasadoACupon);
            Assert.IsTrue(deAlmacen[1].CursoPasadoACupon);
            Assert.IsFalse(deAlmacen[1].PuedePasarCursoACupon);
            Assert.AreEqual("RC2600010", deAlmacen[1].FacturaRectificativaCursoACupon);
            Assert.AreEqual("NV2617001", deAlmacen[1].FacturaCuponCursoACupon);
            Assert.IsFalse(deAlmacen[2].PuedePasarCursoACupon);
            A.CallTo(() => lector.LeerMarcas(A<IEnumerable<int>>.That.Matches(ids => ids.OrderBy(i => i).SequenceEqual(new[] { 7, 8 })))).MustHaveHappened();

            List<InscripcionEventoDTO> deTienda = Lista();
            await servicio.MarcarCursoACuponSinFallar(deTienda, TIENDA);
            Assert.IsFalse(deTienda[0].PuedePasarCursoACupon, "sin permiso no sale el botón");
            Assert.IsTrue(deTienda[1].CursoPasadoACupon, "lo hecho lo ve cualquiera de la casa");
        }

        [TestMethod]
        public void SqlMarcas_TieneCupon_NoMiraElEstadoNiLaCaducidad()
        {
            string sql = LectorCursoACupon.SqlMarcas("7");
            StringAssert.Contains(sql, "AS TieneCupon");
            Assert.IsFalse(sql.Contains("Caducidad"), "el estado del cupón ya no oculta el botón (Carlos 02/12/26)");
            Assert.IsFalse(sql.Contains("'Usado'"));
        }

        [TestMethod]
        public async Task Lista_SiFallaLaLectura_SaleIgualSinMarcas()
        {
            var servicio = new ServicioInscripcionesEventos(A.Fake<NVEntities>(), () => HOY, () => A.Fake<IServicioPagos>())
            {
                MarcasCursoACupon = lector
            };
            A.CallTo(() => lector.LeerMarcas(A<IEnumerable<int>>._)).Throws(new InvalidOperationException("caída"));
            var lista = new List<InscripcionEventoDTO> { new InscripcionEventoDTO { Id = 7, Facturacion = new FacturacionCursoDTO { Factura = "CV2600123" } } };

            await servicio.MarcarCursoACuponSinFallar(lista, ADMINISTRACION);

            Assert.IsFalse(lista[0].PuedePasarCursoACupon);
            Assert.IsFalse(lista[0].CursoPasadoACupon);
        }

        // ---------------- El céntimo: se regulariza como redondeo (Carlos 02/12/26) ----------------

        private const string FRASE_99_99 = "La factura sale por 99,99 €: el céntimo de diferencia con el abono se regulariza como redondeo.";

        [TestMethod]
        public async Task Regularizacion_Ensayo100EurosAl21_ElCentimoSeRegularizaYElExtractoQuedaACero()
        {
            ResultadoCursoACuponDTO r = await Servicio().Pasar(7, true, ALMACEN);

            A.CallTo(pasos).MustNotHaveHappened();
            Assert.AreEqual(99.99m, r.FacturaCupon.Total, "la factura no se toca");
            Assert.AreEqual(0m, r.Extracto.QuedaPendiente);
            Assert.AreEqual(0.01m, r.Extracto.Regularizado);
            Assert.AreEqual("75900004", r.Extracto.CuentaRegularizacion, "a favor de la clienta: ingreso");
            Assert.IsNull(r.Extracto.AsientoRegularizacion);
            Assert.AreEqual(FRASE_99_99, r.Extracto.TextoRegularizacion);
            StringAssert.Contains(r.Mensaje, FRASE_99_99);
            StringAssert.Contains(r.Extracto.Texto, "El extracto queda a cero.");
        }

        [TestMethod]
        public async Task Regularizacion_Ensayo60EurosConRecargo_5999_SeRegulariza()
        {
            datos = Datos(60m);
            cupon = Cupon(60m, EstadosCupon.ACTIVO);
            A.CallTo(() => cupones.LeerPorcentajesIva(A<string>._, A<string>._, A<string>._))
                .Returns(new PorcentajesIvaCupon { Iva = 21, RecargoEquivalencia = 5.2m });

            ResultadoCursoACuponDTO r = await Servicio().Pasar(7, true, ALMACEN);

            Assert.AreEqual(59.99m, r.FacturaCupon.Total);
            Assert.AreEqual(0m, r.Extracto.QuedaPendiente);
            Assert.AreEqual(0.01m, r.Extracto.Regularizado);
            StringAssert.Contains(r.Mensaje, "La factura sale por 59,99 €: el céntimo de diferencia con el abono se regulariza como redondeo.");
        }

        [TestMethod]
        public async Task Regularizacion_50Euros_Cuadra_NoRegularizaNada()
        {
            datos = Datos(50m);
            cupon = Cupon(50m, EstadosCupon.ACTIVO);

            ResultadoCursoACuponDTO ensayo = await Servicio().Pasar(7, true, ALMACEN);
            Assert.AreEqual(0m, ensayo.Extracto.Regularizado);
            Assert.IsNull(ensayo.Extracto.TextoRegularizacion);
            Assert.IsNull(ensayo.Extracto.CuentaRegularizacion);
            Assert.IsFalse(ensayo.Mensaje.Contains("redondeo"));

            ResultadoCursoACuponDTO r = await Servicio().Pasar(7, false, ADMINISTRACION);
            Assert.AreEqual(0m, r.Extracto.Regularizado);
            Assert.AreEqual(0m, r.Extracto.QuedaPendiente);
            A.CallTo(() => pasos.Regularizar(A<DatosCursoACupon>._, A<CursoACuponFila>._, A<decimal>._, A<string>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task Regularizacion_DeVerdad100Euros_TrasLiquidarYAntesDeTerminar_ConRastro()
        {
            ResultadoCursoACuponDTO r = await Servicio().Pasar(7, false, ADMINISTRACION);

            A.CallTo(() => pasos.Liquidar(datos, A<CursoACuponFila>._, A<string>._)).MustHaveHappenedOnceExactly()
                .Then(A.CallTo(() => pasos.Regularizar(datos, A<CursoACuponFila>._, -0.01m, A<string>._)).MustHaveHappenedOnceExactly())
                .Then(A.CallTo(() => pasos.Terminar(A<CursoACuponFila>.That.Matches(f => f.Mensaje.StartsWith("Regularizado 0,01 € como redondeo")),
                    A<string>._, A<string>.That.Contains("\"Regularizacion\":{\"Importe\":0.01,\"Cuenta\":\"75900004\",\"Asiento\":777}"),
                    A<string>._)).MustHaveHappenedOnceExactly());
            Assert.AreEqual(EstadosCursoACupon.HECHO, r.Estado);
            Assert.AreEqual(99.99m, r.FacturaCupon.Total);
            Assert.AreEqual(0m, r.Extracto.QuedaPendiente);
            Assert.AreEqual(0.01m, r.Extracto.Regularizado);
            Assert.AreEqual(777, r.Extracto.AsientoRegularizacion);
            Assert.AreEqual("75900004", r.Extracto.CuentaRegularizacion);
            StringAssert.Contains(r.Extracto.TextoRegularizacion, "se ha regularizado como redondeo (asiento 777, cuenta 75900004)");
            A.CallTo(() => avisador.Avisar(A<string>._, A<string>._)).MustNotHaveHappened();
            CuponIntacto();
        }

        [TestMethod]
        public async Task Regularizacion_SiFallaElAsiento_HechoIgualConElCentimoEnElExtractoYAviso()
        {
            A.CallTo(() => pasos.Regularizar(A<DatosCursoACupon>._, A<CursoACuponFila>._, A<decimal>._, A<string>._))
                .Throws(new InvalidOperationException("prdContabilizar caído"));

            ResultadoCursoACuponDTO r = await Servicio().Pasar(7, false, ADMINISTRACION);

            Assert.AreEqual(EstadosCursoACupon.HECHO, r.Estado, "el céntimo nunca hace fallar el paso");
            Assert.AreEqual(-0.01m, r.Extracto.QuedaPendiente);
            Assert.AreEqual(0m, r.Extracto.Regularizado);
            StringAssert.Contains(r.Extracto.TextoRegularizacion, "No se ha podido regularizar");
            A.CallTo(() => avisador.Avisar(A<string>.That.Contains("regularizar el redondeo"), A<string>._)).MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public async Task Regularizacion_SinLiquidar_NoSeRegulariza()
        {
            A.CallTo(() => pasos.Liquidar(A<DatosCursoACupon>._, A<CursoACuponFila>._, A<string>._))
                .Returns(new LiquidacionCursoACuponResultado { Estado = LiquidacionCursoACupon.SIN_LIQUIDAR, Mensaje = "No se encuentra el efecto" });

            ResultadoCursoACuponDTO r = await Servicio().Pasar(7, false, ADMINISTRACION);

            A.CallTo(() => pasos.Regularizar(A<DatosCursoACupon>._, A<CursoACuponFila>._, A<decimal>._, A<string>._)).MustNotHaveHappened();
            Assert.AreEqual(-0.01m, r.Extracto.QuedaPendiente);
            Assert.AreEqual(0m, r.Extracto.Regularizado);
        }

        [TestMethod]
        public async Task Regularizacion_YaHecho_LeeLaRegularizacionDeLaFila()
        {
            datos = Datos(100m, new CursoACuponFila
            {
                InscripcionId = 7, Estado = EstadosCursoACupon.HECHO, FacturaCurso = "CV2600123", EmpresaRectificativa = "1", FacturaRectificativa = "RC2600010",
                EmpresaFacturaCupon = "1", PedidoCupon = 940002, FacturaCupon = "NV2617001", BaseCupon = 82.64m, IvaCupon = 17.35m, RecargoCupon = 0,
                TotalCupon = 99.99m, EstadoLiquidacion = LiquidacionCursoACupon.LIQUIDADA,
                Mensaje = ReglasCursoACupon.MensajeRegularizado(-0.01m, "75900004", 4321)
            });

            ResultadoCursoACuponDTO r = await Servicio().Pasar(7, false, ADMINISTRACION);

            Assert.IsTrue(r.YaHecho);
            Assert.AreEqual(0m, r.Extracto.QuedaPendiente);
            Assert.AreEqual(4321, r.Extracto.AsientoRegularizacion);
            A.CallTo(pasos).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task Regularizacion_AlRetomarYaRegularizada_NoSeRepite()
        {
            datos = Datos(100m, new CursoACuponFila
            {
                InscripcionId = 7, Estado = EstadosCursoACupon.ERROR, Intentos = 1, FacturaCurso = "CV2600123", EmpresaRectificativa = "1",
                PedidoRectificativa = 940001, FacturaRectificativa = "RC2600010", EmpresaFacturaCupon = "1", PedidoCupon = 940002, FacturaCupon = "NV2617001",
                BaseCupon = 82.64m, IvaCupon = 17.35m, RecargoCupon = 0, TotalCupon = 99.99m, EstadoLiquidacion = LiquidacionCursoACupon.LIQUIDADA,
                NumOrdenRectificativa = 11, NumOrdenFacturaCupon = 12, Mensaje = ReglasCursoACupon.MensajeRegularizado(-0.01m, "75900004", 4321)
            });
            datos.Correcciones.Add("RC2600010");

            ResultadoCursoACuponDTO r = await Servicio().Pasar(7, false, ADMINISTRACION);

            Assert.AreEqual(EstadosCursoACupon.HECHO, r.Estado);
            A.CallTo(() => pasos.Regularizar(A<DatosCursoACupon>._, A<CursoACuponFila>._, A<decimal>._, A<string>._)).MustNotHaveHappened();
            Assert.AreEqual(4321, r.Extracto.AsientoRegularizacion);
        }

        [TestMethod]
        public void Regularizacion_PorEncimaDeLaTolerancia_NoSeRegularizaYLoDice()
        {
            Assert.IsTrue(ReglasCursoACupon.SeRegulariza(100m, 99.99m));
            Assert.IsTrue(ReglasCursoACupon.SeRegulariza(100m, 100.05m));
            Assert.IsFalse(ReglasCursoACupon.SeRegulariza(100m, 100m));
            Assert.IsFalse(ReglasCursoACupon.SeRegulariza(100m, 99.90m));
            StringAssert.Contains(ReglasCursoACupon.TextoRegularizacion(100m, 99.90m), "supera la tolerancia de redondeo (0,05 €): no se regulariza");
            Assert.IsNull(ReglasCursoACupon.TextoRegularizacion(50m, 50m));
            Assert.AreEqual("La factura sale por 100,02 €: los 2 céntimos de diferencia con el abono se regularizan como redondeo.",
                ReglasCursoACupon.TextoRegularizacion(100m, 100.02m));
        }

        [TestMethod]
        public void Regularizacion_Lineas_CentimoAFavorDeLaClienta_DebeClienteContraHaber75900004()
        {
            var efecto = new EfectoPendienteCursoACupon
            {
                Empresa = "1  ", NumOrden = 11, Cliente = "33895", Contacto = "0", Documento = "RC2600010", Efecto = "1", ImportePdte = -0.01m,
                Delegacion = "REI", FormaVenta = "TIE", FormaPago = "TAR", Vendedor = "JE"
            };
            List<PreContabilidad> l = ReglasCursoACupon.LineasRegularizacion(efecto, "Redondeo", "Aida", HOY.Date, HOY);

            Assert.AreEqual(2, l.Count);
            PreContabilidad cliente = l[0], cuenta = l[1];
            Assert.AreEqual("33895", cliente.Nº_Cuenta);
            Assert.AreEqual(Constantes.Contabilidad.TiposCuenta.CLIENTE, cliente.TipoCuenta);
            Assert.AreEqual(0.01m, cliente.Debe);
            Assert.AreEqual(0m, cliente.Haber);
            Assert.AreEqual(11, cliente.Liquidado, "liquida el efecto de la rectificativa");
            Assert.AreEqual("RC2600010", cliente.Nº_Documento);
            Assert.AreEqual("75900004", cuenta.Nº_Cuenta);
            Assert.AreEqual(0.01m, cuenta.Haber);
            Assert.AreEqual(0m, cuenta.Debe);
            Assert.IsNull(cuenta.Liquidado);
            Assert.AreEqual(l.Sum(x => x.Debe), l.Sum(x => x.Haber), "el asiento cuadra");
            Assert.IsTrue(l.All(x => x.Diario == ReglasCursoACupon.DIARIO_REGULARIZACION && x.Empresa == "1" && x.Usuario == "Aida"));
        }

        [TestMethod]
        public void Regularizacion_Lineas_CentimoACobrar_HaberClienteContraDebe65900004()
        {
            var efecto = new EfectoPendienteCursoACupon { Empresa = "1", NumOrden = 12, Cliente = "33895", Contacto = "0", Documento = "NV2617001", ImportePdte = 0.01m };
            List<PreContabilidad> l = ReglasCursoACupon.LineasRegularizacion(efecto, "Redondeo", "Aida", HOY.Date, HOY);
            Assert.AreEqual(0.01m, l[0].Haber);
            Assert.AreEqual(12, l[0].Liquidado);
            Assert.AreEqual("65900004", l[1].Nº_Cuenta);
            Assert.AreEqual(0.01m, l[1].Debe);
        }

        [TestMethod]
        public void Regularizacion_AntesDeRegularizar_SoloSiElEfectoTieneJustoElCentimo()
        {
            var efecto = new EfectoPendienteCursoACupon { Documento = "RC2600010", ImportePdte = -0.01m };
            Assert.IsNull(ReglasCursoACupon.AntesDeRegularizar(efecto, -0.01m), "contabilizar");

            efecto.ImportePdte = 0m;
            RegularizacionCursoACupon ya = ReglasCursoACupon.AntesDeRegularizar(efecto, -0.01m);
            Assert.IsTrue(ya.Hecha, "ya no queda nada: no se contabiliza otra vez");
            Assert.IsNotNull(ReglasCursoACupon.LeerRegularizacion(ya.Mensaje));

            efecto.ImportePdte = -5m;
            Assert.IsFalse(ReglasCursoACupon.AntesDeRegularizar(efecto, -0.01m).Hecha);
            Assert.IsFalse(ReglasCursoACupon.AntesDeRegularizar(null, -0.01m).Hecha);
        }

        [TestMethod]
        public void Regularizacion_LaMarcaDeLaFilaSeLeeIgual()
        {
            RegularizacionCursoACupon r = ReglasCursoACupon.LeerRegularizacion(ReglasCursoACupon.MensajeRegularizado(-0.01m, "75900004", 4321));
            Assert.AreEqual(0.01m, r.Importe);
            Assert.AreEqual("75900004", r.Cuenta);
            Assert.AreEqual(4321, r.Asiento);
            Assert.IsNull(ReglasCursoACupon.LeerRegularizacion("Liquidadas; queda pendiente 0,01 € (céntimo del IVA)."));
            Assert.IsNull(ReglasCursoACupon.LeerRegularizacion(null));
        }
    }
}
