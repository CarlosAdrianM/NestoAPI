using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Infraestructure.Diagnostico;
using NestoAPI.Models.Informes;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace NestoAPI.Tests.Infraestructure.Diagnostico
{
    /// <summary>Carlos 01/12/26: la medición nocturna de consultas (con falsos: las consultas de verdad necesitan la BD).</summary>
    [TestClass]
    public class MedicionConsultasTests
    {
        private static readonly DateTime AHORA = new DateTime(2026, 12, 1, 22, 30, 0);

        private static ConsultaAMedir Consulta(string nombre, Func<Task<MedidaConsulta>> ejecutar) =>
            new ConsultaAMedir { Nombre = nombre, Camino = "Falso." + nombre, Ejecutar = ejecutar };

        [TestMethod]
        public async Task UnFalloNoParaLasDemasYQuedaApuntado()
        {
            var orden = new List<string>();
            var consultas = new List<ConsultaAMedir>
            {
                Consulta("uno", () => { orden.Add("uno"); return Task.FromResult(new MedidaConsulta { Filas = 3 }); }),
                Consulta("dos", () => { orden.Add("dos"); throw new InvalidOperationException("Tiempo de espera agotado", new Exception("detalle")); }),
                Consulta("tres", async () => { await Task.Yield(); orden.Add("tres"); return new MedidaConsulta { Filas = 0, Detalle = "nada" }; })
            };

            MedicionConsultasDTO m = await MedidorConsultas.MedirAsync(consultas, () => AHORA, "Carlos");

            CollectionAssert.AreEqual(new[] { "uno", "dos", "tres" }, orden);
            Assert.AreEqual(3, m.Consultas.Count);
            Assert.IsFalse(m.Consultas[0].Fallo);
            Assert.AreEqual(3, m.Consultas[0].Filas);
            Assert.IsTrue(m.Consultas[1].Fallo);
            StringAssert.Contains(m.Consultas[1].Error, "Tiempo de espera agotado");
            StringAssert.Contains(m.Consultas[1].Error, "detalle");
            Assert.IsFalse(m.Consultas[2].Fallo);
            StringAssert.Contains(m.Texto, "1 con error");
        }

        [TestMethod]
        public async Task ElTextoLlevaElPrefijoYUnaLineaPorConsulta()
        {
            var consultas = new List<ConsultaAMedir>
            {
                Consulta("uno", () => Task.FromResult(new MedidaConsulta { Filas = 12, Detalle = "4 clientes." })),
                Consulta("dos", () => throw new Exception("caída")),
                Consulta("tres", () => Task.FromResult(new MedidaConsulta { Detalle = "No se ha medido." }))
            };

            MedicionConsultasDTO m = await MedidorConsultas.MedirAsync(consultas, () => AHORA, null);
            string[] lineas = m.Texto.Split(new[] { Environment.NewLine }, StringSplitOptions.None);

            Assert.IsTrue(lineas[0].StartsWith("[Medición de consultas 01/12/26]"));
            Assert.AreEqual(6, lineas.Length);
            Assert.AreEqual("HAN FALLADO (1): dos.", lineas[1]);
            Assert.AreEqual("MÁS DE 2 S: ninguna.", lineas[2]);
            StringAssert.StartsWith(lineas[3], "- uno: ");
            StringAssert.Contains(lineas[3], "12 filas. 4 clientes.");
            StringAssert.StartsWith(lineas[4], "- dos: ERROR tras ");
            StringAssert.Contains(lineas[4], "caída");
            StringAssert.Contains(lineas[5], "sin filas. No se ha medido.");
        }

        [TestMethod]
        public void ElResumen_LasLentasDeMasAMenosYElPrefijoDelDia()
        {
            var m = new MedicionConsultasDTO { Inicio = new DateTime(2027, 1, 4, 4, 30, 0), Fin = new DateTime(2027, 1, 4, 4, 41, 0) };
            m.Consultas.AddRange(new[]
            {
                new ResultadoConsultaMedida { Nombre = "justa", Milisegundos = 2000 },
                new ResultadoConsultaMedida { Nombre = "lenta", Milisegundos = 2500 },
                new ResultadoConsultaMedida { Nombre = "muy lenta", Milisegundos = 61000 },
                new ResultadoConsultaMedida { Nombre = "caída", Milisegundos = 120000, Error = "Tiempo de espera" }
            });
            string[] lineas = MedidorConsultas.Texto(m).Split(new[] { Environment.NewLine }, StringSplitOptions.None);
            StringAssert.StartsWith(lineas[0], "[Medición de consultas 04/01/27]");
            Assert.AreEqual("HAN FALLADO (1): caída.", lineas[1]);
            Assert.AreEqual($"MÁS DE 2 S (2): muy lenta ({61m:N1} s) | lenta ({2.5m:N1} s).", lineas[2]);
        }

        [TestMethod]
        public async Task DeMadrugada_SinFilaOSinPoderLeerMide_ApagadoNo()
        {
            int veces = 0;
            Task Medir() { veces++; return Task.CompletedTask; }
            await MedicionConsultasJobsService.MedirSiEncendido(() => null, Medir);
            await MedicionConsultasJobsService.MedirSiEncendido(() => "1", Medir);
            await MedicionConsultasJobsService.MedirSiEncendido(() => throw new Exception("sin BD"), Medir);
            Assert.AreEqual(3, veces);
            await MedicionConsultasJobsService.MedirSiEncendido(() => " 0 ", Medir);
            await MedicionConsultasJobsService.MedirSiEncendido(() => "apagado", Medir);
            Assert.AreEqual(3, veces);
            Assert.AreEqual("30 4 * * *", MedicionConsultasJobsService.CRON);
        }

        [TestMethod]
        public async Task ElTrabajo_DejaUnaEntradaEnElmahYLaGuarda()
        {
            var registradas = new List<Exception>();
            MedicionConsultasDTO guardada = null;
            var consultas = new List<ConsultaAMedir>
            {
                Consulta("uno", () => Task.FromResult(new MedidaConsulta { Filas = 1 })),
                Consulta("dos", () => throw new Exception("caída"))
            };

            MedicionConsultasDTO m = await MedicionConsultasJobsService.Ejecutar(consultas, "Carlos", () => AHORA, registradas.Add, x => guardada = x);

            Assert.AreEqual(1, registradas.Count);
            Assert.AreEqual(m.Texto, registradas[0].Message);
            Assert.AreSame(m, guardada);
        }

        [TestMethod]
        public async Task ElTrabajo_SiNoSePuedeGuardar_LoApuntaYNoLanza()
        {
            var registradas = new List<Exception>();

            MedicionConsultasDTO m = await MedicionConsultasJobsService.Ejecutar(new List<ConsultaAMedir>(), null, () => AHORA, registradas.Add,
                _ => throw new Exception("sin BD"));

            Assert.IsNotNull(m);
            Assert.AreEqual(2, registradas.Count);
            StringAssert.Contains(registradas[1].Message, "sin BD");
        }

        [TestMethod]
        public void Catalogo_TieneLasConsultasEnOrdenYNoTocaLaBdAlCrearse()
        {
            List<ConsultaAMedir> lista = CatalogoMedicionConsultas.Crear(AHORA);

            Assert.IsTrue(lista.All(c => c.Ejecutar != null && !string.IsNullOrWhiteSpace(c.Camino)));
            CollectionAssert.AreEqual(new[] { "a", "a", "b", "c1", "c2", "d", "e", "e", "e", "e", "f", "f", "g", "h", "i", "j1", "j2", "j3", "j4", "j5", "k",
                "l", "l1", "l2", "l3", "m", "n", "o", "o1", "o2", "p", "p1", "q", "r", "s", "s1", "t", "u", "u1", "v", "w", "w1", "w2", "w3", "w4", "x", "x1", "x2", "x3", "y", "y1", "y2",
                "aa", "ab", "ac", "ad", "ae", "af", "ag", "ah", "ai", "aj", "ak", "al", "am", "an", "ao", "ap", "aq", "ar", "as", "at", "au", "av", "aw", "ax", "ay", "az", "ba", "z", "z1" },
                lista.Select(c => c.Nombre.Split('.')[0]).ToList());
            StringAssert.Contains(lista[0].Nombre, "11/2026");
            StringAssert.Contains(lista[8].Nombre, "01/01/2026-30/11/2026");
            StringAssert.Contains(lista[20].Nombre, "Cuenta de explotación por sedes, 01/01/2026-30/11/2026");
            StringAssert.Contains(lista[21].Nombre, "Subvención de curso de un expediente");
            StringAssert.Contains(lista.Single(c => c.Nombre.StartsWith("r.")).Nombre, "Coste de la profesora: apuntes de nóminas de 11/2026");
            StringAssert.Contains(lista.Single(c => c.Nombre.StartsWith("s.")).Nombre, "Productos publicados");
            StringAssert.Contains(lista.Single(c => c.Nombre.StartsWith("s1.")).Nombre, "Ofertas enviadas a la tienda");
            StringAssert.Contains(lista.Single(c => c.Nombre.StartsWith("t.")).Nombre, "Club Oro y Platino: NIF");
            StringAssert.Contains(lista.Single(c => c.Nombre.StartsWith("u.")).Nombre, "Facturas de Meta: ¿ya registrada?");
            StringAssert.Contains(lista.Single(c => c.Nombre.StartsWith("u1.")).Nombre, "Facturas de Meta: cartera pendiente");
            StringAssert.Contains(lista.Single(c => c.Nombre.StartsWith("v.")).Nombre, "Club Oro y Platino: portes condonados");
            StringAssert.Contains(lista.Single(c => c.Nombre.StartsWith("w.")).Nombre, "Club Oro y Platino: beneficios apuntados");
            StringAssert.Contains(lista.Single(c => c.Nombre.StartsWith("w1.")).Nombre, "Club Oro y Platino: resumen de beneficios");
            StringAssert.Contains(lista.Single(c => c.Nombre.StartsWith("w2.")).Nombre, "Club Oro y Platino: líneas de condonación de portes");
            StringAssert.Contains(lista.Single(c => c.Nombre.StartsWith("x.")).Nombre, "Documentos de proveedor: listado");
            StringAssert.Contains(lista.Single(c => c.Nombre.StartsWith("x1.")).Nombre, "Documentos de proveedor: búsqueda por empresa + proveedor + número");
            StringAssert.Contains(lista.Single(c => c.Nombre.StartsWith("x2.")).Nombre, "Facturas del buzón en sombra: lo reconocido");
            StringAssert.Contains(lista.Single(c => c.Nombre.StartsWith("x3.")).Nombre, "Facturas del buzón en sombra: datos para reconocer");
            StringAssert.Contains(lista.Single(c => c.Nombre.StartsWith("y.")).Nombre, "Rapports: búsqueda por una palabra");
            StringAssert.Contains(lista.Single(c => c.Nombre.StartsWith("y1.")).Nombre, "Rapports: cobertura de cartera");
            StringAssert.Contains(lista.Single(c => c.Nombre.StartsWith("z.")).Nombre, "Escrituras a medias");
            StringAssert.Contains(lista.Last().Nombre, "Invariantes: todas las consultas");
        }

        [TestMethod]
        public void Contraste_Cuadra()
        {
            var oficial = new List<ResumenVentasDTO> { new ResumenVentasDTO { Vendedor = "AAA", Grupo = "FAC", VtaNV = 1000, VtaCV = 800 } };
            var ul = new List<VentaUnionLaserDTO> { new VentaUnionLaserDTO { Vendedor = "AAA", Grupo = "FAC", Venta = 300 } };

            string frase = ContrasteUnionLaser.Frase(oficial, ul);

            StringAssert.StartsWith(frase, "CUADRA");
            StringAssert.Contains(frase, "Unión Láser: 1 filas");
            StringAssert.Contains(frase, "Descartadas por no tener fila en el oficial: 0");
        }

        [TestMethod]
        public void Contraste_SinFilasDeUnionLaser_LoDiceClaro()
        {
            var oficial = new List<ResumenVentasDTO> { new ResumenVentasDTO { Vendedor = "AAA", Grupo = "FAC", VtaNV = 1000 } };

            StringAssert.Contains(ContrasteUnionLaser.Frase(oficial, new List<VentaUnionLaserDTO>()), "ATENCIÓN: 0 filas de Unión Láser");
        }

        [TestMethod]
        public void Contraste_UnionLaserSinFilaOficialYMayorQueElOficial()
        {
            var oficial = new List<ResumenVentasDTO> { new ResumenVentasDTO { Vendedor = "AAA", Grupo = "FAC", VtaNV = 100 } };
            var ul = new List<VentaUnionLaserDTO>
            {
                new VentaUnionLaserDTO { Vendedor = "AAA", Grupo = "FAC", Venta = 300 },
                new VentaUnionLaserDTO { Vendedor = "BBB", Grupo = "FAC", Venta = 50 }
            };

            string frase = ContrasteUnionLaser.Frase(oficial, ul);

            StringAssert.Contains(frase, "Descartadas por no tener fila en el oficial: 1");
            StringAssert.Contains(frase, "Filas donde UL pasa del oficial (sin UL negativo): 1");
        }
    }
}
