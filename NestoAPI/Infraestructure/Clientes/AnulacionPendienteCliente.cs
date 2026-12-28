using NestoAPI.Infraestructure.Agencias.RepartoPropio;
using NestoAPI.Infraestructure.ExtractosCliente;
using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Linq;

namespace NestoAPI.Infraestructure.Clientes
{
    /// <summary>La guardia no deja anular (deuda o productos sin servir). Es una ValidationException: quien no la distinga da el 400 de siempre.</summary>
    public class ClienteNoAnulableException : ValidationException
    {
        public ClienteNoAnulableException(string mensaje) : base(mensaje) { }
    }

    /// <summary>Lo que manda Nesto al pedir que una ficha se anule cuando deje de tener deuda.</summary>
    public class PeticionAnulacionPendienteDTO
    {
        /// <summary>El contacto que se quiere anular (anular es por contacto). Vacío = 0.</summary>
        public string Contacto { get; set; }
        /// <summary>Opcional, del catálogo <see cref="MotivoCambioEstadoCliente"/>.</summary>
        public string Motivo { get; set; }
        public string Comentario { get; set; }
    }

    /// <summary>Una fila de dbo.ClientesAnulacionPendiente (los char, sin relleno).</summary>
    public class AnulacionPendienteFila
    {
        public int Id { get; set; }
        public string Empresa { get; set; }
        public string Cliente { get; set; }
        public string Contacto { get; set; }
        public string Motivo { get; set; }
        public string Comentario { get; set; }
        public string Usuario { get; set; }
        public DateTime FechaPeticion { get; set; }
        public string Estado { get; set; }
        public DateTime? FechaResolucion { get; set; }
        public string UsuarioResolucion { get; set; }
        public string Detalle { get; set; }
    }

    /// <summary>Una petición viva con lo que hoy le falta a la ficha para poder anularse.</summary>
    public class AnulacionPendienteDTO
    {
        public int Id { get; set; }
        public string Empresa { get; set; }
        public string Cliente { get; set; }
        public string Contacto { get; set; }
        public string Nombre { get; set; }
        /// <summary>El estado de la ficha HOY (no el de la petición); null si la ficha ya no existe.</summary>
        public short? EstadoCliente { get; set; }
        public string Motivo { get; set; }
        public string Comentario { get; set; }
        public string Usuario { get; set; }
        public DateTime FechaPeticion { get; set; }
        /// <summary>La suma de lo pendiente en el extracto (empresas 1 y 3; negativo = saldo a su favor).</summary>
        public decimal Deuda { get; set; }
        /// <summary>Apuntes pendientes: puede haberlos aunque sumen cero, y también impiden anular.</summary>
        public int ApuntesPendientes { get; set; }
        public int PedidosSinServir { get; set; }
        /// <summary>De usted, lo que hoy impide anularla; si ya nada lo impide, que se anulará esta noche.</summary>
        public string QueLoImpide { get; set; }
    }

    /// <summary>La respuesta de pedirla.</summary>
    public class RespuestaAnulacionPendienteDTO
    {
        public int Id { get; set; }
        public string Usuario { get; set; }
        public DateTime FechaPeticion { get; set; }
        /// <summary>True si ya estaba pedida: no se ha creado otra.</summary>
        public bool YaEstaba { get; set; }
        public string Mensaje { get; set; }
    }

    /// <summary>
    /// LAS REGLAS (puras) de anular una ficha cuando deje de tener deuda (Carlos 28/12/26). Lo que impide anular lo decide SIEMPRE
    /// <see cref="GuardiaAnulacionCliente"/>: aquí solo están los nombres, los textos y el interruptor.
    /// </summary>
    public static class ReglaAnulacionPendiente
    {
        public const string TABLA = "ClientesAnulacionPendiente";
        public const string TABLA_RASTRO = "ClienteAnulacionPendiente";
        public const string PARAMETRO = "Clientes.AnulacionPendiente";
        public const string USUARIO_SISTEMA = "Sistema (anulación pendiente)";
        public const string TIPO_AVISO = "cliente_anulado_sin_deuda";

        public const string PENDIENTE = "Pendiente";
        public const string ANULADO = "Anulado";
        public const string CANCELADA = "Cancelada";

        public const string CODIGO_NO_ANULABLE = "CLIENTE_NO_ANULABLE";
        public const string CODIGO_SIN_TABLA = "ANULACION_PENDIENTE_SIN_TABLA";
        public const string CODIGO_APAGADA = "ANULACION_PENDIENTE_APAGADA";
        public const string CODIGO_SE_PUEDE_YA = "CLIENTE_SE_PUEDE_ANULAR_YA";
        public const string CODIGO_YA_RESUELTA = "ANULACION_PENDIENTE_YA_RESUELTA";

        public const string MENSAJE_SIN_TABLA = "Todavía no se puede pedir que una ficha se anule cuando deje de tener deuda: falta lanzar el script ClientesAnulacionPendiente.sql.";
        public const string DETALLE_A_MANO = "Ya estaba anulada: la han anulado a mano.";
        public const string DETALLE_SIN_FICHA = "La ficha ya no existe.";

        /// <summary>Sin fila = encendido; el mismo criterio que los demás interruptores que nacen encendidos.</summary>
        public static bool Encendido(string valor) => ReglaCierreAutomaticoRepartoPropio.Encendido(valor);

        public static bool EstaAnulada(short? estado) => (estado ?? 0) < Constantes.Clientes.Estados.VISITA_PRESENCIAL;

        /// <summary>El resumen de la lista. La decisión de anular no sale de aquí, sino de la guardia.</summary>
        public static string QueLoImpide(AnulacionPendienteDTO a)
        {
            if (a.EstadoCliente == null)
            {
                return "La ficha ya no existe: la petición se cerrará esta noche.";
            }
            if (EstaAnulada(a.EstadoCliente))
            {
                return "La ficha ya está anulada: la petición se cerrará esta noche.";
            }
            var partes = new List<string>();
            if (a.ApuntesPendientes > 0)
            {
                string apuntes = $"{a.ApuntesPendientes} apunte{(a.ApuntesPendientes == 1 ? "" : "s")} sin liquidar";
                partes.Add(a.Deuda > 0 ? $"debe {Euros(a.Deuda)} ({apuntes})"
                    : a.Deuda < 0 ? $"tiene {Euros(-a.Deuda)} a su favor ({apuntes})"
                    : $"tiene {apuntes} que suman cero");
            }
            if (a.PedidosSinServir > 0)
            {
                partes.Add($"tiene {a.PedidosSinServir} pedido{(a.PedidosSinServir == 1 ? "" : "s")} con productos sin servir");
            }
            if (partes.Count == 0)
            {
                return "Ya nada lo impide: se anulará esta noche.";
            }
            string texto = string.Join(" y ", partes);
            return char.ToUpperInvariant(texto[0]) + texto.Substring(1) + ".";
        }

        public static string Mensaje(AnulacionPendienteFila fila, bool yaEstaba)
            => yaEstaba
                ? $"Ya estaba pedido por {SinDominio(fila.Usuario)} el {Dia(fila.FechaPeticion)}: la ficha se anulará sola cuando deje de tener deuda."
                : "La ficha se anulará sola la noche en que ya no tenga deuda ni productos sin servir. Mientras tanto sigue activa.";

        public static string RastroAntes(AnulacionPendienteFila fila, short? estado, string vendedor)
            => $"{fila.Empresa}/{fila.Cliente}/{fila.Contacto}: estado {estado?.ToString(CultureInfo.InvariantCulture) ?? "sin estado"}, vendedor {vendedor?.Trim()}";

        public static string RastroDespues(AnulacionPendienteFila fila, string vendedor)
            => $"estado {Constantes.Clientes.Estados.NULO}, vendedor {vendedor?.Trim()} (anulada sola al quedarse sin deuda; petición {fila.Id} del {Dia(fila.FechaPeticion)})";

        public static NotificacionPushDTO Aviso(AnulacionPendienteFila fila, string nombre)
        {
            string quien = string.IsNullOrWhiteSpace(nombre) ? fila.Cliente : $"{fila.Cliente} ({nombre.Trim()})";
            return new NotificacionPushDTO
            {
                Titulo = $"Cliente {fila.Cliente} anulado",
                Cuerpo = $"El cliente {quien}, contacto {fila.Contacto}, ya no tiene deuda ni productos sin servir y se ha anulado, como usted pidió el {Dia(fila.FechaPeticion)}.",
                Tipo = TIPO_AVISO,
                Datos = new Dictionary<string, string>
                {
                    { "empresa", fila.Empresa },
                    { "cliente", fila.Cliente },
                    { "contacto", fila.Contacto }
                }
            };
        }

        public static string SinDominio(string usuario)
        {
            string limpio = usuario?.Trim() ?? string.Empty;
            return limpio.Substring(limpio.LastIndexOf('\\') + 1);
        }

        private static string Dia(DateTime fecha) => fecha.ToString("dd/MM/yy", CultureInfo.InvariantCulture);

        private static string Euros(decimal importe) => importe.ToString("N2", CultureInfo.GetCultureInfo("es-ES")) + " €";
    }
}
