using NestoAPI.Models;
using System;

namespace NestoAPI.Infraestructure.Facturas.RestoAlContado
{
    /// <summary>Lo que sale de comprobar el resto al contado al guardar un pedido (si no hay que preguntar, null).</summary>
    public class ResultadoRestoAlContadoAlGuardar
    {
        /// <summary>El usuario lo ha aceptado: se guarda DESPUÉS de guardar el pedido (<see cref="ServicioRestoAlContado.GuardarAceptacion"/>).</summary>
        public AceptacionRestoAlContado AGuardar { get; set; }
        /// <summary>Para quien no sabe preguntar: el aviso de que no se ha aceptado (va en los avisos del PUT/POST).</summary>
        public AvisoPedidoDTO Aviso { get; set; }
    }

    /// <summary>
    /// Carlos 15/12/26: el resto al contado de un pedido «Por entregas» con plazos partidos (<see cref="ReglaRestoAlContado"/>). Las dos
    /// puntas: al guardar el pedido (PUT y POST de PedidosVenta) se pregunta y se guarda la aceptación; al facturar
    /// (<see cref="ServicioFacturas.CrearFactura(string, int, string, string, OpcionesPlazoLegalFactura)"/>, el único sitio que llama a
    /// prdCrearFacturaVta) se decide. Detrás del interruptor <see cref="ReglaRestoAlContado.CLAVE_INTERRUPTOR"/> (sin fila = apagado).
    /// </summary>
    public class ServicioRestoAlContado
    {
        private readonly IRepositorioRestoAlContado repositorio;

        /// <summary>Solo tests: lo que va a ELMAH.</summary>
        internal static Action<Exception> Registrador { get; set; } = e => ElmahHelper.Log(e);

        public ServicioRestoAlContado(IRepositorioRestoAlContado repositorio)
        {
            this.repositorio = repositorio ?? throw new ArgumentNullException(nameof(repositorio));
        }

        /// <summary>
        /// ANTES de guardar el pedido. Si hay que preguntar: con <paramref name="acepta"/> = true devuelve la aceptación a guardar; con
        /// <paramref name="avisa"/> = true (el cliente sabe preguntar) lanza el 409 <see cref="ReglaRestoAlContado.CODIGO"/> sin guardar
        /// nada; si no, devuelve el aviso de que no se ha aceptado. Apagado, sin tabla o si no se puede leer: null (todo como hoy).
        /// </summary>
        /// <param name="modoAntes">El modo de facturación efectivo guardado; null al crear.</param>
        public ResultadoRestoAlContadoAlGuardar AlGuardar(string empresa, int? pedido, string cliente, string contacto, string contactoCobro,
            byte? modoAntes, string plazosAntes, byte modoDespues, string plazosDespues, bool notaEntrega, bool? avisa, bool? acepta, string usuario)
        {
            CondicionRestoAlContado condicion;
            try
            {
                if (modoDespues != Constantes.Pedidos.ModosFacturacion.POR_ENTREGAS || notaEntrega
                    || !ReglaRestoAlContado.EsNuevo(modoAntes, plazosAntes, modoDespues, plazosDespues)
                    || !repositorio.InterruptorEncendido() || !repositorio.PuedeGuardarAceptaciones())
                {
                    return null;
                }
                string contactoDeCobro = string.IsNullOrWhiteSpace(contactoCobro) ? contacto : contactoCobro;
                condicion = repositorio.LeerCondicion(empresa, cliente, contactoDeCobro, plazosDespues);
            }
            catch (Exception ex)
            {
                Registrador(new Exception($"[Resto al contado] No se ha podido comprobar el pedido {pedido} al guardarlo (se guarda como hoy): {ex.Message}", ex));
                return null;
            }
            if (!ReglaRestoAlContado.HayQuePreguntar(modoAntes, plazosAntes, modoDespues, plazosDespues, condicion, notaEntrega))
            {
                return null;
            }
            decimal minimo = condicion.ImporteMinimo.Value;
            if (acepta == true)
            {
                return new ResultadoRestoAlContadoAlGuardar
                {
                    AGuardar = new AceptacionRestoAlContado
                    {
                        Empresa = empresa?.Trim(),
                        Pedido = pedido ?? 0,
                        PlazosPago = plazosDespues?.Trim(),
                        ImporteMinimo = minimo,
                        Usuario = usuario,
                        Fecha = DateTime.Now
                    }
                };
            }
            if (avisa == true)
            {
                throw ReglaRestoAlContado.Error(empresa, pedido, plazosDespues, minimo);
            }
            return new ResultadoRestoAlContadoAlGuardar
            {
                Aviso = new AvisoPedidoDTO
                {
                    Tipo = ReglaRestoAlContado.TIPO_AVISO_SIN_ACEPTAR,
                    Mensaje = ReglaRestoAlContado.AvisoSinAceptar(plazosDespues, minimo),
                    Datos = new { PlazosPago = plazosDespues?.Trim(), ImporteMinimo = minimo }
                }
            };
        }

        /// <summary>DESPUÉS de guardar el pedido: guarda la aceptación. Nunca lanza: si no puede, ELMAH y el aviso de que no se ha guardado.</summary>
        public AvisoPedidoDTO GuardarAceptacion(ResultadoRestoAlContadoAlGuardar resultado, int pedido)
        {
            AceptacionRestoAlContado aceptacion = resultado?.AGuardar;
            if (aceptacion == null)
            {
                return null;
            }
            aceptacion.Pedido = pedido;
            try
            {
                repositorio.GuardarAceptacion(aceptacion);
                return new AvisoPedidoDTO
                {
                    Tipo = ReglaRestoAlContado.TIPO_AVISO_ACEPTADO,
                    Mensaje = ReglaRestoAlContado.AvisoAceptado(aceptacion.PlazosPago, aceptacion.ImporteMinimo, aceptacion.Usuario),
                    Datos = new { aceptacion.PlazosPago, aceptacion.ImporteMinimo }
                };
            }
            catch (Exception ex)
            {
                Registrador(new Exception($"[Resto al contado] Pedido {pedido}: no se ha podido guardar la aceptación de {aceptacion.Usuario} " +
                    $"(plazos {aceptacion.PlazosPago}, mínimo {aceptacion.ImporteMinimo}): {ex.Message}", ex));
                return new AvisoPedidoDTO
                {
                    Tipo = ReglaRestoAlContado.TIPO_AVISO_NO_GUARDADO,
                    Mensaje = ReglaRestoAlContado.AvisoNoGuardado(aceptacion.PlazosPago),
                    Datos = new { aceptacion.PlazosPago, aceptacion.ImporteMinimo }
                };
            }
        }

        /// <summary>
        /// Al facturar, ANTES de escribir nada: ¿esta factura va al contado? Nunca lanza (si no puede leer: ELMAH y con sus plazos, como hoy).
        /// Null si el interruptor está apagado.
        /// </summary>
        public DecisionRestoAlContado DecidirAlFacturar(CabPedidoVta cabecera, string empresa, int pedido)
        {
            try
            {
                if (cabecera == null || !repositorio.InterruptorEncendido())
                {
                    return null;
                }
                byte modo = Constantes.Pedidos.ModosFacturacion.Efectivo(cabecera.ModoFacturacion, cabecera.MantenerJunto);
                if (modo != Constantes.Pedidos.ModosFacturacion.POR_ENTREGAS)
                {
                    return DecisionRestoAlContado.No("El pedido no está «Por entregas».");
                }
                AceptacionRestoAlContado aceptacion = repositorio.LeerAceptacion(empresa, pedido);
                if (aceptacion == null || !ReglaRestoAlContado.MismosPlazos(aceptacion.PlazosPago, cabecera.PlazosPago))
                {
                    return ReglaRestoAlContado.DecidirAlFacturar(aceptacion, cabecera.PlazosPago, modo, null, cabecera.FijarPrimerVto, cabecera.Forma_Pago, empresa);
                }
                SituacionPedidoRestoAlContado situacion = repositorio.LeerSituacion(empresa, pedido);
                return ReglaRestoAlContado.DecidirAlFacturar(aceptacion, cabecera.PlazosPago, modo, situacion, cabecera.FijarPrimerVto,
                    cabecera.Forma_Pago, empresa);
            }
            catch (Exception ex)
            {
                Registrador(new Exception($"[Resto al contado] No se ha podido decidir si el pedido {pedido} se factura al contado (se factura con sus plazos): {ex.Message}", ex));
                return DecisionRestoAlContado.No("No se ha podido leer: " + ex.Message);
            }
        }

        /// <summary>Pone los plazos de la factura (CONTADO) o devuelve los del pedido. Lanza si falla (el llamador decide).</summary>
        public void CambiarPlazos(string empresa, int pedido, string plazos) => repositorio.CambiarPlazosConservandoModo(empresa, pedido, plazos);
    }
}
