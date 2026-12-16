using NestoAPI.Infraestructure.Clientes;
using NestoAPI.Models;
using System;

namespace NestoAPI.Infraestructure.PedidosVenta.Retencion
{
    /// <summary>
    /// Retención por NIF incorrecto (Carlos, 16/12/26): el interruptor, en ParametrosUsuario «(defecto)», clave
    /// <see cref="CLAVE"/>. Se lee en cada uso (se enciende y se apaga en ejecución, sin publicar). Sin fila, vacío o con otra
    /// cosa que «1» = apagado; si no se puede leer, apagado (el freno nunca para nada por un fallo suyo).
    /// </summary>
    public static class InterruptorRetencionNif
    {
        public const string CLAVE = "Clientes.RetenerNifIncorrecto";
        public const string VALOR_ENCENDIDO = "1";
        public const string VALOR_APAGADO = "0";

        /// <summary>Para los tests: sustituye la lectura de la fila (null = la base de datos).</summary>
        internal static Func<string> LeerSustituto { get; set; }

        /// <summary>LA REGLA del interruptor (pura): solo «1» enciende.</summary>
        public static bool Interpretar(string valor) => valor?.Trim() == VALOR_ENCENDIDO;

        public static bool Encendido()
        {
            try
            {
                return Interpretar(LeerSustituto != null ? LeerSustituto() : new Clientes.Embudo.ParametrosEmbudoDiarioEF().Leer(CLAVE));
            }
            catch
            {
                return false;
            }
        }
    }

    /// <summary>Lo que hace falta saber de un pedido para decidir si se retiene por el NIF (<see cref="ReglaRetencionNif.DebeRetener"/>).</summary>
    public class DatosRetencionNif
    {
        public bool InterruptorEncendido { get; set; }
        public EstadoValidacionNif? EstadoNif { get; set; }
        public string Empresa { get; set; }
        public string Cliente { get; set; }
        public string Iva { get; set; }
        public bool NotaEntrega { get; set; }
        public bool Presupuesto { get; set; }
        /// <summary>Alguna línea pendiente o en curso (sin albarán).</summary>
        public bool QuedaPendiente { get; set; }
        /// <summary>Lo pendiente suma en negativo: un abono (no sale ningún paquete que facturar).</summary>
        public bool EsAbono { get; set; }
    }

    /// <summary>
    /// Carlos, 16/12/26: no puede salir un paquete y quedarse la factura sin hacer. Con el NIF del cliente INCORRECTO (el censo de
    /// la AEAT lo rechaza) el pedido se queda RETENIDO (modo de servicio 5, con su fila en PedidosRetenidos) desde que se guarda o
    /// desde el picking, y no se libera a mano mientras el NIF siga mal; se libera solo cuando se corrige. LA REGLA, pura.
    /// <para>No se retienen: con el interruptor apagado; un NIF sin validar (AEAT caída, sin NIF, sin nombre, certificado caducado),
    /// correcto o extranjero (el país de la ficha lo decide: <see cref="ServicioValidacionNif.EstadoDe"/>); los clientes de factura
    /// simplificada (el 9500 incluido); la empresa espejo y los pedidos sin IVA, que acaban en ella (no tramita Verifactu); las notas
    /// de entrega (no se facturan); los presupuestos; los abonos (lo pendiente suma en negativo: no sale ningún paquete, y frenarlos dejaba a
    /// medias las copias y rectificativas); y lo que ya no tiene nada por albaranear.</para>
    /// </summary>
    public static class ReglaRetencionNif
    {
        /// <summary>Quien retiene y libera solo: así se distingue de una retención a mano.</summary>
        public const string USUARIO = "Sistema (NIF incorrecto)";
        /// <summary>El motivo de la retención empieza siempre así (la otra marca para distinguirla).</summary>
        public const string PREFIJO_MOTIVO = "NIF incorrecto: ";
        public const string MOTIVO_LIBERACION_CORREGIDO = "NIF corregido";
        public const string MOTIVO_LIBERACION_APAGADO = "Retención por NIF apagada";
        public const string MOTIVO_LIBERACION_NO_APLICA = "Ya no se retiene por el NIF";
        /// <summary>Tipo del aviso aditivo en la respuesta del POST/PUT del pedido (AvisosGrabacion / Avisos).</summary>
        public const string TIPO_AVISO = "PedidoRetenidoNifIncorrecto";

        public static bool DebeRetener(DatosRetencionNif datos)
        {
            if (datos == null || !datos.InterruptorEncendido || datos.EstadoNif != EstadoValidacionNif.Incorrecto)
            {
                return false;
            }
            return AplicaAlPedido(datos.Empresa, datos.Cliente, datos.Iva, datos.NotaEntrega, datos.Presupuesto, datos.QuedaPendiente, datos.EsAbono);
        }

        /// <summary>La parte de la regla que no depende del NIF ni del interruptor: ¿es un pedido que se factura con Verifactu?</summary>
        public static bool AplicaAlPedido(string empresa, string cliente, string iva, bool notaEntrega, bool presupuesto, bool quedaPendiente, bool esAbono = false)
        {
            string empresaLimpia = string.IsNullOrWhiteSpace(empresa) ? Constantes.Empresas.EMPRESA_POR_DEFECTO : empresa.Trim();
            return empresaLimpia == Constantes.Empresas.EMPRESA_POR_DEFECTO
                && !Constantes.ClientesEspeciales.EsClienteFacturaSimplificada(cliente)
                && !Traspasos.ServicioTraspasoEmpresa.VaAEmpresaEspejo(iva)
                && !notaEntrega
                && !presupuesto
                && quedaPendiente
                && !esAbono;
        }

        /// <summary>¿La retiene esta regla (y no una persona)?</summary>
        public static bool EsRetencionPorNif(RetencionPedidoDTO retencion)
            => retencion != null && (string.Equals(retencion.Usuario?.Trim(), USUARIO, StringComparison.OrdinalIgnoreCase)
                || (retencion.Motivo ?? string.Empty).TrimStart().StartsWith(PREFIJO_MOTIVO, StringComparison.OrdinalIgnoreCase));

        /// <summary>
        /// G (16/12/26): la factura solo se frena si aún no ha salido nada. Con algo albaranado el paquete ya salió: se factura y se
        /// avisa (antes, Verifactu:BloquearNifIncorrecto la frenaba siempre, y el albarán se quedaba sin factura).
        /// </summary>
        public static bool FrenaLaFactura(bool interruptorEncendido, EstadoValidacionNif? estado, bool algoAlbaranado)
            => interruptorEncendido && estado == EstadoValidacionNif.Incorrecto && !algoAlbaranado;

        /// <summary>El motivo guardado sin «NIF incorrecto: » delante (para decir «está retenido porque el NIF …»).</summary>
        public static string MotivoSinPrefijo(string motivo)
        {
            string limpio = (motivo ?? string.Empty).Trim();
            return limpio.StartsWith(PREFIJO_MOTIVO, StringComparison.OrdinalIgnoreCase) ? limpio.Substring(PREFIJO_MOTIVO.Length).TrimStart() : limpio;
        }

        public const string TIPO_AVISO_MODO = "ModoServicioRetenidoNif";

        /// <summary>
        /// El PUT de un pedido retenido por el NIF con un modo de servicio que no es el 5. El cliente (Nesto, NestoApp) puede tener el
        /// modo de antes en pantalla: el pedido se acaba de retener en el POST o en el PUT anterior. Sin esto, el siguiente guardado daba
        /// 400 «Libérelo con Liberar», y «Liberar» da 409 mientras el NIF siga mal: el pedido no se podía tocar. Con la retención del NIF
        /// el modo se queda en 5 (se ajusta el DTO) y, si pedía otro modo que el que recupera al liberarse, se le avisa. Con otra
        /// retención, null y lo de siempre. PURA salvo el DTO.
        /// </summary>
        public static AvisoPedidoDTO AjustarModoAlModificar(Models.PedidosVenta.PedidoVentaDTO pedido, byte? modoAlmacenado, RetencionPedidoDTO retencionViva)
        {
            if (pedido?.modoServicio == null || !Constantes.Pedidos.ModosServicio.EsRetenido(modoAlmacenado)
                || pedido.modoServicio.Value == Constantes.Pedidos.ModosServicio.RETENIDO || !EsRetencionPorNif(retencionViva))
            {
                return null;
            }
            byte modoPedido = pedido.modoServicio.Value;
            pedido.modoServicio = Constantes.Pedidos.ModosServicio.RETENIDO;
            if (retencionViva.ModoServicioAnterior == modoPedido)
            {
                return null; // el modo que tenía en pantalla: no pedía nada
            }
            string anterior = retencionViva.ModoServicioAnterior.HasValue
                ? $" Cuando se corrija, vuelve a «{Constantes.Pedidos.ModosServicio.Nombre(retencionViva.ModoServicioAnterior.Value)}»; cámbielo entonces si hace falta."
                : string.Empty;
            return new AvisoPedidoDTO
            {
                Tipo = TIPO_AVISO_MODO,
                Mensaje = $"El pedido {pedido.numero} sigue RETENIDO por el NIF del cliente: se ha guardado, pero el modo de servicio no se ha cambiado.{anterior}",
                Datos = new { Pedido = pedido.numero, ModoPedido = modoPedido, ModoAlLiberar = retencionViva.ModoServicioAnterior }
            };
        }

        private static string Nif(string nif) => string.IsNullOrWhiteSpace(nif) ? "(vacío)" : nif.Trim();
        private static string Cliente(string cliente) => cliente?.Trim();

        /// <summary>Qué hay que hacer, sin hablar del pedido (cursos, alta).</summary>
        public const string COMO_ARREGLARLO_FICHA = "Corrija el NIF en la ficha del cliente (o, si es un documento de otro país, elija en la ficha el país que lo expidió).";

        /// <summary>Qué hay que hacer, igual en todos los mensajes de un pedido.</summary>
        public const string COMO_ARREGLARLO = "Corrija el NIF en la ficha del cliente (o, si es un documento de otro país, elija en la ficha el país que lo expidió); " +
            "en cuanto quede bien, el pedido se libera solo y vuelve a su modo de servicio.";

        /// <summary>El motivo que queda en PedidosRetenidos (máximo 500).</summary>
        public static string MotivoRetencion(string cliente, string nif, string resultadoAeat)
        {
            string motivo = PREFIJO_MOTIVO + $"el NIF «{Nif(nif)}» del cliente {Cliente(cliente)} no está en el censo de la AEAT " +
                $"({(string.IsNullOrWhiteSpace(resultadoAeat) ? "NO IDENTIFICADO" : resultadoAeat.Trim())}) y no se le puede facturar. " + COMO_ARREGLARLO;
            return motivo.Length > ServicioRetencionPedidos.LONGITUD_MAXIMA_MOTIVO ? motivo.Substring(0, ServicioRetencionPedidos.LONGITUD_MAXIMA_MOTIVO) : motivo;
        }

        /// <summary>El 409 de «Liberar» mientras el NIF siga mal y el interruptor encendido.</summary>
        public static string MensajeNoSeLibera(int pedido, string cliente, string nif)
            => $"No se puede liberar el pedido {pedido}: el NIF «{Nif(nif)}» del cliente {Cliente(cliente)} no está en el censo de la AEAT " +
               "y no se le podría hacer la factura. " + COMO_ARREGLARLO;

        /// <summary>Lo que contestan el albarán, la etiqueta y el envío de un pedido de un cliente con el NIF incorrecto.</summary>
        public static string MensajeNoSale(int pedido, string cliente, string nif)
            => $"El pedido {pedido} está retenido por el NIF: el NIF «{Nif(nif)}» del cliente {Cliente(cliente)} no está en el censo de la AEAT. " +
               "No se puede enviar ni albaranear, porque luego no se le podría hacer la factura. " + COMO_ARREGLARLO;

        /// <summary>El aviso de la respuesta al guardar el pedido (y el texto de la campana).</summary>
        public static string TextoAvisoGuardado(int pedido, string cliente, string nif)
            => $"El pedido {pedido} se ha guardado, pero queda RETENIDO: el NIF «{Nif(nif)}» del cliente {Cliente(cliente)} no está en el censo de la AEAT " +
               "y no se le podría hacer la factura. Pida al cliente su NIF correcto (tal como figura en su DNI o CIF). " + COMO_ARREGLARLO;

        public static AvisoPedidoDTO AvisoGuardado(string empresa, int pedido, string cliente, string nif) => new AvisoPedidoDTO
        {
            Tipo = TIPO_AVISO,
            Mensaje = TextoAvisoGuardado(pedido, cliente, nif),
            Datos = new { Empresa = string.IsNullOrWhiteSpace(empresa) ? Constantes.Empresas.EMPRESA_POR_DEFECTO : empresa.Trim(), Pedido = pedido, Cliente = Cliente(cliente), Nif = nif?.Trim() }
        };

        /// <summary>El texto para avisar al elegir el cliente (GET …/EstadoNif), o null si no hay nada que avisar.</summary>
        public static string TextoAlElegirCliente(string cliente, string nif, bool retienePedidos, EstadoValidacionNif estado)
        {
            if (estado != EstadoValidacionNif.Incorrecto)
            {
                return null;
            }
            return retienePedidos
                ? $"El NIF «{Nif(nif)}» del cliente {Cliente(cliente)} no está en el censo de la AEAT: sus pedidos se guardarán, pero quedarán RETENIDOS " +
                  "(no saldrán ni se facturarán) hasta que se corrija. Pida al cliente su NIF correcto. " + COMO_ARREGLARLO
                : $"El NIF «{Nif(nif)}» del cliente {Cliente(cliente)} no está en el censo de la AEAT. Pida al cliente su NIF correcto y corríjalo en la ficha.";
        }

        /// <summary>El 400 del alta o de la ficha (I): un NIF sin formato español con el país en España.</summary>
        public static string MensajeNifSinFormatoEspanol(string nif)
            => $"El NIF «{Nif(nif)}» no tiene el formato de un NIF español (DNI, NIE o CIF). Si es un documento de otro país (pasaporte, documento " +
               "de identidad o NIF-IVA extranjero), elija en «País» el país que lo expidió; si es español, revíselo, porque tiene algún error.";
    }
}
