using NestoAPI.Infraestructure.Exceptions;
using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Entity;
using System.Data.SqlClient;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.PedidosCompra
{
    // Carlos 11/12/26 (pedido 221022 de Santiago: una línea de −20 de un producto con 16 en ALG y el único camino respondió «Se quedaría un
    // stock negativo» sin más): crear SOLO el albarán de un pedido de compra que ya existe, con ensayo y un 409 que dice qué falta.
    // Construido sobre lo que ya había: el albarán lo hace prdCrearAlbaránCmp por SU único punto de llamada (PedidosCompraService.CrearAlbaran,
    // el mismo de CrearAlbaranYFactura y de «Terminar recepción» de Ariadna). Detalle en docs/claude/compras.md.

    /// <summary>Cuerpo de POST api/PedidosCompra/{empresa}/{pedido}/Albaran.</summary>
    public class PeticionAlbaranCompraDTO
    {
        /// <summary>Por defecto true: dice lo que haría (líneas, importes y avisos de stock) sin escribir nada.</summary>
        public bool Ensayo { get; set; } = true;
        /// <summary>Los nº de orden (NºOrden) de las líneas; null o vacío = todas las pendientes de albaranar.</summary>
        public List<int> Lineas { get; set; }
        /// <summary>
        /// Fecha de recepción de corte: entran las líneas con FechaRecepción menor o igual (la @FechaRecepción del procedimiento, como en
        /// CrearAlbaranYFactura). Null = ahora.
        /// </summary>
        public DateTime? Fecha { get; set; }
        /// <summary>Opcional: el nº de albarán o factura del proveedor; se guarda en la cabecera del pedido y el procedimiento lo copia al albarán.</summary>
        public string NumeroDocumentoProv { get; set; }
    }

    public class LineaAlbaranCompraDTO
    {
        public int Id { get; set; }
        public string Producto { get; set; }
        public string Texto { get; set; }
        public string Almacen { get; set; }
        public int Cantidad { get; set; }
        public DateTime? FechaRecepcion { get; set; }
        public decimal BaseImponible { get; set; }
        public decimal Total { get; set; }
    }

    public class LineaAlbaranCompraNoEntraDTO
    {
        public int Id { get; set; }
        public string Producto { get; set; }
        public string Motivo { get; set; }
    }

    /// <summary>Una línea de devolución al proveedor (cantidad negativa) y el stock que hay para sacarla.</summary>
    public class AvisoStockDevolucionDTO
    {
        public int Linea { get; set; }
        public string Producto { get; set; }
        public string Texto { get; set; }
        public string Almacen { get; set; }
        public int Pedido { get; set; }
        /// <summary>La cantidad de la línea (negativa).</summary>
        public int Cantidad { get; set; }
        /// <summary>Stock actual del producto en el almacén (en ALG, empresas 1 y 3 juntas).</summary>
        public int Stock { get; set; }
        /// <summary>Lo que mueve el albarán en ese producto y almacén (todas sus líneas: entradas y devoluciones).</summary>
        public int NetoAlbaran { get; set; }
        public int StockDespues { get; set; }
        /// <summary>Unidades que faltarían (0 si hay suficiente, si el almacén admite negativos o si el producto es ficticio).</summary>
        public int Falta { get; set; }
        public bool AdmiteNegativo { get; set; }
        public bool Ficticio { get; set; }
        public string Mensaje { get; set; }
    }

    public class ResultadoAlbaranCompraDTO
    {
        public bool Ensayo { get; set; }
        public string Empresa { get; set; }
        public int Pedido { get; set; }
        public string Proveedor { get; set; }
        /// <summary>El albarán creado (null en el ensayo).</summary>
        public int? Albaran { get; set; }
        /// <summary>La fecha de recepción de corte que se usa (la de la petición o ahora).</summary>
        public DateTime FechaCorte { get; set; }
        public string NumeroDocumentoProv { get; set; }
        public List<LineaAlbaranCompraDTO> Lineas { get; set; } = new List<LineaAlbaranCompraDTO>();
        /// <summary>Líneas del pedido en curso que no entran (informativo: fecha posterior, sin visto bueno, no pedidas).</summary>
        public List<LineaAlbaranCompraNoEntraDTO> LineasNoEntran { get; set; } = new List<LineaAlbaranCompraNoEntraDTO>();
        /// <summary>Líneas pedidas en <c>Lineas</c> que no se pueden albaranar: con alguna, la real responde 400.</summary>
        public List<LineaAlbaranCompraNoEntraDTO> LineasRechazadas { get; set; } = new List<LineaAlbaranCompraNoEntraDTO>();
        public List<AvisoStockDevolucionDTO> AvisosStock { get; set; } = new List<AvisoStockDevolucionDTO>();
        public decimal BaseImponible { get; set; }
        public decimal Total { get; set; }
        /// <summary>En el ensayo: si la real lo crearía (sin líneas rechazadas ni stock insuficiente).</summary>
        public bool PuedeCrearse { get; set; }
        public string Mensaje { get; set; }
    }

    /// <summary>Una línea del pedido tal como está (todas). Clase con setters: se materializa con SqlQuery.</summary>
    public class LineaPedidoCompraAlbaran
    {
        public int Id { get; set; }
        public string Producto { get; set; }
        public string Texto { get; set; }
        public string Almacen { get; set; }
        public string TipoLinea { get; set; }
        public int Cantidad { get; set; }
        public short Estado { get; set; }
        public bool VistoBueno { get; set; }
        public DateTime? FechaRecepcion { get; set; }
        public decimal BaseImponible { get; set; }
        public decimal Total { get; set; }
        public int? Albaran { get; set; }
    }

    public class CabeceraPedidoCompraAlbaran
    {
        public int Pedido { get; set; }
        public string Proveedor { get; set; }
        public string NumeroDocumentoProv { get; set; }
    }

    public class StockAlmacenProducto
    {
        public string Almacen { get; set; }
        public string Producto { get; set; }
        public int Stock { get; set; }
        public bool AdmiteNegativo { get; set; }
        public bool Ficticio { get; set; }
    }

    /// <summary>
    /// LA REGLA (pura) del albarán de un pedido de compra existente.
    /// <list type="bullet">
    /// <item>Pendiente de albaranar = lo que coge prdCrearAlbaránCmp: Estado 1, VistoBueno y FechaRecepción ≤ el corte. Sin líneas pedidas,
    /// todas las pendientes; con líneas pedidas, solo esas, y la que no sea pendiente se rechaza con su motivo.</item>
    /// <item>Avisos de stock: cada línea de producto (TipoLínea 1) con cantidad negativa (devolución al proveedor). El stock es el del producto
    /// en su almacén (en ALG, empresas 1 y 3 juntas: la 3 vende del mismo stock) y lo que falta se calcula con el NETO del albarán en ese
    /// producto y almacén (una entrada del mismo albarán compensa). Almacén que admite negativos o producto ficticio: nunca falta.</item>
    /// </list>
    /// </summary>
    public static class ReglaAlbaranCompra
    {
        public const string CODIGO_PEDIDO_NO_EXISTE = "PEDIDO_COMPRA_NO_EXISTE";
        public const string CODIGO_SIN_LINEAS = "PEDIDO_SIN_LINEAS_PENDIENTES";
        public const string CODIGO_STOCK = "STOCK_INSUFICIENTE_DEVOLUCION";
        public const string CODIGO_LINEAS_RECHAZADAS = "LINEAS_NO_ALBARANABLES";
        public const string CODIGO_PETICION = "PETICION_ALBARAN_COMPRA_INVALIDA";
        public const int LONGITUD_DOCUMENTO_PROV = 50;
        public const string TIPO_LINEA_PRODUCTO = "1";
        public const short ESTADO_EN_CURSO = 1;

        public const string NO_EXISTE_EN_EL_PEDIDO = "No existe esa línea en el pedido.";
        public const string SIN_VISTO_BUENO = "No tiene el visto bueno.";
        public const string SIN_FECHA = "No tiene fecha de recepción.";
        public const string NO_PEDIDA = "No se ha pedido: se queda pendiente.";

        private static readonly CultureInfo es = new CultureInfo("es-ES");

        public static string Dia(DateTime fecha) => fecha.ToString("dd/MM/yyyy", es);

        /// <summary>El error de la petición (para un 400, de usted) o null.</summary>
        public static string Validar(PeticionAlbaranCompraDTO peticion)
        {
            if (peticion == null)
            {
                return null; // sin cuerpo = ensayo de todas las pendientes
            }
            if (peticion.Lineas != null && peticion.Lineas.Any(l => l <= 0))
            {
                return "Los números de orden de las líneas tienen que ser positivos.";
            }
            if (!string.IsNullOrWhiteSpace(peticion.NumeroDocumentoProv) && peticion.NumeroDocumentoProv.Trim().Length > LONGITUD_DOCUMENTO_PROV)
            {
                return $"El número de documento del proveedor es demasiado largo: como mucho {LONGITUD_DOCUMENTO_PROV} caracteres.";
            }
            return null;
        }

        /// <summary>Por qué una línea no es pendiente de albaranar con ese corte, o null si lo es.</summary>
        public static string MotivoNoPendiente(LineaPedidoCompraAlbaran linea, DateTime corte)
        {
            if (linea.Estado != ESTADO_EN_CURSO)
            {
                if (linea.Estado >= 2 && linea.Albaran.HasValue)
                {
                    return $"Ya está albaranada (albarán {linea.Albaran}).";
                }
                return $"No está en curso (estado {linea.Estado}).";
            }
            if (!linea.VistoBueno)
            {
                return SIN_VISTO_BUENO;
            }
            if (!linea.FechaRecepcion.HasValue)
            {
                return SIN_FECHA;
            }
            if (linea.FechaRecepcion.Value > corte)
            {
                return $"Su fecha de recepción ({Dia(linea.FechaRecepcion.Value)}) es posterior a la de corte ({Dia(corte)}): indique la fecha.";
            }
            return null;
        }

        public class Seleccion
        {
            public List<LineaPedidoCompraAlbaran> Entran { get; } = new List<LineaPedidoCompraAlbaran>();
            /// <summary>Las pendientes que no se han pedido: se apartan (VistoBueno) mientras corre el procedimiento.</summary>
            public List<LineaPedidoCompraAlbaran> Apartadas { get; } = new List<LineaPedidoCompraAlbaran>();
            public List<LineaAlbaranCompraNoEntraDTO> NoEntran { get; } = new List<LineaAlbaranCompraNoEntraDTO>();
            public List<LineaAlbaranCompraNoEntraDTO> Rechazadas { get; } = new List<LineaAlbaranCompraNoEntraDTO>();
        }

        /// <summary>Qué entra en el albarán, qué se aparta, qué no entra (informativo) y qué se rechaza. PURA.</summary>
        public static Seleccion Seleccionar(IEnumerable<LineaPedidoCompraAlbaran> lineasDelPedido, IEnumerable<int> pedidas, DateTime corte)
        {
            List<LineaPedidoCompraAlbaran> todas = (lineasDelPedido ?? Enumerable.Empty<LineaPedidoCompraAlbaran>()).Where(l => l != null).ToList();
            List<int> ids = pedidas?.Distinct().ToList() ?? new List<int>();
            var s = new Seleccion();
            if (!ids.Any())
            {
                foreach (LineaPedidoCompraAlbaran l in todas)
                {
                    string motivo = MotivoNoPendiente(l, corte);
                    if (motivo == null)
                    {
                        s.Entran.Add(l);
                    }
                    else if (l.Estado == ESTADO_EN_CURSO)
                    {
                        s.NoEntran.Add(NoEntra(l, motivo));
                    }
                }
                return s;
            }

            foreach (int id in ids)
            {
                LineaPedidoCompraAlbaran l = todas.FirstOrDefault(x => x.Id == id);
                if (l == null)
                {
                    s.Rechazadas.Add(new LineaAlbaranCompraNoEntraDTO { Id = id, Motivo = NO_EXISTE_EN_EL_PEDIDO });
                    continue;
                }
                string motivo = MotivoNoPendiente(l, corte);
                if (motivo == null)
                {
                    s.Entran.Add(l);
                }
                else
                {
                    s.Rechazadas.Add(NoEntra(l, motivo));
                }
            }
            foreach (LineaPedidoCompraAlbaran l in todas.Where(x => !ids.Contains(x.Id) && x.Estado == ESTADO_EN_CURSO))
            {
                if (MotivoNoPendiente(l, corte) == null)
                {
                    s.Apartadas.Add(l);
                    s.NoEntran.Add(NoEntra(l, NO_PEDIDA));
                }
                else
                {
                    s.NoEntran.Add(NoEntra(l, MotivoNoPendiente(l, corte)));
                }
            }
            return s;
        }

        private static LineaAlbaranCompraNoEntraDTO NoEntra(LineaPedidoCompraAlbaran l, string motivo)
            => new LineaAlbaranCompraNoEntraDTO { Id = l.Id, Producto = l.Producto?.Trim(), Motivo = motivo };

        public static bool EsDeProducto(LineaPedidoCompraAlbaran l)
            => l.TipoLinea?.Trim() == TIPO_LINEA_PRODUCTO && !string.IsNullOrWhiteSpace(l.Producto);

        /// <summary>Los (almacén, producto) cuyo stock hay que leer: los de las devoluciones que entran.</summary>
        public static List<(string Almacen, string Producto)> ParesConDevolucion(IEnumerable<LineaPedidoCompraAlbaran> entran)
            => (entran ?? Enumerable.Empty<LineaPedidoCompraAlbaran>())
                .Where(l => EsDeProducto(l) && l.Cantidad < 0)
                .Select(l => (Clave(l.Almacen), Clave(l.Producto)))
                .Distinct()
                .ToList();

        /// <summary>Empresa 3 junto a la del pedido cuando el almacén es ALG (el stock físico de Algete es el de las dos).</summary>
        public static bool SumaEmpresaEspejo(string almacen)
            => Clave(almacen) == Constantes.Almacenes.ALGETE;

        /// <summary>Un aviso por cada línea de devolución que entra. PURA.</summary>
        public static List<AvisoStockDevolucionDTO> AvisosStock(int pedido, IEnumerable<LineaPedidoCompraAlbaran> entran, IEnumerable<StockAlmacenProducto> stocks)
        {
            List<LineaPedidoCompraAlbaran> lineas = (entran ?? Enumerable.Empty<LineaPedidoCompraAlbaran>()).Where(EsDeProducto).ToList();
            Dictionary<(string, string), StockAlmacenProducto> porClave = (stocks ?? Enumerable.Empty<StockAlmacenProducto>())
                .GroupBy(s => (Clave(s.Almacen), Clave(s.Producto)))
                .ToDictionary(g => g.Key, g => g.First());
            var avisos = new List<AvisoStockDevolucionDTO>();
            foreach (LineaPedidoCompraAlbaran l in lineas.Where(x => x.Cantidad < 0))
            {
                (string, string) clave = (Clave(l.Almacen), Clave(l.Producto));
                int neto = lineas.Where(x => (Clave(x.Almacen), Clave(x.Producto)).Equals(clave)).Sum(x => x.Cantidad);
                porClave.TryGetValue(clave, out StockAlmacenProducto stock);
                int actual = stock?.Stock ?? 0;
                bool admite = stock?.AdmiteNegativo == true;
                bool ficticio = stock?.Ficticio == true;
                int despues = actual + neto;
                int falta = admite || ficticio ? 0 : Math.Max(0, -despues);
                avisos.Add(new AvisoStockDevolucionDTO
                {
                    Linea = l.Id,
                    Producto = clave.Item2,
                    Texto = l.Texto?.Trim(),
                    Almacen = clave.Item1,
                    Pedido = pedido,
                    Cantidad = l.Cantidad,
                    Stock = actual,
                    NetoAlbaran = neto,
                    StockDespues = despues,
                    Falta = falta,
                    AdmiteNegativo = admite,
                    Ficticio = ficticio,
                    Mensaje = MensajeAviso(clave.Item2, clave.Item1, actual, -l.Cantidad, falta, admite, ficticio)
                });
            }
            return avisos;
        }

        private static string MensajeAviso(string producto, string almacen, int stock, int devolver, int falta, bool admite, bool ficticio)
        {
            if (ficticio)
            {
                return $"El producto {producto} es ficticio: no lleva stock.";
            }
            if (admite)
            {
                return $"El almacén {almacen} admite stock negativo: se devuelven {devolver} ud. del {producto} (hay {stock}).";
            }
            if (falta > 0)
            {
                return $"Del {producto} hay {stock} ud. en {almacen} y se devuelven {devolver}: faltan {falta}.";
            }
            return $"Del {producto} hay {stock} ud. en {almacen}: llega para devolver {devolver}.";
        }

        public static string MensajeStockInsuficiente(int pedido, IEnumerable<AvisoStockDevolucionDTO> conFalta)
        {
            List<AvisoStockDevolucionDTO> lista = conFalta.ToList();
            string detalle = string.Join("; ", lista.Select(a => $"{a.Producto} en {a.Almacen}: hay {a.Stock}, faltan {a.Falta}"));
            return $"No se puede crear el albarán del pedido {pedido}: no hay stock para devolver al proveedor ({detalle}). " +
                   "Revise el stock o quite esas líneas del albarán. No se ha creado nada.";
        }

        public static string Clave(string valor) => valor?.Trim().ToUpperInvariant() ?? string.Empty;

        /// <summary>¿El error del procedimiento es el «Se quedaría un stock negativo» de prdComprobarStockNegativo? (red de seguridad)</summary>
        public static bool EsStockNegativoDelProcedimiento(Exception ex)
        {
            for (Exception e = ex; e != null; e = e.InnerException)
            {
                if (e.Message != null && e.Message.IndexOf("stock negativo", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return true;
                }
            }
            return false;
        }

        public static NestoBusinessException Error(HttpStatusCode estado, string codigo, string mensaje, string empresa, int pedido)
            => new NestoBusinessException(mensaje, new ErrorContext { ErrorCode = codigo, Empresa = empresa, Pedido = pedido }) { StatusCode = estado };
    }

    /// <summary>El acceso a la BD del albarán de compra (el ensayo lee sin bloquear; la real, dentro de la unidad de trabajo, bloqueando).</summary>
    public interface IRepositorioAlbaranCompra
    {
        Task<CabeceraPedidoCompraAlbaran> LeerPedido(string empresa, int pedido);
        Task<List<LineaPedidoCompraAlbaran>> LeerLineas(string empresa, int pedido, bool bloqueando);
        Task<List<StockAlmacenProducto>> LeerStocks(string empresa, IReadOnlyCollection<(string Almacen, string Producto)> pares, bool bloqueando);
        /// <summary>«Todo o nada» (UnidadDeTrabajo.TodoONadaAsync) con su postcondición.</summary>
        Task<T> TodoONada<T>(string operacion, Func<Task<T>> cuerpo, Func<Task<string>> postcondicion);
        Task FijarNumeroDocumentoProv(string empresa, int pedido, string numeroDocumentoProv);
        /// <summary>VistoBueno = 0 en esas líneas (en curso y con visto bueno); lanza si no cambian todas.</summary>
        Task Apartar(string empresa, int pedido, IReadOnlyCollection<int> lineas);
        /// <summary>VistoBueno = 1 en esas líneas (las apartadas); lanza si no cambian todas.</summary>
        Task Restaurar(string empresa, int pedido, IReadOnlyCollection<int> lineas);
        /// <summary>prdCrearAlbaránCmp por su único punto de llamada (<see cref="IPedidosCompraService.CrearAlbaran"/>).</summary>
        Task<int> CrearAlbaran(string empresa, int pedido, string usuario, DateTime corte);
        /// <summary>El motivo si algo no ha quedado como debe (null si todo bien).</summary>
        Task<string> Comprobar(string empresa, int pedido, int albaran, IReadOnlyCollection<int> entran, IReadOnlyCollection<int> apartadas);
    }

    public class ServicioAlbaranCompra
    {
        private readonly IRepositorioAlbaranCompra repositorio;
        private readonly Func<DateTime> ahora;

        public ServicioAlbaranCompra(IRepositorioAlbaranCompra repositorio, Func<DateTime> ahora = null)
        {
            this.repositorio = repositorio ?? throw new ArgumentNullException(nameof(repositorio));
            this.ahora = ahora ?? (() => DateTime.Now);
        }

        public async Task<ResultadoAlbaranCompraDTO> Crear(string empresa, int pedido, PeticionAlbaranCompraDTO peticion, string usuario)
        {
            empresa = string.IsNullOrWhiteSpace(empresa) ? Constantes.Empresas.EMPRESA_POR_DEFECTO : empresa.Trim();
            peticion = peticion ?? new PeticionAlbaranCompraDTO();
            string error = ReglaAlbaranCompra.Validar(peticion);
            if (error != null)
            {
                throw ReglaAlbaranCompra.Error(HttpStatusCode.BadRequest, ReglaAlbaranCompra.CODIGO_PETICION, error, empresa, pedido);
            }
            CabeceraPedidoCompraAlbaran cabecera = await repositorio.LeerPedido(empresa, pedido).ConfigureAwait(false);
            if (cabecera == null)
            {
                throw ReglaAlbaranCompra.Error(HttpStatusCode.NotFound, ReglaAlbaranCompra.CODIGO_PEDIDO_NO_EXISTE,
                    $"No existe el pedido de compra {pedido} en la empresa {empresa}.", empresa, pedido);
            }
            DateTime corte = peticion.Fecha ?? ahora();
            string documento = string.IsNullOrWhiteSpace(peticion.NumeroDocumentoProv) ? null : peticion.NumeroDocumentoProv.Trim();

            // Primero sin bloquear: el ensayo es esto, y la real no abre transacción (ni llena ELMAH) para un 409 que ya se ve
            ResultadoAlbaranCompraDTO resultado = (await Calcular(empresa, pedido, cabecera, peticion.Lineas, corte, documento, bloqueando: false)
                .ConfigureAwait(false)).Resultado;
            resultado.Ensayo = peticion.Ensayo;
            if (peticion.Ensayo)
            {
                resultado.Mensaje = resultado.PuedeCrearse
                    ? $"Se crearía el albarán con {resultado.Lineas.Count} línea(s) por {resultado.BaseImponible:N2} € de base imponible."
                    : "No se podría crear el albarán: revise las líneas rechazadas o el stock.";
                return resultado;
            }
            LanzarSiNoPuede(empresa, pedido, resultado);

            // Lo que comprueba la postcondición (lo fija el cuerpo)
            int albaranCreado = 0;
            List<int> entran = new List<int>();
            List<int> apartadas = new List<int>();
            try
            {
                return await repositorio.TodoONada($"Albarán del pedido de compra {pedido}", async () =>
                {
                    // Otra vez, ya bloqueando: lo que decide es lo que hay dentro de la transacción
                    (ResultadoAlbaranCompraDTO dentro, ReglaAlbaranCompra.Seleccion seleccion) =
                        await Calcular(empresa, pedido, cabecera, peticion.Lineas, corte, documento, bloqueando: true).ConfigureAwait(false);
                    LanzarSiNoPuede(empresa, pedido, dentro);
                    entran = seleccion.Entran.Select(l => l.Id).ToList();
                    apartadas = seleccion.Apartadas.Select(l => l.Id).ToList();
                    if (documento != null)
                    {
                        await repositorio.FijarNumeroDocumentoProv(empresa, pedido, documento).ConfigureAwait(false);
                    }
                    if (apartadas.Any())
                    {
                        await repositorio.Apartar(empresa, pedido, apartadas).ConfigureAwait(false);
                    }
                    int albaran = await repositorio.CrearAlbaran(empresa, pedido, usuario, corte).ConfigureAwait(false);
                    if (albaran <= 0)
                    {
                        throw new InvalidOperationException($"El procedimiento no ha creado el albarán del pedido de compra {pedido} (resultado {albaran}).");
                    }
                    if (apartadas.Any())
                    {
                        await repositorio.Restaurar(empresa, pedido, apartadas).ConfigureAwait(false);
                    }
                    dentro.Ensayo = false;
                    dentro.Albaran = albaran;
                    dentro.Mensaje = $"Creado el albarán {albaran} del pedido de compra {pedido} con {dentro.Lineas.Count} línea(s).";
                    albaranCreado = albaran;
                    return dentro;
                }, () => repositorio.Comprobar(empresa, pedido, albaranCreado, entran, apartadas)).ConfigureAwait(false);
            }
            catch (Exception ex) when (!(ex is NestoBusinessException) && ReglaAlbaranCompra.EsStockNegativoDelProcedimiento(ex))
            {
                // Red de seguridad: el procedimiento ve un negativo que la regla no ha visto (otro movimiento a la vez, otra forma de contar)
                var nb = ReglaAlbaranCompra.Error(HttpStatusCode.Conflict, ReglaAlbaranCompra.CODIGO_STOCK,
                    $"No se puede crear el albarán del pedido {pedido}: el procedimiento dice que se quedaría un stock negativo. " +
                    "Revise el stock de las devoluciones. No se ha creado nada.", empresa, pedido);
                nb.Context.WithData("lineas", resultado.AvisosStock);
                throw nb;
            }
        }

        private async Task<(ResultadoAlbaranCompraDTO Resultado, ReglaAlbaranCompra.Seleccion Seleccion)> Calcular(string empresa, int pedido, CabeceraPedidoCompraAlbaran cabecera, List<int> pedidas,
            DateTime corte, string documento, bool bloqueando)
        {
            List<LineaPedidoCompraAlbaran> lineas = await repositorio.LeerLineas(empresa, pedido, bloqueando).ConfigureAwait(false);
            ReglaAlbaranCompra.Seleccion seleccion = ReglaAlbaranCompra.Seleccionar(lineas, pedidas, corte);
            var resultado = new ResultadoAlbaranCompraDTO
            {
                Empresa = empresa,
                Pedido = pedido,
                Proveedor = cabecera.Proveedor?.Trim(),
                FechaCorte = corte,
                NumeroDocumentoProv = documento ?? cabecera.NumeroDocumentoProv?.Trim(),
                Lineas = seleccion.Entran.Select(l => new LineaAlbaranCompraDTO
                {
                    Id = l.Id,
                    Producto = l.Producto?.Trim(),
                    Texto = l.Texto?.Trim(),
                    Almacen = l.Almacen?.Trim(),
                    Cantidad = l.Cantidad,
                    FechaRecepcion = l.FechaRecepcion,
                    BaseImponible = l.BaseImponible,
                    Total = l.Total
                }).ToList(),
                LineasNoEntran = seleccion.NoEntran,
                LineasRechazadas = seleccion.Rechazadas,
                BaseImponible = seleccion.Entran.Sum(l => l.BaseImponible),
                Total = seleccion.Entran.Sum(l => l.Total)
            };
            if (!seleccion.Entran.Any() && !seleccion.Rechazadas.Any())
            {
                throw ReglaAlbaranCompra.Error(HttpStatusCode.Conflict, ReglaAlbaranCompra.CODIGO_SIN_LINEAS,
                    $"El pedido de compra {pedido} no tiene líneas pendientes de albaranar (en curso, con visto bueno y con fecha de recepción hasta el {ReglaAlbaranCompra.Dia(corte)}).",
                    empresa, pedido);
            }
            List<(string Almacen, string Producto)> pares = ReglaAlbaranCompra.ParesConDevolucion(seleccion.Entran);
            if (pares.Any())
            {
                List<StockAlmacenProducto> stocks = await repositorio.LeerStocks(empresa, pares, bloqueando).ConfigureAwait(false);
                resultado.AvisosStock = ReglaAlbaranCompra.AvisosStock(pedido, seleccion.Entran, stocks);
            }
            resultado.PuedeCrearse = seleccion.Entran.Any() && !seleccion.Rechazadas.Any() && resultado.AvisosStock.All(a => a.Falta == 0);
            return (resultado, seleccion);
        }

        private static void LanzarSiNoPuede(string empresa, int pedido, ResultadoAlbaranCompraDTO r)
        {
            if (r.LineasRechazadas.Any())
            {
                var ex = ReglaAlbaranCompra.Error(HttpStatusCode.BadRequest, ReglaAlbaranCompra.CODIGO_LINEAS_RECHAZADAS,
                    "Hay líneas que no se pueden albaranar: " + string.Join("; ", r.LineasRechazadas.Select(l => $"{l.Id}: {l.Motivo}")) +
                    " No se ha creado nada.", empresa, pedido);
                ex.Context.WithData("lineas", r.LineasRechazadas);
                throw ex;
            }
            List<AvisoStockDevolucionDTO> conFalta = r.AvisosStock.Where(a => a.Falta > 0).ToList();
            if (conFalta.Any())
            {
                var ex = ReglaAlbaranCompra.Error(HttpStatusCode.Conflict, ReglaAlbaranCompra.CODIGO_STOCK,
                    ReglaAlbaranCompra.MensajeStockInsuficiente(pedido, conFalta), empresa, pedido);
                ex.Context.WithData("lineas", conFalta);
                throw ex;
            }
        }
    }

    /// <summary>La BD de verdad. SQL directo (como RecepcionCompras); el albarán, por <see cref="IPedidosCompraService.CrearAlbaran"/>.</summary>
    public class RepositorioAlbaranCompraSql : IRepositorioAlbaranCompra
    {
        private readonly NVEntities db;
        private readonly IPedidosCompraService pedidosCompra;

        internal RepositorioAlbaranCompraSql(NVEntities db, IPedidosCompraService pedidosCompra)
        {
            this.db = db ?? throw new ArgumentNullException(nameof(db));
            this.pedidosCompra = pedidosCompra ?? throw new ArgumentNullException(nameof(pedidosCompra));
        }

        internal const string SQL_PEDIDO = @"
SELECT c.[Número] AS Pedido, RTRIM(c.[NºProveedor]) AS Proveedor, RTRIM(c.[NºDocumentoProv]) AS NumeroDocumentoProv
FROM CabPedidoCmp c WHERE c.Empresa = @p0 AND c.[Número] = @p1";

        internal const string SQL_LINEAS = @"
SELECT l.[NºOrden] AS Id, RTRIM(l.Producto) AS Producto, RTRIM(l.Texto) AS Texto, RTRIM(l.[Almacén]) AS Almacen, RTRIM(l.[TipoLínea]) AS TipoLinea,
       CAST(ISNULL(l.Cantidad, 0) AS int) AS Cantidad, l.Estado AS Estado, l.VistoBueno AS VistoBueno, l.[FechaRecepción] AS FechaRecepcion,
       CAST(l.BaseImponible AS decimal(19, 4)) AS BaseImponible, CAST(l.Total AS decimal(19, 4)) AS Total, l.[NºAlbarán] AS Albaran
FROM LinPedidoCmp l{BLOQUEO}
WHERE l.Empresa = @p0 AND l.[Número] = @p1
ORDER BY l.[NºOrden]";

        // Una consulta para todos los pares; en ALG suma también la empresa espejo (la 3 vende del mismo stock físico)
        internal const string SQL_STOCKS = @"
SELECT v.Almacen AS Almacen, v.Producto AS Producto,
       CAST(ISNULL((SELECT SUM(e.Cantidad) FROM ExtractoProducto e{BLOQUEO}
                    WHERE e.[Número] = v.Producto AND e.[Almacén] = v.Almacen
                      AND (e.Empresa = @p0 OR (v.ConEspejo = 1 AND e.Empresa = @p1))), 0) AS int) AS Stock,
       CAST(CASE WHEN EXISTS (SELECT 1 FROM Almacenes a WHERE a.Empresa = @p0 AND a.[Número] = v.Almacen AND ISNULL(a.PermitirNegativo, 0) <> 0)
                 THEN 1 ELSE 0 END AS bit) AS AdmiteNegativo,
       CAST(ISNULL((SELECT TOP 1 p.Ficticio FROM Productos p WHERE p.Empresa = @p0 AND p.[Número] = v.Producto), 0) AS bit) AS Ficticio
FROM (VALUES {VALORES}) v(Almacen, Producto, ConEspejo)";

        internal const string SQL_DOCUMENTO = @"UPDATE CabPedidoCmp SET [NºDocumentoProv] = @p2 WHERE Empresa = @p0 AND [Número] = @p1";

        internal const string SQL_APARTAR = @"
UPDATE LinPedidoCmp SET VistoBueno = 0
WHERE Empresa = @p0 AND [Número] = @p1 AND Estado = 1 AND VistoBueno = 1 AND [NºOrden] IN ({LISTA})";

        internal const string SQL_RESTAURAR = @"
UPDATE LinPedidoCmp SET VistoBueno = 1
WHERE Empresa = @p0 AND [Número] = @p1 AND Estado = 1 AND VistoBueno = 0 AND [NºOrden] IN ({LISTA})";

        internal const string SQL_COMPROBAR = @"
SELECT
  (SELECT COUNT(*) FROM LinPedidoCmp WHERE Empresa = @p0 AND [Número] = @p1 AND [NºOrden] IN ({ENTRAN})
     AND NOT (Estado = 2 AND [NºAlbarán] = @p2)) AS EntranMal,
  (SELECT COUNT(*) FROM LinPedidoCmp WHERE Empresa = @p0 AND [Número] = @p1 AND [NºOrden] IN ({APARTADAS})
     AND NOT (Estado = 1 AND VistoBueno = 1)) AS ApartadasMal";

        public Task<CabeceraPedidoCompraAlbaran> LeerPedido(string empresa, int pedido)
            => db.Database.SqlQuery<CabeceraPedidoCompraAlbaran>(SQL_PEDIDO, Char("@p0", empresa, 3), Int("@p1", pedido)).FirstOrDefaultAsync();

        public Task<List<LineaPedidoCompraAlbaran>> LeerLineas(string empresa, int pedido, bool bloqueando)
            => db.Database.SqlQuery<LineaPedidoCompraAlbaran>(SQL_LINEAS.Replace("{BLOQUEO}", bloqueando ? " WITH (UPDLOCK, ROWLOCK)" : string.Empty),
                Char("@p0", empresa, 3), Int("@p1", pedido)).ToListAsync();

        public Task<List<StockAlmacenProducto>> LeerStocks(string empresa, IReadOnlyCollection<(string Almacen, string Producto)> pares, bool bloqueando)
        {
            var parametros = new List<SqlParameter>
            {
                Char("@p0", empresa, 3),
                Char("@p1", Constantes.Empresas.EMPRESA_ESPEJO_POR_DEFECTO, 3)
            };
            var valores = new StringBuilder();
            int i = 0;
            foreach ((string almacen, string producto) in pares)
            {
                _ = valores.Append(i == 0 ? string.Empty : ", ").Append($"(@a{i}, @q{i}, {(ReglaAlbaranCompra.SumaEmpresaEspejo(almacen) ? 1 : 0)})");
                parametros.Add(Char($"@a{i}", almacen, 3));
                parametros.Add(Char($"@q{i}", producto, 15));
                i++;
            }
            string sql = SQL_STOCKS.Replace("{VALORES}", valores.ToString())
                .Replace("{BLOQUEO}", bloqueando ? " WITH (UPDLOCK, HOLDLOCK)" : string.Empty);
            return db.Database.SqlQuery<StockAlmacenProducto>(sql, parametros.ToArray()).ToListAsync();
        }

        public Task<T> TodoONada<T>(string operacion, Func<Task<T>> cuerpo, Func<Task<string>> postcondicion)
            => UnidadDeTrabajo.TodoONadaAsync(db, operacion, _ => cuerpo(), postcondicion);

        public async Task FijarNumeroDocumentoProv(string empresa, int pedido, string numeroDocumentoProv)
        {
            int filas = await db.Database.ExecuteSqlCommandAsync(SQL_DOCUMENTO, Char("@p0", empresa, 3), Int("@p1", pedido),
                new SqlParameter("@p2", SqlDbType.VarChar, ReglaAlbaranCompra.LONGITUD_DOCUMENTO_PROV) { Value = numeroDocumentoProv })
                .ConfigureAwait(false);
            if (filas != 1)
            {
                throw new InvalidOperationException($"No se ha podido guardar el documento del proveedor en el pedido {pedido}.");
            }
        }

        public Task Apartar(string empresa, int pedido, IReadOnlyCollection<int> lineas) => Cambiar(SQL_APARTAR, "apartar", empresa, pedido, lineas);

        public Task Restaurar(string empresa, int pedido, IReadOnlyCollection<int> lineas) => Cambiar(SQL_RESTAURAR, "devolver el visto bueno a", empresa, pedido, lineas);

        private async Task Cambiar(string sql, string que, string empresa, int pedido, IReadOnlyCollection<int> lineas)
        {
            int filas = await db.Database.ExecuteSqlCommandAsync(sql.Replace("{LISTA}", Lista(lineas)), Char("@p0", empresa, 3), Int("@p1", pedido))
                .ConfigureAwait(false);
            if (filas != lineas.Count)
            {
                throw new InvalidOperationException($"No se ha podido {que} las líneas {Lista(lineas)} del pedido {pedido}: han cambiado mientras tanto.");
            }
        }

        public Task<int> CrearAlbaran(string empresa, int pedido, string usuario, DateTime corte)
            => pedidosCompra.CrearAlbaran(pedido, db, UsuarioAuditoriaHelper.ParaAuditoria(usuario), corte, empresa);

        public async Task<string> Comprobar(string empresa, int pedido, int albaran, IReadOnlyCollection<int> entran, IReadOnlyCollection<int> apartadas)
        {
            string sql = SQL_COMPROBAR.Replace("{ENTRAN}", Lista(entran)).Replace("{APARTADAS}", Lista(apartadas));
            Comprobacion c = await db.Database.SqlQuery<Comprobacion>(sql, Char("@p0", empresa, 3), Int("@p1", pedido), Int("@p2", albaran))
                .FirstOrDefaultAsync().ConfigureAwait(false);
            if (c == null)
            {
                return "no se ha podido comprobar cómo han quedado las líneas.";
            }
            if (c.EntranMal > 0)
            {
                return $"{c.EntranMal} línea(s) del albarán {albaran} no han quedado albaranadas en él.";
            }
            if (c.ApartadasMal > 0)
            {
                return $"{c.ApartadasMal} línea(s) que no entraban no han quedado como estaban.";
            }
            return null;
        }

        private class Comprobacion
        {
            public int EntranMal { get; set; }
            public int ApartadasMal { get; set; }
        }

        /// <summary>Lista de enteros para IN (solo enteros: sin inyección posible). Vacía = una que nunca existe.</summary>
        internal static string Lista(IEnumerable<int> ids)
        {
            List<int> lista = (ids ?? Enumerable.Empty<int>()).Distinct().ToList();
            return lista.Any() ? string.Join(",", lista) : "-1";
        }

        private static SqlParameter Char(string nombre, string valor, int longitud)
            => new SqlParameter(nombre, SqlDbType.Char, longitud) { Value = (object)valor?.Trim() ?? DBNull.Value };

        private static SqlParameter Int(string nombre, int valor) => new SqlParameter(nombre, SqlDbType.Int) { Value = valor };
    }
}
