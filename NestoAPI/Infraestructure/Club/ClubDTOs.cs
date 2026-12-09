using Newtonsoft.Json;
using System;
using System.Collections.Generic;

namespace NestoAPI.Infraestructure.Club
{
    /// <summary>NestoAPI#918: las cifras de una clienta tal como las ve quien aprueba o su vendedor (sin márgenes ni costes).</summary>
    public class ClientaClubDTO
    {
        public string Cliente { get; set; }
        public List<string> Fichas { get; set; } = new List<string>();
        public string Nombre { get; set; }
        public string Vendedor { get; set; }
        public string NombreVendedor { get; set; }
        /// <summary>Calle (Alberto) o Telefono (Manuel).</summary>
        public string Aprobador { get; set; }
        public decimal Compras12Meses { get; set; }
        public int Impagados { get; set; }
        public int ImpagadosSinLiquidar { get; set; }
        public int? DiasImpagado { get; set; }
    }

    public class MiembroClubDTO : ClientaClubDTO
    {
        public string Nivel { get; set; }
        public DateTime Desde { get; set; }
        public string AprobadoPor { get; set; }
        public bool Excepcion { get; set; }
        public string MotivoExcepcion { get; set; }
        /// <summary>El mínimo de su nivel.</summary>
        public decimal Minimo { get; set; }
        /// <summary>Compras sobre el mínimo, en %.</summary>
        public decimal? Porcentaje { get; set; }
        /// <summary>Lo que le falta para mantenerse (0 si llega).</summary>
        public decimal Falta { get; set; }
        public decimal PorcentajeFalta { get; set; }
        public decimal UmbralSalida { get; set; }
        /// <summary>Entre el umbral de salida y el mínimo: se avisa, no se propone bajar.</summary>
        public bool ZonaAviso { get; set; }
        /// <summary>Por debajo del umbral de salida: al cierre del año se propondrá bajar o salir.</summary>
        public bool BajoUmbralSalida { get; set; }
        /// <summary>Beneficios suspendidos según la foto (impagado sin liquidar de más de los días de suspensión).</summary>
        public bool Suspendido { get; set; }
        public string SiguienteNivel { get; set; }
        public decimal? FaltaParaSubir { get; set; }
        /// <summary>No está en la foto (sin compras ni impagados en el periodo, o aún no se ha calculado).</summary>
        public bool SinFoto { get; set; }
    }

    public class ListadoMiembrosClubDTO
    {
        public string Empresa { get; set; }
        public DateTime? FotoFecha { get; set; }
        public bool Vigente { get; set; }
        public string MotivoNoVigente { get; set; }
        public decimal MinimoPlatino { get; set; }
        public decimal MinimoOro { get; set; }
        public int Platino { get; set; }
        public int Oro { get; set; }
        public int ExcepcionesPlatino { get; set; }
        public int ExcepcionesOro { get; set; }
        public List<MiembroClubDTO> Miembros { get; set; } = new List<MiembroClubDTO>();
        public string Aviso { get; set; }
    }

    public class PropuestaClubDTO
    {
        public int Id { get; set; }
        public string Cliente { get; set; }
        public string Nombre { get; set; }
        public string Tipo { get; set; }
        public string Causa { get; set; }
        public string NivelActual { get; set; }
        public string NivelPropuesto { get; set; }
        public string Revision { get; set; }
        public string Periodo { get; set; }
        public decimal Compras12Meses { get; set; }
        public decimal Minimo { get; set; }
        public decimal? Porcentaje { get; set; }
        public int Impagados { get; set; }
        public int ImpagadosSinLiquidar { get; set; }
        public string Vendedor { get; set; }
        public string Aprobador { get; set; }
        public string Estado { get; set; }
        public DateTime Creada { get; set; }
        public string ResueltaPor { get; set; }
        public DateTime? ResueltaEl { get; set; }
        public string Motivo { get; set; }
        /// <summary>Texto de usted para la pantalla: «Pasar a Platino: 5.230,00 € en 12 meses (mínimo 5.000,00 €)».</summary>
        public string Texto { get; set; }

        public static PropuestaClubDTO De(PropuestaClub p) => p == null ? null : new PropuestaClubDTO
        {
            Id = p.Id,
            Cliente = p.Cliente,
            Nombre = p.Nombre,
            Tipo = p.Tipo,
            Causa = p.Causa,
            NivelActual = ReglaNivelClub.Texto(p.NivelActual),
            NivelPropuesto = ReglaNivelClub.Texto(p.NivelPropuesto),
            Revision = p.Revision,
            Periodo = p.Periodo,
            Compras12Meses = p.Compras12Meses,
            Minimo = p.Minimo,
            Porcentaje = ReglaNivelClub.Porcentaje(p.Compras12Meses, p.Minimo),
            Impagados = p.Impagados,
            ImpagadosSinLiquidar = p.ImpagadosSinLiquidar,
            Vendedor = p.Vendedor,
            Aprobador = p.Aprobador,
            Estado = p.Estado,
            Creada = p.Creada,
            ResueltaPor = p.ResueltaPor,
            ResueltaEl = p.ResueltaEl,
            Motivo = p.Motivo,
            Texto = TextosClub.Propuesta(p)
        };
    }

    /// <summary>Una clienta que no es miembro: llega a un mínimo (y aún no tiene propuesta) o está «cerca de Oro».</summary>
    public class CandidataClubDTO : ClientaClubDTO
    {
        public string NivelQueAlcanza { get; set; }
        public decimal Minimo { get; set; }
        public decimal? Porcentaje { get; set; }
        public decimal Falta { get; set; }
        public bool CercaDeOro { get; set; }
        public bool TienePropuesta { get; set; }
    }

    public class ListadoPropuestasClubDTO
    {
        public string Empresa { get; set; }
        public DateTime? FotoFecha { get; set; }
        public List<PropuestaClubDTO> Pendientes { get; set; } = new List<PropuestaClubDTO>();
        /// <summary>No miembros que ya llegan a un mínimo según la última foto (entrarán en la próxima revisión, o ya tienen propuesta).</summary>
        public List<CandidataClubDTO> Candidatas { get; set; } = new List<CandidataClubDTO>();
        public List<CandidataClubDTO> CercaDeOro { get; set; } = new List<CandidataClubDTO>();
        public string Aviso { get; set; }
    }

    /// <summary>El nivel de un cliente para Nesto, NestoApp y la app de clientes.</summary>
    public class NivelClienteClubDTO
    {
        public string Empresa { get; set; }
        public string Cliente { get; set; }
        public string Titular { get; set; }
        public bool Vigente { get; set; }
        /// <summary>El nivel vigente (null si no es miembro o el club no está en vigor).</summary>
        public string Nivel { get; set; }
        public bool Suspendido { get; set; }
        public string Motivo { get; set; }
        public DateTime? FotoFecha { get; set; }
        public decimal? Compras12Meses { get; set; }
        /// <summary>El mínimo para mantener su nivel (miembros).</summary>
        public decimal? Minimo { get; set; }
        public decimal? FaltaParaMantener { get; set; }
        public decimal? PorcentajeFalta { get; set; }
        public bool ZonaAviso { get; set; }
        public string SiguienteNivel { get; set; }
        public decimal? FaltaParaSubir { get; set; }
        public bool CercaDeOro { get; set; }
        public decimal? FaltaParaOro { get; set; }
        public int? Impagados { get; set; }
        public int? ImpagadosSinLiquidar { get; set; }
    }

    public class MiembroVendedorClubDTO
    {
        public string Cliente { get; set; }
        public string Nombre { get; set; }
        public string Nivel { get; set; }
        public decimal Compras12Meses { get; set; }
        public decimal Minimo { get; set; }
        public decimal Falta { get; set; }
        public decimal PorcentajeFalta { get; set; }
        public bool ZonaAviso { get; set; }
        public bool BajoUmbralSalida { get; set; }
        public bool Suspendido { get; set; }
        public int? DiasImpagado { get; set; }
    }

    public class VendedorClubDTO
    {
        public string Empresa { get; set; }
        public string Vendedor { get; set; }
        public bool Vigente { get; set; }
        public string Motivo { get; set; }
        public DateTime? FotoFecha { get; set; }
        public List<MiembroVendedorClubDTO> Miembros { get; set; } = new List<MiembroVendedorClubDTO>();
    }

    public class PeticionRechazoClubDTO
    {
        public string Motivo { get; set; }
    }

    public class PeticionExcepcionClubDTO
    {
        public string Empresa { get; set; }
        public string Cliente { get; set; }
        public string Nivel { get; set; }
        public string Motivo { get; set; }
    }

    public class ResultadoCambioClubDTO
    {
        public const string NO_EXISTE = "NO_EXISTE";
        public const string SIN_PERMISO = "SIN_PERMISO";
        public const string MOTIVO_OBLIGATORIO = "MOTIVO_OBLIGATORIO";
        public const string DATOS_NO_VALIDOS = "DATOS_NO_VALIDOS";
        public const string SIN_TABLAS = "SIN_TABLAS";
        public const string NO_ES_EXCEPCION = "NO_ES_EXCEPCION";
        public const string YA_ES = "YA_ES";
        public const string SIN_FOTO = "SIN_FOTO";

        [JsonIgnore]
        public int Http { get; set; } = 200;
        public bool Ensayo { get; set; }
        public bool Hecho { get; set; }
        public string Codigo { get; set; }
        public string Mensaje { get; set; }
        public string Cliente { get; set; }
        public string NivelAnterior { get; set; }
        public string NivelNuevo { get; set; }
        public bool Excepcion { get; set; }

        public static ResultadoCambioClubDTO Error(int http, string codigo, string mensaje) =>
            new ResultadoCambioClubDTO { Http = http, Codigo = codigo, Mensaje = mensaje };
    }

    public class ResultadoRevisionClubDTO
    {
        [JsonIgnore]
        public int Http { get; set; } = 200;
        public bool Ensayo { get; set; }
        public string Revision { get; set; }
        public string Periodo { get; set; }
        public DateTime? FotoFecha { get; set; }
        public List<PropuestaClubDTO> Nuevas { get; set; } = new List<PropuestaClubDTO>();
        public List<PropuestaClubDTO> Caducan { get; set; } = new List<PropuestaClubDTO>();
        public int Siguen { get; set; }
        public string Mensaje { get; set; }
    }

    public class ResultadoFotoClubDTO
    {
        public int FotoId { get; set; }
        public DateTime Fecha { get; set; }
        public DateTime Desde { get; set; }
        public DateTime Hasta { get; set; }
        public int Clientas { get; set; }
        public int AlcanzanPlatino { get; set; }
        public int AlcanzanOro { get; set; }
        public int CercaDeOro { get; set; }
        public int Miembros { get; set; }
        public double Segundos { get; set; }
        public string Revision { get; set; }
        public string Mensaje { get; set; }
    }

    public class LanzamientoFotoClubDTO
    {
        public string JobId { get; set; }
        public bool Programado { get; set; }
        public string Mensaje { get; set; }
    }
}
