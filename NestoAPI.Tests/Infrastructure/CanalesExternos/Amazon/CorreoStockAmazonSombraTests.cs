using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Controllers;
using NestoAPI.Infraestructure;
using NestoAPI.Infraestructure.CanalesExternos.Amazon.StockAmazon;
using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Mail;
using System.Security.Principal;
using System.Text;
using System.Threading.Tasks;
using System.Web.Http.Results;

namespace NestoAPI.Tests.Infrastructure.CanalesExternos.Amazon
{
    /// <summary>NestoAPI#917 corte 2: el correo diario de la sombra para Enrique (Carlos 03/12/26).</summary>
    [TestClass]
    public class CorreoStockAmazonSombraTests
    {
        private static readonly DateTime Jueves = new DateTime(2026, 12, 3, 6, 45, 0);
        private ILectorParametrosUsuario parametros;
        private IRegistroCorreoStockAmazonSombra registro;
        private IServicioCorreoElectronico correo;
        private List<MailMessage> enviados;
        private List<string> csvs;

        [TestInitialize]
        public void Inicializar()
        {
            parametros = A.Fake<ILectorParametrosUsuario>();
            registro = A.Fake<IRegistroCorreoStockAmazonSombra>();
            correo = A.Fake<IServicioCorreoElectronico>();
            enviados = new List<MailMessage>();
            csvs = new List<string>();
            A.CallTo(() => correo.EnviarCorreoSMTP(A<MailMessage>._)).Invokes((MailMessage m) =>
            {
                enviados.Add(m);
                foreach (Attachment a in m.Attachments)
                {
                    using (var ms = new MemoryStream())
                    {
                        a.ContentStream.CopyTo(ms);
                        csvs.Add(Encoding.UTF8.GetString(ms.ToArray()));
                    }
                }
            }).Returns(true);
            Destinatarios("enrique@nuevavision.es; carlos@nuevavision.es");
        }

        private void Destinatarios(string valor)
            => A.CallTo(() => parametros.LeerParametroSinDefecto("1", A<string>._, ReglaCorreoStockAmazonSombra.PARAMETRO_DESTINATARIOS)).Returns(valor);

        private ServicioCorreoStockAmazonSombra Servicio(Func<DateTime, bool> esFestivo = null)
            => new ServicioCorreoStockAmazonSombra(parametros, () => registro, correo, esFestivo ?? (_ => false));

        private static DiferenciaStockAmazonDTO D(string sku, int? amazon, int? calculada, string motivo)
            => new DiferenciaStockAmazonDTO { Sku = sku, Producto = sku.Split('/', 'x')[0], Nombre = "Nombre " + sku, CantidadAmazon = amazon, CantidadCalculada = calculada, Motivo = motivo };

        private static ResultadoStockAmazonSombra Resultado(int diferencias = 3, int sufijos = 2)
        {
            var r = new ResultadoStockAmazonSombra
            {
                Calculado = Jueves,
                Resumen = new ResumenStockAmazonDTO { Listados = 1000, EnvioPropio = 900, Fba = 100, Diferencias = diferencias }
            };
            if (diferencias >= 3)
            {
                r.Diferencias.Add(D("A", 0, 5, "ACeroConStock"));
                r.Diferencias.Add(D("B", 30, 2, "MasEnAmazonQueEnAlmacen"));
                r.Diferencias.Add(D("C/2", 1, 3, "SufijoSinActualizar"));
            }
            for (int i = 3; i < diferencias; i++)
            {
                r.Diferencias.Add(D("Z" + i.ToString("0000"), 0, 1, "ACeroConStock"));
            }
            for (int i = 0; i < sufijos; i++)
            {
                r.ConSufijo.Add(D("S" + i.ToString("0000") + "/2", 4, i == 0 ? 4 : 7, i == 0 ? null : "SufijoSinActualizar"));
            }
            return r;
        }

        // --- La regla ---

        [TestMethod]
        public void Destinatarios_PorPuntoYComa_SinRepetir_YLasMalasFuera()
        {
            CollectionAssert.AreEqual(new[] { "a@nuevavision.es", "b@nuevavision.es" },
                ReglaCorreoStockAmazonSombra.Destinatarios(" a@nuevavision.es ;b@nuevavision.es;A@nuevavision.es; no vale ;"));
            Assert.AreEqual(0, ReglaCorreoStockAmazonSombra.Destinatarios(null).Count);
            Assert.AreEqual(0, ReglaCorreoStockAmazonSombra.Destinatarios("  ").Count);
        }

        [TestMethod]
        public void Modelo_OrdenadoPorTamanoDeLaDiferencia_ConMotivoLegible_YRecuento()
        {
            CorreoStockAmazonSombra m = ReglaCorreoStockAmazonSombra.Modelo(Resultado());

            CollectionAssert.AreEqual(new[] { "B", "A", "C/2" }, m.Diferencias.Select(f => f.Sku).ToList(), "|−28| > |5| > |2|");
            Assert.AreEqual(-28, m.Diferencias[0].Diferencia);
            Assert.AreEqual("Amazon tiene más de lo que hay", m.Diferencias[0].Motivo);
            Assert.AreEqual(900, m.Listados);
            Assert.AreEqual(3, m.ConDiferencia);
            Assert.IsFalse(m.ConAdjunto);
            string html = ReglaCorreoStockAmazonSombra.Html(m);
            StringAssert.Contains(html, "900 listados de envío propio, 3 con diferencia");
            StringAssert.Contains(html, "no sube nada a Amazon");
            StringAssert.Contains(html, "conteste a Carlos");
            Assert.IsFalse(html.Contains("MasEnAmazonQueEnAlmacen"), "nunca el código interno");
            Assert.IsFalse(html.Contains("€"), "sin precios ni márgenes");
        }

        [TestMethod]
        public void Motivo_DiceLasUnidadesDeDentroDeKitsMontados_YDeQueKits()
        {
            var r = new ResultadoStockAmazonSombra { Calculado = Jueves };
            DiferenciaStockAmazonDTO d = D("43230", 51, 681, "MenosEnAmazonQueEnAlmacen");
            d.UnidadesEnKits = 630;
            d.KitsDesmontables = new List<string> { "43229" };
            r.Diferencias.Add(d);

            CorreoStockAmazonSombra m = ReglaCorreoStockAmazonSombra.Modelo(r);

            const string esperado = "Amazon tiene menos de lo que hay (se cuentan 630 unidades dentro de kits ya montados: 43229)";
            Assert.AreEqual(esperado, m.Diferencias.Single().Motivo);
            StringAssert.Contains(ReglaCorreoStockAmazonSombra.Html(m), esperado);
        }

        [TestMethod]
        public void BloqueDeSufijos_SiempreYConLosQueCuadran()
        {
            CorreoStockAmazonSombra m = ReglaCorreoStockAmazonSombra.Modelo(Resultado(diferencias: 0, sufijos: 2));
            string html = ReglaCorreoStockAmazonSombra.Html(m);

            StringAssert.Contains(html, "Listados con sufijo (/2, /3…) (2)");
            StringAssert.Contains(html, "S0000/2");
            Assert.AreEqual("Cuadra", m.ConSufijo.Single(f => f.Sku == "S0000/2").Motivo);
            StringAssert.Contains(html, "todos los listados cuadran");
        }

        [TestMethod]
        public void MasDe200_LasPrimeras200EnElCuerpo_YTodoEnElCsv()
        {
            CorreoStockAmazonSombra m = ReglaCorreoStockAmazonSombra.Modelo(Resultado(diferencias: 250, sufijos: 1));
            string html = ReglaCorreoStockAmazonSombra.Html(m);
            string csv = Encoding.UTF8.GetString(ReglaCorreoStockAmazonSombra.Csv(m));

            Assert.IsTrue(m.ConAdjunto);
            StringAssert.Contains(html, "las 200 primeras de 250");
            Assert.IsTrue(html.Contains(">Z0199<") || html.Contains(">Z0202<"));
            Assert.IsFalse(html.Contains(">Z0249<"), "la 250 no cabe en el cuerpo");
            string[] lineas = csv.TrimStart('﻿').Split(new[] { "\r\n" }, StringSplitOptions.RemoveEmptyEntries);
            Assert.AreEqual("Bloque;SKU;Producto;Nombre;Amazon;Calculado;Diferencia;Motivo", lineas[0]);
            Assert.AreEqual(1 + 250 + 1, lineas.Length, "cabecera, las 250 diferencias y el sufijo");
            Assert.IsTrue(lineas.Any(l => l.StartsWith("Sufijo;S0000/2;")));
            Assert.AreEqual("StockAmazonSombra_2026-12-03.csv", ReglaCorreoStockAmazonSombra.NombreCsv(m));
        }

        [TestMethod]
        public void Csv_CamposConPuntoYComaOComillas_SeEntrecomillan()
        {
            var r = new ResultadoStockAmazonSombra { Calculado = Jueves };
            r.Diferencias.Add(new DiferenciaStockAmazonDTO { Sku = "A", Nombre = "Champú; 1 \"L\"", CantidadAmazon = 0, CantidadCalculada = 1 });

            string csv = Encoding.UTF8.GetString(ReglaCorreoStockAmazonSombra.Csv(ReglaCorreoStockAmazonSombra.Modelo(r)));

            StringAssert.Contains(csv, "\"Champú; 1 \"\"L\"\"\"");
        }

        // --- El envío del día ---

        [TestMethod]
        public void SinFilaOVacia_NoSeManda()
        {
            Destinatarios(null);
            RespuestaCorreoStockAmazonSombraDTO sinFila = Servicio().EnviarDiario(Resultado(), Jueves);
            Destinatarios("");
            RespuestaCorreoStockAmazonSombraDTO vacia = Servicio().EnviarDiario(Resultado(), Jueves);

            Assert.AreEqual("SinDestinatarios", sinFila.Estado);
            Assert.AreEqual("SinDestinatarios", vacia.Estado);
            Assert.AreEqual(0, enviados.Count);
            A.CallTo(() => registro.Apuntar(A<DateTime>._, A<IEnumerable<string>>._, A<string>._, A<string>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public void Laborable_SeMandaALosDestinatarios_YSeApuntaElDia()
        {
            RespuestaCorreoStockAmazonSombraDTO r = Servicio().EnviarDiario(Resultado(), Jueves);

            Assert.AreEqual("Enviado", r.Estado);
            CollectionAssert.AreEqual(new[] { "enrique@nuevavision.es", "carlos@nuevavision.es" }, enviados.Single().To.Select(t => t.Address).ToList());
            Assert.AreEqual(ServicioCorreoStockAmazonSombra.REMITENTE, enviados.Single().From.Address);
            Assert.AreEqual(0, csvs.Count, "con pocas filas, sin adjunto");
            A.CallTo(() => registro.Apuntar(Jueves.Date, A<IEnumerable<string>>._, A<string>._, ServicioCorreoStockAmazonSombra.USUARIO)).MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public void Idempotente_SiHoyYaSeMando_NoSeMandaOtraVez()
        {
            A.CallTo(() => registro.EnviadoEl(Jueves.Date)).Returns(Jueves.Date.AddHours(6).AddMinutes(41));

            RespuestaCorreoStockAmazonSombraDTO r = Servicio().EnviarDiario(Resultado(), Jueves);

            Assert.AreEqual("YaEnviado", r.Estado);
            Assert.AreEqual(0, enviados.Count);
        }

        [TestMethod]
        public void FinDeSemanaOFestivo_NoSeManda()
        {
            RespuestaCorreoStockAmazonSombraDTO sabado = Servicio().EnviarDiario(Resultado(), new DateTime(2026, 12, 5, 6, 45, 0));
            RespuestaCorreoStockAmazonSombraDTO festivo = Servicio(d => d == new DateTime(2026, 12, 8)).EnviarDiario(Resultado(), new DateTime(2026, 12, 8, 6, 45, 0));

            Assert.AreEqual("NoLaborable", sabado.Estado);
            Assert.AreEqual("NoLaborable", festivo.Estado);
            Assert.AreEqual(0, enviados.Count);
        }

        [TestMethod]
        public void SinPasada_NoSeManda()
        {
            Assert.AreEqual("SinPasada", Servicio().EnviarDiario(null, Jueves).Estado);
            Assert.AreEqual(0, enviados.Count);
        }

        [TestMethod]
        public void ConMuchasFilas_VaElCsv()
        {
            Servicio().EnviarDiario(Resultado(diferencias: 201), Jueves);

            Assert.AreEqual(1, csvs.Count);
            StringAssert.Contains(csvs.Single(), "Diferencia;Z0200;");
        }

        [TestMethod]
        public void ElServidorNoLoAcepta_NoSeApunta()
        {
            A.CallTo(() => correo.EnviarCorreoSMTP(A<MailMessage>._)).Returns(false);

            Assert.AreEqual("Fallo", Servicio().EnviarDiario(Resultado(), Jueves).Estado);
            A.CallTo(() => registro.Apuntar(A<DateTime>._, A<IEnumerable<string>>._, A<string>._, A<string>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public void ElJob_UnFalloDelCorreoNoTumbaLaPasada()
        {
            A.CallTo(() => parametros.LeerParametroSinDefecto(A<string>._, A<string>._, A<string>._)).Throws(new InvalidOperationException("BD caída"));

            StockAmazonSombraJobsService.MandarCorreoDelDia(Resultado(), Servicio(), () => Jueves);

            Assert.AreEqual(0, enviados.Count);
        }

        // --- El ensayo ---

        [TestMethod]
        public void Ensayo_SoloALaDireccion_SinApuntarElDia_EIgualEnFestivo()
        {
            RespuestaCorreoStockAmazonSombraDTO r = Servicio(_ => true).Ensayo(Resultado(), "carlos@nuevavision.es");

            Assert.IsTrue(r.Enviado);
            CollectionAssert.AreEqual(new[] { "carlos@nuevavision.es" }, enviados.Single().To.Select(t => t.Address).ToList());
            StringAssert.StartsWith(enviados.Single().Subject, "[ENSAYO]");
            StringAssert.Contains(r.Html, "Listados con sufijo");
            A.CallTo(() => registro.Apuntar(A<DateTime>._, A<IEnumerable<string>>._, A<string>._, A<string>._)).MustNotHaveHappened();
            A.CallTo(() => registro.EnviadoEl(A<DateTime>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public void Ensayo_SinDestinatario_SoloElHtml()
        {
            RespuestaCorreoStockAmazonSombraDTO r = Servicio().Ensayo(Resultado(), null);

            Assert.IsFalse(r.Enviado);
            Assert.IsNotNull(r.Html);
            Assert.AreEqual(0, enviados.Count);
        }

        // --- El endpoint ---

        private StockAmazonSombraController Controlador(string grupo)
            => new StockAmazonSombraController(_ => Task.FromResult(Resultado()), () => true, () => Servicio())
            {
                User = new GenericPrincipal(new GenericIdentity("NUEVAVISION\\Carlos"), grupo == null ? new string[0] : new[] { grupo })
            };

        [TestMethod]
        public async Task Endpoint_SoloDireccionEInformatica_SoloEnsayo_YSoloDireccionesDeLaCasa()
        {
            var sinPermiso = await Controlador("Vendedores").PostCorreo(new PeticionCorreoStockAmazonSombraDTO { Ensayo = true }) as NegotiatedContentResult<string>;
            var sinEnsayo = await Controlador(Constantes.GruposSeguridad.DIRECCION).PostCorreo(new PeticionCorreoStockAmazonSombraDTO { Ensayo = false }) as BadRequestErrorMessageResult;
            var deFuera = await Controlador(Constantes.GruposSeguridad.DIRECCION)
                .PostCorreo(new PeticionCorreoStockAmazonSombraDTO { Ensayo = true, Destinatario = "enrique@gmail.com" }) as BadRequestErrorMessageResult;
            var ok = await Controlador(Constantes.GruposSeguridad.INFORMATICA)
                .PostCorreo(new PeticionCorreoStockAmazonSombraDTO { Ensayo = true, Destinatario = "carlos@nuevavision.es" })
                as OkNegotiatedContentResult<RespuestaCorreoStockAmazonSombraDTO>;

            Assert.AreEqual(HttpStatusCode.Forbidden, sinPermiso.StatusCode);
            Assert.AreEqual(StockAmazonSombraController.MENSAJE_CORREO_SOLO_ENSAYO, sinEnsayo.Message);
            Assert.AreEqual(StockAmazonSombraController.MENSAJE_CORREO_DESTINO, deFuera.Message);
            Assert.IsTrue(ok.Content.Enviado);
            Assert.AreEqual(1, enviados.Count, "solo el ensayo válido");
        }
    }
}
