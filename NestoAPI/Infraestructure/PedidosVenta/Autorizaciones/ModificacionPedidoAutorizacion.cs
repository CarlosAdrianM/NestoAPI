using NestoAPI.Infraestructure.Exceptions;
using NestoAPI.Models;
using NestoAPI.Models.PedidosVenta;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.PedidosVenta.Autorizaciones
{
    // Carlos 17/12/26: «Pedir autorización» también al MODIFICAR un pedido que ya existe (detalle del pedido, «Modificar con plantilla» y
    // ampliar desde la plantilla). Al pedirla se guardan el número y la Version (#873) del pedido; al autorizarla, el cambio va por el
    // MISMO PUT de siempre y SOLO si el pedido no ha cambiado desde entonces (ni está en preparación, servido o borrado). Nunca a medias.
    // Sugerencia 1775 (28/12/26): si ha cambiado pero los cambios de otros no chocan con lo solicitado, se funden (ReglaFusionModificacionPedido).

    /// <summary>Los textos y códigos de las solicitudes de cambios en un pedido que ya existe.</summary>
    public static class TextosModificacionAutorizacion
    {
        /// <summary>409 al autorizar: el pedido ya no es el que era al pedirla (o está en preparación, servido o borrado).</summary>
        public const string CODIGO_PEDIDO_CAMBIADO = "AUTORIZACION_PEDIDO_CAMBIADO";
        /// <summary>409 al autorizar sin <see cref="AutorizarPedidoRequest.ConfirmarModificacion"/>: un cliente de antes no sabe enseñarla.</summary>
        public const string CODIGO_ES_MODIFICACION = "AUTORIZACION_ES_MODIFICACION";

        public const string ERROR_SIN_COLUMNAS = "Todavía no se pueden pedir autorizaciones de cambios en un pedido que ya existe: falta la columna " +
            "PedidoExistente (Scripts/PedidosAutorizacionesSolicitadas_Modificar.sql). Avise a Informática.";
        public const string ERROR_AMPLIACION_EN_PREPARACION = "Lo que añade va a un pedido en preparación: no se puede pedir autorización de eso. " +
            "Guárdelo como pedido nuevo o pídaselo a Almacén.";
        public const string ERROR_AMPLIAR_Y_NUMERO = "Pida la autorización o de los cambios en un pedido o de una ampliación, no de las dos cosas a la vez.";
        public const string ERROR_SIN_LECTOR = "No se pueden aplicar cambios en un pedido desde aquí. Avise a Informática.";

        public static string EsModificacion(int numero)
            => $"Esta solicitud son cambios en el pedido {numero}, que ya existe, no un pedido nuevo. Autorícela desde la ventana de Autorizaciones de " +
               "pedidos de Nesto actualizado, que enseña qué cambia. Puede denegarla desde aquí.";

        public static string OtroCliente(int numero)
            => $"El pedido {numero} es de otro cliente: no se pueden pedir cambios en él con este cliente.";

        public static string OtraPendienteMismoPedido(int numero, int otra, string quien)
            => $"Hay otra petición de cambios en el pedido {numero} pendiente (la {otra}{(string.IsNullOrWhiteSpace(quien) ? "" : ", de " + quien)}): " +
               "al autorizar una, la otra ya no se podrá aplicar.";

        public static string Sustituida(int nueva) => $"Sustituida por la solicitud {nueva}, con los cambios nuevos.";
    }

    /// <summary>El pedido que ya existe, tal como está AHORA: su Version (#873) y el pedido leído (el del GET).</summary>
    public class EstadoPedidoExistente
    {
        public string Empresa { get; set; }
        public int Numero { get; set; }
        /// <summary>La Version de ahora (<see cref="VersionPedidoVenta.Calcular"/>); null si no se ha podido leer.</summary>
        public string Version { get; set; }
        /// <summary>El pedido como lo da el GET; null = no existe.</summary>
        public PedidoVentaDTO Pedido { get; set; }

        public bool Existe => Pedido != null;
    }

    /// <summary>Lee el pedido de ahora y su Version (sustituible en los tests).</summary>
    public interface ILectorPedidoExistente
    {
        /// <summary>
        /// La Version se lee ANTES que el pedido: si alguien lo cambia entre las dos lecturas, la Version guardada es la vieja y al autorizar
        /// sale «ha cambiado» (nunca al revés).
        /// </summary>
        Task<EstadoPedidoExistente> Leer(string empresa, int numero);
    }

    public class LectorPedidoExistente : ILectorPedidoExistente
    {
        public async Task<EstadoPedidoExistente> Leer(string empresa, int numero)
        {
            string limpia = string.IsNullOrWhiteSpace(empresa) ? Constantes.Empresas.EMPRESA_POR_DEFECTO : empresa.Trim();
            string version;
            using (var db = new NVEntities())
            {
                version = VersionPedidoVenta.Calcular(new LectorVersionPedidoSql(db).Leer(limpia, numero));
            }
            PedidoVentaDTO pedido = await GestorPedidosVenta.LeerPedido(limpia, numero).ConfigureAwait(true);
            return new EstadoPedidoExistente { Empresa = limpia, Numero = numero, Version = version, Pedido = pedido };
        }
    }

    /// <summary>Por qué no se pueden pedir o aplicar unos cambios (sugerencia 1775: para no decidir comparando textos).</summary>
    public enum CausaNoAplicable
    {
        Ninguna,
        NoExiste,
        Servido,
        EnPreparacion,
        VersionIlegible,
        /// <summary>Lo ÚNICO que lo impide es que la Version no es la de cuando se pidió: puede fundirse (<see cref="ReglaFusionModificacionPedido"/>).</summary>
        HaCambiado,
        /// <summary>Al autorizar, una solicitud sin Version guardada: no se sabe si ha cambiado.</summary>
        SinVersionGuardada
    }

    /// <summary>
    /// LA REGLA (pura) de si unos cambios en un pedido que ya existe se pueden pedir o aplicar: el pedido existe, le queda algo vivo
    /// (pendiente, en curso o presupuesto), nada vivo está en preparación (picking) y su Version es la misma que cuando se pidió.
    /// </summary>
    public static class ReglaModificacionAutorizable
    {
        /// <summary>Línea viva: la que un PUT todavía puede cambiar (presupuesto, pendiente o en curso).</summary>
        public static bool EsViva(LineaPedidoVentaDTO l)
            => l != null && (l.estado == Constantes.EstadosLineaVenta.PRESUPUESTO
                || (l.estado >= Constantes.EstadosLineaVenta.PENDIENTE && l.estado <= Constantes.EstadosLineaVenta.EN_CURSO && l.estado != Constantes.EstadosLineaVenta.NOTA_ENTREGA));

        /// <param name="versionGuardada">La Version con la que se pidió (al autorizar) o la que mandó el cliente (al pedirla; null = no la mandó).</param>
        /// <param name="alPedir">True al pedirla (los textos hablan de «desde que lo abrió»); false al autorizarla.</param>
        /// <returns>Null si se puede; si no, el motivo de usted.</returns>
        public static string MotivoNoAplicable(int numero, EstadoPedidoExistente estado, string versionGuardada, bool alPedir)
        {
            string otraVez = alPedir ? "" : " Puede denegar la solicitud.";
            switch (Causa(estado, versionGuardada, alPedir))
            {
                case CausaNoAplicable.Ninguna:
                    return null;
                case CausaNoAplicable.NoExiste:
                    return $"El pedido {numero} ya no existe: no se le pueden aplicar cambios.{otraVez}";
                case CausaNoAplicable.Servido:
                    return $"El pedido {numero} ya está servido o facturado: no se le pueden aplicar cambios.{otraVez}";
                case CausaNoAplicable.EnPreparacion:
                    return alPedir
                        ? $"El pedido {numero} está en preparación (tiene picking): no se puede pedir autorización de cambios en él ahora."
                        : $"El pedido {numero} está en preparación (tiene picking): no se le pueden aplicar los cambios ahora. Pida que lo vuelva a solicitar cuando no lo esté, o deniéguela.";
                case CausaNoAplicable.VersionIlegible:
                    return alPedir
                        ? $"No se ha podido comprobar el pedido {numero}. Vuelva a intentarlo en un momento."
                        : $"No se ha podido comprobar si el pedido {numero} ha cambiado. Vuelva a intentarlo en un momento.";
                default:
                    return alPedir
                        ? $"El pedido {numero} ha cambiado desde que lo abrió: vuelva a cargarlo antes de pedir la autorización."
                        : $"El pedido {numero} ha cambiado desde que se pidió: pida que lo vuelva a solicitar.";
            }
        }

        /// <summary>Lo mismo que <see cref="MotivoNoAplicable"/>, sin el texto.</summary>
        public static CausaNoAplicable Causa(EstadoPedidoExistente estado, string versionGuardada, bool alPedir)
        {
            if (estado == null || !estado.Existe)
            {
                return CausaNoAplicable.NoExiste;
            }
            List<LineaPedidoVentaDTO> lineas = (estado.Pedido.Lineas ?? new List<LineaPedidoVentaDTO>()).ToList();
            List<LineaPedidoVentaDTO> vivas = lineas.Where(EsViva).ToList();
            if (lineas.Count > 0 && vivas.Count == 0)
            {
                return CausaNoAplicable.Servido;
            }
            if (vivas.Any(l => l.picking != 0))
            {
                return CausaNoAplicable.EnPreparacion;
            }
            if (string.IsNullOrWhiteSpace(estado.Version))
            {
                // Sin poder leer la versión no se puede asegurar que es el mismo pedido: no se aplica nada
                return CausaNoAplicable.VersionIlegible;
            }
            if (VersionPedidoVenta.HayConflicto(versionGuardada, estado.Version))
            {
                return CausaNoAplicable.HaCambiado;
            }
            return !alPedir && string.IsNullOrWhiteSpace(versionGuardada) ? CausaNoAplicable.SinVersionGuardada : CausaNoAplicable.Ninguna;
        }
    }

    /// <summary>Lo que cambia una solicitud respecto al pedido de ahora (GET …/{id}).</summary>
    public class CambiosPedidoDTO
    {
        public List<LineaCambioPedidoDTO> Anadidas { get; set; } = new List<LineaCambioPedidoDTO>();
        public List<LineaCambioPedidoDTO> Quitadas { get; set; } = new List<LineaCambioPedidoDTO>();
        public List<LineaCambioPedidoDTO> Cambiadas { get; set; } = new List<LineaCambioPedidoDTO>();
        /// <summary>«2 líneas añadidas, 1 quitada y 1 cambiada» (o «Ningún cambio en las líneas»).</summary>
        public string Resumen { get; set; }
    }

    /// <summary>Una línea añadida, quitada o cambiada. Antes = el pedido de ahora; Después = lo que se pide.</summary>
    public class LineaCambioPedidoDTO
    {
        /// <summary>«Añadida», «Quitada» o «Cambiada».</summary>
        public string Tipo { get; set; }
        /// <summary>Nº de orden de la línea del pedido (null en las añadidas).</summary>
        public int? NumeroOrden { get; set; }
        public string Producto { get; set; }
        public string Descripcion { get; set; }
        public int? CantidadAntes { get; set; }
        public int? CantidadDespues { get; set; }
        public decimal? PrecioAntes { get; set; }
        public decimal? PrecioDespues { get; set; }
        public decimal? DescuentoAntes { get; set; }
        public decimal? DescuentoDespues { get; set; }
        /// <summary>«Cantidad 2 → 3 · Descuento 10 % → 20 %», listo para enseñar.</summary>
        public string Texto { get; set; }
    }

    /// <summary>
    /// LA REGLA (pura) de qué cambia: líneas nuevas (Nº de orden 0) = añadidas; líneas vivas del pedido que no vienen (o vienen a 0) =
    /// quitadas (las servidas no se cuentan: el PUT no las quita); las que vienen con otra cantidad, precio, descuento, producto o «aplicar
    /// descuento» = cambiadas. Como hace el PUT: por Nº de orden.
    /// </summary>
    public static class ReglaCambiosModificacionPedido
    {
        public const string ANADIDA = "Añadida";
        public const string QUITADA = "Quitada";
        public const string CAMBIADA = "Cambiada";

        private static readonly CultureInfo es = new CultureInfo("es-ES");

        public static CambiosPedidoDTO Calcular(PedidoVentaDTO ahora, PedidoVentaDTO pedido)
        {
            var cambios = new CambiosPedidoDTO();
            List<LineaPedidoVentaDTO> actuales = (ahora?.Lineas ?? new List<LineaPedidoVentaDTO>()).Where(l => l != null).ToList();
            List<LineaPedidoVentaDTO> nuevas = (pedido?.Lineas ?? new List<LineaPedidoVentaDTO>()).Where(l => l != null).ToList();
            var porOrden = nuevas.Where(l => l.id > 0).GroupBy(l => l.id).ToDictionary(g => g.Key, g => g.First());

            foreach (LineaPedidoVentaDTO n in nuevas.Where(l => l.id <= 0 && l.Cantidad != 0))
            {
                cambios.Anadidas.Add(new LineaCambioPedidoDTO
                {
                    Tipo = ANADIDA,
                    Producto = n.Producto?.Trim(),
                    Descripcion = n.texto?.Trim(),
                    CantidadDespues = n.Cantidad,
                    PrecioDespues = n.PrecioUnitario,
                    DescuentoDespues = n.DescuentoLinea,
                    Texto = $"Cantidad {n.Cantidad} · Precio {Euros(n.PrecioUnitario)}" + (n.DescuentoLinea != 0 ? $" · Descuento {Porcentaje(n.DescuentoLinea)}" : "")
                });
            }
            foreach (LineaPedidoVentaDTO a in actuales)
            {
                porOrden.TryGetValue(a.id, out LineaPedidoVentaDTO n);
                if (n == null || n.Cantidad == 0)
                {
                    if (ReglaModificacionAutorizable.EsViva(a) && a.Cantidad != 0)
                    {
                        cambios.Quitadas.Add(new LineaCambioPedidoDTO
                        {
                            Tipo = QUITADA,
                            NumeroOrden = a.id,
                            Producto = a.Producto?.Trim(),
                            Descripcion = a.texto?.Trim(),
                            CantidadAntes = a.Cantidad,
                            PrecioAntes = a.PrecioUnitario,
                            DescuentoAntes = a.DescuentoLinea,
                            Texto = $"Se quita (tenía {a.Cantidad})"
                        });
                    }
                    continue;
                }
                var partes = new List<string>();
                if (!string.Equals(a.Producto?.Trim(), n.Producto?.Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    partes.Add($"Producto {a.Producto?.Trim()} → {n.Producto?.Trim()}");
                }
                if (a.Cantidad != n.Cantidad)
                {
                    partes.Add($"Cantidad {a.Cantidad} → {n.Cantidad}");
                }
                if (Math.Round(a.PrecioUnitario, 4) != Math.Round(n.PrecioUnitario, 4))
                {
                    partes.Add($"Precio {Euros(a.PrecioUnitario)} → {Euros(n.PrecioUnitario)}");
                }
                if (Math.Round(a.DescuentoLinea, 4) != Math.Round(n.DescuentoLinea, 4))
                {
                    partes.Add($"Descuento {Porcentaje(a.DescuentoLinea)} → {Porcentaje(n.DescuentoLinea)}");
                }
                if (a.AplicarDescuento != n.AplicarDescuento)
                {
                    partes.Add(n.AplicarDescuento ? "Ahora aplica descuento" : "Ya no aplica descuento");
                }
                if (partes.Count > 0)
                {
                    cambios.Cambiadas.Add(new LineaCambioPedidoDTO
                    {
                        Tipo = CAMBIADA,
                        NumeroOrden = a.id,
                        Producto = n.Producto?.Trim(),
                        Descripcion = (n.texto ?? a.texto)?.Trim(),
                        CantidadAntes = a.Cantidad,
                        CantidadDespues = n.Cantidad,
                        PrecioAntes = a.PrecioUnitario,
                        PrecioDespues = n.PrecioUnitario,
                        DescuentoAntes = a.DescuentoLinea,
                        DescuentoDespues = n.DescuentoLinea,
                        Texto = string.Join(" · ", partes)
                    });
                }
            }
            cambios.Resumen = Resumen(cambios.Anadidas.Count, cambios.Quitadas.Count, cambios.Cambiadas.Count);
            return cambios;
        }

        public static string Resumen(int anadidas, int quitadas, int cambiadas)
        {
            var partes = new List<string>();
            if (anadidas > 0)
            {
                partes.Add(anadidas == 1 ? "1 línea añadida" : $"{anadidas} líneas añadidas");
            }
            if (quitadas > 0)
            {
                partes.Add(partes.Count == 0 ? (quitadas == 1 ? "1 línea quitada" : $"{quitadas} líneas quitadas") : (quitadas == 1 ? "1 quitada" : $"{quitadas} quitadas"));
            }
            if (cambiadas > 0)
            {
                partes.Add(partes.Count == 0 ? (cambiadas == 1 ? "1 línea cambiada" : $"{cambiadas} líneas cambiadas") : (cambiadas == 1 ? "1 cambiada" : $"{cambiadas} cambiadas"));
            }
            if (partes.Count == 0)
            {
                return "Ningún cambio en las líneas (puede ser de la cabecera).";
            }
            return (partes.Count == 1 ? partes[0] : string.Join(", ", partes.Take(partes.Count - 1)) + " y " + partes[partes.Count - 1]) + ".";
        }

        private static string Euros(decimal importe) => importe.ToString("N2", es) + " €";

        private static string Porcentaje(decimal descuento) => (descuento * 100).ToString("0.##", es) + " %";
    }

    /// <summary>
    /// Ampliar desde la plantilla (POST api/PedidosVenta/UnirPedidos con una ampliación nueva): lo que se pide es el pedido original con lo
    /// añadido, juntado con LAS MISMAS piezas de la unión (<see cref="GestorPedidosVenta"/>: P.O., presupuesto, líneas y prepagos), igual que
    /// el PUT que hace la unión. Lanza lo mismo que la unión (NestoBusinessException con el motivo) si no se puede.
    /// </summary>
    public static class AmpliacionAutorizacion
    {
        /// <summary>
        /// PURA. Por qué no se puede juntar lo añadido con el pedido, con los mismos motivos que POST api/PedidosVenta/UnirPedidos (curso
        /// #691, P.O. distintas #898, presupuesto sobre pedido 1693). Null = se puede. Se mira ANTES de <see cref="Componer"/>.
        /// </summary>
        public static string MotivoNoSePuede(PedidoVentaDTO original, PedidoVentaDTO ampliacion)
        {
            if (original == null || ampliacion == null)
            {
                return null;
            }
            if (ampliacion.Lineas?.Any(Eventos.ReglasCursosPlantilla.EsLineaConEvento) == true)
            {
                return Eventos.ReglasCursosPlantilla.MENSAJE_CURSO_EN_PEDIDO_EXISTENTE;
            }
            return NestoAPI.Infraestructure.Facturas.Agrupacion.ReglaPOAgrupacion.MotivoNoSePuedenUnir(original.numero, original.suPedido, 0, ampliacion.suPedido,
                       ampliacionEsNueva: true)
                ?? GestorPedidosVenta.MotivoPresupuestoAlUnir(original, ampliacion);
        }

        public static PedidoVentaDTO Componer(PedidoVentaDTO original, PedidoVentaDTO ampliacion)
        {
            if (original == null)
            {
                throw new ArgumentNullException(nameof(original));
            }
            if (ampliacion == null)
            {
                throw new ArgumentNullException(nameof(ampliacion));
            }
            // NestoAPI#691: un curso va siempre en un pedido nuevo (lo mismo que dice POST api/PedidosVenta/UnirPedidos)
            if (ampliacion.Lineas?.Any(Eventos.ReglasCursosPlantilla.EsLineaConEvento) == true)
            {
                throw new NestoBusinessException(Eventos.ReglasCursosPlantilla.MENSAJE_CURSO_EN_PEDIDO_EXISTENTE);
            }
            // Como la unión: el pedido recién leído (sin copiarlo por JSON, que cambiaría lo que el PUT entiende de «Recoge en tienda») se
            // completa con lo añadido. Quien llama lo lee para esto y no lo usa para nada más.
            PedidoVentaDTO unido = original;
            PedidoVentaDTO anadido = ampliacion;
            anadido.numero = 0;
            GestorPedidosVenta.ComprobarPOAlUnir(unido, anadido);
            GestorPedidosVenta.ComprobarPresupuestoAlUnir(unido, anadido);
            GestorPedidosVenta.MoverLineasAmpliacionAPedidoOriginal(unido, anadido);
            GestorPedidosVenta.MoverPrepagosAmpliacionNueva(unido, anadido);
            unido.VincularLineas();
            return unido;
        }
    }
}
