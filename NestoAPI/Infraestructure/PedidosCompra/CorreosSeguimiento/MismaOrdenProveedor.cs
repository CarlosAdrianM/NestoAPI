using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace NestoAPI.Infraestructure.PedidosCompra.CorreosSeguimiento
{
    /// <summary>02/12/26: un correo de agencia ya guardado con su pedido seguro y las referencias del remitente que dio la agencia.</summary>
    public class EnvioConOrden
    {
        public string MensajeId { get; set; }
        public DateTime Recibido { get; set; }
        public string Agencia { get; set; }
        /// <summary>El código del envío (la expedición de TXT, «300-8519123»).</summary>
        public string Codigo { get; set; }
        /// <summary>Las referencias del remitente tal como las da la agencia (la primera, la entera).</summary>
        public List<string> Referencias { get; set; } = new List<string>();
        public string Empresa { get; set; }
        public int Pedido { get; set; }
        public string Proveedor { get; set; }
    }

    /// <summary>02/12/26: lo que ha decidido <see cref="ReglaMismaOrdenProveedor"/> (null si no casa nada).</summary>
    public class ResultadoMismaOrdenProveedor
    {
        /// <summary>El pedido (null si las coincidencias apuntan a pedidos distintos o el suyo ya no está en el aire).</summary>
        public CandidatoPedidoCompra Candidato { get; set; }
        public EnvioConOrden Envio { get; set; }
        /// <summary>La referencia de ESTE correo que lleva la orden.</summary>
        public string Referencia { get; set; }
        /// <summary>La orden del proveedor, normalizada («SO254374»).</summary>
        public string Orden { get; set; }
        public string Explicacion { get; set; }
    }

    /// <summary>
    /// 02/12/26 (Carlos, caso real del 01-02/12/26 de Weelko, pedido 221012: TXT «Expedición 300-8519123» con «Referencia: SO254374AMOUT09117»,
    /// asignado al 221012, y al día siguiente TXT «Expedición 300-8519168» con «Referencia: SO254374WKOUT79398», que se quedó con cinco pedidos
    /// candidatos): «misma orden del proveedor que un envío ya asignado → mismo pedido». Es un mismo pedido que el proveedor manda en dos envíos.
    /// <para>LA ORDEN DEL PROVEEDOR, de las referencias normalizadas (solo letras y cifras, mayúsculas: <see cref="ReglaReferenciaContieneAlbaran.Normalizar"/>),
    /// por dos vías:</para>
    /// <list type="number">
    /// <item>(a) La referencia CONTIENE el albarán de un aviso de salida de ese proveedor (la regla hermana): la orden es lo que va DELANTE del
    /// albarán («SO254374» + «AMOUT09117»), con al menos <see cref="LONGITUD_MINIMA_ORDEN"/> caracteres y <see cref="DIGITOS_MINIMOS_ORDEN"/> cifras.
    /// La otra referencia casa si tiene la misma orden por esta vía o EMPIEZA por ella y sigue con un tramo de otra clase (letras tras cifras
    /// o al revés: «SO2543741…» no empieza por la orden «SO254374»).</item>
    /// <item>(b) Sin avisos: dos referencias DE LA MISMA AGENCIA comparten el principio y solo difieren en la cola. El prefijo común se recorta al
    /// último cambio de tramo en LAS DOS (así dos órdenes consecutivas, «SO2543741» y «SO2543749», se quedan en «SO» y no casan) y cuenta si
    /// tiene al menos <see cref="LONGITUD_MINIMA_PREFIJO"/> caracteres y <see cref="DIGITOS_MINIMOS_PREFIJO"/> cifras y a las dos les queda cola
    /// (dos referencias IGUALES no cuentan: podría ser un código fijo del proveedor, como nuestro número de cliente).</item>
    /// </list>
    /// <para>Casa con OTRO correo de agencia del MISMO proveedor propuesto, con pedido seguro (aplicado por quien sea, o un único candidato por un
    /// criterio fuerte: <see cref="MotivosFuertesDelEnvio"/>), recibido como mucho <see cref="DIAS_ENVIO_ANTES"/> días antes (o
    /// <see cref="DIAS_ENVIO_DESPUES"/> después: el orden inverso). Si las coincidencias apuntan a pedidos DISTINTOS (aunque alguno ya se haya
    /// recibido: así se ve una referencia fija del proveedor), no decide; si el pedido ya no está en el aire, tampoco.</para>
    /// Prioridad: nuestro número, el PDF, las líneas del aviso y <see cref="ReglaReferenciaContieneAlbaran"/> mandan sobre ella; si esta y la
    /// hermana dicen pedidos distintos, no decide ninguna y lo dice la explicación. Con candidatos por la confirmación del proveedor, solo si su
    /// pedido está entre ellos. Efecto: un candidato con motivo <see cref="AsignadorPedidosCompra.MOTIVO_MISMA_ORDEN_PROVEEDOR"/> (criterio fuerte).
    /// PURA.
    /// </summary>
    public static class ReglaMismaOrdenProveedor
    {
        public const int LONGITUD_MINIMA_ORDEN = 6;
        public const int DIGITOS_MINIMOS_ORDEN = 4;
        public const int LONGITUD_MINIMA_PREFIJO = 8;
        public const int DIGITOS_MINIMOS_PREFIJO = 5;
        public const int DIAS_ENVIO_ANTES = 30;
        public const int DIAS_ENVIO_DESPUES = 5;

        /// <summary>Por qué se sabe el pedido del otro envío (además de estar aplicado).</summary>
        internal static readonly HashSet<string> MotivosFuertesDelEnvio = new HashSet<string>
        {
            AsignadorPedidosCompra.MOTIVO_NUMERO, AsignadorPedidosCompra.MOTIVO_PDF_ADJUNTO, AsignadorPedidosCompra.MOTIVO_LINEAS_AVISO,
            AsignadorPedidosCompra.MOTIVO_PEDIDO_PROVEEDOR, AsignadorPedidosCompra.MOTIVO_ALBARAN_EN_REFERENCIA,
            AsignadorPedidosCompra.MOTIVO_MISMA_ORDEN_PROVEEDOR
        };

        /// <summary>Lo que manda sobre esta regla (antes de la hermana; la hermana se mira aparte).</summary>
        private static readonly HashSet<string> MotivosQueMandan = new HashSet<string>
        {
            AsignadorPedidosCompra.MOTIVO_NUMERO, AsignadorPedidosCompra.MOTIVO_PDF_ADJUNTO, AsignadorPedidosCompra.MOTIVO_LINEAS_AVISO
        };

        private static bool EsCifra(char c) => c >= '0' && c <= '9';

        /// <summary>¿Cambia de tramo (cifras ↔ letras) entre la posición <paramref name="n"/> − 1 y la <paramref name="n"/>? (o se acaba)</summary>
        private static bool Corte(string s, int n) => n <= 0 || n >= s.Length || EsCifra(s[n - 1]) != EsCifra(s[n]);

        /// <summary>¿Puede ser una orden (ya normalizada)?</summary>
        public static bool OrdenValida(string orden, int longitud = LONGITUD_MINIMA_ORDEN, int digitos = DIGITOS_MINIMOS_ORDEN) =>
            !string.IsNullOrEmpty(orden) && orden.Length >= longitud && orden.Count(EsCifra) >= digitos;

        /// <summary>(a) La orden de una referencia (normalizada) que lleva DETRÁS el albarán de uno de esos avisos; null si ninguno.</summary>
        public static string OrdenPorAlbaran(string referencia, IEnumerable<string> albaranes)
        {
            if (string.IsNullOrEmpty(referencia) || albaranes == null)
            {
                return null;
            }
            foreach (string albaran in albaranes.Where(ReglaReferenciaContieneAlbaran.AlbaranValido).OrderByDescending(a => a.Length))
            {
                int p = referencia.IndexOf(albaran, StringComparison.Ordinal);
                if (p > 0)
                {
                    string orden = referencia.Substring(0, p);
                    if (OrdenValida(orden))
                    {
                        return orden;
                    }
                }
            }
            return null;
        }

        /// <summary>(b) El principio común de dos referencias (normalizadas) que solo difieren en la cola, recortado al tramo; null si no lo hay.</summary>
        public static string PrefijoComun(string a, string b)
        {
            if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b) || a == b)
            {
                return null;
            }
            int n = 0;
            while (n < a.Length && n < b.Length && a[n] == b[n])
            {
                n++;
            }
            if (n >= a.Length || n >= b.Length)
            {
                return null; // a una de las dos no le queda cola: no se sabe qué es orden y qué no
            }
            while (n > 0 && !(Corte(a, n) && Corte(b, n)))
            {
                n--;
            }
            string prefijo = a.Substring(0, n);
            return OrdenValida(prefijo, LONGITUD_MINIMA_PREFIJO, DIGITOS_MINIMOS_PREFIJO) ? prefijo : null;
        }

        /// <summary>¿Empieza <paramref name="referencia"/> por la orden y sigue con otro tramo?</summary>
        private static bool EmpiezaPorOrden(string referencia, string orden) =>
            referencia.Length > orden.Length && referencia.StartsWith(orden, StringComparison.Ordinal) && Corte(referencia, orden.Length);

        /// <summary>La orden que comparten dos referencias (sin normalizar); null si no comparten ninguna.</summary>
        /// <param name="mismaAgencia">La vía (b) solo entre referencias de la misma agencia.</param>
        public static string OrdenComun(string una, string otra, IEnumerable<string> albaranes, bool mismaAgencia)
        {
            string a = ReglaReferenciaContieneAlbaran.Normalizar(una);
            string b = ReglaReferenciaContieneAlbaran.Normalizar(otra);
            if (a.Length == 0 || b.Length == 0)
            {
                return null;
            }
            List<string> lista = (albaranes ?? Enumerable.Empty<string>()).ToList();
            string ordenA = OrdenPorAlbaran(a, lista);
            string ordenB = OrdenPorAlbaran(b, lista);
            if (ordenA != null && ordenA == ordenB)
            {
                return ordenA;
            }
            if (ordenA != null && ordenB == null && (EmpiezaPorOrden(b, ordenA) || b == ordenA))
            {
                return ordenA;
            }
            if (ordenB != null && ordenA == null && (EmpiezaPorOrden(a, ordenB) || a == ordenB))
            {
                return ordenB;
            }
            if (ordenA != null || ordenB != null)
            {
                return null; // la vía segura sabe la orden y no coincide: ni se mira el prefijo
            }
            return mismaAgencia ? PrefijoComun(a, b) : null;
        }

        /// <summary>
        /// Un correo de agencia guardado con pedido seguro y referencias del remitente; null si no lo es. <paramref name="referencias"/> son las
        /// de su extracto (<see cref="ReglaReferenciaContieneAlbaran.ReferenciasDeFila"/>).
        /// </summary>
        public static EnvioConOrden Envio(CorreoSeguimientoFila fila, List<string> referencias)
        {
            if (fila == null || string.IsNullOrWhiteSpace(fila.Agencia) || fila.EsSalidaNuestra == true || fila.Descartado == true
                || fila.AvisoProveedor == true || referencias == null || !referencias.Any(r => !string.IsNullOrWhiteSpace(r)))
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
                if (unico == null || !MotivosFuertesDelEnvio.Contains(unico.Motivo ?? string.Empty))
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
            return new EnvioConOrden
            {
                MensajeId = fila.MensajeId, Recibido = fila.Recibido, Agencia = fila.Agencia.Trim(),
                // el primero puede ser solo un enlace (TXT): el código, de todos sus seguimientos
                Codigo = string.IsNullOrWhiteSpace(fila.Codigo) ? MismoEnvio.Codigos(fila).FirstOrDefault() : fila.Codigo.Trim(),
                Referencias = referencias.Where(r => !string.IsNullOrWhiteSpace(r)).Select(r => r.Trim()).ToList(),
                Empresa = empresa, Pedido = pedido, Proveedor = proveedor.Trim()
            };
        }

        /// <summary>Los envíos con pedido seguro y referencias de entre los correos guardados (las referencias se releen con la clase de su agencia).</summary>
        public static List<EnvioConOrden> Envios(IEnumerable<CorreoSeguimientoFila> filas, IEnumerable<IAgenciaEntrada> agencias = null) =>
            (filas ?? Enumerable.Empty<CorreoSeguimientoFila>())
                .Where(f => f != null && !string.IsNullOrWhiteSpace(f.Agencia) && f.AvisoProveedor != true && f.Descartado != true && f.EsSalidaNuestra != true)
                .Select(f => Envio(f, ReglaReferenciaContieneAlbaran.ReferenciasDeFila(f, agencias)))
                .Where(e => e != null).ToList();

        /// <summary>
        /// La decisión para el correo de una agencia con esas referencias, recibido entonces y con ese proveedor propuesto. Null si no casa ningún
        /// envío; con <see cref="ResultadoMismaOrdenProveedor.Candidato"/> null si casan envíos de pedidos distintos o su pedido ya no está en el aire.
        /// </summary>
        /// <param name="avisos">Los avisos de salida con albarán (para la vía (a)); solo cuentan los del proveedor.</param>
        /// <param name="enAire">Los pedidos en el aire (null = no se comprueba).</param>
        public static ResultadoMismaOrdenProveedor Decidir(IEnumerable<string> referencias, string agencia, string proveedor, DateTime recibido,
            string mensajeId, IEnumerable<EnvioConOrden> envios, IEnumerable<AvisoConAlbaran> avisos, IEnumerable<PedidoCompraEnAire> enAire)
        {
            List<string> refs = (referencias ?? Enumerable.Empty<string>()).Where(r => !string.IsNullOrWhiteSpace(r)).Select(r => r.Trim())
                .OrderByDescending(r => r.Length).ToList();
            if (!refs.Any() || string.IsNullOrWhiteSpace(proveedor) || envios == null)
            {
                return null;
            }
            proveedor = proveedor.Trim();
            List<string> albaranes = (avisos ?? Enumerable.Empty<AvisoConAlbaran>())
                .Where(a => a != null && string.Equals(a.Proveedor?.Trim(), proveedor, StringComparison.OrdinalIgnoreCase))
                .Select(a => a.AlbaranNormalizado).Where(ReglaReferenciaContieneAlbaran.AlbaranValido).Distinct().ToList();
            DateTime desde = recibido.AddDays(-DIAS_ENVIO_ANTES);
            DateTime hasta = recibido.AddDays(DIAS_ENVIO_DESPUES);
            var casan = new List<(EnvioConOrden Envio, string Referencia, string Orden)>();
            foreach (EnvioConOrden envio in envios.Where(e => e != null))
            {
                if ((mensajeId != null && envio.MensajeId == mensajeId)
                    || !string.Equals(envio.Proveedor?.Trim(), proveedor, StringComparison.OrdinalIgnoreCase)
                    || envio.Recibido < desde || envio.Recibido > hasta)
                {
                    continue;
                }
                bool mismaAgencia = string.Equals(envio.Agencia?.Trim(), agencia?.Trim(), StringComparison.OrdinalIgnoreCase);
                (string Referencia, string Orden) coincidencia = (null, null);
                foreach (string r in refs)
                {
                    foreach (string otra in envio.Referencias ?? new List<string>())
                    {
                        string orden = OrdenComun(r, otra, albaranes, mismaAgencia);
                        if (orden != null && (coincidencia.Orden == null || orden.Length > coincidencia.Orden.Length))
                        {
                            coincidencia = (r, orden);
                        }
                    }
                }
                if (coincidencia.Orden != null)
                {
                    casan.Add((envio, coincidencia.Referencia, coincidencia.Orden));
                }
            }
            if (!casan.Any())
            {
                return null;
            }
            (EnvioConOrden elegido, string laReferencia, string laOrden) = casan.OrderByDescending(c => c.Envio.Recibido).First();
            var resultado = new ResultadoMismaOrdenProveedor { Envio = elegido, Referencia = laReferencia, Orden = laOrden };
            List<string> pedidos = casan.Select(c => AsignadorPedidosCompra.Clave(c.Envio.Empresa, c.Envio.Pedido)).Distinct().ToList();
            if (pedidos.Count > 1)
            {
                resultado.Explicacion = $"La referencia {laReferencia} lleva la orden del proveedor {laOrden}, que ya salió en envíos de pedidos distintos " +
                    $"({string.Join(", ", casan.Select(c => c.Envio.Pedido).Distinct().OrderBy(p => p))}): no se elige por ella.";
                return resultado;
            }
            if (enAire != null && !enAire.Any(p => p != null && AsignadorPedidosCompra.Clave(p.Empresa, p.Pedido) == pedidos[0]))
            {
                return resultado; // su pedido ya no está en el aire: nada que decidir
            }
            resultado.Explicacion = Texto(laReferencia, laOrden, elegido);
            resultado.Candidato = new CandidatoPedidoCompra
            {
                Empresa = elegido.Empresa, Pedido = elegido.Pedido, Proveedor = elegido.Proveedor,
                Motivo = AsignadorPedidosCompra.MOTIVO_MISMA_ORDEN_PROVEEDOR, Explicacion = resultado.Explicacion
            };
            return resultado;
        }

        /// <summary>«La referencia SO254374WKOUT79398 lleva la misma orden del proveedor, SO254374, que el envío 300-8519123 del 01/12, que es del pedido 221012.»</summary>
        public static string Texto(string referencia, string orden, EnvioConOrden envio)
        {
            string cual = string.IsNullOrWhiteSpace(envio.Codigo) ? $"de {envio.Agencia}" : envio.Codigo;
            return $"La referencia {referencia} lleva la misma orden del proveedor, {orden}, que el envío {cual} del " +
                $"{envio.Recibido.ToString("dd/MM", CultureInfo.InvariantCulture)}, que es del pedido {envio.Pedido}.";
        }

        /// <summary>«…: es del pedido 221012. Pero la referencia SO… lleva la misma orden del proveedor … que es del pedido 220980: no se elige ninguno.»</summary>
        public static string TextoContradiccion(string porAlbaran, string porOrden) =>
            $"{porAlbaran} Pero {char.ToLowerInvariant(porOrden[0])}{porOrden.Substring(1).TrimEnd('.')}: como no coinciden, no se elige ninguno.";

        /// <summary>
        /// La asignación con lo que dice la regla. <paramref name="previa"/> = antes de <see cref="ReglaReferenciaContieneAlbaran"/>;
        /// <paramref name="actual"/> = después. Sin decisión, o si manda otro criterio, <paramref name="actual"/> tal cual. Si la hermana ha
        /// decidido otro pedido, ninguna: la previa con la explicación en cada candidato.
        /// </summary>
        public static AsignacionPedidoCompra Completar(AsignacionPedidoCompra previa, AsignacionPedidoCompra actual, IEnumerable<string> referencias,
            string agencia, DateTime recibido, string mensajeId, IEnumerable<EnvioConOrden> envios, IEnumerable<AvisoConAlbaran> avisos,
            IEnumerable<PedidoCompraEnAire> enAire)
        {
            List<CandidatoPedidoCompra> anteriores = previa?.Candidatos ?? new List<CandidatoPedidoCompra>();
            if (anteriores.Any(c => MotivosQueMandan.Contains(c.Motivo ?? string.Empty)))
            {
                return actual;
            }
            List<string> proveedores = ReglaLineasAvisoSalida.Proveedores(previa);
            if (proveedores.Count != 1)
            {
                return actual;
            }
            ResultadoMismaOrdenProveedor decision = Decidir(referencias, agencia, proveedores[0], recibido, mensajeId, envios, avisos, enAire);
            if (decision?.Candidato == null)
            {
                return actual;
            }
            string clave = AsignadorPedidosCompra.Clave(decision.Candidato.Empresa, decision.Candidato.Pedido);
            CandidatoPedidoCompra porAlbaran = (actual?.Candidatos ?? new List<CandidatoPedidoCompra>())
                .FirstOrDefault(c => c.Motivo == AsignadorPedidosCompra.MOTIVO_ALBARAN_EN_REFERENCIA);
            if (porAlbaran != null)
            {
                if (AsignadorPedidosCompra.Clave(porAlbaran.Empresa, porAlbaran.Pedido) == clave)
                {
                    return actual; // dicen lo mismo: manda la hermana
                }
                string texto = TextoContradiccion(porAlbaran.Explicacion ?? $"El albarán apunta al pedido {porAlbaran.Pedido}.", decision.Explicacion);
                return new AsignacionPedidoCompra
                {
                    ProveedorPropuesto = previa.ProveedorPropuesto,
                    Candidatos = anteriores.Select(c => new CandidatoPedidoCompra
                    {
                        Empresa = c.Empresa, Pedido = c.Pedido, Proveedor = c.Proveedor, Motivo = c.Motivo, Explicacion = texto
                    }).ToList()
                };
            }
            List<CandidatoPedidoCompra> porConfirmacion = anteriores.Where(c => c.Motivo == AsignadorPedidosCompra.MOTIVO_PEDIDO_PROVEEDOR).ToList();
            if (porConfirmacion.Any() && !porConfirmacion.Any(c => AsignadorPedidosCompra.Clave(c.Empresa, c.Pedido) == clave))
            {
                return actual; // la confirmación del proveedor dice otra cosa: no se elige a ciegas
            }
            return new AsignacionPedidoCompra { ProveedorPropuesto = decision.Candidato.Proveedor, Candidatos = new List<CandidatoPedidoCompra> { decision.Candidato } };
        }
    }
}
