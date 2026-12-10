using NestoAPI.Infraestructure.PedidosVenta;
using NestoAPI.Models;
using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.Configuration;
using System.Data;
using System.Data.SqlClient;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Transactions;
using System.Web.Hosting;

namespace NestoAPI.Infraestructure.Club
{
    // ------------------------------------------------------------------------------------------------------------------
    // NestoAPI#918 (Carlos 10/12/26): «Necesitamos registrar todos los beneficios que pongamos en el club. Si no sabemos lo que damos,
    // no sabemos si merece la pena darlo.» EL registro único de beneficios (dbo.ClubBeneficios, Scripts/Issue918_ClubBeneficios.sql),
    // su apunte a mano (api/Club/Beneficios), lo que lee «Mi club» y el resumen para Dirección. La tabla no sabe nada de niveles ni de
    // claves: el nivel es el texto del nivel vigente al apuntar y la clave, una del catálogo de código (se amplía sin script). Todo lo
    // que agrupa lo hace por lo que hay en los datos. Documentación en docs/claude/club-oro-platino.md.
    // ------------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// EL CATÁLOGO de beneficios del club (cerrado en código: un beneficio nuevo = una constante y su línea aquí, sin script). Las claves que
    /// la app ya conoce para el icono son Portes, Moodle, DescuentoCursos y Eventos; las demás llevan el genérico.
    /// </summary>
    public static class ClavesBeneficioClub
    {
        /// <summary>Portes condonados. Los de la tienda online NO se apuntan: salen de sus líneas «GASTOS DE TRANSPORTE - CLUB …».</summary>
        public const string PORTES = "Portes";
        /// <summary>Cursos online (Moodle) sin coste: 2 al año Platino, 1 Oro. Importe = precio de tarifa del curso sin IVA.</summary>
        public const string MOODLE = "Moodle";
        /// <summary>Descuento del club en cursos (10 % Platino, 5 % Oro). Importe = el descuento en euros sin IVA.</summary>
        public const string DESCUENTO_CURSOS = "DescuentoCursos";
        /// <summary>Platino: reserva de un curso sin adelantar la señal. Sin ahorro en euros (importe normalmente vacío).</summary>
        public const string RESERVA_CURSOS = "ReservaCursos";
        /// <summary>Plaza reservada en un evento con aforo antes de abrirlo al público (72 h Platino, 48 h Oro). Sin importe.</summary>
        public const string EVENTOS = "Eventos";
        /// <summary>Préstamo de un aparato. Importe = la cuota de alquiler de referencia de esos días sin IVA.</summary>
        public const string PRESTAMO_APARATO = "PrestamoAparato";
        /// <summary>Contenido mensual para redes (aplazado a febrero de 2027).</summary>
        public const string CONTENIDO_REDES = "ContenidoRedes";

        private static readonly (string Clave, string Nombre)[] catalogo =
        {
            (PORTES, "Portes condonados"),
            (MOODLE, "Cursos online sin coste"),
            (DESCUENTO_CURSOS, "Descuento en cursos"),
            (RESERVA_CURSOS, "Reserva de cursos sin adelantar la señal"),
            (EVENTOS, "Plaza reservada en eventos"),
            (PRESTAMO_APARATO, "Préstamo de aparatos"),
            (CONTENIDO_REDES, "Contenido para redes")
        };

        public static IReadOnlyList<string> Todas => catalogo.Select(c => c.Clave).ToList();

        /// <summary>La clave del catálogo sin mirar mayúsculas ni espacios; null si no está.</summary>
        public static string Normalizar(string clave)
        {
            string limpia = clave?.Trim();
            if (string.IsNullOrEmpty(limpia))
            {
                return null;
            }
            return catalogo.Select(c => c.Clave).FirstOrDefault(c => string.Equals(c, limpia, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>El nombre para personas; una clave que este código no conoce (de una versión más nueva) se enseña tal cual.</summary>
        public static string Nombre(string clave)
        {
            string conocida = Normalizar(clave);
            return conocida == null ? (clave?.Trim() ?? string.Empty) : catalogo.First(c => c.Clave == conocida).Nombre;
        }
    }

    public static class OrigenesBeneficioClub
    {
        public const string AUTOMATICO = "Automatico";
        public const string MANUAL = "Manual";
    }

    /// <summary>Una fila de dbo.ClubBeneficios.</summary>
    public class BeneficioClubRegistrado
    {
        public int Id { get; set; }
        public string Empresa { get; set; }
        public string Cliente { get; set; }
        public string Titular { get; set; }
        /// <summary>El nivel vigente al apuntarlo, en texto libre (hoy «Oro» o «Platino»; mañana el que sea).</summary>
        public string Nivel { get; set; }
        public string Clave { get; set; }
        public DateTime Fecha { get; set; }
        /// <summary>Lo que la clienta se ahorra, en euros SIN IVA; null si no tiene valor en euros.</summary>
        public decimal? Importe { get; set; }
        /// <summary>Coste para la empresa si es distinto y se conoce. NUNCA sale hacia la app ni hacia los vendedores.</summary>
        public decimal? Coste { get; set; }
        public string Detalle { get; set; }
        public string Origen { get; set; }
        public string Referencia { get; set; }
        /// <summary>Referencia si la hay; si no, una única («#guid»). Con Empresa y Clave, el índice único que da la idempotencia.</summary>
        public string ReferenciaUnica { get; set; }
        public int? Pedido { get; set; }
        public string Usuario { get; set; }
        public DateTime Creado { get; set; }
        public bool Anulado { get; set; }
        public string MotivoAnulacion { get; set; }
        public string AnuladoPor { get; set; }
        public DateTime? AnuladoEl { get; set; }
    }

    /// <summary>Lo que se apunta (a mano o desde un enganche automático).</summary>
    public class ApunteBeneficioClub
    {
        public string Empresa { get; set; }
        public string Cliente { get; set; }
        public string Titular { get; set; }
        public string Nivel { get; set; }
        public string Clave { get; set; }
        public DateTime Fecha { get; set; }
        public decimal? Importe { get; set; }
        public decimal? Coste { get; set; }
        public string Detalle { get; set; }
        public string Origen { get; set; } = OrigenesBeneficioClub.AUTOMATICO;
        /// <summary>Pedido, línea, inscripción, nota… («Pedido 931234», «Inscripcion 55»). Con referencia, apuntar dos veces no duplica.</summary>
        public string Referencia { get; set; }
        public int? Pedido { get; set; }
        public string Usuario { get; set; }
    }

    public class ResultadoApunteRegistroClub
    {
        public bool Hecho { get; set; }
        public int? Id { get; set; }
        /// <summary>Ya había uno con la misma clave y referencia: no se ha duplicado.</summary>
        public bool YaEstaba { get; set; }
        public bool SinTabla { get; set; }
        public string Error { get; set; }
    }

    /// <summary>Una clave de una clienta en un periodo (para «Mi club»: sin coste).</summary>
    public class AgregadoBeneficioClub
    {
        public string Clave { get; set; }
        public int Veces { get; set; }
        /// <summary>Suma de los importes conocidos (null si ninguno lo tiene).</summary>
        public decimal? Importe { get; set; }
        public int ConImporte { get; set; }
    }

    /// <summary>Una fila del resumen: titular, nivel y clave tal como están en los datos.</summary>
    public class FilaResumenBeneficioClub
    {
        public string Titular { get; set; }
        public string Nivel { get; set; }
        public string Clave { get; set; }
        public int Veces { get; set; }
        public decimal? Importe { get; set; }
        public int ConImporte { get; set; }
        public decimal? Coste { get; set; }
        public int ConCoste { get; set; }
    }

    /// <summary>Lo que lee «Mi club» del registro (sustituible en los tests).</summary>
    public interface ILectorBeneficiosRegistradosClub
    {
        /// <summary>No anulados, de esas fichas (como titular o como ficha) y periodo, por clave. Los portes apuntados de un pedido que ya
        /// lleva la línea del club de la tienda no cuentan (ya salen de la línea). Sin la tabla, lista vacía.</summary>
        List<AgregadoBeneficioClub> LeerMiClub(string empresa, IReadOnlyCollection<string> fichas, DateTime desde, DateTime hasta);
    }

    public interface IRepositorioBeneficiosClub : ILectorBeneficiosRegistradosClub
    {
        bool ExisteTabla();
        /// <summary>Idempotente por Empresa + Clave + ReferenciaUnica.</summary>
        (int Id, bool YaEstaba) Insertar(BeneficioClubRegistrado b);
        BeneficioClubRegistrado Leer(int id);
        BeneficioClubRegistrado BuscarPorReferencia(string empresa, string clave, string referencia);
        /// <summary>False si no existe o ya estaba anulado. Libera la referencia (se puede volver a apuntar).</summary>
        bool Anular(int id, string usuario, string motivo, DateTime cuando);
        List<BeneficioClubRegistrado> Listar(string empresa, IReadOnlyCollection<string> clientes, DateTime desde, DateTime hasta, bool incluirAnulados);
        List<FilaResumenBeneficioClub> LeerResumen(string empresa, DateTime desde, DateTime hasta);
        /// <summary>Portes condonados de la tienda (sus líneas) por ficha, en trozos de <see cref="RepositorioBeneficiosClubSql.TROZO"/>.</summary>
        Dictionary<string, (decimal Importe, int Pedidos)> LeerPortesTiendaPorFicha(string empresa, IReadOnlyCollection<string> fichas, DateTime desde, DateTime hasta);
    }

    /// <summary>
    /// EL ÚNICO punto para apuntar un beneficio del club (como RegistroCalidad): nunca lanza (a ELMAH y sigue), idempotente con referencia,
    /// sin alistarse en la transacción de quien llama, y sin la tabla no hace nada (ELMAH una sola vez). Lo usan el POST a mano y los
    /// enganches automáticos que vayan llegando (los que ya conceden el beneficio en código).
    /// </summary>
    public static class RegistroBeneficiosClub
    {
        internal const int ERROR_OBJETO_NO_EXISTE = 208;
        internal const int ERROR_CLAVE_DUPLICADA = 2627;
        internal const int ERROR_INDICE_DUPLICADO = 2601;
        public const int LONGITUD_DETALLE = 200;
        public const int LONGITUD_REFERENCIA = 50;

        internal static Func<IRepositorioBeneficiosClub> Repositorio { get; set; } = () => RepositorioBeneficiosClubSql.DesdeConfiguracion();
        internal static Action<Exception> Registrador { get; set; } = ex => ElmahHelper.Log(ex, "Sistema (beneficios del club)");
        internal static Func<DateTime> Ahora { get; set; } = () => DateTime.Now;
        internal static Action<Action> EnSegundoPlano { get; set; } = LanzarEnSegundoPlano;

        private static int avisadoSinTabla;

        /// <summary>Para los tests.</summary>
        internal static void Reiniciar()
        {
            Interlocked.Exchange(ref avisadoSinTabla, 0);
            Repositorio = () => RepositorioBeneficiosClubSql.DesdeConfiguracion();
            Registrador = ex => ElmahHelper.Log(ex, "Sistema (beneficios del club)");
            Ahora = () => DateTime.Now;
            EnSegundoPlano = LanzarEnSegundoPlano;
        }

        /// <summary>La fila que se guardaría (limpia y recortada); null si le falta lo imprescindible o la clave no está en el catálogo.</summary>
        internal static BeneficioClubRegistrado Construir(ApunteBeneficioClub a, DateTime ahora)
        {
            string clave = ClavesBeneficioClub.Normalizar(a?.Clave);
            string cliente = Recortar(a?.Cliente, 10);
            string nivel = Recortar(a?.Nivel, 20);
            string detalle = Recortar(a?.Detalle, LONGITUD_DETALLE);
            if (clave == null || cliente == null || nivel == null || detalle == null || (a.Importe ?? 0m) < 0m || (a.Coste ?? 0m) < 0m)
            {
                return null;
            }
            string referencia = Recortar(a.Referencia, LONGITUD_REFERENCIA);
            return new BeneficioClubRegistrado
            {
                Empresa = Recortar(a.Empresa, 3) ?? Constantes.Empresas.EMPRESA_POR_DEFECTO,
                Cliente = cliente,
                Titular = Recortar(a.Titular, 10) ?? cliente,
                Nivel = nivel,
                Clave = clave,
                Fecha = a.Fecha == default(DateTime) ? ahora : a.Fecha,
                Importe = a.Importe.HasValue ? Math.Round(a.Importe.Value, 2, MidpointRounding.AwayFromZero) : (decimal?)null,
                Coste = a.Coste.HasValue ? Math.Round(a.Coste.Value, 2, MidpointRounding.AwayFromZero) : (decimal?)null,
                Detalle = detalle,
                Origen = a.Origen == OrigenesBeneficioClub.MANUAL ? OrigenesBeneficioClub.MANUAL : OrigenesBeneficioClub.AUTOMATICO,
                Referencia = referencia,
                ReferenciaUnica = referencia ?? "#" + Guid.NewGuid().ToString("N"),
                Pedido = a.Pedido,
                Usuario = Recortar(UsuarioAuditoriaHelper.SinDominio(a.Usuario), 50) ?? "(desconocido)",
                Creado = ahora
            };
        }

        /// <summary>Apunta en el acto y dice qué ha pasado. Nunca lanza.</summary>
        public static ResultadoApunteRegistroClub Apuntar(ApunteBeneficioClub apunte)
        {
            try
            {
                BeneficioClubRegistrado fila = Construir(apunte, Ahora());
                if (fila == null)
                {
                    Avisar(new Exception($"{ServicioClub.PREFIJO} Beneficio sin apuntar: le falta cliente, nivel, detalle o una clave del catálogo " +
                        $"(clave «{apunte?.Clave}», cliente {apunte?.Cliente}), o lleva un importe negativo."));
                    return new ResultadoApunteRegistroClub { Error = "Datos incompletos o clave fuera del catálogo." };
                }
                using (new TransactionScope(TransactionScopeOption.Suppress))
                {
                    IRepositorioBeneficiosClub repo = Repositorio();
                    if (repo == null)
                    {
                        return new ResultadoApunteRegistroClub { SinTabla = true, Error = "Sin conexión configurada." };
                    }
                    (int id, bool yaEstaba) = repo.Insertar(fila);
                    return new ResultadoApunteRegistroClub { Hecho = !yaEstaba, Id = id, YaEstaba = yaEstaba };
                }
            }
            catch (SqlException ex) when (ex.Number == ERROR_OBJETO_NO_EXISTE)
            {
                if (Interlocked.Exchange(ref avisadoSinTabla, 1) == 0)
                {
                    Avisar(new Exception($"{ServicioClub.PREFIJO} Falta la tabla dbo.ClubBeneficios (Scripts/Issue918_ClubBeneficios.sql): no se apuntan " +
                        "los beneficios del club. Este aviso sale una sola vez.", ex));
                }
                return new ResultadoApunteRegistroClub { SinTabla = true, Error = "Falta la tabla dbo.ClubBeneficios." };
            }
            catch (Exception ex)
            {
                Avisar(new Exception($"{ServicioClub.PREFIJO} No se ha podido apuntar el beneficio «{apunte?.Clave}» del cliente {apunte?.Cliente}: {ex.Message}", ex));
                return new ResultadoApunteRegistroClub { Error = ex.Message };
            }
        }

        /// <summary>Para los enganches automáticos: no retrasa la operación de quien llama.</summary>
        public static void ApuntarEnSegundoPlano(ApunteBeneficioClub apunte)
        {
            try
            {
                EnSegundoPlano(() => Apuntar(apunte));
            }
            catch (Exception ex)
            {
                Avisar(new Exception($"{ServicioClub.PREFIJO} No se ha podido lanzar el apunte del beneficio «{apunte?.Clave}»: {ex.Message}", ex));
            }
        }

        private static void Avisar(Exception ex)
        {
            try
            {
                Registrador?.Invoke(ex);
            }
            catch
            {
                // ni el aviso puede romper nada
            }
        }

        internal static string Recortar(string texto, int largo)
        {
            string limpio = texto?.Trim();
            if (string.IsNullOrEmpty(limpio))
            {
                return null;
            }
            return limpio.Length <= largo ? limpio : limpio.Substring(0, largo);
        }

        private static void LanzarEnSegundoPlano(Action trabajo)
        {
            if (HostingEnvironment.IsHosted)
            {
                HostingEnvironment.QueueBackgroundWorkItem(_ => trabajo());
            }
            else
            {
                _ = Task.Run(trabajo);
            }
        }
    }

    // ------------------------------------------------------------------------------------------------ DTO de los endpoints

    public class PeticionBeneficioClubDTO
    {
        public string Empresa { get; set; }
        /// <summary>Cualquier ficha de la clienta (se guarda también su titular).</summary>
        public string Cliente { get; set; }
        public string Clave { get; set; }
        /// <summary>Cuándo lo disfrutó (por defecto, hoy).</summary>
        public DateTime? Fecha { get; set; }
        /// <summary>Lo que se ahorra, en euros SIN IVA (≥ 0); vacío si no tiene valor en euros.</summary>
        public decimal? Importe { get; set; }
        /// <summary>Coste para la empresa si es distinto y se conoce (≥ 0). Solo lo ven Dirección e Informática.</summary>
        public decimal? Coste { get; set; }
        /// <summary>Texto corto para la clienta (obligatorio).</summary>
        public string Detalle { get; set; }
        public string Referencia { get; set; }
        public int? Pedido { get; set; }
    }

    public class BeneficioClubDTO
    {
        public int Id { get; set; }
        public string Empresa { get; set; }
        public string Cliente { get; set; }
        public string Titular { get; set; }
        public string Nivel { get; set; }
        public string Clave { get; set; }
        public string NombreBeneficio { get; set; }
        public DateTime Fecha { get; set; }
        public decimal? Importe { get; set; }
        /// <summary>Solo para Dirección e Informática (null para el resto).</summary>
        public decimal? Coste { get; set; }
        public string Detalle { get; set; }
        public string Origen { get; set; }
        public string Referencia { get; set; }
        public int? Pedido { get; set; }
        public string Usuario { get; set; }
        public DateTime Creado { get; set; }
        public bool Anulado { get; set; }
        public string MotivoAnulacion { get; set; }
        public string AnuladoPor { get; set; }
        public DateTime? AnuladoEl { get; set; }

        public static BeneficioClubDTO Desde(BeneficioClubRegistrado b, bool conCoste) => b == null ? null : new BeneficioClubDTO
        {
            Id = b.Id,
            Empresa = b.Empresa?.Trim(),
            Cliente = b.Cliente?.Trim(),
            Titular = b.Titular?.Trim(),
            Nivel = b.Nivel?.Trim(),
            Clave = b.Clave?.Trim(),
            NombreBeneficio = ClavesBeneficioClub.Nombre(b.Clave),
            Fecha = b.Fecha,
            Importe = b.Importe,
            Coste = conCoste ? b.Coste : null,
            Detalle = b.Detalle,
            Origen = b.Origen,
            Referencia = b.Referencia,
            Pedido = b.Pedido,
            Usuario = b.Usuario,
            Creado = b.Creado,
            Anulado = b.Anulado,
            MotivoAnulacion = b.MotivoAnulacion,
            AnuladoPor = b.AnuladoPor,
            AnuladoEl = b.AnuladoEl
        };
    }

    public class ResultadoBeneficioClubDTO
    {
        public const string DATOS_NO_VALIDOS = "DATOS_NO_VALIDOS";
        public const string CLUB_NO_VIGENTE = "CLUB_NO_VIGENTE";
        public const string NO_ES_SOCIA = "NO_ES_SOCIA";
        public const string SIN_TABLAS = "SIN_TABLAS";
        public const string NO_EXISTE = "NO_EXISTE";
        public const string YA_ANULADO = "YA_ANULADO";
        public const string MOTIVO_OBLIGATORIO = "MOTIVO_OBLIGATORIO";
        public const string ERROR = "ERROR";

        [JsonIgnore]
        public int Http { get; set; } = 200;
        public bool Ensayo { get; set; }
        public bool Hecho { get; set; }
        /// <summary>Ya estaba apuntado con la misma clave y referencia: no se duplica.</summary>
        public bool YaRegistrado { get; set; }
        public string Codigo { get; set; }
        public string Mensaje { get; set; }
        public List<string> Avisos { get; set; } = new List<string>();
        public BeneficioClubDTO Beneficio { get; set; }

        public static ResultadoBeneficioClubDTO Error(int http, string codigo, string mensaje) =>
            new ResultadoBeneficioClubDTO { Http = http, Codigo = codigo, Mensaje = mensaje };
    }

    public class ListadoBeneficiosClubDTO
    {
        public DateTime Desde { get; set; }
        /// <summary>Último día incluido.</summary>
        public DateTime Hasta { get; set; }
        public string Cliente { get; set; }
        public string Titular { get; set; }
        /// <summary>Suma de los importes de los no anulados.</summary>
        public decimal Total { get; set; }
        public List<BeneficioClubDTO> Beneficios { get; set; } = new List<BeneficioClubDTO>();
        public string Aviso { get; set; }
    }

    public class ResumenBeneficioClaveDTO
    {
        public string Clave { get; set; }
        public string Nombre { get; set; }
        /// <summary>Socias (titulares) distintas que lo han usado.</summary>
        public int Socias { get; set; }
        public int Veces { get; set; }
        public decimal Importe { get; set; }
        public int VecesSinImporte { get; set; }
        /// <summary>Suma de los costes conocidos (null si ninguno).</summary>
        public decimal? Coste { get; set; }
        public int VecesConCoste { get; set; }
        /// <summary>«Registro» (dbo.ClubBeneficios), «Líneas de la tienda» o los dos.</summary>
        public string Fuente { get; set; }
    }

    public class ResumenBeneficioNivelDTO
    {
        /// <summary>Tal como está en los datos («Oro», «Platino» o el que sea).</summary>
        public string Nivel { get; set; }
        /// <summary>Miembros de hoy con ese nivel (null si ya no hay ese nivel entre los miembros).</summary>
        public int? Miembros { get; set; }
        public int SociasConBeneficio { get; set; }
        public decimal Importe { get; set; }
        public decimal? Coste { get; set; }
        /// <summary>Importe entre los miembros de hoy del nivel.</summary>
        public decimal? ImportePorMiembro { get; set; }
        /// <summary>Importe entre las socias que han usado algo.</summary>
        public decimal? ImportePorSociaConBeneficio { get; set; }
        /// <summary>Compras de 12 meses (sin aparatos) de los miembros de hoy del nivel según la última foto: NO es la venta del periodo.</summary>
        public decimal? ComprasUltimos12MesesFoto { get; set; }
        /// <summary>Importe sobre esas compras, en %.</summary>
        public decimal? PorcentajeSobreCompras { get; set; }
        public List<ResumenBeneficioClaveDTO> Beneficios { get; set; } = new List<ResumenBeneficioClaveDTO>();
    }

    public class ResumenBeneficiosClubDTO
    {
        public string Empresa { get; set; }
        public DateTime Desde { get; set; }
        /// <summary>Último día incluido.</summary>
        public DateTime Hasta { get; set; }
        public DateTime? FotoFecha { get; set; }
        public List<ResumenBeneficioNivelDTO> Niveles { get; set; } = new List<ResumenBeneficioNivelDTO>();
        public ResumenBeneficioNivelDTO Total { get; set; }
        public List<string> Notas { get; set; } = new List<string>();
    }

    // ------------------------------------------------------------------------------------------------ REGLAS (puras)

    /// <summary>Qué se valida al apuntar a mano. Pura.</summary>
    public static class ReglaBeneficioClub
    {
        private static readonly CultureInfo ES = CultureInfo.GetCultureInfo("es-ES");

        /// <summary>null si es válido; si no, el error (http, código y mensaje de usted).</summary>
        public static ResultadoBeneficioClubDTO Validar(PeticionBeneficioClubDTO p, ClientaMiClub c, DateTime hoy)
        {
            if (p == null || string.IsNullOrWhiteSpace(p.Cliente))
            {
                return Error400("Indique el cliente.");
            }
            if (ClavesBeneficioClub.Normalizar(p.Clave) == null)
            {
                return Error400($"«{p.Clave?.Trim()}» no es un beneficio del club. Use uno de estos: {string.Join(", ", ClavesBeneficioClub.Todas)}.");
            }
            if (string.IsNullOrWhiteSpace(p.Detalle))
            {
                return Error400("Escriba el detalle: es lo que verá la clienta en la app (por ejemplo, «Préstamo del aparato del 3 al 17 de marzo»).");
            }
            if (p.Detalle.Trim().Length > RegistroBeneficiosClub.LONGITUD_DETALLE)
            {
                return Error400($"El detalle no puede pasar de {RegistroBeneficiosClub.LONGITUD_DETALLE} caracteres.");
            }
            if ((p.Referencia?.Trim().Length ?? 0) > RegistroBeneficiosClub.LONGITUD_REFERENCIA)
            {
                return Error400($"La referencia no puede pasar de {RegistroBeneficiosClub.LONGITUD_REFERENCIA} caracteres.");
            }
            if (p.Importe.HasValue && p.Importe.Value < 0m)
            {
                return Error400("El importe no puede ser negativo: es lo que se ahorra la clienta, sin IVA.");
            }
            if (p.Coste.HasValue && p.Coste.Value < 0m)
            {
                return Error400("El coste no puede ser negativo.");
            }
            DateTime fecha = (p.Fecha ?? hoy).Date;
            if (fecha > hoy.Date)
            {
                return Error400("No se puede apuntar un beneficio con fecha futura: apúntelo cuando la clienta lo disfrute.");
            }
            if (c == null || !c.Vigente || !c.Sabido)
            {
                return ResultadoBeneficioClubDTO.Error(409, ResultadoBeneficioClubDTO.CLUB_NO_VIGENTE,
                    "El club no está en vigor (o no se ha podido leer): no hay socias a las que apuntar beneficios.");
            }
            if (c.Nivel == NivelClub.Ninguno || string.IsNullOrEmpty(c.Titular))
            {
                return ResultadoBeneficioClubDTO.Error(409, ResultadoBeneficioClubDTO.NO_ES_SOCIA,
                    $"El cliente {p.Cliente.Trim()} no es socio del club: no se le puede apuntar un beneficio.");
            }
            DateTime vigor = (c.Parametros ?? new ParametrosClub()).FechaVigor.Date;
            if (fecha < vigor)
            {
                return Error400($"El club entró en vigor el {vigor.ToString("dd/MM/yyyy", ES)}: el beneficio no puede ser anterior.");
            }
            if (c.MiembroDesde.HasValue)
            {
                DateTime desde = c.MiembroDesde.Value.Date < vigor ? vigor : c.MiembroDesde.Value.Date;
                if (fecha < desde)
                {
                    return Error400($"La clienta tiene su nivel actual desde el {desde.ToString("dd/MM/yyyy", ES)}: el beneficio no puede ser anterior " +
                        "(si lo disfrutó con otro nivel, hable con Informática).");
                }
            }
            return null;
        }

        /// <summary>Lo que conviene saber antes de guardarlo (no impide guardar).</summary>
        public static List<string> Avisos(PeticionBeneficioClubDTO p, ClientaMiClub c)
        {
            var avisos = new List<string>();
            if (c != null && c.Suspendido)
            {
                avisos.Add("La clienta tiene los beneficios del club en pausa por un impago: se apunta porque ya se le ha dado, pero no debería recibirlos.");
            }
            if (p != null && !p.Importe.HasValue)
            {
                avisos.Add("Sin importe: saldrá en «Mi club» sin sumar al total del año.");
            }
            if (p != null && ClavesBeneficioClub.Normalizar(p.Clave) == ClavesBeneficioClub.PORTES)
            {
                avisos.Add("Los portes de los pedidos de la tienda online con la línea «GASTOS DE TRANSPORTE - CLUB …» ya cuentan solos: no los apunte. " +
                    "Si indica el pedido y lleva esa línea, no se cuenta dos veces.");
            }
            return avisos;
        }

        private static ResultadoBeneficioClubDTO Error400(string mensaje) =>
            ResultadoBeneficioClubDTO.Error(400, ResultadoBeneficioClubDTO.DATOS_NO_VALIDOS, mensaje);
    }

    /// <summary>Las frases de usted de «Mi club» para lo registrado. Una clave que el código no conoce sale con su propio nombre. Pura.</summary>
    public static class TextosBeneficiosClub
    {
        private static string Veces(int n, string una, string varias) => n == 1 ? $"1 {una}" : $"{n} {varias}";

        public static BeneficioMiClubDTO Beneficio(AgregadoBeneficioClub a)
        {
            if (a == null || string.IsNullOrWhiteSpace(a.Clave) || a.Veces <= 0)
            {
                return null;
            }
            decimal? importe = a.Importe.HasValue && a.Importe.Value > 0m ? Math.Round(a.Importe.Value, 2, MidpointRounding.AwayFromZero) : (decimal?)null;
            string euros = importe.HasValue ? TextosClub.Euros(importe.Value) : null;
            string clave = ClavesBeneficioClub.Normalizar(a.Clave) ?? a.Clave.Trim();
            string texto;
            string detalle;
            switch (clave)
            {
                case ClavesBeneficioClub.PORTES:
                    texto = euros != null ? $"Se ha ahorrado ya {euros} en portes" : $"Ha tenido portes sin coste en {Veces(a.Veces, "pedido", "pedidos")}";
                    detalle = $"En {Veces(a.Veces, "pedido", "pedidos")}";
                    break;
                case ClavesBeneficioClub.MOODLE:
                    texto = euros != null ? $"Ha hecho sin coste cursos online valorados en {euros}" : $"Ha hecho sin coste {Veces(a.Veces, "curso online", "cursos online")}";
                    detalle = Veces(a.Veces, "curso online", "cursos online");
                    break;
                case ClavesBeneficioClub.DESCUENTO_CURSOS:
                    texto = euros != null ? $"Ha tenido descuentos en cursos por {euros}" : $"Ha tenido el descuento del club en {Veces(a.Veces, "curso", "cursos")}";
                    detalle = $"En {Veces(a.Veces, "curso", "cursos")}";
                    break;
                case ClavesBeneficioClub.RESERVA_CURSOS:
                    texto = $"Ha reservado {Veces(a.Veces, "curso", "cursos")} sin adelantar la señal";
                    detalle = euros != null ? $"Valorado en {euros}" : null;
                    break;
                case ClavesBeneficioClub.EVENTOS:
                    texto = $"Ha tenido plaza reservada en {Veces(a.Veces, "evento", "eventos")} antes de abrirlos al público";
                    detalle = euros != null ? $"Valorado en {euros}" : null;
                    break;
                case ClavesBeneficioClub.PRESTAMO_APARATO:
                    texto = euros != null ? $"Se ha ahorrado {euros} en el alquiler de aparatos" : $"Ha tenido {Veces(a.Veces, "aparato", "aparatos")} en préstamo";
                    detalle = Veces(a.Veces, "préstamo", "préstamos");
                    break;
                case ClavesBeneficioClub.CONTENIDO_REDES:
                    texto = euros != null ? $"Ha recibido contenido para redes valorado en {euros}" : $"Ha recibido {Veces(a.Veces, "paquete", "paquetes")} de contenido para redes";
                    detalle = Veces(a.Veces, "paquete", "paquetes");
                    break;
                default:
                    // Una clave que este código no conoce (de una versión más nueva): con su propio nombre, nunca se oculta.
                    texto = euros != null ? $"{clave}: {euros}" : $"{clave}: {Veces(a.Veces, "vez", "veces")}";
                    detalle = Veces(a.Veces, "vez", "veces");
                    break;
            }
            if (importe.HasValue)
            {
                detalle = string.IsNullOrEmpty(detalle) ? "Importe sin IVA." : $"{detalle} (importes sin IVA).";
            }
            else if (!string.IsNullOrEmpty(detalle))
            {
                detalle += ".";
            }
            return new BeneficioMiClubDTO { Clave = clave, Texto = texto, Importe = importe, Detalle = detalle };
        }
    }

    /// <summary>
    /// «Mi club»: lo apuntado en el registro, UN beneficio por clave (las claves que haya en los datos, salvo Portes, que lo suma
    /// <see cref="BeneficioPortesClub"/> con las líneas de la tienda para no pintarlo dos veces). Una consulta por cálculo, compartida.
    /// </summary>
    public class BeneficiosRegistradosClub : ICalculoVariosBeneficiosClub
    {
        public const string CLAVE = "Registro";
        private const string MEMORIA = "BeneficiosRegistradosClub";

        private readonly ILectorBeneficiosRegistradosClub lector;

        public BeneficiosRegistradosClub(ILectorBeneficiosRegistradosClub lector)
        {
            this.lector = lector;
        }

        public string Clave => CLAVE;

        public BeneficioMiClubDTO Calcular(ContextoBeneficiosClub contexto) => null;

        /// <summary>La lectura del registro de este cálculo (una sola consulta aunque la pidan varias estrategias; si falló, vuelve a lanzar).</summary>
        public static IReadOnlyList<AgregadoBeneficioClub> Leer(ContextoBeneficiosClub contexto, ILectorBeneficiosRegistradosClub lector)
        {
            if (contexto?.Fichas == null || contexto.Fichas.Count == 0 || lector == null)
            {
                return new List<AgregadoBeneficioClub>();
            }
            lock (contexto.Compartido)
            {
                if (!contexto.Compartido.TryGetValue(MEMORIA, out object guardado))
                {
                    guardado = new Lazy<IReadOnlyList<AgregadoBeneficioClub>>(() =>
                        (IReadOnlyList<AgregadoBeneficioClub>)(lector.LeerMiClub(contexto.Empresa, contexto.Fichas.ToList(), contexto.Desde, contexto.Hasta)
                            ?? new List<AgregadoBeneficioClub>()));
                    contexto.Compartido[MEMORIA] = guardado;
                }
                return ((Lazy<IReadOnlyList<AgregadoBeneficioClub>>)guardado).Value;
            }
        }

        public IReadOnlyList<BeneficioMiClubDTO> CalcularVarios(ContextoBeneficiosClub contexto) =>
            Leer(contexto, lector)
                .Where(a => !string.Equals(ClavesBeneficioClub.Normalizar(a.Clave), ClavesBeneficioClub.PORTES, StringComparison.Ordinal))
                .GroupBy(a => ClavesBeneficioClub.Normalizar(a.Clave) ?? a.Clave?.Trim(), StringComparer.OrdinalIgnoreCase)
                .Select(g => TextosBeneficiosClub.Beneficio(new AgregadoBeneficioClub
                {
                    Clave = g.Key,
                    Veces = g.Sum(x => x.Veces),
                    ConImporte = g.Sum(x => x.ConImporte),
                    Importe = g.Any(x => x.Importe.HasValue) ? g.Sum(x => x.Importe ?? 0m) : (decimal?)null
                }))
                .Where(b => b != null)
                .ToList();
    }

    /// <summary>El resumen para decidir si merece la pena. Agrupa por los niveles y claves que haya en los datos. Pura.</summary>
    public static class ReglaResumenBeneficiosClub
    {
        public const string FUENTE_REGISTRO = "Registro";
        public const string FUENTE_LINEAS = "Líneas de la tienda";

        /// <summary>Un miembro de hoy: titular, sus fichas, su nivel en texto y sus compras de 12 meses de la foto.</summary>
        public class MiembroResumen
        {
            public string Titular { get; set; }
            public string Nivel { get; set; }
            public decimal Compras12Meses { get; set; }
        }

        /// <summary>Portes de la tienda (líneas) de un titular, con el nivel de hoy.</summary>
        public class PortesTitular
        {
            public string Titular { get; set; }
            public string Nivel { get; set; }
            public decimal Importe { get; set; }
            public int Pedidos { get; set; }
        }

        public static ResumenBeneficiosClubDTO Construir(string empresa, DateTime desde, DateTime hastaIncluido, IEnumerable<FilaResumenBeneficioClub> registro,
            IEnumerable<PortesTitular> portes, IEnumerable<MiembroResumen> miembros, DateTime? fotoFecha)
        {
            var filas = new List<(string Titular, string Nivel, string Clave, int Veces, decimal Importe, int SinImporte, decimal? Coste, int ConCoste, string Fuente)>();
            foreach (FilaResumenBeneficioClub f in registro ?? Enumerable.Empty<FilaResumenBeneficioClub>())
            {
                if (f == null || f.Veces <= 0)
                {
                    continue;
                }
                filas.Add((f.Titular?.Trim(), Texto(f.Nivel), ClavesBeneficioClub.Normalizar(f.Clave) ?? Texto(f.Clave), f.Veces, f.Importe ?? 0m,
                    f.Veces - f.ConImporte, f.ConCoste > 0 ? f.Coste : null, f.ConCoste, FUENTE_REGISTRO));
            }
            foreach (PortesTitular p in portes ?? Enumerable.Empty<PortesTitular>())
            {
                if (p == null || (p.Importe == 0m && p.Pedidos == 0))
                {
                    continue;
                }
                filas.Add((p.Titular?.Trim(), Texto(p.Nivel), ClavesBeneficioClub.PORTES, Math.Max(p.Pedidos, 0), p.Importe, 0, null, 0, FUENTE_LINEAS));
            }
            List<MiembroResumen> lista = (miembros ?? Enumerable.Empty<MiembroResumen>()).Where(m => m != null).ToList();

            var resumen = new ResumenBeneficiosClubDTO { Empresa = empresa, Desde = desde.Date, Hasta = hastaIncluido.Date, FotoFecha = fotoFecha };
            IEnumerable<string> niveles = filas.Select(f => f.Nivel).Concat(lista.Select(m => Texto(m.Nivel))).Distinct(StringComparer.OrdinalIgnoreCase);
            foreach (string nivel in niveles)
            {
                var deNivel = filas.Where(f => string.Equals(f.Nivel, nivel, StringComparison.OrdinalIgnoreCase)).ToList();
                List<MiembroResumen> suyos = lista.Where(m => string.Equals(Texto(m.Nivel), nivel, StringComparison.OrdinalIgnoreCase)).ToList();
                resumen.Niveles.Add(Nivel(nivel, deNivel, suyos));
            }
            resumen.Niveles = resumen.Niveles.OrderByDescending(n => n.Importe).ThenBy(n => n.Nivel, StringComparer.OrdinalIgnoreCase).ToList();
            resumen.Total = Nivel("Total", filas, lista);
            resumen.Notas.Add("Importes sin IVA: lo que se ahorran las socias. El coste solo suma lo que se conoce.");
            resumen.Notas.Add("Portes de la tienda online: de sus líneas «GASTOS DE TRANSPORTE - CLUB …» de las fichas de los miembros de HOY, con su nivel de hoy " +
                "(los de quien ya no es miembro no salen). Lo apuntado lleva el nivel que tenía al apuntarlo.");
            resumen.Notas.Add(fotoFecha.HasValue
                ? $"Las compras son las de 12 meses (sin aparatos) de la foto del {fotoFecha.Value:dd/MM/yyyy}, no la venta del periodo pedido: no hay forma barata de sacarla."
                : "Sin foto del club: no hay compras con que comparar.");
            return resumen;
        }

        private static string Texto(string valor) => string.IsNullOrWhiteSpace(valor) ? "(sin nivel)" : valor.Trim();

        private static ResumenBeneficioNivelDTO Nivel(string nivel,
            List<(string Titular, string Nivel, string Clave, int Veces, decimal Importe, int SinImporte, decimal? Coste, int ConCoste, string Fuente)> filas,
            List<MiembroResumen> miembros)
        {
            var dto = new ResumenBeneficioNivelDTO { Nivel = nivel };
            dto.Miembros = miembros.Count > 0 ? miembros.Count : (int?)null;
            dto.SociasConBeneficio = filas.Where(f => f.Importe != 0m || f.Veces > 0).Select(f => f.Titular).Where(t => t != null)
                .Distinct(StringComparer.OrdinalIgnoreCase).Count();
            dto.Importe = Math.Round(filas.Sum(f => f.Importe), 2, MidpointRounding.AwayFromZero);
            dto.Coste = filas.Any(f => f.Coste.HasValue) ? Math.Round(filas.Sum(f => f.Coste ?? 0m), 2, MidpointRounding.AwayFromZero) : (decimal?)null;
            dto.ImportePorMiembro = dto.Miembros.HasValue ? Math.Round(dto.Importe / dto.Miembros.Value, 2, MidpointRounding.AwayFromZero) : (decimal?)null;
            dto.ImportePorSociaConBeneficio = dto.SociasConBeneficio > 0
                ? Math.Round(dto.Importe / dto.SociasConBeneficio, 2, MidpointRounding.AwayFromZero) : (decimal?)null;
            decimal compras = miembros.Sum(m => m.Compras12Meses);
            dto.ComprasUltimos12MesesFoto = miembros.Count > 0 ? compras : (decimal?)null;
            dto.PorcentajeSobreCompras = compras > 0m ? Math.Round(dto.Importe * 100m / compras, 2, MidpointRounding.AwayFromZero) : (decimal?)null;
            dto.Beneficios = filas.GroupBy(f => f.Clave, StringComparer.OrdinalIgnoreCase)
                .Select(g => new ResumenBeneficioClaveDTO
                {
                    Clave = g.Key,
                    Nombre = ClavesBeneficioClub.Nombre(g.Key),
                    Socias = g.Select(f => f.Titular).Where(t => t != null).Distinct(StringComparer.OrdinalIgnoreCase).Count(),
                    Veces = g.Sum(f => f.Veces),
                    Importe = Math.Round(g.Sum(f => f.Importe), 2, MidpointRounding.AwayFromZero),
                    VecesSinImporte = g.Sum(f => f.SinImporte),
                    Coste = g.Any(f => f.Coste.HasValue) ? Math.Round(g.Sum(f => f.Coste ?? 0m), 2, MidpointRounding.AwayFromZero) : (decimal?)null,
                    VecesConCoste = g.Sum(f => f.ConCoste),
                    Fuente = string.Join(" y ", g.Select(f => f.Fuente).Distinct().OrderBy(x => x))
                })
                .OrderByDescending(b => b.Importe).ThenBy(b => b.Clave, StringComparer.OrdinalIgnoreCase)
                .ToList();
            return dto;
        }
    }

    // ------------------------------------------------------------------------------------------------ SERVICIO

    /// <summary>Apuntar, anular, listar y resumir los beneficios. Lo usa ClubController.</summary>
    public class ServicioBeneficiosClub
    {
        private readonly ServicioClub club;
        private readonly IFuenteMiClub fuente;
        private readonly Func<IRepositorioBeneficiosClub> repositorio;
        private readonly Func<DateTime> ahora;

        public ServicioBeneficiosClub(ServicioClub club, Func<IRepositorioBeneficiosClub> repositorio = null, Func<DateTime> ahora = null, IFuenteMiClub fuente = null)
        {
            this.club = club;
            this.fuente = fuente ?? club;
            this.repositorio = repositorio ?? (() => RepositorioBeneficiosClubSql.DesdeConfiguracion());
            this.ahora = ahora ?? ServicioClub.AhoraMadrid;
        }

        private static string Empresa(string empresa) => string.IsNullOrWhiteSpace(empresa) ? Constantes.Empresas.EMPRESA_POR_DEFECTO : empresa.Trim();

        /// <summary>Periodo por defecto: el año en curso hasta hoy. <paramref name="hasta"/> incluido.</summary>
        public (DateTime Desde, DateTime Hasta) Periodo(DateTime? desde, DateTime? hasta)
        {
            DateTime hoy = ahora().Date;
            return ((desde ?? new DateTime(hoy.Year, 1, 1)).Date, (hasta ?? hoy).Date);
        }

        public ResultadoBeneficioClubDTO Apuntar(PeticionBeneficioClubDTO p, string usuario, bool ensayo, bool verCoste)
        {
            DateTime momento = ahora();
            string empresa = Empresa(p?.Empresa);
            ClientaMiClub c = p == null || string.IsNullOrWhiteSpace(p.Cliente) ? null : fuente.LeerClientaMiClub(empresa, p.Cliente.Trim());
            ResultadoBeneficioClubDTO error = ReglaBeneficioClub.Validar(p, c, momento.Date);
            if (error != null)
            {
                error.Ensayo = ensayo;
                return error;
            }
            var apunte = new ApunteBeneficioClub
            {
                Empresa = empresa,
                Cliente = p.Cliente.Trim(),
                Titular = c.Titular,
                Nivel = ReglaNivelClubTienda.Texto(c.Nivel),
                Clave = p.Clave,
                Fecha = p.Fecha?.Date ?? momento.Date,
                Importe = p.Importe,
                Coste = p.Coste,
                Detalle = p.Detalle,
                Origen = OrigenesBeneficioClub.MANUAL,
                Referencia = p.Referencia,
                Pedido = p.Pedido,
                Usuario = usuario
            };
            BeneficioClubRegistrado fila = RegistroBeneficiosClub.Construir(apunte, momento);
            var r = new ResultadoBeneficioClubDTO { Ensayo = ensayo, Avisos = ReglaBeneficioClub.Avisos(p, c) };
            IRepositorioBeneficiosClub repo;
            try
            {
                repo = repositorio();
                if (repo == null || !repo.ExisteTabla())
                {
                    return ResultadoBeneficioClubDTO.Error(503, ResultadoBeneficioClubDTO.SIN_TABLAS,
                        "Falta la tabla de beneficios del club (Scripts/Issue918_ClubBeneficios.sql).");
                }
                if (fila.Referencia != null)
                {
                    BeneficioClubRegistrado ya = repo.BuscarPorReferencia(fila.Empresa, fila.Clave, fila.Referencia);
                    if (ya != null)
                    {
                        r.YaRegistrado = true;
                        r.Beneficio = BeneficioClubDTO.Desde(ya, verCoste);
                        r.Mensaje = $"Ese beneficio ya estaba apuntado (número {ya.Id}): no se duplica.";
                        return r;
                    }
                }
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"{ServicioClub.PREFIJO} No se ha podido comprobar el registro de beneficios: {ex.Message}", ex));
                return ResultadoBeneficioClubDTO.Error(503, ResultadoBeneficioClubDTO.ERROR, "No se ha podido leer el registro de beneficios. Inténtelo de nuevo en unos minutos.");
            }
            if (ensayo)
            {
                r.Beneficio = BeneficioClubDTO.Desde(fila, verCoste);
                r.Mensaje = $"Ensayo: se apuntaría «{ClavesBeneficioClub.Nombre(fila.Clave)}» a la clienta {fila.Titular} ({fila.Nivel}). No se ha guardado nada.";
                return r;
            }
            ResultadoApunteRegistroClub guardado = RegistroBeneficiosClub.Apuntar(apunte);
            if (guardado.SinTabla)
            {
                return ResultadoBeneficioClubDTO.Error(503, ResultadoBeneficioClubDTO.SIN_TABLAS,
                    "Falta la tabla de beneficios del club (Scripts/Issue918_ClubBeneficios.sql).");
            }
            if (!guardado.Id.HasValue)
            {
                return ResultadoBeneficioClubDTO.Error(500, ResultadoBeneficioClubDTO.ERROR, "No se ha podido apuntar el beneficio. Inténtelo de nuevo.");
            }
            ServicioMiClub.Invalidar();
            BeneficioClubRegistrado leido = SinFallar(() => repositorio()?.Leer(guardado.Id.Value));
            if (leido == null)
            {
                fila.Id = guardado.Id.Value;
                leido = fila;
            }
            r.Hecho = guardado.Hecho;
            r.YaRegistrado = guardado.YaEstaba;
            r.Beneficio = BeneficioClubDTO.Desde(leido, verCoste);
            r.Mensaje = guardado.YaEstaba
                ? $"Ese beneficio ya estaba apuntado (número {guardado.Id}): no se duplica."
                : $"Beneficio apuntado (número {guardado.Id}).";
            return r;
        }

        public ResultadoBeneficioClubDTO Anular(int id, string motivo, string usuario, bool verCoste)
        {
            if (string.IsNullOrWhiteSpace(motivo))
            {
                return ResultadoBeneficioClubDTO.Error(400, ResultadoBeneficioClubDTO.MOTIVO_OBLIGATORIO, "Indique por qué se anula el beneficio.");
            }
            try
            {
                IRepositorioBeneficiosClub repo = repositorio();
                if (repo == null || !repo.ExisteTabla())
                {
                    return ResultadoBeneficioClubDTO.Error(503, ResultadoBeneficioClubDTO.SIN_TABLAS,
                        "Falta la tabla de beneficios del club (Scripts/Issue918_ClubBeneficios.sql).");
                }
                BeneficioClubRegistrado b = repo.Leer(id);
                if (b == null)
                {
                    return ResultadoBeneficioClubDTO.Error(404, ResultadoBeneficioClubDTO.NO_EXISTE, $"No existe el beneficio número {id}.");
                }
                if (b.Anulado)
                {
                    return new ResultadoBeneficioClubDTO
                    {
                        Http = 409,
                        Codigo = ResultadoBeneficioClubDTO.YA_ANULADO,
                        Mensaje = $"El beneficio número {id} ya estaba anulado.",
                        Beneficio = BeneficioClubDTO.Desde(b, verCoste)
                    };
                }
                string limpio = RegistroBeneficiosClub.Recortar(motivo, 300);
                if (!repo.Anular(id, RegistroBeneficiosClub.Recortar(UsuarioAuditoriaHelper.SinDominio(usuario), 50) ?? "(desconocido)", limpio, ahora()))
                {
                    return ResultadoBeneficioClubDTO.Error(409, ResultadoBeneficioClubDTO.YA_ANULADO, $"El beneficio número {id} ya estaba anulado.");
                }
                ServicioMiClub.Invalidar();
                BeneficioClubRegistrado despues = repo.Leer(id) ?? b;
                return new ResultadoBeneficioClubDTO
                {
                    Hecho = true,
                    Mensaje = $"Beneficio número {id} anulado: deja de contar en «Mi club» y en el resumen.",
                    Beneficio = BeneficioClubDTO.Desde(despues, verCoste)
                };
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"{ServicioClub.PREFIJO} No se ha podido anular el beneficio {id}: {ex.Message}", ex));
                return ResultadoBeneficioClubDTO.Error(503, ResultadoBeneficioClubDTO.ERROR, "No se ha podido anular el beneficio. Inténtelo de nuevo en unos minutos.");
            }
        }

        /// <summary>null si falta la tabla.</summary>
        public ListadoBeneficiosClubDTO Listar(string empresa, string cliente, DateTime? desde, DateTime? hasta, bool incluirAnulados, bool verCoste)
        {
            string emp = Empresa(empresa);
            (DateTime d, DateTime h) = Periodo(desde, hasta);
            var listado = new ListadoBeneficiosClubDTO { Desde = d, Hasta = h, Cliente = cliente?.Trim() };
            IRepositorioBeneficiosClub repo = repositorio();
            if (repo == null || !repo.ExisteTabla())
            {
                return null;
            }
            List<string> clientes = null;
            if (!string.IsNullOrWhiteSpace(cliente))
            {
                listado.Titular = club?.TitularDe(emp, cliente.Trim()) ?? cliente.Trim();
                clientes = new[] { cliente.Trim(), listado.Titular }.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            }
            List<BeneficioClubRegistrado> filas = repo.Listar(emp, clientes, d, h.AddDays(1), incluirAnulados) ?? new List<BeneficioClubRegistrado>();
            listado.Beneficios = filas.Select(b => BeneficioClubDTO.Desde(b, verCoste)).ToList();
            listado.Total = listado.Beneficios.Where(b => !b.Anulado).Sum(b => b.Importe ?? 0m);
            if (filas.Count >= RepositorioBeneficiosClubSql.MAXIMO_LISTADO)
            {
                listado.Aviso = $"Solo se enseñan los {RepositorioBeneficiosClubSql.MAXIMO_LISTADO} más recientes: acote el periodo o el cliente.";
            }
            listado.Aviso = listado.Aviso ?? "Los portes de la tienda online no salen aquí: cuentan solos desde sus líneas (están en «Mi club» y en el resumen).";
            return listado;
        }

        /// <summary>null si falta la tabla. Dos consultas: el registro agrupado y los portes de la tienda de las fichas de los miembros.</summary>
        public ResumenBeneficiosClubDTO Resumen(string empresa, DateTime? desde, DateTime? hasta)
        {
            string emp = Empresa(empresa);
            (DateTime d, DateTime h) = Periodo(desde, hasta);
            IRepositorioBeneficiosClub repo = repositorio();
            if (repo == null || !repo.ExisteTabla())
            {
                return null;
            }
            ListadoMiembrosClubDTO listado = club?.Miembros(emp, null, null) ?? new ListadoMiembrosClubDTO();
            var titularDeFicha = new Dictionary<string, MiembroClubDTO>(StringComparer.OrdinalIgnoreCase);
            foreach (MiembroClubDTO m in listado.Miembros)
            {
                foreach (string ficha in new[] { m.Cliente }.Concat(m.Fichas ?? new List<string>()).Where(f => !string.IsNullOrWhiteSpace(f)))
                {
                    titularDeFicha[ficha.Trim()] = m;
                }
            }
            List<FilaResumenBeneficioClub> registro = repo.LeerResumen(emp, d, h.AddDays(1)) ?? new List<FilaResumenBeneficioClub>();
            Dictionary<string, (decimal Importe, int Pedidos)> porFicha = titularDeFicha.Count == 0
                ? new Dictionary<string, (decimal, int)>()
                : repo.LeerPortesTiendaPorFicha(emp, titularDeFicha.Keys.ToList(), d, h.AddDays(1)) ?? new Dictionary<string, (decimal, int)>();
            List<ReglaResumenBeneficiosClub.PortesTitular> portes = porFicha
                .Where(kv => titularDeFicha.ContainsKey(kv.Key.Trim()))
                .GroupBy(kv => titularDeFicha[kv.Key.Trim()].Cliente.Trim(), StringComparer.OrdinalIgnoreCase)
                .Select(g => new ReglaResumenBeneficiosClub.PortesTitular
                {
                    Titular = g.Key,
                    Nivel = titularDeFicha[g.First().Key.Trim()].Nivel,
                    Importe = g.Sum(kv => kv.Value.Importe),
                    Pedidos = g.Sum(kv => kv.Value.Pedidos)
                })
                .ToList();
            IEnumerable<ReglaResumenBeneficiosClub.MiembroResumen> miembros = listado.Miembros.Select(m => new ReglaResumenBeneficiosClub.MiembroResumen
            {
                Titular = m.Cliente?.Trim(),
                Nivel = m.Nivel,
                Compras12Meses = m.Compras12Meses
            });
            return ReglaResumenBeneficiosClub.Construir(emp, d, h, registro, portes, miembros, listado.FotoFecha);
        }

        private static T SinFallar<T>(Func<T> leer) where T : class
        {
            try
            {
                return leer();
            }
            catch
            {
                return null;
            }
        }
    }

    // ------------------------------------------------------------------------------------------------ SQL

    /// <summary>dbo.ClubBeneficios por ADO (fuera del EDMX), sin alistarse. Las lecturas, con NOLOCK.</summary>
    public class RepositorioBeneficiosClubSql : IRepositorioBeneficiosClub
    {
        internal const int TIMEOUT_SEGUNDOS = 15;
        public const int MAXIMO_LISTADO = 1000;
        /// <summary>Fichas por consulta de portes de la tienda (parámetros: muy por debajo de 2.100).</summary>
        public const int TROZO = 500;

        internal const string SQL_EXISTE = "SELECT CASE WHEN OBJECT_ID('dbo.ClubBeneficios', 'U') IS NULL THEN 0 ELSE 1 END";

        private const string COLUMNAS = @"Id, Empresa, Cliente, Titular, Nivel, Clave, Fecha, Importe, Coste, Detalle, Origen, Referencia, ReferenciaUnica, Pedido,
       Usuario, Creado, Anulado, MotivoAnulacion, AnuladoPor, AnuladoEl";

        /// <summary>Idempotente: con la misma Empresa + Clave + ReferenciaUnica devuelve la que ya estaba (el índice único lo garantiza).</summary>
        internal const string SQL_INSERTAR = @"SET XACT_ABORT ON;
BEGIN TRAN;
DECLARE @id int = (SELECT Id FROM dbo.ClubBeneficios WITH (UPDLOCK, HOLDLOCK)
                   WHERE Empresa = @empresa AND Clave = @clave AND ReferenciaUnica = @referenciaUnica);
IF @id IS NULL
BEGIN
    INSERT INTO dbo.ClubBeneficios (Empresa, Cliente, Titular, Nivel, Clave, Fecha, Importe, Coste, Detalle, Origen, Referencia, ReferenciaUnica,
        Pedido, Usuario, Creado)
    VALUES (@empresa, @cliente, @titular, @nivel, @clave, @fecha, @importe, @coste, @detalle, @origen, @referencia, @referenciaUnica,
        @pedido, @usuario, @creado);
    SELECT CAST(SCOPE_IDENTITY() AS int) AS Id, CAST(0 AS bit) AS YaEstaba;
END
ELSE
    SELECT @id AS Id, CAST(1 AS bit) AS YaEstaba;
COMMIT;";

        internal const string SQL_LEER = "SELECT " + COLUMNAS + " FROM dbo.ClubBeneficios WITH (NOLOCK) WHERE Id = @id";

        internal const string SQL_BUSCAR_REFERENCIA = "SELECT TOP 1 " + COLUMNAS + @" FROM dbo.ClubBeneficios WITH (NOLOCK)
WHERE Empresa = @empresa AND Clave = @clave AND ReferenciaUnica = @referencia AND Anulado = 0";

        /// <summary>Anula y libera la referencia (ReferenciaUnica + «#A» + Id) para poder apuntarla otra vez.</summary>
        internal const string SQL_ANULAR = @"UPDATE dbo.ClubBeneficios
SET Anulado = 1, MotivoAnulacion = @motivo, AnuladoPor = @usuario, AnuladoEl = @cuando,
    ReferenciaUnica = LEFT(ReferenciaUnica, 60) + '#A' + CAST(Id AS varchar(10))
WHERE Id = @id AND Anulado = 0";

        internal const string SQL_LISTAR = "SELECT TOP (@maximo) " + COLUMNAS + @" FROM dbo.ClubBeneficios WITH (NOLOCK)
WHERE Empresa = @empresa AND Fecha >= @desde AND Fecha < @hasta {0}{1}
ORDER BY Fecha DESC, Id DESC";

        /// <summary>
        /// Lo que «Mi club» suma: no anulados, por clave, de esas fichas. Los portes apuntados de un pedido que ya lleva la línea del club de la
        /// tienda NO cuentan: ya los cuenta <see cref="LectorMiClubSql.SQL_PORTES"/> (sin contar dos veces).
        /// </summary>
        internal const string SQL_MI_CLUB = @"SELECT b.Clave, COUNT(*) AS Veces, SUM(b.Importe) AS Importe, COUNT(b.Importe) AS ConImporte
FROM dbo.ClubBeneficios b WITH (NOLOCK)
WHERE b.Empresa = @empresa AND b.Anulado = 0 AND b.Fecha >= @desde AND b.Fecha < @hasta
  AND (b.Titular IN ({0}) OR b.Cliente IN ({0}))
  AND NOT (b.Clave = @portes AND b.Pedido IS NOT NULL AND EXISTS (SELECT 1 FROM LinPedidoVta l WITH (NOLOCK)
      WHERE l.Empresa IN (@empresa, @espejo) AND l.[Número] = b.Pedido AND l.TipoLinea = 2 AND l.Texto LIKE @texto))
GROUP BY b.Clave";

        /// <summary>El resumen: por titular, nivel y clave tal como están en los datos (nada de listas fijas). La misma regla de portes.</summary>
        internal const string SQL_RESUMEN = @"SELECT b.Titular, b.Nivel, b.Clave, COUNT(*) AS Veces, SUM(b.Importe) AS Importe, COUNT(b.Importe) AS ConImporte,
       SUM(b.Coste) AS Coste, COUNT(b.Coste) AS ConCoste
FROM dbo.ClubBeneficios b WITH (NOLOCK)
WHERE b.Empresa = @empresa AND b.Anulado = 0 AND b.Fecha >= @desde AND b.Fecha < @hasta
  AND NOT (b.Clave = @portes AND b.Pedido IS NOT NULL AND EXISTS (SELECT 1 FROM LinPedidoVta l WITH (NOLOCK)
      WHERE l.Empresa IN (@empresa, @espejo) AND l.[Número] = b.Pedido AND l.TipoLinea = 2 AND l.Texto LIKE @texto))
GROUP BY b.Titular, b.Nivel, b.Clave";

        /// <summary>Los portes de la tienda (la misma regla que «Mi club», <see cref="LectorMiClubSql.SQL_PORTES"/>) por ficha.</summary>
        internal const string SQL_PORTES_POR_FICHA = @"SELECT RTRIM(l.[Nº Cliente]) AS Cliente,
       CAST(ISNULL(SUM(ROUND(l.Bruto * l.Descuento, 2)), 0) AS decimal(18, 2)) AS Importe,
       ISNULL(SUM(CASE WHEN l.Bruto * l.Descuento > 0 THEN 1 WHEN l.Bruto * l.Descuento < 0 THEN -1 ELSE 0 END), 0) AS Pedidos
FROM LinPedidoVta l WITH (NOLOCK)
WHERE l.Empresa IN (@empresa, @espejo) AND l.[Nº Cliente] IN ({0}) AND l.TipoLinea = 2 AND l.Estado >= 2
  AND l.[Fecha Albarán] >= @desde AND l.[Fecha Albarán] < @hasta AND l.Texto LIKE @texto
GROUP BY l.[Nº Cliente]";

        private readonly string cadenaConexion;

        public RepositorioBeneficiosClubSql(string cadenaConexion)
        {
            this.cadenaConexion = RepositorioSombraModoServicioSql.SinAlistar(cadenaConexion);
        }

        /// <summary>Null si no hay cadena de conexión (p. ej. en los tests).</summary>
        public static RepositorioBeneficiosClubSql DesdeConfiguracion()
        {
            ConnectionStringSettings origen = ConfigurationManager.ConnectionStrings["NestoConnection"];
            if (origen == null || string.IsNullOrWhiteSpace(origen.ConnectionString))
            {
                return null;
            }
            return new RepositorioBeneficiosClubSql(new SqlConnectionStringBuilder(origen.ConnectionString)
            {
                ApplicationName = RepositorioClubSql.NOMBRE_APLICACION
            }.ConnectionString);
        }

        internal static string Lista(string prefijo, int n) =>
            string.Join(", ", Enumerable.Range(0, n).Select(i => "@" + prefijo + i.ToString(CultureInfo.InvariantCulture)));

        internal static string SqlMiClub(int fichas) => string.Format(CultureInfo.InvariantCulture, SQL_MI_CLUB, Lista("f", fichas));

        internal static string SqlPortesPorFicha(int fichas) => string.Format(CultureInfo.InvariantCulture, SQL_PORTES_POR_FICHA, Lista("f", fichas));

        internal static string SqlListar(int clientes, bool incluirAnulados) => string.Format(CultureInfo.InvariantCulture, SQL_LISTAR,
            clientes > 0 ? $"AND (Titular IN ({Lista("c", clientes)}) OR Cliente IN ({Lista("c", clientes)})) " : string.Empty,
            incluirAnulados ? string.Empty : "AND Anulado = 0");

        private SqlConnection Conexion() => new SqlConnection(cadenaConexion);

        private static void Fichas(SqlCommand comando, string prefijo, IList<string> fichas)
        {
            for (int i = 0; i < fichas.Count; i++)
            {
                comando.Parameters.Add("@" + prefijo + i.ToString(CultureInfo.InvariantCulture), SqlDbType.VarChar, 10).Value = fichas[i];
            }
        }

        private static void Comunes(SqlCommand comando, string empresa, DateTime desde, DateTime hasta)
        {
            comando.Parameters.Add("@empresa", SqlDbType.Char, 3).Value = empresa;
            comando.Parameters.Add("@espejo", SqlDbType.Char, 3).Value = Constantes.Empresas.EMPRESA_ESPEJO_POR_DEFECTO;
            comando.Parameters.Add("@desde", SqlDbType.DateTime).Value = desde;
            comando.Parameters.Add("@hasta", SqlDbType.DateTime).Value = hasta;
            comando.Parameters.Add("@texto", SqlDbType.VarChar, 60).Value = BeneficioPortesClub.PREFIJO_TEXTO + "%";
            comando.Parameters.Add("@portes", SqlDbType.VarChar, 30).Value = ClavesBeneficioClub.PORTES;
        }

        private static List<string> Limpias(IEnumerable<string> fichas) =>
            (fichas ?? Enumerable.Empty<string>()).Select(f => f?.Trim()).Where(f => !string.IsNullOrEmpty(f)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        public bool ExisteTabla()
        {
            using (SqlConnection conexion = Conexion())
            using (var comando = new SqlCommand(SQL_EXISTE, conexion) { CommandTimeout = TIMEOUT_SEGUNDOS })
            {
                conexion.Open();
                return Convert.ToInt32(comando.ExecuteScalar(), CultureInfo.InvariantCulture) == 1;
            }
        }

        public (int Id, bool YaEstaba) Insertar(BeneficioClubRegistrado b)
        {
            try
            {
                return InsertarUnaVez(b);
            }
            catch (SqlException ex) when (ex.Number == RegistroBeneficiosClub.ERROR_CLAVE_DUPLICADA || ex.Number == RegistroBeneficiosClub.ERROR_INDICE_DUPLICADO)
            {
                // Dos a la vez con la misma referencia: la otra ha ganado; la suya es la buena.
                return InsertarUnaVez(b);
            }
        }

        private (int Id, bool YaEstaba) InsertarUnaVez(BeneficioClubRegistrado b)
        {
            using (SqlConnection conexion = Conexion())
            using (var comando = new SqlCommand(SQL_INSERTAR, conexion) { CommandTimeout = TIMEOUT_SEGUNDOS })
            {
                comando.Parameters.Add("@empresa", SqlDbType.Char, 3).Value = b.Empresa;
                comando.Parameters.Add("@cliente", SqlDbType.VarChar, 10).Value = b.Cliente;
                comando.Parameters.Add("@titular", SqlDbType.VarChar, 10).Value = b.Titular;
                comando.Parameters.Add("@nivel", SqlDbType.VarChar, 20).Value = b.Nivel;
                comando.Parameters.Add("@clave", SqlDbType.VarChar, 30).Value = b.Clave;
                comando.Parameters.Add("@fecha", SqlDbType.DateTime).Value = b.Fecha;
                SqlParameter importe = comando.Parameters.Add("@importe", SqlDbType.Decimal);
                importe.Precision = 18;
                importe.Scale = 2;
                importe.Value = (object)b.Importe ?? DBNull.Value;
                SqlParameter coste = comando.Parameters.Add("@coste", SqlDbType.Decimal);
                coste.Precision = 18;
                coste.Scale = 2;
                coste.Value = (object)b.Coste ?? DBNull.Value;
                comando.Parameters.Add("@detalle", SqlDbType.NVarChar, RegistroBeneficiosClub.LONGITUD_DETALLE).Value = b.Detalle;
                comando.Parameters.Add("@origen", SqlDbType.VarChar, 10).Value = b.Origen;
                comando.Parameters.Add("@referencia", SqlDbType.VarChar, RegistroBeneficiosClub.LONGITUD_REFERENCIA).Value = (object)b.Referencia ?? DBNull.Value;
                comando.Parameters.Add("@referenciaUnica", SqlDbType.VarChar, 80).Value = b.ReferenciaUnica;
                comando.Parameters.Add("@pedido", SqlDbType.Int).Value = (object)b.Pedido ?? DBNull.Value;
                comando.Parameters.Add("@usuario", SqlDbType.VarChar, 50).Value = b.Usuario;
                comando.Parameters.Add("@creado", SqlDbType.DateTime).Value = b.Creado;
                conexion.Open();
                using (SqlDataReader r = comando.ExecuteReader())
                {
                    if (!r.Read())
                    {
                        throw new InvalidOperationException("El alta del beneficio no ha devuelto su número.");
                    }
                    return (Convert.ToInt32(r["Id"], CultureInfo.InvariantCulture), Convert.ToBoolean(r["YaEstaba"], CultureInfo.InvariantCulture));
                }
            }
        }

        private static BeneficioClubRegistrado Fila(SqlDataReader r) => new BeneficioClubRegistrado
        {
            Id = Convert.ToInt32(r["Id"], CultureInfo.InvariantCulture),
            Empresa = (r["Empresa"] as string)?.Trim(),
            Cliente = (r["Cliente"] as string)?.Trim(),
            Titular = (r["Titular"] as string)?.Trim(),
            Nivel = (r["Nivel"] as string)?.Trim(),
            Clave = (r["Clave"] as string)?.Trim(),
            Fecha = Convert.ToDateTime(r["Fecha"], CultureInfo.InvariantCulture),
            Importe = r["Importe"] is DBNull ? (decimal?)null : Convert.ToDecimal(r["Importe"], CultureInfo.InvariantCulture),
            Coste = r["Coste"] is DBNull ? (decimal?)null : Convert.ToDecimal(r["Coste"], CultureInfo.InvariantCulture),
            Detalle = r["Detalle"] as string,
            Origen = (r["Origen"] as string)?.Trim(),
            Referencia = (r["Referencia"] as string)?.Trim(),
            ReferenciaUnica = (r["ReferenciaUnica"] as string)?.Trim(),
            Pedido = r["Pedido"] is DBNull ? (int?)null : Convert.ToInt32(r["Pedido"], CultureInfo.InvariantCulture),
            Usuario = (r["Usuario"] as string)?.Trim(),
            Creado = Convert.ToDateTime(r["Creado"], CultureInfo.InvariantCulture),
            Anulado = Convert.ToBoolean(r["Anulado"], CultureInfo.InvariantCulture),
            MotivoAnulacion = r["MotivoAnulacion"] as string,
            AnuladoPor = (r["AnuladoPor"] as string)?.Trim(),
            AnuladoEl = r["AnuladoEl"] is DBNull ? (DateTime?)null : Convert.ToDateTime(r["AnuladoEl"], CultureInfo.InvariantCulture)
        };

        public BeneficioClubRegistrado Leer(int id)
        {
            using (SqlConnection conexion = Conexion())
            using (var comando = new SqlCommand(SQL_LEER, conexion) { CommandTimeout = TIMEOUT_SEGUNDOS })
            {
                comando.Parameters.Add("@id", SqlDbType.Int).Value = id;
                conexion.Open();
                using (SqlDataReader r = comando.ExecuteReader())
                {
                    return r.Read() ? Fila(r) : null;
                }
            }
        }

        public BeneficioClubRegistrado BuscarPorReferencia(string empresa, string clave, string referencia)
        {
            if (string.IsNullOrWhiteSpace(referencia))
            {
                return null;
            }
            using (SqlConnection conexion = Conexion())
            using (var comando = new SqlCommand(SQL_BUSCAR_REFERENCIA, conexion) { CommandTimeout = TIMEOUT_SEGUNDOS })
            {
                comando.Parameters.Add("@empresa", SqlDbType.Char, 3).Value = empresa;
                comando.Parameters.Add("@clave", SqlDbType.VarChar, 30).Value = clave;
                comando.Parameters.Add("@referencia", SqlDbType.VarChar, 80).Value = referencia.Trim();
                conexion.Open();
                using (SqlDataReader r = comando.ExecuteReader())
                {
                    return r.Read() ? Fila(r) : null;
                }
            }
        }

        public bool Anular(int id, string usuario, string motivo, DateTime cuando)
        {
            using (SqlConnection conexion = Conexion())
            using (var comando = new SqlCommand(SQL_ANULAR, conexion) { CommandTimeout = TIMEOUT_SEGUNDOS })
            {
                comando.Parameters.Add("@id", SqlDbType.Int).Value = id;
                comando.Parameters.Add("@usuario", SqlDbType.VarChar, 50).Value = usuario;
                comando.Parameters.Add("@motivo", SqlDbType.NVarChar, 300).Value = motivo;
                comando.Parameters.Add("@cuando", SqlDbType.DateTime).Value = cuando;
                conexion.Open();
                return comando.ExecuteNonQuery() == 1;
            }
        }

        public List<BeneficioClubRegistrado> Listar(string empresa, IReadOnlyCollection<string> clientes, DateTime desde, DateTime hasta, bool incluirAnulados)
        {
            List<string> lista = Limpias(clientes);
            using (SqlConnection conexion = Conexion())
            using (var comando = new SqlCommand(SqlListar(lista.Count, incluirAnulados), conexion) { CommandTimeout = TIMEOUT_SEGUNDOS })
            {
                comando.Parameters.Add("@maximo", SqlDbType.Int).Value = MAXIMO_LISTADO;
                comando.Parameters.Add("@empresa", SqlDbType.Char, 3).Value = empresa;
                comando.Parameters.Add("@desde", SqlDbType.DateTime).Value = desde;
                comando.Parameters.Add("@hasta", SqlDbType.DateTime).Value = hasta;
                Fichas(comando, "c", lista);
                conexion.Open();
                var filas = new List<BeneficioClubRegistrado>();
                using (SqlDataReader r = comando.ExecuteReader())
                {
                    while (r.Read())
                    {
                        filas.Add(Fila(r));
                    }
                }
                return filas;
            }
        }

        public List<AgregadoBeneficioClub> LeerMiClub(string empresa, IReadOnlyCollection<string> fichas, DateTime desde, DateTime hasta)
        {
            List<string> lista = Limpias(fichas).Take(LectorMiClubSql.MAXIMO_FICHAS).ToList();
            var filas = new List<AgregadoBeneficioClub>();
            if (lista.Count == 0 || hasta <= desde)
            {
                return filas;
            }
            try
            {
                using (SqlConnection conexion = Conexion())
                using (var comando = new SqlCommand(SqlMiClub(lista.Count), conexion) { CommandTimeout = LectorMiClubSql.TIMEOUT_SEGUNDOS })
                {
                    Comunes(comando, empresa, desde, hasta);
                    Fichas(comando, "f", lista);
                    conexion.Open();
                    using (SqlDataReader r = comando.ExecuteReader())
                    {
                        while (r.Read())
                        {
                            filas.Add(new AgregadoBeneficioClub
                            {
                                Clave = (r["Clave"] as string)?.Trim(),
                                Veces = Convert.ToInt32(r["Veces"], CultureInfo.InvariantCulture),
                                Importe = r["Importe"] is DBNull ? (decimal?)null : Convert.ToDecimal(r["Importe"], CultureInfo.InvariantCulture),
                                ConImporte = Convert.ToInt32(r["ConImporte"], CultureInfo.InvariantCulture)
                            });
                        }
                    }
                }
            }
            catch (SqlException ex) when (ex.Number == RegistroBeneficiosClub.ERROR_OBJETO_NO_EXISTE)
            {
                // Sin el script todavía: «Mi club» sigue con lo que hay (los portes de la tienda).
                return new List<AgregadoBeneficioClub>();
            }
            return filas;
        }

        public List<FilaResumenBeneficioClub> LeerResumen(string empresa, DateTime desde, DateTime hasta)
        {
            var filas = new List<FilaResumenBeneficioClub>();
            using (SqlConnection conexion = Conexion())
            using (var comando = new SqlCommand(SQL_RESUMEN, conexion) { CommandTimeout = 60 })
            {
                Comunes(comando, empresa, desde, hasta);
                conexion.Open();
                using (SqlDataReader r = comando.ExecuteReader())
                {
                    while (r.Read())
                    {
                        filas.Add(new FilaResumenBeneficioClub
                        {
                            Titular = (r["Titular"] as string)?.Trim(),
                            Nivel = (r["Nivel"] as string)?.Trim(),
                            Clave = (r["Clave"] as string)?.Trim(),
                            Veces = Convert.ToInt32(r["Veces"], CultureInfo.InvariantCulture),
                            Importe = r["Importe"] is DBNull ? (decimal?)null : Convert.ToDecimal(r["Importe"], CultureInfo.InvariantCulture),
                            ConImporte = Convert.ToInt32(r["ConImporte"], CultureInfo.InvariantCulture),
                            Coste = r["Coste"] is DBNull ? (decimal?)null : Convert.ToDecimal(r["Coste"], CultureInfo.InvariantCulture),
                            ConCoste = Convert.ToInt32(r["ConCoste"], CultureInfo.InvariantCulture)
                        });
                    }
                }
            }
            return filas;
        }

        public Dictionary<string, (decimal Importe, int Pedidos)> LeerPortesTiendaPorFicha(string empresa, IReadOnlyCollection<string> fichas, DateTime desde, DateTime hasta)
        {
            var resultado = new Dictionary<string, (decimal Importe, int Pedidos)>(StringComparer.OrdinalIgnoreCase);
            List<string> lista = Limpias(fichas);
            for (int inicio = 0; inicio < lista.Count && hasta > desde; inicio += TROZO)
            {
                List<string> trozo = lista.Skip(inicio).Take(TROZO).ToList();
                using (SqlConnection conexion = Conexion())
                using (var comando = new SqlCommand(SqlPortesPorFicha(trozo.Count), conexion) { CommandTimeout = 60 })
                {
                    Comunes(comando, empresa, desde, hasta);
                    Fichas(comando, "f", trozo);
                    conexion.Open();
                    using (SqlDataReader r = comando.ExecuteReader())
                    {
                        while (r.Read())
                        {
                            string cliente = (r["Cliente"] as string)?.Trim();
                            if (string.IsNullOrEmpty(cliente))
                            {
                                continue;
                            }
                            decimal importe = Convert.ToDecimal(r["Importe"], CultureInfo.InvariantCulture);
                            int pedidos = Convert.ToInt32(r["Pedidos"], CultureInfo.InvariantCulture);
                            resultado[cliente] = resultado.TryGetValue(cliente, out var antes) ? (antes.Importe + importe, antes.Pedidos + pedidos) : (importe, pedidos);
                        }
                    }
                }
            }
            return resultado;
        }
    }
}
