using System;
using M = NestoAPI.Models.Constantes.Pedidos.ModosFacturacion;

namespace NestoAPI.Infraestructure.PedidosVenta
{
    /// <summary>NestoAPI#926: qué hace el PUT del pedido con los plazos de pago y el modo de facturación al guardar la cabecera.</summary>
    public sealed class DecisionPlazosModoFacturacion
    {
        /// <summary>Los plazos cambian (sin contar los espacios): PlazosPago va en el SET y el disparador trgCabPedidoVtaUpd actúa.
        /// Sin cambios NO va en el SET, y el disparador no hace nada.</summary>
        public bool PlazosCambian { get; set; }
        /// <summary>El modo que se guarda (ya corregido si hacía falta).</summary>
        public byte ModoFacturacion { get; set; }
        /// <summary>Su derivado: solo «al completar» es MantenerJunto.</summary>
        public bool MantenerJunto { get; set; }
        /// <summary>El cliente no informó el modo, quedaba «por entregas» y los plazos obligan a una sola factura: pasa a «al completar»
        /// (lo que hasta hoy hacía el disparador en cada guardado).</summary>
        public bool ModoCorregido { get; set; }
        /// <summary>Los plazos cambian a unos de la ficha con «al completar»: el disparador pondrá MantenerJunto = 0 (y, encadenado,
        /// ModoFacturacion = 1), así que tras el SaveChanges, en la misma transacción, se vuelve a escribir el modo elegido.</summary>
        public bool ReescribirModoTrasGuardar { get; set; }
    }

    /// <summary>
    /// NestoAPI#926 (incidencia 1685, pedido 933207): el PUT marcaba la cabecera entera como modificada, así que PlazosPago iba siempre en el
    /// SET y el bloque <c>if update(PlazosPago)</c> de trgCabPedidoVtaUpd ponía MantenerJunto = 0 con plazos de la ficha (y
    /// trgCabPedidoVtaModoFacturacion, ModoFacturacion = 1): «Al completar el pedido» se perdía en cada guardado. La regla, pura:
    /// <list type="number">
    /// <item>Plazos sin cambios (Trim) → PlazosPago fuera del SET; el disparador no actúa.</item>
    /// <item>La protección contraria se conserva en la API: plazos que NO son de la ficha (salvo contado, CR y fin de mes,
    ///   <see cref="ModosFacturacionPermitidos.PlazosExigenUnaSolaFactura"/>) van en una sola factura. Con el modo informado ya lo rechaza
    ///   <see cref="ModosFacturacionPermitidos.MotivoRechazo"/>; sin informar y «por entregas», pasa a «al completar».</item>
    /// <item>Plazos que cambian a unos de la ficha con «al completar» → reescribir el modo tras guardar.</item>
    /// </list>
    /// Nada sobre plazos de varios vencimientos (pendiente de decidir).
    /// </summary>
    public static class ReglaPlazosModoFacturacion
    {
        /// <summary>Los char de la BD llegan con relleno: se compara sin espacios. Un cambio de mayúsculas sí cuenta (se escribe).</summary>
        public static bool PlazosCambian(string antes, string despues) =>
            !string.Equals((antes ?? string.Empty).Trim(), (despues ?? string.Empty).Trim(), StringComparison.Ordinal);

        /// <param name="plazosAntes">Los plazos guardados en la BD antes del PUT.</param>
        /// <param name="plazosDespues">Los que se van a guardar (tras NormalizarPedidoSiIvaNull, que puede cambiarlos).</param>
        /// <param name="periodoFacturacion">El periodo que se va a guardar.</param>
        /// <param name="modoInformado">El cliente mandó modoFacturacion (antes de normalizar).</param>
        /// <param name="modoFacturacion">El modo ya normalizado.</param>
        /// <param name="mantenerJunto">Su derivado, ya normalizado.</param>
        /// <param name="plazosSonDeLaFicha">La misma pregunta que el disparador (CondPagoClientes del contacto de cobro). Solo se llama si hace falta.</param>
        public static DecisionPlazosModoFacturacion Decidir(string plazosAntes, string plazosDespues, string periodoFacturacion,
            bool modoInformado, byte modoFacturacion, bool mantenerJunto, Func<bool> plazosSonDeLaFicha)
        {
            bool? ficha = null;
            bool EsDeLaFicha() => (ficha ?? (ficha = plazosSonDeLaFicha != null && plazosSonDeLaFicha())).Value;

            var decision = new DecisionPlazosModoFacturacion
            {
                PlazosCambian = PlazosCambian(plazosAntes, plazosDespues),
                ModoFacturacion = modoFacturacion,
                MantenerJunto = mantenerJunto
            };

            // Lo que hacía el disparador con «por entregas»: MantenerJunto = 1 y, encadenado, ModoFacturacion = 2. El 3 lo respetaba.
            if (!modoInformado && modoFacturacion == M.POR_ENTREGAS && !mantenerJunto
                && ModosFacturacionPermitidos.PlazosExigenUnaSolaFactura(plazosDespues, periodoFacturacion, plazosSonDeLaFicha: false)
                && !EsDeLaFicha())
            {
                decision.ModoFacturacion = M.AL_COMPLETAR;
                decision.MantenerJunto = true;
                decision.ModoCorregido = true;
            }

            decision.ReescribirModoTrasGuardar = decision.PlazosCambian && decision.ModoFacturacion == M.AL_COMPLETAR && EsDeLaFicha();
            return decision;
        }

        /// <summary>Tipo del aviso al usuario cuando la API cambia el modo de facturación por los plazos.</summary>
        public const string TIPO_AVISO_MODO_CORREGIDO = "ModoFacturacionPorPlazos";
        /// <summary>Tipo del aviso al usuario cuando, tras guardar, el modo de la BD no es el que se quiso guardar.</summary>
        public const string TIPO_AVISO_MODO_NO_GUARDADO = "ModoFacturacionNoGuardado";
        /// <summary>Prefijo de la entrada de ELMAH de la red de seguridad.</summary>
        public const string PREFIJO_ELMAH_NO_GUARDADO = "[Modo de facturación no guardado]";

        /// <summary>
        /// Carlos 15/12/26 («no podemos cambiarlo sin más y que el usuario no se dé ni cuenta»): el mensaje de usted cuando la API ha pasado
        /// el modo a «al completar» por los plazos. Null si no lo ha cambiado, o si el pedido ya lo tenía así guardado (no se repite en cada
        /// guardado).
        /// </summary>
        /// <param name="modoEfectivoGuardado">El modo efectivo del pedido en la BD antes del PUT.</param>
        public static string MensajeModoCorregido(DecisionPlazosModoFacturacion decision, byte modoEfectivoGuardado)
        {
            if (decision == null || !decision.ModoCorregido || decision.ModoFacturacion == modoEfectivoGuardado)
            {
                return null;
            }
            return $"La facturación del pedido ha quedado en «{M.Nombre(decision.ModoFacturacion)}» y no en «{M.Nombre(M.POR_ENTREGAS)}»: " +
                "los plazos de pago no son los de la ficha del cliente, así que el pedido se factura de una vez.";
        }

        /// <summary>
        /// Encargo C de NestoAPI#926 (Carlos 15/12/26, «arregla todos los sitios»): los demás caminos que escriben PlazosPago (cambio de
        /// cliente, consulta de reembolso, plazos del fin de mes). Si el modo efectivo con que queda el pedido no es el que tenía, el mensaje
        /// de usted con el porqué; null si es el mismo.
        /// </summary>
        /// <param name="porque">La explicación, sin punto final (p. ej. «es la de la ficha del cliente nuevo»).</param>
        public static string MensajeModoCambiado(byte modoEfectivoAntes, byte modoEfectivoDespues, string porque)
        {
            if (modoEfectivoAntes == modoEfectivoDespues)
            {
                return null;
            }
            return $"La facturación del pedido ha pasado de «{M.Nombre(modoEfectivoAntes)}» a «{M.Nombre(modoEfectivoDespues)}»" +
                (string.IsNullOrWhiteSpace(porque) ? "." : $": {porque.Trim()}.");
        }

        /// <summary>
        /// Encargo C: guardar por EF una cabecera con plazos que pueden cambiar sin perder el modo elegido. Plazos iguales salvo el relleno
        /// → se deja el valor guardado (no van en el SET y el disparador no actúa). Si cambian con «al completar», el disparador pondría
        /// MantenerJunto = 0 (plazos de la ficha) y hay que reescribir el modo tras guardar, en la misma transacción. Pura.
        /// </summary>
        public static DecisionPlazosModoFacturacion DecidirConservando(string plazosAntes, string plazosDespues, byte modoFacturacion)
        {
            bool cambian = PlazosCambian(plazosAntes, plazosDespues);
            return new DecisionPlazosModoFacturacion
            {
                PlazosCambian = cambian,
                ModoFacturacion = modoFacturacion,
                MantenerJunto = M.EsAlCompletar(modoFacturacion),
                ReescribirModoTrasGuardar = cambian && M.EsAlCompletar(modoFacturacion)
            };
        }

        /// <summary>
        /// Encargo C: tras escribir los plazos por SQL (consulta de reembolso), ¿hay que volver a poner «al completar»? Solo si el pedido lo
        /// tenía, ya no lo tiene (el disparador, con plazos de la ficha) y no ha quedado al contado (al contado no puede ir junto,
        /// <see cref="MantenerJuntoContado"/>). El paso contrario (de «por entregas» a «al completar» con plazos que no son de la ficha)
        /// se deja: es la protección del disparador que también hace el PUT. Pura.
        /// </summary>
        public static bool ConservarAlCompletar(byte modoEfectivoAntes, byte modoEfectivoDespues, bool alContado)
            => M.EsAlCompletar(modoEfectivoAntes) && !M.EsAlCompletar(modoEfectivoDespues) && !alContado;

        /// <summary>
        /// Encargo C: lo que dejará el disparador al cambiar los plazos sin volver a escribir el modo. Con plazos de la ficha pone
        /// MantenerJunto = 0 (y, encadenado, «al completar» pasa a «por entregas»); con plazos que no son de la ficha pone MantenerJunto = 1
        /// salvo contado, CR y periodo FDM (<paramref name="exentoDeJuntar"/>). El 3 no lo toca. Pura.
        /// </summary>
        public static byte ModoTrasDisparador(byte modoEfectivo, bool plazosCambian, bool plazosSonDeLaFicha, bool exentoDeJuntar)
        {
            if (!plazosCambian || M.EsTodoAhora(modoEfectivo))
            {
                return modoEfectivo;
            }
            if (plazosSonDeLaFicha)
            {
                return M.EsAlCompletar(modoEfectivo) ? M.POR_ENTREGAS : modoEfectivo;
            }
            return exentoDeJuntar ? modoEfectivo : M.AL_COMPLETAR;
        }

        /// <summary>Encargo C: el porqué de <see cref="MensajeModoCambiado"/> cuando el modo cambia al cambiar los plazos de pago.</summary>
        public static string PorqueCambiaConLosPlazos(byte modoEfectivoDespues, bool alContado)
        {
            if (M.EsAlCompletar(modoEfectivoDespues))
            {
                return "los plazos de pago nuevos no son los de la ficha del cliente, así que el pedido se factura de una vez";
            }
            return alContado
                ? "un pedido al contado no puede ir «Al completar el pedido», se cobra en cada entrega"
                : "lo ha cambiado el programa al cambiar los plazos de pago";
        }

        /// <summary>
        /// La red de seguridad tras guardar: compara el modo efectivo que ha quedado en la BD con el que se quiso guardar. Null si coinciden
        /// (o si no hay fila que comparar); si no, el mensaje de usted para el usuario.
        /// </summary>
        public static string MensajeModoNoGuardado(byte modoQueSeQuiso, bool hayFila, byte? modoEnBd, bool mantenerJuntoEnBd)
        {
            if (!hayFila)
            {
                return null;
            }
            byte efectivoQueSeQuiso = M.Efectivo(modoQueSeQuiso, M.EsAlCompletar(modoQueSeQuiso));
            byte efectivoEnBd = M.Efectivo(modoEnBd, mantenerJuntoEnBd);
            if (efectivoEnBd == efectivoQueSeQuiso)
            {
                return null;
            }
            return $"La facturación del pedido ha quedado en «{M.Nombre(efectivoEnBd)}», no en «{M.Nombre(efectivoQueSeQuiso)}» como se pidió. " +
                "Revísela y, si se repite, avise a Informática.";
        }
    }
}
