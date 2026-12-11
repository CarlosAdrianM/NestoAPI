using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Entity;
using System.Data.SqlClient;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using NestoAPI.Infraestructure.Contabilidad;
using NestoAPI.Infraestructure.Exceptions;
using NestoAPI.Models;
using Newtonsoft.Json;

namespace NestoAPI.Infraestructure.Agencias.RepartoPropio
{
    /// <summary>
    /// NestoAPI#766 (Ariadna#67): POST api/RepartoPropio/Cobros. El repartidor cobra en EFECTIVO a un cliente algo que debía,
    /// como en la caja de Nesto: los efectos que elige (o ninguno) y el importe; lo que sobra queda a cuenta.
    /// </summary>
    public class CobroDeudaRepartoDTO
    {
        public string Cliente { get; set; }
        /// <summary>El contacto del «a cuenta» (sin efectos). Vacío: el del primer efecto o «0».</summary>
        public string Contacto { get; set; }
        /// <summary>Los Nº Orden de ExtractoCliente que paga, en el orden en que se eligieron. Vacío: todo a cuenta.</summary>
        public List<int> Efectos { get; set; }
        public decimal Importe { get; set; }
        public Guid ClaveIdempotencia { get; set; }
        /// <summary>Cuándo se cobró en el aparato (hora local). Da la fecha del asiento; nunca después de hoy.</summary>
        public DateTime? FechaHora { get; set; }
        /// <summary>
        /// Caso del 20/11/26 (cliente 9251, dos cobros en un minuto): true = el repartidor confirma que es un cobro distinto aunque
        /// el cliente ya tenga uno reciente (409 COBRO_REPETIDO) o aunque no pague ninguna deuda (409 COBRO_TODO_A_CUENTA).
        /// Sin el campo (Ariadna vieja), false: se frena.
        /// </summary>
        public bool Confirmar { get; set; }
    }

    public class ResultadoCobroDeudaDTO
    {
        public int Asiento { get; set; }
        public decimal Importe { get; set; }
        /// <summary>Lo que no ha ido a ningún efecto (queda a cuenta del cliente).</summary>
        public decimal ImporteACuenta { get; set; }
        /// <summary>Cuántos efectos se han liquidado (entera o parcialmente).</summary>
        public int Efectos { get; set; }
        public string Caja { get; set; }
        /// <summary>Lo que conviene saber (p. ej. un efecto que ya no estaba pendiente). Null si nada.</summary>
        public string Aviso { get; set; }
    }

    /// <summary>
    /// Lo que se apunta en <c>Modificaciones.Nuevo</c> del cobro (revisión 30/10): el resultado (lo que se devuelve a un reintento,
    /// por eso hereda de <see cref="ResultadoCobroDeudaDTO"/> y el JSON sigue siendo compatible) más quién, a quién y qué efectos.
    /// <c>Modificaciones.Usuario</c> es Computed en el EDMX (lo pone la BD), así que el usuario tiene que ir aquí.
    /// </summary>
    public class AuditoriaCobroDeuda : ResultadoCobroDeudaDTO
    {
        public string Usuario { get; set; }
        public string Cliente { get; set; }
        public string Contacto { get; set; }
        /// <summary>Los efectos que se han pagado (los que seguían pendientes).</summary>
        public List<EfectoCobradoAuditoria> EfectosCobrados { get; set; } = new List<EfectoCobradoAuditoria>();
        /// <summary>Los Nº Orden que se pidieron pero ya no estaban pendientes (lo suyo quedó a cuenta).</summary>
        public List<int> EfectosNoPendientes { get; set; } = new List<int>();

        public static AuditoriaCobroDeuda De(ResultadoCobroDeudaDTO resultado, string usuario, string cliente, string contacto,
            IEnumerable<EfectoCobroReparto> cobrados, IEnumerable<int> noPendientes)
        {
            return new AuditoriaCobroDeuda
            {
                Asiento = resultado.Asiento,
                Importe = resultado.Importe,
                ImporteACuenta = resultado.ImporteACuenta,
                Efectos = resultado.Efectos,
                Caja = resultado.Caja,
                Aviso = resultado.Aviso,
                Usuario = usuario,
                Cliente = cliente,
                Contacto = contacto,
                EfectosCobrados = (cobrados ?? Enumerable.Empty<EfectoCobroReparto>()).Select(e => new EfectoCobradoAuditoria
                {
                    Id = e.Id,
                    Empresa = e.Empresa?.Trim(),
                    Documento = e.Documento?.Trim(),
                    Efecto = e.Efecto?.Trim(),
                    ImportePendiente = e.ImportePendiente
                }).ToList(),
                EfectosNoPendientes = (noPendientes ?? Enumerable.Empty<int>()).ToList()
            };
        }
    }

    public class EfectoCobradoAuditoria
    {
        public int Id { get; set; }
        public string Empresa { get; set; }
        public string Documento { get; set; }
        public string Efecto { get; set; }
        public decimal ImportePendiente { get; set; }
    }

    /// <summary>Un efecto de ExtractoCliente, con lo que hace falta para pagarlo.</summary>
    public class EfectoCobroReparto
    {
        public int Id { get; set; }
        public string Empresa { get; set; }
        public string Cliente { get; set; }
        public string Contacto { get; set; }
        public string TipoApunte { get; set; }
        public string Documento { get; set; }
        public string Efecto { get; set; }
        public decimal Importe { get; set; }
        public decimal ImportePendiente { get; set; }
        public DateTime Vencimiento { get; set; }
        public string Delegacion { get; set; }
        public string FormaVenta { get; set; }
        public string Ruta { get; set; }
        public string Vendedor { get; set; }
        public string Estado { get; set; }
    }

    /// <summary>La caja del usuario y los parámetros con los que Nesto monta los apuntes de su caja.</summary>
    public class CajaUsuarioCobro
    {
        public string Caja { get; set; }
        public string Diario { get; set; }
        public string Delegacion { get; set; }
        public string FormaVenta { get; set; }
        /// <summary>El usuario sin dominio (va en el concepto: «… a Miguel»).</summary>
        public string UsuarioSinDominio { get; set; }
    }

    public class ApuntesCobroDeuda
    {
        public List<PreContabilidad> Lineas { get; set; } = new List<PreContabilidad>();
        public decimal ImporteACuenta { get; set; }
        public int EfectosLiquidados { get; set; }
    }

    /// <summary>
    /// Los apuntes del cobro, la MISMA regla que <c>CajasViewModel.ContabilizarCobro</c> de Nesto (Modulos/Cajas), con efectivo
    /// contra la caja del usuario: un pago por efecto (con Liquidado) repartiendo el importe (los abonos primero: suman a lo que hay
    /// que repartir), lo que sobra «a cuenta» (en <c>empresaACuenta</c>, NestoAPI#801; sin ella, la 1) y una contrapartida a la caja
    /// por empresa con lo cobrado en ella.
    /// </summary>
    public static class ConstructorApuntesCobroDeuda
    {
        internal const string DOCUMENTO_A_CUENTA = "A CUENTA";

        public static ApuntesCobroDeuda Construir(string cliente, string contacto, IList<EfectoCobroReparto> efectos, decimal importe,
            DateTime fecha, CajaUsuarioCobro caja, string usuario, DateTime ahora, string empresaACuenta = null)
        {
            var resultado = new ApuntesCobroDeuda();
            List<EfectoCobroReparto> deudas = (efectos ?? new List<EfectoCobroReparto>()).ToList();
            decimal restante = Math.Round(importe, 2, MidpointRounding.AwayFromZero);
            string aQuien = string.IsNullOrWhiteSpace(caja.UsuarioSinDominio) ? string.Empty : $" a {caja.UsuarioSinDominio}";
            var usadas = new List<EfectoCobroReparto>();

            // OrderBy es estable: dentro de cada grupo, el orden en que se eligieron
            foreach (EfectoCobroReparto deuda in deudas.OrderBy(d => d.ImportePendiente < 0 ? 0 : 1))
            {
                decimal importeApunte;
                string aCuenta = restante < deuda.ImportePendiente ? " a cta." : string.Empty;
                if (deuda.ImportePendiente >= restante)
                {
                    importeApunte = restante;
                    restante = 0;
                }
                else
                {
                    importeApunte = deuda.ImportePendiente;
                    restante -= deuda.ImportePendiente;
                }
                string pagoODevolucion = importeApunte > 0 ? "S/Pago" : "Devolución";
                resultado.Lineas.Add(new PreContabilidad
                {
                    Empresa = deuda.Empresa,
                    TipoApunte = Constantes.ExtractosCliente.TiposApunte.PAGO,
                    TipoCuenta = Constantes.Contabilidad.TiposCuenta.CLIENTE,
                    Nº_Cuenta = deuda.Cliente,
                    Contacto = deuda.Contacto,
                    Concepto = ConAQuien($"{pagoODevolucion} {NombreTipo(deuda)} {deuda.Documento}/{deuda.Efecto}{aCuenta}", aQuien),
                    Debe = importeApunte < 0 ? -importeApunte : 0,
                    Haber = importeApunte > 0 ? importeApunte : 0,
                    Fecha = fecha,
                    FechaVto = deuda.Vencimiento,
                    Nº_Documento = deuda.Documento,
                    Efecto = deuda.Efecto,
                    Asiento = 1,
                    Diario = caja.Diario,
                    Delegación = caja.Delegacion,
                    FormaVenta = deuda.FormaVenta,
                    FormaPago = Constantes.FormasPago.EFECTIVO,
                    Ruta = deuda.Ruta,
                    Origen = Constantes.Empresas.EMPRESA_POR_DEFECTO,
                    Liquidado = deuda.Id,
                    Vendedor = deuda.Vendedor,
                    Usuario = usuario,
                    Fecha_Modificación = ahora
                });
                usadas.Add(deuda);
                if (restante <= 0)
                {
                    break;
                }
            }
            resultado.EfectosLiquidados = usadas.Count;
            resultado.ImporteACuenta = restante;

            if (restante != 0)
            {
                resultado.Lineas.Add(new PreContabilidad
                {
                    // NestoAPI#801: recortada, para que entre en la contrapartida a la caja de SU empresa (se agrupa por Empresa)
                    Empresa = string.IsNullOrWhiteSpace(empresaACuenta) ? Constantes.Empresas.EMPRESA_POR_DEFECTO : empresaACuenta.Trim(),
                    TipoApunte = Constantes.ExtractosCliente.TiposApunte.PAGO,
                    TipoCuenta = Constantes.Contabilidad.TiposCuenta.CLIENTE,
                    Nº_Cuenta = cliente,
                    Contacto = contacto,
                    Concepto = ConAQuien("S/Pago a cuenta", aQuien),
                    Debe = restante < 0 ? -restante : 0,
                    Haber = restante > 0 ? restante : 0,
                    Fecha = fecha,
                    FechaVto = fecha,
                    Nº_Documento = DOCUMENTO_A_CUENTA,
                    Asiento = 1,
                    Diario = caja.Diario,
                    Delegación = caja.Delegacion,
                    FormaVenta = caja.FormaVenta,
                    FormaPago = Constantes.FormasPago.EFECTIVO,
                    Origen = Constantes.Empresas.EMPRESA_POR_DEFECTO,
                    Usuario = usuario,
                    Fecha_Modificación = ahora
                });
            }

            // Nesto#514: una contrapartida por empresa, cada una por lo cobrado EN ESA empresa
            foreach (string empresa in resultado.Lineas.Select(l => l.Empresa).Distinct().ToList())
            {
                decimal importeEmpresa = resultado.Lineas.Where(l => l.Empresa == empresa).Sum(l => l.Haber - l.Debe);
                List<EfectoCobroReparto> deudasEmpresa = usadas.Where(d => d.Empresa == empresa).ToList();
                EfectoCobroReparto mayor = deudasEmpresa.OrderByDescending(d => d.Importe).FirstOrDefault();
                string pagoODevolucion = importeEmpresa > 0 ? "Pago" : "Devolución";
                var contrapartida = new PreContabilidad
                {
                    Empresa = empresa,
                    TipoApunte = Constantes.ExtractosCliente.TiposApunte.PAGO,
                    TipoCuenta = Constantes.Contabilidad.TiposCuenta.CUENTA_CONTABLE,
                    Nº_Cuenta = caja.Caja,
                    Debe = importeEmpresa > 0 ? importeEmpresa : 0,
                    Haber = importeEmpresa < 0 ? -importeEmpresa : 0,
                    Fecha = fecha,
                    Asiento = 1,
                    Diario = caja.Diario,
                    FormaPago = Constantes.FormasPago.EFECTIVO,
                    Origen = Constantes.Empresas.EMPRESA_POR_DEFECTO,
                    Usuario = usuario,
                    Fecha_Modificación = ahora
                };
                if (mayor != null)
                {
                    string coletilla = string.Empty;
                    if (mayor.ImportePendiente < importeEmpresa || deudasEmpresa.Count > 1)
                    {
                        coletilla = " y otros";
                    }
                    else if (mayor.ImportePendiente > importeEmpresa)
                    {
                        coletilla = " a cta.";
                    }
                    // Carlos 09/11/26: también aquí «a Miguel» (antes solo lo llevaban los apuntes del cliente)
                    contrapartida.Concepto = ConAQuien($"{pagoODevolucion} c/{mayor.Cliente}/{mayor.Contacto} {NombreTipo(mayor)} {mayor.Documento}/{mayor.Efecto}{coletilla}", aQuien);
                    contrapartida.FechaVto = mayor.Vencimiento;
                    contrapartida.Nº_Documento = mayor.Documento;
                    contrapartida.Delegación = mayor.Delegacion;
                    contrapartida.FormaVenta = mayor.FormaVenta;
                }
                else
                {
                    contrapartida.Concepto = ConAQuien($"{pagoODevolucion} c/{cliente}/{contacto} a cuenta", aQuien);
                    contrapartida.FechaVto = fecha;
                    contrapartida.Nº_Documento = DOCUMENTO_A_CUENTA;
                    contrapartida.Delegación = caja.Delegacion;
                    contrapartida.FormaVenta = caja.FormaVenta;
                }
                resultado.Lineas.Add(contrapartida);
            }

            foreach (PreContabilidad linea in resultado.Lineas.Where(l => l.Concepto != null && l.Concepto.Length > 50))
            {
                linea.Concepto = linea.Concepto.Substring(0, 50);
            }
            return resultado;
        }

        internal const int MAXIMO_CONCEPTO = 50;

        /// <summary>
        /// El concepto con «a Miguel» al final, en los 50 de la columna: si no cabe, se recorta lo de delante y el nombre del
        /// repartidor se queda entero (lo que más importa al cuadrar su caja). Nunca pasa de 50.
        /// </summary>
        internal static string ConAQuien(string concepto, string aQuien)
        {
            string texto = (concepto ?? string.Empty) + (aQuien ?? string.Empty);
            if (texto.Length <= MAXIMO_CONCEPTO)
            {
                return texto;
            }
            if (string.IsNullOrEmpty(aQuien) || aQuien.Length >= MAXIMO_CONCEPTO)
            {
                return texto.Substring(0, MAXIMO_CONCEPTO);
            }
            return concepto.Substring(0, MAXIMO_CONCEPTO - aQuien.Length).TrimEnd() + aQuien;
        }

        private static string NombreTipo(EfectoCobroReparto deuda)
            => deuda.TipoApunte?.Trim() == Constantes.ExtractosCliente.TiposApunte.IMPAGADO ? "Impagado" : "Factura";
    }

    /// <summary>Un cobro del reparto ya registrado (de <c>Modificaciones</c>, Tabla «CobroReparto»).</summary>
    public class CobroRecienteReparto
    {
        public Guid Clave { get; set; }
        public string Cliente { get; set; }
        public decimal Importe { get; set; }
        public DateTime Fecha { get; set; }
        public string Usuario { get; set; }
    }

    /// <summary>Los cobros del reparto de un cliente desde una hora (para no cobrar dos veces lo mismo).</summary>
    public interface ILectorCobrosRecientesReparto
    {
        Task<List<CobroRecienteReparto>> LeerCobrosDelCliente(string cliente, DateTime desde);
    }

    /// <summary>
    /// LA REGLA (pura) de los cobros que hay que confirmar antes de contabilizarlos (caso del 20/11/26: el cliente 9251 recibió dos
    /// cobros en un minuto y el segundo quedó entero a cuenta). Sin <c>Confirmar</c>: (1) el cliente ya tiene un cobro del reparto
    /// en los últimos <see cref="MINUTOS_REPETIDO"/> minutos con OTRA clave → COBRO_REPETIDO; (2) el cobro no liquida ningún efecto
    /// (iría entero a cuenta) → COBRO_TODO_A_CUENTA. El reintento con la MISMA clave nunca llega aquí (devuelve lo de antes).
    /// </summary>
    public static class ReglaCobroRepetidoReparto
    {
        public const int MINUTOS_REPETIDO = 30;
        public const string CODIGO_REPETIDO = "COBRO_REPETIDO";
        public const string CODIGO_TODO_A_CUENTA = "COBRO_TODO_A_CUENTA";
        public const string MENSAJE_TODO_A_CUENTA = "Este cobro no corresponde a ninguna deuda del cliente: quedaría entero a cuenta. " +
            "Confírmelo si es correcto.";

        /// <summary>El cobro reciente que frena (el más reciente del cliente, en la ventana, con otra clave), o null.</summary>
        public static CobroRecienteReparto CobroQueFrena(IEnumerable<CobroRecienteReparto> cobros, string cliente, Guid clave, DateTime ahora)
        {
            string buscado = cliente?.Trim();
            DateTime desde = ahora.AddMinutes(-MINUTOS_REPETIDO);
            return (cobros ?? Enumerable.Empty<CobroRecienteReparto>())
                .Where(c => c != null && c.Clave != clave && c.Fecha >= desde
                    && string.Equals(c.Cliente?.Trim(), buscado, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(c => c.Fecha)
                .FirstOrDefault();
        }

        /// <summary>«Ya ha cobrado 84,80 € a este cliente a las 12:31. Si es otro cobro distinto, confírmelo.» (o «Miguel ya ha cobrado…»).</summary>
        public static string MensajeRepetido(CobroRecienteReparto cobro, string usuario)
        {
            string importe = cobro.Importe.ToString("N2", CultureInfo.GetCultureInfo("es-ES"));
            string hora = cobro.Fecha.ToString("HH:mm", CultureInfo.InvariantCulture);
            string quien = SinDominio(cobro.Usuario);
            bool esElMismo = string.IsNullOrEmpty(quien) || string.Equals(quien, SinDominio(usuario), StringComparison.OrdinalIgnoreCase);
            string sujeto = esElMismo ? "Ya ha cobrado" : $"{quien} ya ha cobrado";
            return $"{sujeto} {importe} € a este cliente a las {hora}. Si es otro cobro distinto, confírmelo.";
        }

        /// <summary>Sin efectos liquidados el cobro va entero a cuenta.</summary>
        public static bool VaEnteroACuenta(int efectosLiquidados) => efectosLiquidados <= 0;

        private static string SinDominio(string usuario)
            => string.IsNullOrWhiteSpace(usuario) ? null : usuario.Substring(usuario.IndexOf('\\') + 1).Trim();
    }

    /// <summary>Lo que el cobro necesita de la base de datos (fuera de los tests).</summary>
    public interface IRepositorioCobrosReparto
    {
        /// <summary>El cobro ya registrado con esa clave, o null.</summary>
        Task<ResultadoCobroDeudaDTO> LeerPorClave(Guid clave);
        /// <summary>Esos efectos de ExtractoCliente (los que no existen no vienen).</summary>
        Task<List<EfectoCobroReparto>> LeerEfectos(IReadOnlyCollection<int> ids);
        /// <summary>
        /// NestoAPI#801: la empresa de la última factura pendiente del cliente (ExtractoCliente con ImportePdte distinto de 0, la más
        /// reciente por Fecha y Nº Orden), o null si no tiene nada pendiente. Para lo «a cuenta» de un cobro sin efectos marcados.
        /// </summary>
        Task<string> LeerEmpresaUltimaPendiente(string cliente);
        /// <summary>
        /// En UNA transacción: las líneas a PreContabilidad, el diario contabilizado (prdContabilizar, por empresa) y la marca de la
        /// clave. Devuelve el asiento (el de la empresa 1 si hay varias).
        /// </summary>
        /// <exception cref="ClaveIdempotenciaRepetidaException">Otra petición ya registró esa clave.</exception>
        Task<int> Registrar(Guid clave, string usuario, List<PreContabilidad> lineas, ResultadoCobroDeudaDTO resultado);
    }

    public class ServicioCobrosReparto
    {
        public const string MENSAJE_SIN_CAJA = "No tiene caja asignada (parámetro CajaDefecto): pida a Administración que se la ponga " +
            "para poder cobrar.";
        internal const string PARAMETRO_DIARIO = "DiarioCaja";
        internal const string PARAMETRO_DELEGACION = "DelegaciónDefecto";
        internal const string PARAMETRO_FORMA_VENTA = "FormaVentaDefecto";

        private readonly IRepositorioCobrosReparto repositorio;
        private readonly ILectorParametrosUsuario parametros;
        private readonly Func<DateTime> ahora;

        /// <summary>
        /// NestoAPI#844: con dinero de días anteriores en la caja, no se cobra (409 CAJA_SIN_CERRAR; Ariadna guarda el cobro y lo
        /// sube al cerrar). Null: no se mira. Lo pone el controlador SOLO en POST Cobros: el cobro de una nota de cobro va dentro de
        /// la entrega y rechazarlo perdería la entrega firmada.
        /// </summary>
        internal ControlCajaReparto ControlCaja { get; set; }

        /// <summary>
        /// Caso del 20/11/26: los cobros repetidos o enteros a cuenta se confirman (<see cref="ReglaCobroRepetidoReparto"/>). Null: no
        /// se mira. Como <see cref="ControlCaja"/>, lo pone el controlador SOLO en POST Cobros (la nota de cobro va dentro de la entrega).
        /// </summary>
        internal ILectorCobrosRecientesReparto CobrosRecientes { get; set; }

        public ServicioCobrosReparto(IRepositorioCobrosReparto repositorio, ILectorParametrosUsuario parametros = null, Func<DateTime> ahora = null)
        {
            this.repositorio = repositorio ?? throw new ArgumentNullException(nameof(repositorio));
            this.parametros = parametros ?? new LectorParametrosUsuario();
            this.ahora = ahora ?? (() => DateTime.Now);
        }

        public async Task<ResultadoReparto<ResultadoCobroDeudaDTO>> Cobrar(CobroDeudaRepartoDTO peticion, string usuario)
        {
            if (peticion == null || string.IsNullOrWhiteSpace(peticion.Cliente))
            {
                return Invalido("Indique el cliente al que cobra.");
            }
            if (peticion.ClaveIdempotencia == Guid.Empty)
            {
                return Invalido("Falta la clave de idempotencia del cobro.");
            }
            decimal importe = Math.Round(peticion.Importe, 2, MidpointRounding.AwayFromZero);
            if (importe <= 0)
            {
                return Invalido("El importe cobrado tiene que ser mayor que cero.");
            }

            ResultadoCobroDeudaDTO yaCobrado = await repositorio.LeerPorClave(peticion.ClaveIdempotencia).ConfigureAwait(false);
            if (yaCobrado != null)
            {
                return ResultadoReparto<ResultadoCobroDeudaDTO>.Bien(yaCobrado);
            }
            if (ControlCaja != null && await ControlCaja.MotivoParaNoEmpezar(usuario, peticion.FechaHora).ConfigureAwait(false) is string cajaSinCerrar)
            {
                return ReglaCajaSinCerrar.Conflicto<ResultadoCobroDeudaDTO>(cajaSinCerrar);
            }

            string sinDominio = string.IsNullOrWhiteSpace(usuario) ? null : usuario.Substring(usuario.IndexOf('\\') + 1).Trim();
            string empresa = Constantes.Empresas.EMPRESA_POR_DEFECTO;
            // La caja, SOLO de su fila (la de «(defecto)» sería la caja de otro), como los reembolsos al entregar
            string cuentaCaja = sinDominio == null ? null : parametros.LeerParametroSinDefecto(empresa, sinDominio, ServicioRepartoPropio.PARAMETRO_CAJA)?.Trim();
            if (string.IsNullOrEmpty(cuentaCaja))
            {
                return Invalido(MENSAJE_SIN_CAJA);
            }
            var caja = new CajaUsuarioCobro
            {
                Caja = cuentaCaja,
                Diario = parametros.LeerParametro(empresa, sinDominio, PARAMETRO_DIARIO)?.Trim(),
                Delegacion = parametros.LeerParametro(empresa, sinDominio, PARAMETRO_DELEGACION)?.Trim(),
                FormaVenta = parametros.LeerParametro(empresa, sinDominio, PARAMETRO_FORMA_VENTA)?.Trim(),
                UsuarioSinDominio = sinDominio
            };
            if (string.IsNullOrEmpty(caja.Diario))
            {
                return Invalido("No tiene diario de caja (parámetro DiarioCaja): pida a Administración que se lo ponga para poder cobrar.");
            }

            string cliente = peticion.Cliente.Trim();
            List<int> ids = (peticion.Efectos ?? new List<int>()).Where(i => i > 0).Distinct().ToList();
            List<EfectoCobroReparto> leidos = ids.Count == 0 ? new List<EfectoCobroReparto>()
                : await repositorio.LeerEfectos(ids).ConfigureAwait(false) ?? new List<EfectoCobroReparto>();
            EfectoCobroReparto deOtro = leidos.FirstOrDefault(e => !string.Equals(e.Cliente?.Trim(), cliente, StringComparison.OrdinalIgnoreCase));
            if (deOtro != null)
            {
                return Invalido($"El efecto {deOtro.Documento?.Trim()}/{deOtro.Efecto?.Trim()} es del cliente {deOtro.Cliente?.Trim()}, no del {cliente}.");
            }
            // Lo que ya no está pendiente (lo cobró otro mientras este cobro esperaba en la cola) no falla: el dinero está en la
            // caja, así que lo que le tocaba queda a cuenta.
            var pendientes = new List<EfectoCobroReparto>();
            var yaNoPendientes = new List<int>();
            foreach (int id in ids)
            {
                EfectoCobroReparto efecto = leidos.FirstOrDefault(e => e.Id == id);
                if (efecto == null || efecto.ImportePendiente == 0
                    || efecto.Estado?.Trim() == Constantes.ExtractosCliente.Estados.DEUDA_VENCIDA)
                {
                    yaNoPendientes.Add(id);
                }
                else
                {
                    pendientes.Add(Limpio(efecto));
                }
            }

            string contacto = !string.IsNullOrWhiteSpace(peticion.Contacto) ? peticion.Contacto.Trim()
                : pendientes.FirstOrDefault()?.Contacto ?? leidos.FirstOrDefault()?.Contacto?.Trim() ?? "0";
            DateTime hoy = ahora();
            DateTime fecha = (peticion.FechaHora.HasValue && peticion.FechaHora.Value.Date <= hoy.Date ? peticion.FechaHora.Value : hoy).Date;

            // NestoAPI#801 (Carlos 04/11/26): lo «a cuenta», a la empresa de los efectos marcados (si son de una sola); sin marcar, a la
            // de la última factura pendiente del cliente; sin nada, a la 1.
            string empresaUltimaPendiente = leidos.Count == 0
                ? await repositorio.LeerEmpresaUltimaPendiente(cliente).ConfigureAwait(false)
                : null;
            string empresaACuenta = EmpresaDelCobroReparto.DeACuenta(leidos.Select(e => e.Empresa), empresaUltimaPendiente);
            ApuntesCobroDeuda apuntes = ConstructorApuntesCobroDeuda.Construir(cliente, contacto, pendientes, importe, fecha, caja, usuario, hoy,
                empresaACuenta);
            var resultado = new ResultadoCobroDeudaDTO
            {
                Importe = importe,
                ImporteACuenta = apuntes.ImporteACuenta,
                Efectos = apuntes.EfectosLiquidados,
                Caja = cuentaCaja,
                Aviso = yaNoPendientes.Count == 0 ? null
                    : (yaNoPendientes.Count == 1 ? "Un efecto ya no estaba pendiente" : $"{yaNoPendientes.Count} efectos ya no estaban pendientes")
                      + ": lo que les tocaba queda a cuenta del cliente."
            };
            if (CobrosRecientes != null && !peticion.Confirmar)
            {
                ResultadoReparto<ResultadoCobroDeudaDTO> porConfirmar = await PorConfirmar(peticion, cliente, usuario, hoy, apuntes).ConfigureAwait(false);
                if (porConfirmar != null)
                {
                    return porConfirmar;
                }
            }
            // NestoAPI#914: con Confirmar, ¿es que se habría frenado (el repartidor confirma tras el 409)? Solo para la señal de calidad:
            // si mirarlo falla, no se apunta y el cobro sigue igual.
            ResultadoReparto<ResultadoCobroDeudaDTO> confirmado = null;
            if (CobrosRecientes != null && peticion.Confirmar)
            {
                try
                {
                    confirmado = await PorConfirmar(peticion, cliente, usuario, hoy, apuntes).ConfigureAwait(false);
                }
                catch (Exception)
                {
                    confirmado = null;
                }
            }
            try
            {
                AuditoriaCobroDeuda auditoria = AuditoriaCobroDeuda.De(resultado, usuario, cliente, contacto, pendientes, yaNoPendientes);
                resultado.Asiento = await repositorio.Registrar(peticion.ClaveIdempotencia, usuario, apuntes.Lineas, auditoria).ConfigureAwait(false);
            }
            catch (ClaveIdempotenciaRepetidaException)
            {
                // Dos peticiones con la misma clave a la vez: la otra ganó; se devuelve lo suyo
                ResultadoCobroDeudaDTO otra = await repositorio.LeerPorClave(peticion.ClaveIdempotencia).ConfigureAwait(false);
                return otra != null ? ResultadoReparto<ResultadoCobroDeudaDTO>.Bien(otra)
                    : ResultadoReparto<ResultadoCobroDeudaDTO>.Mal(TipoResultadoReparto.Conflicto, "Este cobro ya se está registrando.");
            }
            catch (NestoBusinessException ex)
            {
                return Invalido(ex.Message);
            }
            if (resultado.Asiento <= 0)
            {
                return Invalido("No se ha podido contabilizar el cobro.");
            }
            if (confirmado != null)
            {
                ApuntarConfirmado(confirmado.Codigo, usuario, cliente, contacto, resultado);
            }
            return ResultadoReparto<ResultadoCobroDeudaDTO>.Bien(resultado);
        }

        /// <summary>
        /// NestoAPI#914: el repartidor confirmó un cobro repetido o «todo a cuenta» y se ha contabilizado. Importe: el cobro entero si es
        /// repetido; lo que va a cuenta si no liquida nada. Nunca lanza (RegistroCalidad tampoco).
        /// </summary>
        internal static void ApuntarConfirmado(string codigo, string usuario, string cliente, string contacto, ResultadoCobroDeudaDTO resultado)
        {
            try
            {
                bool repetido = codigo == ReglaCobroRepetidoReparto.CODIGO_REPETIDO;
                Calidad.RegistroCalidad.Apuntar(Calidad.TiposEventoCalidad.COBRO_REPETIDO_CONFIRMADO, usuario, null, null, cliente, contacto,
                    $"Asiento {resultado.Asiento}", detalle: new { Motivo = codigo },
                    importe: repetido ? resultado.Importe : resultado.ImporteACuenta);
            }
            catch (Exception)
            {
                // La señal de calidad nunca cambia el cobro
            }
        }

        private async Task<ResultadoReparto<ResultadoCobroDeudaDTO>> PorConfirmar(CobroDeudaRepartoDTO peticion, string cliente, string usuario,
            DateTime hoy, ApuntesCobroDeuda apuntes)
        {
            List<CobroRecienteReparto> recientes = await CobrosRecientes
                .LeerCobrosDelCliente(cliente, hoy.AddMinutes(-ReglaCobroRepetidoReparto.MINUTOS_REPETIDO)).ConfigureAwait(false);
            CobroRecienteReparto anterior = ReglaCobroRepetidoReparto.CobroQueFrena(recientes, cliente, peticion.ClaveIdempotencia, hoy);
            if (anterior != null)
            {
                return new ResultadoReparto<ResultadoCobroDeudaDTO>
                {
                    Tipo = TipoResultadoReparto.Conflicto,
                    Mensaje = ReglaCobroRepetidoReparto.MensajeRepetido(anterior, usuario),
                    Codigo = ReglaCobroRepetidoReparto.CODIGO_REPETIDO,
                    Detalles = new { anterior.Importe, anterior.Fecha, anterior.Usuario }
                };
            }
            if (ReglaCobroRepetidoReparto.VaEnteroACuenta(apuntes.EfectosLiquidados))
            {
                return new ResultadoReparto<ResultadoCobroDeudaDTO>
                {
                    Tipo = TipoResultadoReparto.Conflicto,
                    Mensaje = ReglaCobroRepetidoReparto.MENSAJE_TODO_A_CUENTA,
                    Codigo = ReglaCobroRepetidoReparto.CODIGO_TODO_A_CUENTA,
                    Detalles = new { Importe = apuntes.ImporteACuenta }
                };
            }
            return null;
        }

        private static EfectoCobroReparto Limpio(EfectoCobroReparto e) => new EfectoCobroReparto
        {
            Id = e.Id,
            Empresa = e.Empresa?.Trim(),
            Cliente = e.Cliente?.Trim(),
            Contacto = e.Contacto?.Trim(),
            TipoApunte = e.TipoApunte?.Trim(),
            Documento = e.Documento?.Trim(),
            Efecto = e.Efecto?.Trim(),
            Importe = e.Importe,
            ImportePendiente = e.ImportePendiente,
            Vencimiento = e.Vencimiento,
            Delegacion = e.Delegacion?.Trim(),
            FormaVenta = e.FormaVenta?.Trim(),
            Ruta = e.Ruta?.Trim(),
            Vendedor = e.Vendedor?.Trim(),
            Estado = e.Estado?.Trim()
        };

        private static ResultadoReparto<ResultadoCobroDeudaDTO> Invalido(string mensaje)
            => ResultadoReparto<ResultadoCobroDeudaDTO>.Mal(TipoResultadoReparto.Invalido, mensaje);
    }

    /// <summary>
    /// La clave del cobro se apunta en <c>Modificaciones</c> (Tabla «CobroReparto», Anterior = la clave, Nuevo = el resultado en
    /// JSON) en la misma transacción que el asiento: sin script de BD. Un <c>sp_getapplock</c> por clave evita que dos reintentos a
    /// la vez contabilicen dos veces.
    /// </summary>
    public class RepositorioCobrosReparto : IRepositorioCobrosReparto, ILectorCobrosRecientesReparto
    {
        internal const string TABLA_MODIFICACIONES = "CobroReparto";

        private readonly NVEntities db;
        private readonly IContabilidadService contabilidad;

        public RepositorioCobrosReparto(NVEntities db, IContabilidadService contabilidad = null)
        {
            this.db = db ?? throw new ArgumentNullException(nameof(db));
            this.contabilidad = contabilidad ?? new ContabilidadService();
        }

        public async Task<ResultadoCobroDeudaDTO> LeerPorClave(Guid clave)
        {
            string texto = clave.ToString("D", CultureInfo.InvariantCulture);
            string nuevo = (await db.Modificaciones
                .Where(m => m.Tabla == TABLA_MODIFICACIONES && m.Anterior == texto)
                .Select(m => m.Nuevo)
                .ToListAsync().ConfigureAwait(false)).FirstOrDefault();
            return nuevo == null ? null : JsonConvert.DeserializeObject<ResultadoCobroDeudaDTO>(nuevo);
        }

        /// <summary>
        /// Los cobros del reparto desde esa hora cuyo JSON (<see cref="AuditoriaCobroDeuda"/>) nombra al cliente. La regla vuelve a
        /// comprobar el cliente en memoria. Un JSON ilegible se salta.
        /// </summary>
        public async Task<List<CobroRecienteReparto>> LeerCobrosDelCliente(string cliente, DateTime desde)
        {
            string buscado = cliente?.Trim();
            if (string.IsNullOrEmpty(buscado))
            {
                return new List<CobroRecienteReparto>();
            }
            string marca = "\"Cliente\":" + JsonConvert.SerializeObject(buscado);
            var filas = await db.Modificaciones
                .Where(m => m.Tabla == TABLA_MODIFICACIONES && m.Fecha >= desde && m.Nuevo.Contains(marca))
                .Select(m => new { m.Anterior, m.Nuevo, m.Fecha, m.Usuario })
                .ToListAsync().ConfigureAwait(false);
            var cobros = new List<CobroRecienteReparto>();
            foreach (var fila in filas)
            {
                AuditoriaCobroDeuda auditoria;
                try
                {
                    auditoria = JsonConvert.DeserializeObject<AuditoriaCobroDeuda>(fila.Nuevo);
                }
                catch (JsonException)
                {
                    continue;
                }
                if (auditoria == null || !Guid.TryParse(fila.Anterior?.Trim(), out Guid clave))
                {
                    continue;
                }
                cobros.Add(new CobroRecienteReparto
                {
                    Clave = clave,
                    Cliente = auditoria.Cliente,
                    Importe = auditoria.Importe,
                    Fecha = fila.Fecha,
                    Usuario = auditoria.Usuario ?? fila.Usuario
                });
            }
            return cobros;
        }

        public Task<List<EfectoCobroReparto>> LeerEfectos(IReadOnlyCollection<int> ids)
        {
            List<int> lista = ids.ToList();
            return db.ExtractosCliente
                .Where(e => lista.Contains(e.Nº_Orden))
                .Select(e => new EfectoCobroReparto
                {
                    Id = e.Nº_Orden,
                    Empresa = e.Empresa,
                    Cliente = e.Número,
                    Contacto = e.Contacto,
                    TipoApunte = e.TipoApunte,
                    Documento = e.Nº_Documento,
                    Efecto = e.Efecto,
                    Importe = e.Importe,
                    ImportePendiente = e.ImportePdte,
                    Vencimiento = e.FechaVto ?? e.Fecha,
                    Delegacion = e.Delegación,
                    FormaVenta = e.FormaVenta,
                    Ruta = e.Ruta,
                    Vendedor = e.Vendedor,
                    Estado = e.Estado
                })
                .ToListAsync();
        }

        public async Task<string> LeerEmpresaUltimaPendiente(string cliente)
        {
            // Carlos 11/12/26: solo la 1 o la 3 (EmpresasDeLaDeuda): lo pendiente en otra empresa (la 4) no decide adónde va lo «a cuenta».
            string[] empresas = ExtractosCliente.EmpresasDeLaDeuda.Todas;
            string empresa = (await db.ExtractosCliente
                .Where(e => e.Número == cliente && e.ImportePdte != 0 && empresas.Contains(e.Empresa))
                .OrderByDescending(e => e.Fecha)
                .ThenByDescending(e => e.Nº_Orden)
                .Select(e => e.Empresa)
                .Take(1)
                .ToListAsync().ConfigureAwait(false)).FirstOrDefault();
            return string.IsNullOrWhiteSpace(empresa) ? null : empresa.Trim();
        }

        /// <summary>El JSON de <c>Modificaciones.Nuevo</c>: el resultado con la auditoría si llega (y siempre el usuario).</summary>
        internal static string TextoNuevo(ResultadoCobroDeudaDTO resultado)
            => JsonConvert.SerializeObject(resultado);

        public async Task<int> Registrar(Guid clave, string usuario, List<PreContabilidad> lineas, ResultadoCobroDeudaDTO resultado)
        {
            if (!(resultado is AuditoriaCobroDeuda))
            {
                resultado = AuditoriaCobroDeuda.De(resultado, usuario, null, null, null, null);
            }
            string texto = clave.ToString("D", CultureInfo.InvariantCulture);
            db.Database.CommandTimeout = 120;
            using (DbContextTransaction transaccion = db.Database.BeginTransaction())
            {
                try
                {
                    var bloqueo = new SqlParameter("@r", SqlDbType.Int) { Direction = ParameterDirection.Output };
                    _ = await db.Database.ExecuteSqlCommandAsync(
                        "EXEC @r = sp_getapplock @Resource = @recurso, @LockMode = 'Exclusive', @LockOwner = 'Transaction', @LockTimeout = 30000",
                        bloqueo, new SqlParameter("@recurso", SqlDbType.NVarChar, 255) { Value = TABLA_MODIFICACIONES + ":" + texto }).ConfigureAwait(false);
                    if (bloqueo.Value is int r && r < 0)
                    {
                        throw new ClaveIdempotenciaRepetidaException(null);
                    }
                    bool existe = await db.Modificaciones.AnyAsync(m => m.Tabla == TABLA_MODIFICACIONES && m.Anterior == texto).ConfigureAwait(false);
                    if (existe)
                    {
                        throw new ClaveIdempotenciaRepetidaException(null);
                    }

                    _ = await contabilidad.CrearLineas(db, lineas).ConfigureAwait(false);
                    // Nesto#561: el mismo núcleo que el cobro de la caja (un prdContabilizar por empresa)
                    int asiento = await ContabilidadService.ContabilizarPorEmpresaYDiario(lineas,
                        (empresa, diario) => contabilidad.ContabilizarDiario(db, empresa, diario, usuario)).ConfigureAwait(false);
                    if (asiento <= 0)
                    {
                        throw new NestoBusinessException("No se ha podido contabilizar el cobro.");
                    }
                    resultado.Asiento = asiento;

                    _ = db.Modificaciones.Add(new Modificacion
                    {
                        Tabla = TABLA_MODIFICACIONES,
                        Anterior = texto,
                        Nuevo = TextoNuevo(resultado),
                        // Computed en el EDMX: EF no lo graba (lo pone la BD). El usuario va en Nuevo (AuditoriaCobroDeuda).
                        Usuario = usuario != null && usuario.Length > 50 ? usuario.Substring(0, 50) : usuario,
                        Fecha = DateTime.Now
                    });
                    _ = await db.SaveChangesAsync().ConfigureAwait(false);
                    transaccion.Commit();
                    return asiento;
                }
                catch (Exception)
                {
                    transaccion.RollbackSeguro();
                    throw;
                }
            }
        }
    }
}
