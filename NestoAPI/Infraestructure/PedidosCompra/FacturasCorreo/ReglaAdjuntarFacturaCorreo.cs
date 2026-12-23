using NestoAPI.Infraestructure.PedidosCompra.CorreosSeguimiento;
using NestoAPI.Infraestructure.PedidosCompra.FacturasMeta;
using System;
using System.Collections.Generic;
using System.Linq;

namespace NestoAPI.Infraestructure.PedidosCompra.FacturasCorreo
{
    /// <summary>El interruptor Compras.FacturasCorreoAdjuntar.</summary>
    public enum ModoAdjuntarFacturasCorreo
    {
        /// <summary>Sin fila, vacío o cualquier otro valor: el job no adjunta nada.</summary>
        Apagado = 0,
        /// <summary>El job dice qué adjuntaría (ELMAH), sin escribir nada.</summary>
        Ensayo = 1,
        /// <summary>El job adjunta las Seguras.</summary>
        Encendido = 2
    }

    /// <summary>Un documento de proveedor que ya está guardado, con lo justo para saber si es el mismo (también los quitados).</summary>
    public class DocumentoYaGuardado
    {
        public int Id { get; set; }
        public string Empresa { get; set; }
        public int? Pedido { get; set; }
        public string Proveedor { get; set; }
        public string NumeroDocumentoProv { get; set; }
        public string Tipo { get; set; }
        public string Nombre { get; set; }
        public string Huella { get; set; }
        public string CorreoMensajeId { get; set; }
        public string Origen { get; set; }
        public string Usuario { get; set; }
        public DateTime Fecha { get; set; }
        public bool Borrado { get; set; }
    }

    /// <summary>Lo que se decide de una fila de la sombra.</summary>
    public class DecisionAdjuntarFactura
    {
        public string Codigo { get; set; }
        /// <summary>De usted, para enseñarlo tal cual.</summary>
        public string Motivo { get; set; }
        public bool Adjuntar => Codigo == ReglaAdjuntarFacturaCorreo.ADJUNTAR;
        /// <summary>El documento que ya está (el mismo PDF, u otro de la misma factura).</summary>
        public DocumentoYaGuardado Documento { get; set; }
        public List<string> Avisos { get; set; } = new List<string>();
    }

    /// <summary>
    /// LA REGLA, pura (corte 3, Carlos 23/12/26): si un adjunto reconocido en el buzón de Compras se guarda como documento de proveedor.
    /// Solo (job): únicamente las «Segura». A mano (Compras lo confirma): también las demás que tengan proveedor y número. El mismo PDF
    /// (huella, o correo + nombre) nunca dos veces, tampoco si alguien lo quitó.
    /// </summary>
    public static class ReglaAdjuntarFacturaCorreo
    {
        public const string ADJUNTAR = "ADJUNTAR";
        public const string YA_ADJUNTADA = "YA_ADJUNTADA";
        public const string YA_QUITADA = "YA_QUITADA";
        public const string OTRO_DOCUMENTO = "OTRO_DOCUMENTO_DE_LA_FACTURA";
        public const string NO_ES_FACTURA = "NO_ES_FACTURA";
        public const string NO_SEGURA = "NO_SEGURA";
        public const string FALTAN_DATOS = "FALTAN_DATOS";
        public const string SIN_PDF = "SIN_PDF";
        public const string FACTURA_META = "FACTURA_META";

        private const string PREFIJO_META = "FBADS";
        private static readonly string proveedorMeta = new ParametrosFacturasMeta().Proveedor;

        /// <summary>Solo «Ensayo» y «Encendido» (sin mayúsculas ni espacios). Todo lo demás, apagado.</summary>
        public static ModoAdjuntarFacturasCorreo Modo(string valor)
        {
            string v = valor?.Trim();
            return string.Equals(v, nameof(ModoAdjuntarFacturasCorreo.Encendido), StringComparison.OrdinalIgnoreCase) ? ModoAdjuntarFacturasCorreo.Encendido
                : string.Equals(v, nameof(ModoAdjuntarFacturasCorreo.Ensayo), StringComparison.OrdinalIgnoreCase) ? ModoAdjuntarFacturasCorreo.Ensayo
                : ModoAdjuntarFacturasCorreo.Apagado;
        }

        public static DecisionAdjuntarFactura Decidir(FilaFacturaCorreoSombra fila, IEnumerable<DocumentoYaGuardado> guardados, bool aMano)
        {
            if (fila == null)
            {
                throw new ArgumentNullException(nameof(fila));
            }
            List<DocumentoYaGuardado> documentos = (guardados ?? Enumerable.Empty<DocumentoYaGuardado>()).Where(d => d != null).ToList();

            // 1. El mismo PDF: manda sobre todo lo demás. Si hay uno vivo, ese; si solo está quitado, no vuelve solo ni a mano por aquí
            DocumentoYaGuardado mismo = documentos.Where(d => EsElMismo(fila, d)).OrderBy(d => d.Borrado).ThenBy(d => d.Id).FirstOrDefault();
            if (mismo != null)
            {
                return mismo.Borrado
                    ? No(YA_QUITADA, $"Ya se guardó (documento {mismo.Id}) y después se quitó: no se vuelve a guardar. Si hace falta, súbala usted desde los adjuntos del pedido.", mismo)
                    : No(YA_ADJUNTADA, $"Ya está guardada: documento {mismo.Id}.", mismo);
            }

            bool conocida = Enum.TryParse(fila.Certeza, out CertezaFacturaCorreo certeza);
            if (conocida && certeza == CertezaFacturaCorreo.YaEsta)
            {
                return No(YA_ADJUNTADA, "Cuando llegó el correo, este PDF ya estaba entre los documentos de proveedor.");
            }
            if (!conocida || certeza == CertezaFacturaCorreo.NoEsFactura)
            {
                return No(NO_ES_FACTURA, "No parece una factura de proveedor.");
            }
            // 2. Nunca solas las que no son seguras
            if (!aMano && certeza != CertezaFacturaCorreo.Segura)
            {
                return No(NO_SEGURA, $"Es «{fila.Certeza}»: no se adjunta sola. Compruébela usted y adjúntela a mano si es correcta.");
            }
            // 3. Sin la clave de anclaje no se guarda
            if (string.IsNullOrWhiteSpace(fila.Empresa) || string.IsNullOrWhiteSpace(fila.Proveedor) || string.IsNullOrWhiteSpace(fila.NumeroFactura))
            {
                return No(FALTAN_DATOS, "No se ha reconocido el proveedor o el número de la factura: súbala usted desde los adjuntos del pedido.");
            }
            if (string.IsNullOrWhiteSpace(fila.Huella) || !LimitesPdfAdjuntos.EsPdf(fila.NombreAdjunto, fila.TipoAdjunto))
            {
                return No(SIN_PDF, "No es un PDF que se haya podido leer del correo: súbala usted desde los adjuntos del pedido.");
            }
            // 4. Las de Meta sin registrar: POST api/FacturasProveedor/Meta guarda su PDF, y si ya estuviera aquí la daría por registrada
            if (string.IsNullOrWhiteSpace(fila.FacturaRegistrada)
                && (string.Equals(fila.Proveedor.Trim(), proveedorMeta, StringComparison.OrdinalIgnoreCase)
                    || fila.NumeroFactura.Trim().StartsWith(PREFIJO_META, StringComparison.OrdinalIgnoreCase)))
            {
                return No(FACTURA_META, "Es una factura de Meta sin registrar: regístrela con las facturas de Meta, que ya guardan su PDF.");
            }

            // 5. Otro PDF de la misma factura (lo subió alguien, o el proveedor la ha mandado dos veces): sola no; a mano, avisando
            DocumentoYaGuardado otro = documentos.Where(d => EsDeLaMismaFactura(fila, d)).OrderBy(d => d.Id).FirstOrDefault();
            if (otro != null && !aMano)
            {
                return No(OTRO_DOCUMENTO, $"Ya hay otro documento de la factura {fila.NumeroFactura.Trim()} (el {otro.Id}): no se adjunta sola.", otro);
            }

            var adjuntar = new DecisionAdjuntarFactura
            {
                Codigo = ADJUNTAR,
                Motivo = $"Factura {fila.NumeroFactura.Trim()} del proveedor {fila.Proveedor.Trim()}" + Destino(fila) + "."
            };
            if (otro != null)
            {
                adjuntar.Avisos.Add($"Ya hay otro documento de esta misma factura (el {otro.Id}, «{otro.Nombre?.Trim()}»). Compruebe que quiere guardar los dos.");
            }
            if (certeza != CertezaFacturaCorreo.Segura)
            {
                adjuntar.Avisos.Add($"Es «{fila.Certeza}»: compruebe el proveedor y el número antes de guardarla.");
            }
            if (!fila.PedidoCompra.HasValue && string.IsNullOrWhiteSpace(fila.FacturaRegistrada))
            {
                adjuntar.Avisos.Add("No se sabe a qué pedido ni a qué factura corresponde: quedará guardada solo por su proveedor y su número.");
            }
            return adjuntar;
        }

        /// <summary>El mismo adjunto: la misma huella, o el mismo correo y el mismo nombre.</summary>
        internal static bool EsElMismo(FilaFacturaCorreoSombra fila, DocumentoYaGuardado d) =>
            Iguales(fila.Huella, d.Huella)
            || (!string.IsNullOrWhiteSpace(fila.MensajeId) && string.Equals(fila.MensajeId.Trim(), d.CorreoMensajeId?.Trim(), StringComparison.Ordinal)
                && Iguales(NombreDocumento(fila.NombreAdjunto), d.Nombre));

        /// <summary>Vivo, del mismo proveedor y número (sin separadores), y que no sea un albarán.</summary>
        internal static bool EsDeLaMismaFactura(FilaFacturaCorreoSombra fila, DocumentoYaGuardado d) =>
            !d.Borrado && Iguales(fila.Empresa, d.Empresa) && Iguales(fila.Proveedor, d.Proveedor)
            && !Iguales(d.Tipo, TiposDocumentoProveedor.ALBARAN)
            && ReglaFacturaCorreo.MismoNumero(d.NumeroDocumentoProv, fila.NumeroFactura);

        /// <summary>
        /// El nombre con el que se guarda. La sombra llama «factura.pdf (2)» al segundo con el mismo nombre en un correo: aquí «factura (2).pdf»,
        /// para que al descargarlo se abra como PDF.
        /// </summary>
        public static string NombreDocumento(string nombreAdjunto)
        {
            string nombre = string.IsNullOrWhiteSpace(nombreAdjunto) ? "factura.pdf" : nombreAdjunto.Trim();
            var m = System.Text.RegularExpressions.Regex.Match(nombre, @"^(?<base>.*)(?<ext>\.pdf) (?<n>\(\d+\))$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            return m.Success ? $"{m.Groups["base"].Value} {m.Groups["n"].Value}{m.Groups["ext"].Value}" : nombre;
        }

        /// <summary>El documento que se guarda (sin dónde queda el contenido: eso lo pone el núcleo).</summary>
        public static AdjuntoPedidoCompraNuevo Documento(FilaFacturaCorreoSombra fila, byte[] pdf, string usuario) => new AdjuntoPedidoCompraNuevo
        {
            Empresa = fila.Empresa.Trim(),
            Pedido = fila.PedidoCompra,
            Nombre = NombreDocumento(fila.NombreAdjunto),
            TipoContenido = "application/pdf",
            Contenido = pdf,
            Origen = OrigenesAdjuntoPedidoCompra.CORREO_COMPRAS,
            Usuario = usuario,
            Ambito = AmbitosDocumento.COMPRAS,
            Proveedor = fila.Proveedor.Trim(),
            NumeroDocumentoProv = fila.NumeroFactura.Trim(),
            Tipo = fila.TipoDocumento == ReglaFacturaCorreo.TIPO_RECTIFICATIVA ? TiposDocumentoProveedor.RECTIFICATIVA : TiposDocumentoProveedor.FACTURA,
            FacturaCmp = string.IsNullOrWhiteSpace(fila.FacturaRegistrada) ? null : fila.FacturaRegistrada.Trim(),
            CorreoMensajeId = fila.MensajeId?.Trim()
        };

        /// <summary>¿Hay que buscar el pedido en las líneas de la factura? Solo si ya está registrada y la sombra no lo trae (Carlos 23/12/26).</summary>
        public static bool FaltaElPedido(FilaFacturaCorreoSombra fila) => !fila.PedidoCompra.HasValue && !string.IsNullOrWhiteSpace(fila.FacturaRegistrada);

        /// <summary>El pedido de la factura si es UNO solo; con varios o ninguno, null: el documento se queda sin pedido.</summary>
        public static int? PedidoUnico(IEnumerable<int> pedidos)
        {
            List<int> distintos = (pedidos ?? Enumerable.Empty<int>()).Where(p => p > 0).Distinct().Take(2).ToList();
            return distintos.Count == 1 ? distintos[0] : (int?)null;
        }

        private static string Destino(FilaFacturaCorreoSombra f) =>
            !string.IsNullOrWhiteSpace(f.FacturaRegistrada) ? $", registrada como {f.FacturaRegistrada.Trim()}"
            : f.PedidoCompra.HasValue ? $", pedido {f.PedidoCompra}"
            : string.Empty;

        private static DecisionAdjuntarFactura No(string codigo, string motivo, DocumentoYaGuardado documento = null) =>
            new DecisionAdjuntarFactura { Codigo = codigo, Motivo = motivo, Documento = documento };

        private static bool Iguales(string a, string b) =>
            !string.IsNullOrWhiteSpace(a) && !string.IsNullOrWhiteSpace(b) && string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase);
    }
}
