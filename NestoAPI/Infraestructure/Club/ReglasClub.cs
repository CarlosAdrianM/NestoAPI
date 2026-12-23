using NestoAPI.Infraestructure.Clientes;
using NestoAPI.Infrastructure;
using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Principal;

namespace NestoAPI.Infraestructure.Club
{
    /// <summary>NestoAPI#918: quién ve y quién aprueba. Pura (salvo leer los grupos del usuario).</summary>
    public static class ReglaPermisosClub
    {
        public static string SinDominio(string usuario) => usuario?.Substring(usuario.IndexOf('\\') + 1).Trim();

        /// <summary>Dirección e Informática: ven todo, calculan la foto y lanzan la revisión. Informática NO da el visto bueno (salvo que esté en la lista); Dirección sí (EsDireccion).</summary>
        public static bool EsGestor(IPrincipal usuario) =>
            usuario != null && (usuario.IsInRoleSinDominio(Constantes.GruposSeguridad.DIRECCION)
                || usuario.IsInRoleSinDominio(Constantes.GruposSeguridad.INFORMATICA));

        /// <summary>Dirección también da el visto bueno, a cualquier clienta, aunque no esté en las listas (Carlos, 09/12/26). Informática no.</summary>
        public static bool EsDireccion(IPrincipal usuario) =>
            usuario != null && usuario.IsInRoleSinDominio(Constantes.GruposSeguridad.DIRECCION);

        /// <summary>El usuario está en la lista de quienes aprueban a las clientas de ese grupo (Calle o Telefono).</summary>
        public static bool EsAprobador(string usuario, string grupo, ParametrosClub p)
        {
            string quien = SinDominio(usuario);
            return !string.IsNullOrEmpty(quien) && p != null
                && p.Aprobadores(grupo).Contains(quien, StringComparer.OrdinalIgnoreCase);
        }

        public static bool EsAprobadorDeAlguno(string usuario, ParametrosClub p) =>
            EsAprobador(usuario, AprobadoresClub.CALLE, p) || EsAprobador(usuario, AprobadoresClub.TELEFONO, p);

        /// <summary>Los grupos que aprueba el usuario (para filtrar su lista por defecto).</summary>
        public static List<string> GruposQueAprueba(string usuario, ParametrosClub p) =>
            new[] { AprobadoresClub.CALLE, AprobadoresClub.TELEFONO }.Where(g => EsAprobador(usuario, g, p)).ToList();

        /// <summary>
        /// LA REGLA del visto bueno (aprobar, rechazar y hacer excepciones) de una clienta de ese grupo: Dirección siempre (Carlos, 09/12/26);
        /// el resto, solo si está en la lista de ese grupo (Informática, como cualquiera). La usan Aprobar, Rechazar, Excepciones, los lotes,
        /// GET api/Club/PuedeAprobar y el PuedeAprobarla de cada propuesta (14/12/26).
        /// </summary>
        public static bool PuedeAprobar(string usuario, bool esDireccion, string grupo, ParametrosClub p) =>
            esDireccion || EsAprobador(usuario, grupo, p);

        /// <summary>Los dos grupos, en el orden de siempre.</summary>
        public static readonly IReadOnlyList<string> GRUPOS = new[] { AprobadoresClub.CALLE, AprobadoresClub.TELEFONO };

        /// <summary>GET api/Club/PuedeAprobar (14/12/26): qué grupos puede aprobar el usuario con <see cref="PuedeAprobar"/> y, si ninguno, por qué.</summary>
        /// <summary>
        /// Sugerencia 1765 (Sancho; Carlos 22/12/26). PURA: a quién se le enseña la pantalla del club. Antes de que entre en vigor
        /// (<see cref="ReglaVigenciaClub.Vigente"/>: apagado o antes de Club.FechaVigor) solo a quien da el visto bueno y a Dirección e
        /// Informática: el resto «no sabe qué es». Desde ese día, a todos. Solo es lo que se ENSEÑA en el menú: qué ve cada uno dentro
        /// lo siguen decidiendo los permisos de cada listado.
        /// </summary>
        public static bool PuedeVerPantalla(bool puedeAprobar, bool esGestor, ParametrosClub p, DateTime hoy)
            => puedeAprobar || esGestor || ReglaVigenciaClub.Vigente(p, hoy);

        public static PermisoAprobarClubDTO Permiso(string usuario, bool esDireccion, bool esGestor, ParametrosClub p, DateTime hoy)
        {
            PermisoAprobarClubDTO dto = Permiso(usuario, esDireccion, esGestor, p);
            dto.PuedeVerPantalla = PuedeVerPantalla(dto.PuedeAprobar, esGestor, p, hoy);
            return dto;
        }

        public static PermisoAprobarClubDTO Permiso(string usuario, bool esDireccion, bool esGestor, ParametrosClub p)
        {
            List<string> equipos = GRUPOS.Where(g => PuedeAprobar(usuario, esDireccion, g, p)).ToList();
            var dto = new PermisoAprobarClubDTO
            {
                PuedeAprobar = equipos.Any(),
                Equipos = equipos,
                EsDireccionOInformatica = esGestor
            };
            if (dto.PuedeAprobar)
            {
                return dto;
            }
            List<string> calle = p?.AprobadoresCalle ?? new List<string>();
            List<string> telefono = p?.AprobadoresTelefono ?? new List<string>();
            List<string> partes = new[]
            {
                calle.Any() ? $"{string.Join(" o ", calle)} (clientas de vendedores de calle)" : null,
                telefono.Any() ? $"{string.Join(" o ", telefono)} (clientas de vendedor telefónico)" : null
            }.Where(x => x != null).ToList();
            string quienes = !partes.Any()
                ? "todavía no hay nadie en las listas (faltan Club.AprobadoresCalle y Club.AprobadoresTelefono en ParametrosUsuario «(defecto)»), así que solo Dirección"
                : "solo " + string.Join(", ", partes) + " y Dirección";
            dto.Motivo = esGestor
                ? $"Informática ve el club, pero no da el visto bueno salvo que esté en la lista: {quienes}."
                : $"Usted no puede dar el visto bueno a las propuestas del club: {quienes}.";
            return dto;
        }

        public static string MensajeSinAprobador(string grupo, ParametrosClub p)
        {
            string clave = AprobadoresClub.Normalizar(grupo) == AprobadoresClub.TELEFONO
                ? ParametrosClub.CLAVE_APROBADORES_TELEFONO : ParametrosClub.CLAVE_APROBADORES_CALLE;
            List<string> quienes = p?.Aprobadores(grupo) ?? new List<string>();
            return quienes.Any()
                ? $"Solo puede dar el visto bueno a esta clienta {string.Join(" o ", quienes)} (ParametrosUsuario «(defecto)» {clave})."
                : $"Todavía no hay nadie que pueda dar el visto bueno a las clientas de este grupo: falta el parámetro {clave} en ParametrosUsuario «(defecto)».";
        }
    }

    /// <summary>
    /// NestoAPI#918: quién aprueba a una clienta. «Estado 9» es el estado del VENDEDOR telefónico (Vendedores.Estado = 9,
    /// <see cref="Constantes.Vendedores.ESTADO_VENDEDOR_TELEFONICO"/>, el que usan la venta por teléfono y sus comisiones): sus clientas,
    /// Manuel; el resto (vendedores de calle, peluquería, mini…), Alberto. El vendedor que cuenta es el de la ficha que representa a la clienta.
    /// </summary>
    public static class ReglaAprobadorClub
    {
        public static string De(short? estadoVendedor) =>
            estadoVendedor == Constantes.Vendedores.ESTADO_VENDEDOR_TELEFONICO ? AprobadoresClub.TELEFONO : AprobadoresClub.CALLE;
    }

    /// <summary>Los clientes que nunca son una clienta del club: los ficticios de venta a consumidor final y los internos.</summary>
    public static class ReglaExclusionClub
    {
        public static bool Excluida(string cliente)
        {
            string c = cliente?.Trim();
            return string.IsNullOrEmpty(c)
                || Constantes.ClientesEspeciales.EsClienteFacturaSimplificada(c)
                || c == Constantes.ClientesEspeciales.EL_EDEN;
        }
    }

    /// <summary>
    /// NestoAPI#918: el TITULAR de una clienta con varias fichas equivalentes (#876), estable: si alguna ficha del grupo ya es titular de un
    /// miembro, esa (el registro no se mueve aunque se enlacen fichas nuevas); si no, la ficha más antigua del grupo (el número más bajo:
    /// las nuevas fichas de un cambio de forma fiscal o de un duplicado nacen con un número mayor, así que el titular no cambia al enlazarlas).
    /// </summary>
    public static class ReglaTitularClub
    {
        public static string Elegir(IEnumerable<string> grupo, ICollection<string> titularesMiembros)
        {
            List<string> fichas = (grupo ?? Enumerable.Empty<string>()).Select(f => f?.Trim()).Where(f => !string.IsNullOrEmpty(f))
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (!fichas.Any())
            {
                return null;
            }
            List<string> miembros = titularesMiembros == null ? new List<string>()
                : fichas.Where(f => titularesMiembros.Contains(f)).ToList();
            return (miembros.Any() ? miembros : fichas).OrderBy(Clave).ThenBy(f => f, StringComparer.OrdinalIgnoreCase).First();
        }

        /// <summary>Orden numérico (los números de cliente son texto); lo que no es número, detrás.</summary>
        internal static long Clave(string cliente) =>
            long.TryParse(cliente, NumberStyles.Integer, CultureInfo.InvariantCulture, out long n) ? n : long.MaxValue;
    }

    /// <summary>
    /// NestoAPI#918: suma toda la clienta. Las cifras de cada ficha (número de cliente: todos sus contactos) se juntan con las de sus fichas
    /// equivalentes (#876, <see cref="ReglaClientesEquivalentes.Grupo"/>) bajo el titular. Pura.
    /// </summary>
    public static class ReglaAgrupacionClub
    {
        public static List<FotoClientaClub> Agrupar(IEnumerable<CifraFichaClub> fichas, IReadOnlyDictionary<string, string> enlaces,
            ICollection<string> titularesMiembros)
        {
            enlaces = enlaces ?? new Dictionary<string, string>();
            var titulares = new HashSet<string>((titularesMiembros ?? new List<string>()).Select(t => t?.Trim()).Where(t => !string.IsNullOrEmpty(t)),
                StringComparer.OrdinalIgnoreCase);
            var porTitular = new Dictionary<string, (List<string> Grupo, List<CifraFichaClub> Cifras)>(StringComparer.OrdinalIgnoreCase);
            var orden = new List<string>();
            foreach (CifraFichaClub f in (fichas ?? Enumerable.Empty<CifraFichaClub>()).Where(f => f != null && !ReglaExclusionClub.Excluida(f.Cliente)))
            {
                string cliente = f.Cliente.Trim();
                List<string> grupo = ReglaClientesEquivalentes.Grupo(cliente, enlaces).Where(g => !ReglaExclusionClub.Excluida(g)).ToList();
                if (!grupo.Contains(cliente, StringComparer.OrdinalIgnoreCase))
                {
                    grupo.Add(cliente);
                }
                string titular = ReglaTitularClub.Elegir(grupo, titulares);
                if (!porTitular.TryGetValue(titular, out var acumulado))
                {
                    acumulado = (grupo, new List<CifraFichaClub>());
                    porTitular[titular] = acumulado;
                    orden.Add(titular);
                }
                if (!acumulado.Cifras.Any(c => string.Equals(c.Cliente?.Trim(), cliente, StringComparison.OrdinalIgnoreCase)))
                {
                    acumulado.Cifras.Add(f);
                }
            }
            return orden.Select(t => Clienta(t, porTitular[t].Grupo, porTitular[t].Cifras)).ToList();
        }

        private static FotoClientaClub Clienta(string titular, List<string> grupo, List<CifraFichaClub> cifras)
        {
            CifraFichaClub representante = Representante(titular, cifras);
            List<DateTime> sinLiquidar = cifras.Where(c => c.ImpagadoMasAntiguo.HasValue).Select(c => c.ImpagadoMasAntiguo.Value).ToList();
            return new FotoClientaClub
            {
                Cliente = titular,
                Fichas = new[] { titular }.Concat(grupo.Where(g => !string.Equals(g, titular, StringComparison.OrdinalIgnoreCase))
                    .OrderBy(ReglaTitularClub.Clave)).ToList(),
                Nombre = representante?.Nombre?.Trim(),
                Vendedor = representante?.Vendedor?.Trim(),
                NombreVendedor = representante?.NombreVendedor?.Trim(),
                EstadoVendedor = representante?.EstadoVendedor,
                Aprobador = ReglaAprobadorClub.De(representante?.EstadoVendedor),
                Compras12Meses = cifras.Sum(c => c.Compras),
                Impagados = cifras.Sum(c => c.Impagados),
                ImpagadosSinLiquidar = cifras.Sum(c => c.ImpagadosSinLiquidar),
                ImpagadoMasAntiguo = sinLiquidar.Any() ? sinLiquidar.Min() : (DateTime?)null
            };
        }

        /// <summary>
        /// La ficha que da nombre, vendedor y aprobador: la viva (contacto principal con estado ≥ 0) donde más compra; si no hay viva, la que
        /// más compra; a igualdad, la más reciente (número mayor).
        /// </summary>
        internal static CifraFichaClub Representante(string titular, List<CifraFichaClub> cifras) =>
            cifras.OrderByDescending(c => (c.EstadoCliente ?? 0) >= 0)
                .ThenByDescending(c => c.Compras)
                .ThenByDescending(c => ReglaTitularClub.Clave(c.Cliente?.Trim()) == long.MaxValue ? 0 : ReglaTitularClub.Clave(c.Cliente?.Trim()))
                .FirstOrDefault();
    }

    /// <summary>NestoAPI#918: el nivel por compras, la zona de aviso, «cerca de Oro» y la suspensión por impagos. Pura.</summary>
    public static class ReglaNivelClub
    {
        public static NivelClub PorCompras(decimal compras, ParametrosClub p) =>
            compras >= p.MinimoPlatino ? NivelClub.Platino : compras >= p.MinimoOro ? NivelClub.Oro : NivelClub.Ninguno;

        /// <summary>Miembro por debajo del mínimo de su nivel pero no por debajo del umbral de salida: se le avisa, no se le propone bajar.</summary>
        public static bool EnZonaAviso(NivelClub nivel, decimal compras, ParametrosClub p) =>
            nivel != NivelClub.Ninguno && compras < p.Minimo(nivel) && compras >= p.UmbralSalida(nivel);

        /// <summary>Miembro por debajo del umbral de salida (al cierre del año se propone bajar o salir).</summary>
        public static bool BajoUmbralSalida(NivelClub nivel, decimal compras, ParametrosClub p) =>
            nivel != NivelClub.Ninguno && compras < p.UmbralSalida(nivel);

        /// <summary>No es miembro y compra desde «cerca de Oro» (2.000 €) sin llegar al mínimo de Oro.</summary>
        public static bool CercaDeOro(NivelClub nivel, decimal compras, ParametrosClub p) =>
            nivel == NivelClub.Ninguno && compras >= p.CercaDeOro && compras < p.MinimoOro;

        /// <summary>Días que lleva sin liquidar el impagado más antiguo (null sin ninguno).</summary>
        public static int? DiasImpagado(DateTime? masAntiguo, DateTime hoy) =>
            masAntiguo.HasValue ? (int?)Math.Max(0, (hoy.Date - masAntiguo.Value.Date).Days) : null;

        /// <summary>Un impagado sin liquidar desde hace MÁS de los días de suspensión: beneficios suspendidos (estado del momento, no un cambio de nivel).</summary>
        public static bool Suspendido(DateTime? masAntiguo, DateTime hoy, ParametrosClub p) =>
            DiasImpagado(masAntiguo, hoy) > p.DiasSuspension;

        /// <summary>Se avisa al vendedor ANTES de suspender: desde los días de aviso hasta el de la suspensión.</summary>
        public static bool AvisarImpagado(DateTime? masAntiguo, DateTime hoy, ParametrosClub p)
        {
            int? dias = DiasImpagado(masAntiguo, hoy);
            return dias.HasValue && dias.Value >= p.DiasAvisoImpagado && dias.Value <= p.DiasSuspension;
        }

        /// <summary>Lo que le falta para el mínimo (0 si llega).</summary>
        public static decimal Falta(decimal compras, decimal minimo) => Math.Max(0m, Math.Round(minimo - compras, 2, MidpointRounding.AwayFromZero));

        /// <summary>Compras sobre el mínimo, en %, con un decimal (null sin mínimo).</summary>
        public static decimal? Porcentaje(decimal compras, decimal minimo) =>
            minimo <= 0 ? (decimal?)null : Math.Round(compras * 100m / minimo, 1, MidpointRounding.AwayFromZero);

        /// <summary>Lo que le falta en % del mínimo (0 si llega).</summary>
        public static decimal PorcentajeFalta(decimal compras, decimal minimo) =>
            minimo <= 0 ? 0m : Math.Round(Falta(compras, minimo) * 100m / minimo, 1, MidpointRounding.AwayFromZero);

        public static NivelClub Siguiente(NivelClub nivel) => nivel == NivelClub.Ninguno ? NivelClub.Oro : NivelClub.Platino;

        public static string Texto(NivelClub nivel) => nivel == NivelClub.Ninguno ? null : nivel.ToString();

        public static NivelClub Leer(string texto) =>
            string.Equals(texto?.Trim(), "Platino", StringComparison.OrdinalIgnoreCase) ? NivelClub.Platino
            : string.Equals(texto?.Trim(), "Oro", StringComparison.OrdinalIgnoreCase) ? NivelClub.Oro : NivelClub.Ninguno;
    }

    /// <summary>NestoAPI#918: el club está en vigor (interruptor encendido y desde la fecha de entrada en vigor). Pura.</summary>
    public static class ReglaVigenciaClub
    {
        public const string MOTIVO_APAGADO = "El club Oro y Platino está apagado (ParametrosUsuario «(defecto)» Club.Activo distinto de «1»).";

        public static bool Vigente(ParametrosClub p, DateTime hoy) => p != null && p.Activo && hoy.Date >= p.FechaVigor.Date;

        public static string MotivoNoVigente(ParametrosClub p, DateTime hoy) =>
            p == null || !p.Activo ? MOTIVO_APAGADO
            : hoy.Date < p.FechaVigor.Date ? $"El club Oro y Platino entra en vigor el {p.FechaVigor:dd/MM/yyyy}." : null;
    }

    /// <summary>
    /// NestoAPI#918: qué se propone a una clienta en una revisión. NINGÚN cambio es automático: esto solo PROPONE. Pura.
    /// <list type="bullet">
    /// <item>Con <see cref="ParametrosClub.ImpagadosSalida"/> o más impagados en los meses del parámetro: miembro → salida (en cualquier
    /// revisión); no miembro → nada.</item>
    /// <item>No miembro que llega a un mínimo → alta (Oro o Platino).</item>
    /// <item>Miembro que llega al mínimo de un nivel mayor → subida (en cualquier revisión).</item>
    /// <item>Solo en el cierre del año (revisión de enero), y solo a los miembros que ya lo eran antes del año que se cierra (los de la lista
    /// inicial cuentan desde la entrada en vigor): por debajo del umbral de salida, Platino → Oro si llega al umbral de Oro; si no, salida.</item>
    /// </list>
    /// </summary>
    public static class ReglaPropuestasClub
    {
        public static PropuestaClub Proponer(FotoClientaClub c, MiembroClub miembro, string revision, DateTime fechaRevision, ParametrosClub p)
        {
            if (c == null || p == null)
            {
                return null;
            }
            NivelClub actual = miembro?.Nivel ?? NivelClub.Ninguno;
            NivelClub porCompras = ReglaNivelClub.PorCompras(c.Compras12Meses, p);

            if (c.Impagados >= p.ImpagadosSalida)
            {
                return actual == NivelClub.Ninguno ? null
                    : Nueva(c, TiposPropuestaClub.SALIDA, CausasPropuestaClub.IMPAGADOS, actual, NivelClub.Ninguno, p.Minimo(actual), revision, fechaRevision);
            }
            if (actual == NivelClub.Ninguno)
            {
                return porCompras == NivelClub.Ninguno ? null
                    : Nueva(c, TiposPropuestaClub.ALTA, CausasPropuestaClub.COMPRAS, actual, porCompras, p.Minimo(porCompras), revision, fechaRevision);
            }
            if (porCompras > actual)
            {
                return Nueva(c, TiposPropuestaClub.SUBIDA, CausasPropuestaClub.COMPRAS, actual, porCompras, p.Minimo(porCompras), revision, fechaRevision);
            }
            if (revision == RevisionesClub.CIERRE_ANIO && SeRevisaAlCierre(miembro, fechaRevision, p)
                && ReglaNivelClub.BajoUmbralSalida(actual, c.Compras12Meses, p))
            {
                bool aOro = actual == NivelClub.Platino && c.Compras12Meses >= p.UmbralSalida(NivelClub.Oro);
                return Nueva(c, aOro ? TiposPropuestaClub.BAJADA : TiposPropuestaClub.SALIDA, CausasPropuestaClub.COMPRAS, actual,
                    aOro ? NivelClub.Oro : NivelClub.Ninguno, p.Minimo(actual), revision, fechaRevision);
            }
            return null;
        }

        /// <summary>
        /// Al cierre del año solo se baja a quien era miembro antes del 1 de enero del año de la revisión; su «desde» nunca es anterior a la
        /// entrada en vigor (la lista inicial aprobada en diciembre no se revisa en el cierre de enero de 2027).
        /// </summary>
        public static bool SeRevisaAlCierre(MiembroClub miembro, DateTime fechaRevision, ParametrosClub p)
        {
            if (miembro == null)
            {
                return false;
            }
            DateTime desde = miembro.Desde.Date < p.FechaVigor.Date ? p.FechaVigor.Date : miembro.Desde.Date;
            return desde < new DateTime(fechaRevision.Year, 1, 1);
        }

        private static PropuestaClub Nueva(FotoClientaClub c, string tipo, string causa, NivelClub actual, NivelClub propuesto, decimal minimo,
            string revision, DateTime fecha) => new PropuestaClub
            {
                Cliente = c.Cliente,
                Nombre = c.Nombre,
                Tipo = tipo,
                Causa = causa,
                NivelActual = actual,
                NivelPropuesto = propuesto,
                Revision = revision,
                Periodo = fecha.ToString("yyyy-MM", CultureInfo.InvariantCulture),
                Compras12Meses = c.Compras12Meses,
                Minimo = minimo,
                Impagados = c.Impagados,
                ImpagadosSinLiquidar = c.ImpagadosSinLiquidar,
                Vendedor = c.Vendedor,
                Aprobador = c.Aprobador ?? AprobadoresClub.CALLE,
                Estado = EstadosPropuestaClub.PENDIENTE,
                Creada = fecha
            };

        /// <summary>Lo que hace una revisión: las propuestas nuevas y las pendientes que dejan de valer.</summary>
        public class PlanRevision
        {
            public List<PropuestaClub> Nuevas { get; set; } = new List<PropuestaClub>();
            public List<PropuestaClub> Caducan { get; set; } = new List<PropuestaClub>();
            /// <summary>Las que ya estaban pendientes igual (no se repiten).</summary>
            public List<PropuestaClub> Siguen { get; set; } = new List<PropuestaClub>();
        }

        /// <summary>
        /// La revisión entera. Una pendiente igual (mismo tipo y nivel propuesto) sigue y no se duplica; una pendiente distinta caduca y entra la
        /// nueva; una pendiente que ya no se propone caduca, SALVO una bajada o salida por compras en una revisión trimestral (esas solo nacen
        /// al cierre del año y esperan al visto bueno).
        /// </summary>
        public static PlanRevision Planificar(IEnumerable<FotoClientaClub> foto, IEnumerable<MiembroClub> miembros, IEnumerable<PropuestaClub> pendientes,
            string revision, DateTime fecha, ParametrosClub p)
        {
            var plan = new PlanRevision();
            var porCliente = (miembros ?? Enumerable.Empty<MiembroClub>()).Where(m => m?.Cliente != null)
                .GroupBy(m => m.Cliente.Trim(), StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var pendientesPorCliente = (pendientes ?? Enumerable.Empty<PropuestaClub>())
                .Where(x => x?.Cliente != null && x.Estado == EstadosPropuestaClub.PENDIENTE)
                .GroupBy(x => x.Cliente.Trim(), StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);
            var vistas = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (FotoClientaClub c in (foto ?? Enumerable.Empty<FotoClientaClub>()).Where(f => f?.Cliente != null))
            {
                string cliente = c.Cliente.Trim();
                if (!vistas.Add(cliente))
                {
                    continue;
                }
                porCliente.TryGetValue(cliente, out MiembroClub miembro);
                PropuestaClub nueva = Proponer(c, miembro, revision, fecha, p);
                pendientesPorCliente.TryGetValue(cliente, out List<PropuestaClub> suyas);
                Resolver(plan, nueva, suyas ?? new List<PropuestaClub>(), revision);
            }
            // Pendientes de clientas que ya no están en la foto (sin compras ni impagados)
            foreach (KeyValuePair<string, List<PropuestaClub>> resto in pendientesPorCliente.Where(x => !vistas.Contains(x.Key)))
            {
                Resolver(plan, null, resto.Value, revision);
            }
            return plan;
        }

        private static void Resolver(PlanRevision plan, PropuestaClub nueva, List<PropuestaClub> pendientes, string revision)
        {
            bool nuevaYaEsta = false;
            foreach (PropuestaClub pendiente in pendientes)
            {
                if (nueva != null && pendiente.Tipo == nueva.Tipo && pendiente.NivelPropuesto == nueva.NivelPropuesto)
                {
                    plan.Siguen.Add(pendiente);
                    nuevaYaEsta = true;
                }
                else if (nueva == null && revision == RevisionesClub.TRIMESTRAL && pendiente.Causa == CausasPropuestaClub.COMPRAS
                    && (pendiente.Tipo == TiposPropuestaClub.BAJADA || pendiente.Tipo == TiposPropuestaClub.SALIDA))
                {
                    plan.Siguen.Add(pendiente);
                }
                else
                {
                    plan.Caducan.Add(pendiente);
                }
            }
            if (nueva != null && !nuevaYaEsta)
            {
                plan.Nuevas.Add(nueva);
            }
        }
    }

    /// <summary>
    /// NestoAPI#918: tope de excepciones (clientas por debajo del mínimo aprobadas con motivo): como mucho el <see cref="ParametrosClub.TopeExcepciones"/>
    /// % de los miembros de cada nivel, contando a la nueva en los dos lados. Con 21 miembros de Oro (la nueva incluida) y el 10 %, caben 2. Pura.
    /// </summary>
    public static class ReglaExcepcionesClub
    {
        public static int Tope(int miembrosConLaNueva, decimal porcentaje) =>
            (int)Math.Floor(Math.Max(0, miembrosConLaNueva) * porcentaje / 100m);

        public static bool Cabe(int miembrosConLaNueva, int excepcionesConLaNueva, decimal porcentaje) =>
            excepcionesConLaNueva <= Tope(miembrosConLaNueva, porcentaje);

        public static string MensajeTope(NivelClub nivel, int miembrosConLaNueva, int excepcionesConLaNueva, decimal porcentaje) =>
            $"No se puede: el nivel {nivel} tendría {excepcionesConLaNueva} {(excepcionesConLaNueva == 1 ? "excepción" : "excepciones")} entre " +
            $"{miembrosConLaNueva} miembros y el tope es el {porcentaje.ToString("0.##", CultureInfo.GetCultureInfo("es-ES"))} % " +
            $"({Tope(miembrosConLaNueva, porcentaje)}).";
    }

    /// <summary>NestoAPI#918: cuándo hace sola la revisión el job nocturno. Pura.</summary>
    public static class ReglaRevisionAutomaticaClub
    {
        public static readonly int[] MESES_REVISION = { 1, 4, 7, 10 };

        /// <summary>«Revisión 2027-04».</summary>
        public static string Clave(DateTime fecha) => "Revisión " + fecha.ToString("yyyy-MM", CultureInfo.InvariantCulture);

        /// <summary>
        /// El tipo de revisión que toca hoy, o null: en enero, abril, julio y octubre, una vez (la primera noche del mes en que el club está
        /// vigente y aún no se ha hecho; <paramref name="yaHecha"/>). Enero es el cierre del año.
        /// </summary>
        public static string Toca(DateTime hoy, ParametrosClub p, bool yaHecha)
        {
            if (yaHecha || !ReglaVigenciaClub.Vigente(p, hoy) || !MESES_REVISION.Contains(hoy.Month))
            {
                return null;
            }
            return hoy.Month == 1 ? RevisionesClub.CIERRE_ANIO : RevisionesClub.TRIMESTRAL;
        }
    }
}
