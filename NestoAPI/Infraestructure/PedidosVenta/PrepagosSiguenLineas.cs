using NestoAPI.Models;
using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.Data.SqlClient;
using System.Linq;

namespace NestoAPI.Infraestructure.PedidosVenta
{
    /// <summary>Un prepago sin facturar de un pedido, tal como lo leen la medida 1 y el vigilante de huérfanos (Carlos 01/12/26).</summary>
    public class PrepagoPendientePedido
    {
        public int Id { get; set; }
        public string Empresa { get; set; }
        public int Pedido { get; set; }
        public decimal Importe { get; set; }
        public string Factura { get; set; }
        public string CuentaContable { get; set; }
        public string ConceptoAdicional { get; set; }
    }

    /// <summary>
    /// Medida 1 de los prepagos (Carlos, Dirección, 01/12/26): EL PREPAGO SIGUE A LAS LÍNEAS. Caso: el 01/12/26 había 34 prepagos sin
    /// facturar en pedidos sin ninguna línea viva (16 de cobros propios, 5.513 €), porque al unir o agrupar pedidos las líneas se fueron
    /// a otro número y el prepago se quedó en una cabecera muerta, sin contabilizarse nunca.
    /// <para>LA REGLA (pura): cuando una operación deja el pedido de ORIGEN sin ninguna línea viva (estados −1 a 2), sus prepagos sin
    /// facturar (Factura NULL, Importe ≠ 0) pasan al pedido de DESTINO. Si el origen conserva alguna línea viva, el prepago se queda.
    /// Un prepago nunca se parte; con varios destinos, va entero al que se lleva más importe (empate: el de número menor).</para>
    /// </summary>
    public static class ReglaPrepagosSiguenLineas
    {
        public const short ESTADO_VIVO_DESDE = Constantes.EstadosLineaVenta.PENDIENTE; // −1
        public const short ESTADO_VIVO_HASTA = Constantes.EstadosLineaVenta.ALBARAN;   // 2

        public const string TABLA_RASTRO = "Prepagos";

        /// <summary>¿Cuenta esta línea como viva (pendiente, en curso o en albarán)? Presupuestos (−3) y facturadas (4) no.</summary>
        public static bool EsLineaViva(short estado) => estado >= ESTADO_VIVO_DESDE && estado <= ESTADO_VIVO_HASTA;

        /// <summary>¿Es un prepago que hay que vigilar (sin facturar y con importe)?</summary>
        public static bool EsPendiente(PrepagoPendientePedido prepago) =>
            prepago != null && string.IsNullOrWhiteSpace(prepago.Factura) && prepago.Importe != 0;

        /// <summary>
        /// Los prepagos que hay que pasar al destino: ninguno si el origen conserva líneas vivas o si origen y destino son el mismo pedido;
        /// si no, todos los pendientes (sin facturar e importe ≠ 0), enteros.
        /// </summary>
        public static List<PrepagoPendientePedido> QueMover(int lineasVivasOrigen, IEnumerable<PrepagoPendientePedido> prepagosOrigen,
            int pedidoOrigen, int pedidoDestino)
        {
            if (lineasVivasOrigen > 0 || pedidoOrigen == pedidoDestino || pedidoDestino <= 0)
            {
                return new List<PrepagoPendientePedido>();
            }
            return (prepagosOrigen ?? Enumerable.Empty<PrepagoPendientePedido>()).Where(EsPendiente).ToList();
        }

        /// <summary>
        /// Con varios destinos (p. ej. separar en dos): el que se lleva más importe; a igualdad, el de número menor. Null si no hay ninguno.
        /// El prepago no se parte nunca.
        /// </summary>
        public static int? ElegirDestino(IEnumerable<KeyValuePair<int, decimal>> importePorDestino)
        {
            List<KeyValuePair<int, decimal>> destinos = (importePorDestino ?? Enumerable.Empty<KeyValuePair<int, decimal>>())
                .Where(d => d.Key > 0)
                .ToList();
            if (!destinos.Any())
            {
                return null;
            }
            return destinos.OrderByDescending(d => d.Value).ThenBy(d => d.Key).First().Key;
        }

        /// <summary>El «Anterior» del rastro en Modificaciones: el prepago tal como estaba.</summary>
        public static string RastroAnterior(PrepagoPendientePedido prepago) => JsonConvert.SerializeObject(new
        {
            Proceso = "El prepago sigue a las líneas (Carlos 01/12/26)",
            prepago.Id,
            Empresa = prepago.Empresa?.Trim(),
            prepago.Pedido,
            prepago.Importe,
            Cuenta = prepago.CuentaContable?.Trim(),
            Concepto = prepago.ConceptoAdicional?.Trim()
        });

        /// <summary>El «Nuevo» del rastro: a qué pedido va y por qué.</summary>
        public static string RastroNuevo(int pedidoDestino, string motivo) => JsonConvert.SerializeObject(new
        {
            Pedido = pedidoDestino,
            Motivo = motivo
        });
    }

    /// <summary>Carlos 14/12/26: un enlace de pago PENDIENTE con el pedido guardado (PagosTPV.EmpresaPedido/Pedido, #849, fuera del EDMX).</summary>
    public class EnlacePendientePedido
    {
        public int Id { get; set; }
        public string Empresa { get; set; }
        public int Pedido { get; set; }
        public decimal Importe { get; set; }
        public string NumeroOrden { get; set; }
        public string Tipo { get; set; }
        public string Estado { get; set; }
        public string Descripcion { get; set; }
    }

    /// <summary>
    /// Carlos 14/12/26 (cobro de un enlace en un pedido vacío; caso 926042): EL ENLACE PENDIENTE SIGUE A LAS LÍNEAS, igual que el prepago
    /// (<see cref="ReglaPrepagosSiguenLineas"/>). Cuando una operación deja el pedido de ORIGEN sin ninguna línea viva, sus enlaces de pago
    /// (TPV virtual) en estado «Pendiente» con el pedido guardado pasan al pedido de DESTINO: si el cliente los paga después, el cobro va al
    /// pedido donde están las líneas (al prepago de ese pedido, #849) y no a una cabecera muerta. La Descripcion del enlace NO se toca (es el
    /// concepto que ve el cliente y el que acaba en su extracto). Los enlaces sin el pedido guardado (anteriores a #849, solo con el número en
    /// el concepto) no se pueden mover sin tocar la descripción: se quedan, y la regla de borrar impide borrar esa cabecera. PURA.
    /// </summary>
    public static class ReglaEnlacesSiguenLineas
    {
        public const string TABLA_RASTRO = "PagosTPV";

        public static bool EsPendiente(EnlacePendientePedido enlace) =>
            enlace != null
            && string.Equals(enlace.Estado?.Trim(), Constantes.EstadosPagoTPV.PENDIENTE, StringComparison.OrdinalIgnoreCase)
            && string.Equals(enlace.Tipo?.Trim(), Constantes.TiposPagoTPV.TPV_VIRTUAL, StringComparison.OrdinalIgnoreCase);

        /// <summary>Los enlaces que hay que pasar al destino: ninguno si el origen conserva líneas vivas o es el mismo pedido; si no, los pendientes.</summary>
        public static List<EnlacePendientePedido> QueMover(int lineasVivasOrigen, IEnumerable<EnlacePendientePedido> enlacesOrigen, int pedidoOrigen, int pedidoDestino)
        {
            if (lineasVivasOrigen > 0 || pedidoOrigen == pedidoDestino || pedidoDestino <= 0)
            {
                return new List<EnlacePendientePedido>();
            }
            return (enlacesOrigen ?? Enumerable.Empty<EnlacePendientePedido>()).Where(EsPendiente).ToList();
        }

        /// <summary>El «Anterior» del rastro en Modificaciones (Tabla «PagosTPV»): el enlace tal como estaba.</summary>
        public static string RastroAnterior(EnlacePendientePedido enlace) => JsonConvert.SerializeObject(new
        {
            Proceso = "El enlace pendiente sigue a las líneas (Carlos 14/12/26)",
            enlace.Id,
            Orden = enlace.NumeroOrden?.Trim(),
            Empresa = enlace.Empresa?.Trim(),
            enlace.Pedido,
            enlace.Importe,
            Descripcion = enlace.Descripcion?.Trim()
        });

        /// <summary>El «Nuevo» del rastro: a qué pedido va y por qué.</summary>
        public static string RastroNuevo(int pedidoDestino, string motivo) => ReglaPrepagosSiguenLineas.RastroNuevo(pedidoDestino, motivo);
    }

    /// <summary>
    /// Medida 1: mueve en la BD los prepagos de un pedido que se ha quedado sin líneas vivas al pedido al que se fueron, con el MISMO
    /// contexto de quien llama (dentro de su transacción: un TransactionScope como UnirPedidos o el DbContextTransaction del motor de
    /// agrupación) y con rastro en Modificaciones. Mover = cambiar <c>Prepagos.Pedido</c>; el concepto NO se toca (la idempotencia de
    /// los cobros busca por él). Misma empresa siempre: el traspaso a la empresa espejo no pasa por aquí.
    /// <para>Carlos 14/12/26: también los enlaces de pago PENDIENTES con el pedido guardado (<see cref="ReglaEnlacesSiguenLineas"/>), con su
    /// rastro (Tabla «PagosTPV»), en la misma transacción. Todos los que llaman (unir y agrupar) lo heredan.</para>
    /// </summary>
    public static class TrasladoPrepagos
    {
        internal const string SQL_LINEAS_VIVAS =
            "SELECT COUNT(*) FROM dbo.LinPedidoVta WHERE Empresa = @empresa AND Número = @pedido AND Estado BETWEEN -1 AND 2";

        internal const string SQL_PREPAGOS_PENDIENTES =
            "SELECT Id, Empresa, Pedido, Importe, Factura, CuentaContable, ConceptoAdicional FROM dbo.Prepagos " +
            "WHERE Empresa = @empresa AND Pedido = @pedido AND Factura IS NULL AND Importe <> 0";

        internal const string SQL_MOVER =
            "UPDATE dbo.Prepagos SET Pedido = @destino WHERE Id = @id AND Empresa = @empresa AND Pedido = @origen AND Factura IS NULL";

        internal const string SQL_RASTRO =
            "INSERT INTO dbo.Modificaciones (Tabla, Anterior, Nuevo, Usuario) VALUES (@tabla, @anterior, @nuevo, @usuario)";

        /// <summary>Carlos 14/12/26: los enlaces pendientes con el pedido guardado (columnas de #849, fuera del EDMX).</summary>
        internal const string SQL_ENLACES_PENDIENTES =
            "SELECT Id, RTRIM(EmpresaPedido) AS Empresa, Pedido, Importe, NumeroOrden, Tipo, Estado, Descripcion FROM dbo.PagosTPV " +
            "WHERE EmpresaPedido = @empresa AND Pedido = @pedido AND Estado = '" + Constantes.EstadosPagoTPV.PENDIENTE + "' AND Tipo = '" +
            Constantes.TiposPagoTPV.TPV_VIRTUAL + "'";

        /// <summary>Solo el pedido: ni la empresa, ni la descripción, ni el estado (si ya no está pendiente, no se mueve).</summary>
        internal const string SQL_MOVER_ENLACE =
            "UPDATE dbo.PagosTPV SET Pedido = @destino WHERE Id = @id AND EmpresaPedido = @empresa AND Pedido = @origen AND Estado = '" +
            Constantes.EstadosPagoTPV.PENDIENTE + "'";

        public const string MOTIVO_UNIR = "Unir pedidos";
        public const string MOTIVO_AGRUPAR = "Agrupación de albaranes (P.O. o fin de mes)";

        /// <summary>
        /// Si <paramref name="origen"/> se ha quedado sin líneas vivas, pasa sus prepagos pendientes a <paramref name="destino"/>.
        /// Devuelve los que ha movido (vacío si ninguno). Lanza si falla la BD: quien llama está en una transacción y debe deshacerla
        /// entera antes que dejar el prepago en una cabecera muerta.
        /// </summary>
        public static List<PrepagoPendientePedido> SiQuedaSinLineas(NVEntities db, string empresa, int origen, int destino, string usuario, string motivo)
        {
            if (db == null || string.IsNullOrWhiteSpace(empresa) || origen == destino || destino <= 0)
            {
                return new List<PrepagoPendientePedido>();
            }
            List<PrepagoPendientePedido> prepagos = db.Database.SqlQuery<PrepagoPendientePedido>(SQL_PREPAGOS_PENDIENTES,
                    new SqlParameter("@empresa", empresa),
                    new SqlParameter("@pedido", origen))
                .ToList();
            // Carlos 14/12/26: también los enlaces de pago pendientes del pedido (sin las columnas de #849, ninguno)
            List<EnlacePendientePedido> enlaces = Pagos.ColumnaPedidoPagosTPV.Existe(db)
                ? db.Database.SqlQuery<EnlacePendientePedido>(SQL_ENLACES_PENDIENTES,
                        new SqlParameter("@empresa", empresa),
                        new SqlParameter("@pedido", origen))
                    .ToList()
                : new List<EnlacePendientePedido>();
            if (!prepagos.Any() && !enlaces.Any())
            {
                return prepagos; // lo normal: nada que leer más
            }
            int lineasVivas = db.Database.SqlQuery<int>(SQL_LINEAS_VIVAS,
                    new SqlParameter("@empresa", empresa),
                    new SqlParameter("@pedido", origen))
                .FirstOrDefault();
            string usuarioRastro = UsuarioAuditoriaHelper.ParaAuditoria(usuario);
            MoverEnlaces(db, empresa, origen, destino, ReglaEnlacesSiguenLineas.QueMover(lineasVivas, enlaces, origen, destino), usuarioRastro, motivo);
            List<PrepagoPendientePedido> mover = ReglaPrepagosSiguenLineas.QueMover(lineasVivas, prepagos, origen, destino);
            var movidos = new List<PrepagoPendientePedido>();
            foreach (PrepagoPendientePedido prepago in mover)
            {
                int filas = db.Database.ExecuteSqlCommand(SQL_MOVER,
                    new SqlParameter("@destino", destino),
                    new SqlParameter("@id", prepago.Id),
                    new SqlParameter("@empresa", empresa),
                    new SqlParameter("@origen", origen));
                if (filas == 0)
                {
                    continue;
                }
                _ = db.Database.ExecuteSqlCommand(SQL_RASTRO,
                    new SqlParameter("@tabla", ReglaPrepagosSiguenLineas.TABLA_RASTRO),
                    new SqlParameter("@anterior", ReglaPrepagosSiguenLineas.RastroAnterior(prepago)),
                    new SqlParameter("@nuevo", ReglaPrepagosSiguenLineas.RastroNuevo(destino, motivo)),
                    new SqlParameter("@usuario", usuarioRastro));
                movidos.Add(prepago);
            }
            return movidos;
        }

        /// <summary>
        /// Carlos 14/12/26: pasa al destino los enlaces pendientes que ha decidido <see cref="ReglaEnlacesSiguenLineas"/>, con rastro en
        /// Modificaciones (Tabla «PagosTPV»), en la misma transacción que quien llama. Devuelve los movidos. Lanza si falla la BD.
        /// </summary>
        internal static List<EnlacePendientePedido> MoverEnlaces(NVEntities db, string empresa, int origen, int destino,
            IEnumerable<EnlacePendientePedido> mover, string usuarioRastro, string motivo)
        {
            var movidos = new List<EnlacePendientePedido>();
            foreach (EnlacePendientePedido enlace in mover ?? Enumerable.Empty<EnlacePendientePedido>())
            {
                int filas = db.Database.ExecuteSqlCommand(SQL_MOVER_ENLACE,
                    new SqlParameter("@destino", destino),
                    new SqlParameter("@id", enlace.Id),
                    new SqlParameter("@empresa", empresa),
                    new SqlParameter("@origen", origen));
                if (filas == 0)
                {
                    continue; // lo han pagado o anulado a la vez: ya no es pendiente
                }
                _ = db.Database.ExecuteSqlCommand(SQL_RASTRO,
                    new SqlParameter("@tabla", ReglaEnlacesSiguenLineas.TABLA_RASTRO),
                    new SqlParameter("@anterior", ReglaEnlacesSiguenLineas.RastroAnterior(enlace)),
                    new SqlParameter("@nuevo", ReglaEnlacesSiguenLineas.RastroNuevo(destino, motivo)),
                    new SqlParameter("@usuario", usuarioRastro));
                movidos.Add(enlace);
            }
            return movidos;
        }
    }
}
