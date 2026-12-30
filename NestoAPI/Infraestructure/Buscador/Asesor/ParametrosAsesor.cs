using NestoAPI.Infraestructure.Seguridad;
using NestoAPI.Infrastructure;
using NestoAPI.Models;
using System;
using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Principal;

namespace NestoAPI.Infraestructure.Buscador.Asesor
{
    public enum ModoAsesor
    {
        /// <summary>Solo Dirección e Informática (sin fila, o «Gestion»).</summary>
        Gestion,
        /// <summary>Cualquier empleado.</summary>
        Empleados,
        /// <summary>Nadie.</summary>
        Apagado,
        /// <summary>
        /// Solo los usuarios de la lista «Buscador.Asesor.Usuarios» (18/12/26: se abre poco a poco). Dirección e Informática NO entran por
        /// serlo, solo si están en la lista; lista vacía o sin fila = nadie.
        /// </summary>
        Usuarios
    }

    public class PuedeAsesorDTO
    {
        public bool Puede { get; set; }
        public string Motivo { get; set; }
        /// <summary>Dirección o Informática: ven «Asesor · Gestión» (18/12/26, aditivo; no sale para los clientes de la tienda).</summary>
        [Newtonsoft.Json.JsonProperty(NullValueHandling = Newtonsoft.Json.NullValueHandling.Ignore)]
        public bool? EsGestor { get; set; }
    }

    /// <summary>
    /// LA REGLA de quién puede preguntar al asesor (pura). Interruptor «Buscador.Asesor» en ParametrosUsuario «(defecto)»: sin fila o
    /// «Gestion» = solo Dirección e Informática; «Empleados» = cualquier empleado; «Apagado» = nadie; «Usuarios» = solo los de la lista
    /// <see cref="CLAVE_USUARIOS"/> (18/12/26). Los clientes de la tienda, solo con su interruptor propio.
    /// </summary>
    public static class ReglaPermisosAsesor
    {
        public const string CLAVE_MODO = "Buscador.Asesor";
        /// <summary>Con el modo «Usuarios»: usuarios de Windows separados por coma o punto y coma, sin dominio (18/12/26).</summary>
        public const string CLAVE_USUARIOS = "Buscador.Asesor.Usuarios";
        public const string CLAVE_PREGUNTAS_DIA = "Buscador.Asesor.PreguntasDia";
        public const string CLAVE_GASTO_DIA = "Buscador.Asesor.GastoDiaUsd";
        public const string CLAVE_MODELO = "Buscador.Asesor.Modelo";
        public const int PREGUNTAS_DIA_POR_DEFECTO = 200;
        public const decimal GASTO_DIA_POR_DEFECTO = 5m;
        public const string MODELO_POR_DEFECTO = "gpt-4.1-mini";

        public const string MOTIVO_TIENDA = "El asesor no está disponible para clientes de la tienda.";
        public const string MOTIVO_APAGADO = "El asesor está apagado.";
        public const string MOTIVO_SOLO_GESTION = "Por ahora el asesor solo está abierto a Dirección e Informática.";
        public const string MOTIVO_USUARIOS = "El asesor se está abriendo poco a poco: todavía no está disponible para su usuario.";

        public static ModoAsesor InterpretarModo(string valor)
        {
            switch ((valor ?? string.Empty).Trim().ToUpperInvariant())
            {
                case "EMPLEADOS":
                    return ModoAsesor.Empleados;
                case "USUARIOS":
                    return ModoAsesor.Usuarios;
                case "APAGADO":
                case "0":
                    return ModoAsesor.Apagado;
                default:
                    return ModoAsesor.Gestion;
            }
        }

        public static int InterpretarPreguntasDia(string valor) =>
            int.TryParse((valor ?? string.Empty).Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) && n >= 0 ? n : PREGUNTAS_DIA_POR_DEFECTO;

        public static decimal InterpretarGastoDia(string valor)
        {
            string v = (valor ?? string.Empty).Trim().Replace(',', '.');
            return decimal.TryParse(v, NumberStyles.Number, CultureInfo.InvariantCulture, out decimal d) && d >= 0 ? d : GASTO_DIA_POR_DEFECTO;
        }

        public static string InterpretarModelo(string valor) => string.IsNullOrWhiteSpace(valor) ? MODELO_POR_DEFECTO : valor.Trim();

        /// <summary>Dirección e Informática: gestionan el asesor (importar, vectores, estado, mensajes y el detalle de cada respuesta).</summary>
        public static bool EsGestion(IPrincipal usuario) =>
            usuario != null && (usuario.IsInRoleSinDominio(Constantes.GruposSeguridad.DIRECCION) || usuario.IsInRoleSinDominio(Constantes.GruposSeguridad.INFORMATICA));

        /// <summary>
        /// Los clientes de la tienda solo con su interruptor propio (<see cref="ReglaLimitesClientesAsesor.CLAVE_ABIERTO"/>, sin fila =
        /// cerrado), que no cambia con «Empleados»; «Apagado» apaga también a los clientes.
        /// </summary>
        /// <summary>La lista de <see cref="CLAVE_USUARIOS"/>: sin dominio, sin espacios y sin distinguir mayúsculas (como la de la directora técnica).</summary>
        public static System.Collections.Generic.HashSet<string> InterpretarUsuarios(string valor) => ReglaParametrosVotacionAsesor.Lista(valor);

        /// <summary>Si el usuario del token («NUEVAVISION\carlos» o «carlos») está en la lista; vacía = nadie.</summary>
        public static bool EstaEnLaLista(string lista, string usuario)
        {
            string limpio = ReglaPuntosAsesor.UsuarioLibro(usuario);
            return limpio.Length > 0 && InterpretarUsuarios(lista).Contains(limpio);
        }

        public static PuedeAsesorDTO Puede(ModoAsesor modo, bool esClienteTienda, bool esGestion, bool clientesAbiertos = false, bool enLaLista = false)
        {
            if (esClienteTienda)
            {
                if (!clientesAbiertos)
                {
                    return new PuedeAsesorDTO { Puede = false, Motivo = MOTIVO_TIENDA };
                }
                return modo == ModoAsesor.Apagado ? new PuedeAsesorDTO { Puede = false, Motivo = MOTIVO_APAGADO } : new PuedeAsesorDTO { Puede = true };
            }
            switch (modo)
            {
                case ModoAsesor.Apagado:
                    return new PuedeAsesorDTO { Puede = false, Motivo = MOTIVO_APAGADO };
                case ModoAsesor.Empleados:
                    return new PuedeAsesorDTO { Puede = true };
                case ModoAsesor.Usuarios:
                    // Solo la lista: Dirección e Informática no entran por serlo
                    return enLaLista ? new PuedeAsesorDTO { Puede = true } : new PuedeAsesorDTO { Puede = false, Motivo = MOTIVO_USUARIOS };
                default:
                    return esGestion ? new PuedeAsesorDTO { Puede = true } : new PuedeAsesorDTO { Puede = false, Motivo = MOTIVO_SOLO_GESTION };
            }
        }

        /// <param name="listaUsuarios">El valor de <see cref="CLAVE_USUARIOS"/>; solo cuenta con el modo «Usuarios».</param>
        public static PuedeAsesorDTO Puede(ModoAsesor modo, IPrincipal usuario, bool clientesAbiertos = false, string listaUsuarios = null) =>
            Puede(modo, ValidadorAccesoCliente.EsClienteTienda(usuario), EsGestion(usuario), clientesAbiertos,
                modo == ModoAsesor.Usuarios && EstaEnLaLista(listaUsuarios, usuario?.Identity?.Name));
    }

    /// <summary>Los parámetros del asesor (interruptor, topes y modelo).</summary>
    public interface IParametrosAsesor
    {
        ModoAsesor Modo();
        /// <summary>El valor de <see cref="ReglaPermisosAsesor.CLAVE_USUARIOS"/> tal cual (null = sin fila = nadie).</summary>
        string Usuarios();
        int PreguntasDia();
        decimal GastoDiaUsd();
        string Modelo();
        /// <summary>Los de los clientes de la tienda: interruptor, gasto del día y límites por nivel del club.</summary>
        ParametrosClientesAsesor Clientes();
        /// <summary>Juego: las cuentas de prueba que no salen en la clasificación (lista separada por comas; null = ninguna).</summary>
        string FueraDelMarcador();
        /// <summary>Juego: quién decide las propuestas de criterio y con cuántos votos se aceptan solas (18/12/26).</summary>
        ParametrosVotacionAsesor Votacion();
        /// <summary>Dudas técnicas: las formadoras, quién decide y los puntos (29/12/26). Sin formadoras, apagado.</summary>
        ParametrosDudasAsesor Dudas();
        /// <summary>Verificar jugando las respuestas a las dudas (30/12/26): sin fila = encendido.</summary>
        bool VerificacionesEncendidas();
    }

    /// <summary>Se leen de ParametrosUsuario empresa 1, «(defecto)», y se recuerdan un minuto. Nunca lanza: si no se puede leer, lo de por defecto.</summary>
    public class ParametrosAsesorUsuario : IParametrosAsesor
    {
        private static readonly TimeSpan DURACION = TimeSpan.FromMinutes(1);
        private static readonly ConcurrentDictionary<string, Tuple<DateTime, string>> cache = new ConcurrentDictionary<string, Tuple<DateTime, string>>();
        private readonly ILectorParametrosUsuario lector;

        public ParametrosAsesorUsuario(ILectorParametrosUsuario lector = null)
        {
            this.lector = lector ?? new LectorParametrosUsuario();
        }

        private string Leer(string clave)
        {
            DateTime ahora = DateTime.UtcNow;
            if (cache.TryGetValue(clave, out Tuple<DateTime, string> c) && ahora - c.Item1 < DURACION)
            {
                return c.Item2;
            }
            string valor;
            try
            {
                valor = lector.LeerParametroSinDefecto(Constantes.Empresas.EMPRESA_POR_DEFECTO, Constantes.ParametrosUsuario.USUARIO_POR_DEFECTO, clave);
            }
            catch
            {
                return c?.Item2;
            }
            cache[clave] = Tuple.Create(ahora, valor);
            return valor;
        }

        public ModoAsesor Modo() => ReglaPermisosAsesor.InterpretarModo(Leer(ReglaPermisosAsesor.CLAVE_MODO));
        public string Usuarios() => Leer(ReglaPermisosAsesor.CLAVE_USUARIOS);
        public int PreguntasDia() => ReglaPermisosAsesor.InterpretarPreguntasDia(Leer(ReglaPermisosAsesor.CLAVE_PREGUNTAS_DIA));
        public decimal GastoDiaUsd() => ReglaPermisosAsesor.InterpretarGastoDia(Leer(ReglaPermisosAsesor.CLAVE_GASTO_DIA));
        public string Modelo() => ReglaPermisosAsesor.InterpretarModelo(Leer(ReglaPermisosAsesor.CLAVE_MODELO));
        public string FueraDelMarcador() => Leer(ReglaMarcadorAsesor.CLAVE_FUERA_DEL_MARCADOR);

        public ParametrosVotacionAsesor Votacion() => ReglaParametrosVotacionAsesor.Interpretar(Leer);

        public ParametrosDudasAsesor Dudas() => ParametrosDudasAsesor.Interpretar(Leer);

        public bool VerificacionesEncendidas() => ReglaParametrosVotacionAsesor.Si(Leer(ReglaVerificacionDuda.CLAVE_ENCENDIDO));

        /// <summary>Olvida lo recordado de esa clave (tras cambiarla desde la API, para que este servidor lo note al momento).</summary>
        internal static void Olvidar(string clave)
        {
            cache.TryRemove(clave ?? string.Empty, out _);
        }

        public ParametrosClientesAsesor Clientes()
        {
            LimitesNivelAsesor Nivel(NivelLimitesAsesor nivel)
            {
                LimitesNivelAsesor d = ReglaLimitesClientesAsesor.PorDefecto(nivel);
                string sufijo = ReglaLimitesClientesAsesor.Sufijo(nivel);
                return new LimitesNivelAsesor
                {
                    PreguntasDia = ReglaLimitesClientesAsesor.InterpretarEntero(Leer(ReglaLimitesClientesAsesor.PREFIJO_PREGUNTAS_DIA + sufijo), d.PreguntasDia),
                    MensajesConversacion = ReglaLimitesClientesAsesor.InterpretarMensajes(Leer(ReglaLimitesClientesAsesor.PREFIJO_MENSAJES + sufijo), d.MensajesConversacion),
                    DiasRetomar = ReglaLimitesClientesAsesor.InterpretarEntero(Leer(ReglaLimitesClientesAsesor.PREFIJO_DIAS_RETOMAR + sufijo), d.DiasRetomar),
                    UmbralGasto = ReglaLimitesClientesAsesor.InterpretarUmbral(Leer(ReglaLimitesClientesAsesor.PREFIJO_UMBRAL_GASTO + sufijo), d.UmbralGasto)
                };
            }
            return new ParametrosClientesAsesor
            {
                Abierto = ReglaLimitesClientesAsesor.InterpretarAbierto(Leer(ReglaLimitesClientesAsesor.CLAVE_ABIERTO)),
                GastoDiaUsd = ReglaLimitesClientesAsesor.InterpretarDecimal(Leer(ReglaLimitesClientesAsesor.CLAVE_GASTO_DIA), ReglaLimitesClientesAsesor.GASTO_DIA_POR_DEFECTO),
                Resto = Nivel(NivelLimitesAsesor.Resto),
                Oro = Nivel(NivelLimitesAsesor.Oro),
                Platino = Nivel(NivelLimitesAsesor.Platino)
            };
        }
    }
}
