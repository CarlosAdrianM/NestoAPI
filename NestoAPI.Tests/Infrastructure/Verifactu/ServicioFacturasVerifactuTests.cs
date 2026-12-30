using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Infraestructure;
using NestoAPI.Infraestructure.Facturas;
using NestoAPI.Infraestructure.Verifactu;
using NestoAPI.Models;
using NestoAPI.Tests.Helpers;
using System;
using System.Collections.Generic;
using System.Data.Entity;
using System.Data.Entity.Infrastructure;
using System.Linq;
using System.Threading.Tasks;

namespace NestoAPI.Tests.Infrastructure.Verifactu
{
    /// <summary>
    /// Tests del envío best-effort a Verifactu tras crear la factura (issue #34).
    /// El envío nunca debe romper la facturación: si Verifacti falla, la factura
    /// sigue creada y el error queda logueado.
    /// </summary>
    [TestClass]
    public class ServicioFacturasVerifactuTests
    {
        private NVEntities db;
        private DbSet<CabFacturaVta> fakeFacturas;
        private DbSet<LinFacturaVtaRectificacion> fakeRectificaciones;
        private DbSet<ParametroIVA> fakeParametrosIva;
        private DbSet<VerifactuRegistro> fakeRegistros;
        private List<VerifactuRegistro> registrosInsertados;
        private IServicioVerifactu servicioVerifactu;
        private ILogService logService;

        [TestInitialize]
        public void Setup()
        {
            db = A.Fake<NVEntities>();
            fakeFacturas = A.Fake<DbSet<CabFacturaVta>>(o => o.Implements<IQueryable<CabFacturaVta>>().Implements<IDbAsyncEnumerable<CabFacturaVta>>());
            A.CallTo(() => db.CabsFacturasVtas).Returns(fakeFacturas);
            A.CallTo(() => fakeFacturas.Include(A<string>.Ignored)).Returns(fakeFacturas);
            // Issue #36: vinculaciones de rectificativas (vacías salvo que el test las configure)
            fakeRectificaciones = A.Fake<DbSet<LinFacturaVtaRectificacion>>(o => o.Implements<IQueryable<LinFacturaVtaRectificacion>>().Implements<IDbAsyncEnumerable<LinFacturaVtaRectificacion>>());
            A.CallTo(() => db.LinFacturaVtaRectificaciones).Returns(fakeRectificaciones);
            ConfigurarFakeDbSet(fakeRectificaciones, new List<LinFacturaVtaRectificacion>().AsQueryable());
            // Auto-curado #38 (20/08/26): el LIFO lee LinPedidoVtas cuando una rectificativa no
            // tiene vinculaciones; por defecto vacío (sin líneas negativas → no hay nada que
            // curar) salvo que el test configure el suyo.
            var fakeLineasDefecto = A.Fake<DbSet<LinPedidoVta>>(o => o.Implements<IQueryable<LinPedidoVta>>().Implements<IDbAsyncEnumerable<LinPedidoVta>>());
            A.CallTo(() => db.LinPedidoVtas).Returns(fakeLineasDefecto);
            ConfigurarFakeDbSet(fakeLineasDefecto, new List<LinPedidoVta>().AsQueryable());
            // NestoAPI#347: país por código de IVA (vacío salvo que el test lo configure)
            fakeParametrosIva = A.Fake<DbSet<ParametroIVA>>(o => o.Implements<IQueryable<ParametroIVA>>().Implements<IDbAsyncEnumerable<ParametroIVA>>());
            A.CallTo(() => db.ParametrosIVA).Returns(fakeParametrosIva);
            ConfigurarFakeDbSet(fakeParametrosIva, new List<ParametroIVA>().AsQueryable());
            // NestoAPI#347: auditoría de registros declarados
            registrosInsertados = new List<VerifactuRegistro>();
            fakeRegistros = A.Fake<DbSet<VerifactuRegistro>>();
            A.CallTo(() => db.VerifactuRegistros).Returns(fakeRegistros);
            _ = A.CallTo(() => fakeRegistros.Add(A<VerifactuRegistro>.Ignored))
                .Invokes((VerifactuRegistro r) => registrosInsertados.Add(r));
            // NestoAPI#385: la comprobación del duplicado benigno relee la factura sin tracking
            A.CallTo(() => fakeFacturas.AsNoTracking()).Returns(fakeFacturas);
            servicioVerifactu = A.Fake<IServicioVerifactu>();
            A.CallTo(() => servicioVerifactu.EstaHabilitado).Returns(true);
            logService = A.Fake<ILogService>();
            // NestoAPI#346: estado estático del deduplicador limpio entre tests
            DeduplicadorErroresVerifactu.Reset();
        }

        [TestCleanup]
        public void Cleanup()
        {
            // NestoAPI#346: que el lector de ELMAH falso de un test no se quede para las demás clases
            DeduplicadorErroresVerifactu.Reset();
        }

        private void ConfigurarFakeDbSet<T>(DbSet<T> fakeDbSet, IQueryable<T> data) where T : class
        {
            A.CallTo(() => ((IDbAsyncEnumerable<T>)fakeDbSet).GetAsyncEnumerator())
                .Returns(new TestDbAsyncEnumerator<T>(data.GetEnumerator()));
            A.CallTo(() => ((IQueryable<T>)fakeDbSet).Provider)
                .Returns(new TestDbAsyncQueryProvider<T>(data.Provider));
            A.CallTo(() => ((IQueryable<T>)fakeDbSet).Expression).Returns(data.Expression);
            A.CallTo(() => ((IQueryable<T>)fakeDbSet).ElementType).Returns(data.ElementType);
            A.CallTo(() => ((IQueryable<T>)fakeDbSet).GetEnumerator()).Returns(data.GetEnumerator());
        }

        private CabFacturaVta ConfigurarFactura(string serie = "NV", string numero = "NV2600123", string uuidYaEnviado = null)
        {
            var factura = new CabFacturaVta
            {
                Empresa = "1",
                Serie = serie,
                Número = numero,
                // El flujo real de CrearFactura envía la factura recién emitida (fecha de hoy);
                // el enrutado create/modify por antigüedad (#346) se testea aparte
                Fecha = DateTime.Today,
                CifNif = "12345678Z",
                NombreFiscal = "CLIENTE DE PRUEBA SL",
                VerifactuUUID = uuidYaEnviado,
                LinPedidoVtas = new List<LinPedidoVta>
                {
                    new LinPedidoVta { PorcentajeIVA = 21, PorcentajeRE = 0, Base_Imponible = 100.00M, ImporteIVA = 21.00M }
                }
            };
            ConfigurarFakeDbSet(fakeFacturas, new List<CabFacturaVta> { factura }.AsQueryable());
            return factura;
        }

        [TestMethod]
        public async Task EnviarFacturaAVerifactu_FacturaSerieNV_EnviaYPersisteLaRespuesta()
        {
            var factura = ConfigurarFactura();
            A.CallTo(() => servicioVerifactu.EnviarFacturaAsync(A<VerifactuFacturaRequest>.Ignored))
                .Returns(new VerifactuResponse
                {
                    Exitoso = true,
                    Uuid = "uuid-1",
                    Huella = "huella-1",
                    QrBase64 = "qr-1",
                    Url = "https://verifactu/qr-1",
                    Estado = "Correcto"
                });
            var servicio = new ServicioFacturas(db, servicioVerifactu, logService);

            await servicio.EnviarFacturaAVerifactu("1", "NV2600123");

            Assert.AreEqual("uuid-1", factura.VerifactuUUID);
            Assert.AreEqual("huella-1", factura.VerifactuHuella);
            Assert.AreEqual("qr-1", factura.VerifactuQR);
            Assert.AreEqual("https://verifactu/qr-1", factura.VerifactuURL);
            Assert.AreEqual("Correcto", factura.VerifactuEstado);
            A.CallTo(() => db.SaveChangesAsync()).MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public async Task EnviarFacturaAVerifactu_SerieNoRegistrada_NoEnvia()
        {
            _ = ConfigurarFactura(serie: "GB", numero: "GB2600123");
            var servicio = new ServicioFacturas(db, servicioVerifactu, logService);

            await servicio.EnviarFacturaAVerifactu("1", "GB2600123");

            A.CallTo(() => servicioVerifactu.EnviarFacturaAsync(A<VerifactuFacturaRequest>.Ignored)).MustNotHaveHappened();
            A.CallTo(() => db.SaveChangesAsync()).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task EnviarFacturaAVerifactu_ServicioDeshabilitado_NoEnvia()
        {
            _ = ConfigurarFactura();
            A.CallTo(() => servicioVerifactu.EstaHabilitado).Returns(false);
            var servicio = new ServicioFacturas(db, servicioVerifactu, logService);

            await servicio.EnviarFacturaAVerifactu("1", "NV2600123");

            A.CallTo(() => servicioVerifactu.EnviarFacturaAsync(A<VerifactuFacturaRequest>.Ignored)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task EnviarFacturaAVerifactu_SerieRectificativa_NoEnviaDesdeCrearFactura()
        {
            // Issue #36: en CrearFactura las vinculaciones aún no están guardadas (GestorCopiaPedidos
            // las guarda después y llama a EnviarRectificativaAVerifactu): desde aquí NO se envía.
            _ = ConfigurarFactura(serie: "RV", numero: "RV2600001");
            var servicio = new ServicioFacturas(db, servicioVerifactu, logService);

            await servicio.EnviarFacturaAVerifactu("1", "RV2600001");

            A.CallTo(() => servicioVerifactu.EnviarFacturaAsync(A<VerifactuFacturaRequest>.Ignored)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task EnviarRectificativaAVerifactu_ConVinculaciones_EnviaConLasFacturasOriginales()
        {
            // Issue #36: rectificativa por diferencias (importes en negativo) con las facturas
            // originales identificadas desde LinFacturaVtaRectificacion.
            var rectificativa = new CabFacturaVta
            {
                Empresa = "1",
                Serie = "RV",
                Número = "RV2600001",
                Fecha = DateTime.Today, // recién creada: va por create (#346)
                CifNif = "12345678Z",
                NombreFiscal = "CLIENTE DE PRUEBA SL",
                LinPedidoVtas = new List<LinPedidoVta>
                {
                    new LinPedidoVta { PorcentajeIVA = 21, PorcentajeRE = 0, Base_Imponible = -100.00M, ImporteIVA = -21.00M }
                }
            };
            var original = new CabFacturaVta
            {
                Empresa = "1",
                Serie = "NV",
                Número = "NV2600123 ",
                Fecha = new DateTime(2026, 6, 1),
                LinPedidoVtas = new List<LinPedidoVta>()
            };
            ConfigurarFakeDbSet(fakeFacturas, new List<CabFacturaVta> { rectificativa, original }.AsQueryable());
            // Dos líneas vinculadas a la MISMA factura original → una sola factura rectificada (Distinct)
            ConfigurarFakeDbSet(fakeRectificaciones, new List<LinFacturaVtaRectificacion>
            {
                new LinFacturaVtaRectificacion { Empresa = "1", NumeroFactura = "RV2600001", NumeroLinea = 1, FacturaOriginalNumero = "NV2600123", FacturaOriginalLinea = 5, CantidadRectificada = 1 },
                new LinFacturaVtaRectificacion { Empresa = "1", NumeroFactura = "RV2600001", NumeroLinea = 2, FacturaOriginalNumero = "NV2600123", FacturaOriginalLinea = 6, CantidadRectificada = 2 }
            }.AsQueryable());
            VerifactuFacturaRequest enviado = null;
            A.CallTo(() => servicioVerifactu.EnviarFacturaAsync(A<VerifactuFacturaRequest>.Ignored))
                .Invokes((VerifactuFacturaRequest r) => enviado = r)
                .Returns(new VerifactuResponse { Exitoso = true, Uuid = "uuid-rect", Estado = "Correcto" });
            var servicio = new ServicioFacturas(db, servicioVerifactu, logService);

            await servicio.EnviarRectificativaAVerifactu("1", "RV2600001");

            Assert.IsNotNull(enviado, "Debe enviar la rectificativa a Verifactu");
            Assert.AreEqual("R1", enviado.TipoFactura);
            Assert.AreEqual("I", enviado.TipoRectificacion);
            Assert.AreEqual(-121.00M, enviado.ImporteTotal);
            Assert.AreEqual(1, enviado.FacturasRectificadas.Count);
            Assert.AreEqual("NV", enviado.FacturasRectificadas[0].Serie);
            Assert.AreEqual("2600123", enviado.FacturasRectificadas[0].Numero);
            Assert.AreEqual(new DateTime(2026, 6, 1), enviado.FacturasRectificadas[0].FechaExpedicion);
            Assert.AreEqual("uuid-rect", rectificativa.VerifactuUUID);
            A.CallTo(() => db.SaveChangesAsync()).MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public async Task EnviarFacturaAVerifactu_SimplificadaPorEncimaDelLimiteLegal_AvisaPeroEnvia()
        {
            // #325: una simplificada (F2) de más de 400€ no puede documentarse como tal. No se
            // bloquea la facturación (la factura ya está emitida), pero tiene que saltar el aviso.
            var factura = ConfigurarFactura();
            factura.Nº_Cliente = "32624"; // Amazon -> F2
            factura.LinPedidoVtas = new List<LinPedidoVta>
            {
                new LinPedidoVta { PorcentajeIVA = 21, PorcentajeRE = 0, Base_Imponible = 500.00M, ImporteIVA = 105.00M }
            };
            A.CallTo(() => servicioVerifactu.EnviarFacturaAsync(A<VerifactuFacturaRequest>.Ignored))
                .Returns(new VerifactuResponse { Exitoso = true, Uuid = "uuid-f2" });
            var servicio = new ServicioFacturas(db, servicioVerifactu, logService);

            await servicio.EnviarFacturaAVerifactu("1", "NV2600123");

            A.CallTo(() => logService.LogError(A<string>.That.Contains("supera el límite legal"), A<Exception>.Ignored))
                .MustHaveHappenedOnceExactly();
            A.CallTo(() => servicioVerifactu.EnviarFacturaAsync(A<VerifactuFacturaRequest>.Ignored))
                .MustHaveHappenedOnceExactly();
            Assert.AreEqual("uuid-f2", factura.VerifactuUUID, "El aviso no impide registrar la factura");
        }

        [TestMethod]
        public async Task EnviarFacturaAVerifactu_SimplificadaDentroDelLimite_NoAvisa()
        {
            // El caso normal: los importes reales de estos clientes rondan los 33€ de media
            var factura = ConfigurarFactura();
            factura.Nº_Cliente = "32624";
            A.CallTo(() => servicioVerifactu.EnviarFacturaAsync(A<VerifactuFacturaRequest>.Ignored))
                .Returns(new VerifactuResponse { Exitoso = true, Uuid = "uuid-f2" });
            var servicio = new ServicioFacturas(db, servicioVerifactu, logService);

            await servicio.EnviarFacturaAVerifactu("1", "NV2600123");

            A.CallTo(() => logService.LogError(A<string>.That.Contains("límite legal"), A<Exception>.Ignored))
                .MustNotHaveHappened();
        }

        [TestMethod]
        public async Task VincularRectificativaPendiente_ConPendientes_VinculaBorraYEnvia()
        {
            // Issue #87: rectificativa copiada SIN facturar automáticamente; al facturar a mano,
            // las pendientes se convierten en LinFacturaVtaRectificacion, se borran y se envía.
            var rectificativa = new CabFacturaVta
            {
                Empresa = "1",
                Serie = "RV",
                Número = "RV2600001",
                Fecha = DateTime.Today, // recién facturada: va por create (#346)
                CifNif = "12345678Z",
                NombreFiscal = "CLIENTE DE PRUEBA SL",
                LinPedidoVtas = new List<LinPedidoVta>
                {
                    new LinPedidoVta { PorcentajeIVA = 21, PorcentajeRE = 0, Base_Imponible = -100.00M, ImporteIVA = -21.00M }
                }
            };
            var original = new CabFacturaVta { Empresa = "1", Serie = "NV", Número = "NV2600123", Fecha = new DateTime(2026, 6, 1), LinPedidoVtas = new List<LinPedidoVta>() };
            ConfigurarFakeDbSet(fakeFacturas, new List<CabFacturaVta> { rectificativa, original }.AsQueryable());
            // Las vinculaciones "ya guardadas" que verá EnviarRectificativaAVerifactu tras el SaveChanges
            ConfigurarFakeDbSet(fakeRectificaciones, new List<LinFacturaVtaRectificacion>
            {
                new LinFacturaVtaRectificacion { Empresa = "1", NumeroFactura = "RV2600001", NumeroLinea = 10, FacturaOriginalNumero = "NV2600123", FacturaOriginalLinea = 5, CantidadRectificada = 2 }
            }.AsQueryable());
            var fakeLineas = A.Fake<DbSet<LinPedidoVta>>(o => o.Implements<IQueryable<LinPedidoVta>>().Implements<IDbAsyncEnumerable<LinPedidoVta>>());
            A.CallTo(() => db.LinPedidoVtas).Returns(fakeLineas);
            ConfigurarFakeDbSet(fakeLineas, new List<LinPedidoVta>
            {
                new LinPedidoVta { Empresa = "1", Número = 900001, Nº_Orden = 10, Nº_Factura = "RV2600001 " }
            }.AsQueryable());
            var almacen = A.Fake<NestoAPI.Infraestructure.Rectificativas.IAlmacenRectificativasPendientes>();
            _ = A.CallTo(() => almacen.LeerPendientes("1", 900001)).Returns(new List<NestoAPI.Models.Rectificativas.RectificativaPendienteDTO>
            {
                new NestoAPI.Models.Rectificativas.RectificativaPendienteDTO { NumeroLinea = 10, FacturaOriginalNumero = "NV2600123", FacturaOriginalLinea = 5, CantidadRectificada = 2 }
            });
            var vinculadas = new List<LinFacturaVtaRectificacion>();
            _ = A.CallTo(() => fakeRectificaciones.Add(A<LinFacturaVtaRectificacion>.Ignored))
                .Invokes((LinFacturaVtaRectificacion fila) => vinculadas.Add(fila));
            VerifactuFacturaRequest enviado = null;
            _ = A.CallTo(() => servicioVerifactu.EnviarFacturaAsync(A<VerifactuFacturaRequest>.Ignored))
                .Invokes((VerifactuFacturaRequest r) => enviado = r)
                .Returns(new VerifactuResponse { Exitoso = true, Uuid = "uuid-manual" });
            var servicio = new ServicioFacturas(db, servicioVerifactu, logService, almacen);

            await servicio.VincularRectificativaPendiente("1", "RV2600001", 900001);

            Assert.AreEqual(1, vinculadas.Count, "Debe crear la vinculación en LinFacturaVtaRectificacion");
            Assert.AreEqual("NV2600123", vinculadas[0].FacturaOriginalNumero);
            Assert.AreEqual(10, vinculadas[0].NumeroLinea);
            A.CallTo(() => almacen.BorrarPendientes("1", 900001, A<List<int>>.That.Matches(l => l.Count == 1 && l[0] == 10)))
                .MustHaveHappenedOnceExactly();
            Assert.IsNotNull(enviado, "Con las vinculaciones en su sitio, la rectificativa debe enviarse a Verifactu");
            Assert.AreEqual("R1", enviado.TipoFactura);
        }

        [TestMethod]
        public async Task VincularRectificativaPendiente_SinPendientes_NoTocaNada()
        {
            // El caso masivo (facturas normales, rectificativas del flujo automático): ni consulta
            // líneas ni envía nada.
            _ = ConfigurarFactura();
            var almacen = A.Fake<NestoAPI.Infraestructure.Rectificativas.IAlmacenRectificativasPendientes>();
            _ = A.CallTo(() => almacen.LeerPendientes(A<string>.Ignored, A<int>.Ignored))
                .Returns(new List<NestoAPI.Models.Rectificativas.RectificativaPendienteDTO>());
            var servicio = new ServicioFacturas(db, servicioVerifactu, logService, almacen);

            await servicio.VincularRectificativaPendiente("1", "NV2600123", 900001);

            A.CallTo(() => servicioVerifactu.EnviarFacturaAsync(A<VerifactuFacturaRequest>.Ignored)).MustNotHaveHappened();
            A.CallTo(() => db.SaveChangesAsync()).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task VincularRectificativaPendiente_SiElAlmacenFalla_NoRompeLaFacturacion()
        {
            // Best-effort: un fallo aquí (tabla sin desplegar, BD...) jamás puede tumbar CrearFactura
            _ = ConfigurarFactura();
            var almacen = A.Fake<NestoAPI.Infraestructure.Rectificativas.IAlmacenRectificativasPendientes>();
            _ = A.CallTo(() => almacen.LeerPendientes(A<string>.Ignored, A<int>.Ignored)).Throws(new Exception("tabla no existe"));
            var servicio = new ServicioFacturas(db, servicioVerifactu, logService, almacen);

            await servicio.VincularRectificativaPendiente("1", "NV2600123", 900001); // no debe lanzar

            A.CallTo(() => logService.LogError(A<string>.That.Contains("900001"), A<Exception>.Ignored))
                .MustHaveHappenedOnceExactly();
        }

        // NestoAPI#385 (caso real NV2613897, 17/08/26 10:15): carrera entre el job horario y el
        // envío del flujo de facturación — ambos vieron la factura con UUID null y ambos hicieron
        // el alta; Verifacti rechazó la segunda con "Ya existe una factura con la misma serie,
        // numero y fecha_expedicion" y el error pisaba VerifactuUltimoError (incoherente con
        // Estado=Correcto) y ensuciaba ELMAH.

        [TestMethod]
        public async Task EnviarFacturaAVerifactu_DosEnviosConcurrentes_SoloUnoLlegaAVerifacti()
        {
            var factura = ConfigurarFactura();
            _ = A.CallTo(() => servicioVerifactu.EnviarFacturaAsync(A<VerifactuFacturaRequest>.Ignored))
                .ReturnsLazily(async call =>
                {
                    await Task.Delay(150); // ventana real: los dos emisores se solapan
                    return new VerifactuResponse { Exitoso = true, Uuid = "uuid-1", Estado = "Correcto" };
                });
            var servicio = new ServicioFacturas(db, servicioVerifactu, logService);

            Task<VerifactuResponse> envio1 = servicio.EnviarFacturaAVerifactu("1", "NV2600123");
            Task<VerifactuResponse> envio2 = servicio.EnviarFacturaAVerifactu("1", "NV2600123");
            _ = await Task.WhenAll(envio1, envio2);

            A.CallTo(() => servicioVerifactu.EnviarFacturaAsync(A<VerifactuFacturaRequest>.Ignored))
                .MustHaveHappenedOnceExactly();
            Assert.AreEqual("uuid-1", factura.VerifactuUUID);
        }

        [TestMethod]
        public async Task EnviarFacturaAVerifactu_YaExisteYOtroEmisorPersistioElUuid_EsBenigno()
        {
            // Otro emisor (p. ej. otro proceso) registró la factura mientras enviábamos: el
            // rechazo por duplicado no es un error — ni ELMAH ni pisar el rastro.
            var factura = ConfigurarFactura();
            _ = A.CallTo(() => servicioVerifactu.EnviarFacturaAsync(A<VerifactuFacturaRequest>.Ignored))
                .Invokes(() => factura.VerifactuUUID = "uuid-otro-emisor")
                .Returns(new VerifactuResponse
                {
                    Exitoso = false,
                    CodigoError = "400",
                    MensajeError = "Ya existe una factura con la misma serie, numero y fecha_expedicion."
                });
            var servicio = new ServicioFacturas(db, servicioVerifactu, logService);

            _ = await servicio.EnviarFacturaAVerifactu("1", "NV2600123");

            Assert.AreEqual("uuid-otro-emisor", factura.VerifactuUUID, "El UUID del emisor que ganó no se pisa");
            Assert.IsNull(factura.VerifactuUltimoError, "Duplicado benigno: sin rastro de error");
            A.CallTo(() => logService.LogError(A<string>.Ignored, A<Exception>.Ignored)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task EnviarFacturaAVerifactu_YaExisteSinUuidLocal_DejaMensajeAccionable()
        {
            // Huérfana real: un envío anterior registró la factura en Verifacti pero la respuesta
            // se perdió (timeout) y no tenemos UUID. Reintentar el alta cada hora con el mismo
            // rechazo no lleva a nada: el rastro debe decir cómo salir (recuperar el UUID).
            var factura = ConfigurarFactura();
            _ = A.CallTo(() => servicioVerifactu.EnviarFacturaAsync(A<VerifactuFacturaRequest>.Ignored))
                .Returns(new VerifactuResponse
                {
                    Exitoso = false,
                    CodigoError = "400",
                    MensajeError = "Ya existe una factura con la misma serie, numero y fecha_expedicion."
                });
            var servicio = new ServicioFacturas(db, servicioVerifactu, logService);

            _ = await servicio.EnviarFacturaAVerifactu("1", "NV2600123");

            StringAssert.Contains(factura.VerifactuUltimoError, "recuperar");
            A.CallTo(() => logService.LogError(A<string>.That.Contains("recuperar"), A<Exception>.Ignored))
                .MustHaveHappenedOnceExactly();
        }

        // Verifactu #38: rectificativa facturada A MANO (pedido negativo creado directamente en
        // una serie RV/RC, sin pasar por CopiarFactura): no hay metadata en RectificativaPendiente
        // ni vinculaciones — la búsqueda LIFO de #37 las genera, se guardan y se envía.

        private DbSet<LinPedidoVta> ConLineasPedido(params LinPedidoVta[] lineas)
        {
            var fakeLineas = A.Fake<DbSet<LinPedidoVta>>(o => o.Implements<IQueryable<LinPedidoVta>>().Implements<IDbAsyncEnumerable<LinPedidoVta>>());
            A.CallTo(() => db.LinPedidoVtas).Returns(fakeLineas);
            ConfigurarFakeDbSet(fakeLineas, lineas.AsQueryable());
            return fakeLineas;
        }

        [TestMethod]
        public async Task VincularRectificativaFacturadaAMano_SinVinculacionesPrevias_GeneraLifoGuardaYEnvia()
        {
            // RV2600001 con -3 uds de P1; el cliente compró 2 uds en la NV111 (reciente) y 5 en
            // la NV110 (antigua): el LIFO vincula 2 de NV111 + 1 de NV110 y la rectificativa
            // se declara con sus dos facturas rectificadas.
            var rectificativa = new CabFacturaVta
            {
                Empresa = "1",
                Serie = "RV",
                Número = "RV2600001",
                Fecha = DateTime.Today,
                CifNif = "12345678Z",
                NombreFiscal = "CLIENTE DE PRUEBA SL",
                LinPedidoVtas = new List<LinPedidoVta>
                {
                    new LinPedidoVta { PorcentajeIVA = 21, PorcentajeRE = 0, Base_Imponible = -100.00M, ImporteIVA = -21.00M }
                }
            };
            var originalReciente = new CabFacturaVta { Empresa = "1", Serie = "NV", Número = "NV111", Fecha = DateTime.Today.AddDays(-5), LinPedidoVtas = new List<LinPedidoVta>() };
            var originalAntigua = new CabFacturaVta { Empresa = "1", Serie = "NV", Número = "NV110", Fecha = DateTime.Today.AddDays(-30), LinPedidoVtas = new List<LinPedidoVta>() };
            ConfigurarFakeDbSet(fakeFacturas, new List<CabFacturaVta> { rectificativa, originalReciente, originalAntigua }.AsQueryable());
            _ = ConLineasPedido(
                new LinPedidoVta { Empresa = "1", Número = 900001, Nº_Orden = 1, Nº_Cliente = "C1", Producto = "P1", Cantidad = -3, Nº_Factura = "RV2600001" },
                new LinPedidoVta { Empresa = "1", Nº_Cliente = "C1", Producto = "P1", Cantidad = 2, Estado = Constantes.EstadosLineaVenta.FACTURA, Nº_Factura = "NV111", Nº_Orden = 5, Fecha_Factura = DateTime.Today.AddDays(-5) },
                new LinPedidoVta { Empresa = "1", Nº_Cliente = "C1", Producto = "P1", Cantidad = 5, Estado = Constantes.EstadosLineaVenta.FACTURA, Nº_Factura = "NV110", Nº_Orden = 3, Fecha_Factura = DateTime.Today.AddDays(-30) });
            // Las vinculaciones guardadas se reflejan en el set para que el envío las encuentre
            var vinculadas = new List<LinFacturaVtaRectificacion>();
            _ = A.CallTo(() => fakeRectificaciones.Add(A<LinFacturaVtaRectificacion>.Ignored))
                .Invokes((LinFacturaVtaRectificacion fila) =>
                {
                    vinculadas.Add(fila);
                    ConfigurarFakeDbSet(fakeRectificaciones, vinculadas.AsQueryable());
                });
            VerifactuFacturaRequest enviado = null;
            _ = A.CallTo(() => servicioVerifactu.EnviarFacturaAsync(A<VerifactuFacturaRequest>.Ignored))
                .Invokes((VerifactuFacturaRequest r) => enviado = r)
                .Returns(new VerifactuResponse { Exitoso = true, Uuid = "uuid-lifo" });
            var servicio = new ServicioFacturas(db, servicioVerifactu, logService);

            await servicio.VincularRectificativaFacturadaAMano("1", "RV2600001", "RV", "C1");

            Assert.AreEqual(2, vinculadas.Count, "Una vinculación por compra original (LIFO)");
            Assert.AreEqual("NV111", vinculadas[0].FacturaOriginalNumero);
            Assert.AreEqual(5, vinculadas[0].FacturaOriginalLinea);
            Assert.AreEqual(2M, vinculadas[0].CantidadRectificada);
            Assert.AreEqual("NV110", vinculadas[1].FacturaOriginalNumero);
            Assert.AreEqual(3, vinculadas[1].FacturaOriginalLinea);
            Assert.AreEqual(1M, vinculadas[1].CantidadRectificada);
            Assert.AreEqual(1, vinculadas[0].NumeroLinea, "La línea rectificativa de origen");
            A.CallTo(() => db.SaveChangesAsync()).MustHaveHappened();
            Assert.IsNotNull(enviado, "Con las vinculaciones ya guardadas, la rectificativa se declara");
            Assert.AreEqual("I", enviado.TipoRectificacion);
            Assert.AreEqual(2, enviado.FacturasRectificadas.Count);
        }

        [TestMethod]
        public async Task VincularRectificativaFacturadaAMano_AbonoDeRecogidaConFacturaOriginal_EsaFacturaVaPrimero()
        {
            // NestoAPI#760: el abono de la nota de recogida dice que devuelve la NV110 (la antigua): aunque el LIFO cogería
            // antes la NV111, la vinculación sale de la NV110; lo que no cabe en ella seguiría por el LIFO.
            var rectificativa = new CabFacturaVta
            {
                Empresa = "1", Serie = "RV", Número = "RV2600002", Fecha = DateTime.Today, CifNif = "12345678Z", NombreFiscal = "CLIENTE DE PRUEBA SL",
                LinPedidoVtas = new List<LinPedidoVta> { new LinPedidoVta { PorcentajeIVA = 21, PorcentajeRE = 0, Base_Imponible = -100.00M, ImporteIVA = -21.00M } }
            };
            var originalReciente = new CabFacturaVta { Empresa = "1", Serie = "NV", Número = "NV111", Fecha = DateTime.Today.AddDays(-5), LinPedidoVtas = new List<LinPedidoVta>() };
            var originalAntigua = new CabFacturaVta { Empresa = "1", Serie = "NV", Número = "NV110", Fecha = DateTime.Today.AddDays(-30), LinPedidoVtas = new List<LinPedidoVta>() };
            ConfigurarFakeDbSet(fakeFacturas, new List<CabFacturaVta> { rectificativa, originalReciente, originalAntigua }.AsQueryable());
            _ = ConLineasPedido(
                new LinPedidoVta { Empresa = "1", Número = 930800, Nº_Orden = 1, Nº_Cliente = "C1", Producto = "P1", Cantidad = -3, Nº_Factura = "RV2600002" },
                new LinPedidoVta { Empresa = "1", Nº_Cliente = "C1", Producto = "P1", Cantidad = 2, Estado = Constantes.EstadosLineaVenta.FACTURA, Nº_Factura = "NV111", Nº_Orden = 5, Fecha_Factura = DateTime.Today.AddDays(-5) },
                new LinPedidoVta { Empresa = "1", Nº_Cliente = "C1", Producto = "P1", Cantidad = 5, Estado = Constantes.EstadosLineaVenta.FACTURA, Nº_Factura = "NV110", Nº_Orden = 3, Fecha_Factura = DateTime.Today.AddDays(-30) });
            var vinculadas = new List<LinFacturaVtaRectificacion>();
            _ = A.CallTo(() => fakeRectificaciones.Add(A<LinFacturaVtaRectificacion>.Ignored))
                .Invokes((LinFacturaVtaRectificacion fila) =>
                {
                    vinculadas.Add(fila);
                    ConfigurarFakeDbSet(fakeRectificaciones, vinculadas.AsQueryable());
                });
            _ = A.CallTo(() => servicioVerifactu.EnviarFacturaAsync(A<VerifactuFacturaRequest>.Ignored))
                .Returns(new VerifactuResponse { Exitoso = true, Uuid = "uuid-recogida" });
            int? pedidoConsultado = null;
            var servicio = new ServicioFacturas(db, servicioVerifactu, logService)
            {
                FacturaOriginalDeAbono = (empresa, pedido) => { pedidoConsultado = pedido; return Task.FromResult("NV110"); }
            };

            await servicio.VincularRectificativaFacturadaAMano("1", "RV2600002", "RV", "C1", 930800);

            Assert.AreEqual(930800, pedidoConsultado);
            Assert.AreEqual(1, vinculadas.Count, "Las 3 caben en la factura original de la nota");
            Assert.AreEqual("NV110", vinculadas[0].FacturaOriginalNumero);
            Assert.AreEqual(3, vinculadas[0].FacturaOriginalLinea);
            Assert.AreEqual(3M, vinculadas[0].CantidadRectificada);
        }

        [TestMethod]
        public async Task EnviarRectificativaAVerifactu_SinVinculacionesPeroConLifoPosible_SeAutocuraYDeclara()
        {
            // Caso real RV2600001 (20/08/26): el guardado de las vinculaciones de la copia falló
            // (GRANT de LinFacturaVtaRectificacion) y la rectificativa quedó sin ellas. El
            // reintento del job NO debe rendirse: regenera las vinculaciones por el LIFO de #38
            // y la declara en la misma pasada.
            var rectificativa = new CabFacturaVta
            {
                Empresa = "1",
                Serie = "RV",
                Número = "RV2600001",
                Nº_Cliente = "32624", // el LIFO busca las compras originales por cliente
                Fecha = DateTime.Today,
                CifNif = "12345678Z",
                NombreFiscal = "CLIENTE DE PRUEBA SL",
                LinPedidoVtas = new List<LinPedidoVta>
                {
                    new LinPedidoVta { PorcentajeIVA = 21, PorcentajeRE = 0, Base_Imponible = -100.00M, ImporteIVA = -21.00M }
                }
            };
            var original = new CabFacturaVta { Empresa = "1", Serie = "NV", Número = "NV111", Fecha = DateTime.Today.AddDays(-5), LinPedidoVtas = new List<LinPedidoVta>() };
            ConfigurarFakeDbSet(fakeFacturas, new List<CabFacturaVta> { rectificativa, original }.AsQueryable());
            _ = ConLineasPedido(
                new LinPedidoVta { Empresa = "1", Número = 900001, Nº_Orden = 1, Nº_Cliente = "32624", Producto = "P1", Cantidad = -3, Nº_Factura = "RV2600001" },
                new LinPedidoVta { Empresa = "1", Nº_Cliente = "32624", Producto = "P1", Cantidad = 3, Estado = Constantes.EstadosLineaVenta.FACTURA, Nº_Factura = "NV111", Nº_Orden = 5, Fecha_Factura = DateTime.Today.AddDays(-5) });
            var vinculadas = new List<LinFacturaVtaRectificacion>();
            _ = A.CallTo(() => fakeRectificaciones.Add(A<LinFacturaVtaRectificacion>.Ignored))
                .Invokes((LinFacturaVtaRectificacion fila) =>
                {
                    vinculadas.Add(fila);
                    ConfigurarFakeDbSet(fakeRectificaciones, vinculadas.AsQueryable());
                });
            VerifactuFacturaRequest enviado = null;
            _ = A.CallTo(() => servicioVerifactu.EnviarFacturaAsync(A<VerifactuFacturaRequest>.Ignored))
                .Invokes((VerifactuFacturaRequest r) => enviado = r)
                .Returns(new VerifactuResponse { Exitoso = true, Uuid = "uuid-autocurado" });
            var servicio = new ServicioFacturas(db, servicioVerifactu, logService);

            VerifactuResponse respuesta = await servicio.EnviarRectificativaAVerifactu("1", "RV2600001");

            Assert.IsNotNull(respuesta, "Antes del auto-curado devolvía null y quedaba atascada para siempre");
            Assert.IsTrue(respuesta.Exitoso);
            Assert.AreEqual(1, vinculadas.Count, "Las vinculaciones se regeneran por LIFO");
            Assert.IsNotNull(enviado);
            Assert.AreEqual(1, enviado.FacturasRectificadas.Count);
            A.CallTo(() => logService.LogError(A<string>.That.Contains("no tiene"), A<Exception>.Ignored))
                .MustNotHaveHappened();
        }

        [TestMethod]
        public async Task GenerarVinculacionesLifo_EmpresaConPaddingDeLaBd_LaNormalizaAntesDeGuardar()
        {
            // ELMAH 20-21/08/26 (RV2600001): VerifactuJobsService llama con factura.Empresa tal
            // cual sale de la BD y CabFacturaVta.Empresa es char(3) -> "1  ".
            // LinFacturaVtaRectificacion.Empresa es char(1), asi que EF lanzaba
            // DbEntityValidationException (MaxLength) en CADA pasada del job: la rectificativa
            // se quedaba sin declarar y el auto-curado metia 2 errores por hora indefinidamente.
            _ = ConLineasPedido(
                new LinPedidoVta { Empresa = "1", Número = 900001, Nº_Orden = 1, Nº_Cliente = "32624", Producto = "P1", Cantidad = -3, Nº_Factura = "RV2600001" },
                new LinPedidoVta { Empresa = "1", Nº_Cliente = "32624", Producto = "P1", Cantidad = 3, Estado = Constantes.EstadosLineaVenta.FACTURA, Nº_Factura = "NV111", Nº_Orden = 5, Fecha_Factura = DateTime.Today.AddDays(-5) });
            var vinculadas = new List<LinFacturaVtaRectificacion>();
            _ = A.CallTo(() => fakeRectificaciones.Add(A<LinFacturaVtaRectificacion>.Ignored))
                .Invokes((LinFacturaVtaRectificacion fila) => vinculadas.Add(fila));
            var servicio = new ServicioFacturas(db, servicioVerifactu, logService);

            bool creadas = await servicio.GenerarVinculacionesLifo("1  ", "RV2600001 ", "32624 ");

            Assert.IsTrue(creadas, "Con el padding de la BD tambien tiene que encontrar las lineas");
            Assert.AreEqual(1, vinculadas.Count);
            Assert.AreEqual("1", vinculadas[0].Empresa, "Empresa char(1): sin Trim, EF rechaza la fila entera");
            Assert.AreEqual("RV2600001", vinculadas[0].NumeroFactura, "Coherente con el AnyAsync de idempotencia, que compara con Trim()");
        }

        [TestMethod]
        public async Task VincularRectificativaFacturadaAMano_SerieNoRectificativa_NoHaceNada()
        {
            // El caso masivo: facturas normales NV no pasan por aquí.
            _ = ConfigurarFactura();
            var servicio = new ServicioFacturas(db, servicioVerifactu, logService);

            await servicio.VincularRectificativaFacturadaAMano("1", "NV2600123", "NV", "C1");

            A.CallTo(() => fakeRectificaciones.Add(A<LinFacturaVtaRectificacion>.Ignored)).MustNotHaveHappened();
            A.CallTo(() => servicioVerifactu.EnviarFacturaAsync(A<VerifactuFacturaRequest>.Ignored)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task VincularRectificativaFacturadaAMano_ConVinculacionesPrevias_NoDuplica()
        {
            // Si la rectificativa ya tiene vinculaciones (CopiarFactura o RectificativaPendiente,
            // que son EXACTAS), el LIFO no debe pisarlas ni duplicarlas.
            _ = ConfigurarFactura(serie: "RV", numero: "RV2600001");
            ConfigurarFakeDbSet(fakeRectificaciones, new List<LinFacturaVtaRectificacion>
            {
                new LinFacturaVtaRectificacion { Empresa = "1", NumeroFactura = "RV2600001", NumeroLinea = 10, FacturaOriginalNumero = "NV2600123", FacturaOriginalLinea = 5, CantidadRectificada = 2 }
            }.AsQueryable());
            var servicio = new ServicioFacturas(db, servicioVerifactu, logService);

            await servicio.VincularRectificativaFacturadaAMano("1", "RV2600001", "RV", "C1");

            A.CallTo(() => fakeRectificaciones.Add(A<LinFacturaVtaRectificacion>.Ignored)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task VincularRectificativaFacturadaAMano_SinOrigenSuficiente_NoRompeYDejaRastro()
        {
            // El cliente no compró (o no queda cantidad por rectificar): el LIFO lanza, el motivo
            // queda en ELMAH y la factura sigue creada y reintentable. Jamás rompe CrearFactura.
            _ = ConfigurarFactura(serie: "RV", numero: "RV2600001");
            _ = ConLineasPedido(
                new LinPedidoVta { Empresa = "1", Número = 900001, Nº_Orden = 1, Nº_Cliente = "C1", Producto = "P1", Cantidad = -3, Nº_Factura = "RV2600001" });
            var servicio = new ServicioFacturas(db, servicioVerifactu, logService);

            await servicio.VincularRectificativaFacturadaAMano("1", "RV2600001", "RV", "C1"); // no debe lanzar

            A.CallTo(() => fakeRectificaciones.Add(A<LinFacturaVtaRectificacion>.Ignored)).MustNotHaveHappened();
            A.CallTo(() => logService.LogError(A<string>.That.Contains("RV2600001"), A<Exception>.Ignored))
                .MustHaveHappenedOnceExactly();
            A.CallTo(() => servicioVerifactu.EnviarFacturaAsync(A<VerifactuFacturaRequest>.Ignored)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task EnviarRectificativaAVerifactu_SinVinculaciones_NoEnviaYLoguea()
        {
            // Rectificativa creada fuera de CopiarFactura (alta manual, #38/#87): sin vinculaciones
            // no se puede identificar qué rectifica → no se envía (queda reintentable) y se loguea.
            _ = ConfigurarFactura(serie: "RV", numero: "RV2600001");
            var servicio = new ServicioFacturas(db, servicioVerifactu, logService);

            await servicio.EnviarRectificativaAVerifactu("1", "RV2600001");

            A.CallTo(() => servicioVerifactu.EnviarFacturaAsync(A<VerifactuFacturaRequest>.Ignored)).MustNotHaveHappened();
            A.CallTo(() => logService.LogError(A<string>.That.Contains("RV2600001"), A<Exception>.Ignored))
                .MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public async Task EnviarFacturaAVerifactu_YaEnviada_NoReenvia()
        {
            _ = ConfigurarFactura(uuidYaEnviado: "uuid-previo");
            var servicio = new ServicioFacturas(db, servicioVerifactu, logService);

            await servicio.EnviarFacturaAVerifactu("1", "NV2600123");

            A.CallTo(() => servicioVerifactu.EnviarFacturaAsync(A<VerifactuFacturaRequest>.Ignored)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task EnviarFacturaAVerifactu_RespuestaConError_NoLanzaNiPersisteYLoguea()
        {
            var factura = ConfigurarFactura();
            A.CallTo(() => servicioVerifactu.EnviarFacturaAsync(A<VerifactuFacturaRequest>.Ignored))
                .Returns(new VerifactuResponse
                {
                    Exitoso = false,
                    MensajeError = "NIF incorrecto",
                    CodigoError = "400"
                });
            var servicio = new ServicioFacturas(db, servicioVerifactu, logService);

            await servicio.EnviarFacturaAVerifactu("1", "NV2600123");

            Assert.IsNull(factura.VerifactuUUID);
            // NestoAPI#346: el fallo ya SÍ persiste (último error + registro de auditoría)
            StringAssert.Contains(factura.VerifactuUltimoError, "NIF incorrecto");
            Assert.IsNotNull(factura.VerifactuUltimoIntento);
            A.CallTo(() => db.SaveChangesAsync()).MustHaveHappened();
            A.CallTo(() => logService.LogError(A<string>.That.Contains("NV2600123"), A<Exception>.Ignored))
                .MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public async Task EnviarFacturaAVerifactu_ExcepcionInesperada_NoLanzaYLoguea()
        {
            _ = ConfigurarFactura();
            A.CallTo(() => servicioVerifactu.EnviarFacturaAsync(A<VerifactuFacturaRequest>.Ignored))
                .Throws(new HttpRequestExceptionParaTest("boom"));
            var servicio = new ServicioFacturas(db, servicioVerifactu, logService);

            await servicio.EnviarFacturaAVerifactu("1", "NV2600123"); // no debe lanzar

            A.CallTo(() => logService.LogError(A<string>.That.Contains("NV2600123"), A<Exception>.Ignored))
                .MustHaveHappenedOnceExactly();
        }

        private class HttpRequestExceptionParaTest : Exception
        {
            public HttpRequestExceptionParaTest(string mensaje) : base(mensaje) { }
        }

        #region Enrutado create/modify por antigüedad y deduplicación de ruido (#346)

        [TestMethod]
        public async Task EnviarFacturaAVerifactu_FacturaDeHaceDosDias_VaPorSubsanacionConRechazoPrevioX()
        {
            // #346: el create de Verifacti exige fecha actual (tolera ayer). Una factura más
            // antigua sin declarar (NIF corregido tarde, caída del proveedor) va por el camino
            // legal de la subsanación: PUT modify con rechazo_previo=X.
            var factura = ConfigurarFactura();
            factura.Fecha = DateTime.Today.AddDays(-2);
            A.CallTo(() => servicioVerifactu.ModificarFacturaAsync(A<VerifactuFacturaRequest>.Ignored, "X"))
                .Returns(new VerifactuResponse { Exitoso = true, Uuid = "uuid-subsanada" });
            var servicio = new ServicioFacturas(db, servicioVerifactu, logService);

            await servicio.EnviarFacturaAVerifactu("1", "NV2600123");

            A.CallTo(() => servicioVerifactu.EnviarFacturaAsync(A<VerifactuFacturaRequest>.Ignored)).MustNotHaveHappened();
            A.CallTo(() => servicioVerifactu.ModificarFacturaAsync(A<VerifactuFacturaRequest>.Ignored, "X"))
                .MustHaveHappenedOnceExactly();
            Assert.AreEqual("uuid-subsanada", factura.VerifactuUUID);
        }

        /// <summary>
        /// NV2620677 (30/12/26): la factura solo de suplidos ya no se queda retenida, tampoco la que tiene guardado el motivo antiguo (de hace
        /// días: va por la subsanación).
        /// </summary>
        [TestMethod]
        public async Task EnviarFacturaAVerifactu_SoloSuplidosRetenidaAntes_SeEnviaComoNoSujetaYQuedaRegistrada()
        {
            var factura = ConfigurarFactura();
            factura.Fecha = DateTime.Today.AddDays(-7);
            factura.VerifactuUltimoError = "Factura solo de suplidos: pendiente de decidir con el asesor cómo se registra en Verifactu.";
            factura.LinPedidoVtas = new List<LinPedidoVta>
            {
                new LinPedidoVta { TipoLinea = 2, Producto = "44000004", IVA = Constantes.Empresas.IVA_SUPLIDO, Bruto = 1027.54M, Base_Imponible = 1027.54M, Total = 1027.54M }
            };
            VerifactuFacturaRequest enviada = null;
            A.CallTo(() => servicioVerifactu.ModificarFacturaAsync(A<VerifactuFacturaRequest>.Ignored, "X"))
                .Invokes((VerifactuFacturaRequest r, string _) => enviada = r)
                .Returns(new VerifactuResponse { Exitoso = true, Uuid = "uuid-suplidos" });

            await new ServicioFacturas(db, servicioVerifactu, logService).EnviarFacturaAVerifactu("1", "NV2600123");

            Assert.AreEqual("uuid-suplidos", factura.VerifactuUUID);
            Assert.IsNull(factura.VerifactuUltimoError, "El motivo antiguo desaparece");
            Assert.AreEqual("N1", enviada.DesgloseIva.Single().CalificacionOperacion);
            Assert.AreEqual(1027.54M, enviada.ImporteTotal);
        }

        [TestMethod]
        public async Task EnviarFacturaAVerifactu_FacturaDeAyer_SigueYendoPorCreate()
        {
            // Tolerancia observada del create de Verifacti: acepta la fecha de ayer
            var factura = ConfigurarFactura();
            factura.Fecha = DateTime.Today.AddDays(-1);
            var servicio = new ServicioFacturas(db, servicioVerifactu, logService);

            await servicio.EnviarFacturaAVerifactu("1", "NV2600123");

            A.CallTo(() => servicioVerifactu.EnviarFacturaAsync(A<VerifactuFacturaRequest>.Ignored))
                .MustHaveHappenedOnceExactly();
            A.CallTo(() => servicioVerifactu.ModificarFacturaAsync(A<VerifactuFacturaRequest>.Ignored, A<string>.Ignored))
                .MustNotHaveHappened();
        }

        [TestMethod]
        public async Task EnviarFacturaAVerifactu_MismoErrorRepetido_SoloLogueaLaPrimeraVez()
        {
            // #346: el job reintenta cada hora; sin dedup, una factura atascada metía ~24 errores
            // idénticos al día en ELMAH y enmascaraba el resto
            _ = ConfigurarFactura();
            A.CallTo(() => servicioVerifactu.EnviarFacturaAsync(A<VerifactuFacturaRequest>.Ignored))
                .Returns(new VerifactuResponse { Exitoso = false, MensajeError = "NIF incorrecto", CodigoError = "400" });
            var servicio = new ServicioFacturas(db, servicioVerifactu, logService);

            await servicio.EnviarFacturaAVerifactu("1", "NV2600123");
            await servicio.EnviarFacturaAVerifactu("1", "NV2600123");
            await servicio.EnviarFacturaAVerifactu("1", "NV2600123");

            A.CallTo(() => logService.LogError(A<string>.That.Contains("NIF incorrecto"), A<Exception>.Ignored))
                .MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public async Task EnviarFacturaAVerifactu_ClienteConPasaporteMarcado_DeclaraConIdOtroSinNif()
        {
            // NestoAPI#339: identificación extranjera marcada → IDOtro (tipo L7 + país) y sin
            // nif: la AEAT no valida IDOtro contra el censo y el rechazo desaparece.
            var factura = ConfigurarFactura();
            factura.CifNif = "AB123456"; // el pasaporte vive en el campo NIF de la ficha
            var validacion = A.Fake<NestoAPI.Infraestructure.Clientes.IServicioValidacionNif>();
            _ = A.CallTo(() => validacion.ValidarPrincipal(A<string>.Ignored, A<string>.Ignored))
                .Returns(new NestoAPI.Infraestructure.Clientes.ResultadoValidacionNif
                {
                    Estado = NestoAPI.Infraestructure.Clientes.EstadoValidacionNif.Extranjero,
                    TipoIdentificacion = "03",
                    Pais = "MA"
                });
            VerifactuFacturaRequest enviado = null;
            _ = A.CallTo(() => servicioVerifactu.EnviarFacturaAsync(A<VerifactuFacturaRequest>.Ignored))
                .Invokes((VerifactuFacturaRequest r) => enviado = r)
                .Returns(new VerifactuResponse { Exitoso = true, Uuid = "uuid-pasaporte" });
            var servicio = new ServicioFacturas(db, servicioVerifactu, logService,
                almacenRectificativasPendientes: null, servicioValidacionNif: validacion);

            await servicio.EnviarFacturaAVerifactu("1", "NV2600123");

            Assert.IsNull(enviado.NifDestinatario, "Con IDOtro no puede viajar nif");
            Assert.IsNotNull(enviado.IdOtro);
            Assert.AreEqual("03", enviado.IdOtro.IdType);
            Assert.AreEqual("MA", enviado.IdOtro.CodigoPais);
            Assert.AreEqual("AB123456", enviado.IdOtro.Id);
        }

        // Verifactu #39 (Fase C, gate 20/08/26): un abono puro facturado por serie normal
        // saldría como F1 negativo sin vinculaciones. El gate en CrearFactura (único call site
        // de prdCrearFacturaVta) lo corrige automáticamente a la serie rectificativa asociada
        // (opción b del plan); la factura mixta es F1 lícita (art. 15.2 RD 1619/2012) y no se toca.

        private static LinPedidoVta Linea(decimal baseImponible, int estado = Constantes.EstadosLineaVenta.ALBARAN)
            => new LinPedidoVta { Base_Imponible = baseImponible, Estado = (short)estado };

        [TestMethod]
        public void EsAbonoPuro_TodasLasLineasPendientesNegativas_True()
        {
            Assert.IsTrue(ServicioFacturas.EsAbonoPuro(new[] { Linea(-50m), Linea(-9.95m) }));
        }

        [TestMethod]
        public void EsAbonoPuro_FacturaMixta_False()
        {
            // Devolución + venta nueva = F1 lícita aunque el total salga negativo
            Assert.IsFalse(ServicioFacturas.EsAbonoPuro(new[] { Linea(-50m), Linea(20m) }));
        }

        [TestMethod]
        public void EsAbonoPuro_SoloPositivasOSinLineas_False()
        {
            Assert.IsFalse(ServicioFacturas.EsAbonoPuro(new[] { Linea(50m) }));
            Assert.IsFalse(ServicioFacturas.EsAbonoPuro(new List<LinPedidoVta>()));
            Assert.IsFalse(ServicioFacturas.EsAbonoPuro(null));
        }

        [TestMethod]
        public void EsAbonoPuro_AnadirAPedidoOriginal_SoloCuentanLasPendientes()
        {
            // Flujo AnadirAPedidoOriginal: las líneas positivas originales ya están FACTURADAS;
            // las negativas nuevas pendientes son lo que se va a facturar ahora → abono puro.
            Assert.IsTrue(ServicioFacturas.EsAbonoPuro(new[]
            {
                Linea(100m, Constantes.EstadosLineaVenta.FACTURA),
                Linea(-30m)
            }));
        }

        [TestMethod]
        public void SerieRectificativaParaAbono_DecideSegunSerieYLineas()
        {
            var abono = new[] { Linea(-50m) };
            var mixta = new[] { Linea(-50m), Linea(20m) };

            Assert.AreEqual("RV", ServicioFacturas.SerieRectificativaParaAbono("NV", abono));
            Assert.AreEqual("RC", ServicioFacturas.SerieRectificativaParaAbono("CV ", abono), "Con padding de la BD");
            Assert.IsNull(ServicioFacturas.SerieRectificativaParaAbono("NV", mixta), "La mixta no se toca");
            Assert.IsNull(ServicioFacturas.SerieRectificativaParaAbono("RV", abono), "Ya es rectificativa");
            Assert.IsNull(ServicioFacturas.SerieRectificativaParaAbono("GB", abono), "GB no está en el registro Verifactu");
        }

        [TestMethod]
        public async Task EnviarFacturaAVerifactu_NoCensadoConNifBienFormado_DeclaraIdOtro07()
        {
            // NestoAPI#391: cliente español marcado NO CENSADO con un NIF bien formado que la
            // AEAT no tiene censado → IDOtro tipo 07 con país ES, sin nif.
            var factura = ConfigurarFactura();
            factura.CifNif = "12345678Z";
            var validacion = A.Fake<NestoAPI.Infraestructure.Clientes.IServicioValidacionNif>();
            _ = A.CallTo(() => validacion.ValidarPrincipal(A<string>.Ignored, A<string>.Ignored))
                .Returns(new NestoAPI.Infraestructure.Clientes.ResultadoValidacionNif
                {
                    Estado = NestoAPI.Infraestructure.Clientes.EstadoValidacionNif.Extranjero,
                    TipoIdentificacion = "07",
                    Pais = "ES"
                });
            VerifactuFacturaRequest enviado = null;
            _ = A.CallTo(() => servicioVerifactu.EnviarFacturaAsync(A<VerifactuFacturaRequest>.Ignored))
                .Invokes((VerifactuFacturaRequest r) => enviado = r)
                .Returns(new VerifactuResponse { Exitoso = true, Uuid = "uuid-07" });
            var servicio = new ServicioFacturas(db, servicioVerifactu, logService,
                almacenRectificativasPendientes: null, servicioValidacionNif: validacion);

            await servicio.EnviarFacturaAVerifactu("1", "NV2600123");

            Assert.IsNull(enviado.NifDestinatario, "Con IDOtro no puede viajar nif");
            Assert.AreEqual("07", enviado.IdOtro.IdType);
            Assert.AreEqual("ES", enviado.IdOtro.CodigoPais);
            Assert.AreEqual("12345678Z", enviado.IdOtro.Id);
        }

        [TestMethod]
        public async Task EnviarFacturaAVerifactu_NoCensadoConNifDeRelleno_SeExcluyeSinEnviar()
        {
            // Fallo 20/08/26 (cliente 9093 de Amparo, NV2613367/NV2613965): la AEAT exige que
            // el ID del tipo 07 tenga FORMATO de NIF. Con el relleno "1000000" el alta es
            // estructuralmente imposible: NO se envía y la factura se excluye del job (mismo
            // mecanismo que "sin datos fiscales"; corregir el NIF real la reabre) en vez de
            // fallar con "id_otro.id no tiene un formato válido" en cada pasada.
            var factura = ConfigurarFactura();
            factura.CifNif = "1000000";
            var validacion = A.Fake<NestoAPI.Infraestructure.Clientes.IServicioValidacionNif>();
            _ = A.CallTo(() => validacion.ValidarPrincipal(A<string>.Ignored, A<string>.Ignored))
                .Returns(new NestoAPI.Infraestructure.Clientes.ResultadoValidacionNif
                {
                    Estado = NestoAPI.Infraestructure.Clientes.EstadoValidacionNif.Extranjero,
                    TipoIdentificacion = "07",
                    Pais = "ES"
                });
            var servicio = new ServicioFacturas(db, servicioVerifactu, logService,
                almacenRectificativasPendientes: null, servicioValidacionNif: validacion);

            var respuesta = await servicio.EnviarFacturaAVerifactu("1", "NV2600123");

            Assert.IsNull(respuesta, "No hay nada que enviar: el alta se rechazaría siempre");
            A.CallTo(() => servicioVerifactu.EnviarFacturaAsync(A<VerifactuFacturaRequest>.Ignored))
                .MustNotHaveHappened();
            Assert.AreEqual(NestoAPI.Infraestructure.Verifactu.VerifactuJobsService.ESTADO_SIN_DATOS_FISCALES,
                factura.VerifactuEstado, "Excluida de los reintentos del job hasta corregir el NIF");
            // Fallo 20/08/26 (2º round): el error DEBE llevar el marcador de formato — es lo que
            // hace que el cliente siga saliendo en la ventana de NIF incorrectos (#363) para
            // poder meter el DNI real cuando se consiga.
            StringAssert.Contains(factura.VerifactuUltimoError,
                NestoAPI.Infraestructure.Clientes.ServicioValidacionNif.MARCADOR_ERROR_FORMATO_NIF);
        }

        [TestMethod]
        public async Task EnviarFacturaAVerifactu_NifDeRellenoMarcadaParaDeclararSimplificada_SeEnviaComoF2SinDestinatario()
        {
            // NestoAPI#392 (caso 9093): la misma factura del test anterior, marcada por administración como
            // simplificada, ya no se excluye: va como F2 sin NIF ni nombre (y sin IDOtro 07).
            var factura = ConfigurarFactura();
            factura.CifNif = "1000000";
            factura.VerifactuDeclararSimplificada = true;
            var validacion = A.Fake<NestoAPI.Infraestructure.Clientes.IServicioValidacionNif>();
            _ = A.CallTo(() => validacion.ValidarPrincipal(A<string>.Ignored, A<string>.Ignored))
                .Returns(new NestoAPI.Infraestructure.Clientes.ResultadoValidacionNif
                {
                    Estado = NestoAPI.Infraestructure.Clientes.EstadoValidacionNif.Extranjero,
                    TipoIdentificacion = "07",
                    Pais = "ES"
                });
            VerifactuFacturaRequest enviado = null;
            A.CallTo(() => servicioVerifactu.EnviarFacturaAsync(A<VerifactuFacturaRequest>.Ignored))
                .Invokes((VerifactuFacturaRequest r) => enviado = r)
                .Returns(new VerifactuResponse { Exitoso = true, Uuid = "uuid-f2", Estado = "Pendiente" });
            var servicio = new ServicioFacturas(db, servicioVerifactu, logService,
                almacenRectificativasPendientes: null, servicioValidacionNif: validacion);

            await servicio.EnviarFacturaAVerifactu("1", "NV2600123");

            Assert.IsNotNull(enviado, "Ya no se excluye: se declara");
            Assert.AreEqual("F2", enviado.TipoFactura);
            Assert.IsNull(enviado.NifDestinatario);
            Assert.IsNull(enviado.NombreDestinatario);
            Assert.IsNull(enviado.IdOtro);
            Assert.AreNotEqual(VerifactuJobsService.ESTADO_SIN_DATOS_FISCALES, factura.VerifactuEstado);
            Assert.AreEqual("uuid-f2", factura.VerifactuUUID);
        }

        [TestMethod]
        public async Task EnviarRectificativaAVerifactu_DeUnaFacturaMarcadaComoSimplificada_HeredaYSeEnviaComoR5()
        {
            // NestoAPI#392: la rectificativa no tiene la marca en su columna (se creó después de marcar la
            // original, o nadie se la puso): la hereda de la factura rectificada vía LinFacturaVtaRectificacion.
            var rectificativa = new CabFacturaVta
            {
                Empresa = "1",
                Serie = "RV",
                Número = "RV2600001",
                Fecha = DateTime.Today,
                CifNif = "1000000",
                NombreFiscal = "CLIENTE SIN NIF",
                LinPedidoVtas = new List<LinPedidoVta>
                {
                    new LinPedidoVta { PorcentajeIVA = 21, PorcentajeRE = 0, Base_Imponible = -100.00M, ImporteIVA = -21.00M }
                }
            };
            var original = new CabFacturaVta
            {
                Empresa = "1",
                Serie = "NV",
                Número = "NV2600123 ",
                Fecha = new DateTime(2026, 6, 1),
                VerifactuDeclararSimplificada = true,
                LinPedidoVtas = new List<LinPedidoVta>()
            };
            ConfigurarFakeDbSet(fakeFacturas, new List<CabFacturaVta> { rectificativa, original }.AsQueryable());
            ConfigurarFakeDbSet(fakeRectificaciones, new List<LinFacturaVtaRectificacion>
            {
                new LinFacturaVtaRectificacion { Empresa = "1", NumeroFactura = "RV2600001", NumeroLinea = 1, FacturaOriginalNumero = "NV2600123", FacturaOriginalLinea = 5, CantidadRectificada = 1 }
            }.AsQueryable());
            VerifactuFacturaRequest enviado = null;
            A.CallTo(() => servicioVerifactu.EnviarFacturaAsync(A<VerifactuFacturaRequest>.Ignored))
                .Invokes((VerifactuFacturaRequest r) => enviado = r)
                .Returns(new VerifactuResponse { Exitoso = true, Uuid = "uuid-r5", Estado = "Pendiente" });
            var servicio = new ServicioFacturas(db, servicioVerifactu, logService);

            await servicio.EnviarRectificativaAVerifactu("1", "RV2600001");

            Assert.IsNotNull(enviado);
            Assert.AreEqual("R5", enviado.TipoFactura);
            Assert.AreEqual("I", enviado.TipoRectificacion);
            Assert.IsNull(enviado.NifDestinatario);
            Assert.IsNull(enviado.NombreDestinatario);
            Assert.AreEqual("2600123", enviado.FacturasRectificadas.Single().Numero);
        }

        [TestMethod]
        public async Task EnviarFacturaAVerifactu_ClienteTipo02EnFacturaOss_DeclaraIdOtroTipo04()
        {
            // NestoAPI#375: la AEAT valida el tipo 02 (NIF-IVA) contra el censo VIES. Un cliente
            // OSS no está en VIES por definición (se le cobra el IVA de su país), así que con 02
            // el rechazo era estructural ("no se encuentra registrado en el censo VIES", ELMAH
            // 26-30/07). En factura OSS debe declararse con tipo 04 (doc. oficial del país).
            var factura = ConfigurarFactura();
            factura.CifNif = "IT06207160489";
            factura.IVA = "I22";
            factura.LinPedidoVtas = new List<LinPedidoVta>
            {
                new LinPedidoVta { PorcentajeIVA = 22, PorcentajeRE = 0, Base_Imponible = 100.00M, ImporteIVA = 22.00M }
            };
            ConfigurarFakeDbSet(fakeParametrosIva, new List<ParametroIVA>
            {
                new ParametroIVA { Empresa = "1", IVA_Producto = "G21", IVA_Cliente_Prov = "I22", Pais = "IT" }
            }.AsQueryable());
            var validacion = A.Fake<NestoAPI.Infraestructure.Clientes.IServicioValidacionNif>();
            _ = A.CallTo(() => validacion.ValidarPrincipal(A<string>.Ignored, A<string>.Ignored))
                .Returns(new NestoAPI.Infraestructure.Clientes.ResultadoValidacionNif
                {
                    Estado = NestoAPI.Infraestructure.Clientes.EstadoValidacionNif.Extranjero,
                    TipoIdentificacion = "02",
                    Pais = "IT"
                });
            VerifactuFacturaRequest enviado = null;
            _ = A.CallTo(() => servicioVerifactu.EnviarFacturaAsync(A<VerifactuFacturaRequest>.Ignored))
                .Invokes((VerifactuFacturaRequest r) => enviado = r)
                .Returns(new VerifactuResponse { Exitoso = true, Uuid = "uuid-oss-04" });
            var servicio = new ServicioFacturas(db, servicioVerifactu, logService,
                almacenRectificativasPendientes: null, servicioValidacionNif: validacion);

            await servicio.EnviarFacturaAVerifactu("1", "NV2600123");

            Assert.AreEqual("N2", enviado.DesgloseIva.Single().CalificacionOperacion, "La factura del test debe ser OSS");
            Assert.IsNull(enviado.NifDestinatario, "Con IDOtro no puede viajar nif");
            Assert.AreEqual("04", enviado.IdOtro.IdType, "En OSS el 02 se sustituye por 04 (sin validación VIES)");
            Assert.AreEqual("IT", enviado.IdOtro.CodigoPais);
            Assert.AreEqual("IT06207160489", enviado.IdOtro.Id);
        }

        [TestMethod]
        public async Task EnviarFacturaAVerifactu_ClienteTipo02EnFacturaNoOss_MantieneTipo02()
        {
            // NestoAPI#375: la exenta intracomunitaria (cliente SÍ en VIES, sin desglose OSS)
            // mantiene el NIF-IVA tipo 02 de siempre.
            var factura = ConfigurarFactura();
            factura.CifNif = "IT06207160489";
            var validacion = A.Fake<NestoAPI.Infraestructure.Clientes.IServicioValidacionNif>();
            _ = A.CallTo(() => validacion.ValidarPrincipal(A<string>.Ignored, A<string>.Ignored))
                .Returns(new NestoAPI.Infraestructure.Clientes.ResultadoValidacionNif
                {
                    Estado = NestoAPI.Infraestructure.Clientes.EstadoValidacionNif.Extranjero,
                    TipoIdentificacion = "02",
                    Pais = "IT"
                });
            VerifactuFacturaRequest enviado = null;
            _ = A.CallTo(() => servicioVerifactu.EnviarFacturaAsync(A<VerifactuFacturaRequest>.Ignored))
                .Invokes((VerifactuFacturaRequest r) => enviado = r)
                .Returns(new VerifactuResponse { Exitoso = true, Uuid = "uuid-intra-02" });
            var servicio = new ServicioFacturas(db, servicioVerifactu, logService,
                almacenRectificativasPendientes: null, servicioValidacionNif: validacion);

            await servicio.EnviarFacturaAVerifactu("1", "NV2600123");

            Assert.IsNull(enviado.DesgloseIva.Single().CalificacionOperacion, "La factura del test NO debe ser OSS");
            Assert.AreEqual("02", enviado.IdOtro.IdType, "Sin OSS se mantiene el NIF-IVA tipo 02");
        }

        // NestoAPI#599 (caso real NV2616366, cliente 41990 de Vila do Conde, 06/10/26): la ficha dice PT
        // y el NIF viene sin prefijo («311482473»). Se declaraba con IDOtro 02 pero con el número pelado
        // y Verifacti lo rechazaba («El IVA (311482473) no tiene un formato valido»): el NIF-IVA lleva
        // SIEMPRE el prefijo del país.
        private VerifactuFacturaRequest EnviarConValidacion(string cifNif,
            NestoAPI.Infraestructure.Clientes.ResultadoValidacionNif resultado)
        {
            var factura = ConfigurarFactura();
            factura.CifNif = cifNif;
            var validacion = A.Fake<NestoAPI.Infraestructure.Clientes.IServicioValidacionNif>();
            _ = A.CallTo(() => validacion.ValidarPrincipal(A<string>.Ignored, A<string>.Ignored)).Returns(resultado);
            VerifactuFacturaRequest enviado = null;
            _ = A.CallTo(() => servicioVerifactu.EnviarFacturaAsync(A<VerifactuFacturaRequest>.Ignored))
                .Invokes((VerifactuFacturaRequest r) => enviado = r)
                .Returns(new VerifactuResponse { Exitoso = true, Uuid = "uuid-599" });
            var servicio = new ServicioFacturas(db, servicioVerifactu, logService,
                almacenRectificativasPendientes: null, servicioValidacionNif: validacion);
            servicio.EnviarFacturaAVerifactu("1", "NV2600123").GetAwaiter().GetResult();
            return enviado;
        }

        private static NestoAPI.Infraestructure.Clientes.ResultadoValidacionNif Extranjero(string tipo, string pais)
            => new NestoAPI.Infraestructure.Clientes.ResultadoValidacionNif
            {
                Estado = NestoAPI.Infraestructure.Clientes.EstadoValidacionNif.Extranjero,
                TipoIdentificacion = tipo,
                Pais = pais
            };

        [TestMethod]
        public void EnviarFacturaAVerifactu_ClientePortugalConNifSinPrefijo_IdOtro02ConPrefijoPT()
        {
            // Lo que devuelve ServicioValidacionNif para una ficha con Pais = PT (#354)
            VerifactuFacturaRequest enviado = EnviarConValidacion("311482473", Extranjero("02", "PT"));

            Assert.IsTrue(string.IsNullOrEmpty(enviado.NifDestinatario), "Con IDOtro no puede viajar nif");
            Assert.IsNotNull(enviado.IdOtro);
            Assert.AreEqual("02", enviado.IdOtro.IdType);
            Assert.AreEqual("PT", enviado.IdOtro.CodigoPais);
            Assert.AreEqual("PT311482473", enviado.IdOtro.Id, "El NIF-IVA lleva el prefijo del país");
        }

        [TestMethod]
        public void EnviarFacturaAVerifactu_ClientePortugalConNifConPrefijo_NoDuplicaElPrefijo()
        {
            VerifactuFacturaRequest enviado = EnviarConValidacion("PT311482473", Extranjero("02", "PT"));

            Assert.IsTrue(string.IsNullOrEmpty(enviado.NifDestinatario));
            Assert.AreEqual("02", enviado.IdOtro.IdType);
            Assert.AreEqual("PT", enviado.IdOtro.CodigoPais);
            Assert.AreEqual("PT311482473", enviado.IdOtro.Id);
        }

        [TestMethod]
        public void EnviarFacturaAVerifactu_ClienteEspanol_SigueYendoConNif()
        {
            VerifactuFacturaRequest enviado = EnviarConValidacion("12345678Z",
                new NestoAPI.Infraestructure.Clientes.ResultadoValidacionNif
                {
                    Estado = NestoAPI.Infraestructure.Clientes.EstadoValidacionNif.Correcto
                });

            Assert.AreEqual("12345678Z", enviado.NifDestinatario);
            Assert.IsNull(enviado.IdOtro);
        }

        [TestMethod]
        public void EnviarFacturaAVerifactu_ClienteFueraDeLaUe_IdOtro04ConSuPais()
        {
            // #584: país de fuera de la UE con un documento que no es un NIF español → 04 automático
            VerifactuFacturaRequest enviado = EnviarConValidacion("AB123456", Extranjero("04", "MA"));

            Assert.IsTrue(string.IsNullOrEmpty(enviado.NifDestinatario));
            Assert.AreEqual("04", enviado.IdOtro.IdType);
            Assert.AreEqual("MA", enviado.IdOtro.CodigoPais);
            Assert.AreEqual("AB123456", enviado.IdOtro.Id, "Fuera de la UE no se añade prefijo");
        }

        [TestMethod]
        public void IdentificacionDestinatario_Tipo02QueNoPareceNifIva_PasaA04()
        {
            VerifactuIdOtro idOtro = IdentificacionDestinatarioVerifactu.Construir("02", "PT", "AB12C");

            Assert.AreEqual("04", idOtro.IdType);
            Assert.AreEqual("PT", idOtro.CodigoPais);
            Assert.AreEqual("AB12C", idOtro.Id);
        }

        [TestMethod]
        public void IdentificacionDestinatario_Tipo02_NormalizaSeparadoresYMinusculas()
        {
            VerifactuIdOtro idOtro = IdentificacionDestinatarioVerifactu.Construir("02", "pt ", " pt 311.482-473 ");

            Assert.AreEqual("02", idOtro.IdType);
            Assert.AreEqual("PT", idOtro.CodigoPais);
            Assert.AreEqual("PT311482473", idOtro.Id);
        }

        [TestMethod]
        public void IdentificacionDestinatario_Grecia_UsaElPrefijoEL()
        {
            Assert.AreEqual("EL123456789", IdentificacionDestinatarioVerifactu.Construir("02", "GR", "123456789").Id);
            Assert.AreEqual("EL123456789", IdentificacionDestinatarioVerifactu.Construir("02", "GR", "EL123456789").Id);
        }

        [TestMethod]
        public void IdentificacionDestinatario_PrefijoDeOtroPaisUe_MandaElPaisDelPrefijo()
        {
            VerifactuIdOtro idOtro = IdentificacionDestinatarioVerifactu.Construir("02", "PT", "FR12345678901");

            Assert.AreEqual("02", idOtro.IdType);
            Assert.AreEqual("FR", idOtro.CodigoPais, "El país del IDOtro 02 tiene que casar con el prefijo");
            Assert.AreEqual("FR12345678901", idOtro.Id);
        }

        [TestMethod]
        public void IdentificacionDestinatario_OtrosTipos_NoCambian()
        {
            VerifactuIdOtro noCensado = IdentificacionDestinatarioVerifactu.Construir("07", "ES", "12345678Z");
            Assert.AreEqual("07", noCensado.IdType);
            Assert.AreEqual("ES", noCensado.CodigoPais);
            Assert.AreEqual("12345678Z", noCensado.Id);

            VerifactuIdOtro ossItalia = IdentificacionDestinatarioVerifactu.Construir("04", "IT", "IT06207160489");
            Assert.AreEqual("04", ossItalia.IdType);
            Assert.AreEqual("IT06207160489", ossItalia.Id);
        }

        [TestMethod]
        public async Task EnviarFacturaAVerifactu_PaisPersistidoExtranjero_MandaSobreLaHeuristica()
        {
            // NestoAPI#347: G21 con 21% parece nacional, pero si ParámetrosIVA dice que el código
            // de la factura es de Bélgica, la factura entera es OSS (N2/17)
            var factura = ConfigurarFactura();
            factura.IVA = "B21";
            ConfigurarFakeDbSet(fakeParametrosIva, new List<ParametroIVA>
            {
                new ParametroIVA { Empresa = "1", IVA_Producto = "G21", IVA_Cliente_Prov = "B21", Pais = "BE" }
            }.AsQueryable());
            VerifactuFacturaRequest enviado = null;
            _ = A.CallTo(() => servicioVerifactu.EnviarFacturaAsync(A<VerifactuFacturaRequest>.Ignored))
                .Invokes((VerifactuFacturaRequest r) => enviado = r)
                .Returns(new VerifactuResponse { Exitoso = true, Uuid = "uuid-oss" });
            var servicio = new ServicioFacturas(db, servicioVerifactu, logService);

            await servicio.EnviarFacturaAVerifactu("1", "NV2600123");

            Assert.AreEqual("N2", enviado.DesgloseIva.Single().CalificacionOperacion);
            Assert.AreEqual("17", enviado.DesgloseIva.Single().ClaveRegimen);
        }

        [TestMethod]
        public async Task EnviarFacturaAVerifactu_PaisPersistidoEspanol_DesactivaLaHeuristicaDeCodigo()
        {
            // Un código raro que la lista blanca no reconoce, pero con Pais='ES' en BD → nacional
            var factura = ConfigurarFactura();
            factura.IVA = "ZZ9";
            ConfigurarFakeDbSet(fakeParametrosIva, new List<ParametroIVA>
            {
                new ParametroIVA { Empresa = "1", IVA_Producto = "G21", IVA_Cliente_Prov = "ZZ9", Pais = "ES" }
            }.AsQueryable());
            VerifactuFacturaRequest enviado = null;
            _ = A.CallTo(() => servicioVerifactu.EnviarFacturaAsync(A<VerifactuFacturaRequest>.Ignored))
                .Invokes((VerifactuFacturaRequest r) => enviado = r)
                .Returns(new VerifactuResponse { Exitoso = true, Uuid = "uuid-nac" });
            var servicio = new ServicioFacturas(db, servicioVerifactu, logService);

            await servicio.EnviarFacturaAVerifactu("1", "NV2600123");

            Assert.IsNull(enviado.DesgloseIva.Single().CalificacionOperacion);
            Assert.AreEqual(21M, enviado.DesgloseIva.Single().TipoIva);
        }

        [TestMethod]
        public async Task EnviarFacturaAVerifactu_CadaIntentoDejaRegistroDeAuditoria()
        {
            var factura = ConfigurarFactura();
            A.CallTo(() => servicioVerifactu.EnviarFacturaAsync(A<VerifactuFacturaRequest>.Ignored))
                .Returns(new VerifactuResponse { Exitoso = true, Uuid = "uuid-1", Estado = "Pendiente" });
            var servicio = new ServicioFacturas(db, servicioVerifactu, logService);

            await servicio.EnviarFacturaAVerifactu("1", "NV2600123");

            Assert.AreEqual(1, registrosInsertados.Count);
            var registro = registrosInsertados.Single();
            Assert.AreEqual("Alta", registro.TipoRegistro);
            Assert.IsNull(registro.RechazoPrevio);
            Assert.IsTrue(registro.Exitoso);
            Assert.AreEqual("uuid-1", registro.RespuestaUuid);
            StringAssert.Contains(registro.Payload, "2600123", "El payload serializado identifica la factura");
            Assert.IsNull(factura.VerifactuUltimoError, "El éxito limpia el último error");
        }

        [TestMethod]
        public async Task EnviarFacturaAVerifactu_SubsanacionFueraDePlazo_SeAuditaComoTal()
        {
            var factura = ConfigurarFactura();
            factura.Fecha = DateTime.Today.AddDays(-3);
            A.CallTo(() => servicioVerifactu.ModificarFacturaAsync(A<VerifactuFacturaRequest>.Ignored, "X"))
                .Returns(new VerifactuResponse { Exitoso = false, CodigoError = "400", MensajeError = "nombre obligatorio" });
            var servicio = new ServicioFacturas(db, servicioVerifactu, logService);

            await servicio.EnviarFacturaAVerifactu("1", "NV2600123");

            var registro = registrosInsertados.Single();
            Assert.AreEqual("Subsanacion", registro.TipoRegistro);
            Assert.AreEqual("X", registro.RechazoPrevio);
            Assert.IsFalse(registro.Exitoso);
            StringAssert.Contains(registro.RespuestaError, "nombre obligatorio");
        }

        [TestMethod]
        public async Task EnviarFacturaAVerifactu_ErrorDistinto_VuelveALoguear()
        {
            _ = ConfigurarFactura();
            A.CallTo(() => servicioVerifactu.EnviarFacturaAsync(A<VerifactuFacturaRequest>.Ignored))
                .Returns(new VerifactuResponse { Exitoso = false, MensajeError = "NIF incorrecto", CodigoError = "400" }).Once()
                .Then.Returns(new VerifactuResponse { Exitoso = false, MensajeError = "Verifacti caido", CodigoError = "500" });
            var servicio = new ServicioFacturas(db, servicioVerifactu, logService);

            await servicio.EnviarFacturaAVerifactu("1", "NV2600123");
            await servicio.EnviarFacturaAVerifactu("1", "NV2600123");

            A.CallTo(() => logService.LogError(A<string>.That.Contains("NIF incorrecto"), A<Exception>.Ignored))
                .MustHaveHappenedOnceExactly();
            A.CallTo(() => logService.LogError(A<string>.That.Contains("Verifacti caido"), A<Exception>.Ignored))
                .MustHaveHappenedOnceExactly();
        }

        #endregion

        #region NestoAPI#522: fallo técnico → pendiente por incidencia; reenvío con incidencia=S

        [TestMethod]
        public async Task EnviarFacturaAVerifactu_FalloTecnico_QuedaPendientePorIncidencia()
        {
            // Verifacti caído (5xx / timeout / sin conexión): el registro NO se ha tramitado. La
            // factura queda marcada para reenviarla con incidencia=S (art. 16.4 Orden HAC/1177/2024).
            var factura = ConfigurarFactura();
            A.CallTo(() => servicioVerifactu.EnviarFacturaAsync(A<VerifactuFacturaRequest>.Ignored))
                .Returns(new VerifactuResponse
                {
                    Exitoso = false,
                    CodigoError = "TIMEOUT",
                    MensajeError = "Timeout al conectar con Verifacti",
                    EsFalloTecnico = true
                });
            var servicio = new ServicioFacturas(db, servicioVerifactu, logService);

            await servicio.EnviarFacturaAVerifactu("1", "NV2600123");

            Assert.IsTrue(factura.VerifactuIncidencia == true, "Marcada como pendiente por incidencia");
            Assert.IsNull(factura.VerifactuUUID);
            StringAssert.Contains(factura.VerifactuUltimoError, "TIMEOUT");
            A.CallTo(() => db.SaveChangesAsync()).MustHaveHappened();
            A.CallTo(() => logService.LogError(A<string>.That.Contains("PENDIENTE POR INCIDENCIA"), A<Exception>.Ignored))
                .MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public async Task EnviarFacturaAVerifactu_RechazoDeDatos_NoEsIncidencia()
        {
            // Un 4xx (NIF, validación) es un rechazo de los DATOS: circuito de corrección de siempre
            var factura = ConfigurarFactura();
            A.CallTo(() => servicioVerifactu.EnviarFacturaAsync(A<VerifactuFacturaRequest>.Ignored))
                .Returns(new VerifactuResponse { Exitoso = false, CodigoError = "400", MensajeError = "NIF incorrecto" });
            var servicio = new ServicioFacturas(db, servicioVerifactu, logService);

            await servicio.EnviarFacturaAVerifactu("1", "NV2600123");

            Assert.IsFalse(factura.VerifactuIncidencia == true, "Un rechazo de datos no es una incidencia técnica");
            A.CallTo(() => logService.LogError(A<string>.That.Contains("PENDIENTE POR INCIDENCIA"), A<Exception>.Ignored))
                .MustNotHaveHappened();
        }

        [TestMethod]
        public async Task EnviarFacturaAVerifactu_AltaNormal_NoMandaIncidencia()
        {
            _ = ConfigurarFactura();
            VerifactuFacturaRequest enviado = null;
            A.CallTo(() => servicioVerifactu.EnviarFacturaAsync(A<VerifactuFacturaRequest>.Ignored))
                .Invokes((VerifactuFacturaRequest r) => enviado = r)
                .Returns(new VerifactuResponse { Exitoso = true, Uuid = "uuid-1" });
            var servicio = new ServicioFacturas(db, servicioVerifactu, logService);

            await servicio.EnviarFacturaAVerifactu("1", "NV2600123");

            Assert.IsNotNull(enviado);
            Assert.IsFalse(enviado.Incidencia);
        }

        [TestMethod]
        public async Task EnviarFacturaAVerifactu_PendientePorIncidenciaDelMismoDia_ReenviaConIncidencia()
        {
            // Se restablece el servicio el mismo día: create normal (fecha de expedición = hoy) con
            // incidencia = S. La marca se conserva como rastro de que se declaró con incidencia.
            var factura = ConfigurarFactura();
            factura.VerifactuIncidencia = true;
            factura.Fecha = DateTime.Today;
            VerifactuFacturaRequest enviado = null;
            A.CallTo(() => servicioVerifactu.EnviarFacturaAsync(A<VerifactuFacturaRequest>.Ignored))
                .Invokes((VerifactuFacturaRequest r) => enviado = r)
                .Returns(new VerifactuResponse { Exitoso = true, Uuid = "uuid-incidencia" });
            var servicio = new ServicioFacturas(db, servicioVerifactu, logService);

            await servicio.EnviarFacturaAVerifactu("1", "NV2600123");

            Assert.IsNotNull(enviado, "Se reenvía por create");
            Assert.IsTrue(enviado.Incidencia, "Con incidencia = S");
            A.CallTo(() => servicioVerifactu.ModificarFacturaAsync(A<VerifactuFacturaRequest>.Ignored, A<string>.Ignored))
                .MustNotHaveHappened();
            Assert.AreEqual("uuid-incidencia", factura.VerifactuUUID);
            Assert.IsTrue(factura.VerifactuIncidencia == true, "La marca se conserva: se declaró con incidencia");
            Assert.IsNull(factura.VerifactuUltimoError);
            var registro = registrosInsertados.Single();
            StringAssert.Contains(registro.Payload, "\"Incidencia\":true", "El payload auditado deja constancia");
        }

        [TestMethod]
        public async Task EnviarFacturaAVerifactu_PendientePorIncidenciaDeAyer_SeReenviaPorCreateConIncidencia()
        {
            // Respuesta de Verifacti (28/09/26): el alta que no se pudo enviar va por create (nunca por
            // modify), y su create admite la fecha de expedición del día anterior para estos casos.
            // La fecha de la factura se mantiene (decisión de Carlos, 24/09/26).
            var factura = ConfigurarFactura();
            factura.VerifactuIncidencia = true;
            factura.Fecha = DateTime.Today.AddDays(-1);
            VerifactuFacturaRequest enviado = null;
            A.CallTo(() => servicioVerifactu.EnviarFacturaAsync(A<VerifactuFacturaRequest>.Ignored))
                .Invokes((VerifactuFacturaRequest r) => enviado = r)
                .Returns(new VerifactuResponse { Exitoso = true, Uuid = "uuid-incidencia-ayer" });
            var servicio = new ServicioFacturas(db, servicioVerifactu, logService);

            await servicio.EnviarFacturaAVerifactu("1", "NV2600123");

            Assert.IsNotNull(enviado, "Se reenvía por create");
            Assert.IsTrue(enviado.Incidencia, "Con incidencia = S");
            A.CallTo(() => servicioVerifactu.ModificarFacturaAsync(A<VerifactuFacturaRequest>.Ignored, A<string>.Ignored))
                .MustNotHaveHappened();
            Assert.AreEqual("uuid-incidencia-ayer", factura.VerifactuUUID);
            Assert.AreEqual(DateTime.Today.AddDays(-1), factura.Fecha, "La fecha no se toca");
        }

        [TestMethod]
        public async Task EnviarFacturaAVerifactu_PendientePorIncidenciaDeHaceDosDias_TampocoVaPorModify()
        {
            // Sin incidencia, una factura de hace dos días va por modify con X (#346). Con incidencia
            // se espera a Verifacti: no se manda nada.
            var factura = ConfigurarFactura();
            factura.VerifactuIncidencia = true;
            factura.Fecha = DateTime.Today.AddDays(-2);
            var servicio = new ServicioFacturas(db, servicioVerifactu, logService);

            VerifactuResponse respuesta = await servicio.EnviarFacturaAVerifactu("1", "NV2600123");

            A.CallTo(() => servicioVerifactu.ModificarFacturaAsync(A<VerifactuFacturaRequest>.Ignored, A<string>.Ignored))
                .MustNotHaveHappened();
            A.CallTo(() => servicioVerifactu.EnviarFacturaAsync(A<VerifactuFacturaRequest>.Ignored)).MustNotHaveHappened();
            Assert.AreEqual(ServicioFacturas.CODIGO_INCIDENCIA_OTRO_DIA, respuesta.CodigoError);
        }

        [TestMethod]
        public async Task EnviarFacturaAVerifactu_FalloTecnicoRepetidoElMismoDia_SigueMarcadaYReintentable()
        {
            // Segunda caída durante el reenvío: sigue pendiente, sin UUID, y el siguiente intento
            // del job (horario) volverá a mandarla con incidencia = S.
            var factura = ConfigurarFactura();
            factura.VerifactuIncidencia = true;
            A.CallTo(() => servicioVerifactu.EnviarFacturaAsync(A<VerifactuFacturaRequest>.Ignored))
                .Returns(new VerifactuResponse { Exitoso = false, CodigoError = "503", MensajeError = "Error HTTP 503", EsFalloTecnico = true });
            var servicio = new ServicioFacturas(db, servicioVerifactu, logService);

            await servicio.EnviarFacturaAVerifactu("1", "NV2600123");

            Assert.IsTrue(factura.VerifactuIncidencia == true);
            Assert.IsNull(factura.VerifactuUUID);
            StringAssert.Contains(factura.VerifactuUltimoError, "503");
        }

        #endregion

        #region Subsanación a mano de una factura incorrecta en la AEAT (#522)

        [TestMethod]
        public async Task SubsanarFacturaRechazada_IncorrectaEnLaAeat_VaPorModifyConRechazoPrevioXYPersisteElNuevoRegistro()
        {
            // NestoAPI#522: declarada (con UUID) pero la AEAT la dio por incorrecta. Corregido el motivo,
            // administración la reenvía desde la ventana: subsanación con rechazo_previo = X, aunque sea de hoy.
            var factura = ConfigurarFactura(uuidYaEnviado: "uuid-rechazado");
            factura.VerifactuEstado = "Incorrecto";
            factura.VerifactuUltimoError = "AEAT (Incorrecto): NIF no identificado";
            A.CallTo(() => servicioVerifactu.ModificarFacturaAsync(A<VerifactuFacturaRequest>.Ignored, "X"))
                .Returns(new VerifactuResponse { Exitoso = true, Uuid = "uuid-subsanado", Estado = "Pendiente" });
            var servicio = new ServicioFacturas(db, servicioVerifactu, logService);

            VerifactuResponse respuesta = await servicio.SubsanarFacturaRechazadaEnVerifactu("1", "NV2600123");

            Assert.IsTrue(respuesta.Exitoso);
            A.CallTo(() => servicioVerifactu.EnviarFacturaAsync(A<VerifactuFacturaRequest>.Ignored)).MustNotHaveHappened();
            Assert.AreEqual("uuid-subsanado", factura.VerifactuUUID);
            Assert.AreEqual("Pendiente", factura.VerifactuEstado, "El job vuelve a consultar su estado");
            Assert.IsNull(factura.VerifactuUltimoError);
            var registro = registrosInsertados.Single();
            Assert.AreEqual("Subsanacion", registro.TipoRegistro);
            Assert.AreEqual("X", registro.RechazoPrevio);
        }

        [TestMethod]
        public async Task SubsanarFacturaRechazada_RegistradaYCorrecta_NoEnviaNada()
        {
            var factura = ConfigurarFactura(uuidYaEnviado: "uuid-1");
            factura.VerifactuEstado = "Correcto";
            var servicio = new ServicioFacturas(db, servicioVerifactu, logService);

            VerifactuResponse respuesta = await servicio.SubsanarFacturaRechazadaEnVerifactu("1", "NV2600123");

            Assert.IsNull(respuesta);
            A.CallTo(() => servicioVerifactu.ModificarFacturaAsync(A<VerifactuFacturaRequest>.Ignored, A<string>.Ignored)).MustNotHaveHappened();
            A.CallTo(() => servicioVerifactu.EnviarFacturaAsync(A<VerifactuFacturaRequest>.Ignored)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task EnviarFacturaAVerifactu_IncorrectaEnLaAeat_ElEnvioNormalSigueSiendoIdempotente()
        {
            // El job y la facturación nunca reenvían una factura con UUID: solo la ventana, a mano
            var factura = ConfigurarFactura(uuidYaEnviado: "uuid-rechazado");
            factura.VerifactuEstado = "Incorrecto";
            var servicio = new ServicioFacturas(db, servicioVerifactu, logService);

            Assert.IsNull(await servicio.EnviarFacturaAVerifactu("1", "NV2600123"));
            A.CallTo(() => servicioVerifactu.ModificarFacturaAsync(A<VerifactuFacturaRequest>.Ignored, A<string>.Ignored)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task SubsanarFacturaRechazada_ConMarcaDeIncidencia_NoLlevaIncidenciaNiSeBloqueaPorLaFecha()
        {
            // La marca de incidencia se conserva al registrar; la subsanación posterior no es el alta pendiente
            var factura = ConfigurarFactura(uuidYaEnviado: "uuid-rechazado");
            factura.VerifactuEstado = "Rechazado";
            factura.VerifactuIncidencia = true;
            factura.Fecha = DateTime.Today.AddDays(-5);
            VerifactuFacturaRequest enviado = null;
            A.CallTo(() => servicioVerifactu.ModificarFacturaAsync(A<VerifactuFacturaRequest>.Ignored, "X"))
                .Invokes((VerifactuFacturaRequest r, string _) => enviado = r)
                .Returns(new VerifactuResponse { Exitoso = true, Uuid = "uuid-subsanado", Estado = "Pendiente" });
            var servicio = new ServicioFacturas(db, servicioVerifactu, logService);

            VerifactuResponse respuesta = await servicio.SubsanarFacturaRechazadaEnVerifactu("1", "NV2600123");

            Assert.IsTrue(respuesta.Exitoso);
            Assert.IsFalse(enviado.Incidencia);
        }

        #endregion

        #region NestoAPI#346 (06/11/26): la deduplicación mira ELMAH de los últimos 7 días

        [TestMethod]
        public async Task EnviarFacturaAVerifactu_MismoErrorYaEnElmahEstaSemana_NoLoVuelveALoguear()
        {
            // Tras el reciclaje del pool la memoria está vacía, pero ELMAH ya tiene el aviso de ayer (CV2600692: NIF no censado)
            _ = ConfigurarFactura();
            A.CallTo(() => servicioVerifactu.EnviarFacturaAsync(A<VerifactuFacturaRequest>.Ignored))
                .Returns(new VerifactuResponse { Exitoso = false, MensajeError = "NIF no identificado en la AEAT", CodigoError = "1117" });
            var elmah = A.Fake<ILectorErroresElmah>();
            A.CallTo(() => elmah.HayErrorConMensajeDesde("Verifactu: error al enviar la factura NV2600123 (1117): NIF no identificado en la AEAT",
                A<DateTime>.Ignored)).Returns(true);
            DeduplicadorErroresVerifactu.UsarElmah(elmah);
            var servicio = new ServicioFacturas(db, servicioVerifactu, logService);

            _ = await servicio.EnviarFacturaAVerifactu("1", "NV2600123");

            A.CallTo(() => logService.LogError(A<string>.Ignored, A<Exception>.Ignored)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task EnviarRectificativaAVerifactu_SinVinculacionesYaEnElmah_NoLoVuelveALoguear()
        {
            _ = ConfigurarFactura(serie: "RV", numero: "RV2600129");
            var elmah = A.Fake<ILectorErroresElmah>();
            A.CallTo(() => elmah.HayErrorConMensajeDesde(A<string>.That.Contains("no tiene vinculaciones"), A<DateTime>.Ignored)).Returns(true);
            DeduplicadorErroresVerifactu.UsarElmah(elmah);
            var servicio = new ServicioFacturas(db, servicioVerifactu, logService);

            await servicio.EnviarRectificativaAVerifactu("1", "RV2600129");

            A.CallTo(() => logService.LogError(A<string>.Ignored, A<Exception>.Ignored)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task VincularRectificativaFacturadaAMano_SinOrigenSuficienteRepetido_SoloUnaVezEnElmah()
        {
            // «No se encontraron facturas suficientes para rectificar…»: antes se logueaba en cada llamada
            _ = ConfigurarFactura(serie: "RV", numero: "RV2600154");
            _ = ConLineasPedido(
                new LinPedidoVta { Empresa = "1", Número = 900001, Nº_Orden = 1, Nº_Cliente = "C1", Producto = "62400000", Cantidad = -1, Nº_Factura = "RV2600154" });
            var servicio = new ServicioFacturas(db, servicioVerifactu, logService);

            await servicio.VincularRectificativaFacturadaAMano("1", "RV2600154", "RV", "C1");
            await servicio.VincularRectificativaFacturadaAMano("1", "RV2600154", "RV", "C1");

            A.CallTo(() => logService.LogError(A<string>.That.Contains("RV2600154"), A<Exception>.Ignored)).MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public async Task VincularRectificativaFacturadaAMano_SinOrigenSuficienteYaEnElmah_NoLoVuelveALoguear()
        {
            _ = ConfigurarFactura(serie: "RV", numero: "RV2600155");
            _ = ConLineasPedido(
                new LinPedidoVta { Empresa = "1", Número = 900001, Nº_Orden = 1, Nº_Cliente = "C1", Producto = "62400000", Cantidad = -1, Nº_Factura = "RV2600155" });
            var elmah = A.Fake<ILectorErroresElmah>();
            A.CallTo(() => elmah.HayErrorConMensajeDesde(A<string>.That.Contains("No se encontraron facturas suficientes"), A<DateTime>.Ignored))
                .Returns(true);
            DeduplicadorErroresVerifactu.UsarElmah(elmah);
            var servicio = new ServicioFacturas(db, servicioVerifactu, logService);

            await servicio.VincularRectificativaFacturadaAMano("1", "RV2600155", "RV", "C1");

            A.CallTo(() => logService.LogError(A<string>.Ignored, A<Exception>.Ignored)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task VincularRectificativaFacturadaAMano_SinOrigenSuficienteYElmahFalla_LogueaComoHoy()
        {
            _ = ConfigurarFactura(serie: "RV", numero: "RV2600155");
            _ = ConLineasPedido(
                new LinPedidoVta { Empresa = "1", Número = 900001, Nº_Orden = 1, Nº_Cliente = "C1", Producto = "62400000", Cantidad = -1, Nº_Factura = "RV2600155" });
            var elmah = A.Fake<ILectorErroresElmah>();
            A.CallTo(() => elmah.HayErrorConMensajeDesde(A<string>.Ignored, A<DateTime>.Ignored)).Throws(new TimeoutException());
            DeduplicadorErroresVerifactu.UsarElmah(elmah);
            var servicio = new ServicioFacturas(db, servicioVerifactu, logService);

            await servicio.VincularRectificativaFacturadaAMano("1", "RV2600155", "RV", "C1");

            A.CallTo(() => logService.LogError(A<string>.That.Contains("RV2600155"), A<Exception>.Ignored)).MustHaveHappenedOnceExactly();
        }

        #endregion
    }
}
