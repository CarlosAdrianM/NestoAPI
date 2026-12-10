using NestoAPI.Infraestructure.Agencias.RepartoPropio;
using NestoAPI.Models.PedidosVenta;

namespace NestoAPI.Infraestructure.NotasEntrega
{
    /// <summary>
    /// Sugerencia 1608 (incidencia 1607, Carlos 04/12/26): «Entregar ahora» una nota de entrega que se da en mano (la tienda), sin
    /// picking ni packing. Se puede solo si:
    /// <list type="bullet">
    /// <item>es una nota de ENTREGA (sin fila en NotasEntregaCabecera = Entrega): las de recogida y de cobro tienen su camino;</item>
    /// <item>tiene líneas en curso (lo que se entrega);</item>
    /// <item>ninguna línea en curso tiene picking: si lo tiene, ya va por el picking y el packing;</item>
    /// <item>no tiene ningún envío grabado (EnviosAgencia.Estado &gt;= 0): si lo tiene, la nota ya va con un envío (de una agencia o
    /// del reparto propio, también en una furgoneta) y entregarla en mano la daría por entregada dos veces;</item>
    /// <item>no es de una ruta del reparto propio: al procesarla, Facturar rutas le crea la parada para el repartidor
    /// (<see cref="ServicioParadasNotaEntrega.AsegurarParada"/>) y esa nota la entrega el repartidor.</item>
    /// </list>
    /// Devuelve el motivo (de usted) si no se puede, o null si se puede.
    /// </summary>
    public static class ReglaEntregarNotaAhora
    {
        public static string Motivo(EstadoNotaPacking estado, int nota)
        {
            if (estado == null)
            {
                return $"No existe el pedido {nota}.";
            }
            if (!estado.NotaEntrega)
            {
                return $"El pedido {nota} no es una nota de entrega.";
            }
            string tipo = TiposNotaEntrega.Normalizar(estado.Tipo) ?? TiposNotaEntrega.ENTREGA;
            if (tipo != TiposNotaEntrega.ENTREGA)
            {
                return $"La nota {nota} es de {tipo.ToLowerInvariant()}: solo se pueden entregar ahora las notas de entrega.";
            }
            if (!estado.TieneLineasEnCurso)
            {
                // Incidencia 1629: la que se quedó a medias (líneas en −2 y la baja de stock pendiente) no se entrega otra vez
                return estado.LineasAMedias > 0
                    ? $"La nota {nota} ya consta como entregada, pero la baja de stock de {(estado.LineasAMedias == 1 ? "1 línea" : $"{estado.LineasAMedias} líneas")} " +
                        "se quedó a medias. No la vuelva a entregar: avise a Informática para terminarla."
                    : $"La nota {nota} no tiene nada en curso que entregar.";
            }
            if (estado.TienePicking)
            {
                return $"La nota {nota} ya tiene picking: se entrega por el picking y el packing.";
            }
            if (estado.TieneEnvio)
            {
                return $"La nota {nota} ya tiene un envío grabado: se entrega con ese envío.";
            }
            if (RutasRepartoPropio.EsRutaPropia(estado.Ruta))
            {
                return $"La nota {nota} va en el reparto propio (ruta {estado.Ruta?.Trim()}): la entrega el repartidor y se procesa en Facturar rutas.";
            }
            return null;
        }
    }
}
