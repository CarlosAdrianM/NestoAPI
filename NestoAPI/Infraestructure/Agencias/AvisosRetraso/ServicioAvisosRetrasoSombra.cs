using NestoAPI.Infraestructure.Clientes.AccesoApp;
using NestoAPI.Models;
using NestoAPI.Models.Agencias;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.Agencias.AvisosRetraso
{
    /// <summary>
    /// Avisos al cliente de envíos retrasados EN SOMBRA (Carlos 18/12/26): cada día laborable decide, con <see cref="ReglaAvisoRetrasoEnvio"/>, a
    /// quién se habría avisado y con qué texto, y lo apunta en dbo.EnviosAgenciaAvisosRetrasoSombra. NO manda correos, push ni campana, y no
    /// escribe nada fuera de esa tabla. El bloque de la app va SIN pase (<see cref="BloqueAppCorreo.SinCliente"/>): poner pase escribe en
    /// dbo.PasesAccesoApp, y en sombra no se escribe nada más.
    /// </summary>
    public class ServicioAvisosRetrasoSombra
    {
        public const string USUARIO_SISTEMA = "Sistema (avisos de retraso)";
        public const string MOTIVO_APAGADO = "El interruptor Agencias.AvisoRetrasoCliente está en «Apagado»: no se calcula nada.";
        public const string MOTIVO_SIN_TABLA = "Falta el script Scripts/EnviosAgenciaAvisosRetrasoSombra.sql: se calcula, pero no se apunta nada.";

        private readonly IDatosAvisosRetraso datos;
        private readonly IRepositorioAvisosRetrasoSombra sombra;
        private readonly Func<DateTime, bool> esFestivo;
        private readonly Func<DateTime> ahora;

        /// <summary>El enlace de seguimiento (sustituible en los tests).</summary>
        internal Func<EnvioRetrasadoDTO, AgenciaAvisoRetraso, string> Enlace { get; set; } = (e, a) =>
            RegistroSeguimientoAgencias.UrlDeEnvio(e.Numero, e.Agencia, a?.Nombre ?? e.NombreAgencia, a?.Identificador, e.CodigoBarras, e.CodPostal,
                e.Cliente, e.Pedido ?? 0);

        /// <summary>El bloque de la app, sin pase (sustituible en los tests).</summary>
        internal Func<string> BloqueApp { get; set; } = () => BloqueAppCorreo.SinCliente(CorreoConBloqueApp.RetrasoEnvio);

        public ServicioAvisosRetrasoSombra(IDatosAvisosRetraso datos, IRepositorioAvisosRetrasoSombra sombra, Func<DateTime, bool> esFestivo,
            Func<DateTime> ahora)
        {
            this.datos = datos ?? throw new ArgumentNullException(nameof(datos));
            this.sombra = sombra ?? throw new ArgumentNullException(nameof(sombra));
            this.esFestivo = esFestivo ?? throw new ArgumentNullException(nameof(esFestivo));
            this.ahora = ahora ?? throw new ArgumentNullException(nameof(ahora));
        }

        /// <param name="ensayo">True: solo dice lo que apuntaría (no escribe ni en la tabla de la sombra).</param>
        public async Task<ResultadoCalculoAvisosRetrasoDTO> CalcularAsync(bool ensayo, ModoAvisoRetraso modo, string usuario)
        {
            DateTime momento = ahora();
            DateTime hoy = momento.Date;
            bool tabla = sombra.TablaDisponible();
            var resultado = new ResultadoCalculoAvisosRetrasoDTO
            {
                Ensayo = ensayo,
                Modo = modo.ToString(),
                TextoModo = ReglaAvisoRetrasoEnvio.TextoModo(modo),
                Fecha = hoy,
                TablaDisponible = tabla
            };
            if (modo == ModoAvisoRetraso.Apagado && !ensayo)
            {
                resultado.Motivo = MOTIVO_APAGADO;
                return resultado;
            }

            List<EnvioRetrasadoDTO> retrasados = await datos.LeerRetrasadosAsync(hoy).ConfigureAwait(false);
            resultado.Retrasados = retrasados.Count;
            HashSet<int> yaAvisados = tabla
                ? await sombra.YaAvisadosAsync(retrasados.Select(e => e.Numero)).ConfigureAwait(false)
                : new HashSet<int>();

            var aAvisar = new List<(EnvioRetrasadoDTO Envio, ResultadoReglaAvisoRetraso Regla)>();
            foreach (EnvioRetrasadoDTO envio in retrasados)
            {
                ResultadoReglaAvisoRetraso regla = ReglaAvisoRetrasoEnvio.Decidir(envio, Constantes.Agencias.ESTADO_TRAMITADO, hoy, esFestivo,
                    yaAvisados.Contains(envio.Numero));
                switch (regla.Decision)
                {
                    case DecisionAvisoRetraso.Avisar:
                        aAvisar.Add((envio, regla));
                        break;
                    case DecisionAvisoRetraso.AunNo:
                        resultado.AunNo++;
                        break;
                    default:
                        resultado.Fuera.Add(new EnvioFueraAvisoRetrasoDTO
                        {
                            Envio = envio.Numero,
                            Cliente = envio.Cliente?.Trim(),
                            Agencia = envio.Agencia,
                            DiasLaborables = regla.DiasLaborables,
                            Motivo = regla.Motivo
                        });
                        break;
                }
            }

            if (aAvisar.Count > 0)
            {
                Dictionary<string, string> correosVendedores = await datos.CorreosVendedoresAsync(aAvisar.Select(a => a.Envio.Vendedor)).ConfigureAwait(false);
                Dictionary<int, AgenciaAvisoRetraso> agencias = await datos.AgenciasAsync().ConfigureAwait(false);
                string bloque = BloqueApp();
                foreach ((EnvioRetrasadoDTO envio, ResultadoReglaAvisoRetraso regla) in aAvisar)
                {
                    agencias.TryGetValue(envio.Agencia, out AgenciaAvisoRetraso agencia);
                    if (string.IsNullOrWhiteSpace(envio.NombreAgencia) && agencia != null)
                    {
                        envio.NombreAgencia = agencia.Nombre?.Trim();
                    }
                    string enlace = Enlace(envio, agencia);
                    string vendedor = envio.Vendedor?.Trim();
                    resultado.Avisos.Add(new AvisoRetrasoSombraDTO
                    {
                        Envio = envio.Numero,
                        Fecha = hoy,
                        Empresa = envio.Empresa?.Trim(),
                        Pedido = envio.Pedido,
                        Cliente = envio.Cliente?.Trim(),
                        Contacto = envio.Contacto?.Trim(),
                        Nombre = envio.Nombre?.Trim(),
                        Agencia = envio.Agencia,
                        NombreAgencia = envio.NombreAgencia?.Trim(),
                        FechaSalida = envio.Fecha,
                        DiasLaborables = regla.DiasLaborables,
                        Umbral = regla.Umbral,
                        Para = ReglaAvisoRetrasoEnvio.Correo(envio.Email),
                        ResponderA = vendedor != null && correosVendedores.TryGetValue(vendedor, out string correo) ? correo : null,
                        Vendedor = vendedor,
                        TiendaOnline = ReglaAvisoRetrasoEnvio.EsTiendaOnline(envio.Cliente),
                        DetalleEstado = envio.DetalleEstado?.Trim(),
                        Enlace = enlace,
                        Asunto = PlantillaAvisoRetrasoEnvio.Asunto(envio.Pedido),
                        Html = PlantillaAvisoRetrasoEnvio.Html(envio, enlace, bloque),
                        FechaCalculo = momento,
                        Usuario = string.IsNullOrWhiteSpace(usuario) ? USUARIO_SISTEMA : usuario
                    });
                }
            }

            if (!tabla)
            {
                resultado.Motivo = MOTIVO_SIN_TABLA;
            }
            else if (!ensayo && resultado.Avisos.Count > 0)
            {
                resultado.Apuntados = await sombra.ApuntarAsync(resultado.Avisos).ConfigureAwait(false);
            }
            return resultado;
        }

        /// <summary>Lo apuntado entre dos días: resumen por día y agencia y la lista con su texto.</summary>
        public async Task<AvisosRetrasoSombraDTO> ListarAsync(DateTime desde, DateTime hasta, ModoAvisoRetraso modo)
        {
            bool tabla = sombra.TablaDisponible();
            List<AvisoRetrasoSombraDTO> avisos = tabla
                ? await sombra.ListarAsync(desde.Date, hasta.Date).ConfigureAwait(false)
                : new List<AvisoRetrasoSombraDTO>();
            return Resumir(avisos, desde.Date, hasta.Date, modo, tabla);
        }

        internal static AvisosRetrasoSombraDTO Resumir(List<AvisoRetrasoSombraDTO> avisos, DateTime desde, DateTime hasta, ModoAvisoRetraso modo, bool tabla)
        {
            avisos = avisos ?? new List<AvisoRetrasoSombraDTO>();
            return new AvisosRetrasoSombraDTO
            {
                Modo = modo.ToString(),
                TextoModo = ReglaAvisoRetrasoEnvio.TextoModo(modo),
                TablaDisponible = tabla,
                Desde = desde,
                Hasta = hasta,
                Total = avisos.Count,
                TotalSinTiendaOnline = avisos.Count(a => !a.TiendaOnline),
                Resumen = avisos
                    .GroupBy(a => new { a.Fecha.Date, a.Agencia })
                    .Select(g => new ResumenAvisosRetrasoDiaDTO
                    {
                        Fecha = g.Key.Date,
                        Agencia = g.Key.Agencia,
                        NombreAgencia = g.Select(a => a.NombreAgencia).FirstOrDefault(n => !string.IsNullOrWhiteSpace(n)),
                        Avisos = g.Count(),
                        TiendaOnline = g.Count(a => a.TiendaOnline)
                    })
                    .OrderByDescending(r => r.Fecha).ThenBy(r => r.Agencia)
                    .ToList(),
                Avisos = avisos
            };
        }
    }

    /// <summary>
    /// El interruptor: ParametrosUsuario empresa 1, «(defecto)», <see cref="ReglaAvisoRetrasoEnvio.CLAVE_INTERRUPTOR"/>. Sin fila = Sombra.
    /// Caché de 5 minutos.
    /// </summary>
    public static class InterruptorAvisoRetraso
    {
        internal const string USUARIO_DEFECTO = "(defecto)";
        private static readonly TimeSpan CADUCIDAD = TimeSpan.FromMinutes(5);
        private static readonly object cerrojo = new object();
        private static string valor;
        private static DateTime leido = DateTime.MinValue;

        /// <summary>Para los tests (null = ParametrosUsuario).</summary>
        internal static Func<string> Sustituto { get; set; }

        public static ModoAvisoRetraso Modo()
        {
            if (Sustituto != null)
            {
                return ReglaAvisoRetrasoEnvio.Modo(Sustituto());
            }
            lock (cerrojo)
            {
                if (DateTime.UtcNow - leido > CADUCIDAD)
                {
                    try
                    {
                        valor = new LectorParametrosUsuario().LeerParametroSinDefecto(Constantes.Empresas.EMPRESA_POR_DEFECTO, USUARIO_DEFECTO,
                            ReglaAvisoRetrasoEnvio.CLAVE_INTERRUPTOR);
                    }
                    catch
                    {
                        valor = null; // sin poder leer: Sombra, que no manda nada
                    }
                    leido = DateTime.UtcNow;
                }
                return ReglaAvisoRetrasoEnvio.Modo(valor);
            }
        }
    }
}
