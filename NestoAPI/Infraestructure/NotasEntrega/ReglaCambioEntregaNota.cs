using NestoAPI.Infraestructure.Exceptions;
using NestoAPI.Infraestructure.PedidosVenta;
using NestoAPI.Infraestructure.ValidadoresServirJunto;
using NestoAPI.Models;
using NestoAPI.Models.PedidosVenta;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;

namespace NestoAPI.Infraestructure.NotasEntrega
{
    /// <summary>Incidencia 1790: cómo se entrega una nota: de qué almacén salen sus líneas y por qué ruta.</summary>
    public class EntregaNota
    {
        public string Almacen { get; set; }
        public string Ruta { get; set; }

        /// <summary>La recoge el cliente: el almacén es de una tienda (Alcobendas o Reina, que nunca envían) o la ruta es de recogida.</summary>
        public bool SeRecoge => TextosServirJuntoTienda.EsTienda(Almacen) || TiendasRecogida.EsRutaDeRecogida(Ruta);
    }

    /// <summary>Incidencia 1790: una forma de resolver los portes, tal como va en el 409 (details.opciones).</summary>
    public class OpcionPortesNota
    {
        public string Codigo { get; set; }
        public string Texto { get; set; }
    }

    /// <summary>
    /// Incidencia 1790 (Carlos 29/12/26): el PUT de una nota de entrega admite, además de los cambios solo de cabecera (novedad 1365), un CAMBIO
    /// DE ENTREGA: el almacén de sus líneas vivas (todas al mismo) y la ruta o «Recoge en tienda». Nada más de las líneas. Al pasar de recogerse a
    /// enviarse sin llegar al mínimo de los portes no se guarda sin decidir qué se hace con ellos. PURA. Ver docs/claude/pedidos-venta.md.
    /// </summary>
    public static class ReglaCambioEntregaNota
    {
        public const string ERROR_PORTES = "NOTA_ENVIO_SIN_PORTES";
        public const string ERROR_PERMISO = "NOTA_CAMBIO_ENTREGA_SIN_PERMISO";
        /// <summary>El valor de <see cref="PedidoVentaDTO.PortesNota"/>: un pedido nuevo del cliente solo con la línea de portes.</summary>
        public const string FACTURA_SOLO_PORTES = "FacturaSoloPortes";
        public const string TIPO_AVISO = "CambioEntregaNota";
        /// <summary>El rastro en Modificaciones.</summary>
        public const string TABLA_RASTRO = "NotaEntregaCambioEntrega";
        internal const string PREFIJO_PORTES_EN = "Los portes van en el pedido ";

        private static string Limpio(string texto) => string.IsNullOrWhiteSpace(texto) ? null : texto.Trim().ToUpperInvariant();
        private static bool Igual(string a, string b) => string.Equals(a?.Trim() ?? "", b?.Trim() ?? "", StringComparison.OrdinalIgnoreCase);

        /// <summary>Las que quedan por entregar (−1 a 1). Las −2 ya se entregaron y no cambian.</summary>
        public static bool EsViva(LinPedidoVta l)
            => l != null && l.Estado >= Constantes.EstadosLineaVenta.PENDIENTE && l.Estado <= Constantes.EstadosLineaVenta.EN_CURSO;

        public static string Prefijo(int nota) => $"No se puede cambiar la entrega de la nota de entrega {nota}: ";

        /// <summary>
        /// Lo primero que cambia el PUT y una nota no admite («la cantidad del producto 17404»), o null si todo vale. Con
        /// <paramref name="toleraEntrega"/> no cuentan el almacén ni la fecha de las líneas (los decide el cambio de entrega); sin ella es la regla
        /// de «solo cabecera» de la novedad 1365. Lo que un cliente viejo manda vacío (fecha sin informar, almacén vacío) no es un cambio.
        /// </summary>
        public static string CambioNoAdmitido(CabPedidoVta cabecera, PedidoVentaDTO pedido, bool toleraEntrega)
        {
            if (cabecera == null || pedido?.Lineas == null)
            {
                return "las líneas";
            }
            List<LinPedidoVta> lineas = (cabecera.LinPedidoVtas ?? new List<LinPedidoVta>()).ToList();
            if ((cabecera.Nº_Cliente ?? "").Trim() != (pedido.cliente ?? "").Trim())
            {
                return "el cliente";
            }
            if ((cabecera.Contacto ?? "").Trim() != (pedido.contacto ?? "").Trim())
            {
                return "el contacto";
            }
            if (cabecera.IVA?.Trim() != pedido.iva?.Trim())
            {
                return "el IVA";
            }
            LineaPedidoVentaDTO nueva = pedido.Lineas.FirstOrDefault(l => l.id == 0 || !lineas.Any(x => x.Nº_Orden == l.id));
            if (nueva != null)
            {
                return $"se ha añadido el producto {nueva.Producto?.Trim()}";
            }
            foreach (LinPedidoVta linea in lineas)
            {
                string producto = linea.Producto?.Trim();
                LineaPedidoVentaDTO dto = pedido.Lineas.FirstOrDefault(l => l.id == linea.Nº_Orden);
                if (dto == null)
                {
                    if (linea.Estado < Constantes.EstadosLineaVenta.ALBARAN)
                    {
                        return $"se ha quitado el producto {producto}";
                    }
                    continue;
                }
                if ((linea.Producto ?? "").Trim() != (dto.Producto ?? "").Trim())
                {
                    return $"el producto {producto} por el {dto.Producto?.Trim()}";
                }
                if (linea.Cantidad != dto.Cantidad)
                {
                    return $"la cantidad del producto {producto}";
                }
                if (linea.Precio != dto.PrecioUnitario)
                {
                    return $"el precio del producto {producto}";
                }
                if (linea.DescuentoProducto != dto.DescuentoProducto || linea.Descuento != dto.DescuentoLinea
                    || linea.Aplicar_Dto != dto.AplicarDescuento || linea.DescuentoPP != pedido.DescuentoPP)
                {
                    return $"el descuento del producto {producto}";
                }
                if ((linea.Texto ?? "").Trim() != (dto.texto ?? "").Trim())
                {
                    return $"el texto de la línea del producto {producto}";
                }
                if (!toleraEntrega && dto.fechaEntrega != default(DateTime) && linea.Fecha_Entrega != dto.fechaEntrega)
                {
                    return $"la fecha de entrega del producto {producto}";
                }
                if (!toleraEntrega && !string.IsNullOrWhiteSpace(dto.almacen) && !Igual(linea.Almacén, dto.almacen))
                {
                    return $"el almacén del producto {producto}";
                }
            }
            return null;
        }

        /// <summary>El 400 que dice qué ha cambiado y qué sí se puede cambiar (antes, «No se puede ampliar una nota de entrega» para todo).</summary>
        public static string MensajeCambioNoAdmitido(int nota, string cambio)
            => $"No se puede guardar la nota de entrega {nota} porque se ha cambiado algo que una nota no admite: {cambio}. En una nota de entrega solo " +
               "se pueden cambiar los datos de la cabecera (comentarios, forma de envío…) y cómo se entrega: el almacén de lo que falta por entregar " +
               "(todas las líneas al mismo), la ruta y «Recoge en tienda». No se pueden añadir ni quitar productos, ni cambiar cantidades, precios o descuentos.";

        /// <summary>¿El PUT cambia el almacén de alguna línea viva?</summary>
        public static bool CambiaAlmacen(CabPedidoVta cabecera, PedidoVentaDTO pedido)
            => CambioAlmacenPedido.CambiaAlmacen((cabecera?.LinPedidoVtas ?? new List<LinPedidoVta>()).Where(EsViva), pedido?.Lineas);

        /// <summary>
        /// ¿Es un cambio de entrega? El almacén de alguna línea viva, la casilla «Recoge en tienda» o que por la ruta pase de recogerse a enviarse (o
        /// al revés). Una ruta de envío por otra sigue siendo un cambio solo de cabecera.
        /// </summary>
        public static bool EsCambioDeEntrega(CabPedidoVta cabecera, PedidoVentaDTO pedido)
        {
            if (cabecera == null || !cabecera.NotaEntrega || pedido?.Lineas == null)
            {
                return false;
            }
            if (CambiaAlmacen(cabecera, pedido) || RecogeEnTienda.CambioAlModificar(pedido.RecogeEnTiendaRecibido, false, cabecera.Ruta) != null)
            {
                return true;
            }
            EntregaNota antes = Actual(cabecera);
            return !string.IsNullOrWhiteSpace(pedido.ruta) && antes.Almacen != null
                && new EntregaNota { Almacen = antes.Almacen, Ruta = pedido.ruta }.SeRecoge != antes.SeRecoge;
        }

        /// <summary>Cómo se entrega hoy lo que queda vivo.</summary>
        public static EntregaNota Actual(CabPedidoVta cabecera)
            => new EntregaNota
            {
                Almacen = Limpio((cabecera?.LinPedidoVtas ?? new List<LinPedidoVta>()).FirstOrDefault(l => EsViva(l) && !string.IsNullOrWhiteSpace(l.Almacén))?.Almacén),
                Ruta = cabecera?.Ruta?.Trim()
            };

        /// <summary>
        /// La entrega que se pide, con la coherencia entre almacén y ruta de #571 (Algete → AM, Alcobendas → ALC, Reina → REI), o el motivo por el que
        /// no puede ser. <paramref name="rutaFicha"/> solo se lee si hace falta (se desmarca «Recoge en tienda» sin elegir otra ruta).
        /// </summary>
        public static EntregaNota Pedida(CabPedidoVta cabecera, PedidoVentaDTO pedido, Func<string> rutaFicha, out string error)
        {
            error = null;
            Dictionary<int, LineaPedidoVentaDTO> dtos = pedido.Lineas.Where(l => l.id != 0).GroupBy(l => l.id).ToDictionary(g => g.Key, g => g.First());
            List<string> almacenes = cabecera.LinPedidoVtas.Where(EsViva)
                .Select(l => Limpio(dtos.TryGetValue(l.Nº_Orden, out LineaPedidoVentaDTO d) ? d.almacen : null) ?? Limpio(l.Almacén))
                .Where(a => a != null).Distinct().ToList();
            if (almacenes.Count != 1)
            {
                error = almacenes.Count == 0 ? "sus líneas no tienen almacén."
                    : $"lo que falta por entregar quedaría repartido en varios almacenes ({string.Join(", ", almacenes)}). Ponga todas las líneas en el mismo.";
                return null;
            }
            string almacen = almacenes[0];
            TiendasRecogida.Tienda tienda = TiendasRecogida.Buscar(almacen);
            string guardada = cabecera.Ruta?.Trim();
            string pedida = string.IsNullOrWhiteSpace(pedido.ruta) || Igual(pedido.ruta, guardada) ? null : pedido.ruta.Trim();
            bool? casilla = RecogeEnTienda.CambioAlModificar(pedido.RecogeEnTiendaRecibido, false, guardada);
            bool seRecoge = casilla ?? (TextosServirJuntoTienda.EsTienda(almacen) || TiendasRecogida.EsRutaDeRecogida(pedida ?? guardada));

            if (seRecoge)
            {
                if (tienda == null)
                {
                    error = $"en el almacén {almacen} no se puede recoger (solo en Algete, Alcobendas y Reina). Desmarque «Recoge en tienda» o elija otro almacén.";
                    return null;
                }
                if (pedida != null && !Igual(pedida, tienda.Ruta))
                {
                    error = TiendasRecogida.EsRutaDeRecogida(pedida)
                        ? $"la ruta {pedida} es de otra tienda. Lo que sale del almacén {almacen} se recoge con la ruta {tienda.Ruta}."
                        : RecogeEnTienda.MensajeNoSePuedeDesmarcar(almacen) + " Para enviarla, cambie también el almacén de las líneas al que la envía (por ejemplo, ALG).";
                    return null;
                }
                return new EntregaNota { Almacen = almacen, Ruta = tienda.Ruta };
            }

            if (TextosServirJuntoTienda.EsTienda(almacen))
            {
                error = RecogeEnTienda.MensajeNoSePuedeDesmarcar(almacen) + " Para enviarla, cambie también el almacén de las líneas al que la envía (por ejemplo, ALG).";
                return null;
            }
            string ruta = pedida ?? (TiendasRecogida.EsRutaDeRecogida(guardada) ? rutaFicha?.Invoke()?.Trim() : guardada);
            if (string.IsNullOrWhiteSpace(ruta) || TiendasRecogida.EsRutaDeRecogida(ruta))
            {
                error = string.IsNullOrWhiteSpace(ruta)
                    ? "la ficha del cliente no tiene ruta. Elija la ruta por la que se envía."
                    : $"la ruta {ruta} es de recogida en tienda. Elija la ruta por la que se envía.";
                return null;
            }
            return new EntregaNota { Almacen = almacen, Ruta = ruta };
        }

        /// <summary>
        /// La fecha que ha puesto el usuario en este PUT, si es posterior a hoy (la más lejana: sale todo junto). Null = no ha tocado la fecha.
        /// </summary>
        public static DateTime? FechaElegida(IEnumerable<LinPedidoVta> vivas, IEnumerable<LineaPedidoVentaDTO> lineas, DateTime hoy)
        {
            List<DateTime> puestas = vivas.Join(lineas, l => l.Nº_Orden, d => d.id, (l, d) => new { Guardada = l.Fecha_Entrega, Nueva = d.fechaEntrega })
                .Where(f => f.Nueva != default(DateTime) && f.Nueva.Date != f.Guardada.Date && f.Nueva.Date > hoy.Date)
                .Select(f => f.Nueva.Date).ToList();
            return puestas.Any() ? puestas.Max() : (DateTime?)null;
        }

        /// <summary>Al guardar, ¿se mezclan almacenes? En una nota no cuentan las líneas ya entregadas (−2): se quedan en el almacén del que salieron.</summary>
        public static bool MezclaAlmacenes(IEnumerable<LineaPedidoVentaDTO> lineas, bool esNota)
        {
            List<LineaPedidoVentaDTO> cuentan = (lineas ?? Enumerable.Empty<LineaPedidoVentaDTO>())
                .Where(l => !esNota || l.estado != Constantes.EstadosLineaVenta.NOTA_ENTREGA).ToList();
            return cuentan.Any(l => l.almacen != cuentan[0].almacen);
        }

        private static string Euros(decimal importe) => importe.ToString("N2", CultureInfo.GetCultureInfo("es-ES")) + " €";
        private static string Fecha(DateTime fecha) => fecha.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);

        private static string NoLlega(int nota, decimal baseImponible, decimal minimo, decimal portes)
            => $"La nota de entrega {nota} pasa a enviarse y no llega al mínimo para no pagar portes: lo que falta por entregar son {Euros(baseImponible)} y el " +
               $"mínimo son {Euros(minimo)}. Le corresponden {Euros(portes)} de portes (sin IVA; si es en efectivo contra reembolso, con su comisión), que una nota de entrega no puede llevar.";

        public static List<OpcionPortesNota> Opciones(decimal portes) => new List<OpcionPortesNota>
        {
            new OpcionPortesNota
            {
                Codigo = FACTURA_SOLO_PORTES,
                Texto = $"Enviarla y hacer una factura solo con los portes ({Euros(portes)} sin IVA): se crea un pedido nuevo con los portes, que sale y se factura junto con la nota."
            }
        };

        /// <summary>409 confirmable (nada guardado): el cliente repite el PUT con PortesNota = el código de la opción elegida.</summary>
        public static NestoBusinessException PreguntaPortes(string empresa, int nota, string cliente, decimal baseImponible, decimal minimo, decimal portes)
            => new NestoBusinessException(NoLlega(nota, baseImponible, minimo, portes) + " ¿Qué desea hacer?",
                Contexto(ERROR_PORTES, empresa, nota, cliente)
                    .WithData("portes", portes)
                    .WithData("base", baseImponible)
                    .WithData("minimo", minimo)
                    .WithData("falta", Math.Max(0, minimo - baseImponible))
                    .WithData("puedeConfirmar", true)
                    .WithData("opciones", Opciones(portes)))
            { StatusCode = HttpStatusCode.Conflict, IsWarning = true };

        /// <summary>400 a quien no sabe preguntar (sin AvisaPortesNota): nunca se guarda sin decidir los portes.</summary>
        public static NestoBusinessException PortesSinPreguntar(string empresa, int nota, string cliente, decimal baseImponible, decimal minimo, decimal portes)
            => new NestoBusinessException(NoLlega(nota, baseImponible, minimo, portes) + " No se ha guardado nada: actualice Nesto a la última versión y " +
                "vuelva a intentarlo, y le preguntará qué hacer con los portes.", Contexto(ERROR_PORTES, empresa, nota, cliente))
            { IsWarning = true };

        /// <summary>400: hacen falta portes y no se puede crear su pedido de forma que salga con la nota.</summary>
        public static NestoBusinessException PortesSinOpcion(string empresa, int nota, string cliente, decimal baseImponible, decimal minimo, decimal portes, string motivo)
            => new NestoBusinessException(NoLlega(nota, baseImponible, minimo, portes) + $" No se puede hacer una factura solo con los portes: {motivo} No se ha guardado nada.",
                Contexto(ERROR_PORTES, empresa, nota, cliente))
            { IsWarning = true };

        internal static ErrorContext Contexto(string codigo, string empresa, int nota, string cliente)
            => new ErrorContext { ErrorCode = codigo, Empresa = empresa?.Trim(), Pedido = nota, Cliente = cliente?.Trim() };

        public static string MensajeSinPermiso(int nota)
            => Prefijo(nota) + "solo pueden hacerlo las tiendas, Almacén, Administración, Dirección, Informática, el vendedor del cliente o su jefe de equipo.";

        /// <summary>
        /// Los comentarios de la nota con la línea del cambio al final. El aviso de «sin fecha de entrega» con el que nacen las notas se quita: la nota
        /// vuelve a tener su fecha (o el texto nuevo lo dice otra vez).
        /// </summary>
        public static string Comentarios(string comentarios, DateTime hoy, string usuario, EntregaNota antes, EntregaNota despues, DateTime? llegadaTienda, int? pedidoPortes)
        {
            string anteriores = (comentarios ?? "").Replace(CreadorNotaEntregaPendiente.AVISO_SIN_FECHA, "").Trim();
            string que = !despues.SeRecoge
                ? CreadorNotaEntregaPendiente.AvisoPorRuta(antes.SeRecoge ? antes.Almacen : null, despues.Almacen) + " " + CreadorNotaEntregaPendiente.AVISO_SERVIR_AL_HABER_STOCK
                : TextosServirJuntoTienda.EsTienda(despues.Almacen)
                    ? CreadorNotaEntregaPendiente.AvisoRecogeEnTienda(despues.Almacen, llegadaTienda)
                    : $"SE RECOGE EN {TextosServirJuntoTienda.Sede(despues.Almacen).ToUpperInvariant()}.";
            string linea = $"CAMBIO DE ENTREGA ({Fecha(hoy)}, {usuario}): {que}" + (pedidoPortes.HasValue ? $" {PREFIJO_PORTES_EN}{pedidoPortes}." : "");
            return anteriores.Length == 0 ? linea : anteriores + "\r\n" + linea;
        }

        /// <summary>El comentario del pedido que solo lleva los portes.</summary>
        public static string ComentarioPedidoPortes(int nota) => $"Portes del envío de la nota de entrega {nota}";

        public static string RastroAntes(string empresa, int nota, EntregaNota antes, IEnumerable<DateTime> fechas)
            => $"{ReglaNotaRutaTodoJunto.Clave(empresa, nota)}: almacén {antes.Almacen}, ruta {antes.Ruta}, entrega {string.Join(" y ", fechas.Select(f => f.Date).Distinct().OrderBy(f => f).Select(Fecha))}";

        public static string RastroDespues(EntregaNota despues, DateTime fecha, int? pedidoPortes, decimal portes)
            => $"Almacén {despues.Almacen}, ruta {despues.Ruta}, entrega {Fecha(fecha)}" + (despues.SeRecoge ? "" : ", todo junto")
               + (pedidoPortes.HasValue ? $"; portes ({Euros(portes)} sin IVA) en el pedido {pedidoPortes}" : "");

        /// <summary>
        /// Carlos 29/12/26: el pedido solo de portes va con tarjeta y prepago, no con la forma de pago de la nota, SALVO que la nota sea en efectivo
        /// contra reembolso (<see cref="PortesContraReembolso"/>): entonces va como ella y con la comisión de reembolso.
        /// </summary>
        public const string FORMA_PAGO_PORTES = Constantes.FormasPago.TARJETA;
        public const string PLAZOS_PAGO_PORTES = Constantes.PlazosPago.PREPAGO;

        /// <summary>
        /// ¿Los portes van contra reembolso como la nota? Solo si la nota es en efectivo y, enviada, se cobraría contra reembolso (la regla de
        /// siempre, <see cref="GestorPortes.EsContraReembolso"/>). Con tarjeta, transferencia, recibo o lo que sea, no: sería un reembolso de unos
        /// euros, que es más o menos lo que cobra la agencia por hacerlo.
        /// </summary>
        public static bool PortesContraReembolso(string formaPago, string plazosPago, string ccc, string periodoFacturacion)
            => string.Equals(formaPago?.Trim(), Constantes.FormasPago.EFECTIVO, StringComparison.OrdinalIgnoreCase)
               && GestorPortes.EsContraReembolso(formaPago?.Trim(), plazosPago?.Trim(), string.IsNullOrWhiteSpace(ccc) ? null : ccc,
                   periodoFacturacion?.Trim(), notaEntrega: false);

        public static bool PortesContraReembolso(CabPedidoVta nota)
            => nota != null && PortesContraReembolso(nota.Forma_Pago, nota.PlazosPago, nota.CCC, nota.Periodo_Facturacion);

        /// <summary>Lo que se le dice a quien guarda.</summary>
        public static string Aviso(int nota, EntregaNota antes, EntregaNota despues, DateTime fecha, bool sinFecha, int? pedidoPortes, decimal portes,
            bool portesContraReembolso, bool yaTeniaPedidoDePortes)
        {
            string sede = TextosServirJuntoTienda.Sede(despues.Almacen);
            string texto = !despues.SeRecoge
                ? $"La nota de entrega {nota} se envía desde {sede} por la ruta {despues.Ruta}, todo junto y en cuanto haya stock, a partir del {Fecha(fecha)}."
                : $"La nota de entrega {nota} se recoge en {sede} (ruta {despues.Ruta})" + (sinFecha ? ", sin fecha de entrega: póngala cuando se sepa." : $", a partir del {Fecha(fecha)}.");
            if (pedidoPortes.HasValue)
            {
                texto += $" Los portes ({Euros(portes)} sin IVA) van en el pedido {pedidoPortes}, que sale con ella. " + (portesContraReembolso
                    ? "Ese pedido va en efectivo contra reembolso, como la nota, y el importe incluye la comisión de reembolso."
                    : "Ese pedido va con tarjeta y prepago, no con la forma de pago de la nota: acuerde con el cliente cómo los paga.");
            }
            else if (despues.SeRecoge && yaTeniaPedidoDePortes)
            {
                texto += " Se había creado un pedido solo con los portes (está en los comentarios): bórrelo si ya no se envía.";
            }
            return texto;
        }

        /// <summary>¿El comentario dice que ya se creó un pedido con los portes de esta nota?</summary>
        public static bool TienePedidoDePortes(string comentarios) => comentarios != null && comentarios.Contains(PREFIJO_PORTES_EN);
    }
}
