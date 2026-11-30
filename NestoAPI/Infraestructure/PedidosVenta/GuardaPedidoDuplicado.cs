using NestoAPI.Infraestructure.Exceptions;
using NestoAPI.Models.PedidosVenta;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using System.Web.Http;
using System.Web.Http.Results;

namespace NestoAPI.Infraestructure.PedidosVenta
{
    /// <summary>
    /// Pedidos 932041 y 932042 (30/11/26): el mismo usuario mandó dos veces el MISMO pedido desde la plantilla de Nesto, el segundo
    /// unos 5 s después del primero, cuando el primero aún no había contestado (tardó 12 s). Salieron dos pedidos idénticos.
    ///
    /// La guarda de <c>POST api/PedidosVenta</c> (solo el endpoint HTTP; los caminos internos que llaman a
    /// <c>PedidosVentaController.PostPedidoVenta</c> —tienda online, autorizaciones, ampliaciones— no pasan por aquí):
    /// - Huella del pedido (<see cref="Huella"/>): empresa, cliente, contacto, usuario y todo lo que distingue dos pedidos legítimos.
    /// - Si llega la misma huella mientras la primera está EN CURSO, la segunda ESPERA (hasta <see cref="ESPERA_MAXIMA"/>) y devuelve lo
    ///   mismo que la primera (201 con el mismo pedido): el cliente abre el pedido ya creado. Si la primera termina mal, la segunda
    ///   pasa con normalidad. Si la espera se agota, 409 <see cref="CODIGO_DUPLICADO"/> (no se crea otro).
    /// - Si llega dentro de <see cref="VENTANA"/> desde que la primera TERMINÓ bien, devuelve lo mismo que la primera, sin crear nada.
    /// - Pasada la ventana, se crea otro pedido con normalidad (quien de verdad quiere dos iguales).
    ///
    /// Límite: el registro vive en la memoria del proceso. Con IIS de un solo worker (lo de aquí) cubre todos los casos; en una granja
    /// o un jardín web (varios procesos) cada proceso tendría el suyo, y un reciclado del grupo de aplicaciones lo vacía.
    /// </summary>
    public sealed class GuardaPedidoDuplicado
    {
        /// <summary>Tras terminar bien el primero, durante cuánto tiempo el mismo pedido del mismo usuario devuelve el ya creado.</summary>
        public static readonly TimeSpan VENTANA = TimeSpan.FromSeconds(60);

        /// <summary>Cuánto espera el repetido a que termine el primero (que tardó 12 s en el caso real).</summary>
        public static readonly TimeSpan ESPERA_MAXIMA = TimeSpan.FromSeconds(60);

        /// <summary>Un «en curso» que pasa de esto se da por perdido y se limpia (red de seguridad: nunca debería quedar uno).</summary>
        public static readonly TimeSpan CADUCIDAD_EN_CURSO = TimeSpan.FromMinutes(10);

        public const string CODIGO_DUPLICADO = "PEDIDO_DUPLICADO";

        public const string PREFIJO_TRAZA = "[Pedido duplicado]";

        /// <summary>La del proceso (la que usa el endpoint).</summary>
        public static GuardaPedidoDuplicado Compartida { get; } = new GuardaPedidoDuplicado(() => DateTime.UtcNow);

        private readonly ConcurrentDictionary<string, Entrada> entradas = new ConcurrentDictionary<string, Entrada>();
        private readonly Func<DateTime> ahora;

        public GuardaPedidoDuplicado(Func<DateTime> ahora)
        {
            this.ahora = ahora ?? (() => DateTime.UtcNow);
        }

        internal int Count => entradas.Count;

        /// <summary>
        /// Crea el pedido con <paramref name="crear"/> salvo que el mismo (misma huella) ya esté en curso o recién creado. El repetido
        /// recibe <paramref name="repetir"/> con el pedido de la primera y se anota con <paramref name="avisar"/> (mensaje para ELMAH).
        /// </summary>
        public async Task<IHttpActionResult> Ejecutar(string huella, Func<Task<IHttpActionResult>> crear,
            Func<PedidoVentaDTO, IHttpActionResult> repetir, Action<string> avisar, TimeSpan? esperaMaxima = null)
        {
            if (string.IsNullOrEmpty(huella))
            {
                return await crear().ConfigureAwait(true);
            }
            TimeSpan espera = esperaMaxima ?? ESPERA_MAXIMA;
            while (true)
            {
                Limpiar();
                var nueva = new Entrada(ahora());
                Entrada existente = entradas.GetOrAdd(huella, nueva);
                if (ReferenceEquals(existente, nueva))
                {
                    return await CrearComoPrimera(huella, nueva, crear).ConfigureAwait(true);
                }

                if (existente.Fin.HasValue)
                {
                    if (ahora() - existente.Fin.Value > VENTANA)
                    {
                        _ = entradas.TryUpdate(huella, nueva, existente);
                        if (entradas.TryGetValue(huella, out Entrada actual) && ReferenceEquals(actual, nueva))
                        {
                            return await CrearComoPrimera(huella, nueva, crear).ConfigureAwait(true);
                        }
                        continue;
                    }
                    PedidoVentaDTO yaCreado = existente.Resultado.Task.Result;
                    avisar?.Invoke(MensajeTraza(yaCreado, enCurso: false, ahora() - existente.Inicio));
                    return repetir(yaCreado);
                }

                Task terminado = await Task.WhenAny(existente.Resultado.Task, Task.Delay(espera)).ConfigureAwait(true);
                if (!ReferenceEquals(terminado, existente.Resultado.Task))
                {
                    avisar?.Invoke($"{PREFIJO_TRAZA} El mismo pedido sigue en curso tras {espera.TotalSeconds:0} s de espera: no se crea otro (409).");
                    throw new NestoBusinessException(
                        "Este mismo pedido ya se está creando desde hace un momento y todavía no ha terminado. No se ha creado otro: " +
                        "espere un poco y búsquelo en la lista de pedidos del cliente antes de volver a intentarlo.",
                        new ErrorContext { ErrorCode = CODIGO_DUPLICADO })
                    { StatusCode = HttpStatusCode.Conflict };
                }
                PedidoVentaDTO pedidoPrimera = existente.Resultado.Task.Result;
                if (pedidoPrimera == null)
                {
                    continue; // la primera falló: esta pasa con normalidad (o espera a otra que haya cogido el relevo)
                }
                avisar?.Invoke(MensajeTraza(pedidoPrimera, enCurso: true, ahora() - existente.Inicio));
                return repetir(pedidoPrimera);
            }
        }

        private async Task<IHttpActionResult> CrearComoPrimera(string huella, Entrada entrada, Func<Task<IHttpActionResult>> crear)
        {
            IHttpActionResult resultado;
            try
            {
                resultado = await crear().ConfigureAwait(true);
            }
            catch
            {
                Soltar(huella, entrada);
                throw;
            }
            PedidoVentaDTO creado = PedidoCreado(resultado);
            if (creado == null)
            {
                Soltar(huella, entrada);
                return resultado;
            }
            // Primero el resultado y luego Fin: quien vea Fin ya tiene el pedido sin esperar
            _ = entrada.Resultado.TrySetResult(creado);
            entrada.Fin = ahora();
            return resultado;
        }

        private void Soltar(string huella, Entrada entrada)
        {
            _ = ((ICollection<KeyValuePair<string, Entrada>>)entradas).Remove(new KeyValuePair<string, Entrada>(huella, entrada));
            _ = entrada.Resultado.TrySetResult(null);
        }

        /// <summary>Quita las terminadas fuera de la ventana y las «en curso» perdidas.</summary>
        internal void Limpiar()
        {
            DateTime momento = ahora();
            foreach (KeyValuePair<string, Entrada> par in entradas)
            {
                Entrada e = par.Value;
                bool caducada = e.Fin.HasValue ? momento - e.Fin.Value > VENTANA : momento - e.Inicio > CADUCIDAD_EN_CURSO;
                if (caducada)
                {
                    _ = ((ICollection<KeyValuePair<string, Entrada>>)entradas).Remove(par);
                }
            }
        }

        /// <summary>El pedido de una respuesta 201 del POST (la única que se recuerda); null en cualquier otra.</summary>
        internal static PedidoVentaDTO PedidoCreado(IHttpActionResult resultado)
            => resultado is CreatedAtRouteNegotiatedContentResult<PedidoVentaDTO> creado && creado.Content != null && creado.Content.numero != 0
                ? creado.Content
                : null;

        internal static string MensajeTraza(PedidoVentaDTO pedido, bool enCurso, TimeSpan desdeLaPrimera)
            => $"{PREFIJO_TRAZA} Pedido {pedido?.numero} del cliente {pedido?.cliente?.Trim()}/{pedido?.contacto?.Trim()} " +
               $"({pedido?.Lineas?.Count ?? 0} líneas): el mismo usuario lo ha vuelto a mandar " +
               (enCurso ? "mientras el primero seguía en curso" : "recién creado") +
               $" ({desdeLaPrimera.TotalSeconds:0.#} s desde el primero). No se crea otro: se devuelve el {pedido?.numero}.";

        /// <summary>
        /// La huella del pedido que llega (antes de que la API lo toque). Pura. Dos pedidos con cualquier diferencia en las líneas
        /// (producto, cantidad, precio, descuentos, tipo, almacén, oferta, texto, curso, cupón, cheque) o en la cabecera que los hace
        /// distintos (P.O., comentarios, presupuesto, nota de entrega, ruta, forma y plazos de pago, modo de servicio, fecha, prepagos)
        /// dan huellas distintas. El orden de las líneas no cuenta. Null si no hay pedido o usuario.
        /// </summary>
        public static string Huella(PedidoVentaDTO pedido, string usuario)
        {
            if (pedido == null || string.IsNullOrWhiteSpace(usuario))
            {
                return null;
            }
            var texto = new StringBuilder();
            void Campo(object valor)
            {
                _ = texto.Append(Normalizar(valor)).Append('\u001f');
            }
            Campo(usuario.Trim().ToUpperInvariant());
            Campo(pedido.Usuario?.Trim().ToUpperInvariant());
            Campo(pedido.empresa);
            Campo(pedido.cliente);
            Campo(pedido.contacto);
            Campo(pedido.EsPresupuesto);
            Campo(pedido.notaEntrega);
            Campo(pedido.suPedido);
            Campo(pedido.comentarios);
            Campo(pedido.comentarioPicking);
            Campo(pedido.ruta);
            Campo(pedido.formaPago);
            Campo(pedido.plazosPago);
            Campo(pedido.modoServicio);
            Campo(pedido.servirJunto);
            Campo(pedido.fecha?.Date);
            Campo(pedido.serie);
            Campo(pedido.ccc);
            Campo(pedido.iva);
            Campo(pedido.Prepagos == null ? null : string.Join("|", pedido.Prepagos
                .Select(p => Normalizar(p?.Importe) + "~" + Normalizar(p?.CuentaContable) + "~" + Normalizar(p?.ConceptoAdicional))
                .OrderBy(s => s, StringComparer.Ordinal)));
            IEnumerable<string> lineas = (pedido.Lineas ?? Enumerable.Empty<LineaPedidoVentaDTO>())
                .Select(HuellaLinea)
                .OrderBy(s => s, StringComparer.Ordinal);
            _ = texto.Append('\u001e').Append(string.Join("\u001e", lineas));

            using (SHA256 sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes(texto.ToString()));
                return string.Concat(hash.Select(b => b.ToString("x2", CultureInfo.InvariantCulture)));
            }
        }

        private static string HuellaLinea(LineaPedidoVentaDTO l)
        {
            if (l == null)
            {
                return string.Empty;
            }
            return string.Join("~", new[]
            {
                Normalizar(l.tipoLinea), Normalizar(l.Producto), Normalizar(l.Cantidad), Normalizar(l.PrecioUnitario),
                Normalizar(l.DescuentoLinea), Normalizar(l.DescuentoProducto), Normalizar(l.AplicarDescuento), Normalizar(l.almacen),
                Normalizar(l.oferta), Normalizar(l.texto), Normalizar(l.EventoId), Normalizar(l.ModalidadEvento), Normalizar(l.CodigoCupon),
                Normalizar(l.EsChequeRegalo), Normalizar(l.formaVenta), Normalizar(l.iva), Normalizar(l.fechaEntrega.Date)
            });
        }

        private static string Normalizar(object valor)
        {
            switch (valor)
            {
                case null:
                    return "∅";
                case string s:
                    return s.Trim();
                case decimal d:
                    return d.ToString("0.############", CultureInfo.InvariantCulture);
                case DateTime f:
                    return f.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                case bool b:
                    return b ? "1" : "0";
                case IFormattable formateable:
                    return formateable.ToString(null, CultureInfo.InvariantCulture);
                default:
                    return valor.ToString();
            }
        }

        private sealed class Entrada
        {
            public Entrada(DateTime inicio)
            {
                Inicio = inicio;
            }

            public DateTime Inicio { get; }

            /// <summary>Cuándo terminó bien (null mientras está en curso).</summary>
            public DateTime? Fin { get; set; }

            /// <summary>El pedido creado; null si la primera falló.</summary>
            public TaskCompletionSource<PedidoVentaDTO> Resultado { get; } =
                new TaskCompletionSource<PedidoVentaDTO>(TaskCreationOptions.RunContinuationsAsynchronously);
        }
    }
}
