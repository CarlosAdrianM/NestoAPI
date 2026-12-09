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
        NestoAPI#901, corte 2c (Carlos 09/12/26): IMPUTAR A UN CURSO SUBVENCIONADO EL COSTE DE SU PROFESORA EN NÓMINA (sin Excel).

        Del «Resumen Nómina» del mes, por profesora: «Coste Cargo E» (sueldo + SS de la empresa), «Coste SS Emp», «Prorrata Mes» (0 si
        cobra por horas) y «Hor. Trabajada».

            coste del mes = Coste Cargo E + prorrata        coste hora = coste del mes / horas trabajadas
            al curso      = coste hora × horas de curso del mes  (ROUND 2, lejos del cero, con la división SIN redondear)

        Se reparte en TRES apuntes de nóminas de ese mes y de la delegación de la profesora, en proporción horas de curso / horas
        trabajadas: sueldo (Coste Cargo E − SS) sobre la 64000000 «Haberes del Personal (…)», prorrata sobre la 64000000 «Prorrata Mes s
        (…)» y SS sobre la 64200000 «Coste SS empresa (…)». Cada parte se redondea a 2 decimales y el céntimo que falte o sobre para
        llegar al total redondeado va al sueldo. Ejemplo (octubre 2026): 2.153,51 / 587,41 / 261,02 / 143 h, 20 h de curso →
        219,03 + 36,51 + 82,16 = 337,70 €.

        Los apuntes se localizan por cuenta + delegación + mes + documento NOMINA, distinguiendo sueldo de prorrata por el concepto (empieza
        por «Prorrata»). Si no hay exactamente uno de cada parte que haga falta, NO se adivina: 409 APUNTES_NOMINA_DUDOSOS con los
        candidatos, y la petición admite los números de orden a mano.

        La imputación va por el camino de siempre (la regla del reparto de un apunte, ReglasProyectos.DecidirReparto): se AÑADE la parte
        de los cursos pedidos sin tocar lo de otros proyectos, sin pasar del apunte. Lo imputado se registra en
        dbo.ProyectosCostesProfesora (una fila por curso, mes y profesora, con las cifras tecleadas): así se reconoce sin fiarse del
        comentario (409 COSTE_YA_IMPUTADO salvo Sustituir) y se sabe qué parte de cada imputación viene de aquí. Si el apunte ya tiene
        imputado a ese curso algo que no viene de aquí (por ejemplo, la imputación de Eva de octubre hecha a mano), 409
        APUNTE_YA_IMPUTADO_AL_PROYECTO salvo Confirmar (y entonces se suma).
    */

    /// <summary>NestoAPI#901 corte 2c: una fila de dbo.ProyectosCostesProfesora.</summary>
    public class FilaCosteProfesora
    {
        public int Id { get; set; }
        public int ProyectoId { get; set; }
        public string Empresa { get; set; }
        /// <summary>El día 1 del mes.</summary>
        public DateTime Mes { get; set; }
        public string Profesora { get; set; }
        public string DelegacionProfesora { get; set; }
        public decimal CosteCargoEmpresa { get; set; }
        public decimal CosteSSEmpresa { get; set; }
        public decimal Prorrata { get; set; }
        public decimal HorasTrabajadas { get; set; }
        public decimal HorasCurso { get; set; }
        public decimal ImporteSueldo { get; set; }
        public decimal ImporteProrrata { get; set; }
        public decimal ImporteSS { get; set; }
        public int? NumeroOrdenSueldo { get; set; }
        public int? NumeroOrdenProrrata { get; set; }
        public int? NumeroOrdenSS { get; set; }
        public string Usuario { get; set; }
        public DateTime FechaAlta { get; set; }
        /// <summary>Solo lectura (join).</summary>
        public string CodigoProyecto { get; set; }

        public decimal Importe => ImporteSueldo + ImporteProrrata + ImporteSS;

        public FilaCosteProfesora Copia() => (FilaCosteProfesora)MemberwiseClone();

        /// <summary>Lo que esta fila puso en ese apunte (0 si no es de ninguna de sus partes).</summary>
        public decimal ParteEnApunte(int numeroOrden) =>
            (NumeroOrdenSueldo == numeroOrden ? ImporteSueldo : 0) + (NumeroOrdenProrrata == numeroOrden ? ImporteProrrata : 0) + (NumeroOrdenSS == numeroOrden ? ImporteSS : 0);

        public IEnumerable<int> Apuntes() => new[] { NumeroOrdenSueldo, NumeroOrdenProrrata, NumeroOrdenSS }.Where(o => o.HasValue).Select(o => o.Value).Distinct();
    }

    /// <summary>NestoAPI#901 corte 2c: un curso pedido.</summary>
    public class ProyectoCostePedido
    {
        public int ProyectoId { get; set; }
        public decimal? HorasCurso { get; set; }
    }

    /// <summary>NestoAPI#901 corte 2c: lo pedido (ya leído del DTO).</summary>
    public class PeticionCosteProfesora
    {
        public string Empresa { get; set; }
        public DateTime? Mes { get; set; }
        public string Profesora { get; set; }
        public string DelegacionProfesora { get; set; }
        public decimal CosteCargoEmpresa { get; set; }
        public decimal CosteSSEmpresa { get; set; }
        public decimal Prorrata { get; set; }
        public decimal HorasTrabajadas { get; set; }
        public List<ProyectoCostePedido> Proyectos { get; set; } = new List<ProyectoCostePedido>();
        public int? NumeroOrdenSueldo { get; set; }
        public int? NumeroOrdenProrrata { get; set; }
        public int? NumeroOrdenSS { get; set; }
        public bool Sustituir { get; set; }
        public bool Confirmar { get; set; }

        /// <summary>Los números de orden elegidos a mano (para leerlos aunque no casen con el filtro).</summary>
        public List<int> OrdenesAMano() => new[] { NumeroOrdenSueldo, NumeroOrdenProrrata, NumeroOrdenSS }
            .Where(o => o.HasValue && o.Value > 0).Select(o => o.Value).Distinct().ToList();
    }

    /// <summary>NestoAPI#901 corte 2c: lo que el repositorio lee (en el ensayo sin bloquear; de verdad, con el mes y los apuntes bloqueados).</summary>
    public class ContextoCosteProfesora
    {
        /// <summary>Los proyectos pedidos y los de las imputaciones de los apuntes leídos.</summary>
        public Dictionary<int, FilaProyecto> Proyectos { get; set; } = new Dictionary<int, FilaProyecto>();
        /// <summary>Las ejecuciones de los proyectos pedidos.</summary>
        public List<FilaEjecucion> Ejecuciones { get; set; } = new List<FilaEjecucion>();
        /// <summary>Los costes registrados de la empresa y el mes (de cualquier profesora y curso).</summary>
        public List<FilaCosteProfesora> Costes { get; set; } = new List<FilaCosteProfesora>();
        /// <summary>Los apuntes de la 64000000 y la 64200000 con documento NOMINA del mes (todas las delegaciones) y los pedidos a mano.</summary>
        public List<FilaApunteContable> Apuntes { get; set; } = new List<FilaApunteContable>();
        /// <summary>Las imputaciones de esos apuntes (a cualquier proyecto).</summary>
        public List<FilaImputacion> Imputaciones { get; set; } = new List<FilaImputacion>();
    }

    /// <summary>NestoAPI#901 corte 2c: lo que decide la regla (y el repositorio escribe tal cual).</summary>
    public class DecisionCosteProfesora
    {
        public ErrorProyecto Error { get; set; }
        public ResultadoCosteProfesoraDTO Resultado { get; set; }
        /// <summary>Las filas que se insertan en dbo.ProyectosCostesProfesora.</summary>
        public List<FilaCosteProfesora> Nuevos { get; set; } = new List<FilaCosteProfesora>();
        /// <summary>Las filas que se borran (Sustituir).</summary>
        public List<FilaCosteProfesora> Sustituidos { get; set; } = new List<FilaCosteProfesora>();
        /// <summary>El reparto de cada apunte que cambia (por nº de orden), decidido por ReglasProyectos.DecidirReparto.</summary>
        public SortedDictionary<int, DecisionImputaciones> Repartos { get; set; } = new SortedDictionary<int, DecisionImputaciones>();
    }

    /// <summary>NestoAPI#901 corte 2c: la parte de la nómina de cada apunte.</summary>
    public enum ParteNomina
    {
        Sueldo,
        Prorrata,
        SS
    }

    /// <summary>NestoAPI#901 corte 2c: lo que va a un curso, por partes.</summary>
    public class RepartoCalculado
    {
        public decimal Sueldo { get; set; }
        public decimal Prorrata { get; set; }
        public decimal SS { get; set; }
        public decimal Total => Sueldo + Prorrata + SS;
    }

    /// <summary>NestoAPI#901 corte 2c: LA REGLA (pura) del coste de la profesora.</summary>
    public static class ReglaCosteProfesora
    {
        public const string CUENTA_SUELDOS = "64000000";
        public const string CUENTA_SEGURIDAD_SOCIAL = "64200000";
        public const string DOCUMENTO_NOMINA = "NOMINA";
        public const string PREFIJO_PRORRATA = "Prorrata";
        /// <summary>Las horas trabajadas de un mes no pueden pasar de 31 × 24.</summary>
        public const decimal HORAS_MES_MAXIMAS = 744M;
        public const string TABLA_RASTRO = "ProyectoCosteProfesora";

        private static readonly CultureInfo ES = CultureInfo.GetCultureInfo("es-ES");

        // ---------------------------------------------------------------- Pequeñas

        /// <summary>Sin espacios alrededor ni dobles; null si viene vacía.</summary>
        public static string NormalizarProfesora(string profesora)
        {
            if (string.IsNullOrWhiteSpace(profesora))
            {
                return null;
            }
            return Regex.Replace(profesora.Trim(), @"\s+", " ");
        }

        public static bool MismaProfesora(string a, string b) =>
            string.Equals(NormalizarProfesora(a), NormalizarProfesora(b), StringComparison.OrdinalIgnoreCase);

        public static DateTime PrimerDiaMes(DateTime fecha) => new DateTime(fecha.Year, fecha.Month, 1);

        public static string TextoMes(DateTime mes) => mes.ToString("MMMM yyyy", ES);

        /// <summary>La delegación de la nómina: la de la profesora en la ficha, la del proyecto o ALC.</summary>
        public static string DelegacionPorDefecto(FilaProyecto p) =>
            !string.IsNullOrWhiteSpace(p?.DelegacionProfesora) ? p.DelegacionProfesora.Trim().ToUpperInvariant() : ReglaEjecucionProyecto.Delegacion(p);

        public static string NombreParte(ParteNomina parte) => parte == ParteNomina.Sueldo ? "Sueldo" : parte == ParteNomina.Prorrata ? "Prorrata" : "SS";

        private static string TextoParte(ParteNomina parte) => parte == ParteNomina.Sueldo ? "sueldo" : parte == ParteNomina.Prorrata ? "prorrata" : "Seguridad Social";

        /// <summary>
        /// La parte de la nómina de un apunte: la 64200000 es la SS; la 64000000 es la prorrata si el concepto empieza por «Prorrata» y
        /// el sueldo si no. Otras cuentas, null.
        /// </summary>
        public static ParteNomina? Clasificar(FilaApunteContable a)
        {
            string cuenta = a?.Cuenta?.Trim();
            if (cuenta == CUENTA_SEGURIDAD_SOCIAL)
            {
                return ParteNomina.SS;
            }
            if (cuenta == CUENTA_SUELDOS)
            {
                return (a.Concepto ?? string.Empty).Trim().StartsWith(PREFIJO_PRORRATA, StringComparison.OrdinalIgnoreCase) ? ParteNomina.Prorrata : ParteNomina.Sueldo;
            }
            return null;
        }

        /// <summary>Un apunte elegido a mano tiene que ser de la cuenta de su parte (640 para sueldo y prorrata, 642 para la SS).</summary>
        public static bool CuentaValePara(string cuenta, ParteNomina parte)
        {
            string c = cuenta?.Trim() ?? string.Empty;
            return parte == ParteNomina.SS ? c.StartsWith("642", StringComparison.Ordinal) : c.StartsWith("640", StringComparison.Ordinal);
        }

        /// <summary>
        /// LO QUE VA A UN CURSO. Cada parte = ROUND(parte × horas de curso / horas trabajadas, 2, lejos del cero) y el total =
        /// ROUND((Coste Cargo E + prorrata) × horas de curso / horas trabajadas, 2); el céntimo de diferencia va al sueldo (o a la parte
        /// mayor si no hay sueldo), para que la suma de los tres apuntes sea el total.
        /// </summary>
        public static RepartoCalculado Repartir(decimal costeCargoEmpresa, decimal costeSS, decimal prorrata, decimal horasTrabajadas, decimal horasCurso)
        {
            if (horasTrabajadas <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(horasTrabajadas));
            }
            decimal sueldo = costeCargoEmpresa - costeSS;
            var r = new RepartoCalculado
            {
                Sueldo = RoundingHelper.DosDecimalesRound(sueldo * horasCurso / horasTrabajadas),
                Prorrata = RoundingHelper.DosDecimalesRound(prorrata * horasCurso / horasTrabajadas),
                SS = RoundingHelper.DosDecimalesRound(costeSS * horasCurso / horasTrabajadas)
            };
            decimal total = RoundingHelper.DosDecimalesRound((costeCargoEmpresa + prorrata) * horasCurso / horasTrabajadas);
            decimal diferencia = total - r.Total;
            if (diferencia != 0)
            {
                if (r.Sueldo != 0 || (r.Prorrata == 0 && r.SS == 0))
                {
                    r.Sueldo += diferencia;
                }
                else if (r.SS >= r.Prorrata)
                {
                    r.SS += diferencia;
                }
                else
                {
                    r.Prorrata += diferencia;
                }
            }
            return r;
        }

        /// <summary>«Eva, octubre 2026: 20 h de 143 (coste del mes 2.414,53 €)» (como mucho 200).</summary>
        public static string Comentario(string profesora, DateTime mes, decimal horasCurso, decimal horasTrabajadas, decimal costeMes) =>
            Cortar($"{profesora}, {TextoMes(mes)}: {ReglaEjecucionProyecto.Horas(horasCurso)} h de {ReglaEjecucionProyecto.Horas(horasTrabajadas)} " +
                $"(coste del mes {ReglasProyectos.Euros(costeMes)})", ReglasProyectos.LONGITUD_COMENTARIO_IMPUTACION);

        private static string Cortar(string texto, int largo) => texto == null || texto.Length <= largo ? texto : texto.Substring(0, largo);

        private static bool DosDecimales(decimal valor) => valor == Math.Round(valor, 2);

        private static ApunteNominaDTO DtoApunte(FilaApunteContable a, ParteNomina? parte) => new ApunteNominaDTO
        {
            Parte = parte.HasValue ? NombreParte(parte.Value) : null,
            NumeroOrden = a.NumeroOrden,
            Cuenta = a.Cuenta?.Trim(),
            Concepto = a.Concepto?.Trim(),
            Fecha = a.Fecha,
            Documento = a.Documento?.Trim(),
            Delegacion = a.Delegacion?.Trim(),
            Asiento = a.Asiento,
            ImporteApunte = ReglasProyectos.ImporteApunte(a.Debe, a.Haber)
        };

        private static string TextoApunte(FilaApunteContable a) =>
            $"nº {a.NumeroOrden} ({a.Cuenta?.Trim()} «{a.Concepto?.Trim()}», {a.Delegacion?.Trim()}, {a.Fecha:dd/MM/yy}, {ReglasProyectos.Euros(ReglasProyectos.ImporteApunte(a.Debe, a.Haber))})";

        // ---------------------------------------------------------------- La regla

        /// <summary>
        /// Decide el reparto. <paramref name="ensayo"/> solo cambia una cosa: sin ninguna hora de curso, el ensayo devuelve el resultado
        /// vacío con el aviso (para que la pantalla pueda enseñarlo) y de verdad es 400 SIN_HORAS_CURSO.
        /// </summary>
        public static DecisionCosteProfesora Decidir(ContextoCosteProfesora contexto, PeticionCosteProfesora peticion, string usuario, DateTime ahora, bool ensayo)
        {
            var decision = new DecisionCosteProfesora();
            var avisos = new List<string>();
            contexto = contexto ?? new ContextoCosteProfesora();

            // 1. Lo tecleado.
            var faltas = new List<string>();
            if (peticion == null)
            {
                decision.Error = ErrorProyecto.Invalido("Faltan las cifras de la nómina y el curso.");
                return decision;
            }
            if (!peticion.Mes.HasValue)
            {
                faltas.Add("Falta el mes de la nómina.");
            }
            if (peticion.CosteCargoEmpresa <= 0 || !DosDecimales(peticion.CosteCargoEmpresa))
            {
                faltas.Add("El «Coste Cargo E» tiene que ser mayor que cero, con dos decimales como mucho.");
            }
            if (peticion.CosteSSEmpresa < 0 || !DosDecimales(peticion.CosteSSEmpresa))
            {
                faltas.Add("El «Coste SS Emp» no puede ser negativo y admite dos decimales como mucho.");
            }
            else if (peticion.CosteSSEmpresa > peticion.CosteCargoEmpresa)
            {
                faltas.Add("El «Coste SS Emp» no puede ser mayor que el «Coste Cargo E» (que ya lo incluye).");
            }
            if (peticion.Prorrata < 0 || !DosDecimales(peticion.Prorrata))
            {
                faltas.Add("La prorrata no puede ser negativa (ponga 0 si no la tiene) y admite dos decimales como mucho.");
            }
            if (peticion.HorasTrabajadas <= 0 || peticion.HorasTrabajadas > HORAS_MES_MAXIMAS || !DosDecimales(peticion.HorasTrabajadas))
            {
                faltas.Add($"Las horas trabajadas del mes tienen que ser mayores que cero y no pasar de {ReglaEjecucionProyecto.Horas(HORAS_MES_MAXIMAS)}, con dos decimales como mucho.");
            }
            List<ProyectoCostePedido> pedidos = (peticion.Proyectos ?? new List<ProyectoCostePedido>()).Where(p => p != null).ToList();
            if (pedidos.Count == 0)
            {
                faltas.Add("Diga a qué curso se imputa.");
            }
            foreach (IGrouping<int, ProyectoCostePedido> repetido in pedidos.GroupBy(p => p.ProyectoId).Where(g => g.Count() > 1))
            {
                faltas.Add($"El proyecto {repetido.Key} sale {repetido.Count()} veces: ponga sus horas una sola vez.");
            }
            foreach (ProyectoCostePedido p in pedidos.Where(p => p.HorasCurso.HasValue))
            {
                if (p.HorasCurso.Value < 0 || !DosDecimales(p.HorasCurso.Value))
                {
                    faltas.Add($"Las horas de curso del proyecto {p.ProyectoId} no pueden ser negativas y admiten dos decimales como mucho.");
                }
            }
            if (new[] { peticion.NumeroOrdenSueldo, peticion.NumeroOrdenProrrata, peticion.NumeroOrdenSS }.Any(o => o.HasValue && o.Value <= 0))
            {
                faltas.Add("Los números de orden de los apuntes tienen que ser mayores que cero.");
            }
            List<int> aMano = new[] { peticion.NumeroOrdenSueldo, peticion.NumeroOrdenProrrata, peticion.NumeroOrdenSS }.Where(o => o.HasValue).Select(o => o.Value).ToList();
            if (aMano.Count != aMano.Distinct().Count())
            {
                faltas.Add("El mismo apunte no puede ser a la vez de dos partes de la nómina.");
            }
            if (faltas.Any())
            {
                decision.Error = ErrorProyecto.Invalido(string.Join(" ", faltas));
                return decision;
            }
            string empresa = string.IsNullOrWhiteSpace(peticion.Empresa) ? Constantes.Empresas.EMPRESA_POR_DEFECTO : peticion.Empresa.Trim();
            DateTime mes = PrimerDiaMes(peticion.Mes.Value);
            DateTime finMes = mes.AddMonths(1);

            // 2. Los cursos.
            var proyectos = new List<FilaProyecto>();
            foreach (ProyectoCostePedido p in pedidos)
            {
                if (!contexto.Proyectos.TryGetValue(p.ProyectoId, out FilaProyecto proyecto) || proyecto == null)
                {
                    decision.Error = ErrorProyecto.NoExiste($"No existe el proyecto {p.ProyectoId}.");
                    return decision;
                }
                if (!string.Equals(proyecto.Empresa?.Trim(), empresa, StringComparison.OrdinalIgnoreCase))
                {
                    decision.Error = ErrorProyecto.Invalido($"El proyecto {proyecto.Codigo} es de la empresa {proyecto.Empresa?.Trim()}, no de la {empresa}.");
                    return decision;
                }
                if (ReglasProyectos.NormalizarTipo(proyecto.Tipo) != "CursoSEPE")
                {
                    decision.Error = ErrorProyecto.Conflicto("NO_ES_CURSO_SUBVENCIONADO",
                        $"El proyecto {proyecto.Codigo} no es un curso subvencionado (es {proyecto.Tipo}): el coste de la profesora solo se imputa a los cursos.");
                    return decision;
                }
                if (proyecto.EstaCerrado)
                {
                    decision.Error = ErrorProyecto.Conflicto("PROYECTO_CERRADO", $"El proyecto {proyecto.Codigo} está cerrado: no admite imputaciones nuevas.");
                    return decision;
                }
                proyectos.Add(proyecto);
            }

            // 3. La profesora y la delegación de su nómina.
            string profesora = NormalizarProfesora(peticion.Profesora);
            List<string> deLasFichas = proyectos.Select(p => NormalizarProfesora(p.Profesora)).Where(n => n != null)
                .GroupBy(n => n, StringComparer.OrdinalIgnoreCase).Select(g => g.First()).ToList();
            if (profesora == null)
            {
                if (deLasFichas.Count == 0)
                {
                    decision.Error = ErrorProyecto.Invalido("Falta el nombre de la profesora (escríbalo, o póngalo en la ficha del curso).", "FALTA_PROFESORA");
                    return decision;
                }
                if (deLasFichas.Count > 1)
                {
                    decision.Error = ErrorProyecto.Invalido($"Los cursos tienen profesoras distintas ({string.Join(", ", deLasFichas)}): diga de cuál es la nómina.", "FALTA_PROFESORA");
                    return decision;
                }
                profesora = deLasFichas[0];
            }
            if (profesora.Length > ReglasProyectos.LONGITUD_PROFESORA)
            {
                decision.Error = ErrorProyecto.Invalido($"El nombre de la profesora tiene como mucho {ReglasProyectos.LONGITUD_PROFESORA} caracteres.");
                return decision;
            }
            foreach (FilaProyecto p in proyectos.Where(p => NormalizarProfesora(p.Profesora) != null && !MismaProfesora(p.Profesora, profesora)))
            {
                avisos.Add($"En la ficha del curso {p.Codigo} la profesora es {NormalizarProfesora(p.Profesora)}, no {profesora}: revise que la nómina es la buena.");
            }
            string delegacion = string.IsNullOrWhiteSpace(peticion.DelegacionProfesora) ? null : peticion.DelegacionProfesora.Trim().ToUpperInvariant();
            if (delegacion == null)
            {
                List<string> delegaciones = proyectos.Select(DelegacionPorDefecto).Distinct().ToList();
                if (delegaciones.Count > 1)
                {
                    decision.Error = ErrorProyecto.Invalido($"Los cursos son de delegaciones distintas ({string.Join(", ", delegaciones)}): diga de qué delegación es la nómina de la profesora.");
                    return decision;
                }
                delegacion = delegaciones[0];
            }
            if (delegacion.Length > ReglasProyectos.LONGITUD_DELEGACION)
            {
                decision.Error = ErrorProyecto.Invalido($"La delegación tiene como mucho {ReglasProyectos.LONGITUD_DELEGACION} caracteres (ALG, REI, ALC).");
                return decision;
            }

            // 4. Las horas de curso de cada uno: las pedidas o las de las ejecuciones del mes.
            var horas = new Dictionary<int, decimal>();
            var horasEjecuciones = new Dictionary<int, decimal>();
            foreach (ProyectoCostePedido p in pedidos)
            {
                FilaProyecto proyecto = contexto.Proyectos[p.ProyectoId];
                decimal deEjecuciones = contexto.Ejecuciones.Where(e => e.ProyectoId == p.ProyectoId && e.Fecha >= mes && e.Fecha < finMes).Sum(e => e.Horas);
                horasEjecuciones[p.ProyectoId] = deEjecuciones;
                decimal h = p.HorasCurso ?? deEjecuciones;
                horas[p.ProyectoId] = h;
                if (h == 0)
                {
                    avisos.Add($"El curso {proyecto.Codigo} no tiene horas registradas en {TextoMes(mes)}: escriba las horas de curso del mes (o registre antes las horas ejecutadas).");
                }
                else if (p.HorasCurso.HasValue && deEjecuciones > 0 && p.HorasCurso.Value != deEjecuciones)
                {
                    avisos.Add($"El curso {proyecto.Codigo} tiene registradas {ReglaEjecucionProyecto.Horas(deEjecuciones)} h en {TextoMes(mes)} y se imputan {ReglaEjecucionProyecto.Horas(h)}.");
                }
                else if (p.HorasCurso.HasValue && deEjecuciones == 0)
                {
                    avisos.Add($"El curso {proyecto.Codigo} no tiene horas ejecutadas registradas en {TextoMes(mes)}: se imputan las {ReglaEjecucionProyecto.Horas(h)} h escritas.");
                }
                if (mes.AddMonths(1).AddDays(-1) < proyecto.FechaDesde.Date || (proyecto.FechaHasta.HasValue && mes > proyecto.FechaHasta.Value.Date))
                {
                    avisos.Add($"{TextoMes(mes)} cae fuera de las fechas del curso {proyecto.Codigo}. Se imputa igual.");
                }
            }
            List<FilaProyecto> conHoras = proyectos.Where(p => horas[p.Id] > 0).ToList();

            // 5. Lo ya registrado de esa profesora ese mes: repetidos y horas de más.
            List<FilaCosteProfesora> dePara = contexto.Costes.Where(c => string.Equals(c.Empresa?.Trim(), empresa, StringComparison.OrdinalIgnoreCase)
                && c.Mes == mes && MismaProfesora(c.Profesora, profesora)).ToList();
            foreach (FilaProyecto p in proyectos)
            {
                FilaCosteProfesora ya = dePara.FirstOrDefault(c => c.ProyectoId == p.Id);
                if (ya == null)
                {
                    continue;
                }
                if (!peticion.Sustituir)
                {
                    decision.Error = ErrorProyecto.Conflicto("COSTE_YA_IMPUTADO",
                        $"El curso {p.Codigo} ya tiene imputado el coste de {ya.Profesora} de {TextoMes(mes)}: {ReglasProyectos.Euros(ya.Importe)} " +
                        $"({ReglaEjecucionProyecto.Horas(ya.HorasCurso)} h de {ReglaEjecucionProyecto.Horas(ya.HorasTrabajadas)}, por {ya.Usuario} el {ya.FechaAlta:dd/MM/yyyy}). " +
                        "Si hay que cambiarlo, márquelo para sustituir.");
                    return decision;
                }
                decision.Sustituidos.Add(ya);
            }
            List<FilaCosteProfesora> otros = dePara.Where(c => !decision.Sustituidos.Contains(c) && !proyectos.Any(p => p.Id == c.ProyectoId)).ToList();
            decimal horasOtros = otros.Sum(c => c.HorasCurso);
            decimal horasPedidas = conHoras.Sum(p => horas[p.Id]);
            if (horasPedidas + horasOtros > peticion.HorasTrabajadas)
            {
                decision.Error = ErrorProyecto.Conflicto("HORAS_DE_MAS",
                    $"Las horas de curso ({ReglaEjecucionProyecto.Horas(horasPedidas)}" +
                    (horasOtros > 0 ? $" más {ReglaEjecucionProyecto.Horas(horasOtros)} ya imputadas a {string.Join(", ", otros.Select(o => o.CodigoProyecto ?? o.ProyectoId.ToString(CultureInfo.InvariantCulture)))}" : string.Empty) +
                    $") pasan de las {ReglaEjecucionProyecto.Horas(peticion.HorasTrabajadas)} horas trabajadas de la nómina de {profesora}.");
                return decision;
            }
            foreach (FilaCosteProfesora o in otros.Where(o => o.HorasTrabajadas != peticion.HorasTrabajadas || o.CosteCargoEmpresa != peticion.CosteCargoEmpresa
                || o.CosteSSEmpresa != peticion.CosteSSEmpresa || o.Prorrata != peticion.Prorrata))
            {
                avisos.Add($"Para el curso {o.CodigoProyecto ?? o.ProyectoId.ToString(CultureInfo.InvariantCulture)} la nómina de {o.Profesora} de {TextoMes(mes)} se registró con otras cifras " +
                    $"({ReglasProyectos.Euros(o.CosteCargoEmpresa)}, SS {ReglasProyectos.Euros(o.CosteSSEmpresa)}, prorrata {ReglasProyectos.Euros(o.Prorrata)}, " +
                    $"{ReglaEjecucionProyecto.Horas(o.HorasTrabajadas)} h): revise cuál es la buena.");
            }

            // 6. El cálculo.
            decimal costeMes = peticion.CosteCargoEmpresa + peticion.Prorrata;
            var calculos = conHoras.ToDictionary(p => p.Id, p => Repartir(peticion.CosteCargoEmpresa, peticion.CosteSSEmpresa, peticion.Prorrata, peticion.HorasTrabajadas, horas[p.Id]));
            var resultado = new ResultadoCosteProfesoraDTO
            {
                Ensayo = ensayo,
                Empresa = empresa,
                Mes = mes,
                Profesora = profesora,
                DelegacionProfesora = delegacion,
                CosteCargoEmpresa = peticion.CosteCargoEmpresa,
                CosteSSEmpresa = peticion.CosteSSEmpresa,
                Prorrata = peticion.Prorrata,
                HorasTrabajadas = peticion.HorasTrabajadas,
                CosteMes = costeMes,
                Sueldo = peticion.CosteCargoEmpresa - peticion.CosteSSEmpresa,
                CosteHora = Math.Round(costeMes / peticion.HorasTrabajadas, 4, MidpointRounding.AwayFromZero)
            };
            decision.Resultado = resultado;
            if (conHoras.Count == 0)
            {
                if (!ensayo)
                {
                    decision.Error = ErrorProyecto.Invalido($"Ningún curso tiene horas de curso en {TextoMes(mes)}: escriba las horas.", "SIN_HORAS_CURSO");
                    return decision;
                }
                resultado.Proyectos = proyectos.Select(p => new RepartoCosteProfesoraDTO { ProyectoId = p.Id, Codigo = p.Codigo, HorasEjecuciones = horasEjecuciones[p.Id] }).ToList();
                resultado.Avisos = avisos;
                return decision;
            }

            // 7. Los apuntes: uno de cada parte que haga falta, o el elegido a mano.
            var totales = new Dictionary<ParteNomina, decimal>
            {
                [ParteNomina.Sueldo] = calculos.Values.Sum(c => c.Sueldo),
                [ParteNomina.Prorrata] = calculos.Values.Sum(c => c.Prorrata),
                [ParteNomina.SS] = calculos.Values.Sum(c => c.SS)
            };
            var elegidos = new Dictionary<ParteNomina, FilaApunteContable>();
            var dudas = new List<string>();
            var candidatos = new List<ApunteNominaDTO>();
            foreach (ParteNomina parte in new[] { ParteNomina.Sueldo, ParteNomina.Prorrata, ParteNomina.SS })
            {
                if (totales[parte] == 0)
                {
                    continue;
                }
                int? aManoParte = parte == ParteNomina.Sueldo ? peticion.NumeroOrdenSueldo : parte == ParteNomina.Prorrata ? peticion.NumeroOrdenProrrata : peticion.NumeroOrdenSS;
                if (aManoParte.HasValue)
                {
                    FilaApunteContable a = contexto.Apuntes.FirstOrDefault(x => x.NumeroOrden == aManoParte.Value && string.Equals(x.Empresa?.Trim(), empresa, StringComparison.OrdinalIgnoreCase));
                    if (a == null)
                    {
                        decision.Error = ErrorProyecto.NoExiste($"No existe el apunte {aManoParte.Value} en la empresa {empresa} (elegido para {TextoParte(parte)}).");
                        return decision;
                    }
                    if (!CuentaValePara(a.Cuenta, parte))
                    {
                        decision.Error = ErrorProyecto.Invalido($"El apunte {a.NumeroOrden} es de la cuenta {a.Cuenta?.Trim()}: para {TextoParte(parte)} tiene que ser de la " +
                            $"{(parte == ParteNomina.SS ? "642" : "640")}.", "APUNTE_NO_ES_DE_NOMINA");
                        return decision;
                    }
                    if (a.Fecha < mes || a.Fecha >= finMes || !string.Equals(a.Delegacion?.Trim(), delegacion, StringComparison.OrdinalIgnoreCase)
                        || !string.Equals(a.Documento?.Trim(), DOCUMENTO_NOMINA, StringComparison.OrdinalIgnoreCase))
                    {
                        avisos.Add($"El apunte de {TextoParte(parte)} elegido a mano es {TextoApunte(a)}, documento {a.Documento?.Trim()}: no es de nóminas de {TextoMes(mes)} en {delegacion}. Se usa igual.");
                    }
                    if (a.Debe < a.Haber)
                    {
                        avisos.Add($"El apunte {a.NumeroOrden} está en el Haber: lo imputado se restará de los gastos del curso.");
                    }
                    elegidos[parte] = a;
                    continue;
                }
                List<FilaApunteContable> delMes = contexto.Apuntes.Where(x => string.Equals(x.Empresa?.Trim(), empresa, StringComparison.OrdinalIgnoreCase)
                    && x.Fecha >= mes && x.Fecha < finMes && Clasificar(x) == parte && x.Debe > x.Haber
                    && string.Equals(x.Documento?.Trim(), DOCUMENTO_NOMINA, StringComparison.OrdinalIgnoreCase)).ToList();
                List<FilaApunteContable> deLaDelegacion = delMes.Where(x => string.Equals(x.Delegacion?.Trim(), delegacion, StringComparison.OrdinalIgnoreCase)).ToList();
                if (deLaDelegacion.Count == 1)
                {
                    elegidos[parte] = deLaDelegacion[0];
                    continue;
                }
                if (deLaDelegacion.Count > 1)
                {
                    dudas.Add($"hay {deLaDelegacion.Count} de {TextoParte(parte)} en {delegacion} ({string.Join("; ", deLaDelegacion.Select(TextoApunte))})");
                    candidatos.AddRange(deLaDelegacion.Select(x => DtoApunte(x, parte)));
                }
                else
                {
                    dudas.Add($"no hay ninguno de {TextoParte(parte)} en {delegacion}" +
                        (delMes.Count > 0 ? $" (en otras delegaciones: {string.Join("; ", delMes.Select(TextoApunte))})" : string.Empty));
                    candidatos.AddRange(delMes.Select(x => DtoApunte(x, parte)));
                }
            }
            if (dudas.Any())
            {
                decision.Error = ErrorProyecto.Conflicto("APUNTES_NOMINA_DUDOSOS",
                    $"No encuentro sin dudas los apuntes de nóminas de {TextoMes(mes)} (cuentas {CUENTA_SUELDOS} y {CUENTA_SEGURIDAD_SOCIAL}, documento {DOCUMENTO_NOMINA}): " +
                    string.Join("; y ", dudas) + ". Elija el número de orden de cada uno.");
                decision.Error.Candidatos = candidatos;
                return decision;
            }

            // 8. Lo que va a cada apunte: la parte nueva de cada curso, más lo que ya tuviera ese curso en el apunte (menos lo sustituido).
            var nuevas = new Dictionary<int, Dictionary<int, decimal>>(); // apunte → (proyecto → importe nuevo)
            foreach (FilaProyecto p in conHoras)
            {
                RepartoCalculado c = calculos[p.Id];
                foreach (KeyValuePair<ParteNomina, FilaApunteContable> e in elegidos)
                {
                    decimal importe = e.Key == ParteNomina.Sueldo ? c.Sueldo : e.Key == ParteNomina.Prorrata ? c.Prorrata : c.SS;
                    if (importe == 0)
                    {
                        continue;
                    }
                    if (!nuevas.TryGetValue(e.Value.NumeroOrden, out Dictionary<int, decimal> porProyecto))
                    {
                        nuevas[e.Value.NumeroOrden] = porProyecto = new Dictionary<int, decimal>();
                    }
                    porProyecto[p.Id] = (porProyecto.TryGetValue(p.Id, out decimal ya) ? ya : 0) + importe;
                }
            }
            var comentarios = conHoras.ToDictionary(p => p.Id, p => Comentario(profesora, mes, horas[p.Id], peticion.HorasTrabajadas, costeMes));
            List<int> apuntesTocados = nuevas.Keys.Concat(decision.Sustituidos.SelectMany(s => s.Apuntes())).Distinct().OrderBy(o => o).ToList();
            var manuales = new List<string>();
            var sinPendiente = new List<string>();
            var aplicar = new List<Tuple<FilaApunteContable, List<ImputacionPedida>, List<FilaImputacion>>>();
            foreach (int orden in apuntesTocados)
            {
                FilaApunteContable apunte = contexto.Apuntes.FirstOrDefault(a => a.NumeroOrden == orden && string.Equals(a.Empresa?.Trim(), empresa, StringComparison.OrdinalIgnoreCase));
                if (apunte == null)
                {
                    // Solo puede pasar con un apunte de un coste sustituido que ya no está en la contabilidad.
                    avisos.Add($"El apunte {orden} del coste que se sustituye ya no está en la contabilidad: su imputación no se toca (quítela desde «Apuntes» si sobra).");
                    continue;
                }
                List<FilaImputacion> actuales = contexto.Imputaciones.Where(i => i.NumeroOrdenApunte == orden).ToList();
                Dictionary<int, decimal> nuevasApunte = nuevas.TryGetValue(orden, out Dictionary<int, decimal> n) ? n : new Dictionary<int, decimal>();
                List<int> nuestros = nuevasApunte.Keys.Concat(decision.Sustituidos.Where(s => s.Apuntes().Contains(orden)).Select(s => s.ProyectoId)).Distinct().ToList();
                var pedidas = new List<ImputacionPedida>();
                decimal deOtros = 0;
                foreach (FilaImputacion a in actuales.Where(a => !nuestros.Contains(a.ProyectoId)))
                {
                    pedidas.Add(new ImputacionPedida { ProyectoId = a.ProyectoId, Importe = a.Importe, Comentario = a.Comentario });
                    deOtros += a.Importe;
                }
                decimal bases = 0;
                decimal nuevoTotal = 0;
                foreach (int proyectoId in nuestros)
                {
                    FilaImputacion actual = actuales.FirstOrDefault(a => a.ProyectoId == proyectoId);
                    decimal existente = actual?.Importe ?? 0;
                    decimal sustituido = decision.Sustituidos.Where(s => s.ProyectoId == proyectoId).Sum(s => s.ParteEnApunte(orden));
                    // Lo que ya explican otros costes registrados de este curso (otra profesora del mismo curso y mes, por ejemplo).
                    decimal registrado = contexto.Costes.Where(c => c.ProyectoId == proyectoId && !decision.Sustituidos.Contains(c)).Sum(c => c.ParteEnApunte(orden));
                    decimal baseProyecto = existente - sustituido;
                    if (baseProyecto < 0)
                    {
                        avisos.Add($"La imputación del apunte {orden} al proyecto {contexto.Proyectos[proyectoId].Codigo} se cambió a mano después de registrar el coste: se rehace con lo de ahora.");
                        baseProyecto = 0;
                    }
                    decimal nuevo = nuevasApunte.TryGetValue(proyectoId, out decimal v) ? v : 0;
                    if (nuevo > 0 && baseProyecto - registrado > 0.005M && !peticion.Confirmar)
                    {
                        manuales.Add($"el apunte {TextoApunte(apunte)} ya tiene imputados {ReglasProyectos.Euros(baseProyecto)} al curso {contexto.Proyectos[proyectoId].Codigo}" +
                            (string.IsNullOrWhiteSpace(actual?.Comentario) ? string.Empty : $" («{actual.Comentario.Trim()}»)"));
                    }
                    decimal objetivo = baseProyecto + nuevo;
                    bases += baseProyecto;
                    nuevoTotal += nuevo;
                    if (objetivo <= 0)
                    {
                        continue; // se quita la imputación de este curso
                    }
                    string comentario;
                    if (nuevo == 0)
                    {
                        comentario = actual?.Comentario;
                    }
                    else if (baseProyecto == 0 || string.IsNullOrWhiteSpace(actual?.Comentario))
                    {
                        comentario = comentarios[proyectoId];
                    }
                    else
                    {
                        comentario = Cortar(actual.Comentario.Trim() + " | " + comentarios[proyectoId], ReglasProyectos.LONGITUD_COMENTARIO_IMPUTACION);
                    }
                    pedidas.Add(new ImputacionPedida { ProyectoId = proyectoId, Importe = objetivo, Comentario = comentario });
                }
                decimal importeApunte = ReglasProyectos.ImporteApunte(apunte.Debe, apunte.Haber);
                decimal disponible = importeApunte - deOtros - bases;
                if (nuevoTotal > disponible + ReglasProyectos.TOLERANCIA)
                {
                    sinPendiente.Add($"en el apunte {TextoApunte(apunte)} quedan {ReglasProyectos.Euros(Math.Max(0, disponible))} sin imputar y esta imputación necesita {ReglasProyectos.Euros(nuevoTotal)}");
                }
                aplicar.Add(Tuple.Create(apunte, pedidas, actuales));
                if (nuevasApunte.Count > 0)
                {
                    ParteNomina? parte = elegidos.Where(e => e.Value.NumeroOrden == orden).Select(e => (ParteNomina?)e.Key).FirstOrDefault();
                    ApunteNominaDTO dto = DtoApunte(apunte, parte);
                    dto.ImputadoAntes = actuales.Sum(a => a.Importe);
                    dto.Importe = nuevoTotal;
                    dto.PendienteDespues = importeApunte - deOtros - bases - nuevoTotal;
                    resultado.Apuntes.Add(dto);
                }
            }
            if (manuales.Any())
            {
                decision.Error = ErrorProyecto.Conflicto("APUNTE_YA_IMPUTADO_AL_PROYECTO",
                    "Ojo: " + string.Join("; y ", manuales) + ". Si es este mismo coste imputado a mano, no lo vuelva a imputar; si es otra cosa, confirme y se sumará.");
                return decision;
            }
            if (sinPendiente.Any())
            {
                decision.Error = ErrorProyecto.Conflicto("PASA_DEL_PENDIENTE", "No cabe: " + string.Join("; y ", sinPendiente) + ".");
                return decision;
            }
            foreach (Tuple<FilaApunteContable, List<ImputacionPedida>, List<FilaImputacion>> t in aplicar)
            {
                var contextoApunte = new ContextoImputacionApunte { Apunte = t.Item1, Actuales = t.Item3 };
                foreach (int id in t.Item3.Select(a => a.ProyectoId).Concat(t.Item2.Select(p => p.ProyectoId)).Distinct())
                {
                    if (contexto.Proyectos.TryGetValue(id, out FilaProyecto p))
                    {
                        contextoApunte.Proyectos[id] = p;
                    }
                }
                DecisionImputaciones reparto = ReglasProyectos.DecidirReparto(contextoApunte, t.Item1.NumeroOrden, null, t.Item2, usuario, ahora);
                if (reparto.Error != null)
                {
                    decision.Error = reparto.Error;
                    return decision;
                }
                foreach (string aviso in reparto.Avisos.Where(a => !avisos.Contains(a)))
                {
                    avisos.Add(aviso);
                }
                if (!reparto.SinCambios)
                {
                    decision.Repartos[t.Item1.NumeroOrden] = reparto;
                }
            }

            // 9. Las filas nuevas y el resultado.
            foreach (FilaProyecto p in proyectos)
            {
                var dto = new RepartoCosteProfesoraDTO
                {
                    ProyectoId = p.Id,
                    Codigo = p.Codigo,
                    HorasCurso = horas[p.Id],
                    HorasEjecuciones = horasEjecuciones[p.Id],
                    Sustituye = decision.Sustituidos.Any(s => s.ProyectoId == p.Id)
                };
                if (calculos.TryGetValue(p.Id, out RepartoCalculado c))
                {
                    dto.Importe = c.Total;
                    dto.ImporteSueldo = c.Sueldo;
                    dto.ImporteProrrata = c.Prorrata;
                    dto.ImporteSS = c.SS;
                    dto.Comentario = comentarios[p.Id];
                    decision.Nuevos.Add(new FilaCosteProfesora
                    {
                        ProyectoId = p.Id,
                        Empresa = empresa,
                        Mes = mes,
                        Profesora = profesora,
                        DelegacionProfesora = delegacion,
                        CosteCargoEmpresa = peticion.CosteCargoEmpresa,
                        CosteSSEmpresa = peticion.CosteSSEmpresa,
                        Prorrata = peticion.Prorrata,
                        HorasTrabajadas = peticion.HorasTrabajadas,
                        HorasCurso = horas[p.Id],
                        ImporteSueldo = c.Sueldo,
                        ImporteProrrata = c.Prorrata,
                        ImporteSS = c.SS,
                        NumeroOrdenSueldo = c.Sueldo != 0 && elegidos.ContainsKey(ParteNomina.Sueldo) ? elegidos[ParteNomina.Sueldo].NumeroOrden : (int?)null,
                        NumeroOrdenProrrata = c.Prorrata != 0 && elegidos.ContainsKey(ParteNomina.Prorrata) ? elegidos[ParteNomina.Prorrata].NumeroOrden : (int?)null,
                        NumeroOrdenSS = c.SS != 0 && elegidos.ContainsKey(ParteNomina.SS) ? elegidos[ParteNomina.SS].NumeroOrden : (int?)null,
                        Usuario = usuario,
                        FechaAlta = ahora,
                        CodigoProyecto = p.Codigo
                    });
                }
                resultado.Proyectos.Add(dto);
            }
            foreach (FilaProyecto p in proyectos.Where(p => horas[p.Id] == 0 && decision.Sustituidos.Any(s => s.ProyectoId == p.Id)))
            {
                avisos.Add($"El coste registrado del curso {p.Codigo} se quita (ahora tiene 0 horas).");
            }
            resultado.Total = resultado.Proyectos.Sum(p => p.Importe);
            resultado.Avisos = avisos;
            return decision;
        }

        // ---------------------------------------------------------------- DTO

        public static CosteProfesoraDTO Dto(FilaCosteProfesora c) => new CosteProfesoraDTO
        {
            Id = c.Id,
            ProyectoId = c.ProyectoId,
            Mes = c.Mes,
            Profesora = c.Profesora,
            DelegacionProfesora = c.DelegacionProfesora,
            CosteCargoEmpresa = c.CosteCargoEmpresa,
            CosteSSEmpresa = c.CosteSSEmpresa,
            Prorrata = c.Prorrata,
            HorasTrabajadas = c.HorasTrabajadas,
            HorasCurso = c.HorasCurso,
            CosteHora = c.HorasTrabajadas > 0 ? Math.Round((c.CosteCargoEmpresa + c.Prorrata) / c.HorasTrabajadas, 4, MidpointRounding.AwayFromZero) : 0,
            Importe = c.Importe,
            ImporteSueldo = c.ImporteSueldo,
            ImporteProrrata = c.ImporteProrrata,
            ImporteSS = c.ImporteSS,
            NumeroOrdenSueldo = c.NumeroOrdenSueldo,
            NumeroOrdenProrrata = c.NumeroOrdenProrrata,
            NumeroOrdenSS = c.NumeroOrdenSS,
            Usuario = c.Usuario,
            FechaAlta = c.FechaAlta == default ? (DateTime?)null : c.FechaAlta
        };

        /// <summary>GET api/Proyectos/{id}/CostesProfesora: lo registrado y las horas de las ejecuciones por mes.</summary>
        public static CostesProfesoraProyectoDTO Resumen(FilaProyecto p, IEnumerable<FilaCosteProfesora> costes, IEnumerable<FilaEjecucion> ejecuciones)
        {
            List<FilaCosteProfesora> lista = (costes ?? Enumerable.Empty<FilaCosteProfesora>()).OrderBy(c => c.Mes).ThenBy(c => c.Profesora).ToList();
            return new CostesProfesoraProyectoDTO
            {
                ProyectoId = p.Id,
                Codigo = p.Codigo,
                Profesora = NormalizarProfesora(p.Profesora),
                DelegacionProfesora = DelegacionPorDefecto(p),
                HorasTotales = p.HorasTotales,
                Costes = lista.Select(Dto).ToList(),
                HorasPorMes = (ejecuciones ?? Enumerable.Empty<FilaEjecucion>()).GroupBy(e => PrimerDiaMes(e.Fecha)).OrderBy(g => g.Key)
                    .Select(g => new HorasMesProyectoDTO { Mes = g.Key, Horas = g.Sum(e => e.Horas) }).ToList(),
                TotalImputado = lista.Sum(c => c.Importe)
            };
        }

        /// <summary>La profesora en la ficha del proyecto (lista y detalle).</summary>
        public static void PonerProfesora(ProyectoDTO dto, FilaProyecto p)
        {
            dto.Profesora = NormalizarProfesora(p.Profesora);
            dto.DelegacionProfesora = string.IsNullOrWhiteSpace(p.DelegacionProfesora) ? null : p.DelegacionProfesora.Trim();
        }
    }
}
