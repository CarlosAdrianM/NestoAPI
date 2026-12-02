using NestoAPI.Infraestructure.Cupones;
using NestoAPI.Infraestructure.Exceptions;
using NestoAPI.Infraestructure.Pagos;
using NestoAPI.Infrastructure;
using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Security.Principal;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.Eventos
{
    /// <summary>
    /// Carlos (02/12/26): «pasar el curso a cupón con IVA». Una clienta que pagó la señal de un evento quiere desgravarse el IVA:
    /// se abona la factura EXENTA del curso (rectificativa en su serie, CV → RC) y se le factura en NV el cupón que ganó, como
    /// producto del cupón en positivo por su base, con el IVA de su ficha. Las dos se liquidan entre sí en el extracto. El cupón NO
    /// se toca. Contradice A PROPÓSITO el «nunca rectificativa» del modelo fiscal de #610: es lo que pide la clienta.
    /// </summary>
    public static class EstadosCursoACupon
    {
        /// <summary>Empezada (alguna factura hecha) y sin terminar: la está haciendo alguien o se cortó.</summary>
        public const string EN_CURSO = "EnCurso";
        /// <summary>Rectificativa, factura del cupón y liquidación hechas (o la liquidación queda para Administración).</summary>
        public const string HECHO = "Hecho";
        /// <summary>Ha fallado un paso: se sigue desde ahí al volver a pulsar; lo hecho no se repite.</summary>
        public const string ERROR = "Error";
    }

    /// <summary>Qué se ha hecho con los dos efectos (el de la rectificativa y el de la factura del cupón).</summary>
    public static class LiquidacionCursoACupon
    {
        public const string PENDIENTE = "Pendiente";
        /// <summary>Liquidados entre sí con prdLiquidar (ServicioLiquidarEfectos).</summary>
        public const string LIQUIDADA = "Liquidada";
        /// <summary>No se han encontrado los dos efectos (o son de empresas distintas): lo liquida Administración a mano.</summary>
        public const string SIN_LIQUIDAR = "SinLiquidar";
    }

    /// <summary>La fila de dbo.EventosCursoACupon (SQL directo, sin EDMX; Scripts/EventosCursoACupon.sql).</summary>
    public class CursoACuponFila
    {
        public int InscripcionId { get; set; }
        public string Empresa { get; set; }
        public string FacturaCurso { get; set; }
        public string Estado { get; set; }
        public string EmpresaRectificativa { get; set; }
        public int? PedidoRectificativa { get; set; }
        public string FacturaRectificativa { get; set; }
        public string EmpresaFacturaCupon { get; set; }
        public int? PedidoCupon { get; set; }
        public string FacturaCupon { get; set; }
        public decimal? BaseCupon { get; set; }
        public decimal? IvaCupon { get; set; }
        public decimal? RecargoCupon { get; set; }
        public decimal? TotalCupon { get; set; }
        public string EstadoLiquidacion { get; set; }
        public int? NumOrdenRectificativa { get; set; }
        public int? NumOrdenFacturaCupon { get; set; }
        public string Mensaje { get; set; }
        public int Intentos { get; set; }
        public string Usuario { get; set; }
        public DateTime FechaCreacion { get; set; }
        public DateTime FechaModificacion { get; set; }
    }

    /// <summary>La factura exenta del curso tal como está (la línea de ESTA inscripción si la factura lleva varias, #691).</summary>
    public class FacturaCursoLeida
    {
        public string Empresa { get; set; }
        public string Numero { get; set; }
        public DateTime Fecha { get; set; }
        public string Serie { get; set; }
        public string Cliente { get; set; }
        public string Contacto { get; set; }
        /// <summary>El pedido del curso (el de la línea de la inscripción).</summary>
        public int Pedido { get; set; }
        /// <summary>Lo facturado por el curso de esta inscripción (exento: base = total).</summary>
        public decimal Importe { get; set; }
        /// <summary>
        /// NestoAPI#691: la factura del pedido de cursos de la plantilla lleva más inscripciones: solo se rectifica la línea de esta
        /// (<see cref="LineaPedido"/>). Null: la factura es solo de este curso y se rectifica entera.
        /// </summary>
        public int? LineaPedido { get; set; }
        public string FormaPago { get; set; }
        public string SuPedido { get; set; }
        public string Almacen { get; set; }
        public string Delegacion { get; set; }
        public string FormaVenta { get; set; }
    }

    /// <summary>La ficha del cliente/contacto de la factura del curso (para la factura del cupón).</summary>
    public class FichaCursoACupon
    {
        public string Iva { get; set; }
        public string PeriodoFacturacion { get; set; }
        public string Vendedor { get; set; }
        public string Ruta { get; set; }
        public string ContactoCobro { get; set; }
    }

    /// <summary>Todo lo que hace falta leer para decidir y para el ensayo (sin el cupón, que se lee aparte: solo lectura).</summary>
    public class DatosCursoACupon
    {
        public EventoInscripcion Inscripcion { get; set; }
        public string Evento { get; set; }
        public DateTime? FechaEvento { get; set; }
        public FacturacionCursoInscripcion Facturacion { get; set; }
        public FacturaCursoLeida FacturaCurso { get; set; }
        /// <summary>Lo que ya corrige la factura del curso (o su línea): rectificativas emitidas y pedidos de rectificativa sin facturar.</summary>
        public List<string> Correcciones { get; set; } = new List<string>();
        public FichaCursoACupon Ficha { get; set; }
        /// <summary>La fila de dbo.EventosCursoACupon de esta inscripción (null si nunca se ha empezado).</summary>
        public CursoACuponFila Fila { get; set; }
    }

    /// <summary>La factura del cupón calculada: base, IVA, recargo y total, y lo que no cuadra con la señal.</summary>
    public class CalculoFacturaCupon
    {
        public decimal Senal { get; set; }
        public decimal Base { get; set; }
        public decimal PorcentajeIva { get; set; }
        public decimal Iva { get; set; }
        public decimal PorcentajeRecargo { get; set; }
        public decimal Recargo { get; set; }
        public decimal Total { get; set; }
        /// <summary>Total − señal: 0 si cuadra al céntimo; −0,01 con 100 € al 21 % (82,64 + 17,35 = 99,99).</summary>
        public decimal Diferencia => Total - Senal;
    }

    // ---------------- La respuesta ----------------

    public class DocumentoCursoACuponDTO
    {
        public string Empresa { get; set; }
        public int? Pedido { get; set; }
        /// <summary>Null en el ensayo (todavía no existe).</summary>
        public string Numero { get; set; }
        public string Serie { get; set; }
        public DateTime? Fecha { get; set; }
        /// <summary>Total del documento (negativo en la rectificativa).</summary>
        public decimal Importe { get; set; }
    }

    public class FacturaCuponCursoACuponDTO : DocumentoCursoACuponDTO
    {
        public string Producto { get; set; }
        public string Texto { get; set; }
        public decimal Base { get; set; }
        public decimal PorcentajeIva { get; set; }
        public decimal Iva { get; set; }
        public decimal PorcentajeRecargo { get; set; }
        public decimal Recargo { get; set; }
        public decimal Total { get; set; }
    }

    public class ExtractoCursoACuponDTO
    {
        /// <summary>Pendiente (ensayo o sin hacer), Liquidada o SinLiquidar.</summary>
        public string EstadoLiquidacion { get; set; }
        /// <summary>El efecto de la rectificativa (negativo: a favor de la clienta).</summary>
        public decimal ImporteRectificativa { get; set; }
        /// <summary>El efecto de la factura del cupón (positivo).</summary>
        public decimal ImporteFacturaCupon { get; set; }
        /// <summary>
        /// Lo que queda en el extracto tras liquidarlas. Carlos 02/12/26: 0 también cuando el IVA no da la señal exacta (100 € al 21 % →
        /// 99,99), porque ese céntimo se regulariza como redondeo (<see cref="Regularizado"/>). Distinto de 0 solo si no se ha podido
        /// regularizar (supera la tolerancia, no se han liquidado o ha fallado el asiento).
        /// </summary>
        public decimal QuedaPendiente { get; set; }
        public string Texto { get; set; }
        /// <summary>
        /// Carlos 02/12/26: lo regularizado como redondeo (en positivo; 0 si cuadra o no se regulariza). En el ensayo, lo que se
        /// regularizará.
        /// </summary>
        public decimal Regularizado { get; set; }
        /// <summary>65900004 (la clienta debería un céntimo: gasto) o 75900004 (lo tenía a favor: ingreso). Null si no hay.</summary>
        public string CuentaRegularizacion { get; set; }
        /// <summary>El asiento de la regularización (null en el ensayo o si no se ha hecho).</summary>
        public int? AsientoRegularizacion { get; set; }
        /// <summary>«La factura sale por 99,99 €: el céntimo de diferencia con el abono se regulariza como redondeo.» Null si cuadra.</summary>
        public string TextoRegularizacion { get; set; }
    }

    /// <summary>El efecto que queda con el céntimo tras liquidar (el de la rectificativa o el de la factura del cupón).</summary>
    public class EfectoPendienteCursoACupon
    {
        public string Empresa { get; set; }
        public int NumOrden { get; set; }
        public string Cliente { get; set; }
        public string Contacto { get; set; }
        public string Documento { get; set; }
        public string Efecto { get; set; }
        public decimal ImportePdte { get; set; }
        public string Delegacion { get; set; }
        public string FormaVenta { get; set; }
        public string FormaPago { get; set; }
        public string Vendedor { get; set; }
        public string Ruta { get; set; }
    }

    /// <summary>Lo que ha pasado con el céntimo (Carlos 02/12/26).</summary>
    public class RegularizacionCursoACupon
    {
        /// <summary>Regularizado ahora o ya lo estaba (el efecto ya no tenía nada pendiente).</summary>
        public bool Hecha { get; set; }
        /// <summary>En positivo.</summary>
        public decimal Importe { get; set; }
        public string Cuenta { get; set; }
        public int? Asiento { get; set; }
        /// <summary>Lo que se apunta en la fila (Mensaje): con <see cref="Hecha"/>, la marca que lee <see cref="ReglasCursoACupon.LeerRegularizacion"/>.</summary>
        public string Mensaje { get; set; }
    }

    public class CuponCursoACuponDTO
    {
        public string Codigo { get; set; }
        public decimal Importe { get; set; }
        /// <summary>El de hoy (<see cref="ReglasCupon.EstadoEfectivo"/>). Este camino NO lo cambia.</summary>
        public string Estado { get; set; }
        public int? UsadoEnPedido { get; set; }
        public string FacturaUso { get; set; }
        public string Texto { get; set; }
        /// <summary>
        /// Carlos 02/12/26: null si está canjeado (el caso normal). Si no: «El cupón todavía no se ha usado: el cargo se compensará
        /// cuando lo use.» o «El cupón está caducado/anulado: el cargo no se compensará con ningún descuento.»
        /// </summary>
        public string Aviso { get; set; }
    }

    /// <summary>POST api/Eventos/Inscripciones/{id}/PasarCursoACupon (ensayo o de verdad).</summary>
    public class ResultadoCursoACuponDTO
    {
        public int InscripcionId { get; set; }
        public bool Ensayo { get; set; }
        /// <summary>Ya estaba hecho antes de esta llamada: no se ha repetido nada.</summary>
        public bool YaHecho { get; set; }
        /// <summary>Null en el ensayo de algo sin empezar; EnCurso, Hecho o Error.</summary>
        public string Estado { get; set; }
        public string Evento { get; set; }
        public string Cliente { get; set; }
        public string Contacto { get; set; }
        public DocumentoCursoACuponDTO FacturaCurso { get; set; }
        public DocumentoCursoACuponDTO Rectificativa { get; set; }
        public FacturaCuponCursoACuponDTO FacturaCupon { get; set; }
        public ExtractoCursoACuponDTO Extracto { get; set; }
        public CuponCursoACuponDTO Cupon { get; set; }
        /// <summary>«El curso deja de facturarse exento y pasa a llevar IVA: Nueva Visión ingresa X € de IVA que antes no ingresaba.»</summary>
        public string Aviso { get; set; }
        /// <summary>
        /// Carlos 02/12/26: «El cliente factura a fin de mes: estas dos facturas saldrán hoy.» Null si la ficha es de periodo normal.
        /// </summary>
        public string AvisoFinDeMes { get; set; }
        public string Mensaje { get; set; }
    }

    /// <summary>Lo que lee la lista de inscripciones para pintar (o no) el botón en Nesto.</summary>
    public class MarcaCursoACupon
    {
        public int InscripcionId { get; set; }
        public string EstadoFacturacion { get; set; }
        public string FacturaCurso { get; set; }
        public string Estado { get; set; }
        public string FacturaRectificativa { get; set; }
        public string FacturaCupon { get; set; }
        /// <summary>La inscripción tiene cupón, en el estado que sea (Carlos 02/12/26: usado, sin usar, caducado o anulado).</summary>
        public bool TieneCupon { get; set; }
        public bool FacturaCorregida { get; set; }
    }

    /// <summary>LAS REGLAS (puras, sin base de datos).</summary>
    public static class ReglasCursoACupon
    {
        public const string TABLA_RASTRO = "CursoPasadoACupon";

        public const string ERROR_SIN_PERMISO = "CURSO_A_CUPON_SIN_PERMISO";
        public const string ERROR_SIN_SCRIPT = "CURSO_A_CUPON_SIN_SCRIPT";
        public const string ERROR_SIN_FACTURA = "CURSO_A_CUPON_SIN_FACTURA";
        public const string ERROR_SIN_CUPON = "CURSO_A_CUPON_SIN_CUPON";
        public const string ERROR_YA_CORREGIDA = "CURSO_A_CUPON_FACTURA_YA_CORREGIDA";
        public const string ERROR_IMPORTES = "CURSO_A_CUPON_IMPORTES_DISTINTOS";
        public const string ERROR_SIN_IVA = "CURSO_A_CUPON_CLIENTE_SIN_IVA";
        public const string ERROR_OCUPADA = "CURSO_A_CUPON_OCUPADA";
        public const string ERROR_A_MEDIAS = "CURSO_A_CUPON_RECTIFICATIVA_A_MEDIAS";
        public const string ERROR_FALLO = "CURSO_A_CUPON_ERROR";

        public const string MENSAJE_SIN_PERMISO =
            "Pasar el curso a cupón con IVA lo hacen Facturación (Almacén), Administración y Dirección.";
        public const string MENSAJE_SIN_SCRIPT =
            "Falta la tabla dbo.EventosCursoACupon (Scripts/EventosCursoACupon.sql): no se puede pasar el curso a cupón hasta lanzarlo. " +
            "No se ha hecho nada.";

        private static readonly CultureInfo es = CultureInfo.GetCultureInfo("es-ES");

        /// <summary>
        /// Carlos (02/12/26): Facturación (que es el grupo Almacén, y el grupo Facturación de Alfredo), Administración y Dirección; e
        /// Informática, como en todo lo de eventos (<see cref="PermisosEventos.EsDireccion"/>). El cliente de la tienda, nunca.
        /// </summary>
        public static readonly string[] GRUPOS =
        {
            Constantes.GruposSeguridad.ALMACEN,
            Constantes.GruposSeguridad.FACTURACION,
            Constantes.GruposSeguridad.ADMINISTRACION,
            Constantes.GruposSeguridad.DIRECCION,
            Constantes.GruposSeguridad.INFORMATICA
        };

        public static bool PuedePasar(IPrincipal usuario) =>
            usuario?.Identity?.IsAuthenticated == true && PermisosEventos.ClienteDelToken(usuario) == null
            && GRUPOS.Any(g => usuario.IsInRoleSinDominio(g));

        /// <summary>Por qué no se puede (null si se puede). <paramref name="cupon"/>: el de la inscripción (null si no tiene).</summary>
        public static NestoBusinessException MotivoNoProcede(DatosCursoACupon d, CuponLeido cupon, DateTime hoy)
        {
            int id = d?.Inscripcion?.Id ?? 0;
            FacturacionCursoInscripcion f = d?.Facturacion;
            if (f == null || f.Estado?.Trim() != EstadosFacturacionCurso.FACTURADA || string.IsNullOrWhiteSpace(f.Factura) || d.FacturaCurso == null)
            {
                return Conflicto(ERROR_SIN_FACTURA, $"El curso de la inscripción {id} no está facturado: no hay factura del curso que pasar a cupón.");
            }
            string factura = f.Factura.Trim();
            if (cupon == null)
            {
                return Conflicto(ERROR_SIN_CUPON, $"La inscripción {id} no tiene cupón (señal no reembolsable o inscripción gratuita): " +
                    "no hay cupón al que pasar el curso.");
            }
            // Carlos 02/12/26: «el cupón siempre va a estar inutilizado porque es un cupón que ya se usó. Tenemos que permitirlo siempre.
            // Bueno, siempre no: solo una vez por cupón usado». El estado del cupón (usado, emitido, activo, caducado, anulado) ya no
            // rechaza: basta con que la inscripción tenga cupón. «Una vez» = la fila de dbo.EventosCursoACupon de la inscripción (el
            // cupón es de UNA inscripción, Cupones.EventoInscripcionId): Hecho devuelve YaHecho sin repetir nada, y la factura del curso
            // ya rectificada da FACTURA_YA_CORREGIDA. El ensayo avisa si el cupón no está canjeado (AvisoCupon).
            // Retomar lo empezado: la corrección que hay puede ser la nuestra (se mira al seguir, no aquí)
            bool empezada = d.Fila != null && !string.IsNullOrWhiteSpace(d.Fila.FacturaRectificativa);
            if (d.Fila == null && d.Correcciones != null && d.Correcciones.Any())
            {
                return Conflicto(ERROR_YA_CORREGIDA, $"La factura {factura} del curso ya está corregida ({string.Join(", ", d.Correcciones)}): " +
                    "no se puede pasar a cupón.");
            }
            decimal senal = Math.Round(cupon.Importe, 2, MidpointRounding.AwayFromZero);
            if (!empezada && Math.Round(d.FacturaCurso.Importe, 2, MidpointRounding.AwayFromZero) != senal)
            {
                return Conflicto(ERROR_IMPORTES, $"La factura {factura} del curso es de {Euros(d.FacturaCurso.Importe)} € y el cupón " +
                    $"{cupon.Codigo?.Trim()} de {Euros(cupon.Importe)} €: con importes distintos el extracto no quedaría a cero. Hágalo a mano.");
            }
            if (string.IsNullOrWhiteSpace(d.Ficha?.Iva))
            {
                return Conflicto(ERROR_SIN_IVA, $"El cliente {d.FacturaCurso.Cliente?.Trim()} no lleva IVA en la ficha: la factura del cupón no " +
                    "llevaría IVA y no tendría nada que desgravarse.");
            }
            // Carlos 02/12/26: el cliente de fin de mes YA NO se rechaza. Las dos facturas (la rectificativa por CopiarFacturaRequest.
            // ForzarPeriodoNormal y la del cupón, creada con periodo normal) salen hoy; la ficha no se toca. Ver AvisoFinDeMes.
            return null;
        }

        public const string AVISO_FIN_DE_MES = "El cliente factura a fin de mes: estas dos facturas saldrán hoy.";

        /// <summary>
        /// Carlos 02/12/26: con el cliente de fin de mes se hace igual (la rectificativa y la factura del cupón con periodo normal, sin
        /// cambiar la ficha); el ensayo lo avisa. Null si la ficha factura con periodo normal.
        /// </summary>
        public static string AvisoFinDeMes(FichaCursoACupon ficha) =>
            ficha?.PeriodoFacturacion?.Trim() == Constantes.Pedidos.PERIODO_FACTURACION_FIN_DE_MES ? AVISO_FIN_DE_MES : null;

        /// <summary>
        /// La factura del cupón: la base con la que el cupón se descuenta hoy (<see cref="ReglasCupon.PrecioLinea(decimal, PorcentajesIvaCupon)"/>,
        /// redondeada a 2 decimales con <see cref="RoundingHelper"/>), y el IVA y el recargo redondeados como la factura. Si con esa base el
        /// total no es la señal y con la del céntimo de al lado sí, esa (para que el extracto quede a cero). Si ninguna cuadra (100 € al
        /// 21 %: 82,64 + 17,35 = 99,99; 82,65 + 17,36 = 100,01), la del cupón: queda <see cref="CalculoFacturaCupon.Diferencia"/> a favor
        /// de la clienta, el mismo céntimo que ya descuenta el cupón.
        /// </summary>
        public static CalculoFacturaCupon FacturaCupon(decimal importeCupon, PorcentajesIvaCupon porcentajes)
        {
            PorcentajesIvaCupon p = porcentajes ?? PorcentajesIvaCupon.PorDefecto;
            decimal senal = RoundingHelper.DosDecimalesRound(importeCupon);
            decimal delCupon = RoundingHelper.DosDecimalesRound(ReglasCupon.PrecioLinea(senal, p));
            CalculoFacturaCupon elegido = null;
            foreach (decimal candidata in new[] { delCupon, delCupon + 0.01M, delCupon - 0.01M })
            {
                CalculoFacturaCupon c = Calcular(senal, candidata, p);
                if (c.Total == senal)
                {
                    elegido = c;
                    break;
                }
            }
            return elegido ?? Calcular(senal, delCupon, p);
        }

        private static CalculoFacturaCupon Calcular(decimal senal, decimal baseImponible, PorcentajesIvaCupon p)
        {
            decimal iva = RoundingHelper.DosDecimalesRound(baseImponible * p.Iva / 100M);
            decimal recargo = RoundingHelper.DosDecimalesRound(baseImponible * p.RecargoEquivalencia / 100M);
            return new CalculoFacturaCupon
            {
                Senal = senal,
                Base = baseImponible,
                PorcentajeIva = p.Iva,
                Iva = iva,
                PorcentajeRecargo = p.RecargoEquivalencia,
                Recargo = recargo,
                Total = baseImponible + iva + recargo
            };
        }

        /// <summary>El texto de la línea (char(50)): «Cupón EV-2611-WGMB (sustituye a CV2600123)».</summary>
        public static string TextoLinea(string codigoCupon, string facturaCurso)
        {
            string texto = $"Cupón {codigoCupon?.Trim()} (sustituye a {facturaCurso?.Trim()})";
            return texto.Length > ReglasCupon.LONGITUD_TEXTO_LINEA ? texto.Substring(0, ReglasCupon.LONGITUD_TEXTO_LINEA) : texto;
        }

        /// <summary>El comentario del pedido del cupón: «Cupón del evento «…» (sustituye a la factura … del curso)».</summary>
        public static string ComentarioPedidoCupon(string evento, string codigoCupon, string facturaCurso, int inscripcionId) =>
            $"Cupón {codigoCupon?.Trim()} del evento «{evento?.Trim()}» (sustituye a la factura {facturaCurso?.Trim()} del curso, que se abona: " +
            $"la clienta pasa a tener el IVA). {MarcaPedido(inscripcionId)}";

        /// <summary>La marca que llevan los dos pedidos (la rectificativa y el del cupón) para encontrarlos si algo se corta a medias.</summary>
        public static string MarcaPedido(int inscripcionId) => $"[Curso pasado a cupón, inscripción {inscripcionId}]";

        public static string Aviso(CalculoFacturaCupon c)
        {
            if (c == null)
            {
                return null;
            }
            string aviso = $"El curso deja de facturarse exento y pasa a llevar IVA: Nueva Visión ingresa {Euros(c.Iva)} € de IVA que antes no ingresaba.";
            return c.Recargo != 0 ? aviso + $" Y {Euros(c.Recargo)} € de recargo de equivalencia." : aviso;
        }

        /// <summary>Lo que queda en el extracto tras liquidar la rectificativa (−señal) contra la factura del cupón (+total).</summary>
        public static decimal QuedaPendiente(decimal senal, decimal totalCupon) => totalCupon - senal;

        // ---------------- El céntimo: se regulariza como redondeo (Carlos 02/12/26) ----------------

        /// <summary>
        /// Carlos 02/12/26 («opción 2»): el diario de la regularización. El MISMO mecanismo que <see cref="ToleranciaRedondeoCobro"/>
        /// (#824), que contabiliza su céntimo en este diario contra las mismas cuentas: así no se estrena un diario.
        /// </summary>
        public const string DIARIO_REGULARIZACION = "_CobrosTPV";

        /// <summary>
        /// ¿El céntimo entre la factura del cupón y la señal se regulariza? Sí si hay diferencia y no pasa de la tolerancia de
        /// redondeo de los cobros (<see cref="ToleranciaRedondeoCobro.MAXIMA"/>, 0,05 €). Por encima no se toca: queda en el extracto.
        /// </summary>
        public static bool SeRegulariza(decimal senal, decimal totalCupon) => ToleranciaRedondeoCobro.EsRedondeo(QuedaPendiente(senal, totalCupon));

        /// <summary>
        /// La cuenta, como #824: si queda a favor de la clienta (factura por 99,99 contra el abono de 100,00: se lo «quedamos»), al
        /// Haber de 75900004 (ingreso); si quedaría a cobrarle (100,01), al Debe de 65900004 (gasto).
        /// </summary>
        public static string CuentaRegularizacion(decimal queda) =>
            queda < 0 ? Constantes.Cuentas.REGULARIZACION_SALDO_INGRESO : Constantes.Cuentas.REGULARIZACION_SALDO;

        private static bool UnCentimo(decimal importe) => Math.Round(Math.Abs(importe) * 100M, 0, MidpointRounding.AwayFromZero) == 1;

        private static string Centimos(decimal importe)
        {
            int centimos = (int)Math.Round(Math.Abs(importe) * 100M, 0, MidpointRounding.AwayFromZero);
            return centimos == 1 ? "el céntimo" : $"los {centimos} céntimos";
        }

        /// <summary>
        /// El texto del céntimo (null si cuadra). Ensayo o sin hacer: «La factura sale por 99,99 €: el céntimo de diferencia con el
        /// abono se regulariza como redondeo.» Hecho: «… se ha regularizado como redondeo (asiento N, cuenta 75900004).» Por encima de la
        /// tolerancia, que no se regulariza.
        /// </summary>
        public static string TextoRegularizacion(decimal senal, decimal totalCupon, RegularizacionCursoACupon hecha = null)
        {
            decimal queda = QuedaPendiente(senal, totalCupon);
            if (queda == 0)
            {
                return null;
            }
            string inicio = $"La factura sale por {Euros(totalCupon)} €: ";
            if (!SeRegulariza(senal, totalCupon))
            {
                return inicio + $"la diferencia de {Euros(Math.Abs(queda))} € con el abono supera la tolerancia de redondeo " +
                    $"({Euros(ToleranciaRedondeoCobro.MAXIMA)} €): no se regulariza y queda en el extracto.";
            }
            if (hecha?.Hecha == true)
            {
                string detalle = hecha.Asiento.HasValue ? $"asiento {hecha.Asiento}, cuenta {hecha.Cuenta}" : $"cuenta {hecha.Cuenta}";
                return inicio + $"{Centimos(queda)} de diferencia con el abono {(UnCentimo(queda) ? "se ha" : "se han")} regularizado como redondeo ({detalle}).";
            }
            return inicio + $"{Centimos(queda)} de diferencia con el abono {(UnCentimo(queda) ? "se regulariza" : "se regularizan")} como redondeo.";
        }

        /// <summary>El concepto del asiento (50 caracteres): «Redondeo curso a cupón RC2600010 / NV2617001».</summary>
        public static string ConceptoRegularizacion(string facturaRectificativa, string facturaCupon)
        {
            string concepto = $"Redondeo curso a cupón {facturaRectificativa?.Trim()} / {facturaCupon?.Trim()}";
            return concepto.Length > 50 ? concepto.Substring(0, 50) : concepto;
        }

        /// <summary>
        /// Qué hacer con el efecto que debería quedar con el céntimo (<paramref name="esperado"/> = total − señal: −0,01 en la
        /// rectificativa o +0,01 en la factura del cupón). Null: contabilizar. Si no, el resultado (ya regularizado si el efecto ya no
        /// tiene nada pendiente —se hizo en un intento anterior—; sin hacer si no está o no tiene justo lo esperado).
        /// </summary>
        public static RegularizacionCursoACupon AntesDeRegularizar(EfectoPendienteCursoACupon efecto, decimal esperado)
        {
            decimal importe = Math.Abs(esperado);
            string cuenta = CuentaRegularizacion(esperado);
            if (efecto == null)
            {
                return new RegularizacionCursoACupon
                {
                    Hecha = false, Importe = importe, Cuenta = cuenta,
                    Mensaje = $"No se ha regularizado el redondeo de {Euros(importe)} €: no se encuentra el efecto que lo tiene pendiente. Hágalo a mano."
                };
            }
            decimal pendiente = RoundingHelper.DosDecimalesRound(efecto.ImportePdte);
            if (pendiente == 0)
            {
                return new RegularizacionCursoACupon
                {
                    Hecha = true, Importe = importe, Cuenta = cuenta,
                    Mensaje = MensajeRegularizado(importe, cuenta, null) + " El efecto ya no tenía nada pendiente."
                };
            }
            if (pendiente != RoundingHelper.DosDecimalesRound(esperado))
            {
                return new RegularizacionCursoACupon
                {
                    Hecha = false, Importe = importe, Cuenta = cuenta,
                    Mensaje = $"No se ha regularizado el redondeo: el efecto {efecto.Documento?.Trim()} tiene {Euros(pendiente)} € pendientes y se " +
                        $"esperaban {Euros(esperado)} €. Hágalo a mano."
                };
            }
            return null;
        }

        /// <summary>
        /// Las dos líneas de PreContabilidad (pura): la del cliente, que liquida el efecto que queda con el céntimo (al Debe si es el
        /// de la rectificativa, negativo; al Haber si es el de la factura del cupón), y la de Regularización de saldo en el lado
        /// contrario, como <c>ServicioPagos.ConstruirLineasCobro</c> con su tolerancia (#824).
        /// </summary>
        public static List<PreContabilidad> LineasRegularizacion(EfectoPendienteCursoACupon efecto, string concepto, string usuario, DateTime hoy, DateTime ahora)
        {
            decimal pendiente = RoundingHelper.DosDecimalesRound(efecto.ImportePdte);
            decimal importe = Math.Abs(pendiente);
            string empresa = efecto.Empresa?.Trim();
            string documento = efecto.Documento?.Trim();
            var cliente = new PreContabilidad
            {
                Empresa = empresa,
                Nº_Cuenta = efecto.Cliente?.Trim(),
                Contacto = efecto.Contacto?.Trim(),
                TipoCuenta = Constantes.Contabilidad.TiposCuenta.CLIENTE,
                TipoApunte = Constantes.TiposExtractoCliente.PAGO,
                Debe = pendiente < 0 ? importe : 0,
                Haber = pendiente > 0 ? importe : 0,
                Concepto = concepto,
                Nº_Documento = documento,
                Efecto = efecto.Efecto?.Trim(),
                Diario = DIARIO_REGULARIZACION,
                Fecha = hoy,
                FechaVto = hoy,
                Asiento = 1,
                Asiento_Automático = true,
                Delegación = efecto.Delegacion?.Trim(),
                FormaVenta = efecto.FormaVenta?.Trim(),
                FormaPago = efecto.FormaPago?.Trim(),
                Vendedor = efecto.Vendedor?.Trim(),
                Ruta = efecto.Ruta?.Trim(),
                Liquidado = efecto.NumOrden,
                Origen = empresa,
                Usuario = usuario,
                Fecha_Modificación = ahora
            };
            var regularizacion = new PreContabilidad
            {
                Empresa = empresa,
                Nº_Cuenta = CuentaRegularizacion(pendiente),
                TipoCuenta = Constantes.Contabilidad.TiposCuenta.CUENTA_CONTABLE,
                TipoApunte = Constantes.TiposExtractoCliente.PAGO,
                Debe = pendiente > 0 ? importe : 0,
                Haber = pendiente < 0 ? importe : 0,
                Concepto = concepto,
                Nº_Documento = documento,
                Diario = DIARIO_REGULARIZACION,
                Fecha = hoy,
                FechaVto = hoy,
                Asiento = 1,
                Asiento_Automático = true,
                Delegación = efecto.Delegacion?.Trim(),
                FormaVenta = efecto.FormaVenta?.Trim(),
                FormaPago = efecto.FormaPago?.Trim(),
                Origen = empresa,
                Usuario = usuario,
                Fecha_Modificación = ahora
            };
            return new List<PreContabilidad> { cliente, regularizacion };
        }

        /// <summary>La marca que queda en la fila (Mensaje) y que lee <see cref="LeerRegularizacion"/>.</summary>
        public static string MensajeRegularizado(decimal importe, string cuenta, int? asiento) =>
            $"Regularizado {Euros(Math.Abs(importe))} € como redondeo (cuenta {cuenta}{(asiento.HasValue ? $", asiento {asiento}" : "")}).";

        private static readonly System.Text.RegularExpressions.Regex REGULARIZADO = new System.Text.RegularExpressions.Regex(
            @"Regularizado (?<importe>\d+(?:\.\d{3})*,\d{2}) € como redondeo \(cuenta (?<cuenta>\d+)(?:, asiento (?<asiento>\d+))?\)");

        /// <summary>Lo regularizado según la marca del Mensaje de la fila (null si no se ha regularizado nada).</summary>
        public static RegularizacionCursoACupon LeerRegularizacion(string mensaje)
        {
            System.Text.RegularExpressions.Match m = string.IsNullOrEmpty(mensaje) ? null : REGULARIZADO.Match(mensaje);
            if (m == null || !m.Success)
            {
                return null;
            }
            return new RegularizacionCursoACupon
            {
                Hecha = true,
                Importe = decimal.Parse(m.Groups["importe"].Value, es),
                Cuenta = m.Groups["cuenta"].Value,
                Asiento = m.Groups["asiento"].Success ? int.Parse(m.Groups["asiento"].Value, CultureInfo.InvariantCulture) : (int?)null,
                Mensaje = mensaje
            };
        }

        public static string TextoExtracto(decimal senal, CalculoFacturaCupon c, string estadoLiquidacion, string facturaRectificativa, string facturaCupon)
            => TextoExtracto(senal, c, estadoLiquidacion, facturaRectificativa, facturaCupon, regularizado: false);

        /// <param name="regularizado">Carlos 02/12/26: el céntimo se regulariza (o se ha regularizado) como redondeo: el extracto queda a cero.</param>
        public static string TextoExtracto(decimal senal, CalculoFacturaCupon c, string estadoLiquidacion, string facturaRectificativa, string facturaCupon,
            bool regularizado)
        {
            string rect = string.IsNullOrWhiteSpace(facturaRectificativa) ? "La rectificativa" : $"La rectificativa {facturaRectificativa.Trim()}";
            string nv = string.IsNullOrWhiteSpace(facturaCupon) ? "la factura del cupón" : $"la factura {facturaCupon.Trim()}";
            string texto = $"{rect} deja un efecto de −{Euros(senal)} € a favor de la clienta y {nv} uno de {Euros(c.Total)} €; ";
            switch (estadoLiquidacion)
            {
                case LiquidacionCursoACupon.LIQUIDADA:
                    texto += "se han liquidado entre sí.";
                    break;
                case LiquidacionCursoACupon.SIN_LIQUIDAR:
                    texto += "NO se han podido liquidar entre sí: lo hace Administración a mano (se le ha avisado).";
                    break;
                default:
                    texto += "se liquidan entre sí.";
                    break;
            }
            decimal queda = QuedaPendiente(senal, c.Total);
            if (queda == 0)
            {
                texto += " El extracto queda a cero.";
            }
            else if (regularizado)
            {
                texto += $" {Centimos(queda).Substring(0, 1).ToUpper(es)}{Centimos(queda).Substring(1)} de diferencia ({Euros(Math.Abs(queda))} €: con el IVA al " +
                    $"{Euros(c.PorcentajeIva)} % ninguna base da {Euros(senal)} € exactos) {(UnCentimo(queda) ? "se regulariza" : "se regularizan")} como redondeo en la cuenta " +
                    $"{CuentaRegularizacion(queda)}. El extracto queda a cero.";
            }
            else
            {
                texto += $" Queda {Euros(Math.Abs(queda))} € {(queda < 0 ? "a favor de la clienta" : "a cobrar a la clienta")} en " +
                    $"{(queda < 0 ? "la rectificativa" : "la factura del cupón")}: con el IVA al {Euros(c.PorcentajeIva)} % ninguna base da " +
                    $"{Euros(senal)} € exactos ({Euros(c.Base)} + {Euros(c.Iva)}{(c.Recargo != 0 ? " + " + Euros(c.Recargo) : "")} = {Euros(c.Total)}). " +
                    "Es el mismo céntimo que ya descuenta el cupón en su pedido.";
            }
            return texto + " La señal ya estaba liquidada contra la factura del curso y no se toca.";
        }

        public static CuponCursoACuponDTO Cupon(CuponLeido cupon, DateTime hoy)
        {
            if (cupon == null)
            {
                return null;
            }
            string estado = ReglasCupon.EstadoEfectivo(cupon, hoy);
            return new CuponCursoACuponDTO
            {
                Codigo = cupon.Codigo?.Trim(),
                Importe = cupon.Importe,
                Estado = estado,
                UsadoEnPedido = estado == EstadosCupon.USADO ? cupon.UsadoEnPedido : null,
                FacturaUso = cupon.FacturaUso?.Trim(),
                Texto = $"El cupón {cupon.Codigo?.Trim()} no se toca: sigue {TextoEstado(estado)}" +
                    (estado == EstadosCupon.USADO && cupon.UsadoEnPedido.HasValue ? $" (pedido {cupon.UsadoEnPedido})" : string.Empty) + ".",
                Aviso = AvisoCupon(estado)
            };
        }

        /// <summary>Carlos 02/12/26: el aviso del ensayo según el estado de hoy del cupón (null si está canjeado).</summary>
        public static string AvisoCupon(string estadoEfectivo)
        {
            switch (estadoEfectivo)
            {
                case EstadosCupon.USADO:
                    return null;
                case EstadosCupon.CADUCADO:
                    return "El cupón está caducado: el cargo no se compensará con ningún descuento.";
                case EstadosCupon.ANULADO:
                    return "El cupón está anulado: el cargo no se compensará con ningún descuento.";
                default:
                    return "El cupón todavía no se ha usado: el cargo se compensará cuando lo use.";
            }
        }

        private static string TextoEstado(string estado)
        {
            switch (estado)
            {
                case EstadosCupon.USADO: return "usado";
                case EstadosCupon.ACTIVO: return "activo";
                case EstadosCupon.EMITIDO: return "emitido (vale desde el día del evento)";
                case EstadosCupon.CADUCADO: return "caducado";
                default: return "anulado";
            }
        }

        /// <summary>
        /// Para la lista de inscripciones (Nesto pinta el botón): el curso facturado, con cupón (en el estado que sea, Carlos 02/12/26),
        /// sin corregir y sin hacer. La
        /// corrección se mira por factura (en la de la plantilla #691, cualquier línea corregida oculta el botón: el POST lo mira por línea).
        /// </summary>
        public static bool SePuede(MarcaCursoACupon m) =>
            m != null && string.IsNullOrWhiteSpace(m.Estado)
            && m.EstadoFacturacion?.Trim() == EstadosFacturacionCurso.FACTURADA && !string.IsNullOrWhiteSpace(m.FacturaCurso)
            && m.TieneCupon && !m.FacturaCorregida;

        /// <summary>Ya está hecho (para la lista): estado Hecho.</summary>
        public static bool Hecho(MarcaCursoACupon m) => m?.Estado?.Trim() == EstadosCursoACupon.HECHO;

        /// <summary>El JSON del rastro en Modificaciones (Tabla «CursoPasadoACupon»).</summary>
        public static string RastroNuevo(DatosCursoACupon d, CursoACuponFila fila, CuponLeido cupon, string usuario) =>
            Newtonsoft.Json.JsonConvert.SerializeObject(new
            {
                Inscripcion = d?.Inscripcion?.Id,
                Evento = d?.Evento,
                Empresa = d?.FacturaCurso?.Empresa?.Trim(),
                Cliente = d?.FacturaCurso?.Cliente?.Trim(),
                Contacto = d?.FacturaCurso?.Contacto?.Trim(),
                FacturaCurso = fila?.FacturaCurso?.Trim(),
                Rectificativa = fila?.FacturaRectificativa?.Trim(),
                PedidoRectificativa = fila?.PedidoRectificativa,
                FacturaCupon = fila?.FacturaCupon?.Trim(),
                PedidoCupon = fila?.PedidoCupon,
                fila?.BaseCupon,
                fila?.IvaCupon,
                fila?.RecargoCupon,
                fila?.TotalCupon,
                Liquidacion = fila?.EstadoLiquidacion,
                Regularizacion = LeerRegularizacion(fila?.Mensaje) is RegularizacionCursoACupon r
                    ? new { r.Importe, r.Cuenta, r.Asiento }
                    : null,
                Cupon = cupon?.Codigo?.Trim(),
                EstadoCupon = cupon?.Estado?.Trim(),
                Usuario = usuario
            });

        public static string RastroAnterior(DatosCursoACupon d) =>
            $"INS{d?.Inscripcion?.Id}|{d?.FacturaCurso?.Empresa?.Trim()}|{d?.FacturaCurso?.Numero?.Trim()}";

        internal static string Euros(decimal importe) => importe.ToString("N2", es);

        internal static NestoBusinessException Conflicto(string codigo, string mensaje, HttpStatusCode estado = HttpStatusCode.Conflict) =>
            new NestoBusinessException(mensaje, new ErrorContext { ErrorCode = codigo }) { StatusCode = estado };
    }

    // ---------------- Lo que lee y lo que escribe ----------------

    /// <summary>Lo que hay que leer de la base de datos (todo solo lectura).</summary>
    public interface ILectorCursoACupon
    {
        /// <summary>Si existe dbo.EventosCursoACupon (Scripts/EventosCursoACupon.sql).</summary>
        Task<bool> HayTabla();
        /// <summary>Null si no existe la inscripción.</summary>
        Task<DatosCursoACupon> Leer(int inscripcionId);
        /// <summary>Para la lista de inscripciones: UNA consulta para todas. Sin la tabla, vacío.</summary>
        Task<Dictionary<int, MarcaCursoACupon>> LeerMarcas(IEnumerable<int> inscripciones);
    }

    public class RectificativaCursoACupon
    {
        public string Empresa { get; set; }
        public int? Pedido { get; set; }
        public string Factura { get; set; }
    }

    public class LiquidacionCursoACuponResultado
    {
        public string Estado { get; set; }
        public int? NumOrdenRectificativa { get; set; }
        public int? NumOrdenFacturaCupon { get; set; }
        public string Mensaje { get; set; }
    }

    /// <summary>Los pasos que escriben (cada uno por el camino que ya existe). Ninguno toca el cupón.</summary>
    public interface IPasosCursoACupon
    {
        /// <summary>Crea la fila si no está y la reserva para este proceso. False si la está haciendo otro ahora mismo.</summary>
        Task<bool> Reclamar(int inscripcionId, string empresa, string facturaCurso, string usuario);
        Task Soltar(int inscripcionId);
        Task Guardar(CursoACuponFila fila);
        /// <summary>
        /// Al retomar sin rectificativa apuntada: la que ya rectifica la factura del curso (o su línea), si se llegó a hacer y no se
        /// apuntó. Null si no hay.
        /// </summary>
        Task<RectificativaCursoACupon> RectificativaYaHecha(DatosCursoACupon d);
        /// <summary>Al retomar: el pedido de la rectificativa que quedó sin facturar de un intento anterior (con la marca). Null si no hay.</summary>
        Task<int?> PedidoRectificativaAMedias(DatosCursoACupon d);
        /// <summary>La rectificativa del curso por CopiarFactura (InvertirCantidades, albarán y factura, vinculaciones y Verifactu).</summary>
        Task<RectificativaCursoACupon> HacerRectificativa(DatosCursoACupon d, string usuario);
        /// <summary>El pedido del cupón (NV), apuntado en la fila EN LA MISMA transacción. Devuelve el número.</summary>
        Task<int> CrearPedidoCupon(DatosCursoACupon d, CuponLeido cupon, CalculoFacturaCupon calculo, string usuario);
        /// <summary>Albarán y factura (ServicioFacturas.CrearFactura); si ya está facturado, esa factura.</summary>
        Task<FacturaCursoCreada> Facturar(string empresa, int pedido, string usuario);
        /// <summary>Liquida el efecto de la rectificativa contra el de la factura del cupón (ServicioLiquidarEfectos, prdLiquidar).</summary>
        Task<LiquidacionCursoACuponResultado> Liquidar(DatosCursoACupon d, CursoACuponFila fila, string usuario);
        /// <summary>
        /// Carlos 02/12/26: regulariza como redondeo el céntimo que queda tras liquidar (<paramref name="diferencia"/> = total − señal):
        /// liquida el efecto que lo tiene contra 65900004/75900004 (prdContabilizar, con su propio contexto; nunca dentro de una
        /// transacción de otro). Si el efecto ya no tiene nada pendiente (intento anterior), no contabiliza nada.
        /// </summary>
        Task<RegularizacionCursoACupon> Regularizar(DatosCursoACupon d, CursoACuponFila fila, decimal diferencia, string usuario);
        /// <summary>Estado Hecho y la fila de Modificaciones, en una transacción.</summary>
        Task Terminar(CursoACuponFila fila, string rastroAnterior, string rastroNuevo, string usuario);
    }

    /// <summary>
    /// POST api/Eventos/Inscripciones/{id}/PasarCursoACupon. No cabe en UNA transacción (prdCrearAlbaránVta y prdCrearFacturaVta
    /// abren la suya y las facturas salen a Verifactu): el patrón de reintentos seguros de la facturación del curso
    /// (<see cref="ConfirmadorSenalEvento"/>): cada paso queda apuntado en dbo.EventosCursoACupon y se sigue desde donde se quedó; el
    /// pedido del cupón y su número en la fila van juntos; las facturas nunca se repiten. Nada se encola ni abre otra conexión dentro
    /// de una transacción.
    /// </summary>
    public class ServicioCursoACupon
    {
        private readonly ILectorCursoACupon lector;
        private readonly IPasosCursoACupon pasos;
        private readonly IRepositorioCupones cupones;
        private readonly IAvisadorFacturacionCurso avisador;
        private readonly Func<DateTime> ahora;

        public ServicioCursoACupon(NVEntities db)
            : this(new LectorCursoACupon(db), new PasosCursoACupon(db), new RepositorioCupones(db), new AvisadorFacturacionCurso(), null)
        {
        }

        internal ServicioCursoACupon(ILectorCursoACupon lector, IPasosCursoACupon pasos, IRepositorioCupones cupones,
            IAvisadorFacturacionCurso avisador, Func<DateTime> ahora)
        {
            this.lector = lector;
            this.pasos = pasos;
            this.cupones = cupones;
            this.avisador = avisador;
            this.ahora = ahora ?? (() => DateTime.Now);
        }

        public async Task<ResultadoCursoACuponDTO> Pasar(int inscripcionId, bool ensayo, IPrincipal usuario)
        {
            if (!ReglasCursoACupon.PuedePasar(usuario))
            {
                throw ReglasCursoACupon.Conflicto(ReglasCursoACupon.ERROR_SIN_PERMISO, ReglasCursoACupon.MENSAJE_SIN_PERMISO, HttpStatusCode.Forbidden);
            }
            if (!await lector.HayTabla().ConfigureAwait(false))
            {
                throw ReglasCursoACupon.Conflicto(ReglasCursoACupon.ERROR_SIN_SCRIPT, ReglasCursoACupon.MENSAJE_SIN_SCRIPT, HttpStatusCode.ServiceUnavailable);
            }
            DatosCursoACupon d = await lector.Leer(inscripcionId).ConfigureAwait(false)
                ?? throw new NestoBusinessException($"No existe la inscripción {inscripcionId}.") { StatusCode = HttpStatusCode.NotFound };
            // El cupón solo se LEE: este camino no lo anula, ni lo cambia de estado ni de importe (decisión de Carlos 02/12/26)
            CuponLeido cupon = await cupones.LeerDeInscripcion(inscripcionId).ConfigureAwait(false);
            DateTime hoy = ahora();

            if (d.Fila?.Estado?.Trim() == EstadosCursoACupon.HECHO)
            {
                return Resultado(d, d.Fila, cupon, Calculo(d.Fila, cupon), hoy, ensayo, yaHecho: true);
            }
            NestoBusinessException motivo = ReglasCursoACupon.MotivoNoProcede(d, cupon, hoy);
            if (motivo != null)
            {
                throw motivo;
            }
            CalculoFacturaCupon calculo = d.Fila?.TotalCupon != null
                ? Calculo(d.Fila, cupon)
                : ReglasCursoACupon.FacturaCupon(cupon.Importe, await Porcentajes(d).ConfigureAwait(false));
            if (ensayo)
            {
                return Resultado(d, d.Fila, cupon, calculo, hoy, ensayo: true, yaHecho: false);
            }

            string usuarioSp = UsuarioAuditoriaHelper.Resolver(usuario, "API"); // va a los SP (FechasPermitidas), como CopiarFactura
            string usuarioAuditoria = UsuarioAuditoriaHelper.ParaAuditoria(usuarioSp);
            string empresa = d.FacturaCurso.Empresa?.Trim();
            string facturaCurso = d.FacturaCurso.Numero?.Trim();
            if (!await pasos.Reclamar(inscripcionId, empresa, facturaCurso, usuarioAuditoria).ConfigureAwait(false))
            {
                throw ReglasCursoACupon.Conflicto(ReglasCursoACupon.ERROR_OCUPADA,
                    $"El paso del curso a cupón de la inscripción {inscripcionId} lo está haciendo ahora otra persona. Espere un momento y vuelva a mirarlo.");
            }
            bool retomando = d.Fila != null;
            CursoACuponFila fila = d.Fila ?? new CursoACuponFila { InscripcionId = inscripcionId, Empresa = empresa, FacturaCurso = facturaCurso };
            try
            {
                fila.Estado = EstadosCursoACupon.EN_CURSO;
                fila.Usuario = usuarioAuditoria;
                if (fila.TotalCupon == null)
                {
                    fila.BaseCupon = calculo.Base;
                    fila.IvaCupon = calculo.Iva;
                    fila.RecargoCupon = calculo.Recargo;
                    fila.TotalCupon = calculo.Total;
                }

                // 1. La rectificativa del curso (la de siempre: CopiarFactura). Al retomar, primero se mira si ya se hizo.
                if (string.IsNullOrWhiteSpace(fila.FacturaRectificativa))
                {
                    RectificativaCursoACupon rectificativa = null;
                    if (retomando)
                    {
                        rectificativa = await pasos.RectificativaYaHecha(d).ConfigureAwait(false);
                        if (rectificativa == null)
                        {
                            int? aMedias = await pasos.PedidoRectificativaAMedias(d).ConfigureAwait(false);
                            if (aMedias.HasValue)
                            {
                                throw ReglasCursoACupon.Conflicto(ReglasCursoACupon.ERROR_A_MEDIAS,
                                    $"De un intento anterior quedó el pedido {aMedias} de la rectificativa de {facturaCurso} sin facturar. " +
                                    "Factúrelo (o bórrelo) y vuelva a pulsar: así no se abona el curso dos veces.");
                            }
                        }
                    }
                    if (rectificativa == null)
                    {
                        rectificativa = await pasos.HacerRectificativa(d, usuarioSp).ConfigureAwait(false);
                    }
                    fila.EmpresaRectificativa = rectificativa.Empresa;
                    fila.PedidoRectificativa = rectificativa.Pedido;
                    fila.FacturaRectificativa = rectificativa.Factura;
                    fila.EstadoLiquidacion = LiquidacionCursoACupon.PENDIENTE;
                    await pasos.Guardar(fila).ConfigureAwait(false);
                }

                // 2. El pedido del cupón en NV (apuntado en la fila en su misma transacción: nunca dos)
                if (fila.PedidoCupon == null)
                {
                    fila.PedidoCupon = await pasos.CrearPedidoCupon(d, cupon, Calculo(fila, cupon), usuarioSp).ConfigureAwait(false);
                    fila.EmpresaFacturaCupon = empresa;
                }

                // 3. Su factura (si ya está facturado, esa)
                if (string.IsNullOrWhiteSpace(fila.FacturaCupon))
                {
                    FacturaCursoCreada factura = await pasos.Facturar(fila.EmpresaFacturaCupon ?? empresa, fila.PedidoCupon.Value, usuarioSp).ConfigureAwait(false);
                    fila.EmpresaFacturaCupon = factura.EmpresaFactura ?? fila.EmpresaFacturaCupon;
                    fila.FacturaCupon = factura.Factura;
                    await pasos.Guardar(fila).ConfigureAwait(false);
                }

                // 4. Las dos, liquidadas entre sí
                if (fila.EstadoLiquidacion != LiquidacionCursoACupon.LIQUIDADA && fila.EstadoLiquidacion != LiquidacionCursoACupon.SIN_LIQUIDAR)
                {
                    LiquidacionCursoACuponResultado liquidacion = await pasos.Liquidar(d, fila, usuarioSp).ConfigureAwait(false);
                    fila.EstadoLiquidacion = liquidacion.Estado;
                    fila.NumOrdenRectificativa = liquidacion.NumOrdenRectificativa;
                    fila.NumOrdenFacturaCupon = liquidacion.NumOrdenFacturaCupon;
                    fila.Mensaje = liquidacion.Mensaje;
                    if (liquidacion.Estado == LiquidacionCursoACupon.SIN_LIQUIDAR)
                    {
                        await Avisar(d, fila, "falta liquidar el curso pasado a cupón", liquidacion.Mensaje).ConfigureAwait(false);
                    }
                }

                // 4b. Carlos 02/12/26: el céntimo que queda (100 € al 21 % → 99,99) se regulariza como redondeo, como #824
                if (fila.EstadoLiquidacion == LiquidacionCursoACupon.LIQUIDADA && ReglasCursoACupon.LeerRegularizacion(fila.Mensaje) == null)
                {
                    await RegularizarSinFallar(d, fila, cupon, usuarioSp).ConfigureAwait(false);
                }

                // 5. Hecho, con su rastro (una transacción)
                fila.Estado = EstadosCursoACupon.HECHO;
                await pasos.Terminar(fila, ReglasCursoACupon.RastroAnterior(d), ReglasCursoACupon.RastroNuevo(d, fila, cupon, usuarioAuditoria),
                    usuarioAuditoria).ConfigureAwait(false);
            }
            catch (NestoBusinessException ex) when (ex.Context?.ErrorCode ==ReglasCursoACupon.ERROR_A_MEDIAS)
            {
                fila.Estado = EstadosCursoACupon.ERROR;
                fila.Mensaje = Recortar(ex.Message, 1000);
                await GuardarSinFallar(fila).ConfigureAwait(false);
                throw;
            }
            catch (Exception ex)
            {
                fila.Estado = EstadosCursoACupon.ERROR;
                fila.Intentos++;
                fila.Mensaje = Recortar(ex.Message, 1000);
                await GuardarSinFallar(fila).ConfigureAwait(false);
                ElmahHelper.Log(new Exception($"[Curso a cupón] Inscripción {inscripcionId} (cliente {d.FacturaCurso.Cliente?.Trim()}, factura {facturaCurso}): " +
                    $"ha fallado (intento {fila.Intentos}). Rectificativa {fila.FacturaRectificativa ?? "-"}, pedido del cupón " +
                    $"{fila.PedidoCupon?.ToString() ?? "-"}, factura del cupón {fila.FacturaCupon ?? "-"}. {ex.Message}", ex));
                if (fila.Intentos == 1)
                {
                    await Avisar(d, fila, "error al pasar el curso a cupón", "Ha fallado: " + ex.Message +
                        " Lo hecho se queda hecho; al volver a pulsar se sigue desde ese punto.").ConfigureAwait(false);
                }
                throw new NestoBusinessException($"No se ha podido terminar de pasar el curso a cupón: {ex.Message} Lo hecho se queda " +
                    "hecho; vuelva a pulsar para seguir desde ahí.", new ErrorContext { ErrorCode = ReglasCursoACupon.ERROR_FALLO }, ex);
            }
            finally
            {
                try
                {
                    await pasos.Soltar(inscripcionId).ConfigureAwait(false);
                }
                catch (Exception exSoltar)
                {
                    ElmahHelper.Log(new Exception($"[Curso a cupón] No se ha podido soltar la inscripción {inscripcionId}: {exSoltar.Message}", exSoltar));
                }
            }
            return Resultado(d, fila, cupon, Calculo(fila, cupon), hoy, ensayo: false, yaHecho: false);
        }

        private async Task<PorcentajesIvaCupon> Porcentajes(DatosCursoACupon d)
        {
            string empresa = d.FacturaCurso.Empresa?.Trim();
            string producto = ReglasCupon.ProductoCupon;
            Dictionary<string, ProductoParaCupon> productos = await cupones.LeerProductos(empresa, new[] { producto }).ConfigureAwait(false);
            string ivaProducto = ReglasCupon.Buscar(productos, producto)?.IvaRepercutido;
            if (string.IsNullOrWhiteSpace(ivaProducto))
            {
                return PorcentajesIvaCupon.PorDefecto;
            }
            return await cupones.LeerPorcentajesIva(empresa, d.Ficha?.Iva, ivaProducto).ConfigureAwait(false) ?? PorcentajesIvaCupon.PorDefecto;
        }

        /// <summary>Lo ya apuntado en la fila (lo que se facturó), o con el 21 % si no hay nada.</summary>
        private static CalculoFacturaCupon Calculo(CursoACuponFila fila, CuponLeido cupon)
        {
            decimal senal = RoundingHelper.DosDecimalesRound(cupon?.Importe ?? 0);
            if (fila?.TotalCupon == null)
            {
                return ReglasCursoACupon.FacturaCupon(senal, PorcentajesIvaCupon.PorDefecto);
            }
            decimal baseCupon = fila.BaseCupon ?? 0;
            return new CalculoFacturaCupon
            {
                Senal = senal,
                Base = baseCupon,
                Iva = fila.IvaCupon ?? 0,
                Recargo = fila.RecargoCupon ?? 0,
                Total = fila.TotalCupon.Value,
                PorcentajeIva = baseCupon == 0 ? 0 : Math.Round((fila.IvaCupon ?? 0) * 100M / baseCupon, 0, MidpointRounding.AwayFromZero),
                PorcentajeRecargo = baseCupon == 0 ? 0 : Math.Round((fila.RecargoCupon ?? 0) * 100M / baseCupon, 1, MidpointRounding.AwayFromZero)
            };
        }

        private ResultadoCursoACuponDTO Resultado(DatosCursoACupon d, CursoACuponFila fila, CuponLeido cupon, CalculoFacturaCupon c,
            DateTime hoy, bool ensayo, bool yaHecho)
        {
            FacturaCursoLeida f = d.FacturaCurso;
            decimal senal = c.Senal;
            string estadoLiquidacion = fila?.EstadoLiquidacion ?? LiquidacionCursoACupon.PENDIENTE;
            var resultado = new ResultadoCursoACuponDTO
            {
                InscripcionId = d.Inscripcion?.Id ?? 0,
                Ensayo = ensayo,
                YaHecho = yaHecho,
                Estado = fila?.Estado?.Trim(),
                Evento = d.Evento,
                Cliente = f?.Cliente?.Trim(),
                Contacto = f?.Contacto?.Trim(),
                FacturaCurso = f == null ? null : new DocumentoCursoACuponDTO
                {
                    Empresa = f.Empresa?.Trim(),
                    Pedido = f.Pedido,
                    Numero = f.Numero?.Trim(),
                    Serie = f.Serie?.Trim(),
                    Fecha = f.Fecha,
                    Importe = f.Importe
                },
                Rectificativa = new DocumentoCursoACuponDTO
                {
                    Empresa = fila?.EmpresaRectificativa?.Trim() ?? f?.Empresa?.Trim(),
                    Pedido = fila?.PedidoRectificativa,
                    Numero = fila?.FacturaRectificativa?.Trim(),
                    Serie = Models.Facturas.RegistroSeriesVerifactu.ObtenerSerieRectificativa(f?.Serie) ?? f?.Serie?.Trim(),
                    Importe = -senal
                },
                FacturaCupon = new FacturaCuponCursoACuponDTO
                {
                    Empresa = fila?.EmpresaFacturaCupon?.Trim() ?? f?.Empresa?.Trim(),
                    Pedido = fila?.PedidoCupon,
                    Numero = fila?.FacturaCupon?.Trim(),
                    Serie = Constantes.Series.SERIE_POR_DEFECTO,
                    Producto = ReglasCupon.ProductoCupon,
                    Texto = ReglasCursoACupon.TextoLinea(cupon?.Codigo, f?.Numero),
                    Base = c.Base,
                    PorcentajeIva = c.PorcentajeIva,
                    Iva = c.Iva,
                    PorcentajeRecargo = c.PorcentajeRecargo,
                    Recargo = c.Recargo,
                    Total = c.Total,
                    Importe = c.Total
                },
                Extracto = Extracto(senal, c, estadoLiquidacion, fila),
                Cupon = ReglasCursoACupon.Cupon(cupon, hoy),
                Aviso = ReglasCursoACupon.Aviso(c),
                AvisoFinDeMes = yaHecho ? null : ReglasCursoACupon.AvisoFinDeMes(d.Ficha)
            };
            resultado.Mensaje = yaHecho
                ? $"Ya estaba hecho: rectificativa {fila?.FacturaRectificativa?.Trim()} y factura del cupón {fila?.FacturaCupon?.Trim()}. No se ha repetido nada."
                : ensayo
                    ? $"Ensayo: se abonaría la factura {f?.Numero?.Trim()} del curso ({ReglasCursoACupon.Euros(f?.Importe ?? 0)} €, exenta) con una " +
                      $"rectificativa {resultado.Rectificativa.Serie} y se facturaría el cupón en NV por {ReglasCursoACupon.Euros(c.Base)} € + " +
                      $"{ReglasCursoACupon.Euros(c.Iva)} € de IVA{(c.Recargo != 0 ? " + " + ReglasCursoACupon.Euros(c.Recargo) + " € de recargo" : "")} " +
                      $"= {ReglasCursoACupon.Euros(c.Total)} €." +
                      (resultado.Extracto.TextoRegularizacion != null ? " " + resultado.Extracto.TextoRegularizacion : string.Empty) +
                      (resultado.AvisoFinDeMes != null ? " " + resultado.AvisoFinDeMes : string.Empty) +
                      (resultado.Cupon?.Aviso != null ? " " + resultado.Cupon.Aviso : string.Empty) +
                      " No se ha hecho nada."
                    : $"Hecho: rectificativa {fila?.FacturaRectificativa?.Trim()} y factura del cupón {fila?.FacturaCupon?.Trim()}.";
            return resultado;
        }

        /// <summary>
        /// El céntimo (Carlos 02/12/26). Nunca hace fallar el paso: las dos facturas y la liquidación ya están hechas; si no se puede
        /// regularizar (supera la tolerancia, el efecto no tiene lo esperado o falla el asiento) queda como antes de este cambio
        /// —el céntimo en el extracto— con aviso a Administración, y la fila lo dice en su Mensaje.
        /// </summary>
        private async Task RegularizarSinFallar(DatosCursoACupon d, CursoACuponFila fila, CuponLeido cupon, string usuario)
        {
            decimal senal = RoundingHelper.DosDecimalesRound(cupon?.Importe ?? 0);
            decimal total = fila.TotalCupon ?? senal;
            decimal diferencia = ReglasCursoACupon.QuedaPendiente(senal, total);
            if (diferencia == 0)
            {
                return;
            }
            if (!ReglasCursoACupon.SeRegulariza(senal, total))
            {
                fila.Mensaje = ReglasCursoACupon.TextoRegularizacion(senal, total);
                await Avisar(d, fila, "céntimos sin regularizar del curso pasado a cupón", fila.Mensaje).ConfigureAwait(false);
                return;
            }
            try
            {
                RegularizacionCursoACupon r = await pasos.Regularizar(d, fila, diferencia, usuario).ConfigureAwait(false);
                fila.Mensaje = Recortar(r?.Mensaje, 1000);
                if (r == null || !r.Hecha)
                {
                    await Avisar(d, fila, "falta regularizar el redondeo del curso pasado a cupón", r?.Mensaje).ConfigureAwait(false);
                }
            }
            catch (Exception ex)
            {
                fila.Mensaje = Recortar($"No se ha podido regularizar el redondeo de {ReglasCursoACupon.Euros(Math.Abs(diferencia))} €: {ex.Message} " +
                    "Hágalo a mano.", 1000);
                ElmahHelper.Log(new Exception($"[Curso a cupón] Inscripción {fila.InscripcionId}: no se ha podido regularizar el redondeo " +
                    $"({ReglasCursoACupon.Euros(diferencia)} €) entre {fila.FacturaRectificativa} y {fila.FacturaCupon}. {ex.Message}", ex));
                await Avisar(d, fila, "falta regularizar el redondeo del curso pasado a cupón", fila.Mensaje).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// El extracto (Carlos 02/12/26). Sin liquidar todavía (ensayo o a medias): lo que pasará, con el céntimo regularizado si cabe en
        /// la tolerancia. Liquidada: lo que dice la fila (regularizado o no). Sin liquidar (Administración a mano): sin regularizar.
        /// </summary>
        internal static ExtractoCursoACuponDTO Extracto(decimal senal, CalculoFacturaCupon c, string estadoLiquidacion, CursoACuponFila fila)
        {
            decimal queda = ReglasCursoACupon.QuedaPendiente(senal, c.Total);
            RegularizacionCursoACupon hecha = ReglasCursoACupon.LeerRegularizacion(fila?.Mensaje);
            bool regulariza;
            switch (estadoLiquidacion)
            {
                case LiquidacionCursoACupon.LIQUIDADA:
                    regulariza = hecha != null;
                    break;
                case LiquidacionCursoACupon.SIN_LIQUIDAR:
                    regulariza = false;
                    break;
                default:
                    regulariza = ReglasCursoACupon.SeRegulariza(senal, c.Total);
                    break;
            }
            regulariza = regulariza && queda != 0;
            return new ExtractoCursoACuponDTO
            {
                EstadoLiquidacion = estadoLiquidacion,
                ImporteRectificativa = -senal,
                ImporteFacturaCupon = c.Total,
                QuedaPendiente = regulariza ? 0 : queda,
                Regularizado = regulariza ? Math.Abs(queda) : 0,
                CuentaRegularizacion = regulariza ? ReglasCursoACupon.CuentaRegularizacion(queda) : null,
                AsientoRegularizacion = regulariza ? hecha?.Asiento : null,
                TextoRegularizacion = estadoLiquidacion == LiquidacionCursoACupon.LIQUIDADA && hecha == null && queda != 0
                    ? fila?.Mensaje
                    : estadoLiquidacion == LiquidacionCursoACupon.SIN_LIQUIDAR
                        ? null
                        : ReglasCursoACupon.TextoRegularizacion(senal, c.Total, hecha),
                Texto = ReglasCursoACupon.TextoExtracto(senal, c, estadoLiquidacion, fila?.FacturaRectificativa, fila?.FacturaCupon, regulariza)
            };
        }

        private async Task GuardarSinFallar(CursoACuponFila fila)
        {
            try
            {
                await pasos.Guardar(fila).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"[Curso a cupón] No se ha podido apuntar el estado de la inscripción {fila.InscripcionId}: {ex.Message}", ex));
            }
        }

        private async Task Avisar(DatosCursoACupon d, CursoACuponFila fila, string que, string motivo)
        {
            if (avisador == null)
            {
                return;
            }
            string Html(string t) => WebUtility.HtmlEncode(t ?? string.Empty);
            string cuerpo = "<p>" + Html(motivo) + "</p><ul>" +
                $"<li>Inscripción {d.Inscripcion?.Id}, evento «{Html(d.Evento)}», cliente {Html(d.FacturaCurso?.Cliente?.Trim())}/{Html(d.FacturaCurso?.Contacto?.Trim())}</li>" +
                $"<li>Factura del curso: {Html(fila.FacturaCurso)}; rectificativa: {Html(fila.FacturaRectificativa ?? "sin hacer")}; " +
                $"factura del cupón: {Html(fila.FacturaCupon ?? "sin hacer")} (pedido {fila.PedidoCupon?.ToString() ?? "sin crear"})</li>" +
                "</ul><p style='color:#666'>Pasar el curso a cupón con IVA (02/12/26). El cupón no se toca.</p>";
            await avisador.Avisar($"Curso «{d.Evento}», cliente {d.FacturaCurso?.Cliente?.Trim()}: {que}", cuerpo).ConfigureAwait(false);
        }

        private static string Recortar(string texto, int max) => texto == null ? null : texto.Length > max ? texto.Substring(0, max) : texto;
    }
}
