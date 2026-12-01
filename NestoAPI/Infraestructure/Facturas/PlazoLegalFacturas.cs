using Hangfire;
using NestoAPI.Infraestructure.Facturas.Agrupacion;
using NestoAPI.Models;
using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.Configuration;
using System.Data;
using System.Data.SqlClient;
using System.Linq;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.Facturas
{
    /// <summary>Carlos 01/12/26: de dónde sale una factura por encima del plazo legal (columna «Origen» del aviso a Administración).</summary>
    public static class OrigenesPlazoLegal
    {
        public const string FIN_DE_MES = "Fin de mes";
        public const string PEDIDO_SUELTO = "Pedido suelto";
        public const string RUTAS = "Facturar rutas";
        public const string FACTURAR_LO_SERVIDO = "Facturar lo servido";
    }

    /// <summary>
    /// Carlos 01/12/26 (Ley 3/2004): cómo trata «Crear factura» el plazo legal de pago (60 días desde la entrega) de un pedido suelto.
    /// <see cref="Aceptado"/>: null = quien llama no sabe confirmar (Nesto 1.10.70.0, NestoApp, procesos): se factura como siempre y, si
    /// supera, entra en el resumen del día «sin confirmación»; false = si supera, 409 PLAZO_LEGAL_SIN_ACEPTAR sin facturar; true = se
    /// factura y consta como aceptado por ese usuario. <see cref="Comprobar"/> = false: no se mira (el fin de mes, que ya lo hace por grupo).
    /// </summary>
    public class OpcionesPlazoLegalFactura
    {
        public bool? Aceptado { get; set; }
        public string Origen { get; set; } = OrigenesPlazoLegal.PEDIDO_SUELTO;
        public bool Comprobar { get; set; } = true;

        public static OpcionesPlazoLegalFactura PorDefecto() => new OpcionesPlazoLegalFactura();

        public static OpcionesPlazoLegalFactura De(string origen, bool? aceptado = null)
            => new OpcionesPlazoLegalFactura { Origen = origen, Aceptado = aceptado };

        public static OpcionesPlazoLegalFactura SinComprobar(string origen)
            => new OpcionesPlazoLegalFactura { Origen = origen, Comprobar = false };
    }

    /// <summary>Una factura por encima del plazo legal apuntada para el resumen del día (su Id en Modificaciones).</summary>
    public class ApuntePlazoLegal
    {
        public int Id { get; set; }
        public FilaAvisoPlazoLegal Fila { get; set; }
    }

    /// <summary>
    /// Carlos 01/12/26: dónde se apuntan las facturas por encima del plazo legal FUERA del fin de mes, y cuáles ya se han avisado. En
    /// dbo.Modificaciones (la tabla de rastro de siempre; sin tablas ni scripts): Tabla «PlazoLegalFactura» (Anterior «empresa/factura»,
    /// Nuevo = la fila en JSON) y Tabla «PlazoLegalAvisado» (Nuevo = {"Ids":[…]} de las avisadas en un resumen).
    /// </summary>
    public interface IRegistroPlazoLegalFacturas
    {
        void Apuntar(FilaAvisoPlazoLegal fila, string usuario);
        /// <summary>Las apuntadas desde <paramref name="desde"/> que no están en ningún resumen ya mandado.</summary>
        List<ApuntePlazoLegal> LeerSinAvisar(DateTime desde);
        void MarcarAvisadas(IEnumerable<int> ids, DateTime dia, string usuario);
    }

    public class RegistroPlazoLegalFacturasSql : IRegistroPlazoLegalFacturas
    {
        public const string TABLA = "PlazoLegalFactura";
        public const string TABLA_AVISADO = "PlazoLegalAvisado";
        internal const int TIMEOUT_SEGUNDOS = 30;

        internal const string SQL_APUNTAR = "INSERT INTO dbo.Modificaciones (Tabla, Anterior, Nuevo, Usuario) VALUES (@Tabla, @Anterior, @Nuevo, @Usuario);";

        internal const string SQL_LEER = @"
SET TRANSACTION ISOLATION LEVEL READ UNCOMMITTED;
SELECT m.id, m.Nuevo FROM Modificaciones m WITH (NOLOCK) WHERE m.Tabla = @Tabla AND m.Fecha >= @Desde ORDER BY m.id;
SELECT m.Nuevo FROM Modificaciones m WITH (NOLOCK) WHERE m.Tabla = @TablaAvisado AND m.Fecha >= @Desde;";

        private readonly string cadenaConexion;

        public RegistroPlazoLegalFacturasSql(string cadenaConexion)
        {
            this.cadenaConexion = cadenaConexion;
        }

        public static RegistroPlazoLegalFacturasSql DesdeConfiguracion()
        {
            ConnectionStringSettings origen = ConfigurationManager.ConnectionStrings["NestoConnection"]
                ?? throw new ConfigurationErrorsException("Falta la cadena de conexión NestoConnection");
            return new RegistroPlazoLegalFacturasSql(new SqlConnectionStringBuilder(origen.ConnectionString)
            {
                ApplicationName = "NestoAPI (plazo legal de pago)"
            }.ConnectionString);
        }

        public void Apuntar(FilaAvisoPlazoLegal fila, string usuario)
        {
            Insertar(TABLA, $"{fila.Empresa?.Trim()}/{fila.Factura?.Trim()}", JsonConvert.SerializeObject(fila), usuario);
        }

        public void MarcarAvisadas(IEnumerable<int> ids, DateTime dia, string usuario)
        {
            List<int> lista = (ids ?? Enumerable.Empty<int>()).Distinct().OrderBy(i => i).ToList();
            if (!lista.Any())
            {
                return;
            }
            Insertar(TABLA_AVISADO, "Resumen " + dia.ToString("yyyy-MM-dd"), JsonConvert.SerializeObject(new { Ids = lista }), usuario);
        }

        public List<ApuntePlazoLegal> LeerSinAvisar(DateTime desde)
        {
            var apuntes = new List<ApuntePlazoLegal>();
            var avisados = new HashSet<int>();
            using (var conexion = new SqlConnection(cadenaConexion))
            using (var comando = new SqlCommand(SQL_LEER, conexion) { CommandTimeout = TIMEOUT_SEGUNDOS })
            {
                _ = comando.Parameters.Add("@Tabla", SqlDbType.NVarChar, 50).Value = TABLA;
                _ = comando.Parameters.Add("@TablaAvisado", SqlDbType.NVarChar, 50).Value = TABLA_AVISADO;
                _ = comando.Parameters.Add("@Desde", SqlDbType.DateTime).Value = desde;
                conexion.Open();
                using (SqlDataReader lector = comando.ExecuteReader())
                {
                    while (lector.Read())
                    {
                        FilaAvisoPlazoLegal fila = Leer<FilaAvisoPlazoLegal>(lector.IsDBNull(1) ? null : lector.GetString(1));
                        if (fila != null)
                        {
                            apuntes.Add(new ApuntePlazoLegal { Id = lector.GetInt32(0), Fila = fila });
                        }
                    }
                    if (lector.NextResult())
                    {
                        while (lector.Read())
                        {
                            MarcaAvisadas marca = Leer<MarcaAvisadas>(lector.IsDBNull(0) ? null : lector.GetString(0));
                            foreach (int id in marca?.Ids ?? new List<int>())
                            {
                                _ = avisados.Add(id);
                            }
                        }
                    }
                }
            }
            return SinAvisar(apuntes, avisados);
        }

        /// <summary>Las apuntadas que no están en ninguna marca de avisadas. Pura.</summary>
        internal static List<ApuntePlazoLegal> SinAvisar(IEnumerable<ApuntePlazoLegal> apuntes, ICollection<int> avisados)
            => (apuntes ?? Enumerable.Empty<ApuntePlazoLegal>()).Where(a => a != null && !avisados.Contains(a.Id)).ToList();

        internal class MarcaAvisadas
        {
            public List<int> Ids { get; set; }
        }

        private static T Leer<T>(string json) where T : class
        {
            if (string.IsNullOrWhiteSpace(json))
            {
                return null;
            }
            try
            {
                return JsonConvert.DeserializeObject<T>(json);
            }
            catch (JsonException)
            {
                return null;
            }
        }

        private void Insertar(string tabla, string anterior, string nuevo, string usuario)
        {
            using (var conexion = new SqlConnection(cadenaConexion))
            using (var comando = new SqlCommand(SQL_APUNTAR, conexion) { CommandTimeout = TIMEOUT_SEGUNDOS })
            {
                string u = string.IsNullOrWhiteSpace(usuario) ? ResumenPlazoLegalJobsService.USUARIO : usuario.Trim();
                _ = comando.Parameters.Add("@Tabla", SqlDbType.NVarChar, 50).Value = tabla;
                _ = comando.Parameters.Add("@Anterior", SqlDbType.NVarChar, -1).Value = anterior;
                _ = comando.Parameters.Add("@Nuevo", SqlDbType.NVarChar, -1).Value = nuevo;
                _ = comando.Parameters.Add("@Usuario", SqlDbType.NVarChar, 50).Value = u.Length > 50 ? u.Substring(0, 50) : u;
                conexion.Open();
                _ = comando.ExecuteNonQuery();
            }
        }
    }

    /// <summary>
    /// Carlos 01/12/26: el resumen del día a Administración de las facturas por encima del plazo legal de FUERA del fin de mes (pedidos
    /// sueltos, Facturar rutas, «Facturar lo servido»): NO un correo por factura, UNO al día (job de las 19:00 de los laborables) con el
    /// mismo formato que el del fin de mes (<see cref="AvisadorPlazoLegalFinDeMes"/>, con la columna de origen). Idempotente: lo avisado se
    /// marca y no se repite; si no hay nada, no manda nada; si el correo no sale, no se marca (sale al día siguiente).
    /// </summary>
    public class ServicioResumenPlazoLegal
    {
        /// <summary>Hasta cuántos días atrás se recoge lo no avisado (un día que el job no corra, sale al siguiente).</summary>
        public const int DIAS_VENTANA = 10;
        private const string PREFIJO = "[Plazo legal, resumen del día]";

        private readonly Func<IRegistroPlazoLegalFacturas> registro;
        private readonly Func<AvisoPlazoLegalFinDeMes, Task<bool>> avisar;

        public ServicioResumenPlazoLegal(Func<IRegistroPlazoLegalFacturas> registro = null, Func<AvisoPlazoLegalFinDeMes, Task<bool>> avisar = null)
        {
            this.registro = registro ?? (() => RegistroPlazoLegalFacturasSql.DesdeConfiguracion());
            this.avisar = avisar ?? (aviso => new AvisadorPlazoLegalFinDeMes().Avisar(aviso));
        }

        /// <returns>Cuántas facturas se han avisado (0 si no había nada o no ha salido el correo).</returns>
        public async Task<int> Ejecutar(DateTime hoy, string usuario)
        {
            IRegistroPlazoLegalFacturas r;
            List<ApuntePlazoLegal> pendientes;
            try
            {
                r = registro();
                pendientes = r.LeerSinAvisar(hoy.Date.AddDays(-DIAS_VENTANA));
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"{PREFIJO} No se han podido leer las facturas por encima del plazo legal: {ex.Message}", ex));
                return 0;
            }
            if (!pendientes.Any())
            {
                return 0;
            }
            var aviso = new AvisoPlazoLegalFinDeMes
            {
                ResumenDelDia = hoy.Date,
                FechaCorte = hoy.Date,
                Usuario = usuario,
                Facturas = pendientes.Select(p => p.Fila).ToList()
            };
            bool enviado = await avisar(aviso).ConfigureAwait(false);
            if (!enviado)
            {
                return 0;
            }
            try
            {
                r.MarcarAvisadas(pendientes.Select(p => p.Id), hoy.Date, usuario);
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"{PREFIJO} Mandado, pero no se ha podido marcar como avisado (mañana saldría otra vez): {ex.Message}", ex));
            }
            return pendientes.Count;
        }
    }

    /// <summary>Carlos 01/12/26: el job del resumen del día del plazo legal, de lunes a viernes a las 19:00 de Madrid.</summary>
    public static class ResumenPlazoLegalJobsService
    {
        public const string JOB_ID = "facturas-plazo-legal-resumen-dia";
        public const string CRON = "0 19 * * 1-5";
        internal const string USUARIO = "Sistema (plazo legal)";

        [Queue(IndicadoresStock.IndicadoresStockJobsService.COLA)]
        [AutomaticRetry(Attempts = 0, OnAttemptsExceeded = AttemptsExceededAction.Fail)]
        [DisableConcurrentExecution(timeoutInSeconds: 1800)]
        public static async Task EnviarResumenDelDia()
        {
            DateTime madrid = TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, Startup.ZonaHorariaPeninsular());
            _ = await new ServicioResumenPlazoLegal().Ejecutar(madrid.Date, USUARIO).ConfigureAwait(false);
        }
    }
}
