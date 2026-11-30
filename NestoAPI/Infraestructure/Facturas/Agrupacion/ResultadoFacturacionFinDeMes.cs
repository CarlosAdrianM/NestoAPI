using NestoAPI.Models.Facturas;
using System;
using System.Collections.Generic;

namespace NestoAPI.Infraestructure.Facturas.Agrupacion
{
    /// <summary>
    /// Sugerencia 1522: los parámetros del fin de mes, los mismos para la vista previa y para la ejecución.
    /// </summary>
    public class OpcionesFinDeMes
    {
        public string Empresa { get; set; }
        public DateTime FechaCorte { get; set; }
        public string Cliente { get; set; }
        public string Contacto { get; set; }
        /// <summary>Clientes que no entran (recortados).</summary>
        public IList<string> ClientesExcluidos { get; set; } = new List<string>();
        /// <summary>Solo al facturar: null = sin comprobar; con lista, solo esos grupos y con la misma huella.</summary>
        public IList<GrupoConfirmadoFinDeMesDTO> GruposConfirmados { get; set; }
    }

    /// <summary>
    /// NestoAPI#727: resultado de facturar el fin de mes. Cada cliente se procesa aislado: un error en uno no para a los demás.
    /// </summary>
    public class ResultadoFacturacionFinDeMes
    {
        public string Empresa { get; set; }
        public DateTime FechaCorte { get; set; }
        public IList<FacturaFinDeMes> Facturas { get; } = new List<FacturaFinDeMes>();
        /// <summary>Clientes que no se han tocado y por qué (no hay nada que mover, P.O. obligatorio, excluido, etc.).</summary>
        public IList<ClienteFinDeMesSaltado> Saltados { get; } = new List<ClienteFinDeMesSaltado>();
        public IList<ErrorFinDeMes> Errores { get; } = new List<ErrorFinDeMes>();
        /// <summary>Sugerencia 1522: avisos generales (falta la tabla de preferencias, grupos de la previa que ya no están…).</summary>
        public IList<string> Avisos { get; } = new List<string>();
    }

    public class FacturaFinDeMes
    {
        public string Empresa { get; set; }
        public string Cliente { get; set; }
        /// <summary>Sugerencia 1522: el contacto a cuyo nombre sale la factura (el del destino).</summary>
        public string Contacto { get; set; }
        /// <summary>Sugerencia 1522: la clave del grupo (la misma que en la vista previa).</summary>
        public string Clave { get; set; }
        public int PedidoDestino { get; set; }
        public IList<int> PedidosReunidos { get; set; } = new List<int>();
        public int LineasMovidas { get; set; }
        public string NumeroFactura { get; set; }
        /// <summary>Algo que revisar aunque la factura esté hecha (o null).</summary>
        public string Aviso { get; set; }
    }

    public class ClienteFinDeMesSaltado
    {
        public string Empresa { get; set; }
        public string Cliente { get; set; }
        /// <summary>Sugerencia 1522: el contacto del grupo (null si el cliente junta sus contactos o si es un salto por P.O.).</summary>
        public string Contacto { get; set; }
        /// <summary>Sugerencia 1522: la clave del grupo (null en los pedidos con P.O. de la vista previa).</summary>
        public string Clave { get; set; }
        public IList<int> Pedidos { get; set; } = new List<int>();
        public string Motivo { get; set; }
    }

    public class ErrorFinDeMes
    {
        public string Empresa { get; set; }
        public string Cliente { get; set; }
        /// <summary>Sugerencia 1522: el contacto del grupo (null si junta sus contactos).</summary>
        public string Contacto { get; set; }
        /// <summary>Sugerencia 1522: la clave del grupo.</summary>
        public string Clave { get; set; }
        /// <summary>El pedido en el que ya se han reunido los albaranes (si el error es al facturar), o null.</summary>
        public int? PedidoDestino { get; set; }
        public string Mensaje { get; set; }
    }

    /// <summary>
    /// Sugerencia 1522: la vista previa del fin de mes (POST api/FacturacionRutas/FinDeMes/Previa). No escribe nada. Sale de
    /// EXACTAMENTE el mismo código que la ejecución (selección, agrupación, saltos y destino).
    /// </summary>
    public class PreviaFinDeMes
    {
        public string Empresa { get; set; }
        public DateTime FechaCorte { get; set; }
        /// <summary>Una entrada por factura que se haría.</summary>
        public IList<GrupoPreviaFinDeMes> Grupos { get; } = new List<GrupoPreviaFinDeMes>();
        public IList<ClienteFinDeMesSaltado> Saltados { get; } = new List<ClienteFinDeMesSaltado>();
        /// <summary>Grupos que no se han podido preparar (error al leer, etc.).</summary>
        public IList<ErrorFinDeMes> Errores { get; } = new List<ErrorFinDeMes>();
        public IList<string> Avisos { get; } = new List<string>();
        public decimal BaseImponible { get; set; }
        public decimal Total { get; set; }
    }

    public class GrupoPreviaFinDeMes
    {
        /// <summary>Se devuelve tal cual en GruposConfirmados para facturar.</summary>
        public string Clave { get; set; }
        /// <summary>Resumen de lo que se reúne (pedidos, líneas, importes, destino y contacto): si cambia, no se factura.</summary>
        public string Huella { get; set; }
        public string Empresa { get; set; }
        public string Cliente { get; set; }
        /// <summary>El contacto a cuyo nombre saldría la factura.</summary>
        public string Contacto { get; set; }
        /// <summary>true = el cliente junta sus contactos en una factura a la ficha principal.</summary>
        public bool JuntarContactos { get; set; }
        /// <summary>Los contactos de los pedidos que se reúnen (uno solo si es una factura por contacto).</summary>
        public IList<string> ContactosIncluidos { get; set; } = new List<string>();
        public string IVA { get; set; }
        public int PedidoDestino { get; set; }
        public IList<PedidoPreviaFinDeMes> Pedidos { get; set; } = new List<PedidoPreviaFinDeMes>();
        public decimal BaseImponible { get; set; }
        public decimal Total { get; set; }
        /// <summary>Forma y plazos de pago del destino (los de la factura).</summary>
        public string FormaPago { get; set; }
        public string PlazosPago { get; set; }
        /// <summary>La ficha (cliente + contacto de la factura): nombre y dirección a la que saldría.</summary>
        public string Nombre { get; set; }
        public string Direccion { get; set; }
        public string CodigoPostal { get; set; }
        public string Poblacion { get; set; }
        public string Provincia { get; set; }
        /// <summary>Algo que revisar (o null).</summary>
        public string Aviso { get; set; }
    }

    public class PedidoPreviaFinDeMes
    {
        public int Pedido { get; set; }
        public string Contacto { get; set; }
        /// <summary>Los números de albarán (distintos) de las líneas que entran.</summary>
        public IList<int> Albaranes { get; set; } = new List<int>();
        public int Lineas { get; set; }
        public decimal BaseImponible { get; set; }
        public decimal Total { get; set; }
    }
}
