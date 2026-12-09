using NestoAPI.Models.PedidosVenta;
using System;
using System.Collections.Generic;
using System.Linq;

namespace NestoAPI.Infraestructure.PedidosVenta
{
    /// <summary>NestoAPI#693: qué hacer con un pedido después de recalcular su fecha de entrega a la agencia.</summary>
    public enum AccionPromesaRiesgo
    {
        /// <summary>Cumple su fecha y no estaba registrado: nada.</summary>
        Nada,
        /// <summary>Se retrasa o se queda sin fecha y no estaba registrado: se registra y se avisa.</summary>
        Registrar,
        /// <summary>Ya estaba registrado y ahora va peor (más tarde, o se queda sin fecha): se actualiza y se vuelve a avisar.</summary>
        Empeora,
        /// <summary>Ya estaba registrado y sigue igual (o algo mejor sin llegar a cumplir): se actualiza el texto, sin avisar.</summary>
        Actualizar,
        /// <summary>Estaba registrado y vuelve a cumplir la fecha, se ha servido o la fecha se ha renegociado.</summary>
        Resolver,
        /// <summary>
        /// Carlos (18/11/26): estaba registrado, sigue saliendo después de la prometida pero ya no falta nada (le ha llegado lo que
        /// faltaba: sale en el próximo picking). Se resuelve con la buena noticia («Faltaba X; llegó el martes 17/11. Sale el martes
        /// 17/11.») y, si ya se le había avisado, se le dice una sola vez. Después se queda en observación.
        /// </summary>
        YaLlego,
        /// <summary>
        /// Carlos (18/11/26): va tarde con todo en Algete y no estaba registrado: fila «en observación» (sin aviso) para saber desde cuándo.
        /// </summary>
        Observar,
        /// <summary>
        /// En observación y ya ha pasado un día laborable completo de Algete sin salir: se avisa al vendedor («Está todo en Algete desde
        /// el lunes 16/11 y sigue sin salir…»), una vez (y otra si empeora, como el resto).
        /// </summary>
        SigueSinSalir,
        /// <summary>
        /// Carlos (01/12/26, «Esperar a la reposición»): va tarde, pero TODO lo que falta viene de una tienda en la reposición de hoy o del
        /// siguiente día laborable (<see cref="ReglaEsperarReposicion"/>): fila «en observación» sin <see cref="RiesgoPromesa.TodoListoDesde"/>,
        /// sin aviso. Solo avisa si, al recalcular, el riesgo empeora o ya no es solo la reposición.
        /// </summary>
        EsperarReposicion
    }

    public class DecisionPromesaRiesgo
    {
        public AccionPromesaRiesgo Accion { get; set; }
        /// <summary>Con <see cref="AccionPromesaRiesgo.Resolver"/> y <see cref="AccionPromesaRiesgo.YaLlego"/>.</summary>
        public string MotivoResolucion { get; set; }
        /// <summary>
        /// Lo que hay que hacer DESPUÉS de resolver la fila vieja (Nada, Registrar u Observar): con la fecha renegociada se mira la
        /// nueva promesa como si fuera la primera vez; al llegar lo que faltaba o al acabar la observación, igual.
        /// </summary>
        public AccionPromesaRiesgo AccionTrasRenegociar { get; set; } = AccionPromesaRiesgo.Nada;
    }

    /// <summary>
    /// NestoAPI#693: la regla, pura. La fecha nueva es la que el motor de #606 dice HOY (<see cref="FechaEntregaAgenciaDTO.FechaEntregaAgencia"/>,
    /// la completa en «Todo junto» y la primera en el resto, la misma que se prometió al crear el pedido).
    /// <list type="bullet">
    /// <item>En riesgo: sin fecha, o con fecha posterior a la prometida. Un pedido sin nada que salga de Algete por agencia (sin
    /// desglose, p. ej. de tienda) no está en riesgo.</item>
    /// <item>Se avisa en el acto si falta algo fuera de Algete o lo retiene su fecha de entrega (<see cref="MereceAviso"/>). Si lo tiene todo en
    /// Algete, se observa y solo se avisa si pasa un día laborable completo de Algete sin salir (<see cref="ObservacionVencida"/>).</item>
    /// <item>Un pedido avisado no se vuelve a avisar salvo que empeore: de fecha a sin fecha, o a una fecha más tarde que la
    /// registrada.</item>
    /// <item>Se resuelve solo cuando vuelve a cumplir la fecha, se sirve (no queda nada pendiente), la fecha se renegocia (la
    /// prometida del pedido ya no es la registrada) o llega lo que faltaba.</item>
    /// </list>
    /// </summary>
    public static class EvaluadorPromesaRiesgo
    {
        public const string RESUELTO_CUMPLE = "Vuelve a cumplir la fecha prometida";
        public const string RESUELTO_SERVIDO = "Servido (no queda nada pendiente)";
        public const string RESUELTO_RENEGOCIADO = "Fecha prometida renegociada";
        public const string RESUELTO_LLEGO = "Ha llegado lo que faltaba";
        public const string RESUELTO_FIN_OBSERVACION = "Fin de la observación: ya falta algo";
        /// <summary>Carlos (01/12/26): esperaba una reposición y ya no es solo eso (empeora, falta otra cosa o no llegó): pasa a aviso.</summary>
        public const string RESUELTO_FIN_ESPERA_REPOSICION = "Fin de la espera a la reposición: no basta con ella";
        /// <summary>Carlos (01/12/26): esperaba una reposición, llegó y lo tiene todo en Algete (sigue tarde): pasa a la observación de siempre.</summary>
        public const string RESUELTO_LLEGO_REPOSICION = "Llegó la reposición que se esperaba";
        /// <summary>Novedad 1616 (09/12/26): todo lo pendiente ya está en un picking; no hay nada que hacer.</summary>
        public const string RESUELTO_EN_PREPARACION = "En preparación: ya está todo en el picking";

        /// <summary>
        /// Carlos (18/11/26): en riesgo Y con algo que contar al vendedor en el acto: algún culpable (lo que no está listo en Algete y sale
        /// después de la prometida) o la fecha de entrega del pedido, que lo retiene. Lo que lo tiene todo en Algete (o en picking) normalmente
        /// sale en el siguiente picking: no se avisa en el acto (se observa).
        /// </summary>
        public static bool MereceAviso(DateTime prometida, FechaEntregaAgenciaDTO calculo) =>
            EstaEnRiesgo(prometida, calculo)
            && (TextosPromesaRiesgo.Culpables(prometida, calculo).Any() || TextosPromesaRiesgo.TieneFechaEntregaPosterior(calculo)
                || TextosPromesaRiesgo.LoRetrasaLoPendienteDelCliente(prometida, calculo));

        /// <summary>
        /// Carlos (18/11/26): «pasa el tiempo» = ha terminado entero el primer día laborable de Algete posterior al día en que se vio todo en
        /// Algete (ya hubo un picking completo al que podía entrar). Listo el viernes 13/11 → laborable el lunes 16/11 → vence el martes
        /// 17/11; con el lunes festivo, el miércoles. <paramref name="esFestivoAlgete"/> cuenta fines de semana y festivos.
        /// </summary>
        public static bool ObservacionVencida(DateTime desde, DateTime ahora, Func<DateTime, bool> esFestivoAlgete)
        {
            Func<DateTime, bool> festivo = esFestivoAlgete ?? (d => d.DayOfWeek == DayOfWeek.Saturday || d.DayOfWeek == DayOfWeek.Sunday);
            DateTime laborable = desde.Date.AddDays(1);
            for (int i = 0; i < 30 && festivo(laborable); i++)
            {
                laborable = laborable.AddDays(1);
            }
            return ahora.Date > laborable;
        }

        /// <summary>True si con este cálculo el pedido ya no llega a la fecha prometida.</summary>
        public static bool EstaEnRiesgo(DateTime prometida, FechaEntregaAgenciaDTO calculo)
        {
            if (calculo == null)
            {
                return false;
            }
            DateTime? nueva = calculo.FechaEntregaAgencia?.Date;
            if (!nueva.HasValue)
            {
                return calculo.Desglose != null && calculo.Desglose.Any();
            }
            return nueva.Value > prometida.Date;
        }

        /// <summary>True si <paramref name="nueva"/> es peor que lo registrado (más tarde, o sin fecha cuando tenía).</summary>
        public static bool Empeora(DateTime? registrada, DateTime? nueva)
        {
            if (!registrada.HasValue)
            {
                return false; // ya estaba sin fecha: no hay nada peor
            }
            return !nueva.HasValue || nueva.Value.Date > registrada.Value.Date;
        }

        /// <param name="prometida">La prometida que tiene HOY el pedido (null si ya no tiene).</param>
        /// <param name="calculo">El cálculo de ahora. Null si el pedido ya no existe.</param>
        /// <param name="quedaPendiente">Si le queda algo pendiente de servir.</param>
        /// <param name="registrado">La fila sin resolver (avisada o en observación), o null.</param>
        /// <param name="observacionVencida">Solo con una fila en observación: si ya ha pasado el día laborable (<see cref="ObservacionVencida"/>).</param>
        /// <param name="soloFaltaReposicion">
        /// Carlos (01/12/26): <see cref="ReglaEsperarReposicion.SoloFaltaLaReposicion"/> con el interruptor encendido (false = como antes).
        /// </param>
        public static DecisionPromesaRiesgo Decidir(DateTime? prometida, FechaEntregaAgenciaDTO calculo, bool quedaPendiente, RiesgoPromesa registrado,
            bool observacionVencida = false, bool soloFaltaReposicion = false)
        {
            if (registrado != null)
            {
                if (calculo == null || !quedaPendiente)
                {
                    return Resolver(RESUELTO_SERVIDO);
                }
                if (!prometida.HasValue || prometida.Value.Date != registrado.FechaPrometida.Date)
                {
                    var renegociada = Resolver(RESUELTO_RENEGOCIADO);
                    renegociada.AccionTrasRenegociar = prometida.HasValue ? PrimeraVez(prometida.Value, calculo, soloFaltaReposicion) : AccionPromesaRiesgo.Nada;
                    return renegociada;
                }
                if (!EstaEnRiesgo(prometida.Value, calculo))
                {
                    return Resolver(RESUELTO_CUMPLE);
                }
                if ((registrado.EnObservacion || registrado.TodoListoDesde.HasValue) && ReglaPedidoEnPreparacion.EstaEnPreparacion(calculo))
                {
                    // Novedad 1616: en observación o el aviso de «sigue sin salir», y ya está todo en el picking: se resuelve sin ruido (ni
                    // campana ni correo; sale del listado). El riesgo normal que se avisó sigue por su camino (la buena noticia de YaLlego).
                    return Resolver(RESUELTO_EN_PREPARACION);
                }
                bool merece = MereceAviso(prometida.Value, calculo);
                if (EsperaReposicion(registrado))
                {
                    if (!merece)
                    {
                        // Llegó lo de la tienda y ya está todo en Algete, pero sigue tarde: la observación de siempre (sin ruido).
                        var llego = Resolver(RESUELTO_LLEGO_REPOSICION);
                        llego.AccionTrasRenegociar = AccionPromesaRiesgo.Observar;
                        return llego;
                    }
                    if (soloFaltaReposicion && !EmpeoraLoEsperado(registrado, prometida.Value, calculo))
                    {
                        // Sigue esperando la misma reposición (o una fecha mejor): se actualiza en silencio.
                        return new DecisionPromesaRiesgo { Accion = AccionPromesaRiesgo.Actualizar };
                    }
                    // No llegó, mandaron menos, se corrió la fecha, falta otra cosa o el interruptor está apagado: aviso normal.
                    var fin = Resolver(RESUELTO_FIN_ESPERA_REPOSICION);
                    fin.AccionTrasRenegociar = AccionPromesaRiesgo.Registrar;
                    return fin;
                }
                if (registrado.EnObservacion)
                {
                    if (merece)
                    {
                        // Ya no está todo en Algete: deja de observarse y se registra como un riesgo normal (con su culpable).
                        var fin = Resolver(RESUELTO_FIN_OBSERVACION);
                        fin.AccionTrasRenegociar = AccionPromesaRiesgo.Registrar;
                        return fin;
                    }
                    return new DecisionPromesaRiesgo { Accion = observacionVencida ? AccionPromesaRiesgo.SigueSinSalir : AccionPromesaRiesgo.Nada };
                }
                if (!merece && !registrado.TodoListoDesde.HasValue)
                {
                    return new DecisionPromesaRiesgo
                    {
                        Accion = AccionPromesaRiesgo.YaLlego,
                        MotivoResolucion = RESUELTO_LLEGO,
                        // Novedad 1616: si ya está en el picking, no hay nada que observar
                        AccionTrasRenegociar = ReglaPedidoEnPreparacion.EstaEnPreparacion(calculo) ? AccionPromesaRiesgo.Nada : AccionPromesaRiesgo.Observar
                    };
                }
                if (!merece)
                {
                    // El aviso de «sigue sin salir» (TodoListoDesde): su fecha se corre un día cada día que no sale; eso no es empeorar
                    // (sería un aviso diario). Se actualiza sin avisar; si aparece un culpable, se mira como un riesgo normal.
                    return new DecisionPromesaRiesgo { Accion = AccionPromesaRiesgo.Actualizar };
                }
                // Riesgo normal: no se vuelve a avisar salvo que empeore.
                return new DecisionPromesaRiesgo
                {
                    Accion = Empeora(registrado.FechaNueva, calculo.FechaEntregaAgencia) ? AccionPromesaRiesgo.Empeora : AccionPromesaRiesgo.Actualizar
                };
            }
            if (!prometida.HasValue || calculo == null || !quedaPendiente)
            {
                return new DecisionPromesaRiesgo { Accion = AccionPromesaRiesgo.Nada };
            }
            return new DecisionPromesaRiesgo { Accion = PrimeraVez(prometida.Value, calculo, soloFaltaReposicion) };
        }

        /// <summary>
        /// Carlos (01/12/26): la fila espera una reposición (en observación, pero no la de «todo en Algete», que lleva
        /// <see cref="RiesgoPromesa.TodoListoDesde"/>).
        /// </summary>
        public static bool EsperaReposicion(RiesgoPromesa registrado) =>
            registrado != null && registrado.EnObservacion && !registrado.TodoListoDesde.HasValue;

        /// <summary>
        /// Carlos (01/12/26): respecto a lo que se esperaba de la reposición, va peor: sale más tarde que la fecha observada (o sin fecha), o
        /// falta un producto que no faltaba al empezar a esperar (un culpable nuevo).
        /// </summary>
        public static bool EmpeoraLoEsperado(RiesgoPromesa registrado, DateTime prometida, FechaEntregaAgenciaDTO calculo)
        {
            if (registrado == null || calculo == null)
            {
                return true;
            }
            if (!calculo.FechaEntregaAgencia.HasValue || Empeora(registrado.FechaNueva, calculo.FechaEntregaAgencia)
                || (!registrado.FechaNueva.HasValue))
            {
                return true;
            }
            var esperados = new HashSet<string>(CausaOriginalPromesaRiesgo.Leer(registrado.CausaOriginal).Select(f => f.Producto.Trim()),
                StringComparer.OrdinalIgnoreCase);
            return TextosPromesaRiesgo.Culpables(prometida, calculo)
                .Any(p => !string.IsNullOrWhiteSpace(p.Producto) && !esperados.Contains(p.Producto.Trim()));
        }

        /// <summary>
        /// Sin fila: Registrar si merece aviso (o EsperarReposicion si solo falta la reposición), Observar si va tarde con todo en Algete,
        /// si no Nada.
        /// </summary>
        private static AccionPromesaRiesgo PrimeraVez(DateTime prometida, FechaEntregaAgenciaDTO calculo, bool soloFaltaReposicion)
        {
            if (!EstaEnRiesgo(prometida, calculo))
            {
                return AccionPromesaRiesgo.Nada;
            }
            if (ReglaPedidoEnPreparacion.EstaEnPreparacion(calculo))
            {
                return AccionPromesaRiesgo.Nada; // novedad 1616: ya está en el picking, sale con él
            }
            if (!MereceAviso(prometida, calculo))
            {
                return AccionPromesaRiesgo.Observar;
            }
            return soloFaltaReposicion ? AccionPromesaRiesgo.EsperarReposicion : AccionPromesaRiesgo.Registrar;
        }

        private static DecisionPromesaRiesgo Resolver(string motivo) =>
            new DecisionPromesaRiesgo { Accion = AccionPromesaRiesgo.Resolver, MotivoResolucion = motivo };
    }

    /// <summary>
    /// Novedad 1616 (pedido 932460, María José, Carlos 09/12/26): el pedido de prepago, pagado el viernes, se registró el sábado como «sigue
    /// sin salir» y el miércoles a las 10:00, con TODAS sus líneas pendientes ya en el picking de esa mañana, el correo resumen le pidió a la
    /// vendedora que revisara el pedido. Un pedido en preparación no tiene nada que hacer: no se avisa. Puro y sin consulta: lo dice el mismo
    /// cálculo del motor #606 que ya se hace para avisar (las líneas con Picking salen con <see cref="PartidaFechaEntregaAgenciaDTO.ORIGEN_PICKING"/>).
    /// </summary>
    public static class ReglaPedidoEnPreparacion
    {
        /// <summary>
        /// True si le queda algo pendiente y TODO está ya en un picking (cada partida del desglose es «Picking»). Si queda algo sin picking
        /// (una falta del picking, un retenido por falta #858 con su falta pendiente, lo que va aparte…), no: ahí puede haber algo que hacer.
        /// </summary>
        public static bool EstaEnPreparacion(FechaEntregaAgenciaDTO calculo) =>
            calculo?.Desglose != null && calculo.Desglose.Any()
            && calculo.Desglose.All(p => p != null && p.Origen == PartidaFechaEntregaAgenciaDTO.ORIGEN_PICKING);
    }

    /// <summary>
    /// Carlos (01/12/26, «Esperar a la reposición»): la mitad de los avisos de la promesa en riesgo se resolvían solos en unas horas porque
    /// lo único que faltaba venía de Reina o de Alcobendas en la reposición del día siguiente (pedidos 932144 y 932183). Puro.
    /// </summary>
    public static class ReglaEsperarReposicion
    {
        /// <summary>
        /// True si el pedido va tarde y TODO lo que falta (los culpables de <see cref="TextosPromesaRiesgo.Culpables"/>) viene de una tienda
        /// con fecha segura o casi segura (nunca «Aproximada» ni «Orientativa»):
        /// <list type="bullet">
        /// <item><c>Tienda</c> con fecha y con la reposición que lo trae llegando a Algete (<see cref="PartidaFechaEntregaAgenciaDTO.LlegaAAlgete"/>)
        /// HOY o el siguiente día laborable de Algete (el motor ya elige la PRÓXIMA reposición del calendario #867 de esa tienda; si esa
        /// cae más lejos, por calendario o por festivos, se avisa como siempre);</item>
        /// <item><c>EnCamino</c>: ya viene en una reposición terminada;</item>
        /// <item>un pack (<c>Montaje</c>) que solo espera un componente que llega de una de esas dos formas.</item>
        /// </list>
        /// Falso (se avisa en el acto, como siempre) si el pedido queda sin fecha, si lo retiene su fecha de entrega o lo pendiente del cliente
        /// (modo 6), o si falta algo del proveedor, sin stock, sin fecha o sin calendario. Pedido 932041 (03/12/26): solo cuenta lo que
        /// RETIENE la salida (<see cref="TextosPromesaRiesgo.RetieneLaSalida"/>); en un pedido que no va todo junto, lo del proveedor que sale
        /// más tarde por su cuenta no impide esperar a la reposición.
        /// </summary>
        /// <param name="hoy">El día del recálculo.</param>
        /// <param name="esFestivoAlgete">Fines de semana y festivos de Algete (null: solo fines de semana).</param>
        public static bool SoloFaltaLaReposicion(DateTime prometida, FechaEntregaAgenciaDTO calculo, DateTime hoy, Func<DateTime, bool> esFestivoAlgete)
        {
            if (calculo == null || !calculo.FechaEntregaAgencia.HasValue || !EvaluadorPromesaRiesgo.EstaEnRiesgo(prometida, calculo)
                || TextosPromesaRiesgo.TieneFechaEntregaPosterior(calculo) || TextosPromesaRiesgo.LoRetrasaLoPendienteDelCliente(prometida, calculo))
            {
                return false;
            }
            var culpables = TextosPromesaRiesgo.Culpables(prometida, calculo);
            if (!culpables.Any())
            {
                return false;
            }
            DateTime limite = SiguienteLaborable(hoy.Date, esFestivoAlgete);
            return culpables.All(p => VieneEnLaReposicion(p, limite));
        }

        /// <summary>El primer laborable de Algete posterior a <paramref name="dia"/>.</summary>
        public static DateTime SiguienteLaborable(DateTime dia, Func<DateTime, bool> esFestivoAlgete)
        {
            Func<DateTime, bool> festivo = esFestivoAlgete ?? (d => d.DayOfWeek == DayOfWeek.Saturday || d.DayOfWeek == DayOfWeek.Sunday);
            DateTime laborable = dia.Date.AddDays(1);
            for (int i = 0; i < 30 && festivo(laborable); i++)
            {
                laborable = laborable.AddDays(1);
            }
            return laborable;
        }

        private static bool VieneEnLaReposicion(PartidaFechaEntregaAgenciaDTO p, DateTime limite)
        {
            if (p == null || !p.PuedeSalirEl.HasValue)
            {
                return false;
            }
            if (p.Origen == PartidaFechaEntregaAgenciaDTO.ORIGEN_MONTAJE)
            {
                PartidaFechaEntregaAgenciaDTO componente = MontajeKits.ComoComponente(p);
                return componente != null && componente.Origen != PartidaFechaEntregaAgenciaDTO.ORIGEN_MONTAJE && VieneEnLaReposicion(componente, limite);
            }
            string certeza = p.Certeza ?? TextosCertezaFechaEntrega.Certeza(p);
            if (certeza != PartidaFechaEntregaAgenciaDTO.CERTEZA_SEGURA && certeza != PartidaFechaEntregaAgenciaDTO.CERTEZA_CASI_SEGURA)
            {
                return false;
            }
            switch (p.Origen)
            {
                case PartidaFechaEntregaAgenciaDTO.ORIGEN_EN_CAMINO:
                    return true;
                case PartidaFechaEntregaAgenciaDTO.ORIGEN_TIENDA:
                    return !string.IsNullOrWhiteSpace(p.Tienda) && p.LlegaAAlgete.HasValue && p.LlegaAAlgete.Value.Date <= limite;
                default:
                    return false;
            }
        }
    }
}
