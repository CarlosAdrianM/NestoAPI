using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Entity;
using System.Data.SqlClient;
using System.Linq;
using System.Threading.Tasks;
using NestoAPI.Infraestructure.Exceptions;
using NestoAPI.Models;
using NestoAPI.Models.Informes;
using NestoAPI.Models.Informes.SaldoCuenta555;

namespace NestoAPI.Infraestructure.Informes
{
    public class InformesService : IInformesService
    {
        private readonly NVEntities db;

        public InformesService()
        {
            db = new NVEntities();
        }

        internal InformesService(NVEntities db)
        {
            this.db = db;
        }

        // NestoAPI#350: el cálculo vive en GestorBalances (parser de fórmulas de LinBalance +
        // evaluación contra el mayor); aquí solo se orquesta con el contexto del servicio.
        public async Task<BalanceInformeDTO> LeerBalanceAsync(string empresa, string numero, DateTime desde, DateTime hasta)
        {
            return await new GestorBalances(db)
                .CalcularAsync(empresa, numero, desde, hasta)
                .ConfigureAwait(false);
        }

        // NestoAPI#658: la consulta y el cálculo viven en GestorFacturacionTienda (único punto de cálculo).
        public async Task<FacturacionTiendaDTO> LeerFacturacionTiendaAsync(string tienda, DateTime desde, DateTime hasta)
        {
            List<FacturaTiendaDTO> filas = await db.Database
                .SqlQuery<FacturaTiendaDTO>(GestorFacturacionTienda.SQL_FACTURACION_TIENDA, GestorFacturacionTienda.Parametros(tienda, desde, hasta))
                .ToListAsync()
                .ConfigureAwait(false);
            // NestoAPI#874: la dirección (de la ficha, empresa 1, como en la consulta) con la Dirección 2, UNA consulta. Si la consulta
            // cayó a la dirección fiscal de la factura (sin ficha), no hay fila y queda como estaba.
            Clientes.DireccionCompletaCliente.RellenarPorEmpresa(db, filas, f => Constantes.Empresas.EMPRESA_POR_DEFECTO, f => f.Cliente,
                f => f.Contacto, f => f.Direccion, (f, d) => f.Direccion = d);
            return GestorFacturacionTienda.Construir(filas, tienda, desde, hasta);
        }

        // NestoAPI#719: una sola consulta agregada en SQL por año y mes (nada de líneas en memoria).
        public async Task<FacturacionTiendaAnualDTO> LeerFacturacionTiendaAnualAsync(string tienda, DateTime hasta, int aniosAnteriores)
        {
            List<FilaMesFacturacionTiendaDTO> filas = await db.Database
                .SqlQuery<FilaMesFacturacionTiendaDTO>(GestorFacturacionTienda.SQL_FACTURACION_TIENDA_ANUAL,
                    GestorFacturacionTienda.ParametrosAnual(tienda, hasta, aniosAnteriores))
                .ToListAsync()
                .ConfigureAwait(false);
            return GestorFacturacionTienda.ConstruirAnual(filas, tienda, hasta, aniosAnteriores);
        }

        // NestoAPI#886: una sola consulta por almacén y periodo (ExtractoProducto + la ficha del producto); la regla, en GestorAltasBajasTienda.
        public async Task<AltasBajasTiendaDTO> LeerAltasBajasTiendaAsync(string almacen, DateTime desde, DateTime hasta)
        {
            List<FilaAltaBajaTiendaDTO> filas = await db.Database
                .SqlQuery<FilaAltaBajaTiendaDTO>(GestorAltasBajasTienda.SQL_ALTAS_BAJAS_TIENDA, GestorAltasBajasTienda.Parametros(almacen, desde, hasta))
                .ToListAsync()
                .ConfigureAwait(false);
            return GestorAltasBajasTienda.Construir(filas, almacen, desde, hasta);
        }

        // NestoAPI#893: una sola consulta agregada (almacén, mes, producto y diario) para el año; la regla, en GestorPerdidaDesconocida.
        public async Task<PerdidaDesconocidaDTO> LeerPerdidaDesconocidaAsync(DateTime hasta)
        {
            DateTime desde = new DateTime(hasta.Year, 1, 1);
            List<FilaPerdidaDesconocidaDTO> filas = await db.Database
                .SqlQuery<FilaPerdidaDesconocidaDTO>(GestorPerdidaDesconocida.SQL_PERDIDA_DESCONOCIDA, GestorPerdidaDesconocida.Parametros(desde, hasta))
                .ToListAsync()
                .ConfigureAwait(false);
            return GestorPerdidaDesconocida.Construir(filas, hasta);
        }

        /// <summary>
        /// ELMAH 30/11/26: el resumen de ventas del 01/01 al 30/11/2026 (solo facturas) agotó los 30 s por defecto de EF y dio 500; la
        /// misma petición 4 s después tardó 5,5 s (caché caliente) y con un mes tarda menos de un segundo. Esta consulta, 120 s.
        /// </summary>
        internal const int TIEMPO_ESPERA_RESUMEN_VENTAS = 120;

        /// <summary>
        /// ¿El error es un tiempo de espera agotado de SQL? SqlException -2 o, debajo, la Win32Exception 258 («Tiempo de espera de la
        /// operación de espera agotado»), en cualquier punto de la cadena.
        /// </summary>
        internal static bool EsTiempoDeEspera(Exception ex)
        {
            for (Exception e = ex; e != null; e = e.InnerException)
            {
                if ((e is SqlException sql && sql.Number == -2)
                    || (e is System.ComponentModel.Win32Exception win32 && win32.NativeErrorCode == 258))
                {
                    return true;
                }
            }
            return false;
        }

        /// <summary>
        /// Ejecuta <paramref name="consulta"/> con al menos <paramref name="segundos"/> de tiempo de espera y deja el del contexto como
        /// estaba (también si falla): el resto de consultas del contexto siguen con el suyo. Si ya era mayor, no se baja.
        /// </summary>
        internal static async Task<T> ConTiempoDeEsperaAsync<T>(Func<int?> leer, Action<int?> poner, int segundos, Func<Task<T>> consulta)
        {
            int? anterior = leer();
            poner(Math.Max(anterior ?? 0, segundos));
            try
            {
                return await consulta().ConfigureAwait(false);
            }
            finally
            {
                poner(anterior);
            }
        }

        public async Task<List<ResumenVentasDTO>> LeerResumenVentasAsync(DateTime fechaDesde, DateTime fechaHasta, bool soloFacturas)
        {
            SqlParameter fechaDesdeParam = new SqlParameter("@FechaDesde", SqlDbType.DateTime)
            {
                Value = fechaDesde
            };
            SqlParameter fechaHastaParam = new SqlParameter("@FechaHasta", SqlDbType.DateTime)
            {
                Value = fechaHasta
            };
            SqlParameter soloFacturasParam = new SqlParameter("@soloFacturas", SqlDbType.Bit)
            {
                Value = soloFacturas
            };

            return await ConTiempoDeEsperaAsync(() => db.Database.CommandTimeout, t => db.Database.CommandTimeout = t, TIEMPO_ESPERA_RESUMEN_VENTAS,
                () => db.Database
                    .SqlQuery<ResumenVentasDTO>(
                        "prdInformeResumenVentas @FechaDesde, @FechaHasta, @soloFacturas",
                        fechaDesdeParam, fechaHastaParam, soloFacturasParam)
                    .ToListAsync()).ConfigureAwait(false);
        }

        // Sugerencia 1533 (01/12/26): solo la parte de Unión Láser, con el mismo tiempo de espera que el oficial.
        public async Task<List<VentaUnionLaserDTO>> LeerResumenVentasUnionLaserAsync(DateTime fechaDesde, DateTime fechaHasta, bool soloFacturas)
        {
            return await ConTiempoDeEsperaAsync(() => db.Database.CommandTimeout, t => db.Database.CommandTimeout = t, TIEMPO_ESPERA_RESUMEN_VENTAS,
                () => db.Database
                    .SqlQuery<VentaUnionLaserDTO>(GestorResumenVentasUnionLaser.SQL_UNION_LASER,
                        GestorResumenVentasUnionLaser.Parametros(fechaDesde, fechaHasta, soloFacturas))
                    .ToListAsync()).ConfigureAwait(false);
        }

        public async Task<List<ControlPedidosDTO>> LeerControlPedidosAsync()
        {
            return await db.Database
                .SqlQuery<ControlPedidosDTO>("prdInformeControlPedidos")
                .ToListAsync()
                .ConfigureAwait(false);
        }

        public async Task<List<DetalleRapportsDTO>> LeerDetalleRapportsAsync(DateTime fechaDesde, DateTime fechaHasta, string listaVendedores)
        {
            SqlParameter fechaDesdeParam = new SqlParameter("@FechaDesde", SqlDbType.DateTime)
            {
                Value = fechaDesde
            };
            SqlParameter fechaHastaParam = new SqlParameter("@FechaHasta", SqlDbType.DateTime)
            {
                Value = fechaHasta
            };
            SqlParameter listaVendedoresParam = new SqlParameter("@ListaVendedores", SqlDbType.NVarChar)
            {
                Value = listaVendedores ?? string.Empty
            };

            return await db.Database
                .SqlQuery<DetalleRapportsDTO>(
                    "prdInformeRapportEstado9 @FechaDesde, @FechaHasta, @ListaVendedores",
                    fechaDesdeParam, fechaHastaParam, listaVendedoresParam)
                .ToListAsync()
                .ConfigureAwait(false);
        }

        public async Task<List<ExtractoContableDTO>> LeerExtractoContableAsync(string empresa, string cuenta, DateTime fechaDesde, DateTime fechaHasta)
        {
            const string sql = @"
                SELECT
                    [Nº Orden] Id,
                    Empresa,
                    Delegación Delegacion,
                    FormaVenta,
                    Fecha,
                    [Nº Documento] Documento,
                    Concepto,
                    Debe,
                    Haber,
                    Asiento,
                    ISNULL((
                        SELECT SUM(Debe - Haber)
                        FROM Contabilidad
                        WHERE [Nº Cuenta] = @Cuenta
                        AND Fecha < @FechaDesde
                        AND Empresa = @Empresa
                    ), 0)
                    + SUM(Debe - Haber) OVER (ORDER BY Fecha, [Nº Orden]) AS Saldo
                FROM Contabilidad
                WHERE [Nº Cuenta] = @Cuenta
                AND Fecha >= @FechaDesde AND Fecha < DATEADD(dd, 1, @FechaHasta)
                AND Empresa = @Empresa";

            return await db.Database
                .SqlQuery<ExtractoContableDTO>(sql,
                    new SqlParameter("@Empresa", SqlDbType.NVarChar) { Value = empresa },
                    new SqlParameter("@Cuenta", SqlDbType.NVarChar) { Value = cuenta },
                    new SqlParameter("@FechaDesde", SqlDbType.DateTime) { Value = fechaDesde },
                    new SqlParameter("@FechaHasta", SqlDbType.DateTime) { Value = fechaHasta })
                .ToListAsync()
                .ConfigureAwait(false);
        }

        /// <summary>
        /// NestoAPI#739 (MisCobros del reparto propio): el saldo (Debe − Haber) de la cuenta antes de <paramref name="fecha"/>, el mismo
        /// que suma <see cref="LeerExtractoContableAsync"/> como saldo inicial.
        /// </summary>
        public async Task<decimal> LeerSaldoContableAnteriorAsync(string empresa, string cuenta, DateTime fecha)
        {
            const string sql = @"
                SELECT ISNULL(SUM(Debe - Haber), 0)
                FROM Contabilidad
                WHERE [Nº Cuenta] = @Cuenta
                AND Fecha < @Fecha
                AND Empresa = @Empresa";

            List<decimal> saldo = await db.Database
                .SqlQuery<decimal>(sql,
                    new SqlParameter("@Empresa", SqlDbType.NVarChar) { Value = empresa },
                    new SqlParameter("@Cuenta", SqlDbType.NVarChar) { Value = cuenta },
                    new SqlParameter("@Fecha", SqlDbType.DateTime) { Value = fecha })
                .ToListAsync()
                .ConfigureAwait(false);
            return saldo.FirstOrDefault();
        }

        public async Task<List<UbicacionesInventarioDTO>> LeerUbicacionesInventarioAsync(string empresa)
        {
            const string sql = @"
                SELECT Pasillo, Fila, Columna, rtrim(p.número) Producto, p.codbarras CodigoBarras,
                    rtrim(p.nombre) Nombre, p.tamaño Tamanno, p.UnidadMedida, p.Familia
                FROM ubicaciones u INNER JOIN productos p
                    ON p.empresa = @Empresa AND u.numero = p.numero
                WHERE u.estado = 0
                GROUP BY pasillo, fila, columna, p.número, p.codbarras, p.nombre, p.tamaño, p.unidadmedida, p.familia
                ORDER BY pasillo, columna, fila, p.número, p.codbarras, p.nombre, p.tamaño, p.unidadmedida, p.familia";

            return await db.Database
                .SqlQuery<UbicacionesInventarioDTO>(sql,
                    new SqlParameter("@Empresa", SqlDbType.NVarChar) { Value = empresa ?? "1" })
                .ToListAsync()
                .ConfigureAwait(false);
        }

        public async Task<List<KitsQueSePuedenMontarDTO>> LeerKitsQueSePuedenMontarAsync(string empresa, string fecha, string almacen, string filtroRutas)
        {
            var lista = await db.Database
                .SqlQuery<KitsQueSePuedenMontarDTO>(
                    "prdInformeKitsQueSePuedenMontar @Empresa, @Fecha, @Almacen, @FiltroRutas",
                    new SqlParameter("@Empresa", empresa),
                    new SqlParameter("@Fecha", fecha),
                    new SqlParameter("@Almacen", almacen),
                    new SqlParameter("@FiltroRutas", filtroRutas))
                .ToListAsync()
                .ConfigureAwait(false);

            // Trim replica el comportamiento del Model original para no romper el RDLC.
            foreach (var k in lista)
            {
                k.Tipo = k.Tipo?.Trim();
                k.Kit = k.Kit?.Trim();
                k.Nombre = k.Nombre?.Trim();
                k.CodigoBarras = k.CodigoBarras?.Trim();
            }
            return lista;
        }

        public async Task<List<MontarKitProductosDTO>> LeerMontarKitProductosAsync(int traspaso)
        {
            const string sql = @"
                SELECT rtrim(p.Número) Producto, rtrim(p.Nombre) Nombre, p.Tamaño Tamanno,
                    rtrim(p.UnidadMedida) UnidadMedida, rtrim(p.familia) Familia, Cantidad,
                    rtrim(Pasillo) Pasillo, rtrim(Fila) Fila, rtrim(Columna) Columna,
                    rtrim(CodBarras) CodigoBarras
                FROM Ubicaciones u INNER JOIN Productos p
                    ON u.Empresa IN ('1', '3') AND p.Empresa = '1' AND u.Número = p.Número
                WHERE nºtraspaso = @Traspaso AND u.Estado = -102
                ORDER BY [nºorden]";

            return await db.Database
                .SqlQuery<MontarKitProductosDTO>(sql,
                    new SqlParameter("@Traspaso", SqlDbType.Int) { Value = traspaso })
                .ToListAsync()
                .ConfigureAwait(false);
        }

        public async Task<List<PickingDTO>> LeerPickingAsync(int picking, string empresa = "1", int personas = 1)
        {
            // El SP prdInformePickingAgrupado devuelve columnas con acentos/ñ (NºProducto,
            // Tamaño, ProveedorProducto, CodBarras, NombreSubGrupo). SqlQuery<T> no acepta
            // mapeo por atributos con esos caracteres, así que usamos un DTO intermedio y
            // lo proyectamos al DTO limpio que consume el RDLC.
            var crudo = await db.Database
                .SqlQuery<PickingAntiguoDTO>(
                    "prdInformePickingAgrupado @empresa, @picking, @personas",
                    new SqlParameter("@empresa", SqlDbType.NVarChar) { Value = empresa ?? "1" },
                    new SqlParameter("@picking", SqlDbType.Int) { Value = picking },
                    new SqlParameter("@personas", SqlDbType.Int) { Value = personas })
                .ToListAsync()
                .ConfigureAwait(false);

            return crudo.Select(p => new PickingDTO
            {
                Proveedor = p.ProveedorProducto?.Trim(),
                Producto = p.NºProducto?.Trim(),
                CodigoBarras = p.CodBarras?.Trim(),
                Descripcion = p.Descripcion?.Trim(),
                Tamanno = p.Tamaño,
                UnidadMedida = p.UnidadMedida?.Trim(),
                Subgrupo = p.NombreSubGrupo?.Trim(),
                Cantidad = p.Cantidad,
                CantidadCajas = p.CantidadCajas,
                Pasillo = p.Pasillo,
                Fila = p.Fila,
                Columna = p.Columna
            }).ToList();
        }

        public async Task<int> LeerUltimoPickingAsync()
        {
            return await db.LinPedidoVtas
                .MaxAsync(p => (int)p.Picking)
                .ConfigureAwait(false);
        }

        /// <summary>
        /// NestoAPI#405: red de seguridad ANTES de imprimir el packing.
        ///
        /// El SP suma las ubicaciones reservadas de cada línea, así que una línea con ubicaciones
        /// de más sale en la hoja con más cantidad de la pedida y el almacén sirve de más sin que
        /// nadie lo note (pasó el 25/08/2026 con el picking 99327: 14 líneas al doble). Tener
        /// reservado MÁS de lo pedido no es legítimo en ningún caso, así que aquí se para.
        ///
        /// Se compara solo el exceso, nunca el defecto: una línea con "Recoger" o servida a
        /// medias tiene menos ubicado que pedido y es perfectamente normal.
        ///
        /// Quedan fuera dos cosas que no se pueden comparar contra ubicaciones:
        ///
        /// 1. Los productos ficticios (el cupón "TiCKET", por ejemplo): no tienen stock ni se
        ///    ubican, así que no hay nada que cuadrar.
        /// 2. Las cantidades negativas, ficticias o no. El tope es Max(pedido, 0), no el pedido
        ///    a secas, porque con -1 pedidas hasta 0 reservadas sería "más de lo pedido". Además
        ///    del cupón, hay devoluciones metidas como línea negativa de un producto REAL
        ///    (5 en lo que va de 2026, p.ej. el 12633 con -3 del pedido 924672), que el filtro
        ///    de ficticios no cubre.
        ///
        /// El 28/08/2026 esto bloqueó el picking 99357 por el cupón del pedido 924947.
        /// </summary>
        internal static List<string> ErroresDeUbicacionesDelPicking(
            IEnumerable<LineaConUbicaciones> lineas)
        {
            return lineas
                .Where(l => !l.EsFicticio && l.Ubicado > Math.Max(l.Pedido, 0))
                .Select(l => $"pedido {l.Pedido_} línea {l.Producto?.Trim()}: pedidas {l.Pedido}, reservadas {l.Ubicado}")
                .ToList();
        }

        internal class LineaConUbicaciones
        {
            public int Pedido_ { get; set; }
            public string Producto { get; set; }
            public int Pedido { get; set; }
            public int Ubicado { get; set; }
            public bool EsFicticio { get; set; }
        }

        private async Task ComprobarUbicacionesDelPickingAsync(int picking)
        {
            List<LineaConUbicaciones> lineas = await db.LinPedidoVtas
                .Where(l => l.Picking == picking && l.TipoLinea == Constantes.TiposLineaVenta.PRODUCTO)
                .Select(l => new LineaConUbicaciones
                {
                    Pedido_ = l.Número,
                    Producto = l.Producto,
                    Pedido = (int)l.Cantidad,
                    // Subconsulta y no un join: si el producto no apareciera en Productos, esto
                    // da false y la línea se sigue comprobando. Con un join se caería del
                    // chequeo sin que nadie se entere, que es justo lo que no queremos.
                    EsFicticio = db.Productos
                        .Any(prod => prod.Empresa == l.Empresa && prod.Número == l.Producto && prod.Ficticio),
                    Ubicado = db.Ubicaciones
                        .Where(u => u.NºOrdenVta == l.Nº_Orden && u.Estado == Constantes.Ubicaciones.RESERVADO_PICKING)
                        .Select(u => (int?)u.Cantidad)
                        .DefaultIfEmpty(0)
                        .Sum() ?? 0
                })
                .ToListAsync()
                .ConfigureAwait(false);

            List<string> errores = ErroresDeUbicacionesDelPicking(lineas);
            if (errores.Count == 0)
            {
                return;
            }

            throw new NestoBusinessException(
                $"El picking {picking} tiene líneas con más unidades reservadas de las pedidas, así que la " +
                $"hoja saldría con cantidades de más. NO se sirve hasta revisarlo. Líneas: {string.Join("; ", errores)}.")
            {
                // Esta SÍ va a ELMAH aunque sea de negocio: significa que algo ha dejado las
                // ubicaciones descuadradas y hay que enterarse en el momento.
                RegistrarEnLog = true
            };
        }

        public async Task<List<PackingDTO>> LeerPackingAsync(int picking, int personas = 1)
        {
            await ComprobarUbicacionesDelPickingAsync(picking).ConfigureAwait(false);

            // El SP prdInformePicking devuelve 26 columnas mezclando cabecera y líneas
            // con acentos/ñ (Número, NºCliente, NºProducto, Tamaño). El DTO conserva
            // esos nombres porque el RDLC (Packing.rdlc) bindea por nombre exacto.
            var lista = await db.Database
                .SqlQuery<PackingDTO>(
                    "prdInformePicking @Picking, @Personas",
                    new SqlParameter("@Picking", SqlDbType.Int) { Value = picking },
                    new SqlParameter("@Personas", SqlDbType.Int) { Value = personas })
                .ToListAsync()
                .ConfigureAwait(false);

            foreach (var item in lista)
            {
                item.ProveedorProducto = item.ProveedorProducto?.Trim();
                item.NºProducto = item.NºProducto?.Trim();
                item.CodBarras = item.CodBarras?.Trim();
                item.UnidadMedida = item.UnidadMedida?.Trim();
                item.Ampliacion = item.Ampliacion?.Trim();
                item.Aviso = item.Aviso?.Trim();
                item.ComentarioPicking = item.ComentarioPicking?.Trim();
                item.CodPostal = item.CodPostal?.Trim();
                item.Descripcion = item.Descripcion?.Trim();
                item.Direccion = item.Direccion?.Trim();
                item.NombreSubGrupo = item.NombreSubGrupo?.Trim();
                item.NºCliente = item.NºCliente?.Trim();
                item.Poblacion = item.Poblacion?.Trim();
                item.Telefono = item.Telefono?.Trim();
            }
            CompletarDireccion2Packing(picking, lista);
            return lista;
        }

        /// <summary>
        /// Sugerencia 1696: el aviso del comentario de picking repetido para la hoja de packing, con LA regla común
        /// (<see cref="PreparacionAlmacen.ReglaAvisoComentarioRepetido"/>). Una consulta corta y solo de los pedidos con comentario (sin
        /// comentario no consulta nada). PackingDTO no lo lleva: lo materializa el SP con SqlQuery, que pide una columna por propiedad.
        /// </summary>
        public async Task<Dictionary<int, string>> LeerAvisosComentarioPackingAsync(int picking, List<PackingDTO> lineas)
        {
            var avisos = new Dictionary<int, string>();
            try
            {
                Dictionary<int, string> comentarios = (lineas ?? new List<PackingDTO>())
                    .Where(l => l != null && !string.IsNullOrWhiteSpace(l.ComentarioPicking))
                    .GroupBy(l => l.Número)
                    .ToDictionary(g => g.Key, g => g.First().ComentarioPicking);
                if (comentarios.Count == 0)
                {
                    return avisos;
                }
                Dictionary<int, DateTime?> entregas = await PedidosVenta.ReglaEntregaAnterior
                    .LeerUltimasEntregasAsync(db.Database, picking, comentarios.Keys).ConfigureAwait(false);
                foreach (KeyValuePair<int, string> comentario in comentarios)
                {
                    string aviso = PreparacionAlmacen.ReglaAvisoComentarioRepetido.Texto(comentario.Value, comentario.Key, entregas);
                    if (aviso != null)
                    {
                        avisos[comentario.Key] = aviso;
                    }
                }
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"[Packing 1696] Picking {picking}: no se ha podido leer si los comentarios ya salieron en otra entrega; la hoja sale sin ese aviso. {ex.Message}", ex));
            }
            return avisos;
        }

        internal const string SQL_EMPRESAS_PEDIDOS_PICKING = @"
            SELECT DISTINCT RTRIM(Empresa) AS Empresa, [Número] AS Pedido FROM LinPedidoVta WITH (NOLOCK) WHERE Picking = @p0";

        private class EmpresaPedidoPicking
        {
            public string Empresa { get; set; }
            public int Pedido { get; set; }
        }

        /// <summary>
        /// NestoAPI#874: el packing en PDF sale de prdInformePicking, que trae la Dirección de la ficha sin la Dirección 2 (columnas fuera
        /// del EDMX; el SP no se toca). Se completa aquí: la empresa de cada pedido en UNA consulta y la Dirección 2 de los clientes en
        /// otra por empresa. Si algo falla, la dirección de siempre (nunca rompe el packing).
        /// </summary>
        private void CompletarDireccion2Packing(int picking, List<PackingDTO> lista)
        {
            if (lista == null || lista.Count == 0)
            {
                return;
            }
            Dictionary<int, string> empresas;
            try
            {
                empresas = db.Database.SqlQuery<EmpresaPedidoPicking>(SQL_EMPRESAS_PEDIDOS_PICKING, picking).ToList()
                    .GroupBy(e => e.Pedido).ToDictionary(g => g.Key, g => g.First().Empresa);
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"[Packing #874] Picking {picking}: no se han podido leer las empresas de los pedidos; el packing sale sin la dirección 2. {ex.Message}", ex));
                return;
            }
            CompletarDireccion2Packing(lista, p => empresas.TryGetValue(p, out string e) ? e : null,
                (empresa, clientes) => Clientes.Direccion2ClienteSql.LeerDeClientes(db, empresa, clientes, Clientes.Direccion2ClienteSql.PARA_PANTALLA));
        }

        /// <summary>NestoAPI#874 (pura con sus lectores): Direccion = Dirección + «, » + Dirección 2 de cada línea, por empresa del pedido.</summary>
        internal static void CompletarDireccion2Packing(List<PackingDTO> lista, Func<int, string> empresaDelPedido,
            Func<string, IEnumerable<string>, Dictionary<string, Clientes.Direccion2Contacto>> leer)
        {
            foreach (IGrouping<string, PackingDTO> porEmpresa in lista.Where(l => l != null)
                .GroupBy(l => empresaDelPedido(l.Número) ?? Constantes.Empresas.EMPRESA_POR_DEFECTO))
            {
                Dictionary<string, Clientes.Direccion2Contacto> filas = leer(porEmpresa.Key, porEmpresa.Select(l => l.NºCliente));
                Clientes.DireccionCompletaCliente.Rellenar(porEmpresa, filas, l => l.NºCliente, l => l.Contacto, l => l.Direccion,
                    (l, d) => l.Direccion = d);
            }
        }

        private class PickingAntiguoDTO
        {
            public string ProveedorProducto { get; set; }
            public string NºProducto { get; set; }
            public string CodBarras { get; set; }
            public string Descripcion { get; set; }
            public short? Tamaño { get; set; }
            public string UnidadMedida { get; set; }
            public string NombreSubGrupo { get; set; }
            public int Cantidad { get; set; }
            public int CantidadCajas { get; set; }
            public string Pasillo { get; set; }
            public string Fila { get; set; }
            public string Columna { get; set; }
        }

        // Sugerencia 789 (Alfredo, 27/10/26): dos envíos al mismo cliente y dirección con los mismos bultos (11121, pedidos
        // 929302 y 929365, 1 bulto cada uno) salían como una sola línea con 1 bulto, porque Bultos y Reembolso iban en el
        // GROUP BY en vez de sumarse. Lo correcto es lo que enseña la pantalla: 2 bultos de ese cliente.
        internal const string SQL_MANIFIESTO_AGENCIA = @"
                SELECT rtrim(e.Cliente) Cliente, rtrim(e.Contacto) Contacto, rtrim(e.Nombre) Nombre,
                    rtrim(e.Direccion) Direccion, rtrim(e.CodPostal) CodigoPostal, rtrim(e.Poblacion) Poblacion,
                    rtrim(e.Provincia) Provincia, CAST(SUM(e.Bultos) AS smallint) Bultos, SUM(e.Reembolso) Reembolso,
                    rtrim(e.Telefono) TelefonoFijo, rtrim(e.Movil) TelefonoMovil, rtrim(e.Observaciones) Observaciones,
                    p.Ruta Ruta
                FROM enviosagencia e
                -- Sugerencia 1257 (Alfredo, 13/11/26): la ruta es la del pedido del envío. El envío va en la empresa de la
                -- agencia y su pedido puede ser de otra (la 3): se busca por número, prefiriendo la misma empresa.
                OUTER APPLY (SELECT TOP 1 rtrim(c.Ruta) Ruta FROM CabPedidoVta c
                             WHERE c.Número = e.Pedido
                             ORDER BY CASE WHEN c.Empresa = e.Empresa THEN 0 ELSE 1 END) p
                WHERE e.empresa = @Empresa AND e.estado = 1 AND e.agencia = @Agencia
                    AND (CAST(e.Fecha AS DATE) = CAST(@Fecha AS DATE)
                        -- Sugerencia 1257 (Alfredo, 16/11/26): en el reparto propio, también lo de días anteriores que sigue sin
                        -- entregar (lo lleva en la furgoneta: 250948 del 13/11 y 250907 del 12/11 no salían). 30 días como tope.
                        -- 14 = Constantes.Agencias.AGENCIA_REPARTO_PROPIO.
                        OR (e.agencia = 14
                            AND CAST(e.Fecha AS DATE) < CAST(@Fecha AS DATE)
                            AND CAST(e.Fecha AS DATE) >= DATEADD(day, -30, CAST(@Fecha AS DATE))))
                GROUP BY e.nombre, e.Direccion, e.CodPostal, e.Poblacion, e.Provincia, e.Telefono,
                    e.observaciones, e.cliente, e.contacto, e.Movil, p.Ruta";

        public async Task<List<ManifiestoAgenciaDTO>> LeerManifiestoAgenciaAsync(string empresa, int agencia, DateTime fecha)
        {
            return await db.Database
                .SqlQuery<ManifiestoAgenciaDTO>(SQL_MANIFIESTO_AGENCIA,
                    new SqlParameter("@Empresa", SqlDbType.NVarChar) { Value = empresa },
                    new SqlParameter("@Agencia", SqlDbType.Int) { Value = agencia },
                    new SqlParameter("@Fecha", SqlDbType.DateTime) { Value = fecha.Date })
                .ToListAsync()
                .ConfigureAwait(false);
        }

        public async Task<string> LeerNombreAgenciaAsync(int agencia)
        {
            string nombre = await db.AgenciasTransportes
                .Where(a => a.Numero == agencia)
                .Select(a => a.Nombre)
                .FirstOrDefaultAsync()
                .ConfigureAwait(false);
            return nombre?.Trim() ?? string.Empty;
        }

        // NestoAPI#353: los efectos del informe son los PAGOS del extracto (nacen con el nº de
        // remesa al contabilizarla, ver CrearRemesaService) — mismo criterio de selección que
        // prdCrearRemesaIso20022. NestoAPI#358: el informe agrupa por e.Asiento (un asiento = un
        // abono del banco), y la fecha que pinta es e.Fecha (día de valor del apunte, #345), NO
        // e.FechaVto (el vencimiento de la factura, que prdLiquidar copia al pago y varía por
        // efecto — agrupar por él partía la 10902 en dos grupos con una sola fecha de cargo). En
        // "respetar vencimientos" salen N asientos (N abonos, aunque compartan día de valor); en
        // modo forzado, uno solo. Se traen Fecha y Asiento; se ordena por fecha y asiento.
        public async Task<RemesaInformeDTO> LeerRemesaAsync(string empresa, int remesa)
        {
            const string sqlCabecera = @"
                SELECT r.Número Numero, r.Fecha, rtrim(emp.Nombre) Empresa, rtrim(b.Descripción) Banco,
                    UPPER(REPLACE(b.Pais + b.DC_IBAN + b.Entidad + b.Sucursal + b.DC + b.[Nº Cuenta], ' ', '')) IbanAbono
                FROM Remesas r
                INNER JOIN Bancos b ON b.Empresa = r.Empresa AND b.Número = r.Banco
                INNER JOIN Empresas emp ON emp.Número = r.Empresa
                WHERE r.Empresa = @Empresa AND r.Número = @Remesa";

            List<CabeceraRemesaDTO> cabeceras = await db.Database
                .SqlQuery<CabeceraRemesaDTO>(sqlCabecera,
                    new SqlParameter("@Empresa", SqlDbType.NVarChar) { Value = empresa },
                    new SqlParameter("@Remesa", SqlDbType.Int) { Value = remesa })
                .ToListAsync()
                .ConfigureAwait(false);
            CabeceraRemesaDTO cabecera = cabeceras.FirstOrDefault();
            if (cabecera == null)
            {
                return null;
            }

            const string sqlEfectos = @"
                SELECT rtrim(e.Número) Cliente, rtrim(cl.Nombre) Nombre, rtrim(e.[Nº Documento]) Documento,
                    rtrim(e.Efecto) Efecto,
                    UPPER(REPLACE(ISNULL(cc.Pais,'') + ISNULL(cc.DC_IBAN,'') + ISNULL(cc.Entidad,'')
                        + ISNULL(cc.Oficina,'') + ISNULL(cc.DC,'') + ISNULL(cc.[Nº Cuenta],''), ' ', '')) Iban,
                    -e.Importe Importe, e.Fecha FechaCargo, e.Asiento Asiento
                FROM ExtractoCliente e
                INNER JOIN Clientes cl
                    ON cl.Empresa = e.Empresa AND cl.[Nº Cliente] = e.Número AND cl.Contacto = e.Contacto
                LEFT JOIN CCC cc
                    ON cc.Empresa = e.Empresa AND cc.Cliente = e.Número AND cc.Contacto = e.Contacto AND cc.Número = e.CCC
                WHERE e.Empresa = @Empresa AND e.Remesa = @Remesa AND e.TipoApunte = @TipoPago
                ORDER BY e.Fecha, e.Asiento, e.Número";

            List<RemesaInformeEfectoDTO> efectos = await db.Database
                .SqlQuery<RemesaInformeEfectoDTO>(sqlEfectos,
                    new SqlParameter("@Empresa", SqlDbType.NVarChar) { Value = empresa },
                    new SqlParameter("@Remesa", SqlDbType.Int) { Value = remesa },
                    new SqlParameter("@TipoPago", SqlDbType.NVarChar) { Value = Constantes.TiposExtractoCliente.PAGO })
                .ToListAsync()
                .ConfigureAwait(false);

            return new RemesaInformeDTO
            {
                Numero = cabecera.Numero,
                Fecha = cabecera.Fecha,
                Empresa = cabecera.Empresa,
                Banco = cabecera.Banco,
                IbanAbono = cabecera.IbanAbono,
                Efectos = efectos
            };
        }

        private class CabeceraRemesaDTO
        {
            public int Numero { get; set; }
            public DateTime Fecha { get; set; }
            public string Empresa { get; set; }
            public string Banco { get; set; }
            public string IbanAbono { get; set; }
        }

        public async Task<PedidoCompraInformeDTO> LeerPedidoCompraAsync(string empresa, int pedido)
        {
            const string sqlCabecera = @"
                SELECT c.Número Id, rtrim(NºProveedor) Proveedor, rtrim(p.Nombre) Nombre,
                    rtrim(p.Dirección) Direccion, rtrim(p.CodPostal) CodigoPostal,
                    rtrim(p.Población) Poblacion, rtrim(p.Provincia) Provincia,
                    rtrim(p.Teléfono) Telefono, rtrim(p.[CIF/NIF]) Cif, c.Fecha, p.PedidoValorado
                FROM CabPedidoCmp c
                INNER JOIN Proveedores p
                    ON c.Empresa = p.Empresa AND c.NºProveedor = p.Número AND c.Contacto = p.Contacto
                WHERE c.Empresa = @Empresa AND c.Número = @Pedido";

            var cabeceras = await db.Database
                .SqlQuery<PedidoCompraInformeDTO>(sqlCabecera,
                    new SqlParameter("@Empresa", SqlDbType.NVarChar) { Value = empresa },
                    new SqlParameter("@Pedido", SqlDbType.Int) { Value = pedido })
                .ToListAsync()
                .ConfigureAwait(false);

            var pedidoCompra = cabeceras.FirstOrDefault();
            if (pedidoCompra == null) return null;

            const string sqlLineas = @"
                SELECT rtrim(p.ReferenciaProv) SuReferencia, rtrim(l.Producto) NuestraReferencia,
                    rtrim(l.Texto) Descripcion, d.Tamaño Tamanno, rtrim(d.UnidadMedida) UnidadMedida,
                    l.Cantidad, l.Precio PrecioUnitario, l.SumaDescuentos, l.BaseImponible,
                    l.Bruto, l.DescuentoPP
                FROM LinPedidoCmp l
                LEFT JOIN Productos d ON l.Empresa = d.Empresa AND l.Producto = d.Número
                LEFT JOIN ProveedoresProducto p
                    ON l.Empresa = p.Empresa AND l.Producto = p.[Nº Producto] AND p.[Nº Proveedor] = @Proveedor
                WHERE l.Empresa = @Empresa AND l.Número = @Pedido
                ORDER BY l.NºOrden";

            pedidoCompra.Lineas = await db.Database
                .SqlQuery<LineaPedidoCompraInformeDTO>(sqlLineas,
                    new SqlParameter("@Empresa", SqlDbType.NVarChar) { Value = empresa },
                    new SqlParameter("@Pedido", SqlDbType.Int) { Value = pedido },
                    new SqlParameter("@Proveedor", SqlDbType.NVarChar) { Value = pedidoCompra.Proveedor ?? string.Empty })
                .ToListAsync()
                .ConfigureAwait(false);
            // NestoAPI#510: el pronto pago va en cada línea en BD; el informe lo saca a pie de documento.
            pedidoCompra.DescuentoPP = PedidosCompra.ResumenImportesPedidoCompra.DescuentoPPDelPedido(pedidoCompra.Lineas);

            // Regla de negocio heredada: si el pedido no está valorado, se ocultan precios.
            if (!pedidoCompra.PedidoValorado)
            {
                foreach (var linea in pedidoCompra.Lineas)
                {
                    linea.PrecioUnitario = 0;
                    linea.SumaDescuentos = 0;
                    linea.BaseImponible = 0;
                }
            }
            return pedidoCompra;
        }

        public async Task<List<ExtractoProveedorDTO>> LeerExtractoProveedorAsync(
            string empresa, string proveedor, DateTime fechaDesde, DateTime fechaHasta)
        {
            // Issue Nesto#349 Fase 2a: extracto contable de un proveedor concreto (típicamente
            // 999 = Amazon) en el rango dado, para alimentar el cuadre de liquidaciones.
            var apuntes = await db.ExtractosProveedor
                .Where(e => e.Empresa == empresa
                    && e.Número == proveedor
                    && e.Fecha >= fechaDesde
                    && e.Fecha <= fechaHasta)
                .ToListAsync()
                .ConfigureAwait(false);

            return apuntes
                .OrderBy(e => e.Fecha).ThenBy(e => e.NºOrden)
                .Select(e => new ExtractoProveedorDTO
                {
                    Id = e.NºOrden,
                    Fecha = e.Fecha,
                    Documento = e.NºDocumento?.Trim(),
                    DocumentoProveedor = e.NºDocumentoProv?.Trim(),
                    Concepto = e.Concepto?.Trim(),
                    Importe = e.Importe,
                    ImportePendiente = e.ImportePdte,
                    TipoApunte = e.TipoApunte?.Trim(),
                    FormaPago = e.FormaPago?.Trim(),
                    Efecto = e.Efecto?.Trim(),
                    Delegacion = e.Delegación?.Trim(),
                    FormaVenta = e.FormaVenta?.Trim()
                })
                .ToList();
        }

        // NestoAPI#514: SqlQuery<T> materializa columna a columna SIN conversiones, así que cada
        // columna tiene que llegar ya con el tipo de ApunteCuentaDto. En Contabilidad [Nº Orden] es
        // int (el DTO, long) y TipoApunte es char(3) (el DTO, int): sin los CAST la pantalla
        // reventaba siempre. Se convierte aquí y no en el DTO porque Nesto lo deserializa con esos
        // mismos tipos.
        internal const string SQL_APUNTES_CUENTA = @"
                SELECT
                    CAST([Nº Orden] AS bigint) AS NumeroOrden,
                    Fecha,
                    Concepto,
                    Debe,
                    Haber,
                    [Nº Documento] AS NumeroDocumento,
                    Diario,
                    CAST(TipoApunte AS int) AS TipoApunte
                FROM Contabilidad
                WHERE Empresa = @Empresa
                AND [Nº Cuenta] = @Cuenta
                AND Fecha >= @Inicio AND Fecha < @Fin";

        public async Task<SaldoCuenta555ResultadoDto> LeerSaldoCuenta555Async(
            string empresa, string cuenta, DateTime fechaCorte)
        {
            // Issue NestoAPI#164 (Nesto#349 Fase 4): cuadre por saldo de cuenta 555 con
            // identificación de movimientos abiertos al corte. Carga apuntes del año de
            // fechaCorte (incluido el asiento de apertura del 1/1) y delega al motor puro.
            DateTime inicioAnno = new DateTime(fechaCorte.Year, 1, 1);
            DateTime finCorte = fechaCorte.Date.AddDays(1);

            var apuntes = await db.Database
                .SqlQuery<ApunteCuentaDto>(SQL_APUNTES_CUENTA,
                    new SqlParameter("@Empresa", SqlDbType.NVarChar) { Value = empresa },
                    new SqlParameter("@Cuenta", SqlDbType.NVarChar) { Value = cuenta },
                    new SqlParameter("@Inicio", SqlDbType.DateTime) { Value = inicioAnno },
                    new SqlParameter("@Fin", SqlDbType.DateTime) { Value = finCorte })
                .ToListAsync()
                .ConfigureAwait(false);

            // Normalizar strings que vienen con padding desde Sage/legacy.
            foreach (var a in apuntes)
            {
                a.Concepto = a.Concepto?.Trim();
                a.NumeroDocumento = a.NumeroDocumento?.Trim();
                a.Diario = a.Diario?.Trim();
            }

            return MotorSaldoCuenta.Calcular(apuntes, empresa, cuenta, fechaCorte);
        }

        public async Task<List<EtiquetasTiendaDTO>> LeerEtiquetasTiendaAsync(List<string> productos)
        {
            if (productos == null || productos.Count == 0)
            {
                return new List<EtiquetasTiendaDTO>();
            }

            var parametrosProductos = string.Join(",", productos.Select((_, index) => $"@producto{index}"));
            string sql = $@"
                SELECT rtrim(p.Número) ProductoId, rtrim(p.Nombre) Nombre,
                    ISNULL(p.Tamaño, 0) Tamanno, rtrim(ISNULL(p.UnidadMedida, '')) UnidadMedida,
                    p.PVP PrecioProfesional, rtrim(f.Descripción) Familia
                FROM Productos p
                INNER JOIN Familias f
                    ON p.Empresa = f.Empresa AND p.Familia = f.Número
                WHERE p.Empresa = '1' AND p.Número IN ({parametrosProductos})";

            var parametros = productos
                .Select((producto, index) => new SqlParameter($"@producto{index}", producto))
                .ToArray();

            var lista = await db.Database
                .SqlQuery<EtiquetasTiendaDTO>(sql, parametros)
                .ToListAsync()
                .ConfigureAwait(false);

            // Preserva el orden solicitado por el cliente: el SQL con IN() lo pierde.
            var dict = lista.ToDictionary(e => e.ProductoId, StringComparer.Ordinal);
            return productos
                .Where(p => dict.ContainsKey(p))
                .Select(p => dict[p])
                .ToList();
        }
    }
}
