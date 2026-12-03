using NestoAPI.Infraestructure.Contabilidad;
using NestoAPI.Models;
using NestoAPI.Models.Proyectos;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace NestoAPI.Infraestructure.Proyectos
{
    /*
        NestoAPI#901, corte 2b (Carlos 03/12/26): LA CONCESIÓN DE UN CURSO SUBVENCIONADO. «Necesito poder meter los datos iniciales en
        la 522, en la del grupo 4, etc. cuando nos conceden un nuevo curso.»

        Cuando la Comunidad de Madrid concede un curso se registra en el proyecto (tipo CursoSEPE) el expediente («2026/9543»), el importe
        concedido (= PresupuestoIngresos, la base de las ejecuciones), las horas y las fechas, y se contabiliza el asiento inicial,
        CALCADO de las concesiones de 2026 hechas a mano (las que lee el cuadre de banco, ReglaPagoSubvencionCurso):

            47080001 (deuda de la Administración) al DEBE  / 52200000 (subvención pendiente de ejecutar) al HABER, por el total,
            «Nº Documento» = código del curso («MPE0210»), NO el expediente (ReglaPagoSubvencionCurso.EsConcesion reconoce la
            concesión justamente porque su documento NO es un expediente: el expediente va en el documento de los COBROS).

        Después, cada ejecución lleva la 52200000 al Debe contra la 74000005 (ReglaEjecucionProyecto) y cada cobro la 47080001 al Haber
        con el expediente (cuadre de banco). Así lo que queda por ejecutar es concedido − reconocido y lo que queda por cobrar,
        concedido − cobrado.

        Una concesión por proyecto y un expediente en un solo proyecto (por empresa). Las concesiones hechas a mano antes de esto se
        ADOPTAN (se registra su apunte de la 47080001 sin contabilizar nada).
    */

    /// <summary>NestoAPI#901 corte 2b: una fila de dbo.ProyectosConcesiones.</summary>
    public class FilaConcesion
    {
        public int Id { get; set; }
        public int ProyectoId { get; set; }
        public string Empresa { get; set; }
        /// <summary>«2026/9543» (el «Nº Documento» de los cobros).</summary>
        public string Expediente { get; set; }
        /// <summary>«MPE0210» (el «Nº Documento» de la concesión).</summary>
        public string Curso { get; set; }
        public DateTime Fecha { get; set; }
        public decimal Importe { get; set; }
        public string Documento { get; set; }
        public string Concepto { get; set; }
        /// <summary>Null = reservada (la API la completa al contabilizar).</summary>
        public int? Asiento { get; set; }
        /// <summary>Contabilidad.[Nº Orden] del apunte de la 47080001 al Debe.</summary>
        public int? NumeroOrdenApunteDeuda { get; set; }
        public string Origen { get; set; }
        public string Usuario { get; set; }
        public DateTime FechaAlta { get; set; }
        /// <summary>Solo lectura (join): el código del proyecto.</summary>
        public string CodigoProyecto { get; set; }

        public FilaConcesion Copia() => (FilaConcesion)MemberwiseClone();
    }

    /// <summary>NestoAPI#901 corte 2b: un apunte de la 47080001 con el expediente en el documento (cobro o devolución).</summary>
    public class FilaCobroConcesion
    {
        public string Expediente { get; set; }
        public DateTime Fecha { get; set; }
        public decimal Debe { get; set; }
        public decimal Haber { get; set; }
        public string Concepto { get; set; }
        public int? Asiento { get; set; }
    }

    /// <summary>NestoAPI#901 corte 2b: lo que se pide al registrar la concesión (ya leído del DTO).</summary>
    public class PeticionConcesion
    {
        public string Expediente { get; set; }
        public DateTime? Fecha { get; set; }
        public decimal? Importe { get; set; }
        public decimal? HorasTotales { get; set; }
        public int? SesionesTotales { get; set; }
        public DateTime? FechaDesde { get; set; }
        public DateTime? FechaHasta { get; set; }
        public string Curso { get; set; }
        public string Concepto { get; set; }
        public bool Confirmar { get; set; }
    }

    /// <summary>NestoAPI#901 corte 2b: lo que el repositorio lee (con el proyecto bloqueado, salvo en el ensayo) para decidir.</summary>
    public class ContextoConcesion
    {
        public FilaProyecto Proyecto { get; set; }
        public List<FilaEjecucion> Ejecuciones { get; set; } = new List<FilaEjecucion>();
        /// <summary>Todas las concesiones registradas de la empresa del proyecto (pocas: unas cuantas al año).</summary>
        public List<FilaConcesion> ConcesionesEmpresa { get; set; } = new List<FilaConcesion>();
        /// <summary>Los apuntes de la 47080001 al Debe de la empresa desde el 1 de enero del año anterior (las concesiones a mano).</summary>
        public List<FilaApunteContable> ApuntesDeuda { get; set; } = new List<FilaApunteContable>();
        /// <summary>Solo al adoptar: el apunte (null si no existe).</summary>
        public FilaApunteContable Apunte { get; set; }
    }

    /// <summary>NestoAPI#901 corte 2b: lo que decide la regla (y el repositorio escribe tal cual).</summary>
    public class DecisionConcesion
    {
        public ErrorProyecto Error { get; set; }
        /// <summary>La que se guarda (sin Id hasta insertarla). Null si es repetida.</summary>
        public FilaConcesion Nueva { get; set; }
        /// <summary>La que ya estaba, idéntica a la pedida: no se escribe ni se contabiliza nada.</summary>
        public FilaConcesion Repetida { get; set; }
        /// <summary>Cómo queda el proyecto.</summary>
        public FilaProyecto Proyecto { get; set; }
        /// <summary>Hay que escribir el proyecto (cambian el presupuesto, las horas, las sesiones o las fechas).</summary>
        public bool CambiaProyecto { get; set; }
        public List<string> Avisos { get; set; } = new List<string>();
    }

    /// <summary>NestoAPI#901 corte 2b: LA REGLA (pura) de la concesión de un curso subvencionado.</summary>
    public static class ReglaConcesionProyecto
    {
        /// <summary>La deuda de la Administración por la subvención (la misma que lee el cuadre de banco).</summary>
        public const string CUENTA_DEUDA = ReglaPagoSubvencionCurso.CUENTA_SUBVENCION;
        /// <summary>La subvención pendiente de ejecutar: la vacían las ejecuciones (52200000 al Debe contra la 74000005).</summary>
        public const string CUENTA_SUBVENCION_PENDIENTE = ReglaEjecucionProyecto.CUENTA_CONTRAPARTIDA_SUBVENCION;
        public const string TIPO_PROYECTO = "CursoSEPE";
        public const string ORIGEN_CONTABILIZADA = ReglaEjecucionProyecto.ORIGEN_CONTABILIZADA;
        public const string ORIGEN_ADOPTADA = ReglaEjecucionProyecto.ORIGEN_ADOPTADA;
        public const int LONGITUD_EXPEDIENTE = 10;
        public const int LONGITUD_CURSO = 10;

        /// <summary>Lo que el cuadre de banco reconoce como código de curso en el documento de una concesión (ReglaPagoSubvencionCurso).</summary>
        private static readonly Regex CURSO = new Regex(@"^[A-Z]{2,6}\d{2,6}$", RegexOptions.Compiled);
        /// <summary>El código del certificado del SEPE (IMPE0210): las concesiones de 2026 llevan en el documento el código sin la «I» (MPE0210).</summary>
        private static readonly Regex CERTIFICADO_SEPE = new Regex(@"^I(?<curso>[A-Z]{3}\d{4})$", RegexOptions.Compiled);
        private static readonly Regex NUMERO_AL_FINAL = new Regex(@"-(?<numero>\d{3,8})$", RegexOptions.Compiled);

        private static string Euros(decimal importe) => ReglasProyectos.Euros(importe);

        private static string Cortar(string texto, int largo) => texto == null || texto.Length <= largo ? texto : texto.Substring(0, largo);

        /// <summary>
        /// El código del curso del documento de la concesión: el que se pida (en mayúsculas y sin espacios) o, si no, el del proyecto
        /// (producto o código hasta el guion) sin la «I» inicial del certificado del SEPE: IMPE0210 → MPE0210.
        /// </summary>
        public static string CursoPorDefecto(FilaProyecto proyecto)
        {
            string prefijo = ReglaEjecucionProyecto.Prefijo(proyecto)?.Trim().ToUpperInvariant() ?? string.Empty;
            Match m = CERTIFICADO_SEPE.Match(prefijo);
            return m.Success ? m.Groups["curso"].Value : prefijo;
        }

        public static string NormalizarCurso(string curso) =>
            string.IsNullOrWhiteSpace(curso) ? null : Regex.Replace(curso, @"\s+", string.Empty).ToUpperInvariant();

        /// <summary>«Subvención MPE0210 2026» (año del expediente).</summary>
        public static string ConceptoPorDefecto(string curso, int? anno) =>
            Cortar($"Subvención {curso}{(anno.HasValue ? " " + anno.Value.ToString(CultureInfo.InvariantCulture) : string.Empty)}", ReglaEjecucionProyecto.LONGITUD_CONCEPTO);

        private static ErrorProyecto ValidarProyecto(FilaProyecto proyecto, int proyectoId)
        {
            if (proyecto == null)
            {
                return ErrorProyecto.NoExiste($"No existe el proyecto {proyectoId}.");
            }
            if (proyecto.EstaCerrado)
            {
                return ErrorProyecto.Conflicto("PROYECTO_CERRADO",
                    $"El proyecto {proyecto.Codigo} está cerrado: no admite la concesión. Si hay que registrarla, pida a Dirección que lo reabra.");
            }
            if (!string.Equals(proyecto.Tipo?.Trim(), TIPO_PROYECTO, StringComparison.OrdinalIgnoreCase))
            {
                return ErrorProyecto.Conflicto("NO_ES_CURSO_SUBVENCIONADO",
                    $"El proyecto {proyecto.Codigo} es de tipo {proyecto.Tipo}: la concesión de una subvención solo se registra en los de tipo {TIPO_PROYECTO}.");
            }
            return null;
        }

        private static ErrorProyecto ValidarExpediente(string pedido, out string expediente)
        {
            expediente = ReglaPagoSubvencionCurso.NormalizarExpediente(pedido);
            if (string.IsNullOrWhiteSpace(pedido))
            {
                return ErrorProyecto.Invalido("Falta el expediente de la subvención (por ejemplo, 2026/9543).", "EXPEDIENTE_NO_VALIDO");
            }
            if (expediente == null || expediente.Length > LONGITUD_EXPEDIENTE)
            {
                return ErrorProyecto.Invalido($"«{pedido.Trim()}» no es un expediente: escríbalo como año/número (por ejemplo, 2026/9543).", "EXPEDIENTE_NO_VALIDO");
            }
            return null;
        }

        /// <summary>Lo que ya está registrado para este proyecto o este expediente: null si se puede seguir.</summary>
        private static ErrorProyecto ValidarYaRegistrada(ContextoConcesion contexto, FilaProyecto proyecto, string expediente, Func<FilaConcesion, bool> esLaMisma,
            DecisionConcesion decision)
        {
            List<FilaConcesion> todas = contexto.ConcesionesEmpresa ?? new List<FilaConcesion>();
            FilaConcesion propia = todas.FirstOrDefault(c => c.ProyectoId == proyecto.Id);
            if (propia != null)
            {
                if (!propia.Asiento.HasValue)
                {
                    return ErrorProyecto.Conflicto("CONCESION_A_MEDIAS",
                        $"La concesión del proyecto {proyecto.Codigo} (expediente {propia.Expediente}) está reservada sin asiento: o se está contabilizando ahora " +
                        "o se quedó a medias. Espere un momento; si sigue así, avise a Informática antes de volver a intentarlo.");
                }
                if (esLaMisma(propia))
                {
                    decision.Repetida = propia;
                    return null;
                }
                return ErrorProyecto.Conflicto("CONCESION_YA_REGISTRADA",
                    $"El proyecto {proyecto.Codigo} ya tiene registrada la concesión del expediente {propia.Expediente} por {Euros(propia.Importe)} " +
                    $"(asiento {propia.Asiento}, {propia.Fecha:dd/MM/yyyy}): no se concede dos veces. Si está mal, corríjala con un contraasiento a mano y avise a Informática.");
            }
            FilaConcesion otra = todas.FirstOrDefault(c => c.ProyectoId != proyecto.Id && string.Equals(c.Expediente?.Trim(), expediente, StringComparison.OrdinalIgnoreCase));
            if (otra != null)
            {
                return ErrorProyecto.Conflicto("EXPEDIENTE_REPETIDO",
                    $"El expediente {expediente} ya es la concesión del proyecto {otra.CodigoProyecto ?? otra.ProyectoId.ToString(CultureInfo.InvariantCulture)}: " +
                    "cada expediente va en un solo proyecto.");
            }
            return null;
        }

        // ---------------------------------------------------------------- Registrar y contabilizar

        /// <summary>
        /// LA REGLA de una concesión nueva: proyecto CursoSEPE abierto; expediente «AAAA/NNNN» que no tenga otro proyecto; importe
        /// (el pedido o el presupuesto de ingresos) &gt; 0 con 2 decimales; fecha (la de la resolución) no más de 7 días después de hoy;
        /// horas y sesiones &gt; 0; fecha de fin no anterior a la de inicio; con ejecuciones, ni el importe ni las horas cambian. Una
        /// concesión idéntica ya registrada (mismo expediente e importe) es <see cref="DecisionConcesion.Repetida"/> (no se hace nada);
        /// distinta, 409 CONCESION_YA_REGISTRADA. Si en la 47080001 hay una concesión hecha a mano del mismo curso e importe que no está en
        /// ningún proyecto, 409 CONCESION_A_MANO salvo <see cref="PeticionConcesion.Confirmar"/> (lo normal es adoptarla).
        /// </summary>
        public static DecisionConcesion Decidir(ContextoConcesion contexto, int proyectoId, PeticionConcesion peticion, string usuario, DateTime ahora)
        {
            var decision = new DecisionConcesion();
            FilaProyecto proyecto = contexto?.Proyecto;
            decision.Error = ValidarProyecto(proyecto, proyectoId);
            if (decision.Error != null)
            {
                return decision;
            }
            if (peticion == null)
            {
                decision.Error = ErrorProyecto.Invalido("Faltan el expediente, la fecha y el importe de la concesión.");
                return decision;
            }
            decision.Error = ValidarExpediente(peticion.Expediente, out string expediente);
            if (decision.Error != null)
            {
                return decision;
            }
            if (!peticion.Fecha.HasValue)
            {
                decision.Error = ErrorProyecto.Invalido("Falta la fecha del asiento de la concesión (la de la resolución).");
                return decision;
            }
            DateTime fecha = peticion.Fecha.Value.Date;
            if (fecha > ahora.Date.AddDays(ReglaEjecucionProyecto.DIAS_ADELANTO_MAXIMO))
            {
                decision.Error = ErrorProyecto.Invalido(
                    $"La fecha {fecha:dd/MM/yyyy} es demasiado adelantada: registre la concesión cuando esté resuelta.", "FECHA_FUTURA");
                return decision;
            }
            decimal? importePedido = peticion.Importe ?? proyecto.PresupuestoIngresos;
            if (!importePedido.HasValue)
            {
                decision.Error = ErrorProyecto.Invalido("Falta el importe concedido (o el presupuesto de ingresos del proyecto).", "IMPORTE_NO_POSITIVO");
                return decision;
            }
            decimal importe = importePedido.Value;
            if (importe <= 0 || importe != Math.Round(importe, 2))
            {
                decision.Error = ErrorProyecto.Invalido("El importe concedido tiene que ser mayor que cero y con dos decimales como mucho.", "IMPORTE_NO_POSITIVO");
                return decision;
            }
            if (peticion.HorasTotales.HasValue && (peticion.HorasTotales.Value <= 0 || peticion.HorasTotales.Value > ReglasProyectos.HORAS_MAXIMAS
                || peticion.HorasTotales.Value != Math.Round(peticion.HorasTotales.Value, 2)))
            {
                decision.Error = ErrorProyecto.Invalido("Las horas totales del curso tienen que ser mayores que cero, con dos decimales como mucho.");
                return decision;
            }
            if (peticion.SesionesTotales.HasValue && peticion.SesionesTotales.Value <= 0)
            {
                decision.Error = ErrorProyecto.Invalido("Las sesiones totales del curso tienen que ser mayores que cero (o no ponerlas).");
                return decision;
            }
            DateTime desde = (peticion.FechaDesde ?? proyecto.FechaDesde).Date;
            DateTime? hasta = (peticion.FechaHasta ?? proyecto.FechaHasta)?.Date;
            if (hasta.HasValue && hasta.Value < desde)
            {
                decision.Error = ErrorProyecto.Invalido($"La fecha de fin del curso ({hasta:dd/MM/yyyy}) no puede ser anterior a la de inicio ({desde:dd/MM/yyyy}).");
                return decision;
            }
            string curso = NormalizarCurso(peticion.Curso) ?? CursoPorDefecto(proyecto);
            if (string.IsNullOrEmpty(curso) || curso.Length > LONGITUD_CURSO || !CURSO.IsMatch(curso))
            {
                decision.Error = ErrorProyecto.Invalido(
                    $"«{curso}» no es un código de curso (letras y cifras, como MPE0210): es el «Nº Documento» con el que el cuadre de banco reconoce la concesión.",
                    "CURSO_NO_VALIDO");
                return decision;
            }
            int? anno = ReglaPagoSubvencionCurso.AnnoExpediente(expediente);
            string concepto = string.IsNullOrWhiteSpace(peticion.Concepto) ? ConceptoPorDefecto(curso, anno) : peticion.Concepto.Trim();
            if (concepto.Length > ReglaEjecucionProyecto.LONGITUD_CONCEPTO)
            {
                decision.Error = ErrorProyecto.Invalido($"El concepto tiene como mucho {ReglaEjecucionProyecto.LONGITUD_CONCEPTO} caracteres.");
                return decision;
            }

            decision.Error = ValidarYaRegistrada(contexto, proyecto, expediente,
                c => string.Equals(c.Expediente?.Trim(), expediente, StringComparison.OrdinalIgnoreCase) && c.Importe == importe, decision);
            if (decision.Error != null || decision.Repetida != null)
            {
                decision.Proyecto = proyecto;
                return decision;
            }

            // El proyecto como queda (null = no tocar).
            FilaProyecto nuevo = proyecto.Copia();
            nuevo.PresupuestoIngresos = importe;
            nuevo.HorasTotales = peticion.HorasTotales ?? proyecto.HorasTotales;
            nuevo.SesionesTotales = peticion.SesionesTotales ?? proyecto.SesionesTotales;
            nuevo.FechaDesde = desde;
            nuevo.FechaHasta = hasta;
            List<FilaEjecucion> ejecuciones = contexto.Ejecuciones ?? new List<FilaEjecucion>();
            if (ejecuciones.Any() && (nuevo.PresupuestoIngresos != proyecto.PresupuestoIngresos || nuevo.HorasTotales != proyecto.HorasTotales))
            {
                decision.Error = ErrorProyecto.Conflicto("PROYECTO_CON_EJECUCIONES",
                    $"El proyecto {proyecto.Codigo} ya tiene {ejecuciones.Count} {(ejecuciones.Count == 1 ? "ejecución contabilizada" : "ejecuciones contabilizadas")} " +
                    $"con {Euros(proyecto.PresupuestoIngresos ?? 0)} y {ReglaEjecucionProyecto.Horas(proyecto.HorasTotales ?? 0)} horas: la concesión no puede cambiar el importe ni las horas.");
                return decision;
            }

            // La concesión hecha a mano del mismo curso e importe que no está en ningún proyecto.
            HashSet<int> adoptados = new HashSet<int>((contexto.ConcesionesEmpresa ?? new List<FilaConcesion>())
                .Where(c => c.NumeroOrdenApunteDeuda.HasValue).Select(c => c.NumeroOrdenApunteDeuda.Value));
            List<FilaApunteContable> aMano = (contexto.ApuntesDeuda ?? new List<FilaApunteContable>())
                .Where(a => EsApunteConcesion(a) && !adoptados.Contains(a.NumeroOrden)
                    && CursoDelApunte(a) == curso && ReglaPagoSubvencionCurso.Casa(a.Debe - a.Haber, importe))
                .OrderBy(a => a.Fecha).ThenBy(a => a.NumeroOrden).ToList();
            if (aMano.Any() && !peticion.Confirmar)
            {
                FilaApunteContable primero = aMano[0];
                decision.Error = ErrorProyecto.Conflicto("CONCESION_A_MANO",
                    $"En la {CUENTA_DEUDA} ya hay {(aMano.Count == 1 ? "una concesión" : aMano.Count + " concesiones")} del curso {curso} por {Euros(importe)} " +
                    $"que no está en ningún proyecto (asiento {primero.Asiento} del {primero.Fecha:dd/MM/yyyy}, nº de orden {primero.NumeroOrden}). " +
                    "Si es la de este proyecto, adóptela en vez de contabilizarla otra vez; si es la de otra convocatoria, vuelva a mandarlo confirmándolo.");
                decision.Error.NumeroOrdenApunte = primero.NumeroOrden;
                return decision;
            }

            // Avisos (no bloquean).
            if (peticion.Importe.HasValue && proyecto.PresupuestoIngresos.HasValue && proyecto.PresupuestoIngresos.Value != importe)
            {
                decision.Avisos.Add($"El presupuesto de ingresos del proyecto pasa de {Euros(proyecto.PresupuestoIngresos.Value)} a {Euros(importe)} (el importe concedido).");
            }
            if (!nuevo.HorasTotales.HasValue)
            {
                decision.Avisos.Add("El proyecto no tiene horas totales: póngalas antes de contabilizar las horas ejecutadas.");
            }
            if (anno.HasValue && fecha.Year != anno.Value)
            {
                decision.Avisos.Add($"La fecha {fecha:dd/MM/yyyy} es de otro año que el expediente {expediente}: compruebe que es la de la resolución.");
            }
            Match numero = NUMERO_AL_FINAL.Match(proyecto.Codigo?.Trim() ?? string.Empty);
            string numeroExpediente = expediente.Substring(expediente.IndexOf('/') + 1);
            if (numero.Success && numero.Groups["numero"].Value != numeroExpediente)
            {
                decision.Avisos.Add($"El código del proyecto {proyecto.Codigo} termina en {numero.Groups["numero"].Value} y el expediente es el {expediente}: compruebe que no es el de otra convocatoria.");
            }
            if (string.IsNullOrWhiteSpace(peticion.Curso) && curso != ReglaEjecucionProyecto.Prefijo(proyecto)?.Trim().ToUpperInvariant())
            {
                decision.Avisos.Add($"El «Nº Documento» de la concesión será {curso} (el código del curso sin la «I» del certificado, como en las concesiones de 2026).");
            }
            if (aMano.Any())
            {
                decision.Avisos.Add($"Confirmado aunque en la {CUENTA_DEUDA} hay {aMano.Count} concesión(es) a mano del curso {curso} por {Euros(importe)} sin proyecto.");
            }

            decision.Proyecto = nuevo;
            decision.CambiaProyecto = nuevo.PresupuestoIngresos != proyecto.PresupuestoIngresos || nuevo.HorasTotales != proyecto.HorasTotales
                || nuevo.SesionesTotales != proyecto.SesionesTotales || nuevo.FechaDesde != proyecto.FechaDesde.Date || nuevo.FechaHasta != proyecto.FechaHasta?.Date;
            decision.Nueva = new FilaConcesion
            {
                ProyectoId = proyecto.Id,
                Empresa = proyecto.Empresa?.Trim(),
                Expediente = expediente,
                Curso = curso,
                Fecha = fecha,
                Importe = importe,
                Documento = curso,
                Concepto = concepto,
                Origen = ORIGEN_CONTABILIZADA,
                Usuario = usuario,
                FechaAlta = ahora,
                CodigoProyecto = proyecto.Codigo
            };
            return decision;
        }

        /// <summary>Como la ve el cuadre de banco: al Debe y con el código del curso (no un expediente) en el documento o en el concepto.</summary>
        public static bool EsApunteConcesion(FilaApunteContable a) =>
            a != null && a.Debe - a.Haber > 0 && ReglaPagoSubvencionCurso.NormalizarExpediente(a.Documento) == null && CursoDelApunte(a) != null;

        private static string CursoDelApunte(FilaApunteContable a) =>
            ReglaPagoSubvencionCurso.CursoDeConcesion(new ApunteSubvencionCurso { Documento = a.Documento, Concepto = a.Concepto });

        // ---------------------------------------------------------------- Adoptar una concesión hecha a mano

        /// <summary>
        /// LA REGLA de adoptar la concesión contabilizada a mano (las de 2026): no se contabiliza nada ni se toca el proyecto. El apunte tiene
        /// que existir, ser de la empresa del proyecto, de la 47080001, al Debe y con el código del curso (no un expediente) en el documento,
        /// y no estar ya en otra concesión. Avisa si su importe no es el presupuesto de ingresos del proyecto.
        /// </summary>
        public static DecisionConcesion DecidirAdopcion(ContextoConcesion contexto, int proyectoId, int numeroOrden, string expedientePedido, string usuario, DateTime ahora)
        {
            var decision = new DecisionConcesion();
            FilaProyecto proyecto = contexto?.Proyecto;
            decision.Error = ValidarProyecto(proyecto, proyectoId);
            if (decision.Error != null)
            {
                return decision;
            }
            decision.Error = ValidarExpediente(expedientePedido, out string expediente);
            if (decision.Error != null)
            {
                return decision;
            }
            decision.Error = ValidarYaRegistrada(contexto, proyecto, expediente,
                c => c.NumeroOrdenApunteDeuda == numeroOrden && string.Equals(c.Expediente?.Trim(), expediente, StringComparison.OrdinalIgnoreCase), decision);
            if (decision.Error != null || decision.Repetida != null)
            {
                decision.Proyecto = proyecto;
                return decision;
            }
            FilaApunteContable apunte = contexto.Apunte;
            if (apunte == null)
            {
                decision.Error = new ErrorProyecto
                {
                    Tipo = TipoErrorProyecto.NoExiste,
                    Codigo = "APUNTE_NO_EXISTE",
                    Mensaje = $"No existe el apunte {numeroOrden} en la contabilidad de la empresa {proyecto.Empresa?.Trim()}."
                };
                return decision;
            }
            if (apunte.Cuenta?.Trim() != CUENTA_DEUDA)
            {
                decision.Error = ErrorProyecto.Invalido(
                    $"El apunte {numeroOrden} es de la cuenta {apunte.Cuenta?.Trim()}: la concesión se adopta por su apunte de la {CUENTA_DEUDA}.", "CUENTA_NO_ES_CONCESION");
                return decision;
            }
            if (!EsApunteConcesion(apunte))
            {
                decision.Error = ErrorProyecto.Invalido(
                    $"El apunte {numeroOrden} no es una concesión: tiene que estar al Debe de la {CUENTA_DEUDA} con el código del curso en el documento " +
                    $"(lleva «{apunte.Documento?.Trim()}»).", "APUNTE_NO_ES_CONCESION");
                return decision;
            }
            FilaConcesion delApunte = (contexto.ConcesionesEmpresa ?? new List<FilaConcesion>()).FirstOrDefault(c => c.NumeroOrdenApunteDeuda == numeroOrden);
            if (delApunte != null)
            {
                decision.Error = ErrorProyecto.Conflicto("APUNTE_YA_ADOPTADO",
                    $"El apunte {numeroOrden} ya es la concesión del proyecto {delApunte.CodigoProyecto ?? delApunte.ProyectoId.ToString(CultureInfo.InvariantCulture)}.");
                return decision;
            }
            decimal importe = apunte.Debe - apunte.Haber;
            string curso = CursoDelApunte(apunte);
            if (proyecto.PresupuestoIngresos.HasValue && proyecto.PresupuestoIngresos.Value != importe)
            {
                decision.Avisos.Add($"La concesión es de {Euros(importe)} y el presupuesto de ingresos del proyecto, {Euros(proyecto.PresupuestoIngresos.Value)}: " +
                    "las horas ejecutadas se calculan sobre el presupuesto; corríjalo si no es el concedido.");
            }
            else if (!proyecto.PresupuestoIngresos.HasValue)
            {
                decision.Avisos.Add($"El proyecto no tiene presupuesto de ingresos: póngale {Euros(importe)} (lo concedido) antes de contabilizar horas.");
            }
            decision.Proyecto = proyecto;
            decision.Nueva = new FilaConcesion
            {
                ProyectoId = proyecto.Id,
                Empresa = proyecto.Empresa?.Trim(),
                Expediente = expediente,
                Curso = curso,
                Fecha = apunte.Fecha.Date,
                Importe = importe,
                Documento = Cortar(apunte.Documento?.Trim(), ReglaEjecucionProyecto.LONGITUD_DOCUMENTO),
                Concepto = Cortar(apunte.Concepto?.Trim(), ReglaEjecucionProyecto.LONGITUD_CONCEPTO),
                Asiento = apunte.Asiento,
                NumeroOrdenApunteDeuda = apunte.NumeroOrden,
                Origen = ORIGEN_ADOPTADA,
                Usuario = usuario,
                FechaAlta = ahora,
                CodigoProyecto = proyecto.Codigo
            };
            return decision;
        }

        // ---------------------------------------------------------------- El asiento

        /// <summary>Las dos líneas, calcando las concesiones de 2026: 47080001 al Debe y 52200000 al Haber, documento = código del curso.</summary>
        public static List<PreContabilidad> Lineas(FilaConcesion c, string delegacion, string usuario, DateTime ahora) => new List<PreContabilidad>
        {
            ReglaEjecucionProyecto.LineaAsiento(c.Empresa, CUENTA_DEUDA, c.Importe, 0, c.Concepto, c.Documento, c.Fecha, delegacion, usuario, ahora),
            ReglaEjecucionProyecto.LineaAsiento(c.Empresa, CUENTA_SUBVENCION_PENDIENTE, 0, c.Importe, c.Concepto, c.Documento, c.Fecha, delegacion, usuario, ahora)
        };

        // ---------------------------------------------------------------- Respuestas

        /// <summary>Lo cobrado de un expediente: Haber − Debe de sus apuntes de la 47080001.</summary>
        public static decimal Cobrado(IEnumerable<FilaCobroConcesion> cobros, string expediente) =>
            (cobros ?? Enumerable.Empty<FilaCobroConcesion>())
                .Where(c => string.Equals(c.Expediente?.Trim(), expediente?.Trim(), StringComparison.OrdinalIgnoreCase))
                .Sum(c => c.Haber - c.Debe);

        /// <summary>Lo de la concesión en la ficha del proyecto (lista y detalle). Sin concesión, todo null.</summary>
        public static void PonerConcesion(ProyectoDTO dto, FilaConcesion concesion, IEnumerable<FilaCobroConcesion> cobros)
        {
            if (concesion == null)
            {
                return;
            }
            dto.Expediente = concesion.Expediente?.Trim();
            dto.ImporteConcedido = concesion.Importe;
            dto.FechaConcesion = concesion.Fecha;
            dto.AsientoConcesion = concesion.Asiento;
            dto.PendienteEjecutar = concesion.Importe - dto.ImporteReconocido;
            dto.Cobrado = Cobrado(cobros, concesion.Expediente);
            dto.PendienteCobrar = concesion.Importe - dto.Cobrado;
        }

        public static ConcesionProyectoDTO Dto(FilaProyecto p, FilaConcesion c, IEnumerable<FilaEjecucion> ejecuciones, IEnumerable<FilaCobroConcesion> cobros)
        {
            decimal reconocido = (ejecuciones ?? Enumerable.Empty<FilaEjecucion>()).Sum(e => e.Importe);
            var dto = new ConcesionProyectoDTO
            {
                ProyectoId = p.Id,
                Codigo = p.Codigo?.Trim(),
                Registrada = c != null,
                PresupuestoIngresos = p.PresupuestoIngresos,
                ImporteReconocido = reconocido,
                CuentaDeuda = CUENTA_DEUDA,
                CuentaSubvencionPendiente = CUENTA_SUBVENCION_PENDIENTE
            };
            if (c == null)
            {
                return dto;
            }
            List<FilaCobroConcesion> suyos = (cobros ?? Enumerable.Empty<FilaCobroConcesion>())
                .Where(x => string.Equals(x.Expediente?.Trim(), c.Expediente?.Trim(), StringComparison.OrdinalIgnoreCase))
                .OrderBy(x => x.Fecha).ThenBy(x => x.Asiento ?? 0).ToList();
            dto.Id = c.Id;
            dto.Expediente = c.Expediente?.Trim();
            dto.Curso = c.Curso?.Trim();
            dto.Fecha = c.Fecha;
            dto.Importe = c.Importe;
            dto.Documento = c.Documento?.Trim();
            dto.Concepto = c.Concepto?.Trim();
            dto.Asiento = c.Asiento;
            dto.Origen = c.Origen?.Trim();
            dto.Usuario = c.Usuario?.Trim();
            dto.FechaAlta = c.FechaAlta == default ? (DateTime?)null : c.FechaAlta;
            dto.PendienteEjecutar = c.Importe - reconocido;
            dto.Cobros = suyos.Select(x => new CobroConcesionDTO { Fecha = x.Fecha, Importe = x.Haber - x.Debe, Concepto = x.Concepto?.Trim(), Asiento = x.Asiento }).ToList();
            dto.Cobrado = dto.Cobros.Sum(x => x.Importe);
            dto.PendienteCobrar = c.Importe - dto.Cobrado;
            if (!c.Asiento.HasValue)
            {
                dto.Avisos.Add("La concesión está reservada sin asiento: o se está contabilizando ahora o se quedó a medias. Si no hay asiento en la contabilidad, avise a Informática.");
            }
            if (p.PresupuestoIngresos.HasValue && p.PresupuestoIngresos.Value != c.Importe)
            {
                dto.Avisos.Add($"El presupuesto de ingresos del proyecto ({Euros(p.PresupuestoIngresos.Value)}) no es lo concedido ({Euros(c.Importe)}).");
            }
            return dto;
        }

        public static ResultadoConcesionProyectoDTO Resultado(DecisionConcesion d, bool ensayo, string delegacion, string usuario, DateTime ahora)
        {
            FilaConcesion c = d.Nueva ?? d.Repetida;
            FilaProyecto p = d.Proyecto;
            var r = new ResultadoConcesionProyectoDTO
            {
                Ensayo = ensayo,
                YaRegistrada = d.Repetida != null,
                ProyectoId = p.Id,
                Codigo = p.Codigo?.Trim(),
                Expediente = c.Expediente,
                Curso = c.Curso,
                Fecha = c.Fecha,
                Importe = c.Importe,
                Documento = c.Documento,
                Concepto = c.Concepto,
                Delegacion = delegacion,
                CuentaDebe = CUENTA_DEUDA,
                CuentaHaber = CUENTA_SUBVENCION_PENDIENTE,
                PresupuestoIngresos = p.PresupuestoIngresos,
                HorasTotales = p.HorasTotales,
                SesionesTotales = p.SesionesTotales,
                FechaDesde = p.FechaDesde,
                FechaHasta = p.FechaHasta,
                CambiaProyecto = d.CambiaProyecto,
                Origen = c.Origen,
                Asiento = ensayo ? null : c.Asiento,
                ConcesionId = ensayo ? (int?)null : c.Id,
                Avisos = d.Avisos.ToList()
            };
            if (d.Nueva != null && d.Nueva.Origen == ORIGEN_CONTABILIZADA)
            {
                r.Lineas = Lineas(d.Nueva, delegacion, usuario, ahora).Select(l => new LineaAsientoProyectoDTO
                {
                    Cuenta = l.Nº_Cuenta,
                    Debe = l.Debe,
                    Haber = l.Haber,
                    Concepto = l.Concepto,
                    Documento = l.Nº_Documento,
                    Fecha = l.Fecha,
                    Delegacion = l.Delegación,
                    FormaVenta = l.FormaVenta,
                    Diario = l.Diario
                }).ToList();
            }
            return r;
        }
    }
}
