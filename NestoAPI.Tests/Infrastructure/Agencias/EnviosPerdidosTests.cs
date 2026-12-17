using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Security.Claims;
using System.Threading.Tasks;
using System.Web.Http;
using System.Web.Http.Results;
using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Controllers;
using NestoAPI.Infraestructure.Agencias;
using NestoAPI.Infraestructure.Agencias.Perdidos;
using NestoAPI.Models;
using NestoAPI.Models.Agencias;

namespace NestoAPI.Tests.Infrastructure.Agencias
{
    /// <summary>
    /// Envíos que pierde la agencia (Carlos 17/12/26): se repone con una nota de entrega ya facturada, el coste va al gasto de la agencia
    /// (diario _PerdAgen) y NO se reclama. El coste solo lo ven Dirección, Informática y Compras.
    /// </summary>
    [TestClass]
    public class EnviosPerdidosTests
    {
        private const int ENVIO = 252100;
        private const int PEDIDO = 930500;
        private static readonly DateTime HOY = new DateTime(2026, 12, 17);

        // ===== Reglas: cuándo se puede =====

        [TestMethod]
        public void MotivoNoPuede_TramitadoEIncidentadoSinReembolso_SePuede()
        {
            Assert.IsNull(ReglasEnvioPerdido.MotivoNoPuede(Situacion(Constantes.Agencias.ESTADO_TRAMITADO)));
            Assert.IsNull(ReglasEnvioPerdido.MotivoNoPuede(Situacion(Constantes.Agencias.ESTADO_INCIDENTADO)));
        }

        [TestMethod]
        public void MotivoNoPuede_LosQueNo()
        {
            Assert.AreEqual(CodigosEnvioPerdido.ESTADO_ENVIO, ReglasEnvioPerdido.MotivoNoPuede(Situacion(Constantes.Agencias.ESTADO_PENDIENTE)).Codigo);
            Assert.AreEqual(CodigosEnvioPerdido.ESTADO_ENVIO, ReglasEnvioPerdido.MotivoNoPuede(Situacion(Constantes.Agencias.ESTADO_ENTREGADO)).Codigo);
            Assert.AreEqual(CodigosEnvioPerdido.ESTADO_ENVIO, ReglasEnvioPerdido.MotivoNoPuede(Situacion(Constantes.Agencias.ESTADO_DEVUELTO)).Codigo);

            SituacionEnvioPerdido repartoPropio = Situacion(Constantes.Agencias.ESTADO_TRAMITADO);
            repartoPropio.Agencia = Constantes.Agencias.AGENCIA_REPARTO_PROPIO;
            Assert.AreEqual(CodigosEnvioPerdido.REPARTO_PROPIO, ReglasEnvioPerdido.MotivoNoPuede(repartoPropio).Codigo);

            SituacionEnvioPerdido conReembolso = Situacion(Constantes.Agencias.ESTADO_TRAMITADO);
            conReembolso.Reembolso = 35m;
            Assert.AreEqual(CodigosEnvioPerdido.CON_REEMBOLSO, ReglasEnvioPerdido.MotivoNoPuede(conReembolso).Codigo);

            SituacionEnvioPerdido yaRegistrado = Situacion(Constantes.Agencias.ESTADO_TRAMITADO);
            yaRegistrado.Registrado = true;
            Assert.AreEqual(CodigosEnvioPerdido.YA_REGISTRADO, ReglasEnvioPerdido.MotivoNoPuede(yaRegistrado).Codigo);

            SituacionEnvioPerdido haVuelto = Situacion(Constantes.Agencias.ESTADO_INCIDENTADO);
            haVuelto.HaVuelto = true;
            Assert.AreEqual(CodigosEnvioPerdido.ESTADO_ENVIO, ReglasEnvioPerdido.MotivoNoPuede(haVuelto).Codigo);
        }

        // ===== Reglas: líneas y coste =====

        [TestMethod]
        public void LineasDeProducto_SinPortesNiTextos()
        {
            var lineas = new List<LineaEnvioPerdidoLeida>
            {
                Linea(1, "PROD1", 2, 5m),
                new LineaEnvioPerdidoLeida { NumeroOrden = 2, TipoLinea = 2, Producto = "62400000", Cantidad = 1 },
                new LineaEnvioPerdidoLeida { NumeroOrden = 3, TipoLinea = 1, Producto = null, Cantidad = 0 }
            };
            CollectionAssert.AreEqual(new[] { 1 }, ReglasEnvioPerdido.LineasDeProducto(lineas).Select(l => l.NumeroOrden).ToList());
        }

        [TestMethod]
        public void Elegir_SinPeticionTodas_ConPeticionLasPedidasYValidadas()
        {
            var delEnvio = new List<LineaEnvioPerdidoLeida> { Linea(1, "PROD1", 3, 5m), Linea(2, "PROD2", 1, 7m) };

            Assert.AreEqual(2, ReglasEnvioPerdido.Elegir(delEnvio, null, out _).Count);

            List<LineaAReponer> una = ReglasEnvioPerdido.Elegir(delEnvio, new[] { new EnvioPerdidoLineaPeticionDTO { NumeroOrden = 1, Cantidad = 2 } }, out _);
            Assert.AreEqual(1, una.Count);
            Assert.AreEqual(2, una[0].Cantidad);

            Assert.IsNull(ReglasEnvioPerdido.Elegir(delEnvio, new[] { new EnvioPerdidoLineaPeticionDTO { NumeroOrden = 1, Cantidad = 4 } }, out string demasiadas));
            StringAssert.Contains(demasiadas, "salieron 3");
            Assert.IsNull(ReglasEnvioPerdido.Elegir(delEnvio, new[] { new EnvioPerdidoLineaPeticionDTO { NumeroOrden = 9, Cantidad = 1 } }, out string ajena));
            StringAssert.Contains(ajena, "no es de este envío");
        }

        [TestMethod]
        public void CosteUnitario_ElDeLaLineaOElPrecioMedio()
        {
            Assert.AreEqual(5m, ReglasEnvioPerdido.CosteUnitario(Linea(1, "P", 1, 5m)));
            LineaEnvioPerdidoLeida sinCoste = Linea(1, "P", 1, 0m);
            sinCoste.PrecioMedio = 3.25m;
            Assert.AreEqual(3.25m, ReglasEnvioPerdido.CosteUnitario(sinCoste));
        }

        // ===== Reglas: el asiento del coste =====

        [TestMethod]
        public void AsientoCoste_GastoDeLaAgenciaContraVariacion_EnElDiarioPropioYCuadrado()
        {
            var lineas = new List<LineaAReponer>
            {
                new LineaAReponer { Linea = Linea(1, "P1", 2, 10m, "COS"), Cantidad = 2 },
                new LineaAReponer { Linea = Linea(2, "P2", 1, 5.5m, "ACP"), Cantidad = 1 }
            };
            var variacion = new Dictionary<string, string> { ["COS"] = "61000001", ["ACP"] = "61000002" };

            List<PreContabilidad> asiento = ReglasEnvioPerdido.AsientoCoste(Cabecera(), "62400016", lineas, variacion, false, out string error);

            Assert.IsNull(error);
            Assert.AreEqual(3, asiento.Count);
            Assert.IsTrue(asiento.All(a => a.Diario == ReglasEnvioPerdido.DIARIO));
            Assert.AreEqual("_PerdAgen", ReglasEnvioPerdido.DIARIO);
            Assert.AreEqual(25.5m, asiento.Single(a => a.Nº_Cuenta == "62400016").Debe);
            Assert.AreEqual(asiento.Sum(a => a.Debe), asiento.Sum(a => a.Haber));
            Assert.IsTrue(asiento.All(a => a.Concepto.Contains("GLS") && a.Concepto.Contains(ENVIO.ToString())));
            Assert.IsTrue(asiento.All(a => a.Concepto.Length <= 50));
            PreContabilidad gasto = asiento.Single(a => a.Nº_Cuenta == "62400016");
            Assert.IsNotNull(gasto.CentroCoste, "Las 62x piden centro de coste en prdContabilizar");
            Assert.IsNotNull(gasto.Departamento);
        }

        [TestMethod]
        public void AsientoCoste_Deshacer_AlReves()
        {
            var lineas = new List<LineaAReponer> { new LineaAReponer { Linea = Linea(1, "P1", 1, 8m, "COS"), Cantidad = 1 } };
            var variacion = new Dictionary<string, string> { ["COS"] = "61000001" };

            List<PreContabilidad> asiento = ReglasEnvioPerdido.AsientoCoste(Cabecera(), "62400016", lineas, variacion, true, out _);

            Assert.AreEqual(8m, asiento.Single(a => a.Nº_Cuenta == "62400016").Haber);
            Assert.AreEqual(8m, asiento.Single(a => a.Nº_Cuenta == "61000001").Debe);
        }

        [TestMethod]
        public void AsientoCoste_SinCuentaDeVariacion_Error_YSinCosteNada()
        {
            var lineas = new List<LineaAReponer> { new LineaAReponer { Linea = Linea(1, "P1", 1, 8m, "XXX"), Cantidad = 1 } };
            Assert.IsNull(ReglasEnvioPerdido.AsientoCoste(Cabecera(), "62400016", lineas, new Dictionary<string, string>(), false, out string error));
            StringAssert.Contains(error, "XXX");

            var sinCoste = new List<LineaAReponer> { new LineaAReponer { Linea = Linea(1, "P1", 1, 0m, "XXX"), Cantidad = 1 } };
            Assert.AreEqual(0, ReglasEnvioPerdido.AsientoCoste(Cabecera(), "62400016", sinCoste, null, false, out _).Count);
        }

        [TestMethod]
        public void CuentaGasto_ParametroValidoOLaDeLaAgencia()
        {
            Assert.AreEqual("62400099", ReglasEnvioPerdido.CuentaGasto("62400099", 1));
            Assert.AreEqual("62400016", ReglasEnvioPerdido.CuentaGasto("raro", 1));
            Assert.AreEqual("62400016", ReglasEnvioPerdido.CuentaGasto(null, 1));
            Assert.AreEqual("62400016", ReglasEnvioPerdido.CuentaGasto(null, 2), "La 2 es una GLS, no OnTime");
            Assert.AreEqual("62400015", ReglasEnvioPerdido.CuentaGasto(null, 4), "OnTime");
            Assert.AreEqual(ReglasEnvioPerdido.CUENTA_POR_DEFECTO, ReglasEnvioPerdido.CuentaGasto(null, 77));
        }

        // ===== Reglas: recibos =====

        [TestMethod]
        public void Retenibles_SoloCarteraPendienteSinRemesa_YAvisoDeLosDemas()
        {
            var avisos = new List<string>();
            List<EfectoEnvioPerdidoLeido> retenibles = ReglasEnvioPerdido.Retenibles(new[]
            {
                Efecto(1, 50m, null, null),
                Efecto(2, 50m, 777, null),
                Efecto(3, 0m, null, null),
                Efecto(4, 50m, null, "RTN")
            }, avisos);

            CollectionAssert.AreEqual(new[] { 1 }, retenibles.Select(e => e.Id).ToList());
            Assert.AreEqual(3, avisos.Count);
            Assert.IsTrue(avisos.Any(a => a.Contains("remesa 777")));
        }

        [TestMethod]
        public void TocaLiberar_AlEntregarseLaReposicionOSinNota()
        {
            EnvioPerdidoDTO r = Registro();
            r.EfectosRetenidos.Add(new EfectoRetenidoPerdido { Id = 1 });
            Assert.IsFalse(ReglasEnvioPerdido.TocaLiberar(r, true, Constantes.Agencias.ESTADO_TRAMITADO));
            Assert.IsTrue(ReglasEnvioPerdido.TocaLiberar(r, true, Constantes.Agencias.ESTADO_ENTREGADO));
            Assert.IsTrue(ReglasEnvioPerdido.TocaLiberar(r, false, null));
            r.EfectosLiberados = HOY;
            Assert.IsFalse(ReglasEnvioPerdido.TocaLiberar(r, true, Constantes.Agencias.ESTADO_ENTREGADO));
        }

        // ===== Reglas: quién ve el coste =====

        [TestMethod]
        public void VeCoste_DireccionInformaticaYCompras_NadieMas()
        {
            Assert.IsTrue(ReglasEnvioPerdido.VeCoste(Usuario("a", Constantes.GruposSeguridad.DIRECCION)));
            Assert.IsTrue(ReglasEnvioPerdido.VeCoste(Usuario("b", Constantes.GruposSeguridad.INFORMATICA)));
            Assert.IsTrue(ReglasEnvioPerdido.VeCoste(Usuario("c", Constantes.GruposSeguridad.COMPRAS)));
            Assert.IsFalse(ReglasEnvioPerdido.VeCoste(Usuario("d", Constantes.GruposSeguridad.ADMINISTRACION)));
            Assert.IsFalse(ReglasEnvioPerdido.VeCoste(Usuario("e", Constantes.GruposSeguridad.ALMACEN)));
            Assert.IsFalse(ReglasEnvioPerdido.VeCoste(null));
        }

        [TestMethod]
        public void Ocultar_QuitaTodosLosCostes()
        {
            EnvioPerdidoDTO r = Registro();
            var prep = new EnvioPerdidoPreparacionDTO
            {
                Coste = 20m,
                Lineas = new List<EnvioPerdidoLineaDTO> { new EnvioPerdidoLineaDTO { Coste = 10m, Cantidad = 2 } },
                Registro = r
            };

            ReglasEnvioPerdido.Ocultar(prep, false);

            Assert.IsFalse(prep.VeCoste);
            Assert.IsNull(prep.Coste);
            Assert.IsNull(prep.Lineas[0].Coste);
            Assert.IsNull(r.Coste);
            Assert.IsTrue(r.Lineas.All(l => l.CosteUnitario == null));
            Assert.AreEqual(12, r.AsientoCoste, "El número de asiento sí lo ve cualquiera");

            EnvioPerdidoDTO conCoste = ReglasEnvioPerdido.Ocultar(Registro(), true);
            Assert.IsTrue(conCoste.VeCoste);
            Assert.AreEqual(20m, conCoste.Coste);
        }

        // ===== Reglas: productos por agencia, textos y propuesta =====

        [TestMethod]
        public void ProductosPorAgencia_SumaUnidadesEnviosYCoste_SinAnulados()
        {
            EnvioPerdidoDTO a = Registro();
            EnvioPerdidoDTO b = Registro();
            b.Envio = ENVIO + 1;
            EnvioPerdidoDTO anulado = Registro();
            anulado.Envio = ENVIO + 2;
            anulado.Estado = EstadosEnvioPerdido.ANULADA;

            List<EnvioPerdidoProductoDTO> filas = ReglasEnvioPerdido.ProductosPorAgencia(new[] { a, b, anulado }, n => "GLS",
                new Dictionary<string, string> { ["P1"] = "Champú" });

            EnvioPerdidoProductoDTO p1 = filas.Single(f => f.Producto == "P1");
            Assert.AreEqual(4, p1.Unidades);
            Assert.AreEqual(2, p1.Envios);
            Assert.AreEqual(40m, p1.Coste);
            Assert.AreEqual("Champú", p1.Nombre);
            Assert.AreEqual("GLS", p1.NombreAgencia);
        }

        [TestMethod]
        public void TextoBajaStockNota_SoloEnLaNotaDeReposicion()
        {
            string comentario = "Dejar en conserjería\r\n" + ReglasEnvioPerdido.ComentarioNota(ENVIO, "GLS", PEDIDO) + "\r\nSE SIRVE EN CUANTO HAYA STOCK";
            string texto = ReglasEnvioPerdido.TextoBajaStockNota(comentario);
            Assert.AreEqual($"Reposición envío {ENVIO} perdido por GLS", texto);
            Assert.IsTrue(texto.Length <= 50);
            Assert.IsNull(ReglasEnvioPerdido.TextoBajaStockNota("Nota de lo pendiente del pedido 1"));
            Assert.IsNull(ReglasEnvioPerdido.TextoBajaStockNota(null));
        }

        [TestMethod]
        public void ReglaAgenciaReposicion_OtraQueNoSeaLaQueLoPerdio()
        {
            Func<int, string> nombre = n => n == 1 || n == 5 ? "GLS" : "Otra" + n;
            Assert.IsTrue(ReglaAgenciaReposicion.MismaAgencia(5, 1, nombre), "GLS de la espejo es la misma");
            Assert.AreEqual(8, ReglaAgenciaReposicion.Otra(1, new[] { 1, 5, 8, 10 }, nombre));
            Assert.IsNull(ReglaAgenciaReposicion.Otra(1, new[] { 1, 5 }, nombre));
        }

        [TestMethod]
        public void EstadoYReposicionTerminada()
        {
            EnvioPerdidoDTO r = Registro();
            Assert.AreEqual("Pendiente de salir", ReglasEnvioPerdido.EstadoReposicion(r, true, null, null, null));
            Assert.IsFalse(ReglasEnvioPerdido.ReposicionTerminada(r, true, null));
            Assert.IsTrue(ReglasEnvioPerdido.ReposicionTerminada(r, true, Constantes.Agencias.ESTADO_ENTREGADO));
            Assert.AreEqual("Entregada el 17/12/26", ReglasEnvioPerdido.EstadoReposicion(r, true, 1, Constantes.Agencias.ESTADO_ENTREGADO, HOY));
        }

        // ===== Servicio =====

        [TestMethod]
        public async Task Registrar_Ensayo_NoEscribeNada_YElMensajeNoLlevaImportes()
        {
            (ServicioEnviosPerdidos servicio, IDatosEnviosPerdidos _, IEscrituraEnviosPerdidos escritura) = Servicio();

            ResultadoCircuito<EnvioPerdidoResultadoDTO> r = await servicio.RegistrarAsync(ENVIO, new EnvioPerdidoPeticionDTO { Solucion = "reponer" }, "Aida");

            Assert.AreEqual(TipoResultadoCircuito.Correcto, r.Tipo);
            Assert.IsTrue(r.Contenido.Ensayo);
            Assert.AreEqual(30m, r.Contenido.Coste);
            Assert.IsFalse(r.Contenido.Mensaje.Contains("€"), r.Contenido.Mensaje);
            A.CallTo(() => escritura.RegistrarReponerAsync(A<PlanReponerPerdido>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task Registrar_DeVerdad_EscribeElPlanCompleto()
        {
            (ServicioEnviosPerdidos servicio, IDatosEnviosPerdidos _, IEscrituraEnviosPerdidos escritura) = Servicio();
            PlanReponerPerdido plan = null;
            A.CallTo(() => escritura.RegistrarReponerAsync(A<PlanReponerPerdido>._))
                .Invokes((PlanReponerPerdido p) => plan = p)
                .Returns(Task.FromResult(new RegistroPerdidoHecho { Nota = 950001, Asiento = 44 }));

            ResultadoCircuito<EnvioPerdidoResultadoDTO> r = await servicio.RegistrarAsync(ENVIO,
                new EnvioPerdidoPeticionDTO { Solucion = SolucionesEnvioPerdido.REPONER, Ensayo = false, Motivo = "No aparece" }, "Aida");

            Assert.AreEqual(TipoResultadoCircuito.Correcto, r.Tipo, r.Mensaje);
            Assert.AreEqual(950001, r.Contenido.NotaReposicion);
            Assert.AreEqual(44, r.Contenido.AsientoCoste);
            Assert.IsFalse(r.Contenido.Mensaje.Contains("€"), r.Contenido.Mensaje);
            Assert.AreEqual("62400016", plan.CuentaGasto);
            Assert.AreEqual(EstadosEnvioPerdido.REGISTRADO, plan.Registro.Estado);
            Assert.AreEqual(new DateTime(2026, 12, 10), plan.Registro.FechaEnvio);
            Assert.AreEqual(2, plan.Lineas.Count);
            Assert.AreEqual("GLS", plan.NombreAgencia);
        }

        [TestMethod]
        public async Task Registrar_Abonar_409Pendiente_YSinScript503()
        {
            (ServicioEnviosPerdidos servicio, IDatosEnviosPerdidos datos, IEscrituraEnviosPerdidos _) = Servicio();

            ResultadoCircuito<EnvioPerdidoResultadoDTO> abonar = await servicio.RegistrarAsync(ENVIO, new EnvioPerdidoPeticionDTO { Solucion = "Abonar" }, "Aida");
            Assert.AreEqual(CodigosEnvioPerdido.ABONAR_PENDIENTE, abonar.Codigo);

            A.CallTo(() => datos.Perdidos.TablaDisponible()).Returns(false);
            ResultadoCircuito<EnvioPerdidoResultadoDTO> sinScript = await servicio.RegistrarAsync(ENVIO,
                new EnvioPerdidoPeticionDTO { Solucion = "Reponer", Ensayo = false }, "Aida");
            Assert.AreEqual(TipoResultadoCircuito.SinScript, sinScript.Tipo);
        }

        [TestMethod]
        public async Task Registrar_ConflictoDeLaEscritura_Sale409ConSuCodigo()
        {
            (ServicioEnviosPerdidos servicio, IDatosEnviosPerdidos _, IEscrituraEnviosPerdidos escritura) = Servicio();
            A.CallTo(() => escritura.RegistrarReponerAsync(A<PlanReponerPerdido>._))
                .ThrowsAsync(EscrituraEnviosPerdidosSql.Conflicto(CodigosEnvioPerdido.YA_REGISTRADO, "ya"));

            ResultadoCircuito<EnvioPerdidoResultadoDTO> r = await servicio.RegistrarAsync(ENVIO, new EnvioPerdidoPeticionDTO { Solucion = "Reponer", Ensayo = false }, "Aida");

            Assert.AreEqual(TipoResultadoCircuito.Conflicto, r.Tipo);
            Assert.AreEqual(CodigosEnvioPerdido.YA_REGISTRADO, r.Codigo);
        }

        [TestMethod]
        public async Task SinElDiarioDadoDeAlta_503SinScript_SinEscribir_YLaPreparacionLoDice()
        {
            (ServicioEnviosPerdidos servicio, IDatosEnviosPerdidos datos, IEscrituraEnviosPerdidos escritura) = Servicio();
            A.CallTo(() => datos.DiarioDisponibleAsync(A<string>._)).Returns(Task.FromResult(false));

            ResultadoCircuito<EnvioPerdidoResultadoDTO> r = await servicio.RegistrarAsync(ENVIO, new EnvioPerdidoPeticionDTO { Solucion = "Reponer", Ensayo = false }, "Aida");
            ResultadoCircuito<EnvioPerdidoPreparacionDTO> p = await servicio.PrepararAsync(ENVIO);

            Assert.AreEqual(TipoResultadoCircuito.SinScript, r.Tipo);
            StringAssert.Contains(r.Mensaje, "_PerdAgen");
            A.CallTo(() => escritura.RegistrarReponerAsync(A<PlanReponerPerdido>._)).MustNotHaveHappened();
            Assert.IsFalse(p.Contenido.PuedeRegistrar);
            Assert.AreEqual(CodigosEnvioPerdido.SIN_SCRIPT, p.Contenido.CodigoNoPuede);
        }

        [TestMethod]
        public async Task Preparar_YFila_AbonarBloqueadoYHaVueltoSegunElRegistro()
        {
            (ServicioEnviosPerdidos servicio, IDatosEnviosPerdidos _, IEscrituraEnviosPerdidos _) = Servicio();

            EnvioPerdidoPreparacionDTO p = (await servicio.PrepararAsync(ENVIO)).Contenido;

            Assert.IsFalse(p.PuedeAbonar);
            Assert.AreEqual(ServicioEnviosPerdidos.MENSAJE_ABONAR_PENDIENTE, p.MotivoNoPuedeAbonar);
            // Sin registro, «Ha vuelto» no tiene sentido
            Assert.IsFalse(p.PuedeHaVuelto);
            Assert.IsFalse(string.IsNullOrEmpty(p.MotivoNoPuedeHaVuelto));
            var fila = new EnvioPerdidoDTO();
            Assert.IsFalse(fila.PuedeAbonar);
            Assert.IsFalse(fila.PuedeHaVuelto);
            string json = Newtonsoft.Json.JsonConvert.SerializeObject(fila);
            StringAssert.Contains(json, "\"PuedeHaVuelto\":false");
            StringAssert.Contains(json, "\"Usuario\"");
        }

        [TestMethod]
        public async Task Lista_HaVuelto_SoloConElDiarioDeProductosYSinAparecer()
        {
            (ServicioEnviosPerdidos servicio, IDatosEnviosPerdidos datos, IEscrituraEnviosPerdidos _) = Servicio();
            EnvioPerdidoDTO vivo = Registro();
            EnvioPerdidoDTO yaAparecido = Registro();
            yaAparecido.Envio = ENVIO + 1;
            yaAparecido.Aparecido = AparicionesEnvioPerdido.ENTREGADO;
            A.CallTo(() => datos.Perdidos.ListarAsync(A<bool>._))
                .Returns(Task.FromResult(new List<EnvioPerdidoDTO> { vivo, yaAparecido }));

            A.CallTo(() => datos.DiarioProductosDisponibleAsync("1")).Returns(Task.FromResult(false));
            List<EnvioPerdidoDTO> sinScript = await servicio.ListarAsync(false);
            Assert.IsFalse(sinScript.Single(f => f.Envio == ENVIO).PuedeHaVuelto);
            Assert.AreEqual(ReglasEnvioPerdido.MENSAJE_HA_VUELTO_SIN_SCRIPT, sinScript.Single(f => f.Envio == ENVIO).MotivoNoPuedeHaVuelto);

            A.CallTo(() => datos.DiarioProductosDisponibleAsync("1")).Returns(Task.FromResult(true));
            List<EnvioPerdidoDTO> conScript = await servicio.ListarAsync(false);
            Assert.IsTrue(conScript.Single(f => f.Envio == ENVIO).PuedeHaVuelto);
            Assert.IsNull(conScript.Single(f => f.Envio == ENVIO).MotivoNoPuedeHaVuelto);
            Assert.IsFalse(conScript.Single(f => f.Envio == ENVIO + 1).PuedeHaVuelto);
        }

        [TestMethod]
        public void HaVuelto_SoloLaCajaEntera()
        {
            EnvioPerdidoDTO r = Registro();
            r.Lineas.Add(new LineaPerdida { NumeroOrden = 2, Producto = "P2", Cantidad = 1, CosteUnitario = 10m, Grupo = "COS" });

            Assert.IsNull(ReglasEnvioPerdido.ErrorLineasHaVuelto(r, null));
            Assert.IsNull(ReglasEnvioPerdido.ErrorLineasHaVuelto(r, new List<EnvioPerdidoLineaPeticionDTO>()));
            Assert.IsNull(ReglasEnvioPerdido.ErrorLineasHaVuelto(r, new List<EnvioPerdidoLineaPeticionDTO>
            {
                new EnvioPerdidoLineaPeticionDTO { NumeroOrden = 2, Cantidad = 1 },
                new EnvioPerdidoLineaPeticionDTO { NumeroOrden = 1, Cantidad = 2 }
            }));
            // A medias: una línea de menos o menos unidades
            Assert.IsNotNull(ReglasEnvioPerdido.ErrorLineasHaVuelto(r, new List<EnvioPerdidoLineaPeticionDTO> { new EnvioPerdidoLineaPeticionDTO { NumeroOrden = 1, Cantidad = 2 } }));
            Assert.IsNotNull(ReglasEnvioPerdido.ErrorLineasHaVuelto(r, new List<EnvioPerdidoLineaPeticionDTO>
            {
                new EnvioPerdidoLineaPeticionDTO { NumeroOrden = 1, Cantidad = 1 },
                new EnvioPerdidoLineaPeticionDTO { NumeroOrden = 2, Cantidad = 1 }
            }));
            StringAssert.Contains(ReglasEnvioPerdido.TextoEntradaHaVuelto(252192, "GLS"), "252192");
            Assert.IsTrue(ReglasEnvioPerdido.TextoEntradaHaVuelto(252192, new string('X', 80)).Length <= 50);
        }

        [TestMethod]
        public async Task Preparar_RepartoPropio_NoPuede()
        {
            (ServicioEnviosPerdidos servicio, IDatosEnviosPerdidos datos, IEscrituraEnviosPerdidos _) = Servicio();
            A.CallTo(() => datos.LeerEnvioAsync(ENVIO)).Returns(Task.FromResult(Envio(Constantes.Agencias.AGENCIA_REPARTO_PROPIO)));

            ResultadoCircuito<EnvioPerdidoPreparacionDTO> r = await servicio.PrepararAsync(ENVIO);

            Assert.IsFalse(r.Contenido.PuedeRegistrar);
            Assert.AreEqual(CodigosEnvioPerdido.REPARTO_PROPIO, r.Contenido.CodigoNoPuede);
        }

        [TestMethod]
        public async Task Aparecido_HaVuelto_Ensayo_NoEscribe_YDiceQueEntraYQueSeDeshaceElCoste()
        {
            (ServicioEnviosPerdidos servicio, IDatosEnviosPerdidos datos, IEscrituraEnviosPerdidos escritura) = Servicio();
            A.CallTo(() => datos.Perdidos.LeerAsync(ENVIO)).Returns(Task.FromResult(Registro()));

            ResultadoCircuito<EnvioPerdidoResultadoDTO> r = await servicio.AparecidoAsync(ENVIO,
                new EnvioPerdidoAparecidoDTO { Que = AparicionesEnvioPerdido.HA_VUELTO }, "Andre");

            Assert.AreEqual(TipoResultadoCircuito.Correcto, r.Tipo, r.Mensaje);
            StringAssert.Contains(r.Contenido.Mensaje, "2 unidades");
            StringAssert.Contains(r.Contenido.Mensaje, "ALG");
            StringAssert.Contains(r.Contenido.Mensaje, "asiento 12");
            Assert.IsFalse(r.Contenido.Mensaje.Contains("€"), r.Contenido.Mensaje);
            A.CallTo(() => escritura.HaVueltoAsync(A<EnvioPerdidoDTO>._, A<string>._, A<List<LineaAReponer>>._, A<string>._,
                A<IReadOnlyDictionary<string, string>>._, A<string>._, A<string>._, A<DateTime>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task Aparecido_HaVuelto_DeVerdad_MeteLasLineasDelRegistroConSuAlmacenYDeshaceElCoste()
        {
            (ServicioEnviosPerdidos servicio, IDatosEnviosPerdidos datos, IEscrituraEnviosPerdidos escritura) = Servicio();
            A.CallTo(() => datos.Perdidos.LeerAsync(ENVIO)).Returns(Task.FromResult(Registro()));
            List<LineaAReponer> lineas = null;
            string cuenta = null;
            A.CallTo(() => escritura.HaVueltoAsync(A<EnvioPerdidoDTO>._, "GLS", A<List<LineaAReponer>>._, A<string>._,
                    A<IReadOnlyDictionary<string, string>>._, "Andre", "En el muelle", HOY))
                .Invokes((EnvioPerdidoDTO _, string __, List<LineaAReponer> l, string c, IReadOnlyDictionary<string, string> ___, string ____, string _____, DateTime ______) =>
                {
                    lineas = l;
                    cuenta = c;
                })
                .Returns(Task.FromResult(new HaVueltoPerdidoHecho { Traspaso = 81234, Contraasiento = 13, PendientesDeUbicar = 2 }));

            ResultadoCircuito<EnvioPerdidoResultadoDTO> r = await servicio.AparecidoAsync(ENVIO,
                new EnvioPerdidoAparecidoDTO { Que = "havuelto", Ensayo = false, Motivo = "En el muelle" }, "Andre");

            Assert.AreEqual(TipoResultadoCircuito.Correcto, r.Tipo, r.Mensaje);
            Assert.AreEqual(1, lineas.Count);
            Assert.AreEqual("P1", lineas[0].Linea.Producto);
            Assert.AreEqual("ALG", lineas[0].Linea.Almacen);
            Assert.AreEqual(2, lineas[0].Cantidad);
            Assert.AreEqual(10m, lineas[0].Linea.Coste);
            Assert.AreEqual("62400016", cuenta);
            StringAssert.Contains(r.Contenido.Mensaje, "traspaso 81234");
            StringAssert.Contains(r.Contenido.Mensaje, "pendientes de ubicar");
            StringAssert.Contains(r.Contenido.Mensaje, "asiento 13");
            StringAssert.Contains(r.Contenido.Mensaje, "nota 950001");
        }

        [TestMethod]
        public async Task Aparecido_HaVuelto_AMedias_400_YSinElDiarioDeProductos_503AunEnEnsayo()
        {
            (ServicioEnviosPerdidos servicio, IDatosEnviosPerdidos datos, IEscrituraEnviosPerdidos escritura) = Servicio();
            A.CallTo(() => datos.Perdidos.LeerAsync(ENVIO)).Returns(Task.FromResult(Registro()));

            ResultadoCircuito<EnvioPerdidoResultadoDTO> aMedias = await servicio.AparecidoAsync(ENVIO, new EnvioPerdidoAparecidoDTO
            {
                Que = AparicionesEnvioPerdido.HA_VUELTO,
                Ensayo = false,
                Lineas = new List<EnvioPerdidoLineaPeticionDTO> { new EnvioPerdidoLineaPeticionDTO { NumeroOrden = 1, Cantidad = 1 } }
            }, "Andre");
            Assert.AreEqual(TipoResultadoCircuito.Invalido, aMedias.Tipo);
            Assert.AreEqual(CodigosEnvioPerdido.LINEAS_INVALIDAS, aMedias.Codigo);

            A.CallTo(() => datos.DiarioProductosDisponibleAsync(A<string>._)).Returns(Task.FromResult(false));
            ResultadoCircuito<EnvioPerdidoResultadoDTO> sinScript = await servicio.AparecidoAsync(ENVIO,
                new EnvioPerdidoAparecidoDTO { Que = AparicionesEnvioPerdido.HA_VUELTO }, "Andre");
            Assert.AreEqual(TipoResultadoCircuito.SinScript, sinScript.Tipo);
            Assert.AreEqual(CodigosEnvioPerdido.SIN_SCRIPT, sinScript.Codigo);
            A.CallTo(() => escritura.HaVueltoAsync(A<EnvioPerdidoDTO>._, A<string>._, A<List<LineaAReponer>>._, A<string>._,
                A<IReadOnlyDictionary<string, string>>._, A<string>._, A<string>._, A<DateTime>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task Aparecido_HaVuelto_ConflictoDeLaEscritura_409ConSuCodigo()
        {
            (ServicioEnviosPerdidos servicio, IDatosEnviosPerdidos datos, IEscrituraEnviosPerdidos escritura) = Servicio();
            A.CallTo(() => datos.Perdidos.LeerAsync(ENVIO)).Returns(Task.FromResult(Registro()));
            A.CallTo(() => escritura.HaVueltoAsync(A<EnvioPerdidoDTO>._, A<string>._, A<List<LineaAReponer>>._, A<string>._,
                    A<IReadOnlyDictionary<string, string>>._, A<string>._, A<string>._, A<DateTime>._))
                .ThrowsAsync(EscrituraEnviosPerdidosSql.Conflicto(CodigosEnvioPerdido.PASO_NO_PERMITIDO, "ya"));

            ResultadoCircuito<EnvioPerdidoResultadoDTO> r = await servicio.AparecidoAsync(ENVIO,
                new EnvioPerdidoAparecidoDTO { Que = AparicionesEnvioPerdido.HA_VUELTO, Ensayo = false }, "Andre");

            Assert.AreEqual(TipoResultadoCircuito.Conflicto, r.Tipo);
            Assert.AreEqual(CodigosEnvioPerdido.PASO_NO_PERMITIDO, r.Codigo);
        }

        [TestMethod]
        public async Task Aparecido_AntesDeReponerConLaNotaEnMarcha_409()
        {
            (ServicioEnviosPerdidos servicio, IDatosEnviosPerdidos datos, IEscrituraEnviosPerdidos escritura) = Servicio();
            A.CallTo(() => datos.Perdidos.LeerAsync(ENVIO)).Returns(Task.FromResult(Registro()));
            A.CallTo(() => datos.NotasAsync(A<IEnumerable<int>>._)).Returns(Task.FromResult(new Dictionary<int, SituacionNotaReposicion>
            {
                [950001] = new SituacionNotaReposicion { Existe = true, EnMarcha = true }
            }));

            ResultadoCircuito<EnvioPerdidoResultadoDTO> r = await servicio.AparecidoAsync(ENVIO,
                new EnvioPerdidoAparecidoDTO { Que = AparicionesEnvioPerdido.ANTES_DE_REPONER, Ensayo = false }, "Andre");

            Assert.AreEqual(CodigosEnvioPerdido.NOTA_EN_MARCHA, r.Codigo);
            A.CallTo(() => escritura.AnularAntesDeReponerAsync(A<EnvioPerdidoDTO>._, A<string>._, A<List<LineaAReponer>>._, A<string>._,
                A<IReadOnlyDictionary<string, string>>._, A<string>._, A<string>._, A<DateTime>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public async Task Listar_SoloAbiertos_SinLasReposicionesEntregadas()
        {
            (ServicioEnviosPerdidos servicio, IDatosEnviosPerdidos datos, IEscrituraEnviosPerdidos _) = Servicio();
            EnvioPerdidoDTO entregada = Registro();
            EnvioPerdidoDTO pendiente = Registro();
            pendiente.Envio = ENVIO + 1;
            pendiente.NotaReposicion = 950002;
            A.CallTo(() => datos.Perdidos.ListarAsync(true)).Returns(Task.FromResult(new List<EnvioPerdidoDTO> { entregada, pendiente }));
            A.CallTo(() => datos.NotasAsync(A<IEnumerable<int>>._)).Returns(Task.FromResult(new Dictionary<int, SituacionNotaReposicion>
            {
                [950001] = new SituacionNotaReposicion { Existe = true, EnMarcha = true, Envio = 260000, EstadoEnvio = Constantes.Agencias.ESTADO_ENTREGADO },
                [950002] = new SituacionNotaReposicion { Existe = true }
            }));

            List<EnvioPerdidoDTO> lista = await servicio.ListarAsync(true);

            CollectionAssert.AreEqual(new[] { ENVIO + 1 }, lista.Select(f => f.Envio).ToList());
        }

        [TestMethod]
        public async Task Job_SinTabla_NoHaceNada_YConTablaDevuelveLosRecibos()
        {
            (ServicioEnviosPerdidos servicio, IDatosEnviosPerdidos datos, IEscrituraEnviosPerdidos escritura) = Servicio();
            EnvioPerdidoDTO r = Registro();
            r.EfectosRetenidos.Add(new EfectoRetenidoPerdido { Id = 1, Empresa = "1" });
            A.CallTo(() => datos.Perdidos.ConEfectosRetenidosAsync()).Returns(Task.FromResult(new List<EnvioPerdidoDTO> { r }));
            A.CallTo(() => datos.NotasAsync(A<IEnumerable<int>>._)).Returns(Task.FromResult(new Dictionary<int, SituacionNotaReposicion>
            {
                [950001] = new SituacionNotaReposicion { Existe = true, EstadoEnvio = Constantes.Agencias.ESTADO_ENTREGADO }
            }));
            var job = new EnviosPerdidosJobsService(servicio, datos.Perdidos);

            ResultadoJobEnviosPerdidos hecho = await job.EjecutarAsync();
            Assert.AreEqual(1, hecho.RecibosLiberados);
            A.CallTo(() => escritura.LiberarEfectosAsync(r, A<string>._, A<string>._)).MustHaveHappenedOnceExactly();

            A.CallTo(() => datos.Perdidos.TablaDisponible()).Returns(false);
            Assert.AreEqual(0, (await job.EjecutarAsync()).RecibosLiberados);
        }

        // ===== Controlador =====

        [TestMethod]
        public async Task Controlador_Registrar_SinPermiso403_YClienteTienda403()
        {
            (ServicioEnviosPerdidos servicio, IDatosEnviosPerdidos _, IEscrituraEnviosPerdidos escritura) = Servicio();
            var vendedor = new EnviosAgenciasController(A.Fake<NVEntities>()) { ServicioPerdidos = servicio, User = Usuario("jesus", null) };

            IHttpActionResult r = await vendedor.PostEnvioPerdido(ENVIO, new EnvioPerdidoPeticionDTO { Solucion = "Reponer", Ensayo = false });

            Assert.AreEqual(HttpStatusCode.Forbidden, AbonosEnvioTests.Estado(r));
            A.CallTo(() => escritura.RegistrarReponerAsync(A<PlanReponerPerdido>._)).MustNotHaveHappened();

            var tienda = new EnviosAgenciasController(A.Fake<NVEntities>())
            {
                ServicioPerdidos = servicio,
                User = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim(ClaimTypes.Name, "cliente"), new Claim("cliente", "12345") }, "Bearer"))
            };
            Assert.AreEqual(HttpStatusCode.Forbidden, AbonosEnvioTests.Estado(await tienda.GetEnviosPerdidos()));
        }

        [TestMethod]
        public async Task Controlador_Preparar_AlmacenNoVeElCoste_ComprasSi()
        {
            (ServicioEnviosPerdidos servicio, IDatosEnviosPerdidos _, IEscrituraEnviosPerdidos _) = Servicio();
            var almacen = new EnviosAgenciasController(A.Fake<NVEntities>())
            {
                ServicioPerdidos = servicio,
                User = Usuario("Andre", Constantes.GruposSeguridad.ALMACEN)
            };
            var compras = new EnviosAgenciasController(A.Fake<NVEntities>())
            {
                ServicioPerdidos = servicio,
                User = Usuario("Compras", Constantes.GruposSeguridad.COMPRAS)
            };

            EnvioPerdidoPreparacionDTO sinCoste = ((OkNegotiatedContentResult<EnvioPerdidoPreparacionDTO>)await almacen.GetEnvioPerdido(ENVIO)).Content;
            EnvioPerdidoPreparacionDTO conCoste = ((OkNegotiatedContentResult<EnvioPerdidoPreparacionDTO>)await compras.GetEnvioPerdido(ENVIO)).Content;

            Assert.IsTrue(sinCoste.PuedeGestionar);
            Assert.IsFalse(sinCoste.VeCoste);
            Assert.IsNull(sinCoste.Coste);
            Assert.IsTrue(sinCoste.Lineas.All(l => l.Coste == null));
            Assert.IsTrue(conCoste.VeCoste);
            Assert.AreEqual(30m, conCoste.Coste);
            Assert.AreEqual(10m, conCoste.Lineas.First().Coste, "Coste unitario");
        }

        [TestMethod]
        public async Task Controlador_FiltrarPerdidos_FueraOMarcados()
        {
            var repo = A.Fake<IRepositorioEnviosPerdidos>();
            A.CallTo(() => repo.PerdidosDeAsync(A<IEnumerable<int>>._)).Returns(Task.FromResult(new HashSet<int> { 2 }));
            var controller = new EnviosAgenciasController(A.Fake<NVEntities>()) { RepositorioPerdidos = repo };
            var lista = new List<EnvioRetrasadoDTO> { new EnvioRetrasadoDTO { Numero = 1 }, new EnvioRetrasadoDTO { Numero = 2 } };

            List<EnvioRetrasadoDTO> fuera = await controller.FiltrarPerdidos(lista, e => e.Numero, e => e.Perdido = true, false);
            CollectionAssert.AreEqual(new[] { 1 }, fuera.Select(e => e.Numero).ToList());

            List<EnvioRetrasadoDTO> marcados = await controller.FiltrarPerdidos(lista, e => e.Numero, e => e.Perdido = true, true);
            Assert.AreEqual(2, marcados.Count);
            Assert.IsTrue(marcados.Single(e => e.Numero == 2).Perdido);
            A.CallTo(() => repo.PerdidosDeAsync(A<IEnumerable<int>>._)).MustHaveHappenedTwiceExactly();
        }

        // ===== Ayudas =====

        private static (ServicioEnviosPerdidos, IDatosEnviosPerdidos, IEscrituraEnviosPerdidos) Servicio()
        {
            var datos = A.Fake<IDatosEnviosPerdidos>();
            var perdidos = A.Fake<IRepositorioEnviosPerdidos>();
            A.CallTo(() => datos.Perdidos).Returns(perdidos);
            A.CallTo(() => perdidos.TablaDisponible()).Returns(true);
            A.CallTo(() => datos.DiarioDisponibleAsync(A<string>._)).Returns(Task.FromResult(true));
            A.CallTo(() => datos.DiarioProductosDisponibleAsync(A<string>._)).Returns(Task.FromResult(true));
            A.CallTo(() => perdidos.LeerAsync(A<int>._)).Returns(Task.FromResult<EnvioPerdidoDTO>(null));
            A.CallTo(() => datos.LeerEnvioAsync(ENVIO)).Returns(Task.FromResult(Envio(1)));
            A.CallTo(() => datos.NombreAgenciaAsync(A<int>._)).Returns(Task.FromResult("GLS"));
            A.CallTo(() => datos.PickingsAsync(ENVIO)).Returns(Task.FromResult(new List<int> { 700 }));
            A.CallTo(() => datos.LineasDelPedidoAsync(A<IEnumerable<string>>._, PEDIDO)).Returns(Task.FromResult(new List<LineaPedidoEnvio>
            {
                new LineaPedidoEnvio { Empresa = "1", Pedido = PEDIDO, NumeroOrden = 1, Estado = 4, Picking = 700, Factura = "NV26/1" },
                new LineaPedidoEnvio { Empresa = "1", Pedido = PEDIDO, NumeroOrden = 2, Estado = 4, Picking = 700, Factura = "NV26/1" }
            }));
            A.CallTo(() => datos.DetalleLineasAsync("1", PEDIDO, A<IEnumerable<int>>._)).Returns(Task.FromResult(new List<LineaEnvioPerdidoLeida>
            {
                Linea(1, "P1", 2, 10m, "COS"),
                Linea(2, "P2", 1, 10m, "COS")
            }));
            A.CallTo(() => datos.CuentasVariacionAsync(A<string>._, A<IEnumerable<string>>._))
                .Returns(Task.FromResult(new Dictionary<string, string> { ["COS"] = "61000001" }));
            A.CallTo(() => datos.LeerParametro(A<string>._)).Returns(null);
            var escritura = A.Fake<IEscrituraEnviosPerdidos>();
            var servicio = new ServicioEnviosPerdidos(datos, escritura, A.Fake<IAvisosEnviosPerdidos>(), () => HOY);
            return (servicio, datos, escritura);
        }

        private static EnviosAgencia Envio(int agencia) => new EnviosAgencia
        {
            Numero = ENVIO,
            Empresa = "1",
            Agencia = agencia,
            Pedido = PEDIDO,
            Estado = Constantes.Agencias.ESTADO_INCIDENTADO,
            Fecha = new DateTime(2026, 12, 10),
            Cliente = "1000",
            Contacto = "0",
            Nombre = "Cliente de prueba"
        };

        private static SituacionEnvioPerdido Situacion(short estado) => new SituacionEnvioPerdido
        {
            Envio = ENVIO,
            Pedido = PEDIDO,
            Agencia = 1,
            Estado = estado
        };

        private static LineaEnvioPerdidoLeida Linea(int orden, string producto, int cantidad, decimal coste, string grupo = "COS") => new LineaEnvioPerdidoLeida
        {
            Empresa = "1",
            Pedido = PEDIDO,
            NumeroOrden = orden,
            TipoLinea = 1,
            Producto = producto,
            Cantidad = cantidad,
            Coste = coste,
            Grupo = grupo,
            CentroCoste = "CA",
            Departamento = "ADM",
            Delegacion = "ALG",
            Almacen = "ALG"
        };

        private static EfectoEnvioPerdidoLeido Efecto(int id, decimal pendiente, int? remesa, string estado) => new EfectoEnvioPerdidoLeido
        {
            Id = id,
            Empresa = "1",
            TipoApunte = Constantes.TiposExtractoCliente.CARTERA,
            Documento = "NV26/1",
            Efecto = id.ToString(),
            Importe = 50m,
            ImportePdte = pendiente,
            Remesa = remesa,
            Estado = estado
        };

        private static ReglasEnvioPerdido.CabeceraAsiento Cabecera() => new ReglasEnvioPerdido.CabeceraAsiento
        {
            Empresa = "1",
            Envio = ENVIO,
            Pedido = PEDIDO,
            NombreAgencia = "GLS",
            Usuario = "Aida",
            Hoy = HOY
        };

        private static EnvioPerdidoDTO Registro() => new EnvioPerdidoDTO
        {
            Envio = ENVIO,
            Empresa = "1",
            Pedido = PEDIDO,
            Agencia = 1,
            Solucion = SolucionesEnvioPerdido.REPONER,
            Estado = EstadosEnvioPerdido.REGISTRADO,
            Coste = 20m,
            NotaReposicion = 950001,
            AsientoCoste = 12,
            Lineas = new List<LineaPerdida> { new LineaPerdida { NumeroOrden = 1, Producto = "P1", Cantidad = 2, CosteUnitario = 10m, Grupo = "COS" } }
        };

        private static ClaimsPrincipal Usuario(string nombre, string grupo) => AbonosEnvioTests.Usuario(nombre, grupo);
    }
}
