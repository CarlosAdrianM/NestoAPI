using NestoAPI.Models.PedidosVenta;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;

namespace NestoAPI.Infraestructure.Clientes.Demostracion
{
    public enum TipoDecisionDemostracion
    {
        /// <summary>403: no está en la lista (lo de por defecto, también para cualquier acción nueva).</summary>
        Cerrado,
        /// <summary>Se ejecuta la acción de verdad (lectura o cálculo que no escribe).</summary>
        Real,
        /// <summary>No se ejecuta la acción: contesta <see cref="EjemplosCuentaDemostracion"/> (datos de ejemplo o «hecho» simulado).</summary>
        Respuesta
    }

    public class DecisionCuentaDemostracion
    {
        public TipoDecisionDemostracion Tipo { get; set; }
        public string Mensaje { get; set; }
        public HttpStatusCode Estado { get; set; } = HttpStatusCode.OK;
        public Func<ContextoEjemploDemostracion, object> Responder { get; set; }
        /// <summary>Real: si viene «cliente» en la ruta o la consulta, tiene que ser el del token.</summary>
        public bool CompruebaCliente { get; set; } = true;
        /// <summary>Real: si viene «email», tiene que ser el de la cuenta de demostración.</summary>
        public bool CompruebaEmail { get; set; }
    }

    /// <summary>
    /// Cuenta de demostración (revisión de Apple, 15/12/26): LA LISTA CERRADA de lo que puede hacer un token con la marca, por controlador y
    /// acción (el nombre del método). Todo lo que no está aquí: 403 «esto no se guarda», también los GET (una acción nueva nace cerrada; lo
    /// garantiza CuentaDemostracionTests). Pura.
    /// <list type="bullet">
    /// <item>Real: lecturas del catálogo, precios, ofertas, vídeos, eventos, club y de la propia ficha, y cálculos que no escriben (portes,
    /// Ganavisiones). En las reales, «cliente» en la ruta o la consulta tiene que ser el del token (403 si no) y, en el login, «email» el de la
    /// cuenta de demostración: con este token no se lee nada de otro cliente.</item>
    /// <item>Crear pedido: Real, pero el controlador corta antes de cobrar y de PostPedidoVenta (PedidosClienteController).</item>
    /// <item>Ejemplo: pedidos, habituales, extracto, facturas (PDF «SIN VALOR»), productos comprados, buzón: de <see cref="EjemplosCuentaDemostracion"/>.</item>
    /// <item>Simulado: registrar o quitar el dispositivo, marcar avisos leídos o borrarlos, eventos de analítica de ofertas: 200 sin escribir.</item>
    /// <item>Cobros (tarjeta, Aplázame, enlaces de pago): 403 con «no se cobra nada».</item>
    /// </list>
    /// </summary>
    public static class ReglaCuentaDemostracion
    {
        private static DecisionCuentaDemostracion Real(bool compruebaEmail = false)
            => new DecisionCuentaDemostracion { Tipo = TipoDecisionDemostracion.Real, CompruebaEmail = compruebaEmail };

        private static DecisionCuentaDemostracion Ejemplo(Func<ContextoEjemploDemostracion, object> responder)
            => new DecisionCuentaDemostracion { Tipo = TipoDecisionDemostracion.Respuesta, Responder = responder };

        private static DecisionCuentaDemostracion Simulado()
            => new DecisionCuentaDemostracion { Tipo = TipoDecisionDemostracion.Respuesta, Responder = EjemplosCuentaDemostracion.Hecho };

        private static DecisionCuentaDemostracion NoSeCobra()
            => new DecisionCuentaDemostracion { Tipo = TipoDecisionDemostracion.Cerrado, Mensaje = CuentaDemostracion.MENSAJE_NO_SE_COBRA };

        private static readonly DecisionCuentaDemostracion CERRADO
            = new DecisionCuentaDemostracion { Tipo = TipoDecisionDemostracion.Cerrado, Mensaje = CuentaDemostracion.MENSAJE_NO_SE_GUARDA };

        /// <summary>Controladores enteros que pasan: el inicio de sesión (pedir y validar el código, renovar el token; pase y ayuda ya
        /// excluyen el correo de demostración en el propio AuthController) y los informes de errores de la app (solo ELMAH).</summary>
        internal static readonly IReadOnlyCollection<string> CONTROLADORES_REALES = new[] { "Auth", "Errores" };

        /// <summary>La lista cerrada: «Controlador.Acción» → decisión. Sin distinguir mayúsculas.</summary>
        internal static readonly IReadOnlyDictionary<string, Func<DecisionCuentaDemostracion>> ACCIONES
            = new Dictionary<string, Func<DecisionCuentaDemostracion>>(StringComparer.OrdinalIgnoreCase)
            {
                // Login y ficha (solo la de la cuenta de demostración)
                ["Clientes.GetClientePorEmailNif"] = () => Real(compruebaEmail: true),
                ["PersonasContactoCliente.GetPersonasDelCentro"] = () => Real(),
                ["PreferenciasCorreo.GetPreferenciasCorreo"] = () => Real(),
                ["PreferenciasNotificaciones.GetPreferenciasNotificaciones"] = () => Real(),
                ["Club.GetMiClub"] = () => Real(),
                // Materiales de difusión del club (22/12/26): la cuenta de demostración no es socia, así que contestan «no disponible»
                ["Club.GetMateriales"] = () => Real(),
                ["Club.GetDescargarMaterial"] = () => Real(),
                ["Club.GetMiniaturaMaterial"] = () => Real(),

                // Catálogo, precios, ofertas, vídeos y eventos: los de verdad
                ["Productos.GetProducto"] = () => Real(),
                ["Videos.GetVideos"] = () => Real(),
                ["Videos.GetVideoById"] = () => Real(),
                ["Videos.Buscar"] = () => Real(),
                ["Videos.GetVideosPorProducto"] = () => Real(),
                ["OfertasCliente.GetOfertas"] = () => Real(),
                ["OfertasCliente.GetTodas"] = () => Real(),
                ["Ganavisiones.GetGruposBonificables"] = () => Real(),
                ["Ganavisiones.GetProductosBonificables"] = () => Real(),
                ["Eventos.GetEventos"] = () => Real(),
                ["Eventos.GetInscripcionesCliente"] = () => Real(),
                ["Cupones.GetCuponesCliente"] = () => Real(),
                ["ChequesRegalo.GetChequeCliente"] = () => Real(),
                ["PlazosPago.GetCondicionesPago"] = () => Real(),
                ["Tarjetas.GetCapacidades"] = () => Real(),
                ["Tarjetas.GetTarjetas"] = () => Real(),

                // Carrito: cálculos que no escriben (comprobado: PrepararPedido, CalcularTotalDelCarrito, GestorPortes, Ganavisiones)
                ["PedidosCliente.PostPortesCliente"] = () => Real(),
                ["PedidosCliente.PostGanavisionesCliente"] = () => Real(),
                ["PedidosCliente.GetDireccionesCliente"] = () => Real(),
                ["PedidosCliente.GetTiendasRecogida"] = () => Real(),
                ["PedidosCliente.GetAplazameDisponible"] = () => Real(),
                ["PedidosVenta.CalcularPortes"] = () => Real(),
                // Crear el pedido: se prepara y valida de verdad y el controlador corta antes de cobrar y de grabar
                ["PedidosCliente.PostPedidoCliente"] = () => Real(),

                // Cobros: nunca llegan a la pasarela
                ["PedidosCliente.PostPagoCarrito"] = NoSeCobra,
                ["PedidosCliente.PostCarritoAplazame"] = NoSeCobra,
                ["PedidosCliente.GetCobroAplazame"] = NoSeCobra,
                ["Tarjetas.PostAltaTarjeta"] = NoSeCobra,
                ["Pagos.IniciarPago"] = NoSeCobra,
                ["Eventos.PostPagoInscripcion"] = NoSeCobra,

                // Datos del cliente: de ejemplo
                ["PedidosCliente.GetPedidosCliente"] = () => Ejemplo(EjemplosCuentaDemostracion.Pedidos),
                ["PedidosCliente.GetHabitualesCliente"] = () => Ejemplo(EjemplosCuentaDemostracion.Habituales),
                ["PagoAPlazos.GetParaElCliente"] = () => Ejemplo(EjemplosCuentaDemostracion.SinPagoAPlazos),
                ["ExtractosCliente.GetExtractosCliente"] = () => Ejemplo(EjemplosCuentaDemostracion.Extracto),
                ["ExtractosCliente.GetModelo347Pdf"] = () => Ejemplo(EjemplosCuentaDemostracion.Modelo347Pdf),
                ["Facturas.GetFactura"] = () => Ejemplo(EjemplosCuentaDemostracion.FacturaPdf),
                ["PlantillaVentas.GetPlantillaVentas"] = () => Ejemplo(EjemplosCuentaDemostracion.ProductosComprados),
                ["Notificaciones.ObtenerBuzon"] = () => Ejemplo(EjemplosCuentaDemostracion.Buzon),
                ["Notificaciones.ContarNoLeidas"] = () => Ejemplo(EjemplosCuentaDemostracion.NoLeidas),

                // Simulados: contestan como si se hubiera hecho, sin escribir
                ["Notificaciones.RegistrarDispositivo"] = Simulado,
                ["Notificaciones.DesregistrarDispositivo"] = Simulado,
                ["Notificaciones.DesregistrarMiDispositivo"] = Simulado,
                ["Notificaciones.MarcarLeida"] = Simulado,
                ["Notificaciones.MarcarTodasLeidas"] = Simulado,
                ["Notificaciones.EliminarDelBuzon"] = Simulado,
                ["OfertasCliente.PostEventos"] = Simulado,
            };

        /// <summary>LA decisión para una acción. Lo que no está en la lista: 403 (también los GET).</summary>
        public static DecisionCuentaDemostracion Decidir(string controlador, string accion, string metodo)
        {
            if (string.IsNullOrEmpty(controlador))
            {
                return CERRADO;
            }
            if (CONTROLADORES_REALES.Contains(controlador, StringComparer.OrdinalIgnoreCase))
            {
                return Real();
            }
            if (!string.IsNullOrEmpty(accion) && ACCIONES.TryGetValue(controlador + "." + accion, out Func<DecisionCuentaDemostracion> decision))
            {
                return decision();
            }
            return CERRADO;
        }

        /// <summary>
        /// Las comprobaciones de una acción real: «cliente» (ruta o consulta) tiene que ser el del token y «email», el de la cuenta de
        /// demostración. Devuelve el motivo del 403 o null si pasa.
        /// </summary>
        public static string ComprobarReal(DecisionCuentaDemostracion decision, string clienteDelToken, string clientePedido, string emailPedido,
            Func<string, bool> esCorreoDemostracion)
        {
            if (decision == null || decision.Tipo != TipoDecisionDemostracion.Real)
            {
                return null;
            }
            if (decision.CompruebaCliente && !string.IsNullOrWhiteSpace(clientePedido)
                && !string.Equals(clientePedido.Trim(), clienteDelToken?.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                return CuentaDemostracion.MENSAJE_OTRO_CLIENTE;
            }
            if (decision.CompruebaEmail && !(esCorreoDemostracion?.Invoke(emailPedido) ?? false))
            {
                return CuentaDemostracion.MENSAJE_OTRO_CLIENTE;
            }
            return null;
        }

        /// <summary>
        /// ¿Este pedido, de verdad, iría a la pasarela? Con el cobro del carrito o la tarjeta guardada, o si su forma y plazos de pago se cobran en
        /// el momento (<paramref name="seCobraEnElMomento"/>, lo de PoliticaPagoCanal). PagarConTarjeta solo no cuenta: viene a true por defecto.
        /// </summary>
        public static bool PideCobro(PedidoClienteRequest peticion, bool seCobraEnElMomento)
            => seCobraEnElMomento || (peticion != null && (peticion.PagarConTarjetaGuardada || peticion.IdPagoCarrito.HasValue));
    }
}
