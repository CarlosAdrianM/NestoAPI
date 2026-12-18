using System;
using System.Collections.Generic;

namespace NestoAPI.Infraestructure.Agencias.AvisosRetraso
{
    /// <summary>Un aviso de retraso que se HABRÍA mandado (una fila de dbo.EnviosAgenciaAvisosRetrasoSombra).</summary>
    public class AvisoRetrasoSombraDTO
    {
        public int Envio { get; set; }
        /// <summary>El día en que se habría mandado.</summary>
        public DateTime Fecha { get; set; }
        public string Empresa { get; set; }
        public int? Pedido { get; set; }
        public string Cliente { get; set; }
        public string Contacto { get; set; }
        public string Nombre { get; set; }
        public int Agencia { get; set; }
        public string NombreAgencia { get; set; }
        public DateTime? FechaSalida { get; set; }
        public int DiasLaborables { get; set; }
        public int Umbral { get; set; }
        /// <summary>A quién: el correo del envío.</summary>
        public string Para { get; set; }
        /// <summary>A quién irían las respuestas: el correo del vendedor del envío (null si no tiene).</summary>
        public string ResponderA { get; set; }
        public string Vendedor { get; set; }
        /// <summary>Cliente de la tienda online (31517): sin decidir si se le avisa; la sombra los cuenta aparte.</summary>
        public bool TiendaOnline { get; set; }
        public string DetalleEstado { get; set; }
        public string Enlace { get; set; }
        public string Asunto { get; set; }
        public string Html { get; set; }
        public DateTime FechaCalculo { get; set; }
        public string Usuario { get; set; }
    }

    /// <summary>Un retrasado que no se avisa nunca, con su motivo (<see cref="MotivosFueraAvisoRetraso"/>).</summary>
    public class EnvioFueraAvisoRetrasoDTO
    {
        public int Envio { get; set; }
        public string Cliente { get; set; }
        public int Agencia { get; set; }
        public int DiasLaborables { get; set; }
        public string Motivo { get; set; }
    }

    public class ResultadoCalculoAvisosRetrasoDTO
    {
        public bool Ensayo { get; set; }
        public string Modo { get; set; }
        public string TextoModo { get; set; }
        public DateTime Fecha { get; set; }
        public bool TablaDisponible { get; set; }
        /// <summary>Los retrasados de partida (la lista de Retrasados, sin los perdidos marcados aparte).</summary>
        public int Retrasados { get; set; }
        /// <summary>Los avisos de hoy (con ensayo, los que se apuntarían).</summary>
        public List<AvisoRetrasoSombraDTO> Avisos { get; set; } = new List<AvisoRetrasoSombraDTO>();
        /// <summary>Filas nuevas en la tabla de la sombra (0 con ensayo).</summary>
        public int Apuntados { get; set; }
        /// <summary>Retrasados que aún no llevan sus días laborables.</summary>
        public int AunNo { get; set; }
        public List<EnvioFueraAvisoRetrasoDTO> Fuera { get; set; } = new List<EnvioFueraAvisoRetrasoDTO>();
        /// <summary>Por qué no se ha calculado o apuntado (apagado, festivo, falta el script…). Null si todo bien.</summary>
        public string Motivo { get; set; }
    }

    public class ResumenAvisosRetrasoDiaDTO
    {
        public DateTime Fecha { get; set; }
        public int Agencia { get; set; }
        public string NombreAgencia { get; set; }
        public int Avisos { get; set; }
        /// <summary>De esos, los de la tienda online.</summary>
        public int TiendaOnline { get; set; }
    }

    public class AvisosRetrasoSombraDTO
    {
        public string Modo { get; set; }
        public string TextoModo { get; set; }
        public bool TablaDisponible { get; set; }
        public DateTime Desde { get; set; }
        public DateTime Hasta { get; set; }
        public int Total { get; set; }
        public int TotalSinTiendaOnline { get; set; }
        public List<ResumenAvisosRetrasoDiaDTO> Resumen { get; set; } = new List<ResumenAvisosRetrasoDiaDTO>();
        public List<AvisoRetrasoSombraDTO> Avisos { get; set; } = new List<AvisoRetrasoSombraDTO>();
    }

    /// <summary>Lo que hace falta de la agencia para el enlace de seguimiento.</summary>
    public class AgenciaAvisoRetraso
    {
        public int Numero { get; set; }
        public string Nombre { get; set; }
        public string Identificador { get; set; }
    }
}
