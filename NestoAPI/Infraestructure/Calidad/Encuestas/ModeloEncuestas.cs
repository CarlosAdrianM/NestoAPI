using System;
using System.Collections.Generic;
using System.Globalization;

namespace NestoAPI.Infraestructure.Calidad.Encuestas
{
    /// <summary>NestoAPI#914 (encuestas, corte E1): los cinco temas del piloto (Carlos 27/11/26). Se guardan por su nombre.</summary>
    public enum TemaEncuesta
    {
        PreparacionEntrega,
        Vendedor,
        ProblemaResuelto,
        AdministracionCobro,
        InformacionTecnica
    }

    /// <summary>
    /// Qué clase de evento dispara la candidata: decide la prioridad cuando compiten varias el mismo día (Carlos 27/11/26):
    /// problema resuelto &gt; un cambio (vendedor, forma de pago) &gt; una primera vez &gt; el resto (el tema por el que hace más
    /// tiempo que no se le pregunta). El número es el orden: menor = antes.
    /// </summary>
    public enum ClaseCandidataEncuesta
    {
        ProblemaResuelto = 0,
        Cambio = 1,
        PrimeraVez = 2,
        Otra = 3
    }

    /// <summary>Por qué el gobernador no se queda con una candidata (el primero que se cumple, en este orden).</summary>
    public enum MotivoDescarteEncuesta
    {
        /// <summary>Tiene baja de comunicaciones (CorreosPostCompraBajas de todo, por cliente o por su correo).</summary>
        Baja,
        /// <summary>Tiene un impagado sin liquidar (ExtractoCliente TipoApunte 4 con ImportePdte ≠ 0, como ModeloImpagados).</summary>
        Impago,
        /// <summary>No han pasado los días entre encuestas desde la última (60 si la contestó, 30 si no, 90 tras 4 enviadas sin contestar).</summary>
        TopeEntreEncuestas,
        /// <summary>La última encuesta fue de ese tema, o hubo una de ese tema hace menos de 12 meses (Vendedor: del MISMO vendedor).</summary>
        TemaRepetido,
        /// <summary>Ni app de clientes con avisos ni correo válido.</summary>
        SinCanal,
        /// <summary>Pasaba todo, pero ese día ganó otra candidata del mismo cliente (como mucho una al día).</summary>
        OtraCandidataElegida,
        /// <summary>
        /// Era la elegida del cliente, pero ese día ya había más encuestas que el tope diario (Calidad.EncuestasTopeDiario) y otras tenían
        /// más prioridad (<see cref="ReglaTopeDiarioEncuestas"/>).
        /// </summary>
        TopeDiario
    }

    /// <summary>Por dónde se mandaría (solo se calcula en E1; nunca los dos a la vez).</summary>
    public static class CanalesEncuesta
    {
        public const string PUSH = "Push";
        public const string CORREO = "Correo";
        public const string SIN_CANAL = "SinCanal";
    }

    /// <summary>Ámbito del vendedor por el que se pregunta (la regla de ComercialesPedido: PEL = peluquería; el resto, estética).</summary>
    public static class AmbitosVendedorEncuesta
    {
        public const string ESTETICA = "Estetica";
        public const string PELUQUERIA = "Peluqueria";

        /// <summary>«de estética» / «de peluquería» (sin género: Vendedores no dice si es asesor o asesora).</summary>
        public static string Texto(string ambito) =>
            string.Equals(ambito, PELUQUERIA, StringComparison.OrdinalIgnoreCase) ? "de peluquería" : "de estética";
    }

    /// <summary>Una candidata a encuesta de un cliente para un día (lo que lee una <see cref="IFuenteCandidatosEncuesta"/>).</summary>
    public class CandidataEncuesta
    {
        public string Empresa { get; set; }
        public string Cliente { get; set; }
        public string Contacto { get; set; }
        public TemaEncuesta Tema { get; set; }
        public ClaseCandidataEncuesta Clase { get; set; }
        /// <summary>La fuente que la ha dado (nombre de su clase sin «Fuente»), para el desglose.</summary>
        public string Origen { get; set; }
        /// <summary>De usted, por qué se le preguntaría («Recibió el pedido 930001 el 20/11»).</summary>
        public string Motivo { get; set; }
        /// <summary>Cuándo pasó lo que la dispara.</summary>
        public DateTime FechaEvento { get; set; }
        /// <summary>El día en que es candidata (FechaEvento + el retraso de su fuente).</summary>
        public DateTime Dia { get; set; }
        public int? Pedido { get; set; }
        public string Factura { get; set; }
        public int? Envio { get; set; }
        public int? EventoId { get; set; }
        public string Producto { get; set; }
        public string NombreProducto { get; set; }
        /// <summary>Tema Vendedor: el vendedor CONCRETO por el que se pregunta (y al que se avisará de una nota mala en E3).</summary>
        public string Vendedor { get; set; }
        /// <summary>Vendedores.Descripción (el nombre que sale en el correo del pedido, «Vendedor: Paloma Sánchez»).</summary>
        public string NombreVendedor { get; set; }
        /// <summary><see cref="AmbitosVendedorEncuesta"/>.</summary>
        public string AmbitoVendedor { get; set; }
        /// <summary>Información técnica: quién dio el evento (Eventos.Ponente), si consta.</summary>
        public string Profesora { get; set; }
        /// <summary>Lo calcula el servicio antes del gobernador (<see cref="CanalesEncuesta"/>).</summary>
        public string Canal { get; set; }
        /// <summary>El correo al que iría (si el canal es correo).</summary>
        public string Correo { get; set; }

        /// <summary>
        /// La clave de «no repetir tema»: el tema y, en el de Vendedor, el vendedor (Carlos 27/11/26: si le cambian el vendedor se le puede
        /// preguntar por el nuevo aunque hace poco se le preguntara por el anterior).
        /// </summary>
        public string ClaveTema => ClaveDeTema(Tema, Vendedor);

        public static string ClaveDeTema(TemaEncuesta tema, string vendedor) =>
            tema == TemaEncuesta.Vendedor && !string.IsNullOrWhiteSpace(vendedor)
                ? tema.ToString() + "|" + vendedor.Trim().ToUpperInvariant()
                : tema.ToString();

        public override string ToString() =>
            string.Format(CultureInfo.InvariantCulture, "{0}/{1} {2} {3:dd/MM/yyyy}", Cliente, Contacto, ClaveTema, Dia);
    }

    /// <summary>Una encuesta ya decidida (en sombra o, desde E2, enviada) de un cliente.</summary>
    public class EncuestaHistorial
    {
        public string Cliente { get; set; }
        public DateTime Dia { get; set; }
        public TemaEncuesta Tema { get; set; }
        public string ClaveTema { get; set; }
        /// <summary>Se mandó de verdad (EnviadaEl con valor). Las de sombra, no: no cuentan para el freno de las 4 seguidas sin contestar.</summary>
        public bool Enviada { get; set; }
        /// <summary>La contestó (RespondidaEl con valor). Las de sombra nunca: cuentan como «sin contestar» para el intervalo.</summary>
        public bool Contestada { get; set; }
    }

    /// <summary>Lo que el gobernador sabe del cliente además de su historial.</summary>
    public class SituacionClienteEncuesta
    {
        public bool DeBaja { get; set; }
        public bool ImpagoEnGestion { get; set; }
    }

    /// <summary>Lo que el gobernador decide para un cliente un día.</summary>
    public class DecisionEncuestaCliente
    {
        public CandidataEncuesta Elegida { get; set; }
        /// <summary>El intervalo que se ha aplicado (según si contestó la última y el freno de las 4 sin contestar).</summary>
        public int IntervaloDias { get; set; }
        public List<KeyValuePair<CandidataEncuesta, MotivoDescarteEncuesta>> Descartes { get; set; } =
            new List<KeyValuePair<CandidataEncuesta, MotivoDescarteEncuesta>>();
        /// <summary>
        /// Cuándo se le preguntó por última vez por el tema de la elegida (MinValue = nunca): el segundo criterio de prioridad del gobernador,
        /// que el tope diario vuelve a usar entre clientes.
        /// </summary>
        internal DateTime UltimaVezTemaElegida { get; set; }
    }

    /// <summary>
    /// Los parámetros de ParametrosUsuario «(defecto)» (empresa 1) de las encuestas. Se leen sin crear fila
    /// (<c>LeerParametroSinDefecto</c> con el usuario «(defecto)»); sin fila, el valor por defecto.
    /// </summary>
    public static class ParametrosEncuestas
    {
        /// <summary>Días entre encuestas a un mismo cliente si CONTESTÓ la última (60 sin fila; nunca menos de <see cref="DIAS_ENTRE_MINIMO"/>).</summary>
        public const string DIAS_ENTRE = "Calidad.EncuestasDiasEntre";
        /// <summary>
        /// Días entre encuestas si NO contestó la última (30 sin fila; nunca menos de <see cref="DIAS_ENTRE_SIN_RESPUESTA_MINIMO"/> ni más que el
        /// de contestada). Carlos 04/12/26: «Si no contesta, sí que lo podemos bajar a 30 o menos si quieres, porque no le estamos quitando
        /// tiempo, solo le damos más oportunidades de contestar».
        /// </summary>
        public const string DIAS_ENTRE_SIN_RESPUESTA = "Calidad.EncuestasDiasEntreSinRespuesta";
        /// <summary>Como mucho tantas encuestas al día entre todos los clientes (150 sin fila; nunca menos de <see cref="TOPE_DIARIO_MINIMO"/>).</summary>
        public const string TOPE_DIARIO = "Calidad.EncuestasTopeDiario";
        /// <summary>Interruptor del job en sombra: SOLO «1» enciende; sin fila, apagado.</summary>
        public const string SOMBRA = "Calidad.EncuestasSombra";
        /// <summary>Días desde la entrega de un aparato hasta preguntar por la información técnica (15 sin fila).</summary>
        public const string DIAS_TRAS_APARATO = "Calidad.EncuestasDiasTrasAparato";
        /// <summary>Días desde la factura de una formación sin evento hasta preguntar (7 sin fila).</summary>
        public const string DIAS_TRAS_FORMACION = "Calidad.EncuestasDiasTrasFormacion";

        public const int DIAS_ENTRE_POR_DEFECTO = 60;
        /// <summary>El suelo (Carlos 27/11/26): «nunca menos de 30». Ni el parámetro ni la petición lo bajan.</summary>
        public const int DIAS_ENTRE_MINIMO = 30;
        /// <summary>El techo de lo que se puede pedir o poner.</summary>
        public const int DIAS_ENTRE_MAXIMO = 180;
        public const int DIAS_TRAS_APARATO_POR_DEFECTO = 15;
        public const int DIAS_TRAS_FORMACION_POR_DEFECTO = 7;
        public const int DIAS_ENTRE_SIN_RESPUESTA_POR_DEFECTO = 30;
        /// <summary>Suelo del intervalo sin respuesta. Decisión del agente (04/12/26), no de Carlos: menos de dos semanas ya sería insistir.</summary>
        public const int DIAS_ENTRE_SIN_RESPUESTA_MINIMO = 14;
        public const int TOPE_DIARIO_POR_DEFECTO = 150;
        /// <summary>Carlos 04/12/26: «70 no lo veo excesivo, si ponemos tope que sea por encima de eso, cuando pueda dar problemas de spam».</summary>
        public const int TOPE_DIARIO_MINIMO = 70;

        /// <summary>
        /// El intervalo sin respuesta a partir del valor del parámetro: sin fila, 30; ilegible, 30; por debajo de 14, 14; por encima del de
        /// contestada (<paramref name="diasEntre"/>, ya con sus límites), el de contestada. Con <paramref name="aviso"/> de usted si no se ha
        /// podido usar tal cual.
        /// </summary>
        public static int DiasEntreSinRespuestaDesdeParametro(string valor, int diasEntre, out string aviso)
        {
            aviso = null;
            int dias = DIAS_ENTRE_SIN_RESPUESTA_POR_DEFECTO;
            if (!string.IsNullOrWhiteSpace(valor))
            {
                if (!int.TryParse(valor.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out dias))
                {
                    aviso = $"El parámetro {DIAS_ENTRE_SIN_RESPUESTA} vale «{valor.Trim()}», que no es un número de días: se usan {DIAS_ENTRE_SIN_RESPUESTA_POR_DEFECTO}.";
                    dias = DIAS_ENTRE_SIN_RESPUESTA_POR_DEFECTO;
                }
                else if (dias < DIAS_ENTRE_SIN_RESPUESTA_MINIMO)
                {
                    aviso = $"El parámetro {DIAS_ENTRE_SIN_RESPUESTA} vale {dias}, por debajo del mínimo de {DIAS_ENTRE_SIN_RESPUESTA_MINIMO} días: se usan {DIAS_ENTRE_SIN_RESPUESTA_MINIMO}.";
                    dias = DIAS_ENTRE_SIN_RESPUESTA_MINIMO;
                }
            }
            if (dias > diasEntre)
            {
                string otro = $"El intervalo sin respuesta ({dias} días) no puede ser mayor que el de quien contesta ({DIAS_ENTRE}, {diasEntre}): se usan {diasEntre}.";
                aviso = aviso == null ? otro : aviso + " " + otro;
                dias = diasEntre;
            }
            return dias;
        }

        /// <summary>El tope diario a partir del valor del parámetro: sin fila o ilegible, 150; por debajo de 70, 70. Con aviso de usted.</summary>
        public static int TopeDiarioDesdeParametro(string valor, out string aviso)
        {
            aviso = null;
            if (string.IsNullOrWhiteSpace(valor))
            {
                return TOPE_DIARIO_POR_DEFECTO;
            }
            if (!int.TryParse(valor.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int tope))
            {
                aviso = $"El parámetro {TOPE_DIARIO} vale «{valor.Trim()}», que no es un número de encuestas: se usan {TOPE_DIARIO_POR_DEFECTO}.";
                return TOPE_DIARIO_POR_DEFECTO;
            }
            if (tope < TOPE_DIARIO_MINIMO)
            {
                aviso = $"El parámetro {TOPE_DIARIO} vale {tope}, por debajo del mínimo de {TOPE_DIARIO_MINIMO} encuestas al día: se usan {TOPE_DIARIO_MINIMO}.";
                return TOPE_DIARIO_MINIMO;
            }
            return tope;
        }

        /// <summary>
        /// El intervalo a partir del valor del parámetro: sin fila o ilegible, 60; por debajo del suelo, 30; por encima del techo, 180. Con
        /// <paramref name="aviso"/> de usted cuando el valor no se ha podido usar tal cual (null si se ha usado).
        /// </summary>
        public static int DiasEntreDesdeParametro(string valor, out string aviso)
        {
            aviso = null;
            if (string.IsNullOrWhiteSpace(valor))
            {
                return DIAS_ENTRE_POR_DEFECTO;
            }
            if (!int.TryParse(valor.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int dias))
            {
                aviso = $"El parámetro {DIAS_ENTRE} vale «{valor.Trim()}», que no es un número de días: se usan {DIAS_ENTRE_POR_DEFECTO}.";
                return DIAS_ENTRE_POR_DEFECTO;
            }
            if (dias < DIAS_ENTRE_MINIMO)
            {
                aviso = $"El parámetro {DIAS_ENTRE} vale {dias}, por debajo del mínimo de {DIAS_ENTRE_MINIMO} días: se usan {DIAS_ENTRE_MINIMO}.";
                return DIAS_ENTRE_MINIMO;
            }
            if (dias > DIAS_ENTRE_MAXIMO)
            {
                aviso = $"El parámetro {DIAS_ENTRE} vale {dias}, por encima del máximo de {DIAS_ENTRE_MAXIMO} días: se usan {DIAS_ENTRE_MAXIMO}.";
                return DIAS_ENTRE_MAXIMO;
            }
            return dias;
        }

        /// <summary>Un número de días positivo del parámetro, o el de por defecto.</summary>
        public static int DiasDesdeParametro(string valor, int porDefecto) =>
            int.TryParse(valor?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int dias) && dias > 0 && dias <= 365 ? dias : porDefecto;

        public static bool Encendido(string valor) => string.Equals(valor?.Trim(), "1", StringComparison.Ordinal);
    }

    /// <summary>Los retrasos de las fuentes que vienen de parámetros (el resto son constantes de cada fuente).</summary>
    public class ParametrosFuentesEncuesta
    {
        public int DiasTrasAparato { get; set; } = ParametrosEncuestas.DIAS_TRAS_APARATO_POR_DEFECTO;
        public int DiasTrasFormacion { get; set; } = ParametrosEncuestas.DIAS_TRAS_FORMACION_POR_DEFECTO;
    }
}
