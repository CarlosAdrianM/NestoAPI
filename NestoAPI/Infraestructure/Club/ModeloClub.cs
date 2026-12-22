using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace NestoAPI.Infraestructure.Club
{
    // ------------------------------------------------------------------------------------------------------------------
    // NestoAPI#918, corte 1 (Carlos 09/12/26): club de clientas Oro y Platino, en vigor el 01/01/2027.
    // La documentación (reglas, tablas, endpoints, decisiones) está en docs/claude/club-oro-platino.md.
    // ------------------------------------------------------------------------------------------------------------------

    /// <summary>Los niveles del club. El orden importa: Platino &gt; Oro &gt; Ninguno.</summary>
    public enum NivelClub
    {
        Ninguno = 0,
        Oro = 1,
        Platino = 2
    }

    /// <summary>Quién da el visto bueno de una clienta: Alberto (vendedores de calle) o Manuel (vendedor telefónico, estado 9).</summary>
    public static class AprobadoresClub
    {
        public const string CALLE = "Calle";
        public const string TELEFONO = "Telefono";

        public static bool EsValido(string valor) =>
            string.Equals(valor?.Trim(), CALLE, StringComparison.OrdinalIgnoreCase)
            || string.Equals(valor?.Trim(), TELEFONO, StringComparison.OrdinalIgnoreCase);

        public static string Normalizar(string valor) =>
            string.Equals(valor?.Trim(), TELEFONO, StringComparison.OrdinalIgnoreCase) ? TELEFONO
            : string.Equals(valor?.Trim(), CALLE, StringComparison.OrdinalIgnoreCase) ? CALLE : null;
    }

    public static class TiposPropuestaClub
    {
        public const string ALTA = "Alta";
        public const string SUBIDA = "Subida";
        public const string BAJADA = "Bajada";
        public const string SALIDA = "Salida";
    }

    public static class EstadosPropuestaClub
    {
        public const string PENDIENTE = "Pendiente";
        public const string APROBADA = "Aprobada";
        public const string RECHAZADA = "Rechazada";
        public const string CADUCADA = "Caducada";
    }

    public static class CausasPropuestaClub
    {
        public const string COMPRAS = "Compras";
        public const string IMPAGADOS = "Impagados";
    }

    /// <summary>Cada trimestre se sube (enero, abril, julio y octubre); en la de enero, el cierre del año, además se baja.</summary>
    public static class RevisionesClub
    {
        public const string TRIMESTRAL = "Trimestral";
        public const string CIERRE_ANIO = "CierreAnio";

        public static string Normalizar(string valor) =>
            string.Equals(valor?.Trim(), CIERRE_ANIO, StringComparison.OrdinalIgnoreCase) ? CIERRE_ANIO
            : string.Equals(valor?.Trim(), TRIMESTRAL, StringComparison.OrdinalIgnoreCase) ? TRIMESTRAL : null;
    }

    /// <summary>Tipos del historial (dbo.ClubHistorial.Tipo).</summary>
    public static class TiposHistorialClub
    {
        public const string ALTA = "Alta";
        public const string SUBIDA = "Subida";
        public const string BAJADA = "Bajada";
        public const string SALIDA = "Salida";
        public const string EXCEPCION = "Excepcion";
        /// <summary>Se rechazó su bajada o salida sin llegar al mínimo: sigue, como excepción.</summary>
        public const string MANTENIDA = "Mantenida";
    }

    /// <summary>
    /// Los parámetros del club: todos son DATOS en ParametrosUsuario «(defecto)», empresa 1 (los mínimos suben cada año con el IPC).
    /// Sin fila o mal escritos, el valor por defecto. El interruptor <see cref="CLAVE_ACTIVO"/> solo se enciende con «1».
    /// </summary>
    public class ParametrosClub
    {
        public const string CLAVE_ACTIVO = "Club.Activo";
        public const string CLAVE_FECHA_VIGOR = "Club.FechaVigor";
        public const string CLAVE_MINIMO_PLATINO = "Club.MinimoPlatino";
        public const string CLAVE_MINIMO_ORO = "Club.MinimoOro";
        public const string CLAVE_PORCENTAJE_SALIDA = "Club.PorcentajeSalida";
        public const string CLAVE_CERCA_DE_ORO = "Club.CercaDeOro";
        public const string CLAVE_TOPE_EXCEPCIONES = "Club.TopeExcepciones";
        public const string CLAVE_IMPAGADOS_SALIDA = "Club.ImpagadosSalida";
        public const string CLAVE_MESES_IMPAGADOS = "Club.MesesImpagados";
        public const string CLAVE_DIAS_SUSPENSION = "Club.DiasSuspension";
        public const string CLAVE_DIAS_AVISO_IMPAGADO = "Club.DiasAvisoImpagado";
        public const string CLAVE_APROBADORES_CALLE = "Club.AprobadoresCalle";
        public const string CLAVE_APROBADORES_TELEFONO = "Club.AprobadoresTelefono";
        /// <summary>11/12/26: la línea de condonación de portes en los pedidos de vendedor (corte 2). Sin fila o distinto de «1» = apagada.</summary>
        public const string CLAVE_CONDONACION_PORTES = "Club.CondonacionPortes";
        /// <summary>11/12/26: la reserva de cursos sin señal de las Platino (ReservaCursosClub). Sin fila o distinto de «1» = apagada.</summary>
        public const string CLAVE_RESERVA_CURSOS = "Club.ReservaCursos";
        /// <summary>22/12/26: los materiales de difusión para redes de la app de clientes (MaterialesClub). Sin fila o distinto de «1» = apagado.</summary>
        public const string CLAVE_MATERIALES_DIFUSION = "Club.MaterialesDifusion";
        /// <summary>22/12/26: el sitio de SharePoint de los materiales (URL). Sin fila = <see cref="MATERIALES_SITIO_POR_DEFECTO"/>.</summary>
        public const string CLAVE_MATERIALES_SITIO = "Club.MaterialesSitio";
        /// <summary>22/12/26: la biblioteca del sitio. Sin fila = la biblioteca de documentos por defecto del sitio («Documentos», Shared Documents).</summary>
        public const string CLAVE_MATERIALES_BIBLIOTECA = "Club.MaterialesBiblioteca";
        /// <summary>22/12/26: la carpeta raíz dentro de la biblioteca. Sin fila = «RRSS Clientas».</summary>
        public const string CLAVE_MATERIALES_CARPETA = "Club.MaterialesCarpeta";
        /// <summary>22/12/26: cuántos meses se enseñan (el en curso y los anteriores). Sin fila = 3.</summary>
        public const string CLAVE_MATERIALES_MESES = "Club.MaterialesMeses";
        /// <summary>
        /// 22/12/26 (decisión de Alberto): una clienta ve los materiales de una marca solo si en los últimos meses ha comprado de esa familia
        /// MÁS de esto (euros sin IVA). Sin fila = 200; 0 o negativo = no se exige compra (todas las marcas, como al principio).
        /// </summary>
        public const string CLAVE_MATERIALES_MINIMO_FAMILIA = "Club.MaterialesMinimoFamilia";
        /// <summary>22/12/26: los meses de compras que se miran para el mínimo por familia (hasta hoy). Sin fila = 12.</summary>
        public const string CLAVE_MATERIALES_MESES_COMPRAS = "Club.MaterialesMesesCompras";

        public static readonly DateTime FECHA_VIGOR_POR_DEFECTO = new DateTime(2027, 1, 1);
        public const decimal MINIMO_PLATINO_POR_DEFECTO = 5000m;
        public const decimal MINIMO_ORO_POR_DEFECTO = 2500m;
        public const decimal PORCENTAJE_SALIDA_POR_DEFECTO = 15m;
        public const decimal CERCA_DE_ORO_POR_DEFECTO = 2000m;
        public const decimal TOPE_EXCEPCIONES_POR_DEFECTO = 10m;
        public const int IMPAGADOS_SALIDA_POR_DEFECTO = 6;
        public const int MESES_IMPAGADOS_POR_DEFECTO = 24;
        public const int DIAS_SUSPENSION_POR_DEFECTO = 30;
        public const int DIAS_AVISO_IMPAGADO_POR_DEFECTO = 20;
        /// <summary>Las compras que cuentan: los últimos doce meses (no es un dato: es la regla).</summary>
        public const int MESES_COMPRAS = 12;
        public const string MATERIALES_SITIO_POR_DEFECTO = "https://nuevavisionsp.sharepoint.com/sites/comitecoordinacion";
        public const string MATERIALES_CARPETA_POR_DEFECTO = "RRSS Clientas";
        public const int MATERIALES_MESES_POR_DEFECTO = 3;
        public const decimal MATERIALES_MINIMO_FAMILIA_POR_DEFECTO = 200m;
        public const int MATERIALES_MESES_COMPRAS_POR_DEFECTO = 12;

        public static IReadOnlyList<string> Claves { get; } = new[]
        {
            CLAVE_ACTIVO, CLAVE_FECHA_VIGOR, CLAVE_MINIMO_PLATINO, CLAVE_MINIMO_ORO, CLAVE_PORCENTAJE_SALIDA, CLAVE_CERCA_DE_ORO,
            CLAVE_TOPE_EXCEPCIONES, CLAVE_IMPAGADOS_SALIDA, CLAVE_MESES_IMPAGADOS, CLAVE_DIAS_SUSPENSION, CLAVE_DIAS_AVISO_IMPAGADO,
            CLAVE_APROBADORES_CALLE, CLAVE_APROBADORES_TELEFONO, CLAVE_CONDONACION_PORTES, CLAVE_RESERVA_CURSOS, CLAVE_MATERIALES_DIFUSION,
            CLAVE_MATERIALES_SITIO, CLAVE_MATERIALES_BIBLIOTECA, CLAVE_MATERIALES_CARPETA, CLAVE_MATERIALES_MESES,
            CLAVE_MATERIALES_MINIMO_FAMILIA, CLAVE_MATERIALES_MESES_COMPRAS
        };

        public bool Activo { get; set; }
        public DateTime FechaVigor { get; set; } = FECHA_VIGOR_POR_DEFECTO;
        public decimal MinimoPlatino { get; set; } = MINIMO_PLATINO_POR_DEFECTO;
        public decimal MinimoOro { get; set; } = MINIMO_ORO_POR_DEFECTO;
        public decimal PorcentajeSalida { get; set; } = PORCENTAJE_SALIDA_POR_DEFECTO;
        public decimal CercaDeOro { get; set; } = CERCA_DE_ORO_POR_DEFECTO;
        public decimal TopeExcepciones { get; set; } = TOPE_EXCEPCIONES_POR_DEFECTO;
        public int ImpagadosSalida { get; set; } = IMPAGADOS_SALIDA_POR_DEFECTO;
        public int MesesImpagados { get; set; } = MESES_IMPAGADOS_POR_DEFECTO;
        public int DiasSuspension { get; set; } = DIAS_SUSPENSION_POR_DEFECTO;
        public int DiasAvisoImpagado { get; set; } = DIAS_AVISO_IMPAGADO_POR_DEFECTO;
        /// <summary>Usuarios (sin dominio) que dan el visto bueno a las clientas de vendedores de calle (Alberto). Vacía = nadie.</summary>
        public List<string> AprobadoresCalle { get; set; } = new List<string>();
        /// <summary>Usuarios (sin dominio) que dan el visto bueno a las clientas de vendedor telefónico, estado 9 (Manuel). Vacía = nadie.</summary>
        public List<string> AprobadoresTelefono { get; set; } = new List<string>();
        /// <summary>
        /// 11/12/26: interruptor propio de la línea de condonación de portes (además de <see cref="Activo"/> y <see cref="FechaVigor"/>, que ya
        /// deciden <c>NivelVigente</c>). Apagado mientras Carlos no cierre el texto, la cuenta y las formas de entrega.
        /// </summary>
        public bool CondonacionPortes { get; set; }
        /// <summary>11/12/26: interruptor propio de la reserva de cursos sin señal de las Platino (además de Activo y FechaVigor).</summary>
        public bool ReservaCursos { get; set; }
        /// <summary>22/12/26: interruptor propio de los materiales de difusión de la app (además de Activo y FechaVigor).</summary>
        public bool MaterialesDifusion { get; set; }
        public string MaterialesSitio { get; set; } = MATERIALES_SITIO_POR_DEFECTO;
        /// <summary>Null = la biblioteca de documentos por defecto del sitio.</summary>
        public string MaterialesBiblioteca { get; set; }
        public string MaterialesCarpeta { get; set; } = MATERIALES_CARPETA_POR_DEFECTO;
        public int MaterialesMeses { get; set; } = MATERIALES_MESES_POR_DEFECTO;
        /// <summary>Más de esto comprado de una familia para ver sus materiales; 0 o negativo = no se exige.</summary>
        public decimal MaterialesMinimoFamilia { get; set; } = MATERIALES_MINIMO_FAMILIA_POR_DEFECTO;
        public int MaterialesMesesCompras { get; set; } = MATERIALES_MESES_COMPRAS_POR_DEFECTO;

        public decimal Minimo(NivelClub nivel) => nivel == NivelClub.Platino ? MinimoPlatino : nivel == NivelClub.Oro ? MinimoOro : 0m;

        /// <summary>Por debajo de esto se propone bajar (al cierre del año): el mínimo menos el porcentaje de salida (4.250 / 2.125).</summary>
        public decimal UmbralSalida(NivelClub nivel) => Math.Round(Minimo(nivel) * (100m - PorcentajeSalida) / 100m, 2, MidpointRounding.AwayFromZero);

        public List<string> Aprobadores(string grupo) =>
            AprobadoresClub.Normalizar(grupo) == AprobadoresClub.TELEFONO ? AprobadoresTelefono
            : AprobadoresClub.Normalizar(grupo) == AprobadoresClub.CALLE ? AprobadoresCalle : new List<string>();

        /// <summary>Los parámetros a partir de las filas leídas (clave → valor). Lo que falte o no se entienda, por defecto.</summary>
        public static ParametrosClub Desde(IDictionary<string, string> valores)
        {
            var p = new ParametrosClub();
            if (valores == null)
            {
                return p;
            }
            var v = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (KeyValuePair<string, string> par in valores)
            {
                if (!string.IsNullOrWhiteSpace(par.Key))
                {
                    v[par.Key.Trim()] = par.Value?.Trim();
                }
            }
            p.Activo = v.TryGetValue(CLAVE_ACTIVO, out string activo) && activo == "1";
            p.CondonacionPortes = v.TryGetValue(CLAVE_CONDONACION_PORTES, out string condonacion) && condonacion == "1";
            p.ReservaCursos = v.TryGetValue(CLAVE_RESERVA_CURSOS, out string reserva) && reserva == "1";
            p.MaterialesDifusion = v.TryGetValue(CLAVE_MATERIALES_DIFUSION, out string materiales) && materiales == "1";
            if (v.TryGetValue(CLAVE_MATERIALES_SITIO, out string sitio) && !string.IsNullOrWhiteSpace(sitio))
            {
                p.MaterialesSitio = sitio;
            }
            if (v.TryGetValue(CLAVE_MATERIALES_BIBLIOTECA, out string biblioteca) && !string.IsNullOrWhiteSpace(biblioteca))
            {
                p.MaterialesBiblioteca = biblioteca;
            }
            if (v.TryGetValue(CLAVE_MATERIALES_CARPETA, out string carpeta) && !string.IsNullOrWhiteSpace(carpeta))
            {
                p.MaterialesCarpeta = carpeta.Trim('/', ' ');
            }
            p.MaterialesMeses = Entero(v, CLAVE_MATERIALES_MESES, MATERIALES_MESES_POR_DEFECTO, 1, 24);
            p.MaterialesMinimoFamilia = Importe(v, CLAVE_MATERIALES_MINIMO_FAMILIA, MATERIALES_MINIMO_FAMILIA_POR_DEFECTO, -1000000m, 1000000m);
            p.MaterialesMesesCompras = Entero(v, CLAVE_MATERIALES_MESES_COMPRAS, MATERIALES_MESES_COMPRAS_POR_DEFECTO, 1, 60);
            if (v.TryGetValue(CLAVE_FECHA_VIGOR, out string fecha) && DateTime.TryParseExact(fecha, new[] { "yyyy-MM-dd", "dd/MM/yyyy" },
                CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime vigor))
            {
                p.FechaVigor = vigor.Date;
            }
            p.MinimoPlatino = Importe(v, CLAVE_MINIMO_PLATINO, MINIMO_PLATINO_POR_DEFECTO, 1m, 1000000m);
            p.MinimoOro = Importe(v, CLAVE_MINIMO_ORO, MINIMO_ORO_POR_DEFECTO, 1m, 1000000m);
            if (p.MinimoOro >= p.MinimoPlatino)
            {
                // Un dato incoherente nunca deja a Oro por encima de Platino: los dos, por defecto.
                p.MinimoPlatino = MINIMO_PLATINO_POR_DEFECTO;
                p.MinimoOro = MINIMO_ORO_POR_DEFECTO;
            }
            p.PorcentajeSalida = Importe(v, CLAVE_PORCENTAJE_SALIDA, PORCENTAJE_SALIDA_POR_DEFECTO, 0m, 99m);
            p.CercaDeOro = Importe(v, CLAVE_CERCA_DE_ORO, CERCA_DE_ORO_POR_DEFECTO, 0m, 1000000m);
            if (p.CercaDeOro >= p.MinimoOro)
            {
                p.CercaDeOro = Math.Min(CERCA_DE_ORO_POR_DEFECTO, p.MinimoOro);
            }
            p.TopeExcepciones = Importe(v, CLAVE_TOPE_EXCEPCIONES, TOPE_EXCEPCIONES_POR_DEFECTO, 0m, 100m);
            p.ImpagadosSalida = Entero(v, CLAVE_IMPAGADOS_SALIDA, IMPAGADOS_SALIDA_POR_DEFECTO, 1, 100);
            p.MesesImpagados = Entero(v, CLAVE_MESES_IMPAGADOS, MESES_IMPAGADOS_POR_DEFECTO, 1, 60);
            p.DiasSuspension = Entero(v, CLAVE_DIAS_SUSPENSION, DIAS_SUSPENSION_POR_DEFECTO, 1, 365);
            p.DiasAvisoImpagado = Entero(v, CLAVE_DIAS_AVISO_IMPAGADO, DIAS_AVISO_IMPAGADO_POR_DEFECTO, 1, 365);
            if (p.DiasAvisoImpagado >= p.DiasSuspension)
            {
                // El aviso es ANTES de suspender.
                p.DiasAvisoImpagado = Math.Max(1, p.DiasSuspension - 1);
            }
            p.AprobadoresCalle = Lista(v, CLAVE_APROBADORES_CALLE);
            p.AprobadoresTelefono = Lista(v, CLAVE_APROBADORES_TELEFONO);
            return p;
        }

        private static decimal Importe(Dictionary<string, string> v, string clave, decimal defecto, decimal minimo, decimal maximo)
        {
            if (!v.TryGetValue(clave, out string texto) || string.IsNullOrWhiteSpace(texto))
            {
                return defecto;
            }
            return decimal.TryParse(texto.Replace(',', '.'), NumberStyles.Number, CultureInfo.InvariantCulture, out decimal valor)
                && valor >= minimo && valor <= maximo ? valor : defecto;
        }

        private static int Entero(Dictionary<string, string> v, string clave, int defecto, int minimo, int maximo) =>
            v.TryGetValue(clave, out string texto) && int.TryParse(texto, NumberStyles.Integer, CultureInfo.InvariantCulture, out int valor)
                && valor >= minimo && valor <= maximo ? valor : defecto;

        private static List<string> Lista(Dictionary<string, string> v, string clave) =>
            !v.TryGetValue(clave, out string texto) || string.IsNullOrWhiteSpace(texto) ? new List<string>()
                : texto.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries)
                    .Select(ReglaPermisosClub.SinDominio).Where(u => !string.IsNullOrEmpty(u))
                    .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>Lo que el cálculo nocturno lee de UNA ficha (un número de cliente): sus compras de 12 meses, sus impagados de 24 y su ficha principal.</summary>
    public class CifraFichaClub
    {
        public string Cliente { get; set; }
        /// <summary>Base imponible facturada en los últimos 12 meses, sin aparatos (abonos y rectificativas restan).</summary>
        public decimal Compras { get; set; }
        public int Impagados { get; set; }
        public int ImpagadosSinLiquidar { get; set; }
        /// <summary>La fecha del impagado sin liquidar más antiguo (null si no tiene ninguno sin liquidar).</summary>
        public DateTime? ImpagadoMasAntiguo { get; set; }
        public string Nombre { get; set; }
        public string Vendedor { get; set; }
        public string NombreVendedor { get; set; }
        public short? EstadoVendedor { get; set; }
        /// <summary>Clientes.Estado de su contacto principal (negativo = de baja).</summary>
        public short? EstadoCliente { get; set; }
    }

    /// <summary>Una clienta en la foto de un cálculo: el titular y la suma de todas sus fichas equivalentes y contactos.</summary>
    public class FotoClientaClub
    {
        /// <summary>El titular (<see cref="ReglaTitularClub"/>): el número con que la clienta está en el club.</summary>
        public string Cliente { get; set; }
        /// <summary>Todas sus fichas (el titular incluido).</summary>
        public List<string> Fichas { get; set; } = new List<string>();
        public string Nombre { get; set; }
        public string Vendedor { get; set; }
        public string NombreVendedor { get; set; }
        public short? EstadoVendedor { get; set; }
        /// <summary><see cref="AprobadoresClub.CALLE"/> o <see cref="AprobadoresClub.TELEFONO"/>.</summary>
        public string Aprobador { get; set; }
        public decimal Compras12Meses { get; set; }
        public int Impagados { get; set; }
        public int ImpagadosSinLiquidar { get; set; }
        public DateTime? ImpagadoMasAntiguo { get; set; }
    }

    public class FotoClub
    {
        public int Id { get; set; }
        public string Empresa { get; set; }
        public DateTime Fecha { get; set; }
        public DateTime Desde { get; set; }
        public DateTime Hasta { get; set; }
        public int Clientas { get; set; }
        public List<FotoClientaClub> Filas { get; set; } = new List<FotoClientaClub>();
    }

    public class MiembroClub
    {
        public string Empresa { get; set; }
        public string Cliente { get; set; }
        public NivelClub Nivel { get; set; }
        public DateTime Desde { get; set; }
        public string AprobadoPor { get; set; }
        public bool Excepcion { get; set; }
        public string MotivoExcepcion { get; set; }
    }

    public class PropuestaClub
    {
        public int Id { get; set; }
        public string Empresa { get; set; }
        public string Cliente { get; set; }
        public string Nombre { get; set; }
        public string Tipo { get; set; }
        public string Causa { get; set; }
        public NivelClub NivelActual { get; set; }
        public NivelClub NivelPropuesto { get; set; }
        public string Revision { get; set; }
        /// <summary>«yyyy-MM» de la revisión.</summary>
        public string Periodo { get; set; }
        public int? FotoId { get; set; }
        public decimal Compras12Meses { get; set; }
        /// <summary>El mínimo que se compara (el del nivel propuesto en altas y subidas; el del nivel actual en bajadas y salidas).</summary>
        public decimal Minimo { get; set; }
        public int Impagados { get; set; }
        public int ImpagadosSinLiquidar { get; set; }
        public string Vendedor { get; set; }
        public string Aprobador { get; set; }
        public string Estado { get; set; } = EstadosPropuestaClub.PENDIENTE;
        public DateTime Creada { get; set; }
        public string ResueltaPor { get; set; }
        public DateTime? ResueltaEl { get; set; }
        public string Motivo { get; set; }
    }

    /// <summary>
    /// LO QUE VEN LOS DEMÁS CORTES (portes, eventos, cursos, apps): el nivel VIGENTE de un cliente. Con el club apagado o antes de la fecha de
    /// entrada en vigor, siempre <see cref="NivelClub.Ninguno"/>.
    /// </summary>
    public class NivelVigenteClub
    {
        public NivelClub Nivel { get; set; }
        /// <summary>Tiene un impagado sin liquidar desde hace más de los días de suspensión: sin beneficios hasta que pague (no pierde el nivel).</summary>
        public bool Suspendido { get; set; }
        /// <summary>Por qué (de usted): sin club, no es miembro, suspendido…</summary>
        public string Motivo { get; set; }
        /// <summary>El número con que la clienta está en el club (puede ser otra ficha equivalente).</summary>
        public string Titular { get; set; }
        /// <summary>
        /// True solo si el nivel se SABE: el club está en vigor, hay tablas y la consulta ha ido bien (miembro o «no es miembro» de verdad).
        /// False con el club apagado, antes de la entrada en vigor, sin tablas o si ha fallado: entonces <see cref="Nivel"/> es Ninguno
        /// igual que siempre (los demás cortes no cambian), pero quien distinga «no tiene nivel» de «no se sabe» (el login de la tienda)
        /// no debe actuar.
        /// </summary>
        public bool Sabido { get; set; }

        /// <summary>
        /// Aditivo (10/12/26, «Mi club» de la app): la fecha del impagado sin liquidar más antiguo de TODAS sus fichas, la misma lectura (y
        /// caché) que decide <see cref="Suspendido"/>. Solo se lee para los miembros; null sin impagado o si no es miembro.
        /// </summary>
        public DateTime? ImpagadoSinLiquidarDesde { get; set; }

        /// <summary>True si tiene que recibir los beneficios: es miembro y no está suspendido.</summary>
        public bool ConBeneficios => Nivel != NivelClub.Ninguno && !Suspendido;

        public static NivelVigenteClub Sin(string motivo) => new NivelVigenteClub { Nivel = NivelClub.Ninguno, Motivo = motivo };
    }

    /// <summary>14/12/26: lo que lee <see cref="IRepositorioClub.LeerDatosClientas"/> (claves sin espacios, sin distinguir mayúsculas).</summary>
    public class DatosClientasClub
    {
        public Dictionary<string, string> Poblaciones { get; set; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, string> NombresVendedor { get; set; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>14/12/26: lo que lee <see cref="IRepositorioClub.LeerDesgloseCompras"/> de una clienta.</summary>
    public class DesgloseComprasClub
    {
        /// <summary>La ficha pedida existe (tiene algún contacto).</summary>
        public bool Existe { get; set; }
        public string Nombre { get; set; }
        public string Vendedor { get; set; }
        public string NombreVendedor { get; set; }
        public short? EstadoVendedor { get; set; }
        public string Poblacion { get; set; }
        public List<CompraMesFichaClub> Compras { get; set; } = new List<CompraMesFichaClub>();
        public List<ImpagadoClubDTO> Impagados { get; set; } = new List<ImpagadoClubDTO>();
    }

    public class CompraMesFichaClub
    {
        public string Cliente { get; set; }
        public int Anio { get; set; }
        public int Mes { get; set; }
        /// <summary>Lo que cuenta (sin aparatos).</summary>
        public decimal Compras { get; set; }
        /// <summary>Lo excluido: las líneas del grupo de aparatos.</summary>
        public decimal Aparatos { get; set; }
    }
}

