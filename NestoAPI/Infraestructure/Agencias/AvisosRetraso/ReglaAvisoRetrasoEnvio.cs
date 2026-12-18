using NestoAPI.Infraestructure.Clientes.AccesoApp;
using NestoAPI.Models;
using NestoAPI.Models.Agencias;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace NestoAPI.Infraestructure.Agencias.AvisosRetraso
{
    /// <summary>El interruptor Agencias.AvisoRetrasoCliente, ya interpretado.</summary>
    public enum ModoAvisoRetraso
    {
        Apagado,
        Sombra,
        /// <summary>«Encendido» en el parámetro: el envío real es otro corte, así que hoy se trata como Sombra (y el GET lo dice).</summary>
        EncendidoComoSombra
    }

    /// <summary>Qué toca hacer con un envío retrasado.</summary>
    public enum DecisionAvisoRetraso
    {
        Avisar,
        /// <summary>Todavía no lleva los días laborables de su umbral.</summary>
        AunNo,
        /// <summary>No se avisa nunca (ver <see cref="ResultadoReglaAvisoRetraso.Motivo"/>).</summary>
        Fuera
    }

    public class ResultadoReglaAvisoRetraso
    {
        public DecisionAvisoRetraso Decision { get; set; }
        /// <summary>Con <see cref="DecisionAvisoRetraso.Fuera"/>, uno de <see cref="MotivosFueraAvisoRetraso"/>.</summary>
        public string Motivo { get; set; }
        public int DiasLaborables { get; set; }
        public int Umbral { get; set; }
    }

    /// <summary>Por qué un envío retrasado no se avisa (los valores van en el ensayo y en el resumen).</summary>
    public static class MotivosFueraAvisoRetraso
    {
        public const string REPARTO_PROPIO = "RepartoPropio";
        public const string PERDIDO = "Perdido";
        public const string NO_TRAMITADO = "NoTramitado";
        public const string SIN_PEDIDO = "SinPedido";
        public const string EL_EDEN = "ElEden";
        public const string AMAZON = "Amazon";
        public const string CLIENTE_INTERNO = "ClienteInterno";
        public const string SIN_CORREO = "SinCorreo";
        public const string EXTRANJERO = "Extranjero";
        public const string ESPERA_RECOGIDA = "EsperaRecogidaCliente";
        public const string YA_AVISADO = "YaAvisado";
        public const string FUERA_DE_PLAZO = "FueraDePlazo";
    }

    /// <summary>
    /// Avisos al cliente de envíos retrasados (propuesta del 17/12/26 en Documentos, «Propuesta avisos de retraso de envíos.md»; Carlos 18/12/26:
    /// PRIMERO EN SOMBRA). LA REGLA (pura): cuándo toca avisar, a quién y qué envíos quedan fuera. La lista de partida es LA de Retrasados
    /// (<see cref="ConsultaEnviosRetrasados"/>: tramitados sin entregar, incidentar ni devolver, de agencias con seguimiento automático).
    /// <list type="bullet">
    /// <item>Cuándo: al cumplir <see cref="DIAS_UMBRAL"/> días laborables desde la salida (salida el lunes → el jueves; sin sábados, domingos ni
    /// festivos de Algete), <see cref="DIAS_EXTRA_ISLAS"/> más en Baleares y Canarias (CP 07, 35 y 38). Así cuenta la tabla de la propuesta (unos 4 al
    /// día). Solo hasta <see cref="DIAS_RECUPERAR"/> laborables después del umbral (un festivo o un día sin job): más tarde ya no es un primer aviso
    /// útil, y al arrancar no salen de golpe todos los retrasados viejos.</item>
    /// <item>Una sola vez por envío (lo dice quien llama: el registro de avisos).</item>
    /// <item>A quién: al correo del envío (el que se dio a la agencia); las respuestas, a su vendedor.</item>
    /// <item>Fuera: reparto propio (agencia 14: lo cierra el repartidor), perdidos registrados, lo que no esté tramitado (entregado, incidentado,
    /// devuelto, cerrado), sin pedido, El Edén, Amazon (tiene sus avisos), los clientes ficticios internos (materiales de cursos, pedido de tienda,
    /// público final), sin correo válido, el extranjero y lo que espera a que el cliente lo recoja en un punto.</item>
    /// </list>
    /// Los de la tienda online (31517) SÍ entran, marcados (<see cref="EsTiendaOnline"/>): está sin decidir y la sombra da los números de las dos formas.
    /// </summary>
    public static class ReglaAvisoRetrasoEnvio
    {
        public const int DIAS_UMBRAL = 3;
        public const int DIAS_EXTRA_ISLAS = 2;
        public const int DIAS_RECUPERAR = 2;
        public const int PAIS_ESPANA = 34;
        public const string CLAVE_INTERRUPTOR = "Agencias.AvisoRetrasoCliente";

        private static readonly string[] PREFIJOS_ISLAS = { "07", "35", "38" };
        private static readonly string[] CLIENTES_INTERNOS =
        {
            Constantes.ClientesEspeciales.MATERIALES_CURSOS, Constantes.ClientesEspeciales.PEDIDO_TIENDA, Constantes.ClientesEspeciales.PUBLICO_FINAL
        };
        private static readonly string[] ESPERA_RECOGIDA = { "DISPONIBLE PARA RECOGER", "PENDIENTE DE RECOGER", "RECOGER EN DELEGACI", "PARCELSHOP", "PARCEL SHOP", "PUNTO DE RECOGIDA" };
        private static readonly Regex CORREO = new Regex(@"^[^@\s;,]+@[^@\s;,]+\.[^@\s;,]+$", RegexOptions.Compiled);

        /// <summary>Sin fila o con un valor que no se entiende: Sombra (no manda nada). «Apagado»: nada. «Encendido»: Sombra, porque el envío es otro corte.</summary>
        public static ModoAvisoRetraso Modo(string valor)
        {
            string v = valor?.Trim();
            if (string.Equals(v, "Apagado", StringComparison.OrdinalIgnoreCase))
            {
                return ModoAvisoRetraso.Apagado;
            }
            return string.Equals(v, "Encendido", StringComparison.OrdinalIgnoreCase) ? ModoAvisoRetraso.EncendidoComoSombra : ModoAvisoRetraso.Sombra;
        }

        public static string TextoModo(ModoAvisoRetraso modo)
        {
            switch (modo)
            {
                case ModoAvisoRetraso.Apagado:
                    return "Apagado: el job no calcula nada.";
                case ModoAvisoRetraso.EncendidoComoSombra:
                    return "El parámetro dice «Encendido», pero el envío de verdad todavía no está hecho: funciona como Sombra (no se manda nada a nadie).";
                default:
                    return "En sombra: se apunta a quién se habría avisado y con qué texto; no se manda nada a nadie.";
            }
        }

        /// <summary>Días laborables desde la salida hasta hoy, sin contar el de la salida y contando hoy (salida el lunes: el jueves, 3).</summary>
        public static int DiasLaborables(DateTime salida, DateTime hoy, Func<DateTime, bool> esFestivo)
        {
            int dias = 0;
            DateTime dia = salida.Date.AddDays(1);
            for (int i = 0; dia <= hoy.Date && i < 400; i++, dia = dia.AddDays(1))
            {
                if (JobsFestivos.EsLaborable(dia, esFestivo))
                {
                    dias++;
                }
            }
            return dias;
        }

        public static bool EsIslas(string codigoPostal)
        {
            string cp = codigoPostal?.Trim();
            return !string.IsNullOrEmpty(cp) && cp.Length >= 2 && PREFIJOS_ISLAS.Contains(cp.Substring(0, 2));
        }

        public static int Umbral(string codigoPostal) => DIAS_UMBRAL + (EsIslas(codigoPostal) ? DIAS_EXTRA_ISLAS : 0);

        public static bool EsTiendaOnline(string cliente) =>
            string.Equals(cliente?.Trim(), Constantes.ClientesEspeciales.TIENDA_ONLINE, StringComparison.OrdinalIgnoreCase);

        /// <summary>El primer correo válido del campo (la agencia admite uno; si vienen varios separados, el primero). Null si no hay.</summary>
        public static string Correo(string email)
        {
            string primero = (email ?? string.Empty).Split(new[] { ';', ',' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(c => c.Trim()).FirstOrDefault(c => c.Length > 0);
            return primero != null && CORREO.IsMatch(primero) ? primero : null;
        }

        public static bool EsperaRecogidaCliente(string detalleEstado)
        {
            string detalle = detalleEstado?.Trim().ToUpperInvariant();
            return !string.IsNullOrEmpty(detalle) && ESPERA_RECOGIDA.Any(t => detalle.Contains(t));
        }

        /// <param name="estado">El estado del envío (los retrasados siempre son Tramitado; por si se llama con otro).</param>
        /// <param name="yaAvisado">El envío ya tiene su aviso (una sola vez por envío).</param>
        public static ResultadoReglaAvisoRetraso Decidir(EnvioRetrasadoDTO envio, short estado, DateTime hoy, Func<DateTime, bool> esFestivo, bool yaAvisado)
        {
            if (envio == null)
            {
                throw new ArgumentNullException(nameof(envio));
            }
            int umbral = Umbral(envio.CodPostal);
            int dias = envio.Fecha.HasValue ? DiasLaborables(envio.Fecha.Value, hoy, esFestivo) : 0;
            string motivo = MotivoFuera(envio, estado, yaAvisado);
            if (motivo == null && dias > umbral + DIAS_RECUPERAR)
            {
                motivo = MotivosFueraAvisoRetraso.FUERA_DE_PLAZO;
            }
            DecisionAvisoRetraso decision = motivo != null
                ? DecisionAvisoRetraso.Fuera
                : dias >= umbral ? DecisionAvisoRetraso.Avisar : DecisionAvisoRetraso.AunNo;
            return new ResultadoReglaAvisoRetraso { Decision = decision, Motivo = motivo, DiasLaborables = dias, Umbral = umbral };
        }

        private static string MotivoFuera(EnvioRetrasadoDTO envio, short estado, bool yaAvisado)
        {
            string cliente = envio.Cliente?.Trim();
            if (envio.Agencia == Constantes.Agencias.AGENCIA_REPARTO_PROPIO)
            {
                return MotivosFueraAvisoRetraso.REPARTO_PROPIO;
            }
            if (envio.Perdido)
            {
                return MotivosFueraAvisoRetraso.PERDIDO;
            }
            if (estado != Constantes.Agencias.ESTADO_TRAMITADO)
            {
                return MotivosFueraAvisoRetraso.NO_TRAMITADO;
            }
            if (!envio.Pedido.HasValue || envio.Pedido.Value <= 0)
            {
                return MotivosFueraAvisoRetraso.SIN_PEDIDO;
            }
            if (cliente == Constantes.ClientesEspeciales.EL_EDEN)
            {
                return MotivosFueraAvisoRetraso.EL_EDEN;
            }
            if (cliente == Constantes.ClientesEspeciales.AMAZON)
            {
                return MotivosFueraAvisoRetraso.AMAZON;
            }
            if (CLIENTES_INTERNOS.Contains(cliente))
            {
                return MotivosFueraAvisoRetraso.CLIENTE_INTERNO;
            }
            if (envio.Pais > 0 && envio.Pais != PAIS_ESPANA)
            {
                return MotivosFueraAvisoRetraso.EXTRANJERO;
            }
            if (Correo(envio.Email) == null)
            {
                return MotivosFueraAvisoRetraso.SIN_CORREO;
            }
            if (EsperaRecogidaCliente(envio.DetalleEstado))
            {
                return MotivosFueraAvisoRetraso.ESPERA_RECOGIDA;
            }
            return yaAvisado ? MotivosFueraAvisoRetraso.YA_AVISADO : null;
        }
    }

    /// <summary>El texto del aviso (pura): de usted, sin prometer una fecha que la agencia no ha dado.</summary>
    public static class PlantillaAvisoRetrasoEnvio
    {
        private static readonly CultureInfo ES = new CultureInfo("es-ES");
        private const string FUENTE = "font-family:Arial,Helvetica,sans-serif;font-size:14px;line-height:21px;";

        public static string Asunto(int? pedido) => pedido.HasValue && pedido.Value > 0
            ? $"Su pedido {pedido.Value} va con retraso"
            : "Su envío va con retraso";

        /// <param name="enlace">El de seguimiento de la agencia (null si no hay: la línea no sale).</param>
        /// <param name="bloqueApp">El bloque de la app ya montado (vacío si no lleva).</param>
        public static string Html(EnvioRetrasadoDTO envio, string enlace, string bloqueApp)
        {
            string agencia = string.IsNullOrWhiteSpace(envio?.NombreAgencia) ? "la agencia de transporte" : envio.NombreAgencia.Trim();
            string fecha = envio?.Fecha.HasValue == true ? envio.Fecha.Value.ToString("dddd d 'de' MMMM", ES) : null;
            string que = envio?.Pedido > 0 ? $"Su pedido {envio.Pedido}" : "Su envío";
            var s = new StringBuilder();
            s.AppendLine($"<p style=\"{FUENTE}\">Hola:</p>");
            s.AppendLine($"<p style=\"{FUENTE}\">{WebUtility.HtmlEncode(que)} salió de nuestro almacén" +
                $"{(fecha == null ? string.Empty : " el " + WebUtility.HtmlEncode(fecha))} con {WebUtility.HtmlEncode(agencia)} " +
                "y todavía no le ha llegado. Sentimos el retraso.</p>");
            if (!string.IsNullOrWhiteSpace(envio?.DetalleEstado))
            {
                s.AppendLine($"<p style=\"{FUENTE}\">Lo último que nos dice la agencia es: «{WebUtility.HtmlEncode(envio.DetalleEstado.Trim())}».</p>");
            }
            if (!string.IsNullOrWhiteSpace(enlace))
            {
                string codigo = string.IsNullOrWhiteSpace(envio?.CodigoBarras) ? enlace : envio.CodigoBarras.Trim();
                s.AppendLine($"<p style=\"{FUENTE}\">Puede seguirlo aquí: <a href=\"{WebUtility.HtmlEncode(enlace)}\">{WebUtility.HtmlEncode(codigo)}</a></p>");
            }
            s.AppendLine($"<p style=\"{FUENTE}\">Lo estamos vigilando con la agencia. Si tiene cualquier duda, responda a este correo y le atenderá su comercial.</p>");
            if (!string.IsNullOrEmpty(bloqueApp))
            {
                s.AppendLine(bloqueApp);
            }
            s.AppendLine($"<p style=\"{FUENTE}\">Un saludo,<br/>Nueva Visión</p>");
            return s.ToString();
        }
    }
}
