using NestoAPI.Infraestructure.PedidosCompra.CorreosSeguimiento;
using NestoAPI.Infrastructure;
using NestoAPI.Models;
using NestoAPI.Models.PedidosCompra;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Principal;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.PedidosCompra.FacturasMeta
{
    // ------------------------------------------------------------------------------------------------------------------
    // POST api/FacturasProveedor/Meta (Carlos 09/12/26): uno o varios PDF de Meta Ads → lo leído y lo que se haría (ensayo, por defecto) o,
    // de verdad, el pedido de compra del 1252 como lo hace Administración a mano (una línea de cuenta 62700003, IVA EX, TAR / CONTADO,
    // ALG / ADM / CA), facturado y PENDIENTE DE PAGO (lo paga el cuadre de banco de PayPal), con el PDF en los adjuntos del pedido. Todo en
    // una transacción por el camino de CrearAlbaranYFactura (CreadorFacturaCompra). Nada fiscal se decide aquí: se copia lo de Administración.
    // ------------------------------------------------------------------------------------------------------------------

    /// <summary>Los datos del pedido, por dato en ParametrosUsuario «(defecto)» de la empresa 1; los de código si no hay fila.</summary>
    public class ParametrosFacturasMeta
    {
        public const string CLAVE_INTERRUPTOR = "Compras.FacturasMeta";
        public const string CLAVE_PROVEEDOR = "Compras.FacturasMeta.Proveedor";
        public const string CLAVE_CUENTA = "Compras.FacturasMeta.Cuenta";
        public const string CLAVE_DELEGACION = "Compras.FacturasMeta.Delegacion";
        public const string CLAVE_FORMA_VENTA = "Compras.FacturasMeta.FormaVenta";
        public const string CLAVE_CENTRO_COSTE = "Compras.FacturasMeta.CentroCoste";
        public const string CLAVE_DEPARTAMENTO = "Compras.FacturasMeta.Departamento";
        internal const string USUARIO_DEFECTO = "(defecto)";

        /// <summary>«1» = se puede registrar de verdad. Sin fila (o cualquier otro valor): solo ensayo.</summary>
        public bool Encendido { get; set; }
        public string Proveedor { get; set; } = "1252";
        public string Cuenta { get; set; } = "62700003";
        public string Delegacion { get; set; } = "ALG";
        /// <summary>Como las registra Administración (10 de 10 desde 08/2025, mirado el 09/12/26): forma de venta VAR y departamento ADM.</summary>
        public string FormaVenta { get; set; } = "VAR";
        public string Departamento { get; set; } = "ADM";
        public string CentroCoste { get; set; } = "CA";
        /// <summary>Los de Administración, fijos: IVA de la línea EX, tarjeta, contado.</summary>
        public string IvaLinea { get; set; } = "EX";
        public string FormaPago { get; set; } = Constantes.FormasPago.TARJETA;
        public string PlazosPago { get; set; } = Constantes.PlazosPago.CONTADO;

        /// <summary>Lee cada clave; vacía o sin fila = la de código. Si falla la lectura, apagado y los de código. Nunca lanza.</summary>
        public static ParametrosFacturasMeta Leer(Func<string, string> leer)
        {
            var p = new ParametrosFacturasMeta();
            if (leer == null)
            {
                return p;
            }
            try
            {
                p.Encendido = leer(CLAVE_INTERRUPTOR)?.Trim() == "1";
                p.Proveedor = Valor(leer(CLAVE_PROVEEDOR), p.Proveedor);
                p.Cuenta = Valor(leer(CLAVE_CUENTA), p.Cuenta);
                p.Delegacion = Valor(leer(CLAVE_DELEGACION), p.Delegacion);
                p.FormaVenta = Valor(leer(CLAVE_FORMA_VENTA), p.FormaVenta);
                p.CentroCoste = Valor(leer(CLAVE_CENTRO_COSTE), p.CentroCoste);
                p.Departamento = Valor(leer(CLAVE_DEPARTAMENTO), p.Departamento);
            }
            catch (Exception)
            {
                return new ParametrosFacturasMeta();
            }
            return p;
        }

        private static string Valor(string leido, string porDefecto) => string.IsNullOrWhiteSpace(leido) ? porDefecto : leido.Trim();
    }

    /// <summary>Lo que hace falta del proveedor (su ficha principal).</summary>
    public class ProveedorFacturaMeta
    {
        public string Numero { get; set; }
        public string Contacto { get; set; }
        public string Nombre { get; set; }
        public string Iva { get; set; }
        public string PeriodoFacturacion { get; set; }
    }

    /// <summary>Dónde está ya una factura (por su número o por la huella del PDF).</summary>
    public class FacturaMetaYaRegistrada
    {
        public int? Pedido { get; set; }
        public int? Factura { get; set; }
        /// <summary>«Adjunto», «Factura» o «Pedido»: dónde se ha encontrado.</summary>
        public string DondeSeEncontro { get; set; }
    }

    /// <summary>El pedido que se crearía (para el ensayo) y el que se crea.</summary>
    public class PlanPedidoFacturaMetaDTO
    {
        public string Empresa { get; set; }
        public string Proveedor { get; set; }
        public string Contacto { get; set; }
        public DateTime Fecha { get; set; }
        public string Cuenta { get; set; }
        public string Texto { get; set; }
        public decimal Importe { get; set; }
        public string IvaCabecera { get; set; }
        public string IvaLinea { get; set; }
        public string FormaPago { get; set; }
        public string PlazosPago { get; set; }
        public string Delegacion { get; set; }
        public string FormaVenta { get; set; }
        public string CentroCoste { get; set; }
        public string Departamento { get; set; }
        /// <summary>Lo que va a CabPedidoCmp.NºDocumentoProv (char 20): el número entero si cabe, si no sus últimos caracteres.</summary>
        public string NumeroFacturaProveedor { get; set; }
        /// <summary>El número de la factura entero (FBADS-…).</summary>
        public string NumeroFacturaCompleto { get; set; }
        public string Comentarios { get; set; }
    }

    public static class EstadosFacturaMeta
    {
        public const string ENSAYO = "Ensayo";
        public const string REGISTRADA = "Registrada";
        public const string NO_REGISTRABLE = "NoRegistrable";
        public const string YA_REGISTRADA = "YaRegistrada";
        public const string FECHA_NO_PERMITIDA = "FechaNoPermitida";
        public const string ERROR = "Error";
    }

    /// <summary>Lo que ha pasado con UN PDF.</summary>
    public class ResultadoFacturaMetaDTO
    {
        public string Fichero { get; set; }
        public string Huella { get; set; }
        /// <summary>Leido, SinTexto (escaneado), Ilegible.</summary>
        public string EstadoPdf { get; set; }
        public FacturaMetaLeida Leida { get; set; }
        public Dictionary<string, bool> Encontrados { get; set; }
        public bool Registrable { get; set; }
        public List<string> Motivos { get; set; } = new List<string>();
        /// <summary><see cref="EstadosFacturaMeta"/>.</summary>
        public string Estado { get; set; }
        /// <summary>FACTURA_YA_REGISTRADA, NO_REGISTRABLE, FECHA_NO_PERMITIDA, ERROR o null.</summary>
        public string Codigo { get; set; }
        public PlanPedidoFacturaMetaDTO Plan { get; set; }
        public int? Pedido { get; set; }
        public int? Factura { get; set; }
        public int? AsientoFactura { get; set; }
        /// <summary>ExtractoProveedor.[NºOrden] de la cartera pendiente (lo que pagará el cuadre de banco).</summary>
        public int? ExtractoProveedorPendiente { get; set; }
        public int? Adjunto { get; set; }
        public DateTime? FechaPropuesta { get; set; }
        public string Mensaje { get; set; }
    }

    public class RespuestaFacturasMetaDTO
    {
        public bool Ensayo { get; set; }
        /// <summary>El interruptor Compras.FacturasMeta («1» = se puede registrar de verdad).</summary>
        public bool RegistroEncendido { get; set; }
        public List<ResultadoFacturaMetaDTO> Facturas { get; set; } = new List<ResultadoFacturaMetaDTO>();
        public string Aviso { get; set; }
    }

    /// <summary>Pura: el pedido de compra de una factura de Meta, como los que hace Administración a mano.</summary>
    public static class ReglaPedidoFacturaMeta
    {
        public const int LONGITUD_TEXTO_LINEA = 50;
        public const int LONGITUD_NUMERO_FACTURA = 20;
        public const string PREFIJO_TEXTO = "Publicidad Meta ";
        /// <summary>El Estado con que Nesto crea las líneas de compra (Constantes.LineasPedido.ESTADO_SIN_FACTURAR de Nesto).</summary>
        public const int ESTADO_LINEA_SIN_FACTURAR = 1;

        public static PlanPedidoFacturaMetaDTO Plan(FacturaMetaLeida f, ParametrosFacturasMeta p, ProveedorFacturaMeta proveedor)
        {
            string numero = f.NumeroFactura ?? string.Empty;
            string enCampo = numero.Length <= LONGITUD_NUMERO_FACTURA ? numero : numero.Substring(numero.Length - LONGITUD_NUMERO_FACTURA);
            string campana = f.CampanaPrincipal;
            string texto = (PREFIJO_TEXTO + (campana ?? numero)).Trim();
            if (texto.Length > LONGITUD_TEXTO_LINEA)
            {
                texto = texto.Substring(0, LONGITUD_TEXTO_LINEA).TrimEnd();
            }
            var comentario = new List<string> { $"Factura de Meta {numero}" };
            if (!string.IsNullOrEmpty(f.IdTransaccion))
            {
                comentario.Add($"transacción {f.IdTransaccion}");
            }
            if (!string.IsNullOrEmpty(f.CuentaPublicitaria))
            {
                comentario.Add($"cuenta publicitaria {f.CuentaPublicitaria}");
            }
            comentario.Add("pagada por PayPal, pendiente del cuadre de banco; PDF en los adjuntos del pedido (registrada por la API)");
            return new PlanPedidoFacturaMetaDTO
            {
                Empresa = Constantes.Empresas.EMPRESA_POR_DEFECTO,
                Proveedor = p.Proveedor,
                Contacto = proveedor?.Contacto?.Trim(),
                Fecha = f.Fecha?.Date ?? DateTime.Today,
                Cuenta = p.Cuenta,
                Texto = texto,
                Importe = f.ImporteTotal ?? 0,
                IvaCabecera = string.IsNullOrWhiteSpace(proveedor?.Iva) ? Constantes.Empresas.IVA_POR_DEFECTO : proveedor.Iva.Trim(),
                IvaLinea = p.IvaLinea,
                FormaPago = p.FormaPago,
                PlazosPago = p.PlazosPago,
                Delegacion = p.Delegacion,
                FormaVenta = p.FormaVenta,
                CentroCoste = p.CentroCoste,
                Departamento = p.Departamento,
                NumeroFacturaProveedor = enCampo,
                NumeroFacturaCompleto = numero,
                Comentarios = string.Join(" · ", comentario) + "."
            };
        }

        /// <summary>El PedidoCompraDTO que se manda a CrearAlbaranYFactura (CrearPago = false: queda pendiente de pago).</summary>
        public static PedidoCompraDTO Pedido(PlanPedidoFacturaMetaDTO plan, ProveedorFacturaMeta proveedor, string usuario)
        {
            var pedido = new PedidoCompraDTO
            {
                Empresa = plan.Empresa,
                Proveedor = plan.Proveedor,
                Contacto = plan.Contacto,
                Fecha = plan.Fecha,
                PrimerVencimiento = plan.Fecha,
                FormaPago = plan.FormaPago,
                PlazosPago = plan.PlazosPago,
                CodigoIvaProveedor = plan.IvaCabecera,
                PeriodoFacturacion = string.IsNullOrWhiteSpace(proveedor?.PeriodoFacturacion)
                    ? Constantes.Pedidos.PERIODO_FACTURACION_NORMAL : proveedor.PeriodoFacturacion.Trim(),
                FacturaProveedor = plan.NumeroFacturaProveedor,
                Comentarios = plan.Comentarios,
                Nombre = proveedor?.Nombre?.Trim(),
                Usuario = usuario
            };
            pedido.Lineas.Add(new LineaPedidoCompraDTO
            {
                TipoLinea = Constantes.TiposLineaCompra.CUENTA_CONTABLE,
                Producto = plan.Cuenta,
                Cantidad = 1,
                PrecioUnitario = plan.Importe,
                CodigoIvaProducto = plan.IvaLinea,
                PorcentajeIva = 0,
                FechaRecepcion = plan.Fecha,
                Delegacion = plan.Delegacion,
                FormaVenta = plan.FormaVenta,
                CentroCoste = plan.CentroCoste,
                Departamento = plan.Departamento,
                Texto = plan.Texto,
                Estado = ESTADO_LINEA_SIN_FACTURAR,
                Enviado = true
            });
            return pedido;
        }
    }

    /// <summary>El acceso a la BD del registro (sustituible en los tests).</summary>
    public interface IRepositorioFacturasMeta
    {
        bool ExisteTablaAdjuntos();
        /// <summary>
        /// Documentos de proveedor en el blob (10/12/26): null o vacío si el PDF se puede guardar (en la columna antes del script A, en el
        /// blob después); si no (sin cadena de conexión o sin contenedor), el motivo para el 503.
        /// </summary>
        Task<string> MotivoSinAlmacenamiento();
        Task<ProveedorFacturaMeta> LeerProveedor(string empresa, string proveedor);
        /// <summary>Por la huella del PDF o el número en los adjuntos, o por proveedor + NºDocumentoProv en facturas y pedidos. Null si no está.</summary>
        Task<FacturaMetaYaRegistrada> BuscarRegistrada(string empresa, string proveedor, string numeroCompleto, string numeroEnCampo, string huella);
        /// <summary>
        /// De verdad, en una transacción: sp_getapplock por número de factura, otra vez «sin repetir», pedido + albarán + factura (pendiente de
        /// pago), el PDF en los adjuntos y el rastro en Modificaciones. Lanza <see cref="FacturaCompraRechazadaException"/> (FACTURA_YA_REGISTRADA)
        /// o FechaCompraNoPermitidaException.
        /// </summary>
        Task<ResultadoRegistroFacturaMeta> Registrar(PedidoCompraDTO pedido, PlanPedidoFacturaMetaDTO plan, string nombrePdf, byte[] pdf, string usuario);
    }

    public class ResultadoRegistroFacturaMeta
    {
        public int Pedido { get; set; }
        public int Factura { get; set; }
        public int AsientoFactura { get; set; }
        public int ExtractoProveedorPendiente { get; set; }
        public int? Adjunto { get; set; }
    }

    /// <summary>Un PDF recibido.</summary>
    public class PdfFacturaMeta
    {
        public string Nombre { get; set; }
        public byte[] Contenido { get; set; }
    }

    public class ServicioFacturasMeta
    {
        public const string CODIGO_YA_REGISTRADA = "FACTURA_YA_REGISTRADA";
        public const string CODIGO_NO_REGISTRABLE = "NO_REGISTRABLE";
        public const string CODIGO_FECHA = "FECHA_NO_PERMITIDA";
        public const string CODIGO_ERROR = "ERROR";
        public const string TABLA_MODIFICACIONES = "FacturaMeta";
        public const int MAXIMO_PDFS = 20;

        private readonly IRepositorioFacturasMeta repositorio;
        private readonly ILectorTextoPdf lector;
        private readonly Func<ParametrosFacturasMeta> parametros;

        public ServicioFacturasMeta(IRepositorioFacturasMeta repositorio, ILectorTextoPdf lector, Func<ParametrosFacturasMeta> parametros)
        {
            this.repositorio = repositorio;
            this.lector = lector;
            this.parametros = parametros;
        }

        /// <summary>Administración, Dirección e Informática (como el resto de lo contable).</summary>
        public static bool PuedeRegistrar(IPrincipal principal) =>
            principal is System.Security.Claims.ClaimsPrincipal usuario && (usuario.IsInRoleSinDominio(Constantes.GruposSeguridad.ADMINISTRACION)
                || usuario.IsInRoleSinDominio(Constantes.GruposSeguridad.DIRECCION)
                || usuario.IsInRoleSinDominio(Constantes.GruposSeguridad.INFORMATICA));

        public ParametrosFacturasMeta Parametros() => parametros();

        public const string MENSAJE_SIN_TABLA = "Falta la tabla de adjuntos de los pedidos de compra (Scripts/PedidosCompraAdjuntos_FacturasMeta.sql): " +
            "sin ella no se guarda el PDF y no se registra nada; solo se puede ensayar.";

        public bool HayTablaAdjuntos() => repositorio.ExisteTablaAdjuntos();

        /// <summary>Null o vacío si el PDF se puede guardar; si no, el motivo (503 SIN_BLOB).</summary>
        public Task<string> MotivoSinAlmacenamiento() => repositorio.MotivoSinAlmacenamiento() ?? Task.FromResult<string>(null);

        public async Task<RespuestaFacturasMetaDTO> Procesar(IReadOnlyList<PdfFacturaMeta> pdfs, bool ensayo, string usuario)
        {
            ParametrosFacturasMeta p = parametros() ?? new ParametrosFacturasMeta();
            var respuesta = new RespuestaFacturasMetaDTO { Ensayo = ensayo, RegistroEncendido = p.Encendido };
            if (!repositorio.ExisteTablaAdjuntos())
            {
                if (!ensayo)
                {
                    throw new InvalidOperationException(MENSAJE_SIN_TABLA); // el controlador ya contesta 503 antes
                }
                respuesta.Aviso = MENSAJE_SIN_TABLA;
            }
            else
            {
                string sinAlmacenamiento = await MotivoSinAlmacenamiento().ConfigureAwait(false);
                if (!string.IsNullOrEmpty(sinAlmacenamiento))
                {
                    if (!ensayo)
                    {
                        throw new InvalidOperationException(sinAlmacenamiento); // el controlador ya contesta 503 antes
                    }
                    respuesta.Aviso = sinAlmacenamiento + " Solo se puede ensayar.";
                }
            }
            ProveedorFacturaMeta proveedor = await repositorio.LeerProveedor(Constantes.Empresas.EMPRESA_POR_DEFECTO, p.Proveedor).ConfigureAwait(false);
            var vistas = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (PdfFacturaMeta pdf in pdfs ?? new List<PdfFacturaMeta>())
            {
                respuesta.Facturas.Add(await UnaFactura(pdf, ensayo, usuario, p, proveedor, vistas).ConfigureAwait(false));
            }
            return respuesta;
        }

        private async Task<ResultadoFacturaMetaDTO> UnaFactura(PdfFacturaMeta pdf, bool ensayo, string usuario, ParametrosFacturasMeta p,
            ProveedorFacturaMeta proveedor, HashSet<string> vistas)
        {
            var r = new ResultadoFacturaMetaDTO { Fichero = pdf?.Nombre, Huella = HuellaAdjunto.Calcular(pdf?.Contenido) };
            ResultadoTextoPdf texto = lector.Leer(pdf?.Contenido, LimitesPdfAdjuntos.MAXIMO_PAGINAS);
            r.EstadoPdf = texto.Estado.ToString();
            if (texto.Estado != EstadoPdfAdjunto.Leido)
            {
                return NoRegistrable(r, texto.Estado == EstadoPdfAdjunto.SinTexto
                    ? "El PDF no tiene texto (¿escaneado?): no se puede leer."
                    : "El PDF no se puede abrir.");
            }
            r.Leida = ExtractorFacturaMeta.Extraer(texto.Texto);
            r.Encontrados = r.Leida.Encontrados;
            DecisionFacturaMeta decision = ReglaFacturaMeta.Decidir(r.Leida);
            r.Motivos.AddRange(decision.Motivos);
            if (proveedor == null)
            {
                r.Motivos.Add($"No existe el proveedor {p.Proveedor} en la empresa {Constantes.Empresas.EMPRESA_POR_DEFECTO}.");
            }
            if (r.Motivos.Count > 0)
            {
                return NoRegistrable(r, null);
            }
            r.Registrable = true;
            r.Plan = ReglaPedidoFacturaMeta.Plan(r.Leida, p, proveedor);

            // Sin repetir: el mismo PDF o la misma factura dos veces en la petición, o ya registrada
            if (!vistas.Add(r.Leida.NumeroFactura) | !vistas.Add("huella:" + r.Huella))
            {
                return YaRegistrada(r, new FacturaMetaYaRegistrada { DondeSeEncontro = "Peticion" });
            }
            FacturaMetaYaRegistrada ya = await repositorio.BuscarRegistrada(Constantes.Empresas.EMPRESA_POR_DEFECTO, p.Proveedor,
                r.Plan.NumeroFacturaCompleto, r.Plan.NumeroFacturaProveedor, r.Huella).ConfigureAwait(false);
            if (ya != null)
            {
                return YaRegistrada(r, ya);
            }

            if (ensayo)
            {
                r.Estado = EstadosFacturaMeta.ENSAYO;
                r.Mensaje = $"Se crearía el pedido de compra del proveedor {r.Plan.Proveedor}: {r.Plan.Texto}, {r.Plan.Importe:0.00} € a la cuenta " +
                    $"{r.Plan.Cuenta} (IVA {r.Plan.IvaLinea}), con fecha {r.Plan.Fecha:dd/MM/yyyy}, facturado y pendiente de pago, con el PDF adjunto.";
                return r;
            }

            try
            {
                PedidoCompraDTO pedido = ReglaPedidoFacturaMeta.Pedido(r.Plan, proveedor, usuario);
                ResultadoRegistroFacturaMeta hecho = await repositorio.Registrar(pedido, r.Plan, pdf.Nombre, pdf.Contenido, usuario).ConfigureAwait(false);
                r.Estado = EstadosFacturaMeta.REGISTRADA;
                r.Pedido = hecho.Pedido;
                r.Factura = hecho.Factura;
                r.AsientoFactura = hecho.AsientoFactura;
                r.ExtractoProveedorPendiente = hecho.ExtractoProveedorPendiente;
                r.Adjunto = hecho.Adjunto;
                r.Mensaje = $"Registrada: pedido {hecho.Pedido}, factura {hecho.Factura}, pendiente de pago en el extracto del proveedor (nº orden {hecho.ExtractoProveedorPendiente}).";
            }
            catch (FacturaCompraRechazadaException ex) when (ex.Codigo == CODIGO_YA_REGISTRADA)
            {
                return YaRegistrada(r, new FacturaMetaYaRegistrada { Pedido = ex.Pedido, Factura = ex.Factura, DondeSeEncontro = "Registro" });
            }
            catch (FechaCompraNoPermitidaException ex)
            {
                r.Estado = EstadosFacturaMeta.FECHA_NO_PERMITIDA;
                r.Codigo = CODIGO_FECHA;
                r.FechaPropuesta = ex.FechaPropuesta;
                r.Mensaje = ex.Message + " No se ha registrado: revísela Administración.";
            }
            catch (Exception ex)
            {
                r.Estado = EstadosFacturaMeta.ERROR;
                r.Codigo = CODIGO_ERROR;
                r.Mensaje = "No se ha podido registrar (no se ha creado nada): " + MensajeCompleto(ex);
                ElmahHelper.Log(new Exception($"[Facturas Meta] {r.Leida?.NumeroFactura}: {r.Mensaje}", ex));
            }
            return r;
        }

        private static ResultadoFacturaMetaDTO NoRegistrable(ResultadoFacturaMetaDTO r, string motivo)
        {
            if (motivo != null)
            {
                r.Motivos.Add(motivo);
            }
            r.Registrable = false;
            r.Estado = EstadosFacturaMeta.NO_REGISTRABLE;
            r.Codigo = CODIGO_NO_REGISTRABLE;
            r.Mensaje = "No se registra sola, revísela Administración: " + string.Join(" ", r.Motivos);
            return r;
        }

        private static ResultadoFacturaMetaDTO YaRegistrada(ResultadoFacturaMetaDTO r, FacturaMetaYaRegistrada ya)
        {
            r.Estado = EstadosFacturaMeta.YA_REGISTRADA;
            r.Codigo = CODIGO_YA_REGISTRADA;
            r.Pedido = ya.Pedido;
            r.Factura = ya.Factura;
            r.Mensaje = ya.DondeSeEncontro == "Peticion"
                ? $"La factura {r.Leida?.NumeroFactura} viene repetida en la misma petición: solo se registra una vez."
                : $"La factura {r.Leida?.NumeroFactura} ya está registrada" + (ya.Pedido.HasValue ? $" en el pedido {ya.Pedido}" : string.Empty)
                    + (ya.Factura.HasValue ? $" (factura {ya.Factura})" : string.Empty) + ".";
            return r;
        }

        private static string MensajeCompleto(Exception ex)
        {
            var partes = new List<string>();
            for (Exception e = ex; e != null && partes.Count < 4; e = e.InnerException)
            {
                if (!string.IsNullOrWhiteSpace(e.Message) && !partes.Contains(e.Message))
                {
                    partes.Add(e.Message);
                }
            }
            return string.Join(" → ", partes);
        }
    }
}
