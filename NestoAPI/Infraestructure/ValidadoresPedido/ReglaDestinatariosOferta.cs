using NestoAPI.Infraestructure.Sincronizacion.OfertasTienda;
using NestoAPI.Models;
using NestoAPI.Models.PedidosVenta;
using System;
using System.Collections.Generic;
using System.Linq;

namespace NestoAPI.Infraestructure.ValidadoresPedido
{
    /// <summary>
    /// Ofertas para profesionales (Carlos 16/12/26): los valores de <c>OfertasPermitidas.Destinatarios</c> («Para quién», fuera del EDMX,
    /// Scripts/OfertasPermitidas_Destinatarios.sql) y sus mensajes.
    /// </summary>
    public static class DestinatariosOferta
    {
        /// <summary>En la entrada (POST/PUT): quitar el «Para quién» (vuelve a sin valor = vale para todos, como hoy).</summary>
        public const byte SIN_ELEGIR = 0;
        public const byte SOLO_PROFESIONALES = 1;
        public const byte PROFESIONALES_Y_PUBLICO = 2;

        public const string MENSAJE_NO_VALIDO = "«Para quién» tiene que ser 1 (solo profesionales) o 2 (profesionales y público); 0 lo deja sin elegir.";
        public const string MENSAJE_WEB_SIN_DESTINATARIOS = "Para poner la oferta en la web, elija antes para quién es: solo profesionales, o profesionales y público.";
        public const string MENSAJE_DENEGADA = "Una oferta denegada vale para todos los clientes: no puede ser solo para profesionales ni para profesionales y público. Deje «Para quién» sin elegir.";
        public const string MENSAJE_AUDIENCIA_CONTRADICE = "La audiencia de la web que ha llegado no coincide con «Para quién» ni con «En la web»: en la web la oferta solo puede ir a quien es.";

        /// <summary>null (no tocar), 0 (quitar), 1 o 2.</summary>
        public static bool EsValidoEnEntrada(byte? destinatarios) => !destinatarios.HasValue || destinatarios.Value <= PROFESIONALES_Y_PUBLICO;
    }

    /// <summary>
    /// Lo que se guarda de una oferta fuera del EDMX para su público: el «Para quién» (<see cref="Destinatarios"/>, null = sin elegir = vale
    /// para todos) y lo que viaja a la web (<see cref="Audiencia"/>: 0, o igual a <see cref="Destinatarios"/>).
    /// </summary>
    public class PublicoOferta
    {
        public PublicoOferta()
        {
        }

        public PublicoOferta(byte? destinatarios, byte audiencia)
        {
            Destinatarios = destinatarios;
            Audiencia = audiencia;
        }

        public byte? Destinatarios { get; set; }
        public byte Audiencia { get; set; }
        public bool EnLaWeb => Audiencia > AudienciasOferta.NINGUNA;

        public static PublicoOferta Ninguno() => new PublicoOferta(null, AudienciasOferta.NINGUNA);
    }

    /// <summary>El público que queda tras un POST/PUT, o el motivo del 400.</summary>
    public class ResultadoPublicoOferta
    {
        public PublicoOferta Publico { get; set; }
        /// <summary>False si la petición no trae ninguno de los tres campos (PUT: no se toca nada).</summary>
        public bool Cambia { get; set; }
        public string Error { get; set; }
    }

    /// <summary>
    /// Ofertas para profesionales (Carlos 16/12/26). Dos datos separados de una oferta N+M (OfertasPermitidas):
    /// <list type="number">
    /// <item>«Para quién» (<c>Destinatarios</c>): 1 = solo profesionales, 2 = profesionales y público, null = sin elegir (vale para todos,
    /// como hoy). Cuenta en todas partes: validación del pedido, sugerencias de la plantilla y web.</item>
    /// <item>«En la web» (sí/no). Para ponerla hay que haber elegido el «Para quién»; lo que viaja a la tienda sigue siendo
    /// <c>Audiencia</c> (0 / 1 / 2), que es SIEMPRE 0 o igual a <c>Destinatarios</c>.</item>
    /// </list>
    /// <para>Una oferta solo para profesionales no vale en un pedido de público final (<see cref="Clientes.ReglaPublicoFinal"/>): no se
    /// filtra en la lectura de la tabla sino al decidir con el cliente (<see cref="ParaElCliente"/>). No es una denegación expresa: se pide
    /// autorización como con cualquier otra oferta no permitida. Las ofertas de un cliente concreto y las DENEGACIONES no tienen destinatarios:
    /// valen para todos.</para>
    /// Pura salvo <see cref="ParaElPedido"/>, que pregunta el estado del cliente al servicio de precios solo si hace falta.
    /// </summary>
    public static class ReglaDestinatariosOferta
    {
        /// <summary>
        /// El «Para quién» que cuenta: el guardado o, si no lo tiene (una API anterior que solo escribe la audiencia de la web), el de la web
        /// (1/2 implica el «Para quién»). Null = vale para todos.
        /// </summary>
        public static byte? Efectivos(byte? destinatarios, byte audiencia)
        {
            if (destinatarios.HasValue && destinatarios.Value != DestinatariosOferta.SIN_ELEGIR)
            {
                return destinatarios;
            }
            return audiencia > AudienciasOferta.NINGUNA ? audiencia : (byte?)null;
        }

        /// <summary>¿Esta fila es una autorización general que la marca deja solo para profesionales? (las de cliente y las denegaciones, nunca).</summary>
        public static bool EsSoloProfesionales(OfertaPermitida oferta, Func<OfertaPermitida, bool> marcadaSoloProfesionales)
            => oferta != null && !oferta.Denegar && string.IsNullOrWhiteSpace(oferta.Cliente)
               && marcadaSoloProfesionales != null && marcadaSoloProfesionales(oferta);

        /// <summary>
        /// Las reglas que valen para este cliente: todas, quitando las autorizaciones generales solo para profesionales si el cliente es de
        /// público final. <paramref name="esPublicoFinal"/> solo se llama si alguna regla lleva la marca (así no se lee el cliente si no hace falta).
        /// </summary>
        public static List<OfertaPermitida> ParaElCliente(IEnumerable<OfertaPermitida> reglas, Func<bool> esPublicoFinal,
            Func<OfertaPermitida, bool> marcadaSoloProfesionales)
        {
            List<OfertaPermitida> lista = (reglas ?? Enumerable.Empty<OfertaPermitida>()).Where(o => o != null).ToList();
            if (!lista.Any(o => EsSoloProfesionales(o, marcadaSoloProfesionales)))
            {
                return lista;
            }
            if (esPublicoFinal == null || !esPublicoFinal())
            {
                return lista;
            }
            return lista.Where(o => !EsSoloProfesionales(o, marcadaSoloProfesionales)).ToList();
        }

        /// <summary>
        /// <see cref="ParaElCliente"/> con el cliente y el contacto del pedido: el estado lo lee el servicio de precios
        /// (<see cref="IServicioPrecios.EsPublicoFinal"/>, una vez por pedido con <see cref="ServicioPreciosCacheado"/>) y la marca sale de
        /// <see cref="OfertasSoloProfesionales"/> (una lectura cada 5 minutos para todas las ofertas).
        /// </summary>
        public static List<OfertaPermitida> ParaElPedido(IEnumerable<OfertaPermitida> reglas, PedidoVentaDTO pedido, IServicioPrecios servicio)
            // Un pedido de la tienda online no se vuelve a filtrar: la tienda ya decidió por el grupo del cliente a quién enseñaba la oferta
            // y el pedido viene cobrado con ella. El genérico de la tienda (31517) tiene la ficha en estado 8.
            => ParaElCliente(reglas, () => pedido != null && servicio != null && !VigenciaPedidoTienda.EsPedidoTiendaOnline(pedido)
                    && servicio.EsPublicoFinal(pedido.cliente, pedido.contacto),
                OfertasSoloProfesionales.EsSoloProfesionales);

        /// <summary>Lo mismo con un cliente y contacto sueltos (la plantilla, al pedir el precio).</summary>
        public static List<OfertaPermitida> ParaElCliente(IEnumerable<OfertaPermitida> reglas, string cliente, string contacto, IServicioPrecios servicio)
            => ParaElCliente(reglas, () => servicio != null && servicio.EsPublicoFinal(cliente, contacto),
                OfertasSoloProfesionales.EsSoloProfesionales);

        /// <summary>El motivo, de usted, cuando una oferta se rechaza solo por ser para profesionales.</summary>
        public static string MotivoSoloProfesionales(OfertaPermitida oferta, string producto)
        {
            string nm = oferta == null ? string.Empty : $" {oferta.CantidadConPrecio}+{oferta.CantidadRegalo}";
            return $"La oferta{nm} del producto {producto?.Trim()} es solo para profesionales y el cliente es de público final: " +
                "no se puede hacer sin autorización.";
        }

        /// <summary>
        /// Lo que queda tras un POST/PUT de una oferta (las dos pantallas de ofertas). <paramref name="actual"/> = lo guardado (POST: nada).
        /// <list type="bullet">
        /// <item><paramref name="destinatarios"/>: null = no tocar, 0 = quitar, 1 / 2.</item>
        /// <item><paramref name="enLaWeb"/>: null = no tocar.</item>
        /// <item><paramref name="audiencia"/>: clientes que aún mandan solo la audiencia (0/1/2). 1/2 pone el «Para quién» y la pone en la
        /// web; 0 la quita de la web sin borrar el «Para quién». Si contradice a los otros dos campos, 400.</item>
        /// </list>
        /// Errores: «En la web» sin «Para quién»; denegada con «Para quién» (si lo trae la petición; si lo tenía guardado, se quita: una
        /// denegación vale para todos) o en la web; valores fuera de rango.
        /// </summary>
        public static ResultadoPublicoOferta Resolver(PublicoOferta actual, byte? destinatarios, bool? enLaWeb, byte? audiencia, bool denegar)
        {
            actual = actual ?? PublicoOferta.Ninguno();
            if (!DestinatariosOferta.EsValidoEnEntrada(destinatarios))
            {
                return Error(DestinatariosOferta.MENSAJE_NO_VALIDO);
            }
            if (!AudienciasOferta.EsValida(audiencia))
            {
                return Error(AudienciasOferta.MENSAJE_NO_VALIDA);
            }

            byte? para = Efectivos(actual.Destinatarios, actual.Audiencia);
            bool web = actual.EnLaWeb;
            bool cambia = destinatarios.HasValue || enLaWeb.HasValue || audiencia.HasValue;

            if (destinatarios.HasValue)
            {
                para = destinatarios.Value == DestinatariosOferta.SIN_ELEGIR ? (byte?)null : destinatarios.Value;
            }
            if (enLaWeb.HasValue)
            {
                web = enLaWeb.Value;
            }
            if (audiencia.HasValue)
            {
                if (audiencia.Value == AudienciasOferta.NINGUNA)
                {
                    if (enLaWeb == true)
                    {
                        return Error(DestinatariosOferta.MENSAJE_AUDIENCIA_CONTRADICE);
                    }
                    web = false;
                }
                else
                {
                    bool contradiceDestinatarios = destinatarios.HasValue && destinatarios.Value != audiencia.Value;
                    if (contradiceDestinatarios || enLaWeb == false)
                    {
                        return Error(DestinatariosOferta.MENSAJE_AUDIENCIA_CONTRADICE);
                    }
                    para = audiencia.Value;
                    web = true;
                }
            }

            if (denegar)
            {
                if (web)
                {
                    // NestoAPI#877: una denegación no autoriza nada, así que no hay nada que publicar en la web (el mensaje de siempre).
                    return Error(AudienciasOferta.MENSAJE_DENEGADA);
                }
                if (destinatarios.HasValue && destinatarios.Value != DestinatariosOferta.SIN_ELEGIR)
                {
                    return Error(DestinatariosOferta.MENSAJE_DENEGADA);
                }
                if (para.HasValue)
                {
                    // Lo tenía guardado y ahora es una denegación (un Nesto que no manda el campo): se quita, una denegación vale para todos.
                    para = null;
                    cambia = true;
                }
            }

            if (web && !para.HasValue)
            {
                return Error(DestinatariosOferta.MENSAJE_WEB_SIN_DESTINATARIOS);
            }

            return new ResultadoPublicoOferta
            {
                Cambia = cambia,
                Publico = new PublicoOferta(para, web ? para.Value : AudienciasOferta.NINGUNA)
            };
        }

        private static ResultadoPublicoOferta Error(string mensaje) => new ResultadoPublicoOferta { Error = mensaje };
    }
}
