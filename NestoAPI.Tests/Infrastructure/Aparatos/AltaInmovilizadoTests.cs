using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Controllers;
using NestoAPI.Infraestructure.Aparatos;
using NestoAPI.Infraestructure.Exceptions;
using NestoAPI.Infraestructure.Inmovilizados;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Claims;
using System.Threading.Tasks;
using System.Web.Http;
using System.Web.Http.Results;

namespace NestoAPI.Tests.Infrastructure.Aparatos
{
    /// <summary>NestoAPI#913 (30/12/26): pasar un producto a inmovilizado eligiendo la serie, y los avisos de cada registro (caso 1822 y 1828).</summary>
    [TestClass]
    public class AltaInmovilizadoTests
    {
        private const string P = "40252";
        private static readonly DateTime DIA = new DateTime(2026, 10, 1);

        private static CompraAparatoFila C(string serie, int cantidad = 1, string almacen = "ALG", int dias = 0)
            => new CompraAparatoFila { Empresa = "1", Pedido = 220000, Producto = P, NumeroSerie = serie, Cantidad = cantidad, Fecha = DIA.AddDays(dias), Proveedor = "433", NombreProveedor = "Depil", Almacen = almacen };

        private static VentaAparatoFila V(string serie) => new VentaAparatoFila { Empresa = "1", Pedido = 930000, Producto = P, NumeroSerie = serie, Cantidad = 1, FechaAlbaran = DIA.AddDays(5), Cliente = "15191", Almacen = "ALG" };

        private static RegistroAparatoDTO R(int numero, string serie, string inmovilizado = null, string cliente = null, string empresa = "1", string producto = P)
            => new RegistroAparatoDTO { Empresa = empresa, Numero = numero, Producto = producto, NumeroSerie = serie, Inmovilizado = inmovilizado, Cliente = cliente };

        private static InmovilizadoAparatoFila I(string numero, string descripcion, short estado = 0, string producto = null, string serie = null, string empresa = "1")
            => new InmovilizadoAparatoFila { Empresa = empresa, Numero = numero, Descripcion = descripcion, Estado = estado, Producto = producto, NumeroSerie = serie, FechaCreacion = DIA };

        private static DatosAparatos Datos() => new DatosAparatos
        {
            ColumnasAparatoEnInmovilizados = true,
            Productos = { new ProductoAparatoFila { Producto = P, Nombre = "DEPILADOR ELÉCTRICO DEPIBLEND", NecesitaNumSerie = true } }
        };

        private static DatosAltaInmovilizado Alta() => new DatosAltaInmovilizado
        {
            Grupos =
            {
                G("017", "Sistemas y programas informáticos", 36), G("018", "* Aparatos 24 meses viejo", 24), G("019", "Herramientas y útiles", 40, "22300001"),
                G("020", "Aparatos 24 meses", 24, "22300002"), G("021", "Aparatos 12 meses", 12, "22300003")
            },
            CentrosCoste = { new CentroCosteAltaInmovilizadoDTO { Codigo = "CA", Descripcion = "Central", Departamento = "ADM" } },
            Delegaciones = { new CodigoAltaInmovilizadoDTO { Codigo = "ALG" }, new CodigoAltaInmovilizadoDTO { Codigo = "ALC" } },
            Almacenes = { new AlmacenAltaFila { Almacen = "ALG", ConUbicaciones = true }, new AlmacenAltaFila { Almacen = "ALC" } },
            Stock = { S("1", "ALG", 2), S("3", "ALG", 1), S("1", "ALC", 1), S("3", "REI", 1) },
            Huecos = { H("001", 2) },
            PrecioMedio = 250.5M,
            Departamentos = { new DepartamentoAltaInmovilizadoDTO { Codigo = "ADM", Delegacion = "ALG" }, new DepartamentoAltaInmovilizadoDTO { Codigo = "ALM", Delegacion = "ALG" } },
            ProcedimientoPreparado = true,
            ProcedimientoConImputacion = true
        };

        private static GrupoInmovilizadoDTO G(string n, string d, int meses, string cuenta = "20600000") => new GrupoInmovilizadoDTO { Numero = n, Descripcion = d, Meses = meses, CuentaInmovilizado = cuenta, TieneCoeficiente = true };
        private static StockAltaFila S(string e, string a, int c) => new StockAltaFila { Empresa = e, Almacen = a, Cantidad = c };
        private static HuecoAltaDTO H(string columna, int c) => new HuecoAltaDTO { Almacen = "ALG", Pasillo = "008", Fila = "001", Columna = columna, Cantidad = c };

        private static PeticionAltaInmovilizadoDTO Pet(string serie = "101266") => new PeticionAltaInmovilizadoDTO { Producto = P, NumeroSerie = serie, Almacen = "alg", CentroCoste = "ca" };

        private static void Rechaza(string codigo, HttpStatusCode estado, PeticionAltaInmovilizadoDTO peticion, DatosAparatos datos, DatosAltaInmovilizado alta, params string[] contiene)
        {
            NestoBusinessException ex = Assert.ThrowsException<NestoBusinessException>(() => ReglaAltaInmovilizado.Planificar(peticion, datos, alta));
            Assert.AreEqual(codigo, ex.GetErrorCode(), ex.Message);
            Assert.AreEqual(estado, ex.StatusCode);
            foreach (string t in contiene)
            {
                StringAssert.Contains(ex.Message, t);
            }
        }

        // ---------------------------------------------------------------- descripción y grupo

        [TestMethod]
        public void Descripcion_CabeJusta_YLaLeeLaEtiqueta()
        {
            string d = ReglaDescripcionInmovilizado.Componer("DEPILADOR ELÉCTRICO DEPIBLEND", P, "101266");
            Assert.AreEqual("DEPILADOR ELÉCTRICO DEPIBLEND ref.40252 n/s 101266", d);
            Assert.AreEqual(50, d.Length);
            Assert.AreEqual("101266", ReglaDescripcionEtiquetaInmovilizado.SerieEscrita(d));
            Assert.AreEqual(P, ReglaDescripcionEtiquetaInmovilizado.ReferenciaEscrita(d));
        }

        [TestMethod]
        public void Descripcion_SeRecortaElNombreNuncaLaSerie()
        {
            string d = ReglaDescripcionInmovilizado.Componer("RADIOFRECUENCIA FACIAL Y CORPORAL", "44276", "SHE-RFS009-2511111");
            Assert.IsTrue(d.Length <= 50, d);
            StringAssert.EndsWith(d, " ref.44276 n/s SHE-RFS009-2511111");
            string larga = new string('9', 30);
            d = ReglaDescripcionInmovilizado.Componer("RADIOFRECUENCIA", "123456789012345", larga);
            Assert.AreEqual("RADIOFRECUENCIA n/s " + larga, d);
        }

        [TestMethod]
        public void Grupo_SegunLosMesesDelAlquiler()
        {
            List<GrupoInmovilizadoDTO> grupos = Alta().Grupos;
            Assert.AreEqual("021", ReglaGrupoInmovilizado.Proponer(grupos, 12, out _).Numero);
            Assert.AreEqual("020", ReglaGrupoInmovilizado.Proponer(grupos, 24, out _).Numero, "El antiguo con «*» no");
            Assert.AreEqual("019", ReglaGrupoInmovilizado.Proponer(grupos, null, out _).Numero);
            Assert.AreEqual("019", ReglaGrupoInmovilizado.Proponer(grupos, 36, out string motivo).Numero, "El de 36 es de programas informáticos");
            StringAssert.Contains(motivo, "36 meses");
            _ = ReglaGrupoInmovilizado.Proponer(grupos, null, out motivo);
            StringAssert.Contains(motivo, "40 meses");
            Assert.IsFalse(ReglaGrupoInmovilizado.Elegibles(grupos).Any(g => g.Numero == "018"));
        }

        // ---------------------------------------------------------------- candidatos

        [TestMethod]
        public void Candidatos_SoloLoQueEstaEnStockYEnNingunInmovilizado()
        {
            DatosAparatos datos = Datos();
            datos.Compras.AddRange(new[] { C("LIBRE"), C("OTRA", almacen: "ALC"), C("VENDIDA"), C("101266"), C("ANULADO"), C("ENLAZADA"), C("DEVUELTA"), C("DEVUELTA", -1, dias: 3) });
            datos.Ventas.Add(V("VENDIDA"));
            datos.NumerosSerie.Add(new NumeroSerieFila { Producto = P, NumeroSerie = "SOLOTABLA" });
            datos.Registros.AddRange(new[] { R(1, "LIBRE", cliente: "15191"), R(2, "ENLAZADA", "1500") });
            datos.Inmovilizados.AddRange(new[] { I("1828", "DEPIBLEND ref.40252 n/s 101266"), I("1700", "DEPIBLEND ref.40252 n/s ANULADO", -1), I("1701", "OTRO ref.99999 n/s LIBRE") });

            CandidatosInmovilizadoDTO r = ReglaAltaInmovilizado.Candidatos(P, "ALC", datos, Alta());

            CollectionAssert.AreEqual(new[] { "OTRA", "ANULADO", "LIBRE", "SOLOTABLA" }, r.Series.Select(s => s.NumeroSerie).ToList(), "Primero la del almacén pedido");
            SerieCandidataDTO libre = r.Series.Single(s => s.NumeroSerie == "LIBRE");
            Assert.AreEqual(1, libre.Registro);
            StringAssert.Contains(libre.Aviso, "cliente 15191");
            StringAssert.Contains(libre.Situacion, "Depil");
            Assert.AreEqual("ALC", r.AlmacenPropuesto);
            Assert.AreEqual(1, r.Stock.Count);
        }

        [TestMethod]
        public void Candidatos_StockDeAlgSumaLasEmpresas1Y3()
        {
            CandidatosInmovilizadoDTO r = ReglaAltaInmovilizado.Candidatos(P, null, Datos(), Alta());
            StockAltaInmovilizadoDTO alg = r.Stock.First();
            Assert.AreEqual("ALG", alg.Almacen);
            Assert.AreEqual(3, alg.Cantidad);
            Assert.AreEqual(2, alg.CantidadEmpresa1);
            Assert.AreEqual("008-001-001", alg.Huecos.Single().Texto);
            StringAssert.Contains(r.Avisos.Single(), "escríbala a mano");
        }

        [TestMethod]
        public void Candidatos_ElAlmacenSoloSeProponeSiNoHayOtro()
        {
            DatosAltaInmovilizado alta = Alta();
            Assert.IsNull(ReglaAltaInmovilizado.Candidatos(P, null, Datos(), alta).AlmacenPropuesto, "Hay varios: lo elige la persona");
            alta.Stock.RemoveAll(s => s.Almacen != "REI");
            alta.Stock.Add(S("1", "ALG", -1));
            Assert.AreEqual("REI", ReglaAltaInmovilizado.Candidatos(P, null, Datos(), alta).AlmacenPropuesto);
            alta.Stock.RemoveAll(s => s.Almacen == "REI");
            CandidatosInmovilizadoDTO sinStock = ReglaAltaInmovilizado.Candidatos(P, null, Datos(), alta);
            Assert.IsNull(sinStock.AlmacenPropuesto);
            Assert.IsTrue(sinStock.Avisos.Any(a => a.StartsWith("No hay stock")));
        }

        [TestMethod]
        public void Plan_ExpuestoEnReina_SinRegistroNiCliente_DelegacionDelAlmacenYCentroCA()
        {
            DatosAparatos datos = Datos();
            datos.Compras.Add(C("EXPO-1", almacen: "REI"));
            DatosAltaInmovilizado alta = Alta();
            alta.Delegaciones.Add(new CodigoAltaInmovilizadoDTO { Codigo = "REI" });
            alta.CentrosCoste.Add(new CentroCosteAltaInmovilizadoDTO { Codigo = "DS", Departamento = "COM" });
            alta.Stock.Add(S("1", "REI", 1));
            var peticion = new PeticionAltaInmovilizadoDTO { Producto = P, NumeroSerie = "EXPO-1", Almacen = "REI" };

            ResultadoAltaInmovilizadoDTO p = ReglaAltaInmovilizado.Planificar(peticion, datos, alta);

            Assert.IsTrue(p.SePuedeCrear);
            Assert.AreEqual("REI|CA|019|40", $"{p.Delegacion}|{p.CentroCoste}|{p.Grupo}|{p.Meses}");
            Assert.IsNull(p.Registro);
            StringAssert.Contains(string.Join(" ", p.Avisos), "No hace falta para crearlo");

            peticion.Delegacion = "ALG";
            peticion.CentroCoste = "DS";
            p = ReglaAltaInmovilizado.Planificar(peticion, datos, alta);
            Assert.AreEqual("ALG|DS", $"{p.Delegacion}|{p.CentroCoste}", "Se pueden cambiar");
        }

        [TestMethod]
        public void Plan_Imputacion_DepartamentoPorDefectoIndicadoYSinElScript()
        {
            DatosAparatos datos = Datos();
            datos.Compras.Add(C("101266"));
            DatosAltaInmovilizado alta = Alta();
            PeticionAltaInmovilizadoDTO peticion = Pet();

            ResultadoAltaInmovilizadoDTO p = ReglaAltaInmovilizado.Planificar(peticion, datos, alta);
            Assert.AreEqual("ADM", p.Departamento);
            Assert.IsTrue(p.ImputaElAsiento);
            StringAssert.Contains(string.Join(" ", p.Pasos), "delegación ALG, centro de coste CA y departamento ADM");
            peticion.Departamento = "alm";
            Assert.AreEqual("ALM", ReglaAltaInmovilizado.Planificar(peticion, datos, alta).Departamento);

            // Carlos 30/12/26: el del centro de coste, aunque la delegación no lo tenga; el indicado se respeta y se avisa
            peticion.Delegacion = "ALC";
            p = ReglaAltaInmovilizado.Planificar(peticion, datos, alta);
            Assert.AreEqual("ALC|ALM", $"{p.Delegacion}|{p.Departamento}");
            Assert.IsTrue(p.Avisos.Any(a => a.Contains("ALM no existe en la delegación ALC")));
            foreach (string sinCambiarlo in new[] { null, " ", "adm" })
            {
                peticion.Departamento = sinCambiarlo;
                p = ReglaAltaInmovilizado.Planificar(peticion, datos, alta);
                Assert.AreEqual("ALC|ADM", $"{p.Delegacion}|{p.Departamento}");
                Assert.IsFalse(p.Avisos.Any(a => a.Contains("departamento")));
            }
            peticion.Departamento = "ADMI";
            Rechaza(CodigosAltaInmovilizado.DATOS_INCOMPLETOS, HttpStatusCode.BadRequest, peticion, datos, alta, "ADMI", "3 caracteres");

            // El departamento sigue al centro elegido; si no lo tiene en su ficha, hay que decirlo: vacío nunca
            alta.CentrosCoste.Add(new CentroCosteAltaInmovilizadoDTO { Codigo = "DS", Departamento = "COM" });
            alta.CentrosCoste.Add(new CentroCosteAltaInmovilizadoDTO { Codigo = "SD", Departamento = "   " });
            peticion.Departamento = null;
            peticion.CentroCoste = "DS";
            Assert.AreEqual("COM", ReglaAltaInmovilizado.Planificar(peticion, datos, alta).Departamento);
            peticion.CentroCoste = "SD";
            Rechaza(CodigosAltaInmovilizado.DATOS_INCOMPLETOS, HttpStatusCode.BadRequest, peticion, datos, alta, "SD", "departamento");
            peticion.Departamento = "ALM";
            Assert.AreEqual("ALM", ReglaAltaInmovilizado.Planificar(peticion, datos, alta).Departamento);
            peticion.CentroCoste = "NO";
            Rechaza(CodigosAltaInmovilizado.DATOS_INCOMPLETOS, HttpStatusCode.BadRequest, peticion, datos, alta, "NO", "no existe o está anulado");
            peticion.CentroCoste = null;

            alta.ProcedimientoConImputacion = false;
            p = ReglaAltaInmovilizado.Planificar(peticion, datos, alta);
            Assert.IsTrue(p.SePuedeCrear, "Como ahora");
            Assert.IsFalse(p.ImputaElAsiento);
            CollectionAssert.Contains(p.Avisos, ReglaAltaInmovilizado.SIN_IMPUTACION);
        }

        [TestMethod]
        public async Task Grupos_ProponenElCentroCA_SiExiste()
        {
            DatosAltaInmovilizado alta = Alta();
            Assert.AreEqual("CA", (await Servicio(null, alta).Grupos(null)).CentroCostePropuesto);
            Assert.AreEqual("ADM", (await Servicio(null, alta).Grupos(null)).DepartamentoPropuesto);
            Assert.AreEqual("ADM", (await Servicio(null, alta).Grupos(null)).CentrosCoste.Single().Departamento);
            alta.CentrosCoste.Clear();
            Assert.IsNull((await Servicio(null, alta).Grupos(null)).CentroCostePropuesto);
            Assert.IsNull((await Servicio(null, alta).Grupos(null)).DepartamentoPropuesto);
        }

        // ---------------------------------------------------------------- el plan

        [TestMethod]
        public void Plan_Completo()
        {
            DatosAparatos datos = Datos();
            datos.Compras.Add(C("101266"));
            datos.Registros.Add(R(2042, "101266"));
            PeticionAltaInmovilizadoDTO peticion = Pet(" 101266 ");
            peticion.Meses = 12;

            ResultadoAltaInmovilizadoDTO p = ReglaAltaInmovilizado.Planificar(peticion, datos, Alta());

            Assert.IsTrue(p.Ensayo && p.SePuedeCrear && p.SerieConocida);
            Assert.AreEqual("DEPILADOR ELÉCTRICO DEPIBLEND ref.40252 n/s 101266", p.Descripcion);
            Assert.AreEqual("021", p.Grupo);
            Assert.AreEqual(12, p.Meses);
            Assert.AreEqual("22300003", p.CuentaInmovilizado);
            Assert.AreEqual("008-001-001", p.Hueco);
            Assert.AreEqual(3, p.StockAntes);
            Assert.AreEqual(2, p.StockDespues);
            Assert.AreEqual("ALG", p.Delegacion);
            Assert.AreEqual(2042, p.Registro);
            Assert.AreEqual(5, p.Pasos.Count);
            Assert.IsNull(p.Inmovilizado);
        }

        [TestMethod]
        public void Plan_SerieEnOtroInmovilizado_PorTextoYPorColumna()
        {
            DatosAparatos datos = Datos();
            datos.Compras.Add(C("101266"));
            datos.Inmovilizados.Add(I("1828", "DEPILADOR ELÉCTRICO DEPIBLEND ref.40252 n/s 101266"));
            Rechaza(CodigosAltaInmovilizado.SERIE_EN_OTRO, HttpStatusCode.Conflict, Pet(), datos, Alta(), "1828");
            datos.Inmovilizados[0] = I("1828", "Sin serie escrita", producto: P, serie: "101266");
            Rechaza(CodigosAltaInmovilizado.SERIE_EN_OTRO, HttpStatusCode.Conflict, Pet(), datos, Alta(), "1828");
            // Confirmar no lo salta
            PeticionAltaInmovilizadoDTO confirmada = Pet();
            confirmada.ConfirmarSerieNoConocida = true;
            Rechaza(CodigosAltaInmovilizado.SERIE_EN_OTRO, HttpStatusCode.Conflict, confirmada, datos, Alta());
            datos.Inmovilizados[0].Estado = -1;
            Assert.AreEqual("101266", ReglaAltaInmovilizado.Planificar(Pet(), datos, Alta()).NumeroSerie);
        }

        [TestMethod]
        public void Plan_SerieVendida_NoSePuedeNiConfirmando()
        {
            DatosAparatos datos = Datos();
            datos.Compras.Add(C("101266"));
            datos.Ventas.Add(V("101266"));
            PeticionAltaInmovilizadoDTO peticion = Pet();
            peticion.ConfirmarSerieNoConocida = true;
            Rechaza(CodigosAltaInmovilizado.SERIE_NO_EN_STOCK, HttpStatusCode.Conflict, peticion, datos, Alta(), "Vendido al cliente 15191");
        }

        [TestMethod]
        public void Plan_SerieDesconocida_SoloConfirmando()
        {
            DatosAparatos datos = Datos();
            datos.Compras.Add(C("0101266"));
            Rechaza(CodigosAltaInmovilizado.SERIE_NO_CONOCIDA, HttpStatusCode.Conflict, Pet(), datos, Alta(), "0101266");
            PeticionAltaInmovilizadoDTO peticion = Pet();
            peticion.ConfirmarSerieNoConocida = true;
            ResultadoAltaInmovilizadoDTO p = ReglaAltaInmovilizado.Planificar(peticion, datos, Alta());
            Assert.IsFalse(p.SerieConocida);
            Assert.IsNull(p.Registro);
            Assert.IsTrue(p.Avisos.Any(a => a.Contains("no consta")));
        }

        [TestMethod]
        public void Plan_StockYHuecos()
        {
            DatosAparatos datos = Datos();
            datos.Compras.Add(C("101266"));
            PeticionAltaInmovilizadoDTO rei = Pet();
            rei.Almacen = "REI";
            rei.Delegacion = "ALG";
            Rechaza(CodigosAltaInmovilizado.SIN_STOCK, HttpStatusCode.Conflict, rei, datos, Alta(), "empresa 1");
            DatosAltaInmovilizado sinNada = Alta();
            sinNada.Stock.Clear();
            Rechaza(CodigosAltaInmovilizado.SIN_STOCK, HttpStatusCode.Conflict, Pet(), datos, sinNada, "No hay stock");
            DatosAltaInmovilizado dosHuecos = Alta();
            dosHuecos.Huecos.Add(H("002", 1));
            Rechaza(CodigosAltaInmovilizado.HUECO_SIN_ELEGIR, HttpStatusCode.Conflict, Pet(), datos, dosHuecos, "008-001-002");
            PeticionAltaInmovilizadoDTO conHueco = Pet();
            conHueco.Pasillo = "008"; conHueco.Fila = "001"; conHueco.Columna = "002";
            Assert.AreEqual("008-001-002", ReglaAltaInmovilizado.Planificar(conHueco, datos, dosHuecos).Hueco);
            Rechaza(CodigosAltaInmovilizado.SIN_STOCK, HttpStatusCode.Conflict, conHueco, datos, Alta(), "008-001-002");
            PeticionAltaInmovilizadoDTO alc = Pet();
            alc.Almacen = "ALC";
            Assert.IsNull(ReglaAltaInmovilizado.Planificar(alc, datos, Alta()).Hueco, "ALC no tiene ubicaciones");
        }

        [TestMethod]
        public void Plan_RegistroDeOtraSerieOYaEnlazadoORepetido()
        {
            DatosAparatos datos = Datos();
            datos.Compras.Add(C("101266"));
            datos.Registros.Add(R(1716, "99236"));
            PeticionAltaInmovilizadoDTO peticion = Pet();
            peticion.Registro = 1716;
            Rechaza(CodigosAltaInmovilizado.REGISTRO_NO_ENLAZABLE, HttpStatusCode.Conflict, peticion, datos, Alta(), "1716");
            datos.Registros.Add(R(2042, "101266", "1500"));
            Rechaza(CodigosAltaInmovilizado.REGISTRO_NO_ENLAZABLE, HttpStatusCode.Conflict, Pet(), datos, Alta(), "1500");
            datos.Registros[1].Inmovilizado = null;
            datos.Registros.Add(R(2043, "101266"));
            Rechaza(CodigosAltaInmovilizado.REGISTRO_NO_ENLAZABLE, HttpStatusCode.Conflict, Pet(), datos, Alta(), "2042", "2043");
            peticion.Registro = 2043;
            Assert.AreEqual(2043, ReglaAltaInmovilizado.Planificar(peticion, datos, Alta()).Registro);
        }

        [TestMethod]
        public void Plan_DatosQueFaltan_400()
        {
            DatosAparatos datos = Datos();
            datos.Compras.Add(C("101266"));
            foreach (Action<PeticionAltaInmovilizadoDTO> quitar in new Action<PeticionAltaInmovilizadoDTO>[]
                { p => p.NumeroSerie = " ", p => p.Almacen = null, p => p.CentroCoste = "ZZ", p => p.Grupo = "999", p => p.Grupo = "018", p => p.Delegacion = "ZZ", p => p.NumeroSerie = new string('1', 31) })
            {
                PeticionAltaInmovilizadoDTO peticion = Pet();
                quitar(peticion);
                Rechaza(CodigosAltaInmovilizado.DATOS_INCOMPLETOS, HttpStatusCode.BadRequest, peticion, datos, Alta());
            }
            PeticionAltaInmovilizadoDTO otro = Pet();
            otro.Producto = "1";
            Rechaza(CodigosAltaInmovilizado.PRODUCTO_NO_EXISTE, HttpStatusCode.NotFound, otro, datos, Alta());
        }

        // ---------------------------------------------------------------- servicio y controlador

        private static ServicioAltaInmovilizado Servicio(IEscritorAltaInmovilizado escritor, DatosAltaInmovilizado alta = null)
        {
            DatosAparatos datos = Datos();
            datos.Compras.Add(C("101266"));
            ILectorAparatos aparatos = A.Fake<ILectorAparatos>();
            ILectorAltaInmovilizado lector = A.Fake<ILectorAltaInmovilizado>();
            A.CallTo(() => aparatos.Leer(A<FiltroAparatos>._)).Returns(datos);
            A.CallTo(() => lector.Leer(A<string>._)).Returns(alta ?? Alta());
            return new ServicioAltaInmovilizado(aparatos, lector, escritor ?? A.Fake<IEscritorAltaInmovilizado>());
        }

        private static AparatosController Controlador(IServicioAltaInmovilizado servicio, params Claim[] claims)
            => new AparatosController(A.Fake<ILectorAparatos>(), null, servicio)
            {
                Request = new HttpRequestMessage(),
                Configuration = new HttpConfiguration(),
                User = new ClaimsPrincipal(new ClaimsIdentity(claims.Concat(new[] { new Claim(ClaimTypes.Name, "Paloma") }), "Bearer"))
            };

        [TestMethod]
        public void PuedeCrear_AdministracionDireccionEInformatica_NiAlmacenNiCompras()
        {
            foreach (string grupo in new[] { "Administración", "Dirección", "Informática" })
            {
                Assert.IsTrue(((OkNegotiatedContentResult<bool>)Controlador(null, new Claim(ClaimTypes.Role, grupo)).GetPuedeCrear()).Content, grupo);
            }
            foreach (string grupo in new[] { "Almacén", "Compras" })
            {
                Assert.IsFalse(((OkNegotiatedContentResult<bool>)Controlador(null, new Claim(ClaimTypes.Role, grupo)).GetPuedeCrear()).Content, grupo);
            }
        }

        [TestMethod]
        public async Task Controlador_AlmacenYClienteDeLaTienda_403SinLeerNada()
        {
            foreach (Claim[] claims in new[] { new[] { new Claim(ClaimTypes.Role, "Almacén") }, new[] { new Claim("cliente", "15191"), new Claim(ClaimTypes.Role, "Administración") } })
            {
                IServicioAltaInmovilizado servicio = A.Fake<IServicioAltaInmovilizado>();
                AparatosController c = Controlador(servicio, claims);
                foreach (IHttpActionResult r in new[] { await c.GetCandidatosInmovilizado(P), await c.GetGruposInmovilizado(12), await c.PostCrearInmovilizado(Pet(), false) })
                {
                    Assert.AreEqual(HttpStatusCode.Forbidden, ((NegotiatedContentResult<HttpError>)r).StatusCode);
                }
                A.CallTo(servicio).MustNotHaveHappened();
            }
        }

        [TestMethod]
        public async Task Controlador_Crear_PorDefectoEsEnsayo()
        {
            IEscritorAltaInmovilizado escritor = A.Fake<IEscritorAltaInmovilizado>();
            var ok = (OkNegotiatedContentResult<ResultadoAltaInmovilizadoDTO>)await Controlador(Servicio(escritor), new Claim(ClaimTypes.Role, "Administración")).PostCrearInmovilizado(Pet());
            Assert.IsTrue(ok.Content.Ensayo);
            A.CallTo(escritor).MustNotHaveHappened();
            _ = await Controlador(Servicio(escritor), new Claim(ClaimTypes.Role, "Administración")).PostCrearInmovilizado(Pet(), false);
            A.CallTo(() => escritor.Crear(A<Func<Task<ResultadoAltaInmovilizadoDTO>>>._, A<string>.That.Contains("Paloma"))).MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public async Task SinElScript_ElEnsayoAvisa_YCrearDa503()
        {
            IEscritorAltaInmovilizado escritor = A.Fake<IEscritorAltaInmovilizado>();
            DatosAltaInmovilizado alta = Alta();
            alta.ProcedimientoPreparado = false;
            ResultadoAltaInmovilizadoDTO ensayo = await Servicio(escritor, alta).Crear(Pet(), true, "Paloma");
            Assert.IsFalse(ensayo.SePuedeCrear);
            Assert.IsTrue(ensayo.Avisos.Any(a => a.Contains("Issue913c")));
            NestoBusinessException ex = await Assert.ThrowsExceptionAsync<NestoBusinessException>(() => Servicio(escritor, alta).Crear(Pet(), false, "Paloma"));
            Assert.AreEqual(CodigosAltaInmovilizado.SIN_SCRIPT, ex.GetErrorCode());
            Assert.AreEqual(HttpStatusCode.ServiceUnavailable, ex.StatusCode);
            A.CallTo(escritor).MustNotHaveHappened();
        }

        // ---------------------------------------------------------------- avisos por registro

        private static DatosAparatos Caso1822y1828()
        {
            DatosAparatos datos = Datos();
            datos.Registros.AddRange(new[] { R(1716, "99236", "1822", "11111"), R(2042, "101266", "1828", "22222") });
            datos.Inmovilizados.AddRange(new[] { I("1822", "DEPILADOR ELÉCTRICO DEPIBLEND ref.40252 n/s 101266"), I("1828", "DEPILADOR ELÉCTRICO DEPIBLEND ref.40252 n/s 101266") });
            return datos;
        }

        private static string Texto(List<AvisosRegistroAparatoDTO> avisos, int registro, MotivoDescuadreAparato motivo)
            => avisos.SingleOrDefault(a => a.Registro == registro)?.Avisos.SingleOrDefault(a => a.Motivo == motivo)?.Texto;

        [TestMethod]
        public void Avisos_Caso1822y1828_LosDosRepetidaYEl1716NoCoincide()
        {
            List<AvisosRegistroAparatoDTO> r = ReglaAvisosAparatos.Calcular(Caso1822y1828());

            Assert.AreEqual("La misma serie (101266) figura en el inmovilizado 1828.", Texto(r, 1716, MotivoDescuadreAparato.SerieRepetidaEnInmovilizado));
            Assert.AreEqual("La misma serie (101266) figura en el inmovilizado 1822.", Texto(r, 2042, MotivoDescuadreAparato.SerieRepetidaEnInmovilizado));
            Assert.AreEqual("La serie del registro es 99236, pero la del inmovilizado 1822 es 101266.", Texto(r, 1716, MotivoDescuadreAparato.SerieNoCoincideConInmovilizado));
            Assert.IsNull(Texto(r, 2042, MotivoDescuadreAparato.SerieNoCoincideConInmovilizado));
            Assert.IsNotNull(Texto(r, 2042, MotivoDescuadreAparato.InmovilizadoSinSerie));
        }

        [TestMethod]
        public void Avisos_Caso1822y1828_Corregido_SinAvisosDeSerie()
        {
            DatosAparatos datos = Caso1822y1828();
            datos.Inmovilizados[0] = I("1822", "DEPILADOR ELÉCTRICO DEPIBLEND ref.40252 n/s 99236", producto: P, serie: "99236");
            datos.Inmovilizados[1] = I("1828", "DEPILADOR ELÉCTRICO DEPIBLEND ref.40252 n/s 101266", producto: P, serie: "101266");
            List<AvisosRegistroAparatoDTO> r = ReglaAvisosAparatos.Calcular(datos);
            Assert.IsFalse(r.SelectMany(a => a.Avisos).Any(a => a.Motivo == MotivoDescuadreAparato.SerieRepetidaEnInmovilizado
                || a.Motivo == MotivoDescuadreAparato.SerieNoCoincideConInmovilizado || a.Motivo == MotivoDescuadreAparato.InmovilizadoSinSerie));
        }

        [TestMethod]
        public void Avisos_NoEsRepetida_AnuladoOtroProductoOtraEmpresaNiMismoPrincipio()
        {
            DatosAparatos datos = Datos();
            datos.Registros.Add(R(1, "SHE 001", "10"));
            datos.Inmovilizados.AddRange(new[]
            {
                I("10", "DEPIBLEND ref.40252 n/s SHE 001"), I("11", "DEPIBLEND ref.40252 n/s SHE 001", -1), I("12", "OTRO ref.99999 n/s SHE 001"),
                I("13", "DEPIBLEND ref.40252 n/s SHE 001", empresa: "3"), I("14", "DEPIBLEND ref.40252 n/s SHE 002")
            });
            Assert.IsNull(Texto(ReglaAvisosAparatos.Calcular(datos), 1, MotivoDescuadreAparato.SerieRepetidaEnInmovilizado));
        }

        [TestMethod]
        public void Avisos_TambienLosDelInformeDeDescuadres_YFiltraPorCliente()
        {
            DatosAparatos datos = Caso1822y1828();
            datos.Registros.Add(R(3000, "77777"));
            datos.Compras.Add(C("77777"));
            datos.Ventas.Add(V("77777"));
            Assert.IsNotNull(Texto(ReglaAvisosAparatos.Calcular(datos), 3000, MotivoDescuadreAparato.RegistroEnStockPeroVendido));
            CollectionAssert.AreEqual(new[] { 1716 }, ReglaAvisosAparatos.Calcular(datos, " 11111 ").Select(a => a.Registro).ToList());
        }

        [TestMethod]
        public void InformeDeDescuadres_LlevaLaSerieRepetidaYLaQueNoCoincide_NoLaFichaSinSerie()
        {
            InformeDescuadresAparatosDTO informe = ReglaDescuadresAparatos.Calcular(Caso1822y1828(), false);
            DescuadreAparatoDTO d = informe.Descuadres.Single(x => x.NumeroSerie == "99236");
            CollectionAssert.IsSubsetOf(new[] { MotivoDescuadreAparato.SerieRepetidaEnInmovilizado, MotivoDescuadreAparato.SerieNoCoincideConInmovilizado }, d.Motivos);
            StringAssert.Contains(d.TextoMotivo, "figura en el inmovilizado 1828.");
            Assert.IsFalse(informe.Descuadres.Any(x => x.Motivos.Contains(MotivoDescuadreAparato.InmovilizadoSinSerie)));
        }

        [TestMethod]
        public async Task Controlador_Avisos_PermisoFiltroY400()
        {
            ILectorAparatos lector = A.Fake<ILectorAparatos>();
            A.CallTo(() => lector.Leer(A<FiltroAparatos>._)).Returns(Caso1822y1828());
            AparatosController C(string grupo) => new AparatosController(lector)
            {
                Request = new HttpRequestMessage(), Configuration = new HttpConfiguration(),
                User = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim(ClaimTypes.Name, "Santiago"), new Claim(ClaimTypes.Role, grupo) }, "Bearer"))
            };
            Assert.AreEqual(HttpStatusCode.Forbidden, ((NegotiatedContentResult<HttpError>)await C("Marketing").GetAvisos(P)).StatusCode);
            Assert.IsInstanceOfType(await C("Almacén").GetAvisos(), typeof(BadRequestErrorMessageResult));
            var ok = (OkNegotiatedContentResult<List<AvisosRegistroAparatoDTO>>)await C("Almacén").GetAvisos(cliente: "22222");
            Assert.AreEqual(2042, ok.Content.Single().Registro);
            A.CallTo(() => lector.Leer(A<FiltroAparatos>.That.Matches(f => f.Cliente == "22222" && f.Producto == null))).MustHaveHappenedOnceExactly();
        }
    }
}
