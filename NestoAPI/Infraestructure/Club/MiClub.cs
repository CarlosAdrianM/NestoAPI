using NestoAPI.Infraestructure.PedidosVenta;
using NestoAPI.Models;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Configuration;
using System.Data;
using System.Data.SqlClient;
using System.Globalization;
using System.Linq;

namespace NestoAPI.Infraestructure.Club
{
    // ------------------------------------------------------------------------------------------------------------------
    // NestoAPI#918 (Carlos 10/12/26): «Mi club» de la app de clientes (TNV), GET api/Club/MiClub. La pantalla NO enseña lo que
    // la socia podría tener, sino lo que YA ha disfrutado, en euros si se puede, y el total del año. Documentación en
    // docs/claude/club-oro-platino.md, sección «Mi club en la app».
    // ------------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// Lo que deserializa la app (NestoTiendas/Models/MiClubModel.cs, System.Text.Json sin mirar mayúsculas e ignorando lo desconocido). Los
    /// nombres, los tipos y los nulos son CONTRATO: no se renombra nada sin cambiar la app.
    /// </summary>
    public class MiClubDTO
    {
        /// <summary>false: la app no enseña nada del club (apagado, antes de la fecha de vigor, sin tablas o si algo ha fallado).</summary>
        public bool EnVigor { get; set; }
        /// <summary>"" (sin nivel), "Oro" o "Platino".</summary>
        public string Nivel { get; set; } = string.Empty;
        /// <summary>Solo sin nivel: «pida información a su vendedor».</summary>
        public bool CercaDeOro { get; set; }
        /// <summary>Beneficios en pausa por un impagado sin liquidar de más de los días de suspensión (no pierde el nivel).</summary>
        public bool Suspendido { get; set; }
        /// <summary>Texto de usted ya redactado (null sin aviso).</summary>
        public string AvisoImpagado { get; set; }
        /// <summary>«yyyy-MM-dd» (nunca antes de la fecha de vigor); null sin nivel.</summary>
        public string MiembroDesde { get; set; }
        /// <summary>Solo a las socias y a quien está cerca de Oro; null si no se sabe.</summary>
        public VendedorMiClubDTO Vendedor { get; set; }
        /// <summary>Lo que YA ha disfrutado en <see cref="Anio"/> (solo socias). Importe 0 = no viene.</summary>
        public List<BeneficioMiClubDTO> Beneficios { get; set; } = new List<BeneficioMiClubDTO>();
        /// <summary>Suma de los importes de <see cref="Beneficios"/> (0 si no hay).</summary>
        public decimal TotalBeneficios { get; set; }
        /// <summary>El año del total; null sin club o sin nivel.</summary>
        public int? Anio { get; set; }
    }

    public class VendedorMiClubDTO
    {
        public string Nombre { get; set; }
        /// <summary>Hoy siempre null: la tabla de vendedores no guarda teléfono.</summary>
        public string Telefono { get; set; }
        public string Correo { get; set; }
    }

    /// <summary>Un beneficio ya disfrutado. La app elige el icono por <see cref="Clave"/> (Portes, Moodle, DescuentoCursos, Eventos…).</summary>
    public class BeneficioMiClubDTO
    {
        public string Clave { get; set; }
        /// <summary>La frase de usted con el importe dentro («Se ha ahorrado ya 84,00 € en portes»).</summary>
        public string Texto { get; set; }
        /// <summary>Euros; null si no se puede valorar (entonces no suma al total).</summary>
        public decimal? Importe { get; set; }
        public string Detalle { get; set; }
    }

    /// <summary>
    /// Lo que «Mi club» necesita de una clienta, sacado de EL punto de consulta (<see cref="IServicioClub.NivelVigente"/>) y de la caché del
    /// club (última foto y miembros). <see cref="Vigente"/> o <see cref="Sabido"/> a false = sin club.
    /// </summary>
    public class ClientaMiClub
    {
        public string Empresa { get; set; }
        public DateTime Hoy { get; set; }
        public ParametrosClub Parametros { get; set; } = new ParametrosClub();
        public bool Vigente { get; set; }
        public bool Sabido { get; set; }
        public NivelClub Nivel { get; set; }
        public bool Suspendido { get; set; }
        public DateTime? ImpagadoSinLiquidarDesde { get; set; }
        public string Titular { get; set; }
        /// <summary>El titular, la ficha pedida y todas sus equivalentes de la foto.</summary>
        public List<string> Fichas { get; set; } = new List<string>();
        public DateTime? MiembroDesde { get; set; }
        public bool CercaDeOro { get; set; }
        public string Vendedor { get; set; }
        public string NombreVendedor { get; set; }
        /// <summary>Impagados de los últimos meses de la foto (Club.MesesImpagados).</summary>
        public int Impagados { get; set; }
    }

    /// <summary>De dónde sale la clienta (lo implementa <see cref="ServicioClub"/>; sustituible en los tests).</summary>
    public interface IFuenteMiClub
    {
        ClientaMiClub LeerClientaMiClub(string empresa, string cliente);
    }

    /// <summary>Lo que necesita cada beneficio para calcularse: la clienta entera (todas sus fichas) y el periodo.</summary>
    public class ContextoBeneficiosClub
    {
        public string Empresa { get; set; }
        public string Titular { get; set; }
        public IReadOnlyList<string> Fichas { get; set; } = new List<string>();
        public NivelClub Nivel { get; set; }
        /// <summary>El año natural en curso desde la fecha de vigor: el 1 de enero o la fecha de vigor si es posterior (incluido).</summary>
        public DateTime Desde { get; set; }
        /// <summary>Mañana (excluido): cuenta hoy.</summary>
        public DateTime Hasta { get; set; }
        public int Anio { get; set; }
        /// <summary>Lo que las estrategias de un mismo cálculo comparten (una lectura del registro de beneficios para todas).</summary>
        public Dictionary<string, object> Compartido { get; } = new Dictionary<string, object>(StringComparer.Ordinal);
    }

    /// <summary>
    /// UNA estrategia por beneficio: se añade un beneficio con una clase nueva sin tocar el resto. Devuelve null o importe 0 si no lo ha
    /// disfrutado (no se pinta). Una consulta como mucho, acotada por las fichas de la clienta y el periodo. Si lanza, el núcleo lo apunta en
    /// ELMAH y sigue con los demás.
    /// </summary>
    public interface ICalculoBeneficioClub
    {
        string Clave { get; }
        BeneficioMiClubDTO Calcular(ContextoBeneficiosClub contexto);
    }

    /// <summary>
    /// Una estrategia que da VARIOS beneficios (uno por clave) de una sola lectura: el registro de beneficios (dbo.ClubBeneficios), que agrupa
    /// por las claves que haya en los datos. <see cref="ICalculoBeneficioClub.Calcular"/> no se usa.
    /// </summary>
    public interface ICalculoVariosBeneficiosClub : ICalculoBeneficioClub
    {
        IReadOnlyList<BeneficioMiClubDTO> CalcularVarios(ContextoBeneficiosClub contexto);
    }

    /// <summary>EL NÚCLEO de los beneficios: corre las estrategias, descarta lo vacío, aísla los fallos y suma el total. Puro.</summary>
    public static class NucleoBeneficiosClub
    {
        public sealed class Resultado
        {
            public List<BeneficioMiClubDTO> Beneficios { get; } = new List<BeneficioMiClubDTO>();
            public decimal Total { get; set; }
            /// <summary>Alguna estrategia ha fallado (se guarda menos rato en la caché).</summary>
            public bool ConFallos { get; set; }
        }

        public static Resultado Calcular(IEnumerable<ICalculoBeneficioClub> calculos, ContextoBeneficiosClub contexto, Action<Exception> registrarError)
        {
            var resultado = new Resultado();
            foreach (ICalculoBeneficioClub calculo in calculos ?? Enumerable.Empty<ICalculoBeneficioClub>())
            {
                if (calculo == null)
                {
                    continue;
                }
                IReadOnlyList<BeneficioMiClubDTO> beneficios;
                try
                {
                    beneficios = calculo is ICalculoVariosBeneficiosClub varios
                        ? varios.CalcularVarios(contexto) ?? new List<BeneficioMiClubDTO>()
                        : new[] { calculo.Calcular(contexto) };
                }
                catch (Exception ex)
                {
                    resultado.ConFallos = true;
                    try
                    {
                        registrarError?.Invoke(new Exception($"{ServicioClub.PREFIJO} Mi club: no se ha podido calcular el beneficio «{calculo.Clave}» " +
                            $"de la clienta {contexto?.Titular} (se enseñan los demás): {ex.Message}", ex));
                    }
                    catch
                    {
                        // nunca romper
                    }
                    continue;
                }
                foreach (BeneficioMiClubDTO beneficio in beneficios)
                {
                    if (beneficio == null || string.IsNullOrWhiteSpace(beneficio.Texto) || (beneficio.Importe.HasValue && beneficio.Importe.Value <= 0m))
                    {
                        continue;
                    }
                    resultado.Beneficios.Add(beneficio);
                    resultado.Total += beneficio.Importe ?? 0m;
                }
            }
            resultado.Total = Math.Round(resultado.Total, 2, MidpointRounding.AwayFromZero);
            return resultado;
        }
    }

    /// <summary>Lo que se lee de la BD para «Mi club» (sustituible en los tests).</summary>
    public interface ILectorMiClub
    {
        /// <summary>Nombre y correo del vendedor; null si no existe.</summary>
        VendedorMiClubDTO LeerVendedor(string empresa, string vendedor);
        /// <summary>Lo condonado de portes por el club (sin IVA) en esas fichas y ese periodo, con el número neto de pedidos.</summary>
        (decimal Importe, int Pedidos) LeerPortesCondonados(string empresa, IReadOnlyCollection<string> fichas, DateTime desde, DateTime hasta);
    }

    /// <summary>
    /// Beneficio «Portes»: lo que la socia NO ha pagado de portes por ser del club. El rastro: la línea de portes (cuenta, TipoLinea 2) con el
    /// texto «GASTOS DE TRANSPORTE - CLUB …» y el porcentaje condonado en su descuento, que pone el importador de la tienda online de Nesto
    /// (CanalesExternos/ReglaOfertasYClubTienda.TextoPortes: 100 % Platino, 50 % Oro o el parcial que hizo la tienda). Ahorro = Bruto ×
    /// Descuento de la línea (sin IVA y sin el pronto pago), en líneas servidas (Estado ≥ 2) por fecha de albarán. Una rectificativa que
    /// devuelve los portes los resta sola (va en negativo).
    /// </summary>
    public class BeneficioPortesClub : ICalculoBeneficioClub
    {
        public const string CLAVE = "Portes";
        /// <summary>El principio de los tres textos de ReglaOfertasYClubTienda.TextoPortes (Nesto).</summary>
        public const string PREFIJO_TEXTO = "GASTOS DE TRANSPORTE - CLUB ";

        private readonly ILectorMiClub lector;
        private readonly ILectorBeneficiosRegistradosClub registro;

        /// <param name="registro">
        /// 10/12/26: los portes apuntados en el registro de beneficios (pedidos de vendedor condonados a mano o por un enganche futuro) se
        /// SUMAN a los de las líneas en UN solo beneficio «Portes». El registro ya excluye los de un pedido que lleva la línea del club de la
        /// tienda (sin contar dos veces). Null = solo las líneas.
        /// </param>
        public BeneficioPortesClub(ILectorMiClub lector, ILectorBeneficiosRegistradosClub registro = null)
        {
            this.lector = lector;
            this.registro = registro;
        }

        public string Clave => CLAVE;

        public BeneficioMiClubDTO Calcular(ContextoBeneficiosClub contexto)
        {
            if (contexto?.Fichas == null || contexto.Fichas.Count == 0)
            {
                return null;
            }
            (decimal importe, int pedidos) = lector.LeerPortesCondonados(contexto.Empresa, contexto.Fichas.ToList(), contexto.Desde, contexto.Hasta);
            decimal apuntado = 0m;
            int vecesApuntado = 0;
            if (registro != null)
            {
                try
                {
                    foreach (AgregadoBeneficioClub a in BeneficiosRegistradosClub.Leer(contexto, registro)
                        .Where(x => ClavesBeneficioClub.Normalizar(x.Clave) == ClavesBeneficioClub.PORTES))
                    {
                        apuntado += a.Importe ?? 0m;
                        vecesApuntado += a.Veces;
                    }
                }
                catch
                {
                    // El fallo del registro lo apunta en ELMAH su propia estrategia (BeneficiosRegistradosClub): aquí, solo las líneas.
                }
            }
            importe = Math.Round(importe + apuntado, 2, MidpointRounding.AwayFromZero);
            if (importe <= 0m)
            {
                return null;
            }
            if (vecesApuntado > 0)
            {
                int total = pedidos + vecesApuntado;
                return new BeneficioMiClubDTO
                {
                    Clave = CLAVE,
                    Importe = importe,
                    Texto = $"Se ha ahorrado ya {TextosClub.Euros(importe)} en portes",
                    Detalle = total == 1 ? "En 1 pedido (importe sin IVA)." : $"En {total} pedidos (importes sin IVA)."
                };
            }
            return new BeneficioMiClubDTO
            {
                Clave = CLAVE,
                Importe = importe,
                Texto = $"Se ha ahorrado ya {TextosClub.Euros(importe)} en portes",
                Detalle = pedidos == 1 ? "En 1 pedido de la tienda online (importe sin IVA)."
                    : pedidos > 1 ? $"En {pedidos} pedidos de la tienda online (importes sin IVA)."
                    : "Importe sin IVA."
            };
        }
    }

    /// <summary>Las frases de «Mi club» y cómo se monta la respuesta. Pura.</summary>
    public static class ReglaMiClub
    {
        private static readonly CultureInfo ES = CultureInfo.GetCultureInfo("es-ES");

        public static MiClubDTO SinClub() => new MiClubDTO();

        /// <summary>El año natural en curso desde la fecha de vigor (nunca antes de ella).</summary>
        public static DateTime DesdeBeneficios(DateTime hoy, ParametrosClub p)
        {
            var primeroDeAnio = new DateTime(hoy.Year, 1, 1);
            DateTime vigor = (p ?? new ParametrosClub()).FechaVigor.Date;
            return vigor > primeroDeAnio ? vigor : primeroDeAnio;
        }

        /// <summary>
        /// El aviso de usted (null sin aviso). Regla de Carlos (10/12/26), con los datos que ya lee el club (impagado sin liquidar más antiguo y
        /// los impagados del periodo de la foto, <see cref="ParametrosClub.MesesImpagados"/>):
        /// <list type="bullet">
        /// <item>UN impagado vivo (sin liquidar), desde el primer día: aviso GRAVE, hay que resolverlo para continuar en el club; en pausa lo
        /// dice, si no, el día en que se pausarían los beneficios (el de la suspensión). Pagado, el aviso desaparece.</item>
        /// <item>Además, más de uno en el periodo: cuántos lleva y que la permanencia está vinculada a no tener impagados.</item>
        /// <item>Con el <see cref="ParametrosClub.ImpagadosSalida"/> − 1 (el 5.º) o más: aviso SERIO, no puede haber ninguno más o se revisará su
        /// permanencia conforme a las normas del club. Sin impagado vivo también se dice (sin la parte del pago pendiente).</item>
        /// <item>Sin impagado vivo y por debajo de ese número: sin aviso.</item>
        /// </list>
        /// La app pone el título por <see cref="MiClubDTO.Suspendido"/> y añade su frase de contacto si el texto no nombra al vendedor ni a
        /// Administración: solo el de la pausa los nombra.
        /// </summary>
        public static string AvisoImpagado(ClientaMiClub c)
        {
            if (c == null || c.Nivel == NivelClub.Ninguno)
            {
                return null;
            }
            ParametrosClub p = c.Parametros ?? new ParametrosClub();
            DateTime? desde = c.ImpagadoSinLiquidarDesde?.Date;
            bool vivo = desde.HasValue || c.Suspendido;
            // La foto es de la noche: un impagado vivo de hoy puede no estar contado todavía.
            int impagados = Math.Max(c.Impagados, vivo ? 1 : 0);
            int serio = Math.Max(1, p.ImpagadosSalida - 1);

            string periodo = string.Empty;
            if (impagados >= serio)
            {
                periodo = $"{(vivo ? "Ya lleva" : "En los últimos " + p.MesesImpagados + " meses ha tenido")} {impagados} " +
                    $"{(impagados == 1 ? "impagado" : "impagados")}{(vivo ? $" en los últimos {p.MesesImpagados} meses" : string.Empty)}. " +
                    "La permanencia en el club está vinculada a no tener impagados: no puede haber ninguno más, o se revisará su permanencia " +
                    "conforme a las normas del club.";
            }
            else if (vivo && impagados > 1)
            {
                periodo = $"Ya lleva {impagados} impagados en los últimos {p.MesesImpagados} meses, y la permanencia en el club está vinculada " +
                    "a no tener impagados.";
            }

            if (!vivo)
            {
                return periodo.Length == 0 ? null : periodo;
            }

            string cuando = desde.HasValue ? $" desde el {desde.Value.ToString("dd/MM/yyyy", ES)}" : string.Empty;
            string aviso;
            if (c.Suspendido)
            {
                aviso = $"Tiene un pago pendiente{cuando} y sus beneficios del club están en pausa. Para continuar en el club es necesario " +
                    "resolverlo; en cuanto quede resuelto, volverán a estar activos.";
            }
            else
            {
                DateTime pausa = desde.Value.AddDays(p.DiasSuspension + 1);
                aviso = $"Tiene un pago pendiente{cuando}. Para continuar en el club es necesario resolverlo: si el " +
                    $"{pausa.ToString("dd/MM/yyyy", ES)} sigue sin resolverse, los beneficios del club quedarán en pausa hasta que se resuelva.";
            }
            if (periodo.Length > 0)
            {
                aviso += " " + periodo;
            }
            if (c.Suspendido)
            {
                aviso += " Si tiene cualquier duda, póngase en contacto con su vendedor o con Administración.";
            }
            return aviso;
        }

        /// <summary>«yyyy-MM-dd», nunca antes de la fecha de vigor (la lista inicial se aprueba en diciembre).</summary>
        public static string MiembroDesde(ClientaMiClub c)
        {
            if (c?.MiembroDesde == null)
            {
                return null;
            }
            DateTime vigor = (c.Parametros ?? new ParametrosClub()).FechaVigor.Date;
            DateTime desde = c.MiembroDesde.Value.Date < vigor ? vigor : c.MiembroDesde.Value.Date;
            return desde.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// La respuesta. Sin club (apagado, antes de la fecha, sin tablas, fallo o sin cliente): <see cref="SinClub"/>. Socia: nivel, pausa,
        /// aviso, desde, vendedor y lo disfrutado. Sin nivel: solo «cerca de Oro» con su vendedor.
        /// </summary>
        public static MiClubDTO Construir(ClientaMiClub c, VendedorMiClubDTO vendedor, NucleoBeneficiosClub.Resultado beneficios, int anio)
        {
            if (c == null || !c.Vigente || !c.Sabido || string.IsNullOrEmpty(c.Titular))
            {
                return SinClub();
            }
            var dto = new MiClubDTO { EnVigor = true, Nivel = ReglaNivelClubTienda.Texto(c.Nivel) };
            if (c.Nivel == NivelClub.Ninguno)
            {
                dto.CercaDeOro = c.CercaDeOro;
                dto.Vendedor = c.CercaDeOro ? vendedor : null;
                return dto;
            }
            dto.Suspendido = c.Suspendido;
            dto.AvisoImpagado = AvisoImpagado(c);
            dto.MiembroDesde = MiembroDesde(c);
            dto.Vendedor = vendedor;
            dto.Anio = anio;
            if (beneficios != null)
            {
                dto.Beneficios = beneficios.Beneficios.ToList();
                dto.TotalBeneficios = beneficios.Total;
            }
            return dto;
        }
    }

    /// <summary>
    /// «Mi club»: la clienta de <see cref="IFuenteMiClub"/> (nivel de EL punto de consulta), su vendedor y sus beneficios. Rápido: el nivel
    /// sale de la caché del club; los beneficios se guardan <see cref="DURACION_CACHE_BENEFICIOS"/> por clienta y año (menos si alguno falló)
    /// y el vendedor <see cref="DURACION_CACHE_VENDEDOR"/>. Nunca lanza: si algo falla, sin club (o sin ese beneficio).
    /// </summary>
    public class ServicioMiClub
    {
        public static readonly TimeSpan DURACION_CACHE_BENEFICIOS = TimeSpan.FromMinutes(15);
        public static readonly TimeSpan DURACION_CACHE_BENEFICIOS_CON_FALLOS = TimeSpan.FromMinutes(1);
        public static readonly TimeSpan DURACION_CACHE_VENDEDOR = TimeSpan.FromHours(1);

        private static readonly ConcurrentDictionary<string, (NucleoBeneficiosClub.Resultado Resultado, DateTime Caduca)> beneficiosGuardados =
            new ConcurrentDictionary<string, (NucleoBeneficiosClub.Resultado, DateTime)>(StringComparer.OrdinalIgnoreCase);
        private static readonly ConcurrentDictionary<string, (VendedorMiClubDTO Vendedor, DateTime Caduca)> vendedoresGuardados =
            new ConcurrentDictionary<string, (VendedorMiClubDTO, DateTime)>(StringComparer.OrdinalIgnoreCase);

        private readonly IFuenteMiClub fuente;
        private readonly ILectorMiClub lector;
        private readonly IReadOnlyList<ICalculoBeneficioClub> calculos;
        private readonly Action<Exception> registrarError;

        public ServicioMiClub(IFuenteMiClub fuente, ILectorMiClub lector, IEnumerable<ICalculoBeneficioClub> calculos, Action<Exception> registrarError = null)
        {
            this.fuente = fuente;
            this.lector = lector;
            this.calculos = (calculos ?? Enumerable.Empty<ICalculoBeneficioClub>()).ToList();
            this.registrarError = registrarError ?? (ex => ElmahHelper.Log(ex));
        }

        /// <summary>Solo las líneas de portes de la tienda (sin el registro de beneficios).</summary>
        public static IReadOnlyList<ICalculoBeneficioClub> Beneficios(ILectorMiClub lector) => new ICalculoBeneficioClub[]
        {
            new BeneficioPortesClub(lector)
        };

        /// <summary>
        /// Los beneficios que se calculan hoy: los portes (líneas de la tienda + lo apuntado con clave Portes) y, de UNA lectura del registro
        /// de beneficios (dbo.ClubBeneficios), uno por cada otra clave que haya en los datos. Uno nuevo con rastro propio: su estrategia aquí.
        /// </summary>
        public static IReadOnlyList<ICalculoBeneficioClub> Beneficios(ILectorMiClub lector, ILectorBeneficiosRegistradosClub registro) =>
            registro == null ? Beneficios(lector) : new ICalculoBeneficioClub[]
            {
                new BeneficioPortesClub(lector, registro),
                new BeneficiosRegistradosClub(registro)
            };

        public static ServicioMiClub Produccion(IFuenteMiClub fuente)
        {
            var lector = new LectorMiClubSql();
            return new ServicioMiClub(fuente, lector, Beneficios(lector, RepositorioBeneficiosClubSql.DesdeConfiguracion()));
        }

        /// <summary>Tras cambios (y en los tests).</summary>
        public static void Invalidar()
        {
            beneficiosGuardados.Clear();
            vendedoresGuardados.Clear();
        }

        public MiClubDTO Leer(string empresa, string cliente)
        {
            if (string.IsNullOrWhiteSpace(cliente) || fuente == null)
            {
                return ReglaMiClub.SinClub();
            }
            try
            {
                ClientaMiClub c = fuente.LeerClientaMiClub(empresa, cliente.Trim());
                if (c == null || !c.Vigente || !c.Sabido || string.IsNullOrEmpty(c.Titular))
                {
                    return ReglaMiClub.SinClub();
                }
                bool socia = c.Nivel != NivelClub.Ninguno;
                VendedorMiClubDTO vendedor = socia || c.CercaDeOro ? Vendedor(c) : null;
                NucleoBeneficiosClub.Resultado beneficios = socia ? BeneficiosDe(c) : null;
                return ReglaMiClub.Construir(c, vendedor, beneficios, c.Hoy.Year);
            }
            catch (Exception ex)
            {
                Registrar($"no se ha podido montar «Mi club» del cliente {cliente?.Trim()} (se devuelve sin club)", ex);
                return ReglaMiClub.SinClub();
            }
        }

        private NucleoBeneficiosClub.Resultado BeneficiosDe(ClientaMiClub c)
        {
            DateTime desde = ReglaMiClub.DesdeBeneficios(c.Hoy, c.Parametros);
            string clave = $"{c.Empresa}|{c.Titular}|{c.Hoy.Year}|{string.Join(",", c.Fichas.OrderBy(f => f, StringComparer.OrdinalIgnoreCase))}";
            DateTime momento = DateTime.UtcNow;
            if (beneficiosGuardados.TryGetValue(clave, out var guardado) && momento < guardado.Caduca)
            {
                return guardado.Resultado;
            }
            var contexto = new ContextoBeneficiosClub
            {
                Empresa = c.Empresa,
                Titular = c.Titular,
                Fichas = c.Fichas,
                Nivel = c.Nivel,
                Desde = desde,
                Hasta = c.Hoy.Date.AddDays(1),
                Anio = c.Hoy.Year
            };
            NucleoBeneficiosClub.Resultado resultado = NucleoBeneficiosClub.Calcular(calculos, contexto, registrarError);
            beneficiosGuardados[clave] = (resultado, momento + (resultado.ConFallos ? DURACION_CACHE_BENEFICIOS_CON_FALLOS : DURACION_CACHE_BENEFICIOS));
            return resultado;
        }

        private VendedorMiClubDTO Vendedor(ClientaMiClub c)
        {
            if (string.IsNullOrWhiteSpace(c.Vendedor) || lector == null)
            {
                return null;
            }
            string clave = c.Empresa + "|" + c.Vendedor.Trim();
            DateTime momento = DateTime.UtcNow;
            if (vendedoresGuardados.TryGetValue(clave, out var guardado) && momento < guardado.Caduca)
            {
                return Copia(guardado.Vendedor);
            }
            VendedorMiClubDTO vendedor;
            try
            {
                vendedor = lector.LeerVendedor(c.Empresa, c.Vendedor.Trim());
            }
            catch (Exception ex)
            {
                Registrar($"no se ha podido leer el vendedor {c.Vendedor.Trim()} de «Mi club» (sale con el nombre de la foto)", ex);
                return string.IsNullOrWhiteSpace(c.NombreVendedor) ? null : new VendedorMiClubDTO { Nombre = c.NombreVendedor };
            }
            if (vendedor != null && string.IsNullOrWhiteSpace(vendedor.Nombre))
            {
                vendedor.Nombre = c.NombreVendedor;
            }
            if (vendedor != null && string.IsNullOrWhiteSpace(vendedor.Nombre) && string.IsNullOrWhiteSpace(vendedor.Correo))
            {
                vendedor = null;
            }
            vendedoresGuardados[clave] = (vendedor, momento + DURACION_CACHE_VENDEDOR);
            return Copia(vendedor);
        }

        private static VendedorMiClubDTO Copia(VendedorMiClubDTO v) =>
            v == null ? null : new VendedorMiClubDTO { Nombre = v.Nombre, Telefono = v.Telefono, Correo = v.Correo };

        private void Registrar(string que, Exception ex)
        {
            try
            {
                registrarError(new Exception($"{ServicioClub.PREFIJO} Mi club: {que}: {ex?.Message}", ex));
            }
            catch
            {
                // nunca romper
            }
        }
    }

    /// <summary>Las dos lecturas de «Mi club», por ADO y sin bloquear (NOLOCK), acotadas por las fichas de la clienta.</summary>
    public class LectorMiClubSql : ILectorMiClub
    {
        internal const int TIMEOUT_SEGUNDOS = 10;
        /// <summary>Como el impagado sin liquidar: una clienta con más fichas que esto es un dato roto.</summary>
        internal const int MAXIMO_FICHAS = 50;

        internal const string SQL_VENDEDOR = @"SELECT RTRIM([Descripción]) AS Nombre, RTRIM(Mail) AS Correo FROM Vendedores WITH (NOLOCK)
WHERE Empresa = @empresa AND [Número] = @vendedor";

        /// <summary>
        /// Lo condonado de portes por el club: Bruto × Descuento de las líneas de cuenta con el texto del club, servidas, por fecha de albarán, en
        /// la empresa y la espejo. Pedidos = neto de líneas (una rectificativa resta una). Por el índice de cliente de LinPedidoVta.
        /// </summary>
        internal const string SQL_PORTES = @"SELECT CAST(ISNULL(SUM(ROUND(l.Bruto * l.Descuento, 2)), 0) AS decimal(18, 2)) AS Importe,
       ISNULL(SUM(CASE WHEN l.Bruto * l.Descuento > 0 THEN 1 WHEN l.Bruto * l.Descuento < 0 THEN -1 ELSE 0 END), 0) AS Pedidos
FROM LinPedidoVta l WITH (NOLOCK)
WHERE l.Empresa IN (@empresa, @espejo) AND l.[Nº Cliente] IN ({0}) AND l.TipoLinea = 2 AND l.Estado >= 2
  AND l.[Fecha Albarán] >= @desde AND l.[Fecha Albarán] < @hasta AND l.Texto LIKE @texto";

        private readonly Func<string> cadenaConexion;

        public LectorMiClubSql(string cadena = null)
        {
            cadenaConexion = cadena != null ? (Func<string>)(() => cadena) : Configurada;
        }

        private static string Configurada()
        {
            ConnectionStringSettings origen = ConfigurationManager.ConnectionStrings["NestoConnection"];
            if (origen == null)
            {
                throw new ConfigurationErrorsException("Falta la cadena de conexión NestoConnection");
            }
            return RepositorioSombraModoServicioSql.SinAlistar(
                new SqlConnectionStringBuilder(origen.ConnectionString) { ApplicationName = RepositorioClubSql.NOMBRE_APLICACION }.ConnectionString);
        }

        /// <summary>El SQL de los portes con un parámetro por ficha (@f0, @f1…).</summary>
        internal static string SqlPortes(int fichas) =>
            string.Format(CultureInfo.InvariantCulture, SQL_PORTES,
                string.Join(", ", Enumerable.Range(0, fichas).Select(i => "@f" + i.ToString(CultureInfo.InvariantCulture))));

        public VendedorMiClubDTO LeerVendedor(string empresa, string vendedor)
        {
            if (string.IsNullOrWhiteSpace(vendedor))
            {
                return null;
            }
            using (var conexion = new SqlConnection(cadenaConexion()))
            using (var comando = new SqlCommand(SQL_VENDEDOR, conexion) { CommandTimeout = TIMEOUT_SEGUNDOS })
            {
                comando.Parameters.Add("@empresa", SqlDbType.Char, 3).Value = empresa;
                comando.Parameters.Add("@vendedor", SqlDbType.Char, 3).Value = vendedor.Trim();
                conexion.Open();
                using (SqlDataReader r = comando.ExecuteReader())
                {
                    if (!r.Read())
                    {
                        return null;
                    }
                    string nombre = r["Nombre"] as string;
                    string correo = r["Correo"] as string;
                    return new VendedorMiClubDTO
                    {
                        Nombre = string.IsNullOrWhiteSpace(nombre) ? null : nombre.Trim(),
                        Correo = string.IsNullOrWhiteSpace(correo) || !correo.Contains("@") ? null : correo.Trim()
                    };
                }
            }
        }

        public (decimal Importe, int Pedidos) LeerPortesCondonados(string empresa, IReadOnlyCollection<string> fichas, DateTime desde, DateTime hasta)
        {
            List<string> lista = (fichas ?? new List<string>()).Select(f => f?.Trim()).Where(f => !string.IsNullOrEmpty(f))
                .Distinct(StringComparer.OrdinalIgnoreCase).Take(MAXIMO_FICHAS).ToList();
            if (lista.Count == 0 || hasta <= desde)
            {
                return (0m, 0);
            }
            using (var conexion = new SqlConnection(cadenaConexion()))
            using (var comando = new SqlCommand(SqlPortes(lista.Count), conexion) { CommandTimeout = TIMEOUT_SEGUNDOS })
            {
                comando.Parameters.Add("@empresa", SqlDbType.Char, 3).Value = empresa;
                comando.Parameters.Add("@espejo", SqlDbType.Char, 3).Value = Constantes.Empresas.EMPRESA_ESPEJO_POR_DEFECTO;
                comando.Parameters.Add("@desde", SqlDbType.DateTime).Value = desde;
                comando.Parameters.Add("@hasta", SqlDbType.DateTime).Value = hasta;
                comando.Parameters.Add("@texto", SqlDbType.VarChar, 60).Value = BeneficioPortesClub.PREFIJO_TEXTO + "%";
                for (int i = 0; i < lista.Count; i++)
                {
                    comando.Parameters.Add("@f" + i.ToString(CultureInfo.InvariantCulture), SqlDbType.Char, 10).Value = lista[i];
                }
                conexion.Open();
                using (SqlDataReader r = comando.ExecuteReader())
                {
                    if (!r.Read())
                    {
                        return (0m, 0);
                    }
                    return (Convert.ToDecimal(r["Importe"], CultureInfo.InvariantCulture), Convert.ToInt32(r["Pedidos"], CultureInfo.InvariantCulture));
                }
            }
        }
    }
}
