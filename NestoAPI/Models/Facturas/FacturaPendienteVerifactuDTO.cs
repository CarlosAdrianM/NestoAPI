using System;
using System.Collections.Generic;

namespace NestoAPI.Models.Facturas
{
    /// <summary>
    /// NestoAPI#522: una factura que Verifactu todavía no da por buena, para la ventana de administración
    /// de Nesto: sin registrar (pendiente, rechazada por Verifacti, incidencia técnica, sin datos fiscales)
    /// o registrada pero marcada por la AEAT como incorrecta o rechazada.
    /// </summary>
    public class FacturaPendienteVerifactuDTO
    {
        public string Empresa { get; set; }
        public string Numero { get; set; }
        public string Serie { get; set; }
        public DateTime Fecha { get; set; }
        public string Cliente { get; set; }
        public string Contacto { get; set; }
        public string Nombre { get; set; }
        /// <summary>En qué situación está, en palabras de administración (ver ServicioFacturasPendientesVerifactu).</summary>
        public string Situacion { get; set; }
        /// <summary>El estado tal y como lo devuelve Verifacti (Incorrecto, Rechazado...), o null si no llegó.</summary>
        public string Estado { get; set; }
        /// <summary>Por qué no está registrada: el último error de Verifacti o el motivo de la AEAT.</summary>
        public string Motivo { get; set; }
        /// <summary>Qué hay que hacer para arreglarla.</summary>
        public string QueHacer { get; set; }
        public DateTime? UltimoIntento { get; set; }
        /// <summary>Si tiene sentido pulsar «Reintentar» (no, si no hay camino para declararla desde aquí).</summary>
        public bool PuedeReintentar { get; set; }
        /// <summary>NestoAPI#392: está marcada para declararse como simplificada (F2; si es rectificativa, R5).</summary>
        public bool DeclararSimplificada { get; set; }
        /// <summary>
        /// NestoAPI#392: si tiene sentido ofrecer «Declarar como simplificada»: el problema es el NIF del
        /// destinatario y no es rectificativa ni está ya registrada o marcada. El límite de importe lo valida el endpoint.
        /// </summary>
        public bool PuedeDeclararSimplificada { get; set; }
        /// <summary>11/11/26: apartada con «No declarar» (solo sale con incluirNoDeclaradas=true). «Reintentar» la vuelve a abrir.</summary>
        public bool NoDeclarada { get; set; }
        /// <summary>
        /// 11/11/26: se puede apartar con POST api/Verifactu/NoDeclarar: sin registro, con error de envío, de fecha anterior a la
        /// entrada en vigor de Verifactu (01/01/2027) y antes de ese día. Desde entonces, siempre false.
        /// </summary>
        public bool PuedeNoDeclararse { get; set; }
    }

    /// <summary>11/11/26: cuerpo de POST api/Verifactu/NoDeclarar.</summary>
    public class NoDeclararVerifactuDTO
    {
        public string Empresa { get; set; }
        public string Numero { get; set; }
        /// <summary>Obligatorio (al menos 10 caracteres): por qué no se declara (queda en Modificaciones).</summary>
        public string Motivo { get; set; }
    }

    /// <summary>NestoAPI#392: cuerpo de POST api/Verifactu/DeclararSimplificada.</summary>
    public class DeclararSimplificadaVerifactuDTO
    {
        public string Empresa { get; set; }
        public string Numero { get; set; }
        /// <summary>Obligatorio: por qué no se puede conseguir el NIF (queda en la tabla Modificaciones).</summary>
        public string Motivo { get; set; }
    }

    /// <summary>NestoAPI#522: resultado de reintentar el envío a Verifactu desde la ventana de administración.</summary>
    public class ResultadoReintentoVerifactuDTO
    {
        public bool Exitoso { get; set; }
        public string Mensaje { get; set; }
        /// <summary>La factura tal y como queda si sigue pendiente; null si ya no lo está.</summary>
        public FacturaPendienteVerifactuDTO Factura { get; set; }
        /// <summary>CompletarDatosFiscales (30/12/26): true si es un ensayo (no se ha escrito ni enviado nada).</summary>
        public bool Ensayo { get; set; }
        /// <summary>
        /// CompletarDatosFiscales: los datos fiscales han quedado escritos en la factura. Entonces <see cref="Exitoso"/> y
        /// <see cref="Mensaje"/> son lo que ha dicho Verifactu al enviarla después.
        /// </summary>
        public bool DatosCompletados { get; set; }
        /// <summary>CompletarDatosFiscales: campo a campo, lo que cambiaría (ensayo) o ha cambiado. Null en los demás endpoints.</summary>
        public List<CambioDatoFiscalDTO> Cambios { get; set; }
    }

    /// <summary>Un campo fiscal de la factura que estaba vacío y se rellena con el de la ficha principal del cliente.</summary>
    public class CambioDatoFiscalDTO
    {
        public string Campo { get; set; }
        public string Antes { get; set; }
        public string Despues { get; set; }
    }

    /// <summary>Cuerpo de POST api/Verifactu/CompletarDatosFiscales. Sin «Ensayo», es un ensayo.</summary>
    public class CompletarDatosFiscalesVerifactuDTO
    {
        public string Empresa { get; set; }
        public string Numero { get; set; }
        public bool? Ensayo { get; set; }
    }

    /// <summary>NestoAPI#522: cuerpo de POST api/Verifactu/ReintentarFactura.</summary>
    public class ReintentarFacturaVerifactuDTO
    {
        public string Empresa { get; set; }
        public string Numero { get; set; }
    }
}
