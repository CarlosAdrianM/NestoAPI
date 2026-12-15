using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Infraestructure;
using NestoAPI.Infraestructure.PedidosVenta;
using NestoAPI.Models;
using NestoAPI.Models.PedidosVenta;
using System;
using System.Collections.Generic;
using System.Linq;

namespace NestoAPI.Tests.Infrastructure.PedidosVenta
{
    /// <summary>
    /// Incidencia 1688 (pedido 933092, 15/12/26): «ya viene de camino desde una tienda» cuando va al revés. Lunes 14/12 a las 10:18: del 38172
    /// hay 1 ud. en Algete reservada para el 933086 y las reposiciones 81866 Algete → Reina (1) y 81865 Algete → Alcobendas (1) cargadas y sin
    /// recibir; nada hacia Algete. El resto se daba por «de camino» y salía el laborable siguiente («martes 15, prácticamente segura»); de verdad
    /// llegó a Reina y volvió con su reposición: salió el jueves 17.
    /// <para>Supuestos (no se ha consultado la BD): el calendario es el de Scripts/Issue577_CalendarioRutasAlgeteTiendas.sql con el cierre de las
    /// tiendas a las 9:00 (OneShot_20261009_CalendarioTiendasAlgete9h); la 81866 se terminó el viernes 11/12 por la tarde (la de Algete → Reina del
    /// lunes cierra el viernes a las 13:00); la de Alcobendas es para un pedido de Alcobendas (1 pendiente allí): si no, el disponible no daría
    /// solo 1 y Alcobendas, que vuelve a Algete cada día, daría el miércoles.</para>
    /// </summary>
    [TestClass]
    public class Incidencia1688HaciaTiendaTests
    {
        private const string PRODUCTO = "38172";
        private static readonly TimeSpan CORTE = new TimeSpan(11, 0, 0);
        private static readonly DateTime VIERNES_11 = new DateTime(2026, 12, 11);
        private static readonly DateTime LUNES_14 = new DateTime(2026, 12, 14);
        private static readonly DateTime MARTES_15 = new DateTime(2026, 12, 15);
        private static readonly DateTime MIERCOLES_16 = new DateTime(2026, 12, 16);
        private static readonly DateTime JUEVES_17 = new DateTime(2026, 12, 17);
        private static readonly DateTime AHORA = LUNES_14.AddHours(10).AddMinutes(18);

        private static bool EsFestivo(DateTime dia, string almacen) => dia.DayOfWeek == DayOfWeek.Saturday || dia.DayOfWeek == DayOfWeek.Sunday;

        private static ReposicionCalendario Fila(string origen, string destino, byte dia, int cierre, int llegadaHora, int llegadaMinuto, byte antelacion) =>
            new ReposicionCalendario
            {
                Empresa = "1  ", AlmacenOrigen = origen, AlmacenDestino = destino, DiaSemana = dia, HoraCierre = new TimeSpan(cierre, 0, 0),
                HoraLlegadaHabitual = new TimeSpan(llegadaHora, llegadaMinuto, 0), LaborablesAntelacionCierre = antelacion, Activo = true
            };

        private static List<ReposicionCalendario> Calendario()
        {
            var filas = new List<ReposicionCalendario>();
            foreach (byte d in new byte[] { 1, 3, 5 })
            {
                filas.Add(Fila("REI", "ALG", d, 9, 13, 30, 0));
                filas.Add(Fila("ALG", "REI", d, 13, 11, 0, 1));
            }
            foreach (byte d in new byte[] { 1, 2, 3, 4, 5 })
            {
                filas.Add(Fila("ALC", "ALG", d, 9, 13, 30, 0));
            }
            foreach (byte d in new byte[] { 1, 2, 4 })
            {
                filas.Add(Fila("ALG", "ALC", d, 13, 10, 0, 1));
            }
            return filas;
        }

        private static void Stock(DatosSombraModoServicio datos, string almacen, int stock, int pendientes = 0)
        {
            ResumenStocksProductos.Sumar(datos.Resumen.StockAlmacen, ResumenStocksProductos.Clave(PRODUCTO, almacen), stock);
            ResumenStocksProductos.Sumar(datos.Resumen.StockSedes, ResumenStocksProductos.Clave(PRODUCTO), stock);
            ResumenStocksProductos.Sumar(datos.Resumen.PendienteEntregarAlmacen, ResumenStocksProductos.Clave(PRODUCTO, almacen), pendientes);
            ResumenStocksProductos.Sumar(datos.Resumen.PendienteEntregarTotal, ResumenStocksProductos.Clave(PRODUCTO), pendientes);
        }

        /// <summary>Los datos tal como los deja la lectura (una sola consulta, SQL_EN_CAMINO_A_ALGETE, repartida por almacén de entrada).</summary>
        private static DatosSombraModoServicio DatosDelCaso()
        {
            var datos = new DatosSombraModoServicio();
            Stock(datos, "ALG", 1, pendientes: 1);   // reservada para el 933086
            Stock(datos, "REI", 0);
            Stock(datos, "ALC", 0, pendientes: 1);   // la de la 81865 es para un pedido de Alcobendas
            ResumenStocksProductos.Sumar(datos.Resumen.PendienteReposicion, ResumenStocksProductos.Clave(PRODUCTO), 2);
            RepositorioSombraModoServicioSql.AnadirEnCamino(datos, PRODUCTO, 81866, "ALG", 1, VIERNES_11.AddHours(16), "REI");
            RepositorioSombraModoServicioSql.AnadirEnCamino(datos, PRODUCTO, 81865, "ALG", 1, VIERNES_11.AddHours(16), "ALC");
            return datos;
        }

        private static ResultadoFechaEntregaAgencia Motor(DatosSombraModoServicio datos, string[] tiendas)
        {
            List<LineaFechaEntregaAgencia> lineas = RepartidorStockFechaEntregaAgencia.Repartir(new[]
            {
                new LineaPedidoFechaEntregaAgencia { Producto = PRODUCTO, Cantidad = 1, Almacen = "ALG", BaseImponible = 10 }
            }, datos, tiendas, LUNES_14);
            return new CalculadoraFechaEntregaAgencia(EsFestivo).Calcular(new EntradaFechaEntregaAgencia
            {
                Lineas = lineas,
                ModoServicio = Constantes.Pedidos.ModosServicio.TRAS_REPONER_DE_TIENDAS,
                ModoFacturacion = Constantes.Pedidos.ModosFacturacion.POR_ENTREGAS,
                Ruta = "FW",
                Ahora = AHORA,
                HoraCorte = CORTE,
                Calendario = Calendario()
            });
        }

        // ------------------------------------------------------------------ el caso, de punta a punta

        [TestMethod]
        public void Caso933092_LoQueVaAReina_SaleElJueves17_NoElMartes()
        {
            ResultadoFechaEntregaAgencia r = Motor(DatosDelCaso(), new[] { "REI", "ALC" });

            Assert.AreEqual(JUEVES_17, r.FechaQueAplica, r.Motivo);
            Assert.IsFalse(r.Desglose.Any(p => p.Origen == PartidaFechaEntregaAgenciaDTO.ORIGEN_EN_CAMINO), "nada viene de camino a Algete");
        }

        [TestMethod]
        public void Caso933092_LaPartida_EsDeReina_ConSuReposicion_LlegadaYVuelta_Aproximada()
        {
            PartidaFechaEntregaAgenciaDTO p = Motor(DatosDelCaso(), new[] { "REI", "ALC" }).Desglose.Single();

            Assert.AreEqual(PartidaFechaEntregaAgenciaDTO.ORIGEN_TIENDA, p.Origen);
            Assert.AreEqual("REI", p.Tienda);
            Assert.AreEqual(81866, p.TraspasoHaciaTienda);
            Assert.IsTrue(p.VaHaciaTienda);
            Assert.AreEqual(LUNES_14.AddHours(11), p.LlegaATienda, "el viaje Algete → Reina del lunes");
            Assert.AreEqual(MIERCOLES_16.AddHours(13).AddMinutes(30), p.LlegaAAlgete, "la del lunes ya había cerrado a las 9:00");
            Assert.AreEqual(JUEVES_17, p.PuedeSalirEl);
            Assert.AreEqual(PartidaFechaEntregaAgenciaDTO.CERTEZA_APROXIMADA, p.Certeza, "no se presenta como segura");
        }

        [TestMethod]
        public void Caso933092_ElMotivo_DiceQueVaCaminoDeReinaYTieneQueVolver()
        {
            string motivo = Motor(DatosDelCaso(), new[] { "REI", "ALC" }).Motivo;

            StringAssert.Contains(motivo, "va camino de Reina en la reposición 81866 y tiene que volver a Algete con la siguiente reposición");
            StringAssert.Contains(motivo, "jueves 17/12");
            Assert.IsFalse(motivo.Contains("ya viene de camino"), motivo);
            Assert.IsFalse(motivo.Contains("prácticamente segura"), motivo);
            Assert.IsFalse(motivo.Contains("ya está en nuestras tiendas"), motivo);
        }

        [TestMethod]
        public void Caso933092_AunqueAlcobendasVayaPrimero_LaQueAlcobendasNecesitaNoEsLibre()
        {
            ResultadoFechaEntregaAgencia r = Motor(DatosDelCaso(), new[] { "ALC", "REI" });

            Assert.AreEqual(JUEVES_17, r.FechaQueAplica, r.Motivo);
            Assert.AreEqual("REI", r.Desglose.Single().Tienda);
        }

        [TestMethod]
        public void LoQueVaAAlcobendasYEsLibre_VuelveConLaDeAlcobendas()
        {
            DatosSombraModoServicio datos = new DatosSombraModoServicio();
            Stock(datos, "ALG", 1, pendientes: 1);
            ResumenStocksProductos.Sumar(datos.Resumen.PendienteReposicion, ResumenStocksProductos.Clave(PRODUCTO), 1);
            RepositorioSombraModoServicioSql.AnadirEnCamino(datos, PRODUCTO, 81865, "ALG", 1, VIERNES_11.AddHours(16), "ALC");

            PartidaFechaEntregaAgenciaDTO p = Motor(datos, new[] { "REI", "ALC" }).Desglose.Single();

            // Llega a Alcobendas el lunes a las 10:00 (antes de las 10:18: ya puede llegar en cualquier momento); la de Alcobendas del lunes
            // cerró a las 9:00 → la del martes, que llega a las 13:30 (pasado el corte) → sale el miércoles.
            Assert.AreEqual(AHORA, p.LlegaATienda);
            Assert.AreEqual(MARTES_15.AddHours(13).AddMinutes(30), p.LlegaAAlgete);
            Assert.AreEqual(MIERCOLES_16, p.PuedeSalirEl);
        }

        // ------------------------------------------------------------------ lo que no se sabe situar

        [TestMethod]
        public void LoQueNoSeSabeSituar_NoTieneFecha_YLoDice()
        {
            var linea = new LineaFechaEntregaAgencia { Producto = PRODUCTO, Cantidad = 1, BaseImponible = 10, EnCaminoDeTiendas = 1 };

            ResultadoFechaEntregaAgencia r = new CalculadoraFechaEntregaAgencia(EsFestivo).Calcular(new EntradaFechaEntregaAgencia
            {
                Lineas = new List<LineaFechaEntregaAgencia> { linea },
                ModoServicio = Constantes.Pedidos.ModosServicio.TRAS_REPONER_DE_TIENDAS,
                Ruta = "FW",
                Ahora = AHORA,
                HoraCorte = CORTE,
                Calendario = Calendario()
            });

            PartidaFechaEntregaAgenciaDTO p = r.Desglose.Single();
            Assert.AreEqual(PartidaFechaEntregaAgenciaDTO.ORIGEN_SIN_STOCK, p.Origen);
            Assert.IsNull(p.PuedeSalirEl, "antes: el laborable siguiente, inventado");
            Assert.AreEqual(CalculadoraFechaEntregaAgencia.MOTIVO_TRASPASO_SIN_SITUAR, p.MotivoSinFecha);
            StringAssert.Contains(r.Motivo, CalculadoraFechaEntregaAgencia.MOTIVO_TRASPASO_SIN_SITUAR);
        }

        [TestMethod]
        public void UnTraspasoAOtroAlmacen_NoSeDaPorLlegado_SinFecha()
        {
            var datos = new DatosSombraModoServicio();
            ResumenStocksProductos.Sumar(datos.Resumen.PendienteReposicion, ResumenStocksProductos.Clave(PRODUCTO), 1);
            RepositorioSombraModoServicioSql.AnadirEnCamino(datos, PRODUCTO, 90001, "ALG", 1, VIERNES_11, "XYZ");

            PartidaFechaEntregaAgenciaDTO p = Motor(datos, new[] { "REI", "ALC" }).Desglose.Single();

            Assert.AreEqual(PartidaFechaEntregaAgenciaDTO.ORIGEN_SIN_STOCK, p.Origen);
            Assert.IsNull(p.PuedeSalirEl);
        }

        // ------------------------------------------------------------------ piezas

        [TestMethod]
        public void AnadirEnCamino_RepartePorElAlmacenDeLaEntrada()
        {
            var datos = new DatosSombraModoServicio();
            RepositorioSombraModoServicioSql.AnadirEnCamino(datos, "A", 1, "REI", 1, null, "ALG");
            RepositorioSombraModoServicioSql.AnadirEnCamino(datos, "A", 2, "ALC", 1, null, null);
            RepositorioSombraModoServicioSql.AnadirEnCamino(datos, "A", 3, "ALG", 1, null, "rei");
            RepositorioSombraModoServicioSql.AnadirEnCamino(datos, "A", 4, "ALG", 1, null, "XYZ");

            CollectionAssert.AreEqual(new[] { 1, 2 }, datos.EnCaminoAAlgete.Select(r => r.Traspaso).ToArray());
            ReposicionHaciaTienda haciaReina = datos.EnCaminoATiendas.Single();
            Assert.AreEqual(3, haciaReina.Traspaso);
            Assert.AreEqual("REI", haciaReina.Tienda);
            Assert.AreEqual("ALG", haciaReina.Origen);
        }

        [TestMethod]
        public void TomarHaciaTiendas_SoloLoQueLaTiendaNoNecesita_YNoTocaLosDatos()
        {
            var datos = new DatosSombraModoServicio();
            Stock(datos, "REI", 1, pendientes: 2);   // a Reina le falta 1 para lo suyo
            RepositorioSombraModoServicioSql.AnadirEnCamino(datos, PRODUCTO, 81866, "ALG", 3, null, "REI");
            int paraTiendas = 5;

            List<ReposicionHaciaTienda> tomadas = RepartidorStockFechaEntregaAgencia.TomarHaciaTiendas(datos, PRODUCTO, new[] { "REI", "ALC" }, ref paraTiendas);

            Assert.AreEqual(2, tomadas.Sum(t => t.Unidades), "1 + 3 − 2 = 2 libres con lo que llega");
            Assert.AreEqual(3, paraTiendas);
            Assert.AreEqual(3, datos.EnCaminoATiendas.Single().Unidades);
        }

        [TestMethod]
        public void Textos_PromesaEnRiesgoYDondeEstaLoQueFalta()
        {
            var p = new PartidaFechaEntregaAgenciaDTO
            {
                Origen = PartidaFechaEntregaAgenciaDTO.ORIGEN_TIENDA, Producto = PRODUCTO, Unidades = 1, Tienda = "REI", TraspasoHaciaTienda = 81866,
                LlegaAAlgete = MIERCOLES_16.AddHours(13).AddMinutes(30), PuedeSalirEl = JUEVES_17
            };

            Assert.AreEqual("va camino de Reina en la reposición 81866 y tiene que volver a Algete con la siguiente reposición",
                TextosPromesaRiesgo.FraseLarga(p, false, LUNES_14));
            StringAssert.StartsWith(TextosPromesaRiesgo.FraseCorta(p, false, LUNES_14), "va camino de Reina y vuelve");
            StringAssert.StartsWith(ReglasDondeEstaLoQueFalta.TextoSituacion(p, null, false, LUNES_14), "va camino de Reina en la reposición 81866");
            Assert.AreEqual(TextosCertezaFechaEntrega.TEXTO_HACIA_TIENDA, TextosCertezaFechaEntrega.Calificativo(p));
            Assert.AreEqual(TextosCertezaFechaEntrega.CORTO_APROXIMADO, TextosCertezaFechaEntrega.CalificativoCorto(TextosCertezaFechaEntrega.Certeza(p)));
        }
    }
}
