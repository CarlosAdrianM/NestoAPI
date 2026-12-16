using NestoAPI.Infraestructure.Clientes;
using NestoAPI.Infraestructure.PedidosVenta.Retencion;
using NestoAPI.Models;
using System;

namespace NestoAPI.Infraestructure.Eventos
{
    /// <summary>
    /// Retención por NIF incorrecto en los cursos (16/12/26; son la mayoría de los casos reales): con el NIF del cliente INCORRECTO y el
    /// interruptor encendido, el curso de pago se para ANTES de empezar, sin dejar nada a medias:
    /// <list type="bullet">
    /// <item>Reservar sin pagar («Inscribir»): no se crea la inscripción (400).</item>
    /// <item>Cobrar la señal en Cajas: no se cobra (el cobro de Cajas exige que el curso se facture solo).</item>
    /// <item>Lo que llega YA cobrado (enlace pagado, transferencia, «Marcar pagada», inscribir ya pagada): no se pierde el cobro. La
    /// facturación del curso se para antes de crear el pedido o la factura (NoAutomatizable, con aviso a Administración) y lo cobrado se
    /// queda a cuenta del cliente, sin liquidar. Con el NIF ya bien, «Facturar» en la inscripción termina lo que falte.</item>
    /// </list>
    /// </summary>
    public static class RetencionNifCursos
    {
        /// <summary>Para los tests: (cliente) → estado. Null = la base de datos, solo lo cacheado (sin AEAT).</summary>
        internal static Func<string, ResultadoValidacionNif> LeerEstado { get; set; }
        internal static Func<bool> Interruptor { get; set; }

        /// <summary>El estado si el curso de este cliente se tiene que parar; null si no (o si no se puede saber: nunca frena por un fallo suyo).</summary>
        public static ResultadoValidacionNif EstadoSiSePara(string empresa, string cliente)
        {
            try
            {
                string empresaLimpia = string.IsNullOrWhiteSpace(empresa) ? Constantes.Empresas.EMPRESA_POR_DEFECTO : empresa.Trim();
                if (empresaLimpia != Constantes.Empresas.EMPRESA_POR_DEFECTO || string.IsNullOrWhiteSpace(cliente)
                    || Constantes.ClientesEspeciales.EsClienteFacturaSimplificada(cliente) || !(Interruptor ?? InterruptorRetencionNif.Encendido)())
                {
                    return null;
                }
                ResultadoValidacionNif estado = (LeerEstado ?? (c => new LectorEstadoNifClientes().LeerSincrono(c)))(cliente.Trim());
                return estado?.Estado == EstadoValidacionNif.Incorrecto ? estado : null;
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"[Retención por NIF] No se ha podido mirar el NIF del cliente {cliente?.Trim()} para su curso (sigue): {ex.Message}", ex));
                return null;
            }
        }

        /// <summary>El 400 de «Inscribir» una reserva de pago. <paramref name="esElCliente"/>: la pide el propio cliente desde la app.</summary>
        public static string MotivoNoInscribir(string empresa, string cliente, string tituloEvento, bool esElCliente)
        {
            ResultadoValidacionNif estado = EstadoSiSePara(empresa, cliente);
            if (estado == null)
            {
                return null;
            }
            return esElCliente
                ? $"No podemos completar su inscripción en «{tituloEvento?.Trim()}»: el NIF de su ficha no consta en la Agencia Tributaria y no " +
                  "podríamos hacerle la factura. Póngase en contacto con nosotros para corregirlo."
                : $"No se puede inscribir al cliente {cliente?.Trim()} en «{tituloEvento?.Trim()}»: su NIF «{estado.Nif}» no está en el censo de la AEAT " +
                  "y luego no se le podría hacer la factura del curso. " + ReglaRetencionNif.COMO_ARREGLARLO_FICHA;
        }

        /// <summary>Por qué no se cobra la señal en Cajas (antes de tocar el dinero), o null.</summary>
        public static string MotivoNoCobrar(EventoInscripcion inscripcion)
        {
            ResultadoValidacionNif estado = EstadoSiSePara(inscripcion?.Empresa, inscripcion?.Cliente);
            return estado == null ? null
                : $"No se puede cobrar la señal: el NIF «{estado.Nif}» del cliente {inscripcion.Cliente?.Trim()} no está en el censo de la AEAT y " +
                  "luego no se le podría hacer la factura del curso. " + ReglaRetencionNif.COMO_ARREGLARLO_FICHA + " Después ya se puede cobrar.";
        }

        /// <summary>Por qué la facturación del curso (ya cobrado) se para antes de crear el pedido o la factura, o null.</summary>
        public static string MotivoNoFacturar(EventoInscripcion inscripcion)
        {
            ResultadoValidacionNif estado = EstadoSiSePara(inscripcion?.Empresa, inscripcion?.Cliente);
            return estado == null ? null
                : $"No se factura el curso de la inscripción {inscripcion.Id}: el NIF «{estado.Nif}» del cliente {inscripcion.Cliente?.Trim()} no está en " +
                  "el censo de la AEAT. Lo cobrado se queda a cuenta del cliente, sin tocar. " + ReglaRetencionNif.COMO_ARREGLARLO_FICHA +
                  " Después, «Facturar» en la inscripción termina la facturación.";
        }
    }
}
