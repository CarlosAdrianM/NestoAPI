using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Controllers;
using NestoAPI.Infraestructure.Remesas;
using NestoAPI.Infraestructure.Remesas.ModeloImpagados;
using NestoAPI.Models.Remesas;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Web.Http.Results;

namespace NestoAPI.Tests.Infrastructure.Remesas
{
    /// <summary>
    /// Nesto#666 (18/12/26): en la pestaña Impagados, cómo se avisó al cliente antes de girar cada recibo devuelto
    /// (<see cref="ReglaAvisoImpagado"/>, <see cref="RemesasService.AnadirAvisos"/>, <see cref="LectorAvisosImpagado"/>).
    /// </summary>
    [TestClass]
    public class AvisoImpagadoTests
    {
        private static readonly DateTime DIA = new DateTime(2026, 12, 2, 10, 0, 0);

        private static GestionImpagoDTO Gestion(int id, string canal, DateTime fecha, string nota = null, string resultado = ReglaGestionImpago.NO_CONTESTA, string usuario = "Carmen")
            => new GestionImpagoDTO { Id = id, Canal = canal, Fecha = fecha, Nota = nota, Resultado = resultado, Usuario = usuario };

        #region Regla

        [TestMethod]
        public void Decidir_SinGestiones_EsCorreoEstandar()
        {
            AvisoImpagadoDTO aviso = ReglaAvisoImpagado.Decidir(null);

            Assert.AreEqual("CorreoEstandar", aviso.Tipo);
            Assert.AreEqual("Correo estándar", aviso.Texto);
            Assert.IsNull(aviso.Usuario);
            Assert.IsNull(aviso.Fecha);
            Assert.IsNull(aviso.Nota);
            Assert.AreEqual(0, aviso.Gestiones.Count);
            Assert.AreEqual("CorreoEstandar", ReglaAvisoImpagado.Decidir(new List<GestionImpagoDTO>()).Tipo);
        }

        [TestMethod]
        public void Decidir_UnaLlamada_EsLlamadaConSuUsuarioFechaResultadoYNota()
        {
            AvisoImpagadoDTO aviso = ReglaAvisoImpagado.Decidir(new[]
            {
                Gestion(1, "Llamada", DIA, "  Dice que el lunes tendrá saldo ", ReglaGestionImpago.HABRA_SALDO, "Paloma")
            });

            Assert.AreEqual("Llamada", aviso.Tipo);
            Assert.AreEqual("Llamada", aviso.Texto);
            Assert.AreEqual("Paloma", aviso.Usuario);
            Assert.AreEqual(DIA, aviso.Fecha);
            Assert.AreEqual(ReglaGestionImpago.HABRA_SALDO, aviso.Resultado);
            Assert.AreEqual("Dice que habrá saldo: se gira", aviso.TextoResultado);
            Assert.AreEqual("Dice que el lunes tendrá saldo", aviso.Nota);
            Assert.AreEqual(1, aviso.Gestiones.Count);
        }

        [TestMethod]
        public void Decidir_VariasGestiones_MandaLaMasFuerte_LlamadaSobreWhatsAppSobreCorreo()
        {
            AvisoImpagadoDTO aviso = ReglaAvisoImpagado.Decidir(new[]
            {
                Gestion(3, "Correo", DIA.AddHours(2)),
                Gestion(1, "Llamada", DIA, usuario: "Paloma"),
                Gestion(2, "WhatsApp", DIA.AddHours(1), resultado: ReglaGestionImpago.LEIDO_SIN_RESPUESTA)
            });

            Assert.AreEqual("Llamada", aviso.Tipo);
            Assert.AreEqual("Paloma", aviso.Usuario);
            CollectionAssert.AreEqual(new[] { "Llamada", "WhatsApp", "Correo" }, aviso.Gestiones.Select(g => g.Tipo).ToArray(),
                "Todas, por orden de fecha");
        }

        [TestMethod]
        public void Decidir_WhatsAppYCorreo_EsWhatsApp()
        {
            AvisoImpagadoDTO aviso = ReglaAvisoImpagado.Decidir(new[]
            {
                Gestion(1, "Correo", DIA),
                Gestion(2, "WhatsApp", DIA.AddHours(-1))
            });

            Assert.AreEqual("WhatsApp", aviso.Tipo);
            Assert.AreEqual("WhatsApp", aviso.Texto);
        }

        [TestMethod]
        public void Decidir_SoloUnCorreoApuntado_EsCorreoNoCorreoEstandar()
        {
            AvisoImpagadoDTO aviso = ReglaAvisoImpagado.Decidir(new[] { Gestion(1, "correo", DIA) });

            Assert.AreEqual("Correo", aviso.Tipo);
            Assert.AreEqual("Correo", aviso.Texto);
        }

        [TestMethod]
        public void Decidir_DosLlamadas_MandaLaMasReciente()
        {
            AvisoImpagadoDTO aviso = ReglaAvisoImpagado.Decidir(new[]
            {
                Gestion(1, "Llamada", DIA, usuario: "Paloma"),
                Gestion(2, "Llamada", DIA.AddDays(1), usuario: "Carmen", resultado: ReglaGestionImpago.PIDE_APLAZAR)
            });

            Assert.AreEqual("Carmen", aviso.Usuario);
            Assert.AreEqual(ReglaGestionImpago.PIDE_APLAZAR, aviso.Resultado);
            Assert.AreEqual(2, aviso.Gestiones.Count);
        }

        [TestMethod]
        public void Decidir_LaPrincipalSinNota_TomaLaUltimaNotaDeOtra()
        {
            AvisoImpagadoDTO aviso = ReglaAvisoImpagado.Decidir(new[]
            {
                Gestion(1, "WhatsApp", DIA, "Primera nota"),
                Gestion(2, "Correo", DIA.AddHours(1), "Segunda nota"),
                Gestion(3, "Llamada", DIA.AddHours(2), "   ")
            });

            Assert.AreEqual("Llamada", aviso.Tipo);
            Assert.AreEqual("Segunda nota", aviso.Nota);
            Assert.IsNull(aviso.Gestiones.Last().Nota, "Una nota en blanco no es una nota");
        }

        [TestMethod]
        public void Decidir_CanalDesconocido_NoCuenta()
        {
            AvisoImpagadoDTO aviso = ReglaAvisoImpagado.Decidir(new[] { Gestion(1, "Paloma mensajera", DIA, "x"), null });

            Assert.AreEqual("CorreoEstandar", aviso.Tipo);
            Assert.AreEqual(0, aviso.Gestiones.Count);
        }

        [TestMethod]
        public void Fuerza_OrdenLlamadaWhatsAppCorreoEstandar()
        {
            Assert.IsTrue(ReglaAvisoImpagado.Fuerza("Llamada") > ReglaAvisoImpagado.Fuerza("WhatsApp"));
            Assert.IsTrue(ReglaAvisoImpagado.Fuerza("WhatsApp") > ReglaAvisoImpagado.Fuerza("Correo"));
            Assert.IsTrue(ReglaAvisoImpagado.Fuerza("Correo") > ReglaAvisoImpagado.Fuerza("CorreoEstandar"));
            Assert.AreEqual(0, ReglaAvisoImpagado.Fuerza(null));
        }

        [TestMethod]
        public void Aplicar_CadaRecibo_ConLasGestionesDeSuNumeroDeOrden_YLosGastosSinAviso()
        {
            var movimientos = new List<MovimientoRemesaDTO>
            {
                new MovimientoRemesaDTO { Id = 10, Concepto = "Devolución recibo" },
                new MovimientoRemesaDTO { Id = 11, Concepto = "Devolución recibo" },
                new MovimientoRemesaDTO { Id = 12, Concepto = "Gastos Impagado 12345" }
            };
            var gestiones = new Dictionary<int, List<GestionImpagoDTO>>
            {
                [10] = new List<GestionImpagoDTO> { Gestion(1, "WhatsApp", DIA) },
                [12] = new List<GestionImpagoDTO> { Gestion(1, "WhatsApp", DIA) }
            };

            ReglaAvisoImpagado.Aplicar(movimientos, gestiones);

            Assert.AreEqual("WhatsApp", movimientos[0].Aviso.Tipo);
            Assert.AreEqual("CorreoEstandar", movimientos[1].Aviso.Tipo, "Sin nada apuntado: el correo de siempre");
            Assert.IsNull(movimientos[2].Aviso, "El apunte de gastos no es un recibo");
        }

        [TestMethod]
        public void Aplicar_SinPoderLeerLasGestiones_AvisoNull()
        {
            var movimientos = new List<MovimientoRemesaDTO> { new MovimientoRemesaDTO { Id = 10 } };

            ReglaAvisoImpagado.Aplicar(movimientos, null);

            Assert.IsNull(movimientos[0].Aviso, "No se dice «Correo estándar» sin saberlo");
        }

        #endregion

        #region Servicio

        [TestMethod]
        public void AnadirAvisos_UnaSolaLecturaParaTodoElAsiento()
        {
            ILectorAvisosImpagado lector = A.Fake<ILectorAvisosImpagado>();
            _ = A.CallTo(() => lector.Leer("1", 1195101)).Returns(new Dictionary<int, List<GestionImpagoDTO>>
            {
                [7] = new List<GestionImpagoDTO> { Gestion(1, "Llamada", DIA, "Paga el viernes") }
            });
            var movimientos = new List<MovimientoRemesaDTO>
            {
                new MovimientoRemesaDTO { Id = 7 },
                new MovimientoRemesaDTO { Id = 8 },
                new MovimientoRemesaDTO { Id = 9 }
            };

            RemesasService.AnadirAvisos("1", 1195101, movimientos, () => lector);

            _ = A.CallTo(() => lector.Leer(A<string>.Ignored, A<int>.Ignored)).MustHaveHappenedOnceExactly();
            Assert.AreEqual("Llamada", movimientos[0].Aviso.Tipo);
            Assert.AreEqual("Paga el viernes", movimientos[0].Aviso.Nota);
            Assert.AreEqual("CorreoEstandar", movimientos[1].Aviso.Tipo);
            Assert.AreEqual("CorreoEstandar", movimientos[2].Aviso.Tipo);
        }

        [TestMethod]
        public void AnadirAvisos_SinTablaDeGestiones_TodoCorreoEstandar()
        {
            // El lector devuelve vacío cuando no existe dbo.RemesasGestionesImpago.
            ILectorAvisosImpagado lector = A.Fake<ILectorAvisosImpagado>();
            _ = A.CallTo(() => lector.Leer(A<string>.Ignored, A<int>.Ignored)).Returns(new Dictionary<int, List<GestionImpagoDTO>>());
            var movimientos = new List<MovimientoRemesaDTO> { new MovimientoRemesaDTO { Id = 7 } };

            RemesasService.AnadirAvisos("1", 1, movimientos, () => lector);

            Assert.AreEqual("CorreoEstandar", movimientos[0].Aviso.Tipo);
        }

        [TestMethod]
        public void AnadirAvisos_SiLaLecturaFalla_LaListaSaleIgualConAvisoNull()
        {
            ILectorAvisosImpagado lector = A.Fake<ILectorAvisosImpagado>();
            _ = A.CallTo(() => lector.Leer(A<string>.Ignored, A<int>.Ignored)).Throws(new TimeoutException("tarda"));
            var movimientos = new List<MovimientoRemesaDTO> { new MovimientoRemesaDTO { Id = 7, Concepto = "Devolución" } };

            RemesasService.AnadirAvisos("1", 1, movimientos, () => lector);

            Assert.AreEqual(1, movimientos.Count);
            Assert.AreEqual("Devolución", movimientos[0].Concepto);
            Assert.IsNull(movimientos[0].Aviso);
        }

        [TestMethod]
        public void AnadirAvisos_SinMovimientos_NoLee()
        {
            ILectorAvisosImpagado lector = A.Fake<ILectorAvisosImpagado>();

            RemesasService.AnadirAvisos("1", 1, new List<MovimientoRemesaDTO>(), () => lector);

            A.CallTo(() => lector.Leer(A<string>.Ignored, A<int>.Ignored)).MustNotHaveHappened();
        }

        [TestMethod]
        public void AnadirAvisos_Tareas_CadaTareaLlevaElAvisoDeSuRecibo_ConUnaSolaLectura()
        {
            // Carlos 23/12/26: el aviso también en los datos de las tareas de Planner
            ILectorAvisosImpagado lector = A.Fake<ILectorAvisosImpagado>();
            _ = A.CallTo(() => lector.Leer("1", 1195101)).Returns(new Dictionary<int, List<GestionImpagoDTO>>
            {
                [7] = new List<GestionImpagoDTO> { Gestion(1, "WhatsApp", DIA), Gestion(2, "Llamada", DIA.AddHours(1), "Paga el viernes") }
            });
            var tareas = new List<TareaImpagadoDTO>
            {
                new TareaImpagadoDTO { Id = 7, Cliente = "15191" },
                new TareaImpagadoDTO { Id = 8, Cliente = "26985" }
            };

            RemesasService.AnadirAvisos("1", 1195101, tareas, () => lector);

            _ = A.CallTo(() => lector.Leer(A<string>.Ignored, A<int>.Ignored)).MustHaveHappenedOnceExactly();
            Assert.AreEqual("Llamada", tareas[0].Aviso.Tipo);
            Assert.AreEqual("Paga el viernes", tareas[0].Aviso.Nota);
            Assert.AreEqual(2, tareas[0].Aviso.Gestiones.Count);
            Assert.AreEqual("CorreoEstandar", tareas[1].Aviso.Tipo);
        }

        [TestMethod]
        public void AnadirAvisos_Tareas_SiLaLecturaFalla_LasTareasSalenIgualSinAviso()
        {
            ILectorAvisosImpagado lector = A.Fake<ILectorAvisosImpagado>();
            _ = A.CallTo(() => lector.Leer(A<string>.Ignored, A<int>.Ignored)).Throws(new TimeoutException("tarda"));
            var tareas = new List<TareaImpagadoDTO> { new TareaImpagadoDTO { Id = 7, Cliente = "15191" } };

            RemesasService.AnadirAvisos("1", 1, tareas, () => lector);

            Assert.AreEqual("15191", tareas[0].Cliente);
            Assert.IsNull(tareas[0].Aviso);
        }

        [TestMethod]
        public void SqlGestionesAsiento_UnaConsultaConNolockGuardaDeTablaYCasaPorClienteDocumentoYEfecto()
        {
            string sql = LectorAvisosImpagado.SQL_GESTIONES_ASIENTO;

            StringAssert.Contains(sql, "IF OBJECT_ID(N'dbo.RemesasGestionesImpago', N'U') IS NOT NULL");
            StringAssert.Contains(sql, "ExtractoCliente i WITH (NOLOCK)");
            StringAssert.Contains(sql, "dbo.RemesasGestionesImpago g WITH (NOLOCK)");
            StringAssert.Contains(sql, "g.Cliente = i.[Número]");
            StringAssert.Contains(sql, "g.Documento = i.[Nº Documento]");
            StringAssert.Contains(sql, "ISNULL(g.Efecto, '') = ISNULL(i.Efecto, '')");
            StringAssert.Contains(sql, "i.Asiento = @asiento");
            StringAssert.Contains(sql, "-@dias");
        }

        #endregion

        #region Endpoint

        [TestMethod]
        public async Task GetMovimientosImpagado_DevuelveElAvisoDeCadaRecibo()
        {
            IRemesasService servicio = A.Fake<IRemesasService>();
            var movimientos = new List<MovimientoRemesaDTO>
            {
                new MovimientoRemesaDTO { Id = 7, Cliente = "15191", Aviso = ReglaAvisoImpagado.Decidir(new[] { Gestion(1, "WhatsApp", DIA, "Leído") }) },
                new MovimientoRemesaDTO { Id = 8, Cliente = "26985", Aviso = ReglaAvisoImpagado.Decidir(null) }
            };
            _ = A.CallTo(() => servicio.LeerMovimientosImpagadoAsync("1", 1195101)).Returns(movimientos);
            var controller = new RemesasController(servicio);

            var resultado = await controller.GetMovimientosImpagado("1", 1195101) as OkNegotiatedContentResult<List<MovimientoRemesaDTO>>;

            Assert.IsNotNull(resultado);
            Assert.AreEqual("WhatsApp", resultado.Content[0].Aviso.Tipo);
            Assert.AreEqual("Leído", resultado.Content[0].Aviso.Nota);
            Assert.AreEqual("Correo estándar", resultado.Content[1].Aviso.Texto);
        }

        #endregion

        [TestMethod]
        public void MapearMovimiento_TraeLoQueLaRejillaDeImpagadosPintabaEnBlanco()
        {
            MovimientoRemesaDTO m = RemesasService.MapearMovimiento(new NestoAPI.Models.ExtractoCliente
            {
                Nº_Orden = 7, Número = "15191     ", Importe = 120.5m, ImportePdte = 120.5m,
                FechaVto = new DateTime(2026, 12, 10), Ruta = "AT ", Vendedor = "NV ", Fecha = new DateTime(2026, 12, 15)
            });

            Assert.AreEqual(120.5m, m.ImportePdte);
            Assert.AreEqual(new DateTime(2026, 12, 10), m.FechaVto);
            Assert.AreEqual("AT", m.Ruta);
            Assert.AreEqual("NV", m.Vendedor);
        }
    }
}
