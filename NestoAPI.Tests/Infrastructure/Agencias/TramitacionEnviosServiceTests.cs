using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Infraestructure.Agencias;
using NestoAPI.Infraestructure.Contabilidad;
using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace NestoAPI.Tests.Infrastructure.Agencias
{
    /// <summary>
    /// Nesto#340 (Agencias, slice A4.1) — PARIDAD DE CAMPOS con el cliente antes de migrar, según el
    /// protocolo de pies de plomo acordado el 20/08/26 tras los 3 sustos de A2.
    ///
    /// Estos tests fijan, campo a campo, el apunte de PreContabilidad que construía
    /// <c>AgenciaService.ContabilizarReembolso</c> en Nesto (VB.NET). Una sola diferencia aquí
    /// descuadra la contabilidad de reembolsos, y el error no aparecería hasta el cuadre de banco.
    /// </summary>
    [TestClass]
    public class TramitacionEnviosServiceTests
    {
        private static readonly DateTime HOY = new DateTime(2026, 8, 25);
        private const string USUARIO = "NUEVAVISION\\Alfredo";

        private static Empresa EmpresaConVarios() => new Empresa
        {
            Número = "1  ",
            FormaPagoEfectivo = "EFC",
            DelegaciónVarios = "ALG",
            FormaVentaVarios = "DIR"
        };

        private static EnviosAgencia EnvioConReembolso(decimal reembolso = 121.50M) => new EnviosAgencia
        {
            Numero = 247975,
            Empresa = "1  ",
            Cliente = "15191     ",
            Contacto = "0  ",
            Pedido = 922175,
            Vendedor = "NV ",
            Reembolso = reembolso,
            Empresa1 = EmpresaConVarios(),
            AgenciasTransporte = new AgenciaTransporte { Numero = 12, Nombre = "Innovatrans", CuentaReembolsos = "5720000001 " }
        };

        private static ExtractoCliente MovimientoPendiente(decimal importePdte, DateTime? fecha = null, int orden = 5001) =>
            new ExtractoCliente
            {
                Nº_Orden = orden,
                Nº_Documento = "NV2612946",
                Delegación = "ALC",
                FormaVenta = "TEL",
                Ruta = "00 ",
                Efecto = "1",
                ImportePdte = importePdte,
                Fecha = fecha ?? HOY
            };

        [TestMethod]
        public void ConstruirApunteReembolso_SinMovimientoALiquidar_CalcaLosCamposDelCliente()
        {
            EnviosAgencia envio = EnvioConReembolso();

            PreContabilidad linea = TramitacionEnviosService.ConstruirApunteReembolso(envio, null, HOY, USUARIO);

            Assert.AreEqual("1", linea.Empresa, "La empresa va trimeada");
            Assert.AreEqual("_Reembolso", linea.Diario);
            Assert.AreEqual("3", linea.TipoApunte, "Pago");
            Assert.AreEqual("2", linea.TipoCuenta, "Cliente");
            Assert.AreEqual("15191", linea.Nº_Cuenta);
            Assert.AreEqual("0", linea.Contacto);
            Assert.AreEqual(HOY, linea.Fecha);
            Assert.AreEqual(HOY, linea.FechaVto);
            Assert.AreEqual(121.50M, linea.Haber);
            Assert.AreEqual(0M, linea.Debe);
            Assert.AreEqual("5720000001", linea.Contrapartida, "La cuenta de reembolsos va trimeada");
            Assert.IsFalse(linea.Asiento_Automático);
            Assert.AreEqual("EFC", linea.FormaPago, "La forma de pago en efectivo de la empresa");
            Assert.AreEqual("NV ", linea.Vendedor, "El vendedor va SIN trimear, como en el cliente");
            // Sin movimiento que liquidar: el pago va contra el pedido, con los datos "varios".
            Assert.AreEqual("922175", linea.Nº_Documento);
            Assert.AreEqual("ALG", linea.Delegación);
            Assert.AreEqual("DIR", linea.FormaVenta);
            Assert.IsNull(linea.Liquidado);
            Assert.IsNull(linea.Ruta);
            Assert.IsNull(linea.Efecto);
        }

        /// <summary>
        /// Regresión del 31/08/2026, primer día del piloto de tramitación por API: el apunte se
        /// construía SIN Usuario. `PreContabilidad.Usuario` es NOT NULL con DEFAULT suser_sname(),
        /// y desde Nesto viejo lo rellenaba SQL Server; por la API, EF6 valida ANTES de enviar, ve
        /// el campo obligatorio vacío y lanza "El campo Usuario es obligatorio". La sentencia no
        /// llegaba nunca al servidor, así que el DEFAULT no tenía ocasión de actuar.
        ///
        /// Resultado en producción: la agencia aceptaba el envío (ASM devolvía OK) pero el
        /// reembolso no se contabilizaba y el envío se quedaba ABIERTO. Tres envíos de Alfredo,
        /// los tres únicos con reembolso de las 44 tramitaciones de aquel día.
        /// </summary>
        [TestMethod]
        public void ConstruirApunteReembolso_LlevaSiempreUsuario_PorqueEFValidaAntesDeQueActueElDefault()
        {
            PreContabilidad linea = TramitacionEnviosService.ConstruirApunteReembolso(
                EnvioConReembolso(), null, HOY, USUARIO);

            Assert.AreEqual(USUARIO, linea.Usuario,
                "Sin Usuario, EF rechaza el apunte y el envio se queda abierto con la agencia ya avisada");

            // La misma trampa, y la que salio DESPUES de arreglar la primera: sin fecha, EF manda
            // 01/01/0001 y SQL Server no puede convertir ese datetime2 a datetime (minimo 1753).
            Assert.AreNotEqual(default(DateTime), linea.Fecha_Modificación,
                "Sin Fecha Modificacion, SQL Server rechaza el apunte por fecha fuera de intervalo");
        }

        [TestMethod]
        public void ConstruirApunteReembolso_ConMovimientoALiquidar_TomaSusDatosYNoLosDeVarios()
        {
            EnviosAgencia envio = EnvioConReembolso();
            ExtractoCliente movimiento = MovimientoPendiente(121.50M);

            PreContabilidad linea = TramitacionEnviosService.ConstruirApunteReembolso(envio, movimiento, HOY, USUARIO);

            Assert.AreEqual("NV2612946", linea.Nº_Documento, "El documento es el del movimiento, no el pedido");
            Assert.AreEqual(5001, linea.Liquidado);
            Assert.AreEqual("ALC", linea.Delegación, "La delegación es la del movimiento, no la de varios");
            Assert.AreEqual("TEL", linea.FormaVenta);
            Assert.AreEqual("00 ", linea.Ruta);
            Assert.AreEqual("1", linea.Efecto);
        }

        [TestMethod]
        public void GenerarConcepto_ComponeElTextoDelCliente()
        {
            PreContabilidad linea = TramitacionEnviosService.ConstruirApunteReembolso(EnvioConReembolso(), null, HOY, USUARIO);

            Assert.AreEqual("S/Pago pedido 922175 a Innovatrans c/15191", linea.Concepto);
        }

        [TestMethod]
        public void GenerarConcepto_TextoLargo_SeRecortaA50()
        {
            // La columna Concepto admite 50: el cliente hacía Left(..., 50) y aquí hay que hacer lo
            // mismo o el apunte revienta al guardar.
            EnviosAgencia envio = EnvioConReembolso();
            envio.AgenciasTransporte.Nombre = "Agencia con un nombre larguísimo de transportes urgentes";

            string concepto = TramitacionEnviosService.GenerarConcepto(envio);

            Assert.AreEqual(50, concepto.Length);
            StringAssert.StartsWith(concepto, "S/Pago pedido 922175 a Agencia con un nombre");
        }

        // ===== Carlos 09/11/26: en el reparto propio, el concepto lleva el nombre del repartidor que cobra =====

        private static EnviosAgencia EnvioRepartoPropio()
        {
            EnviosAgencia envio = EnvioConReembolso();
            envio.Agencia = Constantes.Agencias.AGENCIA_REPARTO_PROPIO;
            envio.AgenciasTransporte = new AgenciaTransporte { Numero = 14, Nombre = "Reparto propio", CuentaReembolsos = null };
            return envio;
        }

        [TestMethod]
        public void GenerarConcepto_RepartoPropio_LlevaElNombreDelRepartidorSinDominio()
        {
            string concepto = TramitacionEnviosService.GenerarConcepto(EnvioRepartoPropio(), @"NUEVAVISION\Miguel");

            Assert.AreEqual("S/Pago pedido 922175 a Miguel c/15191", concepto);
        }

        [TestMethod]
        public void GenerarConcepto_RepartoPropioSinRepartidor_ElNombreDeLaAgencia()
        {
            Assert.AreEqual("S/Pago pedido 922175 a Reparto propio c/15191", TramitacionEnviosService.GenerarConcepto(EnvioRepartoPropio(), null));
            Assert.AreEqual("S/Pago pedido 922175 a Reparto propio c/15191", TramitacionEnviosService.GenerarConcepto(EnvioRepartoPropio(), "  "));
        }

        [TestMethod]
        public void GenerarConcepto_RepartoPropioSinRepartidorNiNombreDeAgencia_RepartoPropio()
        {
            EnviosAgencia envio = EnvioRepartoPropio();
            envio.AgenciasTransporte = null;

            Assert.AreEqual("S/Pago pedido 922175 a Reparto propio c/15191", TramitacionEnviosService.GenerarConcepto(envio, null));
        }

        [TestMethod]
        public void GenerarConcepto_OtraAgenciaConUsuario_SigueConElNombreDeLaAgencia()
        {
            Assert.AreEqual("S/Pago pedido 922175 a Innovatrans c/15191", TramitacionEnviosService.GenerarConcepto(EnvioConReembolso(), USUARIO));
        }

        [TestMethod]
        public void GenerarConcepto_RepartoPropioConNombreLargo_SeRecortaA50()
        {
            string concepto = TramitacionEnviosService.GenerarConcepto(EnvioRepartoPropio(), @"NUEVAVISION\RepartidorConUnNombreLarguisimoDeVerdad");

            Assert.AreEqual(50, concepto.Length);
            StringAssert.StartsWith(concepto, "S/Pago pedido 922175 a RepartidorConUnNombre");
        }

        [TestMethod]
        public async Task ContabilizarReembolsoAsync_RepartoPropio_ElConceptoLlevaElRepartidorQueCobra()
        {
            NVEntities db = A.Fake<NVEntities>();
            IContabilidadService contabilidad = A.Fake<IContabilidadService>();
            A.CallTo(() => contabilidad.ContabilizarDiario(db, "1", "_Reembolso", "Miguel")).Returns(1199549);
            TramitacionEnviosService servicio = new TramitacionEnviosService(db, contabilidad, () => HOY);
            EnviosAgencia envio = EnvioRepartoPropio();
            envio.Cliente = Constantes.ClientesEspeciales.AMAZON;

            _ = await servicio.ContabilizarReembolsoAsync(envio, "Miguel", 80M, "57000032");

            A.CallTo(() => contabilidad.CrearLineas(db, A<List<PreContabilidad>>.That.Matches(
                    lineas => lineas.Single().Concepto == "S/Pago pedido 922175 a Miguel c/" + Constantes.ClientesEspeciales.AMAZON)))
                .MustHaveHappenedOnceExactly();
        }

        /// <summary>
        /// NestoAPI#431: el apunte del reembolso entra por ContabilidadService.CrearLineas (la
        /// puerta canónica, que normaliza FechaVto, Fecha_Modificación y el largo del concepto),
        /// no con un PreContabilidades.Add a pelo. El 31/08/26 los campos que la puerta ya
        /// normalizaba se fueron descubriendo de uno en uno en producción, a despliegue por campo.
        /// </summary>
        [TestMethod]
        public async Task ContabilizarReembolsoAsync_ElApunteEntraPorLaPuertaCanonica()
        {
            NVEntities db = A.Fake<NVEntities>();
            IContabilidadService contabilidad = A.Fake<IContabilidadService>();
            A.CallTo(() => contabilidad.ContabilizarDiario(db, "1", "_Reembolso", USUARIO)).Returns(1199547);
            TramitacionEnviosService servicio = new TramitacionEnviosService(db, contabilidad, () => HOY);
            EnviosAgencia envio = EnvioConReembolso();
            // Cliente especial: su cobro no se liquida contra el extracto, así que no hay viaje a
            // la base de datos y el test se queda en el cableado, que es lo que fija.
            envio.Cliente = Constantes.ClientesEspeciales.AMAZON;

            int asiento = await servicio.ContabilizarReembolsoAsync(envio, USUARIO);

            Assert.AreEqual(1199547, asiento);
            A.CallTo(() => contabilidad.CrearLineas(db, A<List<PreContabilidad>>.That.Matches(
                    lineas => lineas.Count == 1 && lineas.Single().Usuario == USUARIO && lineas.Single().Haber == 121.50M)))
                .MustHaveHappenedOnceExactly();
        }

        /// <summary>
        /// NestoAPI#739: las agencias de siempre siguen contabilizando contra su CuentaReembolsos (la sobrecarga con cuenta
        /// explícita es solo para el reparto propio, que cobra en la caja del repartidor).
        /// </summary>
        [TestMethod]
        public async Task ContabilizarReembolsoAsync_SinCuentaExplicita_ContraLaCuentaReembolsosDeLaAgencia()
        {
            NVEntities db = A.Fake<NVEntities>();
            IContabilidadService contabilidad = A.Fake<IContabilidadService>();
            A.CallTo(() => contabilidad.ContabilizarDiario(db, "1", "_Reembolso", USUARIO)).Returns(1199547);
            TramitacionEnviosService servicio = new TramitacionEnviosService(db, contabilidad, () => HOY);
            EnviosAgencia envio = EnvioConReembolso();
            envio.Cliente = Constantes.ClientesEspeciales.AMAZON;

            _ = await servicio.ContabilizarReembolsoAsync(envio, USUARIO);

            A.CallTo(() => contabilidad.CrearLineas(db, A<List<PreContabilidad>>.That.Matches(
                    lineas => lineas.Single().Contrapartida == "5720000001")))
                .MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public async Task ContabilizarReembolsoAsync_ConCuentaExplicita_ContraEsaCuentaAunqueLaAgenciaNoTenga()
        {
            NVEntities db = A.Fake<NVEntities>();
            IContabilidadService contabilidad = A.Fake<IContabilidadService>();
            A.CallTo(() => contabilidad.ContabilizarDiario(db, "1", "_Reembolso", USUARIO)).Returns(1199548);
            TramitacionEnviosService servicio = new TramitacionEnviosService(db, contabilidad, () => HOY);
            EnviosAgencia envio = EnvioConReembolso();
            envio.Cliente = Constantes.ClientesEspeciales.AMAZON;
            envio.AgenciasTransporte = new AgenciaTransporte { Numero = 14, Nombre = "Reparto propio", CuentaReembolsos = null };

            int asiento = await servicio.ContabilizarReembolsoAsync(envio, USUARIO, 80M, " 57000001 ");

            Assert.AreEqual(1199548, asiento);
            A.CallTo(() => contabilidad.CrearLineas(db, A<List<PreContabilidad>>.That.Matches(
                    lineas => lineas.Single().Contrapartida == "57000001" && lineas.Single().Haber == 80M)))
                .MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public async Task ContabilizarReembolsoAsync_AgenciaSinCuentaYSinCuentaExplicita_NoContabiliza()
        {
            NVEntities db = A.Fake<NVEntities>();
            IContabilidadService contabilidad = A.Fake<IContabilidadService>();
            TramitacionEnviosService servicio = new TramitacionEnviosService(db, contabilidad, () => HOY);
            EnviosAgencia envio = EnvioConReembolso();
            envio.AgenciasTransporte.CuentaReembolsos = null;

            _ = await Assert.ThrowsExceptionAsync<NestoAPI.Infraestructure.Exceptions.NestoBusinessException>(
                () => servicio.ContabilizarReembolsoAsync(envio, USUARIO));
            _ = await Assert.ThrowsExceptionAsync<NestoAPI.Infraestructure.Exceptions.NestoBusinessException>(
                () => servicio.ContabilizarReembolsoAsync(envio, USUARIO, 10M, "  "));
            A.CallTo(() => contabilidad.CrearLineas(A<NVEntities>._, A<List<PreContabilidad>>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task ContabilizarModificacionReembolso_RepartoPropioSinCuentaDeReembolsos_NoApuntaNiFalla()
        {
            // Regresión 20/11/26 (envío 251237, Alfredo): cambiar el reembolso de un envío del reparto propio ya tramitado daba 400
            // «Esta agencia no tiene establecida una cuenta de reembolsos». El de la 14 se apunta al entregar, contra la caja.
            NVEntities db = A.Fake<NVEntities>();
            IContabilidadService contabilidad = A.Fake<IContabilidadService>();
            TramitacionEnviosService servicio = new TramitacionEnviosService(db, contabilidad, () => HOY);
            EnviosAgencia envio = EnvioConReembolso();
            envio.Agencia = Constantes.Agencias.AGENCIA_REPARTO_PROPIO;
            envio.AgenciasTransporte = new AgenciaTransporte { Numero = 14, Nombre = "Reparto propio", CuentaReembolsos = null };

            int asiento = await servicio.ContabilizarModificacionReembolsoAsync(envio, Constantes.Agencias.ESTADO_TRAMITADO, 0M, 84.80M, USUARIO);

            Assert.AreEqual(0, asiento);
            A.CallTo(() => contabilidad.CrearLineas(A<NVEntities>._, A<List<PreContabilidad>>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task ContabilizarModificacionReembolso_AgenciaDeFueraSinCuentaDeReembolsos_SigueDandoElError()
        {
            NVEntities db = A.Fake<NVEntities>();
            TramitacionEnviosService servicio = new TramitacionEnviosService(db, A.Fake<IContabilidadService>(), () => HOY);
            EnviosAgencia envio = EnvioConReembolso();
            envio.Agencia = 1;
            envio.AgenciasTransporte = new AgenciaTransporte { Numero = 1, Nombre = "ASM", CuentaReembolsos = null };

            _ = await Assert.ThrowsExceptionAsync<NestoAPI.Infraestructure.Exceptions.NestoBusinessException>(
                () => servicio.ContabilizarModificacionReembolsoAsync(envio, Constantes.Agencias.ESTADO_TRAMITADO, 0M, 84.80M, USUARIO));
        }

        [TestMethod]
        public async Task ContabilizarModificacionReembolso_EnvioSinTramitar_NiApuntesNiContabiliza()
        {
            // Regresión 04/12/26 (envío 251932 de CTT, pedido 932456): en curso con la etiqueta ya registrada, 645,06 → 0. Sin
            // tramitar no había nada contabilizado; se apuntaba un «Deshago» que descuadró la 55500092.
            NVEntities db = A.Fake<NVEntities>();
            IContabilidadService contabilidad = A.Fake<IContabilidadService>();
            TramitacionEnviosService servicio = new TramitacionEnviosService(db, contabilidad, () => HOY);
            EnviosAgencia envio = EnvioConReembolso(0M);
            envio.CodigoBarras = "0082800082809772552452";

            int enCurso = await servicio.ContabilizarModificacionReembolsoAsync(envio, (short)Constantes.Agencias.ESTADO_EN_CURSO, 645.06M, 0M, USUARIO);
            int pendiente = await servicio.ContabilizarModificacionReembolsoAsync(envio, (short)Constantes.Agencias.ESTADO_PENDIENTE, 0M, 645.06M, USUARIO);

            Assert.AreEqual(0, enCurso);
            Assert.AreEqual(0, pendiente);
            A.CallTo(() => contabilidad.CrearLineas(A<NVEntities>._, A<List<PreContabilidad>>._)).MustNotHaveHappened();
            A.CallTo(() => contabilidad.ContabilizarDiario(A<NVEntities>._, A<string>._, A<string>._, A<string>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public void SinTramitarNoHayReembolsoContabilizado_SoloPendienteYEnCurso()
        {
            Assert.IsTrue(TramitacionEnviosService.SinTramitarNoHayReembolsoContabilizado((short)Constantes.Agencias.ESTADO_PENDIENTE));
            Assert.IsTrue(TramitacionEnviosService.SinTramitarNoHayReembolsoContabilizado((short)Constantes.Agencias.ESTADO_EN_CURSO));
            Assert.IsFalse(TramitacionEnviosService.SinTramitarNoHayReembolsoContabilizado(Constantes.Agencias.ESTADO_TRAMITADO));
            Assert.IsFalse(TramitacionEnviosService.SinTramitarNoHayReembolsoContabilizado(Constantes.Agencias.ESTADO_ENTREGADO));
            Assert.IsFalse(TramitacionEnviosService.SinTramitarNoHayReembolsoContabilizado(Constantes.Agencias.ESTADO_INCIDENTADO));
            Assert.IsFalse(TramitacionEnviosService.SinTramitarNoHayReembolsoContabilizado(Constantes.Agencias.ESTADO_DEVUELTO));
            Assert.IsFalse(TramitacionEnviosService.SinTramitarNoHayReembolsoContabilizado(Constantes.Agencias.ESTADO_CERRADO_A_MANO));
        }

        // ===== Elección del movimiento a liquidar =====

        [TestMethod]
        public void ElegirMovimientoLiq_SinMovimientos_DevuelveNulo()
        {
            Assert.IsNull(TramitacionEnviosService.ElegirMovimientoLiq(new List<ExtractoCliente>(), 121.50M, HOY));
            Assert.IsNull(TramitacionEnviosService.ElegirMovimientoLiq(null, 121.50M, HOY));
        }

        [TestMethod]
        public void ElegirMovimientoLiq_UnSoloMovimiento_LoDevuelveAunqueElImporteNoCuadre()
        {
            List<ExtractoCliente> movimientos = new List<ExtractoCliente> { MovimientoPendiente(99M) };

            ExtractoCliente elegido = TramitacionEnviosService.ElegirMovimientoLiq(movimientos, 121.50M, HOY);

            Assert.AreEqual(99M, elegido.ImportePdte, "Con uno solo el cliente no comparaba importes");
        }

        [TestMethod]
        public void ElegirMovimientoLiq_VariosConImporteExacto_DevuelveElUltimoQueCuadra()
        {
            List<ExtractoCliente> movimientos = new List<ExtractoCliente>
            {
                MovimientoPendiente(50M, orden: 1),
                MovimientoPendiente(121.50M, orden: 2),
                MovimientoPendiente(121.50M, orden: 3),
                MovimientoPendiente(80M, orden: 4)
            };

            ExtractoCliente elegido = TramitacionEnviosService.ElegirMovimientoLiq(movimientos, 121.50M, HOY);

            Assert.AreEqual(3, elegido.Nº_Orden, "De los que cuadran, el último");
        }

        [TestMethod]
        public void ElegirMovimientoLiq_VariosSinImporteExacto_DevuelveElUltimoDeTodos()
        {
            List<ExtractoCliente> movimientos = new List<ExtractoCliente>
            {
                MovimientoPendiente(50M, orden: 1),
                MovimientoPendiente(80M, orden: 2)
            };

            ExtractoCliente elegido = TramitacionEnviosService.ElegirMovimientoLiq(movimientos, 121.50M, HOY);

            Assert.AreEqual(2, elegido.Nº_Orden);
        }

        [TestMethod]
        public void ElegirMovimientoLiq_ReembolsoNegativo_ExigeAdemasQueSeaDeHoy()
        {
            // Con reembolso negativo (devolución) el cliente filtraba también por fecha de HOY: con
            // la fecha del envío fallaba cuando la etiqueta era del día anterior.
            List<ExtractoCliente> movimientos = new List<ExtractoCliente>
            {
                MovimientoPendiente(-30M, fecha: HOY.AddDays(-1), orden: 1),
                MovimientoPendiente(-30M, fecha: HOY, orden: 2)
            };

            ExtractoCliente elegido = TramitacionEnviosService.ElegirMovimientoLiq(movimientos, -30M, HOY);

            Assert.AreEqual(2, elegido.Nº_Orden, "El de ayer no vale aunque el importe cuadre");
        }
    }
}
