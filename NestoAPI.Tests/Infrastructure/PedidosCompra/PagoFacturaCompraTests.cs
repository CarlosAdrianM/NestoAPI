using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Infraestructure;
using NestoAPI.Infraestructure.Contabilidad;
using NestoAPI.Infraestructure.Exceptions;
using NestoAPI.Infraestructure.PedidosCompra;
using NestoAPI.Models;
using NestoAPI.Models.Bancos;
using NestoAPI.Models.PedidosCompra;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Threading.Tasks;

namespace NestoAPI.Tests.Infrastructure.PedidosCompra
{
    /// <summary>NestoAPI#939: la regla del apunte del pago a proveedor (paridad con Nesto) y el pago o la liquidación de una factura de compra.</summary>
    [TestClass]
    public class PagoFacturaCompraTests
    {
        private static readonly DateTime DIA = new DateTime(2026, 12, 29);

        // ---- Paridad con ReglaPagoProveedor.CrearLineaPago de Nesto ----

        /// <summary>
        /// TRANSCRIPCIÓN de Nesto (Modulos/Cajas/Models/ReglasContabilizacion/ReglaPagoProveedor.cs, CrearLineaPago, más
        /// BancosViewModel.CrearPrecontabilidadDefecto), leída el 29/12/26, con los nombres con los que viaja a api/PreContabilidades.
        /// Si aquel código cambia, hay que cambiar esta copia Y la regla.
        /// </summary>
        private static PreContabilidad CrearLineaPagoDeNesto(ExtractoProveedorDTO pagoPendiente, decimal importeMovimiento, DateTime fechaOperacion, string cuentaContable)
        {
            var linea1 = new PreContabilidad { Empresa = "1", TipoCuenta = "1", TipoApunte = "0", Asiento = 1, Liquidado = 0 };
            linea1.Diario = "_ConcBanco";
            linea1.TipoApunte = "3";
            linea1.TipoCuenta = "3";
            linea1.Nº_Cuenta = pagoPendiente.Proveedor;
            linea1.Contacto = pagoPendiente.Contacto;
            linea1.Concepto = $"N/Pago S/Fra.{pagoPendiente.DocumentoProveedor}";
            if (!string.IsNullOrWhiteSpace(pagoPendiente.Documento) && pagoPendiente.Documento != pagoPendiente.DocumentoProveedor)
            {
                linea1.Concepto += $" - {pagoPendiente.Documento}";
            }
            linea1.Nº_Documento = pagoPendiente.Documento;
            linea1.NºDocumentoProv = pagoPendiente.DocumentoProveedor;
            linea1.Fecha = new DateTime(fechaOperacion.Year, fechaOperacion.Month, fechaOperacion.Day);
            linea1.FechaVto = new DateTime(fechaOperacion.Year, fechaOperacion.Month, fechaOperacion.Day);
            linea1.Delegación = pagoPendiente.Delegacion;
            linea1.FormaVenta = pagoPendiente.FormaVenta;
            linea1.FormaPago = "TRN";
            linea1.Debe = importeMovimiento < 0 ? -importeMovimiento : 0;
            linea1.Haber = importeMovimiento > 0 ? importeMovimiento : 0;
            if (pagoPendiente.Id != 0)
            {
                linea1.Liquidado = pagoPendiente.Id;
            }
            linea1.Contrapartida = cuentaContable;
            return linea1;
        }

        private static void Iguales(PreContabilidad esperada, PreContabilidad real)
        {
            foreach (var p in typeof(PreContabilidad).GetProperties())
            {
                Assert.AreEqual(p.GetValue(esperada), p.GetValue(real), p.Name);
            }
        }

        [DataTestMethod]
        [DataRow(378612, "F-77", "88130", -121.35)]
        [DataRow(378612, "88130", "88130", -121.35)]
        [DataRow(378612, "F-77", null, -121.35)]
        [DataRow(378612, "F-77", "", -121.35)]
        [DataRow(378612, null, "88130", -121.35)]
        [DataRow(0, "INV0012345678", "0012345678", -2500.0)]
        [DataRow(378612, "AB-1", "88131", 60.5)]
        [DataRow(378612, "AB-1", "88131", 0.0)]
        public void ElApunte_EsElMismoQueElDeNesto(int id, string documentoProveedor, string documento, double importe)
        {
            var efecto = new ExtractoProveedorDTO { Id = id, Empresa = "1", Proveedor = "433", Contacto = "0", Documento = documento,
                DocumentoProveedor = documentoProveedor, Delegacion = "ALG", FormaVenta = "VAR" };
            var conHora = DIA.AddHours(13);

            Iguales(CrearLineaPagoDeNesto(efecto, (decimal)importe, conHora, "57200013"),
                ReglaApuntePagoProveedor.Crear(efecto, (decimal)importe, conHora, "57200013"));
        }

        [TestMethod]
        public void ElApunte_LlevaElUsuarioYLaEmpresaSiSeDicen()
        {
            PreContabilidad linea = ReglaApuntePagoProveedor.Crear(new ExtractoProveedorDTO(), -1, DIA, "572", "Aida", "3  ");

            Assert.AreEqual("Aida", linea.Usuario);
            Assert.AreEqual("3", linea.Empresa);
        }

        // ---- La petición ----

        [TestMethod]
        public void SinNada_NoHayPago() => Assert.IsNull(OpcionesPagoFacturaCompra.De(new CrearFacturaCmpRequest { Banco = "  ", CrearPago = true }));

        [DataTestMethod]
        [DataRow("5", true, 100, false, "las dos a la vez")]
        [DataRow(null, true, 100, false, "las dos a la vez")]
        [DataRow("5", false, null, false, "la fecha del apunte")]
        [DataRow(null, true, null, false, "Indique el banco")]
        [DataRow(null, false, 0, false, "número de orden")]
        [DataRow("5", true, null, true, "CrearPago")]
        [DataRow("1234", true, null, false, "tres caracteres")]
        public void PeticionQueNoVale_400DeUsted(string banco, bool conFecha, int? orden, bool crearPago, string texto)
        {
            var ex = Assert.ThrowsException<NestoBusinessException>(() => OpcionesPagoFacturaCompra.De(banco, conFecha ? DIA : (DateTime?)null, orden, crearPago));

            Assert.AreEqual(HttpStatusCode.BadRequest, ex.StatusCode);
            Assert.AreEqual(OpcionesPagoFacturaCompra.CODIGO_PETICION, ex.Context.ErrorCode);
            StringAssert.Contains(ex.Message, texto);
        }

        // ---- Las reglas ----

        private static MovimientoProveedorCompra Pago(decimal pendiente, string proveedor = "433", string tipo = "3")
            => new MovimientoProveedorCompra { Id = 500, Proveedor = proveedor, TipoApunte = tipo, ImportePdte = pendiente, Documento = "TRANSF", Fecha = DIA };

        private static string Codigos(MovimientoProveedorCompra m, decimal? factura = 121M)
            => string.Join(",", ReglaPagoFacturaCompra.AvisosMovimiento(500, m, "433", factura, "1").Select(a => a.Codigo));

        [TestMethod]
        public void Movimiento_LoQueImpideLiquidar()
        {
            Assert.AreEqual("", Codigos(Pago(-121M)));
            Assert.AreEqual("", Codigos(Pago(-121M, "433  ", "2")), "Un abono (efecto negativo) sirve");
            Assert.AreEqual(ReglaPagoFacturaCompra.MOVIMIENTO_NO_EXISTE, Codigos(null));
            Assert.AreEqual(ReglaPagoFacturaCompra.MOVIMIENTO_DE_OTRO_PROVEEDOR, Codigos(Pago(-121M, "999")));
            Assert.AreEqual(ReglaPagoFacturaCompra.MOVIMIENTO_SIN_PENDIENTE, Codigos(Pago(0)));
            Assert.AreEqual(ReglaPagoFacturaCompra.MOVIMIENTO_MISMO_SIGNO, Codigos(Pago(50M)));
            Assert.AreEqual(ReglaPagoFacturaCompra.MOVIMIENTO_MISMO_SIGNO, Codigos(Pago(-50M), -121M));
            Assert.AreEqual("", Codigos(Pago(50M), -121M), "Un abono con algo pendiente de pagar");
            Assert.AreEqual("", Codigos(Pago(50M), null), "Sin saber aún el importe no se mira el signo");
            Assert.AreEqual(ReglaPagoFacturaCompra.MOVIMIENTO_TIPO_NO_VALIDO, Codigos(Pago(-121M, "433", "0")));
            MovimientoProveedorCompra bloqueado = Pago(-121M);
            bloqueado.Bloqueado = true;
            Assert.AreEqual(ReglaPagoFacturaCompra.MOVIMIENTO_BLOQUEADO, Codigos(bloqueado));
        }

        [TestMethod]
        public void Repartir_EnOrdenHastaDondeLlegue()
        {
            CollectionAssert.AreEqual(new[] { 60M, 40M, 0M }, ReglaPagoFacturaCompra.Repartir(-100M, new[] { 60M, 60M, 60M }));
            CollectionAssert.AreEqual(new[] { 60M, 60M }, ReglaPagoFacturaCompra.Repartir(-500M, new[] { 60M, 60M }));
            CollectionAssert.AreEqual(new[] { -30M }, ReglaPagoFacturaCompra.Repartir(100M, new[] { -30M }));
            CollectionAssert.AreEqual(new[] { 0M }, ReglaPagoFacturaCompra.Repartir(100M, new[] { 30M }));
        }

        // ---- La previsión ----

        private class Repositorio : IRepositorioPagoFacturaCompra
        {
            public BancoPagoCompra Banco = new BancoPagoCompra { Numero = "5", Nombre = "CaixaBank", CuentaContable = "57200013", EstadoCuenta = 0 };
            public MovimientoProveedorCompra Movimiento;
            public List<MovimientoProveedorCompra> Vencimientos = new List<MovimientoProveedorCompra>();
            public List<string> Escrituras = new List<string>();
            public PreContabilidad Linea;
            public int AsientoPago = 900;
            public bool LiquidarNoHaceNada;
            private MovimientoProveedorCompra pago;

            public Task<BancoPagoCompra> LeerBanco(string empresa, string banco) => Task.FromResult(banco == Banco?.Numero ? Banco : null);
            public Task<MovimientoProveedorCompra> LeerMovimiento(string empresa, int orden, bool bloqueando)
                => Task.FromResult(Movimiento?.Id == orden ? (MovimientoProveedorCompra)Copia(Movimiento) : null);
            public Task<List<MovimientoProveedorCompra>> LeerVencimientos(string empresa, string proveedor, int factura, int asiento)
                => Task.FromResult(Vencimientos.Where(v => v.ImportePdte != 0).Select(Copia).ToList());
            public Task<MovimientoProveedorCompra> LeerPago(string empresa, string proveedor, int factura, int asientoPago) => Task.FromResult(pago);

            public Task<int> Contabilizar(PreContabilidad linea)
            {
                Escrituras.Add("Contabilizar");
                Linea = linea;
                if (AsientoPago > 0)
                {
                    pago = new MovimientoProveedorCompra { Id = 700, ImportePdte = linea.Haber - linea.Debe };
                    Casar(pago, Vencimientos.Single(v => v.Id == linea.Liquidado));
                }
                return Task.FromResult(AsientoPago);
            }

            public Task Liquidar(string empresa, int origen, int destino)
            {
                Escrituras.Add($"Liquidar {origen}-{destino}");
                if (!LiquidarNoHaceNada)
                {
                    Casar(origen == 700 ? pago : Movimiento, Vencimientos.Single(v => v.Id == destino));
                }
                return Task.CompletedTask;
            }

            private static void Casar(MovimientoProveedorCompra a, MovimientoProveedorCompra b)
            {
                decimal suma = a.ImportePdte + b.ImportePdte;
                bool mayorA = Math.Abs(a.ImportePdte) > Math.Abs(b.ImportePdte);
                a.ImportePdte = mayorA ? suma : 0;
                b.ImportePdte = mayorA ? 0 : suma;
            }

            private static MovimientoProveedorCompra Copia(MovimientoProveedorCompra m) => new MovimientoProveedorCompra
            {
                Id = m.Id, Proveedor = m.Proveedor, Contacto = m.Contacto, TipoApunte = m.TipoApunte, Documento = m.Documento,
                DocumentoProveedor = m.DocumentoProveedor, Fecha = m.Fecha, ImportePdte = m.ImportePdte, Delegacion = m.Delegacion, FormaVenta = m.FormaVenta
            };
        }

        private static PrevisualizacionFacturaCompraDTO Prevista(params decimal[] vencimientos) => new PrevisualizacionFacturaCompraDTO
        {
            Proveedor = "433", FacturaProveedor = "F-77", Total = vencimientos.Sum(), PuedeContabilizarse = true,
            Vencimientos = vencimientos.Select(v => new VencimientoPrevisualizacionDTO { Fecha = DIA, Importe = v }).ToList()
        };

        private static OpcionesPagoFacturaCompra PorBanco(string banco = "5") => OpcionesPagoFacturaCompra.De(banco, DIA, null);
        private static OpcionesPagoFacturaCompra Con(int orden = 500) => OpcionesPagoFacturaCompra.De(null, null, orden);

        [TestMethod]
        public async Task Prever_SinOpciones_NoTocaNada()
        {
            PrevisualizacionFacturaCompraDTO p = Prevista(121M);

            await new ServicioPagoFacturaCompra(new Repositorio()).Prever("1", null, p);

            Assert.IsNull(p.Pago);
            Assert.IsTrue(p.PuedeContabilizarse);
        }

        [TestMethod]
        public async Task Prever_PorBanco_EnsenaElApunteYNoEscribe()
        {
            var repo = new Repositorio();
            PrevisualizacionFacturaCompraDTO p = Prevista(60.5M, 60.5M);

            await new ServicioPagoFacturaCompra(repo).Prever("1", PorBanco(), p);

            Assert.AreEqual("N/Pago S/Fra.F-77", p.Pago.Concepto);
            Assert.AreEqual("433:121,0/0 57200013:0/121,0", string.Join(" ", p.Pago.Asiento.Select(a =>
                $"{a.Cuenta}:{a.Debe.ToString(System.Globalization.CultureInfo.GetCultureInfo("es-ES"))}/{a.Haber.ToString(System.Globalization.CultureInfo.GetCultureInfo("es-ES"))}")));
            Assert.AreEqual(ReglaPagoFacturaCompra.PAGO_VARIOS_VENCIMIENTOS, p.Avisos.Single().Codigo);
            Assert.IsTrue(p.PuedeContabilizarse);
            Assert.AreEqual(0, repo.Escrituras.Count);
        }

        [TestMethod]
        public async Task Prever_BancoQueNoSirve_Bloquea()
        {
            var repo = new Repositorio();
            PrevisualizacionFacturaCompraDTO p = Prevista(121M);
            await new ServicioPagoFacturaCompra(repo).Prever("1", PorBanco("9"), p);
            Assert.AreEqual(ReglaPagoFacturaCompra.BANCO_NO_EXISTE, p.Avisos.Single().Codigo);
            Assert.IsFalse(p.PuedeContabilizarse);

            foreach (var caso in new[] {
                (new BancoPagoCompra { Numero = "5" }, ReglaPagoFacturaCompra.BANCO_SIN_CUENTA),
                (new BancoPagoCompra { Numero = "5", CuentaContable = "572" }, ReglaPrevisualizacionFacturaCompra.CUENTA_NO_EXISTE),
                (new BancoPagoCompra { Numero = "5", CuentaContable = "572", EstadoCuenta = -1 }, ReglaPrevisualizacionFacturaCompra.CUENTA_ANULADA) })
            {
                repo.Banco = caso.Item1;
                p = Prevista(121M);
                await new ServicioPagoFacturaCompra(repo).Prever("1", PorBanco(), p);
                Assert.AreEqual(caso.Item2, p.Avisos.Single().Codigo);
            }
        }

        [TestMethod]
        public async Task Prever_Liquidando_MenorMayorEIgual()
        {
            foreach (var caso in new[] {
                (Pdte: -121M, Aviso: (string)null, Importe: 121M, Factura: 0M, Movimiento: 0M),
                (Pdte: -100M, Aviso: ReglaPagoFacturaCompra.PAGO_MENOR_QUE_FACTURA, Importe: 100M, Factura: 21M, Movimiento: 0M),
                (Pdte: -150M, Aviso: ReglaPagoFacturaCompra.PAGO_MAYOR_QUE_FACTURA, Importe: 121M, Factura: 0M, Movimiento: -29M) })
            {
                PrevisualizacionFacturaCompraDTO p = Prevista(121M);
                await new ServicioPagoFacturaCompra(new Repositorio { Movimiento = Pago(caso.Pdte) }).Prever("1", Con(), p);

                Assert.AreEqual(caso.Aviso, p.Avisos.SingleOrDefault()?.Codigo);
                Assert.IsTrue(p.PuedeContabilizarse, "Se liquida hasta donde llegue y se dice");
                Assert.AreEqual(caso.Importe, p.Pago.Importe);
                Assert.AreEqual(caso.Factura, p.Pago.PendienteFactura);
                Assert.AreEqual(caso.Movimiento, p.Pago.PendienteMovimientoDespues);
            }
        }

        [TestMethod]
        public async Task Prever_MovimientoDeOtroProveedor_BloqueaYNoEnsenaSusDatos()
        {
            PrevisualizacionFacturaCompraDTO p = Prevista(121M);
            await new ServicioPagoFacturaCompra(new Repositorio { Movimiento = Pago(-121M, "999") }).Prever("1", Con(), p);

            Assert.IsFalse(p.PuedeContabilizarse);
            Assert.IsNull(p.Pago.DocumentoMovimiento);
            Assert.AreEqual(0M, p.Pago.Importe);
        }

        // ---- De verdad (dentro de la transacción de quien llama) ----

        private static readonly CrearFacturaCmpResponse FACTURA = new CrearFacturaCmpResponse { Exito = true, Factura = 88130, AsientoFactura = 77 };

        private static MovimientoProveedorCompra Vencimiento(int id, decimal pendiente) => new MovimientoProveedorCompra
        {
            Id = id, Proveedor = "433", Contacto = "0", TipoApunte = "2", Documento = "88130", DocumentoProveedor = "F-77", Delegacion = "ALG", FormaVenta = "VAR", ImportePdte = pendiente
        };

        [TestMethod]
        public async Task Aplicar_PorBancoConDosVencimientos_UnApuntePorElTotalYLiquidaLosDos()
        {
            var repo = new Repositorio { Vencimientos = { Vencimiento(1, 60M), Vencimiento(2, 61M) } };

            PagoFacturaCompraDTO pago = await new ServicioPagoFacturaCompra(repo).Aplicar("1", "433", FACTURA, PorBanco(), "Aida");

            CollectionAssert.AreEqual(new[] { "Contabilizar", "Liquidar 700-2" }, repo.Escrituras);
            Assert.AreEqual(121M, repo.Linea.Debe);
            Assert.AreEqual(1, repo.Linea.Liquidado);
            Assert.AreEqual("N/Pago S/Fra.F-77 - 88130", repo.Linea.Concepto);
            Assert.AreEqual("Aida", repo.Linea.Usuario);
            Assert.AreEqual(900, pago.AsientoPago);
            Assert.IsTrue(repo.Vencimientos.All(v => v.ImportePdte == 0));
        }

        [TestMethod]
        public async Task Aplicar_AbonoPorBanco_VaAlHaberDelProveedor()
        {
            var repo = new Repositorio { Vencimientos = { Vencimiento(1, -60M) } };

            _ = await new ServicioPagoFacturaCompra(repo).Aplicar("1", "433", FACTURA, PorBanco(), "Aida");

            Assert.AreEqual(0M, repo.Linea.Debe);
            Assert.AreEqual(60M, repo.Linea.Haber);
        }

        [TestMethod]
        public async Task Aplicar_ElProcedimientoNoContabiliza_Lanza()
        {
            var repo = new Repositorio { AsientoPago = -1, Vencimientos = { Vencimiento(1, 60M) } };

            _ = await Assert.ThrowsExceptionAsync<InvalidOperationException>(() => new ServicioPagoFacturaCompra(repo).Aplicar("1", "433", FACTURA, PorBanco(), "Aida"));
        }

        [TestMethod]
        public async Task Aplicar_LiquidandoConUnPagoMenor_SoloHastaDondeLlega()
        {
            var repo = new Repositorio { Movimiento = Pago(-70M), Vencimientos = { Vencimiento(1, 60M), Vencimiento(2, 60M), Vencimiento(3, 60M) } };

            PagoFacturaCompraDTO pago = await new ServicioPagoFacturaCompra(repo).Aplicar("1", "433", FACTURA, Con(), "Aida");

            CollectionAssert.AreEqual(new[] { "Liquidar 500-1", "Liquidar 500-2" }, repo.Escrituras, "No se contabiliza otro pago");
            Assert.AreEqual(110M, pago.PendienteFactura);
            Assert.IsNull(pago.AsientoPago);
            StringAssert.Contains(pago.Mensaje, "quedan pendientes 110,00 €");
        }

        [TestMethod]
        public async Task Aplicar_LaLiquidacionNoCambiaNada_LanzaLaPostcondicion()
        {
            var repo = new Repositorio { LiquidarNoHaceNada = true, Movimiento = Pago(-60M), Vencimientos = { Vencimiento(1, 60M) } };

            _ = await Assert.ThrowsExceptionAsync<PostcondicionIncumplidaException>(() => new ServicioPagoFacturaCompra(repo).Aplicar("1", "433", FACTURA, Con(), "Aida"));
        }

        [TestMethod]
        public async Task Aplicar_ElMovimientoYaNoTienePendiente_409YNoLiquida()
        {
            var repo = new Repositorio { Movimiento = Pago(0), Vencimientos = { Vencimiento(1, 60M) } };

            var ex = await Assert.ThrowsExceptionAsync<NestoBusinessException>(() => new ServicioPagoFacturaCompra(repo).Aplicar("1", "433", FACTURA, Con(), "Aida"));

            Assert.AreEqual(HttpStatusCode.Conflict, ex.StatusCode);
            Assert.AreEqual(ServicioPagoFacturaCompra.CODIGO_NO_SE_PUEDE, ex.Context.ErrorCode);
            Assert.AreEqual(0, repo.Escrituras.Count);
        }

        /// <summary>Único sitio de prdLiquidarProv en la API.</summary>
        [TestMethod]
        public void SoloUnSitioLlamaAPrdLiquidarProv()
        {
            string raiz = System.IO.Path.GetFullPath(System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..", "..", "..", "NestoAPI"));
            var llaman = System.IO.Directory.GetFiles(System.IO.Path.Combine(raiz, "Infraestructure"), "*.cs", System.IO.SearchOption.AllDirectories)
                .Concat(System.IO.Directory.GetFiles(System.IO.Path.Combine(raiz, "Controllers"), "*.cs", System.IO.SearchOption.AllDirectories))
                .Where(f => System.Text.RegularExpressions.Regex.IsMatch(System.IO.File.ReadAllText(f), @"EXEC\s+(@\w+\s*=\s*)?(dbo\.)?prdLiquidarProv", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
                .Select(System.IO.Path.GetFileName).ToList();

            CollectionAssert.AreEqual(new[] { "ProcedimientoLiquidarProveedor.cs" }, llaman);
        }
    }
}
