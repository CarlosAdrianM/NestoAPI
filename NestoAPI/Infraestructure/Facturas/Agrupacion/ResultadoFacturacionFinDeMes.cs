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
        /// <summary>
        /// Carlos 01/12/26 (solo al facturar): claves de los grupos que superan el plazo legal de pago (60 días) y el usuario ha
        /// aceptado facturar igualmente. Solo cuenta con <see cref="GruposConfirmados"/>.
        /// </summary>
        public IList<string> PlazoLegalAceptado { get; set; }
        /// <summary>Novedad 1811: pedidos «Al completar» en su segundo cierre de los que se ha decidido facturar lo servido.</summary>
        public IList<int> FacturarLoServidoDe { get; set; }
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
        /// <summary>Novedad 1811: los pedidos «Al completar» sin completar (pendientes de decidir, los que se quedan y los facturados).</summary>
        public ResultadoAlCompletarFinDeMes AlCompletar { get; } = new ResultadoAlCompletarFinDeMes();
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
        /// <summary>Carlos 01/12/26: el plazo legal de pago (Ley 3/2004) de esta factura (null si no se ha podido mirar).</summary>
        public PlazoLegalPago PlazoLegal { get; set; }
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
        /// <summary>Carlos 01/12/26: código del salto, si lo tiene (PLAZO_LEGAL_SIN_ACEPTAR, RETENIDO); null en los demás.</summary>
        public string Codigo { get; set; }
        /// <summary>Carlos 01/12/26: el plazo legal del grupo cuando se salta por él (Codigo = PLAZO_LEGAL_SIN_ACEPTAR).</summary>
        public PlazoLegalPago PlazoLegal { get; set; }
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
        /// <summary>
        /// Carlos 01/12/26: cuántos grupos superan el plazo legal de pago (60 días desde la entrega) y sus claves. Para facturarlos hay
        /// que mandar sus claves en PlazoLegalAceptado (además de en GruposConfirmados).
        /// </summary>
        public ResumenPlazoLegalFinDeMes GruposQueSuperanPlazoLegal { get; set; } = new ResumenPlazoLegalFinDeMes();
        /// <summary>
        /// Carlos 01/12/26 (Facturación): grupos con algún pedido «Al completar el pedido» al que le quedan líneas sin albarán. El
        /// fin de mes factura lo servido; la pantalla los deja sin marcar para que se decida uno a uno.
        /// </summary>
        public ResumenGruposFinDeMes GruposSinCompletar { get; set; } = new ResumenGruposFinDeMes();
        /// <summary>
        /// Carlos 01/12/26: los clientes retenidos (dbo.RetencionesFinDeMes) que este fin de mes no factura, con quién, por qué, el
        /// tope (día 15 del mes siguiente) y sus albaranes. También salen en Saltados (Codigo = RETENIDO).
        /// </summary>
        public IList<RetenidoFinDeMes> Retenidos { get; set; } = new List<RetenidoFinDeMes>();
        /// <summary>Novedad 1811: los pedidos «Al completar» sin completar, con su límite de tiempo.</summary>
        public PreviaAlCompletarFinDeMes AlCompletar { get; set; } = new PreviaAlCompletarFinDeMes();
    }

    /// <summary>Carlos 01/12/26: un cliente retenido en la vista previa del fin de mes.</summary>
    public class RetenidoFinDeMes
    {
        public string Empresa { get; set; }
        public string Cliente { get; set; }
        public string Nombre { get; set; }
        /// <summary>El mes de la retención (primer día).</summary>
        public DateTime Mes { get; set; }
        public string Motivo { get; set; }
        public string Usuario { get; set; }
        public DateTime FechaTope { get; set; }
        public IList<AlbaranSinFacturar> Albaranes { get; set; } = new List<AlbaranSinFacturar>();
        public decimal Base { get; set; }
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
        /// <summary>
        /// Carlos 01/12/26: el plazo legal de pago (Ley 3/2004): albarán más antiguo, último vencimiento previsto, días, exceso, si
        /// supera y el texto para el usuario. Si Supera, hay que pedir confirmación y mandar la Clave en PlazoLegalAceptado.
        /// </summary>
        public PlazoLegalPago PlazoLegal { get; set; }
        /// <summary>Carlos 01/12/26: algún pedido del grupo es «Al completar el pedido» y le quedan líneas sin albarán.</summary>
        public bool SinCompletar { get; set; }
        /// <summary>Carlos 01/12/26: esos pedidos, con cuántas líneas les quedan (vacía si no hay).</summary>
        public IList<PedidoSinCompletarFinDeMes> PedidosSinCompletar { get; set; } = new List<PedidoSinCompletarFinDeMes>();
        /// <summary>
        /// Novedad 1811: el grupo es la factura propia de lo servido de este pedido (0 = grupo normal). SinCompletar va a false porque ya está
        /// decidido; el detalle, en AlCompletar.Pedidos de la previa.
        /// </summary>
        public int PedidoAlCompletar { get; set; }
    }

    public class PedidoPreviaFinDeMes
    {
        public int Pedido { get; set; }
        public string Contacto { get; set; }
        /// <summary>Los números de albarán (distintos) de las líneas que entran.</summary>
        public IList<int> Albaranes { get; set; } = new List<int>();
        /// <summary>Carlos 01/12/26: los mismos albaranes con su fecha (la más antigua de sus líneas que entran).</summary>
        public IList<AlbaranPreviaFinDeMes> AlbaranesDetalle { get; set; } = new List<AlbaranPreviaFinDeMes>();
        public int Lineas { get; set; }
        public decimal BaseImponible { get; set; }
        public decimal Total { get; set; }
    }
}
