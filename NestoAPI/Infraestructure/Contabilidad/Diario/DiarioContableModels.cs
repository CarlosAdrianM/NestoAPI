using System;
using System.Collections.Generic;

namespace NestoAPI.Infraestructure.Contabilidad.Diario
{
    /// <summary>Nesto#669: un diario contable (tabla Diarios), sin los anulados.</summary>
    public class DiarioContableDTO
    {
        public string Empresa { get; set; }
        public string Numero { get; set; }
        public string Descripcion { get; set; }
        /// <summary>Al contabilizar no se borran sus líneas: se quedan sin fecha para la próxima vez.</summary>
        public bool Predefinido { get; set; }
        /// <summary>Diario de caja: solo se contabilizan (y se borran) las líneas con CajaLiquidada.</summary>
        public bool Caja { get; set; }
        public bool Sistema { get; set; }
    }

    /// <summary>
    /// Nesto#669: una línea de PreContabilidad. <see cref="Fecha"/> null = sin fecha (en la tabla, 01/01/1753: así la deja prdContabilizar en
    /// los diarios predefinidos). Los importes de IVA y del apunte los calcula el disparador: son solo de lectura.
    /// </summary>
    public class LineaDiarioDTO
    {
        public int NumeroOrden { get; set; }
        public string Empresa { get; set; }
        public string Diario { get; set; }
        /// <summary>1 cuenta contable, 2 cliente, 3 proveedor.</summary>
        public string TipoCuenta { get; set; }
        public string TipoApunte { get; set; }
        public string Cuenta { get; set; }
        public string Contacto { get; set; }
        public string Concepto { get; set; }
        public decimal Debe { get; set; }
        public decimal Haber { get; set; }
        public DateTime? Fecha { get; set; }
        public string Documento { get; set; }
        public string Efecto { get; set; }
        public int? Asiento { get; set; }
        public string Contrapartida { get; set; }
        public string Delegacion { get; set; }
        public string FormaVenta { get; set; }
        public string Departamento { get; set; }
        public string CentroCoste { get; set; }
        public string IvaClienteProveedor { get; set; }
        public string IvaProducto { get; set; }
        public DateTime? FechaVencimiento { get; set; }
        public string FormaPago { get; set; }
        public string Vendedor { get; set; }
        public string Ccc { get; set; }
        public int? Liquidado { get; set; }
        public string Ruta { get; set; }
        public bool CajaLiquidada { get; set; }
        public string DocumentoProveedor { get; set; }
        public string Origen { get; set; }
        public string TipoRuta { get; set; }
        public DateTime? FechaProveedor { get; set; }
        public string Remesa { get; set; }
        public bool AsientoAutomatico { get; set; }

        // ---- Solo de lectura ----
        public decimal ImporteIva { get; set; }
        /// <summary>Debe − Haber + IVA: lo que suma la línea en su asiento (si no lleva contrapartida).</summary>
        public decimal ImporteApunte { get; set; }
        public string NombreCuenta { get; set; }
        public string NombreContrapartida { get; set; }
        public string Usuario { get; set; }
        /// <summary>Huella del contenido: vuelve en el PUT y al contabilizar, para saber si otro la ha cambiado.</summary>
        public string Version { get; set; }
    }

    public class CuentaDiarioConsulta
    {
        public string TipoCuenta { get; set; }
        public string Cuenta { get; set; }
        public string Contacto { get; set; }
    }

    public class PeticionCuentasDiario
    {
        public string Empresa { get; set; }
        public List<CuentaDiarioConsulta> Cuentas { get; set; }
    }

    /// <summary>La ficha de una cuenta contable, un cliente o un proveedor. Sin contacto en la consulta, el del principal.</summary>
    public class CuentaDiarioDTO
    {
        public string TipoCuenta { get; set; }
        public string Cuenta { get; set; }
        public string Contacto { get; set; }
        public string Nombre { get; set; }
        public bool Existe { get; set; }
        public bool Anulada { get; set; }
        /// <summary>Por qué no se puede usar; null si está bien.</summary>
        public string Mensaje { get; set; }
    }

    public class LineaEnPantallaDiario
    {
        public int NumeroOrden { get; set; }
        public string Version { get; set; }
    }

    /// <summary>
    /// POST api/DiarioContable/Contabilizar. <see cref="Lineas"/>: las que el usuario tiene en pantalla, con su Version. Con
    /// <see cref="Ensayo"/> (por defecto) solo valida.
    /// </summary>
    public class PeticionContabilizarDiario
    {
        public string Empresa { get; set; }
        public string Diario { get; set; }
        public bool Ensayo { get; set; } = true;
        public List<LineaEnPantallaDiario> Lineas { get; set; }
    }

    public class AvisoLineaDiario
    {
        public int NumeroOrden { get; set; }
        public int? Asiento { get; set; }
        public string Mensaje { get; set; }
    }

    public class ResultadoContabilizarDiario
    {
        public bool Ensayo { get; set; }
        /// <summary>El diario se puede contabilizar tal como está.</summary>
        public bool Correcto { get; set; }
        public bool Contabilizado { get; set; }
        /// <summary>DIARIO_CAMBIADO, DIARIO_CON_ERRORES, DIARIO_SIN_LINEAS o null.</summary>
        public string Codigo { get; set; }
        public string Mensaje { get; set; }
        /// <summary>Impiden contabilizar.</summary>
        public List<AvisoLineaDiario> Errores { get; set; } = new List<AvisoLineaDiario>();
        /// <summary>No lo impiden.</summary>
        public List<AvisoLineaDiario> Avisos { get; set; } = new List<AvisoLineaDiario>();
        public int Lineas { get; set; }
        public int Asientos { get; set; }
        /// <summary>El número del último asiento contabilizado (lo que devuelve prdContabilizar); 0 en el ensayo.</summary>
        public int UltimoAsiento { get; set; }
    }
}
