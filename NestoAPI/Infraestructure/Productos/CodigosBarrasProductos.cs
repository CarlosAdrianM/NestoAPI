using NestoAPI.Infrastructure;
using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Data.Entity;
using System.Data.SqlClient;
using System.Linq;
using System.Security.Principal;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.Productos
{
    /// <summary>NestoAPI#605: un código de barras de un producto, tal como lo devuelve la API.</summary>
    public class CodigoBarrasProductoDTO
    {
        public int Id { get; set; }
        public string Codigo { get; set; }
        /// <summary>Unidades que vale una lectura: 1 = unidad; 100 = caja de 100.</summary>
        public int Cantidad { get; set; }
        public string Proveedor { get; set; }
        public bool Principal { get; set; }
        /// <summary>Ficha | Almacen | Proveedor.</summary>
        public string Origen { get; set; }
        public string Usuario { get; set; }
        public DateTime Fecha { get; set; }
        public bool Activo { get; set; }
    }

    /// <summary>NestoAPI#605: lo que se manda para añadir un código a un producto.</summary>
    public class NuevoCodigoBarrasDTO
    {
        public string Empresa { get; set; }
        public string Codigo { get; set; }
        /// <summary>Sin él (o 0), 1.</summary>
        public int? Cantidad { get; set; }
        public string Proveedor { get; set; }
        public bool Principal { get; set; }
        /// <summary>Ficha | Almacen | Proveedor. Ariadna manda Almacen. Sin él, Ficha.</summary>
        public string Origen { get; set; }
        /// <summary>True para añadirlo aunque ya esté activo en otro producto (caso guantes).</summary>
        public bool PermitirCompartido { get; set; }
        /// <summary>
        /// Sugerencia 822 (Santiago, 28/10/26): true para añadirlo aunque se parezca mucho a uno que ya tiene el producto (el
        /// mozo ha vuelto a leer el envase y sale el mismo código). Se avisa a Compras para que compruebe cuál es el bueno.
        /// </summary>
        public bool PermitirParecido { get; set; }
    }

    /// <summary>
    /// Sugerencia 822: cuerpo del 422 cuando el código nuevo se parece mucho a uno activo del producto (misma longitud,
    /// una o dos cifras distintas): lo más probable es una lectura mal hecha (la cámara del móvil cambió un 8 por un 9 en
    /// el 28893 y el dígito de control seguía cuadrando).
    /// </summary>
    public class CodigoBarrasParecidoDTO
    {
        public string Message { get; set; }
        /// <summary>El código activo del producto al que se parece.</summary>
        public string CodigoExistente { get; set; }
        /// <summary>Cuántas cifras cambian.</summary>
        public int Diferencias { get; set; }
    }

    /// <summary>NestoAPI#605: un producto activo que tiene un código (respuesta de api/Productos/PorCodigoBarras).</summary>
    public class ProductoPorCodigoBarrasDTO
    {
        public string Producto { get; set; }
        public string Nombre { get; set; }
        public int Cantidad { get; set; }
        public bool Principal { get; set; }
        /// <summary>
        /// NestoAPI#884: es una muestra (MMP): lo leído es casi siempre la etiqueta de su cajón o gaveta (una por referencia), no
        /// una unidad: la app pide SIEMPRE la cantidad. Ver <see cref="PreparacionAlmacen.MuestrasSinCodigo.PideCantidad"/>.
        /// </summary>
        public bool PideCantidad { get; set; }
        /// <summary>NestoAPI#884: Productos.SubGrupo (el código), para <see cref="PideCantidad"/>. No viaja.</summary>
        [Newtonsoft.Json.JsonIgnore]
        public string SubGrupo { get; set; }
    }

    /// <summary>NestoAPI#605: el producto que ya tiene el código (en el 409).</summary>
    public class ProductoConCodigoCompartidoDTO
    {
        public string Producto { get; set; }
        public string Nombre { get; set; }
    }

    /// <summary>NestoAPI#605: cuerpo del 409 cuando el código ya está activo en otro producto.</summary>
    public class CodigoBarrasCompartidoDTO
    {
        public string Message { get; set; }
        public List<ProductoConCodigoCompartidoDTO> Productos { get; set; } = new List<ProductoConCodigoCompartidoDTO>();
    }

    public enum EstadoOperacionCodigoBarras
    {
        Ok,
        Creado,
        NoValido,
        NoEncontrado,
        Compartido,
        /// <summary>Sugerencia 822: se parece a uno del producto y no se ha pedido añadirlo igual (422).</summary>
        Parecido
    }

    public class ResultadoCodigoBarras
    {
        public EstadoOperacionCodigoBarras Estado { get; set; }
        public string Mensaje { get; set; }
        public CodigoBarrasProductoDTO Codigo { get; set; }
        public CodigoBarrasCompartidoDTO Compartido { get; set; }
        public CodigoBarrasParecidoDTO Parecido { get; set; }
    }

    public interface IRepositorioCodigosBarras
    {
        /// <summary>Todas las filas del producto, también las de baja (con seguimiento: se modifican y se guardan).</summary>
        Task<List<ProductoCodigoBarras>> LeerDelProducto(string empresa, string producto);
        /// <summary>El producto (con seguimiento, para poner CodBarras); null si no existe.</summary>
        Task<Producto> LeerProducto(string empresa, string producto);
        /// <summary>Los productos activos (Estado &gt;= 0) con ese código activo, en la tabla o en la ficha.</summary>
        Task<List<ProductoPorCodigoBarrasDTO>> ProductosConCodigo(string empresa, string codigo);
        /// <summary>Los códigos activos de cada producto (el principal, el primero; también el de la ficha).</summary>
        Task<Dictionary<string, List<string>>> CodigosActivos(string empresa, IReadOnlyCollection<string> productos);
        void Anadir(ProductoCodigoBarras fila);
        /// <summary>
        /// NestoAPI#914 (09/12/26): apunta en dbo.Modificaciones (Tabla <see cref="ServicioCodigosBarras.TABLA_RASTRO_BAJA"/>) quién da de baja
        /// el código y cuándo, con el alta que tenía; se graba con el próximo <see cref="GuardarCambios"/>.
        /// </summary>
        void ApuntarBaja(ProductoCodigoBarras fila, string quien, DateTime cuando);
        Task GuardarCambios();
        /// <summary>
        /// NestoAPI#762: da al producto su código interno, en exclusiva (un bloqueo de aplicación en una transacción: dos
        /// peticiones a la vez no crean dos ni se dan el mismo contador). Si ya tiene uno, ese (reactivado si estaba de baja).
        /// Si no, el <paramref name="candidato"/> (el de la referencia) si no es de otro producto; si no, el siguiente del contador.
        /// </summary>
        Task<CodigoInternoGuardado> GuardarInternoEnExclusiva(string empresa, string producto, string candidato, string usuario);
    }

    /// <summary>NestoAPI#762: la fila del código interno y si se acaba de crear.</summary>
    public class CodigoInternoGuardado
    {
        public ProductoCodigoBarras Fila { get; set; }
        public bool Creado { get; set; }
    }

    public interface IServicioCodigosBarras
    {
        Task<List<CodigoBarrasProductoDTO>> Listar(string empresa, string producto);
        Task<ResultadoCodigoBarras> Anadir(string producto, NuevoCodigoBarrasDTO nuevo, string usuario);
        Task<ResultadoCodigoBarras> MarcarPrincipal(string empresa, string producto, int id, string usuario);
        Task<ResultadoCodigoBarras> DarDeBaja(string empresa, string producto, int id, string usuario);
        Task<List<ProductoPorCodigoBarrasDTO>> BuscarPorCodigo(string empresa, string codigo);
        /// <summary>
        /// NestoAPI#762: el código interno del producto (29…, ver <see cref="CodigoBarrasInterno"/>): el que ya tenga o uno
        /// nuevo (Creado). NoEncontrado si no existe el producto. Con <paramref name="ensayo"/> no guarda nada: dice cuál le
        /// tocaría (Codigo null si sería del contador).
        /// </summary>
        Task<ResultadoCodigoBarras> AsignarInterno(string empresa, string producto, string usuario, bool ensayo = false);
    }

    /// <summary>
    /// NestoAPI#605 (Carlos, 07/10/26): varios códigos de barras por producto, como SAP (EAN adicionales), Dynamics (Item
    /// References) y Odoo (product_multi_barcode). Cada código lleva cuántas unidades vale una lectura, su proveedor si es suyo,
    /// de dónde viene y si es el principal. <c>Productos.CodBarras</c> sigue siendo el principal (Nesto viejo, PrestaShop, TNV):
    /// al marcar otro, se actualiza la ficha. Un código solo puede estar en dos productos si se pide expresamente (los guantes:
    /// el proveedor cambia el código por lote y el de la caja de hoy es el de otra talla).
    /// </summary>
    public class ServicioCodigosBarras : IServicioCodigosBarras
    {
        public const string ORIGEN_FICHA = "Ficha";
        public const string ORIGEN_ALMACEN = "Almacen";
        public const string ORIGEN_PROVEEDOR = "Proveedor";
        /// <summary>NestoAPI#914 (09/12/26): la Tabla del rastro de «Dar de baja» en dbo.Modificaciones.</summary>
        public const string TABLA_RASTRO_BAJA = "CodigoBarrasBaja";
        public const int LONGITUD_MAXIMA = 20;
        /// <summary>Productos.CodBarras es char(13): un principal más largo no cabe en la ficha.</summary>
        public const int LONGITUD_MAXIMA_FICHA = 13;

        public const string MENSAJE_SIN_PERMISO =
            "Para cambiar los códigos de barras hay que ser de Compras, Almacén, Tiendas, Dirección o Informática.";

        private static readonly string[] gruposQuePuedenEscribir =
        {
            Constantes.GruposSeguridad.COMPRAS,
            Constantes.GruposSeguridad.ALMACEN,
            Constantes.GruposSeguridad.TIENDAS,
            Constantes.GruposSeguridad.DIRECCION,
            Constantes.GruposSeguridad.INFORMATICA
        };

        private readonly IRepositorioCodigosBarras repositorio;

        public ServicioCodigosBarras(IRepositorioCodigosBarras repositorio) : this(repositorio, null)
        {
        }

        /// <param name="avisarCompras">Sugerencia 822: (producto, nombre, código existente, código nuevo, usuario) → campana a Compras
        /// cuando se añade un código que se parece a otro del producto. Null = <see cref="AvisarComprasCodigoParecido"/>.</param>
        internal ServicioCodigosBarras(IRepositorioCodigosBarras repositorio, Func<string, string, string, string, string, Task> avisarCompras)
        {
            this.repositorio = repositorio ?? throw new ArgumentNullException(nameof(repositorio));
            this.avisarCompras = avisarCompras ?? AvisarComprasCodigoParecido;
        }

        private readonly Func<string, string, string, string, string, Task> avisarCompras;

        /// <summary>Sugerencia 822: hasta cuántas cifras pueden cambiar para que dos códigos de la misma longitud se consideren «parecidos».</summary>
        public const int DIFERENCIAS_PARECIDO = 2;

        /// <summary>
        /// Sugerencia 822: el código activo del producto que se parece a <paramref name="codigo"/> (misma longitud, entre 1 y
        /// <see cref="DIFERENCIAS_PARECIDO"/> cifras distintas), o null. Una lectura mal hecha de la cámara cambia una o dos
        /// cifras; el dígito de control puede seguir cuadrando (8436538391570 → 9439538391570: +1 y +3·3 = +10).
        /// </summary>
        internal static string CodigoParecido(IEnumerable<string> activos, string codigo, out int diferencias)
        {
            diferencias = 0;
            string limpio = codigo?.Trim();
            if (string.IsNullOrEmpty(limpio))
            {
                return null;
            }
            string mejor = null;
            foreach (string activo in (activos ?? Enumerable.Empty<string>()).Select(a => a?.Trim()).Where(a => !string.IsNullOrEmpty(a)))
            {
                if (activo.Length != limpio.Length || string.Equals(activo, limpio, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                int distintas = 0;
                for (int i = 0; i < limpio.Length && distintas <= DIFERENCIAS_PARECIDO; i++)
                {
                    if (char.ToUpperInvariant(activo[i]) != char.ToUpperInvariant(limpio[i]))
                    {
                        distintas++;
                    }
                }
                if (distintas >= 1 && distintas <= DIFERENCIAS_PARECIDO && (mejor == null || distintas < diferencias))
                {
                    mejor = activo;
                    diferencias = distintas;
                }
            }
            return mejor;
        }

        /// <summary>Campana a Compras (Nesto): el almacén ha añadido un código que se parece al de la ficha; que digan cuál es el bueno.</summary>
        internal static Task AvisarComprasCodigoParecido(string producto, string nombre, string existente, string nuevo, string usuario)
        {
            string quien = string.IsNullOrWhiteSpace(usuario) ? "el almacén" : usuario.Trim().Substring(usuario.Trim().LastIndexOf('\\') + 1);
            string ficha = string.IsNullOrWhiteSpace(nombre) ? producto?.Trim() : $"{producto?.Trim()} {nombre.Trim()}";
            return new PreparacionAlmacen.AvisadorCompras(new Notificaciones.ServicioNotificacionesPush()).Avisar(
                $"Código de barras dudoso en el {producto?.Trim()}",
                new[] { $"{quien} ha leído varias veces el código {nuevo} en el {ficha}, que tenía el {existente} (cambian pocas cifras). " +
                    "Se ha añadido como código del producto: compruebe en la ficha cuál de los dos es el bueno y dé de baja el otro." },
                TIPO_AVISO_CODIGO_PARECIDO);
        }

        public const string TIPO_AVISO_CODIGO_PARECIDO = "CodigoBarrasParecido";

        /// <summary>NestoAPI#762.</summary>
        public const string MENSAJE_INTERNO_NO_PRINCIPAL =
            "Un código interno (los que empiezan por 29) no puede ser el principal: solo vale dentro de la empresa y la ficha se manda a las tiendas online.";

        public async Task<ResultadoCodigoBarras> AsignarInterno(string empresa, string producto, string usuario, bool ensayo = false)
        {
            string numero = producto?.Trim();
            string emp = string.IsNullOrWhiteSpace(empresa) ? Constantes.Empresas.EMPRESA_POR_DEFECTO : empresa.Trim();
            if (string.IsNullOrEmpty(numero))
            {
                return NoValido("Falta el producto.");
            }
            Producto ficha = await repositorio.LeerProducto(emp, numero).ConfigureAwait(false);
            if (ficha == null)
            {
                return new ResultadoCodigoBarras { Estado = EstadoOperacionCodigoBarras.NoEncontrado, Mensaje = $"No existe el producto {numero}." };
            }
            List<ProductoCodigoBarras> filas = await repositorio.LeerDelProducto(emp, numero).ConfigureAwait(false) ?? new List<ProductoCodigoBarras>();
            ProductoCodigoBarras suyo = filas.Where(f => f.Activo && CodigoBarrasInterno.EsInterno(f.Codigo)).OrderBy(f => f.Id).FirstOrDefault();
            if (suyo != null)
            {
                return new ResultadoCodigoBarras { Estado = EstadoOperacionCodigoBarras.Ok, Codigo = ADto(suyo) };
            }
            // El de la referencia, salvo que ya sea de otro producto (no debería: nadie usa el 29); entonces, el del contador
            string candidato = CodigoBarrasInterno.DeReferencia(numero);
            if (candidato != null)
            {
                List<ProductoPorCodigoBarrasDTO> otros = await repositorio.ProductosConCodigo(emp, candidato).ConfigureAwait(false) ?? new List<ProductoPorCodigoBarrasDTO>();
                if (otros.Any(o => !string.Equals(o.Producto?.Trim(), numero, StringComparison.OrdinalIgnoreCase)))
                {
                    candidato = null;
                }
            }
            if (ensayo)
            {
                return new ResultadoCodigoBarras
                {
                    Estado = EstadoOperacionCodigoBarras.Ok,
                    Codigo = candidato == null ? null : new CodigoBarrasProductoDTO { Codigo = candidato, Cantidad = 1, Origen = ORIGEN_ALMACEN, Activo = true },
                    Mensaje = candidato == null ? $"Al {numero} le tocaría el siguiente código interno del contador." : null
                };
            }
            CodigoInternoGuardado guardado = await repositorio.GuardarInternoEnExclusiva(emp, numero, candidato, UsuarioAuditoriaHelper.ParaAuditoria(usuario))
                .ConfigureAwait(false);
            return new ResultadoCodigoBarras
            {
                Estado = guardado.Creado ? EstadoOperacionCodigoBarras.Creado : EstadoOperacionCodigoBarras.Ok,
                Codigo = ADto(guardado.Fila)
            };
        }

        public static bool PuedeEscribir(IPrincipal usuario)
        {
            return usuario != null && gruposQuePuedenEscribir.Any(g => usuario.IsInRoleSinDominio(g));
        }

        /// <summary>Sin espacios (ni dentro: el lector a veces mete alguno). Null si no queda nada.</summary>
        public static string Limpiar(string codigo)
        {
            if (codigo == null)
            {
                return null;
            }
            string limpio = Regex.Replace(codigo, @"\s+", string.Empty);
            return limpio.Length == 0 ? null : limpio;
        }

        /// <summary>Ficha, Almacen o Proveedor (admite tildes y mayúsculas). Sin origen, Ficha. Null si no es ninguno.</summary>
        public static string NormalizarOrigen(string origen)
        {
            string limpio = origen?.Trim();
            if (string.IsNullOrEmpty(limpio))
            {
                return ORIGEN_FICHA;
            }
            if (string.Equals(limpio, ORIGEN_FICHA, StringComparison.OrdinalIgnoreCase))
            {
                return ORIGEN_FICHA;
            }
            if (string.Equals(limpio, ORIGEN_ALMACEN, StringComparison.OrdinalIgnoreCase) || string.Equals(limpio, "Almacén", StringComparison.OrdinalIgnoreCase))
            {
                return ORIGEN_ALMACEN;
            }
            return string.Equals(limpio, ORIGEN_PROVEEDOR, StringComparison.OrdinalIgnoreCase) ? ORIGEN_PROVEEDOR : null;
        }

        public async Task<List<CodigoBarrasProductoDTO>> Listar(string empresa, string producto)
        {
            List<ProductoCodigoBarras> filas = await repositorio.LeerDelProducto(empresa, producto?.Trim()).ConfigureAwait(false)
                ?? new List<ProductoCodigoBarras>();
            return Ordenar(filas).Select(ADto).ToList();
        }

        public async Task<ResultadoCodigoBarras> Anadir(string producto, NuevoCodigoBarrasDTO nuevo, string usuario)
        {
            string numero = producto?.Trim();
            string empresa = string.IsNullOrWhiteSpace(nuevo?.Empresa) ? Constantes.Empresas.EMPRESA_POR_DEFECTO : nuevo.Empresa.Trim();
            string codigo = Limpiar(nuevo?.Codigo);
            if (string.IsNullOrEmpty(numero))
            {
                return NoValido("Falta el producto.");
            }
            if (codigo == null)
            {
                return NoValido("Falta el código de barras.");
            }
            if (codigo.Length > LONGITUD_MAXIMA)
            {
                return NoValido($"El código de barras no puede tener más de {LONGITUD_MAXIMA} caracteres.");
            }
            // NestoAPI#674: solo GTIN (EAN-8, UPC-A, EAN-13, ITF-14) con el dígito de control bien
            if (!ValidadorGtin.EsCodigoValido(codigo))
            {
                return NoValido(ValidadorGtin.MensajeNoValido(codigo));
            }
            int cantidad = nuevo.Cantidad.GetValueOrDefault() == 0 ? 1 : nuevo.Cantidad.Value;
            if (cantidad < 0)
            {
                return NoValido("La cantidad tiene que ser 1 o más (1 = unidad; 100 = caja de 100).");
            }
            string origen = NormalizarOrigen(nuevo.Origen);
            if (origen == null)
            {
                return NoValido("El origen tiene que ser Ficha, Almacen o Proveedor.");
            }
            string proveedor = string.IsNullOrWhiteSpace(nuevo.Proveedor) ? null : nuevo.Proveedor.Trim();
            if (proveedor != null && proveedor.Length > 10)
            {
                return NoValido("El proveedor no puede tener más de 10 caracteres.");
            }
            if (nuevo.Principal && CodigoBarrasInterno.EsInterno(codigo))
            {
                return NoValido(MENSAJE_INTERNO_NO_PRINCIPAL);
            }
            if (nuevo.Principal && codigo.Length > LONGITUD_MAXIMA_FICHA)
            {
                return NoValido($"Un código de más de {LONGITUD_MAXIMA_FICHA} caracteres no cabe en la ficha: no puede ser el principal.");
            }

            Producto ficha = await repositorio.LeerProducto(empresa, numero).ConfigureAwait(false);
            if (ficha == null)
            {
                return new ResultadoCodigoBarras { Estado = EstadoOperacionCodigoBarras.NoEncontrado, Mensaje = $"No existe el producto {numero}." };
            }

            List<ProductoCodigoBarras> filas = await repositorio.LeerDelProducto(empresa, numero).ConfigureAwait(false) ?? new List<ProductoCodigoBarras>();
            string quien = UsuarioAuditoriaHelper.ParaAuditoria(usuario);

            ProductoCodigoBarras existente = filas.FirstOrDefault(f => string.Equals(f.Codigo?.Trim(), codigo, StringComparison.OrdinalIgnoreCase));
            if (existente != null)
            {
                bool cambia = false;
                if (!existente.Activo)
                {
                    existente.Activo = true;
                    existente.Usuario = quien;
                    existente.Fecha = DateTime.Now;
                    cambia = true;
                }
                if (nuevo.Principal && !existente.Principal)
                {
                    await HacerPrincipal(filas, existente, ficha, quien).ConfigureAwait(false);
                }
                else if (cambia)
                {
                    await repositorio.GuardarCambios().ConfigureAwait(false);
                }
                return new ResultadoCodigoBarras { Estado = EstadoOperacionCodigoBarras.Ok, Codigo = ADto(existente) };
            }

            List<ProductoPorCodigoBarrasDTO> otros = ((await repositorio.ProductosConCodigo(empresa, codigo).ConfigureAwait(false)) ?? new List<ProductoPorCodigoBarrasDTO>())
                .Where(p => !string.Equals(p.Producto?.Trim(), numero, StringComparison.OrdinalIgnoreCase))
                .GroupBy(p => p.Producto?.Trim(), StringComparer.OrdinalIgnoreCase)
                .Select(g => g.First())
                .ToList();
            if (otros.Any() && !nuevo.PermitirCompartido)
            {
                string lista = string.Join(", ", otros.Select(o => $"{o.Producto?.Trim()} {o.Nombre?.Trim()}".Trim()));
                string mensaje = otros.Count == 1
                    ? $"El código {codigo} ya es del producto {lista}. Si este envase también es del {numero}, confírmalo para que lo compartan."
                    : $"El código {codigo} ya está en los productos {lista}. Si este envase también es del {numero}, confírmalo para que lo compartan.";
                return new ResultadoCodigoBarras
                {
                    Estado = EstadoOperacionCodigoBarras.Compartido,
                    Mensaje = mensaje,
                    Compartido = new CodigoBarrasCompartidoDTO
                    {
                        Message = mensaje,
                        Productos = otros.Select(o => new ProductoConCodigoCompartidoDTO { Producto = o.Producto?.Trim(), Nombre = o.Nombre?.Trim() }).ToList()
                    }
                };
            }

            // Sugerencia 822: ¿se parece a uno que ya tiene el producto? Casi seguro una lectura mal hecha: que lo vuelvan a leer.
            // Solo si el código no es de ningún otro producto: si existe en el catálogo es un código real (guantes T/P y T/M se parecen).
            List<string> activosDelProducto = filas.Where(f => f.Activo).Select(f => f.Codigo).ToList();
            if (!string.IsNullOrWhiteSpace(ficha.CodBarras))
            {
                activosDelProducto.Add(ficha.CodBarras);
            }
            int diferencias = 0;
            string parecido = otros.Any() ? null : CodigoParecido(activosDelProducto, codigo, out diferencias);
            if (parecido != null && !nuevo.PermitirParecido)
            {
                string cifras = diferencias == 1 ? "una cifra" : $"{diferencias} cifras";
                string mensajeParecido = $"El código {codigo} se parece mucho al {parecido} que ya tiene el {numero} (cambia {cifras}): " +
                    "puede ser una lectura mal hecha. Vuelva a leer el envase; si sigue saliendo el mismo código, confírmelo para añadirlo.";
                return new ResultadoCodigoBarras
                {
                    Estado = EstadoOperacionCodigoBarras.Parecido,
                    Mensaje = mensajeParecido,
                    Parecido = new CodigoBarrasParecidoDTO { Message = mensajeParecido, CodigoExistente = parecido, Diferencias = diferencias }
                };
            }
            bool hayPrincipal = filas.Any(f => f.Activo && f.Principal);
            // NestoAPI#762: el interno nunca es el principal (la ficha la lee PrestaShop y la manda como GTIN)
            bool principal = nuevo.Principal || (!hayPrincipal && codigo.Length <= LONGITUD_MAXIMA_FICHA && string.IsNullOrWhiteSpace(ficha.CodBarras)
                && !CodigoBarrasInterno.EsInterno(codigo));
            var fila = new ProductoCodigoBarras
            {
                Empresa = empresa,
                Producto = numero,
                Codigo = codigo,
                Cantidad = cantidad,
                Proveedor = proveedor,
                Principal = false,
                Origen = origen,
                Usuario = quien,
                Fecha = DateTime.Now,
                Activo = true
            };
            repositorio.Anadir(fila);
            filas.Add(fila);
            if (principal)
            {
                await HacerPrincipal(filas, fila, ficha, quien).ConfigureAwait(false);
            }
            else
            {
                await repositorio.GuardarCambios().ConfigureAwait(false);
            }
            if (parecido != null)
            {
                // Sugerencia 822: añadido a pesar del parecido (el mozo lo ha vuelto a leer): que Compras diga cuál es el bueno. Nunca lanza.
                try
                {
                    await avisarCompras(numero, ficha.Nombre, parecido, codigo, usuario).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    ElmahHelper.Log(new Exception($"[Códigos de barras 822] Añadido el {codigo} al {numero} (parecido al {parecido}) pero no se ha podido avisar a Compras: {ex.Message}", ex));
                }
            }
            return new ResultadoCodigoBarras { Estado = EstadoOperacionCodigoBarras.Creado, Codigo = ADto(fila) };
        }

        public async Task<ResultadoCodigoBarras> MarcarPrincipal(string empresa, string producto, int id, string usuario)
        {
            string numero = producto?.Trim();
            List<ProductoCodigoBarras> filas = await repositorio.LeerDelProducto(empresa, numero).ConfigureAwait(false) ?? new List<ProductoCodigoBarras>();
            ProductoCodigoBarras fila = filas.FirstOrDefault(f => f.Id == id);
            if (fila == null)
            {
                return NoEncontrado(numero, id);
            }
            // NestoAPI#674: un código que no es GTIN no se pone en la ficha (de los de antes de validar puede quedar alguno)
            if (!ValidadorGtin.EsCodigoValido(fila.Codigo))
            {
                return NoValido(ValidadorGtin.MensajeNoValido(fila.Codigo));
            }
            if (fila.Codigo?.Trim().Length > LONGITUD_MAXIMA_FICHA)
            {
                return NoValido($"Un código de más de {LONGITUD_MAXIMA_FICHA} caracteres no cabe en la ficha: no puede ser el principal.");
            }
            if (CodigoBarrasInterno.EsInterno(fila.Codigo))
            {
                return NoValido(MENSAJE_INTERNO_NO_PRINCIPAL);
            }
            Producto ficha = await repositorio.LeerProducto(empresa, numero).ConfigureAwait(false);
            if (ficha == null)
            {
                return new ResultadoCodigoBarras { Estado = EstadoOperacionCodigoBarras.NoEncontrado, Mensaje = $"No existe el producto {numero}." };
            }
            string quien = UsuarioAuditoriaHelper.ParaAuditoria(usuario);
            if (!fila.Activo)
            {
                fila.Activo = true;
            }
            await HacerPrincipal(filas, fila, ficha, quien).ConfigureAwait(false);
            return new ResultadoCodigoBarras { Estado = EstadoOperacionCodigoBarras.Ok, Codigo = ADto(fila) };
        }

        public async Task<ResultadoCodigoBarras> DarDeBaja(string empresa, string producto, int id, string usuario)
        {
            string numero = producto?.Trim();
            List<ProductoCodigoBarras> filas = await repositorio.LeerDelProducto(empresa, numero).ConfigureAwait(false) ?? new List<ProductoCodigoBarras>();
            ProductoCodigoBarras fila = filas.FirstOrDefault(f => f.Id == id);
            if (fila == null)
            {
                return NoEncontrado(numero, id);
            }
            if (fila.Principal && fila.Activo)
            {
                return NoValido("El código principal no se puede dar de baja: marca antes otro como principal.");
            }
            if (fila.Activo)
            {
                // NestoAPI#914 (09/12/26): Usuario y Fecha se quedan como están (quién lo añadió y cuándo: el KPI de códigos con problemas se lo
                // imputa a quien lo añadió); quién lo da de baja y cuándo va al rastro, en el mismo guardado.
                fila.Activo = false;
                repositorio.ApuntarBaja(fila, UsuarioAuditoriaHelper.ParaAuditoria(usuario), DateTime.Now);
                await repositorio.GuardarCambios().ConfigureAwait(false);
            }
            return new ResultadoCodigoBarras { Estado = EstadoOperacionCodigoBarras.Ok, Codigo = ADto(fila) };
        }

        public async Task<List<ProductoPorCodigoBarrasDTO>> BuscarPorCodigo(string empresa, string codigo)
        {
            string limpio = Limpiar(codigo);
            // NestoAPI#674: lo que no es un GTIN válido no casa con ningún producto. Como se casa por igualdad, basta con
            // mirar lo leído: un código guardado que no es válido («1», «0», letras) nunca es igual a una lectura válida.
            if (limpio == null || !ValidadorGtin.EsCodigoValido(limpio))
            {
                return new List<ProductoPorCodigoBarrasDTO>();
            }
            return ((await repositorio.ProductosConCodigo(empresa, limpio).ConfigureAwait(false)) ?? new List<ProductoPorCodigoBarrasDTO>())
                .Where(p => !string.IsNullOrWhiteSpace(p.Producto))
                .GroupBy(p => p.Producto.Trim(), StringComparer.OrdinalIgnoreCase)
                .Select(g => new ProductoPorCodigoBarrasDTO
                {
                    Producto = g.Key,
                    Nombre = g.Select(p => p.Nombre?.Trim()).FirstOrDefault(n => !string.IsNullOrEmpty(n)),
                    Cantidad = g.OrderByDescending(p => p.Principal).First().Cantidad,
                    Principal = g.Any(p => p.Principal),
                    // NestoAPI#884: la muestra leída (por la etiqueta de su cajón o gaveta) pide la cantidad
                    SubGrupo = g.Select(p => p.SubGrupo?.Trim()).FirstOrDefault(s => !string.IsNullOrEmpty(s)),
                    PideCantidad = g.Any(p => p.PideCantidad || PreparacionAlmacen.MuestrasSinCodigo.PideCantidad(p.SubGrupo))
                })
                .OrderByDescending(p => p.Principal)
                .ThenBy(p => p.Producto, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        /// <summary>
        /// Primero la tabla (este principal, los demás no) y LUEGO la ficha, en dos guardados: así el trigger de Productos
        /// ya no encuentra el principal anterior marcado y no lo da de baja (se queda como alternativo).
        /// </summary>
        private async Task HacerPrincipal(List<ProductoCodigoBarras> filas, ProductoCodigoBarras nueva, Producto ficha, string quien)
        {
            foreach (ProductoCodigoBarras f in filas.Where(f => f != nueva && f.Principal))
            {
                f.Principal = false;
            }
            nueva.Principal = true;
            nueva.Activo = true;
            await repositorio.GuardarCambios().ConfigureAwait(false);

            string codigo = nueva.Codigo.Trim();
            if (!string.Equals(ficha.CodBarras?.Trim(), codigo, StringComparison.OrdinalIgnoreCase))
            {
                ficha.CodBarras = codigo;
                ficha.Usuario = quien;
                ficha.Fecha_Modificación = DateTime.Now;
                await repositorio.GuardarCambios().ConfigureAwait(false);
            }
        }

        internal static IEnumerable<ProductoCodigoBarras> Ordenar(IEnumerable<ProductoCodigoBarras> filas)
        {
            return filas
                .OrderByDescending(f => f.Activo)
                .ThenByDescending(f => f.Principal)
                .ThenBy(f => f.Fecha)
                .ThenBy(f => f.Id);
        }

        internal static CodigoBarrasProductoDTO ADto(ProductoCodigoBarras f)
        {
            return new CodigoBarrasProductoDTO
            {
                Id = f.Id,
                Codigo = f.Codigo?.Trim(),
                Cantidad = f.Cantidad,
                Proveedor = string.IsNullOrWhiteSpace(f.Proveedor) ? null : f.Proveedor.Trim(),
                Principal = f.Principal,
                Origen = f.Origen?.Trim(),
                Usuario = f.Usuario?.Trim(),
                Fecha = f.Fecha,
                Activo = f.Activo
            };
        }

        private static ResultadoCodigoBarras NoValido(string mensaje)
            => new ResultadoCodigoBarras { Estado = EstadoOperacionCodigoBarras.NoValido, Mensaje = mensaje };

        private static ResultadoCodigoBarras NoEncontrado(string producto, int id)
            => new ResultadoCodigoBarras { Estado = EstadoOperacionCodigoBarras.NoEncontrado, Mensaje = $"El producto {producto} no tiene el código {id}." };
    }

    /// <summary>NestoAPI#914 (09/12/26): los JSON del rastro de una baja (puros): el alta que tenía y quién la dio de baja.</summary>
    public static class RastroBajaCodigoBarras
    {
        public static string Anterior(ProductoCodigoBarras f) => Newtonsoft.Json.JsonConvert.SerializeObject(new
        {
            f.Id,
            Empresa = f.Empresa?.Trim(),
            Producto = f.Producto?.Trim(),
            Codigo = f.Codigo?.Trim(),
            Origen = f.Origen?.Trim(),
            Usuario = f.Usuario?.Trim(),
            f.Fecha,
            Activo = true
        });

        public static string Nuevo(ProductoCodigoBarras f, string quien, DateTime cuando) => Newtonsoft.Json.JsonConvert.SerializeObject(new
        {
            f.Id,
            Activo = false,
            DadoDeBajaPor = quien,
            Fecha = cuando
        });
    }

    /// <summary>NestoAPI#605: la tabla ProductosCodigosBarras (EF para escribir; SQL para buscar, sin el relleno de los char).</summary>
    public class RepositorioCodigosBarras : IRepositorioCodigosBarras, IDisposable
    {
        /// <summary>Muy por debajo del límite de 2.100 parámetros de SQL Server.</summary>
        internal const int PRODUCTOS_POR_CONSULTA = 500;

        // Los productos activos con ese código activo en la tabla, y los que lo llevan en la ficha (por si aún no está en ella)
        internal const string SQL_PRODUCTOS_CON_CODIGO = @"
SELECT RTRIM(p.[Número]) AS Producto, RTRIM(p.Nombre) AS Nombre, c.Cantidad AS Cantidad, c.Principal AS Principal,
       RTRIM(p.SubGrupo) AS SubGrupo, CAST(0 AS bit) AS PideCantidad
FROM ProductosCodigosBarras c
     JOIN Productos p ON p.Empresa = c.Empresa AND p.[Número] = c.Producto
WHERE c.Empresa = @empresa AND c.Codigo = @codigo AND c.Activo = 1 AND p.Estado >= 0
UNION
SELECT RTRIM(p.[Número]), RTRIM(p.Nombre), 1, CAST(1 AS bit), RTRIM(p.SubGrupo), CAST(0 AS bit)
FROM Productos p
WHERE p.Empresa = @empresa AND p.CodBarras = @codigo AND p.Estado >= 0
  AND NOT EXISTS (SELECT 1 FROM ProductosCodigosBarras c WHERE c.Empresa = p.Empresa AND c.Producto = p.[Número] AND c.Codigo = @codigo)";

        internal const string SQL_CODIGOS_ACTIVOS = @"
SELECT RTRIM(c.Producto) AS Producto, RTRIM(c.Codigo) AS Codigo, c.Principal AS Principal
FROM ProductosCodigosBarras c
WHERE c.Empresa = @p0 AND c.Activo = 1 AND c.Producto IN ({0})
UNION
SELECT RTRIM(p.[Número]), RTRIM(p.CodBarras), CAST(1 AS bit)
FROM Productos p
WHERE p.Empresa = @p0 AND p.[Número] IN ({0}) AND RTRIM(ISNULL(p.CodBarras, '')) <> ''";

        private class FilaCodigo
        {
            public string Producto { get; set; }
            public string Codigo { get; set; }
            public bool Principal { get; set; }
        }

        private readonly NVEntities db;
        private bool contextoPropio;

        public RepositorioCodigosBarras(NVEntities db)
        {
            this.db = db ?? throw new ArgumentNullException(nameof(db));
        }

        public static RepositorioCodigosBarras ConContextoPropio() => new RepositorioCodigosBarras(new NVEntities()) { contextoPropio = true };

        public Task<List<ProductoCodigoBarras>> LeerDelProducto(string empresa, string producto)
            => db.ProductosCodigosBarras.Where(c => c.Empresa == empresa && c.Producto == producto).ToListAsync();

        public Task<Producto> LeerProducto(string empresa, string producto)
            => db.Productos.SingleOrDefaultAsync(p => p.Empresa == empresa && p.Número == producto);

        public async Task<List<ProductoPorCodigoBarrasDTO>> ProductosConCodigo(string empresa, string codigo)
        {
            string limpio = codigo?.Trim();
            if (string.IsNullOrEmpty(limpio) || limpio.Length > ServicioCodigosBarras.LONGITUD_MAXIMA)
            {
                return new List<ProductoPorCodigoBarrasDTO>();
            }
            // varchar (no nvarchar): casa con el char(13) de la ficha y el varchar(20) de la tabla sin convertir cada fila
            return await db.Database.SqlQuery<ProductoPorCodigoBarrasDTO>(SQL_PRODUCTOS_CON_CODIGO,
                    new SqlParameter("@empresa", System.Data.SqlDbType.Char, 3) { Value = empresa },
                    new SqlParameter("@codigo", System.Data.SqlDbType.VarChar, 20) { Value = limpio })
                .ToListAsync().ConfigureAwait(false);
        }

        public async Task<Dictionary<string, List<string>>> CodigosActivos(string empresa, IReadOnlyCollection<string> productos)
        {
            var resultado = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            List<string> todos = (productos ?? new List<string>())
                .Where(p => !string.IsNullOrWhiteSpace(p))
                .Select(p => p.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            var filas = new List<FilaCodigo>();
            for (int desde = 0; desde < todos.Count; desde += PRODUCTOS_POR_CONSULTA)
            {
                List<string> tanda = todos.Skip(desde).Take(PRODUCTOS_POR_CONSULTA).ToList();
                var parametros = new List<object> { new SqlParameter("@p0", System.Data.SqlDbType.Char, 3) { Value = empresa } };
                for (int i = 0; i < tanda.Count; i++)
                {
                    parametros.Add(new SqlParameter("@p" + (i + 1), System.Data.SqlDbType.Char, 15) { Value = tanda[i] });
                }
                string lista = string.Join(", ", Enumerable.Range(1, tanda.Count).Select(i => "@p" + i));
                filas.AddRange(await db.Database.SqlQuery<FilaCodigo>(string.Format(SQL_CODIGOS_ACTIVOS, lista), parametros.ToArray())
                    .ToListAsync().ConfigureAwait(false));
            }
            foreach (IGrouping<string, FilaCodigo> grupo in filas.Where(f => !string.IsNullOrWhiteSpace(f.Producto) && !string.IsNullOrWhiteSpace(f.Codigo))
                .GroupBy(f => f.Producto.Trim(), StringComparer.OrdinalIgnoreCase))
            {
                resultado[grupo.Key] = grupo
                    .OrderByDescending(f => f.Principal)
                    .Select(f => f.Codigo.Trim())
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();
            }
            return resultado;
        }

        public void Anadir(ProductoCodigoBarras fila) => db.ProductosCodigosBarras.Add(fila);

        public void ApuntarBaja(ProductoCodigoBarras fila, string quien, DateTime cuando) =>
            _ = db.Modificaciones.Add(new Modificacion
            {
                Tabla = ServicioCodigosBarras.TABLA_RASTRO_BAJA,
                Anterior = RastroBajaCodigoBarras.Anterior(fila),
                Nuevo = RastroBajaCodigoBarras.Nuevo(fila, quien, cuando),
                // Usuario y Fecha son Computed en el EDMX (los pone la BD): quién y cuándo van en Nuevo.
                Fecha = cuando
            });

        /// <summary>NestoAPI#762: el recurso del bloqueo de aplicación con el que se dan los códigos internos de uno en uno.</summary>
        internal const string RECURSO_BLOQUEO_INTERNO = "NestoAPI#762 codigo interno";

        internal const string SQL_BLOQUEO_INTERNO = @"
DECLARE @r int;
EXEC @r = sp_getapplock @Resource = @recurso, @LockMode = 'Exclusive', @LockOwner = 'Transaction', @LockTimeout = 15000;
SELECT @r;";

        // Los del contador que ya hay (en la tabla; en la ficha no puede haber: el interno nunca es el principal)
        internal const string SQL_CODIGOS_CONTADOR = @"
SELECT RTRIM(c.Codigo) FROM ProductosCodigosBarras c WHERE c.Empresa = @empresa AND c.Codigo LIKE '299%' AND LEN(c.Codigo) = 13";

        public async Task<CodigoInternoGuardado> GuardarInternoEnExclusiva(string empresa, string producto, string candidato, string usuario)
        {
            using (DbContextTransaction transaccion = db.Database.BeginTransaction(System.Data.IsolationLevel.ReadCommitted))
            {
                int bloqueo = await db.Database.SqlQuery<int>(SQL_BLOQUEO_INTERNO,
                    new SqlParameter("@recurso", System.Data.SqlDbType.NVarChar, 255) { Value = RECURSO_BLOQUEO_INTERNO })
                    .SingleAsync().ConfigureAwait(false);
                if (bloqueo < 0)
                {
                    throw new InvalidOperationException("No se ha podido reservar el código interno (se está dando otro ahora mismo): inténtelo de nuevo.");
                }
                // Dentro del bloqueo, otra vez: si otra petición se lo acaba de dar, ese
                List<ProductoCodigoBarras> filas = await db.ProductosCodigosBarras.Where(c => c.Empresa == empresa && c.Producto == producto)
                    .ToListAsync().ConfigureAwait(false);
                ProductoCodigoBarras suyo = filas.Where(f => CodigoBarrasInterno.EsInterno(f.Codigo))
                    .OrderByDescending(f => f.Activo).ThenBy(f => f.Id).FirstOrDefault();
                bool creado = false;
                if (suyo == null)
                {
                    string codigo = candidato;
                    if (codigo == null || ((await ProductosConCodigo(empresa, codigo).ConfigureAwait(false)) ?? new List<ProductoPorCodigoBarrasDTO>())
                        .Any(p => !string.Equals(p.Producto?.Trim(), producto, StringComparison.OrdinalIgnoreCase)))
                    {
                        List<string> contador = await db.Database.SqlQuery<string>(SQL_CODIGOS_CONTADOR,
                            new SqlParameter("@empresa", System.Data.SqlDbType.Char, 3) { Value = empresa }).ToListAsync().ConfigureAwait(false);
                        codigo = CodigoBarrasInterno.SiguienteDelContador(contador);
                    }
                    suyo = new ProductoCodigoBarras
                    {
                        Empresa = empresa,
                        Producto = producto,
                        Codigo = codigo,
                        Cantidad = 1,
                        Proveedor = null,
                        Principal = false,
                        Origen = ServicioCodigosBarras.ORIGEN_ALMACEN,
                        Usuario = usuario,
                        Fecha = DateTime.Now,
                        Activo = true
                    };
                    _ = db.ProductosCodigosBarras.Add(suyo);
                    creado = true;
                }
                else if (!suyo.Activo)
                {
                    suyo.Activo = true;
                    suyo.Usuario = usuario;
                    suyo.Fecha = DateTime.Now;
                }
                _ = await db.SaveChangesAsync().ConfigureAwait(false);
                transaccion.Commit();
                return new CodigoInternoGuardado { Fila = suyo, Creado = creado };
            }
        }

        public Task GuardarCambios() => db.SaveChangesAsync();

        public void Dispose()
        {
            if (contextoPropio)
            {
                db.Dispose();
            }
        }
    }

    /// <summary>
    /// NestoAPI#605: junta a cada línea (recorrido, packing, ubicar, recibir) todos los códigos activos de su producto, con el
    /// de <c>CodigoBarras</c> (el principal) el primero. Así Ariadna casa por cualquiera.
    /// </summary>
    public static class CompletadorCodigosBarras
    {
        public static async Task Completar(IRepositorioCodigosBarras repositorio, string empresa, IEnumerable<Models.PreparacionAlmacen.IConCodigosBarras> lineas)
        {
            List<Models.PreparacionAlmacen.IConCodigosBarras> lista = (lineas ?? Enumerable.Empty<Models.PreparacionAlmacen.IConCodigosBarras>())
                .Where(l => l != null && !string.IsNullOrWhiteSpace(l.Producto))
                .ToList();
            if (lista.Count == 0)
            {
                return;
            }
            Dictionary<string, List<string>> codigos = repositorio == null
                ? new Dictionary<string, List<string>>()
                : await repositorio.CodigosActivos(empresa, lista.Select(l => l.Producto.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToList()).ConfigureAwait(false)
                    ?? new Dictionary<string, List<string>>();
            foreach (Models.PreparacionAlmacen.IConCodigosBarras linea in lista)
            {
                linea.CodigosBarras = Juntar(linea.CodigoBarras, codigos.TryGetValue(linea.Producto.Trim(), out List<string> suyos) ? suyos : null);
            }
        }

        /// <summary>
        /// El principal (si lo hay) el primero y luego los demás, sin repetir. NestoAPI#674: solo los GTIN válidos; uno que
        /// no lo es no casa con ninguna lectura en Ariadna.
        /// </summary>
        public static List<string> Juntar(string principal, IEnumerable<string> otros)
        {
            var resultado = new List<string>();
            foreach (string codigo in new[] { principal }.Concat(otros ?? Enumerable.Empty<string>()))
            {
                string limpio = ValidadorGtin.SoloSiValido(codigo);
                if (!string.IsNullOrEmpty(limpio) && !resultado.Contains(limpio, StringComparer.OrdinalIgnoreCase))
                {
                    resultado.Add(limpio);
                }
            }
            return resultado;
        }
    }
}
