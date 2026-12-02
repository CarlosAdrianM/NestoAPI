using System;
using System.Collections.Generic;

namespace NestoAPI.Models.Informes
{
    /// <summary>
    /// GET api/Informes/CuentaExplotacionSedes (Carlos 02/12/26): la cuenta de explotación por sedes, tal cual la da
    /// Infraestructure/Informes/CuentaExplotacionSedes.sql (sus cuatro rejillas).
    /// </summary>
    public class CuentaExplotacionSedesDTO
    {
        public DateTime FechaDesde { get; set; }
        public DateTime FechaHasta { get; set; }
        public bool SepararCursos { get; set; }
        /// <summary>Las columnas de importe, en su orden: Algete, Reina, Alcobendas (y luego Total).</summary>
        public List<string> Sedes { get; set; } = new List<string>();
        /// <summary>Rejilla 1: el informe, en el orden del SQL.</summary>
        public List<FilaCuentaExplotacionSedesDTO> Filas { get; set; } = new List<FilaCuentaExplotacionSedesDTO>();
        /// <summary>Rejilla 2.</summary>
        public CuadreCuentaExplotacionSedesDTO Cuadre { get; set; }
        /// <summary>Rejilla 3: cuentas con saldo que no entran en ningún concepto.</summary>
        public List<CuentaSinClasificarDTO> CuentasSinClasificar { get; set; } = new List<CuentaSinClasificarDTO>();
        /// <summary>Rejilla 4: cuentas con saldo que entran en más de un concepto (cuentan dos veces).</summary>
        public List<CuentaRepetidaDTO> CuentasRepetidas { get; set; } = new List<CuentaRepetidaDTO>();
        /// <summary>Frases de usted listas para enseñar (vacía si cuadra y no hay cuentas sin clasificar ni repetidas).</summary>
        public List<string> Avisos { get; set; } = new List<string>();
        public long MilisegundosConsulta { get; set; }
    }

    public class FilaCuentaExplotacionSedesDTO
    {
        /// <summary>1, 2, 3… en el orden del informe.</summary>
        public int Orden { get; set; }
        public string Concepto { get; set; }
        /// <summary>Línea importante (en negrita): el concepto va en MAYÚSCULAS (ReglaFilaCuentaExplotacion.EsTotal).</summary>
        public bool EsTotal { get; set; }
        /// <summary>El concepto empieza por «%»: los importes son tantos por uno (0,25 = 25 %).</summary>
        public bool EsPorcentaje { get; set; }
        public decimal? Algete { get; set; }
        public decimal? Reina { get; set; }
        public decimal? Alcobendas { get; set; }
        public decimal? Total { get; set; }
    }

    public class CuadreCuentaExplotacionSedesDTO
    {
        public bool Cuadra { get; set; }
        /// <summary>«BENEFICIO d/i del informe».</summary>
        public decimal? ResultadoInforme { get; set; }
        /// <summary>«Resultado contabilidad (6 y 7)».</summary>
        public decimal? ResultadoContabilidad { get; set; }
        public decimal? Diferencia { get; set; }
        /// <summary>«CUADRA» o «NO CUADRA: …», tal cual el SQL.</summary>
        public string Texto { get; set; }
    }

    public class CuentaSinClasificarDTO
    {
        public string Cuenta { get; set; }
        public string Nombre { get; set; }
        public decimal? Algete { get; set; }
        public decimal? Reina { get; set; }
        public decimal? Alcobendas { get; set; }
        public decimal? Total { get; set; }
    }

    public class CuentaRepetidaDTO
    {
        public string Cuenta { get; set; }
        public string Nombre { get; set; }
        public int Veces { get; set; }
        public decimal? Total { get; set; }
        /// <summary>«Concepto (Partida) + Concepto…», tal cual el SQL.</summary>
        public string Conceptos { get; set; }
    }
}
