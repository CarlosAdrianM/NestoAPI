using NestoAPI.Models.Novedades;
using System;
using System.Collections.Generic;
using System.Linq;

namespace NestoAPI.Infraestructure.Novedades
{
    /// <summary>
    /// NestoAPI#650: las sugerencias privadas (Novedades.Privada = 1). Solo las ven quien la crea y
    /// Dirección / Informática; para los demás no existen (ni en las listas, ni en el buscador, ni sus
    /// comentarios, imágenes o adjuntos, ni les llega ningún aviso de ellas). No admiten «Me gusta» y
    /// van detrás de las públicas en la lista.
    ///
    /// <para>NestoAPI#936: y sus invitados (dbo.NovedadesInvitados): la ven, la comentan y reciben sus avisos. La lista la
    /// cambian solo su autor y Dirección / Informática. Esta es LA regla: los endpoints y los recordatorios preguntan aquí.
    /// Si los invitados no se pueden leer, se cierra igual: como si no hubiera ninguno, y nadie puede cambiarlos.</para>
    ///
    /// <para>Se calcula una vez por petición a partir de la lista de privadas (pocas filas). Si esa lista
    /// no se ha podido leer (fallo de la BD; que la columna aún no exista NO es un fallo: entonces no hay
    /// ninguna privada), se cierra por seguridad: quien no es Dirección / Informática solo ve las
    /// novedades con versión y sus propias sugerencias, y nada que se pida por id.</para>
    /// </summary>
    public sealed class PrivacidadNovedades
    {
        public const string ERROR_VOTO_PRIVADA =
            "Las sugerencias privadas no admiten «Me gusta». Si quiere que otros compañeros puedan apoyarla, pídanos que la hagamos pública.";
        public const string ERROR_SIN_COLUMNA =
            "Todavía no se pueden enviar sugerencias privadas. Envíela como pública o inténtelo de nuevo más tarde.";

        private readonly Dictionary<int, SugerenciaPrivadaFila> privadas;
        private readonly string usuario;
        private readonly List<string> identidades;
        private readonly List<InvitadoNovedadFila> invitados;

        private PrivacidadNovedades(IEnumerable<SugerenciaPrivadaFila> privadas, string usuario, bool revisa, bool noSeHaPodidoLeer,
            IEnumerable<InvitadoNovedadFila> invitados = null, IEnumerable<string> identidades = null, bool invitadosSinLeer = false)
        {
            this.privadas = (privadas ?? Enumerable.Empty<SugerenciaPrivadaFila>())
                .Where(p => p != null)
                .GroupBy(p => p.Id)
                .ToDictionary(g => g.Key, g => g.First());
            this.usuario = usuario;
            Revisa = revisa;
            NoSeHaPodidoLeer = noSeHaPodidoLeer;
            InvitadosDisponibles = invitados != null;
            InvitadosSinLeer = invitadosSinLeer;
            this.invitados = (invitados ?? Enumerable.Empty<InvitadoNovedadFila>()).Where(i => i != null).ToList();
            this.identidades = (identidades ?? Enumerable.Empty<string>()).Where(i => !string.IsNullOrWhiteSpace(i)).ToList();
        }

        /// <summary>Las privadas leídas de la BD (lista vacía si no hay o si la columna aún no existe).</summary>
        /// <param name="invitados">NestoAPI#936: null si aún no existe la tabla (nadie invitado).</param>
        /// <param name="identidades">Por qué claves se reconoce como invitado a quien pregunta (la suya y su nombre de usuario).</param>
        /// <param name="invitadosSinLeer">La tabla existe pero no se ha podido leer: nadie entra como invitado ni se cambian.</param>
        public static PrivacidadNovedades Desde(IEnumerable<SugerenciaPrivadaFila> privadas, string usuario, bool revisa,
            IEnumerable<InvitadoNovedadFila> invitados = null, IEnumerable<string> identidades = null, bool invitadosSinLeer = false) =>
            new PrivacidadNovedades(privadas, usuario, revisa, false, invitados, identidades, invitadosSinLeer);

        /// <summary>No se ha podido leer cuáles son privadas: se cierra por seguridad.</summary>
        public static PrivacidadNovedades SinPoderLeer(string usuario, bool revisa) =>
            new PrivacidadNovedades(null, usuario, revisa, true);

        /// <summary>La misma, con una privada más (la que se acaba de crear, para no volver a leer de la BD).</summary>
        /// <param name="susInvitados">NestoAPI#936: null si no se puede invitar a nadie (sin la tabla).</param>
        public PrivacidadNovedades ConOtraPrivada(SugerenciaPrivadaFila nueva, IEnumerable<MencionableDTO> susInvitados = null) =>
            new PrivacidadNovedades(privadas.Values.Concat(new[] { nueva }), usuario, Revisa, NoSeHaPodidoLeer,
                !InvitadosDisponibles && susInvitados == null ? null : invitados.Concat((susInvitados ?? Enumerable.Empty<MencionableDTO>())
                    .Select(i => new InvitadoNovedadFila { NovedadId = nueva.Id, Clave = i.Clave, Nombre = i.Nombre, Aplicacion = i.Aplicacion })),
                identidades, InvitadosSinLeer);

        /// <summary>Dirección / Informática: lo ven todo.</summary>
        public bool Revisa { get; }

        public bool NoSeHaPodidoLeer { get; }

        /// <summary>NestoAPI#936: la tabla de invitados existe y se ha leído.</summary>
        public bool InvitadosDisponibles { get; }

        /// <summary>NestoAPI#936: ha fallado la lectura de los invitados (no es que falte la tabla).</summary>
        public bool InvitadosSinLeer { get; }

        /// <summary>Si hay alguna privada (o no se sabe): si no, no hace falta mirar nada más.</summary>
        public bool HayQueMirar => NoSeHaPodidoLeer || privadas.Count > 0;

        public bool EsPrivada(int novedadId) => privadas.ContainsKey(novedadId);

        /// <summary>Lo que se pide por id (detalle, comentarios, imagen, adjuntos, votar, comentar).</summary>
        public bool PuedeVer(int novedadId)
        {
            if (Revisa)
            {
                return true;
            }
            if (NoSeHaPodidoLeer)
            {
                return false;
            }
            return !privadas.TryGetValue(novedadId, out SugerenciaPrivadaFila privada)
                || EsSuAutor(privada.SugeridaPor, usuario)
                || EstoyInvitado(novedadId);
        }

        /// <summary>NestoAPI#936: los invitados de una privada (vacía si no tiene o si ya no es privada).</summary>
        public List<MencionableDTO> Invitados(int novedadId) => !EsPrivada(novedadId)
            ? new List<MencionableDTO>()
            : invitados.Where(i => i.NovedadId == novedadId)
                .OrderBy(i => i.Nombre, StringComparer.OrdinalIgnoreCase)
                .Select(i => new MencionableDTO { Nombre = i.Nombre?.Trim(), Clave = i.Clave?.Trim(), Aplicacion = i.Aplicacion?.Trim() })
                .ToList();

        /// <summary>NestoAPI#936: si quien pregunta es uno de los invitados de esta privada.</summary>
        public bool EstoyInvitado(int novedadId) => identidades.Any(i => EsInvitado(novedadId, i));

        /// <summary>NestoAPI#936: solo el autor y Dirección / Informática, en una privada y con la lista leída.</summary>
        public bool PuedeCambiarInvitados(int novedadId) =>
            InvitadosDisponibles && !NoSeHaPodidoLeer
            && privadas.TryGetValue(novedadId, out SugerenciaPrivadaFila privada)
            && (Revisa || EsSuAutor(privada.SugeridaPor, usuario));

        /// <summary>NestoAPI#936: quién la creó (null si no es privada).</summary>
        public SugerenciaPrivadaFila Autor(int novedadId) =>
            privadas.TryGetValue(novedadId, out SugerenciaPrivadaFila privada) ? privada : null;

        private bool EsInvitado(int novedadId, string clave) =>
            EsPrivada(novedadId) && invitados.Any(i => i.NovedadId == novedadId && EsLaMismaPersona(i.Clave, clave));

        /// <summary>
        /// La misma persona aunque una clave venga con dominio («NUEVAVISION\Carlos») y la otra sea el UserName de la app.
        /// </summary>
        public static bool EsLaMismaPersona(string unaClave, string otraClave)
        {
            string una = SinDominio(unaClave);
            return una.Length > 0 && string.Equals(una, SinDominio(otraClave), StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// En las listas y el buscador. Sin poder leer las privadas, las novedades con versión y las sugerencias
        /// propias (las de los demás, por si acaso, no).
        /// </summary>
        public bool PuedeVerEnLista(int novedadId, string version, string sugeridaPor)
        {
            if (Revisa)
            {
                return true;
            }
            if (NoSeHaPodidoLeer)
            {
                return !string.IsNullOrWhiteSpace(version) || EsSuAutor(sugeridaPor, usuario);
            }
            return PuedeVer(novedadId);
        }

        /// <summary>
        /// Avisos (menciones, actividad, respuestas, recordatorios): de una privada solo se avisa a su autor, a sus
        /// invitados (#936) y a los de Dirección / Informática (<paramref name="quienesRevisan"/>: usuarios del dominio sin el dominio,
        /// se piden solo si hacen falta). La clave puede venir con dominio («NUEVAVISION\Carlos») o ser el
        /// UserName de la app.
        /// </summary>
        public bool PuedeRecibirAviso(int novedadId, string clave, Func<IEnumerable<string>> quienesRevisan)
        {
            if (!NoSeHaPodidoLeer && !EsPrivada(novedadId))
            {
                return true;
            }
            string sinDominio = SinDominio(clave);
            if (sinDominio.Length == 0)
            {
                return false;
            }
            if (privadas.TryGetValue(novedadId, out SugerenciaPrivadaFila privada)
                && (string.Equals(SinDominio(privada.SugeridaPor), sinDominio, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(SinDominio(privada.SugeridaNombre), sinDominio, StringComparison.OrdinalIgnoreCase)))
            {
                return true;
            }
            if (EsInvitado(novedadId, clave))
            {
                return true;
            }
            return (quienesRevisan?.Invoke() ?? Enumerable.Empty<string>())
                .Any(m => string.Equals(SinDominio(m), sinDominio, StringComparison.OrdinalIgnoreCase));
        }

        private static bool EsSuAutor(string sugeridaPor, string usuario) =>
            !string.IsNullOrWhiteSpace(usuario)
            && string.Equals(sugeridaPor?.Trim(), usuario.Trim(), StringComparison.OrdinalIgnoreCase);

        private static string SinDominio(string usuario)
        {
            string limpio = (usuario ?? string.Empty).Trim();
            return limpio.Substring(limpio.IndexOf('\\') + 1).Trim();
        }
    }

    /// <summary>
    /// NestoAPI#936: monta <see cref="PrivacidadNovedades"/> leyendo la BD, igual para los endpoints y para el job de los
    /// recordatorios. Nunca lanza: lo que no se pueda leer se cierra (ver la regla) y se cuenta en <c>alFallar</c>.
    /// </summary>
    internal static class LectorPrivacidadNovedades
    {
        public static PrivacidadNovedades Leer(IServicioNovedades servicio, IRepositorioInvitadosNovedades repositorioInvitados,
            string usuario, bool revisa, IEnumerable<string> identidades, Action<Exception> alFallarPrivadas, Action<Exception> alFallarInvitados)
        {
            List<SugerenciaPrivadaFila> privadas;
            try
            {
                privadas = servicio.LeerPrivadas() ?? new List<SugerenciaPrivadaFila>();
            }
            catch (Exception ex)
            {
                alFallarPrivadas?.Invoke(ex);
                return PrivacidadNovedades.SinPoderLeer(usuario, revisa);
            }
            // Sin ninguna privada no hay invitados que mirar: ni se pregunta
            if (repositorioInvitados == null || privadas.Count == 0)
            {
                return PrivacidadNovedades.Desde(privadas, usuario, revisa);
            }
            try
            {
                return PrivacidadNovedades.Desde(privadas, usuario, revisa, repositorioInvitados.Leer(), identidades);
            }
            catch (Exception ex)
            {
                alFallarInvitados?.Invoke(ex);
                return PrivacidadNovedades.Desde(privadas, usuario, revisa, invitadosSinLeer: true);
            }
        }
    }
}
