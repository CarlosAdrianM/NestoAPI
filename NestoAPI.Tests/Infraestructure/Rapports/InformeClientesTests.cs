using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Controllers;
using NestoAPI.Infraestructure;
using NestoAPI.Infraestructure.Informes;
using NestoAPI.Infraestructure.PedidosVenta.Permisos;
using NestoAPI.Infraestructure.Rapports;
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Mail;
using System.Reflection;
using System.Security.Principal;
using System.Threading.Tasks;
using System.Web.Http;
using System.Web.Http.Results;
using Hangfire;

namespace NestoAPI.Tests.Infraestructure.Rapports
{
    /// <summary>
    /// Sugerencia 1795 (Sancho; Carlos 28/12/26): el informe completo de clientes. Las consultas, contra SQL de verdad, en
    /// <see cref="InformeClientesLocalDbTests"/>.
    /// </summary>
    [TestClass]
    public class InformeClientesTests
    {
        private static readonly DateTime HOY = new DateTime(2026, 12, 29);
        private static readonly DateTime DESDE = new DateTime(2026, 1, 1);

        // El 100: la ficha es de JE y la peluquería del contacto 0 la lleva Israel (IF). El 1 es otro contacto, solo de JE.
        private static DatosInformeClientes Datos(params string[] vendedores) => new DatosInformeClientes
        {
            Vendedores = vendedores.ToList(),
            Fichas =
            {
                new FichaInformeCliente { Cliente = "100", Contacto = "0", Principal = true, Nombre = "A", Vendedor = "JE", Estado = 0, CodigoPostal = "08001" },
                new FichaInformeCliente { Cliente = "100", Contacto = "1", Nombre = "A DOS", Vendedor = "JE", Estado = -1 }
            },
            Grupos = { new GrupoInformeCliente { Cliente = "100", Contacto = "0", Grupo = "PEL", Vendedor = "IF", Estado = 9 } }
        };

        private static InformeClientes Construir(DatosInformeClientes datos) => ReglaInformeClientes.Construir(datos, DESDE, HOY, HOY);

        private static FilaInformeClientes De(InformeClientes informe, string vendedor, string contacto = "0")
            => informe.Filas.Single(f => f.Vendedor == vendedor && f.Contacto == contacto);

        [TestMethod]
        public void Annos_LosTresAnterioresYElVigente()
        {
            CollectionAssert.AreEqual(new[] { 2024, 2025, 2026, 2027 }, ReglaInformeClientes.Annos(new DateTime(2027, 1, 1)));
            CollectionAssert.AreEqual(new[] { 2023, 2024, 2025, 2026 }, ReglaInformeClientes.Annos(HOY));
        }

        [TestMethod]
        public void Efectivo_SoloSiHayComentarioYSeContacto()
        {
            Assert.IsTrue(ReglaInformeClientes.EsEfectivo(0, true));
            Assert.IsFalse(ReglaInformeClientes.EsEfectivo(0, false), "sin comentario");
            Assert.IsFalse(ReglaInformeClientes.EsEfectivo(1, true), "no contactado");
        }

        [TestMethod]
        public void ImporteMedio_CeroSinPedidos_YRedondeado()
        {
            Assert.AreEqual(0m, ReglaInformeClientes.ImporteMedio(0m, 0));
            Assert.AreEqual(33.33m, ReglaInformeClientes.ImporteMedio(100m, 3));
            Assert.AreEqual(0.13m, ReglaInformeClientes.ImporteMedio(0.25m, 2));
        }

        [TestMethod]
        public void Periodo_PorDefectoElAnnoEnCurso()
        {
            Assert.AreEqual((DESDE, HOY, (string)null), ReglaInformeClientes.Periodo(null, " ", HOY));
            Assert.AreEqual((new DateTime(2025, 1, 1), new DateTime(2025, 6, 30), (string)null), ReglaInformeClientes.Periodo(null, "2025-06-30", HOY));
        }

        [DataTestMethod]
        [DataRow("31/12/2026", null, "no es válida")]
        [DataRow(null, "2026-02-30", "no es válida")]
        [DataRow("2026-06-01", "2026-05-31", "no puede ser posterior")]
        [DataRow("2027-01-01", "2027-01-31", "todavía no ha llegado")]
        [DataRow("2020-01-01", "2026-12-29", "más de 5 años")]
        public void Periodo_QueNoVale_LoDiceDeUsted(string desde, string hasta, string texto)
            => StringAssert.Contains(ReglaInformeClientes.Periodo(desde, hasta, HOY).Error, texto);

        [TestMethod]
        public void Ventas_DePeluqueriaParaIsrael_ElRestoParaElDeLaFicha_SinRepetirNada()
        {
            DatosInformeClientes datos = Datos("JE", "IF");
            datos.VentasPeriodo.AddRange(new[]
            {
                new VentaInformeCliente { Cliente = "100", Contacto = "0", Grupo = "PEL", Familia = "Kach", Importe = 40m },
                new VentaInformeCliente { Cliente = "100", Contacto = "0", Grupo = "COS", Familia = "Eva", Importe = 60m },
                new VentaInformeCliente { Cliente = "100", Contacto = "1", Grupo = "PEL", Familia = "Kach", Importe = 5m },
                new VentaInformeCliente { Cliente = "100", Contacto = "0", Grupo = "CUR", Familia = "Eva", Importe = 7m },
                new VentaInformeCliente { Cliente = "100", Contacto = "0", Grupo = "APA", Familia = "UL", UnionLaser = true, Importe = 1000m }
            });
            datos.VentasAnuales.Add(new VentaInformeCliente { Cliente = "100", Contacto = "0", Grupo = "PEL", Anno = 2024, Importe = 11m });
            datos.VentasAnuales.Add(new VentaInformeCliente { Cliente = "100", Contacto = "0", Grupo = "COS", Anno = 2026, Importe = 22m });
            datos.VentasAnuales.Add(new VentaInformeCliente { Cliente = "100", Contacto = "0", Grupo = "COS", Anno = 2020, Importe = 99m });

            InformeClientes informe = Construir(datos);

            Assert.AreEqual(3, informe.Filas.Count, "contacto 0 con los dos vendedores y contacto 1 solo con el suyo");
            FilaInformeClientes israel = De(informe, "IF"), je = De(informe, "JE"), otro = De(informe, "JE", "1");
            Assert.AreEqual(40m, israel.VentasFamilia.Values.Sum());
            Assert.AreEqual(1067m, je.VentasFamilia.Values.Sum());
            Assert.AreEqual(5m, otro.VentasFamilia.Values.Sum(), "la peluquería de ese contacto no la lleva Israel");
            Assert.AreEqual(1112m, informe.Filas.Sum(f => f.VentasFamilia.Values.Sum()), "la columna suma la venta real");
            Assert.AreEqual(60m, je.VentaCosmetica);
            Assert.AreEqual(7m, je.VentaCursos);
            Assert.AreEqual(1000m, je.VentaUnionLaser);
            CollectionAssert.AreEqual(new[] { 0m, 11m, 0m, 0m }, israel.VentasAnuales);
            CollectionAssert.AreEqual(new[] { 0m, 0m, 0m, 22m }, je.VentasAnuales);
            Assert.AreEqual((short)9, israel.Estado, "el de su asignación");
            Assert.AreEqual((short)-1, otro.Estado, "las anuladas también salen");
        }

        [TestMethod]
        public void SoloLosClientesActivos_ConTodosSusContactos_ElQueLosTieneTodosAnuladosNoSale()
        {
            // Sancho, 29/12/26: «solo las fichas activas, todos los contactos de cada ficha independientemente del estado»
            DatosInformeClientes datos = Datos("JE");
            datos.Fichas.Add(new FichaInformeCliente { Cliente = "200", Contacto = "0", Principal = true, Nombre = "B", Vendedor = "JE", Estado = -1 });
            datos.Fichas.Add(new FichaInformeCliente { Cliente = "200", Contacto = "1", Nombre = "B DOS", Vendedor = "JE", Estado = -1 });
            datos.Fichas.Add(new FichaInformeCliente { Cliente = "300 ", Contacto = "0", Principal = true, Nombre = "C", Vendedor = "JE", Estado = -1 });
            datos.Fichas.Add(new FichaInformeCliente { Cliente = "300", Contacto = "2", Nombre = "C DOS", Vendedor = "JE", Estado = 9 });

            InformeClientes informe = Construir(datos);

            Assert.IsFalse(informe.Filas.Any(f => f.Cliente.Trim() == "200"), "todos sus contactos están anulados: no es un cliente activo");
            Assert.AreEqual(2, informe.Filas.Count(f => f.Cliente.Trim() == "100"), "activo: salen sus dos contactos, también el anulado");
            Assert.AreEqual(2, informe.Filas.Count(f => f.Cliente.Trim() == "300"), "basta un contacto sin anular, aunque el principal esté anulado");
            CollectionAssert.AreEquivalent(new[] { "100", "300" }, ReglaInformeClientes.ClientesQueEntran(datos.Fichas).ToList());
        }

        [TestMethod]
        public void Israel_SoloEnElAlcance_VeSusFichasConLoSuyo()
        {
            DatosInformeClientes datos = Datos("IF");
            datos.VentasPeriodo.Add(new VentaInformeCliente { Cliente = "100", Contacto = "0", Grupo = "PEL", Familia = "Kach", Importe = 40m });
            datos.VentasPeriodo.Add(new VentaInformeCliente { Cliente = "100", Contacto = "0", Grupo = "COS", Familia = "Eva", Importe = 60m });

            InformeClientes informe = Construir(datos);

            Assert.AreEqual(40m, informe.Filas.Single().VentasFamilia.Values.Sum());
            Assert.AreEqual("Kach", informe.Familias.Single().Value, "sin columnas de familias que no salen");
        }

        [TestMethod]
        public void ElGeneralNoLlevaGrupos_YQuienLlevaLaFichaYElGrupoSaleUnaVez()
        {
            DatosInformeClientes datos = Datos("JE", "NV");
            datos.Grupos = new List<GrupoInformeCliente>
            {
                new GrupoInformeCliente { Cliente = "100", Contacto = "0", Grupo = "PEL", Vendedor = "NV" },
                new GrupoInformeCliente { Cliente = "100", Contacto = "1", Grupo = "PEL", Vendedor = "je " }
            };
            datos.VentasPeriodo.Add(new VentaInformeCliente { Cliente = "100", Contacto = "0", Grupo = "PEL", Familia = "Kach", Importe = 40m });

            InformeClientes informe = Construir(datos);

            Assert.AreEqual(2, informe.Filas.Count);
            Assert.AreEqual(40m, De(informe, "JE").VentasFamilia.Values.Sum());
        }

        [TestMethod]
        public void ContactoQueYaNoExiste_VaAlPrincipal()
        {
            DatosInformeClientes datos = Datos("JE", "IF");
            datos.Fichas.Reverse();
            datos.VentasPeriodo.Add(new VentaInformeCliente { Cliente = "100", Contacto = "7", Grupo = "COS", Familia = null, Importe = 3m });
            datos.Rapports.Add(new RapportsInformeCliente { Cliente = "100", Contacto = null, Vendedor = "JE", Tipo = "V", ConComentario = true, Cuantos = 1, Ultimo = HOY });

            InformeClientes informe = Construir(datos);

            Assert.AreEqual(3m, De(informe, "JE").VentasFamilia[""]);
            Assert.AreEqual(1, De(informe, "JE").Visitas);
            Assert.AreEqual("Sin familia", informe.Familias.Single().Value);
        }

        [TestMethod]
        public void Rapports_VisitasLlamadasYWhatsApp_ConLosEfectivos()
        {
            DatosInformeClientes datos = Datos("JE", "IF");
            DateTime dia = new DateTime(2026, 5, 1);
            datos.Rapports.AddRange(new[]
            {
                new RapportsInformeCliente { Cliente = "100", Contacto = "0", Vendedor = "JE", Tipo = "V", Estado = 0, ConComentario = true, Cuantos = 2, Ultimo = dia },
                new RapportsInformeCliente { Cliente = "100", Contacto = "0", Vendedor = "JE", Tipo = "T", Estado = 1, ConComentario = true, Cuantos = 3, Ultimo = dia.AddDays(1) },
                new RapportsInformeCliente { Cliente = "100", Contacto = "0", Vendedor = "TEL", Tipo = "W", Estado = 0, ConComentario = false, Cuantos = 1, Ultimo = dia.AddDays(2) },
                new RapportsInformeCliente { Cliente = "100", Contacto = "0", Vendedor = "IF", Tipo = "V", Estado = 0, ConComentario = true, Cuantos = 1, Ultimo = dia.AddDays(3) },
                new RapportsInformeCliente { Cliente = "100", Contacto = "0", Vendedor = "JE", Tipo = "V", Estado = -1, ConComentario = true, Cuantos = 9, Ultimo = HOY },
                new RapportsInformeCliente { Cliente = "100", Contacto = "0", Vendedor = "JE", Tipo = "X", Estado = 0, ConComentario = true, Cuantos = 9, Ultimo = HOY }
            });

            InformeClientes informe = Construir(datos);

            FilaInformeClientes je = De(informe, "JE"), israel = De(informe, "IF");
            Assert.AreEqual(2, je.Visitas);
            Assert.AreEqual(dia, je.UltimaVisita);
            Assert.AreEqual(4, je.Llamadas, "también la de otra persona: es del contacto");
            Assert.AreEqual(dia.AddDays(2), je.UltimaLlamada);
            Assert.AreEqual(6, je.ContactosTotales);
            Assert.AreEqual(2, je.ContactosEfectivos);
            Assert.AreEqual(1, israel.Visitas);
            Assert.AreEqual(1, israel.ContactosEfectivos);
        }

        [TestMethod]
        public void Pedidos_CompartidoReparteElImporteYSeCuentaUnaVez()
        {
            DatosInformeClientes datos = Datos("JE", "IF");
            datos.Pedidos.AddRange(new[]
            {
                new PedidoInformeCliente { Numero = 1, Cliente = "100", Contacto = "0", Grupo = "PEL", Importe = 80m, ConVenta = true },
                new PedidoInformeCliente { Numero = 1, Cliente = "100", Contacto = "0", Grupo = "COS", Importe = 20m, ConVenta = true },
                new PedidoInformeCliente { Numero = 2, Cliente = "100", Contacto = "0", Grupo = "PEL", Importe = 50m, ConVenta = true },
                new PedidoInformeCliente { Numero = 2, Cliente = "100", Contacto = "0", Grupo = "COS", Importe = 50m, ConVenta = true },
                new PedidoInformeCliente { Numero = 3, Cliente = "100", Contacto = "0", Grupo = "COS", Importe = -30m, ConVenta = false }
            });

            InformeClientes informe = Construir(datos);

            FilaInformeClientes je = De(informe, "JE"), israel = De(informe, "IF");
            Assert.AreEqual(1, israel.Pedidos, "el 1, donde lleva más");
            Assert.AreEqual(130m, israel.ImportePedidos);
            Assert.AreEqual(1, je.Pedidos, "el 2, empatado, para el de la ficha; el 3 es un abono");
            Assert.AreEqual(70m, je.ImportePedidos);
            Assert.AreEqual(70m, je.ImporteMedio);
        }

        [TestMethod]
        public void Familias_PorOrdenAlfabetico_YLasQueSeLlamanIgualConSuCodigo()
        {
            var fila = new FilaInformeClientes();
            fila.VentasFamilia["Z1"] = 1m;
            fila.VentasFamilia["A1"] = 1m;
            fila.VentasFamilia["A2"] = 1m;
            fila.VentasFamilia[""] = 1m;
            fila.VentasFamilia["C0"] = 0m;

            var columnas = ReglaInformeClientes.Familias(new[] { fila },
                new Dictionary<string, string> { ["Z1"] = "Beter", ["A1"] = "Eva Visnú", ["A2"] = "Eva Visnú", ["C0"] = "Cazcarra" });

            CollectionAssert.AreEqual(new[] { "Beter", "Eva Visnú (A1)", "Eva Visnú (A2)", "Sin familia" }, columnas.Select(c => c.Value).ToList());
        }

        // ---------- El Excel y el correo ----------

        private static InformeClientes Ejemplo()
        {
            DatosInformeClientes datos = Datos("JE", "IF");
            datos.Fichas[0].FechaAlta = new DateTime(2019, 3, 4, 10, 0, 0);
            datos.VentasPeriodo.Add(new VentaInformeCliente { Cliente = "100", Contacto = "0", Grupo = "COS", Familia = "Eva", Importe = 1234.5m });
            return Construir(datos);
        }

        [TestMethod]
        public void Excel_LasColumnasEnSuOrden()
        {
            CollectionAssert.AreEqual(new[]
            {
                "Número de ficha", "Cliente", "Vendedor", "Estado", "Contacto", "Dirección", "Código postal", "Localidad", "Provincia",
                "Venta 2023", "Venta 2024", "Venta 2025", "Venta 2026 hasta hoy", "Fecha de creación de la ficha",
                "Nº de visitas", "Fecha de la última visita", "Nº de llamadas", "Fecha de la última llamada", "Contactos totales", "Contactos efectivos",
                "Venta Eva", "Venta total Unión Láser", "Venta total de cursos", "Venta total de cosmética",
                "Nº de pedidos introducidos", "Importe total de los pedidos", "Importe medio por pedido"
            }, GeneradorExcelInformeClientes.Titulos(Ejemplo()));
        }

        [TestMethod]
        public void Excel_AutofiltroYPrimeraFilaInmovilizada_SinCeldasCombinadas()
        {
            byte[] bytes = new GeneradorExcelInformeClientes().GenerarBytes(Ejemplo());

            string hoja, textos, estilos;
            using (var zip = new ZipArchive(new MemoryStream(bytes)))
            {
                hoja = Leer(zip, "xl/worksheets/sheet1.xml");
                textos = Leer(zip, "xl/sharedStrings.xml");
                estilos = Leer(zip, "xl/styles.xml");
            }
            StringAssert.Contains(hoja, "autoFilter ref=\"A1:AA4\"");
            StringAssert.Contains(hoja, "ySplit=\"1\"");
            StringAssert.Contains(hoja, "state=\"frozen");
            Assert.IsFalse(hoja.Contains("mergeCell"));
            StringAssert.Contains(hoja, "1234.5");
            StringAssert.Contains(textos, "08001");
            StringAssert.Contains(estilos, "dd/mm/yyyy");
            StringAssert.Contains(estilos, "#,##0.00");
        }

        [TestMethod]
        public void Excel_SinFilas_SoloLosEncabezados()
            => Assert.IsTrue(new GeneradorExcelInformeClientes().GenerarBytes(Construir(Datos())).Length > 1000);

        private static string Leer(ZipArchive zip, string entrada)
        {
            using (var lector = new StreamReader(zip.GetEntry(entrada).Open()))
            {
                return lector.ReadToEnd();
            }
        }

        [TestMethod]
        public void Trabajo_MandaElExcelAdjunto_ConSuNombre()
        {
            var lector = A.Fake<ILectorInformeClientes>();
            A.CallTo(() => lector.Leer(null, DESDE, HOY, HOY)).Returns(Datos("JE"));
            var correo = A.Fake<IServicioCorreoElectronico>();
            string adjunto = null, para = null, cuerpo = null;
            A.CallTo(() => correo.EnviarCorreoSMTP(A<MailMessage>._)).ReturnsLazily((MailMessage m) =>
            {
                adjunto = m.Attachments.Single().Name;
                para = m.To.Single().Address;
                cuerpo = m.Body;
                return true;
            });

            InformeClientesJobsService.Enviar(lector, correo, ex => Assert.Fail(ex.ToString()), "yo@nuevavision.es", null, DESDE, HOY, HOY);

            Assert.AreEqual("Informe completo de clientes – 2026-12-29.xlsx", adjunto);
            Assert.AreEqual("yo@nuevavision.es", para);
            StringAssert.Contains(cuerpo, "01/01/2026 al 29/12/2026");
        }

        [TestMethod]
        public void Trabajo_SiFalla_LoRegistraYAvisaAQuienLoPidio()
        {
            var lector = A.Fake<ILectorInformeClientes>();
            A.CallTo(() => lector.Leer(null, DESDE, HOY, HOY)).Throws(new InvalidOperationException("sin BD"));
            var correo = A.Fake<IServicioCorreoElectronico>();
            var registrados = new List<Exception>();
            var asuntos = new List<string>();
            A.CallTo(() => correo.EnviarCorreoSMTP(A<MailMessage>._)).Invokes((MailMessage m) => asuntos.Add(m.Subject)).Returns(true);

            _ = Assert.ThrowsException<InvalidOperationException>(
                () => InformeClientesJobsService.Enviar(lector, correo, registrados.Add, "yo@nuevavision.es", null, DESDE, HOY, HOY));

            StringAssert.Contains(registrados.Single().Message, "sin BD");
            StringAssert.StartsWith(asuntos.Single(), "No se ha podido preparar");
        }

        [TestMethod]
        public void Trabajo_SinReintentosYEnLaColaDeLosLargos()
        {
            MethodInfo metodo = typeof(InformeClientesJobsService).GetMethod("Enviar", BindingFlags.Public | BindingFlags.Static);
            Assert.AreEqual(0, metodo.GetCustomAttribute<AutomaticRetryAttribute>().Attempts);
            Assert.AreEqual("indicadores", metodo.GetCustomAttribute<QueueAttribute>().Queue);
        }

        [TestMethod]
        public void Sql_ComparteLosCriteriosDeVentaYLasCarteras_YNoEscribeEnTablas()
        {
            StringAssert.Contains(LectorCoberturaCarteraSql.SQL_CARTERA, LectorCoberturaCarteraSql.SQL_FICHAS_DEL_VENDEDOR);
            StringAssert.Contains(LectorCoberturaCarteraSql.SQL_CARTERA, LectorCoberturaCarteraSql.SQL_FICHAS_POR_GRUPO);
            foreach (string sql in new[] { LectorInformeClientesSql.SQL_VENTAS_ANUALES, LectorInformeClientesSql.SQL_VENTAS_PERIODO, GestorResumenVentasUnionLaser.SQL_UNION_LASER })
            {
                StringAssert.Contains(sql, GestorResumenVentasUnionLaser.FILTRO_FACTURAS);
                StringAssert.Contains(sql, GestorResumenVentasUnionLaser.FILTRO_ALBARANES);
            }
            StringAssert.Contains(LectorInformeClientesSql.SQL_VENTAS_PERIODO, GestorResumenVentasUnionLaser.ES_UNION_LASER);
        }

        // ---------- El endpoint ----------

        private static SeguimientosClientesController Controller(UsuarioAccesoPedido usuario, List<object[]> encolados, string correo = "yo@nuevavision.es")
            => new SeguimientosClientesController(A.Fake<IServicioCorreoElectronico>())
            {
                User = new GenericPrincipal(new GenericIdentity("NUEVAVISION\\Alguien"), new string[0]),
                FichasSinContactar = new ServicioFichasSinContactar(p => Task.FromResult(usuario), null,
                    () => throw new AssertFailedException("no se lee al pedirlo"), () => throw new AssertFailedException("no se lee al pedirlo")),
                CorreoDelUsuario = u => u == "Alguien" ? correo : null,
                HoyInformeClientes = () => HOY.AddHours(10),
                EncolarInformeClientes = (c, vendedores, desde, hasta, hoy) =>
                {
                    encolados.Add(new object[] { c, vendedores, desde, hasta, hoy });
                    return "77";
                }
            };

        private static UsuarioAccesoPedido Usuario(string vendedor, params string[] grupos)
            => new UsuarioAccesoPedido { Usuario = "Alguien", Vendedor = vendedor, Equipo = new List<string>(), Grupos = grupos.ToList() };

        private static string Mensaje(object contenido) => (string)contenido.GetType().GetProperty("Message").GetValue(contenido);

        [TestMethod]
        public async Task Endpoint_UnVendedor_202YSoloSuCartera()
        {
            var encolados = new List<object[]>();

            IHttpActionResult r = await Controller(Usuario("JE"), encolados).PostInformeClientesCorreo();

            var aceptado = (NegotiatedContentResult<InformeClientesPedidoDTO>)r;
            Assert.AreEqual(HttpStatusCode.Accepted, aceptado.StatusCode);
            Assert.AreEqual("77", aceptado.Content.JobId);
            Assert.AreEqual(DESDE, aceptado.Content.Desde);
            Assert.AreEqual(HOY, aceptado.Content.Hasta);
            StringAssert.Contains(aceptado.Content.Mensaje, "Le llegará por correo a yo@nuevavision.es en unos minutos");
            object[] e = encolados.Single();
            Assert.AreEqual("yo@nuevavision.es", e[0]);
            CollectionAssert.AreEqual(new[] { "JE" }, (List<string>)e[1]);
            Assert.AreEqual(HOY, e[4]);
        }

        [TestMethod]
        public async Task Endpoint_Direccion_TodosLosDeCalle()
        {
            var encolados = new List<object[]>();

            _ = await Controller(Usuario(null, NestoAPI.Models.Constantes.GruposSeguridad.DIRECCION), encolados).PostInformeClientesCorreo(null, "2026-02-01", "2026-03-31");

            Assert.IsNull(encolados.Single()[1], "null = todos");
            Assert.AreEqual(new DateTime(2026, 2, 1), encolados.Single()[2]);
            Assert.AreEqual(new DateTime(2026, 3, 31), encolados.Single()[3]);
        }

        [TestMethod]
        public async Task Endpoint_OtroVendedorOSinCartera_403DeUsted()
        {
            var encolados = new List<object[]>();

            IHttpActionResult ajeno = await Controller(Usuario("JE"), encolados).PostInformeClientesCorreo("MRM");
            IHttpActionResult sinCartera = await Controller(Usuario(null), encolados).PostInformeClientesCorreo();

            Assert.AreEqual(HttpStatusCode.Forbidden, new ResultadoNegociado(ajeno).Codigo);
            Assert.AreEqual(ReglaInformeClientes.MOTIVO_SIN_PERMISO, Mensaje(new ResultadoNegociado(ajeno).Contenido));
            Assert.AreEqual(ReglaInformeClientes.MOTIVO_SIN_VENDEDOR, Mensaje(new ResultadoNegociado(sinCartera).Contenido));
            Assert.AreEqual(0, encolados.Count);
        }

        [TestMethod]
        public async Task Endpoint_FechasMalasOSinCorreo_400YNoEncola()
        {
            var encolados = new List<object[]>();

            var fecha = await Controller(Usuario("JE"), encolados).PostInformeClientesCorreo(null, "ayer") as BadRequestErrorMessageResult;
            var sinCorreo = await Controller(Usuario("JE"), encolados, null).PostInformeClientesCorreo() as BadRequestErrorMessageResult;

            StringAssert.Contains(fecha.Message, "«ayer» no es válida");
            Assert.AreEqual(CorreoFacturacionTienda.MENSAJE_SIN_CORREO, sinCorreo.Message);
            Assert.AreEqual(0, encolados.Count);
        }

        [TestMethod]
        public void Endpoint_PideIdentificarse()
            => Assert.IsNotNull(typeof(SeguimientosClientesController).GetMethod("PostInformeClientesCorreo").GetCustomAttribute<AuthorizeAttribute>());

        /// <summary>NegotiatedContentResult de un tipo anónimo de otro ensamblado: por reflexión.</summary>
        private sealed class ResultadoNegociado
        {
            public HttpStatusCode Codigo { get; }
            public object Contenido { get; }

            public ResultadoNegociado(IHttpActionResult resultado)
            {
                Codigo = (HttpStatusCode)resultado.GetType().GetProperty("StatusCode").GetValue(resultado);
                Contenido = resultado.GetType().GetProperty("Content").GetValue(resultado);
            }
        }
    }
}
