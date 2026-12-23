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
        /// <summary>
        /// Aditivo (14/12/26, pantalla de Nesto): la población del contacto principal de la titular. Una lectura por llamada (nunca por
        /// fila) en GET api/Club/Miembros, Propuestas (candidatas) y el Excel; null si no se ha podido leer.
        /// </summary>
        public string Poblacion { get; set; }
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
        /// <summary>Aditivo (14/12/26): la fecha de entrada en vigor (Club.FechaVigor).</summary>
        public DateTime VigenteDesde { get; set; }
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
        /// <summary>Aditivo (14/12/26): el nombre del vendedor (de la foto si es el mismo vendedor; si no, de la lectura de la llamada).</summary>
        public string NombreVendedor { get; set; }
        /// <summary>Aditivo (14/12/26): la población del contacto principal de la clienta (una lectura por llamada; null si no se ha podido leer).</summary>
        public string Poblacion { get; set; }
        /// <summary>
        /// Aditivo (14/12/26): el usuario del token puede aprobarla o rechazarla (<see cref="ReglaPermisosClub.PuedeAprobar"/>, la misma regla
        /// que Aprobar/Rechazar). Solo se calcula en GET api/Club/Propuestas; en el resultado de una revisión va a false.
        /// </summary>
        public bool PuedeAprobarla { get; set; }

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
        /// <summary>Aditivo (14/12/26), como en los miembros: encendido (Club.Activo = 1) y desde la fecha de entrada en vigor.</summary>
        public bool Vigente { get; set; }
        public string MotivoNoVigente { get; set; }
        /// <summary>Aditivo (14/12/26): la fecha de entrada en vigor (Club.FechaVigor).</summary>
        public DateTime VigenteDesde { get; set; }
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

    /// <summary>GET api/Club/PuedeAprobar (14/12/26): lo que puede aprobar el usuario del token (<see cref="ReglaPermisosClub.Permiso"/>).</summary>
    public class PermisoAprobarClubDTO
    {
        public bool PuedeAprobar { get; set; }
        /// <summary>Los grupos que puede aprobar, con los nombres del código: «Calle» y/o «Telefono» (Dirección, los dos).</summary>
        public List<string> Equipos { get; set; } = new List<string>();
        public bool EsDireccionOInformatica { get; set; }
        /// <summary>Por qué no puede (de usted); null si puede.</summary>
        public string Motivo { get; set; }
        /// <summary>
        /// Sugerencia 1765 (Carlos 22/12/26), ADITIVO: si a este usuario se le enseña la pantalla del club en el menú. Hasta que el club
        /// está en vigor, solo a quien aprueba y a Dirección e Informática; desde ese día, a todos (<see cref="ReglaPermisosClub.PuedeVerPantalla"/>).
        /// </summary>
        public bool PuedeVerPantalla { get; set; }
    }

    /// <summary>POST api/Club/Propuestas/Aprobar y …/Rechazar (14/12/26): varias propuestas en una llamada.</summary>
    public class PeticionLoteClubDTO
    {
        public List<int> Ids { get; set; } = new List<int>();
        /// <summary>Obligatorio al rechazar (el mismo para todas).</summary>
        public string Motivo { get; set; }
        /// <summary>Por defecto (null) true: no se guarda nada, como Excepciones y Revision.</summary>
        public bool? Ensayo { get; set; }
    }

    public class ResultadoLotePropuestaClubDTO
    {
        public int Id { get; set; }
        /// <summary>Guardado de verdad (en ensayo siempre false, como en la individual).</summary>
        public bool Hecho { get; set; }
        /// <summary>Aditivo: se ha hecho o, en ensayo, se podría hacer (la individual habría contestado 200).</summary>
        public bool Correcto { get; set; }
        /// <summary>El código HTTP que habría dado la individual (200, 403, 404, 409, 503…).</summary>
        public int Http { get; set; }
        public string Codigo { get; set; }
        public string Mensaje { get; set; }
        public string Cliente { get; set; }
        public string NivelAnterior { get; set; }
        public string NivelNuevo { get; set; }
        public bool Excepcion { get; set; }
    }

    public class ResultadoLoteClubDTO
    {
        public const string ERROR = "ERROR";
        public const int MAXIMO_IDS = 200;

        public bool Ensayo { get; set; }
        /// <summary>«Aprobar» o «Rechazar».</summary>
        public string Accion { get; set; }
        public int Total { get; set; }
        public int Correctas { get; set; }
        public int Fallidas { get; set; }
        public List<ResultadoLotePropuestaClubDTO> Resultados { get; set; } = new List<ResultadoLotePropuestaClubDTO>();
        public string Mensaje { get; set; }
    }

    /// <summary>GET api/Club/Clientes/{empresa}/{cliente}/Compras (14/12/26): lo que cuenta para el club de una clienta, por mes y por ficha.</summary>
    public class ComprasClientaClubDTO
    {
        [JsonIgnore]
        public int Http { get; set; } = 200;
        public string Empresa { get; set; }
        /// <summary>La ficha que se ha pedido.</summary>
        public string Cliente { get; set; }
        /// <summary>El número con que la clienta está (o estaría) en el club.</summary>
        public string Titular { get; set; }
        public string Nombre { get; set; }
        public string Poblacion { get; set; }
        public string Vendedor { get; set; }
        public string NombreVendedor { get; set; }
        public string Aprobador { get; set; }
        public bool Vigente { get; set; }
        public string MotivoNoVigente { get; set; }
        public DateTime VigenteDesde { get; set; }
        /// <summary>El nivel que tiene hoy en el registro (null si no es miembro), con o sin el club en vigor.</summary>
        public string NivelActual { get; set; }
        /// <summary>El nivel al que llegan estas compras (null si a ninguno).</summary>
        public string NivelPorCompras { get; set; }
        public decimal MinimoPlatino { get; set; }
        public decimal MinimoOro { get; set; }
        /// <summary>Primer día que cuenta.</summary>
        public DateTime Desde { get; set; }
        /// <summary>Último día que cuenta (ayer: hoy no cuenta, como en la foto).</summary>
        public DateTime Hasta { get; set; }
        /// <summary>Lo que cuenta: base imponible de las líneas de producto facturadas sin aparatos (abonos y rectificativas restan).</summary>
        public decimal Compras12Meses { get; set; }
        /// <summary>Lo excluido aparte: las líneas de aparatos (grupo APA) del mismo periodo.</summary>
        public decimal AparatosExcluidos { get; set; }
        public List<MesComprasClubDTO> Meses { get; set; } = new List<MesComprasClubDTO>();
        /// <summary>Todas las fichas que suman (la titular y sus equivalentes), con lo suyo.</summary>
        public List<FichaComprasClubDTO> Fichas { get; set; } = new List<FichaComprasClubDTO>();
        /// <summary>Los impagados que cuentan (los de los últimos Club.MesesImpagados meses), del más reciente al más antiguo.</summary>
        public List<ImpagadoClubDTO> Impagados { get; set; } = new List<ImpagadoClubDTO>();
        public int MesesImpagados { get; set; }
        public int ImpagadosSinLiquidar { get; set; }
        /// <summary>Con este número o más se propone la salida.</summary>
        public int ImpagadosSalida { get; set; }
        /// <summary>Lo que dice la última foto (para comparar: la foto es de la noche y esto, de ahora).</summary>
        public DateTime? FotoFecha { get; set; }
        public decimal? FotoCompras12Meses { get; set; }
        public string Aviso { get; set; }
    }

    public class MesComprasClubDTO
    {
        public int Anio { get; set; }
        public int Mes { get; set; }
        public decimal Compras { get; set; }
        public decimal Aparatos { get; set; }
        /// <summary>El primer y el último mes del periodo solo cuentan en parte.</summary>
        public bool Parcial { get; set; }
    }

    public class FichaComprasClubDTO
    {
        public string Cliente { get; set; }
        public bool EsTitular { get; set; }
        public decimal Compras { get; set; }
        public decimal Aparatos { get; set; }
        public int Impagados { get; set; }
    }

    public class ImpagadoClubDTO
    {
        public string Empresa { get; set; }
        public string Cliente { get; set; }
        public DateTime Fecha { get; set; }
        public decimal Importe { get; set; }
        public decimal Pendiente { get; set; }
        public bool SinLiquidar { get; set; }
        public string Documento { get; set; }
        public string Concepto { get; set; }
    }
}
