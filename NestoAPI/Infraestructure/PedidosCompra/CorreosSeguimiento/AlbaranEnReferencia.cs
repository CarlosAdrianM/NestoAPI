using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace NestoAPI.Infraestructure.PedidosCompra.CorreosSeguimiento
{
    /// <summary>02/12/26: un aviso de salida del proveedor ya guardado, con su albarán y el pedido de compra que ya se sabe que es suyo.</summary>
    public class AvisoConAlbaran
    {
        public string MensajeId { get; set; }
        public DateTime Recibido { get; set; }
        /// <summary>El albarán tal como sale en el aviso («AM/OUT/09117»).</summary>
        public string Albaran { get; set; }
        /// <summary>Solo letras y cifras, en mayúsculas («AMOUT09117»).</summary>
        public string AlbaranNormalizado { get; set; }
        public string Empresa { get; set; }
        public int Pedido { get; set; }
        public string Proveedor { get; set; }
    }

    /// <summary>02/12/26: lo que ha decidido <see cref="ReglaReferenciaContieneAlbaran"/> (null si no decide).</summary>
    public class ResultadoAlbaranEnReferencia
    {
        public CandidatoPedidoCompra Candidato { get; set; }
        public AvisoConAlbaran Aviso { get; set; }
        /// <summary>La referencia de la agencia que contiene el albarán.</summary>
        public string Referencia { get; set; }
        public string Explicacion { get; set; }
    }

    /// <summary>
    /// 02/12/26 (Carlos, caso real del 01/12/26: Weelko «Albarán AM/OUT/09117» enlazado al 221012 por sus líneas, y a las 14:44 el correo de
    /// TXT «Expedición 300-8519123» con «Referencia: SO254374AMOUT09117» que se quedó con cuatro pedidos de Weelko y hubo que asignar a mano):
    /// «La referencia que da la agencia contiene el albarán de un aviso de salida ya recogido → es el mismo pedido.»
    /// <list type="bullet">
    /// <item>Se normalizan las dos (solo letras y cifras, en mayúsculas) y casa si la referencia CONTIENE el albarán, y el albarán tiene al menos
    /// <see cref="LONGITUD_MINIMA"/> caracteres con <see cref="DIGITOS_MINIMOS"/> cifras (un «1234» casaría con cualquier cosa).</item>
    /// <item>El aviso es del MISMO proveedor que el propuesto para el correo de la agencia, ya tiene pedido (aplicado, o un único candidato por
    /// un criterio fuerte: <see cref="MotivosFuertesDelAviso"/>), ese pedido sigue en el aire y el aviso se recibió como mucho
    /// <see cref="DIAS_AVISO_ANTES"/> días antes del correo de la agencia (o <see cref="DIAS_AVISO_DESPUES"/> después: el aviso puede llegar
    /// tarde y el correo de la agencia se vuelve a mirar).</item>
    /// <item>Si casan avisos de pedidos DISTINTOS, no decide. Nuestro número, el PDF y las líneas del aviso mandan sobre ella; con candidatos
    /// por la confirmación del proveedor, solo decide si su pedido está entre ellos.</item>
    /// </list>
    /// Efecto: un solo candidato con motivo <see cref="AsignadorPedidosCompra.MOTIVO_ALBARAN_EN_REFERENCIA"/> y su explicación: inequívoco,
    /// como cualquier criterio fuerte (el job lo aplica si el interruptor está encendido). PURA.
    /// </summary>
    public static class ReglaReferenciaContieneAlbaran
    {
        public const int LONGITUD_MINIMA = 6;
        public const int DIGITOS_MINIMOS = 4;
        public const int DIAS_AVISO_ANTES = 15;
        public const int DIAS_AVISO_DESPUES = 5;

        /// <summary>Por qué se sabe el pedido del aviso (además de estar aplicado): nuestro número, el PDF, sus líneas o la confirmación del proveedor.</summary>
        internal static readonly HashSet<string> MotivosFuertesDelAviso = new HashSet<string>
        {
            AsignadorPedidosCompra.MOTIVO_NUMERO, AsignadorPedidosCompra.MOTIVO_PDF_ADJUNTO, AsignadorPedidosCompra.MOTIVO_LINEAS_AVISO,
            AsignadorPedidosCompra.MOTIVO_PEDIDO_PROVEEDOR
        };

        /// <summary>Lo que manda sobre esta regla en el correo de la agencia (no se toca).</summary>
        private static readonly HashSet<string> MotivosQueMandan = new HashSet<string>
        {
            AsignadorPedidosCompra.MOTIVO_NUMERO, AsignadorPedidosCompra.MOTIVO_PDF_ADJUNTO, AsignadorPedidosCompra.MOTIVO_LINEAS_AVISO,
            AsignadorPedidosCompra.MOTIVO_ALBARAN_EN_REFERENCIA
        };

        /// <summary>Solo letras y cifras, en mayúsculas y sin tildes («AM/OUT/09117» → «AMOUT09117»).</summary>
        public static string Normalizar(string texto)
        {
            if (string.IsNullOrEmpty(texto))
            {
                return string.Empty;
            }
            var sb = new StringBuilder(texto.Length);
            // FormD separa las tildes (marcas que no son letras): quedan fuera
            foreach (char c in texto.Normalize(NormalizationForm.FormD).Where(char.IsLetterOrDigit))
            {
                _ = sb.Append(char.ToUpperInvariant(c));
            }
            return sb.ToString();
        }

        /// <summary>¿Es un albarán (ya normalizado) lo bastante largo y con cifras para no casar con cualquier cosa?</summary>
        public static bool AlbaranValido(string normalizado) =>
            !string.IsNullOrEmpty(normalizado) && normalizado.Length >= LONGITUD_MINIMA && normalizado.Count(char.IsDigit) >= DIGITOS_MINIMOS;

        /// <summary>¿Contiene la referencia (normalizada) el albarán (normalizado y válido)?</summary>
        public static bool Contiene(string referencia, string albaran)
        {
            string a = Normalizar(albaran);
            return AlbaranValido(a) && Normalizar(referencia).IndexOf(a, StringComparison.Ordinal) >= 0;
        }

        /// <summary>
        /// Un correo guardado como aviso de salida con albarán y pedido ya sabido; null si no lo es (salida nuestra, descartado, sin albarán
        /// que un formato sepa leer en su asunto y extracto, o sin pedido seguro).
        /// </summary>
        public static AvisoConAlbaran Aviso(CorreoSeguimientoFila fila, IEnumerable<IFormatoAvisoSalida> formatos = null)
        {
            if (fila == null || fila.EsSalidaNuestra == true || fila.Descartado == true || fila.AvisoProveedor == false)
            {
                return null;
            }
            string albaran = FormatosAvisoSalida.Albaran((fila.Asunto ?? string.Empty) + "\n" + fila.Extracto, formatos);
            string normalizado = Normalizar(albaran);
            if (!AlbaranValido(normalizado))
            {
                return null;
            }
            List<CandidatoPedidoCompra> candidatos = AsignadorPedidosCompra.Deserializar(fila.PedidosCandidatos);
            string empresa;
            int pedido;
            string proveedor;
            if (fila.PedidoAplicado.HasValue)
            {
                empresa = string.IsNullOrWhiteSpace(fila.EmpresaAplicada) ? NestoAPI.Models.Constantes.Empresas.EMPRESA_POR_DEFECTO : fila.EmpresaAplicada.Trim();
                pedido = fila.PedidoAplicado.Value;
                string clave = AsignadorPedidosCompra.Clave(empresa, pedido);
                proveedor = candidatos.FirstOrDefault(c => AsignadorPedidosCompra.Clave(c.Empresa, c.Pedido) == clave)?.Proveedor ?? fila.ProveedorPropuesto;
            }
            else
            {
                CandidatoPedidoCompra unico = ReglaAsignacionInequivoca.Pedido(fila);
                if (unico == null || !MotivosFuertesDelAviso.Contains(unico.Motivo ?? string.Empty))
                {
                    return null;
                }
                empresa = string.IsNullOrWhiteSpace(unico.Empresa) ? NestoAPI.Models.Constantes.Empresas.EMPRESA_POR_DEFECTO : unico.Empresa.Trim();
                pedido = unico.Pedido;
                proveedor = unico.Proveedor ?? fila.ProveedorPropuesto;
            }
            if (string.IsNullOrWhiteSpace(proveedor))
            {
                return null;
            }
            return new AvisoConAlbaran
            {
                MensajeId = fila.MensajeId, Recibido = fila.Recibido, Albaran = albaran, AlbaranNormalizado = normalizado,
                Empresa = empresa, Pedido = pedido, Proveedor = proveedor.Trim()
            };
        }

        /// <summary>Los avisos con albarán y pedido de entre los correos guardados.</summary>
        public static List<AvisoConAlbaran> Avisos(IEnumerable<CorreoSeguimientoFila> filas) =>
            (filas ?? Enumerable.Empty<CorreoSeguimientoFila>()).Select(f => Aviso(f)).Where(a => a != null).ToList();

        /// <summary>
        /// La decisión para el correo de una agencia con esas referencias del remitente, recibido entonces y con ese proveedor propuesto; null
        /// si no casa ningún aviso, si casan avisos de pedidos distintos o si falta algo.
        /// </summary>
        /// <param name="enAire">Los pedidos en el aire (null = no se comprueba).</param>
        public static ResultadoAlbaranEnReferencia Decidir(IEnumerable<string> referencias, string proveedor, DateTime recibido, string mensajeId,
            IEnumerable<AvisoConAlbaran> avisos, IEnumerable<PedidoCompraEnAire> enAire)
        {
            List<string> refs = (referencias ?? Enumerable.Empty<string>()).Where(r => !string.IsNullOrWhiteSpace(r)).Select(r => r.Trim())
                .OrderByDescending(r => r.Length).ToList();
            if (!refs.Any() || string.IsNullOrWhiteSpace(proveedor) || avisos == null)
            {
                return null;
            }
            HashSet<string> claves = enAire == null ? null
                : new HashSet<string>(enAire.Where(p => p != null).Select(p => AsignadorPedidosCompra.Clave(p.Empresa, p.Pedido)));
            DateTime desde = recibido.AddDays(-DIAS_AVISO_ANTES);
            DateTime hasta = recibido.AddDays(DIAS_AVISO_DESPUES);
            var casan = new List<(AvisoConAlbaran Aviso, string Referencia)>();
            foreach (AvisoConAlbaran aviso in avisos.Where(a => a != null && AlbaranValido(a.AlbaranNormalizado)))
            {
                if ((mensajeId != null && aviso.MensajeId == mensajeId)
                    || !string.Equals(aviso.Proveedor?.Trim(), proveedor.Trim(), StringComparison.OrdinalIgnoreCase)
                    || aviso.Recibido < desde || aviso.Recibido > hasta
                    || (claves != null && !claves.Contains(AsignadorPedidosCompra.Clave(aviso.Empresa, aviso.Pedido))))
                {
                    continue;
                }
                string referencia = refs.FirstOrDefault(r => Normalizar(r).IndexOf(aviso.AlbaranNormalizado, StringComparison.Ordinal) >= 0);
                if (referencia != null)
                {
                    casan.Add((aviso, referencia));
                }
            }
            if (!casan.Any() || casan.Select(c => AsignadorPedidosCompra.Clave(c.Aviso.Empresa, c.Aviso.Pedido)).Distinct().Count() > 1)
            {
                return null;
            }
            (AvisoConAlbaran elegido, string laReferencia) = casan.OrderByDescending(c => c.Aviso.Recibido).First();
            var candidato = new CandidatoPedidoCompra
            {
                Empresa = elegido.Empresa, Pedido = elegido.Pedido, Proveedor = elegido.Proveedor,
                Motivo = AsignadorPedidosCompra.MOTIVO_ALBARAN_EN_REFERENCIA
            };
            candidato.Explicacion = Texto(laReferencia, elegido);
            return new ResultadoAlbaranEnReferencia { Candidato = candidato, Aviso = elegido, Referencia = laReferencia, Explicacion = candidato.Explicacion };
        }

        /// <summary>«La referencia SO254374AMOUT09117 contiene el albarán AM/OUT/09117 del aviso de salida del 01/12: es del pedido 221012.»</summary>
        public static string Texto(string referencia, AvisoConAlbaran aviso) =>
            $"La referencia {referencia} contiene el albarán {aviso.Albaran} del aviso de salida del " +
            $"{aviso.Recibido.ToString("dd/MM", CultureInfo.InvariantCulture)}: es del pedido {aviso.Pedido}.";

        /// <summary>
        /// La asignación del correo de la agencia con lo que dice la regla: un solo candidato (inequívoco). Sin decisión, o si manda otro criterio
        /// (nuestro número, el PDF, las líneas) o la confirmación del proveedor apunta a otros pedidos, la asignación tal cual.
        /// </summary>
        public static AsignacionPedidoCompra Completar(AsignacionPedidoCompra asignacion, IEnumerable<string> referencias, DateTime recibido,
            string mensajeId, IEnumerable<AvisoConAlbaran> avisos, IEnumerable<PedidoCompraEnAire> enAire)
        {
            List<CandidatoPedidoCompra> actuales = asignacion?.Candidatos ?? new List<CandidatoPedidoCompra>();
            if (actuales.Any(c => MotivosQueMandan.Contains(c.Motivo ?? string.Empty)))
            {
                return asignacion;
            }
            List<string> proveedores = ReglaLineasAvisoSalida.Proveedores(asignacion);
            if (proveedores.Count != 1)
            {
                return asignacion; // sin proveedor propuesto (o con varios) no se sabe si el aviso es «del mismo proveedor»
            }
            ResultadoAlbaranEnReferencia decision = Decidir(referencias, proveedores[0], recibido, mensajeId, avisos, enAire);
            if (decision == null)
            {
                return asignacion;
            }
            List<CandidatoPedidoCompra> porConfirmacion = actuales.Where(c => c.Motivo == AsignadorPedidosCompra.MOTIVO_PEDIDO_PROVEEDOR).ToList();
            string clave = AsignadorPedidosCompra.Clave(decision.Candidato.Empresa, decision.Candidato.Pedido);
            if (porConfirmacion.Any() && !porConfirmacion.Any(c => AsignadorPedidosCompra.Clave(c.Empresa, c.Pedido) == clave))
            {
                return asignacion; // dos referencias que dicen cosas distintas: no se elige a ciegas
            }
            return new AsignacionPedidoCompra { ProveedorPropuesto = decision.Candidato.Proveedor, Candidatos = new List<CandidatoPedidoCompra> { decision.Candidato } };
        }

        /// <summary>
        /// Las referencias del remitente de un correo de agencia YA GUARDADO, releídas de su asunto y su extracto con la clase de su agencia
        /// (las del análisis no se guardan). Vacía si no es de una agencia que las dé o el extracto no las trae.
        /// </summary>
        public static List<string> ReferenciasDeFila(CorreoSeguimientoFila fila, IEnumerable<IAgenciaEntrada> agencias = null)
        {
            if (fila == null || string.IsNullOrWhiteSpace(fila.Agencia) || string.IsNullOrWhiteSpace(fila.Extracto))
            {
                return new List<string>();
            }
            IAgenciaEntrada agencia = (agencias ?? AgenciasEntradaRegistradas.Todas)
                .FirstOrDefault(a => string.Equals(a.Nombre, fila.Agencia.Trim(), StringComparison.OrdinalIgnoreCase));
            var correo = new CorreoCompras
            {
                MensajeId = fila.MensajeId, Recibido = fila.Recibido, RemitenteDireccion = fila.RemitenteDireccion, Asunto = fila.Asunto, Cuerpo = fila.Extracto
            };
            if (agencia == null || !agencia.EsCorreoPropio(correo))
            {
                return new List<string>();
            }
            return agencia.LeerDatosEnvio(correo)?.ReferenciasRemitente ?? new List<string>();
        }

        /// <summary>¿Es un correo de agencia guardado que esta regla puede decidir todavía? (sin aplicar ni descartar, ni salida nuestra ni aviso)</summary>
        public static bool Pendiente(CorreoSeguimientoFila fila) =>
            fila != null && !fila.PedidoAplicado.HasValue && fila.Descartado != true && fila.EsSalidaNuestra != true && fila.AvisoProveedor != true
            && !fila.PedidoReal.HasValue && !string.IsNullOrWhiteSpace(fila.Agencia);
    }
}
