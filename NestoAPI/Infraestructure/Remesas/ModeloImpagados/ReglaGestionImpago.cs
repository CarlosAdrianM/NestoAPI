using System;
using System.Collections.Generic;
using System.Linq;

namespace NestoAPI.Infraestructure.Remesas.ModeloImpagados
{
    /// <summary>Un código con su texto (canal de una gestión).</summary>
    public class OpcionGestionImpagoDTO
    {
        public string Codigo { get; set; }
        public string Texto { get; set; }
    }

    /// <summary>Un resultado posible de una gestión: con qué canales vale y si pide nota.</summary>
    public class ResultadoGestionImpagoDTO
    {
        public string Codigo { get; set; }
        public string Texto { get; set; }
        public List<string> Canales { get; set; } = new List<string>();
        public bool NotaObligatoria { get; set; }
    }

    /// <summary>Los canales y resultados de <see cref="ReglaGestionImpago"/>, para que la pantalla no copie textos.</summary>
    public class OpcionesGestionImpagoDTO
    {
        public List<OpcionGestionImpagoDTO> Canales { get; set; } = new List<OpcionGestionImpagoDTO>();
        public List<ResultadoGestionImpagoDTO> Resultados { get; set; } = new List<ResultadoGestionImpagoDTO>();
    }

    /// <summary>Una gestión apuntada de un recibo (dbo.RemesasGestionesImpago).</summary>
    public class GestionImpagoDTO
    {
        public int Id { get; set; }
        public int NumOrden { get; set; }
        public DateTime Fecha { get; set; }
        public string Usuario { get; set; }
        public string Canal { get; set; }
        public string Resultado { get; set; }
        public string TextoResultado { get; set; }
        public string Nota { get; set; }
    }

    /// <summary>Lo que se sabe de las gestiones de un recibo: la última y cuántas hay.</summary>
    public class ResumenGestionesImpago
    {
        public GestionImpagoDTO Ultima { get; set; }
        public int Numero { get; set; }
    }

    /// <summary>Un recibo de POST api/Remesas/ModeloImpagados/Gestiones: lo que enseñaba la pantalla al apuntar la gestión.</summary>
    public class EfectoGestionImpagoDTO
    {
        public int NumOrden { get; set; }
        public string Cliente { get; set; }
        public string Contacto { get; set; }
        public string Documento { get; set; }
        public string Efecto { get; set; }
        public decimal Importe { get; set; }
        public double? Probabilidad { get; set; }
        /// <summary>La acción que enseñaba la pantalla (la final, después del grupo de control): "Llamar", "WhatsApp", "Correo" o null.</summary>
        public string AccionRecomendada { get; set; }
        public bool GrupoControl { get; set; }
    }

    /// <summary>Body de POST api/Remesas/ModeloImpagados/Gestiones: una gestión vale para todos los recibos que se indiquen.</summary>
    public class PeticionGestionImpagoDTO
    {
        public string Empresa { get; set; }
        public string Canal { get; set; }
        public string Resultado { get; set; }
        public string Nota { get; set; }
        public string VersionModelo { get; set; }
        public List<EfectoGestionImpagoDTO> Efectos { get; set; } = new List<EfectoGestionImpagoDTO>();
    }

    /// <summary>
    /// NestoAPI#896, corte gestiones (02/12/26): lo que Administración hace DE VERDAD con un recibo antes de girar (canal y resultado).
    /// Sin esto el modelo, al reentrenar, aprendería que «se equivocó» con los que se llamó y pagaron (predicción performativa). PURA:
    /// todas las constantes y textos están aquí.
    /// </summary>
    public static class ReglaGestionImpago
    {
        public const string SCRIPT = "Scripts/Issue896g_GestionesImpago.sql";
        public const string MENSAJE_SIN_TABLA = "Todavía no se pueden apuntar las gestiones de los recibos: falta lanzar el script " + SCRIPT + ".";

        public const int LONGITUD_NOTA = 500;

        public const string CANAL_LLAMADA = "Llamada";
        public const string CANAL_WHATSAPP = "WhatsApp";
        public const string CANAL_CORREO = "Correo";

        public const string NO_CONTESTA = "NoContesta";
        public const string LEIDO_SIN_RESPUESTA = "LeidoSinRespuesta";
        public const string HABRA_SALDO = "HabraSaldo";
        public const string PAGA_OTRO_MEDIO = "PagaOtroMedio";
        public const string PIDE_APLAZAR = "PideAplazar";
        public const string DISCONFORME = "Disconforme";
        public const string OTRO = "Otro";

        public const string MENSAJE_SIN_PETICION = "Indique la gestión: empresa, canal, resultado y los recibos.";
        public const string MENSAJE_SIN_EMPRESA = "Indique la empresa.";
        public const string MENSAJE_SIN_EFECTOS = "Indique al menos un recibo en Efectos.";
        public const string MENSAJE_EFECTO_INCOMPLETO = "Cada recibo necesita su número de orden y su cliente.";
        public const string MENSAJE_SIN_CANAL = "Indique el canal: Llamada, WhatsApp o Correo.";
        public const string MENSAJE_SIN_RESULTADO = "Indique el resultado de la gestión.";
        public const string MENSAJE_NOTA_OBLIGATORIA = "Con «Otro» explique en la nota qué ha pasado.";

        private static readonly (string Codigo, string Texto)[] CANALES =
        {
            (CANAL_LLAMADA, "Llamada"),
            (CANAL_WHATSAPP, "WhatsApp"),
            (CANAL_CORREO, "Correo")
        };

        private static readonly string[] TODOS = { CANAL_LLAMADA, CANAL_WHATSAPP, CANAL_CORREO };
        private static readonly string[] ESCRITOS = { CANAL_WHATSAPP, CANAL_CORREO };

        private static readonly (string Codigo, string Texto, string[] Canales)[] RESULTADOS =
        {
            (NO_CONTESTA, "No contesta o no lo ha leído", TODOS),
            (LEIDO_SIN_RESPUESTA, "Leído, sin respuesta", ESCRITOS),
            (HABRA_SALDO, "Dice que habrá saldo: se gira", TODOS),
            (PAGA_OTRO_MEDIO, "No habrá saldo: paga por otro medio", TODOS),
            (PIDE_APLAZAR, "Pide aplazarlo: no se gira ahora", TODOS),
            (DISCONFORME, "No está conforme con el recibo", TODOS),
            (OTRO, "Otro (explíquelo en la nota)", TODOS)
        };

        /// <summary>El código tal cual se guarda (sin mirar mayúsculas); null si no es un canal.</summary>
        public static string NormalizarCanal(string canal)
        {
            string limpio = canal?.Trim();
            return CANALES.Select(c => c.Codigo).FirstOrDefault(c => string.Equals(c, limpio, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>El código tal cual se guarda (sin mirar mayúsculas); null si no es un resultado.</summary>
        public static string NormalizarResultado(string resultado)
        {
            string limpio = resultado?.Trim();
            return RESULTADOS.Select(r => r.Codigo).FirstOrDefault(r => string.Equals(r, limpio, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>El texto de un resultado (el código tal cual si no se conoce; null con null).</summary>
        public static string TextoResultado(string resultado)
        {
            string codigo = NormalizarResultado(resultado);
            return codigo == null ? resultado?.Trim() : RESULTADOS.First(r => r.Codigo == codigo).Texto;
        }

        public static bool PermitidoEnCanal(string resultado, string canal)
        {
            string r = NormalizarResultado(resultado);
            string c = NormalizarCanal(canal);
            return r != null && c != null && RESULTADOS.First(x => x.Codigo == r).Canales.Contains(c);
        }

        /// <summary>Canal y resultado conocidos, el resultado vale para ese canal, nota con «Otro» y nota que cabe. El mensaje, de usted; null si vale.</summary>
        public static string Validar(string canal, string resultado, string nota)
        {
            if (string.IsNullOrWhiteSpace(canal))
            {
                return MENSAJE_SIN_CANAL;
            }
            string c = NormalizarCanal(canal);
            if (c == null)
            {
                return $"El canal «{canal.Trim()}» no es válido: elija Llamada, WhatsApp o Correo.";
            }
            if (string.IsNullOrWhiteSpace(resultado))
            {
                return MENSAJE_SIN_RESULTADO;
            }
            string r = NormalizarResultado(resultado);
            if (r == null)
            {
                return $"El resultado «{resultado.Trim()}» no es válido.";
            }
            if (!PermitidoEnCanal(r, c))
            {
                return $"El resultado «{TextoResultado(r)}» no vale para una gestión por {c}.";
            }
            string notaLimpia = nota?.Trim();
            if (r == OTRO && string.IsNullOrEmpty(notaLimpia))
            {
                return MENSAJE_NOTA_OBLIGATORIA;
            }
            if (notaLimpia != null && notaLimpia.Length > LONGITUD_NOTA)
            {
                return $"La nota no puede pasar de {LONGITUD_NOTA} caracteres (tiene {notaLimpia.Length}).";
            }
            return null;
        }

        /// <summary>La petición entera: empresa, al menos un recibo con número de orden y cliente, acción conocida y la gestión. Null si vale.</summary>
        public static string Validar(PeticionGestionImpagoDTO peticion)
        {
            if (peticion == null)
            {
                return MENSAJE_SIN_PETICION;
            }
            if (string.IsNullOrWhiteSpace(peticion.Empresa))
            {
                return MENSAJE_SIN_EMPRESA;
            }
            if (peticion.Efectos == null || peticion.Efectos.Count(e => e != null) == 0)
            {
                return MENSAJE_SIN_EFECTOS;
            }
            if (peticion.Efectos.Any(e => e == null || e.NumOrden <= 0 || string.IsNullOrWhiteSpace(e.Cliente)))
            {
                return MENSAJE_EFECTO_INCOMPLETO;
            }
            EfectoGestionImpagoDTO raro = peticion.Efectos.FirstOrDefault(e => !string.IsNullOrWhiteSpace(e.AccionRecomendada)
                && NormalizarAccion(e.AccionRecomendada) == null);
            if (raro != null)
            {
                return $"La acción recomendada «{raro.AccionRecomendada.Trim()}» del recibo {raro.NumOrden} no es válida: Llamar, WhatsApp o Correo.";
            }
            return Validar(peticion.Canal, peticion.Resultado, peticion.Nota);
        }

        /// <summary>La acción con su código («Llamar», «WhatsApp», «Correo»); null si viene vacía.</summary>
        public static string NormalizarAccion(string accion)
        {
            string limpio = accion?.Trim();
            return Enum.GetNames(typeof(AccionImpago)).FirstOrDefault(n => string.Equals(n, limpio, StringComparison.OrdinalIgnoreCase));
        }

        public static OpcionesGestionImpagoDTO Opciones() => new OpcionesGestionImpagoDTO
        {
            Canales = CANALES.Select(c => new OpcionGestionImpagoDTO { Codigo = c.Codigo, Texto = c.Texto }).ToList(),
            Resultados = RESULTADOS.Select(r => new ResultadoGestionImpagoDTO
            {
                Codigo = r.Codigo,
                Texto = r.Texto,
                Canales = r.Canales.ToList(),
                NotaObligatoria = r.Codigo == OTRO
            }).ToList()
        };
    }
}
