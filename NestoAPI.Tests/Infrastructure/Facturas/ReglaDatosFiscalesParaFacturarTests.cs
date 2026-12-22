using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Infraestructure.Clientes;
using NestoAPI.Infraestructure.Exceptions;
using NestoAPI.Infraestructure.Facturas;
using NestoAPI.Models;
using NestoAPI.Tests.Helpers;
using System.Collections.Generic;
using System.Data.Entity;
using System.Data.Entity.Infrastructure;
using System.Linq;
using System.Threading.Tasks;

namespace NestoAPI.Tests.Infrastructure.Facturas
{
    /// <summary>
    /// Factura CV2600877 (18/12/26, cliente 17159, pedido 933700; Carlos 21/12/26): la ficha principal tenía el nombre a NULL desde
    /// 2010, la factura se creó, PersistirDatosFiscalesFactura copió el nombre vacío y Verifactu la rechazó. Ahora no se factura.
    /// </summary>
    [TestClass]
    public class ReglaDatosFiscalesParaFacturarTests
    {
        private static List<FichaFiscalPrincipal> Ficha(string nombre, string nif, string contacto = "0  ")
            => new List<FichaFiscalPrincipal> { new FichaFiscalPrincipal { Contacto = contacto, Nombre = nombre, Nif = nif } };

        [TestMethod]
        public void Decidir_FichaPrincipalSinNombre_NoSeFactura_CasoCV2600877()
        {
            DecisionDatosFiscalesFactura d = ReglaDatosFiscalesParaFacturar.Decidir("17159     ", Ficha(null, "44148510X"));

            Assert.IsFalse(d.SePuedeFacturar);
            Assert.AreEqual(ReglaDatosFiscalesParaFacturar.CODIGO, d.Codigo);
            Assert.AreEqual("No se puede facturar al cliente 17159: su ficha principal (contacto 0) no tiene nombre fiscal, y la factura saldría " +
                "sin el nombre del cliente (Verifactu la rechaza). Escríbalo en la ficha del cliente y vuelva a facturar.", d.Motivo);
        }

        [TestMethod]
        public void Decidir_NombreEnBlancoOConElRellenoDelCenso_NoSeFactura()
        {
            Assert.AreEqual(ReglaDatosFiscalesParaFacturar.CODIGO, ReglaDatosFiscalesParaFacturar.Decidir("17159", Ficha("   ", "44148510X")).Codigo);
            Assert.AreEqual(ReglaDatosFiscalesParaFacturar.CODIGO, ReglaDatosFiscalesParaFacturar.Decidir("17159", Ficha("UNDEFINED", "44148510X")).Codigo);
        }

        [TestMethod]
        public void Decidir_SinNombreNiNif_LoDiceTodo()
        {
            StringAssert.Contains(ReglaDatosFiscalesParaFacturar.Decidir("17159", Ficha(null, null)).Motivo, "no tiene ni nombre fiscal ni NIF");
        }

        [TestMethod]
        public void Decidir_FacturaCompletaSinNif_NoSeFactura()
        {
            // Carlos 21/12/26, confirmado el 22/12/26: una factura completa no sale sin el NIF del cliente.
            DecisionDatosFiscalesFactura d = ReglaDatosFiscalesParaFacturar.Decidir("17159     ", Ficha("CENTRO DE ESTÉTICA", "  "));

            Assert.IsFalse(d.SePuedeFacturar);
            Assert.AreEqual(ReglaDatosFiscalesParaFacturar.CODIGO, d.Codigo);
            Assert.AreEqual("No se puede facturar al cliente 17159: su ficha principal (contacto 0) no tiene NIF, y una factura completa " +
                "tiene que llevarlo (Verifactu la rechaza sin él). Escríbalo en la ficha del cliente y vuelva a facturar.", d.Motivo);
            Assert.AreEqual(ReglaDatosFiscalesParaFacturar.CODIGO, ReglaDatosFiscalesParaFacturar.Decidir("17159", Ficha("CENTRO", null), exigeNif: true).Codigo);
        }

        [TestMethod]
        public void Decidir_SinNifCuandoNoSeExige_SeFacturaConAviso()
        {
            // Rectificativa, abono puro o empresa espejo: no se sabe con certeza que sea completa; se factura y se avisa, como antes.
            DecisionDatosFiscalesFactura d = ReglaDatosFiscalesParaFacturar.Decidir("17159", Ficha("CENTRO DE ESTÉTICA", "  "), exigeNif: false);

            Assert.IsTrue(d.SePuedeFacturar);
            StringAssert.Contains(d.AvisoSinNif, "no tiene NIF");
            StringAssert.Contains(d.AvisoSinNif, "17159");
        }

        [TestMethod]
        public void Decidir_SinNombreCuandoNoSeExigeNif_SigueSinFacturarse()
        {
            Assert.AreEqual(ReglaDatosFiscalesParaFacturar.CODIGO, ReglaDatosFiscalesParaFacturar.Decidir("17159", Ficha(null, null), exigeNif: false).Codigo);
        }

        [TestMethod]
        public void Decidir_ClienteDeFacturasSimplificadas_SinNifSeFactura()
        {
            // Las simplificadas (F2 sin destinatario) siguen saliendo sin NIF, como hoy.
            foreach (string cliente in Constantes.ClientesEspeciales.ClientesFacturaSimplificada)
            {
                DecisionDatosFiscalesFactura d = ReglaDatosFiscalesParaFacturar.Decidir(cliente + "  ", Ficha("FACT. SIMP.", null), exigeNif: true);
                Assert.IsTrue(d.SePuedeFacturar, cliente);
                Assert.IsNull(d.AvisoSinNif, cliente);
            }
        }

        [TestMethod]
        public void ExigeNif_SoloLaFacturaCompletaDeLaEmpresaPorDefectoConIva()
        {
            Assert.IsTrue(ReglaDatosFiscalesParaFacturar.ExigeNif("1  ", "G21", esRectificativa: false));
            Assert.IsTrue(ReglaDatosFiscalesParaFacturar.ExigeNif(null, "G21", esRectificativa: false), "sin empresa = la por defecto");
            Assert.IsFalse(ReglaDatosFiscalesParaFacturar.ExigeNif("1", "G21", esRectificativa: true), "rectificativa o abono puro");
            Assert.IsFalse(ReglaDatosFiscalesParaFacturar.ExigeNif("3", "G21", esRectificativa: false), "empresa espejo (serie GB)");
            Assert.IsFalse(ReglaDatosFiscalesParaFacturar.ExigeNif("1", null, esRectificativa: false), "sin IVA va a la espejo");
        }

        [TestMethod]
        public void Decidir_ConNombreYNif_SinAvisos()
        {
            DecisionDatosFiscalesFactura d = ReglaDatosFiscalesParaFacturar.Decidir("17159", Ficha("CENTRO DE ESTÉTICA", "44148510X"));

            Assert.IsTrue(d.SePuedeFacturar);
            Assert.IsNull(d.AvisoSinNif);
        }

        [TestMethod]
        public void Decidir_SinFichaPrincipal_ElMismoMensajeQueAntesDeCrearLaFactura()
        {
            DecisionDatosFiscalesFactura d = ReglaDatosFiscalesParaFacturar.Decidir("17159", new List<FichaFiscalPrincipal>());

            Assert.AreEqual(ReglaDatosFiscalesParaFacturar.CODIGO_SIN_PRINCIPAL, d.Codigo);
            Assert.AreEqual("No se encontró el cliente principal para el cliente 17159. Debe existir un contacto con ClientePrincipal = true para poder facturar.", d.Motivo);
        }

        [TestMethod]
        public void Decidir_VariasFichasPrincipales_ElMismoMensajeQueAntesDeCrearLaFactura()
        {
            var fichas = new List<FichaFiscalPrincipal>
            {
                new FichaFiscalPrincipal { Contacto = "0  ", Nombre = "A", Nif = "1" },
                new FichaFiscalPrincipal { Contacto = "2  ", Nombre = "A", Nif = "1" }
            };

            DecisionDatosFiscalesFactura d = ReglaDatosFiscalesParaFacturar.Decidir("17159", fichas);

            Assert.AreEqual(ReglaDatosFiscalesParaFacturar.CODIGO_VARIOS_PRINCIPALES, d.Codigo);
            Assert.AreEqual("El cliente 17159 tiene 2 contactos marcados como ClientePrincipal. Solo debe haber uno. Contactos: 0, 2", d.Motivo);
        }

        [TestMethod]
        public void Decidir_ClienteDeFacturasSimplificadas_NoNecesitaNombreNiNif()
        {
            // Público final (10458): va a Verifactu como F2, sin destinatario.
            Assert.IsTrue(ReglaDatosFiscalesParaFacturar.Decidir(Constantes.ClientesEspeciales.PUBLICO_FINAL, Ficha(null, null)).SePuedeFacturar);
        }

        [TestMethod]
        public void MotivoSaltoFinDeMes_SoloLaFaltaDeNombre()
        {
            Assert.IsNotNull(ReglaDatosFiscalesParaFacturar.MotivoSaltoFinDeMes("17159", Ficha(null, "44148510X")));
            StringAssert.Contains(ReglaDatosFiscalesParaFacturar.MotivoSaltoFinDeMes("17159", Ficha("CENTRO", null)), "no tiene NIF");
            Assert.IsNull(ReglaDatosFiscalesParaFacturar.MotivoSaltoFinDeMes("17159", Ficha("CENTRO", null), exigeNif: false), "en la espejo sin NIF se factura");
            Assert.IsNull(ReglaDatosFiscalesParaFacturar.MotivoSaltoFinDeMes("17159", null), "sin poder leer, decide CrearFactura");
            Assert.IsNull(ReglaDatosFiscalesParaFacturar.MotivoSaltoFinDeMes("17159", new List<FichaFiscalPrincipal>()),
                "sin ficha principal lo sigue diciendo CrearFactura");
        }

        // ----- En CrearFactura (el único sitio que llama a prdCrearFacturaVta) -----

        private static ServicioFacturas Servicio(CabPedidoVta pedido, List<FichaFiscalPrincipal> fichas, List<int> llamadasAlSP)
        {
            NVEntities db = A.Fake<NVEntities>();
            DbSet<CabPedidoVta> fakePedidos = A.Fake<DbSet<CabPedidoVta>>(o => o.Implements<IQueryable<CabPedidoVta>>().Implements<IDbAsyncEnumerable<CabPedidoVta>>());
            A.CallTo(() => db.CabPedidoVtas).Returns(fakePedidos);
            A.CallTo(() => fakePedidos.Include(A<string>.Ignored)).Returns(fakePedidos);
            IQueryable<CabPedidoVta> datos = new List<CabPedidoVta> { pedido }.AsQueryable();
            A.CallTo(() => ((IDbAsyncEnumerable<CabPedidoVta>)fakePedidos).GetAsyncEnumerator()).Returns(new TestDbAsyncEnumerator<CabPedidoVta>(datos.GetEnumerator()));
            A.CallTo(() => ((IQueryable<CabPedidoVta>)fakePedidos).Provider).Returns(new TestDbAsyncQueryProvider<CabPedidoVta>(datos.Provider));
            A.CallTo(() => ((IQueryable<CabPedidoVta>)fakePedidos).Expression).Returns(datos.Expression);
            A.CallTo(() => ((IQueryable<CabPedidoVta>)fakePedidos).ElementType).Returns(datos.ElementType);
            A.CallTo(() => ((IQueryable<CabPedidoVta>)fakePedidos).GetEnumerator()).Returns(datos.GetEnumerator());
            return new ServicioFacturas(db)
            {
                ClienteExigeSuPedido = (e, c) => false,
                RecalculoPreventivoLineas = _ => Task.FromResult(false),
                LectorFichasPrincipales = c => Task.FromResult(fichas),
                ProcedimientoCrearFacturaVta = (e, p, u) =>
                {
                    llamadasAlSP.Add(p);
                    throw new System.InvalidOperationException("SP falso: aquí se para el test");
                }
            };
        }

        private static CabPedidoVta PedidoCurso()
        {
            // El pedido 933700: un curso de 500 € en serie CV.
            return new CabPedidoVta
            {
                Empresa = "1",
                Número = 933700,
                Nº_Cliente = "17159",
                Contacto = "0",
                Vendedor = "NV",
                IVA = "G21",
                Serie = "CV",
                Periodo_Facturacion = Constantes.Pedidos.PERIODO_FACTURACION_NORMAL,
                LinPedidoVtas = new List<LinPedidoVta>
                {
                    new LinPedidoVta { Estado = Constantes.EstadosLineaVenta.ALBARAN, VtoBueno = true, Cantidad = 1, Precio = 500, Bruto = 500 }
                }
            };
        }

        [TestMethod]
        public async Task CrearFactura_FichaPrincipalSinNombre_400SinLlamarAlSP_CasoCV2600877()
        {
            var llamadas = new List<int>();
            ServicioFacturas servicio = Servicio(PedidoCurso(), Ficha(null, "44148510X"), llamadas);

            FacturacionException ex = await Assert.ThrowsExceptionAsync<FacturacionException>(() => servicio.CrearFactura("1", 933700, "Aida"));

            Assert.AreEqual(ReglaDatosFiscalesParaFacturar.CODIGO, ex.Context.ErrorCode);
            Assert.AreEqual(System.Net.HttpStatusCode.BadRequest, ex.StatusCode);
            StringAssert.Contains(ex.Message, "17159");
            Assert.AreEqual(0, llamadas.Count, "no se crea la factura");
        }

        [TestMethod]
        public async Task CrearFactura_SinFichaPrincipal_SeParaAntesDeCrearLaFactura()
        {
            var llamadas = new List<int>();
            ServicioFacturas servicio = Servicio(PedidoCurso(), new List<FichaFiscalPrincipal>(), llamadas);

            FacturacionException ex = await Assert.ThrowsExceptionAsync<FacturacionException>(() => servicio.CrearFactura("1", 933700, "Aida"));

            Assert.AreEqual(ReglaDatosFiscalesParaFacturar.CODIGO_SIN_PRINCIPAL, ex.Context.ErrorCode);
            Assert.AreEqual(0, llamadas.Count);
        }

        [TestMethod]
        public async Task CrearFactura_FacturaCompletaSinNif_400SinLlamarAlSP()
        {
            var llamadas = new List<int>();
            ServicioFacturas servicio = Servicio(PedidoCurso(), Ficha("CENTRO DE ESTÉTICA", null), llamadas);

            FacturacionException ex = await Assert.ThrowsExceptionAsync<FacturacionException>(() => servicio.CrearFactura("1", 933700, "Aida"));

            Assert.AreEqual(ReglaDatosFiscalesParaFacturar.CODIGO, ex.Context.ErrorCode);
            Assert.AreEqual(System.Net.HttpStatusCode.BadRequest, ex.StatusCode);
            StringAssert.Contains(ex.Message, "no tiene NIF");
            StringAssert.Contains(ex.Message, "17159");
            Assert.AreEqual(0, llamadas.Count, "no se crea la factura");
        }

        [TestMethod]
        public async Task CrearFactura_RectificativaSinNif_SeFacturaComoAntes()
        {
            // Puede heredar la marca «declarar como simplificada» de la factura que rectifica (R5 sin destinatario): no se bloquea.
            var llamadas = new List<int>();
            CabPedidoVta pedido = PedidoCurso();
            pedido.Serie = "RC";
            ServicioFacturas servicio = Servicio(pedido, Ficha("CENTRO DE ESTÉTICA", null), llamadas);

            _ = await Assert.ThrowsExceptionAsync<FacturacionException>(() => servicio.CrearFactura("1", 933700, "Aida"));

            CollectionAssert.AreEqual(new[] { 933700 }, llamadas, "sin NIF una rectificativa llega al procedimiento");
        }

        [TestMethod]
        public async Task CrearFactura_ClienteDeFacturasSimplificadasSinNif_SeFactura()
        {
            var llamadas = new List<int>();
            CabPedidoVta pedido = PedidoCurso();
            pedido.Nº_Cliente = Constantes.ClientesEspeciales.PUBLICO_FINAL;
            ServicioFacturas servicio = Servicio(pedido, Ficha("PÚBLICO FINAL", null), llamadas);

            _ = await Assert.ThrowsExceptionAsync<FacturacionException>(() => servicio.CrearFactura("1", 933700, "Aida"));

            CollectionAssert.AreEqual(new[] { 933700 }, llamadas);
        }

        [TestMethod]
        public async Task CrearFactura_NoSePuedeLeerLaFicha_SigueYDecideDespues()
        {
            var llamadas = new List<int>();
            ServicioFacturas servicio = Servicio(PedidoCurso(), null, llamadas);
            servicio.LectorFichasPrincipales = c => throw new System.InvalidOperationException("BD caída");

            _ = await Assert.ThrowsExceptionAsync<FacturacionException>(() => servicio.CrearFactura("1", 933700, "Aida"));

            CollectionAssert.AreEqual(new[] { 933700 }, llamadas);
        }

        // ----- La ficha principal no se guarda sin nombre -----

        [TestMethod]
        public void NombreFichaPrincipal_VacioEnLaPrincipal_NoSeGuarda()
        {
            string motivo = ReglaNombreFichaPrincipal.MotivoModificar(true, "  ", "17159", "0  ");

            Assert.AreEqual("El nombre de la ficha principal del cliente 17159 (contacto 0) no puede quedar vacío: es el nombre fiscal con el que " +
                "salen sus facturas. Escríbalo antes de guardar.", motivo);
            Assert.IsNotNull(ReglaNombreFichaPrincipal.MotivoModificar(true, null, "17159", "0"));
        }

        [TestMethod]
        public void NombreFichaPrincipal_OtrasFichasOConNombre_SeGuarda()
        {
            Assert.IsNull(ReglaNombreFichaPrincipal.MotivoModificar(false, null, "17159", "2"));
            Assert.IsNull(ReglaNombreFichaPrincipal.MotivoModificar(true, "CENTRO DE ESTÉTICA", "17159", "0"));
        }
    }
}
