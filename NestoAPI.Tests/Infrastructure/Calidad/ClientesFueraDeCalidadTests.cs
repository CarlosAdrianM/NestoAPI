using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Infraestructure.Calidad;
using NestoAPI.Infraestructure.Calidad.Almacen;
using NestoAPI.Infraestructure.Calidad.Encuestas;
using NestoAPI.Infraestructure.Calidad.PedidoPerfecto;
using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.Caching;

namespace NestoAPI.Tests.Infrastructure.Calidad
{
    /// <summary>
    /// Carlos 11/12/26: El Edén (15191) fuera del KPI y de la calidad: pedido perfecto (y con él el tablero y el correo semanal), indicadores
    /// de Almacén y candidatas a encuesta. UNA regla: <see cref="ReglaClientesFueraDeCalidad"/>.
    /// </summary>
    [TestClass]
    public class ClientesFueraDeCalidadTests
    {
        private static readonly DateTime DIA = new DateTime(2026, 12, 7, 9, 0, 0);

        [DataTestMethod]
        [DataRow("15191", true)]
        [DataRow("15191     ", true)]
        [DataRow(" 15191", true)]
        [DataRow("151910", false)]
        [DataRow("40483", false)]
        [DataRow("", false)]
        [DataRow(null, false)]
        public void Excluido_SoloElEden(string cliente, bool esperado)
        {
            Assert.AreEqual(esperado, ReglaClientesFueraDeCalidad.Excluido(cliente));
        }

        [TestMethod]
        public void ElEden_EsLaConstanteComun()
        {
            Assert.AreEqual(Constantes.ClientesEspeciales.EL_EDEN, ReglaClientesFueraDeCalidad.EL_EDEN);
            Assert.AreEqual("'15191'", ReglaClientesFueraDeCalidad.SQL_LISTA);
        }

        [TestMethod]
        public void PedidoPerfecto_ElUniversoNoTraeAElEden()
        {
            StringAssert.Contains(LectorPedidoPerfectoSql.SQL_UNIVERSO, "AND c.[Nº Cliente] NOT IN ('15191')");
        }

        private static HechosPedidoPerfecto Hechos(int pedido, string cliente) => new HechosPedidoPerfecto
        {
            Empresa = "1", Pedido = pedido, Fecha = DIA.Date, Cliente = cliente, Contacto = "0", PlazosPago = "CONTADO", Almacen = "ALG",
            LineasProducto = 1, LineasServidas = 1, Albaranes = 1, PrimerAlbaran = DIA.Date.AddDays(1), MinFechaEntrega = DIA.Date, Vendedor = "DLM",
            Usuario = "dlopez"
        };

        [TestMethod]
        public void PedidoPerfecto_UnPedidoDeElEdenQueLlegue_NoCuenta()
        {
            ILectorPedidoPerfecto lector = A.Fake<ILectorPedidoPerfecto>();
            A.CallTo(() => lector.Leer(A<string>._, A<DateTime>._, A<DateTime>._)).Returns(new LecturaPedidoPerfecto
            {
                Pedidos = new List<HechosPedidoPerfecto> { Hechos(1, "40483"), Hechos(2, "15191     ") }
            });
            var servicio = new ServicioPedidoPerfecto(() => lector, () => DIA.AddDays(10), (d, a) => false,
                new MemoryCache("eden_" + Guid.NewGuid().ToString("N")));

            CalculoPedidoPerfecto calculo = servicio.CalcularSinCache("1", DIA.Date.AddDays(-7), DIA.Date.AddDays(1));

            CollectionAssert.AreEqual(new[] { 1 }, calculo.Pedidos.Select(p => p.Key.Pedido).ToList());
        }

        private static LineaPedidoCalidadAlmacen Linea(int picking, int pedido, string producto, string cliente) => new LineaPedidoCalidadAlmacen
        {
            Picking = picking, Pedido = pedido, Linea = 1, Producto = producto, Cantidad = 1, Estado = 2, Almacen = "ALG", Cliente = cliente, Contacto = "0"
        };

        [TestMethod]
        public void Almacen_ParadaSoloDeElEden_NoCuenta_YLaCompartidaCuentaSinSusLineas()
        {
            var lectura = new LecturaCalidadAlmacen();
            lectura.Pickings.Add(new PickingCalidadAlmacen { Picking = 500, Fecha = DIA });
            lectura.LecturasPicking.Add(new LecturaPickingCalidadAlmacen { Picking = 500, Producto = "17404", Usuario = "Andre", Cogidas = 0, Faltas = 1, Ultima = DIA });
            lectura.LecturasPicking.Add(new LecturaPickingCalidadAlmacen { Picking = 500, Producto = "41899", Usuario = "Andre", Cogidas = 2, Ultima = DIA });
            lectura.Lineas.Add(Linea(500, 10, "17404", "15191"));   // solo El Edén: la falta no cuenta
            lectura.Lineas.Add(Linea(500, 10, "41899", "15191"));   // compartida con otro pedido: cuenta, sin la línea de El Edén
            lectura.Lineas.Add(Linea(500, 11, "41899", "40483"));

            EvaluacionCalidadAlmacen evaluacion = ReglaCalidadAlmacen.Evaluar(lectura, DIA.AddDays(30));

            CollectionAssert.AreEqual(new[] { "41899" }, evaluacion.Paradas.Select(p => p.Producto).ToList());
            CollectionAssert.AreEqual(new[] { 11 }, evaluacion.Lineas.Select(l => l.Pedido).ToList());
            Assert.IsFalse(evaluacion.Paradas.Any(p => p.Indicadores.Contains(IndicadorAlmacen.FaltaEnPicking)));
        }

        private static CandidataEncuesta Candidata(string cliente) => new CandidataEncuesta
        {
            Empresa = "1", Cliente = cliente, Contacto = "0", Tema = TemaEncuesta.PreparacionEntrega, Clase = ClaseCandidataEncuesta.Otra,
            Canal = CanalesEncuesta.CORREO, Origen = "PreparacionEntrega", Dia = DIA.Date, FechaEvento = DIA.Date.AddDays(-2)
        };

        [TestMethod]
        public void Encuestas_ElEdenNoEsCandidata()
        {
            List<DecisionEncuestaCliente> d = GobernadorEncuestas.DecidirDia(DIA.Date, new[] { Candidata("15191"), Candidata("2000") },
                new Dictionary<string, List<EncuestaHistorial>>(), _ => new SituacionClienteEncuesta(), 60, 30, 150);

            Assert.AreEqual(1, d.Count);
            Assert.AreEqual("2000", d.Single().Elegida.Cliente);
        }
    }
}
