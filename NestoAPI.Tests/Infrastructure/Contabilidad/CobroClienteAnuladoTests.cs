using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Infraestructure.Contabilidad;
using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace NestoAPI.Tests.Infrastructure.Contabilidad
{
    /// <summary>
    /// Carlos 28/12/26: en Cajas se metió un cobro a cuenta en una ficha anulada por teclear mal el número. Ningún cobro (a cuenta o
    /// de una deuda) en un anulado: se rechaza antes de escribir nada y hay que recuperar la ficha.
    /// </summary>
    [TestClass]
    public class CobroClienteAnuladoTests
    {
        private const string ANULADO = "90001";
        private const string VIVO = "90002";

        private IContabilidadService _servicio;
        private GestorContabilidad _gestor;
        private List<FichaClienteEstado> _fichas;

        [TestInitialize]
        public void Setup()
        {
            _fichas = new List<FichaClienteEstado>
            {
                Ficha("1  ", ANULADO, "0  ", -1),
                Ficha("1  ", VIVO, "0  ", 0)
            };
            _servicio = A.Fake<IContabilidadService>();
            _gestor = new GestorContabilidad(_servicio);
            A.CallTo(() => _servicio.LeerFormasPago(A<string>._))
                .Returns(Task.FromResult(new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "TAR" }));
            A.CallTo(() => _servicio.LeerEstadoFichasCliente(A<List<string>>._)).ReturnsLazily(() => Task.FromResult(_fichas));
            A.CallTo(() => _servicio.CrearLineasYContabilizarDiario(A<List<PreContabilidad>>._)).Returns(Task.FromResult(123));
            A.CallTo(() => _servicio.CrearLineas(A<List<PreContabilidad>>._)).Returns(Task.FromResult(7));
        }

        private static FichaClienteEstado Ficha(string empresa, string cliente, string contacto, short? estado, string nombre = null) =>
            new FichaClienteEstado { Empresa = empresa, Cliente = cliente.PadRight(10), Contacto = contacto, Estado = estado, Nombre = nombre };

        private static PreContabilidad Linea(string cliente, int? liquidado = null, decimal haber = 15, decimal debe = 0,
            string tipoCuenta = "2", string tipoApunte = "3", string empresa = "1", string contacto = "0") =>
            new PreContabilidad
            {
                Empresa = empresa,
                TipoCuenta = tipoCuenta,
                TipoApunte = tipoApunte,
                Nº_Cuenta = cliente,
                Contacto = contacto,
                Haber = haber,
                Debe = debe,
                Liquidado = liquidado,
                Nº_Documento = liquidado == null ? "A CUENTA" : "NV1",
                FormaPago = "TAR",
                Diario = "_Caja"
            };

        private static PreContabilidad Caja(decimal debe = 15) => Linea("57200000", null, 0, debe, tipoCuenta: "1", contacto: null);

        private async Task<string> MensajeRechazo(Func<Task<int>> accion)
        {
            try
            {
                _ = await accion();
            }
            catch (ArgumentException ex)
            {
                A.CallTo(() => _servicio.CrearLineasYContabilizarDiario(A<List<PreContabilidad>>._)).MustNotHaveHappened();
                A.CallTo(() => _servicio.CrearLineas(A<List<PreContabilidad>>._)).MustNotHaveHappened();
                return ex.Message;
            }
            Assert.Fail("Tenía que rechazarlo");
            return null;
        }

        private void NoSeHanLeidoFichas() =>
            A.CallTo(() => _servicio.LeerEstadoFichasCliente(A<List<string>>._)).MustNotHaveHappened();

        [TestMethod]
        public async Task ACuentaEnAnulado_SeRechazaSinEscribir()
        {
            string mensaje = await MensajeRechazo(() => _gestor.CrearLineasDiarioYContabilizar(new List<PreContabilidad> { Linea(ANULADO + "  "), Caja() }));

            Assert.AreEqual("El cliente 90001, contacto 0, está anulado: no se le puede apuntar un cobro. Compruebe el número; si de verdad es esa ficha, recupérela antes de cobrar.", mensaje);
        }

        [TestMethod]
        public async Task ACuentaEnAnulado_SinContabilizar_TambienSeRechaza()
        {
            _ = await MensajeRechazo(() => _gestor.CrearLineasDiario(new List<PreContabilidad> { Linea(ANULADO), Caja() }));
        }

        [TestMethod]
        public async Task ACuentaEnAnulado_ConNombre_LoDice()
        {
            _fichas = new List<FichaClienteEstado> { Ficha("1", ANULADO, "0", -1, "CENTRO DE PRUEBA   ") };

            StringAssert.Contains(await MensajeRechazo(() => _gestor.CrearLineasDiario(new List<PreContabilidad> { Linea(ANULADO) })),
                "(CENTRO DE PRUEBA)");
        }

        [TestMethod]
        public async Task ACuentaEnClienteVivo_SeContabiliza_ConUnaSolaConsulta()
        {
            Assert.AreEqual(123, await _gestor.CrearLineasDiarioYContabilizar(new List<PreContabilidad> { Linea(VIVO), Linea(VIVO), Caja(30) }));

            A.CallTo(() => _servicio.LeerEstadoFichasCliente(A<List<string>>.That.Matches(l => l.Single() == VIVO))).MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public async Task CobroQueLiquidaUnaDeudaDeUnAnulado_TambienSeRechaza()
        {
            string mensaje = await MensajeRechazo(() => _gestor.CrearLineasDiarioYContabilizar(new List<PreContabilidad> { Linea(ANULADO, liquidado: 555), Caja() }));

            StringAssert.Contains(mensaje, "recupérela antes de cobrar");
        }

        [TestMethod]
        public async Task CobroQueLiquidaUnaDeudaDeUnClienteVivo_SeContabiliza()
        {
            Assert.AreEqual(123, await _gestor.CrearLineasDiarioYContabilizar(new List<PreContabilidad> { Linea(VIVO, liquidado: 555), Caja() }));
        }

        [TestMethod]
        public async Task LoQueNoEsUnCobroDeCliente_NoConsultaNada()
        {
            Assert.AreEqual(123, await _gestor.CrearLineasDiarioYContabilizar(new List<PreContabilidad>
            {
                Linea(ANULADO, haber: 0, debe: 15),                 // devolución al cliente
                Linea(ANULADO, tipoCuenta: "3"),                    // proveedor
                Linea(ANULADO, tipoApunte: "0"),                    // no es un pago
                Caja()
            }));

            NoSeHanLeidoFichas();
        }

        [TestMethod]
        public async Task LoteMixto_SeRechazaEntero()
        {
            _ = await MensajeRechazo(() => _gestor.CrearLineasDiarioYContabilizar(new List<PreContabilidad>
            {
                Linea(VIVO, liquidado: 555), Linea(VIVO), Linea(ANULADO), Caja(45)
            }));
        }

        [TestMethod]
        public void SinFicha_OConEstadoNulo_OElAnuladoEsOtroContacto_SeQuedaComoEstaba()
        {
            var lineas = new List<PreContabilidad> { Linea(ANULADO, contacto: "1") };

            Assert.IsNull(ReglaCobroClienteAnulado.Motivo(lineas, _fichas), "el anulado es el contacto 0");
            Assert.IsNull(ReglaCobroClienteAnulado.Motivo(lineas, null));
            Assert.IsNull(ReglaCobroClienteAnulado.Motivo(lineas, new[] { Ficha("1", ANULADO, "1", null) }));
        }

        [TestMethod]
        public void EmpresaEspejo_MandaLaFichaDeLaEmpresa1_YSiNoEstaLaSuya()
        {
            var lineas = new List<PreContabilidad> { Linea(VIVO, empresa: "3") };

            Assert.IsNull(ReglaCobroClienteAnulado.Motivo(lineas, new[] { Ficha("3", VIVO, "0", -1), Ficha("1", VIVO, "0", 0) }));
            Assert.IsNotNull(ReglaCobroClienteAnulado.Motivo(lineas, new[] { Ficha("3", VIVO, "0", 0), Ficha("1", VIVO, "0", -1) }));
            Assert.IsNotNull(ReglaCobroClienteAnulado.Motivo(lineas, new[] { Ficha("3", VIVO, "0", -1) }));
        }
    }
}
