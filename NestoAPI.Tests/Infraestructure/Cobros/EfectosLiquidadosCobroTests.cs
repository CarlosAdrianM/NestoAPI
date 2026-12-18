using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Infraestructure.Agencias.RepartoPropio;
using NestoAPI.Infraestructure.Cobros.EfectosLiquidados;
using NestoAPI.Infraestructure.Exceptions;
using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Security.Principal;
using System.Threading.Tasks;

namespace NestoAPI.Tests.Infraestructure.Cobros
{
    internal partial class RepositorioEfectosLiquidadosEnMemoria
    {
        public List<CobroReservadoDTO> Reservas { get; } = new List<CobroReservadoDTO>();
        public List<List<PreContabilidad>> Contabilizados { get; } = new List<List<PreContabilidad>>();
        /// <summary>Simula que otra petición con la misma clave grabó entre la lectura y el registro.</summary>
        public CobroReservadoDTO GrabadaAntesPorOtra { get; set; }
        public bool OtraReservaVivaAlGrabar { get; set; }

        public Task<EfectoLiquidadoLeido> LeerEfecto(string empresa, int numOrden)
            => Task.FromResult(Efectos.FirstOrDefault(e => e.Empresa == empresa && e.Id == numOrden));

        public Task<CobroReservadoDTO> LeerPorClave(Guid clave) => Task.FromResult(Reservas.FirstOrDefault(r => r.Clave == clave));

        public Task<List<CobroReservadoDTO>> LeerRecientes(string cliente, DateTime desde)
            => Task.FromResult(Reservas.Where(r => r.Cliente == cliente && r.Fecha >= desde).ToList());

        public Task<List<CobroReservadoDTO>> LeerDelEfecto(string empresa, int numOrdenEfecto)
            => Task.FromResult(Reservas.Where(r => r.Empresa == empresa && r.NumOrdenEfecto == numOrdenEfecto).ToList());

        public Task<RegistroCobroReservado> Registrar(List<PreContabilidad> lineas, CobroReservadoDTO reserva, string usuario)
        {
            if (GrabadaAntesPorOtra != null)
            {
                Reservas.Add(GrabadaAntesPorOtra);
                GrabadaAntesPorOtra = null;
                throw new ClaveIdempotenciaRepetidaException(null);
            }
            if (OtraReservaVivaAlGrabar)
            {
                throw new ReservaYaVivaException();
            }
            Contabilizados.Add(lineas);
            reserva.Id = Reservas.Count + 1;
            reserva.Asiento = 7000 + reserva.Id;
            reserva.NumOrdenCobro = 90000 + reserva.Id;
            reserva.Usuario = usuario;
            reserva.Fecha = EfectosLiquidadosTests.HOY;
            Reservas.Add(reserva);
            return Task.FromResult(new RegistroCobroReservado { Asiento = reserva.Asiento, NumOrdenCobro = reserva.NumOrdenCobro, ReservaId = reserva.Id });
        }
    }

    public partial class EfectosLiquidadosTests
    {
        private static readonly IPrincipal TIENDA = new GenericPrincipal(new GenericIdentity("NUEVAVISION\\Reina", "Bearer"), new[] { "Tiendas" });
        private static readonly IPrincipal ADMINISTRACION = new GenericPrincipal(new GenericIdentity("NUEVAVISION\\Alfredo", "Bearer"),
            new[] { Constantes.GruposSeguridad.ADMINISTRACION });

        private static Func<string, string, string, string> Parametros => (empresa, usuario, clave) =>
        {
            switch (clave)
            {
                case "CajaDefecto": return "57000010";
                case "CuentaBancoTarjeta": return "57200020";
                case "DiarioCaja": return "_CajaReina";
                case "DelegaciónDefecto": return "REI";
                case "FormaVentaDefecto": return "TIE";
                default: return null;
            }
        };

        private sealed class Montaje
        {
            public RepositorioEfectosLiquidadosEnMemoria Repo { get; } = new RepositorioEfectosLiquidadosEnMemoria();
            public List<Exception> Elmah { get; } = new List<Exception>();
            public ServicioCobroEfectoLiquidado Servicio { get; }

            public Montaje(params EfectoLiquidadoLeido[] efectos)
            {
                Repo.Efectos.AddRange(efectos);
                Servicio = new ServicioCobroEfectoLiquidado(Repo, Estrategias(), () => HOY) { Registrador = Elmah.Add, ParametroUsuario = Parametros };
            }
        }

        private static CobroEfectoLiquidadoDTO Peticion(decimal importe = 124.00M, int efecto = 100, bool ensayo = false, string forma = "EFC", Guid? clave = null)
            => new CobroEfectoLiquidadoDTO
            {
                Cliente = "39346",
                NumOrdenEfecto = efecto,
                Importe = importe,
                FormaPago = forma,
                Clave = clave ?? Guid.NewGuid(),
                Ensayo = ensayo
            };

        private static async Task<NestoBusinessException> Falla(Func<Task> accion, string codigo, bool puedeConfirmar)
        {
            NestoBusinessException ex = await Assert.ThrowsExceptionAsync<NestoBusinessException>(accion);
            Assert.AreEqual(codigo, ex.GetErrorCode());
            Assert.AreEqual(HttpStatusCode.Conflict, ex.StatusCode);
            Assert.AreEqual(puedeConfirmar, ex.Context.AdditionalData["puedeConfirmar"]);
            return ex;
        }

        // ---------- A2: apuntes ----------

        [TestMethod]
        public void Apuntes_Cuadran_ClienteAlHaberSinLiquidarYCajaAlDebe_ConceptosDe50()
        {
            EfectoLiquidadoLeido efecto = Recibo(importe: 121.00M);
            PlanCobroEfectoLiquidado plan = Estrategias().First().Planear(efecto, 124.00M);
            var caja = new NestoAPI.Infraestructure.Eventos.CajaCobroSenal { Cuenta = "57000010", Diario = "_CajaReina", Delegacion = "REI", FormaVenta = "TIE", AQuien = "Reina" };

            List<PreContabilidad> lineas = ConstructorApuntesEfectoLiquidado.Construir(efecto, plan, 124.00M, HOY, caja, "EFC",
                "una nota adicional muy larga para que no quepa", "NUEVAVISION\\Reina", HOY);

            Assert.AreEqual(2, lineas.Count);
            Assert.AreEqual(lineas.Sum(l => l.Debe), lineas.Sum(l => l.Haber));
            PreContabilidad cliente = lineas[0];
            Assert.AreEqual("3", cliente.TipoApunte);
            Assert.AreEqual(Constantes.Contabilidad.TiposCuenta.CLIENTE, cliente.TipoCuenta);
            Assert.AreEqual(124.00M, cliente.Haber);
            Assert.AreEqual("NV2619417", cliente.Nº_Documento);
            Assert.AreEqual("1", cliente.Efecto);
            Assert.IsNull(cliente.Liquidado);
            Assert.AreEqual("1", cliente.Empresa);
            Assert.AreEqual("_CajaReina", cliente.Diario);
            Assert.AreEqual("57000010", lineas[1].Nº_Cuenta);
            Assert.AreEqual(124.00M, lineas[1].Debe);
            Assert.IsTrue(lineas.All(l => l.Concepto.Length <= 50), string.Join(" | ", lineas.Select(l => l.Concepto)));
            Assert.IsTrue(cliente.Concepto.StartsWith("Pago recibo NV2619417/1 pdte devol."), cliente.Concepto);
            Assert.IsTrue(cliente.Concepto.EndsWith(" a Reina"), cliente.Concepto);
        }

        [TestMethod]
        public void Conceptos_DeCadaEstrategia()
        {
            Assert.AreEqual("Pago recibo NV2619417/1 pdte devol.", Estrategias().First().Planear(Recibo(importe: 121M), 121M).Concepto);
            Assert.AreEqual("Pago NV2619500/1 ya liquidado", new EstrategiaDefectoEfectoLiquidado().Planear(Pagado(), 121M).Concepto);
        }

        // ---------- A2: el servicio ----------

        [TestMethod]
        public async Task Cobrar_Ensayo_NoGrabaNadaYDiceLasLineas()
        {
            var m = new Montaje(Recibo());
            ResultadoCobroEfectoLiquidadoDTO r = await m.Servicio.Cobrar(Peticion(ensayo: true), TIENDA);
            Assert.IsTrue(r.Ensayo);
            Assert.AreEqual(0, m.Repo.Reservas.Count);
            Assert.AreEqual(0, m.Repo.Contabilizados.Count);
            Assert.AreEqual("ReciboGirado", r.Estrategia);
            Assert.AreEqual(3.00M, r.ImporteGastos);
            Assert.AreEqual(2, r.Lineas.Count);
            Assert.AreEqual("_CajaReina", r.Lineas[0].Diario);
            Assert.IsNull(r.Asiento);
        }

        [TestMethod]
        public void Peticion_EnsayoPorDefecto()
        {
            Assert.IsTrue(new CobroEfectoLiquidadoDTO().Ensayo);
        }

        [TestMethod]
        public async Task Cobrar_DeVerdad_GrabaLaReservaConSuFechaLimite()
        {
            var m = new Montaje(Recibo());
            ResultadoCobroEfectoLiquidadoDTO r = await m.Servicio.Cobrar(Peticion(), TIENDA);
            Assert.IsFalse(r.Ensayo);
            Assert.AreEqual(1, m.Repo.Reservas.Count);
            CobroReservadoDTO reserva = m.Repo.Reservas[0];
            Assert.AreEqual("Reservado", reserva.Estado);
            Assert.AreEqual(124.00M, reserva.ImporteCobro);
            Assert.AreEqual(121.00M, reserva.ImporteEfecto);
            Assert.AreEqual(3.00M, reserva.ImporteGastos);
            Assert.AreEqual(100, reserva.NumOrdenEfecto);
            Assert.AreEqual(new DateTime(2026, 12, 16), reserva.FechaLimiteAviso);
            Assert.AreEqual(r.ReservaId, reserva.Id);
            Assert.AreEqual(reserva.NumOrdenCobro, r.NumOrdenCobro);
            Assert.AreEqual(0, m.Elmah.Count, "El recibo girado no va a ELMAH");
        }

        [TestMethod]
        public async Task Cobrar_Tarjeta_ContrapartidaAlBancoDeTarjetas_Administracion_CajaGeneral()
        {
            var m = new Montaje(Recibo());
            ResultadoCobroEfectoLiquidadoDTO r = await m.Servicio.Cobrar(Peticion(forma: "TAR", ensayo: true), ADMINISTRACION);
            Assert.AreEqual("57200020", r.Lineas[1].Cuenta);
            Assert.AreEqual("_Caja", r.Lineas[0].Diario);
            Assert.AreEqual("TAR", r.Lineas[0].FormaPago);
            Assert.IsFalse(r.Lineas[0].Concepto.Contains(" a Alfredo"));
        }

        [TestMethod]
        public async Task Cobrar_CuentaQueNoEsDeTesoreria_400()
        {
            var m = new Montaje(Recibo());
            CobroEfectoLiquidadoDTO p = Peticion(ensayo: true);
            p.CuentaCobro = "43000000";
            NestoBusinessException ex = await Assert.ThrowsExceptionAsync<NestoBusinessException>(() => m.Servicio.Cobrar(p, TIENDA));
            Assert.AreEqual(HttpStatusCode.BadRequest, ex.StatusCode);
            StringAssert.Contains(ex.Message, "no es de tesorería");
        }

        [TestMethod]
        public async Task Cobrar_MismaClave_DevuelveLoDeAntesSinContabilizarOtraVez()
        {
            var m = new Montaje(Recibo());
            Guid clave = Guid.NewGuid();
            ResultadoCobroEfectoLiquidadoDTO primero = await m.Servicio.Cobrar(Peticion(clave: clave), TIENDA);
            ResultadoCobroEfectoLiquidadoDTO segundo = await m.Servicio.Cobrar(Peticion(clave: clave), TIENDA);
            Assert.IsTrue(segundo.YaEstaba);
            Assert.AreEqual(primero.Asiento, segundo.Asiento);
            Assert.AreEqual(1, m.Repo.Contabilizados.Count);
        }

        [TestMethod]
        public async Task Cobrar_LaMismaClaveGrabadaALaVez_DevuelveLaOtra()
        {
            var m = new Montaje(Recibo());
            Guid clave = Guid.NewGuid();
            m.Repo.GrabadaAntesPorOtra = new CobroReservadoDTO { Id = 9, Clave = clave, Asiento = 1234, Cliente = "39346", Estrategia = "ReciboGirado" };
            ResultadoCobroEfectoLiquidadoDTO r = await m.Servicio.Cobrar(Peticion(clave: clave), TIENDA);
            Assert.IsTrue(r.YaEstaba);
            Assert.AreEqual(1234, r.Asiento);
        }

        [TestMethod]
        public async Task Cobrar_EfectoPendiente_409EfectoNoLiquidado()
        {
            EfectoLiquidadoLeido e = Recibo();
            e.ImportePdte = 121M;
            await Falla(() => new Montaje(e).Servicio.Cobrar(Peticion(), TIENDA), "EFECTO_NO_LIQUIDADO", false);
        }

        [TestMethod]
        public async Task CobrarConCaja_AdmitiendoYaDevuelto_ElEnlace_SeReservaIgualYLoDice()
        {
            var m = new Montaje(Recibo(devuelto: true));
            CobroEfectoLiquidadoDTO p = Peticion();
            p.Confirmar = true;
            var caja = new NestoAPI.Infraestructure.Eventos.CajaCobroSenal { Cuenta = "57200013", Diario = "_CobrosTPV", Delegacion = "ALG", FormaVenta = "WEB", AQuien = "" };
            ResultadoCobroEfectoLiquidadoDTO r = await m.Servicio.CobrarConCaja(p, () => caja, "TAR", "Vendedora", admitirYaDevuelto: true);
            Assert.IsTrue(r.YaDevuelto);
            Assert.IsNotNull(r.ReservaId);
            Assert.AreEqual(1, m.Repo.Contabilizados.Count);
            // NestoAPI#937: sigue siendo un recibo girado (A3 solo liquida esas): antes caía en la de por defecto y no se liquidaba nunca
            Assert.AreEqual("ReciboGirado", r.Estrategia);
            Assert.IsTrue(r.Reservado);
            Assert.AreEqual("Reservado", m.Repo.Reservas[0].Estado);
            StringAssert.Contains(r.Concepto, "devuelto");
            StringAssert.Contains(r.Mensaje, "se liquida enseguida con el impagado");
        }

        [TestMethod]
        public async Task Cobrar_YaDevuelto_409NoConfirmable()
        {
            var m = new Montaje(Recibo(devuelto: true));
            CobroEfectoLiquidadoDTO p = Peticion();
            p.Confirmar = true;
            await Falla(() => m.Servicio.Cobrar(p, TIENDA), "EFECTO_YA_DEVUELTO", false);
            Assert.AreEqual(0, m.Repo.Contabilizados.Count);
        }

        [TestMethod]
        public async Task Cobrar_YaReservado_409()
        {
            await Falla(() => new Montaje(Recibo(reserva: true)).Servicio.Cobrar(Peticion(), TIENDA), "COBRO_YA_RESERVADO", false);
        }

        [TestMethod]
        public async Task Cobrar_OtraReservaALaVez_409YaReservado()
        {
            var m = new Montaje(Recibo());
            m.Repo.OtraReservaVivaAlGrabar = true;
            await Falla(() => m.Servicio.Cobrar(Peticion(), TIENDA), "COBRO_YA_RESERVADO", false);
        }

        [TestMethod]
        public async Task Cobrar_MenosQueElEfecto_409NoConfirmable()
        {
            CobroEfectoLiquidadoDTO p = Peticion(importe: 100M);
            p.Confirmar = true;
            await Falla(() => new Montaje(Recibo()).Servicio.Cobrar(p, TIENDA), "COBRO_IMPORTE_NO_CUADRA", false);
        }

        [TestMethod]
        public async Task Cobrar_MasQueEfectoYGastos_409Confirmable_YConfirmadoPasa()
        {
            var m = new Montaje(Recibo());
            await Falla(() => m.Servicio.Cobrar(Peticion(importe: 130M), TIENDA), "COBRO_IMPORTE_NO_CUADRA", true);
            CobroEfectoLiquidadoDTO p = Peticion(importe: 130M);
            p.Confirmar = true;
            ResultadoCobroEfectoLiquidadoDTO r = await m.Servicio.Cobrar(p, TIENDA);
            Assert.AreEqual(9.00M, r.ImporteGastos);
        }

        [TestMethod]
        public async Task Cobrar_MasQueEfectoYGastos_El409LlevaElDesglose()
        {
            NestoBusinessException ex = await Falla(() => new Montaje(Recibo()).Servicio.Cobrar(Peticion(importe: 130M), TIENDA), "COBRO_IMPORTE_NO_CUADRA", true);
            Assert.AreEqual(121M, ex.Context.AdditionalData["importeRecibo"]);
            Assert.AreEqual(ReglasEfectosLiquidados.GASTOS_DEVOLUCION_PREVISTOS, ex.Context.AdditionalData["gastosPrevistos"]);
            Assert.AreEqual(130M, ex.Context.AdditionalData["importe"]);
            Assert.AreEqual(121M + ReglasEfectosLiquidados.GASTOS_DEVOLUCION_PREVISTOS, ex.Context.AdditionalData["maximo"]);
        }

        /// <summary>A6 (Carlos 11/12/26): el enlace confirma el COBRO_REPETIDO por su cuenta, pero el importe de más solo con ConfirmarImporte.</summary>
        [TestMethod]
        public async Task CobrarConCaja_ConfirmarSinConfirmarImporte_ElImporteDeMasSigueSiendo409()
        {
            var m = new Montaje(Recibo());
            var caja = new NestoAPI.Infraestructure.Eventos.CajaCobroSenal { Cuenta = "57200013", Diario = "_CobrosTPV", Delegacion = "ALG", FormaVenta = "WEB", AQuien = "" };
            CobroEfectoLiquidadoDTO p = Peticion(importe: 130M, ensayo: true);
            p.Confirmar = true;
            p.ConfirmarImporte = false;
            _ = await Falla(() => m.Servicio.CobrarConCaja(p, () => caja, "TAR", "Vendedora"), "COBRO_IMPORTE_NO_CUADRA", true);

            p.ConfirmarImporte = true;
            ResultadoCobroEfectoLiquidadoDTO r = await m.Servicio.CobrarConCaja(p, () => caja, "TAR", "Vendedora");
            Assert.IsTrue(r.Ensayo);
        }

        [TestMethod]
        public async Task CobrarConCaja_ConfirmarImporte_PorDebajoDelReciboSigueSinSerConfirmable()
        {
            var m = new Montaje(Recibo());
            var caja = new NestoAPI.Infraestructure.Eventos.CajaCobroSenal { Cuenta = "57200013", Diario = "_CobrosTPV", Delegacion = "ALG", FormaVenta = "WEB", AQuien = "" };
            CobroEfectoLiquidadoDTO p = Peticion(importe: 100M, ensayo: true);
            p.Confirmar = true;
            p.ConfirmarImporte = true;
            _ = await Falla(() => m.Servicio.CobrarConCaja(p, () => caja, "TAR", "Vendedora"), "COBRO_IMPORTE_NO_CUADRA", false);
        }

        [TestMethod]
        public async Task Cobrar_ElEfectoJusto_SinGastos()
        {
            ResultadoCobroEfectoLiquidadoDTO r = await new Montaje(Recibo()).Servicio.Cobrar(Peticion(importe: 121M, ensayo: true), TIENDA);
            Assert.AreEqual(0M, r.ImporteGastos);
            Assert.AreEqual("Pago recibo NV2619417/1 pdte devol. a Reina", r.Concepto);
        }

        [TestMethod]
        public async Task Cobrar_MismoClienteEImporteEnMediaHora_409Repetido_ConfirmadoPasa()
        {
            var m = new Montaje(Recibo(100), Recibo(101));
            m.Repo.Efectos[1].Documento = "NV2619418";
            _ = await m.Servicio.Cobrar(Peticion(efecto: 100), TIENDA);
            await Falla(() => m.Servicio.Cobrar(Peticion(efecto: 101), TIENDA), "COBRO_REPETIDO", true);
            CobroEfectoLiquidadoDTO p = Peticion(efecto: 101);
            p.Confirmar = true;
            _ = await m.Servicio.Cobrar(p, TIENDA);
            Assert.AreEqual(2, m.Repo.Reservas.Count);
        }

        [TestMethod]
        public async Task Cobrar_EstrategiaPorDefecto_NoReservaPeroDejaFilaLiberadaYRastroEnElmah()
        {
            var m = new Montaje(Pagado(200));
            ResultadoCobroEfectoLiquidadoDTO r = await m.Servicio.Cobrar(Peticion(importe: 121M, efecto: 200), ADMINISTRACION);
            Assert.AreEqual("Defecto", r.Estrategia);
            Assert.IsFalse(r.Reservado);
            Assert.AreEqual(1, m.Repo.Reservas.Count);
            Assert.AreEqual("Liberado", m.Repo.Reservas[0].Estado);
            Assert.AreEqual(HOY, m.Repo.Reservas[0].FechaResolucion);
            Assert.IsNull(m.Repo.Reservas[0].FechaLimiteAviso);
            Assert.AreEqual(1, m.Elmah.Count);
            string texto = m.Elmah[0].Message;
            StringAssert.StartsWith(texto, "[Efecto liquidado sin estrategia]");
            foreach (string parte in new[] { "Cliente 39346", "documento NV2619500", "efecto 1", "forma de pago del efecto EFC", "tipo de apunte 1", "121,00", "Alfredo" })
            {
                StringAssert.Contains(texto, parte);
            }
        }

        [TestMethod]
        public async Task Cobrar_EstrategiaPorDefecto_EnEnsayoNoVaAElmah()
        {
            var m = new Montaje(Pagado(200));
            _ = await m.Servicio.Cobrar(Peticion(importe: 121M, efecto: 200, ensayo: true), ADMINISTRACION);
            Assert.AreEqual(0, m.Elmah.Count);
        }

        [TestMethod]
        public async Task Cobrar_SinClave_400()
        {
            CobroEfectoLiquidadoDTO p = Peticion();
            p.Clave = Guid.Empty;
            NestoBusinessException ex = await Assert.ThrowsExceptionAsync<NestoBusinessException>(() => new Montaje(Recibo()).Servicio.Cobrar(p, TIENDA));
            Assert.AreEqual(HttpStatusCode.BadRequest, ex.StatusCode);
        }

        [TestMethod]
        public async Task Cobrar_EfectoDeOtroCliente_400()
        {
            CobroEfectoLiquidadoDTO p = Peticion();
            p.Cliente = "1";
            await Assert.ThrowsExceptionAsync<NestoBusinessException>(() => new Montaje(Recibo()).Servicio.Cobrar(p, TIENDA));
        }

        [TestMethod]
        public void Sql_Registrar_LaReservaYElApunteDelCobro()
        {
            StringAssert.Contains(RepositorioEfectosLiquidadosSql.SQL_APUNTE_COBRO, "e.TipoApunte = '3'");
            StringAssert.Contains(RepositorioEfectosLiquidadosSql.SQL_INSERTAR_RESERVA, "OUTPUT INSERTED.Id");
        }

        // ---------- NestoAPI#937 (18/12/26): solo se reserva el recibo girado ----------

        [TestMethod]
        public void SeReserva_SoloElReciboGirado()
        {
            Assert.IsTrue(ReglasEfectosLiquidados.SeReserva("ReciboGirado"));
            Assert.IsFalse(ReglasEfectosLiquidados.SeReserva("Defecto"));
            Assert.IsFalse(ReglasEfectosLiquidados.SeReserva(null));
        }

        [TestMethod]
        public async Task Cobrar_ReciboGirado_SeReservaYLoDice()
        {
            var m = new Montaje(Recibo());
            ResultadoCobroEfectoLiquidadoDTO ensayo = await m.Servicio.Cobrar(Peticion(ensayo: true), TIENDA);
            Assert.IsTrue(ensayo.Reservado);
            StringAssert.Contains(ensayo.TextoReserva, "queda reservado a ese recibo hasta que llegue su devolución");
            StringAssert.Contains(ensayo.Mensaje, ensayo.TextoReserva);

            ResultadoCobroEfectoLiquidadoDTO real = await m.Servicio.Cobrar(Peticion(), TIENDA);
            Assert.IsTrue(real.Reservado);
            Assert.AreEqual("Reservado", m.Repo.Reservas[0].Estado);
            Assert.IsNull(m.Repo.Reservas[0].FechaResolucion);
        }

        /// <summary>
        /// El caso del 18/12/26: una factura con forma de pago TAR (no domiciliada) se pagó el mismo día en efectivo (contabilizado) y
        /// otra vez con el datáfono, que se metió como «pago de un efecto ya liquidado». Antes nacía una reserva «Defecto» viva para
        /// siempre (ni picking ni remesa veían ese dinero); ahora es saldo a favor libre, con el mismo asiento.
        /// </summary>
        [TestMethod]
        public async Task Cobrar_FacturaTarYaPagadaEnEfectivo_CobroConTarjeta_SaldoLibreSinReservaViva_MismoAsiento()
        {
            EfectoLiquidadoLeido factura = Pagado(300);
            factura.FormaPago = "TAR";
            factura.Documento = "NV2620001";
            var m = new Montaje(factura);

            ResultadoCobroEfectoLiquidadoDTO ensayo = await m.Servicio.Cobrar(Peticion(importe: 121M, efecto: 300, forma: "TAR", ensayo: true), TIENDA);
            Assert.IsFalse(ensayo.Reservado);
            Assert.AreEqual("El NV2620001/1 no es un recibo domiciliado que pueda venir devuelto: el cobro queda como saldo a favor del cliente, " +
                "libre para descontar de otros efectos o pedidos.", ensayo.TextoReserva);
            StringAssert.StartsWith(ensayo.Mensaje, "Ensayo: se cobrarían 121,00 € del NV2620001/1. El NV2620001/1 no es un recibo domiciliado");
            Assert.AreEqual(0, m.Repo.Reservas.Count);

            ResultadoCobroEfectoLiquidadoDTO r = await m.Servicio.Cobrar(Peticion(importe: 121M, efecto: 300, forma: "TAR"), TIENDA);

            Assert.IsFalse(r.Reservado);
            Assert.AreEqual(1, m.Repo.Contabilizados.Count);
            List<PreContabilidad> lineas = m.Repo.Contabilizados[0];
            Assert.AreEqual(2, lineas.Count);
            Assert.AreEqual(121M, lineas[0].Haber);
            Assert.AreEqual("NV2620001", lineas[0].Nº_Documento);
            Assert.AreEqual("1", lineas[0].Efecto);
            Assert.IsNull(lineas[0].Liquidado, "el pago queda pendiente (−121) en el extracto: saldo a favor");
            Assert.AreEqual("57200020", lineas[1].Nº_Cuenta);
            Assert.AreEqual(121M, lineas[1].Debe);
            Assert.AreEqual("Pago NV2620001/1 ya liquidado a Reina", lineas[0].Concepto);
            Assert.IsFalse(lineas[0].Concepto.Contains("reservado"));
            CobroReservadoDTO fila = m.Repo.Reservas.Single();
            Assert.IsFalse(ReglasEfectosLiquidados.EsViva(fila.Estado), "sin reserva viva");
            Assert.AreEqual("Liberado", fila.Estado);
            StringAssert.StartsWith(fila.Detalle, "No se reserva: el efecto no es un recibo girado");
            StringAssert.Contains(r.Mensaje, $"(asiento {r.Asiento})");
            StringAssert.Contains(r.Mensaje, "saldo a favor del cliente");
        }

        [TestMethod]
        public async Task Cobrar_DefectoDosVeces_ElSegundo409RepetidoConfirmable_YConfirmadoPasa()
        {
            var m = new Montaje(Pagado(200));
            _ = await m.Servicio.Cobrar(Peticion(importe: 121M, efecto: 200), TIENDA);
            // Fuera de la media hora (no es el COBRO_REPETIDO por tiempo): lo que lo frena es que el efecto ya se pagó por aquí
            m.Repo.Reservas[0].Fecha = HOY.AddHours(-3);
            NestoBusinessException ex = await Falla(() => m.Servicio.Cobrar(Peticion(importe: 121M, efecto: 200, ensayo: true), TIENDA), "COBRO_REPETIDO", true);
            StringAssert.Contains(ex.Message, "El NV2619500/1 ya se pagó como efecto liquidado el 11/12/2026 a las 07:00 (121,00 €, asiento 7001)");

            CobroEfectoLiquidadoDTO p = Peticion(importe: 121M, efecto: 200);
            p.Confirmar = true;
            _ = await m.Servicio.Cobrar(p, TIENDA);
            Assert.AreEqual(2, m.Repo.Reservas.Count);
        }

        [TestMethod]
        public async Task Cobrar_ReciboGiradoConUnaReservaYaLiberada_TambienPregunta()
        {
            var m = new Montaje(Recibo());
            m.Repo.Reservas.Add(new CobroReservadoDTO { Id = 1, Empresa = "1", Cliente = "39346", NumOrdenEfecto = 100, Estado = "Liberado",
                Estrategia = "ReciboGirado", ImporteCobro = 124M, Asiento = 555, Fecha = HOY.AddDays(-2), Clave = Guid.NewGuid() });
            _ = await Falla(() => m.Servicio.Cobrar(Peticion(ensayo: true), TIENDA), "COBRO_REPETIDO", true);
        }

        [TestMethod]
        public async Task Cobrar_MismaClaveDeUnCobroNoReservado_DevuelveLoDeAntesYDiceQueNoSeReservo()
        {
            var m = new Montaje(Pagado(200));
            Guid clave = Guid.NewGuid();
            _ = await m.Servicio.Cobrar(Peticion(importe: 121M, efecto: 200, clave: clave), TIENDA);
            ResultadoCobroEfectoLiquidadoDTO segundo = await m.Servicio.Cobrar(Peticion(importe: 121M, efecto: 200, clave: clave), TIENDA);
            Assert.IsTrue(segundo.YaEstaba);
            Assert.IsFalse(segundo.Reservado);
            Assert.AreEqual(1, m.Repo.Contabilizados.Count);
        }

        [TestMethod]
        public void Sql_InsertarReserva_LlevaLaFechaDeResolucion_YLaLecturaDelEfecto()
        {
            StringAssert.Contains(RepositorioEfectosLiquidadosSql.SQL_INSERTAR_RESERVA, "@FechaResolucion");
            StringAssert.Contains(RepositorioEfectosLiquidadosSql.SQL_DEL_EFECTO, "WHERE Empresa = @empresa AND NumOrdenEfecto = @efecto");
            Assert.IsTrue(RepositorioEfectosLiquidadosSql.ParametrosReserva(new CobroReservadoDTO { Estado = "Liberado", FechaResolucion = HOY }, "u")
                .Any(x => x.ParameterName == "@FechaResolucion" && (DateTime)x.Value == HOY));
        }

        [TestMethod]
        public void Sql_SinFechaDeResolucion_Nulo()
        {
            Assert.AreEqual(DBNull.Value, RepositorioEfectosLiquidadosSql.ParametrosReserva(new CobroReservadoDTO(), "u")
                .Single(x => x.ParameterName == "@FechaResolucion").Value);
        }

        [TestMethod]
        public void ElegirParaCobrar_ReciboDevuelto_SoloElEnlaceLoTrataComoGirado()
        {
            Assert.AreEqual("ReciboGirado", SelectorEstrategiaEfectoLiquidado.ElegirParaCobrar(Estrategias(), Recibo(devuelto: true), true).Nombre);
            Assert.AreEqual("Defecto", SelectorEstrategiaEfectoLiquidado.ElegirParaCobrar(Estrategias(), Recibo(devuelto: true), false).Nombre);
            Assert.AreEqual("Defecto", SelectorEstrategiaEfectoLiquidado.ElegirParaCobrar(Estrategias(), Pagado(), true).Nombre);
        }
    }
}
