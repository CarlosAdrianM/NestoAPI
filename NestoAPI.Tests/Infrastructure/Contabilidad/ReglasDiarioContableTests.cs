using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Infraestructure.Contabilidad.Diario;
using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Linq;

namespace NestoAPI.Tests.Infrastructure.Contabilidad
{
    /// <summary>Nesto#669: las reglas de la ventana «Diario» (guardar una línea, saber si otro ha tocado el diario y validar antes de contabilizar).</summary>
    [TestClass]
    public class ReglasDiarioContableTests
    {
        private static readonly DateTime DIA = new DateTime(2026, 12, 29);
        private int orden;

        private LineaDiarioDTO Linea(string cuenta, decimal debe, decimal haber, int? asiento = 1, string tipo = "1") => new LineaDiarioDTO
        {
            NumeroOrden = ++orden, Empresa = "1", Diario = "Carlos", TipoCuenta = tipo, TipoApunte = "0", Cuenta = cuenta, Concepto = "Prueba", Documento = "D1",
            Debe = debe, Haber = haber, ImporteApunte = debe - haber, Fecha = DIA, Asiento = asiento, Version = "V" + orden, Usuario = @"NUEVAVISION\Carlos"
        };

        private static FichasDiario Fichas() => new FichasDiario
        {
            LongitudCuenta = 8,
            Cuentas = new List<FichaCuentaDiario>
            {
                new FichaCuentaDiario { Empresa = "1", Cuenta = "57200013", Nombre = "CaixaBank" },
                new FichaCuentaDiario { Empresa = "1", Cuenta = "55500000", Nombre = "Pendiente" },
                new FichaCuentaDiario { Empresa = "1", Cuenta = "62900000", Nombre = "Otros gastos" },
                new FichaCuentaDiario { Empresa = "1", Cuenta = "55500049", Nombre = "La vieja", Estado = -1 },
                new FichaCuentaDiario { Empresa = "1", Cuenta = "572", Nombre = "Bancos" }
            },
            Clientes = new List<FichaCuentaDiario>
            {
                new FichaCuentaDiario { Empresa = "1", Cuenta = "15191", Contacto = "1", Nombre = "Otra dirección" },
                new FichaCuentaDiario { Empresa = "1", Cuenta = "15191", Contacto = "0", Nombre = "El Edén", Principal = true },
                new FichaCuentaDiario { Empresa = "1", Cuenta = "99", Contacto = "0", Nombre = "Anulada", Estado = -1, Principal = true }
            },
            Proveedores = new List<FichaCuentaDiario> { new FichaCuentaDiario { Empresa = "1", Cuenta = "433", Contacto = "0", Nombre = "Lisap", Principal = true } },
            FormasPago = new HashSet<string> { "TRN" }
        };

        private static readonly DiarioContableDTO NORMAL = new DiarioContableDTO { Empresa = "1", Numero = "Carlos" };
        private static readonly DiarioContableDTO PREDEFINIDO = new DiarioContableDTO { Empresa = "1", Numero = "_Nominas", Predefinido = true };
        private static readonly DiarioContableDTO CAJA = new DiarioContableDTO { Empresa = "1", Numero = "_Caja", Caja = true };

        private static ResultadoContabilizarDiario Validar(DiarioContableDTO diario, params LineaDiarioDTO[] lineas) => ReglasDiarioContable.Validar(diario, lineas, Fichas());

        private static void Falla(ResultadoContabilizarDiario r, LineaDiarioDTO linea, string texto)
        {
            Assert.IsFalse(r.Correcto);
            Assert.AreEqual(ReglasDiarioContable.CODIGO_ERRORES, r.Codigo);
            Assert.IsTrue(r.Errores.Any(e => e.NumeroOrden == linea.NumeroOrden && e.Mensaje.Contains(texto)), string.Join(" | ", r.Errores.Select(e => e.NumeroOrden + ": " + e.Mensaje)));
        }

        // ---- guardar

        [TestMethod]
        public void Guardar_DebeYHaberALaVez_No()
        {
            StringAssert.Contains(ReglasDiarioContable.PrepararParaGuardar(Linea("57200013", 10, 5)), "a la vez");
        }

        [TestMethod]
        public void Guardar_LimpiaBlancosRedondeaYDejaLaContrapartidaNula()
        {
            LineaDiarioDTO l = Linea(" 57200013 ", 10.126M, 0);
            l.Contrapartida = "  ";
            l.Concepto = null;
            l.Documento = null;
            l.TipoApunte = "";
            Assert.IsNull(ReglasDiarioContable.PrepararParaGuardar(l));
            Assert.AreEqual("57200013", l.Cuenta);
            Assert.AreEqual(10.13M, l.Debe);
            Assert.IsNull(l.Contrapartida);
            Assert.AreEqual(string.Empty, l.Concepto);
            Assert.AreEqual(string.Empty, l.Documento);
            Assert.AreEqual("0", l.TipoApunte);
        }

        [TestMethod]
        public void Guardar_LoQueNoCabeOTieneMalElTipoOElAno_No()
        {
            LineaDiarioDTO largo = Linea("57200013", 1, 0);
            largo.Concepto = new string('x', 51);
            StringAssert.Contains(ReglasDiarioContable.PrepararParaGuardar(largo), "50 caracteres");
            StringAssert.Contains(ReglasDiarioContable.PrepararParaGuardar(Linea("57200013", 1, 0, tipo: "7")), "tipo de cuenta");
            StringAssert.Contains(ReglasDiarioContable.PrepararParaGuardar(Linea("", 1, 0)), "cuenta");
            LineaDiarioDTO ano = Linea("57200013", 1, 0);
            ano.Fecha = new DateTime(206, 1, 1).AddYears(1600);
            StringAssert.Contains(ReglasDiarioContable.PrepararParaGuardar(ano), "revise el año");
        }

        [TestMethod]
        public void Fecha_LaMinimaDeLosPredefinidos_EsSinFechaYDeVuelta()
        {
            Assert.IsNull(ReglasDiarioContable.FechaParaMostrar(new DateTime(1753, 1, 1)));
            Assert.AreEqual(DIA, ReglasDiarioContable.FechaParaMostrar(DIA));
            Assert.AreEqual(new DateTime(1753, 1, 1), ReglasDiarioContable.FechaParaGuardar(null));
            LineaDiarioDTO dto = ReglasDiarioContable.ADto(new PreContabilidad { Empresa = "1", Fecha = new DateTime(1753, 1, 1), Nº_Cuenta = "57200013  " });
            Assert.IsNull(dto.Fecha);
            Assert.AreEqual("57200013", dto.Cuenta);
        }

        [TestMethod]
        public void IdaYVuelta_NoPierdeNada()
        {
            LineaDiarioDTO l = Linea("15191", 0, 12.5M, 4, "2");
            l.Contacto = "0"; l.Efecto = "1"; l.Contrapartida = "57200013"; l.Delegacion = "ALG"; l.FormaVenta = "VAR"; l.Departamento = "ADM"; l.CentroCoste = "CA";
            l.FechaVencimiento = DIA.AddDays(3); l.FormaPago = "TRN"; l.Vendedor = "NV"; l.Ccc = "1"; l.Liquidado = 123; l.Ruta = "FW"; l.CajaLiquidada = true;
            l.DocumentoProveedor = "F-1"; l.Origen = "1"; l.TipoRuta = "P"; l.FechaProveedor = DIA.AddDays(-1); l.Remesa = "7"; l.IvaClienteProveedor = "G21"; l.IvaProducto = "G21";
            var entidad = new PreContabilidad { Empresa = "1", Diario = "Carlos" };
            ReglasDiarioContable.Copiar(l, entidad);
            Assert.AreEqual(ReglasDiarioContable.Version(l), ReglasDiarioContable.ADto(entidad).Version);
        }

        // ---- dos usuarios

        [TestMethod]
        public void QueHaCambiado_LoMismo_Nada()
        {
            LineaDiarioDTO a = Linea("57200013", 1, 0), b = Linea("55500000", 0, 1);
            Assert.IsNull(ReglasDiarioContable.QueHaCambiado(new[] { a, b }.Select(EnPantalla), new[] { b, a }));
        }

        private static LineaEnPantallaDiario EnPantalla(LineaDiarioDTO l) => new LineaEnPantallaDiario { NumeroOrden = l.NumeroOrden, Version = l.Version };

        [TestMethod]
        public void QueHaCambiado_NuevaCambiadaBorradaOSinSaberlo_LoExplica()
        {
            LineaDiarioDTO a = Linea("57200013", 1, 0), b = Linea("55500000", 0, 1);
            b.Usuario = @"NUEVAVISION\Paloma";
            string nueva = ReglasDiarioContable.QueHaCambiado(new[] { EnPantalla(a) }, new[] { a, b });
            StringAssert.Contains(nueva, "hay 1 línea que usted no tenía en pantalla (de Paloma)");
            StringAssert.Contains(ReglasDiarioContable.QueHaCambiado(new[] { EnPantalla(a), EnPantalla(b) }, new[] { a }), "ya no está");
            LineaEnPantallaDiario vieja = EnPantalla(a);
            vieja.Version = "OTRA";
            StringAssert.Contains(ReglasDiarioContable.QueHaCambiado(new[] { vieja, EnPantalla(b) }, new[] { a, b }), "1 línea ha cambiado");
            StringAssert.Contains(ReglasDiarioContable.QueHaCambiado(null, new[] { a }), "Actualice");
        }

        // ---- contabilizar

        [TestMethod]
        public void Validar_Cuadrado_Correcto()
        {
            ResultadoContabilizarDiario r = Validar(NORMAL, Linea("57200013", 121, 0), Linea("55500000", 0, 121), Linea("57200013", 5, 0, 2), Linea("55500000", 0, 5, 2));
            Assert.IsTrue(r.Correcto, r.Mensaje);
            Assert.AreEqual(4, r.Lineas);
            Assert.AreEqual(2, r.Asientos);
        }

        [TestMethod]
        public void Validar_Descuadrado_DiceCuantoYDonde()
        {
            LineaDiarioDTO ultima = Linea("55500000", 0, 100);
            LineaDiarioDTO primera = Linea("57200013", 1221.5M, 0);
            Falla(Validar(NORMAL, primera, ultima), ultima, "El asiento 1 no cuadra: faltan 1.121,50 € en el haber.");
        }

        [TestMethod]
        public void Validar_ConContrapartida_NoSuma()
        {
            LineaDiarioDTO sola = Linea("57200013", 121, 0);
            sola.Contrapartida = "55500000";
            Assert.IsTrue(Validar(NORMAL, sola).Correcto);
        }

        [TestMethod]
        public void Validar_ElIvaTambienCuentaEnElCuadre()
        {
            LineaDiarioDTO conIva = Linea("55500000", 100, 0);
            conIva.ImporteIva = 21;
            conIva.ImporteApunte = 121;
            Assert.IsTrue(Validar(NORMAL, conIva, Linea("57200013", 0, 121)).Correcto);
        }

        [TestMethod]
        public void Validar_CuentasQueNoValen()
        {
            LineaDiarioDTO noExiste = Linea("11111111", 1, 0), anulada = Linea("55500049", 0, 1), mayor = Linea("572", 1, 0), contra = Linea("57200013", 1, 0);
            contra.Contrapartida = "55500049";
            ResultadoContabilizarDiario r = Validar(NORMAL, noExiste, anulada, mayor, contra);
            Falla(r, noExiste, "La cuenta 11111111 no existe");
            Falla(r, anulada, "(La vieja) está anulada");
            Falla(r, mayor, "es de mayor");
            Falla(r, contra, "Contrapartida: La cuenta 55500049");
        }

        [TestMethod]
        public void Validar_ClienteYProveedor()
        {
            LineaDiarioDTO cliente = Linea("15191", 1, 0, tipo: "2");
            cliente.Concepto = "el edén";
            LineaDiarioDTO proveedor = Linea("433", 0, 1, tipo: "3");
            proveedor.Contacto = "9";
            proveedor.TipoApunte = "4";
            LineaDiarioDTO anulado = Linea("99", 1, 0, 2, "2");
            ResultadoContabilizarDiario r = Validar(NORMAL, cliente, proveedor, anulado, Linea("57200013", 0, 1, 2));
            Falla(r, cliente, "Falta el contacto");
            Falla(r, cliente, "Falta la forma de pago");
            Falla(r, cliente, "El concepto no puede ser el nombre");
            Falla(r, proveedor, "no tiene el contacto 9");
            Falla(r, proveedor, "va de 0 a 3");
            Falla(r, proveedor, "delegación o la forma de venta");
            Falla(r, anulado, "El cliente 99 (Anulada) está anulado");

            LineaDiarioDTO bien = Linea("15191", 0, 50, tipo: "2");
            bien.Contacto = "0"; bien.FormaPago = "TRN"; bien.TipoApunte = "3";
            Assert.IsTrue(Validar(NORMAL, bien, Linea("57200013", 50, 0)).Correcto);
        }

        [TestMethod]
        public void Validar_GastoSinCentroDeCoste()
        {
            LineaDiarioDTO gasto = Linea("62900000", 1, 0);
            Falla(Validar(NORMAL, gasto, Linea("57200013", 0, 1)), gasto, "centro de coste");
            gasto.Delegacion = "ALG"; gasto.Departamento = "ADM"; gasto.CentroCoste = "CA";
            Assert.IsTrue(Validar(NORMAL, gasto, Linea("57200013", 0, 1)).Correcto);
        }

        [TestMethod]
        public void Validar_FechaYAsiento()
        {
            LineaDiarioDTO sinFecha = Linea("57200013", 1, 0), otraFecha = Linea("55500000", 0, 1), sinAsiento = Linea("55500000", 0, 1, null), delMismo = Linea("57200013", 0, 0.5M);
            sinFecha.Fecha = null;
            delMismo.Fecha = DIA.AddDays(1);
            ResultadoContabilizarDiario r = Validar(NORMAL, sinFecha, otraFecha, delMismo, sinAsiento);
            Falla(r, sinFecha, "Falta la fecha");
            Falla(r, delMismo, "fechas distintas");
            Falla(r, sinAsiento, "Falta el número de asiento");
        }

        [TestMethod]
        public void Validar_SinImporte_EnUnDiarioNormalEsUnErrorYEnUnoPredefinidoUnAviso()
        {
            LineaDiarioDTO vacia = Linea("57200013", 0, 0, 2);
            Falla(Validar(NORMAL, Linea("57200013", 1, 0), Linea("55500000", 0, 1), vacia), vacia, "se perdería");
            ResultadoContabilizarDiario r = Validar(PREDEFINIDO, Linea("57200013", 1, 0), Linea("55500000", 0, 1), vacia);
            Assert.IsTrue(r.Correcto);
            Assert.AreEqual(vacia.NumeroOrden, r.Avisos.Single().NumeroOrden);
            LineaDiarioDTO cliente = Linea("15191", 0, 0, 3, "2");
            Falla(Validar(PREDEFINIDO, cliente), cliente, "no tiene importe");
        }

        [TestMethod]
        public void Validar_DiarioDeCaja_SoloLasLiquidadas()
        {
            LineaDiarioDTO liquidada = Linea("57200013", 1, 0), suPareja = Linea("55500000", 0, 1), descuadrada = Linea("57200013", 7, 0, 2);
            Assert.AreEqual(ReglasDiarioContable.CODIGO_SIN_LINEAS, Validar(CAJA, liquidada, suPareja, descuadrada).Codigo);
            liquidada.CajaLiquidada = suPareja.CajaLiquidada = true;
            ResultadoContabilizarDiario r = Validar(CAJA, liquidada, suPareja, descuadrada);
            Assert.IsTrue(r.Correcto);
            Assert.AreEqual(2, r.Lineas);
        }

        [TestMethod]
        public void Resolver_SinContacto_ElPrincipal()
        {
            CuentaDiarioDTO c = ReglasDiarioContable.Resolver(new CuentaDiarioConsulta { TipoCuenta = "2", Cuenta = "15191" }, "1", Fichas());
            Assert.AreEqual("0", c.Contacto);
            Assert.AreEqual("El Edén", c.Nombre);
            Assert.IsNull(c.Mensaje);
        }

        // ---- permiso

        [TestMethod]
        public void Permiso_SoloLaFilaPropia_NiDireccionNiInformatica()
        {
            Assert.IsTrue(PermisoDiarioContable.PuedeUsar(Usuario(@"NUEVAVISION\Carlos"), u => u == "Carlos" ? "1" : null));
            Assert.IsFalse(PermisoDiarioContable.PuedeUsar(Usuario("Alfredo", "Dirección", "Informática"), u => "0"));
            Assert.IsFalse(PermisoDiarioContable.PuedeUsar(Usuario("Alfredo", "Dirección"), u => null));
            Assert.IsFalse(PermisoDiarioContable.PuedeUsar(null, u => "1"));
        }

        internal static System.Security.Principal.IPrincipal Usuario(string nombre, params string[] grupos)
            => new System.Security.Principal.GenericPrincipal(new System.Security.Principal.GenericIdentity(nombre), grupos);
    }
}
