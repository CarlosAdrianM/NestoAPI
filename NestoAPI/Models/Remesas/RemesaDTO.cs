using System;
using System.Collections.Generic;

namespace NestoAPI.Models.Remesas
{
    /// <summary>
    /// Remesa de cobros ligera para el grid de RemesasViewModel (Nesto#340, Fase 1C.14 slice 2).
    /// Nombres ASCII: el cliente bindea Numero directamente.
    /// </summary>
    public class RemesaDTO
    {
        public int Numero { get; set; }
        public DateTime Fecha { get; set; }
        public decimal Importe { get; set; }
        public string Banco { get; set; }
    }

    /// <summary>
    /// Movimiento (efecto) incluido en una remesa de cobro (Nesto#340, Fase 1C.14 slice 3).
    /// DTO ligero con las 7 columnas que pinta el grid, en vez de la entidad ExtractoCliente
    /// entera (mismo criterio que en Alquileres).
    /// </summary>
    public class MovimientoRemesaDTO
    {
        public int Id { get; set; }
        public string Cliente { get; set; }
        public string Contacto { get; set; }
        public string Documento { get; set; }
        public string Efecto { get; set; }
        public string Concepto { get; set; }
        public decimal Importe { get; set; }
        public string Ccc { get; set; }
        // Slice 5: el grid de detalle de impagados pinta también la fecha del efecto.
        public DateTime Fecha { get; set; }
        // Carlos 18/12/26 (ADITIVO): la rejilla de impagados tenía estas cuatro columnas siempre en blanco; salen del propio apunte.
        public decimal ImportePdte { get; set; }
        public DateTime? FechaVto { get; set; }
        public string Ruta { get; set; }
        public string Vendedor { get; set; }
        /// <summary>
        /// Nesto#666 (18/12/26, ADITIVO): solo en GET api/Remesas/Impagados/Movimientos, cómo se avisó al cliente antes de girar el
        /// recibo (ReglaAvisoImpagado). Null en los movimientos de una remesa, en los apuntes de gastos y si no se han podido leer las
        /// gestiones.
        /// </summary>
        public AvisoImpagadoDTO Aviso { get; set; }
    }

    /// <summary>
    /// Nesto#666: cómo se avisó al cliente de un recibo que ha vuelto. Tipo "CorreoEstandar" (sin gestión apuntada: el correo de
    /// siempre, que se manda a todos), "Correo", "WhatsApp" o "Llamada" (la más fuerte de sus gestiones). Usuario, Fecha y Resultado,
    /// los de esa gestión (null con el correo estándar).
    /// </summary>
    public class AvisoImpagadoDTO
    {
        public string Tipo { get; set; }
        public string Texto { get; set; }
        public string Usuario { get; set; }
        public DateTime? Fecha { get; set; }
        public string Resultado { get; set; }
        public string TextoResultado { get; set; }
        public string Nota { get; set; }
        /// <summary>Todas las gestiones del recibo, por orden de fecha (vacía con el correo estándar).</summary>
        public List<GestionAvisoImpagadoDTO> Gestiones { get; set; } = new List<GestionAvisoImpagadoDTO>();
    }

    /// <summary>Nesto#666: una gestión del recibo (dbo.RemesasGestionesImpago) tal como se enseña.</summary>
    public class GestionAvisoImpagadoDTO
    {
        public string Tipo { get; set; }
        public string Texto { get; set; }
        public string Usuario { get; set; }
        public DateTime Fecha { get; set; }
        public string Resultado { get; set; }
        public string TextoResultado { get; set; }
        public string Nota { get; set; }
    }

    /// <summary>
    /// Asiento de impagados agrupado para el grid izquierdo de la pestaña Impagados
    /// (Nesto#340, Fase 1C.14 slice 4). Cuenta = nº de movimientos del asiento.
    /// </summary>
    public class ImpagadoRemesaDTO
    {
        public int Asiento { get; set; }
        public DateTime Fecha { get; set; }
        public int Cuenta { get; set; }
    }

    /// <summary>
    /// NestoAPI#332: efecto candidato a entrar en la remesa (modo simulación / preselección).
    /// Preseleccionado = cumple todas las reglas; si no, Motivo explica por qué queda fuera
    /// o retenido. ClienteConNegativos = la puerta de revisión de neteo (#332: el usuario
    /// decide liquidar antes de remesar).
    /// </summary>
    /// <summary>
    /// Nesto#340 Fase 1C.14 slice 7: fichero SEPA de impagados del banco a contabilizar.
    /// </summary>
    public class ContabilizarImpagadosRequest
    {
        public string Fichero { get; set; }
    }

    /// <summary>
    /// Nesto#340 Fase 1C.14 slice 8: efecto de un asiento de impagados con los datos del
    /// cliente, para crear las tareas de Planner de gestión de cobro.
    /// </summary>
    public class TareaImpagadoDTO
    {
        public string Cliente { get; set; }
        public string Contacto { get; set; }
        public DateTime Fecha { get; set; }
        public decimal Importe { get; set; }
        public string Concepto { get; set; }
        public string Vendedor { get; set; }
        public string NombreCliente { get; set; }
        public string Direccion { get; set; }
        public string Ruta { get; set; }
        public string NombreEmpresa { get; set; }
        /// <summary>Carlos 23/12/26 (ADITIVO): Nº de orden del apunte, para casarlo con sus gestiones.</summary>
        public int Id { get; set; }
        /// <summary>
        /// Carlos 23/12/26 (ADITIVO): cómo se avisó al cliente antes de girar el recibo (el mismo <see cref="AvisoImpagadoDTO"/> de la
        /// pestaña Impagados, Nesto#666), para escribirlo en la tarea de Planner. Null si no se han podido leer las gestiones.
        /// </summary>
        public AvisoImpagadoDTO Aviso { get; set; }
    }

    public class EfectoCandidatoDTO
    {
        public int Id { get; set; }
        public string Cliente { get; set; }
        public string Contacto { get; set; }
        public string Documento { get; set; }
        public string Efecto { get; set; }
        public DateTime Fecha { get; set; }
        public DateTime? Vencimiento { get; set; }
        public decimal ImportePendiente { get; set; }
        public string Ccc { get; set; }
        public bool Preseleccionado { get; set; }
        public string Motivo { get; set; }
        public bool ClienteConNegativos { get; set; }

        /// <summary>
        /// Fallo 20/08/26: true = la retención es del gating de entrega (#172: envío sin
        /// confirmar o incidentado) y el usuario puede forzar el efecto en la remesa mandándolo
        /// en EfectosForzados. Las retenciones de IBAN, estado bloqueado o envío DEVUELTO no
        /// son forzables.
        /// </summary>
        public bool Forzable { get; set; }
    }
}
