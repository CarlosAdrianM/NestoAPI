using Hangfire;
using NestoAPI.Infraestructure.Clientes;
using NestoAPI.Models;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;

namespace NestoAPI.Infraestructure.Club
{
    /// <summary>
    /// NestoAPI#918: EL ÚNICO PUNTO DE CONSULTA del club para el resto de cortes (portes, eventos, cursos, apps). Barato (caché) y nunca lanza:
    /// si faltan las tablas o algo falla, «no es miembro». Con el interruptor apagado o antes de la entrada en vigor, nadie es miembro.
    /// </summary>
    public interface IServicioClub
    {
        NivelVigenteClub NivelVigente(string empresa, string cliente);
    }

    /// <summary>Textos de usted para pantallas y avisos.</summary>
    public static class TextosClub
    {
        private static readonly CultureInfo ES = CultureInfo.GetCultureInfo("es-ES");

        public static string Euros(decimal importe) => importe.ToString("N2", ES) + " €";

        public static string Propuesta(PropuestaClub p)
        {
            if (p == null)
            {
                return null;
            }
            string cifras = $"{Euros(p.Compras12Meses)} en 12 meses (mínimo {Euros(p.Minimo)})";
            if (p.Causa == CausasPropuestaClub.IMPAGADOS)
            {
                return $"Salir del club: {p.Impagados} impagados en los últimos meses; {cifras}.";
            }
            switch (p.Tipo)
            {
                case TiposPropuestaClub.ALTA: return $"Entrar en {p.NivelPropuesto}: {cifras}.";
                case TiposPropuestaClub.SUBIDA: return $"Subir de {p.NivelActual} a {p.NivelPropuesto}: {cifras}.";
                case TiposPropuestaClub.BAJADA: return $"Bajar de {p.NivelActual} a {p.NivelPropuesto}: {cifras}.";
                case TiposPropuestaClub.SALIDA: return $"Salir del club ({p.NivelActual}): {cifras}.";
                default: return cifras;
            }
        }
    }

    public class ServicioClub : IServicioClub, IFuenteMiClub
    {
        public const string PREFIJO = "[Club Oro y Platino #918]";
        public const string USUARIO_JOB = "Club Oro y Platino (job)";
        public const string MENSAJE_SIN_TABLAS = "Faltan las tablas del club (Scripts/Issue918_ClubOroPlatino.sql).";
        public const string MENSAJE_SIN_FOTO = "Todavía no hay ningún cálculo del club: lance POST api/Club/Foto/Calcular.";
        public const string TABLA_RASTRO_REVISION = "ClubRevision";
        /// <summary>Una revisión necesita una foto de como mucho estos días.</summary>
        public const int DIAS_FOTO_VALIDA = 3;
        public const int FOTOS_QUE_SE_GUARDAN = 14;
        public static readonly TimeSpan DURACION_CACHE = TimeSpan.FromMinutes(5);
        public static readonly TimeSpan DURACION_CACHE_IMPAGADOS = TimeSpan.FromMinutes(10);

        private sealed class EstadoClub
        {
            public ParametrosClub Parametros { get; set; } = new ParametrosClub();
            public Dictionary<string, MiembroClub> Miembros { get; set; } = new Dictionary<string, MiembroClub>(StringComparer.OrdinalIgnoreCase);
            public FotoClub Foto { get; set; }
            public Dictionary<string, FotoClientaClub> PorTitular { get; set; } = new Dictionary<string, FotoClientaClub>(StringComparer.OrdinalIgnoreCase);
            public Dictionary<string, string> TitularDeFicha { get; set; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            public bool HayTablas { get; set; }
            public DateTime Caduca { get; set; }
        }

        private static readonly object candado = new object();
        private static readonly Dictionary<string, EstadoClub> estados = new Dictionary<string, EstadoClub>(StringComparer.OrdinalIgnoreCase);
        private static readonly ConcurrentDictionary<string, (DateTime? MasAntiguo, DateTime Caduca)> impagados =
            new ConcurrentDictionary<string, (DateTime?, DateTime)>(StringComparer.OrdinalIgnoreCase);
        private static DateTime ultimoErrorAvisado = DateTime.MinValue;

        private readonly Func<IRepositorioClub> repositorio;
        private readonly Func<string, IReadOnlyDictionary<string, string>> leerEnlaces;
        private readonly Func<DateTime> ahora;
        private readonly Action<Exception> registrarError;

        public ServicioClub(Func<IRepositorioClub> repositorio = null, Func<string, IReadOnlyDictionary<string, string>> leerEnlaces = null,
            Func<DateTime> ahora = null, Action<Exception> registrarError = null)
        {
            this.repositorio = repositorio ?? (() => RepositorioClubSql.DesdeConfiguracion());
            this.leerEnlaces = leerEnlaces ?? LeerEnlacesDeLaBd;
            this.ahora = ahora ?? AhoraMadrid;
            this.registrarError = registrarError ?? (ex => ElmahHelper.Log(ex));
        }

        internal static DateTime AhoraMadrid() => TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, Startup.ZonaHorariaPeninsular());

        private static IReadOnlyDictionary<string, string> LeerEnlacesDeLaBd(string empresa)
        {
            var anteriores = new RepositorioClientesAnterioresSql();
            return anteriores.TablaExiste()
                ? ReglaClientesEquivalentes.Diccionario(anteriores.LeerEnlaces(empresa).GetAwaiter().GetResult())
                : new Dictionary<string, string>();
        }

        /// <summary>Tras cualquier cambio (y en los tests): la siguiente consulta vuelve a la BD.</summary>
        public static void Invalidar()
        {
            lock (candado)
            {
                estados.Clear();
            }
            impagados.Clear();
        }

        private static string Empresa(string empresa) => string.IsNullOrWhiteSpace(empresa) ? Constantes.Empresas.EMPRESA_POR_DEFECTO : empresa.Trim();

        private void Registrar(string que, Exception ex, bool siempre = false)
        {
            try
            {
                DateTime momento = DateTime.UtcNow;
                if (siempre || momento - ultimoErrorAvisado > TimeSpan.FromMinutes(10))
                {
                    ultimoErrorAvisado = momento;
                    registrarError(new Exception($"{PREFIJO} {que}: {ex?.Message}", ex));
                }
            }
            catch
            {
                // nunca romper
            }
        }

        /// <summary>Parámetros, miembros y la última foto, con caché de 5 minutos. Nunca lanza: si falla, el club apagado.</summary>
        private EstadoClub Estado(string empresa)
        {
            DateTime momento = DateTime.UtcNow;
            lock (candado)
            {
                if (estados.TryGetValue(empresa, out EstadoClub guardado) && momento < guardado.Caduca)
                {
                    return guardado;
                }
            }
            var estado = new EstadoClub { Caduca = momento + DURACION_CACHE };
            try
            {
                IRepositorioClub repo = repositorio();
                estado.Parametros = ParametrosClub.Desde(repo.LeerParametros(empresa));
                estado.HayTablas = repo.ExistenTablas();
                if (estado.HayTablas)
                {
                    foreach (MiembroClub m in repo.LeerMiembros(empresa) ?? new List<MiembroClub>())
                    {
                        estado.Miembros[m.Cliente.Trim()] = m;
                    }
                    estado.Foto = repo.LeerUltimaFoto(empresa);
                    foreach (FotoClientaClub f in estado.Foto?.Filas ?? new List<FotoClientaClub>())
                    {
                        estado.PorTitular[f.Cliente.Trim()] = f;
                        foreach (string ficha in f.Fichas ?? new List<string>())
                        {
                            estado.TitularDeFicha[ficha.Trim()] = f.Cliente.Trim();
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Registrar("No se ha podido leer el club (se trata como apagado)", ex);
                estado = new EstadoClub { Caduca = momento + TimeSpan.FromMinutes(1) };
            }
            lock (candado)
            {
                estados[empresa] = estado;
            }
            return estado;
        }

        public ParametrosClub Parametros(string empresa) => Estado(Empresa(empresa)).Parametros;

        private static string Titular(EstadoClub e, string cliente)
        {
            string ficha = cliente?.Trim();
            if (string.IsNullOrEmpty(ficha))
            {
                return null;
            }
            return e.TitularDeFicha.TryGetValue(ficha, out string titular) ? titular : ficha;
        }

        /// <summary>
        /// La titular de una ficha según la caché del club (la última foto; si no sale, la propia ficha). Sin mirar si el club está en vigor:
        /// para buscar en el registro de beneficios. Nunca lanza.
        /// </summary>
        public string TitularDe(string empresa, string cliente)
        {
            try
            {
                return Titular(Estado(Empresa(empresa)), cliente);
            }
            catch (Exception ex)
            {
                Registrar("No se ha podido leer la titular de una ficha (se usa la propia ficha)", ex);
                return cliente?.Trim();
            }
        }

        public NivelVigenteClub NivelVigente(string empresa, string cliente)
        {
            try
            {
                string emp = Empresa(empresa);
                DateTime hoy = ahora().Date;
                EstadoClub e = Estado(emp);
                if (!ReglaVigenciaClub.Vigente(e.Parametros, hoy))
                {
                    return NivelVigenteClub.Sin(ReglaVigenciaClub.MotivoNoVigente(e.Parametros, hoy));
                }
                string titular = Titular(e, cliente);
                if (titular == null || !e.Miembros.TryGetValue(titular, out MiembroClub miembro))
                {
                    NivelVigenteClub sin = NivelVigenteClub.Sin("No es miembro del club Oro y Platino.");
                    // Sin tablas no hay miembros: no es «no es miembro de verdad», es «no se sabe»
                    sin.Sabido = e.HayTablas && titular != null;
                    return sin;
                }
                DateTime? masAntiguo = ImpagadoSinLiquidar(emp, titular, e, cliente);
                bool suspendido = ReglaNivelClub.Suspendido(masAntiguo, hoy, e.Parametros);
                return new NivelVigenteClub
                {
                    Nivel = miembro.Nivel,
                    Suspendido = suspendido,
                    Titular = titular,
                    Sabido = true,
                    ImpagadoSinLiquidarDesde = masAntiguo,
                    Motivo = suspendido
                        ? $"Miembro {miembro.Nivel} con los beneficios suspendidos: tiene un impagado sin liquidar desde el {masAntiguo.Value:dd/MM/yyyy} (más de {e.Parametros.DiasSuspension} días)."
                        : $"Miembro {miembro.Nivel}."
                };
            }
            catch (Exception ex)
            {
                Registrar("No se ha podido calcular el nivel vigente (se trata como no miembro)", ex);
                return NivelVigenteClub.Sin("No se ha podido leer el club: se trata como no miembro.");
            }
        }

        /// <summary>«Al momento»: el impagado sin liquidar más antiguo de TODAS las fichas de la clienta, con caché de 10 minutos.</summary>
        private DateTime? ImpagadoSinLiquidar(string empresa, string titular, EstadoClub e, string cliente)
        {
            string clave = empresa + "|" + titular;
            DateTime momento = DateTime.UtcNow;
            if (impagados.TryGetValue(clave, out var guardado) && momento < guardado.Caduca)
            {
                return guardado.MasAntiguo;
            }
            var fichas = new List<string> { titular, cliente?.Trim() };
            if (e.PorTitular.TryGetValue(titular, out FotoClientaClub fila))
            {
                fichas.AddRange(fila.Fichas ?? new List<string>());
            }
            DateTime? masAntiguo = repositorio().LeerImpagadoSinLiquidar(empresa, fichas, new DateTime(2000, 1, 1));
            impagados[clave] = (masAntiguo, momento + DURACION_CACHE_IMPAGADOS);
            return masAntiguo;
        }

        // ------------------------------------------------------------------------------------------------ CÁLCULO NOCTURNO

        /// <summary>
        /// LA FOTO: compras de 12 meses sin aparatos e impagados (la consulta pesada, solo de noche o a petición de Dirección/Informática fuera
        /// de horario), agrupadas por clienta con sus fichas equivalentes, y guardadas en dbo.ClubFotos/ClubFotosClientas.
        /// </summary>
        public ResultadoFotoClubDTO CalcularFoto(string empresa, string usuario)
        {
            string emp = Empresa(empresa);
            DateTime momento = ahora();
            var reloj = Stopwatch.StartNew();
            IRepositorioClub repo = repositorio();
            if (!repo.ExistenTablas())
            {
                return new ResultadoFotoClubDTO { Fecha = momento, Mensaje = MENSAJE_SIN_TABLAS };
            }
            ParametrosClub p = ParametrosClub.Desde(repo.LeerParametros(emp));
            (DateTime desde, DateTime hasta) = ReglaPeriodoClub.Compras(momento);
            List<CifraFichaClub> cifras = repo.LeerCifras(emp, desde, hasta.AddMonths(-p.MesesImpagados), hasta);
            List<MiembroClub> miembros = repo.LeerMiembros(emp);
            IReadOnlyDictionary<string, string> enlaces;
            try
            {
                enlaces = leerEnlaces(emp);
            }
            catch (Exception ex)
            {
                Registrar("No se han podido leer las fichas equivalentes: se calcula cada ficha por separado", ex, siempre: true);
                enlaces = new Dictionary<string, string>();
            }
            List<FotoClientaClub> filas = ReglaAgrupacionClub.Agrupar(cifras, enlaces, miembros.Select(m => m.Cliente).ToList());
            var foto = new FotoClub { Empresa = emp, Fecha = momento, Desde = desde, Hasta = hasta, Filas = filas };
            foto.Id = repo.GuardarFoto(foto, usuario, FOTOS_QUE_SE_GUARDAN);
            Invalidar();
            reloj.Stop();
            return new ResultadoFotoClubDTO
            {
                FotoId = foto.Id,
                Fecha = momento,
                Desde = desde,
                Hasta = hasta,
                Clientas = filas.Count,
                AlcanzanPlatino = filas.Count(f => ReglaNivelClub.PorCompras(f.Compras12Meses, p) == NivelClub.Platino),
                AlcanzanOro = filas.Count(f => ReglaNivelClub.PorCompras(f.Compras12Meses, p) == NivelClub.Oro),
                CercaDeOro = filas.Count(f => ReglaNivelClub.CercaDeOro(NivelClub.Ninguno, f.Compras12Meses, p)),
                Miembros = miembros.Count,
                Segundos = Math.Round(reloj.Elapsed.TotalSeconds, 1),
                Mensaje = $"Foto del club calculada: {filas.Count} clientas con compras o impagados del {desde:dd/MM/yyyy} al {hasta.AddDays(-1):dd/MM/yyyy}."
            };
        }

        /// <summary>
        /// La revisión: propone (no cambia nada del registro) a partir de la última foto. <paramref name="ensayo"/> = true no escribe.
        /// </summary>
        public ResultadoRevisionClubDTO Revisar(string empresa, string revision, string usuario, bool ensayo)
        {
            string emp = Empresa(empresa);
            DateTime momento = ahora();
            string tipo = RevisionesClub.Normalizar(revision);
            if (tipo == null)
            {
                return new ResultadoRevisionClubDTO { Http = 400, Mensaje = $"La revisión tiene que ser {RevisionesClub.TRIMESTRAL} o {RevisionesClub.CIERRE_ANIO}." };
            }
            IRepositorioClub repo = repositorio();
            if (!repo.ExistenTablas())
            {
                return new ResultadoRevisionClubDTO { Http = 503, Mensaje = MENSAJE_SIN_TABLAS };
            }
            FotoClub foto = repo.LeerUltimaFoto(emp);
            if (foto == null)
            {
                return new ResultadoRevisionClubDTO { Http = 409, Mensaje = MENSAJE_SIN_FOTO };
            }
            if (foto.Fecha.Date < momento.Date.AddDays(-DIAS_FOTO_VALIDA))
            {
                return new ResultadoRevisionClubDTO
                {
                    Http = 409,
                    FotoFecha = foto.Fecha,
                    Mensaje = $"La última foto del club es del {foto.Fecha:dd/MM/yyyy}: vuelva a calcularla antes de revisar (POST api/Club/Foto/Calcular)."
                };
            }
            ParametrosClub p = ParametrosClub.Desde(repo.LeerParametros(emp));
            ReglaPropuestasClub.PlanRevision plan = ReglaPropuestasClub.Planificar(foto.Filas, repo.LeerMiembros(emp),
                repo.LeerPropuestas(emp, EstadosPropuestaClub.PENDIENTE, null), tipo, momento, p);
            if (!ensayo)
            {
                repo.GuardarRevision(emp, plan, foto.Id, ReglaRevisionAutomaticaClub.Clave(momento), usuario);
                Invalidar();
            }
            return new ResultadoRevisionClubDTO
            {
                Ensayo = ensayo,
                Revision = tipo,
                Periodo = momento.ToString("yyyy-MM", CultureInfo.InvariantCulture),
                FotoFecha = foto.Fecha,
                Nuevas = plan.Nuevas.Select(PropuestaClubDTO.De).ToList(),
                Caducan = plan.Caducan.Select(PropuestaClubDTO.De).ToList(),
                Siguen = plan.Siguen.Count,
                Mensaje = (ensayo ? "Ensayo: no se ha guardado nada. " : string.Empty) +
                    $"{plan.Nuevas.Count} propuestas nuevas, {plan.Caducan.Count} que caducan y {plan.Siguen.Count} que siguen pendientes. Ningún nivel cambia sin el visto bueno."
            };
        }

        /// <summary>
        /// El job de la noche: con el club APAGADO no hace nada (ni la consulta pesada). Encendido: la foto y, si toca (primera noche de enero,
        /// abril, julio u octubre con el club en vigor), la revisión.
        /// </summary>
        public ResultadoFotoClubDTO ProcesarNoche(string empresa)
        {
            string emp = Empresa(empresa);
            IRepositorioClub repo = repositorio();
            ParametrosClub p = ParametrosClub.Desde(repo.LeerParametros(emp));
            if (!p.Activo)
            {
                return new ResultadoFotoClubDTO { Fecha = ahora(), Mensaje = ReglaVigenciaClub.MOTIVO_APAGADO };
            }
            ResultadoFotoClubDTO resultado = CalcularFoto(emp, USUARIO_JOB);
            if (resultado.FotoId == 0)
            {
                Registrar(resultado.Mensaje, null, siempre: true);
                return resultado;
            }
            DateTime momento = ahora();
            string toca = ReglaRevisionAutomaticaClub.Toca(momento, p,
                repo.HayRastro(TABLA_RASTRO_REVISION, ReglaRevisionAutomaticaClub.Clave(momento)));
            if (toca != null)
            {
                ResultadoRevisionClubDTO revision = Revisar(emp, toca, USUARIO_JOB, ensayo: false);
                resultado.Revision = revision.Mensaje;
            }
            return resultado;
        }

        // ------------------------------------------------------------------------------------------------ LISTADOS

        /// <summary>
        /// Los miembros con sus cifras (de la última foto). <paramref name="visible"/> filtra por vendedor de la clienta (null = todas) y
        /// <paramref name="aprobador"/> por quien aprueba.
        /// </summary>
        public ListadoMiembrosClubDTO Miembros(string empresa, Func<string, bool> visible, string aprobador)
        {
            string emp = Empresa(empresa);
            EstadoClub e = Estado(emp);
            DateTime hoy = ahora().Date;
            string grupo = AprobadoresClub.Normalizar(aprobador);
            var listado = new ListadoMiembrosClubDTO
            {
                Empresa = emp,
                FotoFecha = e.Foto?.Fecha,
                Vigente = ReglaVigenciaClub.Vigente(e.Parametros, hoy),
                MotivoNoVigente = ReglaVigenciaClub.MotivoNoVigente(e.Parametros, hoy),
                VigenteDesde = e.Parametros.FechaVigor.Date,
                MinimoPlatino = e.Parametros.MinimoPlatino,
                MinimoOro = e.Parametros.MinimoOro,
                Platino = e.Miembros.Values.Count(m => m.Nivel == NivelClub.Platino),
                Oro = e.Miembros.Values.Count(m => m.Nivel == NivelClub.Oro),
                ExcepcionesPlatino = e.Miembros.Values.Count(m => m.Nivel == NivelClub.Platino && m.Excepcion),
                ExcepcionesOro = e.Miembros.Values.Count(m => m.Nivel == NivelClub.Oro && m.Excepcion),
                Aviso = !e.HayTablas ? MENSAJE_SIN_TABLAS : e.Foto == null ? MENSAJE_SIN_FOTO : null
            };
            foreach (MiembroClub m in e.Miembros.Values.OrderByDescending(m => m.Nivel).ThenBy(m => ReglaTitularClub.Clave(m.Cliente)))
            {
                e.PorTitular.TryGetValue(m.Cliente.Trim(), out FotoClientaClub fila);
                MiembroClubDTO dto = Miembro(m, fila, e.Parametros, hoy);
                if ((visible == null || visible(dto.Vendedor)) && (grupo == null || dto.Aprobador == grupo))
                {
                    listado.Miembros.Add(dto);
                }
            }
            return listado;
        }

        internal static MiembroClubDTO Miembro(MiembroClub m, FotoClientaClub fila, ParametrosClub p, DateTime hoy)
        {
            decimal compras = fila?.Compras12Meses ?? 0m;
            decimal minimo = p.Minimo(m.Nivel);
            var dto = new MiembroClubDTO
            {
                Nivel = m.Nivel.ToString(),
                Desde = m.Desde,
                AprobadoPor = m.AprobadoPor,
                Excepcion = m.Excepcion,
                MotivoExcepcion = m.MotivoExcepcion,
                Minimo = minimo,
                Porcentaje = ReglaNivelClub.Porcentaje(compras, minimo),
                Falta = ReglaNivelClub.Falta(compras, minimo),
                PorcentajeFalta = ReglaNivelClub.PorcentajeFalta(compras, minimo),
                UmbralSalida = p.UmbralSalida(m.Nivel),
                ZonaAviso = ReglaNivelClub.EnZonaAviso(m.Nivel, compras, p),
                BajoUmbralSalida = ReglaNivelClub.BajoUmbralSalida(m.Nivel, compras, p),
                Suspendido = ReglaNivelClub.Suspendido(fila?.ImpagadoMasAntiguo, hoy, p),
                SiguienteNivel = m.Nivel == NivelClub.Platino ? null : NivelClub.Platino.ToString(),
                FaltaParaSubir = m.Nivel == NivelClub.Platino ? (decimal?)null : ReglaNivelClub.Falta(compras, p.MinimoPlatino),
                SinFoto = fila == null
            };
            Rellenar(dto, fila, m.Cliente, hoy);
            return dto;
        }

        private static void Rellenar(ClientaClubDTO dto, FotoClientaClub fila, string cliente, DateTime hoy)
        {
            dto.Cliente = cliente?.Trim();
            dto.Fichas = fila?.Fichas ?? new List<string> { cliente?.Trim() };
            dto.Nombre = fila?.Nombre;
            dto.Vendedor = fila?.Vendedor;
            dto.NombreVendedor = fila?.NombreVendedor;
            dto.Aprobador = fila?.Aprobador ?? AprobadoresClub.CALLE;
            dto.Compras12Meses = fila?.Compras12Meses ?? 0m;
            dto.Impagados = fila?.Impagados ?? 0;
            dto.ImpagadosSinLiquidar = fila?.ImpagadosSinLiquidar ?? 0;
            dto.DiasImpagado = ReglaNivelClub.DiasImpagado(fila?.ImpagadoMasAntiguo, hoy);
        }

        /// <summary>
        /// Las propuestas pendientes, las candidatas que ya llegan y las «cerca de Oro», con los mismos filtros que los miembros. Con
        /// <paramref name="usuario"/> (14/12/26), cada propuesta lleva PuedeAprobarla por <see cref="ReglaPermisosClub.PuedeAprobar"/> con los
        /// parámetros de la caché (sin consultas por fila); el nombre del vendedor sale de la foto si es el mismo vendedor.
        /// </summary>
        public ListadoPropuestasClubDTO Propuestas(string empresa, Func<string, bool> visible, string aprobador, string usuario = null, bool esDireccion = false)
        {
            string emp = Empresa(empresa);
            EstadoClub e = Estado(emp);
            DateTime hoy = ahora().Date;
            string grupo = AprobadoresClub.Normalizar(aprobador);
            var listado = new ListadoPropuestasClubDTO
            {
                Empresa = emp,
                FotoFecha = e.Foto?.Fecha,
                Vigente = ReglaVigenciaClub.Vigente(e.Parametros, hoy),
                MotivoNoVigente = ReglaVigenciaClub.MotivoNoVigente(e.Parametros, hoy),
                VigenteDesde = e.Parametros.FechaVigor.Date,
                Aviso = !e.HayTablas ? MENSAJE_SIN_TABLAS : e.Foto == null ? MENSAJE_SIN_FOTO : null
            };
            if (!e.HayTablas)
            {
                return listado;
            }
            List<PropuestaClub> pendientes = repositorio().LeerPropuestas(emp, EstadosPropuestaClub.PENDIENTE, null) ?? new List<PropuestaClub>();
            var conPropuesta = new HashSet<string>(pendientes.Select(x => x.Cliente?.Trim()).Where(x => x != null), StringComparer.OrdinalIgnoreCase);
            listado.Pendientes = pendientes
                .Where(x => (visible == null || visible(x.Vendedor)) && (grupo == null || x.Aprobador == grupo))
                .Select(x =>
                {
                    PropuestaClubDTO dto = PropuestaClubDTO.De(x);
                    dto.PuedeAprobarla = ReglaPermisosClub.PuedeAprobar(usuario, esDireccion, x.Aprobador, e.Parametros);
                    if (e.PorTitular.TryGetValue(x.Cliente?.Trim() ?? string.Empty, out FotoClientaClub fila)
                        && string.Equals(fila.Vendedor?.Trim(), x.Vendedor?.Trim(), StringComparison.OrdinalIgnoreCase))
                    {
                        dto.NombreVendedor = fila.NombreVendedor;
                    }
                    return dto;
                }).ToList();
            foreach (FotoClientaClub f in (e.Foto?.Filas ?? new List<FotoClientaClub>()).OrderByDescending(f => f.Compras12Meses))
            {
                if (e.Miembros.ContainsKey(f.Cliente) || (visible != null && !visible(f.Vendedor)) || (grupo != null && f.Aprobador != grupo))
                {
                    continue;
                }
                NivelClub alcanza = ReglaNivelClub.PorCompras(f.Compras12Meses, e.Parametros);
                bool cerca = ReglaNivelClub.CercaDeOro(NivelClub.Ninguno, f.Compras12Meses, e.Parametros);
                if (alcanza == NivelClub.Ninguno && !cerca)
                {
                    continue;
                }
                NivelClub objetivo = alcanza == NivelClub.Ninguno ? NivelClub.Oro : alcanza;
                var dto = new CandidataClubDTO
                {
                    NivelQueAlcanza = ReglaNivelClub.Texto(alcanza),
                    Minimo = e.Parametros.Minimo(objetivo),
                    Porcentaje = ReglaNivelClub.Porcentaje(f.Compras12Meses, e.Parametros.Minimo(objetivo)),
                    Falta = ReglaNivelClub.Falta(f.Compras12Meses, e.Parametros.Minimo(objetivo)),
                    CercaDeOro = cerca,
                    TienePropuesta = conPropuesta.Contains(f.Cliente)
                };
                Rellenar(dto, f, f.Cliente, hoy);
                (cerca ? listado.CercaDeOro : listado.Candidatas).Add(dto);
            }
            return listado;
        }

        // ------------------------------------------------------------------------------------------------ PANTALLA DE NESTO (14/12/26)

        /// <summary>
        /// Población de las clientas y nombre del vendedor que falte, en UNA lectura por llamada (nunca por fila). Nunca lanza: si falla, el
        /// listado sale igual sin población (ELMAH como mucho cada 10 minutos).
        /// </summary>
        public void CompletarDatos(string empresa, IEnumerable<ClientaClubDTO> clientas, IEnumerable<PropuestaClubDTO> propuestas)
        {
            List<ClientaClubDTO> c = (clientas ?? Enumerable.Empty<ClientaClubDTO>()).Where(x => x != null).ToList();
            List<PropuestaClubDTO> p = (propuestas ?? Enumerable.Empty<PropuestaClubDTO>()).Where(x => x != null).ToList();
            List<string> clientes = c.Select(x => x.Cliente).Concat(p.Select(x => x.Cliente)).Where(x => !string.IsNullOrWhiteSpace(x))
                .Select(x => x.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            List<string> vendedores = c.Where(x => string.IsNullOrWhiteSpace(x.NombreVendedor)).Select(x => x.Vendedor)
                .Concat(p.Where(x => string.IsNullOrWhiteSpace(x.NombreVendedor)).Select(x => x.Vendedor))
                .Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (!clientes.Any() && !vendedores.Any())
            {
                return;
            }
            DatosClientasClub datos;
            try
            {
                datos = repositorio().LeerDatosClientas(Empresa(empresa), clientes, vendedores) ?? new DatosClientasClub();
            }
            catch (Exception ex)
            {
                Registrar("No se han podido leer las poblaciones de las clientas (el listado sale sin ellas)", ex);
                return;
            }
            string Poblacion(string cliente) => cliente != null && datos.Poblaciones != null
                && datos.Poblaciones.TryGetValue(cliente.Trim(), out string pob) && !string.IsNullOrWhiteSpace(pob) ? pob.Trim() : null;
            string NombreVendedor(string vendedor) => vendedor != null && datos.NombresVendedor != null
                && datos.NombresVendedor.TryGetValue(vendedor.Trim(), out string nombre) && !string.IsNullOrWhiteSpace(nombre) ? nombre.Trim() : null;
            foreach (ClientaClubDTO x in c)
            {
                x.Poblacion = Poblacion(x.Cliente) ?? x.Poblacion;
                x.NombreVendedor = string.IsNullOrWhiteSpace(x.NombreVendedor) ? NombreVendedor(x.Vendedor) : x.NombreVendedor;
            }
            foreach (PropuestaClubDTO x in p)
            {
                x.Poblacion = Poblacion(x.Cliente) ?? x.Poblacion;
                x.NombreVendedor = string.IsNullOrWhiteSpace(x.NombreVendedor) ? NombreVendedor(x.Vendedor) : x.NombreVendedor;
            }
        }

        public const string MENSAJE_COMPRAS_SIN_PERMISO = "No tiene permiso para ver las compras de esta clienta del club.";

        /// <summary>
        /// LA forma de reunir las fichas de una clienta (el desglose de compras y los materiales de difusión): las de la clienta en la última
        /// foto (titular primero) más la pedida; si no está en la foto, su grupo de equivalentes (<see cref="ReglaClientesEquivalentes"/>) con el
        /// titular de <see cref="ReglaTitularClub"/>. Sin los clientes que nunca son del club. Si los enlaces fallan, solo la ficha pedida.
        /// </summary>
        private (string Titular, List<string> Fichas, FotoClientaClub Fila) FichasDe(EstadoClub e, string emp, string ficha)
        {
            string titular = Titular(e, ficha);
            e.PorTitular.TryGetValue(titular, out FotoClientaClub fila);
            List<string> fichas;
            if (fila != null)
            {
                fichas = new[] { titular }.Concat(fila.Fichas ?? new List<string>()).Concat(new[] { ficha }).ToList();
            }
            else
            {
                List<string> grupo;
                try
                {
                    grupo = ReglaClientesEquivalentes.Grupo(ficha, leerEnlaces(emp) ?? new Dictionary<string, string>())
                        .Where(g => !ReglaExclusionClub.Excluida(g)).ToList();
                }
                catch (Exception ex)
                {
                    Registrar("No se han podido leer las fichas equivalentes de una clienta (solo la ficha pedida)", ex);
                    grupo = new List<string>();
                }
                grupo.Add(ficha);
                titular = ReglaTitularClub.Elegir(grupo, e.Miembros.Keys.ToList()) ?? ficha;
                fichas = new[] { titular }.Concat(grupo).ToList();
            }
            fichas = fichas.Select(f => f?.Trim()).Where(f => !string.IsNullOrEmpty(f)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            return (titular, fichas, fila);
        }

        /// <summary>
        /// 22/12/26 (materiales de difusión): la titular y todas las fichas de una clienta, por <see cref="FichasDe"/> (las mismas que suma el
        /// desglose de compras). Nunca lanza: si algo falla, solo la ficha pedida.
        /// </summary>
        public FichasClientaClub FichasDeLaClienta(string empresa, string cliente)
        {
            string ficha = cliente?.Trim();
            try
            {
                if (string.IsNullOrEmpty(ficha))
                {
                    return new FichasClientaClub();
                }
                string emp = Empresa(empresa);
                (string titular, List<string> fichas, _) = FichasDe(Estado(emp), emp, ficha);
                return new FichasClientaClub { Titular = titular, Fichas = fichas };
            }
            catch (Exception ex)
            {
                Registrar("No se han podido reunir las fichas de una clienta (solo la ficha pedida)", ex);
                return new FichasClientaClub { Titular = ficha, Fichas = new List<string> { ficha } };
            }
        }

        /// <summary>
        /// El desglose de compras de una clienta (GET api/Club/Clientes/{empresa}/{cliente}/Compras): lo que cuenta para el club en los 12
        /// meses (el mismo periodo que la foto de esta noche), por mes y por ficha, los aparatos aparte y los impagados que cuentan, con
        /// LAS MISMAS condiciones que la foto (<see cref="RepositorioClubSql.FILTRO_LINEAS_COMPRAS"/>…). Las fichas: las de la clienta en la
        /// última foto; si no está, su grupo de equivalentes. <paramref name="visible"/> filtra por su vendedor (null = todo). Una consulta
        /// (más la de los enlaces si la clienta no está en la foto). Funciona con el club apagado y sin las tablas del club.
        /// </summary>
        public ComprasClientaClubDTO Compras(string empresa, string cliente, Func<string, bool> visible)
        {
            string emp = Empresa(empresa);
            string ficha = cliente?.Trim();
            if (string.IsNullOrEmpty(ficha))
            {
                return new ComprasClientaClubDTO { Http = 400, Aviso = "Indique el cliente." };
            }
            if (ReglaExclusionClub.Excluida(ficha))
            {
                return new ComprasClientaClubDTO { Http = 400, Empresa = emp, Cliente = ficha, Aviso = $"El cliente {ficha} no puede ser clienta del club (cliente ficticio o interno)." };
            }
            EstadoClub e = Estado(emp);
            DateTime momento = ahora();
            (DateTime desde, DateTime hasta) = ReglaPeriodoClub.Compras(momento);
            DateTime desdeImpagados = hasta.AddMonths(-e.Parametros.MesesImpagados);
            (string titular, List<string> fichas, FotoClientaClub fila) = FichasDe(e, emp, ficha);
            DesgloseComprasClub desglose;
            try
            {
                desglose = repositorio().LeerDesgloseCompras(emp, ficha, fichas, desde, desdeImpagados, hasta) ?? new DesgloseComprasClub();
            }
            catch (Exception ex)
            {
                Registrar("No se ha podido leer el desglose de compras de una clienta", ex, siempre: true);
                return new ComprasClientaClubDTO { Http = 503, Empresa = emp, Cliente = ficha, Aviso = "No se han podido leer las compras de la clienta. Inténtelo de nuevo en unos minutos." };
            }
            if (!desglose.Existe)
            {
                return new ComprasClientaClubDTO { Http = 404, Empresa = emp, Cliente = ficha, Aviso = $"No existe el cliente {ficha}." };
            }
            string vendedor = fila?.Vendedor ?? desglose.Vendedor;
            if (visible != null && !visible(vendedor))
            {
                return new ComprasClientaClubDTO { Http = 403, Empresa = emp, Cliente = ficha, Aviso = MENSAJE_COMPRAS_SIN_PERMISO };
            }
            e.Miembros.TryGetValue(titular, out MiembroClub miembro);
            ComprasClientaClubDTO dto = ReglaDesgloseComprasClub.Construir(desglose, fichas, titular, desde, hasta, e.Parametros, fila, miembro);
            dto.Empresa = emp;
            dto.Cliente = ficha;
            dto.Vigente = ReglaVigenciaClub.Vigente(e.Parametros, momento.Date);
            dto.MotivoNoVigente = ReglaVigenciaClub.MotivoNoVigente(e.Parametros, momento.Date);
            dto.VigenteDesde = e.Parametros.FechaVigor.Date;
            dto.FotoFecha = e.Foto?.Fecha;
            dto.FotoCompras12Meses = e.Foto == null ? (decimal?)null : fila?.Compras12Meses ?? 0m;
            dto.Aviso = !e.HayTablas ? MENSAJE_SIN_TABLAS + " Las compras se calculan igual; sin foto para comparar."
                : e.Foto == null ? MENSAJE_SIN_FOTO : null;
            return dto;
        }

        /// <summary>
        /// Varias propuestas en una llamada (POST api/Club/Propuestas/Aprobar|Rechazar): CADA UNA por el mismo camino que la individual
        /// (<see cref="Aprobar"/> / <see cref="Rechazar"/>: permisos, transacción, tope y rastro); una que falla (o lanza) no impide las demás.
        /// En ensayo cada una se comprueba sola: dos excepciones que caben por separado pueden no caber juntas (el de verdad da 409 a la segunda).
        /// La validación de la petición (ids, tope, motivo) es de <see cref="ReglaLoteClub"/>.
        /// </summary>
        public ResultadoLoteClubDTO ResolverLote(IEnumerable<int> ids, string usuario, string motivo, bool aprobar, bool ensayo, bool esDireccion)
        {
            var resultado = new ResultadoLoteClubDTO { Ensayo = ensayo, Accion = aprobar ? ReglaLoteClub.APROBAR : ReglaLoteClub.RECHAZAR };
            foreach (int id in (ids ?? Enumerable.Empty<int>()).Distinct())
            {
                ResultadoCambioClubDTO uno;
                try
                {
                    uno = aprobar ? Aprobar(id, usuario, ensayo, esDireccion) : Rechazar(id, usuario, motivo, ensayo, esDireccion);
                }
                catch (Exception ex)
                {
                    Registrar($"No se ha podido {(aprobar ? "aprobar" : "rechazar")} la propuesta {id} en un lote", ex, siempre: true);
                    uno = ResultadoCambioClubDTO.Error(500, ResultadoLoteClubDTO.ERROR,
                        $"No se ha podido {(aprobar ? "aprobar" : "rechazar")} la propuesta {id}: {ex.Message}");
                    uno.Ensayo = ensayo;
                }
                resultado.Resultados.Add(new ResultadoLotePropuestaClubDTO
                {
                    Id = id,
                    Hecho = uno.Hecho,
                    Correcto = uno.Http == 200,
                    Http = uno.Http,
                    Codigo = uno.Codigo,
                    Mensaje = uno.Mensaje,
                    Cliente = uno.Cliente,
                    NivelAnterior = uno.NivelAnterior,
                    NivelNuevo = uno.NivelNuevo,
                    Excepcion = uno.Excepcion
                });
            }
            resultado.Total = resultado.Resultados.Count;
            resultado.Correctas = resultado.Resultados.Count(x => x.Correcto);
            resultado.Fallidas = resultado.Total - resultado.Correctas;
            resultado.Mensaje = ReglaLoteClub.Texto(resultado);
            return resultado;
        }

        /// <summary>El nivel de un cliente (cualquiera de sus fichas) para Nesto, NestoApp y la app de clientes. Antes de la vigencia, solo eso.</summary>
        public NivelClienteClubDTO NivelCliente(string empresa, string cliente)
        {
            string emp = Empresa(empresa);
            DateTime hoy = ahora().Date;
            NivelVigenteClub nivel = NivelVigente(emp, cliente);
            EstadoClub e = Estado(emp);
            var dto = new NivelClienteClubDTO
            {
                Empresa = emp,
                Cliente = cliente?.Trim(),
                Vigente = ReglaVigenciaClub.Vigente(e.Parametros, hoy),
                Nivel = ReglaNivelClub.Texto(nivel.Nivel),
                Suspendido = nivel.Suspendido,
                Motivo = nivel.Motivo,
                Titular = nivel.Titular
            };
            if (!dto.Vigente)
            {
                return dto;
            }
            string titular = Titular(e, cliente);
            dto.Titular = titular;
            dto.FotoFecha = e.Foto?.Fecha;
            if (!e.PorTitular.TryGetValue(titular ?? string.Empty, out FotoClientaClub fila))
            {
                fila = new FotoClientaClub { Cliente = titular };
            }
            decimal compras = fila.Compras12Meses;
            dto.Compras12Meses = e.Foto == null ? (decimal?)null : compras;
            dto.Impagados = fila.Impagados;
            dto.ImpagadosSinLiquidar = fila.ImpagadosSinLiquidar;
            if (nivel.Nivel != NivelClub.Ninguno)
            {
                dto.Minimo = e.Parametros.Minimo(nivel.Nivel);
                dto.FaltaParaMantener = ReglaNivelClub.Falta(compras, dto.Minimo.Value);
                dto.PorcentajeFalta = ReglaNivelClub.PorcentajeFalta(compras, dto.Minimo.Value);
                dto.ZonaAviso = ReglaNivelClub.EnZonaAviso(nivel.Nivel, compras, e.Parametros);
            }
            if (nivel.Nivel != NivelClub.Platino)
            {
                NivelClub siguiente = ReglaNivelClub.Siguiente(nivel.Nivel);
                dto.SiguienteNivel = siguiente.ToString();
                dto.FaltaParaSubir = ReglaNivelClub.Falta(compras, e.Parametros.Minimo(siguiente));
            }
            dto.CercaDeOro = ReglaNivelClub.CercaDeOro(nivel.Nivel, compras, e.Parametros);
            dto.FaltaParaOro = nivel.Nivel == NivelClub.Ninguno ? ReglaNivelClub.Falta(compras, e.Parametros.MinimoOro) : (decimal?)null;
            return dto;
        }

        /// <summary>
        /// «Mi club» de la app de clientes (10/12/26): el nivel de <see cref="NivelVigente"/> (EL punto de consulta) más lo que ya está en la
        /// caché del club: titular, todas sus fichas, desde cuándo es miembro, su vendedor y «cerca de Oro» de la última foto. Ninguna
        /// consulta nueva. Nunca lanza: si algo falla, «no se sabe» (Vigente o Sabido a false).
        /// </summary>
        public ClientaMiClub LeerClientaMiClub(string empresa, string cliente)
        {
            string emp = Empresa(empresa);
            try
            {
                DateTime hoy = ahora().Date;
                NivelVigenteClub nivel = NivelVigente(emp, cliente);
                EstadoClub e = Estado(emp);
                var clienta = new ClientaMiClub
                {
                    Empresa = emp,
                    Hoy = hoy,
                    Parametros = e.Parametros,
                    Vigente = ReglaVigenciaClub.Vigente(e.Parametros, hoy),
                    Sabido = nivel.Sabido,
                    Nivel = nivel.Nivel,
                    Suspendido = nivel.Suspendido,
                    ImpagadoSinLiquidarDesde = nivel.ImpagadoSinLiquidarDesde
                };
                string titular = Titular(e, cliente);
                if (!clienta.Vigente || !clienta.Sabido || titular == null)
                {
                    return clienta;
                }
                clienta.Titular = titular;
                e.PorTitular.TryGetValue(titular, out FotoClientaClub fila);
                clienta.Fichas = new[] { titular, cliente?.Trim() }.Concat(fila?.Fichas ?? new List<string>())
                    .Select(f => f?.Trim()).Where(f => !string.IsNullOrEmpty(f)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                if (e.Miembros.TryGetValue(titular, out MiembroClub miembro))
                {
                    clienta.MiembroDesde = miembro.Desde;
                }
                clienta.Vendedor = fila?.Vendedor?.Trim();
                clienta.NombreVendedor = fila?.NombreVendedor?.Trim();
                clienta.Impagados = fila?.Impagados ?? 0;
                clienta.CercaDeOro = fila != null && ReglaNivelClub.CercaDeOro(nivel.Nivel, fila.Compras12Meses, e.Parametros);
                return clienta;
            }
            catch (Exception ex)
            {
                Registrar("No se ha podido leer «Mi club» (se trata como sin club)", ex);
                return new ClientaMiClub { Empresa = emp };
            }
        }

        /// <summary>Los miembros de un vendedor con lo que le falta a cada uno (solo con el club en vigor).</summary>
        public VendedorClubDTO DeVendedor(string empresa, string vendedor)
        {
            string emp = Empresa(empresa);
            DateTime hoy = ahora().Date;
            EstadoClub e = Estado(emp);
            var dto = new VendedorClubDTO
            {
                Empresa = emp,
                Vendedor = vendedor?.Trim(),
                Vigente = ReglaVigenciaClub.Vigente(e.Parametros, hoy),
                Motivo = ReglaVigenciaClub.MotivoNoVigente(e.Parametros, hoy),
                FotoFecha = e.Foto?.Fecha
            };
            if (!dto.Vigente)
            {
                return dto;
            }
            dto.Miembros = MiembrosDeVendedor(e, vendedor, hoy);
            return dto;
        }

        private static List<MiembroVendedorClubDTO> MiembrosDeVendedor(EstadoClub e, string vendedor, DateTime hoy) =>
            e.Miembros.Values
                .Select(m => Miembro(m, e.PorTitular.TryGetValue(m.Cliente.Trim(), out FotoClientaClub f) ? f : null, e.Parametros, hoy))
                .Where(m => string.Equals(m.Vendedor, vendedor?.Trim(), StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(m => m.PorcentajeFalta).ThenBy(m => m.Cliente)
                .Select(m => new MiembroVendedorClubDTO
                {
                    Cliente = m.Cliente,
                    Nombre = m.Nombre,
                    Nivel = m.Nivel,
                    Compras12Meses = m.Compras12Meses,
                    Minimo = m.Minimo,
                    Falta = m.Falta,
                    PorcentajeFalta = m.PorcentajeFalta,
                    ZonaAviso = m.ZonaAviso,
                    BajoUmbralSalida = m.BajoUmbralSalida,
                    Suspendido = m.Suspendido,
                    DiasImpagado = m.DiasImpagado
                }).ToList();

        /// <summary>Para los avisos (corte 4): los miembros con sus cifras, todos.</summary>
        internal List<MiembroClubDTO> MiembrosConCifras(string empresa, out ParametrosClub parametros, out DateTime? fotoFecha)
        {
            string emp = Empresa(empresa);
            DateTime hoy = ahora().Date;
            EstadoClub e = Estado(emp);
            parametros = e.Parametros;
            fotoFecha = e.Foto?.Fecha;
            return e.Miembros.Values
                .Select(m => Miembro(m, e.PorTitular.TryGetValue(m.Cliente.Trim(), out FotoClientaClub f) ? f : null, e.Parametros, hoy))
                .ToList();
        }

        /// <summary>Para los avisos (corte 4): las clientas no miembro «cerca de Oro» de la última foto.</summary>
        internal List<FotoClientaClub> CercaDeOro(string empresa)
        {
            EstadoClub e = Estado(Empresa(empresa));
            return (e.Foto?.Filas ?? new List<FotoClientaClub>())
                .Where(f => !e.Miembros.ContainsKey(f.Cliente) && ReglaNivelClub.CercaDeOro(NivelClub.Ninguno, f.Compras12Meses, e.Parametros))
                .ToList();
        }

        // ------------------------------------------------------------------------------------------------ VISTO BUENO Y EXCEPCIONES

        public ResultadoCambioClubDTO Aprobar(int id, string usuario, bool ensayo, bool esDireccion = false) => Resolver(id, usuario, null, aprobar: true, ensayo: ensayo, esDireccion: esDireccion);

        public ResultadoCambioClubDTO Rechazar(int id, string usuario, string motivo, bool ensayo, bool esDireccion = false) => Resolver(id, usuario, motivo, aprobar: false, ensayo: ensayo, esDireccion: esDireccion);

        private ResultadoCambioClubDTO Resolver(int id, string usuario, string motivo, bool aprobar, bool ensayo, bool esDireccion = false)
        {
            IRepositorioClub repo = repositorio();
            if (!repo.ExistenTablas())
            {
                return ResultadoCambioClubDTO.Error(503, ResultadoCambioClubDTO.SIN_TABLAS, MENSAJE_SIN_TABLAS);
            }
            PropuestaClub p = repo.LeerPropuesta(id);
            if (p == null)
            {
                return ResultadoCambioClubDTO.Error(404, ResultadoCambioClubDTO.NO_EXISTE, $"No existe la propuesta {id}.");
            }
            ParametrosClub parametros = ParametrosClub.Desde(repo.LeerParametros(p.Empresa));
            if (!ReglaPermisosClub.PuedeAprobar(usuario, esDireccion, p.Aprobador, parametros))
            {
                return ResultadoCambioClubDTO.Error(403, ResultadoCambioClubDTO.SIN_PERMISO, ReglaPermisosClub.MensajeSinAprobador(p.Aprobador, parametros));
            }
            if (!aprobar && string.IsNullOrWhiteSpace(motivo))
            {
                return ResultadoCambioClubDTO.Error(400, ResultadoCambioClubDTO.MOTIVO_OBLIGATORIO, "Para rechazar una propuesta escriba el motivo.");
            }
            CambioClub cambio = ReglaVistoBuenoClub.Cambio(p, aprobar, motivo, parametros);
            cambio.Usuario = usuario;
            cambio.Ensayo = ensayo;
            return Aplicar(repo, cambio, p.Cliente, ensayo);
        }

        public ResultadoCambioClubDTO Excepcion(PeticionExcepcionClubDTO peticion, string usuario, bool ensayo, bool esDireccion = false)
        {
            string emp = Empresa(peticion?.Empresa);
            NivelClub nivel = ReglaNivelClub.Leer(peticion?.Nivel);
            if (string.IsNullOrWhiteSpace(peticion?.Cliente) || nivel == NivelClub.Ninguno)
            {
                return ResultadoCambioClubDTO.Error(400, ResultadoCambioClubDTO.DATOS_NO_VALIDOS, "Indique el cliente y el nivel (Oro o Platino).");
            }
            if (string.IsNullOrWhiteSpace(peticion.Motivo))
            {
                return ResultadoCambioClubDTO.Error(400, ResultadoCambioClubDTO.MOTIVO_OBLIGATORIO, "Una excepción necesita el motivo por escrito.");
            }
            IRepositorioClub repo = repositorio();
            if (!repo.ExistenTablas())
            {
                return ResultadoCambioClubDTO.Error(503, ResultadoCambioClubDTO.SIN_TABLAS, MENSAJE_SIN_TABLAS);
            }
            ParametrosClub parametros = ParametrosClub.Desde(repo.LeerParametros(emp));
            FotoClub foto = repo.LeerUltimaFoto(emp);
            string ficha = peticion.Cliente.Trim();
            FotoClientaClub clienta = foto?.Filas.FirstOrDefault(f => (f.Fichas ?? new List<string>()).Contains(ficha, StringComparer.OrdinalIgnoreCase)
                || string.Equals(f.Cliente, ficha, StringComparison.OrdinalIgnoreCase));
            if (clienta == null)
            {
                return ResultadoCambioClubDTO.Error(409, ResultadoCambioClubDTO.SIN_FOTO, foto == null ? MENSAJE_SIN_FOTO
                    : $"El cliente {ficha} no tiene compras ni impagados en el último cálculo del club ({foto.Fecha:dd/MM/yyyy}): no se puede hacer una excepción sin cifras.");
            }
            if (!ReglaPermisosClub.PuedeAprobar(usuario, esDireccion, clienta.Aprobador, parametros))
            {
                return ResultadoCambioClubDTO.Error(403, ResultadoCambioClubDTO.SIN_PERMISO, ReglaPermisosClub.MensajeSinAprobador(clienta.Aprobador, parametros));
            }
            MiembroClub miembro = repo.LeerMiembros(emp).FirstOrDefault(m => string.Equals(m.Cliente?.Trim(), clienta.Cliente, StringComparison.OrdinalIgnoreCase));
            NivelClub actual = miembro?.Nivel ?? NivelClub.Ninguno;
            string error = ReglaVistoBuenoClub.MotivoNoExcepcion(actual, nivel, clienta.Compras12Meses, parametros);
            if (error != null)
            {
                return ResultadoCambioClubDTO.Error(409, actual == nivel ? ResultadoCambioClubDTO.YA_ES : ResultadoCambioClubDTO.NO_ES_EXCEPCION, error);
            }
            var cambio = new CambioClub
            {
                Empresa = emp,
                Cliente = clienta.Cliente,
                NivelAnterior = actual,
                NivelNuevo = nivel,
                CambiaMiembro = true,
                Excepcion = true,
                MotivoExcepcion = peticion.Motivo.Trim(),
                TopeExcepciones = parametros.TopeExcepciones,
                TipoHistorial = TiposHistorialClub.EXCEPCION,
                Compras12Meses = clienta.Compras12Meses,
                Usuario = usuario,
                Ensayo = ensayo
            };
            return Aplicar(repo, cambio, clienta.Cliente, ensayo);
        }

        private static ResultadoCambioClubDTO Aplicar(IRepositorioClub repo, CambioClub cambio, string cliente, bool ensayo)
        {
            ResultadoCambioClub r = repo.AplicarCambio(cambio);
            if (!r.Hecho)
            {
                return new ResultadoCambioClubDTO
                {
                    Http = 409,
                    Ensayo = ensayo,
                    Codigo = r.Codigo,
                    Mensaje = r.Mensaje,
                    Cliente = cliente,
                    NivelAnterior = ReglaNivelClub.Texto(cambio.NivelAnterior),
                    NivelNuevo = ReglaNivelClub.Texto(cambio.NivelNuevo),
                    Excepcion = cambio.Excepcion
                };
            }
            if (!ensayo)
            {
                Invalidar();
            }
            return new ResultadoCambioClubDTO
            {
                Ensayo = ensayo,
                Hecho = !ensayo,
                Codigo = r.Codigo,
                Cliente = cliente,
                NivelAnterior = ReglaNivelClub.Texto(cambio.NivelAnterior),
                NivelNuevo = ReglaNivelClub.Texto(cambio.CambiaMiembro ? cambio.NivelNuevo : cambio.NivelAnterior),
                Excepcion = cambio.Excepcion,
                Mensaje = (ensayo ? "Ensayo: se podría hacer, pero no se ha guardado nada. " : string.Empty) + ReglaVistoBuenoClub.Texto(cambio)
            };
        }
    }

    /// <summary>NestoAPI#918: qué hace el visto bueno o el rechazo de una propuesta, y cuándo una excepción no lo es. Pura.</summary>
    public static class ReglaVistoBuenoClub
    {
        public static CambioClub Cambio(PropuestaClub p, bool aprobar, string motivo, ParametrosClub parametros)
        {
            var c = new CambioClub
            {
                Empresa = p.Empresa,
                Cliente = p.Cliente,
                PropuestaId = p.Id,
                EstadoPropuesta = aprobar ? EstadosPropuestaClub.APROBADA : EstadosPropuestaClub.RECHAZADA,
                MotivoPropuesta = string.IsNullOrWhiteSpace(motivo) ? null : motivo.Trim(),
                NivelAnterior = p.NivelActual,
                NivelNuevo = p.NivelActual,
                Compras12Meses = p.Compras12Meses,
                TopeExcepciones = parametros.TopeExcepciones,
                TipoHistorial = p.Tipo
            };
            if (aprobar)
            {
                c.CambiaMiembro = true;
                c.NivelNuevo = p.NivelPropuesto;
                return c;
            }
            bool quitaNivel = p.Tipo == TiposPropuestaClub.BAJADA || p.Tipo == TiposPropuestaClub.SALIDA;
            if (quitaNivel && p.Compras12Meses < parametros.Minimo(p.NivelActual))
            {
                // Rechazar su bajada o salida sin llegar al mínimo = mantenerla como excepción (con el motivo y dentro del tope).
                c.CambiaMiembro = true;
                c.Excepcion = true;
                c.MotivoExcepcion = c.MotivoPropuesta;
                c.TipoHistorial = TiposHistorialClub.MANTENIDA;
            }
            return c;
        }

        /// <summary>Null si se puede aprobar como excepción; si no, por qué (de usted).</summary>
        public static string MotivoNoExcepcion(NivelClub actual, NivelClub pedido, decimal compras, ParametrosClub p)
        {
            if (actual == pedido)
            {
                return $"Ya es miembro {pedido}.";
            }
            if (compras >= p.Minimo(pedido))
            {
                return $"Llega al mínimo de {pedido} ({TextosClub.Euros(compras)} de {TextosClub.Euros(p.Minimo(pedido))}): no es una excepción. " +
                    "Entrará con la propuesta de la próxima revisión.";
            }
            return null;
        }

        public static string Texto(CambioClub c)
        {
            if (!c.CambiaMiembro)
            {
                return $"Propuesta rechazada: la clienta {c.Cliente} sigue {(c.NivelAnterior == NivelClub.Ninguno ? "fuera del club" : "en " + c.NivelAnterior)}.";
            }
            if (c.TipoHistorial == TiposHistorialClub.MANTENIDA)
            {
                return $"La clienta {c.Cliente} se mantiene en {c.NivelNuevo} como excepción.";
            }
            if (c.NivelNuevo == NivelClub.Ninguno)
            {
                return $"La clienta {c.Cliente} sale del club.";
            }
            return $"La clienta {c.Cliente} pasa a {c.NivelNuevo}{(c.Excepcion ? " como excepción" : string.Empty)}.";
        }
    }

    /// <summary>
    /// NestoAPI#918: job <c>club-calculo</c>, todas las noches a las 3:35 (Madrid), cola «indicadores». Con el club APAGADO no hace nada.
    /// Nunca rompe: lo que falle va a ELMAH.
    /// </summary>
    public static class ClubJobsService
    {
        public const string ID_JOB = "club-calculo";
        public const string CRON = "35 3 * * *";

        [Queue(IndicadoresStock.IndicadoresStockJobsService.COLA)]
        [AutomaticRetry(Attempts = 0, OnAttemptsExceeded = AttemptsExceededAction.Fail)]
        [DisableConcurrentExecution(timeoutInSeconds: 3600)]
        public static void Calcular()
        {
            try
            {
                _ = new ServicioClub().ProcesarNoche(Constantes.Empresas.EMPRESA_POR_DEFECTO);
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"{ServicioClub.PREFIJO} Error en el cálculo nocturno: {ex.Message}", ex), ServicioClub.USUARIO_JOB);
            }
            ReconocerCondonacionesPortes();
        }

        /// <summary>
        /// NestoAPI#918 corte 2 (11/12/26): las líneas de condonación de portes servidas, al registro de beneficios (idempotente por «Pedido N»).
        /// Con el club apagado, antes de la fecha de vigor o con Club.CondonacionPortes apagado no lee nada. Nunca rompe.
        /// </summary>
        internal static void ReconocerCondonacionesPortes()
        {
            try
            {
                ResultadoReconocimientoPortesClub r = new ReconocedorCondonacionPortesClub()
                    .Reconocer(Constantes.Empresas.EMPRESA_POR_DEFECTO, ServicioClub.AhoraMadrid().Date);
                if (r.Apuntadas > 0)
                {
                    ServicioMiClub.Invalidar();
                }
                if (r.Fallidas > 0)
                {
                    ElmahHelper.Log(new Exception($"{ServicioClub.PREFIJO} [Condonación de portes] {r.Mensaje}"), ServicioClub.USUARIO_JOB);
                }
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"{ServicioClub.PREFIJO} [Condonación de portes] Error al reconocer las líneas servidas: {ex.Message}", ex), ServicioClub.USUARIO_JOB);
            }
        }

        /// <summary>A petición (POST api/Club/Foto/Calcular): solo la foto, aunque el club esté apagado (para preparar la lista inicial).</summary>
        [Queue(IndicadoresStock.IndicadoresStockJobsService.COLA)]
        [AutomaticRetry(Attempts = 0, OnAttemptsExceeded = AttemptsExceededAction.Fail)]
        [DisableConcurrentExecution(timeoutInSeconds: 3600)]
        public static void CalcularFoto(string usuario)
        {
            try
            {
                ResultadoFotoClubDTO r = new ServicioClub().CalcularFoto(Constantes.Empresas.EMPRESA_POR_DEFECTO, usuario);
                if (r.FotoId == 0)
                {
                    ElmahHelper.Log(new Exception($"{ServicioClub.PREFIJO} {r.Mensaje}"), usuario);
                }
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"{ServicioClub.PREFIJO} Error al calcular la foto: {ex.Message}", ex), usuario);
            }
        }
    }
}
