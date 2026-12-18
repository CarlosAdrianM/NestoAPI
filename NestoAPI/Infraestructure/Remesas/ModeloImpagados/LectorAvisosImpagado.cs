using NestoAPI.Infraestructure.PedidosVenta;
using System;
using System.Collections.Generic;
using System.Configuration;
using System.Data;
using System.Data.SqlClient;

namespace NestoAPI.Infraestructure.Remesas.ModeloImpagados
{
    /// <summary>Nesto#666: las gestiones de los recibos de un asiento de impagados, por Nº de orden del impagado.</summary>
    public interface ILectorAvisosImpagado
    {
        /// <summary>
        /// UNA lectura para todo el asiento. Sin la tabla dbo.RemesasGestionesImpago (script Issue896g sin lanzar), vacío: nada
        /// apuntado, todo correo estándar. Puede lanzar si la base de datos falla (quien llama decide).
        /// </summary>
        Dictionary<int, List<GestionImpagoDTO>> Leer(string empresa, int asiento);
    }

    /// <summary>
    /// Nesto#666: <see cref="ILectorAvisosImpagado"/> con ADO.NET (la tabla va fuera del EDMX). El impagado (TipoApunte 4) se casa con
    /// las gestiones de SU recibo como la sombra casa la devolución con el recibo girado (<c>RepositorioModeloImpagos.SQL_RESOLVER</c>):
    /// empresa, cliente, documento y efecto; y la gestión, de los <see cref="ReglaAvisoImpagado.DIAS_VENTANA"/> días antes de la
    /// devolución (o de ese mismo día). La gestión guarda el Nº de orden de la CARTERA, no el del impagado: por eso no se casa por él.
    /// </summary>
    public class LectorAvisosImpagado : ILectorAvisosImpagado
    {
        private const int TIMEOUT_LECTURA = 30;

        /// <summary>El IF evita el error 208 si la tabla no existe (no se compila el SELECT hasta ejecutarlo).</summary>
        internal const string SQL_GESTIONES_ASIENTO = @"
IF OBJECT_ID(N'dbo.RemesasGestionesImpago', N'U') IS NOT NULL
SELECT i.[Nº Orden], g.Id, g.Fecha, RTRIM(g.Usuario), RTRIM(g.Canal), RTRIM(g.Resultado), g.Nota
FROM ExtractoCliente i WITH (NOLOCK)
INNER JOIN dbo.RemesasGestionesImpago g WITH (NOLOCK)
    ON g.Empresa = i.Empresa AND g.Cliente = i.[Número] AND g.Documento = i.[Nº Documento] AND ISNULL(g.Efecto, '') = ISNULL(i.Efecto, '')
   AND g.Fecha >= DATEADD(day, -@dias, CAST(CAST(i.Fecha AS date) AS datetime)) AND g.Fecha < DATEADD(day, 1, CAST(CAST(i.Fecha AS date) AS datetime))
WHERE i.Empresa = @empresa AND i.Asiento = @asiento AND i.TipoApunte = '4'
  AND ISNULL(i.Concepto, '') NOT LIKE 'Gastos Impagado%'
ORDER BY i.[Nº Orden], g.Fecha, g.Id";

        /// <summary>Error de SQL Server «nombre de objeto no válido»: la tabla no existe.</summary>
        private const int ERROR_OBJETO_NO_VALIDO = 208;

        private readonly string cadenaConexion;

        public LectorAvisosImpagado(string cadenaConexion)
        {
            if (string.IsNullOrWhiteSpace(cadenaConexion))
            {
                throw new ArgumentNullException(nameof(cadenaConexion));
            }
            this.cadenaConexion = RepositorioSombraModoServicioSql.SinAlistar(cadenaConexion);
        }

        public static LectorAvisosImpagado DesdeConfiguracion()
        {
            ConnectionStringSettings origen = ConfigurationManager.ConnectionStrings["NestoConnection"];
            if (origen == null)
            {
                throw new ConfigurationErrorsException("Falta la cadena de conexión NestoConnection");
            }
            return new LectorAvisosImpagado(new SqlConnectionStringBuilder(origen.ConnectionString)
            {
                ApplicationName = RepositorioModeloImpagos.NOMBRE_APLICACION
            }.ConnectionString);
        }

        public Dictionary<int, List<GestionImpagoDTO>> Leer(string empresa, int asiento)
        {
            var resultado = new Dictionary<int, List<GestionImpagoDTO>>();
            try
            {
                using (var conexion = new SqlConnection(cadenaConexion))
                using (var comando = new SqlCommand(SQL_GESTIONES_ASIENTO, conexion) { CommandTimeout = TIMEOUT_LECTURA })
                {
                    comando.Parameters.Add("@empresa", SqlDbType.Char, 3).Value = (empresa ?? string.Empty).Trim();
                    comando.Parameters.Add("@asiento", SqlDbType.Int).Value = asiento;
                    comando.Parameters.Add("@dias", SqlDbType.Int).Value = ReglaAvisoImpagado.DIAS_VENTANA;
                    conexion.Open();
                    using (SqlDataReader lector = comando.ExecuteReader())
                    {
                        while (lector.Read())
                        {
                            int orden = Convert.ToInt32(lector.GetValue(0));
                            string codigo = Cadena(lector, 5);
                            if (!resultado.TryGetValue(orden, out List<GestionImpagoDTO> lista))
                            {
                                lista = new List<GestionImpagoDTO>();
                                resultado[orden] = lista;
                            }
                            lista.Add(new GestionImpagoDTO
                            {
                                Id = Convert.ToInt32(lector.GetValue(1)),
                                NumOrden = orden,
                                Fecha = lector.GetDateTime(2),
                                Usuario = Cadena(lector, 3),
                                Canal = Cadena(lector, 4),
                                Resultado = codigo,
                                TextoResultado = ReglaGestionImpago.TextoResultado(codigo),
                                Nota = Cadena(lector, 6)
                            });
                        }
                    }
                }
            }
            catch (SqlException ex) when (ex.Number == ERROR_OBJETO_NO_VALIDO)
            {
                // Red de seguridad del IF: sin la tabla no hay nada apuntado.
                return new Dictionary<int, List<GestionImpagoDTO>>();
            }
            return resultado;
        }

        private static string Cadena(SqlDataReader lector, int i) => lector.IsDBNull(i) ? null : Convert.ToString(lector.GetValue(i))?.Trim();
    }
}
