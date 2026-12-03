using NestoAPI.Models;
using NestoAPI.Models.Proyectos;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace NestoAPI.Infraestructure.Proyectos
{
    /*
        NestoAPI#901, corte 2a (Carlos 02/12/26): RECONOCER EL INGRESO DE UN CURSO SUBVENCIONADO POR HORAS EJECUTADAS.

        Cada mes se reconoce como ingreso la parte del presupuesto de ingresos (la subvención concedida) que corresponde a las HORAS
        impartidas: regla de tres con las horas totales del curso. Se calcula ACUMULADO para que los redondeos no se arrastren y la
        última ejecución cierre exactamente el presupuesto:

            importe del periodo = ROUND(Presupuesto × (HorasYaEjecutadas + Horas) / HorasTotales, 2, lejos del cero) − ImporteYaReconocido

        El asiento calca el que se hizo a mano en octubre (empresa 1, asiento 1207400, 31/10/2026, IMPP0108 20 h = 2.553,00 €):
        52200000 al Debe / 74000005 al Haber, documento SUBV_MMAA, delegación la del proyecto (ALC), forma de venta VAR, sin
        departamento ni centro de coste, tipo de apunte 0.

        Una ejecución equivocada NO se anula por la API en este corte: se corrige con un contraasiento a mano (y, si hace falta,
        quitando la fila de dbo.ProyectosEjecuciones). Anular queda para otro corte.
    */

    /// <summary>NestoAPI#901 corte 2a: una fila de dbo.ProyectosEjecuciones.</summary>
    public class FilaEjecucion
    {
        public int Id { get; set; }
        public int ProyectoId { get; set; }
        public string Empresa { get; set; }
        public DateTime Fecha { get; set; }
        public decimal Horas { get; set; }
        public int? Sesiones { get; set; }
        public decimal Importe { get; set; }
        public string Documento { get; set; }
        public string Concepto { get; set; }
        /// <summary>Null = reservada (la API la completa al contabilizar).</summary>
        public int? Asiento { get; set; }
        public int? NumeroOrdenApunteIngreso { get; set; }
        public string Origen { get; set; }
        public string Usuario { get; set; }
        public DateTime FechaAlta { get; set; }
    }

    /// <summary>NestoAPI#901 corte 2a: lo que se pide al contabilizar unas horas (ya leído del DTO).</summary>
    public class PeticionEjecucion
    {
        public DateTime? Fecha { get; set; }
        public decimal Horas { get; set; }
        public int? Sesiones { get; set; }
        public string Concepto { get; set; }
        public string Documento { get; set; }
        public bool Confirmar { get; set; }
    }

    /// <summary>NestoAPI#901 corte 2a: lo que el repositorio lee (con el bloqueo del proyecto) para decidir.</summary>
    public class ContextoEjecucion
    {
        public FilaProyecto Proyecto { get; set; }
        public List<FilaEjecucion> Ejecuciones { get; set; } = new List<FilaEjecucion>();
        /// <summary>Solo al adoptar: el apunte de la contabilidad (null si no existe).</summary>
        public FilaApunteContable Apunte { get; set; }
        /// <summary>Solo al adoptar: la ejecución (de cualquier proyecto) que ya tiene ese apunte, si la hay.</summary>
        public FilaEjecucion EjecucionDelApunte { get; set; }
    }

    /// <summary>NestoAPI#901 corte 2a: lo que decide la regla (y el repositorio escribe tal cual).</summary>
    public class DecisionEjecucion
    {
        public ErrorProyecto Error { get; set; }
        /// <summary>La fila que se guarda (sin Id hasta insertarla).</summary>
        public FilaEjecucion Nueva { get; set; }
        public decimal HorasAcumuladas { get; set; }
        public decimal ImporteAcumulado { get; set; }
        public List<string> Avisos { get; set; } = new List<string>();
    }

    /// <summary>NestoAPI#901 corte 2a: LA REGLA (pura) del ingreso reconocido por horas ejecutadas.</summary>
    public static class ReglaEjecucionProyecto
    {
        /// <summary>Subvenciones Comunidad de Madrid (la misma que separa la cuenta de explotación por sedes, @CuentaSubvencionCursos).</summary>
        public const string CUENTA_INGRESO_SUBVENCION = "74000005";
        /// <summary>La contrapartida del asiento de octubre.</summary>
        public const string CUENTA_CONTRAPARTIDA_SUBVENCION = "52200000";
        public const string DELEGACION_POR_DEFECTO = "ALC";
        public const string FORMA_VENTA = Constantes.Empresas.FORMA_VENTA_POR_DEFECTO;
        /// <summary>
        /// Diario de PreContabilidad por el que pasa el asiento. Es uno que YA existe y que solo llena la API (que contabiliza en la
        /// misma transacción en la que inserta, así que nunca deja líneas a medias que prdContabilizar pudiera arrastrar); es el mismo
        /// que usa la regularización del céntimo del paso del curso a cupón. No se estrena diario: no sabemos si prdContabilizar
        /// exige que exista. Si se crea uno propio, se cambia AQUÍ.
        /// </summary>
        public const string DIARIO = "_CobrosTPV";
        public const string PREFIJO_DOCUMENTO = "SUBV_";
        public const string ORIGEN_CONTABILIZADA = "Contabilizada";
        public const string ORIGEN_ADOPTADA = "Adoptada";
        /// <summary>Se puede contabilizar el fin de mes unos días antes (el último día cae en fin de semana), no más.</summary>
        public const int DIAS_ADELANTO_MAXIMO = 7;
        public const int LONGITUD_CONCEPTO = 50;
        public const int LONGITUD_DOCUMENTO = 10;
        public const int LONGITUD_USUARIO_CONTABILIDAD = 30;

        private static readonly CultureInfo ES = CultureInfo.GetCultureInfo("es-ES");

        // ---------------------------------------------------------------- Cálculo

        /// <summary>Lo reconocido al llegar a <paramref name="horasAcumuladas"/>: ROUND(P × H / T, 2), lejos del cero.</summary>
        public static decimal ImporteAcumulado(decimal presupuesto, decimal horasTotales, decimal horasAcumuladas)
        {
            if (horasTotales <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(horasTotales));
            }
            return horasAcumuladas >= horasTotales ? RoundingHelper.DosDecimalesRound(presupuesto)
                : RoundingHelper.DosDecimalesRound(presupuesto * horasAcumuladas / horasTotales);
        }

        /// <summary>El importe del periodo: lo acumulado con estas horas menos lo ya reconocido.</summary>
        public static decimal ImportePeriodo(decimal presupuesto, decimal horasTotales, decimal horasYaEjecutadas, decimal importeYaReconocido, decimal horas) =>
            ImporteAcumulado(presupuesto, horasTotales, horasYaEjecutadas + horas) - importeYaReconocido;

        /// <summary>Horas ejecutadas / totales en %, 2 decimales; null sin horas totales.</summary>
        public static decimal? Porcentaje(decimal horasEjecutadas, decimal? horasTotales) =>
            horasTotales.HasValue && horasTotales.Value > 0 ? RoundingHelper.DosDecimalesRound(horasEjecutadas / horasTotales.Value * 100M) : (decimal?)null;

        public static string DocumentoPorDefecto(DateTime fecha) => PREFIJO_DOCUMENTO + fecha.ToString("MMyy", CultureInfo.InvariantCulture);

        /// <summary>El producto del proyecto, o el código hasta el primer guion (IMPP0108-9545 → IMPP0108).</summary>
        public static string Prefijo(FilaProyecto proyecto)
        {
            if (!string.IsNullOrWhiteSpace(proyecto?.Producto))
            {
                return proyecto.Producto.Trim();
            }
            string codigo = proyecto?.Codigo?.Trim() ?? string.Empty;
            int guion = codigo.IndexOf('-');
            return guion > 0 ? codigo.Substring(0, guion) : codigo;
        }

        public static string Horas(decimal horas) => horas.ToString("0.##", ES);

        /// <summary>«IMPP0108 31/10/26 4 sesiones (20 horas)», o sin sesiones «IMPP0108 31/10/26 (20 horas)»; como mucho 50 caracteres.</summary>
        public static string ConceptoPorDefecto(FilaProyecto proyecto, DateTime fecha, decimal horas, int? sesiones)
        {
            string texto = $"{Prefijo(proyecto)} {fecha.ToString("dd/MM/yy", CultureInfo.InvariantCulture)}"
                + (sesiones.HasValue ? $" {sesiones.Value} {(sesiones.Value == 1 ? "sesión" : "sesiones")}" : string.Empty)
                + $" ({Horas(horas)} {(horas == 1 ? "hora" : "horas")})";
            return Cortar(texto.Trim(), LONGITUD_CONCEPTO);
        }

        public static string Delegacion(FilaProyecto proyecto) =>
            string.IsNullOrWhiteSpace(proyecto?.Delegacion) ? DELEGACION_POR_DEFECTO : proyecto.Delegacion.Trim().ToUpperInvariant();

        private static string Cortar(string texto, int largo) => texto == null || texto.Length <= largo ? texto : texto.Substring(0, largo);

        private static string Limpio(string texto) => string.IsNullOrWhiteSpace(texto) ? null : texto.Trim();

        // ---------------------------------------------------------------- Validaciones comunes

        private static ErrorProyecto ValidarProyecto(FilaProyecto proyecto, int proyectoId)
        {
            if (proyecto == null)
            {
                return ErrorProyecto.NoExiste($"No existe el proyecto {proyectoId}.");
            }
            if (proyecto.EstaCerrado)
            {
                return ErrorProyecto.Conflicto("PROYECTO_CERRADO",
                    $"El proyecto {proyecto.Codigo} está cerrado: no admite horas nuevas. Si hay que contabilizarlas, pida a Dirección que lo reabra.");
            }
            if (!(proyecto.PresupuestoIngresos > 0) || !(proyecto.HorasTotales > 0))
            {
                return ErrorProyecto.Conflicto("SIN_PRESUPUESTO_U_HORAS",
                    "Ponga en el proyecto el presupuesto de ingresos y las horas totales antes de contabilizar horas.");
            }
            return null;
        }

        private static ErrorProyecto ValidarHoras(decimal horas, int? sesiones)
        {
            if (horas <= 0)
            {
                return ErrorProyecto.Invalido("Las horas tienen que ser mayores que cero.");
            }
            if (horas != Math.Round(horas, 2) || horas > ReglasProyectos.HORAS_MAXIMAS)
            {
                return ErrorProyecto.Invalido("Las horas admiten como mucho dos decimales.");
            }
            if (sesiones.HasValue && sesiones.Value <= 0)
            {
                return ErrorProyecto.Invalido("Las sesiones tienen que ser mayores que cero (o no ponerlas).");
            }
            return null;
        }

        private static ErrorProyecto ValidarHorasAcumuladas(FilaProyecto proyecto, decimal horasYa, decimal horas)
        {
            decimal total = proyecto.HorasTotales.Value;
            if (horasYa + horas > total)
            {
                decimal quedan = Math.Max(0, total - horasYa);
                return ErrorProyecto.Conflicto("HORAS_DE_MAS", quedan == 0
                    ? $"El proyecto {proyecto.Codigo} ya tiene sus {Horas(total)} horas ejecutadas: no quedan horas por contabilizar."
                    : $"Con {Horas(horas)} horas se pasaría de las {Horas(total)} del proyecto {proyecto.Codigo}: quedan {Horas(quedan)} horas por contabilizar.");
            }
            return null;
        }

        // ---------------------------------------------------------------- Contabilizar unas horas

        /// <summary>
        /// LA REGLA de una ejecución nueva: proyecto abierto con presupuesto de ingresos y horas totales; horas &gt; 0 (2 decimales) sin
        /// pasarse de las totales; fecha no más de <see cref="DIAS_ADELANTO_MAXIMO"/> días después de hoy; importe &gt; 0. Avisa (sin
        /// bloquear) si la fecha no es fin de mes, si cae fuera de las fechas del proyecto, si ya hay otra ejecución ese mes o si hay
        /// una a medias sin asiento; una IDÉNTICA (misma fecha y horas) es 409 EJECUCION_REPETIDA salvo <see cref="PeticionEjecucion.Confirmar"/>.
        /// </summary>
        public static DecisionEjecucion Decidir(ContextoEjecucion contexto, int proyectoId, PeticionEjecucion peticion, string usuario, DateTime ahora)
        {
            var decision = new DecisionEjecucion();
            FilaProyecto proyecto = contexto?.Proyecto;
            decision.Error = ValidarProyecto(proyecto, proyectoId);
            if (decision.Error != null)
            {
                return decision;
            }
            if (peticion == null)
            {
                decision.Error = ErrorProyecto.Invalido("Faltan la fecha y las horas.");
                return decision;
            }
            decision.Error = ValidarHoras(peticion.Horas, peticion.Sesiones);
            if (decision.Error != null)
            {
                return decision;
            }
            if (!peticion.Fecha.HasValue)
            {
                decision.Error = ErrorProyecto.Invalido("Falta la fecha del asiento (lo normal, el último día del mes de las horas).");
                return decision;
            }
            DateTime fecha = peticion.Fecha.Value.Date;
            DateTime hoy = ahora.Date;
            if (fecha > hoy.AddDays(DIAS_ADELANTO_MAXIMO))
            {
                decision.Error = ErrorProyecto.Invalido(
                    $"La fecha {fecha:dd/MM/yyyy} es demasiado adelantada: contabilice las horas cuando se hayan impartido (como mucho {DIAS_ADELANTO_MAXIMO} días antes de la fecha del asiento).",
                    "FECHA_FUTURA");
                return decision;
            }
            string concepto = Limpio(peticion.Concepto);
            if (concepto != null && concepto.Length > LONGITUD_CONCEPTO)
            {
                decision.Error = ErrorProyecto.Invalido($"El concepto tiene como mucho {LONGITUD_CONCEPTO} caracteres.");
                return decision;
            }
            string documento = Limpio(peticion.Documento);
            if (documento != null && documento.Length > LONGITUD_DOCUMENTO)
            {
                decision.Error = ErrorProyecto.Invalido($"El documento tiene como mucho {LONGITUD_DOCUMENTO} caracteres.");
                return decision;
            }

            List<FilaEjecucion> ejecuciones = contexto.Ejecuciones ?? new List<FilaEjecucion>();
            decimal horasYa = ejecuciones.Sum(e => e.Horas);
            decimal importeYa = ejecuciones.Sum(e => e.Importe);
            decision.Error = ValidarHorasAcumuladas(proyecto, horasYa, peticion.Horas);
            if (decision.Error != null)
            {
                return decision;
            }
            if (!peticion.Confirmar && ejecuciones.Any(e => e.Fecha.Date == fecha && e.Horas == peticion.Horas))
            {
                decision.Error = ErrorProyecto.Conflicto("EJECUCION_REPETIDA",
                    $"Ya hay una ejecución de {Horas(peticion.Horas)} horas del {fecha:dd/MM/yyyy} en el proyecto {proyecto.Codigo}. " +
                    "Si de verdad son otras horas, vuelva a mandarlo confirmándolo.");
                return decision;
            }
            decimal importe = ImportePeriodo(proyecto.PresupuestoIngresos.Value, proyecto.HorasTotales.Value, horasYa, importeYa, peticion.Horas);
            if (importe <= 0)
            {
                decision.Error = ErrorProyecto.Invalido(
                    $"Con {Horas(peticion.Horas)} horas el importe a reconocer sale {ReglasProyectos.Euros(importe)}: no hay nada que contabilizar " +
                    $"(ya reconocido {ReglasProyectos.Euros(importeYa)} de {ReglasProyectos.Euros(proyecto.PresupuestoIngresos.Value)}).", "IMPORTE_NO_POSITIVO");
                return decision;
            }

            if (fecha != new DateTime(fecha.Year, fecha.Month, DateTime.DaysInMonth(fecha.Year, fecha.Month)))
            {
                decision.Avisos.Add($"La fecha {fecha:dd/MM/yyyy} no es fin de mes: lo normal es contabilizar las horas del mes con fecha del último día.");
            }
            AvisoFueraDeFechas(decision.Avisos, proyecto, fecha);
            List<FilaEjecucion> mismoMes = ejecuciones.Where(e => e.Fecha.Year == fecha.Year && e.Fecha.Month == fecha.Month).ToList();
            if (mismoMes.Any())
            {
                decision.Avisos.Add($"Ya hay {(mismoMes.Count == 1 ? "una ejecución" : mismoMes.Count + " ejecuciones")} de {fecha.ToString("MMMM 'de' yyyy", ES)} en este proyecto " +
                    $"({string.Join(", ", mismoMes.Select(e => Horas(e.Horas) + " h"))}): compruebe que no la contabiliza dos veces.");
            }
            AvisoAMedias(decision.Avisos, ejecuciones);

            decision.HorasAcumuladas = horasYa + peticion.Horas;
            decision.ImporteAcumulado = importeYa + importe;
            decision.Nueva = new FilaEjecucion
            {
                ProyectoId = proyecto.Id,
                Empresa = proyecto.Empresa?.Trim(),
                Fecha = fecha,
                Horas = peticion.Horas,
                Sesiones = peticion.Sesiones,
                Importe = importe,
                Documento = documento ?? DocumentoPorDefecto(fecha),
                Concepto = concepto ?? ConceptoPorDefecto(proyecto, fecha, peticion.Horas, peticion.Sesiones),
                Origen = ORIGEN_CONTABILIZADA,
                Usuario = usuario,
                FechaAlta = ahora
            };
            return decision;
        }

        private static void AvisoFueraDeFechas(List<string> avisos, FilaProyecto proyecto, DateTime fecha)
        {
            // Fin de mes del mes de fin: las horas del último mes se contabilizan con fecha del último día de ese mes.
            DateTime? limite = proyecto.FechaHasta.HasValue
                ? new DateTime(proyecto.FechaHasta.Value.Year, proyecto.FechaHasta.Value.Month, DateTime.DaysInMonth(proyecto.FechaHasta.Value.Year, proyecto.FechaHasta.Value.Month))
                : (DateTime?)null;
            if (fecha < proyecto.FechaDesde.Date || (limite.HasValue && fecha > limite.Value))
            {
                avisos.Add($"La fecha {fecha:dd/MM/yyyy} cae fuera de las fechas del proyecto {proyecto.Codigo} " +
                    $"({proyecto.FechaDesde:dd/MM/yyyy}{(proyecto.FechaHasta.HasValue ? " - " + proyecto.FechaHasta.Value.ToString("dd/MM/yyyy") : " en adelante")}).");
            }
        }

        private static void AvisoAMedias(List<string> avisos, List<FilaEjecucion> ejecuciones)
        {
            foreach (FilaEjecucion sin in ejecuciones.Where(e => !e.Asiento.HasValue))
            {
                avisos.Add($"La ejecución {sin.Id} ({Horas(sin.Horas)} horas del {sin.Fecha:dd/MM/yyyy}) no tiene asiento: o se está contabilizando ahora " +
                    "o se quedó a medias. Cuenta como ejecutada; si no hay asiento en la contabilidad, avise a Informática.");
            }
        }

        // ---------------------------------------------------------------- Adoptar un apunte hecho a mano

        /// <summary>
        /// LA REGLA de adoptar un apunte de la <see cref="CUENTA_INGRESO_SUBVENCION"/> ya contabilizado a mano (caso real: el de octubre
        /// del IMPP0108, nº orden 7147718): no se contabiliza nada. El apunte tiene que existir, ser de la empresa del proyecto, de esa
        /// cuenta y al Haber, y no estar ya en otra ejecución. Avisa si su importe no es el de la regla de tres.
        /// </summary>
        public static DecisionEjecucion DecidirAdopcion(ContextoEjecucion contexto, int proyectoId, int numeroOrden, decimal horas, int? sesiones,
            string usuario, DateTime ahora)
        {
            var decision = new DecisionEjecucion();
            FilaProyecto proyecto = contexto?.Proyecto;
            decision.Error = ValidarProyecto(proyecto, proyectoId) ?? ValidarHoras(horas, sesiones);
            if (decision.Error != null)
            {
                return decision;
            }
            FilaApunteContable apunte = contexto.Apunte;
            if (apunte == null)
            {
                decision.Error = new ErrorProyecto { Tipo = TipoErrorProyecto.NoExiste, Codigo = "APUNTE_NO_EXISTE",
                    Mensaje = $"No existe el apunte {numeroOrden} en la contabilidad de la empresa {proyecto.Empresa?.Trim()}." };
                return decision;
            }
            if (apunte.Cuenta?.Trim() != CUENTA_INGRESO_SUBVENCION)
            {
                decision.Error = ErrorProyecto.Invalido(
                    $"El apunte {numeroOrden} es de la cuenta {apunte.Cuenta?.Trim()}: solo se adoptan apuntes de la {CUENTA_INGRESO_SUBVENCION}.", "CUENTA_NO_ES_SUBVENCION");
                return decision;
            }
            decimal importe = apunte.Haber - apunte.Debe;
            if (importe <= 0)
            {
                decision.Error = ErrorProyecto.Invalido(
                    $"El apunte {numeroOrden} no está al Haber de la {CUENTA_INGRESO_SUBVENCION}: no es un ingreso que se pueda adoptar.", "APUNTE_NO_AL_HABER");
                return decision;
            }
            if (contexto.EjecucionDelApunte != null)
            {
                decision.Error = ErrorProyecto.Conflicto("APUNTE_YA_ADOPTADO", contexto.EjecucionDelApunte.ProyectoId == proyecto.Id
                    ? $"El apunte {numeroOrden} ya es la ejecución {contexto.EjecucionDelApunte.Id} de este proyecto."
                    : $"El apunte {numeroOrden} ya es la ejecución {contexto.EjecucionDelApunte.Id} de otro proyecto ({contexto.EjecucionDelApunte.ProyectoId}).");
                return decision;
            }
            List<FilaEjecucion> ejecuciones = contexto.Ejecuciones ?? new List<FilaEjecucion>();
            decimal horasYa = ejecuciones.Sum(e => e.Horas);
            decimal importeYa = ejecuciones.Sum(e => e.Importe);
            decision.Error = ValidarHorasAcumuladas(proyecto, horasYa, horas);
            if (decision.Error != null)
            {
                return decision;
            }
            decimal esperado = ImportePeriodo(proyecto.PresupuestoIngresos.Value, proyecto.HorasTotales.Value, horasYa, importeYa, horas);
            if (esperado != importe)
            {
                decision.Avisos.Add($"El apunte es de {ReglasProyectos.Euros(importe)} y por la regla de tres {Horas(horas)} horas serían {ReglasProyectos.Euros(esperado)}: " +
                    "se adopta con su importe y la próxima ejecución lo compensa (se calcula sobre lo acumulado).");
            }
            AvisoFueraDeFechas(decision.Avisos, proyecto, apunte.Fecha.Date);
            AvisoAMedias(decision.Avisos, ejecuciones);
            decision.HorasAcumuladas = horasYa + horas;
            decision.ImporteAcumulado = importeYa + importe;
            decision.Nueva = new FilaEjecucion
            {
                ProyectoId = proyecto.Id,
                Empresa = proyecto.Empresa?.Trim(),
                Fecha = apunte.Fecha.Date,
                Horas = horas,
                Sesiones = sesiones,
                Importe = importe,
                Documento = Cortar(apunte.Documento?.Trim(), LONGITUD_DOCUMENTO),
                Concepto = Cortar(apunte.Concepto?.Trim(), LONGITUD_CONCEPTO),
                Asiento = apunte.Asiento,
                NumeroOrdenApunteIngreso = apunte.NumeroOrden,
                Origen = ORIGEN_ADOPTADA,
                Usuario = usuario,
                FechaAlta = ahora
            };
            return decision;
        }

        // ---------------------------------------------------------------- El asiento

        /// <summary>Las dos líneas del asiento, calcando el de octubre: 52200000 al Debe y 74000005 al Haber.</summary>
        public static List<PreContabilidad> Lineas(FilaEjecucion ejecucion, string delegacion, string usuario, DateTime ahora) => new List<PreContabilidad>
        {
            LineaAsiento(ejecucion.Empresa, CUENTA_CONTRAPARTIDA_SUBVENCION, ejecucion.Importe, 0, ejecucion.Concepto, ejecucion.Documento, ejecucion.Fecha, delegacion, usuario, ahora),
            LineaAsiento(ejecucion.Empresa, CUENTA_INGRESO_SUBVENCION, 0, ejecucion.Importe, ejecucion.Concepto, ejecucion.Documento, ejecucion.Fecha, delegacion, usuario, ahora)
        };

        /// <summary>
        /// UNA línea de un asiento de subvenciones de proyectos (la usan las ejecuciones y la concesión, NestoAPI#901): cuenta contable,
        /// tipo de apunte 0, diario <see cref="DIARIO"/>, forma de venta VAR, sin departamento ni centro de coste, usuario del token.
        /// </summary>
        public static PreContabilidad LineaAsiento(string empresa, string cuenta, decimal debe, decimal haber, string concepto, string documento,
            DateTime fecha, string delegacion, string usuario, DateTime ahora) => new PreContabilidad
            {
                Empresa = empresa?.Trim(),
                Nº_Cuenta = cuenta,
                TipoCuenta = Constantes.Contabilidad.TiposCuenta.CUENTA_CONTABLE,
                TipoApunte = Constantes.TiposExtractoCliente.SIN_ESPECIFICAR,
                Debe = debe,
                Haber = haber,
                Concepto = Cortar(concepto, LONGITUD_CONCEPTO),
                Nº_Documento = Cortar(documento, LONGITUD_DOCUMENTO),
                Diario = DIARIO,
                Fecha = fecha.Date,
                FechaVto = fecha.Date,
                Asiento = 1,
                Asiento_Automático = true,
                Delegación = delegacion,
                FormaVenta = FORMA_VENTA,
                Departamento = null,
                CentroCoste = null,
                Usuario = Cortar(string.IsNullOrWhiteSpace(usuario) ? "NestoAPI" : usuario.Trim(), LONGITUD_USUARIO_CONTABILIDAD),
                Fecha_Modificación = ahora
            };

        /// <summary>El comentario de la imputación del apunte de ingreso al proyecto.</summary>
        public static string ComentarioImputacion(FilaEjecucion e) =>
            $"Ingreso por horas ejecutadas: {Horas(e.Horas)} horas del {e.Fecha:dd/MM/yyyy} (ejecución {e.Id}).";

        // ---------------------------------------------------------------- Respuestas

        public static EjecucionProyectoDTO Dto(FilaEjecucion e) => new EjecucionProyectoDTO
        {
            Id = e.Id,
            Fecha = e.Fecha,
            Horas = e.Horas,
            Sesiones = e.Sesiones,
            Importe = e.Importe,
            Documento = e.Documento?.Trim(),
            Concepto = e.Concepto?.Trim(),
            Asiento = e.Asiento,
            Origen = e.Origen?.Trim(),
            Usuario = e.Usuario?.Trim(),
            FechaAlta = e.FechaAlta == default ? (DateTime?)null : e.FechaAlta
        };

        public static EjecucionesProyectoDTO Resumen(FilaProyecto p, IEnumerable<FilaEjecucion> ejecuciones)
        {
            List<FilaEjecucion> lista = (ejecuciones ?? Enumerable.Empty<FilaEjecucion>()).OrderBy(e => e.Fecha).ThenBy(e => e.Id).ToList();
            decimal horas = lista.Sum(e => e.Horas);
            decimal importe = lista.Sum(e => e.Importe);
            return new EjecucionesProyectoDTO
            {
                ProyectoId = p.Id,
                Codigo = p.Codigo?.Trim(),
                Nombre = p.Nombre?.Trim(),
                PresupuestoIngresos = p.PresupuestoIngresos,
                HorasTotales = p.HorasTotales,
                SesionesTotales = p.SesionesTotales,
                HorasEjecutadas = horas,
                ImporteReconocido = importe,
                PorcentajeEjecutado = Porcentaje(horas, p.HorasTotales),
                HorasPendientes = p.HorasTotales.HasValue ? p.HorasTotales.Value - horas : (decimal?)null,
                ImportePendiente = p.PresupuestoIngresos.HasValue ? p.PresupuestoIngresos.Value - importe : (decimal?)null,
                Ejecuciones = lista.Select(Dto).ToList()
            };
        }

        /// <summary>Lo de la ejecución en la ficha del proyecto (lista y detalle).</summary>
        public static void PonerEjecucion(ProyectoDTO dto, FilaProyecto p, IEnumerable<FilaEjecucion> ejecuciones)
        {
            List<FilaEjecucion> lista = (ejecuciones ?? Enumerable.Empty<FilaEjecucion>()).ToList();
            dto.HorasTotales = p.HorasTotales;
            dto.SesionesTotales = p.SesionesTotales;
            dto.Delegacion = p.Delegacion?.Trim();
            dto.HorasEjecutadas = lista.Sum(e => e.Horas);
            dto.ImporteReconocido = lista.Sum(e => e.Importe);
            dto.PorcentajeEjecutado = Porcentaje(dto.HorasEjecutadas, p.HorasTotales);
        }

        public static ResultadoEjecucionProyectoDTO Resultado(FilaProyecto p, DecisionEjecucion d, bool ensayo)
        {
            FilaEjecucion e = d.Nueva;
            return new ResultadoEjecucionProyectoDTO
            {
                Ensayo = ensayo,
                ProyectoId = p.Id,
                Fecha = e.Fecha,
                Horas = e.Horas,
                Sesiones = e.Sesiones,
                HorasAcumuladas = d.HorasAcumuladas,
                HorasTotales = p.HorasTotales,
                PorcentajeEjecutado = Porcentaje(d.HorasAcumuladas, p.HorasTotales),
                Importe = e.Importe,
                ImporteAcumulado = d.ImporteAcumulado,
                PresupuestoIngresos = p.PresupuestoIngresos,
                ImportePendiente = p.PresupuestoIngresos.HasValue ? p.PresupuestoIngresos.Value - d.ImporteAcumulado : (decimal?)null,
                Documento = e.Documento,
                Concepto = e.Concepto,
                CuentaDebe = CUENTA_CONTRAPARTIDA_SUBVENCION,
                CuentaHaber = CUENTA_INGRESO_SUBVENCION,
                Delegacion = Delegacion(p),
                Asiento = ensayo ? null : e.Asiento,
                EjecucionId = ensayo ? (int?)null : e.Id,
                Avisos = d.Avisos.ToList()
            };
        }
    }
}
