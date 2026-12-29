using NestoAPI.Infraestructure.Informes;
using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Configuration;
using System.Data;
using System.Data.SqlClient;
using System.Linq;

namespace NestoAPI.Infraestructure.Rapports
{
    public interface ILectorInformeClientes
    {
        /// <summary>
        /// Los datos del informe para esos vendedores (null = todos los de calle), con el periodo [desde, hasta] y las ventas de los años fijos.
        /// </summary>
        DatosInformeClientes Leer(List<string> vendedores, DateTime desde, DateTime hasta, DateTime hoy);
    }

    /// <summary>
    /// Sugerencia 1795: ocho lecturas AGREGADAS (ninguna por fila), de solo lectura y con NOLOCK, en la misma conexión: los clientes de esos
    /// vendedores se guardan en #cli y las demás se cruzan con ella. Los criterios de venta son LOS del resumen de ventas
    /// (<see cref="GestorResumenVentasUnionLaser"/>) y las formas de llevar una ficha, las de la cobertura de cartera
    /// (<see cref="LectorCoberturaCarteraSql"/>). SIN MEDIR contra datos reales (29/12/26).
    /// </summary>
    public class LectorInformeClientesSql : ILectorInformeClientes
    {
        internal const string NOMBRE_APLICACION = "NestoAPI (informe completo de clientes)";
        internal const int TIMEOUT_SEGUNDOS = 300;

        internal const string SQL_VENDEDORES = @"
SELECT RTRIM(v.[Número]) AS Vendedor
FROM Vendedores v WITH (NOLOCK)
WHERE v.Empresa = @empresa AND v.Estado IN ({0}) AND v.[Número] <> @general";

        // Va sin parámetros a propósito: con ellos iría dentro de sp_executesql y la tabla temporal desaparecería al terminar
        internal const string SQL_CREAR_CLIENTES = "CREATE TABLE #cli (Cliente char(10) COLLATE DATABASE_DEFAULT NOT NULL PRIMARY KEY)";

        /// <summary>{0} = los vendedores (@v0, @v1…).</summary>
        internal const string SQL_CLIENTES = @"
INSERT INTO #cli (Cliente)
SELECT DISTINCT a.Cliente
FROM (" + LectorCoberturaCarteraSql.SQL_FICHAS_DEL_VENDEDOR + @" AND c.Vendedor IN ({0})
      UNION
      " + LectorCoberturaCarteraSql.SQL_FICHAS_POR_GRUPO + @" AND g.Vendedor IN ({0})) a";

        internal const string SQL_FICHAS = @"
SELECT f.[Nº Cliente] AS Cliente, f.Contacto, f.ClientePrincipal, f.Nombre, f.Vendedor, f.Estado, f.[Dirección] AS Direccion, f.CodPostal,
       f.[Población] AS Poblacion, f.Provincia, f.FechaAlta
FROM #cli
INNER JOIN Clientes f WITH (NOLOCK) ON f.Empresa = @empresa AND f.[Nº Cliente] = #cli.Cliente";

        internal const string SQL_GRUPOS = @"
SELECT g.Cliente, g.Contacto, g.GrupoProducto, g.Vendedor, g.Estado
FROM #cli
INNER JOIN VendedoresClienteGrupoProducto g WITH (NOLOCK) ON g.Empresa = @empresa AND g.Cliente = #cli.Cliente";

        private const string DE_FACTURAS = @"
    FROM CabFacturaVta c WITH (NOLOCK)
    INNER JOIN #cli ON #cli.Cliente = c.[Nº Cliente]
    INNER JOIN LinPedidoVta l WITH (NOLOCK) ON l.Empresa = c.Empresa AND l.[Nº Factura] = c.[Número]";
        private const string DE_ALBARANES = @"
    FROM CabAlbaránVta c WITH (NOLOCK)
    INNER JOIN #cli ON #cli.Cliente = c.[Nº Cliente]
    INNER JOIN LinPedidoVta l WITH (NOLOCK) ON l.Empresa = c.Empresa AND l.[Nº Albarán] = c.[Número]";

        /// <summary>Por año: lo facturado y, solo del año en curso (como el resumen de ventas), los albaranes de fin de mes sin facturar.</summary>
        internal const string SQL_VENTAS_ANUALES = @"
SELECT d.Cliente, d.Contacto, d.Grupo, d.Anno, SUM(d.Importe) AS Importe
FROM (
    SELECT c.[Nº Cliente] AS Cliente, l.Contacto, l.Grupo, YEAR(c.Fecha) AS Anno, SUM(l.[Base Imponible]) AS Importe" + DE_FACTURAS + @"
    WHERE c.Fecha >= @desde AND c.Fecha < @hasta AND " + GestorResumenVentasUnionLaser.FILTRO_FACTURAS + @"
    GROUP BY c.[Nº Cliente], l.Contacto, l.Grupo, YEAR(c.Fecha)
    UNION ALL
    SELECT c.[Nº Cliente], l.Contacto, l.Grupo, YEAR(c.Fecha), SUM(l.[Base Imponible])" + DE_ALBARANES + @"
    WHERE c.Fecha >= @desdeAlbaranes AND c.Fecha < @hasta AND " + GestorResumenVentasUnionLaser.FILTRO_ALBARANES + @"
    GROUP BY c.[Nº Cliente], l.Contacto, l.Grupo, YEAR(c.Fecha)
) d
GROUP BY d.Cliente, d.Contacto, d.Grupo, d.Anno";

        private const string UNION_LASER = @"
    CROSS APPLY (SELECT CASE WHEN " + GestorResumenVentasUnionLaser.ES_UNION_LASER + @" THEN 1 ELSE 0 END AS EsUnionLaser) ul";

        /// <summary>Del periodo, por familia: lo facturado y los albaranes de fin de mes sin facturar.</summary>
        internal const string SQL_VENTAS_PERIODO = @"
SELECT d.Cliente, d.Contacto, d.Grupo, d.Familia, d.EsUnionLaser, SUM(d.Importe) AS Importe
FROM (
    SELECT c.[Nº Cliente] AS Cliente, l.Contacto, l.Grupo, l.Familia, ul.EsUnionLaser, SUM(l.[Base Imponible]) AS Importe" + DE_FACTURAS + UNION_LASER + @"
    WHERE c.Fecha >= @desde AND c.Fecha < @hasta AND " + GestorResumenVentasUnionLaser.FILTRO_FACTURAS + @"
    GROUP BY c.[Nº Cliente], l.Contacto, l.Grupo, l.Familia, ul.EsUnionLaser
    UNION ALL
    SELECT c.[Nº Cliente], l.Contacto, l.Grupo, l.Familia, ul.EsUnionLaser, SUM(l.[Base Imponible])" + DE_ALBARANES + UNION_LASER + @"
    WHERE c.Fecha >= @desde AND c.Fecha < @hasta AND " + GestorResumenVentasUnionLaser.FILTRO_ALBARANES + @"
    GROUP BY c.[Nº Cliente], l.Contacto, l.Grupo, l.Familia, ul.EsUnionLaser
) d
GROUP BY d.Cliente, d.Contacto, d.Grupo, d.Familia, d.EsUnionLaser";

        internal const string SQL_RAPPORTS = @"
SELECT s.[Número] AS Cliente, s.Contacto, s.Vendedor, s.Tipo, s.Estado, t.ConComentario, COUNT(*) AS Cuantos, MAX(s.Fecha) AS Ultimo
FROM #cli
INNER JOIN SeguimientoCliente s WITH (NOLOCK) ON s.Empresa = @empresa AND s.[Número] = #cli.Cliente
CROSS APPLY (SELECT CASE WHEN s.Comentarios LIKE N'%[^ ' + NCHAR(9) + NCHAR(10) + NCHAR(13) + N']%' THEN 1 ELSE 0 END AS ConComentario) t
WHERE s.Fecha >= @desde AND s.Fecha < @hasta AND s.Estado IN (@estadoVigente, @estadoNoContactado)
GROUP BY s.[Número], s.Contacto, s.Vendedor, s.Tipo, s.Estado, t.ConComentario";

        /// <summary>
        /// Los pedidos introducidos en el periodo (por la fecha del pedido): ni notas de entrega, ni rectificativas, ni líneas en presupuesto. Se
        /// agrupan por número y no por empresa: al facturar, parte de un pedido puede pasar a la 3 con el mismo número y sigue siendo uno.
        /// </summary>
        internal const string SQL_PEDIDOS = @"
SELECT c.[Número] AS Numero, c.[Nº Cliente] AS Cliente, l.Contacto, l.Grupo, SUM(l.[Base Imponible]) AS Importe,
       MAX(CASE WHEN l.Cantidad > 0 THEN 1 ELSE 0 END) AS ConVenta
FROM CabPedidoVta c WITH (NOLOCK)
INNER JOIN #cli ON #cli.Cliente = c.[Nº Cliente]
INNER JOIN LinPedidoVta l WITH (NOLOCK) ON l.Empresa = c.Empresa AND l.[Número] = c.[Número]
WHERE c.Fecha >= @desde AND c.Fecha < @hasta AND c.NotaEntrega = 0 AND NULLIF(RTRIM(c.TipoRectificativa), '') IS NULL
  AND l.Grupo IS NOT NULL AND l.Estado <> @presupuesto
  AND " + GestorResumenVentasUnionLaser.EMPRESAS_DE_VENTA + " AND " + GestorResumenVentasUnionLaser.SIN_CLIENTES_EXCLUIDOS + @"
GROUP BY c.[Número], c.[Nº Cliente], l.Contacto, l.Grupo";

        internal const string SQL_FAMILIAS = @"
SELECT fa.[Número] AS Familia, fa.[Descripción] AS Descripcion FROM Familias fa WITH (NOLOCK) WHERE fa.Empresa = @empresa";

        private readonly string cadenaConexion;

        public LectorInformeClientesSql(string cadenaConexion)
        {
            this.cadenaConexion = cadenaConexion;
        }

        public static LectorInformeClientesSql DesdeConfiguracion()
        {
            ConnectionStringSettings origen = ConfigurationManager.ConnectionStrings["NestoConnection"];
            if (origen == null)
            {
                throw new ConfigurationErrorsException("Falta la cadena de conexión NestoConnection");
            }
            return new LectorInformeClientesSql(
                new SqlConnectionStringBuilder(origen.ConnectionString) { ApplicationName = NOMBRE_APLICACION }.ConnectionString);
        }

        public DatosInformeClientes Leer(List<string> vendedores, DateTime desde, DateTime hasta, DateTime hoy)
        {
            var datos = new DatosInformeClientes();
            using (var conexion = new SqlConnection(cadenaConexion))
            {
                conexion.Open();
                datos.Vendedores = vendedores == null
                    ? Lista(conexion, SQL_VENDEDORES.Replace("{0}", string.Join(", ", ReglaInformeClientes.ESTADOS_VENDEDORES_DE_CALLE)),
                        r => Texto(r["Vendedor"]), Char("@general", 3, Constantes.Vendedores.VENDEDOR_GENERAL))
                    : vendedores.Where(v => !string.IsNullOrWhiteSpace(v)).Select(v => v.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                if (datos.Vendedores.Count == 0)
                {
                    return datos;
                }
                SqlParameter[] codigos = datos.Vendedores.Select((v, n) => Char("@v" + n, 3, v)).ToArray();
                Ejecutar(conexion, SQL_CREAR_CLIENTES);
                Ejecutar(conexion, SQL_CLIENTES.Replace("{0}", string.Join(", ", codigos.Select(c => c.ParameterName))),
                    codigos.Concat(new[] { Empresa() }).ToArray());

                datos.Fichas = Lista(conexion, SQL_FICHAS, r => new FichaInformeCliente
                {
                    Cliente = Texto(r["Cliente"]), Contacto = Texto(r["Contacto"]), Principal = r["ClientePrincipal"] is bool si && si,
                    Nombre = Texto(r["Nombre"]), Vendedor = Texto(r["Vendedor"]), Estado = Corto(r["Estado"]), Direccion = Texto(r["Direccion"]),
                    CodigoPostal = Texto(r["CodPostal"]), Poblacion = Texto(r["Poblacion"]), Provincia = Texto(r["Provincia"]),
                    FechaAlta = r["FechaAlta"] as DateTime?
                });
                datos.Grupos = Lista(conexion, SQL_GRUPOS, r => new GrupoInformeCliente
                {
                    Cliente = Texto(r["Cliente"]), Contacto = Texto(r["Contacto"]), Grupo = Texto(r["GrupoProducto"]), Vendedor = Texto(r["Vendedor"]),
                    Estado = Corto(r["Estado"])
                });
                int[] annos = ReglaInformeClientes.Annos(hoy);
                datos.VentasAnuales = Lista(conexion, SQL_VENTAS_ANUALES, r => Venta(r, v => v.Anno = Convert.ToInt32(r["Anno"])),
                    Fecha("@desde", new DateTime(annos.First(), 1, 1)), Fecha("@desdeAlbaranes", new DateTime(annos.Last(), 1, 1)),
                    Fecha("@hasta", hoy.Date.AddDays(1)));
                datos.VentasPeriodo = Lista(conexion, SQL_VENTAS_PERIODO, r => Venta(r, v =>
                {
                    v.Familia = Texto(r["Familia"]);
                    v.UnionLaser = Convert.ToInt32(r["EsUnionLaser"]) == 1;
                }), Fecha("@desde", desde.Date), Fecha("@hasta", hasta.Date.AddDays(1)));
                datos.Rapports = Lista(conexion, SQL_RAPPORTS, r => new RapportsInformeCliente
                {
                    Cliente = Texto(r["Cliente"]), Contacto = Texto(r["Contacto"]), Vendedor = Texto(r["Vendedor"]), Tipo = Texto(r["Tipo"]),
                    Estado = Corto(r["Estado"]), ConComentario = Convert.ToInt32(r["ConComentario"]) == 1, Cuantos = Convert.ToInt32(r["Cuantos"]),
                    Ultimo = Convert.ToDateTime(r["Ultimo"])
                }, Fecha("@desde", desde.Date), Fecha("@hasta", hasta.Date.AddDays(1)), Pequeno("@estadoVigente", ResumenRapportsDia.ESTADO_VIGENTE),
                    Pequeno("@estadoNoContactado", ResumenRapportsDia.ESTADO_NO_CONTACTADO));
                datos.Pedidos = Lista(conexion, SQL_PEDIDOS, r => new PedidoInformeCliente
                {
                    Numero = Convert.ToInt32(r["Numero"]), Cliente = Texto(r["Cliente"]), Contacto = Texto(r["Contacto"]), Grupo = Texto(r["Grupo"]),
                    Importe = Importe(r["Importe"]), ConVenta = Convert.ToInt32(r["ConVenta"]) == 1
                }, Fecha("@desde", desde.Date), Fecha("@hasta", hasta.Date.AddDays(1)), Pequeno("@presupuesto", Constantes.EstadosLineaVenta.PRESUPUESTO));
                foreach (KeyValuePair<string, string> f in Lista(conexion, SQL_FAMILIAS,
                    r => new KeyValuePair<string, string>(Texto(r["Familia"]) ?? string.Empty, Texto(r["Descripcion"]))))
                {
                    datos.Familias[f.Key] = f.Value;
                }
            }
            return datos;
        }

        private static VentaInformeCliente Venta(IDataRecord r, Action<VentaInformeCliente> completar)
        {
            var venta = new VentaInformeCliente
            {
                Cliente = Texto(r["Cliente"]), Contacto = Texto(r["Contacto"]), Grupo = Texto(r["Grupo"]), Importe = Importe(r["Importe"])
            };
            completar(venta);
            return venta;
        }

        /// <summary>Todas las consultas llevan @empresa = 1 (la que no lo usa, lo ignora).</summary>
        private static List<T> Lista<T>(SqlConnection conexion, string sql, Func<IDataRecord, T> fila, params SqlParameter[] parametros)
        {
            var filas = new List<T>();
            using (var comando = new SqlCommand(sql, conexion) { CommandTimeout = TIMEOUT_SEGUNDOS })
            {
                comando.Parameters.AddRange(parametros);
                _ = comando.Parameters.Add(Empresa());
                using (SqlDataReader r = comando.ExecuteReader())
                {
                    while (r.Read())
                    {
                        filas.Add(fila(r));
                    }
                }
            }
            return filas;
        }

        private static void Ejecutar(SqlConnection conexion, string sql, params SqlParameter[] parametros)
        {
            using (var comando = new SqlCommand(sql, conexion) { CommandTimeout = TIMEOUT_SEGUNDOS })
            {
                comando.Parameters.AddRange(parametros);
                _ = comando.ExecuteNonQuery();
            }
        }

        private static SqlParameter Empresa() => Char("@empresa", 3, Constantes.Empresas.EMPRESA_POR_DEFECTO);
        private static SqlParameter Char(string nombre, int largo, string valor) => new SqlParameter(nombre, SqlDbType.Char, largo) { Value = valor };
        private static SqlParameter Fecha(string nombre, DateTime valor) => new SqlParameter(nombre, SqlDbType.DateTime) { Value = valor };
        private static SqlParameter Pequeno(string nombre, int valor) => new SqlParameter(nombre, SqlDbType.SmallInt) { Value = valor };
        private static string Texto(object valor) => valor == null || valor == DBNull.Value ? null : Convert.ToString(valor).Trim();
        private static short Corto(object valor) => valor == DBNull.Value ? (short)0 : Convert.ToInt16(valor);
        private static decimal Importe(object valor) => valor == DBNull.Value ? 0m : Convert.ToDecimal(valor);
    }
}
