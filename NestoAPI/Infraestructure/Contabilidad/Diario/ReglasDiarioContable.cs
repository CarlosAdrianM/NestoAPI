using NestoAPI.Infraestructure.Exceptions;
using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Text;

namespace NestoAPI.Infraestructure.Contabilidad.Diario
{
    public class FichaCuentaDiario
    {
        public string Empresa { get; set; }
        public string Cuenta { get; set; }
        /// <summary>Null en las cuentas contables.</summary>
        public string Contacto { get; set; }
        public string Nombre { get; set; }
        public int Estado { get; set; }
        public bool Principal { get; set; }
        public bool Bloqueada { get; set; }
        public bool SoloAutomatico { get; set; }
    }

    /// <summary>Lo que hace falta leer para validar un diario.</summary>
    public class FichasDiario
    {
        public int LongitudCuenta { get; set; } = 8;
        public List<FichaCuentaDiario> Cuentas { get; set; } = new List<FichaCuentaDiario>();
        public List<FichaCuentaDiario> Clientes { get; set; } = new List<FichaCuentaDiario>();
        public List<FichaCuentaDiario> Proveedores { get; set; } = new List<FichaCuentaDiario>();
        public HashSet<string> FormasPago { get; set; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Nesto#669: las reglas (puras) de la ventana «Diario». Adelantan, con la línea y de usted, lo que prdContabilizar rechaza a mitad de
    /// camino. El procedimiento las vuelve a comprobar (y además las fechas permitidas del usuario y el centro de coste anulado).
    /// </summary>
    public static class ReglasDiarioContable
    {
        /// <summary>−53690 en SQL Server: la fecha que prdContabilizar deja en los diarios predefinidos (la columna no admite nulos).</summary>
        public static readonly DateTime SIN_FECHA = new DateTime(1753, 1, 1);

        public const string CODIGO_CAMBIADO = "DIARIO_CAMBIADO";
        public const string CODIGO_ERRORES = "DIARIO_CON_ERRORES";
        public const string CODIGO_SIN_LINEAS = "DIARIO_SIN_LINEAS";
        public const string CODIGO_LINEA_CAMBIADA = "LINEA_DIARIO_CAMBIADA";
        public const string CODIGO_LINEA_NO_EXISTE = "LINEA_DIARIO_NO_EXISTE";
        public const string CODIGO_LINEA_NO_VALIDA = "LINEA_DIARIO_NO_VALIDA";
        public const string CODIGO_DIARIO_NO_EXISTE = "DIARIO_NO_EXISTE";
        public const string CODIGO_OCUPADO = "DIARIO_OCUPADO";

        private const string CUENTA = Constantes.Contabilidad.TiposCuenta.CUENTA_CONTABLE;
        private const string CLIENTE = Constantes.Contabilidad.TiposCuenta.CLIENTE;
        private const string PROVEEDOR = Constantes.Contabilidad.TiposCuenta.PROVEEDOR;
        private static readonly CultureInfo ESPANOL = new CultureInfo("es-ES");

        public static DateTime? FechaParaMostrar(DateTime fecha) => fecha.Date <= SIN_FECHA ? (DateTime?)null : fecha;
        public static DateTime FechaParaGuardar(DateTime? fecha) => fecha?.Date ?? SIN_FECHA;

        public static NestoBusinessException Error(HttpStatusCode estado, string codigo, string mensaje, string empresa = null)
            => new NestoBusinessException(mensaje, new ErrorContext { ErrorCode = codigo, Empresa = empresa?.Trim() }) { StatusCode = estado };

        // ---------------------------------------------------------------- guardar una línea

        /// <summary>El motivo por el que la línea no se puede guardar, o null. La deja recortada, sin blancos y con dos decimales.</summary>
        public static string PrepararParaGuardar(LineaDiarioDTO linea)
        {
            if (linea == null)
            {
                return "No ha llegado la línea del diario.";
            }
            Limpiar(linea);
            if (linea.TipoCuenta != CUENTA && linea.TipoCuenta != CLIENTE && linea.TipoCuenta != PROVEEDOR)
            {
                return "El tipo de cuenta tiene que ser 1 (cuenta contable), 2 (cliente) o 3 (proveedor).";
            }
            if (linea.Cuenta == null)
            {
                return "Indique la cuenta de la línea.";
            }
            if (linea.Debe != 0 && linea.Haber != 0)
            {
                return "Una línea no puede llevar importe en el debe y en el haber a la vez: deje solo uno de los dos.";
            }
            if (linea.Asiento.HasValue && linea.Asiento.Value <= 0)
            {
                return "El número de asiento tiene que ser mayor que cero.";
            }
            // prdContabilizar la pasa a int
            if (linea.Remesa != null && !int.TryParse(linea.Remesa, NumberStyles.None, CultureInfo.InvariantCulture, out _))
            {
                return $"La remesa «{linea.Remesa}» tiene que ser un número.";
            }
            return FechaRara("fecha", linea.Fecha) ?? FechaRara("fecha de vencimiento", linea.FechaVencimiento)
                ?? FechaRara("fecha del proveedor", linea.FechaProveedor)
                ?? Largo("La cuenta", linea.Cuenta, 10) ?? Largo("El contacto", linea.Contacto, 3) ?? Largo("El concepto", linea.Concepto, 50)
                ?? Largo("El documento", linea.Documento, 10) ?? Largo("El efecto", linea.Efecto, 3) ?? Largo("La contrapartida", linea.Contrapartida, 10)
                ?? Largo("La delegación", linea.Delegacion, 3) ?? Largo("La forma de venta", linea.FormaVenta, 3)
                ?? Largo("El departamento", linea.Departamento, 3) ?? Largo("El centro de coste", linea.CentroCoste, 3)
                ?? Largo("El tipo de apunte", linea.TipoApunte, 3) ?? Largo("El IVA del cliente o proveedor", linea.IvaClienteProveedor, 3)
                ?? Largo("El IVA del producto", linea.IvaProducto, 3) ?? Largo("La forma de pago", linea.FormaPago, 3)
                ?? Largo("El vendedor", linea.Vendedor, 3) ?? Largo("El CCC", linea.Ccc, 3) ?? Largo("La ruta", linea.Ruta, 3)
                ?? Largo("El documento del proveedor", linea.DocumentoProveedor, 20) ?? Largo("El origen", linea.Origen, 3)
                ?? Largo("El tipo de ruta", linea.TipoRuta, 3) ?? Largo("La remesa", linea.Remesa, 10);
        }

        private static void Limpiar(LineaDiarioDTO l)
        {
            l.TipoCuenta = Limpio(l.TipoCuenta) ?? CUENTA;
            l.TipoApunte = Limpio(l.TipoApunte) ?? "0";
            l.Cuenta = Limpio(l.Cuenta);
            l.Contacto = Limpio(l.Contacto);
            // Contabilidad y los extractos no admiten nulos en estos
            l.Concepto = Limpio(l.Concepto) ?? string.Empty;
            l.Documento = Limpio(l.Documento) ?? string.Empty;
            l.Efecto = Limpio(l.Efecto) ?? string.Empty;
            // Vacía a NULL: con '' prdContabilizar dice «No se puede contabilizar a una cuenta de mayor»
            l.Contrapartida = Limpio(l.Contrapartida);
            l.Delegacion = Limpio(l.Delegacion);
            l.FormaVenta = Limpio(l.FormaVenta);
            l.Departamento = Limpio(l.Departamento);
            l.CentroCoste = Limpio(l.CentroCoste);
            l.IvaClienteProveedor = Limpio(l.IvaClienteProveedor);
            l.IvaProducto = Limpio(l.IvaProducto);
            l.FormaPago = Limpio(l.FormaPago);
            l.Vendedor = Limpio(l.Vendedor);
            l.Ccc = Limpio(l.Ccc);
            l.Ruta = Limpio(l.Ruta);
            l.DocumentoProveedor = Limpio(l.DocumentoProveedor);
            l.Origen = Limpio(l.Origen);
            l.TipoRuta = Limpio(l.TipoRuta);
            l.Remesa = Limpio(l.Remesa);
            l.Liquidado = l.Liquidado == 0 ? null : l.Liquidado;
            l.Debe = RoundingHelper.DosDecimalesRound(l.Debe);
            l.Haber = RoundingHelper.DosDecimalesRound(l.Haber);
        }

        internal static string Limpio(string texto) => string.IsNullOrWhiteSpace(texto) ? null : texto.Trim();

        private static string Largo(string que, string valor, int maximo) => (valor?.Length ?? 0) > maximo
            ? $"{que} admite {maximo} caracteres como mucho («{valor}» tiene {valor.Length})."
            : null;

        private static string FechaRara(string que, DateTime? fecha) => fecha.HasValue && fecha.Value.Date > SIN_FECHA && (fecha.Value.Year < 1990 || fecha.Value.Year > 2100)
            ? $"La {que} {fecha.Value.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture)} no es válida: revise el año."
            : null;

        public static void Copiar(LineaDiarioDTO origen, PreContabilidad destino)
        {
            destino.TipoCuenta = origen.TipoCuenta;
            destino.TipoApunte = origen.TipoApunte;
            destino.Nº_Cuenta = origen.Cuenta;
            destino.Contacto = origen.Contacto;
            destino.Concepto = origen.Concepto;
            destino.Debe = origen.Debe;
            destino.Haber = origen.Haber;
            destino.Fecha = FechaParaGuardar(origen.Fecha);
            destino.Nº_Documento = origen.Documento;
            destino.Efecto = origen.Efecto;
            destino.Asiento = origen.Asiento;
            destino.Contrapartida = origen.Contrapartida;
            destino.Delegación = origen.Delegacion;
            destino.FormaVenta = origen.FormaVenta;
            destino.Departamento = origen.Departamento;
            destino.CentroCoste = origen.CentroCoste;
            destino.IVA_Cliente_Prov = origen.IvaClienteProveedor;
            destino.IVA_Producto = origen.IvaProducto;
            destino.FechaVto = origen.FechaVencimiento?.Date;
            destino.FormaPago = origen.FormaPago;
            destino.Vendedor = origen.Vendedor;
            destino.CCC = origen.Ccc;
            destino.Liquidado = origen.Liquidado;
            destino.Ruta = origen.Ruta;
            destino.CajaLiquidada = origen.CajaLiquidada;
            destino.NºDocumentoProv = origen.DocumentoProveedor;
            destino.Origen = origen.Origen;
            destino.TipoRuta = origen.TipoRuta;
            destino.FechaProveedor = origen.FechaProveedor?.Date;
            destino.Nº_Remesa = origen.Remesa;
            destino.Asiento_Automático = origen.AsientoAutomatico;
        }

        public static LineaDiarioDTO ADto(PreContabilidad l)
        {
            var dto = new LineaDiarioDTO
            {
                NumeroOrden = l.Nº_Orden,
                Empresa = l.Empresa?.Trim(),
                Diario = l.Diario?.Trim(),
                TipoCuenta = l.TipoCuenta?.Trim(),
                TipoApunte = l.TipoApunte?.Trim(),
                Cuenta = l.Nº_Cuenta?.Trim(),
                Contacto = l.Contacto?.Trim(),
                Concepto = l.Concepto?.Trim(),
                Debe = l.Debe,
                Haber = l.Haber,
                Fecha = FechaParaMostrar(l.Fecha),
                Documento = l.Nº_Documento?.Trim(),
                Efecto = l.Efecto?.Trim(),
                Asiento = l.Asiento,
                Contrapartida = l.Contrapartida?.Trim(),
                Delegacion = l.Delegación?.Trim(),
                FormaVenta = l.FormaVenta?.Trim(),
                Departamento = l.Departamento?.Trim(),
                CentroCoste = l.CentroCoste?.Trim(),
                IvaClienteProveedor = l.IVA_Cliente_Prov?.Trim(),
                IvaProducto = l.IVA_Producto?.Trim(),
                FechaVencimiento = l.FechaVto,
                FormaPago = l.FormaPago?.Trim(),
                Vendedor = l.Vendedor?.Trim(),
                Ccc = l.CCC?.Trim(),
                Liquidado = l.Liquidado,
                Ruta = l.Ruta?.Trim(),
                CajaLiquidada = l.CajaLiquidada,
                DocumentoProveedor = l.NºDocumentoProv?.Trim(),
                Origen = l.Origen?.Trim(),
                TipoRuta = l.TipoRuta?.Trim(),
                FechaProveedor = l.FechaProveedor,
                Remesa = l.Nº_Remesa?.Trim(),
                AsientoAutomatico = l.Asiento_Automático,
                ImporteIva = l.ImporteIVA ?? 0,
                ImporteApunte = l.ImporteApunte ?? (l.Debe - l.Haber),
                Usuario = l.Usuario?.Trim()
            };
            dto.Version = Version(dto);
            return dto;
        }

        /// <summary>La huella de lo que se escribe (ni los nombres ni los importes calculados).</summary>
        public static string Version(LineaDiarioDTO l)
        {
            string F(DateTime? f) => f?.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
            string N(decimal n) => n.ToString("0.00##", CultureInfo.InvariantCulture);
            string texto = string.Join("|", l.Diario, l.TipoCuenta, l.TipoApunte, l.Cuenta, l.Contacto, l.Concepto, N(l.Debe), N(l.Haber), F(l.Fecha),
                l.Documento, l.Efecto, l.Asiento, l.Contrapartida, l.Delegacion, l.FormaVenta, l.Departamento, l.CentroCoste, l.IvaClienteProveedor,
                l.IvaProducto, F(l.FechaVencimiento), l.FormaPago, l.Vendedor, l.Ccc, l.Liquidado, l.Ruta, l.CajaLiquidada, l.DocumentoProveedor,
                l.Origen, l.TipoRuta, F(l.FechaProveedor), l.Remesa, l.AsientoAutomatico);
            using (SHA256 sha = SHA256.Create())
            {
                return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(texto)), 0, 8).Replace("-", string.Empty);
            }
        }

        // ---------------------------------------------------------------- contabilizar

        /// <summary>
        /// Dos usuarios en el mismo diario: null si lo que hay es exactamente lo que se tenía en pantalla; si no, qué ha cambiado. Quien no
        /// manda las líneas no sabe lo que contabiliza: tampoco vale.
        /// </summary>
        public static string QueHaCambiado(IEnumerable<LineaEnPantallaDiario> enPantalla, IEnumerable<LineaDiarioDTO> enElDiario)
        {
            if (enPantalla == null)
            {
                return "No se sabe qué líneas tenía en pantalla. Actualice el diario y vuelva a contabilizar.";
            }
            Dictionary<int, string> vistas = enPantalla.Where(l => l != null).GroupBy(l => l.NumeroOrden).ToDictionary(g => g.Key, g => g.First().Version);
            List<LineaDiarioDTO> hay = enElDiario.ToList();
            List<LineaDiarioDTO> nuevas = hay.Where(l => !vistas.ContainsKey(l.NumeroOrden)).ToList();
            int cambiadas = hay.Count(l => vistas.TryGetValue(l.NumeroOrden, out string v) && !string.Equals(v, l.Version, StringComparison.OrdinalIgnoreCase));
            int faltan = vistas.Keys.Count(id => hay.All(l => l.NumeroOrden != id));
            var partes = new List<string>();
            if (nuevas.Count > 0)
            {
                string quien = string.Join(", ", nuevas.Select(l => SinDominio(l.Usuario)).Where(u => u != null).Distinct(StringComparer.OrdinalIgnoreCase));
                partes.Add((nuevas.Count == 1 ? "hay 1 línea que usted no tenía en pantalla" : $"hay {nuevas.Count} líneas que usted no tenía en pantalla")
                    + (quien.Length > 0 ? $" (de {quien})" : string.Empty));
            }
            if (cambiadas > 0)
            {
                partes.Add(cambiadas == 1 ? "1 línea ha cambiado" : $"{cambiadas} líneas han cambiado");
            }
            if (faltan > 0)
            {
                partes.Add(faltan == 1 ? "1 línea ya no está" : $"{faltan} líneas ya no están");
            }
            return partes.Count == 0
                ? null
                : $"No se ha contabilizado nada: otro usuario ha tocado este diario ({string.Join("; ", partes)}). Actualice el diario, revíselo y vuelva a contabilizar.";
        }

        private static string SinDominio(string usuario) => Limpio(usuario?.Substring(usuario.LastIndexOf('\\') + 1));

        /// <summary>Las líneas que prdContabilizar pasa a la contabilidad: en un diario de caja solo las liquidadas, y las de cuenta sin importe, no.</summary>
        public static List<LineaDiarioDTO> SeContabilizan(DiarioContableDTO diario, IEnumerable<LineaDiarioDTO> lineas)
            => EnJuego(diario, lineas).Where(l => !SinImporteDeCuenta(l)).ToList();

        private static IEnumerable<LineaDiarioDTO> EnJuego(DiarioContableDTO diario, IEnumerable<LineaDiarioDTO> lineas)
            => lineas.Where(l => !diario.Caja || l.CajaLiquidada);

        private static bool SinImporteDeCuenta(LineaDiarioDTO l) => l.TipoCuenta == CUENTA && l.Debe == 0 && l.Haber == 0;

        public static ResultadoContabilizarDiario Validar(DiarioContableDTO diario, IReadOnlyCollection<LineaDiarioDTO> lineas, FichasDiario fichas)
        {
            var r = new ResultadoContabilizarDiario();
            List<LineaDiarioDTO> contabilizables = SeContabilizan(diario, lineas);
            void Mal(LineaDiarioDTO l, string mensaje) => r.Errores.Add(new AvisoLineaDiario { NumeroOrden = l.NumeroOrden, Asiento = l.Asiento, Mensaje = mensaje });
            void Aviso(LineaDiarioDTO l, string mensaje) => r.Avisos.Add(new AvisoLineaDiario { NumeroOrden = l.NumeroOrden, Asiento = l.Asiento, Mensaje = mensaje });

            foreach (LineaDiarioDTO l in EnJuego(diario, lineas).Where(l => l.Debe == 0 && l.Haber == 0))
            {
                if (diario.Predefinido && l.TipoCuenta == CUENTA)
                {
                    Aviso(l, "La línea no tiene importe: no se contabilizará.");
                }
                else
                {
                    // De cliente o proveedor haría un apunte de 0 € en su extracto; de cuenta, prdContabilizar borra el diario entero, también lo que no ha contabilizado
                    Mal(l, "La línea no tiene importe: ponga el debe o el haber, o bórrela (al contabilizar se perdería).");
                }
            }

            // Se mira en todas las de cuenta contable, como hace ContabilidadService antes de lanzar el procedimiento
            foreach (LineaDiarioDTO l in lineas.Where(l => l.TipoCuenta == CUENTA && (l.CentroCoste == null || l.Delegacion == null || l.Departamento == null
                || l.CentroCoste.Length == 0 || l.Delegacion.Length == 0 || l.Departamento.Length == 0)))
            {
                if (ContabilidadService.EsCuentaDeGastoConCentroCoste(l.Cuenta) || ContabilidadService.EsCuentaDeGastoConCentroCoste(l.Contrapartida))
                {
                    Mal(l, "Es un gasto (cuentas 62 y 63): necesita delegación, departamento y centro de coste.");
                }
            }

            foreach (LineaDiarioDTO l in contabilizables)
            {
                if (l.Fecha == null)
                {
                    Mal(l, "Falta la fecha.");
                }
                if (l.Asiento == null)
                {
                    Mal(l, "Falta el número de asiento.");
                }
                ValidarCuenta(l, fichas, Mal, Aviso);
            }

            foreach (IGrouping<int, LineaDiarioDTO> asiento in contabilizables.Where(l => l.Asiento != null).GroupBy(l => l.Asiento.Value).OrderBy(g => g.Key))
            {
                LineaDiarioDTO otraFecha = asiento.FirstOrDefault(l => l.Fecha != null && l.Fecha.Value.Date != (asiento.First(x => x.Fecha != null).Fecha.Value.Date));
                if (otraFecha != null)
                {
                    Mal(otraFecha, $"El asiento {asiento.Key} tiene líneas con fechas distintas: todas tienen que llevar la misma.");
                }
                decimal descuadre = asiento.Where(l => string.IsNullOrEmpty(l.Contrapartida)).Sum(l => l.ImporteApunte);
                if (descuadre != 0)
                {
                    Mal(asiento.Last(l => string.IsNullOrEmpty(l.Contrapartida)),
                        $"El asiento {asiento.Key} no cuadra: faltan {Math.Abs(descuadre).ToString("N2", ESPANOL)} € en el {(descuadre > 0 ? "haber" : "debe")}.");
                }
            }

            r.Lineas = contabilizables.Count;
            r.Asientos = contabilizables.Where(l => l.Asiento != null).Select(l => l.Asiento.Value).Distinct().Count();
            if (r.Errores.Count > 0)
            {
                r.Codigo = CODIGO_ERRORES;
                r.Mensaje = r.Errores.Count == 1 ? "Hay 1 error que corregir antes de contabilizar." : $"Hay {r.Errores.Count} errores que corregir antes de contabilizar.";
            }
            else if (contabilizables.Count == 0)
            {
                r.Codigo = CODIGO_SIN_LINEAS;
                r.Mensaje = diario.Caja && lineas.Count > 0
                    ? "No hay nada que contabilizar: en un diario de caja solo se contabilizan las líneas marcadas como «Caja liquidada»."
                    : "No hay nada que contabilizar en este diario.";
            }
            r.Correcto = r.Codigo == null;
            return r;
        }

        private static void ValidarCuenta(LineaDiarioDTO l, FichasDiario fichas, Action<LineaDiarioDTO, string> mal, Action<LineaDiarioDTO, string> aviso)
        {
            CuentaDiarioDTO ficha = Resolver(new CuentaDiarioConsulta { TipoCuenta = l.TipoCuenta, Cuenta = l.Cuenta, Contacto = l.Contacto }, l.Empresa, fichas);
            if (ficha.Mensaje != null)
            {
                mal(l, ficha.Mensaje);
            }
            if (!string.IsNullOrEmpty(l.Contrapartida))
            {
                CuentaDiarioDTO contrapartida = Resolver(new CuentaDiarioConsulta { TipoCuenta = CUENTA, Cuenta = l.Contrapartida }, l.Empresa, fichas);
                if (contrapartida.Mensaje != null)
                {
                    mal(l, "Contrapartida: " + contrapartida.Mensaje);
                }
            }
            foreach (string cuenta in new[] { l.TipoCuenta == CUENTA ? l.Cuenta : null, l.Contrapartida }.Where(c => !string.IsNullOrEmpty(c)))
            {
                FichaCuentaDiario f = fichas.Cuentas.FirstOrDefault(c => Igual(c.Cuenta, cuenta));
                if (f != null && f.Estado >= 0 && (f.Bloqueada || (f.SoloAutomatico && !l.AsientoAutomatico)))
                {
                    aviso(l, f.Bloqueada ? $"La cuenta {cuenta} está bloqueada: es posible que no deje contabilizar."
                        : $"La cuenta {cuenta} es solo para asientos automáticos: es posible que no deje contabilizar.");
                }
            }
            if (l.TipoCuenta == CUENTA)
            {
                return;
            }
            bool cliente = l.TipoCuenta == CLIENTE;
            int maximo = cliente ? 4 : 3;
            if (!int.TryParse(l.TipoApunte, NumberStyles.None, CultureInfo.InvariantCulture, out int apunte) || apunte > maximo)
            {
                mal(l, $"El tipo de apunte de un {(cliente ? "cliente" : "proveedor")} va de 0 a {maximo} (1 factura, 2 cartera, 3 pago{(cliente ? ", 4 impagado" : string.Empty)}).");
            }
            else if (apunte == 2 && l.FechaVencimiento == null)
            {
                aviso(l, "Es un efecto de cartera sin fecha de vencimiento.");
            }
            if (string.IsNullOrEmpty(l.Contacto))
            {
                mal(l, $"Falta el contacto del {(cliente ? "cliente" : "proveedor")}.");
            }
            // El procedimiento no admite el concepto que ponía solo Nesto viejo
            if (ficha.Existe && !string.IsNullOrEmpty(ficha.Nombre) && Igual(ficha.Nombre, l.Concepto))
            {
                mal(l, $"El concepto no puede ser el nombre del {(cliente ? "cliente" : "proveedor")}: escriba uno.");
            }
            if (cliente)
            {
                if (string.IsNullOrEmpty(l.FormaPago))
                {
                    mal(l, "Falta la forma de pago (obligatoria en los apuntes de clientes).");
                }
                else if (fichas.FormasPago.Count > 0 && !fichas.FormasPago.Contains(l.FormaPago))
                {
                    mal(l, $"La forma de pago «{l.FormaPago}» no existe.");
                }
            }
            else if (string.IsNullOrEmpty(l.Delegacion) || string.IsNullOrEmpty(l.FormaVenta))
            {
                mal(l, "Faltan la delegación o la forma de venta (obligatorias en los apuntes de proveedores).");
            }
        }

        /// <summary>
        /// La ficha de una cuenta según su tipo, con lo que le pasa. Sin contacto, el principal. Un cliente se busca en su empresa y, si no
        /// está, en la 1 (al contabilizar se copia, como en los demás caminos).
        /// </summary>
        public static CuentaDiarioDTO Resolver(CuentaDiarioConsulta que, string empresa, FichasDiario fichas)
        {
            string tipo = Limpio(que.TipoCuenta) ?? CUENTA;
            string cuenta = Limpio(que.Cuenta);
            var dto = new CuentaDiarioDTO { TipoCuenta = tipo, Cuenta = cuenta, Contacto = Limpio(que.Contacto) };
            if (cuenta == null)
            {
                dto.Mensaje = "Falta la cuenta.";
                return dto;
            }
            FichaCuentaDiario ficha;
            string nombre;
            if (tipo == CUENTA)
            {
                nombre = $"La cuenta {cuenta}";
                dto.Contacto = null;
                ficha = fichas.Cuentas.FirstOrDefault(c => Igual(c.Cuenta, cuenta));
            }
            else
            {
                List<FichaCuentaDiario> suyas = (tipo == CLIENTE ? fichas.Clientes : fichas.Proveedores).Where(c => Igual(c.Cuenta, cuenta))
                    .OrderByDescending(c => Igual(c.Empresa, empresa)).ToList();
                nombre = $"El {(tipo == CLIENTE ? "cliente" : "proveedor")} {cuenta}";
                ficha = dto.Contacto == null
                    ? suyas.OrderByDescending(c => Igual(c.Empresa, empresa)).ThenByDescending(c => c.Principal).FirstOrDefault()
                    : suyas.FirstOrDefault(c => Igual(c.Contacto, dto.Contacto));
                if (ficha == null && suyas.Count > 0)
                {
                    dto.Nombre = suyas[0].Nombre?.Trim();
                    dto.Mensaje = $"{nombre} no tiene el contacto {dto.Contacto}.";
                    return dto;
                }
            }
            if (ficha == null)
            {
                dto.Mensaje = $"{nombre} no existe.";
                return dto;
            }
            dto.Existe = true;
            dto.Nombre = ficha.Nombre?.Trim();
            dto.Contacto = Limpio(ficha.Contacto);
            dto.Anulada = ficha.Estado < 0;
            string genero = tipo == CUENTA ? "anulada" : "anulado";
            if (dto.Anulada)
            {
                dto.Mensaje = $"{nombre}{(dto.Nombre == null ? string.Empty : $" ({dto.Nombre})")} está {genero}.";
            }
            else if (tipo == CUENTA && cuenta.Length != fichas.LongitudCuenta)
            {
                dto.Mensaje = $"{nombre} es de mayor: tiene que ser de {fichas.LongitudCuenta} cifras.";
            }
            return dto;
        }

        private static bool Igual(string a, string b) => string.Equals(a?.Trim(), b?.Trim(), StringComparison.OrdinalIgnoreCase);
    }
}
