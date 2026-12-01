using NestoAPI.Infraestructure.Facturas;
using System;
using System.Collections.Generic;

namespace NestoAPI.Models.Facturas
{
    /// <summary>Carlos 01/12/26: petición de POST api/Facturas/FacturarLoServido.</summary>
    public class FacturarLoServidoRequestDTO
    {
        public string Empresa { get; set; }
        public int Pedido { get; set; }
        /// <summary>true = no escribe nada: dice qué entraría, qué se queda y el plazo legal.</summary>
        public bool Ensayo { get; set; }
        /// <summary>
        /// El usuario acepta facturar por encima del plazo legal de pago (60 días desde la entrega, Ley 3/2004). null = no lo sabe
        /// confirmar (se factura y Administración lo ve en el resumen del día como «sin confirmación»); false = si supera, 409
        /// PLAZO_LEGAL_SIN_ACEPTAR sin facturar; true = se factura y consta como aceptado por él.
        /// </summary>
        public bool? PlazoLegalAceptado { get; set; }
    }

    /// <summary>Una línea del pedido en «Facturar lo servido» (la que entra en la factura o la que se queda).</summary>
    public class LineaFacturarLoServidoDTO
    {
        /// <summary>Nº de orden de la línea.</summary>
        public int Linea { get; set; }
        public string Producto { get; set; }
        public string Descripcion { get; set; }
        public short Cantidad { get; set; }
        public decimal BaseImponible { get; set; }
        public decimal Total { get; set; }
        /// <summary>Estado de la línea (-1 pendiente, 1 en curso, 2 albarán…).</summary>
        public short Estado { get; set; }
        public int? Picking { get; set; }
    }

    /// <summary>Un albarán que entra en la factura, con sus líneas.</summary>
    public class AlbaranFacturarLoServidoDTO
    {
        public int? Albaran { get; set; }
        public DateTime? Fecha { get; set; }
        public decimal BaseImponible { get; set; }
        public decimal Total { get; set; }
        public List<LineaFacturarLoServidoDTO> Lineas { get; set; } = new List<LineaFacturarLoServidoDTO>();
    }

    /// <summary>Carlos 01/12/26: respuesta de POST api/Facturas/FacturarLoServido (la misma en el ensayo y al facturar).</summary>
    public class FacturarLoServidoDTO
    {
        public string Empresa { get; set; }
        public int Pedido { get; set; }
        public bool Ensayo { get; set; }
        public string Cliente { get; set; }
        public string Contacto { get; set; }
        /// <summary>El modo de facturación que rige (nombre) y que conserva lo que se queda.</summary>
        public string ModoFacturacion { get; set; }
        /// <summary>true = se puede facturar lo servido. false = no (el motivo en <see cref="Motivo"/>).</summary>
        public bool SePuedeFacturar { get; set; }
        /// <summary>Por qué no se puede (de usted), o null.</summary>
        public string Motivo { get; set; }
        /// <summary>Lo que entra en la factura, por albarán.</summary>
        public List<AlbaranFacturarLoServidoDTO> Albaranes { get; set; } = new List<AlbaranFacturarLoServidoDTO>();
        public decimal BaseImponible { get; set; }
        public decimal Total { get; set; }
        /// <summary>Lo que se queda pendiente en el pedido (sin albarán), con su modo de facturación.</summary>
        public List<LineaFacturarLoServidoDTO> LineasPendientes { get; set; } = new List<LineaFacturarLoServidoDTO>();
        public decimal BaseImponiblePendiente { get; set; }
        public decimal TotalPendiente { get; set; }
        public string FormaPago { get; set; }
        public string PlazosPago { get; set; }
        /// <summary>Los vencimientos previstos de la factura (los mismos que <c>PlazoLegal.Vencimientos</c>).</summary>
        public List<DateTime> Vencimientos { get; set; } = new List<DateTime>();
        /// <summary>El plazo legal de pago (60 días desde la entrega); null si no hay nada que facturar o es un abono.</summary>
        public PlazoLegalPago PlazoLegal { get; set; }
        /// <summary>El número de la factura creada (null en el ensayo).</summary>
        public string NumeroFactura { get; set; }
        /// <summary>La empresa de la factura (null en el ensayo).</summary>
        public string EmpresaFactura { get; set; }
        public List<string> Avisos { get; set; } = new List<string>();
    }
}
