using NestoAPI.Models.Sincronizacion;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;

namespace NestoAPI.Infraestructure.Sincronizacion.ProductosPublicados
{
    /// <summary>
    /// Interruptor de la huella de productos (ParametrosUsuario empresa 1 «(defecto)», <see cref="ConfiguracionHuellaProductos.CLAVE_MODO"/>).
    /// Sin fila = <see cref="Sombra"/>.
    /// </summary>
    public enum ModoHuellaProductos
    {
        /// <summary>Como antes de la huella: se manda todo y no se calcula ni se apunta nada.</summary>
        Apagado,
        /// <summary>Se manda TODO como antes, pero se calcula la huella y se apunta lo que se habría ahorrado (por defecto).</summary>
        Sombra,
        /// <summary>Lo idéntico a lo último enviado no se manda (salvo la red de seguridad y lo forzado).</summary>
        Encendido
    }

    /// <summary>Por qué se manda (o no) un mensaje de producto. Es también la columna Motivo del resumen diario.</summary>
    public enum MotivoEnvioProducto
    {
        /// <summary>Sin huella guardada (nunca se ha mandado desde que existe la tabla).</summary>
        Nuevo,
        /// <summary>Lo que se va a mandar es distinto de lo último enviado.</summary>
        Cambio,
        /// <summary>A demanda (Republicar, Publicar/{id}, PublicarTodos, la ficha de la tienda, los reintentos de Pub/Sub).</summary>
        Forzado,
        /// <summary>Idéntico, pero han pasado los días de la red de seguridad desde el último envío.</summary>
        RedSeguridad,
        /// <summary>Idéntico a lo último enviado y dentro de la red de seguridad: con la huella encendida, no se manda.</summary>
        Identico
    }

    /// <summary>Lo guardado de un producto en <c>dbo.ProductosPublicados</c>.</summary>
    public class ProductoPublicadoRegistrado
    {
        public string Huella { get; set; }
        /// <summary>El último envío que CUENTA para la red de seguridad (en sombra, el último que de verdad habría salido).</summary>
        public DateTime? FechaEnvio { get; set; }
        /// <summary>Marcado por Republicar: la próxima publicación se manda sí o sí.</summary>
        public bool ForzarEnvio { get; set; }
    }

    public class DecisionEnvioProducto
    {
        /// <summary>Lo que dice la regla (con la huella encendida, lo que se hace). En sombra se manda siempre.</summary>
        public bool Mandar { get; set; }
        public MotivoEnvioProducto Motivo { get; set; }
        /// <summary>Los días de red de seguridad que se han aplicado (7 o 3).</summary>
        public int DiasRedSeguridad { get; set; }
    }

    /// <summary>Configuración de la huella, leída de ParametrosUsuario (sin fila, los valores por defecto).</summary>
    public class ConfiguracionHuellaProductos
    {
        public const string CLAVE_MODO = "Tienda.HuellaProductos";
        public const string CLAVE_DIAS_RED = "Tienda.HuellaProductos.DiasRed";
        public const string CLAVE_DIAS_RED_BAJA_O_STOCK = "Tienda.HuellaProductos.DiasRedBajaOStock";
        public const int DIAS_RED_POR_DEFECTO = 7;
        public const int DIAS_RED_BAJA_O_STOCK_POR_DEFECTO = 3;

        public ModoHuellaProductos Modo { get; set; } = ModoHuellaProductos.Sombra;
        public int DiasRedSeguridad { get; set; } = DIAS_RED_POR_DEFECTO;
        public int DiasRedSeguridadBajaOStock { get; set; } = DIAS_RED_BAJA_O_STOCK_POR_DEFECTO;

        public static ConfiguracionHuellaProductos PorDefecto() => new ConfiguracionHuellaProductos();

        /// <summary>
        /// De las filas leídas (clave → valor). Modo: «Apagado», «Sombra» o «Encendido» (también 0/1/2, sin distinguir mayúsculas); sin
        /// fila o cualquier otra cosa, Sombra (lo prudente: se manda todo). Días: entero ≥ 1; si no, el valor por defecto.
        /// </summary>
        public static ConfiguracionHuellaProductos Desde(IDictionary<string, string> valores)
        {
            ConfiguracionHuellaProductos c = PorDefecto();
            if (valores == null)
            {
                return c;
            }
            Dictionary<string, string> v = valores.ToDictionary(k => k.Key?.Trim() ?? string.Empty, k => k.Value?.Trim(), StringComparer.OrdinalIgnoreCase);
            c.Modo = InterpretarModo(v.TryGetValue(CLAVE_MODO, out string modo) ? modo : null);
            c.DiasRedSeguridad = Dias(v, CLAVE_DIAS_RED, DIAS_RED_POR_DEFECTO);
            c.DiasRedSeguridadBajaOStock = Dias(v, CLAVE_DIAS_RED_BAJA_O_STOCK, DIAS_RED_BAJA_O_STOCK_POR_DEFECTO);
            return c;
        }

        public static ModoHuellaProductos InterpretarModo(string valor)
        {
            switch (valor?.Trim().ToUpperInvariant())
            {
                case "APAGADO":
                case "0":
                    return ModoHuellaProductos.Apagado;
                case "ENCENDIDO":
                case "2":
                    return ModoHuellaProductos.Encendido;
                default:
                    return ModoHuellaProductos.Sombra;
            }
        }

        private static int Dias(Dictionary<string, string> v, string clave, int porDefecto)
            => v.TryGetValue(clave, out string texto) && int.TryParse(texto, NumberStyles.Integer, CultureInfo.InvariantCulture, out int dias) && dias >= 1
                ? dias
                : porDefecto;
    }

    /// <summary>
    /// LA REGLA (pura) de la sincronización sin repetidos de productos (Carlos 09/12/26): ¿se manda este mensaje de producto?
    /// <list type="number">
    /// <item>A demanda (forzado por quien publica o marcado por Republicar): sí.</item>
    /// <item>Sin huella guardada: sí (Nuevo).</item>
    /// <item>Huella distinta de la última enviada: sí (Cambio).</item>
    /// <item>Idéntica, pero desde el último envío han pasado los días de la red de seguridad: sí (RedSeguridad). 7 por defecto; 3 si el
    ///   producto está dado de baja (Estado negativo) o tiene stock: la tienda descuenta sola al vender y solo se corrige con nuestro
    ///   mensaje, y un nulo con existencias solo se desactiva al llegarle el SIGUIENTE mensaje. La piden la tienda y Odoo.</item>
    /// <item>Si no: no (Identico).</item>
    /// </list>
    /// </summary>
    public static class ReglaEnvioProducto
    {
        public static DecisionEnvioProducto Decidir(string huella, ProductoPublicadoRegistrado anterior, bool forzar, DateTime ahora,
            ConfiguracionHuellaProductos configuracion, bool bajaOConStock)
        {
            ConfiguracionHuellaProductos c = configuracion ?? ConfiguracionHuellaProductos.PorDefecto();
            int dias = bajaOConStock ? c.DiasRedSeguridadBajaOStock : c.DiasRedSeguridad;
            DecisionEnvioProducto decision = new DecisionEnvioProducto { Mandar = true, DiasRedSeguridad = dias };
            if (forzar || anterior?.ForzarEnvio == true)
            {
                decision.Motivo = MotivoEnvioProducto.Forzado;
            }
            else if (anterior == null || string.IsNullOrWhiteSpace(anterior.Huella))
            {
                decision.Motivo = MotivoEnvioProducto.Nuevo;
            }
            else if (!HuellaMensajeSync.Iguales(anterior.Huella, huella))
            {
                decision.Motivo = MotivoEnvioProducto.Cambio;
            }
            else if (!anterior.FechaEnvio.HasValue || ahora - anterior.FechaEnvio.Value >= TimeSpan.FromDays(dias))
            {
                decision.Motivo = MotivoEnvioProducto.RedSeguridad;
            }
            else
            {
                decision.Mandar = false;
                decision.Motivo = MotivoEnvioProducto.Identico;
            }
            return decision;
        }

        /// <summary>Dado de baja (Estado negativo) o con stock (físico o disponible en algún almacén, disponible total o montable de kit).</summary>
        public static bool EsBajaOConStock(ProductoSyncMessage mensaje)
        {
            if (mensaje == null)
            {
                return false;
            }
            if (mensaje.Estado.HasValue && mensaje.Estado.Value < 0)
            {
                return true;
            }
            return mensaje.CantidadDisponibleTotal > 0
                || (mensaje.Stocks?.Any(s => s != null && (s.Stock > 0 || s.CantidadDisponible > 0 || s.CantidadMontable > 0)) ?? false);
        }

        /// <summary>Lo que NO entra en la huella de un producto: el envoltorio (Tabla, Source) y quién lo cambió (Usuario). Ningún otro.</summary>
        public static readonly IReadOnlyList<string> CAMPOS_FUERA_HUELLA = new[]
        {
            nameof(ProductoSyncMessage.Tabla), nameof(ProductoSyncMessage.Source), nameof(ProductoSyncMessage.Usuario)
        };

        /// <summary>
        /// La huella del mensaje de producto. Entra TODO lo que el receptor puede usar, también el detalle de <c>Stocks</c> por almacén
        /// (stock, pendientes, disponible, montable y fecha estimada de recepción: la tienda usa el stock y Odoo puede usar el resto).
        /// Fuera: Tabla, Source y Usuario (el Usuario es lo que casi siempre cambia entre dos mensajes iguales, según la tienda).
        /// Orden: <c>Stocks</c> por almacén, <c>ProductosKit</c> y <c>ComponentesKit</c> por referencia. <c>CategoriasSecundarias</c> NO se
        /// ordena: su orden es el de la pantalla y forma parte del contrato (#414).
        /// </summary>
        public static string Huella(ProductoSyncMessage mensaje)
            => HuellaMensajeSync.Calcular(mensaje, CAMPOS_FUERA_HUELLA, o =>
            {
                HuellaMensajeSync.OrdenarArreglo(o, nameof(ProductoSyncMessage.Stocks), e => HuellaMensajeSync.Texto(e, "Almacen"));
                HuellaMensajeSync.OrdenarArreglo(o, nameof(ProductoSyncMessage.ProductosKit), e => HuellaMensajeSync.Texto(e));
                HuellaMensajeSync.OrdenarArreglo(o, nameof(ProductoSyncMessage.ComponentesKit), e => HuellaMensajeSync.Texto(e, "ProductoId"));
            });
    }
}
