using NestoAPI.Models;
using NestoAPI.Models.PedidosVenta;
using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace NestoAPI.Infraestructure.PedidosVenta.Autorizaciones
{
    /// <summary>Lo que sale de fundir los cambios solicitados con los que otros han hecho en el pedido desde que se pidió.</summary>
    public class ResultadoFusionPedido
    {
        public bool SePuede { get; set; }
        /// <summary>El pedido de ahora con los cambios solicitados, listo para el PUT de siempre (con la Version de ahora). Null si no se puede.</summary>
        public PedidoVentaDTO PedidoFusionado { get; set; }
        /// <summary>De usted, para el 409. Null si se puede.</summary>
        public string MotivoNoSePuede { get; set; }
        /// <summary>«Cabecera: …» y «Línea N: …» (N = Nº de orden). Vacía si nada de lo que se compara ha cambiado.</summary>
        public List<string> CambiosDeOtros { get; set; } = new List<string>();
    }

    /// <summary>
    /// Sugerencia 1775 (Carlos 23/12/26; caso 933632: alguien liberó el pedido entre la petición y la autorización). LA REGLA (pura) de la
    /// fusión a tres bandas: ANTES (el pedido cuando se pidió), SOLICITADO (como quedaría) y AHORA. Se aplican los cambios solicitados SOBRE el
    /// pedido de ahora si los de otros no chocan con ellos; si chocan, no se puede y hay que volver a pedirla.
    /// <para>Parte de lo SOLICITADO y solo pone lo de AHORA donde otros han cambiado algo: si nadie ha cambiado nada de lo que se compara,
    /// el resultado es exactamente lo solicitado, con la Version de ahora.</para>
    /// <para>No se puede: si otros han añadido o quitado líneas o han cambiado el contenido COMERCIAL de alguna
    /// (<see cref="LineaComerciales"/>: quien autoriza aprobaría algo que no ha visto); si han cambiado la empresa, el cliente, el contacto o si
    /// es una nota de entrega (<see cref="CabeceraBloqueantes"/>); o si otros y la solicitud han cambiado el mismo dato a valores distintos.</para>
    /// <para>Cada propiedad de los dos DTO está en una de las listas de esta clase (hay un test que lo comprueba): al añadir una propiedad
    /// nueva hay que decidir en cuál va.</para>
    /// </summary>
    public static class ReglaFusionModificacionPedido
    {
        private static readonly CultureInfo es = new CultureInfo("es-ES");

        /// <summary>Un dato que se compara (y se copia de lo de ahora si solo lo ha cambiado otro).</summary>
        private class Campo<T>
        {
            public string Propiedad { get; set; }
            /// <summary>Como lo ve el usuario: «forma de pago».</summary>
            public string Etiqueta { get; set; }
            public Func<T, object> Leer { get; set; }
            /// <summary>(destino, el de ahora). Null = no se copia (un cambio de otro ya impide la fusión).</summary>
            public Action<T, T> Copiar { get; set; }
            /// <summary>Cómo se escribe el valor; null = solo la etiqueta (textos largos).</summary>
            public Func<object, string> Escribir { get; set; } = Valor;

            public bool Iguales(T a, T b) => Equals(Normal(Leer(a)), Normal(Leer(b)));

            public string Texto(T a, T b) => Escribir == null ? Etiqueta : $"{Etiqueta} {Escribir(Normal(Leer(a)))} → {Escribir(Normal(Leer(b)))}";
        }

        private static Campo<PedidoVentaDTO> Cab(string propiedad, string etiqueta, Func<PedidoVentaDTO, object> leer,
            Action<PedidoVentaDTO, PedidoVentaDTO> copiar, bool sinValor = false, Func<object, string> escribir = null)
            => Crear(propiedad, etiqueta, leer, copiar, sinValor, escribir);

        private static Campo<LineaPedidoVentaDTO> Lin(string propiedad, string etiqueta, Func<LineaPedidoVentaDTO, object> leer,
            Action<LineaPedidoVentaDTO, LineaPedidoVentaDTO> copiar = null, bool sinValor = false, Func<object, string> escribir = null)
            => Crear(propiedad, etiqueta, leer, copiar, sinValor, escribir);

        private static Campo<T> Crear<T>(string propiedad, string etiqueta, Func<T, object> leer, Action<T, T> copiar, bool sinValor, Func<object, string> escribir)
            => new Campo<T>
            {
                Propiedad = propiedad,
                Etiqueta = etiqueta,
                Leer = leer,
                Copiar = copiar,
                Escribir = sinValor ? null : (escribir ?? Valor)
            };

        // ---------- la cabecera ----------

        /// <summary>Si otro cambia uno de estos, no se funde.</summary>
        private static readonly List<Campo<PedidoVentaDTO>> bloqueantes = new List<Campo<PedidoVentaDTO>>
        {
            Cab(nameof(PedidoVentaDTO.empresa), "empresa", p => p.empresa, null),
            Cab(nameof(PedidoVentaDTO.cliente), "cliente", p => p.cliente, null),
            Cab(nameof(PedidoVentaDTO.contacto), "contacto", p => p.contacto, null),
            Cab(nameof(PedidoVentaDTO.notaEntrega), "nota de entrega", p => p.notaEntrega, null)
        };

        /// <summary>Uno a uno: son los que guarda el PUT en la cabecera (más el pronto pago, que va con los plazos).</summary>
        private static readonly List<Campo<PedidoVentaDTO>> cabecera = new List<Campo<PedidoVentaDTO>>
        {
            Cab(nameof(PedidoVentaDTO.fecha), "fecha", p => p.fecha, (d, a) => d.fecha = a.fecha),
            Cab(nameof(PedidoVentaDTO.formaPago), "forma de pago", p => p.formaPago, (d, a) => d.formaPago = a.formaPago),
            Cab(nameof(PedidoVentaDTO.plazosPago), "plazos de pago", p => p.plazosPago, (d, a) => d.plazosPago = a.plazosPago),
            Cab(nameof(PedidoVentaDTO.DescuentoPP), "descuento por pronto pago", p => p.DescuentoPP, (d, a) => d.DescuentoPP = a.DescuentoPP, escribir: Porcentaje),
            Cab(nameof(PedidoVentaDTO.primerVencimiento), "primer vencimiento", p => p.primerVencimiento, (d, a) => d.primerVencimiento = a.primerVencimiento),
            Cab(nameof(PedidoVentaDTO.ccc), "cuenta bancaria", p => p.ccc, (d, a) => d.ccc = a.ccc, sinValor: true),
            Cab(nameof(PedidoVentaDTO.contactoCobro), "contacto de cobro", p => p.contactoCobro, (d, a) => d.contactoCobro = a.contactoCobro),
            // Los parámetros del IVA los calcula la lectura a partir de él: van juntos
            Cab(nameof(PedidoVentaDTO.iva), "IVA", p => p.iva, (d, a) => { d.iva = a.iva; d.ParametrosIva = a.ParametrosIva; }),
            Cab(nameof(PedidoVentaDTO.periodoFacturacion), "periodo de facturación", p => p.periodoFacturacion, (d, a) => d.periodoFacturacion = a.periodoFacturacion),
            Cab(nameof(PedidoVentaDTO.vendedor), "vendedor", p => p.vendedor, (d, a) => d.vendedor = a.vendedor),
            Cab(nameof(PedidoVentaDTO.comentarios), "comentarios", p => p.comentarios, (d, a) => d.comentarios = a.comentarios, sinValor: true),
            Cab(nameof(PedidoVentaDTO.comentarioPicking), "comentario de picking", p => p.comentarioPicking, (d, a) => d.comentarioPicking = a.comentarioPicking, sinValor: true),
            Cab(nameof(PedidoVentaDTO.avisarConImporteAlCogerPicking), "avisar con importe", p => p.avisarConImporteAlCogerPicking,
                (d, a) => d.avisarConImporteAlCogerPicking = a.avisarConImporteAlCogerPicking),
            Cab(nameof(PedidoVentaDTO.suPedido), "su pedido", p => p.suPedido, (d, a) => d.suPedido = a.suPedido),
            Cab(nameof(PedidoVentaDTO.serie), "serie", p => p.serie, (d, a) => d.serie = a.serie),
            Cab(nameof(PedidoVentaDTO.origen), "origen", p => p.origen, (d, a) => d.origen = a.origen),
            Cab(nameof(PedidoVentaDTO.noComisiona), "no comisiona", p => p.noComisiona, (d, a) => d.noComisiona = a.noComisiona),
            Cab(nameof(PedidoVentaDTO.vistoBuenoPlazosPago), "visto bueno de los plazos de pago", p => p.vistoBuenoPlazosPago, (d, a) => d.vistoBuenoPlazosPago = a.vistoBuenoPlazosPago),
            Cab(nameof(PedidoVentaDTO.NoCobrarComisionReembolso), "no cobrar la comisión de reembolso", p => p.NoCobrarComisionReembolso,
                (d, a) => d.NoCobrarComisionReembolso = a.NoCobrarComisionReembolso)
        };

        public static readonly IReadOnlyList<string> CabeceraBloqueantes = bloqueantes.Select(c => c.Propiedad).ToList();
        public static readonly IReadOnlyList<string> CabeceraComparados = cabecera.Select(c => c.Propiedad).ToList();

        /// <summary>
        /// Se comparan, pero con su propia regla: van de dos en dos (el modo y su casilla de siempre) o el null del cliente quiere decir «no lo
        /// toco» (el PUT lo entiende así), no «lo quito».
        /// </summary>
        public static readonly IReadOnlyList<string> CabeceraConReglaPropia = new List<string>
        {
            nameof(PedidoVentaDTO.ruta), nameof(PedidoVentaDTO.RecogeEnTienda),
            nameof(PedidoVentaDTO.modoServicio), nameof(PedidoVentaDTO.servirJunto), nameof(PedidoVentaDTO.OrigenModoServicio), nameof(PedidoVentaDTO.ModoServicioSugerido),
            nameof(PedidoVentaDTO.modoFacturacion), nameof(PedidoVentaDTO.mantenerJunto), nameof(PedidoVentaDTO.servirPendienteAlHaberStock)
        };

        public static readonly IReadOnlyList<string> CabeceraColecciones = new List<string>
        {
            nameof(PedidoVentaDTO.Lineas), nameof(PedidoVentaDTO.Prepagos), nameof(PedidoVentaDTO.Efectos), nameof(PedidoVentaDTO.crearEfectosManualmente),
            nameof(PedidoVentaDTO.VendedoresGrupoProducto)
        };

        /// <summary>Solo de lectura (el PUT no los guarda): los de ahora, sin compararlos.</summary>
        public static readonly IReadOnlyList<string> CabeceraDeAhora = new List<string>
        {
            nameof(PedidoVentaDTO.Version), nameof(PedidoVentaDTO.UltimaModificacion), nameof(PedidoVentaDTO.retencion), nameof(PedidoVentaDTO.Agrupada),
            nameof(PedidoVentaDTO.tipoNotaEntrega), nameof(PedidoVentaDTO.bultosNota), nameof(PedidoVentaDTO.facturaOriginalNota),
            nameof(PedidoVentaDTO.pedidoOrigen), nameof(PedidoVentaDTO.albaranOrigen), nameof(PedidoVentaDTO.tieneFechasFuturas)
        };

        /// <summary>
        /// Ni se comparan ni se tocan (los de la solicitud): los calculados, las preguntas del PUT ya contestadas (Avisa…, Confirmar…) y lo que
        /// solo viaja en la petición o en la respuesta.
        /// </summary>
        public static readonly IReadOnlyList<string> CabeceraDeLaSolicitud = new List<string>
        {
            nameof(PedidoVentaDTO.numero), nameof(PedidoVentaDTO.Usuario),
            nameof(PedidoVentaDTO.BaseImponible), nameof(PedidoVentaDTO.Total), nameof(PedidoVentaDTO.EsPresupuesto), nameof(PedidoVentaDTO.ParametrosIva),
            nameof(PedidoVentaDTO.DescuentoCliente), nameof(PedidoVentaDTO.DescuentoEntidad),
            nameof(PedidoVentaDTO.tipoServicioTecnicoId), nameof(PedidoVentaDTO.tipoServicioTecnicoNombre), nameof(PedidoVentaDTO.minutosServicio),
            nameof(PedidoVentaDTO.PuedeModificar), nameof(PedidoVentaDTO.MotivoNoPuedeModificar),
            nameof(PedidoVentaDTO.CampanaSoloEnStock), nameof(PedidoVentaDTO.PedidoGuardado), nameof(PedidoVentaDTO.AmpliacionEnPreparacion),
            nameof(PedidoVentaDTO.AvisaPickingCerrado),
            nameof(PedidoVentaDTO.PedidoNuevoAmpliacion), nameof(PedidoVentaDTO.CreadoSinPasarValidacion), nameof(PedidoVentaDTO.AutorizadoPor),
            nameof(PedidoVentaDTO.ConfirmarFechaEntregaLejana), nameof(PedidoVentaDTO.ConfirmarAnomalias), nameof(PedidoVentaDTO.ConfirmarAnularInscripcionesEventos),
            nameof(PedidoVentaDTO.SiQuedaSinLineas), nameof(PedidoVentaDTO.AvisaRepetidos), nameof(PedidoVentaDTO.ConfirmarRepetidos),
            nameof(PedidoVentaDTO.AvisaPortesNota), nameof(PedidoVentaDTO.PortesNota), nameof(PedidoVentaDTO.AvisaRestoAlContado), nameof(PedidoVentaDTO.AceptaRestoAlContado), nameof(PedidoVentaDTO.AvisaCobroSuperaTotal),
            nameof(PedidoVentaDTO.ConfirmarCobroSuperaTotal), nameof(PedidoVentaDTO.AnadirPortes), nameof(PedidoVentaDTO.IdSesionSugerencias),
            nameof(PedidoVentaDTO.PedidosAdicionales), nameof(PedidoVentaDTO.AvisosCursos), nameof(PedidoVentaDTO.AvisosGrabacion), nameof(PedidoVentaDTO.EnviarCorreoCursos)
        };

        // ---------- las líneas ----------

        /// <summary>El contenido comercial: si otro cambia algo de esto en cualquier línea, no se funde.</summary>
        private static readonly List<Campo<LineaPedidoVentaDTO>> comerciales = new List<Campo<LineaPedidoVentaDTO>>
        {
            Lin(nameof(LineaPedidoVentaDTO.tipoLinea), "tipo de línea", l => l.tipoLinea),
            Lin(nameof(LineaPedidoVentaDTO.Producto), "producto", l => l.Producto),
            Lin(nameof(LineaPedidoVentaDTO.Cantidad), "cantidad", l => l.Cantidad),
            Lin(nameof(LineaPedidoVentaDTO.PrecioUnitario), "precio", l => l.PrecioUnitario),
            Lin(nameof(LineaPedidoVentaDTO.DescuentoLinea), "descuento", l => l.DescuentoLinea, escribir: Porcentaje),
            Lin(nameof(LineaPedidoVentaDTO.DescuentoProducto), "descuento del producto", l => l.DescuentoProducto, escribir: Porcentaje),
            Lin(nameof(LineaPedidoVentaDTO.DescuentoEntidad), "descuento del cliente", l => l.DescuentoEntidad, escribir: Porcentaje),
            Lin(nameof(LineaPedidoVentaDTO.AplicarDescuento), "aplicar descuento", l => l.AplicarDescuento),
            Lin(nameof(LineaPedidoVentaDTO.oferta), "oferta", l => l.oferta ?? 0),
            Lin(nameof(LineaPedidoVentaDTO.iva), "IVA", l => l.iva),
            Lin(nameof(LineaPedidoVentaDTO.almacen), "almacén", l => l.almacen),
            // Presupuesto, viva (pendiente o en curso: pasar de una a otra no es un cambio) o servida
            Lin(nameof(LineaPedidoVentaDTO.estado), "estado", l => Situacion(l.estado))
        };

        /// <summary>Lo no comercial que guarda el PUT: campo a campo.</summary>
        private static readonly List<Campo<LineaPedidoVentaDTO>> noComerciales = new List<Campo<LineaPedidoVentaDTO>>
        {
            Lin(nameof(LineaPedidoVentaDTO.fechaEntrega), "fecha de entrega", l => l.fechaEntrega, (d, a) => d.fechaEntrega = a.fechaEntrega),
            Lin(nameof(LineaPedidoVentaDTO.texto), "texto", l => l.texto, (d, a) => d.texto = a.texto, sinValor: true)
        };

        /// <summary>Lo que lleva el servidor (el PUT no lo toma del cliente): si otro lo ha cambiado, lo de ahora.</summary>
        private static readonly List<Campo<LineaPedidoVentaDTO>> delServidor = new List<Campo<LineaPedidoVentaDTO>>
        {
            Lin(nameof(LineaPedidoVentaDTO.vistoBueno), "visto bueno", l => l.vistoBueno, (d, a) => d.vistoBueno = a.vistoBueno),
            Lin(nameof(LineaPedidoVentaDTO.recoger), "unidades a recoger", l => l.recoger, (d, a) => d.recoger = a.recoger),
            Lin(nameof(LineaPedidoVentaDTO.delegacion), "delegación", l => l.delegacion, (d, a) => d.delegacion = a.delegacion),
            Lin(nameof(LineaPedidoVentaDTO.formaVenta), "forma de venta", l => l.formaVenta, (d, a) => d.formaVenta = a.formaVenta),
            Lin(nameof(LineaPedidoVentaDTO.picking), "picking", l => l.picking, (d, a) => d.picking = a.picking),
            Lin(nameof(LineaPedidoVentaDTO.yaFacturado), "ya facturado", l => l.yaFacturado, (d, a) => d.yaFacturado = a.yaFacturado),
            Lin(nameof(LineaPedidoVentaDTO.Albaran), "albarán", l => l.Albaran, (d, a) => d.Albaran = a.Albaran),
            Lin(nameof(LineaPedidoVentaDTO.Factura), "factura", l => l.Factura, (d, a) => d.Factura = a.Factura)
        };

        public static readonly IReadOnlyList<string> LineaComerciales = comerciales.Select(c => c.Propiedad).ToList();
        public static readonly IReadOnlyList<string> LineaNoComerciales = noComerciales.Select(c => c.Propiedad).ToList();
        public static readonly IReadOnlyList<string> LineaDelServidor = delServidor.Select(c => c.Propiedad).ToList();

        /// <summary>Ni se comparan ni se tocan: la clave, los calculados, lo que sale de la ficha del producto y las marcas internas del PUT.</summary>
        public static readonly IReadOnlyList<string> LineaIgnorados = new List<string>
        {
            nameof(LineaPedidoVentaDTO.id), nameof(LineaPedidoVentaDTO.Pedido), nameof(LineaPedidoVentaDTO.usuario),
            nameof(LineaPedidoVentaDTO.EstadoProducto), nameof(LineaPedidoVentaDTO.GrupoProducto), nameof(LineaPedidoVentaDTO.SubgrupoProducto),
            nameof(LineaPedidoVentaDTO.precioTarifa), nameof(LineaPedidoVentaDTO.EsFicticio), nameof(LineaPedidoVentaDTO.EsBonificadoGanavisiones),
            nameof(LineaPedidoVentaDTO.EsChequeRegalo), nameof(LineaPedidoVentaDTO.CodigoCupon), nameof(LineaPedidoVentaDTO.EventoId),
            nameof(LineaPedidoVentaDTO.ModalidadEvento), nameof(LineaPedidoVentaDTO.EsCupon), nameof(LineaPedidoVentaDTO.CuponReduceBasePortes),
            nameof(LineaPedidoVentaDTO.CantidadAnterior), nameof(LineaPedidoVentaDTO.ProductoAnterior), nameof(LineaPedidoVentaDTO.EsLineaNueva),
            nameof(LineaPedidoVentaDTO.SituacionGuardada), nameof(LineaPedidoVentaDTO.CambioProducto), nameof(LineaPedidoVentaDTO.VieneDePresupuesto),
            nameof(LineaPedidoVentaDTO.NoRevalidarDescuento), nameof(LineaPedidoVentaDTO.SumaDescuentos), nameof(LineaPedidoVentaDTO.SumaDescuentosSinPP),
            nameof(LineaPedidoVentaDTO.DescuentoPP), nameof(LineaPedidoVentaDTO.PorcentajeIva), nameof(LineaPedidoVentaDTO.PorcentajeRecargoEquivalencia),
            nameof(LineaPedidoVentaDTO.BaseImponible), nameof(LineaPedidoVentaDTO.Bruto), nameof(LineaPedidoVentaDTO.ImporteDescuento),
            nameof(LineaPedidoVentaDTO.ImporteIva), nameof(LineaPedidoVentaDTO.ImporteRecargoEquivalencia), nameof(LineaPedidoVentaDTO.Total)
        };

        // ---------- la fusión ----------

        /// <param name="antes">El pedido guardado cuando se pidió.</param>
        /// <param name="solicitado">El pedido tal como quedaría (el cuerpo del PUT de la solicitud). No se modifica.</param>
        /// <param name="ahora">El pedido guardado ahora. No se modifica.</param>
        /// <param name="versionAhora">La Version (#873) leída con <paramref name="ahora"/>: la que lleva el fusionado, para que el PUT no dé 409.</param>
        public static ResultadoFusionPedido Fusionar(PedidoVentaDTO antes, PedidoVentaDTO solicitado, PedidoVentaDTO ahora, string versionAhora)
        {
            if (antes == null || solicitado == null || ahora == null)
            {
                return new ResultadoFusionPedido { MotivoNoSePuede = MotivoHaCambiado(solicitado?.numero ?? ahora?.numero ?? 0, null) };
            }
            var f = new Fusion { Resultado = Copia(solicitado) };
            foreach (Campo<PedidoVentaDTO> campo in bloqueantes.Where(c => !c.Iguales(antes, ahora)))
            {
                f.Choques.Add(campo.Texto(antes, ahora));
            }
            foreach (Campo<PedidoVentaDTO> campo in cabecera.Where(c => !c.Iguales(antes, ahora)))
            {
                f.Cabecera(campo.Texto(antes, ahora), !campo.Iguales(antes, solicitado), campo.Iguales(solicitado, ahora),
                    () => campo.Copiar(f.Resultado, ahora));
            }
            FundirRuta(f, antes, solicitado, ahora);
            FundirModoServicio(f, antes, solicitado, ahora);
            FundirModoFacturacion(f, antes, solicitado, ahora);
            FundirPrepagos(f, antes, solicitado, ahora);
            FundirEfectos(f, antes, solicitado, ahora);
            FundirVendedoresGrupo(f, antes, solicitado, ahora);
            FundirLineas(f, antes, ahora);

            if (f.Choques.Count > 0)
            {
                return new ResultadoFusionPedido { MotivoNoSePuede = MotivoHaCambiado(ahora.numero, f.Choques), CambiosDeOtros = f.DeOtros };
            }
            PedidoVentaDTO r = f.Resultado;
            r.Version = versionAhora;
            r.UltimaModificacion = ahora.UltimaModificacion;
            r.retencion = ahora.retencion;
            r.Agrupada = ahora.Agrupada;
            r.tipoNotaEntrega = ahora.tipoNotaEntrega;
            r.bultosNota = ahora.bultosNota;
            r.facturaOriginalNota = ahora.facturaOriginalNota;
            r.pedidoOrigen = ahora.pedidoOrigen;
            r.albaranOrigen = ahora.albaranOrigen;
            r.tieneFechasFuturas = ahora.tieneFechasFuturas;
            r.VincularLineas();
            return new ResultadoFusionPedido { SePuede = true, PedidoFusionado = r, CambiosDeOtros = f.DeOtros };
        }

        /// <summary>El motivo del 409, diciendo qué ha cambiado (tres cosas como mucho).</summary>
        public static string MotivoHaCambiado(int numero, IReadOnlyCollection<string> que)
        {
            string detalle = que == null || que.Count == 0 ? "" : $" ({string.Join("; ", que.Take(3))}{(que.Count > 3 ? "…" : "")})";
            return $"El pedido {numero} ha cambiado desde que se pidió{detalle}: pida que lo vuelva a solicitar. Puede denegar la solicitud.";
        }

        /// <summary>Para el detalle de una pendiente que se puede autorizar aunque el pedido haya cambiado.</summary>
        public static string TextoFusion(IReadOnlyCollection<string> cambiosDeOtros)
            => "El pedido ha cambiado desde que se pidió" + (cambiosDeOtros == null || cambiosDeOtros.Count == 0 ? "" : $" ({string.Join("; ", cambiosDeOtros)})") +
               ", pero no afecta a lo solicitado: se puede autorizar.";

        private class Fusion
        {
            public PedidoVentaDTO Resultado { get; set; }
            public List<string> DeOtros { get; } = new List<string>();
            public List<string> Choques { get; } = new List<string>();

            /// <summary>Un dato de la cabecera que HA cambiado otro: si la solicitud no lo toca, el de ahora; si los dos, solo si coinciden.</summary>
            public void Cabecera(string texto, bool tambienLaSolicitud, bool mismoValor, Action tomarElDeAhora)
                => Dato("Cabecera: " + texto, texto, tambienLaSolicitud, mismoValor, tomarElDeAhora);

            public void Dato(string textoDeOtros, string textoChoque, bool tambienLaSolicitud, bool mismoValor, Action tomarElDeAhora)
            {
                DeOtros.Add(textoDeOtros);
                if (!tambienLaSolicitud)
                {
                    tomarElDeAhora();
                }
                else if (!mismoValor)
                {
                    Choques.Add(textoChoque + ", que la solicitud también cambia");
                }
            }
        }

        /// <summary>
        /// La ruta y «Recoge en tienda» (que se calcula de ella y, si el cliente lo manda, el PUT lo compara con la ruta guardada): al tomar la
        /// ruta de ahora, «Recoge en tienda» se queda en «no lo toco»; si no, un «no» leído antes la desharía.
        /// </summary>
        private static void FundirRuta(Fusion f, PedidoVentaDTO antes, PedidoVentaDTO solicitado, PedidoVentaDTO ahora)
        {
            if (Iguales(antes.ruta, ahora.ruta))
            {
                return;
            }
            bool cambiaRecoge = solicitado.RecogeEnTiendaRecibido.HasValue && solicitado.RecogeEnTiendaRecibido != antes.RecogeEnTienda;
            f.Cabecera($"ruta {Valor(Normal(antes.ruta))} → {Valor(Normal(ahora.ruta))}", cambiaRecoge || !Iguales(antes.ruta, solicitado.ruta),
                !cambiaRecoge && Iguales(solicitado.ruta, ahora.ruta), () => f.Resultado.ruta = ahora.ruta);
            f.Resultado.RecogeEnTienda = null;
        }

        /// <summary>El modo de servicio y «servir junto», a la vez. Sin modo (un cliente que no lo conoce), lo que dice es la casilla.</summary>
        private static void FundirModoServicio(Fusion f, PedidoVentaDTO antes, PedidoVentaDTO solicitado, PedidoVentaDTO ahora)
        {
            byte de = Constantes.Pedidos.ModosServicio.Efectivo(antes.modoServicio, antes.servirJunto);
            byte a = Constantes.Pedidos.ModosServicio.Efectivo(ahora.modoServicio, ahora.servirJunto);
            if (de == a && antes.servirJunto == ahora.servirJunto)
            {
                return;
            }
            bool cambiaLaSolicitud = solicitado.modoServicio.HasValue ? solicitado.modoServicio.Value != de : solicitado.servirJunto != antes.servirJunto;
            byte pedido = solicitado.modoServicio ?? Constantes.Pedidos.ModosServicio.Efectivo(antes.modoServicio, solicitado.servirJunto);
            f.Cabecera(de == a
                    ? $"servir junto {Valor(antes.servirJunto)} → {Valor(ahora.servirJunto)}"
                    : $"modo de servicio «{Constantes.Pedidos.ModosServicio.Nombre(de)}» → «{Constantes.Pedidos.ModosServicio.Nombre(a)}»",
                cambiaLaSolicitud, pedido == a, () =>
                {
                    f.Resultado.modoServicio = solicitado.modoServicio.HasValue ? a : (byte?)null;
                    f.Resultado.servirJunto = ahora.servirJunto;
                    f.Resultado.OrigenModoServicio = null; // el modo ya no es el que eligió quien lo pide
                    f.Resultado.ModoServicioSugerido = null;
                });
        }

        /// <summary>El modo de facturación y «mantener junto», a la vez; y la casilla de «Todo ahora» (null = el cliente no la toca).</summary>
        private static void FundirModoFacturacion(Fusion f, PedidoVentaDTO antes, PedidoVentaDTO solicitado, PedidoVentaDTO ahora)
        {
            byte de = Constantes.Pedidos.ModosFacturacion.Efectivo(antes.modoFacturacion, antes.mantenerJunto);
            byte a = Constantes.Pedidos.ModosFacturacion.Efectivo(ahora.modoFacturacion, ahora.mantenerJunto);
            if (de != a)
            {
                bool cambiaLaSolicitud = solicitado.modoFacturacion.HasValue ? solicitado.modoFacturacion.Value != de : solicitado.mantenerJunto != antes.mantenerJunto;
                byte pedido = solicitado.modoFacturacion ?? Constantes.Pedidos.ModosFacturacion.Efectivo(antes.modoFacturacion, solicitado.mantenerJunto);
                f.Cabecera($"modo de facturación «{Constantes.Pedidos.ModosFacturacion.Nombre(de)}» → «{Constantes.Pedidos.ModosFacturacion.Nombre(a)}»",
                    cambiaLaSolicitud, pedido == a, () =>
                    {
                        f.Resultado.modoFacturacion = solicitado.modoFacturacion.HasValue ? a : (byte?)null;
                        f.Resultado.mantenerJunto = ahora.mantenerJunto;
                    });
            }
            if (antes.servirPendienteAlHaberStock != ahora.servirPendienteAlHaberStock)
            {
                f.Cabecera($"servir lo pendiente en cuanto haya stock {Valor(antes.servirPendienteAlHaberStock)} → {Valor(ahora.servirPendienteAlHaberStock)}",
                    solicitado.servirPendienteAlHaberStock.HasValue && solicitado.servirPendienteAlHaberStock != antes.servirPendienteAlHaberStock,
                    solicitado.servirPendienteAlHaberStock == ahora.servirPendienteAlHaberStock,
                    () => f.Resultado.servirPendienteAlHaberStock = ahora.servirPendienteAlHaberStock);
            }
        }

        /// <summary>
        /// Los prepagos, enteros. Una solicitud SIN Version (NestoApp) no quita los que no trae (el PUT los conserva porque no lleva Version);
        /// como el fusionado sí la lleva, se le añaden aquí los que faltan: si no, el PUT los borraría.
        /// </summary>
        private static void FundirPrepagos(Fusion f, PedidoVentaDTO antes, PedidoVentaDTO solicitado, PedidoVentaDTO ahora)
        {
            List<PrepagoDTO> deAntes = Lista(antes.Prepagos);
            List<PrepagoDTO> pedidos = Lista(solicitado.Prepagos);
            List<PrepagoDTO> deAhora = Lista(ahora.Prepagos);
            bool sinVersion = string.IsNullOrWhiteSpace(solicitado.Version);

            var sinCasar = new List<PrepagoDTO>(deAntes);
            bool alguno = false;
            foreach (PrepagoDTO p in pedidos)
            {
                PrepagoDTO igual = sinCasar.FirstOrDefault(x => x.Importe == p.Importe && Iguales(x.CuentaContable, p.CuentaContable)
                    && Iguales(x.ConceptoAdicional, p.ConceptoAdicional) && Iguales(x.Factura, p.Factura)
                    && (!p.FechaCobro.HasValue || p.FechaCobro.Value.Date == x.FechaCobro?.Date)); // sin fecha = no se toca
                if (igual == null)
                {
                    alguno = true;
                }
                else
                {
                    _ = sinCasar.Remove(igual);
                }
            }
            bool cambiaLaSolicitud = alguno || (!sinVersion && sinCasar.Count > 0);
            if (!MismaLista(deAntes, deAhora, ClavePrepago))
            {
                f.Cabecera("prepagos", cambiaLaSolicitud, false, () => f.Resultado.Prepagos = deAhora);
            }
            else if (sinVersion)
            {
                f.Resultado.Prepagos = pedidos.Concat(deAhora.Where(x => string.IsNullOrWhiteSpace(x.Factura)
                    && !pedidos.Any(p => Iguales(p.ConceptoAdicional, x.ConceptoAdicional)))).ToList();
            }
        }

        private static void FundirEfectos(Fusion f, PedidoVentaDTO antes, PedidoVentaDTO solicitado, PedidoVentaDTO ahora)
        {
            if (MismaLista(Lista(antes.Efectos), Lista(ahora.Efectos), ClaveEfecto))
            {
                return;
            }
            bool cambiaLaSolicitud = solicitado.crearEfectosManualmente != antes.crearEfectosManualmente
                || !MismaLista(Lista(antes.Efectos), Lista(solicitado.Efectos), ClaveEfecto);
            f.Cabecera("efectos", cambiaLaSolicitud, false, () =>
            {
                f.Resultado.crearEfectosManualmente = ahora.crearEfectosManualmente;
                f.Resultado.Efectos = Lista(ahora.Efectos);
            });
        }

        /// <summary>El vendedor por grupo de producto: null, vacío o sin vendedor (lo que mandan muchos clientes) es «no lo toco», como en el PUT.</summary>
        private static void FundirVendedoresGrupo(Fusion f, PedidoVentaDTO antes, PedidoVentaDTO solicitado, PedidoVentaDTO ahora)
        {
            List<VendedorGrupoProductoDTO> pedidos = ConVendedor(solicitado);
            if (MismaLista(ConVendedor(antes), ConVendedor(ahora), ClaveVendedorGrupo))
            {
                return;
            }
            f.Cabecera("vendedor por grupo de producto", pedidos.Count > 0 && !MismaLista(ConVendedor(antes), pedidos, ClaveVendedorGrupo), false,
                () => f.Resultado.VendedoresGrupoProducto = Lista(ahora.VendedoresGrupoProducto));
        }

        /// <summary>Por Nº de orden, como el PUT. Las líneas nuevas de la solicitud (Nº 0) y las que quita se quedan como las pide.</summary>
        private static void FundirLineas(Fusion f, PedidoVentaDTO antes, PedidoVentaDTO ahora)
        {
            Dictionary<int, LineaPedidoVentaDTO> deAntes = PorOrden(antes);
            Dictionary<int, LineaPedidoVentaDTO> deAhora = PorOrden(ahora);
            Dictionary<int, LineaPedidoVentaDTO> pedidas = PorOrden(f.Resultado);
            foreach (LineaPedidoVentaDTO nueva in deAhora.Values.Where(l => !deAntes.ContainsKey(l.id)))
            {
                LineaChoque(f, nueva, "añadida" + DeProducto(nueva));
            }
            foreach (LineaPedidoVentaDTO a in deAntes.Values)
            {
                if (!deAhora.TryGetValue(a.id, out LineaPedidoVentaDTO b))
                {
                    LineaChoque(f, a, "quitada" + DeProducto(a));
                    continue;
                }
                foreach (Campo<LineaPedidoVentaDTO> campo in comerciales.Where(c => !c.Iguales(a, b)))
                {
                    LineaChoque(f, a, campo.Texto(a, b));
                }
                _ = pedidas.TryGetValue(a.id, out LineaPedidoVentaDTO s);
                foreach (Campo<LineaPedidoVentaDTO> campo in noComerciales.Where(c => !c.Iguales(a, b)))
                {
                    f.Dato($"Línea {a.id}: {campo.Texto(a, b)}", $"línea {a.id}: {campo.Texto(a, b)}", s != null && !campo.Iguales(a, s),
                        s != null && campo.Iguales(s, b), () =>
                        {
                            if (s != null)
                            {
                                campo.Copiar(s, b);
                            }
                        });
                }
                foreach (Campo<LineaPedidoVentaDTO> campo in delServidor.Where(c => !c.Iguales(a, b)))
                {
                    f.DeOtros.Add($"Línea {a.id}: {campo.Texto(a, b)}");
                    if (s != null)
                    {
                        campo.Copiar(s, b);
                    }
                }
                if (s != null && a.estado != b.estado && Situacion(a.estado) == Situacion(s.estado))
                {
                    s.estado = b.estado; // pendiente ↔ en curso: el de ahora, sin decirlo (no es un cambio de nadie)
                }
            }
        }

        private static void LineaChoque(Fusion f, LineaPedidoVentaDTO l, string que)
        {
            f.DeOtros.Add($"Línea {l.id}: {que}");
            f.Choques.Add($"línea {l.id}: {que}");
        }

        private static string DeProducto(LineaPedidoVentaDTO l) => string.IsNullOrWhiteSpace(l.Producto) ? "" : $", producto {l.Producto.Trim()}";

        // ---------- piezas ----------

        /// <summary>Por JSON, como se guarda en la solicitud (conserva lo que mandó el cliente en «Recoge en tienda»).</summary>
        private static PedidoVentaDTO Copia(PedidoVentaDTO pedido)
        {
            PedidoVentaDTO copia = JsonConvert.DeserializeObject<PedidoVentaDTO>(ServicioAutorizacionesPedido.SerializarPedido(pedido));
            copia.AutorizadoPor = pedido.AutorizadoPor; // no viaja en el JSON
            return copia;
        }

        private static Dictionary<int, LineaPedidoVentaDTO> PorOrden(PedidoVentaDTO pedido)
            => Lista(pedido.Lineas).Where(l => l.id > 0).GroupBy(l => l.id).ToDictionary(g => g.Key, g => g.First());

        private static List<T> Lista<T>(IEnumerable<T> lista) where T : class => (lista ?? Enumerable.Empty<T>()).Where(x => x != null).ToList();

        private static List<VendedorGrupoProductoDTO> ConVendedor(PedidoVentaDTO pedido)
            => Lista(pedido.VendedoresGrupoProducto).Where(v => !string.IsNullOrWhiteSpace(v.vendedor)).ToList();

        private static bool MismaLista<T>(List<T> a, List<T> b, Func<T, string> clave)
            => a.Select(clave).OrderBy(c => c, StringComparer.Ordinal).SequenceEqual(b.Select(clave).OrderBy(c => c, StringComparer.Ordinal), StringComparer.Ordinal);

        private static string ClavePrepago(PrepagoDTO p)
            => string.Join("|", p.Id, Clave(p.Importe), p.CuentaContable?.Trim(), p.ConceptoAdicional?.Trim(), p.Factura?.Trim(), Clave(p.FechaCobro), p.Origen?.Trim());

        private static string ClaveEfecto(EfectoPedidoVentaDTO e)
            => string.Join("|", e.Id, Clave(e.FechaVencimiento), Clave(e.Importe), e.FormaPago?.Trim(), e.Ccc?.Trim());

        private static string ClaveVendedorGrupo(VendedorGrupoProductoDTO v) => $"{v.grupoProducto?.Trim()}|{v.vendedor?.Trim()}";

        private static string Clave(decimal importe) => importe.ToString("0.######", CultureInfo.InvariantCulture);

        private static string Clave(DateTime? fecha) => fecha?.ToString("yyyyMMdd", CultureInfo.InvariantCulture);

        private static string Situacion(short estado)
        {
            if (estado == Constantes.EstadosLineaVenta.PRESUPUESTO)
            {
                return "presupuesto";
            }
            return ReglaModificacionAutorizable.EsViva(new LineaPedidoVentaDTO { estado = estado }) ? "pendiente" : $"servida ({estado})";
        }

        private static bool Iguales(string a, string b) => Equals(Normal(a), Normal(b));

        /// <summary>Los textos de la BD vienen con relleno y los clientes los devuelven recortados, o vacío por null: eso no es un cambio.</summary>
        private static object Normal(object valor)
        {
            if (valor is string s)
            {
                string limpio = s.Replace("\r\n", "\n").Trim();
                return limpio.Length == 0 ? null : limpio;
            }
            return valor;
        }

        private static string Valor(object valor)
        {
            switch (valor)
            {
                case null: return "(vacío)";
                case bool b: return b ? "sí" : "no";
                case DateTime d: return d.ToString(d.TimeOfDay == TimeSpan.Zero ? "dd/MM/yyyy" : "dd/MM/yyyy HH:mm", es);
                case decimal n: return n.ToString("#,##0.00##", es);
                default: return Convert.ToString(valor, es);
            }
        }

        private static string Porcentaje(object valor) => valor is decimal d ? (d * 100).ToString("0.##", es) + " %" : Valor(valor);
    }
}
