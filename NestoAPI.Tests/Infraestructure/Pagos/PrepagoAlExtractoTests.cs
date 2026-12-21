using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Security.Principal;
using System.Threading.Tasks;
using System.Web.Http;
using System.Web.Http.Results;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Controllers;
using NestoAPI.Infraestructure.Pagos;
using NestoAPI.Infraestructure.PedidosVenta;
using NestoAPI.Models;
using NestoAPI.Models.PedidosVenta;
using NestoAPI.Models.Picking;
using Newtonsoft.Json;

namespace NestoAPI.Tests.Infraestructure.Pagos
{
    /// <summary>«Pasar al extracto» un prepago sin facturar (Carlos 21/12/26).</summary>
    [TestClass]
    public class PrepagoAlExtractoTests
    {
        private static readonly DateTime HOY = new DateTime(2026, 12, 21);

        private static PrepagoAlExtractoLeido Prepago(Action<PrepagoAlExtractoLeido> cambiar = null)
        {
            var p = new PrepagoAlExtractoLeido
            {
                Id = 118000,
                Empresa = "1  ",
                Pedido = 930634,
                Importe = 120.50M,
                CuentaContable = "57200013  ",
                ConceptoAdicional = "Transferencia de la clienta",
                FechaCobro = new DateTime(2026, 11, 15),
                PedidoExiste = true,
                Cliente = "15191     ",
                Contacto = "0  ",
                Vendedor = "PA ",
                Ruta = "FW ",
                FormaPagoPedido = "TRN",
                Delegacion = "ALG",
                FormaVenta = "VAR",
                CuentaExiste = true,
                CuentaEstado = 0,
                CuentaNombre = "Banco"
            };
            cambiar?.Invoke(p);
            return p;
        }

        private class RepositorioFalso : IRepositorioPrepagoAlExtracto
        {
            public PrepagoAlExtractoLeido Fila;
            public int PendientesDiario;
            public int AsientoQueDa = 1215099;
            public List<PreContabilidad> Contabilizadas;
            public int VecesContabilizado;
            public List<Tuple<int, bool>> Borrados = new List<Tuple<int, bool>>();
            public List<string> Rastros = new List<string>();
            public bool EnTransaccion;
            public bool LeidoConBloqueo;
            public bool Deshecho;

            public Task<PrepagoAlExtractoLeido> Leer(int id, bool bloquear)
            {
                LeidoConBloqueo |= bloquear;
                return Task.FromResult(Fila != null && Fila.Id == id ? Fila : null);
            }

            public Task<int> LineasPendientesDiario(string empresa, string diario) => Task.FromResult(PendientesDiario);

            public Task<int> Contabilizar(List<PreContabilidad> lineas)
            {
                Assert.IsTrue(EnTransaccion, "El asiento tiene que ir dentro de la transacción");
                Contabilizadas = lineas;
                VecesContabilizado++;
                return Task.FromResult(AsientoQueDa);
            }

            public Task<int> Borrar(int id, bool automatico)
            {
                Assert.IsTrue(EnTransaccion);
                Borrados.Add(Tuple.Create(id, automatico));
                int filas = Fila != null && Fila.Id == id ? 1 : 0;
                return Task.FromResult(filas);
            }

            public Task Rastro(string anterior, string nuevo, string usuario)
            {
                Rastros.Add(anterior + " → " + nuevo + " (" + usuario + ")");
                return Task.CompletedTask;
            }

            public async Task<T> TodoONada<T>(string operacion, Func<Task<T>> cuerpo)
            {
                EnTransaccion = true;
                PrepagoAlExtractoLeido antes = Fila;
                try
                {
                    T resultado = await cuerpo();
                    // Confirmado: el prepago ya no está (lo que vería el segundo clic)
                    if (Borrados.Any())
                    {
                        Fila = null;
                    }
                    return resultado;
                }
                catch
                {
                    Deshecho = true;
                    Fila = antes;
                    throw;
                }
                finally
                {
                    EnTransaccion = false;
                }
            }
        }

        private static ServicioPrepagoAlExtracto Servicio(RepositorioFalso repo) => new ServicioPrepagoAlExtracto(repo, () => HOY);

        // ---------- La regla ----------

        [TestMethod]
        public void Lineas_ClienteAlHaberYCuentaDelPrepagoAlDebe_ConElPedidoDeDocumento()
        {
            List<PreContabilidad> lineas = ReglaPrepagoAlExtracto.Lineas(Prepago(), new DateTime(2026, 11, 15), "Carlos");

            Assert.AreEqual(2, lineas.Count);
            PreContabilidad cuenta = lineas.Single(l => l.TipoCuenta == Constantes.Contabilidad.TiposCuenta.CUENTA_CONTABLE);
            PreContabilidad cliente = lineas.Single(l => l.TipoCuenta == Constantes.Contabilidad.TiposCuenta.CLIENTE);
            Assert.AreEqual("57200013", cuenta.Nº_Cuenta);
            Assert.AreEqual(120.50M, cuenta.Debe);
            Assert.AreEqual(0M, cuenta.Haber);
            Assert.AreEqual("15191", cliente.Nº_Cuenta);
            Assert.AreEqual("0", cliente.Contacto);
            Assert.AreEqual(120.50M, cliente.Haber);
            Assert.AreEqual(0M, cliente.Debe);
            Assert.AreEqual(Constantes.TiposExtractoCliente.PAGO, cliente.TipoApunte);
            Assert.AreEqual("TRN", cliente.FormaPago);
            Assert.AreEqual("VAR", cliente.FormaVenta);
            Assert.AreEqual("ALG", cliente.Delegación);
            Assert.AreEqual("PA", cliente.Vendedor);
            Assert.AreEqual("FW", cliente.Ruta);
            foreach (PreContabilidad l in lineas)
            {
                Assert.AreEqual("_CobrosTPV", l.Diario);
                Assert.AreEqual("930634", l.Nº_Documento);
                Assert.AreEqual("S/Pago pedido 930634 Transferencia de la clienta", l.Concepto);
                Assert.AreEqual(new DateTime(2026, 11, 15), l.Fecha);
                Assert.AreEqual("1", l.Empresa);
                Assert.AreEqual("Carlos", l.Usuario);
            }
        }

        [TestMethod]
        public void Lineas_ImporteNegativo_VaAlReves()
        {
            List<PreContabilidad> lineas = ReglaPrepagoAlExtracto.Lineas(Prepago(p => p.Importe = -10M), HOY, "x");
            Assert.AreEqual(10M, lineas.Single(l => l.TipoCuenta == Constantes.Contabilidad.TiposCuenta.CLIENTE).Debe);
            Assert.AreEqual(10M, lineas.Single(l => l.TipoCuenta == Constantes.Contabilidad.TiposCuenta.CUENTA_CONTABLE).Haber);
        }

        [TestMethod]
        public void Concepto_EmpiezaPorElPedidoYSeRecortaA50()
        {
            string concepto = ReglaPrepagoAlExtracto.Concepto(930634, new string('x', 80));
            Assert.AreEqual(50, concepto.Length);
            Assert.IsTrue(concepto.StartsWith("S/Pago pedido 930634 "));
            Assert.AreEqual("S/Pago pedido 930634", ReglaPrepagoAlExtracto.Concepto(930634, "  "));
        }

        [TestMethod]
        public void FormaPago_EnlaceOApp_Tarjeta()
        {
            Assert.AreEqual(Constantes.FormasPago.TARJETA, ReglaPrepagoAlExtracto.FormaPago(Prepago(p => p.Origen = OrigenesPrepago.ENLACE_TPV)));
            Assert.AreEqual(Constantes.FormasPago.TARJETA, ReglaPrepagoAlExtracto.FormaPago(Prepago(p => p.Origen = "APP")));
            Assert.AreEqual("TRN", ReglaPrepagoAlExtracto.FormaPago(Prepago(p => p.Origen = OrigenesPrepago.CANAL_EXTERNO)));
        }

        [TestMethod]
        public void Fecha_LaDelCobro_ySinEllaHoyConAviso()
        {
            var avisos = new List<string>();
            Assert.AreEqual(new DateTime(2026, 11, 15), ReglaPrepagoAlExtracto.Fecha(Prepago(), HOY, avisos));
            Assert.AreEqual(0, avisos.Count);
            Assert.AreEqual(HOY, ReglaPrepagoAlExtracto.Fecha(Prepago(p => p.FechaCobro = null), HOY, avisos));
            Assert.AreEqual(1, avisos.Count);
            Assert.AreEqual(HOY, ReglaPrepagoAlExtracto.Fecha(Prepago(p => p.FechaCobro = HOY.AddDays(3)), HOY, avisos));
            Assert.AreEqual(2, avisos.Count);
        }

        [TestMethod]
        public void Motivo_CadaNoConSuCodigoYEstado()
        {
            Assert.AreEqual(HttpStatusCode.NotFound, ReglaPrepagoAlExtracto.Motivo(null, 5).Estado);
            Assert.AreEqual(ReglaPrepagoAlExtracto.CODIGO_FACTURADO, ReglaPrepagoAlExtracto.Motivo(Prepago(p => p.Factura = "NV2600001"), 1).Codigo);
            Assert.AreEqual(ReglaPrepagoAlExtracto.CODIGO_IMPORTE_CERO, ReglaPrepagoAlExtracto.Motivo(Prepago(p => p.Importe = 0), 1).Codigo);
            Assert.AreEqual(ReglaPrepagoAlExtracto.CODIGO_PEDIDO_NO_EXISTE, ReglaPrepagoAlExtracto.Motivo(Prepago(p => { p.PedidoExiste = false; p.Cliente = null; }), 1).Codigo);
            Assert.AreEqual(ReglaPrepagoAlExtracto.CODIGO_PEDIDO_SIN_LINEAS, ReglaPrepagoAlExtracto.Motivo(Prepago(p => p.FormaVenta = null), 1).Codigo);
            Assert.AreEqual(ReglaPrepagoAlExtracto.CODIGO_SIN_CUENTA, ReglaPrepagoAlExtracto.Motivo(Prepago(p => p.CuentaContable = " "), 1).Codigo);
            PrepagoAlExtractoException anulada = ReglaPrepagoAlExtracto.Motivo(Prepago(p => { p.CuentaEstado = -1; p.CuentaNombre = "Amazon UK"; p.CuentaContable = "55500049"; }), 1);
            Assert.AreEqual(ReglaPrepagoAlExtracto.CODIGO_CUENTA_ANULADA, anulada.Codigo);
            StringAssert.Contains(anulada.Message, "anulada");
            Assert.AreEqual(ReglaPrepagoAlExtracto.CODIGO_CUENTA_ANULADA, ReglaPrepagoAlExtracto.Motivo(Prepago(p => p.CuentaExiste = false), 1).Codigo);
            Assert.IsNull(ReglaPrepagoAlExtracto.Motivo(Prepago(), 1));
        }

        [TestMethod]
        public void PuedePasar_SinFacturaConImporteYConPermiso()
        {
            var bueno = new PrepagoDTO { Id = 3, Importe = 10 };
            Assert.IsTrue(ReglaPrepagoAlExtracto.PuedePasar(bueno, true));
            Assert.IsFalse(ReglaPrepagoAlExtracto.PuedePasar(bueno, false));
            Assert.IsFalse(ReglaPrepagoAlExtracto.PuedePasar(new PrepagoDTO { Id = 3, Importe = 10, Factura = "NV1" }, true));
            Assert.IsFalse(ReglaPrepagoAlExtracto.PuedePasar(new PrepagoDTO { Id = 3, Importe = 0 }, true));
            Assert.IsFalse(ReglaPrepagoAlExtracto.PuedePasar(new PrepagoDTO { Importe = 10 }, true));
            var lista = new List<PrepagoDTO> { bueno, new PrepagoDTO { Id = 4, Importe = 1, Factura = "X" } };
            ReglaPrepagoAlExtracto.MarcarPuedePasar(lista, true);
            Assert.IsTrue(lista[0].PuedePasarAlExtracto);
            Assert.IsFalse(lista[1].PuedePasarAlExtracto);
        }

        // ---------- CRÍTICO: el cobro sigue reservado a su pedido (con el clasificador real del picking) ----------

        [TestMethod]
        public void ElCobroContabilizado_ElClasificadorLoReservaASuPedido_YNoCubreOtro()
        {
            PrepagoAlExtractoLeido p = Prepago(pp => pp.ConceptoAdicional = "Transf. 930999 ref banco 12345");
            PreContabilidad cliente = ReglaPrepagoAlExtracto.Lineas(p, HOY, "x").Single(l => l.TipoCuenta == Constantes.Contabilidad.TiposCuenta.CLIENTE);
            // El apunte que deja prdContabilizar en ExtractoCliente: mismo concepto y documento, pendiente = −importe
            var apunte = new ExtractoClienteDTO { id = 1, concepto = cliente.Concepto, documento = cliente.Nº_Documento, importePendiente = -cliente.Haber, importe = -cliente.Haber };
            var extractos = new List<ExtractoClienteDTO> { apunte };
            // El cliente tiene el 930634 (este) y el 930999 (otro, que también sale en el concepto adicional)
            var coberturas = new List<CoberturaPedidoNombrado>
            {
                new CoberturaPedidoNombrado { Pedido = 930634, TotalLineas = 200M, SinFacturar = 200M, PrepagosSinFacturar = 0M },
                new CoberturaPedidoNombrado { Pedido = 930999, TotalLineas = 500M, SinFacturar = 500M, PrepagosSinFacturar = 0M }
            };

            ClasificadorSaldoAFavor.Clasificar(extractos, coberturas, new List<string>());

            Assert.AreEqual(930634, apunte.PedidoReservado);
            Assert.AreEqual(120.50M, ClasificadorSaldoAFavor.ReservadoA(extractos, 930634));
            Assert.AreEqual(0M, ClasificadorSaldoAFavor.ReservadoA(extractos, 930999));
            Assert.AreEqual(0M, ClasificadorSaldoAFavor.Libre(extractos));
        }

        // ---------- El servicio ----------

        [TestMethod]
        public async Task Ensayo_NoEscribeNada_YDiceLoQueHaria()
        {
            var repo = new RepositorioFalso { Fila = Prepago() };

            ResultadoPrepagoAlExtractoDTO r = await Servicio(repo).Pasar(118000, true, "Carlos");

            Assert.IsTrue(r.Ensayo);
            Assert.IsNull(r.Asiento);
            Assert.AreEqual(0, repo.VecesContabilizado);
            Assert.AreEqual(0, repo.Borrados.Count);
            Assert.AreEqual(0, repo.Rastros.Count);
            Assert.IsFalse(repo.LeidoConBloqueo);
            Assert.AreEqual(2, r.Lineas.Count);
            StringAssert.Contains(r.Mensaje, "120,50 €");
            StringAssert.Contains(r.Mensaje, "15191");
            StringAssert.Contains(r.Mensaje, "57200013 (Banco)");
            StringAssert.Contains(r.Mensaje, "15/11/2026");
            StringAssert.Contains(r.Mensaje, "El cobro queda reservado a este pedido.");
        }

        [TestMethod]
        public async Task Ensayo_ConLineasAjenasEnElDiario_LoAvisa()
        {
            var repo = new RepositorioFalso { Fila = Prepago(), PendientesDiario = 2 };
            ResultadoPrepagoAlExtractoDTO r = await Servicio(repo).Pasar(118000, true, "x");
            Assert.IsTrue(r.Avisos.Any(a => a.Contains("_CobrosTPV")));
        }

        [TestMethod]
        public async Task Real_ContabilizaBorraYDejaRastro_EnLaMismaTransaccion()
        {
            var repo = new RepositorioFalso { Fila = Prepago() };

            ResultadoPrepagoAlExtractoDTO r = await Servicio(repo).Pasar(118000, false, "Carlos");

            Assert.IsFalse(r.Ensayo);
            Assert.AreEqual(1215099, r.Asiento);
            Assert.IsTrue(repo.LeidoConBloqueo);
            Assert.AreEqual(1, repo.VecesContabilizado);
            Assert.AreEqual(Tuple.Create(118000, false), repo.Borrados.Single());
            Assert.AreEqual(1, repo.Rastros.Count);
            StringAssert.Contains(repo.Rastros[0], "Id:118000");
            StringAssert.Contains(repo.Rastros[0], "asiento 1215099");
            StringAssert.Contains(repo.Rastros[0], "(Carlos)");
        }

        [TestMethod]
        public async Task Real_DobleClic_LaSegundaNoContabilizaOtraVez()
        {
            var repo = new RepositorioFalso { Fila = Prepago() };
            ServicioPrepagoAlExtracto servicio = Servicio(repo);
            _ = await servicio.Pasar(118000, false, "x");

            PrepagoAlExtractoException no = await Lanza(() => servicio.Pasar(118000, false, "x"));

            Assert.AreEqual(HttpStatusCode.NotFound, no.Estado);
            Assert.AreEqual(1, repo.VecesContabilizado);
        }

        [TestMethod]
        public async Task Real_YaFacturado_NoHaceNada()
        {
            var repo = new RepositorioFalso { Fila = Prepago(p => p.Factura = "NV2600001") };
            PrepagoAlExtractoException no = await Lanza(() => Servicio(repo).Pasar(118000, false, "x"));
            Assert.AreEqual(HttpStatusCode.Conflict, no.Estado);
            Assert.AreEqual(0, repo.VecesContabilizado);
            Assert.AreEqual(0, repo.Borrados.Count);
        }

        [TestMethod]
        public async Task Real_CuentaAnulada_NoHaceNada()
        {
            var repo = new RepositorioFalso { Fila = Prepago(p => p.CuentaEstado = -1) };
            PrepagoAlExtractoException no = await Lanza(() => Servicio(repo).Pasar(118000, false, "x"));
            Assert.AreEqual(ReglaPrepagoAlExtracto.CODIGO_CUENTA_ANULADA, no.Codigo);
            Assert.AreEqual(0, repo.VecesContabilizado);
        }

        [TestMethod]
        public async Task Real_OrigenAutomatico_BorraConElPermisoDeSesion()
        {
            var repo = new RepositorioFalso { Fila = Prepago(p => p.Origen = OrigenesPrepago.ENLACE_TPV) };
            _ = await Servicio(repo).Pasar(118000, false, "x");
            Assert.AreEqual(Tuple.Create(118000, true), repo.Borrados.Single());
            Assert.AreEqual(Constantes.FormasPago.TARJETA, repo.Contabilizadas.First().FormaPago);
        }

        [TestMethod]
        public async Task Real_DiarioConLineasAjenas_409SinContabilizar()
        {
            var repo = new RepositorioFalso { Fila = Prepago(), PendientesDiario = 1 };
            PrepagoAlExtractoException no = await Lanza(() => Servicio(repo).Pasar(118000, false, "x"));
            Assert.AreEqual(ReglaPrepagoAlExtracto.CODIGO_DIARIO_OCUPADO, no.Codigo);
            Assert.AreEqual(0, repo.VecesContabilizado);
        }

        [TestMethod]
        public async Task Real_SinAsiento_SeDeshaceYNoSeBorra()
        {
            var repo = new RepositorioFalso { Fila = Prepago(), AsientoQueDa = 0 };
            await Assert.ThrowsExceptionAsync<InvalidOperationException>(() => Servicio(repo).Pasar(118000, false, "x"));
            Assert.IsTrue(repo.Deshecho);
            Assert.AreEqual(0, repo.Borrados.Count);
            Assert.IsNotNull(repo.Fila);
        }

        private static async Task<PrepagoAlExtractoException> Lanza(Func<Task> accion)
        {
            try
            {
                await accion();
            }
            catch (PrepagoAlExtractoException ex)
            {
                return ex;
            }
            Assert.Fail("Se esperaba un «no» de negocio");
            return null;
        }

        // ---------- El controlador ----------

        [TestMethod]
        public async Task Controlador_SinPermiso_403()
        {
            var controlador = new PrepagosController(null)
            {
                User = new GenericPrincipal(new GenericIdentity("x"), new[] { "Almacén" }),
                ServicioPasarAlExtracto = () => throw new AssertFailedException("No debe llegar al servicio")
            };
            IHttpActionResult r = await controlador.PasarAlExtracto(1, null);
            Assert.AreEqual(HttpStatusCode.Forbidden, ((NegotiatedContentResult<string>)r).StatusCode);
        }

        [TestMethod]
        public async Task Controlador_SinCuerpo_EsEnsayo()
        {
            var repo = new RepositorioFalso { Fila = Prepago() };
            var controlador = new PrepagosController(null)
            {
                User = new GenericPrincipal(new GenericIdentity("x"), new[] { Constantes.GruposSeguridad.ADMINISTRACION }),
                ServicioPasarAlExtracto = () => Servicio(repo)
            };
            IHttpActionResult r = await controlador.PasarAlExtracto(118000, null);
            Assert.IsTrue(((OkNegotiatedContentResult<ResultadoPrepagoAlExtractoDTO>)r).Content.Ensayo);
            Assert.AreEqual(0, repo.VecesContabilizado);
        }

        // ---------- Regresión: el PrepagoDTO no cambia para quien no usa los campos nuevos ----------

        [TestMethod]
        public void PrepagoDTO_JsonAntiguoSinIdNiPuedePasar_SeLeeIgual()
        {
            const string antiguo = "{\"ConceptoAdicional\":\"Transferencia\",\"CuentaContable\":\"57200013\",\"Factura\":null,\"Importe\":10.5,\"Pedido\":930634}";
            PrepagoDTO dto = JsonConvert.DeserializeObject<PrepagoDTO>(antiguo);
            Assert.AreEqual("Transferencia", dto.ConceptoAdicional);
            Assert.AreEqual(10.5M, dto.Importe);
            Assert.AreEqual(930634, dto.Pedido);
            Assert.IsNull(dto.Id);
            Assert.IsFalse(dto.PuedePasarAlExtracto);
            string json = JsonConvert.SerializeObject(dto);
            foreach (string campo in new[] { "ConceptoAdicional", "CuentaContable", "Factura", "Importe", "Pedido", "FechaCobro", "Origen" })
            {
                StringAssert.Contains(json, "\"" + campo + "\"");
            }
        }
    }
}
