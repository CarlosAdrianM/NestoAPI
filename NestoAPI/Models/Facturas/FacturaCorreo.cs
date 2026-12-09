using System;
using System.Collections.Generic;
using System.Linq;
using System.Web;

namespace NestoAPI.Models.Facturas
{
    public class FacturaCorreo
    {
        public string Empresa { get; set; }
        public string Factura { get; set; }
        public string Correo { get; set; }
        /// <summary>App de clientes (09/12/26): el cliente de la factura, para el bloque de la app del correo (null si no se sabe).</summary>
        public string Cliente { get; set; }
    }
}