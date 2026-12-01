using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.Facturas.Agrupacion
{
    /// <summary>
    /// NestoAPI#727: orquestador del fin de mes. Pide a la estrategia los grupos (por cliente o, sugerencia 1522, por contacto),
    /// reúne los albaranes con el motor, lo deja en Modificaciones y factura el pedido destino por <c>ServicioFacturas.CrearFactura</c>
    /// (único call site de prdCrearFacturaVta).
    /// </summary>
    public interface IServicioFacturarFinDeMes
    {
        Task<ResultadoFacturacionFinDeMes> Facturar(OpcionesFinDeMes opciones, string usuario);

        /// <summary>Sugerencia 1522: lo que haría <see cref="Facturar"/> con las mismas opciones, sin escribir nada.</summary>
        PreviaFinDeMes Previa(OpcionesFinDeMes opciones);

        /// <summary>
        /// Carlos 01/12/26: cambia la forma y los plazos de pago de TODOS los pedidos de un grupo de la vista previa (o, con Ensayo,
        /// dice cómo quedaría). Lanza NestoBusinessException (400; 409 si el grupo ha cambiado o ya no está).
        /// </summary>
        CambioPlazosGrupoFinDeMes CambiarPlazosGrupo(OpcionesCambioPlazosFinDeMes opciones, string usuario);
    }
}
