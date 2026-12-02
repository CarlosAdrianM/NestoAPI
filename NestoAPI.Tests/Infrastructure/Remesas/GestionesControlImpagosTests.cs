using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Infraestructure.Remesas.ModeloImpagados;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace NestoAPI.Tests.Infrastructure.Remesas
{
    /// <summary>
    /// NestoAPI#896, corte gestiones (02/12/26): las gestiones de los recibos (<see cref="ReglaGestionImpago"/>), el grupo de control
    /// (<see cref="ReglaControlImpago"/>, <see cref="PorcentajeControlImpagos"/>) y lo que apunta la sombra con ellos.
    /// </summary>
    [TestClass]
    public class GestionesControlImpagosTests
    {
        private static readonly DateTime HOY = new DateTime(2026, 12, 2);

        // ReglaGestionImpago

        [TestMethod]
        public void Gestion_CanalYResultadoConocidosSinMirarMayusculas()
        {
            Assert.IsNull(ReglaGestionImpago.Validar("Llamada", "HabraSaldo", null));
            Assert.IsNull(ReglaGestionImpago.Validar(" whatsapp ", "leidosinrespuesta", ""));
            Assert.AreEqual("WhatsApp", ReglaGestionImpago.NormalizarCanal(" whatsapp "));
            Assert.AreEqual("LeidoSinRespuesta", ReglaGestionImpago.NormalizarResultado("leidosinrespuesta"));
            Assert.IsNull(ReglaGestionImpago.NormalizarCanal("Fax"));
            Assert.IsNull(ReglaGestionImpago.NormalizarResultado("Paga"));
        }

        [TestMethod]
        public void Gestion_MensajesDeUsted()
        {
            Assert.AreEqual(ReglaGestionImpago.MENSAJE_SIN_CANAL, ReglaGestionImpago.Validar(null, "HabraSaldo", null));
            Assert.AreEqual("El canal «Fax» no es válido: elija Llamada, WhatsApp o Correo.", ReglaGestionImpago.Validar("Fax", "HabraSaldo", null));
            Assert.AreEqual(ReglaGestionImpago.MENSAJE_SIN_RESULTADO, ReglaGestionImpago.Validar("Correo", " ", null));
            Assert.AreEqual("El resultado «Paga» no es válido.", ReglaGestionImpago.Validar("Correo", "Paga", null));
        }

        [TestMethod]
        public void Gestion_LeidoSinRespuestaSoloPorWhatsAppOCorreo()
        {
            Assert.AreEqual("El resultado «Leído, sin respuesta» no vale para una gestión por Llamada.",
                ReglaGestionImpago.Validar("Llamada", "LeidoSinRespuesta", null));
            Assert.IsNull(ReglaGestionImpago.Validar("Correo", "LeidoSinRespuesta", null));
            Assert.IsFalse(ReglaGestionImpago.PermitidoEnCanal("LeidoSinRespuesta", "Llamada"));
            foreach (string resultado in new[] { "NoContesta", "HabraSaldo", "PagaOtroMedio", "PideAplazar", "Disconforme" })
            {
                foreach (string canal in new[] { "Llamada", "WhatsApp", "Correo" })
                {
                    Assert.IsTrue(ReglaGestionImpago.PermitidoEnCanal(resultado, canal), resultado + " por " + canal);
                }
            }
        }

        [TestMethod]
        public void Gestion_OtroPideNotaYLaNotaCabeEn500()
        {
            Assert.AreEqual(ReglaGestionImpago.MENSAJE_NOTA_OBLIGATORIA, ReglaGestionImpago.Validar("Llamada", "Otro", "  "));
            Assert.AreEqual("Con «Otro» explique en la nota qué ha pasado.", ReglaGestionImpago.MENSAJE_NOTA_OBLIGATORIA);
            Assert.IsNull(ReglaGestionImpago.Validar("Llamada", "Otro", "Ha cambiado de banco"));
            Assert.IsNull(ReglaGestionImpago.Validar("Llamada", "HabraSaldo", new string('x', 500)));
            Assert.AreEqual("La nota no puede pasar de 500 caracteres (tiene 501).", ReglaGestionImpago.Validar("Llamada", "HabraSaldo", new string('x', 501)));
        }

        [TestMethod]
        public void Gestion_TextosDeLosResultados()
        {
            var esperados = new Dictionary<string, string>
            {
                ["NoContesta"] = "No contesta o no lo ha leído",
                ["LeidoSinRespuesta"] = "Leído, sin respuesta",
                ["HabraSaldo"] = "Dice que habrá saldo: se gira",
                ["PagaOtroMedio"] = "No habrá saldo: paga por otro medio",
                ["PideAplazar"] = "Pide aplazarlo: no se gira ahora",
                ["Disconforme"] = "No está conforme con el recibo",
                ["Otro"] = "Otro (explíquelo en la nota)"
            };
            CollectionAssert.AreEqual(esperados.Keys.ToList(), ReglaGestionImpago.Opciones().Resultados.Select(r => r.Codigo).ToList());
            foreach (KeyValuePair<string, string> e in esperados)
            {
                Assert.AreEqual(e.Value, ReglaGestionImpago.TextoResultado(e.Key));
                Assert.AreEqual(e.Value, ReglaGestionImpago.Opciones().Resultados.Single(r => r.Codigo == e.Key).Texto);
            }
            Assert.IsNull(ReglaGestionImpago.TextoResultado(null));
        }

        private static PeticionGestionImpagoDTO Peticion() => new PeticionGestionImpagoDTO
        {
            Empresa = "1",
            Canal = "Llamada",
            Resultado = "HabraSaldo",
            Efectos = new List<EfectoGestionImpagoDTO> { new EfectoGestionImpagoDTO { NumOrden = 7, Cliente = "15191", AccionRecomendada = "Llamar" } }
        };

        [TestMethod]
        public void Gestion_LaPeticionEntera()
        {
            Assert.IsNull(ReglaGestionImpago.Validar(Peticion()));
            Assert.AreEqual(ReglaGestionImpago.MENSAJE_SIN_PETICION, ReglaGestionImpago.Validar((PeticionGestionImpagoDTO)null));
            PeticionGestionImpagoDTO p = Peticion();
            p.Empresa = " ";
            Assert.AreEqual(ReglaGestionImpago.MENSAJE_SIN_EMPRESA, ReglaGestionImpago.Validar(p));
            p = Peticion();
            p.Efectos = new List<EfectoGestionImpagoDTO>();
            Assert.AreEqual(ReglaGestionImpago.MENSAJE_SIN_EFECTOS, ReglaGestionImpago.Validar(p));
            p.Efectos = null;
            Assert.AreEqual(ReglaGestionImpago.MENSAJE_SIN_EFECTOS, ReglaGestionImpago.Validar(p));
            p = Peticion();
            p.Efectos[0].Cliente = null;
            Assert.AreEqual(ReglaGestionImpago.MENSAJE_EFECTO_INCOMPLETO, ReglaGestionImpago.Validar(p));
            p = Peticion();
            p.Efectos[0].NumOrden = 0;
            Assert.AreEqual(ReglaGestionImpago.MENSAJE_EFECTO_INCOMPLETO, ReglaGestionImpago.Validar(p));
            p = Peticion();
            p.Efectos[0].AccionRecomendada = "1";
            Assert.AreEqual("La acción recomendada «1» del recibo 7 no es válida: Llamar, WhatsApp o Correo.", ReglaGestionImpago.Validar(p));
            p = Peticion();
            p.Resultado = "Otro";
            Assert.AreEqual(ReglaGestionImpago.MENSAJE_NOTA_OBLIGATORIA, ReglaGestionImpago.Validar(p));
            Assert.AreEqual("WhatsApp", ReglaGestionImpago.NormalizarAccion("whatsapp"));
            Assert.IsNull(ReglaGestionImpago.NormalizarAccion(null));
        }

        // ReglaControlImpago

        [TestMethod]
        public void Control_ElSorteoEsElSha256DeEmpresaClienteMesYSal()
        {
            byte[] hash;
            using (SHA256 sha = SHA256.Create())
            {
                hash = sha.ComputeHash(Encoding.UTF8.GetBytes("1|15191|202612|impagos-control-v1"));
            }
            uint esperado = (((uint)hash[0] << 24) | ((uint)hash[1] << 16) | ((uint)hash[2] << 8) | hash[3]) % 10000;

            Assert.AreEqual(esperado, ReglaControlImpago.Cubeta(" 1 ", " 15191  ", HOY));
            for (int porcentaje = 1; porcentaje <= 50; porcentaje++)
            {
                Assert.AreEqual(esperado < porcentaje * 100, ReglaControlImpago.EsControl("1", "15191", HOY, porcentaje));
            }
        }

        [TestMethod]
        public void Control_ConCeroNunca()
        {
            Assert.IsFalse(Enumerable.Range(1, 2000).Any(i => ReglaControlImpago.EsControl("1", i.ToString(), HOY, 0)));
        }

        [TestMethod]
        public void Control_EstableTodoElMesYRotaCadaMes()
        {
            List<string> clientes = Enumerable.Range(1, 300).Select(i => i.ToString()).ToList();
            List<bool> dia2 = clientes.Select(c => ReglaControlImpago.EsControl("1", c, HOY, 20)).ToList();
            List<bool> dia31 = clientes.Select(c => ReglaControlImpago.EsControl("1", c, new DateTime(2026, 12, 31, 23, 0, 0), 20)).ToList();
            List<bool> enero = clientes.Select(c => ReglaControlImpago.EsControl("1", c, new DateTime(2027, 1, 2), 20)).ToList();

            CollectionAssert.AreEqual(dia2, dia31, "el mismo mes, lo mismo");
            CollectionAssert.AreNotEqual(dia2, enero, "otro mes, otro sorteo");
        }

        [TestMethod]
        public void Control_SaleMasOMenosElPorcentaje()
        {
            int enControl = Enumerable.Range(1, 5000).Count(i => ReglaControlImpago.EsControl("1", i.ToString(), HOY, 20));

            Assert.IsTrue(enControl > 850 && enControl < 1150, enControl.ToString());
        }

        [TestMethod]
        public void Control_ClienteEnControl_SoloSiSeGestionaYNoEsGrande()
        {
            string cliente = Enumerable.Range(1, 1000).Select(i => i.ToString()).First(c => ReglaControlImpago.EsControl("1", c, HOY, 50));
            string fuera = Enumerable.Range(1, 1000).Select(i => i.ToString()).First(c => !ReglaControlImpago.EsControl("1", c, HOY, 50));

            Assert.IsTrue(ReglaControlImpago.ClienteEnControl("1", cliente, HOY, 50, new AccionImpago?[] { AccionImpago.Correo, AccionImpago.WhatsApp }, 999.99m));
            Assert.IsFalse(ReglaControlImpago.ClienteEnControl("1", cliente, HOY, 50, new AccionImpago?[] { AccionImpago.Llamar }, 1000m), "los grandes nunca");
            Assert.IsFalse(ReglaControlImpago.ClienteEnControl("1", cliente, HOY, 50, new AccionImpago?[] { AccionImpago.Correo, null }, 10m), "nada que quitar");
            Assert.IsFalse(ReglaControlImpago.ClienteEnControl("1", cliente, HOY, 0, new AccionImpago?[] { AccionImpago.Llamar }, 10m));
            Assert.IsFalse(ReglaControlImpago.ClienteEnControl("1", fuera, HOY, 50, new AccionImpago?[] { AccionImpago.Llamar }, 10m));
        }

        [TestMethod]
        public void Porcentaje_EnteroDe0A50_LoDemasEsCero()
        {
            Assert.AreEqual(20, PorcentajeControlImpagos.Interpretar("20"));
            Assert.AreEqual(10, PorcentajeControlImpagos.Interpretar(" 10 "));
            Assert.AreEqual(50, PorcentajeControlImpagos.Interpretar("50"));
            Assert.AreEqual(0, PorcentajeControlImpagos.Interpretar("0"));
            Assert.AreEqual(0, PorcentajeControlImpagos.Interpretar(null));
            Assert.AreEqual(0, PorcentajeControlImpagos.Interpretar("51"));
            Assert.AreEqual(0, PorcentajeControlImpagos.Interpretar("-5"));
            Assert.AreEqual(0, PorcentajeControlImpagos.Interpretar("12,5"));
            Assert.AreEqual(0, PorcentajeControlImpagos.Interpretar("veinte"));
            Assert.AreEqual("Remesas.ImpagosControlPorcentaje", PorcentajeControlImpagos.CLAVE);
        }

        // La sombra

        private static ReciboGirado Girado(int orden, string cliente, double importe) => new ReciboGirado
        {
            Empresa = "1",
            NumOrden = orden,
            Cliente = cliente,
            Contacto = "0",
            FechaFactura = new DateTime(2026, 11, 2),
            FechaVto = HOY,
            FechaGiro = HOY,
            Documento = "NV" + orden,
            Efecto = "1",
            Importe = importe,
            Remesa = 11000
        };

        private static (IRepositorioModeloImpagos Repo, List<FilaPrediccionImpago> Guardadas) RepoSombra(bool columnas, params ReciboGirado[] efectos)
        {
            var guardadas = new List<FilaPrediccionImpago>();
            IRepositorioModeloImpagos repo = A.Fake<IRepositorioModeloImpagos>();
            _ = A.CallTo(() => repo.TablaPrediccionesExiste()).Returns(true);
            _ = A.CallTo(() => repo.ColumnasControlPrediccionesExisten()).Returns(columnas);
            _ = A.CallTo(() => repo.LeerEfectosRemesa("1", 11000)).Returns(efectos.ToList());
            _ = A.CallTo(() => repo.LeerHistorialClientes("1", A<IReadOnlyCollection<string>>._, A<DateTime>._)).ReturnsLazily(() => new HistoricoImpagos());
            _ = A.CallTo(() => repo.LeerNivelGeneral(A<DateTime>._)).Returns(new NivelGeneralImpagos(null, null));
            _ = A.CallTo(() => repo.GuardarPredicciones(A<IReadOnlyCollection<FilaPrediccionImpago>>._))
                .ReturnsLazily((IReadOnlyCollection<FilaPrediccionImpago> f) => { guardadas.AddRange(f); return f.Count; });
            return (repo, guardadas);
        }

        private static IPredictorImpagos Predictor(params double?[] probabilidades)
        {
            IPredictorImpagos predictor = A.Fake<IPredictorImpagos>();
            _ = A.CallTo(() => predictor.HayAlgo).Returns(true);
            _ = A.CallTo(() => predictor.Predecir(A<IList<RasgosImpago>>._)).ReturnsLazily((IList<RasgosImpago> r) =>
                r.Select((_, i) => new PrediccionRiesgoImpago { Probabilidad = probabilidades[i], ProbabilidadRegla = 0.1, VersionModelo = "impagos-1" }).ToList());
            return predictor;
        }

        private static string ClienteQue(bool enControl) =>
            Enumerable.Range(1, 1000).Select(i => "S" + i).First(c => ReglaControlImpago.EsControl("1", c, HOY, 50) == enControl);

        [TestMethod]
        public void Sombra_ConLasColumnas_GuardaLaAccionFinalYElControlConLaMismaRegla()
        {
            string dentro = ClienteQue(true);
            string fuera = ClienteQue(false);
            var (repo, guardadas) = RepoSombra(true,
                Girado(1, dentro, 100), Girado(2, dentro, 50), Girado(3, fuera, 100), Girado(4, dentro + "X", 0));
            // El 4 es de otro cliente y sin probabilidad del modelo: ni acción ni control.
            IPredictorImpagos predictor = Predictor(0.35, 0.01, 0.06, null);

            int apuntadas = new SombraImpagosRemesa(repo, predictor, () => HOY.AddHours(11), _ => { }, () => 50).RegistrarRemesa("1", 11000);

            Assert.AreEqual(4, apuntadas);
            FilaPrediccionImpago f1 = guardadas.Single(f => f.NumOrden == 1);
            Assert.AreEqual("Correo", f1.AccionRecomendada);
            Assert.AreEqual(true, f1.GrupoControl);
            Assert.AreEqual("Correo", guardadas.Single(f => f.NumOrden == 2).AccionRecomendada);
            Assert.AreEqual(false, guardadas.Single(f => f.NumOrden == 2).GrupoControl, "ya era de correo");
            Assert.AreEqual("WhatsApp", guardadas.Single(f => f.NumOrden == 3).AccionRecomendada);
            Assert.AreEqual(false, guardadas.Single(f => f.NumOrden == 3).GrupoControl);
            Assert.IsNull(guardadas.Single(f => f.NumOrden == 4).AccionRecomendada);
            Assert.IsNull(guardadas.Single(f => f.NumOrden == 4).GrupoControl);
            Assert.AreEqual(0.35, f1.Probabilidad, "la probabilidad no cambia");
        }

        [TestMethod]
        public void Sombra_LosGrandesPorLaSumaDelClienteEnLaRemesa_NuncaSonControl()
        {
            string dentro = ClienteQue(true);
            var (repo, guardadas) = RepoSombra(true, Girado(1, dentro, 600), Girado(2, dentro, 400));

            _ = new SombraImpagosRemesa(repo, Predictor(0.35, 0.01), () => HOY, _ => { }, () => 50).RegistrarRemesa("1", 11000);

            Assert.AreEqual("Llamar", guardadas.Single(f => f.NumOrden == 1).AccionRecomendada);
            Assert.IsTrue(guardadas.All(f => f.GrupoControl == false));
        }

        [TestMethod]
        public void Sombra_SinLasColumnas_ApuntaComoAntesYNoLeeElPorcentaje()
        {
            string dentro = ClienteQue(true);
            var (repo, guardadas) = RepoSombra(false, Girado(1, dentro, 100));
            bool leido = false;

            int apuntadas = new SombraImpagosRemesa(repo, Predictor(0.35), () => HOY, _ => { }, () => { leido = true; return 50; }).RegistrarRemesa("1", 11000);

            Assert.AreEqual(1, apuntadas);
            Assert.IsNull(guardadas.Single().AccionRecomendada);
            Assert.IsNull(guardadas.Single().GrupoControl);
            Assert.IsFalse(leido);
        }

        [TestMethod]
        public void Sombra_SiComprobarLasColumnasFalla_ApuntaComoAntesSinRomper()
        {
            var (repo, guardadas) = RepoSombra(true, Girado(1, ClienteQue(true), 100));
            _ = A.CallTo(() => repo.ColumnasControlPrediccionesExisten()).Throws(new InvalidOperationException("sin conexión"));
            var errores = new List<Exception>();

            int apuntadas = new SombraImpagosRemesa(repo, Predictor(0.35), () => HOY, errores.Add, () => 50).RegistrarRemesa("1", 11000);

            Assert.AreEqual(1, apuntadas);
            Assert.IsNull(guardadas.Single().AccionRecomendada);
            Assert.AreEqual(0, errores.Count);
        }

        [TestMethod]
        public void Sombra_ConPorcentajeCero_AccionSinControl()
        {
            var (repo, guardadas) = RepoSombra(true, Girado(1, ClienteQue(true), 100));

            _ = new SombraImpagosRemesa(repo, Predictor(0.35), () => HOY, _ => { }, () => 0).RegistrarRemesa("1", 11000);

            Assert.AreEqual("Llamar", guardadas.Single().AccionRecomendada);
            Assert.AreEqual(false, guardadas.Single().GrupoControl);
        }
    }
}
