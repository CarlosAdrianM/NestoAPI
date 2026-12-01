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

    /// <summary>
    /// Medida 1: mueve en la BD los prepagos de un pedido que se ha quedado sin líneas vivas al pedido al que se fueron, con el MISMO
    /// contexto de quien llama (dentro de su transacción: un TransactionScope como UnirPedidos o el DbContextTransaction del motor de
    /// agrupación) y con rastro en Modificaciones. Mover = cambiar <c>Prepagos.Pedido</c>; el concepto NO se toca (la idempotencia de
    /// los cobros busca por él). Misma empresa siempre: el traspaso a la empresa espejo no pasa por aquí.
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
            if (!prepagos.Any())
            {
                return prepagos; // lo normal: nada que leer más
            }
            int lineasVivas = db.Database.SqlQuery<int>(SQL_LINEAS_VIVAS,
                    new SqlParameter("@empresa", empresa),
                    new SqlParameter("@pedido", origen))
                .FirstOrDefault();
            List<PrepagoPendientePedido> mover = ReglaPrepagosSiguenLineas.QueMover(lineasVivas, prepagos, origen, destino);
            string usuarioRastro = UsuarioAuditoriaHelper.ParaAuditoria(usuario);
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
    }
}
