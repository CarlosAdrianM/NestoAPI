using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Infraestructure;
using NestoAPI.Infraestructure.PedidosVenta;
using NestoAPI.Infraestructure.Vendedores;
using NestoAPI.Models;
using NestoAPI.Models.PedidosVenta;
using NestoAPI.Tests.Helpers;
using System;
using System.Collections.Generic;
using System.Data.Entity;
using System.Data.Entity.Infrastructure;
using System.Linq;
using System.Net.Mail;
using System.Threading.Tasks;
using System.Transactions;

namespace NestoAPI.Tests.Infraestructure.PedidosVenta
{
    /// <summary>
    /// Pedidos lentos (Carlos 30/11/26 y 01/12/26): el correo del pedido se monta en la petición y la descarga de las fotos y el envío
    /// van por Hangfire (interruptor PedidoVenta.CorreoPorHangfire, encendido por defecto).
    /// </summary>
    [TestClass]
    public class CorreoPedidoHangfireTests
    {
        private const string FOTO_A = "https://www.tienda.com/img/a.jpg";
        private const string ENLACE_A = "https://www.tienda.com/a.html";

        [TestInitialize]
        public void Inicializar()
        {
            NestoAPI.Infraestructure.Clientes.Direccion2ClienteSql.LectorParaTests = (e, c, k) => null;
        }

        [TestCleanup]
        public void Limpiar()
        {
            NestoAPI.Infraestructure.Clientes.Direccion2ClienteSql.LectorParaTests = null;
            InterruptorCorreoPedidoHangfire.Lector = null;
            InterruptorCorreoPedidoHangfire.Olvidar();
        }

        private static DbSet<T> FakeDbSet<T>(List<T> datos) where T : class
        {
            DbSet<T> fakeSet = A.Fake<DbSet<T>>(o => o.Implements<IQueryable<T>>().Implements<IDbAsyncEnumerable<T>>());
            A.CallTo(() => ((IQueryable<T>)fakeSet).Provider).ReturnsLazily(() => new TestDbAsyncQueryProvider<T>(datos.AsQueryable().Provider));
            A.CallTo(() => ((IQueryable<T>)fakeSet).Expression).ReturnsLazily(() => datos.AsQueryable().Expression);
            A.CallTo(() => ((IQueryable<T>)fakeSet).ElementType).Returns(typeof(T));
            A.CallTo(() => ((IQueryable<T>)fakeSet).GetEnumerator()).ReturnsLazily(() => datos.GetEnumerator());
            A.CallTo(() => ((IDbAsyncEnumerable<T>)fakeSet).GetAsyncEnumerator()).ReturnsLazily(() => new TestDbAsyncEnumerator<T>(datos.GetEnumerator()));
            return fakeSet;
        }

        private static NVEntities Db()
        {
            NVEntities db = A.Fake<NVEntities>();
            A.CallTo(() => db.Vendedores).Returns(FakeDbSet(new List<Vendedor>
            {
                new Vendedor { Empresa = "1", Número = "V01", Mail = "vendedor@nuevavision.es", Descripción = "Vendedor Uno" }
            }));
            A.CallTo(() => db.LinPedidoVtas).Returns(FakeDbSet(new List<LinPedidoVta>
            {
                new LinPedidoVta { Empresa = "1", Número = 932100, Grupo = "COS", Base_Imponible = 20 }
            }));
            A.CallTo(() => db.VendedoresPedidosGruposProductos).Returns(FakeDbSet(new List<VendedorPedidoGrupoProducto>()));
            A.CallTo(() => db.ParametrosUsuario).Returns(FakeDbSet(new List<ParametroUsuario>
            {
                new ParametroUsuario { Empresa = "1", Usuario = "carlos", Clave = Parametros.Claves.CorreoDefecto, Valor = "carlos@nuevavision.es" }
            }));
            A.CallTo(() => db.Clientes).Returns(FakeDbSet(new List<Cliente>
            {
                new Cliente { Empresa = "1", Nº_Cliente = "24236", Contacto = "0", Nombre = "Cliente Prueba", CIF_NIF = "B00000000",
                    Dirección = "c/ Mayor, 1", CodPostal = "28001", Población = "Madrid", Provincia = "Madrid", Teléfono = "910000000" }
            }));
            A.CallTo(() => db.PlazosPago).Returns(FakeDbSet(new List<PlazoPago>()));
            A.CallTo(() => db.EnviosAgencias).Returns(FakeDbSet(new List<EnviosAgencia>()));
            return db;
        }

        private static PedidoVentaDTO Pedido(string formaVenta = "VAR") => new PedidoVentaDTO
        {
            empresa = "1",
            numero = 932100,
            cliente = "24236",
            contacto = "0",
            fecha = new DateTime(2026, 12, 1),
            vendedor = "V01",
            Usuario = "NUEVAVISION\\carlos",
            iva = "G21",
            Lineas = new List<LineaPedidoVentaDTO>
            {
                new LineaPedidoVentaDTO { id = 1, tipoLinea = Constantes.TiposLineaVenta.PRODUCTO, Producto = "A", texto = "CREMA A", Cantidad = 2,
                    PrecioUnitario = 10, almacen = Constantes.Almacenes.ALGETE, formaVenta = formaVenta, fechaEntrega = new DateTime(2026, 12, 2) },
                new LineaPedidoVentaDTO { id = 2, tipoLinea = Constantes.TiposLineaVenta.PRODUCTO, Producto = "SINFOTO", texto = "SERUM", Cantidad = 1,
                    PrecioUnitario = 5, almacen = Constantes.Almacenes.ALGETE, formaVenta = formaVenta, fechaEntrega = new DateTime(2026, 12, 2) },
                new LineaPedidoVentaDTO { id = 3, tipoLinea = Constantes.TiposLineaVenta.PRODUCTO, Producto = "A", texto = "CREMA A (otra)", Cantidad = 1,
                    PrecioUnitario = 10, almacen = Constantes.Almacenes.ALGETE, formaVenta = formaVenta, fechaEntrega = new DateTime(2026, 12, 2) }
            }
        };

        private static Task<string> Imagen(string producto) => Task.FromResult(producto == "A" ? FOTO_A : string.Empty);
        private static Task<string> Enlace(string producto) => Task.FromResult(producto == "A" ? ENLACE_A : null);

        private static GestorPresupuestos Gestor(PedidoVentaDTO pedido, IServicioCorreoElectronico correo, bool porHangfire,
            Func<CorreoPedidoPendiente, string> encolar = null)
        {
            var gestor = new GestorPresupuestos(pedido, null, Db(), A.Fake<IServicioVendedores>(), A.Fake<IServicioGestorStocks>(), correo, Imagen)
            {
                CorreoPorHangfire = () => porHangfire,
                RutaEnlaceProvider = Enlace
            };
            if (encolar != null)
            {
                gestor.EncolarCorreo = encolar;
            }
            return gestor;
        }

        private static (IServicioCorreoElectronico servicio, List<MailMessage> enviados) Correo(bool acepta = true)
        {
            var enviados = new List<MailMessage>();
            IServicioCorreoElectronico servicio = A.Fake<IServicioCorreoElectronico>();
            A.CallTo(() => servicio.EnviarCorreoSMTP(A<MailMessage>._)).ReturnsLazily((MailMessage m) => { enviados.Add(m); return acepta; });
            return (servicio, enviados);
        }

        private static async Task<MailMessage> ComoHoy(PedidoVentaDTO pedido)
        {
            var (servicio, enviados) = Correo();
            await Gestor(pedido, servicio, porHangfire: false).EnviarCorreo();
            return enviados.Single();
        }

        private static void ComprobarIguales(MailMessage esperado, MailMessage real)
        {
            Assert.AreEqual(esperado.Subject, real.Subject);
            Assert.AreEqual(esperado.Body, real.Body);
            Assert.AreEqual(esperado.IsBodyHtml, real.IsBodyHtml);
            Assert.AreEqual(esperado.Priority, real.Priority);
            Assert.AreEqual(esperado.From?.Address, real.From?.Address);
            CollectionAssert.AreEquivalent(esperado.To.Select(d => d.Address).ToList(), real.To.Select(d => d.Address).ToList());
            CollectionAssert.AreEquivalent(esperado.CC.Select(d => d.Address).ToList(), real.CC.Select(d => d.Address).ToList());
        }

        [TestMethod]
        public async Task Encendido_SeEncolaYNoSeEnviaNiSePidenFotosEnLaPeticion()
        {
            var (servicio, enviados) = Correo();
            CorreoPedidoPendiente encolado = null;
            int fotosPedidas = 0;
            var gestor = new GestorPresupuestos(Pedido(), null, Db(), A.Fake<IServicioVendedores>(), A.Fake<IServicioGestorStocks>(), servicio,
                p => { fotosPedidas++; return Imagen(p); })
            {
                CorreoPorHangfire = () => true,
                RutaEnlaceProvider = p => { fotosPedidas++; return Enlace(p); },
                EncolarCorreo = c => { encolado = c; return "42"; }
            };

            await gestor.EnviarCorreo();

            Assert.IsTrue(gestor.CorreoEncolado);
            Assert.IsFalse(gestor.CorreoEsperaATransaccion, "Sin transacción, al momento, como siempre");
            Assert.AreEqual(0, enviados.Count, "El SMTP no va en la petición");
            Assert.AreEqual(0, fotosPedidas, "Las fotos las pide el job");
            Assert.IsNotNull(encolado);
            CollectionAssert.AreEqual(new List<string> { "A", "SINFOTO" }, encolado.Productos, "Cada producto una vez");
            Assert.IsTrue(encolado.Cuerpo.Contains(encolado.MarcaImagen(0)));
        }

        [TestMethod]
        public async Task Apagado_SeEnviaEnLaPeticionComoHoy()
        {
            var (servicio, enviados) = Correo();
            bool encolado = false;
            GestorPresupuestos gestor = Gestor(Pedido(), servicio, porHangfire: false, c => { encolado = true; return "1"; });

            await gestor.EnviarCorreo();

            Assert.IsFalse(gestor.CorreoEncolado);
            Assert.IsFalse(encolado);
            Assert.AreEqual(1, enviados.Count);
            StringAssert.Contains(enviados[0].Body, FOTO_A);
        }

        [TestMethod]
        public async Task ElJob_MandaLoMismoQueElCorreoDeSiempre_ConFotosEnlacesYCopiaATiendaOnline()
        {
            MailMessage deSiempre = await ComoHoy(Pedido());
            CorreoPedidoPendiente encolado = null;
            GestorPresupuestos gestor = Gestor(Pedido(), Correo().servicio, porHangfire: true, c => { encolado = c; return "7"; });
            await gestor.EnviarCorreo();
            var (servicioJob, enviadosJob) = Correo();

            CorreoPedidoJobs.Enviar(encolado, Imagen, Enlace, servicioJob);

            Assert.IsTrue(deSiempre.CC.Any(c => c.Address == Constantes.Correos.TIENDA_ONLINE), "Falta la foto de SINFOTO");
            StringAssert.Contains(deSiempre.Body, "<a href=\"");
            ComprobarIguales(deSiempre, enviadosJob.Single());
            Assert.IsFalse(enviadosJob.Single().Body.Contains("[[nesto-"), "No queda ninguna marca");
        }

        [TestMethod]
        public async Task ElJob_ConTodasLasFotosYFormaVentaDeLaTienda_LaCopiaComoSiempre()
        {
            PedidoVentaDTO conFotos = Pedido(Constantes.FormasVenta.TIENDA_ONLINE);
            conFotos.Lineas = conFotos.Lineas.Where(l => l.Producto != "SINFOTO").ToList();
            MailMessage deSiempre = await ComoHoy(conFotos);

            PedidoVentaDTO otraVez = Pedido(Constantes.FormasVenta.TIENDA_ONLINE);
            otraVez.Lineas = otraVez.Lineas.Where(l => l.Producto != "SINFOTO").ToList();
            CorreoPedidoPendiente encolado = null;
            await Gestor(otraVez, Correo().servicio, porHangfire: true, c => { encolado = c; return "8"; }).EnviarCorreo();
            var (servicioJob, enviadosJob) = Correo();
            CorreoPedidoJobs.Enviar(encolado, Imagen, Enlace, servicioJob);

            ComprobarIguales(deSiempre, enviadosJob.Single());
            Assert.AreEqual(1, enviadosJob.Single().CC.Count(c => c.Address == Constantes.Correos.TIENDA_ONLINE));
        }

        [TestMethod]
        public async Task SiFallaElEncolado_SeEnviaEnLaPeticion_YEsElMismoCorreo()
        {
            MailMessage deSiempre = await ComoHoy(Pedido());
            var (servicio, enviados) = Correo();
            GestorPresupuestos gestor = Gestor(Pedido(), servicio, porHangfire: true, c => throw new InvalidOperationException("Hangfire caído"));

            await gestor.EnviarCorreo();

            Assert.IsFalse(gestor.CorreoEncolado);
            ComprobarIguales(deSiempre, enviados.Single());
        }

        [TestMethod]
        public void ElJob_SiElSmtpNoLoAcepta_LanzaParaQueHangfireReintente()
        {
            CorreoPedidoPendiente correo = CorreoPedidoPendiente.Nuevo(1, "24236");
            correo.De = new DireccionCorreoPedido { Direccion = "nesto@nuevavision.es" };
            correo.Para.Add(new DireccionCorreoPedido { Direccion = "vendedor@nuevavision.es" });
            correo.Asunto = "Pedido 1 - c/ 15191";
            correo.Cuerpo = "<p>hola</p>";
            var (servicio, enviados) = Correo(acepta: false);

            _ = Assert.ThrowsException<Exception>(() => CorreoPedidoJobs.Enviar(correo, Imagen, Enlace, servicio));
            Assert.AreEqual(1, enviados.Count);
        }

        [TestMethod]
        public void ElJob_SeSerializaYSeVuelveALeerIgual()
        {
            CorreoPedidoPendiente correo = CorreoPedidoPendiente.Nuevo(932100, "24236");
            correo.De = new DireccionCorreoPedido { Direccion = "nesto@nuevavision.es" };
            correo.Copia.Add(new DireccionCorreoPedido { Direccion = "carlos@nuevavision.es", Nombre = "Carlos" });
            correo.Cuerpo = "<img src=\"" + correo.MarcaImagen(correo.Indice("A")) + "\">";
            correo.Prioridad = (int)MailPriority.High;

            CorreoPedidoPendiente leido = Newtonsoft.Json.JsonConvert.DeserializeObject<CorreoPedidoPendiente>(Newtonsoft.Json.JsonConvert.SerializeObject(correo));

            Assert.AreEqual(correo.Token, leido.Token);
            Assert.AreEqual(correo.Cuerpo, leido.Cuerpo);
            CollectionAssert.AreEqual(correo.Productos, leido.Productos);
            Assert.AreEqual(MailPriority.High, leido.AMailMessage().Priority);
            Assert.AreEqual("Carlos", leido.AMailMessage().CC.Single().DisplayName);
        }

        [TestMethod]
        public void Interruptor_SinFilaOEncendido_PorHangfire_ConCeroOApagado_EnLaPeticion()
        {
            Assert.IsTrue(InterruptorCorreoPedidoHangfire.Interpretar(null));
            Assert.IsTrue(InterruptorCorreoPedidoHangfire.Interpretar("1"));
            Assert.IsTrue(InterruptorCorreoPedidoHangfire.Interpretar("Sí"));
            Assert.IsFalse(InterruptorCorreoPedidoHangfire.Interpretar("0"));
            Assert.IsFalse(InterruptorCorreoPedidoHangfire.Interpretar(" apagado "));
            Assert.IsFalse(InterruptorCorreoPedidoHangfire.Interpretar("false"));
        }

        [TestMethod]
        public void Interruptor_LeeSoloLaFilaDeDefecto_YSiFallaVaPorHangfire()
        {
            ILectorParametrosUsuario lector = A.Fake<ILectorParametrosUsuario>();
            A.CallTo(() => lector.LeerParametroSinDefecto("1", "(defecto)", InterruptorCorreoPedidoHangfire.CLAVE)).Returns("0");
            InterruptorCorreoPedidoHangfire.Lector = lector;
            InterruptorCorreoPedidoHangfire.Olvidar();
            Assert.IsFalse(InterruptorCorreoPedidoHangfire.Encendido());
            A.CallTo(() => lector.LeerParametro(A<string>._, A<string>._, A<string>._)).MustNotHaveHappened();

            A.CallTo(() => lector.LeerParametroSinDefecto(A<string>._, A<string>._, A<string>._)).Throws(new Exception("sin BD"));
            InterruptorCorreoPedidoHangfire.Olvidar();
            Assert.IsTrue(InterruptorCorreoPedidoHangfire.Encendido());
        }

        // Regresión 01/12/26 22:16 (UnirPedidos): el correo se encolaba en Hangfire DENTRO del TransactionScope de la unión; la conexión
        // de Hangfire escalaba a MSDTC (deshabilitado), la transacción moría y la unión no se hacía.

        private static TransactionScope Transaccion()
            => new TransactionScope(TransactionScopeOption.Required, TransactionScopeAsyncFlowOption.Enabled);

        [TestMethod]
        public async Task DentroDeUnaTransaccion_NoSeEncolaDentro_SeEncolaAlConfirmarseYFueraDeElla()
        {
            var (servicio, enviados) = Correo();
            CorreoPedidoPendiente encolado = null;
            bool encoladoConTransaccion = true;
            GestorPresupuestos gestor = Gestor(Pedido(), servicio, porHangfire: true, c =>
            {
                encolado = c;
                encoladoConTransaccion = Transaction.Current != null;
                return "9";
            });

            using (TransactionScope transaccion = Transaccion())
            {
                await gestor.EnviarCorreo("Modificación");

                Assert.IsNull(encolado, "Dentro de la transacción no se toca Hangfire (otra conexión → MSDTC)");
                Assert.AreEqual(0, enviados.Count);
                Assert.IsTrue(gestor.CorreoEsperaATransaccion);
                Assert.IsFalse(gestor.CorreoEncolado);
                Assert.AreEqual(TransactionStatus.Active, Transaction.Current.TransactionInformation.Status, "La transacción sigue viva");
                transaccion.Complete();
            }

            Assert.IsNotNull(encolado, "Confirmada la transacción, se encola");
            Assert.IsFalse(encoladoConTransaccion, "Se encola fuera de cualquier transacción");
            Assert.AreSame(gestor.CorreoPendiente, encolado);
            Assert.AreEqual(0, enviados.Count, "El SMTP lo hace el job");
        }

        [TestMethod]
        public async Task DentroDeUnaTransaccionQueSeDeshace_NiSeEncolaNiSeEnvia()
        {
            var (servicio, enviados) = Correo();
            bool encolado = false;
            GestorPresupuestos gestor = Gestor(Pedido(), servicio, porHangfire: true, c => { encolado = true; return "10"; });

            using (Transaccion())
            {
                await gestor.EnviarCorreo();
                // Sin Complete: la unión falla y se deshace
            }

            Assert.IsFalse(encolado, "Sin pedido guardado no hay correo");
            Assert.AreEqual(0, enviados.Count);
        }

        [TestMethod]
        public async Task DentroDeUnaTransaccion_SiFallaElEncolado_SeEnviaAlConfirmarse_ElMismoCorreo()
        {
            MailMessage deSiempre = await ComoHoy(Pedido());
            var (servicio, enviados) = Correo();
            GestorPresupuestos gestor = Gestor(Pedido(), servicio, porHangfire: true, c => throw new InvalidOperationException("Hangfire caído"));

            using (TransactionScope transaccion = Transaccion())
            {
                await gestor.EnviarCorreo();
                Assert.AreEqual(0, enviados.Count, "Ni el respaldo va dentro de la transacción");
                transaccion.Complete();
            }

            ComprobarIguales(deSiempre, enviados.Single());
        }

        [TestMethod]
        public async Task Apagado_DentroDeUnaTransaccion_SeEnviaEnLaPeticionComoAntes()
        {
            var (servicio, enviados) = Correo();
            bool encolado = false;
            GestorPresupuestos gestor = Gestor(Pedido(), servicio, porHangfire: false, c => { encolado = true; return "11"; });

            using (TransactionScope transaccion = Transaccion())
            {
                await gestor.EnviarCorreo();
                Assert.AreEqual(1, enviados.Count, "El SMTP no toca la BD: como antes del correo por Hangfire");
                transaccion.Complete();
            }

            Assert.IsFalse(encolado);
            Assert.IsFalse(gestor.CorreoEsperaATransaccion);
        }

        [TestMethod]
        public void Interruptor_DentroDeUnaTransaccion_SeLeeFueraDeElla()
        {
            bool leidoConTransaccion = true;
            ILectorParametrosUsuario lector = A.Fake<ILectorParametrosUsuario>();
            A.CallTo(() => lector.LeerParametroSinDefecto(A<string>._, A<string>._, A<string>._))
                .ReturnsLazily(() => { leidoConTransaccion = Transaction.Current != null; return "1"; });
            InterruptorCorreoPedidoHangfire.Lector = lector;
            InterruptorCorreoPedidoHangfire.Olvidar();

            using (TransactionScope transaccion = Transaccion())
            {
                Assert.IsTrue(InterruptorCorreoPedidoHangfire.Encendido());
                Assert.AreEqual(TransactionStatus.Active, Transaction.Current.TransactionInformation.Status);
                transaccion.Complete();
            }

            Assert.IsFalse(leidoConTransaccion, "La lectura (su propio NVEntities) va fuera de la transacción de quien guarda");
        }
    }
}
