namespace NestoAPI.Models.Informes
{
    /// <summary>
    /// Sugerencia 1533 (01/12/26): fila del «Resumen de ventas» con Unión Láser aparte. Hereda las columnas del informe oficial
    /// (VtaNV, VtaCV, VtaTotal… tal cual las da prdInformeResumenVentas, sin tocar) y añade la separación:
    /// AnnoActual/AnnoAnterior/DiferenciaEuros/DiferenciaPorcentaje SIN los aparatos de Unión Láser y las tres columnas de Unión Láser.
    /// Por construcción: (sin UL) + (UL) = oficial, en año actual, año anterior y diferencia.
    /// </summary>
    public class ResumenVentasUnionLaserDTO : ResumenVentasDTO
    {
        /// <summary>Año actual sin Unión Láser = (VtaNV + VtaVC + VtaUL) − UnionLaserActual.</summary>
        public decimal AnnoActual { get; set; }
        /// <summary>Año anterior sin Unión Láser = VtaCV − UnionLaserAnterior.</summary>
        public decimal AnnoAnterior { get; set; }
        /// <summary>Diferencia (€) sin Unión Láser = VtaTotal − UnionLaserDiferencia.</summary>
        public decimal DiferenciaEuros { get; set; }
        /// <summary>Ratio (0,125 = +12,5 %) con la misma regla que el informe oficial cuando el año anterior es 0.</summary>
        public decimal DiferenciaPorcentaje { get; set; }

        public decimal UnionLaserActual { get; set; }
        public decimal UnionLaserAnterior { get; set; }
        public decimal UnionLaserDiferencia { get; set; }
    }

    /// <summary>Lo que devuelve la consulta de la parte de Unión Láser: por vendedor, grupo (FAC/ALB) y periodo.</summary>
    public class VentaUnionLaserDTO
    {
        public string Vendedor { get; set; }
        public string Grupo { get; set; }
        /// <summary>true = mismo periodo un año antes (solo facturas, como el procedimiento oficial).</summary>
        public bool Anterior { get; set; }
        public decimal Venta { get; set; }
    }
}
