using System;
using System.Collections.Generic;
using System.Configuration;
using System.Data;
using System.Data.SqlClient;
using System.Linq;
using NestoAPI.Infraestructure.PedidosCompra;
using NestoAPI.Models;

namespace NestoAPI.Infraestructure.PedidosVenta
{
    /// <summary>Una fila de SQL_COMPRAS: lo enviado y sin recibir de un producto en un almacén de UN pedido de compra.</summary>
    public class FilaCompraEnElAire
    {
        public string Producto { get; set; }
        public string Almacen { get; set; }
        public int Cantidad { get; set; }
        public DateTime? FechaRecepcion { get; set; }
        public int Pedido { get; set; }
        public string Empresa { get; set; }
        /// <summary>03/12/26: la fecha de la cabecera del pedido de compra (CabPedidoCmp.Fecha o, sin ella, [Fecha Modificación]).</summary>
        public DateTime? FechaPedido { get; set; }
    }

    /// <summary>
    /// NestoAPI#563: <see cref="IRepositorioSombraModoServicio"/> con ADO.NET (como la sombra de precios medios, #547):
    /// sin tocar el EDMX para la tabla nueva. Lecturas agrupadas por la lista de productos del pedido, todas con
    /// <c>WITH (NOLOCK)</c> (es diagnóstico: no debe bloquear a nadie) y parámetros <c>VarChar</c> (las columnas son
    /// <c>char</c>; un <c>NVarChar</c> obligaría a convertir la columna y perdería el índice). Mismas cuentas que
    /// <see cref="ServicioGestorStocks.LeerResumenStocks"/>, pero con los pendientes SIN el propio pedido.
    /// Lo ÚNICO que escribe es <c>ModoServicioSombra</c>.
    /// </summary>
    public class RepositorioSombraModoServicioSql : IRepositorioSombraModoServicio
    {
        internal const string NOMBRE_APLICACION = "NestoAPI-ModoServicioSombra";
        private const int TIMEOUT_SEGUNDOS = 15;

        internal const string SQL_EXISTE_TABLA = @"SELECT CASE WHEN OBJECT_ID('dbo.ModoServicioSombra', 'U') IS NULL THEN 0 ELSE 1 END";

        internal const string SQL_STOCK = @"
SELECT RTRIM(e.Número), RTRIM(e.Almacén), ISNULL(SUM(CAST(e.Cantidad AS int)), 0)
FROM ExtractoProducto e WITH (NOLOCK)
WHERE e.Número IN ({0})
GROUP BY e.Número, e.Almacén";

        internal const string SQL_PENDIENTES = @"
SELECT RTRIM(l.Producto), RTRIM(l.Almacén), ISNULL(SUM(CAST(l.Cantidad AS int)), 0)
FROM LinPedidoVta l WITH (NOLOCK)
WHERE l.Producto IN ({0}) AND l.Estado >= -1 AND l.Estado <= 1
  AND NOT (l.Empresa = @empresa AND l.Número = @pedido)
GROUP BY l.Producto, l.Almacén";

        internal const string SQL_REPOSICIONES = @"
SELECT RTRIM(p.Número), ISNULL(SUM(CAST(p.Cantidad AS int)), 0)
FROM PreExtrProducto p WITH (NOLOCK)
WHERE p.Empresa IN (@empresa, @espejo) AND p.Número IN ({0}) AND p.NºTraspaso > 0
GROUP BY p.Número";

        /// <summary>
        /// Promesa en riesgo (pedido 930942, 19/11/26): lo que ya viene de camino A ALGETE en una reposición terminada, por traspaso y con la
        /// tienda de la que sale (la Delegación de la entrada). Neto por empresa, traspaso y producto (como SQL_REPOSICIONES_EN_CAMINO de #865):
        /// mientras la salida de la tienda sigue en PreExtrProducto suma cero (la unidad sigue en el extracto de la tienda); terminada, queda la
        /// entrada en Algete (diario PendRepo2) hasta que se recibe.
        /// <para>Pedido 932041 (03/12/26): y cuándo se terminó (la Fecha de la entrada en Algete, la que pone Terminar: SQL_ASIGNAR_TRASPASO de
        /// PreparacionReposicion y Nesto viejo), para <see cref="ReglaReposicionDeCamino"/>.</para>
        /// <para>Incidencia 1688 (pedido 933092, 15/12/26): la MISMA consulta ya no se queda solo con las que entran en Algete: devuelve el almacén
        /// de la entrada (5.ª columna) y el código reparte: ALG → <see cref="DatosSombraModoServicio.EnCaminoAAlgete"/>, REI/ALC →
        /// <see cref="DatosSombraModoServicio.EnCaminoATiendas"/> (lo que Algete manda a una tienda, que antes se daba por «de camino a Algete»).
        /// Mide lo mismo que antes (neto por empresa, traspaso y producto &gt; 0 = terminada y sin recibir), para cualquier destino.</para>
        /// <para>Sugerencia 1760 (Carlos, 22/12/26): y si el traspaso es una reposición PUNTUAL (7.ª columna, cabecera ReposicionesTraspasos con
        /// Herramienta «Puntual»), para <see cref="ReglaReposicionDeCamino"/>: la puntual de un día sin viaje del calendario sale ese día de la
        /// tienda (con el repartidor que tiene parada allí o con un compañero) y llega a Algete ese mismo día.</para>
        /// </summary>
        internal const string SQL_EN_CAMINO_A_ALGETE = @"
SELECT RTRIM(p.Número), p.NºTraspaso, RTRIM(MAX(CASE WHEN p.Cantidad > 0 THEN p.[Delegación] END)), SUM(CAST(p.Cantidad AS int)),
       MAX(CASE WHEN p.Cantidad > 0 THEN p.Fecha END), RTRIM(MAX(CASE WHEN p.Cantidad > 0 THEN p.[Almacén] END)),
       CAST(CASE WHEN EXISTS (SELECT 1 FROM dbo.ReposicionesTraspasos t WITH (NOLOCK)
                              WHERE t.Empresa = p.Empresa AND t.NumTraspaso = p.NºTraspaso AND t.Herramienta = '" + Reposiciones.HerramientasReposicion.PUNTUAL + @"')
                 THEN 1 ELSE 0 END AS bit)
FROM PreExtrProducto p WITH (NOLOCK)
WHERE p.Empresa IN (@empresa, @espejo) AND p.Número IN ({0}) AND p.NºTraspaso > 0
GROUP BY p.Empresa, p.Número, p.NºTraspaso
HAVING SUM(CAST(p.Cantidad AS int)) > 0";

        internal const string SQL_ESTADOS = @"
SELECT RTRIM(p.Número), p.Estado, RTRIM(p.Nombre)
FROM Productos p WITH (NOLOCK)
WHERE p.Empresa = @empresa AND p.Número IN ({0})";

        // 03/12/26 (pedido 931890): y la fecha de la cabecera del pedido de compra, para no fiarse de los de más de 6 meses (ReglaPedidoCompraViejo)
        internal const string SQL_COMPRAS = @"
SELECT RTRIM(c.Producto), RTRIM(c.Almacén), ISNULL(SUM(CAST(c.Cantidad AS int)), 0), MIN(c.FechaRecepción), c.Número, RTRIM(c.Empresa),
       MIN(ISNULL(cab.Fecha, cab.[Fecha Modificación]))
FROM LinPedidoCmp c WITH (NOLOCK)
LEFT JOIN CabPedidoCmp cab WITH (NOLOCK) ON cab.Empresa = c.Empresa AND cab.Número = c.Número
WHERE c.Empresa IN (@empresa, @espejo) AND c.Producto IN ({0}) AND c.Estado IN (-1, 1) AND c.Enviado = 1
GROUP BY c.Producto, c.Almacén, c.Número, c.Empresa";

        /// <summary>
        /// NestoAPI#606 (kits): todos los componentes de los kits que llevan alguno de los productos. Fuera los «kits» con algún
        /// componente del grupo MTP (materias primas): son la lista de materiales de fabricación de Eva Visnú, productos acabados
        /// que no se pueden desmontar (Carlos, 13/10/26).
        /// </summary>
        internal const string SQL_KITS = @"
SELECT RTRIM(k.Número), RTRIM(k.NúmeroAsociado), CAST(k.Cantidad AS int)
FROM Kits k WITH (NOLOCK)
WHERE k.Empresa = @empresa
  AND k.Número IN (SELECT a.Número FROM Kits a WITH (NOLOCK) WHERE a.Empresa = @empresa AND a.NúmeroAsociado IN ({0}))
  AND NOT EXISTS (SELECT 1 FROM Kits m WITH (NOLOCK) INNER JOIN Productos pm WITH (NOLOCK) ON pm.Empresa = m.Empresa AND pm.Número = m.NúmeroAsociado
                  WHERE m.Empresa = k.Empresa AND m.Número = k.Número AND pm.Grupo = '" + GRUPO_MATERIAS_PRIMAS + @"')";

        /// <summary>
        /// NestoAPI#606 (packs montables, 18/11/26): las filas de los kits que llevan algún COMPONENTE de los productos que son titulares
        /// de un kit (las del propio pack y las de los demás packs que comparten componente), sin los de materias primas (MTP: fabricar no es
        /// montar). Una sola consulta para toda la tanda.
        /// </summary>
        internal const string SQL_KITS_MONTAJE = @"
SELECT RTRIM(k.Número), RTRIM(k.NúmeroAsociado), CAST(k.Cantidad AS int)
FROM Kits k WITH (NOLOCK)
WHERE k.Empresa = @empresa AND k.Número <> k.NúmeroAsociado
  AND k.Número IN (SELECT b.Número FROM Kits b WITH (NOLOCK) WHERE b.Empresa = @empresa AND b.NúmeroAsociado IN (
        SELECT a.NúmeroAsociado FROM Kits a WITH (NOLOCK) WHERE a.Empresa = @empresa AND a.Número IN ({0}) AND a.Número <> a.NúmeroAsociado))
  AND NOT EXISTS (SELECT 1 FROM Kits m WITH (NOLOCK) INNER JOIN Productos pm WITH (NOLOCK) ON pm.Empresa = m.Empresa AND pm.Número = m.NúmeroAsociado
                  WHERE m.Empresa = k.Empresa AND m.Número = k.Número AND pm.Grupo = '" + GRUPO_MATERIAS_PRIMAS + @"')";

        /// <summary>Grupo de las materias primas de fabricación: un kit que las lleva no se desmonta.</summary>
        internal const string GRUPO_MATERIAS_PRIMAS = "MTP";

        internal const string SQL_GUARDAR = @"
INSERT INTO dbo.ModoServicioSombra (Origen, Empresa, Pedido, EsPresupuesto, Cliente, Contacto, Usuario, ModoPedido,
    ModoColores, PermitidosColores, MotivoColores, ModoCausas, PermitidosCausas, MotivoCausas, MismoModo, MismosPermitidos, Causas)
VALUES (@origen, @empresa, @pedido, @esPresupuesto, @cliente, @contacto, @usuario, @modoPedido,
    @modoColores, @permitidosColores, @motivoColores, @modoCausas, @permitidosCausas, @motivoCausas, @mismoModo, @mismosPermitidos, @causas)";

        private readonly string cadenaConexion;

        public RepositorioSombraModoServicioSql(string cadenaConexion)
        {
            if (string.IsNullOrWhiteSpace(cadenaConexion))
            {
                throw new ArgumentNullException(nameof(cadenaConexion));
            }
            this.cadenaConexion = SinAlistar(cadenaConexion);
        }

        /// <summary>La cadena con la que abre sus conexiones (siempre con <c>Enlist=false</c>). Para los tests.</summary>
        internal string CadenaConexion => cadenaConexion;

        /// <summary>
        /// NestoAPI#687 (sugerencia 579, Marta): la cadena con <c>Enlist=false</c>, la venga como venga. La sombra (y la fecha
        /// de entrega a la agencia, que lee el stock con este repositorio) son lecturas de apoyo y diagnóstico: su conexión NUNCA
        /// debe alistarse en la transacción ambiente. Dentro del TransactionScope de UnirPedidos (PutPedidoVenta → correo), una
        /// segunda conexión con otra cadena que la de EF la escalaba a distribuida; MSDTC está deshabilitado en el servidor
        /// («El administrador de transacciones ha deshabilitado su soporte para transacciones de red o remotas»), la
        /// transacción quedaba muerta y la unión fallaba entera.
        /// <para>Por qué en la cadena y no (solo) con un <c>TransactionScope(Suppress)</c> alrededor de cada llamada: es una
        /// propiedad de la conexión, así que vale para TODOS los métodos (ExisteTabla, LeerDatos, LeerDatosConKits, Guardar) y
        /// para cualquier llamante de hoy o de mañana, en cualquier hilo (el trabajo en segundo plano hereda el contexto de
        /// ejecución y, con él, la transacción ambiente, incluso ya terminada), sin depender de que cada llamante se acuerde de
        /// suprimir ni de cómo se crucen el scope y los await. El Suppress de ServicioFechaEntregaAgencia se queda (también
        /// cubre la hora de corte y el aviso a Compras).</para>
        /// </summary>
        internal static string SinAlistar(string cadenaConexion)
            => new SqlConnectionStringBuilder(cadenaConexion) { Enlist = false }.ConnectionString;

        /// <summary>La cadena de <c>NestoConnection</c> (misma BD NV) con nombre de aplicación propio.</summary>
        public static RepositorioSombraModoServicioSql DesdeConfiguracion()
        {
            ConnectionStringSettings origen = ConfigurationManager.ConnectionStrings["NestoConnection"];
            if (origen == null)
            {
                throw new ConfigurationErrorsException("Falta la cadena de conexión NestoConnection");
            }
            return new RepositorioSombraModoServicioSql(new SqlConnectionStringBuilder(origen.ConnectionString)
            {
                ApplicationName = NOMBRE_APLICACION
            }.ConnectionString);
        }

        public bool ExisteTabla()
        {
            using (SqlConnection conexion = Abrir())
            using (SqlCommand comando = Comando(conexion, SQL_EXISTE_TABLA))
            {
                return Convert.ToInt32(comando.ExecuteScalar()) == 1;
            }
        }

        public DatosSombraModoServicio LeerDatos(string empresa, int? pedidoExcluir, IEnumerable<string> productos)
            => LeerDatos(empresa, pedidoExcluir, productos, conKits: false);

        /// <summary>
        /// NestoAPI#606 (kits, 13/10/26): como <see cref="LeerDatos(string, int?, IEnumerable{string})"/> y, en la MISMA conexión,
        /// los kits que contienen esos productos (<see cref="DatosSombraModoServicio.Kits"/>, con todos sus componentes) y el
        /// stock y los pendientes (sin el propio pedido) de esos kits. Para la fecha de entrega a la agencia: lo que falta en
        /// Algete puede salir desmontando un kit.
        /// </summary>
        public DatosSombraModoServicio LeerDatosConKits(string empresa, int? pedidoExcluir, IEnumerable<string> productos)
            => LeerDatos(empresa, pedidoExcluir, productos, conKits: true);

        private DatosSombraModoServicio LeerDatos(string empresa, int? pedidoExcluir, IEnumerable<string> productos, bool conKits)
        {
            var datos = new DatosSombraModoServicio();
            List<string> lista = (productos ?? Enumerable.Empty<string>())
                .Where(p => !string.IsNullOrWhiteSpace(p))
                .Select(p => p.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (!lista.Any())
            {
                return datos;
            }
            string enLista = string.Join(", ", lista.Select((p, i) => "@p" + i));
            List<string> sedes = Constantes.Sedes.ListaSedes;

            using (SqlConnection conexion = Abrir())
            {
                if (conKits)
                {
                    // NestoAPI#606 (packs montables): los componentes de los packs del pedido entran en la lectura general
                    lista = LeerKits(conexion, datos, lista, enLista, empresa, pedidoExcluir);
                    enLista = string.Join(", ", lista.Select((p, i) => "@p" + i));
                }
                Leer(conexion, SQL_STOCK, lista, enLista, empresa, pedidoExcluir, lector =>
                {
                    string producto = Cadena(lector, 0);
                    string almacen = Cadena(lector, 1);
                    int cantidad = lector.GetInt32(2);
                    ResumenStocksProductos.Sumar(datos.Resumen.StockAlmacen, ResumenStocksProductos.Clave(producto, almacen), cantidad);
                    if (almacen != null && sedes.Contains(almacen.Trim()))
                    {
                        ResumenStocksProductos.Sumar(datos.Resumen.StockSedes, ResumenStocksProductos.Clave(producto), cantidad);
                    }
                });
                Leer(conexion, SQL_PENDIENTES, lista, enLista, empresa, pedidoExcluir, lector =>
                {
                    string producto = Cadena(lector, 0);
                    int cantidad = lector.GetInt32(2);
                    ResumenStocksProductos.Sumar(datos.Resumen.PendienteEntregarAlmacen, ResumenStocksProductos.Clave(producto, Cadena(lector, 1)), cantidad);
                    ResumenStocksProductos.Sumar(datos.Resumen.PendienteEntregarTotal, ResumenStocksProductos.Clave(producto), cantidad);
                });
                Leer(conexion, SQL_REPOSICIONES, lista, enLista, empresa, pedidoExcluir, lector =>
                    ResumenStocksProductos.Sumar(datos.Resumen.PendienteReposicion, ResumenStocksProductos.Clave(Cadena(lector, 0)), lector.GetInt32(1)));
                if (conKits)
                {
                    // Promesa en riesgo (pedido 930942): de qué reposición y de qué tienda viene lo que está de camino a Algete
                    Leer(conexion, SQL_EN_CAMINO_A_ALGETE, lista, enLista, empresa, pedidoExcluir, lector =>
                    {
                        if (!lector.IsDBNull(1))
                        {
                            AnadirEnCamino(datos, Cadena(lector, 0), Convert.ToInt32(lector.GetValue(1)), Cadena(lector, 2), lector.GetInt32(3),
                                lector.IsDBNull(4) ? (DateTime?)null : lector.GetDateTime(4), Cadena(lector, 5),
                                puntual: lector.FieldCount > 6 && !lector.IsDBNull(6) && lector.GetBoolean(6));
                        }
                    });
                }
                Leer(conexion, SQL_ESTADOS, lista, enLista, empresa, pedidoExcluir, lector =>
                {
                    if (!lector.IsDBNull(1))
                    {
                        datos.Estados[ResumenStocksProductos.Clave(Cadena(lector, 0))] = lector.GetInt16(1);
                    }
                    if (!lector.IsDBNull(2))
                    {
                        datos.Nombres[ResumenStocksProductos.Clave(Cadena(lector, 0))] = Cadena(lector, 2);
                    }
                });
                var compras = new List<FilaCompraEnElAire>();
                Leer(conexion, SQL_COMPRAS, lista, enLista, empresa, pedidoExcluir, lector => compras.Add(new FilaCompraEnElAire
                {
                    Producto = Cadena(lector, 0),
                    Almacen = Cadena(lector, 1),
                    Cantidad = lector.GetInt32(2),
                    FechaRecepcion = lector.IsDBNull(3) ? (DateTime?)null : lector.GetDateTime(3),
                    Pedido = lector.GetInt32(4),
                    Empresa = Cadena(lector, 5),
                    FechaPedido = lector.IsDBNull(6) ? (DateTime?)null : lector.GetDateTime(6)
                }));
                AnadirCompras(datos, compras, DateTime.Today, ConfirmacionesPedidoCompra.Actuales);
            }
            return datos;
        }

        /// <summary>
        /// Una fila de SQL_EN_CAMINO_A_ALGETE a los datos, según el almacén de la entrada (incidencia 1688): Algete (o sin almacén, como antes
        /// del 15/12/26) → <see cref="DatosSombraModoServicio.EnCaminoAAlgete"/>; una tienda (REI, ALC) →
        /// <see cref="DatosSombraModoServicio.EnCaminoATiendas"/>; cualquier otro almacén, a ninguna (no es de las sedes: no se sabe situar). Pura.
        /// </summary>
        /// <param name="puntual">Sugerencia 1760: el traspaso es una reposición puntual (solo cuenta en lo que va a Algete).</param>
        internal static void AnadirEnCamino(DatosSombraModoServicio datos, string producto, int traspaso, string delegacion, int unidades,
            DateTime? terminada, string almacenEntrada, bool puntual = false)
        {
            string destino = almacenEntrada?.Trim().ToUpperInvariant();
            if (string.IsNullOrEmpty(destino) || destino == Constantes.Almacenes.ALGETE)
            {
                datos.EnCaminoAAlgete.Add(new ReposicionEnCaminoAlgete
                {
                    Producto = producto,
                    Traspaso = traspaso,
                    Tienda = delegacion,
                    Unidades = unidades,
                    Terminada = terminada,
                    Puntual = puntual
                });
            }
            else if (RepartidorStockFechaEntregaAgencia.TIENDAS.Contains(destino))
            {
                datos.EnCaminoATiendas.Add(new ReposicionHaciaTienda
                {
                    Producto = producto,
                    Traspaso = traspaso,
                    Origen = delegacion,
                    Tienda = destino,
                    Unidades = unidades,
                    Terminada = terminada
                });
            }
        }

        /// <summary>
        /// Las compras en el aire (SQL_COMPRAS) a los datos: lo pendiente de recibir y la fecha prevista más temprana con su pedido y empresa.
        /// Decisión de Carlos (03/12/26, pedido 931890): las de un pedido de compra de más de 6 meses (<see cref="ReglaPedidoCompraViejo"/>) NO
        /// entran, ni unidades ni fecha: para las fechas es como si no hubiera pedido al proveedor (misma estimación y mismo texto «aún no hay
        /// pedido al proveedor que lo cubra»). Este es el ÚNICO sitio donde el motor #606, el sugeridor y la sombra del modo de servicio leen
        /// las compras. Pura (las confirmaciones solo se leen si hay algún pedido viejo por fecha).
        /// </summary>
        internal static void AnadirCompras(DatosSombraModoServicio datos, IEnumerable<FilaCompraEnElAire> filas, DateTime hoy,
            Func<IReadOnlyDictionary<string, DateTime>> confirmaciones)
        {
            IReadOnlyDictionary<string, DateTime> leidas = null;
            IReadOnlyDictionary<string, DateTime> Confirmaciones() => leidas ?? (leidas = confirmaciones?.Invoke() ?? new Dictionary<string, DateTime>());
            foreach (FilaCompraEnElAire fila in filas ?? Enumerable.Empty<FilaCompraEnElAire>())
            {
                if (fila == null || !ReglaPedidoCompraViejo.CuentaParaFechas(fila.Empresa, fila.Pedido, fila.FechaPedido, hoy, Confirmaciones))
                {
                    continue;
                }
                string clave = ResumenStocksProductos.Clave(fila.Producto, fila.Almacen);
                ResumenStocksProductos.Sumar(datos.PendienteRecibir, clave, fila.Cantidad);
                if (fila.FechaRecepcion.HasValue)
                {
                    DateTime fecha = fila.FechaRecepcion.Value;
                    if (!datos.FechaPrevista.TryGetValue(clave, out DateTime actual) || fecha < actual)
                    {
                        datos.FechaPrevista[clave] = fecha;
                        // NestoAPI#606 (correo del pedido): el pedido a proveedor de esa fecha más temprana.
                        datos.PedidoCompraPrevisto[clave] = fila.Pedido;
                        // NestoAPI#853: y su empresa (la 1 o la espejo), para buscar su correo de seguimiento.
                        datos.EmpresaCompraPrevista[clave] = fila.Empresa;
                    }
                }
            }
        }

        /// <summary>
        /// NestoAPI#606 (kits): los kits con algún producto de la lista y el stock y los pendientes de esos kits (los que no
        /// están ya en la lista: esos los lee la consulta general). Solo stock y pendientes POR ALMACÉN: un kit no se compra ni
        /// se repone para esto, y no debe tocar el disponible de todas las sedes del resto de cuentas.
        /// <para>NestoAPI#606 (packs montables, 18/11/26): y las filas de los kits que comparten componente con los productos de la lista que
        /// son titulares de un kit (<see cref="DatosSombraModoServicio.KitsMontaje"/>). Devuelve la lista ampliada con los componentes de esos
        /// packs, que se leen como cualquier producto (sus tiendas, sus compras y su estado deciden la fecha del pack si faltan en Algete).</para>
        /// </summary>
        private static List<string> LeerKits(SqlConnection conexion, DatosSombraModoServicio datos, List<string> lista, string enLista, string empresa,
            int? pedidoExcluir)
        {
            Leer(conexion, SQL_KITS_MONTAJE, lista, enLista, empresa, pedidoExcluir, lector =>
            {
                int cantidad = lector.GetInt32(2);
                if (cantidad > 0)
                {
                    datos.KitsMontaje.Add(new ComponenteKitFechaEntregaAgencia { Kit = Cadena(lector, 0), Componente = Cadena(lector, 1), Cantidad = cantidad });
                }
            });
            List<string> ampliada = lista
                .Concat(datos.KitsMontaje.Where(k => lista.Contains(k.Kit, StringComparer.OrdinalIgnoreCase)).Select(k => k.Componente))
                .Where(p => !string.IsNullOrWhiteSpace(p))
                .Select(p => p.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            Leer(conexion, SQL_KITS, lista, enLista, empresa, pedidoExcluir, lector =>
            {
                int cantidad = lector.GetInt32(2);
                if (cantidad > 0)
                {
                    datos.Kits.Add(new ComponenteKitFechaEntregaAgencia { Kit = Cadena(lector, 0), Componente = Cadena(lector, 1), Cantidad = cantidad });
                }
            });
            List<string> kits = datos.Kits.Select(k => k.Kit)
                .Concat(datos.KitsMontaje.Select(k => k.Kit))
                .Where(k => !string.IsNullOrWhiteSpace(k) && !ampliada.Contains(k, StringComparer.OrdinalIgnoreCase))
                .Select(k => k.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (!kits.Any())
            {
                return ampliada;
            }
            string enListaKits = string.Join(", ", kits.Select((p, i) => "@p" + i));
            Leer(conexion, SQL_STOCK, kits, enListaKits, empresa, pedidoExcluir, lector =>
                ResumenStocksProductos.Sumar(datos.Resumen.StockAlmacen, ResumenStocksProductos.Clave(Cadena(lector, 0), Cadena(lector, 1)), lector.GetInt32(2)));
            Leer(conexion, SQL_PENDIENTES, kits, enListaKits, empresa, pedidoExcluir, lector =>
                ResumenStocksProductos.Sumar(datos.Resumen.PendienteEntregarAlmacen, ResumenStocksProductos.Clave(Cadena(lector, 0), Cadena(lector, 1)), lector.GetInt32(2)));
            return ampliada;
        }

        public void Guardar(FilaSombraModoServicio fila)
        {
            using (SqlConnection conexion = Abrir())
            using (SqlCommand comando = Comando(conexion, SQL_GUARDAR))
            {
                Texto(comando, "@origen", fila.Origen, 20);
                Texto(comando, "@empresa", fila.Empresa, 3);
                comando.Parameters.Add("@pedido", SqlDbType.Int).Value = (object)fila.Pedido ?? DBNull.Value;
                comando.Parameters.Add("@esPresupuesto", SqlDbType.Bit).Value = fila.EsPresupuesto;
                Texto(comando, "@cliente", fila.Cliente, 10);
                Texto(comando, "@contacto", fila.Contacto, 3);
                Texto(comando, "@usuario", fila.Usuario, 50);
                comando.Parameters.Add("@modoPedido", SqlDbType.TinyInt).Value = (object)fila.ModoPedido ?? DBNull.Value;
                comando.Parameters.Add("@modoColores", SqlDbType.TinyInt).Value = fila.ModoColores;
                Texto(comando, "@permitidosColores", fila.PermitidosColores, 10);
                TextoLargo(comando, "@motivoColores", fila.MotivoColores, 400);
                comando.Parameters.Add("@modoCausas", SqlDbType.TinyInt).Value = fila.ModoCausas;
                Texto(comando, "@permitidosCausas", fila.PermitidosCausas, 10);
                TextoLargo(comando, "@motivoCausas", fila.MotivoCausas, 400);
                comando.Parameters.Add("@mismoModo", SqlDbType.Bit).Value = fila.MismoModo;
                comando.Parameters.Add("@mismosPermitidos", SqlDbType.Bit).Value = fila.MismosPermitidos;
                TextoLargo(comando, "@causas", fila.Causas, -1);
                _ = comando.ExecuteNonQuery();
            }
        }

        private static void Leer(SqlConnection conexion, string plantilla, List<string> productos, string enLista, string empresa, int? pedidoExcluir,
            Action<SqlDataReader> fila)
        {
            using (SqlCommand comando = Comando(conexion, string.Format(plantilla, enLista)))
            {
                for (int i = 0; i < productos.Count; i++)
                {
                    comando.Parameters.Add("@p" + i, SqlDbType.VarChar, 15).Value = productos[i];
                }
                comando.Parameters.Add("@empresa", SqlDbType.VarChar, 3).Value = empresa ?? Constantes.Empresas.EMPRESA_POR_DEFECTO;
                comando.Parameters.Add("@espejo", SqlDbType.VarChar, 3).Value = Constantes.Empresas.EMPRESA_ESPEJO_POR_DEFECTO;
                // Sin pedido (plantilla) no hay nada que excluir: 0 no es ningún número de pedido.
                comando.Parameters.Add("@pedido", SqlDbType.Int).Value = pedidoExcluir ?? 0;
                using (SqlDataReader lector = comando.ExecuteReader())
                {
                    while (lector.Read())
                    {
                        fila(lector);
                    }
                }
            }
        }

        private SqlConnection Abrir()
        {
            var conexion = new SqlConnection(cadenaConexion);
            conexion.Open();
            return conexion;
        }

        private static SqlCommand Comando(SqlConnection conexion, string sql)
            => new SqlCommand(sql, conexion) { CommandTimeout = TIMEOUT_SEGUNDOS };

        private static string Cadena(SqlDataReader lector, int indice)
            => lector.IsDBNull(indice) ? null : lector.GetString(indice);

        private static void Texto(SqlCommand comando, string nombre, string valor, int longitud)
        {
            string recortado = valor == null ? null : (valor.Length > longitud ? valor.Substring(0, longitud) : valor);
            comando.Parameters.Add(nombre, SqlDbType.VarChar, longitud).Value = (object)recortado ?? DBNull.Value;
        }

        private static void TextoLargo(SqlCommand comando, string nombre, string valor, int longitud)
        {
            string recortado = valor == null || longitud < 0 || valor.Length <= longitud ? valor : valor.Substring(0, longitud);
            comando.Parameters.Add(nombre, SqlDbType.NVarChar, longitud).Value = (object)recortado ?? DBNull.Value;
        }
    }
}
