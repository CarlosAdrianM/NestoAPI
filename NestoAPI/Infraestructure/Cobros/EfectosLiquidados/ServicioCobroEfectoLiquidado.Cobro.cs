using NestoAPI.Infraestructure.Agencias.RepartoPropio;
using NestoAPI.Infraestructure.Eventos;
using NestoAPI.Infraestructure.Exceptions;
using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Security.Principal;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.Cobros.EfectosLiquidados
{
    /// <summary>POST api/Cobros/EfectoLiquidado.</summary>
    public class CobroEfectoLiquidadoDTO
    {
        /// <summary>La del efecto (si no viene, la del efecto leído; si viene distinta, 400).</summary>
        public string Empresa { get; set; }
        public string Cliente { get; set; }
        public string Contacto { get; set; }
        /// <summary>El Nº Orden del efecto ya liquidado que paga (el Id de la lista).</summary>
        public int NumOrdenEfecto { get; set; }
        public decimal Importe { get; set; }
        /// <summary>Si no viene, hoy.</summary>
        public DateTime? FechaCobro { get; set; }
        /// <summary>EFC, TAR o TRN (o Efectivo, Tarjeta, Transferencia). Si no viene, efectivo.</summary>
        public string FormaPago { get; set; }
        /// <summary>La cuenta de cobro (57…); si no viene, CajaDefecto (efectivo) o CuentaBancoTarjeta (tarjeta y transferencia) del usuario.</summary>
        public string CuentaCobro { get; set; }
        /// <summary>Si no viene: «_Caja» en Administración y Dirección; el parámetro DiarioCaja del usuario en los demás.</summary>
        public string Diario { get; set; }
        public string Delegacion { get; set; }
        public string FormaVenta { get; set; }
        public string ConceptoAdicional { get; set; }
        /// <summary>Clave de idempotencia (un Guid por cobro). Obligatoria. La misma clave devuelve el cobro ya hecho.</summary>
        public Guid Clave { get; set; }
        /// <summary>Confirma los 409 confirmables (COBRO_REPETIDO y COBRO_IMPORTE_NO_CUADRA por encima).</summary>
        public bool Confirmar { get; set; }
        /// <summary>
        /// Solo por código (no viaja en el JSON): si tiene valor, decide el COBRO_IMPORTE_NO_CUADRA por encima en vez de <see cref="Confirmar"/>.
        /// El enlace de pago de un recibo ya liquidado (A6, 11/12/26) confirma el COBRO_REPETIDO por su cuenta pero el importe de más solo
        /// con la confirmación explícita de quien crea el enlace (<c>SolicitudPagoTPV.Confirmar</c>).
        /// </summary>
        [Newtonsoft.Json.JsonIgnore]
        internal bool? ConfirmarImporte { get; set; }
        /// <summary>Por defecto true: calcula y valida sin grabar nada.</summary>
        public bool Ensayo { get; set; } = true;
    }

    public class LineaCobroEfectoLiquidadoDTO
    {
        public string Empresa { get; set; }
        public string TipoCuenta { get; set; }
        public string Cuenta { get; set; }
        public string Contacto { get; set; }
        public string Concepto { get; set; }
        public decimal Debe { get; set; }
        public decimal Haber { get; set; }
        public string Documento { get; set; }
        public string Efecto { get; set; }
        public string Diario { get; set; }
        public string FormaPago { get; set; }
    }

    public class ResultadoCobroEfectoLiquidadoDTO
    {
        public bool Ensayo { get; set; }
        public string Estrategia { get; set; }
        public string Concepto { get; set; }
        public string Documento { get; set; }
        public string Efecto { get; set; }
        public decimal ImporteEfecto { get; set; }
        public decimal ImporteGastos { get; set; }
        public List<LineaCobroEfectoLiquidadoDTO> Lineas { get; set; } = new List<LineaCobroEfectoLiquidadoDTO>();
        public int? Asiento { get; set; }
        public int? NumOrdenCobro { get; set; }
        public int? ReservaId { get; set; }
        public DateTime? FechaLimiteAviso { get; set; }
        /// <summary>true si la clave ya estaba: es el cobro de antes, no se ha vuelto a contabilizar.</summary>
        public bool YaEstaba { get; set; }
        /// <summary>
        /// A6 (enlace de pago): el recibo ya se había devuelto cuando se cobró; la reserva se liquida enseguida con el impagado y sus gastos
        /// (Hangfire). En el POST de Cajas siempre false (allí es un 409 EFECTO_YA_DEVUELTO).
        /// </summary>
        public bool YaDevuelto { get; set; }
        /// <summary>
        /// NestoAPI#937 (aditivo): true si el cobro queda reservado a su recibo (recibo girado que puede venir devuelto); false si queda
        /// como saldo a favor del cliente, libre (cualquier otro efecto ya liquidado). Con false, <see cref="ReservaId"/> es la fila de
        /// rastro de dbo.CobrosReservados, que nace ya «Liberado».
        /// </summary>
        public bool Reservado { get; set; }
        /// <summary>NestoAPI#937 (aditivo): qué pasa con el cobro (reservado o saldo libre), de usted. También va dentro de <see cref="Mensaje"/>.</summary>
        public string TextoReserva { get; set; }
        /// <summary>De usted, para enseñarlo tal cual.</summary>
        public string Mensaje { get; set; }
    }

    /// <summary>Los códigos de los 409 del cobro.</summary>
    public static class CodigosCobroEfectoLiquidado
    {
        public const string EFECTO_NO_LIQUIDADO = "EFECTO_NO_LIQUIDADO";
        public const string EFECTO_YA_DEVUELTO = "EFECTO_YA_DEVUELTO";
        public const string COBRO_YA_RESERVADO = "COBRO_YA_RESERVADO";
        public const string COBRO_IMPORTE_NO_CUADRA = "COBRO_IMPORTE_NO_CUADRA";
        public const string COBRO_REPETIDO = "COBRO_REPETIDO";
        public const int MINUTOS_REPETIDO = 30;
    }

    /// <summary>Los apuntes del cobro: HABER al cliente con el documento y el efecto, sin liquidar; DEBE a la caja o al banco.</summary>
    public static class ConstructorApuntesEfectoLiquidado
    {
        public static List<PreContabilidad> Construir(EfectoLiquidadoLeido efecto, PlanCobroEfectoLiquidado plan, decimal importe, DateTime fecha,
            CajaCobroSenal caja, string formaPago, string conceptoAdicional, string usuario, DateTime ahora)
        {
            string empresa = efecto.Empresa?.Trim();
            string cliente = efecto.Cliente?.Trim();
            string contacto = efecto.Contacto?.Trim();
            string referencia = ReglasEfectosLiquidados.Referencia(efecto.Documento, efecto.Efecto);
            string aQuien = string.IsNullOrWhiteSpace(caja.AQuien) ? string.Empty : " a " + caja.AQuien.Trim();
            string adicional = string.IsNullOrWhiteSpace(conceptoAdicional) ? string.Empty : " " + conceptoAdicional.Trim();
            decimal cobrado = Math.Round(importe, 2, MidpointRounding.AwayFromZero);
            string delegacion = string.IsNullOrWhiteSpace(caja.Delegacion) ? efecto.Delegacion : caja.Delegacion;
            string formaVenta = string.IsNullOrWhiteSpace(caja.FormaVenta) ? efecto.FormaVenta : caja.FormaVenta;

            PreContabilidad Linea(string tipoCuenta, string cuenta, string concepto) => new PreContabilidad
            {
                Empresa = empresa,
                TipoApunte = Constantes.ExtractosCliente.TiposApunte.PAGO,
                TipoCuenta = tipoCuenta,
                Nº_Cuenta = cuenta,
                Concepto = ReglasEfectosLiquidados.Recortar(ConstructorApuntesCobroDeuda.ConAQuien(concepto + adicional, aQuien)),
                Fecha = fecha.Date,
                FechaVto = fecha.Date,
                Nº_Documento = efecto.Documento?.Trim(),
                Asiento = 1,
                Diario = caja.Diario,
                Delegación = delegacion,
                FormaVenta = formaVenta,
                FormaPago = formaPago,
                Origen = Constantes.Empresas.EMPRESA_POR_DEFECTO,
                Usuario = usuario,
                Fecha_Modificación = ahora
            };

            PreContabilidad delCliente = Linea(Constantes.Contabilidad.TiposCuenta.CLIENTE, cliente, plan.Concepto);
            delCliente.Contacto = contacto;
            delCliente.Haber = cobrado;
            delCliente.Efecto = efecto.Efecto?.Trim();
            delCliente.Vendedor = efecto.Vendedor;
            delCliente.Ruta = efecto.Ruta;
            // Sin Liquidado: el apunte se queda pendiente (−importe) y reservado al efecto en dbo.CobrosReservados

            PreContabilidad contrapartida = Linea(Constantes.Contabilidad.TiposCuenta.CUENTA_CONTABLE, caja.Cuenta, $"Pago c/{cliente}/{contacto} {referencia}");
            contrapartida.Debe = cobrado;
            return new List<PreContabilidad> { delCliente, contrapartida };
        }

        internal static LineaCobroEfectoLiquidadoDTO Dto(PreContabilidad l) => new LineaCobroEfectoLiquidadoDTO
        {
            Empresa = l.Empresa,
            TipoCuenta = l.TipoCuenta,
            Cuenta = l.Nº_Cuenta,
            Contacto = l.Contacto,
            Concepto = l.Concepto,
            Debe = l.Debe,
            Haber = l.Haber,
            Documento = l.Nº_Documento,
            Efecto = l.Efecto,
            Diario = l.Diario,
            FormaPago = l.FormaPago
        };
    }

    public partial class ServicioCobroEfectoLiquidado
    {
        /// <summary>Para los tests: dónde se apunta lo de la estrategia por defecto (null = ELMAH).</summary>
        internal Action<Exception> Registrador { get; set; }
        /// <summary>Para los tests: los parámetros del usuario (empresa, usuario, clave).</summary>
        internal Func<string, string, string, string> ParametroUsuario { get; set; }

        public const string PREFIJO_SIN_ESTRATEGIA = "[Efecto liquidado sin estrategia]";

        /// <summary>A2: POST api/Cobros/EfectoLiquidado. La caja (cuenta y diario) del cobro sale de la petición o del usuario, como en Cajas.</summary>
        public async Task<ResultadoCobroEfectoLiquidadoDTO> Cobrar(CobroEfectoLiquidadoDTO peticion, IPrincipal usuario)
        {
            if (peticion == null)
            {
                throw new NestoBusinessException("Falta el cobro.");
            }
            FormaPagoInscripcionEvento forma = string.IsNullOrWhiteSpace(peticion.FormaPago)
                ? FormaPagoInscripcionEvento.Efectivo
                : ReglasCobroSenalCaja.FormaPago(peticion.FormaPago)
                    ?? throw new NestoBusinessException($"La forma de pago «{peticion.FormaPago}» no vale: efectivo (EFC), tarjeta (TAR) o transferencia (TRN).");
            Func<CajaCobroSenal> caja = () => ReglasCobroSenalCaja.CajaDelUsuario(peticion.CuentaCobro, peticion.Diario, peticion.Delegacion,
                peticion.FormaVenta, forma, string.IsNullOrWhiteSpace(peticion.Empresa) ? Constantes.Empresas.EMPRESA_POR_DEFECTO : peticion.Empresa.Trim(),
                usuario, ParametroUsuario);
            return await CobrarConCaja(peticion, caja, ReglasCobroSenalCaja.CodigoFormaPago(forma), usuario?.Identity?.Name).ConfigureAwait(false);
        }

        /// <summary>
        /// EL núcleo del cobro (lo usan Cajas y, en A6, el enlace de pago): valida, planea con la estrategia y, si no es ensayo, graba el
        /// cobro y la reserva en una unidad de trabajo. La misma clave devuelve lo de antes.
        /// </summary>
        /// <param name="admitirYaDevuelto">
        /// A6: el enlace de pago ya está cobrado en Redsys y el dinero hay que apuntarlo: si el recibo se ha devuelto mientras tanto, se
        /// reserva igual y <see cref="ResultadoCobroEfectoLiquidadoDTO.YaDevuelto"/> avisa para liquidarlo con el impagado.
        /// </param>
        internal async Task<ResultadoCobroEfectoLiquidadoDTO> CobrarConCaja(CobroEfectoLiquidadoDTO peticion, Func<CajaCobroSenal> leerCaja, string formaPago,
            string usuario, bool admitirYaDevuelto = false)
        {
            if (peticion.Clave == Guid.Empty)
            {
                throw new NestoBusinessException("Falta la clave del cobro (un identificador único por cobro, para no contabilizarlo dos veces).");
            }
            if (peticion.Importe <= 0)
            {
                throw new NestoBusinessException("El importe del cobro tiene que ser mayor que cero.");
            }
            if (peticion.NumOrdenEfecto <= 0)
            {
                throw new NestoBusinessException("Diga qué efecto paga (su nº de orden).");
            }
            await ComprobarTabla().ConfigureAwait(false);

            CobroReservadoDTO anterior = await repositorio.LeerPorClave(peticion.Clave).ConfigureAwait(false);
            if (anterior != null)
            {
                return DeLoAnterior(anterior);
            }

            string empresa = string.IsNullOrWhiteSpace(peticion.Empresa) ? null : peticion.Empresa.Trim();
            EfectoLiquidadoLeido efecto = await LeerEfectoDeLaPeticion(peticion, empresa, admitirYaDevuelto).ConfigureAwait(false);
            IEstrategiaEfectoLiquidado estrategia = SelectorEstrategiaEfectoLiquidado.ElegirParaCobrar(estrategias, efecto, admitirYaDevuelto);
            decimal importe = Math.Round(peticion.Importe, 2, MidpointRounding.AwayFromZero);
            ComprobarImporte(efecto, importe, estrategia.GastosPrevistos(efecto), peticion.ConfirmarImporte ?? peticion.Confirmar);
            DateTime momento = ahora();
            if (!peticion.Confirmar)
            {
                await ComprobarRepetido(efecto.Cliente, importe, peticion.Clave, momento).ConfigureAwait(false);
                await ComprobarYaCobradoAntes(efecto, peticion.Clave).ConfigureAwait(false);
            }

            CajaCobroSenal caja = leerCaja();
            PlanCobroEfectoLiquidado plan = estrategia.Planear(efecto, importe);
            bool reservado = ReglasEfectosLiquidados.SeReserva(plan.Estrategia);
            DateTime fecha = (peticion.FechaCobro ?? momento).Date;
            List<PreContabilidad> lineas = ConstructorApuntesEfectoLiquidado.Construir(efecto, plan, importe, fecha, caja, formaPago,
                peticion.ConceptoAdicional, usuario, momento);
            string referencia = ReglasEfectosLiquidados.Referencia(efecto.Documento, efecto.Efecto);
            string textoReserva = ReglasEfectosLiquidados.TextoReserva(reservado, referencia, efecto.YaDevuelto);
            var resultado = new ResultadoCobroEfectoLiquidadoDTO
            {
                Ensayo = peticion.Ensayo,
                Estrategia = plan.Estrategia,
                Concepto = lineas[0].Concepto,
                Documento = efecto.Documento?.Trim(),
                Efecto = efecto.Efecto?.Trim(),
                ImporteEfecto = plan.ImporteEfecto,
                ImporteGastos = plan.ImporteGastos,
                Lineas = lineas.Select(ConstructorApuntesEfectoLiquidado.Dto).ToList(),
                FechaLimiteAviso = plan.FechaLimiteAviso,
                YaDevuelto = efecto.YaDevuelto,
                Reservado = reservado,
                TextoReserva = textoReserva
            };
            if (peticion.Ensayo)
            {
                resultado.Mensaje = $"Ensayo: se cobrarían {ReglasEfectosLiquidados.Importe(importe)} € del {referencia}. {textoReserva} No se ha grabado nada.";
                return resultado;
            }

            var reserva = new CobroReservadoDTO
            {
                Empresa = efecto.Empresa?.Trim(),
                Cliente = efecto.Cliente?.Trim(),
                Contacto = efecto.Contacto?.Trim(),
                NumOrdenEfecto = efecto.Id,
                Documento = efecto.Documento?.Trim(),
                Efecto = efecto.Efecto?.Trim(),
                Remesa = efecto.Remesa,
                Estrategia = plan.Estrategia,
                ImporteCobro = importe,
                ImporteEfecto = plan.ImporteEfecto,
                ImporteGastos = plan.ImporteGastos,
                FechaCobro = fecha,
                FechaGiro = efecto.FechaGiro,
                FechaLimiteAviso = plan.FechaLimiteAviso,
                // NestoAPI#937: sin nada que esperar, la fila nace ya liberada (el rastro de por qué está en Detalle)
                Estado = reservado ? ReglasEfectosLiquidados.ESTADO_RESERVADO : ReglasEfectosLiquidados.ESTADO_LIBERADO,
                FechaResolucion = reservado ? (DateTime?)null : momento,
                Detalle = plan.Detalle,
                Clave = peticion.Clave
            };
            RegistroCobroReservado registro;
            try
            {
                registro = await repositorio.Registrar(lineas, reserva, usuario).ConfigureAwait(false);
            }
            catch (ClaveIdempotenciaRepetidaException)
            {
                CobroReservadoDTO otra = await repositorio.LeerPorClave(peticion.Clave).ConfigureAwait(false);
                if (otra != null)
                {
                    return DeLoAnterior(otra);
                }
                throw;
            }
            catch (ReservaYaVivaException)
            {
                throw Conflicto(CodigosCobroEfectoLiquidado.COBRO_YA_RESERVADO, YaReservado(referencia), false);
            }
            resultado.Asiento = registro.Asiento;
            resultado.NumOrdenCobro = registro.NumOrdenCobro;
            resultado.ReservaId = registro.ReservaId;
            resultado.Mensaje = $"Cobrados {ReglasEfectosLiquidados.Importe(importe)} € del {referencia} (asiento {registro.Asiento}). {textoReserva}";
            if (plan.Estrategia == ReglasEfectosLiquidados.ESTRATEGIA_DEFECTO)
            {
                RegistrarSinEstrategia(efecto, importe, formaPago, usuario);
            }
            return resultado;
        }

        private async Task<EfectoLiquidadoLeido> LeerEfectoDeLaPeticion(CobroEfectoLiquidadoDTO peticion, string empresa, bool admitirYaDevuelto)
        {
            EfectoLiquidadoLeido efecto = null;
            foreach (string e in empresa != null ? new[] { empresa } : ReglasEfectosLiquidados.EMPRESAS)
            {
                efecto = await repositorio.LeerEfecto(e, peticion.NumOrdenEfecto).ConfigureAwait(false);
                if (efecto != null)
                {
                    break;
                }
            }
            if (efecto == null)
            {
                throw new NestoBusinessException($"No existe el efecto {peticion.NumOrdenEfecto} en el extracto. Recargue la lista.") { StatusCode = HttpStatusCode.NotFound };
            }
            if (!string.IsNullOrWhiteSpace(peticion.Cliente) && !string.Equals(peticion.Cliente.Trim(), efecto.Cliente?.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                throw new NestoBusinessException($"El efecto {peticion.NumOrdenEfecto} es del cliente {efecto.Cliente?.Trim()}, no del {peticion.Cliente.Trim()}.");
            }
            string referencia = ReglasEfectosLiquidados.Referencia(efecto.Documento, efecto.Efecto);
            if (efecto.ImportePdte != 0)
            {
                throw Conflicto(CodigosCobroEfectoLiquidado.EFECTO_NO_LIQUIDADO,
                    $"El {referencia} todavía está pendiente ({ReglasEfectosLiquidados.Importe(efecto.ImportePdte)} €): cóbrelo como un cobro normal, liquidándolo.", false);
            }
            if (efecto.YaDevuelto && !admitirYaDevuelto)
            {
                throw Conflicto(CodigosCobroEfectoLiquidado.EFECTO_YA_DEVUELTO,
                    $"El {referencia} ya se ha devuelto: cobre el impagado y sus gastos como un cobro normal, liquidándolos.", false);
            }
            if (efecto.ReservaViva)
            {
                throw Conflicto(CodigosCobroEfectoLiquidado.COBRO_YA_RESERVADO, YaReservado(referencia), false);
            }
            return efecto;
        }

        private static string YaReservado(string referencia)
            => $"El {referencia} ya tiene un cobro reservado: no se puede pagar dos veces. Si el primero no era correcto, pida a Administración que lo libere.";

        /// <summary>
        /// Como mucho el efecto más los gastos previstos (confirmable), nunca menos que el efecto: un cobro paga UN efecto entero. El 409
        /// lleva el desglose en details (11/12/26): importeRecibo, gastosPrevistos, importe (el pedido) y maximo.
        /// </summary>
        internal static void ComprobarImporte(EfectoLiquidadoLeido efecto, decimal importe, decimal gastosPrevistos, bool confirmar)
        {
            string referencia = ReglasEfectosLiquidados.Referencia(efecto.Documento, efecto.Efecto);
            if (importe < efecto.Importe)
            {
                throw Conflicto(CodigosCobroEfectoLiquidado.COBRO_IMPORTE_NO_CUADRA,
                    $"El {referencia} es de {ReglasEfectosLiquidados.Importe(efecto.Importe)} € y se cobran {ReglasEfectosLiquidados.Importe(importe)} €: " +
                    "un cobro tiene que pagar el efecto entero.", false, efecto.Importe, gastosPrevistos, importe);
            }
            decimal maximo = efecto.Importe + gastosPrevistos;
            if (importe > maximo && !confirmar)
            {
                throw Conflicto(CodigosCobroEfectoLiquidado.COBRO_IMPORTE_NO_CUADRA,
                    $"El {referencia} es de {ReglasEfectosLiquidados.Importe(efecto.Importe)} €" +
                    (gastosPrevistos > 0 ? $" (más {ReglasEfectosLiquidados.Importe(gastosPrevistos)} € de gastos si lo devuelven)" : string.Empty) +
                    $" y se cobran {ReglasEfectosLiquidados.Importe(importe)} €. Si es correcto, confírmelo.", true, efecto.Importe, gastosPrevistos, importe);
            }
        }

        private async Task ComprobarRepetido(string cliente, decimal importe, Guid clave, DateTime momento)
        {
            DateTime desde = momento.AddMinutes(-CodigosCobroEfectoLiquidado.MINUTOS_REPETIDO);
            CobroReservadoDTO otro = (await repositorio.LeerRecientes(cliente, desde).ConfigureAwait(false))
                .Where(r => r.Clave != clave && r.ImporteCobro == importe && r.Fecha >= desde)
                .OrderByDescending(r => r.Fecha)
                .FirstOrDefault();
            if (otro != null)
            {
                throw Conflicto(CodigosCobroEfectoLiquidado.COBRO_REPETIDO,
                    $"Ya se han cobrado {ReglasEfectosLiquidados.Importe(importe)} € a este cliente a las {otro.Fecha:HH:mm} " +
                    $"({ReglasEfectosLiquidados.Referencia(otro.Documento, otro.Efecto)}). Si es otro cobro distinto, confírmelo.", true);
            }
        }

        /// <summary>
        /// NestoAPI#937: un cobro que no se reserva no deja reserva viva, así que COBRO_YA_RESERVADO ya no frena el segundo cobro del
        /// mismo efecto. Si el efecto ya se pagó por aquí (cualquier fila suya en dbo.CobrosReservados, en cualquier estado y con otra
        /// clave), 409 COBRO_REPETIDO confirmable: puede ser un segundo pago de verdad, pero casi siempre es el mismo metido dos veces.
        /// </summary>
        private async Task ComprobarYaCobradoAntes(EfectoLiquidadoLeido efecto, Guid clave)
        {
            CobroReservadoDTO otro = (await repositorio.LeerDelEfecto(efecto.Empresa?.Trim(), efecto.Id).ConfigureAwait(false) ?? new List<CobroReservadoDTO>())
                .Where(r => r.Clave != clave)
                .OrderByDescending(r => r.Fecha)
                .FirstOrDefault();
            if (otro != null)
            {
                throw Conflicto(CodigosCobroEfectoLiquidado.COBRO_REPETIDO, MensajeYaCobradoAntes(efecto, otro), true);
            }
        }

        internal static string MensajeYaCobradoAntes(EfectoLiquidadoLeido efecto, CobroReservadoDTO otro)
            => $"El {ReglasEfectosLiquidados.Referencia(efecto.Documento, efecto.Efecto)} ya se pagó como efecto liquidado el " +
                $"{otro.Fecha:dd/MM/yyyy} a las {otro.Fecha:HH:mm} ({ReglasEfectosLiquidados.Importe(otro.ImporteCobro)} €" +
                (otro.Asiento > 0 ? $", asiento {otro.Asiento}" : string.Empty) + "). Si es otro cobro distinto, confírmelo.";

        internal static NestoBusinessException Conflicto(string codigo, string mensaje, bool puedeConfirmar)
            => new NestoBusinessException(mensaje, new ErrorContext { ErrorCode = codigo }.WithData("puedeConfirmar", puedeConfirmar))
            { StatusCode = HttpStatusCode.Conflict };

        /// <summary>El 409 COBRO_IMPORTE_NO_CUADRA con su desglose.</summary>
        private static NestoBusinessException Conflicto(string codigo, string mensaje, bool puedeConfirmar, decimal importeRecibo, decimal gastosPrevistos, decimal importe)
        {
            NestoBusinessException ex = Conflicto(codigo, mensaje, puedeConfirmar);
            _ = ex.Context.WithData("importeRecibo", importeRecibo).WithData("gastosPrevistos", gastosPrevistos).WithData("importe", importe)
                .WithData("maximo", importeRecibo + gastosPrevistos);
            return ex;
        }

        internal static ResultadoCobroEfectoLiquidadoDTO DeLoAnterior(CobroReservadoDTO r) => new ResultadoCobroEfectoLiquidadoDTO
        {
            Ensayo = false,
            YaEstaba = true,
            Estrategia = r.Estrategia,
            Documento = r.Documento,
            Efecto = r.Efecto,
            ImporteEfecto = r.ImporteEfecto,
            ImporteGastos = r.ImporteGastos,
            Asiento = r.Asiento,
            NumOrdenCobro = r.NumOrdenCobro,
            ReservaId = r.Id,
            FechaLimiteAviso = r.FechaLimiteAviso,
            Reservado = ReglasEfectosLiquidados.SeReserva(r.Estrategia),
            TextoReserva = ReglasEfectosLiquidados.TextoReserva(ReglasEfectosLiquidados.SeReserva(r.Estrategia), ReglasEfectosLiquidados.Referencia(r.Documento, r.Efecto), false),
            Mensaje = $"Este cobro ya estaba hecho (asiento {r.Asiento}): no se ha vuelto a contabilizar."
        };

        /// <summary>La estrategia por defecto deja rastro en ELMAH, para ver qué casos hay y si merecen una estrategia propia.</summary>
        private void RegistrarSinEstrategia(EfectoLiquidadoLeido efecto, decimal importe, string formaPago, string usuario)
        {
            var ex = new Exception($"{PREFIJO_SIN_ESTRATEGIA} Cliente {efecto.Cliente?.Trim()}, documento {efecto.Documento?.Trim()}, efecto {efecto.Efecto?.Trim()}, " +
                $"forma de pago del efecto {efecto.FormaPago?.Trim()}, tipo de apunte {efecto.TipoApunte?.Trim()}, importe {ReglasEfectosLiquidados.Importe(importe)} € " +
                $"(cobrado en {formaPago}), usuario {usuario}.");
            try
            {
                (Registrador ?? (e => ElmahHelper.Log(e)))(ex);
            }
            catch (Exception)
            {
                // El rastro nunca cambia el cobro
            }
        }
    }
}
